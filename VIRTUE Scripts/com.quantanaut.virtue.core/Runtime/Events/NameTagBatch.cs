using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace VirtueCore.Events
{
    // All name tags of one kind drawn together: event tags (over everything)
    // and model tags (hidden behind solid parts). A tag is a slot: its
    // bubble, text and line are built once into a mesh of PerChunk slots,
    // and each frame only where it is (its point, its line's end, its alpha)
    // goes to a small float texture that the shader reads
    // (VirtueShaders/NameTagBatch). The shader turns every tag to the camera
    // and keeps it the same size on screen, so a tag that doesn't move costs
    // nothing per frame, and thousands of tags are a few draws instead of
    // three objects each.
    [DefaultExecutionOrder(32000)]   // (after everything that places tags this frame)
    public sealed class NameTagBatch : MonoBehaviour
    {
        // Text height as a fraction of its distance from the camera (about 2%
        // of the screen's height at a 60 degree field of view), and the
        // line's width in text heights.
        public const float Height = 0.024f;
        public const float LineWidth = 0.06f;

        private const int PerChunk = 256;            // slots per mesh, and per texture row
        private const int RowTexels = 2 * PerChunk;  // two texels a slot
        private const int FontSize = 48;

        private static NameTagBatch onTopBatch, inSceneBatch;

        // The batch for event tags (onTop) or model tags.
        public static NameTagBatch Get(bool onTop)
        {
            NameTagBatch b = onTop ? onTopBatch : inSceneBatch;
            if (b != null) return b;
            var go = new GameObject(onTop ? "Name Tags (events)" : "Name Tags (models)");
            b = go.AddComponent<NameTagBatch>();
            b.Init(onTop);
            if (onTop) onTopBatch = b; else inSceneBatch = b;
            return b;
        }

        private sealed class Chunk
        {
            public GameObject go;
            public MeshFilter filter;
            public Mesh mesh;
            public bool dirty;
        }

        private bool onTop;
        private string[] names = new string[0];
        private float[] shiftOf = new float[0];      // each slot's bubble height (its step up and right)
        private Vector4[] data = new Vector4[0];
        private readonly Stack<int> free = new Stack<int>();
        private int used;                            // slots ever handed out (the highest + 1)
        private readonly List<Chunk> chunks = new List<Chunk>();
        private Texture2D tex;
        private bool dataDirty, anyDirty;
        private Material lineMat, bubbleMat, textMat;

        // ---- slots ----

        // A new tag showing `name`, hidden until Set.
        public int Add(string name)
        {
            int slot = free.Count > 0 ? free.Pop() : used++;
            Grow(slot + 1);
            names[slot] = name ?? "";
            shiftOf[slot] = NameTagLayout.BubbleHeight(names[slot]);
            data[2 * slot] = Vector4.zero;
            data[2 * slot + 1] = Vector4.zero;
            dataDirty = true;
            Dirty(slot);
            return slot;
        }

        // Where the tag is now (world): `at` its bubble's bottom middle (or,
        // with `stepped`, the point it sits up and to the right of), `end`
        // its line's end on its object; alpha 0..1.
        public void Set(int slot, Vector3 at, Vector3 end, bool stepped, float alpha)
        {
            if (slot < 0 || slot >= used) return;
            data[2 * slot] = new Vector4(at.x, at.y, at.z, alpha);
            data[2 * slot + 1] = new Vector4(end.x, end.y, end.z, stepped ? shiftOf[slot] : 0f);
            dataDirty = true;
        }

        public void Hide(int slot)
        {
            if (slot < 0 || slot >= used || data[2 * slot].w == 0f) return;
            data[2 * slot].w = 0f;
            dataDirty = true;
        }

        public void Remove(int slot)
        {
            if (slot < 0 || slot >= used || names[slot] == null) return;
            names[slot] = null;
            data[2 * slot].w = 0f;
            dataDirty = true;
            free.Push(slot);
            Dirty(slot);
        }

        private void Dirty(int slot)
        {
            chunks[slot / PerChunk].dirty = true;
            anyDirty = true;
        }

        // Room for `n` slots: their arrays, meshes and texture rows.
        private void Grow(int n)
        {
            int rows = (n + PerChunk - 1) / PerChunk;
            if (rows <= chunks.Count) return;
            int keep = chunks.Count;
            System.Array.Resize(ref names, rows * PerChunk);
            System.Array.Resize(ref shiftOf, rows * PerChunk);
            System.Array.Resize(ref data, rows * RowTexels);
            for (int r = keep; r < rows; r++)
            {
                var c = new Chunk { go = new GameObject("Name Tags " + r) };
                c.go.transform.SetParent(transform, false);
                c.filter = c.go.AddComponent<MeshFilter>();
                var mr = c.go.AddComponent<MeshRenderer>();
                mr.sharedMaterials = new[] { lineMat, bubbleMat, textMat };
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;
                mr.lightProbeUsage = LightProbeUsage.Off;
                mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
                mr.allowOcclusionWhenDynamic = false;
                if (onTop) mr.sortingOrder = VirtueCore.Shared.RenderOrder.HandHeldSortingOrder - 1;
                chunks.Add(c);
            }
            if (tex != null) Destroy(tex);
            tex = new Texture2D(RowTexels, rows, TextureFormat.RGBAFloat, false, true)
            {
                name = "Name Tag Data",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            lineMat.SetTexture(TagDataId, tex);
            bubbleMat.SetTexture(TagDataId, tex);
            textMat.SetTexture(TagDataId, tex);
            dataDirty = true;
        }

        // ---- drawing ----

        private static readonly int TagDataId = Shader.PropertyToID("_TagData");

        private void Init(bool onTop)
        {
            this.onTop = onTop;
            DontDestroyOnLoad(gameObject);
            var shader = Resources.Load<Shader>("VirtueShaders/NameTagBatch");
            // (every line before every bubble, and the text last, so no line
            // crosses a tag, its own or another's)
            lineMat = new Material(shader) { name = onTop ? "Name Tag Lines (on top)" : "Name Tag Lines", renderQueue = onTop ? 3998 : 2998 };
            bubbleMat = new Material(shader) { name = onTop ? "Name Tag Bubbles (on top)" : "Name Tag Bubbles", renderQueue = onTop ? 3999 : 2999 };
            textMat = new Material(shader) { name = onTop ? "Name Tag Text (on top)" : "Name Tag Text", renderQueue = onTop ? 4000 : 3000 };
            float zTest = onTop ? (float)CompareFunction.Always : (float)CompareFunction.LessEqual;
            foreach (Material m in new[] { lineMat, bubbleMat, textMat })
            {
                m.SetFloat("_ZTest", zTest);
                m.SetFloat("_TagHeight", Height);
                m.SetFloat("_TagLineWidth", LineWidth);
                m.SetFloat("_TagLineH", NameTagLayout.LineHeight);
            }
            textMat.mainTexture = lineMat.mainTexture = NameTagLayout.FontTexture;
            NameTagLayout.Rebuilt += OnFontRebuilt;
        }

        private void OnFontRebuilt()
        {
            if (textMat != null) textMat.mainTexture = NameTagLayout.FontTexture;
            if (lineMat != null) lineMat.mainTexture = NameTagLayout.FontTexture;
            foreach (Chunk c in chunks) c.dirty = true;
            anyDirty = true;
        }

        private void LateUpdate()
        {
            if (anyDirty)
            {
                anyDirty = false;
                // (every new glyph into the font's atlas first: adding some
                // can remake the atlas, which moves the glyphs already laid out)
                var chars = new HashSet<char>();
                for (int k = 0; k < chunks.Count; k++)
                    if (chunks[k].dirty) CharsOf(k, chars);
                if (NameTagLayout.Request(chars))
                {
                    chars.Clear();
                    for (int k = 0; k < chunks.Count; k++) { chunks[k].dirty = true; CharsOf(k, chars); }
                    NameTagLayout.Request(chars);
                }
                for (int k = 0; k < chunks.Count; k++)
                    if (chunks[k].dirty) Rebuild(k);
                anyDirty = false;   // (the atlas's own event marks everything again)
            }
            if (dataDirty && tex != null)
            {
                tex.SetPixelData(data, 0);
                tex.Apply(false, false);
                dataDirty = false;
            }
        }

        private void CharsOf(int k, HashSet<char> chars)
        {
            int end = Mathf.Min((k + 1) * PerChunk, used);
            for (int s = k * PerChunk; s < end; s++)
                if (names[s] != null) foreach (char ch in names[s]) chars.Add(ch);
        }

        private readonly List<Vector3> pos = new List<Vector3>();
        private readonly List<Vector2> uv = new List<Vector2>();
        private readonly List<Vector2> slotUv = new List<Vector2>();
        private readonly List<Color32> col = new List<Color32>();
        private readonly List<int> lineTris = new List<int>(), bubbleTris = new List<int>(), textTris = new List<int>();

        private void Rebuild(int k)
        {
            Chunk c = chunks[k];
            c.dirty = false;
            pos.Clear(); uv.Clear(); slotUv.Clear(); col.Clear(); lineTris.Clear(); bubbleTris.Clear(); textTris.Clear();
            int end = Mathf.Min((k + 1) * PerChunk, used);
            for (int s = k * PerChunk; s < end; s++)
            {
                if (names[s] == null) continue;
                NameTagLayout.Shape shape = NameTagLayout.Of(names[s]);
                var su = new Vector2(s - k * PerChunk, k);
                // the bubble
                int b0 = pos.Count;
                for (int i = 0; i < shape.bubble.Length; i++)
                {
                    pos.Add(shape.bubble[i]); uv.Add(NoTexture); slotUv.Add(su); col.Add(shape.bubbleColors[i]);
                }
                foreach (int t in shape.bubbleTris) bubbleTris.Add(b0 + t);
                // the text
                for (int g = 0; g + 3 < shape.glyphs.Length; g += 4)
                {
                    int g0 = pos.Count;
                    for (int i = 0; i < 4; i++)
                    {
                        pos.Add(shape.glyphs[g + i]); uv.Add(shape.glyphUv[g + i]); slotUv.Add(su); col.Add(White);
                    }
                    textTris.Add(g0); textTris.Add(g0 + 1); textTris.Add(g0 + 2);
                    textTris.Add(g0); textTris.Add(g0 + 2); textTris.Add(g0 + 3);
                }
                // the line (x: from the object 0 to the tag 1; y: its side)
                int l0 = pos.Count;
                pos.Add(new Vector3(0f, -1f, 1f)); pos.Add(new Vector3(0f, 1f, 1f));
                pos.Add(new Vector3(1f, 1f, 1f)); pos.Add(new Vector3(1f, -1f, 1f));
                for (int i = 0; i < 4; i++) { uv.Add(NoTexture); slotUv.Add(su); col.Add(White); }
                lineTris.Add(l0); lineTris.Add(l0 + 1); lineTris.Add(l0 + 2);
                lineTris.Add(l0); lineTris.Add(l0 + 2); lineTris.Add(l0 + 3);
            }
            if (c.mesh != null) Destroy(c.mesh);
            c.mesh = null;
            if (pos.Count > 0)
            {
                var m = new Mesh { name = "Name Tags" };
                if (pos.Count > 65000) m.indexFormat = IndexFormat.UInt32;
                m.SetVertices(pos);
                m.SetUVs(0, uv);
                m.SetUVs(1, slotUv);
                m.SetColors(col);
                m.subMeshCount = 3;
                m.SetTriangles(lineTris, 0, false);
                m.SetTriangles(bubbleTris, 1, false);
                m.SetTriangles(textTris, 2, false);
                // (placed by the shader: never culled)
                m.bounds = new Bounds(Vector3.zero, Vector3.one * 1e9f);
                m.UploadMeshData(true);
                c.mesh = m;
            }
            c.filter.sharedMesh = c.mesh;
        }

        private static readonly Vector2 NoTexture = new Vector2(-1f, -1f);
        private static readonly Color32 White = new Color32(255, 255, 255, 255);

        private void OnDestroy()
        {
            NameTagLayout.Rebuilt -= OnFontRebuilt;
            foreach (Chunk c in chunks) if (c.mesh != null) Destroy(c.mesh);
            if (tex != null) Destroy(tex);
            if (lineMat != null) Destroy(lineMat);
            if (bubbleMat != null) Destroy(bubbleMat);
            if (textMat != null) Destroy(textMat);
            if (onTopBatch == this) onTopBatch = null;
            if (inSceneBatch == this) inSceneBatch = null;
        }
    }

    // A tag's shape in the text's own units (font pixels), its origin the
    // bubble's bottom middle: a dark rounded box with a thin light border,
    // and the text in it, centred, white.
    public static class NameTagLayout
    {
        private static readonly Color32 Fill = new Color(0.05f, 0.07f, 0.10f, 0.80f);
        private static readonly Color32 Edge = new Color(0.86f, 0.89f, 0.93f, 0.95f);
        // Padding, border and corner, in line heights.
        private const float PadX = 0.32f, PadY = 0.14f, BorderWidth = 0.06f, Corner = 0.30f;
        private const int FontSize = 48;
        private const int Steps = 4;   // (segments in each rounded corner)

        public sealed class Shape
        {
            public Vector3[] bubble;
            public Color32[] bubbleColors;
            public int[] bubbleTris;
            public Vector3[] glyphs;    // four corners each
            public Vector2[] glyphUv;
        }

        private static Font font;
        private static float top = 1f, bottom;   // a line's extent above and below its baseline
        private static readonly Dictionary<string, Shape> shapes = new Dictionary<string, Shape>();
        private static bool hooked;

        // Raised when the font's atlas is remade (every laid-out glyph moved).
        public static event System.Action Rebuilt;

        private static Font F
        {
            get
            {
                if (font != null) return font;
                font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                if (font == null) return null;
                if (!hooked)
                {
                    hooked = true;
                    Font.textureRebuilt += f =>
                    {
                        if (f != font) return;
                        shapes.Clear();
                        rebuiltFlag = true;
                        Rebuilt?.Invoke();
                    };
                }
                const string Probe = "AgjyÅ|";
                font.RequestCharactersInTexture(Probe, FontSize);
                float hi = float.MinValue, lo = float.MaxValue;
                foreach (char ch in Probe)
                    if (font.GetCharacterInfo(ch, out CharacterInfo ci, FontSize))
                    {
                        hi = Mathf.Max(hi, ci.maxY);
                        lo = Mathf.Min(lo, ci.minY);
                    }
                if (hi > lo) { top = hi; bottom = lo; }
                else { top = 0.8f * FontSize; bottom = -0.2f * FontSize; }
                return font;
            }
        }

        private static bool rebuiltFlag;

        public static Texture FontTexture => F != null ? F.material.mainTexture : null;

        // One line's height, in the text's own units.
        public static float LineHeight { get { _ = F; return top - bottom; } }

        // Puts `chars` into the font's atlas; whether that remade the atlas.
        public static bool Request(HashSet<char> chars)
        {
            if (F == null || chars.Count == 0) return false;
            var sb = new System.Text.StringBuilder(chars.Count);
            foreach (char ch in chars) sb.Append(ch);
            rebuiltFlag = false;
            font.RequestCharactersInTexture(sb.ToString(), FontSize);
            bool r = rebuiltFlag;
            rebuiltFlag = false;
            return r;
        }

        private static int LineCount(string name)
        {
            int n = 1;
            foreach (char ch in name) if (ch == '\n') n++;
            return n;
        }

        // The bubble's height for `name` (its step up and right from the
        // corner it sits by), in the text's own units.
        public static float BubbleHeight(string name)
        {
            float line = LineHeight;
            return LineCount(name) * line + 2f * PadY * line + 2f * BorderWidth * line;
        }

        // The shape for `name` (its glyphs already in the atlas: Request).
        public static Shape Of(string name)
        {
            if (shapes.TryGetValue(name, out Shape s)) return s;
            s = Make(name);
            shapes[name] = s;
            return s;
        }

        private static Shape Make(string name)
        {
            float line = LineHeight;
            string[] lines = name.Split('\n');
            var glyphs = new List<Vector3>();
            var guv = new List<Vector2>();
            float xMin = float.MaxValue, xMax = float.MinValue;
            Font f = F;
            for (int k = 0; k < lines.Length; k++)
            {
                // (the last line at the bottom; each line centred)
                float baseY = -bottom + (lines.Length - 1 - k) * line;
                int first = glyphs.Count;
                float x = 0f;
                if (f != null)
                    foreach (char ch in lines[k])
                    {
                        if (!f.GetCharacterInfo(ch, out CharacterInfo ci, FontSize)) continue;
                        if (ci.maxX > ci.minX && ci.maxY > ci.minY)
                        {
                            glyphs.Add(new Vector3(x + ci.minX, baseY + ci.minY, 0f)); guv.Add(ci.uvBottomLeft);
                            glyphs.Add(new Vector3(x + ci.minX, baseY + ci.maxY, 0f)); guv.Add(ci.uvTopLeft);
                            glyphs.Add(new Vector3(x + ci.maxX, baseY + ci.maxY, 0f)); guv.Add(ci.uvTopRight);
                            glyphs.Add(new Vector3(x + ci.maxX, baseY + ci.minY, 0f)); guv.Add(ci.uvBottomRight);
                        }
                        x += ci.advance;
                    }
                float half = 0.5f * x;
                for (int i = first; i < glyphs.Count; i++)
                {
                    Vector3 p = glyphs[i];
                    p.x -= half;
                    glyphs[i] = p;
                    xMin = Mathf.Min(xMin, p.x);
                    xMax = Mathf.Max(xMax, p.x);
                }
            }
            if (!(xMax > xMin)) { xMin = -0.5f * line; xMax = 0.5f * line; }
            float yTop = lines.Length * line;

            float bw = BorderWidth * line;
            float x0 = xMin - PadX * line, x1 = xMax + PadX * line;
            float y0 = -PadY * line, y1 = yTop + PadY * line;
            float r = Mathf.Min(Corner * line, 0.5f * (y1 - y0), 0.5f * (x1 - x0));
            // (everything from the bubble's bottom middle)
            var origin = new Vector3(0.5f * (x0 + x1), y0 - bw, 0f);
            for (int i = 0; i < glyphs.Count; i++) glyphs[i] -= origin;

            // The rounded outline, counter-clockwise from the bottom right
            // corner, then the same pushed out by the border's width.
            var inner = new List<Vector3>();
            var outer = new List<Vector3>();
            Vector2[] centres = { new Vector2(x1 - r, y0 + r), new Vector2(x1 - r, y1 - r), new Vector2(x0 + r, y1 - r), new Vector2(x0 + r, y0 + r) };
            for (int k = 0; k < 4; k++)
                for (int i = 0; i <= Steps; i++)
                {
                    float a = (k * 90f - 90f + 90f * i / Steps) * Mathf.Deg2Rad;
                    var d = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
                    Vector2 p = centres[k] + d * r, q = centres[k] + d * (r + bw);
                    inner.Add(new Vector3(p.x, p.y, 0f) - origin);
                    outer.Add(new Vector3(q.x, q.y, 0f) - origin);
                }
            int n = inner.Count;
            var vertices = new List<Vector3>(3 * n + 1) { new Vector3(0.5f * (x0 + x1), 0.5f * (y0 + y1), 0f) - origin };
            vertices.AddRange(inner);      // fill: 1 .. n
            vertices.AddRange(inner);      // border: n+1 .. 2n (inner), 2n+1 .. 3n (outer)
            vertices.AddRange(outer);
            var colors = new Color32[vertices.Count];
            for (int i = 0; i <= n; i++) colors[i] = Fill;
            for (int i = n + 1; i < colors.Length; i++) colors[i] = Edge;
            var tris = new List<int>(9 * n);
            for (int i = 0; i < n; i++)
            {
                int a = 1 + i, b = 1 + (i + 1) % n;
                tris.Add(0); tris.Add(a); tris.Add(b);
                int ia = n + 1 + i, ib = n + 1 + (i + 1) % n, oa = ia + n, ob = ib + n;
                tris.Add(ia); tris.Add(oa); tris.Add(ob);
                tris.Add(ia); tris.Add(ob); tris.Add(ib);
            }
            return new Shape
            {
                bubble = vertices.ToArray(), bubbleColors = colors, bubbleTris = tris.ToArray(),
                glyphs = glyphs.ToArray(), glyphUv = guv.ToArray()
            };
        }
    }
}
