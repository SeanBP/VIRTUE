using System.Collections.Generic;
using UnityEngine;

namespace VirtueCore.Shared
{
    // Materials shared by many renderers, instead of one copy each.
    //
    // Outline lines and track segments used to get their own material
    // apiece (a `new Material(...)` per object, or reading
    // LineRenderer.material, which silently makes a copy). With whole
    // collider rings that meant tens of thousands of identical materials:
    // memory, build time, and a separate draw call for every line, since
    // Unity can only batch renderers that share a material. A LineRenderer
    // takes its color from its own startColor/endColor (vertex colors, which
    // Sprites/Default uses), so all lines can share one material per render
    // queue and still be colored and faded one by one.
    //
    // Nothing may change a shared material through one of its renderers --
    // that would change every renderer using it.
    public static class SharedMaterials
    {
        private static readonly Dictionary<int, Material> lineMaterials = new Dictionary<int, Material>();

        // The Sprites/Default material for lines in `renderQueue` (-1 = the
        // shader's own queue, the same as the per-line materials had).
        public static Material Line(int renderQueue = -1)
        {
            // A destroyed material compares equal to null, so this also
            // recreates one lost to e.g. a scene unload.
            if (!lineMaterials.TryGetValue(renderQueue, out Material material) || material == null)
            {
                material = new Material(Shader.Find("Sprites/Default"))
                {
                    name = "Shared Line Material (" + renderQueue + ")",
                    renderQueue = renderQueue,
                    // Kept through Resources.UnloadUnusedAssets (AssetCleanup),
                    // which would otherwise free it whenever no line happens
                    // to be using it.
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                lineMaterials[renderQueue] = material;
            }
            return material;
        }

        // The same for a model's lines and outlines, with the model shader
        // that the cutaway cuts (Hidden/VIRTUE/ModelLine; Models.Cutaway).
        private static readonly Dictionary<int, Material> modelLineMaterials = new Dictionary<int, Material>();

        public static Material ModelLine(int renderQueue = -1)
        {
            if (!modelLineMaterials.TryGetValue(renderQueue, out Material material) || material == null)
            {
                material = new Material(VirtueCore.Models.Cutaway.LineShader)
                {
                    name = "Shared Model Line Material (" + renderQueue + ")",
                    renderQueue = renderQueue,
                    hideFlags = HideFlags.DontUnloadUnusedAsset
                };
                modelLineMaterials[renderQueue] = material;
            }
            return material;
        }
    }
}
