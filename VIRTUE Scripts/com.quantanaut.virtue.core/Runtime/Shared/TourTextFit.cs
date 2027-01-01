using UnityEngine;
using UnityEngine.UI;

namespace VirtueCore.Shared
{
    // Fits the tour text box's height to each scene's text. The box keeps its
    // bottom edge where the scene puts it; its top comes down by the body's
    // unused height, so it is never taller than the scene's own box, and the
    // body always has room for at least two lines. Text longer than the full
    // box is cut off as before. Recomputed when the body text or the screen
    // size changes.
    //
    // Works in world units from the live rects (the box's parts carry their
    // own scales in the scene), so it holds at any resolution. Attach with
    // TourTextFit.Attach(tourText, panel, title, body): the panel and the
    // title and body (their outermost rects under tourText) move together.
    public class TourTextFit : MonoBehaviour
    {
        private RectTransform panel, title, body;
        private Text bodyText, titleText;

        // the scene's own layout, restored before each fit
        private Vector2 panelSize, panelPos, titlePos, bodyPos;

        private string lastText;
        private Vector2Int lastScreen;

        public static TourTextFit Attach(GameObject tourText, Text titleText, Text bodyText)
        {
            if (tourText == null) return null;
            return Attach(tourText.transform.Find("Panel") as RectTransform, titleText, bodyText, tourText);
        }

        // The panel given directly; the title and body are moved by their
        // outermost rects under the panel's parent. host (default: the
        // panel) carries the component, so it runs while that is shown.
        public static TourTextFit Attach(RectTransform panel, Text titleText, Text bodyText, GameObject host = null)
        {
            if (panel == null || titleText == null || bodyText == null || panel.parent == null) return null;
            Transform root = panel.parent;
            var title = TopUnder(root, titleText.transform);
            var body = TopUnder(root, bodyText.transform);
            if (title == null || body == null || title == panel || body == panel) return null;
            if (host == null) host = panel.gameObject;

            var fit = host.GetComponent<TourTextFit>();
            if (fit == null) fit = host.AddComponent<TourTextFit>();
            fit.panel = panel; fit.title = title; fit.body = body; fit.bodyText = bodyText; fit.titleText = titleText;
            EventHud.Avoid(panel);   // (the event's HUD stays clear of the tour's text box)
            fit.panelSize = panel.sizeDelta; fit.panelPos = panel.anchoredPosition;
            fit.titlePos = title.anchoredPosition; fit.bodyPos = body.anchoredPosition;
            fit.lastText = null;
            return fit;
        }

        // the child of root that holds t
        private static RectTransform TopUnder(Transform root, Transform t)
        {
            while (t != null && t.parent != root) t = t.parent;
            return t as RectTransform;
        }

        private void LateUpdate()
        {
            if (bodyText == null) return;
            var screen = new Vector2Int(Screen.width, Screen.height);
            if (bodyText.text == lastText && screen == lastScreen) return;
            lastText = bodyText.text;
            lastScreen = screen;
            Fit();
        }

        public void Fit()
        {
            // back to the scene's layout, then measure in it
            panel.sizeDelta = panelSize; panel.anchoredPosition = panelPos;
            title.anchoredPosition = titlePos; body.anchoredPosition = bodyPos;
            Canvas.ForceUpdateCanvases();

            // world-space edges: the panel, the body's top, the title's top
            float panelTop = Edge(panel, true), panelBottom = Edge(panel, false);
            float bodyTop = Edge(bodyText.rectTransform, true);
            float titleTop = titleText != null ? Edge(titleText.rectTransform, true) : bodyTop;
            float scale = Mathf.Abs(bodyText.rectTransform.lossyScale.y);
            if (scale <= 0f) return;

            // above the body, its lines (at least two), and a margin below as
            // wide as the one above the title
            float lines = Mathf.Max(bodyText.preferredHeight, TwoLines()) * scale;
            float margin = Mathf.Max(0f, panelTop - titleTop);
            float needed = (panelTop - bodyTop) + lines + margin;
            float world = (panelTop - panelBottom) - needed;
            if (world <= 0f) return;
            // the panel gets shorter by that much, keeping its bottom edge
            float panelLocal = world / Mathf.Abs(panel.lossyScale.y);
            panel.sizeDelta = new Vector2(panelSize.x, panelSize.y - panelLocal);
            // (shrinking about the pivot lifts the bottom edge by pivot.y of it)
            panel.anchoredPosition = panelPos - new Vector2(0f, panel.pivot.y * world / ParentScale(panel));

            // title and body come down with the panel's top edge
            title.anchoredPosition = titlePos - new Vector2(0f, world / ParentScale(title));
            body.anchoredPosition = bodyPos - new Vector2(0f, world / ParentScale(body));
        }

        private float TwoLines()
        {
            var settings = bodyText.GetGenerationSettings(new Vector2(bodyText.rectTransform.rect.width, 0f));
            return bodyText.cachedTextGeneratorForLayout.GetPreferredHeight("A\nA", settings) / bodyText.pixelsPerUnit;
        }

        private static readonly Vector3[] corners = new Vector3[4];

        // top or bottom edge of a rect, in world units
        private static float Edge(RectTransform t, bool top)
        {
            t.GetWorldCorners(corners);       // bottom-left, top-left, top-right, bottom-right
            return top ? corners[1].y : corners[0].y;
        }

        private static float ParentScale(RectTransform t)
        {
            var p = t.parent;
            float s = p != null ? Mathf.Abs(p.lossyScale.y) : 1f;
            return s > 0f ? s : 1f;
        }
    }
}
