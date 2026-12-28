// EditMode tests for BJJSequences — mirrors tests/unit/sequences.test.ts in
// the Stage 1 prototype: every technique plays from first frame to last
// without a joint going through the mat or jumping between frames.

using NUnit.Framework;
using UnityEngine;
using BJJSimulator.Platform;

namespace BJJSimulator.Tests
{
    public class BJJSequencesTest
    {
        [Test]
        public void EverySequence_HasPosesForEveryStep()
        {
            Assert.That(BJJSequences.All.Length, Is.EqualTo(BJJSequenceData.All.Length));
            foreach (var seq in BJJSequences.All)
            {
                Assert.That(seq.Steps.Length, Is.GreaterThanOrEqualTo(3), seq.Id);
                foreach (var s in seq.Steps)
                {
                    Assert.That(s.Caption.Length, Is.GreaterThan(5), seq.Id);
                    Assert.That(s.Poses, Is.Not.Null, seq.Id);
                }
            }
        }

        static Vector3[] Points(ScenePoses p)
        {
            var b = BJJPose.ComputeBodyFrames(p.Bottom, BJJPose.BottomPlacement);
            var t = BJJPose.ComputeBodyFrames(p.Top, BJJPose.TopPlacement);
            return new[] { b.PelvisPos, b.HeadPos, b.KneeL, b.KneeR, t.PelvisPos, t.HeadPos, t.KneeL, t.KneeR };
        }

        [Test]
        public void EverySequence_StaysAboveTheMat()
        {
            foreach (var seq in BJJSequences.All)
            {
                for (float t = 0f; t <= seq.DurationMs + 500f; t += 120f)
                {
                    var p = BJJSequences.Sample(seq, t, t).Poses;
                    Assert.That(BJJPose.LowestJointY(p.Bottom, BJJPose.BottomPlacement), Is.GreaterThan(-0.03f), $"{seq.Id} @{t}ms bottom");
                    Assert.That(BJJPose.LowestJointY(p.Top, BJJPose.TopPlacement), Is.GreaterThan(-0.03f), $"{seq.Id} @{t}ms top");
                }
            }
        }

        [Test]
        public void EverySequence_NeverJumpsBetweenFrames()
        {
            foreach (var seq in BJJSequences.All)
            {
                Vector3[] prev = Points(BJJSequences.Sample(seq, 0f, 0f).Poses);
                for (float t = 16f; t <= seq.DurationMs; t += 16f)
                {
                    Vector3[] cur = Points(BJJSequences.Sample(seq, t, 0f).Poses);
                    for (int i = 0; i < cur.Length; i++)
                        Assert.That(Vector3.Distance(cur[i], prev[i]), Is.LessThan(0.10f), $"{seq.Id} @{t}ms point {i}");
                    prev = cur;
                }
            }
        }

        [Test]
        public void SeekingToAStep_LandsOnItSettled()
        {
            foreach (var seq in BJJSequences.All)
            {
                for (int i = 0; i < seq.Steps.Length; i++)
                {
                    var s = BJJSequences.Sample(seq, BJJSequences.StepStartMs(seq, i), 0f);
                    Assert.That(s.StepIndex, Is.EqualTo(i), seq.Id);
                    Assert.That(s.Moving, Is.False, seq.Id);
                }
            }
        }
    }
}
