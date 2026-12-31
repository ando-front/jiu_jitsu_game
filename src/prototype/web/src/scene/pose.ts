// PURE — procedural pose synthesis for the Stage 1 blockman rigs.
//
// Maps the sim's FSM states (hand / foot / posture break / stamina) plus the
// live Layer-B intent onto joint-angle targets for an articulated rig:
//
//   - Bottom player: supine closed guard — torso curled toward the opponent,
//     legs wrapped (LOCKED) or framing (UNLOCKED), arms reaching for grip
//     zones overhead.
//   - Top player: kneeling combat base — posture break crumples the torso,
//     hands post toward base zones, fatigue rounds the shoulders.
//
// All outputs are *targets*; the platform rig (blockman.ts) smooths them with
// damped springs so motion stays continuous when FSM states snap. Periodic
// motion (breathing, lock-up effort wobble) is synthesised here from `nowMs`
// — the sim's game clock — so slow-mo judgment windows slow the body too.
// Tremor amplitudes are returned separately because high-frequency jitter
// must be added *after* spring smoothing or the spring filters it out.
//
// Conventions (mirrored by blockman.ts):
//   - pitch  rotX. Limbs hang along −y, so *negative* shoulder/hip pitch
//     swings them toward the chest front; torso and head extend along +y,
//     so *positive* torso/head pitch curls them toward the chest front.
//   - roll   rotZ, positive = limb swings out from the body (rig applies the
//     side mirror).
//   - yaw    rotY, positive = outward (rig mirrors).
//   - elbowBend / kneeBend ≥ 0, positive = joint folds.
//   - pelvis offsets are world-axis metres relative to the rig's base spot.

import type { GripZone } from "../input/intent.js";
import type { Technique } from "../state/judgment_window.js";
import type { CounterTechnique } from "../state/counter_window.js";

export type ArmPose = Readonly<{
  shoulderPitch: number;
  shoulderRoll: number;
  shoulderYaw: number;
  elbowBend: number;
  // 0..1 post-smoothing jitter amplitude (grip strain, effort).
  tremor: number;
  // 0 = open splayed hand, 1 = clenched fist. Omitted ≈ relaxed (0.25).
  grip?: number;
}>;

export type LegPose = Readonly<{
  hipPitch: number;
  hipYaw: number;
  hipRoll: number;
  kneeBend: number;
  // Ankle flex: + = plantarflexed (toes point, hooking behind the back),
  // − = dorsiflexed (ball of the foot framing on the hip). Omitted ≈ 0.
  ankle?: number;
}>;

export type BodyPose = Readonly<{
  pelvisX: number;
  pelvisY: number;
  pelvisZ: number;
  pelvisPitch: number;
  pelvisYaw: number;
  pelvisRoll: number;
  torsoPitch: number;
  torsoYaw: number;
  torsoRoll: number;
  torsoTremor: number;
  headPitch: number;
  headYaw: number;
  // Raw −1..1 breathing oscillator; rig maps it to chest scale. Kept out of
  // the spring path so the rhythm survives smoothing untouched.
  breath: number;
  armL: ArmPose;
  armR: ArmPose;
  legL: LegPose;
  legR: LegPose;
}>;

// sinceMs = time spent in the current state; omitted means "long settled".
export type LimbSnapshot = Readonly<{ state: string; target: string | null; sinceMs?: number }>;

export type BottomPoseInput = Readonly<{
  nowMs: number;
  stamina: number; // 0..1
  guard: "CLOSED" | "OPEN" | "SIDE_CONTROL";
  leftHand: LimbSnapshot;
  rightHand: LimbSnapshot;
  leftFootState: string;
  rightFootState: string;
  hipAngle: number;   // Layer B hip_angle_target (radians)
  hipPush: number;    // [-1, 1]
  hipLateral: number; // [-1, 1]
  gripStrengthL: number; // [0, 1]
  gripStrengthR: number;
  // Judgment window OPEN/OPENING — the attacker coils, loading the hips.
  windowOpen: boolean;
  // Leading judgment-window candidate (or null). When the window is open,
  // the attacker loads the *specific* entry for this technique — hips climb
  // for a triangle, turn out for an omoplata, sit up for a hip bump, etc.
  windowTechnique?: Technique | null;
}>;

export type TopPoseInput = Readonly<{
  nowMs: number;
  stamina: number;
  leftHand: LimbSnapshot;
  rightHand: LimbSnapshot;
  postureBreakX: number; // [-1, 1]
  postureBreakY: number;
  weightForward: number; // [-1, 1] defender hip intent
  weightLateral: number;
  armExtractedL: boolean;
  armExtractedR: boolean;
  // ms since the pass attempt started, or null when idle. Drives the
  // forward passing pressure (lead knee up, torso low).
  passElapsedMs: number | null;
  // ms since each hand's grip-cut attempt started, or null. Drives the
  // windup → strike → recover chop on that arm.
  cutElapsedLMs: number | null;
  cutElapsedRMs: number | null;
  // Counter window OPEN/OPENING — the defender braces upright.
  counterWindowOpen: boolean;
}>;

// -----------------------------------------------------------------------------
// Reach tables — where each grip / base zone sits relative to the reaching
// character. Values are shoulder targets at the moment of CONTACT; REACHING
// extends the elbow further, GRIPPED flexes it back in (pulling).

type ReachTarget = Readonly<{ pitch: number; roll: number; yaw: number; elbow: number }>;

// Attacker (supine, flat on the back — pitches are 0.60 steeper than when
// they were authored against the old chest-up base). Pitch −θ tilts the arm from "along the body toward the
// opponent" (θ→0) up toward "straight off the chest" (θ→π/2); the kneeling
// opponent's grips live in between, higher zones = steeper.
const ATTACK_ZONE_REACH: Readonly<Record<string, ReachTarget>> = Object.freeze({
  COLLAR_L:      { pitch: -1.45, roll: 0.10, yaw: -0.20, elbow: 0.50 },
  COLLAR_R:      { pitch: -1.45, roll: 0.10, yaw: -0.20, elbow: 0.50 },
  SLEEVE_L:      { pitch: -1.25, roll: 0.12, yaw:  0.10, elbow: 0.55 },
  SLEEVE_R:      { pitch: -1.25, roll: 0.12, yaw:  0.10, elbow: 0.55 },
  WRIST_L:       { pitch: -1.20, roll: 0.35, yaw:  0.15, elbow: 0.40 },
  WRIST_R:       { pitch: -1.20, roll: 0.35, yaw:  0.15, elbow: 0.40 },
  BELT:          { pitch: -1.00, roll: 0.05, yaw: -0.25, elbow: 0.60 },
  POSTURE_BREAK: { pitch: -1.55, roll: 0.05, yaw: -0.10, elbow: 0.85 },
});

// Defender (kneeling): the attacker is *below*, so posting pitches are
// shallow (arm angled down-forward); BICEP targets the attacker's raised
// arms and sits higher.
const DEFENSE_ZONE_REACH: Readonly<Record<string, ReachTarget>> = Object.freeze({
  CHEST:   { pitch: -0.75, roll: 0.10, yaw: -0.10, elbow: 0.30 },
  HIP:     { pitch: -0.45, roll: 0.12, yaw:  0.00, elbow: 0.35 },
  KNEE_L:  { pitch: -0.50, roll: 0.25, yaw:  0.30, elbow: 0.35 },
  KNEE_R:  { pitch: -0.50, roll: 0.25, yaw:  0.30, elbow: 0.35 },
  BICEP_L: { pitch: -1.00, roll: 0.15, yaw: -0.05, elbow: 0.35 },
  BICEP_R: { pitch: -1.00, roll: 0.15, yaw: -0.05, elbow: 0.35 },
});

// Idle guard frame for the supine attacker: elbows in, hands up like a boxer.
// The upper arms stay low beside the ribs and the elbows fold, so the fists
// sit in front of the chest — a straighter arm points at the ceiling.
const ATTACK_REST: ReachTarget = Object.freeze({ pitch: -0.15, roll: 0.30, yaw: -0.60, elbow: 1.35 });
// Flat on the back (closed guard): elbows by the ribs, forearms up and in,
// hands ready between the two bodies.
const ATTACK_REST_FLAT: ReachTarget = Object.freeze({ pitch: -0.12, roll: 0.30, yaw: -0.60, elbow: 1.40 });
// Defender rest: hands posted down onto the opponent's torso below.
const DEFENSE_REST: ReachTarget = Object.freeze({ pitch: -0.52, roll: 0.10, yaw: -0.12, elbow: 0.12 });
// Arm knocked aside by a parry — flung wide, nearly straight.
const PARRIED_ARM: ReachTarget = Object.freeze({ pitch: -0.75, roll: 0.90, yaw: 0.30, elbow: 0.30 });
// Defender arm dragged across centre line (omoplata / triangle setups).
const EXTRACTED_ARM: ReachTarget = Object.freeze({ pitch: -1.30, roll: 0.05, yaw: -0.60, elbow: 0.50 });

const TWO_PI = Math.PI * 2;

function clamp01(v: number): number {
  return Math.max(0, Math.min(1, v));
}

// Two-octave breathing oscillator in [-1, 1] — a dominant breath rhythm plus
// a slower harmonic, so the depth wanders instead of looping perfectly.
// `phase` lets the two bodies breathe out of sync.
function breathOscillator(nowMs: number, hz: number, phase = 0): number {
  const t = nowMs / 1000;
  return 0.82 * Math.sin(t * TWO_PI * hz + phase) +
    0.18 * Math.sin(t * TWO_PI * hz * 0.5 + phase * 1.7);
}

// Idle micro-sway: three incommensurate sines so the re-balancing never
// repeats on a short loop. `phaseSet` 0 = bottom-flavoured, 1 = top-flavoured.
function idleSway(nowMs: number, fatigue: number, phaseSet: number): number {
  const t = nowMs / 1000;
  const amp = 1 + fatigue * 1.2;
  const p = phaseSet === 0 ? [1.3, 0.0, 5.5] : [3.1, 0.7, 2.3];
  return (
    Math.sin(t * TWO_PI * 0.31 + p[0]!) * 0.5 +
    Math.sin(t * TWO_PI * 0.47 + p[1]!) * 0.32 +
    Math.sin(t * TWO_PI * 0.17 + p[2]!) * 0.18
  ) * amp;
}

function idleSway2(nowMs: number, fatigue: number, phaseSet: number): number {
  const t = nowMs / 1000;
  const amp = 1 + fatigue * 1.2;
  const base = phaseSet === 0 ? 4.0 : 1.9;
  return (
    Math.sin(t * TWO_PI * 0.23 + base) * 0.7 +
    Math.sin(t * TWO_PI * 0.13 + base * 0.6) * 0.3
  ) * amp;
}

function handBusyState(h: LimbSnapshot): boolean {
  return h.state === "REACHING" || h.state === "CONTACT" || h.state === "GRIPPED";
}

// Deterministic [0,1) hash — same action-start time always yields the same
// "style", but different occurrences differ. Cheap fract(sin) noise.
function hash01(x: number): number {
  const s = Math.sin(x * 0.0173 + 1.0) * 43758.5453;
  return s - Math.floor(s);
}

function armPoseFrom(
  hand: LimbSnapshot,
  table: Readonly<Record<string, ReachTarget>>,
  rest: ReachTarget,
  gripStrength: number,
  nowMs: number,
): ArmPose {
  const zone = hand.target !== null ? table[hand.target] : undefined;
  const reach = zone ?? rest;
  const sinceMs = hand.sinceMs ?? 1000;
  // Per-action style seed, stable for this state instance. Two unit-centred
  // variations in [-1, 1] so each reach/grip looks a little different.
  const startMs = nowMs - sinceMs;
  const styleA = hash01(startMs) * 2 - 1;
  const styleB = hash01(startMs + 137) * 2 - 1;
  switch (hand.state) {
    case "REACHING": {
      // Anticipation: the first beat of a reach pulls *back* (elbow coils,
      // shoulder loads past the rest frame); the spring then whips the arm
      // out to the extended lunge target. Windup length varies per attempt.
      const windupMs = 110 + styleA * 25; // 85–135 ms
      if (sinceMs < windupMs) {
        return {
          shoulderPitch: rest.pitch + 0.20,
          shoulderRoll: rest.roll + 0.10,
          shoulderYaw: rest.yaw,
          elbowBend: rest.elbow + 0.18,
          tremor: 0,
          grip: 0.1, // hand opens, anticipating the grab
        };
      }
      // Arm shoots out: elbow extends past the contact pose for a visible
      // lunge. Roll/yaw/extension jitter so no two reaches trace one line.
      return {
        shoulderPitch: reach.pitch + styleB * 0.05,
        shoulderRoll: reach.roll + styleA * 0.08,
        shoulderYaw: reach.yaw + styleB * 0.10,
        elbowBend: reach.elbow * (0.45 + styleA * 0.12),
        tremor: 0,
        grip: 0.0, // splayed open, ready to clamp
      };
    }
    case "CONTACT":
      return {
        shoulderPitch: reach.pitch,
        shoulderRoll: reach.roll + styleA * 0.05,
        shoulderYaw: reach.yaw + styleB * 0.06,
        elbowBend: reach.elbow,
        tremor: 0.15,
        grip: 0.55, // fingers wrapping
      };
    case "GRIPPED": {
      // Pulling on the grip: elbow flexes in, strain tremor scales with
      // squeeze. A slow re-grip "pump" keeps the held grip alive — the
      // constant micro-adjustment of fighting for the pull. Phase + rate
      // vary per grip instance.
      const pumpHz = 0.7 + (styleB * 0.5 + 0.5) * 0.6; // 0.7–1.3 Hz
      const pump = Math.sin((nowMs / 1000) * TWO_PI * pumpHz + styleA * Math.PI);
      return {
        shoulderPitch: reach.pitch + 0.10,
        shoulderRoll: reach.roll,
        shoulderYaw: reach.yaw,
        elbowBend: reach.elbow + 0.35 + pump * 0.07,
        tremor: 0.25 + clamp01(gripStrength) * 0.45,
        grip: 0.85 + clamp01(gripStrength) * 0.15, // clenched fist
      };
    }
    case "PARRIED":
      return {
        shoulderPitch: PARRIED_ARM.pitch,
        shoulderRoll: PARRIED_ARM.roll,
        shoulderYaw: PARRIED_ARM.yaw,
        elbowBend: PARRIED_ARM.elbow,
        tremor: 0,
        grip: 0.1, // knocked open
      };
    default: // IDLE / RETRACT → back to the rest frame.
      return {
        shoulderPitch: rest.pitch,
        shoulderRoll: rest.roll,
        shoulderYaw: rest.yaw,
        elbowBend: rest.elbow,
        tremor: 0,
        grip: 0.3, // relaxed
      };
  }
}

// -----------------------------------------------------------------------------
// Leg solver. Guard legs are authored as *direction pairs* in the supine
// body frame — where the thigh points (hip → knee) and where the shin points
// (knee → ankle) — and converted analytically into hip Euler angles (YXZ
// order, matching the rig's hip groups) plus a knee bend. This is what lets
// the closed guard genuinely wrap: the hip yaw rotates the knee's fold plane
// so the shin sweeps *around* the opponent's flank instead of folding flat.
//
// Body frame (right leg; the rig mirrors the left): +x = body right,
// +y = toward the head, +z = chest front. The opponent sits toward −y and
// "up off the mat" is +z.

type V3 = readonly [number, number, number];

function v3norm(v: V3): V3 {
  const len = Math.hypot(v[0], v[1], v[2]);
  return len < 1e-9 ? [0, -1, 0] : [v[0] / len, v[1] / len, v[2] / len];
}

function v3cross(a: V3, b: V3): V3 {
  return [
    a[1] * b[2] - a[2] * b[1],
    a[2] * b[0] - a[0] * b[2],
    a[0] * b[1] - a[1] * b[0],
  ];
}

function v3dot(a: V3, b: V3): number {
  return a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
}

function v3lerp(a: V3, b: V3, t: number): V3 {
  return [
    a[0] + (b[0] - a[0]) * t,
    a[1] + (b[1] - a[1]) * t,
    a[2] + (b[2] - a[2]) * t,
  ];
}

const clampUnit = (v: number): number => Math.max(-1, Math.min(1, v));

// Exported for tests: given thigh direction d1 and shin direction d2 (body
// frame, right leg), produce hip YXZ Euler angles + knee bend such that the
// rig's thigh aligns with d1 and the knee fold lands the shin on d2.
export function solveLeg(d1raw: V3, d2raw: V3): LegPose {
  const d1 = v3norm(d1raw);
  const d2 = v3norm(d2raw);
  // Knee bend axis: rotating d1 toward d2 about +x_local must be a positive
  // bend, so the local x axis maps onto normalize(d1 × d2).
  const crossed = v3cross(d1, d2);
  const crossLen = Math.hypot(crossed[0], crossed[1], crossed[2]);
  let xAxis: V3;
  if (crossLen < 1e-5) {
    // Straight (or fully folded) knee — any perpendicular works; pick one
    // orthogonal to d1 biased toward the body's lateral axis.
    const fallback = v3cross(d1, [0, 0, 1] as const);
    const fbLen = Math.hypot(fallback[0], fallback[1], fallback[2]);
    xAxis = fbLen < 1e-5 ? [1, 0, 0] : v3norm(fallback);
  } else {
    xAxis = [crossed[0] / crossLen, crossed[1] / crossLen, crossed[2] / crossLen];
  }
  const yAxis: V3 = [-d1[0], -d1[1], -d1[2]]; // local +y maps to −d1 (limb hangs along −y)
  const zAxis = v3cross(xAxis, yAxis);

  // Decompose the rotation matrix [xAxis yAxis zAxis] in YXZ order — same
  // formulas as THREE.Euler.setFromRotationMatrix("YXZ").
  const m13 = zAxis[0], m23 = zAxis[1], m33 = zAxis[2];
  const m21 = xAxis[1], m22 = yAxis[1];
  const m11 = xAxis[0], m31 = xAxis[2];
  const hipPitch = Math.asin(-clampUnit(m23));
  let hipYaw: number;
  let hipRoll: number;
  if (Math.abs(m23) < 0.9999) {
    hipYaw = Math.atan2(m13, m33);
    hipRoll = Math.atan2(m21, m22);
  } else {
    hipYaw = Math.atan2(-m31, m11);
    hipRoll = 0;
  }
  const kneeBend = Math.acos(clampUnit(v3dot(d1, d2)));
  return { hipPitch, hipYaw, hipRoll, kneeBend };
}

// Forward kinematics, exported for tests: reconstruct the body-frame thigh /
// shin directions a LegPose produces on the rig (right leg).
export function legDirections(pose: LegPose): { thigh: V3; shin: V3 } {
  const rot = (v: V3): V3 => {
    // Rz (roll) → Rx (pitch) → Ry (yaw), i.e. v' = Ry·Rx·Rz·v (YXZ order).
    const [cz, sz] = [Math.cos(pose.hipRoll), Math.sin(pose.hipRoll)];
    const [cx, sx] = [Math.cos(pose.hipPitch), Math.sin(pose.hipPitch)];
    const [cy, sy] = [Math.cos(pose.hipYaw), Math.sin(pose.hipYaw)];
    let [x, y, z] = [v[0] * cz - v[1] * sz, v[0] * sz + v[1] * cz, v[2]];
    [y, z] = [y * cx - z * sx, y * sx + z * cx];
    [x, z] = [x * cy + z * sy, -x * sy + z * cy];
    return [x, y, z];
  };
  const thigh = rot([0, -1, 0]);
  const ck = Math.cos(pose.kneeBend);
  const sk = Math.sin(pose.kneeBend);
  // Knee folds about hip-local +x: (0,−1,0) → (0,−cosθ,−sinθ).
  const shin = rot([0, -ck, -sk]);
  return { thigh, shin };
}

// Direction pairs per foot state (right leg, body frame). The locked wrap
// runs the thigh up the opponent's flank and the shin across behind their
// back, so the ankles cross past the midline; unlocked frames put the foot
// on the opponent's hip; open guard widens the frame.
//
// Grounding (2026-12-27 review): the guard player's shoulders stay on the mat.
// With the legs locked the hips hang from the opponent's waist, so the spine
// slopes *down* from hips to shoulders (pelvis pitched past flat by
// SUPINE_LOCKED_PITCH); unlocked, the hips rest on the mat and the spine is
// nearly level. The direction pairs below were authored against the old
// chest-up base (+0.15), so `rebaseDir` rotates them about the body x axis by
// the pitch difference — their world direction is unchanged.
const SUPINE_AUTHORED_PITCH = 0.15;
const SUPINE_LOCKED_PITCH = -0.36;
const SUPINE_UNLOCKED_PITCH = -0.05;
function rebaseDir(v: V3, newPitch: number): V3 {
  const a = SUPINE_AUTHORED_PITCH - newPitch;
  const c = Math.cos(a);
  const sn = Math.sin(a);
  return [v[0], v[1] * c - v[2] * sn, v[1] * sn + v[2] * c];
}
const lockedDir = (v: V3): V3 => rebaseDir(v, SUPINE_LOCKED_PITCH);
// Locked / unlocked pairs are solved for the grounded base directly (tools/
// pose_probe.ts): locked — knees high on the opponent's flanks, ankles crossing
// behind their back; unlocked — knees flared, soles on the front of their hips.
// Locked pair re-solved 2026-12-29 with tools/contact_report.ts: the old one ran
// the shins through the opponent's waist (13 cm deep); now the thighs lie on the
// flanks, the shins pass behind the back and the ankles meet at the midline.
const LEG_DIR_LOCKED = Object.freeze({
  thigh: [0.36, -0.80, 0.49] as V3,
  shin: [-0.72, -0.52, -0.46] as V3,
});
const LEG_DIR_UNLOCKED = Object.freeze({
  thigh: [0.58, 0.15, 0.80] as V3,
  shin: [-0.70, -0.67, -0.26] as V3,
});
const LEG_DIR_OPEN = Object.freeze({
  thigh: [0.62, -0.65, 0.35] as V3,
  shin: [-0.45, -0.85, -0.2] as V3,
});

// Practitioner corrections from the Pose Lab (docs/design/
// pose_review_workflow_v1.md) are joint-angle deltas on top of a solved pose.
// They are baked in with these helpers so the reviewed numbers stay readable.
type LegNudge = Readonly<{ hipPitch?: number; hipYaw?: number; hipRoll?: number; kneeBend?: number; ankle?: number }>;
function nudgeLeg(leg: LegPose, d: LegNudge): LegPose {
  return {
    hipPitch: leg.hipPitch + (d.hipPitch ?? 0),
    hipYaw: leg.hipYaw + (d.hipYaw ?? 0),
    hipRoll: leg.hipRoll + (d.hipRoll ?? 0),
    kneeBend: Math.max(0, leg.kneeBend + (d.kneeBend ?? 0)),
    ankle: (leg.ankle ?? 0) + (d.ankle ?? 0),
  };
}

// Open guard, reviewed 2026-12-27 ("膝を曲げて相手の胸に当てていない"): the
// left leg is not a second foot-on-hip — its knee folds and the shin comes
// across as a shield on the opponent's chest. The right foot stays on the hip.
const OPEN_GUARD_SHIELD_LEG_L: LegNudge = Object.freeze({ hipPitch: -0.935, hipYaw: -1.373, hipRoll: -0.134, kneeBend: 1.195 });
const OPEN_GUARD_HIP_LEG_R: LegNudge = Object.freeze({ hipYaw: -0.047, hipRoll: -0.116, kneeBend: -0.079 });
// With the shield in, the guard player curls up onto the left side and the
// free left hand reaches long toward the opponent's collar line.
// (0.747 from the review + 0.15, the chest-up base it was tuned on.)
const OPEN_GUARD_TORSO_PITCH = 0.897;
// The shield guard keeps the old chest-up pelvis tilt it was tuned on.
const OPEN_GUARD_PELVIS_PITCH = SUPINE_AUTHORED_PITCH - SUPINE_UNLOCKED_PITCH;
const OPEN_GUARD_TORSO_ROLL = -0.389;
const OPEN_GUARD_REST_ARM_L = Object.freeze({ pitch: -1.032, roll: -0.556, yaw: 0.848, elbow: -0.97, grip: 0.5 });

function bottomLegPose(
  footState: string,
  guard: "CLOSED" | "OPEN" | "SIDE_CONTROL",
  nowMs: number,
  side: "L" | "R",
): LegPose {
  const unlocked = guard === "OPEN" ? LEG_DIR_OPEN : LEG_DIR_UNLOCKED;
  switch (footState) {
    case "LOCKED":
      // Feet hooked behind the back → toes pointed hard (plantarflexed).
      return { ...solveLeg(LEG_DIR_LOCKED.thigh, LEG_DIR_LOCKED.shin), ankle: 0.55 };
    case "LOCKING": {
      // Fighting to close: oscillate between half-closed and nearly-closed
      // so the squeeze effort is visible.
      const mix = 0.6 + Math.sin((nowMs / 1000) * TWO_PI * 3.2) * 0.25;
      return {
        ...solveLeg(
          v3lerp(unlocked.thigh, LEG_DIR_LOCKED.thigh, mix),
          v3lerp(unlocked.shin, LEG_DIR_LOCKED.shin, mix),
        ),
        ankle: 0.2 + mix * 0.3,
      };
    }
    default: { // UNLOCKED — ball of the foot framing on the hip → toes up.
      const framed: LegPose = { ...solveLeg(unlocked.thigh, unlocked.shin), ankle: -0.35 };
      if (guard !== "OPEN") return framed;
      return nudgeLeg(framed, side === "L" ? OPEN_GUARD_SHIELD_LEG_L : OPEN_GUARD_HIP_LEG_R);
    }
  }
}

function lerp(a: number, b: number, t: number): number {
  return a + (b - a) * t;
}

function lerpArm(a: ArmPose, b: ArmPose, t: number): ArmPose {
  return {
    shoulderPitch: lerp(a.shoulderPitch, b.shoulderPitch, t),
    shoulderRoll: lerp(a.shoulderRoll, b.shoulderRoll, t),
    shoulderYaw: lerp(a.shoulderYaw, b.shoulderYaw, t),
    elbowBend: lerp(a.elbowBend, b.elbowBend, t),
    tremor: lerp(a.tremor, b.tremor, t),
    grip: lerp(a.grip ?? 0.25, b.grip ?? 0.25, t),
  };
}

function lerpLeg(a: LegPose, b: LegPose, t: number): LegPose {
  return {
    hipPitch: lerp(a.hipPitch, b.hipPitch, t),
    hipYaw: lerp(a.hipYaw, b.hipYaw, t),
    hipRoll: lerp(a.hipRoll, b.hipRoll, t),
    kneeBend: lerp(a.kneeBend, b.kneeBend, t),
    ankle: lerp(a.ankle ?? 0, b.ankle ?? 0, t),
  };
}

const mkArm = (
  pitch: number,
  roll: number,
  yaw: number,
  elbow: number,
  tremor = 0,
  grip = 0.25,
): ArmPose => ({
  shoulderPitch: pitch,
  shoulderRoll: roll,
  shoulderYaw: yaw,
  elbowBend: elbow,
  tremor,
  grip,
});

// Grip-cut chop (defender, §4.2): raise out, swat across the centre line,
// recover. Timed against CUT_TIMING.attemptMs = 1500.
const CUT_WINDUP = mkArm(-1.25, 0.55, 0.2, 0.5, 0.1);
const CUT_STRIKE = mkArm(-0.5, 0.05, -0.45, 0.2, 0);

function cutChopArm(base: ArmPose, elapsedMs: number): ArmPose {
  if (elapsedMs < 280) return lerpArm(base, CUT_WINDUP, elapsedMs / 280);
  if (elapsedMs < 620) return lerpArm(CUT_WINDUP, CUT_STRIKE, (elapsedMs - 280) / 340);
  return lerpArm(CUT_STRIKE, base, clamp01((elapsedMs - 620) / 880));
}

// Zones whose pursuit visibly curls the attacker up off the mat.
const HIGH_REACH_ZONES: ReadonlySet<string> = new Set<GripZone>([
  "COLLAR_L",
  "COLLAR_R",
  "POSTURE_BREAK",
]);

function isActiveHigh(hand: LimbSnapshot): boolean {
  if (hand.target === null || !HIGH_REACH_ZONES.has(hand.target)) return false;
  return hand.state === "REACHING" || hand.state === "CONTACT" || hand.state === "GRIPPED";
}

// Technique-specific entry "loading" the attacker shows while the judgment
// window is open — a partial pre-shape of the finish, smoothed by the rig
// springs. Deltas are added on top of the live pose; legs are full overrides
// where the entry redefines the leg shape (returned via legL/legR), else
// null to keep the FSM-driven guard legs.
type WindowEntry = Readonly<{
  pelvisY?: number;
  pelvisRoll?: number;
  pelvisYaw?: number;
  torsoPitch?: number;
  torsoRoll?: number;
  legL?: LegPose;
  legR?: LegPose;
  armL?: ArmPose;
  armR?: ArmPose;
  pelvisPitch?: number;
}>;

function windowEntry(tech: Technique): WindowEntry {
  switch (tech) {
    case "TRIANGLE":
      // Hips climb, the near leg rides up toward the shoulder line, hands
      // reach to frame the head.
      return {
        // Shoulders stay pinned to the mat while the hips climb: the pelvis
        // tips further past flat instead of the chest curling up.
        pelvisY: 0.06,
        pelvisPitch: -0.15,
        torsoPitch: 0.0,
        // Near leg climbs up over the shoulder line: thigh & shin both lift
        // toward the chest-front (+z) instead of wrapping low behind.
        legL: { ...solveLeg(lockedDir([0.22, -0.45, 0.86]), lockedDir([-0.78, -0.30, 0.08])), ankle: 0.4 },
        armL: mkArm(-0.65, 0.12, -0.14, 0.85, 0.3, 0.6),
        armR: mkArm(-0.65, 0.12, -0.14, 0.85, 0.3, 0.6),
      };
    case "OMOPLATA":
      // Hips turn out, the far leg starts swinging over the shoulder.
      return {
        pelvisYaw: 0.45,
        torsoPitch: 0.10,
        legL: { ...solveLeg(lockedDir([-0.20, -0.55, 0.78]), lockedDir([-0.55, -0.62, -0.30])), ankle: 0.3 },
      };
    case "HIP_BUMP":
      // Post a hand back and start sitting up hard.
      return {
        // Sitting up off a flat back: the pelvis rocks upright with the torso.
        pelvisY: 0.0,
        pelvisPitch: 0.50,
        torsoPitch: 0.50,
        torsoRoll: -0.20,
        armR: mkArm(0.90, 0.22, 0, 0.05, 0, 0.0), // posting hand behind, palm on the mat
        armL: mkArm(-0.90, 0.25, -0.10, 0.45, 0.2, 0.7),
      };
    case "CROSS_COLLAR":
      // Both hands drive deep to the collar, chest curls in.
      return {
        torsoPitch: 0.22,
        armL: mkArm(-0.80, 0.06, -0.45, 0.70, 0.3, 0.85),
        armR: mkArm(-0.80, 0.06, -0.45, 0.70, 0.3, 0.85),
      };
    case "SCISSOR_SWEEP":
      // Load to one side: knee across, hips cocked, sleeve pull.
      return {
        pelvisRoll: 0.18,
        torsoRoll: 0.14,
        legR: { ...solveLeg(lockedDir([0.55, -0.60, 0.45]), lockedDir([-0.30, -0.80, -0.20])), ankle: -0.1 },
      };
    case "FLOWER_SWEEP":
      // Hips swing under, far arm reaches across for the leg.
      return {
        pelvisRoll: -0.18,
        torsoRoll: -0.14,
        armR: mkArm(-0.40, 0.30, -0.45, 0.50, 0.2, 0.4),
      };
    default:
      return {};
  }
}

// -----------------------------------------------------------------------------

const HIP_ESCAPE_BACK = 0.25;
export function computeBottomPose(input: BottomPoseInput): BodyPose {
  const fatigue = clamp01(1 - input.stamina);
  // Breathing speeds up as stamina drains (§5.4's "呼吸が重い" zone). Two
  // octaves give the breath a non-repeating depth — the occasional deeper
  // inhale instead of a perfect metronome.
  const breathHz = 0.28 + fatigue * 0.55;
  const breath = breathOscillator(input.nowMs, breathHz);
  // Idle micro-sway: three incommensurate sines ≈ a living body constantly
  // re-balancing. Fatigue makes the adjustments bigger and sloppier.
  const sway = idleSway(input.nowMs, fatigue, 0);
  const sway2 = idleSway2(input.nowMs, fatigue, 0);

  // Sit-up crunch when actively attacking the collar / posture-break line.
  const sitUp = isActiveHigh(input.leftHand) || isActiveHigh(input.rightHand) ? 0.22 : 0;
  const legsLocked =
    input.leftFootState === "LOCKED" && input.rightFootState === "LOCKED";
  // Judgment window: the body coils — hips load, torso curls in tighter.
  const coil = input.windowOpen ? 1 : 0;

  // Guard-retention shuffle: a closed guard is never still — when idle (no
  // active hands, window shut) the hips micro-rotate and the legs make small
  // rhythmic re-grips, the constant fight to keep the position.
  const idleGuard =
    !input.windowOpen &&
    !handBusyState(input.leftHand) && !handBusyState(input.rightHand) &&
    legsLocked;
  const shuffleT = (input.nowMs / 1000) * TWO_PI;
  const shuffle = idleGuard ? 1 : 0;
  const shuffleYaw = shuffle * Math.sin(shuffleT * 0.6 + 0.5) * 0.05;
  const shuffleRoll = shuffle * Math.sin(shuffleT * 0.45) * 0.04;
  const shuffleSqueeze = shuffle * (0.5 + 0.5 * Math.sin(shuffleT * 0.8)) * 0.12;
  // Idle head scan: glance side to side hunting for the opening.
  const headScan = idleGuard ? Math.sin(shuffleT * 0.35 + 2.0) * 0.22 : 0;
  // Action-reaction: a fresh reach drives the same-side shoulder forward,
  // twisting the torso against the punch-out. Fades after the lunge.
  const reachTwistFor = (hand: LimbSnapshot, side: number): number => {
    if (hand.state !== "REACHING") return 0;
    const sinceMs = hand.sinceMs ?? 1000;
    return sinceMs < 320 ? side * 0.09 : side * 0.03;
  };
  const reachTwist = reachTwistFor(input.leftHand, -1) + reachTwistFor(input.rightHand, 1);

  // Technique-specific window entry: only while the window is open and a
  // candidate is named. Engaged hands keep their reach/grip pose (so a live
  // grip isn't overwritten by the entry's framing arms).
  const entry: WindowEntry =
    input.windowOpen && input.windowTechnique != null
      ? windowEntry(input.windowTechnique)
      : {};
  const handBusy = (h: LimbSnapshot): boolean =>
    h.state === "REACHING" || h.state === "CONTACT" || h.state === "GRIPPED";
  // Open-guard posture (shield leg in): only while that leg is actually
  // framing, so a guard that is re-closing uncurls with it.
  const openShield = input.guard === "OPEN" && input.leftFootState === "UNLOCKED" ? 1 : 0;
  const rest = input.guard === "OPEN" ? ATTACK_REST : ATTACK_REST_FLAT;
  const restArmL = (): ArmPose => {
    const a = armPoseFrom(input.leftHand, ATTACK_ZONE_REACH, rest, input.gripStrengthL, input.nowMs);
    if (openShield === 0 || input.leftHand.state !== "IDLE") return a;
    return {
      ...a,
      shoulderPitch: a.shoulderPitch + OPEN_GUARD_REST_ARM_L.pitch,
      shoulderRoll: a.shoulderRoll + OPEN_GUARD_REST_ARM_L.roll,
      shoulderYaw: a.shoulderYaw + OPEN_GUARD_REST_ARM_L.yaw,
      elbowBend: Math.max(0, a.elbowBend + OPEN_GUARD_REST_ARM_L.elbow),
      grip: Math.min(1, (a.grip ?? 0.25) + OPEN_GUARD_REST_ARM_L.grip),
    };
  };

  return {
    pelvisX: input.hipLateral * 0.20 + sway * 0.012,
    pelvisY:
      0.16 + (legsLocked ? 0.16 : 0) + Math.abs(input.hipPush) * 0.03 + coil * 0.04 +
      (entry.pelvisY ?? 0),
    // A hip escape goes out *and away*: the hips cannot slide sideways into
    // the kneeling opponent's knee.
    pelvisZ: input.hipPush * 0.42 + sway2 * 0.008 + Math.abs(input.hipLateral) * HIP_ESCAPE_BACK,
    // Supine: −π/2 lays the body flat with the chest facing up and (after
    // the rig's yaw flip) the head toward the camera; the small addition
    // keeps the shoulders just off the mat.
    pelvisPitch:
      -Math.PI / 2 + (legsLocked ? SUPINE_LOCKED_PITCH : SUPINE_UNLOCKED_PITCH) +
      openShield * OPEN_GUARD_PELVIS_PITCH + (entry.pelvisPitch ?? 0),
    pelvisYaw: input.hipAngle + (entry.pelvisYaw ?? 0) + shuffleYaw,
    pelvisRoll: input.hipLateral * 0.45 + (entry.pelvisRoll ?? 0) + shuffleRoll,
    // Positive pitch curls the chest up toward the opponent (supine front
    // = world up); fatigue sags it back toward the mat.
    torsoPitch: 0.05 + sitUp * 0.7 + coil * 0.10 + breath * 0.04 - fatigue * 0.05 + (entry.torsoPitch ?? 0) +
      openShield * OPEN_GUARD_TORSO_PITCH,
    torsoYaw: input.hipAngle * 0.35 + sway2 * 0.02 + reachTwist,
    torsoRoll: input.hipLateral * 0.28 + sway * 0.015 + (entry.torsoRoll ?? 0) + openShield * OPEN_GUARD_TORSO_ROLL,
    torsoTremor: 0,
    headPitch: 0.45 + sitUp * 0.4 - fatigue * 0.35 + breath * 0.02,
    headYaw: input.hipAngle * 0.3 + headScan,
    breath,
    armL: handBusy(input.leftHand)
      ? armPoseFrom(input.leftHand, ATTACK_ZONE_REACH, rest, input.gripStrengthL, input.nowMs)
      : entry.armL ?? restArmL(),
    armR: handBusy(input.rightHand)
      ? armPoseFrom(input.rightHand, ATTACK_ZONE_REACH, rest, input.gripStrengthR, input.nowMs)
      : entry.armR ?? armPoseFrom(input.rightHand, ATTACK_ZONE_REACH, rest, input.gripStrengthR, input.nowMs),
    legL: shuffleLeg(entry.legL ?? bottomLegPose(input.leftFootState, input.guard, input.nowMs, "L"), shuffleSqueeze),
    legR: shuffleLeg(entry.legR ?? bottomLegPose(input.rightFootState, input.guard, input.nowMs, "R"), shuffleSqueeze),
  };
}

// Adds a rhythmic squeeze to a locked-guard leg (knee folds tighter, knees
// pinch in) — the constant re-grip of guard retention.
function shuffleLeg(leg: LegPose, squeeze: number): LegPose {
  if (squeeze === 0) return leg;
  return { ...leg, kneeBend: leg.kneeBend + squeeze, hipRoll: leg.hipRoll - squeeze * 0.4 };
}

// Balance recovery: when the defender is broken down hard and the relevant
// hand is free, they throw it out to post on the mat and catch themselves.
// Returns the posting side and a 0..1 commitment, or null. Shared by
// computeTopPose (canned reaching-out arm) and computeScenePoses (mat IK).
export function balancePost(
  input: TopPoseInput,
): { side: "L" | "R"; t: number } | null {
  const pbMag = Math.hypot(input.postureBreakX, input.postureBreakY);
  if (pbMag < 0.5) return null;
  const side: "L" | "R" = input.postureBreakX >= 0 ? "R" : "L";
  const busy = (h: LimbSnapshot, extracted: boolean, cut: number | null): boolean =>
    extracted || cut !== null || h.state === "CONTACT" || h.state === "GRIPPED";
  if (side === "L" && busy(input.leftHand, input.armExtractedL, input.cutElapsedLMs)) return null;
  if (side === "R" && busy(input.rightHand, input.armExtractedR, input.cutElapsedRMs)) return null;
  return { side, t: clamp01((pbMag - 0.5) / 0.4) };
}

// Canned reaching-out post arm (used before IK / in headless preview).
const POST_ARM: ArmPose = Object.freeze({
  shoulderPitch: 0.15,
  shoulderRoll: 0.65, // swung out to the side
  shoulderYaw: 0.1,
  elbowBend: 0.18, // nearly straight, bracing
  tremor: 0.2,
  grip: 0.0, // flat palm on the mat
});

// Grounded kneeling legs, solved from the pelvis height so the knees and the
// tops of the feet stay on the mat however far the hips sink (posture break,
// fatigue, a held collar grip). Knee centre rides KNEE_ON_MAT above the mat;
// the shin lies back along it.
const KNEE_ON_MAT = 0.06;
const KNEEL_ROLL = 0.30;
function kneelLeg(pelvisY: number): LegPose {
  const hipH = pelvisY + RIG_DIMS.hipY;
  const drop = (hipH - KNEE_ON_MAT) / (RIG_DIMS.thigh * Math.cos(KNEEL_ROLL));
  const theta = Math.acos(clampUnit(drop));
  return { hipPitch: -theta, hipYaw: 0, hipRoll: KNEEL_ROLL, kneeBend: theta + Math.PI / 2 - 0.05, ankle: 0.6 };
}
// Pass drive: the lead leg steps up — foot flat, shin vertical, thigh angled
// so the sole meets the mat; the trail leg stays a grounded kneel.
function steppedLeg(pelvisY: number): LegPose {
  const hipH = pelvisY + RIG_DIMS.hipY;
  const theta = Math.acos(clampUnit((hipH - 0.05 - RIG_DIMS.shin) / RIG_DIMS.thigh));
  return { hipPitch: -theta, hipYaw: 0, hipRoll: 0.25, kneeBend: theta, ankle: 0 };
}
function topLegs(input: TopPoseInput, pelvisY: number): { legL: LegPose; legR: LegPose } {
  const kneel = kneelLeg(pelvisY);
  const passT = input.passElapsedMs === null ? 0 : clamp01(input.passElapsedMs / 400);
  if (passT === 0) return { legL: kneel, legR: kneel };
  const lead = lerpLeg(kneel, steppedLeg(pelvisY), passT);
  return input.weightLateral >= 0 ? { legL: kneel, legR: lead } : { legL: lead, legR: kneel };
}

export function computeTopPose(input: TopPoseInput): BodyPose {
  const fatigue = clamp01(1 - input.stamina);
  const breathHz = 0.28 + fatigue * 0.55;
  // Phase-offset so the two bodies never breathe in lockstep.
  const breath = breathOscillator(input.nowMs, breathHz, Math.PI * 0.6);
  // Idle micro-sway (phase-offset from the bottom player's).
  const sway = idleSway(input.nowMs, fatigue, 1);
  const sway2 = idleSway2(input.nowMs, fatigue, 1);

  const pbX = input.postureBreakX;
  const pbY = input.postureBreakY;
  const pbMag = clamp01(Math.hypot(pbX, pbY));
  // Strain tremor while fighting a deep posture break.
  const strain = pbMag > 0.45 ? (pbMag - 0.45) * 0.9 : 0;

  // Pressure weave: a passer hunting the angle rocks weight side-to-side and
  // probes forward. Only while engaged-but-not-committed (posture still
  // intact, not deep into a pass) — it's the search before the drive.
  const searching = pbMag < 0.4 && (input.passElapsedMs === null);
  const weaveT = (input.nowMs / 1000) * TWO_PI;
  const weave = searching ? 1 : 0;
  const weaveX = weave * Math.sin(weaveT * 0.5 + 0.4) * 0.06;
  const weaveProbe = weave * (0.5 + 0.5 * Math.sin(weaveT * 0.7)) * 0.05;
  const weaveRoll = weave * Math.sin(weaveT * 0.5 + 0.4) * 0.08;

  let armL = input.armExtractedL
    ? mkArm(EXTRACTED_ARM.pitch, EXTRACTED_ARM.roll, EXTRACTED_ARM.yaw, EXTRACTED_ARM.elbow, 0.25)
    : armPoseFrom(input.leftHand, DEFENSE_ZONE_REACH, DEFENSE_REST, 0.5, input.nowMs);
  let armR = input.armExtractedR
    ? mkArm(EXTRACTED_ARM.pitch, EXTRACTED_ARM.roll, EXTRACTED_ARM.yaw, EXTRACTED_ARM.elbow, 0.25)
    : armPoseFrom(input.rightHand, DEFENSE_ZONE_REACH, DEFENSE_REST, 0.5, input.nowMs);
  // A grip cut overrides the hand FSM read for the chopping arm.
  if (input.cutElapsedLMs !== null) armL = cutChopArm(armL, input.cutElapsedLMs);
  if (input.cutElapsedRMs !== null) armR = cutChopArm(armR, input.cutElapsedRMs);

  // Balance recovery: throw the free hand out to post on the mat.
  const post = balancePost(input);
  if (post !== null) {
    if (post.side === "L") armL = lerpArm(armL, POST_ARM, post.t);
    else armR = lerpArm(armR, POST_ARM, post.t);
  }

  const passT = input.passElapsedMs === null ? 0 : clamp01(input.passElapsedMs / 400);
  const passSurge =
    input.passElapsedMs === null
      ? 0
      : Math.sin((input.passElapsedMs / 1000) * TWO_PI * 1.5) * 0.04;
  const driveRight = input.weightLateral >= 0;

  // Counter window: brace — posture up a touch, ready to spring.
  const brace = input.counterWindowOpen ? 1 : 0;

  // Weight shift: load drifts over whichever hand is posted/gripping, and
  // the body dips toward a side whose arm has been dragged across.
  const postLoad = (hand: LimbSnapshot, side: number): number =>
    hand.state === "CONTACT" || hand.state === "GRIPPED" ? side * 0.028 : 0;
  const weightShiftX =
    postLoad(input.leftHand, -1) + postLoad(input.rightHand, 1) +
    (input.armExtractedL ? -0.045 : 0) + (input.armExtractedR ? 0.045 : 0);
  const extractDip = (input.armExtractedL ? -0.07 : 0) + (input.armExtractedR ? 0.07 : 0);

  // Kneeling height: low enough that the thighs angle forward under the
  // guard player's hips with the knees still on the mat.
  const pelvisY = 0.44 - fatigue * 0.04 - pbMag * 0.06 - passT * 0.04 + brace * 0.02;

  return {
    pelvisX: pbX * 0.25 + input.weightLateral * 0.22 + (driveRight ? 1 : -1) * passT * 0.10 + sway * 0.014 + weightShiftX + weaveX,
    pelvisY,
    pelvisZ: pbY * 0.12 + input.weightForward * 0.22 + passT * (0.18 + passSurge) + sway2 * 0.010 + weaveProbe,
    pelvisPitch: 0,
    pelvisYaw: 0,
    pelvisRoll: input.weightLateral * 0.10 + sway * 0.018 + extractDip + weaveRoll,
    // Posture in the guard: leaning in far enough that straight arms post on
    // the guard player's belly / hips (constant +0.26 forward), then posture break
    // crumples the torso forward / sideways; the pass drive and fatigue
    // round it further, while a counter brace straightens it.
    torsoPitch:
      0.26 + pbY * 0.55 + input.weightForward * 0.10 + fatigue * 0.12 + breath * 0.03 +
      passT * 0.30 - brace * 0.08,
    torsoYaw: pbX * 0.20 + sway2 * 0.025,
    torsoRoll: pbX * 0.45 + sway * 0.02,
    torsoTremor: strain + passT * 0.15,
    // Eyes stay on the opponent below; exhaustion drops the chin further.
    headPitch: 0.45 + fatigue * 0.25 + Math.max(0, pbY) * 0.20 + breath * 0.02,
    headYaw: -pbX * 0.25,
    breath,
    armL,
    armR,
    ...topLegs(input, pelvisY),
  };
}

// -----------------------------------------------------------------------------
// Finish tableaux. When a technique / counter / pass resolves, the sim's
// FSM-driven pose stops telling the story — the bodies need to land in the
// recognisable end position of that move. `computeFinishPoses` returns both
// bodies' poses for a confirmed outcome; `tMs` is time since confirmation
// (drives squeeze pulses and heavy post-scramble breathing). The rig's
// springs handle the transition into the tableau, so these are pure holds.

export type FinishKind = Technique | CounterTechnique | "PASS" | "SCRAMBLE";

export type FinishPoses = Readonly<{ bottom: BodyPose; top: BodyPose }>;

// World-space limb authoring for the tableaux. Finish positions are defined
// by where the limbs *are* (a knee on the mat, a shin behind the neck, a hand
// on the collar), so they are written as world targets and solved against
// the already-placed pelvis / torso — no hand-tuned Euler angles to drift
// when a body is moved.
type Draft = { -readonly [K in keyof BodyPose]: BodyPose[K] };

function hipWorld(fr: BodyFrames, sx: number): V3 {
  return v3add(fr.pelvisPos, m3MulV(fr.pelvisRot, [sx * RIG_DIMS.hipX, RIG_DIMS.hipY, 0]));
}

function legFromWorld(fr: BodyFrames, sx: number, kneeW: V3, footW: V3, hip: V3, ankle: number): LegPose {
  const inv = m3T(fr.pelvisRot);
  // Left leg is the mirror image: flip x into the right-leg convention.
  const toBody = (w: V3): V3 => {
    const v = m3MulV(inv, w);
    return [v[0] * sx, v[1], v[2]];
  };
  return { ...solveLeg(toBody(v3sub(kneeW, hip)), toBody(v3sub(footW, kneeW))), ankle };
}

// Aim: the thigh points at `knee`, then the shin points on toward `ankle`.
// Use when the knee's place matters (a knee hooked over an ankle).
function legAim(pose: BodyPose, place: RigPlacement, side: "L" | "R", knee: V3, ankle: V3, flex = 0): LegPose {
  const fr = computeBodyFrames(pose, place);
  const sx = side === "L" ? -1 : 1;
  const hip = hipWorld(fr, sx);
  const kneeW = v3add(hip, v3scale(v3norm(v3sub(knee, hip)), RIG_DIMS.thigh));
  const footW = v3add(kneeW, v3scale(v3norm(v3sub(ankle, kneeW)), RIG_DIMS.shin));
  return legFromWorld(fr, sx, kneeW, footW, hip, flex);
}

// Where legAim puts the knee and the ankle (world).
function aimPoints(pose: BodyPose, place: RigPlacement, side: "L" | "R", knee: V3, ankle: V3): { knee: V3; foot: V3 } {
  const fr = computeBodyFrames(pose, place);
  const hip = hipWorld(fr, side === "L" ? -1 : 1);
  const kneeW = v3add(hip, v3scale(v3norm(v3sub(knee, hip)), RIG_DIMS.thigh));
  return { knee: kneeW, foot: v3add(kneeW, v3scale(v3norm(v3sub(ankle, kneeW)), RIG_DIMS.shin)) };
}

// Reach: two-bone IK that plants the ankle on `ankle` (clamped to the leg's
// length), the knee bending toward `kneeHint`. Use when the foot's place
// matters (a foot on the mat, a shin lying along it).
function legReach(pose: BodyPose, place: RigPlacement, side: "L" | "R", ankle: V3, kneeHint: V3, flex = 0): LegPose {
  const fr = computeBodyFrames(pose, place);
  const sx = side === "L" ? -1 : 1;
  const hip = hipWorld(fr, sx);
  const l1 = RIG_DIMS.thigh;
  const l2 = RIG_DIMS.shin;
  const d = v3sub(ankle, hip);
  const dl = v3len(d);
  const cl = Math.max(Math.abs(l1 - l2) + 0.02, Math.min((l1 + l2) * 0.995, dl));
  const dir: V3 = dl < 1e-6 ? [0, -1, 0] : v3scale(d, 1 / dl);
  const along = (l1 * l1 - l2 * l2 + cl * cl) / (2 * cl);
  const out = Math.sqrt(Math.max(0, l1 * l1 - along * along));
  const hv = v3sub(kneeHint, hip);
  const perpRaw = v3sub(hv, v3scale(dir, v3dot(hv, dir)));
  const perp: V3 = v3len(perpRaw) < 1e-6 ? [0, 1, 0] : v3norm(perpRaw);
  const kneeW = v3add(hip, v3add(v3scale(dir, along), v3scale(perp, out)));
  const footW = v3add(hip, v3scale(dir, cl));
  return legFromWorld(fr, sx, kneeW, footW, hip, flex);
}

// `elbowToward` (world) bends the elbow toward that point instead of the
// default down-and-out — for an arm that wraps something (a neck, a leg).
function armReach(pose: BodyPose, place: RigPlacement, side: "L" | "R", target: V3, tremor = 0, grip = 0.25, elbowToward?: V3): ArmPose {
  const fr = computeBodyFrames(pose, place);
  const shoulder = side === "L" ? fr.shoulderL : fr.shoulderR;
  const pole = elbowToward ? m3MulV(m3T(fr.torsoRot), v3sub(elbowToward, shoulder)) : undefined;
  return solveArmIK(target, shoulder, fr.torsoRot, side === "L" ? -1 : 1, tremor, grip, pole);
}

// Kneeling legs for a pelvis that may be pitched or shifted: knees on the mat
// `fwd` ahead of the hips, shins lying back along it.
function kneelUnder(pose: BodyPose, fwd: number, spread = 0.13): { legL: LegPose; legR: LegPose } {
  const fr = computeBodyFrames(pose, TOP_PLACEMENT);
  const leg = (side: "L" | "R"): LegPose => {
    const sx = side === "L" ? -1 : 1;
    const hip = hipWorld(fr, sx);
    const knee: V3 = [hip[0] + sx * spread, KNEE_ON_MAT, hip[2] + fwd];
    const ankle: V3 = [knee[0] - sx * 0.03, 0.04, knee[2] - RIG_DIMS.shin];
    return legAim(pose, TOP_PLACEMENT, side, knee, ankle, 0.6);
  };
  return { legL: leg("L"), legR: leg("R") };
}

// The top rig's pelvisZ is an offset from TOP_PLACEMENT; tableaux think in
// world z (0 = the guard player's hips, + = toward their head).
const topZ = (worldZ: number): number => worldZ - TOP_PLACEMENT.origin[2];

// How far through a tableau's own movement to pose it. Technique sequences
// use these to step *through* a finish instead of blending joint angles into
// it: because the limbs are solved to world targets at every value, each
// in-between is a valid pose (a shin stays on the neck, a knee on the mat).
export type FinishStage = Readonly<{
  // Execution phase 0..1 for the motion finishes (sweeps, hip bump, pass).
  // Omitted → derived from tMs (the ~450 ms ramp the game plays).
  phase?: number;
  // TRIANGLE: 0 = choking leg over the shoulder, other foot still on the
  // hip; 1 = locked. `tight` 0..1 adds the finishing squeeze.
  lock?: number;
  tight?: number;
  // OMOPLATA: 0 = on the back with the leg over the shoulder; 0.6 = spun a
  // half-turn on the back; 1 = sat up beside the shoulder.
  turn?: number;
}>;

const mix = (a: number, b: number, t: number): number => a + (b - a) * t;
const mix3 = (a: V3, b: V3, t: number): V3 => [mix(a[0], b[0], t), mix(a[1], b[1], t), mix(a[2], b[2], t)];

export function computeFinishPoses(kind: FinishKind, tMs: number, stage: FinishStage = {}): FinishPoses {
  // Post-resolution breathing is heavy regardless of stamina.
  const breathB = Math.sin((tMs / 1000) * TWO_PI * 0.9);
  const breathT = Math.sin((tMs / 1000) * TWO_PI * 0.9 + Math.PI * 0.6);
  // Submission squeeze pulse, 0..1.
  const squeeze = 0.5 + 0.5 * Math.sin((tMs / 1000) * TWO_PI * 1.2);
  // Execution phase: the first ~450 ms ramps the motion finishes from a
  // mid-action keyframe into the settled hold (smoothstep, on top of the
  // rig's springs). Submissions stay as isometric holds.
  const phaseT = clamp01(stage.phase ?? tMs / 450);
  const phase = phaseT * phaseT * (3 - 2 * phaseT);
  const ramp = (from: number, to: number): number => from + (to - from) * phase;

  // Grounded neutral bases (see "Grounding" above): guard player flat with
  // the hips on the mat, opponent kneeling inside. Each tableau places the
  // two pelvises / torsos first, then solves the limbs to world targets.
  const bottom: Draft = {
    pelvisX: 0, pelvisY: 0.18, pelvisZ: 0,
    pelvisPitch: -Math.PI / 2 + SUPINE_UNLOCKED_PITCH, pelvisYaw: 0, pelvisRoll: 0,
    torsoPitch: 0.10 + breathB * 0.04, torsoYaw: 0, torsoRoll: 0, torsoTremor: 0,
    headPitch: 0.55, headYaw: 0,
    breath: breathB,
    armL: mkArm(ATTACK_REST_FLAT.pitch, ATTACK_REST_FLAT.roll, ATTACK_REST_FLAT.yaw, ATTACK_REST_FLAT.elbow),
    armR: mkArm(ATTACK_REST_FLAT.pitch, ATTACK_REST_FLAT.roll, ATTACK_REST_FLAT.yaw, ATTACK_REST_FLAT.elbow),
    legL: solveLeg(LEG_DIR_UNLOCKED.thigh, LEG_DIR_UNLOCKED.shin),
    legR: solveLeg(LEG_DIR_UNLOCKED.thigh, LEG_DIR_UNLOCKED.shin),
  };
  const top: Draft = {
    pelvisX: 0, pelvisY: 0.44, pelvisZ: CLOSED_GUARD_CLOSENESS,
    pelvisPitch: 0, pelvisYaw: 0, pelvisRoll: 0,
    torsoPitch: 0.26 + breathT * 0.03, torsoYaw: 0, torsoRoll: 0, torsoTremor: 0,
    headPitch: 0.45, headYaw: 0,
    breath: breathT,
    armL: mkArm(DEFENSE_REST.pitch, DEFENSE_REST.roll, DEFENSE_REST.yaw, DEFENSE_REST.elbow),
    armR: mkArm(DEFENSE_REST.pitch, DEFENSE_REST.roll, DEFENSE_REST.yaw, DEFENSE_REST.elbow),
    legL: kneelLeg(0.44),
    legR: kneelLeg(0.44),
  };
  const B = BOTTOM_PLACEMENT;
  const T = TOP_PLACEMENT;

  switch (kind) {
    case "TRIANGLE": {
      // Shoulders on the mat, hips climbed high and cut to an angle (the
      // angle is from the 2026-12-27 Pose Lab review). The opponent is
      // dragged forward and down until the neck sits between the thighs:
      // one arm in, one arm out.
      const lock = clamp01(stage.lock ?? 1);
      const tight = clamp01(stage.tight ?? 0);
      bottom.pelvisY = mix(0.27, 0.255, lock) + tight * 0.04 + squeeze * 0.012 * lock;
      bottom.pelvisPitch = -Math.PI / 2 - mix(0.28, 0.40, lock) - tight * 0.06;
      bottom.pelvisYaw = 0.04;
      bottom.pelvisRoll = mix(0.12, 0.30, lock);
      bottom.torsoPitch = 0.15 + tight * 0.10;
      top.pelvisY = mix(0.42, 0.445, lock);
      top.pelvisZ = topZ(mix(-0.60, -0.72, lock));
      top.pelvisPitch = mix(0.45, 0.72, lock);
      top.torsoPitch = mix(0.52, 0.80, lock) + tight * 0.10;
      top.headPitch = 0.30;
      top.torsoTremor = 0.2 + lock * 0.25 + tight * 0.2;
      Object.assign(top, kneelUnder(top, 0.20));
      const tf = computeBodyFrames(top, T);
      // Back of the neck.
      const nape = v3add(v3scale(v3add(tf.shoulderL, tf.shoulderR), 0.5), m3MulV(tf.torsoRot, [0, 0.18, 0.015]));
      // Choking leg: thigh up the side of the neck (the arm-out side), shin
      // lying across the nape, foot ending behind the far shoulder.
      const chokeKnee = v3add(nape, [-0.14, 0.07, -0.07]);
      const chokeAnkle = v3add(nape, [0.24, -0.015, -0.01]);
      bottom.legR = legReach(bottom, B, "R", chokeAnkle, chokeKnee, 0.4);
      // Locking leg: before the lock its foot is still on the opponent's
      // hip, pushing; then it swings outside the trapped shoulder and the
      // knee pit clamps over the choking ankle, shin down the back.
      const lockKnee = v3add(chokeAnkle, [0.05, 0.07, 0.02]);
      const openKnee: V3 = [0.42, 0.50, -0.20];
      const openFoot = v3add(tf.pelvisPos, [0.14, 0.02, 0.14]);
      const kneeL = mix3(openKnee, lockKnee, lock);
      bottom.legL = legAim(bottom, B, "L", kneeL, mix3(openFoot, v3add(lockKnee, [0.0, -0.30, -0.20]), lock), mix(-0.3, 0.6, lock));
      // Hands: one controls the trapped sleeve until the lock is on, then
      // both go to the back of the head and pull it down.
      const crown = v3add(tf.headPos, [0, 0.07, -0.02]);
      bottom.armR = armReach(bottom, B, "R", v3add(crown, [-0.05, 0, 0]), 0.3 + lock * 0.2, 0.9);
      // Outside arm posts on the mat; the trapped arm is dragged straight
      // across the attacker's body, inside the triangle.
      top.armL = armReach(top, T, "L", [-0.42, 0.03, -0.25], 0.4, 0.1);
      top.armR = armReach(top, T, "R", [-0.18, 0.30, 0.30], 0.4, 0.3);
      const trapped = computeBodyFrames(top, T).handR;
      bottom.armL = armReach(bottom, B, "L", mix3(trapped, v3add(crown, [0.05, 0, 0]), lock), 0.3 + lock * 0.2, 0.9);
      break;
    }
    case "OMOPLATA": {
      // The attacker has spun around to sit beside the trapped shoulder,
      // facing the same way as the opponent, leg over that shoulder; the
      // opponent is flattened face-down with the arm wound behind.
      const turn = clamp01(stage.turn ?? 1);
      // Spin on the back first (0 → 0.6), then sit up (0.5 → 1); the
      // opponent is driven flat as the shoulder is rolled over.
      const spinU = clamp01(turn / 0.6);
      const spin = spinU * spinU * (3 - 2 * spinU);
      const sitU = clamp01((turn - 0.5) / 0.5);
      const sit = sitU * sitU * (3 - 2 * sitU);
      top.pelvisY = mix(0.40, 0.13, turn);
      top.pelvisZ = topZ(mix(-0.34, -0.30, turn));
      top.pelvisPitch = mix(0.40, Math.PI / 2 - 0.05, turn);
      top.torsoPitch = mix(0.75, 0.05, turn);
      top.headPitch = mix(0.4, -0.30, turn);
      top.headYaw = 0.6 * turn;
      top.torsoTremor = 0.35;
      Object.assign(top, kneelUnder(top, mix(0.20, -0.37, turn), mix(0.13, 0.05, turn)));
      // The turn is a spin about the vertical while lying down, which for a
      // supine body is pelvis *roll*; sitting up then carries the pitch on
      // past upright. Keeping yaw at 0 throughout means every channel moves
      // monotonically — no Euler flip for the springs to chase.
      bottom.pelvisX = mix(0.0, 0.44, spin);
      bottom.pelvisY = mix(0.20, 0.14, turn);
      bottom.pelvisZ = mix(0.0, -0.05, spin);
      // (After the half-turn the same tilt that hung the hips would lift the
      // shoulders, so it eases to level during the spin.)
      bottom.pelvisPitch = mix(mix(-Math.PI / 2 - 0.20, -Math.PI / 2 + 0.05, spin), -Math.PI - 0.55, sit);
      bottom.pelvisYaw = 0;
      bottom.pelvisRoll = Math.PI * spin;
      bottom.torsoPitch = mix(0.10, 0.30, sit);
      bottom.headPitch = mix(0.5, 0.15, sit);
      const tf = computeBodyFrames(top, T);
      // Near leg over the trapped shoulder, shin across the upper back; far
      // leg starts on the hip and ends bent with the foot planted for base.
      const overKnee = v3add(tf.shoulderR, [-0.04, 0.21, 0.06]);
      bottom.legL = legAim(bottom, B, "L", overKnee, v3add(overKnee, [-0.30, -0.06, 0.08]), 0.3);
      bottom.legR = legReach(bottom, B, "R",
        mix3(v3add(tf.pelvisPos, [-0.14, 0.02, 0.14]), [0.64, 0.05, 0.50], turn),
        mix3([-0.40, 0.55, -0.15], [0.70, 0.45, 0.25], turn));
      // Trapped arm: from posting on the hip to wound up behind the back.
      top.armR = armReach(top, T, "R", mix3([0.12, 0.42, 0.02], [0.40, 0.30, 0.08], turn), 0.5, 0.3);
      top.armL = armReach(top, T, "L", mix3([-0.34, 0.03, 0.10], [-0.30, 0.04, 0.55], turn), 0.2, 0);
      // Near arm keeps the trapped sleeve, then hugs across the back; far
      // hand ends posted on the mat.
      const sleeve = computeBodyFrames(top, T).handR;
      bottom.armL = armReach(bottom, B, "L", mix3(sleeve, [-0.12, 0.27, 0.0], sit), 0.3, 0.9);
      bottom.armR = armReach(bottom, B, "R", mix3(v3add(tf.pelvisPos, [0, 0.05, 0.14]), [0.74, 0.03, -0.02], sit), 0, sit > 0.5 ? 0 : 0.8);
      // Mid-collapse the kneeling legs are too long for the sinking hips;
      // the body rides up over them rather than through the mat.
      const sunk = 0.04 - lowestJointY(top, T);
      if (sunk > 0) top.pelvisY += sunk;
      break;
    }
    case "SCISSOR_SWEEP":
    case "FLOWER_SWEEP": {
      // The opponent has gone over onto their side; the attacker follows
      // them up, sitting through with the hands already on the chest.
      // `s` is the side they fell to (scissor +x, flower −x).
      const s = kind === "SCISSOR_SWEEP" ? 1 : -1;
      top.pelvisX = ramp(s * 0.15, s * 0.42);
      top.pelvisY = ramp(0.42, 0.17);
      top.pelvisZ = topZ(-0.28);
      top.pelvisRoll = ramp(-s * 0.35, -s * 1.38);
      // Still pulled forward over the attacker as the legs start to cut.
      top.torsoPitch = ramp(0.55, 0.0);
      top.headPitch = 0.15;
      // Lying on that side: the lower leg on the mat, the upper leg stacked,
      // knees drawn up.
      const lower: "L" | "R" = s > 0 ? "R" : "L";
      const upper: "L" | "R" = s > 0 ? "L" : "R";
      // (They start on both knees and are cut over: the legs go with `phase`.)
      const kneelLow: V3 = [s * 0.36, 0.06, -0.02];
      // The upper knee swings over the attacker's hips, not through them.
      // It leaves the mat only once the attacker's shin leg has come out.
      const lift = ease((phase - 0.55) / 0.45);
      const over = 0.22 * Math.sin(Math.PI * lift);
      top[lower === "L" ? "legL" : "legR"] =
        legAim(top, T, lower, mix3(kneelLow, [s * 0.30, 0.07, -0.02], phase), mix3([s * 0.31, 0.04, -0.38], [s * 0.05, 0.05, -0.20], phase));
      top[upper === "L" ? "legL" : "legR"] =
        legAim(top, T, upper,
          v3add(mix3([s * -0.07, 0.06, -0.02], [s * 0.22, 0.30, 0.04], lift), [0, over, -over * 0.5]),
          v3add(mix3([s * -0.03, 0.04, -0.38], [s * -0.02, 0.22, -0.20], lift), [0, over * 0.5, 0]));
      top[lower === "L" ? "armL" : "armR"] = armReach(top, T, lower, [s * 0.95, 0.04, -0.05], 0.2, 0);
      top[upper === "L" ? "armL" : "armR"] = armReach(top, T, upper, [s * 0.55, 0.05, 0.25], 0.2, 0);
      // (Hips out to the side and back while the legs are still the scissor;
      // they come under as the attacker follows the opponent over.)
      const cut = clamp01(phase / 0.7);
      const under = ease((phase - 0.45) / 0.55);
      bottom.pelvisX = s * mix(0.10, 0.005, under);
      bottom.pelvisY = 0.15;
      bottom.pelvisZ = mix(0.14, 0.04, under);
      bottom.pelvisPitch = -Math.PI / 2 + ramp(0.30, 1.00);
      bottom.pelvisYaw = -s * 0.55;
      bottom.torsoPitch = 0.25;
      bottom.headPitch = 0.35;
      // Near knee slides over the hips to take the top; far foot posts.
      const near: "L" | "R" = s > 0 ? "L" : "R";
      const far: "L" | "R" = s > 0 ? "R" : "L";
      // Before the cut the legs are still the scissor: the far shin across the
      // belly, the near leg along the mat outside the knee it chops.
      // The feet and knees travel in world space, so the legs go round the
      // opponent instead of through them: the shin leg comes back round the
      // front of the knee it was above, then out to post.
      const tp = computeBodyFrames(top, T).pelvisPos;
      const up = aimPoints(bottom, B, near, [s * ramp(0.505, 0.53), ramp(0.35, 0.38), ramp(-0.07, 0.05)], [s * 0.35, 0.13, 0.20]);
      bottom[near === "L" ? "legL" : "legR"] = legReach(bottom, B, near,
        mix3([kneelLow[0] + s * 0.17, 0.06, -0.36], up.foot, cut),
        mix3([kneelLow[0] + s * 0.60, 0.10, 0.08], up.knee, cut), mix(0.3, 0, cut));
      bottom[far === "L" ? "legL" : "legR"] = legReach(bottom, B, far,
        cut < 0.5
          ? mix3(v3add(tp, [s * 0.17, 0.05, 0.18]), [-s * 0.27, 0.10, 0.04], cut * 2)
          : mix3([-s * 0.27, 0.10, 0.04], [-s * 0.28, 0.05, -0.42], cut * 2 - 1),
        cut < 0.5
          ? mix3(v3add(tp, [-s * 0.34, 0.16, 0.22]), [-s * 0.45, 0.42, 0.25], cut * 2)
          : mix3([-s * 0.45, 0.42, 0.25], [-s * 0.35, 0.45, -0.25], cut * 2 - 1), mix(-0.1, 0, cut));
      const tf = computeBodyFrames(top, T);
      const chest = v3add(tf.torsoPos, m3MulV(tf.torsoRot, [0, 0.28, 0.12]));
      bottom.armL = armReach(bottom, B, "L", v3add(chest, [0.06, 0.03, 0]), 0.3, 0.9);
      bottom.armR = armReach(bottom, B, "R", v3add(chest, [-0.06, 0.03, 0]), 0.3, 0.9);
      break;
    }
    case "HIP_BUMP": {
      // Attacker sat up hard off a posted hand, hips driven up and through;
      // the opponent is knocked back onto their heels, one hand going to the
      // mat behind them.
      top.pelvisY = 0.24;
      top.pelvisZ = ramp(CLOSED_GUARD_CLOSENESS, topZ(-0.60));
      top.pelvisPitch = ramp(0, -0.50);
      top.torsoPitch = ramp(0.15, -0.38);
      top.headPitch = 0.25;
      Object.assign(top, kneelUnder(top, 0.22));
      top.armL = armReach(top, T, "L", [-0.32, 0.03, -1.02], 0.2, 0);
      top.armR = mkArm(-1.20, 0.45, 0.0, 0.55, 0.2);
      bottom.pelvisX = 0.03;
      bottom.pelvisY = ramp(0.18, 0.24);
      bottom.pelvisZ = -0.12;
      // Up on the posted hand: the body rises on a diagonal, tipped toward
      // that hand, not bolt upright.
      bottom.pelvisPitch = -Math.PI / 2 + ramp(0.45, 0.90);
      bottom.pelvisRoll = HIP_BUMP_TILT;
      bottom.torsoPitch = 0.10;
      bottom.torsoYaw = 0.35;
      bottom.headPitch = 0.20;
      // Both feet planted either side, knees up — the bridge behind the bump.
      bottom.legL = legReach(bottom, B, "L", [0.30, 0.05, -0.50], [0.36, 0.50, -0.38]);
      bottom.legR = legReach(bottom, B, "R", [-0.30, 0.05, -0.50], [-0.36, 0.50, -0.38]);
      const tf = computeBodyFrames(top, T);
      bottom.armR = armReach(bottom, B, "R", [-0.46, 0.03, 0.30], 0, 0); // posted behind
      bottom.armL = armReach(bottom, B, "L", v3add(tf.shoulderR, [0.02, 0.06, -0.10]), 0.2, 0.7); // over the shoulder
      break;
    }
    case "CROSS_COLLAR": {
      // Guard still locked; wrists crossed deep in the collar, elbows drawn
      // in. The opponent is folded chest-to-chest over the choke, hands on
      // the mat.
      bottom.pelvisY = 0.32;
      bottom.pelvisPitch = -Math.PI / 2 + SUPINE_LOCKED_PITCH;
      bottom.torsoPitch = 0.30 + breathB * 0.03;
      bottom.legL = { ...solveLeg(LEG_DIR_LOCKED.thigh, LEG_DIR_LOCKED.shin), ankle: 0.55 };
      bottom.legR = { ...solveLeg(LEG_DIR_LOCKED.thigh, LEG_DIR_LOCKED.shin), ankle: 0.55 };
      top.pelvisY = 0.38;
      top.pelvisZ = topZ(-0.33);
      top.pelvisPitch = 0.40;
      top.torsoPitch = 1.00;
      top.headPitch = 0.50;
      top.torsoTremor = 0.4;
      Object.assign(top, kneelUnder(top, 0.20));
      top.armL = armReach(top, T, "L", [-0.38, 0.03, 0.32], 0.3, 0);
      top.armR = armReach(top, T, "R", [0.38, 0.03, 0.32], 0.3, 0);
      const tf = computeBodyFrames(top, T);
      const bf = computeBodyFrames(bottom, B);
      const pull = (anchor: V3): V3 => v3add(anchor, v3scale(v3sub(bf.torsoPos, anchor), 0.05 + squeeze * 0.06));
      // Each hand takes the collar on the far side — the forearms cross.
      bottom.armL = armReach(bottom, B, "L", pull(gripZoneAnchor("COLLAR_L", tf)!), 0.6, 0.95);
      bottom.armR = armReach(bottom, B, "R", pull(gripZoneAnchor("COLLAR_R", tf)!), 0.6, 0.95);
      break;
    }
    case "SCISSOR_COUNTER": {
      // Defender wins the exchange: postured up tall, pinning the knees;
      // attacker flattened with arms knocked wide.
      bottom.pelvisY = 0.16;
      bottom.torsoPitch = 0.04;
      bottom.headPitch = 0.30;
      bottom.armL = mkArm(PARRIED_ARM.pitch, PARRIED_ARM.roll, PARRIED_ARM.yaw, PARRIED_ARM.elbow);
      bottom.armR = mkArm(PARRIED_ARM.pitch, PARRIED_ARM.roll, PARRIED_ARM.yaw, PARRIED_ARM.elbow);
      bottom.legL = legReach(bottom, B, "L", [0.34, 0.08, -0.52], [0.42, 0.40, -0.22]);
      bottom.legR = legReach(bottom, B, "R", [-0.34, 0.08, -0.52], [-0.42, 0.40, -0.22]);
      top.pelvisY = 0.47;
      top.pelvisZ = topZ(-0.42);
      top.torsoPitch = 0.12;
      top.headPitch = 0.35;
      Object.assign(top, kneelUnder(top, 0.16));
      const bf = computeBodyFrames(bottom, B);
      top.armL = armReach(top, T, "L", bf.kneeR, 0.1, 0.8);
      top.armR = armReach(top, T, "R", bf.kneeL, 0.1, 0.8);
      break;
    }
    case "TRIANGLE_EARLY_STACK": {
      // Defender stacks through the early triangle: the attacker is rolled
      // up onto the shoulders, hips over the chest, knees driven back toward
      // their own face.
      bottom.pelvisY = 0.46;
      bottom.pelvisZ = 0.12;
      bottom.pelvisPitch = -Math.PI / 2 - 0.85;
      bottom.torsoPitch = 0.35;
      bottom.headPitch = 0.70;
      bottom.legL = legAim(bottom, B, "L", [0.20, 0.52, 0.46], [0.12, 0.80, 0.26], 0.3);
      bottom.legR = legAim(bottom, B, "R", [-0.20, 0.52, 0.46], [-0.12, 0.80, 0.26], 0.3);
      bottom.armL = mkArm(-0.60, 0.25, 0.0, 0.60, 0.3);
      bottom.armR = mkArm(-0.60, 0.25, 0.0, 0.60, 0.3);
      top.pelvisY = 0.56;
      top.pelvisZ = topZ(-0.30);
      top.pelvisPitch = 0.45;
      top.torsoPitch = 0.45;
      top.headPitch = 0.4;
      top.torsoTremor = 0.3;
      // Up on the toes, driving forward.
      top.legL = legReach(top, T, "L", [-0.24, 0.05, -0.74], [-0.30, 0.30, -0.30], -0.6);
      top.legR = legReach(top, T, "R", [0.24, 0.05, -0.74], [0.30, 0.30, -0.30], -0.6);
      const bf = computeBodyFrames(bottom, B);
      top.armL = armReach(top, T, "L", bf.kneeR, 0.2, 0.8);
      top.armR = armReach(top, T, "R", bf.kneeL, 0.2, 0.8);
      break;
    }
    case "SCRAMBLE": {
      // Guard opened: the bottom player scrambles up to a seated base while
      // the top player backs out of range, both re-setting their frames.
      bottom.pelvisY = 0.15;
      bottom.pelvisPitch = -0.85;
      bottom.torsoPitch = 0.70;
      bottom.headPitch = 0.10;
      bottom.legL = legReach(bottom, B, "L", [0.26, 0.05, -0.52], [0.34, 0.50, -0.30]);
      bottom.legR = legReach(bottom, B, "R", [-0.26, 0.05, -0.52], [-0.34, 0.50, -0.30]);
      bottom.armL = mkArm(-0.90, 0.20, 0, 0.90);
      bottom.armR = mkArm(-0.90, 0.20, 0, 0.90);
      top.pelvisZ = -0.28;
      top.pelvisY = 0.47;
      top.torsoPitch = 0.05;
      top.headPitch = 0.30;
      top.armL = mkArm(-0.95, 0.20, 0, 0.50);
      top.armR = mkArm(-0.95, 0.20, 0, 0.50);
      // Combat base rising: one knee up, foot planted.
      top.legL = kneelLeg(0.47);
      top.legR = steppedLeg(0.47);
      break;
    }
    case "PASS": {
      // Guard passed: settles straight into the side-control hold that the
      // game state moves to next, with the attacker's legs still thrown to
      // the far side.
      const sb = computeSideControlBottomPose(tMs);
      // Arriving from in front of the hips; the hands are re-solved for
      // wherever the body is, so they stay on the mat on the way in.
      const st = computeSideControlTopPose(tMs, phase);
      Object.assign(bottom, sb);
      Object.assign(top, st);
      bottom.legL = legAim(bottom, B, "L", [0.40, 0.22, -0.28], [0.55, 0.06, -0.58]);
      bottom.legR = legAim(bottom, B, "R", [0.18, 0.30, -0.30], [0.36, 0.08, -0.60]);
      break;
    }
  }

  return { bottom, top };
}

// ---- Mount -----------------------------------------------------------------
// Where a hip bump ends: the opponent flat on their back (head away from
// where the guard was), the attacker astride the belly on both knees, chest
// over them, hands on the collar. The guard-player rig is the one on top
// here — roles follow the bodies, not the position.

export function computeMountPoses(tMs: number): ScenePoses {
  const breathB = breathOscillator(tMs, 0.5);
  const breathT = breathOscillator(tMs, 0.45, Math.PI * 0.6);
  const under: Draft = {
    pelvisX: 0, pelvisY: 0.12, pelvisZ: topZ(-0.95),
    pelvisPitch: -Math.PI / 2 + 0.03, pelvisYaw: 0, pelvisRoll: 0,
    torsoPitch: 0.04 + breathT * 0.03, torsoYaw: 0, torsoRoll: 0, torsoTremor: 0.1,
    headPitch: 0.25, headYaw: 0,
    breath: breathT,
    armL: mkArm(0, 0, 0, 0), armR: mkArm(0, 0, 0, 0),
    legL: kneelLeg(0.44), legR: kneelLeg(0.44),
  };
  const over: Draft = {
    pelvisX: 0, pelvisY: 0.37, pelvisZ: -1.08,
    pelvisPitch: 0.32, pelvisYaw: 0, pelvisRoll: 0,
    torsoPitch: 0.33 + breathB * 0.03, torsoYaw: 0, torsoRoll: 0, torsoTremor: 0,
    headPitch: 0.35, headYaw: 0,
    breath: breathB,
    armL: mkArm(0, 0, 0, 0), armR: mkArm(0, 0, 0, 0),
    legL: kneelLeg(0.44), legR: kneelLeg(0.44),
  };
  const B = BOTTOM_PLACEMENT;
  const T = TOP_PLACEMENT;
  for (const side of ["L", "R"] as const) {
    const key = side === "L" ? "legL" : "legR";
    // Underneath: knees up, soles on the mat (ready to bridge).
    const ux = Math.sign(hipWorld(computeBodyFrames(under, T), side === "L" ? -1 : 1)[0]) || 1;
    under[key] = legReach(under, T, side, [ux * 0.20, 0.05, -0.42], [ux * 0.22, 0.50, -0.62]);
    // On top: knees on the mat beside the ribs, feet tucked back by the hips.
    const ox = Math.sign(hipWorld(computeBodyFrames(over, B), side === "L" ? -1 : 1)[0]) || 1;
    over[key] = legAim(over, B, side, [ox * 0.30, KNEE_ON_MAT, -1.185], [ox * 0.26, 0.05, -0.825], 0.6);
  }
  const uf = computeBodyFrames(under, T);
  const of = computeBodyFrames(over, B);
  // Top: both hands on the collar line. Bottom: forearms framing on the hips.
  const collar = v3add(uf.torsoPos, m3MulV(uf.torsoRot, [0, 0.42, 0.12]));
  for (const side of ["L", "R"] as const) {
    const key = side === "L" ? "armL" : "armR";
    const oShoulder = side === "L" ? of.shoulderL : of.shoulderR;
    over[key] = armReach(over, B, side, v3add(collar, [Math.sign(oShoulder[0]) * 0.07, 0.02, 0]), 0.1, 0.9);
    const uShoulder = side === "L" ? uf.shoulderL : uf.shoulderR;
    const hipFrame = v3add(of.pelvisPos, [Math.sign(uShoulder[0]) * 0.14, 0.10, -0.10]);
    under[key] = armReach(under, T, side, hipFrame, 0.25, 0.6);
  }
  return { bottom: over, top: under };
}

// ---- More positions --------------------------------------------------------
// Standing, back control and the mount with the opponent on top. Same method
// as the finish tableaux: place the two pelvises / torsos, then solve every
// limb to a world target. Each takes a stage so a technique can be walked
// through it.

// Which rig side ("L" / "R") is on the world +x side of the body right now.
function plusXSide(pose: BodyPose, place: RigPlacement): "L" | "R" {
  const fr = computeBodyFrames(pose, place);
  return hipWorld(fr, 1)[0] >= hipWorld(fr, -1)[0] ? "R" : "L";
}
const other = (side: "L" | "R"): "L" | "R" => (side === "L" ? "R" : "L");
const legKey = (side: "L" | "R"): "legL" | "legR" => (side === "L" ? "legL" : "legR");
const armKey = (side: "L" | "R"): "armL" | "armR" => (side === "L" ? "armL" : "armR");
const ease = (u: number): number => {
  const c = clamp01(u);
  return c * c * (3 - 2 * c);
};

function neutralDraft(breath: number, legs: LegPose): Draft {
  return {
    pelvisX: 0, pelvisY: 0.44, pelvisZ: 0,
    pelvisPitch: 0, pelvisYaw: 0, pelvisRoll: 0,
    torsoPitch: 0.15, torsoYaw: 0, torsoRoll: 0, torsoTremor: 0,
    headPitch: 0.2, headYaw: 0,
    breath,
    armL: mkArm(0, 0, 0, 0), armR: mkArm(0, 0, 0, 0),
    legL: legs, legR: legs,
  };
}

// Guard pull. `pull` 0 = both standing with collar-and-sleeve grips; ~0.35 =
// a foot placed on the opponent's hip; ~0.75 = sat down, dragging them to
// their knees; 1 = on the back with the legs closing around the waist — the
// closed guard the rest of the game starts from.
export function computeGuardPullPoses(tMs: number, pull = 0): ScenePoses {
  const p = clamp01(pull);
  const down = ease(p);
  const kneel = ease((p - 0.35) / 0.65);
  const B = BOTTOM_PLACEMENT;
  const T = TOP_PLACEMENT;
  const w = neutralDraft(breathOscillator(tMs, 0.45), kneelLeg(0.44));
  const u = neutralDraft(breathOscillator(tMs, 0.4, Math.PI * 0.6), kneelLeg(0.44));

  u.pelvisY = mix(0.86, 0.44, kneel);
  const uz = -0.35; // tie-up distance: close enough to hold collar and sleeve
  u.pelvisZ = topZ(uz);
  u.torsoPitch = mix(0.18, 0.50, down);
  u.headPitch = 0.35;
  for (const sx of [-1, 1]) {
    // Standing: feet under the hips. Dragged down: the feet go back and the
    // knees come to the mat.
    const side: "L" | "R" = sx < 0 ? "L" : "R";
    u[legKey(side)] = legReach(u, T, side,
      [sx * 0.18, mix(0.07, 0.04, kneel), uz + mix(-0.03, -0.36, kneel)],
      [sx * 0.22, 0.30, uz + 0.5], mix(0, 0.6, kneel));
  }

  // Sit first — the seat reaches the mat while the back is still upright —
  // then roll back; the hips only lift again as the legs lock round the waist.
  const lockUp = ease((p - 0.75) / 0.25);
  w.pelvisY = mix(0.86, 0.17, ease(p / 0.6)) + lockUp * 0.15;
  w.pelvisZ = mix(0.37, 0.0, p);
  // The guard-player rig with no rotation stands facing the opponent;
  // sitting and rolling back is the pitch running on to the supine base.
  w.pelvisPitch = mix(0, -Math.PI / 2 + SUPINE_LOCKED_PITCH, ease((p - 0.3) / 0.7));
  w.torsoPitch = mix(0.12, 0.25, p);
  w.headPitch = 0.4;
  const uf = computeBodyFrames(u, T);
  const first = plusXSide(w, B) === "R" ? "L" : "R"; // the −x leg goes to the hip first
  const second = other(first);
  const behind = (x: number): V3 => [x, uf.pelvisPos[1] + 0.05, uf.pelvisPos[2] - 0.12];
  const toHip = ease((p - 0.12) / 0.3);
  const wrap1 = ease((p - 0.7) / 0.3);
  const wrap2 = ease((p - 0.55) / 0.45);
  w[legKey(first)] = legReach(w, B, first,
    mix3(mix3([-0.16, 0.07, w.pelvisZ + 0.02], v3add(uf.pelvisPos, [-0.13, 0.0, 0.14]), toHip), behind(0.05), wrap1),
    [-0.42, w.pelvisY + 0.25, (w.pelvisZ + uz) / 2], mix(0, 0.55, wrap1));
  w[legKey(second)] = legReach(w, B, second,
    mix3([0.16, 0.07, w.pelvisZ - 0.02], behind(-0.05), wrap2),
    [0.42, w.pelvisY + 0.25, (w.pelvisZ + uz) / 2], mix(0, 0.55, wrap2));

  // Collar and sleeve for the puller; the opponent's hands go from the
  // lapels to posting on the hips as they are dragged in.
  const wf = computeBodyFrames(w, B);
  for (const sx of [-1, 1]) {
    const side: "L" | "R" = sx < 0 ? "L" : "R";
    const sh = side === "L" ? wf.shoulderL : wf.shoulderR;
    const lapel: V3 = [sh[0] * 0.5, sh[1] - 0.06, sh[2] - 0.12];
    const hipPost = v3add(wf.pelvisPos, [Math.sign(uf.shoulderL[0]) * (side === "L" ? 0.26 : -0.26), 0.12, -0.03]);
    u[armKey(side)] = armReach(u, T, side, mix3(lapel, hipPost, down), 0.1, mix(0.9, 0.3, down));
  }
  const uf2 = computeBodyFrames(u, T);
  const collarSide = plusXSide(w, B);
  w[armKey(collarSide)] = armReach(w, B, collarSide, gripZoneAnchor("COLLAR_R", uf2)!, 0.2, 0.95);
  w[armKey(other(collarSide))] = armReach(w, B, other(collarSide), uf2.handL, 0.2, 0.95);
  return { bottom: w, top: u };
}

// Back control. Both sit facing the same way, the attacker (guard-player
// rig) behind with both hooks in. `choke` 0 = seatbelt grip; 1 = the
// choking arm round the neck, the other hand behind the head. `tight` 0..1
// leans both back into the finish.
export function computeBackControlPoses(tMs: number, choke = 0, tight = 0): ScenePoses {
  const c = ease(choke);
  const g = ease(tight);
  const B = BOTTOM_PLACEMENT;
  const T = TOP_PLACEMENT;
  const breathA = breathOscillator(tMs, 0.5);
  const breathD = breathOscillator(tMs, 0.6, Math.PI * 0.6);
  const d = neutralDraft(breathD, kneelLeg(0.44)); // defender, in front
  const a = neutralDraft(breathA, kneelLeg(0.44)); // attacker, behind

  d.pelvisY = 0.15;
  d.pelvisZ = topZ(-0.05);
  d.pelvisPitch = -0.28 - g * 0.12; // reclined onto the chest behind
  d.torsoPitch = 0.30 - c * 0.18; // pulled back onto the chest as the arm goes in
  d.headPitch = 0.45 - c * 0.25; // chin tucked, then lifted by the forearm
  d.torsoTremor = c * 0.3 + g * 0.3;
  for (const sx of [-1, 1]) {
    const side: "L" | "R" = sx < 0 ? "L" : "R";
    d[legKey(side)] = legReach(d, T, side, [sx * 0.24, 0.06, 0.60], [sx * 0.28, 0.60, 0.25]);
  }

  a.pelvisY = 0.16;
  a.pelvisZ = -0.33 - c * 0.02; // closes chest to back for the choke
  // Seated facing +z, leaning back: for this rig that is a half-turn of roll
  // and the pitch carried past upright (see the omoplata turn).
  a.pelvisPitch = -Math.PI + 0.28 + g * 0.14;
  a.pelvisRoll = Math.PI;
  a.torsoPitch = 0.38 + c * 0.02;
  a.torsoRoll = c * 0.05;
  a.headPitch = 0.25;
  const df = computeBodyFrames(d, T);
  const px = plusXSide(a, B);
  for (const side of [px, other(px)]) {
    const sx = side === px ? 1 : -1;
    // Hooks: heels inside the thighs, knees flared round the hips.
    a[legKey(side)] = legReach(a, B, side, [sx * 0.11, 0.26, 0.19], [sx * 0.42, 0.40, -0.05], -0.3);
  }
  const chest = v3add(df.torsoPos, m3MulV(df.torsoRot, [0, 0.3, 0.15]));
  const farShoulder = df.shoulderL[0] < df.shoulderR[0] ? df.shoulderL : df.shoulderR; // the −x one
  const occiput = v3add(df.headPos, m3MulV(df.torsoRot, [0.03, -0.03, -0.11]));
  // +x arm goes over the shoulder (the choking arm), −x arm under the armpit.
  // The choking arm wraps the neck: elbow under the chin, hand round to the
  // far side of the neck.
  const underChin = v3add(df.headPos, m3MulV(df.torsoRot, [0.02, -0.14, 0.14]));
  const farNeck = mix3(farShoulder, v3add(df.headPos, m3MulV(df.torsoRot, [-0.10, -0.13, 0.0])), 0.7);
  const nearShoulder = df.shoulderL[0] < df.shoulderR[0] ? df.shoulderR : df.shoulderL; // the +x one
  const overPole = v3add(nearShoulder, m3MulV(df.torsoRot, [0.01, 0.15, 0.01]));
  const underPole = v3add(farShoulder, m3MulV(df.torsoRot, [-0.17, -0.17, 0.07]));
  const seatbelt = armReach(a, B, px, v3add(chest, [0.01, 0, 0]), 0.2 + g * 0.4, 0.95, overPole);
  const wrapped = armReach(a, B, px, farNeck, 0.2 + g * 0.4, 0.95, underChin);
  a[armKey(px)] = lerpArm(seatbelt, wrapped, c);
  a[armKey(other(px))] = armReach(a, B, other(px), mix3(v3add(chest, [0.02, 0.02, 0.055]), occiput, c), 0.2 + g * 0.3, mix(0.95, 0.3, c), underPole);
  // Defender: both hands on the arm across the chest, then fighting the
  // forearm at the throat.
  const throat = v3add(df.headPos, m3MulV(df.torsoRot, [0, -0.13, 0.09]));
  for (const sx of [-1, 1]) {
    const side: "L" | "R" = sx < 0 ? "L" : "R";
    d[armKey(side)] = armReach(d, T, side, mix3(v3add(chest, [sx * 0.05, 0.02, 0.03]), v3add(throat, [sx * 0.07, 0, 0.02]), c), 0.3 + g * 0.4, 0.9);
  }
  return { bottom: a, top: d };
}

// The opponent's mount, reached from side control. `mount` 0 = side control;
// ~0.5 = the knee sliding across the belly; 1 = astride on both knees.
// `deep` 0..1 drops the chest for the collar choke.
export function computeOpponentMountPoses(tMs: number, mount = 1, deep = 0): ScenePoses {
  const m = clamp01(mount);
  const e = ease(m);
  const dp = ease(deep);
  const B = BOTTOM_PLACEMENT;
  const T = TOP_PLACEMENT;
  const under: Draft = { ...computeSideControlBottomPose(tMs) };
  const sc = computeSideControlTopPose(tMs, 1);
  const over: Draft = { ...sc };
  const arc = Math.sin(Math.PI * m);
  over.pelvisX = mix(-0.44, 0, e);
  over.pelvisY = mix(0.38, 0.39, e) + arc * 0.10 - dp * 0.03;
  over.pelvisZ = topZ(mix(0.28, 0.12, e));
  over.pelvisPitch = mix(Math.PI / 2, 0.35, e) + dp * 0.45;
  over.pelvisRoll = mix(-Math.PI / 2, 0, e);
  over.torsoPitch = mix(0.12, 0.4, e) + dp * 0.35;
  over.headPitch = mix(-0.25, 0.35, e);
  over.headYaw = mix(0.35, 0, e);
  // Hip-side knee crosses the belly to the far side; the sprawled leg comes
  // up to kneel on the near side.
  const crossKnee = v3add(mix3([-0.26, 0.06, 0.02], [0.30, KNEE_ON_MAT, 0.24], e), [0, arc * 0.30, 0]);
  over.legR = legAim(over, T, "R", crossKnee, v3add(crossKnee, mix3([-0.34, -0.01, -0.02], [-0.04, -0.01, -0.36], e)), 0.6);
  const nearKnee = mix3([-0.77, 0.08, 0.46], [-0.30, KNEE_ON_MAT, 0.24], e);
  over.legL = legAim(over, T, "L", nearKnee, v3add(nearKnee, mix3([-0.36, -0.04, 0.03], [0.04, -0.01, -0.36], e)), mix(-0.5, 0.6, e));
  const sunk = 0.04 - lowestJointY(over, T);
  if (sunk > 0) over.pelvisY += sunk;

  // Hands: from cross-face / hip block to both in the collar.
  const uf = computeBodyFrames(under, B);
  const collarAt = (x: number): V3 => v3add(uf.torsoPos, m3MulV(uf.torsoRot, [x, 0.44, 0.11]));
  over.armL = armReach(over, T, "L", mix3([0.14, 0.15, 0.64], collarAt(0.06), e), dp * 0.4, 0.95);
  over.armR = lerpArm(
    armReach(over, T, "R", mix3(SIDE_HIP_HAND, collarAt(-0.06), e), dp * 0.4, mix(0.3, 0.95, e), SIDE_HIP_ELBOW),
    armReach(over, T, "R", mix3(SIDE_HIP_HAND, collarAt(-0.06), e), dp * 0.4, mix(0.3, 0.95, e)), e);
  // Underneath: the frames move from the chest to the hips, then push at
  // the elbows as the choke comes on.
  const of = computeBodyFrames(over, T);
  for (const side of ["L", "R"] as const) {
    const sh = side === "L" ? uf.shoulderL : uf.shoulderR;
    const sx = Math.sign(sh[0]) || 1;
    const frame = v3add(of.pelvisPos, [sx * 0.05, 0.10, 0.175]);
    const elbowPush = v3add(of.torsoPos, m3MulV(of.torsoRot, [sx * 0.20, 0.30, 0.10]));
    const solved = armReach(under, B, side, mix3(frame, elbowPush, dp), 0.2 + dp * 0.3, 0.7);
    under[armKey(side)] = lerpArm(under[armKey(side)], solved, e);
  }
  under.torsoTremor = dp * 0.4;
  return { bottom: under, top: over };
}

// Americana from side control. `pin` 0 = side control; 0.5 = the far wrist
// pinned to the mat beside the head; 1 = the other hand threaded under the
// arm onto its own wrist. `crank` 0..1 slides the wrist down toward the hip.
export function computeAmericanaPoses(tMs: number, pin = 0, crank = 0): ScenePoses {
  const B = BOTTOM_PLACEMENT;
  const T = TOP_PLACEMENT;
  const pinned = ease(pin / 0.5);
  const threaded = ease((pin - 0.45) / 0.55);
  const cr = ease(crank);
  const under: Draft = { ...computeSideControlBottomPose(tMs) };
  const over: Draft = { ...computeSideControlTopPose(tMs, 1) };
  over.torsoTremor = cr * 0.3;
  under.torsoTremor = cr * 0.5;
  under.headYaw = -0.4 * pinned; // looks toward the trapped arm
  // The far arm (the +x one) is bent to a right angle on the mat.
  const far = plusXSide(under, B);
  const uf = computeBodyFrames(under, B);
  const frameHand = far === "L" ? uf.handL : uf.handR;
  const wrist = mix3(mix3(frameHand, [0.50, 0.05, 0.68], pinned), [0.54, 0.05, 0.46], cr);
  under[armKey(far)] = armReach(under, B, far, wrist, 0.2 + cr * 0.5, 0.8);
  // Head-side hand pins that wrist; hip-side hand threads under the upper
  // arm and takes its own wrist.
  over.armL = armReach(over, T, "L", mix3([0.14, 0.15, 0.64], v3add(wrist, [0, 0.04, 0]), pinned), 0.2 + cr * 0.3, 0.95);
  over.armR = lerpArm(
    armReach(over, T, "R", mix3(SIDE_HIP_HAND, v3add(wrist, [-0.05, 0.05, -0.05]), threaded), 0.2 + cr * 0.3, mix(0.3, 0.95, threaded), SIDE_HIP_ELBOW),
    armReach(over, T, "R", mix3(SIDE_HIP_HAND, v3add(wrist, [-0.05, 0.05, -0.05]), threaded), 0.2 + cr * 0.3, mix(0.3, 0.95, threaded)), threaded);
  return { bottom: under, top: over };
}

// Knee on belly, reached from side control. `kob` 0 = side control; 1 = the
// shin across the belly, the other leg posted wide, torso upright.
export function computeKneeOnBellyPoses(tMs: number, kob = 1): ScenePoses {
  const e = ease(kob);
  const B = BOTTOM_PLACEMENT;
  const T = TOP_PLACEMENT;
  const under: Draft = { ...computeSideControlBottomPose(tMs) };
  const over: Draft = { ...computeSideControlTopPose(tMs, 1) };
  over.pelvisX = mix(-0.44, -0.20, e);
  const kobArc = Math.sin(Math.PI * e);
  over.pelvisX -= 0.025 * kobArc;
  over.pelvisY = mix(0.38, 0.52, e) + 0.14 * kobArc;
  over.pelvisZ = topZ(mix(0.28, 0.10, e));
  over.pelvisPitch = mix(Math.PI / 2, 0.45, e);
  over.pelvisRoll = mix(-Math.PI / 2, 0, e);
  over.pelvisYaw = 0.45 * e; // turned in toward the opponent
  over.torsoPitch = mix(0.12, 0.62, e);
  over.headPitch = mix(-0.25, 0.45, e);
  over.headYaw = mix(0.35, 0.2, e);
  // Hip-side shin lies across the belly, foot hooked at the near hip; the
  // head-side leg steps out wide and back as a prop.
  const knee = v3add(mix3([-0.26, 0.06, 0.02], [0.16, 0.29, 0.25], e), [0.10 * kobArc, 0.055 * kobArc, -0.055 * kobArc]);
  over.legR = legAim(over, T, "R", knee, mix3([-0.60, 0.05, 0.0], [-0.24, 0.225, 0.02], e), mix(0.6, 0.3, e));
  over.legL = legReach(over, T, "L", mix3([-1.13, 0.04, 0.49], [-0.70, 0.06, -0.22], e), [-0.75, 0.55, 0.20], mix(-0.5, 0, e));
  const sunk = 0.04 - lowestJointY(over, T);
  if (sunk > 0) over.pelvisY += sunk;
  // One hand on the collar, the other on the wrist that is pushing the knee
  // (the far knee is out of reach from up here).
  const uf = computeBodyFrames(under, B);
  over.armL = armReach(over, T, "L", mix3([0.14, 0.15, 0.64], v3add(uf.torsoPos, m3MulV(uf.torsoRot, [0.05, 0.44, 0.11])), e), 0.1, 0.95);
  over.armR = armReach(over, T, "R", mix3(SIDE_HIP_HAND, v3add(knee, [-0.06, 0.09, 0.03]), e), 0.1, mix(0.3, 0.9, e), SIDE_HIP_ELBOW);
  // Underneath: hands come to the knee on the belly to push it off.
  for (const side of ["L", "R"] as const) {
    const solved = armReach(under, B, side, v3add(knee, [side === "L" ? 0.06 : -0.06, 0.04, 0.03]), 0.3, 0.7);
    under[armKey(side)] = lerpArm(under[armKey(side)], solved, e);
  }
  under.torsoTremor = 0.25 * e;
  return { bottom: under, top: over };
}

// Half guard, and getting back to closed guard from it. `recover` 0 = half
// guard: the opponent chest-down past one leg, the guard player on their
// side holding the other leg between their own; 1 = hips shrimped out, the
// free knee brought through and both legs round the waist again.
export function computeHalfGuardPoses(tMs: number, recover = 0, pass = 0): ScenePoses {
  if (pass > 0) return guardPass(pass, computeHalfGuardPoses(tMs), HALF_GUARD_PASS, (p) => kneelGuardPass(tMs, p, true));
  const r = clamp01(recover);
  const e = ease(r);
  const shrimp = Math.sin(Math.PI * r); // hips go out, then come back square
  const B = BOTTOM_PLACEMENT;
  const T = TOP_PLACEMENT;
  const w = neutralDraft(breathOscillator(tMs, 0.5), kneelLeg(0.44));
  const u = neutralDraft(breathOscillator(tMs, 0.45, Math.PI * 0.6), kneelLeg(0.44));

  // Opponent: low over the hips, driving the chest down; rises back to a
  // kneel as the guard closes.
  u.pelvisX = mix(0.13, 0, e);
  u.pelvisY = mix(0.38, 0.43, e);
  const uz = mix(-0.30, -0.35, e);
  u.pelvisZ = topZ(uz);
  u.pelvisPitch = mix(0.555, 0, e);
  u.torsoPitch = mix(0.75, 0.50, e);
  u.headPitch = 0.3;
  // Trapped leg (the −x one) lies between the guard player's legs; the free
  // leg is back and out for base.
  u.legL = legAim(u, T, "L", mix3([-0.06, KNEE_ON_MAT, uz + 0.24], [-0.24, KNEE_ON_MAT, uz + 0.20], e),
    mix3([-0.02, 0.05, uz - 0.12], [-0.21, 0.04, uz - 0.16], e), 0.6);
  u.legR = legAim(u, T, "R", mix3([0.40, KNEE_ON_MAT, uz + 0.10], [0.24, KNEE_ON_MAT, uz + 0.20], e),
    mix3([0.50, 0.05, uz - 0.25], [0.21, 0.04, uz - 0.16], e), 0.6);
  const sunkU = 0.04 - lowestJointY(u, T);
  if (sunkU > 0) u.pelvisY += sunkU;

  // Guard player: on the side facing the trapped leg, hips on the mat;
  // shrimps away, then squares up with the hips lifting into the lock.
  w.pelvisX = -0.10 * (1 - e) - shrimp * 0.16;
  w.pelvisY = mix(0.17, 0.32, ease((r - 0.6) / 0.4));
  w.pelvisZ = shrimp * 0.08;
  w.pelvisPitch = -Math.PI / 2 + mix(SUPINE_UNLOCKED_PITCH, SUPINE_LOCKED_PITCH, ease((r - 0.6) / 0.4));
  w.pelvisYaw = mix(0.505, 0, e) + shrimp * 0.25; // rolled toward the trapped leg
  w.torsoPitch = mix(0.25, 0.10, e);
  w.headPitch = 0.45;
  const uf = computeBodyFrames(u, T);
  const px = plusXSide(w, B);
  const mx = other(px);
  const behind = (x: number): V3 => [x, uf.pelvisPos[1] + 0.05, uf.pelvisPos[2] - 0.12];
  // Half guard: both legs scissor the trapped thigh. Recovery: the outside
  // (+x) knee comes across the hip line as a shield, then both wrap.
  const trappedKnee: V3 = [-0.06, KNEE_ON_MAT, uz + 0.24];
  const shield = v3add(uf.pelvisPos, [0.10, 0.02, 0.16]);
  const wrapP = ease((r - 0.55) / 0.45);
  w[legKey(mx)] = legReach(w, B, mx, mix3(v3add(trappedKnee, [-0.01, 0.07, -0.325]), behind(0.05), wrapP),
    [-0.42, 0.50, uz + 0.25], mix(0.4, 0.55, wrapP));
  w[legKey(px)] = legReach(w, B, px,
    mix3(mix3(v3add(trappedKnee, [0.15, 0.16, -0.185]), shield, ease(r / 0.5)), behind(-0.05), wrapP),
    [0.44, 0.50, uz + 0.25], mix(0.2, 0.55, wrapP));
  // Underhook on the trapped side, the other forearm framing at the neck;
  // both finish on the sleeves.
  const uf2 = uf;
  const neck = v3add(uf2.headPos, m3MulV(uf2.torsoRot, [-0.005, -0.2, 0.085]));
  const backOf = v3add(uf2.torsoPos, m3MulV(uf2.torsoRot, [-0.08, 0.235, -0.1]));
  // Opponent: cross-face and an underhook of their own, then posting on the
  // hips once the guard is back.
  const wf = computeBodyFrames(w, B);
  u.armR = armReach(u, T, "R", mix3([0.16, 0.13, 0.62], v3add(wf.pelvisPos, [0.26, 0.12, -0.03]), e), 0.1, mix(0.9, 0.3, e));
  u.armL = armReach(u, T, "L", mix3([-0.38, 0.05, 0.375], v3add(wf.pelvisPos, [-0.26, 0.12, -0.03]), e), 0.1, mix(0.6, 0.3, e));
  // The guard closes on both sleeves: the opponent's wrists are posted on the
  // hips, which is where the hands can actually reach (the collar of an
  // upright opponent is out of range from the back).
  const posted = computeBodyFrames(u, T);
  w[armKey(mx)] = armReach(w, B, mx, mix3(backOf, posted.handL, e), 0.2, 0.9);
  w[armKey(px)] = armReach(w, B, px, mix3(neck, posted.handR, e), 0.2, 0.9);
  return { bottom: w, top: u };
}

// Turtle, and taking the back from it. `take` 0 = the opponent on elbows
// and knees, the attacker chest-on-back behind them with a seatbelt grip;
// 1 = both rolled back to sitting with the hooks in (back control).
export function computeTurtlePoses(tMs: number, take = 0): ScenePoses {
  const t = clamp01(take);
  const e = ease(t);
  const B = BOTTOM_PLACEMENT;
  const T = TOP_PLACEMENT;
  const d = neutralDraft(breathOscillator(tMs, 0.6, Math.PI * 0.6), kneelLeg(0.44));
  const a = neutralDraft(breathOscillator(tMs, 0.5), kneelLeg(0.44));

  d.pelvisY = mix(0.37, 0.15, e);
  const dz = mix(-0.20, -0.05, e);
  d.pelvisZ = topZ(dz);
  d.pelvisPitch = mix(1.05, -0.28, e); // from folded forward to reclined
  d.torsoPitch = mix(0.55, 0.30, e);
  d.headPitch = 0.45;
  for (const sx of [-1, 1]) {
    const side: "L" | "R" = sx < 0 ? "L" : "R";
    // Knees tucked under the hips → legs out in front, feet on the mat.
    d[legKey(side)] = legReach(d, T, side,
      mix3([sx * 0.20, 0.04, dz - 0.38], [sx * 0.24, 0.06, 0.60], e),
      mix3([sx * 0.22, 0.0, dz + 0.45], [sx * 0.28, 0.60, 0.25], e), mix(0.6, 0, e));
  }
  const sunkD = 0.04 - lowestJointY(d, T);
  if (sunkD > 0) d.pelvisY += sunkD;

  a.pelvisY = mix(0.56, 0.16, e);
  a.pelvisZ = mix(-0.72, -0.33, e);
  a.pelvisPitch = -Math.PI - mix(0.75, -0.28, e); // over the back → leaning back
  a.pelvisRoll = Math.PI;
  a.torsoPitch = mix(0.20, 0.38, e);
  a.headPitch = 0.25;
  const px = plusXSide(a, B);
  for (const side of [px, other(px)]) {
    const sx = side === px ? 1 : -1;
    // Kneeling astride the hips → hooks inside the thighs.
    a[legKey(side)] = legReach(a, B, side,
      mix3([sx * 0.30, 0.05, -0.98], [sx * 0.11, 0.26, 0.19], e),
      mix3([sx * 0.34, 0.0, -0.40], [sx * 0.42, 0.40, -0.05], e), mix(0.6, -0.3, e));
  }
  const sunkA = 0.04 - lowestJointY(a, B);
  if (sunkA > 0) a.pelvisY += sunkA;

  const df = computeBodyFrames(d, T);
  const chest = v3add(df.torsoPos, m3MulV(df.torsoRot, [0, 0.3, 0.15]));
  const nearSh = df.shoulderL[0] < df.shoulderR[0] ? df.shoulderR : df.shoulderL;
  const farSh = df.shoulderL[0] < df.shoulderR[0] ? df.shoulderL : df.shoulderR;
  a[armKey(px)] = armReach(a, B, px, v3add(chest, [0.01, 0, 0]), 0.2, 0.95,
    v3add(nearSh, m3MulV(df.torsoRot, mix3([0.14, -0.2, -0.05], [0.01, 0.15, 0.01], e))));
  a[armKey(other(px))] = armReach(a, B, other(px), v3add(chest, [0.02, 0.02, 0.055]), 0.2, 0.95,
    v3add(farSh, m3MulV(df.torsoRot, mix3([-0.14, -0.2, -0.05], [-0.17, -0.17, 0.07], e))));
  for (const sx of [-1, 1]) {
    const side: "L" | "R" = sx < 0 ? "L" : "R";
    // Forearms on the mat guarding the neck → hands fighting the grip.
    d[armKey(side)] = armReach(d, T, side, mix3([sx * 0.14, 0.04, dz + 0.55], v3add(chest, [sx * 0.05, 0.02, 0.03]), e), 0.3, 0.9);
  }
  return { bottom: a, top: d };
}

// Double-leg takedown. `shot` 0 = standing in a collar-and-sleeve tie-up; 0.3 = level change;
// 0.55 = knee down between the feet, arms round both legs; 1 = the opponent
// on their back, the attacker over their hips on both knees.
export function computeTakedownPoses(tMs: number, shot = 0): ScenePoses {
  const p = clamp01(shot);
  const lvl = ease(p / 0.35);
  const drive = ease((p - 0.3) / 0.4);
  const fall = ease((p - 0.5) / 0.5);
  const shoot = drive * (1 - ease((p - 0.8) / 0.2));
  const fallArc = Math.sin(Math.PI * fall);
  const B = BOTTOM_PLACEMENT;
  const T = TOP_PLACEMENT;
  const w = neutralDraft(breathOscillator(tMs, 0.5), kneelLeg(0.44));
  const u = neutralDraft(breathOscillator(tMs, 0.45, Math.PI * 0.6), kneelLeg(0.44));

  // Opponent goes from standing to flat on the back, head away.
  u.pelvisY = mix(0.86, 0.12, fall) - fallArc * 0.14;
  const uz = mix(-0.35, -1.00, fall) - 0.01 * fallArc;
  u.pelvisZ = topZ(uz);
  u.pelvisPitch = mix(0.10 * drive, -Math.PI / 2 + 0.03, fall) + 0.20 * fallArc;
  u.torsoPitch = mix(0.25, 0.05, fall);
  u.headPitch = 0.3;
  for (const sx of [-1, 1]) {
    const side: "L" | "R" = sx < 0 ? "L" : "R";
    const standing: V3 = [sx * 0.18, 0.07, -0.37];
    const lifted: V3 = [sx > 0 ? 0.10 : -0.20, 0.30, -0.25];
    // The attacker cuts the corner and lands astride the leg on their side
    // (+x): that leg ends long between their knees, the other knee up and wide.
    const landed: V3 = sx > 0 ? [0.19, 0.06, -0.24] : [-0.48, 0.06, -0.52];
    const foot = fall < 0.5 ? mix3(standing, lifted, fall * 2) : mix3(lifted, landed, fall * 2 - 1);
    u[legKey(side)] = legReach(u, T, side, foot, [sx > 0 ? 0.18 - 0.16 * fallArc : -0.45, 0.9, uz + 0.5]);
  }

  // Attacker: drop the level with the back straight, shoot the lead knee to
  // the mat, drive through, finish on both knees over the hips.
  w.pelvisX = mix(0.22 * shoot, 0.12, ease((p - 0.8) / 0.2));
  w.pelvisY = mix(mix(0.86, 0.56, lvl), 0.36, drive) + 0.145 * shoot;
  const wz = mix(mix(0.37, 0.30, lvl), mix(-0.02, -0.74, fall), drive) + 0.20 * shoot;
  w.pelvisZ = wz;
  w.pelvisPitch = mix(mix(0.0, 0.45, lvl), 0.80, drive) - fall * 0.25 - 0.20 * shoot;
  w.torsoPitch = mix(0.25, 0.10, lvl) - 0.20 * shoot; // leaning into the tie-up, then a straight back for the shot
  w.torsoYaw = 0.20 * shoot;
  w.headPitch = -0.2 + fall * 0.5; // eyes up while shooting
  const px = plusXSide(w, B);
  for (const side of [px, other(px)]) {
    const sx = side === px ? 1 : -1;
    const lead = sx < 0;
    const stand: V3 = [sx * 0.17, 0.07, mix(lead ? 0.33 : 0.45, lead ? 0.24 : 0.52, lvl)];
    const shotFoot: V3 = lead ? [sx * 0.10, 0.05, wz + 0.34] : [sx * 0.24, 0.07, wz + 0.50];
    const endFoot: V3 = [lead ? -0.07 : 0.40, 0.05, wz + 0.36];
    const ankle = mix3(mix3(stand, shotFoot, drive), endFoot, fall);
    const hint: V3 = [mix(sx * 0.30, lead ? -0.07 : 0.42, fall), lead ? -0.2 : 0.2, wz - 0.6];
    w[legKey(side)] = legReach(w, B, side, ankle, hint, 0.4 * drive);
  }
  const sunk = 0.04 - lowestJointY(w, B);
  if (sunk > 0) w.pelvisY += sunk;

  // Arms: hands up in front → wrapped behind both knees → posted on the
  // chest. The opponent's hands go to the shoulders, then frame.
  const uf = computeBodyFrames(u, T);
  const wf = computeBodyFrames(w, B);
  for (const side of [px, other(px)]) {
    const sx = side === px ? 1 : -1;
    // Tie-up: one hand on the collar, the other on the sleeve at the upper arm.
    const guard: V3 = sx > 0
      ? v3add(uf.torsoPos, m3MulV(uf.torsoRot, [0.06, 0.44, 0.11]))
      : v3add(uf.shoulderL[0] < 0 ? uf.shoulderL : uf.shoulderR, [0, -0.22, 0.08]);
    const knee = sx > 0 ? (uf.kneeL[0] > uf.kneeR[0] ? uf.kneeL : uf.kneeR) : (uf.kneeL[0] > uf.kneeR[0] ? uf.kneeR : uf.kneeL);
    const wrap = v3add(knee, [sx * 0.02, 0.02, -0.09]);
    const chest = v3add(uf.torsoPos, m3MulV(uf.torsoRot, [sx * 0.10, 0.30, 0.12]));
    w[armKey(side)] = armReach(w, B, side, mix3(mix3(guard, wrap, drive), chest, ease((p - 0.8) / 0.2)), 0.2, 0.9);
  }
  for (const sx of [-1, 1]) {
    const side: "L" | "R" = sx < 0 ? "L" : "R";
    const sh = side === "L" ? uf.shoulderL : uf.shoulderR;
    // The opponent holds both lapels.
    const wsh = (wf.shoulderL[0] < 0) === (sh[0] < 0) ? wf.shoulderL : wf.shoulderR;
    const guard: V3 = [wsh[0] * 0.5, wsh[1] - 0.06, wsh[2] - 0.12];
    const onShoulder: V3 = [wsh[0], wsh[1] + 0.04, wsh[2]];
    const frame = v3add(wf.pelvisPos, [sx * 0.15, 0.0, -0.10]);
    u[armKey(side)] = armReach(u, T, side, mix3(mix3(guard, onShoulder, drive), frame, ease((p - 0.75) / 0.25)), 0.2, 0.7);
  }
  return { bottom: w, top: u };
}

// Free standing phase (match_rules_v1 §7): both on their feet `gap` metres
// apart (pelvis to pelvis), each with a sleeve hand and a collar hand that
// reach for the opponent (0 = hands up in front, 1 = gripping), and a gait
// (stride phase in radians, walk 0..1). The pair is symmetric under a half
// turn, so either body can be the one that then shoots or pulls.
// `low` 0..1 = how far the stance is dropped; `frame` 0..1 = the free hand
// stiff-arming the opponent's collarbone.
export interface StandingSide { sleeve: number; collar: number; stride: number; walk: number; low?: number; frame?: number }
const STAND_REST: StandingSide = { sleeve: 0, collar: 0, stride: 0, walk: 0 };
export function computeStandingPoses(tMs: number, gap = 0.72, a: StandingSide = STAND_REST, b: StandingSide = STAND_REST): ScenePoses {
  const B = BOTTOM_PLACEMENT;
  const T = TOP_PLACEMENT;
  const w = neutralDraft(breathOscillator(tMs, 0.5), kneelLeg(0.44));
  const u = neutralDraft(breathOscillator(tMs, 0.45, Math.PI * 0.6), kneelLeg(0.44));
  const near = clamp01((1.3 - gap) / 0.5);
  const wz = gap / 2 + 0.01;
  const uz = -gap / 2 + 0.01;

  const aLow = a.low ?? 0, bLow = b.low ?? 0;
  // At the edge of gripping range the collar is out of arm's length: whoever
  // is reaching leans in for it. With both dropped low at close range the
  // heads go past each other (ear to ear) instead of through each other.
  const far = clamp01((gap - 0.78) / 0.17);
  const aLean = 0.16 * far * ease(Math.max(a.collar, a.sleeve));
  const bLean = 0.16 * far * ease(Math.max(b.collar, b.sleeve));
  const duck = 0.22 * aLow * bLow * clamp01((1.0 - gap) / 0.3);
  u.pelvisY = 0.86 - 0.15 * bLow - 0.02 * b.walk * Math.abs(Math.sin(b.stride));
  u.pelvisZ = topZ(uz);
  u.pelvisPitch = 0;
  u.torsoPitch = mix(0.10, 0.25, near) + 0.30 * bLow + bLean;
  u.torsoRoll = duck;
  u.headPitch = 0.3;
  for (const sx of [-1, 1]) {
    const side: "L" | "R" = sx < 0 ? "L" : "R";
    const step = Math.sin(b.stride) * sx * 0.10 * b.walk;
    const lift = Math.max(0, Math.cos(b.stride) * sx) * 0.07 * b.walk;
    u[legKey(side)] = legReach(u, T, side, [sx * 0.18, 0.07 + lift, uz - 0.02 + step], [sx * 0.30, 0.9, uz + 0.5]);
  }

  w.pelvisY = 0.86 - 0.15 * aLow - 0.02 * a.walk * Math.abs(Math.sin(a.stride));
  w.pelvisZ = wz;
  w.pelvisPitch = 0;
  w.torsoPitch = mix(0.10, 0.25, near) + 0.30 * aLow + aLean;
  w.torsoRoll = duck;
  w.headPitch = -0.2;
  const px = plusXSide(w, B);
  for (const side of [px, other(px)]) {
    const sx = side === px ? 1 : -1;
    const lead = sx < 0;
    const step = Math.sin(a.stride) * sx * 0.10 * a.walk;
    const lift = Math.max(0, Math.cos(a.stride) * sx) * 0.07 * a.walk;
    const ankle: V3 = [sx * 0.17, 0.07 + lift, wz + (lead ? -0.04 : 0.08) + step];
    w[legKey(side)] = legReach(w, B, side, ankle, [sx * 0.30, lead ? -0.2 : 0.2, wz - 0.6]);
  }

  // Hands: up in front of the own chest, or on the opponent's collar / sleeve.
  // The collar hands go first; each sleeve hand then closes on the elbow of
  // the opponent's collar arm where that arm actually is, so the grip stays
  // on the sleeve at every gap and stance. Up close the free hands stay
  // nearer the own chest so the two pairs of forearms do not cross.
  const uf = computeBodyFrames(u, T);
  const wf = computeBodyFrames(w, B);
  const upx = plusXSide(u, T);
  const wCollar = px;
  const uCollar = other(upx);
  const freeZ = mix(0.30, 0.16, clamp01((0.95 - gap) / 0.33));
  const freeHand = (mf: BodyFrames, side: "L" | "R"): V3 =>
    v3add(side === "L" ? mf.shoulderL : mf.shoulderR, m3MulV(mf.torsoRot, [0, -0.10, freeZ]));
  const collarArm = (me: Draft, place: RigPlacement, mf: BodyFrames, of: BodyFrames, side: "L" | "R", amt: number): void => {
    const grip = v3add(of.torsoPos, m3MulV(of.torsoRot, [0.06, 0.40, 0.14]));
    const k = ease(amt);
    me[armKey(side)] = armReach(me, place, side, mix3(freeHand(mf, side), grip, k), 0.2, 0.3 + 0.6 * k);
  };
  collarArm(w, B, wf, uf, wCollar, a.collar);
  collarArm(u, T, uf, wf, uCollar, b.collar);
  const uf2 = computeBodyFrames(u, T);
  const wf2 = computeBodyFrames(w, B);
  const sleeveArm = (
    me: Draft, place: RigPlacement, mf: BodyFrames, of: BodyFrames,
    side: "L" | "R", oppSide: "L" | "R", s: StandingSide, out: number,
  ): void => {
    const osh = oppSide === "L" ? of.shoulderL : of.shoulderR;
    const elbow = v3add(osh, v3scale(v3sub(oppSide === "L" ? of.bicepL : of.bicepR, osh), 2));
    const grip = v3add(mix3(elbow, oppSide === "L" ? of.handL : of.handR, 0.2), [out * 0.045, -0.02, 0]);
    const k = ease(s.sleeve);
    const fk = ease(s.frame ?? 0) * (1 - k);
    // The stiff arm lands on the front of that same shoulder, outside the arm
    // that is reaching for the collar, so the two arms run side by side.
    const post = v3add(osh, [out * 0.03, -0.02, out * -0.09]);
    me[armKey(side)] = armReach(me, place, side, mix3(mix3(freeHand(mf, side), grip, k), post, fk), 0.2, 0.3 + 0.6 * k);
  };
  sleeveArm(w, B, wf, uf2, other(px), uCollar, a, -1);
  sleeveArm(u, T, uf, wf2, upx, wCollar, b, 1);
  return { bottom: w, top: u };
}

// Bridge-and-roll escape (upa) from under the mount. `roll` 0 = mounted;
// 0.3 = one arm and the same-side foot trapped, the opponent hugged down
// chest to chest; 0.3–0.75 = bridge and roll over that side, both bodies
// turning about their own length; 1 = up on the knees inside their closed
// guard.
const UPA_ABREAST = 0.08;
export function computeUpaPoses(tMs: number, roll = 0): ScenePoses {
  const r = clamp01(roll);
  const hug = ease(r / 0.3);
  const turn = ease((r - 0.3) / 0.45);
  const rise = ease((r - 0.72) / 0.28);
  const bridge = Math.sin(Math.PI * clamp01((r - 0.22) / 0.4));
  const B = BOTTOM_PLACEMENT;
  const T = TOP_PLACEMENT;
  const start = computeOpponentMountPoses(tMs, 1);
  const w: Draft = { ...start.bottom };
  const u: Draft = { ...start.top };
  const X = 0.42 * turn; // the pair travels over to the trapped side
  const orb = Math.sin(Math.PI * turn);
  const over = turn * (1 - rise);

  // Opponent: pulled down flat, rolled onto the back (a turn about the
  // spine is yaw once the body is lying along z), ending as a guard player.
  // (Their hips are placed from the escaper's, below: the pair turns as one.)
  const uz = mix(0.12, 0.16, turn) + 0.025 * orb;
  u.pelvisZ = topZ(uz);
  u.pelvisPitch = mix(mix(0.25, 1.25, hug), Math.PI / 2 + 0.30, turn);
  u.pelvisYaw = Math.PI * turn;
  u.pelvisRoll = 0;
  u.torsoPitch = mix(0.20, 0.10, hug);
  u.headPitch = 0.3;
  u.headYaw = 0;
  // Escaper: bridge, roll with them (yaw about the spine), then push up to
  // a kneel between their legs.
  w.pelvisX = X + 0.23 * orb;
  // (Coming over the top they ride high: the opponent is underneath by then.)
  w.pelvisY = mix(0.12, 0.30, turn) + bridge * 0.14 + rise * 0.13 - 0.035 * orb + 0.115 * over +
    0.09 * Math.sin(Math.PI * clamp01((turn - 0.35) / 0.65));
  const wz = mix(0.0, -0.20, turn) + 0.015 * orb + 0.015 * over;
  w.pelvisZ = wz;
  w.pelvisPitch = mix(-Math.PI / 2 - 0.05, -0.30, rise);
  w.pelvisYaw = Math.PI * turn;
  w.pelvisRoll = 0;
  w.torsoPitch = mix(0.05, 0.26, rise);
  w.headPitch = 0.35;
  w.headYaw = 0;

  // Rolling over swaps which world side each limb is on, so targets are
  // written per rig side: where that limb starts and where it ends.
  const wSide = (side: "L" | "R"): { s0: number; s1: number } => {
    const s0 = plusXSide(start.bottom, B) === side ? 1 : -1;
    return { s0, s1: -s0 };
  };
  for (const side of ["L", "R"] as const) {
    const { s0, s1 } = wSide(side);
    // Feet planted for the bridge → kneeling under the hips.
    const knee = mix3([s0 * 0.22, 0.42, -0.34], [X + s1 * 0.24, KNEE_ON_MAT, wz + 0.20], turn);
    const ankle = mix3([s0 * 0.20, 0.05, -0.50], [X + s1 * 0.21, 0.04, wz - 0.16], turn);
    w[legKey(side)] = legAim(w, B, side, knee, ankle, mix(0, 0.6, turn));
  }
  const sunkW = 0.04 - lowestJointY(w, B);
  if (sunkW > 0) w.pelvisY += sunkW;
  const wf = computeBodyFrames(w, B);
  // The opponent's hips ride round the escaper's as the pair turns: above at
  // the start, alongside half-way, underneath at the end.
  const apart = mix(mix(0.27, 0.20, hug), 0.22, turn) + UPA_ABREAST * orb;
  u.pelvisX = wf.pelvisPos[0] - apart * Math.sin(Math.PI * turn);
  u.pelvisY = wf.pelvisPos[1] + apart * Math.cos(Math.PI * turn);
  for (const side of ["L", "R"] as const) {
    const s0 = side === "R" ? 1 : -1; // top rig: R starts on +x
    // Astride on the knees → legs locked behind the escaper's back. The legs
    // stay astride the escaper's trunk all the way round: knee and foot are
    // offsets from the escaper's hips, turned with the roll (the −x knee
    // stays down as the pivot, the +x leg goes up and over).
    const th = Math.PI * turn;
    const about = (fx: number, fy: number, z: number): V3 => [
      wf.pelvisPos[0] + fx * Math.cos(th) - fy * Math.sin(th),
      wf.pelvisPos[1] + fx * Math.sin(th) + fy * Math.cos(th),
      z,
    ];
    const lock = ease((turn - 0.5) / 0.5);
    const knee = about(s0 * 0.30, mix(KNEE_ON_MAT - wf.pelvisPos[1], -0.16, turn), mix(0.24, wz + 0.10, turn));
    const foot = about(mix(s0 * 0.26, -s0 * 0.04, lock), mix(0.05 - wf.pelvisPos[1], -0.06, turn), mix(-0.12, wz - 0.17, turn));
    u[legKey(side)] = legAim(u, T, side, knee, foot, mix(0.6, 0.55, turn));
  }
  const sunkU = 0.04 - lowestJointY(u, T);
  if (sunkU > 0) u.pelvisY += sunkU;

  // Arms. Escaper: one arm traps the opponent's arm at the elbow, the other
  // wraps the back; after the roll both post on the hips. Opponent: hands
  // from the collar to the mat as they are pulled down, then up to the
  // escaper's collar from the guard.
  const uf = computeBodyFrames(u, T);
  for (const side of ["L", "R"] as const) {
    const { s0, s1 } = wSide(side);
    const hugPoint = v3add(uf.torsoPos, m3MulV(uf.torsoRot, [s0 * 0.14, 0.26, -0.08]));
    const post = v3add(uf.pelvisPos, [s1 * 0.22, 0.10, -0.06]);
    const cur = side === "L" ? wf.handL : wf.handR;
    w[armKey(side)] = armReach(w, B, side, mix3(mix3(cur, hugPoint, hug), post, rise), 0.3, mix(0.9, 0.3, rise));
  }
  const wf2 = computeBodyFrames(w, B);
  for (const side of ["L", "R"] as const) {
    const s0 = side === "R" ? 1 : -1;
    const collar = v3add(wf2.torsoPos, m3MulV(wf2.torsoRot, [-s0 * 0.07, 0.42, 0.11]));
    // The arm on the side they travel to is the trapped one: it stays hugged
    // to the escaper's chest and cannot post.
    const matPost: V3 = s0 > 0 ? collar : [s0 * 0.34, 0.04, 0.72];
    const guardGrip = v3add(wf2.torsoPos, m3MulV(wf2.torsoRot, [s0 * 0.08, 0.40, 0.12]));
    u[armKey(side)] = armReach(u, T, side, mix3(mix3(collar, matPost, hug), guardGrip, rise), 0.2, 0.8);
  }
  return { bottom: w, top: u };
}

// ---- Keyed stages -----------------------------------------------------------
// The positions below move through several distinct key poses. `keyed` reads
// a value at stage `a` from one value per stop, easing between neighbours.
function keyed(a: number, stops: readonly number[], vals: readonly number[]): number {
  if (a <= stops[0]!) return vals[0]!;
  for (let i = 1; i < stops.length; i++) {
    if (a <= stops[i]!) return mix(vals[i - 1]!, vals[i]!, ease((a - stops[i - 1]!) / (stops[i]! - stops[i - 1]!)));
  }
  return vals[vals.length - 1]!;
}
function keyed3(a: number, stops: readonly number[], vals: readonly V3[]): V3 {
  if (a <= stops[0]!) return vals[0]!;
  for (let i = 1; i < stops.length; i++) {
    if (a <= stops[i]!) return mix3(vals[i - 1]!, vals[i]!, ease((a - stops[i - 1]!) / (stops[i]! - stops[i - 1]!)));
  }
  return vals[vals.length - 1]!;
}

// Armbar from closed guard, on the opponent's right arm (rig R, world +x).
// `bar` 0 = closed guard with both hands on that arm; 0.3 = the same-side foot
// on their hip, the hips lifted and starting to turn; 0.65 = turned square
// across them, both shins across the FRONT of their trunk (upper chest and
// belly), pushing them back off their knees; 1 = the opponent flat on their
// back, the attacker lying square to them at the trapped shoulder with both
// legs over the chest and the belly, the arm drawn up between the thighs
// along the attacker's body, hips lifted into the straightened elbow.
// (Reviewed 2026-12-29: the old finish left the opponent kneeling face down
// with the legs across their back and head — the legs were on the wrong side
// of the body and the arm pointed down.)
const ARMBAR_STOPS = [0, 0.3, 0.65, 1] as const;
export function computeArmbarPoses(tMs: number, bar = 0): ScenePoses {
  const a = clamp01(bar);
  const K = ARMBAR_STOPS;
  const B = BOTTOM_PLACEMENT;
  const T = TOP_PLACEMENT;
  const w = neutralDraft(breathOscillator(tMs, 0.5), kneelLeg(0.44));
  const u = neutralDraft(breathOscillator(tMs, 0.45, Math.PI * 0.6), kneelLeg(0.44));
  const fall = ease((a - 0.65) / 0.35);
  const fallArc = Math.sin(Math.PI * clamp01((a - 0.65) / 0.35));

  // Opponent: kneeling in the guard, pulled down, then pushed back by the
  // legs across the chest until they sit through and land on their back,
  // head away from where the guard player's head was.
  const uz = keyed(a, K, [-0.35, -0.35, -0.35, 0.05]);
  u.pelvisY = keyed(a, K, [0.43, 0.43, 0.43, 0.14]) + 0.04 * fallArc;
  u.pelvisZ = topZ(uz + 0.20 * fallArc);
  u.pelvisPitch = keyed(a, K, [0.05, 0.15, 0.10, -Math.PI / 2]) - 0.03 * fallArc;
  u.torsoPitch = keyed(a, K, [0.50, 0.70, 0.45, 0.0]);
  // On the back, turning about the spine draws the trapped shoulder up off
  // the mat onto the attacker's hips.
  u.torsoYaw = keyed(a, K, [0, -0.10, -0.12, -0.24]);
  u.headPitch = keyed(a, K, [0.35, 0.35, 0.2, 0.1]);
  const kn = kneelUnder(u, 0.02);
  u.legL = kn.legL;
  u.legR = kn.legR;
  if (fall > 0) {
    // Knees up, soles on the mat in front of the hips.
    u.legL = lerpLeg(kn.legL, legReach(u, T, "L", [-0.17, 0.06, uz + 0.52], [-0.22, 1.0, uz + 0.30]), fall);
    u.legR = lerpLeg(kn.legR, legReach(u, T, "R", [0.17, 0.06, uz + 0.52], [0.22, 1.0, uz + 0.30]), fall);
  }
  const sunkU = 0.04 - lowestJointY(u, T);
  if (sunkU > 0) u.pelvisY += sunkU;

  // Guard player: on the back, turning a quarter so the head goes out to +x,
  // then following the opponent down to sit tight against the trapped
  // shoulder.
  w.pelvisX = keyed(a, K, [0, 0.04, 0.12, 0.44]) - 0.20 * fallArc;
  w.pelvisY = keyed(a, K, [0.32, 0.30, 0.30, 0.13]);
  w.pelvisZ = keyed(a, K, [0, 0.0, -0.03, -0.49]) - 0.03 * fallArc;
  w.pelvisPitch = -Math.PI / 2 + keyed(a, K, [SUPINE_LOCKED_PITCH, -0.25, -0.20, -0.02]);
  // Lying on the back, turning the heading is the pelvis roll.
  w.pelvisRoll = keyed(a, K, [0, 0.45, 1.25, Math.PI / 2]) + 0.155 * fallArc;
  w.torsoPitch = keyed(a, K, [0.25, 0.20, 0.12, 0.05]);
  w.headPitch = 0.4;

  const uf = computeBodyFrames(u, T);
  const behind = (x: number): V3 => [x, uf.pelvisPos[1] + 0.05, uf.pelvisPos[2] - 0.12];
  const onFront = (x: number, y: number, z: number): V3 => v3add(uf.torsoPos, m3MulV(uf.torsoRot, [x, y, z]));
  // Head-side leg (rig L, +x at the start): locked → foot on the hip → shin
  // across the upper chest. Other leg: locked → knee on the flank → shin
  // across the belly. Both stay on the front of the trunk from 0.65 on.
  w.legL = legReach(w, B, "L",
    v3add(keyed3(a, K, [behind(0.05), v3add(uf.pelvisPos, [0.17, 0.02, 0.10]), onFront(-0.24, 0.40, 0.17), onFront(-0.25, 0.40, 0.07)]), m3MulV(uf.torsoRot, [0.06 * fallArc, 0, -0.20 * fallArc])),
    keyed3(a, K, [[0.42, 0.57, -0.175], [0.50, 0.60, -0.05], onFront(0.10, 0.40, 0.60), onFront(0.05, 0.42, 0.60)]),
    keyed(a, K, [0.55, 0.2, 0.3, 0.5]));
  w.legR = legReach(w, B, "R",
    v3add(keyed3(a, K, [behind(-0.05), v3add(uf.pelvisPos, [-0.22, 0.10, -0.04]), onFront(-0.24, 0.10, 0.17), onFront(-0.25, 0.12, 0.07)]), m3MulV(uf.torsoRot, [0.20 * fallArc, 0, 0.145 * fallArc])),
    keyed3(a, K, [[-0.42, 0.57, -0.175], [-0.40, 0.70, -0.15], onFront(0.10, 0.10, 0.60), onFront(0.05, 0.10, 0.60)]),
    keyed(a, K, [0.55, 0.4, 0.5, 0.5]));
  const sunkW = 0.04 - lowestJointY(w, B);
  if (sunkW > 0) w.pelvisY += sunkW;

  // The trapped arm: reaching into the collar → wrist pinned to the chest,
  // elbow over the hips. Both of the guard player's hands hold that wrist.
  const wf = computeBodyFrames(w, B);
  const chestW = v3add(wf.torsoPos, m3MulV(wf.torsoRot, [0, mix(0.26, 0.24, fall), mix(0.13, 0.19, fall)]));
  const wrist = mix3(v3add(wf.torsoPos, m3MulV(wf.torsoRot, [-0.06, 0.30, 0.16])), chestW, ease(a / 0.65));
  u.armR = armReach(u, T, "R", wrist, 0.1, 0.5);
  // Their free hand posts on the mat beside the guard player's ribs, and ends
  // lying on the mat at their own side.
  u.armL = armReach(u, T, "L", keyed3(a, K, [v3add(wf.pelvisPos, [-0.26, 0.12, -0.03]), [-0.30, 0.04, 0.10], [-0.32, 0.04, 0.12], [-0.50, 0.06, uz - 0.07]]), 0.1, 0.3);
  const uf2 = computeBodyFrames(u, T);
  w.armL = armReach(w, B, "L", v3add(uf2.handR, [0.0, 0.0, -0.03]), 0.25, 0.95);
  w.armR = armReach(w, B, "R", v3add(uf2.handR, [0.0, 0.02, 0.04]), 0.25, 0.95);
  return { bottom: w, top: u };
}

// X-guard sweep. The guard player is under a standing opponent: their −x
// leg rests on the shoulder, hugged by the arm, and both feet cross on the
// far (+x) thigh — one hooked behind the knee, one in the hip crease.
// `sweep` 0 = the X set; 0.35 = legs extended, the far leg driven away and
// the opponent stretched off balance; 0.7 = the opponent down on the hip,
// the guard player sitting up on a posted hand; 1 = up on the knees over
// them, still holding the leg.
const XGUARD_STOPS = [0, 0.35, 0.7, 1] as const;
export function computeXGuardPoses(tMs: number, sweep = 0, pass = 0): ScenePoses {
  if (pass > 0) return guardPass(pass, computeXGuardPoses(tMs), X_GUARD_PASS, (p) => computeDlrGuardPoses(tMs, 0, p));
  const a = clamp01(sweep);
  const K = XGUARD_STOPS;
  const B = BOTTOM_PLACEMENT;
  const T = TOP_PLACEMENT;
  const w = neutralDraft(breathOscillator(tMs, 0.5), kneelLeg(0.44));
  const u = neutralDraft(breathOscillator(tMs, 0.45, Math.PI * 0.6), kneelLeg(0.44));

  u.pelvisX = keyed(a, K, [0.02, 0.12, 0.45, 0.58]);
  u.pelvisY = keyed(a, K, [0.80, 0.76, 0.26, 0.16]);
  const uz = keyed(a, K, [-0.20, -0.30, -0.50, -0.55]);
  u.pelvisZ = topZ(uz);
  u.pelvisPitch = keyed(a, K, [0.10, 0.0, -0.85, -1.30]);
  u.pelvisRoll = keyed(a, K, [0, -0.15, -0.30, -0.20]);
  u.torsoPitch = keyed(a, K, [0.40, 0.45, 0.35, 0.20]);
  u.headPitch = 0.3;
  // The leg on the shoulder, then carried up as the guard player rises.
  // (Sitting up, it is under the armpit beside the ribs — not through the trunk.)
  const heldAnkle = keyed3(a, K, [[-0.34, 0.10, 0.16], [-0.34, 0.12, 0.14], [-0.30, 0.42, 0.04], [-0.02, 0.50, -0.22]]);
  u.legL = legReach(u, T, "L", heldAnkle, [-0.5, 0.6, uz + 0.5], 0);
  const farFoot = keyed3(a, K, [[0.34, 0.07, -0.24], [0.62, 0.28, -0.50], [1.02, 0.10, -0.88], [1.16, 0.08, -0.98]]);
  u.legR = legReach(u, T, "R", farFoot, [farFoot[0] * 1.1, 0.75, uz + 0.4], 0);
  const sunkU = 0.04 - lowestJointY(u, T);
  if (sunkU > 0) u.pelvisY += sunkU;
  const uf = computeBodyFrames(u, T);

  w.pelvisX = keyed(a, K, [0.06, 0.06, -0.06, 0.22]);
  // Sitting → combat base goes through a lift off the posted hand.
  const riseX = Math.sin(Math.PI * clamp01((a - 0.7) / 0.3));
  w.pelvisY = keyed(a, K, [0.19, 0.24, 0.22, 0.42]) + riseX * 0.06;
  w.pelvisZ = keyed(a, K, [-0.105, -0.125, -0.08, -0.28]);
  w.pelvisPitch = keyed(a, K, [-Math.PI / 2 - 0.20, -Math.PI / 2 - 0.30, -0.55, 0.10]);
  w.pelvisRoll = keyed(a, K, [-0.25, -0.25, -0.10, 0]);
  w.torsoPitch = keyed(a, K, [0.30, 0.22, 0.45, 0.35]);
  w.headPitch = 0.35;
  // Feet crossed on the far thigh → planted to sit up → combat base: the
  // knee nearer the opponent down, the other foot planted in front.
  const behindKnee = v3add(uf.kneeR, [-0.03, -0.08, 0.03]);
  const hipCrease = v3add(uf.pelvisPos, m3MulV(uf.pelvisRot, [0.22, -0.06, 0.10]));
  w.legL = legReach(w, B, "L",
    keyed3(a, K, [behindKnee, behindKnee, [0.30, 0.05, -0.30], [0.42, 0.04, 0.02]]),
    keyed3(a, K, [[0.6, 0.5, 0.1], [0.6, 0.5, 0.0], [0.45, 0.6, 0.0], [0.42, 0.0, -0.45]]),
    keyed(a, K, [0.9, 0.9, 0, 0.6]));
  w.legR = legReach(w, B, "R",
    keyed3(a, K, [hipCrease, hipCrease, [-0.34, 0.05, 0.20], [0.10, 0.05, -0.58]]),
    keyed3(a, K, [[-0.2, 0.9, 0.2], [-0.2, 0.9, 0.0], [-0.6, 0.3, 0.3], [0.08, 0.7, -0.6]]),
    keyed(a, K, [0.2, -0.2, 0.3, 0]));
  const sunkW = 0.04 - lowestJointY(w, B);
  if (sunkW > 0) w.pelvisY += sunkW;

  // The −x arm hugs the leg on the shoulder; the +x hand holds the far knee,
  // posts on the mat to sit up, then pins the knee down.
  w.armR = armReach(w, B, "R", v3add(heldAnkle, [0.05, 0.08, -0.04]), 0.2, 0.95);
  w.armL = armReach(w, B, "L",
    // The hand stays on the mat until the knee is under the hips.
    a <= 0.7
      ? keyed3(a, K, [v3add(uf.kneeR, [-0.06, 0.04, 0.06]), v3add(uf.kneeR, [-0.06, 0.04, 0.06]), [0.40, 0.04, 0.22], [0.40, 0.04, 0.22]])
      : mix3([0.40, 0.04, 0.22], v3add(uf.kneeR, [-0.04, 0.06, 0.04]), ease((a - 0.88) / 0.12)),
    0.2, keyed(a, K, [0.9, 0.9, 0.1, 0.8]));
  // Opponent: hands down on the knees for balance → reaching for the mat.
  const wf = computeBodyFrames(w, B);
  u.armL = armReach(u, T, "L", keyed3(a, K, [v3add(wf.kneeR, [0, 0.05, 0]), v3add(wf.kneeR, [0, 0.08, 0]), [0.10, 0.04, uz - 0.40], [0.22, 0.04, uz - 0.45]]), 0.1, 0.3);
  u.armR = armReach(u, T, "R", keyed3(a, K, [v3add(wf.kneeL, [0, 0.05, 0]), [0.55, 0.60, uz + 0.30], [0.80, 0.04, uz - 0.35], [0.95, 0.04, uz - 0.30]]), 0.1, 0.3);
  return { bottom: w, top: u };
}

// Single-leg X on the opponent's +x leg. The guard player's hips sit under
// that knee: the outside leg wraps the thigh with its foot in the hip, the
// inside foot hooks behind the knee, and the arm pins the ankle to the ribs.
// `out` 0 = the guard set; 0.4 = hips and legs extended, the opponent driven
// backward off the trapped foot; 0.75 = the opponent sat down, the guard
// player sitting up after them; 1 = up on the knees with the leg controlled.
// `lock` 0..1 instead falls back for the straight ankle lock: the foot is
// trapped in the armpit, the hips bridge and the back arches.
const SINGLEX_STOPS = [0, 0.4, 0.75, 1] as const;
// Saddle (inside sankaku / cross ashi): the opponent sat down, their +x leg pulled
// across the attacker's body to the far hip; the attacker on the back beside that
// hip, both legs triangled round the thigh. `lock` = straight ankle lock (hips
// through, back arched); `out` = coming up on top (the single-leg X finish).
export function computeSaddlePoses(tMs: number, out = 0, lock = 0, pass = 0): ScenePoses {
  if (pass > 0) return guardPass(pass, computeSaddlePoses(tMs), SINGLE_X_PASS, (p) => computeDlrGuardPoses(tMs, 0, p));
  const k = ease(clamp01(lock));
  const B = BOTTOM_PLACEMENT;
  const T = TOP_PLACEMENT;
  const w = neutralDraft(breathOscillator(tMs, 0.5), kneelLeg(0.44));
  const u = neutralDraft(breathOscillator(tMs, 0.45, Math.PI * 0.6), kneelLeg(0.44));

  // Opponent: on the seat, leaning back on both hands, the free foot planted.
  const uz = -0.62;
  u.pelvisX = 0.10; u.pelvisY = 0.17; u.pelvisZ = topZ(uz);
  u.pelvisPitch = -0.45 - 0.15 * k; u.torsoPitch = 0.30; u.headPitch = 0.35;
  const trapped: V3 = [-0.12, 0.30 + 0.04 * k, 0.06];
  u.legR = legReach(u, T, "R", trapped, [0.20, 0.90, -0.20], 0.3);
  u.legL = legReach(u, T, "L", [-0.36, 0.07, -0.22], [-0.45, 0.80, -0.30], 0);
  const sunkU = 0.04 - lowestJointY(u, T);
  if (sunkU > 0) u.pelvisY += sunkU;
  u.armL = armReach(u, T, "L", [-0.26, 0.03, uz - 0.34], 0.1, 0.2);
  u.armR = armReach(u, T, "R", [0.40, 0.03, uz - 0.32], 0.1, 0.2);
  const uf = computeBodyFrames(u, T);

  // Attacker: hips tight to the trapped hip, turned a little toward the leg.
  w.pelvisX = 0.30; w.pelvisY = 0.17 + 0.05 * k; w.pelvisZ = -0.20 - 0.04 * k;
  w.pelvisPitch = -Math.PI / 2 - 0.20 - 0.20 * k;
  w.pelvisRoll = -0.325;
  w.torsoPitch = 0.30 - 0.40 * k; w.headPitch = 0.35 - 0.35 * k;
  // The outside (+x) leg goes over the top of the thigh at the hip; the inside
  // leg comes up between the legs and its foot locks under that knee: the triangle.
  const hipTop = v3add(uf.pelvisPos, m3MulV(uf.pelvisRot, [0.10, 0.20, 0.115]));
  w.legL = legReach(w, B, "L", hipTop, [0.60, 0.55, -0.35], 0.4);
  const wl = computeBodyFrames(w, B);
  w.legR = legReach(w, B, "R", v3add(wl.kneeL, [0.055, -0.12, -0.04]), [-0.10, 0.45, -0.50], 0.8);
  const sunkW = 0.04 - lowestJointY(w, B);
  if (sunkW > 0) w.pelvisY += sunkW;
  // Both arms hold the foot to the chest on the far side.
  w.armR = armReach(w, B, "R", v3add(trapped, [-0.03, 0.04, 0.02]), 0.25, 0.95);
  w.armL = armReach(w, B, "L", v3add(trapped, [0.08, 0.02, -0.06]), 0.25, 0.95);

  const o = clamp01(out);
  if (o <= 0) return { bottom: w, top: u };
  const up = computeSingleXPoses(tMs, 0.6 + 0.4 * o);
  const wgt = ease(o / 0.6);
  return { bottom: lerpBodyPose(w, up.bottom, wgt), top: lerpBodyPose(u, up.top, wgt) };
}

// Imanari roll: a rolling entry from standing onto the opponent's lead (+x) leg.
// 0 = standing just outside the lead foot, out of grip range; 0.18 = angle step
// outside that foot and level change, the same-side (+x) arm going underhand behind
// that knee, where it stays; 0.38 = the other hand posted on the mat, the hooking
// arm's shoulder tucked outside the foot (the roll goes round the outside of the
// leg, over that shoulder), hips driving up and
// over (0.48: the legs still trail behind); 0.58 = inverted on the shoulder beside
// the leg, back to the opponent, the legs coming over the top; 0.80 = landing on the back under the knee, the outside leg across
// the hip and the inside leg behind the knee; 1 = the saddle the game goes on
// from (computeSaddlePoses): the opponent has sat down. The pelvis pitch runs a full forward roll, written
// from −2π so that it ends on the supine angle without a wrap: start it with a snap.
// `gap` is the distance the roll starts from (the opponent stays at z = −0.25).
// `miss` = the opponent got the hips back: they step away and nothing is caught.
const IMANARI_STOPS = [0, 0.18, 0.38, 0.48, 0.58, 0.80, 1] as const;
export function computeImanariRollPoses(tMs: number, roll = 0, gap = 1.30, miss = 0): ScenePoses {
  const a = clamp01(roll);
  const m = clamp01(miss);
  const K = IMANARI_STOPS;
  const B = BOTTOM_PLACEMENT;
  const T = TOP_PLACEMENT;
  const far = Math.min(1.6, Math.max(0.9, gap)) - 1.30;
  const dz: V3 = [0, 0, far * keyed(a, K, [1, 0.7, 0.35, 0.175, 0, 0, 0])];
  const end = computeSaddlePoses(tMs);
  const w = neutralDraft(breathOscillator(tMs, 0.5), kneelLeg(0.44));
  let u = neutralDraft(breathOscillator(tMs, 0.45, Math.PI * 0.6), kneelLeg(0.44));

  // Opponent: standing with the +x foot forward. Once the legs are on (0.5 →),
  // the knee is bent in and the hands come down: the single-leg X picture.
  const uz = -0.25 - 0.40 * m;
  const trapped: V3 = [0.22, 0.07, 0.10 - 0.40 * m];
  u.pelvisX = 0.10; u.pelvisY = 0.86; u.pelvisZ = topZ(uz);
  u.pelvisPitch = 0.05; u.torsoPitch = keyed(a, K, [0.18, 0.20, 0.30, 0.35, 0.40, 0.40, 0.40]); u.headPitch = 0.3;
  u.legR = legReach(u, T, "R", trapped, [0.45, 0.8, uz + 0.5], 0);
  u.legL = legReach(u, T, "L", [-0.26, 0.07, -0.40 - 0.40 * m], [-0.40, 0.7, uz + 0.5], 0);
  const sunkU = 0.04 - lowestJointY(u, T);
  if (sunkU > 0) u.pelvisY += sunkU;
  u.armL = armReach(u, T, "L", keyed3(a, K, [[-0.16, 1.08, 0.12], [-0.14, 1.00, 0.16], [0.00, 0.80, 0.22], [0.025, 0.75, 0.21], [0.05, 0.70, 0.20], [0.05, 0.60, 0.15], [0.05, 0.60, 0.15]]), 0.1, 0.3);
  u.armR = armReach(u, T, "R", keyed3(a, K, [[0.30, 1.08, 0.12], [0.32, 1.00, 0.18], [0.36, 0.80, 0.26], [0.35, 0.75, 0.24], [0.34, 0.70, 0.22], [0.30, 0.60, 0.15], [0.30, 0.60, 0.15]]), 0.1, 0.3);
  u = { ...lerpBodyPose(u, end.top, ease((a - 0.5) / 0.4) * (1 - m)) };
  const uf = computeBodyFrames(u, T);

  const theta = keyed(a, K, [0, 0.35, 1.75, 2.50, 3.25, 4.15, Math.PI * 1.5 - 0.15]);
  w.pelvisPitch = -2 * Math.PI + theta;
  w.pelvisX = keyed(a, K, [0.36, 0.46, 0.56, 0.52, 0.44, 0.16, 0.04]);
  w.pelvisY = keyed(a, K, [0.86, 0.58, 0.60, 0.67, 0.74, 0.40, 0.18]);
  w.pelvisZ = keyed(a, K, [1.05, 0.90, 0.74, 0.42, 0.10, -0.04, -0.12]) + dz[2];
  w.pelvisRoll = keyed(a, K, [0, -0.10, -0.30, -0.35, -0.40, -0.15, 0]);
  w.pelvisYaw = keyed(a, K, [0, 0.20, 0.30, 0.25, 0.20, 0, 0]);
  w.torsoPitch = keyed(a, K, [0.15, 0.55, 0.95, 0.975, 1.00, 0.60, 0.30]);
  w.headPitch = keyed(a, K, [0.20, 0.30, 1.00, 1.00, 1.00, 0.60, 0.35]);

  // Legs. The +x (outside) leg steps outside the lead foot, drives the roll, and
  // comes over across the front of the hip; the other trails, then hooks the knee.
  // Both feet arc round behind the hips (0.48 → 0.58), never through them.
  // The last two keys are where the saddle has the feet (over the thigh; locked under the knee).
  w.legL = legReach(w, B, "L",
    v3add(keyed3(a, K, [[0.44, 0.07, 0.90], [0.60, 0.07, 0.64], [0.64, 0.08, 0.64], [0.62, 0.45, 0.72], [0.50, 0.95, 0.55], [0.14, 0.75, -0.38], [0.13, 0.42, -0.53]]), dz),
    keyed3(a, K, [[0.52, 0.5, 0.6], [0.70, 0.5, 0.3], [0.78, 0.4, 0.2], [0.80, 0.7, 0.5], [0.78, 0.95, 0.3], [0.70, 0.60, -0.2], [0.60, 0.55, -0.35]]),
    keyed(a, K, [0, 0, 0.3, 0.3, 0.3, 0.2, 0.2]));
  w.legR = legReach(w, B, "R",
    v3add(keyed3(a, K, [[0.24, 0.07, 1.20], [0.34, 0.07, 1.22], [0.42, 0.50, 1.15], [0.36, 0.95, 0.85], [0.24, 1.05, 0.50], [0.42, 0.62, -0.28], [0.42, 0.39, -0.46]]), dz),
    keyed3(a, K, [[0.26, 0.5, 0.9], [0.34, 0.06, 0.95], [0.38, 0.5, 0.8], [0.20, 0.7, 0.6], [0.00, 0.9, 0.5], [-0.10, 0.6, -0.3], [-0.10, 0.45, -0.50]]),
    keyed(a, K, [0, 0.6, 0.4, 0.4, 0.4, 0.8, 0.9]));

  // Arms. The +x arm (same side as the leg) goes underhand behind the lead knee and
  // never lets the leg go: it ends wrapped round the ankle. The other hand posts on
  // the mat for the roll, then frames on the knee.
  const kneeIn = v3add(uf.kneeR, [-0.05, 0.06, 0.08]);
  const hook = v3add(uf.kneeR, [-0.04, -0.06, -0.07]);
  w.armL = armReach(w, B, "L",
    keyed3(a, K, [[0.50, 1.08, 0.76 + far], v3add(hook, [0.04, 0.10, 0.25]), hook, hook, hook, v3add(trapped, [0.06, 0.08, 0.04]), v3add(trapped, [0.04, 0.05, 0.02])]), 0.25, 0.95);
  w.armR = armReach(w, B, "R",
    keyed3(a, K, [v3add([0.22, 1.08, 0.80], dz), v3add([0.20, 0.30, 0.60], dz), v3add([0.16, 0.03, 0.52], dz), v3add([0.16, 0.03, 0.51], dz), [0.14, 0.03, 0.50], kneeIn, kneeIn]), 0.2, 0.5);
  const sunkW = 0.04 - lowestJointY(w, B);
  if (sunkW > 0) w.pelvisY += sunkW;
  return { bottom: lerpBodyPose(w, end.bottom, ease((a - 0.8) / 0.2) * (1 - m)), top: u };
}

export function computeSingleXPoses(tMs: number, out = 0, lock = 0, pass = 0): ScenePoses {
  if (pass > 0) return guardPass(pass, computeSingleXPoses(tMs), SINGLE_X_PASS, (p) => computeDlrGuardPoses(tMs, 0, p));
  const a = clamp01(out);
  const k = ease(clamp01(lock));
  const K = SINGLEX_STOPS;
  const B = BOTTOM_PLACEMENT;
  const T = TOP_PLACEMENT;
  const w = neutralDraft(breathOscillator(tMs, 0.5), kneelLeg(0.44));
  const u = neutralDraft(breathOscillator(tMs, 0.45, Math.PI * 0.6), kneelLeg(0.44));

  u.pelvisX = keyed(a, K, [0.12, 0.12, 0.14, 0.14]) + k * 0.02;
  u.pelvisY = mix(keyed(a, K, [0.76, 0.56, 0.17, 0.16]), 0.17, k);
  const uz = mix(keyed(a, K, [-0.20, -0.52, -0.84, -0.90]), -0.80, k);
  u.pelvisZ = topZ(uz);
  u.pelvisPitch = mix(keyed(a, K, [0.12, -0.25, -0.80, -1.05]), -1.20, k);
  u.torsoPitch = mix(keyed(a, K, [0.40, 0.45, 0.40, 0.30]), 0.25, k);
  u.headPitch = 0.3;
  // The trapped foot stays by the guard player's ribs until they rise.
  const trapped = mix3(keyed3(a, K, [[0.22, 0.07, 0.10], [0.22, 0.14, 0.02], [0.22, 0.20, -0.22], [0.26, 0.30, -0.42]]), [0.24, 0.30, -0.10], k);
  u.legR = legReach(u, T, "R", trapped, [0.45, 0.8, uz + 0.5], 0);
  const freeFoot = mix3(keyed3(a, K, [[-0.26, 0.07, -0.30], [-0.30, 0.07, -0.66], [-0.34, 0.08, -0.26], [-0.36, 0.08, -0.24]]), [-0.34, 0.08, -0.16], k);
  u.legL = legReach(u, T, "L", freeFoot, [-0.40, 0.7, uz + 0.5], 0);
  const sunkU = 0.04 - lowestJointY(u, T);
  if (sunkU > 0) u.pelvisY += sunkU;
  const uf = computeBodyFrames(u, T);

  w.pelvisX = keyed(a, K, [0.04, 0.04, 0.06, 0.10]) + k * 0.04;
  const riseS = Math.sin(Math.PI * clamp01((a - 0.75) / 0.25));
  w.pelvisY = mix(keyed(a, K, [0.18, 0.30, 0.20, 0.42]) + riseS * 0.06, 0.30, k);
  w.pelvisZ = mix(keyed(a, K, [-0.12, -0.20, -0.30, -0.52]), -0.14, k);
  w.pelvisPitch = mix(keyed(a, K, [-Math.PI / 2 - 0.15, -Math.PI / 2 - 0.40, -0.50, 0.12]), -Math.PI / 2 - 0.45, k);
  w.pelvisYaw = k * 0.35; // rolls toward the trapped leg to finish the lock
  w.torsoPitch = mix(keyed(a, K, [0.30, 0.15, 0.40, 0.35]), -0.15, k);
  w.headPitch = mix(0.35, -0.1, k);
  const hipFront = v3add(uf.pelvisPos, m3MulV(uf.pelvisRot, [0.15, -0.08, 0.10]));
  const insideKnee = v3add(uf.kneeR, [-0.07, 0.0, -0.06]);
  w.legL = legReach(w, B, "L",
    keyed3(a, K, [hipFront, hipFront, v3add(hipFront, [0.10, -0.05, 0.10]), [0.26, 0.04, -0.20]]),
    keyed3(a, K, [[0.70, 0.45, 0.0], [0.70, 0.50, -0.2], [0.70, 0.40, -0.2], [0.26, 0.0, -0.95]]),
    keyed(a, K, [0.2, -0.2, 0.2, 0.6]));
  w.legR = legReach(w, B, "R",
    keyed3(a, K, [insideKnee, insideKnee, [-0.22, 0.05, -0.02], [-0.10, 0.05, -0.82]]),
    keyed3(a, K, [[-0.35, 0.5, 0.1], [-0.35, 0.5, -0.1], [-0.50, 0.4, 0.2], [-0.12, 0.7, -0.85]]),
    keyed(a, K, [0.9, 0.9, 0.2, 0]));
  const sunkW = 0.04 - lowestJointY(w, B);
  if (sunkW > 0) w.pelvisY += sunkW;

  // The +x arm wraps the ankle (deep in the armpit for the lock); the other
  // hand frames on the knee, posts to sit up, then joins the grip.
  const wf = computeBodyFrames(w, B);
  w.armL = armReach(w, B, "L", v3add(trapped, [0.04, 0.05, 0.02]), 0.25, 0.95);
  w.armR = armReach(w, B, "R",
    mix3(a <= 0.75
        ? keyed3(a, K, [v3add(uf.kneeR, [-0.05, 0.06, 0.08]), v3add(uf.kneeR, [-0.05, 0.06, 0.08]), [-0.36, 0.04, 0.10], [-0.36, 0.04, 0.10]])
        : mix3([-0.36, 0.04, 0.10], v3add(uf.kneeR, [-0.05, 0.08, 0.05]), ease((a - 0.9) / 0.1)),
      v3add(trapped, [-0.02, 0.08, 0.04]), k),
    0.2, 0.85);
  // Opponent: hands down toward the guard player → back to the mat.
  u.armL = armReach(u, T, "L", mix3(keyed3(a, K, [v3add(wf.kneeR, [0, 0.06, 0]), [-0.30, 0.50, uz + 0.35], [-0.32, 0.04, uz - 0.32], [-0.34, 0.04, uz - 0.30]]), [-0.32, 0.04, uz - 0.30], k), 0.1, 0.3);
  u.armR = armReach(u, T, "R", mix3(keyed3(a, K, [v3add(wf.kneeL, [0, 0.06, 0]), [0.40, 0.50, uz + 0.35], [0.42, 0.04, uz - 0.32], [0.44, 0.04, uz - 0.30]]), v3add(wf.kneeL, [0, 0.10, 0]), k), 0.1, 0.3);
  return { bottom: w, top: u };
}

// Berimbolo. `spin` 0 = De La Riva guard on a standing opponent (outside
// leg hooked round their +x leg, other foot on the far hip); 0.3 = the
// opponent sat down, the guard player up at their hip with the belt;
// 0.6 = inverted on the shoulders beside that hip, legs going over;
// 0.85 = spun through behind them; 1 = back control with both hooks in.
const BERIMBOLO_STOPS = [0, 0.3, 0.6, 0.85, 1] as const;
export function computeBerimboloPoses(tMs: number, spin = 0): ScenePoses {
  const a = clamp01(spin);
  const K = BERIMBOLO_STOPS;
  const B = BOTTOM_PLACEMENT;
  const T = TOP_PLACEMENT;
  const w = neutralDraft(breathOscillator(tMs, 0.5), kneelLeg(0.44));
  const u = neutralDraft(breathOscillator(tMs, 0.45, Math.PI * 0.6), kneelLeg(0.44));

  u.pelvisX = keyed(a, K, [0.0, 0.0, -0.04, -0.04, 0.0]);
  u.pelvisY = keyed(a, K, [0.80, 0.18, 0.17, 0.16, 0.15]);
  const uz = keyed(a, K, [-0.35, -0.50, -0.42, -0.22, -0.05]);
  u.pelvisZ = topZ(uz);
  u.pelvisPitch = keyed(a, K, [0.10, -0.50, -0.40, -0.32, -0.28]);
  u.pelvisRoll = keyed(a, K, [0, 0.10, 0.40, 0.20, 0]); // tipped onto the far hip
  u.torsoPitch = keyed(a, K, [0.35, 0.40, 0.40, 0.32, 0.30]);
  u.headPitch = 0.4;
  for (const sx of [-1, 1]) {
    const side: "L" | "R" = sx < 0 ? "L" : "R";
    // Standing → sat down with the feet out in front.
    u[legKey(side)] = legReach(u, T, side,
      keyed3(a, K, [[sx * 0.24, 0.07, -0.36], [sx * 0.26, 0.07, uz + 0.62], [sx * 0.26, 0.07, uz + 0.64], [sx * 0.25, 0.06, uz + 0.65], [sx * 0.24, 0.06, 0.60]]),
      keyed3(a, K, [[sx * 0.28, 0.5, 0.3], [sx * 0.30, 0.6, uz + 0.35], [sx * 0.30, 0.6, uz + 0.35], [sx * 0.29, 0.6, uz + 0.32], [sx * 0.28, 0.60, 0.25]]), 0);
  }
  const sunkU = 0.04 - lowestJointY(u, T);
  if (sunkU > 0) u.pelvisY += sunkU;
  const uf = computeBodyFrames(u, T);

  w.pelvisX = keyed(a, K, [0.10, 0.40, 0.44, 0.22, 0.0]); // outside the trapped leg
  w.pelvisY = keyed(a, K, [0.18, 0.20, 0.56, 0.17, 0.16]);
  w.pelvisZ = keyed(a, K, [0.02, -0.22, -0.44, -0.62, -0.43]);
  // Supine → sat up at the hip → over the shoulders → sitting behind them.
  w.pelvisPitch = keyed(a, K, [-Math.PI / 2 - 0.10, -0.95, -2.75, -2.85, -Math.PI + 0.28]);
  w.pelvisRoll = keyed(a, K, [0, 0.10, 0.45, 2.60, Math.PI]);
  w.torsoPitch = keyed(a, K, [0.30, 0.40, 0.55, 0.35, 0.20]);
  w.headPitch = keyed(a, K, [0.35, 0.3, 0.5, 0.35, 0.25]);
  // Through the spin some part of the body is always on the mat (shoulders,
  // then a hip): let it down until one touches, so it never hangs in the air.
  {
    const fr = computeBodyFrames(w, B);
    const air = Math.min(fr.pelvisPos[1] - 0.16, fr.headPos[1] - 0.10, fr.shoulderL[1] - 0.09, fr.shoulderR[1] - 0.09);
    const during = ease((a - 0.3) / 0.15) * (1 - ease((a - 0.85) / 0.15));
    if (air > 0) w.pelvisY -= air * during;
  }
  // After the spin the rig's sides have swapped in the world. Read the side
  // from the finished pose, so the hook targets never swap mid-spin.
  const sL = plusXSide({ ...w, pelvisPitch: -Math.PI + 0.28, pelvisRoll: Math.PI }, B) === "L" ? 1 : -1;
  const dlrHook = v3add(uf.kneeR, [-0.02, 0.12, 0.055]);
  const farHip = v3add(uf.kneeL, [0.02, 0.06, 0.08]);
  // The opponent's near (+x) thigh stays trapped between the legs through
  // the whole spin: the De La Riva leg stays hooked under it from the
  // outside, the other leg comes over the top onto the hip and then across
  // the waist. Only behind them do the two legs let go and become the hooks.
  const nearHip = v3add(uf.pelvisPos, m3MulV(uf.pelvisRot, [RIG_DIMS.hipX, RIG_DIMS.hipY, 0]));
  const thigh = mix3(nearHip, uf.kneeR, 0.55);
  w.legL = legReach(w, B, "L",
    keyed3(a, K, [dlrHook, v3add(thigh, [-0.10, -0.07, 0.0]), v3add(thigh, [-0.09, -0.05, -0.05]), [sL * 0.11, 0.21, uz + 0.26], [sL * 0.11, 0.21, 0.24]]),
    keyed3(a, K, [[0.60, 0.40, -0.10], v3add(thigh, [0.22, -0.05, 0.05]), v3add(thigh, [0.25, 0.15, 0.0]), [sL * 0.42, 0.45, uz - 0.05], [sL * 0.42, 0.40, -0.05]]),
    keyed(a, K, [0.9, 0.9, 0.9, -0.3, -0.3]));
  w.legR = legReach(w, B, "R",
    keyed3(a, K, [farHip, v3add(nearHip, [-0.05, 0.13, 0.06]), v3add(uf.pelvisPos, [-0.16, 0.20, 0.04]), [-sL * 0.11, 0.21, uz + 0.26], [-sL * 0.11, 0.21, 0.24]]),
    keyed3(a, K, [[-0.2, 1.2, -0.08], v3add(nearHip, [0.15, 1.00, 0.10]), [0.10, 0.90, -0.20], [-sL * 0.42, 0.45, uz - 0.05], [-sL * 0.42, 0.40, -0.05]]),
    keyed(a, K, [0.2, 0.2, 0.2, -0.3, -0.3]));
  const sunkW = 0.04 - lowestJointY(w, B);
  if (sunkW > 0) w.pelvisY += sunkW;

  // Ankle and sleeve → both hands on the belt at the back → seatbelt.
  const belt = v3add(uf.pelvisPos, m3MulV(uf.pelvisRot, [0, 0.10, -0.12]));
  const chest = v3add(uf.torsoPos, m3MulV(uf.torsoRot, [0, 0.30, 0.15]));
  w.armL = armReach(w, B, "L",
    keyed3(a, K, [[0.26, 0.12, -0.34], v3add(belt, [0.06, 0, 0]), v3add(belt, [0.06, 0, 0]), v3add(chest, [-0.04, 0, 0]), v3add(chest, [-0.04, 0, 0])]), 0.2, 0.95);
  w.armR = armReach(w, B, "R",
    keyed3(a, K, [uf.handR, v3add(uf.kneeR, [0, 0.06, 0.04]), v3add(belt, [-0.06, 0, 0]), v3add(chest, [-0.01, -0.03, 0.01]), v3add(chest, [-0.01, -0.03, 0.01])]), 0.2, 0.95);
  // Opponent: reaching down → posting behind → fighting the hands.
  const wf = computeBodyFrames(w, B);
  for (const sx of [-1, 1]) {
    const side: "L" | "R" = sx < 0 ? "L" : "R";
    u[armKey(side)] = armReach(u, T, side,
      keyed3(a, K, [sx < 0 ? v3add(wf.kneeR, [0, 0.06, 0]) : [0.30, 0.55, -0.05], [sx * 0.34, 0.04, uz - 0.30], [sx * 0.34, 0.04, uz - 0.28],
        v3add(chest, [sx * 0.05, 0.02, 0.03]), v3add(chest, [sx * 0.05, 0.02, 0.03])]), 0.2, 0.6);
  }
  return { bottom: w, top: u };
}

// ---- Open guards: spider, lasso, De La Riva --------------------------------
// The guard player (bottom rig) is on the back in front of an opponent in
// combat base (spider, lasso: +x knee down, −x foot planted) or standing
// (De La Riva). Each generator takes one stage per thing that can happen
// from the guard — a sweep, a submission entry, the opponent's pass — and
// walks it from the guard set (0) to the end (1). Use one stage at a time:
// the pass wins over the submission, the submission over the sweep.
//
// Sweeps and the first half of the other stages are keyed like the positions
// above. The second half of a submission or a pass hands over to the finish
// tableau that already exists for it (triangle, omoplata, side control), so
// the end shape is the one the rest of the game shows.

const OPEN_SWEEP_STOPS = [0, 0.3, 0.65, 1] as const;
const OPEN_PASS_STOPS = [0, 0.25, 0.5] as const;
const DLR_SWEEP_STOPS = [0, 0.35, 0.7, 1] as const;
const KNEEL_GUARD_UZ = -0.52;

// Joint angles blended from a keyed pose into a finish tableau.
function handOver(mine: ScenePoses, finBottom: BodyPose, finTop: BodyPose, wgt: number): ScenePoses {
  if (wgt <= 0) return mine;
  if (wgt >= 1) return { bottom: finBottom, top: finTop };
  const b: Draft = { ...lerpBodyPose(mine.bottom, finBottom, wgt) };
  const t: Draft = { ...lerpBodyPose(mine.top, finTop, wgt) };
  const sunkB = 0.04 - lowestJointY(b, BOTTOM_PLACEMENT);
  if (sunkB > 0) b.pelvisY += sunkB;
  const sunkT = 0.04 - lowestJointY(t, TOP_PLACEMENT);
  if (sunkT > 0) t.pelvisY += sunkT;
  return { bottom: b, top: t };
}

// Where a sole pushes on a bicep: just under and in front of the arm.
const soleOn = (bicep: V3): V3 => v3add(bicep, [0, -0.03, 0.07]);

// Combat base: the +x knee on the mat with the shin lying back, the −x foot
// planted in front.
const cbKnee = (px: number, uz: number): V3 => [px + 0.17, KNEE_ON_MAT, uz + 0.05];
const cbShin = (px: number, uz: number): V3 => [px + 0.20, 0.04, uz - 0.31];
const cbFoot = (px: number, uz: number): V3 => [px - 0.30, 0.05, uz + 0.24];
const cbHint = (px: number, uz: number): V3 => [px - 0.34, 0.60, uz + 0.45];

// The sleeves as the guard player holds them: spider opens both arms wide;
// lasso drags the wrapped (+x) wrist down beside the hip.
const guardSleeveR = (lasso: boolean): V3 => (lasso ? [0.325, 0.52, 0.045] : [0.42, 0.58, 0.16]);
const guardSleeveL = (): V3 => [-0.42, 0.58, 0.16];

// Lasso: the +x leg goes outside the opponent's +x arm, the shin lies behind
// the upper arm and the foot ends behind the armpit.
function lassoAnkle(uf: BodyFrames): V3 {
  return v3add(uf.shoulderR, m3MulV(uf.torsoRot, [-0.11, -0.02, -0.15]));
}
function lassoHint(uf: BodyFrames): V3 {
  return v3add(uf.bicepR, [0.40, 0.0, 0.17]);
}

// Spider / lasso sweep toward +x. `sweep` 0 = the guard set; 0.3 = the +x
// leg folded (spider: foot blocking the knee; lasso: still wrapped, pulling
// down) while the −x leg straightens under the far bicep; 0.65 = the
// opponent over on the +x side, the guard player coming up after them;
// 1 = kneeling against their chest, pinning the shoulder and hip.
function kneelGuardSweep(tMs: number, sweep: number, lasso: boolean): ScenePoses {
  const a = clamp01(sweep);
  const K = OPEN_SWEEP_STOPS;
  const B = BOTTOM_PLACEMENT;
  const T = TOP_PLACEMENT;
  const w = neutralDraft(breathOscillator(tMs, 0.5), kneelLeg(0.44));
  const u = neutralDraft(breathOscillator(tMs, 0.45, Math.PI * 0.6), kneelLeg(0.44));

  const ux = keyed(a, K, [0, 0.10, 0.44, 0.48]);
  u.pelvisX = ux;
  u.pelvisY = keyed(a, K, [0.50, 0.47, 0.20, 0.17]);
  const uz = keyed(a, K, [KNEEL_GUARD_UZ, -0.48, -0.45, -0.45]);
  u.pelvisZ = topZ(uz);
  u.pelvisPitch = keyed(a, K, [0.25, 0.35, 0.10, 0.0]);
  u.pelvisRoll = keyed(a, K, [0, -0.35, -1.30, -1.42]);
  u.torsoPitch = keyed(a, K, [lasso ? 0.75 : 0.55, lasso ? 0.80 : 0.70, 0.25, 0.05]);
  u.headPitch = 0.3;
  // Knee-down leg ends as the lower leg of a body on its side; the planted
  // leg comes off the mat and stacks on top of it.
  u.legR = legAim(u, T, "R",
    keyed3(a, K, [cbKnee(0, uz), cbKnee(0.03, uz), [0.34, 0.07, uz + 0.26], [0.36, 0.07, uz + 0.26]]),
    keyed3(a, K, [cbShin(0, uz), cbShin(0.03, uz), [0.10, 0.05, uz + 0.06], [0.10, 0.05, uz + 0.06]]), 0.6);
  u.legL = legReach(u, T, "L",
    keyed3(a, K, [cbFoot(0, uz), cbFoot(0, uz), [0.02, 0.24, uz + 0.06], [0.04, 0.22, uz + 0.06]]),
    keyed3(a, K, [cbHint(0, uz), cbHint(0.04, uz), [0.25, 0.50, uz + 0.60], [0.26, 0.50, uz + 0.60]]), 0);
  const sunkU = 0.04 - lowestJointY(u, T);
  if (sunkU > 0) u.pelvisY += sunkU;
  // The pulled sleeve goes to the mat on the +x side; the far arm is lifted
  // by the straightening leg, then comes down to break the fall.
  u.armR = armReach(u, T, "R",
    keyed3(a, K, [guardSleeveR(lasso), [0.42, 0.26, 0.12], [1.52, 0.06, uz + 0.20], [1.66, 0.05, uz + 0.10]]), 0.1, 0.3);
  u.armL = armReach(u, T, "L",
    keyed3(a, K, [guardSleeveL(), [-0.28, 0.68, 0.14], [0.60, 0.05, uz + 0.62], [0.60, 0.05, uz + 0.62]]), 0.1, 0.3);
  const uf = computeBodyFrames(u, T);

  const wx = keyed(a, K, [0, 0.02, 0.34, 0.74]);
  const wz = keyed(a, K, [0, 0, -0.06, -0.18]);
  w.pelvisX = wx;
  w.pelvisY = keyed(a, K, [0.20, 0.20, 0.24, 0.42]) + Math.sin(Math.PI * clamp01((a - 0.65) / 0.35)) * 0.05;
  w.pelvisZ = wz;
  w.pelvisPitch = keyed(a, K, [-Math.PI / 2 - 0.25, -Math.PI / 2 - 0.20, -0.70, 0.30]);
  w.torsoPitch = keyed(a, K, [0.35, 0.30, 0.45, 0.45]);
  w.headPitch = 0.35;
  const wrapped = lasso ? lassoAnkle(uf) : soleOn(uf.bicepR);
  w.legL = legReach(w, B, "L",
    keyed3(a, K, [wrapped, lasso ? wrapped : v3add(uf.kneeR, [0.10, 0.05, 0.10]), [wx + 0.20, 0.05, wz + 0.34], [wx + 0.17, 0.04, wz + 0.32]]),
    keyed3(a, K, [lasso ? lassoHint(uf) : [0.50, 0.60, 0.10], lasso ? lassoHint(uf) : [0.60, 0.25, -0.05], [wx + 0.35, 0.10, wz - 0.30], [wx + 0.20, 0.0, wz - 0.50]]),
    keyed(a, K, [lasso ? 0.9 : 0, lasso ? 0.9 : 0, 0.3, 0.6]));
  w.legR = legReach(w, B, "R",
    keyed3(a, K, [soleOn(uf.bicepL), soleOn(uf.bicepL), [wx - 0.20, 0.05, wz + 0.34], [wx - 0.17, 0.04, wz + 0.32]]),
    keyed3(a, K, [[-0.50, 0.60, 0.10], [-0.40, 0.90, 0.0], [wx - 0.30, 0.30, wz - 0.30], [wx - 0.20, 0.0, wz - 0.50]]),
    keyed(a, K, [0, -0.2, 0.3, 0.6]));
  const sunkW = 0.04 - lowestJointY(w, B);
  if (sunkW > 0) w.pelvisY += sunkW;

  // Both sleeves until the opponent is going over; then the hands follow
  // them down onto the top shoulder and hip.
  const pinShoulder = v3add(uf.torsoPos, m3MulV(uf.torsoRot, [-0.10, 0.36, 0.14]));
  const pinHip = v3add(uf.pelvisPos, m3MulV(uf.pelvisRot, [-0.12, 0.05, 0.12]));
  w.armL = armReach(w, B, "L", mix3(uf.handR, pinShoulder, ease((a - 0.40) / 0.35)), 0.2, 0.9);
  w.armR = armReach(w, B, "R", mix3(uf.handL, pinHip, ease((a - 0.40) / 0.35)), 0.2, 0.9);
  return { bottom: w, top: u };
}

// Spider guard → triangle. `tri` 0 = the guard set; 0.35 = the −x foot off
// the bicep and over that shoulder, the +x sleeve dragged across, the other
// foot down on the hip; from there the triangle tableau takes over and
// closes (0.45 → 1 is its lock).
function spiderTrianglePoses(tMs: number, tri: number): ScenePoses {
  const a = clamp01(tri);
  const s = ease(a / 0.35);
  const B = BOTTOM_PLACEMENT;
  const T = TOP_PLACEMENT;
  const w = neutralDraft(breathOscillator(tMs, 0.5), kneelLeg(0.44));
  const u = neutralDraft(breathOscillator(tMs, 0.45, Math.PI * 0.6), kneelLeg(0.44));

  u.pelvisY = mix(0.50, 0.45, s);
  const uz = mix(KNEEL_GUARD_UZ, -0.58, s);
  u.pelvisZ = topZ(uz);
  u.pelvisPitch = mix(0.25, 0.42, s);
  u.torsoPitch = 0.55;
  u.headPitch = 0.3;
  u.legR = legAim(u, T, "R", cbKnee(0, uz), cbShin(0, uz), 0.6);
  u.legL = legReach(u, T, "L", cbFoot(0, uz), cbHint(0, uz), 0);
  const sunkU = 0.04 - lowestJointY(u, T);
  if (sunkU > 0) u.pelvisY += sunkU;
  // The +x arm is dragged across the body; the −x arm, let go, posts.
  u.armR = armReach(u, T, "R", mix3(guardSleeveR(false), [-0.10, 0.36, 0.24], s), 0.1, 0.3);
  u.armL = armReach(u, T, "L", mix3(guardSleeveL(), [-0.42, 0.03, -0.25], s), 0.1, 0.3);
  const uf = computeBodyFrames(u, T);

  w.pelvisY = mix(0.20, 0.26, s);
  w.pelvisPitch = -Math.PI / 2 - mix(0.25, 0.30, s);
  w.pelvisRoll = 0.12 * s;
  w.torsoPitch = mix(0.35, 0.20, s);
  w.headPitch = mix(0.35, 0.5, s);
  const nape = v3add(v3scale(v3add(uf.shoulderL, uf.shoulderR), 0.5), m3MulV(uf.torsoRot, [0, 0.18, 0.015]));
  // Off the bicep, up outside the shoulder, then the shin across the nape.
  w.legR = legReach(w, B, "R",
    keyed3(s, [0, 0.5, 1], [soleOn(uf.bicepL), v3add(uf.shoulderL, [-0.10, 0.20, 0.04]), v3add(nape, [0.22, 0.04, -0.06])]),
    keyed3(s, [0, 0.5, 1], [[-0.50, 0.60, 0.10], [-0.50, 0.80, 0.10], v3add(nape, [-0.14, 0.05, -0.07])]),
    0.4 * s);
  w.legL = legReach(w, B, "L",
    mix3(soleOn(uf.bicepR), v3add(uf.pelvisPos, [0.14, 0.02, 0.14]), s),
    mix3([0.50, 0.60, 0.10], [0.42, 0.50, -0.20], s), -0.3 * s);
  const sunkW = 0.04 - lowestJointY(w, B);
  if (sunkW > 0) w.pelvisY += sunkW;
  const crown = v3add(uf.headPos, [0, 0.07, -0.02]);
  w.armL = armReach(w, B, "L", uf.handR, 0.25, 0.9);
  w.armR = armReach(w, B, "R", mix3(uf.handL, v3add(crown, [-0.05, 0, 0]), s), 0.25, 0.9);

  const fin = computeFinishPoses("TRIANGLE", tMs, { lock: clamp01((a - 0.45) / 0.55) });
  return handOver({ bottom: w, top: u }, fin.bottom, fin.top, ease((a - 0.35) / 0.30));
}

// Lasso guard → omoplata. `omo` 0 = the guard set; 0.4 = the wrapped leg
// kicked through over the shoulder, the opponent pulled down onto that arm;
// from there the omoplata tableau takes over (0.5 → 1 is its turn).
function lassoOmoplataPoses(tMs: number, omo: number): ScenePoses {
  const a = clamp01(omo);
  const s = ease(a / 0.4);
  const B = BOTTOM_PLACEMENT;
  const T = TOP_PLACEMENT;
  const w = neutralDraft(breathOscillator(tMs, 0.5), kneelLeg(0.44));
  const u = neutralDraft(breathOscillator(tMs, 0.45, Math.PI * 0.6), kneelLeg(0.44));

  u.pelvisY = mix(0.50, 0.42, s);
  const uz = mix(KNEEL_GUARD_UZ, -0.36, s);
  u.pelvisZ = topZ(uz);
  u.pelvisPitch = mix(0.25, 0.40, s);
  u.torsoPitch = 0.75;
  u.headPitch = 0.3;
  u.legR = legAim(u, T, "R", cbKnee(0, uz), cbShin(0, uz), 0.6);
  u.legL = legReach(u, T, "L", cbFoot(0, uz), cbHint(0, uz), 0);
  const sunkU = 0.04 - lowestJointY(u, T);
  if (sunkU > 0) u.pelvisY += sunkU;
  u.armR = armReach(u, T, "R", mix3(guardSleeveR(true), [0.12, 0.42, 0.02], s), 0.1, 0.3);
  u.armL = armReach(u, T, "L", mix3(guardSleeveL(), [-0.34, 0.03, 0.10], s), 0.1, 0.3);
  const uf = computeBodyFrames(u, T);

  w.pelvisY = 0.20;
  w.pelvisPitch = -Math.PI / 2 - mix(0.25, 0.20, s);
  w.torsoPitch = mix(0.35, 0.12, s);
  w.headPitch = mix(0.35, 0.5, s);
  const overKnee = v3add(uf.shoulderR, [-0.04, 0.21, 0.06]);
  w.legL = legReach(w, B, "L",
    mix3(lassoAnkle(uf), v3add(overKnee, [-0.30, -0.06, 0.08]), s),
    mix3(lassoHint(uf), v3add(overKnee, [0.05, 0.25, 0.0]), s), mix(0.9, 0.3, s));
  w.legR = legReach(w, B, "R",
    mix3(soleOn(uf.bicepL), v3add(uf.pelvisPos, [-0.14, 0.02, 0.14]), s),
    mix3([-0.50, 0.60, 0.10], [-0.40, 0.55, -0.15], s), 0);
  const sunkW = 0.04 - lowestJointY(w, B);
  if (sunkW > 0) w.pelvisY += sunkW;
  w.armL = armReach(w, B, "L", uf.handR, 0.25, 0.9);
  w.armR = armReach(w, B, "R", mix3(uf.handL, v3add(uf.pelvisPos, [0, 0.05, 0.14]), s), 0.25, 0.8);

  const fin = computeFinishPoses("OMOPLATA", tMs, { turn: clamp01((a - 0.5) / 0.5) });
  return handOver({ bottom: w, top: u }, fin.bottom, fin.top, ease((a - 0.40) / 0.25));
}

// The opponent's answer to spider / lasso. `pass` 0 = the guard set;
// 0.25 = the sleeves stripped (spider: wrists circled out, standing up;
// lasso: the elbow circled out of the wrap), the feet dropped, both hands
// on the knees; 0.5 = spider: toreando, the legs thrown to +x and a step
// round to −x — lasso: the knee driven through between the legs with the
// chest down; from there the pass tableau takes over and settles into side
// control (0.5 → 1 is its phase).
function kneelGuardPass(tMs: number, pass: number, lasso: boolean): ScenePoses {
  const a = clamp01(pass);
  const K = OPEN_PASS_STOPS;
  const B = BOTTOM_PLACEMENT;
  const T = TOP_PLACEMENT;
  const w = neutralDraft(breathOscillator(tMs, 0.5), kneelLeg(0.44));
  const u = neutralDraft(breathOscillator(tMs, 0.45, Math.PI * 0.6), kneelLeg(0.44));

  // The last stop is where the pass tableau starts: beside the hips on the
  // −x side, hip-side knee tucked, the other leg out behind.
  const ux = keyed(a, K, [0, 0, -0.24]);
  u.pelvisX = ux;
  u.pelvisY = keyed(a, K, [0.50, lasso ? 0.46 : 0.66, 0.40]);
  const uz = keyed(a, K, [KNEEL_GUARD_UZ, lasso ? -0.40 : -0.56, -0.15]);
  u.pelvisZ = topZ(uz);
  u.pelvisPitch = keyed(a, K, [0.25, lasso ? 0.40 : 0.50, 0.35]);
  u.torsoPitch = keyed(a, K, [lasso ? 0.75 : 0.55, lasso ? 0.75 : 0.80, 0.50]);
  u.headPitch = 0.3;
  u.legR = legAim(u, T, "R",
    keyed3(a, K, [cbKnee(0, uz), lasso ? [0.06, KNEE_ON_MAT, uz + 0.24] : [0.24, 0.38, uz + 0.22], [ux + 0.18, KNEE_ON_MAT, uz - 0.26]]),
    keyed3(a, K, [cbShin(0, uz), lasso ? [0.12, 0.04, uz - 0.12] : [0.26, 0.05, uz + 0.02], [ux - 0.16, 0.05, uz - 0.28]]),
    keyed(a, K, [0.6, lasso ? 0.6 : 0, 0.6]));
  u.legL = legReach(u, T, "L",
    keyed3(a, K, [cbFoot(0, uz), lasso ? [-0.34, 0.05, uz + 0.20] : [-0.30, 0.05, uz + 0.10], [ux - 0.62, 0.05, uz + 0.20]]),
    keyed3(a, K, [cbHint(0, uz), cbHint(0, uz), [ux - 0.30, 0.10, uz + 0.17]]),
    keyed(a, K, [0, 0, -0.5]));
  const sunkU = 0.04 - lowestJointY(u, T);
  if (sunkU > 0) u.pelvisY += sunkU;
  // The arms as the guard holds them — what the feet and hands start from.
  u.armR = armReach(u, T, "R", guardSleeveR(lasso), 0.1, 0.3);
  u.armL = armReach(u, T, "L", guardSleeveL(), 0.1, 0.3);
  const uf0 = computeBodyFrames(u, T);

  w.pelvisY = keyed(a, K, [0.20, 0.18, 0.14]);
  w.pelvisPitch = -Math.PI / 2 - keyed(a, K, [0.25, 0.12, 0.0]);
  w.torsoPitch = keyed(a, K, [0.35, 0.25, 0.10]);
  w.headPitch = keyed(a, K, [0.35, 0.35, 0.25]);
  // Feet off the arms and down in front, then both legs thrown to +x.
  w.legL = legReach(w, B, "L",
    keyed3(a, K, [lasso ? lassoAnkle(uf0) : soleOn(uf0.bicepR), lasso ? [0.40, 0.07, -0.25] : [0.24, 0.07, -0.30], [0.55, 0.06, -0.58]]),
    keyed3(a, K, [lasso ? lassoHint(uf0) : [0.50, 0.60, 0.10], lasso ? [0.55, 0.50, -0.10] : [0.32, 0.60, -0.05], [0.40, 0.40, -0.20]]),
    keyed(a, K, [lasso ? 0.9 : 0, 0, 0]));
  w.legR = legReach(w, B, "R",
    keyed3(a, K, [soleOn(uf0.bicepL), [-0.24, 0.07, -0.30], [0.36, 0.08, -0.60]]),
    keyed3(a, K, [[-0.50, 0.60, 0.10], [-0.32, 0.60, -0.05], [0.18, 0.55, -0.25]]), 0);
  const sunkW = 0.04 - lowestJointY(w, B);
  if (sunkW > 0) w.pelvisY += sunkW;
  const wf = computeBodyFrames(w, B);

  // Hands free of the sleeve grips and onto the knees.
  // then, once the legs are out of the way, the hip-side hand to the mat
  // past the far hip and the other toward the head.
  u.armR = armReach(u, T, "R", keyed3(a, K, [guardSleeveR(lasso), v3add(wf.kneeL, [0, 0.04, 0]), SIDE_HIP_HAND]), 0.1, keyed(a, K, [0.3, 0.9, 0.3]));
  u.armL = armReach(u, T, "L", keyed3(a, K, [guardSleeveL(), v3add(wf.kneeR, [0, 0.04, 0]), [0.05, 0.25, 0.50]]), 0.1, keyed(a, K, [0.3, 0.9, 0.9]));
  const uf = computeBodyFrames(u, T);
  // The guard player's hands lose the sleeves and come back to frame.
  w.armL = armReach(w, B, "L", keyed3(a, K, [uf.handR, [0.22, 0.40, 0.22], [0.20, 0.26, 0.36]]), 0.25, keyed(a, K, [0.9, 0.4, 0.8]));
  w.armR = armReach(w, B, "R", keyed3(a, K, [uf.handL, [-0.22, 0.40, 0.22], [-0.36, 0.26, 0.30]]), 0.25, keyed(a, K, [0.9, 0.4, 0.8]));

  const fin = computeFinishPoses("PASS", tMs, { phase: clamp01((a - 0.5) / 0.5) });
  return handOver({ bottom: w, top: u }, fin.bottom, fin.top, ease((a - 0.50) / 0.22));
}

// Spider guard: both sleeves held, both soles on the biceps, legs long so
// the opponent's arms are spread and the chest is pulled forward.
// `sweep` 0..1 = spider sweep to the +x side; `tri` 0..1 = triangle entry;
// `pass` 0..1 = the opponent strips the grips and passes (toreando) into
// side control.
export function computeSpiderGuardPoses(tMs: number, sweep = 0, tri = 0, pass = 0): ScenePoses {
  if (pass > 0) return kneelGuardPass(tMs, pass, false);
  if (tri > 0) return spiderTrianglePoses(tMs, tri);
  return kneelGuardSweep(tMs, sweep, false);
}

// Lasso guard: the +x leg wrapped round the opponent's +x arm from the
// outside with that sleeve held; the other sole on the far bicep.
// `sweep` 0..1 = lasso sweep to the wrapped side; `omo` 0..1 = omoplata
// entry; `pass` 0..1 = the opponent frees the arm and pressure-passes into
// side control.
export function computeLassoGuardPoses(tMs: number, sweep = 0, omo = 0, pass = 0): ScenePoses {
  if (pass > 0) return kneelGuardPass(tMs, pass, true);
  if (omo > 0) return lassoOmoplataPoses(tMs, omo);
  return kneelGuardSweep(tMs, sweep, true);
}

// De La Riva guard on a standing opponent. Like the berimbolo's start (the
// outside leg hooked round the +x leg, the other foot on the far knee, one
// hand on the ankle, one on the sleeve) but closer: the opponent's lead foot
// is beside the guard player's waist, so the hand really is on the ankle,
// and both lean in until the far sleeve is in the other hand.
// `sweep` 0 = the guard set; 0.35 = hook and far foot extended, the held
// ankle keeping the foot from stepping back: the opponent tips backward;
// 0.7 = they sit down, the guard player sitting up after them; 1 = up in
// combat base over them with the leg held at the waist.
// `pass` 0 = the guard set; 0.25 = the hooked knee turned out and the hips
// lowered so the hook slips off; 0.5 = that knee has sliced across the
// thigh to the −x side; from there the pass tableau takes over and settles
// into side control.
export function computeDlrGuardPoses(tMs: number, sweep = 0, pass = 0): ScenePoses {
  const passing = pass > 0;
  const a = clamp01(passing ? pass : sweep);
  const K: readonly number[] = passing ? OPEN_PASS_STOPS : DLR_SWEEP_STOPS;
  const B = BOTTOM_PLACEMENT;
  const T = TOP_PLACEMENT;
  const w = neutralDraft(breathOscillator(tMs, 0.5), kneelLeg(0.44));
  const u = neutralDraft(breathOscillator(tMs, 0.45, Math.PI * 0.6), kneelLeg(0.44));

  const ux = passing ? keyed(a, K, [0, 0, -0.24]) : 0;
  u.pelvisX = ux;
  u.pelvisY = passing ? keyed(a, K, [0.76, 0.60, 0.40]) : keyed(a, K, [0.76, 0.56, 0.17, 0.16]);
  const uz = passing ? keyed(a, K, [-0.20, -0.20, -0.15]) : keyed(a, K, [-0.20, -0.46, -0.74, -0.80]);
  u.pelvisZ = topZ(uz);
  u.pelvisPitch = passing ? keyed(a, K, [0.10, 0.25, 0.35]) : keyed(a, K, [0.10, -0.25, -0.85, -1.35]);
  u.torsoPitch = passing ? keyed(a, K, [0.55, 0.65, 0.50]) : keyed(a, K, [0.55, 0.50, 0.40, 0.15]);
  u.headPitch = 0.3;
  // The held foot stays put, then is carried up as the guard player rises.
  const heldFoot: V3 = passing
    ? keyed3(a, K, [[0.28, 0.07, -0.02], [0.28, 0.07, -0.02], [ux - 0.16, 0.05, uz - 0.28]])
    : keyed3(a, K, [[0.28, 0.07, -0.02], [0.28, 0.08, -0.04], [0.28, 0.22, -0.16], [0.30, 0.46, -0.42]]);
  u.legR = legReach(u, T, "R", heldFoot,
    passing
      ? keyed3(a, K, [[0.30, 0.50, 0.50], [0.70, 0.45, 0.0], [ux + 0.18, KNEE_ON_MAT, uz - 0.26]])
      : keyed3(a, K, [[0.30, 0.50, 0.50], [0.36, 0.60, uz + 0.50], [0.45, 0.80, uz + 0.50], [0.45, 0.80, uz + 0.50]]), 0);
  u.legL = legReach(u, T, "L",
    passing
      ? keyed3(a, K, [[-0.24, 0.07, -0.45], [-0.26, 0.07, -0.45], [ux - 0.62, 0.05, uz + 0.20]])
      : keyed3(a, K, [[-0.24, 0.07, -0.45], [-0.28, 0.07, -0.72], [-0.34, 0.08, -0.28], [-0.36, 0.08, -0.26]]),
    passing
      ? keyed3(a, K, [[-0.28, 0.50, 0.20], [-0.30, 0.50, 0.20], [ux - 0.30, 0.10, uz + 0.17]])
      : keyed3(a, K, [[-0.28, 0.50, 0.20], [-0.34, 0.60, uz + 0.50], [-0.40, 0.70, uz + 0.50], [-0.40, 0.70, uz + 0.50]]),
    passing ? keyed(a, K, [0, 0, -0.5]) : 0);
  const sunkU = 0.04 - lowestJointY(u, T);
  if (sunkU > 0) u.pelvisY += sunkU;
  const uf = computeBodyFrames(u, T);

  const wx = passing ? keyed(a, K, [0.06, 0.03, 0.0]) : keyed(a, K, [0.06, 0.06, 0.08, 0.14]);
  const wz = passing ? keyed(a, K, [-0.10, -0.05, 0.0]) : keyed(a, K, [-0.10, -0.16, -0.26, -0.46]);
  w.pelvisX = wx;
  w.pelvisY = passing
    ? keyed(a, K, [0.18, 0.16, 0.14])
    : keyed(a, K, [0.18, 0.26, 0.20, 0.42]) + Math.sin(Math.PI * clamp01((a - 0.7) / 0.3)) * 0.06;
  w.pelvisZ = wz;
  w.pelvisPitch = passing
    ? -Math.PI / 2 - keyed(a, K, [0.10, 0.05, 0.0])
    : keyed(a, K, [-Math.PI / 2 - 0.10, -Math.PI / 2 - 0.30, -0.50, 0.12]);
  w.torsoPitch = passing ? keyed(a, K, [0.55, 0.40, 0.10]) : keyed(a, K, [0.55, 0.30, 0.40, 0.35]);
  w.headPitch = 0.35;
  const dlrHook = v3add(uf.kneeR, [-0.02, 0.12, 0.055]);
  const farKnee = v3add(uf.kneeL, [-0.05, 0.03, 0.11]);
  w.legL = legReach(w, B, "L",
    passing
      ? keyed3(a, K, [dlrHook, [0.42, 0.07, -0.42], [0.55, 0.06, -0.58]])
      : keyed3(a, K, [dlrHook, dlrHook, [wx + 0.22, 0.05, wz + 0.10], [wx + 0.17, 0.04, wz + 0.30]]),
    passing
      ? keyed3(a, K, [[1.05, 0.35, 0.37], [1.05, 0.35, 0.37], [0.40, 0.40, -0.20]])
      : keyed3(a, K, [[1.05, 0.35, 0.37], [0.70, 0.45, 0.0], [0.70, 0.40, -0.30], [wx + 0.17, 0.0, wz - 0.45]]),
    passing ? keyed(a, K, [0.9, 0.2, 0]) : keyed(a, K, [0.9, 0.9, 0.2, 0.6]));
  w.legR = legReach(w, B, "R",
    passing
      ? keyed3(a, K, [farKnee, [-0.10, 0.30, -0.42], [0.36, 0.08, -0.60]])
      : keyed3(a, K, [farKnee, farKnee, [-0.24, 0.05, wz - 0.10], [wx - 0.22, 0.05, wz - 0.32]]),
    passing
      ? keyed3(a, K, [[-0.2, 1.2, -0.08], [-0.10, 1.00, -0.20], [0.18, 0.55, -0.25]])
      : keyed3(a, K, [[-0.2, 1.2, -0.08], [-0.20, 1.20, -0.20], [-0.50, 0.50, wz - 0.10], [wx - 0.24, 0.70, wz - 0.35]]),
    0.2);
  const sunkW = 0.04 - lowestJointY(w, B);
  if (sunkW > 0) w.pelvisY += sunkW;
  const wf = computeBodyFrames(w, B);

  // Opponent: the far sleeve is held between the two; the near hand pushes
  // on the hooking knee. Sweep → both hands back to the mat. Pass → the far
  // hand pins the far knee, the near hand takes the collar; then both go
  // where side control wants them.
  const sleeve: V3 = [-0.21, 0.80, 0.26];
  const collar = v3add(wf.torsoPos, m3MulV(wf.torsoRot, [-0.08, 0.40, 0.12]));
  u.armL = armReach(u, T, "L",
    passing
      ? keyed3(a, K, [sleeve, v3add(wf.kneeR, [0, 0.05, 0]), [0.05, 0.25, 0.50]])
      : keyed3(a, K, [sleeve, [-0.30, 0.50, uz + 0.35], [-0.32, 0.04, uz - 0.32], [-0.34, 0.04, uz - 0.30]]), 0.1, 0.3);
  u.armR = armReach(u, T, "R",
    passing
      ? keyed3(a, K, [v3add(wf.kneeL, [0, 0.06, 0]), collar, SIDE_HIP_HAND])
      : keyed3(a, K, [v3add(wf.kneeL, [0, 0.06, 0]), [0.40, 0.50, uz + 0.35], [0.42, 0.04, uz - 0.32], [0.44, 0.04, uz - 0.30]]), 0.1, 0.3);
  const uf2 = computeBodyFrames(u, T);

  // Near hand on the ankle; far hand on the sleeve, then posting to sit up
  // and onto the knee (sweep) or back to frame (pass).
  const ankleGrip = v3add(heldFoot, [0.02, 0.05, 0.02]);
  w.armL = armReach(w, B, "L",
    passing ? keyed3(a, K, [ankleGrip, [0.24, 0.36, 0.20], [0.20, 0.26, 0.36]]) : ankleGrip, 0.2, 0.95);
  w.armR = armReach(w, B, "R",
    passing
      ? keyed3(a, K, [uf2.handL, [-0.22, 0.42, 0.20], [-0.36, 0.26, 0.30]])
      : a <= 0.7
        ? keyed3(a, K, [uf2.handL, [-0.36, 0.04, 0.10], [-0.36, 0.04, -0.10], [-0.36, 0.04, -0.10]])
        : mix3([-0.36, 0.04, -0.10], v3add(uf.kneeR, [-0.05, 0.08, 0.05]), ease((a - 0.75) / 0.25)),
    0.2, 0.85, passing ? undefined : [wx - 1.0, 0.60, wz + 0.20]);
  if (!passing) return { bottom: w, top: u };

  const fin = computeFinishPoses("PASS", tMs, { phase: clamp01((a - 0.5) / 0.5) });
  return handOver({ bottom: w, top: u }, fin.bottom, fin.top, ease((a - 0.50) / 0.22));
}

// ---- Passes for the guards without a keyed pass of their own ----
//
// `pass` 0 = the guard set; 0.25 = that guard's own answer (the PassMid
// below: how this particular guard is taken apart); 0.5 = the point where
// one of the keyed passes above hands to the pass tableau; from there it is
// that pass, settling into side control.

type PassHand = "KNEE_L" | "KNEE_R" | "COLLAR" | "HEAD" | "SHOULDER_R";
// aim: a = knee, b = ankle (legAim). Otherwise a = ankle, b = knee hint (legReach).
interface PassLeg { readonly aim: boolean; readonly a: V3; readonly b: V3; readonly flex: number }
interface PassMid {
  readonly uPos: V3; readonly uPitch: number; readonly uYaw: number; readonly uTorso: number;
  readonly uLegR: PassLeg; readonly uLegL: PassLeg;
  readonly uHandR: PassHand; readonly uHandL: PassHand;
  readonly wPos: V3; readonly wPitch: number; readonly wYaw: number; readonly wTorso: number;
  readonly wLegL: PassLeg; readonly wLegR: PassLeg;
  readonly wHandL: V3; readonly wHandR: V3;
}
const reachLeg = (a: V3, b: V3, flex = 0): PassLeg => ({ aim: false, a, b, flex });
const aimLeg = (a: V3, b: V3, flex = 0): PassLeg => ({ aim: true, a, b, flex });
const FRAME_L: V3 = [0.24, 0.36, 0.20];
const FRAME_R: V3 = [-0.22, 0.42, 0.20];

// Butterfly → smash pass: the hips sprawl back, the chest drops onto the
// knees and folds both of them to the +x side; an underhook pins the far
// shoulder. The guard player is knocked off the seat onto the back.
const BUTTERFLY_PASS: PassMid = {
  uPos: [0, 0.40, -0.40], uPitch: 0.45, uYaw: 0, uTorso: 0.85,
  uLegR: aimLeg([0.26, KNEE_ON_MAT, -0.45], [0.28, 0.04, -0.80], 0.6),
  uLegL: reachLeg([-0.30, 0.05, -0.95], [-0.32, 0.02, -0.60]),
  uHandR: "KNEE_L", uHandL: "SHOULDER_R",
  wPos: [0, 0.16, 0.10], wPitch: -1.25, wYaw: 0, wTorso: 0.20,
  wLegL: reachLeg([0.42, 0.07, -0.22], [0.60, 0.35, 0.0], 0.3),
  wLegR: reachLeg([0.22, 0.12, -0.30], [0.45, 0.50, -0.05], 0.3),
  wHandL: [0.22, 0.40, 0.22], wHandR: [-0.22, 0.40, 0.22],
};
// Collar-and-sleeve → toreando: posture back up out of the collar grip, up
// off the knee into a crouch, both hands on the knees; the feet come off.
const COLLAR_SLEEVE_PASS: PassMid = {
  uPos: [0, 0.66, -0.56], uPitch: 0.50, uYaw: 0, uTorso: 0.80,
  uLegR: aimLeg([0.24, 0.38, -0.34], [0.26, 0.05, -0.54]),
  uLegL: reachLeg([-0.30, 0.05, -0.46], [-0.34, 0.60, -0.11]),
  uHandR: "KNEE_L", uHandL: "KNEE_R",
  wPos: [0, 0.18, 0], wPitch: -Math.PI / 2 - 0.12, wYaw: 0, wTorso: 0.25,
  wLegL: reachLeg([0.24, 0.07, -0.30], [0.32, 0.60, -0.05]),
  wLegR: reachLeg([-0.24, 0.07, -0.30], [-0.32, 0.60, -0.05]),
  wHandL: [0.22, 0.40, 0.22], wHandR: [-0.22, 0.40, 0.22],
};
// Reverse De La Riva → knee slice: the hooked knee is driven inward across
// the guard player's thigh with the hips lowered, so the hook has nothing
// to lift; one hand pins the far knee, the other takes the collar.
const REVERSE_DLR_PASS: PassMid = {
  uPos: [0, 0.60, -0.20], uPitch: 0.25, uYaw: 0, uTorso: 0.65,
  uLegR: reachLeg([0.28, 0.07, -0.02], [-0.05, 0.40, 0.30]),
  uLegL: reachLeg([-0.26, 0.07, -0.45], [-0.30, 0.50, 0.20]),
  uHandR: "COLLAR", uHandL: "KNEE_R",
  wPos: [0.03, 0.16, -0.05], wPitch: -Math.PI / 2 - 0.05, wYaw: 0, wTorso: 0.40,
  wLegL: reachLeg([0.42, 0.07, -0.42], [1.05, 0.35, 0.37], 0.2),
  wLegR: reachLeg([-0.10, 0.30, -0.42], [-0.10, 1.00, -0.20], 0.2),
  wHandL: FRAME_L, wHandR: FRAME_R,
};
// Half guard → cross-face pass: the cross-face turns the head away and
// flattens the guard player; the hips lift, the trapped knee comes up and
// out of the scissor while the free hand pushes the top knee down.
const HALF_GUARD_PASS: PassMid = {
  uPos: [-0.05, 0.42, -0.24], uPitch: 0.45, uYaw: 0, uTorso: 0.85,
  uLegR: aimLeg([0.36, KNEE_ON_MAT, -0.19], [0.48, 0.05, -0.54], 0.6),
  uLegL: aimLeg([-0.20, 0.22, -0.02], [-0.10, 0.10, -0.34], 0.6),
  uHandR: "HEAD", uHandL: "KNEE_R",
  wPos: [-0.02, 0.16, 0], wPitch: -Math.PI / 2 - 0.05, wYaw: 0.20, wTorso: 0.20,
  wLegL: reachLeg([0.30, 0.07, -0.40], [0.45, 0.45, -0.10]),
  wLegR: reachLeg([-0.02, 0.07, -0.45], [-0.10, 0.50, -0.15]),
  wHandL: [0.20, 0.36, 0.30], wHandR: [-0.30, 0.30, 0.25],
};
// X-guard → back step: the held leg is pulled off the shoulder, the hips
// turn away and the far leg steps back round behind, out of both hooks.
const X_GUARD_PASS: PassMid = {
  uPos: [-0.10, 0.55, -0.15], uPitch: 0.30, uYaw: 1.0, uTorso: 0.55,
  uLegR: reachLeg([-0.05, 0.06, -0.55], [0.0, 0.50, -0.20]),
  uLegL: reachLeg([-0.34, 0.06, -0.05], [-0.50, 0.50, 0.30]),
  uHandR: "KNEE_L", uHandL: "KNEE_R",
  wPos: [-0.02, 0.16, -0.06], wPitch: -Math.PI / 2 - 0.10, wYaw: 0, wTorso: 0.30,
  wLegL: reachLeg([0.40, 0.07, -0.40], [0.50, 0.50, 0.0], 0.2),
  wLegR: reachLeg([-0.05, 0.25, -0.40], [-0.15, 0.90, -0.10], 0.2),
  wHandL: FRAME_L, wHandR: FRAME_R,
};
// Single-leg X → knee slice: the foot is pushed off the hip, the trapped
// foot pulled back out of the armpit and that knee turned in and down.
const SINGLE_X_PASS: PassMid = {
  uPos: [0.06, 0.58, -0.20], uPitch: 0.25, uYaw: 0, uTorso: 0.65,
  uLegR: reachLeg([0.26, 0.07, -0.06], [0.0, 0.40, 0.25]),
  uLegL: reachLeg([-0.28, 0.07, -0.40], [-0.30, 0.50, 0.20]),
  uHandR: "KNEE_L", uHandL: "COLLAR",
  wPos: [0.03, 0.16, -0.06], wPitch: -Math.PI / 2 - 0.08, wYaw: 0, wTorso: 0.35,
  wLegL: reachLeg([0.42, 0.07, -0.40], [1.00, 0.35, 0.40], 0.2),
  wLegR: reachLeg([-0.10, 0.28, -0.40], [-0.10, 1.00, -0.20], 0.2),
  wHandL: FRAME_L, wHandR: FRAME_R,
};

function passHand(k: PassHand, wf: BodyFrames): V3 {
  switch (k) {
    case "KNEE_L": return v3add(wf.kneeL, [0, 0.05, 0]);
    case "KNEE_R": return v3add(wf.kneeR, [0, 0.05, 0]);
    case "COLLAR": return v3add(wf.torsoPos, m3MulV(wf.torsoRot, [-0.08, 0.40, 0.12]));
    case "HEAD": return v3add(wf.headPos, [-0.12, -0.02, 0]);
    case "SHOULDER_R": return v3add(wf.shoulderR, [0, 0.05, 0]);
  }
}

function passLeg(pose: BodyPose, place: RigPlacement, side: "L" | "R", l: PassLeg): LegPose {
  return l.aim ? legAim(pose, place, side, l.a, l.b, l.flex) : legReach(pose, place, side, l.a, l.b, l.flex);
}

function guardPass(pass: number, base: ScenePoses, m: PassMid, entry: (p: number) => ScenePoses): ScenePoses {
  const a = clamp01(pass);
  if (a >= 0.5) return entry(a);
  const B = BOTTOM_PLACEMENT;
  const T = TOP_PLACEMENT;
  const w: Draft = { ...base.bottom };
  const u: Draft = { ...base.top };
  u.pelvisX = m.uPos[0]; u.pelvisY = m.uPos[1]; u.pelvisZ = topZ(m.uPos[2]);
  u.pelvisPitch = m.uPitch; u.pelvisYaw = m.uYaw; u.pelvisRoll = 0;
  u.torsoPitch = m.uTorso; u.torsoRoll = 0;
  u.legR = passLeg(u, T, "R", m.uLegR);
  u.legL = passLeg(u, T, "L", m.uLegL);
  const sunkU = 0.04 - lowestJointY(u, T);
  if (sunkU > 0) u.pelvisY += sunkU;
  w.pelvisX = m.wPos[0]; w.pelvisY = m.wPos[1]; w.pelvisZ = m.wPos[2];
  w.pelvisPitch = m.wPitch; w.pelvisYaw = m.wYaw; w.pelvisRoll = 0;
  w.torsoPitch = m.wTorso; w.torsoRoll = 0;
  w.legL = passLeg(w, B, "L", m.wLegL);
  w.legR = passLeg(w, B, "R", m.wLegR);
  const sunkW = 0.04 - lowestJointY(w, B);
  if (sunkW > 0) w.pelvisY += sunkW;
  const wf = computeBodyFrames(w, B);
  u.armR = armReach(u, T, "R", passHand(m.uHandR, wf), 0.1, 0.9);
  u.armL = armReach(u, T, "L", passHand(m.uHandL, wf), 0.1, 0.9);
  w.armL = armReach(w, B, "L", m.wHandL, 0.25, 0.4);
  w.armR = armReach(w, B, "R", m.wHandR, 0.25, 0.4);
  if (a <= 0.25) return handOver(base, w, u, ease(a / 0.25));
  const e = entry(0.5);
  return handOver({ bottom: w, top: u }, e.bottom, e.top, ease((a - 0.25) / 0.25));
}

// ---- More open guards: butterfly, collar-and-sleeve, reverse De La Riva ----

// Where an instep hooks under a thigh: inside it, a little past half-way to
// the knee. `sx` is the opponent's side (−1 = L, +1 = R).
function insideThigh(uf: BodyFrames, sx: number): V3 {
  const knee = sx < 0 ? uf.kneeL : uf.kneeR;
  return v3add(mix3(hipWorld(uf, sx), knee, 0.55), [-sx * 0.05, 0.0, 0.02]);
}

// Butterfly guard: sitting up in front of a kneeling opponent, both insteps
// hooked inside the thighs, the −x arm underhooked round the back, the +x
// hand on the sleeve.
// `sweep` 0 = the guard set; 0.3 = fallen onto the +x shoulder with the held
// sleeve, the −x hook lifting the opponent's thigh so they tip over the arm
// that cannot post; 0.65 = the opponent over on the +x side, the guard
// player following; 1 = kneeling against their chest, pinning shoulder and
// hip.
export function computeButterflyGuardPoses(tMs: number, sweep = 0, pass = 0): ScenePoses {
  if (pass > 0) return guardPass(pass, computeButterflyGuardPoses(tMs), BUTTERFLY_PASS, (p) => kneelGuardPass(tMs, p, true));
  const a = clamp01(sweep);
  const K = OPEN_SWEEP_STOPS;
  const B = BOTTOM_PLACEMENT;
  const T = TOP_PLACEMENT;
  const w = neutralDraft(breathOscillator(tMs, 0.5), kneelLeg(0.44));
  const u = neutralDraft(breathOscillator(tMs, 0.45, Math.PI * 0.6), kneelLeg(0.44));

  u.pelvisX = keyed(a, K, [0, 0.12, 0.44, 0.48]);
  u.pelvisY = keyed(a, K, [0.46, 0.52, 0.22, 0.17]);
  const uz = keyed(a, K, [-0.45, -0.42, -0.45, -0.45]);
  u.pelvisZ = topZ(uz);
  u.pelvisPitch = keyed(a, K, [0.15, 0.30, 0.10, 0.0]);
  u.pelvisRoll = keyed(a, K, [0, -0.45, -1.30, -1.42]);
  u.torsoPitch = keyed(a, K, [0.35, 0.55, 0.25, 0.05]);
  u.headPitch = 0.3;
  // Both knees down; the −x thigh is lifted by the hook, then stacks on top.
  u.legR = legAim(u, T, "R",
    keyed3(a, K, [[0.26, KNEE_ON_MAT, uz + 0.05], [0.28, KNEE_ON_MAT, uz + 0.05], [0.34, 0.07, uz + 0.26], [0.36, 0.07, uz + 0.26]]),
    keyed3(a, K, [[0.24, 0.04, uz - 0.31], [0.26, 0.04, uz - 0.31], [0.10, 0.05, uz + 0.06], [0.10, 0.05, uz + 0.06]]), 0.6);
  u.legL = legAim(u, T, "L",
    keyed3(a, K, [[-0.26, KNEE_ON_MAT, uz + 0.05], [-0.16, 0.34, uz + 0.14], [0.22, 0.30, uz + 0.32], [0.22, 0.30, uz + 0.32]]),
    keyed3(a, K, [[-0.24, 0.04, uz - 0.31], [-0.20, 0.30, uz - 0.22], [-0.02, 0.22, uz + 0.06], [-0.02, 0.22, uz + 0.06]]), 0.6);
  const sunkU = 0.04 - lowestJointY(u, T);
  if (sunkU > 0) u.pelvisY += sunkU;
  // The held sleeve is pinned to the guard player's side, then ends on the
  // mat; the free hand rests on the shoulder, then breaks the fall.
  u.armR = armReach(u, T, "R",
    keyed3(a, K, [[0.3, 0.45, -0.12], [0.44, 0.28, -0.06], [1.52, 0.06, uz + 0.20], [1.66, 0.05, uz + 0.10]]), 0.1, 0.3);
  u.armL = armReach(u, T, "L",
    keyed3(a, K, [[-0.26, 0.665, -0.02], [-0.20, 0.66, 0.06], [0.60, 0.05, uz + 0.62], [0.60, 0.05, uz + 0.62]]), 0.1, 0.3);
  const uf = computeBodyFrames(u, T);

  const wx = keyed(a, K, [0, 0.16, 0.32, 0.74]);
  const wz = keyed(a, K, [0.10, 0.08, -0.06, -0.18]);
  w.pelvisX = wx;
  w.pelvisY = keyed(a, K, [0.16, 0.16, 0.24, 0.42]) + Math.sin(Math.PI * clamp01((a - 0.65) / 0.35)) * 0.05;
  w.pelvisZ = wz;
  w.pelvisPitch = keyed(a, K, [-0.15, -0.55, -0.50, 0.30]);
  w.pelvisRoll = keyed(a, K, [0, 1.05, 0.90, 0]); // down onto the +x shoulder
  w.torsoRoll = keyed(a, K, [-0.30, -0.20, 0, 0]); // head beside the chest on the underhook side
  w.torsoPitch = keyed(a, K, [0.45, 0.25, 0.25, 0.45]);
  w.headPitch = 0.35;
  w.legL = legReach(w, B, "L",
    keyed3(a, K, [insideThigh(uf, 1), insideThigh(uf, 1), [wx + 0.25, 0.05, wz - 0.30], [wx + 0.17, 0.04, wz + 0.32]]),
    keyed3(a, K, [[0.70, 0.30, -0.05], [0.75, 0.25, -0.05], [wx + 0.45, 0.50, wz - 0.10], [wx + 0.20, 0.0, wz - 0.50]]),
    keyed(a, K, [0.9, 0.9, 0.3, 0.6]));
  w.legR = legReach(w, B, "R",
    keyed3(a, K, [insideThigh(uf, -1), insideThigh(uf, -1), [wx - 0.05, 0.30, wz - 0.42], [wx - 0.17, 0.04, wz + 0.32]]),
    keyed3(a, K, [[-0.70, 0.30, -0.05], [-0.60, 0.50, -0.05], [wx - 0.50, 0.50, wz - 0.20], [wx - 0.20, 0.0, wz - 0.50]]),
    keyed(a, K, [0.9, 0.9, 0.3, 0.6]));
  const sunkW = 0.04 - lowestJointY(w, B);
  if (sunkW > 0) w.pelvisY += sunkW;

  // Underhook and sleeve until the opponent is over; then shoulder and hip.
  const back = v3add(uf.torsoPos, m3MulV(uf.torsoRot, [-0.145, 0.26, -0.05]));
  const pinShoulder = v3add(uf.torsoPos, m3MulV(uf.torsoRot, [-0.10, 0.36, 0.14]));
  const pinHip = v3add(uf.pelvisPos, m3MulV(uf.pelvisRot, [-0.12, 0.05, 0.12]));
  w.armL = armReach(w, B, "L", mix3(uf.handR, pinShoulder, ease((a - 0.45) / 0.35)), 0.2, 0.9);
  w.armR = armReach(w, B, "R", mix3(back, pinHip, ease((a - 0.55) / 0.35)), 0.2, 0.9);
  return { bottom: w, top: u };
}

// Collar-and-sleeve guard on an opponent in combat base: the −x hand deep in
// the collar, the +x hand on the sleeve with that foot on the same bicep,
// the other foot on the far hip. The collar grip keeps the opponent bent
// low. `tri` 0 = the guard set; 0.45 = the sleeve dragged across, the −x
// leg off the hip and over that shoulder, the other foot down on the hip;
// from there the triangle tableau takes over and closes (0.5 → 1 is its
// lock).
export function computeCollarSleeveGuardPoses(tMs: number, tri = 0, pass = 0): ScenePoses {
  if (pass > 0) return guardPass(pass, computeCollarSleeveGuardPoses(tMs), COLLAR_SLEEVE_PASS, (p) => kneelGuardPass(tMs, p, false));
  const a = clamp01(tri);
  const s = ease(a / 0.45);
  const B = BOTTOM_PLACEMENT;
  const T = TOP_PLACEMENT;
  const w = neutralDraft(breathOscillator(tMs, 0.5), kneelLeg(0.44));
  const u = neutralDraft(breathOscillator(tMs, 0.45, Math.PI * 0.6), kneelLeg(0.44));

  u.pelvisY = mix(0.50, 0.45, s);
  const uz = mix(-0.45, -0.56, s);
  u.pelvisZ = topZ(uz);
  u.pelvisPitch = mix(0.35, 0.42, s);
  u.torsoPitch = mix(0.90, 0.60, s);
  u.headPitch = 0.3;
  u.legR = legAim(u, T, "R", cbKnee(0, uz), cbShin(0, uz), 0.6);
  u.legL = legReach(u, T, "L", cbFoot(0, uz), cbHint(0, uz), 0);
  const sunkU = 0.04 - lowestJointY(u, T);
  if (sunkU > 0) u.pelvisY += sunkU;
  // The held +x arm is dragged across the body; the −x hand comes off the
  // guard player's thigh and posts.
  u.armR = armReach(u, T, "R", mix3([0.26, 0.34, 0.15], [-0.10, 0.36, 0.24], s), 0.1, 0.3);
  u.armL = armReach(u, T, "L", mix3([-0.26, 0.36, -0.1], [-0.42, 0.03, -0.25], s), 0.1, 0.3);
  const uf = computeBodyFrames(u, T);

  w.pelvisY = mix(0.20, 0.26, s);
  w.pelvisPitch = -Math.PI / 2 - mix(0.05, 0.30, s);
  w.pelvisRoll = 0.12 * s;
  w.torsoPitch = mix(0.70, 0.20, s);
  w.headPitch = mix(0.35, 0.5, s);
  const nape = v3add(v3scale(v3add(uf.shoulderL, uf.shoulderR), 0.5), m3MulV(uf.torsoRot, [0, 0.18, 0.015]));
  const farHip = v3add(hipWorld(uf, -1), [-0.01, 0.08, 0.13]);
  w.legR = legReach(w, B, "R",
    keyed3(s, [0, 0.5, 1], [farHip, v3add(uf.shoulderL, [-0.10, 0.20, 0.04]), v3add(nape, [0.22, 0.04, -0.06])]),
    keyed3(s, [0, 0.5, 1], [[-0.42, 0.68, 0.045], [-0.50, 0.80, 0.10], v3add(nape, [-0.14, 0.05, -0.07])]),
    0.4 * s);
  w.legL = legReach(w, B, "L",
    mix3(soleOn(uf.bicepR), v3add(uf.pelvisPos, [0.14, 0.02, 0.14]), s),
    mix3([0.50, 0.60, 0.10], [0.42, 0.50, -0.20], s), -0.3 * s);
  const sunkW = 0.04 - lowestJointY(w, B);
  if (sunkW > 0) w.pelvisY += sunkW;
  const collar = v3add(uf.torsoPos, m3MulV(uf.torsoRot, [-0.10, 0.50, 0.08]));
  const crown = v3add(uf.headPos, [0, 0.07, -0.02]);
  w.armL = armReach(w, B, "L", uf.handR, 0.25, 0.9);
  w.armR = armReach(w, B, "R", mix3(collar, v3add(crown, [-0.05, 0, 0]), s), 0.25, 0.9);

  const fin = computeFinishPoses("TRIANGLE", tMs, { lock: clamp01((a - 0.5) / 0.5) });
  return handOver({ bottom: w, top: u }, fin.bottom, fin.top, ease((a - 0.45) / 0.25));
}

// Reverse De La Riva on a standing opponent, same distance as the De La
// Riva set: the −x leg comes from between their legs and hooks behind the
// lead (+x) knee with its own knee turned out, the +x foot is on that hip,
// the +x hand holds the ankle and the −x hand the inside of the knee.
// `sweep` 0 = the guard set; 0.35 = hips slid in under the lead leg, hook
// lifting behind the knee and the foot on the hip pushing: the opponent,
// unable to step back off the held ankle, tips backward; 0.7 = they sit
// down, the guard player sitting up after them; 1 = up in combat base over
// them with the leg held at the waist.
export function computeReverseDlrGuardPoses(tMs: number, sweep = 0, pass = 0): ScenePoses {
  if (pass > 0) return guardPass(pass, computeReverseDlrGuardPoses(tMs), REVERSE_DLR_PASS, (p) => computeDlrGuardPoses(tMs, 0, p));
  const a = clamp01(sweep);
  const K = DLR_SWEEP_STOPS;
  const B = BOTTOM_PLACEMENT;
  const T = TOP_PLACEMENT;
  const w = neutralDraft(breathOscillator(tMs, 0.5), kneelLeg(0.44));
  const u = neutralDraft(breathOscillator(tMs, 0.45, Math.PI * 0.6), kneelLeg(0.44));

  u.pelvisY = keyed(a, K, [0.76, 0.58, 0.17, 0.16]);
  const uz = keyed(a, K, [-0.20, -0.46, -0.74, -0.80]);
  u.pelvisZ = topZ(uz);
  u.pelvisPitch = keyed(a, K, [0.10, -0.25, -0.85, -1.35]);
  u.torsoPitch = keyed(a, K, [0.55, 0.50, 0.40, 0.15]);
  u.headPitch = 0.3;
  const heldFoot = keyed3(a, K, [[0.28, 0.07, -0.02], [0.28, 0.08, -0.04], [0.28, 0.22, -0.16], [0.30, 0.46, -0.42]]);
  u.legR = legReach(u, T, "R", heldFoot,
    keyed3(a, K, [[0.30, 0.50, 0.50], [0.36, 0.60, uz + 0.50], [0.45, 0.80, uz + 0.50], [0.45, 0.80, uz + 0.50]]), 0);
  u.legL = legReach(u, T, "L",
    keyed3(a, K, [[-0.24, 0.07, -0.45], [-0.28, 0.07, -0.72], [-0.34, 0.08, -0.28], [-0.36, 0.08, -0.26]]),
    keyed3(a, K, [[-0.28, 0.50, 0.20], [-0.34, 0.60, uz + 0.50], [-0.40, 0.70, uz + 0.50], [-0.40, 0.70, uz + 0.50]]), 0);
  const sunkU = 0.04 - lowestJointY(u, T);
  if (sunkU > 0) u.pelvisY += sunkU;
  const uf = computeBodyFrames(u, T);

  const wx = keyed(a, K, [0.06, 0.04, 0.08, 0.14]);
  const wz = keyed(a, K, [-0.10, -0.20, -0.26, -0.46]);
  w.pelvisX = wx;
  w.pelvisY = keyed(a, K, [0.18, 0.24, 0.20, 0.42]) + Math.sin(Math.PI * clamp01((a - 0.7) / 0.3)) * 0.06;
  w.pelvisZ = wz;
  w.pelvisPitch = keyed(a, K, [-Math.PI / 2 - 0.10, -Math.PI / 2 - 0.30, -0.50, 0.12]);
  w.torsoPitch = keyed(a, K, [0.55, 0.35, 0.40, 0.35]);
  w.headPitch = 0.35;
  const hook = v3add(uf.kneeR, [0, 0.11, 0.02]);
  const hipPush = v3add(hipWorld(uf, 1), [0.075, 0.055, -0.03]);
  w.legR = legReach(w, B, "R",
    keyed3(a, K, [hook, hook, [-0.24, 0.05, wz - 0.10], [wx - 0.22, 0.05, wz - 0.32]]),
    keyed3(a, K, [[-0.5, 0.45, -0.1], [-0.50, 0.50, -0.20], [-0.50, 0.50, wz - 0.10], [wx - 0.24, 0.70, wz - 0.35]]),
    keyed(a, K, [0.9, 0.9, 0.2, 0.2]));
  w.legL = legReach(w, B, "L",
    keyed3(a, K, [hipPush, hipPush, [wx + 0.22, 0.05, wz + 0.10], [wx + 0.17, 0.04, wz + 0.30]]),
    keyed3(a, K, [[0.9, 0.6, 0.3], [0.90, 0.60, 0.20], [0.70, 0.40, -0.30], [wx + 0.17, 0.0, wz - 0.45]]),
    keyed(a, K, [0, -0.2, 0.2, 0.6]));
  const sunkW = 0.04 - lowestJointY(w, B);
  if (sunkW > 0) w.pelvisY += sunkW;
  const wf = computeBodyFrames(w, B);

  // Opponent: hands down on the guard player's knees → back to the mat.
  u.armL = armReach(u, T, "L",
    keyed3(a, K, [v3add(wf.kneeR, [0, 0.05, 0]), [-0.30, 0.50, uz + 0.35], [-0.32, 0.04, uz - 0.32], [-0.34, 0.04, uz - 0.30]]), 0.1, 0.3);
  u.armR = armReach(u, T, "R",
    keyed3(a, K, [v3add(wf.kneeL, [0, 0.06, 0]), [0.40, 0.50, uz + 0.35], [0.42, 0.04, uz - 0.32], [0.44, 0.04, uz - 0.30]]), 0.1, 0.3);

  // +x hand on the ankle throughout; −x hand inside the knee, then posting
  // to sit up, then back onto the knee.
  w.armL = armReach(w, B, "L", v3add(heldFoot, [0.02, 0.05, 0.02]), 0.2, 0.95);
  const kneeGrip = v3add(uf.kneeR, [-0.06, -0.02, 0.05]);
  w.armR = armReach(w, B, "R",
    a <= 0.7
      ? keyed3(a, K, [kneeGrip, kneeGrip, [-0.36, 0.04, -0.10], [-0.36, 0.04, -0.10]])
      : mix3([-0.36, 0.04, -0.10], v3add(uf.kneeR, [-0.05, 0.08, 0.05]), ease((a - 0.75) / 0.25)),
    0.2, 0.85, [wx - 1.0, 0.60, wz + 0.20]);
  return { bottom: w, top: u };
}

// Lowest joint centre of a posed body, ankles included — how far a blend
// between two key poses has pushed something toward (or through) the mat.
export function lowestJointY(pose: BodyPose, place: RigPlacement): number {
  const fr = computeBodyFrames(pose, place);
  let low = Math.min(fr.pelvisPos[1], fr.headPos[1], fr.shoulderL[1], fr.shoulderR[1], fr.kneeL[1], fr.kneeR[1]);
  for (const sx of [-1, 1]) {
    const d = legDirections(sx < 0 ? pose.legL : pose.legR);
    const hip = hipWorld(fr, sx);
    const knee = v3add(hip, v3scale(m3MulV(fr.pelvisRot, [d.thigh[0] * sx, d.thigh[1], d.thigh[2]]), RIG_DIMS.thigh));
    const ankle = v3add(knee, v3scale(m3MulV(fr.pelvisRot, [d.shin[0] * sx, d.shin[1], d.shin[2]]), RIG_DIMS.shin));
    low = Math.min(low, ankle[1]);
  }
  return low;
}

// ---- Pose blending ---------------------------------------------------------
// Straight per-channel interpolation between two full poses. Technique
// sequences (sequences.ts) play as a chain of key poses blended with this,
// then smoothed again by the rig's springs.

export function lerpBodyPose(a: BodyPose, b: BodyPose, t: number): BodyPose {
  const l = (x: number, y: number): number => x + (y - x) * t;
  // Limb angles that come out of an IK solve are atan2 results: two nearly
  // identical limbs can sit either side of ±π. Blend those the short way
  // round, or the limb sweeps a full circle (through the mat) to get there.
  const ang = (x: number, y: number): number => {
    let d = (y - x) % TWO_PI;
    if (d > Math.PI) d -= TWO_PI;
    else if (d < -Math.PI) d += TWO_PI;
    return x + d * t;
  };
  const arm = (p: ArmPose, q: ArmPose): ArmPose => ({
    shoulderPitch: ang(p.shoulderPitch, q.shoulderPitch),
    shoulderRoll: ang(p.shoulderRoll, q.shoulderRoll),
    shoulderYaw: ang(p.shoulderYaw, q.shoulderYaw),
    elbowBend: l(p.elbowBend, q.elbowBend),
    tremor: l(p.tremor, q.tremor),
    grip: l(p.grip ?? 0.25, q.grip ?? 0.25),
  });
  const leg = (p: LegPose, q: LegPose): LegPose => ({
    hipPitch: ang(p.hipPitch, q.hipPitch),
    hipYaw: ang(p.hipYaw, q.hipYaw),
    hipRoll: ang(p.hipRoll, q.hipRoll),
    kneeBend: l(p.kneeBend, q.kneeBend),
    ankle: l(p.ankle ?? 0, q.ankle ?? 0),
  });
  return {
    pelvisX: l(a.pelvisX, b.pelvisX), pelvisY: l(a.pelvisY, b.pelvisY), pelvisZ: l(a.pelvisZ, b.pelvisZ),
    pelvisPitch: l(a.pelvisPitch, b.pelvisPitch), pelvisYaw: l(a.pelvisYaw, b.pelvisYaw), pelvisRoll: l(a.pelvisRoll, b.pelvisRoll),
    torsoPitch: l(a.torsoPitch, b.torsoPitch), torsoYaw: l(a.torsoYaw, b.torsoYaw), torsoRoll: l(a.torsoRoll, b.torsoRoll),
    torsoTremor: l(a.torsoTremor, b.torsoTremor),
    headPitch: l(a.headPitch, b.headPitch), headYaw: l(a.headYaw, b.headYaw),
    breath: l(a.breath, b.breath),
    armL: arm(a.armL, b.armL), armR: arm(a.armR, b.armR),
    legL: leg(a.legL, b.legL), legR: leg(a.legR, b.legR),
  };
}

// A closed guard coming open (or closing). Blended joint angles would drag
// the heels straight through the opponent's waist; the ankles go out round
// the flanks instead: each follows an arc from where it is in `from` to
// where it is in `to`, bowed outward to its own side, and the leg is solved
// to it on the blended body.
const OPEN_LEGS_BOW = 0.40;
const OPEN_LEGS_KNEE = 0.20;
export function openLegsBlend(from: BodyPose, to: BodyPose, u: number): BodyPose {
  const place = BOTTOM_PLACEMENT;
  const mid = lerpBodyPose(from, to, u);
  const joints = (p: BodyPose, sx: number): { knee: V3; ankle: V3 } => {
    const fr = computeBodyFrames(p, place);
    const d = legDirections(sx < 0 ? p.legL : p.legR);
    const knee = v3add(hipWorld(fr, sx), v3scale(m3MulV(fr.pelvisRot, [d.thigh[0] * sx, d.thigh[1], d.thigh[2]]), RIG_DIMS.thigh));
    return { knee, ankle: v3add(knee, v3scale(m3MulV(fr.pelvisRot, [d.shin[0] * sx, d.shin[1], d.shin[2]]), RIG_DIMS.shin)) };
  };
  const mf = computeBodyFrames(mid, place);
  const bow = Math.sin(Math.PI * u);
  const solve = (sx: number): LegPose => {
    const a = joints(from, sx);
    const b = joints(to, sx);
    const out = Math.sign(hipWorld(mf, sx)[0] - mf.pelvisPos[0]) || 1;
    const c = v3add(mix3(a.ankle, b.ankle, 0.5), [out * OPEN_LEGS_BOW, 0, 0]);
    const ankle = v3add(v3add(v3scale(a.ankle, (1 - u) * (1 - u)), v3scale(c, 2 * u * (1 - u))), v3scale(b.ankle, u * u));
    const hint = v3add(mix3(a.knee, b.knee, u), [out * OPEN_LEGS_KNEE * bow, 0, 0]);
    const fa = (sx < 0 ? from.legL.ankle : from.legR.ankle) ?? 0;
    const fb = (sx < 0 ? to.legL.ankle : to.legR.ankle) ?? 0;
    return legReach(mid, place, sx < 0 ? "L" : "R", ankle, hint, fa + (fb - fa) * u);
  };
  return { ...mid, legL: solve(-1), legR: solve(1) };
}

// -----------------------------------------------------------------------------
// Contact IK — the layer that makes hands actually land on the opponent.
//
// Forward kinematics (computeBodyFrames) reconstructs world-space joint
// positions for a posed rig: torso frame, shoulders, hands, knees, biceps,
// head. Zone anchors map each grip/base zone onto the *current* opponent
// body, and a two-bone arm solver plants the reaching hand there. The result:
// grips visibly connect, and stay connected while the opponent crumples,
// because the anchor moves with their pose.
//
// computeScenePoses orchestrates the (acyclic) dependency order:
//   1. pose both bodies with state-table arms,
//   2. defender arms IK → anchors on the attacker's torso-level frame,
//   3. attacker arms IK → anchors on the *final* defender frame (so sleeve
//      grips track the defender's hands),
//   4. heads track the opponent's head.

// 3×3 rotation matrices, row-major. Transpose = inverse for pure rotations.
type M3 = readonly [number, number, number, number, number, number, number, number, number];

const M3_ID: M3 = [1, 0, 0, 0, 1, 0, 0, 0, 1];

function m3Mul(a: M3, b: M3): M3 {
  const r = new Array<number>(9);
  for (let i = 0; i < 3; i += 1) {
    for (let j = 0; j < 3; j += 1) {
      r[i * 3 + j] =
        a[i * 3]! * b[j]! + a[i * 3 + 1]! * b[3 + j]! + a[i * 3 + 2]! * b[6 + j]!;
    }
  }
  return r as unknown as M3;
}

function m3MulV(m: M3, v: V3): V3 {
  return [
    m[0] * v[0] + m[1] * v[1] + m[2] * v[2],
    m[3] * v[0] + m[4] * v[1] + m[5] * v[2],
    m[6] * v[0] + m[7] * v[1] + m[8] * v[2],
  ];
}

function m3T(m: M3): M3 {
  return [m[0], m[3], m[6], m[1], m[4], m[7], m[2], m[5], m[8]];
}

function m3RotX(t: number): M3 {
  const c = Math.cos(t), s = Math.sin(t);
  return [1, 0, 0, 0, c, -s, 0, s, c];
}

function m3RotY(t: number): M3 {
  const c = Math.cos(t), s = Math.sin(t);
  return [c, 0, s, 0, 1, 0, -s, 0, c];
}

function m3RotZ(t: number): M3 {
  const c = Math.cos(t), s = Math.sin(t);
  return [c, -s, 0, s, c, 0, 0, 0, 1];
}

// three.js default Euler order "XYZ": R = Rx·Ry·Rz (pelvis / torso groups).
function m3EulerXYZ(x: number, y: number, z: number): M3 {
  return m3Mul(m3RotX(x), m3Mul(m3RotY(y), m3RotZ(z)));
}

// Rig joint groups with order "YXZ": R = Ry·Rx·Rz (hips, shoulders).
function m3EulerYXZ(x: number, y: number, z: number): M3 {
  return m3Mul(m3RotY(y), m3Mul(m3RotX(x), m3RotZ(z)));
}

function v3add(a: V3, b: V3): V3 {
  return [a[0] + b[0], a[1] + b[1], a[2] + b[2]];
}

function v3sub(a: V3, b: V3): V3 {
  return [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
}

function v3scale(a: V3, s: number): V3 {
  return [a[0] * s, a[1] * s, a[2] * s];
}

function v3len(a: V3): number {
  return Math.hypot(a[0], a[1], a[2]);
}

// Skeleton dimensions, single-sourced here and consumed by blockman.ts so
// the FK below never drifts from the rendered rig.
export const RIG_DIMS = Object.freeze({
  pelvisToTorso: 0.10,
  shoulderX: 0.24,
  shoulderY: 0.44,
  headY: 0.56,
  headCenterY: 0.12,
  upperArm: 0.28, // shoulder pivot → elbow pivot
  foreArm: 0.27,  // elbow pivot → hand centre
  hipX: 0.11,
  hipY: -0.05,
  thigh: 0.38,    // hip pivot → knee pivot
  shin: 0.36,     // knee pivot → ankle
});

// Where each rig's root sits in the world. yawPi rigs are turned 180° (the
// supine player) and mirror their pelvis x/z offsets in blockman.ts — the
// FK accounts for both so positions here are true world space.
export type RigPlacement = Readonly<{ origin: V3; yawPi: boolean }>;
export const BOTTOM_PLACEMENT: RigPlacement = Object.freeze({ origin: [0, 0, 0] as V3, yawPi: true });
export const TOP_PLACEMENT: RigPlacement = Object.freeze({ origin: [0, 0, -0.5] as V3, yawPi: false });

export type BodyFrames = Readonly<{
  pelvisPos: V3;
  pelvisRot: M3;
  torsoPos: V3;
  torsoRot: M3;
  headPos: V3;
  shoulderL: V3;
  shoulderR: V3;
  handL: V3;
  handR: V3;
  bicepL: V3;
  bicepR: V3;
  kneeL: V3;
  kneeR: V3;
}>;

export function computeBodyFrames(pose: BodyPose, place: RigPlacement): BodyFrames {
  const root = place.yawPi ? m3RotY(Math.PI) : M3_ID;
  // blockman mirrors pelvis x/z for yawPi rigs, and the root rotation
  // un-mirrors them — net effect: pose pelvis offsets are world-axis.
  const pelvisPos = v3add(place.origin, [pose.pelvisX, pose.pelvisY, pose.pelvisZ]);
  const pelvisRot = m3Mul(root, m3EulerXYZ(pose.pelvisPitch, pose.pelvisYaw, pose.pelvisRoll));
  const torsoPos = v3add(pelvisPos, m3MulV(pelvisRot, [0, RIG_DIMS.pelvisToTorso, 0]));
  const torsoRot = m3Mul(pelvisRot, m3EulerXYZ(pose.torsoPitch, pose.torsoYaw, pose.torsoRoll));
  const headPos = v3add(torsoPos, m3MulV(torsoRot, [0, RIG_DIMS.headY + RIG_DIMS.headCenterY, 0]));

  const armPoint = (arm: ArmPose, sideSign: number): { shoulder: V3; bicep: V3; hand: V3 } => {
    const shoulder = v3add(
      torsoPos,
      m3MulV(torsoRot, [RIG_DIMS.shoulderX * sideSign, RIG_DIMS.shoulderY, 0]),
    );
    const armRot = m3Mul(
      torsoRot,
      m3EulerYXZ(arm.shoulderPitch, arm.shoulderYaw * sideSign, arm.shoulderRoll * sideSign),
    );
    const bicep = v3add(shoulder, m3MulV(armRot, [0, -RIG_DIMS.upperArm / 2, 0]));
    const elbowPos = v3add(shoulder, m3MulV(armRot, [0, -RIG_DIMS.upperArm, 0]));
    const foreRot = m3Mul(armRot, m3RotX(-arm.elbowBend));
    const hand = v3add(elbowPos, m3MulV(foreRot, [0, -RIG_DIMS.foreArm, 0]));
    return { shoulder, bicep, hand };
  };
  const aL = armPoint(pose.armL, -1);
  const aR = armPoint(pose.armR, 1);

  const kneePoint = (leg: LegPose, sideSign: number): V3 => {
    const hip = v3add(
      pelvisPos,
      m3MulV(pelvisRot, [RIG_DIMS.hipX * sideSign, RIG_DIMS.hipY, 0]),
    );
    const legRot = m3Mul(
      pelvisRot,
      m3EulerYXZ(leg.hipPitch, leg.hipYaw * sideSign, leg.hipRoll * sideSign),
    );
    return v3add(hip, m3MulV(legRot, [0, -RIG_DIMS.thigh, 0]));
  };

  return {
    pelvisPos,
    pelvisRot,
    torsoPos,
    torsoRot,
    headPos,
    shoulderL: aL.shoulder,
    shoulderR: aR.shoulder,
    handL: aL.hand,
    handR: aR.hand,
    bicepL: aL.bicep,
    bicepR: aR.bicep,
    kneeL: kneePoint(pose.legL, -1),
    kneeR: kneePoint(pose.legR, 1),
  };
}

// World-space anchor for an attacker grip zone on the defender's body.
export function gripZoneAnchor(zone: string, opp: BodyFrames): V3 | null {
  switch (zone) {
    case "COLLAR_L":
      return v3add(opp.torsoPos, m3MulV(opp.torsoRot, [-0.10, 0.50, 0.08]));
    case "COLLAR_R":
      return v3add(opp.torsoPos, m3MulV(opp.torsoRot, [0.10, 0.50, 0.08]));
    case "SLEEVE_L":
    case "WRIST_L":
      return opp.handL;
    case "SLEEVE_R":
    case "WRIST_R":
      return opp.handR;
    case "BELT":
      return v3add(opp.pelvisPos, m3MulV(opp.pelvisRot, [0, 0.02, 0.12]));
    case "POSTURE_BREAK":
      return v3add(opp.torsoPos, m3MulV(opp.torsoRot, [0, 0.40, 0.10]));
    default:
      return null;
  }
}

// World-space anchor for a defender base zone on the attacker's body.
export function baseZoneAnchor(zone: string, opp: BodyFrames): V3 | null {
  switch (zone) {
    case "CHEST":
      return v3add(opp.torsoPos, m3MulV(opp.torsoRot, [0, 0.30, 0.14]));
    case "HIP":
      return v3add(opp.pelvisPos, m3MulV(opp.pelvisRot, [0, 0, 0.12]));
    case "KNEE_L":
      return opp.kneeL;
    case "KNEE_R":
      return opp.kneeR;
    case "BICEP_L":
      return opp.bicepL;
    case "BICEP_R":
      return opp.bicepR;
    default:
      return null;
  }
}

// Two-bone arm IK. Plants the hand centre on `targetWorld` (clamped to the
// reachable sphere — an out-of-range anchor reads as a full-extension
// strain). The elbow settles toward a down-and-out pole, and the solution
// comes back as the same YXZ shoulder Euler + elbow bend the rig consumes.
function solveArmIK(
  targetWorld: V3,
  shoulderWorld: V3,
  torsoRot: M3,
  sideSign: number,
  baseTremor: number,
  grip = 0.25,
  poleOverride?: V3,
): ArmPose {
  const a = RIG_DIMS.upperArm;
  const b = RIG_DIMS.foreArm;
  // Target in the shoulder's parent (torso) frame.
  const tRaw = m3MulV(m3T(torsoRot), v3sub(targetWorld, shoulderWorld));
  const dRaw = v3len(tRaw);
  const d = Math.max(0.10, Math.min(a + b - 0.01, dRaw));
  const dir = dRaw < 1e-6 ? ([0, -1, 0] as V3) : v3scale(tRaw, 1 / dRaw);

  const elbowBend = Math.PI - Math.acos(clampUnit((a * a + b * b - d * d) / (2 * a * b)));
  const alpha = Math.acos(clampUnit((a * a + d * d - b * b) / (2 * a * d)));

  // Elbow pole: down along the torso and slightly out/back, mirrored per side.
  const pole: V3 = poleOverride ?? [0.45 * sideSign, -0.8, -0.35];
  let axis = v3cross(dir, pole);
  if (v3len(axis) < 1e-5) axis = v3cross(dir, [1, 0, 0] as const);
  axis = v3norm(axis);
  // Rotate `dir` by α about `axis` (Rodrigues, axis ⊥ dir) → upper-arm dir.
  const u = v3add(
    v3scale(dir, Math.cos(alpha)),
    v3scale(v3cross(axis, dir), Math.sin(alpha)),
  );
  // Forearm direction follows from the (clamped) target.
  const f = v3norm(v3sub(v3scale(dir, d), v3scale(u, a)));

  // Build the shoulder rotation: local −y → u, and the elbow hinge (+x with
  // a *negative* rig rotation) demands xAxis = normalize(f × u).
  let xAxis = v3cross(f, u);
  if (v3len(xAxis) < 1e-5) xAxis = v3cross(u, [0, 0, 1] as const);
  xAxis = v3norm(xAxis);
  const yAxis: V3 = [-u[0], -u[1], -u[2]];
  const zAxis = v3cross(xAxis, yAxis);

  const m13 = zAxis[0], m23 = zAxis[1], m33 = zAxis[2];
  const m21 = xAxis[1], m22 = yAxis[1];
  const m11 = xAxis[0], m31 = xAxis[2];
  const pitch = Math.asin(-clampUnit(m23));
  let yaw: number;
  let roll: number;
  if (Math.abs(m23) < 0.9999) {
    yaw = Math.atan2(m13, m33);
    roll = Math.atan2(m21, m22);
  } else {
    yaw = Math.atan2(-m31, m11);
    roll = 0;
  }
  return {
    shoulderPitch: pitch,
    // The rig multiplies yaw/roll by sideSign; de-mirror so it round-trips.
    shoulderYaw: yaw * sideSign,
    shoulderRoll: roll * sideSign,
    elbowBend,
    tremor: baseTremor,
    grip,
  };
}

// Hand states whose arm should be IK-planted on the live anchor.
function ikEngaged(state: string): boolean {
  return state === "REACHING" || state === "CONTACT" || state === "GRIPPED";
}

function ikArm(
  hand: LimbSnapshot,
  cannedArm: ArmPose,
  anchorTable: "grip" | "base",
  oppFrames: BodyFrames,
  ownFrames: BodyFrames,
  side: "L" | "R",
): ArmPose {
  if (!ikEngaged(hand.state) || hand.target === null) return cannedArm;
  const anchor =
    anchorTable === "grip"
      ? gripZoneAnchor(hand.target, oppFrames)
      : baseZoneAnchor(hand.target, oppFrames);
  if (anchor === null) return cannedArm;
  const sideSign = side === "L" ? -1 : 1;
  const shoulder = side === "L" ? ownFrames.shoulderL : ownFrames.shoulderR;
  // GRIPPED: drag the grip a few cm toward one's own chest — reads as pull.
  let target = anchor;
  if (hand.state === "GRIPPED") {
    const chest = v3add(ownFrames.torsoPos, m3MulV(ownFrames.torsoRot, [0, 0.3, 0.1]));
    const toChest = v3sub(chest, anchor);
    const len = v3len(toChest);
    if (len > 1e-6) target = v3add(anchor, v3scale(toChest, Math.min(0.06, len) / len));
  }
  return solveArmIK(target, shoulder, ownFrames.torsoRot, sideSign, cannedArm.tremor, cannedArm.grip);
}

// Gaze: aim the head's face (+z when neutral) at the opponent's head.
// Returns clamped head pitch/yaw in the torso frame; blended on top of the
// pose's base head angles by computeScenePoses.
function lookAt(ownPose: BodyPose, ownFrames: BodyFrames, targetWorld: V3): { pitch: number; yaw: number } {
  const headOrigin = v3add(ownFrames.torsoPos, m3MulV(ownFrames.torsoRot, [0, RIG_DIMS.headY, 0]));
  const tLocal = v3norm(m3MulV(m3T(ownFrames.torsoRot), v3sub(targetWorld, headOrigin)));
  // Face = Rx(p)·Ry(yw)·ẑ = (sin yw, −cos yw·sin p, cos yw·cos p).
  const yaw = Math.atan2(tLocal[0], Math.max(0.15, tLocal[2]));
  const pitch = -Math.atan2(tLocal[1], Math.hypot(tLocal[0], tLocal[2]));
  const clamp = (v: number, lo: number, hi: number) => Math.max(lo, Math.min(hi, v));
  return {
    pitch: clamp(ownPose.headPitch * 0.3 + pitch * 0.7, -0.6, 1.1),
    yaw: clamp(ownPose.headYaw * 0.3 + yaw * 0.7, -0.75, 0.75),
  };
}

export type ScenePoses = Readonly<{ bottom: BodyPose; top: BodyPose }>;

// Where the hip-side hand of a side control plants: on the mat past the far
// hip, at the waist — clear of the thigh that comes up from that hip.
const SIDE_HIP_HAND: V3 = [0.26, 0.04, 0.02];
// The elbow of that arm stays up and outside, over the pinned body.
const SIDE_HIP_ELBOW: V3 = [0.50, 0.40, 0.05];

// ---- Side control tableau --------------------------------------------------
// Once the pass completes (GuardState SIDE_CONTROL) the bodies settle into the
// recognisable side-control hold: the bottom player flat on their back, pinned;
// the top player chest-to-chest across them, perpendicular, driving weight down.
// These are static holds — the rig's springs ease the transition in.

function computeSideControlBottomPose(nowMs: number): BodyPose {
  // Slow, heavy breathing under the pin.
  const breath = breathOscillator(nowMs, 0.32);
  const pose: BodyPose = {
    pelvisX: 0,
    pelvisY: 0.12, // near the mat
    pelvisZ: 0.0,
    pelvisPitch: -Math.PI / 2 + 0.05, // supine
    pelvisYaw: 0,
    pelvisRoll: 0,
    torsoPitch: 0.05, // barely curled — flattened out under the weight
    torsoYaw: 0,
    torsoRoll: 0,
    torsoTremor: 0,
    headPitch: 0.2,
    headYaw: 0.3, // turned away from the pressure
    breath,
    // Defensive frames: elbows tight to the ribs, forearms up between the
    // two chests (hip-side arm blocks the hip, head-side arm guards the neck).
    armL: { shoulderPitch: -0.75, shoulderRoll: 0.10, shoulderYaw: -0.35, elbowBend: 1.75, tremor: 0.15, grip: 1 },
    armR: { shoulderPitch: -0.55, shoulderRoll: 0.20, shoulderYaw: -0.20, elbowBend: 1.55, tremor: 0.15, grip: 1 },
    // Knees up, soles on the mat — ready to bridge or shrimp, never flat.
    legL: solveLeg([0.18, -0.74, 0.65], [0.02, -0.55, -0.83]),
    legR: solveLeg([0.14, -0.80, 0.58], [0.02, -0.62, -0.78]),
  };
  // The frames sit under the body lying across the chest, not up through
  // it: the far hand at the side of their neck, the near hand on their hip.
  const far = { ...armReach(pose, BOTTOM_PLACEMENT, "L", [0.195, 0.24, 0.31], 0.15, 1) };
  const near = { ...armReach(pose, BOTTOM_PLACEMENT, "R", [-0.38, 0.24, 0.30], 0.15, 1) };
  return { ...pose, armL: far, armR: near };
}

// `at` poses the body part-way *into* the hold (0 = still upright in front of
// the hips, 1 = settled): it comes round the legs and goes down onto the
// chest in one movement, limbs re-solved all the way.
function computeSideControlTopPose(nowMs: number, arrive = 1): BodyPose {
  const at = {
    pelvisX: mix(-0.24, -0.44, arrive),
    pelvisY: mix(0.40, 0.38, arrive),
    pelvisZ: mix(0.35, 0.78, arrive),
    pitch: mix(0.35, Math.PI / 2, arrive),
    roll: mix(0, -Math.PI / 2, arrive),
    torso: mix(0.50, 0.12, arrive),
  };
  const breath = breathOscillator(nowMs, 0.30, Math.PI * 0.6);
  // Prone and perpendicular: spine along world +x across the bottom player's
  // chest, chest facing the mat. With the rig's XYZ Euler order that is
  // pitch +π/2 with roll −π/2 (yaw stays 0); pelvis offsets are relative to
  // TOP_PLACEMENT, so z = +0.78 puts the hips level with the pinned chest.
  const pose: BodyPose = {
    pelvisX: at.pelvisX,
    pelvisY: at.pelvisY + breath * 0.006,
    pelvisZ: at.pelvisZ,
    pelvisPitch: at.pitch,
    pelvisYaw: 0,
    pelvisRoll: at.roll,
    torsoPitch: at.torso, // chest sinks onto the opponent
    torsoYaw: 0,
    torsoRoll: 0,
    torsoTremor: 0,
    headPitch: -0.25, // head up, looking past the far shoulder
    headYaw: 0.35,
    breath,
    // Head-side arm: cross-face, reaching under the neck. Hip-side arm:
    // over the body, elbow blocking the far hip.
    armL: { shoulderPitch: -2.00, shoulderRoll: 0.30, shoulderYaw: 0.10, elbowBend: 1.50, tremor: 0, grip: 1 },
    armR: { shoulderPitch: -1.85, shoulderRoll: 0.35, shoulderYaw: 0.00, elbowBend: 0.75, tremor: 0, grip: 0.8 },
    // Hip-side knee tucked tight against the opponent's hip; head-side leg
    // sprawled back on the toes to drive weight through the chest.
    legL: solveLeg([0.22, -0.72, 0.66], [0.05, -0.93, 0.36]),
    legR: solveLeg([0.12, 0.30, 0.95], [0.04, -0.99, 0.10]),
  };
  // Hands by world target: the head-side arm cross-faces under the neck,
  // the hip-side hand plants on the mat past the far hip.
  const fr = computeBodyFrames(pose, TOP_PLACEMENT);
  // (Sides are fixed by where the body ends up, not re-read while it turns.)
  const headSide: "L" | "R" = "L";
  const hipSide: "L" | "R" = headSide === "L" ? "R" : "L";
  const crossFace = armReach(pose, TOP_PLACEMENT, headSide, [0.14, 0.15, 0.64], 0, 1);
  const hipBlock = armReach(pose, TOP_PLACEMENT, hipSide, SIDE_HIP_HAND, 0, 0.3, SIDE_HIP_ELBOW);
  // Legs by world target too: hip-side knee tucked against the opponent's
  // hip, head-side leg sprawled back on the toes. Offsets ride the pelvis so
  // the shape holds while the body is still arriving.
  const px = fr.pelvisPos[0];
  const pz = fr.pelvisPos[2];
  const tucked = legAim(pose, TOP_PLACEMENT, hipSide, [px + 0.18, KNEE_ON_MAT, pz - 0.26], [px - 0.16, 0.05, pz - 0.28], 0.6);
  const sprawled = legAim(pose, TOP_PLACEMENT, headSide, [px - 0.30, 0.10, pz + 0.17], [px - 0.62, 0.05, pz + 0.20], -0.5);
  const placed: BodyPose = {
    ...pose,
    armL: headSide === "L" ? crossFace : hipBlock,
    armR: headSide === "L" ? hipBlock : crossFace,
    legL: headSide === "L" ? sprawled : tucked,
    legR: headSide === "L" ? tucked : sprawled,
  };
  // On the way down the legs can be too long for the hips' height.
  const sunk = 0.04 - lowestJointY(placed, TOP_PLACEMENT);
  return sunk > 0 ? { ...placed, pelvisY: placed.pelvisY + sunk } : placed;
}

// Reach assist. A supine guard player cannot reach the collar of an upright
// opponent — arms are too short. What really happens: they crunch up toward
// the grip, and once it is *held* it drags the opponent's chest down. One
// solve measures how far the anchors are out of reach; a second solve adds
// the crunch (any engaged hand) and the fold (gripped hands only).
const CLOSED_GUARD_CLOSENESS = 0.15;
const HIP_BUMP_TILT = -0.5;
const ARM_REACH = (RIG_DIMS.upperArm + RIG_DIMS.foreArm) * 0.97;

function reachShortfall(bottomIn: BottomPoseInput, poses: ScenePoses): { reach: number; pull: number } {
  const bF = computeBodyFrames(poses.bottom, BOTTOM_PLACEMENT);
  const tF = computeBodyFrames(poses.top, TOP_PLACEMENT);
  let reach = 0;
  let pull = 0;
  for (const [hand, shoulder] of [
    [bottomIn.leftHand, bF.shoulderL],
    [bottomIn.rightHand, bF.shoulderR],
  ] as const) {
    if (!ikEngaged(hand.state) || hand.target === null) continue;
    const anchor = gripZoneAnchor(hand.target, tF);
    if (anchor === null) continue;
    const short = Math.max(0, v3len(v3sub(anchor, shoulder)) - ARM_REACH);
    reach = Math.max(reach, short);
    if (hand.state === "GRIPPED") pull = Math.max(pull, short);
  }
  return { reach, pull };
}

export function computeScenePoses(
  bottomIn: BottomPoseInput,
  topIn: TopPoseInput,
): ScenePoses {
  const first = solveScenePoses(bottomIn, topIn, 0, 0);
  if (bottomIn.guard === "SIDE_CONTROL") return first;
  const a = reachShortfall(bottomIn, first);
  if (a.reach < 0.01) return first;
  // Held grips pull the opponent down first; whatever is still out of reach
  // after that is closed by the guard player crunching up.
  const fold = Math.min(0.55, a.pull * 1.6);
  const folded = fold > 0 ? solveScenePoses(bottomIn, topIn, 0, fold) : first;
  const b = fold > 0 ? reachShortfall(bottomIn, folded) : a;
  if (b.reach < 0.01) return folded;
  // The crunch itself drops the hips (see solveScenePoses), so one estimate
  // undershoots — refine once against what is still out of reach.
  const c1 = Math.min(0.90, b.reach * 1.8);
  const crunched = solveScenePoses(bottomIn, topIn, c1, fold);
  const c = reachShortfall(bottomIn, crunched);
  if (c.reach < 0.01 || c1 >= 0.90) return crunched;
  return solveScenePoses(bottomIn, topIn, Math.min(0.90, c1 + c.reach * 2.5), fold);
}

// Legs of a locked closed guard, solved to the opponent's waist (world space).
const LOCK_WAIST_Y = 0.03;   // up the opponent's trunk from the pelvis
const LOCK_BEHIND = 0.15;    // trunk half-depth + ankle half-thickness, pressed in
const LOCK_APART = 0.045;    // each ankle this far short of the midline: heels side by side
function lockedLegsAround(b0: BodyPose, top: BodyFrames): { legL: LegPose; legR: LegPose } {
  const waist = v3add(top.pelvisPos, m3MulV(top.pelvisRot, [0, LOCK_WAIST_Y, 0]));
  const solve = (side: "L" | "R", sx: number): LegPose => {
    const ankle = v3add(waist, m3MulV(top.pelvisRot, [sx * LOCK_APART, 0.005, -LOCK_BEHIND]));
    const hint = v3add(waist, m3MulV(top.pelvisRot, [sx * 0.60, 0.275, 0.10]));
    return legReach(b0, BOTTOM_PLACEMENT, side, ankle, hint, 0.55);
  };
  // The supine rig is turned half round: its L side is on world +x.
  return { legL: solve("L", 1), legR: solve("R", -1) };
}

// An opened closed guard frames on the opponent's hips where the hips actually
// are: the sole on the front of the hip bone, the knee flared out and up. (The
// canned unlocked directions are right for a centred pair only; once the guard
// player's hips have moved off to one side they run a thigh through the
// kneeling opponent's leg.)
const FRAME_HIP_X = 0.10;    // each foot this far out from the opponent's midline
const FRAME_HIP_FRONT = 0.16; // trunk half-depth + foot half-thickness
function framedLegOn(b0: BodyPose, top: BodyFrames, side: "L" | "R", sx: number): LegPose {
  const ankle = v3add(top.pelvisPos, m3MulV(top.pelvisRot, [sx * FRAME_HIP_X, 0.02, FRAME_HIP_FRONT]));
  const hint: V3 = [b0.pelvisX + sx * 0.45, 1.20, b0.pelvisZ + 0.05];
  return legReach(b0, BOTTOM_PLACEMENT, side, ankle, hint, -0.35);
}

function solveScenePoses(
  bottomIn: BottomPoseInput,
  topIn: TopPoseInput,
  crunch: number,
  fold: number,
): ScenePoses {
  // Side control is a settled hold — bypass the grip/IK coupling and place
  // both bodies in the canned tableau.
  if (bottomIn.guard === "SIDE_CONTROL") {
    return {
      bottom: computeSideControlBottomPose(bottomIn.nowMs),
      top: computeSideControlTopPose(topIn.nowMs),
    };
  }

  const bBase = computeBottomPose(bottomIn);
  const tBase = computeTopPose(topIn);
  // Crunching up takes the weight off the shoulders, so the hips come down
  // to the mat to carry it — the body never hangs clear of the mat.
  const b0: BodyPose = crunch === 0 ? bBase : {
    ...bBase,
    torsoPitch: bBase.torsoPitch + crunch,
    pelvisY: Math.max(0.17, bBase.pelvisY - crunch * 0.28),
  };
  // A held grip folds the chest forward and sinks the hips a little with it.
  // Against an open guard the passer sits back onto the heels, under the
  // shield, rather than kneeling tall.
  const sink = fold * 0.10 + (bottomIn.guard === "OPEN" ? 0.10 : 0);
  // Inside a closed guard the two pelvises are tight: the guard player's hips
  // ride on the kneeling thighs, not half a metre away.
  const close = bottomIn.guard === "CLOSED" ? CLOSED_GUARD_CLOSENESS : 0;
  const tY = tBase.pelvisY - sink;
  const tKneel: BodyPose = {
    ...tBase,
    torsoPitch: tBase.torsoPitch + fold,
    pelvisY: tY,
    pelvisZ: tBase.pelvisZ + close + fold * 0.12,
    ...topLegs(topIn, tY),
  };
  // Driving a pass through a closed guard, the passer has come up beside the
  // guard player's hip: the trailing knee tucks in under their own hips (not
  // under the body they are passing), and the guard player's legs are being
  // thrown to the far side.
  const passT = bottomIn.guard === "CLOSED" && topIn.passElapsedMs !== null ? clamp01(topIn.passElapsedMs / 400) : 0;
  const passDir = topIn.weightLateral >= 0 ? 1 : -1;
  const passIn: "L" | "R" = passDir > 0 ? "L" : "R";
  const t0: BodyPose = passT === 0 ? tKneel : {
    ...tKneel,
    [legKey(passIn)]: lerpLeg(tKneel[legKey(passIn)],
      legAim(tKneel, TOP_PLACEMENT, passIn,
        [tKneel.pelvisX + passDir * 0.10, KNEE_ON_MAT, tKneel.pelvisZ + TOP_PLACEMENT.origin[2] - 0.06],
        [tKneel.pelvisX + passDir * 0.10, 0.04, tKneel.pelvisZ + TOP_PLACEMENT.origin[2] - 0.42], 0.6), passT),
  };

  // 1. Defender hands plant on the attacker's torso-level anchors. (Cut
  //    chops and extracted arms already replaced the canned pose in
  //    computeTopPose and must keep priority over IK.)
  const tFrames0 = computeBodyFrames(t0, TOP_PLACEMENT);
  // 0. A locked closed guard wraps the waist where the waist actually is:
  //    the canned leg directions are right for an upright, centred opponent
  //    only, and run the shins through a trunk that has been pulled down or
  //    off to one side. Knees out round the flanks, heels side by side
  //    just behind the small of the back.
  const wrap =
    bottomIn.guard === "CLOSED" && !bottomIn.windowOpen &&
    bottomIn.leftFootState === "LOCKED" && bottomIn.rightFootState === "LOCKED";
  const bWrapped: BodyPose = wrap ? { ...b0, ...lockedLegsAround(b0, tFrames0) } : b0;
  // (A window entry that reshapes a leg keeps its own shape.)
  const entryLegs: WindowEntry =
    bottomIn.windowOpen && bottomIn.windowTechnique != null ? windowEntry(bottomIn.windowTechnique) : {};
  const frames = (state: string, taken: LegPose | undefined): boolean =>
    bottomIn.guard === "CLOSED" && state === "UNLOCKED" && taken === undefined;
  // Scissor entry: one shin across the belly (knee out past the far flank,
  // foot hooked on the near hip), the other leg laid along the mat outside
  // the knee it is about to chop.
  const scissor = bottomIn.guard === "CLOSED" && bottomIn.windowOpen && bottomIn.windowTechnique === "SCISSOR_SWEEP";
  // Omoplata entry: the hips have turned out; the near leg swings up outside
  // the trapped shoulder (foot beside it, knee flared), the other foot frames
  // on the hip.
  const omoplata = bottomIn.guard === "CLOSED" && bottomIn.windowOpen && bottomIn.windowTechnique === "OMOPLATA";
  const tp = tFrames0.pelvisPos;
  // (The legs go first — they are out of the way before the passer arrives.)
  const throwT = clamp01(passT * 2);
  const thrown = (b: BodyPose): BodyPose => passT === 0 ? b : {
    ...b,
    [legKey(passDir > 0 ? "R" : "L")]: lerpLeg(b[legKey(passDir > 0 ? "R" : "L")],
      legAim(b, BOTTOM_PLACEMENT, passDir > 0 ? "R" : "L", [-passDir * 0.40, 0.22, -0.28], [-passDir * 0.55, 0.06, -0.58]), throwT),
    [legKey(passDir > 0 ? "L" : "R")]: lerpLeg(b[legKey(passDir > 0 ? "L" : "R")],
      legAim(b, BOTTOM_PLACEMENT, passDir > 0 ? "L" : "R", [-passDir * 0.18, 0.30, -0.30], [-passDir * 0.36, 0.08, -0.60]), throwT),
  };
  const bLegs: BodyPose = scissor ? {
    ...b0,
    legR: legReach(b0, BOTTOM_PLACEMENT, "R", v3add(tp, [0.17, 0.05, 0.18]), v3add(tp, [-0.34, 0.16, 0.22]), -0.1),
    legL: legReach(b0, BOTTOM_PLACEMENT, "L", [tFrames0.kneeR[0] + 0.17, 0.06, tFrames0.kneeR[2] - 0.34], [tFrames0.kneeR[0] + 0.60, 0.10, tFrames0.kneeR[2] + 0.10], 0.3),
  } : omoplata ? {
    ...b0,
    legL: legReach(b0, BOTTOM_PLACEMENT, "L", v3add(tFrames0.shoulderR, [0.13, 0.06, -0.02]), [b0.pelvisX + 0.70, 0.60, b0.pelvisZ + 0.10], 0.3),
    legR: framedLegOn(b0, tFrames0, "R", -1),
  } : {
    ...bWrapped,
    ...(frames(bottomIn.leftFootState, entryLegs.legL) ? { legL: framedLegOn(b0, tFrames0, "L", 1) } : {}),
    ...(frames(bottomIn.rightFootState, entryLegs.legR) ? { legR: framedLegOn(b0, tFrames0, "R", -1) } : {}),
  };
  const b1 = thrown(bLegs);
  const bFrames0 = computeBodyFrames(b1, BOTTOM_PLACEMENT);

  const topArmL =
    topIn.cutElapsedLMs !== null || topIn.armExtractedL
      ? t0.armL
      : ikArm(topIn.leftHand, t0.armL, "base", bFrames0, tFrames0, "L");
  const topArmR =
    topIn.cutElapsedRMs !== null || topIn.armExtractedR
      ? t0.armR
      : ikArm(topIn.rightHand, t0.armR, "base", bFrames0, tFrames0, "R");

  // Balance post: plant the recovering hand flat on the mat (y≈0) out to
  // the side, instead of leaving it on the canned reaching-out angle.
  const post = balancePost(topIn);
  let topArmLPosted = topArmL;
  let topArmRPosted = topArmR;
  if (post !== null) {
    const sideSign = post.side === "L" ? -1 : 1;
    const shoulder = post.side === "L" ? tFrames0.shoulderL : tFrames0.shoulderR;
    const matPoint: V3 = [shoulder[0] + sideSign * 0.18, 0.04, shoulder[2] + 0.06];
    const planted = solveArmIK(matPoint, shoulder, tFrames0.torsoRot, sideSign, 0.2, 0.0);
    if (post.side === "L") topArmLPosted = lerpArm(topArmL, planted, post.t);
    else topArmRPosted = lerpArm(topArmR, planted, post.t);
  }
  const topMid: BodyPose = { ...t0, armL: topArmLPosted, armR: topArmRPosted };

  // 2. Attacker hands plant on the *final* defender frame, so sleeve/wrist
  //    grips track the defender's actual hands.
  const tFrames = computeBodyFrames(topMid, TOP_PLACEMENT);
  const bottomArmL = ikArm(bottomIn.leftHand, b0.armL, "grip", tFrames, bFrames0, "L");
  const bottomArmR = ikArm(bottomIn.rightHand, b0.armR, "grip", tFrames, bFrames0, "R");
  const bottomMid: BodyPose = { ...b1, armL: bottomArmL, armR: bottomArmR };

  // 3. Grip coupling: a held sleeve/wrist drags the *defender's* arm along —
  //    their wrist is re-solved onto the gripping hand, so the pull reads on
  //    both bodies and the two hands visibly stay connected.
  const bFrames = computeBodyFrames(bottomMid, BOTTOM_PLACEMENT);
  const grippedSide = (zoneSide: "L" | "R"): V3 | null => {
    for (const [hand, pos] of [
      [bottomIn.leftHand, bFrames.handL],
      [bottomIn.rightHand, bFrames.handR],
    ] as const) {
      if (
        hand.state === "GRIPPED" &&
        (hand.target === `SLEEVE_${zoneSide}` || hand.target === `WRIST_${zoneSide}`)
      ) {
        return pos;
      }
    }
    return null;
  };
  const dragArm = (
    side: "L" | "R",
    current: ArmPose,
    blocked: boolean,
  ): ArmPose => {
    if (blocked) return current;
    const grabPoint = grippedSide(side);
    if (grabPoint === null) return current;
    const shoulder = side === "L" ? tFrames.shoulderL : tFrames.shoulderR;
    const dragged = solveArmIK(
      grabPoint,
      shoulder,
      tFrames.torsoRot,
      side === "L" ? -1 : 1,
      Math.max(current.tremor, 0.3), // fighting the grip
      0.15, // hand pried open by the grip
    );
    return dragged;
  };
  // A posting hand is committed to the mat — never re-purpose it as a drag.
  const topArmLFinal = dragArm(
    "L",
    topArmLPosted,
    topIn.cutElapsedLMs !== null || topIn.armExtractedL || post?.side === "L",
  );
  const topArmRFinal = dragArm(
    "R",
    topArmRPosted,
    topIn.cutElapsedRMs !== null || topIn.armExtractedR || post?.side === "R",
  );
  const topDragged: BodyPose = { ...topMid, armL: topArmLFinal, armR: topArmRFinal };

  // 4. Heads track the opponent.
  const bGaze = lookAt(bottomMid, bFrames, tFrames.headPos);
  const tGaze = lookAt(topDragged, tFrames, bFrames.headPos);

  const bottom: BodyPose = {
    ...bottomMid,
    headPitch: bGaze.pitch,
    headYaw: bGaze.yaw,
  };
  const top: BodyPose = {
    ...topDragged,
    headPitch: tGaze.pitch,
    headYaw: tGaze.yaw,
  };
  return { bottom, top };
}
