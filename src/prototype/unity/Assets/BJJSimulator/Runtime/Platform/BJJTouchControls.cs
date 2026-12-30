// PLATFORM — on-screen stick and buttons for touch screens.
//
// Shown on phones and tablets, and anywhere a finger has touched the screen
// (F3 forces it on for a mouse). The buttons change with what the human is
// doing (BJJVirtualKeys.TouchTable) and press the same keys the keyboard does.

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;

namespace BJJSimulator.Platform
{
    [DefaultExecutionOrder(-200)]
    [RequireComponent(typeof(BJJGameManager))]
    public class BJJTouchControls : MonoBehaviour
    {
        public bool Force;

        BJJGameManager _mgr;
        bool _seenTouch;
        readonly List<Key> _held = new List<Key>();
        readonly List<Vector2> _pointers = new List<Vector2>();
        readonly List<int> _pointerIds = new List<int>();
        // Fingers that were on a button when the buttons changed: each must lift before it presses again.
        readonly List<int> _swallowed = new List<int>();
        readonly List<int> _onButton = new List<int>();
        const int MouseId = -1;
        // The button to press right now (BJJVirtualKeys.Urgent): its grown rect, -1 = none.
        int _urgent = -1;
        Rect _urgentRect;
        const float UrgentGrow = 18f;
        readonly List<Rect> _rects = new List<Rect>();
        BJJVirtualKeys.TouchButton[] _buttons = new BJJVirtualKeys.TouchButton[0];
        Key[] _stick;
        Vector2 _stickVec;
        GUIStyle _label, _dir, _urgentLabel;
        Texture2D _round;

        // Smaller on a phone's short virtual screen, so the fighters stay in view.
        static float ButtonW => BJJGui.Mobile ? 88f : 104f;
        static float ButtonH => BJJGui.Mobile ? 44f : 58f;
        static float StickR => BJJGui.Mobile ? 62f : 74f;
        const float Gap = 6f, Margin = 12f;

        public bool Visible => BJJGui.Mobile || _seenTouch || Force;

        void Awake() { _mgr = GetComponent<BJJGameManager>(); }

        Vector2 StickCentre => new Vector2(Margin + StickR + 6f, BJJGui.Height - Margin - StickR - 6f);

        // Bottom-right block, three columns, filled from the bottom row up so
        // the first buttons of a table sit on top.
        void Layout(InputContext ctx)
        {
            BJJVirtualKeys.TouchButton[] table = BJJVirtualKeys.TouchTable(ctx);
            bool assist = BJJVirtualKeys.AssistShown(ctx);
            _stick = BJJVirtualKeys.TouchStick(ctx);
            _rects.Clear();
            float W = BJJGui.Width, H = BJJGui.Height;
            int n = table.Length;
            float left;   // left edge of the block
            if (n == 1)
            {
                // One big button: confirm, tap out, mash.
                float bw = BJJGui.Mobile ? 150f : 190f, bh = BJJGui.Mobile ? 66f : 84f;
                _rects.Add(new Rect(W - Margin - bw, H - Margin - bh, bw, bh));
                left = W - Margin - bw;
            }
            else
            {
                const int cols = 3;
                int rows = (n + cols - 1) / cols;
                for (int i = 0; i < n; i++)
                {
                    int row = i / cols, col = i % cols;
                    float x = W - Margin - (cols - col) * (ButtonW + Gap) + Gap;
                    float y = H - Margin - (rows - row) * (ButtonH + Gap) + Gap;
                    _rects.Add(new Rect(x, y, ButtonW, ButtonH));
                }
                left = W - Margin - cols * (ButtonW + Gap) + Gap;
            }
            if (!assist) { _buttons = table; return; }
            // Easy mode: おまかせ sits to the left of the block, on the bottom row, a little
            // apart, so the block itself is the same in both modes.
            if (_withAssist == null || _withAssistFor != table)
            {
                _withAssist = new BJJVirtualKeys.TouchButton[n + 1];
                for (int i = 0; i < n; i++) _withAssist[i] = table[i];
                _withAssist[n] = BJJVirtualKeys.AssistButton;
                _withAssistFor = table;
            }
            _buttons = _withAssist;
            float aw = ButtonW + 16f, ah = ButtonH + 10f;
            _rects.Add(new Rect(left - 14f - aw, H - Margin - ah, aw, ah));
        }
        BJJVirtualKeys.TouchButton[] _withAssist, _withAssistFor;

        void Update()
        {
            if (Keyboard.current != null && Keyboard.current.f3Key.wasPressedThisFrame) Force = !Force;

            // Pointers in GUI space (origin top-left, virtual pixels).
            _pointers.Clear();
            _pointerIds.Clear();
            float s = BJJGui.Scale;
            var ts = Touchscreen.current;
            if (ts != null)
            {
                for (int i = 0; i < ts.touches.Count; i++)
                {
                    TouchControl t = ts.touches[i];
                    if (!t.press.isPressed) continue;
                    Vector2 p = t.position.ReadValue();
                    _pointers.Add(new Vector2(p.x / s, (Screen.height - p.y) / s));
                    _pointerIds.Add(t.touchId.ReadValue());
                }
                if (_pointers.Count > 0) _seenTouch = true;
            }
            var mouse = Mouse.current;
            if (_pointers.Count == 0 && Visible && mouse != null && mouse.leftButton.isPressed)
            {
                Vector2 p = mouse.position.ReadValue();
                _pointers.Add(new Vector2(p.x / s, (Screen.height - p.y) / s));
                _pointerIds.Add(MouseId);
            }

            _held.Clear();
            _stickVec = Vector2.zero;
            BJJVirtualKeys.TouchVisible = Visible;
            if (!Visible) { BJJVirtualKeys.SetTouch(_held, Vector2.zero, false); return; }

            BJJVirtualKeys.TouchButton[] before = _buttons;
            Layout(_mgr.CurrentInputContext);
            // The buttons changed under a finger that was already down on one: that finger must
            // lift first, or its hold would press whatever the new table put at that spot. Only
            // that finger: a thumb resting on the stick must not mute the other thumb's taps.
            if (_buttons != before)
                for (int i = 0; i < _onButton.Count; i++)
                    if (!_swallowed.Contains(_onButton[i])) _swallowed.Add(_onButton[i]);
            for (int i = _swallowed.Count - 1; i >= 0; i--)
                if (!_pointerIds.Contains(_swallowed[i])) _swallowed.RemoveAt(i);
            _onButton.Clear();
            // The urgent button grows over its neighbours, so a thumb in a hurry cannot miss it.
            _urgent = -1;
            if (BJJVirtualKeys.Urgent.HasValue)
                for (int b = 0; b < _rects.Count && b < _buttons.Length; b++)
                    if (_buttons[b].Key == BJJVirtualKeys.Urgent.Value)
                    {
                        Rect r = _rects[b];
                        r = new Rect(r.x - UrgentGrow, r.y - UrgentGrow, r.width + UrgentGrow * 2f, r.height + UrgentGrow * 2f);
                        r.x = Mathf.Min(r.x, BJJGui.Width - 4f - r.width);
                        r.y = Mathf.Min(r.y, BJJGui.Height - 4f - r.height);
                        _urgent = b; _urgentRect = r;
                        break;
                    }
            Vector2 c = StickCentre;
            for (int i = 0; i < _pointers.Count; i++)
            {
                Vector2 p = _pointers[i];
                bool onButton = false;
                // The grown button wins the area it covers.
                bool onUrgent = _urgent >= 0 && _urgentRect.Contains(p);
                for (int b = 0; b < _rects.Count; b++)
                    if (onUrgent ? b == _urgent : _rects[b].Contains(p))
                    {
                        // おまかせ is meant to be held through every change.
                        bool assistKey = _buttons[b].Key == Key.Enter;
                        if (assistKey || !_swallowed.Contains(_pointerIds[i])) _held.Add(_buttons[b].Key);
                        if (!assistKey && !_onButton.Contains(_pointerIds[i])) _onButton.Add(_pointerIds[i]);
                        onButton = true;
                    }
                if (onButton || _stick == null) continue;
                // Anywhere in the lower-left third steers the stick.
                if (p.x < BJJGui.Width * 0.36f && p.y > BJJGui.Height * 0.38f)
                {
                    Vector2 v = (p - c) / StickR;
                    v.y = -v.y;
                    _stickVec = Vector2.ClampMagnitude(v, 1f);
                }
            }
            if (_stick != null)
            {
                if (_stickVec.y > 0.45f) _held.Add(_stick[0]);
                if (_stickVec.y < -0.45f) _held.Add(_stick[1]);
                if (_stickVec.x < -0.45f) _held.Add(_stick[2]);
                if (_stickVec.x > 0.45f) _held.Add(_stick[3]);
            }
            BJJVirtualKeys.SetTouch(_held, _stickVec, _pointers.Count > 0);
        }

        static readonly string[] BottomDirs = { "押す", "引く", "腰を左へ", "腰を右へ" };
        static readonly string[] TopDirs = { "ベース", "起こす", "正対", "" };

        float _fpsT, _fps; int _fpsN;

        void LateUpdate()
        {
            _fpsN++; _fpsT += Time.unscaledDeltaTime;
            if (_fpsT >= 0.5f) { _fps = _fpsN / _fpsT; _fpsN = 0; _fpsT = 0f; }
        }

        void Start()
        {
            if (!BJJGui.Mobile) return;
            // Skinning runs on one CPU thread in a browser, and the Standard shader is paid per pixel.
            QualitySettings.skinWeights = SkinWeights.TwoBones;
            QualitySettings.antiAliasing = 0;
            QualitySettings.shadows = ShadowQuality.Disable;
            QualitySettings.globalTextureMipmapLimit = 1;
            foreach (Camera cam in Camera.allCameras) { cam.allowHDR = false; cam.allowMSAA = false; }
        }

        void OnGUI()
        {
            if (!Visible) return;
            BJJGui.Begin();
            GUI.depth = -10;
            EnsureStyles();
            Color prev = GUI.color;

            for (int i = 0; i < _rects.Count && i < _buttons.Length; i++)
            {
                if (i == _urgent) continue;   // drawn last, on top
                bool down = _held.Contains(_buttons[i].Key);
                GUI.color = down ? new Color(1f, 0.82f, 0.35f, 0.85f) : new Color(0.08f, 0.10f, 0.14f, 0.62f);
                GUI.DrawTexture(_rects[i], Texture2D.whiteTexture);
                GUI.color = down ? Color.black : Color.white;
                GUI.Label(_rects[i], _buttons[i].Label, _label);
            }

            if (_urgent >= 0 && _urgent < _buttons.Length)
            {
                // Flashes between orange and yellow about three times a second.
                float f = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 20f);
                bool down = _held.Contains(_buttons[_urgent].Key);
                GUI.color = Color.white;
                Rect o = _urgentRect;
                GUI.DrawTexture(new Rect(o.x - 3f, o.y - 3f, o.width + 6f, o.height + 6f), Texture2D.whiteTexture);
                GUI.color = down ? new Color(1f, 0.95f, 0.6f, 1f) : Color.Lerp(new Color(1f, 0.45f, 0.1f, 0.97f), new Color(1f, 0.85f, 0.2f, 0.97f), f);
                GUI.DrawTexture(o, Texture2D.whiteTexture);
                GUI.color = Color.black;
                GUI.Label(o, _buttons[_urgent].Label, _urgentLabel);
            }

            if (_stick != null)
            {
                Vector2 c = StickCentre;
                GUI.color = new Color(0.08f, 0.10f, 0.14f, 0.5f);
                GUI.DrawTexture(new Rect(c.x - StickR, c.y - StickR, StickR * 2f, StickR * 2f), _round);
                GUI.color = new Color(1f, 1f, 1f, 0.75f);
                const float knob = 30f;
                Vector2 k = c + new Vector2(_stickVec.x, -_stickVec.y) * (StickR - knob * 0.5f);
                GUI.DrawTexture(new Rect(k.x - knob, k.y - knob, knob * 2f, knob * 2f), _round);

                InputContext ctx = BJJVirtualKeys.Context;
                string[] dirs = ctx == InputContext.ClosedBottom ? BottomDirs
                              : ctx == InputContext.ClosedTop ? TopDirs
                              : null;   // the menu says what the stick does in its own last line
                if (dirs != null)
                {
                    GUI.color = new Color(1f, 1f, 1f, 0.9f);
                    // One line above the stick: labels beside or below it sit under the thumb or
                    // off-screen, and a second line runs into the procedure board on a phone.
                    string dl = "↑" + dirs[0] + "　↓" + dirs[1] + "　←" + dirs[2] + (dirs[3].Length > 0 ? "　→" + dirs[3] : "");
                    GUI.Label(new Rect(4f, c.y - StickR - 22f, 340f, 20f), dl, _dir);
                }
            }
            GUI.color = prev;
            GUI.Label(new Rect(BJJGui.Width - 70f, 2f, 66f, 18f), _fps.ToString("F0") + " fps", _dir);
        }

        void EnsureStyles()
        {
            if (_label != null) return;
            _label = new GUIStyle(GUI.skin.label) { fontSize = BJJGui.Mobile ? 14 : 16, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, wordWrap = true };
            _dir = new GUIStyle(GUI.skin.label) { fontSize = 12, alignment = TextAnchor.MiddleCenter };
            _urgentLabel = new GUIStyle(_label) { fontSize = BJJGui.Mobile ? 20 : 22 };
            const int n = 64;
            _round = new Texture2D(n, n, TextureFormat.RGBA32, false);
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(n * 0.5f, n * 0.5f)) / (n * 0.5f);
                    _round.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Clamp01((1f - d) * 12f)));
                }
            _round.Apply();
        }
    }
}
