// PURE — the scripted situations the Pose Lab reviews. Each one pins the
// pose inputs (or a finish tableau) so the same picture can be discussed,
// corrected and re-checked. Ids are stable: saved feedback is keyed by them.

import {
  computeBackControlPoses,
  computeFinishPoses,
  computeGuardPullPoses,
  computeHalfGuardPoses,
  computeKneeOnBellyPoses,
  computeMountPoses,
  computeOpponentMountPoses,
  computeTurtlePoses,
  computeScenePoses,
  type BottomPoseInput,
  type FinishKind,
  type ScenePoses,
  type TopPoseInput,
} from "../scene/pose.js";

const IDLE = { state: "IDLE", target: null } as const;

export function bottomBase(overrides: Partial<BottomPoseInput>): BottomPoseInput {
  return {
    nowMs: 0, stamina: 1, guard: "CLOSED",
    leftHand: IDLE, rightHand: IDLE,
    leftFootState: "LOCKED", rightFootState: "LOCKED",
    hipAngle: 0, hipPush: 0, hipLateral: 0,
    gripStrengthL: 0, gripStrengthR: 0,
    windowOpen: false,
    ...overrides,
  };
}

export function topBase(overrides: Partial<TopPoseInput>): TopPoseInput {
  return {
    nowMs: 0, stamina: 1,
    leftHand: IDLE, rightHand: IDLE,
    postureBreakX: 0, postureBreakY: 0,
    weightForward: 0, weightLateral: 0,
    armExtractedL: false, armExtractedR: false,
    passElapsedMs: null,
    cutElapsedLMs: null,
    cutElapsedRMs: null,
    counterWindowOpen: false,
    ...overrides,
  };
}

export type LabScene = Readonly<{
  id: string;
  group: "基本姿勢" | "組み手" | "仕掛け" | "決まり形";
  label: string;
  // What a correct picture should show — the checklist the reviewer judges.
  check: string;
  bottom?: Partial<BottomPoseInput>;
  top?: Partial<TopPoseInput>;
  finish?: FinishKind;
  // A position with its own generator (standing, back control, mount).
  poses?: (tMs: number) => ScenePoses;
}>;

export const LAB_SCENES: readonly LabScene[] = Object.freeze([
  {
    id: "closed_guard_idle", group: "基本姿勢", label: "クローズドガード",
    check: "下は足首を相手の背中で組み、膝で胴を締める。上は正座に近い姿勢で背筋を立て、両手は相手の腰か胸。",
  },
  {
    id: "open_guard_feet_on_hips", group: "基本姿勢", label: "オープンガード（足を腰に当てる）",
    check: "下は足裏を相手の腰骨に当て、膝を曲げて距離を作る。上は前に体重をかけている。",
    bottom: { leftFootState: "UNLOCKED", rightFootState: "UNLOCKED", guard: "OPEN" },
    top: { weightForward: 0.5, leftHand: { state: "GRIPPED", target: "CHEST" }, rightHand: { state: "GRIPPED", target: "HIP" } },
  },
  {
    id: "side_control", group: "基本姿勢", label: "サイドコントロール",
    check: "上は胸を合わせて直角に乗り、枕と脇差しで固定。下は仰向けで肘を締めてフレームを作る。",
    bottom: { guard: "SIDE_CONTROL" },
  },
  {
    id: "standing", group: "基本姿勢", label: "立ち組み",
    check: "両者とも足裏全体でマットに立つ。下の選手（白）が襟と袖、相手が両襟を持つ。",
    poses: (t) => computeGuardPullPoses(t, 0),
  },
  {
    id: "back_control", group: "基本姿勢", label: "バックコントロール",
    check: "白が相手の背中につき、両足のかかとを相手の内ももに掛ける。片腕は肩の上、片腕は脇の下から胸の前で握る。",
    poses: (t) => computeBackControlPoses(t, 0),
  },
  {
    id: "mount_top", group: "基本姿勢", label: "マウント（白が上）",
    check: "白が相手の腹にまたがり、両膝をマットに着ける。下の相手は膝を立て、両手で腰を押す。",
    poses: (t) => computeMountPoses(t),
  },
  {
    id: "mount_bottom", group: "基本姿勢", label: "マウント（相手が上）",
    check: "相手が白の腹にまたがる。白は膝を立て、両手で相手の腰を押してフレームを作る。",
    poses: (t) => computeOpponentMountPoses(t, 1),
  },
  {
    id: "half_guard", group: "基本姿勢", label: "ハーフガード",
    check: "白は横を向いて相手の片脚を両脚で挟む。相手は胸を落として抑えにくる。白の片腕は脇に差し、もう片腕は首に当てる。",
    poses: (t) => computeHalfGuardPoses(t, 0),
  },
  {
    id: "turtle", group: "基本姿勢", label: "タートル",
    check: "相手が肘と膝をマットに着けて丸くなる。白はその背中に胸をつけ、腕を回して握る。",
    poses: (t) => computeTurtlePoses(t, 0),
  },
  {
    id: "knee_on_belly", group: "基本姿勢", label: "ニーオンベリー",
    check: "相手のすねが白の腹に乗り、反対の脚は外へ出して支える。相手の上体は起きている。白は両手でその膝を押す。",
    poses: (t) => computeKneeOnBellyPoses(t, 1),
  },
  {
    id: "exhausted", group: "基本姿勢", label: "スタミナ切れ",
    check: "両者とも呼吸が大きく、姿勢が落ちる。下は上体が床に沈む。",
    bottom: { stamina: 0.1 }, top: { stamina: 0.1 },
  },
  {
    id: "reach_collar", group: "組み手", label: "襟に手を伸ばす＋袖を持つ",
    check: "下の左手は相手の右襟へ伸び、右手は相手の左袖を握って引く。肘が開きすぎない。",
    bottom: { leftHand: { state: "REACHING", target: "COLLAR_R" }, rightHand: { state: "GRIPPED", target: "SLEEVE_L" }, gripStrengthR: 0.7 },
  },
  {
    id: "posture_broken", group: "組み手", label: "襟袖で姿勢を崩す",
    check: "下は襟と袖を引きつけ、上は頭が下がって背中が丸まる。上の手は床か相手の体に突く。",
    bottom: { leftHand: { state: "GRIPPED", target: "COLLAR_R" }, rightHand: { state: "GRIPPED", target: "SLEEVE_L" }, gripStrengthL: 1, gripStrengthR: 1 },
    top: { postureBreakX: 0.3, postureBreakY: 0.85 },
  },
  {
    id: "grip_cut", group: "組み手", label: "グリップを切る",
    check: "上が襟を持たれた側の手で、相手の手首を上から叩き切る動き。",
    bottom: { leftHand: { state: "GRIPPED", target: "COLLAR_R" }, gripStrengthL: 1 },
    top: { cutElapsedRMs: 450 },
  },
  {
    id: "pass_drive", group: "組み手", label: "パスの圧力",
    check: "上は片膝を立てて前へ圧をかけ、上体を低くする。下は足が解けている。",
    bottom: { leftFootState: "UNLOCKED", rightFootState: "UNLOCKED" },
    top: { passElapsedMs: 800, weightLateral: 0.6, weightForward: 0.6 },
  },
  {
    id: "entry_triangle", group: "仕掛け", label: "三角絞めの入り",
    check: "下は腰を高く上げ、片脚を相手の首の後ろへ運ぶ準備。上は姿勢が半分崩れている。",
    bottom: { windowOpen: true, windowTechnique: "TRIANGLE" }, top: { postureBreakY: 0.5 },
  },
  {
    id: "entry_hip_bump", group: "仕掛け", label: "ヒップバンプの入り",
    check: "下は片手を床に突いて上体を起こし、腰を相手にぶつける直前。",
    bottom: { windowOpen: true, windowTechnique: "HIP_BUMP" },
  },
  {
    id: "entry_scissor", group: "仕掛け", label: "シザースイープの入り",
    check: "下は横を向き、片方のすねを相手の腹に当て、もう片脚を床に沿わせる。",
    bottom: { windowOpen: true, windowTechnique: "SCISSOR_SWEEP" },
  },
  {
    id: "entry_omoplata", group: "仕掛け", label: "オモプラッタの入り",
    check: "下は腰を切って横向きになり、脚を相手の肩の上へ回す。",
    bottom: { windowOpen: true, windowTechnique: "OMOPLATA" }, top: { armExtractedL: true },
  },
  { id: "finish_triangle", group: "決まり形", label: "三角絞め", finish: "TRIANGLE",
    check: "下は肩をマットに着けて腰を高く上げる。片脚のすねが相手の首の後ろ、もう片脚の膝裏でその足首をロック。相手は膝をついたまま前に潰され、片腕だけが中に入る。" },
  { id: "finish_omoplata", group: "決まり形", label: "オモプラッタ", finish: "OMOPLATA",
    check: "上はうつ伏せに潰れる。下は半回転して相手の肩の横に座り、同じ方向を向いて脚を肩に掛け、背中越しに腰を抱える。" },
  { id: "finish_cross_collar", group: "決まり形", label: "十字絞め", finish: "CROSS_COLLAR",
    check: "足は組んだまま。下は両手を交差して深く襟を取り、肘を引いて絞める。上は胸が合うまで引きつけられ、両手をマットに突く。" },
  { id: "finish_scissor", group: "決まり形", label: "シザースイープ", finish: "SCISSOR_SWEEP",
    check: "上は横倒しになり、膝を抱えるように寝る。下は起き上がって相手の胸に両手を置き、上を取りにいく途中。" },
  { id: "finish_flower", group: "決まり形", label: "フラワースイープ", finish: "FLOWER_SWEEP",
    check: "シザースイープと左右反対に倒した形。振り上げた脚の表現はまだ入っていない。" },
  { id: "finish_hip_bump", group: "決まり形", label: "ヒップバンプ", finish: "HIP_BUMP",
    check: "下は後ろに突いた片手と両足で体を起こし、腰をぶつける。上は後ろに崩れ、片手をマットに突く。" },
  { id: "finish_pass", group: "決まり形", label: "パスガード成功", finish: "PASS",
    check: "上が脚を越えて横につき、サイドコントロールに収まる。下は両脚が反対側に流されている。" },
  { id: "finish_scissor_counter", group: "決まり形", label: "シザースイープを潰される", finish: "SCISSOR_COUNTER",
    check: "上は姿勢を立てて相手の両膝を押さえる。下は平らに潰され、腕が外に弾かれている。" },
  { id: "finish_triangle_stack", group: "決まり形", label: "三角を担がれて潰される", finish: "TRIANGLE_EARLY_STACK",
    check: "上がつま先立ちで前に圧をかけ、下は肩の上に丸められて膝が顔の方へ押し込まれる。" },
  { id: "finish_scramble", group: "決まり形", label: "ガードが開いて仕切り直し", finish: "SCRAMBLE",
    check: "下は起き上がって座り、上は片膝を立てて距離を取る。" },
]);

export function sceneById(id: string): LabScene {
  return LAB_SCENES.find((s) => s.id === id) ?? LAB_SCENES[0]!;
}

// `tMs` is the scene clock: idle time for live scenes, time since the
// technique resolved for finish tableaux.
export function computeLabPoses(scene: LabScene, tMs: number): ScenePoses {
  if (scene.poses !== undefined) return scene.poses(tMs);
  if (scene.finish !== undefined) return computeFinishPoses(scene.finish, tMs);
  return computeScenePoses(
    bottomBase({ ...scene.bottom, nowMs: tMs }),
    topBase({ ...scene.top, nowMs: tMs }),
  );
}
