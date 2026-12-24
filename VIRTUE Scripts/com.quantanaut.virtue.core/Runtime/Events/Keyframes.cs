using System;
using System.Collections.Generic;

namespace VirtueCore.Events
{
    // Keyframed values: {"keys": [[t, v1, v2, ...], ...], "interp": "spline"
    // (the default) or "linear"}, t strictly increasing, one curve per
    // value. "spline" is a cubic Hermite curve through the keys with
    // non-uniform Catmull-Rom tangents:
    //   m[i] = (p[i+1] - p[i-1]) / (t[i+1] - t[i-1]) inside,
    //   m[0] and m[n-1] the one-sided differences at the ends;
    // on [t[i], t[i+1]], with h = t[i+1] - t[i] and s = (t - t[i]) / h,
    //   v = (2s^3 - 3s^2 + 1) p[i] + (s^3 - 2s^2 + s) h m[i]
    //     + (-2s^3 + 3s^2) p[i+1] + (s^3 - s^2) h m[i+1].
    // Two keys give a straight line, one a constant. Outside the keys the
    // end values hold. Tangents are worked out once; a lookup starts from
    // the last interval used (times mostly move forward), else searches.
    public sealed class Keyframes
    {
        private readonly double[] t;
        private readonly double[][] p, m;     // [value][key]
        private readonly bool linear;
        private int last;

        public int Values => p.Length;
        public double First => t[0];
        public double Last => t[t.Length - 1];

        private Keyframes(double[] t, double[][] p, bool linear)
        {
            this.t = t;
            this.p = p;
            this.linear = linear;
            int n = t.Length;
            m = new double[p.Length][];
            if (linear || n < 2) return;
            for (int c = 0; c < p.Length; c++)
            {
                var mc = new double[n];
                double[] pc = p[c];
                mc[0] = (pc[1] - pc[0]) / (t[1] - t[0]);
                mc[n - 1] = (pc[n - 1] - pc[n - 2]) / (t[n - 1] - t[n - 2]);
                for (int i = 1; i < n - 1; i++) mc[i] = (pc[i + 1] - pc[i - 1]) / (t[i + 1] - t[i - 1]);
                m[c] = mc;
            }
        }

        public static bool Is(object v) => v is Dictionary<string, object> d && d.ContainsKey("keys");

        // values: how many each key has after its time (0: any, the same in all).
        public static Keyframes FromJson(object v, int values, string label)
        {
            if (!(v is Dictionary<string, object> d) || !d.TryGetValue("keys", out object kv) || !(kv is List<object> keys) || keys.Count == 0)
                throw new FormatException(label + ": \"keys\" must be a list of [t, values...]");
            bool linear = false;
            if (d.TryGetValue("interp", out object iv))
            {
                string s = iv as string;
                if (s == "linear") linear = true;
                else if (s != "spline")
                    throw new FormatException(label + ": \"interp\" must be \"spline\" or \"linear\"");
            }
            foreach (string k in d.Keys)
                if (k != "keys" && k != "interp")
                    throw new FormatException(label + ": unknown keyframe setting \"" + k + "\"");
            int n = keys.Count;
            var t = new double[n];
            double[][] p = null;
            for (int i = 0; i < n; i++)
            {
                if (!(keys[i] is List<object> row) || row.Count < 2)
                    throw new FormatException(label + ": key " + i + " must be [t, values...]");
                int w = row.Count - 1;
                if (p == null)
                {
                    if (values > 0 && w != values)
                        throw new FormatException(label + ": each key needs [t, " + values + " values], key 0 has " + w);
                    p = new double[w][];
                    for (int c = 0; c < w; c++) p[c] = new double[n];
                }
                else if (w != p.Length)
                    throw new FormatException(label + ": key " + i + " has " + w + " values, key 0 has " + p.Length);
                for (int c = 0; c <= w; c++)
                    if (!(row[c] is double x))
                        throw new FormatException(label + ": key " + i + " must hold numbers");
                    else if (c == 0) t[i] = x;
                    else p[c - 1][i] = x;
                if (i > 0 && !(t[i] > t[i - 1]))
                    throw new FormatException(label + ": key times must increase (key " + i + ")");
            }
            return new Keyframes(t, p, linear);
        }

        // Value c at time x.
        public double At(int c, double x)
        {
            int n = t.Length;
            double[] pc = p[c];
            if (n == 1 || x <= t[0]) return pc[0];
            if (x >= t[n - 1]) return pc[n - 1];
            int i = Interval(x);
            double h = t[i + 1] - t[i], s = (x - t[i]) / h;
            if (linear) return pc[i] + s * (pc[i + 1] - pc[i]);
            double s2 = s * s, s3 = s2 * s;
            double[] mc = m[c];
            return (2 * s3 - 3 * s2 + 1) * pc[i] + (s3 - 2 * s2 + s) * h * mc[i]
                 + (-2 * s3 + 3 * s2) * pc[i + 1] + (s3 - s2) * h * mc[i + 1];
        }

        // The i with t[i] <= x < t[i+1] (x inside the keys).
        private int Interval(double x)
        {
            int i = last;
            if (i < t.Length - 1 && t[i] <= x && x < t[i + 1]) return i;
            if (i + 2 < t.Length && t[i + 1] <= x && x < t[i + 2]) return last = i + 1;
            int lo = 0, hi = t.Length - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (t[mid] <= x) lo = mid; else hi = mid;
            }
            return last = lo;
        }

        public Func<double, double> Channel(int c) => x => At(c, x);
    }
}
