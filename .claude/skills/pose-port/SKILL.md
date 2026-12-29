---
name: pose-port
description: 姿勢（キーポーズ）や技の動きを足す・直すときの手順。Web（TypeScript）で作って基準データを作り直し、同じ値を Unity の C# に写して絵で確かめる。pose.ts / BJJPose*.cs / sequences を触るときに使う。
---

# 姿勢と技の動きを足す・直す

**Web が正。** 値は Web で決め、C# には同じ値を写す。C# だけを直さない。
先に [unity_port_handoff_v1.md](../../../docs/design/unity_port_handoff_v1.md) と
[pose_review_workflow_v1.md](../../../docs/design/pose_review_workflow_v1.md) を読む。

## 手順

1. **Web**: `src/prototype/web/src/scene/pose.ts`（姿勢）、`sequences.ts`（技の流れ）を編集。
2. 基準データを作り直し、型を確かめる。
   ```bash
   cd src/prototype/web && npx vite-node tools/pose_golden.ts && npm run typecheck
   ```
   基準データは `src/prototype/unity/Assets/BJJSimulator/Tests/EditMode/Golden/pose_golden.json` に出る。
   技の文言や時間（`sequences.ts`）を変えたときは `npx vite-node tools/gen_sequence_data.ts` も実行する
   （`BJJSequenceData.cs` を作り直す）。
3. **C#**: `Runtime/Platform/BJJPose*.cs`（姿勢）、`BJJSequences.cs` / `BJJSequenceData.cs`（技の流れ）に同じ値を写す。
   関数名は Web の `computeXxxPoses` ↔ C# の `ComputeXxx` で対応する。
4. [unity-compile-check](../unity-compile-check/SKILL.md) → EditMode テスト（基準データとの突き合わせが入っている）。
   Unity を使えないレーンは `tools/csharp_check`。
5. **絵で確かめる**: Play で該当の技を出し、画面を撮って見る（[unity-play-verify](../unity-play-verify/SKILL.md)）。
   見る点は、手が握る場所に届いているか、足の置き場、体のめり込み、左右の取り違え。

## 落とし穴

- 左右: 下の選手の本人の左が +x（カメラ側）。カメラは真横から。
- 座標と腕・脚の届く長さは Web と C# で同じ定数を使う。片方だけ変えると基準データと合わなくなる。
- 技を足したら、極めの演出（`BJJFinishDirector.SequenceIdFor`）と手順（`BJJProtocol.cs`）にもつなぐ。
- 数値の合わせ込みに時間をかけすぎない。柔術として形が正しいかを先に見る。
