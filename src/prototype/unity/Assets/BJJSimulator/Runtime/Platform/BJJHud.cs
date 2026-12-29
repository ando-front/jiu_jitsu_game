// PLATFORM — UI Toolkit HUD driver.  Replaces the IMGUI BJJDebugHud.
// See docs/design/stage2_port_progress.md item 3.
//
// Requires a UIDocument component on the same GameObject with
// BJJHud.uxml assigned as its Source Asset in the Inspector.
// BJJGameManager must also be on the same GameObject.
//
// Panel layout mirrors the four IMGUI panels from BJJDebugHud:
//   top-left:     phase / Layer-A input / sim state
//   top-right:    static controls hint
//   bottom-left:  coach checklist (hideable via showCoach)
//   bottom-right: rolling 12-event log + lifecycle overlay

using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.UIElements;

namespace BJJSimulator.Platform
{
    [RequireComponent(typeof(BJJGameManager))]
    [RequireComponent(typeof(UIDocument))]
    public class BJJHud : MonoBehaviour
    {
        [SerializeField] private bool showLayerA = true;
        [SerializeField] private bool showCoach  = true;

        private BJJGameManager _mgr;
        private UIDocument     _doc;
        private bool           _scaled;

        // Cached element references — queried once in Start.
        private Label         _lblPhase, _lblRound;
        private VisualElement _sectionLayerA, _sectionIntent;
        private Label         _lblLsRs, _lblTriggers, _lblButtons;
        private Label         _lblHip, _lblGrip;
        private Label         _lblLhand, _lblRhand, _lblFeet, _lblStamina, _lblBreak, _lblWindow, _lblCounter;
        private Label         _lblEventLog;
        private VisualElement _panelCoach;
        private Label         _lblFeetLocked, _lblHandsGripped, _lblBreakMag, _lblHipPush;
        private VisualElement _overlay;
        private Label         _lblOverlay;
        private BJJFinishDirector _finish;

        private const int EventLogLimit = 12;
        private readonly List<(long ms, SimEvent ev)> _eventLog = new(EventLogLimit + 1);

        // UIDocument.rootVisualElement is built lazily — sometimes not ready until
        // the first Update tick. Bind on demand and log a single warning on failure
        // instead of spamming NRE every frame.
        private bool _bindBroken;

        void Awake()
        {
            _mgr = GetComponent<BJJGameManager>();
            _doc = GetComponent<UIDocument>();
        }

        private bool TryBind()
        {
            if (_lblPhase != null) return true;
            if (_bindBroken)        return false;

            var root = _doc != null ? _doc.rootVisualElement : null;
            if (root == null) return false;

            // A font with Japanese (WebGL has no system fonts), at a size that
            // reads on a phone. The settings asset is copied, not edited.
            if (BJJGui.Font != null) root.style.unityFontDefinition = new StyleFontDefinition(BJJGui.Font);
            if (_doc.panelSettings != null && !_scaled)
            {
                _scaled = true;
                _doc.panelSettings = Instantiate(_doc.panelSettings);
                _doc.panelSettings.scale = BJJGui.Scale;
                return false;   // the root is rebuilt for the new settings; bind on the next frame
            }

            _lblPhase      = root.Q<Label>("lbl-phase");
            _lblRound      = root.Q<Label>("lbl-round");
            _sectionLayerA = root.Q("section-layer-a");
            _sectionIntent = root.Q("section-intent");
            _lblLsRs       = root.Q<Label>("lbl-ls-rs");
            _lblTriggers   = root.Q<Label>("lbl-triggers");
            _lblButtons    = root.Q<Label>("lbl-buttons");
            _lblHip        = root.Q<Label>("lbl-hip");
            _lblGrip       = root.Q<Label>("lbl-grip");
            _lblLhand      = root.Q<Label>("lbl-lhand");
            _lblRhand      = root.Q<Label>("lbl-rhand");
            _lblFeet       = root.Q<Label>("lbl-feet");
            _lblStamina    = root.Q<Label>("lbl-stamina");
            _lblBreak      = root.Q<Label>("lbl-break");
            _lblWindow     = root.Q<Label>("lbl-window");
            _lblCounter    = root.Q<Label>("lbl-counter");
            _lblEventLog   = root.Q<Label>("lbl-event-log");
            _panelCoach    = root.Q("panel-bottom-left");
            _lblFeetLocked   = root.Q<Label>("lbl-feet-locked");
            _lblHandsGripped = root.Q<Label>("lbl-hands-gripped");
            _lblBreakMag     = root.Q<Label>("lbl-break-mag");
            _lblHipPush      = root.Q<Label>("lbl-hip-push");
            _debugPanels = new[]
            {
                root.Q("panel-top-left"), root.Q("panel-top-right"),
                root.Q("panel-bottom-left"), root.Q("panel-bottom-right"),
            };
            _overlay    = root.Q("overlay");
            _lblOverlay = root.Q<Label>("lbl-overlay");

            if (_lblPhase != null) return true;

            // Root was populated but our named elements were missing — UXML
            // is wrong. Mark broken so we stop retrying and log once.
            _bindBroken = true;
            Debug.LogWarning(
                "[BJJHud] UI Toolkit bind failed — UXML lacks expected element " +
                "names (lbl-phase missing). Check UIDocument.visualTreeAsset " +
                "and BJJHud.uxml on the BJJ_GameManager GameObject.");
            return false;
        }

        // The debug read-outs (Layer A, intent, sim, event log) are off by default:
        // the procedure board is what a player reads. F1 brings them back.
        public bool ShowDebug;
        private VisualElement[] _debugPanels;

        void Update()
        {
            if (!TryBind()) return;

            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb != null && kb.f1Key.wasPressedThisFrame) ShowDebug = !ShowDebug;
            foreach (var panel in _debugPanels)
                if (panel != null) panel.style.display = ShowDebug ? DisplayStyle.Flex : DisplayStyle.None;

            foreach (var ev in _mgr.LastStepEvents)
            {
                if (IsSuppressed(ev.Kind)) continue;
                _eventLog.Insert(0, (_mgr.CurrentGameState.NowMs, ev));
                if (_eventLog.Count > EventLogLimit) _eventLog.RemoveAt(_eventLog.Count - 1);
            }

            UpdateTopLeft();
            UpdateBottomLeft();
            UpdateBottomRight();
        }

        // --------------------------------------------------------------------
        // Panels
        // --------------------------------------------------------------------

        private void UpdateTopLeft()
        {
            var l = _mgr.Lifecycle;
            var p = _mgr.Provider;
            var g = _mgr.CurrentGameState;

            _lblPhase.text = $"phase {l.CurrentPhase}  role {l.SelectedRole}  scenario {l.ActiveScenario?.ToString() ?? "·"}";
            _lblRound.text = $"round {FormatRound(_mgr.RoundRemainingMs)}  steps/upd {_mgr.LastStepsRun}";

            bool hasFrame = showLayerA && p.LastFrame.HasValue;
            _sectionLayerA.EnableInClassList("hidden", !hasFrame);
            if (hasFrame)
            {
                var f = p.LastFrame.Value;
                _lblLsRs.text    = $"ls ({f.Ls.X:0.00}, {f.Ls.Y:0.00})  rs ({f.Rs.X:0.00}, {f.Rs.Y:0.00})";
                _lblTriggers.text = $"triggers L={f.LTrigger:0.00}  R={f.RTrigger:0.00}  device={f.DeviceKind}";
                _lblButtons.text  = $"buttons {f.Buttons}  edges {f.ButtonEdges}";
            }

            bool hasIntent = p.LastIntent.HasValue;
            _sectionIntent.EnableInClassList("hidden", !hasIntent);
            if (hasIntent)
            {
                var i = p.LastIntent.Value;
                _lblHip.text  = $"hip θ={i.Hip.HipAngleTarget:0.00}  push={i.Hip.HipPush:0.00}  lat={i.Hip.HipLateral:0.00}";
                _lblGrip.text = $"L {i.Grip.LHandTarget} ({i.Grip.LGripStrength:0.00})  R {i.Grip.RHandTarget} ({i.Grip.RGripStrength:0.00})";
            }

            _lblLhand.text   = $"L-hand {g.Bottom.LeftHand.State} → {g.Bottom.LeftHand.Target}";
            _lblRhand.text   = $"R-hand {g.Bottom.RightHand.State} → {g.Bottom.RightHand.Target}";
            _lblFeet.text    = $"feet L={g.Bottom.LeftFoot.State} R={g.Bottom.RightFoot.State}";
            _lblStamina.text = $"stamina B={g.Bottom.Stamina:0.00} T={g.Top.Stamina:0.00}";
            _lblBreak.text   = $"break ({g.Top.PostureBreak.X:0.00}, {g.Top.PostureBreak.Y:0.00})";
            _lblWindow.text  = $"window {g.JudgmentWindow.State}  initiative {g.Control.Initiative}";
            _lblCounter.text = $"counter {g.CounterWindow.State}";
        }

        private void UpdateBottomLeft()
        {
            _panelCoach.EnableInClassList("hidden", !showCoach);
            if (!showCoach) return;

            var g = _mgr.CurrentGameState;
            _lblFeetLocked.text   = $"feet locked: L={g.Bottom.LeftFoot.State == FootState.Locked} R={g.Bottom.RightFoot.State == FootState.Locked}";
            _lblHandsGripped.text = $"hands gripped: L={g.Bottom.LeftHand.State == HandState.Gripped} R={g.Bottom.RightHand.State == HandState.Gripped}";
            _lblBreakMag.text     = $"break magnitude: {Mathf.Sqrt(g.Top.PostureBreak.X * g.Top.PostureBreak.X + g.Top.PostureBreak.Y * g.Top.PostureBreak.Y):0.00}";
            _lblHipPush.text      = $"sustainedHipPush: {g.Sustained.HipPushMs:F0}ms / 300";
        }

        private void UpdateBottomRight()
        {
            var g   = _mgr.CurrentGameState;
            long now = g.NowMs;
            var sb   = new StringBuilder(512);
            foreach (var (ms, ev) in _eventLog)
            {
                float ageS = Mathf.Max(0f, (now - ms) / 1000f);
                sb.AppendLine($"-{ageS:0.0}s  {ev.Kind}");
            }
            _lblEventLog.text = sb.ToString();

            var phase = _mgr.Lifecycle.CurrentPhase;
            bool overlayVisible =
                phase == LifecyclePhase.Prompt      ||
                phase == LifecyclePhase.Paused      ||
                phase == LifecyclePhase.Tutorial    ||
                phase == LifecyclePhase.SessionEnded;

            _overlay.EnableInClassList("hidden", !overlayVisible);
            // The result banner sits at the top so the finish stays visible.
            _overlay.EnableInClassList("overlay-result", phase == LifecyclePhase.SessionEnded);
            if (_finish == null) _finish = _mgr.GetComponent<BJJFinishDirector>();
            if (overlayVisible)
            {
                _lblOverlay.text = phase switch
                {
                    LifecyclePhase.Prompt       => PromptText(),
                    LifecyclePhase.Paused       => BJJVirtualKeys.LastDevice == InputDeviceKind.Keyboard ? "一時停止\n\nEsc で再開　M でメニューへ"
                                                 : BJJVirtualKeys.LastDevice == InputDeviceKind.Gamepad ? "一時停止\n\nStart で再開　Select（Back）でメニューへ" : "一時停止\n\n「再開」で戻る　左上の「メニュー」で開始画面へ",
                    LifecyclePhase.Tutorial     => "TUTORIAL\n\n(see docs)\n\nHで戻る",
                    LifecyclePhase.SessionEnded => (_finish != null && _finish.ResultLabel.Length > 0 ? _finish.ResultLabel + "\n" + _finish.HintLabel : $"終了: {_mgr.Lifecycle.EndReason}\n{BJJVirtualKeys.ConfirmWord} でもう一度"),
                    _                           => "",
                };
                // The box follows the number of lines (the menu has up to nine): the stylesheet's
                // minimum alone left the first rows outside it.
                int overlayLines = _lblOverlay.text.Split('\n').Length;
                _lblOverlay.style.minHeight = phase == LifecyclePhase.SessionEnded ? new StyleLength(StyleKeyword.Null)
                                                                                : new StyleLength(Mathf.Max(160f, overlayLines * 23f + 48f));
            }
        }

        // --------------------------------------------------------------------
        // Helpers
        // --------------------------------------------------------------------

        private static string RoleLabel(PlayerRole r) =>
            r == PlayerRole.Bottom ? "白（練習では下）" : r == PlayerRole.Top ? "青（練習では上）" : "観戦";

        private static bool IsSuppressed(SimEventKind k) =>
            k == SimEventKind.WindowOpen        || k == SimEventKind.WindowClosed        ||
            k == SimEventKind.CounterWindowOpen || k == SimEventKind.CounterWindowClosed ||
            k == SimEventKind.FootLockingStarted;

        private static string FormatRound(float remainMs)
        {
            int total = Mathf.Max(0, Mathf.CeilToInt(remainMs / 1000f));
            return $"{total / 60}:{(total % 60):D2}";
        }

        string PromptText()
        {
            var rows = new System.Collections.Generic.List<string>
            {
                "モード: " + _mgr.ModeLabel,
                "役割: " + RoleLabel(_mgr.Lifecycle.SelectedRole),
            };
            if (!_mgr.Tutorial)
                rows.Add("操作: " + (_mgr.Easy ? "イージー（おまかせあり）" : "ノーマル"));
            if (_mgr.PromptRows > 3)
            {
                rows.Add("自分の階級: " + BJJGameManager.WeightLabel(_mgr.PlayerWeight));
                rows.Add("自分の年齢: " + BJJGameManager.AgeLabel(_mgr.PlayerAge));
                rows.Add("相手の階級: " + BJJGameManager.WeightLabel(_mgr.OpponentWeight));
                rows.Add("相手の年齢: " + BJJGameManager.AgeLabel(_mgr.OpponentAge));
            }
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < rows.Count; i++)
                sb.Append(i == _mgr.PromptRow ? "▶ " : "　 ").Append(rows[i]).Append(i == _mgr.PromptRow ? " ◀" : "").Append('\n');
            switch (BJJVirtualKeys.LastDevice)
            {
                case InputDeviceKind.Gamepad: sb.Append("\n左スティック上下で項目、左右で変更　A で開始"); break;
                case InputDeviceKind.Touch:   sb.Append("\nスティック上下で項目、左右で変更　「開始」で始める"); break;
                default:                      sb.Append("\nW / S で項目、A / D で変更　Space で開始"); break;
            }
            return sb.ToString();
        }
    }
}
