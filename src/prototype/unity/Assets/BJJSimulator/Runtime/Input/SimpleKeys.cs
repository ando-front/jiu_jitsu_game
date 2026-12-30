// PURE — keyboard "one move = one key" controls (protocol_layer_v1 §4).
//
// The classic keyboard mapping stands in for sticks and triggers, so a commit
// needs chords and re-presses. Here each key is one move of a procedure: grips
// latch on a press, and Space commits whatever the open window offers.

namespace BJJSimulator
{
    // Keys held this frame.
    public struct SimpleKeys
    {
        public bool Q, W, E, O, S, A, F, G, C, V, Space, Up, Down, Left, Right;

        public bool Any => Q || W || E || O || S || A || F || G || C || V || Space || Up || Down || Left || Right;
    }

    public struct SimpleKeysState
    {
        public SimpleKeys Prev;
        public GripZone   LTarget, RTarget;   // bottom: latched grips
        public bool       PassMode;           // top: committed to the pass
        public bool       SqueezeL, SqueezeR; // bottom: re-squeezed against the cut in progress
        public long       LastCutMs;          // top: when the last cut was started (0 = never)

        // One-shot moves raised by a key press, consumed by the next sim step.
        public bool     FootToggle, Breath, PassCommit;
        public int      CommitIndex;          // bottom technique candidate, -1 = none
        public long     CommitAtMs;           // when that candidate's key was pressed
        public bool     CounterCommit;        // top
        public HandSide CutTarget;            // top: attacker hand to cut
        public bool     Cut;

        public static readonly SimpleKeysState Initial = new SimpleKeysState { CommitIndex = -1 };
    }

    public static class SimpleKeysOps
    {
        // Same effort the AI puts in (opponent_ai §4.11): a key is one move, not a
        // stronger move, so each step takes long enough for the other side to answer.
        public const float PushStrength = 0.6f;
        public const float GripStrength = 0.85f;
        public const float HipTurn      = 1.2f;   // rad; the omoplata needs ≥ π/3

        static GripZone Toggle(GripZone current, GripZone pressed) => current == pressed ? GripZone.None : pressed;

        // Once per rendered frame: latch toggles and raise one-shots from key presses.
        public static SimpleKeysState Update(SimpleKeysState st, SimpleKeys k, GameState g, bool bottom)
        {
            SimpleKeys p = st.Prev;
            st.Prev = k;

            if (bottom)
            {
                if (k.Q && !p.Q) st.LTarget = Toggle(st.LTarget, GripZone.SleeveR);
                if (k.W && !p.W) st.LTarget = Toggle(st.LTarget, GripZone.CollarL);
                if (k.E && !p.E) st.LTarget = Toggle(st.LTarget, GripZone.Belt);
                if (k.O && !p.O) st.RTarget = Toggle(st.RTarget, GripZone.CollarR);
                // A grip that was stripped has to be taken again: no free re-grip.
                if (g.Bottom.LeftHand.State  == HandState.Retract) st.LTarget = GripZone.None;
                if (g.Bottom.RightHand.State == HandState.Retract) st.RTarget = GripZone.None;

                // A cut loosens the hand it goes for until the player re-squeezes (G).
                bool cutL = CutOn(g, HandSide.L), cutR = CutOn(g, HandSide.R);
                if (!cutL) st.SqueezeL = false;
                if (!cutR) st.SqueezeR = false;
                if (k.G && !p.G) { if (cutL) st.SqueezeL = true; if (cutR) st.SqueezeR = true; }

                if (k.F && !p.F) st.FootToggle = true;
                if (k.C && !p.C) { st.Breath = true; st.LTarget = GripZone.None; st.RTarget = GripZone.None; }
                if (k.Space && !p.Space) { st.CommitIndex = 0; st.CommitAtMs = g.NowMs; }
                if (k.V && !p.V) { st.CommitIndex = 1; st.CommitAtMs = g.NowMs; }
                // The press waits for the window: a moment after the key is let go, and for as long
                // as it stays down. Pressed a beat early, or while the window is still opening, it
                // fires the instant the window is open (once per press).
                bool commitHeld = st.CommitIndex == 0 ? k.Space : st.CommitIndex == 1 && k.V;
                if (st.CommitIndex >= 0 && !commitHeld && g.NowMs - st.CommitAtMs > CommitBufferMs) st.CommitIndex = -1;
            }
            else
            {
                // One cut at a time, and the hands need a moment to come back:
                // 1.5 s for the cut itself plus 1.5 s before the next one.
                bool cutReady = st.LastCutMs == 0 || g.NowMs - st.LastCutMs >= CutCooldownMs;
                if (cutReady && k.Q && !p.Q && g.Bottom.LeftHand.State  == HandState.Gripped) { st.Cut = true; st.CutTarget = HandSide.L; st.LastCutMs = g.NowMs; }
                if (cutReady && k.E && !p.E && g.Bottom.RightHand.State == HandState.Gripped) { st.Cut = true; st.CutTarget = HandSide.R; st.LastCutMs = g.NowMs; }
                if (k.C && !p.C) st.Breath = true;

                bool footOff = g.Bottom.LeftFoot.State == FootState.Unlocked || g.Bottom.RightFoot.State == FootState.Unlocked;
                bool passLive = g.PassAttempt.Kind == PassAttemptKind.InProgress;
                if (k.Space && !p.Space)
                {
                    if (g.CounterWindow.State == CounterWindowState.Open) st.CounterCommit = true;
                    else if (footOff) st.PassMode = true;
                }
                if (!footOff && !passLive) st.PassMode = false;
                st.PassCommit = st.PassMode && !passLive && footOff;
            }
            return st;
        }

        public static bool CutOn(GameState g, HandSide side) =>
            (g.CutAttempts.Left.Kind  == CutSlotKind.InProgress && g.CutAttempts.Left.TargetAttackerSide  == side) ||
            (g.CutAttempts.Right.Kind == CutSlotKind.InProgress && g.CutAttempts.Right.TargetAttackerSide == side);

        public const long  CutCooldownMs = 3000;
        public const long  CommitBufferMs = 350;   // game ms a released commit press stays live
        public const float LooseGrip = 0.45f;   // below the 0.5 a cut needs (state_machines §4.2)

        // After a sim step has read them.
        public static SimpleKeysState ConsumeOneShots(SimpleKeysState st)
        {
            // CommitIndex is not a one-shot: it waits for the window (Update lets it lapse).
            st.FootToggle = false; st.Breath = false; st.Cut = false;
            st.CounterCommit = false;
            return st;
        }

        public static Intent BottomIntent(SimpleKeysState st, GameState g)
        {
            SimpleKeys k = st.Prev;
            var discrete = new System.Collections.Generic.List<DiscreteIntent>(2);
            if (st.FootToggle)
            {
                // Whichever foot is off; with both on, the left one opens.
                bool rOff = g.Bottom.RightFoot.State == FootState.Unlocked && g.Bottom.LeftFoot.State != FootState.Unlocked;
                discrete.Add(new DiscreteIntent { Kind = DiscreteIntentKind.FootHookToggle, FootSide = rOff ? FootSide.R : FootSide.L });
            }
            if (st.Breath) discrete.Add(new DiscreteIntent { Kind = DiscreteIntentKind.BreathStart });

            return new Intent
            {
                Hip = new HipIntent
                {
                    // Cutting the hips sideways also turns them (the omoplata needs the turn).
                    HipAngleTarget = ((k.Right ? 1f : 0f) - (k.Left ? 1f : 0f)) * HipTurn,
                    // Up drives forward; Down pulls the sleeve in (arm extraction, state_machines §4.1).
                    HipPush        = k.Up ? PushStrength : k.Down ? -PushStrength : 0f,
                    HipLateral     = (k.Right ? 1f : 0f) - (k.Left ? 1f : 0f),
                },
                Grip = new GripIntent
                {
                    LHandTarget   = st.LTarget,
                    LGripStrength = st.LTarget == GripZone.None ? 0f
                                  : CutOn(g, HandSide.L) && !st.SqueezeL ? LooseGrip : GripStrength,
                    RHandTarget   = st.RTarget,
                    RGripStrength = st.RTarget == GripZone.None ? 0f
                                  : CutOn(g, HandSide.R) && !st.SqueezeR ? LooseGrip : GripStrength,
                },
                Discrete = discrete.ToArray(),
            };
        }

        public static Technique? BottomCommit(SimpleKeysState st, GameState g)
        {
            if (st.CommitIndex < 0 || g.JudgmentWindow.State != JudgmentWindowState.Open) return null;
            var c = g.JudgmentWindow.Candidates;
            if (c == null || c.Length == 0) return null;
            return c[st.CommitIndex < c.Length ? st.CommitIndex : 0];
        }

        public static DefenseIntent TopIntent(SimpleKeysState st, GameState g)
        {
            SimpleKeys k = st.Prev;
            var discrete = new System.Collections.Generic.List<DefenseDiscreteIntent>(3);
            if (st.Cut)
            {
                bool leftFree = g.CutAttempts.Left.Kind == CutSlotKind.Idle;
                discrete.Add(new DefenseDiscreteIntent
                {
                    Kind    = DefenseDiscreteIntentKind.CutAttempt,
                    CutSide = leftFree ? HandSide.L : HandSide.R,
                    // The cut picks the attacker's hand by the sign of rs.x (cut_attempt).
                    Rs      = new Vec2(st.CutTarget == HandSide.L ? -1f : 1f, 0f),
                });
            }
            if (k.S) discrete.Add(new DefenseDiscreteIntent { Kind = DefenseDiscreteIntentKind.RecoveryHold });
            if (st.Breath) discrete.Add(new DefenseDiscreteIntent { Kind = DefenseDiscreteIntentKind.BreathStart });
            if (st.PassCommit) discrete.Add(new DefenseDiscreteIntent { Kind = DefenseDiscreteIntentKind.PassCommit, Rs = new Vec2(0f, -1f) });

            return new DefenseIntent
            {
                // S = posture up (fast, but opens the hip bump); W = base out (slow, safe).
                // A = square up: weight against the hip turn, away from the sleeve-side break (omoplata).
                Hip = new TopHipIntent { WeightForward = k.S ? 1f : k.W ? 0.6f : 0f, WeightLateral = k.A ? SquareUpSide(g) : 0f },
                Base = st.PassMode
                    ? new TopBaseIntent { LHandTarget = BaseZone.BicepL, LBasePressure = 0.7f, RHandTarget = BaseZone.KneeR, RBasePressure = 0.7f }
                    : TopBaseIntent.Zero,
                Discrete = discrete.ToArray(),
            };
        }

        static bool IsSleeveGrip(HandFSM h) =>
            h.State == HandState.Gripped && (h.Target == GripZone.SleeveL || h.Target == GripZone.SleeveR);

        // Which way squaring up leans: against the side the omoplata needs the break on.
        public static float SquareUpSide(GameState g)
        {
            if (IsSleeveGrip(g.Bottom.LeftHand))  return -1f;
            if (IsSleeveGrip(g.Bottom.RightHand)) return  1f;
            float x = g.Top.PostureBreak.X;
            return x < 0f ? -1f : x > 0f ? 1f : 0f;
        }

        public static CounterTechnique? TopCommit(SimpleKeysState st, GameState g)
        {
            if (!st.CounterCommit || g.CounterWindow.State != CounterWindowState.Open) return null;
            var c = g.CounterWindow.Candidates;
            return c != null && c.Length > 0 ? c[0] : (CounterTechnique?)null;
        }
    }
}
