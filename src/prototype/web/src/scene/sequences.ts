// PURE — technique sequences. A technique is not one pose but a chain of key
// poses for both bodies, each with a one-line explanation of what is being
// done and why. Playback walks the chain: hold a step, blend to the next.
//
// The key poses come from the same generators the game uses (scene poses for
// a given set of inputs, entry poses, finish tableaux), so a sequence stays
// consistent with what the simulation shows and inherits every correction
// made to those poses.

import {
  computeAmericanaPoses,
  computeArmbarPoses,
  computeBackControlPoses,
  computeBerimboloPoses,
  computeButterflyGuardPoses,
  computeCollarSleeveGuardPoses,
  computeDlrGuardPoses,
  computeFinishPoses,
  computeGuardPullPoses,
  computeImanariRollPoses,
  computeHalfGuardPoses,
  computeKneeOnBellyPoses,
  computeLassoGuardPoses,
  computeMountPoses,
  computeOpponentMountPoses,
  computeReverseDlrGuardPoses,
  computeScenePoses,
  computeSaddlePoses,
  computeSingleXPoses,
  computeSpiderGuardPoses,
  computeTakedownPoses,
  computeTurtlePoses,
  computeUpaPoses,
  computeXGuardPoses,
  lerpBodyPose,
  openLegsBlend,
  lowestJointY,
  BOTTOM_PLACEMENT,
  TOP_PLACEMENT,
  type BodyPose,
  type BottomPoseInput,
  type RigPlacement,
  type FinishKind,
  type FinishStage,
  type ScenePoses,
  type TopPoseInput,
} from "./pose.js";

const smooth = (u: number): number => u * u * (3 - 2 * u);
const IDLE = { state: "IDLE", target: null } as const;
const grip = (target: string) => ({ state: "GRIPPED", target }) as const;
const reach = (target: string) => ({ state: "REACHING", target }) as const;

function scene(bottom: Partial<BottomPoseInput>, top: Partial<TopPoseInput> = {}): (tMs: number) => ScenePoses {
  return (tMs) =>
    computeScenePoses(
      {
        nowMs: tMs, stamina: 1, guard: "CLOSED",
        leftHand: IDLE, rightHand: IDLE,
        leftFootState: "LOCKED", rightFootState: "LOCKED",
        hipAngle: 0, hipPush: 0, hipLateral: 0,
        gripStrengthL: 0.8, gripStrengthR: 0.8,
        windowOpen: false,
        ...bottom,
      },
      {
        nowMs: tMs, stamina: 1,
        leftHand: IDLE, rightHand: IDLE,
        postureBreakX: 0, postureBreakY: 0,
        weightForward: 0, weightLateral: 0,
        armExtractedL: false, armExtractedR: false,
        passElapsedMs: null, cutElapsedLMs: null, cutElapsedRMs: null,
        counterWindowOpen: false,
        ...top,
      },
    );
}

// A finish tableau held at a stage of its own movement (pose.ts FinishStage).
// The tableau keeps breathing; `at` offsets its clock so the squeeze pulse
// of two neighbouring steps is not in lockstep.
function finish(kind: FinishKind, stage: FinishStage = {}, at = 2000): (tMs: number) => ScenePoses {
  return (tMs) => computeFinishPoses(kind, at + tMs, stage);
}

// Moving through a tableau: `u` 0..1 is mapped onto one of its stage
// parameters, so every frame of the move is solved, not blended.
function through(
  kind: FinishKind,
  key: "phase" | "lock" | "turn" | "tight",
  from: number,
  to: number,
  fixed: FinishStage = {},
): (u: number, tMs: number) => ScenePoses {
  return (u, tMs) => computeFinishPoses(kind, 2000 + tMs, { ...fixed, [key]: from + (to - from) * u });
}

// A solved path that ends in a given pose: follows `path`, then settles into
// `end` over the last part of the move. (For a path solved without the grips
// of the pose it leads to — a grip slipping out of reach mid-way makes the
// solver switch how it closes the gap, which shows as a jolt.)
function settle(path: (u: number, tMs: number) => ScenePoses, end: (tMs: number) => ScenePoses): (u: number, tMs: number) => ScenePoses {
  return (u, tMs) => {
    const a = path(u, tMs);
    const b = end(tMs);
    const w = smooth(Math.max(0, (u - 0.55) / 0.45));
    return {
      bottom: clearOfMat(lerpBodyPose(a.bottom, b.bottom, w), BOTTOM_PLACEMENT),
      top: clearOfMat(lerpBodyPose(a.top, b.top, w), TOP_PLACEMENT),
    };
  };
}

// A closed guard coming open: the legs swing out round the opponent's flanks
// (pose.ts openLegsBlend) instead of blending straight through the waist.
function unwrap(from: (tMs: number) => ScenePoses, to: (tMs: number) => ScenePoses): (u: number, tMs: number) => ScenePoses {
  return (u, tMs) => {
    const a = from(tMs);
    const b = to(tMs);
    return {
      bottom: clearOfMat(openLegsBlend(a.bottom, b.bottom, u), BOTTOM_PLACEMENT),
      top: clearOfMat(lerpBodyPose(a.top, b.top, u), TOP_PLACEMENT),
    };
  };
}

export type SequenceStep = Readonly<{
  caption: string;
  poses: (tMs: number) => ScenePoses;
  // Time to move into this step from the previous one, then to hold it.
  moveMs: number;
  holdMs: number;
  // How to get here. Omitted → joint angles blend from the previous step.
  // Given → the move follows this path (u 0..1), eased in from the previous
  // step over its first third.
  via?: (u: number, tMs: number) => ScenePoses;
}>;

export const SEQUENCE_KINDS = ["立ち技", "絞め・関節", "スイープ", "パスガード", "ポジション移行", "エスケープ"] as const;
export type SequenceKind = (typeof SEQUENCE_KINDS)[number];

export type TechniqueSequence = Readonly<{
  id: string;
  label: string;
  // Who performs it, and what kind of technique it is.
  role: "下" | "上";
  kind: SequenceKind;
  from: string;
  steps: readonly SequenceStep[];
}>;

type Timing = Readonly<{ moveMs?: number; holdMs?: number; via?: (u: number, tMs: number) => ScenePoses }>;
const step = (caption: string, poses: (tMs: number) => ScenePoses, t: Timing = {}): SequenceStep => ({
  caption,
  poses,
  moveMs: t.moveMs ?? 750,
  holdMs: t.holdMs ?? 1000,
  ...(t.via ? { via: t.via } : {}),
});

const UNLOCKED = { leftFootState: "UNLOCKED", rightFootState: "UNLOCKED" } as const;
const LAST = { holdMs: 2200 } as const;
// The guard player holding both of the opponent's sleeves — what the hands
// do in a closed guard that is being opened.
const SLEEVES = { leftHand: grip("SLEEVE_R"), rightHand: grip("SLEEVE_L") } as const;

// Paths through the staged positions (pose.ts "More positions").
const pullAt = (p: number) => (t: number): ScenePoses => computeGuardPullPoses(t, p);
const pullVia = (from: number, to: number) => (u: number, t: number): ScenePoses =>
  computeGuardPullPoses(t, from + (to - from) * u);
const backAt = (choke: number, tight = 0) => (t: number): ScenePoses => computeBackControlPoses(t, choke, tight);
const backVia = (c0: number, c1: number, g0 = 0, g1 = 0) => (u: number, t: number): ScenePoses =>
  computeBackControlPoses(t, c0 + (c1 - c0) * u, g0 + (g1 - g0) * u);
const oppMountAt = (m: number, deep = 0) => (t: number): ScenePoses => computeOpponentMountPoses(t, m, deep);
const oppMountVia = (m0: number, m1: number, d0 = 0, d1 = 0) => (u: number, t: number): ScenePoses =>
  computeOpponentMountPoses(t, m0 + (m1 - m0) * u, d0 + (d1 - d0) * u);
const americanaAt = (pin: number, crank = 0) => (t: number): ScenePoses => computeAmericanaPoses(t, pin, crank);
const americanaVia = (p0: number, p1: number, c0 = 0, c1 = 0) => (u: number, t: number): ScenePoses =>
  computeAmericanaPoses(t, p0 + (p1 - p0) * u, c0 + (c1 - c0) * u);

// One staged position walked from stage to stage: every step is the same
// generator at a later value, every move a solved path between two values.
type Staged = (tMs: number, stage: number) => ScenePoses;
function walk(gen: Staged, stops: ReadonlyArray<readonly [number, string, Timing?]>): SequenceStep[] {
  return stops.map(([at, caption, timing], i) => {
    const prev = i === 0 ? at : stops[i - 1]![0];
    return step(caption, (t) => gen(t, at), {
      moveMs: i === 0 ? 500 : 900,
      ...(i === 0 ? {} : { via: (u: number, t: number) => gen(t, prev + (at - prev) * u) }),
      ...(i === stops.length - 1 ? LAST : {}),
      ...timing,
    });
  });
}

export const SEQUENCES: readonly TechniqueSequence[] = Object.freeze([
  {
    id: "double_leg", label: "両足タックル", role: "下", kind: "立ち技", from: "立ち組み",
    steps: walk(computeTakedownPoses, [
      [0, "相手と向き合って立つ。手は前に構える。"],
      [0.32, "背筋を伸ばしたまま膝を曲げ、腰を落とす。目線は上げておく。"],
      [0.58, "前の膝を相手の両足の間に踏み込んでマットに着き、両腕で相手の両膝の裏を抱える。"],
      [0.80, "頭を相手の脇腹につけ、脚を引き寄せながら前へ押し込んで倒す。", { moveMs: 700, holdMs: 400 }],
      [1, "倒れた相手の腰の上で両膝を着き、胸に手を置いて上を取る。"],
    ]),
  },
  {
    id: "imanari_roll", label: "イマナリロール", role: "下", kind: "立ち技", from: "立ち組み",
    steps: walk(computeImanariRollPoses, [
      [0, "握りの届かない間合いで向き合う。ねらうのは相手の前に出ている脚。"],
      [0.18, "前足の外側へ一歩踏んで角度を作り、後ろの膝を落として沈む。前脚と同じ側の手を、下から相手の膝裏に差し入れて抱える。", { moveMs: 600, holdMs: 300 }],
      [0.38, "反対の手をマットに着き、脚を抱えた側の肩を前足の外側に入れる。首ではなく肩で、脚の外側を回る。", { moveMs: 550, holdMs: 200 }],
      [0.58, "抱えた脚を離さずに肩の上で逆さになる。背中を相手の脚に向け、両脚を頭の上から振り込む。", { moveMs: 800, holdMs: 200 }],
      [0.80, "相手の膝の下に背中で着く。外の脚を腰の前に通し、内の脚を膝の裏に掛けて、相手を尻もちに崩す。", { moveMs: 600, holdMs: 300 }],
      [1, "相手の脚を自分の体の反対側へ引き込み、両脚を腿の付け根で三角に組む。サドル（内側の足絡み）の完成。", { moveMs: 600 }],
    ]),
  },
  {
    id: "guard_pull", label: "ガードの引き込み", role: "下", kind: "立ち技", from: "立ち組み",
    steps: [
      step("立って組み、相手の襟と袖をつかむ。", pullAt(0), { moveMs: 500 }),
      step("片足を相手の腰骨に当てる。", pullAt(0.38), { moveMs: 800, via: pullVia(0, 0.38) }),
      step("腰に当てた足を支えにして、相手の近くに腰を下ろす。襟と袖を引いて相手を膝立ちまで崩す。",
        pullAt(0.72), { moveMs: 1000, via: pullVia(0.38, 0.72) }),
      step("背中をマットに着け、両脚を相手の腰の後ろで組む。クローズドガードの完成。",
        pullAt(1), { moveMs: 900, via: pullVia(0.72, 1), ...LAST }),
    ],
  },
  {
    id: "triangle", label: "三角絞め", role: "下", kind: "絞め・関節", from: "クローズドガード",
    steps: [
      step("足を組んだまま、相手の両袖をつかむ。", scene({ leftHand: grip("SLEEVE_R"), rightHand: grip("SLEEVE_L") }), { moveMs: 500 }),
      step("袖を引きながら脚で引きつけ、相手の姿勢を前に崩す。",
        scene({ leftHand: grip("SLEEVE_R"), rightHand: grip("SLEEVE_L") }, { postureBreakY: 0.8 })),
      step("足をほどいて両足を相手の腰に当て、自分の腰を横にずらして角度を作る。",
        scene({ ...UNLOCKED, leftHand: grip("SLEEVE_R"), rightHand: grip("SLEEVE_L"), hipLateral: 0.5 }, { postureBreakY: 0.55 }),
        { via: unwrap(scene({ leftHand: grip("SLEEVE_R"), rightHand: grip("SLEEVE_L") }, { postureBreakY: 0.8 }), scene({ ...UNLOCKED, leftHand: grip("SLEEVE_R"), rightHand: grip("SLEEVE_L"), hipLateral: 0.5 }, { postureBreakY: 0.55 })) }),
      step("相手の片腕を外へ押し出し、その側の脚を肩の上から首の後ろへ回す。もう片足は腰に当てたまま。",
        finish("TRIANGLE", { lock: 0 }), { moveMs: 900 }),
      step("腰に当てていた足を外し、膝裏を首の後ろの足首にかぶせてロックする。",
        finish("TRIANGLE", { lock: 1 }), { moveMs: 900, via: through("TRIANGLE", "lock", 0, 1) }),
      step("両手で頭を引きつけ、膝を締めて腰を上げ、絞める。",
        finish("TRIANGLE", { lock: 1, tight: 1 }, 2400), { moveMs: 600, via: through("TRIANGLE", "tight", 0, 1, { lock: 1 }), ...LAST }),
    ],
  },
  {
    id: "cross_collar", label: "十字絞め", role: "下", kind: "絞め・関節", from: "クローズドガード",
    steps: [
      step("片手を相手の襟の奥へ深く差し込む。", scene({ leftHand: grip("COLLAR_L") }), { moveMs: 500 }),
      step("襟を引いて相手の姿勢を前に崩す。", scene({ leftHand: grip("COLLAR_L") }, { postureBreakY: 0.8 })),
      step("もう片方の手を、最初の腕の下から交差させて反対側の襟へ伸ばす。",
        scene({ leftHand: grip("COLLAR_L"), rightHand: reach("COLLAR_R"), windowOpen: true, windowTechnique: "CROSS_COLLAR" }, { postureBreakY: 0.85 })),
      step("両手で襟を握り、手首を返す。",
        scene({ leftHand: grip("COLLAR_L"), rightHand: grip("COLLAR_R"), windowOpen: true, windowTechnique: "CROSS_COLLAR" }, { postureBreakY: 0.95 }), { moveMs: 500 }),
      step("両肘を脇に引きつけ、胸が合うまで相手を落として絞める。", finish("CROSS_COLLAR"), { moveMs: 800, ...LAST }),
    ],
  },
  {
    id: "omoplata", label: "オモプラッタ", role: "下", kind: "絞め・関節", from: "クローズドガード",
    steps: [
      step("袖と襟をつかみ、相手の姿勢を崩す。",
        scene({ rightHand: grip("COLLAR_R"), leftHand: grip("SLEEVE_R") }, { postureBreakY: 0.7 }), { moveMs: 500 }),
      step("足をほどき、相手の片腕を自分の腰の外へ流す。",
        scene({ ...UNLOCKED, leftHand: grip("SLEEVE_R"), hipLateral: 0.4 }, { postureBreakY: 0.6, armExtractedR: true }),
        { via: unwrap(scene({ rightHand: grip("COLLAR_R"), leftHand: grip("SLEEVE_R") }, { postureBreakY: 0.7 }), scene({ ...UNLOCKED, leftHand: grip("SLEEVE_R"), hipLateral: 0.4 }, { postureBreakY: 0.6, armExtractedR: true })) }),
      step("その腕の肩の上へ脚を掛ける。", finish("OMOPLATA", { turn: 0 }),
        { moveMs: 900, via: unwrap(scene({ ...UNLOCKED, leftHand: grip("SLEEVE_R"), hipLateral: 0.4 }, { postureBreakY: 0.6, armExtractedR: true }), finish("OMOPLATA", { turn: 0 })) }),
      step("背中で回って、頭を相手の腰の側へ運ぶ。相手の肩が巻き込まれて前に崩れる。",
        finish("OMOPLATA", { turn: 0.55 }), { moveMs: 1300, via: through("OMOPLATA", "turn", 0, 0.55) }),
      step("相手の肩の横に起き上がる。",
        finish("OMOPLATA", { turn: 0.85 }), { moveMs: 900, via: through("OMOPLATA", "turn", 0.55, 0.85), holdMs: 500 }),
      step("背中越しに相手の腰を抱え、前に体重をかけて肩を極める。",
        finish("OMOPLATA", { turn: 1 }), { moveMs: 600, via: through("OMOPLATA", "turn", 0.85, 1), ...LAST }),
    ],
  },
  {
    id: "armbar", label: "腕十字", role: "下", kind: "絞め・関節", from: "クローズドガード",
    steps: walk(computeArmbarPoses, [
      [0, "クローズドガード。相手の右腕を両手で抱え、手首を自分の胸に押さえつける。"],
      [0.3, "足をほどき、取った腕と同じ側の足を相手の腰に当てる。腰を浮かせて体を回し始める。"],
      [0.65, "体を相手に対して真横まで回す。両脚のすねを相手の胸と腹の前に当て、取った右腕を抱えたまま相手を後ろへ押し倒していく。"],
      [1, "相手を仰向けに倒し、右肩の横に尻をつけて直角に寝る。両脚は相手の胸と腹の上。右腕を両腿の間から上向きに引き伸ばし、手首を胸に押さえて腰を突き上げ、肘を極める。"],
    ]),
  },
  {
    id: "single_x_ankle_lock", label: "シングルエックスからアキレス腱固め", role: "下", kind: "絞め・関節", from: "シングルエックスガード",
    steps: walk((t, s) => computeSingleXPoses(t, 0, s), [
      [0, "シングルエックスガード。相手の片脚を外側の脚で巻いて足を腰に当て、内側の足を膝裏に掛ける。足首は脇に抱える。"],
      [0.5, "足首を脇の奥まで差し込み、手首の骨をアキレス腱に当てて両手を組む。相手を後ろへ座らせる。"],
      [1, "抱えた脚の側へ少し体を倒し、腰を突き上げて背中を反らす。アキレス腱を絞り上げて極める。"],
    ]),
  },
  {
    id: "saddle_ankle_lock", label: "サドルからアキレス腱固め", role: "下", kind: "絞め・関節", from: "サドル（内側の足絡み）",
    steps: walk((t, s) => computeSaddlePoses(t, 0, s), [
      [0, "サドル。尻もちをついた相手の腿の付け根で両脚を三角に組み、相手の足を体の反対側で抱える。"],
      [0.5, "足首を脇の奥まで差し込み、手首の骨をアキレス腱に当てて両手を組む。組んだ脚で相手の腰を止める。"],
      [1, "両膝を締めたまま腰を突き上げて背中を反らす。アキレス腱を絞り上げて極める。"],
    ]),
  },
  {
    id: "rear_naked_choke", label: "バックからの裸絞め", role: "下", kind: "絞め・関節", from: "バックコントロール",
    steps: [
      step("相手の背中につき、両足を内ももに掛ける。片腕は肩の上から、もう片腕は脇の下から回して胸の前で握る。", backAt(0), { moveMs: 500 }),
      step("上から回した腕を、相手のあごの下へ滑り込ませる。", backAt(0.6), { moveMs: 900, via: backVia(0, 0.6) }),
      step("その手を相手の反対の肩へ深く回し、もう片方の手を頭の後ろに当てる。", backAt(1), { moveMs: 800, via: backVia(0.6, 1) }),
      step("胸を張って後ろへ体を預け、両肘を締めて絞める。", backAt(1, 1), { moveMs: 700, via: backVia(1, 1, 0, 1), ...LAST }),
    ],
  },
  {
    id: "americana", label: "アメリカーナ", role: "上", kind: "絞め・関節", from: "サイドコントロール",
    steps: [
      step("サイドコントロールで胸を合わせて抑える。", americanaAt(0), { moveMs: 500 }),
      step("相手の遠い側の手首をつかみ、頭の横のマットに押しつける。肘は直角に曲がる。", americanaAt(0.5), { moveMs: 900, via: americanaVia(0, 0.5) }),
      step("もう片方の手を相手の二の腕の下から通し、自分の手首をつかむ。", americanaAt(1), { moveMs: 800, via: americanaVia(0.5, 1) }),
      step("相手の手首をマットに沿って腰の方へ滑らせ、肘を持ち上げて肩を極める。", americanaAt(1, 1), { moveMs: 800, via: americanaVia(1, 1, 0, 1), ...LAST }),
    ],
  },
  {
    id: "mount_cross_choke", label: "マウントからの十字絞め", role: "上", kind: "絞め・関節", from: "マウント",
    steps: [
      step("マウントで両膝を相手の脇腹につけ、両手を襟に入れる。", oppMountAt(1), { moveMs: 500 }),
      step("手首を返して襟を深く握り直す。", oppMountAt(1, 0.4), { moveMs: 700, via: oppMountVia(1, 1, 0, 0.4) }),
      step("頭を相手の頭の横へ落とし、胸を合わせて両肘を引き、絞める。", oppMountAt(1, 1), { moveMs: 800, via: oppMountVia(1, 1, 0.4, 1), ...LAST }),
    ],
  },
  {
    id: "hip_bump", label: "ヒップバンプスイープ", role: "下", kind: "スイープ", from: "クローズドガード",
    steps: [
      step("クローズドガード。相手が姿勢を立て直して後ろに体重を戻す瞬間を待つ。", scene({}, { weightForward: -0.6 }), { moveMs: 500 }),
      step("足をほどき、片手を後ろに突いて一気に上体を起こす。",
        scene({ ...UNLOCKED, windowOpen: true, windowTechnique: "HIP_BUMP" }, { weightForward: -0.6 }),
        { via: unwrap(scene({}, { weightForward: -0.6 }), scene({ ...UNLOCKED, windowOpen: true, windowTechnique: "HIP_BUMP" }, { weightForward: -0.6 })) }),
      step("反対の腕を相手の肩の上から回し、両足で踏ん張る。",
        finish("HIP_BUMP", { phase: 0 }), { moveMs: 500, holdMs: 500 }),
      step("腰を浮かせて相手の胸にぶつけ、後ろへ崩す。相手は片手を突いてこらえる。",
        finish("HIP_BUMP", { phase: 1 }), { moveMs: 700, via: through("HIP_BUMP", "phase", 0, 1), holdMs: 800 }),
      step("そのまま相手の上に乗り、マウントを取る。", (t) => computeMountPoses(t), { moveMs: 1100, ...LAST }),
    ],
  },
  {
    id: "scissor_sweep", label: "シザースイープ", role: "下", kind: "スイープ", from: "クローズドガード",
    steps: [
      step("襟と袖をつかむ。", scene({ leftHand: grip("COLLAR_L"), rightHand: grip("SLEEVE_L") }), { moveMs: 500 }),
      step("足をほどき、腰を横に逃がして相手に対して斜めになる。",
        scene({ ...UNLOCKED, leftHand: grip("COLLAR_L"), rightHand: grip("SLEEVE_L"), hipLateral: 0.6, hipAngle: 0.3 }),
        { via: unwrap(scene({ leftHand: grip("COLLAR_L"), rightHand: grip("SLEEVE_L") }), scene({ ...UNLOCKED, leftHand: grip("COLLAR_L"), rightHand: grip("SLEEVE_L"), hipLateral: 0.6, hipAngle: 0.3 })) }),
      // (From here on the tableau is walked by its phase, so the legs are
      // solved round the opponent at every frame instead of blended.)
      step("片方のすねを相手の腹に当て、もう片方の脚をマットに沿わせる。",
        finish("SCISSOR_SWEEP", { phase: 0 }),
        { via: unwrap(scene({ ...UNLOCKED, leftHand: grip("COLLAR_L"), rightHand: grip("SLEEVE_L"), hipLateral: 0.6, hipAngle: 0.3 }), finish("SCISSOR_SWEEP", { phase: 0 })) }),
      step("襟と袖を引いて相手の体重を自分の上に乗せる。",
        finish("SCISSOR_SWEEP", { phase: 0.2 }), { moveMs: 600, via: through("SCISSOR_SWEEP", "phase", 0, 0.2), holdMs: 400 }),
      step("両脚をはさみのように交差させ、相手を横に倒す。",
        finish("SCISSOR_SWEEP", { phase: 0.7 }), { moveMs: 600, via: through("SCISSOR_SWEEP", "phase", 0.2, 0.7), holdMs: 300 }),
      step("倒れた相手を追って起き上がり、上を取りにいく。",
        finish("SCISSOR_SWEEP", { phase: 1 }), { moveMs: 600, via: through("SCISSOR_SWEEP", "phase", 0.7, 1), ...LAST }),
    ],
  },
  {
    id: "x_guard_sweep", label: "エックスガードスイープ", role: "下", kind: "スイープ", from: "エックスガード",
    steps: walk(computeXGuardPoses, [
      [0, "エックスガード。立っている相手の真下に入り、片脚を肩に担いで腕で抱える。両足は反対の脚の太ももに交差させて掛ける。"],
      [0.35, "両脚を伸ばして相手の遠い脚を押し出す。相手は股を開かされ、片脚で立てなくなる。"],
      [0.7, "相手が横へ倒れる。担いだ脚を離さずに、手をマットについて上体を起こす。", { moveMs: 800, holdMs: 500 }],
      [1, "脚を抱えたまま相手側の膝をつき、反対の足を立てて片膝立ちになる。上を取り、ここからパスガードに移る。"],
    ]),
  },
  {
    id: "single_x_sweep", label: "シングルエックススイープ", role: "下", kind: "スイープ", from: "シングルエックスガード",
    steps: walk((t, s) => computeSingleXPoses(t, s, 0), [
      [0, "シングルエックスガード。相手の片脚の下に腰を入れ、外側の脚で太ももを巻いて足を腰に当てる。内側の足は膝裏に掛け、足首を脇に抱える。"],
      [0.4, "腰を浮かせて両脚を伸ばし、相手を後ろへ押す。足首を押さえているので、相手は足を引いて踏ん張れない。"],
      [0.75, "相手が尻もちをつく。足首を抱えたまま、空いた手をマットについて上体を起こす。", { moveMs: 800, holdMs: 500 }],
      [1, "相手側の膝をつき、反対の足を立てて片膝立ちで前へ出る。相手の脚を制したまま上を取る。"],
    ]),
  },
  {
    id: "berimbolo", label: "ベリンボロ", role: "下", kind: "ポジション移行", from: "デラヒーバガード",
    steps: walk(computeBerimboloPoses, [
      [0, "デラヒーバガード。外側の脚を相手の前脚に外から巻き付け、反対の足を相手の腰に当てる。手は足首と袖を取る。"],
      [0.3, "巻いた脚で相手の膝を崩して尻もちをつかせる。上体を起こして相手の腰の横へ寄り、帯を握る。"],
      [0.6, "帯を引きつけながら肩で逆さに回り、相手の腰の横をくぐる。脚は相手の脚の上を越える。", { moveMs: 1000, holdMs: 400 }],
      [0.85, "回り切って相手の背後に出る。帯から胸へ手を移し、片腕を肩の上、片腕を脇の下から回す。", { moveMs: 900, holdMs: 400 }],
      [1, "後ろに座り、両足のかかとを相手の内ももに掛ける。バックコントロールの完成。"],
    ]),
  },
  {
    id: "spider_sweep", label: "スパイダースイープ", role: "下", kind: "スイープ", from: "スパイダーガード",
    steps: walk((t, s) => computeSpiderGuardPoses(t, s), [
      [0, "スパイダーガード。両袖を握り、両足の裏を相手の二頭筋に当てて脚を伸ばす。相手は腕を開かされ、前に傾く。"],
      [0.3, "倒す側の足を二頭筋から外して相手の膝の外に当て、その袖を下へ引く。反対の脚は伸ばし切って相手の腕を高く押し上げる。"],
      [0.65, "引いた袖の側へ相手が横倒しになる。袖を放し、倒れる相手を追って上体を起こす。", { moveMs: 800, holdMs: 500 }],
      [1, "両膝をついて相手の胸の前に入り、肩と腰を押さえて上を取る。"],
    ]),
  },
  {
    id: "spider_triangle", label: "スパイダーガードから三角絞め", role: "下", kind: "絞め・関節", from: "スパイダーガード",
    steps: walk((t, s) => computeSpiderGuardPoses(t, 0, s), [
      [0, "スパイダーガード。両袖を握り、両足の裏を相手の二頭筋に当てて脚を伸ばす。"],
      [0.35, "片足を二頭筋から外し、相手の肩の外から首の後ろへ回す。反対の袖は自分の胸へ引きつけ、その足は相手の腰に下ろす。"],
      [0.7, "腰に当てた足で角度を作り、首の後ろに回した足首へ反対の膝裏をかぶせにいく。", { moveMs: 1000, holdMs: 500 }],
      [1, "膝裏で足首をロックし、両手で頭を引きつける。三角絞めの形。"],
    ]),
  },
  {
    id: "spider_pass", label: "スパイダーガードをトレアンドパス", role: "上", kind: "パスガード", from: "スパイダーガード",
    steps: walk((t, s) => computeSpiderGuardPoses(t, 0, 0, s), [
      [0, "スパイダーガードに入れられている。両袖を握られ、二頭筋を足で押されて腕が開く。"],
      [0.25, "手首を外へ回して袖の握りを切り、立ち上がる。相手の足が下に落ちたところで、両膝のズボンを握る。"],
      [0.5, "握った両脚を横へ流し、反対側へ踏み出して相手の腰の横につく。", { moveMs: 1000, holdMs: 400 }],
      [0.75, "流した脚を越え、胸を落としながら回り込む。", { moveMs: 800, holdMs: 300 }],
      [1, "胸を合わせ、枕と脇を取ってサイドコントロールで抑える。", { moveMs: 800 }],
    ]),
  },
  {
    id: "lasso_sweep", label: "ラッソースイープ", role: "下", kind: "スイープ", from: "ラッソーガード",
    steps: walk((t, s) => computeLassoGuardPoses(t, s), [
      [0, "ラッソーガード。片脚を相手の腕の外から内へ巻き、すねを上腕の裏に当てて同じ側の袖を握る。反対の足は二頭筋に当て、その袖も握る。"],
      [0.3, "巻いた脚と袖を下へ引きつけ、反対の脚を伸ばして相手の腕を高く押し上げる。相手の体重が巻いた側の膝に乗る。"],
      [0.65, "巻いた脚を支点に、相手が巻いた側へ横倒しになる。脚をほどき、相手を追って上体を起こす。", { moveMs: 800, holdMs: 500 }],
      [1, "両膝をついて相手の胸の前に入り、肩と腰を押さえて上を取る。"],
    ]),
  },
  {
    id: "lasso_omoplata", label: "ラッソーガードからオモプラッタ", role: "下", kind: "絞め・関節", from: "ラッソーガード",
    steps: walk((t, s) => computeLassoGuardPoses(t, 0, s), [
      [0, "ラッソーガード。片脚を相手の腕に巻き、同じ側の袖を握る。"],
      [0.4, "袖を引いて相手を前へ崩し、巻いた脚を伸ばして肩の上へ送る。反対の足は相手の腰に当てる。"],
      [0.7, "肩に掛けた脚を軸に、背中で回って相手の横へ出る。", { moveMs: 1300, holdMs: 400 }],
      [0.88, "回り切って上体を起こし始める。相手は肩を巻き込まれて前に潰れる。", { moveMs: 800, holdMs: 400 }],
      [1, "相手の肩の横に座り、腰を抱えて前へ体重をかける。オモプラッタの形。"],
    ]),
  },
  {
    id: "lasso_pass", label: "ラッソーガードをプレッシャーパス", role: "上", kind: "パスガード", from: "ラッソーガード",
    steps: walk((t, s) => computeLassoGuardPoses(t, 0, 0, s), [
      [0, "ラッソーガードに入れられている。片腕に脚を巻かれ、袖を握られている。"],
      [0.25, "肘を外へ回して巻かれた腕を抜く。相手の両膝を押さえ、膝を相手の脚の間へ割って入れ、胸を落として圧をかける。"],
      [0.5, "押さえた脚を横へ流し、腰の横へ抜ける。", { moveMs: 1000, holdMs: 400 }],
      [0.75, "胸を落としたまま回り込む。", { moveMs: 800, holdMs: 300 }],
      [1, "胸を合わせ、枕と脇を取ってサイドコントロールで抑える。", { moveMs: 800 }],
    ]),
  },
  {
    id: "dlr_sweep", label: "デラヒーバスイープ", role: "下", kind: "スイープ", from: "デラヒーバガード",
    steps: walk((t, s) => computeDlrGuardPoses(t, s), [
      [0, "デラヒーバガード。外側の脚を相手の前脚に外から巻き、足先を内ももに掛ける。同じ側の手で足首を握り、反対の手は袖、反対の足は相手の奥の膝に当てる。"],
      [0.35, "足首を握って前脚を止めたまま、フックと奥の膝に当てた足を伸ばす。相手は足を引けず、後ろへ傾く。"],
      [0.7, "相手が尻もちをつく。足首を放さずに、空いた手をマットについて上体を起こす。", { moveMs: 800, holdMs: 500 }],
      [1, "相手側の膝をつき、反対の足を立てて片膝立ちで前へ出る。握った脚を腰の高さで抱えて上を取る。"],
    ]),
  },
  {
    id: "dlr_pass", label: "デラヒーバガードをニースライスパス", role: "上", kind: "パスガード", from: "デラヒーバガード",
    steps: walk((t, s) => computeDlrGuardPoses(t, 0, s), [
      [0, "デラヒーバガードに入れられている。前脚に外から脚を巻かれ、足首と袖を握られている。"],
      [0.25, "巻かれた脚の膝を外へ向けて腰を落とし、フックを外す。片手で相手の奥の膝を押さえ、もう片手で襟を取る。"],
      [0.5, "外へ向けた膝を相手の太ももの上へ滑らせ、反対側のマットへ切り込む。", { moveMs: 1000, holdMs: 400 }],
      [0.75, "切り込んだ膝に続いて腰を落とし、胸を合わせにいく。", { moveMs: 800, holdMs: 300 }],
      [1, "枕と脇を取ってサイドコントロールで抑える。", { moveMs: 800 }],
    ]),
  },
  {
    id: "butterfly_sweep", label: "バタフライスイープ", role: "下", kind: "スイープ", from: "バタフライガード",
    steps: walk(computeButterflyGuardPoses, [
      [0, "バタフライガード。座って両足の甲を相手の内ももに掛ける。片腕は脇を差して背中に回し、反対の手で袖を握る。頭は差した側の胸につける。"],
      [0.3, "袖を握った側の肩へ倒れ込み、その腕を自分の脇に引きつけて相手が手をつけないようにする。差した側の足の甲で相手の内ももを跳ね上げる。"],
      [0.65, "相手が袖を取られた側へ横倒しになる。跳ね上げた脚で押し切り、相手を追って体を起こす。", { moveMs: 800, holdMs: 500 }],
      [1, "両膝をついて相手の胸の前に入り、肩と腰を押さえて上を取る。"],
    ]),
  },
  {
    id: "collar_sleeve_triangle", label: "片襟片袖ガードから三角絞め", role: "下", kind: "絞め・関節", from: "片襟片袖ガード",
    steps: walk(computeCollarSleeveGuardPoses, [
      [0, "片襟片袖ガード。片手で襟を深く握り、反対の手で袖を握る。袖側の足を相手の二頭筋に、もう片足を腰に当てる。襟を引いて相手の頭を下げさせる。"],
      [0.45, "袖を自分の胸へ引きつけ、腰に当てていた脚を相手の肩の外から首の後ろへ回す。二頭筋の足は腰へ下ろす。襟の手は頭の後ろへ移す。", { moveMs: 1100 }],
      [0.75, "腰に当てた足で角度を作り、首の後ろに回した足首へ反対の膝裏をかぶせにいく。", { moveMs: 1000, holdMs: 500 }],
      [1, "膝裏で足首をロックし、両手で頭を引きつける。三角絞めの形。"],
    ]),
  },
  {
    id: "rdlr_sweep", label: "リバースデラヒーバスイープ", role: "下", kind: "スイープ", from: "リバースデラヒーバガード",
    steps: walk(computeReverseDlrGuardPoses, [
      [0, "リバースデラヒーバガード。内側の脚を相手の両脚の間から前脚の膝裏に掛け、膝を外へ向ける。外側の足は同じ脚の腰に当て、同じ側の手で足首を握る。反対の手は膝の内側。"],
      [0.35, "腰を相手の前脚の下へ滑り込ませ、膝裏のフックを引き上げながら腰の足で押す。足首を握られた相手は足を引けず、後ろへ傾く。"],
      [0.7, "相手が尻もちをつく。足首を放さずに、空いた手をマットについて上体を起こす。", { moveMs: 800, holdMs: 500 }],
      [1, "相手側の膝をつき、反対の足を立てて片膝立ちで前へ出る。握った脚を腰の高さで抱えて上を取る。"],
    ]),
  },
  {
    id: "side_to_mount", label: "サイドコントロールからマウント", role: "上", kind: "ポジション移行", from: "サイドコントロール",
    steps: [
      step("サイドコントロールで抑える。腰に近い側の膝を相手の腰に寄せる。", oppMountAt(0), { moveMs: 500 }),
      step("その膝を相手の腹の上へ滑らせる。", oppMountAt(0.5), { moveMs: 1000, via: oppMountVia(0, 0.5), holdMs: 500 }),
      step("膝を反対側のマットまで渡し、上体を起こして馬乗りになる。", oppMountAt(1), { moveMs: 1000, via: oppMountVia(0.5, 1), ...LAST }),
    ],
  },
  {
    id: "side_to_knee_on_belly", label: "サイドコントロールからニーオンベリー", role: "上", kind: "ポジション移行", from: "サイドコントロール",
    steps: walk(computeKneeOnBellyPoses, [
      [0, "サイドコントロールで抑える。"],
      [0.5, "両手で襟と膝を押さえ、腰を浮かせる。"],
      [1, "腰に近い側のすねを相手の腹に乗せ、反対の脚を外へ大きく出して支える。上体は起こす。"],
    ]),
  },
  {
    id: "turtle_back_take", label: "タートルからバックを取る", role: "下", kind: "ポジション移行", from: "タートル",
    steps: walk(computeTurtlePoses, [
      [0, "亀になった相手の背中に胸をつけ、片腕を肩の上、片腕を脇の下から回して胸の前で握る。"],
      [0.5, "握りを保ったまま後ろへ体重をかけ、相手を引き起こす。"],
      [1, "後ろに座り込み、両足のかかとを相手の内ももに掛ける。バックコントロールの完成。"],
    ]),
  },
  {
    id: "half_guard_recovery", label: "ハーフガードからガードに戻す", role: "下", kind: "エスケープ", from: "ハーフガード",
    steps: walk(computeHalfGuardPoses, [
      [0, "ハーフガード。横を向き、相手の片脚を両脚で挟む。片腕を脇に差し、もう片腕で首を押して胸をつけさせない。"],
      [0.35, "腰を外へ逃がして相手との間にすき間を作る。"],
      [0.65, "外側の膝をそのすき間から相手の腰の前へ入れる。"],
      [1, "挟んでいた脚を抜き、両脚を相手の腰の後ろで組み直す。クローズドガードに戻る。"],
    ]),
  },
  {
    id: "upa", label: "ブリッジ返し（ウパ）", role: "下", kind: "エスケープ", from: "マウント（相手が上）",
    steps: walk(computeUpaPoses, [
      [0, "マウントを取られている。膝を立て、両手で相手の腰を押す。"],
      [0.3, "相手の片腕を抱え込み、同じ側の足も自分の足で外から押さえる。相手を胸まで引きつける。"],
      [0.52, "腰を高く突き上げ、腕と足を押さえた側の肩越しに転がる。", { moveMs: 700, holdMs: 300 }],
      [0.75, "相手が背中から落ち、自分が上になる。相手の脚の間に入った形。", { moveMs: 700, holdMs: 500 }],
      [1, "膝立ちになって上体を起こす。相手のクローズドガードの中から攻め直す。"],
    ]),
  },
  {
    id: "guard_pass", label: "ガードを開けてパスガード", role: "上", kind: "パスガード", from: "クローズドガード",
    steps: [
      step("両手を相手の腰に置き、背筋を伸ばして姿勢を作る。",
        scene(SLEEVES, { counterWindowOpen: true, leftHand: grip("HIP"), rightHand: grip("HIP") }), { moveMs: 500 }),
      step("腰を押さえたまま後ろに体重をかけ、相手の足をほどかせる。",
        scene({ ...UNLOCKED, ...SLEEVES }, { leftHand: grip("HIP"), rightHand: grip("HIP"), weightForward: -0.4 }),
        { via: unwrap(scene(SLEEVES, { counterWindowOpen: true, leftHand: grip("HIP"), rightHand: grip("HIP") }), scene({ ...UNLOCKED, ...SLEEVES }, { leftHand: grip("HIP"), rightHand: grip("HIP"), weightForward: -0.4 })) }),
      step("片膝を立てて前に圧をかけ、相手の脚を片側へ流す。",
        scene({ ...UNLOCKED, leftHand: grip("SLEEVE_R"), rightHand: reach("COLLAR_L") }, { passElapsedMs: 800, weightForward: 0.6, weightLateral: -0.6 }),
        // The legs are thrown aside first; only then does the weight come forward and across.
        // (The side is committed from the start, so the throw never changes direction.)
        { moveMs: 1100, via: settle(
          (u, t) => {
            const late = smooth(Math.max(0, (u - 0.3) / 0.7));
            return scene(UNLOCKED, { passElapsedMs: 800 * u, weightForward: -0.4 + 1.0 * late, weightLateral: -0.02 - 0.58 * late })(t);
          },
          scene({ ...UNLOCKED, leftHand: grip("SLEEVE_R"), rightHand: reach("COLLAR_L") }, { passElapsedMs: 800, weightForward: 0.6, weightLateral: -0.6 })) }),
      step("流した脚を越え、相手の横へ回り込む。",
        finish("PASS", { phase: 0.5 }), { moveMs: 900, via: through("PASS", "phase", 0, 0.5), holdMs: 300 }),
      step("胸を合わせ、枕と脇を取ってサイドコントロールで抑える。",
        finish("PASS", { phase: 1 }), { moveMs: 700, via: through("PASS", "phase", 0.5, 1), ...LAST }),
    ],
  },
]);

export function sequenceById(id: string): TechniqueSequence {
  return SEQUENCES.find((s) => s.id === id) ?? SEQUENCES[0]!;
}

export function sequenceDurationMs(seq: TechniqueSequence): number {
  return seq.steps.reduce((sum, s) => sum + s.moveMs + s.holdMs, 0);
}

export type SequenceSample = Readonly<{
  poses: ScenePoses;
  // The step being held or moved *into*.
  stepIndex: number;
  // True while blending between two steps.
  moving: boolean;
}>;


// Blending joint angles between two very different key poses (a half-turn,
// a roll) can swing a knee or foot through the mat mid-way. A body cannot do
// that — it rises over the limb instead — so lift the hips by the overshoot.
const MAT_CLEARANCE = 0.04;
function clearOfMat(pose: BodyPose, place: RigPlacement): BodyPose {
  const low = lowestJointY(pose, place);
  return low >= MAT_CLEARANCE ? pose : { ...pose, pelvisY: pose.pelvisY + (MAT_CLEARANCE - low) };
}

// Poses at `tMs` into the sequence (clamped to its last step, which keeps
// breathing). `clockMs` drives the poses' own idle motion.
export function sampleSequence(seq: TechniqueSequence, tMs: number, clockMs: number): SequenceSample {
  let start = 0;
  for (let i = 0; i < seq.steps.length; i += 1) {
    const s = seq.steps[i]!;
    const end = start + s.moveMs + s.holdMs;
    if (tMs < end || i === seq.steps.length - 1) {
      const into = tMs - start;
      const target = s.poses(clockMs);
      if (i === 0 || into >= s.moveMs) return { poses: target, stepIndex: i, moving: false };
      const from = seq.steps[i - 1]!.poses(clockMs);
      const raw = Math.max(0, into / s.moveMs);
      if (s.via !== undefined) {
        // Follow the solved path; ease out of the previous pose over the
        // first third so a small mismatch at its start never pops.
        const along = s.via(smooth(raw), clockMs);
        const w = smooth(Math.min(1, raw / 0.34));
        if (w >= 1) return { poses: along, stepIndex: i, moving: true };
        return {
          poses: {
            bottom: clearOfMat(lerpBodyPose(from.bottom, along.bottom, w), BOTTOM_PLACEMENT),
            top: clearOfMat(lerpBodyPose(from.top, along.top, w), TOP_PLACEMENT),
          },
          stepIndex: i,
          moving: true,
        };
      }
      const u = smooth(raw);
      return {
        poses: {
          bottom: clearOfMat(lerpBodyPose(from.bottom, target.bottom, u), BOTTOM_PLACEMENT),
          top: clearOfMat(lerpBodyPose(from.top, target.top, u), TOP_PLACEMENT),
        },
        stepIndex: i,
        moving: true,
      };
    }
    start = end;
  }
  return { poses: seq.steps[0]!.poses(clockMs), stepIndex: 0, moving: false };
}

// When step `index` has finished blending in — where a click on it seeks to.
export function stepStartMs(seq: TechniqueSequence, index: number): number {
  let t = 0;
  for (let i = 0; i < index; i += 1) t += seq.steps[i]!.moveMs + seq.steps[i]!.holdMs;
  return t + (index === 0 ? 0 : seq.steps[index]!.moveMs);
}
