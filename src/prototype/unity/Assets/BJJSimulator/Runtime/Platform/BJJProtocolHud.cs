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
        GUIStyle _title, _line, _done, _next, _warn, _box, _big, _key, _why, _wait;

        void Awake() { _mgr = GetComponent<BJJGameManager>(); }

        void Update()
        {
            var kb = Keyboard.current;
            if (kb != null && kb.f2Key.wasPressedThisFrame) Visible = !Visible;
        }

        void OnGUI()
        {
            BJJGui.Begin();
            if (!Visible || !_mgr.GuideOn || _mgr.Lifecycle.CurrentPhase != LifecyclePhase.Active) return;
            EnsureStyles();
            if (_mgr.Standing)
            {
                // Standing has no procedure board, except for the tutorial's lesson.
                if (_mgr.Tutorial && _mgr.Course == 6) DrawFocus(12f, 84f, 340f, _mgr.StandLessonLines(), 0, true);
                return;
            }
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
            const float w = 340f, y0 = 84f;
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
            ProtoLine[] mine = iAmBottom ? bottom : top;
            float yl = mine.Length > 1 ? DrawFocus(xl, y0, w, mine, _mgr.FocusIndex(mine), keys)
                                       : DrawLines(xl, y0, w, "自分の手順", mine, keys);
            // The keyboard's other control scheme: no use on a phone or with touch.
            if (!keys && !BJJGui.Mobile && BJJVirtualKeys.LastDevice != InputDeviceKind.Touch)
            {
                GUI.Box(new Rect(xl, yl + 8f, w, 26f), GUIContent.none, _box);
                GUI.Label(new Rect(xl + 10f, yl + 11f, w - 20f, 20f), BJJVirtualKeys.Glyph("Tab") + " で簡単操作に切り替え", _line);
            }

            // A tutorial opponent who does nothing has no aims to read and needs no answers.
            if (_mgr.Tutorial && _mgr.Course != 1) return;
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

        // One procedure opened in full — every step, the key for the move to make
        // now, and what that move is for — and the others as a single line.
        float DrawFocus(float x, float y, float w, ProtoLine[] lines, int focus, bool keys)
        {
            bool brief = BJJGui.Mobile;
            ProtoLine ln = lines[focus];
            int next = -1;
            for (int s = 0; s < ln.Steps.Length; s++) if (!ln.Steps[s].Done) { next = s; break; }
            bool hasGoal = !brief && !string.IsNullOrEmpty(ln.Goal);
            bool hasKey = next >= 0 && keys && ln.Steps[next].Key.Length > 0;
            // Every step ticked and the last one is the commit: the window is open right now.
            bool fireNow = next < 0 && keys && ln.Steps.Length > 0 && ln.Steps[ln.Steps.Length - 1].Key == "Space";
            // The closed guard's last step: 仕掛ける only works while the window offers the technique.
            string blockWhy = null, blockKey = "";
            bool blocked = next >= 0 && ln.Steps[next].Key == "Space" && !_mgr.OpenGuardActive && !_mgr.PinActive && !_mgr.Standing
                           && _mgr.Provider.CurrentRole == PlayerRole.Bottom
                           && ProtocolOps.BottomBlocked(_mgr.CurrentGameState, focus, out blockWhy, out blockKey);
            string why = next < 0 ? null : blocked ? blockWhy : ln.Steps[next].Why;
            bool hasWhy = !string.IsNullOrEmpty(why);
            // In a lesson only the lesson's procedure matters.
            // On a phone the stick's labels sit under the board in the closed guard: no room for the list.
            bool others = !_mgr.Tutorial && !(brief && BJJVirtualKeys.TouchVisible && BJJVirtualKeys.TouchStick(BJJVirtualKeys.Context) != null);
            // The reason and the other procedures wrap: measure them, so the box holds what it shows.
            float whyH = hasWhy ? Mathf.Max(18f, _why.CalcHeight(new GUIContent(why), w - 54f)) : 0f;
            string rest = "";
            if (others)
            {
                var sb = new System.Text.StringBuilder(brief ? "" : "ほかの技：");
                for (int i = 0; i < lines.Length; i++)
                {
                    if (i == focus) continue;
                    sb.Append(lines[i].Name).Append(' ').Append(lines[i].DoneCount).Append('/').Append(lines[i].Steps.Length).Append("　");
                }
                rest = sb.ToString();
            }
            float restH = others ? Mathf.Max(20f, _why.CalcHeight(new GUIContent(rest), w - 20f)) : 0f;
            float h = 8f + 20f + 24f + (hasGoal ? 18f : 0f) + ln.Steps.Length * 21f
                      + (hasKey || fireNow ? 26f : 0f) + whyH + (others ? restH + 2f : 0f) + 6f;
            GUI.Box(new Rect(x, y, w, h), GUIContent.none, _box);
            float cy = y + 4f;
            string pick = _mgr.Tutorial ? "レッスン " + (_mgr.Lesson + 1) + " / " + _mgr.LessonCount + "（" + BJJVirtualKeys.Glyph("N") + " で飛ばす）"
                        : "ねらう技（" + BJJVirtualKeys.Glyph("N") + " で切替" + (_mgr.FocusPinned ? "" : "・自動") + "）";
            GUI.Label(new Rect(x + 10f, cy, w - 20f, 20f), pick, _title); cy += 20f;
            GUI.Label(new Rect(x + 10f, cy, w - 20f, 24f), ln.Name + "　" + ln.DoneCount + " / " + ln.Steps.Length, _big); cy += 24f;
            if (hasGoal) { GUI.Label(new Rect(x + 10f, cy, w - 20f, 18f), ln.Goal, _why); cy += 18f; }
            for (int s = 0; s < ln.Steps.Length; s++)
            {
                var st = ln.Steps[s];
                bool isNext = s == next;
                GUI.Label(new Rect(x + 14f, cy, w - 24f, 21f),
                    (st.Done ? "✓ " : isNext ? "▶ " : "　 ") + (s + 1) + "　" + st.Label, st.Done ? _done : isNext ? _next : _line);
                cy += 21f;
                if (!isNext) continue;
                if (hasKey)
                {
                    GUI.Label(new Rect(x + 44f, cy, w - 54f, 26f),
                        blocked ? (blockKey.Length > 0 ? "先に：" + BJJVirtualKeys.Glyph(blockKey) : "まだ出せない") : "押す：" + BJJVirtualKeys.Glyph(st.Key),
                        blocked ? _wait : _key);
                    cy += 26f;
                }
                if (hasWhy)
                {
                    GUI.Label(new Rect(x + 44f, cy, w - 54f, whyH), why, _why);
                    cy += whyH;
                }
            }
            if (fireNow)
            {
                GUI.Label(new Rect(x + 44f, cy, w - 54f, 26f), "いま押す：" + BJJVirtualKeys.Glyph("Space"), _key);
                cy += 26f;
            }
            if (!others) return y + h;
            // The others: name and progress only.
            GUI.Label(new Rect(x + 10f, cy + 2f, w - 20f, restH), rest, _why);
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
            _big = new GUIStyle(_next) { fontSize = 17 };
            _key = new GUIStyle(_next) { fontSize = 17 };
            _key.normal.textColor = new Color(1f, 0.92f, 0.35f);
            _wait = new GUIStyle(_key);
            _wait.normal.textColor = new Color(1f, 0.6f, 0.45f);
            _why = new GUIStyle(_line) { fontSize = 12, wordWrap = true };
            _why.normal.textColor = new Color(0.72f, 0.80f, 0.90f);
            _warn = new GUIStyle(_line) { fontSize = 12 };
            _warn.normal.textColor = new Color(1f, 0.55f, 0.4f);
        }
    }
}
