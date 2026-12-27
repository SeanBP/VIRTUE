using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using VirtueCore.Events;
using VirtueCore.Shared;

namespace VirtueCore.Models
{
    // A scene file's still objects inside its events (SceneFormat: anything
    // that doesn't depend on time is a model object), built as model parts:
    // those in every event (EventDataWrapper.model) while the file is
    // loaded, and the selected event's own (EventData.model) while it is the
    // selected one -- not while it plays, so they stay after Clear Event.
    // The model menu acts on them as on the model: Hide Model, Wireframe,
    // Expand, name tags, and the cut (its plane is the model's, drawn by
    // the same shaders). They aren't tagged "Detector", so the editions'
    // model code (which finds its parts by that tag) leaves them alone.
    //
    // The event loader calls Use when a file is loaded (null when it's
    // gone) and Select with the selected event every frame; the model
    // code calls SetHidden, SetWire and Expand.
    public sealed class EventModel : MonoBehaviour
    {
        private sealed class Built
        {
            public GameObject root;
            public readonly List<GameObject> parts = new List<GameObject>();
            public readonly List<Vector3> places = new List<Vector3>();
            public readonly List<GameObject> lines = new List<GameObject>();
            public readonly List<GameObject> tags = new List<GameObject>();
            public readonly List<GameObject> pivots = new List<GameObject>();
        }

        private static EventModel instance;
        private static EventDataWrapper file;
        private static float fileScale = 1f;
        private static int selected = -1;
        private static object builtOwn;      // the ComponentListWrapper `own` was built from
        private static Built common, own;
        private static bool hidden, wire, tagsShown;
        private static float expand = 1f;
        private const float LineThickness = 0.01f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            instance = null; file = null; selected = -1; builtOwn = null;
            common = own = null; hidden = wire = tagsShown = false; expand = 1f;
        }

        // Whether any part is shown (or hidden by Hide Model).
        public static bool Any => (common != null && common.parts.Count > 0) || (own != null && own.parts.Count > 0);
        public static bool Hidden => hidden;

        // The loaded event file (null: none), and its scale (metres per
        // file unit, times the header's scale).
        public static void Use(EventDataWrapper loaded, float scale)
        {
            if (ReferenceEquals(loaded, file) && Mathf.Approximately(scale, fileScale)) return;
            bool had = Any;
            Drop(ref common);
            Drop(ref own);
            // (a file replaced: the meshes and materials freed too; not
            // between events, which tours switch)
            if (had && instance != null) AssetCleanup.UnloadUnusedSoon(instance);
            builtOwn = null;
            selected = -1;
            file = loaded;
            fileScale = scale;
            if (file?.model != null) common = Build(file.model, "Event model (every event)");
        }

        // The selected event (its own parts shown, the last one's gone).
        public static void Select(int index)
        {
            if (file == null) return;
            selected = index;
            object want = file.events != null && index >= 0 && index < file.events.Count ? file.events[index]?.model : null;
            if (ReferenceEquals(want, builtOwn)) return;
            Drop(ref own);
            builtOwn = want;
            if (want != null) own = Build((ComponentListWrapper)want, "Event model (event " + index + ")");
        }

        public static void SetHidden(bool hide)
        {
            hidden = hide;
            foreach (Built b in Both()) b.root.SetActive(!hide);
        }

        public static void SetWire(bool on)
        {
            wire = on;
            foreach (Built b in Both()) foreach (GameObject l in b.lines) if (l != null) l.SetActive(on);
        }

        // The Expand slider's value (1: as built).
        public static void Expand(float factor)
        {
            expand = factor;
            foreach (Built b in Both()) Place(b);
        }

        private static IEnumerable<Built> Both()
        {
            if (common != null && common.root != null) yield return common;
            if (own != null && own.root != null) yield return own;
        }

        private static void Place(Built b)
        {
            for (int i = 0; i < b.parts.Count; i++)
            {
                if (b.parts[i] == null) continue;
                b.parts[i].transform.localPosition = b.places[i] * expand;
                ModelGeometry.SpreadGlowField(b.parts[i], expand);
            }
        }

        private static Built Build(ComponentListWrapper model, string name)
        {
            if (model?.components == null || model.components.Length == 0) return null;
            if (instance == null)
            {
                var go = new GameObject("Event Model") { hideFlags = HideFlags.HideInHierarchy };
                instance = go.AddComponent<EventModel>();
            }
            var sorted = model.components.OrderBy(c => c.index == -1 && !c.draw_order_given ? int.MaxValue : c.index).ToList();
            ComponentsBuildResult r = ModelGeometry.BuildComponents(sorted, fileScale, LineThickness, false);
            if (r.Warnings.Count > 0) Debug.LogWarning(name + ": " + string.Join("\n", r.Warnings));
            var b = new Built { root = new GameObject(name) };
            foreach (GameObject part in r.DetectorParts)
            {
                if (part == null) continue;
                part.transform.SetParent(b.root.transform, true);
                foreach (Transform t in part.GetComponentsInChildren<Transform>(true))
                    if (t.CompareTag("Detector")) t.gameObject.tag = "Untagged";
                b.parts.Add(part);
                b.places.Add(part.transform.localPosition);
            }
            b.lines.AddRange(r.LineObjects);
            b.tags.AddRange(r.NameTagObjects);
            b.pivots.AddRange(r.Pivots);
            WorldOrigin.Register(b.root.transform, Vector3.zero);
            foreach (GameObject l in b.lines) if (l != null) l.SetActive(wire);
            tagsShown = NameTagLabel.Visible;
            foreach (GameObject t in b.tags) if (t != null) t.SetActive(tagsShown);
            if (expand != 1f) Place(b);
            b.root.SetActive(!hidden);
            return b;
        }

        private static void Drop(ref Built b)
        {
            if (b == null) return;
            if (b.root != null)
            {
                WorldOrigin.Unregister(b.root.transform);
                Destroy(b.root);
            }
            foreach (GameObject t in b.tags) if (t != null) Destroy(t);
            b = null;
        }

        private void LateUpdate()
        {
            if (tagsShown != NameTagLabel.Visible)
            {
                tagsShown = NameTagLabel.Visible;
                foreach (Built b in Both()) foreach (GameObject t in b.tags) if (t != null) t.SetActive(tagsShown);
            }
            if (!tagsShown || Camera.main == null) return;
            Quaternion facing = Camera.main.transform.rotation;
            foreach (Built b in Both()) foreach (GameObject p in b.pivots) if (p != null) p.transform.rotation = facing;
        }
    }
}
