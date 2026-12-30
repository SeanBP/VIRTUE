using System.Collections.Generic;
using UnityEngine;

namespace VirtueCore.Events
{
    // What a tour stop's objects.show, objects.outline and objects.name_tags
    // say about moving objects (and an event's still ones, EventModel). Each moving object
    // has a label (EventObject.label): where it is and what it goes by --
    //   * the top file's (the selected event's own, the events' defaults',
    //     the top level's): "*", or a tag (never its name: names are for
    //     display only). An event's tags are among each of its objects'
    //     (SceneFormat), so naming them shows the event;
    //   * an include's: "ALIAS/*", or "ALIAS/tag".
    // A top-level object also goes by its place in its file's objects
    // ("12", "ALIAS/12"; static and moving objects counted together, as the
    // model side counts them: EventObject.list_position).
    //
    // Objects with the same label share it (label 0: the event's own with
    // no tags), so a stop works out once per label what shows
    // and what is outlined.
    //
    // Outside tours, and in tours written before 4.0.0, nothing is filtered
    // (SetStop(null)): everything shows, nothing is outlined.
    public static class EventLabels
    {
        private struct Entry
        {
            public bool top;
            public string include;   // "" for none
            public string name;      // "" for none
            public string[] tags;
            public int number;       // a top-level object's place in its file (-1: none)
            public bool referenced;  // an event's the file references from an include
            public string[] refTags; // (its reference's tags)
        }

        private static readonly List<Entry> entries = new List<Entry> { new Entry { include = "", name = "" } };
        private static readonly Dictionary<string, int> index = new Dictionary<string, int>();

        // The renderers' objects of moving kinds that have a label of their
        // own (GameObject kinds: EventPlayback asks for theirs).
        private static readonly Dictionary<GameObject, int> objects = new Dictionary<GameObject, int>();

        private static bool filtering;
        private static List<string[]> show, outline, named;   // the stop's references, split ("/")
        private static bool[] shown, outlined, tagged;        // per label, worked out for the stop
        private static bool anyOutline, anyTags;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            entries.Clear();
            entries.Add(new Entry { include = "", name = "" });
            index.Clear();
            objects.Clear();
            filtering = false;
            show = outline = named = null;
            shown = outlined = tagged = null;
            anyOutline = anyTags = false;
        }

        // An object's label (0: the event's own, no tags).
        public static int Of(EventObject o)
        {
            if (o == null) return 0;
            // (not its name: names are for display only, and a name of its
            // own split a glow from the batch of the glows round it -- the
            // Sun's halo and core drifted off its named middle)
            string inc = o.include ?? "", name = "";
            bool noTags = o.tags == null || o.tags.Length == 0;
            int number = o.top ? o.list_position : -1;
            if (!o.top && inc.Length == 0 && noTags) return 0;
            bool noRefTags = o.ref_tags == null || o.ref_tags.Length == 0;
            string key = (o.top ? "1" : "0") + number + "\u0001" + inc + "\u0001" + (noTags ? "" : string.Join("\u0002", o.tags)) +
                         (o.referenced ? "\u0001r" + (noRefTags ? "" : string.Join("\u0002", o.ref_tags)) : "");
            // (files may be read off the main thread)
            lock (entries)
            {
                if (index.TryGetValue(key, out int id)) return id;
                id = entries.Count;
                entries.Add(new Entry { top = o.top, include = inc, name = name, tags = noTags ? null : o.tags, number = number,
                                        referenced = o.referenced, refTags = noRefTags ? null : o.ref_tags });
                index[key] = id;
                return id;
            }
        }

        // A GameObject made for an object (only those with a label of their own are kept).
        public static void Note(GameObject go, EventObject o)
        {
            if (go == null || o == null || o.label == 0) return;
            objects[go] = o.label;
        }

        public static void Note(GameObject go, int label)
        {
            if (go == null || label == 0) return;
            objects[go] = label;
        }

        public static int Of(GameObject go) => go != null && objects.TryGetValue(go, out int id) ? id : 0;

        // The event objects were destroyed.
        public static void ForgetObjects() => objects.Clear();

        // Whether a stop filters (a 4.0.0 tour's); false: everything shows.
        public static bool Filtering => filtering;
        public static bool AnyOutline => filtering && anyOutline;

        // A tour stop's lists (from its objects.show / objects.outline /
        // objects.name_tags, the tour's own name for its file taken off), or
        // null outside a stop.
        public static void SetStop(List<string> showRefs, List<string> outlineRefs, bool filter, List<string> tagRefs = null)
        {
            filtering = filter;
            show = Split(showRefs);
            outline = Split(outlineRefs);
            named = Split(tagRefs);
            anyOutline = outline != null && outline.Count > 0;
            anyTags = named != null && named.Count > 0;
            shown = outlined = tagged = null;
            Work();
        }

        private static List<string[]> Split(List<string> refs)
        {
            if (refs == null) return null;
            var o = new List<string[]>(refs.Count);
            foreach (string r in refs)
            {
                if (string.IsNullOrWhiteSpace(r)) continue;
                o.Add(VirtueCore.Shared.SceneFormat.SplitRef(r.Trim()).ToArray());
            }
            return o;
        }

        private static void Work()
        {
            lock (entries)
            {
                int n = entries.Count;
                var s = new bool[n];
                var o = new bool[n];
                var g = new bool[n];
                for (int i = 0; i < n; i++)
                {
                    s[i] = Matches(entries[i], show);
                    o[i] = s[i] && Matches(entries[i], outline);
                    g[i] = s[i] && Matches(entries[i], named);
                }
                shown = s;
                outlined = o;
                tagged = g;
            }
        }

        // Whether an object's name tag may show (with the tag switch,
        // NameTagLabel.Visible): outside tours, any; in a tour, only those of
        // the objects the stop shows and lists in its objects.name_tags.
        public static bool TagsShown(int label)
        {
            if (!NameTagLabel.InTour) return true;
            if (!filtering || !anyTags) return false;
            if (tagged == null || label >= tagged.Length) Work();
            return label >= 0 && label < tagged.Length && tagged[label];
        }

        // The same for an event's still part (EventModel).
        public static bool TagsPart(string name, string[] tags, string include = "", bool referenced = false, string[] refTags = null)
        {
            if (!NameTagLabel.InTour) return true;
            if (!filtering || !anyTags) return false;
            Entry e = Part(name, tags, include, referenced, refTags);
            return Matches(e, show) && Matches(e, named);
        }

        public static bool Shows(int label)
        {
            if (!filtering) return true;
            if (shown == null || label >= shown.Length) Work();
            return label >= 0 && label < shown.Length && shown[label];
        }

        public static bool Outlines(int label)
        {
            if (!filtering || !anyOutline) return false;
            if (outlined == null || label >= outlined.Length) Work();
            return label >= 0 && label < outlined.Length && outlined[label];
        }

        // An event's still part (the top file's own, EventModel): whether
        // the stop shows it, and outlines it.
        // include, referenced, refTags: a part of an event referenced from an
        // include (see EventObject.referenced).
        public static bool ShowsPart(string name, string[] tags, string include = "", bool referenced = false, string[] refTags = null) =>
            !filtering || Matches(Part(name, tags, include, referenced, refTags), show);

        public static bool OutlinesPart(string name, string[] tags, string include = "", bool referenced = false, string[] refTags = null) =>
            filtering && anyOutline && Matches(Part(name, tags, include, referenced, refTags), show) &&
            Matches(Part(name, tags, include, referenced, refTags), outline);

        private static Entry Part(string name, string[] tags, string include, bool referenced, string[] refTags) =>
            new Entry { include = include ?? "", name = name ?? "", tags = tags, number = -1, referenced = referenced, refTags = refTags };

        private static bool Matches(Entry e, List<string[]> refs)
        {
            if (refs == null) return false;
            foreach (string[] r in refs)
                if (Matches(e, r)) return true;
            return false;
        }

        // One reference, split at "/" (escaped "//" kept as "/").
        private static bool Matches(Entry e, string[] r)
        {
            if (r.Length == 0) return false;
            string last = r[r.Length - 1];
            if (r.Length == 1)
            {
                // ("*": the top file's, as the model side's "all"; an event
                // it references from an include is in its events list)
                if (e.include.Length == 0) return last == "*" || Named(e, last) || Numbered(e, last);
                if (!e.referenced) return false;
                if (last == "*") return true;
                if (e.refTags != null) foreach (string t in e.refTags) if (Same(t, last)) return true;
                return false;
            }
            // (an include's: its path is every segment but the last)
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < r.Length - 1; i++)
            {
                if (i > 0) sb.Append('/');
                sb.Append(VirtueCore.Shared.SceneFormat.EscapeRef(r[i]));
            }
            string path = sb.ToString();
            if (last == "*") return e.include == path || e.include.StartsWith(path + "/", System.StringComparison.Ordinal);
            return e.include == path && (Named(e, last) || Numbered(e, last));
        }

        // "12": a top-level object at that place in its file's objects.
        private static bool Numbered(Entry e, string label)
        {
            if (e.number < 0 || label.Length == 0 || label.Length > 9) return false;
            int n = 0;
            foreach (char c in label)
            {
                if (c < '0' || c > '9') return false;
                n = n * 10 + (c - '0');
            }
            return n == e.number;
        }

        // By its tags only (names are for display), upper and lower case alike.
        private static bool Named(Entry e, string label)
        {
            if (e.tags != null)
                foreach (string t in e.tags)
                    if (Same(t, label)) return true;
            return false;
        }

        private static bool Same(string a, string b) => string.Equals(a, b, System.StringComparison.OrdinalIgnoreCase);

        // Labels for every object of a file (before the header's are spread
        // into the events: the copies keep theirs).
        public static void Label(EventDataWrapper w)
        {
            if (w == null) return;
            Header h = w.header;
            if (h != null)
            {
                Label(h.particles); Label(h.hits); Label(h.clusters); Label(h.tracks); Label(h.jets);
                Label(h.blocks); Label(h.hexahedrons); Label(h.lines);
            }
            if (w.events == null) return;
            foreach (EventData e in w.events)
            {
                if (e == null) continue;
                Label(e.particles); Label(e.hits); Label(e.clusters); Label(e.tracks); Label(e.jets);
                Label(e.blocks); Label(e.hexahedrons); Label(e.lines);
            }
        }

        private static void Label<T>(List<T> list) where T : EventObject
        {
            if (list == null) return;
            foreach (T x in list) if (x != null) x.label = Of(x);
        }
    }
}
