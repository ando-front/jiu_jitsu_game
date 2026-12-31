// EDITOR — WebGL build for distribution on the web.
//
// BJJ → Build WebGL writes a static site (index.html + Build/) to
// ~/GitHub/jjg-web-build (outside the iCloud-synced project), or to the
// folder given with -bjjWebOut. Gzip with the decompression fallback, so the
// files work on hosts that cannot set Content-Encoding (GitHub Pages).

using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace BJJSimulator.EditorTools
{
    public static class BJJWebBuild
    {
        [MenuItem("BJJ/Build WebGL")]
        public static void Build()
        {
            string outDir = ArgValue("-bjjWebOut")
                ?? Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), "GitHub/jjg-web-build");
            Directory.CreateDirectory(outDir);

            PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Gzip;
            PlayerSettings.WebGL.decompressionFallback = true;
            PlayerSettings.WebGL.dataCaching = true;
            // File names carry a hash of their content: a browser that cached the last build can
            // never mix its old data file with the new code (which showed up as "level0 is corrupted").
            PlayerSettings.WebGL.nameFilesAsHashes = true;
            PlayerSettings.runInBackground = true;

            int stale = RemoveStaleTypeDbCopies();
            if (stale > 0) Debug.Log("BJJWebBuild: removed " + stale + " stale copies from Library/BuildPlayerData");

            var opts = new BuildPlayerOptions
            {
                scenes = new[] { "Assets/Scenes/BJJ.unity" },
                locationPathName = outDir,
                target = BuildTarget.WebGL,
                // -bjjWebClean (or BJJWebBuild.Clean = true): throw the build cache away first.
                options = Clean || HasArg("-bjjWebClean") ? BuildOptions.CleanBuildCache : BuildOptions.None,
            };
            BuildReport report = BuildPipeline.BuildPlayer(opts);
            BuildSummary s = report.summary;
            // Phones report a device pixel ratio of 3; drawing every pixel is the first thing to give up.
            string index = Path.Combine(outDir, "index.html");
            if (File.Exists(index))
            {
                string html = File.ReadAllText(index);
                html = html.Replace("// config.devicePixelRatio = 1;",
                                    "config.devicePixelRatio = Math.min(window.devicePixelRatio || 1, 1.5);");
                // The layout is for a phone held sideways; upright, say so instead of a cramped screen.
                if (!html.Contains("id=\"rotate-note\""))
                    html = html.Replace("</body>",
                        "<style>#rotate-note{display:none;position:fixed;top:0;left:0;right:0;bottom:0;z-index:50;background:#0b1220;color:#fff;"
                        + "font:20px/1.8 sans-serif;align-items:center;justify-content:center;text-align:center}"
                        + "@media (orientation:portrait) and (pointer:coarse){#rotate-note{display:flex}}</style>"
                        + "<div id=\"rotate-note\">スマホを横向きにしてください<br>（画面の回転ロックは解除）</div>\n</body>");
                File.WriteAllText(index, html);
            }
            Debug.Log("BJJWebBuild: " + s.result + " — " + (s.totalSize / (1024f * 1024f)).ToString("F1") + " MB, "
                      + s.totalTime.TotalSeconds.ToString("F0") + " s, " + s.totalErrors + " errors → " + outDir);
        }

        // The project sits in an iCloud-synced folder, and iCloud leaves conflict copies beside the
        // files Unity rewrites on every build ("TypeDb-All 2.json", "RuntimeInitializeOnLoads 3.json").
        // Unity reads every TypeDb file in the folder and keeps the FIRST declaration of a class, so
        // an old copy wins: the scene is written with last week's field list while the player reads
        // today's. That showed up as "level0 is corrupted" and as fields reading false in WebGL only
        // (the build log says "TypeDB: Class ... was already registered"). Clear the copies first.
        public static int RemoveStaleTypeDbCopies()
        {
            int n = 0;
            string root = Path.Combine(Directory.GetCurrentDirectory(), "Library/BuildPlayerData");
            if (!Directory.Exists(root)) return 0;
            foreach (string f in Directory.GetFiles(root, "*.json", SearchOption.AllDirectories))
            {
                if (!System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f), @" \d+\.json$")) continue;
                File.Delete(f);
                n++;
            }
            return n;
        }

        public static bool Clean;
        static bool HasArg(string flag) => System.Array.IndexOf(System.Environment.GetCommandLineArgs(), flag) >= 0;

        static string ArgValue(string flag)
        {
            string[] args = System.Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == flag) return args[i + 1];
            return null;
        }
    }
}
