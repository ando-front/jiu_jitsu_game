---
name: webgl-build-lan
description: Unity の WebGL ビルドを作り直し、Mac の LAN 配信（ポート 8790）に反映して、ヘッドレス Chrome で起動とタッチ操作を確かめる。スマホや別の端末で遊べる版を更新するときに使う。
---

# WebGL ビルドと LAN 配信

出力先は `~/GitHub/jjg-web-build`（iCloud の外）。配信はそのフォルダを直接見ているので、
**ビルドの前に中身を消さない**（上書きされる）。

## 手順

1. [unity-compile-check](../unity-compile-check/SKILL.md) を通し、Play を止める。
2. 開始時刻を控える: `date "+%Y-%m-%d %H:%M:%S"`
3. `mcp__UnityMCP__execute_code` で次を流す（`safety_checks=false`）。
   ```csharp
   BJJSimulator.EditorTools.BJJWebBuild.Build(); return "done";
   ```
   MCP の応答は時間切れや失敗の扱いで返ることがあるが、ビルドは進む。`delayCall` 経由にしない（始まらなかった）。
4. 70〜120 秒後に、できたかを確かめる。
   ```bash
   find ~/GitHub/jjg-web-build/Build -name "*.wasm.unityweb" -newermt "<開始時刻>"
   grep -a "BJJWebBuild:" ~/Library/Logs/Unity/Editor.log | tail -1
   ```
   `BJJWebBuild: Succeeded` と、開始時刻より新しい wasm があれば成功。
5. 配信が生きているか。
   ```bash
   curl -s -o /dev/null -w "%{http_code}\n" http://127.0.0.1:8790/index.html
   ```
   200 でなければ起動する（常駐させない。セッションのバックグラウンドで動かす）。
   ```bash
   cd ~/GitHub/jjg-web-build && exec /usr/bin/python3 -m http.server 8790 --bind 0.0.0.0
   ```
   `/usr/bin/python3` を使う。pyenv の python は Mac のファイアウォールで受信が通らない。
6. 起動と操作を確かめる。
   ```bash
   node tools/webgl_smoke.mjs <scratchpad の絶対パス> phone
   ```
   `web_phone_1〜4.png`（読み込み後 → 開始をタップ → スティック左 → メニューをタップ）を `Read` で見る。
7. ユーザーに `http://<Mac の IP>:8790/` の再読み込みを案内する。IP は `ipconfig getifaddr en0`。

## 注意

- ポート 8765 は別プロジェクトのサーバーが使っている。触らない。
- ビルドのログに `TypeDB: Class … was already registered` が出たら**使えないビルド**。
  `Library/BuildPlayerData/Player` と `Editor` に iCloud の複製（`TypeDb-All 2.json` など）が残っていて、
  Unity が古い複製のほうの型定義でシーンを書き出している。症状は起動時の
  「level0 is corrupted」や、WebGL 版でだけ公開フィールドが初期値にならないこと。
  `BJJWebBuild.Build()` は始めに複製を消すので、ログの `BJJWebBuild: Succeeded … 0 errors` を確かめる
  （複製が残っていたときは 2 万件を超える errors になる）。
- 実行中にコードから入れるだけの公開フィールドには `[System.NonSerialized]` を付ける
  （シーンに保存する必要がなく、上の事故の影響も受けない）。
- ヘッドレス Chrome の FPS（20 前後）は実機の目安にならない。実機の重さはユーザーに聞く。
- GitHub Pages などへの公開は、ユーザーの承認を取ってから。
- ビルドすると Unity のビルド対象が WebGL に切り替わったままになる。`ProjectSettings.asset` はコミットしない。
