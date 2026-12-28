# Unity 移植 引き継ぎ（Web → C#）v1

**作成**: 2026-12-28
**読む人**: Mac 上でこのリポジトリを開いた Claude Code（Unity MCP が使える環境）
**前提**: [pose_review_workflow_v1.md](./pose_review_workflow_v1.md) §6

## 1. 状況

2026-12-27〜28 に、姿勢と技の作りを Web 版（`src/prototype/web/`）で大きく進めた。
この作業はクラウド環境で行ったため **C# は一度もコンパイルしていない**。Unity 側
（`src/prototype/unity/`）は 6 月の状態に数値を 3 か所写しただけで、Web 版と大きく離れている。

| | Web（TypeScript） | Unity（C#） |
|---|---|---|
| 姿勢の基準 | 下の選手は肩がマットに着く（接地済み） | 肩が 30〜50cm 浮いた旧基準 |
| 決まり形 | 10 種、手足をワールド座標で解く | 旧来の角度直書き。三角だけ 12/27 の数値 |
| 技の流れ | 16 本（`sequences.ts`） | 無い |
| ポジション | 立ち組み / バック / マウント 2 種 / ニーオンベリー / ハーフ / タートル 等 | 無い |
| キャラ | 道着・帯・髪・顔つきの人形 | `BJJPoseRig` の旧人形 |
| テスト | 348 件通過 | 6 月時点のまま（未実行） |

**目標**: C# を Web 版と同じ結果にする。正は Web 版。C# 側で独自に形を変えない。

## 2. 最初にやること

1. `git lfs install && git lfs pull`（FBX は LFS。取得時はポインタのままの可能性がある）。
2. Unity 6 (6000.0 LTS) で `src/prototype/unity/` を開く。Unity MCP（`.mcp.json`）が
   つながることを確認する。
3. **何も変える前に** コンパイルとテストを一度通す: `refresh_unity` → `read_console`、
   `run_tests`（EditMode）→ `get_test_job`。12/27 に写した数値（サイドコントロール、
   三角絞め、オープンガード、`NudgeLeg`、`BottomLegPose` の引数追加）でコンパイルエラーや
   テスト失敗が出たら、まずそれを直す。ここが出発点。
4. Web 側の確認: `cd src/prototype/web && npm ci && npm run test:run`（348 件）。

## 3. 移植の順序

小さく分け、**1 単位ごとにコンパイルとテストを通してからコミット**する。

### 単位 A: 接地（`pose.ts` の "Grounding" 以降の基準変更）
- `SUPINE_LOCKED_PITCH` / `SUPINE_UNLOCKED_PITCH`、`LEG_DIR_LOCKED` / `LEG_DIR_UNLOCKED` の新値、
  `rebaseDir` / `lockedDir`、`ATTACK_REST_FLAT`、`ATTACK_ZONE_REACH`（ピッチが 0.60 深い）、
  `DEFENSE_REST`、`WindowEntry.pelvisPitch`、三角とヒップバンプの入り。
- `computeBottomPose`: `pelvisY` / `pelvisPitch` / `torsoPitch` の式、`openShield`、休めの腕。
- `computeTopPose`: `kneelLeg` / `steppedLeg` / `topLegs`、`pelvisY` 0.44、`torsoPitch` 0.26、
  `pelvisZ` の `pbY * 0.12`。
- `computeScenePoses`: `solveScenePoses`（crunch / fold）、`reachShortfall`、
  `CLOSED_GUARD_CLOSENESS`、オープンガード時の `sink`。最大 3 回解く。

### 単位 B: ワールド座標の手足解法と決まり形
- `hipWorld` / `legFromWorld` / `legAim` / `legReach` / `armReach` / `kneelUnder` / `topZ`、
  `lowestJointY`。
- `computeFinishPoses(kind, tMs, stage)` と `FinishStage`（`phase` / `lock` / `tight` / `turn`）。
- `computeSideControlTopPose(nowMs, arrive)`（手足をワールド座標で解く）。
- `computeMountPoses`。

### 単位 C: 補間と技の流れ
- `lerpBodyPose`（手足の角度は近い側へ）。
- `sequences.ts` 全体 → 新規 `BJJSequences.cs`（`SequenceStep` / `via` / `sampleSequence` /
  `clearOfMat` / `walk`）。
- `BJJPoseRig`: 手足の角度チャンネルを `driveAngle` 相当に（±π またぎで一回転しない）。

### 単位 D: ポジション
- `computeGuardPullPoses` / `computeBackControlPoses` / `computeOpponentMountPoses` /
  `computeAmericanaPoses` / `computeKneeOnBellyPoses` / `computeHalfGuardPoses` /
  `computeTurtlePoses` / `computeTakedownPoses` / `computeUpaPoses`、補助の `plusXSide` 等。

### 単位 E: 見た目と再生
- `blockman.ts` の見た目（上下同色の道着、帯、襟、髪、顔、素手素足）を `BJJPoseRig` に。
- 技の流れを Unity で再生する入口（Editor メニュー `BJJ → Technique Sequences` など）。
  ゲーム本体（`BJJGameManager`）へのつなぎ込みは Web 側（`main.ts`）もまだなので、後回しでよい。

## 4. 突き合わせの方法（重要）

`Assets/BJJSimulator/Tests/EditMode/Golden/pose_golden.json` に、Web 版の計算結果が入っている
（29 場面 × 2 時刻、16 技 × 12 時刻、両者の全関節 34 値）。作り直すときは
`cd src/prototype/web && npx vite-node tools/pose_golden.ts`。

EditMode テストを書き、C# の結果をこのデータと比べる:
- 許容差は 2e-3 程度（`float` と `double` の差）。
- 手足の角度（`shoulderPitch/Roll/Yaw`、`hipPitch/Yaw/Roll`）は **2π の剰余で**比べる。
- 場面の入力は `src/prototype/web/src/lab/scenes.ts` の `LAB_SCENES`、技は
  `sequences.ts` の `SEQUENCES`。C# 側に同じ入力表が要る。
- 単位 A が終わると `closed_guard_idle` など基本姿勢が一致し、B で `finish_*`、C・D で
  `sequences` が一致していく。**一致した数を進捗として記録する。**

絵の確認は `manage_camera` の screenshot。Web 側は `npm run lab` で同じ場面を表示できる。

## 5. 落とし穴

- **オイラー角の順序は XYZ**（`R = Rx(pitch)·Ry(yaw)·Rz(roll)`）。C# 側は
  `Matrix3.EulerXYZ` が同じ順序。`Quaternion.Euler`（ZXY）を使わない。
- 下の選手のリグは Y 軸に π 回っている（`BOTTOM_PLACEMENT.yawPi`）。骨盤の x/z オフセットは
  ワールド座標のまま。
- 左脚・左腕は右の鏡像。ワールド方向を体の座標に戻すとき x の符号を反転する（`legFromWorld`）。
- IK の結果は `atan2` 由来で ±π をまたぐ。補間もリグのばねも「近い側へ回す」必要がある。
- 寝た体では骨盤の **ロール**が「鉛直まわりの回転」（オモプラッタの回転、後ろ向きに座る姿勢）、
  **ヨー**が「背骨まわりの回転」（ウパの寝返り）になる。`pelvisRoll = π` の姿勢は
  ピッチが −π を越えて進む（`-Math.PI - 0.55` など）。値を 2π で正規化しない。
- 転がると手足の左右がワールド上で入れ替わる。`computeUpaPoses` の目標は
  リグの左右ごとに始点と終点を持つ。
- `kneelUnder` や低い腰では脚が長すぎて膝がマットを抜ける。各関数の末尾で
  `lowestJointY` を見て腰を持ち上げている（`sunk`）。省かない。
- C# の `struct` は値渡し。TS の `Draft`（書き換え可能なオブジェクト）を写すとき、
  `Object.assign(top, kneelUnder(...))` のような箇所で代入漏れが起きやすい。
- 6 月の移植で C# 側の状態は `GripZone` のみ保持し、守り手の base zone アンカーが
  一部無い（`stage2_port_progress.md` 参照）。golden と合わない場面はまずここを疑う。

## 6. 終わったら

- `docs/design/stage2_port_progress.md` を更新する（最終更新が 5/9 のまま）。
- `pose_review_workflow_v1.md` §6 の「未対応」から Unity の項目を消す。
- ブランチ `claude/procedural-keypose` を push し、`feat/humanoid-gi-gameplay`（PR #50）との
  関係を整理する。このブランチは PR #50 の先頭から分岐している。
