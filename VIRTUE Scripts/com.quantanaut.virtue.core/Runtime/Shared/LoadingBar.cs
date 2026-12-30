using UnityEngine;
using UnityEngine.UI;

namespace VirtueCore.Shared
{
    // A loading bar under a caption ("Loading files"), in place of "Loading events: 40%
    // complete" messages: made at run time beside a message text (the
    // loaders' errorText), in its font, size and colour, so the scenes stay
    // as they are. Show(label, fraction) fills it to fraction (0..1); a
    // negative fraction shows a block sliding to and fro, for steps whose
    // length isn't known (reading a file). Hide() removes it from view.
    public sealed class LoadingBar : MonoBehaviour
    {
        private Text caption;
        private RectTransform track, fill;
        private float fraction;
        private bool unknown;
        // (Toward: creeping on from fraction to creepTo over about creepSeconds)
        private float creepTo = -1f, creepSeconds, creepStart;
#if VIRTUE_DEV
        private int loggedStep = -2;
#endif

        // The bar beside `style` (made the first time).
        public static LoadingBar For(Text style)
        {
            if (style == null) return null;
            Transform parent = style.transform.parent;
            Transform old = parent != null ? parent.Find("Loading Bar") : null;
            if (old != null && old.TryGetComponent(out LoadingBar existing)) return existing;
            var go = new GameObject("Loading Bar", typeof(RectTransform));
            var bar = go.AddComponent<LoadingBar>();
            bar.Build(style);
            go.SetActive(false);
            return bar;
        }

        // Above everything else on screen (the menus, the file browser):
        // its own canvas layer, drawn last.
        private const int SortingOrder = 30000;

        // A tour loads its model and its event file under one bar: Range
        // maps what each step shows into its part of the bar (a step whose
        // length isn't known then holds at its start rather than sliding).
        private static float rangeFrom = 0f, rangeTo = 1f;
        public static void Range(float from, float to) { rangeFrom = Mathf.Clamp01(from); rangeTo = Mathf.Clamp01(to); }
        public static void ClearRange() => Range(0f, 1f);
        private static bool Ranged => rangeFrom > 0f || rangeTo < 1f;

        public void Show(string label, float fraction)
        {
            if (Ranged) fraction = rangeFrom + Mathf.Clamp01(fraction) * (rangeTo - rangeFrom);
            if (!gameObject.activeSelf)
            {
                gameObject.SetActive(true);
                // (Set once active: a nested canvas only takes these then.)
                Canvas layer = GetComponent<Canvas>();
                if (layer == null) layer = gameObject.AddComponent<Canvas>();
                layer.overrideSorting = true;
                layer.sortingOrder = SortingOrder;
            }
            if (caption != null && caption.text != label) caption.text = label;
#if VIRTUE_DEV
            // (each change of kind, and each twentieth of the bar it reaches)
            int step = fraction < 0f ? -1 : Mathf.FloorToInt(Mathf.Clamp01(fraction) * 20f);
            if (step != loggedStep)
            {
                loggedStep = step;
                Mark("show " + label + " " + (fraction < 0f ? "sliding" : fraction.ToString("F2")));
            }
#endif
            unknown = fraction < 0f;
            this.fraction = Mathf.Clamp01(fraction);
            creepTo = -1f;
            if (!unknown) SetFill(0f, this.fraction);
        }

        // For a step with no measure of its own, expected to take about
        // seconds: the bar creeps on from where it is toward 	o (most of
        // the way by then, never quite there) until the next Show.
        public void Toward(float to, float seconds)
        {
            if (!gameObject.activeSelf || unknown) return;
            if (Ranged) to = rangeFrom + Mathf.Clamp01(to) * (rangeTo - rangeFrom);
            if (to <= fraction) return;
            creepTo = to;
            creepSeconds = Mathf.Max(0.05f, seconds);
            creepStart = Time.unscaledTime;
        }

        public void Hide()
        {
#if VIRTUE_DEV
            if (gameObject.activeSelf) Mark("hide");
            loggedStep = -2;
#endif
            if (gameObject.activeSelf) gameObject.SetActive(false);
        }

        // Development builds: "[Bar] <s> <what>" in the log, s from the
        // app's start, and every frame over 100 ms while the bar shows,
        // with the fill it showed (for finding where it sits full).
        [System.Diagnostics.Conditional("VIRTUE_DEV")]
        public static void Mark(string what) =>
            Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[Bar] {0:F2} {1}", Time.realtimeSinceStartup, what));

        private void Update()
        {
#if VIRTUE_DEV
            float dt = Time.unscaledDeltaTime;
            if (dt > 0.1f) Mark(string.Format(System.Globalization.CultureInfo.InvariantCulture, "long frame {0:F0} ms at {1}", dt * 1000f, unknown ? "sliding" : fraction.ToString("F2")));
#endif
            if (!unknown)
            {
                if (creepTo > fraction)
                {
                    float s = Time.unscaledTime - creepStart;
                    SetFill(0f, fraction + (creepTo - fraction) * 0.9f * (1f - Mathf.Exp(-1.5f * s / creepSeconds)));
                }
                return;
            }
            // A third of the bar, sliding to and fro.
            float x = Mathf.PingPong(Time.unscaledTime * 0.8f, 1f) * (2f / 3f);
            SetFill(x, x + 1f / 3f);
        }

        private void SetFill(float from, float to)
        {
            if (fill == null) return;
            fill.anchorMin = new Vector2(from, 0f);
            fill.anchorMax = new Vector2(to, 1f);
            fill.offsetMin = fill.offsetMax = Vector2.zero;
        }

        private void Build(Text style)
        {
            var styleRect = (RectTransform)style.transform;
            var root = (RectTransform)transform;
            root.SetParent(styleRect.parent, false);
            root.anchorMin = styleRect.anchorMin;
            root.anchorMax = styleRect.anchorMax;
            root.pivot = new Vector2(0.5f, 1f);
            root.localScale = styleRect.localScale;
            float size = style.fontSize;
            float width = size * 16f, barHeight = Mathf.Round(size * 0.55f);
            root.sizeDelta = new Vector2(width, size * 1.4f + barHeight + size * 0.3f);
            // Where the message's text is (its middle line).
            Vector2 centre = styleRect.anchoredPosition +
                             new Vector2((0.5f - styleRect.pivot.x) * styleRect.rect.width, (0.5f - styleRect.pivot.y) * styleRect.rect.height);
            root.anchoredPosition = centre + new Vector2(0f, size * 0.7f);

            var captionRect = NewRect("Caption", root);
            captionRect.anchorMin = new Vector2(0f, 1f); captionRect.anchorMax = new Vector2(1f, 1f);
            captionRect.pivot = new Vector2(0.5f, 1f);
            captionRect.sizeDelta = new Vector2(0f, size * 1.4f);
            captionRect.anchoredPosition = Vector2.zero;
            caption = captionRect.gameObject.AddComponent<Text>();
            caption.font = style.font;
            caption.fontSize = style.fontSize;
            caption.fontStyle = style.fontStyle;
            caption.color = style.color;
            caption.alignment = TextAnchor.MiddleCenter;
            caption.horizontalOverflow = HorizontalWrapMode.Overflow;
            caption.raycastTarget = false;
            foreach (Shadow s in style.GetComponents<Shadow>())
            {
                Shadow copy = s is Outline ? captionRect.gameObject.AddComponent<Outline>() : captionRect.gameObject.AddComponent<Shadow>();
                copy.effectColor = s.effectColor;
                copy.effectDistance = s.effectDistance;
            }

            Color ink = style.color;
            track = NewRect("Track", root);
            track.anchorMin = new Vector2(0f, 0f); track.anchorMax = new Vector2(1f, 0f);
            track.pivot = new Vector2(0.5f, 0f);
            track.sizeDelta = new Vector2(0f, barHeight);
            track.anchoredPosition = Vector2.zero;
            var trackImage = track.gameObject.AddComponent<Image>();
            trackImage.color = new Color(0f, 0f, 0f, 0.55f);
            trackImage.raycastTarget = false;
            var border = track.gameObject.AddComponent<Outline>();
            border.effectColor = new Color(ink.r, ink.g, ink.b, 0.6f);
            border.effectDistance = new Vector2(1.5f, 1.5f);

            fill = NewRect("Fill", track);
            var fillImage = fill.gameObject.AddComponent<Image>();
            fillImage.color = new Color(ink.r, ink.g, ink.b, 0.9f);
            fillImage.raycastTarget = false;
            SetFill(0f, 0f);
        }

        private static RectTransform NewRect(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            return rt;
        }
    }
}
