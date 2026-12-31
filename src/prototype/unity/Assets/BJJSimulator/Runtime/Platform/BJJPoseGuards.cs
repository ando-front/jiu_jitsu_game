// Ported from src/prototype/web/src/scene/pose.ts ("Keyed stages"): armbar,
// X-guard sweep, single-leg X (sweep / straight ankle lock) and berimbolo.
// The web file is the reference; change values there first.

using UnityEngine;

namespace BJJSimulator.Platform
{
    public static partial class BJJPose
    {
        // A value at stage `a` from one value per stop, eased between neighbours.
        static float Keyed(float a, float[] stops, params float[] vals)
        {
            if (a <= stops[0]) return vals[0];
            for (int i = 1; i < stops.Length; i++)
                if (a <= stops[i]) return Lerp(vals[i - 1], vals[i], Smooth((a - stops[i - 1]) / (stops[i] - stops[i - 1])));
            return vals[vals.Length - 1];
        }

        static Vector3 Keyed3(float a, float[] stops, params Vector3[] vals)
        {
            if (a <= stops[0]) return vals[0];
            for (int i = 1; i < stops.Length; i++)
                if (a <= stops[i]) return V3Lerp(vals[i - 1], vals[i], Smooth((a - stops[i - 1]) / (stops[i] - stops[i - 1])));
            return vals[vals.Length - 1];
        }

        static readonly float[] ArmbarStops = { 0f, 0.3f, 0.65f, 1f };
        static readonly float[] XGuardStops = { 0f, 0.35f, 0.7f, 1f };
        static readonly float[] SingleXStops = { 0f, 0.4f, 0.75f, 1f };
        static readonly float[] BerimboloStops = { 0f, 0.3f, 0.6f, 0.85f, 1f };

        // Armbar from closed guard, on the opponent's right arm (rig R, world +x).
        // 0.65 = both shins across the front of their trunk, pushing them back;
        // 1 = the opponent flat on their back, the attacker square to them at
        // the trapped shoulder, both legs over the chest and the belly, the arm
        // drawn up between the thighs along the attacker's body.
        public static ScenePoses ComputeArmbarPoses(float tMs, float bar = 0f)
        {
            float a = Clamp01(bar);
            float[] K = ArmbarStops;
            RigPlacement B = BottomPlacement, T = TopPlacement;
            BodyPose w = NeutralDraft(BreathOscillator(tMs, 0.5f), KneelLeg(0.44f));
            BodyPose u = NeutralDraft(BreathOscillator(tMs, 0.45f, Mathf.PI * 0.6f), KneelLeg(0.44f));
            float fall = Smooth((a - 0.65f) / 0.35f);
            float fallArc = Mathf.Sin(Mathf.PI * Clamp01((a - 0.65f) / 0.35f));

            float uz = Keyed(a, K, -0.35f, -0.35f, -0.35f, 0.05f);
            u.PelvisY = Keyed(a, K, 0.43f, 0.43f, 0.43f, 0.14f) + 0.04f * fallArc;
            u.PelvisZ = TopZ(uz + 0.20f * fallArc);
            u.PelvisPitch = Keyed(a, K, 0.05f, 0.15f, 0.10f, -Mathf.PI / 2f) - 0.03f * fallArc;
            u.TorsoPitch = Keyed(a, K, 0.50f, 0.70f, 0.45f, 0.0f);
            // On the back, turning about the spine draws the trapped shoulder up
            // off the mat onto the attacker's hips.
            u.TorsoYaw = Keyed(a, K, 0f, -0.10f, -0.12f, -0.24f);
            u.HeadPitch = Keyed(a, K, 0.35f, 0.35f, 0.2f, 0.1f);
            KneelUnder(ref u, 0.02f);
            if (fall > 0f)
            {
                // Knees up, soles on the mat in front of the hips.
                LegPose kneelL = u.LegL, kneelR = u.LegR;
                u.LegL = LerpLeg(kneelL, LegReach(u, T, 'L', V(-0.17f, 0.06f, uz + 0.52f), V(-0.22f, 1.0f, uz + 0.30f)), fall);
                u.LegR = LerpLeg(kneelR, LegReach(u, T, 'R', V(0.17f, 0.06f, uz + 0.52f), V(0.22f, 1.0f, uz + 0.30f)), fall);
            }
            LiftClear(ref u, T);

            w.PelvisX = Keyed(a, K, 0f, 0.04f, 0.12f, 0.44f) - 0.20f * fallArc;
            w.PelvisY = Keyed(a, K, 0.32f, 0.30f, 0.30f, 0.13f);
            w.PelvisZ = Keyed(a, K, 0f, 0.0f, -0.03f, -0.49f) - 0.03f * fallArc;
            w.PelvisPitch = -Mathf.PI / 2f + Keyed(a, K, SupineLockedPitch, -0.25f, -0.20f, -0.02f);
            w.PelvisRoll = Keyed(a, K, 0f, 0.45f, 1.25f, Mathf.PI / 2f) + 0.155f * fallArc;
            w.TorsoPitch = Keyed(a, K, 0.25f, 0.20f, 0.12f, 0.05f);
            w.HeadPitch = 0.4f;

            BodyFrames uf = ComputeBodyFrames(u, T);
            Vector3 behindP = V(0.05f, uf.PelvisPos.y + 0.05f, uf.PelvisPos.z - 0.12f);
            Vector3 behindN = V(-0.05f, uf.PelvisPos.y + 0.05f, uf.PelvisPos.z - 0.12f);
            // Head-side leg (rig L): locked → foot on the hip → shin across the
            // upper chest. Other leg: locked → knee on the flank → shin across
            // the belly. Both stay on the front of the trunk from 0.65 on.
            w.LegL = LegReach(w, B, 'L',
                Keyed3(a, K, behindP, uf.PelvisPos + V(0.17f, 0.02f, 0.10f), ArmbarFront(uf, -0.24f, 0.40f, 0.17f), ArmbarFront(uf, -0.25f, 0.40f, 0.07f)) + uf.TorsoRot.MulV(V(0.06f * fallArc, 0f, -0.20f * fallArc)),
                Keyed3(a, K, V(0.42f, 0.57f, -0.175f), V(0.50f, 0.60f, -0.05f), ArmbarFront(uf, 0.10f, 0.40f, 0.60f), ArmbarFront(uf, 0.05f, 0.42f, 0.60f)),
                Keyed(a, K, 0.55f, 0.2f, 0.3f, 0.5f));
            w.LegR = LegReach(w, B, 'R',
                Keyed3(a, K, behindN, uf.PelvisPos + V(-0.22f, 0.10f, -0.04f), ArmbarFront(uf, -0.24f, 0.10f, 0.17f), ArmbarFront(uf, -0.25f, 0.12f, 0.07f)) + uf.TorsoRot.MulV(V(0.20f * fallArc, 0f, 0.145f * fallArc)),
                Keyed3(a, K, V(-0.42f, 0.57f, -0.175f), V(-0.40f, 0.70f, -0.15f), ArmbarFront(uf, 0.10f, 0.10f, 0.60f), ArmbarFront(uf, 0.05f, 0.10f, 0.60f)),
                Keyed(a, K, 0.55f, 0.4f, 0.5f, 0.5f));
            LiftClear(ref w, B);

            BodyFrames wf = ComputeBodyFrames(w, B);
            Vector3 chestW = wf.TorsoPos + wf.TorsoRot.MulV(V(0f, Lerp(0.26f, 0.24f, fall), Lerp(0.13f, 0.19f, fall)));
            Vector3 wrist = V3Lerp(wf.TorsoPos + wf.TorsoRot.MulV(V(-0.06f, 0.30f, 0.16f)), chestW, Smooth(a / 0.65f));
            u.ArmR = ArmReach(u, T, 'R', wrist, 0.1f, 0.5f);
            u.ArmL = ArmReach(u, T, 'L', Keyed3(a, K, wf.PelvisPos + V(-0.26f, 0.12f, -0.03f), V(-0.30f, 0.04f, 0.10f), V(-0.32f, 0.04f, 0.12f), V(-0.50f, 0.06f, uz - 0.07f)), 0.1f, 0.3f);
            BodyFrames uf2 = ComputeBodyFrames(u, T);
            w.ArmL = ArmReach(w, B, 'L', uf2.HandR + V(0.0f, 0.0f, -0.03f), 0.25f, 0.95f);
            w.ArmR = ArmReach(w, B, 'R', uf2.HandR + V(0.0f, 0.02f, 0.04f), 0.25f, 0.95f);
            return new ScenePoses { Bottom = w, Top = u };
        }

        static Vector3 ArmbarFront(BodyFrames uf, float x, float y, float z) => uf.TorsoPos + uf.TorsoRot.MulV(V(x, y, z));

        // X-guard sweep: the opponent's −x leg on the shoulder, both feet
        // crossed on the far (+x) thigh.
        public static ScenePoses ComputeXGuardPoses(float tMs, float sweep = 0f, float pass = 0f)
        {
            if (pass > 0f) return GuardPass(pass, ComputeXGuardPoses(tMs), XGuardPass, p => ComputeDlrGuardPoses(tMs, 0f, p));
            float a = Clamp01(sweep);
            float[] K = XGuardStops;
            RigPlacement B = BottomPlacement, T = TopPlacement;
            BodyPose w = NeutralDraft(BreathOscillator(tMs, 0.5f), KneelLeg(0.44f));
            BodyPose u = NeutralDraft(BreathOscillator(tMs, 0.45f, Mathf.PI * 0.6f), KneelLeg(0.44f));

            u.PelvisX = Keyed(a, K, 0.02f, 0.12f, 0.45f, 0.58f);
            u.PelvisY = Keyed(a, K, 0.80f, 0.76f, 0.26f, 0.16f);
            float uz = Keyed(a, K, -0.20f, -0.30f, -0.50f, -0.55f);
            u.PelvisZ = TopZ(uz);
            u.PelvisPitch = Keyed(a, K, 0.10f, 0.0f, -0.85f, -1.30f);
            u.PelvisRoll = Keyed(a, K, 0f, -0.15f, -0.30f, -0.20f);
            u.TorsoPitch = Keyed(a, K, 0.40f, 0.45f, 0.35f, 0.20f);
            u.HeadPitch = 0.3f;
            Vector3 heldAnkle = Keyed3(a, K, V(-0.34f, 0.10f, 0.16f), V(-0.34f, 0.12f, 0.14f), V(-0.30f, 0.42f, 0.04f), V(-0.02f, 0.50f, -0.22f));
            u.LegL = LegReach(u, T, 'L', heldAnkle, V(-0.5f, 0.6f, uz + 0.5f), 0f);
            Vector3 farFoot = Keyed3(a, K, V(0.34f, 0.07f, -0.24f), V(0.62f, 0.28f, -0.50f), V(1.02f, 0.10f, -0.88f), V(1.16f, 0.08f, -0.98f));
            u.LegR = LegReach(u, T, 'R', farFoot, V(farFoot.x * 1.1f, 0.75f, uz + 0.4f), 0f);
            LiftClear(ref u, T);
            BodyFrames uf = ComputeBodyFrames(u, T);

            w.PelvisX = Keyed(a, K, 0.06f, 0.06f, -0.06f, 0.22f);
            // Sitting → combat base goes through a lift off the posted hand.
            float riseX = Mathf.Sin(Mathf.PI * Clamp01((a - 0.7f) / 0.3f));
            w.PelvisY = Keyed(a, K, 0.19f, 0.24f, 0.22f, 0.42f) + riseX * 0.06f;
            w.PelvisZ = Keyed(a, K, -0.105f, -0.125f, -0.08f, -0.28f);
            w.PelvisPitch = Keyed(a, K, -Mathf.PI / 2f - 0.20f, -Mathf.PI / 2f - 0.30f, -0.55f, 0.10f);
            w.PelvisRoll = Keyed(a, K, -0.25f, -0.25f, -0.10f, 0f);
            w.TorsoPitch = Keyed(a, K, 0.30f, 0.22f, 0.45f, 0.35f);
            w.HeadPitch = 0.35f;
            Vector3 behindKnee = uf.KneeR + V(-0.03f, -0.08f, 0.03f);
            Vector3 hipCrease = uf.PelvisPos + uf.PelvisRot.MulV(V(0.22f, -0.06f, 0.10f));
            w.LegL = LegReach(w, B, 'L',
                Keyed3(a, K, behindKnee, behindKnee, V(0.30f, 0.05f, -0.30f), V(0.42f, 0.04f, 0.02f)),
                Keyed3(a, K, V(0.6f, 0.5f, 0.1f), V(0.6f, 0.5f, 0.0f), V(0.45f, 0.6f, 0.0f), V(0.42f, 0.0f, -0.45f)),
                Keyed(a, K, 0.9f, 0.9f, 0f, 0.6f));
            w.LegR = LegReach(w, B, 'R',
                Keyed3(a, K, hipCrease, hipCrease, V(-0.34f, 0.05f, 0.20f), V(0.10f, 0.05f, -0.58f)),
                Keyed3(a, K, V(-0.2f, 0.9f, 0.2f), V(-0.2f, 0.9f, 0.0f), V(-0.6f, 0.3f, 0.3f), V(0.08f, 0.7f, -0.6f)),
                Keyed(a, K, 0.2f, -0.2f, 0.3f, 0f));
            LiftClear(ref w, B);

            w.ArmR = ArmReach(w, B, 'R', heldAnkle + V(0.05f, 0.08f, -0.04f), 0.2f, 0.95f);
            w.ArmL = ArmReach(w, B, 'L',
                // The hand stays on the mat until the knee is under the hips.
                a <= 0.7f
                    ? Keyed3(a, K, uf.KneeR + V(-0.06f, 0.04f, 0.06f), uf.KneeR + V(-0.06f, 0.04f, 0.06f), V(0.40f, 0.04f, 0.22f), V(0.40f, 0.04f, 0.22f))
                    : V3Lerp(V(0.40f, 0.04f, 0.22f), uf.KneeR + V(-0.04f, 0.06f, 0.04f), Smooth((a - 0.88f) / 0.12f)),
                0.2f, Keyed(a, K, 0.9f, 0.9f, 0.1f, 0.8f));
            BodyFrames wf = ComputeBodyFrames(w, B);
            u.ArmL = ArmReach(u, T, 'L', Keyed3(a, K, wf.KneeR + V(0f, 0.05f, 0f), wf.KneeR + V(0f, 0.08f, 0f), V(0.10f, 0.04f, uz - 0.40f), V(0.22f, 0.04f, uz - 0.45f)), 0.1f, 0.3f);
            u.ArmR = ArmReach(u, T, 'R', Keyed3(a, K, wf.KneeL + V(0f, 0.05f, 0f), V(0.55f, 0.60f, uz + 0.30f), V(0.80f, 0.04f, uz - 0.35f), V(0.95f, 0.04f, uz - 0.30f)), 0.1f, 0.3f);
            return new ScenePoses { Bottom = w, Top = u };
        }

        // Single-leg X on the opponent's +x leg. `outStage` walks the sweep;
        // `lockStage` instead falls back for the straight ankle lock.
        public static ScenePoses ComputeSingleXPoses(float tMs, float outStage = 0f, float lockStage = 0f, float pass = 0f)
        {
            if (pass > 0f) return GuardPass(pass, ComputeSingleXPoses(tMs), SingleXPass, p => ComputeDlrGuardPoses(tMs, 0f, p));
            float a = Clamp01(outStage);
            float k = Smooth(Clamp01(lockStage));
            float[] K = SingleXStops;
            RigPlacement B = BottomPlacement, T = TopPlacement;
            BodyPose w = NeutralDraft(BreathOscillator(tMs, 0.5f), KneelLeg(0.44f));
            BodyPose u = NeutralDraft(BreathOscillator(tMs, 0.45f, Mathf.PI * 0.6f), KneelLeg(0.44f));

            u.PelvisX = Keyed(a, K, 0.12f, 0.12f, 0.14f, 0.14f) + k * 0.02f;
            u.PelvisY = Lerp(Keyed(a, K, 0.76f, 0.56f, 0.17f, 0.16f), 0.17f, k);
            float uz = Lerp(Keyed(a, K, -0.20f, -0.52f, -0.84f, -0.90f), -0.80f, k);
            u.PelvisZ = TopZ(uz);
            u.PelvisPitch = Lerp(Keyed(a, K, 0.12f, -0.25f, -0.80f, -1.05f), -1.20f, k);
            u.TorsoPitch = Lerp(Keyed(a, K, 0.40f, 0.45f, 0.40f, 0.30f), 0.25f, k);
            u.HeadPitch = 0.3f;
            Vector3 trapped = V3Lerp(Keyed3(a, K, V(0.22f, 0.07f, 0.10f), V(0.22f, 0.14f, 0.02f), V(0.22f, 0.20f, -0.22f), V(0.26f, 0.30f, -0.42f)), V(0.24f, 0.30f, -0.10f), k);
            u.LegR = LegReach(u, T, 'R', trapped, V(0.45f, 0.8f, uz + 0.5f), 0f);
            Vector3 freeFoot = V3Lerp(Keyed3(a, K, V(-0.26f, 0.07f, -0.30f), V(-0.30f, 0.07f, -0.66f), V(-0.34f, 0.08f, -0.26f), V(-0.36f, 0.08f, -0.24f)), V(-0.34f, 0.08f, -0.16f), k);
            u.LegL = LegReach(u, T, 'L', freeFoot, V(-0.40f, 0.7f, uz + 0.5f), 0f);
            LiftClear(ref u, T);
            BodyFrames uf = ComputeBodyFrames(u, T);

            w.PelvisX = Keyed(a, K, 0.04f, 0.04f, 0.06f, 0.10f) + k * 0.04f;
            float riseS = Mathf.Sin(Mathf.PI * Clamp01((a - 0.75f) / 0.25f));
            w.PelvisY = Lerp(Keyed(a, K, 0.18f, 0.30f, 0.20f, 0.42f) + riseS * 0.06f, 0.30f, k);
            w.PelvisZ = Lerp(Keyed(a, K, -0.12f, -0.20f, -0.30f, -0.52f), -0.14f, k);
            w.PelvisPitch = Lerp(Keyed(a, K, -Mathf.PI / 2f - 0.15f, -Mathf.PI / 2f - 0.40f, -0.50f, 0.12f), -Mathf.PI / 2f - 0.45f, k);
            w.PelvisYaw = k * 0.35f;
            w.TorsoPitch = Lerp(Keyed(a, K, 0.30f, 0.15f, 0.40f, 0.35f), -0.15f, k);
            w.HeadPitch = Lerp(0.35f, -0.1f, k);
            Vector3 hipFront = uf.PelvisPos + uf.PelvisRot.MulV(V(0.15f, -0.08f, 0.10f));
            Vector3 insideKnee = uf.KneeR + V(-0.07f, 0.0f, -0.06f);
            w.LegL = LegReach(w, B, 'L',
                Keyed3(a, K, hipFront, hipFront, hipFront + V(0.10f, -0.05f, 0.10f), V(0.26f, 0.04f, -0.20f)),
                Keyed3(a, K, V(0.70f, 0.45f, 0.0f), V(0.70f, 0.50f, -0.2f), V(0.70f, 0.40f, -0.2f), V(0.26f, 0.0f, -0.95f)),
                Keyed(a, K, 0.2f, -0.2f, 0.2f, 0.6f));
            w.LegR = LegReach(w, B, 'R',
                Keyed3(a, K, insideKnee, insideKnee, V(-0.22f, 0.05f, -0.02f), V(-0.10f, 0.05f, -0.82f)),
                Keyed3(a, K, V(-0.35f, 0.5f, 0.1f), V(-0.35f, 0.5f, -0.1f), V(-0.50f, 0.4f, 0.2f), V(-0.12f, 0.7f, -0.85f)),
                Keyed(a, K, 0.9f, 0.9f, 0.2f, 0f));
            LiftClear(ref w, B);

            BodyFrames wf = ComputeBodyFrames(w, B);
            w.ArmL = ArmReach(w, B, 'L', trapped + V(0.04f, 0.05f, 0.02f), 0.25f, 0.95f);
            w.ArmR = ArmReach(w, B, 'R',
                V3Lerp(a <= 0.75f
                        ? Keyed3(a, K, uf.KneeR + V(-0.05f, 0.06f, 0.08f), uf.KneeR + V(-0.05f, 0.06f, 0.08f), V(-0.36f, 0.04f, 0.10f), V(-0.36f, 0.04f, 0.10f))
                        : V3Lerp(V(-0.36f, 0.04f, 0.10f), uf.KneeR + V(-0.05f, 0.08f, 0.05f), Smooth((a - 0.9f) / 0.1f)),
                    trapped + V(-0.02f, 0.08f, 0.04f), k),
                0.2f, 0.85f);
            u.ArmL = ArmReach(u, T, 'L', V3Lerp(Keyed3(a, K, wf.KneeR + V(0f, 0.06f, 0f), V(-0.30f, 0.50f, uz + 0.35f), V(-0.32f, 0.04f, uz - 0.32f), V(-0.34f, 0.04f, uz - 0.30f)), V(-0.32f, 0.04f, uz - 0.30f), k), 0.1f, 0.3f);
            u.ArmR = ArmReach(u, T, 'R', V3Lerp(Keyed3(a, K, wf.KneeL + V(0f, 0.06f, 0f), V(0.40f, 0.50f, uz + 0.35f), V(0.42f, 0.04f, uz - 0.32f), V(0.44f, 0.04f, uz - 0.30f)), wf.KneeL + V(0f, 0.10f, 0f), k), 0.1f, 0.3f);
            return new ScenePoses { Bottom = w, Top = u };
        }

        // Saddle (inside sankaku / cross ashi): the opponent sat down, their +x leg pulled
        // across the attacker's body to the far hip; the attacker on the back beside that
        // hip, both legs triangled round the thigh. `lockStage` = straight ankle lock (hips
        // through, back arched); `outStage` = coming up on top (the single-leg X finish).
        public static ScenePoses ComputeSaddlePoses(float tMs, float outStage = 0f, float lockStage = 0f, float pass = 0f)
        {
            if (pass > 0f) return GuardPass(pass, ComputeSaddlePoses(tMs), SingleXPass, p => ComputeDlrGuardPoses(tMs, 0f, p));
            float k = Smooth(Clamp01(lockStage));
            RigPlacement B = BottomPlacement, T = TopPlacement;
            BodyPose w = NeutralDraft(BreathOscillator(tMs, 0.5f), KneelLeg(0.44f));
            BodyPose u = NeutralDraft(BreathOscillator(tMs, 0.45f, Mathf.PI * 0.6f), KneelLeg(0.44f));

            // Opponent: on the seat, leaning back on both hands, the free foot planted.
            float uz = -0.62f;
            u.PelvisX = 0.10f; u.PelvisY = 0.17f; u.PelvisZ = TopZ(uz);
            u.PelvisPitch = -0.45f - 0.15f * k; u.TorsoPitch = 0.30f; u.HeadPitch = 0.35f;
            Vector3 trapped = V(-0.12f, 0.30f + 0.04f * k, 0.06f);
            u.LegR = LegReach(u, T, 'R', trapped, V(0.20f, 0.90f, -0.20f), 0.3f);
            u.LegL = LegReach(u, T, 'L', V(-0.36f, 0.07f, -0.22f), V(-0.45f, 0.80f, -0.30f), 0f);
            LiftClear(ref u, T);
            u.ArmL = ArmReach(u, T, 'L', V(-0.26f, 0.03f, uz - 0.34f), 0.1f, 0.2f);
            u.ArmR = ArmReach(u, T, 'R', V(0.40f, 0.03f, uz - 0.32f), 0.1f, 0.2f);
            BodyFrames uf = ComputeBodyFrames(u, T);

            // Attacker: hips tight to the trapped hip, turned a little toward the leg.
            w.PelvisX = 0.30f; w.PelvisY = 0.17f + 0.05f * k; w.PelvisZ = -0.20f - 0.04f * k;
            w.PelvisPitch = -Mathf.PI / 2f - 0.20f - 0.20f * k;
            w.PelvisRoll = -0.325f;
            w.TorsoPitch = 0.30f - 0.40f * k; w.HeadPitch = 0.35f - 0.35f * k;
            // The outside (+x) leg goes over the top of the thigh at the hip; the inside
            // leg comes up between the legs and its foot locks under that knee: the triangle.
            Vector3 hipTop = uf.PelvisPos + uf.PelvisRot.MulV(V(0.10f, 0.20f, 0.115f));
            w.LegL = LegReach(w, B, 'L', hipTop, V(0.60f, 0.55f, -0.35f), 0.4f);
            BodyFrames wl = ComputeBodyFrames(w, B);
            w.LegR = LegReach(w, B, 'R', wl.KneeL + V(0.055f, -0.12f, -0.04f), V(-0.10f, 0.45f, -0.50f), 0.8f);
            LiftClear(ref w, B);
            // Both arms hold the foot to the chest on the far side.
            w.ArmR = ArmReach(w, B, 'R', trapped + V(-0.03f, 0.04f, 0.02f), 0.25f, 0.95f);
            w.ArmL = ArmReach(w, B, 'L', trapped + V(0.08f, 0.02f, -0.06f), 0.25f, 0.95f);

            ScenePoses mine = new ScenePoses { Bottom = w, Top = u };
            float o = Clamp01(outStage);
            if (o <= 0f) return mine;
            ScenePoses up = ComputeSingleXPoses(tMs, Mathf.Lerp(0.6f, 1f, o));
            float wgt = Smooth(o / 0.6f);
            return new ScenePoses { Bottom = LerpBodyPose(w, up.Bottom, wgt), Top = LerpBodyPose(u, up.Top, wgt) };
        }

        // Imanari roll: a rolling entry from standing onto the opponent's lead (+x) leg.
        // 0 = standing just outside the lead foot, out of grip range; 0.18 = angle step
        // outside that foot and level change, the same-side (+x) arm going underhand behind
        // that knee, where it stays; 0.38 = the other hand posted on the mat, the hooking
        // arm's shoulder tucked outside the foot (the roll goes round the outside of the
        // leg, over that shoulder), hips driving up and
        // over (0.48: the legs still trail behind); 0.58 = inverted on the shoulder beside
        // the leg, back to the opponent, the legs coming over the top; 0.80 = landing on the back under the knee, the outside leg across
        // the hip and the inside leg behind the knee; 1 = the saddle the game goes on
        // from (ComputeSaddlePoses): the opponent has sat down. The pelvis pitch runs a full forward roll, written
        // from −2π so that it ends on the supine angle without a wrap: start it with a snap.
        // `gap` is the distance the roll starts from (the opponent stays at z = −0.25).
        // `miss` = the opponent got the hips back: they step away and nothing is caught.
        static readonly float[] ImanariStops = { 0f, 0.18f, 0.38f, 0.48f, 0.58f, 0.80f, 1f };
        public static ScenePoses ComputeImanariRollPoses(float tMs, float roll = 0f, float gap = 1.30f, float miss = 0f)
        {
            float a = Clamp01(roll);
            float m = Clamp01(miss);
            float[] K = ImanariStops;
            float far = Mathf.Clamp(gap, 0.9f, 1.6f) - 1.30f;
            Vector3 dz = V(0f, 0f, far * Keyed(a, K, 1f, 0.7f, 0.35f, 0.175f, 0f, 0f, 0f));
            RigPlacement B = BottomPlacement, T = TopPlacement;
            ScenePoses end = ComputeSaddlePoses(tMs);
            BodyPose w = NeutralDraft(BreathOscillator(tMs, 0.5f), KneelLeg(0.44f));
            BodyPose u = NeutralDraft(BreathOscillator(tMs, 0.45f, Mathf.PI * 0.6f), KneelLeg(0.44f));

            // Opponent: standing with the +x foot forward. Once the legs are on (0.5 →),
            // the knee is bent in and the hands come down: the single-leg X picture.
            float uz = -0.25f - 0.40f * m;
            Vector3 trapped = V(0.22f, 0.07f, 0.10f - 0.40f * m);
            u.PelvisX = 0.10f; u.PelvisY = 0.86f; u.PelvisZ = TopZ(uz);
            u.PelvisPitch = 0.05f; u.TorsoPitch = Keyed(a, K, 0.18f, 0.20f, 0.30f, 0.35f, 0.40f, 0.40f, 0.40f); u.HeadPitch = 0.3f;
            u.LegR = LegReach(u, T, 'R', trapped, V(0.45f, 0.8f, uz + 0.5f), 0f);
            u.LegL = LegReach(u, T, 'L', V(-0.26f, 0.07f, -0.40f - 0.40f * m), V(-0.40f, 0.7f, uz + 0.5f), 0f);
            LiftClear(ref u, T);
            u.ArmL = ArmReach(u, T, 'L', Keyed3(a, K, V(-0.16f, 1.08f, 0.12f), V(-0.14f, 1.00f, 0.16f), V(0.00f, 0.80f, 0.22f), V(0.025f, 0.75f, 0.21f), V(0.05f, 0.70f, 0.20f), V(0.05f, 0.60f, 0.15f), V(0.05f, 0.60f, 0.15f)), 0.1f, 0.3f);
            u.ArmR = ArmReach(u, T, 'R', Keyed3(a, K, V(0.30f, 1.08f, 0.12f), V(0.32f, 1.00f, 0.18f), V(0.36f, 0.80f, 0.26f), V(0.35f, 0.75f, 0.24f), V(0.34f, 0.70f, 0.22f), V(0.30f, 0.60f, 0.15f), V(0.30f, 0.60f, 0.15f)), 0.1f, 0.3f);
            u = LerpBodyPose(u, end.Top, Smooth((a - 0.5f) / 0.4f) * (1f - m));
            BodyFrames uf = ComputeBodyFrames(u, T);

            float theta = Keyed(a, K, 0f, 0.35f, 1.75f, 2.50f, 3.25f, 4.15f, Mathf.PI * 1.5f - 0.15f);
            w.PelvisPitch = -2f * Mathf.PI + theta;
            w.PelvisX = Keyed(a, K, 0.36f, 0.46f, 0.56f, 0.52f, 0.44f, 0.16f, 0.04f);
            w.PelvisY = Keyed(a, K, 0.86f, 0.58f, 0.60f, 0.67f, 0.74f, 0.40f, 0.18f);
            w.PelvisZ = Keyed(a, K, 1.05f, 0.90f, 0.74f, 0.42f, 0.10f, -0.04f, -0.12f) + dz.z;
            w.PelvisRoll = Keyed(a, K, 0f, -0.10f, -0.30f, -0.35f, -0.40f, -0.15f, 0f);
            w.PelvisYaw = Keyed(a, K, 0f, 0.20f, 0.30f, 0.25f, 0.20f, 0f, 0f);
            w.TorsoPitch = Keyed(a, K, 0.15f, 0.55f, 0.95f, 0.975f, 1.00f, 0.60f, 0.30f);
            w.HeadPitch = Keyed(a, K, 0.20f, 0.30f, 1.00f, 1.00f, 1.00f, 0.60f, 0.35f);

            // Legs. The +x (outside) leg steps outside the lead foot, drives the roll, and
            // comes over across the front of the hip; the other trails, then hooks the knee.
            // Both feet arc round behind the hips (0.48 → 0.58), never through them.
            // The last two keys are where the saddle has the feet (over the thigh; locked under the knee).
            w.LegL = LegReach(w, B, 'L',
                Keyed3(a, K, V(0.44f, 0.07f, 0.90f), V(0.60f, 0.07f, 0.64f), V(0.64f, 0.08f, 0.64f), V(0.62f, 0.45f, 0.72f), V(0.50f, 0.95f, 0.55f), V(0.14f, 0.75f, -0.38f), V(0.13f, 0.42f, -0.53f)) + dz,
                Keyed3(a, K, V(0.52f, 0.5f, 0.6f), V(0.70f, 0.5f, 0.3f), V(0.78f, 0.4f, 0.2f), V(0.80f, 0.7f, 0.5f), V(0.78f, 0.95f, 0.3f), V(0.70f, 0.60f, -0.2f), V(0.60f, 0.55f, -0.35f)),
                Keyed(a, K, 0f, 0f, 0.3f, 0.3f, 0.3f, 0.2f, 0.2f));
            w.LegR = LegReach(w, B, 'R',
                Keyed3(a, K, V(0.24f, 0.07f, 1.20f), V(0.34f, 0.07f, 1.22f), V(0.42f, 0.50f, 1.15f), V(0.36f, 0.95f, 0.85f), V(0.24f, 1.05f, 0.50f), V(0.42f, 0.62f, -0.28f), V(0.42f, 0.39f, -0.46f)) + dz,
                Keyed3(a, K, V(0.26f, 0.5f, 0.9f), V(0.34f, 0.06f, 0.95f), V(0.38f, 0.5f, 0.8f), V(0.20f, 0.7f, 0.6f), V(0.00f, 0.9f, 0.5f), V(-0.10f, 0.6f, -0.3f), V(-0.10f, 0.45f, -0.50f)),
                Keyed(a, K, 0f, 0.6f, 0.4f, 0.4f, 0.4f, 0.8f, 0.9f));

            // Arms. The +x arm (same side as the leg) goes underhand behind the lead knee and
            // never lets the leg go: it ends wrapped round the ankle. The other hand posts on
            // the mat for the roll, then frames on the knee.
            Vector3 kneeIn = uf.KneeR + V(-0.05f, 0.06f, 0.08f);
            Vector3 hook = uf.KneeR + V(-0.04f, -0.06f, -0.07f);
            w.ArmL = ArmReach(w, B, 'L',
                Keyed3(a, K, V(0.50f, 1.08f, 0.76f + far), hook + V(0.04f, 0.10f, 0.25f), hook, hook, hook, trapped + V(0.06f, 0.08f, 0.04f), trapped + V(0.04f, 0.05f, 0.02f)), 0.25f, 0.95f);
            w.ArmR = ArmReach(w, B, 'R',
                Keyed3(a, K, V(0.22f, 1.08f, 0.80f) + dz, V(0.20f, 0.30f, 0.60f) + dz, V(0.16f, 0.03f, 0.52f) + dz, V(0.16f, 0.03f, 0.51f) + dz, V(0.14f, 0.03f, 0.50f), kneeIn, kneeIn), 0.2f, 0.5f);
            LiftClear(ref w, B);
            w = LerpBodyPose(w, end.Bottom, Smooth((a - 0.8f) / 0.2f) * (1f - m));
            return new ScenePoses { Bottom = w, Top = u };
        }

        // Berimbolo: De La Riva → opponent sat down → inverted beside the hip →
        // behind them → back control.
        public static ScenePoses ComputeBerimboloPoses(float tMs, float spin = 0f)
        {
            float a = Clamp01(spin);
            float[] K = BerimboloStops;
            RigPlacement B = BottomPlacement, T = TopPlacement;
            BodyPose w = NeutralDraft(BreathOscillator(tMs, 0.5f), KneelLeg(0.44f));
            BodyPose u = NeutralDraft(BreathOscillator(tMs, 0.45f, Mathf.PI * 0.6f), KneelLeg(0.44f));

            u.PelvisX = Keyed(a, K, 0.0f, 0.0f, -0.04f, -0.04f, 0.0f);
            u.PelvisY = Keyed(a, K, 0.80f, 0.18f, 0.17f, 0.16f, 0.15f);
            float uz = Keyed(a, K, -0.35f, -0.50f, -0.42f, -0.22f, -0.05f);
            u.PelvisZ = TopZ(uz);
            u.PelvisPitch = Keyed(a, K, 0.10f, -0.50f, -0.40f, -0.32f, -0.28f);
            u.PelvisRoll = Keyed(a, K, 0f, 0.10f, 0.40f, 0.20f, 0f); // tipped onto the far hip
            u.TorsoPitch = Keyed(a, K, 0.35f, 0.40f, 0.40f, 0.32f, 0.30f);
            u.HeadPitch = 0.4f;
            for (int i = 0; i < 2; i++)
            {
                float sx = i == 0 ? -1f : 1f;
                char side = i == 0 ? 'L' : 'R';
                SetLeg(ref u, side, LegReach(u, T, side,
                    Keyed3(a, K, V(sx * 0.24f, 0.07f, -0.36f), V(sx * 0.26f, 0.07f, uz + 0.62f), V(sx * 0.26f, 0.07f, uz + 0.64f), V(sx * 0.25f, 0.06f, uz + 0.65f), V(sx * 0.24f, 0.06f, 0.60f)),
                    Keyed3(a, K, V(sx * 0.28f, 0.5f, 0.3f), V(sx * 0.30f, 0.6f, uz + 0.35f), V(sx * 0.30f, 0.6f, uz + 0.35f), V(sx * 0.29f, 0.6f, uz + 0.32f), V(sx * 0.28f, 0.60f, 0.25f)), 0f));
            }
            LiftClear(ref u, T);
            BodyFrames uf = ComputeBodyFrames(u, T);

            w.PelvisX = Keyed(a, K, 0.10f, 0.40f, 0.44f, 0.22f, 0.0f); // outside the trapped leg
            w.PelvisY = Keyed(a, K, 0.18f, 0.20f, 0.56f, 0.17f, 0.16f);
            w.PelvisZ = Keyed(a, K, 0.02f, -0.22f, -0.44f, -0.62f, -0.43f);
            w.PelvisPitch = Keyed(a, K, -Mathf.PI / 2f - 0.10f, -0.95f, -2.75f, -2.85f, -Mathf.PI + 0.28f);
            w.PelvisRoll = Keyed(a, K, 0f, 0.10f, 0.45f, 2.60f, Mathf.PI);
            w.TorsoPitch = Keyed(a, K, 0.30f, 0.40f, 0.55f, 0.35f, 0.20f);
            w.HeadPitch = Keyed(a, K, 0.35f, 0.3f, 0.5f, 0.35f, 0.25f);
            // Through the spin some part of the body is always on the mat: let
            // it down until one touches, so it never hangs in the air.
            {
                BodyFrames fr = ComputeBodyFrames(w, B);
                float air = Mathf.Min(Mathf.Min(fr.PelvisPos.y - 0.16f, fr.HeadPos.y - 0.10f), Mathf.Min(fr.ShoulderL.y - 0.09f, fr.ShoulderR.y - 0.09f));
                float during = Smooth((a - 0.3f) / 0.15f) * (1f - Smooth((a - 0.85f) / 0.15f));
                if (air > 0f) w.PelvisY -= air * during;
            }
            // Read the side from the finished pose, so the hook targets never swap mid-spin.
            BodyPose wEnd = w; wEnd.PelvisPitch = -Mathf.PI + 0.28f; wEnd.PelvisRoll = Mathf.PI;
            float sL = PlusXSide(wEnd, B) == 'L' ? 1f : -1f;
            Vector3 dlrHook = uf.KneeR + V(-0.02f, 0.12f, 0.055f);
            Vector3 farHip = uf.KneeL + V(0.02f, 0.06f, 0.08f);
            // The opponent's near (+x) thigh stays trapped between the legs
            // through the whole spin: the De La Riva leg stays hooked under it
            // from the outside, the other leg comes over the top onto the hip
            // and then across the waist. Only behind them do the two legs let
            // go and become the hooks.
            Vector3 nearHip = uf.PelvisPos + uf.PelvisRot.MulV(V(HipX, HipY, 0f));
            Vector3 thigh = V3Lerp(nearHip, uf.KneeR, 0.55f);
            w.LegL = LegReach(w, B, 'L',
                Keyed3(a, K, dlrHook, thigh + V(-0.10f, -0.07f, 0.0f), thigh + V(-0.09f, -0.05f, -0.05f), V(sL * 0.11f, 0.21f, uz + 0.26f), V(sL * 0.11f, 0.21f, 0.24f)),
                Keyed3(a, K, V(0.60f, 0.40f, -0.10f), thigh + V(0.22f, -0.05f, 0.05f), thigh + V(0.25f, 0.15f, 0.0f), V(sL * 0.42f, 0.45f, uz - 0.05f), V(sL * 0.42f, 0.40f, -0.05f)),
                Keyed(a, K, 0.9f, 0.9f, 0.9f, -0.3f, -0.3f));
            w.LegR = LegReach(w, B, 'R',
                Keyed3(a, K, farHip, nearHip + V(-0.05f, 0.13f, 0.06f), uf.PelvisPos + V(-0.16f, 0.20f, 0.04f), V(-sL * 0.11f, 0.21f, uz + 0.26f), V(-sL * 0.11f, 0.21f, 0.24f)),
                Keyed3(a, K, V(-0.20f, 1.20f, -0.08f), nearHip + V(0.15f, 1.00f, 0.10f), V(0.10f, 0.90f, -0.20f), V(-sL * 0.42f, 0.45f, uz - 0.05f), V(-sL * 0.42f, 0.40f, -0.05f)),
                Keyed(a, K, 0.2f, 0.2f, 0.2f, -0.3f, -0.3f));
            LiftClear(ref w, B);

            Vector3 belt = uf.PelvisPos + uf.PelvisRot.MulV(V(0f, 0.10f, -0.12f));
            Vector3 chest = uf.TorsoPos + uf.TorsoRot.MulV(V(0f, 0.30f, 0.15f));
            w.ArmL = ArmReach(w, B, 'L',
                Keyed3(a, K, V(0.26f, 0.12f, -0.34f), belt + V(0.06f, 0f, 0f), belt + V(0.06f, 0f, 0f), chest + V(-0.04f, 0f, 0f), chest + V(-0.04f, 0f, 0f)), 0.2f, 0.95f);
            w.ArmR = ArmReach(w, B, 'R',
                Keyed3(a, K, uf.HandR, uf.KneeR + V(0f, 0.06f, 0.04f), belt + V(-0.06f, 0f, 0f), chest + V(-0.01f, -0.03f, 0.01f), chest + V(-0.01f, -0.03f, 0.01f)), 0.2f, 0.95f);
            BodyFrames wf = ComputeBodyFrames(w, B);
            for (int i = 0; i < 2; i++)
            {
                float sx = i == 0 ? -1f : 1f;
                char side = i == 0 ? 'L' : 'R';
                SetArm(ref u, side, ArmReach(u, T, side,
                    Keyed3(a, K, sx < 0f ? wf.KneeR + V(0f, 0.06f, 0f) : V(0.30f, 0.55f, -0.05f), V(sx * 0.34f, 0.04f, uz - 0.30f), V(sx * 0.34f, 0.04f, uz - 0.28f),
                        chest + V(sx * 0.05f, 0.02f, 0.03f), chest + V(sx * 0.05f, 0.02f, 0.03f)), 0.2f, 0.6f));
            }
            return new ScenePoses { Bottom = w, Top = u };
        }
    }
}
