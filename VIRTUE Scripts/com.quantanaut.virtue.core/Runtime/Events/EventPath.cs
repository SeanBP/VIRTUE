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
        private readonly Func<double, double>[] fx, fy, fz;

        private EventPath(double start, double end, double[] from,
            Func<double, double>[] fx, Func<double, double>[] fy, Func<double, double>[] fz)
        {
            Start = start;
            End = end;
            this.from = from;
            this.fx = fx;
            this.fy = fy;
            this.fz = fz;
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
            double x = fx[k](t), y = fy[k](t), z = fz[k](t);
            position = new Vector3((float)x, (float)y, (float)z);
            return IsFinite(x) && IsFinite(y) && IsFinite(z);
        }

        private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);

        // Reads time, params and path from a particle's or track's JSON
        // object (as parsed by MiniJson). c is the speed of light in the
        // file's length unit per time unit. label names the object in error messages
        // ("event 3, track 12"). Returns null when the object has no "path".
        public static EventPath FromJson(Dictionary<string, object> obj, double c, string label)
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

            var constants = new Dictionary<string, double> { { "c", c } };
            if (obj.TryGetValue("params", out object paramsValue) && paramsValue != null)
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

            List<object> pieces = pathValue is List<object> list ? list : new List<object> { pathValue };
            if (pieces.Count == 0)
                throw new FormatException(label + ": \"path\" has no pieces");

            int n = pieces.Count;
            var from = new double[n];
            var fx = new Func<double, double>[n];
            var fy = new Func<double, double>[n];
            var fz = new Func<double, double>[n];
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

                fx[i] = Formula(piece, "x", constants, pieceLabel);
                fy[i] = Formula(piece, "y", constants, pieceLabel);
                fz[i] = Formula(piece, "z", constants, pieceLabel);
            }
            // The first piece covers the start even if its "from" was later.
            from[0] = Math.Min(from[0], start);

            return new EventPath(start, end, from, fx, fy, fz);
        }

        private static Func<double, double> Formula(Dictionary<string, object> piece, string axis,
            Dictionary<string, double> constants, string label)
        {
            if (!piece.TryGetValue(axis, out object value) || value == null)
                throw new FormatException(label + ": missing \"" + axis + "\"");
            string text = value is double d ? d.ToString("R", CultureInfo.InvariantCulture) : value as string;
            if (text == null)
                throw new FormatException(label + ": \"" + axis + "\" must be a formula (string) or a number");
            try
            {
                return PathExpression.Compile(text, constants);
            }
            catch (FormatException ex)
            {
                throw new FormatException(label + ", " + axis + ": " + ex.Message);
            }
        }
    }
}
