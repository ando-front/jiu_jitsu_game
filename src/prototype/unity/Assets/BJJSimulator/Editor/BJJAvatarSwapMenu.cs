// EDITOR — swap the scene's two avatars (Avatar_Bottom / Avatar_Top) for
// another Humanoid model, e.g. a character that already wears a gi.
//
//   1. Import the model, set Rig → Animation Type = Humanoid, Apply.
//   2. Select the model (or a prefab of it) in the Project window.
//   3. BJJ → Replace Avatar Model (Selected Asset).
//
// The new instances take the old ones' names, parents and root transforms,
// and every scene reference to the old Animator / GameObject / Transform is
// repointed, so BJJHumanoidPoseBinder keeps driving them. A model that brings
// its own clothes does not need the generated gi: BJJGiDresser is disabled
// and the role tint is not copied (it would colour the skin too).
// The scene is left unsaved; undo restores the old avatars.

using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using BJJSimulator.Platform;

namespace BJJSimulator.EditorTools
{
    public static class BJJAvatarSwapMenu
    {
        const string MenuPath = "BJJ/Replace Avatar Model (Selected Asset)";

        [MenuItem(MenuPath, true)]
        static bool Validate() => SelectedHumanoid() != null;

        [MenuItem(MenuPath, priority = 140)]
        static void Replace()
        {
            GameObject model = SelectedHumanoid();
            if (model == null) return;
            if (Application.isPlaying) { Debug.LogWarning("[BJJ] Stop Play mode before replacing the avatars."); return; }
            string report = ReplaceWith(model, keepGeneratedGi: false);
            Debug.Log("[BJJ] " + report);
        }

        // A model asset or prefab whose Animator carries a valid Humanoid avatar.
        static GameObject SelectedHumanoid()
        {
            var go = Selection.activeObject as GameObject;
            if (go == null || !EditorUtility.IsPersistent(go)) return null;
            var anim = go.GetComponentInChildren<Animator>();
            return anim != null && anim.avatar != null && anim.avatar.isHuman && anim.avatar.isValid ? go : null;
        }

        public static string ReplaceWith(GameObject model, bool keepGeneratedGi)
        {
            int replaced = 0, rewired = 0;
            Undo.SetCurrentGroupName("Replace Avatar Model");
            foreach (string name in new[] { "Avatar_Bottom", "Avatar_Top" })
            {
                Animator old = BJJHumanoidPoseBinder.FindAvatar(name);
                if (old == null) continue;
                GameObject oldGo = old.gameObject;

                var fresh = (GameObject)PrefabUtility.InstantiatePrefab(model, oldGo.scene);
                Undo.RegisterCreatedObjectUndo(fresh, "Replace Avatar Model");
                fresh.name = name;
                fresh.transform.SetParent(oldGo.transform.parent, false);
                fresh.transform.SetSiblingIndex(oldGo.transform.GetSiblingIndex());
                fresh.transform.localPosition = oldGo.transform.localPosition;
                fresh.transform.localRotation = oldGo.transform.localRotation;
                // Keep the new model's own scale: the binder places every bone
                // at the rig's joints, so its size follows the rig either way.

                Animator anim = fresh.GetComponentInChildren<Animator>();
                if (anim == null) anim = fresh.AddComponent<Animator>();
                anim.runtimeAnimatorController = old.runtimeAnimatorController;
                anim.applyRootMotion = false;

                rewired += Repoint(oldGo, old, fresh, anim);
                Undo.DestroyObjectImmediate(oldGo);
                replaced++;
            }

            if (!keepGeneratedGi)
            {
                foreach (var gi in Object.FindObjectsByType<BJJGiDresser>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                {
                    Undo.RecordObject(gi, "Replace Avatar Model");
                    gi.Clear();
                    gi.enabled = false;
                }
            }
            if (replaced > 0) EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
            return $"Replaced {replaced} avatar(s) with '{model.name}', repointed {rewired} reference(s). Scene not saved.";
        }

        // Point every serialized scene reference at the old avatar to the new one.
        static int Repoint(GameObject oldGo, Animator oldAnim, GameObject newGo, Animator newAnim)
        {
            int count = 0;
            foreach (var c in Object.FindObjectsByType<Component>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (c == null || c.transform.IsChildOf(oldGo.transform) || c.transform.IsChildOf(newGo.transform)) continue;
                var so = new SerializedObject(c);
                var p = so.GetIterator();
                bool changed = false;
                while (p.NextVisible(true))
                {
                    if (p.propertyType != SerializedPropertyType.ObjectReference) continue;
                    Object v = p.objectReferenceValue;
                    if (v == oldAnim) { p.objectReferenceValue = newAnim; changed = true; }
                    else if (v == oldGo) { p.objectReferenceValue = newGo; changed = true; }
                    else if (v == oldGo.transform) { p.objectReferenceValue = newGo.transform; changed = true; }
                }
                if (changed) { so.ApplyModifiedProperties(); count++; }
            }
            return count;
        }
    }
}
