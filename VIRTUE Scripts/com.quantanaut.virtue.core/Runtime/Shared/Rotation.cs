using System;
using System.Collections.Generic;

namespace VirtueCore.Shared
{
    // Rotations as 3 x 3 matrices (by rows, in doubles, without Unity's
    // Quaternion so the format code runs anywhere), and an include's
    // placement of its moving objects (SceneFormat.IncludePlace).
    // A Unity rotation Euler(x, y, z) (degrees) is Ry(y) Rx(x) Rz(z); a file
    // rotation (x, y, z) is Unity's Euler(x, -y, z), and a file point
    // (x, y, z) Unity's (-x, y, z).
    public static class Rotation
    {
        public static double[] Matrix(double xDeg, double yDeg, double zDeg)
        {
            double a = xDeg * Math.PI / 180.0, b = yDeg * Math.PI / 180.0, c = zDeg * Math.PI / 180.0;
            double ca = Math.Cos(a), sa = Math.Sin(a), cb = Math.Cos(b), sb = Math.Sin(b), cc = Math.Cos(c), sc = Math.Sin(c);
            return new[]
            {
                cb * cc + sb * sa * sc, -cb * sc + sb * sa * cc, sb * ca,
                ca * sc, ca * cc, -sa,
                -sb * cc + cb * sa * sc, sb * sc + cb * sa * cc, cb * ca,
            };
        }

        // Unity Euler angles (degrees) of a rotation matrix.
        public static void Euler(double[] m, out double x, out double y, out double z)
        {
            double sa = Math.Max(-1.0, Math.Min(1.0, -m[5]));
            double a = Math.Asin(sa);
            double b, c;
            if (Math.Abs(sa) < 0.9999999)
            {
                b = Math.Atan2(m[2], m[8]);
                c = Math.Atan2(m[3], m[4]);
            }
            else
            {
                // (straight up or down: the turn about z taken as 0)
                c = 0.0;
                b = Math.Atan2(-m[6], m[0]);
            }
            x = a * 180.0 / Math.PI; y = b * 180.0 / Math.PI; z = c * 180.0 / Math.PI;
        }

        public static double[] Mul(double[] p, double[] q)
        {
            var r = new double[9];
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                    r[3 * i + j] = p[3 * i] * q[j] + p[3 * i + 1] * q[3 + j] + p[3 * i + 2] * q[6 + j];
            return r;
        }

        public static bool IsIdentity(double[] m)
        {
            for (int i = 0; i < 9; i++)
                if (Math.Abs(m[i] - (i % 4 == 0 ? 1.0 : 0.0)) > 1e-12) return false;
            return true;
        }

        // A Unity-frame rotation in the file's frame (x mirrored on both sides).
        public static double[] InFile(double[] m)
        {
            var r = (double[])m.Clone();
            r[1] = -r[1]; r[2] = -r[2]; r[3] = -r[3]; r[6] = -r[6];
            return r;
        }

        // A placement: times `per`, then a point p goes to off + s * turn(p)
        // (rot: the turn in Unity's frame; off: in the file's). inner: the
        // placement already on the object (an include's include), done first.
        public static Dictionary<string, object> Compose(double per, double s, double[] rot, double[] off, Dictionary<string, object> inner)
        {
            if (inner != null && Place.From(inner) is Place p)
            {
                double[] f = InFile(rot);
                var o2 = new double[3];
                for (int i = 0; i < 3; i++)
                    o2[i] = off[i] + s * (f[3 * i] * p.off[0] + f[3 * i + 1] * p.off[1] + f[3 * i + 2] * p.off[2]);
                per *= p.per; rot = Mul(rot, p.rot); off = o2; s *= p.s;
            }
            return new Dictionary<string, object>
            {
                { "per", per }, { "s", s }, { "rot", new List<object>(Array.ConvertAll(rot, x => (object)x)) },
                { "off", new List<object> { off[0], off[1], off[2] } },
            };
        }
    }

    // An include's placement, read back (see Rotation.Compose).
    public sealed class Place
    {
        public double per = 1.0, s = 1.0;
        public double[] rot, off;
        // (the file-frame turn, and that times s)
        public double[] turn, m;

        public static Place From(Dictionary<string, object> d)
        {
            if (d == null || !(d.TryGetValue("rot", out object rv) && rv is List<object> rl && rl.Count == 9) ||
                !(d.TryGetValue("off", out object ov) && ov is List<object> ol && ol.Count == 3))
                return null;
            var p = new Place
            {
                per = d.TryGetValue("per", out object pv) && pv is double pd ? pd : 1.0,
                s = d.TryGetValue("s", out object sv) && sv is double sd ? sd : 1.0,
                rot = new double[9], off = new double[3],
            };
            for (int i = 0; i < 9; i++) p.rot[i] = rl[i] is double x ? x : 0.0;
            for (int i = 0; i < 3; i++) p.off[i] = ol[i] is double x ? x : 0.0;
            p.turn = Rotation.InFile(p.rot);
            p.m = new double[9];
            for (int i = 0; i < 9; i++) p.m[i] = p.turn[i] * p.s;
            return p;
        }

        // A point of the include, in the includer.
        public void Point(double x, double y, double z, out double px, out double py, out double pz)
        {
            px = off[0] + m[0] * x + m[1] * y + m[2] * z;
            py = off[1] + m[3] * x + m[4] * y + m[5] * z;
            pz = off[2] + m[6] * x + m[7] * y + m[8] * z;
        }

        public float[] Point(float[] p)
        {
            if (p == null || p.Length < 3) return p;
            Point(p[0], p[1], p[2], out double x, out double y, out double z);
            return new[] { (float)x, (float)y, (float)z };
        }

        // A file rotation (degrees) of the include's, in the includer.
        public void Turned(double x, double y, double z, out double tx, out double ty, out double tz)
        {
            double[] r = Rotation.Mul(rot, Rotation.Matrix(x, -y, z));
            Rotation.Euler(r, out tx, out double uy, out tz);
            ty = -uy;
        }

        public float[] Turned(float[] e)
        {
            if (e == null || e.Length < 3) return e;
            Turned(e[0], e[1], e[2], out double x, out double y, out double z);
            return new[] { (float)x, (float)y, (float)z };
        }

        // A direction [theta, phi] (radians; (sin th cos ph, sin th sin ph, cos th)
        // in the file's frame), turned.
        public void Direction(double th, double ph, out double th2, out double ph2)
        {
            double dx = Math.Sin(th) * Math.Cos(ph), dy = Math.Sin(th) * Math.Sin(ph), dz = Math.Cos(th);
            double x = turn[0] * dx + turn[1] * dy + turn[2] * dz;
            double y = turn[3] * dx + turn[4] * dy + turn[5] * dz;
            double z = turn[6] * dx + turn[7] * dy + turn[8] * dz;
            th2 = Math.Acos(Math.Max(-1.0, Math.Min(1.0, z)));
            ph2 = Math.Atan2(y, x);
        }
    }
}
