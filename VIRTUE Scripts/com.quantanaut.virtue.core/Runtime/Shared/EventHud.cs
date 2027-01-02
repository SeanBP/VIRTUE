using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

namespace VirtueCore.Shared
{
    // The event's HUD: texts and images drawn over the view, as a world
    // file's "hud" lists give them (SceneFormat.HudItems reads them into
    // plain items, "hud_json" on the event; EventLoaderBase hands the shown
    // event's here every frame).
    //
    // Placement holds across aspect ratios: an item's anchor is both a point
    // of the screen and the item's own point at it, its position an offset
    // from there in screen heights (+y up), its size in screen heights. A
    // name tag's anchor also aligns its text. An image's items sit in its
    // frame ([0, 0] bottom left, [1, 1] top right), each by its own anchor.
    // Numbers that are formulas of t follow the event's time (the shader
    // clock, _VirtueEventNow), worked out each frame.
    //
    // Kept clear: each item stays inside the screen's safe area (cutouts,
    // Screen.safeArea), and is moved by the least shift that clears VIRTUE's
    // fixed controls (Avoid: the nav buttons, the clock, a tour's text box).
    // Menus draw over the HUD. In VR the HUD is a panel at a fixed distance
    // in front of the viewer, 16:9, its height a comfortable 30 degrees.
    public sealed class EventHud : MonoBehaviour
    {
        private static EventHud instance;
        private static readonly int EventNowId = Shader.PropertyToID("_VirtueEventNow");

        // The font HUD texts use (the app's UI font; set by the loader).
        public static Font Font;
        private static Font madeFrom;
        private static TMP_FontAsset tmpFont;

        // A TextMeshPro font made from Font (TMP's default if it can't be).
        private static TMP_FontAsset TmpFont()
        {
            if (tmpFont != null && madeFrom == Font) return tmpFont;
            madeFrom = Font;
            tmpFont = null;
            if (Font != null)
            {
                try { tmpFont = TMP_FontAsset.CreateFontAsset(Font); }
                catch (Exception e) { Debug.LogWarning("[EventHud] font: " + e.Message); }
            }
            if (tmpFont == null) tmpFont = TMP_Settings.defaultFontAsset;
            return tmpFont;
        }

        // VIRTUE's own controls the HUD keeps clear of (while shown).
        private static readonly List<RectTransform> avoid = new List<RectTransform>();
        public static void Avoid(RectTransform r)
        {
            if (r != null && !avoid.Contains(r)) avoid.Add(r);
        }

        // Shows these items (SceneFormat's "hud_json"); null or "" for none.
        // hide: tags whose items are left out (a tour scene's "event":
        // {"hud": [tags]}).
        public static void Show(string json, IList<string> hide = null)
        {
            if (instance == null)
            {
                if (string.IsNullOrEmpty(json)) return;
                var go = new GameObject("Event HUD");
                instance = go.AddComponent<EventHud>();
            }
            instance.Set(json, hide);
        }

        // The user's HUD switch (each edition's Disable HUD, Mobile's corner
        // tap): off hides every item, which keep their places for when it
        // comes back on.
        private static bool userOff;
        public static bool UserOff
        {
            get => userOff;
            set
            {
                userOff = value;
                if (instance != null && instance.canvas != null) instance.canvas.enabled = !value;
            }
        }

        private static bool Hidden(Dictionary<string, object> d, IList<string> hide)
        {
            if (hide == null || hide.Count == 0) return false;
            if (!(d.TryGetValue("tags", out object tv) && tv is List<object> tags)) return false;
            foreach (object t in tags) if (t is string s && hide.Contains(s)) return true;
            return false;
        }

        // ---- items

        private sealed class Value
        {
            public double k;
            public Func<double, double> f;   // (a formula of t)
            public double At(double t) => f != null ? f(t) : k;
            public static Value Of(object v)
            {
                if (v is double d) return new Value { k = d };
                if (v is string s)
                {
                    try { return new Value { f = VirtueCore.Events.PathExpression.Compile(s, new Dictionary<string, double>()) }; }
                    catch (FormatException) { return new Value(); }
                }
                return null;
            }
        }

        private sealed class Item
        {
            public bool image;
            public Vector2 anchor;          // (0, 0.5 or 1 each way)
            public Value x, y, w, h, size, width;
            public Value[] color;
            public string text;
            public float aspect = 1f;       // (an image's picture, width over height)
            public RectTransform rect;
            public Graphic graphic;
            public TextMeshProUGUI label;
            public Image bubble;            // (a text's: the item's rect, its label inside)
            public Vector2 pad;             // (the bubble's padding each side, now)
            public TextFormula formula;     // (a text of t, filled in each frame)
            public readonly List<Item> items = new List<Item>();
        }

        private string shown;
        private Canvas canvas;
        private RectTransform root;
        private readonly List<Item> items = new List<Item>();
        private bool vr;

        private string shownHide = "";

        private void Set(string json, IList<string> hide)
        {
            if (json == "") json = null;
            string hideKey = hide == null || hide.Count == 0 ? "" : string.Join("\u0001", hide);
            if (json == shown && hideKey == shownHide) return;
            shown = json;
            shownHide = hideKey;
            Clear();
            if (json == null) { if (root != null) root.gameObject.SetActive(false); return; }
            EnsureCanvas();
            root.gameObject.SetActive(true);
            if (!(MiniJson.Parse(json) is List<object> list)) return;
            foreach (object o in list)
            {
                if (o is Dictionary<string, object> od && Hidden(od, hide)) continue;
                Item it = Make(o, root);
                if (it != null) items.Add(it);
            }
        }

        private void Clear()
        {
            foreach (Item it in items) if (it.rect != null) Destroy(it.rect.gameObject);
            items.Clear();
        }

        private static Vector2 AnchorOf(string a)
        {
            switch (a)
            {
                case "top_left": return new Vector2(0f, 1f);
                case "top": return new Vector2(0.5f, 1f);
                case "top_right": return new Vector2(1f, 1f);
                case "left": return new Vector2(0f, 0.5f);
                case "right": return new Vector2(1f, 0.5f);
                case "bottom_left": return new Vector2(0f, 0f);
                case "bottom": return new Vector2(0.5f, 0f);
                case "bottom_right": return new Vector2(1f, 0f);
                default: return new Vector2(0.5f, 0.5f);
            }
        }

        private static TextAlignmentOptions Align(Vector2 a)
        {
            int col = a.x < 0.25f ? 0 : a.x > 0.75f ? 2 : 1;
            int row = a.y > 0.75f ? 0 : a.y < 0.25f ? 2 : 1;
            TextAlignmentOptions[] all =
            {
                TextAlignmentOptions.TopLeft, TextAlignmentOptions.Top, TextAlignmentOptions.TopRight,
                TextAlignmentOptions.Left, TextAlignmentOptions.Center, TextAlignmentOptions.Right,
                TextAlignmentOptions.BottomLeft, TextAlignmentOptions.Bottom, TextAlignmentOptions.BottomRight,
            };
            return all[row * 3 + col];
        }

        // Markdown (TextMarkup) as TMP rich text; the text's own "<" is kept
        // from being read as a tag.
        // Unicode's superscript and subscript characters (e⁻, π⁺) as <sup>
        // and <sub> of plain ones: the UI font has no ⁺ or ⁻ (an empty box).
        private static string Rich(string s)
        {
            TMP_FontAsset fa = TmpFont();
            if (minusFor != fa || minus == '\0')
            {
                minusFor = fa;
                minus = fa != null && fa.HasCharacter('\u2212', true, true) ? '\u2212' : '-';
            }
            return TextMarkup.ToRichText(s, minus);
        }

        private static char minus;               // (the minus sign when the font has one, else a hyphen)
        private static TMP_FontAsset minusFor;

        private Item Make(object o, RectTransform parent)
        {
            if (!(o is Dictionary<string, object> d)) return null;
            var it = new Item
            {
                image = d.TryGetValue("type", out object tv) && tv as string == "image",
                anchor = AnchorOf(d.TryGetValue("anchor", out object av) ? av as string : null),
                x = Value.Of(d.TryGetValue("x", out object xv) ? xv : 0.0) ?? new Value(),
                y = Value.Of(d.TryGetValue("y", out object yv) ? yv : 0.0) ?? new Value(),
            };
            it.color = new Value[4];
            var cl = d.TryGetValue("color", out object cv) ? cv as List<object> : null;
            for (int c = 0; c < 4; c++) it.color[c] = (cl != null && c < cl.Count ? Value.Of(cl[c]) : null) ?? new Value { k = 1.0 };

            var go = new GameObject(it.image ? "HUD image" : "HUD text", typeof(RectTransform));
            go.layer = parent.gameObject.layer;
            it.rect = (RectTransform)go.transform;
            it.rect.SetParent(parent, false);
            it.rect.anchorMin = it.rect.anchorMax = Vector2.zero;
            it.rect.pivot = Vector2.zero;
            if (it.image)
            {
                it.w = d.TryGetValue("w", out object wv) ? Value.Of(wv) : null;
                it.h = Value.Of(d.TryGetValue("h", out object hv) ? hv : SceneFormat.HudImageSize) ?? new Value { k = SceneFormat.HudImageSize };
                var raw = go.AddComponent<RawImage>();
                raw.raycastTarget = false;
                string file = d.TryGetValue("file", out object fv) ? fv as string : null;
                try
                {
                    Texture2D tex = ImageFiles.Texture(file, raw, out ImageFiles.Picture pic);
                    raw.texture = tex;
                    it.aspect = pic.height > 0 ? pic.width / (float)pic.height : 1f;
                }
                catch (FormatException e) { Debug.LogWarning("[EventHud] " + e.Message); }
                it.graphic = raw;
                if (d.TryGetValue("items", out object iv) && iv is List<object> inner)
                    foreach (object x in inner)
                    {
                        Item child = Make(x, it.rect);
                        if (child != null) it.items.Add(child);
                    }
            }
            else
            {
                it.size = Value.Of(d.TryGetValue("size", out object sv) ? sv : SceneFormat.HudTagSize) ?? new Value { k = SceneFormat.HudTagSize };
                it.width = d.TryGetValue("width", out object wv) ? Value.Of(wv) : null;
                if (d.TryGetValue("text_parts", out object pv) && pv is List<object> parts)
                {
                    it.formula = TextFormula.FromParts(parts);
                    it.text = it.formula.At(0.0);
                }
                else it.text = d.TryGetValue("text", out object xt) ? xt as string ?? "" : "";
                // A HUD text in a bubble, as labels are drawn (NameTagLayout),
                // unless "bubble": false: the item is the bubble, its text inside it.
                if (!(d.TryGetValue("bubble", out object bv) && bv is bool bb && !bb))
                {
                    it.bubble = go.AddComponent<Image>();
                    it.bubble.raycastTarget = false;
                    it.bubble.sprite = BubbleSprite();
                    it.bubble.type = Image.Type.Sliced;
                    it.bubble.fillCenter = true;
                }
                var lgo = new GameObject("HUD text label", typeof(RectTransform));
                lgo.layer = go.layer;
                var lr = (RectTransform)lgo.transform;
                lr.SetParent(it.rect, false);
                lr.anchorMin = Vector2.zero;
                lr.anchorMax = Vector2.one;
                lr.pivot = new Vector2(0.5f, 0.5f);
                lr.offsetMin = lr.offsetMax = Vector2.zero;
                var label = lgo.AddComponent<TextMeshProUGUI>();
                label.raycastTarget = false;
                TMP_FontAsset fa = TmpFont();
                if (fa != null) label.font = fa;
                label.richText = true;
                label.text = Rich(it.text);
                label.alignment = Align(it.anchor);
                label.overflowMode = TextOverflowModes.Overflow;
                label.margin = Vector4.zero;
                it.label = label;
                it.graphic = label;
            }
            return it;
        }

        // ---- the canvas

        private void EnsureCanvas()
        {
            if (root != null) return;
            vr = UnityEngine.XR.XRSettings.isDeviceActive;
            var go = new GameObject("Event HUD canvas", typeof(RectTransform));
            go.transform.SetParent(transform, false);
            canvas = go.AddComponent<Canvas>();
            if (vr)
            {
                canvas.renderMode = RenderMode.WorldSpace;
                go.layer = LayerMask.NameToLayer("UI") >= 0 ? LayerMask.NameToLayer("UI") : 0;
            }
            else
            {
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                // (under VIRTUE's own menus and buttons)
                canvas.sortingOrder = -10;
            }
            root = (RectTransform)go.transform;
            canvas.enabled = !userOff;
        }

        // In VR: 1600 x 900 canvas units on a panel this far ahead, this tall.
        private const float VrDistance = 1.5f, VrHeightDegrees = 30f, VrUnitsHigh = 900f, VrAspect = 16f / 9f;

        private void LateUpdate()
        {
            if (shown == null || root == null) return;
            Rect safe;
            float H;
            if (vr)
            {
                Camera cam = Camera.main;
                if (cam != null && root.parent != cam.transform)
                {
                    root.SetParent(cam.transform, false);
                    root.localPosition = new Vector3(0f, 0f, VrDistance);
                    root.localRotation = Quaternion.identity;
                    float metres = 2f * VrDistance * Mathf.Tan(VrHeightDegrees * 0.5f * Mathf.Deg2Rad);
                    root.localScale = Vector3.one * (metres / VrUnitsHigh);
                }
                root.sizeDelta = new Vector2(VrUnitsHigh * VrAspect, VrUnitsHigh);
                root.pivot = new Vector2(0.5f, 0.5f);
                H = VrUnitsHigh;
                safe = new Rect(0f, 0f, VrUnitsHigh * VrAspect, VrUnitsHigh);
            }
            else
            {
                // (sizes and offsets in the screen's short side: a phone held
                // upright shows its HUD as large as held sideways)
                H = Mathf.Min(Screen.width, Screen.height);
                safe = Screen.safeArea;
                if (safe.width <= 0f || safe.height <= 0f) safe = new Rect(0f, 0f, Screen.width, Screen.height);
            }
            float W = vr ? VrUnitsHigh * VrAspect : Screen.width;
            float screenH = vr ? VrUnitsHigh : Screen.height;   // (anchors: the whole screen)
            double t = Shader.GetGlobalFloat(EventNowId);
            placedRects.Clear();
            placedUp.Clear();
            // (each where it's meant to be first; then placed nearest its
            // anchor's edge first, so a text pushes those meant below it,
            // whatever their order in the list)
            order.Clear();
            for (int i = 0; i < items.Count; i++)
            {
                Item it = items[i];
                // (the room a text has: the screen's width less its own
                // offset on both sides, so it wraps where it stands, with
                // the same margin at the far side, rather than running the
                // screen's whole width and being moved back onto it)
                float offset = Mathf.Abs((float)it.x.At(t)) * H;
                Vector2 size = Size(it, t, H, Mathf.Max(0.25f * safe.width, safe.width - 2f * offset));
                Vector2 at = new Vector2(it.anchor.x * W + (float)it.x.At(t) * H, it.anchor.y * screenH + (float)it.y.At(t) * H);
                var meant = new Rect(at - Vector2.Scale(it.anchor, size), size);
                float fromEdge = it.anchor.y < 0.5f ? meant.yMin : screenH - meant.yMax;
                order.Add((i, meant, fromEdge));
            }
            // (on a narrow screen a text can reach one meant at the other
            // side of the same rows, a title the clock: the wider of the two
            // wraps short of the other, rather than push it to a row of its
            // own and everything below it further along)
            for (int a = 0; a < order.Count; a++)
            {
                Item it = items[order[a].index];
                if (it.image || string.IsNullOrWhiteSpace(it.text)) continue;
                Rect ra = order[a].meant;
                float room = ra.width;
                for (int b = 0; b < order.Count; b++)
                {
                    Item other = items[order[b].index];
                    if (b == a || other.image || string.IsNullOrWhiteSpace(other.text)) continue;
                    if (Mathf.Abs(other.anchor.x - it.anchor.x) < 0.75f || other.anchor.y != it.anchor.y) continue;
                    Rect rb = order[b].meant;
                    if (!ra.Overlaps(rb) || rb.width >= ra.width) continue;
                    room = Mathf.Min(room, it.anchor.x < other.anchor.x ? rb.xMin - StackGap * H - ra.xMin : ra.xMax - rb.xMax - StackGap * H);
                }
                if (room >= ra.width || room < MinWrap * safe.width) continue;
                Vector2 size = Size(it, t, H, room);
                Vector2 at = new Vector2(it.anchor.x * W + (float)it.x.At(t) * H, it.anchor.y * screenH + (float)it.y.At(t) * H);
                var meant = new Rect(at - Vector2.Scale(it.anchor, size), size);
                order[a] = (order[a].index, meant, it.anchor.y < 0.5f ? meant.yMin : screenH - meant.yMax);
            }
            order.Sort((a, b) => a.fromEdge != b.fromEdge ? a.fromEdge.CompareTo(b.fromEdge) : a.index.CompareTo(b.index));
            foreach (var o in order)
            {
                Item it = items[o.index];
                Rect r = o.meant;
                if (!it.image) r = Stack(r, it.anchor.y < 0.5f, StackGap * H);
                r = Clamp(r, safe);
                if (!vr) r = Clear(r, safe);
                Place(it, r, t);
                if (!it.image && !string.IsNullOrWhiteSpace(it.text)) { placedRects.Add(r); placedUp.Add(it.anchor.y < 0.5f); }
                foreach (Item child in it.items) PlaceInFrame(child, r.size, t, H, safe.width);
            }
#if VIRTUE_DEV
            if (!logged)
            {
                logged = true;
                foreach (RectTransform a in avoid)
                    if (a != null) { Canvas ac = a.GetComponentInParent<Canvas>(); Debug.Log("[EventHud] avoid " + a.name + " " + ScreenRect(a) + (a.gameObject.activeInHierarchy ? "" : " (hidden)") + " canvas " + (ac != null ? ac.name + " " + ac.renderMode + " sf " + ac.scaleFactor + " root " + ac.rootCanvas.name + " " + ac.rootCanvas.renderMode : "none") + " screen " + Screen.width + "x" + Screen.height); }
                foreach (Item it in items) Debug.Log("[EventHud] item " + (it.image ? "image" : it.text) + " at " + it.rect.anchoredPosition + " size " + it.rect.sizeDelta);
            }
#endif
        }
#if VIRTUE_DEV
        private bool logged;
#endif

        private static Vector2 Size(Item it, double t, float H, float maxWidth)
        {
            if (it.image)
            {
                float h = Mathf.Max(0f, (float)it.h.At(t)) * H;
                float w = it.w != null ? Mathf.Max(0f, (float)it.w.At(t)) * H : h * it.aspect;
                return new Vector2(w, h);
            }
            TextMeshProUGUI label = it.label;
            if (it.formula != null)
            {
                string now = it.formula.At(t);
                if (now != it.text) { it.text = now; label.text = Rich(now); }
            }
            float px = Mathf.Max(1f, Mathf.Round((float)it.size.At(t) * H));
            if (label.fontSize != px) label.fontSize = px;
            // (the bubble's padding and border round the text, in line heights)
            float line = px * BubbleLine;
            it.pad = it.bubble == null ? Vector2.zero
                   : new Vector2(Mathf.Round((BubblePadX + BubbleBorder) * line), Mathf.Round((BubblePadY + BubbleBorder) * line));
            float room = Mathf.Max(1f, maxWidth - 2f * it.pad.x);
            float wrap = it.width != null ? Mathf.Min((float)it.width.At(t) * H, room) : room;
            label.enableWordWrapping = false;
            float natural = label.GetPreferredValues(label.text).x;
            float width = it.width != null ? Mathf.Min(wrap, Mathf.Ceil(natural) + 1f) : Mathf.Min(Mathf.Ceil(natural) + 1f, room);
            label.enableWordWrapping = natural > width;
            float height = label.GetPreferredValues(label.text, width, 0f).y;
            RectTransform lr = label.rectTransform;
            lr.offsetMin = it.pad;
            lr.offsetMax = -it.pad;
            if (it.bubble != null) it.bubble.pixelsPerUnitMultiplier = BubbleCornerPx / Mathf.Max(1f, BubbleCorner * line);
            return new Vector2(width + 2f * it.pad.x, Mathf.Ceil(height) + 2f * it.pad.y);
        }

        // ---- the bubble behind each text: NameTagLayout's look (a dark
        // rounded box with a thin light border), padding, border and corner
        // in line heights.
        private const float BubbleLine = 1.2f;   // (a line's height, in font sizes)
        private const float BubblePadX = 0.32f, BubblePadY = 0.14f, BubbleBorder = 0.06f, BubbleCorner = 0.30f;
        private const int BubbleCornerPx = 32;   // (the sprite's corner, in its pixels)
        private static Sprite bubbleSprite;

        private static Sprite BubbleSprite()
        {
            if (bubbleSprite != null) return bubbleSprite;
            int r = BubbleCornerPx, n = 2 * r + 2;
            float edge = r * BubbleBorder / BubbleCorner;
            var fill = new Color(0.05f, 0.07f, 0.10f, 0.80f);
            var rim = new Color(0.86f, 0.89f, 0.93f, 0.95f);
            var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, name = "HUD bubble" };
            var px = new Color[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    // (distance in from the rounded outline, pixel centres)
                    float cx = Mathf.Clamp(x + 0.5f, r, n - r), cy = Mathf.Clamp(y + 0.5f, r, n - r);
                    float dx = x + 0.5f - cx, dy = y + 0.5f - cy;
                    float inside = r - Mathf.Sqrt(dx * dx + dy * dy);
                    float a = Mathf.Clamp01(inside + 0.5f);          // (outline anti-aliased)
                    float k = Mathf.Clamp01(inside - edge + 0.5f);   // (rim to fill)
                    Color c = Color.Lerp(rim, fill, k);
                    c.a *= a;
                    px[y * n + x] = c;
                }
            tex.SetPixels(px);
            tex.Apply(false, true);
            bubbleSprite = Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect,
                                         new Vector4(r, r, r, r));
            return bubbleSprite;
        }

        private static void Place(Item it, Rect r, double t)
        {
            it.rect.anchoredPosition = r.position;
            it.rect.sizeDelta = r.size;
            var c = new Color((float)it.color[0].At(t), (float)it.color[1].At(t), (float)it.color[2].At(t), (float)it.color[3].At(t));
            if (it.graphic.color != c) it.graphic.color = c;
            if (it.bubble != null)
            {
                // (no bubble round an empty text; it fades with its text)
                bool any = !string.IsNullOrWhiteSpace(it.text);
                if (it.bubble.enabled != any) it.bubble.enabled = any;
                var bc = new Color(1f, 1f, 1f, c.a);
                if (it.bubble.color != bc) it.bubble.color = bc;
            }
        }

        // An image's item: its anchor point at its position in the frame.
        private static void PlaceInFrame(Item it, Vector2 frame, double t, float H, float maxWidth)
        {
            Vector2 size = Size(it, t, H, maxWidth);
            Vector2 at = new Vector2((float)it.x.At(t) * frame.x, (float)it.y.At(t) * frame.y);
            Place(it, new Rect(at - Vector2.Scale(it.anchor, size), size), t);
            foreach (Item child in it.items) PlaceInFrame(child, size, t, H, maxWidth);
        }

        // Texts placed so far this frame: a later text that would cover one
        // moves off it, away from its anchor's edge (down from the top or the
        // middle, up from the bottom), so a text that grows (wraps, gets
        // longer, sits in its bubble) pushes the ones after it along. Images
        // neither move nor push.
        private const float StackGap = 0.004f;   // (screen heights)
        private const float MinWrap = 0.4f;      // (the least width a text is wrapped to beside another, in screen widths)
        private static readonly List<Rect> placedRects = new List<Rect>();
        private static readonly List<(int index, Rect meant, float fromEdge)> order = new List<(int index, Rect meant, float fromEdge)>();

        // A text also never sits nearer its edge than an earlier one from
        // the same edge in the same columns: one moved off a control (the
        // phone's Menu corner, a wide text held upright) keeps the texts
        // placed after it beyond it, as meant, not in the room it left.
        private static readonly List<bool> placedUp = new List<bool>();

        private static Rect Stack(Rect r, bool up, float gap)
        {
            for (int pass = 0; pass < 32; pass++)
            {
                bool moved = false;
                for (int i = 0; i < placedRects.Count; i++)
                {
                    Rect b = placedRects[i];
                    bool hit = r.Overlaps(b);
                    if (!hit && placedUp[i] == up && r.xMin < b.xMax && b.xMin < r.xMax)
                        hit = up ? r.yMin < b.yMax : r.yMax > b.yMin;
                    if (!hit) continue;
                    r.y = up ? b.yMax + gap : b.yMin - gap - r.height;
                    moved = true;
                }
                if (!moved) break;
            }
            return r;
        }

        private static Rect Clamp(Rect r, Rect safe)
        {
            float x = r.width >= safe.width ? safe.xMin : Mathf.Clamp(r.x, safe.xMin, safe.xMax - r.width);
            float y = r.height >= safe.height ? safe.yMax - r.height : Mathf.Clamp(r.y, safe.yMin, safe.yMax - r.height);
            return new Rect(x, y, r.width, r.height);
        }

        private static readonly Vector3[] corners = new Vector3[4];

        // The least move (left, right, down or up) that takes the item off
        // each shown control it covers, staying in the safe area.
        private static readonly List<Rect> shownAvoid = new List<Rect>();

        // A text showing nothing (such as the old clock label, when the clock
        // is a HUD text) takes no room.
        private static bool BlankText(RectTransform a)
        {
            if (a.TryGetComponent(out TMPro.TMP_Text tmp)) return string.IsNullOrWhiteSpace(tmp.text);
            if (a.TryGetComponent(out UnityEngine.UI.Text text)) return string.IsNullOrWhiteSpace(text.text);
            return false;
        }

        private static Rect Clear(Rect r, Rect safe)
        {
            avoid.RemoveAll(a => a == null);
            shownAvoid.Clear();
            bool hit = false;
            foreach (RectTransform a in avoid)
            {
                if (!a.gameObject.activeInHierarchy || BlankText(a)) continue;
                Rect b = ScreenRect(a);
                if (b.width <= 0f) continue;
                shownAvoid.Add(b);
                if (r.Overlaps(b)) hit = true;
            }
            if (!hit) return r;
            // The least move off every control at once: beside one of them,
            // left, right, below or above, touching none.
            Rect bestAll = r;
            float bestAllMove = float.MaxValue;
            foreach (Rect b in shownAvoid)
                foreach (Vector2 move in new[]
                {
                    new Vector2(b.xMin - r.xMax, 0f), new Vector2(b.xMax - r.xMin, 0f),
                    new Vector2(0f, b.yMin - r.yMax), new Vector2(0f, b.yMax - r.yMin)
                })
                {
                    var moved = new Rect(r.position + move, r.size);
                    if (moved.xMin < safe.xMin - 0.5f || moved.xMax > safe.xMax + 0.5f || moved.yMin < safe.yMin - 0.5f || moved.yMax > safe.yMax + 0.5f) continue;
                    if (move.magnitude >= bestAllMove || shownAvoid.Exists(o => moved.Overlaps(o))) continue;
                    bestAllMove = move.magnitude;
                    bestAll = moved;
                }
            if (bestAllMove < float.MaxValue) return bestAll;
            // (none: one control at a time, as near as it goes)
            foreach (Rect b in shownAvoid)
            {
                if (!r.Overlaps(b)) continue;
                Rect best = r;
                float bestMove = float.MaxValue;
                foreach (Vector2 move in new[]
                {
                    new Vector2(b.xMin - r.xMax, 0f), new Vector2(b.xMax - r.xMin, 0f),
                    new Vector2(0f, b.yMin - r.yMax), new Vector2(0f, b.yMax - r.yMin)
                })
                {
                    var moved = new Rect(r.position + move, r.size);
                    if (moved.xMin < safe.xMin - 0.5f || moved.xMax > safe.xMax + 0.5f || moved.yMin < safe.yMin - 0.5f || moved.yMax > safe.yMax + 0.5f) continue;
                    if (move.magnitude < bestMove) { bestMove = move.magnitude; best = moved; }
                }
                r = best;
            }
            return r;
        }

        private static Rect ScreenRect(RectTransform a)
        {
            a.GetWorldCorners(corners);
            Canvas c = a.GetComponentInParent<Canvas>();
            Camera cam = c != null && c.renderMode != RenderMode.ScreenSpaceOverlay ? c.worldCamera : null;
            Vector2 p0 = RectTransformUtility.WorldToScreenPoint(cam, corners[0]);
            Vector2 p2 = RectTransformUtility.WorldToScreenPoint(cam, corners[2]);
            return Rect.MinMaxRect(Mathf.Min(p0.x, p2.x), Mathf.Min(p0.y, p2.y), Mathf.Max(p0.x, p2.x), Mathf.Max(p0.y, p2.y));
        }

        private void OnDestroy()
        {
            if (instance == this) instance = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            instance = null;
            Font = null;
            madeFrom = null;
            tmpFont = null;
            minusFor = null;
            minus = '\0';
            avoid.Clear();
        }
    }
}
