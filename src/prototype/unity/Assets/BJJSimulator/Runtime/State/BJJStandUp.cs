// PURE — the standing phase that opens a match. See docs/design/match_rules_v1.md §7.
//
// Both athletes move freely on the mat, fight for sleeve and collar grips, and
// from there shoot a double-leg takedown or pull guard. Grips change how long
// the defender has to stuff a shot. A takedown or guard pull ends the phase and
// decides who starts the ground exchange on the bottom.

using System;
using System.Collections.Generic;

namespace BJJSimulator
{
    public enum StandPhase { Neutral, ShotIncoming, Resolving }
    public enum StandEventKind { ShotStarted, ShotStuffed, Takedown, GuardPulled, GripTaken, GripBroken, OutOfBounds,
                                 GripBreakFailed, AttackWhiffed, LegEntry }
    // What is coming in during ShotIncoming. DoubleLeg, FootSweep and Imanari are
    // answered low (hips back); SnapDown is answered high (frame, or stand tall).
    public enum StandAttack { DoubleLeg, SnapDown, FootSweep, Imanari }
    public enum StandGripKind { Sleeve, Collar }
    public enum StandGripState { None, Reaching, Held }

    public struct StandEvent
    {
        public StandEventKind Kind;
        public MatchSide      By;    // shooter / puller / gripper / breaker / who stepped out
        public StandGripKind  Grip;  // GripTaken, GripBroken, GripBreakFailed
        public StandAttack    Attack; // ShotStarted, ShotStuffed, Takedown, AttackWhiffed
    }

    // One tick of intent. Move is in mat coordinates; the flags are triggers.
    public struct StandInput
    {
        public float MoveX, MoveZ;
        public bool Sleeve, Collar, Break, Shoot, Pull, Sprawl;
        public bool Stance;          // trigger: switch between the high and the low stance
        public bool Frame;           // held: stiff-arm the opponent's collarbone
        public bool Snap, Sweep, Imanari; // triggers: snap-down, foot sweep, Imanari roll
    }

    public struct StandGrip
    {
        public StandGripState State;
        public long SinceMs;         // when the reach started / the grip was made
        public long LockedUntilMs;   // after being broken
        public long NeedMs;          // how long this reach takes (set when it starts)
        public float Weak;           // loosened by a failed break or a failed snap-down
    }

    // What the athlete's build does to the standing exchange (BJJAthlete.cs).
    // All zero = not set = neutral.
    public struct StandMods
    {
        public float Speed, ReachMul, GripBreak, Yield;   // multipliers; Yield = share of being dragged (0.5 = even)
        public long  WindowDeltaMs;                        // added to the defender's window when this athlete attacks
        public float SpeedOr1 => Speed > 0f ? Speed : 1f;
        public float ReachOr1 => ReachMul > 0f ? ReachMul : 1f;
        public float GripBreakOr1 => GripBreak > 0f ? GripBreak : 1f;
        public float YieldOrHalf => Yield > 0f ? Yield : 0.5f;

        public static StandMods Of(AthleteProfile self, AthleteProfile opp)
        {
            AthleteTraits t = AthleteOps.TraitsFor(self);
            AthleteMatchup m = AthleteOps.Matchup(self, opp);
            return new StandMods
            {
                Speed = t.Speed, ReachMul = AthleteOps.ActionTimeMul(t), GripBreak = m.GripBreak,
                Yield = m.TetherYield, WindowDeltaMs = m.ShotWindowDeltaMs,
            };
        }
    }

    public struct StandFighter
    {
        public StandMods Mods;
        public float X, Z;           // mat coordinates, metres, centre of the mat = origin
        public StandGrip Sleeve, Collar;
        public long BreakReadyMs, NoShotUntilMs, NoSprawlUntilMs;
        public float Advance;        // -1..1: how much the last step went toward the opponent
        public bool Reaching => Sleeve.State == StandGripState.Reaching || Collar.State == StandGripState.Reaching;
        public float Stride, Walk;   // gait phase (radians) and 0..1 walking amount, for the pose
        public bool Tied => Sleeve.State == StandGripState.Held || Collar.State == StandGripState.Held;
        public bool Low;             // low stance (hips down) — high otherwise
        public long StanceLockMs;    // no stance change before this
        public bool Frame;           // the frame input is held
        public float Level, FrameAmt; // 0..1, eased, for the pose
    }

    public struct StandState
    {
        public StandPhase Phase;
        public long       PhaseEnteredMs;
        public MatchSide  Actor;            // shooter (ShotIncoming) or whoever ended the phase (Resolving)
        public bool       ActorEndsOnTop;   // Resolving: takedown → true, guard pull → false
        public long       ShotWindowMs;     // this shot's stuff window
        public StandAttack Attack;          // ShotIncoming / Resolving: what was thrown
        public bool       LegEntry;         // Resolving: the actor rolled under into single-leg X
        public StandFighter White, Blue;

        public float Gap
        {
            get { float dx = White.X - Blue.X, dz = White.Z - Blue.Z; return (float)Math.Sqrt(dx * dx + dz * dz); }
        }
    }

    public static class StandOps
    {
        public const float MatHalf = 4f, StartGap = 2.4f, MinGap = 0.62f, TetherGap = 0.85f;
        public const float GripRange = 0.95f, GripLoseRange = 1.0f, ShotRange = 1.6f, StuffedGap = 1.2f;
        public const float FreeSpeed = 1.3f, TiedSpeed = 0.6f, BackwardFactor = 0.75f;
        public const long ReachMs = 350, BreakCooldownMs = 1500, BrokenLockMs = 900;
        public const long ShotWindowBaseMs = 900, SleeveShotBonusMs = 250, CollarDefenceMs = 300;
        public const long ReachingPenaltyMs = 250, SteppingInPenaltyMs = 150, MinShotWindowMs = 350;
        public const float LongShotMsPerMetre = 600f;   // every metre past 1.0 gives the defender this much more
        public const long StuffedLockMs = 1500, WhiffedSprawlLockMs = 600;

        // v3: stance, frame, grip depth, and the attacks that read them (match_rules_v1 §7.2b).
        public const long StanceLockMs = 400;
        public const float LowSpeed = 0.75f, FrameSpeed = 0.8f, FrameGap = 0.80f;
        public const long LowDefenceMs = 250, HighDefenceMs = -150, LowShooterMs = -150, HighShooterMs = 100;
        public const long FrameLowMs = 200, FrameHighMs = -150;
        public const long ReachVsFrameCollarMs = 700, ReachVsFrameSleeveMs = 350, ReachVsLowCollarMs = 250;
        public const float GripStartDepth = 0.4f, GripBreakable = 0.7f, BreakLoosens = 0.35f;
        public const long GripDeepenMs = 1500, FailedBreakCooldownMs = 800;
        public const long SnapWindowMs = 600, SnapVsCollarMs = 200, SnapWithSleeveMs = -150;
        public const long SweepWindowMs = 650, SweepVsWalkingMs = -200, SweepVsHighMs = -150, SweepVsLowMs = 350;
        public const long ImanariWindowMs = 700, ImanariVsCollarMs = 250;
        public const float ImanariMinGap = 0.9f;
        public const long MinAttackWindowMs = 300;

        public static float GripDepth(StandGrip g, long nowMs)
        {
            if (g.State != StandGripState.Held) return 0f;
            float d = GripStartDepth + (1f - GripStartDepth) * Math.Min(1f, (nowMs - g.SinceMs) / (float)GripDeepenMs) - g.Weak;
            return d < 0f ? 0f : d;
        }

        // A frame works while the arm is free: not when the opponent has that
        // sleeve, and not when both of the framer's hands are holding.
        public static bool FrameActive(StandFighter f, StandFighter opp) =>
            f.Frame && opp.Sleeve.State != StandGripState.Held
            && !(f.Sleeve.State == StandGripState.Held && f.Collar.State == StandGripState.Held);

        public static long SnapWindow(StandFighter attacker, StandFighter defender) =>
            Math.Max(MinAttackWindowMs, SnapWindowMs + attacker.Mods.WindowDeltaMs
                + (defender.Collar.State == StandGripState.Held ? SnapVsCollarMs : 0)
                + (attacker.Sleeve.State == StandGripState.Held ? SnapWithSleeveMs : 0));

        public static long SweepWindow(StandFighter attacker, StandFighter defender) =>
            Math.Max(MinAttackWindowMs, SweepWindowMs + attacker.Mods.WindowDeltaMs
                + (defender.Walk > 0.5f ? SweepVsWalkingMs : 0)
                + (defender.Low ? SweepVsLowMs : SweepVsHighMs));

        public static long ImanariWindow(StandFighter attacker, StandFighter defender) =>
            Math.Max(MinAttackWindowMs, ImanariWindowMs + attacker.Mods.WindowDeltaMs
                + (defender.Low ? LowDefenceMs : HighDefenceMs)
                + (defender.Collar.State == StandGripState.Held ? ImanariVsCollarMs : 0)
                - (defender.Advance > 0.5f ? SteppingInPenaltyMs : 0));

        // How long the defender has to sprawl on a shot started now.
        public static long ShotWindow(StandFighter shooter, StandFighter defender, float gap)
        {
            long w = ShotWindowBaseMs + shooter.Mods.WindowDeltaMs
                - (shooter.Sleeve.State == StandGripState.Held ? SleeveShotBonusMs : 0)
                + (defender.Collar.State == StandGripState.Held ? CollarDefenceMs : 0)
                + (long)(Math.Max(0f, gap - 1.0f) * LongShotMsPerMetre)
                - (defender.Reaching ? ReachingPenaltyMs : 0)          // hands out for a grip: shot goes under them
                - (defender.Advance > 0.5f ? SteppingInPenaltyMs : 0)  // caught stepping in
                + (defender.Low ? LowDefenceMs : HighDefenceMs)        // hips back / legs open
                + (shooter.Low ? LowShooterMs : HighShooterMs)         // already low / level change shows
                + (FrameActive(defender, shooter) ? (defender.Low ? FrameLowMs : FrameHighMs) : 0);
            return Math.Max(MinShotWindowMs, w);
        }

        public static StandState Initial(long nowMs)
        {
            var s = new StandState { Phase = StandPhase.Neutral, PhaseEnteredMs = nowMs };
            s.White.Z = StartGap * 0.5f;
            s.Blue.Z = -StartGap * 0.5f;
            return s;
        }

        public static StandState Step(StandState s, StandInput white, StandInput blue, long nowMs, float dtMs, List<StandEvent> events)
        {
            switch (s.Phase)
            {
                case StandPhase.Neutral:
                {
                    bool tied = s.White.Tied || s.Blue.Tied;
                    Posture(ref s.White, white, nowMs, dtMs);
                    Posture(ref s.Blue, blue, nowMs, dtMs);
                    Walk(ref s.White, s.Blue, white, tied, dtMs);
                    Walk(ref s.Blue, s.White, blue, tied, dtMs);
                    // A sprawl at nothing leaves the hips back for a moment.
                    if (white.Sprawl) s.White.NoSprawlUntilMs = nowMs + WhiffedSprawlLockMs;
                    if (blue.Sprawl)  s.Blue.NoSprawlUntilMs  = nowMs + WhiffedSprawlLockMs;
                    Constrain(ref s, tied, FrameActive(s.White, s.Blue) || FrameActive(s.Blue, s.White));

                    if (Outside(s.White) || Outside(s.Blue))
                    {
                        events.Add(new StandEvent { Kind = StandEventKind.OutOfBounds, By = Outside(s.White) ? MatchSide.White : MatchSide.Blue });
                        StandState r = Initial(nowMs);
                        r.White.Mods = s.White.Mods; r.Blue.Mods = s.Blue.Mods;
                        return r;
                    }

                    float gap = s.Gap;
                    Grips(ref s.White, s.Blue, white, MatchSide.White, gap, nowMs, events);
                    Grips(ref s.Blue, s.White, blue, MatchSide.Blue, gap, nowMs, events);
                    if (white.Break) Break(ref s.White, ref s.Blue, MatchSide.White, nowMs, events);
                    if (blue.Break)  Break(ref s.Blue, ref s.White, MatchSide.Blue, nowMs, events);

                    // White is read first; a same-tick clash is rare enough not to matter.
                    for (int i = 0; i < 2; i++)
                    {
                        MatchSide who = i == 0 ? MatchSide.White : MatchSide.Blue;
                        StandInput act = i == 0 ? white : blue;
                        StandFighter me = i == 0 ? s.White : s.Blue;
                        StandFighter opp = i == 0 ? s.Blue : s.White;
                        if (act.Pull && me.Tied)
                        {
                            s.Phase = StandPhase.Resolving; s.PhaseEnteredMs = nowMs;
                            s.Actor = who; s.ActorEndsOnTop = false;
                            events.Add(new StandEvent { Kind = StandEventKind.GuardPulled, By = who });
                            return s;
                        }
                        if (nowMs < me.NoShotUntilMs) continue;
                        bool go = false; StandAttack atk = StandAttack.DoubleLeg; long window = 0;
                        if (act.Shoot && gap <= ShotRange) { go = true; window = ShotWindow(me, opp, gap); }
                        else if (act.Snap && me.Collar.State == StandGripState.Held)
                        {
                            if (!opp.Low)
                            {
                                // An upright opponent does not come down: the puller is the one off balance.
                                if (i == 0) Whiff(ref s.White, nowMs); else Whiff(ref s.Blue, nowMs);
                                events.Add(new StandEvent { Kind = StandEventKind.AttackWhiffed, By = who, Attack = StandAttack.SnapDown });
                                continue;
                            }
                            go = true; atk = StandAttack.SnapDown; window = SnapWindow(me, opp);
                        }
                        else if (act.Sweep && me.Sleeve.State == StandGripState.Held && me.Collar.State == StandGripState.Held)
                        { go = true; atk = StandAttack.FootSweep; window = SweepWindow(me, opp); }
                        else if (act.Imanari && gap <= ShotRange && gap >= ImanariMinGap)
                        { go = true; atk = StandAttack.Imanari; window = ImanariWindow(me, opp); }
                        if (go)
                        {
                            s.Phase = StandPhase.ShotIncoming; s.PhaseEnteredMs = nowMs; s.Actor = who;
                            s.Attack = atk; s.ShotWindowMs = window;
                            events.Add(new StandEvent { Kind = StandEventKind.ShotStarted, By = who, Attack = atk });
                            return s;
                        }
                    }
                    return s;
                }

                case StandPhase.ShotIncoming:
                {
                    bool whiteShot = s.Actor == MatchSide.White;
                    StandInput din = whiteShot ? blue : white;
                    // The defender may still change posture while the attack comes in.
                    if (whiteShot) Posture(ref s.Blue, blue, nowMs, dtMs); else Posture(ref s.White, white, nowMs, dtMs);
                    StandFighter def = whiteShot ? s.Blue : s.White, atkr = whiteShot ? s.White : s.Blue;
                    bool answered = s.Attack == StandAttack.SnapDown
                        ? FrameActive(def, atkr) || !def.Low                       // head up
                        : din.Sprawl && nowMs >= def.NoSprawlUntilMs;              // hips back
                    if (answered)
                    {
                        events.Add(new StandEvent { Kind = StandEventKind.ShotStuffed, By = s.Actor, Attack = s.Attack });
                        if (s.Attack == StandAttack.Imanari)
                        {
                            // Rolled under and missed: the attacker is on their back with nothing to hold.
                            if (whiteShot) Release(ref s.White); else Release(ref s.Blue);
                            s.Phase = StandPhase.Resolving; s.PhaseEnteredMs = nowMs; s.ActorEndsOnTop = false; s.LegEntry = false;
                            return s;
                        }
                        if (whiteShot) Stuffed(ref s.White, s.Blue, nowMs, s.Attack); else Stuffed(ref s.Blue, s.White, nowMs, s.Attack);
                        s.Phase = StandPhase.Neutral; s.PhaseEnteredMs = nowMs;
                        return s;
                    }
                    if (nowMs - s.PhaseEnteredMs >= s.ShotWindowMs)
                    {
                        s.Phase = StandPhase.Resolving; s.PhaseEnteredMs = nowMs;
                        if (s.Attack == StandAttack.Imanari)
                        {
                            s.ActorEndsOnTop = false; s.LegEntry = true;
                            events.Add(new StandEvent { Kind = StandEventKind.LegEntry, By = s.Actor, Attack = s.Attack });
                        }
                        else
                        {
                            s.ActorEndsOnTop = true;
                            events.Add(new StandEvent { Kind = StandEventKind.Takedown, By = s.Actor, Attack = s.Attack });
                        }
                    }
                    return s;
                }

                default:
                    return s;   // Resolving: the platform plays the transition, then starts the ground exchange
            }
        }

        static bool Outside(StandFighter f) => Math.Abs(f.X) > MatHalf || Math.Abs(f.Z) > MatHalf;

        static void Posture(ref StandFighter f, StandInput i, long nowMs, float dtMs)
        {
            if (i.Stance && nowMs >= f.StanceLockMs) { f.Low = !f.Low; f.StanceLockMs = nowMs + StanceLockMs; }
            f.Frame = i.Frame;
            float k = Math.Min(1f, dtMs / 140f);
            f.Level += ((f.Low ? 1f : 0f) - f.Level) * k;
            f.FrameAmt += ((f.Frame ? 1f : 0f) - f.FrameAmt) * k;
        }

        static void Release(ref StandFighter f)
        {
            f.Sleeve.State = StandGripState.None; f.Collar.State = StandGripState.None;
        }

        // A snap-down on an upright opponent: nothing comes down, the collar grip slips.
        static void Whiff(ref StandFighter f, long nowMs)
        {
            f.NoShotUntilMs = nowMs + StuffedLockMs;
            f.Collar.Weak += BreakLoosens;
        }

        static void Walk(ref StandFighter f, StandFighter opp, StandInput i, bool tied, float dtMs)
        {
            float mx = i.MoveX, mz = i.MoveZ;
            float len = (float)Math.Sqrt(mx * mx + mz * mz);
            if (len > 1f) { mx /= len; mz /= len; len = 1f; }
            float ox = opp.X - f.X, oz = opp.Z - f.Z;
            float od = (float)Math.Sqrt(ox * ox + oz * oz);
            f.Advance = len > 0.1f && od > 1e-4f ? (mx * ox + mz * oz) / (od * len) : 0f;
            float step = (tied ? TiedSpeed : FreeSpeed) * f.Mods.SpeedOr1 * (f.Low ? LowSpeed : 1f) * (f.Frame ? FrameSpeed : 1f) * dtMs / 1000f;
            if (f.Advance < -0.5f) step *= BackwardFactor;     // backing up is slower than walking in
            f.X += mx * step; f.Z += mz * step;
            f.Stride += len * step * 9f;                       // one step ≈ 0.35 m
            if (f.Stride > 6.2831853f) f.Stride -= 6.2831853f;
            float want = len > 0.1f ? 1f : 0f;
            f.Walk += (want - f.Walk) * Math.Min(1f, dtMs / 120f);
        }

        // Keep the two apart, and together while either holds a grip.
        static void Constrain(ref StandState s, bool tied, bool framed)
        {
            float min = framed ? FrameGap : MinGap;
            float dx = s.White.X - s.Blue.X, dz = s.White.Z - s.Blue.Z;
            float d = (float)Math.Sqrt(dx * dx + dz * dz);
            if (d < 1e-4f) { dx = 0f; dz = 1f; d = 1f; s.White.Z += min * 0.5f; s.Blue.Z -= min * 0.5f; return; }
            float want = d < min ? min : (tied && d > TetherGap ? TetherGap : d);
            if (want == d) return;
            // The heavier, stronger one gives less ground.
            float yw = s.White.Mods.YieldOrHalf, yb = s.Blue.Mods.YieldOrHalf, sum = yw + yb;
            float k = (want - d) / d;
            s.White.X += dx * k * yw / sum; s.White.Z += dz * k * yw / sum;
            s.Blue.X  -= dx * k * yb / sum; s.Blue.Z  -= dz * k * yb / sum;
        }

        static void Grips(ref StandFighter f, StandFighter opp, StandInput i, MatchSide who, float gap, long nowMs, List<StandEvent> events)
        {
            // A framing arm is easy to catch; a framed collar is hard to reach; a low head is close.
            long sleeveMs = (long)((opp.Frame ? ReachVsFrameSleeveMs : ReachMs) * f.Mods.ReachOr1);
            long collarMs = (long)((FrameActive(opp, f) ? ReachVsFrameCollarMs : opp.Low ? ReachVsLowCollarMs : ReachMs) * f.Mods.ReachOr1);
            Grip(ref f.Sleeve, i.Sleeve && !f.Frame, i.Sleeve, who, StandGripKind.Sleeve, gap, nowMs, sleeveMs, events);
            Grip(ref f.Collar, i.Collar && !f.Frame, i.Collar, who, StandGripKind.Collar, gap, nowMs, collarMs, events);
        }

        static void Grip(ref StandGrip g, bool mayReach, bool toggle, MatchSide who, StandGripKind kind, float gap, long nowMs, long needMs, List<StandEvent> events)
        {
            if (toggle)
            {
                if (g.State != StandGripState.None) g.State = StandGripState.None;
                else if (mayReach && gap <= GripRange && nowMs >= g.LockedUntilMs)
                { g.State = StandGripState.Reaching; g.SinceMs = nowMs; g.NeedMs = needMs; g.Weak = 0f; }
            }
            if (g.State == StandGripState.Reaching)
            {
                if (gap > GripLoseRange) g.State = StandGripState.None;
                else if (nowMs - g.SinceMs >= g.NeedMs)
                {
                    g.State = StandGripState.Held; g.SinceMs = nowMs;
                    events.Add(new StandEvent { Kind = StandEventKind.GripTaken, By = who, Grip = kind });
                }
            }
        }

        // Strips the opponent's newer grip — if it is still shallow, or the
        // breaker is stepping back. A deep grip only loosens.
        static void Break(ref StandFighter me, ref StandFighter opp, MatchSide who, long nowMs, List<StandEvent> events)
        {
            if (nowMs < me.BreakReadyMs) return;
            bool sl = opp.Sleeve.State == StandGripState.Held, co = opp.Collar.State == StandGripState.Held;
            if (!sl && !co) return;
            bool takeCollar = co && (!sl || opp.Collar.SinceMs >= opp.Sleeve.SinceMs);
            StandGripKind kind = takeCollar ? StandGripKind.Collar : StandGripKind.Sleeve;
            float depth = GripDepth(takeCollar ? opp.Collar : opp.Sleeve, nowMs);
            if (depth > GripBreakable * me.Mods.GripBreakOr1 && me.Advance >= -0.5f)
            {
                if (takeCollar) opp.Collar.Weak += BreakLoosens; else opp.Sleeve.Weak += BreakLoosens;
                me.BreakReadyMs = nowMs + FailedBreakCooldownMs;
                events.Add(new StandEvent { Kind = StandEventKind.GripBreakFailed, By = who, Grip = kind });
                return;
            }
            if (takeCollar) { opp.Collar.State = StandGripState.None; opp.Collar.LockedUntilMs = nowMs + BrokenLockMs; }
            else            { opp.Sleeve.State = StandGripState.None; opp.Sleeve.LockedUntilMs = nowMs + BrokenLockMs; }
            me.BreakReadyMs = nowMs + BreakCooldownMs;
            events.Add(new StandEvent { Kind = StandEventKind.GripBroken, By = who, Grip = kind });
        }

        static void Stuffed(ref StandFighter shooter, StandFighter defender, long nowMs, StandAttack attack)
        {
            shooter.NoShotUntilMs = nowMs + StuffedLockMs;
            if (attack == StandAttack.SnapDown) return;                       // the grips stay, the chance is gone
            shooter.Collar.State = StandGripState.None;
            if (attack == StandAttack.FootSweep) return;                      // the sleeve stays
            shooter.Sleeve.State = StandGripState.None;
            float dx = shooter.X - defender.X, dz = shooter.Z - defender.Z;
            float d = (float)Math.Sqrt(dx * dx + dz * dz);
            if (d < 1e-4f || d >= StuffedGap) return;
            shooter.X = defender.X + dx / d * StuffedGap;
            shooter.Z = defender.Z + dz / d * StuffedGap;
        }

        // ── AI ────────────────────────────────────────────────────────────────
        // Pure: timing and choices derive from timestamps in the state (same
        // scheme as OpponentAI.ThinkDelay). skill 0 (white belt) .. 1 (black).

        static float DelayFactor(float skill) => skill <= 0.5f ? 1.6f - 1.2f * skill : 1.0f - 0.6f * (skill - 0.5f);
        static long Td(long seed, int salt, int min, int max, float f) => (long)(OpponentAI.ThinkDelay(seed, salt, min, max) * f);

        const int PlanTieUp = 0, PlanShoot = 1, PlanPull = 2, PlanWait = 3;

        public static StandInput AiInput(StandState s, MatchSide me, long nowMs, float skill = 0.5f)
        {
            var o = new StandInput();
            int salt = me == MatchSide.White ? 11 : 12;
            StandFighter I = me == MatchSide.White ? s.White : s.Blue;
            StandFighter O = me == MatchSide.White ? s.Blue : s.White;
            float f = DelayFactor(skill);
            long waited = nowMs - s.PhaseEnteredMs;

            if (s.Phase == StandPhase.ShotIncoming)
            {
                if (s.Actor == me) return o;
                // A long window (a shot from far out) is easy to see coming; a
                // short one (caught reaching or stepping in) is not.
                long baseMs = s.Attack == StandAttack.SnapDown ? SnapWindowMs : s.Attack == StandAttack.FootSweep ? SweepWindowMs
                            : s.Attack == StandAttack.Imanari ? ImanariWindowMs : ShotWindowBaseMs;
                int chance = 30 + (int)(35f * skill) + (int)((s.ShotWindowMs - baseMs) / 8);
                bool reads = OpponentAI.ThinkDelay(s.PhaseEnteredMs, salt + 60, 0, 100) < chance;
                long react = (long)((s.Attack == StandAttack.DoubleLeg ? 350 : 280) * f);
                bool now = reads && waited >= react && waited < s.ShotWindowMs;
                if (s.Attack == StandAttack.SnapDown)
                {
                    // Head up: frame if the arm is free, otherwise stand tall.
                    bool armFree = O.Sleeve.State != StandGripState.Held
                                   && !(I.Sleeve.State == StandGripState.Held && I.Collar.State == StandGripState.Held);
                    if (now && armFree) o.Frame = true;
                    else if (now && I.Low) o.Stance = true;
                }
                else o.Sprawl = now;
                return o;
            }
            if (s.Phase != StandPhase.Neutral) return o;

            float dx = O.X - I.X, dz = O.Z - I.Z;
            float d = (float)Math.Sqrt(dx * dx + dz * dz);
            float ux = d > 1e-4f ? dx / d : 0f, uz = d > 1e-4f ? dz / d : 1f;
            float circle = OpponentAI.ThinkDelay(s.PhaseEnteredMs, salt + 1, 0, 2) == 0 ? 1f : -1f;

            // Opening plan for this restart: tie up, shoot from range, grab a
            // sleeve and sit, or wait at range and answer what comes.
            int roll = (int)OpponentAI.ThinkDelay(s.PhaseEnteredMs, salt + 40, 0, 10);
            int plan = roll < 5 ? PlanTieUp : roll < 7 ? PlanShoot : roll < 9 ? PlanPull : PlanWait;
            int plan0 = plan;                                               // what they came to do, before the tie-up changes it
            bool lowStyle = OpponentAI.ThinkDelay(s.PhaseEnteredMs, salt + 53, 0, 100) < 35;   // some fight from a crouch
            long feel = Td(s.PhaseEnteredMs, salt + 41, 2000, 4500, f);     // measuring the distance first
            if (plan == PlanWait && (waited > feel + 3000 || I.Tied || O.Tied)) plan = PlanTieUp;
            if (plan == PlanShoot && (I.Tied || O.Tied)) plan = PlanTieUp;  // caught in the tie-up: fight from there
            bool committed = waited >= feel || I.Tied || O.Tied;

            // A puller with the skill for it sometimes rolls under instead (Imanari roll), from range.
            bool roller = plan == PlanPull && skill >= 0.45f && OpponentAI.ThinkDelay(s.PhaseEnteredMs, salt + 47, 0, 2) == 0
                          && !I.Tied && !O.Tied;
            float want = !committed || plan == PlanWait ? 1.5f : plan == PlanShoot ? 1.25f : roller ? 1.2f : 0.8f;
            float slack = want > 1f ? 0.12f : 0.08f;
            if (d > want + slack)      { o.MoveX = ux - uz * 0.35f * circle; o.MoveZ = uz + ux * 0.35f * circle; }
            else if (d < want - slack) { o.MoveX = -ux; o.MoveZ = -uz; }
            else if (want > 1f)        { o.MoveX = -uz * 0.6f * circle; o.MoveZ = ux * 0.6f * circle; }   // circle at range
            float edge = Math.Max(Math.Abs(I.X), Math.Abs(I.Z));
            if (edge > 3.0f) { o.MoveX -= I.X / edge * 1.2f; o.MoveZ -= I.Z / edge * 1.2f; }

            bool canShoot = d <= ShotRange && nowMs >= I.NoShotUntilMs;

            // Stance: low to shoot or to wait for a shot; tall to tie up. A low
            // head with the opponent's hand on the collar is asking to be snapped down.
            bool wantLow = committed && (plan0 == PlanShoot || plan0 == PlanWait || lowStyle);
            if (I.Low && O.Collar.State == StandGripState.Held)
            {
                long t = O.Collar.SinceMs;
                bool sees = OpponentAI.ThinkDelay(t, salt + 48, 0, 100) < 40 + (int)(40f * skill);
                if (sees && nowMs - t >= Td(t, salt + 49, 200, 600, f)) wantLow = false;
            }
            if (I.Low != wantLow && nowMs >= I.StanceLockMs) o.Stance = true;

            // Frame: the ones who do not want the tie-up keep the opponent off the collar.
            bool collarComing = O.Collar.State == StandGripState.Reaching || (O.Advance > 0.3f && !I.Tied);
            if ((plan0 == PlanShoot || plan0 == PlanWait || collarComing) && d < 1.1f && O.Sleeve.State != StandGripState.Held
                && I.Collar.State != StandGripState.Reaching && I.Sleeve.State != StandGripState.Reaching
                && OpponentAI.ThinkDelay(s.PhaseEnteredMs, salt + 50, 0, 100) < 30 + (int)(50f * skill))
                o.Frame = true;

            if (roller && committed && canShoot && d <= 1.4f && d >= ImanariMinGap && !O.Low
                && waited >= feel + Td(s.PhaseEnteredMs, salt + 51, 100, 700, f)) { o.Imanari = true; return o; }

            // Timing shot: the opponent's hands are out for a grip, or they are
            // walking in. Better belts see it more often and sooner.
            if (canShoot && !I.Tied && !O.Tied)
            {
                long seed = O.Reaching ? Math.Max(O.Sleeve.SinceMs, O.Collar.SinceMs) : s.PhaseEnteredMs + (long)(d * 1000f);
                bool opening = O.Reaching || (O.Advance > 0.5f && d < 1.3f && plan == PlanWait);
                bool sees = OpponentAI.ThinkDelay(seed, salt + 42, 0, 100) < 5 + (int)(25f * skill);
                long since = O.Reaching ? nowMs - seed : 200;
                if (opening && sees && since >= Td(seed, salt + 43, 100, 260, f)) { o.Shoot = true; return o; }
            }

            // Grips: sleeve first, then the collar (not for the one who came to shoot).
            // The collar is the first grip against a crouch (the head is right there).
            if (d <= GripRange && plan != PlanShoot && O.Low && I.Collar.State == StandGripState.None && plan != PlanPull)
            {
                long from = Math.Max(s.PhaseEnteredMs, I.Collar.LockedUntilMs);
                if (nowMs - from >= Td(from, salt + 3, 200, 700, f)) { o.Collar = true; o.Frame = false; }
            }
            else if (d <= GripRange && plan != PlanShoot)
            {
                if (I.Sleeve.State == StandGripState.None)
                {
                    long from = Math.Max(s.PhaseEnteredMs, I.Sleeve.LockedUntilMs);
                    o.Sleeve = nowMs - from >= Td(from, salt + 2, 200, 700, f);
                }
                else if (I.Sleeve.State == StandGripState.Held && I.Collar.State == StandGripState.None && plan != PlanPull)
                {
                    long from = Math.Max(I.Sleeve.SinceMs, I.Collar.LockedUntilMs);
                    o.Collar = nowMs - from >= Td(from, salt + 3, 300, 900, f);
                }
            }

            if (o.Sleeve || o.Collar) o.Frame = false;   // a hand that reaches is not framing

            // Strip the opponent's newer grip, some of the time.
            bool oSl = O.Sleeve.State == StandGripState.Held, oCo = O.Collar.State == StandGripState.Held;
            if ((oSl || oCo) && nowMs >= I.BreakReadyMs)
            {
                long since = Math.Max(oSl ? O.Sleeve.SinceMs : 0, oCo ? O.Collar.SinceMs : 0);
                bool will = OpponentAI.ThinkDelay(since, salt + 5, 0, 10) < 3 + (int)(4f * skill + 0.5f);
                o.Break = will && nowMs - since >= Td(since, salt + 4, 500, 1400, f);
                // A grip that has set is stripped stepping back.
                bool collarNewer = oCo && (!oSl || O.Collar.SinceMs >= O.Sleeve.SinceMs);
                if (o.Break && GripDepth(collarNewer ? O.Collar : O.Sleeve, nowMs) > GripBreakable
                    && OpponentAI.ThinkDelay(since, salt + 52, 0, 100) < 20 + (int)(60f * skill))
                { o.MoveX = -ux; o.MoveZ = -uz; }
            }

            // A low head and a hand on its collar: snap it down.
            if (I.Collar.State == StandGripState.Held && O.Low && nowMs >= I.NoShotUntilMs && plan != PlanPull
                && nowMs - I.Collar.SinceMs >= Td(I.Collar.SinceMs, salt + 46, 300, 900, f)) { o.Snap = true; return o; }

            if (plan == PlanShoot)
            {
                // Level change from range once the distance is right.
                if (committed && canShoot && d <= 1.35f && waited >= feel + Td(s.PhaseEnteredMs, salt + 44, 100, 900, f)) o.Shoot = true;
            }
            else if (I.Sleeve.State == StandGripState.Held)
            {
                long t0 = I.Sleeve.SinceMs;
                bool both = I.Collar.State == StandGripState.Held;
                bool free = nowMs >= I.NoShotUntilMs;
                if (plan == PlanPull) { if (nowMs - t0 >= Td(t0, salt + 45, 200, 600, f)) o.Pull = true; }
                else if (nowMs - t0 >= Td(t0, salt + 6, 900, 2600, f))
                {
                    long pick = OpponentAI.ThinkDelay(t0, salt + 30, 0, 3);
                    if (pick == 0) o.Pull = true;
                    else if (pick == 1 && both && !O.Low && free) o.Sweep = true;
                    else o.Shoot = canShoot;
                }
            }
            else if (waited > feel + 6000 && canShoot) o.Shoot = true;
            return o;
        }
    }
}
