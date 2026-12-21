using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace VirtueCore.Shared
{
    // The menu panels' titles ("Tour Menu", "Settings Menu", ...) are
    // left-aligned in the scenes, with leading spaces as an indent, so they
    // sit off-centre in their panels. When a scene loads, each title is
    // stretched across its panel's width and centred. Done in code so the
    // scenes don't need editing. The side-menu buttons of the same names
    // (titles inside a Button) are already centred and left alone, and so is
    // a title whose parent isn't a panel at least as wide as the title.
    public static class MenuHeadings
    {
        private static readonly Regex Title = new Regex(@"^\s*(File|Tour|Settings|Model|Event|Camera) Menu\s*$");

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Init()
        {
            Apply();
            SceneManager.sceneLoaded += (s, m) => Apply();
        }

        private static void Apply()
        {
            foreach (var t in Object.FindObjectsByType<Text>(FindObjectsInactive.Include))
            {
                if (!Title.IsMatch(t.text ?? "")) continue;
                if (t.GetComponentInParent<Button>(true) != null) continue;
                var rect = t.transform as RectTransform;
                var panel = rect != null ? rect.parent as RectTransform : null;
                if (panel == null || panel.GetComponent<Image>() == null) continue;
                if (panel.rect.width + 0.5f < rect.rect.width) continue;

                t.text = t.text.Trim();
                t.alignment = t.alignment switch
                {
                    TextAnchor.UpperLeft or TextAnchor.UpperRight => TextAnchor.UpperCenter,
                    TextAnchor.LowerLeft or TextAnchor.LowerRight => TextAnchor.LowerCenter,
                    TextAnchor.MiddleLeft or TextAnchor.MiddleRight => TextAnchor.MiddleCenter,
                    _ => t.alignment
                };
                // full panel width, same vertical placement
                rect.anchorMin = new Vector2(0f, rect.anchorMin.y);
                rect.anchorMax = new Vector2(1f, rect.anchorMax.y);
                rect.pivot = new Vector2(0.5f, rect.pivot.y);
                rect.offsetMin = new Vector2(0f, rect.offsetMin.y);
                rect.offsetMax = new Vector2(0f, rect.offsetMax.y);

                // Another label on the title's line (Mobile's Model Menu has
                // the "Expand" slider label top left): centre the title in
                // the space beside it instead, so the two don't overlap.
                float left = 0f, right = 0f;
                Rect title = LocalRect(panel, rect, t.preferredWidth, t.preferredHeight, t.alignment);
                foreach (var other in panel.GetComponentsInChildren<Text>(true))
                {
                    if (other == t || other.GetComponentInParent<Button>(true) != null) continue;
                    if (string.IsNullOrWhiteSpace(other.text)) continue;
                    Rect r = LocalRect(panel, other.rectTransform, other.preferredWidth, other.preferredHeight, other.alignment);
                    // On the title's line: the text (not just its box) overlaps the
                    // title's by half the smaller height (the Settings panel's version
                    // line sits just under its title and doesn't count).
                    float shared = Mathf.Min(r.yMax, title.yMax) - Mathf.Max(r.yMin, title.yMin);
                    if (shared < 0.5f * Mathf.Min(r.height, title.height)) continue;
                    if (r.xMax <= title.xMin || r.xMin >= title.xMax) continue;     // no overlap
                    float pad = t.fontSize * 0.4f;
                    if (r.center.x < panel.rect.center.x)
                        left = Mathf.Max(left, r.xMax - panel.rect.xMin + pad);
                    else
                        right = Mathf.Max(right, panel.rect.xMax - r.xMin + pad);
                }
                if (left > 0f || right > 0f)
                {
                    rect.offsetMin = new Vector2(left, rect.offsetMin.y);
                    rect.offsetMax = new Vector2(-right, rect.offsetMax.y);
                }
            }
        }

        // The part of `rt` its text actually covers (preferred size, placed
        // by the alignment), in `panel`'s local coordinates.
        private static Rect LocalRect(RectTransform panel, RectTransform rt, float textWidth, float textHeight, TextAnchor alignment)
        {
            var corners = new Vector3[4];
            rt.GetWorldCorners(corners);
            Vector3 a = panel.InverseTransformPoint(corners[0]), b = panel.InverseTransformPoint(corners[2]);
            float xMin = Mathf.Min(a.x, b.x), xMax = Mathf.Max(a.x, b.x);
            float yMin = Mathf.Min(a.y, b.y), yMax = Mathf.Max(a.y, b.y);
            float scale = rt.rect.width > 0f ? (xMax - xMin) / rt.rect.width : 1f;
            float w = Mathf.Min(xMax - xMin, textWidth * scale);
            float scaleY = rt.rect.height > 0f ? (yMax - yMin) / rt.rect.height : 1f;
            float h = Mathf.Min(yMax - yMin, textHeight * scaleY);
            switch (alignment)
            {
                case TextAnchor.UpperLeft: case TextAnchor.UpperCenter: case TextAnchor.UpperRight:
                    yMin = yMax - h; break;
                case TextAnchor.LowerLeft: case TextAnchor.LowerCenter: case TextAnchor.LowerRight:
                    yMax = yMin + h; break;
                default:
                    float m = (yMin + yMax) * 0.5f; yMin = m - h * 0.5f; yMax = m + h * 0.5f; break;
            }
            switch (alignment)
            {
                case TextAnchor.UpperLeft: case TextAnchor.MiddleLeft: case TextAnchor.LowerLeft:
                    xMax = xMin + w; break;
                case TextAnchor.UpperRight: case TextAnchor.MiddleRight: case TextAnchor.LowerRight:
                    xMin = xMax - w; break;
                default:
                    float c = (xMin + xMax) * 0.5f; xMin = c - w * 0.5f; xMax = c + w * 0.5f; break;
            }
            return Rect.MinMaxRect(xMin, yMin, xMax, yMax);
        }
    }
}
