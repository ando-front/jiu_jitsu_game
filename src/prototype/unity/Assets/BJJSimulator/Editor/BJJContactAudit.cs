// EDITOR — measures where the two bodies run through each other, and where a
// closed hand holds nothing, across every step of every technique sequence.
//
// Each body is a set of capsules on the rig's rendered joints. For every pair
// of capsules (one per fighter) the depth is rA + rB − distance; a hand lying
// on a surface scores 0, a wrist buried in a thigh scores the full radius.
// Play mode only: the joints are read back from BJJPoseRig after it has posed.

using System.Collections.Generic;
using System.IO;
using System.Text;
using BJJSimulator.Platform;
using UnityEditor;
using UnityEngine;

namespace BJJSimulator.EditorTools
{
    public static class BJJContactAudit
    {
        struct Cap { public string Name; public Vector3 A, B; public float R; public bool Hand; public float Grip; }

        // Radii of the dressed model, measured generously at the middle of each part.
        const float Head = BJJContactResolver.HeadR, Trunk = BJJContactResolver.TrunkR, Chest = BJJContactResolver.ChestR,
                    UpArm = BJJContactResolver.UpArmR, ForeArm = BJJContactResolver.ForeArmR, Thigh = BJJContactResolver.ThighR,
                    Shin = BJJContactResolver.ShinR, Foot = BJJContactResolver.FootR;

        static List<Cap> Caps(BJJPoseRig.RenderPose p)
        {
            Vector3 neck = (p.ShoulderL + p.ShoulderR) * 0.5f;
            return new List<Cap>
            {
                new Cap { Name = "頭", A = p.Head, B = p.Head, R = Head },
                new Cap { Name = "腰", A = p.Pelvis, B = p.Chest, R = Trunk },
                new Cap { Name = "胸", A = p.Chest, B = neck, R = Chest },
                new Cap { Name = "左上腕", A = p.ShoulderL, B = p.ElbowL, R = UpArm },
                new Cap { Name = "右上腕", A = p.ShoulderR, B = p.ElbowR, R = UpArm },
                new Cap { Name = "左前腕", A = p.ElbowL, B = p.HandL, R = ForeArm, Hand = true, Grip = p.GripL },
                new Cap { Name = "右前腕", A = p.ElbowR, B = p.HandR, R = ForeArm, Hand = true, Grip = p.GripR },
                new Cap { Name = "左腿", A = p.HipL, B = p.KneeL, R = Thigh },
                new Cap { Name = "右腿", A = p.HipR, B = p.KneeR, R = Thigh },
                new Cap { Name = "左脛", A = p.KneeL, B = p.AnkleL, R = Shin },
                new Cap { Name = "右脛", A = p.KneeR, B = p.AnkleR, R = Shin },
                new Cap { Name = "左足", A = p.AnkleL, B = p.ToeL, R = Foot },
                new Cap { Name = "右足", A = p.AnkleR, B = p.ToeR, R = Foot },
            };
        }

        static float SegSeg(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2)
        {
            Vector3 d1 = q1 - p1, d2 = q2 - p2, r = p1 - p2;
            float a = Vector3.Dot(d1, d1), e = Vector3.Dot(d2, d2), f = Vector3.Dot(d2, r), s, t;
            if (a <= 1e-9f && e <= 1e-9f) return r.magnitude;
            if (a <= 1e-9f) { s = 0f; t = Mathf.Clamp01(f / e); }
            else
            {
                float c = Vector3.Dot(d1, r);
                if (e <= 1e-9f) { t = 0f; s = Mathf.Clamp01(-c / a); }
                else
                {
                    float b = Vector3.Dot(d1, d2), den = a * e - b * b;
                    s = den > 1e-9f ? Mathf.Clamp01((b * f - c * e) / den) : 0f;
                    t = (b * s + f) / e;
                    if (t < 0f) { t = 0f; s = Mathf.Clamp01(-c / a); }
                    else if (t > 1f) { t = 1f; s = Mathf.Clamp01((b - c) / a); }
                }
            }
            return ((p1 + d1 * s) - (p2 + d2 * t)).magnitude;
        }

        static EditorApplication.CallbackFunction _cb;

        /// Writes one line per step: id, step, worst depth, the pairs deeper than `minDepth`, floating grips.
        public static string Run(string outPath, float minDepth = 0.03f)
        {
            if (!Application.isPlaying) return "NOT PLAYING";
            var mgr = Object.FindFirstObjectByType<BJJGameManager>();
            var rig = Object.FindFirstObjectByType<BJJPoseRig>();
            if (mgr == null || rig == null) return "no rig";
            mgr.enabled = false;

            var jobs = new List<KeyValuePair<string, ScenePoses>>();
            foreach (TechniqueSequence seq in BJJSequences.All)
                for (int i = 0; i < seq.Steps.Length; i++)
                    jobs.Add(new KeyValuePair<string, ScenePoses>(seq.Id + "\t" + (i + 1) + "/" + seq.Steps.Length, seq.Steps[i].Poses(0f)));

            var sb = new StringBuilder("id\tstep\tworst_cm\tpairs(下×上 cm)\tfloating\n");
            int idx = 0, frame = 0;
            if (_cb != null) EditorApplication.update -= _cb;
            _cb = () =>
            {
                if (!Application.isPlaying || idx >= jobs.Count)
                {
                    EditorApplication.update -= _cb; _cb = null;
                    File.WriteAllText(outPath, sb.ToString());
                    if (mgr != null) { rig.SetPoseOverride(null); mgr.enabled = true; }
                    return;
                }
                rig.SetPoseOverride(jobs[idx].Value, true);
                if (++frame < 3) return;
                frame = 0;
                List<Cap> bot = Caps(rig.BottomRender), top = Caps(rig.TopRender);
                float worst = 0f; var pairs = new List<KeyValuePair<float, string>>();
                var free = new StringBuilder();
                for (int pass = 0; pass < 2; pass++)
                {
                    List<Cap> mine = pass == 0 ? bot : top, other = pass == 0 ? top : bot;
                    foreach (Cap h in mine)
                    {
                        if (!h.Hand || h.Grip < 0.5f) continue;
                        float gap = float.MaxValue;
                        foreach (Cap o in other) gap = Mathf.Min(gap, SegSeg(h.B, h.B, o.A, o.B) - o.R);
                        if (gap > 0.07f) free.Append((pass == 0 ? "下" : "上") + h.Name.Substring(0, 1) + "手 " + (gap * 100f).ToString("F0") + "cm ");
                    }
                }
                foreach (Cap b in bot)
                    foreach (Cap t in top)
                    {
                        float depth = b.R + t.R - SegSeg(b.A, b.B, t.A, t.B);
                        if (depth > worst) worst = depth;
                        if (depth > minDepth) pairs.Add(new KeyValuePair<float, string>(depth, b.Name + "×" + t.Name + " " + (depth * 100f).ToString("F0")));
                    }
                pairs.Sort((x, y) => y.Key.CompareTo(x.Key));
                var ps = new StringBuilder();
                for (int i = 0; i < pairs.Count && i < 6; i++) ps.Append(pairs[i].Value + ", ");
                sb.Append(jobs[idx].Key + "\t" + (worst * 100f).ToString("F0") + "\t" + ps + "\t" + free + "\n");
                idx++;
            };
            EditorApplication.update += _cb;
            return "started " + jobs.Count;
        }
    }
}
