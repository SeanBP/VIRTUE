using UnityEngine;
using UnityEngine.UI;

namespace VirtueCore.Shared
{
    // The Desktop and Lite menus' sliders, all alike: each on a row of the
    // menus' 30-unit button grid (centred on it), 20 units tall, with a round
    // handle 24 across (the camera menu's) that stays inside the slider's own
    // rect at either end, so it never covers a caption or a button beside it.
    // A caption, if any, goes to its left on the same row, right-aligned.
    public static class SliderRow
    {
        public const float Height = 20f, Handle = 24f, Gap = 6f;

        // The handle's size and the track's ends, for a slider made like
        // Unity's default one (Background, Fill Area/Fill, Handle Slide
        // Area/Handle). The handle's centre runs from Handle/2 in from one end
        // to Handle/2 in from the other, and the fill ends under it.
        public static void Fit(Slider slider)
        {
            if (slider == null) return;
            var rt = (RectTransform)slider.transform;
            rt.sizeDelta = new Vector2(rt.sizeDelta.x, Height);

            if (slider.handleRect is RectTransform handle)
            {
                // The Slider stretches the handle over its area's height (it
                // sets the anchors itself), so its height is that plus this.
                float areaHeight = Height;
                if (handle.parent is RectTransform area && area != rt)
                {
                    area.anchoredPosition = Vector2.zero;
                    area.sizeDelta = new Vector2(-Handle, area.sizeDelta.y);
                    areaHeight = Height * (area.anchorMax.y - area.anchorMin.y) + area.sizeDelta.y;
                }
                handle.localScale = Vector3.one;
                handle.anchorMin = new Vector2(handle.anchorMin.x, 0f);
                handle.anchorMax = new Vector2(handle.anchorMax.x, 1f);
                handle.sizeDelta = new Vector2(Handle, Handle - areaHeight);
                handle.anchoredPosition = new Vector2(handle.anchoredPosition.x, 0f);
            }
            // The track from end to end of the slider.
            if (rt.Find("Background") is RectTransform track && track.anchorMin.x == 0f && track.anchorMax.x == 1f)
            {
                track.offsetMin = new Vector2(0f, track.offsetMin.y);
                track.offsetMax = new Vector2(0f, track.offsetMax.y);
            }
            // The fill reaches 5 past its anchors either side (Unity's default
            // fill), so its area starts 5 in: the fill's rounded end then lies
            // exactly on the track's (no second rim showing beside it). The
            // area is as long as the handle's travel, so the fill's other end
            // stays under the handle (within 2 of its centre) at every value.
            if (slider.fillRect != null && slider.fillRect.parent is RectTransform fill && fill != rt)
            {
                fill.offsetMin = new Vector2(5f, fill.offsetMin.y);
                fill.offsetMax = new Vector2(-(Handle - 5f), fill.offsetMax.y);
            }
        }

        // A slider from `left` to `right` on the row centred at `y` (all in
        // the slider's parent's units, as its anchoredPosition), fitted as
        // above, and its caption, if given, from captionLeft to Gap short of
        // the slider.
        public static void Place(Slider slider, float left, float right, float y, Text caption = null, float captionLeft = 0f)
        {
            if (slider == null) return;
            var rt = (RectTransform)slider.transform;
            Fit(slider);
            float width = Mathf.Max(right - left, Handle);
            rt.sizeDelta = new Vector2(width, Height);
            rt.anchoredPosition = new Vector2(left + width * rt.pivot.x, y + Height * (rt.pivot.y - 0.5f));
            if (caption == null) return;

            var c = (RectTransform)caption.transform;
            // In the slider's own terms: from its left edge, leftwards.
            c.anchorMin = c.anchorMax = new Vector2(0f, 0.5f);
            c.pivot = new Vector2(1f, 0.5f);
            c.localScale = Vector3.one;
            c.sizeDelta = new Vector2(Mathf.Max(left - Gap - captionLeft, 10f), 30f);
            c.anchoredPosition = new Vector2(-Gap, 0f);
            caption.alignment = TextAnchor.MiddleRight;
            caption.horizontalOverflow = HorizontalWrapMode.Overflow;
            caption.verticalOverflow = VerticalWrapMode.Overflow;
            caption.gameObject.SetActive(true);
        }

        // The slider's caption: its child Text named "Text", else its first.
        public static Text CaptionOf(Slider slider)
        {
            if (slider == null) return null;
            Text first = null;
            foreach (Transform child in slider.transform)
            {
                Text t = child.GetComponent<Text>();
                if (t == null) continue;
                if (child.name == "Text") return t;
                if (first == null) first = t;
            }
            return first;
        }
    }
}
