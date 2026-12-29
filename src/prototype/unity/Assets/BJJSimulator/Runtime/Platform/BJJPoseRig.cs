// PLATFORM — full-skeleton BlockMan rig driven by BJJPose.ComputeScenePoses.
//
// Replaces the old offset-only BJJAvatarBinder. Each LateUpdate it:
//   1. Assembles BottomPoseInputs / TopPoseInputs from BJJGameManager's
//      CurrentGameState + the provider's last Layer-B Intent / DefenseIntent.
//   2. Calls BJJPose.ComputeScenePoses → the same procedural pose synthesis
//      the Stage-1 web prototype (pose.ts) uses, ported 1:1 to BJJPose.cs.
//   3. Smooths every joint-angle channel with damped springs whose tuning
//      mirrors blockman.ts (arm 5.5/0.65, leg 4.0/0.80, torso 3.0/0.90,
//      pelvis 4.0/1.0), then adds the post-smoothing tremor jitter.
//   4. Runs forward kinematics with BJJPose.Matrix3 — the EXACT matrices the
//      validated FK / IK tests use — to get world-space joint positions, and
//      places sphere joints + cylinder bones there.
//
// Tier-7 realism layer (this file, visual only; pure logic lives in BJJPose):
//   - Breathing: chest swells (x +4%, z +6%) and the shoulders rise / abduct
//     with the breath oscillator (matches blockman.ts constants).
//   - Muscle tension: grip strength swells the forearm/upper-arm radius;
//     fatigue raises the tremor frequency and lowers its amplitude.
//   - Ground contact: BJJPose grounds the poses; the rig only lifts the stance
//     (top) body if a joint ends up below the mat (BJJPose.GroundRestOffsetY).
//   - Head look-at: a face indicator aims at the opponent — top → opponent
//     head, bottom → opponent hip — via BJJPose.GazeTo (blend 0.6, ±60°).
//
// Tier-8 realism layer (secondary motion + anticipation + spine + fingers):
//   - Secondary motion: SecondaryLayer overlays an under-damped (8 Hz/ζ0.4)
//     follow-through on the primary springs; heavy parts (pelvis/torso) lag
//     more than light limbs (BJJPose.IntegrateSpring shared core).
//   - Anticipation: a committed move (BottomActionSig/TopActionSig change)
//     briefly under-damps the limbs (SpringSet.ExciteLimbs) and loads the
//     pelvis/torso the opposite way (BJJPose.AnticipationOffset).
//   - Spine S-curve: TorsoPitch is split into lumbar/thoracic/chest segments
//     (BJJPose.SpineSCurve) so the back rounds (bottom) or extends (top).
//   - Impact ripple: big sim events kick a body wave pelvis→torso→shoulders→
//     hands at 50 ms steps (BJJPose.RippleFired → SecondaryLayer.Kick).
//   - Fingers: 4×3 knuckles per hand curl shut with the grip (BJJPose.FingerCurl).
//
// Tier-9 realism layer (whole-body dynamics): COM weight-shift sway on a new
//   technique, inertial yaw lag (the heavy stack turns late), and a breath-
//   synced shoulder bob whose amplitude shrinks as the grip tightens.
//
// Tier-10 realism layer (effort / fatigue micro-dynamics, this file):
//   - Effort micro-tremors: once the grip is firm (>0.3) the extremities
//     (wrists + ankles) pick up a ~13.5 Hz beating shudder whose amplitude
//     scales with grip, capped at 4 mm and applied asymmetrically L/R so it
//     never reads as a clean global wobble (EffortMicroTremor).
//   - Hip-escape oscillation: a position/technique change kicks the guard-
//     bottom into a decaying 1.8 Hz lateral shrimp (HipEscapeTrigger/Decay/Sway).
//   - Submission stiffening: a firm (>0.8) grip ramps every spring's frequency
//     toward 1.4× (the body braces hard mid-finish), relaxing back once the
//     grip eases (StepSubmissionStiffness → SpringSet.Step freqScale).
//
// The skeleton is built procedurally in Awake, so no Inspector wiring is
// needed — the scene runs headless and BJJ → Setup Scene just adds the
// component.
//
// Bottom = guard-side player (attacker intent). Top = passer-side (defender).

using UnityEngine;

namespace BJJSimulator.Platform
{
    // BJJGameManager is optional: without one the rig only shows poses handed
    // to it (ApplyPosesImmediate / SetPoseOverride), e.g. the sequence preview.
    public class BJJPoseRig : MonoBehaviour
    {
        [Header("Colours")]
        [SerializeField] private Color noseColor   = new Color(1.00f, 0.85f, 0.30f);

        // Gi palette (shared with Stage 1 blockman.ts). A judogi is one colour,
        // but to read the two athletes apart at BlockMan fidelity we split the
        // jacket (torso + arms) from the pants (hips + legs): the "top" player
        // (passer) wears blue over white, the "bottom" player (guard) white over
        // blue. Belt = brown-belt gold; head = bare skin.
        private static readonly Color GiBlue  = new Color(0.1f, 0.2f, 0.8f);
        private static readonly Color GiWhite = Color.white;
        private static readonly Color GiSkin  = new Color(0.9f, 0.75f, 0.6f);
        private static readonly Color GiBelt  = new Color(0.6f, 0.4f, 0.0f);

        // Which gi region a primitive belongs to (drives its colour).
        private enum BonePart { Torso, Arm, Leg, Belt, Head }

        // Cached gi materials, keyed so the two skeletons reuse one material per
        // (isTop, part) rather than allocating a fresh one per primitive.
        private readonly System.Collections.Generic.Dictionary<(bool, BonePart), Material> _giMats
            = new System.Collections.Generic.Dictionary<(bool, BonePart), Material>();

        // Resolve the gi colour for a body region and return a cached material.
        private Material GiMaterial(bool isTop, BonePart part)
        {
            var key = (isTop, part);
            if (_giMats.TryGetValue(key, out var cached)) return cached;
            Color c = part switch
            {
                BonePart.Torso => isTop ? GiBlue  : GiWhite,
                BonePart.Arm   => isTop ? GiBlue  : GiWhite,
                BonePart.Leg   => isTop ? GiWhite : GiBlue,
                BonePart.Belt  => GiBelt,
                BonePart.Head  => GiSkin,
                _              => GiWhite,
            };
            var mat = MakeMaterial(c);
            _giMats[key] = mat;
            return mat;
        }

        [Header("Rig dimensions")]
        [SerializeField, Range(0.01f, 0.1f)] private float jointRadius = 0.045f;
        [SerializeField, Range(0.01f, 0.1f)] private float boneRadius  = 0.028f;

        private BJJGameManager _manager;
        private Skeleton _bottom;
        private Skeleton _top;
        private readonly SpringSet _bottomSprings = new SpringSet();
        private readonly SpringSet _topSprings    = new SpringSet();
        // Tier-8 secondary-motion (inertia lag / follow-through) layer.
        private readonly SecondaryLayer _bottomSecondary = new SecondaryLayer();
        private readonly SecondaryLayer _topSecondary    = new SecondaryLayer();

        // Tier-8 anticipation + impact ripple bookkeeping, per body.
        private readonly Anim _bottomAnim = new Anim();
        private readonly Anim _topAnim    = new Anim();

        // Tier-9: whole-body weight-shift sway, inertial yaw lag, breath-synced
        // shoulders. Stepped on the fixed clock (FixedUpdate); read at render.
        private Vector3 _weightShiftPos, _weightShiftVel, _weightShiftTarget;
        private int     _weightShiftSig = int.MinValue;
        private float   _inertialYaw, _inertialYawVel;
        private float   _breathPhase;
        private float   _gripTension; // last body's grip strength (breath damping)

        // Tier-10: effort micro-tremors, hip-escape sway, submission stiffening.
        private float _tremorPhase;                       // ~13.5 Hz extremity shudder
        private float _hipEscapeAmt, _hipEscapePhase;     // decaying lateral shrimp
        private int   _hipEscapeSig = int.MinValue;       // last bottom window technique
        private float _submissionStiffScale = 1f;         // spring-freq multiplier

        // Per-body transient animation state (anticipation windup + body wave).
        private sealed class Anim
        {
            public int   ActionSig = int.MinValue;  // changes when a big move is selected
            public float AnticipStartMs = -1f;       // when the current windup began
            public float RipplePrevMs = -1f;         // last frame's elapsed-since-impact
            public float RippleStartMs = -1f;        // when the body wave was kicked (-1 = none)
            public bool  Initialised;
        }

        // Body-wave timing: pelvis → torso → shoulders → hands, 50 ms apart.
        private const float RippleStepMs = 50f;
        private const float AnticipWindowMs = 130f; // 0.13 s reverse load

        // Tier-9 spring tunings (weight shift / inertial yaw) + breath sync.
        private const float WeightShiftFreq = 2.5f, WeightShiftZeta = 0.7f;
        private const float InertialYawFreq = 3.0f, InertialYawZeta = 0.8f;
        private const float BreathPhaseHz    = 0.5f;  // shoulder-breath oscillator
        private const float InertialYawBlend = 0.4f;  // fraction applied to root yaw
        private const float WeightShiftRange = 0.05f; // ±COM target on a switch (m)

        // Tier-10 effort/fatigue dynamics tunings.
        private const float TremorHz = 13.5f, TremorGripGate = 0.3f, TremorAmpScale = 0.004f;
        private const float HipEscapeHz = 1.8f, HipEscapeDecayRate = 1.5f, HipEscapeRange = 0.025f;
        private const float HipEscapeKick = 0.8f;
        private const float SubmissionStiffMax = 1.4f, SubmissionGripGate = 0.8f, SubmissionStiffRate = 3f;

        void Awake()
        {
            _manager = GetComponent<BJJGameManager>();
            BuildRig();
        }

        void LateUpdate()
        {
            if (_bottom == null) return;
            float dt = Mathf.Clamp(Time.deltaTime, 0f, 0.1f);
            if (_override.HasValue)
            {
                RenderScene(_override.Value, Time.time * 1000f, dt, 0f, 0f, 0f, 0f, false);
                return;
            }
            if (_manager == null) return;
            var g = _manager.CurrentGameState;
            float nowMs = g.NowMs;
            Intent? intent = _manager.Provider != null ? _manager.Provider.LastIntent : null;
            DefenseIntent? defense = _manager.Provider != null ? _manager.Provider.LastDefense : null;
            RenderFrame(g, intent, defense, nowMs, dt);
        }

        // Tier-9 whole-body dynamics run on the fixed clock so the springs see a
        // steady timestep (the render reads the settled values each LateUpdate).
        void FixedUpdate()
        {
            if (_manager == null) return;
            var g = _manager.CurrentGameState;
            float dt = Time.fixedDeltaTime;

            // Weight shift: committing a new technique nudges the COM target a
            // random ±5 cm; the body sways toward it on a 2.5 Hz / ζ0.7 spring.
            int sig = BottomActionSig(g);
            if (sig != _weightShiftSig)
            {
                _weightShiftSig = sig;
                _weightShiftTarget = new Vector3(
                    Random.Range(-WeightShiftRange, WeightShiftRange), 0f,
                    Random.Range(-WeightShiftRange, WeightShiftRange));
            }
            StepWeightShift(ref _weightShiftPos, ref _weightShiftVel, _weightShiftTarget, dt);

            // Inertial yaw: the heavy stack lags behind its commanded facing
            // (lateral posture break) on a 3.0 Hz / ζ0.8 spring — a late turn.
            float targetYaw = Mathf.Clamp(g.Top.PostureBreak.X, -1f, 1f) * 0.25f;
            StepInertialYaw(ref _inertialYaw, ref _inertialYawVel, targetYaw, dt);
        }

        // Public entry for the Editor capture tool: settle the rig onto a
        // GameState in one shot (springs jump straight to target, no easing).
        public void ApplyImmediate(GameState g, Intent? intent, DefenseIntent? defense, float nowMs)
        {
            if (_bottom == null || _bottom.Pelvis == null) BuildRig();
            ResetDynamics();
            RenderFrame(g, intent, defense, nowMs, 0f);
        }

        // Settle the rig onto already-computed poses (finish tableaux, position
        // generators, BJJSequences.Sample). The poses are authored as world
        // contacts, so nothing is layered on top: no sway, no balance nudge, a
        // straight spine — the joints land exactly where BJJPose's FK puts them.
        public void ApplyPosesImmediate(ScenePoses scene, float nowMs)
        {
            if (_bottom == null || _bottom.Pelvis == null) BuildRig();
            ResetDynamics();
            RenderScene(scene, nowMs, 0f, 0f, 0f, 0f, 0f, false);
        }

        // Technique playback (BJJSequencePlayer): while set, these poses replace
        // the game-state pose and are eased in by the springs each LateUpdate.
        // `snap` jumps straight to them (a seek, or a different technique).
        private ScenePoses? _override;

        // The last rendered world-space skeleton of each body — joint positions
        // and bone frames. BJJHumanoidPoseBinder reads these to pose a Humanoid
        // model in place of the BlockMan primitives.
        readonly BJJContactResolver.State _contact = new BJJContactResolver.State();
        bool _contactSnap = true;
        public RenderPose BottomRender { get; private set; }
        public RenderPose TopRender { get; private set; }
        [field: System.NonSerialized] public bool HasRender { get; private set; }

        // Hide the BlockMan primitives (the skeleton is still computed).
        public void SetBlockmanVisible(bool visible)
        {
            var chars = transform.Find("BJJPoseRig_Characters");
            if (chars != null) chars.gameObject.SetActive(visible);
        }
        public void SetPoseOverride(ScenePoses? scene, bool snap = false)
        {
            _override = scene;
            if (snap || !scene.HasValue) ResetDynamics();
        }

        private void ResetDynamics()
        {
            _contactSnap = true;
            _bottomSprings.Reset();
            _topSprings.Reset();
            _bottomSecondary.Reset();
            _topSecondary.Reset();
            ResetAnim(_bottomAnim);
            ResetAnim(_topAnim);
            _weightShiftPos = _weightShiftVel = _weightShiftTarget = Vector3.zero;
            _weightShiftSig = int.MinValue;
            _inertialYaw = _inertialYawVel = 0f;
            _breathPhase = 0f; _gripTension = 0f;
            _tremorPhase = 0f;
            _hipEscapeAmt = _hipEscapePhase = 0f; _hipEscapeSig = int.MinValue;
            _submissionStiffScale = 1f;
            transform.localRotation = Quaternion.identity;
        }

        private static void ResetAnim(Anim a)
        {
            a.ActionSig = int.MinValue; a.AnticipStartMs = -1f;
            a.RipplePrevMs = -1f; a.RippleStartMs = -1f; a.Initialised = false;
        }

        private void RenderFrame(GameState g, Intent? intent, DefenseIntent? defense, float nowMs, float dt)
        {
            var bottomIn = BuildBottomInputs(g, intent, nowMs);
            var topIn    = BuildTopInputs(g, defense, nowMs);
            var scene    = BJJPose.ComputeScenePoses(bottomIn, topIn);

            UpdateHipEscape(g, dt);

            // --- Anticipation: a big-move selection loads weight back briefly ---
            UpdateAnticipation(_bottomAnim, BottomActionSig(g), nowMs);
            UpdateAnticipation(_topAnim,    TopActionSig(g),    nowMs);

            // --- Impact ripple: poll the sim's events for big state changes ----
            PollRippleEvents(nowMs);

            // Spine roundedness: the guard-bottom turtles its back (rounds
            // forward); the passer-top stacks tall and extends, rounding only
            // as its posture is broken down.
            float roundB = 0.55f;
            float roundT = -0.45f + Mathf.Clamp01(g.Top.PostureBreak.Y) * 1.1f;

            RenderScene(scene, nowMs, dt,
                Mathf.Clamp01(1f - g.Bottom.Stamina), Mathf.Clamp01(1f - g.Top.Stamina),
                roundB, roundT, true);
        }

        // Springs → FK → primitives for one frame. `dynamics` adds the layers
        // that only make sense for the live guard exchange (sway, late turn);
        // authored poses are rendered as given.
        private void RenderScene(ScenePoses scene, float nowMs, float dt,
                                 float fatigueB, float fatigueT, float roundB, float roundT, bool dynamics)
        {
            // Advance the breath oscillator used for the shoulder rise/fall, and
            // wrap it so the phase never grows unbounded across a long match.
            _breathPhase = Mathf.Repeat(_breathPhase + dt * 2f * Mathf.PI * BreathPhaseHz, 2f * Mathf.PI);

            // Tier-10 effort dynamics. The tremor phase runs continuously; the
            // submission stiffening tracks the firmest grip in the scene; the
            // hip-escape re-triggers when the guard-bottom's technique changes.
            _tremorPhase = Mathf.Repeat(_tremorPhase + dt * 2f * Mathf.PI * TremorHz, 2f * Mathf.PI);
            float frameGrip = Mathf.Clamp01(Mathf.Max(
                Mathf.Max(scene.Bottom.ArmL.Grip, scene.Bottom.ArmR.Grip),
                Mathf.Max(scene.Top.ArmL.Grip,    scene.Top.ArmR.Grip)));
            _submissionStiffScale = StepSubmissionStiffness(_submissionStiffScale, frameGrip, dt);

            RenderPose bp = ComputeRender(_bottomSprings, _bottomSecondary, _bottomAnim,
                scene.Bottom, BJJPose.BottomPlacement, nowMs, dt, fatigueB, roundB);
            RenderPose tp = ComputeRender(_topSprings, _topSecondary, _topAnim,
                scene.Top, BJJPose.TopPlacement, nowMs, dt, fatigueT, roundT);

            // Weight shift: translate the guard-bottom body by the swaying COM
            // offset (its pelvis-rooted FK chain moves with it).
            if (dynamics && _weightShiftPos != Vector3.zero) Shift(ref bp, _weightShiftPos);

            // Tier-10 hip escape: after a position/technique change the guard-
            // bottom shrimps its hips side to side (decaying lateral sway).
            if (dynamics && _hipEscapeAmt > 0.001f)
                Shift(ref bp, new Vector3(HipEscapeSway(_hipEscapePhase, _hipEscapeAmt), 0f, 0f));

            // Inertial yaw: the whole rig root turns late, lagging the command.
            transform.localRotation = dynamics
                ? Quaternion.Euler(0f, Mathf.Rad2Deg * _inertialYaw * InertialYawBlend, 0f)
                : Quaternion.identity;

            // Keep the stance (top) body's joints out of the mat.
            if (dynamics) GroundRest(ref tp);

            // Mutual head look-at: top eyes the opponent's head, bottom eyes the
            // opponent's hip (it is looking up past the passer's base).
            AimGaze(ref tp, bp.Head);
            AimGaze(ref bp, tp.Pelvis);

            Place(_bottom, bp);
            Place(_top, tp);
            // The stick figure above is drawn as solved. The render pose, which
            // the Humanoid models follow, is given the bodies' thickness.
            BJJContactResolver.Resolve(ref bp, ref tp, _contact, _contactSnap);
            _contactSnap = false;
            BottomRender = bp; TopRender = tp; HasRender = true;
        }

        // ─────────────────────────────────────────────────────────────────────
        // Anticipation + impact-ripple drivers (Tier 8)
        // ─────────────────────────────────────────────────────────────────────

        // A coarse hash of "what big thing is this body doing right now". When
        // it changes, a new move has been committed → fire the windup.
        private static int BottomActionSig(GameState g)
        {
            int sig = (int)g.Guard * 31;
            var jw = g.JudgmentWindow;
            bool open = jw.State == JudgmentWindowState.Open || jw.State == JudgmentWindowState.Opening;
            if (open && jw.Candidates != null && jw.Candidates.Length > 0)
                sig = sig * 131 + ((int)jw.Candidates[0] + 1);
            return sig;
        }

        private static int TopActionSig(GameState g)
        {
            int sig = g.PassAttempt.Kind == PassAttemptKind.InProgress ? 7 : 0;
            if (g.CutAttempts.Left.Kind  == CutSlotKind.InProgress) sig += 17;
            if (g.CutAttempts.Right.Kind == CutSlotKind.InProgress) sig += 53;
            return sig;
        }

        private static void UpdateAnticipation(Anim a, int sig, float nowMs)
        {
            if (!a.Initialised) { a.ActionSig = sig; a.Initialised = true; return; }
            if (sig != a.ActionSig)
            {
                a.ActionSig = sig;
                a.AnticipStartMs = nowMs; // begin a fresh reverse-load windup
            }
        }

        // Walk the sim's last-step events; a big momentum swing kicks a body
        // wave that travels pelvis → torso → shoulders → hands.
        private void PollRippleEvents(float nowMs)
        {
            if (_manager == null) return;
            var events = _manager.LastStepEvents;
            if (events == null) return;
            for (int i = 0; i < events.Length; i++)
            {
                switch (events[i].Kind)
                {
                    // The bottom lands a sweep/submission → both bodies lurch.
                    case SimEventKind.TechniqueConfirmed:
                    case SimEventKind.CounterConfirmed:
                        _bottomAnim.RippleStartMs = nowMs; _bottomAnim.RipplePrevMs = -1f;
                        _topAnim.RippleStartMs    = nowMs; _topAnim.RipplePrevMs    = -1f;
                        break;
                    // The pass / leg lock resolves → the swept/passed body lurches.
                    case SimEventKind.PassSucceeded:
                    case SimEventKind.PassFailed:
                    case SimEventKind.FootLockSucceeded:
                        _bottomAnim.RippleStartMs = nowMs; _bottomAnim.RipplePrevMs = -1f;
                        break;
                }
            }
        }

        // ─────────────────────────────────────────────────────────────────────
        // Whole-body dynamics (Tier 9) — pure, deterministic, unit-testable
        // ─────────────────────────────────────────────────────────────────────

        // Damped-spring step of the 3-axis COM weight-shift offset toward target.
        public static void StepWeightShift(ref Vector3 pos, ref Vector3 vel, Vector3 target, float dt)
        {
            float x = pos.x, y = pos.y, z = pos.z, vx = vel.x, vy = vel.y, vz = vel.z;
            BJJPose.IntegrateSpring(ref x, ref vx, target.x, WeightShiftFreq, WeightShiftZeta, dt);
            BJJPose.IntegrateSpring(ref y, ref vy, target.y, WeightShiftFreq, WeightShiftZeta, dt);
            BJJPose.IntegrateSpring(ref z, ref vz, target.z, WeightShiftFreq, WeightShiftZeta, dt);
            pos = new Vector3(x, y, z); vel = new Vector3(vx, vy, vz);
        }

        // Damped-spring step of the body's inertial yaw toward the commanded yaw.
        public static void StepInertialYaw(ref float yaw, ref float vel, float target, float dt)
        {
            BJJPose.IntegrateSpring(ref yaw, ref vel, target, InertialYawFreq, InertialYawZeta, dt);
        }

        // Shoulder rise/fall synced to the breath oscillator; a tighter grip
        // (higher match intensity) damps the amplitude (shallower breathing).
        public static float ShoulderBreathOffset(float breathPhase, float gripTension)
        {
            return Mathf.Sin(breathPhase) * 0.008f * (1f - Mathf.Clamp01(gripTension) * 0.5f);
        }

        // ─────────────────────────────────────────────────────────────────────
        // Effort / fatigue micro-dynamics (Tier 10) — pure, unit-testable
        // ─────────────────────────────────────────────────────────────────────

        // A fine grip/fatigue shudder for the extremities. Silent below the grip
        // gate; above it the amplitude scales with grip (capped at 4 mm). The
        // sin·sin(×1.37) product gives an organic beating envelope, not a pure
        // sine, so the tremor never looks metronomic.
        public static float EffortMicroTremor(float phase, float gripTension)
        {
            if (gripTension < TremorGripGate) return 0f;
            float amp = Mathf.Clamp01(gripTension) * TremorAmpScale;
            return Mathf.Sin(phase) * Mathf.Sin(phase * 1.37f) * amp;
        }

        // Hip-escape (shrimp) sway. A technique change kicks the amplitude high;
        // it decays exponentially while the sway tracks it at HipEscapeHz.
        public static float HipEscapeTrigger(bool techniqueChanged, float currentAmt)
            => techniqueChanged ? Mathf.Max(currentAmt, HipEscapeKick) : currentAmt;

        public static float HipEscapeDecay(float amt, float dt)
            => Mathf.Max(0f, amt - dt * HipEscapeDecayRate);

        public static float HipEscapeSway(float phase, float amt)
            => Mathf.Sin(phase) * amt * HipEscapeRange;

        // Submission stiffening: a firm (>gate) grip ramps the spring-frequency
        // scale toward 1.4× (the body braces hard mid-finish); it relaxes back to
        // 1× once the grip eases. MoveTowards gives a steady, frame-rate-fair ramp.
        public static float StepSubmissionStiffness(float scale, float gripTension, float dt)
        {
            float target = gripTension > SubmissionGripGate ? SubmissionStiffMax : 1f;
            return Mathf.MoveTowards(scale, target, dt * SubmissionStiffRate);
        }

        // Re-trigger + advance the guard-bottom's hip-escape on a technique change.
        private void UpdateHipEscape(GameState g, float dt)
        {
            int sig = HipEscapeSig(g);
            if (_hipEscapeSig == int.MinValue) _hipEscapeSig = sig;          // first frame: arm, don't fire
            else if (sig != _hipEscapeSig)
            {
                _hipEscapeSig = sig;
                _hipEscapeAmt = HipEscapeTrigger(true, _hipEscapeAmt);
            }
            _hipEscapeAmt = HipEscapeDecay(_hipEscapeAmt, dt);
            if (_hipEscapeAmt > 0.001f)
                _hipEscapePhase = Mathf.Repeat(_hipEscapePhase + dt * 2f * Mathf.PI * HipEscapeHz, 2f * Mathf.PI);
        }

        // Signature of the guard-bottom's active window technique (0 = none).
        private static int HipEscapeSig(GameState g)
        {
            var jw = g.JudgmentWindow;
            bool open = jw.State == JudgmentWindowState.Open || jw.State == JudgmentWindowState.Opening;
            if (open && jw.Candidates != null && jw.Candidates.Length > 0)
                return (int)jw.Candidates[0] + 1;
            return 0;
        }

        // ─────────────────────────────────────────────────────────────────────
        // Input assembly — CurrentGameState (+ last intent) → pose inputs
        // ─────────────────────────────────────────────────────────────────────

        private static BottomPoseInputs BuildBottomInputs(GameState g, Intent? intent, float nowMs)
        {
            long now = g.NowMs;
            bool windowOpen =
                g.JudgmentWindow.State == JudgmentWindowState.Open ||
                g.JudgmentWindow.State == JudgmentWindowState.Opening;
            var cands = g.JudgmentWindow.Candidates;
            bool hasTech = windowOpen && cands != null && cands.Length > 0;

            var hip  = intent.HasValue ? intent.Value.Hip  : HipIntent.Zero;
            var grip = intent.HasValue ? intent.Value.Grip : GripIntent.Zero;

            return new BottomPoseInputs
            {
                NowMs              = nowMs,
                Stamina            = g.Bottom.Stamina,
                Guard              = g.Guard,
                LeftHand           = LimbSnapshot.Of(g.Bottom.LeftHand,  now),
                RightHand          = LimbSnapshot.Of(g.Bottom.RightHand, now),
                LeftFoot           = g.Bottom.LeftFoot.State,
                RightFoot          = g.Bottom.RightFoot.State,
                HipAngle           = hip.HipAngleTarget,
                HipPush            = hip.HipPush,
                HipLateral         = hip.HipLateral,
                GripStrengthL      = grip.LGripStrength,
                GripStrengthR      = grip.RGripStrength,
                WindowOpen         = windowOpen,
                HasWindowTechnique = hasTech,
                WindowTechnique    = hasTech ? cands[0] : default,
            };
        }

        private static TopPoseInputs BuildTopInputs(GameState g, DefenseIntent? defense, float nowMs)
        {
            long now = g.NowMs;
            var hip = defense.HasValue ? defense.Value.Hip : TopHipIntent.Zero;

            bool hasPass = g.PassAttempt.Kind == PassAttemptKind.InProgress;
            bool hasCutL = g.CutAttempts.Left.Kind  == CutSlotKind.InProgress;
            bool hasCutR = g.CutAttempts.Right.Kind == CutSlotKind.InProgress;
            bool counterOpen =
                g.CounterWindow.State == CounterWindowState.Open ||
                g.CounterWindow.State == CounterWindowState.Opening;

            return new TopPoseInputs
            {
                NowMs            = nowMs,
                Stamina          = g.Top.Stamina,
                LeftHand         = LimbSnapshot.Of(g.Top.LeftHand,  now),
                RightHand        = LimbSnapshot.Of(g.Top.RightHand, now),
                PostureBreakX    = g.Top.PostureBreak.X,
                PostureBreakY    = g.Top.PostureBreak.Y,
                WeightForward    = hip.WeightForward,
                WeightLateral    = hip.WeightLateral,
                ArmExtractedL    = g.Top.ArmExtractedLeft,
                ArmExtractedR    = g.Top.ArmExtractedRight,
                HasPass          = hasPass,
                PassElapsedMs    = hasPass ? nowMs - g.PassAttempt.StartedMs : 0f,
                HasCutL          = hasCutL,
                CutElapsedLMs    = hasCutL ? nowMs - g.CutAttempts.Left.StartedMs  : 0f,
                HasCutR          = hasCutR,
                CutElapsedRMs    = hasCutR ? nowMs - g.CutAttempts.Right.StartedMs : 0f,
                CounterWindowOpen = counterOpen,
            };
        }

        // ─────────────────────────────────────────────────────────────────────
        // Compute one body's world-space render pose (springs → FK)
        // ─────────────────────────────────────────────────────────────────────

        private RenderPose ComputeRender(SpringSet sp, SecondaryLayer sec, Anim anim,
                                         BodyPose target, RigPlacement place,
                                         float nowMs, float dt, float fatigue, float spineRound)
        {
            // A freshly committed move briefly underdamps the limbs so the reach
            // whips out and overshoots before settling.
            if (anim.AnticipStartMs >= 0f && nowMs - anim.AnticipStartMs < AnticipWindowMs)
                sp.ExciteLimbs();

            // Submission stiffening scales every spring's frequency (a hard grip
            // braces the whole body; 1× when relaxed).
            BodyPose p = sp.Step(target, dt, _submissionStiffScale);

            // Secondary motion: a lighter, underdamped (8 Hz / ζ0.4) oscillator
            // chases the primary smoother. Heavy parts (pelvis, torso) blend in
            // more of it, so they lag and follow through; light limbs barely do.
            // Body-wave impulses are kicked into this layer (see PollRippleEvents).
            FireRipple(sec, anim, nowMs);
            p = sec.Step(p, dt);

            // Tremor / strain jitter, added *after* smoothing. Fatigue raises the
            // frequency (faster shudder) and lowers the amplitude (finer shake).
            float treL = Jitter(nowMs, target.ArmL.Tremor, 0.0f, fatigue);
            float treR = Jitter(nowMs, target.ArmR.Tremor, 2.4f, fatigue);
            float strain = Jitter(nowMs, target.TorsoTremor, 1.7f, fatigue);

            ArmPose armL = p.ArmL; armL.ShoulderPitch += treL; armL.ElbowBend += treL * 1.5f;
            ArmPose armR = p.ArmR; armR.ShoulderPitch += treR; armR.ElbowBend += treR * 1.5f;
            p.ArmL = armL; p.ArmR = armR;
            p.TorsoPitch += strain;
            p.TorsoRoll  += strain * 0.7f;

            // Anticipation: a brief reverse weight-load on the pelvis + a torso
            // un-curl just before the move springs forward.
            float antElapsed = anim.AnticipStartMs >= 0f ? nowMs - anim.AnticipStartMs : -1f;
            float antic = BJJPose.AnticipationOffset(antElapsed, AnticipWindowMs, 1f);
            p.PelvisZ    += antic * 0.04f;
            p.TorsoPitch += antic * 0.18f;

            Matrix3 root = place.YawPi ? Matrix3.RotY(Mathf.PI) : Matrix3.Identity;
            Vector3 pelvisPos = place.Origin + new Vector3(p.PelvisX, p.PelvisY, p.PelvisZ);
            Matrix3 pelvisRot = Matrix3.Mul(root, Matrix3.EulerXYZ(p.PelvisPitch, p.PelvisYaw, p.PelvisRoll));

            // Spine S-curve: split TorsoPitch across three segments (sum
            // preserved → chest orientation unchanged) and walk the bent chain
            // so the back visibly rounds (bottom) or extends (top).
            BJJPose.SpineSCurve(p.TorsoPitch, spineRound, out float spLo, out float spMid, out float spUp);
            float seg = BJJPose.PelvisToTorso / 3f;
            Matrix3 rotLo  = Matrix3.Mul(pelvisRot, Matrix3.RotX(spLo));
            Vector3 lowerSpine = pelvisPos + rotLo.MulV(new Vector3(0, seg, 0));
            Matrix3 rotMid = Matrix3.Mul(rotLo, Matrix3.RotX(spMid));
            Vector3 midSpine   = lowerSpine + rotMid.MulV(new Vector3(0, seg, 0));
            Matrix3 rotUp  = Matrix3.Mul(rotMid, Matrix3.RotX(spUp));
            // BJJPose's FK (ComputeBodyFrames) has one rigid bone here, and every
            // contact — shoulders on the mat, hands on a collar — is solved from
            // it. The bent chain ends a few cm off, so close the gap along the
            // chain: the curve stays, the chest lands where the solver put it.
            Vector3 torsoPos = pelvisPos + pelvisRot.MulV(new Vector3(0, BJJPose.PelvisToTorso, 0));
            Vector3 spineGap = torsoPos - (midSpine + rotUp.MulV(new Vector3(0, seg, 0)));
            lowerSpine += spineGap * (1f / 3f);
            midSpine   += spineGap * (2f / 3f);
            // Chest frame = the upper-spine tip + the torso yaw/roll (its pitch is
            // already baked into rotUp). Identical to the old single-bone torso.
            Matrix3 torsoRot = Matrix3.Mul(rotUp, Matrix3.Mul(Matrix3.RotY(p.TorsoYaw), Matrix3.RotZ(p.TorsoRoll)));

            // Breath: chest swells, shoulders rise and abduct (scapular spread).
            // Tier-9 adds a sin(breathPhase) shoulder bob whose amplitude shrinks
            // as the grip tightens (a braced, high-intensity exchange breathes
            // shallow). _gripTension = this body's strongest grip channel.
            _gripTension = Mathf.Clamp01(Mathf.Max(p.ArmL.Grip, p.ArmR.Grip));
            float shoulderBreath = ShoulderBreathOffset(_breathPhase, _gripTension);
            float breath01 = target.Breath * 0.5f + 0.5f;
            float shoulderY = BJJPose.ShoulderY + breath01 * 0.012f + shoulderBreath;
            float shoulderXMul = 1f + breath01 * 0.06f; // scapula abduction

            Vector3 neckPos = torsoPos + torsoRot.MulV(new Vector3(0, BJJPose.HeadY, 0));
            Matrix3 headRot = Matrix3.Mul(torsoRot, Matrix3.EulerXYZ(p.HeadPitch, p.HeadYaw, 0f));
            Vector3 headPos = neckPos + headRot.MulV(new Vector3(0, BJJPose.HeadCenterY, 0));

            var rp = new RenderPose
            {
                Pelvis = pelvisPos, LowerSpine = lowerSpine, MidSpine = midSpine,
                Chest = torsoPos, Head = headPos, NeckPivot = neckPos,
                TorsoRot = torsoRot, PelvisRot = pelvisRot, HeadRot = headRot, Breath01 = breath01,
                GripL = p.ArmL.Grip, GripR = p.ArmR.Grip,
                HeadPitch = p.HeadPitch, HeadYaw = p.HeadYaw,
            };
            ArmFK(p.ArmL, -1f, torsoPos, torsoRot, shoulderY, shoulderXMul,
                  out rp.ShoulderL, out rp.ElbowL, out rp.HandL, out rp.ArmRotL, out rp.HandRotL);
            ArmFK(p.ArmR,  1f, torsoPos, torsoRot, shoulderY, shoulderXMul,
                  out rp.ShoulderR, out rp.ElbowR, out rp.HandR, out rp.ArmRotR, out rp.HandRotR);
            LegFK(p.LegL, -1f, pelvisPos, pelvisRot, out rp.HipL, out rp.KneeL, out rp.AnkleL, out rp.ToeL,
                  out rp.LegRotL, out rp.ShinRotL, out rp.FootRotL);
            LegFK(p.LegR,  1f, pelvisPos, pelvisRot, out rp.HipR, out rp.KneeR, out rp.AnkleR, out rp.ToeR,
                  out rp.LegRotR, out rp.ShinRotR, out rp.FootRotR);

            // Tier-10 effort micro-tremors: once this body's grip is firm, a fine
            // ~13.5 Hz shudder rides the extremities (wrists + ankles), applied
            // asymmetrically L/R so it never reads as a clean global wobble.
            float tremor = EffortMicroTremor(_tremorPhase, _gripTension);
            if (tremor != 0f)
            {
                Vector3 tv = new Vector3(tremor * 0.7f, tremor * 0.3f, tremor * 0.5f);
                rp.HandL  += tv;
                rp.HandR  += tv * -1.1f;
                rp.AnkleL += tv * 0.5f;
                rp.AnkleR += tv * -0.5f;
            }
            return rp;
        }

        // Kick the body-wave impulses into the secondary layer as each 50 ms
        // segment trigger is crossed (pelvis → torso → shoulders → hands).
        private static void FireRipple(SecondaryLayer sec, Anim anim, float nowMs)
        {
            if (anim.RippleStartMs < 0f) return;
            float elapsed = nowMs - anim.RippleStartMs;
            float prev = anim.RipplePrevMs < 0f ? -2f : anim.RipplePrevMs;
            if (BJJPose.RippleFired(prev, elapsed, 0, RippleStepMs)) sec.Kick(SecondaryLayer.Group.Pelvis,    6f);
            if (BJJPose.RippleFired(prev, elapsed, 1, RippleStepMs)) sec.Kick(SecondaryLayer.Group.Torso,     5f);
            if (BJJPose.RippleFired(prev, elapsed, 2, RippleStepMs)) sec.Kick(SecondaryLayer.Group.Shoulders, 7f);
            if (BJJPose.RippleFired(prev, elapsed, 3, RippleStepMs)) sec.Kick(SecondaryLayer.Group.Hands,     9f);
            anim.RipplePrevMs = elapsed;
            if (elapsed > 4 * RippleStepMs + 200f) { anim.RippleStartMs = -1f; anim.RipplePrevMs = -1f; }
        }

        // Safety net only: BJJPose grounds every pose itself (knees, shins and
        // shoulders are authored onto the mat), so this lifts nothing unless a
        // spring overshoot pushes a joint through the floor. Toe tips are not
        // counted — a kneeling foot is drawn pointing into the mat, and lifting
        // for it floats the knees. The body is never moved sideways here: the
        // hands are solved onto the opponent and would come off.
        private void GroundRest(ref RenderPose rp)
        {
            float lift = BJJPose.GroundRestOffsetY(0f,
                rp.AnkleL.y, rp.AnkleR.y, rp.KneeL.y, rp.KneeR.y, rp.HandL.y, rp.HandR.y);
            if (lift > 0f) Shift(ref rp, new Vector3(0f, lift, 0f));
        }

        private static void Shift(ref RenderPose rp, Vector3 d)
        {
            rp.Pelvis += d; rp.LowerSpine += d; rp.MidSpine += d; rp.Chest += d; rp.Head += d; rp.NeckPivot += d;
            rp.ShoulderL += d; rp.ShoulderR += d; rp.ElbowL += d; rp.ElbowR += d;
            rp.HandL += d; rp.HandR += d;
            rp.HipL += d; rp.HipR += d; rp.KneeL += d; rp.KneeR += d;
            rp.AnkleL += d; rp.AnkleR += d; rp.ToeL += d; rp.ToeR += d;
        }

        // Aim the face indicator at a world target (blend 0.6, ±60° yaw).
        private void AimGaze(ref RenderPose rp, Vector3 target)
        {
            BJJPose.GazeTo(rp.NeckPivot, rp.TorsoRot, target,
                rp.HeadPitch, rp.HeadYaw, 0.6f, 1.0472f, -0.6f, 1.1f,
                out float pitch, out float yaw);
            // Face = torsoRot · Rx(pitch) · Ry(yaw) · ẑ.
            Matrix3 faceRot = Matrix3.Mul(rp.TorsoRot, Matrix3.EulerXYZ(pitch, yaw, 0f));
            rp.GazeNose = rp.Head + faceRot.MulV(new Vector3(0, 0, jointRadius * 1.6f));
        }

        private static void ArmFK(ArmPose arm, float side, Vector3 torsoPos, Matrix3 torsoRot,
                                  float shoulderY, float shoulderXMul,
                                  out Vector3 shoulder, out Vector3 elbow, out Vector3 hand,
                                  out Matrix3 armRot, out Matrix3 handRot)
        {
            shoulder = torsoPos + torsoRot.MulV(new Vector3(BJJPose.ShoulderX * shoulderXMul * side, shoulderY, 0));
            armRot = Matrix3.Mul(torsoRot,
                Matrix3.EulerYXZ(arm.ShoulderPitch, arm.ShoulderYaw * side, arm.ShoulderRoll * side));
            elbow = shoulder + armRot.MulV(new Vector3(0, -BJJPose.UpperArm, 0));
            Matrix3 foreRot = Matrix3.Mul(armRot, Matrix3.RotX(-arm.ElbowBend));
            hand = elbow + foreRot.MulV(new Vector3(0, -BJJPose.ForeArm, 0));
            handRot = foreRot; // forearm frame: -y points down the hand, +z palm-forward
        }

        private static void LegFK(LegPose leg, float side, Vector3 pelvisPos, Matrix3 pelvisRot,
                                  out Vector3 hip, out Vector3 knee, out Vector3 ankle, out Vector3 toe,
                                  out Matrix3 legRot, out Matrix3 shinRot, out Matrix3 footRot)
        {
            hip = pelvisPos + pelvisRot.MulV(new Vector3(BJJPose.HipX * side, BJJPose.HipY, 0));
            legRot = Matrix3.Mul(pelvisRot,
                Matrix3.EulerYXZ(leg.HipPitch, leg.HipYaw * side, leg.HipRoll * side));
            knee = hip + legRot.MulV(new Vector3(0, -BJJPose.Thigh, 0));
            shinRot = Matrix3.Mul(legRot, Matrix3.RotX(leg.KneeBend));
            ankle = knee + shinRot.MulV(new Vector3(0, -BJJPose.Shin, 0));
            footRot = Matrix3.Mul(shinRot, Matrix3.RotX(leg.Ankle));
            toe = ankle + footRot.MulV(new Vector3(0, 0, 0.12f));
        }

        // ─────────────────────────────────────────────────────────────────────
        // Place primitives from a computed RenderPose
        // ─────────────────────────────────────────────────────────────────────

        private void Place(Skeleton sk, RenderPose rp)
        {
            sk.Pelvis.position = rp.Pelvis;
            sk.LowerSpine.position = rp.LowerSpine;
            sk.MidSpine.position   = rp.MidSpine;
            sk.Chest.position  = rp.Chest;
            sk.Head.position   = rp.Head;
            sk.ShoulderL.position = rp.ShoulderL; sk.ShoulderR.position = rp.ShoulderR;
            sk.ElbowL.position = rp.ElbowL;       sk.ElbowR.position = rp.ElbowR;
            sk.HandL.position  = rp.HandL;        sk.HandR.position  = rp.HandR;
            sk.HipL.position   = rp.HipL;         sk.HipR.position   = rp.HipR;
            sk.KneeL.position  = rp.KneeL;        sk.KneeR.position  = rp.KneeR;
            sk.AnkleL.position = rp.AnkleL;       sk.AnkleR.position = rp.AnkleR;
            sk.Nose.position   = rp.GazeNose;

            // Grip → hand swell (open palm splayed, fist compact). blockman.ts.
            sk.HandL.localScale = HandScale(rp.GripL);
            sk.HandR.localScale = HandScale(rp.GripR);
            // Fingers curl shut with the grip channel (FingerCurl per knuckle).
            PlaceFingers(sk.FingersL, rp.HandL, rp.HandRotL, -1f, rp.GripL);
            PlaceFingers(sk.FingersR, rp.HandR, rp.HandRotR,  1f, rp.GripR);
            // Chest swells with the breath (x +4%, z +6% — matches blockman.ts).
            float d = jointRadius * 2f;
            sk.Chest.localScale = new Vector3(d * (1f + rp.Breath01 * 0.04f), d, d * (1f + rp.Breath01 * 0.06f));

            // Bones. Arm bones thicken with grip (muscle tension).
            float gripMulL = 1f + Mathf.Clamp01(rp.GripL) * 0.5f;
            float gripMulR = 1f + Mathf.Clamp01(rp.GripR) * 0.5f;
            // Three spine segments form the S-curve (lumbar → thoracic → chest).
            Bone(sk.SpineLoBone,  rp.Pelvis,     rp.LowerSpine);
            Bone(sk.SpineMidBone, rp.LowerSpine, rp.MidSpine);
            Bone(sk.SpineUpBone,  rp.MidSpine,   rp.Chest);
            Bone(sk.NeckBone,  rp.Chest,  rp.Head); // full chest→head span
            Bone(sk.ClavLBone, rp.Chest,  rp.ShoulderL);  Bone(sk.ClavRBone, rp.Chest,  rp.ShoulderR);
            Bone(sk.UpArmLBone, rp.ShoulderL, rp.ElbowL, gripMulL); Bone(sk.UpArmRBone, rp.ShoulderR, rp.ElbowR, gripMulR);
            Bone(sk.LoArmLBone, rp.ElbowL, rp.HandL, gripMulL);     Bone(sk.LoArmRBone, rp.ElbowR, rp.HandR, gripMulR);
            Bone(sk.PelvLBone, rp.Pelvis, rp.HipL);   Bone(sk.PelvRBone, rp.Pelvis, rp.HipR);
            Bone(sk.ThighLBone, rp.HipL, rp.KneeL);   Bone(sk.ThighRBone, rp.HipR, rp.KneeR);
            Bone(sk.ShinLBone,  rp.KneeL, rp.AnkleL); Bone(sk.ShinRBone,  rp.KneeR, rp.AnkleR);
            Bone(sk.FootLBone,  rp.AnkleL, rp.ToeL);  Bone(sk.FootRBone,  rp.AnkleR, rp.ToeR);
        }

        private Vector3 HandScale(float grip)
        {
            float g = Mathf.Clamp01(grip);
            float d = jointRadius * 2f;
            return new Vector3(d * (1.55f - g * 0.75f), d * (0.62f + g * 0.33f), d * (1.42f - g * 0.62f));
        }

        // Curl four 3-knuckle fingers off the hand. Each knuckle folds by
        // FingerCurl(grip, joint) about the hand's local x toward the palm, so
        // grip 0 splays the hand open and grip 1 clenches a fist that "bites"
        // into the gi. The hand frame is the forearm frame: -y runs down the
        // hand, +z is palm-forward.
        private void PlaceFingers(FingerRig fingers, Vector3 hand, Matrix3 handRot, float side, float grip)
        {
            const float segLen = 0.020f;
            float[] spread = { -0.6f, -0.2f, 0.2f, 0.6f }; // fan across the palm
            for (int f = 0; f < 4; f++)
            {
                // Mirror the fan for the left/right hand so both splay outward.
                Vector3 knuckle = hand + handRot.MulV(new Vector3(spread[f] * 0.03f * side, -jointRadius * 0.9f, 0f));
                Matrix3 rot = handRot;
                Vector3 p = knuckle;
                for (int j = 0; j < 3; j++)
                {
                    rot = Matrix3.Mul(rot, Matrix3.RotX(-BJJPose.FingerCurl(grip, j)));
                    Vector3 next = p + rot.MulV(new Vector3(0, -segLen, 0));
                    int idx = f * 3 + j;
                    Bone(fingers.Bones[idx], p, next, 0.35f);
                    fingers.Joints[idx].position = next;
                    p = next;
                }
            }
        }

        // Fatigue raises the shudder frequency and trims its amplitude.
        private static float Jitter(float nowMs, float amp, float phase, float fatigue)
        {
            if (amp <= 0f) return 0f;
            float hz = 13f * (1f + fatigue * 0.6f);
            float ampScale = 1f - fatigue * 0.4f;
            return Mathf.Sin((nowMs / 1000f) * 2f * Mathf.PI * hz + phase) * amp * 0.06f * ampScale;
        }

        private void Bone(Transform bone, Vector3 a, Vector3 b, float radiusMul = 1f)
        {
            Vector3 d = b - a;
            float len = d.magnitude;
            bone.position = (a + b) * 0.5f;
            if (len > 1e-5f) bone.rotation = Quaternion.FromToRotation(Vector3.up, d / len);
            // Default cylinder is 2 units tall along Y → scale.y = len / 2.
            float r = boneRadius * 2f * radiusMul;
            bone.localScale = new Vector3(r, Mathf.Max(len * 0.5f, 1e-4f), r);
        }

        // ─────────────────────────────────────────────────────────────────────
        // Rig construction (procedural — no Inspector wiring needed)
        // ─────────────────────────────────────────────────────────────────────

        private void BuildRig()
        {
            var charsExisting = transform.Find("BJJPoseRig_Characters");
            if (charsExisting != null) DestroyImmediate(charsExisting.gameObject);

            var chars = new GameObject("BJJPoseRig_Characters").transform;
            chars.SetParent(transform, false);
            // An edit-mode preview must not be written into the scene file.
            if (!Application.isPlaying) chars.gameObject.hideFlags = HideFlags.DontSave;

            // Bottom = guard player (white jacket / blue pants), Top = passer
            // (blue jacket / white pants). isTop selects the gi split.
            _bottom = BuildSkeleton(chars, "Bottom", isTop: false);
            _top    = BuildSkeleton(chars, "Top",    isTop: true);
        }

        private Skeleton BuildSkeleton(Transform parent, string name, bool isTop)
        {
            var rootGo = new GameObject(name);
            rootGo.transform.SetParent(parent, false);
            var root = rootGo.transform;

            // Per-region gi materials (jacket / pants / belt / skin).
            var torsoMat = GiMaterial(isTop, BonePart.Torso);
            var armMat   = GiMaterial(isTop, BonePart.Arm);
            var legMat   = GiMaterial(isTop, BonePart.Leg);
            var beltMat  = GiMaterial(isTop, BonePart.Belt);
            var headMat  = GiMaterial(isTop, BonePart.Head);
            var noseMat  = MakeMaterial(noseColor);
            var sk = new Skeleton();

            sk.Pelvis    = Joint(root, "Pelvis", beltMat); // belt
            sk.LowerSpine = Joint(root, "LowerSpine", torsoMat, 0.85f);
            sk.MidSpine   = Joint(root, "MidSpine", torsoMat, 0.9f);
            sk.Chest     = Joint(root, "Chest", torsoMat);
            sk.Head      = Joint(root, "Head", headMat, 1.4f); // skin
            sk.Nose      = Joint(root, "Nose", noseMat, 0.5f); // gaze indicator
            sk.ShoulderL = Joint(root, "ShoulderL", armMat);
            sk.ShoulderR = Joint(root, "ShoulderR", armMat);
            sk.ElbowL    = Joint(root, "ElbowL", armMat);
            sk.ElbowR    = Joint(root, "ElbowR", armMat);
            sk.HandL     = Joint(root, "HandL", armMat);
            sk.HandR     = Joint(root, "HandR", armMat);
            sk.HipL      = Joint(root, "HipL", legMat);
            sk.HipR      = Joint(root, "HipR", legMat);
            sk.KneeL     = Joint(root, "KneeL", legMat);
            sk.KneeR     = Joint(root, "KneeR", legMat);
            sk.AnkleL    = Joint(root, "AnkleL", legMat);
            sk.AnkleR    = Joint(root, "AnkleR", legMat);

            sk.SpineLoBone  = Bone(root, "SpineLo", torsoMat);
            sk.SpineMidBone = Bone(root, "SpineMid", torsoMat);
            sk.SpineUpBone  = Bone(root, "SpineUp", torsoMat);
            sk.NeckBone   = Bone(root, "Neck", torsoMat);
            sk.ClavLBone  = Bone(root, "ClavL", armMat);
            sk.ClavRBone  = Bone(root, "ClavR", armMat);
            sk.UpArmLBone = Bone(root, "UpArmL", armMat);
            sk.UpArmRBone = Bone(root, "UpArmR", armMat);
            sk.LoArmLBone = Bone(root, "LoArmL", armMat);
            sk.LoArmRBone = Bone(root, "LoArmR", armMat);
            sk.PelvLBone  = Bone(root, "PelvL", legMat);
            sk.PelvRBone  = Bone(root, "PelvR", legMat);
            sk.ThighLBone = Bone(root, "ThighL", legMat);
            sk.ThighRBone = Bone(root, "ThighR", legMat);
            sk.ShinLBone  = Bone(root, "ShinL", legMat);
            sk.ShinRBone  = Bone(root, "ShinR", legMat);
            sk.FootLBone  = Bone(root, "FootL", legMat);
            sk.FootRBone  = Bone(root, "FootR", legMat);

            sk.FingersL = BuildFingers(root, "FingerL", armMat);
            sk.FingersR = BuildFingers(root, "FingerR", armMat);
            return sk;
        }

        private FingerRig BuildFingers(Transform root, string prefix, Material mat)
        {
            var fr = new FingerRig();
            for (int i = 0; i < 12; i++)
            {
                fr.Joints[i] = Joint(root, $"{prefix}_J{i}", mat, 0.4f);
                fr.Bones[i]  = Bone(root, $"{prefix}_B{i}", mat);
            }
            return fr;
        }

        private Transform Joint(Transform parent, string name, Material mat, float scaleMul = 1f)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localScale = Vector3.one * (jointRadius * 2f * scaleMul);
            StripCollider(go);
            go.GetComponent<Renderer>().sharedMaterial = mat;
            return go.transform;
        }

        private Transform Bone(Transform parent, string name, Material mat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            go.name = name + "Bone";
            go.transform.SetParent(parent, false);
            StripCollider(go);
            go.GetComponent<Renderer>().sharedMaterial = mat;
            return go.transform;
        }

        private static void StripCollider(GameObject go)
        {
            var c = go.GetComponent<Collider>();
            if (c != null) DestroyImmediate(c);
        }

        private static Material MakeMaterial(Color color)
        {
            // Pick the shader that matches the *active* render pipeline so the
            // material never falls back to the magenta error shader: URP/Lit
            // under URP, built-in Standard otherwise.
            var rp = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline
                     ?? UnityEngine.Rendering.GraphicsSettings.defaultRenderPipeline;
            Shader sh = rp != null ? Shader.Find("Universal Render Pipeline/Lit") : null;
            if (sh == null) sh = Shader.Find("Standard");
            if (sh == null) sh = Shader.Find("Universal Render Pipeline/Lit");
            if (sh == null) sh = Shader.Find("Sprites/Default");
            var mat = new Material(sh);
            mat.color = color;
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
            return mat;
        }

        // ─────────────────────────────────────────────────────────────────────
        // Data
        // ─────────────────────────────────────────────────────────────────────

        public struct RenderPose
        {
            public Vector3 Pelvis, LowerSpine, MidSpine, Chest, Head, NeckPivot;
            public Vector3 ShoulderL, ShoulderR, ElbowL, ElbowR, HandL, HandR;
            public Vector3 HipL, HipR, KneeL, KneeR, AnkleL, AnkleR, ToeL, ToeR;
            public Vector3 GazeNose;
            // Bone frames (world). At the zero pose every frame is the body's
            // own: +y up the spine, +z forward; limbs hang along −y.
            public Matrix3 PelvisRot, TorsoRot, HeadRot;
            public Matrix3 ArmRotL, ArmRotR, HandRotL, HandRotR; // HandRot = forearm frame
            public Matrix3 LegRotL, LegRotR, ShinRotL, ShinRotR, FootRotL, FootRotR;
            public float Breath01, GripL, GripR, HeadPitch, HeadYaw;
        }

        private class Skeleton
        {
            public Transform Pelvis, LowerSpine, MidSpine, Chest, Head, Nose;
            public Transform ShoulderL, ShoulderR, ElbowL, ElbowR, HandL, HandR;
            public Transform HipL, HipR, KneeL, KneeR, AnkleL, AnkleR;
            public Transform SpineLoBone, SpineMidBone, SpineUpBone, NeckBone, ClavLBone, ClavRBone;
            public Transform UpArmLBone, UpArmRBone, LoArmLBone, LoArmRBone;
            public Transform PelvLBone, PelvRBone, ThighLBone, ThighRBone;
            public Transform ShinLBone, ShinRBone, FootLBone, FootRBone;
            public FingerRig FingersL, FingersR;
        }

        // 4 fingers × 3 knuckles = 12 joint spheres + 12 thin bones per hand.
        private class FingerRig
        {
            public Transform[] Joints = new Transform[12];
            public Transform[] Bones  = new Transform[12];
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Per-channel damped-spring smoothing. Mirrors blockman.ts stepSpring:
    // semi-implicit Euler, 8 ms substeps, group tuning. One spring per scalar
    // angle of BodyPose; tremor/breath are passed through untouched.
    // ─────────────────────────────────────────────────────────────────────────

    internal sealed class SpringSet
    {
        // Channel layout (must match Step / Build below). Shared with
        // SecondaryLayer, so internal.
        internal const int PvX=0, PvY=1, PvZ=2, PvP=3, PvYw=4, PvR=5;
        internal const int ToP=6, ToY=7, ToR=8, HdP=9, HdY=10;
        internal const int LSp=11, LSr=12, LSy=13, LEb=14, LGr=15;
        internal const int RSp=16, RSr=17, RSy=18, REb=19, RGr=20;
        internal const int LHp=21, LHy=22, LHr=23, LKb=24, LAk=25;
        internal const int RHp=26, RHy=27, RHr=28, RKb=29, RAk=30;
        internal const int N = 31;

        // Tuning groups: arm 5.5/0.65, leg 4.0/0.80, torso 3.0/0.90, pelvis 4.0/1.0.
        static readonly float[] Freq = BuildFreq();
        static readonly float[] Zeta = BuildZeta();

        readonly float[] _x = new float[N];
        readonly float[] _v = new float[N];
        bool _init;
        bool _excite; // one-step flag: under-damp the limbs for a snappy reach

        public void Reset() { _init = false; _excite = false; }

        // Temporarily loosen the arm/leg damping so a freshly committed move
        // whips out and overshoots. Set per frame during the windup window;
        // consumed (and cleared) by the next Step.
        public void ExciteLimbs() => _excite = true;

        public BodyPose Step(BodyPose t, float dt) => Step(t, dt, 1f);

        // freqScale (Tier 10) multiplies every channel's frequency — a firm grip
        // braces the whole body by stiffening all springs (>1 = snappier).
        public BodyPose Step(BodyPose t, float dt, float freqScale)
        {
            float[] tgt = Flatten(t);
            if (!_init)
            {
                for (int i = 0; i < N; i++) { _x[i] = tgt[i]; _v[i] = 0f; }
                _init = true;
            }
            else
            {
                for (int i = 0; i < N; i++)
                {
                    // While excited, the limbs (arms LSp..RGr, legs LHp..RAk)
                    // drop to 0.6× zeta for a visible overshoot; the spine and
                    // pelvis keep their stable tuning.
                    float zeta = (_excite && i >= LSp) ? Zeta[i] * 0.6f : Zeta[i];
                    float target = IsLimbAngle(i) ? NearestEquivalent(tgt[i], _x[i]) : tgt[i];
                    StepSpring(i, target, dt, Freq[i] * freqScale, zeta);
                }
            }
            _excite = false;
            return Rebuild(t);
        }

        // Shoulder and hip angles come out of IK as atan2 values, which flip
        // between ±π for near-identical limbs. Chase the equivalent nearest to
        // where the spring already is, so a flip in the numbers never becomes a
        // full swing of the limb (blockman.ts driveAngle). Pelvis and torso
        // angles are authored past ±π on purpose and are left alone.
        internal static bool IsLimbAngle(int i) =>
            (i >= LSp && i <= LSy) || (i >= RSp && i <= RSy) ||
            (i >= LHp && i <= LHr) || (i >= RHp && i <= RHr);

        internal static float NearestEquivalent(float target, float current)
        {
            const float TwoPi = 2f * Mathf.PI;
            return target + Mathf.Round((current - target) / TwoPi) * TwoPi;
        }

        void StepSpring(int i, float target, float dtS, float freqHz, float zeta)
        {
            BJJPose.IntegrateSpring(ref _x[i], ref _v[i], target, freqHz, zeta, dtS);
        }

        internal static float[] Flatten(BodyPose p)
        {
            var a = new float[N];
            a[PvX]=p.PelvisX; a[PvY]=p.PelvisY; a[PvZ]=p.PelvisZ;
            a[PvP]=p.PelvisPitch; a[PvYw]=p.PelvisYaw; a[PvR]=p.PelvisRoll;
            a[ToP]=p.TorsoPitch; a[ToY]=p.TorsoYaw; a[ToR]=p.TorsoRoll;
            a[HdP]=p.HeadPitch; a[HdY]=p.HeadYaw;
            a[LSp]=p.ArmL.ShoulderPitch; a[LSr]=p.ArmL.ShoulderRoll; a[LSy]=p.ArmL.ShoulderYaw; a[LEb]=p.ArmL.ElbowBend; a[LGr]=p.ArmL.Grip;
            a[RSp]=p.ArmR.ShoulderPitch; a[RSr]=p.ArmR.ShoulderRoll; a[RSy]=p.ArmR.ShoulderYaw; a[REb]=p.ArmR.ElbowBend; a[RGr]=p.ArmR.Grip;
            a[LHp]=p.LegL.HipPitch; a[LHy]=p.LegL.HipYaw; a[LHr]=p.LegL.HipRoll; a[LKb]=p.LegL.KneeBend; a[LAk]=p.LegL.Ankle;
            a[RHp]=p.LegR.HipPitch; a[RHy]=p.LegR.HipYaw; a[RHr]=p.LegR.HipRoll; a[RKb]=p.LegR.KneeBend; a[RAk]=p.LegR.Ankle;
            return a;
        }

        // Rebuild a BodyPose from the smoothed channels, carrying through the
        // un-sprung fields (Breath, Tremor) from the live target.
        BodyPose Rebuild(BodyPose t) => Rebuild(_x, t);

        internal static BodyPose Rebuild(float[] x, BodyPose t)
        {
            return new BodyPose
            {
                PelvisX=x[PvX], PelvisY=x[PvY], PelvisZ=x[PvZ],
                PelvisPitch=x[PvP], PelvisYaw=x[PvYw], PelvisRoll=x[PvR],
                TorsoPitch=x[ToP], TorsoYaw=x[ToY], TorsoRoll=x[ToR],
                TorsoTremor=t.TorsoTremor,
                HeadPitch=x[HdP], HeadYaw=x[HdY],
                Breath=t.Breath,
                ArmL = new ArmPose { ShoulderPitch=x[LSp], ShoulderRoll=x[LSr], ShoulderYaw=x[LSy], ElbowBend=x[LEb], Tremor=t.ArmL.Tremor, Grip=x[LGr] },
                ArmR = new ArmPose { ShoulderPitch=x[RSp], ShoulderRoll=x[RSr], ShoulderYaw=x[RSy], ElbowBend=x[REb], Tremor=t.ArmR.Tremor, Grip=x[RGr] },
                LegL = new LegPose { HipPitch=x[LHp], HipYaw=x[LHy], HipRoll=x[LHr], KneeBend=x[LKb], Ankle=x[LAk] },
                LegR = new LegPose { HipPitch=x[RHp], HipYaw=x[RHy], HipRoll=x[RHr], KneeBend=x[RKb], Ankle=x[RAk] },
            };
        }

        static float[] BuildFreq()
        {
            var f = new float[N];
            for (int i = PvX; i <= PvR; i++) f[i] = 4.0f;   // pelvis
            for (int i = ToP; i <= HdY; i++) f[i] = 3.0f;   // torso + head
            for (int i = LSp; i <= RGr; i++) f[i] = 5.5f;   // arms
            for (int i = LHp; i <= RAk; i++) f[i] = 4.0f;   // legs
            return f;
        }

        static float[] BuildZeta()
        {
            var z = new float[N];
            for (int i = PvX; i <= PvR; i++) z[i] = 1.0f;   // pelvis
            for (int i = ToP; i <= HdY; i++) z[i] = 0.90f;  // torso + head
            for (int i = LSp; i <= RGr; i++) z[i] = 0.65f;  // arms
            for (int i = LHp; i <= RAk; i++) z[i] = 0.80f;  // legs
            return z;
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Secondary motion (Tier 8): a lighter, under-damped (8 Hz / ζ0.4) oscillator
    // that chases the already-smoothed primary pose. The render value is a blend
    // primary + (secondary − primary)·lag, so heavy parts (pelvis / torso) trail
    // and follow through while light limbs barely lag. Body-wave impulses
    // (Kick) inject velocity here so an impact ripples out and decays naturally.
    // Reuses SpringSet's channel layout / Flatten / Rebuild.
    // ─────────────────────────────────────────────────────────────────────────

    internal sealed class SecondaryLayer
    {
        public enum Group { Pelvis, Torso, Shoulders, Hands }

        const float Freq = 8f;
        const float Zeta = 0.4f;

        static readonly float[] Lag = BuildLag();

        readonly float[] _x = new float[SpringSet.N];
        readonly float[] _v = new float[SpringSet.N];
        bool _init;

        public void Reset()
        {
            _init = false;
            for (int i = 0; i < _v.Length; i++) _v[i] = 0f;
        }

        // Kick velocity into a body region — the impact ripple's per-segment
        // impulse. No-op before the first Step (the channel has no state yet).
        public void Kick(Group g, float dv)
        {
            if (!_init) return;
            switch (g)
            {
                case Group.Pelvis:    _v[SpringSet.PvP] += dv; _v[SpringSet.PvZ] += dv * 0.4f; break;
                case Group.Torso:     _v[SpringSet.ToP] += dv; break;
                case Group.Shoulders: _v[SpringSet.LSp] += dv; _v[SpringSet.RSp] += dv; break;
                case Group.Hands:     _v[SpringSet.LEb] += dv; _v[SpringSet.REb] += dv; break;
            }
        }

        public BodyPose Step(BodyPose primary, float dt)
        {
            float[] tgt = SpringSet.Flatten(primary);
            if (!_init)
            {
                for (int i = 0; i < tgt.Length; i++) { _x[i] = tgt[i]; _v[i] = 0f; }
                _init = true;
                return primary; // no lag on the first settled frame
            }
            var blended = new float[tgt.Length];
            for (int i = 0; i < tgt.Length; i++)
            {
                BJJPose.IntegrateSpring(ref _x[i], ref _v[i], tgt[i], Freq, Zeta, dt);
                blended[i] = tgt[i] + (_x[i] - tgt[i]) * Lag[i];
            }
            return SpringSet.Rebuild(blended, primary);
        }

        static float[] BuildLag()
        {
            var l = new float[SpringSet.N];
            for (int i = SpringSet.PvX; i <= SpringSet.PvR; i++) l[i] = 0.45f; // pelvis — heavy, trails
            for (int i = SpringSet.ToP; i <= SpringSet.HdY; i++) l[i] = 0.50f; // torso/head — heaviest
            for (int i = SpringSet.LSp; i <= SpringSet.RGr; i++) l[i] = 0.28f; // arms — light, snappy
            for (int i = SpringSet.LHp; i <= SpringSet.RAk; i++) l[i] = 0.32f; // legs
            return l;
        }
    }
}
