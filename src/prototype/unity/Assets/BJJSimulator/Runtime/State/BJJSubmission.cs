// PURE — the fight over a submission that has been locked in (match_rules_v1 §8).
//
// A confirmed choke / joint lock is not an instant win: it starts at a partial
// tightness, the attacker works to finish and the defender works to get out.
// Tightness 1 → tap. Tightness 0, or the hold lasting too long → escaped.
//
// v1.2 (§8.2-8.6): every technique has its own rates, the defender picks a way
// out that suits the technique or makes it worse, the attacker can re-angle or
// chain into another technique, and a hold kept deep long enough finishes by
// itself (a choke puts the defender to sleep, a joint lock comes on).

namespace BJJSimulator
{
    public enum SubmissionResult { None, Tap, Escaped }

    public enum SubmissionKind { Other, Choke, Joint }

    // §8.3 — how the defender tries to get out. Auto (an input only): the AI picks.
    public enum SubmissionEscape { Auto, Hold, Posture, PullOut, Protect, Turn }

    // §8.4 — what the attacker does about it. Auto (an input only): the AI picks.
    // Switch is a one-off action; pass it for a single step.
    public enum SubmissionAttackMode { Auto, Squeeze, Adjust, Switch }

    public enum EscapeEffect { Fair, Good, Bad }

    // §8.6 — how the fight ended, in more detail than SubmissionResult.
    public enum SubmissionFinish { None, Tap, Asleep, Locked, GaveUp, Escaped, TimedOut }

    // §8.6 — where the two end up after an escape.
    public enum SubmissionAftermath { Same, DefenderPast, AttackerOnTop }

    // §8.2 — one technique's character. Rates are tightness per second.
    public struct SubmissionProfile
    {
        public SubmissionKind Kind;
        public float Base;          // with nobody working
        public float Attack;        // at full attacker effort
        public float Defend;        // at full defender effort
        public float EarlyDefend;   // defence scale while tightness < EarlyLine
        public float DangerDefend;  // defence scale while tightness >= DangerLine
        public float DangerMs;      // this long in the danger zone finishes it (0 = never)
        public float HoldMs;        // the hold cannot be kept longer
    }

    // What the two sides chose this step. default = both left to the AI.
    public struct SubmissionInput
    {
        public SubmissionEscape     Escape;
        public SubmissionAttackMode Attack;
        public bool                 Tap;        // the defender gives up
        public bool                 NoChains;   // never change technique (see the 4-argument Step)
    }

    public struct SubmissionState
    {
        public bool             Live;
        public Technique        Tech;
        public MatchSide        Attacker;
        public float            Tightness;   // 0..1
        public float            ElapsedMs;
        public float            AiAttack;    // effort an AI attacker / defender puts in
        public float            AiDefend;
        public SubmissionResult Result;

        // v1.2
        public long                StartMs;        // seeds the AI's choices
        public float               AttackerSkill;  // 0..1, opponent_ai_v1 §4.12
        public float               DefenderSkill;
        public Technique           FirstTech;      // what the fight started as
        public SubmissionEscape    Escape;         // the defender's current way out (Auto = Hold)
        public float               EscapeMs;       // how long it has been that one
        public bool                Adjusting;      // the attacker is re-angling
        public float               TechMs;         // time on the current technique
        public float               DangerMs;       // time spent at or above DangerLine in a row
        public int                 Chains;         // technique changes so far
        public float               SwitchWaitMs;   // until the next change is allowed
        public bool                SwitchFailed;   // the last Switch had nothing to go to
        public SubmissionFinish    Finish;
        public SubmissionAftermath After;          // valid when Result == Escaped
        // athlete_attributes_v1 §7.3: the pair's multipliers (0 = 1).
        public float AttackMul, DefendMul;
    }

    public static class SubmissionOps
    {
        public const float StartTightness = 0.4f;
        // v1.1 rates: still what a technique without a profile gets.
        public const float BaseRate   = 0.10f;   // per second, with nobody working
        public const float AttackRate = 0.30f;   // per second at full attacker effort
        public const float DefendRate = 0.45f;   // per second at full defender effort
        public const float MaxMs      = 6000f;   // the hold cannot be kept longer

        // §8.2
        public const float EarlyLine  = 0.55f;
        public const float DangerLine = 0.85f;

        // §8.3
        public const float GoodScale      = 1.3f;
        public const float FairScale      = 0.9f;
        public const float BadScale       = 0.2f;
        public const float BadFeed        = 0.10f;   // per second, on top
        public const float EscapeSettleMs = 400f;
        public const float SettlingScale  = 0.35f;

        // §8.4
        public const float AdjustScale    = 0.9f;
        public const float SwitchCost     = 0.08f;
        public const float SwitchFloor    = 0.25f;
        public const float SwitchFailCost = 0.12f;
        public const float SwitchWait     = 1500f;
        public const int   MaxChains      = 2;

        // §8.5
        public const float AiEscapeThinkMs = 1200f;
        public const float AiAttackThinkMs = 900f;
        public const float AiSwitchBelow   = 0.5f;

        // ---------------------------------------------------------------------
        // Tables (§8.2-8.4, §8.6)
        // ---------------------------------------------------------------------

        static SubmissionProfile Mk(SubmissionKind kind, float b, float a, float d,
            float early, float danger, float dangerMs, float holdMs)
            => new SubmissionProfile
            {
                Kind = kind, Base = b, Attack = a, Defend = d,
                EarlyDefend = early, DangerDefend = danger, DangerMs = dangerMs, HoldMs = holdMs,
            };

        public static SubmissionProfile ProfileOf(Technique t)
        {
            switch (t)
            {
                case Technique.Triangle:          return Mk(SubmissionKind.Choke, 0.07f, 0.22f, 0.30f, 1.0f, 0.60f, 1500f, 8000f);
                case Technique.CrossCollar:       return Mk(SubmissionKind.Choke, 0.07f, 0.24f, 0.32f, 1.0f, 0.60f, 1500f, 7000f);
                case Technique.BowAndArrow:       return Mk(SubmissionKind.Choke, 0.08f, 0.26f, 0.34f, 0.9f, 0.50f, 1200f, 7000f);
                case Technique.LoopChoke:         return Mk(SubmissionKind.Choke, 0.05f, 0.34f, 0.40f, 1.1f, 0.60f, 1200f, 5000f);
                case Technique.Guillotine:        return Mk(SubmissionKind.Choke, 0.07f, 0.26f, 0.34f, 1.0f, 0.60f, 1500f, 6500f);
                case Technique.RearNakedChoke:    return Mk(SubmissionKind.Choke, 0.08f, 0.22f, 0.32f, 0.9f, 0.50f, 1200f, 9000f);
                case Technique.ArmBar:            return Mk(SubmissionKind.Joint, 0.03f, 0.62f, 0.66f, 1.3f, 0.45f, 500f, 5000f);
                case Technique.Kimura:            return Mk(SubmissionKind.Joint, 0.03f, 0.54f, 0.60f, 1.3f, 0.50f, 600f, 5500f);
                case Technique.Americana:         return Mk(SubmissionKind.Joint, 0.03f, 0.54f, 0.62f, 1.3f, 0.50f, 600f, 5000f);
                case Technique.Omoplata:          return Mk(SubmissionKind.Joint, 0.02f, 0.42f, 0.48f, 1.3f, 0.55f, 700f, 6000f);
                case Technique.StraightAnkleLock: return Mk(SubmissionKind.Joint, 0.04f, 0.60f, 0.66f, 1.3f, 0.45f, 500f, 4500f);
                default:                          return Mk(SubmissionKind.Other, BaseRate, AttackRate, DefendRate, 1f, 1f, 0f, MaxMs);
            }
        }

        public static SubmissionKind KindOf(Technique t) => ProfileOf(t).Kind;

        static EscapeEffect Pick(SubmissionEscape e, EscapeEffect posture, EscapeEffect pullOut,
            EscapeEffect protect, EscapeEffect turn)
        {
            switch (e)
            {
                case SubmissionEscape.Posture: return posture;
                case SubmissionEscape.PullOut: return pullOut;
                case SubmissionEscape.Protect: return protect;
                case SubmissionEscape.Turn:    return turn;
                default:                       return EscapeEffect.Fair;   // Hold / Auto
            }
        }

        // §8.3: how well a way out works against a technique.
        public static EscapeEffect EffectOf(Technique t, SubmissionEscape e)
        {
            const EscapeEffect G = EscapeEffect.Good, F = EscapeEffect.Fair, B = EscapeEffect.Bad;
            switch (t)
            {
                //                                               posture pull protect turn
                case Technique.Triangle:          return Pick(e, G, F, F, B);
                case Technique.CrossCollar:       return Pick(e, G, F, F, B);
                case Technique.BowAndArrow:       return Pick(e, B, F, F, G);
                case Technique.LoopChoke:         return Pick(e, G, F, F, B);
                case Technique.Guillotine:        return Pick(e, B, F, F, G);
                case Technique.RearNakedChoke:    return Pick(e, B, F, G, F);
                case Technique.ArmBar:            return Pick(e, F, G, F, B);
                case Technique.Kimura:            return Pick(e, F, B, G, F);
                case Technique.Americana:         return Pick(e, B, G, F, F);
                case Technique.Omoplata:          return Pick(e, F, B, F, G);
                case Technique.StraightAnkleLock: return Pick(e, F, G, F, B);
                default:                          return F;
            }
        }

        // The way out that works best (Hold for a technique without a table row).
        public static SubmissionEscape BestEscape(Technique t)
        {
            if (EffectOf(t, SubmissionEscape.Posture) == EscapeEffect.Good) return SubmissionEscape.Posture;
            if (EffectOf(t, SubmissionEscape.PullOut) == EscapeEffect.Good) return SubmissionEscape.PullOut;
            if (EffectOf(t, SubmissionEscape.Protect) == EscapeEffect.Good) return SubmissionEscape.Protect;
            if (EffectOf(t, SubmissionEscape.Turn)    == EscapeEffect.Good) return SubmissionEscape.Turn;
            return SubmissionEscape.Hold;
        }

        // §8.4: the technique the attacker can move to against this way out.
        public static bool ChainFor(Technique t, SubmissionEscape e, out Technique to)
        {
            to = t;
            switch (t)
            {
                case Technique.Triangle:
                    if (e == SubmissionEscape.Posture) { to = Technique.ArmBar;   return true; }
                    if (e == SubmissionEscape.PullOut) { to = Technique.Omoplata; return true; }
                    return false;
                case Technique.CrossCollar:
                    if (e == SubmissionEscape.Posture) { to = Technique.ArmBar; return true; }
                    return false;
                case Technique.BowAndArrow:
                    if (e == SubmissionEscape.Turn) { to = Technique.ArmBar; return true; }
                    return false;
                case Technique.LoopChoke:
                    if (e == SubmissionEscape.Posture) { to = Technique.Guillotine; return true; }
                    return false;
                case Technique.Guillotine:
                    if (e == SubmissionEscape.PullOut) { to = Technique.Kimura; return true; }
                    return false;
                case Technique.RearNakedChoke:
                    if (e == SubmissionEscape.Protect) { to = Technique.ArmBar;      return true; }
                    if (e == SubmissionEscape.PullOut) { to = Technique.BowAndArrow; return true; }
                    return false;
                case Technique.ArmBar:
                    if (e == SubmissionEscape.PullOut) { to = Technique.Omoplata; return true; }
                    if (e == SubmissionEscape.Protect) { to = Technique.Triangle; return true; }
                    return false;
                case Technique.Kimura:
                    if (e == SubmissionEscape.Posture) { to = Technique.Guillotine; return true; }
                    if (e == SubmissionEscape.Protect) { to = Technique.ArmBar;     return true; }
                    return false;
                case Technique.Americana:
                    if (e == SubmissionEscape.Turn) { to = Technique.Kimura; return true; }
                    return false;
                case Technique.Omoplata:
                    if (e == SubmissionEscape.Turn) { to = Technique.ArmBar; return true; }
                    return false;
                default:
                    return false;
            }
        }

        // §8.6: where the two end up when this way out takes the tightness to 0.
        public static SubmissionAftermath AftermathFor(Technique t, SubmissionEscape e)
        {
            if (e == SubmissionEscape.Posture && (t == Technique.Triangle || t == Technique.ArmBar))
                return SubmissionAftermath.DefenderPast;
            if (e == SubmissionEscape.Turn && t == Technique.Guillotine)
                return SubmissionAftermath.DefenderPast;
            if (e == SubmissionEscape.PullOut && t == Technique.StraightAnkleLock)
                return SubmissionAftermath.DefenderPast;
            if (e == SubmissionEscape.Turn && t == Technique.Omoplata)
                return SubmissionAftermath.AttackerOnTop;
            return SubmissionAftermath.Same;
        }

        // Names for the HUD / result line (the new techniques have no label in
        // BJJFinishDirector.TechniqueLabel yet). Null for a non-submission.
        public static string TechniqueName(Technique t)
        {
            switch (t)
            {
                case Technique.Triangle:          return "三角絞め";
                case Technique.CrossCollar:       return "十字絞め";
                case Technique.BowAndArrow:       return "送り襟絞め";
                case Technique.LoopChoke:         return "ループチョーク";
                case Technique.Guillotine:        return "ギロチン";
                case Technique.RearNakedChoke:    return "裸絞め";
                case Technique.ArmBar:            return "腕十字";
                case Technique.Kimura:            return "キムラ";
                case Technique.Americana:         return "アメリカーナ";
                case Technique.Omoplata:          return "オモプラッタ";
                case Technique.StraightAnkleLock: return "アキレス腱固め";
                default:                          return null;
            }
        }

        public static string EscapeName(SubmissionEscape e)
        {
            switch (e)
            {
                case SubmissionEscape.Posture: return "姿勢を作る";
                case SubmissionEscape.PullOut: return "抜く";
                case SubmissionEscape.Protect: return "守る";
                case SubmissionEscape.Turn:    return "回る";
                default:                       return "耐える";
            }
        }

        // ---------------------------------------------------------------------
        // Start
        // ---------------------------------------------------------------------

        // The AI's effort is fixed for the whole fight: partly how fresh it is,
        // partly how well it happens to catch / defend this one (nowMs-seeded).
        public static SubmissionState Start(Technique tech, MatchSide attacker,
            float attackerStamina, float defenderStamina, long nowMs)
            => Start(tech, attacker, attackerStamina, defenderStamina, nowMs, 0.5f, 0.5f);

        // With the AI's skill on each side (§8.5); 0.5 is the tuned default.
        public static SubmissionState Start(Technique tech, MatchSide attacker,
            float attackerStamina, float defenderStamina, long nowMs,
            float attackerSkill, float defenderSkill)
        {
            float h1 = OpponentAI.ThinkDelay(nowMs, 11, 0, 100) / 100f;
            // A different time scale, or the two would move in step with each other.
            float h2 = OpponentAI.ThinkDelay(nowMs / 37, 12, 0, 100) / 100f;
            return new SubmissionState
            {
                Live      = true,
                Tech      = tech,
                Attacker  = attacker,
                Tightness = StartTightness,
                AiAttack  = (0.5f + 0.5f * h1) * (0.6f + 0.4f * Clamp01(attackerStamina)),
                AiDefend  = (0.6f + 0.4f * h2) * (0.6f + 0.4f * Clamp01(defenderStamina)),
                StartMs       = nowMs,
                AttackerSkill = Clamp01(attackerSkill),
                DefenderSkill = Clamp01(defenderSkill),
                FirstTech     = tech,
                Escape        = SubmissionEscape.Hold,
            };
        }

        // ---------------------------------------------------------------------
        // Step
        // ---------------------------------------------------------------------

        // Efforts only: both sides' choices are left to the AI, and the technique
        // never changes — a caller that does not pass choices does not show the
        // technique the fight moved to either.
        public static SubmissionState Step(SubmissionState s, float attackEffort, float defendEffort, float dtMs)
            => Step(s, attackEffort, defendEffort, dtMs, new SubmissionInput { NoChains = true });

        public static SubmissionState Step(SubmissionState s, float attackEffort, float defendEffort, float dtMs,
            SubmissionInput inp)
        {
            if (!s.Live) return s;
            float dt = dtMs / 1000f;
            s.ElapsedMs += dtMs;
            s.TechMs    += dtMs;
            s.EscapeMs  += dtMs;
            s.SwitchWaitMs = System.Math.Max(0f, s.SwitchWaitMs - dtMs);

            if (inp.Tap)
            {
                s.Live = false; s.Result = SubmissionResult.Tap; s.Finish = SubmissionFinish.GaveUp;
                return s;
            }

            // The defender's way out.
            SubmissionEscape esc = inp.Escape == SubmissionEscape.Auto ? AiEscape(s) : inp.Escape;
            if (esc != CurrentEscape(s)) { s.Escape = esc; s.EscapeMs = 0f; }

            // The attacker's answer to it.
            SubmissionAttackMode atk = inp.Attack == SubmissionAttackMode.Auto ? AiAttackMode(s, !inp.NoChains) : inp.Attack;
            if (atk == SubmissionAttackMode.Switch)
            {
                s.Adjusting = false;
                if (!inp.NoChains) s = TrySwitch(s);
            }
            else s.Adjusting = atk == SubmissionAttackMode.Adjust;

            SubmissionProfile p = ProfileOf(s.Tech);
            SubmissionEscape cur = CurrentEscape(s);
            EscapeEffect effect = EffectOf(s.Tech, cur);
            float fx, feed = 0f;
            if (cur != SubmissionEscape.Hold && s.EscapeMs < EscapeSettleMs) fx = SettlingScale;
            else if (effect == EscapeEffect.Good) fx = s.Adjusting ? FairScale : GoodScale;
            else if (effect == EscapeEffect.Bad) { fx = BadScale; feed = BadFeed; }
            else fx = FairScale;
            float zone = s.Tightness < EarlyLine ? p.EarlyDefend : s.Tightness >= DangerLine ? p.DangerDefend : 1f;
            float attackScale = s.Adjusting ? AdjustScale : 1f;

            float am = s.AttackMul > 0f ? s.AttackMul : 1f, dm = s.DefendMul > 0f ? s.DefendMul : 1f;
            s.Tightness += (p.Base + p.Attack * am * attackScale * Clamp01(attackEffort)
                            - p.Defend * dm * fx * zone * Clamp01(defendEffort) + feed) * dt;

            if (s.Tightness >= DangerLine) s.DangerMs += dtMs; else s.DangerMs = 0f;

            if (s.Tightness >= 1f)
            {
                s.Tightness = 1f; s.Live = false; s.Result = SubmissionResult.Tap; s.Finish = SubmissionFinish.Tap;
            }
            else if (p.DangerMs > 0f && s.DangerMs >= p.DangerMs)
            {
                // Held deep long enough: asleep (choke) / the lock is on (joint).
                s.Tightness = 1f; s.Live = false; s.Result = SubmissionResult.Tap;
                s.Finish = p.Kind == SubmissionKind.Choke ? SubmissionFinish.Asleep : SubmissionFinish.Locked;
            }
            else if (s.Tightness <= 0f)
            {
                s.Tightness = 0f; s.Live = false; s.Result = SubmissionResult.Escaped;
                s.Finish = SubmissionFinish.Escaped;
                s.After = AftermathFor(s.Tech, cur);
            }
            else if (s.TechMs >= p.HoldMs)
            {
                s.Live = false; s.Result = SubmissionResult.Escaped;
                s.Finish = SubmissionFinish.TimedOut;
                s.After = SubmissionAftermath.Same;
            }
            return s;
        }

        static SubmissionEscape CurrentEscape(SubmissionState s)
            => s.Escape == SubmissionEscape.Auto ? SubmissionEscape.Hold : s.Escape;

        // §8.4: move to the technique that suits the defender's way out.
        static SubmissionState TrySwitch(SubmissionState s)
        {
            if (s.SwitchWaitMs > 0f || s.Chains >= MaxChains) return s;
            s.SwitchWaitMs = SwitchWait;
            Technique to;
            if (ChainFor(s.Tech, CurrentEscape(s), out to))
            {
                s.Tech = to;
                s.Tightness = System.Math.Max(SwitchFloor, s.Tightness - SwitchCost);
                s.TechMs = 0f;
                s.DangerMs = 0f;
                s.Chains += 1;
                s.SwitchFailed = false;
            }
            else
            {
                // Nothing to go to: the hold was loosened for nothing.
                s.Tightness -= SwitchFailCost;
                s.SwitchFailed = true;
            }
            return s;
        }

        // ---------------------------------------------------------------------
        // AI choices (§8.5): decided from the start time, no random numbers.
        // ---------------------------------------------------------------------

        // Reads out of 10 — the same curve as OpponentAI's counter reads (§4.12).
        static int ReadChance(float skill) => 2 + (int)System.Math.Floor(6f * Clamp01(skill) + 0.5f);

        // The steps (13, 17, 7) are odd and not multiples of 5, so the roll walks
        // through every value as the slot advances instead of repeating.
        static SubmissionEscape AiEscape(SubmissionState s)
        {
            int slot = (int)(s.ElapsedMs / AiEscapeThinkMs);
            long roll = OpponentAI.ThinkDelay(s.StartMs / 7 + slot * 13, 21, 0, 10);
            if (roll < ReadChance(s.DefenderSkill)) return BestEscape(s.Tech);
            long pick = OpponentAI.ThinkDelay(s.StartMs / 11 + slot * 17, 22, 0, 4);
            switch (pick)
            {
                case 0:  return SubmissionEscape.Posture;
                case 1:  return SubmissionEscape.PullOut;
                case 2:  return SubmissionEscape.Protect;
                default: return SubmissionEscape.Turn;
            }
        }

        static SubmissionAttackMode AiAttackMode(SubmissionState s, bool chains)
        {
            int slot = (int)(s.ElapsedMs / AiAttackThinkMs);
            long roll = OpponentAI.ThinkDelay(s.StartMs / 13 + slot * 7, 23, 0, 10);
            if (roll >= ReadChance(s.AttackerSkill)) return SubmissionAttackMode.Squeeze;
            SubmissionEscape cur = CurrentEscape(s);
            Technique to;
            if (chains && s.Chains < MaxChains && s.SwitchWaitMs <= 0f && s.Tightness < AiSwitchBelow &&
                s.EscapeMs >= EscapeSettleMs && ChainFor(s.Tech, cur, out to))
                return SubmissionAttackMode.Switch;
            return EffectOf(s.Tech, cur) == EscapeEffect.Good ? SubmissionAttackMode.Adjust : SubmissionAttackMode.Squeeze;
        }

        // A human's effort: a meter that each button press tops up and that
        // drains by itself, so it has to be mashed.
        public static float Mash(float meter, bool pressed, float dtMs)
            => Clamp01(meter - 1.2f * dtMs / 1000f + (pressed ? 0.28f : 0f));

        static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;
    }
}
