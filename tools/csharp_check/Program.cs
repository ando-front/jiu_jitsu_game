// Checks the C# pose port against the TypeScript reference
// (Tests/EditMode/Golden/pose_golden.json). Prints one line per scene and a
// total; exits non-zero when anything that was matching has stopped matching
// is not tracked here — read the counts.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using BJJSimulator;
using BJJSimulator.Platform;

namespace PoseCheck
{
    static class Program
    {
        const float Tol = 2e-3f;
        static readonly HashSet<string> WrapFields = new HashSet<string>
        {
            "shoulderPitch", "shoulderRoll", "shoulderYaw", "hipPitch", "hipYaw", "hipRoll",
        };

        static string Pascal(string snake) =>
            string.Concat(snake.Split('_').Select(w => w.Length == 0 ? "" : char.ToUpperInvariant(w[0]) + w.Substring(1).ToLowerInvariant()));

        static T ParseEnum<T>(string snake) where T : struct => (T)Enum.Parse(typeof(T), Pascal(snake));

        static LimbSnapshot Hand(JsonElement e, bool defender)
        {
            var h = new LimbSnapshot { State = HandState.Idle, SinceMs = -1f };
            if (e.ValueKind != JsonValueKind.Object) return h;
            h.State = ParseEnum<HandState>(e.GetProperty("state").GetString());
            if (e.TryGetProperty("sinceMs", out var since)) h.SinceMs = since.GetSingle();
            if (e.TryGetProperty("target", out var t) && t.ValueKind == JsonValueKind.String)
            {
                if (defender) h.BaseTarget = ParseEnum<BaseZone>(t.GetString());
                else h.Target = ParseEnum<GripZone>(t.GetString());
            }
            return h;
        }

        static float F(JsonElement o, string name, float dflt) =>
            o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetSingle() : dflt;
        static bool B(JsonElement o, string name) =>
            o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

        static BottomPoseInputs Bottom(JsonElement o, float tMs)
        {
            var b = new BottomPoseInputs
            {
                NowMs = tMs, Stamina = F(o, "stamina", 1f), Guard = GuardState.Closed,
                LeftHand = Hand(default, false), RightHand = Hand(default, false),
                LeftFoot = FootState.Locked, RightFoot = FootState.Locked,
                HipAngle = F(o, "hipAngle", 0f), HipPush = F(o, "hipPush", 0f), HipLateral = F(o, "hipLateral", 0f),
                GripStrengthL = F(o, "gripStrengthL", 0f), GripStrengthR = F(o, "gripStrengthR", 0f),
                WindowOpen = B(o, "windowOpen"),
            };
            if (o.TryGetProperty("guard", out var g)) b.Guard = ParseEnum<GuardState>(g.GetString());
            if (o.TryGetProperty("leftHand", out var lh)) b.LeftHand = Hand(lh, false);
            if (o.TryGetProperty("rightHand", out var rh)) b.RightHand = Hand(rh, false);
            if (o.TryGetProperty("leftFootState", out var lf)) b.LeftFoot = ParseEnum<FootState>(lf.GetString());
            if (o.TryGetProperty("rightFootState", out var rf)) b.RightFoot = ParseEnum<FootState>(rf.GetString());
            if (o.TryGetProperty("windowTechnique", out var wt) && wt.ValueKind == JsonValueKind.String)
            { b.HasWindowTechnique = true; b.WindowTechnique = ParseEnum<Technique>(wt.GetString()); }
            return b;
        }

        static TopPoseInputs Top(JsonElement o, float tMs)
        {
            var t = new TopPoseInputs
            {
                NowMs = tMs, Stamina = F(o, "stamina", 1f),
                LeftHand = Hand(default, true), RightHand = Hand(default, true),
                PostureBreakX = F(o, "postureBreakX", 0f), PostureBreakY = F(o, "postureBreakY", 0f),
                WeightForward = F(o, "weightForward", 0f), WeightLateral = F(o, "weightLateral", 0f),
                ArmExtractedL = B(o, "armExtractedL"), ArmExtractedR = B(o, "armExtractedR"),
                CounterWindowOpen = B(o, "counterWindowOpen"),
            };
            if (o.TryGetProperty("leftHand", out var lh)) t.LeftHand = Hand(lh, true);
            if (o.TryGetProperty("rightHand", out var rh)) t.RightHand = Hand(rh, true);
            if (o.TryGetProperty("passElapsedMs", out var p) && p.ValueKind == JsonValueKind.Number) { t.HasPass = true; t.PassElapsedMs = p.GetSingle(); }
            if (o.TryGetProperty("cutElapsedLMs", out var cl) && cl.ValueKind == JsonValueKind.Number) { t.HasCutL = true; t.CutElapsedLMs = cl.GetSingle(); }
            if (o.TryGetProperty("cutElapsedRMs", out var cr) && cr.ValueKind == JsonValueKind.Number) { t.HasCutR = true; t.CutElapsedRMs = cr.GetSingle(); }
            return t;
        }

        static float[] Flat(BodyPose p) => new[]
        {
            p.PelvisX, p.PelvisY, p.PelvisZ, p.PelvisPitch, p.PelvisYaw, p.PelvisRoll,
            p.TorsoPitch, p.TorsoYaw, p.TorsoRoll, p.TorsoTremor, p.HeadPitch, p.HeadYaw, p.Breath,
            p.ArmL.ShoulderPitch, p.ArmL.ShoulderRoll, p.ArmL.ShoulderYaw, p.ArmL.ElbowBend, p.ArmL.Tremor, p.ArmL.Grip,
            p.ArmR.ShoulderPitch, p.ArmR.ShoulderRoll, p.ArmR.ShoulderYaw, p.ArmR.ElbowBend, p.ArmR.Tremor, p.ArmR.Grip,
            p.LegL.HipPitch, p.LegL.HipYaw, p.LegL.HipRoll, p.LegL.KneeBend, p.LegL.Ankle,
            p.LegR.HipPitch, p.LegR.HipYaw, p.LegR.HipRoll, p.LegR.KneeBend, p.LegR.Ankle,
        };

        static List<string> Diff(string who, string[] fields, float[] got, JsonElement want)
        {
            var bad = new List<string>();
            int i = 0;
            foreach (var w in want.EnumerateArray())
            {
                float d = got[i] - w.GetSingle();
                string leaf = fields[i].Contains('.') ? fields[i].Split('.')[1] : fields[i];
                if (WrapFields.Contains(leaf))
                {
                    d = (float)Math.IEEERemainder(d, 2 * Math.PI);
                }
                if (Math.Abs(d) > Tol || float.IsNaN(d)) bad.Add($"{who}.{fields[i]} got {got[i]:F3} want {w.GetSingle():F3}");
                i++;
            }
            return bad;
        }

        // Scene / sequence ids the C# side can produce. Returns false when the
        // generator is not ported yet.
        static bool TryScene(JsonElement s, float tMs, out ScenePoses poses)
        {
            poses = default;
            if (s.TryGetProperty("input", out var input))
            {
                poses = BJJPose.ComputeScenePoses(Bottom(input.GetProperty("bottom"), tMs), Top(input.GetProperty("top"), tMs));
                return true;
            }
            if (s.TryGetProperty("finish", out var fin))
            {
                FinishPoses f = BJJPose.ComputeFinishPoses(ParseEnum<FinishKind>(fin.GetString()), tMs);
                poses = new ScenePoses { Bottom = f.Bottom, Top = f.Top };
                return true;
            }
            return Ported.TryGenerator(s.GetProperty("generator").GetString(), tMs, out poses);
        }

        static int Main(string[] args)
        {
            string root = AppContext.BaseDirectory;
            while (root != null && !Directory.Exists(Path.Combine(root, "src", "prototype"))) root = Path.GetDirectoryName(root);
            string path = Path.Combine(root, "src", "prototype", "unity", "Assets", "BJJSimulator", "Tests", "EditMode", "Golden", "pose_golden.json");
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            string[] fields = doc.RootElement.GetProperty("fields").EnumerateArray().Select(f => f.GetString()).ToArray();
            bool verbose = args.Contains("-v");
            string only = args.FirstOrDefault(a => !a.StartsWith("-"));

            int ok = 0, bad = 0, skipped = 0;
            var failing = new SortedSet<string>();
            foreach (var s in doc.RootElement.GetProperty("scenes").EnumerateArray())
            {
                string id = s.GetProperty("id").GetString();
                if (only != null && id != only) continue;
                float tMs = s.GetProperty("tMs").GetSingle();
                if (!TryScene(s, tMs, out ScenePoses poses)) { skipped++; continue; }
                var d = Diff("bottom", fields, Flat(poses.Bottom), s.GetProperty("bottom"));
                d.AddRange(Diff("top", fields, Flat(poses.Top), s.GetProperty("top")));
                if (d.Count == 0) { ok++; continue; }
                bad++;
                failing.Add(id);
                if (verbose || only != null) Console.WriteLine($"  {id} @{tMs}: {d.Count} off — " + string.Join("; ", d.Take(only != null ? 40 : 4)));
            }
            Console.WriteLine($"scenes: {ok} match, {bad} differ, {skipped} not ported");
            if (failing.Count > 0) Console.WriteLine("  differing: " + string.Join(", ", failing));

            int sok = 0, sbad = 0, sskip = 0;
            var sfailing = new SortedSet<string>();
            foreach (var s in doc.RootElement.GetProperty("sequences").EnumerateArray())
            {
                string id = s.GetProperty("id").GetString();
                if (only != null && id != only) continue;
                float tMs = s.GetProperty("tMs").GetSingle();
                if (!Ported.TrySequence(id, tMs, out ScenePoses poses)) { sskip++; continue; }
                var d = Diff("bottom", fields, Flat(poses.Bottom), s.GetProperty("bottom"));
                d.AddRange(Diff("top", fields, Flat(poses.Top), s.GetProperty("top")));
                if (d.Count == 0) { sok++; continue; }
                sbad++;
                sfailing.Add(id);
                if (verbose || only != null) Console.WriteLine($"  {id} @{tMs}: {d.Count} off — " + string.Join("; ", d.Take(only != null ? 40 : 4)));
            }
            Console.WriteLine($"sequence samples: {sok} match, {sbad} differ, {sskip} not ported");
            if (sfailing.Count > 0) Console.WriteLine("  differing: " + string.Join(", ", sfailing));
            return 0;
        }
    }

    // What the C# side has ported beyond ComputeScenePoses / ComputeFinishPoses.
    // Fill these in as units B–D land.
    static class Ported
    {
        public static bool TryGenerator(string id, float tMs, out ScenePoses poses)
        {
            switch (id)
            {
                case "standing": poses = BJJPose.ComputeGuardPullPoses(tMs, 0f); return true;
                case "back_control": poses = BJJPose.ComputeBackControlPoses(tMs, 0f); return true;
                case "mount_top": poses = BJJPose.ComputeMountPoses(tMs); return true;
                case "mount_bottom": poses = BJJPose.ComputeOpponentMountPoses(tMs, 1f); return true;
                case "half_guard": poses = BJJPose.ComputeHalfGuardPoses(tMs, 0f); return true;
                case "turtle": poses = BJJPose.ComputeTurtlePoses(tMs, 0f); return true;
                case "knee_on_belly": poses = BJJPose.ComputeKneeOnBellyPoses(tMs, 1f); return true;
                default: poses = default; return false;
            }
        }

        public static bool TrySequence(string id, float tMs, out ScenePoses poses)
        {
            poses = default;
            foreach (var q in BJJSequences.All)
            {
                if (q.Id != id) continue;
                poses = BJJSequences.Sample(q, tMs, tMs).Poses;
                return true;
            }
            return false;
        }
    }
}
