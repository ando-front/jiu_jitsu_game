---
name: unity-compile-check
description: Unity の C# を編集したあと、Unity MCP 経由でコンパイルを走らせ、Editor.log からエラーの有無を読む。src/prototype/unity/ のスクリプトを変えたら Play やテストの前に必ず使う。
---

# Unity のコンパイル確認

Unity を使えるのはレーン A（幹のセッション）だけ。ほかのレーンは `tools/csharp_check` を使う
（[parallel_workstreams_v1.md](../../../docs/design/parallel_workstreams_v1.md)）。

## 手順

1. Play 中なら止める。Play 中にコンパイルさせない。
   `mcp__UnityMCP__manage_editor(action="stop")`
2. コンパイルを要求する。
   `mcp__UnityMCP__refresh_unity(compile="request", scope="all", mode="force")`
3. 28〜32 秒待って Editor.log の末尾を読む。
   ```bash
   sleep 30; tail -c 60000 ~/Library/Logs/Unity/Editor.log | grep -a "error CS\|Tundra build" | tail -3
   ```
4. 読み方:
   - 最後の行が `Tundra build success` → 成功。
   - `error CS…` が最後の `Tundra build` より後ろにある → 失敗。その行を直して 1 からやり直す。
   - どちらも無い → まだ終わっていない。10 秒待って読み直す。

## 注意

- `read_console` は古いエラーが残ることがある。成否は Editor.log の最後の `Tundra build` 行で決める。
- MCP のツールのスキーマが読み込まれていなければ、先に
  `ToolSearch("select:mcp__UnityMCP__refresh_unity,mcp__UnityMCP__manage_editor")`。
- EditMode テストは区切り（コミット前）に 1 回でよい（PoC はスピード優先）。
  `mcp__UnityMCP__run_tests(mode="EditMode", include_failed_tests=true)` → `get_test_job(job_id, wait_timeout=60)`。
