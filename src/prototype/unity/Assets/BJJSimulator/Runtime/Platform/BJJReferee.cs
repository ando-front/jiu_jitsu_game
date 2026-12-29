// PLATFORM — the referee: a third humanoid standing behind the fighters who
// signals the match calls (BJJGameManager.OnRefCall) with IBJJF-style gestures.
//
// The body is a clone of Avatar_Top taken before any pose is written to it, so
// no extra asset is needed. Only the arms move; they are aimed bone by bone.

using UnityEngine;

namespace BJJSimulator.Platform
{
    [RequireComponent(typeof(BJJGameManager))]
    public class BJJReferee : MonoBehaviour
    {
        const float GestureHoldS = 1.6f;
        const float SideStep = 1.3f;   // metres to the camera's right of the fighters
        const float StandOff = 3.2f;   // metres behind the fighters, away from the camera

        BJJGameManager _mgr;
        Transform _body;
        Transform _upperL, _lowerL, _handL, _upperR, _lowerR, _handR;

        // Arm directions in the referee's local space: upperL, lowerL, upperR, lowerR.
        readonly Vector3[] _cur = new Vector3[4];
        readonly Vector3[] _want = new Vector3[4];
        float _gestureUntil;
        bool _placed;

        void Awake()
        {
            _mgr = GetComponent<BJJGameManager>();
            _mgr.OnRefCall += HandleCall;

            Animator src = BJJHumanoidPoseBinder.FindAvatar("Avatar_Top");
            if (src == null) return;
            GameObject go = Instantiate(src.gameObject);
            go.name = "Referee";
            go.hideFlags = HideFlags.DontSave;
            foreach (var mb in go.GetComponentsInChildren<MonoBehaviour>(true)) Destroy(mb);
            var anim = go.GetComponent<Animator>();
            _upperL = anim.GetBoneTransform(HumanBodyBones.LeftUpperArm);
            _lowerL = anim.GetBoneTransform(HumanBodyBones.LeftLowerArm);
            _handL  = anim.GetBoneTransform(HumanBodyBones.LeftHand);
            _upperR = anim.GetBoneTransform(HumanBodyBones.RightUpperArm);
            _lowerR = anim.GetBoneTransform(HumanBodyBones.RightLowerArm);
            _handR  = anim.GetBoneTransform(HumanBodyBones.RightHand);
            anim.enabled = false;
            _body = go.transform;

            SetIdle();
            for (int i = 0; i < 4; i++) _cur[i] = _want[i];
            go.SetActive(false);
        }

        void OnDestroy()
        {
            if (_mgr != null) _mgr.OnRefCall -= HandleCall;
            if (_body != null) Destroy(_body.gameObject);
        }

        void HandleCall(RefCall c)
        {
            // White is signalled with the right arm, blue with the left.
            bool right = c.Side == MatchSide.White;
            SetIdle();
            switch (c.Kind)
            {
                case RefCallKind.Combate:   // arm chops forward between the fighters
                    Arm(true, new Vector3(0f, -0.15f, 1f), new Vector3(0f, -0.45f, 1f));
                    break;
                case RefCallKind.Parou:     // both arms out at shoulder height
                    Arm(true,  new Vector3( 1f, 0.05f, 0.1f), new Vector3( 1f, 0.05f, 0.1f));
                    Arm(false, new Vector3(-1f, 0.05f, 0.1f), new Vector3(-1f, 0.05f, 0.1f));
                    break;
                case RefCallKind.Points:    // arm straight up
                case RefCallKind.Winner:
                    Arm(right, new Vector3(Out(right) * 0.2f, 1f, 0f), new Vector3(Out(right) * 0.05f, 1f, 0f));
                    break;
                case RefCallKind.Advantage: // arm out flat to the side
                    Arm(right, new Vector3(Out(right), 0f, 0f), new Vector3(Out(right), 0f, 0.05f));
                    break;
                case RefCallKind.Penalty:   // fist raised at shoulder height
                    Arm(right, new Vector3(Out(right), 0f, 0.15f), new Vector3(Out(right) * 0.1f, 1f, 0.1f));
                    break;
            }
            _gestureUntil = Time.time + GestureHoldS;
        }

        // The model faces +z, so its right arm is on +x.
        static float Out(bool right) => right ? 1f : -1f;

        void Arm(bool right, Vector3 upper, Vector3 lower)
        {
            int i = right ? 2 : 0;
            _want[i] = upper.normalized;
            _want[i + 1] = lower.normalized;
        }

        void SetIdle()
        {
            Arm(false, new Vector3(-0.12f, -1f, 0.03f), new Vector3(-0.04f, -1f, 0.18f));
            Arm(true,  new Vector3( 0.12f, -1f, 0.03f), new Vector3( 0.04f, -1f, 0.18f));
        }

        void LateUpdate()
        {
            if (_body == null) return;
            bool show = _mgr.Mode == GameMode.Match && _mgr.Lifecycle.CurrentPhase != LifecyclePhase.Prompt;
            if (_body.gameObject.activeSelf != show) _body.gameObject.SetActive(show);
            if (!show) { _placed = false; return; }

            Follow();
            if (Time.time > _gestureUntil) SetIdle();

            float k = 1f - Mathf.Exp(-12f * Time.deltaTime);
            for (int i = 0; i < 4; i++) _cur[i] = Vector3.Slerp(_cur[i], _want[i], k).normalized;

            Aim(_upperL, _lowerL, _cur[0]);
            Aim(_lowerL, _handL,  _cur[1]);
            Aim(_upperR, _lowerR, _cur[2]);
            Aim(_lowerR, _handR,  _cur[3]);
        }

        Vector3 _matPos;

        // Behind the fighters as the camera sees them, facing them. He walks
        // after the pair as they move over the mat.
        void Follow()
        {
            Camera cam = Camera.main;
            if (cam == null) return;
            Vector3 centre = new Vector3(0f, 0f, 0.40f);
            Vector3 away = centre - cam.transform.position; away.y = 0f;
            if (away.sqrMagnitude < 1e-4f) away = Vector3.forward;
            away.Normalize();
            Vector3 side = Vector3.Cross(Vector3.up, away);
            Vector3 want = BJJStage.RigToMat(centre + away * StandOff + side * SideStep);
            if (!_placed || (want - _matPos).sqrMagnitude > 9f) { _matPos = want; if (!_placed) Place(); }
            else _matPos = Vector3.MoveTowards(_matPos, want, 1.6f * Time.deltaTime);
            Vector3 p = BJJStage.MatToRig(_matPos); p.y = 0f;
            _body.position = p;
            Vector3 look = centre - p; look.y = 0f;
            if (look.sqrMagnitude > 1e-4f) _body.rotation = Quaternion.LookRotation(look, Vector3.up);
        }

        void Place()
        {
            Camera cam = Camera.main;
            if (cam == null) return;
            // Level with the guard player's torso: the kneeling top player would hide him.
            Vector3 centre = new Vector3(0f, 0f, 0.40f);
            Vector3 away = centre - cam.transform.position; away.y = 0f;
            if (away.sqrMagnitude < 1e-4f) away = Vector3.forward;
            away.Normalize();
            // Off to the side as well: straight behind, the standing fighters hide him.
            Vector3 side = Vector3.Cross(Vector3.up, away);
            _body.position = centre + away * StandOff + side * SideStep;
            _body.rotation = Quaternion.LookRotation(-away, Vector3.up);
            // Referees wear black. The clone inherits the fighter's per-renderer
            // tint (a property block), which would override the material colour.
            foreach (var r in _body.GetComponentsInChildren<Renderer>(true))
            {
                r.SetPropertyBlock(null);
                foreach (var m in r.materials) m.color = new Color(0.17f, 0.17f, 0.19f); // charcoal: pure black vanishes against the dark backdrop
            }
            _placed = true;
        }

        void Aim(Transform bone, Transform child, Vector3 localDir)
        {
            if (bone == null || child == null) return;
            Vector3 cur = child.position - bone.position;
            if (cur.sqrMagnitude < 1e-8f) return;
            Vector3 want = _body.TransformDirection(localDir);
            bone.rotation = Quaternion.FromToRotation(cur, want) * bone.rotation;
        }
    }
}
