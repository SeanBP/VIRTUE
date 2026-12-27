using System;
using System.Collections.Generic;
using UnityEngine;
using VirtueCore.Shared;

namespace VirtueCore.Events
{
    public static class EventFile
    {
        // Speed of light in m/ns; divided by the length unit's size in metres
        // it is the "c" of path formulas.
        public const double SpeedOfLightMPerNs = 0.299792458;

        // The rest of VIRTUE reads times from time_ns / duration_ns (a helix
        // track's [start, length], see FileFormat), so "time" is copied there.
        private static void UseTimeNames(EventDataWrapper wrapper)
        {
            if (wrapper.header != null) UseTimeNames(HeaderObjects(wrapper.header));
            if (wrapper.events == null) return;
            foreach (EventData e in wrapper.events)
                if (e != null) UseTimeNames(e);
        }

        private static void UseTimeNames(EventData e)
        {
            if (e.hits != null) foreach (Hits o in e.hits) if (o != null && !float.IsNaN(o.time)) o.time_ns = o.time;
            if (e.clusters != null) foreach (Clusters o in e.clusters) if (o != null && !float.IsNaN(o.time)) o.time_ns = o.time;
            if (e.jets != null) foreach (Jets o in e.jets) if (o != null && !float.IsNaN(o.time)) o.time_ns = o.time;
            if (e.blocks != null) foreach (Blocks o in e.blocks) if (o != null && !float.IsNaN(o.time)) o.time_ns = o.time;
            if (e.hexahedrons != null) foreach (Hexahedrons o in e.hexahedrons) if (o != null && !float.IsNaN(o.time)) o.time_ns = o.time;
            if (e.lines != null) foreach (Lines o in e.lines) if (o != null && !float.IsNaN(o.time)) o.time_ns = o.time;
            if (e.tracks != null)
                foreach (Tracks o in e.tracks)
                    if (o != null && o.time != null && o.time.Length >= 2) o.duration_ns = new[] { o.time[0], o.time[1] };
        }

        // The header's object lists (other than particles) viewed as an event,
        // so they're read exactly like an event's own.
        private static EventData HeaderObjects(Header h) => new EventData
        {
            hits = h.hits, clusters = h.clusters, tracks = h.tracks, jets = h.jets,
            blocks = h.blocks, hexahedrons = h.hexahedrons, lines = h.lines
        };

        // Header objects appear with every event: append them to each event's
        // own lists (the same instances; nothing changes them after loading).
        private static void SpreadHeaderObjects(EventDataWrapper wrapper)
        {
            Header h = wrapper.header;
            if (h == null || wrapper.events == null) return;
            foreach (EventData e in wrapper.events)
            {
                if (e == null) continue;
                e.hits = Append(e.hits, h.hits);
                e.clusters = Append(e.clusters, h.clusters);
                e.tracks = Append(e.tracks, h.tracks);
                e.jets = Append(e.jets, h.jets);
                e.blocks = Append(e.blocks, h.blocks);
                e.hexahedrons = Append(e.hexahedrons, h.hexahedrons);
                e.lines = Append(e.lines, h.lines);
            }
        }

        private static List<T> Append<T>(List<T> own, List<T> shared)
        {
            if (shared == null || shared.Count == 0) return own;
            var all = new List<T>((own?.Count ?? 0) + shared.Count);
            if (own != null) all.AddRange(own);
            all.AddRange(shared);
            return all;
        }

        // Parses an event file: FileFormat checks the version and turns the
        // file's fields into the ones the classes above have (defaults,
        // colours, angle units, playback, time ranges), JsonUtility reads that,
        // and what it can't (a hexahedron's nested "vertices", a particle's or
        // track's "path") is read from the MiniJson tree. A file that isn't
        // format FileFormat.Version, uses a field no longer read, or has a
        // malformed object throws FormatException naming the object and the
        // problem.
        // path: the file's own path; a scene file's model (its include) is
        // then given by its full path, found the way includes are.
        public static EventDataWrapper FromJson(string json, string path = null)
        {
#if VIRTUE_DEV
            var clock = System.Diagnostics.Stopwatch.StartNew();
            double lap = 0.0;
            string Lap() { double now = clock.Elapsed.TotalSeconds, d = now - lap; lap = now; return d.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + " s"; }
#endif
            if (!(MiniJson.Parse(json) is Dictionary<string, object> root))
                throw new FormatException("not a scene file (no JSON object)");
#if VIRTUE_DEV
            string parse = Lap();
#endif
            bool scene = SceneFormat.IsScene(root);
            if (scene)
            {
#if VIRTUE_DEV
                // (a converted copy: its includes are read from its own folder tree)
                string source = DevSceneFiles.SourceOf(json);
                if (source != null) root = SceneFormat.ToOldEvents(root, source, DevSceneFiles.ReadInclude);
                else
#endif
                root = SceneFormat.ToOldEvents(root, path, path != null ? SceneFiles.ReadInclude : (SceneFormat.IncludeReader)null);
            }
#if VIRTUE_DEV
            string translate = scene ? Lap() : "-";
#endif
            // (still objects: model parts, read as a model is; taken out first)
            var models = scene ? TakeModelParts(root) : null;
            FileFormat.NormalizeEvents(root);
#if VIRTUE_DEV
            string normalize = Lap();
#endif

            // (Straight from the tree: writing it out for JsonUtility took
            // several times longer on big files.)
            EventDataWrapper wrapper = JsonTree.ToObject<EventDataWrapper>(root);
#if VIRTUE_DEV
            string tree = Lap();
#endif
            if (wrapper == null)
                return wrapper;
            if (wrapper.header != null)
                wrapper.header.units_given = FileFormat.GivesUnits(root);
            UseTimeNames(wrapper);
#if VIRTUE_DEV
            string names = Lap();
#endif
            ReadSecondPass(json, wrapper, root, scene);
#if VIRTUE_DEV
            string second = Lap();
            UnityEngine.Debug.Log("[LoadLog] second pass: time names " + names + ", read " + second + "; " + EventPath.DevReport());
#endif
            SpreadHeaderObjects(wrapper);
            if (models != null)
            {
                if (models.TryGetValue(-1, out var common)) wrapper.model = common;
                if (wrapper.events != null)
                    for (int i = 0; i < wrapper.events.Count; i++)
                        if (wrapper.events[i] != null && models.TryGetValue(i, out var own)) wrapper.events[i].model = own;
            }
#if VIRTUE_DEV
            UnityEngine.Debug.Log("[LoadLog] event file: parse " + parse + ", scene " + translate + ", normalize " + normalize + ", objects " + tree +
                ", formulas " + names + " + " + second + " + spread " + Lap() + "; managed memory " + (GC.GetTotalMemory(false) / 1e6).ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + " MB");
            if (scene) UnityEngine.Debug.Log("[LoadLog] scene kinds: " + SceneFormat.DevReport());
#endif
            return wrapper;
        }
        // A translated scene's model parts (SceneFormat.ModelParts), taken
        // out of the header (-1) and each event (its index) and read as
        // models in the file's units.
        private static Dictionary<int, Models.ComponentListWrapper> TakeModelParts(Dictionary<string, object> root)
        {
            var found = new Dictionary<int, Models.ComponentListWrapper>();
            var header = root.TryGetValue("header", out object h) ? h as Dictionary<string, object> : null;
            if (header == null) return found;
            Models.ComponentListWrapper Read(Dictionary<string, object> owner)
            {
                if (!owner.TryGetValue(SceneFormat.ModelParts, out object v)) return null;
                owner.Remove(SceneFormat.ModelParts);
                if (!(v is List<object> parts) || parts.Count == 0) return null;
                var mh = new Dictionary<string, object> { { "version", header.TryGetValue("version", out object ver) ? ver : FileFormat.Version } };
                // (a model's units: length and angle only)
                if (header.TryGetValue("units", out object u) && u is Dictionary<string, object> units)
                {
                    var mu = new Dictionary<string, object>();
                    foreach (string k in new[] { "length", "angle" }) if (units.TryGetValue(k, out object x)) mu[k] = x;
                    mh["units"] = mu;
                }
                return Models.ModelFile.FromRoot(new Dictionary<string, object> { { "header", mh }, { "components", parts }, { SceneFormat.Translated, true } });
            }
            var common = Read(header);
            if (common != null) found[-1] = common;
            if (root.TryGetValue("events", out object ev) && ev is List<object> events)
                for (int i = 0; i < events.Count; i++)
                    if (events[i] is Dictionary<string, object> e && Read(e) is Models.ComponentListWrapper own) found[i] = own;
            return found;
        }

        private static void ReadSecondPass(string json, EventDataWrapper wrapper, Dictionary<string, object> root, bool scene)
        {
            // (a scene file's text doesn't name the kinds: they are all looked for)
            bool hasHexahedrons = scene || json.IndexOf("\"hexahedrons\"", StringComparison.Ordinal) >= 0;
            bool hasPaths = scene || json.IndexOf("\"path\"", StringComparison.Ordinal) >= 0;
            // (a colour list that may hold formulas)
            bool hasColorLists = scene || json.IndexOf("\"color\":[", StringComparison.Ordinal) >= 0 ||
                              json.IndexOf("\"color\": [", StringComparison.Ordinal) >= 0;
            bool hasLines = scene || json.IndexOf("\"lines\"", StringComparison.Ordinal) >= 0;
            // (fields given as formulas: FileFormat noticed them)
            bool hasFormulas = FileFormat.HadFormulas;
            hasPaths |= hasFormulas;   // (read with the paths)
            if (!hasHexahedrons && !hasPaths && !hasColorLists && !hasLines)
                return;

            root ??= MiniJson.Parse(json) as Dictionary<string, object>;
            if (root == null)
                return;

            List<object> events = root.TryGetValue("events", out object eventsValue) ? eventsValue as List<object> : null;
            Dictionary<string, object> rawHeader =
                root.TryGetValue("header", out object headerValue) ? headerValue as Dictionary<string, object> : null;

            if (hasPaths || hasColorLists || hasLines)
            {
                // Path formulas' c: the file's length unit per its time unit.
                string unit = (wrapper.header?.length_unit ?? "mm");
                double c = EventHeaderMath.SpeedOfLightMPerUnit(EventHeaderMath.NsPerTimeUnit(wrapper.header))
                           / EventHeaderMath.LengthUnitToScale(unit);
                // (objects with the same path formulas share one compiled path)
                var compiled = new EventPath.Cache();

                if (wrapper.header?.particles != null && rawHeader != null &&
                    rawHeader.TryGetValue("particles", out object hp) && hp is List<object> headerParticles)
                {
                    ReadPaths(headerParticles, wrapper.header.particles, c, compiled, "header particle",
                        (p, path) => p.path = path);
                }
                if (wrapper.header?.tracks != null && rawHeader != null &&
                    rawHeader.TryGetValue("tracks", out object ht) && ht is List<object> headerTracks)
                {
                    ReadPaths(headerTracks, wrapper.header.tracks, c, compiled, "header track",
                        (tr, path) => tr.path = path);
                }
                ReadLineEnds(rawHeader, wrapper.header?.lines, c, "header line", compiled);
                // (after the paths: a formula's value at the start needs its time)
                if (hasFormulas && wrapper.header != null)
                {
                    ReadFormulas(rawHeader, "particles", wrapper.header.particles, c, "header particle");
                    ReadFormulas(rawHeader, HeaderObjects(wrapper.header), c, "header ");
                }
                if (hasColorLists && wrapper.header != null)
                {
                    ReadColorFormulas(rawHeader, "particles", wrapper.header.particles, c, compiled, "header particle");
                    ReadColorFormulas(rawHeader, HeaderObjects(wrapper.header), c, compiled, "header ");
                }

                if (events != null && wrapper.events != null)
                {
                    int eventCount = Math.Min(events.Count, wrapper.events.Count);
                    for (int i = 0; i < eventCount; i++)
                    {
                        if (!(events[i] is Dictionary<string, object> evt) || wrapper.events[i] == null)
                            continue;
                        if (wrapper.events[i].particles != null &&
                            evt.TryGetValue("particles", out object pv) && pv is List<object> particles)
                        {
                            ReadPaths(particles, wrapper.events[i].particles, c, compiled, "event " + i + ", particle",
                                (p, path) => p.path = path);
                        }
                        ReadLineEnds(evt, wrapper.events[i].lines, c, "event " + i + ", line", compiled);
                        if (hasColorLists)
                        {
                            ReadColorFormulas(evt, "particles", wrapper.events[i].particles, c, compiled, "event " + i + ", particle");
                            ReadColorFormulas(evt, wrapper.events[i], c, compiled, "event " + i + ", ");
                        }
                        if (wrapper.events[i].tracks != null &&
                            evt.TryGetValue("tracks", out object tv) && tv is List<object> tracks)
                            ReadPaths(tracks, wrapper.events[i].tracks, c, compiled, "event " + i + ", track",
                                (tr, path) => tr.path = path);
                        if (hasFormulas)
                        {
                            ReadFormulas(evt, "particles", wrapper.events[i].particles, c, "event " + i + ", particle");
                            ReadFormulas(evt, wrapper.events[i], c, "event " + i + ", ");
                        }
                    }
                }
            }

            if (hasHexahedrons && wrapper.header?.hexahedrons != null && rawHeader != null &&
                rawHeader.TryGetValue("hexahedrons", out object hh) && hh is List<object> headerHexahedrons)
            {
                int count = Math.Min(headerHexahedrons.Count, wrapper.header.hexahedrons.Count);
                for (int j = 0; j < count; j++)
                    if (headerHexahedrons[j] is Dictionary<string, object> hex &&
                        hex.TryGetValue("vertices", out object verticesValue))
                        wrapper.header.hexahedrons[j].vertices = MiniJson.ReadPoints(verticesValue);
            }

            if (hasHexahedrons && events != null && wrapper.events != null)
            {
                // Both parsers walk the same arrays in file order, so entry i/j
                // here is wrapper.events[i].hexahedrons[j].
                int eventCount = Math.Min(events.Count, wrapper.events.Count);
                for (int i = 0; i < eventCount; i++)
                {
                    List<Hexahedrons> parsed = wrapper.events[i]?.hexahedrons;
                    if (parsed == null ||
                        !(events[i] is Dictionary<string, object> evt) ||
                        !evt.TryGetValue("hexahedrons", out object hexValue) ||
                        !(hexValue is List<object> hexahedrons))
                        continue;

                    int count = Math.Min(hexahedrons.Count, parsed.Count);
                    for (int j = 0; j < count; j++)
                    {
                        if (hexahedrons[j] is Dictionary<string, object> hex &&
                            hex.TryGetValue("vertices", out object verticesValue))
                        {
                            parsed[j].vertices = MiniJson.ReadPoints(verticesValue);
                        }
                    }
                }
            }
        }

        // A line point's path that is numbers only (it never moves).
        private static bool Still(object path)
        {
            if (!(path is Dictionary<string, object> d)) return false;
            foreach (object v in d.Values) if (!(v is double)) return false;
            return true;
        }

        // The moving lines' paths, from an event's (or the header's) raw object.
        private static void ReadLineEnds(Dictionary<string, object> owner, List<Lines> parsed, double c, string label,
            EventPath.Cache compiled)
        {
            if (parsed == null || owner == null || !owner.TryGetValue("lines", out object lv) || !(lv is List<object> raw))
                return;
            int count = Math.Min(raw.Count, parsed.Count);
            for (int j = 0; j < count; j++)
            {
                if (parsed[j] == null || !(raw[j] is Dictionary<string, object> obj)) continue;
                parsed[j].startPath = EventPath.LineEnd(obj, "start_path", c, label + " " + j, compiled);
                parsed[j].endPath = EventPath.LineEnd(obj, "end_path", c, label + " " + j, compiled);
                if (parsed[j].startPath != null && obj.TryGetValue("middle_paths", out object mv) && mv is List<object> middle)
                {
                    var paths = new EventPath[middle.Count];
                    for (int i = 0; i < paths.Length; i++)
                        paths[i] = EventPath.LinePoint(obj, middle[i], c, label + " " + j + ", middle " + i, compiled);
                    parsed[j].middlePaths = paths;
                    bool still = Still(obj["start_path"]) && Still(obj["end_path"]);
                    foreach (object p in middle) still &= Still(p);
                    parsed[j].stillCurve = still;
                }
            }
        }

        // Colours with formulas of t (see EventObject.colorAt): every list
        // but particles of an event (or the header), then one list.
        private static void ReadColorFormulas(Dictionary<string, object> owner, EventData parsed, double c,
            EventPath.Cache compiled, string label)
        {
            if (parsed == null) return;
            ReadColorFormulas(owner, "hits", parsed.hits, c, compiled, label + "hit");
            ReadColorFormulas(owner, "clusters", parsed.clusters, c, compiled, label + "cluster");
            ReadColorFormulas(owner, "tracks", parsed.tracks, c, compiled, label + "track");
            ReadColorFormulas(owner, "jets", parsed.jets, c, compiled, label + "jet");
            ReadColorFormulas(owner, "blocks", parsed.blocks, c, compiled, label + "block");
            ReadColorFormulas(owner, "hexahedrons", parsed.hexahedrons, c, compiled, label + "hexahedron");
            ReadColorFormulas(owner, "lines", parsed.lines, c, compiled, label + "line");
        }

        // (objects with the same colour formulas share their compiled channels)
        private static void ReadColorFormulas<T>(Dictionary<string, object> owner, string key, List<T> parsed, double c,
            EventPath.Cache compiled, string label)
            where T : EventObject
        {
            if (parsed == null || owner == null || !owner.TryGetValue(key, out object v) || !(v is List<object> raw)) return;
#if VIRTUE_DEV
            long devT0 = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
            int count = Math.Min(raw.Count, parsed.Count);
            for (int j = 0; j < count; j++)
            {
                if (parsed[j] == null || !(raw[j] is Dictionary<string, object> obj) || !obj.ContainsKey("color_formula"))
                    continue;
                parsed[j].colorAt = EventPath.ColorChannels(obj, c, label + " " + j, compiled);
#if VIRTUE_DEV
                EventPath.DevColors++;
#endif
            }
#if VIRTUE_DEV
            EventPath.DevColorTicks += System.Diagnostics.Stopwatch.GetTimestamp() - devT0;
#endif
        }

        // Fields given as formulas of t (see EventObject.formulas): every list
        // but particles of an event (or the header), then one list.
        private static void ReadFormulas(Dictionary<string, object> owner, EventData parsed, double c, string label)
        {
            if (parsed == null) return;
            ReadFormulas(owner, "hits", parsed.hits, c, label + "hit");
            ReadFormulas(owner, "clusters", parsed.clusters, c, label + "cluster");
            ReadFormulas(owner, "tracks", parsed.tracks, c, label + "track");
            ReadFormulas(owner, "jets", parsed.jets, c, label + "jet");
            ReadFormulas(owner, "blocks", parsed.blocks, c, label + "block");
            ReadFormulas(owner, "hexahedrons", parsed.hexahedrons, c, label + "hexahedron");
            ReadFormulas(owner, "lines", parsed.lines, c, label + "line");
        }

        private static void ReadFormulas<T>(Dictionary<string, object> owner, string key, List<T> parsed, double c, string label)
            where T : EventObject
        {
            if (parsed == null || owner == null || !owner.TryGetValue(key, out object v) || !(v is List<object> raw)) return;
            int count = Math.Min(raw.Count, parsed.Count);
            for (int j = 0; j < count; j++)
            {
                if (parsed[j] == null || !(raw[j] is Dictionary<string, object> obj) ||
                    !obj.TryGetValue("formulas", out object fv) || !(fv is Dictionary<string, object> fields))
                    continue;
                double rad = obj.TryGetValue("formula_angles", out object r) && r is double rd ? rd : 1.0;
                var formulas = new Dictionary<string, Func<double, double>[]>();
                foreach (var kv in fields)
                {
                    // An angle's formula gives the file's angle unit: radians
                    // here, rotation in degrees.
                    double scale = kv.Key == "angles" || kv.Key == "R" ? rad
                                 : kv.Key == "rotation" ? rad * 180.0 / Math.PI : 1.0;
                    formulas[kv.Key] = EventPath.Formulas(obj, kv.Key, kv.Value as List<object>, scale, c, label + " " + j);
                }
                T o = parsed[j];
                o.formulas = formulas;
                StartValues(o, StartOf(o));
            }
        }

        // When an object starts showing (where its formulas are first read).
        private static double StartOf(EventObject o)
        {
            switch (o)
            {
                case Particle p: return p.path != null ? p.path.Start : p.time != null && p.time.Length > 0 ? p.time[0] : 0.0;
                case Tracks tr: return tr.path != null ? tr.path.Start : tr.duration_ns != null && tr.duration_ns.Length > 0 ? tr.duration_ns[0] : 0.0;
                case Lines l: return l.startPath != null ? l.startPath.Start : Finite(l.time_ns);
                case Hits h: return Finite(h.time_ns);
                case Clusters cl: return Finite(cl.time_ns);
                case Jets jt: return Finite(jt.time_ns);
                case Blocks b: return Finite(b.time_ns);
                case Hexahedrons hx: return Finite(hx.time_ns);
                default: return 0.0;
            }
        }

        private static double Finite(float t) => float.IsNaN(t) || Math.Abs(t) > 1e20f ? 0.0 : t;

        // Each field with a formula gets its value at the start, so the object
        // is built (and its look and name tag sized) as it first shows.
        private static void StartValues(EventObject o, double t)
        {
            float One(string key, float value) => FormulaValues.At(o, key, value, t);
            float[] Many(string key, float[] values) =>
                values == null ? null : (float[])FormulaValues.At(o, key, values, t, new float[values.Length]).Clone();
            // (a glow formula's value is kept within 0 to 1: it always glows)
            if (FormulaValues.Has(o, "glow")) o.glow = Math.Max(0f, Math.Min(1f, One("glow", 1f)));
            switch (o)
            {
                case Particle p:
                    p.size = One("size", p.size);
                    break;
                case Hits h:
                    h.position = Many("position", h.position);
                    h.size = One("size", h.size);
                    break;
                case Blocks b:
                    b.position = Many("position", b.position);
                    b.size = Many("size", b.size);
                    b.euler_angles_deg = Many("rotation", b.euler_angles_deg);
                    break;
                case Hexahedrons hx:
                    hx.position = Many("position", hx.position);
                    hx.euler_angles_deg = Many("rotation", hx.euler_angles_deg);
                    break;
                case Clusters cl:
                    cl.position = Many("position", cl.position);
                    cl.length = One("length", cl.length);
                    cl.granularity = One("granularity", cl.granularity);
                    break;
                case Jets jt:
                    jt.vertex = Many("position", jt.vertex);
                    jt.length = One("length", jt.length);
                    jt.angle_rad = Many("angles", jt.angle_rad);
                    jt.R_rad = One("R", jt.R_rad);
                    break;
                case Tracks tr:
                    tr.width = One("width", tr.width);
                    break;
                case Lines l:
                    l.thickness = One("thickness", l.thickness);
                    break;
            }
        }

        private static void ReadPaths<T>(List<object> raw, List<T> parsed, double c, EventPath.Cache compiled, string label,
            Action<T, EventPath> assign)
        {
            int count = Math.Min(raw.Count, parsed.Count);
            for (int j = 0; j < count; j++)
            {
                if (parsed[j] != null && raw[j] is Dictionary<string, object> obj)
                {
                    EventPath path = EventPath.FromJson(obj, c, label + " " + j, compiled);
                    if (path != null)
                        assign(parsed[j], path);
                }
            }
        }
    }
}
