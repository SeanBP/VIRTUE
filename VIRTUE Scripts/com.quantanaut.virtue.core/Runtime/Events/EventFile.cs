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
            if (e.tracks != null)
                foreach (Tracks o in e.tracks)
                    if (o != null && o.time != null && o.time.Length >= 2) o.duration_ns = new[] { o.time[0], o.time[1] };
        }

        // The header's object lists (other than particles) viewed as an event,
        // so they're read exactly like an event's own.
        private static EventData HeaderObjects(Header h) => new EventData
        {
            hits = h.hits, clusters = h.clusters, tracks = h.tracks, jets = h.jets,
            blocks = h.blocks, hexahedrons = h.hexahedrons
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
        public static EventDataWrapper FromJson(string json)
        {
            if (!(MiniJson.Parse(json) is Dictionary<string, object> root))
                throw new FormatException("not an event file (no JSON object)");
            FileFormat.NormalizeEvents(root);

            // (Straight from the tree: writing it out for JsonUtility took
            // several times longer on big files.)
            EventDataWrapper wrapper = JsonTree.ToObject<EventDataWrapper>(root);
            if (wrapper == null)
                return wrapper;
            UseTimeNames(wrapper);
            ReadSecondPass(json, wrapper, root);
            SpreadHeaderObjects(wrapper);
            return wrapper;
        }
        private static void ReadSecondPass(string json, EventDataWrapper wrapper, Dictionary<string, object> root)
        {
            bool hasHexahedrons = json.IndexOf("\"hexahedrons\"", StringComparison.Ordinal) >= 0;
            bool hasPaths = json.IndexOf("\"path\"", StringComparison.Ordinal) >= 0;
            if (!hasHexahedrons && !hasPaths)
                return;

            root ??= MiniJson.Parse(json) as Dictionary<string, object>;
            if (root == null)
                return;

            List<object> events = root.TryGetValue("events", out object eventsValue) ? eventsValue as List<object> : null;
            Dictionary<string, object> rawHeader =
                root.TryGetValue("header", out object headerValue) ? headerValue as Dictionary<string, object> : null;

            if (hasPaths)
            {
                // Path formulas' c: the file's length unit per its time unit.
                string unit = (wrapper.header?.length_unit ?? "mm").ToLowerInvariant();
                double c = EventHeaderMath.SpeedOfLightMPerUnit(EventHeaderMath.NsPerTimeUnit(wrapper.header))
                           / EventHeaderMath.LengthUnitToScale(unit);

                if (wrapper.header?.particles != null && rawHeader != null &&
                    rawHeader.TryGetValue("particles", out object hp) && hp is List<object> headerParticles)
                {
                    ReadPaths(headerParticles, wrapper.header.particles, c, "header particle",
                        (p, path) => p.path = path);
                }
                if (wrapper.header?.tracks != null && rawHeader != null &&
                    rawHeader.TryGetValue("tracks", out object ht) && ht is List<object> headerTracks)
                {
                    ReadPaths(headerTracks, wrapper.header.tracks, c, "header track",
                        (tr, path) => tr.path = path);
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
                            ReadPaths(particles, wrapper.events[i].particles, c, "event " + i + ", particle",
                                (p, path) => p.path = path);
                        if (wrapper.events[i].tracks != null &&
                            evt.TryGetValue("tracks", out object tv) && tv is List<object> tracks)
                            ReadPaths(tracks, wrapper.events[i].tracks, c, "event " + i + ", track",
                                (tr, path) => tr.path = path);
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

        private static void ReadPaths<T>(List<object> raw, List<T> parsed, double c, string label,
            Action<T, EventPath> assign)
        {
            int count = Math.Min(raw.Count, parsed.Count);
            for (int j = 0; j < count; j++)
            {
                if (parsed[j] != null && raw[j] is Dictionary<string, object> obj)
                {
                    EventPath path = EventPath.FromJson(obj, c, label + " " + j);
                    if (path != null)
                        assign(parsed[j], path);
                }
            }
        }
    }
}
