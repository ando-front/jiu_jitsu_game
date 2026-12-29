// PLATFORM — match scoreboard and the referee's spoken call (match mode only).
// Points / advantages / penalties for white (bottom) and blue (top), and the clock.

using UnityEngine;

namespace BJJSimulator.Platform
{
    [RequireComponent(typeof(BJJGameManager))]
    public class BJJMatchHud : MonoBehaviour
    {
        const float CallHoldS = 1.8f;

        static readonly Color White = new Color(0.96f, 0.96f, 0.96f);
        static readonly Color Blue  = new Color(0.45f, 0.62f, 1.0f);

        BJJGameManager _mgr;
        string _call = "";
        float _callUntil;
        GUIStyle _box, _score, _clock, _small, _callStyle;

        void Awake()
        {
            _mgr = GetComponent<BJJGameManager>();
            _mgr.OnRefCall += HandleCall;
        }

        void OnDestroy() { if (_mgr != null) _mgr.OnRefCall -= HandleCall; }

        void HandleCall(RefCall c)
        {
            string side = BJJFinishDirector.SideLabel(c.Side);
            switch (c.Kind)
            {
                case RefCallKind.Combate:   _call = "コンバッチ！（始め）"; break;
                case RefCallKind.Parou:     _call = "パロウ！（待て）"; break;
                case RefCallKind.Points:    _call = side + "　" + c.Amount + " 点"; break;
                case RefCallKind.Advantage: _call = side + "　アドバンテージ"; break;
                case RefCallKind.Penalty:   _call = "ルーチ！　" + side + "に反則 " + c.Amount + " 回目" + PenaltyEffect(c.Amount); break;
                case RefCallKind.Winner:    _call = side + "の勝ち"; break;
            }
            _callUntil = Time.time + CallHoldS;
        }

        static string PenaltyEffect(int n)
        {
            if (n == 2) return "（相手にアドバンテージ）";
            if (n == 3) return "（相手に 2 点）";
            if (n >= MatchOps.DisqualifyAtPenalty) return "（失格）";
            return "";
        }

        void OnGUI()
        {
            BJJGui.Begin();
            if (_mgr.Mode != GameMode.Match || _mgr.Lifecycle.CurrentPhase == LifecyclePhase.Prompt) return;
            EnsureStyles();
            var m = _mgr.Match;

            const float w = 520f, h = 64f;
            float x = (BJJGui.Width - w) * 0.5f, y = 8f;
            GUI.Box(new Rect(x, y, w, h), GUIContent.none, _box);

            // Each tally sits on the side of the screen its fighter is on.
            UpdateWhiteOnLeft();
            Rect left = new Rect(x + 8f, y, 190f, h), right = new Rect(x + w - 198f, y, 190f, h);
            DrawSide(_whiteOnLeft ? left : right, "白" + _mgr.PositionLabel(MatchSide.White), m.White, White, m.StallWhiteMs);
            DrawSide(_whiteOnLeft ? right : left, "青" + _mgr.PositionLabel(MatchSide.Blue), m.Blue, Blue, m.StallBlueMs);

            int total = Mathf.CeilToInt(m.RemainingMs / 1000f);
            _clock.normal.textColor = total <= 30 && !m.Free ? new Color(1f, 0.55f, 0.4f) : Color.white;
            GUI.Label(new Rect(x + 198f, y + 4f, w - 396f, 34f), m.Free ? "練習" : (total / 60) + ":" + (total % 60).ToString("00"), _clock);
            _small.normal.textColor = new Color(0.8f, 0.8f, 0.8f);
            GUI.Label(new Rect(x + 198f, y + 38f, w - 396f, 20f), m.Free ? "時間無制限" : _mgr.ModeLabel, _small);

            // Standing phase: what the human can do.
            string hint = _mgr.GuideOn ? _mgr.StandHint : "";
            if (hint.Length > 0)
            {
                float hw = Mathf.Min(BJJGui.Width - 40f, 760f);
                float hh = hint.IndexOf('\n') >= 0 ? 62f : 34f;
                // With on-screen controls along the bottom, the hint goes under the scoreboard.
                float hy = BJJVirtualKeys.TouchVisible ? y + h + 44f : BJJGui.Height - hh - 12f;
                GUI.Box(new Rect((BJJGui.Width - hw) * 0.5f, hy, hw, hh), hint, _callStyle);
            }

            // Submission fight: how close the hold is to a tap.
            var sub = _mgr.Submission;
            if (sub.Live)
            {
                float bw = 360f, bx = (BJJGui.Width - bw) * 0.5f, by = BJJGui.Height - 124f;
                GUI.Box(new Rect(bx, by, bw, 14f), GUIContent.none, _box);
                Color prev = GUI.color;
                GUI.color = Color.Lerp(new Color(0.95f, 0.8f, 0.3f), new Color(0.95f, 0.25f, 0.2f), sub.Tightness);
                GUI.DrawTexture(new Rect(bx + 2f, by + 2f, (bw - 4f) * sub.Tightness, 10f), Texture2D.whiteTexture);
                GUI.color = prev;
                // The keys and the read of the other side are in the result label (BJJFinishDirector).
            }

            if (Time.time < _callUntil)
            {
                float cw = Mathf.Min(BJJGui.Width - 40f, 620f);
                GUI.Box(new Rect((BJJGui.Width - cw) * 0.5f, y + h + 6f, cw, 34f), _call, _callStyle);
            }
        }

        // Follows the fighters only when they are clearly apart on screen (standing,
        // or after a sweep has settled); tangled on the mat, the board stays put.
        bool _whiteOnLeft = true;
        BJJHumanoidPoseBinder _binder;
        void UpdateWhiteOnLeft()
        {
            if (_binder == null) _binder = GetComponent<BJJHumanoidPoseBinder>();
            Camera cam = Camera.main;
            if (_binder == null || cam == null || _binder.Bottom == null || _binder.Top == null) return;
            if (!_binder.Bottom.isHuman || !_binder.Top.isHuman) return;
            // Avatar_Bottom is the white fighter, Avatar_Top the blue one (whichever rig body each drives).
            float wx = cam.WorldToScreenPoint(_binder.Bottom.GetBoneTransform(HumanBodyBones.Hips).position).x;
            float bx = cam.WorldToScreenPoint(_binder.Top.GetBoneTransform(HumanBodyBones.Hips).position).x;
            if (Mathf.Abs(wx - bx) >= Screen.width * 0.07f) _whiteOnLeft = wx < bx;
        }

        void DrawSide(Rect r, string name, SideTally t, Color c, float stallMs)
        {
            _score.normal.textColor = c;
            // A long position name ("白（スパイダー）") in smaller type, so it stays on one line.
            _score.fontSize = name.Length > 5 ? 17 : 24;
            GUI.Label(new Rect(r.x, r.y + 4f, r.width, 34f), name + "  " + t.Points, _score);
            // Warn when the 20-second stalling clock is two thirds gone.
            bool warn = stallMs >= MatchOps.StallLimitMs * 0.66f;
            _small.normal.textColor = warn ? new Color(1f, 0.6f, 0.3f) : new Color(0.8f, 0.8f, 0.8f);
            GUI.Label(new Rect(r.x, r.y + 38f, r.width, 20f),
                "A " + t.Advantages + "　反則 " + t.Penalties + (warn ? "　動いて！" : ""), _small);
        }

        void EnsureStyles()
        {
            if (_box != null) return;
            var bg = new Texture2D(1, 1) { hideFlags = HideFlags.DontSave };
            bg.SetPixel(0, 0, new Color(0f, 0f, 0f, 0.72f)); bg.Apply();
            _box = new GUIStyle(GUI.skin.box); _box.normal.background = bg;
            _score = new GUIStyle(GUI.skin.label) { fontSize = 24, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            _clock = new GUIStyle(GUI.skin.label) { fontSize = 28, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            _small = new GUIStyle(GUI.skin.label) { fontSize = 13, alignment = TextAnchor.MiddleCenter };
            _callStyle = new GUIStyle(GUI.skin.box) { fontSize = 18, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            _callStyle.normal.background = bg; _callStyle.normal.textColor = new Color(1f, 0.9f, 0.4f);
        }
    }
}
