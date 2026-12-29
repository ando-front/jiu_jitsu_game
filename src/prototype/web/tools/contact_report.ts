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
import {
  computeBodyFrames, legDirections, RIG_DIMS, BOTTOM_PLACEMENT, TOP_PLACEMENT,
  type BodyPose, type RigPlacement, type ScenePoses, type StandingSide,
} from "../src/scene/pose.js";
import { computeLabPoses, LAB_SCENES } from "../src/lab/scenes.js";
import { sampleSequence, SEQUENCES } from "../src/scene/sequences.js";

type V3 = readonly [number, number, number];
const mulV = (m: readonly number[], v: V3): V3 => [
  m[0]! * v[0] + m[1]! * v[1] + m[2]! * v[2],
  m[3]! * v[0] + m[4]! * v[1] + m[5]! * v[2],
  m[6]! * v[0] + m[7]! * v[1] + m[8]! * v[2],
];
const add = (a: V3, b: V3): V3 => [a[0] + b[0], a[1] + b[1], a[2] + b[2]];
const sub = (a: V3, b: V3): V3 => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
const scale = (a: V3, s: number): V3 => [a[0] * s, a[1] * s, a[2] * s];
const dot = (a: V3, b: V3): number => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
const len = (a: V3): number => Math.hypot(a[0], a[1], a[2]);
const clamp01 = (v: number): number => (v < 0 ? 0 : v > 1 ? 1 : v);

// Half-thickness of each part (BJJContactResolver.cs) and how far a part may
// sink into the opponent before it counts: pressing flesh, a hand closed on
// cloth, a hook dug into a thigh.
const R = { trunk: 0.11, chest: 0.115, head: 0.10, uarm: 0.05, farm: 0.04, hand: 0.04, thigh: 0.075, shin: 0.05, foot: 0.045 } as const;
type Kind = keyof typeof R;
const ALLOW: Record<Kind, number> = { trunk: 0.03, chest: 0.03, head: 0.02, uarm: 0.03, farm: 0.03, hand: 0.06, thigh: 0.03, shin: 0.03, foot: 0.05 };

type Cap = { name: string; kind: Kind; a: V3; b: V3; r: number };
type Body = { caps: Cap[]; hands: { side: string; p: V3; grip: number }[]; feet: { side: string; p: V3 }[] };

function body(p: BodyPose, place: RigPlacement): Body {
  const fr = computeBodyFrames(p, place);
  const neck = scale(add(fr.shoulderL, fr.shoulderR), 0.5);
  const chest = add(fr.torsoPos, mulV(fr.torsoRot, [0, 0.24, 0]));
  const caps: Cap[] = [
    { name: "腰〜胸", kind: "trunk", a: fr.pelvisPos, b: chest, r: R.trunk },
    { name: "胸〜首", kind: "chest", a: chest, b: neck, r: R.chest },
    { name: "頭", kind: "head", a: fr.headPos, b: fr.headPos, r: R.head },
  ];
  const hands: Body["hands"] = [];
  const feet: Body["feet"] = [];
  for (const s of ["L", "R"] as const) {
    const sx = s === "L" ? -1 : 1;
    const left = s === "L";
    const jp = left ? "左" : "右";
    const sh = left ? fr.shoulderL : fr.shoulderR;
    const hand = left ? fr.handL : fr.handR;
    const elbow = add(sh, scale(sub(left ? fr.bicepL : fr.bicepR, sh), 2));
    const fore = sub(hand, elbow);
    const wrist = add(elbow, scale(fore, 1 - 0.07 / Math.max(len(fore), 1e-6)));
    caps.push(
      { name: `${jp}上腕`, kind: "uarm", a: sh, b: elbow, r: R.uarm },
      { name: `${jp}前腕`, kind: "farm", a: elbow, b: wrist, r: R.farm },
      { name: `${jp}手`, kind: "hand", a: hand, b: hand, r: R.hand },
    );
    hands.push({ side: `${jp}手`, p: hand, grip: (left ? p.armL : p.armR).grip ?? 0.25 });
    const d = legDirections(left ? p.legL : p.legR);
    const mir = (v: V3): V3 => [v[0] * sx, v[1], v[2]];
    const hip = add(fr.pelvisPos, mulV(fr.pelvisRot, [sx * RIG_DIMS.hipX, RIG_DIMS.hipY, 0]));
    const knee = add(hip, scale(mulV(fr.pelvisRot, mir(d.thigh)), RIG_DIMS.thigh));
    const ankle = add(knee, scale(mulV(fr.pelvisRot, mir(d.shin)), RIG_DIMS.shin));
    const shinEnd = add(knee, scale(sub(ankle, knee), 1 - 0.07 / RIG_DIMS.shin));
    caps.push(
      { name: `${jp}腿`, kind: "thigh", a: hip, b: knee, r: R.thigh },
      { name: `${jp}すね`, kind: "shin", a: knee, b: shinEnd, r: R.shin },
      { name: `${jp}足`, kind: "foot", a: ankle, b: ankle, r: R.foot },
    );
    feet.push({ side: `${jp}足`, p: ankle });
  }
  return { caps, hands, feet };
}

function segSeg(p1: V3, q1: V3, p2: V3, q2: V3): number {
  const d1 = sub(q1, p1), d2 = sub(q2, p2), r = sub(p1, p2);
  const a = dot(d1, d1), e = dot(d2, d2), f = dot(d2, r);
  let s = 0, t = 0;
  if (a > 1e-9 || e > 1e-9) {
    if (a <= 1e-9) t = clamp01(f / e);
    else {
      const c = dot(d1, r);
      if (e <= 1e-9) s = clamp01(-c / a);
      else {
        const b = dot(d1, d2), den = a * e - b * b;
        s = den > 1e-9 ? clamp01((b * f - c * e) / den) : 0;
        t = (b * s + f) / e;
        if (t < 0) { t = 0; s = clamp01(-c / a); }
        else if (t > 1) { t = 1; s = clamp01((b - c) / a); }
      }
    }
  }
  return len(sub(add(p1, scale(d1, s)), add(p2, scale(d2, t))));
}

type Pair = { a: string; b: string; depth: number; excess: number };
type Loose = { who: string; gap: number; near: string };
type Result = { name: string; main: boolean; worst: Pair | null; pairs: Pair[]; hands: Loose[]; feet: Loose[] };

function surfaceGap(p: V3, r: number, opp: Body): { gap: number; near: string } {
  let best = Infinity, near = "";
  for (const c of opp.caps) {
    const g = segSeg(p, p, c.a, c.b) - c.r - r;
    if (g < best) { best = g; near = c.name; }
  }
  return { gap: best, near };
}

function measure(name: string, main: boolean, sc: ScenePoses): Result {
  const w = body(sc.bottom, BOTTOM_PLACEMENT);
  const u = body(sc.top, TOP_PLACEMENT);
  const pairs: Pair[] = [];
  for (const a of w.caps) for (const b of u.caps) {
    const depth = a.r + b.r - segSeg(a.a, a.b, b.a, b.b);
    if (depth <= 0) continue;
    pairs.push({ a: `白${a.name}`, b: `青${b.name}`, depth, excess: depth - Math.max(ALLOW[a.kind], ALLOW[b.kind]) });
  }
  pairs.sort((x, y) => y.excess - x.excess);
  const hands: Loose[] = [];
  const feet: Loose[] = [];
  for (const [me, opp, tag] of [[w, u, "白"], [u, w, "青"]] as const) {
    for (const h of me.hands) {
      if (h.grip < 0.6) continue;
      const g = surfaceGap(h.p, R.hand, opp);
      // A closed hand on the mat is posting, not gripping.
      if (g.gap > 0.04 && h.p[1] > 0.10) hands.push({ who: `${tag}${h.side}`, gap: g.gap, near: g.near });
    }
    for (const f of me.feet) {
      if (f.p[1] < 0.14) continue;
      const g = surfaceGap(f.p, R.foot, opp);
      if (g.gap > 0.04 && g.gap < 0.16) feet.push({ who: `${tag}${f.side}`, gap: g.gap, near: g.near });
    }
  }
  return { name, main, worst: pairs[0] && pairs[0].excess > 0 ? pairs[0] : null, pairs, hands, feet };
}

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
