// Capsule model of the two bodies and the contact measurements shared by
// tools/contact_report.ts (see there for what is reported).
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

export type Pair = { a: string; b: string; depth: number; excess: number };
export type Loose = { who: string; gap: number; near: string };
export type Result = { name: string; main: boolean; worst: Pair | null; pairs: Pair[]; hands: Loose[]; feet: Loose[] };

function surfaceGap(p: V3, r: number, opp: Body): { gap: number; near: string } {
  let best = Infinity, near = "";
  for (const c of opp.caps) {
    const g = segSeg(p, p, c.a, c.b) - c.r - r;
    if (g < best) { best = g; near = c.name; }
  }
  return { gap: best, near };
}

export function measure(name: string, main: boolean, sc: ScenePoses): Result {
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


// Surface gap (negative = inside) from each hand and foot to the opponent:
// white L hand, R hand, L foot, R foot, then blue's. Used to check that a
// correction did not pull a grip or a hook off.
export function touchGaps(sc: ScenePoses): number[] {
  const w = body(sc.bottom, BOTTOM_PLACEMENT);
  const u = body(sc.top, TOP_PLACEMENT);
  const out: number[] = [];
  for (const [me, opp] of [[w, u], [u, w]] as const) {
    for (const h of me.hands) out.push(surfaceGap(h.p, R.hand, opp).gap);
    for (const f of me.feet) out.push(surfaceGap(f.p, R.foot, opp).gap);
  }
  return out;
}
