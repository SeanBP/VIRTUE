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
        // An event in units or a scale of its own gets copies in its units
        // instead, so they keep the header's size and their times convert:
        // they look and move the same with every event.
        private static void SpreadHeaderObjects(EventDataWrapper wrapper)
        {
            Header h = wrapper.header;
            if (h == null || wrapper.events == null) return;
            foreach (EventData e in wrapper.events)
            {
                if (e == null) continue;
                HeaderInEvent(h, e.event_data, out double per, out double by);
                e.hits = Append(e.hits, Converted(h.hits, per, by));
                e.clusters = Append(e.clusters, Converted(h.clusters, per, by));
                e.tracks = Append(e.tracks, Converted(h.tracks, per, by));
                e.jets = Append(e.jets, Converted(h.jets, per, by));
                e.blocks = Append(e.blocks, Converted(h.blocks, per, by));
                e.hexahedrons = Append(e.hexahedrons, Converted(h.hexahedrons, per, by));
                e.lines = Append(e.lines, Converted(h.lines, per, by));
            }
        }

        // The header's units in an event's: a header time is `per` event time
        // units, a header length `by` event length units at the event's scale
        // (both 1 for an event in the file's units).
        public static void HeaderInEvent(Header h, Event_Data own, out double per, out double by)
        {
            per = by = 1.0;
            if (h == null || own == null || !own.OwnUnits) return;
            // (as EventLoaderBase works out the file's and the event's scales)
            string hl = h.length_unit;
            string el = string.IsNullOrEmpty(own.length_unit) ? hl : own.length_unit;
            double hs = h.scale, es = own.scale > 0f ? own.scale : hs;
            double eTot = EventHeaderMath.LengthUnitToScale(el) * es;
            if (eTot > 0) by = EventHeaderMath.LengthUnitToScale(hl) * hs / eTot;
            double hNs = EventHeaderMath.NsPerTimeUnit(h);
            double eNs = EventHeaderMath.NsPerTimeUnit(new Header { time_unit = string.IsNullOrEmpty(own.time_unit) ? h.time_unit : own.time_unit });
            if (eNs > 0) per = hNs / eNs;
        }

        // Formula fields that are lengths (the others: angles, glow).
        private static readonly HashSet<string> LengthFields = new HashSet<string>
            { "position", "size", "length", "granularity", "width", "thickness", "corners", "profile_zr", "spheroid_size", "name_position" };

        private static List<T> Converted<T>(List<T> list, double per, double by) where T : EventObject
        {
            if (list == null || list.Count == 0 || (per == 1.0 && by == 1.0)) return list;
            var o = new List<T>(list.Count);
            foreach (T x in list) o.Add(x == null ? null : (T)Converted(x, per, by));
            return o;
        }

        private static EventObject Converted(EventObject x, double per, double by)
        {
            EventObject c = x.ShallowCopy();
            float P(float t) => float.IsNaN(t) || float.IsInfinity(t) || Math.Abs(t) > 1e20f ? t : (float)(t * per);
            float L(float v) => (float)(v * by);
            float[] Ls(float[] v) { if (v == null) return null; var r = new float[v.Length]; for (int i = 0; i < r.Length; i++) r[i] = L(v[i]); return r; }
            float[] Ps(float[] v) { if (v == null) return null; var r = new float[v.Length]; for (int i = 0; i < r.Length; i++) r[i] = P(v[i]); return r; }
            Func<double, double> Wrap(Func<double, double> f, bool length) =>
                f == null ? null : length ? (t => f(t / per) * by) : (Func<double, double>)(t => f(t / per));
            if (x.colorAt != null) c.colorAt = Array.ConvertAll(x.colorAt, f => Wrap(f, false));
            if (x.formulas != null)
            {
                c.formulas = new Dictionary<string, Func<double, double>[]>();
                foreach (var kv in x.formulas)
                    c.formulas[kv.Key] = Array.ConvertAll(kv.Value, f => Wrap(f, LengthFields.Contains(kv.Key)));
            }
            c.name_position = Ls(c.name_position);
            switch (c)
            {
                case Hits o:
                    o.position = Ls(o.position); o.size = L(o.size);
                    o.time = P(o.time); o.time_ns = P(o.time_ns); o.time_end = P(o.time_end);
                    break;
                case Clusters o:
                    o.position = Ls(o.position); o.granularity = L(o.granularity); o.length = L(o.length);
                    o.time = P(o.time); o.time_ns = P(o.time_ns); o.time_end = P(o.time_end);
                    break;
                case Tracks o:
                    o.path = o.path?.Scaled(per, by);
                    o.vertex = Ls(o.vertex); o.boundary = Ls(o.boundary);
                    if (o.width > 0f) o.width = L(o.width);
                    if (o.segment > 0f) o.segment = L(o.segment);
                    o.time = Ps(o.time); o.duration_ns = Ps(o.duration_ns);
                    break;
                case Jets o:
                    o.vertex = Ls(o.vertex); o.length = L(o.length);
                    o.time = P(o.time); o.time_ns = P(o.time_ns); o.time_end = P(o.time_end);
                    break;
                case Blocks o:
                    o.position = Ls(o.position); o.size = Ls(o.size);
                    o.time = P(o.time); o.time_ns = P(o.time_ns); o.time_end = P(o.time_end);
                    break;
                case Hexahedrons o:
                    o.position = Ls(o.position); o.corners = Ls(o.corners); o.profile_zr = Ls(o.profile_zr); o.spheroid_size = Ls(o.spheroid_size);
                    if (o.vertices != null) o.vertices = Array.ConvertAll(o.vertices, Ls);
                    o.time = P(o.time); o.time_ns = P(o.time_ns); o.time_end = P(o.time_end);
                    break;
                case Lines o:
                    o.start = Ls(o.start); o.end = Ls(o.end);
                    o.startPath = o.startPath?.Scaled(per, by); o.endPath = o.endPath?.Scaled(per, by);
                    if (o.middlePaths != null) o.middlePaths = Array.ConvertAll(o.middlePaths, p => p?.Scaled(per, by));
                    if (o.thickness > 0f) o.thickness = L(o.thickness);
                    o.time = P(o.time); o.time_ns = P(o.time_ns); o.time_end = P(o.time_end);
                    break;
            }
            return c;
        }

        // Moving objects of a placed include (in the header, each with
        // SceneFormat.IncludePlace): moved, turned and scaled as the include
        // places its still objects, their times in the includer's unit.
        // (and an event's own, when the file references it from an include:
        // SceneFormat.Referenced)
        private static void PlaceIncluded(EventDataWrapper wrapper, Dictionary<string, object> root)
        {
            void Each<T>(Dictionary<string, object> raw, string key, List<T> list, string where) where T : EventObject
            {
                if (list == null || !(raw.TryGetValue(key, out object v) && v is List<object> rl)) return;
                int n = Math.Min(list.Count, rl.Count);
                for (int j = 0; j < n; j++)
                    if (list[j] != null && rl[j] is Dictionary<string, object> o &&
                        o.TryGetValue(SceneFormat.IncludePlace, out object pv) && Place.From(pv as Dictionary<string, object>) is Place p)
                        list[j] = (T)Placed(list[j], p, where + key + " " + j);
            }
            void All(Dictionary<string, object> raw, Header h, EventData e, string where)
            {
                Each(raw, "particles", h != null ? h.particles : e.particles, where);
                Each(raw, "hits", h != null ? h.hits : e.hits, where);
                Each(raw, "clusters", h != null ? h.clusters : e.clusters, where);
                Each(raw, "tracks", h != null ? h.tracks : e.tracks, where);
                Each(raw, "jets", h != null ? h.jets : e.jets, where);
                Each(raw, "blocks", h != null ? h.blocks : e.blocks, where);
                Each(raw, "hexahedrons", h != null ? h.hexahedrons : e.hexahedrons, where);
                Each(raw, "lines", h != null ? h.lines : e.lines, where);
            }
            if (wrapper.header != null && root.TryGetValue("header", out object hv) && hv is Dictionary<string, object> rawHeader)
                All(rawHeader, wrapper.header, null, "");
            if (wrapper.events != null && root.TryGetValue("events", out object ev) && ev is List<object> rawEvents)
                for (int i = 0; i < Math.Min(wrapper.events.Count, rawEvents.Count); i++)
                    if (wrapper.events[i] != null && rawEvents[i] is Dictionary<string, object> re)
                        All(re, null, wrapper.events[i], "event " + i + ": ");
        }

        private static EventObject Placed(EventObject x, Place pl, string label)
        {
            EventObject c = x.ShallowCopy();
            double per = pl.per, s = pl.s;
            float P(float t) => float.IsNaN(t) || float.IsInfinity(t) || Math.Abs(t) > 1e20f ? t : (float)(t * per);
            float[] Ps(float[] v) { if (v == null) return null; var r = new float[v.Length]; for (int i = 0; i < r.Length; i++) r[i] = P(v[i]); return r; }
            float S(float v) => (float)(v * s);
            float[] Ss(float[] v) { if (v == null) return null; var r = new float[v.Length]; for (int i = 0; i < r.Length; i++) r[i] = S(v[i]); return r; }
            Func<double, double> Late(Func<double, double> f) => f == null || per == 1.0 ? f : (t => f(t / per));
            Dictionary<string, Func<double, double>[]> fs = null;
            if (x.colorAt != null) c.colorAt = Array.ConvertAll(x.colorAt, Late);
            if (x.formulas != null)
            {
                fs = new Dictionary<string, Func<double, double>[]>();
                foreach (var kv in x.formulas) fs[kv.Key] = Array.ConvertAll(kv.Value, Late);
                c.formulas = fs;
            }
            Func<double, double>[] F(string key) => fs != null && fs.TryGetValue(key, out var a) ? a : null;
            // (a length that changes: times s)
            void Length(string key)
            {
                var a = F(key);
                if (a == null) return;
                fs[key] = Array.ConvertAll(a, f => f == null ? null : (Func<double, double>)(t => f(t) * s));
            }
            // (a point that changes: all three moved and turned together)
            float[] Point(string key, float[] v)
            {
                var a = F(key);
                if (a != null && v != null && v.Length >= 3)
                {
                    var f = (Func<double, double>[])a.Clone();
                    double v0 = v[0], v1 = v[1], v2 = v[2];
                    double At(int k, double t) => k < f.Length && f[k] != null ? f[k](t) : (k == 0 ? v0 : k == 1 ? v1 : v2);
                    var g = new Func<double, double>[3];
                    for (int i = 0; i < 3; i++)
                    {
                        int r = i;
                        g[i] = t => pl.off[r] + pl.m[3 * r] * At(0, t) + pl.m[3 * r + 1] * At(1, t) + pl.m[3 * r + 2] * At(2, t);
                    }
                    fs[key] = g;
                }
                return pl.Point(v);
            }
            // (a rotation that changes: degrees, turned together)
            float[] Turn(string key, float[] e)
            {
                var a = F(key);
                if (a != null && e != null && e.Length >= 3)
                {
                    var f = (Func<double, double>[])a.Clone();
                    double e0 = e[0], e1 = e[1], e2 = e[2];
                    double At(int k, double t) => k < f.Length && f[k] != null ? f[k](t) : (k == 0 ? e0 : k == 1 ? e1 : e2);
                    var g = new Func<double, double>[3];
                    for (int i = 0; i < 3; i++)
                    {
                        int r = i;
                        g[i] = t =>
                        {
                            pl.Turned(At(0, t), At(1, t), At(2, t), out double tx, out double ty, out double tz);
                            return r == 0 ? tx : r == 1 ? ty : tz;
                        };
                    }
                    fs[key] = g;
                }
                return pl.Turned(e);
            }
            // (an offset that changes, a tag's name_position: turned and
            // scaled with the object, not moved)
            float[] Offset(string key, float[] v)
            {
                if (v == null || v.Length < 3) return v;
                var a = F(key);
                if (a != null)
                {
                    var f = (Func<double, double>[])a.Clone();
                    double v0 = v[0], v1 = v[1], v2 = v[2];
                    double At(int k, double t) => k < f.Length && f[k] != null ? f[k](t) : (k == 0 ? v0 : k == 1 ? v1 : v2);
                    var g = new Func<double, double>[3];
                    for (int i = 0; i < 3; i++)
                    {
                        int r = i;
                        g[i] = t => pl.m[3 * r] * At(0, t) + pl.m[3 * r + 1] * At(1, t) + pl.m[3 * r + 2] * At(2, t);
                    }
                    fs[key] = g;
                }
                var o = new float[3];
                for (int r = 0; r < 3; r++) o[r] = (float)(pl.m[3 * r] * v[0] + pl.m[3 * r + 1] * v[1] + pl.m[3 * r + 2] * v[2]);
                return o;
            }
            void Times(ref float time, ref float timeNs, ref float timeEnd) { time = P(time); timeNs = P(timeNs); timeEnd = P(timeEnd); }
            c.name_position = Offset("name_position", c.name_position);
            switch (c)
            {
                case Particle o:
                    if (o.path == null) throw new FormatException(label + ": a particle without a path can't be placed by an include");
                    o.path = o.path.Placed(per, pl.m, pl.off);
                    o.size = S(o.size); Length("size");
                    o.time = Ps(o.time);
                    break;
                case Hits o:
                    o.position = Point("position", o.position);
                    o.size = S(o.size); Length("size");
                    Times(ref o.time, ref o.time_ns, ref o.time_end);
                    break;
                case Clusters o:
                    o.position = Point("position", o.position);
                    o.euler_angles_deg = Turn("rotation", o.euler_angles_deg ?? new float[3]);
                    o.granularity = S(o.granularity); o.length = S(o.length); Length("granularity"); Length("length");
                    Times(ref o.time, ref o.time_ns, ref o.time_end);
                    break;
                case Tracks o:
                    if (o.path == null) throw new FormatException(label + ": a track without a path can't be placed by an include");
                    o.path = o.path.Placed(per, pl.m, pl.off);
                    if (o.width > 0f) o.width = S(o.width);
                    if (o.segment > 0f) o.segment = S(o.segment);
                    Length("width");
                    o.time = Ps(o.time); o.duration_ns = Ps(o.duration_ns);
                    break;
                case Jets o:
                {
                    o.vertex = Point("position", o.vertex);
                    o.length = S(o.length); Length("length");
                    var a = F("angles");
                    if (o.angle_rad != null && o.angle_rad.Length >= 2)
                    {
                        double th0 = o.angle_rad[0], ph0 = o.angle_rad[1];
                        if (a != null)
                        {
                            var f = (Func<double, double>[])a.Clone();
                            double At(int k, double t) => k < f.Length && f[k] != null ? f[k](t) : (k == 0 ? th0 : ph0);
                            fs["angles"] = new Func<double, double>[]
                            {
                                t => { pl.Direction(At(0, t), At(1, t), out double th, out _); return th; },
                                t => { pl.Direction(At(0, t), At(1, t), out _, out double ph); return ph; },
                            };
                        }
                        pl.Direction(th0, ph0, out double th2, out double ph2);
                        o.angle_rad = new[] { (float)th2, (float)ph2 };
                    }
                    Times(ref o.time, ref o.time_ns, ref o.time_end);
                    break;
                }
                case Blocks o:
                    o.position = Point("position", o.position);
                    o.euler_angles_deg = Turn("rotation", o.euler_angles_deg);
                    o.size = Ss(o.size); Length("size");
                    Times(ref o.time, ref o.time_ns, ref o.time_end);
                    break;
                case Hexahedrons o:
                    o.position = Point("position", o.position);
                    o.euler_angles_deg = Turn("rotation", o.euler_angles_deg);
                    if (o.vertices != null) o.vertices = Array.ConvertAll(o.vertices, Ss);
                    o.corners = Ss(o.corners); Length("corners");
                    o.profile_zr = Ss(o.profile_zr); Length("profile_zr");
                    o.spheroid_size = Ss(o.spheroid_size); Length("spheroid_size");
                    Times(ref o.time, ref o.time_ns, ref o.time_end);
                    break;
                case Lines o:
                    o.start = pl.Point(o.start); o.end = pl.Point(o.end);
                    o.startPath = o.startPath?.Placed(per, pl.m, pl.off); o.endPath = o.endPath?.Placed(per, pl.m, pl.off);
                    if (o.middlePaths != null) o.middlePaths = Array.ConvertAll(o.middlePaths, q => q?.Placed(per, pl.m, pl.off));
                    if (o.thickness > 0f) o.thickness = S(o.thickness);
                    Length("thickness");
                    Times(ref o.time, ref o.time_ns, ref o.time_end);
                    break;
            }
            return c;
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
        public static EventDataWrapper FromJson(string json, string path = null) =>
            FromJson(json, path, path != null ? SceneFiles.ReadInclude : (SceneFormat.IncludeReader)null);

        // (read: how its includes are read; tests give their own)
        public static EventDataWrapper FromJson(string json, string path, SceneFormat.IncludeReader read)
        {
#if VIRTUE_DEV
            var clock = System.Diagnostics.Stopwatch.StartNew();
            double lap = 0.0;
            string Lap() { double now = clock.Elapsed.TotalSeconds, d = now - lap; lap = now; return d.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + " s"; }
#endif
            // (the loading bar's steps, when read for it: ReadProgress; the
            // shares are rough averages over the app's files, the parse's
            // time the measure of the steps after it that can't report)
            ReadProgress progress = ReadProgress.Current;
            progress?.Step(0f, 0.07f, 0.0, json);
            if (!(MiniJson.Parse(json) is Dictionary<string, object> root))
                throw new FormatException("not a world file (no JSON object)");
            double parsed = Math.Max(0.1, progress?.Seconds ?? 0.0);
#if VIRTUE_DEV
            string parse = Lap();
#endif
            bool scene = SceneFormat.IsScene(root);
            if (scene) progress?.Step(0.07f, 0.28f, 3.0 * parsed);
            if (scene)
            {
#if VIRTUE_DEV
                // (a converted copy: its includes are read from its own folder tree)
                string source = DevSceneFiles.SourceOf(json);
                if (source != null) root = SceneFormat.ToOldEvents(root, source, DevSceneFiles.ReadInclude);
                else
#endif
                root = SceneFormat.ToOldEvents(root, path, read);
            }
#if VIRTUE_DEV
            string translate = scene ? Lap() : "-";
#endif
            // (still objects: model parts, read as a model is; taken out first)
            progress?.Step(0.28f, 0.4f, 1.6 * parsed);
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
            // (compiling the paths' formulas: most of the read of a file with many)
            progress?.Step(0.4f, 1f);
            ReadSecondPass(json, wrapper, root, scene);
            PathExpression.ForgetTemplates();
#if VIRTUE_DEV
            string second = Lap();
            UnityEngine.Debug.Log("[LoadLog] second pass: time names " + names + ", read " + second + "; " + EventPath.DevReport());
#endif
            if (scene)
            {
                PlaceIncluded(wrapper, root);
                EventLabels.Label(wrapper);   // (what tour stops name them by)
            }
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
                // (a model's units: length and angle only; an event's own, if it has them)
                if ((owner.TryGetValue("units", out object u) || header.TryGetValue("units", out u)) && u is Dictionary<string, object> units)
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
                    double fileC = c;
                    EventPath.Cache fileCompiled = compiled;
                    // Events in the file's units share its compiled paths; an
                    // event in units of its own has its own c and compiled
                    // paths. The events are read at once, each on a core of
                    // its own (a big file's events took most of its loading);
                    // the results are the same as read in turn.
                    var todo = new List<(int i, double c, EventPath.Cache cache)>();
                    // (the events' particles and tracks: the loading bar's measure of this step)
                    ReadProgress progress = ReadProgress.Current;
                    int pathItems = 0;
                    for (int i = 0; i < eventCount; i++)
                    {
                        if (!(events[i] is Dictionary<string, object> raw) || wrapper.events[i] == null)
                            continue;
                        if (wrapper.events[i].particles != null && raw.TryGetValue("particles", out object rp) && rp is List<object> rpl)
                        {
                            int n = Math.Min(rpl.Count, wrapper.events[i].particles.Count);
                            pathItems += n;
                            if (hasColorLists)
                                for (int j = 0; j < n; j++)
                                    if (rpl[j] is Dictionary<string, object> po && po.ContainsKey("color_formula")) pathItems++;
                        }
                        if (wrapper.events[i].tracks != null && raw.TryGetValue("tracks", out object rt) && rt is List<object> rtl)
                            pathItems += Math.Min(rtl.Count, wrapper.events[i].tracks.Count);
                        double ec = EventC(wrapper.header, wrapper.events[i].event_data, fileC);
                        todo.Add((i, ec, ec == fileC ? fileCompiled : new EventPath.Cache()));
                    }
                    progress?.Items(pathItems);
                    if (todo.Count == 1) ReadEvent(todo[0].i, todo[0].c, todo[0].cache);
                    else if (todo.Count > 1)
                    {
                        var failed = new Exception[todo.Count];
                        System.Threading.Tasks.Parallel.For(0, todo.Count, j =>
                        {
                            try { ReadEvent(todo[j].i, todo[j].c, todo[j].cache); }
                            catch (Exception ex) { failed[j] = ex; }
                            finally { PathExpression.ForgetThreadTemplates(); }
                        });
                        // (the first event's problem, as when read in turn)
                        foreach (Exception ex in failed)
                            if (ex != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex).Throw();
                    }

                    void ReadEvent(int i, double ec, EventPath.Cache cache)
                    {
                        var evt = (Dictionary<string, object>)events[i];
                        if (wrapper.events[i].particles != null &&
                            evt.TryGetValue("particles", out object pv) && pv is List<object> particles)
                        {
                            ReadPaths(particles, wrapper.events[i].particles, ec, cache, "event " + i + ", particle",
                                (p, path) => p.path = path, progress);
                        }
                        ReadLineEnds(evt, wrapper.events[i].lines, ec, "event " + i + ", line", cache);
                        if (hasColorLists)
                        {
                            ReadColorFormulas(evt, "particles", wrapper.events[i].particles, ec, cache, "event " + i + ", particle", progress);
                            ReadColorFormulas(evt, wrapper.events[i], ec, cache, "event " + i + ", ");
                        }
                        if (wrapper.events[i].tracks != null &&
                            evt.TryGetValue("tracks", out object tv) && tv is List<object> tracks)
                            ReadPaths(tracks, wrapper.events[i].tracks, ec, cache, "event " + i + ", track",
                                (tr, path) => tr.path = path, progress);
                        if (hasFormulas)
                        {
                            ReadFormulas(evt, "particles", wrapper.events[i].particles, ec, "event " + i + ", particle");
                            ReadFormulas(evt, wrapper.events[i], ec, "event " + i + ", ");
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

        // The speed of light in an event's length unit per its time unit
        // (fileC: the file's), for an event in units of its own.
        private static double EventC(Header header, Event_Data own, double fileC)
        {
            if (own == null || (string.IsNullOrEmpty(own.length_unit) && string.IsNullOrEmpty(own.time_unit))) return fileC;
            string length = string.IsNullOrEmpty(own.length_unit) ? header?.length_unit ?? "mm" : own.length_unit;
            var h = new Header { time_unit = string.IsNullOrEmpty(own.time_unit) ? header?.time_unit ?? "ns" : own.time_unit };
            return EventHeaderMath.SpeedOfLightMPerUnit(EventHeaderMath.NsPerTimeUnit(h)) / EventHeaderMath.LengthUnitToScale(length);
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
            EventPath.Cache compiled, string label, ReadProgress progress = null)
            where T : EventObject
        {
            if (parsed == null || owner == null || !owner.TryGetValue(key, out object v) || !(v is List<object> raw)) return;
#if VIRTUE_DEV
            long devT0 = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
            int count = Math.Min(raw.Count, parsed.Count), reported = 0;
            for (int j = 0; j < count; j++)
            {
                if (parsed[j] == null || !(raw[j] is Dictionary<string, object> obj) || !obj.ContainsKey("color_formula"))
                    continue;
                parsed[j].colorAt = EventPath.ColorChannels(obj, c, label + " " + j, compiled);
                // (the loading bar's, as ReadPaths: each colour formula an item)
                if (progress != null && ++reported == 256) { progress.Done(256); reported = 0; }
#if VIRTUE_DEV
                EventPath.DevColors++;
#endif
            }
            if (progress != null && reported > 0) progress.Done(reported);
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
                    double scale = kv.Key == "angles" || kv.Key == "R" || kv.Key == "arc" ? rad
                                 : kv.Key == "rotation" ? rad * 180.0 / Math.PI : 1.0;
                    formulas[kv.Key] = Keyframes.Is(kv.Value)
                        ? EventPath.KeyedFormulas(kv.Value, kv.Key, scale, label + " " + j)
                        : EventPath.Formulas(obj, kv.Key, kv.Value as List<object>, scale, c, label + " " + j);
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
            if (FormulaValues.Has(o, "name_position")) o.name_position = Many("name_position", o.name_position);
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
                    if (FormulaValues.Has(o, "corners") && hx.corners != null && hx.corners.Length == 24)
                    {
                        float[] at = Many("corners", hx.corners);
                        hx.vertices = new float[8][];
                        for (int k = 0; k < 8; k++) hx.vertices[k] = new[] { at[3 * k], at[3 * k + 1], at[3 * k + 2] };
                    }
                    hx.profile_zr = Many("profile_zr", hx.profile_zr);
                    hx.arc = Many("arc", hx.arc);
                    hx.spheroid_size = Many("spheroid_size", hx.spheroid_size);
                    break;
                case Clusters cl:
                    cl.position = Many("position", cl.position);
                    cl.euler_angles_deg = Many("rotation", cl.euler_angles_deg);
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
            Action<T, EventPath> assign, ReadProgress progress = null)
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
                // (the loading bar's: compiling a big file's paths is most of its read)
                if (progress != null && (j & 255) == 255) progress.Done(256);
            }
            progress?.Done(count & 255);
        }
    }
}
