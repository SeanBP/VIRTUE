using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace VirtueCore.Shared
{
    // Pictures for image objects (a scene file's "type": "image", and an
    // image file opened on its own from the File window).
    //
    // Decoded with StbImageSharp (TriLib's copy, in every edition): plain C#,
    // so a picture is decoded on the thread that translates its scene file,
    // under the loading bar; the texture is then made from the decoded pixels
    // on the main thread when the object is built. One texture per file (and
    // version of it) however many objects show it; textures go when the
    // objects that use them are gone (Sweep, before AssetCleanup's unload),
    // so reloading a world or an edited picture leaves nothing behind.
    public static class ImageFiles
    {
        // What StbImageSharp reads: PNG, JPEG, BMP, TGA, GIF (its first
        // frame), PSD (the flattened picture) and Radiance HDR (made 8-bit).
        public static readonly string[] Extensions = { ".png", ".jpg", ".jpeg", ".bmp", ".tga", ".gif", ".psd", ".hdr" };
        public const string ExtensionList = ".png, .jpg, .jpeg, .bmp, .tga, .gif, .psd, .hdr";

        public static bool IsImagePath(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string e = Path.GetExtension(path);
            foreach (string x in Extensions) if (string.Equals(e, x, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // An image file opened on its own: a world of that one picture, 1 m
        // wide, its height from its proportions (its file found beside it).
        public static string WorldFor(string path)
        {
            string name = Path.GetFileName(path);
            string title = Path.GetFileNameWithoutExtension(path);
            return "{\"header\": {\"version\": \"4.0.0\", \"title\": " + Quote(title) + "},\n" +
                   " \"library\": {\"defaults\": [{\"units\": {\"length\": \"m\"}}]},\n" +
                   " \"objects\": [{\"type\": \"image\", \"file\": " + Quote(name) + ", \"size\": 1}]}";
        }

        private static string Quote(string s)
        {
            var sb = new System.Text.StringBuilder("\"");
            foreach (char ch in s)
            {
                if (ch == '"' || ch == '\\') sb.Append('\\').Append(ch);
                else if (ch < ' ') sb.Append("\\u").Append(((int)ch).ToString("x4"));
                else sb.Append(ch);
            }
            return sb.Append('"').ToString();
        }

        // A decoded picture: rows bottom to top (as a texture's), RGBA.
        public sealed class Picture
        {
            public int width, height;
            public byte[] rgba;          // null once its texture is made
            public bool seeThrough;      // any pixel not fully opaque
            internal long decodedAt;     // (Stopwatch ticks)
            internal Texture2D texture;
            internal readonly List<UnityEngine.Object> users = new List<UnityEngine.Object>();   // (renderers, HUD images: EventHud)
        }

        private static readonly object gate = new object();
        private static readonly Dictionary<string, Picture> pictures = new Dictionary<string, Picture>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> stamps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Largest side a picture may have (Unity's texture limit).
        private const int MaxSide = 16384;

        // The picture in a file (full path), decoded once per version of the
        // file; any thread. FormatException if it can't be read.
        public static Picture Load(string full)
        {
            string stamp = Stamp(full);
            lock (gate)
                if (pictures.TryGetValue(full, out Picture had) && stamps.TryGetValue(full, out string s) && s == stamp) return had;

            byte[] bytes;
            try { bytes = MemoryFiles.ReadAllBytes(full); }
            catch (Exception e) { throw new FormatException("image \"" + Path.GetFileName(full) + "\": can't be read (" + e.Message + ")"); }
            StbImageSharp.ImageResult r;
            try { r = StbImageSharp.ImageResult.FromMemory(bytes, StbImageSharp.ColorComponents.RedGreenBlueAlpha); }
            catch (Exception e) { throw new FormatException("image \"" + Path.GetFileName(full) + "\": isn't a picture VIRTUE can read (" + e.Message + ")"); }
            if (r == null || r.Data == null || r.Width <= 0 || r.Height <= 0)
                throw new FormatException("image \"" + Path.GetFileName(full) + "\": isn't a picture VIRTUE can read");
            if (r.Width > MaxSide || r.Height > MaxSide)
                throw new FormatException("image \"" + Path.GetFileName(full) + "\": is " + r.Width + " x " + r.Height + " pixels; at most " + MaxSide + " a side");

            // (top row first from the decoder: turned over for the texture)
            int row = r.Width * 4;
            byte[] flipped = new byte[r.Data.Length];
            for (int y = 0; y < r.Height; y++)
                Buffer.BlockCopy(r.Data, (r.Height - 1 - y) * row, flipped, y * row, row);
            bool alpha = false;
            if (r.SourceComp == StbImageSharp.ColorComponents.GreyAlpha || r.SourceComp == StbImageSharp.ColorComponents.RedGreenBlueAlpha)
                for (int i = 3; i < flipped.Length; i += 4) if (flipped[i] < 255) { alpha = true; break; }
            var p = new Picture { width = r.Width, height = r.Height, rgba = flipped, seeThrough = alpha, decodedAt = System.Diagnostics.Stopwatch.GetTimestamp() };
            lock (gate)
            {
                // (an older version's texture stays with the objects still
                // showing it, until Sweep finds them gone)
                if (pictures.TryGetValue(full, out Picture old) && old.texture != null) retired.Add(old);
                pictures[full] = p;
                stamps[full] = stamp;
            }
            return p;
        }

        private static readonly List<Picture> retired = new List<Picture>();

        // A file's version: its size and time on disk (the app's own files
        // and files in memory don't change while the app runs).
        private static string Stamp(string full)
        {
            try
            {
                var info = new FileInfo(full);
                if (info.Exists) return info.Length + "/" + info.LastWriteTimeUtc.Ticks;
            }
            catch (Exception) { }
            return "-";
        }

        // The texture for a picture, made on first use (main thread); user:
        // the renderer (or HUD image) showing it, so the texture is kept while it is.
        public static Texture2D Texture(string full, UnityEngine.Object user, out Picture picture)
        {
            picture = Load(full);
            lock (gate)
            {
                if (picture.texture == null)
                {
                    var tex = new Texture2D(picture.width, picture.height, TextureFormat.RGBA32, true)
                    {
                        name = Path.GetFileName(full),
                        wrapMode = TextureWrapMode.Clamp,
                        filterMode = FilterMode.Trilinear,
                        anisoLevel = 4
                    };
                    tex.SetPixelData(picture.rgba, 0);
                    tex.Apply(true, true);   // (mipmaps; no copy kept in memory)
                    picture.texture = tex;
                    picture.rgba = null;
                }
                if (user != null) picture.users.Add(user);
                return picture.texture;
            }
        }

        // Textures no living object shows any more destroyed, and pictures
        // decoded but never used dropped (AssetCleanup, a frame after a world
        // or event was replaced). A picture decoded in the last minute and
        // not yet built is kept: its world may still be loading.
        private const double PendingSeconds = 60.0;
        public static void Sweep()
        {
            lock (gate)
            {
                var gone = new List<string>();
                foreach (var kv in pictures)
                    if (Unused(kv.Value)) gone.Add(kv.Key);
                foreach (string k in gone) { Free(pictures[k]); pictures.Remove(k); stamps.Remove(k); }
                int freed = gone.Count;
                retired.RemoveAll(p => { if (!Unused(p)) return false; Free(p); freed++; return true; });
#if VIRTUE_DEV
                if (freed > 0 || pictures.Count > 0)
                    Debug.Log("[ImageFiles] swept: " + freed + " freed, " + pictures.Count + " kept, " + retired.Count + " older versions shown");
#endif
            }
        }

        private static bool Unused(Picture p)
        {
            p.users.RemoveAll(r => r == null);
            if (p.users.Count > 0) return false;
            if (p.texture != null) return true;
            double age = (System.Diagnostics.Stopwatch.GetTimestamp() - p.decodedAt) / (double)System.Diagnostics.Stopwatch.Frequency;
            return age > PendingSeconds;
        }

        private static void Free(Picture p)
        {
            if (p.texture != null) UnityEngine.Object.Destroy(p.texture);
            p.texture = null;
            p.rgba = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            lock (gate)
            {
                pictures.Clear();
                stamps.Clear();
                retired.Clear();
                imageShader = null;
            }
        }

        // ---- The look: Hidden/VIRTUE/Image (unlit, both sides, tinted) ----

        private static Shader imageShader;

        public static Shader Shader
        {
            get
            {
                if (imageShader == null) imageShader = Resources.Load<Shader>("VirtueShaders/Image");
                return imageShader != null ? imageShader : UnityEngine.Shader.Find("Sprites/Default");
            }
        }

        public static bool IsImageShader(Shader s) => s != null && s == Shader;

        // An image object's material: its picture, tinted by rgba; cut away
        // (static objects) or not (animated ones).
        public static Material Material(string full, Renderer user, float[] rgba, bool cut, out Picture picture)
        {
            Texture2D tex = Texture(full, user, out picture);
            var m = new Material(Shader) { name = "Image " + tex.name, mainTexture = tex };
            m.color = rgba != null && rgba.Length >= 4 ? new Color(rgba[0], rgba[1], rgba[2], rgba[3]) : Color.white;
            if (m.HasProperty("_Cut")) m.SetFloat("_Cut", cut ? 1f : 0f);
            return m;
        }
    }
}
