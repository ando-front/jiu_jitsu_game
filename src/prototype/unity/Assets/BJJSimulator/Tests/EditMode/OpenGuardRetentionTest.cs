// NUnit EditMode tests for the staged pass and the guard-retention answers.
// There is no Web counterpart: the open-guard layer exists on the Unity side only.
//
// Reference: docs/design/open_guard_v1.md §12.
//
// Run from Unity Editor: Window → General → Test Runner → EditMode.

using System.Collections.Generic;
using NUnit.Framework;

namespace BJJSimulator.Tests
{
    [TestFixture]
    public class OpenGuardRetentionTests
    {
        const long T0 = 1000;

        // The guard has just been cleared and both athletes are free to move.
        static OpenGuardState Cleared(OpenGuardKind last)
        {
            OpenGuardState s = OpenGuardOps.InitialFormed(0, last);
            s.Kind = OpenGuardKind.None;
            s.TopBusyUntilMs = BJJConst.SentinelTimeMs;
            s.BottomBusyUntilMs = BJJConst.SentinelTimeMs;
            return s;
        }

        // Steps at 60 fps with no new input until the predicate holds (or 10 s pass). Returns the time reached.
        static long RunUntil(ref OpenGuardState s, long fromMs, List<OpenGuardEvent> events, System.Func<OpenGuardState, bool> done)
        {
            long now = fromMs;
            for (int i = 0; i < 600 && !done(s) && !s.Over; i++)
            {
                now += 16;
                s = OpenGuardOps.Step(s, OpenGuardBottomAction.None, OpenGuardTopAction.None, now, events);
            }
            return now;
        }

        static bool Has(List<OpenGuardEvent> events, OpenGuardEventKind kind)
        {
            for (int i = 0; i < events.Count; i++) if (events[i].Kind == kind) return true;
            return false;
        }

        static int Count(List<OpenGuardEvent> events, OpenGuardEventKind kind)
        {
            int n = 0;
            for (int i = 0; i < events.Count; i++) if (events[i].Kind == kind) n++;
            return n;
        }

        static OpenGuardState StartPass(OpenGuardKind last, OpenGuardTopAction pass, List<OpenGuardEvent> events)
        {
            OpenGuardState s = Cleared(last);
            return OpenGuardOps.Step(s, OpenGuardBottomAction.None, pass, T0, events);
        }

        [Test]
        public void Pass_RunsThroughThreeStages_ThenScores()
        {
            var ev = new List<OpenGuardEvent>();
            OpenGuardState s = StartPass(OpenGuardKind.DeLaRiva, OpenGuardTopAction.Pass, ev);
            Assert.AreEqual(1, s.PassStage);
            Assert.AreEqual(OpenGuardTechnique.KneeSlicePass, s.PassTech);

            RunUntil(ref s, T0, ev, st => false);

            Assert.IsTrue(s.Over);
            Assert.AreEqual(2, Count(ev, OpenGuardEventKind.PassAdvanced));
            Assert.IsTrue(Has(ev, OpenGuardEventKind.Passed));
        }

        [Test]
        public void FittingAnswer_InTheFirstStage_StopsThePassAndRebuildsAGuard()
        {
            var ev = new List<OpenGuardEvent>();
            OpenGuardState s = StartPass(OpenGuardKind.DeLaRiva, OpenGuardTopAction.Pass, ev);
            s = OpenGuardOps.Step(s, OpenGuardBottomAction.Retain(OpenGuardRetention.KneeShield), OpenGuardTopAction.None, T0 + 16, ev);
            Assert.IsTrue(Has(ev, OpenGuardEventKind.RetentionStarted));

            RunUntil(ref s, T0 + 16, ev, st => st.Kind != OpenGuardKind.None);

            Assert.AreEqual(OpenGuardKind.HalfGuard, s.Kind);   // a knee shield recovers half guard
            Assert.AreEqual(0, s.PassStage);
            Assert.IsTrue(Has(ev, OpenGuardEventKind.Stuffed));
            Assert.IsFalse(s.Over);
            Assert.Less(s.BottomStamina, 1f);
        }

        [Test]
        public void FittingAnswer_InTheSecondStage_PushesThePassBackOneStage()
        {
            var ev = new List<OpenGuardEvent>();
            OpenGuardState s = StartPass(OpenGuardKind.DeLaRiva, OpenGuardTopAction.Pass, ev);
            long now = RunUntil(ref s, T0, ev, st => st.PassStage == 2);
            Assert.AreEqual(2, s.PassStage);

            s = OpenGuardOps.Step(s, OpenGuardBottomAction.Retain(OpenGuardRetention.Frame), OpenGuardTopAction.None, now + 16, ev);
            RunUntil(ref s, now + 16, ev, st => st.BMove == OpenGuardBottomAct.None);

            Assert.IsTrue(Has(ev, OpenGuardEventKind.PassPushedBack));
            Assert.AreEqual(1, s.PassStage);
            Assert.AreEqual(OpenGuardKind.None, s.Kind);   // not out yet
        }

        [Test]
        public void WrongAnswer_DoesNothing_AndCostsTime()
        {
            var ev = new List<OpenGuardEvent>();
            OpenGuardState s = StartPass(OpenGuardKind.DeLaRiva, OpenGuardTopAction.Pass, ev);
            s = OpenGuardOps.Step(s, OpenGuardBottomAction.Retain(OpenGuardRetention.GripBreak), OpenGuardTopAction.None, T0 + 16, ev);
            long now = RunUntil(ref s, T0 + 16, ev, st => st.BMove == OpenGuardBottomAct.None);

            Assert.IsTrue(Has(ev, OpenGuardEventKind.RetentionMissed));
            Assert.IsTrue(OpenGuardOps.BottomBusy(s, now));
            Assert.GreaterOrEqual(s.PassStage, 1);
        }

        [Test]
        public void TheAnswerThatFits_DependsOnThePassAndTheStage()
        {
            Assert.AreEqual(OpenGuardTechnique.ToreandoPass, OpenGuardTechnique.BullfighterPass);
            // Bullfighter: grip break, then leg pummel, then hip escape.
            Assert.AreEqual(OpenGuardRetentionEffect.Strong, OpenGuardOps.EffectOf(OpenGuardTechnique.BullfighterPass, 1, OpenGuardRetention.GripBreak));
            Assert.AreEqual(OpenGuardRetentionEffect.Strong, OpenGuardOps.EffectOf(OpenGuardTechnique.BullfighterPass, 2, OpenGuardRetention.LegPummel));
            Assert.AreEqual(OpenGuardRetentionEffect.Strong, OpenGuardOps.EffectOf(OpenGuardTechnique.BullfighterPass, 3, OpenGuardRetention.HipEscape));
            // Leg drag: leg pummel, then hip escape, then the far-leg frame.
            Assert.AreEqual(OpenGuardRetentionEffect.Strong, OpenGuardOps.EffectOf(OpenGuardTechnique.LegDragPass, 1, OpenGuardRetention.LegPummel));
            Assert.AreEqual(OpenGuardRetentionEffect.Strong, OpenGuardOps.EffectOf(OpenGuardTechnique.LegDragPass, 2, OpenGuardRetention.HipEscape));
            Assert.AreEqual(OpenGuardRetentionEffect.Strong, OpenGuardOps.EffectOf(OpenGuardTechnique.LegDragPass, 3, OpenGuardRetention.Frame));
            // The same answer at the same stage against the other pass.
            Assert.AreEqual(OpenGuardRetentionEffect.Miss, OpenGuardOps.EffectOf(OpenGuardTechnique.LegDragPass, 2, OpenGuardRetention.LegPummel));
            // Every pass has one fitting answer per stage, and none of them stalls in the last stage.
            foreach (OpenGuardPassSpec p in OpenGuardPassTable.All)
            {
                Assert.AreEqual(OpenGuardPassTable.Stages, p.Strong.Length, p.Name);
                for (int i = 0; i < OpenGuardPassTable.Stages; i++)
                    Assert.AreNotEqual(OpenGuardRetention.None, p.Strong[i], p.Name);
                Assert.AreEqual(OpenGuardRetention.None, p.Stall[OpenGuardPassTable.Stages - 1], p.Name);
            }
            // Every guard offers two different passes, both in the pass table.
            foreach (OpenGuardSpec g in OpenGuardTable.All)
            {
                Assert.AreNotEqual(g.Pass, g.AltPass, g.Name);
                Assert.IsNotNull(OpenGuardPassTable.Of(g.Pass), g.Name);
                Assert.IsNotNull(OpenGuardPassTable.Of(g.AltPass), g.Name);
            }
        }

        [Test]
        public void ChangingThePass_MakesTheAnswerInProgressMiss()
        {
            var ev = new List<OpenGuardEvent>();
            // Spider: bullfighter first, leg drag second.
            OpenGuardState s = StartPass(OpenGuardKind.Spider, OpenGuardTopAction.Pass, ev);
            Assert.AreEqual(OpenGuardTechnique.BullfighterPass, s.PassTech);
            long now = RunUntil(ref s, T0, ev, st => st.PassStage == 2);

            s = OpenGuardOps.Step(s, OpenGuardBottomAction.Retain(OpenGuardRetention.LegPummel), OpenGuardTopAction.None, now + 16, ev);
            Assert.IsTrue(OpenGuardOps.CanTop(s, OpenGuardTopAction.PassAlt, now + 32));
            s = OpenGuardOps.Step(s, OpenGuardBottomAction.None, OpenGuardTopAction.PassAlt, now + 32, ev);
            Assert.AreEqual(OpenGuardTechnique.LegDragPass, s.PassTech);
            Assert.AreEqual(2, s.PassStage);
            Assert.IsFalse(OpenGuardOps.CanTop(s, OpenGuardTopAction.Pass, now + 48));   // once per stage

            RunUntil(ref s, now + 32, ev, st => st.BMove == OpenGuardBottomAct.None);

            Assert.IsTrue(Has(ev, OpenGuardEventKind.PassSwitched));
            Assert.IsTrue(Has(ev, OpenGuardEventKind.RetentionMissed));
            Assert.IsFalse(Has(ev, OpenGuardEventKind.PassPushedBack));
        }

        [Test]
        public void Enter_PastTheFirstStage_StandsForTheFittingAnswer()
        {
            var ev = new List<OpenGuardEvent>();
            OpenGuardState s = StartPass(OpenGuardKind.DeLaRiva, OpenGuardTopAction.Pass, ev);
            long now = RunUntil(ref s, T0, ev, st => st.PassStage == 2);

            Assert.AreEqual(0, OpenGuardOps.EnterMode(s, OpenGuardKind.Spider, now));   // no rebuilding once the legs are passed
            OpenGuardKind[] can = OpenGuardOps.Enterable(s, now);
            Assert.AreEqual(1, can.Length);
            OpenGuardBottomAction a = OpenGuardBottomAction.Enter(can[0]);
            Assert.IsTrue(OpenGuardOps.CanBottom(s, a, now));

            s = OpenGuardOps.Step(s, a, OpenGuardTopAction.None, now + 16, ev);

            Assert.AreEqual(OpenGuardBottomAct.Retain, s.BMove);
            Assert.AreEqual(OpenGuardRetention.Frame, s.BRetain);   // knee slice, second stage
            Assert.IsTrue(s.BEasy);
        }

        [Test]
        public void Retention_NeedsStamina_AndAFreeHand()
        {
            var ev = new List<OpenGuardEvent>();
            OpenGuardState s = StartPass(OpenGuardKind.Spider, OpenGuardTopAction.Pass, ev);   // both sleeves held
            Assert.IsFalse(OpenGuardOps.CanBottom(s, OpenGuardBottomAction.Retain(OpenGuardRetention.Frame), T0 + 16));
            Assert.IsTrue(OpenGuardOps.CanBottom(s, OpenGuardBottomAction.Retain(OpenGuardRetention.HipEscape), T0 + 16));

            s = OpenGuardOps.WithStamina(s, 0.02f, 1f);
            Assert.IsFalse(OpenGuardOps.CanBottom(s, OpenGuardBottomAction.Retain(OpenGuardRetention.HipEscape), T0 + 16));
        }

        [Test]
        public void Ai_UsesBothPassesAndTheRetentionAnswers_AndReplaysTheSame()
        {
            bool bullfighter = false, legDrag = false, pushedBack = false, switched = false;
            for (int run = 0; run < 40; run++)
            {
                long t0 = 5000 + run * 7919L;
                string first = null;
                for (int rep = 0; rep < 2; rep++)
                {
                    OpenGuardState s = OpenGuardOps.InitialFormed(t0, OpenGuardKind.Spider);
                    var ev = new List<OpenGuardEvent>();
                    var log = new System.Text.StringBuilder();
                    for (int f = 0; f < 60 * 35 && !s.Over; f++)
                    {
                        long now = t0 + f * 1000L / 60;
                        ev.Clear();
                        s = OpenGuardOps.Step(s, OpenGuardOps.BottomAi(s, now, 0.5f), OpenGuardOps.TopAi(s, now, 0.5f), now, ev);
                        for (int i = 0; i < ev.Count; i++)
                        {
                            log.Append(now).Append(':').Append((int)ev[i].Kind).Append(' ');
                            if (ev[i].Kind == OpenGuardEventKind.PassStarted && ev[i].Technique == OpenGuardTechnique.BullfighterPass) bullfighter = true;
                            if (ev[i].Kind == OpenGuardEventKind.PassStarted && ev[i].Technique == OpenGuardTechnique.LegDragPass) legDrag = true;
                            if (ev[i].Kind == OpenGuardEventKind.PassPushedBack) pushedBack = true;
                            if (ev[i].Kind == OpenGuardEventKind.PassSwitched) switched = true;
                        }
                    }
                    Assert.IsTrue(s.Over);
                    if (rep == 0) first = log.ToString(); else Assert.AreEqual(first, log.ToString());
                }
            }
            Assert.IsTrue(bullfighter, "bullfighter pass");
            Assert.IsTrue(legDrag, "leg drag");
            Assert.IsTrue(pushedBack, "a pass pushed back");
            Assert.IsTrue(switched, "a pass changed");
        }
    }
}
