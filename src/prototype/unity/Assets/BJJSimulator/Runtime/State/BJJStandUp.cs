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
        public long BreakReadyMs, NoShotUntilMs;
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
        public const float MatHalf = 4f, StartGap = 1.8f, MinGap = 0.62f, TetherGap = 0.85f;
        public const float GripRange = 0.95f, GripLoseRange = 1.0f, ShotRange = 1.3f, StuffedGap = 1.0f;
        public const float FreeSpeed = 1.3f, TiedSpeed = 0.6f;
        public const long ReachMs = 350, BreakCooldownMs = 1500, BrokenLockMs = 900;
        public const long ShotWindowBaseMs = 900, SleeveShotBonusMs = 250, CollarDefenceMs = 300;
        public const long StuffedLockMs = 1500;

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
                    Walk(ref s.White, white, tied, dtMs);
                    Walk(ref s.Blue, blue, tied, dtMs);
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
                            s.ShotWindowMs = ShotWindowBaseMs
                                - (me.Sleeve.State == StandGripState.Held ? SleeveShotBonusMs : 0)
                                + (opp.Collar.State == StandGripState.Held ? CollarDefenceMs : 0);
                            events.Add(new StandEvent { Kind = StandEventKind.ShotStarted, By = who });
                            return s;
                        }
                    }
                    return s;
                }

                case StandPhase.ShotIncoming:
                {
                    bool whiteShot = s.Actor == MatchSide.White;
                    if (whiteShot ? blue.Sprawl : white.Sprawl)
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

        static void Walk(ref StandFighter f, StandInput i, bool tied, float dtMs)
        {
            float mx = i.MoveX, mz = i.MoveZ;
            float len = (float)Math.Sqrt(mx * mx + mz * mz);
            if (len > 1f) { mx /= len; mz /= len; len = 1f; }
            float step = (tied ? TiedSpeed : FreeSpeed) * dtMs / 1000f;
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
                bool reads = OpponentAI.ThinkDelay(s.PhaseEnteredMs, salt + 60, 0, 100) < 30 + (int)(35f * skill);
                o.Sprawl = reads && waited >= (long)(350 * f) && waited < s.ShotWindowMs;
                return o;
            }
            if (s.Phase != StandPhase.Neutral) return o;

            // Footwork: close the distance on a slight arc, stay off the edge.
            float dx = O.X - I.X, dz = O.Z - I.Z;
            float d = (float)Math.Sqrt(dx * dx + dz * dz);
            if (d > 1e-4f)
            {
                float ux = dx / d, uz = dz / d;
                float circle = OpponentAI.ThinkDelay(s.PhaseEnteredMs, salt + 1, 0, 2) == 0 ? 1f : -1f;
                if (d > 0.9f) { o.MoveX = ux + -uz * 0.35f * circle; o.MoveZ = uz + ux * 0.35f * circle; }
                else if (d < 0.68f) { o.MoveX = -ux; o.MoveZ = -uz; }
            }
            float edge = Math.Max(Math.Abs(I.X), Math.Abs(I.Z));
            if (edge > 3.0f) { o.MoveX -= I.X / edge * 1.2f; o.MoveZ -= I.Z / edge * 1.2f; }

            // Grips: sleeve first, then the collar.
            if (d <= GripRange)
            {
                if (I.Sleeve.State == StandGripState.None)
                {
                    long from = Math.Max(s.PhaseEnteredMs, I.Sleeve.LockedUntilMs);
                    o.Sleeve = nowMs - from >= Td(from, salt + 2, 200, 700, f);
                }
                else if (I.Sleeve.State == StandGripState.Held && I.Collar.State == StandGripState.None)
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

            // Attack off the sleeve grip; without one, shoot from range after a while.
            if (I.Sleeve.State == StandGripState.Held)
            {
                long t0 = I.Sleeve.SinceMs;
                if (nowMs - t0 >= Td(t0, salt + 6, 900, 2600, f))
                {
                    if (OpponentAI.ThinkDelay(t0, salt + 30, 0, 3) == 0) o.Pull = true; else o.Shoot = true;
                }
            }
            else if (waited > 6000 && d <= ShotRange) o.Shoot = true;
            return o;
        }
    }
}
