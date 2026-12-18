using System;
using System.Collections.Generic;
using System.Globalization;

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
                        string a = s.Trim().ToLowerInvariant();
                        if (a == "deg" || a == "degree" || a == "degrees") radiansPerAngle = Math.PI / 180.0;
                        else if (a == "rad" || a == "radian" || a == "radians") radiansPerAngle = 1.0;
                        else throw new FormatException(where + ": units.angle must be \"deg\" or \"rad\"");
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
            if (c is List<object> list)
            {
                if (list.Count != 4 && list.Count != 3)
                    throw new FormatException(where + ": \"color\" needs [r, g, b, a] (0 to 1) or \"#rrggbb\"");
                bool changes = false;
                foreach (object x in list)
                {
                    if (x is string && formulas) changes = true;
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

            NormalizeObjectLists(header, "header", typeDefaults, rad);

            if (root.TryGetValue("events", out object ev) && ev is List<object> events)
            {
                for (int i = 0; i < events.Count; i++)
                {
                    if (!(events[i] is Dictionary<string, object> evt)) continue;
                    string where = "event " + i;
                    Reject(evt, where, "event_data");
                    var data = new Dictionary<string, object>();
                    if (evt.TryGetValue("info_text", out object info)) { data["info_text"] = info; evt.Remove("info_text"); }
                    if (evt.TryGetValue("energy_scale", out object es)) { data["energy_scale"] = es; evt.Remove("energy_scale"); }
                    if (data.Count > 0) evt["event_data"] = data;
                    NormalizeObjectLists(evt, where, typeDefaults, rad);
                }
            }
        }

        private static void NormalizeObjectLists(Dictionary<string, object> owner, string where,
            Dictionary<string, Dictionary<string, object>> defaults, double rad)
        {
            foreach (string type in EventObjectTypes)
            {
                if (!owner.TryGetValue(type, out object lv) || lv == null) continue;
                if (!(lv is List<object> list))
                    throw new FormatException(where + ": \"" + type + "\" must be a list");
                defaults.TryGetValue(type, out Dictionary<string, object> d);
                string single = type == "hexahedrons" ? "hexahedron" : type.TrimEnd('s');
                for (int j = 0; j < list.Count; j++)
                    if (list[j] is Dictionary<string, object> obj)
                        NormalizeEventObject(obj, type, where + ", " + single + " " + j, d, rad);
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
            // (after the defaults, which may have brought an old name in)
            Fill(obj, defaults);
            foreach (string key in obj.Keys)
                if (OldObjectFields.Contains(key))
                    Reject(obj, where, key);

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
            { "hits", new[] { "position", "size" } },
            { "particles", new[] { "size" } },
            { "blocks", new[] { "position", "size", "rotation" } },
            { "hexahedrons", new[] { "position", "rotation" } },
            { "clusters", new[] { "position", "length", "granularity" } },
            { "jets", new[] { "position", "length", "angles", "R" } },
            { "tracks", new[] { "width" } },
            { "lines", new[] { "thickness" } },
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
            foreach (string key in fields)
            {
                if (!obj.TryGetValue(key, out object v)) continue;
                if (v is string)
                {
                    (formulas ??= new Dictionary<string, object>())[key] = new List<object> { v };
                    obj[key] = 1.0;
                }
                else if (v is List<object> list && list.Exists(x => x is string))
                {
                    foreach (object x in list)
                        if (!(x is string) && !(x is double))
                            throw new FormatException(where + ": \"" + key + "\" values must be numbers or formulas of t");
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
            Dictionary<string, object> shapes = Section(header, "shapes", "header");
            header.Remove("shapes");

            // Only a component names its shape; its type comes from it or its shape.
            if (defaults != null)
                foreach (var kv in defaults)
                    if (kv.Key != "groups" && kv.Value is Dictionary<string, object> d)
                        NoShapeOrType(d, "header.defaults." + kv.Key, true);
            if (groupDefaults != null)
                foreach (var kv in groupDefaults)
                    if (kv.Value is Dictionary<string, object> d)
                        NoShapeOrType(d, "header.defaults.groups." + kv.Key, true);
            if (shapes != null)
                foreach (var kv in shapes)
                {
                    if (!(kv.Value is Dictionary<string, object> d))
                        throw new FormatException("header.shapes: \"" + kv.Key + "\" must be an object");
                    NoShapeOrType(d, "header.shapes." + kv.Key, false);
                }

            if (!(root.TryGetValue("components", out object cv) && cv is List<object> components)) return;
            for (int i = 0; i < components.Count; i++)
            {
                if (!(components[i] is Dictionary<string, object> c)) continue;
                string where = "component " + i;
                Reject(c, where, "color_rgba", "euler_angles_deg", "index");

                // own field, then its shape, then its group's defaults, then its type's
                if (c.TryGetValue("shape", out object sv))
                {
                    c.Remove("shape");
                    string name = (sv as string ?? "").Trim();
                    if (shapes == null || !shapes.TryGetValue(name, out object sd))
                    {
                        // kept in the list (tours number parts by position), not drawn
                        object label = c.TryGetValue("name", out object nv) && nv is string s && s != "" ? "\"" + s + "\"" : where;
                        c.TryGetValue("group", out object keepGroup);
                        c.Clear();
                        if (nv is string) c["name"] = nv;
                        if (keepGroup is string) c["group"] = keepGroup;
                        c["skip_reason"] = "Skipped " + label + ": no shape named \"" + name + "\" in header.shapes.";
                        c["type"] = "";
                        c["index"] = (double)i;
                        continue;
                    }
                    Fill(c, (Dictionary<string, object>)sd);
                }
                if (c.TryGetValue("type", out object tv) && tv is string t0 && t0.Trim().ToLowerInvariant() == "sphereoid")
                    throw new FormatException(where + ": type \"sphereoid\" is now spelled \"spheroid\"");
                if (groupDefaults != null && c.TryGetValue("group", out object gv) && gv is string g &&
                    groupDefaults.TryGetValue(g.Trim(), out object gd) && gd is Dictionary<string, object> gdd)
                    Fill(c, gdd);
                if (defaults != null && c.TryGetValue("type", out object tv2) && tv2 is string type &&
                    defaults.TryGetValue(type.Trim(), out object td) && td is Dictionary<string, object> tdd)
                    Fill(c, tdd);
                Reject(c, where, "color_rgba", "euler_angles_deg", "index");

                if (c.TryGetValue("type", out object tv3) && tv3 is string t3 && t3.Trim().ToLowerInvariant() == "spheroid")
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

        private static void NoShapeOrType(Dictionary<string, object> d, string where, bool noType)
        {
            if (d.ContainsKey("shape"))
                throw new FormatException(where + ": \"shape\" can only be set on a component");
            if (noType && d.ContainsKey("type"))
                throw new FormatException(where + ": \"type\" can only be set on a component or its shape");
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
                    metresPerUnit = VirtueCore.Events.EventHeaderMath.LengthUnitToScale(s.ToLowerInvariant());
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
