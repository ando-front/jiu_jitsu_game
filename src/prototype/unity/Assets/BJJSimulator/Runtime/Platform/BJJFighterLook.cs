// PLATFORM — makes the bare mannequin avatars read as fighters.
//
//   - Build: the skin mesh is thickened where a grappler carries muscle
//     (shoulders, lats, chest, neck, arms, thighs) and drawn in at the waist.
//     The mesh keeps its skinning, so it bends as before.
//   - Skin: head, hands and feet get a skin tone in place of the team tint
//     (the gi already tells the two apart).
//   - Head: eyes, brows, nose, mouth, ears and cropped hair, fitted to the
//     measured head and parented to the head bone.
//
// Needs Read/Write enabled on the avatar model (as BJJGiDresser does). Runs
// before BJJGiDresser builds its cloth, so the gi is cut from the new build.
// Nothing it makes is saved into the scene.

using System.Collections.Generic;
using UnityEngine;

namespace BJJSimulator.Platform
{
    [DefaultExecutionOrder(200)]
    public class BJJFighterLook : MonoBehaviour
    {
        public Animator Bottom;
        public Animator Top;
        public Color BottomSkin = new Color(0.86f, 0.66f, 0.54f);
        public Color TopSkin = new Color(0.63f, 0.45f, 0.34f);
        public Color BottomHair = new Color(0.07f, 0.06f, 0.06f);
        public Color TopHair = new Color(0.24f, 0.15f, 0.09f);

        readonly List<Object> _owned = new List<Object>();
        readonly List<KeyValuePair<SkinnedMeshRenderer, Mesh>> _original = new List<KeyValuePair<SkinnedMeshRenderer, Mesh>>();

        void Start()
        {
            if (Bottom == null) Bottom = BJJHumanoidPoseBinder.FindAvatar("Avatar_Bottom");
            if (Top == null) Top = BJJHumanoidPoseBinder.FindAvatar("Avatar_Top");
            if (Bottom != null) Build(Bottom, BottomSkin, BottomHair, 0.013f);
            if (Top != null) Build(Top, TopSkin, TopHair, 0.006f);
        }

        void OnDestroy()
        {
            foreach (var kv in _original) if (kv.Key != null) kv.Key.sharedMesh = kv.Value;
            foreach (var o in _owned) if (o != null) Destroy(o);
        }

        // Metres of extra flesh by bone; negative draws in.
        static void Push(Animator a, Dictionary<Transform, float> map, float m, params HumanBodyBones[] bones)
        {
            foreach (var b in bones) { var t = a.GetBoneTransform(b); if (t != null) map[t] = m; }
        }

        void Build(Animator a, Color skin, Color hair, float hairLength)
        {
            var push = new Dictionary<Transform, float>();
            Push(a, push, 0.026f, HumanBodyBones.UpperChest);
            Push(a, push, 0.016f, HumanBodyBones.Chest);
            Push(a, push, -0.006f, HumanBodyBones.Spine);
            Push(a, push, 0.004f, HumanBodyBones.Hips);
            Push(a, push, 0.018f, HumanBodyBones.Neck);
            Push(a, push, 0.024f, HumanBodyBones.LeftShoulder, HumanBodyBones.RightShoulder);
            Push(a, push, 0.020f, HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm);
            Push(a, push, 0.011f, HumanBodyBones.LeftLowerArm, HumanBodyBones.RightLowerArm);
            Push(a, push, 0.015f, HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg);
            Push(a, push, 0.008f, HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg);
            var torso = new HashSet<Transform>();
            foreach (var b in new[] { HumanBodyBones.UpperChest, HumanBodyBones.Chest, HumanBodyBones.Spine, HumanBodyBones.LeftShoulder, HumanBodyBones.RightShoulder })
            { var t = a.GetBoneTransform(b); if (t != null) torso.Add(t); }

            Transform head = a.GetBoneTransform(HumanBodyBones.Head);
            var block = new MaterialPropertyBlock();
            bool faced = false;
            foreach (var smr in a.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                Mesh body = smr.sharedMesh;
                if (body == null) continue;
                smr.GetPropertyBlock(block);
                block.SetColor("_Color", skin); block.SetColor("_BaseColor", skin);
                smr.SetPropertyBlock(block);
                if (!body.isReadable)
                {
                    Debug.LogWarning("BJJFighterLook: enable Read/Write on the model of " + smr.name);
                    continue;
                }
                Vector3[] verts = body.vertices, normals = body.normals;
                BoneWeight[] weights = body.boneWeights;
                Transform[] bones = smr.bones;
                int n = verts.Length;
                if (normals.Length != n || weights.Length != n) continue;
                float unit = 1f / Mathf.Max(1e-6f, smr.transform.lossyScale.x); // mesh units per metre

                // A hard-edged model splits its vertices along every edge: move
                // the welded points, or the surface cracks.
                var index = new Dictionary<Vector3Int, int>(n);
                var weld = new int[n];
                var sum = new List<Vector3>(n);
                for (int i = 0; i < n; i++)
                {
                    Vector3Int k = Vector3Int.RoundToInt(verts[i] * (20000f / unit));
                    int w;
                    if (!index.TryGetValue(k, out w)) { w = sum.Count; index[k] = w; sum.Add(Vector3.zero); }
                    weld[i] = w;
                    sum[w] += normals[i];
                }

                var amount = new float[bones.Length];
                var wide = new bool[bones.Length];
                for (int b = 0; b < bones.Length; b++)
                {
                    float m;
                    if (bones[b] != null && push.TryGetValue(bones[b], out m)) amount[b] = m;
                    wide[b] = bones[b] != null && torso.Contains(bones[b]);
                }
                var moved = new Vector3[n];
                for (int i = 0; i < n; i++)
                {
                    BoneWeight w = weights[i];
                    Vector3 nrm = sum[weld[i]].normalized;
                    // The torso grows sideways more than front to back: a V taper.
                    float side = 0.55f + 1.0f * Mathf.Abs(nrm.x);
                    float d = Part(w.boneIndex0, w.weight0, amount, wide, side) + Part(w.boneIndex1, w.weight1, amount, wide, side)
                            + Part(w.boneIndex2, w.weight2, amount, wide, side) + Part(w.boneIndex3, w.weight3, amount, wide, side);
                    moved[i] = verts[i] + nrm * (d * unit);
                }
                Mesh built = Instantiate(body);
                built.name = body.name + " (fighter)";
                built.vertices = moved;
                built.RecalculateBounds();
                _owned.Add(built);
                _original.Add(new KeyValuePair<SkinnedMeshRenderer, Mesh>(smr, body));
                smr.sharedMesh = built;

                // The face goes on the mesh that carries the skull.
                int hi = head != null ? System.Array.IndexOf(bones, head) : -1;
                if (!faced && hi >= 0 && hi < body.bindposes.Length)
                    faced = Face(head, body, verts, sum, weld, weights, hi, skin, hair, hairLength);
            }
        }

        static float Part(int bone, float weight, float[] amount, bool[] wide, float side) =>
            weight <= 0f ? 0f : weight * amount[bone] * (wide[bone] ? side : 1f);

        static float HeadWeight(BoneWeight w, int hi) =>
            (w.boneIndex0 == hi ? w.weight0 : 0f) + (w.boneIndex1 == hi ? w.weight1 : 0f)
          + (w.boneIndex2 == hi ? w.weight2 : 0f) + (w.boneIndex3 == hi ? w.weight3 : 0f);

        bool Face(Transform head, Mesh body, Vector3[] verts, List<Vector3> normalSum, int[] weld, BoneWeight[] weights,
                  int hi, Color skin, Color hair, float hairLength)
        {
            // Measure the skull in the head bone's own frame (+y up, +z out of the face).
            Matrix4x4 toHead = body.bindposes[hi];
            int n = verts.Length;
            var local = new Vector3[n];
            var inHead = new bool[n];
            Vector3 min = Vector3.one * 1e9f, max = Vector3.one * -1e9f;
            int count = 0;
            for (int i = 0; i < n; i++)
            {
                if (HeadWeight(weights[i], hi) < 0.6f) continue;
                local[i] = toHead.MultiplyPoint3x4(verts[i]);
                inHead[i] = true; count++;
                min = Vector3.Min(min, local[i]); max = Vector3.Max(max, local[i]);
            }
            if (count < 30) return false;
            float r = (max.x - min.x) * 0.5f;                 // half the width of the head
            float hz = (max.z - min.z) * 0.5f;
            Vector3 skull = new Vector3((max.x + min.x) * 0.5f, max.y - r * 1.05f, (max.z + min.z) * 0.5f);
            if (r < 0.03f || r > 0.3f) return false;

            Material mSkin = Mat(skin * 0.94f), mWhite = Mat(new Color(0.93f, 0.92f, 0.88f)), mDark = Mat(new Color(0.05f, 0.04f, 0.04f));
            Material mHair = Mat(hair), mLip = Mat(new Color(0.42f, 0.20f, 0.18f));

            float eyeY = skull.y - 0.10f * r;
            for (int s = -1; s <= 1; s += 2)
            {
                float x = skull.x + s * 0.40f * r;
                float z = Surface(skull, r, hz, x, eyeY);
                Feature(head, PrimitiveType.Sphere, "Eye", mWhite, new Vector3(x, eyeY, z - 0.03f * r), new Vector3(0.30f, 0.16f, 0.12f) * r, Quaternion.identity);
                Feature(head, PrimitiveType.Sphere, "Pupil", mDark, new Vector3(x, eyeY, z + 0.02f * r), new Vector3(0.13f, 0.13f, 0.06f) * r, Quaternion.identity);
                // Brows set low and angled in: a fighter's stare.
                Feature(head, PrimitiveType.Cube, "Brow", mHair, new Vector3(x, eyeY + 0.19f * r, z + 0.01f * r), new Vector3(0.38f, 0.06f, 0.08f) * r, Quaternion.Euler(0f, 0f, s * 9f));
                Feature(head, PrimitiveType.Sphere, "Ear", mSkin, new Vector3(skull.x + s * 0.99f * r, eyeY - 0.10f * r, skull.z - 0.10f * hz), new Vector3(0.14f, 0.36f, 0.24f) * r, Quaternion.Euler(0f, s * -15f, 0f));
            }
            float noseY = eyeY - 0.30f * r;
            Feature(head, PrimitiveType.Sphere, "Nose", mSkin, new Vector3(skull.x, noseY, Surface(skull, r, hz, skull.x, noseY) + 0.03f * r), new Vector3(0.22f, 0.44f, 0.30f) * r, Quaternion.Euler(-12f, 0f, 0f));
            float mouthY = eyeY - 0.68f * r;
            Feature(head, PrimitiveType.Cube, "Mouth", mLip, new Vector3(skull.x, mouthY, Surface(skull, r, hz, skull.x, mouthY) - 0.02f * r), new Vector3(0.44f, 0.05f, 0.08f) * r, Quaternion.identity);

            // Cropped hair: the scalp above the hairline, lifted off the skull.
            Vector3[] hv = new Vector3[n];
            var map = new int[n];
            var hverts = new List<Vector3>();
            for (int i = 0; i < n; i++)
            {
                map[i] = -1;
                if (!inHead[i]) continue;
                float ny = (local[i].y - skull.y) / r, nz = (local[i].z - skull.z) / hz;
                if (ny < 0.12f + 0.52f * nz) continue;          // forehead high in front, nape low behind
                Vector3 nrm = toHead.MultiplyVector(normalSum[weld[i]]).normalized;
                map[i] = hverts.Count;
                hverts.Add(local[i] + nrm * hairLength);
            }
            int[] tris = body.triangles;
            var htris = new List<int>();
            for (int t = 0; t < tris.Length; t += 3)
            {
                int a = map[tris[t]], b = map[tris[t + 1]], c = map[tris[t + 2]];
                if (a < 0 || b < 0 || c < 0) continue;
                htris.Add(a); htris.Add(b); htris.Add(c);
            }
            if (htris.Count > 0)
            {
                var mesh = new Mesh { name = "Hair" };
                mesh.SetVertices(hverts);
                mesh.SetTriangles(htris, 0);
                mesh.RecalculateNormals();
                mesh.RecalculateBounds();
                _owned.Add(mesh);
                var go = new GameObject("Hair");
                go.hideFlags = HideFlags.DontSave;
                go.transform.SetParent(head, false);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                go.AddComponent<MeshRenderer>().sharedMaterial = mHair;
                _owned.Add(go);
            }
            return true;
        }

        // Front surface of the skull, taken as an ellipsoid.
        static float Surface(Vector3 skull, float r, float hz, float x, float y)
        {
            float dx = (x - skull.x) / r, dy = (y - skull.y) / (r * 1.3f);
            return skull.z + hz * Mathf.Sqrt(Mathf.Max(0.08f, 1f - dx * dx - dy * dy));
        }

        void Feature(Transform head, PrimitiveType type, string name, Material mat, Vector3 pos, Vector3 size, Quaternion rot)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            go.hideFlags = HideFlags.DontSave;
            Destroy(go.GetComponent<Collider>());
            go.transform.SetParent(head, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = rot;
            go.transform.localScale = size;
            var mr = go.GetComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _owned.Add(go);
        }

        Material Mat(Color c)
        {
            var rp = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline
                     ?? UnityEngine.Rendering.GraphicsSettings.defaultRenderPipeline;
            Shader sh = rp != null ? Shader.Find("Universal Render Pipeline/Lit") : null;
            if (sh == null) sh = Shader.Find("Standard");
            if (sh == null) sh = Shader.Find("Universal Render Pipeline/Lit");
            var m = new Material(sh);
            c.a = 1f;
            m.color = c;
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", 0.2f);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", 0.2f);
            _owned.Add(m);
            return m;
        }
    }
}
