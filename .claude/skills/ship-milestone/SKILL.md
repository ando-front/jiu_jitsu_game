---
name: ship-milestone
description: 区切りごとのコミット・プッシュ・main への反映。入れてはいけないファイルを避けて必要なものだけを add し、日本語のメッセージでコミットして、作業ブランチと main に push する。ユーザーが「コミットプッシュして」と言ったとき、または依頼の 1 項目が確認まで終わったときに使う。
---

# 区切りのコミットと main への反映

## 前提

- 幹のブランチは `claude/procedural-keypose`。既定ブランチは `main`。
- リポジトリは iCloud 同期のパスにある。**`git stash`・`rsync` を使わない。Unity を開いたままブランチを切り替えない。**

## 手順

1. `git status --short` を見る。
2. **パスを指定して add する。`git add -A` / `git add .` は使わない。** ふつうは次で足りる。
   ```bash
   git add docs/design src/prototype/web/src src/prototype/web/tools \
           src/prototype/unity/Assets/BJJSimulator tools .claude/skills .claude/agents
   ```
   新しい `.cs` には Unity が作った `.meta` が要る。`git status` で `.meta` が付いているか見る。
3. 入れないもの（`git status` に出続けるが、そのままにする）:
   - `src/prototype/unity/ProjectSettings/ProjectSettings.asset`、`UnityConnectSettings.asset`、`unity.slnx`
   - `ProjectSettings 2.asset`、`ShaderGraphSettings 4.asset` のような番号付きの複製（iCloud が作る）
   - `*.fbx`（git-lfs を入れるまで「変更あり」と出るが中身は正しい）
   - `src/prototype/web/package-lock.json`
4. `git diff --cached --stat` で入るものを確かめてからコミット。メッセージは日本語、
   `feat(範囲): …` / `fix(範囲): …` の形。本文に、何を確かめて何を確かめていないかを書く。
   末尾の Co-Authored-By はセッションの指示に従う。
5. push して main に反映する（fast-forward のみ）。
   ```bash
   git push && git push origin claude/procedural-keypose:main
   ```
   main への push が fast-forward で通らないときは、強制せず、何が先に入っているかを調べて報告する。

## 並行レーンの取り込み

ほかのレーン（`~/GitHub/jjg-<名前>`）の成果は、幹で `git merge origin/<レーンのブランチ>` する。
取り込んだあとに [unity-compile-check](../unity-compile-check/SKILL.md) と EditMode テストを 1 回通す。
レーンの決まりは [parallel_workstreams_v1.md](../../../docs/design/parallel_workstreams_v1.md)。

## 報告

依頼の項目ごとに ✅ / ❌ を付け、コミットの短いハッシュと、未確認のことを書く。
