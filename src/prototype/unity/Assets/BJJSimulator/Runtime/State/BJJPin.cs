// PURE — the fight after the guard is passed. See docs/design/pin_positions_v1.md.
//
// Side control, knee on belly, mount, back and turtle. The top athlete advances
// the position (points after holding it for three seconds) or goes for a
// submission; the bottom athlete reverses (upa), recovers guard, turtles or
// stands up. Where the top puts its weight decides which escape goes through:
// posted hands stop the bridge, low hips stop the shrimp, and each stance makes
// the other kind of escape faster. Every move takes time — nothing is rolled.
//
// Positions are data: PinTable.All holds, per position, the points, the
// advances, the submissions and the escapes. Step only reads the table.
//
// NOT YET COMPILED by Unity (written in a lane without the Editor).

using System.Collections.Generic;

namespace BJJSimulator
{
    public enum PinPosition { SideControl, KneeOnBelly, Mount, Back, Turtle }
    public enum PinRole { Top, Bottom }

    // Where the top keeps its weight. Grapevine is mount only.
    public enum PinStance { Neutral, Post, Tight, Grapevine }

    public enum PinTopAct { None, Advance, Submit, Post, Tight, Grapevine }
    public enum PinBottomAct { None, Escape, Defend }

    public enum PinEscape
    {
        None,
        Upa, ElbowEscape,                         // mount
        ShrimpToGuard, UnderhookStandUp, GoTurtle, // side control
        KneePushToGuard, KneeScoopStandUp,        // knee on belly
        ShoulderDrop, HookClear,                  // back
        TurtleStandUp, RollToGuard,               // turtle
    }

    public enum PinSubmission { None, Americana, Armbar, MountCrossChoke, RearNakedChoke, SlidingCollarChoke }

    public enum PinEscapeResult { Reversal, Guard, Turtle, StandUp }
    public enum PinGuard { None, Closed, Half, Open }

    public enum PinEventKind
    {
        EscapeStarted, AdvanceStarted, SubmissionStarted,
        PositionAdvanced,     // the top moved to a new position (Position = the new one)
        PositionSecured,      // held for three seconds: Points to the top
        Turtled,              // the bottom went to turtle; the exchange goes on
        Stuffed,              // By = whose move was stopped
        Reversed,             // upa: top and bottom change places. No points (IBJJF).
        GuardRecovered,       // Guard says which
        StoodUp,
        SubmissionEntered,    // the attacker is the TOP
        TimedOut,
    }

    public struct PinEvent
    {
        public PinEventKind  Kind;
        public PinRole       By;               // who did it (Stuffed: whose move was stopped)
        public PinPosition   Position;         // where it happened (PositionAdvanced / Secured / Turtled: the new position)
        public PinPosition   To;               // AdvanceStarted: the target
        public PinEscape     Escape;           // None where no escape is involved
        public PinSubmission Sub;              // None where no submission is involved
        public PinGuard      Guard;            // GuardRecovered
        public int           Points;           // PositionSecured (PositionAdvanced: what holding it will earn)
        public bool          HasSimTechnique;  // SubmissionEntered: Submission below is valid
        public Technique     Submission;       // for SubmissionOps.Start
        public string        SequenceId;       // BJJSequenceData id to show ("" = none yet)
    }

    public struct PinTopAction
    {
        public PinTopAct Act;
        public int       Index;   // Advance: row of Advances; Submit: row of Subs

        public static PinTopAction None => new PinTopAction { Act = PinTopAct.None };
        public static PinTopAction Advance(int index) => new PinTopAction { Act = PinTopAct.Advance, Index = index };
        public static PinTopAction Submit(int index)  => new PinTopAction { Act = PinTopAct.Submit, Index = index };
        public static PinTopAction Post      => new PinTopAction { Act = PinTopAct.Post };
        public static PinTopAction Tight     => new PinTopAction { Act = PinTopAct.Tight };
        public static PinTopAction Grapevine => new PinTopAction { Act = PinTopAct.Grapevine };
    }

    public struct PinBottomAction
    {
        public PinBottomAct Act;
        public int          Index;   // Escape: row of Escapes

        public static PinBottomAction None => new PinBottomAction { Act = PinBottomAct.None };
        public static PinBottomAction Escape(int index) => new PinBottomAction { Act = PinBottomAct.Escape, Index = index };
        public static PinBottomAction Defend => new PinBottomAction { Act = PinBottomAct.Defend };
    }

    // ---------------------------------------------------------------------
    // The table (pin_positions_v1 §2). Read-only data.
    // ---------------------------------------------------------------------

    public sealed class PinEscapeSpec
    {
        public PinEscape       Escape;
        public string          Name;
        public long            Ms;
        public PinEscapeResult Result;
        public PinGuard        Guard;       // Result == Guard: which guard
        public PinStance       Stopper;     // the top's stance that stops it (Post or Tight)
        public int             AiWeight;
        public string          SequenceId;  // "" = no sequence yet
    }

    public sealed class PinAdvanceSpec
    {
        public PinPosition To;
        public string      Name;
        public long        Ms;
        public int         AiWeight;
        public string      SequenceId;
    }

    public sealed class PinSubSpec
    {
        public PinSubmission Sub;
        public string        Name;
        public long          Ms;
        public int           AiWeight;
        public string        SequenceId;
    }

    public sealed class PinSpec
    {
        public PinPosition Position;
        public string      Name;
        public int         Points;           // IBJJF, after SecureMs in the position
        public float       PressurePerSec;   // the bottom's stamina lost while pinned here
        public bool        Grapevine;        // the grapevine stance exists here
        public string      PostLabel, TightLabel;
        public PinAdvanceSpec[] Advances;
        public PinSubSpec[]     Subs;
        public PinEscapeSpec[]  Escapes;
    }

    public static class PinTable
    {
        static PinEscapeSpec E(PinEscape escape, string name, long ms, PinEscapeResult result, PinGuard guard,
                               PinStance stopper, int aiWeight, string seq)
            => new PinEscapeSpec { Escape = escape, Name = name, Ms = ms, Result = result, Guard = guard,
                                   Stopper = stopper, AiWeight = aiWeight, SequenceId = seq };

        static PinAdvanceSpec A(PinPosition to, string name, long ms, int aiWeight, string seq)
            => new PinAdvanceSpec { To = to, Name = name, Ms = ms, AiWeight = aiWeight, SequenceId = seq };

        static PinSubSpec S(PinSubmission sub, string name, long ms, int aiWeight, string seq)
            => new PinSubSpec { Sub = sub, Name = name, Ms = ms, AiWeight = aiWeight, SequenceId = seq };

        public static readonly PinSpec[] All =
        {
            new PinSpec
            {
                Position = PinPosition.SideControl, Name = "サイドコントロール",
                Points = 0, PressurePerSec = 0.015f, Grapevine = false,
                PostLabel = "腰を引いて脇をすくい返す", TightLabel = "胸を合わせてクロスフェイスで潰す",
                Advances = new[]
                {
                    A(PinPosition.KneeOnBelly, "ニーオンベリーへ", 900, 3, "side_to_knee_on_belly"),
                    A(PinPosition.Mount,       "マウントへ",       1300, 5, "side_to_mount"),
                },
                Subs = new[]
                {
                    S(PinSubmission.Americana, "アメリカーナ", 1300, 4, "americana"),
                },
                Escapes = new[]
                {
                    E(PinEscape.ShrimpToGuard,    "フレームしてエビでガードに戻す", 1200, PinEscapeResult.Guard,   PinGuard.Closed, PinStance.Tight, 5, ""),
                    E(PinEscape.UnderhookStandUp, "脇を差して起きる",               1300, PinEscapeResult.StandUp, PinGuard.None,   PinStance.Post,  3, ""),
                    E(PinEscape.GoTurtle,         "亀になる",                       900,  PinEscapeResult.Turtle,  PinGuard.None,   PinStance.Tight, 2, ""),
                },
            },
            new PinSpec
            {
                Position = PinPosition.KneeOnBelly, Name = "ニーオンベリー",
                Points = 2, PressurePerSec = 0.030f, Grapevine = false,
                PostLabel = "外の足を広く張る", TightLabel = "すねを深く乗せて襟を引きつける",
                Advances = new[]
                {
                    A(PinPosition.Mount, "マウントへ", 900, 5, ""),
                },
                Subs = new[]
                {
                    S(PinSubmission.Armbar, "腕十字", 1300, 5, "armbar"),
                },
                Escapes = new[]
                {
                    E(PinEscape.KneePushToGuard,  "膝を押してエビでガードに戻す", 1100, PinEscapeResult.Guard,   PinGuard.Open, PinStance.Tight, 5, ""),
                    E(PinEscape.KneeScoopStandUp, "膝をすくって起きる",           1200, PinEscapeResult.StandUp, PinGuard.None, PinStance.Post,  3, ""),
                },
            },
            new PinSpec
            {
                Position = PinPosition.Mount, Name = "マウント",
                Points = 4, PressurePerSec = 0.025f, Grapevine = true,
                PostLabel = "手を着いてベースを広げる", TightLabel = "腰を落として膝を寄せる",
                Advances = new PinAdvanceSpec[0],
                Subs = new[]
                {
                    S(PinSubmission.Armbar,          "腕十字",       1400, 4, "armbar"),
                    S(PinSubmission.MountCrossChoke, "十字絞め",     1300, 4, "mount_cross_choke"),
                    S(PinSubmission.Americana,       "アメリカーナ", 1300, 3, "americana"),
                },
                Escapes = new[]
                {
                    E(PinEscape.Upa,         "ウパ（ブリッジ返し）", 1100, PinEscapeResult.Reversal, PinGuard.None, PinStance.Post,  5, "upa"),
                    E(PinEscape.ElbowEscape, "エルボーエスケープ",   1200, PinEscapeResult.Guard,    PinGuard.Half, PinStance.Tight, 5, ""),
                },
            },
            new PinSpec
            {
                Position = PinPosition.Back, Name = "バック",
                Points = 4, PressurePerSec = 0.020f, Grapevine = false,
                PostLabel = "フックを掛け直す", TightLabel = "胸を背中に密着させる",
                Advances = new PinAdvanceSpec[0],
                Subs = new[]
                {
                    S(PinSubmission.RearNakedChoke,     "裸絞め",     1200, 5, "rear_naked_choke"),
                    S(PinSubmission.SlidingCollarChoke, "送り襟絞め", 1300, 4, ""),
                },
                Escapes = new[]
                {
                    E(PinEscape.ShoulderDrop, "肩を落として正対する",     1300, PinEscapeResult.Guard,  PinGuard.Half, PinStance.Tight, 5, ""),
                    E(PinEscape.HookClear,    "フックを外して亀に戻る",   1100, PinEscapeResult.Turtle, PinGuard.None, PinStance.Post,  3, ""),
                },
            },
            new PinSpec
            {
                Position = PinPosition.Turtle, Name = "亀",
                Points = 0, PressurePerSec = 0.010f, Grapevine = false,
                PostLabel = "腰に体重をかけて潰す", TightLabel = "脇をすくって密着する",
                Advances = new[]
                {
                    A(PinPosition.Back, "バックを取る", 1300, 5, "turtle_back_take"),
                },
                Subs = new PinSubSpec[0],
                Escapes = new[]
                {
                    E(PinEscape.TurtleStandUp, "立ち上がる",             1100, PinEscapeResult.StandUp, PinGuard.None, PinStance.Post,  4, ""),
                    E(PinEscape.RollToGuard,   "前転してガードに戻す",   1000, PinEscapeResult.Guard,   PinGuard.Open, PinStance.Tight, 4, ""),
                },
            },
        };

        // Every PinPosition has a row.
        public static PinSpec Of(PinPosition p)
        {
            for (int i = 0; i < All.Length; i++) if (All[i].Position == p) return All[i];
            return All[0];
        }
    }

    // ---------------------------------------------------------------------
    // State
    // ---------------------------------------------------------------------

    // athlete_attributes_v1 §7.5b: time multipliers for this pair (0 = 1).
    public struct PinMods { public float Escape, Advance, Submit; }

    public struct PinState
    {
        public PinMods Mods;
        public bool Over;
        public long StartMs;
        public long LastMs;              // the previous Step (stamina uses the difference)

        public PinPosition Position;
        public long PositionSinceMs;
        public int  ScoredMask;          // bit per PinPosition whose points were given
        public float TopStamina, BottomStamina;   // 0..1

        // Bottom: the move in progress, and the defence held.
        public PinBottomAct BMove;
        public int  BIndex;
        public long BMoveStartMs, BMoveDurMs;
        public bool Defending;           // elbows in, neck covered: stops submissions
        public long BottomBusyUntilMs;   // cannot start a move before this
        public long BottomReadyMs;       // when the bottom last became free (seeds the AI's delays)

        // Top: the move in progress, and the stance held.
        public PinTopAct TMove;
        public int  TIndex;
        public long TMoveStartMs, TMoveDurMs;
        public PinStance Stance;
        public long StanceSinceMs;
        public long TopBusyUntilMs;
        public long TopReadyMs;
        public long GrapevineLockedUntilMs;
    }

    // What the renderer needs.
    public struct PinView
    {
        public PinPosition   Position;
        public float         SecureProgress;   // 0..1 towards the points of this position (1 when none are pending)
        public int           PendingPoints;    // 0 when already given / none
        public PinEscape     Escape;           // the bottom's escape in progress (None otherwise)
        public float         EscapeProgress;
        public string        EscapeSequenceId;
        public bool          Defending;
        public PinTopAct     TopMove;
        public PinPosition   AdvanceTo;        // valid when TopMove == Advance
        public PinSubmission Sub;              // valid when TopMove == Submit
        public float         TopProgress;
        public string        TopSequenceId;
        public PinStance     Stance;
        public float         TopStamina, BottomStamina;
    }

    public static class PinOps
    {
        // -- Numbers (pin_positions_v1 §5). Per-position numbers are in PinTable. --
        public const long  TimeLimitMs        = 45000;
        public const long  SecureMs           = 3000;   // IBJJF: three seconds of control
        public const long  StanceSetMs        = 350;
        public const long  StanceCancelExtraMs = 250;   // dropping an advance / submission to take a stance
        public const long  DefendSetMs        = 300;
        public const long  FastPct            = 75;
        public const long  StuffedLockMs      = 1200;   // the bottom, after an escape is stopped
        public const long  SubStuffedLockMs   = 600;    // the top, after a submission is defended
        public const long  AdvanceStunMs      = 300;    // the bottom, when the position changes under its escape
        public const long  EntryTopDelayMs    = 500;
        public const long  GrapevineMaxMs     = 3000;
        public const long  GrapevineRelockMs  = 4000;
        public const long  MaxStepMs          = 250;    // a longer gap between Steps is not charged to stamina
        public const float TightPressureMul   = 1.6f;
        public const float EscapeCost         = 0.06f;
        public const float StuffedCost        = 0.05f;
        public const float AdvanceCost        = 0.03f;
        public const float SubmitCost         = 0.05f;
        public const float GrapevineCostPerSec = 0.04f;
        public const float TopRecoverPerSec   = 0.01f;
        public const float TiredFactor        = 0.5f;   // a move takes this much longer at zero stamina

        // -----------------------------------------------------------------
        // Start
        // -----------------------------------------------------------------

        // After a pass: SideControl. After a back take: Back, with scoredMask =
        // ScoreBit(PinPosition.Back) when those points were already given.
        public static PinState Initial(long nowMs, PinPosition position, float topStamina, float bottomStamina, int scoredMask)
        {
            return new PinState
            {
                StartMs = nowMs, LastMs = nowMs,
                Position = position, PositionSinceMs = nowMs, ScoredMask = scoredMask,
                TopStamina = Clamp01(topStamina), BottomStamina = Clamp01(bottomStamina),
                BMove = PinBottomAct.None, BMoveStartMs = nowMs,
                BottomBusyUntilMs = BJJConst.SentinelTimeMs, BottomReadyMs = nowMs,
                TMove = PinTopAct.None, TMoveStartMs = nowMs,
                Stance = PinStance.Neutral, StanceSinceMs = nowMs,
                TopBusyUntilMs = nowMs + EntryTopDelayMs, TopReadyMs = nowMs + EntryTopDelayMs,
                GrapevineLockedUntilMs = BJJConst.SentinelTimeMs,
            };
        }

        public static PinState Initial(long nowMs, PinPosition position)
            => Initial(nowMs, position, 1f, 1f, 0);

        // -----------------------------------------------------------------
        // Reading the state
        // -----------------------------------------------------------------

        static float Clamp01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;

        public static int ScoreBit(PinPosition p) => 1 << (int)p;
        public static bool Scored(PinState s, PinPosition p) => (s.ScoredMask & ScoreBit(p)) != 0;

        // The points holding the current position will still earn (0: none / given).
        public static int PendingPoints(PinState s)
            => Scored(s, s.Position) ? 0 : PinTable.Of(s.Position).Points;

        public static bool BottomBusy(PinState s, long nowMs)
            => s.BottomBusyUntilMs != BJJConst.SentinelTimeMs && nowMs < s.BottomBusyUntilMs;

        public static bool TopBusy(PinState s, long nowMs)
            => s.TopBusyUntilMs != BJJConst.SentinelTimeMs && nowMs < s.TopBusyUntilMs;

        static bool GrapevineLocked(PinState s, long nowMs)
            => s.GrapevineLockedUntilMs != BJJConst.SentinelTimeMs && nowMs < s.GrapevineLockedUntilMs;

        static bool TopWorking(PinTopAct m) => m == PinTopAct.Advance || m == PinTopAct.Submit;
        static bool TopSetting(PinTopAct m) => m == PinTopAct.Post || m == PinTopAct.Tight || m == PinTopAct.Grapevine;

        static PinStance StanceOf(PinTopAct m)
            => m == PinTopAct.Post ? PinStance.Post : m == PinTopAct.Tight ? PinStance.Tight : PinStance.Grapevine;

        // Does a held stance stop this escape? The grapevine stops every escape.
        public static bool Stops(PinStance stance, PinEscapeSpec e)
            => stance == PinStance.Grapevine || (stance != PinStance.Neutral && stance == e.Stopper);

        static bool EscapeOk(PinState s, int index)
            => index >= 0 && index < PinTable.Of(s.Position).Escapes.Length;

        public static bool CanBottom(PinState s, PinBottomAction a, long nowMs)
        {
            if (s.Over || BottomBusy(s, nowMs)) return false;
            switch (a.Act)
            {
                case PinBottomAct.Escape: return EscapeOk(s, a.Index);
                case PinBottomAct.Defend: return !(s.BMove == PinBottomAct.None && s.Defending);
                default:                  return false;
            }
        }

        // Why CanBottom / CanTop says no, in the player's words ("" when there is nothing to say).
        public static string WhyNotBottom(PinState s, PinBottomAction a, long nowMs)
        {
            if (s.Over || a.Act != PinBottomAct.Escape) return "";
            if (BottomBusy(s, nowMs)) return "タイミング　前の動きが終わっていない";
            return "手順　この体勢にその逃げ方はない";
        }

        public static string WhyNotTop(PinState s, PinTopAction a, long nowMs)
        {
            if (s.Over || a.Act == PinTopAct.None) return "";
            if (TopBusy(s, nowMs)) return "タイミング　前の動きが終わっていない";
            PinSpec sp = PinTable.Of(s.Position);
            switch (a.Act)
            {
                case PinTopAct.Advance: return "手順　この体勢から進める先がない";
                case PinTopAct.Submit:  return "手順　この体勢からその極めは出せない";
                case PinTopAct.Grapevine:
                    if (!sp.Grapevine) return "手順　この体勢では足を絡められない";
                    if (GrapevineLocked(s, nowMs)) return "タイミング　外された直後で、まだ絡められない";
                    return "手順　もうその構え";
                default: return "手順　もうその構え";
            }
        }

        public static string ActionName(PinState s, PinBottomAction a)
        {
            PinSpec sp = PinTable.Of(s.Position);
            if (a.Act == PinBottomAct.Escape)
                return a.Index >= 0 && a.Index < sp.Escapes.Length ? sp.Escapes[a.Index].Name : "逃げる";
            return a.Act == PinBottomAct.Defend ? "守る" : "";
        }

        public static string ActionName(PinState s, PinTopAction a)
        {
            PinSpec sp = PinTable.Of(s.Position);
            switch (a.Act)
            {
                case PinTopAct.Advance: return a.Index >= 0 && a.Index < sp.Advances.Length ? sp.Advances[a.Index].Name : "進む";
                case PinTopAct.Submit:  return a.Index >= 0 && a.Index < sp.Subs.Length ? sp.Subs[a.Index].Name : "極める";
                case PinTopAct.Post:    return StanceLabel(s.Position, PinStance.Post);
                case PinTopAct.Tight:   return StanceLabel(s.Position, PinStance.Tight);
                case PinTopAct.Grapevine: return StanceLabel(s.Position, PinStance.Grapevine);
                default: return "";
            }
        }

        public static bool CanTop(PinState s, PinTopAction a, long nowMs)
        {
            if (s.Over || TopBusy(s, nowMs)) return false;
            PinSpec sp = PinTable.Of(s.Position);
            switch (a.Act)
            {
                case PinTopAct.Advance: return a.Index >= 0 && a.Index < sp.Advances.Length;
                case PinTopAct.Submit:  return a.Index >= 0 && a.Index < sp.Subs.Length;
                case PinTopAct.Post:    return !(s.TMove == PinTopAct.None && s.Stance == PinStance.Post);
                case PinTopAct.Tight:   return !(s.TMove == PinTopAct.None && s.Stance == PinStance.Tight);
                case PinTopAct.Grapevine:
                    return sp.Grapevine && !GrapevineLocked(s, nowMs)
                           && !(s.TMove == PinTopAct.None && s.Stance == PinStance.Grapevine);
                default: return false;
            }
        }

        // -----------------------------------------------------------------
        // Durations
        // -----------------------------------------------------------------

        static long Tired(long ms, float stamina)
            => (long)(ms * (1f + TiredFactor * (1f - Clamp01(stamina))) + 0.5f);

        static long Scaled(long ms, float mul)
        {
            if (mul <= 0f || ms <= 0) return ms;
            long v = (long)(ms * mul + 0.5f);
            return v < 1 ? 1 : v;
        }

        // An escape goes in faster while the top is busy advancing / attacking,
        // or while the top holds the stance that stops the other kind.
        public static long EscapeMs(PinState s, int index)
        {
            PinEscapeSpec e = PinTable.Of(s.Position).Escapes[index];
            bool handsBusy = TopWorking(s.TMove);
            bool wrongStance = s.TMove == PinTopAct.None
                               && (s.Stance == PinStance.Post || s.Stance == PinStance.Tight)
                               && s.Stance != e.Stopper;
            long ms = (handsBusy || wrongStance) ? e.Ms * FastPct / 100 : e.Ms;
            return Scaled(Tired(ms, s.BottomStamina), s.Mods.Escape);
        }

        static long BottomDuration(PinState s, PinBottomAction a)
            => a.Act == PinBottomAct.Escape ? EscapeMs(s, a.Index) : DefendSetMs;

        static long TopDuration(PinState s, PinTopAction a)
        {
            PinSpec sp = PinTable.Of(s.Position);
            switch (a.Act)
            {
                case PinTopAct.Advance:
                {
                    long ms = sp.Advances[a.Index].Ms;
                    if (s.Defending) ms = ms * FastPct / 100;   // no frames in the way
                    return Scaled(Tired(ms, s.TopStamina), s.Mods.Advance);
                }
                case PinTopAct.Submit:
                    return Scaled(Tired(sp.Subs[a.Index].Ms, s.TopStamina), s.Mods.Submit);
                default:
                    return StanceSetMs + (TopWorking(s.TMove) ? StanceCancelExtraMs : 0);
            }
        }

        static float Fraction(long startMs, long durMs, long nowMs)
        {
            if (durMs <= 0) return 1f;
            float f = (nowMs - startMs) / (float)durMs;
            return f < 0f ? 0f : f > 1f ? 1f : f;
        }

        // -----------------------------------------------------------------
        // Step
        // -----------------------------------------------------------------

        static void EndBottom(ref PinState s, long nowMs) { s.BMove = PinBottomAct.None; s.BottomReadyMs = nowMs; }
        static void EndTop(ref PinState s, long nowMs)    { s.TMove = PinTopAct.None; s.TopReadyMs = nowMs; }

        static bool SameTop(PinState s, PinTopAction a)
        {
            if (s.TMove != a.Act) return false;
            return !TopWorking(a.Act) || s.TIndex == a.Index;
        }

        static bool SameBottom(PinState s, PinBottomAction a)
        {
            if (s.BMove != a.Act) return false;
            return a.Act != PinBottomAct.Escape || s.BIndex == a.Index;
        }

        // The top lets go of whatever stance it held (a grapevine cannot be put back at once).
        static void DropStance(ref PinState s, long nowMs)
        {
            if (s.Stance == PinStance.Grapevine) s.GrapevineLockedUntilMs = nowMs + GrapevineRelockMs;
            s.Stance = PinStance.Neutral;
            s.StanceSinceMs = nowMs;
        }

        // One tick. A move, once started, runs by itself: passing None (or the
        // same move again) lets it continue, a different move replaces it.
        public static PinState Step(PinState s, PinBottomAction bottom, PinTopAction top, long nowMs, List<PinEvent> events)
        {
            if (s.Over) return s;
            if (nowMs - s.StartMs >= TimeLimitMs)
            {
                s.Over = true;
                events.Add(new PinEvent { Kind = PinEventKind.TimedOut, By = PinRole.Top, Position = s.Position, SequenceId = "" });
                return s;
            }

            PinSpec sp = PinTable.Of(s.Position);

            // 0. Stamina: the pin wears the bottom down.
            long dtMs = nowMs - s.LastMs;
            if (dtMs < 0) dtMs = 0;
            if (dtMs > MaxStepMs) dtMs = MaxStepMs;
            s.LastMs = nowMs;
            float dt = dtMs / 1000f;
            bool tightHeld = s.TMove == PinTopAct.None && s.Stance == PinStance.Tight;
            s.BottomStamina = Clamp01(s.BottomStamina - sp.PressurePerSec * (tightHeld ? TightPressureMul : 1f) * dt);
            if (s.TMove == PinTopAct.None)
            {
                if (s.Stance == PinStance.Grapevine) s.TopStamina = Clamp01(s.TopStamina - GrapevineCostPerSec * dt);
                else                                 s.TopStamina = Clamp01(s.TopStamina + TopRecoverPerSec * dt);
            }

            // 1. The top starts a move. Any stance held is let go.
            if (top.Act != PinTopAct.None && !SameTop(s, top) && CanTop(s, top, nowMs))
            {
                long dur = TopDuration(s, top);
                s.TMove = top.Act; s.TIndex = top.Index; s.TMoveStartMs = nowMs; s.TMoveDurMs = dur;
                DropStance(ref s, nowMs);
                if (top.Act == PinTopAct.Advance)
                {
                    PinAdvanceSpec a = sp.Advances[top.Index];
                    s.TopStamina = Clamp01(s.TopStamina - AdvanceCost);
                    events.Add(new PinEvent { Kind = PinEventKind.AdvanceStarted, By = PinRole.Top, Position = s.Position,
                                              To = a.To, SequenceId = a.SequenceId });
                }
                else if (top.Act == PinTopAct.Submit)
                {
                    PinSubSpec sub = sp.Subs[top.Index];
                    s.TopStamina = Clamp01(s.TopStamina - SubmitCost);
                    events.Add(new PinEvent { Kind = PinEventKind.SubmissionStarted, By = PinRole.Top, Position = s.Position,
                                              Sub = sub.Sub, SequenceId = sub.SequenceId });
                }
            }

            // 2. The bottom starts a move. Starting an escape drops the defence.
            if (bottom.Act != PinBottomAct.None && !SameBottom(s, bottom) && CanBottom(s, bottom, nowMs))
            {
                long dur = BottomDuration(s, bottom);
                s.BMove = bottom.Act; s.BIndex = bottom.Index; s.BMoveStartMs = nowMs; s.BMoveDurMs = dur;
                s.Defending = false;
                if (bottom.Act == PinBottomAct.Escape)
                {
                    PinEscapeSpec e = sp.Escapes[bottom.Index];
                    s.BottomStamina = Clamp01(s.BottomStamina - EscapeCost);
                    events.Add(new PinEvent { Kind = PinEventKind.EscapeStarted, By = PinRole.Bottom, Position = s.Position,
                                              Escape = e.Escape, SequenceId = e.SequenceId });
                }
            }

            // 3. The top's stance is set.
            if (TopSetting(s.TMove) && nowMs - s.TMoveStartMs >= s.TMoveDurMs)
            {
                s.Stance = StanceOf(s.TMove);
                s.StanceSinceMs = nowMs;
                EndTop(ref s, nowMs);
            }

            // 4. The bottom's move finishes.
            if (s.BMove != PinBottomAct.None && nowMs - s.BMoveStartMs >= s.BMoveDurMs)
            {
                if (s.BMove == PinBottomAct.Defend)
                {
                    s.Defending = true;
                    EndBottom(ref s, nowMs);
                }
                else
                {
                    PinEscapeSpec e = sp.Escapes[s.BIndex];
                    if (s.TMove == PinTopAct.None && Stops(s.Stance, e))
                    {
                        events.Add(new PinEvent { Kind = PinEventKind.Stuffed, By = PinRole.Bottom, Position = s.Position,
                                                  Escape = e.Escape, SequenceId = "" });
                        EndBottom(ref s, nowMs);
                        s.BottomBusyUntilMs = nowMs + StuffedLockMs;
                        s.BottomStamina = Clamp01(s.BottomStamina - StuffedCost);
                        s.TopReadyMs = nowMs;
                    }
                    else if (e.Result == PinEscapeResult.Turtle)
                    {
                        // The exchange goes on from turtle; whatever the top was doing is gone.
                        s.Position = PinPosition.Turtle; s.PositionSinceMs = nowMs;
                        DropStance(ref s, nowMs);
                        EndTop(ref s, nowMs);
                        EndBottom(ref s, nowMs);
                        sp = PinTable.Of(s.Position);
                        events.Add(new PinEvent { Kind = PinEventKind.Turtled, By = PinRole.Bottom, Position = s.Position,
                                                  Escape = e.Escape, SequenceId = e.SequenceId });
                    }
                    else
                    {
                        s.Over = true;
                        var ev = new PinEvent { By = PinRole.Bottom, Position = s.Position, Escape = e.Escape,
                                                Guard = e.Guard, SequenceId = e.SequenceId };
                        switch (e.Result)
                        {
                            case PinEscapeResult.Reversal: ev.Kind = PinEventKind.Reversed; break;
                            case PinEscapeResult.Guard:    ev.Kind = PinEventKind.GuardRecovered; break;
                            default:                       ev.Kind = PinEventKind.StoodUp; break;
                        }
                        events.Add(ev);
                        return s;
                    }
                }
            }

            // 5. The top's move finishes.
            if (TopWorking(s.TMove) && nowMs - s.TMoveStartMs >= s.TMoveDurMs)
            {
                if (s.TMove == PinTopAct.Advance)
                {
                    PinAdvanceSpec a = sp.Advances[s.TIndex];
                    s.Position = a.To; s.PositionSinceMs = nowMs;
                    EndTop(ref s, nowMs);
                    if (s.BMove == PinBottomAct.Escape)
                    {
                        // The escape belonged to the position that is gone.
                        EndBottom(ref s, nowMs);
                        s.BottomBusyUntilMs = nowMs + AdvanceStunMs;
                    }
                    sp = PinTable.Of(s.Position);
                    events.Add(new PinEvent { Kind = PinEventKind.PositionAdvanced, By = PinRole.Top, Position = s.Position,
                                              To = s.Position, Points = PendingPoints(s), SequenceId = a.SequenceId });
                }
                else
                {
                    PinSubSpec sub = sp.Subs[s.TIndex];
                    if (s.Defending)
                    {
                        events.Add(new PinEvent { Kind = PinEventKind.Stuffed, By = PinRole.Top, Position = s.Position,
                                                  Sub = sub.Sub, SequenceId = "" });
                        EndTop(ref s, nowMs);
                        s.TopBusyUntilMs = nowMs + SubStuffedLockMs;
                        s.BottomReadyMs = nowMs;
                    }
                    else
                    {
                        s.Over = true;
                        Technique sim;
                        bool has = SimTechnique(sub.Sub, out sim);
                        events.Add(new PinEvent { Kind = PinEventKind.SubmissionEntered, By = PinRole.Top, Position = s.Position,
                                                  Sub = sub.Sub, HasSimTechnique = has, Submission = sim,
                                                  SequenceId = sub.SequenceId });
                        return s;
                    }
                }
            }

            // 6. Three seconds in a scoring position.
            if (sp.Points > 0 && !Scored(s, s.Position) && nowMs - s.PositionSinceMs >= SecureMs)
            {
                s.ScoredMask |= ScoreBit(s.Position);
                if (s.TMove == PinTopAct.None) s.TopReadyMs = nowMs;
                events.Add(new PinEvent { Kind = PinEventKind.PositionSecured, By = PinRole.Top, Position = s.Position,
                                          To = s.Position, Points = sp.Points, SequenceId = "" });
            }

            // 7. The grapevine cannot be held for long.
            if (s.TMove == PinTopAct.None && s.Stance == PinStance.Grapevine && nowMs - s.StanceSinceMs >= GrapevineMaxMs)
            {
                DropStance(ref s, nowMs);
                s.TopReadyMs = nowMs;
            }
            return s;
        }

        // The closed-guard sim's name for a submission, where it has one. The
        // others need new Technique values (pin_positions_v1 §10).
        public static bool SimTechnique(PinSubmission t, out Technique sim)
        {
            switch (t)
            {
                case PinSubmission.MountCrossChoke: sim = Technique.CrossCollar; return true;
                case PinSubmission.Americana:          sim = Technique.Americana; return true;
                case PinSubmission.Armbar:             sim = Technique.ArmBar; return true;
                case PinSubmission.RearNakedChoke:     sim = Technique.RearNakedChoke; return true;
                case PinSubmission.SlidingCollarChoke: sim = Technique.BowAndArrow; return true;
                default:                            sim = Technique.CrossCollar; return false;
            }
        }

        // -----------------------------------------------------------------
        // AI (pin_positions_v1 §6). Pure: every delay and choice derives from
        // the time the relevant state was entered (OpponentAI.ThinkDelay).
        // -----------------------------------------------------------------

        const int ReactLo0 = 450,  ReactLo1 = 150,  ReactHi0 = 1100,  ReactHi1 = 500;   // answering what the opponent started
        const int ThinkLo0 = 700,  ThinkLo1 = 300,  ThinkHi0 = 1500,  ThinkHi1 = 700;   // choosing the next move
        const int FollowLo0 = 250, FollowLo1 = 80,  FollowHi0 = 700,  FollowHi1 = 300;  // pressing on while the opponent cannot move
        const int Misread0 = 30, Misread1 = 0;      // % of escapes the top answers with the wrong stance
        const int Feint0 = 10,   Feint1 = 50;       // % of stopped escapes the bottom turns into the other one
        const int EscapeVsSub0 = 35, EscapeVsSub1 = 65;   // % of submissions the bottom answers by escaping (if it lands first)

        static int Lerp(int at0, int at1, float skill)
        {
            float sk = skill < 0f ? 0f : skill > 1f ? 1f : skill;
            return (int)(at0 + (at1 - at0) * sk + 0.5f);
        }

        static long React(float skill, long seed, int salt)  => OpponentAI.ThinkDelay(seed, salt, Lerp(ReactLo0, ReactLo1, skill), Lerp(ReactHi0, ReactHi1, skill));
        static long Think(float skill, long seed, int salt)  => OpponentAI.ThinkDelay(seed, salt, Lerp(ThinkLo0, ThinkLo1, skill), Lerp(ThinkHi0, ThinkHi1, skill));
        static long Follow(float skill, long seed, int salt) => OpponentAI.ThinkDelay(seed, salt, Lerp(FollowLo0, FollowLo1, skill), Lerp(FollowHi0, FollowHi1, skill));
        static bool Chance(long seed, int salt, int pct)     => OpponentAI.ThinkDelay(seed, salt, 0, 100) < pct;

        // A submission picked by weight (-1 if the position has none).
        static int PickSub(PinSpec sp, long seed, int salt)
        {
            int total = 0;
            for (int i = 0; i < sp.Subs.Length; i++) total += sp.Subs[i].AiWeight;
            if (total <= 0) return -1;
            long pick = OpponentAI.ThinkDelay(seed, salt, 0, total);
            for (int i = 0; i < sp.Subs.Length; i++)
            {
                if (pick < sp.Subs[i].AiWeight) return i;
                pick -= sp.Subs[i].AiWeight;
            }
            return -1;
        }

        // An advance picked by weight (-1 if the position has none).
        static int PickAdvance(PinSpec sp, long seed, int salt)
        {
            int total = 0;
            for (int i = 0; i < sp.Advances.Length; i++) total += sp.Advances[i].AiWeight;
            if (total <= 0) return -1;
            long pick = OpponentAI.ThinkDelay(seed, salt, 0, total);
            for (int i = 0; i < sp.Advances.Length; i++)
            {
                if (pick < sp.Advances[i].AiWeight) return i;
                pick -= sp.Advances[i].AiWeight;
            }
            return -1;
        }

        public static PinTopAction TopAi(PinState s, long nowMs, float skill)
        {
            if (s.Over || TopBusy(s, nowMs)) return PinTopAction.None;
            PinSpec sp = PinTable.Of(s.Position);

            // An escape is coming: take the stance that stops it, after a reaction time.
            if (s.BMove == PinBottomAct.Escape && EscapeOk(s, s.BIndex))
            {
                PinStance need = sp.Escapes[s.BIndex].Stopper;
                bool misread = Chance(s.BMoveStartMs, 51, Lerp(Misread0, Misread1, skill));
                PinStance want = need;
                if (misread) want = need == PinStance.Post ? PinStance.Tight : PinStance.Post;
                PinTopAct wantAct = want == PinStance.Post ? PinTopAct.Post : PinTopAct.Tight;
                if (s.TMove == wantAct) return PinTopAction.None;
                if (s.TMove == PinTopAct.None && (s.Stance == want || s.Stance == PinStance.Grapevine)) return PinTopAction.None;
                // If the advance / submission finishes before the escape lands, finish it.
                if (TopWorking(s.TMove) && s.TMoveStartMs + s.TMoveDurMs <= s.BMoveStartMs + s.BMoveDurMs)
                    return PinTopAction.None;
                if (nowMs - s.BMoveStartMs >= React(skill, s.BMoveStartMs, 52)) return new PinTopAction { Act = wantAct };
                return PinTopAction.None;
            }

            if (s.TMove != PinTopAct.None) return PinTopAction.None;

            // Points are pending: hold the position until they are given.
            if (PendingPoints(s) > 0) return PinTopAction.None;

            long seed = s.TopReadyMs;
            bool press = BottomBusy(s, nowMs);
            if (nowMs - seed < (press ? Follow(skill, seed, 54) : Think(skill, seed, 53))) return PinTopAction.None;

            // The bottom is covering up: move on instead, or lean on it.
            if (s.Defending)
            {
                int adv = PickAdvance(sp, seed, 56);
                if (adv >= 0) return PinTopAction.Advance(adv);
                if (s.Stance != PinStance.Tight) return PinTopAction.Tight;
                return PinTopAction.None;
            }

            // The bottom cannot move (its escape was just stopped): attack now.
            if (press)
            {
                int j = PickSub(sp, seed, 55);
                if (j >= 0) return PinTopAction.Submit(j);
            }

            // Otherwise advances and submissions by weight.
            int totalAdv = 0, totalSub = 0;
            for (int i = 0; i < sp.Advances.Length; i++) totalAdv += sp.Advances[i].AiWeight;
            for (int i = 0; i < sp.Subs.Length; i++) totalSub += sp.Subs[i].AiWeight;
            if (totalAdv + totalSub <= 0) return PinTopAction.None;
            long r = OpponentAI.ThinkDelay(seed, 57, 0, totalAdv + totalSub);
            if (r < totalAdv)
            {
                int adv = PickAdvance(sp, seed, 56);
                return adv >= 0 ? PinTopAction.Advance(adv) : PinTopAction.None;
            }
            int sub = PickSub(sp, seed, 55);
            return sub >= 0 ? PinTopAction.Submit(sub) : PinTopAction.None;
        }

        // An escape picked by weight. deadlineMs: only escapes that land by then
        // (SentinelTimeMs = no deadline). skip: a stance whose escapes are left out
        // (Neutral = none left out). -1 if there is none.
        static int PickEscape(PinState s, PinSpec sp, long nowMs, long seed, int salt, long deadlineMs, PinStance skip)
        {
            int total = 0;
            for (int i = 0; i < sp.Escapes.Length; i++)
                if (EscapeFits(s, sp, i, nowMs, deadlineMs, skip)) total += sp.Escapes[i].AiWeight;
            if (total <= 0) return -1;
            long pick = OpponentAI.ThinkDelay(seed, salt, 0, total);
            for (int i = 0; i < sp.Escapes.Length; i++)
            {
                if (!EscapeFits(s, sp, i, nowMs, deadlineMs, skip)) continue;
                if (pick < sp.Escapes[i].AiWeight) return i;
                pick -= sp.Escapes[i].AiWeight;
            }
            return -1;
        }

        static bool EscapeFits(PinState s, PinSpec sp, int i, long nowMs, long deadlineMs, PinStance skip)
        {
            if (skip != PinStance.Neutral && Stops(skip, sp.Escapes[i])) return false;
            if (deadlineMs == BJJConst.SentinelTimeMs) return true;
            return nowMs + EscapeMs(s, i) <= deadlineMs;
        }

        public static PinBottomAction BottomAi(PinState s, long nowMs, float skill)
        {
            if (s.Over || BottomBusy(s, nowMs)) return PinBottomAction.None;
            PinSpec sp = PinTable.Of(s.Position);
            long none = BJJConst.SentinelTimeMs;

            if (s.BMove == PinBottomAct.Escape)
            {
                // The top has set the stance that stops this one: change to an escape it does not stop.
                if (EscapeOk(s, s.BIndex) && s.TMove == PinTopAct.None && s.Stance != PinStance.Grapevine
                    && Stops(s.Stance, sp.Escapes[s.BIndex])
                    && Chance(s.BMoveStartMs, 61, Lerp(Feint0, Feint1, skill))
                    && nowMs - s.StanceSinceMs >= React(skill, s.StanceSinceMs, 62) / 2)
                {
                    int other = PickEscape(s, sp, nowMs, s.StanceSinceMs, 67, none, s.Stance);
                    if (other >= 0) return PinBottomAction.Escape(other);
                }
                return PinBottomAction.None;
            }
            if (s.BMove != PinBottomAct.None) return PinBottomAction.None;   // covering up

            // A submission is coming: get out first if that works, otherwise cover up.
            if (s.TMove == PinTopAct.Submit)
            {
                long seed1 = s.TMoveStartMs;
                long end = s.TMoveStartMs + s.TMoveDurMs;
                if (nowMs - seed1 < React(skill, seed1, 63)) return PinBottomAction.None;
                if (Chance(seed1, 64, Lerp(EscapeVsSub0, EscapeVsSub1, skill)))
                {
                    int i1 = PickEscape(s, sp, nowMs, seed1, 65, end, PinStance.Neutral);
                    if (i1 >= 0) return PinBottomAction.Escape(i1);
                }
                if (s.Defending) return PinBottomAction.None;
                if (nowMs + DefendSetMs <= end) return PinBottomAction.Defend;
                int late = PickEscape(s, sp, nowMs, seed1, 65, end, PinStance.Neutral);
                return late >= 0 ? PinBottomAction.Escape(late) : PinBottomAction.None;
            }

            // The position is being advanced: escape if it lands first.
            if (s.TMove == PinTopAct.Advance)
            {
                long seed2 = s.TMoveStartMs;
                if (nowMs - seed2 < React(skill, seed2, 68)) return PinBottomAction.None;
                int i2 = PickEscape(s, sp, nowMs, seed2, 65, s.TMoveStartMs + s.TMoveDurMs, PinStance.Neutral);
                return i2 >= 0 ? PinBottomAction.Escape(i2) : PinBottomAction.None;
            }

            // The top is holding a stance: use an escape that stance does not stop.
            if (s.TMove == PinTopAct.None && s.Stance != PinStance.Neutral)
            {
                if (s.Stance == PinStance.Grapevine) return PinBottomAction.None;   // wait it out
                long seed3 = s.StanceSinceMs;
                if (nowMs - seed3 < React(skill, seed3, 66)) return PinBottomAction.None;
                int i3 = PickEscape(s, sp, nowMs, seed3, 65, none, s.Stance);
                return i3 >= 0 ? PinBottomAction.Escape(i3) : PinBottomAction.None;
            }

            long seed = s.BottomReadyMs;
            if (nowMs - seed < Think(skill, seed, 69)) return PinBottomAction.None;
            int i = PickEscape(s, sp, nowMs, seed, 65, none, PinStance.Neutral);
            return i >= 0 ? PinBottomAction.Escape(i) : PinBottomAction.None;
        }

        // -----------------------------------------------------------------
        // For the renderer
        // -----------------------------------------------------------------

        public static PinView View(PinState s, long nowMs)
        {
            PinSpec sp = PinTable.Of(s.Position);
            int pending = PendingPoints(s);
            var v = new PinView
            {
                Position = s.Position,
                PendingPoints = pending,
                SecureProgress = pending > 0 ? Fraction(s.PositionSinceMs, SecureMs, nowMs) : 1f,
                Escape = PinEscape.None, EscapeSequenceId = "",
                Defending = s.Defending,
                TopMove = s.TMove, Sub = PinSubmission.None, AdvanceTo = s.Position, TopSequenceId = "",
                Stance = s.Stance,
                TopStamina = s.TopStamina, BottomStamina = s.BottomStamina,
            };
            if (s.BMove == PinBottomAct.Escape && EscapeOk(s, s.BIndex))
            {
                v.Escape = sp.Escapes[s.BIndex].Escape;
                v.EscapeSequenceId = sp.Escapes[s.BIndex].SequenceId;
                v.EscapeProgress = Fraction(s.BMoveStartMs, s.BMoveDurMs, nowMs);
            }
            if (s.TMove != PinTopAct.None) v.TopProgress = Fraction(s.TMoveStartMs, s.TMoveDurMs, nowMs);
            if (s.TMove == PinTopAct.Advance && s.TIndex < sp.Advances.Length)
            {
                v.AdvanceTo = sp.Advances[s.TIndex].To;
                v.TopSequenceId = sp.Advances[s.TIndex].SequenceId;
            }
            else if (s.TMove == PinTopAct.Submit && s.TIndex < sp.Subs.Length)
            {
                v.Sub = sp.Subs[s.TIndex].Sub;
                v.TopSequenceId = sp.Subs[s.TIndex].SequenceId;
            }
            return v;
        }

        // -----------------------------------------------------------------
        // For the HUD / procedure board (same shapes as BJJProtocol.cs)
        // -----------------------------------------------------------------

        // Proposed keys (pin_positions_v1; the wiring is BJJGameManager's).
        public static string EscapeKey(int index)  => index == 0 ? "Space" : index == 1 ? "V" : "B";
        public const  string DefendKey = "X";
        public static string AdvanceKey(int index) => index == 0 ? "F" : "C";
        public static string SubmitKey(int index)  => index == 0 ? "Space" : index == 1 ? "V" : "B";
        public static string StanceKey(PinStance st) => st == PinStance.Post ? "W" : st == PinStance.Tight ? "S" : "R";

        public static string PositionName(PinPosition p) => PinTable.Of(p).Name;

        public static string StanceLabel(PinPosition p, PinStance st)
        {
            PinSpec sp = PinTable.Of(p);
            switch (st)
            {
                case PinStance.Post:      return sp.PostLabel;
                case PinStance.Tight:     return sp.TightLabel;
                case PinStance.Grapevine: return "グレイプバイン（両足を絡める）";
                default:                  return "";
            }
        }

        public static string EscapeName(PinEscape e)
        {
            for (int i = 0; i < PinTable.All.Length; i++)
                for (int j = 0; j < PinTable.All[i].Escapes.Length; j++)
                    if (PinTable.All[i].Escapes[j].Escape == e) return PinTable.All[i].Escapes[j].Name;
            return "";
        }

        public static string SubmissionName(PinSubmission t)
        {
            for (int i = 0; i < PinTable.All.Length; i++)
                for (int j = 0; j < PinTable.All[i].Subs.Length; j++)
                    if (PinTable.All[i].Subs[j].Sub == t) return PinTable.All[i].Subs[j].Name;
            return "";
        }

        static string Seconds(long ms) => ((ms < 0 ? 0 : ms) / 1000f).ToString("0.0");

        static ProtoStep PStep(string label, string key, bool done) => new ProtoStep { Label = label, Key = key, Done = done };

        // The top's choices in this position: one line per advance and submission.
        public static ProtoLine[] TopLines(PinState s, long nowMs)
        {
            PinSpec sp = PinTable.Of(s.Position);
            var lines = new List<ProtoLine>(4);
            for (int i = 0; i < sp.Advances.Length; i++)
            {
                bool going = s.TMove == PinTopAct.Advance && s.TIndex == i;
                int pts = PinTable.Of(sp.Advances[i].To).Points;
                lines.Add(new ProtoLine { Name = sp.Advances[i].Name,
                    Goal = pts > 0 ? "移った先で 3 秒抑えると " + pts + " 点" : "次の攻めにつなぐ",
                    Steps = new[] { new ProtoStep { Label = "局面を進める", Key = AdvanceKey(i), Done = going,
                        Why = "動いている間は抑えがゆるむ。相手が逃げに出ていない間に動く" } } });
            }
            for (int i = 0; i < sp.Subs.Length; i++)
            {
                bool going = s.TMove == PinTopAct.Submit && s.TIndex == i;
                lines.Add(new ProtoLine { Name = sp.Subs[i].Name, Goal = "一本をねらう",
                    Steps = new[] { new ProtoStep { Label = "極めに入る", Key = SubmitKey(i), Done = going,
                        Why = "入ると極めの攻防になる。そこからは連打で極める" } } });
            }
            return lines.ToArray();
        }

        // The bottom's choices in this position: one line per escape.
        public static ProtoLine[] BottomLines(PinState s, long nowMs)
        {
            PinSpec sp = PinTable.Of(s.Position);
            var lines = new List<ProtoLine>(3);
            for (int i = 0; i < sp.Escapes.Length; i++)
            {
                bool going = s.BMove == PinBottomAct.Escape && s.BIndex == i;
                PinEscapeSpec es = sp.Escapes[i];
                string goal = es.Result == PinEscapeResult.Reversal ? "上下を入れ替える"
                            : es.Result == PinEscapeResult.Guard ? "足を戻してガードに戻す"
                            : es.Result == PinEscapeResult.Turtle ? "亀になってしのぐ（次に立つか、前転でガードへ）"
                            : "立って離れ、立ち技に戻す";
                lines.Add(new ProtoLine { Name = es.Name, Goal = goal,
                    Steps = new[] { new ProtoStep { Label = "仕掛ける", Key = EscapeKey(i), Done = going,
                        Why = "相手が「" + StanceLabel(s.Position, es.Stopper) + "」構えだと止められる。構えていない間に" } } });
            }
            return lines.ToArray();
        }

        // What the top can answer with right now.
        public static ProtoAnswer[] TopAnswers(PinState s, long nowMs)
        {
            var a = new List<ProtoAnswer>(3);
            if (s.Over) return a.ToArray();
            PinSpec sp = PinTable.Of(s.Position);

            if (s.BMove == PinBottomAct.Escape && EscapeOk(s, s.BIndex))
            {
                PinEscapeSpec e = sp.Escapes[s.BIndex];
                bool held = s.TMove == PinTopAct.None && Stops(s.Stance, e);
                long setMs = StanceSetMs + (TopWorking(s.TMove) ? StanceCancelExtraMs : 0);
                long left = s.BMoveStartMs + s.BMoveDurMs - setMs - nowMs;
                string warn = "";
                for (int i = 0; i < sp.Escapes.Length; i++)
                    if (sp.Escapes[i].Stopper != e.Stopper) { warn = "構えたままだと" + sp.Escapes[i].Name + "が速く入る"; break; }
                if (held)
                    a.Add(new ProtoAnswer { Label = e.Name + "を止めている", Key = "", Warn = warn });
                else if (left > 0)
                    a.Add(new ProtoAnswer { Label = e.Name + "が来る。" + StanceLabel(s.Position, e.Stopper) + "（あと " + Seconds(left) + " 秒）",
                                            Key = StanceKey(e.Stopper), Warn = warn });
                else
                    a.Add(new ProtoAnswer { Label = e.Name + "が来る。もう間に合わない", Key = "", Warn = "" });
                if (!held && sp.Grapevine && CanTop(s, PinTopAction.Grapevine, nowMs) && left > 0)
                    a.Add(new ProtoAnswer { Label = "グレイプバインで両方止める", Key = StanceKey(PinStance.Grapevine),
                                            Warn = "3 秒しか保てない。そのあと 4 秒は使えない" });
            }
            int pending = PendingPoints(s);
            if (pending > 0)
                a.Add(new ProtoAnswer { Label = sp.Name + "を保つ。あと " + Seconds(s.PositionSinceMs + SecureMs - nowMs) + " 秒で " + pending + " 点",
                                        Key = "", Warn = "" });
            if (s.Defending && s.TMove != PinTopAct.Advance)
                a.Add(new ProtoAnswer { Label = sp.Advances.Length > 0 ? "相手は守りを固めている。極めは止まる。局面を進める" : "相手は守りを固めている。腰を落として削る",
                                        Key = sp.Advances.Length > 0 ? AdvanceKey(0) : StanceKey(PinStance.Tight), Warn = "" });
            if (BottomBusy(s, nowMs) && s.TMove == PinTopAct.None && sp.Subs.Length > 0 && !s.Defending)
                a.Add(new ProtoAnswer { Label = "相手は返しを止められて動けない。いま" + sp.Subs[0].Name + "に入る", Key = SubmitKey(0), Warn = "" });
            if (s.TMove == PinTopAct.None && s.Stance == PinStance.Grapevine)
                a.Add(new ProtoAnswer { Label = "グレイプバイン（あと " + Seconds(s.StanceSinceMs + GrapevineMaxMs - nowMs) + " 秒で解ける）", Key = "", Warn = "" });
            return a.ToArray();
        }

        // What the bottom can answer with right now.
        public static ProtoAnswer[] BottomAnswers(PinState s, long nowMs)
        {
            var a = new List<ProtoAnswer>(3);
            if (s.Over) return a.ToArray();
            PinSpec sp = PinTable.Of(s.Position);

            if (BottomBusy(s, nowMs))
            {
                a.Add(new ProtoAnswer { Label = "体勢を戻している（あと " + Seconds(s.BottomBusyUntilMs - nowMs) + " 秒）", Key = "", Warn = "" });
                return a.ToArray();
            }

            if (s.TMove == PinTopAct.Submit && s.TIndex < sp.Subs.Length)
            {
                long left = s.TMoveStartMs + s.TMoveDurMs - nowMs;
                string name = sp.Subs[s.TIndex].Name;
                if (s.Defending)
                    a.Add(new ProtoAnswer { Label = name + "を守っている", Key = "", Warn = "守ったままでは返せない" });
                else
                    a.Add(new ProtoAnswer { Label = name + "が来る（あと " + Seconds(left) + " 秒）。肘を締めて守る", Key = DefendKey,
                                            Warn = "守っている間は局面を進められやすい" });
                a.Add(new ProtoAnswer { Label = "相手の手はふさがっている。いま返せば速く入る", Key = "Space / V", Warn = "極めのほうが早いと間に合わない" });
            }
            else if (s.TMove == PinTopAct.Advance && s.TIndex < sp.Advances.Length)
            {
                long left = s.TMoveStartMs + s.TMoveDurMs - nowMs;
                a.Add(new ProtoAnswer { Label = sp.Advances[s.TIndex].Name + "動いた（あと " + Seconds(left) + " 秒）。すき間ができている。いま返す",
                                        Key = "Space / V", Warn = "先に進まれると返しは消える" });
            }
            else if (s.TMove == PinTopAct.None && s.Stance != PinStance.Neutral)
            {
                if (s.Stance == PinStance.Grapevine)
                    a.Add(new ProtoAnswer { Label = "足を絡められている。解けるのを待つ（あと " + Seconds(s.StanceSinceMs + GrapevineMaxMs - nowMs) + " 秒）",
                                            Key = "", Warn = "" });
                else
                    for (int i = 0; i < sp.Escapes.Length; i++)
                        if (!Stops(s.Stance, sp.Escapes[i]))
                        {
                            string why = s.Stance == PinStance.Post ? "相手は手を着いて腰が浮いている。" : "相手は腰を落として手を着いていない。";
                            a.Add(new ProtoAnswer { Label = why + sp.Escapes[i].Name + "が速く入る", Key = EscapeKey(i), Warn = "" });
                            break;
                        }
            }

            if (s.BMove == PinBottomAct.Escape && EscapeOk(s, s.BIndex) && s.TMove == PinTopAct.None
                && s.Stance != PinStance.Grapevine && Stops(s.Stance, sp.Escapes[s.BIndex]))
            {
                for (int i = 0; i < sp.Escapes.Length; i++)
                    if (!Stops(s.Stance, sp.Escapes[i]))
                    {
                        a.Add(new ProtoAnswer { Label = "止めに来た。" + sp.Escapes[i].Name + "へ切り替える", Key = EscapeKey(i), Warn = "" });
                        break;
                    }
            }
            if (s.BottomStamina < 0.3f)
                a.Add(new ProtoAnswer { Label = "スタミナが少ない。返しが遅くなっている", Key = "", Warn = "" });
            return a.ToArray();
        }
    }

    // ---------------------------------------------------------------------
    // Scoring — the proposed MatchOps.ApplyPin (pin_positions_v1 §4).
    //
    // BJJMatch.cs is owned by another lane, so this lives here and uses only
    // its public surface (MatchState's fields, RefCall). When it is merged into
    // the trunk it can move into MatchOps unchanged, with Award / Worked
    // replaced by the private helpers there.
    //
    // IBJJF: a reversal from under mount / side control / back is NOT a sweep
    // (a sweep starts from guard or half guard), so Reversed earns nothing.
    // Recovering guard, turtling and standing up earn nothing either.
    // ---------------------------------------------------------------------

    public static class PinScoring
    {
        public const int KneeOnBellyPoints = 2;
        public const int MountPoints       = 4;
        public const int BackPoints        = 4;

        static void Award(ref MatchState m, MatchSide who, int points, int activity)
        {
            if (who == MatchSide.White) { m.White.Points += points; m.White.Activity += activity; }
            else                        { m.Blue.Points  += points; m.Blue.Activity  += activity; }
        }

        static void Worked(ref MatchState m, MatchSide who)
        {
            if (who == MatchSide.White) m.StallWhiteMs = 0f; else m.StallBlueMs = 0f;
        }

        // The events speak of top / bottom; `whiteIsBottom` says which athlete that is.
        public static MatchState Apply(MatchState m, PinEvent e, bool whiteIsBottom, List<RefCall> calls)
        {
            if (m.Over) return m;
            MatchSide bottom = whiteIsBottom ? MatchSide.White : MatchSide.Blue;
            MatchSide top    = whiteIsBottom ? MatchSide.Blue : MatchSide.White;
            switch (e.Kind)
            {
                case PinEventKind.EscapeStarted:
                    Worked(ref m, bottom);
                    Award(ref m, bottom, 0, 1);
                    break;
                case PinEventKind.AdvanceStarted:
                case PinEventKind.SubmissionStarted:
                    Worked(ref m, top);
                    Award(ref m, top, 0, 1);
                    break;

                case PinEventKind.PositionAdvanced:
                case PinEventKind.SubmissionEntered:   // decided by the fight that follows (Submit / NearSubmission)
                    Worked(ref m, top);
                    break;

                case PinEventKind.PositionSecured:
                    if (e.Points > 0)
                    {
                        Worked(ref m, top);
                        Award(ref m, top, e.Points, 0);
                        calls.Add(new RefCall { Kind = RefCallKind.Points, Side = top, Amount = e.Points });
                    }
                    break;

                // No points for any of these (see above).
                case PinEventKind.Reversed:
                case PinEventKind.GuardRecovered:
                case PinEventKind.Turtled:
                case PinEventKind.StoodUp:
                    Worked(ref m, bottom);
                    break;

                case PinEventKind.Stuffed:
                    // Whoever stopped the move was active.
                    Worked(ref m, e.By == PinRole.Bottom ? top : bottom);
                    break;

                case PinEventKind.TimedOut:
                    break;
            }
            return m;
        }
    }
}
