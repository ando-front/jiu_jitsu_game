// PURE — the open-guard exchange. See docs/design/open_guard_v1.md.
//
// When the closed guard opens (or a guard is pulled) the bottom athlete builds
// an open guard out of grips and foot placement, attacks from it, and changes
// to a neighbouring guard when it is taken apart; the top athlete strips grips,
// clears the feet and passes. Every move takes time, so the fight is over who
// finishes first and who answers in time — nothing is rolled.
//
// Guards are data: OpenGuardTable.All holds, per guard, the grips it needs, its
// techniques, the guards it can change to and the top's way through it. Step
// only reads the table; a new guard is a new row (open_guard_v1 §9).
//
// v1.1 (open_guard_v1 §12): the pass runs in three stages and the bottom
// answers with guard-retention moves. Which move works depends on the pass and
// the stage (OpenGuardPassTable); the top can change to its other pass when the
// answer is read.

using System.Collections.Generic;

namespace BJJSimulator
{
    public enum OpenGuardKind
    {
        None, Spider, Lasso, DeLaRiva,
        Butterfly, CollarSleeve, ReverseDeLaRiva, HalfGuard, XGuard, SingleLegX,
        Saddle,   // inside sankaku: reached only by the Imanari roll (match_rules_v1 §立ち技)
    }

    // What the bottom's hands can hold. At most two at a time.
    public enum OpenGuardGrip { Sleeve, Collar, Ankle, Underhook }

    public enum OpenGuardBottomAct { None, Grip, Enter, Attack, StandUp, Retain }
    // PassAlt: the guard's second pass (§12.4). The move in progress is recorded as Pass either way.
    public enum OpenGuardTopAction { None, Strip, Clear, Pass, Base, Posture, PassAlt }
    public enum OpenGuardStance { Neutral, Based, Postured }
    public enum OpenGuardResult { Sweep, BackTake, Submission, CloseGuard }
    public enum OpenGuardRole { Bottom, Top }

    // Guard retention: the bottom's answers to a pass in progress (§12.2).
    public enum OpenGuardRetention { None, Frame, HipEscape, KneeShield, LegPummel, Invert, GripBreak }
    // What an answer does against a given pass at a given stage (§12.1).
    public enum OpenGuardRetentionEffect { Miss, Stall, Strong }

    public enum OpenGuardTechnique
    {
        None,
        SpiderSweep, Triangle,
        LassoSweep, Omoplata,
        DeLaRivaSweep, Berimbolo,
        ToreandoPass, PressurePass, KneeSlicePass,
        CloseGuard,   // back to the closed guard: no points, the exchange ends
        ButterflySweep, ReverseDeLaRivaSweep, HalfGuardSweep, XGuardSweep, SingleLegXSweep,
        StraightAnkleLock,
        SmashPass, HalfGuardPass, BackStepPass,
        LegDragPass, StackPass,
        SaddleSweep,
        BullfighterPass = ToreandoPass,   // the same pass under its other name (toreando / bullhorn)
    }

    public enum OpenGuardEventKind
    {
        GuardFormed, Switched,
        GripStripped, HookCleared,
        SweepStarted, EntryStarted,          // EntryStarted: a submission / back take / guard closing begins
        Swept, BackTaken, SubmissionEntered,
        PassStarted, Passed,
        Stuffed,                             // By = whose technique was stopped
        ClosedGuardRecovered, StoodUp, TimedOut,
        // §12: the staged pass and the retention answers.
        PassAdvanced, PassSwitched,
        RetentionStarted, PassPushedBack, PassStalled, RetentionMissed,
    }

    public struct OpenGuardEvent
    {
        public OpenGuardEventKind Kind;
        public OpenGuardRole      By;               // who did it (Stuffed: whose technique was stopped)
        public OpenGuardKind      Guard;            // the guard it happened in / was formed / was cleared
        public OpenGuardTechnique Technique;        // None where no technique is involved
        public bool               HasSimTechnique;  // SubmissionEntered: Submission below is valid
        public BJJSimulator.Technique Submission;    // for SubmissionOps.Start
        public float              Progress;         // Stuffed: how far the technique had come (0..1; a pass: the furthest it got)
        public OpenGuardRetention Retention;        // the retention answer involved (None otherwise)
        public int                Stage;            // pass events: the stage of the pass now (1..3; 0 otherwise)
    }

    // One move of the bottom athlete. Grip says which grip, Target which guard,
    // Tech which row of the current guard's technique list.
    public struct OpenGuardBottomAction
    {
        public OpenGuardBottomAct Act;
        public OpenGuardGrip      Grip;
        public OpenGuardKind      Target;
        public int                Tech;
        public OpenGuardRetention Retention;   // Act == Retain: which answer

        public static OpenGuardBottomAction None => new OpenGuardBottomAction { Act = OpenGuardBottomAct.None };
        public static OpenGuardBottomAction Take(OpenGuardGrip grip) => new OpenGuardBottomAction { Act = OpenGuardBottomAct.Grip, Grip = grip };
        public static OpenGuardBottomAction Enter(OpenGuardKind target) => new OpenGuardBottomAction { Act = OpenGuardBottomAct.Enter, Target = target };
        public static OpenGuardBottomAction Attack(int tech) => new OpenGuardBottomAction { Act = OpenGuardBottomAct.Attack, Tech = tech };
        public static OpenGuardBottomAction StandUp => new OpenGuardBottomAction { Act = OpenGuardBottomAct.StandUp };
        public static OpenGuardBottomAction Retain(OpenGuardRetention move) => new OpenGuardBottomAction { Act = OpenGuardBottomAct.Retain, Retention = move };
    }

    // ---------------------------------------------------------------------
    // The table (open_guard_v1 §2). Read-only data.
    // ---------------------------------------------------------------------

    public sealed class OpenGuardTech
    {
        public OpenGuardTechnique Tech;
        public string             Name;
        public OpenGuardResult    Result;
        public long               Ms;        // time from the start to the finish
        public int                MinGrips;  // of the guard's own grips, how many must still be held
        public OpenGuardStance    Stopper;   // the top's stance that stops it
        public int                AiWeight;  // how often the AI picks it, relative to the guard's other rows
    }

    public sealed class OpenGuardSpec
    {
        public OpenGuardKind Kind;
        public string        Name;

        // Bottom: the grips the guard is made of, and the foot placement that completes it.
        public int    Sleeves;
        public bool   Collar, Ankle, Underhook;
        public string FootLabel;
        public long   EnterMs;               // placing the feet once the grips are there
        public bool   FromScratch = true;    // false: reached only by changing from another guard

        public OpenGuardTech[] Techs;
        public OpenGuardKind[] Switches;     // guards this one changes to

        // Top: the way through.
        public bool               Strippable;       // false: the grip cannot be stripped while the guard stands
        public bool               ClearNeedsStrip;  // the feet come off only after a grip is gone
        public OpenGuardGrip      StripFirst;
        public string             StripLabel, ClearLabel;
        public long               ClearMs;
        public OpenGuardTechnique Pass;
        public string             PassName;
        public long               PassMs;           // v1.1: the base the three stages are measured against (§12.3)
        public OpenGuardTechnique AltPass;          // the second pass on offer (§12.4)
    }

    public static class OpenGuardTable
    {
        static OpenGuardTech T(OpenGuardTechnique tech, string name, OpenGuardResult result, long ms,
                               int minGrips, OpenGuardStance stopper, int aiWeight)
            => new OpenGuardTech { Tech = tech, Name = name, Result = result, Ms = ms,
                                   MinGrips = minGrips, Stopper = stopper, AiWeight = aiWeight };

        public static readonly OpenGuardSpec[] All =
        {
            new OpenGuardSpec
            {
                Kind = OpenGuardKind.Spider, Name = "スパイダーガード",
                Sleeves = 2, FootLabel = "両足を二頭筋に当てる", EnterMs = 500,
                Techs = new[]
                {
                    T(OpenGuardTechnique.SpiderSweep, "スパイダースイープ", OpenGuardResult.Sweep,      1100, 2, OpenGuardStance.Based,    5),
                    T(OpenGuardTechnique.Triangle,    "三角絞め",           OpenGuardResult.Submission, 1200, 1, OpenGuardStance.Postured, 5),
                    T(OpenGuardTechnique.CloseGuard,  "クローズドガードに戻す", OpenGuardResult.CloseGuard, 1100, 1, OpenGuardStance.Postured, 2),
                },
                Switches = new[] { OpenGuardKind.Lasso, OpenGuardKind.CollarSleeve },
                Strippable = true, ClearNeedsStrip = true, StripFirst = OpenGuardGrip.Sleeve,
                StripLabel = "袖を切る", ClearLabel = "足を落とす", ClearMs = 600,
                Pass = OpenGuardTechnique.ToreandoPass, PassName = "ブルファイターパス", PassMs = 1200, AltPass = OpenGuardTechnique.LegDragPass,
            },
            new OpenGuardSpec
            {
                Kind = OpenGuardKind.Lasso, Name = "ラッソーガード",
                Sleeves = 1, FootLabel = "脚を腕に巻く", EnterMs = 500,
                Techs = new[]
                {
                    T(OpenGuardTechnique.LassoSweep, "ラッソースイープ", OpenGuardResult.Sweep,      1100, 1, OpenGuardStance.Based,    5),
                    T(OpenGuardTechnique.Omoplata,   "オモプラッタ",     OpenGuardResult.Submission, 1200, 1, OpenGuardStance.Postured, 5),
                    T(OpenGuardTechnique.CloseGuard, "クローズドガードに戻す", OpenGuardResult.CloseGuard, 1100, 1, OpenGuardStance.Postured, 2),
                },
                Switches = new[] { OpenGuardKind.Spider, OpenGuardKind.CollarSleeve, OpenGuardKind.DeLaRiva },
                Strippable = false, ClearNeedsStrip = false, StripFirst = OpenGuardGrip.Sleeve,
                StripLabel = "", ClearLabel = "肘を回して腕を抜く", ClearMs = 1100,
                Pass = OpenGuardTechnique.PressurePass, PassName = "プレッシャーパス", PassMs = 1250, AltPass = OpenGuardTechnique.KneeSlicePass,
            },
            new OpenGuardSpec
            {
                Kind = OpenGuardKind.DeLaRiva, Name = "デラヒーバガード",
                Ankle = true, FootLabel = "外からフックを掛ける", EnterMs = 500,
                Techs = new[]
                {
                    T(OpenGuardTechnique.DeLaRivaSweep, "デラヒーバスイープ", OpenGuardResult.Sweep,    1100, 1, OpenGuardStance.Based,    5),
                    T(OpenGuardTechnique.Berimbolo,     "ベリンボロ",         OpenGuardResult.BackTake, 1300, 1, OpenGuardStance.Postured, 5),
                },
                Switches = new[] { OpenGuardKind.ReverseDeLaRiva, OpenGuardKind.XGuard, OpenGuardKind.SingleLegX, OpenGuardKind.Spider, OpenGuardKind.Lasso },
                Strippable = true, ClearNeedsStrip = false, StripFirst = OpenGuardGrip.Ankle,
                StripLabel = "足首の握りを切る", ClearLabel = "膝を外に向けてフックを外す", ClearMs = 1000,
                Pass = OpenGuardTechnique.KneeSlicePass, PassName = "ニースライスパス", PassMs = 1300, AltPass = OpenGuardTechnique.LegDragPass,
            },
            new OpenGuardSpec
            {
                Kind = OpenGuardKind.Butterfly, Name = "バタフライガード",
                Underhook = true, FootLabel = "両足のフックを内腿に入れる", EnterMs = 500,
                Techs = new[]
                {
                    T(OpenGuardTechnique.ButterflySweep, "バタフライスイープ", OpenGuardResult.Sweep, 1200, 1, OpenGuardStance.Based, 5),
                },
                Switches = new[] { OpenGuardKind.XGuard, OpenGuardKind.HalfGuard },
                Strippable = true, ClearNeedsStrip = false, StripFirst = OpenGuardGrip.Underhook,
                StripLabel = "脇差しを外す", ClearLabel = "腰を引いてフックを潰す", ClearMs = 1000,
                Pass = OpenGuardTechnique.SmashPass, PassName = "スマッシュパス", PassMs = 1400, AltPass = OpenGuardTechnique.ToreandoPass,
            },
            new OpenGuardSpec
            {
                Kind = OpenGuardKind.CollarSleeve, Name = "片襟片袖ガード",
                Sleeves = 1, Collar = true, FootLabel = "足を腰に当てる", EnterMs = 500,
                Techs = new[]
                {
                    T(OpenGuardTechnique.Triangle, "三角絞め",     OpenGuardResult.Submission, 1200, 1, OpenGuardStance.Postured, 5),
                    T(OpenGuardTechnique.Omoplata, "オモプラッタ", OpenGuardResult.Submission, 1200, 1, OpenGuardStance.Postured, 5),
                },
                Switches = new[] { OpenGuardKind.Spider, OpenGuardKind.Lasso },
                Strippable = true, ClearNeedsStrip = true, StripFirst = OpenGuardGrip.Sleeve,
                StripLabel = "袖を切る", ClearLabel = "腰の足を払う", ClearMs = 600,
                Pass = OpenGuardTechnique.ToreandoPass, PassName = "ブルファイターパス", PassMs = 1300, AltPass = OpenGuardTechnique.StackPass,
            },
            new OpenGuardSpec
            {
                Kind = OpenGuardKind.ReverseDeLaRiva, Name = "リバースデラヒーバガード",
                Ankle = true, FootLabel = "内からフックを掛ける", EnterMs = 500,
                Techs = new[]
                {
                    T(OpenGuardTechnique.ReverseDeLaRivaSweep, "リバースデラヒーバスイープ", OpenGuardResult.Sweep, 1200, 1, OpenGuardStance.Based, 5),
                },
                Switches = new[] { OpenGuardKind.DeLaRiva, OpenGuardKind.SingleLegX },
                Strippable = true, ClearNeedsStrip = false, StripFirst = OpenGuardGrip.Ankle,
                StripLabel = "足首の握りを切る", ClearLabel = "膝を内に入れて潰す", ClearMs = 1000,
                Pass = OpenGuardTechnique.KneeSlicePass, PassName = "ニースライスパス", PassMs = 1250, AltPass = OpenGuardTechnique.SmashPass,
            },
            new OpenGuardSpec
            {
                Kind = OpenGuardKind.HalfGuard, Name = "ハーフガード",
                Underhook = true, FootLabel = "片脚を挟む", EnterMs = 500,
                Techs = new[]
                {
                    T(OpenGuardTechnique.HalfGuardSweep, "潜ってスイープ",         OpenGuardResult.Sweep,      1100, 1, OpenGuardStance.Based,    5),
                    T(OpenGuardTechnique.CloseGuard,     "クローズドガードに戻す", OpenGuardResult.CloseGuard, 1100, 1, OpenGuardStance.Postured, 3),
                },
                Switches = new[] { OpenGuardKind.Butterfly },
                Strippable = true, ClearNeedsStrip = false, StripFirst = OpenGuardGrip.Underhook,
                StripLabel = "脇差しを外す", ClearLabel = "クロスフェイスで潰す", ClearMs = 1000,
                Pass = OpenGuardTechnique.HalfGuardPass, PassName = "ハーフガードパス", PassMs = 1150, AltPass = OpenGuardTechnique.KneeSlicePass,
            },
            new OpenGuardSpec
            {
                Kind = OpenGuardKind.XGuard, Name = "エックスガード",
                Ankle = true, FootLabel = "両足で片脚を制す", EnterMs = 500, FromScratch = false,
                Techs = new[]
                {
                    T(OpenGuardTechnique.XGuardSweep, "エックスガードスイープ", OpenGuardResult.Sweep, 1200, 1, OpenGuardStance.Based, 5),
                },
                Switches = new[] { OpenGuardKind.SingleLegX },
                Strippable = true, ClearNeedsStrip = false, StripFirst = OpenGuardGrip.Ankle,
                StripLabel = "足首の握りを切る", ClearLabel = "足を抜いてバックステップ", ClearMs = 1000,
                Pass = OpenGuardTechnique.BackStepPass, PassName = "バックステップパス", PassMs = 1250, AltPass = OpenGuardTechnique.LegDragPass,
            },
            new OpenGuardSpec
            {
                Kind = OpenGuardKind.SingleLegX, Name = "シングルエックスガード",
                Ankle = true, FootLabel = "片脚を抱えて絡める", EnterMs = 500,
                Techs = new[]
                {
                    T(OpenGuardTechnique.SingleLegXSweep,   "シングルエックススイープ", OpenGuardResult.Sweep,      1100, 1, OpenGuardStance.Based,    5),
                    T(OpenGuardTechnique.StraightAnkleLock, "アキレス腱固め",           OpenGuardResult.Submission, 1200, 1, OpenGuardStance.Postured, 5),
                },
                Switches = new[] { OpenGuardKind.XGuard },
                Strippable = true, ClearNeedsStrip = false, StripFirst = OpenGuardGrip.Ankle,
                StripLabel = "足首の握りを切る", ClearLabel = "膝を抜く", ClearMs = 1000,
                Pass = OpenGuardTechnique.KneeSlicePass, PassName = "ニースライスパス", PassMs = 1250, AltPass = OpenGuardTechnique.BackStepPass,
            },
            new OpenGuardSpec
            {
                // The heel hook is not here: it is illegal under the IBJJF gi rules this game follows.
                Kind = OpenGuardKind.Saddle, Name = "サドル",
                Ankle = true, FootLabel = "腿の付け根で両脚を三角に組む", EnterMs = 500, FromScratch = false,
                Techs = new[]
                {
                    T(OpenGuardTechnique.SaddleSweep,       "起き上がって上を取る", OpenGuardResult.Sweep,      1100, 1, OpenGuardStance.Based,    5),
                    T(OpenGuardTechnique.StraightAnkleLock, "アキレス腱固め",       OpenGuardResult.Submission, 1200, 1, OpenGuardStance.Postured, 5),
                },
                Switches = new[] { OpenGuardKind.SingleLegX },
                Strippable = true, ClearNeedsStrip = false, StripFirst = OpenGuardGrip.Ankle,
                StripLabel = "足を抱える手を切る", ClearLabel = "膝を抜く", ClearMs = 1000,
                Pass = OpenGuardTechnique.BackStepPass, PassName = "バックステップパス", PassMs = 1250, AltPass = OpenGuardTechnique.KneeSlicePass,
            },
        };

        // null for OpenGuardKind.None (or a kind without a row).
        public static OpenGuardSpec Of(OpenGuardKind kind)
        {
            for (int i = 0; i < All.Length; i++) if (All[i].Kind == kind) return All[i];
            return null;
        }
    }

    // ---------------------------------------------------------------------
    // Passes and retention answers (open_guard_v1 §12.2, §12.3). Read-only data.
    // ---------------------------------------------------------------------

    public sealed class OpenGuardPassSpec
    {
        public OpenGuardTechnique   Tech;
        public string               Name;
        public int[]                StagePct;    // length of each stage, % of the guard's PassMs
        public string[]             StageLabel;  // what the top is doing in each stage
        public OpenGuardRetention[] Strong;      // per stage: the answer that pushes the pass back
        public OpenGuardRetention[] Stall;       // per stage: the answer that buys time (None: there is none)
    }

    public sealed class OpenGuardRetentionSpec
    {
        public OpenGuardRetention Move;
        public string             Name;
        public long               Ms;
        public float              Cost;          // stamina
        public bool               NeedsHand;     // needs a free hand (at most one grip held)
        public string             Key;
    }

    public static class OpenGuardPassTable
    {
        public const int Stages = 3;   // past the legs -> controlling the hips -> chest to chest

        static OpenGuardPassSpec P(OpenGuardTechnique tech, string name, int pct1, int pct2, int pct3,
                                   string label1, OpenGuardRetention strong1, OpenGuardRetention stall1,
                                   string label2, OpenGuardRetention strong2, OpenGuardRetention stall2,
                                   string label3, OpenGuardRetention strong3)
            => new OpenGuardPassSpec
            {
                Tech = tech, Name = name,
                StagePct = new[] { pct1, pct2, pct3 },
                StageLabel = new[] { label1, label2, label3 },
                Strong = new[] { strong1, strong2, strong3 },
                Stall = new[] { stall1, stall2, OpenGuardRetention.None },
            };

        static OpenGuardRetentionSpec M(OpenGuardRetention move, string name, long ms, float cost, bool needsHand, string key)
            => new OpenGuardRetentionSpec { Move = move, Name = name, Ms = ms, Cost = cost, NeedsHand = needsHand, Key = key };

        public static readonly OpenGuardPassSpec[] All =
        {
            P(OpenGuardTechnique.ToreandoPass, "ブルファイターパス", 45, 55, 45,
              "両膝・裾を持って脚をさばく", OpenGuardRetention.GripBreak,  OpenGuardRetention.LegPummel,
              "横へ回り込む",               OpenGuardRetention.LegPummel,  OpenGuardRetention.HipEscape,
              "胸を合わせる",               OpenGuardRetention.HipEscape),
            P(OpenGuardTechnique.LegDragPass, "レッグドラッグ", 50, 50, 45,
              "脚を横へ流す",               OpenGuardRetention.LegPummel,  OpenGuardRetention.GripBreak,
              "腰を横に向けさせる",         OpenGuardRetention.HipEscape,  OpenGuardRetention.Frame,
              "背中側から胸を合わせる",     OpenGuardRetention.Frame),
            P(OpenGuardTechnique.KneeSlicePass, "ニースライスパス", 55, 50, 40,
              "膝を太腿に割り入れる",       OpenGuardRetention.KneeShield, OpenGuardRetention.LegPummel,
              "膝を滑らせて腰を越える",     OpenGuardRetention.Frame,      OpenGuardRetention.HipEscape,
              "脇を差して胸を合わせる",     OpenGuardRetention.HipEscape),
            P(OpenGuardTechnique.SmashPass, "スマッシュパス", 60, 50, 35,
              "両膝をまとめて横へ倒す",     OpenGuardRetention.Frame,      OpenGuardRetention.KneeShield,
              "腰に体重を乗せる",           OpenGuardRetention.HipEscape,  OpenGuardRetention.Frame,
              "胸を合わせる",               OpenGuardRetention.Invert),
            P(OpenGuardTechnique.PressurePass, "プレッシャーパス", 60, 50, 35,
              "脚を抱えて体重をかける",     OpenGuardRetention.KneeShield, OpenGuardRetention.Frame,
              "腰を潰して越える",           OpenGuardRetention.HipEscape,  OpenGuardRetention.Frame,
              "肩で顔を押さえる",           OpenGuardRetention.Frame),
            P(OpenGuardTechnique.HalfGuardPass, "ハーフガードパス", 55, 50, 40,
              "挟まれた膝を抜きにかかる",   OpenGuardRetention.KneeShield, OpenGuardRetention.Frame,
              "クロスフェイスで腰を止める", OpenGuardRetention.Frame,      OpenGuardRetention.HipEscape,
              "膝を抜いて胸を合わせる",     OpenGuardRetention.HipEscape),
            P(OpenGuardTechnique.BackStepPass, "バックステップパス", 50, 55, 40,
              "足を抜いて背を向けて回る",   OpenGuardRetention.LegPummel,  OpenGuardRetention.Invert,
              "腰の横に着く",               OpenGuardRetention.Invert,     OpenGuardRetention.HipEscape,
              "胸を合わせる",               OpenGuardRetention.Frame),
            P(OpenGuardTechnique.StackPass, "スタックパス", 55, 55, 35,
              "両脚を担ぐ",                 OpenGuardRetention.Frame,      OpenGuardRetention.GripBreak,
              "腰を浮かせて畳む",           OpenGuardRetention.Invert,     OpenGuardRetention.HipEscape,
              "脚を横へ流して胸を合わせる", OpenGuardRetention.HipEscape),
        };

        public static readonly OpenGuardRetentionSpec[] Moves =
        {
            M(OpenGuardRetention.Frame,      "フレーム",         300, 0.03f, true,  "A"),
            M(OpenGuardRetention.HipEscape,  "ヒップエスケープ", 450, 0.06f, false, "S"),
            M(OpenGuardRetention.KneeShield, "ニーシールド",     400, 0.04f, false, "D"),
            M(OpenGuardRetention.LegPummel,  "足を戻す",         450, 0.05f, false, "Z"),
            M(OpenGuardRetention.Invert,     "インバート",       600, 0.09f, false, "X"),
            M(OpenGuardRetention.GripBreak,  "握りを切る",       350, 0.03f, true,  "G"),
        };

        // null for a technique that is not a pass.
        public static OpenGuardPassSpec Of(OpenGuardTechnique tech)
        {
            for (int i = 0; i < All.Length; i++) if (All[i].Tech == tech) return All[i];
            return null;
        }

        // null for OpenGuardRetention.None.
        public static OpenGuardRetentionSpec Move(OpenGuardRetention move)
        {
            for (int i = 0; i < Moves.Length; i++) if (Moves[i].Move == move) return Moves[i];
            return null;
        }
    }

    // ---------------------------------------------------------------------
    // State
    // ---------------------------------------------------------------------

    // athlete_attributes_v1 §7.5b: time multipliers for this pair (0 = 1).
    public struct OpenGuardMods
    {
        public float Bottom, Sweep, Recover;       // the bottom's moves / sweeps / closing the guard and retention
        public float Top, Strip, Clear, Pass;      // the top's stances / grip strips / hook clears / pass stages
    }

    public struct OpenGuardState
    {
        public OpenGuardMods Mods;
        public bool Over;
        public long StartMs;

        public OpenGuardKind Kind;       // the guard standing now (None: feet not placed)
        public OpenGuardKind LastKind;   // the last guard that stood (names the pass, allows the re-guard)
        public int  Sleeves;             // 0..2
        public bool Collar, Ankle, Underhook;
        public OpenGuardKind LockedKind; // a cleared guard cannot be rebuilt at once
        public long LockedUntilMs;

        // Bottom: the move in progress.
        public OpenGuardBottomAct BMove;
        public OpenGuardGrip      BGrip;
        public OpenGuardKind      BTarget;
        public int                BTech;
        public long BMoveStartMs, BMoveDurMs;
        public long BottomBusyUntilMs;   // cannot start a move before this (feet cleared, technique stopped)
        public long BottomReadyMs;       // when the bottom last became free (seeds the AI's delays)

        // Top: the move in progress, and the stance held.
        public OpenGuardTopAction TMove;
        public long TMoveStartMs, TMoveDurMs;
        public OpenGuardTechnique PassTech;
        public OpenGuardStance    Stance;
        public long StanceSinceMs;
        public long TopBusyUntilMs;
        public long TopReadyMs;

        // The pass in progress (§12). TMove is Pass; PassTech says which one.
        public int   PassStage;          // 0: no pass; 1..3
        public long  PassStageStartMs, PassStageDurMs;
        public long  PassReadMs;         // when the pass was started / last changed (what the bottom has to read)
        public float PassPeak;           // the furthest this pass has got (0..1 over the three stages)
        public bool  PassStalled;        // a stalling answer has been used in this stage
        public bool  PassSwitched;       // the pass has been changed in this stage

        // The retention answer in progress (BMove == Retain).
        public OpenGuardRetention BRetain;
        public bool               BEasy;   // issued through Enter (§12.8): slower

        // 0..1. Only the pass / retention fight spends it (§12.5).
        public float BottomStamina, TopStamina;
    }

    // What the renderer needs: which guard, which technique, how far along.
    public struct OpenGuardView
    {
        public OpenGuardKind      Kind;           // None while no guard stands
        public OpenGuardKind      LastKind;
        public OpenGuardTechnique Technique;      // the bottom's technique in progress (None otherwise)
        public float              Progress;       // 0..1 of that technique
        public OpenGuardKind      EnterTarget;    // the guard being formed / changed to (None otherwise)
        public float              EnterProgress;
        public OpenGuardTopAction TopMove;        // Strip / Clear / Base / Posture in progress
        public float              TopProgress;
        public OpenGuardTechnique PassTechnique;  // the pass in progress (None otherwise)
        public float              PassProgress;
        public OpenGuardStance    Stance;
        public int                Sleeves;
        public bool               Collar, Ankle, Underhook;

        // §12
        public int                PassStage;          // 0: no pass; 1..3
        public float              PassStageProgress;  // 0..1 of that stage
        public OpenGuardRetention Retention;          // the answer in progress (None otherwise)
        public float              RetentionProgress;
        public float              BottomStamina, TopStamina;
    }

    public static class OpenGuardOps
    {
        // -- Numbers (open_guard_v1 §5). Per-guard numbers are in OpenGuardTable. --
        public const long TimeLimitMs         = 30000;  // then the referee stands them up
        public const long GripMs              = 400;
        public const long SwitchMs            = 700;    // changing guard, hands included
        public const long StandUpMs           = 1200;
        public const long FastPct             = 75;     // technique time against busy hands / the wrong stance
        public const long StripMs             = 700;
        public const long DefaultPassMs       = 1150;   // passing before any guard stood
        public const long StanceSetMs         = 350;
        public const long StanceCancelExtraMs = 250;    // dropping a strip / clear / pass to take a stance
        public const long ClearStunMs         = 600;    // after the feet are cleared
        public const long RelockMs            = 1500;   // the cleared guard cannot be rebuilt for this long
        public const long StuffedLockMs       = 1300;   // after a technique is stopped
        public const long PassStuffedLockMs   = 500;
        public const long EntryTopDelayMs     = 600;    // the top needs a moment when the exchange starts
        public const int  BackTakePoints      = 4;
        public const float NearPassProgress   = 0.5f;   // a stopped pass earns an advantage from here on

        // -- Pass stages and retention (open_guard_v1 §12.6). Per-pass numbers are in OpenGuardPassTable. --
        public const long  PassStretchPct     = 110;    // scales every stage (balance knob)
        public const long  StallMs            = 350;    // what a stalling answer buys
        public const long  MissLockMs         = 300;    // after an answer that does not fit
        public const long  PushBackExtraMs    = 250;    // the top resettles after being pushed back a stage
        public const long  SwitchKeepPct      = 60;     // the stage restarts at this share of its length when the pass is changed
        public const long  GripDragPct        = 10;     // each grip the bottom holds lengthens a stage by this
        public const long  TiredPct           = 40;     // how much longer things take at zero stamina
        public const float PassStartCost      = 0.05f;
        public const float PassSwitchCost     = 0.04f;
        public const long  AutoRetainExtraMs  = 200;    // an answer issued through Enter
        public const OpenGuardKind DefaultRecoverKind = OpenGuardKind.DeLaRiva;   // recovered before any guard had stood

        // -----------------------------------------------------------------
        // Start
        // -----------------------------------------------------------------

        // The closed guard opened / a guard was pulled: no guard stands yet; the
        // bottom keeps the grips it had (sleeves 0..2, one collar grip).
        public static OpenGuardState Initial(long nowMs, int sleeves, bool collar)
        {
            int sl = sleeves < 0 ? 0 : sleeves > 2 ? 2 : sleeves;
            return new OpenGuardState
            {
                StartMs = nowMs,
                Kind = OpenGuardKind.None, LastKind = OpenGuardKind.None,
                Sleeves = sl, Collar = collar && sl < 2,
                LockedKind = OpenGuardKind.None, LockedUntilMs = BJJConst.SentinelTimeMs,
                BMove = OpenGuardBottomAct.None, BMoveStartMs = nowMs,
                BottomBusyUntilMs = BJJConst.SentinelTimeMs, BottomReadyMs = nowMs,
                TMove = OpenGuardTopAction.None, TMoveStartMs = nowMs,
                PassTech = OpenGuardTechnique.None,
                Stance = OpenGuardStance.Neutral, StanceSinceMs = nowMs,
                TopBusyUntilMs = nowMs + EntryTopDelayMs, TopReadyMs = nowMs + EntryTopDelayMs,
                PassStage = 0, PassStageStartMs = nowMs, PassReadMs = nowMs,
                BRetain = OpenGuardRetention.None,
                BottomStamina = 1f, TopStamina = 1f,
            };
        }

        // Hand over the stamina of the two athletes (0..1). Without this both start full.
        public static OpenGuardState WithStamina(OpenGuardState s, float bottom, float top)
        {
            s.BottomStamina = Clamp01(bottom);
            s.TopStamina = Clamp01(top);
            return s;
        }

        // Start with a guard already standing (pulled straight into it).
        public static OpenGuardState InitialFormed(long nowMs, OpenGuardKind kind)
        {
            OpenGuardState s = Initial(nowMs, 0, false);
            OpenGuardSpec sp = OpenGuardTable.Of(kind);
            if (sp != null)
            {
                TakeGrips(ref s, sp);
                s.Kind = kind; s.LastKind = kind;
            }
            return s;
        }

        // -----------------------------------------------------------------
        // Reading the state
        // -----------------------------------------------------------------

        static void TakeGrips(ref OpenGuardState s, OpenGuardSpec sp)
        {
            s.Sleeves = sp.Sleeves; s.Collar = sp.Collar; s.Ankle = sp.Ankle; s.Underhook = sp.Underhook;
        }

        public static int TotalGrips(OpenGuardState s)
            => s.Sleeves + (s.Collar ? 1 : 0) + (s.Ankle ? 1 : 0) + (s.Underhook ? 1 : 0);

        public static int FullGrips(OpenGuardSpec sp)
            => sp.Sleeves + (sp.Collar ? 1 : 0) + (sp.Ankle ? 1 : 0) + (sp.Underhook ? 1 : 0);

        // How many of this guard's own grips are held.
        public static int HeldOf(OpenGuardState s, OpenGuardSpec sp)
        {
            int n = s.Sleeves < sp.Sleeves ? s.Sleeves : sp.Sleeves;
            if (sp.Collar && s.Collar) n++;
            if (sp.Ankle && s.Ankle) n++;
            if (sp.Underhook && s.Underhook) n++;
            return n;
        }

        static bool Satisfies(OpenGuardState s, OpenGuardSpec sp) => HeldOf(s, sp) >= FullGrips(sp);

        static bool Holds(OpenGuardState s, OpenGuardGrip g)
        {
            switch (g)
            {
                case OpenGuardGrip.Sleeve: return s.Sleeves > 0;
                case OpenGuardGrip.Collar: return s.Collar;
                case OpenGuardGrip.Ankle:  return s.Ankle;
                default:                   return s.Underhook;
            }
        }

        // A grip this guard needs and the bottom does not have.
        static bool Missing(OpenGuardState s, OpenGuardSpec sp, OpenGuardGrip g)
        {
            switch (g)
            {
                case OpenGuardGrip.Sleeve: return s.Sleeves < sp.Sleeves;
                case OpenGuardGrip.Collar: return sp.Collar && !s.Collar;
                case OpenGuardGrip.Ankle:  return sp.Ankle && !s.Ankle;
                default:                   return sp.Underhook && !s.Underhook;
            }
        }

        static bool Locked(OpenGuardState s, OpenGuardKind k, long nowMs)
            => k != OpenGuardKind.None && s.LockedKind == k
               && s.LockedUntilMs != BJJConst.SentinelTimeMs && nowMs < s.LockedUntilMs;

        public static bool BottomBusy(OpenGuardState s, long nowMs)
            => s.BottomBusyUntilMs != BJJConst.SentinelTimeMs && nowMs < s.BottomBusyUntilMs;

        public static bool TopBusy(OpenGuardState s, long nowMs)
            => s.TopBusyUntilMs != BJJConst.SentinelTimeMs && nowMs < s.TopBusyUntilMs;

        static bool Contains(OpenGuardKind[] list, OpenGuardKind k)
        {
            for (int i = 0; i < list.Length; i++) if (list[i] == k) return true;
            return false;
        }

        static bool GripOk(OpenGuardState s, OpenGuardGrip g)
        {
            if (TotalGrips(s) >= 2) return false;
            if (s.Kind == OpenGuardKind.None) return g == OpenGuardGrip.Sleeve ? s.Sleeves < 2 : !Holds(s, g);
            return Missing(s, OpenGuardTable.Of(s.Kind), g);
        }

        // 0 = cannot enter; 1 = the grips are there, place the feet;
        // 2 = change from the standing (or just-cleared) guard, hands included.
        public static int EnterMode(OpenGuardState s, OpenGuardKind target, long nowMs)
        {
            OpenGuardSpec sp = OpenGuardTable.Of(target);
            if (sp == null || target == s.Kind || Locked(s, target, nowMs)) return 0;
            if (Passing(s) && s.PassStage >= 2) return 0;   // past the legs: only retention answers work (§12.1)
            if (s.Kind == OpenGuardKind.None && sp.FromScratch && Satisfies(s, sp)) return 1;
            OpenGuardSpec src = OpenGuardTable.Of(s.Kind != OpenGuardKind.None ? s.Kind : s.LastKind);
            if (src != null && TotalGrips(s) >= 1 && Contains(src.Switches, target)) return 2;
            return 0;
        }

        static bool TechOk(OpenGuardState s, int tech)
        {
            OpenGuardSpec sp = OpenGuardTable.Of(s.Kind);
            return sp != null && tech >= 0 && tech < sp.Techs.Length && HeldOf(s, sp) >= sp.Techs[tech].MinGrips;
        }

        static bool StripOk(OpenGuardState s)
        {
            if (TotalGrips(s) <= 0) return false;
            return s.Kind == OpenGuardKind.None || OpenGuardTable.Of(s.Kind).Strippable;
        }

        static bool ClearOk(OpenGuardState s)
        {
            if (s.Kind == OpenGuardKind.None) return false;
            OpenGuardSpec sp = OpenGuardTable.Of(s.Kind);
            return !(sp.ClearNeedsStrip && Satisfies(s, sp));
        }

        // Can the bottom start this move now?
        public static bool CanBottom(OpenGuardState s, OpenGuardBottomAction a, long nowMs)
        {
            if (s.Over || BottomBusy(s, nowMs)) return false;
            bool easy;
            a = Resolve(s, a, nowMs, out easy);
            switch (a.Act)
            {
                case OpenGuardBottomAct.Retain:  return RetainOk(s, a.Retention);
                case OpenGuardBottomAct.Grip:    return GripOk(s, a.Grip);
                case OpenGuardBottomAct.Enter:   return EnterMode(s, a.Target, nowMs) != 0;
                case OpenGuardBottomAct.Attack:  return TechOk(s, a.Tech);
                case OpenGuardBottomAct.StandUp: return s.Kind == OpenGuardKind.None && s.TMove != OpenGuardTopAction.Pass;
                default:                         return false;
            }
        }

        // Can the top start this move now?
        public static bool CanTop(OpenGuardState s, OpenGuardTopAction a, long nowMs)
        {
            if (s.Over || TopBusy(s, nowMs)) return false;
            switch (a)
            {
                case OpenGuardTopAction.Strip:   return StripOk(s);
                case OpenGuardTopAction.Clear:   return ClearOk(s);
                case OpenGuardTopAction.Pass:
                case OpenGuardTopAction.PassAlt:
                    // A pass in progress can be changed to the other one, once per stage, before the chest is down.
                    if (s.TMove == OpenGuardTopAction.Pass)
                        return s.PassStage >= 1 && s.PassStage < OpenGuardPassTable.Stages && !s.PassSwitched
                               && s.PassTech != (a == OpenGuardTopAction.PassAlt ? AltPass(s) : PrimaryPass(s));
                    return s.Kind == OpenGuardKind.None;
                case OpenGuardTopAction.Base:    return !(s.TMove == OpenGuardTopAction.None && s.Stance == OpenGuardStance.Based);
                case OpenGuardTopAction.Posture: return !(s.TMove == OpenGuardTopAction.None && s.Stance == OpenGuardStance.Postured);
                default:                         return false;
            }
        }

        // Why CanBottom says no, in the player's words ("" when there is nothing to say).
        // Starts with the cause: 手順 (the conditions are not there) or タイミング (not yet).
        public static string WhyNotBottom(OpenGuardState s, OpenGuardBottomAction a, long nowMs)
        {
            if (s.Over) return "";
            if (BottomBusy(s, nowMs)) return "タイミング　前の動きが終わっていない";
            bool easy;
            a = Resolve(s, a, nowMs, out easy);
            switch (a.Act)
            {
                case OpenGuardBottomAct.Retain:
                {
                    if (!Passing(s)) return "手順　相手がパスに来ていない";
                    if (s.Kind != OpenGuardKind.None) return "手順　ガードが残っている間は使わない";
                    OpenGuardRetentionSpec m = OpenGuardPassTable.Move(a.Retention);
                    if (m != null && s.BottomStamina < m.Cost) return "手順　スタミナが足りない";
                    return "手順　両手がふさがっている（握りを 1 つ離す）";
                }
                case OpenGuardBottomAct.Grip:
                    if (TotalGrips(s) >= 2) return "手順　両手がふさがっている";
                    return s.Kind == OpenGuardKind.None ? "手順　その握りはもう持っている" : "手順　このガードには要らない握り";
                case OpenGuardBottomAct.Enter:
                    return "手順　握りが足りない（先に握りをそろえる）";
                case OpenGuardBottomAct.Attack:
                {
                    OpenGuardSpec sp = OpenGuardTable.Of(s.Kind);
                    if (sp == null) return "手順　先にガードを作る（握る → 足を置く）";
                    if (a.Tech < 0 || a.Tech >= sp.Techs.Length) return "手順　このガードにその技はない";
                    return "手順　握りが足りない（切られた握りを取り直す）";
                }
                case OpenGuardBottomAct.StandUp:
                    return s.TMove == OpenGuardTopAction.Pass ? "手順　パスされている最中は立てない" : "手順　ガードを解いてから立つ";
                default: return "";
            }
        }

        public static string WhyNotTop(OpenGuardState s, OpenGuardTopAction a, long nowMs)
        {
            if (s.Over) return "";
            if (TopBusy(s, nowMs)) return "タイミング　前の動きが終わっていない";
            switch (a)
            {
                case OpenGuardTopAction.Strip:
                    return TotalGrips(s) <= 0 ? "手順　切る握りがない" : "手順　このガードの握りは切れない（先に足を外す）";
                case OpenGuardTopAction.Clear:
                    return s.Kind == OpenGuardKind.None ? "手順　外す足がない" : "手順　先に握りを切る";
                case OpenGuardTopAction.Pass:
                case OpenGuardTopAction.PassAlt:
                    if (s.TMove == OpenGuardTopAction.Pass)
                        return s.PassSwitched ? "手順　パスの切り替えは 1 段に 1 回" : "手順　いまは切り替えられない";
                    return "手順　ガードが残っている（握りを切って足を外してから）";
                case OpenGuardTopAction.Base:
                case OpenGuardTopAction.Posture:
                    return "手順　もうその構え";
                default: return "";
            }
        }

        // What the action is called, for the input echo.
        public static string ActionName(OpenGuardState s, OpenGuardBottomAction a)
        {
            switch (a.Act)
            {
                case OpenGuardBottomAct.Retain: return RetentionName(a.Retention);
                case OpenGuardBottomAct.Grip:
                    return a.Grip == OpenGuardGrip.Sleeve ? "袖を握る" : a.Grip == OpenGuardGrip.Collar ? "襟を握る"
                         : a.Grip == OpenGuardGrip.Ankle ? "足首を握る" : "脇を差す";
                case OpenGuardBottomAct.Enter: return GuardName(a.Target) + "を作る";
                case OpenGuardBottomAct.Attack:
                {
                    OpenGuardSpec sp = OpenGuardTable.Of(s.Kind);
                    return sp != null && a.Tech >= 0 && a.Tech < sp.Techs.Length ? sp.Techs[a.Tech].Name : "技を仕掛ける";
                }
                case OpenGuardBottomAct.StandUp: return "立つ";
                default: return "";
            }
        }

        public static string ActionName(OpenGuardState s, OpenGuardTopAction a)
        {
            switch (a)
            {
                case OpenGuardTopAction.Strip:   return "握りを切る";
                case OpenGuardTopAction.Clear:   return "足を外す";
                case OpenGuardTopAction.Pass:    return s.TMove == OpenGuardTopAction.Pass ? "パスを切り替える" : "パスを仕掛ける";
                case OpenGuardTopAction.PassAlt: return s.TMove == OpenGuardTopAction.Pass ? "パスを切り替える" : "別のパスを仕掛ける";
                case OpenGuardTopAction.Base:    return StanceLabel(OpenGuardStance.Based);
                case OpenGuardTopAction.Posture: return StanceLabel(OpenGuardStance.Postured);
                default: return "";
            }
        }

        // The guards the bottom can enter now, in table order.
        public static OpenGuardKind[] Enterable(OpenGuardState s, long nowMs)
        {
            var list = new List<OpenGuardKind>(4);
            if (s.Over || BottomBusy(s, nowMs)) return list.ToArray();
            for (int i = 0; i < OpenGuardTable.All.Length; i++)
                if (EnterMode(s, OpenGuardTable.All[i].Kind, nowMs) != 0) list.Add(OpenGuardTable.All[i].Kind);
            // §12.8: with a pass on and no guard to rebuild, Enter stands for the answer
            // that fits; offer the guard that answer would recover.
            if (list.Count == 0 && Passing(s))
            {
                OpenGuardRetention r = AutoRetention(s);
                if (r != OpenGuardRetention.None) list.Add(RecoverKind(s, r));
            }
            return list.ToArray();
        }

        // -----------------------------------------------------------------
        // Pass stages and retention (open_guard_v1 §12)
        // -----------------------------------------------------------------

        static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;

        public static bool Passing(OpenGuardState s) => s.TMove == OpenGuardTopAction.Pass && s.PassStage >= 1;

        // The two passes on offer against the guard that last stood (§12.4).
        public static OpenGuardTechnique PrimaryPass(OpenGuardState s)
        {
            OpenGuardSpec sp = OpenGuardTable.Of(s.LastKind);
            return sp != null ? sp.Pass : OpenGuardTechnique.ToreandoPass;
        }

        public static OpenGuardTechnique AltPass(OpenGuardState s)
        {
            OpenGuardSpec sp = OpenGuardTable.Of(s.LastKind);
            return sp != null ? sp.AltPass : OpenGuardTechnique.LegDragPass;
        }

        // Everything takes longer on low stamina.
        static long Tired(long ms, float stamina)
        {
            long lack = (long)((1f - Clamp01(stamina)) * 100f + 0.5f);
            return ms * (100 + TiredPct * lack / 100) / 100;
        }

        static long StageMs(OpenGuardState s, OpenGuardTechnique pass, int stage)
        {
            OpenGuardPassSpec p = OpenGuardPassTable.Of(pass);
            OpenGuardSpec sp = OpenGuardTable.Of(s.LastKind);
            long ms = (sp != null ? sp.PassMs : DefaultPassMs) * p.StagePct[stage - 1] / 100 * PassStretchPct / 100;
            ms = ms * (100 + GripDragPct * TotalGrips(s)) / 100;
            return Scaled(Tired(ms, s.TopStamina), s.Mods.Pass);
        }

        // What this answer does against this pass at this stage.
        public static OpenGuardRetentionEffect EffectOf(OpenGuardTechnique pass, int stage, OpenGuardRetention move)
        {
            OpenGuardPassSpec p = OpenGuardPassTable.Of(pass);
            if (p == null || stage < 1 || stage > OpenGuardPassTable.Stages || move == OpenGuardRetention.None)
                return OpenGuardRetentionEffect.Miss;
            if (p.Strong[stage - 1] == move) return OpenGuardRetentionEffect.Strong;
            if (p.Stall[stage - 1] == move) return OpenGuardRetentionEffect.Stall;
            return OpenGuardRetentionEffect.Miss;
        }

        // The guard that stands when this answer stops the pass.
        public static OpenGuardKind RecoverKind(OpenGuardState s, OpenGuardRetention move)
        {
            if (move == OpenGuardRetention.KneeShield) return OpenGuardKind.HalfGuard;
            if (move == OpenGuardRetention.Invert) return OpenGuardKind.ReverseDeLaRiva;
            return s.LastKind != OpenGuardKind.None ? s.LastKind : DefaultRecoverKind;
        }

        static long RetainMs(OpenGuardState s, OpenGuardRetention move, bool easy)
            => Scaled(Tired(OpenGuardPassTable.Move(move).Ms, s.BottomStamina), s.Mods.Recover) + (easy ? AutoRetainExtraMs : 0);

        static bool RetainOk(OpenGuardState s, OpenGuardRetention move)
        {
            OpenGuardRetentionSpec m = OpenGuardPassTable.Move(move);
            if (m == null || !Passing(s) || s.Kind != OpenGuardKind.None) return false;
            if (s.BottomStamina < m.Cost) return false;
            return !m.NeedsHand || TotalGrips(s) <= 1;
        }

        // The answer that fits the pass and the stage right now (None if it cannot be made).
        static OpenGuardRetention AutoRetention(OpenGuardState s)
        {
            if (!Passing(s)) return OpenGuardRetention.None;
            OpenGuardPassSpec p = OpenGuardPassTable.Of(s.PassTech);
            OpenGuardRetention strong = p.Strong[s.PassStage - 1], stall = p.Stall[s.PassStage - 1];
            if (RetainOk(s, strong)) return strong;
            if (stall != OpenGuardRetention.None && !s.PassStalled && RetainOk(s, stall)) return stall;
            return OpenGuardRetention.None;
        }

        // §12.8: while a pass is on and the guard cannot be rebuilt, Enter means the answer that fits.
        static OpenGuardBottomAction Resolve(OpenGuardState s, OpenGuardBottomAction a, long nowMs, out bool easy)
        {
            easy = false;
            if (a.Act == OpenGuardBottomAct.Enter && Passing(s) && EnterMode(s, a.Target, nowMs) == 0)
            {
                OpenGuardRetention r = AutoRetention(s);
                if (r != OpenGuardRetention.None) { easy = true; return OpenGuardBottomAction.Retain(r); }
            }
            return a;
        }

        // 0..1 over the three stages.
        static float PassOverall(OpenGuardState s, long nowMs)
        {
            if (!Passing(s)) return 0f;
            return (s.PassStage - 1 + Fraction(s.PassStageStartMs, s.PassStageDurMs, nowMs)) / OpenGuardPassTable.Stages;
        }

        static void SetStage(ref OpenGuardState s, int stage, long nowMs, long pct)
        {
            s.PassStage = stage;
            s.PassStageStartMs = nowMs;
            s.PassStageDurMs = StageMs(s, s.PassTech, stage) * pct / 100;
            s.PassStalled = false;
        }

        // The pass is stopped by a guard standing in front of it.
        static void StuffPass(ref OpenGuardState s, long nowMs, List<OpenGuardEvent> events, OpenGuardRetention move)
        {
            events.Add(new OpenGuardEvent
            {
                Kind = OpenGuardEventKind.Stuffed, By = OpenGuardRole.Top, Guard = s.Kind,
                Technique = s.PassTech, Progress = s.PassPeak, Retention = move, Stage = s.PassStage,
            });
            EndTop(ref s, nowMs);
            s.TopBusyUntilMs = nowMs + PassStuffedLockMs;
        }

        // The stage the pass will be in at a later time if nothing stops it (4: already through).
        static int StageAt(OpenGuardState s, long atMs)
        {
            int stage = s.PassStage;
            long end = s.PassStageStartMs + s.PassStageDurMs;
            while (atMs >= end && stage <= OpenGuardPassTable.Stages)
            {
                stage++;
                if (stage <= OpenGuardPassTable.Stages) end += StageMs(s, s.PassTech, stage);
            }
            return stage;
        }

        // -----------------------------------------------------------------
        // Durations
        // -----------------------------------------------------------------

        // A technique goes in faster while the top's hands are busy stripping /
        // clearing, or while the top holds the stance that stops the other kind.
        static long AttackMs(OpenGuardState s, int tech)
        {
            OpenGuardTech t = OpenGuardTable.Of(s.Kind).Techs[tech];
            bool wrongStance = s.TMove == OpenGuardTopAction.None && s.Stance != OpenGuardStance.Neutral && s.Stance != t.Stopper;
            bool handsBusy = s.TMove == OpenGuardTopAction.Strip || s.TMove == OpenGuardTopAction.Clear;
            long ms = (wrongStance || handsBusy) ? t.Ms * FastPct / 100 : t.Ms;
            return Scaled(ms, t.Result == OpenGuardResult.Sweep ? s.Mods.Sweep
                            : t.Result == OpenGuardResult.CloseGuard ? s.Mods.Recover : s.Mods.Bottom);
        }

        static long Scaled(long ms, float mul)
        {
            if (mul <= 0f || ms <= 0) return ms;
            long v = (long)(ms * mul + 0.5f);
            return v < 1 ? 1 : v;
        }

        static long BottomDuration(OpenGuardState s, OpenGuardBottomAction a, long nowMs)
        {
            switch (a.Act)
            {
                case OpenGuardBottomAct.Grip:    return Scaled(GripMs, s.Mods.Bottom);
                case OpenGuardBottomAct.Enter:   return Scaled(EnterMode(s, a.Target, nowMs) == 1 ? OpenGuardTable.Of(a.Target).EnterMs : SwitchMs, s.Mods.Bottom);
                case OpenGuardBottomAct.Attack:  return AttackMs(s, a.Tech);
                case OpenGuardBottomAct.StandUp: return Scaled(StandUpMs, s.Mods.Bottom);
                default:                         return 0;
            }
        }

        static bool TopWorking(OpenGuardTopAction m)
            => m == OpenGuardTopAction.Strip || m == OpenGuardTopAction.Clear || m == OpenGuardTopAction.Pass;

        static long TopDuration(OpenGuardState s, OpenGuardTopAction a)
        {
            switch (a)
            {
                case OpenGuardTopAction.Strip: return Scaled(StripMs, s.Mods.Strip);
                case OpenGuardTopAction.Clear: return Scaled(OpenGuardTable.Of(s.Kind).ClearMs, s.Mods.Clear);
                case OpenGuardTopAction.Pass:
                case OpenGuardTopAction.PassAlt:
                {
                    // The three stages, if nothing pushes the pass back.
                    OpenGuardTechnique pass = a == OpenGuardTopAction.PassAlt ? AltPass(s) : PrimaryPass(s);
                    return StageMs(s, pass, 1) + StageMs(s, pass, 2) + StageMs(s, pass, 3);
                }
                case OpenGuardTopAction.Base:
                case OpenGuardTopAction.Posture:
                    return Scaled(StanceSetMs, s.Mods.Top) + (TopWorking(s.TMove) ? StanceCancelExtraMs : 0);
                default: return 0;
            }
        }

        // -----------------------------------------------------------------
        // Step
        // -----------------------------------------------------------------

        static void EndBottom(ref OpenGuardState s, long nowMs) { s.BMove = OpenGuardBottomAct.None; s.BottomReadyMs = nowMs; }
        static void EndTop(ref OpenGuardState s, long nowMs)    { s.TMove = OpenGuardTopAction.None; s.TopReadyMs = nowMs; s.PassStage = 0; }

        static bool SameMove(OpenGuardState s, OpenGuardBottomAction a)
        {
            if (s.BMove != a.Act) return false;
            switch (a.Act)
            {
                case OpenGuardBottomAct.Grip:   return s.BGrip == a.Grip;
                case OpenGuardBottomAct.Enter:  return s.BTarget == a.Target;
                case OpenGuardBottomAct.Attack: return s.BTech == a.Tech;
                case OpenGuardBottomAct.Retain: return s.BRetain == a.Retention;
                default:                        return true;
            }
        }

        static bool TakeAway(ref OpenGuardState s, OpenGuardGrip g)
        {
            if (!Holds(s, g)) return false;
            switch (g)
            {
                case OpenGuardGrip.Sleeve: s.Sleeves--; break;
                case OpenGuardGrip.Collar: s.Collar = false; break;
                case OpenGuardGrip.Ankle:  s.Ankle = false; break;
                default:                   s.Underhook = false; break;
            }
            return true;
        }

        // The guard's own first choice, then ankle, underhook, collar, sleeve.
        static void StripOne(ref OpenGuardState s)
        {
            OpenGuardGrip first = s.Kind != OpenGuardKind.None ? OpenGuardTable.Of(s.Kind).StripFirst : OpenGuardGrip.Ankle;
            if (TakeAway(ref s, first)) return;
            if (TakeAway(ref s, OpenGuardGrip.Ankle)) return;
            if (TakeAway(ref s, OpenGuardGrip.Underhook)) return;
            if (TakeAway(ref s, OpenGuardGrip.Collar)) return;
            TakeAway(ref s, OpenGuardGrip.Sleeve);
        }

        static bool StillValid(OpenGuardState s, long nowMs)
        {
            switch (s.BMove)
            {
                case OpenGuardBottomAct.Grip:    return GripOk(s, s.BGrip);
                case OpenGuardBottomAct.Enter:   return EnterMode(s, s.BTarget, nowMs) != 0;
                case OpenGuardBottomAct.Attack:  return TechOk(s, s.BTech);
                case OpenGuardBottomAct.StandUp: return s.Kind == OpenGuardKind.None;
                case OpenGuardBottomAct.Retain:  return Passing(s) && s.Kind == OpenGuardKind.None;
                default:                         return true;
            }
        }

        static float Fraction(long startMs, long durMs, long nowMs)
        {
            if (durMs <= 0) return 1f;
            float f = (nowMs - startMs) / (float)durMs;
            return f < 0f ? 0f : f > 1f ? 1f : f;
        }

        // One tick. A move, once started, runs by itself: passing None (or the
        // same move again) lets it continue, a different move replaces it.
        public static OpenGuardState Step(OpenGuardState s, OpenGuardBottomAction bottom, OpenGuardTopAction top,
                                          long nowMs, List<OpenGuardEvent> events)
        {
            if (s.Over) return s;
            if (nowMs - s.StartMs >= TimeLimitMs)
            {
                s.Over = true;
                events.Add(new OpenGuardEvent { Kind = OpenGuardEventKind.TimedOut, By = OpenGuardRole.Bottom, Guard = s.Kind });
                return s;
            }

            if (Passing(s))
            {
                float reached = PassOverall(s, nowMs);
                if (reached > s.PassPeak) s.PassPeak = reached;
            }

            // 1. The top starts a move, or changes the pass in progress to its other pass.
            bool wantsPass = top == OpenGuardTopAction.Pass || top == OpenGuardTopAction.PassAlt;
            if (wantsPass && s.TMove == OpenGuardTopAction.Pass)
            {
                if (CanTop(s, top, nowMs))
                {
                    s.PassTech = top == OpenGuardTopAction.PassAlt ? AltPass(s) : PrimaryPass(s);
                    s.TopStamina = Clamp01(s.TopStamina - PassSwitchCost);
                    SetStage(ref s, s.PassStage, nowMs, SwitchKeepPct);
                    s.PassSwitched = true;
                    s.PassReadMs = nowMs;
                    events.Add(new OpenGuardEvent { Kind = OpenGuardEventKind.PassSwitched, By = OpenGuardRole.Top,
                                                    Guard = s.LastKind, Technique = s.PassTech, Stage = s.PassStage });
                }
            }
            else if (top != OpenGuardTopAction.None && top != s.TMove && CanTop(s, top, nowMs))
            {
                long dur = TopDuration(s, top);
                s.PassStage = 0;   // whatever replaces a pass ends it
                s.TMove = wantsPass ? OpenGuardTopAction.Pass : top; s.TMoveStartMs = nowMs; s.TMoveDurMs = dur;
                s.Stance = OpenGuardStance.Neutral; s.StanceSinceMs = nowMs;
                if (wantsPass)
                {
                    s.PassTech = top == OpenGuardTopAction.PassAlt ? AltPass(s) : PrimaryPass(s);
                    s.TopStamina = Clamp01(s.TopStamina - PassStartCost);
                    SetStage(ref s, 1, nowMs, 100);
                    s.PassSwitched = false;
                    s.PassReadMs = nowMs;
                    s.PassPeak = 0f;
                    events.Add(new OpenGuardEvent { Kind = OpenGuardEventKind.PassStarted, By = OpenGuardRole.Top,
                                                    Guard = s.LastKind, Technique = s.PassTech, Stage = 1 });
                    // Standing up does not work against someone coming in to pass.
                    if (s.BMove == OpenGuardBottomAct.StandUp) EndBottom(ref s, nowMs);
                }
            }

            // 2. The bottom starts a move.
            bool easy;
            bottom = Resolve(s, bottom, nowMs, out easy);
            if (bottom.Act != OpenGuardBottomAct.None && CanBottom(s, bottom, nowMs) && !SameMove(s, bottom))
            {
                long dur = bottom.Act == OpenGuardBottomAct.Retain ? RetainMs(s, bottom.Retention, easy)
                                                                   : BottomDuration(s, bottom, nowMs);
                s.BMove = bottom.Act; s.BGrip = bottom.Grip; s.BTarget = bottom.Target; s.BTech = bottom.Tech;
                s.BRetain = bottom.Retention; s.BEasy = easy;
                s.BMoveStartMs = nowMs; s.BMoveDurMs = dur;
                if (bottom.Act == OpenGuardBottomAct.Retain)
                {
                    s.BottomStamina = Clamp01(s.BottomStamina - OpenGuardPassTable.Move(bottom.Retention).Cost);
                    events.Add(new OpenGuardEvent { Kind = OpenGuardEventKind.RetentionStarted, By = OpenGuardRole.Bottom,
                                                    Guard = s.LastKind, Technique = s.PassTech,
                                                    Retention = bottom.Retention, Stage = s.PassStage });
                }
                if (bottom.Act == OpenGuardBottomAct.Attack)
                {
                    OpenGuardTech t = OpenGuardTable.Of(s.Kind).Techs[bottom.Tech];
                    events.Add(new OpenGuardEvent
                    {
                        Kind = t.Result == OpenGuardResult.Sweep ? OpenGuardEventKind.SweepStarted : OpenGuardEventKind.EntryStarted,
                        By = OpenGuardRole.Bottom, Guard = s.Kind, Technique = t.Tech,
                    });
                }
            }

            // 3. The top's stance is set.
            if ((s.TMove == OpenGuardTopAction.Base || s.TMove == OpenGuardTopAction.Posture) && nowMs - s.TMoveStartMs >= s.TMoveDurMs)
            {
                s.Stance = s.TMove == OpenGuardTopAction.Base ? OpenGuardStance.Based : OpenGuardStance.Postured;
                s.StanceSinceMs = nowMs;
                EndTop(ref s, nowMs);
            }

            // 4. The bottom's move finishes.
            if (s.BMove != OpenGuardBottomAct.None && nowMs - s.BMoveStartMs >= s.BMoveDurMs)
            {
                switch (s.BMove)
                {
                    case OpenGuardBottomAct.Grip:
                        if (GripOk(s, s.BGrip))
                        {
                            switch (s.BGrip)
                            {
                                case OpenGuardGrip.Sleeve: s.Sleeves++; break;
                                case OpenGuardGrip.Collar: s.Collar = true; break;
                                case OpenGuardGrip.Ankle:  s.Ankle = true; break;
                                default:                   s.Underhook = true; break;
                            }
                        }
                        EndBottom(ref s, nowMs);
                        break;

                    case OpenGuardBottomAct.Enter:
                    {
                        OpenGuardKind prev = s.Kind;
                        OpenGuardSpec sp = OpenGuardTable.Of(s.BTarget);
                        EndBottom(ref s, nowMs);
                        TakeGrips(ref s, sp);
                        s.Kind = sp.Kind; s.LastKind = sp.Kind;
                        events.Add(new OpenGuardEvent
                        {
                            Kind = prev != OpenGuardKind.None ? OpenGuardEventKind.Switched : OpenGuardEventKind.GuardFormed,
                            By = OpenGuardRole.Bottom, Guard = sp.Kind,
                        });
                        s.TopReadyMs = nowMs;
                        if (s.TMove == OpenGuardTopAction.Pass)
                        {
                            // Guard recovered in front of the pass.
                            StuffPass(ref s, nowMs, events, OpenGuardRetention.None);
                        }
                        else if (s.TMove == OpenGuardTopAction.Strip || s.TMove == OpenGuardTopAction.Clear)
                        {
                            EndTop(ref s, nowMs);   // the grip / feet it was working on have moved
                        }
                        break;
                    }

                    case OpenGuardBottomAct.Attack:
                    {
                        OpenGuardTech t = OpenGuardTable.Of(s.Kind).Techs[s.BTech];
                        if (s.Stance == t.Stopper)
                        {
                            events.Add(new OpenGuardEvent { Kind = OpenGuardEventKind.Stuffed, By = OpenGuardRole.Bottom,
                                                            Guard = s.Kind, Technique = t.Tech, Progress = 1f });
                            EndBottom(ref s, nowMs);
                            s.BottomBusyUntilMs = nowMs + StuffedLockMs;
                            s.TopReadyMs = nowMs;
                            break;
                        }
                        s.Over = true;
                        var e = new OpenGuardEvent { By = OpenGuardRole.Bottom, Guard = s.Kind, Technique = t.Tech, Progress = 1f };
                        switch (t.Result)
                        {
                            case OpenGuardResult.Sweep:    e.Kind = OpenGuardEventKind.Swept; break;
                            case OpenGuardResult.BackTake: e.Kind = OpenGuardEventKind.BackTaken; break;
                            case OpenGuardResult.Submission:
                            {
                                e.Kind = OpenGuardEventKind.SubmissionEntered;
                                Technique sim;
                                e.HasSimTechnique = SimTechnique(t.Tech, out sim);
                                e.Submission = sim;
                                break;
                            }
                            default: e.Kind = OpenGuardEventKind.ClosedGuardRecovered; break;
                        }
                        events.Add(e);
                        return s;
                    }

                    case OpenGuardBottomAct.StandUp:
                        s.Over = true;
                        events.Add(new OpenGuardEvent { Kind = OpenGuardEventKind.StoodUp, By = OpenGuardRole.Bottom, Guard = s.Kind });
                        return s;

                    case OpenGuardBottomAct.Retain:
                    {
                        // The answer is judged against the pass and the stage as they are now.
                        OpenGuardRetention move = s.BRetain;
                        EndBottom(ref s, nowMs);
                        if (!Passing(s)) break;
                        OpenGuardRetentionEffect effect = EffectOf(s.PassTech, s.PassStage, move);
                        if (effect == OpenGuardRetentionEffect.Strong && s.PassStage == 1)
                        {
                            // Pushed all the way out: the guard stands again.
                            OpenGuardSpec sp = OpenGuardTable.Of(RecoverKind(s, move));
                            TakeGrips(ref s, sp);
                            s.Kind = sp.Kind; s.LastKind = sp.Kind;
                            events.Add(new OpenGuardEvent { Kind = OpenGuardEventKind.GuardFormed, By = OpenGuardRole.Bottom,
                                                            Guard = sp.Kind, Retention = move });
                            StuffPass(ref s, nowMs, events, move);
                        }
                        else if (effect == OpenGuardRetentionEffect.Strong)
                        {
                            SetStage(ref s, s.PassStage - 1, nowMs, 100);
                            s.PassStageDurMs += PushBackExtraMs;
                            s.PassSwitched = false;
                            events.Add(new OpenGuardEvent { Kind = OpenGuardEventKind.PassPushedBack, By = OpenGuardRole.Bottom,
                                                            Guard = s.LastKind, Technique = s.PassTech, Retention = move,
                                                            Stage = s.PassStage, Progress = PassOverall(s, nowMs) });
                        }
                        else if (effect == OpenGuardRetentionEffect.Stall && !s.PassStalled)
                        {
                            s.PassStageDurMs += StallMs;
                            s.PassStalled = true;
                            events.Add(new OpenGuardEvent { Kind = OpenGuardEventKind.PassStalled, By = OpenGuardRole.Bottom,
                                                            Guard = s.LastKind, Technique = s.PassTech, Retention = move,
                                                            Stage = s.PassStage, Progress = PassOverall(s, nowMs) });
                        }
                        else
                        {
                            s.BottomBusyUntilMs = nowMs + MissLockMs;
                            events.Add(new OpenGuardEvent { Kind = OpenGuardEventKind.RetentionMissed, By = OpenGuardRole.Bottom,
                                                            Guard = s.LastKind, Technique = s.PassTech, Retention = move,
                                                            Stage = s.PassStage, Progress = PassOverall(s, nowMs) });
                        }
                        break;
                    }
                }
            }

            // 5. The pass moves on a stage; past the last one it is through.
            if (Passing(s) && nowMs - s.PassStageStartMs >= s.PassStageDurMs)
            {
                if (s.Kind != OpenGuardKind.None)
                {
                    EndTop(ref s, nowMs);
                }
                else if (s.PassStage >= OpenGuardPassTable.Stages)
                {
                    s.Over = true;
                    events.Add(new OpenGuardEvent { Kind = OpenGuardEventKind.Passed, By = OpenGuardRole.Top,
                                                    Guard = s.LastKind, Technique = s.PassTech, Progress = 1f,
                                                    Stage = OpenGuardPassTable.Stages });
                    return s;
                }
                else
                {
                    SetStage(ref s, s.PassStage + 1, nowMs, 100);
                    s.PassSwitched = false;
                    events.Add(new OpenGuardEvent { Kind = OpenGuardEventKind.PassAdvanced, By = OpenGuardRole.Top,
                                                    Guard = s.LastKind, Technique = s.PassTech, Stage = s.PassStage,
                                                    Progress = PassOverall(s, nowMs) });
                }
            }

            // 5b. The top's strip / clear finishes.
            if (s.TMove != OpenGuardTopAction.Pass && TopWorking(s.TMove) && nowMs - s.TMoveStartMs >= s.TMoveDurMs)
            {
                switch (s.TMove)
                {
                    case OpenGuardTopAction.Strip:
                        if (StripOk(s))
                        {
                            StripOne(ref s);
                            events.Add(new OpenGuardEvent { Kind = OpenGuardEventKind.GripStripped, By = OpenGuardRole.Top, Guard = s.Kind });
                        }
                        EndTop(ref s, nowMs);
                        break;

                    case OpenGuardTopAction.Clear:
                        if (ClearOk(s))
                        {
                            events.Add(new OpenGuardEvent { Kind = OpenGuardEventKind.HookCleared, By = OpenGuardRole.Top, Guard = s.Kind });
                            s.LockedKind = s.Kind; s.LockedUntilMs = nowMs + RelockMs;
                            s.Kind = OpenGuardKind.None;
                            s.BottomBusyUntilMs = nowMs + ClearStunMs;
                            EndBottom(ref s, nowMs);
                        }
                        EndTop(ref s, nowMs);
                        break;

                    default:
                        EndTop(ref s, nowMs);
                        break;
                }
            }

            // 6. Moves that no longer make sense are dropped.
            if (s.TMove == OpenGuardTopAction.Strip && !StripOk(s)) EndTop(ref s, nowMs);
            if (s.TMove == OpenGuardTopAction.Clear && !ClearOk(s)) EndTop(ref s, nowMs);
            if (s.BMove != OpenGuardBottomAct.None && !StillValid(s, nowMs)) EndBottom(ref s, nowMs);
            return s;
        }

        // The closed-guard sim's name for a submission, where it has one.
        public static bool SimTechnique(OpenGuardTechnique t, out Technique sim)
        {
            switch (t)
            {
                case OpenGuardTechnique.Triangle: sim = Technique.Triangle; return true;
                case OpenGuardTechnique.Omoplata: sim = Technique.Omoplata; return true;
                case OpenGuardTechnique.StraightAnkleLock: sim = Technique.StraightAnkleLock; return true;
                default:                          sim = Technique.Triangle; return false;
            }
        }

        // -----------------------------------------------------------------
        // AI (open_guard_v1 §6). Pure: every delay and choice derives from the
        // time the relevant state was entered (OpponentAI.ThinkDelay).
        // -----------------------------------------------------------------

        const int ReactLo0 = 450,   ReactLo1 = 150,   ReactHi0 = 1100,   ReactHi1 = 500;    // answering what the opponent started
        const int ThinkLo0 = 700,   ThinkLo1 = 300,   ThinkHi0 = 1500,   ThinkHi1 = 700;    // choosing the next move
        const int FollowLo0 = 250,  FollowLo1 = 80,   FollowHi0 = 700,   FollowHi1 = 300;   // a move that was already planned
        const int PatientLo0 = 900, PatientLo1 = 500, PatientHi0 = 3000, PatientHi1 = 2000; // the top, before taking a standing guard apart
        const int Misread0 = 30, Misread1 = 0;   // % of techniques the top answers with the wrong stance
        const int Feint0 = 10,   Feint1 = 50;    // % of stopped techniques the bottom turns into the other one
        const int TopStripPct = 30;              // the top strips a grip first although it could clear the feet
        const int BotBusyAttackPct = 55, BotBusySwitchPct = 30;   // the bottom's answer to a strip / clear
        const int AltPassPct = 40;                // the top opens with its second pass (§12.7)
        const int SwitchRead0 = 15, SwitchRead1 = 75;   // % of fitting answers the top sees coming and changes pass on
        const int RetainRead0 = 40, RetainRead1 = 90;   // % of passes the bottom reads correctly

        static int Lerp(int at0, int at1, float skill)
        {
            float sk = skill < 0f ? 0f : skill > 1f ? 1f : skill;
            return (int)(at0 + (at1 - at0) * sk + 0.5f);
        }

        static long React(float skill, long seed, int salt)   => OpponentAI.ThinkDelay(seed, salt, Lerp(ReactLo0, ReactLo1, skill), Lerp(ReactHi0, ReactHi1, skill));
        static long Think(float skill, long seed, int salt)   => OpponentAI.ThinkDelay(seed, salt, Lerp(ThinkLo0, ThinkLo1, skill), Lerp(ThinkHi0, ThinkHi1, skill));
        static long Follow(float skill, long seed, int salt)  => OpponentAI.ThinkDelay(seed, salt, Lerp(FollowLo0, FollowLo1, skill), Lerp(FollowHi0, FollowHi1, skill));
        static long Patient(float skill, long seed, int salt) => OpponentAI.ThinkDelay(seed, salt, Lerp(PatientLo0, PatientLo1, skill), Lerp(PatientHi0, PatientHi1, skill));
        static bool Chance(long seed, int salt, int pct)      => OpponentAI.ThinkDelay(seed, salt, 0, 100) < pct;

        public static OpenGuardTopAction TopAi(OpenGuardState s, long nowMs, float skill)
        {
            if (s.Over || TopBusy(s, nowMs)) return OpenGuardTopAction.None;

            // A technique is coming: take the stance that stops it, after a reaction time.
            if (s.BMove == OpenGuardBottomAct.Attack)
            {
                OpenGuardStance need = OpenGuardTable.Of(s.Kind).Techs[s.BTech].Stopper;
                bool misread = Chance(s.BMoveStartMs, 21, Lerp(Misread0, Misread1, skill));
                OpenGuardStance want = need;
                if (misread) want = need == OpenGuardStance.Based ? OpenGuardStance.Postured : OpenGuardStance.Based;
                OpenGuardTopAction wantAct = want == OpenGuardStance.Based ? OpenGuardTopAction.Base : OpenGuardTopAction.Posture;
                if (s.TMove == wantAct) return OpenGuardTopAction.None;
                if (s.TMove == OpenGuardTopAction.None && s.Stance == want) return OpenGuardTopAction.None;
                // If the feet come off before the technique lands, finish clearing them.
                if (s.TMove == OpenGuardTopAction.Clear && s.TMoveStartMs + s.TMoveDurMs <= s.BMoveStartMs + s.BMoveDurMs)
                    return OpenGuardTopAction.None;
                if (nowMs - s.BMoveStartMs >= React(skill, s.BMoveStartMs, 22)) return wantAct;
                return OpenGuardTopAction.None;
            }

            // Passing: the bottom has started the answer that fits and will finish it in
            // time. Change to the other pass if that answer does not fit it as well.
            if (Passing(s))
            {
                if (s.BMove != OpenGuardBottomAct.Retain) return OpenGuardTopAction.None;
                bool onAlt = s.PassTech != PrimaryPass(s);
                OpenGuardTopAction change = onAlt ? OpenGuardTopAction.Pass : OpenGuardTopAction.PassAlt;
                if (!CanTop(s, change, nowMs)) return OpenGuardTopAction.None;
                OpenGuardTechnique other = onAlt ? PrimaryPass(s) : AltPass(s);
                long landsMs = s.BMoveStartMs + s.BMoveDurMs;
                if (landsMs >= s.PassStageStartMs + s.PassStageDurMs) return OpenGuardTopAction.None;
                if (EffectOf(s.PassTech, s.PassStage, s.BRetain) != OpenGuardRetentionEffect.Strong) return OpenGuardTopAction.None;
                if (EffectOf(other, s.PassStage, s.BRetain) == OpenGuardRetentionEffect.Strong) return OpenGuardTopAction.None;
                if (!Chance(s.BMoveStartMs, 51, Lerp(SwitchRead0, SwitchRead1, skill))) return OpenGuardTopAction.None;
                if (nowMs - s.BMoveStartMs < React(skill, s.BMoveStartMs, 52) / 2) return OpenGuardTopAction.None;
                return change;
            }

            if (s.TMove != OpenGuardTopAction.None) return OpenGuardTopAction.None;

            long seed = s.TopReadyMs;
            if (s.Kind == OpenGuardKind.None)
            {
                // No hurry before any guard has stood; straight into the pass after clearing one.
                long waitPass = s.LastKind == OpenGuardKind.None ? Think(skill, seed, 25) : Follow(skill, seed, 25);
                if (nowMs - seed < waitPass) return OpenGuardTopAction.None;
                return Chance(seed, 27, AltPassPct) ? OpenGuardTopAction.PassAlt : OpenGuardTopAction.Pass;
            }

            // Press on while the bottom recovers from a stopped technique, or the guard is short of a grip.
            OpenGuardSpec sp = OpenGuardTable.Of(s.Kind);
            bool press = BottomBusy(s, nowMs) || !Satisfies(s, sp);
            long wait = press ? Follow(skill, seed, 26) : Patient(skill, seed, 23);
            if (nowMs - seed < wait) return OpenGuardTopAction.None;
            if (!ClearOk(s)) return OpenGuardTopAction.Strip;
            if (sp.Strippable && TotalGrips(s) > 0 && Chance(seed, 24, TopStripPct)) return OpenGuardTopAction.Strip;
            return OpenGuardTopAction.Clear;
        }

        // One of the guards that can be entered now, picked by the seed (None if there is none).
        static OpenGuardKind PickEnter(OpenGuardState s, long nowMs, long seed, int salt)
        {
            OpenGuardSpec[] all = OpenGuardTable.All;
            int n = 0;
            for (int i = 0; i < all.Length; i++) if (EnterMode(s, all[i].Kind, nowMs) != 0) n++;
            if (n == 0) return OpenGuardKind.None;
            long pick = OpponentAI.ThinkDelay(seed, salt, 0, n);
            for (int i = 0; i < all.Length; i++)
            {
                if (EnterMode(s, all[i].Kind, nowMs) == 0) continue;
                if (pick == 0) return all[i].Kind;
                pick--;
            }
            return OpenGuardKind.None;
        }

        // Would the technique land before the top's strip / clear takes it away?
        static bool LandsFirst(OpenGuardState s, int tech, long nowMs)
        {
            if (s.TMove != OpenGuardTopAction.Strip && s.TMove != OpenGuardTopAction.Clear) return true;
            if (s.TMoveStartMs + s.TMoveDurMs > nowMs + AttackMs(s, tech)) return true;
            if (s.TMove == OpenGuardTopAction.Clear) return false;
            OpenGuardSpec sp = OpenGuardTable.Of(s.Kind);
            return HeldOf(s, sp) - 1 >= sp.Techs[tech].MinGrips;
        }

        // One of the techniques available now, picked by weight (-1 if there is none).
        static int PickTech(OpenGuardState s, long nowMs, long seed, int salt, bool onlyLanding)
        {
            OpenGuardTech[] techs = OpenGuardTable.Of(s.Kind).Techs;
            int total = 0;
            for (int i = 0; i < techs.Length; i++)
                if (TechOk(s, i) && (!onlyLanding || LandsFirst(s, i, nowMs))) total += techs[i].AiWeight;
            if (total <= 0) return -1;
            long pick = OpponentAI.ThinkDelay(seed, salt, 0, total);
            for (int i = 0; i < techs.Length; i++)
            {
                if (!(TechOk(s, i) && (!onlyLanding || LandsFirst(s, i, nowMs)))) continue;
                if (pick < techs[i].AiWeight) return i;
                pick -= techs[i].AiWeight;
            }
            return -1;
        }

        static readonly OpenGuardGrip[] GripOrder =
            { OpenGuardGrip.Sleeve, OpenGuardGrip.Collar, OpenGuardGrip.Ankle, OpenGuardGrip.Underhook };

        // A grip the guard still needs and the bottom can take now.
        static bool MissingGrip(OpenGuardState s, OpenGuardSpec sp, out OpenGuardGrip grip)
        {
            for (int i = 0; i < GripOrder.Length; i++)
            {
                if (Missing(s, sp, GripOrder[i]) && GripOk(s, GripOrder[i])) { grip = GripOrder[i]; return true; }
            }
            grip = OpenGuardGrip.Sleeve;
            return false;
        }

        // A technique the given stance does not stop (-1 if there is none).
        static int TechPast(OpenGuardState s, OpenGuardStance stance)
        {
            OpenGuardTech[] techs = OpenGuardTable.Of(s.Kind).Techs;
            for (int i = 0; i < techs.Length; i++)
                if (techs[i].Stopper != stance && TechOk(s, i)) return i;
            return -1;
        }

        // The answer the bottom picks against the pass in progress (None: nothing to do).
        // A correct read takes the answer that fits the stage the pass will be in
        // when the answer lands; a wrong read takes any answer that can be made.
        static OpenGuardRetention PickRetention(OpenGuardState s, long nowMs, float skill, long seed)
        {
            OpenGuardRetentionSpec[] moves = OpenGuardPassTable.Moves;
            if (Chance(seed, 46, Lerp(RetainRead0, RetainRead1, skill)))
            {
                for (int want = 0; want < 2; want++)   // first the answer that pushes back, then the one that buys time
                {
                    for (int i = 0; i < moves.Length; i++)
                    {
                        OpenGuardRetention r = moves[i].Move;
                        if (!RetainOk(s, r)) continue;
                        int stage = StageAt(s, nowMs + RetainMs(s, r, false));
                        OpenGuardRetentionEffect e = EffectOf(s.PassTech, stage, r);
                        if (want == 0 && e == OpenGuardRetentionEffect.Strong) return r;
                        if (want == 1 && e == OpenGuardRetentionEffect.Stall && (stage != s.PassStage || !s.PassStalled)) return r;
                    }
                }
                return OpenGuardRetention.None;
            }
            int n = 0;
            for (int i = 0; i < moves.Length; i++) if (RetainOk(s, moves[i].Move)) n++;
            if (n == 0) return OpenGuardRetention.None;
            long pick = OpponentAI.ThinkDelay(seed, 47, 0, n);
            for (int i = 0; i < moves.Length; i++)
            {
                if (!RetainOk(s, moves[i].Move)) continue;
                if (pick == 0) return moves[i].Move;
                pick--;
            }
            return OpenGuardRetention.None;
        }

        // The bottom while a pass is in progress (§12.7).
        static OpenGuardBottomAction RetainAi(OpenGuardState s, long nowMs, float skill)
        {
            if (s.BMove == OpenGuardBottomAct.Retain)
            {
                // The pass was changed under the answer and the answer no longer fits: read again.
                if (s.PassReadMs > s.BMoveStartMs
                    && EffectOf(s.PassTech, StageAt(s, s.BMoveStartMs + s.BMoveDurMs), s.BRetain) == OpenGuardRetentionEffect.Miss
                    && nowMs - s.PassReadMs >= React(skill, s.PassReadMs, 45) / 2)
                {
                    OpenGuardRetention again = PickRetention(s, nowMs, skill, s.PassReadMs);
                    if (again != OpenGuardRetention.None && again != s.BRetain) return OpenGuardBottomAction.Retain(again);
                }
                return OpenGuardBottomAction.None;
            }
            if (s.BMove != OpenGuardBottomAct.None) return OpenGuardBottomAction.None;

            // A reaction to the pass (or to its change); a shorter pause between answers.
            bool fresh = s.PassReadMs >= s.BottomReadyMs;
            long seed = fresh ? s.PassReadMs : s.BottomReadyMs;
            if (nowMs - seed < (fresh ? React(skill, seed, 33) : Follow(skill, seed, 44))) return OpenGuardBottomAction.None;

            // Still before the legs are passed: rebuild a guard if that is done in time.
            if (s.PassStage == 1)
            {
                OpenGuardKind k = PickEnter(s, nowMs, seed, 37);
                if (k != OpenGuardKind.None
                    && nowMs + BottomDuration(s, OpenGuardBottomAction.Enter(k), nowMs) < s.PassStageStartMs + s.PassStageDurMs)
                    return OpenGuardBottomAction.Enter(k);
            }
            OpenGuardRetention r = PickRetention(s, nowMs, skill, seed);
            return r != OpenGuardRetention.None ? OpenGuardBottomAction.Retain(r) : OpenGuardBottomAction.None;
        }

        public static OpenGuardBottomAction BottomAi(OpenGuardState s, long nowMs, float skill)
        {
            if (s.Over || BottomBusy(s, nowMs)) return OpenGuardBottomAction.None;

            if (s.BMove == OpenGuardBottomAct.Attack)
            {
                // The top has set the stance that stops this one: change to a technique it does not stop.
                OpenGuardTech[] techs = OpenGuardTable.Of(s.Kind).Techs;
                if (s.TMove == OpenGuardTopAction.None && s.Stance == techs[s.BTech].Stopper
                    && Chance(s.BMoveStartMs, 31, Lerp(Feint0, Feint1, skill))
                    && nowMs - s.StanceSinceMs >= React(skill, s.StanceSinceMs, 32) / 2)
                {
                    int other = TechPast(s, s.Stance);
                    if (other >= 0) return OpenGuardBottomAction.Attack(other);
                }
                return OpenGuardBottomAction.None;
            }
            if (Passing(s) && s.Kind == OpenGuardKind.None) return RetainAi(s, nowMs, skill);
            if (s.BMove != OpenGuardBottomAct.None) return OpenGuardBottomAction.None;

            OpenGuardGrip grip;

            if (s.Kind == OpenGuardKind.None)
            {
                long seed0 = s.BottomReadyMs;
                if (nowMs - seed0 < Follow(skill, seed0, 38)) return OpenGuardBottomAction.None;
                // Which guard to build is settled by the time the exchange started.
                OpenGuardSpec plan = OpenGuardTable.All[(int)OpponentAI.ThinkDelay(s.StartMs, 39, 0, OpenGuardTable.All.Length)];
                if (s.LastKind == OpenGuardKind.None)
                {
                    if (EnterMode(s, plan.Kind, nowMs) != 0) return OpenGuardBottomAction.Enter(plan.Kind);
                    if (MissingGrip(s, plan, out grip)) return OpenGuardBottomAction.Take(grip);
                }
                OpenGuardKind k0 = PickEnter(s, nowMs, seed0, 37);
                if (k0 != OpenGuardKind.None) return OpenGuardBottomAction.Enter(k0);
                if (MissingGrip(s, plan, out grip)) return OpenGuardBottomAction.Take(grip);
                return OpenGuardBottomAction.None;
            }

            OpenGuardSpec sp = OpenGuardTable.Of(s.Kind);

            // The top's hands are busy: attack if it lands first, or change guard.
            if (s.TMove == OpenGuardTopAction.Strip || s.TMove == OpenGuardTopAction.Clear)
            {
                long seed1 = s.TMoveStartMs;
                if (nowMs - seed1 < React(skill, seed1, 34)) return OpenGuardBottomAction.None;
                long r1 = OpponentAI.ThinkDelay(seed1, 35, 0, 100);
                if (r1 < BotBusyAttackPct)
                {
                    int i1 = PickTech(s, nowMs, seed1, 43, true);
                    if (i1 >= 0) return OpenGuardBottomAction.Attack(i1);
                }
                if (r1 < BotBusyAttackPct + BotBusySwitchPct)
                {
                    OpenGuardKind k1 = PickEnter(s, nowMs, seed1, 37);
                    if (k1 != OpenGuardKind.None) return OpenGuardBottomAction.Enter(k1);
                }
                return OpenGuardBottomAction.None;
            }

            // The top is holding a stance: use a technique that stance does not stop.
            if (s.TMove == OpenGuardTopAction.None && s.Stance != OpenGuardStance.Neutral)
            {
                long seed2 = s.StanceSinceMs;
                if (nowMs - seed2 < React(skill, seed2, 36)) return OpenGuardBottomAction.None;
                int i2 = TechPast(s, s.Stance);
                return i2 >= 0 ? OpenGuardBottomAction.Attack(i2) : OpenGuardBottomAction.None;
            }

            long seed = s.BottomReadyMs;
            if (nowMs - seed < Think(skill, seed, 40)) return OpenGuardBottomAction.None;
            bool lacking = MissingGrip(s, sp, out grip);
            // Short of a grip: take it back / attack with what is left / change guard.
            long r = OpponentAI.ThinkDelay(seed, 41, 0, 10);
            if (lacking && r < 4) return OpenGuardBottomAction.Take(grip);
            if (lacking && r >= 7)
            {
                OpenGuardKind k = PickEnter(s, nowMs, seed, 37);
                if (k != OpenGuardKind.None) return OpenGuardBottomAction.Enter(k);
            }
            int i = PickTech(s, nowMs, seed, 42, false);
            if (i >= 0) return OpenGuardBottomAction.Attack(i);
            if (lacking) return OpenGuardBottomAction.Take(grip);
            return OpenGuardBottomAction.None;
        }

        // -----------------------------------------------------------------
        // For the renderer
        // -----------------------------------------------------------------

        public static OpenGuardView View(OpenGuardState s, long nowMs)
        {
            var v = new OpenGuardView
            {
                Kind = s.Kind, LastKind = s.LastKind,
                Technique = OpenGuardTechnique.None, EnterTarget = OpenGuardKind.None,
                TopMove = OpenGuardTopAction.None, PassTechnique = OpenGuardTechnique.None,
                Stance = s.Stance,
                Sleeves = s.Sleeves, Collar = s.Collar, Ankle = s.Ankle, Underhook = s.Underhook,
            };
            if (s.BMove == OpenGuardBottomAct.Attack && s.Kind != OpenGuardKind.None)
            {
                v.Technique = OpenGuardTable.Of(s.Kind).Techs[s.BTech].Tech;
                v.Progress = Fraction(s.BMoveStartMs, s.BMoveDurMs, nowMs);
            }
            else if (s.BMove == OpenGuardBottomAct.Enter)
            {
                v.EnterTarget = s.BTarget;
                v.EnterProgress = Fraction(s.BMoveStartMs, s.BMoveDurMs, nowMs);
            }
            v.BottomStamina = s.BottomStamina; v.TopStamina = s.TopStamina;
            if (s.BMove == OpenGuardBottomAct.Retain)
            {
                v.Retention = s.BRetain;
                v.RetentionProgress = Fraction(s.BMoveStartMs, s.BMoveDurMs, nowMs);
            }
            if (Passing(s))
            {
                v.PassTechnique = s.PassTech;
                v.PassProgress = PassOverall(s, nowMs);
                v.PassStage = s.PassStage;
                v.PassStageProgress = Fraction(s.PassStageStartMs, s.PassStageDurMs, nowMs);
            }
            else if (s.TMove != OpenGuardTopAction.None)
            {
                v.TopMove = s.TMove;
                v.TopProgress = Fraction(s.TMoveStartMs, s.TMoveDurMs, nowMs);
            }
            return v;
        }

        // -----------------------------------------------------------------
        // For the procedure board (same shapes as BJJProtocol.cs)
        // -----------------------------------------------------------------

        static ProtoStep PStep(string label, string key, bool done, string why = null) => new ProtoStep { Label = label, Key = key, Done = done, Why = why };

        static string GoalOf(OpenGuardResult r) =>
            r == OpenGuardResult.Sweep ? "相手を返して上になる（2 点）"
          : r == OpenGuardResult.BackTake ? "背中に回る（4 点）"
          : r == OpenGuardResult.Submission ? "極め技に入る（一本をねらう）"
          : "足を組み直してクローズドガードに戻す";

        public static string GripKey(OpenGuardGrip g)
        {
            switch (g)
            {
                case OpenGuardGrip.Sleeve: return "Q";
                case OpenGuardGrip.Collar: return "W";
                case OpenGuardGrip.Ankle:  return "E";
                default:                   return "R";
            }
        }

        public static string TechKey(int tech) => tech == 0 ? "Space" : tech == 1 ? "V" : "B";
        public static string StanceKey(OpenGuardStance st) => st == OpenGuardStance.Based ? "W" : "S";
        public static string StanceLabel(OpenGuardStance st) => st == OpenGuardStance.Based ? "ベースを張る" : "上体を起こす";

        public static string GuardName(OpenGuardKind k)
        {
            OpenGuardSpec sp = OpenGuardTable.Of(k);
            return sp != null ? sp.Name : "";
        }

        public static string RetentionName(OpenGuardRetention move)
        {
            OpenGuardRetentionSpec m = OpenGuardPassTable.Move(move);
            return m != null ? m.Name : "";
        }

        public static string RetentionKey(OpenGuardRetention move)
        {
            OpenGuardRetentionSpec m = OpenGuardPassTable.Move(move);
            return m != null ? m.Key : "";
        }

        public const string PassKey = "Space", PassAltKey = "V";

        public static string TechniqueName(OpenGuardTechnique t)
        {
            OpenGuardPassSpec pass = OpenGuardPassTable.Of(t);
            if (pass != null) return pass.Name;
            OpenGuardSpec[] all = OpenGuardTable.All;
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i].Pass == t) return all[i].PassName;
                for (int j = 0; j < all[i].Techs.Length; j++)
                    if (all[i].Techs[j].Tech == t) return all[i].Techs[j].Name;
            }
            return "";
        }

        static string Seconds(long ms) => ((ms < 0 ? 0 : ms) / 1000f).ToString("0.0");

        // The grips and the foot placement that make up a guard, as steps.
        static void AddBuildSteps(List<ProtoStep> steps, OpenGuardState s, OpenGuardSpec sp, bool standing)
        {
            if (sp.Sleeves >= 1) steps.Add(PStep("袖をつかむ", "Q", s.Sleeves >= 1, "袖を持つと相手は手を着けない。足を当てる場所にもなる"));
            if (sp.Sleeves >= 2) steps.Add(PStep("もう片方の袖をつかむ", "Q", s.Sleeves >= 2, "両袖を持って、相手の両腕を足で操る"));
            if (sp.Collar)       steps.Add(PStep("襟をつかむ", "W", s.Collar, "襟で上体を引きつけ、頭を下げさせる"));
            if (sp.Ankle)        steps.Add(PStep("足首をつかむ", "E", s.Ankle, "足首を持つと相手は脚を引けない"));
            if (sp.Underhook)    steps.Add(PStep("脇を差す", "R", s.Underhook, "脇を差して密着する。押し潰されにくくなる"));
            steps.Add(PStep(sp.FootLabel, "F", standing, "握りがそろってから足を置く。これでガードができる"));
        }

        // The bottom's procedures. With a guard standing: one line per technique.
        // With none: one line per guard that can be built.
        public static ProtoLine[] BottomLines(OpenGuardState s, long nowMs)
        {
            var lines = new List<ProtoLine>(4);
            OpenGuardSpec cur = OpenGuardTable.Of(s.Kind);
            if (cur != null)
            {
                for (int i = 0; i < cur.Techs.Length; i++)
                {
                    var steps = new List<ProtoStep>(5);
                    AddBuildSteps(steps, s, cur, true);
                    bool going = s.BMove == OpenGuardBottomAct.Attack && s.BTech == i;
                    steps.Add(PStep("仕掛ける", TechKey(i), going,
                        "相手が「" + StanceLabel(cur.Techs[i].Stopper) + "」構えだと止められる。構えていない間に"));
                    lines.Add(new ProtoLine { Name = cur.Techs[i].Name, Goal = GoalOf(cur.Techs[i].Result), Steps = steps.ToArray() });
                }
                return lines.ToArray();
            }
            for (int i = 0; i < OpenGuardTable.All.Length; i++)
            {
                OpenGuardSpec sp = OpenGuardTable.All[i];
                if (!sp.FromScratch) continue;
                var steps = new List<ProtoStep>(4);
                AddBuildSteps(steps, s, sp, false);
                lines.Add(new ProtoLine { Name = sp.Name, Goal = "握りをそろえて足を置き、このガードを作る", Steps = steps.ToArray() });
            }
            return lines.ToArray();
        }

        // The top's procedure through the guard in front of it.
        public static ProtoLine[] TopLines(OpenGuardState s, long nowMs)
        {
            OpenGuardSpec sp = OpenGuardTable.Of(s.Kind != OpenGuardKind.None ? s.Kind : s.LastKind);
            bool cleared = s.Kind == OpenGuardKind.None;
            // One line per pass on offer (§12.4): the way in, then the three stages.
            var lines = new ProtoLine[2];
            for (int n = 0; n < 2; n++)
            {
                OpenGuardTechnique tech = sp != null ? (n == 0 ? sp.Pass : sp.AltPass)
                                                     : (n == 0 ? OpenGuardTechnique.ToreandoPass : OpenGuardTechnique.LegDragPass);
                OpenGuardPassSpec pass = OpenGuardPassTable.Of(tech);
                bool on = Passing(s) && s.PassTech == tech;
                var steps = new List<ProtoStep>(6);
                if (sp == null)
                    steps.Add(PStep("ガードを作られる前にパスを仕掛ける", n == 0 ? PassKey : PassAltKey, on, "握りと足がそろう前がいちばん通りやすい"));
                else
                {
                    if (sp.ClearNeedsStrip) steps.Add(PStep(sp.StripLabel, "X", cleared || !Satisfies(s, sp), "握られたままでは足を外せない。先に握りを切る"));
                    steps.Add(PStep(sp.ClearLabel, "F", cleared, "足やフックを外すとガードが崩れる"));
                    steps.Add(PStep("パスを仕掛ける", n == 0 ? PassKey : PassAltKey, on, "ガードが崩れている間に。作り直される前に仕掛ける"));
                }
                for (int i = 0; i < OpenGuardPassTable.Stages; i++)
                    steps.Add(PStep(pass.StageLabel[i], "", on && s.PassStage > i + 1, "自動で進む。相手の守りで押し戻されたら、もう一度仕掛ける"));
                lines[n] = new ProtoLine { Name = pass.Name, Goal = "足を越えて抑え込む（3 点）", Steps = steps.ToArray() };
            }
            return lines;
        }

        static void AddRetainAnswer(List<ProtoAnswer> a, OpenGuardState s, OpenGuardRetention move, string what, string late)
        {
            OpenGuardRetentionSpec m = OpenGuardPassTable.Move(move);
            if (m == null) return;
            string warn = late;
            if (!RetainOk(s, move)) warn = m.NeedsHand && TotalGrips(s) > 1 ? "両手がふさがっていて出せない" : "スタミナが足りない";
            a.Add(new ProtoAnswer { Label = m.Name + what, Key = m.Key, Warn = warn });
        }

        // What the top can answer with right now.
        public static ProtoAnswer[] TopAnswers(OpenGuardState s, long nowMs)
        {
            var a = new List<ProtoAnswer>(3);
            if (s.Over) return a.ToArray();
            OpenGuardSpec sp = OpenGuardTable.Of(s.Kind);

            if (s.BMove == OpenGuardBottomAct.Attack && sp != null)
            {
                OpenGuardTech t = sp.Techs[s.BTech];
                bool held = s.TMove == OpenGuardTopAction.None && s.Stance == t.Stopper;
                // The stance has to be set before the technique lands.
                long setMs = StanceSetMs + (TopWorking(s.TMove) ? StanceCancelExtraMs : 0);
                long left = s.BMoveStartMs + s.BMoveDurMs - setMs - nowMs;
                string warn = "";
                for (int i = 0; i < sp.Techs.Length; i++)
                    if (sp.Techs[i].Stopper != t.Stopper) { warn = "構えたままだと" + sp.Techs[i].Name + "が速く入る"; break; }
                if (held)
                    a.Add(new ProtoAnswer { Label = t.Name + "を止めている", Key = "", Warn = warn });
                else if (left > 0)
                    a.Add(new ProtoAnswer { Label = t.Name + "が来る。" + StanceLabel(t.Stopper) + "（あと " + Seconds(left) + " 秒）",
                                            Key = StanceKey(t.Stopper), Warn = warn });
                else
                    a.Add(new ProtoAnswer { Label = t.Name + "が来る。もう間に合わない", Key = "", Warn = "" });
            }
            if (Passing(s))
            {
                OpenGuardPassSpec pass = OpenGuardPassTable.Of(s.PassTech);
                long left = s.PassStageStartMs + s.PassStageDurMs - nowMs;
                a.Add(new ProtoAnswer { Label = pass.Name + "：" + pass.StageLabel[s.PassStage - 1] + "（あと " + Seconds(left) + " 秒）",
                                        Key = "", Warn = "" });
                if (s.BMove == OpenGuardBottomAct.Retain)
                {
                    bool onAlt = s.PassTech != PrimaryPass(s);
                    OpenGuardTechnique other = onAlt ? PrimaryPass(s) : AltPass(s);
                    OpenGuardTopAction change = onAlt ? OpenGuardTopAction.Pass : OpenGuardTopAction.PassAlt;
                    string name = RetentionName(s.BRetain);
                    if (EffectOf(s.PassTech, s.PassStage, s.BRetain) != OpenGuardRetentionEffect.Strong)
                        a.Add(new ProtoAnswer { Label = "相手の応手は" + name + "。このパスには効かない。そのまま進める", Key = "", Warn = "" });
                    else if (CanTop(s, change, nowMs))
                        a.Add(new ProtoAnswer { Label = "相手の応手は" + name + "。" + TechniqueName(other) + "へ切り替える",
                                                Key = onAlt ? PassKey : PassAltKey, Warn = "切り替えるとこの段階の時間が掛かり直す" });
                    else
                        a.Add(new ProtoAnswer { Label = "相手の応手は" + name + "。もう切り替えられない", Key = "", Warn = "" });
                }
            }
            if (s.BMove == OpenGuardBottomAct.StandUp)
                a.Add(new ProtoAnswer { Label = "立ち上がろうとしている。パスを仕掛けて止める", Key = "Space", Warn = "" });
            if (s.BMove == OpenGuardBottomAct.Enter && s.TMove == OpenGuardTopAction.Pass)
                a.Add(new ProtoAnswer { Label = GuardName(s.BTarget) + "を作り直されかけている", Key = "", Warn = "先に抜けなければパスは止まる" });
            if (s.BMove != OpenGuardBottomAct.Attack && s.TMove == OpenGuardTopAction.None && s.Stance != OpenGuardStance.Neutral)
                a.Add(new ProtoAnswer { Label = "構えたままではパスが進まない。切る・外すに戻る", Key = "X / F", Warn = "" });
            if (BottomBusy(s, nowMs) && s.Kind != OpenGuardKind.None && ClearOk(s) && s.TMove == OpenGuardTopAction.None)
                a.Add(new ProtoAnswer { Label = "相手は技を止められて動けない。いま" + sp.ClearLabel, Key = "F", Warn = "" });
            return a.ToArray();
        }

        // What the bottom can answer with right now.
        public static ProtoAnswer[] BottomAnswers(OpenGuardState s, long nowMs)
        {
            var a = new List<ProtoAnswer>(3);
            if (s.Over) return a.ToArray();
            OpenGuardSpec sp = OpenGuardTable.Of(s.Kind);

            if (BottomBusy(s, nowMs))
            {
                a.Add(new ProtoAnswer { Label = "体勢を戻している（あと " + Seconds(s.BottomBusyUntilMs - nowMs) + " 秒）", Key = "", Warn = "" });
                return a.ToArray();
            }

            if ((s.TMove == OpenGuardTopAction.Strip || s.TMove == OpenGuardTopAction.Clear) && sp != null)
            {
                string what = s.TMove == OpenGuardTopAction.Strip ? "握りを切りに来た" : "足を外しに来た";
                long left = s.TMoveStartMs + s.TMoveDurMs - nowMs;
                a.Add(new ProtoAnswer { Label = what + "（あと " + Seconds(left) + " 秒）。手がふさがっている間に仕掛ける",
                                        Key = "Space / V", Warn = "外されるほうが早いと技は消える" });
                OpenGuardKind[] to = Enterable(s, nowMs);
                if (to.Length > 0)
                    a.Add(new ProtoAnswer { Label = GuardName(to[0]) + "へ乗り換える", Key = "C", Warn = "乗り換えの間は仕掛けられない" });
            }

            if (Passing(s) && s.Kind == OpenGuardKind.None)
            {
                // The pass, its stage and the time left; then the answers that fit (§12.3).
                OpenGuardPassSpec pass = OpenGuardPassTable.Of(s.PassTech);
                int st = s.PassStage;
                long left = s.PassStageStartMs + s.PassStageDurMs - nowMs;
                string late = st >= OpenGuardPassTable.Stages ? "ここを越えられるとパス" : "";
                a.Add(new ProtoAnswer { Label = pass.Name + "：" + pass.StageLabel[st - 1] + "（あと " + Seconds(left) + " 秒）",
                                        Key = "", Warn = late });
                if (s.BMove == OpenGuardBottomAct.Retain)
                {
                    bool fits = EffectOf(s.PassTech, StageAt(s, s.BMoveStartMs + s.BMoveDurMs), s.BRetain) != OpenGuardRetentionEffect.Miss;
                    a.Add(new ProtoAnswer { Label = RetentionName(s.BRetain) + "を出している", Key = "",
                                            Warn = fits ? "" : "いまのパスには効かない。出し直す" });
                }
                AddRetainAnswer(a, s, pass.Strong[st - 1], st == 1 ? " → パスを止める" : " → 前の段階へ押し戻す", "");
                if (pass.Stall[st - 1] != OpenGuardRetention.None && !s.PassStalled)
                    AddRetainAnswer(a, s, pass.Stall[st - 1], " → しのぐ（" + (StallMs / 1000f).ToString("0.00") + " 秒かせぐ）", "");
                if (st == 1)
                {
                    for (int i = 0; i < OpenGuardTable.All.Length; i++)
                    {
                        OpenGuardKind k = OpenGuardTable.All[i].Kind;
                        int mode = EnterMode(s, k, nowMs);
                        if (mode == 0) continue;
                        a.Add(new ProtoAnswer { Label = GuardName(k) + "を作り直す", Key = mode == 1 ? "F" : "C",
                                                Warn = "この段階が終わると作り直せない" });
                        break;
                    }
                }
                return a.ToArray();
            }

            if (s.Kind == OpenGuardKind.None)
            {
                OpenGuardKind[] to = Enterable(s, nowMs);
                string warn = s.TMove == OpenGuardTopAction.Pass ? "パスされかけている" : "";
                if (to.Length > 0)
                    a.Add(new ProtoAnswer { Label = GuardName(to[0]) + "を作る", Key = EnterMode(s, to[0], nowMs) == 1 ? "F" : "C", Warn = warn });
                else if (TotalGrips(s) < 2)
                    a.Add(new ProtoAnswer { Label = "握りを作る", Key = "Q / W / E / R", Warn = warn });
                if (s.TMove != OpenGuardTopAction.Pass)
                    a.Add(new ProtoAnswer { Label = "立ち上がる", Key = "↑", Warn = "パスに入られると止まる" });
            }

            if (sp != null && s.BMove == OpenGuardBottomAct.Attack && s.TMove == OpenGuardTopAction.None
                && s.Stance == sp.Techs[s.BTech].Stopper)
            {
                int other = TechPast(s, s.Stance);
                if (other >= 0)
                    a.Add(new ProtoAnswer { Label = "止めに来た。" + sp.Techs[other].Name + "へ切り替える", Key = TechKey(other), Warn = "" });
            }
            else if (sp != null && s.BMove == OpenGuardBottomAct.None && s.TMove == OpenGuardTopAction.None
                     && s.Stance != OpenGuardStance.Neutral)
            {
                int other = TechPast(s, s.Stance);
                if (other >= 0)
                    a.Add(new ProtoAnswer { Label = "相手は構えている。" + sp.Techs[other].Name + "が速く入る", Key = TechKey(other), Warn = "" });
            }
            return a.ToArray();
        }
    }
}
