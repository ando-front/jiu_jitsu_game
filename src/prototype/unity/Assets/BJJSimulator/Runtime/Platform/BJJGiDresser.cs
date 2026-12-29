// PLATFORM — a stand-in gi for the Humanoid avatars.
//
// The avatars are bare mannequins. Until real gi meshes are imported, this
// dresses each one in cloth made from its own body. The skin mesh is pushed
// outward, relaxed until the muscle relief is gone, and skinned to the same
// bones, so it bends with every joint like clothing. It is cut into the
// pieces a gi is made of:
//
//   - trousers: everything from the belt down to the ankle;
//   - jacket: torso and sleeves, hanging over the trousers to the upper thigh
//     and standing off them, open in a V at the chest;
//   - lapel: the 5 cm collar band — round the back of the neck, down both
//     sides of the V, left side over right, and on down the front edge;
//   - belt with its knot and two tails, fitted to the hips each frame.
//
// Head, hands, feet and the throat stay bare. Proportions follow the IBJJF
// uniform rules (jacket to the thigh, cuffs to wrist and ankle, loose
// sleeves, 4–5 cm belt).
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
        const float OffTorso = 0.020f, OffUpperArm = 0.026f, OffForearm = 0.032f;
        const float OffThigh = 0.028f, OffShin = 0.034f;
        const float BeltHalfHeight = 0.022f, HemBelowHip = 0.17f, LapelHalfWidth = 0.027f;
        const int RelaxPasses = 10;

        enum Region { Bare, Torso, Neck, UpperArm, Forearm, Thigh, Shin }

        sealed class Suit
        {
            public Animator Animator;
            public Transform Root;
            public Transform Belt, Knot, TailL, TailR;
            public Material Sash;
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
            MatchBelts();
        }

        // Both fighters wear the belt of the match that is being played
        // (match_rules_v1 §1). Without a game manager (the sequence preview)
        // the inspector colours stay.
        public static readonly Color[] RankColors =
        {
            new Color(0.95f, 0.95f, 0.93f), // white
            new Color(0.08f, 0.22f, 0.70f), // blue
            new Color(0.42f, 0.16f, 0.58f), // purple
            new Color(0.36f, 0.20f, 0.09f), // brown
            new Color(0.05f, 0.05f, 0.06f), // black
        };
        BJJGameManager _mgr;
        int _shownBelt = -1;

        void MatchBelts()
        {
            if (_mgr == null) _mgr = GetComponent<BJJGameManager>();
            if (_mgr == null && Application.isPlaying) _mgr = FindFirstObjectByType<BJJGameManager>();
            if (_mgr == null) return;
            int b = Mathf.Clamp((int)_mgr.Belt, 0, RankColors.Length - 1);
            bool built = (_bottom != null && _bottom.Sash != null) || (_top != null && _top.Sash != null);
            if (!built) return;
            if (b == _shownBelt && SashIs(_bottom, b) && SashIs(_top, b)) return;
            _shownBelt = b;
            Paint(_bottom, RankColors[b]); Paint(_top, RankColors[b]);
        }

        static bool SashIs(Suit s, int b)
        {
            if (s == null || s.Sash == null) return true;
            Color c = s.Sash.HasProperty("_BaseColor") ? s.Sash.GetColor("_BaseColor") : s.Sash.color;
            Color w = RankColors[b];
            return Mathf.Abs(c.r - w.r) + Mathf.Abs(c.g - w.g) + Mathf.Abs(c.b - w.b) < 0.01f;
        }

        static void Paint(Suit s, Color c)
        {
            if (s == null || s.Sash == null) return;
            c.a = 1f;
            if (s.Sash.HasProperty("_Color")) s.Sash.SetColor("_Color", c);
            if (s.Sash.HasProperty("_BaseColor")) s.Sash.SetColor("_BaseColor", c);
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
            Material cloth = Mat(s, shader, gi), trim = Mat(s, shader, gi * 0.80f), sash = Mat(s, shader, belt);
            s.Sash = sash;

            Dictionary<Transform, Region> regions = Regions(animator);
            // A model in several skin meshes: the largest is the body surface,
            // the rest fill its seams. Those sit a little under the cloth and
            // read as its folds.
            SkinnedMeshRenderer[] skins = animator.GetComponentsInChildren<SkinnedMeshRenderer>();
            int most = 0;
            foreach (SkinnedMeshRenderer src in skins)
                if (src.sharedMesh != null) most = Mathf.Max(most, src.sharedMesh.vertexCount);
            foreach (SkinnedMeshRenderer src in skins)
                if (src.sharedMesh != null)
                    Shell(s, src, regions, cloth, trim, src.sharedMesh.vertexCount == most ? 1f : 0.3f);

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
                case Region.UpperArm: return OffUpperArm;
                case Region.Forearm: return OffForearm;
                case Region.Thigh: return OffThigh;
                case Region.Shin: return OffShin;
                default: return 0f;
            }
        }

        // Where a bone sat in the mesh's own space when it was bound.
        static bool BindPos(Mesh body, Transform[] bones, Transform bone, out Vector3 pos)
        {
            pos = Vector3.zero;
            if (bone == null) return false;
            int i = System.Array.IndexOf(bones, bone);
            if (i < 0 || i >= body.bindposes.Length) return false;
            pos = body.bindposes[i].inverse.MultiplyPoint3x4(Vector3.zero);
            return true;
        }

        static float Weight(BoneWeight w, bool[] set) =>
            (set[w.boneIndex0] ? w.weight0 : 0f) + (set[w.boneIndex1] ? w.weight1 : 0f)
          + (set[w.boneIndex2] ? w.weight2 : 0f) + (set[w.boneIndex3] ? w.weight3 : 0f);

        // The cloth over one skin mesh: the same skinning, pushed out, relaxed,
        // and cut into trousers, jacket and lapel.
        static void Shell(Suit s, SkinnedMeshRenderer src, Dictionary<Transform, Region> regions, Material cloth, Material trim, float fit)
        {
            Mesh body = src.sharedMesh;
            if (!body.isReadable)
            {
                Debug.LogWarning("BJJGiDresser: enable Read/Write on the model of " + src.name + " to dress it");
                return;
            }
            Vector3[] verts = body.vertices, normals = body.normals;
            BoneWeight[] weights = body.boneWeights;
            Transform[] bones = src.bones;
            int[] tris = body.triangles;
            int n = verts.Length;
            if (normals.Length != n || weights.Length != n) return;
            float unit = 1f / Mathf.Max(1e-6f, src.transform.lossyScale.x); // mesh units per metre

            // Weld: a hard-edged model splits its vertices along every edge.
            // Cloth is one surface, so work on the welded points.
            var index = new Dictionary<Vector3Int, int>(n);
            var weld = new int[n];
            var first = new List<int>(n);
            for (int i = 0; i < n; i++)
            {
                Vector3Int k = Vector3Int.RoundToInt(verts[i] * (20000f / unit));
                int w;
                if (!index.TryGetValue(k, out w)) { w = first.Count; index[k] = w; first.Add(i); }
                weld[i] = w;
            }
            int m = first.Count;
            var wNormal = new Vector3[m];
            for (int i = 0; i < n; i++) wNormal[weld[i]] += normals[i];
            for (int j = 0; j < m; j++) wNormal[j] = wNormal[j].sqrMagnitude > 1e-12f ? wNormal[j].normalized : Vector3.up;

            // Per-bone cloth data.
            var boneOffset = new float[bones.Length];
            bool[] bare = new bool[bones.Length], arm = new bool[bones.Length], shin = new bool[bones.Length], neck = new bool[bones.Length];
            for (int b = 0; b < bones.Length; b++)
            {
                Region r = Region.Bare;
                if (bones[b] != null) regions.TryGetValue(bones[b], out r);
                boneOffset[b] = Offset(r);
                bare[b] = r == Region.Bare || r == Region.Neck;
                arm[b] = r == Region.UpperArm || r == Region.Forearm;
                shin[b] = r == Region.Shin;
                neck[b] = r == Region.Neck;
            }

            // Body frame at bind time, for the cuts that follow the body's
            // height and front: belt line, hem, the V of the lapels.
            Animator an = s.Animator;
            Vector3 legL, legR, armL, armR, neckPos;
            bool framed = BindPos(body, bones, an.GetBoneTransform(HumanBodyBones.LeftUpperLeg), out legL)
                        & BindPos(body, bones, an.GetBoneTransform(HumanBodyBones.RightUpperLeg), out legR)
                        & BindPos(body, bones, an.GetBoneTransform(HumanBodyBones.LeftUpperArm), out armL)
                        & BindPos(body, bones, an.GetBoneTransform(HumanBodyBones.RightUpperArm), out armR)
                        & BindPos(body, bones, an.GetBoneTransform(HumanBodyBones.Neck), out neckPos);
            Vector3 origin = (legL + legR) * 0.5f, up = Vector3.up, right = Vector3.right, fwd = Vector3.forward;
            float torsoLen = 0.5f;
            if (framed)
            {
                up = (armL + armR) * 0.5f - origin;
                torsoLen = up.magnitude / unit;
                up.Normalize();
                right = Vector3.ProjectOnPlane(armR - armL, up).normalized;
                fwd = Vector3.Cross(right, up);
            }
            float vBelt = torsoLen * 0.20f, vHem = -HemBelowHip;
            float vCollar = framed ? Vector3.Dot(neckPos - origin, up) / unit - 0.015f : torsoLen;

            // Welded per-point data.
            var off = new float[m];
            var u = new float[m]; var v = new float[m]; var front = new float[m];
            var wBare = new float[m]; var wArm = new float[m]; var wShin = new float[m]; var wNeck = new float[m];
            for (int j = 0; j < m; j++)
            {
                int i = first[j];
                BoneWeight w = weights[i];
                wBare[j] = Weight(w, bare); wArm[j] = Weight(w, arm); wShin[j] = Weight(w, shin); wNeck[j] = Weight(w, neck);
                float o = boneOffset[w.boneIndex0] * w.weight0 + boneOffset[w.boneIndex1] * w.weight1
                        + boneOffset[w.boneIndex2] * w.weight2 + boneOffset[w.boneIndex3] * w.weight3;
                // Cuffs keep their width right up to the cut.
                if (wBare[j] > 0f && wBare[j] < 0.5f) o /= Mathf.Max(0.5f, 1f - wBare[j]);
                off[j] = o * fit;
                Vector3 d = verts[i] - origin;
                u[j] = Vector3.Dot(d, right) / unit;
                v[j] = Vector3.Dot(d, up) / unit;
                front[j] = Vector3.Dot(wNormal[j], fwd);
            }

            // Neighbours, for relaxing.
            var nb = new List<int>[m];
            for (int j = 0; j < m; j++) nb[j] = new List<int>(6);
            for (int t = 0; t < tris.Length; t += 3)
                for (int e = 0; e < 3; e++)
                {
                    int a = weld[tris[t + e]], b = weld[tris[t + (e + 1) % 3]];
                    if (a == b) continue;
                    if (!nb[a].Contains(b)) nb[a].Add(b);
                    if (!nb[b].Contains(a)) nb[b].Add(a);
                }

            // Push out, then relax: averaging each point with its neighbours
            // irons the muscle relief out of the cloth. A point never sinks
            // closer to the body than half its stand-off.
            var pos = new Vector3[m];
            for (int j = 0; j < m; j++) pos[j] = verts[first[j]] + wNormal[j] * (off[j] * unit);
            var next = new Vector3[m];
            for (int pass = 0; pass < RelaxPasses; pass++)
            {
                for (int j = 0; j < m; j++)
                {
                    List<int> ring = nb[j];
                    if (ring.Count == 0 || off[j] <= 0f) { next[j] = pos[j]; continue; }
                    Vector3 mean = Vector3.zero;
                    for (int q = 0; q < ring.Count; q++) mean += pos[ring[q]];
                    Vector3 p = Vector3.Lerp(pos[j], mean / ring.Count, 0.6f);
                    Vector3 skin = verts[first[j]];
                    float clear = Vector3.Dot(p - skin, wNormal[j]), least = off[j] * 0.5f * unit;
                    if (clear < least) p += wNormal[j] * (least - clear);
                    next[j] = p;
                }
                Vector3[] swap = pos; pos = next; next = swap;
            }

            // Lapel lines in (u, v): the wearer's left lapel runs from the left
            // of the neck across to the right hip and on down the front edge;
            // the right one runs under it. Between them, above where they
            // cross, the chest is open.
            var inTrousers = new bool[m]; var inJacket = new bool[m]; var inOpening = new bool[m]; var inLapel = new bool[m];
            var jacketPos = new Vector3[m]; var lapelPos = new Vector3[m]; var onChest = new bool[m];
            for (int j = 0; j < m; j++)
            {
                bool clothed = wBare[j] < 0.5f;
                inTrousers[j] = clothed && wArm[j] < 0.5f && v[j] <= vBelt + 0.03f;
                inJacket[j] = clothed && wShin[j] < 0.5f && v[j] >= vHem;
                // Below the belt the jacket hangs clear of the trousers.
                float skirt = Mathf.Clamp01((vBelt - v[j]) / 0.18f);
                float extra = v[j] < vBelt + 0.03f ? 0.006f + 0.010f * skirt : 0f;
                jacketPos[j] = pos[j] + wNormal[j] * (extra * fit * unit);
                lapelPos[j] = jacketPos[j] + wNormal[j] * (0.007f * unit);

                if (!framed) continue;
                float tTop = Mathf.InverseLerp(vCollar, vBelt, v[j]);
                float lineL = v[j] >= vBelt ? Mathf.Lerp(-0.075f, 0.045f, tTop) : Mathf.Lerp(0.045f, 0.065f, Mathf.InverseLerp(vBelt, vHem, v[j]));
                float lineR = Mathf.Lerp(0.075f, 0.0f, tTop);
                bool chest = front[j] > 0.15f && wArm[j] < 0.3f && v[j] <= vCollar + 0.03f;
                bool above = v[j] >= vBelt;
                inOpening[j] = chest && above && u[j] > lineL + 0.012f && u[j] < lineR - 0.012f;
                onChest[j] = chest && v[j] >= vHem - 0.03f;
                // The collar goes on round the back of the neck.
                bool collar = wNeck[j] > 0.25f && wNeck[j] < 0.9f && front[j] < 0.35f;
                inLapel[j] = collar;
                if (collar) lapelPos[j] = verts[first[j]] + wNormal[j] * (0.014f * unit);
            }

            var trousers = new List<int>(tris.Length); var jacket = new List<int>(tris.Length); var lapel = new List<int>();
            for (int t = 0; t < tris.Length; t += 3)
            {
                int a = weld[tris[t]], b = weld[tris[t + 1]], c = weld[tris[t + 2]];
                if (inTrousers[a] && inTrousers[b] && inTrousers[c]) { trousers.Add(tris[t]); trousers.Add(tris[t + 1]); trousers.Add(tris[t + 2]); }
                bool open = inOpening[a] && inOpening[b] && inOpening[c];
                if (inJacket[a] && inJacket[b] && inJacket[c] && !open) { jacket.Add(tris[t]); jacket.Add(tris[t + 1]); jacket.Add(tris[t + 2]); }
                int band = (inLapel[a] ? 1 : 0) + (inLapel[b] ? 1 : 0) + (inLapel[c] ? 1 : 0);
                if (band >= 2) { lapel.Add(tris[t]); lapel.Add(tris[t + 1]); lapel.Add(tris[t + 2]); }
            }

            Layer(s, src, body, weld, pos, trousers, cloth, "Trousers");
            Layer(s, src, body, weld, jacketPos, jacket, cloth, "Jacket");
            Layer(s, src, body, weld, lapelPos, lapel, trim, "Collar");

            // The lapel bands themselves are ribbons laid on the jacket, so
            // their edges are clean whatever the body mesh's triangles do.
            if (!framed || fit < 1f) return;
            var chestIdx = new List<int>();
            for (int j = 0; j < m; j++) if (onChest[j]) chestIdx.Add(j);
            if (chestIdx.Count < 8) return;
            var cu = new List<float>(); var cv = new List<float>();
            for (float vv = vCollar + 0.02f; vv > vBelt; vv -= 0.02f) { cu.Add(Mathf.Lerp(-0.075f, 0.045f, Mathf.InverseLerp(vCollar, vBelt, vv))); cv.Add(vv); }
            for (float vv = vBelt; vv >= vHem; vv -= 0.02f) { cu.Add(Mathf.Lerp(0.045f, 0.065f, Mathf.InverseLerp(vBelt, vHem, vv))); cv.Add(vv); }
            Ribbon(s, src, body, first, wNormal, jacketPos, u, v, chestIdx, cu, cv, unit, trim, "LapelLeft");
            cu.Clear(); cv.Clear();
            float vCross = Mathf.Lerp(vCollar, vBelt, 0.70f);
            for (float vv = vCollar + 0.02f; vv > vCross; vv -= 0.02f) { cu.Add(Mathf.Lerp(0.075f, 0.0f, Mathf.InverseLerp(vCollar, vBelt, vv))); cv.Add(vv); }
            Ribbon(s, src, body, first, wNormal, jacketPos, u, v, chestIdx, cu, cv, unit, trim, "LapelRight");
        }

        // A band of cloth along a line drawn on the chest in (u, v): each of
        // its points sits on the jacket nearest to it and follows that
        // point's bones.
        static void Ribbon(Suit s, SkinnedMeshRenderer src, Mesh body, List<int> first, Vector3[] wNormal, Vector3[] surface,
                           float[] u, float[] v, List<int> candidates, List<float> lineU, List<float> lineV, float unit, Material mat, string name)
        {
            int rows = lineU.Count;
            if (rows < 2) return;
            BoneWeight[] weights = body.boneWeights;
            var verts = new Vector3[rows * 2]; var norms = new Vector3[rows * 2]; var bw = new BoneWeight[rows * 2];
            for (int r = 0; r < rows; r++)
                for (int e = 0; e < 2; e++)
                {
                    float pu = lineU[r] + (e == 0 ? -LapelHalfWidth : LapelHalfWidth), pv = lineV[r];
                    Vector3 p = Vector3.zero, nn = Vector3.zero;
                    float total = 0f, best = float.MaxValue; int nearest = candidates[0];
                    for (int c = 0; c < candidates.Count; c++)
                    {
                        int j = candidates[c];
                        float du = u[j] - pu, dv = v[j] - pv, d2 = du * du + dv * dv;
                        if (d2 > 0.0016f) continue; // 4 cm
                        float w = 1f / (d2 + 1e-5f); w *= w;
                        p += surface[j] * w; nn += wNormal[j] * w; total += w;
                        if (d2 < best) { best = d2; nearest = j; }
                    }
                    if (total <= 0f)
                    {
                        for (int c = 0; c < candidates.Count; c++)
                        {
                            int j = candidates[c];
                            float du = u[j] - pu, dv = v[j] - pv, d2 = du * du + dv * dv;
                            if (d2 < best) { best = d2; nearest = j; }
                        }
                        p = surface[nearest]; nn = wNormal[nearest]; total = 1f;
                    }
                    nn.Normalize();
                    int k = r * 2 + e;
                    verts[k] = p / total + nn * (0.012f * unit);
                    norms[k] = nn;
                    bw[k] = weights[first[nearest]];
                }
            var tris = new List<int>((rows - 1) * 6);
            for (int r = 0; r < rows - 1; r++)
            {
                int a = r * 2, b = a + 1, c = a + 2, d = a + 3;
                bool flip = Vector3.Dot(Vector3.Cross(verts[b] - verts[a], verts[c] - verts[a]), norms[a]) < 0f;
                if (flip) { tris.Add(a); tris.Add(c); tris.Add(b); tris.Add(b); tris.Add(c); tris.Add(d); }
                else { tris.Add(a); tris.Add(b); tris.Add(c); tris.Add(b); tris.Add(d); tris.Add(c); }
            }
            var mesh = new Mesh { name = body.name + "_Gi" + name, hideFlags = HideFlags.DontSave };
            mesh.vertices = verts; mesh.normals = norms; mesh.boneWeights = bw; mesh.bindposes = body.bindposes;
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            s.Owned.Add(mesh);
            var go = new GameObject(src.name + "_Gi" + name) { hideFlags = HideFlags.DontSave };
            go.transform.SetParent(s.Root, false);
            var smr = go.AddComponent<SkinnedMeshRenderer>();
            smr.sharedMesh = mesh; smr.bones = src.bones; smr.rootBone = src.rootBone; smr.sharedMaterial = mat;
            smr.localBounds = src.localBounds; smr.updateWhenOffscreen = true;
            if (!Application.isPlaying) smr.forceMatrixRecalculationPerRender = true;
        }

        // One skinned piece of cloth from welded positions and a triangle list.
        static void Layer(Suit s, SkinnedMeshRenderer src, Mesh body, int[] weld, Vector3[] pos, List<int> tris, Material mat, string name)
        {
            if (tris.Count == 0) return;
            int n = weld.Length;
            var outVerts = new Vector3[n];
            for (int i = 0; i < n; i++) outVerts[i] = pos[weld[i]];
            // Smooth normals over the welded surface: cloth has no facets.
            var wN = new Vector3[pos.Length];
            for (int t = 0; t < tris.Count; t += 3)
            {
                int a = weld[tris[t]], b = weld[tris[t + 1]], c = weld[tris[t + 2]];
                Vector3 fn = Vector3.Cross(pos[b] - pos[a], pos[c] - pos[a]);
                wN[a] += fn; wN[b] += fn; wN[c] += fn;
            }
            var outNormals = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                Vector3 nn = wN[weld[i]];
                outNormals[i] = nn.sqrMagnitude > 1e-20f ? nn.normalized : Vector3.up;
            }

            var mesh = new Mesh { name = body.name + "_Gi" + name, hideFlags = HideFlags.DontSave };
            mesh.indexFormat = n > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
            mesh.vertices = outVerts;
            mesh.normals = outNormals;
            mesh.boneWeights = body.boneWeights;
            mesh.bindposes = body.bindposes;
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            s.Owned.Add(mesh);

            var go = new GameObject(src.name + "_Gi" + name) { hideFlags = HideFlags.DontSave };
            go.transform.SetParent(s.Root, false);
            var smr = go.AddComponent<SkinnedMeshRenderer>();
            smr.sharedMesh = mesh;
            smr.bones = src.bones;
            smr.rootBone = src.rootBone;
            smr.sharedMaterial = mat;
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

            float halfW = hipHalf + 0.10f, halfD = 0.14f;
            Vector3 waist = hipMid + up * (torsoLen * 0.20f);

            // Belt: 4–5 cm wide, knotted in front, two tails hanging.
            s.Belt.SetPositionAndRotation(waist, rot);
            s.Belt.localScale = new Vector3((halfW + 0.012f) * 2f, BeltHalfHeight, (halfD + 0.012f) * 2f);
            Vector3 knot = waist + fwd * (halfD + 0.022f);
            s.Knot.SetPositionAndRotation(knot, rot);
            s.Knot.localScale = new Vector3(0.065f, 0.045f, 0.03f);
            Tail(s.TailL, knot, -right * 0.045f - up * 0.19f + fwd * 0.01f, fwd);
            Tail(s.TailR, knot, right * 0.055f - up * 0.17f + fwd * 0.01f, fwd);

        }

        static void Tail(Transform t, Vector3 from, Vector3 offset, Vector3 fwd)
        {
            float len = offset.magnitude;
            t.SetPositionAndRotation(from + offset * 0.5f, Quaternion.LookRotation(fwd, -offset / len));
            t.localScale = new Vector3(0.042f, len, 0.008f);
        }

    }
}
