using System;
using System.Collections.Generic;
using UnityEngine;

namespace VirtueCore.Shared
{
    // A floating origin, so a scene far from (0, 0, 0) renders steadily.
    //
    // Unity works in 32-bit floats. Near x = 8,400 m (CMS and the LHC
    // tour's opening miniature sit there; the tour model keeps every
    // detector at its real place around the ring) a float only resolves
    // steps of ~1 mm, and every vertex is placed relative to the camera
    // after rounding to that grid. A 10 cm miniature seen from 0.5 m then
    // snaps by a pixel or two from frame to frame as the camera moves,
    // which shows most on thin outline lines.
    //
    // So positions are kept in two frames:
    //   * world (data) space: the coordinates of the model, event and tour
    //     files, as before, and
    //   * render space = world - Offset: where Unity objects actually are.
    // Offset is (0, 0, 0) until a tour moves it next to the scene being
    // shown (RecenterNear), and is put back to zero when the tour ends.
    //
    // What follows it:
    //   * Roots (Register / CreateRoot): the model, event and grid roots.
    //     Their children keep data-space local positions; the root sits at
    //     its data position - Offset.
    //   * Rig transforms (AddRig): the player and camera, which live in
    //     render space; a recenter moves them by the same step, so the view
    //     doesn't change.
    //   * Shifted: for anything else held in render space (a camera focus
    //     point); subtract the delta it passes.
    // Any data-space position given to a render-space object goes through
    // ToRender, and render-space positions read back go through ToWorld.
    public static class WorldOrigin
    {
        // Beyond this distance (m) from the current origin, a tour scene
        // recenters on its focus. Within it a float resolves ~0.01 mm.
        public const float RecenterDistance = 100f;

        public static Vector3 Offset { get; private set; } = Vector3.zero;

        // Called after a recenter with the step (new Offset - old Offset).
        public static event Action<Vector3> Shifted;

        private static readonly Dictionary<Transform, Vector3> roots = new Dictionary<Transform, Vector3>();
        private static readonly List<Transform> rig = new List<Transform>();

        // Fresh state each play session (the editor may skip the domain
        // reload that would otherwise clear these statics).
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Offset = Vector3.zero;
            Shifted = null;
            roots.Clear();
            rig.Clear();
        }

        public static Vector3 ToRender(Vector3 world) => world - Offset;
        public static Vector3 ToWorld(Vector3 render) => render + Offset;

        // Keeps root at worldPosition (data space) through every recenter.
        // Its rotation and scale are left alone.
        public static void Register(Transform root, Vector3 worldPosition)
        {
            if (root == null) return;
            roots[root] = worldPosition;
            root.position = worldPosition - Offset;
        }

        public static void Unregister(Transform root)
        {
            if (root != null) roots.Remove(root);
        }

        // A new empty root at the data-space origin.
        public static Transform CreateRoot(string name)
        {
            Transform t = new GameObject(name).transform;
            Register(t, Vector3.zero);
            return t;
        }

        // A transform that lives in render space and moves with each
        // recenter (once, even if it is also a child of another one).
        public static void AddRig(Transform t)
        {
            if (t != null && !rig.Contains(t)) rig.Add(t);
        }

        // Re-parents a freshly made root-level object under root, keeping
        // the data-space place it was built at; world-space LineRenderers
        // in it are switched to local space so they move with the root.
        public static void Adopt(GameObject go, Transform root)
        {
            if (go == null || root == null || go.transform.parent != null) return;
            foreach (LineRenderer lr in go.GetComponentsInChildren<LineRenderer>(true))
            {
                if (!lr.useWorldSpace) continue;
                Transform lt = lr.transform;
                int n = lr.positionCount;
                for (int i = 0; i < n; i++)
                    lr.SetPosition(i, lt.InverseTransformPoint(lr.GetPosition(i)));
                lr.useWorldSpace = false;
            }
            go.transform.SetParent(root, false);
        }

        // Recenters on worldPoint if it is farther than RecenterDistance from
        // the current origin. Returns whether it did.
        public static bool RecenterNear(Vector3 worldPoint)
        {
            if ((worldPoint - Offset).magnitude <= RecenterDistance) return false;
            Recenter(worldPoint);
            return true;
        }

        public static void Recenter(Vector3 newOffset)
        {
            Vector3 delta = newOffset - Offset;
            if (delta == Vector3.zero) return;
            Offset = newOffset;

            var dead = new List<Transform>();
            foreach (KeyValuePair<Transform, Vector3> kv in roots)
            {
                if (kv.Key == null) dead.Add(kv.Key);
                else kv.Key.position = kv.Value - Offset;
            }
            foreach (Transform t in dead) roots.Remove(t);

            rig.RemoveAll(t => t == null);
            foreach (Transform t in rig)
            {
                if (HasRigAncestor(t)) continue;   // moves with its parent
                // A CharacterController would put its object back where
                // physics last had it.
                CharacterController cc = t.GetComponent<CharacterController>();
                bool ccOn = cc != null && cc.enabled;
                if (ccOn) cc.enabled = false;
                t.position -= delta;
                if (ccOn) cc.enabled = true;
            }

            Shifted?.Invoke(delta);
            Physics.SyncTransforms();
        }

        private static bool HasRigAncestor(Transform t)
        {
            for (Transform p = t.parent; p != null; p = p.parent)
                if (rig.Contains(p)) return true;
            return false;
        }
    }
}
