// Ported from src/prototype/web/src/scene/pose.ts ("Open guards"): spider,
// lasso and De La Riva — the guard set, a sweep, a submission entry and the
// opponent's pass for each — then butterfly, collar-and-sleeve and reverse
// De La Riva. The web file is the reference; change values
// there first.

using UnityEngine;

namespace BJJSimulator.Platform
{
    public static partial class BJJPose
    {
        static readonly float[] OpenSweepStops = { 0f, 0.3f, 0.65f, 1f };
        static readonly float[] OpenPassStops = { 0f, 0.25f, 0.5f };
        static readonly float[] DlrSweepStops = { 0f, 0.35f, 0.7f, 1f };
        static readonly float[] HalfStops = { 0f, 0.5f, 1f };
        const float KneelGuardUz = -0.52f;

        // Joint angles blended from a keyed pose into a finish tableau.
        static ScenePoses HandOver(ScenePoses mine, BodyPose finBottom, BodyPose finTop, float wgt)
        {
            if (wgt <= 0f) return mine;
            if (wgt >= 1f) return new ScenePoses { Bottom = finBottom, Top = finTop };
            BodyPose b = LerpBodyPose(mine.Bottom, finBottom, wgt);
            BodyPose t = LerpBodyPose(mine.Top, finTop, wgt);
            LiftClear(ref b, BottomPlacement);
            LiftClear(ref t, TopPlacement);
            return new ScenePoses { Bottom = b, Top = t };
        }

        // Where a sole pushes on a bicep: just under and in front of the arm.
        static Vector3 SoleOn(Vector3 bicep) => bicep + V(0f, -0.03f, 0.07f);

        // Combat base: the +x knee on the mat with the shin lying back, the −x
        // foot planted in front.
        static Vector3 CbKnee(float px, float uz) => V(px + 0.17f, KneeOnMat, uz + 0.05f);
        static Vector3 CbShin(float px, float uz) => V(px + 0.20f, 0.04f, uz - 0.31f);
        static Vector3 CbFoot(float px, float uz) => V(px - 0.30f, 0.05f, uz + 0.24f);
        static Vector3 CbHint(float px, float uz) => V(px - 0.34f, 0.60f, uz + 0.45f);

        // The sleeves as the guard player holds them.
        static Vector3 GuardSleeveR(bool lasso) => lasso ? V(0.325f, 0.52f, 0.045f) : V(0.42f, 0.58f, 0.16f);
        static readonly Vector3 GuardSleeveL = new Vector3(-0.42f, 0.58f, 0.16f);

        // Lasso: the +x leg goes outside the opponent's +x arm, the shin lies
        // behind the upper arm and the foot ends behind the armpit.
        static Vector3 LassoAnkle(BodyFrames uf) => uf.ShoulderR + uf.TorsoRot.MulV(V(-0.11f, -0.02f, -0.15f));
        static Vector3 LassoHint(BodyFrames uf) => uf.BicepR + V(0.40f, 0.0f, 0.17f);

        // Spider / lasso sweep toward +x.
        static ScenePoses KneelGuardSweep(float tMs, float sweep, bool lasso)
        {
            float a = Clamp01(sweep);
            float[] K = OpenSweepStops;
            RigPlacement B = BottomPlacement, T = TopPlacement;
            BodyPose w = NeutralDraft(BreathOscillator(tMs, 0.5f), KneelLeg(0.44f));
            BodyPose u = NeutralDraft(BreathOscillator(tMs, 0.45f, Mathf.PI * 0.6f), KneelLeg(0.44f));

            float ux = Keyed(a, K, 0f, 0.10f, 0.44f, 0.48f);
            u.PelvisX = ux;
            u.PelvisY = Keyed(a, K, 0.50f, 0.47f, 0.20f, 0.17f);
            float uz = Keyed(a, K, KneelGuardUz, -0.48f, -0.45f, -0.45f);
            u.PelvisZ = TopZ(uz);
            u.PelvisPitch = Keyed(a, K, 0.25f, 0.35f, 0.10f, 0.0f);
            u.PelvisRoll = Keyed(a, K, 0f, -0.35f, -1.30f, -1.42f);
            u.TorsoPitch = Keyed(a, K, lasso ? 0.75f : 0.55f, lasso ? 0.80f : 0.70f, 0.25f, 0.05f);
            u.HeadPitch = 0.3f;
            u.LegR = LegAim(u, T, 'R',
                Keyed3(a, K, CbKnee(0f, uz), CbKnee(0.03f, uz), V(0.34f, 0.07f, uz + 0.26f), V(0.36f, 0.07f, uz + 0.26f)),
                Keyed3(a, K, CbShin(0f, uz), CbShin(0.03f, uz), V(0.10f, 0.05f, uz + 0.06f), V(0.10f, 0.05f, uz + 0.06f)), 0.6f);
            u.LegL = LegReach(u, T, 'L',
                Keyed3(a, K, CbFoot(0f, uz), CbFoot(0f, uz), V(0.02f, 0.24f, uz + 0.06f), V(0.04f, 0.22f, uz + 0.06f)),
                Keyed3(a, K, CbHint(0f, uz), CbHint(0.04f, uz), V(0.25f, 0.50f, uz + 0.60f), V(0.26f, 0.50f, uz + 0.60f)), 0f);
            LiftClear(ref u, T);
            u.ArmR = ArmReach(u, T, 'R',
                Keyed3(a, K, GuardSleeveR(lasso), V(0.42f, 0.26f, 0.12f), V(1.52f, 0.06f, uz + 0.20f), V(1.66f, 0.05f, uz + 0.10f)), 0.1f, 0.3f);
            u.ArmL = ArmReach(u, T, 'L',
                Keyed3(a, K, GuardSleeveL, V(-0.28f, 0.68f, 0.14f), V(0.60f, 0.05f, uz + 0.62f), V(0.60f, 0.05f, uz + 0.62f)), 0.1f, 0.3f);
            BodyFrames uf = ComputeBodyFrames(u, T);

            float wx = Keyed(a, K, 0f, 0.02f, 0.34f, 0.74f);
            float wz = Keyed(a, K, 0f, 0f, -0.06f, -0.18f);
            w.PelvisX = wx;
            w.PelvisY = Keyed(a, K, 0.20f, 0.20f, 0.24f, 0.42f) + Mathf.Sin(Mathf.PI * Clamp01((a - 0.65f) / 0.35f)) * 0.05f;
            w.PelvisZ = wz;
            w.PelvisPitch = Keyed(a, K, -Mathf.PI / 2f - 0.25f, -Mathf.PI / 2f - 0.20f, -0.70f, 0.30f);
            w.TorsoPitch = Keyed(a, K, 0.35f, 0.30f, 0.45f, 0.45f);
            w.HeadPitch = 0.35f;
            Vector3 wrapped = lasso ? LassoAnkle(uf) : SoleOn(uf.BicepR);
            w.LegL = LegReach(w, B, 'L',
                Keyed3(a, K, wrapped, lasso ? wrapped : uf.KneeR + V(0.10f, 0.05f, 0.10f), V(wx + 0.20f, 0.05f, wz + 0.34f), V(wx + 0.17f, 0.04f, wz + 0.32f)),
                Keyed3(a, K, lasso ? LassoHint(uf) : V(0.50f, 0.60f, 0.10f), lasso ? LassoHint(uf) : V(0.60f, 0.25f, -0.05f), V(wx + 0.35f, 0.10f, wz - 0.30f), V(wx + 0.20f, 0.0f, wz - 0.50f)),
                Keyed(a, K, lasso ? 0.9f : 0f, lasso ? 0.9f : 0f, 0.3f, 0.6f));
            w.LegR = LegReach(w, B, 'R',
                Keyed3(a, K, SoleOn(uf.BicepL), SoleOn(uf.BicepL), V(wx - 0.20f, 0.05f, wz + 0.34f), V(wx - 0.17f, 0.04f, wz + 0.32f)),
                Keyed3(a, K, V(-0.50f, 0.60f, 0.10f), V(-0.40f, 0.90f, 0.0f), V(wx - 0.30f, 0.30f, wz - 0.30f), V(wx - 0.20f, 0.0f, wz - 0.50f)),
                Keyed(a, K, 0f, -0.2f, 0.3f, 0.6f));
            LiftClear(ref w, B);

            Vector3 pinShoulder = uf.TorsoPos + uf.TorsoRot.MulV(V(-0.10f, 0.36f, 0.14f));
            Vector3 pinHip = uf.PelvisPos + uf.PelvisRot.MulV(V(-0.12f, 0.05f, 0.12f));
            w.ArmL = ArmReach(w, B, 'L', V3Lerp(uf.HandR, pinShoulder, Smooth((a - 0.40f) / 0.35f)), 0.2f, 0.9f);
            w.ArmR = ArmReach(w, B, 'R', V3Lerp(uf.HandL, pinHip, Smooth((a - 0.40f) / 0.35f)), 0.2f, 0.9f);
            return new ScenePoses { Bottom = w, Top = u };
        }

        // Spider guard → triangle.
        static ScenePoses SpiderTrianglePoses(float tMs, float tri)
        {
            float a = Clamp01(tri);
            float s = Smooth(a / 0.35f);
            RigPlacement B = BottomPlacement, T = TopPlacement;
            BodyPose w = NeutralDraft(BreathOscillator(tMs, 0.5f), KneelLeg(0.44f));
            BodyPose u = NeutralDraft(BreathOscillator(tMs, 0.45f, Mathf.PI * 0.6f), KneelLeg(0.44f));

            u.PelvisY = Lerp(0.50f, 0.45f, s);
            float uz = Lerp(KneelGuardUz, -0.58f, s);
            u.PelvisZ = TopZ(uz);
            u.PelvisPitch = Lerp(0.25f, 0.42f, s);
            u.TorsoPitch = 0.55f;
            u.HeadPitch = 0.3f;
            u.LegR = LegAim(u, T, 'R', CbKnee(0f, uz), CbShin(0f, uz), 0.6f);
            u.LegL = LegReach(u, T, 'L', CbFoot(0f, uz), CbHint(0f, uz), 0f);
            LiftClear(ref u, T);
            u.ArmR = ArmReach(u, T, 'R', V3Lerp(GuardSleeveR(false), V(-0.10f, 0.36f, 0.24f), s), 0.1f, 0.3f);
            u.ArmL = ArmReach(u, T, 'L', V3Lerp(GuardSleeveL, V(-0.42f, 0.03f, -0.25f), s), 0.1f, 0.3f);
            BodyFrames uf = ComputeBodyFrames(u, T);

            w.PelvisY = Lerp(0.20f, 0.26f, s);
            w.PelvisPitch = -Mathf.PI / 2f - Lerp(0.25f, 0.30f, s);
            w.PelvisRoll = 0.12f * s;
            w.TorsoPitch = Lerp(0.35f, 0.20f, s);
            w.HeadPitch = Lerp(0.35f, 0.5f, s);
            Vector3 nape = (uf.ShoulderL + uf.ShoulderR) * 0.5f + uf.TorsoRot.MulV(V(0f, 0.06f, -0.09f));
            w.LegR = LegReach(w, B, 'R',
                Keyed3(s, HalfStops, SoleOn(uf.BicepL), uf.ShoulderL + V(-0.10f, 0.20f, 0.04f), nape + V(0.22f, 0.04f, -0.06f)),
                Keyed3(s, HalfStops, V(-0.50f, 0.60f, 0.10f), V(-0.50f, 0.80f, 0.10f), nape + V(-0.14f, 0.05f, -0.07f)),
                0.4f * s);
            w.LegL = LegReach(w, B, 'L',
                V3Lerp(SoleOn(uf.BicepR), uf.PelvisPos + V(0.14f, 0.02f, 0.14f), s),
                V3Lerp(V(0.50f, 0.60f, 0.10f), V(0.42f, 0.50f, -0.20f), s), -0.3f * s);
            LiftClear(ref w, B);
            Vector3 crown = uf.HeadPos + V(0f, 0.07f, -0.02f);
            w.ArmL = ArmReach(w, B, 'L', uf.HandR, 0.25f, 0.9f);
            w.ArmR = ArmReach(w, B, 'R', V3Lerp(uf.HandL, crown + V(-0.05f, 0f, 0f), s), 0.25f, 0.9f);

            FinishPoses fin = ComputeFinishPoses(FinishKind.Triangle, tMs, new FinishStage { Lock = Clamp01((a - 0.45f) / 0.55f) });
            return HandOver(new ScenePoses { Bottom = w, Top = u }, fin.Bottom, fin.Top, Smooth((a - 0.35f) / 0.30f));
        }

        // Lasso guard → omoplata.
        static ScenePoses LassoOmoplataPoses(float tMs, float omo)
        {
            float a = Clamp01(omo);
            float s = Smooth(a / 0.4f);
            RigPlacement B = BottomPlacement, T = TopPlacement;
            BodyPose w = NeutralDraft(BreathOscillator(tMs, 0.5f), KneelLeg(0.44f));
            BodyPose u = NeutralDraft(BreathOscillator(tMs, 0.45f, Mathf.PI * 0.6f), KneelLeg(0.44f));

            u.PelvisY = Lerp(0.50f, 0.42f, s);
            float uz = Lerp(KneelGuardUz, -0.36f, s);
            u.PelvisZ = TopZ(uz);
            u.PelvisPitch = Lerp(0.25f, 0.40f, s);
            u.TorsoPitch = 0.75f;
            u.HeadPitch = 0.3f;
            u.LegR = LegAim(u, T, 'R', CbKnee(0f, uz), CbShin(0f, uz), 0.6f);
            u.LegL = LegReach(u, T, 'L', CbFoot(0f, uz), CbHint(0f, uz), 0f);
            LiftClear(ref u, T);
            u.ArmR = ArmReach(u, T, 'R', V3Lerp(GuardSleeveR(true), V(0.12f, 0.42f, 0.02f), s), 0.1f, 0.3f);
            u.ArmL = ArmReach(u, T, 'L', V3Lerp(GuardSleeveL, V(-0.34f, 0.03f, 0.10f), s), 0.1f, 0.3f);
            BodyFrames uf = ComputeBodyFrames(u, T);

            w.PelvisY = 0.20f;
            w.PelvisPitch = -Mathf.PI / 2f - Lerp(0.25f, 0.20f, s);
            w.TorsoPitch = Lerp(0.35f, 0.12f, s);
            w.HeadPitch = Lerp(0.35f, 0.5f, s);
            Vector3 overKnee = uf.ShoulderR + V(-0.04f, 0.21f, 0.06f);
            w.LegL = LegReach(w, B, 'L',
                V3Lerp(LassoAnkle(uf), overKnee + V(-0.30f, -0.06f, 0.08f), s),
                V3Lerp(LassoHint(uf), overKnee + V(0.05f, 0.25f, 0.0f), s), Lerp(0.9f, 0.3f, s));
            w.LegR = LegReach(w, B, 'R',
                V3Lerp(SoleOn(uf.BicepL), uf.PelvisPos + V(-0.14f, 0.02f, 0.14f), s),
                V3Lerp(V(-0.50f, 0.60f, 0.10f), V(-0.40f, 0.55f, -0.15f), s), 0f);
            LiftClear(ref w, B);
            w.ArmL = ArmReach(w, B, 'L', uf.HandR, 0.25f, 0.9f);
            w.ArmR = ArmReach(w, B, 'R', V3Lerp(uf.HandL, uf.PelvisPos + V(0f, 0.05f, 0.14f), s), 0.25f, 0.8f);

            FinishPoses fin = ComputeFinishPoses(FinishKind.Omoplata, tMs, new FinishStage { Turn = Clamp01((a - 0.5f) / 0.5f) });
            return HandOver(new ScenePoses { Bottom = w, Top = u }, fin.Bottom, fin.Top, Smooth((a - 0.40f) / 0.25f));
        }

        // The opponent's answer to spider (toreando) / lasso (pressure pass).
        static ScenePoses KneelGuardPass(float tMs, float pass, bool lasso)
        {
            float a = Clamp01(pass);
            float[] K = OpenPassStops;
            RigPlacement B = BottomPlacement, T = TopPlacement;
            BodyPose w = NeutralDraft(BreathOscillator(tMs, 0.5f), KneelLeg(0.44f));
            BodyPose u = NeutralDraft(BreathOscillator(tMs, 0.45f, Mathf.PI * 0.6f), KneelLeg(0.44f));

            // The last stop is where the pass tableau starts.
            float ux = Keyed(a, K, 0f, 0f, -0.24f);
            u.PelvisX = ux;
            u.PelvisY = Keyed(a, K, 0.50f, lasso ? 0.46f : 0.66f, 0.40f);
            float uz = Keyed(a, K, KneelGuardUz, lasso ? -0.40f : -0.56f, -0.15f);
            u.PelvisZ = TopZ(uz);
            u.PelvisPitch = Keyed(a, K, 0.25f, lasso ? 0.40f : 0.50f, 0.35f);
            u.TorsoPitch = Keyed(a, K, lasso ? 0.75f : 0.55f, lasso ? 0.75f : 0.80f, 0.50f);
            u.HeadPitch = 0.3f;
            u.LegR = LegAim(u, T, 'R',
                Keyed3(a, K, CbKnee(0f, uz), lasso ? V(0.06f, KneeOnMat, uz + 0.24f) : V(0.24f, 0.38f, uz + 0.22f), V(ux + 0.18f, KneeOnMat, uz - 0.26f)),
                Keyed3(a, K, CbShin(0f, uz), lasso ? V(0.12f, 0.04f, uz - 0.12f) : V(0.26f, 0.05f, uz + 0.02f), V(ux - 0.16f, 0.05f, uz - 0.28f)),
                Keyed(a, K, 0.6f, lasso ? 0.6f : 0f, 0.6f));
            u.LegL = LegReach(u, T, 'L',
                Keyed3(a, K, CbFoot(0f, uz), lasso ? V(-0.34f, 0.05f, uz + 0.20f) : V(-0.30f, 0.05f, uz + 0.10f), V(ux - 0.62f, 0.05f, uz + 0.20f)),
                Keyed3(a, K, CbHint(0f, uz), CbHint(0f, uz), V(ux - 0.30f, 0.10f, uz + 0.17f)),
                Keyed(a, K, 0f, 0f, -0.5f));
            LiftClear(ref u, T);
            // The arms as the guard holds them — what the feet and hands start from.
            u.ArmR = ArmReach(u, T, 'R', GuardSleeveR(lasso), 0.1f, 0.3f);
            u.ArmL = ArmReach(u, T, 'L', GuardSleeveL, 0.1f, 0.3f);
            BodyFrames uf0 = ComputeBodyFrames(u, T);

            w.PelvisY = Keyed(a, K, 0.20f, 0.18f, 0.14f);
            w.PelvisPitch = -Mathf.PI / 2f - Keyed(a, K, 0.25f, 0.12f, 0.0f);
            w.TorsoPitch = Keyed(a, K, 0.35f, 0.25f, 0.10f);
            w.HeadPitch = Keyed(a, K, 0.35f, 0.35f, 0.25f);
            w.LegL = LegReach(w, B, 'L',
                Keyed3(a, K, lasso ? LassoAnkle(uf0) : SoleOn(uf0.BicepR), lasso ? V(0.40f, 0.07f, -0.25f) : V(0.24f, 0.07f, -0.30f), V(0.55f, 0.06f, -0.58f)),
                Keyed3(a, K, lasso ? LassoHint(uf0) : V(0.50f, 0.60f, 0.10f), lasso ? V(0.55f, 0.50f, -0.10f) : V(0.32f, 0.60f, -0.05f), V(0.40f, 0.40f, -0.20f)),
                Keyed(a, K, lasso ? 0.9f : 0f, 0f, 0f));
            w.LegR = LegReach(w, B, 'R',
                Keyed3(a, K, SoleOn(uf0.BicepL), V(-0.24f, 0.07f, -0.30f), V(0.36f, 0.08f, -0.60f)),
                Keyed3(a, K, V(-0.50f, 0.60f, 0.10f), V(-0.32f, 0.60f, -0.05f), V(0.18f, 0.55f, -0.25f)), 0f);
            LiftClear(ref w, B);
            BodyFrames wf = ComputeBodyFrames(w, B);

            // Hands free of the sleeve grips and onto the knees; then the
            // hip-side hand to the mat past the far hip, the other toward the head.
            u.ArmR = ArmReach(u, T, 'R', Keyed3(a, K, GuardSleeveR(lasso), wf.KneeL + V(0f, 0.04f, 0f), V(0.26f, 0.04f, 0.02f)), 0.1f, Keyed(a, K, 0.3f, 0.9f, 0.3f));
            u.ArmL = ArmReach(u, T, 'L', Keyed3(a, K, GuardSleeveL, wf.KneeR + V(0f, 0.04f, 0f), V(0.05f, 0.25f, 0.50f)), 0.1f, Keyed(a, K, 0.3f, 0.9f, 0.9f));
            BodyFrames uf = ComputeBodyFrames(u, T);
            w.ArmL = ArmReach(w, B, 'L', Keyed3(a, K, uf.HandR, V(0.22f, 0.40f, 0.22f), V(0.20f, 0.26f, 0.36f)), 0.25f, Keyed(a, K, 0.9f, 0.4f, 0.8f));
            w.ArmR = ArmReach(w, B, 'R', Keyed3(a, K, uf.HandL, V(-0.22f, 0.40f, 0.22f), V(-0.36f, 0.26f, 0.30f)), 0.25f, Keyed(a, K, 0.9f, 0.4f, 0.8f));

            FinishPoses fin = ComputeFinishPoses(FinishKind.Pass, tMs, new FinishStage { Phase = Clamp01((a - 0.5f) / 0.5f) });
            return HandOver(new ScenePoses { Bottom = w, Top = u }, fin.Bottom, fin.Top, Smooth((a - 0.50f) / 0.22f));
        }

        // Spider guard. sweep = spider sweep to +x; tri = triangle entry;
        // pass = the opponent's toreando into side control. One at a time.
        public static ScenePoses ComputeSpiderGuardPoses(float tMs, float sweep = 0f, float tri = 0f, float pass = 0f)
        {
            if (pass > 0f) return KneelGuardPass(tMs, pass, false);
            if (tri > 0f) return SpiderTrianglePoses(tMs, tri);
            return KneelGuardSweep(tMs, sweep, false);
        }

        // Lasso guard. sweep = lasso sweep to the wrapped side; omo = omoplata
        // entry; pass = the opponent's pressure pass into side control.
        public static ScenePoses ComputeLassoGuardPoses(float tMs, float sweep = 0f, float omo = 0f, float pass = 0f)
        {
            if (pass > 0f) return KneelGuardPass(tMs, pass, true);
            if (omo > 0f) return LassoOmoplataPoses(tMs, omo);
            return KneelGuardSweep(tMs, sweep, true);
        }

        // De La Riva guard on a standing opponent. sweep = tip them backward and
        // come up on top; pass = the opponent's knee slice into side control.
        public static ScenePoses ComputeDlrGuardPoses(float tMs, float sweep = 0f, float pass = 0f)
        {
            bool passing = pass > 0f;
            float a = Clamp01(passing ? pass : sweep);
            float[] K = passing ? OpenPassStops : DlrSweepStops;
            RigPlacement B = BottomPlacement, T = TopPlacement;
            BodyPose w = NeutralDraft(BreathOscillator(tMs, 0.5f), KneelLeg(0.44f));
            BodyPose u = NeutralDraft(BreathOscillator(tMs, 0.45f, Mathf.PI * 0.6f), KneelLeg(0.44f));

            float ux = passing ? Keyed(a, K, 0f, 0f, -0.24f) : 0f;
            u.PelvisX = ux;
            u.PelvisY = passing ? Keyed(a, K, 0.76f, 0.60f, 0.40f) : Keyed(a, K, 0.76f, 0.56f, 0.17f, 0.16f);
            float uz = passing ? Keyed(a, K, -0.20f, -0.20f, -0.15f) : Keyed(a, K, -0.20f, -0.46f, -0.74f, -0.80f);
            u.PelvisZ = TopZ(uz);
            u.PelvisPitch = passing ? Keyed(a, K, 0.10f, 0.25f, 0.35f) : Keyed(a, K, 0.10f, -0.25f, -0.85f, -1.35f);
            u.TorsoPitch = passing ? Keyed(a, K, 0.55f, 0.65f, 0.50f) : Keyed(a, K, 0.55f, 0.50f, 0.40f, 0.15f);
            u.HeadPitch = 0.3f;
            // The held foot stays put, then is carried up as the guard player rises.
            Vector3 heldFoot = passing
                ? Keyed3(a, K, V(0.28f, 0.07f, -0.02f), V(0.28f, 0.07f, -0.02f), V(ux - 0.16f, 0.05f, uz - 0.28f))
                : Keyed3(a, K, V(0.28f, 0.07f, -0.02f), V(0.28f, 0.08f, -0.04f), V(0.28f, 0.22f, -0.16f), V(0.30f, 0.46f, -0.42f));
            u.LegR = LegReach(u, T, 'R', heldFoot,
                passing
                    ? Keyed3(a, K, V(0.30f, 0.50f, 0.50f), V(0.70f, 0.45f, 0.0f), V(ux + 0.18f, KneeOnMat, uz - 0.26f))
                    : Keyed3(a, K, V(0.30f, 0.50f, 0.50f), V(0.36f, 0.60f, uz + 0.50f), V(0.45f, 0.80f, uz + 0.50f), V(0.45f, 0.80f, uz + 0.50f)), 0f);
            u.LegL = LegReach(u, T, 'L',
                passing
                    ? Keyed3(a, K, V(-0.24f, 0.07f, -0.45f), V(-0.26f, 0.07f, -0.45f), V(ux - 0.62f, 0.05f, uz + 0.20f))
                    : Keyed3(a, K, V(-0.24f, 0.07f, -0.45f), V(-0.28f, 0.07f, -0.72f), V(-0.34f, 0.08f, -0.28f), V(-0.36f, 0.08f, -0.26f)),
                passing
                    ? Keyed3(a, K, V(-0.28f, 0.50f, 0.20f), V(-0.30f, 0.50f, 0.20f), V(ux - 0.30f, 0.10f, uz + 0.17f))
                    : Keyed3(a, K, V(-0.28f, 0.50f, 0.20f), V(-0.34f, 0.60f, uz + 0.50f), V(-0.40f, 0.70f, uz + 0.50f), V(-0.40f, 0.70f, uz + 0.50f)),
                passing ? Keyed(a, K, 0f, 0f, -0.5f) : 0f);
            LiftClear(ref u, T);
            BodyFrames uf = ComputeBodyFrames(u, T);

            float wx = passing ? Keyed(a, K, 0.06f, 0.03f, 0.0f) : Keyed(a, K, 0.06f, 0.06f, 0.08f, 0.14f);
            float wz = passing ? Keyed(a, K, -0.10f, -0.05f, 0.0f) : Keyed(a, K, -0.10f, -0.16f, -0.26f, -0.46f);
            w.PelvisX = wx;
            w.PelvisY = passing
                ? Keyed(a, K, 0.18f, 0.16f, 0.14f)
                : Keyed(a, K, 0.18f, 0.26f, 0.20f, 0.42f) + Mathf.Sin(Mathf.PI * Clamp01((a - 0.7f) / 0.3f)) * 0.06f;
            w.PelvisZ = wz;
            w.PelvisPitch = passing
                ? -Mathf.PI / 2f - Keyed(a, K, 0.10f, 0.05f, 0.0f)
                : Keyed(a, K, -Mathf.PI / 2f - 0.10f, -Mathf.PI / 2f - 0.30f, -0.50f, 0.12f);
            w.TorsoPitch = passing ? Keyed(a, K, 0.55f, 0.40f, 0.10f) : Keyed(a, K, 0.55f, 0.30f, 0.40f, 0.35f);
            w.HeadPitch = 0.35f;
            Vector3 dlrHook = uf.KneeR + V(-0.02f, 0.12f, 0.055f);
            Vector3 farKnee = uf.KneeL + V(-0.05f, 0.03f, 0.11f);
            w.LegL = LegReach(w, B, 'L',
                passing
                    ? Keyed3(a, K, dlrHook, V(0.42f, 0.07f, -0.42f), V(0.55f, 0.06f, -0.58f))
                    : Keyed3(a, K, dlrHook, dlrHook, V(wx + 0.22f, 0.05f, wz + 0.10f), V(wx + 0.17f, 0.04f, wz + 0.30f)),
                passing
                    ? Keyed3(a, K, V(1.05f, 0.35f, 0.37f), V(1.05f, 0.35f, 0.37f), V(0.40f, 0.40f, -0.20f))
                    : Keyed3(a, K, V(1.05f, 0.35f, 0.37f), V(0.70f, 0.45f, 0.0f), V(0.70f, 0.40f, -0.30f), V(wx + 0.17f, 0.0f, wz - 0.45f)),
                passing ? Keyed(a, K, 0.9f, 0.2f, 0f) : Keyed(a, K, 0.9f, 0.9f, 0.2f, 0.6f));
            w.LegR = LegReach(w, B, 'R',
                passing
                    ? Keyed3(a, K, farKnee, V(-0.10f, 0.30f, -0.42f), V(0.36f, 0.08f, -0.60f))
                    : Keyed3(a, K, farKnee, farKnee, V(-0.24f, 0.05f, wz - 0.10f), V(wx - 0.22f, 0.05f, wz - 0.32f)),
                passing
                    ? Keyed3(a, K, V(-0.20f, 1.20f, -0.08f), V(-0.10f, 1.00f, -0.20f), V(0.18f, 0.55f, -0.25f))
                    : Keyed3(a, K, V(-0.20f, 1.20f, -0.08f), V(-0.20f, 1.20f, -0.20f), V(-0.50f, 0.50f, wz - 0.10f), V(wx - 0.24f, 0.70f, wz - 0.35f)),
                0.2f);
            LiftClear(ref w, B);
            BodyFrames wf = ComputeBodyFrames(w, B);

            Vector3 sleeve = V(-0.21f, 0.80f, 0.26f);
            Vector3 collar = wf.TorsoPos + wf.TorsoRot.MulV(V(-0.08f, 0.40f, 0.12f));
            u.ArmL = ArmReach(u, T, 'L',
                passing
                    ? Keyed3(a, K, sleeve, wf.KneeR + V(0f, 0.05f, 0f), V(0.05f, 0.25f, 0.50f))
                    : Keyed3(a, K, sleeve, V(-0.30f, 0.50f, uz + 0.35f), V(-0.32f, 0.04f, uz - 0.32f), V(-0.34f, 0.04f, uz - 0.30f)), 0.1f, 0.3f);
            u.ArmR = ArmReach(u, T, 'R',
                passing
                    ? Keyed3(a, K, wf.KneeL + V(0f, 0.06f, 0f), collar, V(0.26f, 0.04f, 0.02f))
                    : Keyed3(a, K, wf.KneeL + V(0f, 0.06f, 0f), V(0.40f, 0.50f, uz + 0.35f), V(0.42f, 0.04f, uz - 0.32f), V(0.44f, 0.04f, uz - 0.30f)), 0.1f, 0.3f);
            BodyFrames uf2 = ComputeBodyFrames(u, T);

            Vector3 ankleGrip = heldFoot + V(0.02f, 0.05f, 0.02f);
            w.ArmL = ArmReach(w, B, 'L',
                passing ? Keyed3(a, K, ankleGrip, V(0.24f, 0.36f, 0.20f), V(0.20f, 0.26f, 0.36f)) : ankleGrip, 0.2f, 0.95f);
            w.ArmR = ArmReach(w, B, 'R',
                passing
                    ? Keyed3(a, K, uf2.HandL, V(-0.22f, 0.42f, 0.20f), V(-0.36f, 0.26f, 0.30f))
                    : a <= 0.7f
                        ? Keyed3(a, K, uf2.HandL, V(-0.36f, 0.04f, 0.10f), V(-0.36f, 0.04f, -0.10f), V(-0.36f, 0.04f, -0.10f))
                        : V3Lerp(V(-0.36f, 0.04f, -0.10f), uf.KneeR + V(-0.05f, 0.08f, 0.05f), Smooth((a - 0.75f) / 0.25f)),
                0.2f, 0.85f, passing ? (Vector3?)null : V(wx - 1.0f, 0.60f, wz + 0.20f));
            if (!passing) return new ScenePoses { Bottom = w, Top = u };

            FinishPoses fin = ComputeFinishPoses(FinishKind.Pass, tMs, new FinishStage { Phase = Clamp01((a - 0.5f) / 0.5f) });
            return HandOver(new ScenePoses { Bottom = w, Top = u }, fin.Bottom, fin.Top, Smooth((a - 0.50f) / 0.22f));
        }

        // ---- Passes for the guards without a keyed pass of their own ----
        //
        // pass 0 = the guard set; 0.25 = that guard's own answer (PassMid: how
        // this particular guard is taken apart); 0.5 = where one of the keyed
        // passes above hands to the pass tableau; from there it is that pass.

        enum PassHand { KneeL, KneeR, Collar, Head, ShoulderR }
        // Aim: A = knee, B = ankle (LegAim). Otherwise A = ankle, B = knee hint (LegReach).
        struct PassLeg { public bool Aim; public Vector3 A, B; public float Flex; }
        struct PassMid
        {
            public Vector3 UPos; public float UPitch, UYaw, UTorso;
            public PassLeg ULegR, ULegL; public PassHand UHandR, UHandL;
            public Vector3 WPos; public float WPitch, WYaw, WTorso;
            public PassLeg WLegL, WLegR; public Vector3 WHandL, WHandR;
        }
        static PassLeg ReachLeg(Vector3 a, Vector3 b, float flex = 0f) => new PassLeg { Aim = false, A = a, B = b, Flex = flex };
        static PassLeg AimLeg(Vector3 a, Vector3 b, float flex = 0f) => new PassLeg { Aim = true, A = a, B = b, Flex = flex };
        static readonly Vector3 FrameL = new Vector3(0.24f, 0.36f, 0.20f);
        static readonly Vector3 FrameR = new Vector3(-0.22f, 0.42f, 0.20f);
        const float HalfPi = Mathf.PI / 2f;

        // Butterfly → smash pass.
        static readonly PassMid ButterflyPass = new PassMid
        {
            UPos = new Vector3(0f, 0.40f, -0.40f), UPitch = 0.45f, UYaw = 0f, UTorso = 0.85f,
            ULegR = AimLeg(new Vector3(0.26f, KneeOnMat, -0.45f), new Vector3(0.28f, 0.04f, -0.80f), 0.6f),
            ULegL = ReachLeg(new Vector3(-0.30f, 0.05f, -0.95f), new Vector3(-0.32f, 0.02f, -0.60f)),
            UHandR = PassHand.KneeL, UHandL = PassHand.ShoulderR,
            WPos = new Vector3(0f, 0.16f, 0.10f), WPitch = -1.25f, WYaw = 0f, WTorso = 0.20f,
            WLegL = ReachLeg(new Vector3(0.42f, 0.07f, -0.22f), new Vector3(0.60f, 0.35f, 0.0f), 0.3f),
            WLegR = ReachLeg(new Vector3(0.22f, 0.12f, -0.30f), new Vector3(0.45f, 0.50f, -0.05f), 0.3f),
            WHandL = new Vector3(0.22f, 0.40f, 0.22f), WHandR = new Vector3(-0.22f, 0.40f, 0.22f),
        };
        // Collar-and-sleeve → toreando.
        static readonly PassMid CollarSleevePass = new PassMid
        {
            UPos = new Vector3(0f, 0.66f, -0.56f), UPitch = 0.50f, UYaw = 0f, UTorso = 0.80f,
            ULegR = AimLeg(new Vector3(0.24f, 0.38f, -0.34f), new Vector3(0.26f, 0.05f, -0.54f)),
            ULegL = ReachLeg(new Vector3(-0.30f, 0.05f, -0.46f), new Vector3(-0.34f, 0.60f, -0.11f)),
            UHandR = PassHand.KneeL, UHandL = PassHand.KneeR,
            WPos = new Vector3(0f, 0.18f, 0f), WPitch = -HalfPi - 0.12f, WYaw = 0f, WTorso = 0.25f,
            WLegL = ReachLeg(new Vector3(0.24f, 0.07f, -0.30f), new Vector3(0.32f, 0.60f, -0.05f)),
            WLegR = ReachLeg(new Vector3(-0.24f, 0.07f, -0.30f), new Vector3(-0.32f, 0.60f, -0.05f)),
            WHandL = new Vector3(0.22f, 0.40f, 0.22f), WHandR = new Vector3(-0.22f, 0.40f, 0.22f),
        };
        // Reverse De La Riva → knee slice.
        static readonly PassMid ReverseDlrPass = new PassMid
        {
            UPos = new Vector3(0f, 0.60f, -0.20f), UPitch = 0.25f, UYaw = 0f, UTorso = 0.65f,
            ULegR = ReachLeg(new Vector3(0.28f, 0.07f, -0.02f), new Vector3(-0.05f, 0.40f, 0.30f)),
            ULegL = ReachLeg(new Vector3(-0.26f, 0.07f, -0.45f), new Vector3(-0.30f, 0.50f, 0.20f)),
            UHandR = PassHand.Collar, UHandL = PassHand.KneeR,
            WPos = new Vector3(0.03f, 0.16f, -0.05f), WPitch = -HalfPi - 0.05f, WYaw = 0f, WTorso = 0.40f,
            WLegL = ReachLeg(new Vector3(0.42f, 0.07f, -0.42f), new Vector3(1.05f, 0.35f, 0.37f), 0.2f),
            WLegR = ReachLeg(new Vector3(-0.10f, 0.30f, -0.42f), new Vector3(-0.10f, 1.00f, -0.20f), 0.2f),
            WHandL = FrameL, WHandR = FrameR,
        };
        // Half guard → cross-face pass.
        static readonly PassMid HalfGuardPass = new PassMid
        {
            UPos = new Vector3(-0.05f, 0.42f, -0.24f), UPitch = 0.45f, UYaw = 0f, UTorso = 0.85f,
            ULegR = AimLeg(new Vector3(0.36f, KneeOnMat, -0.19f), new Vector3(0.48f, 0.05f, -0.54f), 0.6f),
            ULegL = AimLeg(new Vector3(-0.20f, 0.22f, -0.02f), new Vector3(-0.10f, 0.10f, -0.34f), 0.6f),
            UHandR = PassHand.Head, UHandL = PassHand.KneeR,
            WPos = new Vector3(-0.02f, 0.16f, 0f), WPitch = -HalfPi - 0.05f, WYaw = 0.20f, WTorso = 0.20f,
            WLegL = ReachLeg(new Vector3(0.30f, 0.07f, -0.40f), new Vector3(0.45f, 0.45f, -0.10f)),
            WLegR = ReachLeg(new Vector3(-0.02f, 0.07f, -0.45f), new Vector3(-0.10f, 0.50f, -0.15f)),
            WHandL = new Vector3(0.20f, 0.36f, 0.30f), WHandR = new Vector3(-0.30f, 0.30f, 0.25f),
        };
        // X-guard → back step.
        static readonly PassMid XGuardPass = new PassMid
        {
            UPos = new Vector3(-0.10f, 0.55f, -0.15f), UPitch = 0.30f, UYaw = 1.0f, UTorso = 0.55f,
            ULegR = ReachLeg(new Vector3(-0.05f, 0.06f, -0.55f), new Vector3(0.0f, 0.50f, -0.20f)),
            ULegL = ReachLeg(new Vector3(-0.34f, 0.06f, -0.05f), new Vector3(-0.50f, 0.50f, 0.30f)),
            UHandR = PassHand.KneeL, UHandL = PassHand.KneeR,
            WPos = new Vector3(-0.02f, 0.16f, -0.06f), WPitch = -HalfPi - 0.10f, WYaw = 0f, WTorso = 0.30f,
            WLegL = ReachLeg(new Vector3(0.40f, 0.07f, -0.40f), new Vector3(0.50f, 0.50f, 0.0f), 0.2f),
            WLegR = ReachLeg(new Vector3(-0.05f, 0.25f, -0.40f), new Vector3(-0.15f, 0.90f, -0.10f), 0.2f),
            WHandL = FrameL, WHandR = FrameR,
        };
        // Single-leg X → knee slice.
        static readonly PassMid SingleXPass = new PassMid
        {
            UPos = new Vector3(0.06f, 0.58f, -0.20f), UPitch = 0.25f, UYaw = 0f, UTorso = 0.65f,
            ULegR = ReachLeg(new Vector3(0.26f, 0.07f, -0.06f), new Vector3(0.0f, 0.40f, 0.25f)),
            ULegL = ReachLeg(new Vector3(-0.28f, 0.07f, -0.40f), new Vector3(-0.30f, 0.50f, 0.20f)),
            UHandR = PassHand.KneeL, UHandL = PassHand.Collar,
            WPos = new Vector3(0.03f, 0.16f, -0.06f), WPitch = -HalfPi - 0.08f, WYaw = 0f, WTorso = 0.35f,
            WLegL = ReachLeg(new Vector3(0.42f, 0.07f, -0.40f), new Vector3(1.00f, 0.35f, 0.40f), 0.2f),
            WLegR = ReachLeg(new Vector3(-0.10f, 0.28f, -0.40f), new Vector3(-0.10f, 1.00f, -0.20f), 0.2f),
            WHandL = FrameL, WHandR = FrameR,
        };

        static Vector3 PassHandTarget(PassHand k, BodyFrames wf)
        {
            switch (k)
            {
                case PassHand.KneeL: return wf.KneeL + V(0f, 0.05f, 0f);
                case PassHand.KneeR: return wf.KneeR + V(0f, 0.05f, 0f);
                case PassHand.Collar: return wf.TorsoPos + wf.TorsoRot.MulV(V(-0.08f, 0.40f, 0.12f));
                case PassHand.Head: return wf.HeadPos + V(-0.12f, -0.02f, 0f);
                default: return wf.ShoulderR + V(0f, 0.05f, 0f);
            }
        }

        static LegPose PassLegPose(BodyPose pose, RigPlacement place, char side, PassLeg l) =>
            l.Aim ? LegAim(pose, place, side, l.A, l.B, l.Flex) : LegReach(pose, place, side, l.A, l.B, l.Flex);

        static ScenePoses GuardPass(float pass, ScenePoses basePoses, PassMid m, System.Func<float, ScenePoses> entry)
        {
            float a = Clamp01(pass);
            if (a >= 0.5f) return entry(a);
            RigPlacement B = BottomPlacement, T = TopPlacement;
            BodyPose w = basePoses.Bottom, u = basePoses.Top;
            u.PelvisX = m.UPos.x; u.PelvisY = m.UPos.y; u.PelvisZ = TopZ(m.UPos.z);
            u.PelvisPitch = m.UPitch; u.PelvisYaw = m.UYaw; u.PelvisRoll = 0f;
            u.TorsoPitch = m.UTorso; u.TorsoRoll = 0f;
            u.LegR = PassLegPose(u, T, 'R', m.ULegR);
            u.LegL = PassLegPose(u, T, 'L', m.ULegL);
            LiftClear(ref u, T);
            w.PelvisX = m.WPos.x; w.PelvisY = m.WPos.y; w.PelvisZ = m.WPos.z;
            w.PelvisPitch = m.WPitch; w.PelvisYaw = m.WYaw; w.PelvisRoll = 0f;
            w.TorsoPitch = m.WTorso; w.TorsoRoll = 0f;
            w.LegL = PassLegPose(w, B, 'L', m.WLegL);
            w.LegR = PassLegPose(w, B, 'R', m.WLegR);
            LiftClear(ref w, B);
            BodyFrames wf = ComputeBodyFrames(w, B);
            u.ArmR = ArmReach(u, T, 'R', PassHandTarget(m.UHandR, wf), 0.1f, 0.9f);
            u.ArmL = ArmReach(u, T, 'L', PassHandTarget(m.UHandL, wf), 0.1f, 0.9f);
            w.ArmL = ArmReach(w, B, 'L', m.WHandL, 0.25f, 0.4f);
            w.ArmR = ArmReach(w, B, 'R', m.WHandR, 0.25f, 0.4f);
            if (a <= 0.25f) return HandOver(basePoses, w, u, Smooth(a / 0.25f));
            ScenePoses e = entry(0.5f);
            return HandOver(new ScenePoses { Bottom = w, Top = u }, e.Bottom, e.Top, Smooth((a - 0.25f) / 0.25f));
        }

        // ---- More open guards: butterfly, collar-and-sleeve, reverse De La Riva ----

        // Where an instep hooks under a thigh: inside it, a little past half-way
        // to the knee. sx is the opponent's side (−1 = L, +1 = R).
        static Vector3 InsideThigh(BodyFrames uf, float sx)
        {
            Vector3 knee = sx < 0f ? uf.KneeL : uf.KneeR;
            return V3Lerp(HipWorld(uf, sx), knee, 0.55f) + V(-sx * 0.05f, 0.0f, 0.02f);
        }

        // Butterfly guard and the butterfly sweep to the held-sleeve (+x) side.
        public static ScenePoses ComputeButterflyGuardPoses(float tMs, float sweep = 0f, float pass = 0f)
        {
            if (pass > 0f) return GuardPass(pass, ComputeButterflyGuardPoses(tMs), ButterflyPass, p => KneelGuardPass(tMs, p, true));
            float a = Clamp01(sweep);
            float[] K = OpenSweepStops;
            RigPlacement B = BottomPlacement, T = TopPlacement;
            BodyPose w = NeutralDraft(BreathOscillator(tMs, 0.5f), KneelLeg(0.44f));
            BodyPose u = NeutralDraft(BreathOscillator(tMs, 0.45f, Mathf.PI * 0.6f), KneelLeg(0.44f));

            u.PelvisX = Keyed(a, K, 0f, 0.12f, 0.44f, 0.48f);
            u.PelvisY = Keyed(a, K, 0.46f, 0.52f, 0.22f, 0.17f);
            float uz = Keyed(a, K, -0.45f, -0.42f, -0.45f, -0.45f);
            u.PelvisZ = TopZ(uz);
            u.PelvisPitch = Keyed(a, K, 0.15f, 0.30f, 0.10f, 0.0f);
            u.PelvisRoll = Keyed(a, K, 0f, -0.45f, -1.30f, -1.42f);
            u.TorsoPitch = Keyed(a, K, 0.35f, 0.55f, 0.25f, 0.05f);
            u.HeadPitch = 0.3f;
            u.LegR = LegAim(u, T, 'R',
                Keyed3(a, K, V(0.26f, KneeOnMat, uz + 0.05f), V(0.28f, KneeOnMat, uz + 0.05f), V(0.34f, 0.07f, uz + 0.26f), V(0.36f, 0.07f, uz + 0.26f)),
                Keyed3(a, K, V(0.24f, 0.04f, uz - 0.31f), V(0.26f, 0.04f, uz - 0.31f), V(0.10f, 0.05f, uz + 0.06f), V(0.10f, 0.05f, uz + 0.06f)), 0.6f);
            u.LegL = LegAim(u, T, 'L',
                Keyed3(a, K, V(-0.26f, KneeOnMat, uz + 0.05f), V(-0.16f, 0.34f, uz + 0.14f), V(0.22f, 0.30f, uz + 0.32f), V(0.22f, 0.30f, uz + 0.32f)),
                Keyed3(a, K, V(-0.24f, 0.04f, uz - 0.31f), V(-0.20f, 0.30f, uz - 0.22f), V(-0.02f, 0.22f, uz + 0.06f), V(-0.02f, 0.22f, uz + 0.06f)), 0.6f);
            LiftClear(ref u, T);
            u.ArmR = ArmReach(u, T, 'R',
                Keyed3(a, K, V(0.30f, 0.45f, -0.12f), V(0.44f, 0.28f, -0.06f), V(1.52f, 0.06f, uz + 0.20f), V(1.66f, 0.05f, uz + 0.10f)), 0.1f, 0.3f);
            u.ArmL = ArmReach(u, T, 'L',
                Keyed3(a, K, V(-0.26f, 0.665f, -0.02f), V(-0.20f, 0.66f, 0.06f), V(0.60f, 0.05f, uz + 0.62f), V(0.60f, 0.05f, uz + 0.62f)), 0.1f, 0.3f);
            BodyFrames uf = ComputeBodyFrames(u, T);

            float wx = Keyed(a, K, 0f, 0.16f, 0.32f, 0.74f);
            float wz = Keyed(a, K, 0.10f, 0.08f, -0.06f, -0.18f);
            w.PelvisX = wx;
            w.PelvisY = Keyed(a, K, 0.16f, 0.16f, 0.24f, 0.42f) + Mathf.Sin(Mathf.PI * Clamp01((a - 0.65f) / 0.35f)) * 0.05f;
            w.PelvisZ = wz;
            w.PelvisPitch = Keyed(a, K, -0.15f, -0.55f, -0.50f, 0.30f);
            w.PelvisRoll = Keyed(a, K, 0f, 1.05f, 0.90f, 0f); // down onto the +x shoulder
            w.TorsoRoll = Keyed(a, K, -0.30f, -0.20f, 0f, 0f); // head beside the chest on the underhook side
            w.TorsoPitch = Keyed(a, K, 0.45f, 0.25f, 0.25f, 0.45f);
            w.HeadPitch = 0.35f;
            w.LegL = LegReach(w, B, 'L',
                Keyed3(a, K, InsideThigh(uf, 1f), InsideThigh(uf, 1f), V(wx + 0.25f, 0.05f, wz - 0.30f), V(wx + 0.17f, 0.04f, wz + 0.32f)),
                Keyed3(a, K, V(0.70f, 0.30f, -0.05f), V(0.75f, 0.25f, -0.05f), V(wx + 0.45f, 0.50f, wz - 0.10f), V(wx + 0.20f, 0.0f, wz - 0.50f)),
                Keyed(a, K, 0.9f, 0.9f, 0.3f, 0.6f));
            w.LegR = LegReach(w, B, 'R',
                Keyed3(a, K, InsideThigh(uf, -1f), InsideThigh(uf, -1f), V(wx - 0.05f, 0.30f, wz - 0.42f), V(wx - 0.17f, 0.04f, wz + 0.32f)),
                Keyed3(a, K, V(-0.70f, 0.30f, -0.05f), V(-0.60f, 0.50f, -0.05f), V(wx - 0.50f, 0.50f, wz - 0.20f), V(wx - 0.20f, 0.0f, wz - 0.50f)),
                Keyed(a, K, 0.9f, 0.9f, 0.3f, 0.6f));
            LiftClear(ref w, B);

            Vector3 back = uf.TorsoPos + uf.TorsoRot.MulV(V(-0.145f, 0.26f, -0.05f));
            Vector3 pinShoulder = uf.TorsoPos + uf.TorsoRot.MulV(V(-0.10f, 0.36f, 0.14f));
            Vector3 pinHip = uf.PelvisPos + uf.PelvisRot.MulV(V(-0.12f, 0.05f, 0.12f));
            w.ArmL = ArmReach(w, B, 'L', V3Lerp(uf.HandR, pinShoulder, Smooth((a - 0.45f) / 0.35f)), 0.2f, 0.9f);
            w.ArmR = ArmReach(w, B, 'R', V3Lerp(back, pinHip, Smooth((a - 0.55f) / 0.35f)), 0.2f, 0.9f);
            return new ScenePoses { Bottom = w, Top = u };
        }

        // Collar-and-sleeve guard on an opponent in combat base → triangle.
        public static ScenePoses ComputeCollarSleeveGuardPoses(float tMs, float tri = 0f, float pass = 0f)
        {
            if (pass > 0f) return GuardPass(pass, ComputeCollarSleeveGuardPoses(tMs), CollarSleevePass, p => KneelGuardPass(tMs, p, false));
            float a = Clamp01(tri);
            float s = Smooth(a / 0.45f);
            RigPlacement B = BottomPlacement, T = TopPlacement;
            BodyPose w = NeutralDraft(BreathOscillator(tMs, 0.5f), KneelLeg(0.44f));
            BodyPose u = NeutralDraft(BreathOscillator(tMs, 0.45f, Mathf.PI * 0.6f), KneelLeg(0.44f));

            u.PelvisY = Lerp(0.50f, 0.45f, s);
            float uz = Lerp(-0.45f, -0.56f, s);
            u.PelvisZ = TopZ(uz);
            u.PelvisPitch = Lerp(0.35f, 0.42f, s);
            u.TorsoPitch = Lerp(0.90f, 0.60f, s);
            u.HeadPitch = 0.3f;
            u.LegR = LegAim(u, T, 'R', CbKnee(0f, uz), CbShin(0f, uz), 0.6f);
            u.LegL = LegReach(u, T, 'L', CbFoot(0f, uz), CbHint(0f, uz), 0f);
            LiftClear(ref u, T);
            u.ArmR = ArmReach(u, T, 'R', V3Lerp(V(0.26f, 0.34f, 0.15f), V(-0.10f, 0.36f, 0.24f), s), 0.1f, 0.3f);
            u.ArmL = ArmReach(u, T, 'L', V3Lerp(V(-0.26f, 0.36f, -0.10f), V(-0.42f, 0.03f, -0.25f), s), 0.1f, 0.3f);
            BodyFrames uf = ComputeBodyFrames(u, T);

            w.PelvisY = Lerp(0.20f, 0.26f, s);
            w.PelvisPitch = -Mathf.PI / 2f - Lerp(0.05f, 0.30f, s);
            w.PelvisRoll = 0.12f * s;
            w.TorsoPitch = Lerp(0.70f, 0.20f, s);
            w.HeadPitch = Lerp(0.35f, 0.5f, s);
            Vector3 nape = (uf.ShoulderL + uf.ShoulderR) * 0.5f + uf.TorsoRot.MulV(V(0f, 0.06f, -0.09f));
            Vector3 farHip = HipWorld(uf, -1f) + V(-0.01f, 0.08f, 0.13f);
            w.LegR = LegReach(w, B, 'R',
                Keyed3(s, HalfStops, farHip, uf.ShoulderL + V(-0.10f, 0.20f, 0.04f), nape + V(0.22f, 0.04f, -0.06f)),
                Keyed3(s, HalfStops, V(-0.42f, 0.68f, 0.045f), V(-0.50f, 0.80f, 0.10f), nape + V(-0.14f, 0.05f, -0.07f)),
                0.4f * s);
            w.LegL = LegReach(w, B, 'L',
                V3Lerp(SoleOn(uf.BicepR), uf.PelvisPos + V(0.14f, 0.02f, 0.14f), s),
                V3Lerp(V(0.50f, 0.60f, 0.10f), V(0.42f, 0.50f, -0.20f), s), -0.3f * s);
            LiftClear(ref w, B);
            Vector3 collar = uf.TorsoPos + uf.TorsoRot.MulV(V(-0.10f, 0.50f, 0.08f));
            Vector3 crown = uf.HeadPos + V(0f, 0.07f, -0.02f);
            w.ArmL = ArmReach(w, B, 'L', uf.HandR, 0.25f, 0.9f);
            w.ArmR = ArmReach(w, B, 'R', V3Lerp(collar, crown + V(-0.05f, 0f, 0f), s), 0.25f, 0.9f);

            FinishPoses fin = ComputeFinishPoses(FinishKind.Triangle, tMs, new FinishStage { Lock = Clamp01((a - 0.5f) / 0.5f) });
            return HandOver(new ScenePoses { Bottom = w, Top = u }, fin.Bottom, fin.Top, Smooth((a - 0.45f) / 0.25f));
        }

        // Reverse De La Riva on a standing opponent and its sweep backward.
        public static ScenePoses ComputeReverseDlrGuardPoses(float tMs, float sweep = 0f, float pass = 0f)
        {
            if (pass > 0f) return GuardPass(pass, ComputeReverseDlrGuardPoses(tMs), ReverseDlrPass, p => ComputeDlrGuardPoses(tMs, 0f, p));
            float a = Clamp01(sweep);
            float[] K = DlrSweepStops;
            RigPlacement B = BottomPlacement, T = TopPlacement;
            BodyPose w = NeutralDraft(BreathOscillator(tMs, 0.5f), KneelLeg(0.44f));
            BodyPose u = NeutralDraft(BreathOscillator(tMs, 0.45f, Mathf.PI * 0.6f), KneelLeg(0.44f));

            u.PelvisY = Keyed(a, K, 0.76f, 0.58f, 0.17f, 0.16f);
            float uz = Keyed(a, K, -0.20f, -0.46f, -0.74f, -0.80f);
            u.PelvisZ = TopZ(uz);
            u.PelvisPitch = Keyed(a, K, 0.10f, -0.25f, -0.85f, -1.35f);
            u.TorsoPitch = Keyed(a, K, 0.55f, 0.50f, 0.40f, 0.15f);
            u.HeadPitch = 0.3f;
            Vector3 heldFoot = Keyed3(a, K, V(0.28f, 0.07f, -0.02f), V(0.28f, 0.08f, -0.04f), V(0.28f, 0.22f, -0.16f), V(0.30f, 0.46f, -0.42f));
            u.LegR = LegReach(u, T, 'R', heldFoot,
                Keyed3(a, K, V(0.30f, 0.50f, 0.50f), V(0.36f, 0.60f, uz + 0.50f), V(0.45f, 0.80f, uz + 0.50f), V(0.45f, 0.80f, uz + 0.50f)), 0f);
            u.LegL = LegReach(u, T, 'L',
                Keyed3(a, K, V(-0.24f, 0.07f, -0.45f), V(-0.28f, 0.07f, -0.72f), V(-0.34f, 0.08f, -0.28f), V(-0.36f, 0.08f, -0.26f)),
                Keyed3(a, K, V(-0.28f, 0.50f, 0.20f), V(-0.34f, 0.60f, uz + 0.50f), V(-0.40f, 0.70f, uz + 0.50f), V(-0.40f, 0.70f, uz + 0.50f)), 0f);
            LiftClear(ref u, T);
            BodyFrames uf = ComputeBodyFrames(u, T);

            float wx = Keyed(a, K, 0.06f, 0.04f, 0.08f, 0.14f);
            float wz = Keyed(a, K, -0.10f, -0.20f, -0.26f, -0.46f);
            w.PelvisX = wx;
            w.PelvisY = Keyed(a, K, 0.18f, 0.24f, 0.20f, 0.42f) + Mathf.Sin(Mathf.PI * Clamp01((a - 0.7f) / 0.3f)) * 0.06f;
            w.PelvisZ = wz;
            w.PelvisPitch = Keyed(a, K, -Mathf.PI / 2f - 0.10f, -Mathf.PI / 2f - 0.30f, -0.50f, 0.12f);
            w.TorsoPitch = Keyed(a, K, 0.55f, 0.35f, 0.40f, 0.35f);
            w.HeadPitch = 0.35f;
            Vector3 hook = uf.KneeR + V(0f, 0.11f, 0.02f);
            Vector3 hipPush = HipWorld(uf, 1f) + V(0.075f, 0.055f, -0.03f);
            w.LegR = LegReach(w, B, 'R',
                Keyed3(a, K, hook, hook, V(-0.24f, 0.05f, wz - 0.10f), V(wx - 0.22f, 0.05f, wz - 0.32f)),
                Keyed3(a, K, V(-0.50f, 0.45f, -0.10f), V(-0.50f, 0.50f, -0.20f), V(-0.50f, 0.50f, wz - 0.10f), V(wx - 0.24f, 0.70f, wz - 0.35f)),
                Keyed(a, K, 0.9f, 0.9f, 0.2f, 0.2f));
            w.LegL = LegReach(w, B, 'L',
                Keyed3(a, K, hipPush, hipPush, V(wx + 0.22f, 0.05f, wz + 0.10f), V(wx + 0.17f, 0.04f, wz + 0.30f)),
                Keyed3(a, K, V(0.90f, 0.60f, 0.30f), V(0.90f, 0.60f, 0.20f), V(0.70f, 0.40f, -0.30f), V(wx + 0.17f, 0.0f, wz - 0.45f)),
                Keyed(a, K, 0f, -0.2f, 0.2f, 0.6f));
            LiftClear(ref w, B);
            BodyFrames wf = ComputeBodyFrames(w, B);

            u.ArmL = ArmReach(u, T, 'L',
                Keyed3(a, K, wf.KneeR + V(0f, 0.05f, 0f), V(-0.30f, 0.50f, uz + 0.35f), V(-0.32f, 0.04f, uz - 0.32f), V(-0.34f, 0.04f, uz - 0.30f)), 0.1f, 0.3f);
            u.ArmR = ArmReach(u, T, 'R',
                Keyed3(a, K, wf.KneeL + V(0f, 0.06f, 0f), V(0.40f, 0.50f, uz + 0.35f), V(0.42f, 0.04f, uz - 0.32f), V(0.44f, 0.04f, uz - 0.30f)), 0.1f, 0.3f);

            w.ArmL = ArmReach(w, B, 'L', heldFoot + V(0.02f, 0.05f, 0.02f), 0.2f, 0.95f);
            Vector3 kneeGrip = uf.KneeR + V(-0.06f, -0.02f, 0.05f);
            w.ArmR = ArmReach(w, B, 'R',
                a <= 0.7f
                    ? Keyed3(a, K, kneeGrip, kneeGrip, V(-0.36f, 0.04f, -0.10f), V(-0.36f, 0.04f, -0.10f))
                    : V3Lerp(V(-0.36f, 0.04f, -0.10f), uf.KneeR + V(-0.05f, 0.08f, 0.05f), Smooth((a - 0.75f) / 0.25f)),
                0.2f, 0.85f, V(wx - 1.0f, 0.60f, wz + 0.20f));
            return new ScenePoses { Bottom = w, Top = u };
        }
    }
}
