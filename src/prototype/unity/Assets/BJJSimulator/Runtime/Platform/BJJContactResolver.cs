// PLATFORM — keeps the two rendered bodies out of each other.
//
// The poses (BJJPose, ported from the web prototype) are solved on joint
// centres, for a stick figure. A dressed Humanoid has thickness: a wrist solved
// onto a thigh's centre line is drawn inside the thigh, and two chests solved
// 14 cm apart are drawn through each other. This pass runs on the rendered
// joints, after the pose and before anything is drawn:
//
//   1. trunks: the higher body is moved off the lower one by the overlap
//   2. hands and feet: pushed out to the surface of whatever they are inside
//   3. closed hands holding nothing: brought onto the nearest surface
//   4. elbows and knees: re-solved for the moved ends, then swung about the
//      limb's own axis to the side that clears the opponent's trunk
//
// It only ever moves joints of the render pose; the pose data is untouched.
// Where nothing overlaps it changes nothing.

using UnityEngine;

namespace BJJSimulator.Platform
{
    public static class BJJContactResolver
    {
        public static bool Enabled = true;

        public sealed class State
        {
            public Vector3 Shift; public int Mover = -1; public bool Has;
            public readonly float[] Swivel = new float[8];
        }

        // Half-thickness of the dressed model at each part.
        public const float TrunkR = 0.110f, ChestR = 0.115f, HeadR = 0.100f, UpArmR = 0.050f, ForeArmR = 0.040f,
                           ThighR = 0.075f, ShinR = 0.050f, FootR = 0.040f, WristR = 0.035f, AnkleR = 0.045f;
        const float MaxShift = 0.22f, OnMat = 0.10f, Attached = 0.06f, SnapNear = 0.12f, SnapFar = 0.20f;

        struct Cap { public Vector3 A, B; public float R; }
        // 0 pelvis–chest, 1 chest–neck, 2 head, 3/4 upper arms, 5/6 forearms, 7/8 thighs, 9/10 shins, 11/12 feet
        const int NCap = 13, NTrunk = 3;
        static readonly Cap[][] Caps = { new Cap[NCap], new Cap[NCap] };

        sealed class Limbs
        {
            public readonly Vector3[] Root = new Vector3[4], Mid = new Vector3[4], End = new Vector3[4];
            public readonly Vector3[] Root0 = new Vector3[4], Mid0 = new Vector3[4], End0 = new Vector3[4];
            public readonly bool[] MidStay = new bool[4];
            public readonly Vector3[] Pole = new Vector3[4];
        }
        static readonly Limbs[] L = { new Limbs(), new Limbs() };

        static void Load(ref BJJPoseRig.RenderPose p, Limbs l)
        {
            l.Root[0] = p.ShoulderL; l.Mid[0] = p.ElbowL; l.End[0] = p.HandL;
            l.Root[1] = p.ShoulderR; l.Mid[1] = p.ElbowR; l.End[1] = p.HandR;
            l.Root[2] = p.HipL; l.Mid[2] = p.KneeL; l.End[2] = p.AnkleL;
            l.Root[3] = p.HipR; l.Mid[3] = p.KneeR; l.End[3] = p.AnkleR;
            for (int k = 0; k < 4; k++)
            {
                l.Root0[k] = l.Root[k]; l.Mid0[k] = l.Mid[k]; l.End0[k] = l.End[k];
                l.MidStay[k] = l.Mid[k].y < (k < 2 ? 0.08f : OnMat);
            }
        }

        static void Build(ref BJJPoseRig.RenderPose p, Limbs l, Cap[] c)
        {
            Vector3 neck = (l.Root[0] + l.Root[1]) * 0.5f;
            c[0] = new Cap { A = p.Pelvis, B = p.Chest, R = TrunkR };
            c[1] = new Cap { A = p.Chest, B = neck, R = ChestR };
            c[2] = new Cap { A = p.Head, B = p.Head, R = HeadR };
            c[3] = new Cap { A = l.Root[0], B = l.Mid[0], R = UpArmR };
            c[4] = new Cap { A = l.Root[1], B = l.Mid[1], R = UpArmR };
            c[5] = new Cap { A = l.Mid[0], B = l.End[0], R = ForeArmR };
            c[6] = new Cap { A = l.Mid[1], B = l.End[1], R = ForeArmR };
            c[7] = new Cap { A = l.Root[2], B = l.Mid[2], R = ThighR };
            c[8] = new Cap { A = l.Root[3], B = l.Mid[3], R = ThighR };
            c[9] = new Cap { A = l.Mid[2], B = l.End[2], R = ShinR };
            c[10] = new Cap { A = l.Mid[3], B = l.End[3], R = ShinR };
            c[11] = new Cap { A = l.End[2], B = l.End[2] + (p.ToeL - p.AnkleL), R = FootR };
            c[12] = new Cap { A = l.End[3], B = l.End[3] + (p.ToeR - p.AnkleR), R = FootR };
        }

        static Vector3 OnSeg(Vector3 p, Vector3 a, Vector3 b)
        {
            Vector3 d = b - a; float e = Vector3.Dot(d, d);
            return e < 1e-9f ? a : a + d * Mathf.Clamp01(Vector3.Dot(p - a, d) / e);
        }

        static float SegSeg(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2, out Vector3 c1, out Vector3 c2)
        {
            Vector3 d1 = q1 - p1, d2 = q2 - p2, r = p1 - p2;
            float a = Vector3.Dot(d1, d1), e = Vector3.Dot(d2, d2), f = Vector3.Dot(d2, r), s = 0f, t = 0f;
            if (a > 1e-9f || e > 1e-9f)
            {
                if (a <= 1e-9f) t = Mathf.Clamp01(f / e);
                else
                {
                    float c = Vector3.Dot(d1, r);
                    if (e <= 1e-9f) s = Mathf.Clamp01(-c / a);
                    else
                    {
                        float b = Vector3.Dot(d1, d2), den = a * e - b * b;
                        s = den > 1e-9f ? Mathf.Clamp01((b * f - c * e) / den) : 0f;
                        t = (b * s + f) / e;
                        if (t < 0f) { t = 0f; s = Mathf.Clamp01(-c / a); }
                        else if (t > 1f) { t = 1f; s = Mathf.Clamp01((b - c) / a); }
                    }
                }
            }
            c1 = p1 + d1 * s; c2 = p2 + d2 * t;
            return (c1 - c2).magnitude;
        }

        // Distance from a point to the nearest surface among caps [from, to).
        static float Gap(Vector3 p, Cap[] c, int from, int to, out Vector3 onAxis, out float radius)
        {
            float best = float.MaxValue; onAxis = p; radius = 0f;
            for (int i = from; i < to; i++)
            {
                Vector3 q = OnSeg(p, c[i].A, c[i].B);
                float g = (p - q).magnitude - c[i].R;
                if (g < best) { best = g; onAxis = q; radius = c[i].R; }
            }
            return best;
        }

        static void ShiftTrunk(ref BJJPoseRig.RenderPose p, Vector3 d)
        {
            p.Pelvis += d; p.LowerSpine += d; p.MidSpine += d; p.Chest += d; p.Head += d; p.NeckPivot += d; p.GazeNose += d;
        }

        public static void Resolve(ref BJJPoseRig.RenderPose bot, ref BJJPoseRig.RenderPose top, State st, bool snap)
        {
            if (!Enabled) return;
            Load(ref bot, L[0]); Load(ref top, L[1]);
            Build(ref bot, L[0], Caps[0]); Build(ref top, L[1], Caps[1]);

            // ---- 1. trunks ------------------------------------------------------
            float yB = (bot.Pelvis.y + bot.Chest.y) * 0.5f, yT = (top.Pelvis.y + top.Chest.y) * 0.5f;
            int mover = yT >= yB ? 1 : 0;
            Vector3 shift = Vector3.zero;
            for (int it = 0; it < 3; it++)
            {
                // The mover's trunk is tried at its shifted place; the deepest overlap left sets the next step.
                Vector3 off = mover == 1 ? shift : -shift;
                float depth = 0f; Vector3 n = Vector3.up;
                for (int i = 0; i < NTrunk; i++)
                    for (int j = 0; j < NTrunk; j++)
                    {
                        if (i == 2 && j == 2) continue; // heads side by side are fine
                        float d = SegSeg(Caps[0][i].A, Caps[0][i].B, Caps[1][j].A + off, Caps[1][j].B + off, out Vector3 cb, out Vector3 ct);
                        float pen = Caps[0][i].R + Caps[1][j].R - d;
                        if (pen > depth) { depth = pen; n = d > 1e-4f ? (ct - cb) / d : Vector3.up; }
                    }
                if (depth <= 0.002f) break;
                Vector3 step = (mover == 1 ? n : -n) * depth;
                if (step.y < 0f) { step.y = 0f; step = step.sqrMagnitude > 1e-6f ? step.normalized * depth : Vector3.up * depth; }
                shift += step;
            }
            if (shift.magnitude > MaxShift) shift = shift.normalized * MaxShift;
            if (snap || !st.Has || st.Mover != mover) st.Shift = shift;
            else st.Shift = Vector3.Lerp(st.Shift, shift, 0.3f);
            st.Mover = mover; st.Has = true;
            shift = st.Shift;

            if (shift.sqrMagnitude > 1e-8f)
            {
                Limbs lm = L[mover], lo = L[1 - mover];
                Cap[] cm = Caps[mover], co = Caps[1 - mover];
                for (int k = 0; k < 4; k++)
                {
                    // The mover's planted hands and feet stay where they are; free ones ride along.
                    bool endStay = lm.End[k].y < 0.12f || Gap(lm.End[k], co, 0, NCap, out _, out _) < Attached;
                    lm.Root[k] += shift;
                    if (!endStay) lm.End[k] += shift;
                    if (!lm.MidStay[k]) lm.Mid[k] += shift;
                    // The other body's hands that hold the mover's trunk go with it.
                    if (Gap(lo.End[k], cm, 0, NTrunk, out _, out _) < Attached) lo.End[k] += shift;
                }
                if (mover == 1) ShiftTrunk(ref top, shift); else ShiftTrunk(ref bot, shift);
                Build(ref bot, L[0], Caps[0]); Build(ref top, L[1], Caps[1]);
            }

            for (int x = 0; x < 2; x++) for (int k = 0; k < 4; k++) L[x].Pole[k] = L[x].Mid[k];

            // Twice: a hand laid on a forearm has to follow where that forearm's elbow ends up.
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass > 0) { Build(ref bot, L[0], Caps[0]); Build(ref top, L[1], Caps[1]); }
                // ---- 2. hands and feet out of the other body; 3. empty grips on ----
                for (int x = 0; x < 2; x++)
                {
                    Limbs l = L[x]; Cap[] other = Caps[1 - x];
                    for (int k = 0; k < 4; k++)
                    {
                        float r = k < 2 ? WristR : AnkleR;
                        Vector3 p = l.End[k];
                        float floor = Mathf.Min(p.y, 0.03f);
                        for (int it = 0; it < 2; it++)
                            for (int i = 0; i < NCap; i++)
                            {
                                Vector3 q = OnSeg(p, other[i].A, other[i].B);
                                Vector3 d = p - q; float m = d.magnitude, req = other[i].R + r;
                                if (m < req) p = q + (m > 1e-4f ? d / m : Vector3.up) * req;
                            }
                        if (k < 2 && (k == 0 ? (x == 0 ? bot.GripL : top.GripL) : (x == 0 ? bot.GripR : top.GripR)) >= 0.5f)
                        {
                            float gap = Gap(p, other, 0, NCap, out Vector3 q, out float rad) - r;
                            if (gap > 0.005f && gap < SnapFar)
                            {
                                Vector3 d = p - q; float m = d.magnitude;
                                Vector3 target = q + (m > 1e-4f ? d / m : Vector3.up) * (rad + r);
                                p = Vector3.Lerp(p, target, 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(SnapNear, SnapFar, gap)));
                            }
                        }
                        if (p.y < floor) p.y = floor;
                        l.End[k] = p;
                    }
                }

                // ---- 4. elbows and knees -------------------------------------------
                for (int x = 0; x < 2; x++)
                {
                    Limbs l = L[x]; Cap[] other = Caps[1 - x];
                    for (int k = 0; k < 4; k++)
                    {
                        int si = x * 4 + k;
                        if (l.MidStay[k]) { st.Swivel[si] = 0f; continue; }
                        float l1 = (l.Mid0[k] - l.Root0[k]).magnitude, l2 = (l.End0[k] - l.Mid0[k]).magnitude;
                        Vector3 R = l.Root[k], E = l.End[k];
                        float d = (E - R).magnitude;
                        if (d < Mathf.Abs(l1 - l2) + 0.01f || d < 1e-3f) continue;
                        float max = (l1 + l2) * 0.999f;
                        if (d > max) { float s = d / max; l1 *= s; l2 *= s; } // the binder stretches the limb to fit
                        Vector3 axis = (E - R) / d;
                        float a = (l1 * l1 - l2 * l2 + d * d) / (2f * d);
                        float h = Mathf.Sqrt(Mathf.Max(0f, l1 * l1 - a * a));
                        Vector3 pole = l.Pole[k] - R; pole -= axis * Vector3.Dot(pole, axis);
                        if (pole.sqrMagnitude < 1e-6f) { pole = Vector3.Cross(axis, Vector3.up); if (pole.sqrMagnitude < 1e-6f) pole = Vector3.right; }
                        pole.Normalize();
                        Vector3 centre = R + axis * a;
                        float jointR = k < 2 ? 0.045f : 0.06f;

                        float want = 0f;
                        if (h > 0.02f)
                        {
                            float best = Cost(centre + pole * h, R, E, other, jointR);
                            if (best > 0.005f)
                                for (int step = 1; step <= 6; step++)
                                    for (int sign = -1; sign <= 1; sign += 2)
                                    {
                                        float ang = sign * step * 15f;
                                        Vector3 m = centre + (Quaternion.AngleAxis(ang, axis) * pole) * h;
                                        float c = Cost(m, R, E, other, jointR) + 0.0003f * step * 15f;
                                        if (c < best - 0.004f) { best = c; want = ang; }
                                    }
                        }
                        if (pass == 0) st.Swivel[si] = snap ? want : Mathf.Lerp(st.Swivel[si], want, 0.25f);
                        Vector3 mid = centre + (Quaternion.AngleAxis(st.Swivel[si], axis) * pole) * h;
                        // A knee or elbow still inside the trunk is laid on its surface (the limb stretches a little).
                        for (int i = 0; i < NTrunk; i++)
                        {
                            Vector3 q = OnSeg(mid, other[i].A, other[i].B);
                            Vector3 dv = mid - q; float m = dv.magnitude, req = other[i].R + jointR * 0.8f;
                            if (m < req) mid = q + (m > 1e-4f ? dv / m : Vector3.up) * Mathf.Min(req, m + 0.07f);
                        }
                        if (mid.y < 0.04f && l.Mid0[k].y >= 0.04f) mid.y = 0.04f;
                        l.Mid[k] = mid;
                    }
                }

            }

            Store(ref bot, L[0]); Store(ref top, L[1]);
        }

        // How far the joint and the limb's two bones sit inside the other body's
        // trunk, head and thighs (the limb's two ends are not counted: they are
        // where they have to be).
        static float Cost(Vector3 mid, Vector3 root, Vector3 end, Cap[] other, float r)
        {
            float worst = Mathf.Max(0f, 0.04f - mid.y) * 2f;
            for (int s = 0; s < 5; s++)
            {
                Vector3 p = s == 0 ? mid
                          : s == 1 ? Vector3.Lerp(root, mid, 0.5f) : s == 2 ? Vector3.Lerp(root, mid, 0.75f)
                          : s == 3 ? Vector3.Lerp(mid, end, 0.25f) : Vector3.Lerp(mid, end, 0.5f);
                for (int i = 0; i < 9; i++)
                {
                    if (i >= NTrunk && i < 7) continue; // arms do not count
                    float pen = other[i].R + r - (p - OnSeg(p, other[i].A, other[i].B)).magnitude;
                    if (pen > worst) worst = pen;
                }
            }
            return worst;
        }

        static Matrix3 Turn(Matrix3 m, Vector3 from, Vector3 to)
        {
            if (from.sqrMagnitude < 1e-8f || to.sqrMagnitude < 1e-8f) return m;
            Quaternion q = Quaternion.FromToRotation(from, to);
            Vector3 c0 = q * new Vector3(m.M0, m.M3, m.M6), c1 = q * new Vector3(m.M1, m.M4, m.M7), c2 = q * new Vector3(m.M2, m.M5, m.M8);
            return new Matrix3 { M0 = c0.x, M3 = c0.y, M6 = c0.z, M1 = c1.x, M4 = c1.y, M7 = c1.z, M2 = c2.x, M5 = c2.y, M8 = c2.z };
        }

        static void Store(ref BJJPoseRig.RenderPose p, Limbs l)
        {
            Vector3 toeL = p.ToeL - p.AnkleL, toeR = p.ToeR - p.AnkleR;
            p.ArmRotL = Turn(p.ArmRotL, l.Mid0[0] - l.Root0[0], l.Mid[0] - l.Root[0]);
            p.HandRotL = Turn(p.HandRotL, l.End0[0] - l.Mid0[0], l.End[0] - l.Mid[0]);
            p.ArmRotR = Turn(p.ArmRotR, l.Mid0[1] - l.Root0[1], l.Mid[1] - l.Root[1]);
            p.HandRotR = Turn(p.HandRotR, l.End0[1] - l.Mid0[1], l.End[1] - l.Mid[1]);
            p.LegRotL = Turn(p.LegRotL, l.Mid0[2] - l.Root0[2], l.Mid[2] - l.Root[2]);
            p.ShinRotL = Turn(p.ShinRotL, l.End0[2] - l.Mid0[2], l.End[2] - l.Mid[2]);
            p.LegRotR = Turn(p.LegRotR, l.Mid0[3] - l.Root0[3], l.Mid[3] - l.Root[3]);
            p.ShinRotR = Turn(p.ShinRotR, l.End0[3] - l.Mid0[3], l.End[3] - l.Mid[3]);
            p.ShoulderL = l.Root[0]; p.ElbowL = l.Mid[0]; p.HandL = l.End[0];
            p.ShoulderR = l.Root[1]; p.ElbowR = l.Mid[1]; p.HandR = l.End[1];
            p.HipL = l.Root[2]; p.KneeL = l.Mid[2]; p.AnkleL = l.End[2];
            p.HipR = l.Root[3]; p.KneeR = l.Mid[3]; p.AnkleR = l.End[3];
            p.ToeL = p.AnkleL + toeL; p.ToeR = p.AnkleR + toeR;
        }
    }
}
