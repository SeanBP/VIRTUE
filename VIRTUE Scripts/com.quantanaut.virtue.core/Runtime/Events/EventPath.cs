using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace VirtueCore.Events
{
    // The motion of an event particle, or the line of a path track, as
    // written in an event file:
    //
    //   "time": [-10, 0],                    // shown from start to end
    //   "params": { "R": 1500, "w": 0.3 },   // optional named constants
    //   "path": [                            // one piece, or a list of pieces
    //     { "x": "0", "y": "0", "z": "c*t" },
    //     { "from": 0, "x": "R*(1 - cos(w*t))", "y": "R*sin(w*t)", "z": "0.5*c*t" }
    //   ]
    //
    // x, y, z are formulas of the event time t (see PathExpression), in
    // the file's length unit and the same right-handed coordinates as hits
    // and blocks. Each piece takes over at its "from" time and runs until the
    // next piece's; the first piece starts at time[0] (its "from" may be
    // left out). All times are in the file's time_unit (ns by default;
    // "time_ns" is still read as an older name for "time"), and c is the
    // speed of light in the file's length unit per time unit.
    public sealed class EventPath
    {
        public double Start { get; }
        public double End { get; }

        private readonly double[] from;
        private readonly Core core;
        private readonly double ox, oy, oz;         // a collection member's step from the path it shares

        private EventPath(double start, double end, double[] from, Core core, double ox, double oy, double oz)
        {
            Start = start;
            End = end;
            this.from = from;
            this.core = core;
            this.ox = ox;
            this.oy = oy;
            this.oz = oz;
        }

        // The compiled formulas of a path, shared by every object with the
        // same pieces and constants (a collection's members, mostly): made
        // once per file, and when shared, worked out once per time.
        internal sealed class Core
        {
            public readonly Func<double, double>[] fx, fy, fz;
            public bool shared;
            private int lastPiece = -1;
            private double lastT, lastX, lastY, lastZ;

            public Core(Func<double, double>[] fx, Func<double, double>[] fy, Func<double, double>[] fz)
            {
                this.fx = fx;
                this.fy = fy;
                this.fz = fz;
            }

            public void At(int k, double t, out double x, out double y, out double z)
            {
                if (!shared)
                {
                    x = fx[k](t); y = fy[k](t); z = fz[k](t);
                    return;
                }
                // (members sit side by side, so the next asks for the same time)
                lock (this)
                {
                    if (k != lastPiece || t != lastT)
                    {
                        lastX = fx[k](t); lastY = fy[k](t); lastZ = fz[k](t);
                        lastPiece = k;
                        lastT = t;
                    }
                    x = lastX; y = lastY; z = lastZ;
                }
            }
        }

        // Compiled paths of one file, by their formulas and constants.
        public sealed class Cache
        {
            internal readonly Dictionary<PathKey, Core> cores = new Dictionary<PathKey, Core>(new PathKeys());
            internal readonly System.Text.StringBuilder key = new System.Text.StringBuilder();
            // (compiled colour channels, by their constants and formula: see ColorChannels)
            internal readonly Dictionary<string, Func<double, double>> channels = new Dictionary<string, Func<double, double>>();
            // (the last compiled path of each path object, with its constants)
            internal readonly Dictionary<object, (Dictionary<string, double> constants, Core core)> byPath =
                new Dictionary<object, (Dictionary<string, double>, Core)>(new ByReference());
        }

        // What a compiled path depends on: each piece's x, y and z (a formula's
        // text or a number) and the constants -- compared as they are, with no
        // text written out for them.
        internal readonly struct PathKey
        {
            public readonly object[] parts;
            public readonly Dictionary<string, double> constants;
            public readonly int hash;

            public PathKey(object[] parts, Dictionary<string, double> constants)
            {
                this.parts = parts;
                this.constants = constants;
                int h = parts.Length;
                foreach (object p in parts) h = h * 31 + p.GetHashCode();
                foreach (var kv in constants) h += kv.Key.GetHashCode() ^ kv.Value.GetHashCode();   // (in any order)
                hash = h;
            }
        }

        private sealed class PathKeys : IEqualityComparer<PathKey>
        {
            public bool Equals(PathKey a, PathKey b)
            {
                if (a.hash != b.hash || a.parts.Length != b.parts.Length) return false;
                for (int i = 0; i < a.parts.Length; i++)
                    if (!a.parts[i].Equals(b.parts[i])) return false;
                return Same(a.constants, b.constants);
            }
            public int GetHashCode(PathKey k) => k.hash;
        }

        private sealed class ByReference : IEqualityComparer<object>
        {
            public new bool Equals(object a, object b) => ReferenceEquals(a, b);
            public int GetHashCode(object o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
        }

        private static bool Same(Dictionary<string, double> a, Dictionary<string, double> b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a.Count != b.Count) return false;
            foreach (var kv in a)
                if (!b.TryGetValue(kv.Key, out double v) || !v.Equals(kv.Value)) return false;
            return true;
        }

        public bool Covers(double t) => t >= Start && t <= End;

        // Times where a new piece takes over (after the first), for sampling
        // a line exactly at its corners.
        public IEnumerable<double> PieceStarts
        {
            get { for (int i = 1; i < from.Length; i++) yield return from[i]; }
        }

        // The position at time t, in file coordinates (the file's length unit,
        // right-handed); false if a formula gives no number there (e.g. sqrt
        // of a negative).
        public bool TryEvaluate(double t, out Vector3 position)
        {
            int k = 0;
            for (int i = 1; i < from.Length; i++)
            {
                if (t >= from[i]) k = i;
                else break;
            }
            core.At(k, t, out double x, out double y, out double z);
            x += ox; y += oy; z += oz;
            position = new Vector3((float)x, (float)y, (float)z);
            return IsFinite(x) && IsFinite(y) && IsFinite(z);
        }

        private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);

        // Reads time, params and path from a particle's or track's JSON
        // object (as parsed by MiniJson). c is the speed of light in the
        // file's length unit per time unit. label names the object in error messages
        // ("event 3, track 12"). Returns null when the object has no "path".
        // With a cache, objects with the same formulas and constants share one
        // compiled path.
        public static EventPath FromJson(Dictionary<string, object> obj, double c, string label, Cache cache = null)
        {
            if (obj == null || !obj.TryGetValue("path", out object pathValue))
                return null;

            // "time", or its older name "time_ns".
            if ((!obj.TryGetValue("time", out object timeValue) && !obj.TryGetValue("time_ns", out timeValue)) ||
                !(timeValue is List<object> time) || time.Count != 2 ||
                !(time[0] is double start) || !(time[1] is double end))
                throw new FormatException(label + ": a path needs \"time\": [start, end]");
            if (end < start)
                throw new FormatException(label + ": its time ends before it starts");

            // Keyframes ({"keys": [[t, x, y, z], ...]}, see Keyframes)
            if (Keyframes.Is(pathValue))
            {
                Keyframes k = Keyframes.FromJson(pathValue, 3, label + ", position");
                var kc = new Core(new[] { k.Channel(0) }, new[] { k.Channel(1) }, new[] { k.Channel(2) });
                return new EventPath(start, end, new[] { start }, kc, 0, 0, 0);
            }

            Dictionary<string, double> constants = Constants(obj, c, label);

            List<object> pieces = pathValue is List<object> list ? list : new List<object> { pathValue };
            if (pieces.Count == 0)
                throw new FormatException(label + ": \"path\" has no pieces");
            int n = pieces.Count;
            var from = new double[n];

            double ox = 0, oy = 0, oz = 0;
            if (obj.TryGetValue(Shared.FileFormat.PathOffset, out object step))
            {
                if (!(step is List<object> s) || s.Count != 3 || !(s[0] is double sx) || !(s[1] is double sy) || !(s[2] is double sz))
                    throw new FormatException(label + ": a collection member's step must be [x, y, z]");
                ox = sx; oy = sy; oz = sz;
            }

#if VIRTUE_DEV
            long devT0 = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
            // (the same path object with the same constants -- a scene
            // collection's members -- found without writing out its key)
            PathKey? key = null;
            Core core = null;
            if (cache != null)
            {
                if (cache.byPath.TryGetValue(pathValue, out var seen) && Same(seen.constants, constants))
                    core = seen.core;
                else if ((key = Key(pieces, constants)) != null)
                    cache.cores.TryGetValue(key.Value, out core);
                if (core != null)
                {
                    core.shared = true;
                    cache.byPath[pathValue] = (constants, core);
                }
            }
#if VIRTUE_DEV
            long devT1 = System.Diagnostics.Stopwatch.GetTimestamp();
            DevKeyTicks += devT1 - devT0;
            DevPaths++;
            if (core == null) DevCompiled++;
#endif
            var fx = core == null ? new Func<double, double>[n] : null;
            var fy = core == null ? new Func<double, double>[n] : null;
            var fz = core == null ? new Func<double, double>[n] : null;
            for (int i = 0; i < n; i++)
            {
                string pieceLabel = n > 1 ? label + ", path piece " + i : label;
                if (!(pieces[i] is Dictionary<string, object> piece))
                    throw new FormatException(pieceLabel + ": each path piece must be an object with x, y and z");

                if (piece.TryGetValue("from", out object fromValue))
                {
                    if (!(fromValue is double f))
                        throw new FormatException(pieceLabel + ": \"from\" must be a time (a number)");
                    from[i] = f;
                }
                else if (i == 0)
                    from[i] = start;
                else
                    throw new FormatException(pieceLabel + ": needs \"from\", the time it takes over");

                if (i > 0 && from[i] <= from[i - 1])
                    throw new FormatException(pieceLabel + ": \"from\" must be later than the previous piece's");

                if (core != null) continue;
                // (TryEvaluate always works out x, y and z in turn at one time)
                var group = new PathExpression.Group();
                foreach (string axis in Axes)
                {
                    string text = FormulaText(piece, axis, pieceLabel);
                    try { group.Add(text, constants); }
                    catch (FormatException ex) { throw new FormatException(pieceLabel + ", " + axis + ": " + ex.Message); }
                }
                Func<double, double>[] f3 = group.Compile();
                fx[i] = f3[0];
                fy[i] = f3[1];
                fz[i] = f3[2];
            }
            // The first piece covers the start even if its "from" was later.
            from[0] = Math.Min(from[0], start);

            if (core == null)
            {
                core = new Core(fx, fy, fz);
                if (key != null)
                {
                    cache.cores[key.Value] = core;
                    cache.byPath[pathValue] = (constants, core);
                }
            }
#if VIRTUE_DEV
            DevCompileTicks += System.Diagnostics.Stopwatch.GetTimestamp() - devT1;
#endif
            return new EventPath(start, end, from, core, ox, oy, oz);
        }

#if VIRTUE_DEV
        // (load timing: EventFile logs and clears them)
        internal static long DevKeyTicks, DevCompileTicks, DevColorTicks, DevFormulaTicks, DevPaths, DevCompiled, DevFormulas, DevColors;
        internal static string DevReport()
        {
            double f = 1.0 / System.Diagnostics.Stopwatch.Frequency;
            string s = "paths " + DevPaths + " (compiled " + DevCompiled + "), key " + (DevKeyTicks * f).ToString("F2", CultureInfo.InvariantCulture) +
                       " s, compile " + (DevCompileTicks * f).ToString("F2", CultureInfo.InvariantCulture) + " s; color " + DevColors +
                       ", " + (DevColorTicks * f).ToString("F2", CultureInfo.InvariantCulture) + " s; field formulas " + DevFormulas +
                       ", " + (DevFormulaTicks * f).ToString("F2", CultureInfo.InvariantCulture) + " s";
            DevKeyTicks = DevCompileTicks = DevColorTicks = DevFormulaTicks = DevPaths = DevCompiled = DevFormulas = DevColors = 0;
            return s;
        }
#endif

        // What a compiled path depends on: its pieces' formulas and the
        // constants; null when a piece isn't plain formulas (its error is
        // given as it compiles).
        private static PathKey? Key(List<object> pieces, Dictionary<string, double> constants)
        {
            var parts = new object[pieces.Count * 3];
            int at = 0;
            foreach (object p in pieces)
            {
                if (!(p is Dictionary<string, object> piece)) return null;
                foreach (string axis in Axes)
                {
                    if (!piece.TryGetValue(axis, out object v) || !(v is double || v is string)) return null;
                    parts[at++] = v;
                }
            }
            return new PathKey(parts, constants);
        }

        // One end of a moving line (key: "start_path" or "end_path", see
        // FileFormat), over the line's time and with its params. With a cache,
        // it shares a compiled path with the particles and line ends that have
        // the same formulas and constants (a ring's particle and the lines
        // joining it, say).
        public static EventPath LineEnd(Dictionary<string, object> obj, string key, double c, string label,
            Cache cache = null)
        {
            if (!obj.TryGetValue(key, out object path)) return null;
            return LinePoint(obj, path, c, label + (key == "start_path" ? ", start" : ", end"), cache);
        }

        // A point of a moving line (an end, or one of a bent curve's middle
        // points): its path over the line's time, with the line's params.
        public static EventPath LinePoint(Dictionary<string, object> obj, object path, double c, string label,
            Cache cache = null)
        {
            var end = new Dictionary<string, object>
            {
                { "path", path },
                { "time", new List<object> { obj["time"], obj["time_end"] } }
            };
            if (obj.TryGetValue("params", out object p)) end["params"] = p;
            return FromJson(end, c, label, cache);
        }

        // A particle's colour channels that are formulas of t (FileFormat
        // keeps its [r, g, b, a] list as "color_formula"), with the same names
        // as its path's: [r, g, b, a], null for a channel that is a number;
        // null when the object has none.
        // With a cache, objects with the same formula and constants share one
        // compiled channel.
        public static Func<double, double>[] ColorChannels(Dictionary<string, object> obj, double c, string label, Cache cache = null)
        {
            if (!obj.TryGetValue("color_formula", out object v) || !(v is List<object> list)) return null;
            var channels = new Func<double, double>[4];
            Dictionary<string, double> constants = Constants(obj, c, label);
            string signature = null;     // (the constants, for the cache)
            for (int k = 0; k < list.Count && k < 4; k++)
            {
                // a keyframed channel ({"keys": [[t, v], ...]}): its end values hold outside its keys
                if (Keyframes.Is(list[k]))
                {
                    channels[k] = Keyframes.FromJson(list[k], 1, label + ", color " + "rgba"[k]).Channel(0);
                    continue;
                }
                if (!(list[k] is string text)) continue;
                string key = null;
                if (cache != null)
                {
                    if (signature == null)
                    {
                        var b = cache.key.Clear();
                        foreach (var kv in constants)
                            b.Append(kv.Key).Append('=').Append(kv.Value.ToString("R", CultureInfo.InvariantCulture)).Append('\u0001');
                        signature = b.ToString();
                    }
                    key = signature + text;
                    if (cache.channels.TryGetValue(key, out Func<double, double> known)) { channels[k] = known; continue; }
                }
                try { channels[k] = PathExpression.Compile(text, constants); }
                catch (FormatException ex) { throw new FormatException(label + ", color " + "rgba"[k] + ": " + ex.Message); }
                if (key != null) cache.channels[key] = channels[k];
            }
            return channels;
        }

        // A field given as formulas of t (FileFormat keeps the file's list in
        // the object's "formulas"), with the same names as its path's: one
        // per number, null for a number; each value times scale.
        public static Func<double, double>[] Formulas(Dictionary<string, object> obj, string field, List<object> list,
            double scale, double c, string label)
        {
            if (list == null) return Array.Empty<Func<double, double>>();
            var made = new Func<double, double>[list.Count];
            Dictionary<string, double> constants = null;
            for (int k = 0; k < list.Count; k++)
            {
                if (!(list[k] is string text)) continue;
                constants ??= Constants(obj, c, label);
                Func<double, double> f;
#if VIRTUE_DEV
                long devT0 = System.Diagnostics.Stopwatch.GetTimestamp();
                DevFormulas++;
#endif
                try { f = PathExpression.Compile(text, constants); }
                catch (FormatException ex)
                {
                    throw new FormatException(label + ", " + field + (list.Count > 1 ? " " + k : "") + ": " + ex.Message);
                }
#if VIRTUE_DEV
                DevFormulaTicks += System.Diagnostics.Stopwatch.GetTimestamp() - devT0;
#endif
                made[k] = scale == 1.0 ? f : t => f(t) * scale;
            }
            return made;
        }

        private static readonly string[] Axes = { "x", "y", "z" };

        // The names a formula can use besides t and Math's: C (the speed of
        // light, capitals as Math's constants; c too, as files had it) and the
        // object's params.
        [ThreadStatic] private static Dictionary<string, double> plainConstants;

        // (never changed by those given it: objects with no params share one)
        private static Dictionary<string, double> Constants(Dictionary<string, object> obj, double c, string label)
        {
            bool hasParams = obj.TryGetValue("params", out object paramsValue) && paramsValue != null;
            if (!hasParams)
            {
                Dictionary<string, double> plain = plainConstants;
                if (plain == null || !plain["c"].Equals(c))
                    plainConstants = plain = new Dictionary<string, double> { { "C", c }, { "c", c } };
                return plain;
            }
            var constants = new Dictionary<string, double> { { "C", c }, { "c", c } };
            {
                if (!(paramsValue is Dictionary<string, object> parameters))
                    throw new FormatException(label + ": \"params\" must be an object of named numbers");
                foreach (var kv in parameters)
                {
                    if (kv.Key == "t")
                        throw new FormatException(label + ": \"t\" is the time and can't be a param");
                    if (!(kv.Value is double value))
                        throw new FormatException(label + ": param \"" + kv.Key + "\" must be a number");
                    constants[kv.Key] = value;
                }
            }
            return constants;
        }

        // A piece's formula for one axis (a number as its text).
        private static string FormulaText(Dictionary<string, object> piece, string axis, string label)
        {
            if (!piece.TryGetValue(axis, out object value) || value == null)
                throw new FormatException(label + ": missing \"" + axis + "\"");
            string text = value is double d ? d.ToString("R", CultureInfo.InvariantCulture) : value as string;
            if (text == null)
                throw new FormatException(label + ": \"" + axis + "\" must be a formula (string) or a number");
            return text;
        }
    }
}
