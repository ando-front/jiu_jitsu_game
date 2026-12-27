// Prints world-space joint positions for Pose Lab scenes — the numeric
// companion to tools/lab_shots.mjs. Use it to check contacts and ground
// clearance (is the knee on the mat? is the shin on the chest?) instead of
// judging them from a perspective render.
//
//   npx vite-node tools/pose_probe.ts [sceneId ...]
import { computeBodyFrames, legDirections, RIG_DIMS, BOTTOM_PLACEMENT, TOP_PLACEMENT, type BodyPose, type LegPose, type RigPlacement } from "../src/scene/pose.js";
import { computeLabPoses, LAB_SCENES } from "../src/lab/scenes.js";

type V3 = readonly [number, number, number];
const mulV = (m: readonly number[], v: V3): V3 => [
  m[0]! * v[0] + m[1]! * v[1] + m[2]! * v[2],
  m[3]! * v[0] + m[4]! * v[1] + m[5]! * v[2],
  m[6]! * v[0] + m[7]! * v[1] + m[8]! * v[2],
];
const add = (a: V3, b: V3): V3 => [a[0] + b[0], a[1] + b[1], a[2] + b[2]];
const scale = (a: V3, s: number): V3 => [a[0] * s, a[1] * s, a[2] * s];
const f = (v: V3): string => v.map((n) => n.toFixed(2).padStart(6)).join(" ");

function legPoints(pose: BodyPose, place: RigPlacement, side: "L" | "R"): { hip: V3; knee: V3; ankle: V3 } {
  const fr = computeBodyFrames(pose, place);
  const sx = side === "L" ? -1 : 1;
  const leg: LegPose = side === "L" ? pose.legL : pose.legR;
  const d = legDirections(leg);
  const mir = (v: V3): V3 => [v[0] * sx, v[1], v[2]];
  const hip = add(fr.pelvisPos, mulV(fr.pelvisRot, [sx * RIG_DIMS.hipX, RIG_DIMS.hipY, 0]));
  const knee = add(hip, scale(mulV(fr.pelvisRot, mir(d.thigh)), RIG_DIMS.thigh));
  const ankle = add(knee, scale(mulV(fr.pelvisRot, mir(d.shin)), RIG_DIMS.shin));
  return { hip, knee, ankle };
}

function dump(name: string, pose: BodyPose, place: RigPlacement): void {
  const fr = computeBodyFrames(pose, place);
  console.log(`  ${name}  (x right, y up, z toward the bottom player's head)`);
  console.log(`    pelvis ${f(fr.pelvisPos)}   head ${f(fr.headPos)}`);
  console.log(`    shoulderL ${f(fr.shoulderL)}   shoulderR ${f(fr.shoulderR)}`);
  console.log(`    handL ${f(fr.handL)}   handR ${f(fr.handR)}`);
  for (const s of ["L", "R"] as const) {
    const p = legPoints(pose, place, s);
    console.log(`    leg${s} hip ${f(p.hip)}  knee ${f(p.knee)}  ankle ${f(p.ankle)}   (frames knee ${f(s === "L" ? fr.kneeL : fr.kneeR)})`);
  }
}

const ids = process.argv.slice(2);
for (const sc of LAB_SCENES) {
  if (ids.length > 0 && !ids.includes(sc.id)) continue;
  const p = computeLabPoses(sc, 2000);
  console.log(`${sc.id} — ${sc.label}`);
  dump("bottom", p.bottom, BOTTOM_PLACEMENT);
  dump("top", p.top, TOP_PLACEMENT);
}
