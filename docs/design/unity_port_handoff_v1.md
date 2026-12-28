# Unity 移植 引き継ぎ（Web → C#）v1

**作成**: 2026-12-28
**読む人**: Mac 上でこのリポジトリを開いた Claude Code（Unity MCP が使える環境）
**前提**: [pose_review_workflow_v1.md](./pose_review_workflow_v1.md) §6

## 1. 状況（2026-12-28 夜 更新）

姿勢と技の作りは Web 版（`src/prototype/web/`）で進め、C# に写す。**Unity 6000.4.4f1 でコンパイルが
通り、人型モデル（Mixamo Y Bot）2 体が姿勢の計算どおりに動く**ところまで来ている。

| | 状態 |
|---|---|
| 姿勢計算（`BJJPose.cs` / `BJJPosePositions.cs` / `BJJPoseGuards.cs`） | 移植済み。基準データと一致 |
| 技の流れ（`BJJSequences.cs` + `BJJSequenceData.cs`） | 21 本。腕十字、エックスガード、シングルエックス（スイープ / アキレス腱固め）、ベリンボロを追加 |
| 基準データとの一致 | 場面 58、技の流れ 252 サンプル |
| テスト | Web 348 件、Unity EditMode 314 件が通過（12/28） |
| `BJJPoseRig` | 単位 E-1 済み（角度のばね、接地、`ApplyPosesImmediate`） |
| `BJJHumanoidPoseBinder` | リグの関節を Humanoid の骨に写す。手の握り、マットに置く手まで対応 |
| `BJJ → Technique Sequences` | 再生ウィンドウ。Edit モードでも人型で確認できる |
| シーン `BJJ.unity` | `BJJ_GameManager` に `BJJPoseRig` + `BJJHumanoidPoseBinder` + `BJJGiDresser`。カメラは横から |
| 道着（`BJJGiDresser`） | **未完**。体のメッシュを膨らませた布 + 帯。筋肉の凹凸が出て、襟と裾が読み取れない |

**正は Web 版。** C# 側で独自に形を変えない。形を直すときは Web 側を直し、基準データを作り直して
C# を合わせる。

**PoC なのでスピード優先。** テストの作り込みと全件実行は区切りのときだけ。確認はコンパイルと、
Unity MCP で描画した画像・関節の数値で行う。

### 次にやること（決まっていないものを含む）
- **道着**: 道着を着た Humanoid モデルに入れ替えるか、今の素体のまま襟と裾を作るか。ユーザーの判断待ち。
- エックスガード、シングルエックスの後半（相手が倒れて自分が起きる場面）は位置関係が粗い。
- 裸絞めで、絞める腕が首に巻き付いて見えない（Web 側の姿勢データ）。
- 親指は動かしていない。体格はリグに合わせて伸縮している（胴 +25%、すね −15%）。
- 背景が真っ黒でマットが無い。カメラは設計書の「肩越し」ではなく横から。
- 保留: 守り手の手の base zone（Web の `main.ts` が先）、重心移動の揺れ、古い
  `BJJAvatarBinder` / `BJJAnimatorBinder` を外すか。

### Unity を触るときの注意（今回はまったもの）
- Unity MCP はポート **8081**（8080 は別のアプリが使っている）。
- **技のプレビュー中にシーンを保存しない。** 人型の全部の骨が書き込まれる。保存直前に戻す処理は
  入れてあるが、`git diff --stat Assets/Scenes/BJJ.unity` が数十行を超えたら戻す。
- 再コンパイルの直後に Unity が Play モードに入っていることがある（原因不明）。Edit モードの
  作業の前に止まっていることを確かめる。
- 仰向けの体を水平に回すのは `pelvisRoll`（`pelvisYaw` は寝返り）。
- 道着や人型のシェーダーは Standard。`Universal Render Pipeline/Lit` を `Shader.Find` すると描けない。
- Web 側は `npm install` が要る。棒人形の一覧は
  `npx vite-node tools/seq_sheet.ts <出力.png> <生成関数名> <段階...>`。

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

単位 E-1（リグの追従）と E-3（技の再生）は済み。E-2（棒人形の見た目）は、人型モデルに
切り替えたのでやらない。残りは §1 の「次にやること」。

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
