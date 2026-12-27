// PURE — per-joint corrections layered on top of a procedurally computed
// BodyPose. The Pose Lab (lab.html) lets a practitioner nudge joints on a
// scene and exports these offsets; they are plain numbers keyed by joint
// path, so they diff cleanly and port 1:1 to the C# BodyPose.

import type { ArmPose, BodyPose, LegPose } from "../scene/pose.js";

export type OffsetUnit = "m" | "rad" | "unit";
export type OffsetField = Readonly<{
  key: string;       // "pelvisY" or "armL.elbowBend"
  group: string;     // UI grouping id
  label: string;
  unit: OffsetUnit;
  range: number;     // slider spans ±range
}>;

const BODY_FIELDS: readonly OffsetField[] = [
  { key: "pelvisX", group: "pelvis", label: "腰 左右", unit: "m", range: 0.5 },
  { key: "pelvisY", group: "pelvis", label: "腰 高さ", unit: "m", range: 0.5 },
  { key: "pelvisZ", group: "pelvis", label: "腰 前後", unit: "m", range: 0.6 },
  { key: "pelvisPitch", group: "pelvis", label: "腰 前後傾き", unit: "rad", range: 1.6 },
  { key: "pelvisYaw", group: "pelvis", label: "腰 向き", unit: "rad", range: 1.6 },
  { key: "pelvisRoll", group: "pelvis", label: "腰 左右傾き", unit: "rad", range: 1.6 },
  { key: "torsoPitch", group: "torso", label: "上体 前屈/反り", unit: "rad", range: 1.4 },
  { key: "torsoYaw", group: "torso", label: "上体 ひねり", unit: "rad", range: 1.2 },
  { key: "torsoRoll", group: "torso", label: "上体 側屈", unit: "rad", range: 1.0 },
  { key: "headPitch", group: "torso", label: "頭 うなずき", unit: "rad", range: 1.0 },
  { key: "headYaw", group: "torso", label: "頭 左右", unit: "rad", range: 1.2 },
];

function armFields(side: "L" | "R"): OffsetField[] {
  const g = `arm${side}`;
  const n = side === "L" ? "左腕" : "右腕";
  return [
    { key: `${g}.shoulderPitch`, group: g, label: `${n} 肩 前後`, unit: "rad", range: 2.0 },
    { key: `${g}.shoulderRoll`, group: g, label: `${n} 肩 開き`, unit: "rad", range: 1.6 },
    { key: `${g}.shoulderYaw`, group: g, label: `${n} 肩 ひねり`, unit: "rad", range: 1.6 },
    { key: `${g}.elbowBend`, group: g, label: `${n} 肘 曲げ`, unit: "rad", range: 2.2 },
    { key: `${g}.grip`, group: g, label: `${n} 握り`, unit: "unit", range: 1.0 },
  ];
}

function legFields(side: "L" | "R"): OffsetField[] {
  const g = `leg${side}`;
  const n = side === "L" ? "左脚" : "右脚";
  return [
    { key: `${g}.hipPitch`, group: g, label: `${n} 股関節 前後`, unit: "rad", range: 2.0 },
    { key: `${g}.hipYaw`, group: g, label: `${n} 股関節 ひねり`, unit: "rad", range: 1.6 },
    { key: `${g}.hipRoll`, group: g, label: `${n} 股関節 開き`, unit: "rad", range: 1.6 },
    { key: `${g}.kneeBend`, group: g, label: `${n} 膝 曲げ`, unit: "rad", range: 2.4 },
    { key: `${g}.ankle`, group: g, label: `${n} 足首`, unit: "rad", range: 1.0 },
  ];
}

export const OFFSET_FIELDS: readonly OffsetField[] = Object.freeze([
  ...BODY_FIELDS,
  ...armFields("L"), ...armFields("R"),
  ...legFields("L"), ...legFields("R"),
]);

export const OFFSET_GROUPS: ReadonlyArray<Readonly<{ id: string; label: string }>> = Object.freeze([
  { id: "pelvis", label: "腰" },
  { id: "torso", label: "上体・頭" },
  { id: "armL", label: "左腕" },
  { id: "armR", label: "右腕" },
  { id: "legL", label: "左脚" },
  { id: "legR", label: "右脚" },
]);

export type PoseOffsets = Readonly<Record<string, number>>;

const VALID_KEYS: ReadonlySet<string> = new Set(OFFSET_FIELDS.map((f) => f.key));

// Drops unknown keys, non-finite values and zeros — what comes back from
// storage or a pasted export is untrusted.
export function sanitizeOffsets(raw: unknown): Record<string, number> {
  const out: Record<string, number> = {};
  if (raw === null || typeof raw !== "object") return out;
  for (const [k, v] of Object.entries(raw as Record<string, unknown>)) {
    if (!VALID_KEYS.has(k) || typeof v !== "number" || !Number.isFinite(v) || v === 0) continue;
    out[k] = Math.max(-4, Math.min(4, v));
  }
  return out;
}

function part(offsets: PoseOffsets, prefix: string, name: string): number {
  return offsets[`${prefix}.${name}`] ?? 0;
}

function offsetArm(arm: ArmPose, offsets: PoseOffsets, prefix: string): ArmPose {
  const gripDelta = part(offsets, prefix, "grip");
  const base: ArmPose = {
    ...arm,
    shoulderPitch: arm.shoulderPitch + part(offsets, prefix, "shoulderPitch"),
    shoulderRoll: arm.shoulderRoll + part(offsets, prefix, "shoulderRoll"),
    shoulderYaw: arm.shoulderYaw + part(offsets, prefix, "shoulderYaw"),
    elbowBend: Math.max(0, arm.elbowBend + part(offsets, prefix, "elbowBend")),
  };
  if (gripDelta === 0) return base;
  return { ...base, grip: Math.max(0, Math.min(1, (arm.grip ?? 0.25) + gripDelta)) };
}

function offsetLeg(leg: LegPose, offsets: PoseOffsets, prefix: string): LegPose {
  const ankleDelta = part(offsets, prefix, "ankle");
  const base: LegPose = {
    ...leg,
    hipPitch: leg.hipPitch + part(offsets, prefix, "hipPitch"),
    hipYaw: leg.hipYaw + part(offsets, prefix, "hipYaw"),
    hipRoll: leg.hipRoll + part(offsets, prefix, "hipRoll"),
    kneeBend: Math.max(0, leg.kneeBend + part(offsets, prefix, "kneeBend")),
  };
  if (ankleDelta === 0) return base;
  return { ...base, ankle: (leg.ankle ?? 0) + ankleDelta };
}

export function applyPoseOffsets(pose: BodyPose, offsets: PoseOffsets): BodyPose {
  const o = (k: string): number => offsets[k] ?? 0;
  return {
    ...pose,
    pelvisX: pose.pelvisX + o("pelvisX"),
    pelvisY: pose.pelvisY + o("pelvisY"),
    pelvisZ: pose.pelvisZ + o("pelvisZ"),
    pelvisPitch: pose.pelvisPitch + o("pelvisPitch"),
    pelvisYaw: pose.pelvisYaw + o("pelvisYaw"),
    pelvisRoll: pose.pelvisRoll + o("pelvisRoll"),
    torsoPitch: pose.torsoPitch + o("torsoPitch"),
    torsoYaw: pose.torsoYaw + o("torsoYaw"),
    torsoRoll: pose.torsoRoll + o("torsoRoll"),
    headPitch: pose.headPitch + o("headPitch"),
    headYaw: pose.headYaw + o("headYaw"),
    armL: offsetArm(pose.armL, offsets, "armL"),
    armR: offsetArm(pose.armR, offsets, "armR"),
    legL: offsetLeg(pose.legL, offsets, "legL"),
    legR: offsetLeg(pose.legR, offsets, "legR"),
  };
}
