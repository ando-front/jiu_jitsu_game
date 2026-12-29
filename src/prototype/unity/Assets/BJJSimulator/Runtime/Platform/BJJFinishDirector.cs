// PLATFORM — plays the technique's sequence on the rig when the exchange ends.
//
// The sim ends the session on the tick a technique confirms (or the pass
// succeeds), so without this the bodies freeze in the pre-technique pose. This
// watches the lifecycle; on SessionEnded it hands the matching BJJSequences
// entry to BJJSequencePlayer (springs ease from the live pose), and releases
// the rig again when the session restarts.

using UnityEngine;

namespace BJJSimulator.Platform
{
    [RequireComponent(typeof(BJJGameManager))]
    [RequireComponent(typeof(BJJSequencePlayer))]
    public class BJJFinishDirector : MonoBehaviour
    {
        BJJGameManager _mgr;
        BJJSequencePlayer _player;
        LifecyclePhase _prevPhase = LifecyclePhase.Prompt;
        bool _owning;

        // Japanese result line for the HUD overlay; empty while no session has ended.
        public string ResultLabel { get; private set; } = "";
        public string HintLabel   { get; private set; } = "";

        void Awake()
        {
            _mgr = GetComponent<BJJGameManager>();
            _player = GetComponent<BJJSequencePlayer>();
        }

        // After BJJGameManager.Update has routed this frame's events.
        void LateUpdate()
        {
            var life = _mgr.Lifecycle;
            if (life == null) return;
            var phase = life.CurrentPhase;

            if (phase == LifecyclePhase.SessionEnded && _prevPhase != LifecyclePhase.SessionEnded)
                OnSessionEnded(life);
            else if (phase != LifecyclePhase.SessionEnded && _prevPhase == LifecyclePhase.SessionEnded)
                Release(life);

            _prevPhase = phase;

            // A submission is fought over after the session ended: the label follows it.
            if (phase == LifecyclePhase.SessionEnded && _mgr.Mode == GameMode.Match)
            {
                var sub = _mgr.Submission;
                if (sub.Live)
                {
                    ResultLabel = TechniqueLabel(sub.Tech) + "　極めにかかる";
                    HintLabel = _mgr.SubmissionHint;
                }
                else if (_mgr.Match.Over && _mgr.Match.ResultKind == MatchResultKind.Submission)
                {
                    ResultLabel = MatchResultLabel(_mgr.Match);
                    HintLabel = BJJVirtualKeys.ConfirmWord + " で新しい試合";
                }
            }
        }

        void OnSessionEnded(BJJSessionLifecycle life)
        {
            string id = null;
            int fromStep = 0;
            switch (life.EndReason)
            {
                case LifecycleEndReason.TechniqueFinished:
                {
                    Technique? tech = null;
                    var evs = _mgr.LastStepEvents;
                    for (int i = 0; i < evs.Length; i++)
                        if (evs[i].Kind == SimEventKind.TechniqueConfirmed) tech = evs[i].ConfirmedTechnique;
                    id = tech.HasValue ? SequenceIdFor(tech.Value) : null;
                    ResultLabel = tech.HasValue ? TechniqueLabel(tech.Value) + "　成功" : "技が決まった";
                    // A submission entered from an open guard: that guard's own
                    // sequence, picked up where the entry left the bodies.
                    if (_mgr.FinishSequenceId != null)
                    {
                        id = _mgr.FinishSequenceId;
                        fromStep = Mathf.Max(0, BJJSequences.ById(id).Steps.Length - 2);
                        ResultLabel = TechniqueLabel(_mgr.Submission.Tech);
                    }
                    break;
                }
                case LifecycleEndReason.PassSuccess:
                    // Steps 0-1 (posture, opening the guard) already happened in play.
                    id = "guard_pass"; fromStep = 2;
                    ResultLabel = "パスガード　成功";
                    break;
                case LifecycleEndReason.GuardOpened:
                    ResultLabel = "ガードを開けられた";
                    break;
                case LifecycleEndReason.RoundTimeUp:
                    ResultLabel = "時間切れ";
                    break;
                case LifecycleEndReason.MatchDecided:
                    break;
            }

            HintLabel = BJJVirtualKeys.ConfirmWord + " でもう一度";
            if (_mgr.Mode == GameMode.Match)
            {
                var m = _mgr.Match;
                if (m.Over) { ResultLabel = MatchResultLabel(m); HintLabel = BJJVirtualKeys.ConfirmWord + " で新しい試合"; }
                else
                {
                    if (life.EndReason == LifecycleEndReason.TechniqueFinished) ResultLabel = ResultLabel.Replace("　成功", "　2 点");
                    else if (life.EndReason == LifecycleEndReason.PassSuccess) ResultLabel = "パスガード　3 点";
                    HintLabel = _mgr.NextStartLabel + "（" + BJJVirtualKeys.ConfirmWord + " で飛ばす）";
                }
            }
            // Whose success it was, from the human's side. The technique is the
            // bottom's, the pass and the opened guard are the top's.
            if (!(_mgr.Mode == GameMode.Match && _mgr.Match.Over) && life.SelectedRole != PlayerRole.Spectate && !_mgr.Submission.Live)
            {
                bool humanBottom = (life.SelectedRole == PlayerRole.Bottom) == _mgr.WhiteIsBottom;
                bool byBottom = life.EndReason == LifecycleEndReason.TechniqueFinished;
                bool byTop = life.EndReason == LifecycleEndReason.PassSuccess || life.EndReason == LifecycleEndReason.GuardOpened;
                if (life.EndReason == LifecycleEndReason.GuardOpened && !humanBottom) ResultLabel = "ガードを開けた";
                if (byBottom || byTop)
                    ResultLabel = (byBottom == humanBottom ? "成功　" : "相手の") + ResultLabel.Replace("　成功", "");
            }

            if (_mgr.Tutorial) HintLabel = _mgr.TutorialEndHint;

            if (id == null) return;
            var seq = BJJSequences.ById(id);
            int index = System.Array.IndexOf(BJJSequences.All, seq);
            if (index < 0) return;

            float startMs = BJJSequences.StepStartMs(seq, Mathf.Min(fromStep, seq.Steps.Length - 1));
            _player.Loop = false;
            _player.Speed = 1f;
            _player.PlayFrom(index, startMs, false);
            _owning = true;
            // Let spectate mode watch the whole finish before it restarts.
            life.AutoRestartDelayMs = (seq.DurationMs - startMs) + 2000f;
        }

        void Release(BJJSessionLifecycle life)
        {
            ResultLabel = "";
            life.AutoRestartDelayMs = BJJSessionLifecycle.SpectateAutoRestartMs;
            if (!_owning) return;
            _owning = false;
            _player.Stop();
        }

        public static string SideLabel(MatchSide s) => s == MatchSide.White ? "白" : "青";

        public static string MatchResultLabel(MatchState m)
        {
            string w = SideLabel(m.Winner) + "の勝ち";
            string score = m.White.Points + " - " + m.Blue.Points;
            switch (m.ResultKind)
            {
                case MatchResultKind.Submission:       return "一本　" + TechniqueLabel(m.WinningTechnique) + "　" + w;
                case MatchResultKind.Points:           return "時間切れ　ポイント " + score + " で" + w;
                case MatchResultKind.Advantages:       return "時間切れ　アドバンテージ " + m.White.Advantages + " - " + m.Blue.Advantages + " で" + w;
                case MatchResultKind.Penalties:        return "時間切れ　反則の少ない" + w;
                case MatchResultKind.RefereeDecision:  return "時間切れ　レフェリー判定で" + w;
                case MatchResultKind.Disqualification: return "反則 4 回で失格　" + w;
                default:                               return "";
            }
        }

        public static string SequenceIdFor(Technique t)
        {
            switch (t)
            {
                case Technique.ScissorSweep: return "scissor_sweep";
                case Technique.Triangle:     return "triangle";
                case Technique.Omoplata:     return "omoplata";
                case Technique.HipBump:      return "hip_bump";
                case Technique.CrossCollar:  return "cross_collar";
                case Technique.ArmBar:       return "armbar";
                case Technique.RearNakedChoke: return "rear_naked_choke";
                case Technique.Americana:    return "americana";
                case Technique.StraightAnkleLock: return "single_x_ankle_lock";
                default:                     return null; // FlowerSweep: no sequence authored yet
            }
        }

        public static string TechniqueLabel(Technique t)
        {
            switch (t)
            {
                case Technique.ScissorSweep: return "シザースイープ";
                case Technique.FlowerSweep:  return "フラワースイープ";
                case Technique.Triangle:     return "三角絞め";
                case Technique.Omoplata:     return "オモプラッタ";
                case Technique.HipBump:      return "ヒップバンプスイープ";
                case Technique.CrossCollar:  return "十字絞め";
                case Technique.StraightAnkleLock: return "アキレス腱固め";
                default:                     return SubmissionOps.TechniqueName(t);
            }
        }
    }
}
