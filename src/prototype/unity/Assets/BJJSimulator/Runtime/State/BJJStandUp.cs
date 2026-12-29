// PURE — the standing phase that opens a match. See docs/design/match_rules_v1.md §7.
//
// Both athletes stand. Either may shoot a double-leg takedown or pull guard; a
// shot can be stuffed with a sprawl during its window. A takedown or guard pull
// ends the phase and decides who starts the ground exchange on the bottom.

using System.Collections.Generic;

namespace BJJSimulator
{
    public enum StandAction { None, Shoot, PullGuard, Sprawl }
    public enum StandPhase { Neutral, ShotIncoming, Resolving }
    public enum StandEventKind { ShotStarted, ShotStuffed, Takedown, GuardPulled }

    public struct StandEvent
    {
        public StandEventKind Kind;
        public MatchSide      By;   // the shooter / the puller
    }

    public struct StandState
    {
        public StandPhase Phase;
        public long       PhaseEnteredMs;
        public MatchSide  Actor;            // shooter (ShotIncoming) or whoever ended the phase (Resolving)
        public bool       ActorEndsOnTop;   // Resolving: takedown → true, guard pull → false
        public long       WhiteNoShotUntilMs, BlueNoShotUntilMs;  // after a stuffed shot
    }

    public static class StandOps
    {
        public const long ShotWindowMs  = 900;    // time the defender has to sprawl
        public const long StuffedLockMs = 1500;   // the stuffed shooter cannot shoot again at once

        public static StandState Initial(long nowMs) => new StandState
        {
            Phase = StandPhase.Neutral,
            PhaseEnteredMs = nowMs,
            WhiteNoShotUntilMs = BJJConst.SentinelTimeMs,
            BlueNoShotUntilMs  = BJJConst.SentinelTimeMs,
        };

        public static StandState Step(StandState s, StandAction white, StandAction blue, long nowMs, List<StandEvent> events)
        {
            switch (s.Phase)
            {
                case StandPhase.Neutral:
                {
                    // White is read first; a same-tick clash is rare enough not to matter.
                    for (int i = 0; i < 2; i++)
                    {
                        MatchSide who = i == 0 ? MatchSide.White : MatchSide.Blue;
                        StandAction act = i == 0 ? white : blue;
                        if (act == StandAction.PullGuard)
                        {
                            s.Phase = StandPhase.Resolving; s.PhaseEnteredMs = nowMs;
                            s.Actor = who; s.ActorEndsOnTop = false;
                            events.Add(new StandEvent { Kind = StandEventKind.GuardPulled, By = who });
                            return s;
                        }
                        long lockedUntil = who == MatchSide.White ? s.WhiteNoShotUntilMs : s.BlueNoShotUntilMs;
                        if (act == StandAction.Shoot && (lockedUntil == BJJConst.SentinelTimeMs || nowMs >= lockedUntil))
                        {
                            s.Phase = StandPhase.ShotIncoming; s.PhaseEnteredMs = nowMs; s.Actor = who;
                            events.Add(new StandEvent { Kind = StandEventKind.ShotStarted, By = who });
                            return s;
                        }
                    }
                    return s;
                }

                case StandPhase.ShotIncoming:
                {
                    StandAction defender = s.Actor == MatchSide.White ? blue : white;
                    if (defender == StandAction.Sprawl)
                    {
                        events.Add(new StandEvent { Kind = StandEventKind.ShotStuffed, By = s.Actor });
                        if (s.Actor == MatchSide.White) s.WhiteNoShotUntilMs = nowMs + StuffedLockMs;
                        else                            s.BlueNoShotUntilMs  = nowMs + StuffedLockMs;
                        s.Phase = StandPhase.Neutral; s.PhaseEnteredMs = nowMs;
                        return s;
                    }
                    if (nowMs - s.PhaseEnteredMs >= ShotWindowMs)
                    {
                        events.Add(new StandEvent { Kind = StandEventKind.Takedown, By = s.Actor });
                        s.Phase = StandPhase.Resolving; s.PhaseEnteredMs = nowMs; s.ActorEndsOnTop = true;
                    }
                    return s;
                }

                default:
                    return s;   // Resolving: the platform plays the transition, then starts the ground exchange
            }
        }

        // AI for either athlete. Pure: timing and choices derive from the time the
        // phase was entered (same scheme as OpponentAI.ThinkDelay).
        public static StandAction AiAction(StandState s, MatchSide me, long nowMs)
        {
            int salt = me == MatchSide.White ? 11 : 12;
            long waited = nowMs - s.PhaseEnteredMs;
            if (s.Phase == StandPhase.Neutral)
            {
                if (waited < OpponentAI.ThinkDelay(s.PhaseEnteredMs, salt, 1500, 3500)) return StandAction.None;
                // Two shots for every guard pull.
                return OpponentAI.ThinkDelay(s.PhaseEnteredMs, salt + 30, 0, 3) == 0
                    ? StandAction.PullGuard : StandAction.Shoot;
            }
            if (s.Phase == StandPhase.ShotIncoming && s.Actor != me)
            {
                // Reads the shot a little under half the time, after a short reaction.
                bool reads = OpponentAI.ThinkDelay(s.PhaseEnteredMs, salt + 60, 0, 100) < 45;
                return reads && waited >= 350 ? StandAction.Sprawl : StandAction.None;
            }
            return StandAction.None;
        }
    }
}
