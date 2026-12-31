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
using UnityEngine.InputSystem;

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

        // Prompt menu: 0 = practice from the closed guard, 1 = free practice from
        // standing (the whole match flow, no clock), 2..6 = match at white..black belt.
        public const int ModeCount = 14, TutorialIndex = 2, TutorialCourses = 7, FirstMatchIndex = 9;
        // Tutorial: one technique at a time against an opponent who does not fight back.
        // Course 0: the closed guard from the bottom. 1: the closed guard from the top (cut a
        // grip, pass; the bottom is the normal AI). 2: the open guards from the bottom.
        // 3: passing each open guard. 4: escaping each pin. 5: attacking from each pin.
        // 6: the standing exchange (the opponent is scripted where the lesson needs one).
        public bool Tutorial { get; private set; }
        public int Course { get; private set; }
        public int Lesson { get; private set; }
        private struct OgLesson { public OpenGuardKind Kind; public int Tech; }
        private static OgLesson[] _ogLessons;
        private static OgLesson[] OgLessons
        {
            get
            {
                if (_ogLessons != null) return _ogLessons;
                var l = new System.Collections.Generic.List<OgLesson>(16);
                foreach (OpenGuardSpec sp in OpenGuardTable.All)
                    for (int i = 0; i < sp.Techs.Length; i++)
                        if (sp.Techs[i].Tech != OpenGuardTechnique.CloseGuard) l.Add(new OgLesson { Kind = sp.Kind, Tech = i });
                return _ogLessons = l.ToArray();
            }
        }
        // Kind: 0 escape (course 4), 1 advance, 2 submission (course 5). Index: the row in the position's table.
        private struct PinLesson { public PinPosition Pos; public int Kind, Index; }
        private static PinLesson[] _pinEscapeLessons, _pinAttackLessons;
        private static void BuildPinLessons()
        {
            var esc = new System.Collections.Generic.List<PinLesson>(12);
            var att = new System.Collections.Generic.List<PinLesson>(12);
            foreach (PinSpec sp in PinTable.All)
            {
                for (int i = 0; i < sp.Escapes.Length; i++) esc.Add(new PinLesson { Pos = sp.Position, Kind = 0, Index = i });
                for (int i = 0; i < sp.Advances.Length; i++) att.Add(new PinLesson { Pos = sp.Position, Kind = 1, Index = i });
                for (int i = 0; i < sp.Subs.Length; i++) att.Add(new PinLesson { Pos = sp.Position, Kind = 2, Index = i });
            }
            _pinEscapeLessons = esc.ToArray(); _pinAttackLessons = att.ToArray();
        }
        private PinLesson[] PinLessons
        {
            get { if (_pinEscapeLessons == null) BuildPinLessons(); return Course == 4 ? _pinEscapeLessons : _pinAttackLessons; }
        }
        private static readonly string[] StandLessonNames =
        {
            "組む（袖と襟を取る）", "タックル", "引き落とし", "足払い", "引き込み", "イマナリロール", "タックルを切る", "握りを切る",
        };
        public int LessonCount => Course == 0 ? ProtocolOps.BottomTechniques.Length : Course == 1 ? 2
                                : Course == 2 ? OgLessons.Length : Course == 3 ? OpenGuardTable.All.Length
                                : Course == 6 ? StandLessonNames.Length : PinLessons.Length;
        private int L => Mathf.Clamp(Lesson, 0, LessonCount - 1);
        private bool _lessonCleared;
        // A lesson that does not end the exchange (cutting a grip) moves on by itself at this time.
        private float _tutNextAt;
        // Guide mode: on = the procedure board, the key hints and the "what next" line of a
        // notice are shown; off = only the verdicts. The tutorial always shows it.
        private bool _guideOn = true, _guideKeyPrev, _guideAsked, _skipAsked;
        public bool GuideOn => _guideOn || Tutorial;
        public void SetGuide(bool on)
        {
            _guideOn = on;
            PlayerPrefs.SetInt("bjj.guide", on ? 1 : 0);
            CurrentNotice = new Notice
            {
                Title = on ? "ガイド：表示" : "ガイド：非表示",
                Next = on ? "手順とキーの案内を出す" : null,
                Until = Time.unscaledTime + 2f,
            };
        }
        // Easy mode (match_rules_v1 §1.1): one button plays the next move of the
        // procedure the board shows, and the opponent is slower. Normal: neither.
        private bool _easy = true;
        public bool Easy => _easy;
        public void SetEasy(bool on)
        {
            _easy = on;
            PlayerPrefs.SetInt("bjj.easy", on ? 1 : 0);
            BJJVirtualKeys.AssistOffered = on;
            ApplyAiSkill();
        }
        private void ApplyAiSkill()
        {
            if (Provider == null) return;
            // The AI fights at the belt of the match; practice keeps the tuned default.
            float s = Mode == GameMode.Match && !FreePlay ? (int)Belt / 4f : 0.5f;
            // Tutorial 2: a beginner underneath, so that the cut and the pass can be learnt.
            if (Tutorial && Course == 1) s = 0.15f;
            else if (_easy && !Tutorial) s *= 0.5f;
            Provider.AiSkill = s;
            // opponent_ai §4.1c: time to see the window and press. The window itself lasts 1.5 s.
            Provider.HumanCounterGraceMs = _easy ? 1100 : 600;
        }
        // The on-screen button to press right now, drawn large and flashing (hidden with the guide):
        // the commit while its window is open, or the answer to what the opponent has just started.
        private Key? UrgentKey()
        {
            if (!GuideOn || Lifecycle == null || Lifecycle.CurrentPhase != LifecyclePhase.Active) return null;
            switch (CurrentInputContext)
            {
                case InputContext.ClosedBottom:
                    if (!Provider.SimpleKeysActive) return null;
                    return CurrentGameState.JudgmentWindow.State == JudgmentWindowState.Open ? Key.Space
                         : Provider.NeedsSqueeze ? Key.G : (Key?)null;
                case InputContext.ClosedTop:
                    return Provider.SimpleKeysActive && CurrentGameState.CounterWindow.State == CounterWindowState.Open ? Key.Space : (Key?)null;
                case InputContext.OpenBottom: return FirstAnswerKey(OpenGuardOps.BottomAnswers(_og, NowMs()));
                case InputContext.OpenTop:    return FirstAnswerKey(OpenGuardOps.TopAnswers(_og, NowMs()));
                case InputContext.PinBottom:  return FirstAnswerKey(PinOps.BottomAnswers(_pin, NowMs()));
                case InputContext.PinTop:     return FirstAnswerKey(PinOps.TopAnswers(_pin, NowMs()));
                case InputContext.Standing:
                {
                    if (_stand.Phase != StandPhase.ShotIncoming) return null;
                    MatchSide me = Lifecycle.SelectedRole == PlayerRole.Top ? MatchSide.Blue : MatchSide.White;
                    if (_stand.Actor == me) return null;
                    // The snap-down is answered with the frame, everything else by pulling the hips back.
                    return _stand.Attack == StandAttack.SnapDown ? Key.D : Key.X;
                }
                default: return null;
            }
        }

        // "Space / V" → Space: the first key of the first answer that has one.
        private static Key? FirstAnswerKey(ProtoAnswer[] answers)
        {
            for (int i = 0; i < answers.Length; i++)
            {
                string k = answers[i].Key;
                if (string.IsNullOrEmpty(k)) continue;
                int cut = k.IndexOf(" / ", System.StringComparison.Ordinal);
                if (cut > 0) k = k.Substring(0, cut);
                Key key;
                return BJJVirtualKeys.KeyByName(k, out key) ? key : (Key?)null;
            }
            return null;
        }

        // A press the rules turn down (hands busy, still recovering) is tried again for a moment,
        // so a tap that came a beat early is not lost. Returns the edges to act on this frame.
        const float PressBufferS = 0.35f;
        private static int Buffered(int edges, ref int pending, ref float at)
        {
            if (edges != 0) { pending = edges; at = Time.unscaledTime; }
            else if (Time.unscaledTime - at > PressBufferS) pending = 0;
            return pending;
        }
        private int _ogPending, _pinPending; private float _ogPendingAt, _pinPendingAt;

        // The おまかせ button is held this frame (easy mode only).
        public bool AssistHeld { get; private set; }
        private float _assistAt = -9f, _assistAnswerAt = -9f;
        private Key? _assistKey;
        // What the button last did, in words (shown next to the hint so the move is learnt).
        public string AssistLabel { get; private set; }
        private string _assistPick, _assistLineName;
        private float _assistSeenAt = -9f;
        private string _assistAnswerKey;
        private int _assistCount, _autoMashTick;
        private bool _assistPrev;

        // The key the next move of the player's procedure is on: first the answer
        // to what the opponent is doing, then the next open step of the procedure
        // the board shows. An answer is not repeated back to back, so that holding
        // the button both defends and moves on. Direction keys are moves that are
        // kept up ("腰を押し続ける"): they go into _assistHold and stay down.
        private readonly System.Collections.Generic.List<Key> _assistHold = new System.Collections.Generic.List<Key>();
        private Key? PickAssistKey(float t)
        {
            _assistHold.Clear();
            InputContext ctx = CurrentInputContext;
            bool bottom = ctx == InputContext.ClosedBottom || ctx == InputContext.OpenBottom || ctx == InputContext.PinBottom;
            bool top = ctx == InputContext.ClosedTop || ctx == InputContext.OpenTop || ctx == InputContext.PinTop;
            if (!bottom && !top) return null;
            bool pin = ctx == InputContext.PinBottom || ctx == InputContext.PinTop;
            bool og = ctx == InputContext.OpenBottom || ctx == InputContext.OpenTop;
            long now = NowMs();
            GameState g = CurrentGameState;
            ProtoLine[] lines = pin ? (bottom ? PinOps.BottomLines(_pin, now) : PinOps.TopLines(_pin, now))
                              : og ? (bottom ? OpenGuardOps.BottomLines(_og, now) : OpenGuardOps.TopLines(_og, now))
                              : (bottom ? ProtocolOps.BottomLines(g) : ProtocolOps.TopLines(g));
            ProtoAnswer[] answers = pin ? (bottom ? PinOps.BottomAnswers(_pin, now) : PinOps.TopAnswers(_pin, now))
                                  : og ? (bottom ? OpenGuardOps.BottomAnswers(_og, now) : OpenGuardOps.TopAnswers(_og, now))
                                  : (bottom ? ProtocolOps.BottomAnswers(g) : ProtocolOps.TopAnswers(g));
            Key? pick = null;
            Key k;
            // The procedure: the direction keys of the step being worked on (or of the
            // last direction step before it: "引いたまま足を開く") are held.
            ProtoStep[] steps = null; int open = -1;
            if (lines != null && lines.Length > 0)
            {
                int f = FocusIndex(lines);
                if (f >= 0 && f < lines.Length)
                {
                    steps = lines[f].Steps;
                    for (int i = 0; i < steps.Length && open < 0; i++) if (!steps[i].Done) open = i;
                    for (int i = open; i >= 0; i--)
                        if (AssistArrows(steps[i].Key)) break;
                    // Closed guard: the window is open and offers a technique. Space takes it,
                    // before anything else (the window is short).
                    if (ctx == InputContext.ClosedBottom && g.JudgmentWindow.State == JudgmentWindowState.Open)
                    {
                        _assistPick = lines[f].Name + "：仕掛ける";
                        return Key.Space;
                    }
                    if (open >= 0 && !AssistIsArrows(steps[open].Key))
                    {
                        _assistPick = lines[f].Name + "：" + steps[open].Label;
                        if (AssistToken(steps[open].Key, out k)) pick = k;
                    }
                    else if (open >= 0) _assistPick = lines[f].Name + "：" + steps[open].Label;
                }
            }
            for (int i = 0; answers != null && i < answers.Length; i++)
            {
                if (string.IsNullOrEmpty(answers[i].Key) || AssistIsArrows(answers[i].Key)) continue;
                if (answers[i].Key == _assistAnswerKey && t - _assistAnswerAt < 1.6f) break;
                if (!AssistToken(answers[i].Key, out k)) continue;
                _assistAnswerKey = answers[i].Key; _assistAnswerAt = t;
                _assistPick = answers[i].Label;
                return k;
            }
            return pick;
        }

        static bool AssistIsArrows(string keys) =>
            !string.IsNullOrEmpty(keys) && (keys.IndexOf('↑') >= 0 || keys.IndexOf('↓') >= 0 || keys.IndexOf('←') >= 0 || keys.IndexOf('→') >= 0);

        // Adds the direction keys a step names ("→+↑") to the held set.
        private bool AssistArrows(string keys)
        {
            if (!AssistIsArrows(keys)) return false;
            if (keys.IndexOf('↑') >= 0) _assistHold.Add(Key.UpArrow);
            if (keys.IndexOf('↓') >= 0) _assistHold.Add(Key.DownArrow);
            if (keys.IndexOf('←') >= 0) _assistHold.Add(Key.LeftArrow);
            if (keys.IndexOf('→') >= 0) _assistHold.Add(Key.RightArrow);
            return true;
        }

        // "X / F": one of them per press, in turn.
        private bool AssistToken(string keys, out Key k)
        {
            k = Key.None;
            if (string.IsNullOrEmpty(keys)) return false;
            string[] parts = keys.Split(new[] { " / " }, System.StringSplitOptions.None);
            return BJJVirtualKeys.KeyByName(parts[_assistCount % parts.Length], out k);
        }

        // Grip keys latch on a press: the same one again before the hand has arrived lets go.
        static bool AssistLatch(Key k) => k == Key.Q || k == Key.W || k == Key.E || k == Key.O || k == Key.R;

        private void UpdateAssist()
        {
            BJJVirtualKeys.AssistOffered = _easy;
            float t = Time.unscaledTime;
            bool down = _easy && BJJVirtualKeys.AssistDown;
            LifecyclePhase ph = Lifecycle.CurrentPhase;
            AssistHeld = down && (ph == LifecyclePhase.Active || (ph == LifecyclePhase.SessionEnded && _sub.Live));
            if (!down) _assistPrev = false;
            Key? press = null;
            _assistHold.Clear();
            if (AssistHeld) _assistSeenAt = t;
            if (AssistHeld && ph == LifecyclePhase.Active && !_standing)
            {
                bool edge = !_assistPrev;
                // 0.1 s down, 0.1 s up: the next press can follow at once (a counter window is short).
                Key? next = edge || t - _assistAt >= 0.20f ? PickAssistKey(t) : null;
                if (next.HasValue)
                {
                    float gap = next == _assistKey ? (AssistLatch(next.Value) ? 1.5f : 0.45f) : 0.20f;
                    if (edge || t - _assistAt >= gap)
                    {
                        _assistKey = next; _assistAt = t; _assistCount++;
                    }
                }
                if (edge || t - _assistAt >= 0.20f || next.HasValue) AssistLabel = _assistPick;
                else PickAssistHoldOnly(t);
                if (_assistKey.HasValue && t - _assistAt < 0.10f) press = _assistKey;
            }
            if (down) _assistPrev = true;
            BJJVirtualKeys.SetAssist(press, _assistHold);
        }

        // Between presses the held direction keys still have to be worked out.
        private void PickAssistHoldOnly(float t)
        {
            string a = _assistAnswerKey; float at = _assistAnswerAt; string p = _assistPick;
            PickAssistKey(t);
            _assistAnswerKey = a; _assistAnswerAt = at; _assistPick = p;
        }

        // The procedure the board shows in full: −1 = whichever has come furthest.
        private int _focus = -1;
        private bool _focusKeyPrev;
        public int FocusIndex(ProtoLine[] lines)
        {
            if (lines == null || lines.Length == 0) return -1;
            if (Tutorial && PinActive && (Course == 4 || Course == 5))
            {
                PinLesson pl = PinLessons[L];
                if (_pin.Position != pl.Pos) return 0;
                int at = pl.Kind == 2 ? PinTable.Of(pl.Pos).Advances.Length + pl.Index : pl.Index;
                return Mathf.Clamp(at, 0, lines.Length - 1);
            }
            if (Tutorial && !PinActive)
            {
                if (Course <= 1 && !OpenGuardActive) return Mathf.Clamp(Lesson, 0, lines.Length - 1);
                if (Course == 3) return 0;
                if (Course == 2 && OpenGuardActive)
                {
                    OgLesson ls = OgLessons[L];
                    if (_og.Kind == ls.Kind) return Mathf.Clamp(ls.Tech, 0, lines.Length - 1);
                    if (_og.Kind != OpenGuardKind.None) return 0;
                    // No guard yet: the lines are the guards that can be built, in table order.
                    int n = 0;
                    foreach (OpenGuardSpec sp in OpenGuardTable.All)
                    {
                        if (!sp.FromScratch) continue;
                        if (sp.Kind == ls.Kind) return Mathf.Clamp(n, 0, lines.Length - 1);
                        n++;
                    }
                    return 0;
                }
            }
            if (_focus >= 0 && _focus < lines.Length) return _focus;
            int lead = ProtocolOps.Leading(lines);
            if (lead < 0) lead = 0;
            // Easy mode: the procedure おまかせ is working on stays the one shown,
            // instead of following whichever has come furthest.
            if (_easy && _assistLineName != null && Time.unscaledTime - _assistSeenAt < 2f)
                for (int i = 0; i < lines.Length; i++)
                    if (lines[i].Name == _assistLineName) return i;
            if (_easy && AssistHeld) _assistLineName = lines[lead].Name;
            return lead;
        }
        public bool FocusPinned => Tutorial || _focus >= 0;
        // N: pin the next procedure (after the last one: back to automatic). In the tutorial: skip the lesson.
        private void CycleFocus(int count)
        {
            if (Tutorial) { Lesson = (Lesson + 1) % LessonCount; _lessonCleared = false; _tutNextAt = 0f; HandleRestart(); return; }
            _focus = _focus + 1 >= count ? -1 : _focus + 1;
        }
        private string LessonName
        {
            get
            {
                if (Course == 0) return ProtocolOps.BottomLines(CurrentGameState)[L].Name;
                if (Course == 1) return L == 0 ? "握りを切る" : "パスガード";
                if (Course == 2)
                {
                    OpenGuardSpec sp = OpenGuardTable.Of(OgLessons[L].Kind);
                    return sp.Name + "　" + sp.Techs[OgLessons[L].Tech].Name;
                }
                if (Course == 3) return OpenGuardTable.All[L].Name + "をパスする";
                if (Course == 6) return StandLessonNames[L];
                PinLesson pl = PinLessons[L];
                PinSpec ps = PinTable.Of(pl.Pos);
                return ps.Name + "　" + (pl.Kind == 0 ? ps.Escapes[pl.Index].Name : pl.Kind == 1 ? ps.Advances[pl.Index].Name : ps.Subs[pl.Index].Name);
            }
        }
        private void TutorialDone(string what)
        {
            _lessonCleared = true;
            CurrentNotice = new Notice { Verdict = 1, Title = "できた！", Next = what + "。次のレッスンへ進む", Until = Time.unscaledTime + 2.2f };
        }
        private void LessonNotice()
        {
            CurrentNotice = new Notice
            {
                Title = "レッスン " + (Lesson + 1) + " / " + LessonCount,
                Next = LessonName + "。左の黄色の行がいま押すキー",
                Until = Time.unscaledTime + 5f,
            };
        }
        // What the end-of-exchange screen says in the tutorial.
        public string TutorialEndHint =>
            _lessonCleared ? "できた！　" + BJJVirtualKeys.ConfirmWord + " で次の技へ"
                           : "うまくいかなかった。" + BJJVirtualKeys.ConfirmWord + " でもう一度";
        // Free practice: the match machinery without the clock and the stalling calls.
        public bool FreePlay { get; private set; }
        public int ModeIndex => Tutorial ? TutorialIndex + Course : Mode == GameMode.Practice ? 0 : FreePlay ? 1 : FirstMatchIndex + (int)Belt;
        public void SetModeIndex(int index)
        {
            index = ((index % ModeCount) + ModeCount) % ModeCount;
            Tutorial = index >= TutorialIndex && index < FirstMatchIndex;
            Course = Tutorial ? index - TutorialIndex : 0;
            // The open-guard courses run on the match machinery (without the clock).
            Mode = index == 0 || (Tutorial && Course <= 1) ? GameMode.Practice : GameMode.Match;
            FreePlay = index == 1;
            Lesson = 0; _lessonCleared = false; _tutNextAt = 0f;
            if (Tutorial)
            {
                // Each course is one side's.
                PlayerRole want = Course % 2 == 0 ? PlayerRole.Bottom : PlayerRole.Top;
                for (int i = 0; i < 3 && Lifecycle != null && Lifecycle.SelectedRole != want; i++) Lifecycle.CycleRole(1);
            }
            if (Provider != null) Provider.PassiveOpponent = Tutorial && Course == 0;
            if (Lifecycle != null) Lifecycle.RestartLockMs = Tutorial ? 1200f : 0f;
            _focus = -1;
            if (FreePlay || Tutorial) Belt = Belt.Purple;
            else if (index >= FirstMatchIndex) Belt = (Belt)(index - FirstMatchIndex);
            else Belt = Belt.Purple; // practice: the tuned default, not the last match's belt
            ResetMatchState();
            ApplyAiSkill();
            if (PromptRow > PromptRows - 1) PromptRow = PromptRows - 1;
        }

        // Who is fighting (athlete_attributes_v1): weight class and age division
        // of the player and of the opponent. Both wear the belt of the match.
        public WeightClass PlayerWeight = WeightClass.Middle, OpponentWeight = WeightClass.Middle;
        public AgeDivision PlayerAge = AgeDivision.Adult, OpponentAge = AgeDivision.Adult;
        public AthleteProfile PlayerProfile => AthleteProfile.Of(Belt, PlayerWeight, PlayerAge);
        public AthleteProfile OpponentProfile => AthleteProfile.Of(Belt, OpponentWeight, OpponentAge);
        bool PlayerIsBlue => Lifecycle != null && Lifecycle.SelectedRole == PlayerRole.Top;
        public AthleteProfile WhiteProfile => PlayerIsBlue ? OpponentProfile : PlayerProfile;
        public AthleteProfile BlueProfile => PlayerIsBlue ? PlayerProfile : OpponentProfile;
        // The two on the ground right now. Practice plays everyone at the baseline.
        public AthleteProfile BottomProfile => Mode != GameMode.Match ? AthleteProfile.Baseline : WhiteIsBottom ? WhiteProfile : BlueProfile;
        public AthleteProfile TopProfile => Mode != GameMode.Match ? AthleteProfile.Baseline : WhiteIsBottom ? BlueProfile : WhiteProfile;
        public int MatchMinutes => AthleteOps.MatchMinutes(PlayerProfile, OpponentProfile);

        private void ResetMatchState()
        {
            MatchState m = MatchOps.Initial(Belt);
            if (Mode == GameMode.Match) m.LengthMs = MatchMinutes * 60f * 1000f;
            m.Free = FreePlay || Tutorial;
            Match = m;
        }

        // Prompt menu cursor: 0 mode, 1 role, then (match only) own weight, own
        // age, opponent's weight, opponent's age.
        public int PromptRow;
        public int PromptRows => Tutorial ? 1 : Mode == GameMode.Match ? 7 : 3;
        public void PromptMove(int d) { PromptRow = Mathf.Clamp(PromptRow + d, 0, PromptRows - 1); }
        public void PromptChange(int d)
        {
            switch (PromptRow)
            {
                case 0: SetModeIndex(ModeIndex + d); break;
                case 1: Lifecycle.CycleRole(d); break;
                case 2: SetEasy(!_easy); break;
                case 3: PlayerWeight = (WeightClass)Wrap((int)PlayerWeight + d, 9); break;
                case 4: PlayerAge = (AgeDivision)Wrap((int)PlayerAge + d, 9); break;
                case 5: OpponentWeight = (WeightClass)Wrap((int)OpponentWeight + d, 9); break;
                case 6: OpponentAge = (AgeDivision)Wrap((int)OpponentAge + d, 9); break;
            }
            if (PromptRow >= 3) ResetMatchState();
        }
        static int Wrap(int v, int n) => ((v % n) + n) % n;

        static readonly string[] WeightNames = { "ルースター", "ライトフェザー", "フェザー", "ライト", "ミドル", "ミディアムヘビー", "ヘビー", "スーパーヘビー", "ウルトラヘビー" };
        static readonly string[] AgeNames = { "ジュベニル", "アダルト", "マスター1", "マスター2", "マスター3", "マスター4", "マスター5", "マスター6", "マスター7" };
        public static string WeightLabel(WeightClass w)
        {
            float kg = AthleteOps.WeightLimitKg(w);
            return WeightNames[(int)w] + (w == WeightClass.UltraHeavy || kg <= 0f || kg > 500f ? "（無制限）" : "（〜" + kg.ToString("F1") + " kg）");
        }
        public static string AgeLabel(AgeDivision a) => AgeNames[(int)a];
        public string ModeLabel
        {
            get
            {
                if (Tutorial)
                    return Course == 0 ? "チュートリアル 1　クローズドガードの技（下）"
                         : Course == 1 ? "チュートリアル 2　握りを切る・パスガード（上）"
                         : Course == 2 ? "チュートリアル 3　オープンガードの技（下）"
                         : Course == 3 ? "チュートリアル 4　オープンガードのパス（上）"
                         : Course == 4 ? "チュートリアル 5　抑え込みから逃げる（下）"
                         : Course == 5 ? "チュートリアル 6　抑え込みから攻める（上）"
                                       : "チュートリアル 7　立ち技（組み手・投げ・引き込み）";
                if (Mode == GameMode.Practice) return "練習（寝技から）";
                if (FreePlay) return "練習（立ち技から・時間無制限）";
                string[] belts = { "白帯", "青帯", "紫帯", "茶帯", "黒帯" };
                return "試合　" + belts[(int)Belt] + " " + MatchMinutes + " 分";
            }
        }

        // Back to the start menu: the exchange, the score and the clock are dropped.
        public void ReturnToMenu()
        {
            if (Lifecycle == null || Lifecycle.CurrentPhase == LifecyclePhase.Prompt) return;
            if (_player == null) _player = GetComponent<BJJSequencePlayer>();
            if (_player != null) _player.Stop();
            if (_rig == null) _rig = GetComponent<BJJPoseRig>();
            if (_rig != null) _rig.SetPoseOverride(null);
            _sub = default(SubmissionState);
            _pinActive = false; _pinNext = PinNext.None;
            _openGuard = false; _ogNext = OgNext.None;
            _standing = false;
            _next = NextStart.Standing;
            WhiteIsBottom = true;
            SetSwap(false);
            BJJStage.Reset();
            ResetSim(GameStateOps.InitialGameState(NowMs()));
            _lastUpdateTimeMs = NowMs();
            ResetMatchState();
            CurrentNotice = default(Notice);
            PromptRow = 0;
            Lesson = 0; _lessonCleared = false; _focus = -1;
            Lifecycle.ReturnToPrompt();
        }

        private void StartMatch()
        {
            ResetMatchState();
            _sub = default(SubmissionState);
            BJJStage.Reset();
            if (Tutorial)
            {
                if (_lessonCleared) { Lesson = (Lesson + 1) % LessonCount; _lessonCleared = false; }
                _tutNextAt = 0f;
            }
            if (Tutorial && (Course == 2 || Course == 3)) StartOpenGuardLesson();
            else if (Tutorial && (Course == 4 || Course == 5))
            {
                EnterGround(true);
                EnterPin(PinLessons[L].Pos, 0);
            }
            else if (Mode == GameMode.Match) EnterStanding();
            else { _standing = false; WhiteIsBottom = true; SetSwap(false); }
            if (Tutorial) LessonNotice();
            Call(new RefCall { Kind = RefCallKind.Combate });
        }

        // ---------------------------------------------------------------------
        // Standing phase and who is on the bottom (match_rules_v1 §7)
        // ---------------------------------------------------------------------

        // The human picks an athlete (PlayerRole.Bottom = white, Top = blue); the
        // sim role that athlete holds changes with takedowns and sweeps.
        public bool WhiteIsBottom { get; private set; } = true;
        public bool Standing => Mode == GameMode.Match && _standing;

        private enum NextStart { Standing, GroundSame, GroundFlipped, Pin, PinFlipped }
        private NextStart _next = NextStart.Standing;
        private bool _standing;
        private StandState _stand;
        private readonly System.Collections.Generic.List<StandEvent> _standEvents = new System.Collections.Generic.List<StandEvent>(2);
        private static readonly SimEvent[] NoEvents = System.Array.Empty<SimEvent>();
        private BJJSequencePlayer _player;
        private BJJHumanoidPoseBinder _binder;
        private BJJPoseRig _rig;
        private int _standKeysPrev;
        const long EasyStandWindowMs = 350;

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
            if (_pinActive)
                return (side == MatchSide.White) == WhiteIsBottom ? "（下）" : "（" + (_pin.Position == PinPosition.SideControl ? "サイド" : _pin.Position == PinPosition.KneeOnBelly ? "ニーオン" : PinOps.PositionName(_pin.Position)) + "）";
            if (_openGuard)
            {
                if ((side == MatchSide.White) != WhiteIsBottom) return "（上）";
                OpenGuardKind k = _og.Kind;
                return k == OpenGuardKind.None ? "（下）" : "（" + OpenGuardOps.GuardName(k).Replace("ガード", "") + "）";
            }
            return (side == MatchSide.White) == WhiteIsBottom ? "（下）" : "（上）";
        }

        public string StandHint
        {
            get
            {
                if (!Standing || Lifecycle.CurrentPhase != LifecyclePhase.Active) return "";
                var r = Lifecycle.SelectedRole;
                MatchSide me = r == PlayerRole.Top ? MatchSide.Blue : MatchSide.White;
                StandFighter I = me == MatchSide.White ? _stand.White : _stand.Blue;
                StandFighter O = me == MatchSide.White ? _stand.Blue : _stand.White;
                string grips = (r == PlayerRole.Spectate ? "白" : "自分") + "  " + (I.Low ? "低" : "高") + "  袖 " + Mark(I.Sleeve) + " 襟 " + Mark(I.Collar) + (StandOps.FrameActive(I, O) ? " 張" : "")
                             + "　｜　" + (r == PlayerRole.Spectate ? "青" : "相手") + "  " + (O.Low ? "低" : "高") + "  袖 " + Mark(O.Sleeve) + " 襟 " + Mark(O.Collar) + (StandOps.FrameActive(O, I) ? " 張" : "")
                             + "　｜　間合い " + _stand.Gap.ToString("F1") + " m";
                if (r == PlayerRole.Spectate) return _stand.Phase == StandPhase.Neutral ? grips : "";
                bool touch = BJJVirtualKeys.LastDevice == InputDeviceKind.Touch;
                if (_stand.Phase == StandPhase.ShotIncoming)
                {
                    string name = AttackLabel(_stand.Attack);
                    if (_stand.Actor == me) return name + "！";
                    if (_stand.Attack == StandAttack.SnapDown)
                        return name + "が来る！　" + (touch ? "フレーム か 構え で頭を上げる" : BJJVirtualKeys.Glyph("D") + " フレーム か " + BJJVirtualKeys.Glyph("A") + " 構えを上げる");
                    return name + "が来る！　" + (touch ? "腰を引く" : BJJVirtualKeys.Glyph("X") + " で腰を引く");
                }
                if (_stand.Phase != StandPhase.Neutral) return "";
                string keys;
                bool kbd = BJJVirtualKeys.LastDevice == InputDeviceKind.Keyboard;
                string sec(long ms) => (ms / 1000f).ToString("F1") + " 秒";
                string shot = BJJVirtualKeys.Tag("Space", "タックル") + "（猶予 " + sec(StandOps.ShotWindow(I, O, _stand.Gap)) + "）";
                string roll = _stand.Gap >= StandOps.ImanariMinGap ? "　" + BJJVirtualKeys.Tag("V", "イマナリロール") + "（" + sec(StandOps.ImanariWindow(I, O)) + "）" : "";
                string stance = "　" + BJJVirtualKeys.Tag("A", I.Low ? "構えを上げる" : "構えを下げる") + "　" + BJJVirtualKeys.Tag("D", "フレーム");
                if (_stand.Gap > StandOps.ShotRange) keys = "遠間：" + (kbd ? "矢印" : "スティック") + "で間合いを詰める" + stance;
                else if (_stand.Gap > StandOps.GripRange)
                    keys = "中間：" + shot + roll + stance;
                else
                {
                    bool co = I.Collar.State == StandGripState.Held, sl = I.Sleeve.State == StandGripState.Held;
                    keys = "近間：" + BJJVirtualKeys.Tag("Q", "袖") + "　" + BJJVirtualKeys.Tag("W", "襟")
                         + (O.Tied ? "　" + BJJVirtualKeys.Tag("E", "切る（深い握りは下がりながら）") : "") + "　" + shot
                         + (co ? "　" + BJJVirtualKeys.Tag("S", "引き落とし") + (O.Low ? "（" + sec(StandOps.SnapWindow(I, O)) + "）" : "（相手が高いと不発）") : "")
                         + (co && sl ? "　" + BJJVirtualKeys.Tag("F", "足払い") + "（" + sec(StandOps.SweepWindow(I, O)) + "）" : "")
                         + (I.Tied ? "　" + BJJVirtualKeys.Tag("C", "引き込む") : "") + roll + stance;
                }
                return grips + "\n" + keys;
            }
        }

        public static string AttackLabel(StandAttack a) =>
            a == StandAttack.SnapDown ? "引き落とし" : a == StandAttack.FootSweep ? "足払い" : a == StandAttack.Imanari ? "イマナリロール" : "タックル";

        static string Mark(StandGrip g) =>
            g.State == StandGripState.Held ? "●" : g.State == StandGripState.Reaching ? "◐" : "○";

        public string NextStartLabel =>
            _next == NextStart.Standing ? "立ち技から再開します" :
            _next == NextStart.Pin ? "抑え込みから再開します" :
            _next == NextStart.PinFlipped ? "上下が入れ替わり、抑え込みから再開します" :
            _next == NextStart.GroundFlipped ? "上下が入れ替わって再開します" : "クローズドガードから再開します";

        private void SetSwap(bool swap)
        {
            if (_binder == null) _binder = GetComponent<BJJHumanoidPoseBinder>();
            if (_binder == null) return;
            // Trading rig bodies turns the rig half way round on the mat, so
            // each athlete keeps their place and facing.
            if (_binder.Swap != swap && Mode == GameMode.Match) BJJStage.Yaw += 180f;
            _binder.Swap = swap;
        }

        private int SequenceIndex(string id) => System.Array.IndexOf(BJJSequences.All, BJJSequences.ById(id));

        public bool CameraFlipped => Mode == GameMode.Match && _binder != null && _binder.Swap;
        public float StandGap => _stand.Gap;
        public StandState Stand => _stand;

        static float Reach(StandGrip g, long now) =>
            g.State == StandGripState.Held ? 1f :
            g.State == StandGripState.Reaching ? Mathf.Clamp01((now - g.SinceMs) / (float)Mathf.Max(1L, g.NeedMs)) : 0f;

        static BJJPose.StandingSide PoseSide(StandFighter f, long now) => new BJJPose.StandingSide
        {
            Sleeve = Reach(f.Sleeve, now), Collar = Reach(f.Collar, now), Stride = f.Stride, Walk = f.Walk,
            Low = f.Level, Frame = f.FrameAmt,
        };

        // Free standing: the rig stays at the origin, the stage transform says
        // where on the mat that is (the mat, referee and camera follow it).
        private void ShowStanding(bool snap)
        {
            if (_rig == null) _rig = GetComponent<BJJPoseRig>();
            if (_rig == null) return;
            bool swap = _binder != null && _binder.Swap;
            StandFighter fb = swap ? _stand.Blue : _stand.White, ft = swap ? _stand.White : _stand.Blue;
            Vector3 pb = new Vector3(fb.X, 0f, fb.Z), pt = new Vector3(ft.X, 0f, ft.Z);
            Vector3 axis = pb - pt;
            float gap = Mathf.Max(axis.magnitude, 0.01f);
            axis /= gap;
            BJJStage.Yaw = Mathf.Atan2(axis.x, axis.z) * Mathf.Rad2Deg;
            BJJStage.Origin = (pb + pt) * 0.5f - axis * 0.01f;
            long now = NowMs();
            _rig.SetPoseOverride(BJJPose.ComputeStandingPoses(Time.time * 1000f, gap, PoseSide(fb, now), PoseSide(ft, now)), snap);
        }

        private void EnterStanding()
        {
            _openGuard = false; _ogNext = OgNext.None;
            LastOpenGuardEvents = System.Array.Empty<OpenGuardEvent>();
            _standing = true; _rolling = false;
            _stand = StandOps.Initial(NowMs());
            _stand.White.Mods = StandMods.Of(WhiteProfile, BlueProfile);
            _stand.Blue.Mods = StandMods.Of(BlueProfile, WhiteProfile);
            // Easy mode (match_rules §イージーモード): the AI's attacks leave the human longer to answer.
            if (_easy && Lifecycle != null && Lifecycle.SelectedRole != PlayerRole.Spectate)
            {
                if (Lifecycle.SelectedRole == PlayerRole.Top) _stand.White.Mods.WindowDeltaMs += EasyStandWindowMs;
                else _stand.Blue.Mods.WindowDeltaMs += EasyStandWindowMs;
            }
            if (_player == null) _player = GetComponent<BJJSequencePlayer>();
            if (_player != null) _player.Stop();
            ShowStanding(true);
        }

        // Where the pair is on the mat right now (from the rendered pelvises).
        private Vector3 PairOnMat()
        {
            if (_rig == null) _rig = GetComponent<BJJPoseRig>();
            Vector3 mid = Vector3.zero;
            if (_rig != null && _rig.HasRender) mid = (_rig.BottomRender.Pelvis + _rig.TopRender.Pelvis) * 0.5f;
            mid.y = 0f;
            return BJJStage.RigToMat(mid);
        }

        private void EnterGround(bool whiteIsBottom)
        {
            _openGuard = false; _ogNext = OgNext.None;
            Vector3 onMat = PairOnMat();
            _standing = false;
            WhiteIsBottom = whiteIsBottom;
            SetSwap(!whiteIsBottom);
            if (_player != null) _player.Stop();
            // The guard exchange is posed around a fixed point of the rig: put
            // that point where the pair ended up on the mat.
            Vector3 guardMid = (BJJPose.BottomPlacement.Origin + BJJPose.TopPlacement.Origin) * 0.5f;
            BJJStage.Origin = onMat - Quaternion.Euler(0f, BJJStage.Yaw, 0f) * guardMid;
            ResetSim(GameStateOps.InitialGameState(NowMs()));
            _lastUpdateTimeMs = NowMs();
        }

        // Keyboard: arrows move (relative to the screen), Q sleeve, W collar,
        // E break; Space / C / X arrive as button edges. Pad: left stick, LT, RT, RB.
        private StandInput HumanStand(InputFrame probe)
        {
            var o = new StandInput();
            var pad = Gamepad.current;
            float mx = 0f, my = 0f; int keys = 0;
            // The on-screen stick is analog; its arrow keys are not added on top.
            Vector2 tm = BJJVirtualKeys.TouchMove;
            if (tm.sqrMagnitude > 0.04f) { mx += tm.x; my += tm.y; }
            else
            {
                mx += (BJJVirtualKeys.Down(Key.RightArrow) ? 1f : 0f) - (BJJVirtualKeys.Down(Key.LeftArrow) ? 1f : 0f);
                my += (BJJVirtualKeys.Down(Key.UpArrow) ? 1f : 0f) - (BJJVirtualKeys.Down(Key.DownArrow) ? 1f : 0f);
            }
            if (BJJVirtualKeys.Down(Key.Q)) keys |= 1;
            if (BJJVirtualKeys.Down(Key.W)) keys |= 2;
            if (BJJVirtualKeys.Down(Key.E)) keys |= 4;
            if (BJJVirtualKeys.Down(Key.A)) keys |= 8;
            if (BJJVirtualKeys.Down(Key.S)) keys |= 16;
            if (BJJVirtualKeys.Down(Key.F)) keys |= 32;
            if (BJJVirtualKeys.Down(Key.V)) keys |= 64;
            o.Frame = BJJVirtualKeys.Down(Key.D);
            if (pad != null)
            {
                Vector2 ls = pad.leftStick.ReadValue();
                if (ls.sqrMagnitude > 0.04f) { mx += ls.x; my += ls.y; }
            }
            float mm = Mathf.Sqrt(mx * mx + my * my);
            if (mm > 1f) { mx /= mm; my /= mm; }
            int edges = keys & ~_standKeysPrev;
            _standKeysPrev = keys;
            o.Sleeve = (edges & 1) != 0; o.Collar = (edges & 2) != 0; o.Break = (edges & 4) != 0;
            o.Stance = (edges & 8) != 0; o.Snap = (edges & 16) != 0; o.Sweep = (edges & 32) != 0; o.Imanari = (edges & 64) != 0;
            o.Sprawl = (probe.ButtonEdges & ButtonBit.BtnRelease) != ButtonBit.None;
            o.Shoot  = (probe.ButtonEdges & ButtonBit.BtnBase)    != ButtonBit.None;
            o.Pull   = (probe.ButtonEdges & ButtonBit.BtnBreath)  != ButtonBit.None;

            // Screen-relative movement → rig frame → mat frame.
            Camera cam = Camera.main;
            Vector3 right = Vector3.right, fwd = Vector3.forward;
            if (cam != null)
            {
                right = cam.transform.right; right.y = 0f; right.Normalize();
                fwd = cam.transform.forward; fwd.y = 0f; fwd.Normalize();
            }
            Vector3 v = Quaternion.Euler(0f, BJJStage.Yaw, 0f) * (right * mx + fwd * my);
            o.MoveX = v.x; o.MoveZ = v.z;
            return o;
        }

        private void TickStanding(float realDt, InputFrame probe, long now)
        {
            var human = Lifecycle.SelectedRole;
            float skill = Provider != null ? Provider.AiSkill : 0.5f;
            StandInput white = human == PlayerRole.Bottom ? HumanStand(probe) : StandOps.AiInput(_stand, MatchSide.White, now, skill);
            StandInput blue  = human == PlayerRole.Top    ? HumanStand(probe) : StandOps.AiInput(_stand, MatchSide.Blue,  now, skill);
            bool standLesson = Tutorial && Course == 6;
            if (standLesson) blue = TutorialStandOpponent(now);
            // Easy mode: while おまかせ is held, a good fighter's choices are made for the player.
            if (AssistHeld && !standLesson)
            {
                if (human == PlayerRole.Bottom) white = StandOps.AiInput(_stand, MatchSide.White, now, 0.75f);
                else if (human == PlayerRole.Top) blue = StandOps.AiInput(_stand, MatchSide.Blue, now, 0.75f);
            }

            if (!AssistHeld && human != PlayerRole.Spectate)
                EchoStand(human == PlayerRole.Bottom ? white : blue, _stand, human == PlayerRole.Bottom, now);

            _standEvents.Clear();
            _stand = StandOps.Step(_stand, white, blue, now, realDt, _standEvents);
            if (_stand.Phase == StandPhase.Neutral) ShowStanding(false);

            _calls.Clear();
            Match = MatchOps.Step(Match, NoEvents, realDt, WhiteIsBottom, _calls);
            for (int i = 0; i < _standEvents.Count; i++)
            {
                Match = MatchOps.ApplyStand(Match, _standEvents[i], _calls);
                TellStand(_standEvents[i]);
                PlayStandEvent(_standEvents[i]);
                if (standLesson) TutorialStandEvent(_standEvents[i]);
            }
            if (standLesson && L == 0 && _tutNextAt <= 0f
                && _stand.White.Sleeve.State == StandGripState.Held && _stand.White.Collar.State == StandGripState.Held)
            {
                TutorialDone("袖と襟を取った");
                _tutNextAt = Time.unscaledTime + 2.2f;
            }
            LastStandEvents = _standEvents.ToArray();
            for (int i = 0; i < _calls.Count; i++) Call(_calls[i]);

            if (Match.Over) { Lifecycle.EndSession(LifecycleEndReason.MatchDecided); return; }

            // The takedown / guard pull has played out: the ground exchange starts.
            if (_rolling) ShowRoll(false);
            if (_stand.Phase == StandPhase.Resolving && (_rolling ? RollDone : (_player == null || _player.Finished)))
            {
                _rolling = false;
                bool actorOnBottom = !_stand.ActorEndsOnTop;
                EnterGround(_stand.Actor == MatchSide.White ? actorOnBottom : !actorOnBottom);
                // Pulled with both grips: closed guard. Pulled off a single grip:
                // the legs never close, the open-guard exchange starts with that grip.
                if (actorOnBottom)
                {
                    StandFighter puller = _stand.Actor == MatchSide.White ? _stand.White : _stand.Blue;
                    bool sl = puller.Sleeve.State == StandGripState.Held, co = puller.Collar.State == StandGripState.Held;
                    if (_stand.LegEntry)
                    {
                        // Show the guard this frame: the roll ends on exactly this picture.
                        EnterOpenGuardFormed(OpenGuardKind.Saddle);
                        ShowOpenGuard(NowMs());
                    }
                    else if (!(sl && co)) EnterOpenGuard(sl ? 1 : 0, co);
                }
            }
        }

        public StandEvent[] LastStandEvents { get; private set; } = System.Array.Empty<StandEvent>();

        // Tutorial 7: the opponent stands still, except where the lesson needs something from it:
        // a low stance to snap down, a shot to stuff, a grip to break.
        private long _tutStandActMs;
        private StandInput TutorialStandOpponent(long now)
        {
            var o = new StandInput();
            if (_stand.Phase != StandPhase.Neutral || _tutNextAt > 0f) return o;
            StandFighter me = _stand.Blue, you = _stand.White;
            float gap = Mathf.Max(_stand.Gap, 0.01f);
            float dx = (you.X - me.X) / gap, dz = (you.Z - me.Z) / gap;
            if (L == 2) { if (!me.Low && now >= me.StanceLockMs) o.Stance = true; }
            else if (L == 6)
            {
                if (gap > 1.3f) { o.MoveX = dx; o.MoveZ = dz; }
                else if (now - _tutStandActMs > 2500) { o.Shoot = true; _tutStandActMs = now; }
            }
            else if (L == 7)
            {
                if (gap > StandOps.GripRange * 0.85f) { o.MoveX = dx; o.MoveZ = dz; }
                else if (me.Sleeve.State == StandGripState.None && now - _tutStandActMs > 1200) { o.Sleeve = true; _tutStandActMs = now; }
            }
            return o;
        }

        private void TutorialStandEvent(StandEvent e)
        {
            if (_tutNextAt > 0f) return;
            bool mine = e.By == MatchSide.White;
            bool ok = false, ends = false;
            switch (e.Kind)
            {
                case StandEventKind.Takedown:
                    ends = true;
                    ok = mine && ((L == 1 && e.Attack == StandAttack.DoubleLeg) || (L == 2 && e.Attack == StandAttack.SnapDown)
                               || (L == 3 && e.Attack == StandAttack.FootSweep) || (L == 5 && e.Attack == StandAttack.Imanari));
                    break;
                case StandEventKind.GuardPulled: ends = true; ok = mine && L == 4; break;
                case StandEventKind.LegEntry: ends = true; ok = mine && L == 5; break;
                case StandEventKind.ShotStuffed: if (L == 6 && !mine) { ends = true; ok = true; } break;
                case StandEventKind.GripBroken: if (L == 7 && mine) { ends = true; ok = true; } break;
                case StandEventKind.OutOfBounds: ends = true; break;
            }
            if (!ends) return;
            if (ok) TutorialDone(StandLessonNames[L]);
            else CurrentNotice = new Notice { Verdict = -1, Title = "もう一度", Next = "左の手順を上から順に", Until = Time.unscaledTime + 2.2f };
            _tutNextAt = Time.unscaledTime + 2.2f;
        }

        // Tutorial 7: the lesson's procedure, read off the standing state (the human is white).
        public ProtoLine[] StandLessonLines()
        {
            StandFighter I = _stand.White, O = _stand.Blue;
            float gap = _stand.Gap;
            bool sl = I.Sleeve.State == StandGripState.Held, co = I.Collar.State == StandGripState.Held;
            bool near = gap <= StandOps.GripRange, mid = gap <= StandOps.ShotRange;
            bool going = _stand.Phase != StandPhase.Neutral && _stand.Actor == MatchSide.White;
            bool incoming = _stand.Phase == StandPhase.ShotIncoming && _stand.Actor == MatchSide.Blue;
            string walk = BJJVirtualKeys.LastDevice == InputDeviceKind.Keyboard ? "矢印キー" : "スティック";
            ProtoStep S(string label, string key, bool done, string why) => new ProtoStep { Label = label, Key = key, Done = done, Why = why };
            ProtoStep close = S(walk + "で近間まで近づく", "", near || going, "袖と襟は 1 m 以内でないと届かない");
            ProtoStep sleeve = S("袖をつかむ", "Q", sl || going, "1 回押して 0.4 秒待つ。もう一度押すと離してしまう");
            ProtoStep collar = S("襟をつかむ", "W", co || going, "襟は投げと引き落としの起点。これも 1 回押して待つ");
            ProtoLine line;
            switch (L)
            {
                case 0: line = new ProtoLine { Name = StandLessonNames[0], Goal = "組み手がすべての起点になる", Steps = new[] { close, sleeve, collar } }; break;
                case 1: line = new ProtoLine { Name = StandLessonNames[1], Goal = "脚を取って倒す（2 点）", Steps = new[]
                {
                    S(walk + "で中間まで近づく", "", mid || going, "1.6 m 以内から入れる。遠いほど相手に切る時間を与える"),
                    S("タックルに入る", "Space", going, "相手が手を伸ばした瞬間や、高い構えのときが入りやすい"),
                }}; break;
                case 2: line = new ProtoLine { Name = StandLessonNames[2], Goal = "頭を引き落として倒す（2 点）", Steps = new[]
                {
                    close, collar,
                    S("引き落とす", "S", going, "相手が低い構えのときだけ効く。高い構えには不発"),
                }}; break;
                case 3: line = new ProtoLine { Name = StandLessonNames[3], Goal = "足を払って倒す（2 点）", Steps = new[]
                {
                    close, sleeve, collar,
                    S("足を払う", "F", going, "袖と襟の両方が要る。歩いている相手や高い構えに効く"),
                }}; break;
                case 4: line = new ProtoLine { Name = StandLessonNames[4], Goal = "自分から下になってガードで戦う", Steps = new[]
                {
                    close, sleeve, collar,
                    S("引き込む", "C", going, "袖と襟の両方を持って引き込むとクローズドガード。片方だけならオープンガードになる"),
                }}; break;
                case 5: line = new ProtoLine { Name = StandLessonNames[5], Goal = "転がって足に絡み、サドルに入る", Steps = new[]
                {
                    S(walk + "で中間まで近づく（近すぎない）", "", (mid && gap >= StandOps.ImanariMinGap) || going, "0.9〜1.6 m の間合いから入る"),
                    S("イマナリロール", "V", going, "相手に襟を持たれていると止められやすい"),
                }}; break;
                case 6: line = new ProtoLine { Name = StandLessonNames[6], Goal = "相手のタックルを止める", Steps = new[]
                {
                    S("相手が入ってくるのを待つ", "", incoming, "画面下に「タックルが来る！」と出る"),
                    S("腰を引いて切る", "X", false, "出てから猶予の間に押す。低い構えだと猶予が長くなる"),
                }}; break;
                default: line = new ProtoLine { Name = StandLessonNames[7], Goal = "握られたままにしない", Steps = new[]
                {
                    S("相手が袖を握るのを待つ", "", O.Sleeve.State == StandGripState.Held, "握りは時間がたつほど深くなり、切りにくくなる"),
                    S("握りを切る", "E", false, "握られた直後に切る。深い握りは下がりながら切る"),
                }}; break;
            }
            return new[] { line };
        }

        // The sequences are authored with the rig's bottom body as the performer.
        // The Imanari roll is driven here, not by the sequence player: it starts from the
        // distance the fighters are really at. The stage is re-seated so that the opponent
        // does not move when the roll's own frame (opponent at z = −0.25) takes over.
        private bool _rolling;
        private long _rollStartMs, _rollMissMs;
        private float _rollGap, _rollWindowMs;
        private const float RollEntry = 0.38f, RollRestMs = 900f, RollMissEnd = 0.80f;

        private void StartRoll(MatchSide by)
        {
            if (_player != null) _player.Stop();
            StandFighter fb = by == MatchSide.Blue ? _stand.Blue : _stand.White, ft = by == MatchSide.Blue ? _stand.White : _stand.Blue;
            Vector3 pb = new Vector3(fb.X, 0f, fb.Z), pt = new Vector3(ft.X, 0f, ft.Z);
            Vector3 axis = pb - pt;
            _rollGap = Mathf.Max(axis.magnitude, 0.01f);
            axis /= _rollGap;
            BJJStage.Yaw = Mathf.Atan2(axis.x, axis.z) * Mathf.Rad2Deg;
            BJJStage.Origin = pt + axis * 0.25f;
            _rolling = true; _rollStartMs = NowMs(); _rollMissMs = 0;
            _rollWindowMs = Mathf.Max(350f, _stand.ShotWindowMs);
            ShowRoll(true);
        }

        // 0 → RollEntry while the defender can still answer, then the rest of the roll.
        private float RollProgress()
        {
            float e = NowMs() - _rollStartMs;
            float p = e < _rollWindowMs ? RollEntry * e / _rollWindowMs
                                        : RollEntry + (1f - RollEntry) * (e - _rollWindowMs) / RollRestMs;
            if (_rollMissMs > 0)
            {
                float since = NowMs() - _rollMissMs;
                float at = RollEntry * (_rollMissMs - _rollStartMs) / _rollWindowMs;
                p = at + (1f - RollEntry) * since / RollRestMs;
                return Mathf.Min(p, RollMissEnd);
            }
            return Mathf.Clamp01(p);
        }

        private bool RollDone => !_rolling || RollProgress() >= (_rollMissMs > 0 ? RollMissEnd : 1f);

        private void ShowRoll(bool snap)
        {
            if (_rig == null) _rig = GetComponent<BJJPoseRig>();
            if (_rig == null) return;
            float miss = _rollMissMs > 0 ? Mathf.Clamp01((NowMs() - _rollMissMs) / 300f) : 0f;
            _rig.SetPoseOverride(BJJPose.ComputeImanariRollPoses(Time.time * 1000f, RollProgress(), _rollGap, miss), snap);
        }

        private void PlayStandEvent(StandEvent e)
        {
            if (_player == null) _player = GetComponent<BJJSequencePlayer>();
            if (_player == null) return;
            switch (e.Kind)
            {
                case StandEventKind.ShotStarted:
                {
                    // When the models trade rig bodies the springs hold the other
                    // athlete's pose: snap instead of easing out of it.
                    bool traded = _binder != null && _binder.Swap != (e.By == MatchSide.Blue);
                    SetSwap(e.By == MatchSide.Blue);
                    if (e.Attack == StandAttack.Imanari) { StartRoll(e.By); break; }
                    // The snap-down and the foot sweep borrow the double leg until they have their own.
                    string id = "double_leg";
                    var seq = BJJSequences.ById(id);
                    _player.Loop = false; _player.Speed = 2f;
                    _player.PlayFrom(SequenceIndex(id), BJJSequences.StepStartMs(seq, 1), traded);
                    break;
                }
                case StandEventKind.ShotStuffed:
                    if (e.Attack != StandAttack.Imanari) _player.Stop();
                    else if (_rolling) _rollMissMs = NowMs();
                    break;
                case StandEventKind.Takedown:
                    _player.Speed = 1.5f;
                    break;
                case StandEventKind.GuardPulled:
                {
                    bool traded = _binder != null && _binder.Swap != (e.By == MatchSide.Blue);
                    SetSwap(e.By == MatchSide.Blue);
                    var seq = BJJSequences.ById("guard_pull");
                    _player.Loop = false; _player.Speed = 1.5f;
                    _player.PlayFrom(SequenceIndex("guard_pull"), BJJSequences.StepStartMs(seq, 1), traded);
                    break;
                }
            }
        }

        // ---------------------------------------------------------------------
        // Open-guard exchange (open_guard_v1)
        // ---------------------------------------------------------------------

        private enum OgNext { None, Flip, Stand, Closed, Pin, Back, Lesson }

        // Tutorial courses 2 and 3: the lesson's guard. A guard that can be built from nothing
        // starts with nothing held (building it is part of the lesson); the others start formed.
        private void StartOpenGuardLesson()
        {
            EnterGround(true);
            if (Course == 2)
            {
                OgLesson ls = OgLessons[L];
                if (OpenGuardTable.Of(ls.Kind).FromScratch) EnterOpenGuard(0, false);
                else EnterOpenGuardFormed(ls.Kind);
            }
            else EnterOpenGuardFormed(OpenGuardTable.All[L].Kind);
        }

        // Tutorial course 2: only the lesson's guard and the lesson's technique can be started.
        private OpenGuardBottomAction TutorialOpenBottom(OpenGuardBottomAction b, long now)
        {
            OgLesson ls = OgLessons[L];
            if (b.Act == OpenGuardBottomAct.Enter)
                return System.Array.IndexOf(OpenGuardOps.Enterable(_og, now), ls.Kind) >= 0
                    ? OpenGuardBottomAction.Enter(ls.Kind) : OpenGuardBottomAction.None;
            if (b.Act == OpenGuardBottomAct.Attack)
                return _og.Kind == ls.Kind ? OpenGuardBottomAction.Attack(ls.Tech) : OpenGuardBottomAction.None;
            if (b.Act == OpenGuardBottomAct.StandUp) return OpenGuardBottomAction.None;
            return b;
        }
        private bool _openGuard;
        private OpenGuardState _og;
        private OgNext _ogNext;
        private long _ogNextAtMs;
        private int _ogKeysPrev;
        private readonly System.Collections.Generic.List<OpenGuardEvent> _ogEvents = new System.Collections.Generic.List<OpenGuardEvent>(4);

        public bool OpenGuardActive => Mode == GameMode.Match && _openGuard;
        public OpenGuardState OpenGuard => _og;
        public OpenGuardEvent[] LastOpenGuardEvents { get; private set; } = System.Array.Empty<OpenGuardEvent>();

        private void EnterOpenGuard(int sleeves, bool collar)
        {
            _openGuard = true;
            _ogNext = OgNext.None;
            _og = OpenGuardOps.Initial(NowMs(), sleeves, collar);
            _ogKeysPrev = ~0;   // keys held on entry do not fire
            _ogPending = 0;
            if (_player == null) _player = GetComponent<BJJSequencePlayer>();
            if (_player != null) _player.Stop();
        }

        // Straight into a formed guard (an Imanari roll lands in the saddle).
        private void EnterOpenGuardFormed(OpenGuardKind kind)
        {
            EnterOpenGuard(0, false);
            _og = OpenGuardOps.InitialFormed(NowMs(), kind);
        }

        // Keys follow open_guard_v1 §7. A move runs by itself once started, so
        // only key presses (edges) issue actions.
        private int OpenGuardKeys()
        {
            int k = 0;
            if (BJJVirtualKeys.Down(Key.Q)) k |= 1 << 0;
            if (BJJVirtualKeys.Down(Key.W)) k |= 1 << 1;
            if (BJJVirtualKeys.Down(Key.E)) k |= 1 << 2;
            if (BJJVirtualKeys.Down(Key.R)) k |= 1 << 3;
            if (BJJVirtualKeys.Down(Key.F)) k |= 1 << 4;
            if (BJJVirtualKeys.Down(Key.C)) k |= 1 << 5;
            if (BJJVirtualKeys.Down(Key.Space)) k |= 1 << 6;
            if (BJJVirtualKeys.Down(Key.V)) k |= 1 << 7;
            if (BJJVirtualKeys.Down(Key.B)) k |= 1 << 8;
            if (BJJVirtualKeys.Down(Key.UpArrow)) k |= 1 << 9;
            if (BJJVirtualKeys.Down(Key.X)) k |= 1 << 10;
            if (BJJVirtualKeys.Down(Key.S)) k |= 1 << 11;
            if (BJJVirtualKeys.Down(Key.A)) k |= 1 << 12;
            if (BJJVirtualKeys.Down(Key.D)) k |= 1 << 13;
            if (BJJVirtualKeys.Down(Key.Z)) k |= 1 << 14;
            if (BJJVirtualKeys.Down(Key.G)) k |= 1 << 15;
            return k;
        }

        private OpenGuardBottomAction HumanOpenBottom(int e, long now)
        {
            // While being passed, the retention answers (open_guard_v1 §12): read the pass, pick the answer.
            if (OpenGuardOps.Passing(_og))
            {
                if ((e & 1 << 12) != 0) return OpenGuardBottomAction.Retain(OpenGuardRetention.Frame);
                if ((e & 1 << 11) != 0) return OpenGuardBottomAction.Retain(OpenGuardRetention.HipEscape);
                if ((e & 1 << 13) != 0) return OpenGuardBottomAction.Retain(OpenGuardRetention.KneeShield);
                if ((e & 1 << 14) != 0) return OpenGuardBottomAction.Retain(OpenGuardRetention.LegPummel);
                if ((e & 1 << 10) != 0) return OpenGuardBottomAction.Retain(OpenGuardRetention.Invert);
                if ((e & 1 << 15) != 0) return OpenGuardBottomAction.Retain(OpenGuardRetention.GripBreak);
            }
            if ((e & 1 << 0) != 0) return OpenGuardBottomAction.Take(OpenGuardGrip.Sleeve);
            if ((e & 1 << 1) != 0) return OpenGuardBottomAction.Take(OpenGuardGrip.Collar);
            if ((e & 1 << 2) != 0) return OpenGuardBottomAction.Take(OpenGuardGrip.Ankle);
            if ((e & 1 << 3) != 0) return OpenGuardBottomAction.Take(OpenGuardGrip.Underhook);
            if ((e & (1 << 4 | 1 << 5)) != 0)
            {
                // F: the first guard on offer; C: the next one (changing guard).
                OpenGuardKind[] can = OpenGuardOps.Enterable(_og, now);
                if (can.Length == 0) return OpenGuardBottomAction.None;
                return OpenGuardBottomAction.Enter(can[(e & 1 << 5) != 0 && can.Length > 1 ? 1 : 0]);
            }
            if ((e & 1 << 6) != 0) return OpenGuardBottomAction.Attack(0);
            if ((e & 1 << 7) != 0) return OpenGuardBottomAction.Attack(1);
            if ((e & 1 << 8) != 0) return OpenGuardBottomAction.Attack(2);
            if ((e & 1 << 9) != 0) return OpenGuardBottomAction.StandUp;
            return OpenGuardBottomAction.None;
        }

        private static OpenGuardTopAction HumanOpenTop(int e)
        {
            if ((e & 1 << 10) != 0) return OpenGuardTopAction.Strip;
            if ((e & 1 << 4) != 0) return OpenGuardTopAction.Clear;
            if ((e & 1 << 6) != 0) return OpenGuardTopAction.Pass;
            if ((e & 1 << 7) != 0) return OpenGuardTopAction.PassAlt;
            if ((e & 1 << 1) != 0) return OpenGuardTopAction.Base;
            if ((e & 1 << 11) != 0) return OpenGuardTopAction.Posture;
            return OpenGuardTopAction.None;
        }

        private void TickOpenGuard(float realDt, long now)
        {
            // A result is on screen for a moment, then the match moves on.
            if (_ogNext != OgNext.None)
            {
                ShowOpenGuard(now);
                if (now < _ogNextAtMs) return;
                OgNext next = _ogNext;
                _ogNext = OgNext.None;
                if (next == OgNext.Lesson) { StartMatch(); return; }
                if (next == OgNext.Stand) EnterStanding();
                else if (next == OgNext.Pin) { EnterGround(WhiteIsBottom); EnterPin(PinPosition.SideControl, 0); }
                else if (next == OgNext.Back)
                {
                    // The guard player took the back: they are the one on top of the pin now, and already have the 4.
                    EnterGround(!WhiteIsBottom); EnterPin(PinPosition.Back, PinOps.ScoreBit(PinPosition.Back));
                }
                else EnterGround(next == OgNext.Flip ? !WhiteIsBottom : WhiteIsBottom);
                Call(new RefCall { Kind = RefCallKind.Combate });
                return;
            }

            PlayerRole human = Lifecycle.SelectedRole;
            bool humanBottom = (human == PlayerRole.Bottom) == WhiteIsBottom && human != PlayerRole.Spectate;
            bool humanTop = human != PlayerRole.Spectate && !humanBottom;
            float skill = Provider != null ? Provider.AiSkill : 0.5f;
            int keys = OpenGuardKeys();
            int fresh = keys & ~_ogKeysPrev;
            int edges = Buffered(fresh, ref _ogPending, ref _ogPendingAt);
            _ogKeysPrev = keys;
            // In the tutorial the other side does nothing.
            OpenGuardBottomAction b = humanBottom ? HumanOpenBottom(edges, now)
                                    : Tutorial ? OpenGuardBottomAction.None : OpenGuardOps.BottomAi(_og, now, skill);
            OpenGuardTopAction t = humanTop ? HumanOpenTop(edges)
                                 : Tutorial ? OpenGuardTopAction.None : OpenGuardOps.TopAi(_og, now, skill);
            if (Tutorial && Course == 2 && humanBottom) b = TutorialOpenBottom(b, now);
            if (humanBottom)
            {
                bool can = OpenGuardOps.CanBottom(_og, b, now);
                if (can) EchoOk(OpenGuardOps.ActionName(_og, b));
                else if (fresh != 0)
                    EchoRefused(b.Act == OpenGuardBottomAct.None ? "" : OpenGuardOps.ActionName(_og, b), OpenGuardOps.WhyNotBottom(_og, b, now));
                if (!can) b = OpenGuardBottomAction.None;
            }
            if (humanTop)
            {
                bool can = OpenGuardOps.CanTop(_og, t, now);
                if (can) EchoOk(OpenGuardOps.ActionName(_og, t));
                else if (fresh != 0)
                    EchoRefused(t == OpenGuardTopAction.None ? "" : OpenGuardOps.ActionName(_og, t), OpenGuardOps.WhyNotTop(_og, t, now));
                if (!can) t = OpenGuardTopAction.None;
            }
            // Taken up: the press is spent.
            if ((humanBottom && b.Act != OpenGuardBottomAct.None) || (humanTop && t != OpenGuardTopAction.None)) _ogPending = 0;

            _ogEvents.Clear();
            if (Mode == GameMode.Match) _og.Mods = AthleteOps.OpenGuardModsFor(BottomProfile, TopProfile);
            _og = OpenGuardOps.Step(_og, b, t, now, _ogEvents);
            ShowOpenGuard(now);

            _calls.Clear();
            Match = MatchOps.Step(Match, NoEvents, realDt, WhiteIsBottom, _calls);
            Technique sub = default(Technique); bool toSub = false; OpenGuardKind subGuard = OpenGuardKind.None;
            for (int i = 0; i < _ogEvents.Count; i++)
            {
                OpenGuardEvent e = _ogEvents[i];
                Match = MatchOps.ApplyOpenGuard(Match, e, WhiteIsBottom, _calls);
                TellOpenGuard(e);
                if (Tutorial)
                {
                    // Whatever ends the exchange ends the lesson: on to the next one, or again.
                    bool ends = e.Kind == OpenGuardEventKind.Swept || e.Kind == OpenGuardEventKind.BackTaken
                             || e.Kind == OpenGuardEventKind.Passed || e.Kind == OpenGuardEventKind.StoodUp
                             || e.Kind == OpenGuardEventKind.TimedOut || e.Kind == OpenGuardEventKind.ClosedGuardRecovered
                             || e.Kind == OpenGuardEventKind.SubmissionEntered;
                    if (!ends) continue;
                    bool ok = Course == 3 ? e.Kind == OpenGuardEventKind.Passed
                            : e.By == OpenGuardRole.Bottom && e.Kind != OpenGuardEventKind.StoodUp && e.Kind != OpenGuardEventKind.TimedOut
                              && e.Kind != OpenGuardEventKind.Passed;
                    if (ok) TutorialDone(LessonName);
                    else CurrentNotice = new Notice { Verdict = -1, Title = "もう一度", Next = "左の手順を上から順に", Until = Time.unscaledTime + 2.2f };
                    _ogNext = OgNext.Lesson; _ogNextAtMs = now + 2200;
                    continue;
                }
                switch (e.Kind)
                {
                    case OpenGuardEventKind.Swept: Hold(OgNext.Flip, now); break;
                    case OpenGuardEventKind.BackTaken: Hold(OgNext.Back, now); break;
                    case OpenGuardEventKind.Passed: Hold(OgNext.Pin, now); break;
                    case OpenGuardEventKind.StoodUp:
                    case OpenGuardEventKind.TimedOut: Hold(OgNext.Stand, now - 900); break;
                    case OpenGuardEventKind.ClosedGuardRecovered: Hold(OgNext.Closed, now - 900); break;
                    case OpenGuardEventKind.SubmissionEntered:
                        if (e.HasSimTechnique) { sub = e.Submission; subGuard = e.Guard; toSub = true; }
                        else Hold(OgNext.Closed, now);
                        break;
                }
            }
            LastOpenGuardEvents = _ogEvents.ToArray();
            for (int i = 0; i < _calls.Count; i++) Call(_calls[i]);
            if (Match.Over) { _openGuard = false; Lifecycle.EndSession(LifecycleEndReason.MatchDecided); return; }
            if (toSub)
            {
                // The submission fight is posed on the closed-guard rig and reads the sim's stamina.
                _openGuard = false;
                if (_rig != null) _rig.SetPoseOverride(null);
                StartSubmission(sub);
                // The exchange stops here and the fight over the hold begins
                // (TickSubmission runs while the session is ended).
                FinishSequenceId = OpenGuardFinishId(subGuard, sub);
                Lifecycle.EndSession(LifecycleEndReason.TechniqueFinished);
            }
        }

        private void Hold(OgNext next, long now)
        {
            _ogNext = next;
            _ogNextAtMs = now + 1200;
            if (next == OgNext.Stand || next == OgNext.Flip) Call(new RefCall { Kind = RefCallKind.Parou });
        }

        // The picture for the exchange: the guard's pose, driven by how far the
        // technique or the pass has come. The rig's springs ease between them.
        private void ShowOpenGuard(long now)
        {
            if (_rig == null) _rig = GetComponent<BJJPoseRig>();
            if (_rig == null) return;
            OpenGuardView v = OpenGuardOps.View(_og, now);
            OpenGuardKind kind = v.Kind != OpenGuardKind.None ? v.Kind
                               : v.EnterTarget != OpenGuardKind.None ? v.EnterTarget
                               : v.LastKind != OpenGuardKind.None ? v.LastKind : OpenGuardKind.DeLaRiva;
            float t = Time.time * 1000f, p = v.Progress, pass = v.PassProgress;
            OpenGuardTechnique tech = v.Technique;
            ScenePoses poses;
            // Every guard has its own way of being passed (BJJPose: PassMid).
            bool passing = pass > 0f;
            switch (kind)
            {
                case OpenGuardKind.Spider:
                    poses = BJJPose.ComputeSpiderGuardPoses(t, tech == OpenGuardTechnique.SpiderSweep ? p : 0f,
                                                            tech == OpenGuardTechnique.Triangle ? p : 0f, pass);
                    break;
                case OpenGuardKind.Lasso:
                    poses = BJJPose.ComputeLassoGuardPoses(t, tech == OpenGuardTechnique.LassoSweep ? p : 0f,
                                                           tech == OpenGuardTechnique.Omoplata ? p : 0f, pass);
                    break;
                case OpenGuardKind.Butterfly:
                    poses = passing ? BJJPose.ComputeButterflyGuardPoses(t, 0f, pass)
                                    : BJJPose.ComputeButterflyGuardPoses(t, tech == OpenGuardTechnique.ButterflySweep ? p : 0f);
                    break;
                case OpenGuardKind.CollarSleeve:
                    poses = passing ? BJJPose.ComputeCollarSleeveGuardPoses(t, 0f, pass)
                          : tech == OpenGuardTechnique.Omoplata && p > 0.3f ? BJJPose.ComputeLassoGuardPoses(t, 0f, p)
                          : BJJPose.ComputeCollarSleeveGuardPoses(t, tech == OpenGuardTechnique.Triangle ? p : 0f);
                    break;
                case OpenGuardKind.ReverseDeLaRiva:
                    poses = passing ? BJJPose.ComputeReverseDlrGuardPoses(t, 0f, pass)
                                    : BJJPose.ComputeReverseDlrGuardPoses(t, tech == OpenGuardTechnique.ReverseDeLaRivaSweep ? p : 0f);
                    break;
                case OpenGuardKind.HalfGuard:
                    poses = passing ? BJJPose.ComputeHalfGuardPoses(t, 0f, pass)
                          : tech == OpenGuardTechnique.HalfGuardSweep && p > 0.35f ? BJJPose.ComputeButterflyGuardPoses(t, p)
                          : BJJPose.ComputeHalfGuardPoses(t, tech == OpenGuardTechnique.CloseGuard ? p : 0f);
                    break;
                case OpenGuardKind.XGuard:
                    poses = passing ? BJJPose.ComputeXGuardPoses(t, 0f, pass)
                                    : BJJPose.ComputeXGuardPoses(t, tech == OpenGuardTechnique.XGuardSweep ? p : 0f);
                    break;
                case OpenGuardKind.Saddle:
                    poses = passing ? BJJPose.ComputeSaddlePoses(t, 0f, 0f, pass)
                                    : BJJPose.ComputeSaddlePoses(t, tech == OpenGuardTechnique.SaddleSweep ? p : 0f,
                                                                 tech == OpenGuardTechnique.StraightAnkleLock ? p : 0f);
                    break;
                case OpenGuardKind.SingleLegX:
                    poses = passing ? BJJPose.ComputeSingleXPoses(t, 0f, 0f, pass)
                                    : BJJPose.ComputeSingleXPoses(t, tech == OpenGuardTechnique.SingleLegXSweep ? p : 0f,
                                                                  tech == OpenGuardTechnique.StraightAnkleLock ? p : 0f);
                    break;
                default:
                    poses = tech == OpenGuardTechnique.Berimbolo
                        ? BJJPose.ComputeBerimboloPoses(t, p)
                        : BJJPose.ComputeDlrGuardPoses(t, tech == OpenGuardTechnique.DeLaRivaSweep ? p : 0f, pass);
                    break;
            }
            _rig.SetPoseOverride(poses, false);
        }

        // ---------------------------------------------------------------------
        // Notices: what just happened, whether it went the human's way, and
        // what to do next. One at a time, centre top, a couple of seconds.
        // ---------------------------------------------------------------------

        public struct Notice
        {
            public int Verdict;      // +1 went the human's way, −1 against, 0 neutral / warning
            public string Title, Next;
            public string Cause;     // why it went against the human (shown under the title)
            public float Until;
            public bool Live => Time.unscaledTime < Until && !string.IsNullOrEmpty(Title);
        }
        public Notice CurrentNotice { get; private set; }
        const float NoticeHoldS = 2.8f;

        MatchSide HumanSide => Lifecycle.SelectedRole == PlayerRole.Bottom ? MatchSide.White : MatchSide.Blue;
        MatchSide BottomSide => WhiteIsBottom ? MatchSide.White : MatchSide.Blue;
        MatchSide TopSide => WhiteIsBottom ? MatchSide.Blue : MatchSide.White;

        // An outcome. actorText is what the one who did it reads, otherText what
        // the other one reads; success is from the actor's side.
        // actorCause: why the actor's move failed (success = false), in the words of CauseX below.
        // The other side's loss is explained from what the human pressed (LossCause).
        private void Tell(MatchSide actor, bool success, string actorText, string otherText, string actorNext, string otherNext,
                          string actorCause = null)
        {
            var n = new Notice { Until = Time.unscaledTime + NoticeHoldS };
            if (Lifecycle.SelectedRole == PlayerRole.Spectate)
            {
                n.Title = BJJFinishDirector.SideLabel(actor) + "　" + actorText + (success ? "" : "（失敗）");
                n.Next = "";
            }
            else if (actor == HumanSide)
            {
                n.Verdict = success ? 1 : -1;
                n.Title = (success ? "成功　" : "失敗　") + actorText;
                n.Next = actorNext;
                if (!success) n.Cause = actorCause;
            }
            else
            {
                n.Verdict = success ? -1 : 1;
                n.Title = (success ? "" : "成功　") + otherText;
                n.Next = otherNext;
                if (success) n.Cause = LossCause(null);
            }
            CurrentNotice = n;
        }

        // ---------------------------------------------------------------------
        // Why it failed, and whether a press counted (match_rules_v1 §1.2).
        //
        // Four causes, always in the same words, so a loss can be told apart:
        //   入力なし   the button that was lit was never pressed
        //   手順       another button was pressed / the conditions were not there
        //   タイミング  pressed, but too late
        //   相手       done right, and the opponent stopped it
        // ---------------------------------------------------------------------

        static string CauseNoInput(string d) => "入力なし　" + d;
        static string CauseProcedure(string d) => "手順　" + d;
        static string CauseTiming(string d) => "タイミング　" + d;
        static string CauseOpponent(string d) => "相手　" + d;

        // The lit button ("press this now") and what the human did about it.
        private Key? _litKey; private float _litAt = -10f;
        private bool _litPressed, _litOther;
        private int _echoKeysPrev;
        static readonly Key[] EchoKeys =
        {
            Key.Q, Key.W, Key.E, Key.R, Key.A, Key.S, Key.D, Key.F, Key.G, Key.Z, Key.X, Key.C, Key.V, Key.B, Key.Space, Key.O,
        };

        private void TrackLit(Key? lit)
        {
            int keys = 0;
            for (int i = 0; i < EchoKeys.Length; i++) if (BJJVirtualKeys.Down(EchoKeys[i])) keys |= 1 << i;
            int edges = keys & ~_echoKeysPrev;
            _echoKeysPrev = keys;
            if (lit.HasValue)
            {
                // A new thing to answer starts a new record.
                if (!_litKey.HasValue || _litKey.Value != lit.Value || Time.unscaledTime - _litAt > 1.0f) { _litPressed = false; _litOther = false; }
                _litKey = lit; _litAt = Time.unscaledTime;
                int bit = System.Array.IndexOf(EchoKeys, lit.Value);
                if (bit >= 0 && (keys & 1 << bit) != 0) _litPressed = true;
                if ((edges & ~(bit >= 0 ? 1 << bit : 0)) != 0) _litOther = true;
            }
        }

        // The cause of a loss the human could have answered: from the lit button and the presses.
        // fallback: the cause when nothing was lit (no chance to answer, or the answer is not a button).
        private string LossCause(string fallback)
        {
            if (!_litKey.HasValue || Time.unscaledTime - _litAt > 1.2f) return fallback;
            string key = BJJVirtualKeys.Glyph(_litKey.Value.ToString());
            if (_litPressed) return CauseTiming(key + " は押せていたが、間に合わなかった");
            if (_litOther) return CauseProcedure("違うボタンを押した（光っていたのは " + key + "）");
            return CauseNoInput("光っていた " + key + " を押していない");
        }

        // Whether the last press counted. Ok: +1 taken, −1 refused.
        public struct InputEcho
        {
            public int Ok; public string Text; public float Until;
            public bool Live => Time.unscaledTime < Until && !string.IsNullOrEmpty(Text);
        }
        public InputEcho CurrentEcho { get; private set; }
        // A refusal waits for the press buffer: the press may still be taken a moment later.
        private string _echoRefused; private float _echoRefusedAt;

        private void EchoOk(string what)
        {
            _echoRefused = null;
            CurrentEcho = new InputEcho { Ok = 1, Text = "入力 ○　" + what, Until = Time.unscaledTime + 1.3f };
        }

        private void EchoNo(string what, string why, bool afterBuffer)
        {
            string text = "入力 ✕　" + what + "　— " + why;
            if (afterBuffer) { _echoRefused = text; _echoRefusedAt = Time.unscaledTime + PressBufferS; }
            else { _echoRefused = null; CurrentEcho = new InputEcho { Ok = -1, Text = text, Until = Time.unscaledTime + 2.2f }; }
        }

        // A press that was not taken. what "" = a button with no use here; why "" = no reason known.
        private void EchoRefused(string what, string why)
        {
            if (string.IsNullOrEmpty(what)) { EchoNo("このボタン", "いまの場面では使わない", false); return; }
            EchoNo(what, string.IsNullOrEmpty(why) ? "いまは出せない" : why, true);
        }

        // Standing: StandOps drops a press it cannot use without a word. Say why, from the same rules.
        private void EchoStand(StandInput i, StandState st, bool humanIsWhite, long now)
        {
            StandFighter me = humanIsWhite ? st.White : st.Blue, opp = humanIsWhite ? st.Blue : st.White;
            MatchSide side = humanIsWhite ? MatchSide.White : MatchSide.Blue;
            bool incoming = st.Phase == StandPhase.ShotIncoming && st.Actor != side;
            if (i.Sprawl)
            {
                if (incoming && now >= me.NoSprawlUntilMs) EchoOk("腰を引いて切る");
                else EchoNo("腰を引いて切る", incoming ? "タイミング　体勢が崩れていて、まだ動けない" : "手順　相手の攻めが来ていない", false);
                return;
            }
            if (st.Phase != StandPhase.Neutral)
            {
                if (i.Sleeve || i.Collar || i.Break || i.Shoot || i.Pull || i.Snap || i.Sweep || i.Imanari)
                    EchoNo("この動き", "タイミング　攻防の最中は出せない", false);
                return;
            }
            float gap = st.Gap;
            if (i.Sleeve || i.Collar)
            {
                StandGrip g = i.Sleeve ? me.Sleeve : me.Collar;
                string name = i.Sleeve ? "袖を握る" : "襟を握る";
                if (g.State != StandGripState.None) EchoOk(i.Sleeve ? "袖を離す" : "襟を離す");
                else if (me.Frame) EchoNo(name, "手順　フレームを張っている手では握れない（" + G("D") + " を離す）", false);
                else if (gap > StandOps.GripRange) EchoNo(name, "手順　遠い。もう一歩近づく", false);
                else if (now < g.LockedUntilMs) EchoNo(name, "タイミング　切られた直後で、まだ握れない", false);
                else EchoOk(name);
            }
            else if (i.Break)
            {
                bool held = opp.Sleeve.State == StandGripState.Held || opp.Collar.State == StandGripState.Held;
                if (!held) EchoNo("握りを切る", "手順　相手に握られていない", false);
                else if (now < me.BreakReadyMs) EchoNo("握りを切る", "タイミング　切った直後で、まだ切れない", false);
                else EchoOk("握りを切る");
            }
            else if (i.Pull)
            {
                if (me.Tied) EchoOk("引き込む"); else EchoNo("引き込む", "手順　袖か襟を握ってから", false);
            }
            else if (i.Shoot || i.Snap || i.Sweep || i.Imanari)
            {
                string name = i.Shoot ? "タックル" : i.Snap ? "引き落とし" : i.Sweep ? "足払い" : "イマナリロール";
                if (now < me.NoShotUntilMs) EchoNo(name, "タイミング　体勢が崩れていて、まだ仕掛けられない", false);
                else if (i.Shoot) { if (gap <= StandOps.ShotRange) EchoOk(name); else EchoNo(name, "手順　遠い。もう少し近づく", false); }
                else if (i.Snap) { if (me.Collar.State == StandGripState.Held) EchoOk(name); else EchoNo(name, "手順　襟を握ってから", false); }
                else if (i.Sweep)
                {
                    if (me.Sleeve.State == StandGripState.Held && me.Collar.State == StandGripState.Held) EchoOk(name);
                    else EchoNo(name, "手順　袖と襟の両方を握ってから", false);
                }
                else if (gap > StandOps.ShotRange) EchoNo(name, "手順　遠い。もう少し近づく", false);
                else if (gap < StandOps.ImanariMinGap) EchoNo(name, "手順　近すぎる。少し離れる", false);
                else EchoOk(name);
            }
            else if (i.Stance)
            {
                if (now >= me.StanceLockMs) EchoOk(me.Low ? "高く構える" : "低く構える");
                else EchoNo("構えを変える", "タイミング　変えた直後", false);
            }
        }

        // Closed guard (simple keys): the commit and the cut are the presses that can miss.
        private int _closedEchoPrev;
        private void EchoClosed()
        {
            int keys = (BJJVirtualKeys.Down(Key.Space) ? 1 : 0) | (BJJVirtualKeys.Down(Key.V) ? 2 : 0)
                     | (BJJVirtualKeys.Down(Key.Q) ? 4 : 0) | (BJJVirtualKeys.Down(Key.E) ? 8 : 0) | (BJJVirtualKeys.Down(Key.G) ? 16 : 0);
            int e = keys & ~_closedEchoPrev;
            _closedEchoPrev = keys;
            GameState g = CurrentGameState;
            // A commit pressed a beat early is taken when the window opens: no refusal then.
            if (_echoRefused != null && CurrentInputContext == InputContext.ClosedBottom
                && g.JudgmentWindow.State == JudgmentWindowState.Open) EchoOk("仕掛ける");
            if (e == 0 || !Provider.SimpleKeysActive) return;
            if (CurrentInputContext == InputContext.ClosedBottom)
            {
                if ((e & 3) != 0)
                {
                    JudgmentWindowState w = g.JudgmentWindow.State;
                    if (w == JudgmentWindowState.Open || w == JudgmentWindowState.Opening) EchoOk("仕掛ける");
                    else EchoNo("仕掛ける", "手順　技の機会がまだ来ていない（握って崩してから）", true);
                }
                else if ((e & 16) != 0)
                {
                    if (SimpleKeysOps.CutOn(g, HandSide.L) || SimpleKeysOps.CutOn(g, HandSide.R)) EchoOk("握り直す");
                    else EchoNo("握り直す", "手順　握りを切られていない", false);
                }
            }
            else if (CurrentInputContext == InputContext.ClosedTop)
            {
                if ((e & 1) != 0)
                {
                    bool footOff = g.Bottom.LeftFoot.State == FootState.Unlocked || g.Bottom.RightFoot.State == FootState.Unlocked;
                    if (g.CounterWindow.State == CounterWindowState.Open) EchoOk("カウンター");
                    else if (footOff) EchoOk("パスを仕掛ける");
                    else EchoNo("仕掛ける", "手順　相手の技の機会でも、足が開いた状態でもない", false);
                }
                else if ((e & 12) != 0)
                {
                    bool left = (e & 4) != 0;
                    HandState hs = left ? g.Bottom.LeftHand.State : g.Bottom.RightHand.State;
                    if (hs != HandState.Gripped) EchoNo("握りを切る", "手順　そちらの手には握られていない", false);
                    else if (_cutEchoAt > 0f && Time.time - _cutEchoAt < 3.0f) EchoNo("握りを切る", "タイミング　手が戻るまで待つ（3 秒に 1 回）", false);
                    else { _cutEchoAt = Time.time; EchoOk("握りを切る"); }
                }
            }
        }
        private float _cutEchoAt;

        private void TickEcho()
        {
            if (_echoRefused == null || Time.unscaledTime < _echoRefusedAt) return;
            CurrentEcho = new InputEcho { Ok = -1, Text = _echoRefused, Until = Time.unscaledTime + 2.2f };
            _echoRefused = null;
        }

        // Something is coming at this side: shown only to a human playing it.
        private void Warn(MatchSide target, string title, string next)
        {
            if (Lifecycle.SelectedRole == PlayerRole.Spectate || target != HumanSide) return;
            // An outcome that just came up is not replaced by a warning.
            if (CurrentNotice.Live && CurrentNotice.Verdict != 0 && Time.unscaledTime < CurrentNotice.Until - NoticeHoldS + 1.0f) return;
            CurrentNotice = new Notice { Title = title, Next = next, Until = Time.unscaledTime + NoticeHoldS };
        }

        static string G(string key) => BJJVirtualKeys.Glyph(key);

        static string CounterName(CounterTechnique c)
        {
            switch (c)
            {
                case CounterTechnique.ScissorCounter:     return "シザースイープを潰す";
                case CounterTechnique.TriangleEarlyStack: return "三角絞めを担いで潰す";
                default:                                  return "襟を外して姿勢を戻す";
            }
        }

        // Closed guard (the sim): the bottom attacks, the top counters / cuts / passes.
        private void TellSim(SimEvent ev)
        {
            MatchSide b = BottomSide, t = TopSide;
            switch (ev.Kind)
            {
                case SimEventKind.WindowOpen:
                    Warn(b, "技の機会が来た", BJJVirtualKeys.LastDevice == InputDeviceKind.Touch
                        ? "光っている「" + G("Space") + "」を押す"
                        : G("Space") + " で仕掛ける（" + G("V") + " で別の技）");
                    Warn(t, "相手の技が来る", "右の「応手」を見て止める");
                    break;
                case SimEventKind.WindowClosed:
                    if (ev.WindowCloseReason != WindowCloseReason.Confirmed)
                        Tell(b, false, "技の機会を逃した", "相手の技をしのいだ",
                             "左の「自分の手順」をもう一度そろえる", "握りを切る、姿勢を戻す",
                             ev.WindowCloseReason == WindowCloseReason.Disrupted
                                 ? CauseOpponent("握りを切られた／姿勢を戻されて、条件が崩れた")
                                 : ev.WindowCloseReason == WindowCloseReason.TimedOut
                                     ? LossCause(CauseNoInput("時間内に " + G("Space") + " を押していない"))
                                     : null);
                    break;
                case SimEventKind.CounterConfirmed:
                    Tell(t, true, CounterName(ev.ConfirmedCounter), "技を返された（" + CounterName(ev.ConfirmedCounter) + "）",
                         "いまのうちに握りを切ってパスへ", "握りを作り直して、別の技を狙う");
                    break;
                case SimEventKind.PassStarted:
                    Warn(b, "相手がパスに来た", "握りと足で止める（崩して手を着かせる）");
                    break;
                case SimEventKind.PassFailed:
                    Tell(t, false, "パスを止められた", "相手のパスを止めた",
                         "握りを切って、姿勢を作り直してからもう一度", "いまが攻め時。握りを作って崩す",
                         CauseOpponent("握りと足で崩されて、手を着かされた"));
                    break;
                case SimEventKind.CutSucceeded:
                    Tell(t, true, "握りを切った", "握りを切られた",
                         "もう片方も切るか、ガードを開けにいく", "すぐ握り直す");
                    break;
                case SimEventKind.CutFailed:
                    Tell(t, false, "握りを切れなかった", "握りを守った",
                         "少し待ってからもう一度", "そのまま崩して技へ",
                         CauseOpponent("相手が握り直して、握りが強いままだった"));
                    break;
                case SimEventKind.HandParried:
                    Tell(b, false, "手を払われた", "相手の手を払った",
                         "別の場所をつかみにいく", "握られる前に姿勢を作る",
                         CauseOpponent("つかむ前に手を払われた"));
                    break;
            }
        }

        private void TellStand(StandEvent e)
        {
            MatchSide other = e.By == MatchSide.White ? MatchSide.Blue : MatchSide.White;
            string atk = AttackLabel(e.Attack);
            switch (e.Kind)
            {
                case StandEventKind.ShotStarted:
                    Warn(other, "相手の" + atk + "！",
                         e.Attack == StandAttack.SnapDown ? G("D") + " でフレームを張る（高い構えでも耐える）" : G("X") + " で腰を引いて切る");
                    break;
                case StandEventKind.ShotStuffed:
                    Tell(e.By, false, atk + "を止められた", "相手の" + atk + "を止めた",
                         "組み直す。握りを作ってから仕掛ける", "相手は崩れている。いま仕掛ける",
                         CauseOpponent(e.Attack == StandAttack.SnapDown ? "フレームか高い構えで耐えられた" : "相手の反応が間に合った（遠い・握りなしだと読まれやすい）"));
                    break;
                case StandEventKind.Takedown:
                    Tell(e.By, true, atk + "が決まった", "相手の" + atk + "で倒された",
                         "上になる。ここからパスを狙う", "下になる。ガードで守って攻める");
                    break;
                case StandEventKind.GuardPulled:
                    Tell(e.By, true, "引き込んだ", "引き込まれた",
                         "下からガードで攻める", "上からパスを狙う");
                    break;
                case StandEventKind.LegEntry:
                    Tell(e.By, true, "足を取った（イマナリロール）", "足を取られた",
                         "サドルから攻める（アキレス腱固め・上を取る）", "足を抜いてパスを狙う");
                    break;
                case StandEventKind.AttackWhiffed:
                    Tell(e.By, false, atk + "が空振り", "相手の" + atk + "が空振り",
                         "距離を詰めるか、握りを作ってから", "体勢が崩れている。いま仕掛ける",
                         CauseProcedure("相手が高く構えているときは引き落とせない（低い相手に使う）"));
                    break;
                case StandEventKind.GripBroken:
                    Tell(e.By, true, "握りを切った", "握りを切られた",
                         "自分の握りを作る", "取り直す（" + G("Q") + " 袖 / " + G("W") + " 襟）");
                    break;
                case StandEventKind.GripBreakFailed:
                    Tell(e.By, false, "握りを切れなかった（握りが深い）", "握りを守った",
                         "下がりながらもう一度切る", "そのまま仕掛ける",
                         CauseTiming("握られてから時間がたち、握りが深くなっていた"));
                    break;
                case StandEventKind.OutOfBounds:
                    CurrentNotice = new Notice { Title = "場外", Next = "中央から再開", Until = Time.unscaledTime + NoticeHoldS };
                    break;
            }
        }

        private void TellOpenGuard(OpenGuardEvent e)
        {
            MatchSide b = BottomSide, t = TopSide;
            MatchSide by = e.By == OpenGuardRole.Bottom ? b : t;
            string tech = OpenGuardOps.TechniqueName(e.Technique);
            if (string.IsNullOrEmpty(tech)) tech = e.By == OpenGuardRole.Top ? "パス" : "技";
            switch (e.Kind)
            {
                case OpenGuardEventKind.GripStripped:
                    Tell(t, true, "握りを切った", "握りを切られた", "足も外してパスへ", "握り直すか、ガードを替える");
                    break;
                case OpenGuardEventKind.HookCleared:
                    Tell(t, true, "足を外した", "足を外された", "いまパスを仕掛ける", "足を戻すか、別のガードへ");
                    break;
                case OpenGuardEventKind.SweepStarted:
                case OpenGuardEventKind.EntryStarted:
                    Warn(t, "相手の" + tech + "！", "右の「応手」で止める（" + G("W") + " ベース / " + G("S") + " 起こす）");
                    break;
                case OpenGuardEventKind.PassStarted:
                    Warn(b, "相手の" + tech + "！", "応手で押し戻す（左の「応手」のキー）");
                    break;
                case OpenGuardEventKind.PassAdvanced:
                    Tell(t, true, "パスが進んだ（" + e.Stage + " / 3）", "パスが進んだ（" + e.Stage + " / 3）",
                         "そのまま押し切る。止められたら別のパスへ", "応手を替えて押し戻す");
                    break;
                case OpenGuardEventKind.PassPushedBack:
                    Tell(b, true, OpenGuardOps.RetentionName(e.Retention) + "で押し戻した", "パスを押し戻された",
                         "握りを作り直して攻める", "別のパスに切り替える（" + G("V") + "）");
                    break;
                case OpenGuardEventKind.RetentionMissed:
                    Tell(b, false, OpenGuardOps.RetentionName(e.Retention) + "は効かなかった", "相手の応手は効いていない",
                         "別の応手に替える", "そのまま進める",
                         CauseProcedure("いまのパスのこの段には合わない応手"));
                    break;
                case OpenGuardEventKind.Stuffed:
                    Tell(by, false, tech + "を止められた", "相手の" + tech + "を止めた",
                         e.By == OpenGuardRole.Bottom ? "握りと足を作り直す。別の技かガードへ" : "握りを切り直して、別のパスへ",
                         "いまが攻め時",
                         e.By == OpenGuardRole.Bottom
                             ? CauseOpponent("相手が「" + OpenGuardOps.StanceLabel(_og.Stance) + "」構えで受けた（この技を止める構え）")
                             : CauseOpponent("ガードの足か応手で受け止められた"));
                    break;
                case OpenGuardEventKind.Swept:
                    Tell(b, true, tech + "　スイープ成功", "スイープされた", "上になる。パスを狙う", "下になる。ガードを作る");
                    break;
                case OpenGuardEventKind.BackTaken:
                    Tell(b, true, "バックを取った", "バックを取られた", "保って得点、絞めを狙う", "肩を落として逃げる");
                    break;
                case OpenGuardEventKind.Passed:
                    Tell(t, true, "パスガード成功", "パスされた", "抑え込みを進める・極める", "返す、ガードに戻す");
                    break;
                case OpenGuardEventKind.ClosedGuardRecovered:
                    Tell(b, true, "クローズドガードに戻した", "クローズドガードに戻された", "握りを作って崩す", "姿勢を作って握りを切る");
                    break;
                case OpenGuardEventKind.StoodUp:
                case OpenGuardEventKind.TimedOut:
                    CurrentNotice = new Notice { Title = "離れた", Next = "立ち技から再開", Until = Time.unscaledTime + NoticeHoldS };
                    break;
            }
        }

        private void TellPin(PinEvent ev)
        {
            MatchSide b = BottomSide, t = TopSide;
            MatchSide by = ev.By == PinRole.Bottom ? b : t;
            switch (ev.Kind)
            {
                case PinEventKind.EscapeStarted:
                    Warn(t, "相手が" + PinOps.EscapeName(ev.Escape) + "で逃げる！", "右の「応手」の構えで止める");
                    break;
                case PinEventKind.AdvanceStarted:
                    Warn(b, "相手が" + PinOps.PositionName(ev.To) + "へ進む！", G("X") + " を押し続けて守る");
                    break;
                case PinEventKind.SubmissionStarted:
                    Warn(b, "相手が" + PinOps.SubmissionName(ev.Sub) + "に入る！", G("X") + " を押し続けて守る");
                    break;
                case PinEventKind.PositionAdvanced:
                    Tell(t, true, PinOps.PositionName(ev.Position) + "へ進んだ", PinOps.PositionName(ev.Position) + "に進まれた",
                         ev.Points > 0 ? "3 秒保てば " + ev.Points + " 点" : "さらに進めるか、極めへ", "返すか、ガードに戻す");
                    break;
                case PinEventKind.Stuffed:
                    Tell(by, false, "止められた", "相手の動きを止めた",
                         ev.By == PinRole.Bottom ? "別の逃げ方に替える" : "構えを変えて、もう一度", "いまが動き時",
                         ev.By == PinRole.Bottom
                             ? CauseOpponent("相手が「" + PinOps.StanceLabel(_pin.Position, _pin.Stance) + "」構えで受けた（この逃げ方を止める構え）")
                             : CauseOpponent("相手が守りを固めていた（守っている間は進めない・極められない）"));
                    break;
                case PinEventKind.Turtled:
                    Tell(b, true, "亀になった", "亀になられた", "立つか、転がってガードへ", "バックを取りにいく");
                    break;
                case PinEventKind.Reversed:
                    Tell(b, true, "返した（上下が入れ替わる）", "返された", "上になる。パスを狙う", "下になる。ガードで守る");
                    break;
                case PinEventKind.GuardRecovered:
                    Tell(b, true, "ガードに戻した", "ガードに戻された", "握りを作って攻める", "もう一度パスを狙う");
                    break;
                case PinEventKind.StoodUp:
                    Tell(b, true, "立ち上がった", "立たれた", "立ち技から再開", "立ち技から再開");
                    break;
                case PinEventKind.TimedOut:
                    CurrentNotice = new Notice { Title = "膠着", Next = "立ち技から再開", Until = Time.unscaledTime + NoticeHoldS };
                    break;
            }
        }

        GUIStyle _menuStyle;
        bool _menuAsked, _menuKeyPrev;
        GUIStyle _noticeTitle, _noticeNext, _noticeCause, _echoStyle;
        Texture2D _noticeBg;

        void OnGUI()
        {
            if (Lifecycle == null) return;
            // Menu button: top left, every screen but the menu itself.
            if (Lifecycle.CurrentPhase != LifecyclePhase.Prompt)
            {
                BJJGui.Begin();
                if (_menuStyle == null)
                {
                    _menuStyle = new GUIStyle(GUI.skin.button) { fontSize = 15, alignment = TextAnchor.MiddleCenter };
                    _menuStyle.normal.textColor = Color.white;
                }
                bool touch = BJJVirtualKeys.LastDevice == InputDeviceKind.Touch;
                // On a phone the scoreboard starts close to the left edge: the two buttons are stacked there.
                if (GUI.Button(new Rect(10f, 8f, touch ? 96f : 118f, touch ? 34f : 30f), touch ? "メニュー" : "メニュー [M]", _menuStyle))
                    _menuAsked = true;
                if (!Tutorial)
                {
                    float gx = touch ? 10f : 134f;
                    string gl = touch ? "ガイド" + (_guideOn ? "○" : "×") : "ガイド：" + (_guideOn ? "表示" : "非表示") + " [H]";
                    if (GUI.Button(new Rect(gx, touch ? 46f : 8f, touch ? 96f : 150f, touch ? 34f : 30f), gl, _menuStyle))
                        _guideAsked = true;
                }
                else if (Lifecycle.CurrentPhase == LifecyclePhase.Active)
                {
                    if (GUI.Button(new Rect(touch ? 10f : 134f, touch ? 46f : 8f, touch ? 96f : 170f, touch ? 34f : 30f),
                                   touch ? "次へ" : "次のレッスン [N]", _menuStyle))
                        _skipAsked = true;
                }
                // Easy mode: the one button that plays the next move (the touch screen has it as a button).
                if (_easy && !touch && Lifecycle.CurrentPhase != LifecyclePhase.Paused)
                    GUI.Label(new Rect(312f, 8f, 400f, 30f), AssistHeld && !_standing && !string.IsNullOrEmpty(AssistLabel) ? "おまかせ：" + AssistLabel
                              : "イージー：" + BJJVirtualKeys.AssistName + " で次の一手（押し続けでおまかせ）", _menuStyle);
            }
            Notice n = CurrentNotice;
            InputEcho echo = CurrentEcho;
            LifecyclePhase ph = Lifecycle.CurrentPhase;
            // The result label owns the screen while an exchange has ended.
            if (ph == LifecyclePhase.Prompt || ph == LifecyclePhase.SessionEnded) return;
            bool showEcho = echo.Live && GuideOn && ph == LifecyclePhase.Active;
            if (!n.Live && !showEcho) return;
            BJJGui.Begin();
            if (_noticeTitle == null)
            {
                _noticeTitle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 22, fontStyle = FontStyle.Bold };
                _noticeNext = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 15 };
                _noticeNext.normal.textColor = Color.white;
                _noticeCause = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 15, fontStyle = FontStyle.Bold };
                _noticeCause.normal.textColor = new Color(1f, 0.86f, 0.4f);
                _echoStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 14 };
                _noticeBg = new Texture2D(1, 1); _noticeBg.SetPixel(0, 0, Color.white); _noticeBg.Apply();
            }
            bool hasNext = GuideOn && !string.IsNullOrEmpty(n.Next);
            bool hasCause = n.Verdict < 0 && !string.IsNullOrEmpty(n.Cause);
            float w = Mathf.Min(BJJGui.Width - 40f, 520f), h = 40f + (hasCause ? 24f : 0f) + (hasNext ? 26f : 0f);
            // Under the scoreboard and the referee's call in a match, at the top edge in practice.
            float x = (BJJGui.Width - w) * 0.5f, y = Mode == GameMode.Match ? 112f : 10f;
            if (showEcho)
            {
                // Whether the last press counted: a thin line under where the notice sits.
                float ey = y + (n.Live ? h + 4f : 0f);
                Color ec = echo.Ok > 0 ? new Color(0.45f, 0.95f, 0.55f) : new Color(1f, 0.62f, 0.5f);
                Color p0 = GUI.color;
                GUI.color = new Color(0.04f, 0.06f, 0.09f, 0.7f);
                GUI.DrawTexture(new Rect(x, ey, w, 24f), _noticeBg);
                GUI.color = p0;
                _echoStyle.normal.textColor = ec;
                GUI.Label(new Rect(x, ey, w, 24f), echo.Text, _echoStyle);
            }
            if (!n.Live) return;
            Color c = n.Verdict > 0 ? new Color(0.45f, 0.95f, 0.55f) : n.Verdict < 0 ? new Color(1f, 0.5f, 0.42f) : new Color(1f, 0.86f, 0.4f);
            Color prev = GUI.color;
            GUI.color = new Color(0.04f, 0.06f, 0.09f, 0.78f);
            GUI.DrawTexture(new Rect(x, y, w, h), _noticeBg);
            GUI.color = c;
            GUI.DrawTexture(new Rect(x, y, 6f, h), _noticeBg);
            GUI.color = prev;
            _noticeTitle.normal.textColor = c;
            GUI.Label(new Rect(x, y + 3f, w, 34f), n.Title, _noticeTitle);
            if (hasCause) GUI.Label(new Rect(x, y + 36f, w, 24f), "原因：" + n.Cause, _noticeCause);
            if (hasNext) GUI.Label(new Rect(x, y + 36f + (hasCause ? 24f : 0f), w, 26f), "次：" + n.Next, _noticeNext);
        }

        // ---------------------------------------------------------------------
        // Submission fight (match_rules_v1 §8)
        // ---------------------------------------------------------------------

        public SubmissionState Submission => _sub;
        private SubmissionState _sub;
        private float _mashAttack, _mashDefend;
        private float _subSeqStartMs;
        private long _subEndedMs;

        private bool _subAttackerTop;
        private SubmissionEscape _subEscape;     // the human defender's way out
        private int _subKeysPrev;
        private float _subTapHoldMs;

        static string EffectWord(EscapeEffect e)
            => e == EscapeEffect.Good ? "効いている" : e == EscapeEffect.Bad ? "逆効果" : "ふつう";

        // What the human should do while a submission is being fought over
        // (two lines: the keys, then how the other side's choice is going).
        public string SubmissionHint
        {
            get
            {
                if (!_sub.Live) return "";
                var r = Lifecycle.SelectedRole;
                if (r == PlayerRole.Spectate) return "";
                MatchSide me = r == PlayerRole.Bottom ? MatchSide.White : MatchSide.Blue;
                bool touch = BJJVirtualKeys.LastDevice == InputDeviceKind.Touch;
                SubmissionEscape esc = _sub.Escape == SubmissionEscape.Auto ? SubmissionEscape.Hold : _sub.Escape;
                if (me == _sub.Attacker)
                {
                    string keys = touch ? "「極める」連打　締め直す／別の技へ"
                        : BJJVirtualKeys.Glyph("Space") + " 連打で極める　" + BJJVirtualKeys.Glyph("C") + " 締め直す　" + BJJVirtualKeys.Glyph("V") + " 別の技へ";
                    string read = "相手: " + SubmissionOps.EscapeName(esc);
                    if (SubmissionOps.EffectOf(_sub.Tech, esc) == EscapeEffect.Good) read += "（効かれている → 締め直す）";
                    Technique to;
                    if (_sub.Chains < SubmissionOps.MaxChains && SubmissionOps.ChainFor(_sub.Tech, esc, out to))
                        read += "　いま " + SubmissionOps.TechniqueName(to) + " に移れる";
                    else if (_sub.SwitchFailed && _sub.SwitchWaitMs > 0f) read += "　移る先が無かった";
                    return keys + "\n" + read;
                }
                else
                {
                    string keys = touch ? "「外す」連打　逃げ方を選ぶ"
                        : BJJVirtualKeys.Glyph("X") + " 連打で外す　" + BJJVirtualKeys.Glyph("W") + " 姿勢 " + BJJVirtualKeys.Glyph("S") + " 抜く "
                          + BJJVirtualKeys.Glyph("A") + " 守る " + BJJVirtualKeys.Glyph("D") + " 回る";
                    string read = esc == SubmissionEscape.Hold ? "逃げ方: 耐えている（方向を選ぶ）"
                        : "逃げ方: " + SubmissionOps.EscapeName(esc) + "　" + EffectWord(SubmissionOps.EffectOf(_sub.Tech, esc))
                          + (_sub.Adjusting ? "（締め直された）" : "");
                    return keys + "\n" + read;
                }
            }
        }

        // Set when the submission came out of an open guard: the sequence the
        // finish plays (BJJFinishDirector). Null for the closed-guard techniques.
        public string FinishSequenceId { get; private set; }

        private static string OpenGuardFinishId(OpenGuardKind guard, Technique tech)
        {
            switch (tech)
            {
                case Technique.Triangle: return guard == OpenGuardKind.Spider ? "spider_triangle" : "collar_sleeve_triangle";
                case Technique.Omoplata: return "lasso_omoplata";
                case Technique.StraightAnkleLock: return guard == OpenGuardKind.Saddle ? "saddle_ankle_lock" : "single_x_ankle_lock";
                default: return null;
            }
        }

        private void StartSubmission(Technique tech, bool attackerIsTop = false)
        {
            FinishSequenceId = null;
            MatchSide attacker = WhiteIsBottom != attackerIsTop ? MatchSide.White : MatchSide.Blue;
            float sb = CurrentGameState.Bottom.Stamina, st = CurrentGameState.Top.Stamina;
            float skill = Provider != null ? Provider.AiSkill : 0.5f;
            _sub = SubmissionOps.Start(tech, attacker, attackerIsTop ? st : sb, attackerIsTop ? sb : st, NowMs(), skill, skill);
            if (Mode == GameMode.Match)
            {
                AthleteProfile pa = attacker == MatchSide.White ? WhiteProfile : BlueProfile;
                AthleteProfile pd = attacker == MatchSide.White ? BlueProfile : WhiteProfile;
                _sub.AttackMul = AthleteOps.Matchup(pa, pd).SubmissionFinish;
                _sub.DefendMul = AthleteOps.Matchup(pd, pa).SubmissionEscape;
            }
            _subAttackerTop = attackerIsTop;
            _subEscape = SubmissionEscape.Hold;
            _subKeysPrev = ~0;
            _subTapHoldMs = 0f;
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
            // Easy mode: holding おまかせ taps for the player, eight times a second.
            int mashTick = (int)(Time.unscaledTime * 8f);
            bool autoMash = AssistHeld && mashTick != _autoMashTick;
            _autoMashTick = mashTick;
            _mashAttack = SubmissionOps.Mash(_mashAttack, (probe.ButtonEdges & ButtonBit.BtnBase)    != ButtonBit.None || (autoMash && humanAttacks), realDt);
            _mashDefend = SubmissionOps.Mash(_mashDefend, (probe.ButtonEdges & ButtonBit.BtnRelease) != ButtonBit.None || (autoMash && humanDefends), realDt);

            // Choices (§8.6 入力). The side the AI plays is left on Auto.
            int keys = (BJJVirtualKeys.Down(Key.W) ? 1 : 0) | (BJJVirtualKeys.Down(Key.S) ? 2 : 0)
                     | (BJJVirtualKeys.Down(Key.A) ? 4 : 0) | (BJJVirtualKeys.Down(Key.D) ? 8 : 0)
                     | (BJJVirtualKeys.Down(Key.V) ? 16 : 0);
            int edge = keys & ~_subKeysPrev;
            _subKeysPrev = keys;
            var inp = new SubmissionInput();
            if (humanDefends)
            {
                if ((edge & 1) != 0) _subEscape = SubmissionEscape.Posture;
                else if ((edge & 2) != 0) _subEscape = SubmissionEscape.PullOut;
                else if ((edge & 4) != 0) _subEscape = SubmissionEscape.Protect;
                else if ((edge & 8) != 0) _subEscape = SubmissionEscape.Turn;
                inp.Escape = _subEscape;
                _subTapHoldMs = BJJVirtualKeys.Down(Key.T) ? _subTapHoldMs + realDt : 0f;
                inp.Tap = _subTapHoldMs >= 600f;
            }
            if (humanAttacks)
                inp.Attack = (edge & 16) != 0 ? SubmissionAttackMode.Switch
                           : BJJVirtualKeys.Down(Key.C) ? SubmissionAttackMode.Adjust : SubmissionAttackMode.Squeeze;

            Technique techBefore = _sub.Tech;
            _sub = SubmissionOps.Step(_sub,
                humanAttacks ? _mashAttack : _sub.AiAttack,
                humanDefends ? _mashDefend : _sub.AiDefend, realDt, inp);

            // The fight moved to another technique: its picture, if there is one.
            if (_sub.Tech != techBefore)
            {
                string sid = BJJFinishDirector.SequenceIdFor(_sub.Tech);
                if (_player == null) _player = GetComponent<BJJSequencePlayer>();
                if (sid != null && _player != null)
                {
                    var seq = BJJSequences.ById(sid);
                    int index = System.Array.IndexOf(BJJSequences.All, seq);
                    if (index >= 0)
                    {
                        _player.Loop = false;
                        _player.PlayFrom(index, BJJSequences.StepStartMs(seq, Mathf.Max(0, seq.Steps.Length - 2)), false);
                        _subSeqStartMs = -1f;
                    }
                }
            }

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
            if (_sub.Result == SubmissionResult.Escaped)
            {
                MatchSide defender = _sub.Attacker == MatchSide.White ? MatchSide.Blue : MatchSide.White;
                string tn = SubmissionOps.TechniqueName(_sub.Tech);
                // §8.6: where the escape leaves the two.
                if (_sub.After == SubmissionAftermath.DefenderPast)
                {
                    if (_subAttackerTop) _next = NextStart.GroundFlipped;
                    else { _next = NextStart.Pin; _pinResume = PinPosition.SideControl; _pinResumeMask = 0; }
                }
                else if (_sub.After == SubmissionAftermath.AttackerOnTop && !_subAttackerTop)
                {
                    _next = NextStart.PinFlipped; _pinResume = PinPosition.SideControl; _pinResumeMask = 0;
                }
                string where = NextStartLabel.Replace("再開します", "再開");
                Tell(defender, true, tn + "から逃げ切った", tn + "を逃げられた（アドバンテージ 1）", where, where);
                Lifecycle.RestartSession();
            }
        }

        // ---------------------------------------------------------------------
        // Pins after a pass (pin_positions_v1): side control, knee on belly,
        // mount, back, turtle. The top advances for points or goes for a
        // submission; the bottom bridges out (upa), recovers guard or stands.
        // ---------------------------------------------------------------------

        private bool _pinActive;
        private PinState _pin;
        private int _pinKeysPrev;
        private enum PinNext { None, Stand, Flip, Closed, Half, Open, Lesson }
        private PinNext _pinNext;
        private long _pinNextAtMs;
        private PinPosition _pinResume = PinPosition.SideControl;
        private int _pinResumeMask;
        private readonly System.Collections.Generic.List<PinEvent> _pinEvents = new System.Collections.Generic.List<PinEvent>(4);

        public bool PinActive => Mode == GameMode.Match && _pinActive;
        public PinState Pin => _pin;
        public long PinClockMs => NowMs();

        private void EnterPin(PinPosition position, int scoredMask)
        {
            _pinActive = true; _pinNext = PinNext.None; _openGuard = false; _standing = false;
            _pin = PinOps.Initial(NowMs(), position, CurrentGameState.Top.Stamina, CurrentGameState.Bottom.Stamina, scoredMask);
            _pinKeysPrev = ~0; _pinPending = 0;
            if (_player == null) _player = GetComponent<BJJSequencePlayer>();
            if (_player != null) _player.Stop();
        }

        private void HoldPin(PinNext next, long now)
        {
            _pinNext = next; _pinNextAtMs = now + 1200;
            if (next == PinNext.Stand) Call(new RefCall { Kind = RefCallKind.Parou });
        }

        private void TickPin(float realDt, long now)
        {
            if (_pinNext != PinNext.None)
            {
                ShowPin(now);
                if (now < _pinNextAtMs) return;
                PinNext next = _pinNext;
                _pinNext = PinNext.None; _pinActive = false;
                if (next == PinNext.Lesson) { StartMatch(); return; }
                if (next == PinNext.Stand) EnterStanding();
                else
                {
                    EnterGround(next == PinNext.Flip ? !WhiteIsBottom : WhiteIsBottom);
                    if (next == PinNext.Half) EnterOpenGuardFormed(OpenGuardKind.HalfGuard);
                    else if (next == PinNext.Open) EnterOpenGuard(0, false);
                }
                Call(new RefCall { Kind = RefCallKind.Combate });
                return;
            }

            PlayerRole human = Lifecycle.SelectedRole;
            bool humanBottom = (human == PlayerRole.Bottom) == WhiteIsBottom && human != PlayerRole.Spectate;
            bool humanTop = human != PlayerRole.Spectate && !humanBottom;
            float skill = Provider != null ? Provider.AiSkill : 0.5f;
            int keys = 0;
            if (BJJVirtualKeys.Down(Key.Space)) keys |= 1;
            if (BJJVirtualKeys.Down(Key.V)) keys |= 2;
            if (BJJVirtualKeys.Down(Key.B)) keys |= 4;
            if (BJJVirtualKeys.Down(Key.X)) keys |= 8;
            if (BJJVirtualKeys.Down(Key.F)) keys |= 16;
            if (BJJVirtualKeys.Down(Key.C)) keys |= 32;
            if (BJJVirtualKeys.Down(Key.W)) keys |= 64;
            if (BJJVirtualKeys.Down(Key.S)) keys |= 128;
            if (BJJVirtualKeys.Down(Key.R)) keys |= 256;
            int freshPin = keys & ~_pinKeysPrev & ~8;
            int e = Buffered(freshPin, ref _pinPending, ref _pinPendingAt);
            _pinKeysPrev = keys;

            // In the tutorial the other side does nothing, and only the lesson's move can be started.
            bool pinLesson = Tutorial && (Course == 4 || Course == 5);
            PinBottomAction b = pinLesson ? PinBottomAction.None : PinOps.BottomAi(_pin, now, skill);
            PinTopAction t = pinLesson ? PinTopAction.None : PinOps.TopAi(_pin, now, skill);
            if (humanBottom)
            {
                b = (e & 1) != 0 ? PinBottomAction.Escape(0) : (e & 2) != 0 ? PinBottomAction.Escape(1)
                  : (e & 4) != 0 ? PinBottomAction.Escape(2) : (keys & 8) != 0 ? PinBottomAction.Defend : PinBottomAction.None;
                if (pinLesson && b.Act == PinBottomAct.Escape)
                    b = _pin.Position == PinLessons[L].Pos ? PinBottomAction.Escape(PinLessons[L].Index) : PinBottomAction.None;
                bool canB = PinOps.CanBottom(_pin, b, now);
                if (b.Act == PinBottomAct.Escape)
                {
                    if (canB) EchoOk(PinOps.ActionName(_pin, b));
                    else if (freshPin != 0) EchoRefused(PinOps.ActionName(_pin, b), PinOps.WhyNotBottom(_pin, b, now));
                }
                else if (freshPin != 0 && b.Act == PinBottomAct.None) EchoRefused("", "");
                if (!canB) b = PinBottomAction.None;
                if (b.Act == PinBottomAct.Escape) _pinPending = 0;
            }
            if (humanTop)
            {
                t = (e & 16) != 0 ? PinTopAction.Advance(0) : (e & 32) != 0 ? PinTopAction.Advance(1)
                  : (e & 1) != 0 ? PinTopAction.Submit(0) : (e & 2) != 0 ? PinTopAction.Submit(1) : (e & 4) != 0 ? PinTopAction.Submit(2)
                  : (e & 64) != 0 ? PinTopAction.Post : (e & 128) != 0 ? PinTopAction.Tight : (e & 256) != 0 ? PinTopAction.Grapevine
                  : PinTopAction.None;
                if (pinLesson && (t.Act == PinTopAct.Advance || t.Act == PinTopAct.Submit))
                {
                    PinLesson pl = PinLessons[L];
                    t = _pin.Position != pl.Pos ? PinTopAction.None : pl.Kind == 1 ? PinTopAction.Advance(pl.Index) : PinTopAction.Submit(pl.Index);
                }
                bool canT = PinOps.CanTop(_pin, t, now);
                if (canT) EchoOk(PinOps.ActionName(_pin, t));
                else if (freshPin != 0) EchoRefused(t.Act == PinTopAct.None ? "" : PinOps.ActionName(_pin, t), PinOps.WhyNotTop(_pin, t, now));
                if (!canT) t = PinTopAction.None;
                if (t.Act != PinTopAct.None) _pinPending = 0;
            }

            PinPosition before = _pin.Position;
            _pinEvents.Clear();
            if (Mode == GameMode.Match) _pin.Mods = AthleteOps.PinModsFor(BottomProfile, TopProfile);
            _pin = PinOps.Step(_pin, b, t, now, _pinEvents);
            ShowPin(now);

            _calls.Clear();
            Match = MatchOps.Step(Match, NoEvents, realDt, WhiteIsBottom, _calls);
            bool toSub = false; Technique sub = default(Technique); string subSeq = null;
            for (int i = 0; i < _pinEvents.Count; i++)
            {
                PinEvent ev = _pinEvents[i];
                Match = PinScoring.Apply(Match, ev, WhiteIsBottom, _calls);
                TellPin(ev);
                if (pinLesson)
                {
                    bool ends = ev.Kind == PinEventKind.Reversed || ev.Kind == PinEventKind.GuardRecovered || ev.Kind == PinEventKind.StoodUp
                             || ev.Kind == PinEventKind.Turtled || ev.Kind == PinEventKind.TimedOut
                             || ev.Kind == PinEventKind.PositionAdvanced || ev.Kind == PinEventKind.SubmissionEntered;
                    if (!ends || _pinNext == PinNext.Lesson) continue;
                    bool ok = Course == 4 ? ev.Kind != PinEventKind.TimedOut && ev.Kind != PinEventKind.PositionAdvanced && ev.Kind != PinEventKind.SubmissionEntered
                                          : ev.Kind == PinEventKind.PositionAdvanced || ev.Kind == PinEventKind.SubmissionEntered;
                    if (ok) TutorialDone(LessonName);
                    else CurrentNotice = new Notice { Verdict = -1, Title = "もう一度", Next = "左の手順を上から順に", Until = Time.unscaledTime + 2.2f };
                    _pinNext = PinNext.Lesson; _pinNextAtMs = now + 2200;
                    continue;
                }
                switch (ev.Kind)
                {
                    case PinEventKind.Reversed: HoldPin(PinNext.Flip, now); break;
                    case PinEventKind.GuardRecovered:
                        HoldPin(ev.Guard == PinGuard.Half ? PinNext.Half : ev.Guard == PinGuard.Open ? PinNext.Open : PinNext.Closed, now);
                        break;
                    case PinEventKind.StoodUp:
                    case PinEventKind.TimedOut: HoldPin(PinNext.Stand, now); break;
                    case PinEventKind.SubmissionEntered:
                        if (PinOps.SimTechnique(ev.Sub, out Technique tech)) { toSub = true; sub = tech; subSeq = ev.SequenceId; }
                        break;
                }
            }
            for (int i = 0; i < _calls.Count; i++) Call(_calls[i]);
            if (Match.Over) { _pinActive = false; Lifecycle.EndSession(LifecycleEndReason.MatchDecided); return; }
            if (toSub)
            {
                // The top is the attacker here. If the hold is escaped the pin resumes where it was.
                _pinResume = before; _pinResumeMask = _pin.ScoredMask;
                _pinActive = false;
                StartSubmission(sub, true);
                _next = NextStart.Pin;
                if (!string.IsNullOrEmpty(subSeq) && BJJSequences.ById(subSeq).Id == subSeq) FinishSequenceId = subSeq;
                Lifecycle.EndSession(LifecycleEndReason.TechniqueFinished);
            }
        }

        // The picture: a technique sequence scrubbed by how far the move has come,
        // or the still of the position.
        private void ShowPin(long now)
        {
            if (_rig == null) _rig = GetComponent<BJJPoseRig>();
            if (_rig == null) return;
            PinView v = PinOps.View(_pin, now);
            string id = null; float u = 0f;
            if (v.Escape != PinEscape.None && !string.IsNullOrEmpty(v.EscapeSequenceId)) { id = v.EscapeSequenceId; u = v.EscapeProgress; }
            else if (v.TopMove == PinTopAct.Advance && !string.IsNullOrEmpty(v.TopSequenceId)) { id = v.TopSequenceId; u = v.TopProgress; }
            else if (v.TopMove == PinTopAct.Submit && !string.IsNullOrEmpty(v.TopSequenceId)) { id = v.TopSequenceId; u = v.TopProgress * 0.5f; }
            if (id == null || BJJSequences.ById(id).Id != id)
            {
                switch (v.Position)
                {
                    case PinPosition.KneeOnBelly: id = "side_to_knee_on_belly"; u = 1f; break;
                    case PinPosition.Mount:       id = "side_to_mount"; u = 1f; break;
                    case PinPosition.Back:        id = "rear_naked_choke"; u = 0f; break;
                    case PinPosition.Turtle:      id = "turtle_back_take"; u = 0f; break;
                    default:                      id = "side_to_mount"; u = 0f; break;
                }
            }
            TechniqueSequence seq = BJJSequences.ById(id);
            ScenePoses poses = BJJSequences.Sample(seq, Mathf.Clamp01(u) * seq.DurationMs, Time.time * 1000f).Poses;
            _rig.SetPoseOverride(poses, false);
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
            _guideOn = PlayerPrefs.GetInt("bjj.guide", 1) != 0;
            _easy = PlayerPrefs.GetInt("bjj.easy", 1) != 0;
            BJJVirtualKeys.AssistOffered = _easy;
            Lifecycle.OnScenarioLoadRequested  += HandleScenarioLoad;
            Lifecycle.OnPromptDismissed        += HandlePromptDismissed;

            ResetSim(GameStateOps.InitialGameState(NowMs()));

            // Finish playback needs the pose rig; scenes without one keep the old behaviour.
            if (GetComponent<BJJPoseRig>() != null && GetComponent<BJJFinishDirector>() == null)
                gameObject.AddComponent<BJJFinishDirector>();
            if (GetComponent<BJJMatchHud>() == null) gameObject.AddComponent<BJJMatchHud>();
            if (GetComponent<BJJMatchCamera>() == null) gameObject.AddComponent<BJJMatchCamera>();
            if (GetComponent<BJJMat>() == null) gameObject.AddComponent<BJJMat>();
            if (GetComponent<BJJHumanoidPoseBinder>() != null && GetComponent<BJJFighterLook>() == null)
                gameObject.AddComponent<BJJFighterLook>();
            if (GetComponent<BJJProtocolHud>() == null) gameObject.AddComponent<BJJProtocolHud>();
            if (GetComponent<BJJTouchControls>() == null) gameObject.AddComponent<BJJTouchControls>();
            if (GetComponent<BJJContactFeedback>() == null) gameObject.AddComponent<BJJContactFeedback>();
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

        // What the human is doing right now: decides what the pad buttons and
        // the on-screen buttons mean (BJJVirtualKeys).
        public InputContext CurrentInputContext
        {
            get
            {
                if (Lifecycle == null) return InputContext.None;
                LifecyclePhase ph = Lifecycle.CurrentPhase;
                PlayerRole role = Lifecycle.SelectedRole;
                if (ph == LifecyclePhase.Prompt) return InputContext.Prompt;
                if (ph == LifecyclePhase.Paused || ph == LifecyclePhase.Tutorial) return InputContext.Paused;
                if (ph == LifecyclePhase.SessionEnded)
                {
                    if (_sub.Live && role != PlayerRole.Spectate)
                    {
                        MatchSide me = role == PlayerRole.Bottom ? MatchSide.White : MatchSide.Blue;
                        return me == _sub.Attacker ? InputContext.SubmissionAttack : InputContext.SubmissionDefend;
                    }
                    return InputContext.Ended;
                }
                if (role == PlayerRole.Spectate) return InputContext.None;
                if (Mode == GameMode.Match && _standing) return InputContext.Standing;
                if (Mode == GameMode.Match && _pinActive)
                    return (role == PlayerRole.Bottom) == WhiteIsBottom ? InputContext.PinBottom : InputContext.PinTop;
                if (Mode == GameMode.Match && _openGuard)
                    return (role == PlayerRole.Bottom) == WhiteIsBottom ? InputContext.OpenBottom : InputContext.OpenTop;
                return EffectiveRole() == PlayerRole.Bottom ? InputContext.ClosedBottom : InputContext.ClosedTop;
            }
        }

        void Update()
        {
            // Menu: the on-screen button or M.
            bool mNow = (Keyboard.current != null && Keyboard.current[Key.M].isPressed) || BJJVirtualKeys.PadMenu;
            if (_menuAsked || (mNow && !_menuKeyPrev)) { _menuAsked = false; ReturnToMenu(); }
            _menuKeyPrev = mNow;

            if (Provider != null)
            {
                bool closed = !_standing && !OpenGuardActive && !PinActive;
                Provider.CommitOnlyPreferred = Tutorial && Course == 0;
                Provider.AiBottomNoCommit = Tutorial && Course == 1 && L == 0;
                Provider.AiBottomCommitDelayMs = Tutorial && Course == 1 && L == 1 ? 1100f : 0f;
                Provider.PreferredCommit =
                    Tutorial && Course == 0 ? ProtocolOps.BottomTechniques[L]
                    : Tutorial ? (Technique?)null
                    : closed && _focus >= 0 && _focus < ProtocolOps.BottomTechniques.Length ? ProtocolOps.BottomTechniques[_focus]
                    : (Technique?)null;
            }
            // H: the guide (procedure board, key hints, "what next" lines) on or off.
            bool hNow = BJJVirtualKeys.Down(Key.H);
            if ((hNow && !_guideKeyPrev) || _guideAsked) { _guideAsked = false; SetGuide(!_guideOn); }
            _guideKeyPrev = hNow;
            if (Provider != null)
                Provider.PassivePosturesUp = Tutorial && Course == 0 && ProtocolOps.BottomTechniques[L] == Technique.HipBump;
            // N: which procedure the board opens.
            bool nNow = BJJVirtualKeys.Down(Key.N);
            if (_skipAsked && Tutorial) { nNow = true; _focusKeyPrev = false; }
            _skipAsked = false;
            if (nNow && !_focusKeyPrev && Lifecycle.CurrentPhase == LifecyclePhase.Active && (!_standing || Tutorial))
                CycleFocus(PinActive || OpenGuardActive ? 99 : ProtocolOps.BottomTechniques.Length);
            _focusKeyPrev = nNow;

            // Sync role once per Update so prompt cycling shows up immediately.
            Provider.CurrentRole = EffectiveRole();
            BJJVirtualKeys.Retaining = Mode == GameMode.Match && _openGuard && OpenGuardOps.Passing(_og) && _og.Kind == OpenGuardKind.None;
            BJJVirtualKeys.Urgent = UrgentKey();
            TrackLit(Lifecycle.SelectedRole == PlayerRole.Spectate ? null : BJJVirtualKeys.Urgent);
            TickEcho();
            if (Lifecycle.CurrentPhase == LifecyclePhase.Active && Lifecycle.SelectedRole != PlayerRole.Spectate) EchoClosed();
            BJJVirtualKeys.UpdatePad(CurrentInputContext, Provider.SimpleKeysEnabled);
            UpdateAssist();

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

                    if (Tutorial && _tutNextAt > 0f && Time.unscaledTime >= _tutNextAt) { HandleRestart(); return; }
                    if (Mode == GameMode.Match && _standing)
                    {
                        TickStanding(realDt, probe, now);
                        return;
                    }
                    if (Mode == GameMode.Match && _pinActive)
                    {
                        TickPin(realDt, now);
                        return;
                    }
                    if (Mode == GameMode.Match && _openGuard)
                    {
                        TickOpenGuard(realDt, now);
                        return;
                    }

                    RoundElapsedMs += realDt;
                    if (Mode == GameMode.Practice && !Tutorial && RoundElapsedMs >= roundLengthSeconds * 1000f)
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
                    SimTuning tuning = Mode == GameMode.Match ? AthleteOps.SimTuningFor(BottomProfile, TopProfile) : default(SimTuning);
                    var res = FixedStepOps.Advance(_simState, realDt, Provider, 0f, 0, tuning);
                    _simState        = res.Next;
                    LastStepEvents   = res.Events;
                    LastStepsRun     = res.StepsRun;
                    CurrentGameState = res.Next.Game;

                    foreach (var ev in res.Events)
                    {
                        TellSim(ev);
                        if (!Tutorial) continue;
                        if (Course == 0 && ev.Kind == SimEventKind.TechniqueConfirmed
                            && ev.ConfirmedTechnique == ProtocolOps.BottomTechniques[L])
                            _lessonCleared = true;
                        if (Course == 1 && L == 0 && ev.Kind == SimEventKind.CutSucceeded && !_lessonCleared)
                        {
                            TutorialDone("握りを切った");
                            _tutNextAt = Time.unscaledTime + 2.2f;
                        }
                        if (Course == 1 && L == 1 && (ev.Kind == SimEventKind.PassSucceeded || ev.Kind == SimEventKind.GuardPassed))
                            _lessonCleared = true;
                    }

                    // Route SessionEnded events into the lifecycle.
                    bool exchangeEnded = false;
                    foreach (var ev in res.Events)
                    {
                        if (ev.Kind == SimEventKind.SessionEnded)
                        {
                            // In a match an opened guard is not the end: the open-guard exchange follows.
                            if (Mode == GameMode.Match && ev.SessionEndReason == SessionEndReason.GuardOpened)
                            {
                                EnterOpenGuard(0, false);
                                break;
                            }
                            Lifecycle.EndSessionFromSim(ev.SessionEndReason);
                            exchangeEnded = true;
                            // A sweep puts the sweeper on top; after a pass or an
                            // opened guard the sim has nowhere to go, so they stand up.
                            // A pass leaves the passer in side control: the pin exchange follows.
                            _next = ev.SessionEndReason == SessionEndReason.TechniqueFinished ? NextStart.GroundFlipped
                                  : ev.SessionEndReason == SessionEndReason.PassSuccess ? NextStart.Pin : NextStart.Standing;
                            if (_next == NextStart.Pin) { _pinResume = PinPosition.SideControl; _pinResumeMask = 0; }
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
            if (Match.Over || Mode != GameMode.Match || Tutorial) { StartMatch(); return; }
            if (_next == NextStart.Standing) EnterStanding();
            else if (_next == NextStart.GroundFlipped) EnterGround(!WhiteIsBottom);
            else if (_next == NextStart.Pin) { EnterGround(WhiteIsBottom); EnterPin(_pinResume, _pinResumeMask); }
            else if (_next == NextStart.PinFlipped) { EnterGround(!WhiteIsBottom); EnterPin(_pinResume, _pinResumeMask); }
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
            if (crossedLeft)  PromptChange(-1);
            if (crossedRight) PromptChange(+1);
            _lastPromptLsX = x;

            // LS up/down moves between the rows of the menu.
            float y = probe.Ls.Y;
            if (_lastPromptLsY <  0.6f && y >=  0.6f) PromptMove(-1);
            if (_lastPromptLsY > -0.6f && y <= -0.6f) PromptMove(+1);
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
