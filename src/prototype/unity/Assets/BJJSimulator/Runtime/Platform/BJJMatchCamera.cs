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
        bool _flip;
        Light[] _lights;
        Quaternion[] _lightRot;
        float _gapExtra;

        void Start()
        {
            _mgr = GetComponent<BJJGameManager>();
            if (Camera.main == null) return;
            _cam = Camera.main.transform;
            _groundPos = _basePos = _cam.position;
            _groundRot = _baseRot = _cam.rotation;
            // The lights turn with the camera so the athletes stay lit from its side.
            _lights = FindObjectsByType<Light>(FindObjectsSortMode.None);
            _lightRot = new Quaternion[_lights.Length];
            for (int i = 0; i < _lights.Length; i++) _lightRot[i] = _lights[i].transform.rotation;
        }

        void LateUpdate()
        {
            if (_cam == null) return;
            bool wide = _mgr.Standing && _mgr.Lifecycle.CurrentPhase != LifecyclePhase.Prompt;
            float target = wide ? 1f : 0f;
            float next = Mathf.MoveTowards(_blend, target, Time.deltaTime * 1.8f);
            // The models trade rig bodies: turn half way round the rig with them,
            // so each athlete stays where they were on the mat and on screen.
            bool flip = _mgr.CameraFlipped;
            // Standing apart needs a wider frame than the tie-up.
            float gapExtra = wide ? Mathf.Max(0f, _mgr.StandGap - 0.72f) * 0.9f : 0f;
            gapExtra = Mathf.Lerp(_gapExtra, gapExtra, 1f - Mathf.Exp(-6f * Time.deltaTime));
            if (Mathf.Approximately(next, _blend) && (_blend == 0f || _blend == 1f) && flip == _flip
                && Mathf.Abs(gapExtra - _gapExtra) < 1e-4f) return;
            if (flip != _flip)
                for (int i = 0; i < _lights.Length; i++)
                    if (_lights[i] != null && _lights[i].type == LightType.Directional)
                        _lights[i].transform.rotation = (flip ? Quaternion.Euler(0f, 180f, 0f) : Quaternion.identity) * _lightRot[i];
            _blend = next; _flip = flip; _gapExtra = gapExtra;
            float k = Mathf.SmoothStep(0f, 1f, _blend);

            Vector3 back = -(_groundRot * Vector3.forward); back.y = 0f; back.Normalize();
            Vector3 standPos = _groundPos + back * (StandBack + _gapExtra) + Vector3.up * StandUp;
            Vector3 lookAt = _groundPos + (_groundRot * Vector3.forward) * 2.4f; lookAt.y = StandLookY;
            Quaternion standRot = Quaternion.LookRotation(lookAt - standPos, Vector3.up);

            // Move by the difference so other effects on the camera (shake) survive.
            Vector3 pos = Vector3.Lerp(_groundPos, standPos, k);
            Quaternion rot = Quaternion.Slerp(_groundRot, standRot, k);
            if (_flip)
            {
                Quaternion half = Quaternion.Euler(0f, 180f, 0f);
                pos = half * pos; rot = half * rot;
            }
            _cam.position += pos - _basePos;
            _cam.rotation = rot * Quaternion.Inverse(_baseRot) * _cam.rotation;
            _basePos = pos; _baseRot = rot;
        }
    }
}
