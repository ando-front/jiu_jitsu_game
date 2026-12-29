// PLATFORM — shows where the two bodies touch and how hard.
//
// The avatars are posed, not simulated, so nothing in the picture says
// "these two parts are pressed together" or "this arm is under load". This
// component reads the two rendered poses each frame and draws:
//
//   - a glow at every place the bodies touch (limb on limb, limb on trunk):
//     larger and warmer the deeper the press;
//   - a line along an arm that holds a grip (orange: pulling) or posts on the
//     other body with a straight arm (cyan: framing), pulsing with the load;
//   - a bright knot at a gripping / posting hand.
//
// World-space marks on the bodies, not HUD meters. Pooled, unlit, no shadows.

using UnityEngine;

namespace BJJSimulator.Platform
{
    [DefaultExecutionOrder(600)]
    public class BJJContactFeedback : MonoBehaviour
    {
        public static bool Enabled = true;

        const int MaxPads = 10;
        const float TouchGap = 0.025f;      // surfaces this close count as touching
        const float DeepPress = 0.07f;      // overlap that reads as full pressure

        struct Seg { public Vector3 A, B; public float R; public int Part; }   // Part: 0 trunk/head, 1 arm, 2 leg

        BJJPoseRig _rig;
        Material _mat;
        Transform[] _pads; MeshRenderer[] _padR; float[] _padLevel;
        LineRenderer[] _arms;      // 0-1 bottom L/R, 2-3 top L/R
        Transform[] _knots; MeshRenderer[] _knotR;
        float[] _armLevel = new float[4];
        readonly Seg[] _b = new Seg[12], _t = new Seg[12];
        MaterialPropertyBlock _mpb;

        static readonly Color Light = new Color(0.9f, 0.95f, 1f, 0.16f);
        static readonly Color Heavy = new Color(1f, 0.5f, 0.12f, 0.38f);
        static readonly Color Pull  = new Color(1f, 0.55f, 0.12f, 1f);
        static readonly Color Push  = new Color(0.35f, 0.85f, 1f, 1f);

        void Start()
        {
            _rig = GetComponent<BJJPoseRig>();
            if (_rig == null) _rig = FindFirstObjectByType<BJJPoseRig>();
            // Additive and drawn over the bodies: a press is by nature hidden
            // between the two surfaces, so the glow has to show through them.
            Shader sh = Shader.Find("Hidden/Internal-Colored");
            bool overlay = sh != null;
            if (sh == null) sh = Shader.Find("Sprites/Default");
            if (sh == null || _rig == null) { enabled = false; return; }
            _mat = new Material(sh);
            if (overlay)
            {
                _mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                _mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.One);
                _mat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Back);
                _mat.SetInt("_ZWrite", 0);
                _mat.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
                _mat.renderQueue = 4000;
            }
            _mpb = new MaterialPropertyBlock();

            var proto = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Mesh sphere = proto.GetComponent<MeshFilter>().sharedMesh;
            Destroy(proto);

            var root = new GameObject("ContactFeedback").transform;
            _pads = new Transform[MaxPads]; _padR = new MeshRenderer[MaxPads]; _padLevel = new float[MaxPads];
            for (int i = 0; i < MaxPads; i++) _pads[i] = Ball(root, sphere, "Pad" + i, out _padR[i]);
            _knots = new Transform[4]; _knotR = new MeshRenderer[4];
            _arms = new LineRenderer[4];
            for (int i = 0; i < 4; i++)
            {
                _knots[i] = Ball(root, sphere, "Knot" + i, out _knotR[i]);
                var go = new GameObject("Arm" + i);
                go.transform.SetParent(root, false);
                var lr = go.AddComponent<LineRenderer>();
                lr.sharedMaterial = _mat;
                lr.positionCount = 3;
                lr.useWorldSpace = true;
                lr.numCapVertices = 4;
                lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                lr.receiveShadows = false;
                lr.enabled = false;
                _arms[i] = lr;
            }
        }

        Transform Ball(Transform root, Mesh mesh, string name, out MeshRenderer r)
        {
            var go = new GameObject(name);
            go.transform.SetParent(root, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = _mat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.enabled = false;
            return go.transform;
        }

        static void Build(ref BJJPoseRig.RenderPose p, Seg[] s)
        {
            s[0]  = new Seg { A = p.Pelvis,    B = p.MidSpine, R = BJJContactResolver.TrunkR,   Part = 0 };
            s[1]  = new Seg { A = p.MidSpine,  B = p.Chest,    R = BJJContactResolver.ChestR,   Part = 0 };
            s[2]  = new Seg { A = p.NeckPivot, B = p.Head,     R = BJJContactResolver.HeadR,    Part = 0 };
            s[3]  = new Seg { A = p.ShoulderL, B = p.ElbowL,   R = BJJContactResolver.UpArmR,   Part = 1 };
            s[4]  = new Seg { A = p.ElbowL,    B = p.HandL,    R = BJJContactResolver.ForeArmR, Part = 1 };
            s[5]  = new Seg { A = p.ShoulderR, B = p.ElbowR,   R = BJJContactResolver.UpArmR,   Part = 1 };
            s[6]  = new Seg { A = p.ElbowR,    B = p.HandR,    R = BJJContactResolver.ForeArmR, Part = 1 };
            s[7]  = new Seg { A = p.HipL,      B = p.KneeL,    R = BJJContactResolver.ThighR,   Part = 2 };
            s[8]  = new Seg { A = p.KneeL,     B = p.AnkleL,   R = BJJContactResolver.ShinR,    Part = 2 };
            s[9]  = new Seg { A = p.HipR,      B = p.KneeR,    R = BJJContactResolver.ThighR,   Part = 2 };
            s[10] = new Seg { A = p.KneeR,     B = p.AnkleR,   R = BJJContactResolver.ShinR,    Part = 2 };
            s[11] = new Seg { A = p.AnkleL,    B = p.ToeL,     R = BJJContactResolver.FootR,    Part = 2 };
        }

        // Closest points between two segments (Ericson, Real-Time Collision Detection 5.1.9).
        static float SegSeg(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2, out Vector3 c1, out Vector3 c2)
        {
            Vector3 d1 = q1 - p1, d2 = q2 - p2, r = p1 - p2;
            float a = Vector3.Dot(d1, d1), e = Vector3.Dot(d2, d2), f = Vector3.Dot(d2, r);
            float s, t;
            if (a <= 1e-8f && e <= 1e-8f) { s = t = 0f; }
            else if (a <= 1e-8f) { s = 0f; t = Mathf.Clamp01(f / e); }
            else
            {
                float c = Vector3.Dot(d1, r);
                if (e <= 1e-8f) { t = 0f; s = Mathf.Clamp01(-c / a); }
                else
                {
                    float b = Vector3.Dot(d1, d2), den = a * e - b * b;
                    s = den > 1e-8f ? Mathf.Clamp01((b * f - c * e) / den) : 0f;
                    t = (b * s + f) / e;
                    if (t < 0f) { t = 0f; s = Mathf.Clamp01(-c / a); }
                    else if (t > 1f) { t = 1f; s = Mathf.Clamp01((b - c) / a); }
                }
            }
            c1 = p1 + d1 * s; c2 = p2 + d2 * t;
            return (c1 - c2).magnitude;
        }

        static float HandGap(Vector3 hand, Seg[] other)
        {
            float best = 9f;
            for (int i = 0; i < other.Length; i++)
            {
                Vector3 ab = other[i].B - other[i].A;
                float u = Mathf.Clamp01(Vector3.Dot(hand - other[i].A, ab) / Mathf.Max(1e-6f, ab.sqrMagnitude));
                float d = (hand - (other[i].A + ab * u)).magnitude - other[i].R - BJJContactResolver.ForeArmR;
                if (d < best) best = d;
            }
            return best;
        }

        void LateUpdate()
        {
            bool on = Enabled && _rig != null && _rig.HasRender;
            if (!on) { HideAll(); return; }
            var bp = _rig.BottomRender; var tp = _rig.TopRender;
            Build(ref bp, _b); Build(ref tp, _t);
            float dt = Time.deltaTime, pulse = 0.5f + 0.5f * Mathf.Sin(Time.time * 14f);

            // ---- body contacts: the deepest few
            int n = 0;
            for (int i = 0; i < _pads.Length; i++) _padLevel[i] = 0f;
            for (int i = 0; i < _b.Length; i++)
            for (int j = 0; j < _t.Length; j++)
            {
                // Arms are shown by their own lines; trunk on trunk is the whole position, not a contact to point at.
                if (_b[i].Part == 0 && _t[j].Part == 0) continue;
                Vector3 c1, c2;
                float gap = SegSeg(_b[i].A, _b[i].B, _t[j].A, _t[j].B, out c1, out c2) - _b[i].R - _t[j].R;
                if (gap > TouchGap) continue;
                float level = Mathf.Clamp01((TouchGap - gap) / (TouchGap + DeepPress));
                // Where the two surfaces meet, weighted by the radii.
                Vector3 at = Vector3.Lerp(c1, c2, _b[i].R / (_b[i].R + _t[j].R));
                int slot = -1;
                // Merge with a pad already near this point.
                for (int k = 0; k < n; k++) if ((_pads[k].position - at).sqrMagnitude < 0.012f) { slot = k; break; }
                if (slot < 0)
                {
                    if (n < MaxPads) slot = n++;
                    else { int weakest = 0; for (int k = 1; k < MaxPads; k++) if (_padLevel[k] < _padLevel[weakest]) weakest = k; if (_padLevel[weakest] < level) slot = weakest; }
                    if (slot >= 0) { _pads[slot].position = at; _padLevel[slot] = 0f; }
                }
                if (slot >= 0 && level > _padLevel[slot])
                {
                    _padLevel[slot] = level;
                    _pads[slot].position = at;
                    float r = Mathf.Max(_b[i].R, _t[j].R);
                    _pads[slot].localScale = Vector3.one * 2f * (0.55f * r + 0.02f + 0.035f * level);
                }
            }
            for (int i = 0; i < _pads.Length; i++)
            {
                bool show = i < n && _padLevel[i] > 0.02f;
                _padR[i].enabled = show;
                if (!show) continue;
                Color c = Color.Lerp(Light, Heavy, _padLevel[i]);
                c.a *= 0.75f + 0.25f * pulse * _padLevel[i];
                _mpb.SetColor("_Color", c);
                _padR[i].SetPropertyBlock(_mpb);
            }

            // ---- arms under load
            Arm(0, bp.ShoulderL, bp.ElbowL, bp.HandL, bp.GripL, _t, dt, pulse);
            Arm(1, bp.ShoulderR, bp.ElbowR, bp.HandR, bp.GripR, _t, dt, pulse);
            Arm(2, tp.ShoulderL, tp.ElbowL, tp.HandL, tp.GripL, _b, dt, pulse);
            Arm(3, tp.ShoulderR, tp.ElbowR, tp.HandR, tp.GripR, _b, dt, pulse);
        }

        void Arm(int i, Vector3 shoulder, Vector3 elbow, Vector3 hand, float grip, Seg[] other, float dt, float pulse)
        {
            float gap = HandGap(hand, other);
            bool touching = gap < 0.06f;
            // A straight arm posted on the other body is a frame; a closed hand on it is a grip.
            float straight = Mathf.InverseLerp(0.35f, -0.6f, Vector3.Dot((shoulder - elbow).normalized, (hand - elbow).normalized));
            bool pulling = touching && grip >= 0.5f;
            bool framing = touching && !pulling && straight > 0.55f;
            float target = pulling ? Mathf.Lerp(0.55f, 1f, grip) : framing ? Mathf.Lerp(0.5f, 1f, straight) : 0f;
            _armLevel[i] = Mathf.MoveTowards(_armLevel[i], target, dt * 5f);
            float level = _armLevel[i];
            bool show = level > 0.03f;
            _arms[i].enabled = show; _knotR[i].enabled = show;
            if (!show) return;

            Color c = pulling || (!framing && grip >= 0.5f) ? Pull : Push;
            float a = level * (0.55f + 0.45f * pulse);
            // Offset toward the camera a little so the line sits on the sleeve, not inside the arm.
            Vector3 lift = Camera.main != null ? -Camera.main.transform.forward * 0.045f : Vector3.up * 0.045f;
            _arms[i].SetPosition(0, shoulder + lift);
            _arms[i].SetPosition(1, elbow + lift);
            _arms[i].SetPosition(2, hand + lift);
            float w = 0.012f + 0.022f * level;
            _arms[i].startWidth = w * 0.6f; _arms[i].endWidth = w;
            Color c0 = c; c0.a = a * 0.25f; Color c1 = c; c1.a = a * 0.9f;
            _arms[i].startColor = c0; _arms[i].endColor = c1;

            _knots[i].position = hand + lift;
            _knots[i].localScale = Vector3.one * (0.07f + 0.05f * level * (0.6f + 0.4f * pulse));
            Color k = c; k.a = 0.5f * a;
            _mpb.SetColor("_Color", k);
            _knotR[i].SetPropertyBlock(_mpb);
        }

        void HideAll()
        {
            if (_pads == null) return;
            for (int i = 0; i < _pads.Length; i++) _padR[i].enabled = false;
            for (int i = 0; i < 4; i++) { _arms[i].enabled = false; _knotR[i].enabled = false; _armLevel[i] = 0f; }
        }
    }
}
