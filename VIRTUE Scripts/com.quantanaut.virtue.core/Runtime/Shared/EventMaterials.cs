using UnityEngine;

namespace VirtueCore.Shared
{
    // How event objects draw: depth-tested among themselves, like opaque
    // geometry, so a near track or hit hides a far one -- but always on top
    // of every model part.
    //
    //  1. The models draw first (negative sorting orders, and queues below
    //     EventQueue; see RenderOrder).
    //  2. A screen-filling quad (Hidden/VIRTUE/DepthReset) then resets the
    //     depth buffer to the far plane without touching colour, so nothing a
    //     model wrote (FBX models loaded with TriLib can write depth) can hide
    //     an event object -- except while a solid scene model is shown
    //     (ModelsHideEvents), which hides events like the solid object it is.
    //  2b. The human figures (AddOccluders) write their depth again, so
    //     they still hide the event objects behind them.
    //  3. Solid event objects (alpha >= OpaqueAlpha) draw next, writing depth.
    //     Their order doesn't matter: the depth buffer keeps the nearest.
    //  4. See-through event objects draw last, in RenderOrder's fixed order,
    //     depth-tested (hidden behind nearer solid ones) but not writing depth,
    //     so they don't hide whatever is behind them.
    //
    // Shaders are in this package's Resources/VirtueShaders, so every build
    // includes them; if one were missing, the old shader is used instead
    // (the old look: no depth among events).
    public static class EventMaterials
    {
        // Alpha at or above this counts as solid.
        public const float OpaqueAlpha = 0.99f;

        public static bool IsOpaque(Color color) => color.a >= OpaqueAlpha;

        // "accept_light": an opaque object lit by the scene's lights, as the
        // 3D models are -- on the "Accept Light" layer, the only one they
        // reach, its material's _Lit on (EventDiffuse, ModelDiffuse). A mesh
        // without normals is lit by its faces' own directions (_FlatNormals).
        // A see-through object, or one whose material isn't one of those,
        // is left as it is.
        public static void AcceptLight(Renderer r)
        {
            if (r == null) return;
            Material m = r.sharedMaterial;
            if (m == null || !m.HasProperty("_Lit") || !IsOpaque(m.color)) return;
            m.SetFloat("_Lit", 1f);
            Mesh mesh = r.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null;
            bool normals = mesh != null && mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Normal);
            m.SetFloat("_FlatNormals", normals ? 0f : 1f);
            if (!normals) OutwardOnly(mesh);
            int layer = LayerMask.NameToLayer("Accept Light");
            if (layer >= 0) r.gameObject.layer = layer;
        }

        // A box or hexahedron (8 corners, every face drawn both ways round,
        // ModelGeometry.BuildHexahedronMesh) keeps only its faces' outward
        // sides: a static part writes no depth, so its far faces' inner
        // sides, lit differently from the near faces, would show through.
        // Its own mesh, changed in place (corners that move later keep these
        // faces).
        private static void OutwardOnly(Mesh mesh)
        {
            if (mesh == null || mesh.vertexCount != 8) return;
            int[] tri = mesh.triangles;
            if (tri.Length != 72) return;
            Vector3[] v = mesh.vertices;
            Vector3 center = Vector3.zero;
            foreach (Vector3 p in v) center += p / 8f;
            var keep = new System.Collections.Generic.List<int>(36);
            for (int i = 0; i < tri.Length; i += 3)
            {
                Vector3 a = v[tri[i]], b = v[tri[i + 1]], c = v[tri[i + 2]];
                if (Vector3.Dot(Vector3.Cross(b - a, c - a), (a + b + c) / 3f - center) > 0f)
                {
                    keep.Add(tri[i]); keep.Add(tri[i + 1]); keep.Add(tri[i + 2]);
                }
            }
            if (keep.Count > 0) mesh.triangles = keep.ToArray();
        }

        private static Shader diffuse, line, depthReset, depthOnly;
        private static Material occluderMaterial;
        private static bool loaded;
        private static bool modelsHideEvents;

        // True while a solid model is shown (the FBX scene models, such as
        // the ePIC IP6 Menagerie: halls, magnets, a cut-away detector). Step 2
        // is then skipped, so the model's own depth hides the event objects
        // behind its walls and parts, as a solid object would. Models built
        // from files are see-through and don't write depth, so this changes
        // nothing for them.
        public static bool ModelsHideEvents
        {
            get => modelsHideEvents;
            set
            {
                modelsHideEvents = value;
                if (depthResetObject != null) depthResetObject.GetComponent<MeshRenderer>().enabled = !value;
            }
        }
        private static readonly Material[] lineMaterials = new Material[2];
        private static GameObject depthResetObject;

        private static void Load()
        {
            if (loaded) return;
            loaded = true;
            diffuse = Resources.Load<Shader>("VirtueShaders/EventDiffuse");
            line = Resources.Load<Shader>("VirtueShaders/EventLine");
            depthReset = Resources.Load<Shader>("VirtueShaders/DepthReset");
            depthOnly = Resources.Load<Shader>("VirtueShaders/DepthOnly");
            if (diffuse == null || line == null || depthReset == null)
                Debug.LogWarning("[EventMaterials] Event shaders not found; events draw without depth.");
        }

        // Step 2b: every mesh under `root` (the human figures) gets a child
        // that draws the same mesh again just after the depth reset, writing
        // only depth, so event objects behind it are hidden as by a solid
        // object. The children go with their meshes: hiding `root` hides
        // them too. Safe to call more than once.
        public static void AddOccluders(GameObject root)
        {
            if (root == null) return;
            Load();
            if (depthOnly == null) return;
            if (occluderMaterial == null)
                occluderMaterial = new Material(depthOnly)
                {
                    name = "Event Occluder",
                    renderQueue = RenderOrder.EventOccluderQueue,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
            AddOccluders(root, occluderMaterial, "Event Occluder", RenderOrder.EventOccluderSortingOrder);
            // (and again in every draw order band or static run: each resets the depth too)
            if (!occluderRoots.Contains(root)) occluderRoots.Add(root);
            foreach (float v in layouts.Keys) AddBandOccluders(root, v);
        }

        // A solid model (SolidModel: an FBX) is shown: its own depth hides
        // the default band's event objects (step 2 is skipped), but each draw
        // order band resets the depth, so it writes its depth again in each.
        public static void AddSolidModel(GameObject root)
        {
            if (root == null) return;
            Load();
            if (depthOnly == null) return;
            if (!occluderRoots.Contains(root)) occluderRoots.Add(root);
            foreach (float v in layouts.Keys) AddBandOccluders(root, v);
        }

        private static readonly System.Collections.Generic.List<GameObject> occluderRoots = new System.Collections.Generic.List<GameObject>();
        private static readonly System.Collections.Generic.Dictionary<float, Material> bandOccluderMaterials =
            new System.Collections.Generic.Dictionary<float, Material>();

        private static readonly System.Collections.Generic.Dictionary<float, System.Collections.Generic.List<Renderer>> bandOccluders =
            new System.Collections.Generic.Dictionary<float, System.Collections.Generic.List<Renderer>>();

        private static void AddBandOccluders(GameObject root, float v)
        {
            if (root == null || depthOnly == null) return;
            if (!bandOccluderMaterials.TryGetValue(v, out Material m) || m == null)
                m = bandOccluderMaterials[v] = new Material(depthOnly)
                {
                    name = "Event Occluder (band " + v + ")",
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
            if (!bandOccluders.TryGetValue(v, out var list)) list = bandOccluders[v] = new System.Collections.Generic.List<Renderer>();
            AddOccluders(root, m, "Event Occluder (band " + v + ")", 0, list);
            ApplyOccluders(v);
        }

        private static void ApplyOccluders(float v)
        {
            bool used = layouts.TryGetValue(v, out Layout l);
            if (bandOccluderMaterials.TryGetValue(v, out Material m) && m != null) m.renderQueue = l.occluderQueue;
            if (bandOccluders.TryGetValue(v, out var list))
            {
                list.RemoveAll(r => r == null);
                foreach (Renderer r in list) { r.sortingOrder = l.occluderOrder; r.enabled = used; }
            }
        }

        private static void AddOccluders(GameObject root, Material material, string childName, int sortingOrder,
            System.Collections.Generic.List<Renderer> made = null)
        {
            foreach (Renderer source in root.GetComponentsInChildren<Renderer>(true))
            {
                if (source.name.StartsWith("Event Occluder") || source.transform.Find(childName) != null) continue;
                Mesh mesh = null;
                if (source is SkinnedMeshRenderer skinned)
                {
                    // The pose it's in now; the figures don't move.
                    mesh = new Mesh { name = skinned.name + " (occluder)" };
                    skinned.BakeMesh(mesh);   // in its own space; the child takes its transform
                }
                else if (source is MeshRenderer && source.TryGetComponent(out MeshFilter filter))
                    mesh = filter.sharedMesh;
                if (mesh == null) continue;

                var go = new GameObject(childName, typeof(MeshFilter), typeof(MeshRenderer));
                go.layer = source.gameObject.layer;
                go.transform.SetParent(source.transform, false);
                go.GetComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = go.GetComponent<MeshRenderer>();
                var materials = new Material[Mathf.Max(1, mesh.subMeshCount)];
                for (int i = 0; i < materials.Length; i++) materials[i] = material;
                renderer.sharedMaterials = materials;
                renderer.sortingOrder = sortingOrder;
                made?.Add(renderer);
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                renderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
                renderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            }
        }

        // A new event material in the given colour.
        public static Material Make(float[] rgba)
        {
            Load();
            var material = new Material(diffuse != null ? diffuse : Shader.Find("Transparent/Diffuse"))
            {
                color = new Color(rgba[0], rgba[1], rgba[2], rgba[3])
            };
            Prepare(material);
            return material;
        }

        // Turns any event material (an edition's own, say) into one that
        // draws as above, keeping its colour; sets its queue.
        public static void Prepare(Material material)
        {
            Load();
            EnsureDepthReset();
            if (diffuse != null && material.shader != diffuse)
                material.shader = diffuse;   // _Color carries over
            bool opaque = IsOpaque(material.color);
            if (material.HasProperty("_ZWrite")) material.SetFloat("_ZWrite", opaque ? 1f : 0f);
            material.renderQueue = opaque ? RenderOrder.EventOpaqueQueue : RenderOrder.EventQueue;
        }

        // For event objects with a material of their own (glow particles):
        // makes sure the models' depth is out of the way (step 2).
        public static void PrepareDepth()
        {
            Load();
            EnsureDepthReset();
        }

        // The shared material for event tracks of this colour's kind (lines
        // take their colour from the LineRenderer, so two materials do).
        public static Material Line(Color color)
        {
            Load();
            EnsureDepthReset();
            bool opaque = IsOpaque(color);
            int i = opaque ? 1 : 0;
            if (lineMaterials[i] == null)
            {
                if (line == null)
                {
                    lineMaterials[i] = SharedMaterials.Line(RenderOrder.EventQueue);
                }
                else
                {
                    lineMaterials[i] = new Material(line)
                    {
                        name = "Event Line Material (" + (opaque ? "solid" : "see-through") + ")",
                        renderQueue = opaque ? RenderOrder.EventOpaqueQueue : RenderOrder.EventQueue,
                        hideFlags = HideFlags.DontUnloadUnusedAsset
                    };
                    lineMaterials[i].SetFloat("_ZWrite", opaque ? 1f : 0f);
                }
            }
            return lineMaterials[i];
        }

        // ---- Glow ("glow": light instead of a lit surface; spheroids and curves) ----
        private static Shader glowLine, glowSprite;
        private static readonly System.Collections.Generic.Dictionary<float, Material> glowLineMaterials =
            new System.Collections.Generic.Dictionary<float, Material>();

        public static Shader GlowLineShader => glowLine != null ? glowLine : glowLine = Resources.Load<Shader>("VirtueShaders/GlowLine");
        public static Shader GlowSpriteShader => glowSprite != null ? glowSprite : glowSprite = Resources.Load<Shader>("VirtueShaders/EventGlow");

        // The shared material of glowing event tracks and lines of glow g
        // (0 crisp to 1 soft; their colour is the LineRenderer's): one for
        // each g in use.
        public static Material GlowLine(float g)
        {
            PrepareDepth();
            g = Mathf.Clamp01(g);
            if (!glowLineMaterials.TryGetValue(g, out Material material) || material == null)
            {
                Shader shader = GlowLineShader;
                if (shader == null) return Line(new Color(1f, 1f, 1f, 0.5f));
                material = new Material(shader)
                {
                    name = "Event Glow Line",
                    renderQueue = RenderOrder.EventQueue,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                material.SetFloat("_Glow", g);
                glowLineMaterials[g] = material;
            }
            return material;
        }

        // A glowing round event object's material (a hit: a soft sprite facing
        // the camera, see Hidden/VIRTUE/EventGlow), in the given colour.
        public static Material GlowSprite(float[] rgba)
        {
            PrepareDepth();
            Shader shader = GlowSpriteShader;
            if (shader == null) return Make(rgba);
            return new Material(shader)
            {
                name = "Event Glow",
                color = new Color(rgba[0], rgba[1], rgba[2], rgba[3]),
                renderQueue = RenderOrder.EventQueue
            };
        }

        // ---- Draw order bands (an event object's "draw_order") ----
        // Event objects without one are at 0: the band above. Each other
        // value is a band of its own, drawn in the same steps (depth reset;
        // the figures' and any solid FBX's depth again, so they still hide
        // what is behind them; solid; see-through): so a band is always drawn over the
        // bands before it, yet depth-tested within itself. Lower values draw
        // later: negative ones over the default band, positive ones behind
        // it. Static objects are on the same list (see "One draw order list"
        // below), and those without a draw_order are at 0 too.
        //
        // Positive bands: sorting order 0 (with the default band's reset and
        // solid objects) and queues below EventDepthResetQueue. Negative
        // bands: sorting orders above every default band's, below the name
        // tags, and queues above EventQueue.
        private sealed class Banded
        {
            public Material material;
            public Renderer renderer;
            public float value;
            public bool opaque;
            public bool glow;
        }

        private static readonly System.Collections.Generic.List<float> bandValues = new System.Collections.Generic.List<float>();
        private static readonly System.Collections.Generic.List<Banded> banded = new System.Collections.Generic.List<Banded>();
        private static readonly System.Collections.Generic.Dictionary<float, GameObject> bandResets =
            new System.Collections.Generic.Dictionary<float, GameObject>();
        private static readonly System.Collections.Generic.Dictionary<(float, bool), Material> bandLineMaterials =
            new System.Collections.Generic.Dictionary<(float, bool), Material>();

        // Whether a draw_order (NaN: not given) puts an object in a band of its own.
        public static bool InBand(float drawOrder) => !float.IsNaN(drawOrder) && drawOrder != 0f;

        // Puts a material (its queue) and/or a renderer (its sorting order)
        // in draw_order's band; either may be null. In a band every object
        // but a glow writes depth, see-through and fading ones too (drawn
        // after the solid ones, nearest last): an object always hides what
        // is behind it in its band, as its draw order says. (Glow doesn't:
        // its sprites are squares.)
        public static void Band(Material material, Renderer renderer, float drawOrder, bool opaque, bool glow = false)
        {
            if (!InBand(drawOrder)) return;
            Load();
            var x = new Banded { material = material, renderer = renderer, value = drawOrder, opaque = opaque, glow = glow };
            banded.Add(x);
            if (!bandValues.Contains(drawOrder))
            {
                // (places move: everything placed again)
                bandValues.Add(drawOrder);
                Relayout();
            }
            else Apply(x);
        }

        // A band's line material (lines take their colour from the
        // LineRenderer): one per band and solid/see-through.
        public static Material BandLine(Color color, float drawOrder)
        {
            if (!InBand(drawOrder)) return Line(color);
            bool opaque = IsOpaque(color);
            if (!bandLineMaterials.TryGetValue((drawOrder, opaque), out Material m) || m == null)
            {
                m = new Material(Line(color)) { name = "Event Line Material (band " + drawOrder + ")", hideFlags = HideFlags.DontUnloadUnusedAsset };
                bandLineMaterials[(drawOrder, opaque)] = m;
                Band(m, null, drawOrder, opaque);
            }
            return m;
        }

        // A band's glow line material (glow g): one per band and g.
        private static readonly System.Collections.Generic.Dictionary<(float, float), Material> bandGlowLineMaterials =
            new System.Collections.Generic.Dictionary<(float, float), Material>();

        public static Material BandGlowLine(float g, float drawOrder)
        {
            Material plain = GlowLine(g);
            if (!InBand(drawOrder)) return plain;
            g = Mathf.Clamp01(g);
            if (!bandGlowLineMaterials.TryGetValue((drawOrder, g), out Material m) || m == null)
            {
                m = new Material(plain) { name = "Event Glow Line (band " + drawOrder + ")", hideFlags = HideFlags.DontUnloadUnusedAsset };
                bandGlowLineMaterials[(drawOrder, g)] = m;
                Band(m, null, drawOrder, false, glow: true);
            }
            return m;
        }

        // ---- One draw order list: static objects too ----
        // Static objects (model parts) are on the same list: lower drawn
        // later. Their places are worked out here with the bands', each time
        // a value is added (Relayout):
        //  - behind the default band (values > 0), in drawing order: static
        //    values (two sorting orders each, the parts' then their
        //    outlines', from -N up to -1) and animated
        //    bands; static values that follow a band start a "run" with its
        //    own depth reset and occluders, so they draw over that band.
        //    With no animated band there, static objects get exactly the
        //    places they always had (-distinct .. -1, DetectorTransparentQueue).
        //  - static objects at 0 tie with the default band: after its solid
        //    objects, before its see-through ones.
        //  - in front of the default band (values < 0): the same, from
        //    sorting order 28001, queues from 3501 (a run first resets).
        // Static objects don't write depth (see-through, as always), except
        // in an animated band's see-through step (their value the band's),
        // where they write it as the band's own see-through objects do; a
        // band or run's occluders keep a solid FBX and the figures hiding.

        // A band's (or a static run's) steps: depth reset, occluders (the
        // figures, a solid FBX: their depth again), solid objects,
        // see-through objects (a run: its static objects), glow last. Glow
        // writes no depth and its sprites are batched into one mesh, which
        // Unity places by the batch's center: drawn with the see-through
        // objects, a farther static part could cover a nearer glow. After
        // them, depth-tested, a glow shows in front of what's behind it and
        // is hidden by what's in front of it that writes depth (solid
        // objects, static surfaces, the band's see-through objects).
        private struct Layout
        {
            public int resetQueue, occluderQueue, opaqueQueue, seeQueue, glowQueue;
            public int resetOrder, occluderOrder, opaqueOrder, seeOrder, glowOrder;
        }

        private sealed class StaticPart
        {
            public Renderer renderer;
            public float value;
        }

        private static readonly System.Collections.Generic.List<StaticPart> staticParts = new System.Collections.Generic.List<StaticPart>();
        private static readonly System.Collections.Generic.Dictionary<float, Layout> layouts = new System.Collections.Generic.Dictionary<float, Layout>();
        private static readonly System.Collections.Generic.Dictionary<float, (int order, int queue)> staticSlots =
            new System.Collections.Generic.Dictionary<float, (int, int)>();

        // A built model's parts and their draw orders (static objects): placed
        // on the one list. Their materials are their own.
        public static void Statics(System.Collections.Generic.List<(Renderer renderer, float value)> parts)
        {
            // (a part placed again, a rebuilt model: its new value only)
            var again = new System.Collections.Generic.HashSet<Renderer>();
            foreach (var (r, _) in parts) if (r != null) again.Add(r);
            staticParts.RemoveAll(s => s.renderer == null || again.Contains(s.renderer));
            foreach (var (r, v) in parts)
                if (r != null) staticParts.Add(new StaticPart { renderer = r, value = v });
            Relayout();
        }

        private static Layout LayoutOf(float v) => layouts.TryGetValue(v, out Layout l) ? l : default;

        private static void Relayout()
        {
            Load();
            layouts.Clear();
            staticSlots.Clear();
            inBandStatics.Clear();
            staticParts.RemoveAll(s => s.renderer == null);
            banded.RemoveAll(b => b.material == null && b.renderer == null);
            var statics = new System.Collections.Generic.HashSet<float>();
            var values = new System.Collections.Generic.SortedSet<float>(bandValues);
            foreach (StaticPart s in staticParts) { statics.Add(s.value); values.Add(s.value); }
            // (the edges files ask for: one value of their own, drawn last)
            wireLines.RemoveWhere(l => l == null);
            if (wireLines.Count > 0) { statics.Add(WireValue); values.Add(WireValue); }
            var behind = new System.Collections.Generic.List<float>();
            var front = new System.Collections.Generic.List<float>();
            foreach (float v in values.Reverse())   // drawn first to last
                if (v > 0f) behind.Add(v);
                else if (v < 0f) front.Add(v);
            LayoutRegion(behind, statics, true);
            LayoutRegion(front, statics, false);
            if (statics.Contains(0f)) staticSlots[0f] = (RenderOrder.EventOpaqueSortingOrder, RenderOrder.EventQueue);

            // what each key needs, and nothing left over from an earlier layout
            foreach (float key in layouts.Keys) EnsureBandReset(key);
            occluderRoots.RemoveAll(g => g == null);
            foreach (GameObject root in occluderRoots)
                foreach (float key in layouts.Keys) AddBandOccluders(root, key);
            foreach (Banded b in banded) Apply(b);
            foreach (var kv in bandResets) ApplyReset(kv.Key, kv.Value);
            foreach (float key in new System.Collections.Generic.List<float>(bandOccluders.Keys)) ApplyOccluders(key);
            foreach (StaticPart s in staticParts)
                if (staticSlots.TryGetValue(s.value, out var slot))
                {
                    Material m = s.renderer.sharedMaterial;
                    bool inBand = inBandStatics.Contains(s.value);
                    bool glow = m != null && m.shader != null && m.shader.name.EndsWith("Glow");
                    if (inBand && glow)
                    {
                        // (a static glow: in its band's glow step)
                        Layout l = LayoutOf(s.value);
                        slot = (l.glowOrder, l.glowQueue);
                    }
                    if (m != null)
                    {
                        // (in a band's see-through step a static part writes
                        // depth, as the band's own see-through objects do,
                        // so the band's glow drawn after it is hidden behind
                        // it; elsewhere, as always, it doesn't. A part's
                        // surface shader can't switch its depth writing:
                        // its twin with a depth pass is swapped in.)
                        if (!glow && m.HasProperty("_ZWrite")) m.SetFloat("_ZWrite", inBand ? 1f : 0f);
                        Shader part = VirtueCore.Models.Cutaway.PartShader, depth = VirtueCore.Models.Cutaway.PartDepthShader;
                        if (depth != null)
                        {
                            if (inBand && m.shader == part) m.shader = depth;
                            else if (!inBand && m.shader == depth) m.shader = part;
                        }
                        m.renderQueue = slot.queue;
                    }
                    s.renderer.sortingOrder = slot.order;

                    // Its outline right after it (each static value has two
                    // sorting orders, LayoutRegion), so the part's own faces
                    // don't cover it; in a band's see-through step, with the
                    // band's glow.
                    if (inBand) { Layout l = LayoutOf(s.value); PlaceOutline(s.renderer, l.glowQueue, l.glowOrder); }
                    else PlaceOutline(s.renderer, slot.queue, slot.order + 1);
                }
            if (wireLines.Count > 0 && staticSlots.TryGetValue(WireValue, out var wireSlot))
            {
                Material wireMaterial = SharedMaterials.ModelLine(wireSlot.queue);
                foreach (LineRenderer lr in wireLines)
                {
                    lr.sharedMaterial = wireMaterial;
                    lr.sortingOrder = wireSlot.order;
                }
            }
        }

        // ---- The edges a file asks for ----
        // A static shape's edges drawn because its file says so ("wireframe"
        // 1, Components.wire) are on the list at the value the shapes file
        // gives its edge curves: below any value a file uses, so they are
        // drawn after every other shape, over those in front of them too.
        // (Edges shown by the lines switch stay with their parts: PlaceOutline.)
        public const float WireValue = -1000000f;
        private static readonly System.Collections.Generic.HashSet<LineRenderer> wireLines = new System.Collections.Generic.HashSet<LineRenderer>();

        public static void Wires(System.Collections.Generic.List<GameObject> lines)
        {
            if (lines == null) return;
            int before = wireLines.Count;
            foreach (GameObject l in lines)
                if (l != null && l.TryGetComponent(out LineRenderer lr)) wireLines.Add(lr);
            if (wireLines.Count != before) Relayout();
        }

        // Where an animated object's outline draws: after the object (in its
        // band, with the band's glow; in the default band, after its
        // see-through objects), so the object's own faces don't cover it.
        public static (int queue, int order) OutlineSlot(Renderer body)
        {
            Material m = body != null ? body.sharedMaterial : null;
            foreach (Banded b in banded)
                if (body != null && (b.renderer == body || (m != null && b.material == m)) && layouts.TryGetValue(b.value, out Layout l))
                    return (l.glowQueue, l.glowOrder);
            return (RenderOrder.EventQueue, RenderOrder.EventOpaqueSortingOrder + 1);
        }

        // A static part's outline lines: the model-line LineRenderers on the
        // part's own children (its root: the nearest "Detector" object up).
        private static void PlaceOutline(Renderer partRenderer, int queue, int order)
        {
            Transform root = partRenderer.transform;
            while (root.parent != null && !root.CompareTag("Detector")) root = root.parent;
            Shader line = VirtueCore.Models.Cutaway.LineShader;
            foreach (Transform child in root)
            {
                LineRenderer lr = child.GetComponent<LineRenderer>();
                if (lr == null || lr.sharedMaterial == null || lr.sharedMaterial.shader != line) continue;
                if (wireLines.Contains(lr)) continue;   // (a file's edges: drawn last, Relayout)
                lr.sharedMaterial = SharedMaterials.ModelLine(queue);
                lr.sortingOrder = order;
            }
        }

        // Draw order values whose static parts share an animated band's steps.
        private static readonly System.Collections.Generic.HashSet<float> inBandStatics = new System.Collections.Generic.HashSet<float>();

        // One side of the default band, values in drawing order.
        private static void LayoutRegion(System.Collections.Generic.List<float> desc, System.Collections.Generic.HashSet<float> statics, bool behind)
        {
            // steps: 0 an animated band (5 sorting orders), 1 a static run's
            // start (reset, occluders: 2), 2 a static value (2: its parts,
            // then their outlines, PlaceOutline)
            var steps = new System.Collections.Generic.List<(int kind, float v)>();
            bool needReset = !behind;   // (in front: after the default band's depth)
            foreach (float v in desc)
            {
                if (bandValues.Contains(v)) { steps.Add((0, v)); needReset = true; continue; }
                if (needReset) { steps.Add((1, v)); needReset = false; }
                steps.Add((2, v));
            }
            int n = 0;
            foreach (var s in steps) n += s.kind == 0 ? 5 : 2;
            int order = behind ? Mathf.Max(short.MinValue + 1, -n) : 28001;
            int maxOrder = behind ? -1 : 28998;
            int nextQueue = behind ? RenderOrder.DetectorTransparentQueue + 1 : RenderOrder.EventQueue + 1;
            int maxQueue = behind ? RenderOrder.EventDepthResetQueue - 5 : 3995;
            int staticQueue = behind ? RenderOrder.DetectorTransparentQueue : RenderOrder.EventQueue + 1;
            int Next() { int o = Mathf.Min(order, maxOrder); order++; return o; }
            foreach (var (kind, v) in steps)
            {
                if (kind == 2) { staticSlots[v] = (Next(), staticQueue); Next(); continue; }
                int q = Mathf.Min(nextQueue, maxQueue);
                nextQueue += 5;
                var l = new Layout
                {
                    resetQueue = q, occluderQueue = q + 1, opaqueQueue = q + 2, seeQueue = q + 3, glowQueue = q + 4,
                    resetOrder = Next(), occluderOrder = Next()
                };
                if (kind == 0) { l.opaqueOrder = Next(); l.seeOrder = Next(); l.glowOrder = Next(); }
                else { l.opaqueOrder = l.seeOrder = l.glowOrder = l.occluderOrder; staticQueue = q + 2; }
                layouts[v] = l;
                if (kind == 0)
                {
                    staticQueue = q + 4;
                    // (a static object with the band's own value: in its
                    // see-through step, writing depth like the band's own
                    // see-through objects; a static glow in its glow step)
                    if (statics.Contains(v)) { staticSlots[v] = (l.seeOrder, l.seeQueue); inBandStatics.Add(v); }
                }
            }
        }

        private static void Apply(Banded b)
        {
            Layout l = LayoutOf(b.value);
            if (b.material != null)
            {
                b.material.renderQueue = b.opaque ? l.opaqueQueue : b.glow ? l.glowQueue : l.seeQueue;
                if (!b.glow && b.material.HasProperty("_ZWrite")) b.material.SetFloat("_ZWrite", 1f);
            }
            if (b.renderer != null) b.renderer.sortingOrder = b.opaque ? l.opaqueOrder : b.glow ? l.glowOrder : l.seeOrder;
        }

        private static void EnsureBandReset(float v)
        {
            if (bandResets.ContainsKey(v) || depthReset == null) return;
            GameObject go = MakeResetQuad("Event Depth Reset (band " + v + ")");
            bandResets[v] = go;
            ApplyReset(v, go);
        }

        private static void ApplyReset(float v, GameObject go)
        {
            if (go == null) return;
            var r = go.GetComponent<MeshRenderer>();
            // (a key an earlier layout used and this one doesn't: off)
            r.enabled = layouts.TryGetValue(v, out Layout l);
            r.sharedMaterial.renderQueue = l.resetQueue;
            r.sortingOrder = l.resetOrder;
        }

        // Step 2's quad: made once, kept across scene loads, drawn by every
        // camera that renders the Default layer.
        private static void EnsureDepthReset()
        {
            if (depthResetObject != null || depthReset == null) return;
            depthResetObject = MakeResetQuad("Event Depth Reset");
            var renderer = depthResetObject.GetComponent<MeshRenderer>();
            renderer.sharedMaterial.renderQueue = RenderOrder.EventDepthResetQueue;
            renderer.sortingOrder = RenderOrder.EventDepthResetSortingOrder;
            renderer.enabled = !modelsHideEvents;
        }

        private static GameObject MakeResetQuad(string name)
        {
            var mesh = new Mesh
            {
                name = "Event Depth Reset",
                vertices = new[]
                {
                    new Vector3(-1f, -1f, 0f), new Vector3(1f, -1f, 0f),
                    new Vector3(-1f, 1f, 0f), new Vector3(1f, 1f, 0f)
                },
                triangles = new[] { 0, 2, 1, 1, 2, 3 },
                // The shader ignores where the quad is; huge bounds keep it
                // from ever being culled.
                bounds = new Bounds(Vector3.zero, Vector3.one * 1e8f)
            };

            var go = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer));
            Object.DontDestroyOnLoad(go);
            go.layer = 0;
            go.GetComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = new Material(depthReset)
            {
                name = name,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            renderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            return go;
        }
    }
}
