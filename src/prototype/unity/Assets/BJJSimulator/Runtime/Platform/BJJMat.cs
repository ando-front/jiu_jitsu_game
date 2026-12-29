// PLATFORM — the competition mat: an 8 m square with a 1 m safety border and
// metre lines, drawn where BJJStage says the mat is relative to the rig.

using UnityEngine;

namespace BJJSimulator.Platform
{
    public class BJJMat : MonoBehaviour
    {
        Transform _root;

        void Start()
        {
            _root = new GameObject("Mat").transform;
            _root.gameObject.hideFlags = HideFlags.DontSave;
            float half = StandOps.MatHalf;
            Quad("Border", Vector3.zero, (half + 1f) * 2f, (half + 1f) * 2f, -0.012f, new Color(0.50f, 0.40f, 0.12f));
            Quad("Area",   Vector3.zero, half * 2f, half * 2f, -0.008f, new Color(0.13f, 0.20f, 0.30f));
            var line = new Color(0.20f, 0.29f, 0.41f);
            for (int i = -(int)half + 1; i < (int)half; i++)
            {
                Quad("LineX", new Vector3(i, 0f, 0f), 0.03f, half * 2f, -0.005f, line);
                Quad("LineZ", new Vector3(0f, 0f, i), half * 2f, 0.03f, -0.005f, line);
            }
            Quad("Centre", Vector3.zero, 0.5f, 0.06f, -0.003f, new Color(0.85f, 0.85f, 0.85f));
        }

        void Quad(string name, Vector3 centre, float sx, float sz, float y, Color c)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            go.name = name;
            Destroy(go.GetComponent<Collider>());
            go.transform.SetParent(_root, false);
            go.transform.localPosition = new Vector3(centre.x, y, centre.z);
            go.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            go.transform.localScale = new Vector3(sx, sz, 1f);
            var r = go.GetComponent<MeshRenderer>();
            // Match the active render pipeline, or the material renders magenta.
            var rp = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline
                     ?? UnityEngine.Rendering.GraphicsSettings.defaultRenderPipeline;
            Shader sh = rp != null ? Shader.Find("Universal Render Pipeline/Lit") : null;
            if (sh == null) sh = Shader.Find("Standard");
            if (sh == null) sh = Shader.Find("Universal Render Pipeline/Lit");
            var m = new Material(sh);
            m.color = c;
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", 0.15f);
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", 0.15f);
            r.sharedMaterial = m;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        void LateUpdate()
        {
            if (_root == null) return;
            _root.position = BJJStage.MatToRig(Vector3.zero);
            _root.rotation = BJJStage.MatRotationInRig;
        }

        void OnDestroy() { if (_root != null) Destroy(_root.gameObject); }
    }
}
