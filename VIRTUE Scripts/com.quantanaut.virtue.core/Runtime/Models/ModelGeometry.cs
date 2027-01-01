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
        // A field part's name tags, one per named piece (null: none).
        public List<NameTagResult> MoreTags;
    }

    public struct ComponentsBuildResult
    {
        public List<GameObject> DetectorParts;
        public List<GameObject> LineObjects;
        // The edges of parts whose file asks for them (Components.wire 1):
        // on whatever the lines switch says.
        public List<GameObject> WireObjects;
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
        // One per file object that was built: its part, and its place in
        // the part's mesh when the part holds many (a glow or line field;
        // -1 for a part of its own). What tours name (PartLookup), so they
        // show and fade objects one by one however they're batched.
        public List<BuiltPiece> Pieces;
    }

    public struct BuiltPiece
    {
        public int Part;
        public int Slot;
        public Components Source;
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
            if (Tagged(name))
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

        // A triangle's one face (BuildHexahedronMesh).
        public static readonly int[] TriangleFace = { 0, 2, 1 };

        // An image's rectangle (its corners 0-3: bottom left, bottom right,
        // top right, top left as it reads), the picture across it from
        // corner 0 (u, v = 0) to corner 2 (1, 1), both windings.
        public static Mesh BuildImageMesh(Vector3[] vertices)
        {
            var mesh = new Mesh
            {
                vertices = new[] { vertices[0], vertices[1], vertices[2], vertices[3] },
                uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f) },
                triangles = new[] { 0, 1, 2, 0, 2, 3, 2, 1, 0, 3, 2, 0 }
            };
            mesh.RecalculateBounds();
            return mesh;
        }

        // The solid mesh for 8 corners (front face 0-3, back face 4-7). Also
        // used for event-file hexahedrons. triangle: a scene file's triangle
        // (corners A, B, C, C twice): its 3 corners and one face, seen only
        // from the side where A, B, C run counterclockwise in the file's
        // right-handed coordinates (the right-hand rule) as seen by the
        // viewer. Unity draws the face whose corners run clockwise on screen,
        // so the order is A, C, B (TriangleFace; checked in Lite).
        public static Mesh BuildHexahedronMesh(Vector3[] vertices, bool triangle = false)
        {
            if (triangle)
            {
                var face = new Mesh { vertices = new[] { vertices[0], vertices[1], vertices[2] }, triangles = TriangleFace };
                face.RecalculateBounds();
                return face;
            }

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
        // image: a scene file's image (the picture file's full path): its
        // rectangle (corners 0-3) drawn with the picture (BuildImageMesh,
        // ImageFiles), outlined by its 4 edges.
        public static PieceResult MakeHexahedron(string name, float[][] localVertices, float[] position, float[] eulerAngle, float[] rgba, int renderQueue, float scale, float lineThickness, bool collidersOn, bool triangle = false, string image = null)
        {
            GameObject hexahedron = new GameObject("Detector Piece", typeof(MeshFilter), typeof(MeshRenderer));
            hexahedron.tag = "Detector";

            // Same file -> Unity axis convention as every other component
            // position: x is mirrored, everything is scaled by the model's
            // length unit/scale.
            Vector3[] vertices = HexahedronCorners(localVertices, scale);
            hexahedron.GetComponent<MeshFilter>().mesh = image != null ? BuildImageMesh(vertices) : BuildHexahedronMesh(vertices, triangle);
            // (one-sided: stays so while cut, Cutaway)
            if (triangle) hexahedron.AddComponent<OneSided>();

            MeshCollider meshCollider = hexahedron.AddComponent<MeshCollider>();
            meshCollider.enabled = collidersOn;

            MeshRenderer partRenderer = hexahedron.GetComponent<MeshRenderer>();
            Material material = image != null
                ? ImageFiles.Material(image, partRenderer, rgba, true, out _)
                : new Material(PartShader()) { color = new Color(rgba[0], rgba[1], rgba[2], rgba[3]) };
            material.renderQueue = RenderOrder.DetectorQueue(renderQueue);
            partRenderer.sharedMaterial = material;

            // Outline: the 12 edges (a triangle's 3, an image's 4).
            int[,] edges = triangle ? new int[3, 2] { {0, 1}, {1, 2}, {2, 0} }
                : image != null ? new int[4, 2] { {0, 1}, {1, 2}, {2, 3}, {3, 0} } : new int[12, 2]
            {
                {0, 1}, {1, 2}, {2, 3}, {3, 0}, // Front face
                {4, 5}, {5, 6}, {6, 7}, {7, 4}, // Back face
                {0, 4}, {1, 5}, {2, 6}, {3, 7}  // Connecting edges
            };

            List<GameObject> lineObjects = new List<GameObject>();
            for (int i = 0; i < edges.GetLength(0); i++)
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
            if (Tagged(name))
            {
                nameTag = CreateNameTag(hexahedron, name, eulerAngle, renderQueue, lineThickness);
            }

            return new PieceResult { Piece = hexahedron, Lines = lineObjects, NameTag = nameTag };
        }

        // A scene file's 3D model (its file's full path, ModelFiles): a part
        // placed as a hexahedron is (position, eulerAngle), holding the model
        // in a child scaled by size times the file's unit (the model file's
        // numbers count as the world's length unit). TriLib loads it in the
        // background (ModelFiles.LoadInto); when it arrives it is lit by the
        // scene's lights or not (lit: its "accept_light"), tinted
        // by rgba, made solid (SolidModel), and its outline -- the 12 edges of
        // the box around it -- is put in place. Built empty until then.
        public static PieceResult MakeModel(string name, string file, float[] position, float[] eulerAngle, float[] size, float[] rgba,
                                            int renderQueue, float scale, float lineThickness, bool lit = false)
        {
            GameObject holder = new GameObject("Detector Piece", typeof(ModelObject));
            holder.tag = "Detector";
            var inner = new GameObject("3D Model");
            inner.transform.SetParent(holder.transform, false);
            Vector3 s = size != null && size.Length >= 3 ? new Vector3(size[0], size[1], size[2])
                      : size != null && size.Length == 1 ? Vector3.one * size[0] : Vector3.one;
            inner.transform.localScale = scale * s;

            var lineObjects = new List<GameObject>();
            var lines = new LineRenderer[12];
            for (int i = 0; i < 12; i++)
            {
                GameObject line = new GameObject("Line");
                LineRenderer lineRenderer = line.AddComponent<LineRenderer>();
                lineRenderer.positionCount = 2;
                lineRenderer.useWorldSpace = false;
                lineRenderer.startWidth = lineThickness;
                lineRenderer.endWidth = lineThickness;
                lineRenderer.sharedMaterial = SharedMaterials.ModelLine(-1);
                line.transform.parent = holder.transform;
                line.transform.localPosition = Vector3.zero;
                line.SetActive(false);
                line.tag = "Line";
                lineObjects.Add(line);
                lines[i] = lineRenderer;
            }

            holder.transform.eulerAngles = new Vector3(eulerAngle[0], -eulerAngle[1], eulerAngle[2]);
            holder.transform.position = new Vector3(-scale * position[0], scale * position[1], scale * position[2]);

            NameTagResult? nameTag = null;
            bool tagPlaced = tagOffset != null && tagOffset.Length >= 3;
            if (Tagged(name))
                nameTag = CreateNameTag(holder, name, eulerAngle, renderQueue, lineThickness);
            var tag = nameTag?.Pivot != null ? nameTag.Value.Pivot.GetComponent<VirtueCore.Events.ModelNameTag>() : null;

            Color tint = rgba != null && rgba.Length >= 4 ? new Color(rgba[0], rgba[1], rgba[2], rgba[3]) : Color.white;
            ModelFiles.LoadInto(inner, file, tint, lit, root =>
            {
                if (holder == null) return;
                // (solid: it hides the animated objects behind it)
                SolidModel.Mark(root);
                Bounds? box = ModelFiles.LocalBounds(inner);
                if (box == null) return;
                Matrix4x4 toHolder = holder.transform.worldToLocalMatrix * inner.transform.localToWorldMatrix;
                Bounds b = box.Value;
                var corners = new Vector3[8];
                for (int k = 0; k < 8; k++)
                    corners[k] = toHolder.MultiplyPoint3x4(b.center + Vector3.Scale(b.extents,
                        new Vector3((k & 1) == 0 ? -1 : 1, (k & 2) == 0 ? -1 : 1, (k & 4) == 0 ? -1 : 1)));
                int[,] edges = { {0, 1}, {2, 3}, {4, 5}, {6, 7}, {0, 2}, {1, 3}, {4, 6}, {5, 7}, {0, 4}, {1, 5}, {2, 6}, {3, 7} };
                for (int i = 0; i < 12; i++)
                {
                    if (lines[i] == null) continue;
                    lines[i].SetPosition(0, corners[edges[i, 0]]);
                    lines[i].SetPosition(1, corners[edges[i, 1]]);
                }
                // its name tag, made before the file arrived: now at the
                // corner of its world bounds (unless it has a position), its
                // line to the model's nearest point, as other objects' tags
                if (tag == null) return;
                Transform part = holder.transform;
                Vector3 at;
                if (tagPlaced) at = part.TransformPoint(tag.LocalAt);
                else
                {
                    var world = new Bounds(part.TransformPoint(corners[0]), Vector3.zero);
                    for (int k = 1; k < 8; k++) world.Encapsulate(part.TransformPoint(corners[k]));
                    at = world.max;
                }
                Vector3 end = part.TransformPoint(b.center);
                float bestD = float.MaxValue;
                foreach (MeshFilter f in root.GetComponentsInChildren<MeshFilter>(true))
                {
                    Mesh m = f.sharedMesh;
                    if (m == null || !m.isReadable) continue;
                    Vector3 q = NearestOnMesh(f.transform, m, at);
                    float d = (q - at).sqrMagnitude;
                    if (d < bestD) { bestD = d; end = q; }
                }
                foreach (SkinnedMeshRenderer r in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    Mesh m = r.sharedMesh;
                    if (m == null || !m.isReadable) continue;
                    Vector3 q = NearestOnMesh(r.transform, m, at);
                    float d = (q - at).sqrMagnitude;
                    if (d < bestD) { bestD = d; end = q; }
                }
                tag.Place(part.InverseTransformPoint(at), part.InverseTransformPoint(end));
            });

            return new PieceResult { Piece = holder, Lines = lineObjects, NameTag = nameTag };
        }

        private const int LineSides = 12;

        // A line's thin rod (radius r, along z from -half to half, its middle
        // at 0): what collisions meet and where its name tag goes. Never drawn.
        private static Mesh RodMesh(float half, float r)
        {
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            AddRod(vertices, triangles, new Vector3(0f, 0f, -half), new Vector3(0f, 0f, half), r);
            var mesh = new Mesh();
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            return mesh;
        }

        // The same rod from a to b, added to a mesh's lists (many lines' rods
        // in one collider: a line field's, ModelGeometry.SetFieldColliders).
        private static void AddRod(List<Vector3> vertices, List<int> triangles, Vector3 a, Vector3 b, float r)
        {
            const int n = LineSides;
            Quaternion turn = Quaternion.LookRotation(b - a);
            Vector3 middle = 0.5f * (a + b);
            float half = 0.5f * (b - a).magnitude;
            int first = vertices.Count;
            for (int i = 0; i < n; i++)
            {
                float t = 2f * Mathf.PI * i / n;
                vertices.Add(middle + turn * new Vector3(r * Mathf.Cos(t), r * Mathf.Sin(t), -half));
            }
            for (int i = 0; i < n; i++)
            {
                float t = 2f * Mathf.PI * i / n;
                vertices.Add(middle + turn * new Vector3(r * Mathf.Cos(t), r * Mathf.Sin(t), half));
            }
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                triangles.AddRange(new[] { first + i, first + j, first + n + j, first + i, first + n + j, first + n + i });
            }
            for (int i = 1; i < n - 1; i++)   // the two ends
                triangles.AddRange(new[] { first, first + i + 1, first + i, first + n, first + n + i, first + n + i + 1 });
        }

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
            rod.GetComponent<MeshFilter>().mesh = RodMesh(half, r);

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
            if (Tagged(name))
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
            // (the second time's place: none, so a still sprite of its own size)
            mesh.tangents = new Vector4[4];
            var white = new List<Vector4> { Vector4.one, Vector4.one, Vector4.one, Vector4.one };   // (the colour is the material's, as tours fade it)
            float g = Mathf.Clamp01(glow);   // (the glow's profile, Hidden/VIRTUE/EventGlow; at both times)
            var glows = new List<Vector2> { new Vector2(g, 0f), new Vector2(g, 0f), new Vector2(g, 0f), new Vector2(g, 0f) };
            mesh.SetUVs(0, info);
            mesh.SetUVs(1, zero);
            mesh.SetUVs(2, new List<Vector2>(corners));
            mesh.SetUVs(3, white);
            mesh.SetUVs(4, glows);
            mesh.SetUVs(5, zero);
            mesh.SetUVs(6, white);
            mesh.SetUVs(7, glows);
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
        // no outline and can't be clicked; a named one has a name tag, its
        // line ending on the spheroid's outline (GlowAnchor).
        public static PieceResult MakeGlow(Components data, float scale, float[] rgba, int renderQueue, int number, float lineThickness = 0.01f)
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
            NameTagResult? nameTag = null;
            if (Tagged(data.name) && !data.no_tag)
                nameTag = CreateNameTag(GlowAnchor(glow.transform, data, scale, Vector3.zero), data.name, new float[] { 0f, 0f, 0f }, renderQueue, lineThickness);
            return new PieceResult { Piece = glow, Lines = new List<GameObject>(), NameTag = nameTag };
        }

        // Where a glowing spheroid's name tag goes: a sphere's mesh, never
        // drawn, the spheroid's size and turn, at `at` in the glow's part (its
        // line ends on it; moved by the explode slider: FieldAnchor).
        private static GameObject GlowAnchor(Transform part, Components c, float scale, Vector3 at)
        {
            float[] size = c.size;
            float sx = scale * (size.Length > 0 ? size[0] : 0f);
            float sy = size.Length > 1 ? scale * size[1] : sx;
            float sz = size.Length > 2 ? scale * size[2] : sx;
            float[] e = c.euler_angles_deg ?? new float[] { 0f, 0f, 0f };
            var anchor = new GameObject("Glow Anchor", typeof(MeshFilter));
            anchor.transform.SetParent(part, false);
            anchor.transform.localPosition = at;
            anchor.transform.localRotation = e.Length >= 3 ? Quaternion.Euler(e[0], -e[1], e[2]) : Quaternion.identity;
            anchor.transform.localScale = new Vector3(sx, sy, sz);
            anchor.GetComponent<MeshFilter>().sharedMesh = SphereMesh();
            anchor.AddComponent<FieldAnchor>().home = at;
            return anchor;
        }

        private static Mesh sphereMesh;
        private static Mesh SphereMesh()
        {
            if (sphereMesh != null) return sphereMesh;
            GameObject s = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            sphereMesh = s.GetComponent<MeshFilter>().sharedMesh;
            UnityEngine.Object.Destroy(s);
            return sphereMesh;
        }

        // One glow's quad (Hidden/VIRTUE/ModelGlow) of a round spheroid 1
        // across at the middle, white, of glow g: its object's scale and
        // rotation stretch and turn it (an event's glowing spheroid,
        // EventGeometry.StretchedGlow).
        public static Mesh UnitGlow(int number, float glow) =>
            GlowMesh(new List<Components> { new Components
            {
                position = new float[] { 0f, 0f, 0f }, size = new float[] { 1f, 1f, 1f },
                euler_angles_deg = new float[] { 0f, 0f, 0f }, glow = glow
            } }, 1f, Vector3.zero, number, false);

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
                    glow[v] = new Vector2(Mathf.Clamp01(c.glow), i);   // (y: its place, for PieceStates)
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

        // Glowing spheroids that share a draw order (tags play no part), as
        // one part: one mesh of glows (as MakeGlow's), so tens of thousands
        // can show at once -- the stars of a sky, the galaxies of a survey,
        // its gas. Tours show, hide and fade each piece on its own
        // (PieceStates); the part takes its first member's place in the
        // drawing order, and its pieces are drawn back to front (DepthSorter).
        public static PieceResult MakeGlowField(List<Components> members, float scale, int renderQueue, int number, List<string> warnings,
                                                float lineThickness = 0.01f)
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
            DepthSorter.Attach(go, false);   // (near ones over far ones)
            // (a named glow's tag on an anchor of its own, as a line field's)
            List<NameTagResult> tags = null;
            foreach (Components c in shown)
            {
                if (!Tagged(c.name, c) || c.no_tag) continue;
                float[] p = c.position ?? new float[] { 0f, 0f, 0f };
                GameObject anchor = GlowAnchor(go.transform, c, scale, new Vector3(-scale * p[0], scale * p[1], scale * p[2]));
                tagOffset = c.name_position;   // (each member's own, from its middle)
                tagOrigin = null;
                tagSource = c;
                (tags ??= new List<NameTagResult>()).Add(CreateNameTag(anchor, c.name, new float[] { 0f, 0f, 0f }, renderQueue, lineThickness));
            }
            return new PieceResult { Piece = go, Lines = new List<GameObject>(), NameTag = null, MoreTags = tags };
        }
        // What parts of one kind are batched by: their draw order, and
        // nothing else. Tags and names never change how anything is drawn
        // (they only name parts, for tours and name tags).
        public static string BatchKey(Components c) => c.index.ToString(System.Globalization.CultureInfo.InvariantCulture);

        // A line that can go into a LineField: two different ends.
        private static bool LineFieldMember(Components c, float scale)
        {
            if ((c.type ?? "").Trim().ToLowerInvariant() != "line") return false;
            if (c.start == null || c.start.Length != 3 || c.end == null || c.end.Length != 3) return false;
            Vector3 from = new Vector3(-c.start[0], c.start[1], c.start[2]) * scale;
            Vector3 to = new Vector3(-c.end[0], c.end[1], c.end[2]) * scale;
            return (to - from).magnitude > 0f;
        }

        // Lines that share their draw order, as one part: one
        // mesh, a quad per line with its corners on its ends, turned to face
        // the camera and given its width by Hidden/VIRTUE/LineField (a
        // LineRenderer apiece makes the frame wait once there are thousands).
        // They look as MakeLine's do: their own colour, the material's alpha
        // for tours to fade, cut away with the model, spread by the explode
        // slider. Orbit Mouse's pick (ScenePick) finds each one. Tours show,
        // hide and fade them one by one (PieceStates). A named line has an
        // anchor of its own in the part (its rod, never drawn, where its name
        // tag goes, moved by the explode slider: FieldAnchor). Collisions get
        // the lines' rods only while they're on (SetFieldColliders).
        public static PieceResult MakeLineField(List<Components> members, float scale, int renderQueue, float lineThickness = 0.01f)
        {
            int n = members.Count;
            var specs = new LineSpec[n];
            for (int i = 0; i < n; i++)
            {
                Components c = members[i];
                float[] rgba = c.color_rgba;
                specs[i] = new LineSpec
                {
                    A = new Vector3(-c.start[0], c.start[1], c.start[2]) * scale,
                    B = new Vector3(-c.end[0], c.end[1], c.end[2]) * scale,
                    Width = c.thickness >= 0f ? c.thickness * scale : VirtueCore.Events.EventGeometry.DefaultTrackWidth,
                    Color = new Color(rgba[0], rgba[1], rgba[2], rgba.Length > 3 ? rgba[3] : 1f),
                    Glow = c.Glows ? c.glow : -1f,
                    Start = float.NegativeInfinity,
                    End = float.PositiveInfinity,
                    HasPrev = c.prev != null && c.prev.Length == 3,
                    HasNext = c.next != null && c.next.Length == 3
                };
                if (specs[i].HasPrev) specs[i].PrevA = new Vector3(-c.prev[0], c.prev[1], c.prev[2]) * scale;
                if (specs[i].HasNext) specs[i].NextB = new Vector3(-c.next[0], c.next[1], c.next[2]) * scale;
            }
            Mesh mesh = LineMesh(specs);

            var go = new GameObject("Detector Piece", typeof(MeshFilter), typeof(MeshRenderer));
            go.tag = "Detector";
            go.GetComponent<MeshFilter>().sharedMesh = mesh;
            MeshRenderer renderer = go.GetComponent<MeshRenderer>();
            var material = new Material(LineFieldShader != null ? LineFieldShader : Cutaway.LineShader) { name = "Line Field" };
            material.color = Color.white;   // (each line's colour is its own; tours fade this alpha)
            material.SetFloat("_Cut", 1f);
            material.renderQueue = RenderOrder.DetectorQueue(renderQueue);
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            DepthSorter.Attach(go, true);   // (near ones over far ones)
            List<NameTagResult> tags = null;
            for (int i = 0; i < n; i++)
            {
                Components c = members[i];
                if (!Tagged(c.name, c) || c.no_tag) continue;   // (the anchor is only for the tag)
                Vector3 a = specs[i].A, b = specs[i].B;
                float width = specs[i].Width;
                var anchor = new GameObject("Line Anchor", typeof(MeshFilter));
                anchor.transform.SetParent(go.transform, false);
                anchor.transform.localPosition = 0.5f * (a + b);
                anchor.transform.localRotation = Quaternion.LookRotation(b - a);
                anchor.GetComponent<MeshFilter>().mesh = RodMesh(0.5f * (b - a).magnitude, 0.5f * width);
                anchor.AddComponent<FieldAnchor>().home = anchor.transform.localPosition;
                tagOffset = c.name_position;   // (each member's own, from its middle)
                tagOrigin = null;
                tagSource = c;
                (tags ??= new List<NameTagResult>()).Add(CreateNameTag(anchor, c.name, new float[] { 0f, 0f, 0f }, renderQueue, lineThickness));
            }
            return new PieceResult { Piece = go, Lines = new List<GameObject>(), NameTag = null, MoreTags = tags };
        }

        public const string LineFieldMesh = "Line Field";

        // One line of a line field: its ends (the part's space), width, colour,
        // glow (g 0 to 1, or -1 for a plain line) and, for event lines, when it
        // shows (from Start to End, by the event's clock; LineField's _Timed).
        public struct LineSpec
        {
            public Vector3 A, B;
            public float Width;
            public Color Color;
            public float Glow;
            public float Start, End;
            // A piece of a bent curve: the points before A and after B (when
            // HasPrev / HasNext), so its ends meet its neighbours' mitred,
            // without overlapping them or leaving a gap.
            public Vector3 PrevA, NextB;
            public bool HasPrev, HasNext;
        }

        // A line field's mesh (Hidden/VIRTUE/LineField): a quad per line, its
        // corners on the line's ends, in the given order.
        public static Mesh LineMesh(IList<LineSpec> lines)
        {
            int n = lines.Count;
            var vertices = new Vector3[4 * n];
            var other = new Vector4[4 * n];
            var info = new Vector4[4 * n];
            var colors = new Color[4 * n];
            var glows = new Vector2[4 * n];   // x: g, 0 to 1, or -1 for a plain line; y: its place
            var beyond = new Vector4[4 * n];  // the neighbour's point past this end; w 1 if there is one
            var triangles = new int[6 * n];
            Bounds bounds = default;
            for (int i = 0; i < n; i++)
            {
                LineSpec s = lines[i];
                Vector3 a = s.A, b = s.B;
                float width = s.Width;
                int v = 4 * i;
                // corners: a left, a right, b right, b left
                vertices[v] = a; vertices[v + 1] = a; vertices[v + 2] = b; vertices[v + 3] = b;
                // (b's sides are mirrored: its "other" points back along the line)
                other[v] = new Vector4(b.x, b.y, b.z, -1f); other[v + 1] = new Vector4(b.x, b.y, b.z, 1f);
                other[v + 2] = new Vector4(a.x, a.y, a.z, -1f); other[v + 3] = new Vector4(a.x, a.y, a.z, 1f);
                info[v] = new Vector4(width, 0f, s.Start, s.End);
                info[v + 1] = new Vector4(width, 1f, s.Start, s.End);
                info[v + 2] = new Vector4(width, 1f, s.Start, s.End);
                info[v + 3] = new Vector4(width, 0f, s.Start, s.End);
                var g = new Vector2(s.Glow >= 0f ? Mathf.Clamp01(s.Glow) : -1f, i);   // (y: its place, for PieceStates)
                for (int k = 0; k < 4; k++) { colors[v + k] = s.Color; glows[v + k] = g; }
                if (s.HasPrev || s.HasNext)
                {
                    var pa = new Vector4(s.PrevA.x, s.PrevA.y, s.PrevA.z, s.HasPrev ? 1f : 0f);
                    var nb = new Vector4(s.NextB.x, s.NextB.y, s.NextB.z, s.HasNext ? 1f : 0f);
                    beyond[v] = pa; beyond[v + 1] = pa; beyond[v + 2] = nb; beyond[v + 3] = nb;
                }
                int q = 6 * i;
                triangles[q] = v; triangles[q + 1] = v + 1; triangles[q + 2] = v + 2;
                triangles[q + 3] = v; triangles[q + 4] = v + 2; triangles[q + 5] = v + 3;
                var box = new Bounds(0.5f * (a + b), new Vector3(Mathf.Abs(a.x - b.x), Mathf.Abs(a.y - b.y), Mathf.Abs(a.z - b.z)) + Vector3.one * width);
                if (i == 0) bounds = box; else bounds.Encapsulate(box);
            }
            var mesh = new Mesh { name = LineFieldMesh, indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            mesh.vertices = vertices;
            mesh.SetUVs(0, other);
            mesh.SetUVs(1, info);
            mesh.colors = colors;
            mesh.SetUVs(2, glows);
            // (always set, w 0 where there is none: a mesh without this
            // channel can read it as (0, 0, 0, 1), a neighbour at the origin,
            // which mitred every piece towards it, ragged and twisted)
            mesh.SetUVs(3, beyond);
            mesh.SetTriangles(triangles, 0);
            mesh.bounds = bounds;
            return mesh;
        }

        public static Shader LineFieldShader
        {
            get
            {
                if (lineFieldShader == null) lineFieldShader = Resources.Load<Shader>("VirtueShaders/LineField");
                return lineFieldShader;
            }
        }

        // Collisions with a line field's lines (gravity, walking): one
        // collider of all their rods, as separate lines each had one; built
        // when collisions go on and dropped when they go off, so viewing never
        // pays for it. Other parts are left.
        public static void SetFieldColliders(GameObject part, bool on)
        {
            if (part == null) return;
            MeshFilter filter = part.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null || filter.sharedMesh.name != LineFieldMesh) return;
            MeshCollider collider = part.GetComponent<MeshCollider>();
            if (!on)
            {
                if (collider != null)
                {
                    Mesh rods = collider.sharedMesh;
                    UnityEngine.Object.Destroy(collider);
                    if (rods != null) UnityEngine.Object.Destroy(rods);
                }
                return;
            }
            if (collider != null) { collider.enabled = true; return; }
            Mesh lines = filter.sharedMesh;
            Vector3[] v = lines.vertices;
            var widths = new List<Vector4>();
            lines.GetUVs(1, widths);
            Material m = part.GetComponent<Renderer>()?.sharedMaterial;
            float spread = m != null && m.HasProperty("_Spread") ? m.GetFloat("_Spread") : 1f;
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            for (int i = 0; 4 * i + 2 < v.Length; i++)
            {
                Vector3 a = v[4 * i], b = v[4 * i + 2], shift = 0.5f * (a + b) * (spread - 1f);
                AddRod(vertices, triangles, a + shift, b + shift, 0.5f * widths[4 * i].x);
            }
            var mesh = new Mesh { name = "Line Field Rods", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            part.AddComponent<MeshCollider>().sharedMesh = mesh;
        }
        private static Shader lineFieldShader;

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
            // (a line field the same way: each line's middle spreads, Hidden/VIRTUE/LineField)
            string mesh = filter.sharedMesh.name;
            if (material == null || (mesh != "Glow Field" && mesh != LineFieldMesh) || !material.HasProperty("_Spread")) return;
            material.SetFloat("_Spread", spread);
            // (a line field's named lines' anchors, with their name tags)
            foreach (FieldAnchor anchor in part.GetComponentsInChildren<FieldAnchor>(true))
                anchor.transform.localPosition = anchor.home * spread;
            // Culled by its bounds, which spread too (the glows' sizes don't).
            Bounds b = filter.sharedMesh.bounds;
            renderer.localBounds = new Bounds(b.center * spread, b.size * Mathf.Max(spread, 1f));
        }

        public static PieceResult MakeSpheroid(string name, float[] position, float[] size, float[] eulerAngle, float[] rgba, int renderQueue, float scale, float lineThickness, bool collidersOn)
        {
            GameObject spheroid = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            spheroid.tag = "Detector";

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

            // (its tag's line meets the spheroid's own surface)
            NameTagResult? nameTag = null;
            if (Tagged(name)) nameTag = CreateNameTag(spheroid, name, eulerAngle, renderQueue, lineThickness);
            return new PieceResult { Piece = spheroid, Lines = lineObjects, NameTag = nameTag };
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

        // A tube of any profile and arc (see Revolved), placed as a toroid
        // is; its outline lines start hidden, as the toroid's do.
        public static PieceResult MakeRevolved(string name, int sides, float[] zr, float[] arc, float[] position, float[] eulerAngle, float[] rgba, int renderQueue, float scale, float lineThickness, bool collidersOn)
        {
            var mesh = new Mesh();
            Revolved.Fill(mesh, zr, sides, arc, scale);
            GameObject gameObject = new GameObject("Detector Piece", typeof(MeshFilter), typeof(MeshRenderer));
            gameObject.tag = "Detector";
            gameObject.GetComponent<MeshFilter>().mesh = mesh;
            MeshCollider meshCollider = gameObject.AddComponent<MeshCollider>();
            meshCollider.enabled = collidersOn;

            var lineObjects = new List<GameObject>();
            List<Vector3[]> outline = Revolved.Outline(zr, sides, arc, scale, out List<bool> loops);
            for (int i = 0; i < outline.Count; i++)
            {
                var lineObj = new GameObject();
                LineRenderer lr = lineObj.AddComponent<LineRenderer>();
                lr.sharedMaterial = SharedMaterials.ModelLine(-1);
                lr.startWidth = lr.endWidth = lineThickness;
                lr.useWorldSpace = false;
                lr.loop = loops[i];
                lr.positionCount = outline[i].Length;
                lr.SetPositions(outline[i]);
                lineObj.transform.parent = gameObject.transform;
                lineObj.transform.localPosition = Vector3.zero;
                lineObj.SetActive(false);
                lineObjects.Add(lineObj);
            }

            Material material = new Material(PartShader());
            material.color = new Color(rgba[0], rgba[1], rgba[2], rgba[3]);
            material.renderQueue = RenderOrder.DetectorQueue(renderQueue);
            gameObject.GetComponent<MeshRenderer>().sharedMaterial = material;

            gameObject.transform.eulerAngles = new Vector3(eulerAngle[0], -eulerAngle[1], eulerAngle[2]);
            gameObject.transform.position = new Vector3(-scale * position[0], scale * position[1], scale * position[2]);

            NameTagResult? nameTag = null;
            if (Tagged(name)) nameTag = CreateNameTag(gameObject, name, eulerAngle, renderQueue, lineThickness);
            return new PieceResult { Piece = gameObject, Lines = lineObjects, NameTag = nameTag };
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
            if (Tagged(name))
            {
                nameTag = CreateNameTag(gameObject, name, eulerAngle, renderQueue, lineThickness);
            }

            return new PieceResult { Piece = gameObject, Lines = lineObjects, NameTag = nameTag };
        }

        // The object a name tag is being made for (set while BuildComponents
        // builds each object): its "name_position", the tag's place from the
        // object's position (file units; null: the standard place), that
        // position in Unity units (null: the piece's own), and the file's scale.
        private static float[] tagOffset;
        private static Vector3? tagOrigin;
        private static float tagUnits = 1f;

        // The object being built (set while BuildComponents builds each one;
        // a field's members, each in turn, as their tags are made).
        private static Components tagSource;

        // While a tour loads or plays: which objects get a tag built (null:
        // the tour's static objects', NameTagLabel.TourStaticTags). EventModel
        // sets its own around its builds.
        public static System.Func<Components, bool> TourTagFilter;

        // Whether a piece named `name` (file object c: null, the one being
        // built) gets a name tag: any name, except while a tour loads or
        // plays, when only objects some scene lists in objects.name_tags get
        // one (the model is rebuilt, tags and all, after the tour).
        private static bool Tagged(string name, Components c = null)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (!VirtueCore.Events.NameTagLabel.InTour) return true;
            var filter = TourTagFilter ?? VirtueCore.Events.NameTagLabel.TourStaticTags;
            return filter != null && filter(c ?? tagSource);
        }

        // A model object's name tag: its name in a bubble, facing the camera
        // and the same size on screen at any distance, with a line from the
        // bubble's bottom to the object's nearest point. Every tag sits the
        // same way from its object, up and to the right of the corner of its
        // bounds (+x, +y, +z), unless the object gives "name_position": then
        // the bubble's bottom is there, from the object's position. Drawn with
        // every other model tag (NameTagBatch); the tag follows the object
        // (ModelNameTag), so the explode slider carries it along. One handle
        // object stands for the tag (its text, line and pivot alike): turned
        // on and off with the tag switch.
        public static NameTagResult CreateNameTag(GameObject gameObject, string name, float[] rot, int renderQueue, float lineThickness)
        {
            Transform part = gameObject.transform;
            MeshFilter filter = gameObject.GetComponent<MeshFilter>();
            Mesh mesh = filter != null ? filter.sharedMesh : null;

            bool placed = tagOffset != null && tagOffset.Length >= 3;
            Vector3 at;
            if (placed)
            {
                Vector3 origin = tagOrigin ?? part.position;
                at = origin + new Vector3(-tagOffset[0], tagOffset[1], tagOffset[2]) * tagUnits;
            }
            else at = WorldBounds(part, mesh).max;
            Vector3 end = mesh != null ? NearestOnMesh(part, mesh, at) : part.position;

            var handle = new GameObject("Name Tag");
            handle.transform.position = at;
            var tag = handle.AddComponent<VirtueCore.Events.ModelNameTag>();
            tag.Set(part, name, part.InverseTransformPoint(at), part.InverseTransformPoint(end), !placed);
            tag.Source = tagSource;
            handle.SetActive(false);
            return new NameTagResult { Text = handle, Line = handle, Pivot = handle };
        }

        // A piece's bounds in world space (its mesh's corners moved), or its
        // position alone without a mesh.
        private static Bounds WorldBounds(Transform t, Mesh mesh)
        {
            if (mesh == null) return new Bounds(t.position, Vector3.zero);
            Bounds local = mesh.bounds;
            var b = new Bounds(t.TransformPoint(local.min), Vector3.zero);
            for (int i = 1; i < 8; i++)
                b.Encapsulate(t.TransformPoint(new Vector3((i & 1) != 0 ? local.max.x : local.min.x,
                                                           (i & 2) != 0 ? local.max.y : local.min.y,
                                                           (i & 4) != 0 ? local.max.z : local.min.z)));
            return b;
        }

        // The point of a piece's surface (its mesh's triangles, in world
        // space) nearest to p.
        private static Vector3 NearestOnMesh(Transform t, Mesh mesh, Vector3 p)
        {
            Vector3[] v = mesh.vertices;
            int[] tri = mesh.triangles;
            if (v.Length == 0) return t.position;
            var w = new Vector3[v.Length];
            for (int i = 0; i < v.Length; i++) w[i] = t.TransformPoint(v[i]);
            Vector3 best = w[0];
            float bestD = (p - best).sqrMagnitude;
            for (int i = 0; i + 2 < tri.Length; i += 3)
            {
                Vector3 q = NearestOnTriangle(p, w[tri[i]], w[tri[i + 1]], w[tri[i + 2]]);
                float d = (p - q).sqrMagnitude;
                if (d < bestD) { bestD = d; best = q; }
            }
            if (tri.Length < 3)
                foreach (Vector3 q in w) { float d = (p - q).sqrMagnitude; if (d < bestD) { bestD = d; best = q; } }
            return best;
        }

        // (the usual closest-point test: a corner, an edge or the face)
        internal static Vector3 NearestOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 ab = b - a, ac = c - a, ap = p - a;
            float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0f && d2 <= 0f) return a;
            Vector3 bp = p - b;
            float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0f && d4 <= d3) return b;
            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0f && d1 >= 0f && d3 <= 0f) return a + ab * (d1 / (d1 - d3));
            Vector3 cp = p - c;
            float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0f && d5 <= d6) return c;
            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0f && d2 >= 0f && d6 <= 0f) return a + ac * (d2 / (d2 - d6));
            float va = d3 * d6 - d5 * d4;
            if (va <= 0f && (d4 - d3) >= 0f && (d5 - d6) >= 0f) return b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6)));
            float denom = 1f / (va + vb + vc);
            return a + ab * (vb * denom) + ac * (vc * denom);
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
                WireObjects = new List<GameObject>(),
                NameTagObjects = new List<GameObject>(),
                Pivots = new List<GameObject>(),
                Warnings = new List<string>(),
                Sources = new List<Components>(),
                Tokens = new List<Vector3>(),
                Pieces = new List<BuiltPiece>()
            };

            int detCount = 0;
            // Glowing spheroids with the same draw order: built as one part (GlowField), when the
            // first of them comes up. Lines the same way (LineField), plain
            // and glowing together; a named line stays a part of its own (its
            // name tag goes with it).
            var glowFields = new Dictionary<string, List<Components>>();
            var lineFields = new Dictionary<string, List<Components>>();
            foreach (var c in sortedComponents)
            {
                if (c == null || !string.IsNullOrEmpty(c.skip_reason)) continue;
                string key = BatchKey(c);
                Dictionary<string, List<Components>> fields = null;
                if (c.Glows && (c.type ?? "").ToLowerInvariant().Contains("s") && IsSpheroidType(c.type))
                    fields = glowFields;
                else if (LineFieldMember(c, scale))
                {
                    fields = lineFields;
                }
                if (fields == null) continue;
                if (!fields.TryGetValue(key, out var members)) fields[key] = members = new List<Components>();
                members.Add(c);
            }
            // Each part's requested queue (count - DrawPlace) before it is
            // clamped into the detector band, so ranking keeps every
            // distinct draw order apart (see MoveToTransparentBand).
            var rawOrder = new List<long>();
            tagUnits = scale;

            foreach (var data in sortedComponents)
            {
                string name = data.name;
                tagSource = data;
                // (its tag's place, from its position; a line's from its middle)
                tagOffset = data.name_position;
                tagOrigin = data.start != null && data.start.Length == 3 && data.end != null && data.end.Length == 3
                    ? 0.5f * scale * new Vector3(-data.start[0] - data.end[0], data.start[1] + data.end[1], data.start[2] + data.end[2])
                    : data.position != null && data.position.Length >= 3
                        ? scale * new Vector3(-data.position[0], data.position[1], data.position[2])
                        : (Vector3?)null;
                int index = (data.index == -1 && !data.draw_order_given) ? detCount : data.index;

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

                if (typeLower.Trim() == "model")
                {
                    if (string.IsNullOrEmpty(data.model_file)) continue;
                    PieceResult piece = MakeModel(name, data.model_file, position, eulerAngle, data.size, rgba,
                        sortedComponents.Count - index, scale, lineThickness, data.accept_light);
                    AppendPiece(result, piece, data);
                    rawOrder.Add(sortedComponents.Count - (data.index == -1 && !data.draw_order_given ? index : DrawPlace(data)));
                    detCount++;
                    continue;
                }

                if (typeLower.Trim() == Revolved.Type)
                {
                    string problem = Revolved.Problem(data.profile_zr);
                    if (problem != null || data.sides < 2)
                    {
                        string label = string.IsNullOrEmpty(name) ? "a tube" : "tube \"" + name + "\"";
                        string warning = "Skipped " + label + ": " + (problem ?? "a tube needs 2 or more sides") + ".";
                        result.Warnings.Add(warning);
                        Debug.LogWarning(warning);
                        continue;
                    }
                    PieceResult piece = MakeRevolved(name, data.sides, data.profile_zr, data.arc, position, eulerAngle, rgba,
                        sortedComponents.Count - index, scale, lineThickness, collidersOn);
                    AppendPiece(result, piece, data);
                    rawOrder.Add(sortedComponents.Count - (data.index == -1 && !data.draw_order_given ? index : DrawPlace(data)));
                    detCount++;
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

                    if (lineFields.TryGetValue(BatchKey(data), out var lineField) &&
                        lineField.Count > 1 && LineFieldMember(data, scale))
                    {
                        if (lineField[0] != data) continue;   // (built with the first)
                        PieceResult field = MakeLineField(lineField, scale, sortedComponents.Count - index, lineThickness);
                        if (collidersOn) SetFieldColliders(field.Piece, true);
                        AppendPiece(result, field, data, lineField);
                        rawOrder.Add(sortedComponents.Count - (data.index == -1 && !data.draw_order_given ? index : DrawPlace(data)));
                        detCount++;
                        continue;
                    }

                    PieceResult piece = MakeLine(
                        data.no_tag ? null : name, from, to,
                        data.thickness >= 0f ? data.thickness * scale : VirtueCore.Events.EventGeometry.DefaultTrackWidth,
                        rgba,
                        sortedComponents.Count - index,
                        lineThickness, collidersOn);

                    AppendPiece(result, piece, data);
                    rawOrder.Add(sortedComponents.Count - (data.index == -1 && !data.draw_order_given ? index : DrawPlace(data)));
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
                        scale, lineThickness, collidersOn, data.triangle, string.IsNullOrEmpty(data.image) ? null : data.image);

                    AppendPiece(result, piece, data);
                    rawOrder.Add(sortedComponents.Count - (data.index == -1 && !data.draw_order_given ? index : DrawPlace(data)));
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
                    rawOrder.Add(sortedComponents.Count - (data.index == -1 && !data.draw_order_given ? index : DrawPlace(data)));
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
                    rawOrder.Add(sortedComponents.Count - (data.index == -1 && !data.draw_order_given ? index : DrawPlace(data)));
                    detCount++;
                }
                else if (typeLower.Contains("s") && data.Glows &&
                         glowFields.TryGetValue(BatchKey(data), out var field) && field.Count > 1)
                {
                    if (field[0] != data) continue;   // (built with the first)
                    PieceResult piece = MakeGlowField(field, scale, sortedComponents.Count - index, detCount, result.Warnings, lineThickness);
                    // (its mesh holds those with a size, in order: MakeGlowField)
                    AppendPiece(result, piece, data, field.FindAll(c => c.size != null && c.size.Length > 0 && Mathf.Max(c.size) > 0f));
                    rawOrder.Add(sortedComponents.Count - (data.index == -1 && !data.draw_order_given ? index : DrawPlace(data)));
                    detCount++;
                }
                else if (typeLower.Contains("s") && data.Glows)
                {
                    if (!(GlowSize(data, result.Warnings) > 0f)) continue;
                    PieceResult piece = MakeGlow(data, scale, rgba, sortedComponents.Count - index, detCount, lineThickness);
                    AppendPiece(result, piece, data);
                    rawOrder.Add(sortedComponents.Count - (data.index == -1 && !data.draw_order_given ? index : DrawPlace(data)));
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
                    rawOrder.Add(sortedComponents.Count - (data.index == -1 && !data.draw_order_given ? index : DrawPlace(data)));
                    detCount++;
                }
            }

            glowing = -1f;
            tagSource = null;
            tagOffset = null;
            tagOrigin = null;
            tagUnits = 1f;
            MoveToTransparentBand(result.DetectorParts, rawOrder, sortedComponents.Count);
            // (the edges the file asks for: drawn after every other shape)
            if (result.WireObjects.Count > 0) EventMaterials.Wires(result.WireObjects);
            return result;
        }

        // A separate part's draw order: its draw_order, or, without one, its
        // place in its own file -- the default before draw orders were shared
        // (0, which only decides batching now), so separate parts draw as they
        // did: nested see-through shells in file order, and parts that tie
        // (equal draw_orders, or the same place in two included files) sorted
        // by distance. Pieces inside a batch are sorted back to front
        // (DepthSorter); a batch takes its first member's place.
        private static int DrawPlace(Components c)
            => c.draw_order_default && c.default_order >= 0 ? c.default_order : c.index;

        // See RenderOrder: re-ranks the parts' places in the drawing order
        // (count - DrawPlace, rawOrder[i] for parts[i]) into the transparent band,
        // same order, so parts that share a draw_order sort back to front by
        // distance. The unclamped values are ranked: the materials' queues
        // were clamped into DetectorQueueMin..Max, which merged draw orders
        // past either end (a large model, or values above the part count --
        // e.g. the LHC tour model's 9244 and 9245 both clamped to 1).
        private static void MoveToTransparentBand(List<GameObject> parts, List<long> rawOrder, long count)
        {
            var renderers = new List<(Renderer renderer, long raw)>();
            var distinct = new SortedSet<long>();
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
                    long raw = i < rawOrder.Count ? rawOrder[i] : m.renderQueue;
                    renderers.Add((r, raw));
                    distinct.Add(raw);
                }
            }
            if (distinct.Count == 0) return;

            // (on the one draw order list, with the animated objects':
            // count - raw is the part's draw order, lower drawn later. With
            // no animated object behind it, a part gets the same place as
            // ranking these did: -distinct .. -1, DetectorTransparentQueue.)
            var placed = new List<(Renderer, float)>(renderers.Count);
            foreach (var (r, raw) in renderers) placed.Add((r, (float)(count - raw)));
            EventMaterials.Statics(placed);
        }

        // members: the objects a field part's mesh holds, in its order (null:
        // a part of its own, built from source).
        private static void AppendPiece(ComponentsBuildResult result, PieceResult piece, Components source, List<Components> members = null)
        {
            int part = result.DetectorParts.Count;
            // ("accept_light": an opaque part of its own lit by the scene's lights)
            if (members == null && source != null && source.accept_light && piece.Piece != null)
                EventMaterials.AcceptLight(piece.Piece.GetComponent<MeshRenderer>());
            if (members == null) result.Pieces.Add(new BuiltPiece { Part = part, Slot = -1, Source = source });
            else for (int i = 0; i < members.Count; i++) result.Pieces.Add(new BuiltPiece { Part = part, Slot = i, Source = members[i] });
            result.DetectorParts.Add(piece.Piece);
            result.Sources.Add(source);
            // (its edges: the lines switch's, or by the file's "wireframe" --
            // always, in their color, or none at all)
            int wire = members == null && source != null ? source.wire : 0;
            if (wire == 0 || piece.Lines == null) { if (piece.Lines != null) result.LineObjects.AddRange(piece.Lines); }
            else if (wire < 0)
            {
                foreach (GameObject l in piece.Lines)
                    if (l != null) { l.transform.SetParent(null, false); UnityEngine.Object.Destroy(l); }
            }
            else
            {
                float[] wc = source.wire_color;
                foreach (GameObject l in piece.Lines)
                {
                    if (l == null) continue;
                    // (no color given: white, the shapes file's own)
                    if (l.TryGetComponent(out LineRenderer lr))
                        lr.startColor = lr.endColor = wc != null && wc.Length >= 3 ? new Color(wc[0], wc[1], wc[2], wc.Length > 3 ? wc[3] : 1f) : Color.white;
                    l.SetActive(true);
                }
                result.WireObjects.AddRange(piece.Lines);
            }
            if (piece.MoreTags != null)
                foreach (NameTagResult tag in piece.MoreTags)
                {
                    result.NameTagObjects.Add(tag.Text);
                    result.NameTagObjects.Add(tag.Line);
                    result.Pivots.Add(tag.Pivot);
                }
            if (piece.NameTag.HasValue)
            {
                result.NameTagObjects.Add(piece.NameTag.Value.Text);
                result.NameTagObjects.Add(piece.NameTag.Value.Line);
                result.Pivots.Add(piece.NameTag.Value.Pivot);
            }
        }
    }
}
