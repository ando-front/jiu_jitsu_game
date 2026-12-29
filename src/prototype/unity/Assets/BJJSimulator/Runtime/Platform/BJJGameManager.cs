// PLATFORM — Update hub. See docs/design/stage2_game_manager_v1.md §2.2.1.
//
// Each Unity Update tick:
//   1. Read BJJSessionLifecycle phase. If not Active, drain input edges that
//      drive the lifecycle (Pause toggle, Tutorial open) and return.
//   2. Otherwise, advance the round timer. If it expires, end the session.
//   3. Hand the gamestate to BJJInputProvider, poll hardware, and call
//      FixedStepOps.Advance with provider as the IStepProvider.
//   4. Walk SimEvents looking for SessionEnded; route to lifecycle.
//   5. Stash results so BJJDebugHud can read them next render.

using UnityEngine;

namespace BJJSimulator.Platform
{
    [RequireComponent(typeof(BJJSessionLifecycle))]
    [RequireComponent(typeof(BJJInputProvider))]
    public class BJJGameManager : MonoBehaviour
    {
        [SerializeField] private BJJDebugHud hud;
        [SerializeField] private float roundLengthSeconds = 5f * 60f;

        public BJJSessionLifecycle Lifecycle { get; private set; }
        public BJJInputProvider    Provider  { get; private set; }

        // Read-only snapshots for HUD.
        public GameState   CurrentGameState   { get; private set; }
        public SimEvent[]  LastStepEvents     { get; private set; } = System.Array.Empty<SimEvent>();
        public int         LastStepsRun       { get; private set; }
        public float       RoundElapsedMs     { get; private set; }
        public float       RoundRemainingMs   => Mode == GameMode.Match
            ? Match.RemainingMs
            : Mathf.Max(0f, roundLengthSeconds * 1000f - RoundElapsedMs);

        // Match layer (docs/design/match_rules_v1.md). Practice = free drilling
        // with scenarios; Match = IBJJF-style clock, points, penalties, referee.
        public GameMode   Mode  { get; private set; } = GameMode.Practice;
        public Belt       Belt  { get; private set; } = Belt.White;
        public MatchState Match { get; private set; }
        public event System.Action<RefCall> OnRefCall;
        private readonly System.Collections.Generic.List<RefCall> _calls = new System.Collections.Generic.List<RefCall>(4);

        // Prompt menu: 0 = practice, 1..5 = match at white..black belt.
        public int ModeIndex => Mode == GameMode.Practice ? 0 : 1 + (int)Belt;
        public void SetModeIndex(int index)
        {
            index = ((index % 6) + 6) % 6;
            Mode = index == 0 ? GameMode.Practice : GameMode.Match;
            if (index > 0) Belt = (Belt)(index - 1);
            Match = MatchOps.Initial(Belt);
        }
        public string ModeLabel
        {
            get
            {
                if (Mode == GameMode.Practice) return "練習";
                string[] belts = { "白帯", "青帯", "紫帯", "茶帯", "黒帯" };
                return "試合　" + belts[(int)Belt] + " " + MatchOps.MinutesFor(Belt) + " 分";
            }
        }

        private void StartMatch()
        {
            Match = MatchOps.Initial(Belt);
            _sub = default(SubmissionState);
            if (Mode == GameMode.Match) EnterStanding();
            else { _standing = false; WhiteIsBottom = true; SetSwap(false); }
            Call(new RefCall { Kind = RefCallKind.Combate });
        }

        // ---------------------------------------------------------------------
        // Standing phase and who is on the bottom (match_rules_v1 §7)
        // ---------------------------------------------------------------------

        // The human picks an athlete (PlayerRole.Bottom = white, Top = blue); the
        // sim role that athlete holds changes with takedowns and sweeps.
        public bool WhiteIsBottom { get; private set; } = true;
        public bool Standing => Mode == GameMode.Match && _standing;

        private enum NextStart { Standing, GroundSame, GroundFlipped }
        private NextStart _next = NextStart.Standing;
        private bool _standing;
        private StandState _stand;
        private readonly System.Collections.Generic.List<StandEvent> _standEvents = new System.Collections.Generic.List<StandEvent>(2);
        private static readonly SimEvent[] NoEvents = System.Array.Empty<SimEvent>();
        private BJJSequencePlayer _player;
        private BJJHumanoidPoseBinder _binder;

        private PlayerRole EffectiveRole()
        {
            var r = Lifecycle.SelectedRole;
            if (r == PlayerRole.Spectate || WhiteIsBottom) return r;
            return r == PlayerRole.Bottom ? PlayerRole.Top : PlayerRole.Bottom;
        }

        public string PositionLabel(MatchSide side)
        {
            if (Mode != GameMode.Match) return "";
            if (_standing) return "（立ち）";
            return (side == MatchSide.White) == WhiteIsBottom ? "（下）" : "（上）";
        }

        public string StandHint
        {
            get
            {
                if (!Standing || Lifecycle.CurrentPhase != LifecyclePhase.Active) return "";
                var r = Lifecycle.SelectedRole;
                if (r == PlayerRole.Spectate) return "";
                MatchSide me = r == PlayerRole.Bottom ? MatchSide.White : MatchSide.Blue;
                if (_stand.Phase == StandPhase.Neutral) return "Space タックル　／　C ガードに引き込む";
                if (_stand.Phase == StandPhase.ShotIncoming && _stand.Actor != me) return "X でタックルを切る！";
                return "";
            }
        }

        public string NextStartLabel =>
            _next == NextStart.Standing ? "立ち技から再開します" :
            _next == NextStart.GroundFlipped ? "上下が入れ替わって再開します" : "クローズドガードから再開します";

        private void SetSwap(bool swap)
        {
            if (_binder == null) _binder = GetComponent<BJJHumanoidPoseBinder>();
            if (_binder != null) _binder.Swap = swap;
        }

        private int SequenceIndex(string id) => System.Array.IndexOf(BJJSequences.All, BJJSequences.ById(id));

        private void ShowStandingNeutral()
        {
            if (_player == null) _player = GetComponent<BJJSequencePlayer>();
            if (_player == null) return;
            _player.Loop = false;
            _player.PlayFrom(SequenceIndex("double_leg"), 0f, false);
            _player.Playing = false;
            _player.ShowCaption = false;
        }

        private void EnterStanding()
        {
            _standing = true;
            _stand = StandOps.Initial(NowMs());
            ShowStandingNeutral();
        }

        private void EnterGround(bool whiteIsBottom)
        {
            _standing = false;
            WhiteIsBottom = whiteIsBottom;
            SetSwap(!whiteIsBottom);
            if (_player != null) _player.Stop();
            ResetSim(GameStateOps.InitialGameState(NowMs()));
            _lastUpdateTimeMs = NowMs();
        }

        private static StandAction HumanStand(InputFrame probe)
        {
            if ((probe.ButtonEdges & ButtonBit.BtnRelease) != ButtonBit.None) return StandAction.Sprawl;
            if ((probe.ButtonEdges & ButtonBit.BtnBase)    != ButtonBit.None) return StandAction.Shoot;
            if ((probe.ButtonEdges & ButtonBit.BtnBreath)  != ButtonBit.None) return StandAction.PullGuard;
            return StandAction.None;
        }

        private void TickStanding(float realDt, InputFrame probe, long now)
        {
            var human = Lifecycle.SelectedRole;
            StandAction white = human == PlayerRole.Bottom ? HumanStand(probe) : StandOps.AiAction(_stand, MatchSide.White, now);
            StandAction blue  = human == PlayerRole.Top    ? HumanStand(probe) : StandOps.AiAction(_stand, MatchSide.Blue,  now);

            _standEvents.Clear();
            _stand = StandOps.Step(_stand, white, blue, now, _standEvents);

            _calls.Clear();
            Match = MatchOps.Step(Match, NoEvents, realDt, WhiteIsBottom, _calls);
            for (int i = 0; i < _standEvents.Count; i++)
            {
                Match = MatchOps.ApplyStand(Match, _standEvents[i], _calls);
                PlayStandEvent(_standEvents[i]);
            }
            LastStandEvents = _standEvents.ToArray();
            for (int i = 0; i < _calls.Count; i++) Call(_calls[i]);

            if (Match.Over) { Lifecycle.EndSession(LifecycleEndReason.MatchDecided); return; }

            // The takedown / guard pull has played out: the ground exchange starts.
            if (_stand.Phase == StandPhase.Resolving && (_player == null || _player.Finished))
            {
                bool actorOnBottom = !_stand.ActorEndsOnTop;
                EnterGround(_stand.Actor == MatchSide.White ? actorOnBottom : !actorOnBottom);
            }
        }

        public StandEvent[] LastStandEvents { get; private set; } = System.Array.Empty<StandEvent>();

        // The sequences are authored with the rig's bottom body as the performer.
        private void PlayStandEvent(StandEvent e)
        {
            if (_player == null) _player = GetComponent<BJJSequencePlayer>();
            if (_player == null) return;
            switch (e.Kind)
            {
                case StandEventKind.ShotStarted:
                {
                    SetSwap(e.By == MatchSide.Blue);
                    var seq = BJJSequences.ById("double_leg");
                    _player.Loop = false; _player.Speed = 2f;
                    _player.PlayFrom(SequenceIndex("double_leg"), BJJSequences.StepStartMs(seq, 1), false);
                    break;
                }
                case StandEventKind.ShotStuffed:
                    ShowStandingNeutral();
                    break;
                case StandEventKind.Takedown:
                    _player.Speed = 1.5f;
                    break;
                case StandEventKind.GuardPulled:
                {
                    SetSwap(e.By == MatchSide.Blue);
                    var seq = BJJSequences.ById("guard_pull");
                    _player.Loop = false; _player.Speed = 1.5f;
                    _player.PlayFrom(SequenceIndex("guard_pull"), BJJSequences.StepStartMs(seq, 1), false);
                    break;
                }
            }
        }

        // ---------------------------------------------------------------------
        // Submission fight (match_rules_v1 §8)
        // ---------------------------------------------------------------------

        public SubmissionState Submission => _sub;
        private SubmissionState _sub;
        private float _mashAttack, _mashDefend;
        private float _subSeqStartMs;
        private long _subEndedMs;

        // What the human should do while a submission is being fought over.
        public string SubmissionHint
        {
            get
            {
                if (!_sub.Live) return "";
                var r = Lifecycle.SelectedRole;
                if (r == PlayerRole.Spectate) return "";
                MatchSide me = r == PlayerRole.Bottom ? MatchSide.White : MatchSide.Blue;
                return me == _sub.Attacker ? "Space 連打で極める！" : "X 連打で外す！";
            }
        }

        private void StartSubmission(Technique tech)
        {
            MatchSide attacker = WhiteIsBottom ? MatchSide.White : MatchSide.Blue;
            _sub = SubmissionOps.Start(tech, attacker,
                CurrentGameState.Bottom.Stamina, CurrentGameState.Top.Stamina, NowMs());
            _mashAttack = _mashDefend = 0f;
            _subSeqStartMs = -1f;
            _next = NextStart.GroundSame;
        }

        private void TickSubmission(float realDt, InputFrame probe)
        {
            var human = Lifecycle.SelectedRole;
            MatchSide me = human == PlayerRole.Bottom ? MatchSide.White : MatchSide.Blue;
            bool humanAttacks = human != PlayerRole.Spectate && me == _sub.Attacker;
            bool humanDefends = human != PlayerRole.Spectate && me != _sub.Attacker;
            _mashAttack = SubmissionOps.Mash(_mashAttack, (probe.ButtonEdges & ButtonBit.BtnBase)    != ButtonBit.None, realDt);
            _mashDefend = SubmissionOps.Mash(_mashDefend, (probe.ButtonEdges & ButtonBit.BtnRelease) != ButtonBit.None, realDt);

            _sub = SubmissionOps.Step(_sub,
                humanAttacks ? _mashAttack : _sub.AiAttack,
                humanDefends ? _mashDefend : _sub.AiDefend, realDt);

            // The finish sequence follows the tightness instead of its own clock:
            // it closes in as the hold tightens and backs off as it loosens.
            if (_player == null) _player = GetComponent<BJJSequencePlayer>();
            if (_player != null && _player.Active)
            {
                if (_subSeqStartMs < 0f) _subSeqStartMs = _player.TimeMs;
                _player.Playing = false;
                float from = _subSeqStartMs - (_player.Current.DurationMs - _subSeqStartMs) * (SubmissionOps.StartTightness / (1f - SubmissionOps.StartTightness));
                _player.Seek(Mathf.Lerp(from, _player.Current.DurationMs, _sub.Tightness));
            }

            if (_sub.Live) return;
            _subEndedMs = NowMs();
            _calls.Clear();
            if (_sub.Result == SubmissionResult.Tap)
                Match = MatchOps.Submit(Match, _sub.Attacker, _sub.Tech, _calls);
            else
                Match = MatchOps.NearSubmission(Match, _sub.Attacker, _calls);
            for (int i = 0; i < _calls.Count; i++) Call(_calls[i]);
            if (_sub.Result == SubmissionResult.Escaped) Lifecycle.RestartSession();
        }

        private void Call(RefCall c) { if (Mode == GameMode.Match && OnRefCall != null) OnRefCall(c); }

        private FixedStepState _simState;
        private double _lastUpdateTimeMs;

        // ---------------------------------------------------------------------
        // Unity lifecycle
        // ---------------------------------------------------------------------

        void Awake()
        {
            Lifecycle = GetComponent<BJJSessionLifecycle>();
            Provider  = GetComponent<BJJInputProvider>();

            Lifecycle.OnRestartRequested       += HandleRestart;
            Lifecycle.OnScenarioLoadRequested  += HandleScenarioLoad;
            Lifecycle.OnPromptDismissed        += HandlePromptDismissed;

            ResetSim(GameStateOps.InitialGameState(NowMs()));

            // Finish playback needs the pose rig; scenes without one keep the old behaviour.
            if (GetComponent<BJJPoseRig>() != null && GetComponent<BJJFinishDirector>() == null)
                gameObject.AddComponent<BJJFinishDirector>();
            if (GetComponent<BJJMatchHud>() == null) gameObject.AddComponent<BJJMatchHud>();
            if (GetComponent<BJJMatchCamera>() == null) gameObject.AddComponent<BJJMatchCamera>();
            if (GetComponent<BJJProtocolHud>() == null) gameObject.AddComponent<BJJProtocolHud>();
            if (GetComponent<BJJPoseRig>() != null && GetComponent<BJJReferee>() == null)
                gameObject.AddComponent<BJJReferee>();
        }

        void OnDestroy()
        {
            if (Lifecycle != null)
            {
                Lifecycle.OnRestartRequested      -= HandleRestart;
                Lifecycle.OnScenarioLoadRequested -= HandleScenarioLoad;
                Lifecycle.OnPromptDismissed       -= HandlePromptDismissed;
            }
        }

        void Update()
        {
            // Sync role once per Update so prompt cycling shows up immediately.
            Provider.CurrentRole = EffectiveRole();

            // Events belong to the frame that produced them. Left in place while
            // the sim is not stepping (SessionEnded, Paused), every consumer would
            // fire them again each frame — the pass shake stacked up that way and
            // walked the camera off the athletes.
            LastStepEvents = System.Array.Empty<SimEvent>();
            LastStepsRun   = 0;

            // Compute real dt independent of Time.deltaTime so we can survive
            // long prompt/tutorial pauses (Stage 1 main.ts does the same with
            // performance.now()). nowMs is also passed to PollHardware so the
            // assembler's noisy-gamepad arbitration can timestamp keyboard
            // activity.
            long  now    = NowMs();
            float realDt = (float)(now - _lastUpdateTimeMs);
            _lastUpdateTimeMs = now;
            // Cap absurd dt (eg first frame after a long alt-tab).
            if (realDt < 0f || realDt > 250f) realDt = 0f;

            // Always poll hardware so meta keys (Pause, Tutorial, role cycle)
            // see fresh edges.
            Provider.PollHardware(now);

            // Sample one input frame so meta-key edges (BTN_PAUSE, BtnBase to
            // dismiss prompt, etc.) can be observed even when the sim isn't
            // advancing. Discard the intent — we only care about ButtonEdges.
            Provider.SetCurrentGameState(_simState.Game);
            var (probe, _, _) = Provider.Sample(now);

            // Scenario digit routing — global, runs ahead of the phase switch
            // so a digit press during Active / Paused / SessionEnded reloads
            // the sim immediately. Mirrors src/prototype/web/src/main.ts §144.
            if (HandleDigitEdges(Provider.DigitEdges)) return;

            switch (Lifecycle.CurrentPhase)
            {
                case LifecyclePhase.Prompt:
                {
                    // LS.x edge cycles role; BtnBase edge confirms.
                    HandleRoleCycle(probe);
                    if ((probe.ButtonEdges & ButtonBit.BtnBase) != ButtonBit.None)
                    {
                        Lifecycle.DismissPrompt();
                    }
                    return;
                }

                case LifecyclePhase.Tutorial:
                    // Pause sim while tutorial is open. Esc returns to Active
                    // (Stage 1 main.ts §144).
                    if ((probe.ButtonEdges & ButtonBit.BtnPause) != ButtonBit.None)
                        Lifecycle.ToggleTutorial();
                    return;

                case LifecyclePhase.Paused:
                    if ((probe.ButtonEdges & ButtonBit.BtnPause) != ButtonBit.None)
                        Lifecycle.SetPaused(false);
                    return;

                case LifecyclePhase.SessionEnded:
                    if (_sub.Live) { TickSubmission(realDt, probe); return; }
                    Lifecycle.TickSessionEnd(realDt);
                    // Match still running: the referee restarts the exchange once
                    // the finish has played (Space skips ahead).
                    if (Mode == GameMode.Match && !Match.Over &&
                        Lifecycle.CurrentPhase == LifecyclePhase.SessionEnded &&
                        Lifecycle.SessionEndElapsedMs >= Lifecycle.AutoRestartDelayMs)
                    {
                        Lifecycle.RestartSession();
                        return;
                    }
                    // Right after a tap the attacker is still mashing Space: don't
                    // let that start a new match.
                    if ((probe.ButtonEdges & ButtonBit.BtnBase) != ButtonBit.None && NowMs() - _subEndedMs > 1500)
                        Lifecycle.RestartSession();
                    return;

                case LifecyclePhase.Active:
                {
                    if ((probe.ButtonEdges & ButtonBit.BtnPause) != ButtonBit.None)
                    {
                        Lifecycle.SetPaused(true);
                        return;
                    }

                    if (Mode == GameMode.Match && _standing)
                    {
                        TickStanding(realDt, probe, now);
                        return;
                    }

                    RoundElapsedMs += realDt;
                    if (Mode == GameMode.Practice && RoundElapsedMs >= roundLengthSeconds * 1000f)
                    {
                        Lifecycle.EndSession(LifecycleEndReason.RoundTimeUp);
                        return;
                    }

                    // Advance one (or more) fixed steps. Provider.Sample will
                    // be called inside Advance — it re-samples fresh inputs
                    // each step using the snapshot we already polled, so the
                    // probe above isn't wasted (LayerAState.PrevButtons would
                    // double-count edges otherwise — but Sample recomputes
                    // from the same snapshot which is exactly what we want).
                    var res = FixedStepOps.Advance(_simState, realDt, Provider);
                    _simState        = res.Next;
                    LastStepEvents   = res.Events;
                    LastStepsRun     = res.StepsRun;
                    CurrentGameState = res.Next.Game;

                    // Route SessionEnded events into the lifecycle.
                    bool exchangeEnded = false;
                    foreach (var ev in res.Events)
                    {
                        if (ev.Kind == SimEventKind.SessionEnded)
                        {
                            Lifecycle.EndSessionFromSim(ev.SessionEndReason);
                            exchangeEnded = true;
                            // A sweep puts the sweeper on top; after a pass or an
                            // opened guard the sim has nowhere to go, so they stand up.
                            _next = ev.SessionEndReason == SessionEndReason.TechniqueFinished
                                ? NextStart.GroundFlipped : NextStart.Standing;
                            break;
                        }
                    }

                    if (Mode == GameMode.Match)
                    {
                        foreach (var ev in res.Events)
                            if (ev.Kind == SimEventKind.TechniqueConfirmed && MatchOps.IsSubmission(ev.ConfirmedTechnique))
                                StartSubmission(ev.ConfirmedTechnique);
                        _calls.Clear();
                        Match = MatchOps.Step(Match, res.Events, realDt, WhiteIsBottom, _calls);
                        // The referee stops the action whenever an exchange ends.
                        if (exchangeEnded && !Match.Over) Call(new RefCall { Kind = RefCallKind.Parou });
                        for (int i = 0; i < _calls.Count; i++) Call(_calls[i]);
                        // Time up / disqualification with the exchange still live.
                        if (Match.Over && !exchangeEnded)
                            Lifecycle.EndSession(LifecycleEndReason.MatchDecided);
                    }
                    return;
                }
            }
        }

        // ---------------------------------------------------------------------
        // Lifecycle event handlers
        // ---------------------------------------------------------------------

        private void HandlePromptDismissed()
        {
            ResetSim(GameStateOps.InitialGameState(NowMs()));
            _lastUpdateTimeMs = NowMs();
            StartMatch();
        }

        private void HandleRestart()
        {
            ResetSim(GameStateOps.InitialGameState(NowMs()));
            _lastUpdateTimeMs = NowMs();
            // A decided match starts over; otherwise only the exchange restarts.
            if (Match.Over || Mode != GameMode.Match) { StartMatch(); return; }
            if (_next == NextStart.Standing) EnterStanding();
            else if (_next == NextStart.GroundFlipped) EnterGround(!WhiteIsBottom);
            Call(new RefCall { Kind = RefCallKind.Combate });
        }

        private void HandleScenarioLoad(ScenarioName name)
        {
            ResetSim(Scenarios.Build(name, NowMs()));
            _lastUpdateTimeMs = NowMs();
        }

        private void ResetSim(GameState fresh)
        {
            _simState = FixedStepState.Initial(NowMs(), fresh);
            CurrentGameState = fresh;
            LastStepEvents   = System.Array.Empty<SimEvent>();
            LastStepsRun     = 0;
            RoundElapsedMs   = 0f;
            Provider.ResetForTest(); // resets layer states + AI stash
        }

        // ---------------------------------------------------------------------
        // Helpers
        // ---------------------------------------------------------------------

        private long NowMs() => (long)(Time.realtimeSinceStartupAsDouble * 1000.0);

        private float _lastPromptLsX, _lastPromptLsY;
        private void HandleRoleCycle(InputFrame probe)
        {
            float x = probe.Ls.X;
            bool crossedLeft  = _lastPromptLsX > -0.6f && x <= -0.6f;
            bool crossedRight = _lastPromptLsX <  0.6f && x >=  0.6f;
            if (crossedLeft)  Lifecycle.CycleRole(-1);
            if (crossedRight) Lifecycle.CycleRole(+1);
            _lastPromptLsX = x;

            // LS up/down picks the mode: practice, or a match at each belt's length.
            float y = probe.Ls.Y;
            if (_lastPromptLsY <  0.6f && y >=  0.6f) SetModeIndex(ModeIndex - 1);
            if (_lastPromptLsY > -0.6f && y <= -0.6f) SetModeIndex(ModeIndex + 1);
            _lastPromptLsY = y;
        }

        // Routes scenario-digit edges from BJJInputProvider. Returns true if
        // a digit was consumed, in which case the caller should skip the
        // phase switch for this Update tick (the lifecycle handlers reset
        // _simState synchronously). Mirrors main.ts §144:
        //   Digit0    → restart neutral
        //   Digit1..7 → load SCENARIO_ORDER[N-1]
        // Ignored while the role prompt or tutorial owns the screen.
        private bool HandleDigitEdges(int edges)
        {
            if (edges == 0) return false;
            var phase = Lifecycle.CurrentPhase;
            if (phase == LifecyclePhase.Prompt || phase == LifecyclePhase.Tutorial)
                return false;
            // Scenario drills belong to practice; a match is not interrupted by them.
            if (Mode == GameMode.Match) return false;

            if ((edges & (1 << 0)) != 0)
            {
                Lifecycle.RestartSession();
                return true;
            }

            for (int d = 1; d <= ScenarioDigitCount; d++)
            {
                if ((edges & (1 << d)) != 0)
                {
                    Lifecycle.LoadScenario((ScenarioName)(d - 1));
                    return true;
                }
            }
            return false;
        }

        // Number of scenario digits (1..7) wired to the keyboard; matches the
        // count of ScenarioName enum values. Update if Scenarios.cs grows.
        private const int ScenarioDigitCount = 7;
    }
}
