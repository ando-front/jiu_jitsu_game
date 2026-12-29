## 選手の属性 設計書 v1.0

**作成**: 2026-12-29（レーン athlete）
**実装**: `Runtime/State/BJJAthlete.cs`（純粋ロジック、新規）、テスト `Tests/EditMode/BJJAthleteTest.cs`
**状態**: 係数と関数を用意したところまで。**各層への掛け込みはまだ**（§7 の一覧に沿って幹のセッションが行う）。
C# は Unity でまだコンパイルしていない。

これまで選手の差は「帯の強さ `skill`（AI の遅れと確率。`opponent_ai_v1.md` §4.12）」だけだった。
この文書は、**帯・体重階級・年齢区分**から力やスピードなどの係数を導き、立ち技・寝技・極めの攻防・
試合時間・AI に掛ける方法を定める。

---

## 1. 方針

- **基準はアダルト・ミドル級・紫帯**。この選手の係数はすべて 1.0。いまの定数は「基準の選手どうし」の
  値として扱うので、属性を入れても基準どうしの試合は今と変わらない（`parallel_workstreams_v1.md` §5 の
  釣り合いの数字はそのまま使える）。
- 1 つの属性（体重だけ、年齢だけ、帯だけ）による差は **±10〜25%** に収める。掛け合わせた結果は
  **0.70〜1.30** で止める。体重差で勝負が決まってしまうと、握りと読みの攻防（M1 の評価対象）が消えるため。
- 係数は「倍率」か「ミリ秒の加減」で返し、各層は既存の定数にそのまま掛ける。属性そのもの
  （階級や年齢）を各層が直接見ることはしない。
- 性別は係数に使わない（試合は同じ性別どうしで組まれるため）。階級の体重上限の表示にだけ使う。

## 2. 属性（`AthleteProfile`）

| 項目 | 型 | 値 |
|---|---|---|
| 帯 | `Belt`（`BJJMatch.cs` の既存の型） | 白 / 青 / 紫 / 茶 / 黒 |
| 体重階級 | `WeightClass` | ルースター / ライトフェザー / フェザー / ライト / ミドル / ミディアムヘビー / ヘビー / スーパーヘビー / ウルトラヘビー |
| 年齢区分 | `AgeDivision` | ジュベニル / アダルト / マスター 1〜7 |
| 性別 | `AthleteSex` | 男 / 女（既定は男。体重上限の表示だけ） |

階級の体重上限（IBJJF、道着あり、道着込み、アダルト。`AthleteOps.WeightLimitKg`）:

| 階級 | 男 kg | 女 kg |
|---|---|---|
| ルースター | 57.5 | 48.5 |
| ライトフェザー | 64.0 | 53.5 |
| フェザー | 70.0 | 58.5 |
| ライト | 76.0 | 64.0 |
| ミドル | 82.3 | 69.0 |
| ミディアムヘビー | 88.3 | 74.0 |
| ヘビー | 94.3 | 79.3 |
| スーパーヘビー | 100.5 | 上限なし |
| ウルトラヘビー | 上限なし | （階級なし。スーパーヘビーと同じ扱い） |

**要確認**: 女子の各上限（とくにヘビー 79.3）。ジュベニルは階級の上限が別の表になるが、ここでは
アダルトの表を返す（係数は「ミドルから何階級離れているか」しか見ないので、係数には影響しない）。
年齢区分の年齢は、ジュベニル 16〜17 歳、アダルト 18〜29 歳、マスター 1 は 30 歳〜、以降 5 歳刻み
（マスター 2 は 36 歳〜 … マスター 7 は 61 歳〜）。**要確認**: 5 歳刻みの境目の年齢。

## 3. 係数（`AthleteTraits`）

| 係数 | 意味 | 掛ける先の例 |
|---|---|---|
| `Strength` 力 | 押す・引く・圧 | 崩し、圧、タックル、引きずり合い |
| `Speed` スピード | 動き出し・歩く速さ | 歩く速さ、手を伸ばす時間、タックルの入り |
| `Endurance` スタミナの最大 | sim のスタミナは 0〜1 で固定なので、**減りにくさ**として表す（消耗を `1/Endurance` 倍） | スタミナの消耗 |
| `Recovery` 回復 | 息を整える速さ | スタミナの回復 |
| `Grip` 握力 | 握りの強さ・切られにくさ | 握りの強さの上限、握り切りの成否 |
| `Flexibility` 柔軟性 | ガードの戻しやすさ・関節の粘り | ガードの作り直し、パスへの抵抗、関節技の粘り |
| `Technique` 技術 | 手順の速さ・読み・ミスの少なさ | 自分の動作時間、スイープ・パス・極めの補正 |
| `Toughness` 打たれ強さ | 絞め・関節の粘り | 極めの攻防の守り |

各係数は「体重の項 × 年齢の項 × 帯の項」。結果を 0.70〜1.30 で止める。

### 3.1 体重の項

`w = 階級の番号 − ミドルの番号`（ルースター −4 … ミドル 0 … ウルトラヘビー +4）。1 階級は約 6 kg。

| 係数 | 式 | ルースター | ウルトラヘビー | 理由 |
|---|---|---|---|---|
| 力 | `1 + 0.045·w` | 0.82 | 1.18 | 絶対的な筋力と体重による圧は体重におおむね比例する。階級が存在する理由そのもの |
| スピード | `1 − 0.035·w` | 1.14 | 0.86 | 軽い選手ほど動き出しと足さばきが速い |
| スタミナの最大 | `1 − 0.03·w` | 1.12 | 0.88 | 重い体を動かすほど消耗が早い。軽量級は試合の運動量が多い |
| 回復 | `1 − 0.02·w` | 1.08 | 0.92 | 同上。差は消耗より小さくする |
| 握力 | `1 + 0.03·w` | 0.88 | 1.12 | 握力は体格に比例するが、力ほどには差が出ない |
| 柔軟性 | `1 − 0.03·w` | 1.12 | 0.88 | 軽量級ほどガードの戻しと脚の可動域で戦う |
| 技術 | 1（変えない） | 1 | 1 | 技術は帯で決める |
| 打たれ強さ | `1 + 0.02·w` | 0.92 | 1.08 | 首・関節まわりが太いほど締まりにくい。差は小さく |

### 3.2 年齢の項

| 係数 | ジュベニル | アダルト | M1 | M2 | M3 | M4 | M5 | M6 | M7 |
|---|---|---|---|---|---|---|---|---|---|
| 力 | 0.93 | 1.00 | 1.00 | 0.98 | 0.96 | 0.93 | 0.90 | 0.87 | 0.84 |
| スピード | 1.02 | 1.00 | 0.98 | 0.95 | 0.92 | 0.89 | 0.86 | 0.83 | 0.80 |
| スタミナの最大 | 1.03 | 1.00 | 0.98 | 0.95 | 0.92 | 0.89 | 0.86 | 0.83 | 0.80 |
| 回復 | 1.05 | 1.00 | 0.96 | 0.92 | 0.88 | 0.84 | 0.80 | 0.77 | 0.74 |
| 握力 | 0.95 | 1.00 | 1.00 | 0.99 | 0.97 | 0.95 | 0.93 | 0.90 | 0.87 |
| 柔軟性 | 1.06 | 1.00 | 0.97 | 0.94 | 0.91 | 0.88 | 0.85 | 0.82 | 0.80 |
| 技術 | 1.00 | 1.00 | 1.00 | 1.00 | 1.00 | 1.00 | 1.00 | 1.00 | 1.00 |
| 打たれ強さ | 0.97 | 1.00 | 1.00 | 0.99 | 0.98 | 0.96 | 0.94 | 0.92 | 0.90 |

理由:

- **回復がいちばん早く落ちる**。マスターの試合が短い（§5）のはこのため。次にスピードとスタミナ。
- **力は 30 代半ばまで保たれ**、そのあとゆっくり落ちる。握力は力よりさらに落ちにくい。
- **技術は年齢で落とさない**。年齢が上がっても手順と読みは残る（帯で決まる）。
- ジュベニル（16〜17 歳）は回復・柔軟性・スピードがわずかに高く、力と握力がまだ低い。

### 3.3 帯の項

| 係数 | 白 | 青 | 紫 | 茶 | 黒 | 理由 |
|---|---|---|---|---|---|---|
| 技術 | 0.80 | 0.90 | 1.00 | 1.08 | 1.15 | 手順の速さ・読み・ミスの少なさ。上の帯ほど伸びは小さくなる |
| スタミナの最大 | 0.92 | 0.96 | 1.00 | 1.03 | 1.05 | 白帯は力みで無駄に消耗する。上の帯は力を抜く所を知っている |
| 握力 | 0.94 | 0.97 | 1.00 | 1.02 | 1.04 | 道着を握り続けた年数。握り方（指の掛け方）も含む |
| 打たれ強さ | 0.94 | 0.97 | 1.00 | 1.03 | 1.05 | 絞め・関節の中で落ち着いて正しい向きに逃げられる |
| 力・スピード・回復・柔軟性 | 1 | 1 | 1 | 1 | 1 | 体の性能は帯では変えない |

### 3.4 例

| 選手 | 力 | スピード | スタミナ | 回復 | 握力 | 柔軟性 | 技術 | 打たれ強さ |
|---|---|---|---|---|---|---|---|---|
| アダルト・ミドル・紫（基準） | 1.00 | 1.00 | 1.00 | 1.00 | 1.00 | 1.00 | 1.00 | 1.00 |
| アダルト・ルースター・黒 | 0.82 | 1.14 | 1.18 | 1.08 | 0.92 | 1.12 | 1.15 | 0.97 |
| アダルト・ウルトラヘビー・白 | 1.18 | 0.86 | 0.81 | 0.92 | 1.05 | 0.88 | 0.80 | 1.02 |
| マスター 4・ミドル・黒 | 0.93 | 0.89 | 0.93 | 0.84 | 0.99 | 0.88 | 1.15 | 1.01 |
| マスター 7・ウルトラヘビー・白 | 0.99 | 0.70（下限） | 0.70（下限） | 0.70（下限） | 0.92 | 0.70（下限） | 0.80 | 0.91 |

## 4. 対戦での補正（`AthleteOps.Matchup(self, opp)` → `AthleteMatchup`）

「自分（self）がその行動をするときの、相手（opp）に対する有利さ」を返す。相手側の値は引数を
入れ替えて取る。2 人とも基準なら、倍率は 1、ミリ秒は 0、`TetherYield` は 0.5。
攻める側と守る側で見る係数が違うので、**同じ属性どうしでも基準から離れていれば 1 から少しずれる**
（例: ウルトラヘビーどうしの `Sweep` は 0.92。重い選手どうしは返しにくい）。`Pressure` と `TetherYield` だけは、
同じ属性どうしなら必ず 1 と 0.5 になる。
倍率は `1/1.35 〜 1.35` で止める。指数の和は分子・分母とも 1（基準で 1 になり、単位がそろう）。

| 項目 | 式（`x^a` は係数 x の a 乗） | 意味 | 根拠 |
|---|---|---|---|
| `ShotWindowDeltaMs` | `−600 ms × ln(入り ÷ 受け)`、±200 ms で止める。入り = `Speed^0.5·Strength^0.3·Technique^0.2`、受け = 相手の `Strength^0.4·Speed^0.3·Technique^0.3` | 自分がタックルに入ったとき、相手が切れる窓に足す ms。負なら切られにくい | タックルは速さが第一、次に押し込む力。切る側は腰の重さ（力）と反応 |
| `TetherYield` | `相手の Strength ÷ (自分の Strength + 相手の Strength)` | 組んで引きずり合うとき、自分が動かされる割合（0〜1）。2 人の和は 1 | 握って下がれば軽い方が引きずられる |
| `GripBreak` | `(Strength^0.5·Technique^0.5) ÷ 相手の Grip` | 相手の握りの切りやすさ | 切りは力と手順（角度）、守りは握力 |
| `PostureBreak` | `(Strength^0.4·Technique^0.4·Grip^0.2) ÷ 相手の (Strength^0.6·Technique^0.4)` | 下から相手の姿勢を崩す強さ | 引きつけは力と握り、耐える側は体重と姿勢の作り方 |
| `Pressure` | `(Strength ÷ 相手の Strength)^0.7` | 上からの圧。姿勢の戻しやすさ、相手の消耗 | 体重差がそのまま効く所。入れ替えるとちょうど逆数 |
| `Sweep` | `(Technique^0.5·Strength^0.3·Speed^0.2) ÷ 相手の (Strength^0.6·Technique^0.4)` | スイープのしやすさ | 返すのはタイミングとてこ。重く、ベースの作り方を知る相手は返しにくい |
| `Pass` | `(Technique^0.4·Strength^0.35·Speed^0.25) ÷ 相手の (Technique^0.4·Flexibility^0.35·Speed^0.25)` | パスのしやすさ | 圧（力）か速さで抜く。守る側は脚の戻し（柔軟性）と速さ |
| `GuardRecovery` | `(Flexibility^0.5·Speed^0.3·Technique^0.2) ÷ 相手の (Strength^0.5·Speed^0.3·Technique^0.2)` | 崩されたガードの作り直しやすさ | 脚を戻す柔軟性と速さ。押さえ込む側は圧と追う速さ |
| `SubmissionFinish` | `(Technique^0.5·Strength^0.3·Grip^0.2) ÷ 相手の (Toughness^0.5·Technique^0.3·Flexibility^0.2)` | 極めの締まる速さ（攻め） | 締めは形（技術）が半分。受けは粘りと正しい逃げ方 |
| `SubmissionEscape` | `(Toughness^0.4·Technique^0.3·Strength^0.2·Flexibility^0.1) ÷ 相手の (Technique^0.5·Strength^0.3·Grip^0.2)` | 極めからの逃げやすさ（守り） | 同上を守り側から |

目安（アダルト。体重の行は紫帯どうし、帯の行はミドル級どうし）:

| 組み合わせ | `Pressure` | `Sweep` | `Pass` | `GripBreak` | `SubmissionFinish` | `SubmissionEscape` | `ShotWindowDeltaMs` |
|---|---|---|---|---|---|---|---|
| ミドル 対 ミドル | 1.00 | 1.00 | 1.00 | 1.00 | 1.00 | 1.00 | 0 |
| ヘビー（+2）が ライト（−2）に | 1.13 | 1.07 | 0.98 | 1.11 | 1.05 | 1.07 | −4 |
| ライト（−2）が ヘビー（+2）に | 0.88 | 0.94 | 1.02 | 0.90 | 0.95 | 0.94 | +4 |
| ウルトラヘビーが ルースターに | 1.29 | 1.15 | 0.95 | 1.23 | 1.10 | 1.15 | −9 |
| ルースターが ウルトラヘビーに | 0.77 | 0.88 | 1.05 | 0.81 | 0.91 | 0.87 | +9 |
| 黒帯が 白帯に | 1.00 | 1.17 | 1.16 | 1.14 | 1.19 | 1.20 | −57 |
| 白帯が 黒帯に | 1.00 | 0.85 | 0.86 | 0.86 | 0.83 | 0.84 | +52 |

読み方:

- 体重差は**圧・握り切り・スイープ**に出る。帯の差は手順が物を言う**パス・スイープ・極め・タックル**に出る。
- 軽い選手はスピードと柔軟性で埋める: **パスは軽い側がわずかに有利**（重い選手は軽い選手の脚を越えにくい）で、
  タックルの窓は体重だけではほとんど動かない。重い選手の有利は、足を落とす時間（`Pressure`）と握り切りに出る。
- 上の値は同じ式を別に計算したもの（Python）。Unity の実行結果ではない。

### 4.1 1 人だけで決まる補正

| 関数 | 式 | 意味 |
|---|---|---|
| `ActionTimeMul(t)` | `1 ÷ (Technique^0.6·Speed^0.4)` | 自分の動作時間（手を伸ばす、握る、ガードを作る、技を掛ける）に掛ける倍率。黒帯 0.92、白帯 1.14 |
| `ReactionTimeMul(t)` | `1 ÷ Speed^0.5` | AI の遅れに `skill` の倍率とは別に掛ける倍率（体の反応） |
| `ScaleMs(ms, mul)` | 四捨五入、1 ms 以上 | ミリ秒の定数に倍率を掛ける |
| `StaminaFor(t)` | 消耗 3 項目を `÷ Endurance`、回復 2 項目を `× Recovery`、`LowGripCap` を `× Grip`（1 まで） | その選手の `StaminaConfig` |
| `GripCeiling(t)` | `min(1, Grip)` | 握りの強さ（0〜1）の上限。握力が基準未満の選手は全力でも 1 に届かない |

## 5. 試合時間（`AthleteOps.MatchMinutes(belt, age)`）

IBJJF の規定（分）。試合は 2 人が同じ帯・同じ年齢区分で組まれる前提。

| 年齢区分 | 白 | 青 | 紫 | 茶 | 黒 |
|---|---|---|---|---|---|
| ジュベニル | 5 | 5 | 5 | 5（区分なし） | 5（区分なし） |
| アダルト | 5 | 6 | 7 | 8 | 10 |
| マスター 1 | 5 | 5 | 6 | 6 | 6 |
| マスター 2〜7 | 5 | 5 | 5 | 5 | 5 |

- アダルトは `MatchOps.MinutesFor(belt)`（既存）と同じ値。
- **要確認**: マスター 1 の紫・茶・黒が 6 分であること、マスター 1 の青が 5 分であること
  （記憶では「マスター 1 は白・青 5 分、紫・茶・黒 6 分、マスター 2 以上は全帯 5 分」）。
- **要確認**: ジュベニルは全帯 5 分。ジュベニルに茶・黒の区分は無い（白・青・紫まで）ので、
  茶・黒を渡されたときは 5 分を返すだけにしてある。
- 2 人の属性が違う組み合わせ（練習試合など）では、`MatchMinutes(a, b)` が **短い方** を返す。

## 6. AI 用

### 6.1 強さ（`AthleteOps.AiSkill(profile)`）

`帯の番号 ÷ 4`（白 0、青 0.25、紫 0.5、茶 0.75、黒 1）。いまの `BJJGameManager` の計算
（`(int)Belt / 4f`）と同じ値で、`opponent_ai_v1.md` §4.12 の表がそのまま使える。
体重と年齢は `skill` に混ぜない（読みと判断は帯のもの）。体の遅さは `ReactionTimeMul` で別に掛ける。

### 6.2 戦い方の傾向（`AthleteOps.StyleFor(profile)` → `AthleteStyle`）

| 項目 | 基準 | 式 | 意味 |
|---|---|---|---|
| `PlanTieUp / PlanShoot / PlanPull / PlanWait` | 5 / 2 / 2 / 1 | 下の表。合計は常に 10 | 立ち技の初手の方針の配分（`match_rules_v1.md` §7.4 の 1） |
| `TopPreference` | 0.5 | `0.5 + 0.07·w − 0.02·m` | 上を取りに行く度合い。握ったあとタックルと引き込みのどちらを選ぶか |
| `Aggression` | 0.5 | `0.5 − 0.03·w − 0.03·m`（ジュベニルは +0.05） | 仕掛けの早さ。待つ時間の長さに使う |
| `PressurePassBias` | 0.5 | `0.5 + 0.08·w` | 上でのパスの選び方。高いほど圧で潰す、低いほど速さで回る |
| `SubmissionBias` | 0.5 | `0.5 + 0.05·(帯の番号 − 2) − 0.03·w` | 下での選び方。高いほど極めを狙い、低いほどスイープ |

`w` は §3.1 と同じ、`m` はマスターの番号（ジュベニル・アダルトは 0、マスター 1〜7 は 1〜7）。値は 0〜1 で止める。

初手の方針（10 回あたり）:

| 選手 | 組みに行く | 中間からタックル | すぐ引き込む | 待って合わせる |
|---|---|---|---|---|
| 軽い（フェザー以下、`w ≤ −2`） | 4 | 2 | 3 | 1 |
| 中間（ライト〜ミディアムヘビー） | 5 | 2 | 2 | 1 |
| 重い（ヘビー以上、`w ≥ 2`） | 6 | 2 | 1 | 1 |
| マスター 3 以上 | 上の値から「中間からタックル」を 1 減らし「待って合わせる」を 1 増やす |

理由: 軽量級は引き込みからガードで戦う選手が多く、重量級は組んで上から圧を掛ける。年齢が上がると
遠間からの飛び込みが減り、相手の動きを待つ。上の帯ほど下から極めを狙う。

## 7. つなぎ込み一覧（幹のセッション向け）

行番号は幹 `cfeb8e9` の時点。**このレーンでは下のファイルを変えていない。**
記号: `tA` = その行動をする選手の `AthleteTraits`、`mA` = `Matchup(その選手, 相手)`、
`mD` = `Matchup(守る側, 攻める側)`。

多くの定数は `const` で、`Step` は選手を受け取らない。掛け込むには、各 `Step` に 2 人分の
`AthleteTraits`（または先に作った `AthleteMatchup` 2 つ）を引数で渡す必要がある。既定値を
`AthleteTraits.Baseline` にすれば、既存のテストと呼び出しは変わらない。

### 7.1 立ち技 `BJJStandUp.cs`

| 定数・行 | 掛け方 |
|---|---|
| `FreeSpeed` 1.3、`TiedSpeed` 0.6（69 行、使用は `Walk` 182 行） | `× tA.Speed` |
| `ReachMs` 350（70 行、使用は `Grip` 220 行） | `ScaleMs(ReachMs, ActionTimeMul(tA))` |
| `ShotWindow` の結果（77〜86 行） | 85 行の `Math.Max` の前に `w += mA.ShotWindowDeltaMs`（`mA` は仕掛ける側）。下限 `MinShotWindowMs` はそのまま |
| `BreakCooldownMs` 1500（70 行、使用は 237 行） | `ScaleMs(…, 1 / mA.GripBreak)`（`mA` は切る側） |
| `BrokenLockMs` 900（70 行、使用は 235・236 行） | `ScaleMs(…, mA.GripBreak)`（切られた手が握れない時間） |
| `Constrain` の押し戻し（199〜201 行。いまは半分ずつ） | 白の移動量を `(want − d) × mWhite.TetherYield`、青を `(want − d) × mBlue.TetherYield` にする（和は 1）。`MinGap` の押し離しにも同じ割合を使ってよい |
| `StuffedLockMs` 1500（74 行、使用は 243 行） | `ScaleMs(…, 1 / tA.Recovery)`（切られた側の立て直し。任意） |
| AI `DelayFactor(skill)`（256 行） | 結果に `× ReactionTimeMul(tA)` |
| AI スプロールを読む確率（275 行） | そのまま（`skill` は `AiSkill(profile)` を渡す）。窓の長さの項に `ShotWindowDeltaMs` が自動で効く |
| AI 初手の方針（289〜290 行: `roll < 5 … < 7 … < 9`） | 境目を `style.PlanTieUp`、`+ PlanShoot`、`+ PlanPull` に置き換える |
| AI 握ったあとの選択（352 行: 3 回に 1 回引き込み） | `ThinkDelay(t0, salt+30, 0, 100) >= 100 × (0.17 + style.TopPreference)` なら引き込み（基準 0.5 で 33%）|

### 7.2 オープンガード `BJJOpenGuard.cs`

| 定数・行 | 掛け方 |
|---|---|
| `GripMs` 400（325 行、使用 539 行）、`SwitchMs` 700（326 行、540 行）、各ガードの `EnterMs`（136 行ほか、540 行）、`StandUpMs` 1200（327 行、542 行） | 下の選手の `ScaleMs(…, ActionTimeMul(tBottom))` |
| 技の時間 `t.Ms`（`AttackMs` 532 行） | 結果が `Sweep` の技は `ScaleMs(…, ActionTimeMul(tBottom) / mBottom.Sweep)`、`Submission` は `ActionTimeMul(tBottom)` のみ（締まりは §7.3 で争う）、`CloseGuard` は `/ mBottom.GuardRecovery` |
| `StripMs` 700（329 行、554 行） | `ScaleMs(…, ActionTimeMul(tTop) / mTop.GripBreak)` |
| 各ガードの `ClearMs`（145 行ほか、555 行） | `ScaleMs(…, ActionTimeMul(tTop) / mTop.Pressure)` |
| 各ガードの `PassMs`（146 行ほか）、`DefaultPassMs` 1300（330 行）（使用 556〜560 行） | `ScaleMs(…, ActionTimeMul(tTop) / mTop.Pass)` |
| `StanceSetMs` 350（331 行） | `ScaleMs(…, ActionTimeMul(tTop))` |
| `RelockMs` 1500（334 行、使用 797 行） | `ScaleMs(…, 1 / mBottom.GuardRecovery)` |
| `ClearStunMs` 600（333 行）、`StuffedLockMs` 1300（335 行） | `ScaleMs(…, 1 / tBottom.Recovery)`（任意） |
| AI の遅れ `React / Think / Follow / Patient`（857〜860 行） | 結果に `× ReactionTimeMul(tA)` |
| AI 技の重み `AiWeight`（139 行ほか）と下の選択 | `Submission` の技の重みを `× (0.5 + style.SubmissionBias)`、`Sweep` を `× (1.5 − style.SubmissionBias)` |

### 7.3 極めの攻防 `BJJSubmission.cs`

| 定数・行 | 掛け方 |
|---|---|
| `AttackRate` 0.30（27 行、使用 55 行） | `× mA.SubmissionFinish`（`mA` は攻める側） |
| `DefendRate` 0.45（28 行、使用 55 行） | `× mD.SubmissionEscape`（`mD` は守る側） |
| `MaxMs` 6000（29 行、使用 57 行） | `ScaleMs(…, tA.Endurance)`（攻める側が形を保てる時間。任意） |
| AI の力 `AiAttack` / `AiDefend`（45・46 行） | そのまま。`SubmissionState` に 2 つの倍率を持たせ、`Start` で受け取る形にすると `Step` の引数を増やさずに済む |

55 行は `(BaseRate + AttackRate × mA.SubmissionFinish × 攻めの力 − DefendRate × mD.SubmissionEscape × 守りの力) × dt` になる。

### 7.4 試合 `BJJMatch.cs`・`BJJGameManager.cs`

| 定数・行 | 掛け方 |
|---|---|
| `MatchOps.MinutesFor(Belt)`（56〜66 行）、`Initial(Belt)`（73〜76 行） | `Initial` に年齢区分を渡し、`AthleteOps.MatchMinutes(belt, age)` を使う。アダルトなら今と同じ値 |
| `BJJGameManager` 53 行 `Provider.AiSkill = (int)Belt / 4f` | `AthleteOps.AiSkill(相手の profile)`（同じ値） |
| `BJJGameManager` 276・444 行（`skill` を AI に渡す所） | 同じ所で 2 人の `AthleteTraits` と `Matchup` を作り、各 `Step` と AI に渡す |
| 得点・反則（`StallLimitMs` など） | 変えない（ルールは属性で変わらない） |

### 7.5 寝技 sim（クローズドガード）のスタミナ・握り・崩し

`GameStateOps.Step` はいま各設定の既定値を使っている（設定を引数で渡していない）。下・上それぞれの
設定を渡せるようにする必要がある。Web（`src/prototype/web/src/state/`）が正なので、**Web 側にも同じ
掛け込みを入れること**（このレーンは Web 側を書いていない。§8）。

| 定数・行 | 掛け方 |
|---|---|
| `Stamina.cs` 28〜32 行: `HandActiveDrainPerSec` 0.02、`PostureMaintainDrainPerSec` 0.05、`ConfirmDrainFlat` 0.1、`BreathRecoverPerSec` 0.1、`IdleRecoverPerSec` 0.03 | `AthleteOps.StaminaFor(tA)` をその選手の設定として渡す（消耗 `÷ Endurance`、回復 `× Recovery`） |
| `Stamina.cs` 29 行 `PostureMaintainDrainPerSec`（崩されている側・崩している側の消耗） | さらに相手の圧を掛けるなら、下の選手の値に `× mTop.Pressure^0.5`（任意） |
| `Stamina.cs` 34 行 `LowGripCap` 0.6（`GripStrengthCeiling` 156 行） | `StaminaFor` が `× Grip`（1 まで）を入れている |
| `GameState.cs` 252〜256 行（握りの強さの上限 `bottomCeiling`） | `Math.Min(bottomCeiling, AthleteOps.GripCeiling(tBottom))` |
| `OpponentAI.cs` 116 行 `AiGripStrength`（0.35 + 0.5 × スタミナ） | 結果に `× tBottom.Grip`、1 で止める |
| `CutAttempt.cs` 54 行 `AttemptMs` 1500 | `ScaleMs(…, ActionTimeMul(tTop))` |
| `CutAttempt.cs` 55 行 `SuccessStrengthThreshold` 0.5（174 行: 握りの強さがこれ未満なら切れる） | `× mTop.GripBreak`（切る側が強いほど、強い握りでも切れる） |
| `PostureBreak.cs` 27 行 `KHipImpact` 0.9、28 行 `KGripImpact` 0.6 | `× mBottom.PostureBreak` |
| `PostureBreak.cs` 29 行 `KRecovery` 1.2 | `× mTop.Pressure` |
| `PostureBreak.cs` 26 行 `DecayTauMs` 800 | 変えない |
| `HandFSM.cs` 26・27 行 `ReachMinMs` 200、`ReachMaxMs` 350 | `ScaleMs(…, ActionTimeMul(tBottom))` |
| `JudgmentWindow.cs` 51 行 `OpenMaxMs` 1500（技の窓が開いている長さ） | スイープの窓は `ScaleMs(…, mBottom.Sweep)`、極めの窓は変えない（任意） |
| `ArmExtracted.cs` 25 行 `RequiredSustainMs` 1500 | `ScaleMs(…, 1 / mBottom.PostureBreak)`（任意） |
| `PassAttempt.cs` 34 行 `WindowMs` 5000、`GameState.cs` 196 行 `PassHoldMs` 3000 | `ScaleMs(…, 1 / mTop.Pass)` |
| `FootFSM.cs` 25 行 `RehookDelayMs` 900 | `ScaleMs(…, 1 / mBottom.GuardRecovery)` |
| `OpponentAI.OpponentIntentFor(game, role, skill)`（192 行）の遅れ | `skill` は `AiSkill`、遅れに `× ReactionTimeMul(tA)` |

### 7.5b 寝技へのつなぎ込み（実装済み・簡略版）

試合モードでだけ効く（練習は全員が基準値）。上下が入れ替わるたびに、下の選手・上の選手の属性から作り直す。

| 層 | 入れたもの | 入れていないもの |
|---|---|---|
| 極めの攻防 | 締まる速さ `× mA.SubmissionFinish`、ゆるむ速さ `× mD.SubmissionEscape`（`SubmissionState.AttackMul / DefendMul`） | 保持の上限時間 |
| オープンガード | 下の動作全般 `× ActionTimeMul(tBottom)`、スイープ `÷ mBottom.Sweep`、クローズドに戻す・リテンションの応手 `÷ mBottom.GuardRecovery`、握り切り `÷ mTop.GripBreak`、足を外す `÷ mTop.Pressure`、パスの各段階 `÷ mTop.Pass`（`OpenGuardState.Mods`） | 立て直しの時間、AI の遅れと技の重み |
| 抑え込み | 逃げ `× ActionTimeMul(tBottom) ÷ mBottom.GuardRecovery`、局面を進める `× ActionTimeMul(tTop) ÷ mTop.Pressure`、極めに入る `× ActionTimeMul(tTop)`（`PinState.Mods`） | スタミナの減り方 |
| クローズドガード（sim） | スタミナの設定を選手ごとに（`StaminaFor`）、握りの強さの上限、崩しの係数 `× mBottom.PostureBreak`、姿勢の戻り `× mTop.Pressure`、握り切りの時間と閾値（`StepOptions.Tuning`） | 手を伸ばす時間、AI の握りの強さ |

`StepOptions.Tuning` は Web（`game_state.ts` の `StepOptions.tuning`）にも同じ形で入れた。Web には選手の属性が
無いので、Web では常に既定値で動く。

### 7.6 入れる順番（提案）

1. 試合時間と `AiSkill`（§7.4）。動きは変わらない。
2. 極めの攻防（§7.3）。2 行で済み、差がいちばん見えやすい。
3. 立ち技（§7.1）。
4. オープンガード（§7.2）。
5. 寝技 sim（§7.5）。Web と基準データ（60 回の集計）に触るので最後。基準どうしで数字が変わらないことを確かめる。

## 8. このレーンでやっていないこと

- 各層への掛け込み（§7）。
- **Web（TypeScript）版**。`parallel_workstreams_v1.md` は「Web を正として C# に写す」としているが、
  試合の層（`BJJMatch` など）と同じく、このモジュールは C# だけにある。レーン D が試合の層を Web に
  移すときに一緒に移す。
- 選手を選ぶ画面、属性による見た目（体格・帯の色）の変化。
- 属性を入れた状態での釣り合いの確認（AI 同士の集計）。係数の値はすべて仮で、掛け込んだあとに調整する。
- Unity でのコンパイルと EditMode テストの実行。
