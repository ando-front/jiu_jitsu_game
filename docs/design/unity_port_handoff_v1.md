# Unity 移植 引き継ぎ（Web → C#）v1

**作成**: 2026-12-28
**読む人**: Mac 上でこのリポジトリを開いた Claude Code（Unity MCP が使える環境）
**前提**: [pose_review_workflow_v1.md](./pose_review_workflow_v1.md) §6

## 1. 状況（2026-12-28 更新）

姿勢と技の作りは Web 版（`src/prototype/web/`）で進め、**その計算ロジックの C# への移植は
完了している**。Unity の無いクラウド環境で、純粋ロジックを .NET SDK でコンパイルし、Web 版の
基準データと突き合わせた（`tools/csharp_check`）。

| | 状態 |
|---|---|
| `BJJPose.cs`（接地、決まり形、手足のワールド座標解法、マウント） | 移植済み。基準データと一致 |
| `BJJPosePositions.cs`（立ち組み / バック / 相手のマウント / アメリカーナ / ニーオンベリー / ハーフ / タートル / タックル / ウパ） | 新規。基準データと一致 |
| `BJJSequences.cs` + `BJJSequenceData.cs`（技 16 本、再生） | 新規。基準データと一致 |
| 基準データとの一致 | 場面 58 / 58、技の流れ 192 / 192 サンプル |
| EditMode テスト（NUnit、Unity 無し） | 306 件通過（`BJJPoseRig` 依存の 6 件は除外） |
| **Unity でのコンパイル** | **未確認**。.NET 8 / C# 9 では通るが、Unity 6 では一度も通していない |
| `BJJPoseRig`（描画側） | 未着手。手足の角度の追従、見た目、技の再生の入口が無い |

**正は Web 版。** C# 側で独自に形を変えない。形を直すときは Web 側を直し、基準データを作り直して
C# を合わせる。

## 2. 最初にやること

1. `git lfs install && git lfs pull`（FBX は LFS。取得時はポインタのまま）。
2. Unity 6 (6000.0 LTS) で `src/prototype/unity/` を開く。Unity MCP（`.mcp.json`）が
   つながることを確認する。
3. **何も変える前に** コンパイルとテストを通す: `refresh_unity` → `read_console`、
   `run_tests`（EditMode）→ `get_test_job`。ここで初めて Unity のコンパイラを通る。
   想定される差:
   - 新規ファイル 4 つ（`BJJPosePositions.cs` / `BJJSequences.cs` / `BJJSequenceData.cs` /
     `Tests/EditMode/BJJSequencesTest.cs`）の `.meta` は手で作った。Unity が作り直しても構わない。
   - `BJJPose` を `partial` にした。`LimbSnapshot` に `BaseTarget` を足した。
   - ローカル関数、`float?`、タプル（`(float a, float b)[]`）、`out _` を使っている。
   - `BJJPoseTest.cs` の末尾 6 件は `#if !BJJ_NO_RIG` で囲んだ（Unity では有効）。
     接地で `BJJPoseRig` 側の期待値がずれて失敗する可能性がある。
4. Unity 無しの確認（任意。.NET 8 SDK があれば）:
   `cd tools/csharp_check && dotnet run`（基準データとの突き合わせ）、
   `cd tools/csharp_check/tests && dotnet test`（EditMode テスト）。

## 3. 残っている作業

### 単位 E-1: `BJJPoseRig` を新しい姿勢に追従させる
- 手足の角度チャンネル（肩 3 軸、股関節 3 軸）のばねを「近い側へ回す」形に
  （`blockman.ts` の `driveAngle` と同じ。IK の結果は ±π をまたぐ）。
- `BJJPoseRig` が持つ FK（`RigPose`）と、接地後の姿勢で絵が合うかを確認する。
  下の選手の肩がマットに着き、上の選手の膝とすねが着いていること。
- `BJJGameManager` → `BJJPoseRig` の入力で、守り手の手は `LimbSnapshot.BaseTarget` を使う
  ようになった（以前は `Target` に GripZone しか入らず、守り手の手は固定姿勢だった）。
  バインダ側で base zone を渡す。

### 単位 E-2: 見た目
- `blockman.ts` の見た目（上下同色の道着、帯と結び目、襟、髪、顔、素手素足）を `BJJPoseRig` に。

### 単位 E-3: 技の流れを Unity で再生する
- `BJJSequences.Sample(seq, tMs, clockMs)` を毎フレーム呼び、`BJJPoseRig` に流す再生コンポーネント
  と、Editor メニュー（`BJJ → Technique Sequences` など）。解説文は `SequenceStep.Caption`。
- ゲーム本体（`BJJGameManager`）へのつなぎ込みは Web 側（`main.ts`）もまだなので、後回しでよい。

### Web 側を変えたとき
- `cd src/prototype/web && npx vite-node tools/pose_golden.ts`（基準データ）と
  `npx vite-node tools/gen_sequence_data.ts`（技の文言と時間 → `BJJSequenceData.cs`）を実行し、
  C# を合わせて `tools/csharp_check` で一致を確認する。

## 4. 突き合わせの方法

`Assets/BJJSimulator/Tests/EditMode/Golden/pose_golden.json` に、Web 版の計算結果が入っている
（29 場面 × 2 時刻、16 技 × 12 時刻、両者の全関節 34 値。場面ごとに入力・決まり形・生成関数の
どれで作ったかも持つ）。`tools/csharp_check/Program.cs` がこれを読み、C# の結果と比べる:

- 許容差 2e-3。手足の角度（`shoulderPitch/Roll/Yaw`、`hipPitch/Yaw/Roll`）は 2π の剰余で比べる。
- `dotnet run -- -v` で食い違った値を表示、`dotnet run -- <場面 id>` で 1 件だけ詳しく見る。
- Unity の中で同じ確認をしたい場合は、この JSON を読む EditMode テストを足す
  （Unity には `System.Text.Json` が無いので、読み込み方は要検討）。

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
