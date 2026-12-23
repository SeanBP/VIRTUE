using UnityEngine;
using UnityEngine.UI;

namespace VirtueCore.Shared
{
    // The event menu's speed control: a caption ("Speed 1.0x") in one cell of
    // the menu's button grid and a slider in the cell beside it. The slider
    // scales the event file's own speed, from 0 (stopped) to Max times it.
    //
    // Made at run time (the scenes stay as they are) from a button of the
    // menu and an existing slider, so both look like the rest of the menus:
    // the caption is the button with its background and click removed, and
    // its text coloured like the menu's title; the slider is a copy of the
    // template, without its own caption, sized to one cell.
    public static class EventSpeedRow
    {
        public const float Max = 5f;

        public static string Caption(float scale) =>
            "Speed " + scale.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "x";

        // captionPos and sliderPos are anchored positions in the menu, in the
        // same terms as cellTemplate's (copies take its anchors and pivot).
        public static Slider Build(Button cellTemplate, Slider sliderTemplate, Graphic titleColour,
                                   Vector2 captionPos, Vector2 sliderPos, out Text caption)
        {
            caption = null;
            if (cellTemplate == null || sliderTemplate == null) return null;
            var cell = (RectTransform)cellTemplate.transform;
            Transform menu = cell.parent;

            caption = MakeCaption(cellTemplate, titleColour, captionPos, "Event Speed Caption");

            GameObject copy = Object.Instantiate(sliderTemplate.gameObject, menu, false);
            copy.name = "Event Speed";
            Slider slider = copy.GetComponent<Slider>();
            var rt = (RectTransform)copy.transform;

            // Only the track, fill and handle: the template's caption goes.
            Transform fillArea = slider.fillRect != null ? slider.fillRect.parent : null;
            Transform handleArea = slider.handleRect != null ? slider.handleRect.parent : null;
            for (int i = rt.childCount - 1; i >= 0; i--)
            {
                Transform child = rt.GetChild(i);
                if (child == fillArea || child == handleArea || child.name == "Background") continue;
                Object.DestroyImmediate(child.gameObject);
            }

            rt.anchorMin = cell.anchorMin;
            rt.anchorMax = cell.anchorMax;
            rt.pivot = cell.pivot;
            float width = cell.sizeDelta.x * cell.localScale.x / Mathf.Max(1e-6f, rt.localScale.x);
            rt.sizeDelta = new Vector2(width, rt.sizeDelta.y);
            rt.anchoredPosition = sliderPos;
            FitHandle(slider);

            slider.onValueChanged = new Slider.SliderEvent();
            slider.direction = Slider.Direction.LeftToRight;
            slider.wholeNumbers = false;
            slider.minValue = 0f;
            slider.maxValue = Max;
            slider.SetValueWithoutNotify(1f);
            slider.interactable = true;
            if (caption != null) caption.text = Caption(1f);
            return slider;
        }

        // A round handle as tall as the slider, at its own scale (Mobile's
        // scene has the handle scaled 2x, which made it twice that).
        public static void FitHandle(Slider slider)
        {
            if (slider == null || !(slider.handleRect is RectTransform handle)) return;
            var rt = (RectTransform)slider.transform;
            float area = handle.parent is RectTransform a && a.anchorMin.y == 0f && a.anchorMax.y == 1f ? a.sizeDelta.y : 0f;
            float height = rt.sizeDelta.y + area;
            handle.localScale = Vector3.one;
            handle.sizeDelta = new Vector2(height, 0f);
        }

        // A larger round handle (Mobile, for fingers) that stays inside the
        // slider's cell: `fraction` of the cell's height across, the handle's
        // travel (and the fill's end) inset by its radius at each end, so at
        // either end it sits flush with the track's ends, never past them.
        // The slider must be centered on `cell` and as wide as it, as the
        // grid's sliders are; the handle then never reaches a neighbour.
        public static void FitHandleToCell(Slider slider, RectTransform cell, float fraction = 0.85f)
        {
            if (slider == null || cell == null || !(slider.handleRect is RectTransform handle)) return;
            var rt = (RectTransform)slider.transform;
            float scale = Mathf.Max(1e-6f, rt.localScale.y);
            float d = Mathf.Min(cell.rect.height * cell.localScale.y / scale,
                                cell.rect.width * cell.localScale.x / Mathf.Max(1e-6f, rt.localScale.x));
            d *= fraction;
            handle.localScale = Vector3.one;
            if (handle.parent is RectTransform area)
            {
                bool tall = area.anchorMin.y == 0f && area.anchorMax.y == 1f;
                float areaHeight = tall ? rt.rect.height + area.sizeDelta.y : area.rect.height;
                handle.sizeDelta = new Vector2(d, d - areaHeight);
                area.offsetMin = new Vector2(d * 0.5f, area.offsetMin.y);
                area.offsetMax = new Vector2(-d * 0.5f, area.offsetMax.y);
            }
            if (slider.fillRect != null && slider.fillRect.parent is RectTransform fill)
            {
                // from the track's left end; its right end is then always
                // under the handle (within half a handle of its centre)
                fill.offsetMin = new Vector2(0f, fill.offsetMin.y);
                fill.offsetMax = new Vector2(-d * 0.5f, fill.offsetMax.y);
                slider.fillRect.offsetMin = new Vector2(0f, slider.fillRect.offsetMin.y);
                slider.fillRect.offsetMax = new Vector2(0f, slider.fillRect.offsetMax.y);
            }
        }

        // A caption in a cell of the menu's grid: a copy of cellTemplate with
        // its background and click removed, its text coloured like the title.
        public static Text MakeCaption(Button cellTemplate, Graphic titleColour, Vector2 pos, string name)
        {
            if (cellTemplate == null) return null;
            GameObject label = Object.Instantiate(cellTemplate.gameObject, cellTemplate.transform.parent, false);
            label.name = name;
            label.SetActive(true);
            Object.DestroyImmediate(label.GetComponent<Button>());
            foreach (Image image in label.GetComponents<Image>())
            {
                image.enabled = false;
                image.raycastTarget = false;
            }
            ((RectTransform)label.transform).anchoredPosition = pos;
            Text caption = label.GetComponentInChildren<Text>(true);
            if (caption != null)
            {
                caption.raycastTarget = false;
                if (titleColour != null) caption.color = titleColour.color;
            }
            return caption;
        }
    }
}
