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

        // Parses an event JSON file. JsonUtility reads everything it can; what
        // it can't is then read with MiniJson and copied onto the matching
        // objects: a hexahedron's nested "vertices" array, and the "path" of a
        // particle or track (with its time and params, compiled into an
        // EventPath). The second pass only runs when the file actually has
        // hexahedrons or paths, so files without them (including large
        // hit-only files) cost nothing extra. A malformed path throws
        // FormatException naming the object and the problem.
        // "time" (in the file's time_unit) is the name for every time;
        // time_ns and duration_ns are its older names and are what the rest of
        // VIRTUE reads, so a "time" given is copied onto them.
        private static void UseTimeNames(EventDataWrapper wrapper)
        {
            if (wrapper.events == null) return;
            foreach (EventData e in wrapper.events)
            {
                if (e == null) continue;
                if (e.hits != null) foreach (Hits o in e.hits) if (o != null && !float.IsNaN(o.time)) o.time_ns = o.time;
                if (e.clusters != null) foreach (Clusters o in e.clusters) if (o != null && !float.IsNaN(o.time)) o.time_ns = o.time;
                if (e.jets != null) foreach (Jets o in e.jets) if (o != null && !float.IsNaN(o.time)) o.time_ns = o.time;
                if (e.blocks != null) foreach (Blocks o in e.blocks) if (o != null && !float.IsNaN(o.time)) o.time_ns = o.time;
                if (e.hexahedrons != null) foreach (Hexahedrons o in e.hexahedrons) if (o != null && !float.IsNaN(o.time)) o.time_ns = o.time;
                if (e.tracks != null)
                    foreach (Tracks o in e.tracks)
                        if (o != null && o.time != null && o.time.Length >= 2) o.duration_ns = new[] { o.time[0], o.time[1] };
            }
        }

        public static EventDataWrapper FromJson(string json)
        {
            EventDataWrapper wrapper = JsonUtility.FromJson<EventDataWrapper>(json);
            if (wrapper == null)
                return wrapper;
            UseTimeNames(wrapper);

            bool hasHexahedrons = json.IndexOf("\"hexahedrons\"", StringComparison.Ordinal) >= 0;
            bool hasPaths = json.IndexOf("\"path\"", StringComparison.Ordinal) >= 0;
            if (!hasHexahedrons && !hasPaths)
                return wrapper;

            if (!(MiniJson.Parse(json) is Dictionary<string, object> root))
                return wrapper;

            List<object> events = root.TryGetValue("events", out object eventsValue) ? eventsValue as List<object> : null;

            if (hasPaths)
            {
                // Path formulas' c: the file's length unit per its time unit.
                string unit = (wrapper.header?.length_unit ?? "mm").ToLowerInvariant();
                double c = EventHeaderMath.SpeedOfLightMPerUnit(EventHeaderMath.NsPerTimeUnit(wrapper.header))
                           / EventHeaderMath.LengthUnitToScale(unit);

                if (wrapper.header?.particles != null &&
                    root.TryGetValue("header", out object headerValue) &&
                    headerValue is Dictionary<string, object> header &&
                    header.TryGetValue("particles", out object hp) && hp is List<object> headerParticles)
                {
                    ReadPaths(headerParticles, wrapper.header.particles, c, "header particle",
                        (p, path) => p.path = path);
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

            return wrapper;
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
