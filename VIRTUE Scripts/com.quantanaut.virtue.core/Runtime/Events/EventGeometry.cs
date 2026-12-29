using System;
using System.Collections.Generic;
using UnityEngine;
using VirtueCore.Shared;

namespace VirtueCore.Events
{
    // Pure geometry/physics generation for event data: every method here
    // takes explicit parameters and returns what it built, rather than
    // reading or mutating a MonoBehaviour's own fields -- the calling
    // script (per-project) owns the actual tracked lists/arrays and does
    // the appending itself, exactly like it already does with the tuples
    // these methods return.
    public static class EventGeometry
    {
        // Event spheres and cubes are display-only. GameObject.CreatePrimitive
        // also gives each one a collider, which was immediately switched off
        // -- tens of thousands of them for a large event file, all built and
        // kept for nothing. These are the same built-in meshes with just a
        // MeshFilter and MeshRenderer.
        private static readonly Dictionary<PrimitiveType, Mesh> primitiveMeshes = new Dictionary<PrimitiveType, Mesh>();

        private static Mesh PrimitiveMesh(PrimitiveType type)
        {
            if (!primitiveMeshes.TryGetValue(type, out Mesh mesh) || mesh == null)
            {
                GameObject temp = GameObject.CreatePrimitive(type);
                temp.SetActive(false);
                mesh = temp.GetComponent<MeshFilter>().sharedMesh;
                UnityEngine.Object.Destroy(temp);
                primitiveMeshes[type] = mesh;
            }
            return mesh;
        }

        // Like GameObject.CreatePrimitive (same name and mesh), without the
        // collider. The caller assigns the material.
        private static GameObject CreateDisplayPrimitive(PrimitiveType type)
        {
            GameObject go = new GameObject(type.ToString(), typeof(MeshFilter), typeof(MeshRenderer));
            go.GetComponent<MeshFilter>().sharedMesh = PrimitiveMesh(type);
            return go;
        }

        public static Material MakeMaterial(float[] color_rgba) => EventMaterials.Make(color_rgba);

        // An event object's material and draw order (EventMaterials,
        // RenderOrder): solid objects are depth-sorted, see-through ones
        // keep the fixed order of their kind and index; a draw_order puts
        // either in its band (the material is the object's own).
        private static void SetEventMaterial(Renderer renderer, Material material, RenderOrder.EventKind kind, int index,
                                             float drawOrder = float.NaN)
        {
            EventMaterials.Prepare(material);
            renderer.sharedMaterial = material;
            bool opaque = EventMaterials.IsOpaque(material.color);
            renderer.sortingOrder = RenderOrder.EventSortingOrder(kind, index, opaque);
            if (EventMaterials.InBand(drawOrder)) EventMaterials.Band(material, renderer, drawOrder, opaque);
        }

        // A solid event object's look: its material. (Glow is for spheroids
        // and curves only; FileFormat rejects it on other shapes.)
        private static void SetLook(Renderer renderer, EventObject o, float[] rgba, Func<float[], Material> makeMaterial,
                                    RenderOrder.EventKind kind, int index)
        {
            SetEventMaterial(renderer, makeMaterial(rgba), kind, index, o.draw_order);
            if (o.accept_light) EventMaterials.AcceptLight(renderer);
            EventColliders.Register(renderer);   // (a moving platform in the platformer)
        }

        // An image's look (ImageFiles): its own material with its picture,
        // tinted by its color, placed as any event object's -- solid (drawn
        // with the solid objects, writing depth) only if the picture has no
        // see-through pixels and its color is opaque, else see-through; in a
        // draw_order's band either way (EventMaterials).
        private static void SetImageLook(Renderer renderer, Hexahedrons data, int index)
        {
            EventMaterials.PrepareDepth();
            Material material = ImageFiles.Material(data.image, renderer, data.color_rgba, false, out ImageFiles.Picture picture);
            bool opaque = !picture.seeThrough && EventMaterials.IsOpaque(material.color) && data.colorAt == null;
            material.SetFloat("_ZWrite", opaque ? 1f : 0f);
            material.renderQueue = opaque ? RenderOrder.EventOpaqueQueue : RenderOrder.EventQueue;
            renderer.sharedMaterial = material;
            renderer.sortingOrder = RenderOrder.EventSortingOrder(RenderOrder.EventKind.Block, index, opaque);
            if (EventMaterials.InBand(data.draw_order)) EventMaterials.Band(material, renderer, data.draw_order, opaque);
        }

        // A glowing hit: a round sprite facing the camera, size across, of
        // its glow g (Hidden/VIRTUE/EventGlow).
        private static GameObject GlowHit(Hits hit, float totScale, int index)
        {
            float[] rgba = hit.color_rgba ?? new float[] { 1f, 1f, 1f, 1f };
            var go = new GameObject("Event Hit", typeof(MeshFilter), typeof(MeshRenderer));
            go.GetComponent<MeshFilter>().sharedMesh = VirtueCore.Models.ModelGeometry.GlowQuad(hit.size * totScale, index, hit.glow);
            go.transform.position = new Vector3(-hit.position[0] * totScale, hit.position[1] * totScale, hit.position[2] * totScale);
            MeshRenderer renderer = go.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = EventMaterials.GlowSprite(rgba);
            renderer.sortingOrder = RenderOrder.EventSortingOrder(RenderOrder.EventKind.Hit, index, false);
            if (EventMaterials.InBand(hit.draw_order)) EventMaterials.Band(renderer.sharedMaterial, renderer, hit.draw_order, false, glow: true);
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.enabled = false;
            VanishAt.Add(go, hit.time_end);
            ChangingColor.Add(go, ColorFormula.For(hit, rgba), hit.time_ns, hit.time_end);
            HitShape(go, hit, totScale, true);
            // (a glow that changes: GlowChange, read as particles' is)
            GlowChange.Add(go, renderer, GlowChange.SpriteGlow,
                FormulaValues.GlowAt(hit, hit.time_ns, hit.time_end), hit.time_ns, hit.time_end);
            EventNameTag.Add(go, hit, rgba, hit.time_ns, hit.time_end, totScale);
            return go;
        }

        // A stretched or turned glowing spheroid (Hexahedrons.IsSpheroid with
        // a glow): one quad of Hidden/VIRTUE/ModelGlow, round and 1 across,
        // which its object's scale and rotation shape to the spheroid's
        // outline on screen, as a model's glowing spheroid is shaped; never
        // cut away. Drawn with glowing hits (or in its draw_order's band).
        private static Shader stretchedGlowShader;

        private static GameObject StretchedGlow(Hexahedrons data, int index)
        {
            float[] rgba = data.color_rgba ?? new float[] { 1f, 1f, 1f, 1f };
            var go = new GameObject("Event Glow Spheroid", typeof(MeshFilter), typeof(MeshRenderer));
            go.GetComponent<MeshFilter>().sharedMesh = VirtueCore.Models.ModelGeometry.UnitGlow(index, data.glow);
            if (stretchedGlowShader == null) stretchedGlowShader = Resources.Load<Shader>("VirtueShaders/ModelGlow");
            MeshRenderer renderer = go.GetComponent<MeshRenderer>();
            EventMaterials.PrepareDepth();
            var material = new Material(stretchedGlowShader != null ? stretchedGlowShader : Shader.Find("Sprites/Default"))
            {
                name = "Event Glow (stretched)",
                color = new Color(rgba[0], rgba[1], rgba[2], rgba[3]),
                renderQueue = RenderOrder.EventQueue
            };
            material.SetFloat("_NoCut", 1f);
            renderer.sharedMaterial = material;
            renderer.sortingOrder = RenderOrder.EventSortingOrder(RenderOrder.EventKind.Hit, index, false);
            if (EventMaterials.InBand(data.draw_order)) EventMaterials.Band(material, renderer, data.draw_order, false, glow: true);
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return go;
        }

        // ---- Fields given as formulas of t (EventObject.formulas): the
        // object's place and shape worked out again each frame it shows
        // (ChangingShape), the same way it was built.

        private static Vector3 Place(float[] p, float totScale) =>
            new Vector3(-p[0] * totScale, p[1] * totScale, p[2] * totScale);   // file -> Unity: x mirrored

        private static Vector3 Euler(float[] r) => new Vector3(r[0], -r[1], r[2]);

        private static void HitShape(GameObject go, Hits hit, float totScale, bool glow)
        {
            if (!FormulaValues.Any(hit)) return;
            Transform tr = go.transform;
            Renderer renderer = go.GetComponent<Renderer>();
            float[] buffer = new float[3];
            ChangingShape.Add(go, t =>
            {
                tr.localPosition = Place(FormulaValues.At(hit, "position", hit.position, t, buffer), totScale);
                float size = FormulaValues.At(hit, "size", hit.size, t);
                if (glow) GlowGrowth.Set(renderer, hit.size != 0f ? size / hit.size : 0f);
                else tr.localScale = Vector3.one * (size * totScale);
            }, hit.time_ns, hit.time_end);
        }

        private static void BlockShape(GameObject go, Blocks block, float totScale)
        {
            if (!FormulaValues.Any(block)) return;
            Transform tr = go.transform;
            float[] p = new float[3], s = new float[3], r = new float[3];
            ChangingShape.Add(go, t =>
            {
                tr.localPosition = Place(FormulaValues.At(block, "position", block.position, t, p), totScale);
                float[] size = FormulaValues.At(block, "size", block.size, t, s);
                tr.localScale = new Vector3(size[0] * totScale, size[1] * totScale, size[2] * totScale);
                tr.localEulerAngles = Euler(FormulaValues.At(block, "rotation", block.euler_angles_deg, t, r));
            }, block.time_ns, block.time_end);
        }

        // A box or bar (the cube primitive, sized by its scale): its 12 edges.
        private static List<Vector3[]> UnitBox(out List<bool> loops) => EventOutline.Box(EventOutline.UnitCube, out loops);

        private static bool Same(float[] a, float[] b)
        {
            if (a == null || b == null) return a == b;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        private static void HexahedronShape(GameObject go, Hexahedrons hex, float totScale)
        {
            if (!FormulaValues.Any(hex)) return;
            Transform tr = go.transform;
            float[] p = new float[3], r = new float[3];
            // (a spheroid whose sizes change: its scale set each frame)
            bool grows = hex.IsSpheroid && FormulaValues.Has(hex, "spheroid_size");
            float[] s = grows ? new float[3] : null;
            // (vertices that change: the mesh's 8 corners set again each frame)
            bool moves = FormulaValues.Has(hex, "corners") && hex.corners != null && hex.corners.Length == 24;
            Mesh mesh = moves ? go.GetComponent<MeshFilter>().mesh : null;
            // (a triangle: only its 3 corners worked out, A, B, C -- the
            // others repeat them)
            int movingCorners = hex.triangle ? 3 : 8;
            float[] cornerValues = hex.corners;
            if (moves && hex.triangle) { cornerValues = new float[9]; Array.Copy(hex.corners, cornerValues, 9); }
            float[] at = moves ? new float[3 * movingCorners] : null;
            Vector3[] corners = moves ? new Vector3[8] : null;
            // (an image's mesh: its rectangle, the first 4 corners; a
            // triangle's: its 3)
            Vector3[] face = moves && !string.IsNullOrEmpty(hex.image) ? new Vector3[4]
                : moves && hex.triangle ? new Vector3[3] : null;
            // (a tube whose profile or arc changes: its mesh made again when they do)
            bool bends = hex.IsTube && (FormulaValues.Has(hex, "profile_zr") || FormulaValues.Has(hex, "arc"));
            if (bends) mesh = go.GetComponent<MeshFilter>().mesh;
            float[] zr = bends ? (float[])hex.profile_zr.Clone() : null, lastZr = bends ? (float[])zr.Clone() : null;
            float[] arc = bends && hex.arc != null ? (float[])hex.arc.Clone() : null, lastArc = arc != null ? (float[])arc.Clone() : null;
            // (its outline follows: drawn from the shape as last made)
            float[] drawnZr = bends ? (float[])zr.Clone() : null, drawnArc = arc != null ? (float[])arc.Clone() : null;
            if (bends)
                EventOutline.Register(go, (out List<bool> loops) =>
                    VirtueCore.Models.Revolved.Outline(drawnZr, hex.sides, drawnArc, totScale, out loops));
            else if (moves)
            {
                Vector3[] start = go.GetComponent<MeshFilter>().mesh.vertices;
                Array.Copy(start, corners, Math.Min(8, start.Length));
                if (hex.triangle) EventOutline.Register(go, (out List<bool> loops) => EventOutline.Triangle(corners, out loops));
                else if (!string.IsNullOrEmpty(hex.image)) EventOutline.Register(go, (out List<bool> loops) => EventOutline.Quad(corners, out loops));
                else EventOutline.Register(go, (out List<bool> loops) => EventOutline.Box(corners, out loops));
            }
            ChangingShape.Add(go, t =>
            {
                tr.localPosition = Place(FormulaValues.At(hex, "position", hex.position, t, p), totScale);
                tr.localEulerAngles = Euler(FormulaValues.At(hex, "rotation", hex.euler_angles_deg, t, r));
                if (grows)
                {
                    FormulaValues.At(hex, "spheroid_size", hex.spheroid_size, t, s);
                    tr.localScale = new Vector3(s[0] * totScale, s[1] * totScale, s[2] * totScale);
                    return;
                }
                if (bends)
                {
                    FormulaValues.At(hex, "profile_zr", hex.profile_zr, t, zr);
                    if (arc != null) FormulaValues.At(hex, "arc", hex.arc, t, arc);
                    if (Same(zr, lastZr) && Same(arc, lastArc)) return;
                    Array.Copy(zr, lastZr, zr.Length);
                    if (arc != null) Array.Copy(arc, lastArc, arc.Length);
                    // (a profile that goes wrong partway, r below 0: kept as it last was)
                    if (VirtueCore.Models.Revolved.Problem(zr) == null)
                    {
                        VirtueCore.Models.Revolved.Fill(mesh, zr, hex.sides, arc, totScale);
                        Array.Copy(zr, drawnZr, zr.Length);
                        if (arc != null) Array.Copy(arc, drawnArc, arc.Length);
                        EventOutline.Refresh(go);
                    }
                    return;
                }
                if (!moves) return;
                float[] now = FormulaValues.At(hex, "corners", cornerValues, t, at);
                for (int k = 0; k < movingCorners; k++) corners[k] = new Vector3(-totScale * now[3 * k], totScale * now[3 * k + 1], totScale * now[3 * k + 2]);
                if (face != null) { Array.Copy(corners, face, face.Length); mesh.vertices = face; }
                else mesh.vertices = corners;
                mesh.RecalculateBounds();
                EventOutline.Refresh(go);
            }, hex.time_ns, hex.time_end);
        }

        // A cluster: a bar from its position along its own z, length long and
        // granularity across, turned by its rotation -- the unit cube placed
        // where the hexahedron it was written as would be (its corners
        // [+-g/2, +-g/2, 0..length] about position, turned as hexahedrons are).
        private static void PlaceCluster(Transform tr, float[] position, float[] euler, float length, float granularity, float totScale)
        {
            Quaternion turn = Quaternion.Euler(Euler(euler));
            tr.localRotation = turn;
            tr.localPosition = Place(position, totScale) + turn * new Vector3(0f, 0f, length * totScale / 2f);
            tr.localScale = new Vector3(granularity * totScale, granularity * totScale, length * totScale);
        }

        private static void ClusterShape(GameObject go, Clusters cluster, float totScale)
        {
            if (!FormulaValues.Any(cluster)) return;
            Transform tr = go.transform;
            float[] p = new float[3], r = new float[3];
            ChangingShape.Add(go, t => PlaceCluster(tr,
                FormulaValues.At(cluster, "position", cluster.position, t, p),
                FormulaValues.At(cluster, "rotation", cluster.euler_angles_deg ?? Zero3, t, r),
                FormulaValues.At(cluster, "length", cluster.length, t),
                FormulaValues.At(cluster, "granularity", cluster.granularity, t), totScale),
                cluster.time_ns, cluster.time_end);
        }

        private static readonly float[] Zero3 = { 0f, 0f, 0f };

        // A jet's direction from its angles [theta, phi] (radians).
        private static Vector3 JetDirection(float[] angles) => new Vector3(
            -Mathf.Sin(angles[0]) * Mathf.Cos(angles[1]),
            Mathf.Sin(angles[0]) * Mathf.Sin(angles[1]),
            Mathf.Cos(angles[0])).normalized;

        // A jet whose length or opening changes is a cone 1 across and 1 long,
        // scaled to them each frame.
        private static bool JetChanges(Jets jet) =>
            FormulaValues.Has(jet, "length") || FormulaValues.Has(jet, "R");

        private static void JetShape(GameObject go, Jets jet, float totScale)
        {
            if (!FormulaValues.Any(jet)) return;
            Transform tr = go.transform;
            float[] p = new float[3], a = new float[2];
            bool scaled = JetChanges(jet);
            ChangingShape.Add(go, t =>
            {
                tr.localPosition = Place(FormulaValues.At(jet, "position", jet.vertex, t, p), totScale);
                tr.localRotation = Quaternion.LookRotation(JetDirection(FormulaValues.At(jet, "angles", jet.angle_rad, t, a)))
                                   * Quaternion.Euler(90, 0, 0);
                if (!scaled) return;
                float length = FormulaValues.At(jet, "length", jet.length, t) * totScale;
                float radius = length * Mathf.Tan(FormulaValues.At(jet, "R", jet.R_rad, t) / 2f);
                tr.localScale = new Vector3(radius, length, radius);
            }, jet.time_ns, jet.time_end);
        }

        // A track's or line's width that changes: each of its segments'.
        private static Func<double, float> segmentWidth;

        private static Func<double, float> WidthOf(EventObject o, string key, float fixedWidth, float units, float scale)
        {
            if (!FormulaValues.Has(o, key)) return null;
            return t =>
            {
                float w = FormulaValues.At(o, key, fixedWidth, t);
                return w >= 0f ? w * units * scale : DefaultTrackWidth;
            };
        }

        public static Mesh CreateConeMesh(float radius, float height, int segments = 20)
        {
            Mesh mesh = new Mesh();

            if (segments < 2) segments = 20; // (segments: of the base circle)
            int verticesCount = segments + 2; // Tip + base vertices + center of the base
            Vector3[] vertices = new Vector3[verticesCount];
            int[] triangles = new int[segments * 3 * 2]; // Two sets of triangles (side + base)

            // Tip of the cone (vertex at the origin)
            vertices[0] = new Vector3(0, 0, 0);

            // Base circle vertices (at height along the positive Y axis)
            for (int i = 0; i < segments; i++)
            {
                float angle = 2 * Mathf.PI * i / segments;
                float x = Mathf.Cos(angle) * radius;
                float z = Mathf.Sin(angle) * radius;
                vertices[i + 1] = new Vector3(x, height, z); // Move base vertices up by 'height' on the Y axis
            }

            // Center of the base
            vertices[verticesCount - 1] = new Vector3(0, height, 0);

            // Side triangles (connecting the tip to the base)
            for (int i = 0; i < segments; i++)
            {
                triangles[i * 3] = 0; // Tip of the cone
                triangles[i * 3 + 1] = (i == segments - 1) ? 1 : i + 2; // Next base vertex (wrap around at the end)
                triangles[i * 3 + 2] = i + 1; // Current base vertex
            }

            // Base triangles (to close the bottom)
            for (int i = 0; i < segments; i++)
            {
                int baseIndex = segments * 3 + i * 3;
                triangles[baseIndex] = verticesCount - 1; // Center of the base
                triangles[baseIndex + 1] = i + 1; // Current base vertex
                triangles[baseIndex + 2] = (i == segments - 1) ? 1 : i + 2; // Next base vertex (wrap around)
            }

            // Assign vertices and triangles to the mesh
            mesh.vertices = vertices;
            mesh.triangles = triangles;
            mesh.RecalculateNormals();

            return mesh;
        }

        // A particle's sphere (hidden until EventParticles shows it): size is
        // its diameter in the file's length unit.
        public static GameObject CreateParticleSphere(Particle particleData, float totScale, Func<float[], Material> makeMaterial)
        {
            GameObject particle = CreateDisplayPrimitive(PrimitiveType.Sphere);
            particle.name = "Event Particle";
            float d = particleData.size * totScale;
            particle.transform.localScale = new Vector3(d, d, d);
            particle.GetComponent<Renderer>().enabled = false;

            Material particleMaterial = makeMaterial(particleData.color_rgba ?? new float[] { 1f, 1f, 1f, 1f });
            // Pooled and reused, so all share one order (copied by Instantiate).
            SetEventMaterial(particle.GetComponent<MeshRenderer>(), particleMaterial, RenderOrder.EventKind.Particle, 0);
            if (particleData.accept_light) EventMaterials.AcceptLight(particle.GetComponent<MeshRenderer>());
            return particle;
        }

        public static (GameObject particle, Vector3 finalPosition, Vector3 direction) CreateParticle(Particle particleData, float totScale, Func<float[], Material> makeMaterial)
        {
            // Create a particle GameObject
            GameObject particle = CreateDisplayPrimitive(PrimitiveType.Sphere);
            particle.transform.localScale = new Vector3(particleData.size * totScale, particleData.size * totScale, particleData.size * totScale);
            particle.GetComponent<Renderer>().enabled = false;

            // Set particle material and color
            Material particleMaterial = makeMaterial(particleData.color_rgba);
            SetEventMaterial(particle.GetComponent<MeshRenderer>(), particleMaterial, RenderOrder.EventKind.Particle, 0);
            if (particleData.accept_light) EventMaterials.AcceptLight(particle.GetComponent<MeshRenderer>());

            // Store the final position and direction. ip.x is negated to match
            // the same right-handed-to-Unity-left-handed display convention
            // used everywhere else (hits/blocks/tracks all negate x); the
            // direction formula's -Cos(b)*Sin(a) term already carries the
            // matching asymmetric sign (parallel to how track momentum's px
            // is reconstructed), so only the position needed this fix.
            Vector3 ip = new Vector3(-particleData.ip[0] * totScale, particleData.ip[1] * totScale, particleData.ip[2] * totScale);
            Vector3 direction = new Vector3(
                -Mathf.Cos(particleData.angle_rad[1]) * Mathf.Sin(particleData.angle_rad[0]),
                Mathf.Sin(particleData.angle_rad[1]),
                Mathf.Cos(particleData.angle_rad[1]) * Mathf.Cos(particleData.angle_rad[0])
            ).normalized;

            return (particle, ip, direction);
        }

        public static (GameObject[], float[]) CreateHitObjects(List<Hits> hits, float totScale, Func<float[], Material> makeMaterial)
        {
            // JsonUtility leaves this null (not an empty list) when the JSON
            // simply omits the "hits" key for an event, which is a normal way
            // for an event file to say "no hits this event" -- treat it the
            // same as an empty array instead of throwing.
            hits ??= new List<Hits>();

            int hitSize = hits.Count;
            GameObject[] eventHitObjects = new GameObject[hitSize];
            float[] timeData = new float[hitSize];

            for (int j = 0; j < hitSize; j++)
            {
                Hits JsonHitObject = hits[j];
                timeData[j] = JsonHitObject.time_ns;
                if (JsonHitObject.Glows)
                {
                    eventHitObjects[j] = GlowHit(JsonHitObject, totScale, j);
                    EventLabels.Note(eventHitObjects[j], JsonHitObject);
                    continue;
                }
                GameObject hitObject = CreateDisplayPrimitive(PrimitiveType.Sphere);
                EventOutline.Register(hitObject, EventOutline.Sphere, true);
                hitObject.transform.position = new Vector3(
                    -1f * JsonHitObject.position[0] * totScale,
                    JsonHitObject.position[1] * totScale,
                    JsonHitObject.position[2] * totScale
                );
                hitObject.transform.localScale = new Vector3(
                    JsonHitObject.size * totScale,
                    JsonHitObject.size * totScale,
                    JsonHitObject.size * totScale
                );
                hitObject.GetComponent<Renderer>().enabled = false;

                Material material = makeMaterial(JsonHitObject.color_rgba);
                SetEventMaterial(hitObject.GetComponent<MeshRenderer>(), material, RenderOrder.EventKind.Hit, j, JsonHitObject.draw_order);
                if (JsonHitObject.accept_light) EventMaterials.AcceptLight(hitObject.GetComponent<MeshRenderer>());
                EventColliders.Register(hitObject.GetComponent<MeshRenderer>());
                VanishAt.Add(hitObject, JsonHitObject.time_end);
                ChangingColor.Add(hitObject, ColorFormula.For(JsonHitObject, JsonHitObject.color_rgba), JsonHitObject.time_ns, JsonHitObject.time_end);
                HitShape(hitObject, JsonHitObject, totScale, false);
                EventNameTag.Add(hitObject, JsonHitObject, JsonHitObject.color_rgba, JsonHitObject.time_ns, JsonHitObject.time_end, totScale);
                EventLabels.Note(hitObject, JsonHitObject);
                eventHitObjects[j] = hitObject;
            }

            return (eventHitObjects, timeData);
        }

        public static (GameObject[], float[]) CreateBlockObjects(List<Blocks> blocks, float totScale, Func<float[], Material> makeMaterial)
        {
            blocks ??= new List<Blocks>();

            int blockSize = blocks.Count;

            GameObject[] eventBlockObjects = new GameObject[blockSize];
            Blocks JsonBlockObject = new Blocks();
            float[] blockTimeData = new float[blockSize];
            for (int j = 0; j < blockSize; j++)
            {
                JsonBlockObject = blocks[j];

                blockTimeData[j] = JsonBlockObject.time_ns;

                eventBlockObjects[j] = CreateDisplayPrimitive(PrimitiveType.Cube);
                EventOutline.Register(eventBlockObjects[j], UnitBox);
                eventBlockObjects[j].transform.position = new Vector3(-1f * JsonBlockObject.position[0] * totScale, JsonBlockObject.position[1] * totScale, JsonBlockObject.position[2] * totScale);
                eventBlockObjects[j].transform.localScale = new Vector3(JsonBlockObject.size[0] * totScale, JsonBlockObject.size[1] * totScale, JsonBlockObject.size[2] * totScale);
                eventBlockObjects[j].transform.eulerAngles = new Vector3(JsonBlockObject.euler_angles_deg[0], -JsonBlockObject.euler_angles_deg[1], JsonBlockObject.euler_angles_deg[2]);
                eventBlockObjects[j].GetComponent<Renderer>().enabled = false;

                SetLook(eventBlockObjects[j].GetComponent<MeshRenderer>(), JsonBlockObject, JsonBlockObject.color_rgba, makeMaterial, RenderOrder.EventKind.Block, j);
                VanishAt.Add(eventBlockObjects[j], JsonBlockObject.time_end);
                ChangingColor.Add(eventBlockObjects[j], ColorFormula.For(JsonBlockObject, JsonBlockObject.color_rgba), JsonBlockObject.time_ns, JsonBlockObject.time_end);
                BlockShape(eventBlockObjects[j], JsonBlockObject, totScale);
                EventNameTag.Add(eventBlockObjects[j], JsonBlockObject, JsonBlockObject.color_rgba, JsonBlockObject.time_ns, JsonBlockObject.time_end, totScale);
                EventLabels.Note(eventBlockObjects[j], JsonBlockObject);
            }
            return (eventBlockObjects, blockTimeData);
        }

        // An event's blocks followed by its hexahedrons. Both are solid
        // shapes shown at their time, so hexahedrons share the block
        // arrays (and so all of their timing, show/hide and clearing).
        // glows (with glowScale, the display scale EventParticles shows its
        // glows at): given, the stretched glowing spheroids whose shape never
        // changes go into it as GlowBatch items instead of objects of their
        // own, so thousands draw in one batch.
        public static (GameObject[], float[]) CreateBlockObjects(EventData evt, float totScale, Func<float[], Material> makeMaterial,
            List<GlowBatch.Item> glows = null, float glowScale = 0f)
        {
            (GameObject[] blocks, float[] blockTimes) = CreateBlockObjects(evt?.blocks, totScale, makeMaterial);
            if (evt?.hexahedrons == null || evt.hexahedrons.Count == 0)
                return (blocks, blockTimes);

            List<Hexahedrons> hexahedrons = evt.hexahedrons;
            if (glows != null && glowScale > 0f)
            {
                List<Hexahedrons> rest = null;
                for (int j = 0; j < hexahedrons.Count; j++)
                {
                    Hexahedrons data = hexahedrons[j];
                    if (!Batchable(data))
                    {
                        rest?.Add(data);
                        continue;
                    }
                    if (rest == null)
                    {
                        rest = new List<Hexahedrons>(hexahedrons.Count);
                        for (int k = 0; k < j; k++) rest.Add(hexahedrons[k]);
                    }
                    glows.Add(GlowItem(data, totScale / glowScale));
                }
                if (rest != null) hexahedrons = rest;
                if (hexahedrons.Count == 0) return (blocks, blockTimes);
            }

            GameObject[] hexes;
            float[] hexTimes;
            try
            {
                (hexes, hexTimes) = CreateHexahedronObjects(hexahedrons, totScale, makeMaterial, blocks.Length);
            }
            catch
            {
                // The caller gets nothing back to destroy.
                foreach (GameObject block in blocks)
                    UnityEngine.Object.Destroy(block);
                throw;
            }

            GameObject[] objects = new GameObject[blocks.Length + hexes.Length];
            float[] times = new float[objects.Length];
            Array.Copy(blocks, objects, blocks.Length);
            Array.Copy(hexes, 0, objects, blocks.Length, hexes.Length);
            Array.Copy(blockTimes, times, blockTimes.Length);
            Array.Copy(hexTimes, 0, times, blockTimes.Length, hexTimes.Length);
            return (objects, times);
        }

        // A glowing spheroid that can join its event's glow batch: one with
        // no name tag (its place, colour, glow, sizes and turn may all
        // change; one whose sizes or turn change goes in a batch of such,
        // GlowBatch.Item.shapeAt). Named ones are objects of their own
        // (StretchedGlow).
        private static bool Batchable(Hexahedrons data) =>
            data != null && data.IsSpheroid && data.Glows && string.IsNullOrEmpty(data.name);

        [ThreadStatic] private static float[] placeBuffer, sizeBuffer, turnBuffer;

        // S = M M^T for sizes `sz` (file units, across) times `metres`, turned
        // by Euler angles `e` (degrees, file order) as its object would be:
        // Unity's turn (z, then x, then y; y mirrored with x), worked out
        // here as the batch's worker threads call it.
        private static void Spheroid(float[] sz, float[] e, float metres, float[] into)
        {
            const double D = Math.PI / 180.0;
            double ax = e[0] * D, ay = -e[1] * D, az = e[2] * D;
            double cx = Math.Cos(ax), sx = Math.Sin(ax), cy = Math.Cos(ay), sy = Math.Sin(ay), cz = Math.Cos(az), sz2 = Math.Sin(az);
            // R = Ry Rx Rz
            double r00 = cy * cz + sy * sx * sz2, r01 = -cy * sz2 + sy * sx * cz, r02 = sy * cx;
            double r10 = cx * sz2, r11 = cx * cz, r12 = -sx;
            double r20 = -sy * cz + cy * sx * sz2, r21 = sy * sz2 + cy * sx * cz, r22 = cy * cx;
            double h0 = 0.5 * Math.Abs(sz[0]) * metres, h1 = 0.5 * Math.Abs(sz[1]) * metres, h2 = 0.5 * Math.Abs(sz[2]) * metres;
            h0 *= h0; h1 *= h1; h2 *= h2;
            into[0] = (float)(r00 * r00 * h0 + r01 * r01 * h1 + r02 * r02 * h2);
            into[1] = (float)(r10 * r10 * h0 + r11 * r11 * h1 + r12 * r12 * h2);
            into[2] = (float)(r20 * r20 * h0 + r21 * r21 * h1 + r22 * r22 * h2);
            into[3] = (float)(r00 * r10 * h0 + r01 * r11 * h1 + r02 * r12 * h2);
            into[4] = (float)(r00 * r20 * h0 + r01 * r21 * h1 + r02 * r22 * h2);
            into[5] = (float)(r10 * r20 * h0 + r11 * r21 * h1 + r12 * r22 * h2);
        }

        // Its GlowBatch item, in metres before display scale (metres: metres
        // per file unit, totScale over the glows' display scale): S from its
        // half-axes, turned as its object would be (Unity's x mirrored, as
        // Place does).
        private static GlowBatch.Item GlowItem(Hexahedrons data, float metres)
        {
            float[] sz = data.spheroid_size;
            float[] e = data.euler_angles_deg ?? new float[3];
            Matrix4x4 m = Matrix4x4.Rotate(Quaternion.Euler(e[0], -e[1], e[2]));
            var h2 = new float[3];
            float widest = 0f;
            for (int k = 0; k < 3; k++)
            {
                float h = 0.5f * Math.Abs(sz[k]) * metres;
                h2[k] = h * h;
                widest = Math.Max(widest, 2f * h);
            }
            float S(int a, int b) => m[a, 0] * m[b, 0] * h2[0] + m[a, 1] * m[b, 1] * h2[1] + m[a, 2] * m[b, 2] * h2[2];

            double start = data.time_ns, end = float.IsNaN(data.time_end) ? double.PositiveInfinity : data.time_end;
            float[] p0 = data.position ?? new float[3];
            GlowBatch.PlaceAt at;
            if (FormulaValues.Has(data, "position"))
                at = (double t, out Vector3 w) =>
                {
                    float[] buffer = placeBuffer ??= new float[3];
                    float[] p = FormulaValues.At(data, "position", p0, Math.Min(Math.Max(t, start), end), buffer);
                    w = new Vector3(-p[0] * metres, p[1] * metres, p[2] * metres);
                    return true;
                };
            else
            {
                var fixedAt = new Vector3(-p0[0] * metres, p0[1] * metres, p0[2] * metres);
                at = (double t, out Vector3 w) => { w = fixedAt; return true; };
            }
            // (sizes or a turn that change: S worked out at any time, on the
            // batch's worker threads)
            Func<double, float[], float[]> shapeAt = null;
            bool sizes = FormulaValues.Has(data, "spheroid_size"), turns = FormulaValues.Has(data, "rotation");
            if (sizes || turns)
            {
                shapeAt = (t, into) =>
                {
                    double tc = Math.Min(Math.Max(t, start), end);
                    float[] s = sizes ? FormulaValues.At(data, "spheroid_size", sz, tc, sizeBuffer ??= new float[3]) : sz;
                    float[] r = turns ? FormulaValues.At(data, "rotation", e, tc, turnBuffer ??= new float[3]) : e;
                    Spheroid(s, r, metres, into);
                    return into;
                };
                // (its widest at the start: the size its curve's error is measured in)
            }
            return new GlowBatch.Item
            {
                start = start, end = end,
                at = at,
                size = widest,
                axes = new[] { S(0, 0), S(1, 1), S(2, 2), S(0, 1), S(0, 2), S(1, 2) },
                shapeAt = shapeAt,
                color = data.color_rgba != null && data.color_rgba.Length >= 4 ? data.color_rgba : new float[] { 1f, 1f, 1f, 1f },
                colorAt = data.colorAt,
                glow = data.glow,
                glowAt = FormulaValues.GlowAt(data, start, end),
                drawOrder = data.draw_order,
                label = data.label
            };
        }

        // Hexahedrons: 8 local corners placed by position/euler_angles_deg,
        // exactly as a model file's "hexahedron" component (and an event
        // block) is placed. A hexahedron without 8 valid corners stops the
        // event from loading with a message saying which one is wrong.
        // firstOrder: the block-band position of the first one (they follow
        // the event's blocks).
        public static (GameObject[], float[]) CreateHexahedronObjects(List<Hexahedrons> hexahedrons, float totScale, Func<float[], Material> makeMaterial, int firstOrder = 0)
        {
            hexahedrons ??= new List<Hexahedrons>();

            int count = hexahedrons.Count;
            GameObject[] objects = new GameObject[count];
            float[] times = new float[count];

            for (int j = 0; j < count; j++)
            {
                Hexahedrons data = hexahedrons[j];

                string problem = data.IsSpheroid ? null
                    : data.IsTube
                    ? VirtueCore.Models.Revolved.Problem(data.profile_zr) ?? (data.sides < 2 ? "needs 2 or more sides" : null)
                    : VirtueCore.Models.ModelGeometry.ValidateHexahedronVertices(data.vertices);
                if (problem != null)
                {
                    // Clean up the ones already made, since the caller gets
                    // nothing back to destroy.
                    for (int k = 0; k < j; k++)
                        UnityEngine.Object.Destroy(objects[k]);
                    throw new FormatException((data.IsTube ? "tube " : "hexahedron ") + j + " " + problem);
                }

                times[j] = data.time_ns;

                GameObject hexahedron;
                bool glows = data.IsSpheroid && data.Glows;
                if (glows)
                {
                    // (a glowing one: one quad of a round glow, its object's scale and
                    // rotation shaping it to the spheroid's outline on screen)
                    hexahedron = StretchedGlow(data, j);
                    float[] sz = data.spheroid_size;
                    hexahedron.transform.localScale = new Vector3(sz[0] * totScale, sz[1] * totScale, sz[2] * totScale);
                }
                else if (data.IsSpheroid)
                {
                    // (a stretched or turned spheroid: the sphere primitive scaled
                    // by its sizes, outlined by its three circles, as a model's is)
                    hexahedron = CreateDisplayPrimitive(PrimitiveType.Sphere);
                    hexahedron.name = "Event Spheroid";
                    EventOutline.Register(hexahedron, EventOutline.Sphere, true);
                    float[] sz = data.spheroid_size;
                    hexahedron.transform.localScale = new Vector3(sz[0] * totScale, sz[1] * totScale, sz[2] * totScale);
                }
                else if (data.IsTube)
                {
                    hexahedron = new GameObject("Event Tube", typeof(MeshFilter), typeof(MeshRenderer));
                    var mesh = new Mesh();
                    VirtueCore.Models.Revolved.Fill(mesh, data.profile_zr, data.sides, data.arc, totScale);
                    hexahedron.GetComponent<MeshFilter>().mesh = mesh;
                    float[] zr0 = data.profile_zr, arc0 = data.arc;
                    int sides0 = data.sides;
                    EventOutline.Register(hexahedron, (out List<bool> loops) =>
                        VirtueCore.Models.Revolved.Outline(zr0, sides0, arc0, totScale, out loops));
                }
                else
                {
                    hexahedron = new GameObject("Event Hexahedron", typeof(MeshFilter), typeof(MeshRenderer));
                    Vector3[] corners = VirtueCore.Models.ModelGeometry.HexahedronCorners(data.vertices, totScale);
                    hexahedron.GetComponent<MeshFilter>().mesh = !string.IsNullOrEmpty(data.image)
                        ? VirtueCore.Models.ModelGeometry.BuildImageMesh(corners)
                        : VirtueCore.Models.ModelGeometry.BuildHexahedronMesh(corners, data.triangle);
                    if (data.triangle) EventOutline.Register(hexahedron, (out List<bool> loops) => EventOutline.Triangle(corners, out loops));
                    else if (!string.IsNullOrEmpty(data.image)) EventOutline.Register(hexahedron, (out List<bool> loops) => EventOutline.Quad(corners, out loops));
                    else EventOutline.Register(hexahedron, (out List<bool> loops) => EventOutline.Box(corners, out loops));
                }

                hexahedron.transform.eulerAngles = new Vector3(data.euler_angles_deg[0], -data.euler_angles_deg[1], data.euler_angles_deg[2]);
                hexahedron.transform.position = new Vector3(-data.position[0] * totScale, data.position[1] * totScale, data.position[2] * totScale);

                MeshRenderer renderer = hexahedron.GetComponent<MeshRenderer>();
                renderer.enabled = false;

                if (glows)
                    // (a glow that changes: GlowChange, as a glowing hit's)
                    GlowChange.Add(hexahedron, renderer, GlowChange.SpriteGlow,
                        FormulaValues.GlowAt(data, data.time_ns, data.time_end), data.time_ns, data.time_end);
                else if (!string.IsNullOrEmpty(data.image))
                    SetImageLook(renderer, data, firstOrder + j);
                else
                    SetLook(renderer, data, data.color_rgba, makeMaterial, RenderOrder.EventKind.Block, firstOrder + j);

                VanishAt.Add(hexahedron, data.time_end);
                ChangingColor.Add(hexahedron, ColorFormula.For(data, data.color_rgba), data.time_ns, data.time_end);
                HexahedronShape(hexahedron, data, totScale);
                EventNameTag.Add(hexahedron, data, data.color_rgba, data.time_ns, data.time_end, totScale);
                EventLabels.Note(hexahedron, data);
                objects[j] = hexahedron;
            }

            return (objects, times);
        }

        public static (GameObject[], float[]) CreateClusterObjects(List<Clusters> clusters, float totScale, Func<float[], Material> makeMaterial)
        {
            clusters ??= new List<Clusters>();
            int clusterSize = clusters.Count;

            GameObject[] eventClusterObjects = new GameObject[clusterSize];
            Clusters JsonClusterObject = new Clusters();
            float[] clusterTimeData = new float[clusterSize];
            for (int j = 0; j < clusterSize; j++)
            {
                JsonClusterObject = clusters[j];

                clusterTimeData[j] = JsonClusterObject.time_ns;

                eventClusterObjects[j] = CreateDisplayPrimitive(PrimitiveType.Cube);
                EventOutline.Register(eventClusterObjects[j], UnitBox);
                // (a bar from its position along its own z, turned by its rotation)
                PlaceCluster(eventClusterObjects[j].transform, JsonClusterObject.position, JsonClusterObject.euler_angles_deg ?? Zero3,
                             JsonClusterObject.length, JsonClusterObject.granularity, totScale);

                eventClusterObjects[j].GetComponent<Renderer>().enabled = false;

                SetLook(eventClusterObjects[j].GetComponent<MeshRenderer>(), JsonClusterObject, JsonClusterObject.color_rgba, makeMaterial, RenderOrder.EventKind.Cluster, j);
                VanishAt.Add(eventClusterObjects[j], JsonClusterObject.time_end);
                ChangingColor.Add(eventClusterObjects[j], ColorFormula.For(JsonClusterObject, JsonClusterObject.color_rgba), JsonClusterObject.time_ns, JsonClusterObject.time_end);
                ClusterShape(eventClusterObjects[j], JsonClusterObject, totScale);
                EventNameTag.Add(eventClusterObjects[j], JsonClusterObject, JsonClusterObject.color_rgba, JsonClusterObject.time_ns, JsonClusterObject.time_end, totScale);
                EventLabels.Note(eventClusterObjects[j], JsonClusterObject);
            }
            return (eventClusterObjects, clusterTimeData);
        }

        public static (GameObject[], float[]) CreateJetObjects(List<Jets> jets, float totScale, Func<float[], Material> makeMaterial)
        {
            jets ??= new List<Jets>();
            int jetSize = jets.Count;

            GameObject[] eventJetObjects = new GameObject[jetSize];
            Jets JsonJetObject = new Jets();
            float[] jetTimeData = new float[jetSize];
            for (int j = 0; j < jetSize; j++)
            {
                JsonJetObject = jets[j];
                jetTimeData[j] = JsonJetObject.time_ns;

                float x = -1 * JsonJetObject.vertex[0] * totScale;
                float y = JsonJetObject.vertex[1] * totScale;
                float z = JsonJetObject.vertex[2] * totScale;
                float length = JsonJetObject.length * totScale;
                float theta = JsonJetObject.angle_rad[0];
                float phi = JsonJetObject.angle_rad[1];
                float radius = length * Mathf.Tan(JsonJetObject.R_rad / 2f);

                Vector3 direction = new Vector3(
                -1 * Mathf.Sin(theta) * Mathf.Cos(phi),
                Mathf.Sin(theta) * Mathf.Sin(phi),
                Mathf.Cos(theta)
                ).normalized;

                eventJetObjects[j] = new GameObject();
                Mesh coneMesh = JetChanges(JsonJetObject) ? CreateConeMesh(1f, 1f, JsonJetObject.sides) : CreateConeMesh(radius, length, JsonJetObject.sides);
                MeshFilter meshFilter = eventJetObjects[j].AddComponent<MeshFilter>();
                meshFilter.mesh = coneMesh;
                EventOutline.Register(eventJetObjects[j], (out List<bool> loops) => EventOutline.Cone(coneMesh, out loops));

                MeshRenderer renderer = eventJetObjects[j].AddComponent<MeshRenderer>();

                SetLook(renderer, JsonJetObject, JsonJetObject.color_rgba, makeMaterial, RenderOrder.EventKind.Jet, j);

                eventJetObjects[j].transform.position = new Vector3(x, y, z);
                eventJetObjects[j].transform.rotation = Quaternion.LookRotation(direction) * Quaternion.Euler(90, 0, 0);  // Rotate 90 degrees around the X axis

                eventJetObjects[j].GetComponent<Renderer>().enabled = false;
                VanishAt.Add(eventJetObjects[j], JsonJetObject.time_end);
                ChangingColor.Add(eventJetObjects[j], ColorFormula.For(JsonJetObject, JsonJetObject.color_rgba), JsonJetObject.time_ns, JsonJetObject.time_end);
                JetShape(eventJetObjects[j], JsonJetObject, totScale);
                EventNameTag.Add(eventJetObjects[j], JsonJetObject, JsonJetObject.color_rgba, JsonJetObject.time_ns, JsonJetObject.time_end, totScale);
                EventLabels.Note(eventJetObjects[j], JsonJetObject);
            }

            return (eventJetObjects, jetTimeData);
        }

        // Track line width (scene units) when the file doesn't set one.
        public const float DefaultTrackWidth = 0.04f;

        // A cylinder around the beam axis, in metres (detector coordinates,
        // before display scaling): radius and the z of its two ends.
        public struct Boundary
        {
            public float R, Zn, Zp;
            public bool Contains(Vector3 p) =>
                p.z >= Zn && p.z <= Zp && Mathf.Sqrt(p.x * p.x + p.y * p.y) <= R;
            // [radius, z_min, z_max] in the file's length unit, or null when
            // the array doesn't have all three.
            public static Boundary? From(float[] b, float units) =>
                b != null && b.Length >= 3 ? new Boundary { R = b[0] * units, Zn = b[1] * units, Zp = b[2] * units } : (Boundary?)null;
        }

        // A charged particle's helix (or straight line, when q or B is 0) in
        // the field B (tesla) along bDir: its position, in metres in Unity
        // coordinates (x mirrored, before display scaling), ht time units after
        // it leaves vertex. qOverP and the energy scale give the momentum as
        // for tracks; c is the speed of light in metres per time unit.
        public static Func<float, Vector3> HelixMotion(float qOverP, float[] angle_rad, float[] vertex,
            float B, Vector3 bDir, double eScale, float units, float c)
        {
            int q = qOverP < 0 ? -1 : (qOverP > 0 ? 1 : 0);

            float p = 1f;
            double cm = 2.998 * Math.Pow(10, 8);
            if (qOverP != 0)
                p = (float)(eScale / (cm * Math.Abs(qOverP)));

            float theta = angle_rad[0];
            float phi = angle_rad[1];
            Vector3 momentum = new Vector3(
                -p * Mathf.Sin(theta) * Mathf.Cos(phi),
                p * Mathf.Sin(theta) * Mathf.Sin(phi),
                p * Mathf.Cos(theta));
            float[] v = vertex != null && vertex.Length >= 3 ? vertex : new float[] { 0f, 0f, 0f };
            Vector3 vertexPos = new Vector3(-v[0] * units, v[1] * units, v[2] * units);

            if (q == 0 || B == 0)
            {
                Vector3 velocity = momentum.normalized * c;
                return ht => velocity * ht + vertexPos;
            }

            // bDir is used exactly as given, with no reflection applied to it.
            // This was verified against a pre-refactor copy of this code that
            // never had a field-direction concept at all (it hardcoded B along
            // +Z, unflipped) but produced known-correct curvature; HMS2VIRTUE.py's
            // own independent helix_state (used to generate/validate HMS's track
            // data) likewise passes its B_FIELD_DIRECTION straight through with
            // no reflection. A version of this method briefly negated Y and Z
            // here on the theory that B needed pseudovector treatment under the
            // position/momentum's X-only reflection -- that reasoning was
            // self-consistent in isolation but wrong: the momentum and vertex
            // above are already the final display-space coordinates the field
            // needs to act on directly, not physics-frame values awaiting their
            // own separate reflection.
            Vector3 b = bDir;

            // A right-handed orthonormal basis {e1, e2, b} spanning the plane
            // perpendicular to the field (e1 x e2 = b). For b = +Z this reduces
            // to e1 = -X, e2 = +Y.
            Vector3 e1 = Vector3.Cross(Vector3.up, b);
            if (e1.sqrMagnitude < 1e-6f)
                e1 = Vector3.Cross(Vector3.right, b);
            e1 = e1.normalized;
            Vector3 e2 = Vector3.Cross(b, e1);

            float P = momentum.magnitude;
            float omega = (q * B / P) * c;
            float vPar = c * Vector3.Dot(momentum, b) / P;
            float a0 = c * Vector3.Dot(momentum, e1) / P;
            float b0 = c * Vector3.Dot(momentum, e2) / P;

            return ht =>
            {
                float e1Coeff = (a0 * Mathf.Sin(omega * ht) + b0 * (1f - Mathf.Cos(omega * ht))) / omega;
                float e2Coeff = (a0 * (Mathf.Cos(omega * ht) - 1f) + b0 * Mathf.Sin(omega * ht)) / omega;
                return vertexPos + e1Coeff * e1 + e2Coeff * e2 + vPar * ht * b;
            };
        }

        // The field an object gives itself, or else the header
        // tracker_settings' (older files), as passed in.
        public static float FieldOf(float own, float fallback) => float.IsNaN(own) ? fallback : own;
        public static Vector3 FieldDirectionOf(float[] own, Vector3 fallback) =>
            own != null && own.Length >= 3 ? EventHeaderMath.NormalizeBField(own) : fallback;

        // trackerGeometry, trackSegmentLength (a time), headerBField and
        // bFieldDirection are the header's older tracker_settings: they apply
        // to tracks that don't give their own boundary, segment (a length),
        // B_field_T or B_field_direction (directly or through
        // defaults.tracks). trackerGeometry, as before, only bounds helix
        // tracks; a track's own boundary bounds path tracks too.
        public static (List<GameObject>, List<float>) CreateTrackObjects(
            List<Tracks> tracks,
            float units,
            float scale,
            float[] trackerGeometry,
            float trackSegmentLength,
            float headerBField,
            Vector3 bFieldDirection,
            double eScale,
            double nsPerTimeUnit = 1.0)   // the file's time_unit: track times and trackSegmentLength are in it
        {
            tracks ??= new List<Tracks>();

            List<GameObject> eventTracks = new List<GameObject>();
            List<float> eventTrackTimes = new List<float>();

            Boundary legacyBoundary = Boundary.From(trackerGeometry, units)
                ?? new Boundary { R = float.MaxValue, Zn = float.MinValue, Zp = float.MaxValue };
            float c = (float)EventHeaderMath.SpeedOfLightMPerUnit(nsPerTimeUnit);  // m per time unit

            for (int j = 0; j < tracks.Count; j++)
            {
                Tracks track = tracks[j];
                if (track == null) continue;

                Color color = new Color(track.color_rgba[0], track.color_rgba[1], track.color_rgba[2], track.color_rgba[3]);

                // The file's width (length unit, scaled like positions), or
                // the standard width if it doesn't set one.
                float lineWidth = track.width >= 0f ? track.width * units * scale : DefaultTrackWidth;
                Boundary? own = Boundary.From(track.boundary, units);
                // All of a track's segments share its place in the file.
                int order = RenderOrder.EventSortingOrder(RenderOrder.EventKind.Track, j);
                // (and its glow and changing colour, read by MakeSegment)
                segmentGlow = track.glow;
                segmentDrawOrder = track.draw_order;
                segmentColor = ColorFormula.For(track, track.color_rgba);
                segmentStart = track.path != null ? (float)track.path.Start : track.duration_ns[0];
                segmentEnd = track.path != null ? (float)track.path.End : track.duration_ns[0] + track.duration_ns[1];
                segmentWidth = WidthOf(track, "width", track.width, units, scale);
                segmentGlowAt = FormulaValues.GlowAt(track, segmentStart, segmentEnd);
                segmentNamed = !string.IsNullOrEmpty(track.name);
                segmentLabel = track.label;
                int firstSegment = eventTracks.Count;

                if (track.path != null)
                {
                    AddPathTrack(track.path, units, scale, track.segment, trackSegmentLength, own,
                        lineWidth, color, order, eventTracks, eventTrackTimes);
                    EventNameTag.AddTrack(eventTracks, firstSegment, track, segmentStart, segmentEnd, units * scale);
                    NoteSegments(eventTracks, firstSegment, track);
                    continue;
                }

                // time = [start, second]: the helix runs for local time 0 to
                // `second` and appears shifted by `start` (the older
                // duration_ns convention, which existing files rely on).
                float startTime = track.duration_ns[0];
                float endTime = track.duration_ns[1];
                Boundary bound = own ?? legacyBoundary;

                Func<float, Vector3> at = HelixMotion(track.qOverP, track.angle_rad, track.vertex,
                    FieldOf(track.B_field_T, headerBField), FieldDirectionOf(track.B_field_direction, bFieldDirection),
                    eScale, units, c);

                // Segment duration: the track's own segment length (it moves
                // at c), else the header's segment time, stretched if the track
                // would otherwise need more than MaxTrackSegments pieces.
                double step = track.segment > 0f ? track.segment * units / c
                            : trackSegmentLength > 0f ? trackSegmentLength
                            : (endTime > 0f ? endTime / 200.0 : 1.0);
                if (endTime / step > MaxTrackSegments) step = endTime / (double)MaxTrackSegments;
                float seg = (float)step;

                for (int i = 0; i <= MaxTrackSegments && i * step <= endTime; i++)
                {
                    float t = (float)(i * step);
                    Vector3 startPosition = at(t);
                    Vector3 endPosition = at(t + seg);
                    if (!bound.Contains(endPosition))
                        break;

                    AddSegment(eventTracks, eventTrackTimes, startPosition * scale, endPosition * scale, lineWidth, color, order, t + seg + startTime);
                }
                EventNameTag.AddTrack(eventTracks, firstSegment, track, segmentStart, segmentEnd, units * scale);
                NoteSegments(eventTracks, firstSegment, track);
            }

            segmentGlow = -1f;
            segmentDrawOrder = float.NaN;
            segmentColor = null;
            segmentWidth = null;
            segmentGlowAt = null;
            segmentNamed = false;
            segmentLabel = 0;
            return (eventTracks, eventTrackTimes);
        }

        // The track whose segments MakeSegment is making: its glow and its
        // changing colour, over its time.
        private static float segmentGlow = -1f;   // (negative: none)
        private static Func<double, double> segmentGlowAt;   // a glow that changes (FormulaValues.GlowAt); null: none
        private static float segmentDrawOrder = float.NaN;   // its draw_order (EventMaterials.Band)
        private static ColorFormula segmentColor;
        private static float segmentStart, segmentEnd;

        // An event's tracks followed by its lines between two points: both
        // are thin segments shown at their time, so these lines share the
        // track lists (and so all of their timing, show/hide and clearing).
        // Lines with a path for an end move; EventParticles draws those.
        public static (List<GameObject>, List<float>) CreateTrackObjects(EventData evt, float units, float scale, float[] trackerGeometry, float trackSegmentLength, float headerBField, Vector3 bFieldDirection, double eScale, double nsPerTimeUnit = 1.0)
        {
            // Pieces that need nothing of their own (no colour or width that
            // changes, no name tag) are gathered and drawn as one line field
            // per kind (MergeSegments): a LineRenderer apiece makes the frame
            // wait once there are thousands.
            merging = new List<VirtueCore.Models.ModelGeometry.LineSpec>();
            mergingLabels = new List<int>();
            mergingOrders = new List<float>();
            try
            {
            (List<GameObject> objects, List<float> times) = CreateTrackObjects(evt?.tracks, units, scale, trackerGeometry,
                trackSegmentLength, headerBField, bFieldDirection, eScale, nsPerTimeUnit);

            for (int j = 0; evt?.lines != null && j < evt.lines.Count; j++)
            {
                Lines line = evt.lines[j];
                if (line == null || line.startPath != null) continue;
                if (line.colorAt == null && string.IsNullOrEmpty(line.name) && !FormulaValues.Has(line, "glow") &&
                    WidthOf(line, "thickness", line.thickness, units, scale) == null)
                {
                    float[] c = line.color_rgba;
                    merging.Add(new VirtueCore.Models.ModelGeometry.LineSpec
                    {
                        A = new Vector3(-line.start[0], line.start[1], line.start[2]) * (units * scale),
                        B = new Vector3(-line.end[0], line.end[1], line.end[2]) * (units * scale),
                        Width = line.thickness >= 0f ? line.thickness * units * scale : DefaultTrackWidth,
                        Color = new Color(c[0], c[1], c[2], c[3]),
                        Glow = line.glow,
                        Start = line.time_ns,
                        End = float.IsNaN(line.time_end) ? float.PositiveInfinity : line.time_end
                    });
                    mergingLabels.Add(line.label);
                    mergingOrders.Add(line.draw_order);
                    continue;
                }
                GameObject segment = MakeLine(line, units, scale, (evt.tracks?.Count ?? 0) + j);
                LineRenderer renderer = segment.GetComponent<LineRenderer>();
                renderer.SetPosition(0, new Vector3(-line.start[0], line.start[1], line.start[2]) * (units * scale));
                renderer.SetPosition(1, new Vector3(-line.end[0], line.end[1], line.end[2]) * (units * scale));
                VanishAt.Add(segment, line.time_end);
                EventNameTag.Add(segment, line, line.color_rgba, line.time_ns, line.time_end, units * scale);
                EventLabels.Note(segment, line);
                objects.Add(segment);
                times.Add(line.time_ns);
            }
            MergeSegments(merging, mergingLabels, mergingOrders, objects, times);
            return (objects, times);
            }
            finally { merging = null; mergingLabels = null; mergingOrders = null; }
        }

        // Pieces gathered for a line field while an event's tracks and lines
        // are made (null: not gathering).
        private static List<VirtueCore.Models.ModelGeometry.LineSpec> merging;
        private static List<int> mergingLabels;   // (each piece's EventLabels label)
        private static List<float> mergingOrders; // (each piece's draw_order: NaN, none)
        private static bool segmentNamed;
        private static int segmentLabel;      // the track's label

        // A track's own pieces (those not gathered) get its label.
        private static void NoteSegments(List<GameObject> objects, int first, Tracks track)
        {
            if (track.label == 0) return;
            for (int k = first; k < objects.Count; k++) EventLabels.Note(objects[k], track);
        }

        // A track's piece: gathered if it needs nothing of its own, else an
        // object of its own, shown from showAt.
        private static void AddSegment(List<GameObject> objects, List<float> times, Vector3 a, Vector3 b,
            float lineWidth, Color color, int sortingOrder, float showAt)
        {
            if (merging != null && segmentColor == null && segmentWidth == null && segmentGlowAt == null && !segmentNamed)
            {
                merging.Add(new VirtueCore.Models.ModelGeometry.LineSpec
                {
                    A = a, B = b, Width = lineWidth, Color = color, Glow = segmentGlow,
                    Start = showAt, End = float.PositiveInfinity
                });
                mergingLabels?.Add(segmentLabel);
                mergingOrders?.Add(segmentDrawOrder);
                return;
            }
            times.Add(showAt);
            objects.Add(MakeSegment(a, b, lineWidth, color, sortingOrder, "Event Track"));
        }

        // The gathered pieces as line fields (Hidden/VIRTUE/LineField, each
        // piece shown from its start to its end by the event's clock): solid
        // ones, which write depth as solid tracks do, and see-through and
        // glowing ones, drawn back to front (DepthSorter). Each is one object
        // of the event, shown from its first piece's time; never cut away.
        // Pieces with labels of their own (EventLabels: what tour stops name
        // them by) are made into fields of their own, one per label, so a stop
        // can show or hide them apart; pieces with a draw_order, one per
        // label and draw_order, each in its band.
        private static void MergeSegments(List<VirtueCore.Models.ModelGeometry.LineSpec> pieces, List<int> labels, List<float> orders,
                                          List<GameObject> objects, List<float> times)
        {
            if (pieces == null || pieces.Count == 0) return;
            bool mixed = false;
            if (labels != null && labels.Count == pieces.Count)
                foreach (int l in labels) if (l != 0) { mixed = true; break; }
            if (orders != null && orders.Count == pieces.Count)
                foreach (float o in orders) if (EventMaterials.InBand(o)) { mixed = true; break; }
            if (!mixed) { MergeSegments(pieces, objects, times, 0, float.NaN); return; }
            var byKey = new SortedDictionary<(int, float), List<VirtueCore.Models.ModelGeometry.LineSpec>>();
            for (int i = 0; i < pieces.Count; i++)
            {
                int l = labels != null && labels.Count == pieces.Count ? labels[i] : 0;
                float o = orders != null && orders.Count == pieces.Count && EventMaterials.InBand(orders[i]) ? orders[i] : 0f;
                if (!byKey.TryGetValue((l, o), out var list)) byKey[(l, o)] = list = new List<VirtueCore.Models.ModelGeometry.LineSpec>();
                list.Add(pieces[i]);
            }
            foreach (var kv in byKey) MergeSegments(kv.Value, objects, times, kv.Key.Item1, kv.Key.Item2);
        }

        private static void MergeSegments(List<VirtueCore.Models.ModelGeometry.LineSpec> pieces, List<GameObject> objects, List<float> times,
                                          int label, float drawOrder)
        {
            if (pieces == null || pieces.Count == 0) return;
            bool banded = EventMaterials.InBand(drawOrder);
            var solid = new List<VirtueCore.Models.ModelGeometry.LineSpec>();
            var through = new List<VirtueCore.Models.ModelGeometry.LineSpec>();
            // (in a band see-through pieces write depth and glowing ones don't:
            // those apart)
            var glowing = banded ? new List<VirtueCore.Models.ModelGeometry.LineSpec>() : through;
            foreach (var p in pieces)
                (p.Glow >= 0f ? glowing : EventMaterials.IsOpaque(p.Color) ? solid : through).Add(p);
            Shader shader = VirtueCore.Models.ModelGeometry.LineFieldShader;
            if (shader == null) { Debug.LogWarning("[EventGeometry] LineField shader not found; merged event lines won't show."); return; }
            EventMaterials.PrepareDepth();
            foreach (var group in banded ? new[] { solid, through, glowing } : new[] { solid, through })
            {
                if (group.Count == 0) continue;
                bool opaque = group == solid;
                var go = new GameObject(opaque ? "Event Lines (solid)" : "Event Lines", typeof(MeshFilter), typeof(MeshRenderer));
                go.GetComponent<MeshFilter>().sharedMesh = VirtueCore.Models.ModelGeometry.LineMesh(group);
                var material = new Material(shader)
                {
                    name = go.name,
                    renderQueue = opaque ? RenderOrder.EventOpaqueQueue : RenderOrder.EventQueue
                };
                material.SetFloat("_Timed", 1f);
                material.SetFloat("_Cut", 0f);
                material.SetFloat("_ZWrite", opaque ? 1f : 0f);
                MeshRenderer renderer = go.GetComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                renderer.sortingOrder = opaque ? RenderOrder.EventOpaqueSortingOrder : RenderOrder.EventSortingOrder(RenderOrder.EventKind.Track, 0);
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                renderer.enabled = false;
                if (!opaque) VirtueCore.Models.DepthSorter.Attach(go, true);
                if (banded) EventMaterials.Band(material, renderer, drawOrder, opaque, glow: group == glowing);
                float first = float.PositiveInfinity;
                foreach (var p in group) first = Mathf.Min(first, p.Start);
                EventLabels.Note(go, label);
                objects.Add(go);
                times.Add(first);
            }
        }

        // An event line's object, hidden; the caller places its two ends.
        // index: its place among the event's tracks and lines (unused for
        // drawing: see-through lines sort back to front, RenderOrder).
        public static GameObject MakeLine(Lines line, float units, float scale, int index)
        {
            float[] c = line.color_rgba;
            segmentGlow = line.glow;
            segmentDrawOrder = line.draw_order;
            segmentColor = ColorFormula.For(line, c);
            segmentStart = line.startPath != null ? (float)line.startPath.Start : line.time_ns;
            segmentEnd = line.startPath != null ? (float)line.startPath.End : line.time_end;
            segmentWidth = WidthOf(line, "thickness", line.thickness, units, scale);
            segmentGlowAt = FormulaValues.GlowAt(line, segmentStart, segmentEnd);
            try
            {
                return MakeSegment(Vector3.zero, Vector3.zero,
                    line.thickness >= 0f ? line.thickness * units * scale : DefaultTrackWidth,
                    new Color(c[0], c[1], c[2], c[3]),
                    RenderOrder.EventSortingOrder(RenderOrder.EventKind.Line, 0), "Event Line");
            }
            finally
            {
                segmentGlow = -1f;
                segmentDrawOrder = float.NaN;
                segmentColor = null;
                segmentWidth = null;
                segmentGlowAt = null;
            }
        }

        private static GameObject MakeSegment(Vector3 a, Vector3 b, float lineWidth, Color color, int sortingOrder, string name)
        {
            GameObject segment = new GameObject(name);
            LineRenderer lineRenderer = segment.AddComponent<LineRenderer>();
            lineRenderer.positionCount = 2;
            // Display scale is applied by the caller
            lineRenderer.SetPosition(0, a);
            lineRenderer.SetPosition(1, b);
            lineRenderer.startWidth = lineWidth;
            lineRenderer.endWidth = lineWidth;
            lineRenderer.sharedMaterial = segmentGlow >= 0f ? EventMaterials.GlowLine(segmentGlow) : EventMaterials.Line(color);
            lineRenderer.startColor = color;
            lineRenderer.endColor = color;
            // Solid tracks are depth-sorted with the other solid event objects.
            lineRenderer.sortingOrder = EventMaterials.IsOpaque(color) && segmentGlow < 0f ? RenderOrder.EventOpaqueSortingOrder : sortingOrder;
            if (EventMaterials.InBand(segmentDrawOrder))
            {
                // (its band's material and place; glow is never solid)
                bool solid = segmentGlow < 0f && EventMaterials.IsOpaque(color);
                lineRenderer.sharedMaterial = segmentGlow >= 0f
                    ? EventMaterials.BandGlowLine(segmentGlow, segmentDrawOrder)
                    : EventMaterials.BandLine(color, segmentDrawOrder);
                EventMaterials.Band(null, lineRenderer, segmentDrawOrder, solid);
            }
            segment.GetComponent<Renderer>().enabled = false;
            ChangingColor.Add(segment, segmentColor, segmentStart, segmentEnd);
            // (a glow that changes: GlowLine's _Glow, read as particles' is)
            if (segmentGlowAt != null && segmentGlow >= 0f)
                GlowChange.Add(segment, lineRenderer, GlowChange.LineGlow, segmentGlowAt, segmentStart, segmentEnd);
            if (segmentWidth != null)
            {
                Func<double, float> width = segmentWidth;
                ChangingShape.Add(segment, t => lineRenderer.startWidth = lineRenderer.endWidth = width(t), segmentStart, segmentEnd);
            }
            return segment;
        }

        // Most segments one track (helix, straight or path) may be drawn
        // with, so a tiny segment time over a long track can't make millions
        // of objects; the segments are lengthened instead.
        private const int MaxTrackSegments = 20000;

        // A path's length in metres (Unity coordinates) over its time,
        // sampled; 0 if the formulas give no numbers.
        public static double PathLength(EventPath path, float units, int samples = 256)
        {
            double span = path.End - path.Start;
            if (span <= 0) return 0;
            double length = 0;
            bool havePrev = false;
            Vector3 prev = Vector3.zero;
            for (int i = 0; i <= samples; i++)
            {
                double t = path.Start + span * i / samples;
                if (!path.TryEvaluate(t, out Vector3 p)) { havePrev = false; continue; }
                Vector3 w = new Vector3(-p.x, p.y, p.z) * units;
                if (havePrev) length += (w - prev).magnitude;
                prev = w;
                havePrev = true;
            }
            return length;
        }

        // When a path moves: from its first sampled move to the time it
        // stops for good (found to 1/2^30 of a sample), and its mean speed
        // (metres per time unit) over the sampled stretches where it moves.
        // from = to when it never moves.
        public static void MovingTime(EventPath path, float units, out double from, out double to, out double speed,
            int samples = 256)
        {
            double span = path.End - path.Start;
            from = to = path.Start;
            speed = 0;
            if (span <= 0) return;
            double length = 0, time = 0, dt = span / samples;
            int first = -1, last = -1;
            bool havePrev = false;
            Vector3 prev = Vector3.zero;
            for (int i = 0; i <= samples; i++)
            {
                double t = path.Start + span * i / samples;
                if (!path.TryEvaluate(t, out Vector3 p)) { havePrev = false; continue; }
                Vector3 w = new Vector3(-p.x, p.y, p.z) * units;
                if (havePrev)
                {
                    float d = (w - prev).magnitude;
                    if (d > 0)
                    {
                        length += d; time += dt;
                        if (first < 0) first = i - 1;
                        last = i;
                    }
                }
                prev = w;
                havePrev = true;
            }
            if (first < 0) return;
            speed = length / time;
            from = path.Start + dt * first;
            to = path.Start + dt * last;
            // it stops somewhere in the last moving stretch: where it reaches its final place
            if (last < samples && path.TryEvaluate(to, out Vector3 end))
            {
                double lo = to - dt, hi = to;
                for (int k = 0; k < 30; k++)
                {
                    double mid = 0.5 * (lo + hi);
                    if (path.TryEvaluate(mid, out Vector3 q) && q == end) hi = mid; else lo = mid;
                }
                to = hi;
            }
        }

        // A track with a "path": the line the path traces from time[0] to
        // time[1] (also split where an older multi-piece path's next piece
        // takes over, so corners stay sharp). Each segment appears at its end
        // time, as a helix track's do. Pieces are segmentLength long (length
        // unit) when the track gives one, else segmentTime long. Only the
        // track's own boundary applies (the header's tracker_boundary never
        // did): the line ends where it first leaves it.
        private static void AddPathTrack(EventPath path, float units, float scale, float segmentLength,
            float segmentTime, Boundary? boundary, float lineWidth, Color color, int sortingOrder,
            List<GameObject> eventTracks, List<float> eventTrackTimes)
        {
            double span = path.End - path.Start;
            if (span <= 0) return;
            // Pieces (format 4.0.0): with a segment length, a time step of
            // segment / v, v the mean speed over the sampled stretches where
            // it moves; else 200 pieces over the time it moves (a track that
            // stops early, e.g. at a boundary, keeps its pieces short). Pieces
            // that don't move aren't drawn.
            double step;
            MovingTime(path, units, out double moveFrom, out double moveTo, out double speed);
            double moveSpan = moveTo - moveFrom;
            if (moveSpan <= 0) moveSpan = span;
            step = segmentLength > 0f && speed > 0 ? segmentLength * units / speed : moveSpan / 200.0;
            if (moveSpan / step > MaxTrackSegments) step = moveSpan / MaxTrackSegments;
            // (after it stops, nothing more is drawn: sampled up to then)
            double sampleTo = moveTo > moveFrom ? Math.Min(path.End, moveTo + step) : path.End;

            var times = new List<double>();
            for (double t = path.Start; t < sampleTo; t += step) times.Add(t);
            foreach (double s in path.PieceStarts)
                if (s > path.Start && s < path.End) times.Add(s);
            times.Add(path.End);
            times.Sort();

            bool havePrev = false;
            Vector3 prev = Vector3.zero;
            double prevTime = path.Start;
            foreach (double t in times)
            {
                if (havePrev && t - prevTime < 1e-9) continue;
                if (!path.TryEvaluate(t, out Vector3 p))
                {
                    havePrev = false;   // a gap where the formula gives no number
                    continue;
                }
                Vector3 world = new Vector3(-p.x, p.y, p.z) * units;   // file -> Unity: x mirrored, metres
                if (boundary.HasValue && !boundary.Value.Contains(world))
                    break;
                if (havePrev && world == prev)
                {
                    prevTime = t;   // (still: no piece)
                    continue;
                }
                if (havePrev)
                {
                    AddSegment(eventTracks, eventTrackTimes, prev * scale, world * scale, lineWidth, color, sortingOrder, (float)t);
                }
                prev = world;
                prevTime = t;
                havePrev = true;
            }
        }
    }
}
