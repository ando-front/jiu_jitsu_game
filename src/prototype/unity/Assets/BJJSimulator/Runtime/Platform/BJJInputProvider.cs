// PLATFORM — IStepProvider implementation backed by Unity's New Input System.
// See docs/design/stage2_game_manager_v1.md §2.2.2.
//
// Roles:
//   1. Poll the BJJInputActions asset each Update and assemble a
//      RawHardwareSnapshot.
//   2. Run LayerAOps.Assemble → LayerB(Defense)Ops.Transform per role.
//   3. Implement IStepProvider so FixedStepOps.Advance can pull a
//      (frame, intent, defense) tuple per fixed step plus a
//      Technique?/CounterTechnique? commit hook.
//
// AI is invoked here because the technique/counter commit decisions need to
// be ready at the moment FixedStepOps calls Sample() — main.ts §622 stashes
// them via pendingAi* and we follow the same pattern.

using BJJSimulator.Platform;
using UnityEngine;
using UnityEngine.InputSystem;

namespace BJJSimulator.Platform
{
    public class BJJInputProvider : MonoBehaviour, IStepProvider
    {
        [SerializeField] private InputActionAsset actionsAsset;

        // Set by BJJGameManager from BJJSessionLifecycle.SelectedRole each
        // Update so role transitions take effect at the next fixed step.
        public PlayerRole CurrentRole { get; set; } = PlayerRole.Bottom;

        // ---------------------------------------------------------------------
        // Read-only state for HUD / debug
        // ---------------------------------------------------------------------

        public InputFrame?    LastFrame   { get; private set; }
        public Intent?        LastIntent  { get; private set; }
        public DefenseIntent? LastDefense { get; private set; }

        // ---------------------------------------------------------------------
        // Private state
        // ---------------------------------------------------------------------

        private LayerAState        _layerA   = LayerAState.Initial;
        private LayerBState        _bState   = LayerBState.Initial;
        private LayerBDefenseState _bDefState = LayerBDefenseState.Initial;
        private LayerDState        _dState   = LayerDState.Initial;
        private LayerDDefenseState _dDefState = LayerDDefenseState.Initial;

        // Stashed AI decisions for the current fixed step. Populated in Sample,
        // read in ResolveCommit / ResolveCounterCommit. Mirrors main.ts §170.
        private AIOutput? _pendingAiBottom;
        private AIOutput? _pendingAiTop;

        // Most recent hardware snapshot. Refreshed in PollHardware() each
        // Update (BJJGameManager calls this before FixedStepOps.Advance).
        private RawHardwareSnapshot _snapshot;

        // Keyboard "one move = one key" controls (protocol_layer_v1 §4). Tab
        // switches back to the classic stick-and-trigger keyboard mapping.
        // How good the AI opponent is: 0 = white belt … 1 = black belt (opponent_ai §4.12).
        [System.NonSerialized] public float AiSkill = 0.5f;
        // Tutorial: the AI top does nothing (no cuts, no counters, no pass).
        [System.NonSerialized] public bool PassiveOpponent;
        // Tutorial, hip bump: the otherwise passive top sits back up, which is what the technique needs.
        [System.NonSerialized] public bool PassivePosturesUp;
        // The technique the player is aiming for: Space fires it when the window offers it,
        // whatever else is on offer. With CommitOnlyPreferred nothing else can be fired (tutorial).
        // Tutorial, cutting a grip: the AI bottom grips and breaks posture but never finishes a technique.
        [System.NonSerialized] public bool AiBottomNoCommit;
        // Tutorial, passing: the AI bottom waits this long (game ms) into its window before it
        // fires, which is the time the learner has to counter.
        [System.NonSerialized] public float AiBottomCommitDelayMs;
        // These are set by the game as it runs, never in the Inspector. Not serialized: the WebGL
        // player read SimpleKeysEnabled out of the scene data as false (the editor reads true).
        [System.NonSerialized] public Technique? PreferredCommit;
        [System.NonSerialized] public bool CommitOnlyPreferred;
        static readonly DefenseIntent PostureUpIntent = new DefenseIntent
        {
            Hip = TopHipIntent.Zero, Base = TopBaseIntent.Zero,
            Discrete = new[] { new DefenseDiscreteIntent { Kind = DefenseDiscreteIntentKind.RecoveryHold } },
        };
        [System.NonSerialized] public bool SimpleKeysEnabled = true;
        // Game ms the judgment window stays open before the AI top may counter a human (0 = no grace).
        [System.NonSerialized] public long HumanCounterGraceMs = 600;
        // The easy controls are the default on every device; Tab (Select on a
        // pad) switches the closed guard to the analog layers.
        public bool SimpleKeysActive => SimpleKeysEnabled;
        // A cut is under way on a hand the player has not re-squeezed yet: 握り直す (G) is the answer.
        public bool NeedsSqueeze =>
            SimpleKeysActive && CurrentRole == PlayerRole.Bottom &&
            ((SimpleKeysOps.CutOn(_currentGame, HandSide.L) && !_simple.SqueezeL) ||
             (SimpleKeysOps.CutOn(_currentGame, HandSide.R) && !_simple.SqueezeR));
        static bool K(Key k) => BJJVirtualKeys.Down(k);
        private SimpleKeysState _simple = SimpleKeysState.Initial;
        private bool _simpleRecent = true;
        private long _simpleLastMs = BJJConst.SentinelTimeMs;
        private bool _tabPrev;

        // Keyboard activity tracking — ports the lastEventMs / anyKeyHeld
        // bookkeeping from src/prototype/web/src/input/keyboard.ts so the
        // assembler's noisy-gamepad arbitration (LayerAOps.KbRecentMs) has
        // a real signal to read.
        private KeyboardSnapshot _kbPrev;
        private long _kbLastEventMs = BJJConst.SentinelTimeMs;

        // Scenario digit edge tracking — bit N (0..9) is set if Digit N saw
        // an up→down edge during the most recent PollHardware call. Mirrors
        // the global keydown listener in src/prototype/web/src/main.ts §144.
        // BJJGameManager reads DigitEdges immediately after PollHardware and
        // routes Digit1..7 to LoadScenario / Digit0 to RestartSession.
        private int _digitPrev;
        private int _digitEdges;
        public int DigitEdges => _digitEdges;

        private struct KeyboardSnapshot
        {
            public ButtonBit Buttons;
            public bool LsUp, LsDown, LsLeft, LsRight;
            public bool RsUp, RsDown, RsLeft, RsRight;
            public bool LTrigger, RTrigger;

            public bool AnyHeld =>
                Buttons != ButtonBit.None ||
                LsUp     || LsDown   || LsLeft   || LsRight   ||
                RsUp     || RsDown   || RsLeft   || RsRight   ||
                LTrigger || RTrigger;

            public bool Equals(KeyboardSnapshot o) =>
                Buttons  == o.Buttons  &&
                LsUp     == o.LsUp     && LsDown   == o.LsDown   &&
                LsLeft   == o.LsLeft   && LsRight  == o.LsRight  &&
                RsUp     == o.RsUp     && RsDown   == o.RsDown   &&
                RsLeft   == o.RsLeft   && RsRight  == o.RsRight  &&
                LTrigger == o.LTrigger && RTrigger == o.RTrigger;
        }

        // Cached InputAction references resolved from the asset.
        private InputAction _aLeftStick, _aRightStick;
        private InputAction _aLTrigger, _aRTrigger;
        private InputAction _aLBumper, _aRBumper;
        private InputAction _aBtnBase, _aBtnRelease, _aBtnBreath, _aBtnReserved, _aBtnPause;

        // ---------------------------------------------------------------------
        // Unity lifecycle
        // ---------------------------------------------------------------------

        void OnEnable()
        {
            if (actionsAsset == null)
            {
                Debug.LogError("BJJInputProvider: actionsAsset is not assigned. " +
                               "Drag BJJInputActions.inputactions into the Inspector slot.");
                return;
            }

            var map = actionsAsset.FindActionMap("Player", throwIfNotFound: false);
            if (map == null)
            {
                Debug.LogError("BJJInputProvider: 'Player' action map not found in asset.");
                return;
            }

            _aLeftStick   = map.FindAction("LeftStick",    throwIfNotFound: true);
            _aRightStick  = map.FindAction("RightStick",   throwIfNotFound: true);
            _aLTrigger    = map.FindAction("LeftTrigger",  throwIfNotFound: true);
            _aRTrigger    = map.FindAction("RightTrigger", throwIfNotFound: true);
            _aLBumper     = map.FindAction("LeftBumper",   throwIfNotFound: true);
            _aRBumper     = map.FindAction("RightBumper",  throwIfNotFound: true);
            _aBtnBase     = map.FindAction("BtnBase",      throwIfNotFound: true);
            _aBtnRelease  = map.FindAction("BtnRelease",   throwIfNotFound: true);
            _aBtnBreath   = map.FindAction("BtnBreath",    throwIfNotFound: true);
            _aBtnReserved = map.FindAction("BtnReserved",  throwIfNotFound: true);
            _aBtnPause    = map.FindAction("BtnPause",     throwIfNotFound: true);

            map.Enable();
        }

        void OnDisable()
        {
            actionsAsset?.FindActionMap("Player", throwIfNotFound: false)?.Disable();
        }

        // ---------------------------------------------------------------------
        // Hardware polling — called by BJJGameManager once per Update before
        // FixedStepOps.Advance. We do not poll in Sample() because Sample may
        // run multiple times per Update (catch-up steps) and we want all those
        // sub-steps to share the same hardware snapshot.
        // ---------------------------------------------------------------------

        public void PollHardware(long nowMs)
        {
            if (_aLeftStick == null) return; // OnEnable failed; stay idle.

            // Detect a connected gamepad. Stage 1 keeps a separate boolean so
            // the assembler can fall back to keyboard. Unity exposes this via
            // Gamepad.current.
            var pad = Gamepad.current;
            bool padConnected = pad != null;

            // Read raw gamepad values directly (not via InputAction) so we can
            // tell apart "pad activity" from "key activity" — InputAction merges
            // both bindings into one Vector2, losing the device-of-origin.
            Vec2  padLs = padConnected ? V2(pad.leftStick.ReadValue())  : Vec2.Zero;
            Vec2  padRs = padConnected ? V2(pad.rightStick.ReadValue()) : Vec2.Zero;
            float padLT = padConnected ? pad.leftTrigger.ReadValue()    : 0f;
            float padRT = padConnected ? pad.rightTrigger.ReadValue()   : 0f;

            ButtonBit padBtns = ButtonBit.None;
            if (padConnected)
            {
                if (pad.leftShoulder.isPressed)   padBtns |= ButtonBit.LBumper;
                if (pad.rightShoulder.isPressed)  padBtns |= ButtonBit.RBumper;
                if (pad.buttonSouth.isPressed)    padBtns |= ButtonBit.BtnBase;
                if (pad.buttonEast.isPressed)     padBtns |= ButtonBit.BtnRelease;
                if (pad.buttonNorth.isPressed)    padBtns |= ButtonBit.BtnBreath;
                if (pad.buttonWest.isPressed)     padBtns |= ButtonBit.BtnReserved;
                if (pad.startButton.isPressed)    padBtns |= ButtonBit.BtnPause;
            }

            DeviceKind devKind = DeviceKind.Xbox;
            if (padConnected)
            {
                string id = pad.name?.ToLowerInvariant() ?? "";
                if (id.Contains("dualsense") || id.Contains("playstation") || id.Contains("054c"))
                    devKind = DeviceKind.DualSense;
            }

            // Keys: the keyboard, plus whatever the gamepad and the on-screen
            // buttons press for it (BJJVirtualKeys).
            var kb = Keyboard.current;
            bool wDown = K(Key.W);
            bool sDown = K(Key.S);
            bool aDown = K(Key.A);
            bool dDown = K(Key.D);
            bool upDown    = K(Key.UpArrow);
            bool downDown  = K(Key.DownArrow);
            bool leftDown  = K(Key.LeftArrow);
            bool rightDown = K(Key.RightArrow);

            ButtonBit kbBtns = ButtonBit.None;
            if (K(Key.R))      kbBtns |= ButtonBit.LBumper;
            if (K(Key.U))      kbBtns |= ButtonBit.RBumper;
            if (K(Key.Space))  kbBtns |= ButtonBit.BtnBase;
            if (K(Key.X))      kbBtns |= ButtonBit.BtnRelease;
            if (K(Key.C))      kbBtns |= ButtonBit.BtnBreath;
            if (K(Key.V))      kbBtns |= ButtonBit.BtnReserved;
            if (K(Key.Escape)) kbBtns |= ButtonBit.BtnPause;

            var kbNow = new KeyboardSnapshot
            {
                Buttons  = kbBtns,
                LsUp     = wDown, LsDown   = sDown,    LsLeft   = aDown,    LsRight  = dDown,
                RsUp     = upDown, RsDown  = downDown, RsLeft   = leftDown, RsRight  = rightDown,
                LTrigger = K(Key.F),
                RTrigger = K(Key.J),
            };
            if (!kbNow.Equals(_kbPrev))
            {
                _kbLastEventMs = nowMs;
                _kbPrev = kbNow;
            }

            // Simple keys: latch toggles and one-shots once per rendered frame.
            var sk = new SimpleKeys();
            sk.Q = K(Key.Q); sk.W = wDown; sk.E = K(Key.E); sk.O = K(Key.O);
            sk.S = sDown; sk.A = aDown; sk.F = K(Key.F); sk.G = K(Key.G); sk.C = K(Key.C); sk.V = K(Key.V);
            sk.Space = K(Key.Space);
            sk.Up = upDown; sk.Down = downDown; // The sim's hip angle is positive toward the bottom player's own left
            // (measured on the rig), so ← has to feed the "right" slot to move the hips left.
            sk.Left = rightDown; sk.Right = leftDown;
            bool tab = K(Key.Tab);
            if (tab && !_tabPrev)
            {
                SimpleKeysEnabled = !SimpleKeysEnabled;
                Debug.Log("BJJ simple keys -> " + SimpleKeysEnabled + " (kbTab=" + (kb != null && kb[Key.Tab].isPressed)
                          + " pad=" + (pad != null ? pad.name + " select=" + pad.selectButton.isPressed : "none") + ")");
            }
            _tabPrev = tab;
            if (sk.Any) _simpleLastMs = nowMs;
            _simpleRecent = !padConnected || (_simpleLastMs != BJJConst.SentinelTimeMs && nowMs - _simpleLastMs < 5000);
            if (CurrentRole != PlayerRole.Spectate)
                _simple = SimpleKeysOps.Update(_simple, sk, _currentGame, CurrentRole == PlayerRole.Bottom);

            int digitNow = 0;
            if (kb != null)
            {
                if (kb.digit0Key.isPressed) digitNow |= 1 << 0;
                if (kb.digit1Key.isPressed) digitNow |= 1 << 1;
                if (kb.digit2Key.isPressed) digitNow |= 1 << 2;
                if (kb.digit3Key.isPressed) digitNow |= 1 << 3;
                if (kb.digit4Key.isPressed) digitNow |= 1 << 4;
                if (kb.digit5Key.isPressed) digitNow |= 1 << 5;
                if (kb.digit6Key.isPressed) digitNow |= 1 << 6;
                if (kb.digit7Key.isPressed) digitNow |= 1 << 7;
            }
            _digitEdges = digitNow & ~_digitPrev; // up→down only
            _digitPrev  = digitNow;

            _snapshot = new RawHardwareSnapshot
            {
                GamepadConnected = padConnected,
                GamepadLs        = padLs,
                GamepadRs        = padRs,
                GamepadLTrigger  = padLT,
                GamepadRTrigger  = padRT,
                GamepadButtons   = padBtns,
                DeviceKind       = devKind,
                LsUp = kbNow.LsUp, LsDown = kbNow.LsDown, LsLeft = kbNow.LsLeft, LsRight = kbNow.LsRight,
                RsUp = kbNow.RsUp, RsDown = kbNow.RsDown, RsLeft = kbNow.RsLeft, RsRight = kbNow.RsRight,
                KbLTrigger     = kbNow.LTrigger,
                KbRTrigger     = kbNow.RTrigger,
                KbButtons      = kbNow.Buttons,
                KbAnyHeld      = kbNow.AnyHeld,
                KbLastEventMs  = _kbLastEventMs,
            };
        }

        // ---------------------------------------------------------------------
        // EditMode test hook
        // ---------------------------------------------------------------------

        internal void SetSnapshotForTest(RawHardwareSnapshot snap) => _snapshot = snap;
        internal void ResetForTest()
        {
            _layerA    = LayerAState.Initial;
            _bState    = LayerBState.Initial;
            _bDefState = LayerBDefenseState.Initial;
            _dState    = LayerDState.Initial;
            _dDefState = LayerDDefenseState.Initial;
            _pendingAiBottom = null;
            _pendingAiTop    = null;
            _simple          = SimpleKeysState.Initial;
            _kbPrev          = default;
            _kbLastEventMs   = BJJConst.SentinelTimeMs;
            // Intentionally do NOT clear _digitPrev — if ResetForTest is
            // called from HandleScenarioLoad while the user is still holding
            // the digit key, clearing it would let the next PollHardware see
            // a fresh up→down edge and re-trigger the same scenario every
            // frame. _digitEdges is recomputed by PollHardware so its
            // current value is irrelevant; we still null it for cleanliness.
            _digitEdges      = 0;
        }

        // ---------------------------------------------------------------------
        // IStepProvider
        // ---------------------------------------------------------------------

        public (InputFrame Frame, Intent Intent, DefenseIntent? Defense) Sample(long nowMs)
        {
            var (frame, nextLayerA) = LayerAOps.Assemble(_layerA, _snapshot, nowMs);
            _layerA = nextLayerA;
            LastFrame = frame;

            // Per-role branching — same shape as main.ts §622-697.
            switch (CurrentRole)
            {
                case PlayerRole.Bottom:
                {
                    var (intent, nextB) = LayerBOps.Transform(frame, _bState);
                    _bState = nextB;
                    if (SimpleKeysActive) intent = SimpleKeysOps.BottomIntent(_simple, _currentGame);
                    LastIntent = intent;

                    // Fetch fresh AI Top decision (so it's ready in ResolveCounterCommit).
                    var aiTop = OpponentAI.OpponentIntentFor(_currentGame, AIOutputRole.Top, AiSkill);
                    _pendingAiTop    = PassiveOpponent ? (AIOutput?)null : aiTop;
                    _pendingAiBottom = null;
                    var defense = PassiveOpponent ? (PassivePosturesUp ? PostureUpIntent : DefenseIntent.Zero)
                                : aiTop.Role == AIOutputRole.Top ? aiTop.Defense : DefenseIntent.Zero;
                    LastDefense = defense;
                    return (frame, intent, defense);
                }
                case PlayerRole.Top:
                {
                    var (defense, nextBd) = LayerBDefenseOps.Transform(frame, _bDefState);
                    _bDefState = nextBd;
                    if (SimpleKeysActive) defense = SimpleKeysOps.TopIntent(_simple, _currentGame);
                    LastDefense = defense;

                    var aiBottom = OpponentAI.OpponentIntentFor(_currentGame, AIOutputRole.Bottom, AiSkill);
                    _pendingAiBottom = aiBottom;
                    _pendingAiTop    = null;
                    var intent = aiBottom.Role == AIOutputRole.Bottom ? aiBottom.Intent : Intent.Zero;
                    LastIntent = intent;
                    return (frame, intent, defense);
                }
                default: // Spectate
                {
                    var aiBottom = OpponentAI.OpponentIntentFor(_currentGame, AIOutputRole.Bottom, AiSkill);
                    var aiTop    = OpponentAI.OpponentIntentFor(_currentGame, AIOutputRole.Top, AiSkill);
                    _pendingAiBottom = aiBottom;
                    _pendingAiTop    = aiTop;
                    var intent  = aiBottom.Role == AIOutputRole.Bottom ? aiBottom.Intent  : Intent.Zero;
                    var defense = aiTop.Role    == AIOutputRole.Top    ? aiTop.Defense    : DefenseIntent.Zero;
                    LastIntent  = intent;
                    LastDefense = defense;
                    return (frame, intent, defense);
                }
            }
        }

        public Technique? ResolveCommit(InputFrame frame, Intent intent, GameState game, float dtMs)
        {
            if (CurrentRole != PlayerRole.Bottom)
            {
                // Top or Spectate → Bottom is AI; use the stash from Sample().
                if (AiBottomNoCommit) return null;
                if (AiBottomCommitDelayMs > 0f &&
                    (game.JudgmentWindow.State != JudgmentWindowState.Open ||
                     game.NowMs - game.JudgmentWindow.StateEnteredMs < AiBottomCommitDelayMs)) return null;
                return _pendingAiBottom?.Role == AIOutputRole.Bottom
                    ? _pendingAiBottom.Value.ConfirmedTechnique
                    : null;
            }

            if (SimpleKeysActive)
            {
                Technique? pick = SimpleKeysOps.BottomCommit(_simple, game);
                if (pick.HasValue) _simple.CommitIndex = -1;   // one technique per press
                if (pick.HasValue && PreferredCommit.HasValue)
                {
                    var cands = game.JudgmentWindow.Candidates;
                    bool offered = cands != null && System.Array.IndexOf(cands, PreferredCommit.Value) >= 0;
                    if (offered) return PreferredCommit;
                    if (CommitOnlyPreferred) return null;
                }
                return pick;
            }

            bool windowIsOpen = game.JudgmentWindow.State == JudgmentWindowState.Open;
            var (next, confirmed) = LayerDOps.Resolve(_dState, new LayerDInputs
            {
                NowMs        = frame.Timestamp,
                DtMs         = dtMs,
                Frame        = frame,
                Hip          = intent.Hip,
                Candidates   = game.JudgmentWindow.Candidates,
                WindowIsOpen = windowIsOpen,
            });
            _dState = next;
            return confirmed;
        }

        public CounterTechnique? ResolveCounterCommit(InputFrame frame, GameState game, float dtMs)
        {
            // Last provider call of a sim step: the step has now read the one-shots.
            var simple = _simple;
            _simple = SimpleKeysOps.ConsumeOneShots(_simple);

            if (CurrentRole != PlayerRole.Top)
            {
                CounterTechnique? c = _pendingAiTop?.Role == AIOutputRole.Top
                    ? _pendingAiTop.Value.ConfirmedCounter
                    : null;
                // opponent_ai §4.1c: against a human the AI cannot counter before the human has
                // had time to press — the judgment window must have been open for the grace.
                if (c.HasValue && CurrentRole == PlayerRole.Bottom && HumanCounterGraceMs > 0)
                {
                    JudgmentWindow jw = game.JudgmentWindow;
                    if (jw.State == JudgmentWindowState.Opening ||
                        (jw.State == JudgmentWindowState.Open && game.NowMs - jw.StateEnteredMs < HumanCounterGraceMs))
                        c = null;
                }
                return c;
            }
            if (SimpleKeysActive) return SimpleKeysOps.TopCommit(simple, game);

            bool windowIsOpen = game.CounterWindow.State == CounterWindowState.Open;
            var (next, confirmed) = LayerDDefenseOps.Resolve(_dDefState, new LayerDDefenseInputs
            {
                NowMs                    = frame.Timestamp,
                DtMs                     = dtMs,
                Frame                    = frame,
                Candidates               = game.CounterWindow.Candidates,
                WindowIsOpen             = windowIsOpen,
                AttackerSweepLateralSign = game.AttackerSweepLateralSign,
            });
            _dDefState = next;
            return confirmed;
        }

        // ---------------------------------------------------------------------
        // GameState injection — BJJGameManager calls this before each Advance
        // so OpponentAI.OpponentIntentFor sees the right snapshot.
        // ---------------------------------------------------------------------

        private GameState _currentGame;
        public void SetCurrentGameState(GameState game) => _currentGame = game;

        // ---------------------------------------------------------------------

        private static Vec2 V2(Vector2 v) => new Vec2(v.x, v.y);
    }
}
