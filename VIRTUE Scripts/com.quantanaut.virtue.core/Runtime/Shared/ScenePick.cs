using UnityEngine;

namespace VirtueCore.Shared
{
    // The nearest thing drawn under a point of the screen, for a camera to
    // turn about (Orbit Mouse's double-click): meshes -- model parts, event
    // hits, blocks and particles -- by their triangles, and lines -- tracks,
    // jets' and particles' trails -- within a few pixels of the point.
    //
    // Works without colliders (the model's are off unless a platformer level
    // needs them) by testing the meshes themselves, so it's for a click now
    // and then, not every frame: only renderers in view whose bounds the ray
    // meets are tested.
    public static class ScenePick
    {
        // `ignore`: a hierarchy to leave out (the player's own body).
        public static bool Pick(Camera cam, Vector2 screen, Transform ignore, out Vector3 point, float linePixels = 6f)
        {
            point = default;
            if (cam == null) return false;
            Ray ray = cam.ScreenPointToRay(screen);
            float near = cam.nearClipPlane;
            float best = float.PositiveInfinity;
            bool found = false;

            foreach (MeshRenderer r in Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None))
            {
                if (!Wanted(r, ignore)) continue;
                MeshFilter f = r.GetComponent<MeshFilter>();
                Mesh mesh = f != null ? f.sharedMesh : null;
                if (mesh == null) continue;
                // Many lines in one mesh (Models.ModelGeometry.MakeLineField):
                // each tested as a line, as a LineRenderer is below.
                if (mesh.name == LineFieldMesh)
                {
                    if (NearLineField(cam, ray, screen, r, mesh, linePixels, near, ref best, ref point)) found = true;
                    continue;
                }
                if (!r.bounds.IntersectRay(ray, out float enter) || enter >= best) continue;
                if (!mesh.isReadable)
                {
                    // Its triangles can't be read: where the ray meets its box.
                    if (enter > near) { best = enter; point = ray.GetPoint(enter); found = true; }
                    continue;
                }
                if (RayMesh(ray, r.transform, mesh, near, best, out float d))
                {
                    best = d;
                    point = ray.GetPoint(d);
                    found = true;
                }
            }

            foreach (LineRenderer line in Object.FindObjectsByType<LineRenderer>(FindObjectsSortMode.None))
            {
                if (!Wanted(line, ignore) || line.positionCount < 2) continue;
                if (NearLine(cam, ray, screen, line, linePixels, near, ref best, ref point)) found = true;
            }
            return found;
        }

        private static bool Wanted(Renderer r, Transform ignore)
        {
            if (r == null || !r.enabled || !r.isVisible || !r.gameObject.activeInHierarchy) return false;
            if (ignore != null && r.transform.IsChildOf(ignore)) return false;
            if (r.gameObject.layer == 5) return false;   // UI
            // Labels (name tags) aren't things to turn about.
            if (r.GetComponent<TextMesh>() != null || r.GetComponent("TextMeshPro") != null) return false;
            return true;
        }

        // The ray against the mesh's triangles, in the mesh's own space (the
        // distance along the ray is the same there, the ray's direction
        // carried over with the transform's scale).
        private static bool RayMesh(Ray ray, Transform t, Mesh mesh, float near, float best, out float hit)
        {
            hit = best;
            Vector3 o = t.InverseTransformPoint(ray.origin);
            Vector3 dir = t.InverseTransformVector(ray.direction);
            if (dir.sqrMagnitude < 1e-20f) return false;
            Bounds b = mesh.bounds;
            b.Expand(1e-4f);
            if (!b.IntersectRay(new Ray(o, dir), out _) && !b.Contains(o)) return false;

            Vector3[] v = mesh.vertices;
            bool any = false;
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                if (mesh.GetTopology(s) != MeshTopology.Triangles) continue;
                int[] tri = mesh.GetTriangles(s);
                for (int i = 0; i + 2 < tri.Length; i += 3)
                {
                    if (Triangle(o, dir, v[tri[i]], v[tri[i + 1]], v[tri[i + 2]], out float d) && d > near && d < hit)
                    {
                        hit = d;
                        any = true;
                    }
                }
            }
            return any;
        }

        // Moller-Trumbore, both faces. `d` in units of `dir`'s length.
        private static bool Triangle(Vector3 o, Vector3 dir, Vector3 a, Vector3 b, Vector3 c, out float d)
        {
            d = 0f;
            Vector3 e1 = b - a, e2 = c - a;
            Vector3 p = Vector3.Cross(dir, e2);
            float det = Vector3.Dot(e1, p);
            if (det > -1e-12f && det < 1e-12f) return false;
            float inv = 1f / det;
            Vector3 s = o - a;
            float u = Vector3.Dot(s, p) * inv;
            if (u < 0f || u > 1f) return false;
            Vector3 q = Vector3.Cross(s, e1);
            float w = Vector3.Dot(dir, q) * inv;
            if (w < 0f || u + w > 1f) return false;
            d = Vector3.Dot(e2, q) * inv;
            return d > 0f;
        }

        private const string LineFieldMesh = "Line Field";   // (ModelGeometry.LineFieldMesh)

        // A line field's lines (quad i: corners 4i, 4i+1 on one end, 4i+2,
        // 4i+3 on the other), spread as its material spreads them
        // (_Spread), only those showing now if it is timed (_Timed, the event clock).
        private static bool NearLineField(Camera cam, Ray ray, Vector2 screen, Renderer r, Mesh mesh, float pixels, float near,
                                          ref float best, ref Vector3 point)
        {
            if (!mesh.isReadable) return false;
            Material m = r.sharedMaterial;
            float spread = m != null && m.HasProperty("_Spread") ? m.GetFloat("_Spread") : 1f;
            bool timed = m != null && m.HasProperty("_Timed") && m.GetFloat("_Timed") > 0.5f;
            float now = timed ? Shader.GetGlobalFloat("_VirtueEventNow") : 0f;
            Vector3[] v = mesh.vertices;
            var times = new System.Collections.Generic.List<Vector4>();
            if (timed) mesh.GetUVs(1, times);
            Transform t = r.transform;
            float limit = pixels * pixels;
            bool any = false;
            for (int i = 0; 4 * i + 2 < v.Length; i++)
            {
                if (timed && 4 * i < times.Count && (now < times[4 * i].z || now > times[4 * i].w)) continue;
                Vector3 a = v[4 * i], b = v[4 * i + 2], shift = 0.5f * (a + b) * (spread - 1f);
                Vector3 wa = t.TransformPoint(a + shift), wb = t.TransformPoint(b + shift);
                Vector3 sa = cam.WorldToScreenPoint(wa), sb = cam.WorldToScreenPoint(wb);
                if (sa.z <= near || sb.z <= near) continue;
                Vector2 pa = sa, ab = (Vector2)sb - pa;
                float len2 = ab.sqrMagnitude;
                float u = len2 > 1e-9f ? Mathf.Clamp01(Vector2.Dot(screen - pa, ab) / len2) : 0f;
                if ((pa + ab * u - screen).sqrMagnitude > limit) continue;
                Vector3 p = Vector3.Lerp(wa, wb, u);
                float depth = Vector3.Dot(p - ray.origin, ray.direction);
                if (depth > near && depth < best)
                {
                    best = depth;
                    point = p;
                    any = true;
                }
            }
            return any;
        }

        // The line's nearest segment to the point on screen, if within
        // `pixels`; its depth along the ray decides against what else is hit.
        private static bool NearLine(Camera cam, Ray ray, Vector2 screen, LineRenderer line, float pixels, float near,
                                     ref float best, ref Vector3 point)
        {
            int n = line.positionCount;
            var positions = new Vector3[n];
            line.GetPositions(positions);
            if (!line.useWorldSpace)
                for (int i = 0; i < n; i++) positions[i] = line.transform.TransformPoint(positions[i]);

            bool any = false;
            float limit = pixels * pixels;
            Vector3 prev = cam.WorldToScreenPoint(positions[0]);
            for (int i = 1; i < n; i++)
            {
                Vector3 cur = cam.WorldToScreenPoint(positions[i]);
                if (prev.z > near && cur.z > near)
                {
                    Vector2 a = prev, b = cur, ab = b - a;
                    float len2 = ab.sqrMagnitude;
                    float u = len2 > 1e-9f ? Mathf.Clamp01(Vector2.Dot(screen - a, ab) / len2) : 0f;
                    if ((a + ab * u - screen).sqrMagnitude <= limit)
                    {
                        Vector3 p = Vector3.Lerp(positions[i - 1], positions[i], u);
                        float depth = Vector3.Dot(p - ray.origin, ray.direction);
                        if (depth > near && depth < best)
                        {
                            best = depth;
                            point = p;
                            any = true;
                        }
                    }
                }
                prev = cur;
            }
            return any;
        }
    }
}
