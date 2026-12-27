using System;
using System.Collections.Generic;
using UnityEngine;

namespace VirtueCore.Events
{
    // Name tags on event objects: any event object given a "name" (the same
    // field model components use) gets its name written beside it, with a
    // line to it, as model components' names are drawn. The tag
    // follows the object, shows only while the object shows, and fades with
    // it when its colour's alpha is a formula of t.
    //
    // A tag keeps the same size on screen however near or far the object is,
    // and always faces the camera. All name tags are shown or hidden together
    // (NameTagLabel.Shown).

    // One tag: the text, placed over a point each frame its object shows.
    public sealed class NameTagLabel
    {
        private readonly GameObject go;
        private readonly TextMesh text;
        private readonly NameTagFace face;
        private float lastAlpha = -1f;
        private static Font font;

        // The one switch for all name tags, the model's and the events'
        // (the settings menu's button; Mobile and VR: the model menu's),
        // remembered between launches. Off by default, as a large model has
        // thousands of tags; the model's own switch from before carries over.
        private const string ShownKey = "nameTags", OldModelKey = "model.nameTags";
        private static bool? shown;
        public static bool Shown
        {
            get
            {
                shown ??= VirtueCore.Shared.SavedSettings.GetBool(ShownKey,
                    VirtueCore.Shared.SavedSettings.GetBool(OldModelKey, false));
                return shown.Value;
            }
            set { shown = value; VirtueCore.Shared.SavedSettings.SetBool(ShownKey, value); }
        }

        // Tours never show name tags: from a tour's loading until it ends,
        // none is made (model or event) or shown, whatever Shown says. Set by
        // the core tour loaders (LoadTourFile / RestoreTourReturnState); the
        // model and events are rebuilt after a tour, so the user's tags come
        // back with them.
        public static bool InTour { get; set; }

        // Whether name tags show (and so are worth making) right now.
        public static bool Visible => Shown && !InTour;

        public NameTagLabel(string name)
        {
            go = new GameObject("Event Name Tag");
            text = go.AddComponent<TextMesh>();
            font ??= Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (font != null)
            {
                text.font = font;
                var r = go.GetComponent<MeshRenderer>();
                r.sharedMaterial = OnTop();
                // after every event object (whose sorting orders Unity weighs
                // before queues), still before the menus held in the hand
                r.sortingOrder = VirtueCore.Shared.RenderOrder.HandHeldSortingOrder - 1;
            }
            text.text = name;
            text.fontSize = 48;
            text.characterSize = 0.1f;
            text.anchor = TextAnchor.LowerCenter;
            text.alignment = TextAlignment.Center;
            face = go.AddComponent<NameTagFace>();
            face.bottom = NameTagBubble.Add(text, true);
            box = go.GetComponentInChildren<NameTagBox>(true);
            face.leader = MakeLeader();
            go.SetActive(false);
        }

        private readonly NameTagBox box;

        // The line from the tag to its object, as model name tags have; on
        // top like the text, and as wide on screen however far away.
        private LineRenderer MakeLeader()
        {
            var lineGo = new GameObject("Event Name Tag Line");
            var lr = lineGo.AddComponent<LineRenderer>();
            lr.useWorldSpace = true;
            lr.positionCount = 2;
            lr.numCapVertices = 0;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.sharedMaterial = LeaderMaterial();
            lr.sortingOrder = VirtueCore.Shared.RenderOrder.HandHeldSortingOrder - 1;
            lineGo.SetActive(false);
            return lr;
        }

        private static Material leaderMaterial;

        private static Material LeaderMaterial()
        {
            if (leaderMaterial != null) return leaderMaterial;
            var shader = Resources.Load<Shader>("VirtueShaders/NameTag");
            if (shader == null || !shader.isSupported)
                return leaderMaterial = VirtueCore.Shared.SharedMaterials.Line(4000);
            // (no texture: the shader's white, so the vertex colour alone)
            return leaderMaterial = new Material(shader) { name = "Name Tag Line (on top)", renderQueue = 4000 };
        }

        // The font's atlas drawn over everything (VirtueShaders/NameTag): a
        // tag on a part deep inside a molecule, or behind a cloud of glowing
        // gas, still reads. Drawn after the see-through objects.
        private static Material onTop;

        private static Material OnTop()
        {
            if (onTop != null) return onTop;
            var shader = Resources.Load<Shader>("VirtueShaders/NameTag");
            if (shader == null || !shader.isSupported) return onTop = font.material;
            onTop = new Material(shader) { name = "Name Tag (on top)", renderQueue = 4000 };
            onTop.mainTexture = font.material.mainTexture;
            // (a dynamic font's atlas can be remade, larger, as glyphs are added)
            Font.textureRebuilt += f =>
            {
                if (f == font && onTop != null) onTop.mainTexture = font.material.mainTexture;
            };
            return onTop;
        }

        // Shows the tag over `anchor` (render space), clear of an object
        // `radius` across from its middle; alpha 0..1.
        public void Show(Vector3 anchor, float radius, float alpha)
        {
            if (go == null) return;
            if (!Visible)
            {
                Hide();
                return;
            }
            face.anchor = anchor;
            face.radius = radius;
            alpha = Mathf.Clamp01(alpha);
            if (alpha != lastAlpha)
            {
                text.color = new Color(1f, 1f, 1f, alpha);
                if (face.leader != null) face.leader.startColor = face.leader.endColor = text.color;
                if (box != null) box.SetAlpha(alpha);
                lastAlpha = alpha;
            }
            if (!go.activeSelf) go.SetActive(true);
            if (face.leader != null && !face.leader.gameObject.activeSelf) face.leader.gameObject.SetActive(true);
            face.Place();
        }

        public void Hide()
        {
            if (go != null && go.activeSelf) go.SetActive(false);
            if (face != null && face.leader != null && face.leader.gameObject.activeSelf)
                face.leader.gameObject.SetActive(false);
        }

        public void Destroy()
        {
            if (face != null && face.leader != null) UnityEngine.Object.Destroy(face.leader.gameObject);
            if (go != null) UnityEngine.Object.Destroy(go);
        }

        // How far a colour's alpha formula climbs over [start, end]: a tag's
        // alpha is the object's alpha over this, so the tag is fully clear
        // while the object is at its brightest and fades as it fades.
        public static float PeakAlpha(Func<double, double>[] colorAt, float[] rgba, double start, double end)
        {
            Func<double, double> f = colorAt != null && colorAt.Length > 3 ? colorAt[3] : null;
            if (f == null) return 1f;
            if (double.IsInfinity(start) || double.IsNaN(start)) start = 0;
            if (double.IsInfinity(end) || double.IsNaN(end) || end < start) end = start;
            double peak = 0;
            const int Samples = 128;
            for (int i = 0; i <= Samples; i++)
            {
                double v = f(start + (end - start) * i / Samples);
                if (v > peak) peak = v;
            }
            return peak > 1e-4 ? (float)Math.Min(peak, 1.0) : 1f;
        }

        public static float AlphaOf(Func<double, double>[] colorAt, double t, float peak)
        {
            Func<double, double> f = colorAt != null && colorAt.Length > 3 ? colorAt[3] : null;
            if (f == null) return 1f;
            double v = f(t);
            return !(v > 0.0) ? 0f : Mathf.Clamp01((float)(v / peak));
        }
    }

    // Turns a tag to the camera, keeps it the same size on screen, and sets
    // it up and to the right of its object, with a line down to the object's
    // edge (as model name tags are drawn).
    public sealed class NameTagFace : MonoBehaviour
    {
        // Height of the text as a fraction of its distance from the camera
        // (about 2% of the screen's height at a 60 degree field of view).
        private const float Height = 0.024f;
        // The tag's offset from the object's edge, and the line's width, in
        // text heights.
        private const float Offset = 1.2f, LineWidth = 0.06f;

        public Vector3 anchor;
        public float radius;
        public LineRenderer leader;
        public Vector3 bottom;   // the bubble's bottom middle, in the text's own units (NameTagBubble.Add)
        private float localHeight = -1f;   // the text's height at scale 1, measured once
        private TextMesh text;
        private Renderer textRenderer;

        public void Place()
        {
            Camera cam = Camera.main;
            if (cam == null) return;
            Transform c = cam.transform;
            if (textRenderer == null)
            {
                textRenderer = GetComponent<Renderer>();
                text = GetComponent<TextMesh>();
            }
            if (localHeight <= 0f && textRenderer != null)
            {
                Vector3 keep = transform.localScale;
                transform.localScale = Vector3.one;
                transform.rotation = Quaternion.identity;
                float h = textRenderer.bounds.size.y;
                if (h > 1e-6f) localHeight = h;
                transform.localScale = keep;
            }
            float distance = Mathf.Max(Vector3.Distance(c.position, anchor), cam.nearClipPlane * 2f);
            float height = distance * Height;
            float s = localHeight > 0f ? height / localHeight : height;
            transform.localScale = new Vector3(s, s, s);
            transform.rotation = c.rotation;
            // Diagonally out from the object's edge: the line runs from the
            // edge (toward the tag) to the bottom of the bubble.
            Vector3 dir = (c.up + c.right).normalized;
            Vector3 edge = anchor + dir * radius;
            Vector3 end = edge + dir * (Offset * height);
            transform.position = end - transform.rotation * (bottom * s);
            if (leader != null)
            {
                leader.SetPosition(0, edge);
                leader.SetPosition(1, end);
                leader.startWidth = leader.endWidth = LineWidth * height;
            }
        }

        private void LateUpdate() => Place();
    }

    // On a hit, block, hexahedron, cluster, jet, line or a track's first
    // segment given a "name": shows its tag while its renderer shows (as
    // EventPlayback reveals and hides it). A track's tag rides on its newest
    // shown segment's end; a line's is over its middle; anything else's over
    // the top of its bounds.
    public sealed class EventNameTag : MonoBehaviour
    {
        private string label;
        private NameTagLabel tag;
        private Renderer target;
        private LineRenderer line;
        private Renderer[] segments;   // a track's, in drawing order
        private int newest = -1;
        private ColorFormula colorAt;
        private float start, end, peak = 1f;

        public static void Add(GameObject go, EventObject o, float[] rgba, float start, float end)
        {
            if (go == null || o == null || string.IsNullOrEmpty(o.name)) return;
            var t = go.AddComponent<EventNameTag>();
            t.label = o.name;
            t.Timing(o, rgba, start, end);
        }

        // segments: the track's own segments (its first carries the tag).
        public static void AddTrack(List<GameObject> segments, int first, Tracks track, float start, float end)
        {
            if (track == null || string.IsNullOrEmpty(track.name) || segments == null || first >= segments.Count) return;
            var t = segments[first].AddComponent<EventNameTag>();
            t.label = track.name;
            t.segments = new Renderer[segments.Count - first];
            for (int k = first; k < segments.Count; k++)
                t.segments[k - first] = segments[k] != null ? segments[k].GetComponent<Renderer>() : null;
            t.Timing(track, track.color_rgba, start, end);
        }

        private void Timing(EventObject o, float[] rgba, float start, float end)
        {
            this.start = start;
            this.end = float.IsNaN(end) ? float.PositiveInfinity : end;
            if (o.colorAt != null)
            {
                colorAt = ColorFormula.For(o, rgba);
                peak = NameTagLabel.PeakAlpha(o.colorAt, rgba, start, float.IsInfinity(this.end) ? start : this.end);
            }
        }

        private void LateUpdate()
        {
            if (target == null && segments == null)
            {
                target = GetComponent<Renderer>();
                line = target as LineRenderer;
            }

            Vector3 anchor;
            float radius;
            if (segments != null)
            {
                // The newest segment showing (they show in order and hide all
                // at once, so look from the last one found).
                if (newest >= segments.Length || newest >= 0 && (segments[newest] == null || !segments[newest].enabled)) newest = -1;
                int k = newest < 0 ? 0 : newest;
                while (k < segments.Length && segments[k] != null && segments[k].enabled) k++;
                newest = k - 1;
                if (newest < 0) { Hide(); return; }
                var lr = segments[newest] as LineRenderer;
                if (lr == null) { Hide(); return; }
                anchor = Point(lr, 1);
                radius = lr.startWidth;
            }
            else if (target != null && target.enabled && gameObject.activeInHierarchy)
            {
                if (line != null)
                {
                    anchor = 0.5f * (Point(line, 0) + Point(line, 1));
                    radius = line.startWidth;
                }
                else
                {
                    Bounds b = target.bounds;
                    anchor = b.center;
                    radius = b.extents.y;
                }
            }
            else
            {
                Hide();
                return;
            }

            float alpha = 1f;
            if (colorAt != null)
            {
                float t = Mathf.Clamp(EventClock.Now, start, end);
                alpha = Mathf.Clamp01(colorAt.At(t).a / peak);
            }
            tag ??= new NameTagLabel(label);
            tag.Show(anchor, radius, alpha);
        }

        private static Vector3 Point(LineRenderer lr, int i)
        {
            Vector3 p = lr.GetPosition(i);
            return lr.useWorldSpace ? p : lr.transform.TransformPoint(p);
        }

        private void Hide() => tag?.Hide();

        private void OnDisable() => Hide();

        private void OnDestroy() => tag?.Destroy();
    }

    // The bubble behind a name tag's text: a dark rounded box with a thin
    // light border, sized to the text (model and event tags alike).
    public static class NameTagBubble
    {
        private static readonly Color Fill = new Color(0.05f, 0.07f, 0.10f, 0.80f);
        private static readonly Color Edge = new Color(0.86f, 0.89f, 0.93f, 0.95f);
        // Padding, border and corner, in the text's line heights.
        private const float PadX = 0.32f, PadY = 0.14f, BorderWidth = 0.06f, Corner = 0.30f;
        private static Font font;

        // The bubble's height, in the text's own units, from the last Add.
        public static float LastHeight { get; private set; }

        // A model tag's text: the built-in font, white, centred, its bottom
        // middle at the object's origin.
        public static TextMesh Text(GameObject go, string name)
        {
            TextMesh text = go.AddComponent<TextMesh>();
            font ??= Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (font != null)
            {
                text.font = font;
                go.GetComponent<MeshRenderer>().sharedMaterial = font.material;
            }
            text.text = name;
            text.fontSize = 48;
            text.characterSize = 0.1f;
            text.anchor = TextAnchor.LowerCenter;
            text.alignment = TextAlignment.Center;
            return text;
        }

        // Puts a bubble behind `text` (a new TextMesh, not yet moved) and
        // returns the bubble's bottom middle in the text's own units: where
        // the tag's line meets it. onTop: drawn over everything, as event
        // tags are; else hidden behind solid parts, as its text is.
        public static Vector3 Add(TextMesh text, bool onTop)
        {
            Transform t = text.transform;
            Renderer textRenderer = t.GetComponent<Renderer>();
            Vector3 keepPosition = t.position, keepScale = t.localScale;
            Quaternion keepRotation = t.rotation;
            t.position = Vector3.zero;
            t.rotation = Quaternion.identity;
            t.localScale = Vector3.one;
            Bounds b = textRenderer != null ? textRenderer.bounds : new Bounds();
            t.position = keepPosition;
            t.rotation = keepRotation;
            t.localScale = keepScale;
            float line = b.size.y > 1e-6f ? b.size.y : 1f;
            if (b.size.x <= 1e-6f) b = new Bounds(new Vector3(0f, 0.5f * line, 0f), new Vector3(line, line, 0f));

            float bw = BorderWidth * line;
            float x0 = b.min.x - PadX * line, x1 = b.max.x + PadX * line;
            float y0 = b.min.y - PadY * line, y1 = b.max.y + PadY * line;
            float r = Mathf.Min(Corner * line, 0.5f * (y1 - y0), 0.5f * (x1 - x0));

            var go = new GameObject("Name Tag Bubble");
            go.transform.SetParent(t, false);
            var box = go.AddComponent<NameTagBox>();
            box.Build(x0, y0, x1, y1, r, bw, Fill, Edge);
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = BubbleMaterial(onTop);
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            if (textRenderer != null) renderer.sortingOrder = textRenderer.sortingOrder;

            LastHeight = (y1 - y0) + 2f * bw;
            return new Vector3(b.center.x, y0 - bw, 0f);
        }

        // Drawn just before the text (same sorting order, one queue earlier).
        private static Material onTopMaterial, inSceneMaterial;

        private static Material BubbleMaterial(bool onTop)
        {
            Material m = onTop ? onTopMaterial : inSceneMaterial;
            if (m != null) return m;
            var shader = Resources.Load<Shader>("VirtueShaders/NameTag");
            if (shader == null || !shader.isSupported)
                m = VirtueCore.Shared.SharedMaterials.Line(onTop ? 3999 : 2999);
            else
            {
                m = new Material(shader) { name = onTop ? "Name Tag Bubble (on top)" : "Name Tag Bubble", renderQueue = onTop ? 3999 : 2999 };
                m.SetFloat("_ZTest", onTop ? (float)UnityEngine.Rendering.CompareFunction.Always
                                           : (float)UnityEngine.Rendering.CompareFunction.LessEqual);
            }
            if (onTop) onTopMaterial = m; else inSceneMaterial = m;
            return m;
        }
    }

    // A bubble's mesh: the filled box and its border ring, coloured per
    // vertex, so a fading tag fades it by alpha alone.
    public sealed class NameTagBox : MonoBehaviour
    {
        private Mesh mesh;
        private Color[] baseColors, colors;
        private float alpha = 1f;

        public void Build(float x0, float y0, float x1, float y1, float r, float bw, Color fill, Color edge)
        {
            // The rounded outline, counter-clockwise from the bottom right
            // corner, then the same pushed out by the border's width.
            var inner = new List<Vector3>();
            var outer = new List<Vector3>();
            Vector2[] centres = { new Vector2(x1 - r, y0 + r), new Vector2(x1 - r, y1 - r), new Vector2(x0 + r, y1 - r), new Vector2(x0 + r, y0 + r) };
            const int Steps = 6;
            for (int k = 0; k < 4; k++)
                for (int i = 0; i <= Steps; i++)
                {
                    float a = (k * 90f - 90f + 90f * i / Steps) * Mathf.Deg2Rad;
                    var d = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
                    Vector2 p = centres[k] + d * r, q = centres[k] + d * (r + bw);
                    inner.Add(new Vector3(p.x, p.y, 0f));
                    outer.Add(new Vector3(q.x, q.y, 0f));
                }
            int n = inner.Count;
            var vertices = new List<Vector3>(2 * n + 1) { new Vector3(0.5f * (x0 + x1), 0.5f * (y0 + y1), 0f) };
            vertices.AddRange(inner);      // fill: 1 .. n
            vertices.AddRange(inner);      // border: n+1 .. 2n (inner), 2n+1 .. 3n (outer)
            vertices.AddRange(outer);
            baseColors = new Color[vertices.Count];
            for (int i = 0; i <= n; i++) baseColors[i] = fill;
            for (int i = n + 1; i < baseColors.Length; i++) baseColors[i] = edge;
            var triangles = new List<int>(9 * n);
            for (int i = 0; i < n; i++)
            {
                int a = 1 + i, b = 1 + (i + 1) % n;
                triangles.Add(0); triangles.Add(a); triangles.Add(b);
                int ia = n + 1 + i, ib = n + 1 + (i + 1) % n, oa = ia + n, ob = ib + n;
                triangles.Add(ia); triangles.Add(oa); triangles.Add(ob);
                triangles.Add(ia); triangles.Add(ob); triangles.Add(ib);
            }
            mesh = new Mesh { name = "Name Tag Bubble" };
            mesh.SetVertices(vertices);
            colors = (Color[])baseColors.Clone();
            mesh.colors = colors;
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
        }

        public void SetAlpha(float a)
        {
            if (mesh == null || Mathf.Approximately(a, alpha)) return;
            alpha = a;
            for (int i = 0; i < colors.Length; i++)
            {
                Color c = baseColors[i];
                c.a *= a;
                colors[i] = c;
            }
            mesh.colors = colors;
        }

        private void OnDestroy()
        {
            if (mesh != null) Destroy(mesh);
        }
    }

    // A model object's tag (ModelGeometry.CreateNameTag), on its text: while
    // tags show, it keeps the tag at its place by the object (in the
    // object's own space, so it follows the explode slider) and facing the
    // camera, and its line from the bubble's bottom to the object. The tag
    // isn't a child of the object, so an object's own stretch never skews
    // it; it hides while its object is hidden, and goes with it.
    public sealed class ModelNameTag : MonoBehaviour
    {
        private Transform part, pivot;
        private LineRenderer line;
        private Vector3 at, end;
        private float width, size;
        private Renderer partRenderer;
        private Renderer[] own;
        private bool shown = true;

        public void Set(Transform part, Transform pivot, LineRenderer line, Vector3 at, Vector3 end, float width)
        {
            this.part = part;
            this.pivot = pivot;
            this.line = line;
            this.at = at;
            this.end = end;
            this.width = width;
            size = pivot.lossyScale.x;
            partRenderer = part.GetComponent<Renderer>();
            own = GetComponentsInChildren<Renderer>(true);
            var owner = part.GetComponent<ModelNameTagOwner>();
            if (owner == null) owner = part.gameObject.AddComponent<ModelNameTagOwner>();
            owner.Add(pivot.gameObject);
        }

        private void LateUpdate()
        {
            if (part == null)
            {
                if (pivot != null) Destroy(pivot.gameObject);
                return;
            }
            bool on = part.gameObject.activeInHierarchy && (partRenderer == null || partRenderer.enabled);
            if (on != shown)
            {
                shown = on;
                foreach (Renderer r in own) if (r != null) r.enabled = on;
                if (line != null) line.enabled = on;
            }
            if (!on) return;
            Vector3 a = part.TransformPoint(at);
            pivot.position = a;
            Camera cam = Camera.main;
            if (cam != null) pivot.rotation = cam.transform.rotation;
            if (line != null)
            {
                line.SetPosition(0, a);
                line.SetPosition(1, part.TransformPoint(end));
                float w = size > 0f ? width * pivot.lossyScale.x / size : width;
                line.startWidth = line.endWidth = w;
            }
        }
    }

    // On a model object with tags: takes them away with it.
    public sealed class ModelNameTagOwner : MonoBehaviour
    {
        private readonly List<GameObject> pivots = new List<GameObject>();

        public void Add(GameObject pivot) => pivots.Add(pivot);

        private void OnDestroy()
        {
            foreach (GameObject p in pivots) if (p != null) Destroy(p);
        }
    }
}
