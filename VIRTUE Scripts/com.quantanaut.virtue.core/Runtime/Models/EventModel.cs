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
            // per part: what a tour stop names it by (EventLabels.ShowsPart)
            public readonly List<string> names = new List<string>();
            public readonly List<string[]> tagsOf = new List<string[]>();
            public readonly List<Components> sources = new List<Components>();
            // per line: the part it outlines (-1: none found)
            public readonly List<int> lineOwner = new List<int>();
            // (from here on in lines: edges the file asks for, Components.wire 1)
            public int wireFrom = int.MaxValue;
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
            common = own = null; hidden = wire = tagsShown = noEvent = false; expand = 1f; eventScales = null;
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
            float s = eventScales != null && index < eventScales.Length && eventScales[index] > 0f ? eventScales[index] : fileScale;
            if (want != null) own = Build((ComponentListWrapper)want, "Event model (event " + index + ")", s);
            if (want != null) VirtueCore.Shared.LoadingBar.Mark("event " + index + " still objects built");
        }

        // Each event's own scale (metres per its length unit, times its
        // scale), for events in units of their own; 0 or missing: the file's.
        private static float[] eventScales;
        public static void UseEventScales(float[] perEvent) => eventScales = perEvent;

        public static void SetHidden(bool hide)
        {
            hidden = hide;
            foreach (Built b in Both()) b.root.SetActive(!hide && !noEvent);
        }

        // A tour stop with no event: no event objects, these included (they
        // go with their event); false again at a stop with one, or after the tour.
        private static bool noEvent;
        public static void SetNoEvent(bool on)
        {
            noEvent = on;
            foreach (Built b in Both()) b.root.SetActive(!hidden && !noEvent);
        }

        public static void SetWire(bool on)
        {
            wire = on;
            foreach (Built b in Both()) ApplyLines(b);
        }

        // A tour stop started or ended (EventLabels.SetStop): its
        // objects.show / objects.outline pick parts by tag and name.
        public static void StopChanged()
        {
            foreach (Built b in Both()) ApplyStop(b);
        }

        private static void ApplyStop(Built b)
        {
            for (int i = 0; i < b.parts.Count; i++)
                if (b.parts[i] != null) b.parts[i].SetActive(Shows(b, i));
            ApplyLines(b);
            // (a tour: the tags of the parts the stop lists in objects.name_tags)
            foreach (GameObject t in b.tags)
            {
                if (t == null || !t.TryGetComponent(out ModelNameTag tag)) continue;
                Components s = tag.Source;
                string[] tagsOf = s?.tags != null && s.tags.Length > 0 ? s.tags : !string.IsNullOrEmpty(s?.group) ? new[] { s.group } : null;
                tag.TourOn = s != null && EventLabels.TagsPart(s.name, tagsOf, s.event_include, s.referenced, s.ref_tags, s.label_tags);
                tag.TourForced = s != null && EventLabels.ForcedPart(s.name, tagsOf, s.event_include, s.referenced, s.ref_tags, s.label_tags);
            }
        }

        private static bool Shows(Built b, int i)
        {
            Components s = b.sources[i];
            return s == null ? EventLabels.ShowsPart(b.names[i], b.tagsOf[i])
                             : EventLabels.ShowsPart(b.names[i], b.tagsOf[i], s.event_include, s.referenced, s.ref_tags);
        }

        private static bool Outlines(Built b, int i)
        {
            Components s = b.sources[i];
            return s == null ? EventLabels.OutlinesPart(b.names[i], b.tagsOf[i])
                             : EventLabels.OutlinesPart(b.names[i], b.tagsOf[i], s.event_include, s.referenced, s.ref_tags);
        }

        private static void ApplyLines(Built b)
        {
            for (int k = 0; k < b.lines.Count; k++)
            {
                GameObject l = b.lines[k];
                if (l == null) continue;
                int p = b.lineOwner[k];
                bool shown = p < 0 || Shows(b, p);
                bool outlined = p >= 0 && Outlines(b, p);
                // (edges the file asks for: on, or where a scene's "show"
                // picks -- its outline list -- the ones it picks)
                if (k >= b.wireFrom) l.SetActive(shown && (outlined || !EventLabels.AnyOutline));
                else l.SetActive(shown && (wire || outlined));
            }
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

        private static Built Build(ComponentListWrapper model, string name) => Build(model, name, fileScale);

        private static Built Build(ComponentListWrapper model, string name, float buildScale)
        {
            if (model?.components == null || model.components.Length == 0) return null;
            if (instance == null)
            {
                var go = new GameObject("Event Model") { hideFlags = HideFlags.HideInHierarchy };
                instance = go.AddComponent<EventModel>();
            }
            var sorted = model.components.OrderBy(c => c.index == -1 && !c.draw_order_given ? int.MaxValue : c.index).ToList();
            // (a tour: tags only if some scene lists an event's objects for them)
            ModelGeometry.TourTagFilter = NameTagLabel.TourEventTags ? (c => true) : (System.Func<Components, bool>)(c => false);
            ComponentsBuildResult r;
            try { r = ModelGeometry.BuildComponents(sorted, buildScale, LineThickness, false); }
            finally { ModelGeometry.TourTagFilter = null; }
            if (r.Warnings.Count > 0) Debug.LogWarning(name + ": " + string.Join("\n", r.Warnings));
            var b = new Built { root = new GameObject(name) };
            for (int i = 0; i < r.DetectorParts.Count; i++)
            {
                GameObject part = r.DetectorParts[i];
                if (part == null) continue;
                part.transform.SetParent(b.root.transform, true);
                foreach (Transform t in part.GetComponentsInChildren<Transform>(true))
                    if (t.CompareTag("Detector")) t.gameObject.tag = "Untagged";
                b.parts.Add(part);
                b.places.Add(part.transform.localPosition);
                Components src = r.Sources != null && i < r.Sources.Count ? r.Sources[i] : null;
                b.sources.Add(src);
                b.names.Add(src?.name ?? "");
                b.tagsOf.Add(src?.tags != null && src.tags.Length > 0 ? src.tags
                             : !string.IsNullOrEmpty(src?.group) ? new[] { src.group } : null);
            }
            b.lines.AddRange(r.LineObjects);
            b.wireFrom = b.lines.Count;
            b.lines.AddRange(r.WireObjects);
            foreach (GameObject l in b.lines)
            {
                int owner = -1;
                if (l != null)
                    for (int i = 0; i < b.parts.Count && owner < 0; i++)
                        if (b.parts[i] != null && l.transform.IsChildOf(b.parts[i].transform)) owner = i;
                b.lineOwner.Add(owner);
            }
            b.tags.AddRange(r.NameTagObjects);
            b.pivots.AddRange(r.Pivots);
            // (the name tags beside the parts, which follow them: ModelNameTag)
            foreach (GameObject p in r.Pivots) if (p != null) p.transform.SetParent(b.root.transform, true);
            WorldOrigin.Register(b.root.transform, Vector3.zero);
            ApplyStop(b);
            tagsShown = NameTagLabel.Visible;
            foreach (GameObject t in b.tags) if (t != null) t.SetActive(tagsShown);
            if (expand != 1f) Place(b);
            b.root.SetActive(!hidden && !noEvent);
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
