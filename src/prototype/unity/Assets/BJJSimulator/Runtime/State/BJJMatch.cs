// PURE — match layer above the exchange sim. See docs/design/match_rules_v1.md.
//
// The sim (GameStateOps.Step) models one closed-guard exchange and ends it on a
// sweep, pass, submission or guard opening. A match strings exchanges together
// under an IBJJF-style clock, tallies points / advantages / penalties from the
// sim's events, and decides the winner.

using System.Collections.Generic;

namespace BJJSimulator
{
    public enum GameMode { Practice, Match }
    public enum Belt { White, Blue, Purple, Brown, Black }
    // The two athletes, by gi colour. Who is on the bottom changes during a match
    // (takedowns, guard pulls, sweeps); the tallies stay with the athlete.
    public enum MatchSide { White, Blue }

    public enum MatchResultKind
    {
        None, Submission, Points, Advantages, Penalties, RefereeDecision, Disqualification,
    }

    public enum RefCallKind { Combate, Parou, Points, Advantage, Penalty, Winner }

    public struct RefCall
    {
        public RefCallKind Kind;
        public MatchSide   Side;    // who the call is for (Penalty: who is penalised)
        public int         Amount;  // Points: 2 / 3; Penalty: that side's running count
    }

    public struct SideTally
    {
        public int Points;
        public int Advantages;
        public int Penalties;
        public int Activity;   // attacking actions, used only for a referee decision
    }

    public struct MatchState
    {
        public SideTally White, Blue;
        public float ElapsedMs, LengthMs;
        public float StallWhiteMs, StallBlueMs;
        public bool  Over;
        public bool  Free;   // free practice (§1): no clock, no stalling calls
        public MatchResultKind ResultKind;
        public MatchSide       Winner;
        public Technique       WinningTechnique; // valid when ResultKind == Submission

        public float RemainingMs => System.Math.Max(0f, LengthMs - ElapsedMs);
    }

    public static class MatchOps
    {
        // IBJJF adult divisions.
        public static int MinutesFor(Belt b)
        {
            switch (b)
            {
                case Belt.White:  return 5;
                case Belt.Blue:   return 6;
                case Belt.Purple: return 7;
                case Belt.Brown:  return 8;
                default:          return 10;
            }
        }

        public const int   SweepPoints = 2;
        public const int   PassPoints  = 3;
        public const float StallLimitMs = 20000f;   // lack of combativeness
        public const int   DisqualifyAtPenalty = 4;

        public static MatchState Initial(Belt belt) => new MatchState
        {
            LengthMs = MinutesFor(belt) * 60f * 1000f,
        };

        public static bool IsSubmission(Technique t) =>
            t == Technique.Triangle || t == Technique.Omoplata || t == Technique.CrossCollar ||
            t == Technique.StraightAnkleLock ||
            t == Technique.ArmBar || t == Technique.Kimura || t == Technique.Americana ||
            t == Technique.Guillotine || t == Technique.RearNakedChoke ||
            t == Technique.BowAndArrow || t == Technique.LoopChoke;

        public const int TakedownPoints = 2;

        static MatchSide Other(MatchSide s) => s == MatchSide.White ? MatchSide.Blue : MatchSide.White;

        static void Award(ref MatchState m, MatchSide who, int points, int advantages, int activity)
        {
            if (who == MatchSide.White) { m.White.Points += points; m.White.Advantages += advantages; m.White.Activity += activity; }
            else                        { m.Blue.Points  += points; m.Blue.Advantages  += advantages; m.Blue.Activity  += activity; }
        }

        static void Worked(ref MatchState m, MatchSide who)
        {
            if (who == MatchSide.White) m.StallWhiteMs = 0f; else m.StallBlueMs = 0f;
        }

        // One tick of match bookkeeping. `events` are the sim events of the same
        // tick (empty while standing); `whiteIsBottom` says which athlete holds the
        // sim's Bottom role; `calls` receives what the referee signals.
        public static MatchState Step(MatchState m, SimEvent[] events, float dtMs, bool whiteIsBottom, List<RefCall> calls)
        {
            if (m.Over) return m;
            MatchSide bottom = whiteIsBottom ? MatchSide.White : MatchSide.Blue;
            MatchSide top    = Other(bottom);

            m.ElapsedMs    += dtMs;
            m.StallWhiteMs += dtMs;
            m.StallBlueMs  += dtMs;

            for (int i = 0; i < events.Length; i++)
            {
                var e = events[i];
                switch (e.Kind)
                {
                    // Bottom is working: grips, an attack window.
                    case SimEventKind.HandGripped:
                        Worked(ref m, bottom);
                        break;
                    case SimEventKind.WindowOpening:
                        Worked(ref m, bottom);
                        Award(ref m, bottom, 0, 0, 1);
                        break;

                    // Top is working: grip cuts, pass attempts, opening the guard.
                    case SimEventKind.CutStarted:
                        Worked(ref m, top);
                        break;
                    case SimEventKind.CutSucceeded:
                    case SimEventKind.PassStarted:
                    case SimEventKind.GuardOpened:
                        Worked(ref m, top);
                        Award(ref m, top, 0, 0, 1);
                        break;

                    // The attack was real enough that it had to be countered:
                    // advantage to the attacker, and the defender was active.
                    case SimEventKind.CounterConfirmed:
                        Worked(ref m, top);
                        Award(ref m, top, 0, 0, 1);
                        Award(ref m, bottom, 0, 1, 0);
                        calls.Add(new RefCall { Kind = RefCallKind.Advantage, Side = bottom, Amount = 1 });
                        break;

                    case SimEventKind.SweepCompleted:
                        Award(ref m, bottom, SweepPoints, 0, 0);
                        calls.Add(new RefCall { Kind = RefCallKind.Points, Side = bottom, Amount = SweepPoints });
                        break;
                    // The sim ends the exchange on PassSucceeded; its own GuardPassed
                    // (after a hold in side control) never gets the chance to fire.
                    case SimEventKind.PassSucceeded:
                        Award(ref m, top, PassPoints, 0, 0);
                        calls.Add(new RefCall { Kind = RefCallKind.Points, Side = top, Amount = PassPoints });
                        break;

                    case SimEventKind.TechniqueConfirmed:
                        // A submission is decided by the fight that follows
                        // (BJJSubmission.cs → Submit / NearSubmission).
                        Worked(ref m, bottom);
                        break;
                }
            }

            if (m.Free) { m.StallWhiteMs = m.StallBlueMs = 0f; m.ElapsedMs = 0f; return m; }

            if (m.StallWhiteMs >= StallLimitMs)
            {
                m.StallWhiteMs = 0f;
                m = Penalise(m, MatchSide.White, calls);
                if (m.Over) return m;
            }
            if (m.StallBlueMs >= StallLimitMs)
            {
                m.StallBlueMs = 0f;
                m = Penalise(m, MatchSide.Blue, calls);
                if (m.Over) return m;
            }

            if (m.ElapsedMs >= m.LengthMs)
            {
                m.ElapsedMs = m.LengthMs;
                return Decide(m, calls);
            }
            return m;
        }

        // The locked-in submission was finished: the match is over.
        public static MatchState Submit(MatchState m, MatchSide winner, Technique tech, List<RefCall> calls)
        {
            if (m.Over) return m;
            m.WinningTechnique = tech;
            return Finish(m, MatchResultKind.Submission, winner, calls);
        }

        // The defender got out of a locked-in submission: advantage to the attacker.
        public static MatchState NearSubmission(MatchState m, MatchSide attacker, List<RefCall> calls)
        {
            if (m.Over) return m;
            Award(ref m, attacker, 0, 1, 1);
            Worked(ref m, Other(attacker));
            calls.Add(new RefCall { Kind = RefCallKind.Advantage, Side = attacker, Amount = 1 });
            return m;
        }

        // Standing phase events (BJJStandUp.cs).
        public static MatchState ApplyStand(MatchState m, StandEvent e, List<RefCall> calls)
        {
            if (m.Over) return m;
            switch (e.Kind)
            {
                case StandEventKind.ShotStarted:
                    Worked(ref m, e.By);
                    Award(ref m, e.By, 0, 0, 1);
                    break;
                case StandEventKind.ShotStuffed:   // the defender sprawled
                    Worked(ref m, Other(e.By));
                    Award(ref m, Other(e.By), 0, 0, 1);
                    break;
                case StandEventKind.Takedown:
                    Award(ref m, e.By, TakedownPoints, 0, 0);
                    calls.Add(new RefCall { Kind = RefCallKind.Points, Side = e.By, Amount = TakedownPoints });
                    break;
                case StandEventKind.GuardPulled:   // no points for pulling guard
                    Worked(ref m, e.By);
                    break;
                case StandEventKind.OutOfBounds:   // stopped and restarted in the centre
                    calls.Add(new RefCall { Kind = RefCallKind.Parou });
                    break;
            }
            return m;
        }

        // Open-guard exchange events (BJJOpenGuard.cs, open_guard_v1 §4). The events
        // speak of bottom / top; `whiteIsBottom` says which athlete that is.
        public static MatchState ApplyOpenGuard(MatchState m, OpenGuardEvent e, bool whiteIsBottom, List<RefCall> calls)
        {
            if (m.Over) return m;
            MatchSide bottom = whiteIsBottom ? MatchSide.White : MatchSide.Blue;
            MatchSide top    = Other(bottom);
            switch (e.Kind)
            {
                // Bottom is working: building or changing guard.
                case OpenGuardEventKind.GuardFormed:
                case OpenGuardEventKind.Switched:
                case OpenGuardEventKind.ClosedGuardRecovered:
                case OpenGuardEventKind.StoodUp:
                    Worked(ref m, bottom);
                    break;
                case OpenGuardEventKind.SweepStarted:
                case OpenGuardEventKind.EntryStarted:
                    Worked(ref m, bottom);
                    Award(ref m, bottom, 0, 0, 1);
                    break;

                // Top is working: taking the guard apart, passing.
                case OpenGuardEventKind.GripStripped:
                case OpenGuardEventKind.HookCleared:
                case OpenGuardEventKind.PassStarted:
                    Worked(ref m, top);
                    Award(ref m, top, 0, 0, 1);
                    break;

                case OpenGuardEventKind.Swept:
                    Award(ref m, bottom, SweepPoints, 0, 0);
                    calls.Add(new RefCall { Kind = RefCallKind.Points, Side = bottom, Amount = SweepPoints });
                    break;
                case OpenGuardEventKind.BackTaken:
                    Award(ref m, bottom, OpenGuardOps.BackTakePoints, 0, 0);
                    calls.Add(new RefCall { Kind = RefCallKind.Points, Side = bottom, Amount = OpenGuardOps.BackTakePoints });
                    break;
                case OpenGuardEventKind.Passed:
                    Award(ref m, top, PassPoints, 0, 0);
                    calls.Add(new RefCall { Kind = RefCallKind.Points, Side = top, Amount = PassPoints });
                    break;

                // A submission is decided by the fight that follows (Submit / NearSubmission).
                case OpenGuardEventKind.SubmissionEntered:
                    Worked(ref m, bottom);
                    break;

                case OpenGuardEventKind.Stuffed:
                    if (e.By == OpenGuardRole.Bottom)
                    {
                        // The technique had to be stopped: advantage to the attacker
                        // (closing the guard is not an attack), and the top was active.
                        Worked(ref m, top);
                        Award(ref m, top, 0, 0, 1);
                        if (e.Technique != OpenGuardTechnique.None && e.Technique != OpenGuardTechnique.CloseGuard)
                        {
                            Award(ref m, bottom, 0, 1, 0);
                            calls.Add(new RefCall { Kind = RefCallKind.Advantage, Side = bottom, Amount = 1 });
                        }
                    }
                    else
                    {
                        // The guard was recovered in front of the pass: advantage to
                        // the passer if the pass was at least half way.
                        Worked(ref m, bottom);
                        Award(ref m, bottom, 0, 0, 1);
                        if (e.Progress >= OpenGuardOps.NearPassProgress)
                        {
                            Award(ref m, top, 0, 1, 0);
                            calls.Add(new RefCall { Kind = RefCallKind.Advantage, Side = top, Amount = 1 });
                        }
                    }
                    break;

                case OpenGuardEventKind.TimedOut:
                    break;
            }
            return m;
        }

        // 1st: marked. 2nd: advantage to the opponent. 3rd: 2 points to the
        // opponent. 4th: disqualification.
        public static MatchState Penalise(MatchState m, MatchSide side, List<RefCall> calls)
        {
            int n;
            if (side == MatchSide.White) n = ++m.White.Penalties; else n = ++m.Blue.Penalties;
            calls.Add(new RefCall { Kind = RefCallKind.Penalty, Side = side, Amount = n });

            MatchSide other = Other(side);
            if (n == 2) Award(ref m, other, 0, 1, 0);
            else if (n == 3) Award(ref m, other, 2, 0, 0);
            else if (n >= DisqualifyAtPenalty)
            {
                return Finish(m, MatchResultKind.Disqualification, other, calls);
            }
            return m;
        }

        // Time is up: points, then advantages, then fewer penalties, then the referee.
        public static MatchState Decide(MatchState m, List<RefCall> calls)
        {
            if (m.White.Points != m.Blue.Points)
                return Finish(m, MatchResultKind.Points,
                    m.White.Points > m.Blue.Points ? MatchSide.White : MatchSide.Blue, calls);
            if (m.White.Advantages != m.Blue.Advantages)
                return Finish(m, MatchResultKind.Advantages,
                    m.White.Advantages > m.Blue.Advantages ? MatchSide.White : MatchSide.Blue, calls);
            if (m.White.Penalties != m.Blue.Penalties)
                return Finish(m, MatchResultKind.Penalties,
                    m.White.Penalties < m.Blue.Penalties ? MatchSide.White : MatchSide.Blue, calls);
            return Finish(m, MatchResultKind.RefereeDecision,
                m.Blue.Activity > m.White.Activity ? MatchSide.Blue : MatchSide.White, calls);
        }

        private static MatchState Finish(MatchState m, MatchResultKind kind, MatchSide winner, List<RefCall> calls)
        {
            m.Over = true;
            m.ResultKind = kind;
            m.Winner = winner;
            calls.Add(new RefCall { Kind = RefCallKind.Parou, Side = winner });
            calls.Add(new RefCall { Kind = RefCallKind.Winner, Side = winner });
            return m;
        }
    }
}
