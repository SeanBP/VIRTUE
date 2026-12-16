using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace VirtueCore.Shared
{
    // Lays out the Desktop and Lite settings menus at run time (the scenes
    // stay as they are). The menu is anchored at its bottom-right corner and
    // so are its controls. From the bottom up:
    //   - the data-folder row (DataFolderPanel, installed first);
    //   - the scene's grid of buttons on the right (Manual/Reset,
    //     Controls/Credits, fullscreen), and on the left the sliders, sharing
    //     the grid's height between them, each with its caption under it;
    //   - the version, centred under the title;
    //   - the title, across the top.
    public static class SettingsMenuLayout
    {
        private const float Margin = 7.5f, Gap = 3f, VersionRow = 16f, TitleRow = 30f;

        public static void Arrange(RectTransform menu)
        {
            if (menu == null) return;

            float bottom = float.MaxValue, top = float.MinValue, gridLeft = 0f;
            var sliders = new List<Slider>();
            foreach (RectTransform child in menu)
            {
                if (!child.gameObject.activeSelf || child.name == "Data Folder") continue;
                if (child.GetComponent<Slider>() is Slider slider) { sliders.Add(slider); continue; }
                if (child.GetComponent<Selectable>() == null) continue;
                float y = child.anchoredPosition.y, h = child.sizeDelta.y;
                bottom = Mathf.Min(bottom, y - h / 2f);
                top = Mathf.Max(top, y + h / 2f);
                gridLeft = Mathf.Min(gridLeft, child.anchoredPosition.x - child.sizeDelta.x / 2f);
            }
            if (bottom > top) return;   // no grid of buttons: not the menu this expects

            // The sliders, top to bottom as in the scene, in the column left
            // of the grid.
            sliders.Sort((a, b) => ((RectTransform)b.transform).anchoredPosition.y
                                   .CompareTo(((RectTransform)a.transform).anchoredPosition.y));
            float width = menu.rect.width;
            float columnX = (-width + Margin + gridLeft) / 2f;
            float block = sliders.Count > 0 ? (top - bottom) / sliders.Count : 0f;
            for (int i = 0; i < sliders.Count; i++)
                PlaceSlider(sliders[i], columnX, top - i * block, block);

            Text version = Stretch(menu.Find("Version"), top + Gap + VersionRow / 2f, VersionRow);
            float titleBottom = top + Gap + (version != null ? VersionRow : 0f);
            Stretch(menu.Find("Menu Text"), titleBottom + TitleRow / 2f, TitleRow);
            menu.sizeDelta = new Vector2(menu.sizeDelta.x, titleBottom + TitleRow + 2f);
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
    }
}
