// PURE — technique sequences. A technique is a chain of key poses for both
// bodies, each with a one-line explanation; playback holds a step, then moves
// to the next. Ported from sequences.ts.
//
// Text and timing come from BJJSequenceData (generated from sequences.ts);
// this file holds the poses: for each step, the pose it settles on and, where
// the move re-orients a body, the solved path it follows to get there.
//
// Checked number-for-number against the TypeScript reference by
// tools/csharp_check (Tests/EditMode/Golden/pose_golden.json).

using System;
using System.Collections.Generic;
using UnityEngine;

namespace BJJSimulator.Platform
{
    public static partial class BJJPose
    {
        // Straight per-channel interpolation between two full poses. Limb
        // angles out of an IK solve are atan2 results and can sit either side
        // of ±π for near-identical limbs — blend those the short way round.
        public static BodyPose LerpBodyPose(BodyPose a, BodyPose b, float t)
        {
            float L(float x, float y) => x + (y - x) * t;
            float Ang(float x, float y)
            {
                float d = (y - x) % TWO_PI;
                if (d > Mathf.PI) d -= TWO_PI;
                else if (d < -Mathf.PI) d += TWO_PI;
                return x + d * t;
            }
            ArmPose Arm(ArmPose p, ArmPose q) => new ArmPose
            {
                ShoulderPitch = Ang(p.ShoulderPitch, q.ShoulderPitch),
                ShoulderRoll = Ang(p.ShoulderRoll, q.ShoulderRoll),
                ShoulderYaw = Ang(p.ShoulderYaw, q.ShoulderYaw),
                ElbowBend = L(p.ElbowBend, q.ElbowBend),
                Tremor = L(p.Tremor, q.Tremor),
                Grip = L(p.Grip, q.Grip),
            };
            LegPose Leg(LegPose p, LegPose q) => new LegPose
            {
                HipPitch = Ang(p.HipPitch, q.HipPitch),
                HipYaw = Ang(p.HipYaw, q.HipYaw),
                HipRoll = Ang(p.HipRoll, q.HipRoll),
                KneeBend = L(p.KneeBend, q.KneeBend),
                Ankle = L(p.Ankle, q.Ankle),
            };
            return new BodyPose
            {
                PelvisX = L(a.PelvisX, b.PelvisX), PelvisY = L(a.PelvisY, b.PelvisY), PelvisZ = L(a.PelvisZ, b.PelvisZ),
                PelvisPitch = L(a.PelvisPitch, b.PelvisPitch), PelvisYaw = L(a.PelvisYaw, b.PelvisYaw), PelvisRoll = L(a.PelvisRoll, b.PelvisRoll),
                TorsoPitch = L(a.TorsoPitch, b.TorsoPitch), TorsoYaw = L(a.TorsoYaw, b.TorsoYaw), TorsoRoll = L(a.TorsoRoll, b.TorsoRoll),
                TorsoTremor = L(a.TorsoTremor, b.TorsoTremor),
                HeadPitch = L(a.HeadPitch, b.HeadPitch), HeadYaw = L(a.HeadYaw, b.HeadYaw),
                Breath = L(a.Breath, b.Breath),
                ArmL = Arm(a.ArmL, b.ArmL), ArmR = Arm(a.ArmR, b.ArmR),
                LegL = Leg(a.LegL, b.LegL), LegR = Leg(a.LegR, b.LegR),
            };
        }
    }

    public static partial class BJJPose
    {
        // A closed guard coming open (or closing). Blended joint angles would
        // drag the heels straight through the opponent's waist; the ankles go
        // out round the flanks instead: each follows an arc from where it is in
        // `from` to where it is in `to`, bowed outward to its own side, and the
        // leg is solved to it on the blended body.
        const float OpenLegsBow = 0.40f;
        const float OpenLegsKnee = 0.20f;
        static void OpenLegsJoints(BodyPose p, float sx, out Vector3 knee, out Vector3 ankle)
        {
            BodyFrames fr = ComputeBodyFrames(p, BottomPlacement);
            LegDirections(sx < 0f ? p.LegL : p.LegR, out Vector3 thigh, out Vector3 shin);
            knee = HipWorld(fr, sx) + fr.PelvisRot.MulV(new Vector3(thigh.x * sx, thigh.y, thigh.z)) * Thigh;
            ankle = knee + fr.PelvisRot.MulV(new Vector3(shin.x * sx, shin.y, shin.z)) * Shin;
        }
        static LegPose OpenLegsSolve(BodyPose from, BodyPose to, BodyPose mid, BodyFrames mf, float u, float sx)
        {
            OpenLegsJoints(from, sx, out Vector3 aKnee, out Vector3 aAnkle);
            OpenLegsJoints(to, sx, out Vector3 bKnee, out Vector3 bAnkle);
            float bow = Mathf.Sin(Mathf.PI * u);
            float side = HipWorld(mf, sx).x - mf.PelvisPos.x < 0f ? -1f : 1f;
            Vector3 c = (aAnkle + bAnkle) * 0.5f + new Vector3(side * OpenLegsBow, 0f, 0f);
            Vector3 ankle = aAnkle * ((1f - u) * (1f - u)) + c * (2f * u * (1f - u)) + bAnkle * (u * u);
            Vector3 hint = aKnee + (bKnee - aKnee) * u + new Vector3(side * OpenLegsKnee * bow, 0f, 0f);
            float fa = sx < 0f ? from.LegL.Ankle : from.LegR.Ankle;
            float fb = sx < 0f ? to.LegL.Ankle : to.LegR.Ankle;
            return LegReach(mid, BottomPlacement, sx < 0f ? 'L' : 'R', ankle, hint, fa + (fb - fa) * u);
        }
        public static BodyPose OpenLegsBlend(BodyPose from, BodyPose to, float u)
        {
            BodyPose mid = LerpBodyPose(from, to, u);
            BodyFrames mf = ComputeBodyFrames(mid, BottomPlacement);
            LegPose legL = OpenLegsSolve(from, to, mid, mf, u, -1f);
            LegPose legR = OpenLegsSolve(from, to, mid, mf, u, 1f);
            mid.LegL = legL;
            mid.LegR = legR;
            return mid;
        }
    }

    public sealed class SequenceStep
    {
        public string Caption;
        public float MoveMs;
        public float HoldMs;
        public Func<float, ScenePoses> Poses;
        // How to get here. Null → joint angles blend from the previous step.
        public Func<float, float, ScenePoses> Via;
    }

    public sealed class TechniqueSequence
    {
        public string Id, Label, Role, Kind, From;
        public SequenceStep[] Steps;
        public float DurationMs
        {
            get { float sum = 0f; foreach (var s in Steps) sum += s.MoveMs + s.HoldMs; return sum; }
        }
    }

    public struct SequenceSample
    {
        public ScenePoses Poses;
        public int StepIndex; // the step being held or moved into
        public bool Moving;
    }

    public static class BJJSequences
    {
        // ---- Pose builders (mirror the helpers at the top of sequences.ts) ----

        static LimbSnapshot Grip(GripZone z) => new LimbSnapshot { State = HandState.Gripped, Target = z, SinceMs = -1f };
        static LimbSnapshot Reach(GripZone z) => new LimbSnapshot { State = HandState.Reaching, Target = z, SinceMs = -1f };
        static LimbSnapshot Post(BaseZone z) => new LimbSnapshot { State = HandState.Gripped, BaseTarget = z, SinceMs = -1f };
        static readonly LimbSnapshot Idle = new LimbSnapshot { State = HandState.Idle, SinceMs = -1f };

        static BottomPoseInputs Bottom(Action<BottomPoseInputsBox> set = null)
        {
            var box = new BottomPoseInputsBox
            {
                V = new BottomPoseInputs
                {
                    Stamina = 1f, Guard = GuardState.Closed, LeftHand = Idle, RightHand = Idle,
                    LeftFoot = FootState.Locked, RightFoot = FootState.Locked,
                    GripStrengthL = 0.8f, GripStrengthR = 0.8f,
                },
            };
            set?.Invoke(box);
            return box.V;
        }
        static TopPoseInputs Top(Action<TopPoseInputsBox> set = null)
        {
            var box = new TopPoseInputsBox { V = new TopPoseInputs { Stamina = 1f, LeftHand = Idle, RightHand = Idle } };
            set?.Invoke(box);
            return box.V;
        }
        // Structs are edited through a box so the setup lambdas stay one-liners.
        sealed class BottomPoseInputsBox { public BottomPoseInputs V; }
        sealed class TopPoseInputsBox { public TopPoseInputs V; }

        static Func<float, ScenePoses> Scene(Action<BottomPoseInputsBox> b = null, Action<TopPoseInputsBox> t = null)
        {
            BottomPoseInputs bi = Bottom(b);
            TopPoseInputs ti = Top(t);
            return tMs =>
            {
                BottomPoseInputs bb = bi; bb.NowMs = tMs;
                TopPoseInputs tt = ti; tt.NowMs = tMs;
                return BJJPose.ComputeScenePoses(bb, tt);
            };
        }

        static ScenePoses AsScene(FinishPoses f) => new ScenePoses { Bottom = f.Bottom, Top = f.Top };

        // A finish tableau held at a stage of its own movement.
        static Func<float, ScenePoses> Finish(FinishKind kind, BJJPose.FinishStage stage, float at = 2000f) =>
            tMs => AsScene(BJJPose.ComputeFinishPoses(kind, at + tMs, stage));

        // Moving through a tableau: u 0..1 mapped onto one stage parameter.
        static Func<float, float, ScenePoses> Through(FinishKind kind, Func<float, BJJPose.FinishStage> stageAt, float from, float to) =>
            (u, tMs) => AsScene(BJJPose.ComputeFinishPoses(kind, 2000f + tMs, stageAt(from + (to - from) * u)));

        // A closed guard coming open: the legs swing out round the opponent's
        // flanks (BJJPose.OpenLegsBlend) instead of blending straight through
        // the waist.
        static Func<float, float, ScenePoses> Unwrap(Func<float, ScenePoses> from, Func<float, ScenePoses> to) =>
            (u, tMs) =>
            {
                ScenePoses a = from(tMs);
                ScenePoses b = to(tMs);
                return new ScenePoses
                {
                    Bottom = ClearOfMat(BJJPose.OpenLegsBlend(a.Bottom, b.Bottom, u), BJJPose.BottomPlacement),
                    Top = ClearOfMat(BJJPose.LerpBodyPose(a.Top, b.Top, u), BJJPose.TopPlacement),
                };
            };

        // A solved path that ends in a given pose: follows `path`, then settles
        // into `end` over the last part of the move. (For a path solved without
        // the grips of the pose it leads to — a grip slipping out of reach
        // mid-way makes the solver switch how it closes the gap, which shows
        // as a jolt.)
        static Func<float, float, ScenePoses> Settle(Func<float, float, ScenePoses> path, Func<float, ScenePoses> end) =>
            (u, tMs) =>
            {
                ScenePoses a = path(u, tMs);
                ScenePoses b = end(tMs);
                float w = Smooth(Mathf.Max(0f, (u - 0.55f) / 0.45f));
                return new ScenePoses
                {
                    Bottom = ClearOfMat(BJJPose.LerpBodyPose(a.Bottom, b.Bottom, w), BJJPose.BottomPlacement),
                    Top = ClearOfMat(BJJPose.LerpBodyPose(a.Top, b.Top, w), BJJPose.TopPlacement),
                };
            };

        static BJJPose.FinishStage Phase(float v) => new BJJPose.FinishStage { Phase = v };
        static BJJPose.FinishStage Lock(float v) => new BJJPose.FinishStage { Lock = v };
        static BJJPose.FinishStage LockTight(float v) => new BJJPose.FinishStage { Lock = 1f, Tight = v };
        static BJJPose.FinishStage Turn(float v) => new BJJPose.FinishStage { Turn = v };
        static readonly BJJPose.FinishStage Settled = new BJJPose.FinishStage();

        static void Unlock(BottomPoseInputsBox b) { b.V.LeftFoot = FootState.Unlocked; b.V.RightFoot = FootState.Unlocked; }
        static void Window(BottomPoseInputsBox b, Technique t) { b.V.WindowOpen = true; b.V.HasWindowTechnique = true; b.V.WindowTechnique = t; }

        struct P
        {
            public Func<float, ScenePoses> Poses;
            public Func<float, float, ScenePoses> Via;
            public P(Func<float, ScenePoses> poses, Func<float, float, ScenePoses> via = null) { Poses = poses; Via = via; }
        }

        // One staged position walked from stop to stop: every step is the same
        // generator at a later value, every move a solved path between two.
        static P[] Walk(Func<float, float, ScenePoses> gen, params float[] stops)
        {
            var steps = new P[stops.Length];
            for (int i = 0; i < stops.Length; i++)
            {
                float at = stops[i];
                float prev = i == 0 ? at : stops[i - 1];
                steps[i] = new P(t => gen(t, at), i == 0 ? null : (Func<float, float, ScenePoses>)((u, t) => gen(t, prev + (at - prev) * u)));
            }
            return steps;
        }

        // Two-parameter generators walked along (a, b) pairs.
        static P[] Walk2(Func<float, float, float, ScenePoses> gen, params (float a, float b)[] stops)
        {
            var steps = new P[stops.Length];
            for (int i = 0; i < stops.Length; i++)
            {
                var at = stops[i];
                var prev = i == 0 ? at : stops[i - 1];
                steps[i] = new P(t => gen(t, at.a, at.b),
                    i == 0 ? null : (Func<float, float, ScenePoses>)((u, t) => gen(t, prev.a + (at.a - prev.a) * u, prev.b + (at.b - prev.b) * u)));
            }
            return steps;
        }

        static readonly Dictionary<string, P[]> PoseTable = new Dictionary<string, P[]>
        {
            ["double_leg"] = Walk((t, s) => BJJPose.ComputeTakedownPoses(t, s), 0f, 0.32f, 0.58f, 0.80f, 1f),
            ["guard_pull"] = Walk((t, s) => BJJPose.ComputeGuardPullPoses(t, s), 0f, 0.38f, 0.72f, 1f),
            ["imanari_roll"] = Walk((t, s) => BJJPose.ComputeImanariRollPoses(t, s), 0f, 0.18f, 0.38f, 0.58f, 0.80f, 1f),
            ["triangle"] = new[]
            {
                new P(Scene(b => { b.V.LeftHand = Grip(GripZone.SleeveR); b.V.RightHand = Grip(GripZone.SleeveL); })),
                new P(Scene(b => { b.V.LeftHand = Grip(GripZone.SleeveR); b.V.RightHand = Grip(GripZone.SleeveL); },
                            t => { t.V.PostureBreakY = 0.8f; })),
                new P(Scene(b => { Unlock(b); b.V.LeftHand = Grip(GripZone.SleeveR); b.V.RightHand = Grip(GripZone.SleeveL); b.V.HipLateral = 0.5f; },
                            t => { t.V.PostureBreakY = 0.55f; }),
                      Unwrap(Scene(b => { b.V.LeftHand = Grip(GripZone.SleeveR); b.V.RightHand = Grip(GripZone.SleeveL); },
                            t => { t.V.PostureBreakY = 0.8f; }),
                             Scene(b => { Unlock(b); b.V.LeftHand = Grip(GripZone.SleeveR); b.V.RightHand = Grip(GripZone.SleeveL); b.V.HipLateral = 0.5f; },
                            t => { t.V.PostureBreakY = 0.55f; }))),
                new P(Finish(FinishKind.Triangle, Lock(0f))),
                new P(Finish(FinishKind.Triangle, Lock(1f)), Through(FinishKind.Triangle, Lock, 0f, 1f)),
                new P(Finish(FinishKind.Triangle, LockTight(1f), 2400f), Through(FinishKind.Triangle, LockTight, 0f, 1f)),
            },
            ["cross_collar"] = new[]
            {
                new P(Scene(b => { b.V.LeftHand = Grip(GripZone.CollarL); })),
                new P(Scene(b => { b.V.LeftHand = Grip(GripZone.CollarL); }, t => { t.V.PostureBreakY = 0.8f; })),
                new P(Scene(b => { b.V.LeftHand = Grip(GripZone.CollarL); b.V.RightHand = Reach(GripZone.CollarR); Window(b, Technique.CrossCollar); },
                            t => { t.V.PostureBreakY = 0.85f; })),
                new P(Scene(b => { b.V.LeftHand = Grip(GripZone.CollarL); b.V.RightHand = Grip(GripZone.CollarR); Window(b, Technique.CrossCollar); },
                            t => { t.V.PostureBreakY = 0.95f; })),
                new P(Finish(FinishKind.CrossCollar, Settled)),
            },
            ["omoplata"] = new[]
            {
                new P(Scene(b => { b.V.RightHand = Grip(GripZone.CollarR); b.V.LeftHand = Grip(GripZone.SleeveR); }, t => { t.V.PostureBreakY = 0.7f; })),
                new P(Scene(b => { Unlock(b); b.V.LeftHand = Grip(GripZone.SleeveR); b.V.HipLateral = 0.4f; },
                            t => { t.V.PostureBreakY = 0.6f; t.V.ArmExtractedR = true; }),
                      Unwrap(Scene(b => { b.V.RightHand = Grip(GripZone.CollarR); b.V.LeftHand = Grip(GripZone.SleeveR); }, t => { t.V.PostureBreakY = 0.7f; }),
                             Scene(b => { Unlock(b); b.V.LeftHand = Grip(GripZone.SleeveR); b.V.HipLateral = 0.4f; },
                            t => { t.V.PostureBreakY = 0.6f; t.V.ArmExtractedR = true; }))),
                new P(Finish(FinishKind.Omoplata, Turn(0f)),
                      Unwrap(Scene(b => { Unlock(b); b.V.LeftHand = Grip(GripZone.SleeveR); b.V.HipLateral = 0.4f; },
                                   t => { t.V.PostureBreakY = 0.6f; t.V.ArmExtractedR = true; }),
                             Finish(FinishKind.Omoplata, Turn(0f)))),
                new P(Finish(FinishKind.Omoplata, Turn(0.55f)), Through(FinishKind.Omoplata, Turn, 0f, 0.55f)),
                new P(Finish(FinishKind.Omoplata, Turn(0.85f)), Through(FinishKind.Omoplata, Turn, 0.55f, 0.85f)),
                new P(Finish(FinishKind.Omoplata, Turn(1f)), Through(FinishKind.Omoplata, Turn, 0.85f, 1f)),
            },
            ["rear_naked_choke"] = Walk2((t, c, g) => BJJPose.ComputeBackControlPoses(t, c, g), (0f, 0f), (0.6f, 0f), (1f, 0f), (1f, 1f)),
            ["americana"] = Walk2((t, p, c) => BJJPose.ComputeAmericanaPoses(t, p, c), (0f, 0f), (0.5f, 0f), (1f, 0f), (1f, 1f)),
            ["mount_cross_choke"] = Walk2((t, m, d) => BJJPose.ComputeOpponentMountPoses(t, m, d), (1f, 0f), (1f, 0.4f), (1f, 1f)),
            ["hip_bump"] = new[]
            {
                new P(Scene(null, t => { t.V.WeightForward = -0.6f; })),
                new P(Scene(b => { Unlock(b); Window(b, Technique.HipBump); }, t => { t.V.WeightForward = -0.6f; }),
                      Unwrap(Scene(null, t => { t.V.WeightForward = -0.6f; }),
                             Scene(b => { Unlock(b); Window(b, Technique.HipBump); }, t => { t.V.WeightForward = -0.6f; }))),
                new P(Finish(FinishKind.HipBump, Phase(0f))),
                new P(Finish(FinishKind.HipBump, Phase(1f)), Through(FinishKind.HipBump, Phase, 0f, 1f)),
                new P(t => BJJPose.ComputeMountPoses(t)),
            },
            ["scissor_sweep"] = new[]
            {
                new P(Scene(b => { b.V.LeftHand = Grip(GripZone.CollarL); b.V.RightHand = Grip(GripZone.SleeveL); })),
                new P(Scene(b => { Unlock(b); b.V.LeftHand = Grip(GripZone.CollarL); b.V.RightHand = Grip(GripZone.SleeveL); b.V.HipLateral = 0.6f; b.V.HipAngle = 0.3f; }),
                      Unwrap(Scene(b => { b.V.LeftHand = Grip(GripZone.CollarL); b.V.RightHand = Grip(GripZone.SleeveL); }),
                             Scene(b => { Unlock(b); b.V.LeftHand = Grip(GripZone.CollarL); b.V.RightHand = Grip(GripZone.SleeveL); b.V.HipLateral = 0.6f; b.V.HipAngle = 0.3f; }))),
                // (From here on the tableau is walked by its phase, so the legs are
                // solved round the opponent at every frame instead of blended.)
                new P(Finish(FinishKind.ScissorSweep, Phase(0f)),
                      Unwrap(Scene(b => { Unlock(b); b.V.LeftHand = Grip(GripZone.CollarL); b.V.RightHand = Grip(GripZone.SleeveL); b.V.HipLateral = 0.6f; b.V.HipAngle = 0.3f; }),
                             Finish(FinishKind.ScissorSweep, Phase(0f)))),
                new P(Finish(FinishKind.ScissorSweep, Phase(0.2f)), Through(FinishKind.ScissorSweep, Phase, 0f, 0.2f)),
                new P(Finish(FinishKind.ScissorSweep, Phase(0.7f)), Through(FinishKind.ScissorSweep, Phase, 0.2f, 0.7f)),
                new P(Finish(FinishKind.ScissorSweep, Phase(1f)), Through(FinishKind.ScissorSweep, Phase, 0.7f, 1f)),
            },
            ["side_to_mount"] = Walk2((t, m, d) => BJJPose.ComputeOpponentMountPoses(t, m, d), (0f, 0f), (0.5f, 0f), (1f, 0f)),
            ["side_to_knee_on_belly"] = Walk((t, s) => BJJPose.ComputeKneeOnBellyPoses(t, s), 0f, 0.5f, 1f),
            ["turtle_back_take"] = Walk((t, s) => BJJPose.ComputeTurtlePoses(t, s), 0f, 0.5f, 1f),
            ["half_guard_recovery"] = Walk((t, s) => BJJPose.ComputeHalfGuardPoses(t, s), 0f, 0.35f, 0.65f, 1f),
            ["armbar"] = Walk((t, s) => BJJPose.ComputeArmbarPoses(t, s), 0f, 0.3f, 0.65f, 1f),
            ["single_x_ankle_lock"] = Walk((t, s) => BJJPose.ComputeSingleXPoses(t, 0f, s), 0f, 0.5f, 1f),
            ["saddle_ankle_lock"] = Walk((t, s) => BJJPose.ComputeSaddlePoses(t, 0f, s), 0f, 0.5f, 1f),
            ["x_guard_sweep"] = Walk((t, s) => BJJPose.ComputeXGuardPoses(t, s), 0f, 0.35f, 0.7f, 1f),
            ["single_x_sweep"] = Walk((t, s) => BJJPose.ComputeSingleXPoses(t, s, 0f), 0f, 0.4f, 0.75f, 1f),
            ["berimbolo"] = Walk((t, s) => BJJPose.ComputeBerimboloPoses(t, s), 0f, 0.3f, 0.6f, 0.85f, 1f),
            ["spider_sweep"] = Walk((t, s) => BJJPose.ComputeSpiderGuardPoses(t, s), 0f, 0.3f, 0.65f, 1f),
            ["spider_triangle"] = Walk((t, s) => BJJPose.ComputeSpiderGuardPoses(t, 0f, s), 0f, 0.35f, 0.7f, 1f),
            ["spider_pass"] = Walk((t, s) => BJJPose.ComputeSpiderGuardPoses(t, 0f, 0f, s), 0f, 0.25f, 0.5f, 0.75f, 1f),
            ["lasso_sweep"] = Walk((t, s) => BJJPose.ComputeLassoGuardPoses(t, s), 0f, 0.3f, 0.65f, 1f),
            ["lasso_omoplata"] = Walk((t, s) => BJJPose.ComputeLassoGuardPoses(t, 0f, s), 0f, 0.4f, 0.7f, 0.88f, 1f),
            ["lasso_pass"] = Walk((t, s) => BJJPose.ComputeLassoGuardPoses(t, 0f, 0f, s), 0f, 0.25f, 0.5f, 0.75f, 1f),
            ["dlr_sweep"] = Walk((t, s) => BJJPose.ComputeDlrGuardPoses(t, s), 0f, 0.35f, 0.7f, 1f),
            ["dlr_pass"] = Walk((t, s) => BJJPose.ComputeDlrGuardPoses(t, 0f, s), 0f, 0.25f, 0.5f, 0.75f, 1f),
            ["butterfly_sweep"] = Walk((t, s) => BJJPose.ComputeButterflyGuardPoses(t, s), 0f, 0.3f, 0.65f, 1f),
            ["collar_sleeve_triangle"] = Walk((t, s) => BJJPose.ComputeCollarSleeveGuardPoses(t, s), 0f, 0.45f, 0.75f, 1f),
            ["rdlr_sweep"] = Walk((t, s) => BJJPose.ComputeReverseDlrGuardPoses(t, s), 0f, 0.35f, 0.7f, 1f),
            ["upa"] = Walk((t, s) => BJJPose.ComputeUpaPoses(t, s), 0f, 0.3f, 0.52f, 0.75f, 1f),
            ["guard_pass"] = new[]
            {
                new P(Scene(b => { b.V.LeftHand = Grip(GripZone.SleeveR); b.V.RightHand = Grip(GripZone.SleeveL); },
                            t => { t.V.CounterWindowOpen = true; t.V.LeftHand = Post(BaseZone.Hip); t.V.RightHand = Post(BaseZone.Hip); })),
                new P(Scene(b => { Unlock(b); b.V.LeftHand = Grip(GripZone.SleeveR); b.V.RightHand = Grip(GripZone.SleeveL); },
                            t => { t.V.LeftHand = Post(BaseZone.Hip); t.V.RightHand = Post(BaseZone.Hip); t.V.WeightForward = -0.4f; }),
                      Unwrap(Scene(b => { b.V.LeftHand = Grip(GripZone.SleeveR); b.V.RightHand = Grip(GripZone.SleeveL); },
                            t => { t.V.CounterWindowOpen = true; t.V.LeftHand = Post(BaseZone.Hip); t.V.RightHand = Post(BaseZone.Hip); }),
                             Scene(b => { Unlock(b); b.V.LeftHand = Grip(GripZone.SleeveR); b.V.RightHand = Grip(GripZone.SleeveL); },
                            t => { t.V.LeftHand = Post(BaseZone.Hip); t.V.RightHand = Post(BaseZone.Hip); t.V.WeightForward = -0.4f; }))),
                new P(Scene(b => { Unlock(b); b.V.LeftHand = Grip(GripZone.SleeveR); b.V.RightHand = Reach(GripZone.CollarL); },
                            t => { t.V.HasPass = true; t.V.PassElapsedMs = 800f; t.V.WeightForward = 0.6f; t.V.WeightLateral = -0.6f; }),
                      // The legs are thrown aside first; only then does the weight come forward and across.
                      // (The side is committed from the start, so the throw never changes direction.)
                      Settle((u, tMs) =>
                             {
                                 float late = Smooth(Mathf.Max(0f, (u - 0.3f) / 0.7f));
                                 return Scene(b => { Unlock(b); },
                                              t => { t.V.HasPass = true; t.V.PassElapsedMs = 800f * u; t.V.WeightForward = -0.4f + 1.0f * late; t.V.WeightLateral = -0.02f - 0.58f * late; })(tMs);
                             },
                             Scene(b => { Unlock(b); b.V.LeftHand = Grip(GripZone.SleeveR); b.V.RightHand = Reach(GripZone.CollarL); },
                                   t => { t.V.HasPass = true; t.V.PassElapsedMs = 800f; t.V.WeightForward = 0.6f; t.V.WeightLateral = -0.6f; }))),
                new P(Finish(FinishKind.Pass, Phase(0.5f)), Through(FinishKind.Pass, Phase, 0f, 0.5f)),
                new P(Finish(FinishKind.Pass, Phase(1f)), Through(FinishKind.Pass, Phase, 0.5f, 1f)),
            },
        };

        // ---- The sequences: generated text/timing + the poses above ----------

        public static readonly TechniqueSequence[] All = Build();

        static TechniqueSequence[] Build()
        {
            var list = new List<TechniqueSequence>();
            foreach (var d in BJJSequenceData.All)
            {
                if (!PoseTable.TryGetValue(d.Id, out P[] poses))
                    throw new InvalidOperationException($"BJJSequences: no poses for sequence '{d.Id}' — port it from sequences.ts");
                if (poses.Length != d.Steps.Length)
                    throw new InvalidOperationException($"BJJSequences: '{d.Id}' has {d.Steps.Length} steps in sequences.ts but {poses.Length} here");
                var steps = new SequenceStep[poses.Length];
                for (int i = 0; i < poses.Length; i++)
                {
                    if (d.Steps[i].HasVia != (poses[i].Via != null))
                        throw new InvalidOperationException($"BJJSequences: '{d.Id}' step {i + 1} disagrees with sequences.ts about having a solved path");
                    steps[i] = new SequenceStep
                    {
                        Caption = d.Steps[i].Caption, MoveMs = d.Steps[i].MoveMs, HoldMs = d.Steps[i].HoldMs,
                        Poses = poses[i].Poses, Via = poses[i].Via,
                    };
                }
                list.Add(new TechniqueSequence { Id = d.Id, Label = d.Label, Role = d.Role, Kind = d.Kind, From = d.From, Steps = steps });
            }
            return list.ToArray();
        }

        public static TechniqueSequence ById(string id)
        {
            foreach (var s in All) if (s.Id == id) return s;
            return All[0];
        }

        // ---- Playback ---------------------------------------------------------

        static float Smooth(float u) => u * u * (3f - 2f * u);

        // Blending joint angles between two very different key poses can swing a
        // knee or foot through the mat mid-way; lift the hips by the overshoot.
        const float MatClearance = 0.04f;
        static BodyPose ClearOfMat(BodyPose pose, RigPlacement place)
        {
            float low = BJJPose.LowestJointY(pose, place);
            if (low < MatClearance) pose.PelvisY += MatClearance - low;
            return pose;
        }

        static ScenePoses Blend(ScenePoses from, ScenePoses to, float w) => new ScenePoses
        {
            Bottom = ClearOfMat(BJJPose.LerpBodyPose(from.Bottom, to.Bottom, w), BJJPose.BottomPlacement),
            Top = ClearOfMat(BJJPose.LerpBodyPose(from.Top, to.Top, w), BJJPose.TopPlacement),
        };

        // Poses at tMs into the sequence (clamped to its last step, which keeps
        // breathing). clockMs drives the poses' own idle motion.
        public static SequenceSample Sample(TechniqueSequence seq, float tMs, float clockMs)
        {
            float start = 0f;
            for (int i = 0; i < seq.Steps.Length; i++)
            {
                SequenceStep s = seq.Steps[i];
                float end = start + s.MoveMs + s.HoldMs;
                if (tMs < end || i == seq.Steps.Length - 1)
                {
                    float into = tMs - start;
                    ScenePoses target = s.Poses(clockMs);
                    if (i == 0 || into >= s.MoveMs) return new SequenceSample { Poses = target, StepIndex = i, Moving = false };
                    ScenePoses from = seq.Steps[i - 1].Poses(clockMs);
                    float raw = Mathf.Max(0f, into / s.MoveMs);
                    if (s.Via != null)
                    {
                        // Follow the solved path; ease out of the previous pose
                        // over the first third so a small mismatch never pops.
                        ScenePoses along = s.Via(Smooth(raw), clockMs);
                        float w = Smooth(Mathf.Min(1f, raw / 0.34f));
                        return new SequenceSample { Poses = w >= 1f ? along : Blend(from, along, w), StepIndex = i, Moving = true };
                    }
                    return new SequenceSample { Poses = Blend(from, target, Smooth(raw)), StepIndex = i, Moving = true };
                }
                start = end;
            }
            return new SequenceSample { Poses = seq.Steps[0].Poses(clockMs), StepIndex = 0, Moving = false };
        }

        // When step `index` has finished moving in — where a click on it seeks.
        public static float StepStartMs(TechniqueSequence seq, int index)
        {
            float t = 0f;
            for (int i = 0; i < index; i++) t += seq.Steps[i].MoveMs + seq.Steps[i].HoldMs;
            return t + (index == 0 ? 0f : seq.Steps[index].MoveMs);
        }
    }
}
