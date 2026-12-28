// PLATFORM — a stand-in gi for the Humanoid avatars.
//
// The avatars are bare mannequins. Until real gi meshes are imported, this
// dresses each one in cloth made from its own body:
//
//   - Jacket and trousers are the avatar's skin mesh pushed outward along its
//     normals and skinned to the same bones, so they bend with every joint
//     like clothing. Head, hands and feet are left bare. Sleeves and trouser
//     legs are pushed out further than the torso: a gi hangs loose there
//     (IBJJF: the sleeve opening stands ~7 cm off the arm, cuffs reach the
//     wrist and the ankle).
//   - The parts cloth does that a body does not are separate pieces fitted to
//     the joints each frame: the jacket's hem hanging to the thigh, the 5 cm
//     lapel crossing the chest, and the belt with its knot and two tails.
//
// Needs Read/Write enabled on the avatar model. Runs after
// BJJHumanoidPoseBinder. In edit mode call Apply() after posing and Clear()
// when done; nothing it builds is saved into the scene.

using System.Collections.Generic;
using UnityEngine;

namespace BJJSimulator.Platform
{
    [DefaultExecutionOrder(300)]
    public class BJJGiDresser : MonoBehaviour
    {
        public Animator Bottom;
        public Animator Top;
        public Color BottomGi = new Color(0.93f, 0.93f, 0.90f);
        public Color TopGi = new Color(0.16f, 0.27f, 0.62f);
        public Color BottomBelt = new Color(0.10f, 0.20f, 0.65f);
        public Color TopBelt = new Color(0.36f, 0.16f, 0.52f);

        // How far the cloth stands off the body (m), by the bone a vertex follows.
        const float OffTorso = 0.016f, OffUpperArm = 0.024f, OffForearm = 0.034f;
        const float OffThigh = 0.026f, OffShin = 0.036f, OffNeck = 0.006f;
        const float BeltHalfHeight = 0.022f, HemDrop = 0.20f, LapelWidth = 0.05f;

        enum Region { Bare, Torso, Neck, UpperArm, Forearm, Thigh, Shin }

        sealed class Suit
        {
            public Animator Animator;
            public Transform Root;
            public Transform Hem, Belt, Knot, TailL, TailR, LapelL, LapelR;
            public readonly List<Object> Owned = new List<Object>(); // meshes + materials
        }

        Suit _bottom, _top;

        void Start()
        {
            if (Bottom == null) Bottom = BJJHumanoidPoseBinder.FindAvatar("Avatar_Bottom");
            if (Top == null) Top = BJJHumanoidPoseBinder.FindAvatar("Avatar_Top");
        }

        void LateUpdate() { Apply(); }

        public void Apply()
        {
            if (Bottom != null) { if (_bottom == null || _bottom.Root == null || _bottom.Animator != Bottom) _bottom = Build(Bottom, BottomGi, BottomBelt); Fit(_bottom); }
            if (Top != null)    { if (_top == null || _top.Root == null || _top.Animator != Top)          _top = Build(Top, TopGi, TopBelt);          Fit(_top); }
        }

        public void Clear()
        {
            foreach (Suit s in new[] { _bottom, _top })
            {
                if (s == null) continue;
                if (s.Root != null) Kill(s.Root.gameObject);
                foreach (Object o in s.Owned) if (o != null) Kill(o);
            }
            _bottom = _top = null;
        }

        void OnDestroy() { Clear(); }

        static void Kill(Object o)
        {
            if (Application.isPlaying) Destroy(o); else DestroyImmediate(o);
        }

        // ---- Build --------------------------------------------------------------

        Suit Build(Animator animator, Color gi, Color belt)
        {
            var s = new Suit { Animator = animator };
            // Not under the avatar: BJJAvatarTint recolours every renderer below it.
            var root = new GameObject("BJJGi_" + animator.name);
            root.hideFlags = HideFlags.DontSave;
            root.transform.SetParent(transform, false);
            s.Root = root.transform;

            // The avatar's own shader is known to render in this project's pipeline.
            Renderer skin = animator.GetComponentInChildren<Renderer>();
            Shader shader = skin != null && skin.sharedMaterial != null ? skin.sharedMaterial.shader : null;
            Material cloth = Mat(s, shader, gi), trim = Mat(s, shader, gi * 0.86f), sash = Mat(s, shader, belt);

            Dictionary<Transform, Region> regions = Regions(animator);
            foreach (SkinnedMeshRenderer src in animator.GetComponentsInChildren<SkinnedMeshRenderer>())
                Shell(s, src, regions, cloth);

            s.Hem = Part(s, PrimitiveType.Cylinder, "JacketHem", cloth);
            s.LapelL = Part(s, PrimitiveType.Cube, "LapelL", trim);
            s.LapelR = Part(s, PrimitiveType.Cube, "LapelR", trim);
            s.Belt = Part(s, PrimitiveType.Cylinder, "Belt", sash);
            s.Knot = Part(s, PrimitiveType.Cube, "BeltKnot", sash);
            s.TailL = Part(s, PrimitiveType.Cube, "BeltTailL", sash);
            s.TailR = Part(s, PrimitiveType.Cube, "BeltTailR", sash);
            return s;
        }

        static void Mark(Animator animator, Dictionary<Transform, Region> named, Region r, params HumanBodyBones[] bones)
        {
            foreach (HumanBodyBones b in bones)
            {
                Transform t = animator.GetBoneTransform(b);
                if (t != null) named[t] = r;
            }
        }

        // Which part of the gi each bone's skin belongs to. Bones the Humanoid
        // avatar does not name (finger tips, twist bones) take their parent's.
        static Dictionary<Transform, Region> Regions(Animator animator)
        {
            var named = new Dictionary<Transform, Region>();
            Mark(animator, named, Region.Torso, HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Chest,
                 HumanBodyBones.UpperChest, HumanBodyBones.LeftShoulder, HumanBodyBones.RightShoulder);
            Mark(animator, named, Region.Neck, HumanBodyBones.Neck);
            Mark(animator, named, Region.Bare, HumanBodyBones.Head, HumanBodyBones.LeftHand, HumanBodyBones.RightHand,
                 HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot);
            Mark(animator, named, Region.UpperArm, HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm);
            Mark(animator, named, Region.Forearm, HumanBodyBones.LeftLowerArm, HumanBodyBones.RightLowerArm);
            Mark(animator, named, Region.Thigh, HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg);
            Mark(animator, named, Region.Shin, HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg);

            var all = new Dictionary<Transform, Region>();
            foreach (Transform t in animator.GetComponentsInChildren<Transform>(true))
            {
                Region r = Region.Bare;
                for (Transform w = t; w != null && w != animator.transform; w = w.parent)
                    if (named.TryGetValue(w, out r)) break;
                all[t] = r;
            }
            return all;
        }

        static float Offset(Region r)
        {
            switch (r)
            {
                case Region.Torso: return OffTorso;
                case Region.Neck: return OffNeck;
                case Region.UpperArm: return OffUpperArm;
                case Region.Forearm: return OffForearm;
                case Region.Thigh: return OffThigh;
                case Region.Shin: return OffShin;
                default: return 0f;
            }
        }

        // One cloth layer over one skin mesh: the same skinning, every vertex
        // pushed out along its normal, the bare parts cut away.
        static void Shell(Suit s, SkinnedMeshRenderer src, Dictionary<Transform, Region> regions, Material cloth)
        {
            Mesh body = src.sharedMesh;
            if (body == null) return;
            if (!body.isReadable)
            {
                Debug.LogWarning("BJJGiDresser: enable Read/Write on the model of " + src.name + " to dress it");
                return;
            }
            Vector3[] verts = body.vertices, normals = body.normals;
            BoneWeight[] weights = body.boneWeights;
            Transform[] bones = src.bones;
            int n = verts.Length;
            if (normals.Length != n || weights.Length != n) return;

            // A hard-edged model splits its normals; pushing each copy its own
            // way would tear the cloth open along every edge. Push all copies
            // of one point the same way.
            var shared = new Dictionary<Vector3Int, Vector3>(n);
            var key = new Vector3Int[n];
            for (int i = 0; i < n; i++)
            {
                key[i] = Vector3Int.RoundToInt(verts[i] * 20000f);
                Vector3 sum;
                shared.TryGetValue(key[i], out sum);
                shared[key[i]] = sum + normals[i];
            }

            // Offsets blend by bone weight, so cloth does not step at a joint.
            float scale = 1f / Mathf.Max(1e-6f, src.transform.lossyScale.x); // the mesh's own units
            var keep = new bool[n];
            var outVerts = new Vector3[n];
            float[] boneOffset = new float[bones.Length];
            bool[] boneBare = new bool[bones.Length];
            for (int b = 0; b < bones.Length; b++)
            {
                Region r = Region.Bare;
                if (bones[b] != null) regions.TryGetValue(bones[b], out r);
                boneOffset[b] = Offset(r);
                boneBare[b] = r == Region.Bare;
            }
            for (int i = 0; i < n; i++)
            {
                BoneWeight w = weights[i];
                float bare = (boneBare[w.boneIndex0] ? w.weight0 : 0f) + (boneBare[w.boneIndex1] ? w.weight1 : 0f)
                           + (boneBare[w.boneIndex2] ? w.weight2 : 0f) + (boneBare[w.boneIndex3] ? w.weight3 : 0f);
                keep[i] = bare < 0.5f;
                float off = boneOffset[w.boneIndex0] * w.weight0 + boneOffset[w.boneIndex1] * w.weight1
                          + boneOffset[w.boneIndex2] * w.weight2 + boneOffset[w.boneIndex3] * w.weight3;
                // Cuffs keep their width right up to the cut.
                if (bare > 0f && bare < 0.5f) off /= Mathf.Max(0.5f, 1f - bare);
                outVerts[i] = verts[i] + shared[key[i]].normalized * (off * scale);
            }

            int[] tris = body.triangles;
            var outTris = new List<int>(tris.Length);
            for (int t = 0; t < tris.Length; t += 3)
                if (keep[tris[t]] && keep[tris[t + 1]] && keep[tris[t + 2]])
                { outTris.Add(tris[t]); outTris.Add(tris[t + 1]); outTris.Add(tris[t + 2]); }
            if (outTris.Count == 0) return;

            var mesh = new Mesh { name = body.name + "_Gi", hideFlags = HideFlags.DontSave };
            mesh.indexFormat = n > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
            mesh.vertices = outVerts;
            mesh.normals = normals;
            mesh.boneWeights = weights;
            mesh.bindposes = body.bindposes;
            mesh.SetTriangles(outTris, 0);
            mesh.RecalculateBounds();
            s.Owned.Add(mesh);

            var go = new GameObject(src.name + "_Gi") { hideFlags = HideFlags.DontSave };
            go.transform.SetParent(s.Root, false);
            var smr = go.AddComponent<SkinnedMeshRenderer>();
            smr.sharedMesh = mesh;
            smr.bones = bones;
            smr.rootBone = src.rootBone;
            smr.sharedMaterial = cloth;
            smr.localBounds = src.localBounds;
            smr.updateWhenOffscreen = true;
            // Edit mode does not re-skin a mesh whose bones were moved by script.
            if (!Application.isPlaying) smr.forceMatrixRecalculationPerRender = true;
        }

        static Material Mat(Suit s, Shader shader, Color c)
        {
            if (shader == null) shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Standard");
            var m = new Material(shader) { hideFlags = HideFlags.DontSave };
            c.a = 1f;
            if (m.HasProperty("_Color")) m.SetColor("_Color", c);
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", 0.05f);
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", 0.05f);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0f);
            s.Owned.Add(m);
            return m;
        }

        static Transform Part(Suit s, PrimitiveType type, string name, Material mat)
        {
            GameObject go = GameObject.CreatePrimitive(type);
            go.name = name;
            go.hideFlags = HideFlags.DontSave;
            Collider c = go.GetComponent<Collider>();
            if (c != null) Kill(c);
            go.GetComponent<Renderer>().sharedMaterial = mat;
            go.transform.SetParent(s.Root, false);
            return go.transform;
        }

        // ---- Fit the loose pieces to the skeleton -------------------------------

        static Vector3 P(Suit s, HumanBodyBones b)
        {
            Transform t = s.Animator.GetBoneTransform(b);
            return t != null ? t.position : s.Animator.transform.position;
        }

        static void Fit(Suit s)
        {
            if (s.Animator == null || !s.Animator.isHuman) return;
            Vector3 hipL = P(s, HumanBodyBones.LeftUpperLeg), hipR = P(s, HumanBodyBones.RightUpperLeg);
            Vector3 shL = P(s, HumanBodyBones.LeftUpperArm), shR = P(s, HumanBodyBones.RightUpperArm);
            Vector3 hipMid = (hipL + hipR) * 0.5f, shMid = (shL + shR) * 0.5f;

            // Torso frame from the joints themselves, so it holds for any poser.
            Vector3 up = shMid - hipMid;
            float torsoLen = up.magnitude;
            if (torsoLen < 1e-4f) return;
            up /= torsoLen;
            Vector3 right = Vector3.ProjectOnPlane(shR - shL, up);
            if (right.sqrMagnitude < 1e-8f) return;
            right.Normalize();
            Vector3 fwd = Vector3.Cross(right, up);
            Quaternion rot = Quaternion.LookRotation(fwd, up);
            float hipHalf = Mathf.Max(0.5f * Vector3.Distance(hipL, hipR), 0.09f);

            float halfW = hipHalf + 0.085f, halfD = 0.125f;
            Vector3 waist = hipMid + up * (torsoLen * 0.20f);

            // Belt: 4–5 cm wide, knotted in front, two tails hanging.
            s.Belt.SetPositionAndRotation(waist, rot);
            s.Belt.localScale = new Vector3((halfW + 0.012f) * 2f, BeltHalfHeight, (halfD + 0.012f) * 2f);
            Vector3 knot = waist + fwd * (halfD + 0.022f);
            s.Knot.SetPositionAndRotation(knot, rot);
            s.Knot.localScale = new Vector3(0.065f, 0.045f, 0.03f);
            Tail(s.TailL, knot, -right * 0.045f - up * 0.19f + fwd * 0.01f, fwd);
            Tail(s.TailR, knot, right * 0.055f - up * 0.17f + fwd * 0.01f, fwd);

            // Jacket hem: hangs from the belt to the top of the thigh, flaring.
            s.Hem.SetPositionAndRotation(waist - up * (HemDrop * 0.5f), rot);
            s.Hem.localScale = new Vector3((halfW + 0.022f) * 2f, HemDrop * 0.5f, (halfD + 0.02f) * 2f);

            // Lapels: from each side of the neck across to the far side at the belt.
            // The chest stands further forward than the waist.
            Vector3 atChest = fwd * 0.158f, atBelt = fwd * (halfD + 0.014f);
            Lapel(s.LapelL, shMid - right * 0.085f - up * 0.02f + atChest, waist + right * 0.06f + atBelt, fwd);
            Lapel(s.LapelR, shMid + right * 0.085f - up * 0.02f + atChest, waist - right * 0.01f + atBelt, fwd);
        }

        static void Tail(Transform t, Vector3 from, Vector3 offset, Vector3 fwd)
        {
            float len = offset.magnitude;
            t.SetPositionAndRotation(from + offset * 0.5f, Quaternion.LookRotation(fwd, -offset / len));
            t.localScale = new Vector3(0.042f, len, 0.008f);
        }

        static void Lapel(Transform t, Vector3 a, Vector3 b, Vector3 fwd)
        {
            Vector3 d = b - a;
            float len = d.magnitude;
            if (len < 1e-4f) { t.localScale = Vector3.zero; return; }
            t.SetPositionAndRotation((a + b) * 0.5f, Quaternion.LookRotation(fwd, -d / len));
            t.localScale = new Vector3(LapelWidth, len, 0.022f);
        }
    }
}
