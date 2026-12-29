using System.Collections.Generic;
using UnityEngine;

namespace VirtueCore.Events
{
    // Moving platforms: while a platformer level is played (the edition turns
    // it on, PlatformerSetup), every solid animated object that is showing is
    // solid, so the player can stand on it, and is carried as it moves
    // (PlayerController). Each object registered when built (EventGeometry)
    // gets its collider -- its own mesh, on a kinematic body, as it moves --
    // the first time it is needed; a hidden object's collider is off. Shapes
    // whose corners or profile change keep the collider of their first shape;
    // a change of place, turn or size is followed.
    public static class EventColliders
    {
        private static readonly List<Renderer> objects = new List<Renderer>();
        private static readonly Dictionary<Renderer, MeshCollider> colliders = new Dictionary<Renderer, MeshCollider>();
        private static bool on;
        private static Runner runner;

        public static bool On => on;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            objects.Clear();
            colliders.Clear();
            on = false;
            runner = null;
            pruneAt = 1024;
        }

        // A solid animated object (its mesh renderer), built.
        public static void Register(Renderer r)
        {
            if (r == null) return;
            // (objects of files since closed dropped now and then: in an
            // edition without the platformer, Sync never runs)
            if (objects.Count >= pruneAt)
            {
                objects.RemoveAll(x => x == null);
                foreach (Renderer gone in new List<Renderer>(colliders.Keys)) if (gone == null) colliders.Remove(gone);
                pruneAt = System.Math.Max(1024, objects.Count * 2);
            }
            objects.Add(r);
        }

        private static int pruneAt = 1024;

        public static void Set(bool solid)
        {
            if (solid == on) return;
            on = solid;
            if (on && runner == null)
            {
                runner = new GameObject("Event Colliders").AddComponent<Runner>();
                Object.DontDestroyOnLoad(runner.gameObject);
            }
            if (!on) Sync();
        }

        // Each collider on while its object shows (and solidity is on).
        private static void Sync()
        {
            int kept = 0;
            for (int i = 0; i < objects.Count; i++)
            {
                Renderer r = objects[i];
                if (r == null) { if ((object)r != null) colliders.Remove(r); continue; }
                objects[kept++] = r;
                bool want = on && r.enabled && r.gameObject.activeInHierarchy;
                colliders.TryGetValue(r, out MeshCollider c);
                if (want && c == null)
                {
                    Mesh mesh = r.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null;
                    if (mesh == null) continue;
                    if (!r.TryGetComponent(out Rigidbody body))
                    {
                        body = r.gameObject.AddComponent<Rigidbody>();
                        body.isKinematic = true;
                        body.useGravity = false;
                    }
                    c = r.gameObject.AddComponent<MeshCollider>();
                    c.sharedMesh = mesh;
                    colliders[r] = c;
                }
                if (c != null && c.enabled != want) c.enabled = want;
            }
            objects.RemoveRange(kept, objects.Count - kept);
        }

        private sealed class Runner : MonoBehaviour
        {
            private void LateUpdate()
            {
                if (on) Sync();
            }
        }
    }
}
