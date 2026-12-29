// EDITOR — BJJ → Technique Sequences.
//
// Lists the technique sequences (BJJSequences.All) and plays / scrubs them on
// the scene's BJJPoseRig. Works in both modes:
//   - Play mode: drives a BJJSequencePlayer on the rig (springs ease the motion,
//     the caption shows in the Game view).
//   - Edit mode: poses the rig directly, so a step can be checked and
//     screenshotted without entering Play mode. The preview skeleton is not
//     saved into the scene.

using UnityEditor;
using UnityEngine;
using BJJSimulator.Platform;

namespace BJJSimulator.EditorTools
{
    public class BJJSequenceWindow : EditorWindow
    {
        int _index;
        float _timeMs;
        bool _playing;
        float _speed = 1f;
        double _lastTick;
        Vector2 _scroll;

        [MenuItem("BJJ/Technique Sequences", priority = 130)]
        public static void Open() => GetWindow<BJJSequenceWindow>("Technique Sequences");

        const string PreviewName = "BJJ_SequencePreview";

        void OnEnable()
        {
            EditorApplication.update += Tick;
            EditorApplication.playModeStateChanged += OnPlayMode;
            // A script reload forgets the avatars' saved pose: put them back first.
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeReload;
            _lastTick = EditorApplication.timeSinceStartup;
        }

        void OnDisable()
        {
            EditorApplication.update -= Tick;
            EditorApplication.playModeStateChanged -= OnPlayMode;
            AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeReload;
            if (!Application.isPlaying) RemovePreview();
        }

        // The edit-mode preview must not survive into Play mode.
        void OnPlayMode(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.ExitingEditMode) { _playing = false; RemovePreview(); }
        }

        void OnBeforeReload()
        {
            _playing = false;
            if (!Application.isPlaying) RemovePreview();
        }

        // Saving the scene while a technique is previewed would bake the previewed
        // pose into every avatar bone: put the avatars back first. The next tick
        // poses them again.
        [InitializeOnLoadMethod]
        static void GuardSceneSave()
        {
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaving += (scene, path) =>
            {
                if (!Application.isPlaying) RemovePreview();
            };
        }

        // Edit mode: put the avatars back and drop whatever the preview built —
        // the stand-alone rig, or the skeleton it posed on the scene's own rig.
        static void RemovePreview()
        {
            var rig = FindRig();
            if (rig == null) { PurgePreviewRigs(); return; }
            var binder = rig.GetComponent<BJJHumanoidPoseBinder>();
            if (binder != null) binder.Restore();
            var gi = rig.GetComponent<BJJGiDresser>();
            if (gi != null) gi.Clear();
            RevertBones(BJJHumanoidPoseBinder.FindAvatar("Avatar_Bottom"));
            RevertBones(BJJHumanoidPoseBinder.FindAvatar("Avatar_Top"));
            if (rig.name == PreviewName) { PurgePreviewRigs(); return; }
            PurgePreviewRigs();
            var chars = rig.transform.Find("BJJPoseRig_Characters");
            if (chars != null) DestroyImmediate(chars.gameObject);
        }

        // The avatars are prefab instances: a bone the preview moved counts as an
        // override and would be written into the scene. Drop those — every bone
        // below the avatar root, never the root's own placement.
        static void RevertBones(Animator avatar)
        {
            if (avatar == null || !PrefabUtility.IsPartOfPrefabInstance(avatar.gameObject)) return;
            foreach (Transform t in avatar.GetComponentsInChildren<Transform>(true))
                if (t != avatar.transform) PrefabUtility.RevertObjectOverride(t, InteractionMode.AutomatedAction);
        }

        // The scene's own rig wins over a stand-alone preview rig.
        static BJJPoseRig FindRig()
        {
            BJJPoseRig preview = null;
            foreach (var r in Object.FindObjectsByType<BJJPoseRig>(FindObjectsSortMode.None))
            {
                if (r.name != PreviewName) return r;
                preview = r;
            }
            return preview;
        }

        // A preview rig is DontSave, so it outlives scene reloads and the switch
        // into Play mode, where its boxes (materials gone) render magenta over
        // the match. Drop every one of them, not just the first found.
        static void PurgePreviewRigs()
        {
            foreach (var r in Resources.FindObjectsOfTypeAll<BJJPoseRig>())
                if (r != null && r.name == PreviewName && !EditorUtility.IsPersistent(r))
                    DestroyImmediate(r.gameObject);
        }

        // Works with the window closed too: nothing of the preview enters Play mode.
        [InitializeOnLoadMethod]
        static void GuardPlayMode()
        {
            EditorApplication.playModeStateChanged += change =>
            {
                if (change == PlayModeStateChange.ExitingEditMode || change == PlayModeStateChange.EnteredPlayMode)
                    PurgePreviewRigs();
            };
        }

        // The scene may show the humanoid avatars instead of the BlockMan rig
        // (no BJJPoseRig on the GameManager). Then play on a stand-alone rig
        // that is never saved into the scene.
        static BJJPoseRig EnsureRig()
        {
            var rig = FindRig();
            if (rig != null) return rig;
            var go = new GameObject(PreviewName);
            if (!Application.isPlaying) go.hideFlags = HideFlags.DontSave;
            rig = go.AddComponent<BJJPoseRig>();

            // Show the technique on the scene's Humanoid avatars when it has them.
            Animator bottom = BJJHumanoidPoseBinder.FindAvatar("Avatar_Bottom"), top = BJJHumanoidPoseBinder.FindAvatar("Avatar_Top");
            if (bottom != null && top != null)
            {
                var binder = go.AddComponent<BJJHumanoidPoseBinder>();
                binder.Rig = rig; binder.Bottom = bottom; binder.Top = top;
                var gi = go.AddComponent<BJJGiDresser>();
                gi.Bottom = bottom; gi.Top = top;
            }
            return rig;
        }

        // Edit mode has no LateUpdate: pose the avatars by hand, and hide the
        // BlockMan once they stand in for it.
        static void SyncAvatars(BJJPoseRig rig)
        {
            var binder = rig.GetComponent<BJJHumanoidPoseBinder>();
            if (binder == null) return;
            if (binder.Rig == null) binder.Rig = rig;
            if (binder.Bottom == null) binder.Bottom = BJJHumanoidPoseBinder.FindAvatar("Avatar_Bottom");
            if (binder.Top == null) binder.Top = BJJHumanoidPoseBinder.FindAvatar("Avatar_Top");
            if (binder.Bottom == null || binder.Top == null) return;
            binder.enabled = true;
            rig.SetBlockmanVisible(false);
            if (Application.isPlaying) return;
            binder.Apply();
            var gi = rig.GetComponent<BJJGiDresser>();
            if (gi == null) return;
            if (gi.Bottom == null) gi.Bottom = binder.Bottom;
            if (gi.Top == null) gi.Top = binder.Top;
            gi.Apply();
        }

        static BJJSequencePlayer PlayerFor(BJJPoseRig rig)
        {
            var p = rig.GetComponent<BJJSequencePlayer>();
            return p != null ? p : rig.gameObject.AddComponent<BJJSequencePlayer>();
        }

        // Edit mode only: advance the clock and pose the rig. In Play mode the
        // BJJSequencePlayer runs the clock; the window just mirrors it.
        void Tick()
        {
            double now = EditorApplication.timeSinceStartup;
            float dt = Mathf.Min(0.1f, (float)(now - _lastTick));
            _lastTick = now;

            if (Application.isPlaying)
            {
                var rig = FindRig();
                var player = rig != null ? rig.GetComponent<BJJSequencePlayer>() : null;
                if (player != null && player.Active)
                {
                    _index = player.SequenceIndex; _timeMs = player.TimeMs; _playing = player.Playing;
                    Repaint();
                }
                return;
            }
            if (!_playing) return;
            TechniqueSequence seq = BJJSequences.All[_index];
            _timeMs += dt * 1000f * _speed;
            if (_timeMs > seq.DurationMs + 1500f) _timeMs = 0f;
            ApplyEdit();
            Repaint();
        }

        void ApplyEdit()
        {
            var rig = EnsureRig();
            float clock = (float)(EditorApplication.timeSinceStartup * 1000.0);
            rig.ApplyPosesImmediate(BJJSequences.Sample(BJJSequences.All[_index], _timeMs, clock).Poses, clock);
            SyncAvatars(rig);
            SceneView.RepaintAll();
        }

        void Select(int index, float tMs, bool play)
        {
            _index = index; _timeMs = tMs; _playing = play;
            var rig = EnsureRig();
            if (Application.isPlaying)
            {
                var player = PlayerFor(rig);
                player.Speed = _speed;
                player.Play(index);
                player.Seek(tMs);
                player.Playing = play;
                SyncAvatars(rig);
            }
            else ApplyEdit();
        }

        void OnGUI()
        {
            TechniqueSequence[] all = BJJSequences.All;
            _index = Mathf.Clamp(_index, 0, all.Length - 1);
            TechniqueSequence seq = all[_index];

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            EditorGUILayout.LabelField("技", EditorStyles.boldLabel);
            for (int i = 0; i < all.Length; i++)
            {
                GUI.backgroundColor = i == _index ? new Color(0.6f, 0.8f, 1f) : Color.white;
                if (GUILayout.Button(all[i].Label + "   (" + all[i].From + ")", EditorStyles.miniButton)) Select(i, 0f, true);
            }
            GUI.backgroundColor = Color.white;

            EditorGUILayout.Space();
            EditorGUILayout.LabelField(seq.Label, EditorStyles.boldLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(_playing ? "一時停止" : "再生")) Select(_index, _timeMs, !_playing);
                if (GUILayout.Button("最初から")) Select(_index, 0f, true);
                if (GUILayout.Button("ゲームに戻す")) StopAll();
            }
            float speed = EditorGUILayout.Slider("速さ", _speed, 0.1f, 2f);
            if (!Mathf.Approximately(speed, _speed))
            {
                _speed = speed;
                var rig = FindRig();
                var player = Application.isPlaying && rig != null ? rig.GetComponent<BJJSequencePlayer>() : null;
                if (player != null) player.Speed = speed;
            }
            // Only a drag by the user seeks. Comparing values would also fire when the
            // game's player sits in its end hold (past the slider's range), and the
            // window would then freeze the game on the last frame of a sequence.
            EditorGUI.BeginChangeCheck();
            float t = EditorGUILayout.Slider("時間 (ms)", Mathf.Min(_timeMs, seq.DurationMs), 0f, seq.DurationMs);
            if (EditorGUI.EndChangeCheck()) Select(_index, t, false);

            EditorGUILayout.Space();
            int current = BJJSequences.Sample(seq, _timeMs, 0f).StepIndex;
            for (int i = 0; i < seq.Steps.Length; i++)
            {
                GUI.backgroundColor = i == current ? new Color(1f, 0.9f, 0.5f) : Color.white;
                if (GUILayout.Button((i + 1) + ". " + seq.Steps[i].Caption, EditorStyles.wordWrappedLabel))
                    Select(_index, BJJSequences.StepStartMs(seq, i), false);
            }
            GUI.backgroundColor = Color.white;
            EditorGUILayout.EndScrollView();
        }

        void StopAll()
        {
            _playing = false;
            var rig = FindRig();
            if (rig == null) return;
            if (Application.isPlaying)
            {
                var player = rig.GetComponent<BJJSequencePlayer>();
                if (player != null) player.Stop();
                // The game's own rig goes back to the game state and keeps its
                // avatars; only the stand-alone preview lets go of them.
                if (rig.name == PreviewName)
                {
                    var binder = rig.GetComponent<BJJHumanoidPoseBinder>();
                    if (binder != null) { binder.enabled = false; binder.Restore(); }
                    rig.SetBlockmanVisible(true);
                }
            }
            else
            {
                RemovePreview();
                SceneView.RepaintAll();
            }
        }
    }
}
