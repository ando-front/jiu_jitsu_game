// Dumps reference poses from the TypeScript implementation so the C# port
// (BJJPose.cs) can be checked number-for-number in an EditMode test.
//
//   npx vite-node tools/pose_golden.ts
//
// Writes ../unity/Assets/BJJSimulator/Tests/EditMode/Golden/pose_golden.json:
//   { fields: [...34 names],
//     scenes: [{id, tMs, input|finish|generator, bottom:[...], top:[...]}],
//     sequences: [{id, tMs, bottom:[...], top:[...]}] }
// Values are rounded to 1e-5. Limb angles may differ from a correct port by
// a multiple of 2π (atan2 branch) — compare those modulo 2π.
import * as fs from "node:fs";
import * as path from "node:path";
import type { BodyPose } from "../src/scene/pose.js";
import { computeLabPoses, LAB_SCENES } from "../src/lab/scenes.js";
import { sampleSequence, sequenceDurationMs, SEQUENCES } from "../src/scene/sequences.js";

const FIELDS = [
  "pelvisX", "pelvisY", "pelvisZ", "pelvisPitch", "pelvisYaw", "pelvisRoll",
  "torsoPitch", "torsoYaw", "torsoRoll", "torsoTremor", "headPitch", "headYaw", "breath",
  "armL.shoulderPitch", "armL.shoulderRoll", "armL.shoulderYaw", "armL.elbowBend", "armL.tremor", "armL.grip",
  "armR.shoulderPitch", "armR.shoulderRoll", "armR.shoulderYaw", "armR.elbowBend", "armR.tremor", "armR.grip",
  "legL.hipPitch", "legL.hipYaw", "legL.hipRoll", "legL.kneeBend", "legL.ankle",
  "legR.hipPitch", "legR.hipYaw", "legR.hipRoll", "legR.kneeBend", "legR.ankle",
] as const;

function flat(p: BodyPose): number[] {
  const rec = p as unknown as Record<string, unknown>;
  return FIELDS.map((f) => {
    const [a, b] = f.split(".");
    const v = b === undefined ? rec[a!] : (rec[a!] as Record<string, unknown>)[b];
    const n = typeof v === "number" ? v : f.endsWith("grip") ? 0.25 : 0;
    return Math.round(n * 1e5) / 1e5;
  });
}

const scenes = LAB_SCENES.flatMap((s) =>
  [0, 700].map((tMs) => {
    const p = computeLabPoses(s, tMs);
    // How the scene is produced, so the C# side can rebuild the same inputs:
    // pose inputs (partial; defaults in lab/scenes.ts), a finish kind, or a
    // named generator.
    const source = s.poses !== undefined
      ? { generator: s.id }
      : s.finish !== undefined
        ? { finish: s.finish }
        : { input: { bottom: s.bottom ?? {}, top: s.top ?? {} } };
    return { id: s.id, tMs, ...source, bottom: flat(p.bottom), top: flat(p.top) };
  }));
const SAMPLES = 12;
const sequences = SEQUENCES.flatMap((q) => {
  const total = sequenceDurationMs(q);
  return Array.from({ length: SAMPLES }, (_, k) => {
    const tMs = Math.round((total * k) / (SAMPLES - 1));
    const p = sampleSequence(q, tMs, tMs).poses;
    return { id: q.id, tMs, bottom: flat(p.bottom), top: flat(p.top) };
  });
});

const out = path.resolve(import.meta.dirname, "../../unity/Assets/BJJSimulator/Tests/EditMode/Golden/pose_golden.json");
fs.mkdirSync(path.dirname(out), { recursive: true });
fs.writeFileSync(out, JSON.stringify({ fields: FIELDS, scenes, sequences }) + "\n");
console.log(`wrote ${scenes.length} scene samples and ${sequences.length} sequence samples to ${out}`);
