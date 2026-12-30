// PLATFORM — primitive shapes without colliders.
//
// GameObject.CreatePrimitive also adds a collider. Nothing in this game uses
// physics, so the WebGL build (engine code stripping) leaves the collider
// classes out and every CreatePrimitive call logged "Can't add component
// because class 'SphereCollider' doesn't exist!" — about 200 per start-up.
// These take the same built-in meshes and add only what is drawn.

using System.Collections.Generic;
using UnityEngine;

namespace BJJSimulator.Platform
{
    public static class BJJPrimitive
    {
        static readonly Dictionary<PrimitiveType, Mesh> Meshes = new Dictionary<PrimitiveType, Mesh>();

        public static Mesh MeshOf(PrimitiveType type)
        {
            Mesh m;
            if (Meshes.TryGetValue(type, out m) && m != null) return m;
            // The meshes CreatePrimitive uses. "Sphere.fbx" / "Cylinder.fbx" / "Capsule.fbx" / "Plane.fbx"
            // also exist, but are older shapes of another size (the sphere is 2 m across).
            bool legacyName = type == PrimitiveType.Cube || type == PrimitiveType.Quad;
            m = Resources.GetBuiltinResource<Mesh>((legacyName ? "" : "New-") + type + ".fbx");
            Meshes[type] = m;
            return m;
        }

        // A mesh filter and a mesh renderer; the caller sets the material.
        public static GameObject Create(PrimitiveType type)
        {
            var go = new GameObject(type.ToString());
            go.AddComponent<MeshFilter>().sharedMesh = MeshOf(type);
            go.AddComponent<MeshRenderer>();
            return go;
        }
    }
}
