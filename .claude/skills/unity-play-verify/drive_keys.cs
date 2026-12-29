// execute_code の本文として流す雛形（compiler=codedom, safety_checks=false）。
// LOG と SHOT を scratchpad の絶対パスに置き換え、"ここを書き換える" の部分に操作を書く。
if (!Application.isPlaying) return "NOT PLAYING";
var mgr = UnityEngine.Object.FindFirstObjectByType<BJJSimulator.Platform.BJJGameManager>();
var life = UnityEngine.Object.FindFirstObjectByType<BJJSimulator.Platform.BJJSessionLifecycle>();
mgr.SetModeIndex(0);
life.DismissPrompt();
var S = UnityEngine.InputSystem.InputSystem.settings;
var oldBg = S.backgroundBehavior; var oldEd = S.editorInputBehaviorInPlayMode;
S.backgroundBehavior = UnityEngine.InputSystem.InputSettings.BackgroundBehavior.IgnoreFocus;
S.editorInputBehaviorInPlayMode = UnityEngine.InputSystem.InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
string LOG = "/ABSOLUTE/scratchpad/play_log.txt";
string SHOT = "/ABSOLUTE/scratchpad/play_0.png";
System.IO.File.WriteAllText(LOG, "start role=" + life.SelectedRole + " mode=" + mgr.ModeLabel + "\n");
float t0 = Time.realtimeSinceStartup; int frame = 0; string last = ""; bool shot = false;
UnityEditor.EditorApplication.CallbackFunction cb = null;
cb = () => {
  frame++;
  float t = Time.realtimeSinceStartup - t0;
  var kb = UnityEngine.InputSystem.Keyboard.current;
  var keys = new System.Collections.Generic.List<UnityEngine.InputSystem.Key>();

  // ---- ここを書き換える: この時刻・この状態で押しているキー ----
  if (t > 1f) keys.Add(UnityEngine.InputSystem.Key.Q);
  if (t > 3f && (frame / 5) % 2 == 0) keys.Add(UnityEngine.InputSystem.Key.Space);   // 連打
  // ----------------------------------------------------------------

  UnityEngine.InputSystem.InputSystem.QueueStateEvent(kb, new UnityEngine.InputSystem.LowLevel.KeyboardState(keys.ToArray()));
  // 変わったときだけ 1 行書く
  string cur = "phase=" + life.CurrentPhase + " notice=" + mgr.CurrentNotice.Title;
  if (cur != last) { System.IO.File.AppendAllText(LOG, t.ToString("F1") + " " + cur + "\n"); last = cur; }
  if (!shot && t > 4f) { shot = true; ScreenCapture.CaptureScreenshot(SHOT); }
  if (t > 20f || !Application.isPlaying) {
    // 後始末: キーを離し、入力設定を戻す
    UnityEngine.InputSystem.InputSystem.QueueStateEvent(kb, new UnityEngine.InputSystem.LowLevel.KeyboardState());
    UnityEditor.EditorApplication.update -= cb; S.backgroundBehavior = oldBg; S.editorInputBehaviorInPlayMode = oldEd;
    System.IO.File.AppendAllText(LOG, "END\n");
  }
};
UnityEditor.EditorApplication.update += cb;
return "started";
