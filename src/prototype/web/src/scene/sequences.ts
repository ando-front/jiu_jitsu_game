// PURE — technique sequences. A technique is not one pose but a chain of key
// poses for both bodies, each with a one-line explanation of what is being
// done and why. Playback walks the chain: hold a step, blend to the next.
//
// The key poses come from the same generators the game uses (scene poses for
// a given set of inputs, entry poses, finish tableaux), so a sequence stays
// consistent with what the simulation shows and inherits every correction
// made to those poses.

import {
  computeFinishPoses,
  computeMountPoses,
  computeScenePoses,
  lerpBodyPose,
  lowestJointY,
  BOTTOM_PLACEMENT,
  TOP_PLACEMENT,
  type BodyPose,
  type BottomPoseInput,
  type RigPlacement,
  type FinishKind,
  type ScenePoses,
  type TopPoseInput,
} from "./pose.js";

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

// A finish tableau frozen at a point of its own execution ramp: `at` = 0 is
// the mid-action keyframe, a large value the settled hold (still breathing).
function finish(kind: FinishKind, at: number): (tMs: number) => ScenePoses {
  return (tMs) => computeFinishPoses(kind, at > 0 ? at + tMs : 0);
}

export type SequenceStep = Readonly<{
  caption: string;
  poses: (tMs: number) => ScenePoses;
  // Time to blend into this step from the previous one, then to hold it.
  moveMs: number;
  holdMs: number;
}>;

export type TechniqueSequence = Readonly<{
  id: string;
  label: string;
  // Who performs it, and what kind of technique it is.
  role: "下" | "上";
  kind: "絞め・関節" | "スイープ" | "パスガード";
  from: string;
  steps: readonly SequenceStep[];
}>;

const step = (caption: string, poses: (tMs: number) => ScenePoses, moveMs = 700, holdMs = 1100): SequenceStep =>
  ({ caption, poses, moveMs, holdMs });

const UNLOCKED = { leftFootState: "UNLOCKED", rightFootState: "UNLOCKED" } as const;

export const SEQUENCES: readonly TechniqueSequence[] = Object.freeze([
  {
    id: "triangle", label: "三角絞め", role: "下", kind: "絞め・関節", from: "クローズドガード",
    steps: [
      step("足を組んだまま、相手の両袖をつかむ。", scene({ leftHand: grip("SLEEVE_R"), rightHand: grip("SLEEVE_L") }), 600),
      step("袖を引きながら脚で引きつけ、相手の姿勢を前に崩す。",
        scene({ leftHand: grip("SLEEVE_R"), rightHand: grip("SLEEVE_L") }, { postureBreakY: 0.8 })),
      step("足をほどいて両足を相手の腰に当て、自分の腰を横にずらして角度を作る。",
        scene({ ...UNLOCKED, leftHand: grip("SLEEVE_R"), rightHand: grip("SLEEVE_L"), hipLateral: 0.5 }, { postureBreakY: 0.55 })),
      step("片腕を押し出し、その側の脚を相手の肩の上へ振り上げる。",
        scene({ windowOpen: true, windowTechnique: "TRIANGLE", rightHand: grip("SLEEVE_L") }, { postureBreakY: 0.6, armExtractedR: true })),
      step("すねを首の後ろに回し、もう片方の膝裏で足首をロックする。", finish("TRIANGLE", 2000), 900),
      step("両膝を締め、頭を引きつけ、腰を上げて絞める。", finish("TRIANGLE", 2400), 400, 2200),
    ],
  },
  {
    id: "cross_collar", label: "十字絞め", role: "下", kind: "絞め・関節", from: "クローズドガード",
    steps: [
      step("片手を相手の襟の奥へ深く差し込む。", scene({ leftHand: grip("COLLAR_L") }), 600),
      step("襟を引いて相手の姿勢を前に崩す。", scene({ leftHand: grip("COLLAR_L") }, { postureBreakY: 0.8 })),
      step("もう片方の手を交差させて、反対側の襟を取りにいく。",
        scene({ leftHand: grip("COLLAR_L"), rightHand: reach("COLLAR_R"), windowOpen: true, windowTechnique: "CROSS_COLLAR" }, { postureBreakY: 0.85 })),
      step("両肘を脇に引きつけ、胸が合うまで相手を落として絞める。", finish("CROSS_COLLAR", 2000), 800, 2200),
    ],
  },
  {
    id: "omoplata", label: "オモプラッタ", role: "下", kind: "絞め・関節", from: "クローズドガード",
    steps: [
      step("袖と襟をつかみ、相手の姿勢を崩す。",
        scene({ rightHand: grip("COLLAR_R"), leftHand: grip("SLEEVE_R") }, { postureBreakY: 0.7 }), 600),
      step("相手の片腕を自分の腰の外へ流し、腰を切って横を向く。",
        scene({ ...UNLOCKED, leftHand: grip("SLEEVE_R"), hipLateral: 0.5, hipAngle: 0.5 }, { postureBreakY: 0.6, armExtractedR: true })),
      step("脚を相手の肩の上へ回し、肩を巻き込む。",
        scene({ windowOpen: true, windowTechnique: "OMOPLATA", leftHand: grip("SLEEVE_R") }, { postureBreakY: 0.75, armExtractedR: true })),
      step("半回転して相手の肩の横に起き上がり、背中越しに腰を抱える。前に体重をかけて肩を極める。",
        finish("OMOPLATA", 2000), 1300, 2200),
    ],
  },
  {
    id: "hip_bump", label: "ヒップバンプスイープ", role: "下", kind: "スイープ", from: "クローズドガード",
    steps: [
      step("クローズドガード。相手が姿勢を立て直して後ろに体重を戻す瞬間を待つ。", scene({}, { weightForward: -0.6 }), 600),
      step("足をほどき、片手を後ろに突いて一気に上体を起こす。",
        scene({ ...UNLOCKED, windowOpen: true, windowTechnique: "HIP_BUMP" }, { weightForward: -0.6 })),
      step("反対の腕を相手の肩の上から回し、腰を相手の胸にぶつける。", finish("HIP_BUMP", 0), 500, 500),
      step("相手を後ろに崩す。相手は片手をマットに突いてこらえる。", finish("HIP_BUMP", 2000), 500, 900),
      step("そのまま相手の上に乗り、マウントを取る。", (t) => computeMountPoses(t), 1100, 2200),
    ],
  },
  {
    id: "scissor_sweep", label: "シザースイープ", role: "下", kind: "スイープ", from: "クローズドガード",
    steps: [
      step("襟と袖をつかむ。", scene({ leftHand: grip("COLLAR_L"), rightHand: grip("SLEEVE_L") }), 600),
      step("足をほどき、腰を横に逃がして相手に対して斜めになる。",
        scene({ ...UNLOCKED, leftHand: grip("COLLAR_L"), rightHand: grip("SLEEVE_L"), hipLateral: 0.6, hipAngle: 0.3 })),
      step("片方のすねを相手の腹に当て、もう片方の脚をマットに沿わせる。",
        scene({ windowOpen: true, windowTechnique: "SCISSOR_SWEEP", leftHand: grip("COLLAR_L"), rightHand: grip("SLEEVE_L"), hipLateral: 0.5 })),
      step("襟と袖を引きながら、両脚をはさみのように交差させて相手を横に倒す。", finish("SCISSOR_SWEEP", 0), 450, 400),
      step("倒れた相手を追って起き上がり、上を取りにいく。", finish("SCISSOR_SWEEP", 2000), 700, 2200),
    ],
  },
  {
    id: "guard_pass", label: "ガードを開けてパスガード", role: "上", kind: "パスガード", from: "クローズドガード",
    steps: [
      step("両手を相手の腰に置き、背筋を伸ばして姿勢を作る。", scene({}, { counterWindowOpen: true, leftHand: grip("HIP"), rightHand: grip("HIP") }), 600),
      step("相手の足がほどける。", scene({ ...UNLOCKED }, { leftHand: grip("HIP"), rightHand: grip("HIP") })),
      step("片膝を立てて前に圧をかけ、相手の脚を片側へ流す。",
        scene({ ...UNLOCKED }, { passElapsedMs: 800, weightForward: 0.6, weightLateral: 0.6 })),
      step("脚を越えて横へ回り込む。", finish("PASS", 0), 700, 500),
      step("胸を合わせ、枕と脇を取ってサイドコントロールで抑える。", finish("PASS", 2000), 700, 2200),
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

const smooth = (u: number): number => u * u * (3 - 2 * u);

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
      const u = smooth(Math.max(0, into / s.moveMs));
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
