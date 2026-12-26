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
        // keep the fixed order of their kind and index.
        private static void SetEventMaterial(Renderer renderer, Material material, RenderOrder.EventKind kind, int index)
        {
            EventMaterials.Prepare(material);
            renderer.sharedMaterial = material;
            renderer.sortingOrder = RenderOrder.EventSortingOrder(kind, index, EventMaterials.IsOpaque(material.color));
        }

        // A solid event object's look: its material. (Glow is for spheroids
        // and curves only; FileFormat rejects it on other shapes.)
        private static void SetLook(Renderer renderer, EventObject o, float[] rgba, Func<float[], Material> makeMaterial,
                                    RenderOrder.EventKind kind, int index)
        {
            SetEventMaterial(renderer, makeMaterial(rgba), kind, index);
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
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.enabled = false;
            VanishAt.Add(go, hit.time_end);
            ChangingColor.Add(go, ColorFormula.For(hit, rgba), hit.time_ns, hit.time_end);
            HitShape(go, hit, totScale, true);
            // (a glow that changes: GlowChange, read as particles' is)
            GlowChange.Add(go, renderer, GlowChange.SpriteGlow,
                FormulaValues.GlowAt(hit, hit.time_ns, hit.time_end), hit.time_ns, hit.time_end);
            EventNameTag.Add(go, hit, rgba, hit.time_ns, hit.time_end);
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

        private static void HexahedronShape(GameObject go, Hexahedrons hex, float totScale)
        {
            if (!FormulaValues.Any(hex)) return;
            Transform tr = go.transform;
            float[] p = new float[3], r = new float[3];
            ChangingShape.Add(go, t =>
            {
                tr.localPosition = Place(FormulaValues.At(hex, "position", hex.position, t, p), totScale);
                tr.localEulerAngles = Euler(FormulaValues.At(hex, "rotation", hex.euler_angles_deg, t, r));
            }, hex.time_ns, hex.time_end);
        }

        // A cluster: a bar from its position straight away from the origin,
        // length long and granularity across.
        private static void PlaceCluster(Transform tr, float[] position, float length, float granularity, float totScale)
        {
            Vector3 at = Place(position, totScale);
            Vector3 direction = at.sqrMagnitude > 0f ? at.normalized : Vector3.forward;
            tr.localPosition = at + direction * (length * totScale / 2f);
            tr.localScale = new Vector3(granularity * totScale, granularity * totScale, length * totScale);
            tr.localRotation = Quaternion.LookRotation(direction);
        }

        private static void ClusterShape(GameObject go, Clusters cluster, float totScale)
        {
            if (!FormulaValues.Any(cluster)) return;
            Transform tr = go.transform;
            float[] p = new float[3];
            ChangingShape.Add(go, t => PlaceCluster(tr,
                FormulaValues.At(cluster, "position", cluster.position, t, p),
                FormulaValues.At(cluster, "length", cluster.length, t),
                FormulaValues.At(cluster, "granularity", cluster.granularity, t), totScale),
                cluster.time_ns, cluster.time_end);
        }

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

        public static Mesh CreateConeMesh(float radius, float height)
        {
            Mesh mesh = new Mesh();

            int segments = 20; // Number of segments for the base circle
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
                    continue;
                }
                GameObject hitObject = CreateDisplayPrimitive(PrimitiveType.Sphere);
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
                SetEventMaterial(hitObject.GetComponent<MeshRenderer>(), material, RenderOrder.EventKind.Hit, j);
                VanishAt.Add(hitObject, JsonHitObject.time_end);
                ChangingColor.Add(hitObject, ColorFormula.For(JsonHitObject, JsonHitObject.color_rgba), JsonHitObject.time_ns, JsonHitObject.time_end);
                HitShape(hitObject, JsonHitObject, totScale, false);
                EventNameTag.Add(hitObject, JsonHitObject, JsonHitObject.color_rgba, JsonHitObject.time_ns, JsonHitObject.time_end);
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
                eventBlockObjects[j].transform.position = new Vector3(-1f * JsonBlockObject.position[0] * totScale, JsonBlockObject.position[1] * totScale, JsonBlockObject.position[2] * totScale);
                eventBlockObjects[j].transform.localScale = new Vector3(JsonBlockObject.size[0] * totScale, JsonBlockObject.size[1] * totScale, JsonBlockObject.size[2] * totScale);
                eventBlockObjects[j].transform.eulerAngles = new Vector3(JsonBlockObject.euler_angles_deg[0], -JsonBlockObject.euler_angles_deg[1], JsonBlockObject.euler_angles_deg[2]);
                eventBlockObjects[j].GetComponent<Renderer>().enabled = false;

                SetLook(eventBlockObjects[j].GetComponent<MeshRenderer>(), JsonBlockObject, JsonBlockObject.color_rgba, makeMaterial, RenderOrder.EventKind.Block, j);
                VanishAt.Add(eventBlockObjects[j], JsonBlockObject.time_end);
                ChangingColor.Add(eventBlockObjects[j], ColorFormula.For(JsonBlockObject, JsonBlockObject.color_rgba), JsonBlockObject.time_ns, JsonBlockObject.time_end);
                BlockShape(eventBlockObjects[j], JsonBlockObject, totScale);
                EventNameTag.Add(eventBlockObjects[j], JsonBlockObject, JsonBlockObject.color_rgba, JsonBlockObject.time_ns, JsonBlockObject.time_end);
            }
            return (eventBlockObjects, blockTimeData);
        }

        // An event's blocks followed by its hexahedrons. Both are solid
        // shapes shown at their time, so hexahedrons share the block
        // arrays (and so all of their timing, show/hide and clearing).
        public static (GameObject[], float[]) CreateBlockObjects(EventData evt, float totScale, Func<float[], Material> makeMaterial)
        {
            (GameObject[] blocks, float[] blockTimes) = CreateBlockObjects(evt?.blocks, totScale, makeMaterial);
            if (evt?.hexahedrons == null || evt.hexahedrons.Count == 0)
                return (blocks, blockTimes);

            GameObject[] hexes;
            float[] hexTimes;
            try
            {
                (hexes, hexTimes) = CreateHexahedronObjects(evt.hexahedrons, totScale, makeMaterial, blocks.Length);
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

                string problem = VirtueCore.Models.ModelGeometry.ValidateHexahedronVertices(data.vertices);
                if (problem != null)
                {
                    // Clean up the ones already made, since the caller gets
                    // nothing back to destroy.
                    for (int k = 0; k < j; k++)
                        UnityEngine.Object.Destroy(objects[k]);
                    throw new FormatException("hexahedron " + j + " " + problem);
                }

                times[j] = data.time_ns;

                GameObject hexahedron = new GameObject("Event Hexahedron", typeof(MeshFilter), typeof(MeshRenderer));
                Vector3[] corners = VirtueCore.Models.ModelGeometry.HexahedronCorners(data.vertices, totScale);
                hexahedron.GetComponent<MeshFilter>().mesh = VirtueCore.Models.ModelGeometry.BuildHexahedronMesh(corners);

                hexahedron.transform.eulerAngles = new Vector3(data.euler_angles_deg[0], -data.euler_angles_deg[1], data.euler_angles_deg[2]);
                hexahedron.transform.position = new Vector3(-data.position[0] * totScale, data.position[1] * totScale, data.position[2] * totScale);

                MeshRenderer renderer = hexahedron.GetComponent<MeshRenderer>();
                renderer.enabled = false;

                SetLook(renderer, data, data.color_rgba, makeMaterial, RenderOrder.EventKind.Block, firstOrder + j);

                VanishAt.Add(hexahedron, data.time_end);
                ChangingColor.Add(hexahedron, ColorFormula.For(data, data.color_rgba), data.time_ns, data.time_end);
                HexahedronShape(hexahedron, data, totScale);
                EventNameTag.Add(hexahedron, data, data.color_rgba, data.time_ns, data.time_end);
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

                // Get the cluster's coordinates and size
                float x = -1f * JsonClusterObject.position[0] * totScale;
                float y = JsonClusterObject.position[1] * totScale;
                float z = JsonClusterObject.position[2] * totScale;
                float granularity = JsonClusterObject.granularity * totScale;
                float length = JsonClusterObject.length * totScale;

                eventClusterObjects[j] = CreateDisplayPrimitive(PrimitiveType.Cube);

                // Determine the direction vector
                Vector3 direction = new Vector3(x, y, z).normalized;

                // Position the bar so one end is at the designated coordinates (x, y, z)
                Vector3 position = new Vector3(x, y, z) + direction * (length / 2f);
                eventClusterObjects[j].transform.position = position;

                // Scale the cube (make sure its length corresponds to the 'length' value, and its width to 'granularity')
                eventClusterObjects[j].transform.localScale = new Vector3(granularity, granularity, length);

                // Rotate the cube to face away from the origin (point along the direction vector)
                eventClusterObjects[j].transform.rotation = Quaternion.LookRotation(direction);

                eventClusterObjects[j].GetComponent<Renderer>().enabled = false;

                SetLook(eventClusterObjects[j].GetComponent<MeshRenderer>(), JsonClusterObject, JsonClusterObject.color_rgba, makeMaterial, RenderOrder.EventKind.Cluster, j);
                VanishAt.Add(eventClusterObjects[j], JsonClusterObject.time_end);
                ChangingColor.Add(eventClusterObjects[j], ColorFormula.For(JsonClusterObject, JsonClusterObject.color_rgba), JsonClusterObject.time_ns, JsonClusterObject.time_end);
                ClusterShape(eventClusterObjects[j], JsonClusterObject, totScale);
                EventNameTag.Add(eventClusterObjects[j], JsonClusterObject, JsonClusterObject.color_rgba, JsonClusterObject.time_ns, JsonClusterObject.time_end);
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
                Mesh coneMesh = JetChanges(JsonJetObject) ? CreateConeMesh(1f, 1f) : CreateConeMesh(radius, length);
                MeshFilter meshFilter = eventJetObjects[j].AddComponent<MeshFilter>();
                meshFilter.mesh = coneMesh;

                MeshRenderer renderer = eventJetObjects[j].AddComponent<MeshRenderer>();

                SetLook(renderer, JsonJetObject, JsonJetObject.color_rgba, makeMaterial, RenderOrder.EventKind.Jet, j);

                eventJetObjects[j].transform.position = new Vector3(x, y, z);
                eventJetObjects[j].transform.rotation = Quaternion.LookRotation(direction) * Quaternion.Euler(90, 0, 0);  // Rotate 90 degrees around the X axis

                eventJetObjects[j].GetComponent<Renderer>().enabled = false;
                VanishAt.Add(eventJetObjects[j], JsonJetObject.time_end);
                ChangingColor.Add(eventJetObjects[j], ColorFormula.For(JsonJetObject, JsonJetObject.color_rgba), JsonJetObject.time_ns, JsonJetObject.time_end);
                JetShape(eventJetObjects[j], JsonJetObject, totScale);
                EventNameTag.Add(eventJetObjects[j], JsonJetObject, JsonJetObject.color_rgba, JsonJetObject.time_ns, JsonJetObject.time_end);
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
                int firstSegment = eventTracks.Count;

                if (track.path != null)
                {
                    AddPathTrack(track.path, units, scale, track.segment, trackSegmentLength, own,
                        lineWidth, color, order, eventTracks, eventTrackTimes);
                    EventNameTag.AddTrack(eventTracks, firstSegment, track, segmentStart, segmentEnd);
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
                EventNameTag.AddTrack(eventTracks, firstSegment, track, segmentStart, segmentEnd);
            }

            segmentGlow = -1f;
            segmentDrawOrder = float.NaN;
            segmentColor = null;
            segmentWidth = null;
            segmentGlowAt = null;
            segmentNamed = false;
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
                    continue;
                }
                GameObject segment = MakeLine(line, units, scale, (evt.tracks?.Count ?? 0) + j);
                LineRenderer renderer = segment.GetComponent<LineRenderer>();
                renderer.SetPosition(0, new Vector3(-line.start[0], line.start[1], line.start[2]) * (units * scale));
                renderer.SetPosition(1, new Vector3(-line.end[0], line.end[1], line.end[2]) * (units * scale));
                VanishAt.Add(segment, line.time_end);
                EventNameTag.Add(segment, line, line.color_rgba, line.time_ns, line.time_end);
                objects.Add(segment);
                times.Add(line.time_ns);
            }
            MergeSegments(merging, objects, times);
            return (objects, times);
            }
            finally { merging = null; }
        }

        // Pieces gathered for a line field while an event's tracks and lines
        // are made (null: not gathering).
        private static List<VirtueCore.Models.ModelGeometry.LineSpec> merging;
        private static bool segmentNamed;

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
        private static void MergeSegments(List<VirtueCore.Models.ModelGeometry.LineSpec> pieces, List<GameObject> objects, List<float> times)
        {
            if (pieces == null || pieces.Count == 0) return;
            var solid = new List<VirtueCore.Models.ModelGeometry.LineSpec>();
            var through = new List<VirtueCore.Models.ModelGeometry.LineSpec>();
            foreach (var p in pieces)
                (p.Glow < 0f && EventMaterials.IsOpaque(p.Color) ? solid : through).Add(p);
            Shader shader = VirtueCore.Models.ModelGeometry.LineFieldShader;
            if (shader == null) { Debug.LogWarning("[EventGeometry] LineField shader not found; merged event lines won't show."); return; }
            EventMaterials.PrepareDepth();
            foreach (var group in new[] { solid, through })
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
                float first = float.PositiveInfinity;
                foreach (var p in group) first = Mathf.Min(first, p.Start);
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
