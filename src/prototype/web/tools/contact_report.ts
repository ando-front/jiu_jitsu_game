// Contact report: where do the two bodies pass through each other, and which
// gripping hands / hooking feet are not on the opponent?
//
// Each body is approximated by capsules between its joints (same radii as
// the Unity render-side BJJContactResolver). For every scene — the Pose Lab
// scenes, the staged position generators at rest, the standing clinch at the
// gaps the game uses, and every technique sequence sampled through its steps
// and transitions — it reports
//   (a) the deepest inter-body penetration beyond what contact allows, and
//   (b) closed hands (grip >= 0.6) and raised feet that float off the opponent.
//
//   npx vite-node tools/contact_report.ts                 # ranked table
//   npx vite-node tools/contact_report.ts -- stand spider # only names containing these
//   npx vite-node tools/contact_report.ts -- --detail spider_base   # every pair of one scene
//   npx vite-node tools/contact_report.ts -- --json out.json        # for before/after diffs
import * as fs from "node:fs";
import * as pose from "../src/scene/pose.js";
import { type ScenePoses, type StandingSide } from "../src/scene/pose.js";
import { measure, type Result } from "./contact_lib.js";
import { computeLabPoses, LAB_SCENES } from "../src/lab/scenes.js";
import { sampleSequence, SEQUENCES } from "../src/scene/sequences.js";


// ---------------------------------------------------------------------------
// The scenes.

const T0 = 2000;
type Gen = (t: number, ...s: number[]) => ScenePoses;
const G = pose as unknown as Record<string, Gen>;
const results: Result[] = [];
const push = (name: string, main: boolean, sc: ScenePoses): void => { results.push(measure(name, main, sc)); };

// Positions the player sits in for a long time are `main`.
const MAIN_LAB = new Set(["closed_guard_idle", "open_guard_feet_on_hips", "side_control", "standing", "back_control", "mount_top", "mount_bottom", "half_guard", "turtle", "knee_on_belly", "reach_collar", "posture_broken"]);
for (const s of LAB_SCENES) push(`lab:${s.id}`, MAIN_LAB.has(s.id), computeLabPoses(s, T0));

const side = (o: Partial<StandingSide>): StandingSide => ({ sleeve: 0, collar: 0, stride: 0, walk: 0, ...o });
const GRIPS = side({ sleeve: 1, collar: 1 });
const STAND: ReadonlyArray<readonly [string, number, StandingSide, StandingSide]> = [
  ["rest_1.20", 1.2, side({}), side({})],
  ["rest_0.95", 0.95, side({}), side({})],
  ["grips_0.95", 0.95, GRIPS, GRIPS],
  ["grips_0.85", 0.85, GRIPS, GRIPS],
  ["grips_0.72", 0.72, GRIPS, GRIPS],
  ["grips_0.62", 0.62, GRIPS, GRIPS],
  ["rest_0.62", 0.62, side({}), side({})],
  ["low_both_0.85", 0.85, { ...GRIPS, low: 1 }, { ...GRIPS, low: 1 }],
  ["low_both_0.62", 0.62, { ...GRIPS, low: 1 }, { ...GRIPS, low: 1 }],
  ["low_white_0.72", 0.72, { ...GRIPS, low: 1 }, GRIPS],
  ["low_blue_0.72", 0.72, GRIPS, { ...GRIPS, low: 1 }],
  ["frame_white_0.80", 0.80, side({ collar: 1, frame: 1 }), GRIPS],
  ["frame_blue_0.80", 0.80, GRIPS, side({ collar: 1, frame: 1 })],
  ["walk_grips_0.72", 0.72, { ...GRIPS, walk: 1, stride: 1.2 }, { ...GRIPS, walk: 1, stride: 2.4 }],
];
for (const [n, gap, a, b] of STAND) push(`stand:${n}`, true, pose.computeStandingPoses(T0, gap, a, b));

const BASES: ReadonlyArray<readonly [string, string, boolean]> = [
  ["spider_base", "computeSpiderGuardPoses", true],
  ["lasso_base", "computeLassoGuardPoses", true],
  ["dlr_base", "computeDlrGuardPoses", true],
  ["butterfly_base", "computeButterflyGuardPoses", true],
  ["collar_sleeve_base", "computeCollarSleeveGuardPoses", true],
  ["rdlr_base", "computeReverseDlrGuardPoses", true],
  ["half_base", "computeHalfGuardPoses", true],
  ["x_guard_base", "computeXGuardPoses", true],
  ["single_x_base", "computeSingleXPoses", true],
  ["saddle_base", "computeSaddlePoses", true],
  ["back_base", "computeBackControlPoses", true],
  ["mount_base", "computeMountPoses", true],
  ["turtle_base", "computeTurtlePoses", true],
  ["americana_base", "computeAmericanaPoses", false],
  ["armbar_base", "computeArmbarPoses", false],
  ["takedown_base", "computeTakedownPoses", false],
  ["upa_base", "computeUpaPoses", false],
];
for (const [n, g, main] of BASES) push(`base:${n}`, main, G[g]!(T0));
push("base:opp_mount", true, pose.computeOpponentMountPoses(T0, 1));
push("base:knee_on_belly", true, pose.computeKneeOnBellyPoses(T0, 1));

// Sequences: every held step, and four points through each move into it.
for (const q of SEQUENCES) {
  let start = 0;
  q.steps.forEach((s, i) => {
    if (i > 0) for (const f of [0.2, 0.4, 0.6, 0.8]) {
      push(`seq:${q.id}#${i - 1}→${i}@${f}`, false, sampleSequence(q, start + s.moveMs * f, T0).poses);
    }
    push(`seq:${q.id}#${i}`, false, sampleSequence(q, start + s.moveMs + 1, T0).poses);
    start += s.moveMs + s.holdMs;
  });
}

// ---------------------------------------------------------------------------
// Output.

const args = process.argv.slice(2).filter((a) => a !== "--");
const cm = (v: number): string => (v * 100).toFixed(1).padStart(5);
const opt = (flag: string): string | undefined => { const i = args.indexOf(flag); return i >= 0 ? args[i + 1] : undefined; };
const detail = opt("--detail");
const json = opt("--json");
const filters = args.filter((a, i) => !a.startsWith("--") && !(i > 0 && args[i - 1]!.startsWith("--")));
const shown = results.filter((r) => filters.length === 0 || filters.some((f) => r.name.includes(f)));

if (detail !== undefined) {
  for (const r of results.filter((x) => x.name.includes(detail))) {
    console.log(r.name);
    for (const p of r.pairs) console.log(`   ${p.a} × ${p.b}  深さ ${cm(p.depth)} cm  超過 ${cm(p.excess)} cm`);
    for (const h of r.hands) console.log(`   握り浮き ${h.who} → ${h.near} まで ${cm(h.gap)} cm`);
    for (const f of r.feet) console.log(`   足浮き ${f.who} → ${f.near} まで ${cm(f.gap)} cm`);
  }
} else {
  const sum = (r: Result): number => r.pairs.reduce((s, p) => s + Math.max(0, p.excess), 0);
  const pen = shown.filter((r) => r.worst !== null).sort((x, y) => y.worst!.excess - x.worst!.excess);
  console.log(`めり込み（許容を超えた分。★ = 本編で長く映る姿勢）: ${pen.length} / ${shown.length} 件`);
  for (const r of pen) {
    const w = r.worst!;
    console.log(`${r.main ? "★" : " "} ${cm(w.excess)} cm  合計 ${cm(sum(r))}  ${r.name.padEnd(44)} ${w.a} × ${w.b}（深さ ${cm(w.depth).trim()}）`);
  }
  const loose = shown.filter((r) => r.hands.length > 0).sort((x, y) => Math.max(...y.hands.map((h) => h.gap)) - Math.max(...x.hands.map((h) => h.gap)));
  console.log(`\n握った手が相手から浮いている: ${loose.length} 件`);
  for (const r of loose) console.log(`${r.main ? "★" : " "} ${r.name.padEnd(44)} ${r.hands.map((h) => `${h.who}→${h.near} ${cm(h.gap).trim()}cm`).join("  ")}`);
  const hooks = shown.filter((r) => r.feet.length > 0 && r.main);
  console.log(`\n上げた足が相手のそばで浮いている（★のみ）: ${hooks.length} 件`);
  for (const r of hooks) console.log(`★ ${r.name.padEnd(44)} ${r.feet.map((h) => `${h.who}→${h.near} ${cm(h.gap).trim()}cm`).join("  ")}`);
}
if (json !== undefined) {
  const o: Record<string, { excess: number; depth: number; pair: string; sum: number; hands: number; feet: number }> = {};
  for (const r of results) {
    o[r.name] = {
      excess: r.worst ? Math.round(r.worst.excess * 1000) / 10 : 0,
      depth: r.pairs[0] ? Math.round(r.pairs[0].depth * 1000) / 10 : 0,
      pair: r.worst ? `${r.worst.a}×${r.worst.b}` : "",
      sum: Math.round(r.pairs.reduce((s, p) => s + Math.max(0, p.excess), 0) * 1000) / 10,
      hands: r.hands.length ? Math.round(Math.max(...r.hands.map((h) => h.gap)) * 1000) / 10 : 0,
      feet: r.feet.length ? Math.round(Math.max(...r.feet.map((h) => h.gap)) * 1000) / 10 : 0,
    };
  }
  fs.writeFileSync(json, JSON.stringify(o, null, 1));
}
