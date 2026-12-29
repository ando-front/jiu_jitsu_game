// NUnit EditMode tests for Runtime/State/BJJAthlete.cs
// (docs/design/athlete_attributes_v1.md). No Stage 1 counterpart yet.
//
// Run from Unity Editor: Window → General → Test Runner → EditMode.

using NUnit.Framework;

namespace BJJSimulator.Tests
{
    [TestFixture]
    public class BJJAthleteTest
    {
        const float Eps = 1e-4f;

        static AthleteTraits Traits(Belt belt, WeightClass weight, AgeDivision age)
            => AthleteOps.TraitsFor(AthleteProfile.Of(belt, weight, age));

        [Test]
        public void BaselineTraitsAreAllOne()
        {
            var t = AthleteOps.TraitsFor(AthleteProfile.Baseline);
            Assert.AreEqual(1f, t.Strength, Eps);
            Assert.AreEqual(1f, t.Speed, Eps);
            Assert.AreEqual(1f, t.Endurance, Eps);
            Assert.AreEqual(1f, t.Recovery, Eps);
            Assert.AreEqual(1f, t.Grip, Eps);
            Assert.AreEqual(1f, t.Flexibility, Eps);
            Assert.AreEqual(1f, t.Technique, Eps);
            Assert.AreEqual(1f, t.Toughness, Eps);
            Assert.AreEqual(1f, AthleteOps.ActionTimeMul(t), Eps);
            Assert.AreEqual(1f, AthleteOps.ReactionTimeMul(t), Eps);
        }

        [Test]
        public void HeavierIsStrongerAndSlower()
        {
            for (int w = (int)WeightClass.Rooster; w < (int)WeightClass.UltraHeavy; w++)
            {
                var lighter = Traits(Belt.Purple, (WeightClass)w, AgeDivision.Adult);
                var heavier = Traits(Belt.Purple, (WeightClass)(w + 1), AgeDivision.Adult);
                Assert.Greater(heavier.Strength, lighter.Strength);
                Assert.Greater(heavier.Grip, lighter.Grip);
                Assert.Less(heavier.Speed, lighter.Speed);
                Assert.Less(heavier.Endurance, lighter.Endurance);
                Assert.Less(heavier.Flexibility, lighter.Flexibility);
                Assert.AreEqual(lighter.Technique, heavier.Technique, Eps);
            }
        }

        [Test]
        public void OlderRecoversSlowerButKeepsTechnique()
        {
            for (int a = (int)AgeDivision.Adult; a < (int)AgeDivision.Master7; a++)
            {
                var younger = Traits(Belt.Black, WeightClass.Middle, (AgeDivision)a);
                var older   = Traits(Belt.Black, WeightClass.Middle, (AgeDivision)(a + 1));
                Assert.Less(older.Recovery, younger.Recovery);
                Assert.Less(older.Speed, younger.Speed);
                Assert.LessOrEqual(older.Strength, younger.Strength);
                Assert.AreEqual(younger.Technique, older.Technique, Eps);
            }
        }

        [Test]
        public void HigherBeltHasMoreTechniqueAndFasterActions()
        {
            for (int b = (int)Belt.White; b < (int)Belt.Black; b++)
            {
                var lower  = Traits((Belt)b, WeightClass.Middle, AgeDivision.Adult);
                var higher = Traits((Belt)(b + 1), WeightClass.Middle, AgeDivision.Adult);
                Assert.Greater(higher.Technique, lower.Technique);
                Assert.Less(AthleteOps.ActionTimeMul(higher), AthleteOps.ActionTimeMul(lower));
                Assert.AreEqual(lower.Strength, higher.Strength, Eps);
                Assert.AreEqual(lower.Speed, higher.Speed, Eps);
            }
        }

        [Test]
        public void EveryTraitStaysInsideTheClamp()
        {
            for (int b = 0; b <= (int)Belt.Black; b++)
            for (int w = 0; w <= (int)WeightClass.UltraHeavy; w++)
            for (int a = 0; a <= (int)AgeDivision.Master7; a++)
            {
                var t = Traits((Belt)b, (WeightClass)w, (AgeDivision)a);
                float[] all = { t.Strength, t.Speed, t.Endurance, t.Recovery, t.Grip, t.Flexibility, t.Technique, t.Toughness };
                for (int i = 0; i < all.Length; i++)
                {
                    Assert.GreaterOrEqual(all[i], AthleteOps.TraitMin - Eps);
                    Assert.LessOrEqual(all[i], AthleteOps.TraitMax + Eps);
                }
            }
        }

        [Test]
        public void BaselineMatchupIsNeutral()
        {
            var t = Traits(Belt.Brown, WeightClass.Heavy, AgeDivision.Master2);
            var m = AthleteOps.Matchup(t, t);
            Assert.AreEqual(0.5f, m.TetherYield, Eps);
            Assert.AreEqual(1f, m.Pressure, Eps);
            // The remaining modifiers are neutral only for the baseline athlete:
            // they weigh different traits on the two sides.
            var n = AthleteOps.Matchup(AthleteTraits.Baseline, AthleteTraits.Baseline);
            Assert.AreEqual(0L, n.ShotWindowDeltaMs);
            Assert.AreEqual(0.5f, n.TetherYield, Eps);
            Assert.AreEqual(1f, n.Pressure, Eps);
            Assert.AreEqual(1f, n.GripBreak, Eps);
            Assert.AreEqual(1f, n.PostureBreak, Eps);
            Assert.AreEqual(1f, n.Sweep, Eps);
            Assert.AreEqual(1f, n.Pass, Eps);
            Assert.AreEqual(1f, n.GuardRecovery, Eps);
            Assert.AreEqual(1f, n.SubmissionFinish, Eps);
            Assert.AreEqual(1f, n.SubmissionEscape, Eps);
        }

        [Test]
        public void MatchupIsSymmetric()
        {
            var heavy = Traits(Belt.Purple, WeightClass.SuperHeavy, AgeDivision.Adult);
            var light = Traits(Belt.Purple, WeightClass.Feather, AgeDivision.Adult);
            var hl = AthleteOps.Matchup(heavy, light);
            var lh = AthleteOps.Matchup(light, heavy);
            Assert.AreEqual(1f, hl.Pressure * lh.Pressure, Eps);
            Assert.AreEqual(1f, hl.TetherYield + lh.TetherYield, Eps);
            Assert.Greater(hl.Pressure, 1f);
            Assert.Less(hl.TetherYield, 0.5f);          // the lighter one is dragged
            Assert.Greater(hl.GripBreak, lh.GripBreak);
            Assert.Greater(hl.Sweep, lh.Sweep);
        }

        [Test]
        public void HigherBeltFinishesAndEscapesSubmissionsBetter()
        {
            var black = Traits(Belt.Black, WeightClass.Middle, AgeDivision.Adult);
            var white = Traits(Belt.White, WeightClass.Middle, AgeDivision.Adult);
            var bw = AthleteOps.Matchup(black, white);
            var wb = AthleteOps.Matchup(white, black);
            Assert.Greater(bw.SubmissionFinish, 1f);
            Assert.Greater(bw.SubmissionEscape, 1f);
            Assert.Less(wb.SubmissionFinish, 1f);
            Assert.Less(wb.SubmissionEscape, 1f);
            Assert.Less(bw.ShotWindowDeltaMs, 0L);       // the black belt's shot is harder to stuff
            Assert.Greater(wb.ShotWindowDeltaMs, 0L);
            Assert.LessOrEqual(bw.Pass, AthleteOps.MatchupMax + Eps);
            Assert.GreaterOrEqual(wb.Pass, 1f / AthleteOps.MatchupMax - Eps);
        }

        [Test]
        public void MatchMinutesFollowBeltAndAge()
        {
            for (int b = 0; b <= (int)Belt.Black; b++)
                Assert.AreEqual(MatchOps.MinutesFor((Belt)b), AthleteOps.MatchMinutes((Belt)b, AgeDivision.Adult));
            Assert.AreEqual(10, AthleteOps.MatchMinutes(Belt.Black, AgeDivision.Adult));
            Assert.AreEqual(6, AthleteOps.MatchMinutes(Belt.Black, AgeDivision.Master1));
            Assert.AreEqual(5, AthleteOps.MatchMinutes(Belt.Black, AgeDivision.Master3));
            Assert.AreEqual(5, AthleteOps.MatchMinutes(Belt.Blue, AgeDivision.Juvenile));
            // Different divisions: the shorter match.
            Assert.AreEqual(5, AthleteOps.MatchMinutes(
                AthleteProfile.Of(Belt.Black, WeightClass.Middle, AgeDivision.Adult),
                AthleteProfile.Of(Belt.White, WeightClass.Middle, AgeDivision.Adult)));
        }

        [Test]
        public void AiSkillAndStyleFollowTheProfile()
        {
            Assert.AreEqual(0f, AthleteOps.AiSkill(AthleteProfile.Of(Belt.White, WeightClass.Middle, AgeDivision.Adult)), Eps);
            Assert.AreEqual(0.5f, AthleteOps.AiSkill(AthleteProfile.Baseline), Eps);
            Assert.AreEqual(1f, AthleteOps.AiSkill(AthleteProfile.Of(Belt.Black, WeightClass.Rooster, AgeDivision.Master5)), Eps);

            var mid = AthleteOps.StyleFor(AthleteProfile.Baseline);
            Assert.AreEqual(5, mid.PlanTieUp);
            Assert.AreEqual(2, mid.PlanShoot);
            Assert.AreEqual(2, mid.PlanPull);
            Assert.AreEqual(1, mid.PlanWait);
            Assert.AreEqual(0.5f, mid.TopPreference, Eps);
            Assert.AreEqual(0.5f, mid.Aggression, Eps);
            Assert.AreEqual(0.5f, mid.PressurePassBias, Eps);
            Assert.AreEqual(0.5f, mid.SubmissionBias, Eps);

            var heavy = AthleteOps.StyleFor(AthleteProfile.Of(Belt.Purple, WeightClass.UltraHeavy, AgeDivision.Master4));
            var light = AthleteOps.StyleFor(AthleteProfile.Of(Belt.Purple, WeightClass.Rooster, AgeDivision.Adult));
            Assert.Greater(heavy.TopPreference, light.TopPreference);
            Assert.Greater(light.PlanPull, heavy.PlanPull);
            Assert.AreEqual(10, heavy.PlanTieUp + heavy.PlanShoot + heavy.PlanPull + heavy.PlanWait);
            Assert.AreEqual(10, light.PlanTieUp + light.PlanShoot + light.PlanPull + light.PlanWait);
        }

        [Test]
        public void StaminaConfigScalesWithEnduranceAndRecovery()
        {
            var b = AthleteOps.StaminaFor(AthleteTraits.Baseline);
            Assert.AreEqual(StaminaConfig.Default.HandActiveDrainPerSec, b.HandActiveDrainPerSec, 1e-6f);
            Assert.AreEqual(StaminaConfig.Default.BreathRecoverPerSec, b.BreathRecoverPerSec, 1e-6f);
            Assert.AreEqual(StaminaConfig.Default.LowGripCap, b.LowGripCap, 1e-6f);

            var old = AthleteOps.StaminaFor(Traits(Belt.Purple, WeightClass.Heavy, AgeDivision.Master5));
            Assert.Greater(old.HandActiveDrainPerSec, b.HandActiveDrainPerSec);
            Assert.Less(old.BreathRecoverPerSec, b.BreathRecoverPerSec);

            Assert.AreEqual(350L, AthleteOps.ScaleMs(350, 1f));
            Assert.AreEqual(1L, AthleteOps.ScaleMs(10, 0f));
        }
    }
}
