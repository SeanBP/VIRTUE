using UnityEngine;
using UnityEngine.UI;

namespace VirtueCore.Shared
{
    // Tour menu helpers, done in code so the scenes don't have to change:
    // the Previous/Next Scene buttons become two arrow buttons side by side,
    // and small play/pause icons are drawn without needing font glyphs
    // (the built-in font has no arrows, and font fallback differs between
    // Windows, macOS, Linux and Android).
    public static class TourArrowButtons
    {
        // Puts previous and next side by side in next's row, each a little
        // under half the old width, with their labels swapped for a left and
        // a right arrow. Their click events are left as they are.
        public static void Arrange(RectTransform previous, RectTransform next, Sprite arrow, Color ink, float gap = 4f)
        {
            Vector2 centre = next.anchoredPosition;
            Vector2 size = next.sizeDelta;
            float half = (size.x - gap) / 2f;
            float shift = (half + gap) / 2f;

            Place(previous, centre - new Vector2(shift, 0f), new Vector2(half, size.y));
            Place(next, centre + new Vector2(shift, 0f), new Vector2(half, size.y));

            float icon = Mathf.Round(size.y * 0.45f);
            AddIcon(previous, arrow, ink, icon, Vector2.zero, flip: true);
            AddIcon(next, arrow, ink, icon, Vector2.zero, flip: false);
        }

        private static void Place(RectTransform button, Vector2 position, Vector2 size)
        {
            button.anchoredPosition = position;
            button.sizeDelta = size;
            foreach (Text label in button.GetComponentsInChildren<Text>(true))
                label.gameObject.SetActive(false);
        }

        // A text button labelled with a word and the tour arrows' triangle
        // beside it (pointing left before the word, or right after it), the
        // pair centred in the button: the event menu's Previous and Next.
        // The label keeps its font and colour; the triangle is as big as the
        // tour arrows relative to the button.
        public static void LabelWithArrow(RectTransform button, string word, bool left, Sprite arrow)
        {
            if (button == null || arrow == null) return;
            Text label = button.GetComponentInChildren<Text>(true);
            if (label == null) return;
            label.text = word;
            label.alignment = TextAnchor.MiddleCenter;

            var labelRect = (RectTransform)label.transform;
            float textWidth = label.preferredWidth * labelRect.localScale.x;
            float icon = Mathf.Round(button.rect.height * 0.45f);
            float gap = icon * 0.4f;
            float group = icon + gap + textWidth;

            float iconX = left ? -group / 2f + icon / 2f : group / 2f - icon / 2f;
            float textX = left ? group / 2f - textWidth / 2f : -group / 2f + textWidth / 2f;
            labelRect.anchoredPosition = new Vector2(textX, labelRect.anchoredPosition.y);
            AddIcon(button, arrow, label.color, icon, new Vector2(iconX, 0f), flip: left);
        }

        // An icon image on a button, centred at `offset` from the button's
        // centre (or, with leftInset > 0, that far in from its left edge).
        public static Image AddIcon(RectTransform button, Sprite sprite, Color ink, float size, Vector2 offset,
                                    bool flip = false, float leftInset = 0f)
        {
            var go = new GameObject("Icon", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            go.transform.SetParent(button, false);
            var rect = (RectTransform)go.transform;
            rect.anchorMin = rect.anchorMax = leftInset > 0f ? new Vector2(0f, 0.5f) : new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = offset + new Vector2(leftInset, 0f);
            rect.sizeDelta = new Vector2(size, size);
            if (flip) rect.localScale = new Vector3(-1f, 1f, 1f);
            var image = go.GetComponent<Image>();
            image.sprite = sprite;
            image.color = ink;
            image.raycastTarget = false;
            return image;
        }

        // A right-pointing triangle (play / next) or pause bars, drawn into a
        // small white texture to be tinted by the Image colour.
        public static Sprite MakeIcon(bool pause)
        {
            const int n = 64;
            var tex = new Texture2D(n, n, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            var px = new Color32[n * n];
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    float fx = x + 0.5f, fy = y + 0.5f;
                    bool inside;
                    if (pause)
                        inside = fy >= 6 && fy <= 58 && ((fx >= 12 && fx <= 26) || (fx >= 38 && fx <= 52));
                    else
                        // Triangle (10,4) (10,60) (58,32).
                        inside = fx >= 10 && fx <= 58 && Mathf.Abs(fy - 32f) <= 28f * (58f - fx) / 48f;
                    px[y * n + x] = inside ? new Color32(255, 255, 255, 255) : new Color32(255, 255, 255, 0);
                }
            }
            tex.SetPixels32(px);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), 100f);
        }
    }
}
