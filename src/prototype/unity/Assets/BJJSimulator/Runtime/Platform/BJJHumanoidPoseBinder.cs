// PLATFORM — poses Humanoid models from the BJJPoseRig skeleton.
//
// The rig computes where every joint is (BJJPose, ported from the web
// prototype). This binder puts a Humanoid avatar's bones on those joints:
//
//   bone.rotation = rig bone frame · (the bone's rotation in the rig's zero
//                   pose: standing, facing +z, arms hanging down)
//   bone.position = the rig joint
//
// Placing the bones (not only rotating them) stretches the model to the rig's
// proportions, so every contact the pose was solved for — a knee on the mat, a
// hand on a collar — lands exactly, whatever the model's own limb lengths are.
// A model built to the rig's proportions would not stretch at all.
//
// Runs after BJJPoseRig (LateUpdate order) and after the Animator, whose output
// it replaces. In edit mode call Apply() after posing the rig.

using System.Collections.Generic;
using UnityEngine;

namespace BJJSimulator.Platform
{
    [DefaultExecutionOrder(200)]
    public class BJJHumanoidPoseBinder : MonoBehaviour
    {
        public BJJPoseRig Rig;
        public Animator Bottom;
        public Animator Top;
        // Show the models in place of the rig's BlockMan primitives.
        public bool HideBlockman = true;
        // Match mode: the athletes trade places (takedown, sweep), so the white
        // avatar follows the rig's top body and the blue one its bottom body.
        public bool Swap;

        // Spine layout up the rig's torso frame (m above the rig's torso joint,
        // which sits at the waist). Shoulders and neck come from the rig.
        const float ChestUp = 0.16f, UpperChestUp = 0.30f, ClavicleUp = 0.40f, ClavicleOut = 0.07f;
        // The rig's neck pivot is the base of the skull; the neck bone starts
        // just above the shoulder line.
        const float NeckUp = 0.47f;

        sealed class Body
        {
            public Animator Animator;
            public Transform[] Bones = new Transform[(int)HumanBodyBones.LastBone];
            public Quaternion[] Zero = new Quaternion[(int)HumanBodyBones.LastBone]; // rotation in the rig's zero pose
            public readonly List<Transform> Saved = new List<Transform>();
            public readonly List<Vector3> SavedPos = new List<Vector3>();
            public readonly List<Quaternion> SavedRot = new List<Quaternion>();
            public SkinnedMeshRenderer[] Skins = new SkinnedMeshRenderer[0];
        }

        Body _bottom, _top;

        // Unset references resolve by convention: the rig on this GameObject
        // and the scene's Avatar_Bottom / Avatar_Top.
        void Start()
        {
            if (Rig == null) Rig = GetComponent<BJJPoseRig>();
            if (Bottom == null) Bottom = FindAvatar("Avatar_Bottom");
            if (Top == null) Top = FindAvatar("Avatar_Top");
            if (HideBlockman && Rig != null && Bottom != null && Top != null) Rig.SetBlockmanVisible(false);
        }

        public static Animator FindAvatar(string name)
        {
            GameObject go = GameObject.Find(name);
            Animator a = go != null ? go.GetComponent<Animator>() : null;
            return a != null && a.isHuman ? a : null;
        }

        void LateUpdate()
        {
            if (Rig != null && Rig.HasRender) Apply();
        }

        public void Apply()
        {
            if (Rig == null || !Rig.HasRender) return;
            if (Bottom != null) { if (_bottom == null || _bottom.Animator != Bottom) _bottom = Build(Bottom); Pose(_bottom, Swap ? Rig.TopRender : Rig.BottomRender); }
            if (Top != null)    { if (_top == null    || _top.Animator != Top)       _top = Build(Top);       Pose(_top, Swap ? Rig.BottomRender : Rig.TopRender); }
        }

        // Put the models back in their T-pose.
        public void Restore()
        {
            foreach (Body b in new[] { _bottom, _top })
            {
                if (b == null) continue;
                for (int i = 0; i < b.Saved.Count; i++)
                    if (b.Saved[i] != null) b.Saved[i].SetLocalPositionAndRotation(b.SavedPos[i], b.SavedRot[i]);
                foreach (SkinnedMeshRenderer s in b.Skins)
                    if (s != null) s.forceMatrixRecalculationPerRender = false;
            }
            _bottom = _top = null;
        }

        void OnDestroy() { Restore(); }

        // ---- Setup --------------------------------------------------------------

        static Body Build(Animator animator)
        {
            var body = new Body { Animator = animator };
            // Edit mode does not re-skin a mesh whose bones were moved by script:
            // without this the model keeps showing the previous pose.
            if (!Application.isPlaying)
            {
                body.Skins = animator.GetComponentsInChildren<SkinnedMeshRenderer>();
                foreach (SkinnedMeshRenderer s in body.Skins) s.forceMatrixRecalculationPerRender = true;
            }
            if (!animator.isHuman) { Debug.LogWarning("BJJHumanoidPoseBinder: " + animator.name + " is not a Humanoid avatar"); return body; }

            // The avatar stores the model's T-pose; the scene pose can be anything.
            var tpose = new Dictionary<string, Quaternion>();
            var tposePos = new Dictionary<string, Vector3>();
            foreach (SkeletonBone sb in animator.avatar.humanDescription.skeleton) { tpose[sb.name] = sb.rotation; tposePos[sb.name] = sb.position; }

            Quaternion armL = Quaternion.Euler(0f, 0f, 90f);   // T-pose arm (−x) → hanging (−y)
            Quaternion armR = Quaternion.Euler(0f, 0f, -90f);  // T-pose arm (+x) → hanging (−y)
            for (int i = 0; i < body.Bones.Length; i++)
            {
                Transform t = animator.GetBoneTransform((HumanBodyBones)i);
                body.Bones[i] = t;
                if (t == null) continue;
                Quaternion rel = Quaternion.identity; // T-pose rotation relative to the model root
                for (Transform w = t; w != null && w != animator.transform; w = w.parent)
                    rel = (tpose.TryGetValue(w.name, out Quaternion q) ? q : w.localRotation) * rel;
                var bone = (HumanBodyBones)i;
                bool left  = bone == HumanBodyBones.LeftUpperArm  || bone == HumanBodyBones.LeftLowerArm  || bone == HumanBodyBones.LeftHand
                          || (bone >= HumanBodyBones.LeftThumbProximal && bone <= HumanBodyBones.LeftLittleDistal);
                bool right = bone == HumanBodyBones.RightUpperArm || bone == HumanBodyBones.RightLowerArm || bone == HumanBodyBones.RightHand
                          || (bone >= HumanBodyBones.RightThumbProximal && bone <= HumanBodyBones.RightLittleDistal);
                body.Zero[i] = left ? armL * rel : right ? armR * rel : rel;

                // Restore goes back to the avatar's own T-pose, not to whatever
                // the bone held just now: after a script reload "just now" is
                // the pose this binder left behind.
                body.Saved.Add(t);
                body.SavedPos.Add(tposePos.TryGetValue(t.name, out Vector3 tp) ? tp : t.localPosition);
                body.SavedRot.Add(tpose.TryGetValue(t.name, out Quaternion tr) ? tr : t.localRotation);
            }
            return body;
        }

        // ---- Posing -------------------------------------------------------------

        static Quaternion Q(Matrix3 m) =>
            Quaternion.LookRotation(new Vector3(m.M2, m.M5, m.M8), new Vector3(m.M1, m.M4, m.M7));

        // A script reload during Play mode keeps HasRender but drops the pose
        // itself; an all-zero frame must not be applied.
        static bool Valid(BJJPoseRig.RenderPose rp) =>
            rp.PelvisRot.M0 != 0f || rp.PelvisRot.M1 != 0f || rp.PelvisRot.M2 != 0f;

        static void Set(Body b, HumanBodyBones bone, Vector3 pos, Quaternion frame)
        {
            Transform t = b.Bones[(int)bone];
            if (t != null) t.SetPositionAndRotation(pos, frame * b.Zero[(int)bone]);
        }

        // Forearm, hand and fingers. The rig's hand frame is the forearm frame
        // with the palm on +z (its fingers curl that way); the model's zero pose
        // has the palms facing the thighs, so the hand is turned a quarter about
        // the forearm, half of it taken up by the forearm itself.
        //
        // A hand resting on the mat lies flat: the rig only knows the forearm,
        // which would drive the fingers straight into the floor.
        const float MatFlatBelow = 0.05f, MatFlatAbove = 0.13f, RelaxedGrip = 0.18f;

        static void Arm(Body b, bool left, Vector3 elbow, Vector3 wrist, Quaternion forearm, float grip)
        {
            float quarter = left ? -90f : 90f;
            Set(b, left ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm, elbow,
                forearm * Quaternion.AngleAxis(quarter * 0.5f, Vector3.up));

            Quaternion hand = forearm;
            float flat = 0f;
            Vector3 palm = forearm * Vector3.forward;
            if (grip < 0.5f && palm.y < 0.3f)
            {
                flat = Mathf.SmoothStep(1f, 0f, Mathf.InverseLerp(MatFlatBelow, MatFlatAbove, wrist.y));
                if (flat > 0f)
                {
                    // Fingers run on along the forearm where it lies along the
                    // mat, and fold back over the wrist where it stands on it.
                    Vector3 along = forearm * Vector3.down; along.y = 0f;
                    Vector3 back = forearm * Vector3.back; back.y = 0f;
                    Vector3 f = along + back * (1f - along.magnitude);
                    if (f.sqrMagnitude > 1e-6f)
                        hand = Quaternion.Slerp(forearm, Quaternion.LookRotation(Vector3.down, -f.normalized), flat);
                    else flat = 0f;
                }
            }
            Quaternion twist = Quaternion.AngleAxis(quarter, Vector3.up);
            Set(b, left ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand, wrist, hand * twist);

            float g = Mathf.Lerp(Mathf.Max(grip, RelaxedGrip), 0.05f, flat);
            int first = (int)(left ? HumanBodyBones.LeftIndexProximal : HumanBodyBones.RightIndexProximal);
            for (int f = 0; f < 4; f++)
            {
                float curl = 0f;
                for (int j = 0; j < 3; j++)
                {
                    curl += BJJPose.FingerCurl(g, j) * Mathf.Rad2Deg;
                    int i = first + f * 3 + j;
                    Transform t = b.Bones[i];
                    if (t != null) t.rotation = hand * Quaternion.AngleAxis(-curl, Vector3.right) * twist * b.Zero[i];
                }
            }
        }

        // Parents before children: a child's world placement must be written
        // after its parent's.
        static void Pose(Body b, BJJPoseRig.RenderPose rp)
        {
            if (b.Bones[(int)HumanBodyBones.Hips] == null || !Valid(rp)) return;
            Quaternion pelvis = Q(rp.PelvisRot), torso = Q(rp.TorsoRot), head = Q(rp.HeadRot);
            Vector3 Up(float y, float x = 0f) => rp.Chest + rp.TorsoRot.MulV(new Vector3(x, y, 0f));

            Set(b, HumanBodyBones.Hips, rp.Pelvis, pelvis);
            Set(b, HumanBodyBones.Spine, rp.Chest, torso);
            Set(b, HumanBodyBones.Chest, Up(ChestUp), torso);
            Set(b, HumanBodyBones.UpperChest, Up(UpperChestUp), torso);
            Set(b, HumanBodyBones.Neck, Up(NeckUp), torso);
            Set(b, HumanBodyBones.Head, rp.NeckPivot, head);

            Set(b, HumanBodyBones.LeftShoulder, Up(ClavicleUp, -ClavicleOut), torso);
            Set(b, HumanBodyBones.LeftUpperArm, rp.ShoulderL, Q(rp.ArmRotL));
            Arm(b, true, rp.ElbowL, rp.HandL, Q(rp.HandRotL), rp.GripL);
            Set(b, HumanBodyBones.RightShoulder, Up(ClavicleUp, ClavicleOut), torso);
            Set(b, HumanBodyBones.RightUpperArm, rp.ShoulderR, Q(rp.ArmRotR));
            Arm(b, false, rp.ElbowR, rp.HandR, Q(rp.HandRotR), rp.GripR);

            Set(b, HumanBodyBones.LeftUpperLeg, rp.HipL, Q(rp.LegRotL));
            Set(b, HumanBodyBones.LeftLowerLeg, rp.KneeL, Q(rp.ShinRotL));
            Set(b, HumanBodyBones.LeftFoot, rp.AnkleL, Q(rp.FootRotL));
            Set(b, HumanBodyBones.RightUpperLeg, rp.HipR, Q(rp.LegRotR));
            Set(b, HumanBodyBones.RightLowerLeg, rp.KneeR, Q(rp.ShinRotR));
            Set(b, HumanBodyBones.RightFoot, rp.AnkleR, Q(rp.FootRotR));
        }
    }
}
