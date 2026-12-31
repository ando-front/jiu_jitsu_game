// PURE — positions beyond the closed guard: standing, back control, the
// opponent's mount, knee on belly, half guard, turtle, the double-leg
// takedown and the bridge-and-roll escape. Ported from pose.ts
// ("More positions"). Same method as the finish tableaux: place the two
// pelvises / torsos, then solve every limb to a world target. Each takes a
// stage so a technique can be walked through it (BJJSequences.cs).
//
// Checked number-for-number against the TypeScript reference by
// tools/csharp_check (Tests/EditMode/Golden/pose_golden.json).

using UnityEngine;

namespace BJJSimulator.Platform
{
    public static partial class BJJPose
    {
        // Which rig side is on the world +x side of the body right now.
        static char PlusXSide(BodyPose pose, RigPlacement place)
        {
            BodyFrames fr = ComputeBodyFrames(pose, place);
            return HipWorld(fr, 1f).x >= HipWorld(fr, -1f).x ? 'R' : 'L';
        }
        static char Other(char side) => side == 'L' ? 'R' : 'L';
        static void SetLeg(ref BodyPose p, char side, LegPose leg) { if (side == 'L') p.LegL = leg; else p.LegR = leg; }
        static void SetArm(ref BodyPose p, char side, ArmPose arm) { if (side == 'L') p.ArmL = arm; else p.ArmR = arm; }
        static ArmPose GetArm(BodyPose p, char side) => side == 'L' ? p.ArmL : p.ArmR;
        static float SignOrOne(float v) => v < 0f ? -1f : 1f;

        static BodyPose NeutralDraft(float breath, LegPose legs) => new BodyPose
        {
            PelvisY = 0.44f, TorsoPitch = 0.15f, HeadPitch = 0.2f, Breath = breath,
            ArmL = MkArm(0f, 0f, 0f, 0f), ArmR = MkArm(0f, 0f, 0f, 0f),
            LegL = legs, LegR = legs,
        };

        static void LiftClear(ref BodyPose pose, RigPlacement place)
        {
            float sunk = 0.04f - LowestJointY(pose, place);
            if (sunk > 0f) pose.PelvisY += sunk;
        }

        // Guard pull. 0 = both standing with collar-and-sleeve grips; ~0.35 = a
        // foot on the opponent's hip; ~0.75 = sat down, dragging them to their
        // knees; 1 = on the back with the legs closing — the closed guard.
        public static ScenePoses ComputeGuardPullPoses(float tMs, float pull = 0f)
        {
            float p = Clamp01(pull);
            float down = Smooth(p);
            float kneel = Smooth((p - 0.35f) / 0.65f);
            RigPlacement B = BottomPlacement, T = TopPlacement;
            BodyPose w = NeutralDraft(BreathOscillator(tMs, 0.45f), KneelLeg(0.44f));
            BodyPose u = NeutralDraft(BreathOscillator(tMs, 0.4f, Mathf.PI * 0.6f), KneelLeg(0.44f));

            u.PelvisY = Lerp(0.86f, 0.44f, kneel);
            float uz = -0.35f; // tie-up distance: close enough to hold collar and sleeve
            u.PelvisZ = TopZ(uz);
            u.TorsoPitch = Lerp(0.18f, 0.50f, down);
            u.HeadPitch = 0.35f;
            for (int i = 0; i < 2; i++)
            {
                float sx = i == 0 ? -1f : 1f;
                char side = i == 0 ? 'L' : 'R';
                SetLeg(ref u, side, LegReach(u, T, side,
                    V(sx * 0.18f, Lerp(0.07f, 0.04f, kneel), uz + Lerp(-0.03f, -0.36f, kneel)),
                    V(sx * 0.22f, 0.30f, uz + 0.5f), Lerp(0f, 0.6f, kneel)));
            }

            // Sit first, then roll back; the hips lift again only as the legs lock.
            float lockUp = Smooth((p - 0.75f) / 0.25f);
            w.PelvisY = Lerp(0.86f, 0.17f, Smooth(p / 0.6f)) + lockUp * 0.15f;
            w.PelvisZ = Lerp(0.37f, 0f, p);
            w.PelvisPitch = Lerp(0f, -Mathf.PI / 2f + SupineLockedPitch, Smooth((p - 0.3f) / 0.7f));
            w.TorsoPitch = Lerp(0.12f, 0.25f, p);
            w.HeadPitch = 0.4f;
            BodyFrames uf = ComputeBodyFrames(u, T);
            char first = PlusXSide(w, B) == 'R' ? 'L' : 'R'; // the −x leg goes to the hip first
            char second = Other(first);
            Vector3 behindP = V(0.05f, uf.PelvisPos.y + 0.05f, uf.PelvisPos.z - 0.12f);
            Vector3 behindM = V(-0.05f, uf.PelvisPos.y + 0.05f, uf.PelvisPos.z - 0.12f);
            float toHip = Smooth((p - 0.12f) / 0.3f);
            float wrap1 = Smooth((p - 0.7f) / 0.3f);
            float wrap2 = Smooth((p - 0.55f) / 0.45f);
            SetLeg(ref w, first, LegReach(w, B, first,
                V3Lerp(V3Lerp(V(-0.16f, 0.07f, w.PelvisZ + 0.02f), uf.PelvisPos + V(-0.13f, 0f, 0.14f), toHip), behindP, wrap1),
                V(-0.42f, w.PelvisY + 0.25f, (w.PelvisZ + uz) / 2f), Lerp(0f, 0.55f, wrap1)));
            SetLeg(ref w, second, LegReach(w, B, second,
                V3Lerp(V(0.16f, 0.07f, w.PelvisZ - 0.02f), behindM, wrap2),
                V(0.42f, w.PelvisY + 0.25f, (w.PelvisZ + uz) / 2f), Lerp(0f, 0.55f, wrap2)));

            BodyFrames wf = ComputeBodyFrames(w, B);
            for (int i = 0; i < 2; i++)
            {
                char side = i == 0 ? 'L' : 'R';
                Vector3 sh = i == 0 ? wf.ShoulderL : wf.ShoulderR;
                Vector3 lapel = V(sh.x * 0.5f, sh.y - 0.06f, sh.z - 0.12f);
                Vector3 hipPost = wf.PelvisPos + V(SignOrZero(uf.ShoulderL.x) * (i == 0 ? 0.26f : -0.26f), 0.12f, -0.03f);
                SetArm(ref u, side, ArmReach(u, T, side, V3Lerp(lapel, hipPost, down), 0.1f, Lerp(0.9f, 0.3f, down)));
            }
            BodyFrames uf2 = ComputeBodyFrames(u, T);
            char collarSide = PlusXSide(w, B);
            GripZoneAnchor(GripZone.CollarR, uf2, out Vector3 collar);
            SetArm(ref w, collarSide, ArmReach(w, B, collarSide, collar, 0.2f, 0.95f));
            SetArm(ref w, Other(collarSide), ArmReach(w, B, Other(collarSide), uf2.HandL, 0.2f, 0.95f));
            return new ScenePoses { Bottom = w, Top = u };
        }

        // Back control. Both sit facing the same way, the attacker (guard-player
        // rig) behind with both hooks in. choke 0 = seatbelt; 1 = the choking arm
        // round the neck, the other hand behind the head. tight leans both back.
        public static ScenePoses ComputeBackControlPoses(float tMs, float choke = 0f, float tight = 0f)
        {
            float c = Smooth(choke);
            float g = Smooth(tight);
            RigPlacement B = BottomPlacement, T = TopPlacement;
            float breathA = BreathOscillator(tMs, 0.5f);
            float breathD = BreathOscillator(tMs, 0.6f, Mathf.PI * 0.6f);
            BodyPose d = NeutralDraft(breathD, KneelLeg(0.44f)); // defender, in front
            BodyPose a = NeutralDraft(breathA, KneelLeg(0.44f)); // attacker, behind

            d.PelvisY = 0.15f;
            d.PelvisZ = TopZ(-0.05f);
            d.PelvisPitch = -0.28f - g * 0.12f;
            d.TorsoPitch = 0.30f - c * 0.18f; // pulled back onto the chest as the arm goes in
            d.HeadPitch = 0.45f - c * 0.25f;
            d.TorsoTremor = c * 0.3f + g * 0.3f;
            for (int i = 0; i < 2; i++)
            {
                float sx = i == 0 ? -1f : 1f;
                char side = i == 0 ? 'L' : 'R';
                SetLeg(ref d, side, LegReach(d, T, side, V(sx * 0.24f, 0.06f, 0.60f), V(sx * 0.28f, 0.60f, 0.25f)));
            }

            a.PelvisY = 0.16f;
            a.PelvisZ = -0.33f - c * 0.02f; // closes chest to back for the choke
            // Seated facing +z, leaning back: a half-turn of roll and the pitch
            // carried past upright (see the omoplata turn). Do not normalise.
            a.PelvisPitch = -Mathf.PI + 0.28f + g * 0.14f;
            a.PelvisRoll = Mathf.PI;
            a.TorsoPitch = 0.38f + c * 0.02f;
            a.TorsoRoll = c * 0.05f;
            a.HeadPitch = 0.25f;
            BodyFrames df = ComputeBodyFrames(d, T);
            char px = PlusXSide(a, B);
            for (int i = 0; i < 2; i++)
            {
                char side = i == 0 ? px : Other(px);
                float sx = i == 0 ? 1f : -1f;
                SetLeg(ref a, side, LegReach(a, B, side, V(sx * 0.11f, 0.26f, 0.19f), V(sx * 0.42f, 0.40f, -0.05f), -0.3f));
            }
            Vector3 chest = df.TorsoPos + df.TorsoRot.MulV(V(0f, 0.30f, 0.15f));
            Vector3 farShoulder = df.ShoulderL.x < df.ShoulderR.x ? df.ShoulderL : df.ShoulderR;
            Vector3 occiput = df.HeadPos + df.TorsoRot.MulV(V(0.03f, -0.03f, -0.11f));
            // The choking arm wraps the neck: elbow under the chin, hand round
            // to the far side of the neck.
            Vector3 underChin = df.HeadPos + df.TorsoRot.MulV(V(0.02f, -0.14f, 0.14f));
            Vector3 farNeck = V3Lerp(farShoulder, df.HeadPos + df.TorsoRot.MulV(V(-0.10f, -0.13f, 0.0f)), 0.7f);
            Vector3 nearShoulder = df.ShoulderL.x < df.ShoulderR.x ? df.ShoulderR : df.ShoulderL;
            Vector3 overPole = nearShoulder + df.TorsoRot.MulV(V(0.01f, 0.15f, 0.01f));
            Vector3 underPole = farShoulder + df.TorsoRot.MulV(V(-0.17f, -0.17f, 0.07f));
            ArmPose seatbelt = ArmReach(a, B, px, chest + V(0.01f, 0f, 0f), 0.2f + g * 0.4f, 0.95f, overPole);
            ArmPose wrapped = ArmReach(a, B, px, farNeck, 0.2f + g * 0.4f, 0.95f, underChin);
            SetArm(ref a, px, LerpArm(seatbelt, wrapped, c));
            SetArm(ref a, Other(px), ArmReach(a, B, Other(px), V3Lerp(chest + V(0.02f, 0.02f, 0.055f), occiput, c), 0.2f + g * 0.3f, Lerp(0.95f, 0.3f, c), underPole));
            Vector3 throat = df.HeadPos + df.TorsoRot.MulV(V(0f, -0.13f, 0.09f));
            for (int i = 0; i < 2; i++)
            {
                float sx = i == 0 ? -1f : 1f;
                char side = i == 0 ? 'L' : 'R';
                SetArm(ref d, side, ArmReach(d, T, side, V3Lerp(chest + V(sx * 0.05f, 0.02f, 0.03f), throat + V(sx * 0.07f, 0f, 0.02f), c), 0.3f + g * 0.4f, 0.9f));
            }
            return new ScenePoses { Bottom = a, Top = d };
        }

        // The opponent's mount, reached from side control. mount 0 = side
        // control; ~0.5 = the knee sliding across the belly; 1 = astride.
        // deep 0..1 drops the chest for the collar choke.
        public static ScenePoses ComputeOpponentMountPoses(float tMs, float mount = 1f, float deep = 0f)
        {
            float m = Clamp01(mount);
            float e = Smooth(m);
            float dp = Smooth(deep);
            RigPlacement B = BottomPlacement, T = TopPlacement;
            BodyPose under = ComputeSideControlBottomPose(tMs);
            BodyPose over = ComputeSideControlTopPose(tMs, 1f);
            float arc = Mathf.Sin(Mathf.PI * m);
            over.PelvisX = Lerp(-0.44f, 0f, e);
            over.PelvisY = Lerp(0.38f, 0.39f, e) + arc * 0.10f - dp * 0.03f;
            over.PelvisZ = TopZ(Lerp(0.28f, 0.12f, e));
            over.PelvisPitch = Lerp(Mathf.PI / 2f, 0.35f, e) + dp * 0.45f;
            over.PelvisRoll = Lerp(-Mathf.PI / 2f, 0f, e);
            over.TorsoPitch = Lerp(0.12f, 0.40f, e) + dp * 0.35f;
            over.HeadPitch = Lerp(-0.25f, 0.35f, e);
            over.HeadYaw = Lerp(0.35f, 0f, e);
            Vector3 crossKnee = V3Lerp(V(-0.26f, 0.06f, 0.02f), V(0.30f, KneeOnMat, 0.24f), e) + V(0f, arc * 0.30f, 0f);
            over.LegR = LegAim(over, T, 'R', crossKnee, crossKnee + V3Lerp(V(-0.34f, -0.01f, -0.02f), V(-0.04f, -0.01f, -0.36f), e), 0.6f);
            Vector3 nearKnee = V3Lerp(V(-0.77f, 0.08f, 0.46f), V(-0.30f, KneeOnMat, 0.24f), e);
            over.LegL = LegAim(over, T, 'L', nearKnee, nearKnee + V3Lerp(V(-0.36f, -0.04f, 0.03f), V(0.04f, -0.01f, -0.36f), e), Lerp(-0.5f, 0.6f, e));
            LiftClear(ref over, T);

            BodyFrames uf = ComputeBodyFrames(under, B);
            Vector3 collarP = uf.TorsoPos + uf.TorsoRot.MulV(V(0.06f, 0.44f, 0.11f));
            Vector3 collarM = uf.TorsoPos + uf.TorsoRot.MulV(V(-0.06f, 0.44f, 0.11f));
            over.ArmL = ArmReach(over, T, 'L', V3Lerp(V(0.14f, 0.15f, 0.64f), collarP, e), dp * 0.4f, 0.95f);
            over.ArmR = LerpArm(
                ArmReach(over, T, 'R', V3Lerp(SideHipHand, collarM, e), dp * 0.4f, Lerp(0.3f, 0.95f, e), SideHipElbow),
                ArmReach(over, T, 'R', V3Lerp(SideHipHand, collarM, e), dp * 0.4f, Lerp(0.3f, 0.95f, e)), e);
            BodyFrames of = ComputeBodyFrames(over, T);
            for (int i = 0; i < 2; i++)
            {
                char side = i == 0 ? 'L' : 'R';
                Vector3 sh = i == 0 ? uf.ShoulderL : uf.ShoulderR;
                float sx = sh.x == 0f ? 1f : SignOrZero(sh.x);
                Vector3 frame = of.PelvisPos + V(sx * 0.05f, 0.10f, 0.175f);
                Vector3 elbowPush = of.TorsoPos + of.TorsoRot.MulV(V(sx * 0.20f, 0.30f, 0.10f));
                ArmPose solved = ArmReach(under, B, side, V3Lerp(frame, elbowPush, dp), 0.2f + dp * 0.3f, 0.7f);
                SetArm(ref under, side, LerpArm(GetArm(under, side), solved, e));
            }
            under.TorsoTremor = dp * 0.4f;
            return new ScenePoses { Bottom = under, Top = over };
        }

        // Americana from side control. pin 0 = side control; 0.5 = the far wrist
        // pinned beside the head; 1 = the other hand threaded onto its own
        // wrist. crank 0..1 slides the wrist down toward the hip.
        public static ScenePoses ComputeAmericanaPoses(float tMs, float pin = 0f, float crank = 0f)
        {
            RigPlacement B = BottomPlacement, T = TopPlacement;
            float pinned = Smooth(pin / 0.5f);
            float threaded = Smooth((pin - 0.45f) / 0.55f);
            float cr = Smooth(crank);
            BodyPose under = ComputeSideControlBottomPose(tMs);
            BodyPose over = ComputeSideControlTopPose(tMs, 1f);
            over.TorsoTremor = cr * 0.3f;
            under.TorsoTremor = cr * 0.5f;
            under.HeadYaw = -0.4f * pinned;
            char far = PlusXSide(under, B);
            BodyFrames uf = ComputeBodyFrames(under, B);
            Vector3 frameHand = far == 'L' ? uf.HandL : uf.HandR;
            Vector3 wrist = V3Lerp(V3Lerp(frameHand, V(0.50f, 0.05f, 0.68f), pinned), V(0.54f, 0.05f, 0.46f), cr);
            SetArm(ref under, far, ArmReach(under, B, far, wrist, 0.2f + cr * 0.5f, 0.8f));
            over.ArmL = ArmReach(over, T, 'L', V3Lerp(V(0.14f, 0.15f, 0.64f), wrist + V(0f, 0.04f, 0f), pinned), 0.2f + cr * 0.3f, 0.95f);
            over.ArmR = LerpArm(
                ArmReach(over, T, 'R', V3Lerp(SideHipHand, wrist + V(-0.05f, 0.05f, -0.05f), threaded), 0.2f + cr * 0.3f, Lerp(0.3f, 0.95f, threaded), SideHipElbow),
                ArmReach(over, T, 'R', V3Lerp(SideHipHand, wrist + V(-0.05f, 0.05f, -0.05f), threaded), 0.2f + cr * 0.3f, Lerp(0.3f, 0.95f, threaded)), threaded);
            return new ScenePoses { Bottom = under, Top = over };
        }

        // Knee on belly, reached from side control. 0 = side control; 1 = the
        // shin across the belly, the other leg posted wide, torso upright.
        public static ScenePoses ComputeKneeOnBellyPoses(float tMs, float kob = 1f)
        {
            float e = Smooth(kob);
            RigPlacement B = BottomPlacement, T = TopPlacement;
            BodyPose under = ComputeSideControlBottomPose(tMs);
            BodyPose over = ComputeSideControlTopPose(tMs, 1f);
            over.PelvisX = Lerp(-0.44f, -0.20f, e);
            float kobArc = Mathf.Sin(Mathf.PI * e);
            over.PelvisX -= 0.025f * kobArc;
            over.PelvisY = Lerp(0.38f, 0.52f, e) + 0.14f * kobArc;
            over.PelvisZ = TopZ(Lerp(0.28f, 0.10f, e));
            over.PelvisPitch = Lerp(Mathf.PI / 2f, 0.45f, e);
            over.PelvisRoll = Lerp(-Mathf.PI / 2f, 0f, e);
            over.PelvisYaw = 0.45f * e;
            over.TorsoPitch = Lerp(0.12f, 0.62f, e);
            over.HeadPitch = Lerp(-0.25f, 0.45f, e);
            over.HeadYaw = Lerp(0.35f, 0.2f, e);
            Vector3 knee = V3Lerp(V(-0.26f, 0.06f, 0.02f), V(0.16f, 0.29f, 0.25f), e) + V(0.10f * kobArc, 0.055f * kobArc, -0.055f * kobArc);
            over.LegR = LegAim(over, T, 'R', knee, V3Lerp(V(-0.60f, 0.05f, 0f), V(-0.24f, 0.225f, 0.02f), e), Lerp(0.6f, 0.3f, e));
            over.LegL = LegReach(over, T, 'L', V3Lerp(V(-1.13f, 0.04f, 0.49f), V(-0.70f, 0.06f, -0.22f), e), V(-0.75f, 0.55f, 0.20f), Lerp(-0.5f, 0f, e));
            LiftClear(ref over, T);
            BodyFrames uf = ComputeBodyFrames(under, B);
            over.ArmL = ArmReach(over, T, 'L', V3Lerp(V(0.14f, 0.15f, 0.64f), uf.TorsoPos + uf.TorsoRot.MulV(V(0.05f, 0.44f, 0.11f)), e), 0.1f, 0.95f);
            over.ArmR = ArmReach(over, T, 'R', V3Lerp(SideHipHand, knee + V(-0.06f, 0.09f, 0.03f), e), 0.1f, Lerp(0.3f, 0.9f, e), SideHipElbow);
            for (int i = 0; i < 2; i++)
            {
                char side = i == 0 ? 'L' : 'R';
                ArmPose solved = ArmReach(under, B, side, knee + V(i == 0 ? 0.06f : -0.06f, 0.04f, 0.03f), 0.3f, 0.7f);
                SetArm(ref under, side, LerpArm(GetArm(under, side), solved, e));
            }
            under.TorsoTremor = 0.25f * e;
            return new ScenePoses { Bottom = under, Top = over };
        }

        // Half guard, and getting back to closed guard from it. 0 = half guard;
        // 1 = hips shrimped out, the free knee through, both legs round the waist.
        public static ScenePoses ComputeHalfGuardPoses(float tMs, float recover = 0f, float pass = 0f)
        {
            if (pass > 0f) return GuardPass(pass, ComputeHalfGuardPoses(tMs), HalfGuardPass, p => KneelGuardPass(tMs, p, true));
            float r = Clamp01(recover);
            float e = Smooth(r);
            float shrimp = Mathf.Sin(Mathf.PI * r);
            RigPlacement B = BottomPlacement, T = TopPlacement;
            BodyPose w = NeutralDraft(BreathOscillator(tMs, 0.5f), KneelLeg(0.44f));
            BodyPose u = NeutralDraft(BreathOscillator(tMs, 0.45f, Mathf.PI * 0.6f), KneelLeg(0.44f));

            u.PelvisX = Lerp(0.13f, 0f, e);
            u.PelvisY = Lerp(0.38f, 0.43f, e);
            float uz = Lerp(-0.30f, -0.35f, e);
            u.PelvisZ = TopZ(uz);
            u.PelvisPitch = Lerp(0.555f, 0f, e);
            u.TorsoPitch = Lerp(0.75f, 0.50f, e);
            u.HeadPitch = 0.3f;
            u.LegL = LegAim(u, T, 'L', V3Lerp(V(-0.06f, KneeOnMat, uz + 0.24f), V(-0.24f, KneeOnMat, uz + 0.20f), e),
                V3Lerp(V(-0.02f, 0.05f, uz - 0.12f), V(-0.21f, 0.04f, uz - 0.16f), e), 0.6f);
            u.LegR = LegAim(u, T, 'R', V3Lerp(V(0.40f, KneeOnMat, uz + 0.10f), V(0.24f, KneeOnMat, uz + 0.20f), e),
                V3Lerp(V(0.50f, 0.05f, uz - 0.25f), V(0.21f, 0.04f, uz - 0.16f), e), 0.6f);
            LiftClear(ref u, T);

            float lk = Smooth((r - 0.6f) / 0.4f);
            w.PelvisX = -0.10f * (1f - e) - shrimp * 0.16f;
            w.PelvisY = Lerp(0.17f, 0.32f, lk);
            w.PelvisZ = shrimp * 0.08f;
            w.PelvisPitch = -Mathf.PI / 2f + Lerp(SupineUnlockedPitch, SupineLockedPitch, lk);
            w.PelvisYaw = Lerp(0.505f, 0f, e) + shrimp * 0.25f;
            w.TorsoPitch = Lerp(0.25f, 0.10f, e);
            w.HeadPitch = 0.45f;
            BodyFrames uf = ComputeBodyFrames(u, T);
            char px = PlusXSide(w, B);
            char mx = Other(px);
            Vector3 behindP = V(0.05f, uf.PelvisPos.y + 0.05f, uf.PelvisPos.z - 0.12f);
            Vector3 behindM = V(-0.05f, uf.PelvisPos.y + 0.05f, uf.PelvisPos.z - 0.12f);
            Vector3 trappedKnee = V(-0.06f, KneeOnMat, uz + 0.24f);
            Vector3 shield = uf.PelvisPos + V(0.10f, 0.02f, 0.16f);
            float wrapP = Smooth((r - 0.55f) / 0.45f);
            SetLeg(ref w, mx, LegReach(w, B, mx, V3Lerp(trappedKnee + V(-0.01f, 0.07f, -0.325f), behindP, wrapP),
                V(-0.42f, 0.50f, uz + 0.25f), Lerp(0.4f, 0.55f, wrapP)));
            SetLeg(ref w, px, LegReach(w, B, px,
                V3Lerp(V3Lerp(trappedKnee + V(0.15f, 0.16f, -0.185f), shield, Smooth(r / 0.5f)), behindM, wrapP),
                V(0.44f, 0.50f, uz + 0.25f), Lerp(0.2f, 0.55f, wrapP)));
            Vector3 neck = uf.HeadPos + uf.TorsoRot.MulV(V(-0.005f, -0.20f, 0.085f));
            Vector3 backOf = uf.TorsoPos + uf.TorsoRot.MulV(V(-0.08f, 0.235f, -0.10f));
            BodyFrames wf = ComputeBodyFrames(w, B);
            u.ArmR = ArmReach(u, T, 'R', V3Lerp(V(0.16f, 0.13f, 0.62f), wf.PelvisPos + V(0.26f, 0.12f, -0.03f), e), 0.1f, Lerp(0.9f, 0.3f, e));
            u.ArmL = ArmReach(u, T, 'L', V3Lerp(V(-0.38f, 0.05f, 0.375f), wf.PelvisPos + V(-0.26f, 0.12f, -0.03f), e), 0.1f, Lerp(0.6f, 0.3f, e));
            // The guard closes on both sleeves (the posted wrists are in reach;
            // an upright opponent's collar is not).
            BodyFrames posted = ComputeBodyFrames(u, T);
            SetArm(ref w, mx, ArmReach(w, B, mx, V3Lerp(backOf, posted.HandL, e), 0.2f, 0.9f));
            SetArm(ref w, px, ArmReach(w, B, px, V3Lerp(neck, posted.HandR, e), 0.2f, 0.9f));
            return new ScenePoses { Bottom = w, Top = u };
        }

        // Turtle, and taking the back from it. 0 = the opponent on elbows and
        // knees, the attacker chest-on-back with a seatbelt; 1 = back control.
        public static ScenePoses ComputeTurtlePoses(float tMs, float take = 0f)
        {
            float e = Smooth(take);
            RigPlacement B = BottomPlacement, T = TopPlacement;
            BodyPose d = NeutralDraft(BreathOscillator(tMs, 0.6f, Mathf.PI * 0.6f), KneelLeg(0.44f));
            BodyPose a = NeutralDraft(BreathOscillator(tMs, 0.5f), KneelLeg(0.44f));

            d.PelvisY = Lerp(0.37f, 0.15f, e);
            float dz = Lerp(-0.20f, -0.05f, e);
            d.PelvisZ = TopZ(dz);
            d.PelvisPitch = Lerp(1.05f, -0.28f, e);
            d.TorsoPitch = Lerp(0.55f, 0.30f, e);
            d.HeadPitch = 0.45f;
            for (int i = 0; i < 2; i++)
            {
                float sx = i == 0 ? -1f : 1f;
                char side = i == 0 ? 'L' : 'R';
                SetLeg(ref d, side, LegReach(d, T, side,
                    V3Lerp(V(sx * 0.20f, 0.04f, dz - 0.38f), V(sx * 0.24f, 0.06f, 0.60f), e),
                    V3Lerp(V(sx * 0.22f, 0f, dz + 0.45f), V(sx * 0.28f, 0.60f, 0.25f), e), Lerp(0.6f, 0f, e)));
            }
            LiftClear(ref d, T);

            a.PelvisY = Lerp(0.56f, 0.16f, e);
            a.PelvisZ = Lerp(-0.72f, -0.33f, e);
            a.PelvisPitch = -Mathf.PI - Lerp(0.75f, -0.28f, e);
            a.PelvisRoll = Mathf.PI;
            a.TorsoPitch = Lerp(0.20f, 0.38f, e);
            a.HeadPitch = 0.25f;
            char px = PlusXSide(a, B);
            for (int i = 0; i < 2; i++)
            {
                char side = i == 0 ? px : Other(px);
                float sx = i == 0 ? 1f : -1f;
                SetLeg(ref a, side, LegReach(a, B, side,
                    V3Lerp(V(sx * 0.30f, 0.05f, -0.98f), V(sx * 0.11f, 0.26f, 0.19f), e),
                    V3Lerp(V(sx * 0.34f, 0f, -0.40f), V(sx * 0.42f, 0.40f, -0.05f), e), Lerp(0.6f, -0.3f, e)));
            }
            LiftClear(ref a, B);

            BodyFrames df = ComputeBodyFrames(d, T);
            Vector3 chest = df.TorsoPos + df.TorsoRot.MulV(V(0f, 0.30f, 0.15f));
            Vector3 nearSh = df.ShoulderL.x < df.ShoulderR.x ? df.ShoulderR : df.ShoulderL;
            Vector3 farSh = df.ShoulderL.x < df.ShoulderR.x ? df.ShoulderL : df.ShoulderR;
            SetArm(ref a, px, ArmReach(a, B, px, chest + V(0.01f, 0f, 0f), 0.2f, 0.95f,
                nearSh + df.TorsoRot.MulV(V3Lerp(V(0.14f, -0.20f, -0.05f), V(0.01f, 0.15f, 0.01f), e))));
            SetArm(ref a, Other(px), ArmReach(a, B, Other(px), chest + V(0.02f, 0.02f, 0.055f), 0.2f, 0.95f,
                farSh + df.TorsoRot.MulV(V3Lerp(V(-0.14f, -0.20f, -0.05f), V(-0.17f, -0.17f, 0.07f), e))));
            for (int i = 0; i < 2; i++)
            {
                float sx = i == 0 ? -1f : 1f;
                char side = i == 0 ? 'L' : 'R';
                SetArm(ref d, side, ArmReach(d, T, side, V3Lerp(V(sx * 0.14f, 0.04f, dz + 0.55f), chest + V(sx * 0.05f, 0.02f, 0.03f), e), 0.3f, 0.9f));
            }
            return new ScenePoses { Bottom = a, Top = d };
        }

        // Free standing phase (match_rules_v1 §7). Mirrors computeStandingPoses
        // in pose.ts: `gap` metres pelvis to pelvis, each side with a sleeve and
        // a collar reach (0..1) and a gait (stride radians, walk 0..1).
        // Low 0..1 = how far the stance is dropped; Frame 0..1 = the free hand
        // stiff-arming the opponent's collarbone.
        public struct StandingSide { public float Sleeve, Collar, Stride, Walk, Low, Frame; }
        static Vector3 StandFreeHand(BodyFrames mf, char side, float freeZ) =>
            (side == 'L' ? mf.ShoulderL : mf.ShoulderR) + mf.TorsoRot.MulV(V(0f, -0.10f, freeZ));

        static void StandCollarArm(ref BodyPose me, RigPlacement place, BodyFrames mf, BodyFrames of, char side, float amt, float freeZ)
        {
            Vector3 grip = of.TorsoPos + of.TorsoRot.MulV(V(0.06f, 0.40f, 0.14f));
            float k = Smooth(amt);
            SetArm(ref me, side, ArmReach(me, place, side, V3Lerp(StandFreeHand(mf, side, freeZ), grip, k), 0.2f, 0.3f + 0.6f * k));
        }

        static void StandSleeveArm(ref BodyPose me, RigPlacement place, BodyFrames mf, BodyFrames of,
                                   char side, char oppSide, StandingSide s, float outSign, float freeZ)
        {
            Vector3 osh = oppSide == 'L' ? of.ShoulderL : of.ShoulderR;
            Vector3 elbow = osh + ((oppSide == 'L' ? of.BicepL : of.BicepR) - osh) * 2f;
            Vector3 grip = V3Lerp(elbow, oppSide == 'L' ? of.HandL : of.HandR, 0.2f) + V(outSign * 0.045f, -0.02f, 0f);
            float k = Smooth(s.Sleeve);
            float fk = Smooth(s.Frame) * (1f - k);
            // The stiff arm lands on the front of that same shoulder, outside the
            // arm that is reaching for the collar.
            Vector3 post = osh + V(outSign * 0.03f, -0.02f, outSign * -0.09f);
            SetArm(ref me, side, ArmReach(me, place, side, V3Lerp(V3Lerp(StandFreeHand(mf, side, freeZ), grip, k), post, fk), 0.2f, 0.3f + 0.6f * k));
        }

        public static ScenePoses ComputeStandingPoses(float tMs, float gap, StandingSide a, StandingSide b)
        {
            RigPlacement B = BottomPlacement, T = TopPlacement;
            BodyPose w = NeutralDraft(BreathOscillator(tMs, 0.5f), KneelLeg(0.44f));
            BodyPose u = NeutralDraft(BreathOscillator(tMs, 0.45f, Mathf.PI * 0.6f), KneelLeg(0.44f));
            float near = Clamp01((1.3f - gap) / 0.5f);
            float wz = gap / 2f + 0.01f;
            float uz = -gap / 2f + 0.01f;

            // At the edge of gripping range the collar is out of arm's length:
            // whoever is reaching leans in for it. With both dropped low at close
            // range the heads go past each other instead of through each other.
            float far = Clamp01((gap - 0.78f) / 0.17f);
            float aLean = 0.16f * far * Smooth(Mathf.Max(a.Collar, a.Sleeve));
            float bLean = 0.16f * far * Smooth(Mathf.Max(b.Collar, b.Sleeve));
            float duck = 0.22f * a.Low * b.Low * Clamp01((1.0f - gap) / 0.3f);

            u.PelvisY = 0.86f - 0.15f * b.Low - 0.02f * b.Walk * Mathf.Abs(Mathf.Sin(b.Stride));
            u.PelvisZ = TopZ(uz);
            u.PelvisPitch = 0f;
            u.TorsoPitch = Lerp(0.10f, 0.25f, near) + 0.30f * b.Low + bLean;
            u.TorsoRoll = duck;
            u.HeadPitch = 0.3f;
            for (int i = 0; i < 2; i++)
            {
                float sx = i == 0 ? -1f : 1f;
                char side = i == 0 ? 'L' : 'R';
                float step = Mathf.Sin(b.Stride) * sx * 0.10f * b.Walk;
                float lift = Mathf.Max(0f, Mathf.Cos(b.Stride) * sx) * 0.07f * b.Walk;
                SetLeg(ref u, side, LegReach(u, T, side, V(sx * 0.18f, 0.07f + lift, uz - 0.02f + step), V(sx * 0.30f, 0.9f, uz + 0.5f)));
            }

            w.PelvisY = 0.86f - 0.15f * a.Low - 0.02f * a.Walk * Mathf.Abs(Mathf.Sin(a.Stride));
            w.PelvisZ = wz;
            w.PelvisPitch = 0f;
            w.TorsoPitch = Lerp(0.10f, 0.25f, near) + 0.30f * a.Low + aLean;
            w.TorsoRoll = duck;
            w.HeadPitch = -0.2f;
            char px = PlusXSide(w, B);
            for (int i = 0; i < 2; i++)
            {
                char side = i == 0 ? px : Other(px);
                float sx = i == 0 ? 1f : -1f;
                bool lead = sx < 0f;
                float step = Mathf.Sin(a.Stride) * sx * 0.10f * a.Walk;
                float lift = Mathf.Max(0f, Mathf.Cos(a.Stride) * sx) * 0.07f * a.Walk;
                Vector3 ankle = V(sx * 0.17f, 0.07f + lift, wz + (lead ? -0.04f : 0.08f) + step);
                SetLeg(ref w, side, LegReach(w, B, side, ankle, V(sx * 0.30f, lead ? -0.2f : 0.2f, wz - 0.6f)));
            }

            // The collar hands go first; each sleeve hand then closes on the
            // elbow of the opponent's collar arm where that arm actually is.
            BodyFrames uf = ComputeBodyFrames(u, T);
            BodyFrames wf = ComputeBodyFrames(w, B);
            char upx = PlusXSide(u, T);
            char wCollar = px;
            char uCollar = Other(upx);
            float freeZ = Lerp(0.30f, 0.16f, Clamp01((0.95f - gap) / 0.33f));
            StandCollarArm(ref w, B, wf, uf, wCollar, a.Collar, freeZ);
            StandCollarArm(ref u, T, uf, wf, uCollar, b.Collar, freeZ);
            BodyFrames uf2 = ComputeBodyFrames(u, T);
            BodyFrames wf2 = ComputeBodyFrames(w, B);
            StandSleeveArm(ref w, B, wf, uf2, Other(px), uCollar, a, -1f, freeZ);
            StandSleeveArm(ref u, T, uf, wf2, upx, wCollar, b, 1f, freeZ);
            return new ScenePoses { Bottom = w, Top = u };
        }

        // Double-leg takedown. 0 = standing apart; 0.3 = level change; 0.55 =
        // knee down between the feet, arms round both legs; 1 = the opponent on
        // their back, the attacker over their hips on both knees.
        public static ScenePoses ComputeTakedownPoses(float tMs, float shot = 0f)
        {
            float p = Clamp01(shot);
            float lvl = Smooth(p / 0.35f);
            float drive = Smooth((p - 0.3f) / 0.4f);
            float fall = Smooth((p - 0.5f) / 0.5f);
            float shoot = drive * (1f - Smooth((p - 0.8f) / 0.2f));
            float fallArc = Mathf.Sin(Mathf.PI * fall);
            RigPlacement B = BottomPlacement, T = TopPlacement;
            BodyPose w = NeutralDraft(BreathOscillator(tMs, 0.5f), KneelLeg(0.44f));
            BodyPose u = NeutralDraft(BreathOscillator(tMs, 0.45f, Mathf.PI * 0.6f), KneelLeg(0.44f));

            u.PelvisY = Lerp(0.86f, 0.12f, fall) - fallArc * 0.14f;
            float uz = Lerp(-0.35f, -1.00f, fall) - 0.01f * fallArc;
            u.PelvisZ = TopZ(uz);
            u.PelvisPitch = Lerp(0.10f * drive, -Mathf.PI / 2f + 0.03f, fall) + 0.20f * fallArc;
            u.TorsoPitch = Lerp(0.25f, 0.05f, fall);
            u.HeadPitch = 0.3f;
            for (int i = 0; i < 2; i++)
            {
                float sx = i == 0 ? -1f : 1f;
                char side = i == 0 ? 'L' : 'R';
                Vector3 standing = V(sx * 0.18f, 0.07f, -0.37f);
                Vector3 lifted = V(sx > 0f ? 0.10f : -0.20f, 0.30f, -0.25f);
                // The attacker cuts the corner and lands astride the leg on their
                // side (+x): that leg ends long between their knees, the other
                // knee up and wide.
                Vector3 landed = sx > 0f ? V(0.19f, 0.06f, -0.24f) : V(-0.48f, 0.06f, -0.52f);
                Vector3 foot = fall < 0.5f ? V3Lerp(standing, lifted, fall * 2f) : V3Lerp(lifted, landed, fall * 2f - 1f);
                SetLeg(ref u, side, LegReach(u, T, side, foot, V(sx > 0f ? 0.18f - 0.16f * fallArc : -0.45f, 0.9f, uz + 0.5f)));
            }

            w.PelvisX = Lerp(0.22f * shoot, 0.12f, Smooth((p - 0.8f) / 0.2f));
            w.PelvisY = Lerp(Lerp(0.86f, 0.56f, lvl), 0.36f, drive) + 0.145f * shoot;
            float wz = Lerp(Lerp(0.37f, 0.30f, lvl), Lerp(-0.02f, -0.74f, fall), drive) + 0.20f * shoot;
            w.PelvisZ = wz;
            w.PelvisPitch = Lerp(Lerp(0f, 0.45f, lvl), 0.80f, drive) - fall * 0.25f - 0.20f * shoot;
            w.TorsoPitch = Lerp(0.25f, 0.10f, lvl) - 0.20f * shoot; // leaning into the tie-up, then a straight back for the shot
            w.TorsoYaw = 0.20f * shoot;
            w.HeadPitch = -0.2f + fall * 0.5f;
            char px = PlusXSide(w, B);
            for (int i = 0; i < 2; i++)
            {
                char side = i == 0 ? px : Other(px);
                float sx = i == 0 ? 1f : -1f;
                bool lead = sx < 0f;
                Vector3 stand = V(sx * 0.17f, 0.07f, Lerp(lead ? 0.33f : 0.45f, lead ? 0.24f : 0.52f, lvl));
                Vector3 shotFoot = lead ? V(sx * 0.10f, 0.05f, wz + 0.34f) : V(sx * 0.24f, 0.07f, wz + 0.50f);
                Vector3 endFoot = V(lead ? -0.07f : 0.40f, 0.05f, wz + 0.36f);
                Vector3 ankle = V3Lerp(V3Lerp(stand, shotFoot, drive), endFoot, fall);
                Vector3 hint = V(Lerp(sx * 0.30f, lead ? -0.07f : 0.42f, fall), lead ? -0.2f : 0.2f, wz - 0.6f);
                SetLeg(ref w, side, LegReach(w, B, side, ankle, hint, 0.4f * drive));
            }
            LiftClear(ref w, B);

            BodyFrames uf = ComputeBodyFrames(u, T);
            BodyFrames wf = ComputeBodyFrames(w, B);
            for (int i = 0; i < 2; i++)
            {
                char side = i == 0 ? px : Other(px);
                float sx = i == 0 ? 1f : -1f;
                // Tie-up: one hand on the collar, the other on the sleeve at the upper arm.
                Vector3 guard = sx > 0f
                    ? uf.TorsoPos + uf.TorsoRot.MulV(V(0.06f, 0.44f, 0.11f))
                    : (uf.ShoulderL.x < 0f ? uf.ShoulderL : uf.ShoulderR) + V(0f, -0.22f, 0.08f);
                bool lGreater = uf.KneeL.x > uf.KneeR.x;
                Vector3 knee = sx > 0f ? (lGreater ? uf.KneeL : uf.KneeR) : (lGreater ? uf.KneeR : uf.KneeL);
                Vector3 wrap = knee + V(sx * 0.02f, 0.02f, -0.09f);
                Vector3 chest = uf.TorsoPos + uf.TorsoRot.MulV(V(sx * 0.10f, 0.30f, 0.12f));
                SetArm(ref w, side, ArmReach(w, B, side, V3Lerp(V3Lerp(guard, wrap, drive), chest, Smooth((p - 0.8f) / 0.2f)), 0.2f, 0.9f));
            }
            for (int i = 0; i < 2; i++)
            {
                float sx = i == 0 ? -1f : 1f;
                char side = i == 0 ? 'L' : 'R';
                Vector3 sh = i == 0 ? uf.ShoulderL : uf.ShoulderR;
                // The opponent holds both lapels.
                Vector3 wsh = (wf.ShoulderL.x < 0f) == (sh.x < 0f) ? wf.ShoulderL : wf.ShoulderR;
                Vector3 guard = V(wsh.x * 0.5f, wsh.y - 0.06f, wsh.z - 0.12f);
                Vector3 onShoulder = V(wsh.x, wsh.y + 0.04f, wsh.z);
                Vector3 frame = wf.PelvisPos + V(sx * 0.15f, 0f, -0.10f);
                SetArm(ref u, side, ArmReach(u, T, side, V3Lerp(V3Lerp(guard, onShoulder, drive), frame, Smooth((p - 0.75f) / 0.25f)), 0.2f, 0.7f));
            }
            return new ScenePoses { Bottom = w, Top = u };
        }

        // Bridge-and-roll escape (upa) from under the mount. 0 = mounted; 0.3 =
        // one arm and the same-side foot trapped, the opponent hugged down;
        // 0.3–0.75 = bridge and roll, both bodies turning about their own
        // length; 1 = up on the knees inside their closed guard.
        const float UpaAbreast = 0.08f;
        public static ScenePoses ComputeUpaPoses(float tMs, float roll = 0f)
        {
            float r = Clamp01(roll);
            float hug = Smooth(r / 0.3f);
            float turn = Smooth((r - 0.3f) / 0.45f);
            float rise = Smooth((r - 0.72f) / 0.28f);
            float bridge = Mathf.Sin(Mathf.PI * Clamp01((r - 0.22f) / 0.4f));
            RigPlacement B = BottomPlacement, T = TopPlacement;
            ScenePoses start = ComputeOpponentMountPoses(tMs, 1f);
            BodyPose w = start.Bottom;
            BodyPose u = start.Top;
            float X = 0.42f * turn;
            float orb = Mathf.Sin(Mathf.PI * turn);
            float over = turn * (1f - rise);

            // Opponent: pulled flat, rolled onto the back (a turn about the spine
            // is yaw once the body lies along z), ending as a guard player.
            // (Their hips are placed from the escaper's, below: the pair turns as one.)
            float uz = Lerp(0.12f, 0.16f, turn) + 0.025f * orb;
            u.PelvisZ = TopZ(uz);
            u.PelvisPitch = Lerp(Lerp(0.25f, 1.25f, hug), Mathf.PI / 2f + 0.30f, turn);
            u.PelvisYaw = Mathf.PI * turn;
            u.PelvisRoll = 0f;
            u.TorsoPitch = Lerp(0.20f, 0.10f, hug);
            u.HeadPitch = 0.3f;
            u.HeadYaw = 0f;
            // Escaper: bridge, roll with them, then push up to a kneel.
            w.PelvisX = X + 0.23f * orb;
            // (Coming over the top they ride high: the opponent is underneath by then.)
            w.PelvisY = Lerp(0.12f, 0.30f, turn) + bridge * 0.14f + rise * 0.13f - 0.035f * orb + 0.115f * over +
                        0.09f * Mathf.Sin(Mathf.PI * Clamp01((turn - 0.35f) / 0.65f));
            float wz = Lerp(0f, -0.20f, turn) + 0.015f * orb + 0.015f * over;
            w.PelvisZ = wz;
            w.PelvisPitch = Lerp(-Mathf.PI / 2f - 0.05f, -0.30f, rise);
            w.PelvisYaw = Mathf.PI * turn;
            w.PelvisRoll = 0f;
            w.TorsoPitch = Lerp(0.05f, 0.26f, rise);
            w.HeadPitch = 0.35f;
            w.HeadYaw = 0f;

            // Rolling over swaps which world side each limb is on, so targets are
            // written per rig side: where that limb starts and where it ends.
            char startPlus = PlusXSide(start.Bottom, B);
            for (int i = 0; i < 2; i++)
            {
                char side = i == 0 ? 'L' : 'R';
                float s0 = startPlus == side ? 1f : -1f, s1 = -s0;
                Vector3 knee = V3Lerp(V(s0 * 0.22f, 0.42f, -0.34f), V(X + s1 * 0.24f, KneeOnMat, wz + 0.20f), turn);
                Vector3 ankle = V3Lerp(V(s0 * 0.20f, 0.05f, -0.50f), V(X + s1 * 0.21f, 0.04f, wz - 0.16f), turn);
                SetLeg(ref w, side, LegAim(w, B, side, knee, ankle, Lerp(0f, 0.6f, turn)));
            }
            LiftClear(ref w, B);
            BodyFrames wf = ComputeBodyFrames(w, B);
            // The opponent's hips ride round the escaper's as the pair turns:
            // above at the start, alongside half-way, underneath at the end.
            float th = Mathf.PI * turn;
            float apart = Lerp(Lerp(0.27f, 0.20f, hug), 0.22f, turn) + UpaAbreast * orb;
            u.PelvisX = wf.PelvisPos.x - apart * Mathf.Sin(th);
            u.PelvisY = wf.PelvisPos.y + apart * Mathf.Cos(th);
            for (int i = 0; i < 2; i++)
            {
                char side = i == 0 ? 'L' : 'R';
                float s0 = side == 'R' ? 1f : -1f; // top rig: R starts on +x
                // Astride on the knees → legs locked behind the escaper's back.
                // The legs stay astride the escaper's trunk all the way round:
                // knee and foot are offsets from the escaper's hips, turned with
                // the roll (the −x knee stays down as the pivot, the +x leg goes
                // up and over).
                float lockIn = Smooth((turn - 0.5f) / 0.5f);
                float kx = s0 * 0.30f, ky = Lerp(KneeOnMat - wf.PelvisPos.y, -0.16f, turn);
                float fx = Lerp(s0 * 0.26f, -s0 * 0.04f, lockIn), fy = Lerp(0.05f - wf.PelvisPos.y, -0.06f, turn);
                Vector3 knee = V(wf.PelvisPos.x + kx * Mathf.Cos(th) - ky * Mathf.Sin(th),
                                 wf.PelvisPos.y + kx * Mathf.Sin(th) + ky * Mathf.Cos(th),
                                 Lerp(0.24f, wz + 0.10f, turn));
                Vector3 foot = V(wf.PelvisPos.x + fx * Mathf.Cos(th) - fy * Mathf.Sin(th),
                                 wf.PelvisPos.y + fx * Mathf.Sin(th) + fy * Mathf.Cos(th),
                                 Lerp(-0.12f, wz - 0.17f, turn));
                SetLeg(ref u, side, LegAim(u, T, side, knee, foot, Lerp(0.6f, 0.55f, turn)));
            }
            LiftClear(ref u, T);

            BodyFrames uf = ComputeBodyFrames(u, T);
            for (int i = 0; i < 2; i++)
            {
                char side = i == 0 ? 'L' : 'R';
                float s0 = startPlus == side ? 1f : -1f, s1 = -s0;
                Vector3 hugPoint = uf.TorsoPos + uf.TorsoRot.MulV(V(s0 * 0.14f, 0.26f, -0.08f));
                Vector3 post = uf.PelvisPos + V(s1 * 0.22f, 0.10f, -0.06f);
                Vector3 cur = i == 0 ? wf.HandL : wf.HandR;
                SetArm(ref w, side, ArmReach(w, B, side, V3Lerp(V3Lerp(cur, hugPoint, hug), post, rise), 0.3f, Lerp(0.9f, 0.3f, rise)));
            }
            BodyFrames wf2 = ComputeBodyFrames(w, B);
            for (int i = 0; i < 2; i++)
            {
                char side = i == 0 ? 'L' : 'R';
                float s0 = side == 'R' ? 1f : -1f;
                Vector3 collar = wf2.TorsoPos + wf2.TorsoRot.MulV(V(-s0 * 0.07f, 0.42f, 0.11f));
                // The arm on the side they travel to is the trapped one: it stays
                // hugged to the escaper's chest and cannot post.
                Vector3 matPost = s0 > 0f ? collar : V(s0 * 0.34f, 0.04f, 0.72f);
                Vector3 guardGrip = wf2.TorsoPos + wf2.TorsoRot.MulV(V(s0 * 0.08f, 0.40f, 0.12f));
                SetArm(ref u, side, ArmReach(u, T, side, V3Lerp(V3Lerp(collar, matPost, hug), guardGrip, rise), 0.2f, 0.8f));
            }
            return new ScenePoses { Bottom = w, Top = u };
        }
    }
}
