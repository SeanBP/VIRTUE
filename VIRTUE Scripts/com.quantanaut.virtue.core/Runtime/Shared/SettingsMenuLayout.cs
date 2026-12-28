using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace VirtueCore.Shared
{
    // Lays out the Desktop and Lite settings menus at run time (the scenes
    // stay as they are). The menu is anchored at its bottom-right corner and
    // so are its controls. From the bottom up:
    //   - the grid of buttons on the right (Manual/Reset, Controls/Credits,
    //     fullscreen, and any added by SettingsMenuButton), and on the left
    //     the sliders, one to a row of the grid from the top, each with its
    //     caption to its left (SliderRow);
    //   - the version, then the title across the top.
    // Given the navigation menu beside it, the menu is made as tall as it,
    // less any whole rows it would leave empty, and moved level with its
    // bottom, so its edges and its rows of buttons line up with the
    // navigation menu's (both use 30-unit rows).
    public static class SettingsMenuLayout
    {
        private const float Margin = 7.5f, VersionRow = 16f, TitleRow = 30f, TopMargin = 2f, NavRow = 30f;
        private const float SliderWidth = 100f, MinCaptionWidth = 60f;

        // Returns how far the menu was moved up (to save with its position).
        // `topLeft`, if given (Desktop's tour name), takes the left of the
        // grid's top row, and the sliders start a row lower. An inactive
        // "Version" takes no row.
        // With placeSliders false, everything stays where it was put (Desktop
        // and Lite's settings menu, laid out by their FileMenu): the menu is
        // only made as wide as its controls and `topLeft` (and its margins),
        // then given its title and height and levelled as below.
        public static float Arrange(RectTransform menu, RectTransform matchTo = null, RectTransform topLeft = null,
                                    bool placeSliders = true)
        {
            if (menu == null) return 0f;

            float bottom = float.MaxValue, top = float.MinValue, gridLeft = 0f;
            var sliders = new List<Slider>();
            foreach (RectTransform child in menu)
            {
                if (!child.gameObject.activeSelf) continue;
                if (child.GetComponent<Slider>() is Slider slider) { sliders.Add(slider); continue; }
                if (child.GetComponent<Selectable>() == null) continue;
                float y = child.anchoredPosition.y, h = child.sizeDelta.y;
                bottom = Mathf.Min(bottom, y - h / 2f);
                top = Mathf.Max(top, y + h / 2f);
                gridLeft = Mathf.Min(gridLeft, child.anchoredPosition.x - child.sizeDelta.x / 2f);
            }
            if (bottom > top) return 0f;   // no grid of buttons: not the menu this expects

            if (!placeSliders)
            {
                float left = gridLeft;
                foreach (Slider s in sliders)
                {
                    var rt = (RectTransform)s.transform;
                    top = Mathf.Max(top, rt.anchoredPosition.y + NavRow / 2f);
                    left = Mathf.Min(left, rt.anchoredPosition.x - rt.pivot.x * rt.sizeDelta.x);
                    if (SliderRow.CaptionOf(s) is Text t && t.gameObject.activeSelf)
                        left = Mathf.Min(left, rt.anchoredPosition.x - rt.pivot.x * rt.sizeDelta.x
                                               + ((RectTransform)t.transform).anchoredPosition.x - ((RectTransform)t.transform).sizeDelta.x);
                }
                if (topLeft != null)
                {
                    // Its row's top (the name's box may be shorter than a row).
                    top = Mathf.Max(top, topLeft.anchoredPosition.y + (0.5f - topLeft.pivot.y) * topLeft.sizeDelta.y + NavRow / 2f);
                    left = Mathf.Min(left, topLeft.anchoredPosition.x - topLeft.pivot.x * topLeft.sizeDelta.x);
                }
                // Keep the right edge (the controls are anchored to it).
                float width = Margin - left;
                float grow = width - menu.sizeDelta.x;
                menu.sizeDelta = new Vector2(width, menu.sizeDelta.y);
                menu.anchoredPosition -= new Vector2(grow * (1f - menu.pivot.x) * menu.localScale.x, 0f);
                sliders.Clear();
            }

            // The sliders, top to bottom as in the scene, left of the grid, one
            // to a row of it from the top row down (as the camera menu's),
            // each with its caption to its left (SliderRow). The menu widens
            // leftwards to fit them; the grid grows down if they need more rows.
            sliders.Sort((a, b) => ((RectTransform)b.transform).anchoredPosition.y
                                   .CompareTo(((RectTransform)a.transform).anchoredPosition.y));
            int skip = topLeft != null ? 1 : 0;
            if (sliders.Count > 0)
            {
                float rows = Mathf.Round((top - bottom) / NavRow);
                if (sliders.Count + skip > rows) top = bottom + (sliders.Count + skip) * NavRow;
                float sliderRight = gridLeft - 2f * SliderRow.Gap;
                float sliderLeft = sliderRight - SliderWidth;
                // The caption column as wide as its longest caption.
                float captionWidth = MinCaptionWidth;
                foreach (Slider s in sliders)
                    if (SliderRow.CaptionOf(s) is Text t)
                        captionWidth = Mathf.Max(captionWidth, t.preferredWidth * t.transform.localScale.x + 4f);
                float captionLeft = sliderLeft - SliderRow.Gap - captionWidth;
                float newWidth = Margin - captionLeft;
                if (newWidth > menu.sizeDelta.x)
                {
                    // Keep the right edge (the controls are anchored to it).
                    float grow = newWidth - menu.sizeDelta.x;
                    menu.sizeDelta = new Vector2(newWidth, menu.sizeDelta.y);
                    menu.anchoredPosition -= new Vector2(grow * (1f - menu.pivot.x), 0f);
                }
                for (int i = 0; i < sliders.Count; i++)
                {
                    Text caption = SliderRow.CaptionOf(sliders[i]);
                    SliderRow.Place(sliders[i], sliderLeft, sliderRight, top - NavRow / 2f - (i + skip) * NavRow, caption, captionLeft);
                }
                if (topLeft != null)
                {
                    topLeft.anchorMin = topLeft.anchorMax = new Vector2(1f, 0f);
                    topLeft.pivot = new Vector2(0f, 0.5f);
                    topLeft.sizeDelta = new Vector2(sliderRight - captionLeft, NavRow);
                    topLeft.anchoredPosition = new Vector2(captionLeft, top - NavRow / 2f);
                }
            }

            // Above the grid: the title across the top, the version under it.
            Transform version = menu.Find("Version");
            bool hasVersion = version != null && version.gameObject.activeSelf;
            float menuHeight = top + (hasVersion ? VersionRow : 0f) + TitleRow + TopMargin;
            Transform parent = menu.parent;
            float matchBottom = 0f;
            if (matchTo != null && parent != null)
            {
                var corners = new Vector3[4];
                matchTo.GetWorldCorners(corners);
                matchBottom = parent.InverseTransformPoint(corners[0]).y;
                float matchTop = parent.InverseTransformPoint(corners[1]).y;
                float matchHeight = (matchTop - matchBottom) / menu.localScale.y;
                // No taller than it needs: whole rows it would leave empty are
                // dropped, so its top stays on a row line of the navigation menu.
                while (matchHeight - NavRow >= menuHeight) matchHeight -= NavRow;
                menuHeight = matchHeight;
            }
            float above = menuHeight - top;
            float titleHeight = Mathf.Min(TitleRow, above * 0.65f);
            // Without a version line, the title takes the row right above the
            // grid (as the other menus' titles), not the top of the room left.
            float titleY = !hasVersion && above >= TitleRow ? top + TitleRow / 2f
                         : menuHeight - TopMargin - titleHeight / 2f;
            Stretch(menu.Find("Menu Text"), titleY, titleHeight);
            float versionTop = titleY - titleHeight / 2f;
            if (hasVersion) Stretch(version, (versionTop + top) / 2f, Mathf.Min(VersionRow, versionTop - top));
            menu.sizeDelta = new Vector2(menu.sizeDelta.x, menuHeight);

            // Level with the navigation menu: move the menu so its bottom
            // edge is on the navigation menu's (then the tops match too).
            if (matchTo != null && parent != null)
            {
                var corners = new Vector3[4];
                menu.GetWorldCorners(corners);
                float shift = matchBottom - parent.InverseTransformPoint(corners[0]).y;
                menu.anchoredPosition += new Vector2(0f, shift);
                return shift;
            }
            return 0f;
        }

        // Makes another menu (its controls anchored at its bottom, as in the
        // event menu) exactly as tall as matchTo and level with it, its title
        // ("Menu Text") centred in the space above its controls. Returns how
        // far the menu was moved up (to save with its position).
        public static float MatchHeight(RectTransform menu, RectTransform matchTo)
        {
            if (menu == null || matchTo == null || menu.parent == null) return 0f;

            float top = float.MinValue;
            foreach (RectTransform child in menu)
            {
                if (!child.gameObject.activeSelf || child.GetComponent<Selectable>() == null) continue;
                top = Mathf.Max(top, child.anchoredPosition.y + (1f - child.pivot.y) * child.sizeDelta.y * child.localScale.y);
            }
            if (top == float.MinValue) return 0f;

            Transform parent = menu.parent;
            var corners = new Vector3[4];
            matchTo.GetWorldCorners(corners);
            float matchBottom = parent.InverseTransformPoint(corners[0]).y;
            float matchTop = parent.InverseTransformPoint(corners[1]).y;
            float menuHeight = (matchTop - matchBottom) / menu.localScale.y;
            if (menuHeight <= top) return 0f;   // it wouldn't fit: leave it
            menu.sizeDelta = new Vector2(menu.sizeDelta.x, menuHeight);

            if (menu.Find("Menu Text") is RectTransform title)
                title.anchoredPosition = new Vector2(title.anchoredPosition.x, (top + menuHeight) / 2f);

            menu.GetWorldCorners(corners);
            float shift = matchBottom - parent.InverseTransformPoint(corners[0]).y;
            menu.anchoredPosition += new Vector2(0f, shift);
            return shift;
        }

        // A slider and its caption in a block `height` tall whose top is at
        // `blockTop`: the slider in the upper part, the caption under it.
        private static void PlaceSlider(Slider slider, float x, float blockTop, float height)
        {
            var rt = (RectTransform)slider.transform;
            float sh = Mathf.Min(20f, height * 0.47f), lh = height - sh;
            rt.anchoredPosition = new Vector2(x, blockTop - sh / 2f);
            rt.sizeDelta = new Vector2(rt.sizeDelta.x, sh);

            // A round handle as tall as the slider, and the track's ends
            // inset by half of it, as the scene has them at full size.
            if (slider.handleRect != null)
            {
                slider.handleRect.sizeDelta = new Vector2(sh, slider.handleRect.sizeDelta.y);
                if (slider.handleRect.parent is RectTransform slide)
                    slide.sizeDelta = new Vector2(-sh, slide.sizeDelta.y);
            }
            if (slider.fillRect != null && slider.fillRect.parent is RectTransform fill)
            {
                fill.anchoredPosition = new Vector2(-sh / 4f, fill.anchoredPosition.y);
                fill.sizeDelta = new Vector2(-sh, fill.sizeDelta.y);
            }

            foreach (Transform child in rt)
            {
                Text caption = child.GetComponent<Text>();
                if (caption == null) continue;
                var c = (RectTransform)child;
                c.anchoredPosition = new Vector2(c.anchoredPosition.x, -(sh + lh / 2f));
                c.sizeDelta = new Vector2(c.sizeDelta.x, lh);
                caption.fontSize = Mathf.Min(caption.fontSize, Mathf.RoundToInt(lh * 0.8f));
                caption.verticalOverflow = VerticalWrapMode.Overflow;
                caption.horizontalOverflow = HorizontalWrapMode.Overflow;
            }
        }

        // A slider in one cell of a menu's grid, `width` wide and `height`
        // tall from `bottom` up, centred on `x` (all in the menu's units): the
        // slider along the bottom of the cell, its caption (its child "Text")
        // above it. The model menus' Expand slider.
        public static void PlaceSliderInCell(Slider slider, float x, float bottom, float width, float height)
        {
            if (slider == null) return;
            var rt = (RectTransform)slider.transform;
            rt.sizeDelta = new Vector2(width, rt.sizeDelta.y);
            PlaceSlider(slider, x, bottom + height, height);
            float sliderHeight = rt.sizeDelta.y, rest = height - sliderHeight;
            rt.anchoredPosition = new Vector2(x, bottom + sliderHeight / 2f);
            if (rt.Find("Text") is RectTransform caption)
            {
                caption.gameObject.SetActive(true);
                caption.anchorMin = caption.anchorMax = caption.pivot = new Vector2(0.5f, 0.5f);
                caption.anchoredPosition = new Vector2(0f, (sliderHeight + rest) / 2f);
                caption.sizeDelta = new Vector2(width, rest);
                if (caption.GetComponent<Text>() is Text text)
                {
                    text.alignment = TextAnchor.MiddleCenter;
                    text.fontSize = Mathf.RoundToInt(rest * 0.75f);
                }
            }
        }

        // Spreads a text across the menu (inside its margins), centred on `y`.
        private static Text Stretch(Transform t, float y, float height)
        {
            if (!(t is RectTransform rt)) return null;
            rt.anchorMin = new Vector2(0f, 0f);
            rt.anchorMax = new Vector2(1f, 0f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(-2f * Margin, height);
            rt.anchoredPosition = new Vector2(0f, y);
            Text text = rt.GetComponent<Text>();
            if (text != null)
            {
                text.alignment = TextAnchor.MiddleCenter;
                text.verticalOverflow = VerticalWrapMode.Overflow;
            }
            return text;
        }

        // Hides a menu item and closes up its row: what was above it comes
        // down a row and the menu is a row shorter, its bottom edge where it
        // was (whatever the menu's pivot and its items' anchors). Returns how
        // far the menu itself moved (to add to its saved position).
        public static Vector2 RemoveRow(RectTransform item)
        {
            if (item == null || !(item.parent is RectTransform menu)) return Vector2.zero;
            float row = item.rect.height, y = item.localPosition.y;
            item.gameObject.SetActive(false);

            var places = new List<(RectTransform rt, Vector3 local)>();
            foreach (RectTransform child in menu)
                if (child != item && child.anchorMin.y == child.anchorMax.y)   // (not the stretched panel)
                    places.Add((child, child.localPosition));

            // The pivot comes down this far in the menu's own units, and its
            // place in the parent's (the menu may be scaled: 4.8 in Desktop
            // and Lite), so the bottom edge stays where it was.
            Vector2 local = new Vector2(0f, -menu.pivot.y * row);
            Vector2 move = local * menu.localScale.y;
            menu.sizeDelta -= new Vector2(0f, row);
            menu.anchoredPosition += move;
            // The menu's pivot (the children's origin) came down by `local`.
            foreach (var (rt, l) in places)
            {
                Vector3 p = l - (Vector3)local;
                if (l.y > y + 1f) p.y -= row;
                rt.localPosition = p;
            }
            return move;
        }
    }
}
