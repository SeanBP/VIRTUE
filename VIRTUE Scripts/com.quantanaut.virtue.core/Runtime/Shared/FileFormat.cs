using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace VirtueCore.Shared
{
    // The model, event and tour file format (version FileFormat.Version).
    //
    // Files are read in two steps: Normalize* below checks the version and
    // rewrites the parsed JSON (MiniJson objects) into the field names and
    // units VIRTUE's own classes use (e.g. "color" -> color_rgba as numbers,
    // "angles" in the file's angle unit -> angle_rad in radians, "event"
    // -> event_settings); then JsonUtility reads that. Those internal names
    // are not part of the format: a file that uses them gets an error naming
    // the field to use instead, as does a file of any other version.
    public static class FileFormat
    {
        public const string Version = "4.0.0";

        // Fields older formats had, and what replaced them.
        private static readonly Dictionary<string, string> Replaced = new Dictionary<string, string>
        {
            { "color_rgba", "color" }, { "time_ns", "time" }, { "duration_ns", "time" },
            { "angle_rad", "angles" }, { "R_rad", "R" }, { "euler_angles_deg", "rotation" },
            { "B_field_T", "B_field" }, { "vertex", "position" }, { "ip", "a path or helix" },
            { "segment_ns", "segment (a length)" }, { "segment_time", "segment (a length)" },
            { "length_unit", "units.length" }, { "time_unit", "units.time" }, { "energy_unit", "units.energy" },
            { "tracker_settings", "defaults.tracks / defaults.particles" }, { "event_data", "info_text and energy_scale on the event" },
            { "time_before", "playback.time_before" }, { "time_after", "playback.time_after" },
            { "speed", "playback.speed" }, { "show_time", "playback.show_time" },
            { "experiment", "title" }, { "detector", "title" },
            { "events_file", "event_file" }, { "model_settings", "model" }, { "event_settings", "event" },
            { "camera_settings", "camera" }, { "all_components", "\"components\": \"all\"" },
            { "from", "one path per object (a new object for each piece)" },
            { "index", "draw_order" },
            { "opacity", "the colour's alpha (in the [r, g, b, a] form any of them can be a formula of t)" },
            { "shapes", "header.collections" }, { "shape", "collection" },
        };

        // ---------------------------------------------------------------- common

        private static Dictionary<string, object> Header(Dictionary<string, object> root)
        {
            if (!(root.TryGetValue("header", out object h) && h is Dictionary<string, object> header))
                throw new FormatException("the file has no \"header\"");
            return header;
        }

        // Throws unless the header's version is this format's.
        public static void RequireVersion(Dictionary<string, object> header)
        {
            header.TryGetValue("version", out object v);
            string version = v as string ?? (v == null ? "none" : Convert.ToString(v, CultureInfo.InvariantCulture));
            if (version != Version)
                throw new FormatException("format " + version + " is no longer supported; VIRTUE reads format " + Version + " only");
        }

        private static void Reject(Dictionary<string, object> obj, string where, params string[] keys)
        {
            foreach (string key in keys)
                if (obj.ContainsKey(key))
                    throw new FormatException(where + ": \"" + key + "\" is no longer read; use " +
                        (Replaced.TryGetValue(key, out string use) ? use : "the current field") + " instead");
        }

        // Whether a normalized file's header gives a length unit
        // (units.length) or a scale.
        public static bool GivesUnits(Dictionary<string, object> root)
        {
            return root != null && root.TryGetValue("header", out object h) && h is Dictionary<string, object> header &&
                   (header.ContainsKey("length_unit") || header.ContainsKey("scale"));
        }

        // header.units, filling the internal *_unit fields; returns the angle
        // unit's size in radians.
        private static double ReadUnits(Dictionary<string, object> header, string where, bool time, bool energy)
        {
            double radiansPerAngle = Math.PI / 180.0;
            if (!header.TryGetValue("units", out object u) || u == null)
                return radiansPerAngle;
            if (!(u is Dictionary<string, object> units))
                throw new FormatException(where + ": \"units\" must be an object, e.g. {\"length\": \"mm\"}");
            foreach (var kv in units)
            {
                if (!(kv.Value is string s))
                    throw new FormatException(where + ": units." + kv.Key + " must be a name, e.g. \"mm\"");
                switch (kv.Key)
                {
                    case "length": header["length_unit"] = s; break;
                    case "time" when time: header["time_unit"] = s; break;
                    case "energy" when energy: header["energy_unit"] = s; break;
                    case "angle":
                        // (a name VIRTUE doesn't know: radians)
                        string a = s.Trim().ToLowerInvariant();
                        radiansPerAngle = a == "deg" || a == "degree" || a == "degrees" ? Math.PI / 180.0 : 1.0;
                        break;
                    default:
                        throw new FormatException(where + ": unknown unit \"" + kv.Key + "\"");
                }
            }
            return radiansPerAngle;
        }

        // "color": "#rrggbb", "#rrggbbaa" or [r, g, b, a] (0..1) -> color_rgba.
        // An event object's (formulas: true) list may hold formulas of t
        // instead of numbers: the list goes on as color_formula for EventFile
        // to compile, and color_rgba gets 1 in their place (0.5 for alpha, so
        // a material that fades is made see-through).
        private static void ReadColor(Dictionary<string, object> obj, string where, bool formulas = false)
        {
            if (!obj.TryGetValue("color", out object c)) return;
            obj.Remove("color");
            // (the whole colour keyed, {"keys": [[t, r, g, b(, a)], ...]}: read
            // as one keyed channel each, as [{"keys": [[t, r], ...]}, ...])
            if (formulas && VirtueCore.Events.Keyframes.Is(c)) c = ColorKeyChannels((Dictionary<string, object>)c, where);
            if (c is List<object> list)
            {
                if (list.Count != 4 && list.Count != 3)
                    throw new FormatException(where + ": \"color\" needs [r, g, b, a] (0 to 1) or \"#rrggbb\"");
                bool changes = false;
                foreach (object x in list)
                {
                    if ((x is string || VirtueCore.Events.Keyframes.Is(x)) && formulas) changes = true;
                    else if (!(x is double))
                        throw new FormatException(where + (formulas ? ": \"color\" values must be numbers or formulas of t"
                                                                    : ": \"color\" values must be numbers (models don't change: formulas of t are for event objects)"));
                }
                if (changes)
                {
                    var numbers = new List<object>();
                    foreach (object x in list) numbers.Add(x is double ? x : numbers.Count == 3 ? 0.5 : 1.0);
                    if (numbers.Count == 3) numbers.Add(1.0);
                    obj["color_rgba"] = numbers;
                    obj["color_formula"] = list;
                    return;
                }
                // (the same list: a default's is shared by every object using it)
                obj["color_rgba"] = list.Count == 4 ? list : new List<object>(list) { 1.0 };
                return;
            }
            if (c is string s)
            {
                string hex = s.Trim();
                if (hex.StartsWith("#")) hex = hex.Substring(1);
                if ((hex.Length == 6 || hex.Length == 8) &&
                    uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint value))
                {
                    if (hex.Length == 6) value = (value << 8) | 0xFF;
                    obj["color_rgba"] = new List<object>
                    {
                        ((value >> 24) & 0xFF) / 255.0, ((value >> 16) & 0xFF) / 255.0,
                        ((value >> 8) & 0xFF) / 255.0, (value & 0xFF) / 255.0
                    };
                    return;
                }
            }
            throw new FormatException(where + ": \"color\" must be \"#rrggbb\", \"#rrggbbaa\" or [r, g, b, a]");
        }

        private static List<object> ColorKeyChannels(Dictionary<string, object> keyed, string where)
        {
            if (!(keyed["keys"] is List<object> rows) || rows.Count == 0)
                throw new FormatException(where + ": \"color\" keys must be [[t, r, g, b, a], ...]");
            int width = rows[0] is List<object> r0 ? r0.Count - 1 : 0;
            if (width != 3 && width != 4)
                throw new FormatException(where + ": \"color\" keys must be [t, r, g, b] or [t, r, g, b, a]");
            var channels = new List<object>(4);
            for (int k = 0; k < width; k++)
            {
                var one = new List<object>(rows.Count);
                foreach (object r in rows)
                {
                    if (!(r is List<object> row) || row.Count != width + 1)
                        throw new FormatException(where + ": every \"color\" key needs the same " + (width + 1) + " numbers");
                    one.Add(new List<object> { row[0], row[k + 1] });
                }
                var channel = new Dictionary<string, object>();
                foreach (var kv in keyed) if (kv.Key != "keys") channel[kv.Key] = kv.Value;
                channel["keys"] = one;
                channels.Add(channel);
            }
            if (width == 3) channels.Add(1.0);
            return channels;
        }

        private static void Rename(Dictionary<string, object> obj, string from, string to)
        {
            if (obj.TryGetValue(from, out object v)) { obj.Remove(from); obj[to] = v; }
        }

        // An angle field in the file's unit -> internal name in radians
        // (toDegrees: in degrees).
        private static void Angles(Dictionary<string, object> obj, string from, string to, double radiansPerUnit,
            bool toDegrees, string where)
        {
            if (!obj.TryGetValue(from, out object v)) return;
            obj.Remove(from);
            double f = toDegrees ? radiansPerUnit * 180.0 / Math.PI : radiansPerUnit;
            if (v is double d) { obj[to] = d * f; return; }
            if (v is List<object> list)
            {
                var o = new List<object>();
                foreach (object x in list)
                {
                    if (!(x is double n)) throw new FormatException(where + ": \"" + from + "\" values must be numbers");
                    o.Add(n * f);
                }
                obj[to] = o;
                return;
            }
            throw new FormatException(where + ": \"" + from + "\" must be a number or a list of numbers");
        }

        // header.defaults: fills in what each object doesn't give itself.
        private static void Fill(Dictionary<string, object> obj, Dictionary<string, object> defaults)
        {
            if (defaults == null) return;
            foreach (var kv in defaults)
                if (!obj.ContainsKey(kv.Key))
                    obj[kv.Key] = kv.Value;
        }

        private static Dictionary<string, object> Section(Dictionary<string, object> parent, string key, string where)
        {
            if (!parent.TryGetValue(key, out object v) || v == null) return null;
            if (!(v is Dictionary<string, object> d))
                throw new FormatException(where + ": \"" + key + "\" must be an object");
            return d;
        }

        // ----------------------------------------------------------------- events

        public static readonly string[] EventObjectTypes =
            { "hits", "clusters", "tracks", "particles", "jets", "blocks", "hexahedrons", "lines" };

        // A time at which "time": t objects that never vanish are said to end.
        public const double Forever = 1e30;

        public static void NormalizeEvents(Dictionary<string, object> root)
        {
            Dictionary<string, object> header = Header(root);
            RequireVersion(header);
            // (a translated scene's members may carry a path_offset: SceneFormat sets it)
            fromScene = root.Remove(SceneFormat.Translated);
            HadFormulas = false;
            Reject(header, "header", "length_unit", "time_unit", "energy_unit", "tracker_settings",
                "time_before", "time_after", "speed", "show_time", "experiment");
            double rad = ReadUnits(header, "header", true, true);

            Dictionary<string, object> playback = Section(header, "playback", "header");
            if (playback != null)
            {
                foreach (var kv in playback)
                {
                    if (kv.Key != "time_before" && kv.Key != "time_after" && kv.Key != "speed" && kv.Key != "show_time")
                        throw new FormatException("header: unknown playback setting \"" + kv.Key + "\"");
                    header[kv.Key] = kv.Value;
                }
                header.Remove("playback");
            }

            Dictionary<string, object> defaults = Section(header, "defaults", "header");
            var typeDefaults = new Dictionary<string, Dictionary<string, object>>();
            if (defaults != null)
                foreach (var kv in defaults)
                {
                    if (Array.IndexOf(EventObjectTypes, kv.Key) < 0)
                        throw new FormatException("header: defaults for unknown object type \"" + kv.Key + "\"");
                    typeDefaults[kv.Key] = Section(defaults, kv.Key, "header.defaults");
                }
            header.Remove("defaults");
            foreach (var kv in typeDefaults)
            {
                if (kv.Value != null && kv.Value.ContainsKey("collection"))
                    throw new FormatException("header.defaults." + kv.Key + ": \"collection\" can only be set on an object");
                if (kv.Value != null) NoPathOffset(kv.Value, "header.defaults." + kv.Key);
            }
            Dictionary<string, object> collections = Collections(header);

            NormalizeObjectLists(header, "header", typeDefaults, rad, collections);

            if (root.TryGetValue("events", out object ev) && ev is List<object> events)
            {
                for (int i = 0; i < events.Count; i++)
                {
                    if (!(events[i] is Dictionary<string, object> evt)) continue;
                    string where = "event " + i;
                    Reject(evt, where, "event_data");
                    var data = new Dictionary<string, object>();
                    if (evt.TryGetValue("info_text", out object info)) { data["info_text"] = info; evt.Remove("info_text"); }
                    if (evt.TryGetValue("hud_json", out object hud)) { data["hud_json"] = hud; evt.Remove("hud_json"); }
                    // (a scene's camera and overrides: SceneFormat.SceneViewStrings)
                    foreach (string sv in new[] { "camera_json", "transition_json", "override_show", "override_outline_on", "override_outline_off", "override_label_show" })
                        if (evt.TryGetValue(sv, out object svv)) { data[sv] = svv; evt.Remove(sv); }
                    if (evt.TryGetValue("energy_scale", out object es)) { data["energy_scale"] = es; evt.Remove("energy_scale"); }
                    if (evt.TryGetValue("loop", out object lp))
                    {
                        if (!(lp is bool)) throw new FormatException(where + ": \"loop\" must be true or false");
                        data["loop"] = lp; evt.Remove("loop");
                    }
                    // The event's own playback: any of the header's settings,
                    // for this event only (what it leaves out, the header's).
                    Dictionary<string, object> own = Section(evt, "playback", where);
                    if (own != null)
                    {
                        foreach (var kv in own)
                        {
                            switch (kv.Key)
                            {
                                case "time_before": case "time_after": case "speed":
                                    if (!(kv.Value is double v) || v < 0)
                                        throw new FormatException(where + ": playback." + kv.Key + " must be a number, 0 or more");
                                    data[kv.Key] = v;
                                    break;
                                case "show_time":
                                    if (!(kv.Value is bool b))
                                        throw new FormatException(where + ": playback.show_time must be true or false");
                                    data["show_time"] = b ? 1.0 : 0.0;
                                    break;
                                default:
                                    throw new FormatException(where + ": unknown playback setting \"" + kv.Key + "\"");
                            }
                        }
                        evt.Remove("playback");
                    }
                    // The event's own units and scale (a scene's, from
                    // SceneFormat): its objects are in them.
                    double evRad = rad;
                    if (evt.TryGetValue("units", out object eu))
                    {
                        var own2 = new Dictionary<string, object> { { "units", eu } };
                        evRad = ReadUnits(own2, where, true, true);
                        data["length_unit"] = own2.TryGetValue("length_unit", out object lu) ? lu : header.TryGetValue("length_unit", out object hl) ? hl : "mm";
                        data["time_unit"] = own2.TryGetValue("time_unit", out object tu) ? tu : header.TryGetValue("time_unit", out object ht) ? ht : "ns";
                        data["energy_unit"] = own2.TryGetValue("energy_unit", out object enu) ? enu : header.TryGetValue("energy_unit", out object he) ? he : "GeV";
                        evt.Remove("units");
                    }
                    if (evt.TryGetValue("scale", out object esc))
                    {
                        if (!(esc is double sd) || !(sd > 0) || double.IsInfinity(sd))
                            throw new FormatException(where + ": \"scale\" must be a number above 0");
                        data["scale"] = sd;
                        evt.Remove("scale");
                    }
                    if (data.Count > 0) evt["event_data"] = data;
                    NormalizeObjectLists(evt, where, typeDefaults, evRad, collections);
                }
            }
        }

        private static void NormalizeObjectLists(Dictionary<string, object> owner, string where,
            Dictionary<string, Dictionary<string, object>> defaults, double rad, Dictionary<string, object> collections)
        {
            foreach (string type in EventObjectTypes)
            {
                if (!owner.TryGetValue(type, out object lv) || lv == null) continue;
                if (!(lv is List<object> list))
                    throw new FormatException(where + ": \"" + type + "\" must be a list");
                defaults.TryGetValue(type, out Dictionary<string, object> d);
                string single = type == "hexahedrons" ? "hexahedron" : type.TrimEnd('s');
                // (a list with no collection in it is normalized in place)
                List<object> placed = null;
                for (int j = 0; j < list.Count; j++)
                {
                    if (!(list[j] is Dictionary<string, object> obj)) { placed?.Add(list[j]); continue; }
                    string at = where + ", " + single + " " + j;
                    Reject(obj, at, "shape");
                    NoPathOffset(obj, at);
                    if (!obj.ContainsKey("collection"))
                    {
                        NormalizeEventObject(obj, type, at, d, rad);
                        placed?.Add(obj);
                        continue;
                    }
                    if (placed == null) placed = list.GetRange(0, j);
                    string name = CollectionName(obj, at);
                    if (collections == null || !collections.ContainsKey(name))
                        throw new FormatException(at + ": no collection named \"" + name + "\" in header.collections");
                    foreach (Dictionary<string, object> member in Expand(obj, collections, at, rad, 0))
                    {
                        NormalizeEventObject(member, type, at + " (collection \"" + name + "\")", d, rad);
                        placed.Add(member);
                    }
                }
                if (placed != null) owner[type] = placed;
            }
        }

        private static readonly HashSet<string> OldObjectFields = new HashSet<string>
        {
            "color_rgba", "time_ns", "duration_ns", "angle_rad", "R_rad", "euler_angles_deg",
            "B_field_T", "vertex", "ip", "segment_ns", "segment_time", "opacity"
        };

        private static void NormalizeEventObject(Dictionary<string, object> obj, string type, string where,
            Dictionary<string, object> defaults, double rad)
        {
            // (an included scene's object, in its own file's angle unit)
            if (obj.TryGetValue(SceneFormat.IncludeRad, out object ir) && ir is double ird)
            {
                rad = ird;
                obj.Remove(SceneFormat.IncludeRad);
            }
            // (after the defaults, which may have brought an old name in)
            Fill(obj, defaults);
            foreach (string key in obj.Keys)
                if (OldObjectFields.Contains(key))
                    Reject(obj, where, key);

            ReadGlow(obj, where, type == "particles" || type == "hits" || type == "tracks" || type == "lines" ||
                                 (type == "hexahedrons" && obj.ContainsKey("spheroid_size")), true);
            ReadFormulaFields(obj, type, where, rad);
            ReadColor(obj, where, true);
            Angles(obj, "angles", "angle_rad", rad, false, where);
            Angles(obj, "R", "R_rad", rad, false, where);
            Angles(obj, "rotation", "euler_angles_deg", rad, true, where);
            Rename(obj, "B_field", "B_field_T");

            if (obj.TryGetValue("path", out object path) && !(path is Dictionary<string, object>))
                throw new FormatException(where + ": \"path\" must be one {\"x\", \"y\", \"z\"} object (give each piece its own " +
                    (type == "tracks" ? "track" : "particle") + ")");
            if (path is Dictionary<string, object> piece)
                Reject(piece, where + ", path", "from");

            obj.TryGetValue("time", out object time);
            switch (type)
            {
                case "tracks":
                    if (!(time is List<object> tr && tr.Count == 2 && tr[0] is double ts && tr[1] is double te))
                        throw new FormatException(where + ": a track needs \"time\": [start, end]");
                    if (te < ts) throw new FormatException(where + ": its time ends before it starts");
                    Rename(obj, "position", "vertex");
                    // A helix is drawn for local time 0..[1] from its start.
                    if (!obj.ContainsKey("path")) obj["time"] = new List<object> { ts, te - ts };
                    break;

                case "particles":
                    if (time is double tp) obj["time"] = new List<object> { tp, Forever };
                    else if (!(time is List<object> pr && pr.Count == 2 && pr[0] is double && pr[1] is double))
                        throw new FormatException(where + ": a particle needs \"time\": a start, or [start, end]");
                    Rename(obj, "position", "vertex");
                    break;

                case "lines":
                    NormalizeLine(obj, where);
                    break;

                case "jets":
                    Rename(obj, "position", "vertex");
                    goto default;

                default:
                    if (time is List<object> r)
                    {
                        if (r.Count != 2 || !(r[0] is double s) || !(r[1] is double e))
                            throw new FormatException(where + ": \"time\" must be a time or [start, end]");
                        if (e < s) throw new FormatException(where + ": its time ends before it starts");
                        obj["time"] = s;
                        obj["time_end"] = e;
                    }
                    else if (time != null && !(time is double))
                        throw new FormatException(where + ": \"time\" must be a time or [start, end]");
                    break;
            }
        }

        // The fields of each event object that may be formulas of t, as a
        // colour may (besides "color", and the paths).
        public static readonly Dictionary<string, string[]> FormulaFields = new Dictionary<string, string[]>
        {
            { "hits", new[] { "position", "size", "glow", "name_position" } },
            { "particles", new[] { "size", "glow", "name_position" } },
            { "blocks", new[] { "position", "size", "rotation", "name_position" } },
            { "hexahedrons", new[] { "position", "rotation", "corners", "profile_zr", "arc", "spheroid_size", "glow", "name_position" } },
            { "clusters", new[] { "position", "length", "granularity", "rotation", "name_position" } },
            { "jets", new[] { "position", "length", "angles", "R", "name_position" } },
            { "tracks", new[] { "width", "glow", "name_position" } },
            { "lines", new[] { "thickness", "glow", "name_position" } },
        };

        // Set while normalizing a file that has a field given as a formula,
        // so the reader knows to compile them.
        [ThreadStatic] public static bool HadFormulas;

        // A field given as a formula of t (or a list holding some): the file's
        // value goes on, by the field's file name, in the object's "formulas"
        // for EventFile to compile, and the field itself gets 1 in each
        // formula's place, until EventFile puts its value at the start there.
        // An angle's formula gives the file's angle unit: "formula_angles"
        // keeps radians per unit.
        private static void ReadFormulaFields(Dictionary<string, object> obj, string type, string where, double rad)
        {
            if (!FormulaFields.TryGetValue(type, out string[] fields)) return;
            Dictionary<string, object> formulas = null;
            // (keyframes, {"keys": [[t, ...], ...]}, read as formulas: the
            // whole value keyed, or values in its list)
            const bool keys = true;
            foreach (string key in fields)
            {
                if (!obj.TryGetValue(key, out object v)) continue;
                if (v is string)
                {
                    (formulas ??= new Dictionary<string, object>())[key] = new List<object> { v };
                    obj[key] = 1.0;
                }
                else if (keys && VirtueCore.Events.Keyframes.Is(v))
                {
                    // (the whole value keyed: its keys' values in place of the numbers)
                    var rows = ((Dictionary<string, object>)v)["keys"] as List<object>;
                    int w = rows != null && rows.Count > 0 && rows[0] is List<object> r0 ? r0.Count - 1 : 1;
                    (formulas ??= new Dictionary<string, object>())[key] = v;
                    var ones = new List<object>(w);
                    for (int k = 0; k < w; k++) ones.Add(1.0);
                    obj[key] = w == 1 ? (object)1.0 : ones;
                }
                else if (v is List<object> list && list.Exists(x => x is string || (keys && VirtueCore.Events.Keyframes.Is(x))))
                {
                    foreach (object x in list)
                        if (!(x is string) && !(x is double) && !(keys && VirtueCore.Events.Keyframes.Is(x)))
                            throw new FormatException(where + ": \"" + key + "\" values must be numbers, formulas of t or keyframes");
                    (formulas ??= new Dictionary<string, object>())[key] = list;
                    obj[key] = list.ConvertAll(x => x is double ? x : (object)1.0);
                }
            }
            if (formulas == null) return;
            obj["formulas"] = formulas;
            obj["formula_angles"] = rad;
            HadFormulas = true;
        }

        // A line's two ends are each a point [x, y, z] or a path {"x", "y",
        // "z"}. If either is a path the line moves: both ends then go into
        // start_path and end_path (EventFile reads those), and its time is
        // always a range, the whole event when the file gives none.
        private static void NormalizeLine(Dictionary<string, object> obj, string where)
        {
            bool moves = false;
            foreach (string key in new[] { "start", "end" })
            {
                obj.TryGetValue(key, out object v);
                bool point = v is List<object> list && list.Count == 3 && list.TrueForAll(x => x is double);
                if (v is Dictionary<string, object> path) { Reject(path, where + ", " + key, "from"); moves = true; }
                else if (!point)
                    throw new FormatException(where + ": needs \"" + key + "\", a point [x, y, z] or a path {\"x\", \"y\", \"z\"}");
            }
            if (obj.ContainsKey("path"))
                throw new FormatException(where + ": a line's paths go in \"start\" and \"end\", one for each end");
            // (a bent curve's points between its ends, from SceneFormat: drawn
            // through them as a moving line, even when none of them moves)
            List<object> middle = null;
            if (obj.TryGetValue("middle", out object mv))
            {
                middle = mv as List<object>;
                if (middle == null) throw new FormatException(where + ": \"middle\" must be a list of points or paths");
                for (int i = 0; i < middle.Count; i++)
                {
                    object v = middle[i];
                    if (v is List<object> p && p.Count == 3 && p.TrueForAll(x => x is double))
                        middle[i] = new Dictionary<string, object> { { "x", p[0] }, { "y", p[1] }, { "z", p[2] } };
                    else if (v is Dictionary<string, object> path) Reject(path, where + ", middle " + i, "from");
                    else throw new FormatException(where + ": \"middle\" must be a list of points or paths");
                }
                obj.Remove("middle");
                if (middle.Count > 0) { obj["middle_paths"] = middle; moves = true; }
            }

            obj.TryGetValue("time", out object time);
            if (time is List<object> r)
            {
                if (r.Count != 2 || !(r[0] is double s) || !(r[1] is double e))
                    throw new FormatException(where + ": \"time\" must be a time or [start, end]");
                if (e < s) throw new FormatException(where + ": its time ends before it starts");
                obj["time"] = s;
                obj["time_end"] = e;
            }
            else if (time != null && !(time is double))
                throw new FormatException(where + ": \"time\" must be a time or [start, end]");
            if (!moves) return;

            if (time == null) obj["time"] = -Forever;
            if (!obj.ContainsKey("time_end")) obj["time_end"] = Forever;
            foreach (string key in new[] { "start", "end" })
            {
                object v = obj[key];
                if (v is List<object> p)
                    v = new Dictionary<string, object> { { "x", p[0] }, { "y", p[1] }, { "z", p[2] } };
                obj.Remove(key);
                obj[key + "_path"] = v;
            }
        }

        // ----------------------------------------------------------------- models

        public static void NormalizeModel(Dictionary<string, object> root)
        {
            Dictionary<string, object> header = Header(root);
            RequireVersion(header);
            Reject(header, "header", "length_unit", "detector");
            double rad = ReadUnits(header, "header", false, false);

            Dictionary<string, object> defaults = Section(header, "defaults", "header");
            Dictionary<string, object> groupDefaults = defaults != null ? Section(defaults, "groups", "header.defaults") : null;
            header.Remove("defaults");
            Dictionary<string, object> collections = Collections(header);

            // Only a component names its collection; its type comes from it or its collection.
            if (defaults != null)
                foreach (var kv in defaults)
                    if (kv.Key != "groups" && kv.Value is Dictionary<string, object> d)
                        NoShapeOrType(d, "header.defaults." + kv.Key, true);
            if (groupDefaults != null)
                foreach (var kv in groupDefaults)
                    if (kv.Value is Dictionary<string, object> d)
                        NoShapeOrType(d, "header.defaults.groups." + kv.Key, true);

            // (a scene file, read by SceneFormat: its objects come resolved,
            // each with the list position of the top-level object it is from)
            bool translated = root.Remove(SceneFormat.Translated);
            if (!(root.TryGetValue("components", out object cv) && cv is List<object> components)) return;
            // A component naming a collection becomes its members, in its
            // place; each keeps the component's list position (list_position,
            // what tours number parts by), so later numbers don't shift.
            var built = new List<object>(components.Count);
            for (int n = 0; n < components.Count; n++)
            {
                if (!(components[n] is Dictionary<string, object> c0)) { built.Add(components[n]); continue; }
                int i = translated && c0.TryGetValue("list_position", out object lp) && lp is double top ? (int)top : n;
                string where = translated ? "object " + i : "component " + i;
                Reject(c0, where, "color_rgba", "euler_angles_deg", "index", "shape");

                var parts = new List<Dictionary<string, object>>();
                if (c0.ContainsKey("collection"))
                {
                    string name = CollectionName(c0, where);
                    if (collections == null || !collections.ContainsKey(name))
                    {
                        // kept in the list (tours number parts by position), not drawn
                        object label = c0.TryGetValue("name", out object nv) && nv is string s && s != "" ? "\"" + s + "\"" : where;
                        c0.TryGetValue("group", out object keepGroup);
                        c0.TryGetValue("tags", out object keepTags);
                        c0.Clear();
                        if (nv is string) c0["name"] = nv;
                        if (keepGroup is string) c0["group"] = keepGroup;
                        if (keepTags is List<object>) c0["tags"] = keepTags;
                        c0["skip_reason"] = "Skipped " + label + ": no collection named \"" + name + "\" in header.collections.";
                        c0["type"] = "";
                        c0["index"] = (double)i;
                        c0["list_position"] = (double)i;
                        built.Add(c0);
                        continue;
                    }
                    parts.AddRange(Expand(c0, collections, where, rad, 0));
                }
                else parts.Add(c0);
                if (translated) c0.Remove("list_position");

                foreach (Dictionary<string, object> c in parts)
                {
                    NormalizeComponent(c, where, i, rad, defaults, groupDefaults);
                    built.Add(c);
                }
            }
            root["components"] = built;
        }

        // A component's own fields, after its collection's: then its group's
        // defaults, then its type's.
        private static void NormalizeComponent(Dictionary<string, object> c, string where, int i, double rad,
            Dictionary<string, object> defaults, Dictionary<string, object> groupDefaults)
        {
            {
                c["list_position"] = (double)i;
                if (c.TryGetValue("type", out object tv) && tv is string t0 && t0.Trim().ToLowerInvariant() == "sphereoid")
                    throw new FormatException(where + ": type \"sphereoid\" is now spelled \"spheroid\"");
                if (groupDefaults != null && c.TryGetValue("group", out object gv) && gv is string g &&
                    groupDefaults.TryGetValue(g.Trim(), out object gd) && gd is Dictionary<string, object> gdd)
                    Fill(c, gdd);
                if (defaults != null && c.TryGetValue("type", out object tv2) && tv2 is string type &&
                    defaults.TryGetValue(type.Trim(), out object td) && td is Dictionary<string, object> tdd)
                    Fill(c, tdd);
                Reject(c, where, "color_rgba", "euler_angles_deg", "index");

                string t3 = c.TryGetValue("type", out object tv3) && tv3 is string ts3 ? ts3.Trim().ToLowerInvariant() : "";
                ReadGlow(c, where, t3 == "spheroid" || t3 == "line");
                if (t3 == "spheroid")
                    c["type"] = "sphereoid";   // the geometry code's name for it
                // (a glow is round: its size can be one number, its diameter)
                if (c.TryGetValue("size", out object size) && size is double across)
                    c["size"] = new List<object> { across, across, across };
                ReadColor(c, where);
                Angles(c, "rotation", "euler_angles_deg", rad, true, where);
                // draw_order (internally "index"): by default the list position
                Rename(c, "draw_order", "index");
                if (!c.ContainsKey("index")) c["index"] = (double)i;
            }
        }

        // "glow": true (1), false (none) or one number from 0 (crisp) to 1
        // (soft), spheroids and curves only; on an event object also a
        // formula of t (its value kept within 0 to 1), which ReadFormulaFields
        // then takes. Written back as the number the classes read, -1 for
        // none (EventObject.glow, Components.glow).
        public const string GlowOnlyMessage = "glow is only for spheroids and curves";

        private static void ReadGlow(Dictionary<string, object> obj, string where, bool allowed, bool formula = false)
        {
            if (!obj.TryGetValue("glow", out object g)) return;
            double value;
            if (g is bool b) value = b ? 1.0 : -1.0;
            else if (g is double d && d >= 0.0 && d <= 1.0) value = d;
            else if (formula && (g is string || VirtueCore.Events.Keyframes.Is(g)))
            {
                if (!allowed) throw new FormatException(where + ": " + GlowOnlyMessage);
                return;
            }
            else throw new FormatException(where + ": \"glow\" must be true, false, a number from 0 to 1" +
                (formula ? " or a formula of t" : "") + " (one value)");
            if (!allowed) throw new FormatException(where + ": " + GlowOnlyMessage);
            obj["glow"] = value;
        }

        private static void NoShapeOrType(Dictionary<string, object> d, string where, bool noType)
        {
            Reject(d, where, "shape");
            if (d.ContainsKey("collection"))
                throw new FormatException(where + ": \"collection\" can only be set on a component");
            if (noType && d.ContainsKey("type"))
                throw new FormatException(where + ": \"type\" can only be set on a component or its collection");
        }

        // ------------------------------------------------------------ collections
        //
        // header.collections names reusable objects, in model and event files
        // alike: each is one object, or a list of them (its members). An
        // object (a component, or an event object of any type) that names
        // one with "collection" stands for its members, each placed relative
        // to it:
        //   - its own fields win over a member's (as over defaults), except
        //   - placement adds up: a member's position (or path) is taken from
        //     the object's position (or path), turned by its rotation, and
        //     the rotations combine; a line member's ends likewise;
        //   - params merge, the object's winning.
        // A member may itself name a collection (up to MaxDepth deep). In an
        // event file the members are objects of the list the object is in.

        private const int MaxDepth = 8;
        private static readonly string[] Placement = { "position", "rotation", "path", "start", "end", "params", "collection" };

        private static Dictionary<string, object> Collections(Dictionary<string, object> header)
        {
            Reject(header, "header", "shapes");
            Dictionary<string, object> collections = Section(header, "collections", "header");
            header.Remove("collections");
            if (collections == null) return null;
            foreach (var kv in collections)
            {
                bool ok = kv.Value is Dictionary<string, object> ||
                          (kv.Value is List<object> l && l.Count > 0 && l.TrueForAll(x => x is Dictionary<string, object>));
                if (!ok)
                    throw new FormatException("header.collections: \"" + kv.Key + "\" must be an object or a list of objects");
            }
            return collections;
        }

        private static string CollectionName(Dictionary<string, object> obj, string where)
        {
            if (!(obj["collection"] is string name) || name.Trim().Length == 0)
                throw new FormatException(where + ": \"collection\" must be a collection's name");
            return name.Trim();
        }

        // The members obj stands for, placed (obj names a known collection).
        private static List<Dictionary<string, object>> Expand(Dictionary<string, object> obj,
            Dictionary<string, object> collections, string where, double rad, int depth)
        {
            string name = CollectionName(obj, where);
            if (depth >= MaxDepth)
                throw new FormatException(where + ": collections nested more than " + MaxDepth + " deep (does \"" + name + "\" contain itself?)");
            if (!collections.TryGetValue(name, out object def))
                throw new FormatException(where + ": no collection named \"" + name + "\" in header.collections");

            var placed = new List<Dictionary<string, object>>();
            List<object> members = def is List<object> list ? list : new List<object> { def };
            for (int k = 0; k < members.Count; k++)
            {
                var member = (Dictionary<string, object>)Copy(members[k]);
                string at = where + " (collection \"" + name + "\"" + (members.Count > 1 ? ", member " + k : "") + ")";
                Reject(member, at, "shape");
                NoPathOffset(member, at);
                if (member.ContainsKey("collection"))
                    foreach (var inner in Expand(member, collections, at, rad, depth + 1))
                        placed.Add(Place(inner, obj, rad, at));
                else
                    placed.Add(Place(member, obj, rad, at));
            }
            return placed;
        }

        // A member (a fresh copy) placed relative to the object using it.
        private static Dictionary<string, object> Place(Dictionary<string, object> m, Dictionary<string, object> user,
            double rad, string where)
        {
            // (a member placed by an inner collection, placed again: its
            // shared path and offset become one path of its own)
            if (m.TryGetValue(PathOffset, out object inner))
            {
                m["path"] = AddPaths(m["path"], inner, where);
                m.Remove(PathOffset);
            }
            foreach (var kv in user)
                if (Array.IndexOf(Placement, kv.Key) < 0)
                    m[kv.Key] = kv.Value;

            if (user.TryGetValue("params", out object up) && up is Dictionary<string, object> ups)
            {
                var merged = m.TryGetValue("params", out object mp) && mp is Dictionary<string, object> mps
                    ? new Dictionary<string, object>(mps) : new Dictionary<string, object>();
                foreach (var kv in ups) merged[kv.Key] = kv.Value;
                m["params"] = merged;
            }

            // the object's turn, if it has one (null: none)
            Quaternion? turn = null;
            if (user.TryGetValue("rotation", out object ur))
            {
                if (!(Numbers(ur, 3) is double[] e))
                    throw new FormatException(where + ": a collection's object can't have a rotation that changes (a formula of t)");
                if (e[0] != 0 || e[1] != 0 || e[2] != 0)
                    turn = ToUnity(e, rad);
                if (m.TryGetValue("rotation", out object mr))
                {
                    if (!(Numbers(mr, 3) is double[] me))
                        throw new FormatException(where + ": a member turned by its collection's object can't have a rotation that changes");
                    m["rotation"] = turn.HasValue ? FromUnity(turn.Value * ToUnity(me, rad), rad) : mr;
                }
                else m["rotation"] = ur;
            }

            user.TryGetValue("position", out object upos);
            user.TryGetValue("path", out object upath);
            bool memberPlaced = m.ContainsKey("position") || m.ContainsKey("path");
            object offset = null;                          // the member's place, turned
            if (m.TryGetValue("path", out object mpath))
            {
                if (turn.HasValue) throw new FormatException(where + ": a member with a path can't be turned (its collection's object has a rotation)");
                offset = mpath;
                m.Remove("path");
            }
            else if (m.TryGetValue("position", out object mpos))
                offset = Turned(mpos, turn, where);
            m.Remove("position");

            object at = upath ?? upos;                     // the object's place
            bool line = m.ContainsKey("start") || m.ContainsKey("end");
            if (line) { if (memberPlaced) throw new FormatException(where + ": a line member has ends, not a position or path"); }
            else if (!memberPlaced) { if (upath != null) m["path"] = upath; else if (upos != null) m["position"] = upos; }
            else if (at == null) { if (offset is Dictionary<string, object>) m["path"] = offset; else m["position"] = offset; }
            else if (at is Dictionary<string, object> && Numbers(offset, 3) != null)
            {
                // A fixed step from the object's path: the members keep that
                // one path (EventFile compiles it once) and their steps.
                m["path"] = at;
                m[PathOffset] = offset;
            }
            else if (at is Dictionary<string, object> || offset is Dictionary<string, object>)
                m["path"] = AddPaths(at, offset, where);
            else
                m["position"] = AddPoints(at, offset, where);

            // a line member's ends follow the object's place and turn
            foreach (string end in new[] { "start", "end" })
            {
                if (!m.TryGetValue(end, out object e0)) continue;
                if (user.ContainsKey(end))
                    throw new FormatException(where + ": a line's ends come from its collection; the object using it gives a position (and rotation)");
                object turned = e0 is Dictionary<string, object> ? e0 : Turned(e0, turn, where);
                if (e0 is Dictionary<string, object> && turn.HasValue)
                    throw new FormatException(where + ": a line end with a path can't be turned (its collection's object has a rotation)");
                m[end] = at == null ? turned
                        : at is Dictionary<string, object> || turned is Dictionary<string, object> ? AddPaths(at, turned, where)
                        : AddPoints(at, turned, where);
            }
            if (!line)
            {
                if (user.TryGetValue("start", out object us)) m["start"] = us;
                if (user.TryGetValue("end", out object ue)) m["end"] = ue;
            }
            return m;
        }

        // Set by Place only: a member's fixed step [x, y, z] from the path it
        // shares with the others of its collection (see EventPath).
        public const string PathOffset = "path_offset";

        [ThreadStatic] private static bool fromScene;

        private static void NoPathOffset(Dictionary<string, object> obj, string where)
        {
            if (!fromScene && obj.ContainsKey(PathOffset))
                throw new FormatException(where + ": \"" + PathOffset + "\" isn't a file field (give a collection member a position instead)");
        }

        // [x, y, z] of plain numbers, or null (a formula among them, or not a list).
        private static double[] Numbers(object v, int n)
        {
            if (!(v is List<object> l) || l.Count != n) return null;
            var d = new double[n];
            for (int i = 0; i < n; i++) { if (!(l[i] is double x)) return null; d[i] = x; }
            return d;
        }

        // VIRTUE mirrors x when it builds a scene: a file's rotation (x, y, z)
        // is Unity's Euler(x, -y, z) and a point (x, y, z) is (-x, y, z).
        private static Quaternion ToUnity(double[] e, double rad)
        {
            double f = rad * 180.0 / Math.PI;
            return Quaternion.Euler((float)(e[0] * f), (float)(-e[1] * f), (float)(e[2] * f));
        }

        private static List<object> FromUnity(Quaternion q, double rad)
        {
            Vector3 v = q.eulerAngles;
            double f = Math.PI / 180.0 / rad;
            return new List<object> { Tidy(v.x * f), Tidy(-v.y * f), Tidy(v.z * f) };
        }

        private static double Tidy(double x) => Math.Round(x, 6);

        // A member's position, turned by its object's rotation.
        private static object Turned(object pos, Quaternion? turn, string where)
        {
            if (!turn.HasValue) return pos;
            if (!(Numbers(pos, 3) is double[] p))
                throw new FormatException(where + ": a member's position that changes (a formula of t) can't be turned (its collection's object has a rotation)");
            Vector3 r = turn.Value * new Vector3((float)-p[0], (float)p[1], (float)p[2]);
            return new List<object> { Tidy(-r.x), Tidy(r.y), Tidy(r.z) };
        }

        private static List<object> AddPoints(object a, object b, string where)
        {
            if (!(a is List<object> la) || la.Count != 3 || !(b is List<object> lb) || lb.Count != 3)
                throw new FormatException(where + ": a position must be [x, y, z]");
            var sum = new List<object>(3);
            for (int i = 0; i < 3; i++) sum.Add(Add(la[i], lb[i]));
            return sum;
        }

        // A path ({x, y, z} formulas) plus a path or a point.
        private static Dictionary<string, object> AddPaths(object a, object b, string where)
        {
            var sum = new Dictionary<string, object>();
            string[] axes = { "x", "y", "z" };
            for (int i = 0; i < 3; i++)
                sum[axes[i]] = Add(Axis(a, i, axes[i], where), Axis(b, i, axes[i], where));
            return sum;
        }

        private static object Axis(object place, int i, string axis, string where)
        {
            if (place is Dictionary<string, object> path)
            {
                if (path.ContainsKey("from")) Reject(path, where + ", path", "from");
                return path.TryGetValue(axis, out object v) ? v : 0.0;
            }
            if (place is List<object> p && p.Count == 3) return p[i];
            throw new FormatException(where + ": a position must be [x, y, z] and a path {\"x\", \"y\", \"z\"}");
        }

        // Two numbers or formulas of t, added.
        private static object Add(object a, object b)
        {
            if (a is double x && b is double y) return x + y;
            if (b is double y0 && y0 == 0) return a;
            if (a is double x0 && x0 == 0) return b;
            string sa = a is double da ? da.ToString("R", CultureInfo.InvariantCulture) : "(" + a + ")";
            if (b is double db)
                return sa + (db < 0 ? "-" : "+") + Math.Abs(db).ToString("R", CultureInfo.InvariantCulture);
            return sa + "+(" + b + ")";
        }

        private static object Copy(object v)
        {
            if (v is Dictionary<string, object> d)
            {
                var c = new Dictionary<string, object>(d.Count);
                foreach (var kv in d) c[kv.Key] = Copy(kv.Value);
                return c;
            }
            if (v is List<object> l) return l.ConvertAll(Copy);
            return v;
        }
        // ------------------------------------------------------------------ tours

        public static void NormalizeTour(Dictionary<string, object> root)
        {
            Dictionary<string, object> header = Header(root);
            RequireVersion(header);
            Reject(header, "header", "events_file");
            Rename(header, "event_file", "events_file");

            double metresPerUnit = 1.0;
            Dictionary<string, object> units = Section(header, "units", "header");
            if (units != null)
            {
                foreach (var kv in units)
                {
                    if (kv.Key != "length")
                        throw new FormatException("header: a tour's \"units\" only has \"length\"");
                    if (!(kv.Value is string s))
                        throw new FormatException("header: units.length must be a name, e.g. \"m\"");
                    metresPerUnit = VirtueCore.Events.EventHeaderMath.LengthUnitToScale(s);
                }
                header.Remove("units");
            }
            header["length_scale"] = metresPerUnit;

            // header.defaults: scene fields every scene gets unless it sets them.
            // Inside an object (model, event, camera, text) key by key, and
            // only for an object the scene has: a scene with no "event" still
            // shows none, one with no "camera" still uses the default view.
            Dictionary<string, object> defaults = Section(header, "defaults", "header");
            header.Remove("defaults");
            if (defaults != null)
            {
                Reject(defaults, "header.defaults", "model_settings", "event_settings", "camera_settings");
                if (defaults.TryGetValue("model", out object dm) && dm is Dictionary<string, object> dmd)
                    Reject(dmd, "header.defaults.model", "all_components");
            }

            if (!(root.TryGetValue("scenes", out object sv) && sv is List<object> scenes)) return;
            for (int i = 0; i < scenes.Count; i++)
            {
                if (!(scenes[i] is Dictionary<string, object> scene)) continue;
                string where = "scene " + i;
                Reject(scene, where, "model_settings", "event_settings", "camera_settings");
                if (defaults != null)
                    foreach (var kv in defaults)
                    {
                        if (kv.Value is Dictionary<string, object> inner)
                        {
                            if (scene.TryGetValue(kv.Key, out object own) && own is Dictionary<string, object> ownd)
                                Fill(ownd, inner);
                        }
                        else if (!scene.ContainsKey(kv.Key))
                            scene[kv.Key] = kv.Value;
                    }

                Dictionary<string, object> model = Section(scene, "model", where);
                if (model != null)
                {
                    Reject(model, where + ", model", "all_components");
                    if (model.TryGetValue("components", out object comps) && comps is string all &&
                        all.Trim().ToLowerInvariant() == "all")
                    {
                        model.Remove("components");
                        model["all_components"] = true;
                    }
                }
                Rename(scene, "model", "model_settings");
                Rename(scene, "event", "event_settings");
                Rename(scene, "camera", "camera_settings");
            }
        }
    }
}
