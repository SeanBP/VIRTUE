using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace VirtueCore.Shared
{
    // 3D model files: opened on their own from the File window, and placed
    // in a world by "model" objects (a scene file's "type": "model").
    //
    // TriLib 2 reads them, and only the editions have it, so the edition's
    // ComponentMaker hands its loader in (Loader). TriLib loads on its own
    // threads; a model object's model arrives some frames after its world is
    // built (LoadInto), and Pending counts the loads still going, which the
    // world's loading bar waits for.
    //
    // Every loaded model gets VIRTUE's own material in place of each of
    // TriLib's, from its base color, its texture and the mesh's vertex
    // colors (Light). One lit by the scene's lights (a model file opened by
    // itself; a model object with "accept_light": true) goes on the
    // "Accept Light" layer, the only one those lights reach. The scene's
    // ambient light is a full white, which leaves a lit material flat; these
    // take a little of their own instead, so a model of one color shows its
    // shape. Unlit (a model object's default): all their own light.
    public static class ModelFiles
    {
        // What TriLib reads (its TriLibReaders.Extensions, less .zip).
        public static readonly string[] Extensions = { ".fbx", ".obj", ".gltf", ".glb", ".stl", ".ply", ".3mf", ".dae" };
        public const string ExtensionList = ".fbx, .obj, .gltf, .glb, .stl, .ply, .3mf, .dae";

        public static bool IsModelPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string e = Path.GetExtension(path);
            foreach (string x in Extensions) if (string.Equals(e, x, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // The edition's loader: the file, whether units the file records are
        // used (false: its numbers as they are), then ready(root) with the
        // model whole and inactive, or failed(message). One of the two is
        // called, once, on the main thread.
        public delegate void LoadModel(string path, bool fileUnits, Action<GameObject> ready, Action<string> failed);
        public static LoadModel Loader;
        // Where a model object's load error is shown (the model side's message line).
        public static Action<string> Failed;

        // Model objects' loads still going.
        public static int Pending { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Loader = null;
            Failed = null;
            Pending = 0;
            litShader = fadeShader = null;
        }

        // Loads path for a model object: when it arrives, it goes under holder
        // (in holder's frame, as TriLib placed it), tinted and lit by the
        // scene's lights or not (Light; lit: its "accept_light"), and
        // done(root) is called. If holder is gone by then (the world was
        // closed or reloaded), the model is thrown away.
        public static void LoadInto(GameObject holder, string path, Color tint, bool lit, Action<GameObject> done)
        {
            if (Loader == null) { Report(path, "3D models can't be loaded in this edition"); return; }
            Pending++;
            bool finished = false;
            void Finish() { if (!finished) { finished = true; Pending = Math.Max(0, Pending - 1); } }
            try
            {
                Loader(path, false, root =>
                {
                    if (finished) return;
                    Finish();
                    if (root == null) return;
                    if (holder == null)
                    {
                        UnityEngine.Object.Destroy(root);
                        return;
                    }
                    root.transform.SetParent(holder.transform, false);
                    Orient(root, path);
                    Light(root, tint, path, lit);
                    root.SetActive(true);
                    done?.Invoke(root);
                }, message =>
                {
                    if (finished) return;
                    Finish();
                    if (holder != null) Report(path, message);
                });
            }
            catch (Exception e)
            {
                Finish();
                Report(path, e.Message);
            }
        }

        private static void Report(string path, string message)
        {
            string text = "3D model \"" + Path.GetFileName(path) + "\" couldn't be loaded: " + message;
            Debug.LogWarning(text);
            Failed?.Invoke(text);
        }

        // TriLib reads each format with its usual axes: y up for OBJ, PLY and
        // glTF/GLB, as the file says for FBX and DAE, and z up for 3MF and
        // STL (their z made the world's y, their y toward -z). An STL comes
        // turned half around the vertical from that; turned back here, so
        // STL and 3MF agree. Every other format is left as TriLib reads it.
        public static void Orient(GameObject root, string path)
        {
            if (root == null || !string.Equals(Path.GetExtension(path ?? ""), ".stl", StringComparison.OrdinalIgnoreCase)) return;
            var half = new Quaternion(0f, 1f, 0f, 0f);
            root.transform.localRotation = half * root.transform.localRotation;
            root.transform.localPosition = half * root.transform.localPosition;
        }

        // ---- The look ----

        private static Shader litShader, fadeShader;
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly int VertexColorId = Shader.PropertyToID("_VertexColor");

        // Puts root and everything under it on the "Accept Light" layer, with
        // VIRTUE's lit materials (Hidden/VIRTUE/ModelLit; ModelLitFade for a
        // see-through one) made from TriLib's: their base color times tint,
        // their texture, and the mesh's vertex colors if it has them. An STL
        // file (path) has no colors: light gray. Not lit (a model object
        // without "accept_light"): the same materials, all their own light
        // and none of the scene's -- each face its color evenly -- and off
        // the "Accept Light" layer.
        public static void Light(GameObject root, Color tint, string path = null, bool lit = true)
        {
            if (string.Equals(Path.GetExtension(path ?? ""), ".stl", StringComparison.OrdinalIgnoreCase))
                tint *= new Color(0.8f, 0.8f, 0.8f, 1f);
            if (root == null) return;
            int layer = LayerMask.NameToLayer("Accept Light");
            if (layer >= 0 && lit)
                foreach (Transform t in root.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = layer;

            if (litShader == null) litShader = Resources.Load<Shader>("VirtueShaders/ModelLit");
            if (fadeShader == null) fadeShader = Resources.Load<Shader>("VirtueShaders/ModelLitFade");
            if (litShader == null || fadeShader == null) return;

            var made = new Dictionary<(Material, bool), Material>();
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
            {
                Mesh mesh = r is SkinnedMeshRenderer skinned ? skinned.sharedMesh
                          : r.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null;
                if (mesh == null) continue;
                bool colors = mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.Color);
                Material[] materials = r.sharedMaterials;
                for (int i = 0; i < materials.Length; i++)
                {
                    Material source = materials[i];
                    if (source == null) continue;
                    if (!made.TryGetValue((source, colors), out Material m))
                        made[(source, colors)] = m = Lit(source, colors, tint, lit);
                    materials[i] = m;
                }
                r.sharedMaterials = materials;
            }
        }

        private static readonly int AmbientId = Shader.PropertyToID("_Ambient");
        private static readonly int DirectId = Shader.PropertyToID("_Direct");

        private static Material Lit(Material source, bool vertexColors, Color tint, bool lit)
        {
            Color c = source.HasProperty(ColorId) ? source.GetColor(ColorId) : Color.white;
            c *= tint;
            Texture texture = source.HasProperty(MainTexId) ? source.GetTexture(MainTexId) : null;
            // (TriLib's see-through materials are in the transparent queue)
            bool seeThrough = source.renderQueue >= 2500 || c.a < 1f;
            var m = new Material(seeThrough ? fadeShader : litShader) { name = source.name + (lit ? " (VIRTUE lit)" : " (VIRTUE unlit)"), color = c };
            if (!lit)
            {
                m.SetFloat(AmbientId, 1f);
                m.SetFloat(DirectId, 0f);
            }
            if (texture != null)
            {
                m.SetTexture(MainTexId, texture);
                m.SetTextureScale(MainTexId, source.GetTextureScale(MainTexId));
                m.SetTextureOffset(MainTexId, source.GetTextureOffset(MainTexId));
            }
            m.SetFloat(VertexColorId, vertexColors ? 1f : 0f);
            m.renderQueue = seeThrough ? Math.Max(source.renderQueue, 3000) : Math.Min(source.renderQueue, 2450);
            return m;
        }

        // The box around everything under holder, in holder's frame (null:
        // nothing drawn).
        public static Bounds? LocalBounds(GameObject holder)
        {
            if (holder == null) return null;
            Bounds? box = null;
            Matrix4x4 toHolder = holder.transform.worldToLocalMatrix;
            foreach (Renderer r in holder.GetComponentsInChildren<Renderer>(true))
            {
                Mesh mesh = r is SkinnedMeshRenderer skinned ? skinned.sharedMesh
                          : r.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null;
                if (mesh == null || r is LineRenderer) continue;
                Bounds b = mesh.bounds;
                Matrix4x4 m = toHolder * r.transform.localToWorldMatrix;
                for (int k = 0; k < 8; k++)
                {
                    Vector3 corner = b.center + Vector3.Scale(b.extents, new Vector3((k & 1) == 0 ? -1 : 1, (k & 2) == 0 ? -1 : 1, (k & 4) == 0 ? -1 : 1));
                    Vector3 p = m.MultiplyPoint3x4(corner);
                    if (box == null) box = new Bounds(p, Vector3.zero);
                    else { Bounds e = box.Value; e.Encapsulate(p); box = e; }
                }
            }
            return box;
        }
    }
}
