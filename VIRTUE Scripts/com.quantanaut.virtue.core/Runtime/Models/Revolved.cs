using System;
using System.Collections.Generic;
using UnityEngine;

namespace VirtueCore.Models
{
    // A tube: a profile (a closed polygon of z, r points, r >= 0) turned
    // about local z through a full turn or an arc [start, end] (radians,
    // from local +x towards +y). Facet corners sit at 2 pi k / sides, plus
    // the arc's exact ends. A partial arc is closed at each end by the
    // profile polygon, triangulated (concave profiles too). Edges on the
    // axis (both ends at r = 0) need no surface. Used for static tubes
    // (ModelGeometry.MakeRevolved) and animated ones (EventGeometry), whose
    // mesh is rebuilt when their profile or arc changes.
    // Points are in the file's frame and turned into Unity's as every
    // other local shape is (x mirrored), then scaled.
    public static class Revolved
    {
        public const string Type = "revolved";

        // The facet angles; full: the last joins back to the first.
        public static List<double> Angles(int sides, float[] arc, out bool full)
        {
            var a = new List<double>();
            double step = 2.0 * Math.PI / Math.Max(1, sides);
            full = arc == null || arc.Length < 2 || Math.Abs(arc[1] - arc[0]) >= 2.0 * Math.PI - 1e-9;
            if (full)
            {
                for (int k = 0; k < sides; k++) a.Add(step * k);
                return a;
            }
            double a0 = Math.Min(arc[0], arc[1]), a1 = Math.Max(arc[0], arc[1]);
            double eps = 1e-9 * Math.Max(1.0, Math.Abs(a1));
            a.Add(a0);
            for (long k = (long)Math.Floor(a0 / step) + 1; step * k < a1 - eps; k++)
                if (step * k > a0 + eps) a.Add(step * k);
            a.Add(a1);
            return a;
        }

        // A problem with a profile (null: none). zr: z, r pairs.
        public static string Problem(float[] zr)
        {
            if (zr == null || zr.Length < 6 || zr.Length % 2 != 0) return "a tube's profile needs 3 or more [z, r] points";
            for (int i = 1; i < zr.Length; i += 2)
                if (!(zr[i] >= 0f)) return "a tube's profile can't have r below 0 (point " + (i / 2) + ")";
            for (int i = 0; i < zr.Length; i++)
                if (float.IsNaN(zr[i]) || float.IsInfinity(zr[i])) return "a tube's profile has a value that isn't a number (point " + (i / 2) + ")";
            return null;
        }

        private static Vector3 At(float z, float r, double theta, float scale) =>
            new Vector3(-scale * r * (float)Math.Cos(theta), scale * r * (float)Math.Sin(theta), scale * z);

        // The mesh's corners and triangles (both windings, as the other
        // shapes, so it shows from inside and out whatever the profile's turn).
        public static void Fill(Mesh mesh, float[] zr, int sides, float[] arc, float scale)
        {
            int n = zr.Length / 2;
            List<double> angles = Angles(sides, arc, out bool full);
            int na = angles.Count;
            var vertices = new Vector3[na * n];
            for (int k = 0; k < na; k++)
                for (int i = 0; i < n; i++)
                    vertices[k * n + i] = At(zr[2 * i], zr[2 * i + 1], angles[k], scale);
            var tris = new List<int>();
            int rings = full ? na : na - 1;
            for (int k = 0; k < rings; k++)
            {
                int k2 = (k + 1) % na;
                for (int i = 0; i < n; i++)
                {
                    int j = (i + 1) % n;
                    if (zr[2 * i + 1] == 0f && zr[2 * j + 1] == 0f) continue;   // (along the axis)
                    int a = k * n + i, b = k2 * n + i, c = k2 * n + j, d = k * n + j;
                    Quad(tris, a, b, c, d);
                }
            }
            if (!full)
            {
                List<int> cap = Triangulate(zr);
                foreach (int k in new[] { 0, na - 1 })
                    for (int t = 0; t < cap.Count; t += 3)
                        Both(tris, k * n + cap[t], k * n + cap[t + 1], k * n + cap[t + 2]);
            }
            mesh.Clear();
            if (vertices.Length > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.vertices = vertices;
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
        }

        private static void Quad(List<int> t, int a, int b, int c, int d)
        {
            Both(t, a, b, c);
            Both(t, a, c, d);
        }

        private static void Both(List<int> t, int a, int b, int c)
        {
            t.Add(a); t.Add(b); t.Add(c);
            t.Add(c); t.Add(b); t.Add(a);
        }

        // The profile polygon as triangles (indices of its points), by ear
        // clipping: right for concave polygons that don't cross themselves.
        public static List<int> Triangulate(float[] zr)
        {
            int n = zr.Length / 2;
            var idx = new List<int>(n);
            double area = 0;
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                area += (double)zr[2 * i] * zr[2 * j + 1] - (double)zr[2 * j] * zr[2 * i + 1];
            }
            for (int i = 0; i < n; i++) idx.Add(area >= 0 ? i : n - 1 - i);   // (counterclockwise)
            var o = new List<int>();
            int guard = 0;
            while (idx.Count > 3 && guard++ < 4 * n * n)
            {
                bool cut = false;
                for (int m = 0; m < idx.Count; m++)
                {
                    int p = idx[(m + idx.Count - 1) % idx.Count], q = idx[m], r = idx[(m + 1) % idx.Count];
                    if (Cross(zr, p, q, r) <= 1e-12) continue;   // (reflex or flat)
                    bool inside = false;
                    foreach (int s in idx)
                        if (s != p && s != q && s != r && Inside(zr, s, p, q, r)) { inside = true; break; }
                    if (inside) continue;
                    o.Add(p); o.Add(q); o.Add(r);
                    idx.RemoveAt(m);
                    cut = true;
                    break;
                }
                if (!cut)
                {
                    // (only flat corners left, or a polygon crossing itself: a fan)
                    for (int m = 1; m + 1 < idx.Count; m++) { o.Add(idx[0]); o.Add(idx[m]); o.Add(idx[m + 1]); }
                    return o;
                }
            }
            if (idx.Count == 3) { o.Add(idx[0]); o.Add(idx[1]); o.Add(idx[2]); }
            return o;
        }

        private static double Cross(float[] zr, int a, int b, int c) =>
            ((double)zr[2 * b] - zr[2 * a]) * ((double)zr[2 * c + 1] - zr[2 * a + 1]) -
            ((double)zr[2 * b + 1] - zr[2 * a + 1]) * ((double)zr[2 * c] - zr[2 * a]);

        private static bool Inside(float[] zr, int s, int a, int b, int c) =>
            Cross(zr, a, b, s) >= 0 && Cross(zr, b, c, s) >= 0 && Cross(zr, c, a, s) >= 0;

        // Its outline: a ring through the facet angles at every profile
        // corner off the axis, and (a partial arc) the profile at each end.
        public static List<Vector3[]> Outline(float[] zr, int sides, float[] arc, float scale, out List<bool> loops)
        {
            int n = zr.Length / 2;
            List<double> angles = Angles(sides, arc, out bool full);
            var lines = new List<Vector3[]>();
            loops = new List<bool>();
            for (int i = 0; i < n; i++)
            {
                if (!(zr[2 * i + 1] > 0f)) continue;
                var ring = new Vector3[angles.Count];
                for (int k = 0; k < angles.Count; k++) ring[k] = At(zr[2 * i], zr[2 * i + 1], angles[k], scale);
                lines.Add(ring);
                loops.Add(full);
            }
            if (!full)
                foreach (double th in new[] { angles[0], angles[angles.Count - 1] })
                {
                    var p = new Vector3[n];
                    for (int i = 0; i < n; i++) p[i] = At(zr[2 * i], zr[2 * i + 1], th, scale);
                    lines.Add(p);
                    loops.Add(true);
                }
            return lines;
        }
    }
}
