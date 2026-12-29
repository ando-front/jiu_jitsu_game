// PLATFORM — the procedure board (protocol_layer_v1 §5).
//
// Left: your own procedures, move by move, with the key for the next move.
// Right: what the opponent seems to be going for, and your answers to it.
// A learning aid, not the final state readout (that is colour grading): F2 hides it.

using UnityEngine;
using UnityEngine.InputSystem;

namespace BJJSimulator.Platform
{
    [RequireComponent(typeof(BJJGameManager))]
    public class BJJProtocolHud : MonoBehaviour
    {
        public bool Visible = true;

        BJJGameManager _mgr;
        GUIStyle _title, _line, _done, _next, _warn, _box;

        void Awake() { _mgr = GetComponent<BJJGameManager>(); }

        void Update()
        {
            var kb = Keyboard.current;
            if (kb != null && kb.f2Key.wasPressedThisFrame) Visible = !Visible;
        }

        void OnGUI()
        {
            BJJGui.Begin();
            if (!Visible || _mgr.Lifecycle.CurrentPhase != LifecyclePhase.Active || _mgr.Standing) return;
            EnsureStyles();
            GameState g = _mgr.CurrentGameState;
            PlayerRole role = _mgr.Provider.CurrentRole;

            // The open-guard exchange has its own procedures (open_guard_v1 §8).
            bool og = _mgr.OpenGuardActive;
            OpenGuardState ogs = _mgr.OpenGuard;
            long ogNow = (long)(Time.time * 1000f);
            // So has the pin exchange after a pass (pin_positions_v1).
            bool pin = _mgr.PinActive;
            PinState ps = _mgr.Pin;
            long pinNow = _mgr.PinClockMs;
            ProtoLine[] bottom = pin ? PinOps.BottomLines(ps, pinNow) : og ? OpenGuardOps.BottomLines(ogs, ogNow) : ProtocolOps.BottomLines(g);
            ProtoLine[] top = pin ? PinOps.TopLines(ps, pinNow) : og ? OpenGuardOps.TopLines(ogs, ogNow) : ProtocolOps.TopLines(g);
            ProtoAnswer[] topAnswers = pin ? PinOps.TopAnswers(ps, pinNow) : og ? OpenGuardOps.TopAnswers(ogs, ogNow) : ProtocolOps.TopAnswers(g);
            ProtoAnswer[] bottomAnswers = pin ? PinOps.BottomAnswers(ps, pinNow) : og ? OpenGuardOps.BottomAnswers(ogs, ogNow) : ProtocolOps.BottomAnswers(g);
            const float w = 330f, y0 = 84f;
            float xl = 12f, xr = BJJGui.Width - w - 12f;

            if (role == PlayerRole.Spectate)
            {
                DrawLines(xl, y0, w, "下の手順", bottom, false);
                float y = DrawLines(xr, y0, w, "上の手順", top, false);
                DrawAnswers(xr, y + 8f, w, "上の応手", topAnswers, false);
                return;
            }

            bool iAmBottom = role == PlayerRole.Bottom;
            bool keys = _mgr.Provider.SimpleKeysActive;
            float yl = DrawLines(xl, y0, w, "自分の手順", iAmBottom ? bottom : top, keys);
            if (!keys)
            {
                GUI.Box(new Rect(xl, yl + 8f, w, 26f), GUIContent.none, _box);
                GUI.Label(new Rect(xl + 10f, yl + 11f, w - 20f, 20f), BJJVirtualKeys.Glyph("Tab") + " で簡単操作に切り替え", _line);
            }

            ProtoLine[] theirs = iAmBottom ? top : bottom;
            int lead = ProtocolOps.Leading(theirs);
            string read = lead < 0 ? "まだ読めない" : theirs[lead].Name + "　" + theirs[lead].DoneCount + " / " + theirs[lead].Steps.Length;
            float yr = y0;
            GUI.Box(new Rect(xr, yr, w, 52f), GUIContent.none, _box);
            GUI.Label(new Rect(xr + 10f, yr + 4f, w - 20f, 22f), "相手の狙い", _title);
            GUI.Label(new Rect(xr + 10f, yr + 26f, w - 20f, 22f), read, lead < 0 ? _line : _next);
            yr += 60f;
            DrawAnswers(xr, yr, w, "応手", iAmBottom ? bottomAnswers : topAnswers, keys);
        }

        float DrawLines(float x, float y, float w, string title, ProtoLine[] lines, bool keys)
        {
            // Only the procedure that has come furthest shows every step; the others
            // show their next move, so five procedures still fit on the screen.
            int lead = ProtocolOps.Leading(lines);
            int rows = 1;
            // On a phone the other procedures are just their names.
            bool brief = BJJGui.Mobile;
            for (int i = 0; i < lines.Length; i++) rows += 1 + (i == lead || lines.Length == 1 ? lines[i].Steps.Length : brief ? 0 : 1);
            float h = rows * 20f + 10f;
            GUI.Box(new Rect(x, y, w, h), GUIContent.none, _box);
            float cy = y + 4f;
            GUI.Label(new Rect(x + 10f, cy, w - 20f, 22f), title, _title); cy += 22f;
            for (int i = 0; i < lines.Length; i++)
            {
                var ln = lines[i];
                bool expanded = i == lead || lines.Length == 1;
                GUI.Label(new Rect(x + 10f, cy, w - 20f, 20f),
                    ln.Name + "　" + ln.DoneCount + " / " + ln.Steps.Length, i == lead ? _next : _line);
                cy += 20f;
                bool nextShown = false;
                for (int s = 0; s < ln.Steps.Length; s++)
                {
                    var st = ln.Steps[s];
                    bool isNext = !st.Done && !nextShown;
                    if (isNext) nextShown = true;
                    if (!expanded && (!isNext || brief)) continue;
                    string key = keys && st.Key.Length > 0 && isNext ? "　[" + BJJVirtualKeys.Glyph(st.Key) + "]" : "";
                    GUI.Label(new Rect(x + 24f, cy, w - 34f, 20f),
                        (st.Done ? "✓ " : isNext ? "▶ " : "・ ") + st.Label + key,
                        st.Done ? _done : isNext ? _line : _done);
                    cy += 20f;
                }
            }
            return y + h;
        }

        void DrawAnswers(float x, float y, float w, string title, ProtoAnswer[] answers, bool keys)
        {
            int rows = 1 + Mathf.Max(1, answers.Length);
            for (int i = 0; i < answers.Length; i++) if (answers[i].Warn.Length > 0) rows++;
            float h = rows * 20f + 10f;
            GUI.Box(new Rect(x, y, w, h), GUIContent.none, _box);
            float cy = y + 4f;
            GUI.Label(new Rect(x + 10f, cy, w - 20f, 22f), title, _title); cy += 22f;
            if (answers.Length == 0) { GUI.Label(new Rect(x + 24f, cy, w - 34f, 20f), "いまは無い", _done); return; }
            for (int i = 0; i < answers.Length; i++)
            {
                var a = answers[i];
                string key = keys && a.Key.Length > 0 ? "　[" + BJJVirtualKeys.Glyph(a.Key) + "]" : "";
                GUI.Label(new Rect(x + 24f, cy, w - 34f, 20f), "▶ " + a.Label + key, _line); cy += 20f;
                if (a.Warn.Length > 0) { GUI.Label(new Rect(x + 38f, cy, w - 48f, 20f), "！ " + a.Warn, _warn); cy += 20f; }
            }
        }

        void EnsureStyles()
        {
            if (_title != null) return;
            _box = new GUIStyle(GUI.skin.box);
            var bg = new Texture2D(1, 1); bg.SetPixel(0, 0, new Color(0f, 0f, 0f, 0.62f)); bg.Apply();
            _box.normal.background = bg;
            _title = new GUIStyle(GUI.skin.label) { fontSize = 14, fontStyle = FontStyle.Bold };
            _title.normal.textColor = new Color(0.62f, 0.79f, 1f);
            _line = new GUIStyle(GUI.skin.label) { fontSize = 13 };
            _line.normal.textColor = Color.white;
            _next = new GUIStyle(_line) { fontStyle = FontStyle.Bold };
            _next.normal.textColor = new Color(1f, 0.86f, 0.45f);
            _done = new GUIStyle(_line);
            _done.normal.textColor = new Color(0.62f, 0.62f, 0.62f);
            _warn = new GUIStyle(_line) { fontSize = 12 };
            _warn.normal.textColor = new Color(1f, 0.55f, 0.4f);
        }
    }
}
