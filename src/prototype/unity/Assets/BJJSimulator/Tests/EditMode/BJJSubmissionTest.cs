// NUnit EditMode tests for the submission fight (match_rules_v1 §8). Unity only:
// there is no Stage 1 counterpart.
//
// Run from Unity Editor: Window → General → Test Runner → EditMode.

using NUnit.Framework;

namespace BJJSimulator.Tests
{
    [TestFixture]
    public class BJJSubmissionTest
    {
        const float Dt = 1000f / 60f;
        const long  Now = 5000;

        static SubmissionState Begin(Technique t)
            => SubmissionOps.Start(t, MatchSide.White, 0.7f, 0.7f, Now);

        static SubmissionInput Choice(SubmissionEscape e, SubmissionAttackMode a)
            => new SubmissionInput { Escape = e, Attack = a };

        // Runs until the fight ends (or 30 s, which no fight can reach).
        static SubmissionState Run(SubmissionState s, float attack, float defend, SubmissionInput inp)
        {
            for (int i = 0; i < 1800 && s.Live; i++) s = SubmissionOps.Step(s, attack, defend, Dt, inp);
            return s;
        }

        [Test]
        public void NewTechniquesAreSubmissions()
        {
            Assert.IsTrue(MatchOps.IsSubmission(Technique.ArmBar));
            Assert.IsTrue(MatchOps.IsSubmission(Technique.Kimura));
            Assert.IsTrue(MatchOps.IsSubmission(Technique.Americana));
            Assert.IsTrue(MatchOps.IsSubmission(Technique.Guillotine));
            Assert.IsTrue(MatchOps.IsSubmission(Technique.RearNakedChoke));
            Assert.IsTrue(MatchOps.IsSubmission(Technique.BowAndArrow));
            Assert.IsTrue(MatchOps.IsSubmission(Technique.LoopChoke));
            Assert.IsFalse(MatchOps.IsSubmission(Technique.ScissorSweep));
            Assert.AreEqual(SubmissionKind.Choke, SubmissionOps.KindOf(Technique.Triangle));
            Assert.AreEqual(SubmissionKind.Joint, SubmissionOps.KindOf(Technique.ArmBar));
            Assert.AreEqual(SubmissionKind.Other, SubmissionOps.KindOf(Technique.HipBump));
            // The order of the old values is what saved data and tables rely on.
            Assert.AreEqual(6, (int)Technique.StraightAnkleLock);
            Assert.AreEqual(7, (int)Technique.ArmBar);
        }

        [Test]
        public void EffortOnlyStepStillEndsAndKeepsTheTechnique()
        {
            // The call BJJGameManager makes today.
            for (int i = 0; i < 40; i++)
            {
                var s = SubmissionOps.Start(Technique.Triangle, MatchSide.White, 0.7f, 0.7f, Now + i * 7919L);
                int steps = 0;
                while (s.Live && steps < 1800) { s = SubmissionOps.Step(s, s.AiAttack, s.AiDefend, Dt); steps++; }
                Assert.IsFalse(s.Live);
                Assert.AreNotEqual(SubmissionResult.None, s.Result);
                Assert.AreEqual(Technique.Triangle, s.Tech);
                Assert.AreEqual(0, s.Chains);
            }
        }

        [Test]
        public void JointFinishesFasterThanChoke()
        {
            var hold = Choice(SubmissionEscape.Hold, SubmissionAttackMode.Squeeze);
            var arm = Run(Begin(Technique.ArmBar), 1f, 0f, hold);
            var tri = Run(Begin(Technique.Triangle), 1f, 0f, hold);
            Assert.AreEqual(SubmissionResult.Tap, arm.Result);
            Assert.AreEqual(SubmissionResult.Tap, tri.Result);
            Assert.Less(arm.ElapsedMs * 1.5f, tri.ElapsedMs);
        }

        [Test]
        public void RightEscapeGetsOutWrongEscapeTightens()
        {
            var good = Run(Begin(Technique.Triangle), 0.5f, 1f, Choice(SubmissionEscape.Posture, SubmissionAttackMode.Squeeze));
            Assert.AreEqual(SubmissionResult.Escaped, good.Result);
            Assert.AreEqual(SubmissionFinish.Escaped, good.Finish);
            Assert.AreEqual(SubmissionAftermath.DefenderPast, good.After);

            var bad = Run(Begin(Technique.Triangle), 0.5f, 1f, Choice(SubmissionEscape.Turn, SubmissionAttackMode.Squeeze));
            Assert.AreEqual(SubmissionResult.Tap, bad.Result);
        }

        [Test]
        public void AdjustBluntsTheRightEscape()
        {
            var squeeze = Begin(Technique.ArmBar);
            var adjust  = Begin(Technique.ArmBar);
            for (int i = 0; i < 60; i++)
            {
                squeeze = SubmissionOps.Step(squeeze, 1f, 1f, Dt, Choice(SubmissionEscape.PullOut, SubmissionAttackMode.Squeeze));
                adjust  = SubmissionOps.Step(adjust,  1f, 1f, Dt, Choice(SubmissionEscape.PullOut, SubmissionAttackMode.Adjust));
            }
            Assert.Greater(adjust.Tightness, squeeze.Tightness + 0.05f);
        }

        [Test]
        public void SwitchFollowsTheEscape()
        {
            // Posturing out of the triangle straightens the arm.
            var s = SubmissionOps.Step(Begin(Technique.Triangle), 0f, 0f, Dt,
                Choice(SubmissionEscape.Posture, SubmissionAttackMode.Switch));
            Assert.IsTrue(s.Live);
            Assert.AreEqual(Technique.ArmBar, s.Tech);
            Assert.AreEqual(Technique.Triangle, s.FirstTech);
            Assert.AreEqual(1, s.Chains);
            Assert.IsFalse(s.SwitchFailed);
            Assert.Less(s.Tightness, SubmissionOps.StartTightness);
            Assert.Greater(s.Tightness, SubmissionOps.StartTightness - 0.1f);

            // Asking again at once does nothing: the next change has to wait.
            var again = SubmissionOps.Step(s, 0f, 0f, Dt, Choice(SubmissionEscape.PullOut, SubmissionAttackMode.Switch));
            Assert.AreEqual(Technique.ArmBar, again.Tech);
            Assert.AreEqual(1, again.Chains);
        }

        [Test]
        public void SwitchWithNothingToGoToLoosensTheHold()
        {
            var s = SubmissionOps.Step(Begin(Technique.Triangle), 0f, 0f, Dt,
                Choice(SubmissionEscape.Protect, SubmissionAttackMode.Switch));
            Assert.AreEqual(Technique.Triangle, s.Tech);
            Assert.AreEqual(0, s.Chains);
            Assert.IsTrue(s.SwitchFailed);
            Assert.Less(s.Tightness, SubmissionOps.StartTightness - 0.1f);
        }

        [Test]
        public void ChainTargetsNeverFavourTheEscapeThatOpenedThem()
        {
            var escapes = new[] { SubmissionEscape.Posture, SubmissionEscape.PullOut, SubmissionEscape.Protect, SubmissionEscape.Turn };
            foreach (Technique t in System.Enum.GetValues(typeof(Technique)))
            {
                if (!MatchOps.IsSubmission(t)) continue;
                Assert.IsNotNull(SubmissionOps.TechniqueName(t));
                Assert.AreNotEqual(SubmissionEscape.Hold, SubmissionOps.BestEscape(t));
                foreach (var e in escapes)
                {
                    Technique to;
                    if (!SubmissionOps.ChainFor(t, e, out to)) continue;
                    Assert.IsTrue(MatchOps.IsSubmission(to));
                    Assert.AreNotEqual(EscapeEffect.Good, SubmissionOps.EffectOf(to, e));
                }
            }
        }

        [Test]
        public void ChokeHeldDeepPutsTheDefenderToSleep()
        {
            var hold = Choice(SubmissionEscape.Hold, SubmissionAttackMode.Squeeze);
            var s = Begin(Technique.Triangle);
            s.Tightness = 0.9f;
            s = Run(s, 0f, 0.4f, hold);   // about level: it never reaches 1
            Assert.AreEqual(SubmissionResult.Tap, s.Result);
            Assert.AreEqual(SubmissionFinish.Asleep, s.Finish);
            Assert.Greater(s.ElapsedMs, 1400f);

            // A joint lock held as deep comes on much sooner.
            var j = Begin(Technique.ArmBar);
            j.Tightness = 0.9f;
            j = Run(j, 0f, 0.1f, hold);
            Assert.AreEqual(SubmissionFinish.Locked, j.Finish);
            Assert.Less(j.ElapsedMs, 700f);
        }

        [Test]
        public void DefenderCanGiveUp()
        {
            var s = SubmissionOps.Step(Begin(Technique.Kimura), 0f, 1f, Dt, new SubmissionInput { Tap = true });
            Assert.IsFalse(s.Live);
            Assert.AreEqual(SubmissionResult.Tap, s.Result);
            Assert.AreEqual(SubmissionFinish.GaveUp, s.Finish);
        }

        [Test]
        public void AiChoicesRepeatForTheSameStartTime()
        {
            var a = SubmissionOps.Start(Technique.CrossCollar, MatchSide.Blue, 0.8f, 0.6f, 123456L, 0.8f, 0.3f);
            var b = a;
            var auto = default(SubmissionInput);
            for (int i = 0; i < 1800 && a.Live; i++)
            {
                a = SubmissionOps.Step(a, a.AiAttack, a.AiDefend, Dt, auto);
                b = SubmissionOps.Step(b, b.AiAttack, b.AiDefend, Dt, auto);
                Assert.AreEqual(a.Tightness, b.Tightness);
                Assert.AreEqual(a.Tech, b.Tech);
                Assert.AreEqual(a.Escape, b.Escape);
            }
            Assert.IsFalse(a.Live);
            Assert.IsTrue(MatchOps.IsSubmission(a.Tech));
        }
    }
}
