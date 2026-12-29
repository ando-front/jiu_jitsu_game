#!/bin/sh
# 並行作業用のクローンを iCloud 外に作る（docs/design/parallel_workstreams_v1.md §4）。
#   tools/new_lane.sh <レーン名>   → ~/GitHub/jjg-<レーン名> に lane/<レーン名> を用意する
set -eu
[ $# -eq 1 ] || { echo "使い方: tools/new_lane.sh <レーン名>" >&2; exit 1; }
name="$1"
trunk="claude/procedural-keypose"
dest="$HOME/GitHub/jjg-$name"
url="$(git -C "$(dirname "$0")/.." remote get-url origin)"
[ -e "$dest" ] && { echo "$dest は既にあります" >&2; exit 1; }

# FBX（Git LFS）の実体は落とさない: Unity を使わないレーンには要らない。
GIT_LFS_SKIP_SMUDGE=1 git clone --branch "$trunk" "$url" "$dest"
cd "$dest"
git config lfs.fetchexclude "*"
git switch -c "lane/$name"
(cd src/prototype/web && npm install --no-audit --no-fund)
echo "用意できました: ${dest} （ブランチ lane/${name}、幹は ${trunk}）"
