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
    public enum StandEventKind { ShotStarted, ShotStuffed, Takedown, GuardPulled, GripTaken, GripBroken, OutOfBounds }
    public enum StandGripKind { Sleeve, Collar }
    public enum StandGripState { None, Reaching, Held }

    public struct StandEvent
    {
        public StandEventKind Kind;
        public MatchSide      By;    // shooter / puller / gripper / breaker / who stepped out
        public StandGripKind  Grip;  // GripTaken, GripBroken
    }

    // One tick of intent. Move is in mat coordinates; the flags are triggers.
    public struct StandInput
    {
        public float MoveX, MoveZ;
        public bool Sleeve, Collar, Break, Shoot, Pull, Sprawl;
    }

    public struct StandGrip
    {
        public StandGripState State;
        public long SinceMs;         // when the reach started / the grip was made
        public long LockedUntilMs;   // after being broken
    }

    public struct StandFighter
    {
        public float X, Z;           // mat coordinates, metres, centre of the mat = origin
        public StandGrip Sleeve, Collar;
        public long BreakReadyMs, NoShotUntilMs, NoSprawlUntilMs;
        public float Advance;        // -1..1: how much the last step went toward the opponent
        public bool Reaching => Sleeve.State == StandGripState.Reaching || Collar.State == StandGripState.Reaching;
        public float Stride, Walk;   // gait phase (radians) and 0..1 walking amount, for the pose
        public bool Tied => Sleeve.State == StandGripState.Held || Collar.State == StandGripState.Held;
    }

    public struct StandState
    {
        public StandPhase Phase;
        public long       PhaseEnteredMs;
        public MatchSide  Actor;            // shooter (ShotIncoming) or whoever ended the phase (Resolving)
        public bool       ActorEndsOnTop;   // Resolving: takedown → true, guard pull → false
        public long       ShotWindowMs;     // this shot's stuff window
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

        // How long the defender has to sprawl on a shot started now.
        public static long ShotWindow(StandFighter shooter, StandFighter defender, float gap)
        {
            long w = ShotWindowBaseMs
                - (shooter.Sleeve.State == StandGripState.Held ? SleeveShotBonusMs : 0)
                + (defender.Collar.State == StandGripState.Held ? CollarDefenceMs : 0)
                + (long)(Math.Max(0f, gap - 1.0f) * LongShotMsPerMetre)
                - (defender.Reaching ? ReachingPenaltyMs : 0)          // hands out for a grip: shot goes under them
                - (defender.Advance > 0.5f ? SteppingInPenaltyMs : 0); // caught stepping in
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
                    Walk(ref s.White, s.Blue, white, tied, dtMs);
                    Walk(ref s.Blue, s.White, blue, tied, dtMs);
                    // A sprawl at nothing leaves the hips back for a moment.
                    if (white.Sprawl) s.White.NoSprawlUntilMs = nowMs + WhiffedSprawlLockMs;
                    if (blue.Sprawl)  s.Blue.NoSprawlUntilMs  = nowMs + WhiffedSprawlLockMs;
                    Constrain(ref s, tied);

                    if (Outside(s.White) || Outside(s.Blue))
                    {
                        events.Add(new StandEvent { Kind = StandEventKind.OutOfBounds, By = Outside(s.White) ? MatchSide.White : MatchSide.Blue });
                        return Initial(nowMs);
                    }

                    float gap = s.Gap;
                    Grips(ref s.White, white, MatchSide.White, gap, nowMs, events);
                    Grips(ref s.Blue, blue, MatchSide.Blue, gap, nowMs, events);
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
                        if (act.Shoot && gap <= ShotRange && nowMs >= me.NoShotUntilMs)
                        {
                            s.Phase = StandPhase.ShotIncoming; s.PhaseEnteredMs = nowMs; s.Actor = who;
                            s.ShotWindowMs = ShotWindow(me, opp, gap);
                            events.Add(new StandEvent { Kind = StandEventKind.ShotStarted, By = who });
                            return s;
                        }
                    }
                    return s;
                }

                case StandPhase.ShotIncoming:
                {
                    bool whiteShot = s.Actor == MatchSide.White;
                    bool sprawled = whiteShot ? blue.Sprawl && nowMs >= s.Blue.NoSprawlUntilMs
                                              : white.Sprawl && nowMs >= s.White.NoSprawlUntilMs;
                    if (sprawled)
                    {
                        events.Add(new StandEvent { Kind = StandEventKind.ShotStuffed, By = s.Actor });
                        if (whiteShot) Stuffed(ref s.White, s.Blue, nowMs); else Stuffed(ref s.Blue, s.White, nowMs);
                        s.Phase = StandPhase.Neutral; s.PhaseEnteredMs = nowMs;
                        return s;
                    }
                    if (nowMs - s.PhaseEnteredMs >= s.ShotWindowMs)
                    {
                        events.Add(new StandEvent { Kind = StandEventKind.Takedown, By = s.Actor });
                        s.Phase = StandPhase.Resolving; s.PhaseEnteredMs = nowMs; s.ActorEndsOnTop = true;
                    }
                    return s;
                }

                default:
                    return s;   // Resolving: the platform plays the transition, then starts the ground exchange
            }
        }

        static bool Outside(StandFighter f) => Math.Abs(f.X) > MatHalf || Math.Abs(f.Z) > MatHalf;

        static void Walk(ref StandFighter f, StandFighter opp, StandInput i, bool tied, float dtMs)
        {
            float mx = i.MoveX, mz = i.MoveZ;
            float len = (float)Math.Sqrt(mx * mx + mz * mz);
            if (len > 1f) { mx /= len; mz /= len; len = 1f; }
            float ox = opp.X - f.X, oz = opp.Z - f.Z;
            float od = (float)Math.Sqrt(ox * ox + oz * oz);
            f.Advance = len > 0.1f && od > 1e-4f ? (mx * ox + mz * oz) / (od * len) : 0f;
            float step = (tied ? TiedSpeed : FreeSpeed) * dtMs / 1000f;
            if (f.Advance < -0.5f) step *= BackwardFactor;     // backing up is slower than walking in
            f.X += mx * step; f.Z += mz * step;
            f.Stride += len * step * 9f;                       // one step ≈ 0.35 m
            if (f.Stride > 6.2831853f) f.Stride -= 6.2831853f;
            float want = len > 0.1f ? 1f : 0f;
            f.Walk += (want - f.Walk) * Math.Min(1f, dtMs / 120f);
        }

        // Keep the two apart, and together while either holds a grip.
        static void Constrain(ref StandState s, bool tied)
        {
            float dx = s.White.X - s.Blue.X, dz = s.White.Z - s.Blue.Z;
            float d = (float)Math.Sqrt(dx * dx + dz * dz);
            if (d < 1e-4f) { dx = 0f; dz = 1f; d = 1f; s.White.Z += MinGap * 0.5f; s.Blue.Z -= MinGap * 0.5f; return; }
            float want = d < MinGap ? MinGap : (tied && d > TetherGap ? TetherGap : d);
            if (want == d) return;
            float k = (want - d) * 0.5f / d;
            s.White.X += dx * k; s.White.Z += dz * k;
            s.Blue.X  -= dx * k; s.Blue.Z  -= dz * k;
        }

        static void Grips(ref StandFighter f, StandInput i, MatchSide who, float gap, long nowMs, List<StandEvent> events)
        {
            Grip(ref f.Sleeve, i.Sleeve, who, StandGripKind.Sleeve, gap, nowMs, events);
            Grip(ref f.Collar, i.Collar, who, StandGripKind.Collar, gap, nowMs, events);
        }

        static void Grip(ref StandGrip g, bool toggle, MatchSide who, StandGripKind kind, float gap, long nowMs, List<StandEvent> events)
        {
            if (toggle)
            {
                if (g.State != StandGripState.None) g.State = StandGripState.None;
                else if (gap <= GripRange && nowMs >= g.LockedUntilMs) { g.State = StandGripState.Reaching; g.SinceMs = nowMs; }
            }
            if (g.State == StandGripState.Reaching)
            {
                if (gap > GripLoseRange) g.State = StandGripState.None;
                else if (nowMs - g.SinceMs >= ReachMs)
                {
                    g.State = StandGripState.Held; g.SinceMs = nowMs;
                    events.Add(new StandEvent { Kind = StandEventKind.GripTaken, By = who, Grip = kind });
                }
            }
        }

        // Strips the opponent's newer grip.
        static void Break(ref StandFighter me, ref StandFighter opp, MatchSide who, long nowMs, List<StandEvent> events)
        {
            if (nowMs < me.BreakReadyMs) return;
            bool sl = opp.Sleeve.State == StandGripState.Held, co = opp.Collar.State == StandGripState.Held;
            if (!sl && !co) return;
            bool takeCollar = co && (!sl || opp.Collar.SinceMs >= opp.Sleeve.SinceMs);
            if (takeCollar) { opp.Collar.State = StandGripState.None; opp.Collar.LockedUntilMs = nowMs + BrokenLockMs; }
            else            { opp.Sleeve.State = StandGripState.None; opp.Sleeve.LockedUntilMs = nowMs + BrokenLockMs; }
            me.BreakReadyMs = nowMs + BreakCooldownMs;
            events.Add(new StandEvent { Kind = StandEventKind.GripBroken, By = who, Grip = takeCollar ? StandGripKind.Collar : StandGripKind.Sleeve });
        }

        static void Stuffed(ref StandFighter shooter, StandFighter defender, long nowMs)
        {
            shooter.NoShotUntilMs = nowMs + StuffedLockMs;
            shooter.Sleeve.State = StandGripState.None; shooter.Collar.State = StandGripState.None;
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
                int chance = 30 + (int)(35f * skill) + (int)((s.ShotWindowMs - ShotWindowBaseMs) / 8);
                bool reads = OpponentAI.ThinkDelay(s.PhaseEnteredMs, salt + 60, 0, 100) < chance;
                o.Sprawl = reads && waited >= (long)(350 * f) && waited < s.ShotWindowMs;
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
            long feel = Td(s.PhaseEnteredMs, salt + 41, 2000, 4500, f);     // measuring the distance first
            if (plan == PlanWait && (waited > feel + 3000 || I.Tied || O.Tied)) plan = PlanTieUp;
            if (plan == PlanShoot && (I.Tied || O.Tied)) plan = PlanTieUp;  // caught in the tie-up: fight from there
            bool committed = waited >= feel || I.Tied || O.Tied;

            float want = !committed || plan == PlanWait ? 1.5f : plan == PlanShoot ? 1.25f : 0.8f;
            float slack = want > 1f ? 0.12f : 0.08f;
            if (d > want + slack)      { o.MoveX = ux - uz * 0.35f * circle; o.MoveZ = uz + ux * 0.35f * circle; }
            else if (d < want - slack) { o.MoveX = -ux; o.MoveZ = -uz; }
            else if (want > 1f)        { o.MoveX = -uz * 0.6f * circle; o.MoveZ = ux * 0.6f * circle; }   // circle at range
            float edge = Math.Max(Math.Abs(I.X), Math.Abs(I.Z));
            if (edge > 3.0f) { o.MoveX -= I.X / edge * 1.2f; o.MoveZ -= I.Z / edge * 1.2f; }

            bool canShoot = d <= ShotRange && nowMs >= I.NoShotUntilMs;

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
            if (d <= GripRange && plan != PlanShoot)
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

            // Strip the opponent's newer grip, some of the time.
            bool oSl = O.Sleeve.State == StandGripState.Held, oCo = O.Collar.State == StandGripState.Held;
            if ((oSl || oCo) && nowMs >= I.BreakReadyMs)
            {
                long since = Math.Max(oSl ? O.Sleeve.SinceMs : 0, oCo ? O.Collar.SinceMs : 0);
                bool will = OpponentAI.ThinkDelay(since, salt + 5, 0, 10) < 3 + (int)(4f * skill + 0.5f);
                o.Break = will && nowMs - since >= Td(since, salt + 4, 500, 1400, f);
            }

            if (plan == PlanShoot)
            {
                // Level change from range once the distance is right.
                if (committed && canShoot && d <= 1.35f && waited >= feel + Td(s.PhaseEnteredMs, salt + 44, 100, 900, f)) o.Shoot = true;
            }
            else if (I.Sleeve.State == StandGripState.Held)
            {
                long t0 = I.Sleeve.SinceMs;
                if (plan == PlanPull) { if (nowMs - t0 >= Td(t0, salt + 45, 200, 600, f)) o.Pull = true; }
                else if (nowMs - t0 >= Td(t0, salt + 6, 900, 2600, f))
                {
                    if (OpponentAI.ThinkDelay(t0, salt + 30, 0, 3) == 0) o.Pull = true; else o.Shoot = canShoot;
                }
            }
            else if (waited > feel + 6000 && canShoot) o.Shoot = true;
            return o;
        }
    }
}
