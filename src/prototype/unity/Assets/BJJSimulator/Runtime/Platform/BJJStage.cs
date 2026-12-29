// PLATFORM — where the rig sits on the mat (match_rules_v1 §7).
//
// The pose rig always renders at the scene origin. Moving the athletes over
// the mat is done by moving everything else: the mat, the referee and the
// camera read this transform. Origin / Yaw place the rig frame in mat
// coordinates (metres, centre of the mat = origin, yaw in degrees about +y).

using UnityEngine;

namespace BJJSimulator.Platform
{
    public static class BJJStage
    {
        public static Vector3 Origin;
        public static float Yaw;

        public static void Reset() { Origin = Vector3.zero; Yaw = 0f; }
        public static Vector3 MatToRig(Vector3 p) => Quaternion.Euler(0f, -Yaw, 0f) * (p - Origin);
        public static Vector3 RigToMat(Vector3 p) => Quaternion.Euler(0f, Yaw, 0f) * p + Origin;
        public static Quaternion MatRotationInRig => Quaternion.Euler(0f, -Yaw, 0f);
    }
}
