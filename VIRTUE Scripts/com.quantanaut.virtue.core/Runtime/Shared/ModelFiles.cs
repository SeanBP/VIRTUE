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
    // Every loaded model is lit by the scene's lights (Light): on the
    // "Accept Light" layer, the only one those lights reach, with VIRTUE's
    // own lit material in place of each of TriLib's, from its base color,
    // its texture and the mesh's vertex colors. The scene's ambient light is
    // a full white, which leaves a lit material flat; these take a little
    // of their own instead, so a model of one color shows its shape.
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
            lit = fade = null;
        }

        // Loads path for a model object: when it arrives, it goes under holder
        // (in holder's frame, as TriLib placed it), lit and tinted (Light),
        // and done(root) is called. If holder is gone by then (the world was
        // closed or reloaded), the model is thrown away.
        public static void LoadInto(GameObject holder, string path, Color tint, Action<GameObject> done)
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
                    Light(root, tint, path);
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

        private static Shader lit, fade;
        private static readonly int ColorId = Shader.PropertyToID("_Color");
        private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly int VertexColorId = Shader.PropertyToID("_VertexColor");

        // Puts root and everything under it on the "Accept Light" layer, with
        // VIRTUE's lit materials (Hidden/VIRTUE/ModelLit; ModelLitFade for a
        // see-through one) made from TriLib's: their base color times tint,
        // their texture, and the mesh's vertex colors if it has them. An STL
        // file (path) has no colors: light gray.
        public static void Light(GameObject root, Color tint, string path = null)
        {
            if (string.Equals(Path.GetExtension(path ?? ""), ".stl", StringComparison.OrdinalIgnoreCase))
                tint *= new Color(0.8f, 0.8f, 0.8f, 1f);
            if (root == null) return;
            int layer = LayerMask.NameToLayer("Accept Light");
            if (layer >= 0)
                foreach (Transform t in root.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = layer;

            if (lit == null) lit = Resources.Load<Shader>("VirtueShaders/ModelLit");
            if (fade == null) fade = Resources.Load<Shader>("VirtueShaders/ModelLitFade");
            if (lit == null || fade == null) return;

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
                        made[(source, colors)] = m = Lit(source, colors, tint);
                    materials[i] = m;
                }
                r.sharedMaterials = materials;
            }
        }

        private static Material Lit(Material source, bool vertexColors, Color tint)
        {
            Color c = source.HasProperty(ColorId) ? source.GetColor(ColorId) : Color.white;
            c *= tint;
            Texture texture = source.HasProperty(MainTexId) ? source.GetTexture(MainTexId) : null;
            // (TriLib's see-through materials are in the transparent queue)
            bool seeThrough = source.renderQueue >= 2500 || c.a < 1f;
            var m = new Material(seeThrough ? fade : lit) { name = source.name + " (VIRTUE lit)", color = c };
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
