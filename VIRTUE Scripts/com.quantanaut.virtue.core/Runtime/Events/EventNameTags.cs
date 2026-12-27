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
            face.leader = MakeLeader();
            go.SetActive(false);
        }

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
            // edge (toward the tag) to just under the text's middle.
            Vector3 dir = (c.up + c.right).normalized;
            Vector3 edge = anchor + dir * radius;
            Vector3 end = edge + dir * (Offset * height);
            transform.position = end + c.up * (0.15f * height);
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
}
