using System;
using System.Collections.Generic;
using UnityEngine;
using VirtueCore.Shared;

namespace VirtueCore.Models
{
    public struct NameTagResult
    {
        public GameObject Text;
        public GameObject Line;
        public GameObject Pivot;
    }

    public struct PieceResult
    {
        public GameObject Piece;
        public List<GameObject> Lines;
        public NameTagResult? NameTag;
    }

    public struct ComponentsBuildResult
    {
        public List<GameObject> DetectorParts;
        public List<GameObject> LineObjects;
        public List<GameObject> NameTagObjects;
        public List<GameObject> Pivots;
        // Components that were skipped, one message each, worded for the
        // person who wrote the model file.
        public List<string> Warnings;
        // Sources[i] is the file entry DetectorParts[i] was built from (for
        // PartLookup).
        public List<Components> Sources;
        // "token" entries, in file order: where each is, in Unity space
        // (scaled, x mirrored like every other position). Not parts.
        public List<Vector3> Tokens;
    }

    // Pure geometry generation for model/detector components: every method
    // takes explicit parameters and returns what it built, rather than
    // reading or mutating a MonoBehaviour's own fields -- the calling
    // script (per-project) owns detectorParts/lineObjects/nameTagObjects/
    // pivots and does the appending itself (BuildComponents does this
    // bookkeeping internally and returns one aggregate result for the
    // common case of building an entire model file's components in one go).
    public static class ModelGeometry
    {
        // Function to normalize angles to [0, 360)
        public static float NormalizeAngle(float angle)
        {
            angle %= 360; // Get the remainder when divided by 360
            if (angle < 0) angle += 360; // Ensure positive angle
            return angle;
        }

        public static PieceResult MakeBlock(string name, float[] position, float[] size, float[] eulerAngle, float[] rgba, int renderQueue, bool isReal, float scale, float lineThickness, bool collidersOn)
        {
            // Create a new GameObject for the prism
            GameObject prism = new GameObject("Detector Piece", typeof(MeshFilter), typeof(MeshRenderer));
            prism.tag = "Detector";

            // Create the mesh
            Mesh mesh = new Mesh();

            // Set up vertices based on size array
            Vector3[] vertices = new Vector3[8]
            {
            new Vector3(-scale*size[0] / 2, -scale*size[1] / 2, -scale*size[2] / 2),
            new Vector3(scale*size[0] / 2, -scale*size[1] / 2, -scale*size[2] / 2),
            new Vector3(scale*size[0] / 2, scale*size[1] / 2, -scale*size[2] / 2),
            new Vector3(-scale*size[0] / 2, scale*size[1] / 2, -scale*size[2] / 2),
            new Vector3(-scale*size[0] / 2, -scale*size[1] / 2, scale*size[2] / 2),
            new Vector3(scale*size[0] / 2, -scale*size[1] / 2, scale*size[2] / 2),
            new Vector3(scale*size[0] / 2, scale*size[1] / 2, scale*size[2] / 2),
            new Vector3(-scale*size[0] / 2, scale*size[1] / 2, scale*size[2] / 2)
            };

            // Define triangles
            int[] triangles = new int[]
            {
            0, 2, 1, 0, 3, 2, // Back face
            4, 5, 6, 4, 6, 7, // Front face
            0, 1, 5, 0, 5, 4, // Bottom face
            2, 3, 7, 2, 7, 6, // Top face
            0, 4, 7, 0, 7, 3, // Left face
            1, 2, 6, 1, 6, 5,  // Right face

            2, 3, 0, 1, 2, 0, // Faces in reverse
            7, 6, 4, 6, 5, 4,
            4, 5, 0, 5, 1, 0,
            6, 7, 2, 7, 3, 2,
            3, 7, 0, 7, 4, 0,
            5, 6, 1, 6, 2, 1
            };

            mesh.vertices = vertices;
            mesh.triangles = triangles;

            prism.GetComponent<MeshFilter>().mesh = mesh;
            if (isReal)
            {
                MeshCollider meshCollider = prism.AddComponent<MeshCollider>();
                meshCollider.enabled = collidersOn;
            }

            // Material and color setup
            Material material = new Material(PartShader());

            Color color = new Color(rgba[0], rgba[1], rgba[2], rgba[3]);

            material.color = color;
            material.renderQueue = RenderOrder.DetectorQueue(renderQueue);

            prism.GetComponent<MeshRenderer>().sharedMaterial = material;

            // Create lines to outline the edges of the rectangular prism
            List<GameObject> lineObjects = new List<GameObject>();
            GameObject[] lines = new GameObject[12];
            int[,] edges = new int[12, 2]
            {
            {0, 1}, {1, 2}, {2, 3}, {3, 0}, // Back face
            {4, 5}, {5, 6}, {6, 7}, {7, 4}, // Front face
            {0, 4}, {1, 5}, {2, 6}, {3, 7}  // Connecting edges
            };


            if (isReal)
            {
                for (int i = 0; i < 12; i++)
                {
                    lines[i] = new GameObject("Line");
                    LineRenderer lineRenderer = lines[i].AddComponent<LineRenderer>();
                    lineRenderer.positionCount = 2;
                    lineRenderer.useWorldSpace = false;

                    lineRenderer.startWidth = lineThickness;
                    lineRenderer.endWidth = lineThickness;

                    lineRenderer.SetPosition(0, vertices[edges[i, 0]]);
                    lineRenderer.SetPosition(1, vertices[edges[i, 1]]);

                    lineRenderer.sharedMaterial = SharedMaterials.ModelLine(-1);

                    lines[i].transform.parent = prism.transform;
                    lines[i].transform.localPosition = Vector3.zero;
                    lines[i].SetActive(false);
                    lines[i].tag = "Line";
                    lineObjects.Add(lines[i]);
                }
            }

            // Set orientation and position
            prism.transform.eulerAngles = new Vector3(eulerAngle[0], -eulerAngle[1], eulerAngle[2]);
            prism.transform.position = new Vector3(-scale * position[0], scale * position[1], scale * position[2]);

            NameTagResult? nameTag = null;
            if (!String.Equals(name, ""))
            {
                nameTag = CreateNameTag(prism, name, eulerAngle, renderQueue, lineThickness);
            }

            return new PieceResult { Piece = prism, Lines = lineObjects, NameTag = nameTag };
        }

        // Number of corners a hexahedron's "vertices" must list.
        public const int HexahedronCornerCount = 8;

        // Returns null if `vertices` is a valid hexahedron corner list,
        // otherwise a short description of what's wrong with it.
        public static string ValidateHexahedronVertices(float[][] vertices)
        {
            if (vertices == null)
                return "needs \"vertices\": a list of 8 [x, y, z] corners";
            if (vertices.Length != HexahedronCornerCount)
                return "has " + vertices.Length + " vertices; it needs exactly 8";
            for (int i = 0; i < vertices.Length; i++)
            {
                if (vertices[i] == null || vertices[i].Length != 3)
                    return "vertex " + i + " isn't an [x, y, z] triple";
            }
            return null;
        }

        // A hexahedron's 8 local corners in Unity space: x mirrored and
        // everything scaled, the same file -> Unity convention as every
        // other position. Also used for event-file hexahedrons.
        public static Vector3[] HexahedronCorners(float[][] localVertices, float scale)
        {
            Vector3[] vertices = new Vector3[HexahedronCornerCount];
            for (int i = 0; i < HexahedronCornerCount; i++)
            {
                vertices[i] = new Vector3(-scale * localVertices[i][0], scale * localVertices[i][1], scale * localVertices[i][2]);
            }
            return vertices;
        }

        // The solid mesh for 8 corners (front face 0-3, back face 4-7). Also
        // used for event-file hexahedrons.
        public static Mesh BuildHexahedronMesh(Vector3[] vertices)
        {
            // The six quads, each as corner indices in order around the face.
            int[,] faces = new int[6, 4]
            {
                {0, 1, 2, 3}, // Front face
                {4, 5, 6, 7}, // Back face
                {0, 1, 5, 4}, // Side faces, one per front-face edge
                {1, 2, 6, 5},
                {2, 3, 7, 6},
                {3, 0, 4, 7}
            };

            // Both windings of every triangle, as MakeBlock does, so the
            // shape renders from inside and outside whichever way the user
            // ordered the corners (and despite the mirrored x axis).
            int[] triangles = new int[6 * 2 * 3 * 2];
            int t = 0;
            for (int f = 0; f < 6; f++)
            {
                int a = faces[f, 0], b = faces[f, 1], c = faces[f, 2], d = faces[f, 3];
                int[] quad = { a, b, c, a, c, d };
                for (int k = 0; k < quad.Length; k++) triangles[t++] = quad[k];
                for (int k = quad.Length - 1; k >= 0; k--) triangles[t++] = quad[k];
            }

            Mesh mesh = new Mesh();
            mesh.vertices = vertices;
            mesh.triangles = triangles;
            return mesh;
        }

        // A general 8-cornered solid. `vertices` are in the component's local
        // frame: corners 0-3 are the front face, 4-7 the back face in the
        // same winding (corner i joins corner i + 4). position and
        // eulerAngle then place that local shape exactly as they place a
        // block, so the same vertex list can be reused at several positions
        // and orientations. Faces don't have to be planar or parallel -- each
        // quad is split into two triangles along its 0-2 diagonal.
        public static PieceResult MakeHexahedron(string name, float[][] localVertices, float[] position, float[] eulerAngle, float[] rgba, int renderQueue, float scale, float lineThickness, bool collidersOn)
        {
            GameObject hexahedron = new GameObject("Detector Piece", typeof(MeshFilter), typeof(MeshRenderer));
            hexahedron.tag = "Detector";

            // Same file -> Unity axis convention as every other component
            // position: x is mirrored, everything is scaled by the model's
            // length unit/scale.
            Vector3[] vertices = HexahedronCorners(localVertices, scale);
            hexahedron.GetComponent<MeshFilter>().mesh = BuildHexahedronMesh(vertices);

            MeshCollider meshCollider = hexahedron.AddComponent<MeshCollider>();
            meshCollider.enabled = collidersOn;

            Material material = new Material(PartShader());
            material.color = new Color(rgba[0], rgba[1], rgba[2], rgba[3]);
            material.renderQueue = RenderOrder.DetectorQueue(renderQueue);
            hexahedron.GetComponent<MeshRenderer>().sharedMaterial = material;

            // Outline: the 12 edges.
            int[,] edges = new int[12, 2]
            {
                {0, 1}, {1, 2}, {2, 3}, {3, 0}, // Front face
                {4, 5}, {5, 6}, {6, 7}, {7, 4}, // Back face
                {0, 4}, {1, 5}, {2, 6}, {3, 7}  // Connecting edges
            };

            List<GameObject> lineObjects = new List<GameObject>();
            for (int i = 0; i < 12; i++)
            {
                GameObject line = new GameObject("Line");
                LineRenderer lineRenderer = line.AddComponent<LineRenderer>();
                lineRenderer.positionCount = 2;
                lineRenderer.useWorldSpace = false;
                lineRenderer.startWidth = lineThickness;
                lineRenderer.endWidth = lineThickness;
                lineRenderer.SetPosition(0, vertices[edges[i, 0]]);
                lineRenderer.SetPosition(1, vertices[edges[i, 1]]);
                lineRenderer.sharedMaterial = SharedMaterials.ModelLine(-1);

                line.transform.parent = hexahedron.transform;
                line.transform.localPosition = Vector3.zero;
                line.SetActive(false);
                line.tag = "Line";
                lineObjects.Add(line);
            }

            hexahedron.transform.eulerAngles = new Vector3(eulerAngle[0], -eulerAngle[1], eulerAngle[2]);
            hexahedron.transform.position = new Vector3(-scale * position[0], scale * position[1], scale * position[2]);

            NameTagResult? nameTag = null;
            if (!String.Equals(name, ""))
            {
                nameTag = CreateNameTag(hexahedron, name, eulerAngle, renderQueue, lineThickness);
            }

            return new PieceResult { Piece = hexahedron, Lines = lineObjects, NameTag = nameTag };
        }

        private const int LineSides = 12;

        // A line: drawn as event tracks are (a LineRenderer facing the
        // camera, in its plain colour), from one point to another. Its own z
        // axis runs along it and its position is its middle, so it fades and
        // explodes like any other part. The colour's alpha is its material's
        // (as the other parts', which tours fade), and it has no outline of
        // its own. A thin rod mesh, never drawn, gives it something to click
        // and a place for its name. start, end and thickness are in Unity
        // metres.
        public static PieceResult MakeLine(string name, Vector3 start, Vector3 end, float thickness, float[] rgba, int renderQueue, float lineThickness, bool collidersOn)
        {
            GameObject rod = new GameObject("Detector Piece", typeof(MeshFilter));
            rod.tag = "Detector";

            float half = 0.5f * (end - start).magnitude, r = 0.5f * thickness;
            const int n = LineSides;
            var vertices = new Vector3[2 * n];
            var triangles = new List<int>();
            for (int i = 0; i < n; i++)
            {
                float a = 2f * Mathf.PI * i / n;
                vertices[i] = new Vector3(r * Mathf.Cos(a), r * Mathf.Sin(a), -half);
                vertices[n + i] = new Vector3(r * Mathf.Cos(a), r * Mathf.Sin(a), half);
                int j = (i + 1) % n;
                triangles.AddRange(new[] { i, j, n + j, i, n + j, n + i });
            }
            for (int i = 1; i < n - 1; i++)   // the two ends
                triangles.AddRange(new[] { 0, i + 1, i, n, n + i, n + i + 1 });
            var mesh = new Mesh { vertices = vertices };
            mesh.SetTriangles(triangles, 0);
            rod.GetComponent<MeshFilter>().mesh = mesh;

            MeshCollider meshCollider = rod.AddComponent<MeshCollider>();
            meshCollider.enabled = collidersOn;

            LineRenderer lineRenderer = rod.AddComponent<LineRenderer>();
            lineRenderer.positionCount = 2;
            lineRenderer.useWorldSpace = false;
            lineRenderer.startWidth = thickness;
            lineRenderer.endWidth = thickness;
            lineRenderer.SetPosition(0, new Vector3(0f, 0f, -half));
            lineRenderer.SetPosition(1, new Vector3(0f, 0f, half));
            var color = new Color(rgba[0], rgba[1], rgba[2], 1f);
            lineRenderer.startColor = color;
            lineRenderer.endColor = color;
            // (its own material: its queue is set per part, and tours fade
            // its alpha)
            bool glows = glowing >= 0f && VirtueCore.Shared.EventMaterials.GlowLineShader != null;
            Material material = new Material(glows
                ? VirtueCore.Shared.EventMaterials.GlowLineShader : Cutaway.LineShader) { name = "Line" };
            material.color = new Color(1f, 1f, 1f, rgba[3]);
            if (glows)
            {
                material.SetFloat("_Glow", Mathf.Clamp01(glowing));
                material.SetFloat("_Cut", 1f);   // (cut away with the model)
            }
            material.renderQueue = RenderOrder.DetectorQueue(renderQueue);
            lineRenderer.sharedMaterial = material;
            lineRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lineRenderer.receiveShadows = false;

            rod.transform.rotation = Quaternion.LookRotation(end - start);
            rod.transform.position = 0.5f * (start + end);

            NameTagResult? nameTag = null;
            if (!String.IsNullOrEmpty(name))
                nameTag = CreateNameTag(rod, name, new float[] { 0f, 0f, 0f }, renderQueue, lineThickness);

            return new PieceResult { Piece = rod, Lines = new List<GameObject>(), NameTag = nameTag };
        }

        // A glow sprite's mesh (Hidden/VIRTUE/EventGlow, standing still):
        // one quad, its corners all at the middle for the shader to spread,
        // size across; white, so the colour is the material's _Color.
        public static Mesh GlowQuad(float size, int number, float glow = 1f)
        {
            var corners = new Vector2[] { new Vector2(-1f, -1f), new Vector2(1f, -1f), new Vector2(1f, 1f), new Vector2(-1f, 1f) };
            var info = new List<Vector4>();
            var zero = new List<Vector4>();
            for (int k = 0; k < 4; k++)
            {
                // size, shown from and until (always), dither offset
                info.Add(new Vector4(size, -1e30f, 1e30f, (number * 37) % 1009));
                zero.Add(Vector4.zero);
            }
            var mesh = new Mesh { name = "Glow" };
            mesh.vertices = new Vector3[4];               // all at the middle; the shader spreads them
            var white = new List<Vector4> { Vector4.one, Vector4.one, Vector4.one, Vector4.one };   // (the colour is the material's, as tours fade it)
            mesh.SetUVs(0, info);
            mesh.SetUVs(1, zero);
            mesh.SetUVs(2, zero);
            mesh.SetUVs(3, zero);
            mesh.SetUVs(4, new List<Vector2>(corners));
            mesh.SetUVs(5, white);
            mesh.SetUVs(6, white);
            float g = Mathf.Clamp01(glow);   // (the glow's profile, Hidden/VIRTUE/EventGlow)
            mesh.SetUVs(7, new List<Vector2> { new Vector2(g, 0f), new Vector2(g, 0f), new Vector2(g, 0f), new Vector2(g, 0f) });
            mesh.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0);
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * size);
            return mesh;
        }

        // The glow g of the component being built (a line's: see MakeLine),
        // negative for none.
        [ThreadStatic] private static float glowing = -1f;

        // A part's shader: Hidden/VIRTUE/ModelDiffuse (Transparent/Diffuse,
        // with the cutaway: Cutaway). (Glow is for spheroids and lines only.)
        private static Shader PartShader() => Cutaway.PartShader;

        // A glowing spheroid ("glow": a number g from 0 to 1, or true): light
        // that always faces the camera (Hidden/VIRTUE/ModelGlow), at g = 1
        // brightest in the middle and fading to nothing at its edge, at
        // g = 0 a crisp, even disc; the shape of its spheroid's outline
        // on screen: round for a sphere, an ellipse for a stretched or
        // flattened one, turned with it. Light, haze, far stars, gas. It has
        // no outline or name tag and can't be clicked.
        public static PieceResult MakeGlow(Components data, float scale, float[] rgba, int renderQueue, int number)
        {
            GameObject glow = new GameObject("Detector Piece", typeof(MeshFilter), typeof(MeshRenderer));
            glow.tag = "Detector";
            float[] p = data.position ?? new float[] { 0f, 0f, 0f };
            Vector3 position = new Vector3(-scale * p[0], scale * p[1], scale * p[2]);
            // (white: the colour is the material's, as tours fade it)
            glow.GetComponent<MeshFilter>().sharedMesh = GlowMesh(new List<Components> { data }, scale, position, number, false);
            MeshRenderer renderer = glow.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = GlowMaterial(new Color(rgba[0], rgba[1], rgba[2], rgba[3]), renderQueue, "Glow");
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            glow.transform.position = position;
            return new PieceResult { Piece = glow, Lines = new List<GameObject>(), NameTag = null };
        }

        private static Material GlowMaterial(Color color, int renderQueue, string name)
        {
            Shader shader = Resources.Load<Shader>("VirtueShaders/ModelGlow");
            var material = new Material(shader != null ? shader : Shader.Find("Transparent/Diffuse")) { name = name };
            material.color = color;
            material.renderQueue = RenderOrder.DetectorQueue(renderQueue);
            return material;
        }

        // A glow's size, more than 0 (its largest), or a warning and 0.
        private static float GlowSize(Components c, List<string> warnings)
        {
            float size = c.size == null || c.size.Length == 0 ? 0f : Mathf.Max(c.size);
            if (size > 0f) return size;
            string label = string.IsNullOrEmpty(c.name) ? "a glow" : "glow \"" + c.name + "\"";
            string warning = "Skipped " + label + ": its \"size\" must be more than 0.";
            warnings?.Add(warning);
            Debug.LogWarning(warning);
            return 0f;
        }

        // The quads of glows (ModelGlow's streams), each at its place less
        // origin: every corner at the middle, for the shader to spread, with
        // its spheroid as S = M M^T (M's columns its half-axes, turned as a
        // spheroid part is: size across x, y, z, then rotation), and its
        // colour (or white).
        private static Mesh GlowMesh(List<Components> members, float scale, Vector3 origin, int number, bool ownColors)
        {
            int n = members.Count;
            var vertices = new Vector3[4 * n];
            var info = new Vector4[4 * n];
            var s0 = new Vector4[4 * n];
            var s1 = new Vector2[4 * n];
            var corners = new Vector2[4 * n];
            var color = new Vector4[4 * n];
            var glow = new Vector2[4 * n];
            var triangles = new int[6 * n];
            Bounds bounds = default;
            for (int i = 0; i < n; i++)
            {
                Components c = members[i];
                float[] p = c.position ?? new float[] { 0f, 0f, 0f };
                Vector3 centre = new Vector3(-scale * p[0], scale * p[1], scale * p[2]) - origin;
                float[] size = c.size;
                float sx = 0.5f * scale * (size.Length > 0 ? size[0] : 0f);
                float sy = size.Length > 1 ? 0.5f * scale * size[1] : sx;   // (one number: round)
                float sz = size.Length > 2 ? 0.5f * scale * size[2] : sx;
                float[] e = c.euler_angles_deg ?? new float[] { 0f, 0f, 0f };
                Quaternion turn = e.Length >= 3 ? Quaternion.Euler(e[0], -e[1], e[2]) : Quaternion.identity;
                Vector3 ax = turn * new Vector3(sx, 0f, 0f), ay = turn * new Vector3(0f, sy, 0f), az = turn * new Vector3(0f, 0f, sz);
                float Sij(int a, int b) => ax[a] * ax[b] + ay[a] * ay[b] + az[a] * az[b];
                var m0 = new Vector4(Sij(0, 0), Sij(1, 1), Sij(2, 2), Sij(0, 1));
                var m1 = new Vector2(Sij(0, 2), Sij(1, 2));
                float[] rgba = c.color_rgba ?? new float[] { 1f, 1f, 1f, 1f };
                Vector4 col = ownColors ? new Vector4(rgba[0], rgba[1], rgba[2], rgba[3]) : Vector4.one;
                for (int k = 0; k < 4; k++)
                {
                    int v = 4 * i + k;
                    vertices[v] = centre;
                    info[v] = new Vector4(0f, 0f, 0f, ((number + i) * 37) % 1009);
                    s0[v] = m0;
                    s1[v] = m1;
                    corners[v] = new Vector2(k == 1 || k == 2 ? 1f : -1f, k >= 2 ? 1f : -1f);
                    color[v] = col;
                    glow[v] = new Vector2(Mathf.Clamp01(c.glow), 0f);
                }
                int t = 6 * i, b0 = 4 * i;
                triangles[t] = b0; triangles[t + 1] = b0 + 2; triangles[t + 2] = b0 + 1;
                triangles[t + 3] = b0; triangles[t + 4] = b0 + 3; triangles[t + 5] = b0 + 2;
                var box = new Bounds(centre, 2f * Mathf.Max(sx, sy, sz) * Vector3.one);
                if (i == 0) bounds = box; else bounds.Encapsulate(box);
            }
            var mesh = new Mesh { name = n == 1 ? "Glow" : "Glow Field", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            mesh.vertices = vertices;
            mesh.SetUVs(0, info);
            mesh.SetUVs(1, s0);
            mesh.SetUVs(2, s1);
            mesh.SetUVs(4, corners);
            mesh.SetUVs(5, color);
            mesh.SetUVs(7, glow);
            mesh.SetTriangles(triangles, 0);
            mesh.bounds = bounds;
            return mesh;
        }
        // The type names BuildComponents takes as a spheroid (after the
        // token, line, hexahedron, toroid and block checks).
        private static bool IsSpheroidType(string type)
        {
            string t = (type ?? "").ToLowerInvariant().Trim();
            return t != "token" && t != "line" && !t.Contains("hex") && !t.Contains("t") && !t.Contains("b") && t.Contains("s");
        }

        // Glowing spheroids that share a group and a draw order, as one part:
        // one mesh of glows (as MakeGlow's), so tens of thousands can show
        // at once -- the stars of a sky, the galaxies of a survey, its gas.
        // Tours show, hide and fade them together, by their group (the part
        // carries the first one's place in the file).
        public static PieceResult MakeGlowField(List<Components> members, float scale, int renderQueue, int number, List<string> warnings)
        {
            var shown = members.FindAll(c => GlowSize(c, warnings) > 0f);
            var go = new GameObject("Detector Piece", typeof(MeshFilter), typeof(MeshRenderer));
            go.tag = "Detector";
            go.GetComponent<MeshFilter>().sharedMesh = GlowMesh(shown, scale, Vector3.zero, number, true);
            MeshRenderer renderer = go.GetComponent<MeshRenderer>();
            // (each glow's colour is its own; tours fade this alpha)
            renderer.sharedMaterial = GlowMaterial(Color.white, renderQueue, "Glow Field");
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return new PieceResult { Piece = go, Lines = new List<GameObject>(), NameTag = null };
        }
        // The explode slider for a glow field: its glows' places are in its
        // mesh (the part itself stays at the middle, so moving it does
        // nothing), so the shader multiplies them by `spread`, as the slider
        // does a part's place. Their sizes are kept. Other parts are left.
        public static void SpreadGlowField(GameObject part, float spread)
        {
            if (part == null) return;
            MeshRenderer renderer = part.GetComponent<MeshRenderer>();
            MeshFilter filter = part.GetComponent<MeshFilter>();
            if (renderer == null || filter == null || filter.sharedMesh == null) return;
            Material material = renderer.sharedMaterial;
            // (by its mesh: its material may have been copied, renamed "... (Instance)")
            if (material == null || filter.sharedMesh.name != "Glow Field" || !material.HasProperty("_Spread")) return;
            material.SetFloat("_Spread", spread);
            // Culled by its bounds, which spread too (the glows' sizes don't).
            Bounds b = filter.sharedMesh.bounds;
            renderer.localBounds = new Bounds(b.center * spread, b.size * Mathf.Max(spread, 1f));
        }

        public static PieceResult MakeSpheroid(string name, float[] position, float[] size, float[] eulerAngle, float[] rgba, int renderQueue, float scale, float lineThickness, bool collidersOn)
        {
            float[] clear = { 0, 0, 0, 0 };

            // --- build hidden supporting block ---
            PieceResult hiddenBlockResult = MakeBlock(name, position, size, eulerAngle, clear, renderQueue, false, scale, lineThickness, collidersOn);
            GameObject hiddenBlock = hiddenBlockResult.Piece;

            // --- build visible spheroid ---
            GameObject spheroid = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            spheroid.tag = "Detector";

            // parent the hidden block under the sphere
            hiddenBlock.transform.parent = spheroid.transform;
            hiddenBlock.SetActive(false);

            // material
            Material material = new Material(PartShader());
            material.color = new Color(rgba[0], rgba[1], rgba[2], rgba[3]);
            material.renderQueue = RenderOrder.DetectorQueue(renderQueue);
            spheroid.GetComponent<Renderer>().material = material;

            // wireframe circles
            List<GameObject> lineObjects = new List<GameObject>();
            lineObjects.Add(CreateCircle(spheroid, Vector3.right, lineThickness));
            lineObjects.Add(CreateCircle(spheroid, Vector3.up, lineThickness));
            lineObjects.Add(CreateCircle(spheroid, Vector3.forward, lineThickness));

            // transform
            spheroid.transform.localScale = new Vector3(scale * size[0], scale * size[1], scale * size[2]);
            spheroid.transform.position = new Vector3(-scale * position[0], scale * position[1], scale * position[2]);
            spheroid.transform.eulerAngles = new Vector3(eulerAngle[0], -eulerAngle[1], eulerAngle[2]);

            MeshCollider meshCollider = spheroid.AddComponent<MeshCollider>();
            meshCollider.enabled = collidersOn;
            UnityEngine.Object.Destroy(spheroid.GetComponent<SphereCollider>());

            // *** only the spheroid is the tour-visible "component" (the hidden
            // block is parented under it but never added to DetectorParts) ***
            return new PieceResult { Piece = spheroid, Lines = lineObjects, NameTag = hiddenBlockResult.NameTag };
        }

        public static GameObject CreateCircle(GameObject parent, Vector3 axis, float lineThickness)
        {
            int segments = 64;
            float radius = 0.5f;
            GameObject lineObj = new GameObject("Wireframe Circle");
            LineRenderer lineRenderer = lineObj.AddComponent<LineRenderer>();

            lineRenderer.positionCount = segments + 1;
            lineRenderer.widthMultiplier = lineThickness;
            lineRenderer.sharedMaterial = SharedMaterials.ModelLine();

            for (int i = 0; i <= segments; i++)
            {
                float angle = i * 2 * Mathf.PI / segments;
                Vector3 point = new Vector3(Mathf.Cos(angle) * radius, Mathf.Sin(angle) * radius, 0);
                point = Quaternion.LookRotation(axis) * point;
                lineRenderer.SetPosition(i, point);
            }

            lineObj.transform.parent = parent.transform;
            lineObj.GetComponent<LineRenderer>().useWorldSpace = false;

            lineObj.SetActive(false);
            return lineObj;
        }

        public static PieceResult MakeToroid(string name, int sides, float[] position, float[] rLeft, float[] rRight, float[] length, float offsetIn, float[] eulerAngle, float[] rgba, int renderQueue, float scale, float lineThickness, bool collidersOn)
        {
            List<GameObject> lineObjects = new List<GameObject>();

            float lengthIn = scale * length[0];
            float lengthOut = scale * length[1];
            offsetIn = scale * offsetIn;
            float innerR = scale * rLeft[0];
            float outerR = scale * rLeft[1];
            float innerR2 = scale * rRight[0];
            float outerR2 = scale * rRight[1];
            float rotate = 0f;
            rotate = (float)rotate * (180.0f / Mathf.PI);

            if (sides % 2 == 0)
            {
                rotate = rotate + (360 / (sides * 2)) + 90;
            }
            else
            {
                rotate = rotate + 90;
            }
            Vector3[] vertices = new Vector3[sides * 4];
            int[] triangles = new int[sides * 12 * 4];
            GameObject[] lines = new GameObject[sides * 8];

            int index = 0;
            int lineIndex = 0;
            for (int i = 0; i < sides; i++)
            {
                float angle = (360f / sides) * i + rotate;
                double theta = Math.PI * angle / 180.0;
                vertices[index] = new Vector3(outerR * (float)Math.Cos(theta), outerR * (float)Math.Sin(theta), (-lengthOut / 2));
                index++;
                vertices[index] = new Vector3(innerR * (float)Math.Cos(theta), innerR * (float)Math.Sin(theta), (-lengthIn / 2) + offsetIn);
                index++;
                vertices[index] = new Vector3(outerR2 * (float)Math.Cos(theta), outerR2 * (float)Math.Sin(theta), (lengthOut / 2));
                index++;
                vertices[index] = new Vector3(innerR2 * (float)Math.Cos(theta), innerR2 * (float)Math.Sin(theta), (lengthIn / 2) + offsetIn);
                index++;

                float angle2 = (360f / sides) * (i + 1) + rotate;
                double theta2 = Math.PI * angle2 / 180.0;
                Vector3 start;
                Vector3 end;
                LineRenderer lr = new LineRenderer();
                for (float j = (-0.5f); j <= 0.5f; j++)
                {

                    start = new Vector3(outerR * (float)Math.Cos(theta), outerR * (float)Math.Sin(theta), j * lengthOut);
                    end = new Vector3(outerR * (float)Math.Cos(theta2), outerR * (float)Math.Sin(theta2), j * lengthOut);
                    if (j > 0)
                    {
                        start = new Vector3(outerR2 * (float)Math.Cos(theta), outerR2 * (float)Math.Sin(theta), j * lengthOut);
                        end = new Vector3(outerR2 * (float)Math.Cos(theta2), outerR2 * (float)Math.Sin(theta2), j * lengthOut);
                    }
                    lines[lineIndex] = new GameObject();

                    lines[lineIndex].transform.position = start;
                    lines[lineIndex].AddComponent<LineRenderer>();
                    lr = lines[lineIndex].GetComponent<LineRenderer>();
                    lr.sharedMaterial = SharedMaterials.ModelLine(-1);
                    lr.SetWidth(lineThickness, lineThickness);
                    lr.SetPosition(0, start);
                    lr.SetPosition(1, end);
                    lineIndex++;
                    if ((innerR != 0 && j < 0) ^ (innerR2 != 0 && j > 0))
                    {
                        start = new Vector3(innerR * (float)Math.Cos(theta), innerR * (float)Math.Sin(theta), (j * lengthIn) + offsetIn);
                        end = new Vector3(innerR * (float)Math.Cos(theta2), innerR * (float)Math.Sin(theta2), (j * lengthIn) + offsetIn);
                        if (j > 0)
                        {
                            start = new Vector3(innerR2 * (float)Math.Cos(theta), innerR2 * (float)Math.Sin(theta), (j * lengthIn) + offsetIn);
                            end = new Vector3(innerR2 * (float)Math.Cos(theta2), innerR2 * (float)Math.Sin(theta2), (j * lengthIn) + offsetIn);
                        }
                        lines[lineIndex] = new GameObject();

                        lines[lineIndex].transform.position = start;
                        lines[lineIndex].AddComponent<LineRenderer>();
                        lr = lines[lineIndex].GetComponent<LineRenderer>();
                        lr.sharedMaterial = SharedMaterials.ModelLine(-1);
                        lr.SetWidth(lineThickness, lineThickness);
                        lr.SetPosition(0, start);
                        lr.SetPosition(1, end);
                        lineIndex++;
                        if (sides <= 1)
                        {
                            start = new Vector3(outerR * (float)Math.Cos(theta), outerR * (float)Math.Sin(theta), j * lengthOut);
                            end = new Vector3(innerR * (float)Math.Cos(theta), innerR * (float)Math.Sin(theta), (j * lengthIn) + offsetIn);
                            if (j > 0)
                            {
                                start = new Vector3(outerR2 * (float)Math.Cos(theta), outerR2 * (float)Math.Sin(theta), j * lengthOut);
                                end = new Vector3(innerR2 * (float)Math.Cos(theta), innerR2 * (float)Math.Sin(theta), (j * lengthIn) + offsetIn);
                            }
                            lines[lineIndex] = new GameObject();

                            lines[lineIndex].transform.position = start;
                            lines[lineIndex].AddComponent<LineRenderer>();
                            lr = lines[lineIndex].GetComponent<LineRenderer>();
                            lr.sharedMaterial = SharedMaterials.ModelLine(-1);
                            lr.SetWidth(lineThickness, lineThickness);
                            lr.SetPosition(0, start);
                            lr.SetPosition(1, end);
                            lineIndex++;
                        }

                    }

                }
                if (sides <= 0)
                {
                    start = new Vector3(outerR * (float)Math.Cos(theta), outerR * (float)Math.Sin(theta), (-lengthOut / 2));
                    end = new Vector3(outerR2 * (float)Math.Cos(theta), outerR2 * (float)Math.Sin(theta), (lengthOut / 2));

                    lines[lineIndex] = new GameObject();

                    lines[lineIndex].transform.position = start;
                    lines[lineIndex].AddComponent<LineRenderer>();
                    lr = lines[lineIndex].GetComponent<LineRenderer>();
                    lr.sharedMaterial = SharedMaterials.ModelLine(100);
                    lr.SetWidth(lineThickness, lineThickness);
                    lr.SetPosition(0, start);
                    lr.SetPosition(1, end);
                    lineIndex++;

                    if (innerR > 0f && innerR2 > 0f)
                    {
                        start = new Vector3(innerR * (float)Math.Cos(theta), innerR * (float)Math.Sin(theta), (-lengthIn / 2) + offsetIn);
                        end = new Vector3(innerR2 * (float)Math.Cos(theta), innerR2 * (float)Math.Sin(theta), (lengthIn / 2) + offsetIn);
                        lines[lineIndex] = new GameObject();

                        // NOTE: preserved from the original -- this specific line
                        // object is added here AND again in the final collection
                        // loop below (only reachable when sides <= 0).
                        lineObjects.Add(lines[lineIndex]);
                        lines[lineIndex].transform.position = start;
                        lines[lineIndex].AddComponent<LineRenderer>();
                        lr = lines[lineIndex].GetComponent<LineRenderer>();
                        lr.sharedMaterial = SharedMaterials.ModelLine(-1);
                        lr.SetWidth(lineThickness, lineThickness);
                        lr.SetPosition(0, start);
                        lr.SetPosition(1, end);
                        lineIndex++;
                    }
                }

            }
            index = 0;

            //front and back faces
            for (int i = 0; i < sides; i++)
            {
                for (int j = 0; j <= 2; j = j + 2)
                {
                    //side 1
                    triangles[index] = (i * 4) + j;
                    index++;
                    triangles[index] = (((i + 1) * 4) % (sides * 4)) + j;
                    index++;
                    triangles[index] = ((i * 4) + 1) + j;
                    index++;
                    triangles[index] = ((i * 4) + 1) + j;
                    index++;
                    triangles[index] = (((i + 1) * 4) % (sides * 4)) + j;
                    index++;
                    triangles[index] = ((((i + 1) * 4) % (sides * 4)) + 1) + j;
                    index++;

                    //side 2
                    triangles[index] = ((((i + 1) * 4) % (sides * 4)) + 1) + j;
                    index++;
                    triangles[index] = (((i + 1) * 4) % (sides * 4)) + j;
                    index++;
                    triangles[index] = ((i * 4) + 1) + j;
                    index++;
                    triangles[index] = ((i * 4) + 1) + j;
                    index++;
                    triangles[index] = (((i + 1) * 4) % (sides * 4)) + j;
                    index++;
                    triangles[index] = (i * 4) + j;
                    index++;
                }
            }

            //inner and outer faces
            for (int i = 0; i < sides; i++)
            {
                for (int j = 0; j <= 1; j++)
                {
                    //outer pointing faces
                    triangles[index] = (i * 4) + j;
                    index++;
                    triangles[index] = (((i + 1) * 4) % (sides * 4)) + j;
                    index++;
                    triangles[index] = (i * 4) + 2 + j;
                    index++;
                    triangles[index] = (i * 4) + 2 + j;
                    index++;
                    triangles[index] = (((i + 1) * 4) % (sides * 4)) + j;
                    index++;
                    triangles[index] = (((i * 4) + 6) % (sides * 4)) + j;
                    index++;

                    //inner pointing faces
                    triangles[index] = (((i * 4) + 6) % (sides * 4)) + j;
                    index++;
                    triangles[index] = (((i + 1) * 4) % (sides * 4)) + j;
                    index++;
                    triangles[index] = (i * 4) + 2 + j;
                    index++;
                    triangles[index] = (i * 4) + 2 + j;
                    index++;
                    triangles[index] = (((i + 1) * 4) % (sides * 4)) + j;
                    index++;
                    triangles[index] = (i * 4) + j;
                    index++;
                }
            }

            Mesh mesh = new Mesh();

            mesh.vertices = vertices;
            mesh.triangles = triangles;

            GameObject gameObject = new GameObject("Detector Piece", typeof(MeshFilter), typeof(MeshRenderer));
            gameObject.tag = "Detector";
            gameObject.GetComponent<MeshFilter>().mesh = mesh;
            MeshCollider meshCollider = gameObject.AddComponent<MeshCollider>();
            meshCollider.enabled = collidersOn;

            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i] != null)
                {

                    lines[i].transform.parent = gameObject.transform;
                    lines[i].GetComponent<LineRenderer>().useWorldSpace = false;
                    lines[i].transform.position = new Vector3(0, 0, 0);
                    lineObjects.Add(lines[i]);
                    lines[i].SetActive(false);
                }
            }

            Material material = new Material(PartShader());
            Color color = new Color(rgba[0], rgba[1], rgba[2], rgba[3]);

            material.color = color;
            material.renderQueue = RenderOrder.DetectorQueue(renderQueue);

            gameObject.GetComponent<MeshRenderer>().sharedMaterial = material;

            gameObject.transform.eulerAngles = new Vector3(eulerAngle[0], -eulerAngle[1], eulerAngle[2]);

            gameObject.transform.position = new Vector3(-scale * position[0], scale * position[1], scale * position[2]);

            NameTagResult? nameTag = null;
            if (!String.Equals(name, ""))
            {
                nameTag = CreateNameTag(gameObject, name, eulerAngle, renderQueue, lineThickness);
            }

            return new PieceResult { Piece = gameObject, Lines = lineObjects, NameTag = nameTag };
        }

        public static NameTagResult CreateNameTag(GameObject gameObject, string name, float[] rot, int renderQueue, float lineThickness)
        {
            Vector3[] vertices = gameObject.GetComponent<MeshFilter>().mesh.vertices;
            // Create a new GameObject for the text
            GameObject textObject = new GameObject("NameTagText");
            TextMesh textMesh = textObject.AddComponent<TextMesh>();

            // Set text properties
            textMesh.text = name;
            textMesh.fontSize = 48; // Smaller font size
            textMesh.characterSize = 0.1f; // Smaller character size for better resolution
            textMesh.alignment = TextAlignment.Center; // Centered text

            // Calculate the upper-right corner of the mesh bounds
            Bounds bounds = gameObject.GetComponent<MeshFilter>().mesh.bounds;
            Vector3 upperRight = new Vector3(bounds.max.x, bounds.max.y, bounds.max.z);

            if (renderQueue % 2 == 0)
            {
                upperRight = new Vector3(bounds.max.x, bounds.min.y, bounds.max.z);
            }

            // Position the text near the upper-right corner of the mesh
            Vector3 offset = new Vector3(0.2f, 0.2f, 0.0f); // Adjust as needed for spacing
            textObject.transform.position = gameObject.transform.TransformPoint(upperRight + offset);

            if (renderQueue % 2 == 0)
            {
                textObject.transform.position = gameObject.transform.TransformPoint(upperRight - offset);
            }

            // Optionally scale the text if needed
            textObject.transform.localScale = new Vector3(0.3f, 0.3f, 0.3f); // Adjust scale for better sizing

            // Create a new GameObject for the line
            GameObject lineObject = new GameObject("Name Tag Line");
            LineRenderer lineRenderer = lineObject.AddComponent<LineRenderer>();

            // Set line material and appearance
            lineRenderer.sharedMaterial = SharedMaterials.ModelLine();
            lineRenderer.startWidth = lineThickness;
            lineRenderer.endWidth = lineThickness;
            lineRenderer.positionCount = 2;

            // Position of the bottom of the text
            Bounds textBounds = textObject.GetComponent<Renderer>().bounds;
            // Main logic for determining textBottomCenter
            Vector3 textBottomCenter = textBounds.center - new Vector3(0, textBounds.extents.y, 0);

            // Normalize rotation angles
            float normalizedX = NormalizeAngle(rot[0]);
            float normalizedY = NormalizeAngle(rot[1]);
            float normalizedZ = NormalizeAngle(rot[2]);

            bool isAngleBetween90And270 = (normalizedX > 90 && normalizedX < 270) ||
                                           (normalizedY > 90 && normalizedY < 270) ||
                                           (normalizedZ > 90 && normalizedZ < 270);

            if (isAngleBetween90And270 && renderQueue % 2 == 1)
            {
                textBottomCenter = textBounds.center + new Vector3(0, textBounds.extents.y, 0);
            }
            else if (isAngleBetween90And270 && renderQueue % 2 == 0)
            {
                textBottomCenter = textBounds.center - new Vector3(0, textBounds.extents.y, 0);
            }
            else if (renderQueue % 2 == 0)
            {
                textBottomCenter = textBounds.center + new Vector3(0, textBounds.extents.y, 0);
            }

            // Initialize the nearest vertex and minimum distance
            Vector3 nearestVertex = Vector3.zero;
            float minDistance = Mathf.Infinity;

            // Find the nearest vertex to the text's bottom center
            foreach (Vector3 vertex in vertices)
            {
                // Convert local vertex position to world space
                Vector3 worldVertex = gameObject.transform.TransformPoint(vertex);

                // Calculate the distance between the vertex and the text's bottom center
                float distance = Vector3.Distance(textBottomCenter, worldVertex);

                // If this vertex is closer than the previous, update nearest vertex
                if (distance < minDistance)
                {
                    minDistance = distance;
                    nearestVertex = worldVertex;
                }
            }

            // Assign positions for the line
            lineRenderer.SetPosition(0, textBottomCenter); // Start at the bottom of the text
            lineRenderer.SetPosition(1, nearestVertex); // End at the nearest vertex of the mesh

            lineObject.transform.parent = gameObject.transform;
            lineObject.GetComponent<LineRenderer>().useWorldSpace = false;
            lineObject.transform.position = Vector3.zero;
            lineObject.SetActive(false);

            // Create a parent GameObject for the pivot
            GameObject pivotObject = new GameObject("Text Pivot");
            pivotObject.transform.position = textBottomCenter; // Set the pivot position
            textObject.transform.SetParent(pivotObject.transform); // Make text a child of the pivot
            pivotObject.transform.parent = gameObject.transform;

            // Set the pivot's position to the bottom center
            pivotObject.transform.position = textBottomCenter;

            textObject.SetActive(false);
            textObject.transform.localScale = new Vector3(0.3f, 0.3f, 0.3f);

            return new NameTagResult { Text = textObject, Line = lineObject, Pivot = pivotObject };
        }

        // Bulk convenience wrapper: builds every component in sortedComponents
        // (already ordered by header.index, -1 treated as "last") and returns
        // one aggregate result. This is the buildSimModel dispatch loop moved
        // here verbatim -- JSON parsing, version checking, and the resulting
        // jsonRoot/detectorText/detectorPartAlphas bookkeeping stay in each
        // project's own script.
        public static ComponentsBuildResult BuildComponents(List<Components> sortedComponents, float scale, float lineThickness, bool collidersOn)
        {
            var result = new ComponentsBuildResult
            {
                DetectorParts = new List<GameObject>(),
                LineObjects = new List<GameObject>(),
                NameTagObjects = new List<GameObject>(),
                Pivots = new List<GameObject>(),
                Warnings = new List<string>(),
                Sources = new List<Components>(),
                Tokens = new List<Vector3>()
            };

            int detCount = 0;
            // Glowing spheroids sharing a group and a draw order: built as one
            // part (GlowField), when the first of them comes up.
            var glowFields = new Dictionary<string, List<Components>>();
            foreach (var c in sortedComponents)
                if (c != null && c.Glows && string.IsNullOrEmpty(c.skip_reason) && !string.IsNullOrWhiteSpace(c.group) &&
                    (c.type ?? "").ToLowerInvariant().Contains("s") && IsSpheroidType(c.type))
                {
                    string key = c.group.Trim().ToLowerInvariant() + "|" + c.index;
                    if (!glowFields.TryGetValue(key, out var members)) glowFields[key] = members = new List<Components>();
                    members.Add(c);
                }
            // Each part's requested queue (count - draw_order) before it is
            // clamped into the detector band, so ranking keeps every
            // distinct draw_order apart (see MoveToTransparentBand).
            var rawOrder = new List<int>();

            foreach (var data in sortedComponents)
            {
                string name = data.name;
                int index = (data.index == -1) ? detCount : data.index;

                float[] position = data.position;
                float[] eulerAngle = data.euler_angles_deg;
                float[] rgba = data.color_rgba;

                if (!string.IsNullOrEmpty(data.skip_reason))
                {
                    result.Warnings.Add(data.skip_reason);
                    Debug.LogWarning(data.skip_reason);
                    continue;
                }

                string typeLower = (data.type ?? "").ToLowerInvariant();
                glowing = data.glow;

                // Checked first: the older types below match on a single
                // letter, so a more specific name has to win before them.
                if (typeLower.Trim() == "token")
                {
                    float[] p = position ?? new float[] { 0f, 0f, 0f };
                    result.Tokens.Add(new Vector3(-scale * p[0], scale * p[1], scale * p[2]));
                    continue;
                }

                if (typeLower.Trim() == "line")
                {
                    bool ends = data.start != null && data.start.Length == 3 && data.end != null && data.end.Length == 3;
                    Vector3 from = ends ? new Vector3(-data.start[0], data.start[1], data.start[2]) * scale : Vector3.zero;
                    Vector3 to = ends ? new Vector3(-data.end[0], data.end[1], data.end[2]) * scale : Vector3.zero;
                    if (!((to - from).magnitude > 0f))
                    {
                        string label = string.IsNullOrEmpty(name) ? "a line" : "line \"" + name + "\"";
                        string warning = "Skipped " + label + ": it needs two different ends, \"start\" and \"end\", each [x, y, z].";
                        result.Warnings.Add(warning);
                        Debug.LogWarning(warning);
                        continue;
                    }

                    PieceResult piece = MakeLine(
                        name, from, to,
                        data.thickness >= 0f ? data.thickness * scale : VirtueCore.Events.EventGeometry.DefaultTrackWidth,
                        rgba,
                        sortedComponents.Count - index,
                        lineThickness, collidersOn);

                    AppendPiece(result, piece, data);
                    rawOrder.Add(sortedComponents.Count - index);
                    detCount++;
                }
                else if (typeLower.Contains("hex"))
                {
                    string problem = ValidateHexahedronVertices(data.vertices);
                    if (problem != null)
                    {
                        string label = string.IsNullOrEmpty(name) ? "a hexahedron" : "hexahedron \"" + name + "\"";
                        string warning = "Skipped " + label + ": it " + problem + ".";
                        result.Warnings.Add(warning);
                        Debug.LogWarning(warning);
                        continue;
                    }

                    PieceResult piece = MakeHexahedron(
                        name,
                        data.vertices,
                        position,
                        eulerAngle,
                        rgba,
                        sortedComponents.Count - index,
                        scale, lineThickness, collidersOn);

                    AppendPiece(result, piece, data);
                    rawOrder.Add(sortedComponents.Count - index);
                    detCount++;
                }
                else if (typeLower.Contains("t"))
                {
                    int sides = data.sides;

                    float[] rLeft = data.radii.left;
                    float[] rRight = data.radii.right;

                    if (rLeft[0] == -1)
                        rLeft = rRight;
                    else if (rRight[0] == -1)
                        rRight = rLeft;

                    float[] length = data.length;

                    if (length[0] == -1)
                        length[0] = length[1];
                    else if (length[1] == -1)
                        length[1] = length[0];

                    PieceResult piece = MakeToroid(
                        name,
                        sides,
                        position,
                        rLeft,
                        rRight,
                        length,
                        data.inner_offset,
                        eulerAngle,
                        rgba,
                        sortedComponents.Count - index,
                        scale, lineThickness, collidersOn);

                    AppendPiece(result, piece, data);
                    rawOrder.Add(sortedComponents.Count - index);
                    detCount++;
                }
                else if (typeLower.Contains("b"))
                {
                    PieceResult piece = MakeBlock(
                        name,
                        position,
                        data.size,
                        eulerAngle,
                        rgba,
                        sortedComponents.Count - index,
                        true,
                        scale, lineThickness, collidersOn);

                    AppendPiece(result, piece, data);
                    rawOrder.Add(sortedComponents.Count - index);
                    detCount++;
                }
                else if (typeLower.Contains("s") && data.Glows && !string.IsNullOrWhiteSpace(data.group) &&
                         glowFields.TryGetValue(data.group.Trim().ToLowerInvariant() + "|" + data.index, out var field) && field.Count > 1)
                {
                    if (field[0] != data) continue;   // (built with the first)
                    PieceResult piece = MakeGlowField(field, scale, sortedComponents.Count - index, detCount, result.Warnings);
                    AppendPiece(result, piece, data);
                    rawOrder.Add(sortedComponents.Count - index);
                    detCount++;
                }
                else if (typeLower.Contains("s") && data.Glows)
                {
                    if (!(GlowSize(data, result.Warnings) > 0f)) continue;
                    PieceResult piece = MakeGlow(data, scale, rgba, sortedComponents.Count - index, detCount);
                    AppendPiece(result, piece, data);
                    rawOrder.Add(sortedComponents.Count - index);
                    detCount++;
                }
                else if (typeLower.Contains("s"))
                {
                    PieceResult piece = MakeSpheroid(
                        name,
                        position,
                        data.size,
                        eulerAngle,
                        rgba,
                        sortedComponents.Count - index,
                        scale, lineThickness, collidersOn);

                    AppendPiece(result, piece, data);
                    rawOrder.Add(sortedComponents.Count - index);
                    detCount++;
                }
            }

            glowing = -1f;
            MoveToTransparentBand(result.DetectorParts, rawOrder);
            return result;
        }

        // See RenderOrder: re-ranks the parts' requested queues (count -
        // draw_order, rawOrder[i] for parts[i]) into the transparent band,
        // same order, so parts that share a draw_order sort back to front by
        // distance. The unclamped values are ranked: the materials' queues
        // were clamped into DetectorQueueMin..Max, which merged draw orders
        // past either end (a large model, or values above the part count --
        // e.g. the LHC tour model's 9244 and 9245 both clamped to 1).
        private static void MoveToTransparentBand(List<GameObject> parts, List<int> rawOrder)
        {
            var renderers = new List<(Renderer renderer, int raw)>();
            var distinct = new SortedSet<int>();
            for (int i = 0; i < parts.Count; i++)
            {
                GameObject part = parts[i];
                if (part == null) continue;
                var partRenderers = new List<Renderer>(part.GetComponentsInChildren<MeshRenderer>(true));
                // (a line part: its own LineRenderer; outlines' use shared
                // materials and aren't touched here)
                LineRenderer own = part.GetComponent<LineRenderer>();
                if (own != null) partRenderers.Add(own);
                foreach (Renderer r in partRenderers)
                {
                    // Each part has its own material.
                    Material m = r.sharedMaterial;
                    if (m == null) continue;
                    int raw = i < rawOrder.Count ? rawOrder[i] : m.renderQueue;
                    renderers.Add((r, raw));
                    distinct.Add(raw);
                }
            }
            if (distinct.Count == 0) return;

            var rankOf = new Dictionary<int, int>();
            int rank = 0;
            foreach (int q in distinct) rankOf[q] = rank++;
            foreach (var (r, raw) in renderers)
            {
                r.sharedMaterial.renderQueue = RenderOrder.DetectorTransparentQueue;
                r.sortingOrder = RenderOrder.DetectorSortingOrder(rankOf[raw], distinct.Count);
            }
        }

        private static void AppendPiece(ComponentsBuildResult result, PieceResult piece, Components source)
        {
            result.DetectorParts.Add(piece.Piece);
            result.Sources.Add(source);
            result.LineObjects.AddRange(piece.Lines);
            if (piece.NameTag.HasValue)
            {
                result.NameTagObjects.Add(piece.NameTag.Value.Text);
                result.NameTagObjects.Add(piece.NameTag.Value.Line);
                result.Pivots.Add(piece.NameTag.Value.Pivot);
            }
        }
    }
}
