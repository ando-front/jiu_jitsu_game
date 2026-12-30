// PURE — procedures ("protocols") read off the GameState (protocol_layer_v1 §1).
//
// Nothing here changes the sim: it says how far each side's procedure has come,
// what the opponent seems to be going for, and which answers are on the table.

using System.Collections.Generic;

namespace BJJSimulator
{
    public struct ProtoStep
    {
        public string Label;
        public string Key;    // keyboard key for this move ("" = not a key press)
        public bool   Done;
        public string Why;    // one line: what this move is for (null = none)
    }

    public struct ProtoLine
    {
        public string      Name;
        public string      Goal;   // what the procedure gets you (null = none)
        public ProtoStep[] Steps;

        public int DoneCount
        {
            get { int n = 0; for (int i = 0; i < Steps.Length && Steps[i].Done; i++) n++; return n; }
        }
    }

    public struct ProtoAnswer
    {
        public string Label;
        public string Key;
        public string Warn;   // what this answer opens up ("" = nothing)
    }

    public static class ProtocolOps
    {
        static ProtoStep Step(string label, string key, bool done, string why = null) => new ProtoStep { Label = label, Key = key, Done = done, Why = why };

        static bool IsSleeve(GripZone z) => z == GripZone.SleeveL || z == GripZone.SleeveR;
        static bool IsCollar(GripZone z) => z == GripZone.CollarL || z == GripZone.CollarR;
        static bool Holds(HandFSM h, System.Func<GripZone, bool> zone) => h.State == HandState.Gripped && zone(h.Target);

        // Every step before 仕掛ける is ticked but the window is not offering the technique:
        // what is in the way, and the key that clears it ("" = just wait).
        public static bool BottomBlocked(GameState g, int line, out string why, out string key)
        {
            why = null; key = "";
            if (line < 0 || line >= BottomTechniques.Length || WindowOffers(g, BottomTechniques[line])) return false;
            Technique t = BottomTechniques[line];
            bool footOff = g.Bottom.LeftFoot.State == FootState.Unlocked || g.Bottom.RightFoot.State == FootState.Unlocked;
            bool cut = g.CutAttempts.Left.Kind == CutSlotKind.InProgress || g.CutAttempts.Right.Kind == CutSlotKind.InProgress;
            if (t == Technique.ScissorSweep && footOff) { why = "足のロックが外れている。掛け直すと出せる"; key = "F"; }
            else if (cut && t != Technique.HipBump) { why = "握りを切られかけて緩んでいる。握り直す"; key = "G"; }
            else if (g.NowMs < g.JudgmentWindow.CooldownUntilMs) why = "技の直後。少し待つ";
            else if (g.JudgmentWindow.State != JudgmentWindowState.Closed) why = "いまは別の技の機会。終わるのを待つ";
            else why = "まだ条件が足りない。握ったまま続ける";
            return true;
        }

        static bool WindowOffers(GameState g, Technique t)
        {
            if (g.JudgmentWindow.State != JudgmentWindowState.Open && g.JudgmentWindow.State != JudgmentWindowState.Opening) return false;
            var c = g.JudgmentWindow.Candidates;
            if (c == null) return false;
            for (int i = 0; i < c.Length; i++) if (c[i] == t) return true;
            return false;
        }

        public static string ZoneLabel(GripZone z)
        {
            if (IsSleeve(z)) return "袖";
            if (IsCollar(z)) return "襟";
            if (z == GripZone.Belt) return "帯";
            if (z == GripZone.WristL || z == GripZone.WristR) return "手首";
            return "";
        }

        // §1.1 — the attacker's procedures.
        public static ProtoLine[] BottomLines(GameState g)
        {
            var l = g.Bottom.LeftHand; var r = g.Bottom.RightHand;
            float mag = g.Top.PostureBreak.Magnitude, y = g.Top.PostureBreak.Y;
            bool pushing = g.Sustained.HipPushMs >= 300f;
            bool armOut  = g.Top.ArmExtractedLeft || g.Top.ArmExtractedRight;
            bool footOff = g.Bottom.LeftFoot.State == FootState.Unlocked || g.Bottom.RightFoot.State == FootState.Unlocked;
            bool tri = WindowOffers(g, Technique.Triangle), omo = WindowOffers(g, Technique.Omoplata);

            const string HoldGrip = "1 回押すと握ったままになる。もう一度押すと離す";
            return new[]
            {
                new ProtoLine { Name = "シザースイープ", Goal = "相手を横に倒して上になる（2 点）", Steps = new[]
                {
                    Step("左手で袖をつかむ", "Q", Holds(l, IsSleeve), "袖を持つと、相手は倒れる側に手を着けない"),
                    Step("右手で襟をつかむ", "O", Holds(r, IsCollar), "襟で上体を引きつける。" + HoldGrip),
                    Step("腰を押して崩す", "↑", mag >= 0.4f, "握ったまま押し続けると相手の姿勢が崩れる"),
                    Step("仕掛ける", "Space", WindowOffers(g, Technique.ScissorSweep), "崩れた瞬間に画面がゆっくりになる。その間に押す"),
                }},
                new ProtoLine { Name = "十字絞め", Goal = "両襟で首を絞める（一本）", Steps = new[]
                {
                    Step("左手で襟をつかむ", "W", Holds(l, IsCollar), "1 本目の襟。" + HoldGrip),
                    Step("右手で襟をつかむ", "O", Holds(r, IsCollar), "2 本目の襟で腕が首の前で交差する"),
                    Step("腰を押して深く崩す", "↑", mag >= 0.5f, "頭が下がるほど絞めが深く入る"),
                    Step("仕掛ける", "Space", WindowOffers(g, Technique.CrossCollar), "画面がゆっくりになったら押す。そのあと連打で絞める"),
                }},
                new ProtoLine { Name = "ヒップバンプ", Goal = "起き上がる勢いで相手を返す（2 点）", Steps = new[]
                {
                    Step("腰を押し続ける", "↑", pushing, "握りは要らない。押し続けて相手を後ろへ反らせる"),
                    Step("相手が上体を起こすのを待つ", "", y >= 0.7f || WindowOffers(g, Technique.HipBump), "押したまま待つ。相手が起きた所を狙う技"),
                    Step("仕掛ける", "Space", WindowOffers(g, Technique.HipBump), "画面がゆっくりになったら押す"),
                }},
                new ProtoLine { Name = "三角絞め", Goal = "足で首と腕を絞める（一本）", Steps = new[]
                {
                    Step("左手で袖をつかむ", "Q", Holds(l, IsSleeve), "引き出す腕を決める。" + HoldGrip),
                    Step("右手で襟をつかむ", "O", Holds(r, IsCollar), "頭を下げさせておく"),
                    Step("腰を引いて腕を引き出す（1.5 秒）", "↓", armOut || tri, "握ったまま引き続けると、相手の片腕が前に出る"),
                    Step("引いたまま足を開く", "F", (armOut && footOff) || tri, "足を解いて、首と腕にかける準備"),
                    Step("仕掛ける", "Space", tri, "画面がゆっくりになったら押す。そのあと連打で絞める"),
                }},
                new ProtoLine { Name = "オモプラッタ", Goal = "足で肩を極める（一本）", Steps = new[]
                {
                    Step("左手で袖をつかむ", "Q", Holds(l, IsSleeve), "極める腕を決める。" + HoldGrip),
                    Step("右手で襟をつかむ", "O", Holds(r, IsCollar), "上体を引きつけておく"),
                    Step("足を開く", "F", footOff || omo, "足を解いて、腰を回せるようにする"),
                    Step("腰を右に切りながら押す", "→+↑", omo || (footOff && y >= 0.6f && g.Top.PostureBreak.X < 0f), "2 つ同時に押し続ける。相手の肩の横に回り込む"),
                    Step("仕掛ける", "Space", omo, "画面がゆっくりになったら押す。そのあと連打で極める"),
                }},
            };
        }

        // The technique each closed-guard procedure ends in, in BottomLines order.
        public static readonly Technique[] BottomTechniques =
        {
            Technique.ScissorSweep, Technique.CrossCollar, Technique.HipBump, Technique.Triangle, Technique.Omoplata,
        };

        // §1.2 — the top's own procedure.
        public static ProtoLine[] TopLines(GameState g)
        {
            bool footOff = g.Bottom.LeftFoot.State == FootState.Unlocked || g.Bottom.RightFoot.State == FootState.Unlocked;
            bool passing = g.PassAttempt.Kind == PassAttemptKind.InProgress;
            bool gripL = g.Bottom.LeftHand.State == HandState.Gripped, gripR = g.Bottom.RightHand.State == HandState.Gripped;
            bool cutting = g.CutAttempts.Left.Kind == CutSlotKind.InProgress || g.CutAttempts.Right.Kind == CutSlotKind.InProgress;
            return new[]
            {
                new ProtoLine { Name = "握りを切る", Goal = "握られたままだと崩される。まず切る", Steps = new[]
                {
                    Step("相手が握るのを待つ", "", gripL || gripR || cutting, "袖や襟を握られると姿勢を崩される。握られたらすぐ切る"),
                    Step("握られた手を切る", gripL || !gripR ? "Q" : "E", cutting, "Q は画面の相手の左手、E は右手。握っている方を選ぶ"),
                    Step("1.5 秒かけて切り落とす", "", false, "相手が握り直すと耐えられる。次に切れるまで 1.5 秒かかる"),
                }},
                new ProtoLine { Name = "パスガード", Goal = "足を越えてサイドへ（3 点）", Steps = new[]
                {
                    Step("カウンターで足のロックを外させる", "Space", footOff || passing, "相手が技を仕掛けると右に「カウンター！」と出る。その間に押す"),
                    Step("二頭と膝を抑えてパスを仕掛ける", "Space", passing, "相手の足のロックが外れている間だけ仕掛けられる"),
                    Step("5 秒抑え切る", "", false, "握り直されたり足を戻されると止まる。止まったらやり直す"),
                }},
            };
        }

        // The procedure that has come furthest (-1 if none has started).
        public static int Leading(ProtoLine[] lines)
        {
            int best = -1, bestDone = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                int d = lines[i].DoneCount;
                if (d > bestDone) { best = i; bestDone = d; }
            }
            return best;
        }

        // §1.3 — what the top can answer with right now.
        public static ProtoAnswer[] TopAnswers(GameState g)
        {
            var a = new List<ProtoAnswer>(5);
            if (g.CounterWindow.State == CounterWindowState.Open)
                a.Add(new ProtoAnswer { Label = "カウンター！", Key = "Space", Warn = "" });

            if (g.TopArmExtracted.LeftSustainMs >= 300f || g.TopArmExtracted.RightSustainMs >= 300f ||
                g.Top.ArmExtractedLeft || g.Top.ArmExtractedRight)
                a.Add(new ProtoAnswer { Label = "袖を引かれている。上体を起こして腕を戻す", Key = "S",
                                        Warn = "腕が出たまま足を開かれると三角絞め。相手が押しに切り替えたらヒップバンプ" });

            AddCut(a, g, g.Bottom.LeftHand, HandSide.L, "Q");
            AddCut(a, g, g.Bottom.RightHand, HandSide.R, "E");

            if (g.Top.PostureBreak.Y >= 0.3f)
            {
                if (g.Sustained.HipPushMs >= 200f)
                    a.Add(new ProtoAnswer { Label = "ベースを張る", Key = "W", Warn = "押されている。いま上体を起こす (S) とヒップバンプ" });
                else
                    a.Add(new ProtoAnswer { Label = "上体を起こす", Key = "S", Warn = "" });
            }

            bool footOff = g.Bottom.LeftFoot.State == FootState.Unlocked || g.Bottom.RightFoot.State == FootState.Unlocked;
            if (footOff && (Holds(g.Bottom.LeftHand, IsSleeve) || Holds(g.Bottom.RightHand, IsSleeve)))
                a.Add(new ProtoAnswer { Label = "正対して横崩しを戻す", Key = "A", Warn = "腰を切られたままだとオモプラッタ" });
            if (footOff && g.PassAttempt.Kind != PassAttemptKind.InProgress && g.CounterWindow.State != CounterWindowState.Open)
                a.Add(new ProtoAnswer { Label = "パスを仕掛ける", Key = "Space", Warn = "抑え切る前に横へ崩されるとオモプラッタ" });
            return a.ToArray();
        }

        static void AddCut(List<ProtoAnswer> a, GameState g, HandFSM hand, HandSide side, string key)
        {
            if (hand.State != HandState.Gripped) return;
            bool cutting =
                (g.CutAttempts.Left.Kind  == CutSlotKind.InProgress && g.CutAttempts.Left.TargetAttackerSide  == side) ||
                (g.CutAttempts.Right.Kind == CutSlotKind.InProgress && g.CutAttempts.Right.TargetAttackerSide == side);
            string who = side == HandSide.L ? "相手の左手" : "相手の右手";
            a.Add(new ProtoAnswer
            {
                Label = who + "（" + ZoneLabel(hand.Target) + "）を切る" + (cutting ? "　…切っている" : ""),
                Key   = cutting ? "" : key,
                Warn  = "",
            });
        }

        // What the bottom can answer with right now.
        public static ProtoAnswer[] BottomAnswers(GameState g)
        {
            var a = new List<ProtoAnswer>(3);
            bool cutL = g.CutAttempts.Left.Kind == CutSlotKind.InProgress, cutR = g.CutAttempts.Right.Kind == CutSlotKind.InProgress;
            if (cutL || cutR)
                a.Add(new ProtoAnswer { Label = "握りを切りに来た。握り直して耐える", Key = "G", Warn = "放っておくと 1.5 秒で切られる" });

            bool footOff = g.Bottom.LeftFoot.State == FootState.Unlocked || g.Bottom.RightFoot.State == FootState.Unlocked;
            if (footOff)
            {
                // The foot cannot be hooked back for 0.9 s after it came off (state_machines §2.2).
                var off = g.Bottom.LeftFoot.State == FootState.Unlocked ? g.Bottom.LeftFoot : g.Bottom.RightFoot;
                long left = off.StateEnteredMs == BJJConst.SentinelTimeMs ? 0 : FootFSMOps.RehookDelayMs - (g.NowMs - off.StateEnteredMs);
                string warn = g.PassAttempt.Kind == PassAttemptKind.InProgress ? "パスされかけている" : "";
                if (left > 0)
                    a.Add(new ProtoAnswer { Label = "足を掛け直す（あと " + (left / 1000f).ToString("0.0") + " 秒）", Key = "", Warn = warn });
                else
                    a.Add(new ProtoAnswer { Label = "足を掛け直す", Key = "F", Warn = warn });
            }

            if (g.Top.PostureBreak.Y >= 0.3f && g.JudgmentWindow.State == JudgmentWindowState.Closed)
                a.Add(new ProtoAnswer { Label = "相手が起きてきたら押し続ける", Key = "↑", Warn = "" });
            return a.ToArray();
        }
    }
}
