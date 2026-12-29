---
name: input-port
description: キーボードで足した操作を、コントローラー（パッド）とタッチ（画面のボタン）にも写す。新しいキー・新しい局面・新しいボタンを足したとき、案内の文にキー名を書いたときに使う。3 つの端末で同じ操作ができることを確かめるまでが手順。
---

# 操作をパッドとタッチに写す

操作はすべて「キー」を通る。パッドもタッチも、最後は同じ `Key` を押したことにする
（[BJJVirtualKeys.cs](../../../src/prototype/unity/Assets/BJJSimulator/Runtime/Platform/BJJVirtualKeys.cs)）。
ゲーム側は `BJJVirtualKeys.Down(Key.X)` だけを読む。**`Keyboard.current[...]` を直接読むコードを足さない**
（パッドとタッチで動かなくなる）。

## 手順

キーボードの操作を 1 つ足したら、同じコミットで次の 5 か所をそろえる。

1. **局面を決める**: `InputContext`（Standing / ClosedBottom / ClosedTop / OpenBottom / OpenTop /
   PinBottom / PinTop / SubmissionAttack / SubmissionDefend / Prompt / Paused / Ended）のどれで使うキーか。
   新しい局面なら enum に足し、`BJJGameManager.CurrentInputContext` で返す。
2. **パッド**: その局面の `…Pad` 表に `B(PadControl.○○, Key.△)` を 1 行足す。
   - 同じ局面の中でボタンが重ならないこと（表を上から読んで確かめる）。
   - Start = 一時停止（Esc）、Select = 簡単操作の切り替え（Tab）／一時停止中はメニュー、
     R3（右スティック押し込み）= おまかせ（イージーモード）は全局面で予約済み。使わない。
   - 空きが無いときは、その局面で使わないスティック方向（`LSUp` など）か十字キーに置く。
3. **タッチ**: その局面の `…Touch` 表に `T("ラベル", Key.△)` を足す。
   - ラベルは動きの名前（「袖」「切る」）。キー名は書かない。全角 5 文字まで。
   - 3 列で下の行から詰まる。表の先頭が上の行に来る。**1 局面 12 個まで**（スマホの画面で人物が隠れる）。
   - 方向の入力は `TouchStick` が返す 4 キー（矢印か WASD）。ボタンにしない。
   - イージーモードの「おまかせ」ボタンは、ボタンの並びの外（左隣の下段）に `BJJTouchControls.Layout` が描く。
     表には書かない。並びの中に入れると行がずれて、覚えた位置が変わってしまう（実際に壊した）。
4. **キーの名前**: 案内に出すキーは `Names` に入っていること（無ければ足す）。
5. **案内の文**: 画面に出す文にキー名をじかに書かない。
   - 手順ボード・応手: `ProtoStep.Key` / `ProtoAnswer.Key` にキーボードの名前（`"Q"`、`"Space / V"`、`"→+↑"`）を
     入れる。表示のとき `BJJVirtualKeys.Glyph` が端末に合わせて「LT」「袖」に読み替える。
   - それ以外の文: `BJJVirtualKeys.Tag("Q", "袖")`（キーボード「Q 袖」／パッド「LT 袖」／タッチ「袖」）、
     文中なら `Glyph("Space")`、決定の言い方は `ConfirmWord`。
   - 押し続ける動き（方向キー）と 1 回押す動きを分けて書く。イージーモードの「おまかせ」は
     `ProtoStep.Key` を読んで押すので、**ここが間違っていると おまかせ も間違う**。

## 確かめる

[unity-compile-check](../unity-compile-check/SKILL.md) のあと、[unity-play-verify](../unity-play-verify/SKILL.md) の
やり方で 3 つとも流す。足したキーが効いたことを、状態の変化（握った・技が始まった）で見る。

- **キーボード**: `QueueStateEvent(Keyboard.current, new KeyboardState(Key.△))`
- **パッド**: `InputSystem.AddDevice<Gamepad>()` → `new GamepadState().WithButton(GamepadButton.○○, true)` →
  終わったら `RemoveDevice`。案内の文がパッドの名前（「LT」）に変わることを画面で見る。
- **タッチ**: `BJJTouchControls.Force = true` と `BJJGui.ForceMobile = true` で画面のボタンを出し、
  スクリーンショットでボタンが人物と手順ボードに重なっていないことを見る。押すのは
  `BJJVirtualKeys.SetTouch(new List<Key>{ Key.△ }, Vector2.zero, true)` を毎フレーム。
- スマホに出す前に [webgl-build-lan](../webgl-build-lan/SKILL.md)（ヘッドレス Chrome のタップ位置は
  `tools/webgl_smoke.mjs` がボタンの並びから計算している。**列数やボタンの大きさを変えたらそこも直す**）。

## 報告に書くこと

端末ごとに ✅／❌。実機（本物のパッド・スマホ）で触っていないものは「エディタで入力を再現しただけ」と書く。

## 局面の途中でキーの意味が変わるとき

同じ局面でも、状況でキーの意味が変わることがある（例: オープンガードの下でパスされている間は A / S / D / Z / X / G が守りになる）。
そのときは `BJJVirtualKeys` に状況のフラグ（例: `Retaining`）を足し、`TouchTable` と `PadTable` がその状況用の表を返すようにする。
`BJJGameManager` がキーを読む箇所（`Down(Key.…)`）を全部 grep し、どの表にも無いキーが残っていないか必ず確かめる。
実際に、守りの 6 キーと「技を選ぶ」(N) がタッチの表に無く、案内に「A」「N」とキー名のまま出ていたことがある。
