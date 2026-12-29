# 並行作業の分担（レーン）v1

**作成**: 2026-12-29
**読む人**: このリポジトリで新しく始まる Claude Code のセッション（ローカル・クラウドとも）
**幹のブランチ**: `claude/procedural-keypose`

複数のセッションが同時に別の拡充を進めるための取り決め。**自分のレーンの表にあるファイルだけを変える。**
ほかのレーンのファイルを直す必要が出たら、変えずに PR の説明に「幹で要る変更」として書く。

## 1. 制約

- **Unity Editor は 1 つだけ**（Mac mini、Unity MCP はポート 8081）。Unity MCP・シーン・`.meta`・
  Play での確認を使えるのは **レーン A のセッションだけ**。ほかのレーンは Unity を開かない。
- **C# は Unity が無いとコンパイルできない**（`dotnet` は入っていない）。レーン B・C は Web（TypeScript）を
  正として書き、同じ内容を C# に写す。コンパイルと EditMode テストは、幹に入ったあとレーン A が通す。
- **元のリポジトリは iCloud 同期のパス**にある。そこでは `git stash`・`rsync`・常駐を使わない。
  ローカルで 2 つ目以降のセッションを開くときは、iCloud 外（`~/GitHub`）に別のクローンを作る（§4）。
- FBX（118 本）は Git LFS。Unity を使わないレーンは実体を落とさない（§4 のスクリプトがそうする）。
- コミットに入れないもの: `ProjectSettings.asset`、`unity.slnx`、名前に ` 2` / ` 4` が付いた複製アセット。

## 2. レーン

| レーン | 内容 | 変えてよいファイル | 確認の手段 | 動かす場所 |
|---|---|---|---|---|
| **A. Unity** | 画面・人型・道着・HUD・試合の進行・実キー入力の確認。ほかのレーンの C# のコンパイル | `src/prototype/unity/` のうち `Runtime/Platform/`、`Runtime/Render/`、`Runtime/UI/`、`Editor/`、`Assets/Scenes/` | Unity MCP（コンパイル、描画、EditMode テスト） | 元のリポジトリ（Mac mini） |
| **B. ルールと AI** | 判断窓・握り・崩し・AI・手順（技の追加、釣り合いの調整） | `web/src/state/`、`web/src/ai/`、`web/src/input/`、`web/tests/`、`unity/.../Runtime/State/`、`Runtime/AI/`、`Runtime/Input/`、`Tests/EditMode/`、設計書（`state_machines`・`opponent_ai`・`protocol_layer`・`match_rules`・`input_system*`） | `npm run typecheck`、`npx vitest run`、AI 同士 60 回の集計（§5） | クラウド または `~/GitHub` のクローン |
| **C. 姿勢と技の動き** | 技の形の修正、新しい技の決まり形（例: フラワースイープ） | `web/src/scene/pose*.ts`、`web/src/scene/sequences.ts`、`web/tools/`、基準データ、`unity/.../Runtime/Platform/BJJPose*.cs`、`BJJSequences.cs`、`BJJSequenceData.cs` | `npx vite-node tools/pose_golden.ts`、`npx vitest run`、`tools/seq_sheet.ts` の画像 | クラウド または `~/GitHub` のクローン |
| **D. Web の試合の層** | 試合・立ち技・得点・極めの攻防・手順ボード・簡単操作を Web 版に移す（いまは Unity だけ） | `web/src/match/`（新規）、`web/src/main.ts`、`web/index.html`、`web/src/scene/` のうち HUD | `npm run dev` で画面、`npx vitest run` | クラウド または `~/GitHub` のクローン |
| **E. 文書と M0** | 引き継ぎ書・README・進み具合の更新、M0 の紙の試作の資料 | `docs/`（B が持つ設計書を除く）、`README.md`、`src/prototype/unity/README.md` | 読み合わせ | クラウド |

ぶつかりやすい所と、その扱い:

- `BJJGameManager.cs`・`BJJInputProvider.cs` は **A だけ**が変える。B が新しいキーや状態を足したときは、
  純粋な側（`SimpleKeys.cs` など）まで書き、つなぎ込みは PR の説明に書いて A に渡す。
- `web/src/state/game_state.ts` と `opponent_ai.ts`（と C# の対）は **B だけ**。D は読むだけ。
- 基準データ（`pose_golden`）を作り直すのは **C だけ**。
- `CLAUDE.md` とこの文書は幹（A）で直す。

## 3. ブランチと取り込み

1. 幹の最新から切る: `git fetch origin && git switch -c lane/<レーン名>-<内容> origin/claude/procedural-keypose`
2. 小さく区切ってコミットする。日本語のコミットメッセージ。
3. 区切りごとに `git fetch origin && git rebase origin/claude/procedural-keypose` してからプッシュし、
   **幹に向けた PR** を作る（`main` ではない）。PR の説明に、変えたこと・確かめたこと・幹で要る変更を書く。
4. 取り込み（マージ）は A のセッションか人が行う。B・C の PR は、A が Unity でコンパイルと
   EditMode テストを通してから入れる。

## 4. ローカルで 2 つ目以降のセッションを開く

```sh
tools/new_lane.sh rules-flower      # → ~/GitHub/jjg-rules-flower に lane/rules-flower を用意する
code ~/GitHub/jjg-rules-flower      # そのフォルダで Claude Code を開く
```

スクリプトは iCloud 外に `git clone` し（FBX の実体は落とさない）、幹からレーンのブランチを切り、
`src/prototype/web` で `npm install` まで行う。クラウド（claude.ai/code のプロジェクト）なら
クローンは要らない。ブランチを切るところ（§3 の 1）から始める。

## 5. 釣り合いの基準（2026-12-29、幹）

レーン B が AI やルールを変えたときに比べる数字。AI 同士 60 回、1 回は最長 90 秒。

| 終わり方 | Web | Unity |
|---|---|---|
| 十字絞め（極めの攻防に入る） | 27 | 27 |
| ヒップバンプ | 17 | 15 |
| パスガード | 8 | 9 |
| シザースイープ | 2 | 2 |
| 三角絞め | 2 | 2 |
| オモプラッタ | 2 | 2 |
| 時間切れ | 2 | 3 |

人間の台本操作（簡単操作、各 30 回、相手は AI）: シザースイープ 23 / パスされる 7、
三角絞め 19 / パスされる 11、オモプラッタ 15 / ヒップバンプ 10 / パスされる 5、十字絞めは 30 回とも形に入る。

集計のスクリプトは残していない（作業用フォルダで書いて捨てた）。要るときは
`initialGameState` → `opponentIntent`（両側）→ `stepSimulation` を 60 fps で回し、
`TECHNIQUE_CONFIRMED` と `SESSION_ENDED` を数える。開始時刻は `5000 + 回数 × 7919`。

## 6. 各レーンの始め方（セッションに最初に渡す文）

どのレーンも、最初に `CLAUDE.md` とこの文書を読む。

- **A**: 「レーン A（Unity）。`docs/design/unity_port_handoff_v1.md` を読み、開いている PR を Unity で
  コンパイルして取り込む。そのあと ＜やりたいこと＞。」
- **B**: 「レーン B（ルールと AI）。`docs/design/protocol_layer_v1.md` と `opponent_ai_v1.md` を読み、
  ＜やりたいこと。例: 十字絞めへのカウンターを足す／フラワースイープの手順を足す＞。設計書を先に直し、
  Web と C# の両方に入れ、§5 の数字と比べて報告する。」
- **C**: 「レーン C（姿勢と技の動き）。`docs/design/pose_review_workflow_v1.md` を読み、
  ＜やりたいこと。例: フラワースイープの決まり形を作る＞。Web を正として C# に写し、基準データを作り直す。」
- **D**: 「レーン D（Web の試合の層）。`docs/design/match_rules_v1.md` と `protocol_layer_v1.md` を読み、
  Unity の `BJJMatch.cs`・`BJJSubmission.cs`・`BJJProtocol.cs`・`SimpleKeys.cs` を Web に移す。」
- **E**: 「レーン E（文書）。`docs/design/unity_port_handoff_v1.md` と `stage2_port_progress.md` を、
  `git log` といまのコードに合わせて更新する。」
