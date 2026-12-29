---
name: unity-play-verify
description: Unity の Play モードでゲームを実際に動かして確かめる。モードと役割を選んで始め、実キー（またはパッド）の入力を再現し、状態をログに書き、画面を撮る。入力・HUD・試合の流れを変えたあと「動いた」と言う前に使う。
---

# Play モードでの動作確認

先に [unity-compile-check](../unity-compile-check/SKILL.md) を通す。

## 手順

1. `mcp__UnityMCP__manage_editor(action="play")`
2. `mcp__UnityMCP__execute_code`（`compiler="codedom"`, `safety_checks=false`）で
   [drive_keys.cs](drive_keys.cs) を土台にしたコードを流す。`EditorApplication.update` に
   コールバックを足して毎フレーム動かし、すぐ `"started"` を返す形にする（待つコードを書かない）。
3. `sleep` で待ち、ログ（scratchpad のテキスト）と画像（`Read` で開く）を見る。
4. `mcp__UnityMCP__manage_editor(action="stop")`

## 開始のしかた

```csharp
mgr.SetModeIndex(n);      // 下の表
life.CycleRole(1);        // 目的の役割になるまで（Bottom / Top / Spectate）
life.DismissPrompt();     // 開始
```

| n | モード |
|---|---|
| 0 | 練習（寝技から） |
| 1 | 練習（立ち技から・時間無制限） |
| 2 | チュートリアル 1　クローズドガードの技（下に固定） |
| 3 | チュートリアル 2　握りを切る・パスガード（上に固定） |
| 4 | チュートリアル 3　オープンガードの技（下に固定） |
| 5 | チュートリアル 4　オープンガードのパス（上に固定） |
| 6 | チュートリアル 5　抑え込みから逃げる（下に固定） |
| 7 | チュートリアル 6　抑え込みから攻める（上に固定） |
| 8 | チュートリアル 7　立ち技（白に固定） |
| 9〜13 | 試合 白・青・紫・茶・黒 |

イージーモード（おまかせボタン、相手は半分の強さ）は既定でオン。確かめる対象に合わせて `mgr.SetEasy(true/false)` を
開始の前に呼ぶ（釣り合いの数字を測るときは必ず false）。おまかせは `Key.Enter` を押し続けると再現できる。

番号は `BJJGameManager.ModeCount / TutorialIndex / FirstMatchIndex` が正。モードを足したらこの表も直す。

特定の局面から始めたいときは、非公開メソッドをリフレクションで呼ぶ:
`EnterGround(bool)`、`EnterPin(PinPosition,int)`、`StartSubmission(Technique,bool)`。

## 入力の再現

- **キーボード**: `InputSystem.QueueStateEvent(Keyboard.current, new KeyboardState(keys))` を毎フレーム。
  その前に `InputSystem.settings.backgroundBehavior = IgnoreFocus` と
  `editorInputBehaviorInPlayMode = AllDeviceInputAlwaysGoesToGameView` にし、**終わったら必ず元に戻す**。
- **パッド**: `var pad = InputSystem.AddDevice<Gamepad>();` →
  `QueueStateEvent(pad, new GamepadState().WithButton(GamepadButton.X, true))` → 終わったら `RemoveDevice(pad)`。
- 連打は `(frame / 5) % 2 == 0` のときだけキーを入れる。
- 立ち技の袖（Q）と襟（W）は切り替え式。手を伸ばしている 0.35 秒の間にもう一度押すと引っ込める。
  自動操作では 1 回押したら 0.9 秒空ける（連打すると永遠に握れない）。

## codedom の制約（C# 6）

- `UnityEngine.Object.FindFirstObjectByType<…>()` のように `UnityEngine.Object` を明記する。
- enum は `.ToString()` して文字列で比べる。
- ファイルに書く・リフレクションを使うコードは `safety_checks=false`。
- 文字列補間 `$""`、`out var`、タプルは使えない。

## 見るもの

- 状態: `life.CurrentPhase`、`mgr.CurrentGameState`、`mgr.CurrentNotice.Title`、`mgr.Match`、
  `ProtocolOps.BottomLines(mgr.CurrentGameState)`（手順の進み）。
- 画面: `ScreenCapture.CaptureScreenshot("<scratchpad>/x.png")`。HUD（IMGUI）も写る。
- カメラは真横（+x 側から）。画面右が +z。下の選手の本人の左が +x（カメラ側）。

## 報告

実キーで確かめたこと・リフレクションで飛ばしたこと・確かめていないことを分けて書く。
