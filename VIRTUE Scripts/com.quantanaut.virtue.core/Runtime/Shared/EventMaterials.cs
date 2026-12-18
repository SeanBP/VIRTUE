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

            foreach (Renderer source in root.GetComponentsInChildren<Renderer>(true))
            {
                if (source.name == "Event Occluder" || source.transform.Find("Event Occluder") != null) continue;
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

                var go = new GameObject("Event Occluder", typeof(MeshFilter), typeof(MeshRenderer));
                go.layer = source.gameObject.layer;
                go.transform.SetParent(source.transform, false);
                go.GetComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = go.GetComponent<MeshRenderer>();
                var materials = new Material[Mathf.Max(1, mesh.subMeshCount)];
                for (int i = 0; i < materials.Length; i++) materials[i] = occluderMaterial;
                renderer.sharedMaterials = materials;
                renderer.sortingOrder = RenderOrder.EventOccluderSortingOrder;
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

        // ---- Glow ("glow": true: soft light instead of a lit surface) ----
        private static Shader glowSolid, glowLine, glowSprite;
        private static Material glowLineMaterial;

        public static Shader GlowSolidShader => glowSolid != null ? glowSolid : glowSolid = Resources.Load<Shader>("VirtueShaders/GlowSolid");
        public static Shader GlowLineShader => glowLine != null ? glowLine : glowLine = Resources.Load<Shader>("VirtueShaders/GlowLine");
        public static Shader GlowSpriteShader => glowSprite != null ? glowSprite : glowSprite = Resources.Load<Shader>("VirtueShaders/EventGlow");

        // A glowing solid event object's material, in the given colour (see
        // Hidden/VIRTUE/GlowSolid); see-through, so it draws with them (step 4).
        public static Material GlowSolid(float[] rgba)
        {
            PrepareDepth();
            Shader shader = GlowSolidShader;
            if (shader == null) return Make(rgba);
            return new Material(shader)
            {
                name = "Event Glow",
                color = new Color(rgba[0], rgba[1], rgba[2], rgba[3]),
                renderQueue = RenderOrder.EventQueue
            };
        }

        // The shared material of glowing event tracks and lines (their colour
        // is the LineRenderer's).
        public static Material GlowLine()
        {
            PrepareDepth();
            if (glowLineMaterial == null)
            {
                Shader shader = GlowLineShader;
                if (shader == null) return Line(new Color(1f, 1f, 1f, 0.5f));
                glowLineMaterial = new Material(shader)
                {
                    name = "Event Glow Line",
                    renderQueue = RenderOrder.EventQueue,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
            }
            return glowLineMaterial;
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

        // Step 2's quad: made once, kept across scene loads, drawn by every
        // camera that renders the Default layer.
        private static void EnsureDepthReset()
        {
            if (depthResetObject != null || depthReset == null) return;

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

            depthResetObject = new GameObject("Event Depth Reset", typeof(MeshFilter), typeof(MeshRenderer));
            Object.DontDestroyOnLoad(depthResetObject);
            depthResetObject.layer = 0;
            depthResetObject.GetComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = depthResetObject.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = new Material(depthReset)
            {
                name = "Event Depth Reset",
                renderQueue = RenderOrder.EventDepthResetQueue,
                hideFlags = HideFlags.DontUnloadUnusedAsset
            };
            renderer.sortingOrder = RenderOrder.EventDepthResetSortingOrder;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            renderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            renderer.enabled = !modelsHideEvents;
        }
    }
}
