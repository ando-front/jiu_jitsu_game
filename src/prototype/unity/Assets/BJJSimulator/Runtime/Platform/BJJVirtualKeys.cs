// PLATFORM — one set of "keys" for keyboard, gamepad and touch.
//
// The game's one-move-one-key controls were written against the keyboard.
// A gamepad button or an on-screen button presses the same key here, so every
// reader (BJJInputProvider, BJJGameManager) asks Down(Key) and does not care
// which device it came from. What a pad button means depends on what the
// human is doing right now (InputContext).

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace BJJSimulator.Platform
{
    public enum InputContext
    {
        None, Prompt, Paused, Standing, ClosedBottom, ClosedTop, OpenBottom, OpenTop, PinBottom, PinTop,
        SubmissionAttack, SubmissionDefend, Ended,
    }

    public enum InputDeviceKind { Keyboard, Gamepad, Touch }

    public enum PadControl
    {
        LT, RT, LB, RB, South, East, West, North,
        DUp, DDown, DLeft, DRight, LSUp, LSDown, LSLeft, LSRight, Select,
    }

    public struct PadBinding
    {
        public PadControl Control; public Key Key;
        public PadBinding(PadControl c, Key k) { Control = c; Key = k; }
    }

    public static class BJJVirtualKeys
    {
        static readonly HashSet<Key> _pad = new HashSet<Key>();
        static readonly HashSet<Key> _touch = new HashSet<Key>();
        // Easy mode: the key the "おまかせ" button presses for the player this frame.
        static readonly HashSet<Key> _assist = new HashSet<Key>();
        // Easy mode is on: the on-screen controls get the おまかせ button.
        public static bool AssistOffered;
        // The on-screen button that answers what is happening right now (握り直す while a grip is
        // being cut): drawn larger and flashing. null = none.
        public static Key? Urgent;
        // The human's open guard is being passed: OpenBottom shows the retention answers instead.
        public static bool Retaining;
        public static void SetAssist(Key? k, List<Key> held)
        {
            _assist.Clear();
            if (k.HasValue) _assist.Add(k.Value);
            for (int i = 0; held != null && i < held.Count; i++) _assist.Add(held[i]);
        }
        // Enter on the keyboard, R3 (right stick click) on a pad, the おまかせ button on touch.
        public static bool AssistDown
        {
            get
            {
                var kb = Keyboard.current; var pad = Gamepad.current;
                return (kb != null && (kb[Key.Enter].isPressed || kb[Key.NumpadEnter].isPressed))
                    || (pad != null && pad.rightStickButton.isPressed) || _touch.Contains(Key.Enter);
            }
        }
        public static string AssistName =>
            LastDevice == InputDeviceKind.Touch ? "「おまかせ」" : LastDevice == InputDeviceKind.Gamepad ? "R3（右スティック押し込み）" : "Enter";
        public static bool KeyByName(string name, out Key k) => Names.TryGetValue(name, out k);

        public static InputDeviceKind LastDevice { get; private set; } =
            Application.isMobilePlatform ? InputDeviceKind.Touch : InputDeviceKind.Keyboard;
        // True while the on-screen controls are drawn: HUDs keep clear of them.
        public static bool TouchVisible;
        public static InputContext Context { get; private set; } = InputContext.None;
        // Select held on the pause screen.
        public static bool PadMenu { get; private set; }
        // Analog movement from the on-screen stick (screen-relative, −1..1).
        public static Vector2 TouchMove;

        public static bool Down(Key k)
        {
            var kb = Keyboard.current;
            return (kb != null && kb[k].isPressed) || _pad.Contains(k) || _touch.Contains(k) || _assist.Contains(k);
        }

        static PadBinding B(PadControl c, Key k) => new PadBinding(c, k);

        static readonly PadBinding[] StandingPad =
        {
            B(PadControl.LT, Key.Q), B(PadControl.RT, Key.W), B(PadControl.RB, Key.E),
            B(PadControl.South, Key.Space), B(PadControl.North, Key.C), B(PadControl.East, Key.X),
            B(PadControl.LB, Key.D), B(PadControl.West, Key.S),
            B(PadControl.DUp, Key.F), B(PadControl.DDown, Key.A), B(PadControl.DRight, Key.V),
        };
        static readonly PadBinding[] ClosedBottomPad =
        {
            B(PadControl.LT, Key.Q), B(PadControl.LB, Key.W), B(PadControl.RB, Key.E), B(PadControl.RT, Key.O),
            B(PadControl.West, Key.F), B(PadControl.East, Key.G), B(PadControl.North, Key.C),
            B(PadControl.South, Key.Space), B(PadControl.DUp, Key.V), B(PadControl.DRight, Key.N),
            B(PadControl.LSUp, Key.UpArrow), B(PadControl.LSDown, Key.DownArrow),
            B(PadControl.LSLeft, Key.LeftArrow), B(PadControl.LSRight, Key.RightArrow),
        };
        static readonly PadBinding[] ClosedTopPad =
        {
            B(PadControl.LT, Key.Q), B(PadControl.RT, Key.E), B(PadControl.South, Key.Space), B(PadControl.North, Key.C),
            B(PadControl.LSUp, Key.W), B(PadControl.LSDown, Key.S), B(PadControl.LSLeft, Key.A),
        };
        static readonly PadBinding[] OpenBottomPad =
        {
            B(PadControl.DLeft, Key.Q), B(PadControl.DUp, Key.W), B(PadControl.DRight, Key.E), B(PadControl.DDown, Key.R),
            B(PadControl.West, Key.F), B(PadControl.RB, Key.C),
            B(PadControl.South, Key.Space), B(PadControl.East, Key.V), B(PadControl.North, Key.B),
            B(PadControl.LSUp, Key.UpArrow), B(PadControl.LB, Key.N),
        };
        static readonly PadBinding[] OpenTopPad =
        {
            B(PadControl.West, Key.X), B(PadControl.RB, Key.F), B(PadControl.South, Key.Space),
            B(PadControl.LSUp, Key.W), B(PadControl.LSDown, Key.S), B(PadControl.North, Key.V),
            B(PadControl.DRight, Key.N),
        };
        // The guard is being passed: the six retention answers (open_guard_v1 §12).
        static readonly PadBinding[] OpenRetainPad =
        {
            B(PadControl.DLeft, Key.A), B(PadControl.DDown, Key.S), B(PadControl.DRight, Key.D),
            B(PadControl.DUp, Key.Z), B(PadControl.East, Key.X), B(PadControl.North, Key.G),
        };
        static readonly PadBinding[] PinBottomPad =
        {
            B(PadControl.South, Key.Space), B(PadControl.West, Key.V), B(PadControl.North, Key.B), B(PadControl.East, Key.X),
            B(PadControl.DRight, Key.N),
        };
        static readonly PadBinding[] PinTopPad =
        {
            B(PadControl.South, Key.Space), B(PadControl.West, Key.V), B(PadControl.North, Key.B),
            B(PadControl.RB, Key.F), B(PadControl.LB, Key.C),
            B(PadControl.DUp, Key.W), B(PadControl.DDown, Key.S), B(PadControl.DRight, Key.R),
            B(PadControl.East, Key.N),
        };
        static readonly PadBinding[] SubAttackPad =
        {
            B(PadControl.South, Key.Space), B(PadControl.West, Key.C), B(PadControl.North, Key.V),
        };
        static readonly PadBinding[] SubDefendPad =
        {
            B(PadControl.East, Key.X), B(PadControl.North, Key.T),
            B(PadControl.DUp, Key.W), B(PadControl.DDown, Key.S), B(PadControl.DLeft, Key.A), B(PadControl.DRight, Key.D),
        };
        static readonly PadBinding[] ConfirmPad = { B(PadControl.South, Key.Space), B(PadControl.East, Key.X) };
        static readonly PadBinding[] NoPad = new PadBinding[0];

        public static PadBinding[] PadTable(InputContext ctx)
        {
            switch (ctx)
            {
                case InputContext.Standing:     return StandingPad;
                case InputContext.ClosedBottom: return ClosedBottomPad;
                case InputContext.ClosedTop:    return ClosedTopPad;
                case InputContext.OpenBottom:   return Retaining ? OpenRetainPad : OpenBottomPad;
                case InputContext.OpenTop:      return OpenTopPad;
                case InputContext.PinBottom:    return PinBottomPad;
                case InputContext.PinTop:       return PinTopPad;
                case InputContext.SubmissionAttack: return SubAttackPad;
                case InputContext.SubmissionDefend: return SubDefendPad;
                case InputContext.None:         return NoPad;
                default:                        return ConfirmPad;
            }
        }

        static bool PadDown(Gamepad pad, PadControl c)
        {
            const float t = 0.5f;
            switch (c)
            {
                case PadControl.LT:      return pad.leftTrigger.ReadValue() > t;
                case PadControl.RT:      return pad.rightTrigger.ReadValue() > t;
                case PadControl.LB:      return pad.leftShoulder.isPressed;
                case PadControl.RB:      return pad.rightShoulder.isPressed;
                case PadControl.South:   return pad.buttonSouth.isPressed;
                case PadControl.East:    return pad.buttonEast.isPressed;
                case PadControl.West:    return pad.buttonWest.isPressed;
                case PadControl.North:   return pad.buttonNorth.isPressed;
                case PadControl.DUp:     return pad.dpad.up.isPressed;
                case PadControl.DDown:   return pad.dpad.down.isPressed;
                case PadControl.DLeft:   return pad.dpad.left.isPressed;
                case PadControl.DRight:  return pad.dpad.right.isPressed;
                case PadControl.LSUp:    return pad.leftStick.ReadValue().y > t;
                case PadControl.LSDown:  return pad.leftStick.ReadValue().y < -t;
                case PadControl.LSLeft:  return pad.leftStick.ReadValue().x < -t;
                case PadControl.LSRight: return pad.leftStick.ReadValue().x > t;
                default:                 return pad.selectButton.isPressed;
            }
        }

        // Once per frame, before anything reads the keys. With the easy controls
        // off, the closed guard is played on the analog layers and the pad
        // presses no keys there.
        public static void UpdatePad(InputContext ctx, bool simple)
        {
            Context = ctx;
            _pad.Clear();
            var kb = Keyboard.current;
            if (kb != null && kb.anyKey.wasPressedThisFrame) LastDevice = InputDeviceKind.Keyboard;
            var pad = Gamepad.current;
            PadMenu = false;
            if (pad == null) return;
            // Start pauses through the same key the keyboard uses, whichever device the provider is reading.
            if (pad.startButton.isPressed) _pad.Add(Key.Escape);
            // While paused, Select is "back to the menu" (BJJGameManager); elsewhere it is Tab.
            PadMenu = ctx == InputContext.Paused && pad.selectButton.isPressed;
            if (pad.selectButton.isPressed && ctx != InputContext.Paused) _pad.Add(Key.Tab);
            bool analog = !simple && (ctx == InputContext.ClosedBottom || ctx == InputContext.ClosedTop);
            PadBinding[] table = PadTable(ctx);
            bool any = pad.leftStick.ReadValue().sqrMagnitude > 0.25f || pad.selectButton.isPressed || pad.startButton.isPressed;
            for (int i = 0; i < table.Length; i++)
            {
                if (!PadDown(pad, table[i].Control)) continue;
                any = true;
                if (!analog) _pad.Add(table[i].Key);
            }
            if (any) LastDevice = InputDeviceKind.Gamepad;
        }

        public static void SetTouch(List<Key> held, Vector2 move, bool active)
        {
            _touch.Clear();
            for (int i = 0; i < held.Count; i++) _touch.Add(held[i]);
            TouchMove = move;
            if (active) LastDevice = InputDeviceKind.Touch;
        }

        // ---- On-screen buttons (BJJTouchControls draws them) ----

        public struct TouchButton
        {
            public string Label; public Key Key;
            public TouchButton(string l, Key k) { Label = l; Key = k; }
        }
        static TouchButton T(string l, Key k) => new TouchButton(l, k);

        static readonly TouchButton[] StandingTouch =
        {
            T("袖", Key.Q), T("襟", Key.W), T("切る", Key.E),
            T("タックル", Key.Space), T("引き込む", Key.C), T("腰を引く", Key.X),
            T("引き落とし", Key.S), T("足払い", Key.F), T("ロール", Key.V),
            T("構え", Key.A), T("フレーム", Key.D),
        };
        static readonly TouchButton[] ClosedBottomTouch =
        {
            T("袖", Key.Q), T("左襟", Key.W), T("右襟", Key.O),
            T("帯", Key.E), T("足", Key.F), T("握り直す", Key.G),
            T("仕掛ける", Key.Space), T("別の技", Key.V), T("息", Key.C),
            T("技を選ぶ", Key.N),
        };
        static readonly TouchButton[] ClosedTopTouch =
        {
            T("左を切る", Key.Q), T("右を切る", Key.E), T("息", Key.C),
            T("カウンター/パス", Key.Space),
        };
        static readonly TouchButton[] OpenBottomTouch =
        {
            T("袖", Key.Q), T("襟", Key.W), T("足首", Key.E),
            T("脇", Key.R), T("ガード", Key.F), T("乗り換え", Key.C),
            T("技1", Key.Space), T("技2", Key.V), T("技3", Key.B),
            T("立つ", Key.UpArrow), T("技を選ぶ", Key.N),
        };
        static readonly TouchButton[] OpenRetainTouch =
        {
            T("フレーム", Key.A), T("エビ", Key.S), T("膝シールド", Key.D),
            T("足を戻す", Key.Z), T("インバート", Key.X), T("握りを切る", Key.G),
        };
        static readonly TouchButton[] OpenTopTouch =
        {
            T("切る", Key.X), T("外す", Key.F), T("パス", Key.Space),
            T("ベース", Key.W), T("起こす", Key.S), T("別のパス", Key.V),
            T("技を選ぶ", Key.N),
        };
        static readonly TouchButton[] PinBottomTouch =
        {
            T("返し1", Key.Space), T("返し2", Key.V), T("返し3", Key.B),
            T("守る", Key.X), T("技を選ぶ", Key.N),
        };
        static readonly TouchButton[] PinTopTouch =
        {
            T("進める", Key.F), T("進める2", Key.C), T("手を着く", Key.W),
            T("極め1", Key.Space), T("極め2", Key.V), T("極め3", Key.B),
            T("腰を落とす", Key.S), T("足を絡める", Key.R), T("技を選ぶ", Key.N),
        };
        static readonly TouchButton[] PromptTouch = { T("開始", Key.Space) };
        static readonly TouchButton[] PausedTouch = { T("再開", Key.Escape) };
        static readonly TouchButton[] AttackTouch = { T("極める", Key.Space), T("締め直す", Key.C), T("別の技へ", Key.V) };
        static readonly TouchButton[] DefendTouch =
        {
            T("外す", Key.X), T("姿勢を作る", Key.W), T("引き抜く", Key.S),
            T("参った", Key.T), T("守る", Key.A), T("回る", Key.D),
        };
        static readonly TouchButton[] EndedTouch = { T("決定", Key.Space) };
        static readonly TouchButton[] NoTouch = new TouchButton[0];

        // Easy mode: the おまかせ button is drawn beside the block of buttons, not inside it
        // (BJJTouchControls), so that the rows of a table keep their places.
        public static readonly TouchButton AssistButton = T("おまかせ", Key.Enter);
        public static bool AssistShown(InputContext ctx) =>
            AssistOffered && ctx != InputContext.None && ctx != InputContext.Prompt && ctx != InputContext.Paused && ctx != InputContext.Ended;

        public static TouchButton[] TouchTable(InputContext ctx)
        {
            switch (ctx)
            {
                case InputContext.Standing:         return StandingTouch;
                case InputContext.ClosedBottom:     return ClosedBottomTouch;
                case InputContext.ClosedTop:        return ClosedTopTouch;
                case InputContext.OpenBottom:       return Retaining ? OpenRetainTouch : OpenBottomTouch;
                case InputContext.OpenTop:          return OpenTopTouch;
                case InputContext.PinBottom:        return PinBottomTouch;
                case InputContext.PinTop:           return PinTopTouch;
                case InputContext.Prompt:           return PromptTouch;
                case InputContext.Paused:           return PausedTouch;
                case InputContext.SubmissionAttack: return AttackTouch;
                case InputContext.SubmissionDefend: return DefendTouch;
                case InputContext.Ended:            return EndedTouch;
                default:                            return NoTouch;
            }
        }

        // What the on-screen stick presses: up, down, left, right. Null = no stick.
        static readonly Key[] ArrowStick = { Key.UpArrow, Key.DownArrow, Key.LeftArrow, Key.RightArrow };
        static readonly Key[] WasdStick = { Key.W, Key.S, Key.A, Key.D };
        public static Key[] TouchStick(InputContext ctx)
        {
            switch (ctx)
            {
                case InputContext.Standing:
                case InputContext.ClosedBottom: return ArrowStick;
                case InputContext.ClosedTop:
                case InputContext.Prompt:       return WasdStick;
                default:                        return null;
            }
        }

        // ---- How a key is written on screen for the device in use ----

        static readonly Dictionary<string, Key> Names = new Dictionary<string, Key>
        {
            { "Space", Key.Space }, { "Tab", Key.Tab }, { "Esc", Key.Escape },
            { "↑", Key.UpArrow }, { "↓", Key.DownArrow }, { "←", Key.LeftArrow }, { "→", Key.RightArrow },
            { "Q", Key.Q }, { "W", Key.W }, { "E", Key.E }, { "R", Key.R }, { "O", Key.O }, { "S", Key.S },
            { "A", Key.A }, { "D", Key.D }, { "F", Key.F }, { "G", Key.G }, { "C", Key.C }, { "V", Key.V },
            { "B", Key.B }, { "X", Key.X }, { "T", Key.T }, { "N", Key.N }, { "M", Key.M }, { "H", Key.H },
            { "Z", Key.Z },
        };

        static string PadName(PadControl c)
        {
            switch (c)
            {
                case PadControl.South:   return "A";
                case PadControl.East:    return "B";
                case PadControl.West:    return "X";
                case PadControl.North:   return "Y";
                case PadControl.DUp:     return "十字↑";
                case PadControl.DDown:   return "十字↓";
                case PadControl.DLeft:   return "十字←";
                case PadControl.DRight:  return "十字→";
                case PadControl.LSUp:    return "L↑";
                case PadControl.LSDown:  return "L↓";
                case PadControl.LSLeft:  return "L←";
                case PadControl.LSRight: return "L→";
                case PadControl.Select:  return "Select";
                default:                 return c.ToString();
            }
        }

        // "Q / W" → "LT / LB" on a pad, the on-screen button's name on touch.
        public static string Glyph(string keys)
        {
            if (string.IsNullOrEmpty(keys) || LastDevice == InputDeviceKind.Keyboard) return keys ?? "";
            string[] parts = keys.Split(new[] { " / " }, System.StringSplitOptions.None);
            if (LastDevice == InputDeviceKind.Touch)
            {
                TouchButton[] buttons = TouchTable(Context);
                Key[] stick = TouchStick(Context);
                string[] dirs = { "スティック↑", "スティック↓", "スティック←", "スティック→" };
                for (int i = 0; i < parts.Length; i++)
                {
                    // "→+↑": two at once.
                    string[] both = parts[i].Split('+');
                    for (int b = 0; b < both.Length; b++)
                    {
                        Key k;
                        if (!Names.TryGetValue(both[b], out k)) continue;
                        for (int j = 0; j < buttons.Length; j++)
                            if (buttons[j].Key == k) { both[b] = buttons[j].Label; break; }
                        if (stick != null)
                            for (int j = 0; j < 4; j++)
                                if (stick[j] == k) { both[b] = dirs[j]; break; }
                    }
                    parts[i] = string.Join(" と ", both);
                }
                return string.Join(" / ", parts);
            }
            PadBinding[] table = PadTable(Context);
            for (int i = 0; i < parts.Length; i++)
            {
                Key k;
                if (!Names.TryGetValue(parts[i], out k)) continue;
                for (int j = 0; j < table.Length; j++)
                    if (table[j].Key == k) { parts[i] = PadName(table[j].Control); break; }
            }
            return string.Join(" / ", parts);
        }

        // "Q 袖" / "LT 袖" / "袖" (a touch button is already named after its action).
        public static string Tag(string key, string action) =>
            LastDevice == InputDeviceKind.Touch ? action : Glyph(key) + " " + action;

        // The button that confirms / moves on, as a word in a sentence.
        public static string ConfirmWord =>
            LastDevice == InputDeviceKind.Touch ? "「" + Glyph("Space") + "」" : Glyph("Space");
    }

    // IMGUI at a size that reads on any screen, in a font that has Japanese
    // (WebGL has no system fonts to fall back on).
    public static class BJJGui
    {
        static Font _font; static bool _looked;

        public static Font Font
        {
            get
            {
                if (!_looked) { _looked = true; _font = Resources.Load<Font>("Fonts/NotoSansJP-Regular"); }
                return _font;
            }
        }

        // Layouts are written for a 720-high screen; a phone gets a shorter
        // virtual screen so the same text comes out larger.
        public static bool ForceMobile;   // editor testing
        public static bool Mobile => Application.isMobilePlatform || ForceMobile;
        public static float VirtualHeight => Mobile ? 470f : 720f;
        // A phone held upright is narrower than the HUDs and the button block are laid
        // out for: shrink until MinMobileWidth fits instead of pushing them off-screen.
        public const float MinMobileWidth = 760f;
        public static float Scale => Mobile
            ? Mathf.Min(Screen.height / VirtualHeight, Screen.width / MinMobileWidth)
            : Mathf.Max(1f, Screen.height / VirtualHeight);
        public static float Width => Screen.width / Scale;
        public static float Height => Screen.height / Scale;

        // First line of every OnGUI.
        public static void Begin()
        {
            if (Font != null && GUI.skin.font != Font) GUI.skin.font = Font;
            // Noto's line box is taller than the 20 px rows the HUDs were laid out for.
            GUI.skin.label.clipping = TextClipping.Overflow;
            float s = Scale;
            GUI.matrix = Matrix4x4.Scale(new Vector3(s, s, 1f));
        }
    }
}
