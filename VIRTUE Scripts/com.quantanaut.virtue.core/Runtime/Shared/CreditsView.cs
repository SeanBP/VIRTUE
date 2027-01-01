using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace VirtueCore.Shared
{
    // The credits, as a scrollable panel over everything else: the logos
    // along the top, then the full credits (acknowledgments, music and where
    // to find the data sources: each edition's Sources.txt, next to its
    // models and events) from Resources/VirtueCredits/Credits.txt.
    //
    // Made at runtime (Make; the scenes have no credits panel), on its own
    // overlay canvas, with the logos from Resources/CreditsLogos. The
    // PauseMenu keeps the object Make returns and its Credits() shows and
    // hides it; the panel's Close button, a click outside it, or Escape
    // (Android's back button, through the PauseMenu's TryClose) hide it too.
    //
    // Credits.txt markup, one block per line: "# " a section heading, "## "
    // an entry, "> " a line under an entry, anything else a paragraph;
    // Unity rich text allowed; "?tag " in front of a line shows it only for
    // that tag (see Attach; "?one,two " for either). The user guide's
    // Acknowledgments, Music and Data Sources sections are made from this
    // file (untagged lines only).
    //
    // AttachControls makes the scene's controls object into the same kind of
    // panel, from Resources/VirtueCredits/Controls.txt, where "Key :: what it
    // does" is a row of two columns and "||" starts the panel's right half
    // (phones keep one column).
    public sealed class CreditsView : MonoBehaviour
    {
        private const string Resource = "VirtueCredits/Credits";
        private const string ControlsResource = "VirtueCredits/Controls";

        // The canvas is 720 units tall on every screen; the panel is at most
        // this wide, so lines stay readable on wide screens.
        private const float CanvasHeight = 720f;
        private const float MaxPanelWidth = 1120f;
        private const float MaxMessageWidth = 820f;   // a message: a narrower panel
        private const float Margin = 28f;

        // Logo order along the top, by the logos' file names (others after).
        private static readonly string[] LogoOrder = { "Riverside", "UCOP", "Cali", "Cal EIC", "ePIC" };

        private static readonly Color Accent = new Color(0.55f, 0.8f, 1f, 1f);
        private static readonly Color Body = new Color(0.88f, 0.9f, 0.93f, 1f);

        private RectTransform canvasRect, panel;
        private ScrollRect scroll;
        private bool fitHeight;      // the panel is only as tall as its text
        private float barHeight;
        private float lastWidth = -1f;
        private readonly List<(LayoutElement element, Vector2 size)> logoSizes = new List<(LayoutElement, Vector2)>();
        private float logoInsets;

        // The credits panel, made here (the scenes have none), hidden until
        // shown; style gives its font. A Credits.txt line starting "?tag "
        // shows only when `tags` includes that tag.
        public static GameObject Make(Text style, params string[] tags)
        {
            GameObject credits = NewPanelObject(style);
            Attach(credits, tags);
            return credits;
        }

        // The same in VR, on the menus' grid (see AttachWorld).
        public static GameObject MakeWorld(Text style, RectTransform menuPanel, RectTransform rowButton, params string[] tags)
        {
            GameObject credits = NewPanelObject(style);
            AttachWorld(credits, menuPanel, rowButton, tags);
            return credits;
        }

        // An empty, hidden object for a panel, with a hidden Text in style's
        // font (Attach takes its font from the object's texts).
        private static GameObject NewPanelObject(Text style)
        {
            var go = new GameObject("Credits", typeof(RectTransform));
            go.SetActive(false);
            if (style != null && style.font != null)
            {
                var font = new GameObject("Font", typeof(RectTransform));
                font.transform.SetParent(go.transform, false);
                font.AddComponent<Text>().font = style.font;
            }
            return go;
        }

        // Turns a credits object into the panel. Safe to call more
        // than once. A Credits.txt line starting "?tag " shows only when
        // `tags` includes that tag (e.g. "platformer" for Desktop and Lite).
        public static void Attach(GameObject credits, params string[] tags)
        {
            // (as tall as what it holds, up to the screen's height, as the controls)
            Attach(credits, "Credits", Resource, true, tags);
        }

        // A line such as "VIRTUE Desktop v4.0.0" in the panel's top bar, to
        // the right of its title (Desktop's settings menu has no room for it).
        public static void AddVersion(GameObject credits, string version)
        {
            CreditsView view = credits != null ? credits.GetComponent<CreditsView>() : null;
            if (view == null || view.panel == null || string.IsNullOrEmpty(version)) return;
            if (!(view.panel.Find("Top") is RectTransform top) || top.Find("Version") != null) return;
            Text title = top.GetComponentInChildren<Text>(true);
            Font font = title != null ? title.font : Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            int size = Application.isMobilePlatform || view.OnGrid ? 22 : 16;
            Text t = Label(top, font, version, size, FontStyle.Normal, Body);
            t.name = "Version";
            t.alignment = TextAnchor.MiddleRight;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            Fill((RectTransform)t.transform, 200f, size * 5.2f + 14f + 24f, 0f, 0f);
        }

        // Sliders moved into the panel, above its text (Desktop and Lite's
        // Move Speed and Sensitivity, from the settings menu): side by side
        // on one row, each with its caption (its own child Text, as in the
        // menus: SliderRow) to its left. Each keeps its object, values and
        // calls, so what it's wired to and its saved setting stay as they were.
        public static void AddSliders(GameObject panelObject, params Slider[] sliders)
        {
            CreditsView view = panelObject != null ? panelObject.GetComponent<CreditsView>() : null;
            if (view == null || view.scroll == null || view.scroll.content == null) return;
            RectTransform content = view.scroll.content;
            if (content.Find("Sliders") != null) return;
            bool mobile = Application.isMobilePlatform || view.OnGrid;
            int body = mobile ? 24 : 18;

            RectTransform row = Rect("Sliders", content);
            row.SetSiblingIndex(content.Find("Logos") != null ? 1 : 0);
            HorizontalLayoutGroup h = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            h.spacing = 44f;
            h.childControlWidth = h.childControlHeight = true;
            h.childForceExpandWidth = true;
            h.childForceExpandHeight = false;
            row.gameObject.AddComponent<LayoutElement>().preferredHeight = SliderRow.Handle + 12f;

            // One caption width for both, so the sliders start level.
            var captions = new List<Text>();
            float captionWidth = 0f;
            foreach (Slider s in sliders)
            {
                Text c = SliderRow.CaptionOf(s);
                captions.Add(c);
                if (c == null) continue;
                c.fontSize = body;
                c.fontStyle = FontStyle.Bold;
                c.color = Color.white;
                float w = c.preferredWidth;
                if (w < 1f) w = c.text.Length * body * 0.6f;   // (not measured while hidden)
                captionWidth = Mathf.Max(captionWidth, w + 4f);
            }

            for (int i = 0; i < sliders.Length; i++)
            {
                Slider s = sliders[i];
                if (s == null) continue;
                RectTransform cell = Rect("Cell", row);
                LayoutElement le = cell.gameObject.AddComponent<LayoutElement>();
                le.minWidth = le.preferredWidth = 0f;
                le.flexibleWidth = 1f;
                le.preferredHeight = SliderRow.Handle + 12f;

                var rt = (RectTransform)s.transform;
                rt.SetParent(cell, false);
                foreach (Transform t in rt.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = cell.gameObject.layer;
                rt.localScale = Vector3.one;
                rt.localRotation = Quaternion.identity;
                rt.anchorMin = new Vector2(0f, 0.5f);
                rt.anchorMax = new Vector2(1f, 0.5f);
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.offsetMin = new Vector2(captionWidth + SliderRow.Gap * 2f, 0f);
                rt.offsetMax = new Vector2(-SliderRow.Gap, 0f);
                rt.anchoredPosition = new Vector2(rt.anchoredPosition.x, 0f);
                SliderRow.Fit(s);
                s.gameObject.SetActive(true);

                Text caption = captions[i];
                if (caption == null) continue;
                var c = (RectTransform)caption.transform;
                c.anchorMin = c.anchorMax = new Vector2(0f, 0.5f);
                c.pivot = new Vector2(1f, 0.5f);
                c.localScale = Vector3.one;
                c.sizeDelta = new Vector2(captionWidth, SliderRow.Handle + 6f);
                c.anchoredPosition = new Vector2(-SliderRow.Gap * 2f, 0f);
                caption.alignment = TextAnchor.MiddleLeft;
                caption.horizontalOverflow = HorizontalWrapMode.Overflow;
                caption.gameObject.SetActive(true);
            }
            Spacer(content, body * 0.4f).SetSiblingIndex(row.GetSiblingIndex() + 1);
        }

        // The controls object, the same way; `edition` is the Controls.txt tag.
        public static void AttachControls(GameObject controls, string edition)
        {
            Attach(controls, "Controls", ControlsResource, true, new[] { edition });
        }

        // ---- VR: on the menus' grid ----
        // The same panels in VR, where they sit on the menus' grid as the file
        // window does (FileBrowser.MenuGridSpot): in the open menu's place,
        // `menuPanel` (its width; its top level with the navigation menu's),
        // growing down, a row being `rowButton`'s height. One column, as on
        // phones, since the panel is a menu wide.
        public static void AttachWorld(GameObject credits, RectTransform menuPanel, RectTransform rowButton, params string[] tags)
        {
            Attach(credits, "Credits", Resource, false, tags, menuPanel, rowButton);
        }

        public static void AttachControlsWorld(GameObject controls, RectTransform menuPanel, RectTransform rowButton, string edition)
        {
            Attach(controls, "Controls", ControlsResource, false, new[] { edition }, menuPanel, rowButton);
        }

        // ---- Messages ----
        // The shared error text (every loader, the tour maker and the pause
        // menu write to one Text) shown as the same kind of panel: a title
        // ("Error", or "Message" for other notices), the message, Close.
        // The Text stays where messages are written and read; while it holds
        // a dismissible message (ErrorMessage.IsDismissible: not a "Loading"
        // progress line) the panel shows it and the Text itself is hidden.
        // Close, a click outside, or Escape (ErrorMessage.TryDismiss) clear
        // it, as clicking the Text did. On a screen, the panel is centred over
        // everything, as the controls are; in VR (a Text on a world canvas)
        // it takes the Text's own place, where messages have always shown.
        public static void AttachMessage(Text source)
        {
            if (source == null || source.GetComponent<MessageWatcher>() != null) return;
            var go = new GameObject("Message", typeof(RectTransform));
            go.layer = source.gameObject.layer;
            go.transform.SetParent(source.transform.parent, false);
            go.SetActive(false);
            Attach(go, "Error", null, true, null, null, null, source);
            CreditsView view = go.GetComponent<CreditsView>();
            if (view == null) { Destroy(go); return; }
            source.gameObject.AddComponent<MessageWatcher>().view = view;
        }

        private Text messageSource, messageText, messageTitle;
        private bool inPlace;          // in the source Text's own place (VR)
        private float maxWidth = MaxPanelWidth;

        // Shows `message` (or hides the panel for null).
        internal void ShowMessage(string message)
        {
            if (message == null) { if (gameObject.activeSelf) gameObject.SetActive(false); return; }
            // ("Error loading scene file: what went wrong": the first part is
            // the title, the rest the text)
            string title = TitleOf(message), body = message.Trim();
            int colon = body.IndexOf(": ", System.StringComparison.Ordinal);
            int newline = body.IndexOf('\n');
            if (body.StartsWith("Error") && colon > 0 && colon <= 48 && (newline < 0 || newline > colon))
            {
                title = body.Substring(0, colon);
                body = body.Substring(colon + 2);
                if (body.Length > 0) body = char.ToUpperInvariant(body[0]) + body.Substring(1);
            }
            if (messageTitle != null) messageTitle.text = title;
            if (messageText != null) messageText.text = body;
            if (!gameObject.activeSelf) gameObject.SetActive(true);
            else if (scroll != null) { Canvas.ForceUpdateCanvases(); scroll.verticalNormalizedPosition = 1f; }
        }

        private static string TitleOf(string message)
        {
            string m = message.TrimStart();
            return m.StartsWith("Error") || m.IndexOf(" error", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                   m.IndexOf("not found", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                   m.IndexOf("is not version", System.StringComparison.Ordinal) >= 0 ||
                   m.IndexOf("old format", System.StringComparison.OrdinalIgnoreCase) >= 0
                ? "Error" : "Message";
        }

        // On the shared Text: opens the panel for each new message, closes it
        // when the Text is cleared, and hides the Text while it's open.
        private sealed class MessageWatcher : MonoBehaviour
        {
            public CreditsView view;
            private Text text;
            private string shown;

            private void Awake() => text = GetComponent<Text>();

            private void LateUpdate()
            {
                if (view == null || text == null) return;
                string now = text.text;
                bool message = ErrorMessage.IsDismissible(now);
                if (text.enabled == message) text.enabled = !message;
                if (message && now != shown)
                {
                    shown = now;
                    view.ShowMessage(now);
                }
                else if (!message && shown != null)
                {
                    shown = null;
                    view.ShowMessage(null);
                }
            }

            private void OnDestroy() { if (view != null) Destroy(view.canvasRect != null ? view.canvasRect.gameObject : view.gameObject); }
        }

        private const float RowUnits = 60f;   // the panel's canvas units in a menu row
        private RectTransform gridMenu, gridRow;
        private bool OnGrid => gridMenu != null;
        // On the grid the panel is as tall as its contents, from the top of
        // its place: at most the place (then it scrolls), at least the menu
        // it covers, so no part of the menu shows under it.
        private float gridMinHeight;
        private float margin = Margin;

        private void PlaceOnGrid()
        {
            Canvas menus = gridMenu.GetComponentInParent<Canvas>();
            if (menus == null || gridRow == null || canvasRect == null) return;
            var from = (RectTransform)menus.rootCanvas.transform;
            float unit = gridRow.rect.height * gridRow.lossyScale.y / Mathf.Max(1e-6f, from.lossyScale.y);
            FileBrowser.MenuGridSpot(from, gridMenu, out float left, out float top, out float width, out float menuHeight);
            width = Mathf.Max(width, unit * FileBrowser.WorldPanelMinWidth);
            float height = unit * FileBrowser.WorldPanelRows;
            float k = unit / RowUnits;
            gridMinHeight = Mathf.Min(menuHeight, height) / k;
            canvasRect.localRotation = from.localRotation;
            canvasRect.localScale = from.localScale * k;
            canvasRect.sizeDelta = new Vector2(width, height) / k;
            Vector3 centre = from.TransformPoint(new Vector3(left + width * 0.5f, top - height * 0.5f, 0f));
            canvasRect.position = centre - from.forward * 0.0012f;   // just in front of the menus
        }

        // The lines of a text resource that show for these tags.
        private static List<string> Lines(string text, string[] tags)
        {
            var lines = new List<string>();
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                if (line.StartsWith("?"))
                {
                    int space = line.IndexOf(' ');
                    if (space < 0) continue;
                    bool shown = false;
                    foreach (string tag in line.Substring(1, space - 1).Split(','))
                        if (System.Array.IndexOf(tags, tag) >= 0) shown = true;
                    if (!shown) continue;
                    line = line.Substring(space + 1);
                }
                if (line.Trim().Length > 0) lines.Add(line);
            }
            return lines;
        }

        // The controls as one block of rich text, for VR's text in the scene.
        public static string ControlsText(string edition)
        {
            TextAsset file = Resources.Load<TextAsset>(ControlsResource);
            if (file == null) return null;
            var text = new System.Text.StringBuilder();
            foreach (string line in Lines(file.text, new[] { edition }))
            {
                int at = line.IndexOf(" :: ");
                if (line.StartsWith("# ")) text.Append(text.Length > 0 ? "\n" : "").Append("<b>").Append(line.Substring(2)).Append("</b>\n");
                else if (at > 0) text.Append("<b>").Append(line.Substring(0, at)).Append(":</b> ").Append(line.Substring(at + 4)).Append('\n');
                else if (line != "||") text.Append(line).Append('\n');
            }
            return text.ToString().TrimEnd();
        }

        private static void Attach(GameObject credits, string title, string resource, bool fitHeight, string[] tags,
            RectTransform gridMenu = null, RectTransform gridRow = null, Text messageSource = null)
        {
            if (credits == null || credits.GetComponent<CreditsView>() != null) return;
            Canvas sourceCanvas = messageSource != null ? messageSource.canvas : null;
            bool inPlace = sourceCanvas != null && sourceCanvas.rootCanvas.renderMode == RenderMode.WorldSpace;

            // What to keep from the old panel: its font and its logo sprites.
            Font font = messageSource != null ? messageSource.font : null;
            foreach (Text t in credits.GetComponentsInChildren<Text>(true))
                if (font == null && t.font != null) { font = t.font; break; }
            if (font == null) font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            var logos = new List<(string name, Sprite sprite)>();
            // (the credits' logos: core's Resources/CreditsLogos, named as LogoOrder)
            if (resource == Resource)
                foreach (Sprite logo in Resources.LoadAll<Sprite>("CreditsLogos")) logos.Add((logo.name, logo));
            logos.Sort((a, b) => Rank(a.name).CompareTo(Rank(b.name)));

            bool wasActive = credits.activeSelf;
            credits.SetActive(false);
            for (int i = credits.transform.childCount - 1; i >= 0; i--)
                Destroy(credits.transform.GetChild(i).gameObject);
            foreach (Graphic g in credits.GetComponents<Graphic>()) Destroy(g);

            // Its own overlay canvas, above the menus; in VR, a panel beside
            // the menus' own canvas, facing the same way and taking the same
            // pointers (placed on the grid each time it opens).
            var root = new GameObject(title + " Canvas", typeof(RectTransform));
            Canvas canvas = root.AddComponent<Canvas>();
            Canvas menus = gridMenu != null ? gridMenu.GetComponentInParent<Canvas>()?.rootCanvas : null;
            if (inPlace)
            {
                // In the message Text's own rectangle, on its world canvas,
                // drawn over it and taking the same pointers.
                gridMenu = null;
                var srcRect = (RectTransform)messageSource.transform;
                root.layer = messageSource.gameObject.layer;
                var rr = (RectTransform)root.transform;
                rr.SetParent(srcRect.parent, false);
                rr.anchorMin = srcRect.anchorMin;
                rr.anchorMax = srcRect.anchorMax;
                rr.pivot = srcRect.pivot;
                rr.anchoredPosition = srcRect.anchoredPosition;
                rr.sizeDelta = srcRect.sizeDelta;
                rr.localRotation = srcRect.localRotation;
                rr.localScale = srcRect.localScale;
                canvas.overrideSorting = true;
                canvas.sortingLayerID = sourceCanvas.sortingLayerID;
                canvas.sortingOrder = sourceCanvas.sortingOrder + 90;
                foreach (BaseRaycaster raycaster in sourceCanvas.rootCanvas.GetComponents<BaseRaycaster>())
                    root.AddComponent(raycaster.GetType());
                if (root.GetComponent<BaseRaycaster>() == null) root.AddComponent<GraphicRaycaster>();
                // (as tall as its text, centred where the Text is: see Update)
            }
            else if (menus != null)
            {
                root.layer = menus.gameObject.layer;
                root.transform.SetParent(menus.transform.parent, false);
                canvas.renderMode = RenderMode.WorldSpace;
                canvas.worldCamera = menus.worldCamera;
                canvas.sortingLayerID = menus.sortingLayerID;
                canvas.sortingOrder = menus.sortingOrder + 90;
                root.AddComponent<CanvasScaler>().dynamicPixelsPerUnit = 3f;   // sharp text up close
                foreach (BaseRaycaster raycaster in menus.GetComponents<BaseRaycaster>())
                    root.AddComponent(raycaster.GetType());
                if (root.GetComponent<BaseRaycaster>() == null) root.AddComponent<GraphicRaycaster>();
                fitHeight = false;   // a fixed height on the grid
            }
            else
            {
                gridMenu = null;
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                canvas.sortingOrder = messageSource != null ? 510 : 500;   // (a message over the credits)
                CanvasScaler scaler = root.AddComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
                root.AddComponent<ShortSide>().Fit();
                root.AddComponent<GraphicRaycaster>();
            }

            credits.transform.SetParent(root.transform, false);
            var rt = (RectTransform)credits.transform;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = Vector2.zero;
            rt.sizeDelta = Vector2.zero;
            rt.localScale = Vector3.one;
            rt.localRotation = Quaternion.identity;

            if (gridMenu != null && credits.layer != root.layer)
                foreach (Transform t in credits.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = root.layer;

            CreditsView view = credits.AddComponent<CreditsView>();
            view.canvasRect = (RectTransform)root.transform;
            view.fitHeight = fitHeight;
            view.gridMenu = gridMenu;
            view.gridRow = gridRow;
            view.messageSource = messageSource;
            view.inPlace = inPlace;
            if (messageSource != null) view.maxWidth = inPlace ? float.MaxValue : MaxMessageWidth;
            if (inPlace) view.margin = 0f;
            if (view.OnGrid) { view.margin = 0f; view.PlaceOnGrid(); }
            view.Build(font, title, resource, logos, tags ?? new string[0]);
            credits.SetActive(wasActive);
        }

        // A screen panel's canvas is CanvasHeight units on the screen's short
        // side, so a phone held upright shows it as large as held sideways
        // (matching the height upright squeezed it to a sliver).
        private sealed class ShortSide : MonoBehaviour
        {
            private CanvasScaler scaler;
            private bool? portrait;

            public void Fit()
            {
                if (scaler == null) scaler = GetComponent<CanvasScaler>();
                bool now = Screen.height > Screen.width;
                if (scaler == null || portrait == now) return;
                portrait = now;
                scaler.referenceResolution = now ? new Vector2(CanvasHeight, CanvasHeight * 16f / 9f) : new Vector2(CanvasHeight * 16f / 9f, CanvasHeight);
                scaler.matchWidthOrHeight = now ? 0f : 1f;
            }

            private void Update() => Fit();
        }

        private static int Rank(string name)
        {
            int i = System.Array.IndexOf(LogoOrder, name);
            return i < 0 ? LogoOrder.Length : i;
        }

        private void Build(Font font, string heading1, string resource, List<(string name, Sprite sprite)> logos, string[] tags)
        {
            bool mobile = Application.isMobilePlatform || OnGrid;   // (VR: the phone's sizes, in any headset)
            int body = mobile ? 24 : 18;
            // (in a message Text's own place: its size for the text, and the
            // desktop panel's measures scaled to it)
            float s = 1f;
            if (inPlace)
            {
                body = Mathf.Max(6, messageSource.fontSize);
                s = body / 18f;
                mobile = false;
            }
            // (a message's title, often a phrase: a little smaller, to stay on one line)
            int heading = Mathf.RoundToInt(body * (messageSource != null ? 1.25f : 1.5f));
            int entry = Mathf.RoundToInt(body * 1.08f);

            // Dimmed backdrop: blocks the menus and closes the panel when
            // clicked. A sibling of the panel, not its parent, so clicks on
            // the panel don't reach it. (Not in VR, where the panel is its
            // whole canvas.)
            if (!OnGrid && !inPlace)
            {
                RectTransform backdrop = Rect("Backdrop", transform);
                Fill(backdrop, 0f, 0f, 0f, 0f);
                backdrop.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.55f);
                Button closeOutside = backdrop.gameObject.AddComponent<Button>();
                closeOutside.transition = Selectable.Transition.None;
                closeOutside.onClick.AddListener(Close);
            }

            panel = Rect("Panel", transform);
            panel.anchorMin = new Vector2(0.5f, fitHeight ? 0.5f : 0f);
            panel.anchorMax = new Vector2(0.5f, fitHeight ? 0.5f : 1f);
            panel.offsetMin = new Vector2(0f, fitHeight ? 0f : margin);
            panel.offsetMax = new Vector2(0f, fitHeight ? 0f : -margin);
            if (inPlace || OnGrid)
            {
                // (from the top of the Text's place, where its lines began, or
                // of its place on the grid, growing down: see Update)
                panel.anchorMin = panel.anchorMax = panel.pivot = new Vector2(0.5f, 1f);
                panel.anchoredPosition = Vector2.zero;
            }
            Image bg = panel.gameObject.AddComponent<Image>();
            bg.color = new Color(0.05f, 0.06f, 0.09f, OnGrid || inPlace ? 1f : 0.97f);   // on the grid, over the menus: opaque
            panel.gameObject.AddComponent<Outline>().effectColor = new Color(0.4f, 0.55f, 0.75f, 0.45f);

            // Top bar: title and Close.
            float bar = barHeight = (mobile ? 56f : 44f) * s;
            RectTransform top = Rect("Top", panel);
            top.anchorMin = new Vector2(0f, 1f);
            top.anchorMax = new Vector2(1f, 1f);
            top.pivot = new Vector2(0.5f, 1f);
            top.sizeDelta = new Vector2(0f, bar);
            top.anchoredPosition = Vector2.zero;
            Text title = Label(top, font, heading1, heading, FontStyle.Bold, Color.white);
            title.alignment = TextAnchor.MiddleLeft;
            Fill((RectTransform)title.transform, 28f * s, 140f * s, 0f, 0f);
            if (messageSource != null) messageTitle = title;
            MakeClose(top, font, Mathf.RoundToInt((mobile ? 22 : 17) * s), bar, s);

            // The scroll view below it.
            RectTransform view = Rect("Scroll View", panel);
            Fill(view, 0f, 0f, bar, 0f);
            scroll = view.gameObject.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 40f;
            scroll.decelerationRate = 0.12f;

            RectTransform viewport = Rect("Viewport", view);
            Fill(viewport, 0f, (mobile ? 22f : 16f) * s, 0f, 0f);
            viewport.gameObject.AddComponent<RectMask2D>();
            // Something to drag on between the lines.
            viewport.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0f);
            scroll.viewport = viewport;

            RectTransform content = Rect("Content", viewport);
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = new Vector2(1f, 1f);
            content.pivot = new Vector2(0.5f, 1f);
            content.sizeDelta = Vector2.zero;
            VerticalLayoutGroup column = content.gameObject.AddComponent<VerticalLayoutGroup>();
            column.padding = new RectOffset(Mathf.RoundToInt(28 * s), Mathf.RoundToInt(24 * s), Mathf.RoundToInt(6 * s), Mathf.RoundToInt(28 * s));
            column.spacing = Mathf.Round(body * 0.35f);
            column.childControlWidth = column.childControlHeight = true;
            column.childForceExpandWidth = true;
            column.childForceExpandHeight = false;
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            scroll.content = content;

            scroll.verticalScrollbar = MakeScrollbar(view, (mobile ? 14f : 10f) * s);
            scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;

            // A message: its text, set as each one arrives (ShowMessage).
            if (messageSource != null)
            {
                messageText = Label(content, font, "", body, FontStyle.Normal, Body);
                return;
            }

            // What the logo row loses from the panel's width: the column's
            // padding and the viewport's inset for the scrollbar.
            logoInsets = column.padding.horizontal + (mobile ? 22f : 16f);
            if (logos.Count > 0) MakeLogos(content, logos, mobile ? 64f : 58f);

            TextAsset file = Resources.Load<TextAsset>(resource);
            if (file == null)
            {
                Label(content, font, "A text file is missing (" + resource + ").", body, FontStyle.Italic, Body);
                return;
            }
            List<string> lines = Lines(file.text, tags);
            RectTransform halves = null;
            if (!mobile && !OnGrid && lines.Contains("||"))
            {
                halves = Halves(content);
                content = Half(halves, column.spacing);
            }
            bool firstHeading = true;
            foreach (string line in lines)
            {
                int at = line.IndexOf(" :: ");
                if (line == "||")
                {
                    if (halves == null) continue;
                    content = Half(halves, column.spacing);
                    firstHeading = true;
                }
                else if (at > 0)
                    Row(content, font, line.Substring(0, at), line.Substring(at + 4), body, body * (OnGrid ? 8f : mobile ? 13f : 9.5f));
                else if (line.StartsWith("# "))
                {
                    if (!firstHeading) Spacer(content, body * 0.6f);
                    firstHeading = false;
                    Label(content, font, line.Substring(2), fitHeight && resource != Resource ? Mathf.RoundToInt(body * 1.25f) : heading, FontStyle.Bold, Accent);
                    Rule(content);
                }
                else if (line.StartsWith("## "))
                {
                    Spacer(content, body * 0.15f);
                    Label(content, font, line.Substring(3), entry, FontStyle.Bold, Color.white);
                }
                else if (line.StartsWith("> "))
                    Indented(content, font, line.Substring(2), body, body * 1.2f);
                else
                    Label(content, font, line, body, FontStyle.Normal, Body);
            }
        }

        private void MakeClose(RectTransform top, Font font, int size, float bar, float s = 1f)
        {
            RectTransform b = Rect("Close", top);
            b.anchorMin = b.anchorMax = new Vector2(1f, 0.5f);
            b.pivot = new Vector2(1f, 0.5f);
            b.sizeDelta = new Vector2(size * 5.2f, bar - 14f * s);
            b.anchoredPosition = new Vector2(-14f * s, 0f);
            Image im = b.gameObject.AddComponent<Image>();
            im.color = new Color(1f, 1f, 1f, 0.12f);
            Button button = b.gameObject.AddComponent<Button>();
            ColorBlock cb = button.colors;
            cb.highlightedColor = new Color(1.6f, 1.6f, 1.6f, 1f);
            cb.pressedColor = new Color(0.7f, 0.7f, 0.7f, 1f);
            button.colors = cb;
            button.onClick.AddListener(Close);
            Text t = Label(b, font, "Close", size, FontStyle.Bold, Color.white);
            t.alignment = TextAnchor.MiddleCenter;
            Fill((RectTransform)t.transform, 0f, 0f, 0f, 0f);
        }

        private void MakeLogos(RectTransform content, List<(string name, Sprite sprite)> logos, float height)
        {
            // On a light strip: the logos are made for light backgrounds
            // (ePIC's lettering is black).
            RectTransform row = Rect("Logos", content);
            Image strip = row.gameObject.AddComponent<Image>();
            strip.color = new Color(0.97f, 0.97f, 0.98f, 1f);
            strip.raycastTarget = false;
            HorizontalLayoutGroup h = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            h.childAlignment = TextAnchor.MiddleCenter;
            h.spacing = height * 0.7f;
            int pad = Mathf.RoundToInt(height * 0.3f);
            h.padding = new RectOffset(pad, pad, pad, pad);
            h.childControlWidth = h.childControlHeight = true;
            h.childForceExpandWidth = h.childForceExpandHeight = false;
            foreach (var (name, sprite) in logos)
            {
                RectTransform r = Rect(name, row);
                Image im = r.gameObject.AddComponent<Image>();
                im.sprite = sprite;
                im.preserveAspect = true;
                im.raycastTarget = false;
                float aspect = sprite.rect.height > 0f ? sprite.rect.width / sprite.rect.height : 1f;
                LayoutElement le = r.gameObject.AddComponent<LayoutElement>();
                le.preferredHeight = height;
                le.preferredWidth = height * aspect;
                logoSizes.Add((le, new Vector2(le.preferredWidth, le.preferredHeight)));
            }
            logoInsets += h.padding.horizontal + h.spacing * Mathf.Max(0, logos.Count - 1);
        }

        // Narrow screens: the logos shrink to fit the panel's width rather
        // than overflow it. From the width set here, not a measured one, so it
        // doesn't depend on when Unity lays the panel out.
        private void FitLogos(float panelWidth)
        {
            float need = 0f;
            foreach (var (_, size) in logoSizes) need += size.x;
            float have = panelWidth - logoInsets;
            float s = need > 0f && have > 0f && need > have ? have / need : 1f;
            foreach (var (le, size) in logoSizes)
            {
                le.preferredWidth = size.x * s;
                le.preferredHeight = size.y * s;
            }
        }

        private static Scrollbar MakeScrollbar(RectTransform view, float width)
        {
            RectTransform track = Rect("Scrollbar", view);
            track.anchorMin = new Vector2(1f, 0f);
            track.anchorMax = new Vector2(1f, 1f);
            track.pivot = new Vector2(1f, 0.5f);
            track.sizeDelta = new Vector2(width, -16f);
            track.anchoredPosition = new Vector2(-6f, 0f);
            track.gameObject.AddComponent<Image>().color = new Color(1f, 1f, 1f, 0.06f);
            Scrollbar bar = track.gameObject.AddComponent<Scrollbar>();
            bar.direction = Scrollbar.Direction.BottomToTop;
            RectTransform area = Rect("Sliding Area", track);
            Fill(area, 0f, 0f, 0f, 0f);
            RectTransform handle = Rect("Handle", area);
            Fill(handle, 0f, 0f, 0f, 0f);
            Image h = handle.gameObject.AddComponent<Image>();
            h.color = new Color(0.55f, 0.8f, 1f, 0.55f);
            bar.handleRect = handle;
            bar.targetGraphic = h;
            return bar;
        }

        private static Text Label(RectTransform parent, Font font, string text, int size, FontStyle style, Color color)
        {
            RectTransform r = Rect("Text", parent);
            Text t = r.gameObject.AddComponent<Text>();
            t.font = font;
            t.fontSize = size;
            t.fontStyle = style;
            t.color = color;
            t.supportRichText = true;
            t.text = text;
            t.lineSpacing = 1.08f;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.alignment = TextAnchor.UpperLeft;
            t.raycastTarget = false;
            return t;
        }

        private static void Indented(RectTransform parent, Font font, string text, int size, float indent)
        {
            RectTransform wrap = Rect("Indent", parent);
            VerticalLayoutGroup v = wrap.gameObject.AddComponent<VerticalLayoutGroup>();
            v.padding = new RectOffset(Mathf.RoundToInt(indent), 0, 0, 0);
            v.childControlWidth = v.childControlHeight = true;
            v.childForceExpandWidth = true;
            v.childForceExpandHeight = false;
            Label(wrap, font, text, size, FontStyle.Normal, Body);
        }

        // A key and what it does, side by side.
        private static void Row(RectTransform parent, Font font, string key, string action, int size, float keyWidth)
        {
            RectTransform row = Rect("Row", parent);
            HorizontalLayoutGroup h = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            h.spacing = size * 0.8f;
            h.childControlWidth = h.childControlHeight = true;
            h.childForceExpandWidth = h.childForceExpandHeight = false;
            LayoutElement left = Label(row, font, key, size, FontStyle.Bold, Color.white).gameObject.AddComponent<LayoutElement>();
            left.minWidth = left.preferredWidth = keyWidth;
            left.flexibleWidth = 0f;
            LayoutElement right = Label(row, font, action, size, FontStyle.Normal, Body).gameObject.AddComponent<LayoutElement>();
            right.minWidth = right.preferredWidth = 0f;
            right.flexibleWidth = 1f;
        }

        private static RectTransform Halves(RectTransform parent)
        {
            RectTransform halves = Rect("Halves", parent);
            HorizontalLayoutGroup h = halves.gameObject.AddComponent<HorizontalLayoutGroup>();
            h.spacing = 44f;
            h.childControlWidth = h.childControlHeight = true;
            h.childForceExpandWidth = true;
            h.childForceExpandHeight = false;
            return halves;
        }

        private static RectTransform Half(RectTransform halves, float spacing)
        {
            RectTransform half = Rect("Half", halves);
            VerticalLayoutGroup v = half.gameObject.AddComponent<VerticalLayoutGroup>();
            v.spacing = spacing;
            v.childControlWidth = v.childControlHeight = true;
            v.childForceExpandWidth = true;
            v.childForceExpandHeight = false;
            LayoutElement le = half.gameObject.AddComponent<LayoutElement>();
            le.minWidth = le.preferredWidth = 0f;
            le.flexibleWidth = 1f;
            return half;
        }

        private static RectTransform Spacer(RectTransform parent, float height)
        {
            RectTransform r = Rect("Space", parent);
            r.gameObject.AddComponent<LayoutElement>().preferredHeight = height;
            return r;
        }

        private static void Rule(RectTransform parent)
        {
            RectTransform r = Rect("Rule", parent);
            r.gameObject.AddComponent<LayoutElement>().preferredHeight = 1.5f;
            Image im = r.gameObject.AddComponent<Image>();
            im.color = new Color(0.55f, 0.8f, 1f, 0.35f);
            im.raycastTarget = false;
        }

        private static RectTransform Rect(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = parent.gameObject.layer;
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            return rt;
        }

        // Stretches to the parent with insets (left, right, top, bottom
        // given as positive distances in).
        private static void Fill(RectTransform rt, float left, float right, float top, float bottom)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(left, bottom);
            rt.offsetMax = new Vector2(-right, -top);
        }

        // True while the credits or the controls are on screen, so camera and
        // swipe controls can leave the touches to the panel's scrolling.
        public static bool IsOpen => openCount > 0;
        private static int openCount;

        private void OnDisable() => openCount = Mathf.Max(0, openCount - 1);

        private void OnEnable()
        {
            openCount++;
            lastWidth = -1f;
            if (OnGrid) PlaceOnGrid();   // where the open menu is now
            if (scroll != null)
            {
                Canvas.ForceUpdateCanvases();
                scroll.verticalNormalizedPosition = 1f;   // open at the top
            }
        }

        // For the PauseMenu's Escape (Android's back button): closes the
        // credits (or the controls) if open, and says whether it did, so
        // Escape does nothing else then.
        public static bool TryClose(GameObject credits)
        {
            if (credits == null || !credits.activeInHierarchy) return false;
            credits.SetActive(false);
            return true;
        }

        private void Update()
        {
            // The panel's width follows the screen's (rotation, window size).
            if (canvasRect == null || panel == null) return;
            float w = Mathf.Min(maxWidth, canvasRect.rect.width - 2f * margin);
            if (!Mathf.Approximately(w, lastWidth))
            {
                lastWidth = w;
                panel.sizeDelta = new Vector2(w, panel.sizeDelta.y);
                FitLogos(w);
            }
            if (fitHeight && scroll != null)
            {
                // (in a Text's own place: it may grow past the Text, to 14 lines)
                float most = inPlace ? Mathf.Max(canvasRect.rect.height, messageSource.fontSize * 14f) : canvasRect.rect.height - 2f * margin;
                float h = Mathf.Min(most, scroll.content.rect.height + barHeight);
                if (Mathf.Abs(h - panel.sizeDelta.y) > 0.5f)
                    panel.sizeDelta = new Vector2(panel.sizeDelta.x, h);
            }
            else if (OnGrid && scroll != null)
            {
                float most = canvasRect.rect.height;
                float h = Mathf.Clamp(scroll.content.rect.height + barHeight, Mathf.Min(gridMinHeight, most), most);
                if (Mathf.Abs(h - panel.sizeDelta.y) > 0.5f)
                    panel.sizeDelta = new Vector2(panel.sizeDelta.x, h);
            }
        }

        public void Close()
        {
            // (a message: cleared where it was written, as clicking it did)
            if (messageSource != null) ErrorMessage.TryDismiss(messageSource);
            gameObject.SetActive(false);
        }
    }
}
