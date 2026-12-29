// PLATFORM — pulls the camera back while the athletes are standing (match mode),
// and returns it to the scene's authored ground framing afterwards.

using UnityEngine;

namespace BJJSimulator.Platform
{
    [RequireComponent(typeof(BJJGameManager))]
    public class BJJMatchCamera : MonoBehaviour
    {
        const float StandBack = 1.7f, StandUp = 0.25f, StandLookY = 0.95f;

        BJJGameManager _mgr;
        Transform _cam;
        Vector3 _groundPos, _basePos;
        Quaternion _groundRot, _baseRot;
        float _blend;   // 0 = ground framing, 1 = standing framing

        void Start()
        {
            _mgr = GetComponent<BJJGameManager>();
            if (Camera.main == null) return;
            _cam = Camera.main.transform;
            _groundPos = _basePos = _cam.position;
            _groundRot = _baseRot = _cam.rotation;
        }

        void LateUpdate()
        {
            if (_cam == null) return;
            bool wide = _mgr.Standing && _mgr.Lifecycle.CurrentPhase != LifecyclePhase.Prompt;
            float target = wide ? 1f : 0f;
            float next = Mathf.MoveTowards(_blend, target, Time.deltaTime * 1.8f);
            if (Mathf.Approximately(next, _blend) && (_blend == 0f || _blend == 1f)) return;
            _blend = next;
            float k = Mathf.SmoothStep(0f, 1f, _blend);

            Vector3 back = -(_groundRot * Vector3.forward); back.y = 0f; back.Normalize();
            Vector3 standPos = _groundPos + back * StandBack + Vector3.up * StandUp;
            Vector3 lookAt = _groundPos + (_groundRot * Vector3.forward) * 2.4f; lookAt.y = StandLookY;
            Quaternion standRot = Quaternion.LookRotation(lookAt - standPos, Vector3.up);

            // Move by the difference so other effects on the camera (shake) survive.
            Vector3 pos = Vector3.Lerp(_groundPos, standPos, k);
            Quaternion rot = Quaternion.Slerp(_groundRot, standRot, k);
            _cam.position += pos - _basePos;
            _cam.rotation = rot * Quaternion.Inverse(_baseRot) * _cam.rotation;
            _basePos = pos; _baseRot = rot;
        }
    }
}
