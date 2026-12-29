// Stick-figure contact sheet for a staged position generator — the quick way
// to author one without a browser. One column per stage, three orthographic
// views per column: side (z across, y up), top-down (x across, z up the
// page), front (x across, y up). Bottom player red, top player blue; each
// body's left limbs are drawn darker. The grey line is the mat.
//
//   npx vite-node tools/seq_sheet.ts <out.png> <generator> <stage> [stage ...]
//   npx vite-node tools/seq_sheet.ts out.png computeTurtlePoses 0 0.5 1
//   npx vite-node tools/seq_sheet.ts out.png stand 0.72,1,1 0.62,1,1,1
//
// A stage may be "a,b" for generators with two stage parameters.
import * as fs from "node:fs";
import { PNG } from "pngjs";
import * as pose from "../src/scene/pose.js";
import {
  computeBodyFrames, legDirections, RIG_DIMS, BOTTOM_PLACEMENT, TOP_PLACEMENT,
  type BodyPose, type RigPlacement, type ScenePoses,
} from "../src/scene/pose.js";

type V3 = readonly [number, number, number];
const mulV = (m: readonly number[], v: V3): V3 => [
  m[0]! * v[0] + m[1]! * v[1] + m[2]! * v[2],
  m[3]! * v[0] + m[4]! * v[1] + m[5]! * v[2],
  m[6]! * v[0] + m[7]! * v[1] + m[8]! * v[2],
];
const add = (a: V3, b: V3): V3 => [a[0] + b[0], a[1] + b[1], a[2] + b[2]];
const sub = (a: V3, b: V3): V3 => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
const scale = (a: V3, s: number): V3 => [a[0] * s, a[1] * s, a[2] * s];

type Seg = { a: V3; b: V3; left: boolean; thick: number };

function segments(p: BodyPose, place: RigPlacement): { segs: Seg[]; head: V3 } {
  const fr = computeBodyFrames(p, place);
  const segs: Seg[] = [];
  const neck = scale(add(fr.shoulderL, fr.shoulderR), 0.5);
  segs.push({ a: fr.pelvisPos, b: neck, left: false, thick: 3 });
  segs.push({ a: fr.shoulderL, b: fr.shoulderR, left: false, thick: 2 });
  segs.push({ a: neck, b: fr.headPos, left: false, thick: 2 });
  for (const s of ["L", "R"] as const) {
    const sx = s === "L" ? -1 : 1;
    const left = s === "L";
    const sh = left ? fr.shoulderL : fr.shoulderR;
    const hand = left ? fr.handL : fr.handR;
    const elbow = add(sh, scale(sub(left ? fr.bicepL : fr.bicepR, sh), 2));
    segs.push({ a: sh, b: elbow, left, thick: 2 }, { a: elbow, b: hand, left, thick: 2 });
    const d = legDirections(left ? p.legL : p.legR);
    const mir = (v: V3): V3 => [v[0] * sx, v[1], v[2]];
    const hip = add(fr.pelvisPos, mulV(fr.pelvisRot, [sx * RIG_DIMS.hipX, RIG_DIMS.hipY, 0]));
    const knee = add(hip, scale(mulV(fr.pelvisRot, mir(d.thigh)), RIG_DIMS.thigh));
    const ankle = add(knee, scale(mulV(fr.pelvisRot, mir(d.shin)), RIG_DIMS.shin));
    segs.push({ a: fr.pelvisPos, b: hip, left, thick: 2 }, { a: hip, b: knee, left, thick: 3 }, { a: knee, b: ankle, left, thick: 3 });
  }
  return { segs, head: fr.headPos };
}

const CELL = 300;
const PX = 150; // pixels per metre
const VIEWS: ReadonlyArray<{ name: string; proj: (v: V3) => [number, number] }> = [
  { name: "side", proj: (v) => [v[2], v[1]] },
  { name: "top", proj: (v) => [v[0], v[2] - 0.7] },
  { name: "front", proj: (v) => [v[0], v[1]] },
];

const [out, genName, ...stageArgs] = process.argv.slice(2);
if (!out || !genName || stageArgs.length === 0) throw new Error("usage: seq_sheet.ts <out.png> <generator> <stage> [stage ...]");
// "stand" is the free standing pose: a stage is "gap,sleeve,collar,low,frame"
// (white's and blue's sides alike; a 6th..9th value sets blue's separately).
const standGen = (t: number, gap = 0.72, sleeve = 0, collar = 0, low = 0, frame = 0, s2 = sleeve, c2 = collar, l2 = low, f2 = frame): ScenePoses =>
  pose.computeStandingPoses(t, gap, { sleeve, collar, stride: 0, walk: 0, low, frame }, { sleeve: s2, collar: c2, stride: 0, walk: 0, low: l2, frame: f2 });
// "finish:KIND" is a finish tableau: a stage is its `phase`.
const finishGen = (t: number, phase = 1): ScenePoses =>
  pose.computeFinishPoses(genName.slice(7) as pose.FinishKind, t, { phase });
const gen = genName === "stand" ? standGen
  : genName.startsWith("finish:") ? finishGen
  : (pose as unknown as Record<string, (t: number, ...s: number[]) => ScenePoses>)[genName];
if (typeof gen !== "function") throw new Error(`no generator ${genName} in pose.ts`);

const png = new PNG({ width: CELL * stageArgs.length, height: CELL * VIEWS.length });
png.data.fill(40);
for (let i = 3; i < png.data.length; i += 4) png.data[i] = 255;

function dot(x: number, y: number, r: number, c: readonly [number, number, number]): void {
  for (let dy = -r; dy <= r; dy++) for (let dx = -r; dx <= r; dx++) {
    if (dx * dx + dy * dy > r * r) continue;
    const px = Math.round(x + dx), py = Math.round(y + dy);
    if (px < 0 || py < 0 || px >= png.width || py >= png.height) continue;
    const i = (py * png.width + px) * 4;
    png.data[i] = c[0]; png.data[i + 1] = c[1]; png.data[i + 2] = c[2];
  }
}
function line(x0: number, y0: number, x1: number, y1: number, r: number, c: readonly [number, number, number]): void {
  const n = Math.max(1, Math.ceil(Math.hypot(x1 - x0, y1 - y0)));
  for (let i = 0; i <= n; i++) dot(x0 + ((x1 - x0) * i) / n, y0 + ((y1 - y0) * i) / n, r, c);
}

stageArgs.forEach((arg, col) => {
  const stage = arg.split(",").map(Number);
  const sc = gen(2000, ...stage);
  const bodies = [
    { ...segments(sc.bottom, BOTTOM_PLACEMENT), bright: [235, 110, 100] as const, dark: [150, 60, 55] as const },
    { ...segments(sc.top, TOP_PLACEMENT), bright: [110, 150, 240] as const, dark: [55, 80, 160] as const },
  ];
  VIEWS.forEach((view, row) => {
    const ox = col * CELL + CELL / 2;
    const oy = row * CELL + (view.name === "top" ? CELL / 2 : CELL - 40);
    const to = (v: V3): [number, number] => {
      const [h, u] = view.proj(v);
      return [ox + (view.name === "side" ? -h + 0.2 : h) * PX, oy - u * PX];
    };
    if (view.name !== "top") line(col * CELL + 4, oy, (col + 1) * CELL - 4, oy, 0, [110, 110, 110]);
    line(col * CELL, row * CELL, col * CELL, (row + 1) * CELL, 0, [70, 70, 70]);
    for (const b of bodies) {
      for (const s of b.segs) {
        const [x0, y0] = to(s.a), [x1, y1] = to(s.b);
        line(x0, y0, x1, y1, s.thick - 1, s.left ? b.dark : b.bright);
      }
      const [hx, hy] = to(b.head);
      dot(hx, hy, 9, b.bright);
    }
  });
});
fs.writeFileSync(out, PNG.sync.write(png));
console.log(`wrote ${out}`);
