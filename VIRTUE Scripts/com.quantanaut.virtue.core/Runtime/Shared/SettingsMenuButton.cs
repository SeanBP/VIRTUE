using UnityEngine;
using UnityEngine.UI;

namespace VirtueCore.Shared
{
    // Adds a button to the Desktop and Lite settings menus at run time, so
    // the scenes don't change: a copy of one of the menu's buttons (the
    // fullscreen one), in a new row of the grid just under it. The menu grows
    // by the row and what's anchored to its bottom moves up with it;
    // SettingsMenuLayout then lays the menu out around the taller grid.
    public static class SettingsMenuButton
    {
        // Returns the new button, named `name` and captioned `caption`, with
        // none of the template's click actions. `row` is the menu's row
        // spacing: 30 units on Desktop and Lite (the navigation menu's too),
        // 40 on Mobile. The menu's own position is left to the caller.
        public static Button Add(RectTransform menu, Button template, string name, string caption, float row = 30f)
        {
            if (menu == null || template == null) return null;
            Transform old = menu.Find(name);
            if (old != null) return old.GetComponent<Button>();

            var source = (RectTransform)template.transform;
            Vector2 place = source.anchoredPosition;
            foreach (Transform child in menu)
            {
                var rt = child as RectTransform;
                if (rt != null && rt.anchorMin.y == 0f && rt.anchorMax.y == 0f)
                    rt.anchoredPosition += new Vector2(0f, row);
            }
            menu.sizeDelta += new Vector2(0f, row);

            GameObject go = Object.Instantiate(template.gameObject, menu, false);
            go.name = name;
            go.SetActive(true);
            var b = (RectTransform)go.transform;
            b.anchoredPosition = place;
            Button button = go.GetComponent<Button>();
            button.onClick = new Button.ButtonClickedEvent();
            Text text = go.GetComponentInChildren<Text>(true);
            if (text != null) text.text = caption;
            return button;
        }
    }
}
