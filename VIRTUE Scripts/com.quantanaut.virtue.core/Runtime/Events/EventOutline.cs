using System.Collections.Generic;
using UnityEngine;
using VirtueCore.Shared;

namespace VirtueCore.Events
{
    // Outlines on moving solids (hexahedrons and boxes, tubes and jets,
    // spheroids), drawn as the model's are (same material and thickness).
    // Each solid registers how its outline is drawn when it is built
    // (Register); the lines themselves are made only when its outline is
    // first turned on (Set). They are children of the object in its local
    // space, so they follow its place, turn and size with no work; a shape
    // whose outline itself changes (corners, profile or arc formulas) calls
    // Refresh, which redraws them only while they exist. They show only
    // while the object's own renderer does (event objects are hidden by
    // turning their renderer off, not by deactivating them).
    public sealed class EventOutline : MonoBehaviour
    {
        // (as ComponentMakerBase's model outlines)
        public const float Thickness = 0.01f;

        // An outline as polylines in the object's local space; loops says
        // which close on themselves.
        public delegate List<Vector3[]> Shape(out List<bool> loops);

        private static readonly Dictionary<GameObject, Shape> shapes = new Dictionary<GameObject, Shape>();
        private static readonly Dictionary<GameObject, bool> roundLines = new Dictionary<GameObject, bool>();
        private static int pruneAt = 1024;

        private Shape shape;
        private bool round;
        private Renderer body;
        private readonly List<LineRenderer> lines = new List<LineRenderer>();
        private bool on, shown;

        // round: drawn as the model's spheroid circles are (SharedMaterials.ModelLine()).
        public static void Register(GameObject go, Shape shape, bool round = false)
        {
            if (go == null || shape == null) return;
            if (shapes.Count >= pruneAt)
            {
                var dead = new List<GameObject>();
                foreach (GameObject g in shapes.Keys) if (g == null) dead.Add(g);
                foreach (GameObject g in dead) { shapes.Remove(g); roundLines.Remove(g); }
                pruneAt = 2 * shapes.Count + 1024;
            }
            shapes[go] = shape;
            roundLines[go] = round;
            if (go.TryGetComponent(out EventOutline had)) { had.shape = shape; had.round = round; had.Redraw(); }
        }

        public static bool Has(GameObject go) => go != null && shapes.ContainsKey(go);

        // Its outline on or off (made the first time it is turned on).
        public static void Set(GameObject go, bool on)
        {
            if (go == null) return;
            if (!go.TryGetComponent(out EventOutline o))
            {
                if (!on || !shapes.TryGetValue(go, out Shape shape)) return;
                // (its lines made when it first shows: not all at once for a big event)
                o = go.AddComponent<EventOutline>();
                o.shape = shape;
                o.round = roundLines.TryGetValue(go, out bool r) && r;
                o.body = go.GetComponent<Renderer>();
            }
            o.on = on;
            o.enabled = on;
            if (!on) o.Show(false);
        }

        // Every registered object's outline (those still there).
        public static void SetAll(bool on)
        {
            foreach (GameObject g in new List<GameObject>(shapes.Keys))
                if (g != null) Set(g, on);
        }

        // Its outline drawn again after its shape changed (nothing while it
        // has no lines).
        public static void Refresh(GameObject go)
        {
            if (go != null && go.TryGetComponent(out EventOutline o)) o.Redraw();
        }

        private bool built;

        private void Redraw()
        {
            if (!built) return;   // (drawn when first shown, from the shape as it is then)
            Build();
        }

        private void Build()
        {
            built = true;
            List<Vector3[]> polys = shape(out List<bool> loops);
            int n = polys?.Count ?? 0;
            for (int i = 0; i < n; i++)
            {
                if (i == lines.Count) lines.Add(MakeLine());
                LineRenderer lr = lines[i];
                lr.loop = loops != null && i < loops.Count && loops[i];
                lr.positionCount = polys[i].Length;
                lr.SetPositions(polys[i]);
            }
            for (int i = lines.Count - 1; i >= n; i--)
            {
                if (lines[i] != null) Destroy(lines[i].gameObject);
                lines.RemoveAt(i);
            }
            for (int i = 0; i < lines.Count; i++) lines[i].enabled = shown;
        }

        private LineRenderer MakeLine()
        {
            var g = new GameObject("Line");
            g.tag = "Line";
            LineRenderer lr = g.AddComponent<LineRenderer>();
            lr.useWorldSpace = false;
            // (drawn after the object, so its own faces don't cover it)
            var (queue, order) = EventMaterials.OutlineSlot(body);
            if (round) lr.widthMultiplier = Thickness;
            else lr.startWidth = lr.endWidth = Thickness;
            lr.sharedMaterial = SharedMaterials.ModelLine(queue);
            lr.sortingOrder = order;
            g.transform.SetParent(transform, false);
            lr.enabled = false;
            return lr;
        }

        private void Show(bool v)
        {
            if (v == shown) return;
            shown = v;
            foreach (LineRenderer lr in lines) if (lr != null) lr.enabled = v;
        }

        private void LateUpdate()
        {
            bool v = on && (body == null || body.enabled);
            if (v && !built) Build();
            Show(v);
        }

        // ---- shapes

        private static readonly int[,] Edges =
        {
            { 0, 1 }, { 1, 2 }, { 2, 3 }, { 3, 0 }, { 4, 5 }, { 5, 6 }, { 6, 7 }, { 7, 4 }, { 0, 4 }, { 1, 5 }, { 2, 6 }, { 3, 7 },
        };

        // A hexahedron's 12 edges, from its 8 corners (front face 0-3, back 4-7).
        public static List<Vector3[]> Box(Vector3[] c, out List<bool> loops)
        {
            var o = new List<Vector3[]>(12);
            loops = null;
            for (int i = 0; i < 12; i++) o.Add(new[] { c[Edges[i, 0]], c[Edges[i, 1]] });
            return o;
        }

        // A triangle's 3 edges (a hexahedron with corners A, B, C, C twice:
        // ModelGeometry.BuildHexahedronMesh), one closed line.
        public static List<Vector3[]> Triangle(Vector3[] c, out List<bool> loops)
        {
            loops = new List<bool> { true };
            return new List<Vector3[]> { new[] { c[0], c[1], c[2] } };
        }

        // An image's 4 edges (a hexahedron whose faces are both its
        // rectangle, corners 0-3: ModelGeometry.BuildImageMesh), one closed line.
        public static List<Vector3[]> Quad(Vector3[] c, out List<bool> loops)
        {
            loops = new List<bool> { true };
            return new List<Vector3[]> { new[] { c[0], c[1], c[2], c[3] } };
        }

        // The unit cube's corners (Unity's cube primitive, sized by its scale).
        public static readonly Vector3[] UnitCube =
        {
            new Vector3(-0.5f, -0.5f, -0.5f), new Vector3(0.5f, -0.5f, -0.5f), new Vector3(0.5f, 0.5f, -0.5f), new Vector3(-0.5f, 0.5f, -0.5f),
            new Vector3(-0.5f, -0.5f, 0.5f), new Vector3(0.5f, -0.5f, 0.5f), new Vector3(0.5f, 0.5f, 0.5f), new Vector3(-0.5f, 0.5f, 0.5f),
        };

        // A sphere's three circles (radius 0.5, sized by its scale), as the
        // model's spheroid outline (ModelGeometry.CreateCircle).
        public static List<Vector3[]> Sphere(out List<bool> loops)
        {
            loops = null;
            const int segments = 64;
            var o = new List<Vector3[]>(3);
            foreach (Vector3 axis in new[] { Vector3.right, Vector3.up, Vector3.forward })
            {
                Quaternion q = Quaternion.LookRotation(axis);
                var p = new Vector3[segments + 1];
                for (int i = 0; i <= segments; i++)
                {
                    float a = i * 2 * Mathf.PI / segments;
                    p[i] = q * new Vector3(Mathf.Cos(a) * 0.5f, Mathf.Sin(a) * 0.5f, 0f);
                }
                o.Add(p);
            }
            return o;
        }

        // A jet's cone (EventGeometry.CreateConeMesh: tip at 0, base ring at
        // vertices 1..n): its base ring.
        public static List<Vector3[]> Cone(Mesh mesh, out List<bool> loops)
        {
            Vector3[] v = mesh.vertices;
            int n = v.Length - 2;
            var ring = new Vector3[n];
            for (int i = 0; i < n; i++) ring[i] = v[i + 1];
            loops = new List<bool> { true };
            return new List<Vector3[]> { ring };
        }
    }
}
