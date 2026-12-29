// Ported 1:1 from src/prototype/web/src/ai/opponent_ai.ts.
// PURE — opponent AI intent generator.
// Reference: docs/design/opponent_ai_v1.md.
//
// Rule-based priority table: no DOM / no rAF.
// Given GameState + role, always produces the same output (deterministic).
//
// Returns AIOutput (tagged union via Kind enum).

namespace BJJSimulator
{
    // -------------------------------------------------------------------------
    // Tagged union: Bottom or Top output
    // -------------------------------------------------------------------------

    public enum AIOutputRole { Bottom, Top }

    public struct AIOutput
    {
        public AIOutputRole Role;

        // Bottom role
        public Intent      Intent;
        public Technique?  ConfirmedTechnique;

        // Top role
        public DefenseIntent     Defense;
        public CounterTechnique? ConfirmedCounter;
    }

    // -------------------------------------------------------------------------
    // Pure AI logic
    // -------------------------------------------------------------------------

    public static class OpponentAI
    {
        private static readonly Intent NeutralIntent = new Intent
        {
            Hip      = HipIntent.Zero,
            Grip     = GripIntent.Zero,
            Discrete = System.Array.Empty<DiscreteIntent>(),
        };

        // -----------------------------------------------------------------------
        // Main entry
        // -----------------------------------------------------------------------

        // -- Reaction delay (opponent_ai_v1 §4b) ------------------------------
        // Pure: derived from the time the relevant state was entered.
        public static long ThinkDelay(long seedMs, int salt, int minMs, int maxMs)
        {
            long s = ((System.Math.Abs(seedMs) % 100000L) * 7919L + salt * 104729L) % (maxMs - minMs);
            return minMs + s;
        }

        private static bool Waited(GameState g, long seedMs, int salt, int minMs, int maxMs)
            => seedMs == BJJConst.SentinelTimeMs // entry time unknown → no pause
               || g.NowMs - seedMs >= Scaled(ThinkDelay(seedMs, salt, minMs, maxMs));

        // §4.12: how good this AI is (0 = white belt … 1 = black belt; 0.5 = the
        // tuned default). Set at the top of OpponentIntentFor for the call in progress.
        private static float _skill = 0.5f;
        private static float DelayFactor => _skill <= 0.5f ? 1.6f - 1.2f * _skill : 1.0f - 0.6f * (_skill - 0.5f);
        private static long Scaled(long ms) => (long)(ms * (double)DelayFactor);
        // Noticing a cut scales by a quarter of that: at the full factor a white belt
        // would lose every grip (the cut resolves at 1500 ms) and never attack at all.
        private static long ScaledMild(long ms) => (long)(ms * (1.0 + ((double)DelayFactor - 1.0) * 0.25));
        private static int ReadChance    => 2 + (int)System.Math.Floor(6f * _skill + 0.5f);   // counter reads, out of 10
        private static int MisreadChance => 5 - (int)System.Math.Floor(4f * _skill + 0.5f);   // push misreads, out of 10
        private static int SquareChance  => 3 + (int)System.Math.Floor(6f * _skill + 0.5f);   // hip turns answered, out of 10

        private const long RecoveryCycleMs = 3000, RecoveryOnMs = 1800;

        // protocol_layer_v1 §3: with a grip on it, the top bases out (weight forward,
        // no posturing up) under whatever else it is doing, so a break has to be
        // worked for and each step leaves time for an answer.
        public const float GuardedBaseWeight = 0.5f;
        // §4.11c v1.3: with a foot off and a sleeve held, the top squares up against the
        // hip turn (the omoplata needs the lateral break on the sleeve side) — but
        // misses it in 4 of every 10 three-second slots.
        private static bool IsSleeveGrip(HandFSM h)
            => h.State == HandState.Gripped && (h.Target == GripZone.SleeveL || h.Target == GripZone.SleeveR);
        private static DefenseIntent SquaredUp(GameState g, DefenseIntent d)
        {
            bool footOff = g.Bottom.LeftFoot.State == FootState.Unlocked || g.Bottom.RightFoot.State == FootState.Unlocked;
            float side = IsSleeveGrip(g.Bottom.LeftHand) ? -1f : IsSleeveGrip(g.Bottom.RightHand) ? 1f : 0f;
            if (!footOff || side == 0f || g.Guard != GuardState.Closed || d.Hip.WeightLateral != 0f) return d;
            if (g.Top.PostureBreak.X * side < -0.1f) return d;        // already on the far side
            if (ThinkDelay(g.NowMs / RecoveryCycleMs, 18, 0, 10) >= SquareChance) return d;
            d.Hip = new TopHipIntent { WeightForward = d.Hip.WeightForward, WeightLateral = side };
            return d;
        }

        private static DefenseIntent Guarded(GameState g, DefenseIntent d)
        {
            d = SquaredUp(g, d);
            bool gripped = g.Bottom.LeftHand.State == HandState.Gripped || g.Bottom.RightHand.State == HandState.Gripped;
            if (gripped && g.Guard == GuardState.Closed && d.Hip.WeightForward == 0f && g.Top.Stamina >= 0.2f)
                d.Hip = new TopHipIntent { WeightForward = GuardedBaseWeight, WeightLateral = d.Hip.WeightLateral };
            return d;
        }

        // §4.3: the defender goes for each grip once, a moment after it lands. A cut
        // that fails is not repeated on the same grip (no cut spam).
        private static bool CutChance(GameState g, long enteredMs)
        {
            if (enteredMs == BJJConst.SentinelTimeMs) return true; // entry time unknown
            long since = g.NowMs - enteredMs;
            long d = Scaled(ThinkDelay(enteredMs, 9, 400, 1100));
            // A second go once the first cut has run its 1.5 s.
            return (since >= d && since < d + 250) || (since >= d + 1700 && since < d + 1950);
        }

        // How hard the AI attacker squeezes: strong when fresh, weaker as stamina
        // drains, so a tired grip (< 0.5) can be cut (state_machines §4.2).
        public static float AiGripStrength(float stamina)
            => 0.35f + 0.5f * System.Math.Max(0f, System.Math.Min(1f, stamina));

        private static float AiGrip(GameState g) => AiGripStrength(g.Bottom.Stamina);

        // §4.11d: a hand the defender is cutting stays loose until the AI notices and
        // re-squeezes. Noticing later than the cut's 1500 ms resolve loses the grip.
        private const float CutLooseGrip = 0.45f;
        private static bool CutUnnoticed(GameState g, CutAttemptSlot slot, HandSide side)
            => slot.Kind == CutSlotKind.InProgress && slot.TargetAttackerSide == side &&
               g.NowMs - slot.StartedMs < ScaledMild(ThinkDelay(slot.StartedMs, 8, 900, 1750));
        private static float AiGripHand(GameState g, HandSide side)
        {
            float b = AiGrip(g);
            return CutUnnoticed(g, g.CutAttempts.Left, side) || CutUnnoticed(g, g.CutAttempts.Right, side)
                ? System.Math.Min(b, CutLooseGrip) : b;
        }

        // §4.11c: what the bottom AI is building towards, read off its grips.
        private static Technique BottomPlan(GameState g)
        {
            GripZone l = g.Bottom.LeftHand.Target;
            if (l == GripZone.Belt) return Technique.HipBump;
            if (l == GripZone.CollarL || l == GripZone.CollarR) return Technique.CrossCollar;
            // §4.11c v1.3: off the sleeve there are three attacks; the pick holds as long as the grip does.
            long since = g.Bottom.LeftHand.StateEnteredMs;
            if ((l == GripZone.SleeveL || l == GripZone.SleeveR) && g.Bottom.LeftHand.State == HandState.Gripped &&
                since != BJJConst.SentinelTimeMs)
            {
                // (÷ 7: the grip time trails the reach time that picked the zone, so the raw digits repeat.)
                long pick = ThinkDelay(since / 7, 17, 0, 10);
                return pick < 5 ? Technique.ScissorSweep : pick < 8 ? Technique.Triangle : Technique.Omoplata;
            }
            return Technique.ScissorSweep;
        }
        private static GripZone FirstGripZone(GameState g)
        {
            long pick = ThinkDelay(g.NowMs, 7, 0, 10);
            return pick < 4 ? GripZone.SleeveR : pick < 7 ? GripZone.CollarL : GripZone.Belt;
        }
        private static Technique PickTechnique(GameState g)
        {
            Technique plan = BottomPlan(g);
            var c = g.JudgmentWindow.Candidates;
            for (int i = 0; i < c.Length; i++) if (c[i] == plan) return plan;
            return c[0];
        }

        private static bool TechniqueCommitReady(GameState g)
        {
            if (g.JudgmentWindow.State != JudgmentWindowState.Open || g.JudgmentWindow.Candidates.Length == 0) return false;
            // The triangle is opened by the attacker's own move (the foot), so it is ready for it.
            if (BottomPlan(g) == Technique.Triangle && System.Array.IndexOf(g.JudgmentWindow.Candidates, Technique.Triangle) >= 0)
                return Waited(g, g.JudgmentWindow.StateEnteredMs, 4, 150, 450);
            // The scissor sweep is the plan it set up for: it goes a little sooner.
            if (BottomPlan(g) == Technique.ScissorSweep && System.Array.IndexOf(g.JudgmentWindow.Candidates, Technique.ScissorSweep) >= 0)
                return Waited(g, g.JudgmentWindow.StateEnteredMs, 4, 250, 700);
            return Waited(g, g.JudgmentWindow.StateEnteredMs, 4, 350, 900);
        }

        private static bool CounterCommitReady(GameState g)
            => g.CounterWindow.State == CounterWindowState.Open &&
               g.CounterWindow.Candidates.Length > 0 &&
               (ReadTheAttack(g)
                   ? Waited(g, g.CounterWindow.StateEnteredMs, 5, 80, 350)
                   : Waited(g, g.CounterWindow.StateEnteredMs, 5, 150, 700));

        // opponent_ai §4.1b: a grip that sat there for 0.8 s before the window opened
        // told the top what was coming — it is ready, and counters sooner.
        private static bool Seen(GameState g, HandFSM h)
            => h.State == HandState.Gripped && g.CounterWindow.StateEnteredMs - h.StateEnteredMs >= 800;
        private static bool ReadTheAttack(GameState g)
            // Even a telegraphed attack is read only half the time.
            => ThinkDelay(g.CounterWindow.StateEnteredMs, 14, 0, 10) < ReadChance &&
               (Seen(g, g.Bottom.LeftHand) || Seen(g, g.Bottom.RightHand));

        public static AIOutput OpponentIntentFor(GameState game, AIOutputRole role, float skill = 0.5f)
        {
            _skill = skill < 0f ? 0f : skill > 1f ? 1f : skill;
            if (role == AIOutputRole.Top)
            {
                CounterTechnique? counterCommit = null;
                if (CounterCommitReady(game))
                    counterCommit = game.CounterWindow.Candidates[0];

                return new AIOutput
                {
                    Role             = AIOutputRole.Top,
                    Defense          = Guarded(game, TopDecide(game)),
                    ConfirmedCounter = counterCommit,
                };
            }
            else
            {
                Technique? techniqueCommit = null;
                if (TechniqueCommitReady(game))
                    techniqueCommit = PickTechnique(game);

                return new AIOutput
                {
                    Role               = AIOutputRole.Bottom,
                    Intent             = BottomDecide(game),
                    ConfirmedTechnique = techniqueCommit,
                };
            }
        }

        // -----------------------------------------------------------------------
        // Top (defender) decision
        // -----------------------------------------------------------------------

        private static DefenseIntent TopDecide(GameState g)
        {
            // Priority 1: counter window OPEN → commit first candidate
            if (CounterCommitReady(g))
                return CounterCommitIntent(g.CounterWindow.Candidates[0], g.AttackerSweepLateralSign);

            // Priority 2: attacker TRIANGLE lit → feed stack to accumulate
            if (g.JudgmentWindow.State == JudgmentWindowState.Open &&
                System.Array.IndexOf(g.JudgmentWindow.Candidates, Technique.Triangle) >= 0 &&
                Waited(g, g.JudgmentWindow.StateEnteredMs, 5, 150, 700))
                return CounterCommitIntent(CounterTechnique.TriangleEarlyStack, 0);

            // Priority 3: recover from sagittal posture break
            // The top cannot fight for posture without a break: it works in bursts
            // (1.8 s on, 1.2 s off), which is when a deeper break can be built.
            if (g.Top.PostureBreak.Y >= 0.5f && g.NowMs % RecoveryCycleMs < RecoveryOnMs)
            {
                // protocol_layer_v1 §3: posturing up into a push hands over the hip bump.
                // Read the push and base out instead — but misread it 3 bursts in 10.
                bool misread = ThinkDelay(g.NowMs / RecoveryCycleMs, 13, 0, 10) < MisreadChance;
                if (g.Sustained.HipPushMs >= 200f && !misread)
                    return new DefenseIntent
                    {
                        Hip      = new TopHipIntent { WeightForward = 0.6f, WeightLateral = 0f },
                        Base     = TopBaseIntent.Zero,
                        Discrete = System.Array.Empty<DefenseDiscreteIntent>(),
                    };
                return new DefenseIntent
                {
                    Hip      = new TopHipIntent { WeightForward = 1f, WeightLateral = 0f },
                    Base     = TopBaseIntent.Zero,
                    Discrete = new[] { new DefenseDiscreteIntent { Kind = DefenseDiscreteIntentKind.RecoveryHold } },
                };
            }

            // Priority 4: attacker has a GRIPPED hand and cut slot is free
            // Priority 3b (§4.5b): a foot has come unhooked → pin a bicep and a knee
            // and commit to the pass. The base is held for the whole 5 s window.
            bool footUnlocked = g.Bottom.LeftFoot.State  == FootState.Unlocked ||
                                g.Bottom.RightFoot.State == FootState.Unlocked;
            // It takes a moment to see the foot come off (§4.11c v1.3).
            long offFootMs = g.Bottom.LeftFoot.State == FootState.Unlocked
                ? g.Bottom.LeftFoot.StateEnteredMs : g.Bottom.RightFoot.StateEnteredMs;
            if (g.Guard == GuardState.Closed && g.Top.Stamina >= 0.2f &&
                (g.PassAttempt.Kind == PassAttemptKind.InProgress || (footUnlocked && Waited(g, offFootMs, 16, 400, 1000))))
                return new DefenseIntent
                {
                    Hip  = TopHipIntent.Zero,
                    Base = new TopBaseIntent
                    {
                        LHandTarget   = BaseZone.BicepL,
                        LBasePressure = 0.7f,
                        RHandTarget   = BaseZone.KneeR,
                        RBasePressure = 0.7f,
                    },
                    Discrete = g.PassAttempt.Kind == PassAttemptKind.Idle
                        ? new[] { new DefenseDiscreteIntent { Kind = DefenseDiscreteIntentKind.PassCommit, Rs = new Vec2(0f, -1f) } }
                        : System.Array.Empty<DefenseDiscreteIntent>(),
                };

            bool cutIdleL  = g.CutAttempts.Left.Kind  == CutSlotKind.Idle;
            bool cutIdleR  = g.CutAttempts.Right.Kind == CutSlotKind.Idle;
            var  targetRs  = PickAttackerGripped(g);
            if (targetRs.HasValue && cutIdleL && cutIdleR)
            {
                HandSide defSide = cutIdleL ? HandSide.L : HandSide.R;
                return new DefenseIntent
                {
                    Hip      = TopHipIntent.Zero,
                    Base     = TopBaseIntent.Zero,
                    Discrete = new[]
                    {
                        new DefenseDiscreteIntent
                        {
                            Kind    = DefenseDiscreteIntentKind.CutAttempt,
                            CutSide = defSide,
                            Rs      = targetRs.Value,
                        }
                    },
                };
            }

            // Priority 5: arm extracted → apply bicep base on that side
            if ((g.Top.ArmExtractedLeft || g.Top.ArmExtractedRight) &&
                Waited(g, g.Top.ArmExtractedLeft ? g.TopArmExtracted.LeftSetAtMs : g.TopArmExtracted.RightSetAtMs, 15, 600, 1400))
            {
                BaseZone side = g.Top.ArmExtractedLeft ? BaseZone.BicepL : BaseZone.BicepR;
                return new DefenseIntent
                {
                    Hip  = TopHipIntent.Zero,
                    Base = new TopBaseIntent
                    {
                        LHandTarget   = side,
                        LBasePressure = 0.8f,
                        RHandTarget   = BaseZone.None,
                        RBasePressure = 0f,
                    },
                    Discrete = System.Array.Empty<DefenseDiscreteIntent>(),
                };
            }

            // Priority 6: pass-preparation base setup
            int  bottomGrips   = (g.Bottom.LeftHand.State  == HandState.Gripped ? 1 : 0) +
                                 (g.Bottom.RightHand.State == HandState.Gripped ? 1 : 0);
            bool bothFeetLocked = g.Bottom.LeftFoot.State  == FootState.Locked &&
                                  g.Bottom.RightFoot.State == FootState.Locked;
            if (bothFeetLocked && bottomGrips < 2 && g.Top.Stamina >= 0.5f)
                return new DefenseIntent
                {
                    Hip  = TopHipIntent.Zero,
                    Base = new TopBaseIntent
                    {
                        LHandTarget   = BaseZone.BicepL,
                        LBasePressure = 0.7f,
                        RHandTarget   = BaseZone.KneeR,
                        RBasePressure = 0.7f,
                    },
                    Discrete = System.Array.Empty<DefenseDiscreteIntent>(),
                };

            // Priority 7: breathe below threshold
            if (g.Top.Stamina < 0.3f)
                return new DefenseIntent
                {
                    Hip      = TopHipIntent.Zero,
                    Base     = TopBaseIntent.Zero,
                    Discrete = new[] { new DefenseDiscreteIntent { Kind = DefenseDiscreteIntentKind.BreathStart } },
                };

            // Priority 8: idle
            return DefenseIntent.Zero;
        }

        private static DefenseIntent CounterCommitIntent(CounterTechnique counter, int sweepSign)
        {
            if (counter == CounterTechnique.ScissorCounter)
            {
                int sign = sweepSign >= 0 ? -1 : 1;
                return new DefenseIntent
                {
                    Hip      = new TopHipIntent { WeightForward = 0f, WeightLateral = sign },
                    Base     = TopBaseIntent.Zero,
                    Discrete = System.Array.Empty<DefenseDiscreteIntent>(),
                };
            }
            // TRIANGLE_EARLY_STACK
            return new DefenseIntent
            {
                Hip      = new TopHipIntent { WeightForward = 1f, WeightLateral = 0f },
                Base     = TopBaseIntent.Zero,
                Discrete = new[] { new DefenseDiscreteIntent { Kind = DefenseDiscreteIntentKind.RecoveryHold } },
            };
        }

        private static Vec2? PickAttackerGripped(GameState g)
        {
            var l = g.Bottom.LeftHand;
            if (l.State == HandState.Gripped && l.Target != GripZone.None && CutChance(g, l.StateEnteredMs))
                return ZoneDirection(l.Target);
            var r = g.Bottom.RightHand;
            if (r.State == HandState.Gripped && r.Target != GripZone.None && CutChance(g, r.StateEnteredMs))
                return ZoneDirection(r.Target);
            return null;
        }

        private static Vec2 ZoneDirection(GripZone zone)
        {
            switch (zone)
            {
                case GripZone.SleeveL:      return new Vec2(-0.7f, -0.7f);
                case GripZone.SleeveR:      return new Vec2( 0.7f, -0.7f);
                case GripZone.CollarL:      return new Vec2(-0.7f,  0.7f);
                case GripZone.CollarR:      return new Vec2( 0.7f,  0.7f);
                case GripZone.WristL:       return new Vec2(-1f,    0f);
                case GripZone.WristR:       return new Vec2( 1f,    0f);
                case GripZone.Belt:         return new Vec2( 0f,   -1f);
                case GripZone.PostureBreak: return new Vec2( 0f,    1f);
                default:                    return Vec2.Zero;
            }
        }

        // -----------------------------------------------------------------------
        // Bottom (attacker) decision
        // -----------------------------------------------------------------------

        private static Intent BottomDecide(GameState g)
        {
            // Priority 1: judgment window OPEN → commit first candidate
            if (TechniqueCommitReady(g))
                return TechniqueCommitIntent(PickTechnique(g));

            HandState lState = g.Bottom.LeftHand.State;
            HandState rState = g.Bottom.RightHand.State;
            int grips = (lState == HandState.Gripped ? 1 : 0) + (rState == HandState.Gripped ? 1 : 0);

            // Priority 2: no grips, stamina OK → reach SLEEVE_R with L
            if (grips == 0 && g.Bottom.Stamina >= 0.5f && lState == HandState.Idle &&
                Waited(g, g.Bottom.LeftHand.StateEnteredMs, 1, 700, 1300))
                return new Intent
                {
                    Hip  = HipIntent.Zero,
                    Grip = new GripIntent
                    {
                        LHandTarget   = FirstGripZone(g),
                        LGripStrength = AiGripHand(g, HandSide.L),
                        RHandTarget   = GripZone.None,
                        RGripStrength = 0f,
                    },
                    Discrete = System.Array.Empty<DiscreteIntent>(),
                };

            // Priority 3: one GRIPPED → reach the mirrored collar with the free hand
            // Counted from whichever is later: the first grip landing, or the free hand
            // coming back (after a cut / counter stripped it) — no instant re-grip.
            long firstGripMs = System.Math.Max(g.Bottom.LeftHand.StateEnteredMs, g.Bottom.RightHand.StateEnteredMs);
            if (grips == 1 && Waited(g, firstGripMs, 2, 600, 1200))
            {
                bool useLeft   = lState != HandState.Gripped;
                GripZone collar = useLeft ? GripZone.CollarL : GripZone.CollarR;
                return new Intent
                {
                    Hip  = HipIntent.Zero,
                    Grip = useLeft
                        ? new GripIntent
                          {
                              LHandTarget   = collar,
                              LGripStrength = AiGripHand(g, HandSide.L),
                              RHandTarget   = g.Bottom.RightHand.Target,
                              RGripStrength = g.Bottom.RightHand.State == HandState.Gripped ? AiGripHand(g, HandSide.R) : 0f,
                          }
                        : new GripIntent
                          {
                              LHandTarget   = g.Bottom.LeftHand.Target,
                              LGripStrength = g.Bottom.LeftHand.State == HandState.Gripped ? AiGripHand(g, HandSide.L) : 0f,
                              RHandTarget   = collar,
                              RGripStrength = AiGripHand(g, HandSide.R),
                          },
                    Discrete = System.Array.Empty<DiscreteIntent>(),
                };
            }

            // Priority 4: both GRIPPED, break < 0.4 → push hip forward
            float breakMag = g.Top.PostureBreak.Magnitude;
            long lastGripMs = System.Math.Max(g.Bottom.LeftHand.StateEnteredMs, g.Bottom.RightHand.StateEnteredMs);
            Technique plan = BottomPlan(g);
            bool needsBreak =
                plan == Technique.HipBump ? true                 // keeps pushing: the bump needs a sustained push
                // Past the technique's own threshold, or the window flickers shut on
                // the edge before the commit lands.
                : plan == Technique.CrossCollar ? breakMag < 0.65f
                : breakMag < 0.5f;
            // §4.11c v1.3: the two open-guard attacks off the sleeve.
            bool feetLocked = g.Bottom.LeftFoot.State == FootState.Locked && g.Bottom.RightFoot.State == FootState.Locked;
            bool armOut = g.Top.ArmExtractedLeft || g.Top.ArmExtractedRight;
            if (grips == 2 && Waited(g, lastGripMs, 3, 500, 1000) &&
                ((plan == Technique.Triangle && (feetLocked || armOut)) || plan == Technique.Omoplata))
            {
                bool openGuard = feetLocked && (plan == Technique.Omoplata || armOut);
                return new Intent
                {
                    Hip = plan == Technique.Triangle
                        ? new HipIntent { HipAngleTarget = 0f, HipPush = -0.6f, HipLateral = 0f }       // pull the sleeve
                        : new HipIntent { HipAngleTarget = -1.2f, HipPush = 1f, HipLateral = -1f },     // turn the hips, drive forward
                    Grip = new GripIntent
                    {
                        LHandTarget   = g.Bottom.LeftHand.Target,
                        LGripStrength = AiGripHand(g, HandSide.L),
                        RHandTarget   = g.Bottom.RightHand.Target,
                        RGripStrength = AiGripHand(g, HandSide.R),
                    },
                    Discrete = openGuard
                        ? new[] { new DiscreteIntent { Kind = DiscreteIntentKind.FootHookToggle, FootSide = FootSide.L } }
                        : System.Array.Empty<DiscreteIntent>(),
                };
            }
            if (grips == 2 && needsBreak && plan != Technique.Triangle && Waited(g, lastGripMs, 3, 500, 1000))
                return new Intent
                {
                    Hip = new HipIntent { HipAngleTarget = 0f, HipPush = plan == Technique.HipBump ? 1f : 0.6f, HipLateral = 0f },
                    Grip = new GripIntent
                    {
                        LHandTarget   = g.Bottom.LeftHand.Target,
                        LGripStrength = AiGripHand(g, HandSide.L),
                        RHandTarget   = g.Bottom.RightHand.Target,
                        RGripStrength = AiGripHand(g, HandSide.R),
                    },
                    Discrete = System.Array.Empty<DiscreteIntent>(),
                };

            // Priority 5: low stamina → breathe
            // Priority 4b: a foot is off (the guard was opened for an attack that got
            // countered) → hook it back on after a moment, keeping the grips.
            var lf = g.Bottom.LeftFoot; var rf = g.Bottom.RightFoot;
            bool lOff = lf.State == FootState.Unlocked, rOff = rf.State == FootState.Unlocked;
            if ((lOff || rOff) && g.Guard == GuardState.Closed &&
                Waited(g, lOff ? lf.StateEnteredMs : rf.StateEnteredMs, 6, 800, 1600))
                return new Intent
                {
                    Hip = HipIntent.Zero,
                    Grip = new GripIntent
                    {
                        LHandTarget   = g.Bottom.LeftHand.Target,
                        LGripStrength = g.Bottom.LeftHand.Target  != GripZone.None ? AiGripHand(g, HandSide.L) : 0f,
                        RHandTarget   = g.Bottom.RightHand.Target,
                        RGripStrength = g.Bottom.RightHand.Target != GripZone.None ? AiGripHand(g, HandSide.R) : 0f,
                    },
                    Discrete = new[] { new DiscreteIntent { Kind = DiscreteIntentKind.FootHookToggle, FootSide = lOff ? FootSide.L : FootSide.R } },
                };

            if (g.Bottom.Stamina < 0.3f)
                return new Intent
                {
                    Hip      = HipIntent.Zero,
                    Grip     = GripIntent.Zero,
                    Discrete = new[] { new DiscreteIntent { Kind = DiscreteIntentKind.BreathStart } },
                };

            // Priority 6: idle — hold current grips
            return new Intent
            {
                Hip = HipIntent.Zero,
                Grip = new GripIntent
                {
                    LHandTarget   = g.Bottom.LeftHand.Target,
                    // A hand still on its way keeps squeezing: 0 mid-reach cancels the reach.
                    LGripStrength = g.Bottom.LeftHand.Target  != GripZone.None ? AiGripHand(g, HandSide.L) : 0f,
                    RHandTarget   = g.Bottom.RightHand.Target,
                    RGripStrength = g.Bottom.RightHand.Target != GripZone.None ? AiGripHand(g, HandSide.R) : 0f,
                },
                Discrete = System.Array.Empty<DiscreteIntent>(),
            };
        }

        private static Intent TechniqueCommitIntent(Technique t)
        {
            switch (t)
            {
                case Technique.ScissorSweep:
                    return new Intent
                    {
                        Hip      = new HipIntent { HipAngleTarget = 0f, HipPush = 0f, HipLateral = 1f },
                        Grip     = GripIntent.Zero,
                        Discrete = new[] { new DiscreteIntent { Kind = DiscreteIntentKind.FootHookToggle, FootSide = FootSide.L } },
                    };
                case Technique.FlowerSweep:
                    return new Intent
                    {
                        Hip      = new HipIntent { HipAngleTarget = 0f, HipPush = 1f, HipLateral = 0f },
                        Grip     = GripIntent.Zero,
                        Discrete = new[] { new DiscreteIntent { Kind = DiscreteIntentKind.FootHookToggle, FootSide = FootSide.R } },
                    };
                case Technique.Triangle:
                    return new Intent
                    {
                        Hip      = HipIntent.Zero,
                        Grip     = GripIntent.Zero,
                        Discrete = new[] { new DiscreteIntent { Kind = DiscreteIntentKind.BaseHold } },
                    };
                case Technique.Omoplata:
                    return new Intent
                    {
                        Hip      = HipIntent.Zero,
                        Grip     = GripIntent.Zero,
                        Discrete = new[] { new DiscreteIntent { Kind = DiscreteIntentKind.FootHookToggle, FootSide = FootSide.L } },
                    };
                default:
                    return NeutralIntent;
            }
        }
    }
}
