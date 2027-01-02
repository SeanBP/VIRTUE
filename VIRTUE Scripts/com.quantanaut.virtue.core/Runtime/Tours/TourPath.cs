using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using VirtueCore.Events;

namespace VirtueCore.Tours
{
    // A tour transition's camera path (a scene whose camera has a "time",
    // keys, or formulas of t): where the camera is and what it looks at at
    // the tour's time t, for t from Start to its end (camera "time"
    // [start, end], in the tour's time unit: secondsPerUnit seconds each).
    // In file coordinates and length units, like a stop's camera. End is
    // its length in seconds, as it plays.
    //
    // Each of position and focus is one of:
    //   [x, y, z]   numbers or formulas of t, which may also use
    //               position[0][i] / focus[0][i]: the camera the transition
    //               starts from (the end of the transition before it, or the
    //               stop before it), position[1][i] / focus[1][i]: the next
    //               stop's camera, time[0] (Start) and time[1] (its end), and
    //               the library's params and functions;
    //   keys        {"keys": [[t, x, y, z], ...], "interp": ...}; the
    //               starting camera is added at Start if the first key comes
    //               later, and a last key of a time alone, [T], is the next
    //               stop's camera at T;
    //   left out    a straight eased move from the starting camera to the next
    //               stop's.
    // A path that doesn't start exactly where the camera is, or (before a
    // stop) end exactly at the stop's camera, has the difference eased away
    // over its length, so the camera never jumps.
    //
    // SceneFormat.TransitionPath reads the file's camera into the form read
    // here; Bind then works it out for the cameras either side.
    public sealed class TourPath
    {
        public readonly double End;               // its length in seconds
        public readonly double Start, Finish;     // time[0] and time[1], in the tour's time unit
        private readonly double secondsPerUnit;
        private readonly object position, focus;   // List<object> of 3, keys dict, or null
        private readonly Dictionary<string, double> constants;
        // A start or end that is a formula of the two cameras (position[a][b],
        // focus[a][b]): worked out in Bind, for the cameras either side. The
        // path's own Start / Finish / End are then those of cameras at 0.
        private readonly string startText, endText;

        // (a move whose formula gives no time, or less: as good as at once)
        private const double Shortest = 1e-3;

        private TourPath(object position, object focus, double start, double finish, double secondsPerUnit, Dictionary<string, double> constants,
                         string startText, string endText)
        {
            this.position = position;
            this.focus = focus;
            Start = start;
            Finish = finish;
            this.secondsPerUnit = secondsPerUnit;
            End = (finish - start) * secondsPerUnit;
            this.constants = constants;
            this.startText = startText;
            this.endText = endText;
        }

        public static TourPath FromJson(Dictionary<string, object> d, string where)
        {
            string startText = d.TryGetValue("start", out object sv) ? sv as string : null;
            string endText = d.TryGetValue("end", out object ev) ? ev as string : null;
            double start = sv is double st ? st : 0.0;
            double spu = d.TryGetValue("seconds_per_unit", out object uv) && uv is double u && u > 0.0 ? u : 1.0;
            double end = ev is double en ? en : start + 1.0;
            if (endText == null && startText == null && (!(ev is double) || !(end > start)))
                throw new FormatException(where + ": a transition needs an end after its start");
            var k = new Dictionary<string, double>();
            if (d.TryGetValue("params", out object pv) && pv is Dictionary<string, object> ps)
                foreach (var kv in ps) if (kv.Value is double x) k[kv.Key] = x;
            var path = new TourPath(d.TryGetValue("position", out object p) ? p : null,
                                    d.TryGetValue("focus", out object f) ? f : null, start, end, spu, k, startText, endText);
            // (every formula and key checked now, so a mistake is a load error)
            var zero = new double[3];
            path.Bind(zero, zero, zero, zero, true, where);
            return path;
        }

        // The path between known cameras: from (p0, f0), toward the next
        // stop's (p1, f1). endsAtStop: the scene after is that stop (the path
        // then ends exactly there); else another transition, which starts
        // wherever this one ends.
        public Bound Bind(double[] p0, double[] f0, double[] p1, double[] f1, bool endsAtStop, string where = "transition")
        {
            var k = new Dictionary<string, double>(constants);
            for (int i = 0; i < 3; i++)
            {
                k["__p0_" + i] = p0[i]; k["__f0_" + i] = f0[i];
                k["__p1_" + i] = p1[i]; k["__f1_" + i] = f1[i];
            }
            // (its start and end: numbers, or formulas of the cameras)
            double start = Start, finish = Finish;
            if (startText != null || endText != null)
            {
                double At(string text, string what)
                {
                    double v;
                    try { v = PathExpression.Compile(Names(text, where), k)(0.0); }
                    catch (FormatException e) { throw new FormatException(where + ", " + what + ": " + e.Message); }
                    return double.IsNaN(v) || double.IsInfinity(v) ? 0.0 : v;
                }
                if (startText != null) start = At(startText, "clock start");
                if (endText != null) finish = At(endText, "clock end");
                if (!(finish > start + Shortest / secondsPerUnit)) finish = start + Shortest / secondsPerUnit;
            }
            k["__T0"] = start;
            k["__T"] = finish;
            Func<double, double>[] pos = Axes(position, p0, p1, k, where + ", camera position", start, finish);
            Func<double, double>[] foc = Axes(focus, f0, f1, k, where + ", camera focus", start, finish);
            return new Bound(this, pos, foc, p0, f0, endsAtStop ? p1 : null, endsAtStop ? f1 : null, start, finish);
        }

        private Func<double, double>[] Axes(object v, double[] from, double[] to, Dictionary<string, double> k, string where, double Start, double Finish)
        {
            var axes = new Func<double, double>[3];
            if (v == null)
            {
                // (a straight eased move, start to stop)
                double start = Start, length = Finish - Start;
                for (int i = 0; i < 3; i++)
                {
                    double a = from[i], b = to[i];
                    axes[i] = t => a + (b - a) * TourMotion.Ease((float)((t - start) / length));
                }
                return axes;
            }
            if (Keyframes.Is(v))
            {
                Keyframes kf = Keys((Dictionary<string, object>)v, from, to, where, Start);
                for (int i = 0; i < 3; i++)
                {
                    int c = i;
                    axes[i] = t => kf.At(c, t);
                }
                return axes;
            }
            var l = (List<object>)v;
            for (int i = 0; i < 3; i++)
            {
                if (l[i] is double x) { axes[i] = _ => x; continue; }
                string text = Names((string)l[i], where);
                try { axes[i] = PathExpression.Compile(text, k); }
                catch (FormatException e) { throw new FormatException(where + " " + "xyz"[i] + ": " + e.Message); }
            }
            return axes;
        }

        // Keys with the starting camera before them (if they start after
        // Start) and a time-only last key made the next stop's camera.
        private Keyframes Keys(Dictionary<string, object> d, double[] from, double[] to, string where, double Start)
        {
            var rows = new List<object>();
            var given = (List<object>)d["keys"];
            for (int r = 0; r < given.Count; r++)
            {
                if (!(given[r] is List<object> row) || row.Count == 0 || !(row[0] is double rt))
                    throw new FormatException(where + ": key " + r + " must be [t, x, y, z]");
                if (row.Count == 1)
                {
                    if (r != given.Count - 1)
                        throw new FormatException(where + ": only the last key can be a time alone ([T]: the next stop's camera)");
                    rows.Add(new List<object> { rt, to[0], to[1], to[2] });
                    continue;
                }
                if (row.Count != 4) throw new FormatException(where + ": key " + r + " must be [t, x, y, z]");
                rows.Add(row);
            }
            if (rows.Count > 0 && rows[0] is List<object> first && (double)first[0] > Start)
                rows.Insert(0, new List<object> { Start, from[0], from[1], from[2] });
            if (rows.Count > 0 && rows[0] is List<object> f0 && (double)f0[0] < Start)
                throw new FormatException(where + ": key times start at time[0] (the transition's start)");
            var dict = new Dictionary<string, object> { { "keys", rows } };
            if (d.TryGetValue("interp", out object iv)) dict["interp"] = iv;
            return Keyframes.FromJson(dict, 3, where);
        }

        // (an index may come in brackets of its own: a function's parameter
        // used as one -- position[0][k] called with 0 -- arrives as "(0)")
        private static readonly Regex Indexed = new Regex(@"\b(position|focus)\s*\[[\s(]*(\d+)[\s)]*\]\s*\[[\s(]*(\d+)[\s)]*\]", RegexOptions.CultureInvariant);
        private static readonly Regex TimeIndex = new Regex(@"\btime\s*\[[\s(]*(\d+)[\s)]*\]", RegexOptions.CultureInvariant);

        // position[a][b], focus[a][b] and time[a] as the names Bind gives.
        private static string Names(string text, string where)
        {
            string r = Indexed.Replace(text, m =>
            {
                int a = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), b = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                if (a > 1 || b > 2)
                    throw new FormatException(where + ": " + m.Value + ": [0] is the starting camera and [1] the next stop's; [0], [1], [2] are x, y, z");
                return (m.Groups[1].Value == "position" ? "__p" : "__f") + a + "_" + b;
            });
            r = TimeIndex.Replace(r, m =>
            {
                string a = m.Groups[1].Value;
                if (a == "0") return "__T0";
                if (a == "1") return "__T";
                throw new FormatException(where + ": " + m.Value + ": time has [0] (the start) and [1] (the end)");
            });
            if (r.IndexOf('[') >= 0)
                throw new FormatException(where + ": only position[a][b], focus[a][b] and time[a] can be indexed (" + text + ")");
            return r;
        }

        // The path between its cameras, ready to play.
        public sealed class Bound
        {
            public readonly double End;   // (seconds)
            private readonly TourPath path;
            private readonly Func<double, double>[] pos, foc;
            private readonly double[] startPos = new double[3], startFoc = new double[3], endPos = new double[3], endFoc = new double[3];
            private readonly double start;   // (time[0] between these cameras)

            internal Bound(TourPath path, Func<double, double>[] pos, Func<double, double>[] foc,
                           double[] p0, double[] f0, double[] p1, double[] f1, double start, double finish)
            {
                End = (finish - start) * path.secondsPerUnit;
                this.path = path;
                this.pos = pos;
                this.foc = foc;
                this.start = start;
                for (int i = 0; i < 3; i++)
                {
                    // (how far off its ends are: eased away over the path)
                    startPos[i] = p0[i] - pos[i](start);
                    startFoc[i] = f0[i] - foc[i](start);
                    endPos[i] = p1 == null ? 0.0 : p1[i] - pos[i](finish);
                    endFoc[i] = f1 == null ? 0.0 : f1[i] - foc[i](finish);
                }
            }

            // The camera t seconds in (held at the ends outside [0, End]): at
            // the tour's time Start + t / secondsPerUnit.
            public void At(double t, double[] position, double[] focus)
            {
                if (!(t > 0.0)) t = 0.0;
                if (t > End) t = End;
                double e = TourMotion.Ease((float)(t / End));
                double tt = start + t / path.secondsPerUnit;
                for (int i = 0; i < 3; i++)
                {
                    double p = pos[i](tt), f = foc[i](tt);
                    if (double.IsNaN(p) || double.IsInfinity(p)) p = 0.0;
                    if (double.IsNaN(f) || double.IsInfinity(f)) f = 0.0;
                    position[i] = p + (1.0 - e) * startPos[i] + e * endPos[i];
                    focus[i] = f + (1.0 - e) * startFoc[i] + e * endFoc[i];
                }
            }
        }
    }
}
