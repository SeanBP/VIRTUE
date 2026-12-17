using System.Collections.Generic;
using UnityEngine;
using VirtueCore.Shared;

namespace VirtueCore.Events
{
    // Holds an event file's objects (hits, blocks, clusters, jets, tracks) in
    // small groups, so that replacing the file doesn't freeze the app.
    //
    // Unity takes a destroyed object out of its parent's list of children one
    // at a time, searching the list for it. ePIC Events has 308,000 objects;
    // under a single parent each took ~0.45 ms to remove, and switching to
    // another file froze the app for 41 seconds. Destroying a whole group of
    // 1000 takes under 2 ms, because nothing is searched for.
    //
    // Clear hides what's on screen at once, then destroys the groups over the
    // next frames, a few milliseconds' worth in each.
    public sealed class EventObjectGroups
    {
        private const int GroupSize = 500;

        private sealed class Group
        {
            public Transform transform;
            public int eventIndex;
            public int count;
        }

        // Follows the floating origin: the objects keep their data-space
        // places under it (see WorldOrigin).
        private Transform root;
        private readonly List<Group> groups = new List<Group>();

        // Takes over an event's newly made objects.
        public void Take(int eventIndex, params IReadOnlyList<GameObject>[] sets)
        {
            if (root == null) root = WorldOrigin.CreateRoot("Event Objects");
            Group group = null;
            foreach (IReadOnlyList<GameObject> set in sets)
            {
                if (set == null) continue;
                for (int k = 0; k < set.Count; k++)
                {
                    if (set[k] == null) continue;
                    if (group == null || group.count >= GroupSize)
                    {
                        group = new Group { transform = new GameObject("Event Group").transform, eventIndex = eventIndex };
                        group.transform.SetParent(root, false);
                        groups.Add(group);
                    }
                    WorldOrigin.Adopt(set[k], group.transform);
                    group.count++;
                }
            }
        }

        // Discards every group. The events that may be showing are hidden now.
        public void Clear(int showing, int alsoShowing = -1)
        {
            foreach (Group group in groups)
            {
                if (group.transform == null) continue;
                if (group.eventIndex == showing || group.eventIndex == alsoShowing)
                    group.transform.gameObject.SetActive(false);
                Discarder.Add(group.transform.gameObject);
            }
            groups.Clear();
        }

        // Destroys discarded groups a slice at a time, then frees their
        // materials and meshes. On its own object, so nothing that stops the
        // loader's coroutines can leave the old event behind.
        private sealed class Discarder : MonoBehaviour
        {
            private const double BudgetMs = 5.0;

            private static Discarder instance;
            private readonly Queue<GameObject> queue = new Queue<GameObject>();

            public static void Add(GameObject group)
            {
                if (instance == null)
                {
                    instance = new GameObject("Event Discarder").AddComponent<Discarder>();
                    DontDestroyOnLoad(instance.gameObject);
                }
                instance.queue.Enqueue(group);
                instance.enabled = true;
                AssetCleanup.Hold = true;
            }

            private void OnDestroy() => AssetCleanup.Hold = false;

            private void Update()
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (queue.Count > 0 && clock.Elapsed.TotalMilliseconds < BudgetMs)
                {
                    GameObject group = queue.Dequeue();
                    // Immediate, so that the time it takes counts here rather
                    // than all at once at the end of the frame.
                    if (group != null) DestroyImmediate(group);
                }
                if (queue.Count > 0) return;
                AssetCleanup.Hold = false;
                AssetCleanup.UnloadUnusedSoon(this);
                enabled = false;
            }
        }
    }
}
