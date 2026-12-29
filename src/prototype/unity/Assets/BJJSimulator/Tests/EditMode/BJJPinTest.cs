// NUnit EditMode tests for the pin exchange (Runtime/State/BJJPin.cs,
// docs/design/pin_positions_v1.md). PoC: a handful of cases, no Web mirror.
//
// Run from Unity Editor: Window → General → Test Runner → EditMode.

using System.Collections.Generic;
using NUnit.Framework;

namespace BJJSimulator.Tests
{
    [TestFixture]
    public class BJJPinTest
    {
        const int UpaIndex = 0;          // PinTable: mount escapes
        const int ElbowEscapeIndex = 1;
        const int MountAdvanceIndex = 1; // PinTable: side control advances
        const int CrossChokeIndex = 1;   // PinTable: mount submissions

        // Steps at 16 ms with the same actions until toMs or the exchange ends.
        static PinState Run(PinState s, PinBottomAction b, PinTopAction t, long fromMs, long toMs, List<PinEvent> ev)
        {
            for (long now = fromMs; now <= toMs && !s.Over; now += 16)
                s = PinOps.Step(s, b, t, now, ev);
            return s;
        }

        static bool Has(List<PinEvent> ev, PinEventKind kind)
        {
            for (int i = 0; i < ev.Count; i++) if (ev[i].Kind == kind) return true;
            return false;
        }

        static PinEvent First(List<PinEvent> ev, PinEventKind kind)
        {
            for (int i = 0; i < ev.Count; i++) if (ev[i].Kind == kind) return ev[i];
            Assert.Fail("event not found: " + kind);
            return default(PinEvent);
        }

        static int Count(List<PinEvent> ev, PinEventKind kind)
        {
            int n = 0;
            for (int i = 0; i < ev.Count; i++) if (ev[i].Kind == kind) n++;
            return n;
        }

        [Test]
        public void TableNamesTheRowsTheTestsUse()
        {
            PinSpec mount = PinTable.Of(PinPosition.Mount);
            Assert.AreEqual(PinEscape.Upa, mount.Escapes[UpaIndex].Escape);
            Assert.AreEqual(PinEscape.ElbowEscape, mount.Escapes[ElbowEscapeIndex].Escape);
            Assert.AreEqual(PinSubmission.MountCrossChoke, mount.Subs[CrossChokeIndex].Sub);
            Assert.AreEqual(PinPosition.Mount, PinTable.Of(PinPosition.SideControl).Advances[MountAdvanceIndex].To);
        }

        [Test]
        public void UpaReversesWhenTheTopDoesNotPost_AndScoresNothing()
        {
            var ev = new List<PinEvent>();
            PinState s = PinOps.Initial(0, PinPosition.Mount);
            s = Run(s, PinBottomAction.Escape(UpaIndex), PinTopAction.None, 16, 3000, ev);

            Assert.IsTrue(s.Over);
            PinEvent e = First(ev, PinEventKind.Reversed);
            Assert.AreEqual(PinEscape.Upa, e.Escape);
            Assert.AreEqual("upa", e.SequenceId);

            // IBJJF: a reversal from under mount is not a sweep.
            var calls = new List<RefCall>();
            MatchState m = MatchOps.Initial(Belt.White);
            for (int i = 0; i < ev.Count; i++) m = PinScoring.Apply(m, ev[i], true, calls);
            Assert.AreEqual(0, m.White.Points);
            Assert.AreEqual(0, m.Blue.Points);
            Assert.AreEqual(0, calls.Count);
        }

        [Test]
        public void UpaIsStoppedByAPostedTop()
        {
            var ev = new List<PinEvent>();
            PinState s = PinOps.Initial(0, PinPosition.Mount);
            s = Run(s, PinBottomAction.None, PinTopAction.Post, 16, 1000, ev);
            Assert.AreEqual(PinStance.Post, s.Stance);

            s = Run(s, PinBottomAction.Escape(UpaIndex), PinTopAction.None, 1016, 2400, ev);
            Assert.IsFalse(s.Over);
            Assert.IsFalse(Has(ev, PinEventKind.Reversed));
            PinEvent e = First(ev, PinEventKind.Stuffed);
            Assert.AreEqual(PinRole.Bottom, e.By);
            Assert.IsTrue(PinOps.BottomBusy(s, 2400));
        }

        [Test]
        public void ElbowEscapeGoesThroughAPostedTop_AndFaster()
        {
            var ev = new List<PinEvent>();
            PinState s = PinOps.Initial(0, PinPosition.Mount);
            long neutralMs = PinOps.EscapeMs(s, ElbowEscapeIndex);
            s = Run(s, PinBottomAction.None, PinTopAction.Post, 16, 1000, ev);
            Assert.Less(PinOps.EscapeMs(s, ElbowEscapeIndex), neutralMs);

            s = Run(s, PinBottomAction.Escape(ElbowEscapeIndex), PinTopAction.None, 1016, 3000, ev);
            Assert.IsTrue(s.Over);
            PinEvent e = First(ev, PinEventKind.GuardRecovered);
            Assert.AreEqual(PinGuard.Half, e.Guard);
        }

        [Test]
        public void ElbowEscapeIsStoppedByLowHips_AndUpaThenGoesThrough()
        {
            var ev = new List<PinEvent>();
            PinState s = PinOps.Initial(0, PinPosition.Mount);
            s = Run(s, PinBottomAction.None, PinTopAction.Tight, 16, 1000, ev);
            Assert.AreEqual(PinStance.Tight, s.Stance);

            s = Run(s, PinBottomAction.Escape(ElbowEscapeIndex), PinTopAction.None, 1016, 2600, ev);
            Assert.IsFalse(s.Over);
            Assert.AreEqual(1, Count(ev, PinEventKind.Stuffed));

            // The top stays low: the bridge is the answer once the bottom can move again.
            s = Run(s, PinBottomAction.Escape(UpaIndex), PinTopAction.None, 2616, 6000, ev);
            Assert.IsTrue(s.Over);
            Assert.IsTrue(Has(ev, PinEventKind.Reversed));
        }

        [Test]
        public void MountScoresFourAfterThreeSeconds_Once()
        {
            var ev = new List<PinEvent>();
            PinState s = PinOps.Initial(0, PinPosition.SideControl);
            s = Run(s, PinBottomAction.None, PinTopAction.Advance(MountAdvanceIndex), 16, 4000, ev);
            Assert.AreEqual(PinPosition.Mount, s.Position);
            Assert.IsFalse(Has(ev, PinEventKind.PositionSecured));   // not three seconds yet

            s = Run(s, PinBottomAction.None, PinTopAction.None, 4016, 9000, ev);
            Assert.AreEqual(1, Count(ev, PinEventKind.PositionSecured));
            Assert.AreEqual(PinScoring.MountPoints, First(ev, PinEventKind.PositionSecured).Points);

            var calls = new List<RefCall>();
            MatchState m = MatchOps.Initial(Belt.White);
            for (int i = 0; i < ev.Count; i++) m = PinScoring.Apply(m, ev[i], true, calls);
            Assert.AreEqual(4, m.Blue.Points);    // white is the bottom, blue the top
            Assert.AreEqual(0, m.White.Points);
        }

        [Test]
        public void SubmissionIsEntered_UnlessTheBottomCoversUp()
        {
            var ev = new List<PinEvent>();
            PinState s = PinOps.Initial(0, PinPosition.Mount);
            s = Run(s, PinBottomAction.None, PinTopAction.Submit(CrossChokeIndex), 16, 3000, ev);
            Assert.IsTrue(s.Over);
            PinEvent e = First(ev, PinEventKind.SubmissionEntered);
            Assert.AreEqual(PinSubmission.MountCrossChoke, e.Sub);
            Assert.IsTrue(e.HasSimTechnique);
            Assert.AreEqual(Technique.CrossCollar, e.Submission);

            ev.Clear();
            s = PinOps.Initial(0, PinPosition.Mount);
            s = Run(s, PinBottomAction.Defend, PinTopAction.Submit(CrossChokeIndex), 16, 2000, ev);
            Assert.IsFalse(s.Over);
            Assert.AreEqual(PinRole.Top, First(ev, PinEventKind.Stuffed).By);
        }

        [Test]
        public void AiAgainstAiIsRepeatableAndEnds()
        {
            var a = new List<PinEvent>();
            var b = new List<PinEvent>();
            for (int run = 0; run < 2; run++)
            {
                List<PinEvent> ev = run == 0 ? a : b;
                PinState s = PinOps.Initial(5000, PinPosition.SideControl);
                for (long now = 5016; now <= 5000 + PinOps.TimeLimitMs + 100 && !s.Over; now += 16)
                    s = PinOps.Step(s, PinOps.BottomAi(s, now, 0.5f), PinOps.TopAi(s, now, 0.5f), now, ev);
                Assert.IsTrue(s.Over);
            }
            Assert.AreEqual(a.Count, b.Count);
            Assert.Greater(a.Count, 0);
            Assert.AreEqual(a[a.Count - 1].Kind, b[b.Count - 1].Kind);
        }
    }
}
