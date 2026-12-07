using System;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;

namespace VirtueCore.Shared
{
    // The settings menu's data-folder row (see UserDataFolder): the folder,
    // and Browse (choose another), Open (show it in Explorer/Finder) and
    // Default (back to Documents/VIRTUE). Built at run time, so the scenes
    // don't change.
    public sealed class DataFolderPanel : MonoBehaviour
    {
        // The row's height, in the menu's own units.
        private const float RowHeight = 33f;

        private Text label;
        private Action changed;
        private Action<string> showError;
        private Task<FolderPicker.Result> picking;

        // Adds the row along the bottom of `menu`, a panel laid out from its
        // bottom-right corner (as the Desktop and Lite settings menus are):
        // the menu grows upward by a row and what's anchored to its bottom
        // moves up with it. The buttons are copies of `template`; the label
        // takes the style of the menu's "Version" text (or another text
        // directly in it). `changed` runs after the folder changes, and
        // `showError` shows a message.
        public static DataFolderPanel Install(RectTransform menu, Button template, Action changed, Action<string> showError)
        {
            if (menu == null || template == null) return null;
            if (menu.Find("Data Folder") != null) return menu.Find("Data Folder").GetComponent<DataFolderPanel>();

            Text style = null;
            Transform version = menu.Find("Version");
            if (version != null) style = version.GetComponent<Text>();
            if (style == null)
                foreach (Transform child in menu)
                    if ((style = child.GetComponent<Text>()) != null) break;
            Text buttonStyle = template.GetComponentInChildren<Text>(true);
            if (style == null) style = buttonStyle;

            foreach (Transform child in menu)
            {
                var rt = child as RectTransform;
                if (rt != null && rt.anchorMin.y == 0f && rt.anchorMax.y == 0f)
                    rt.anchoredPosition += new Vector2(0f, RowHeight);
            }
            menu.sizeDelta += new Vector2(0f, RowHeight);

            var row = new GameObject("Data Folder", typeof(RectTransform));
            var rowRect = (RectTransform)row.transform;
            rowRect.SetParent(menu, false);
            rowRect.anchorMin = Vector2.zero;
            rowRect.anchorMax = Vector2.one;
            rowRect.offsetMin = rowRect.offsetMax = Vector2.zero;
            DataFolderPanel panel = row.AddComponent<DataFolderPanel>();
            panel.changed = changed;
            panel.showError = showError;

            // Positions from the menu's bottom-right corner: the label under
            // the sliders on the left, the buttons under the right column
            // (together as wide as its grid of buttons), as far above the
            // menu's bottom edge as that grid is from its right edge.
            const float y = 20f, h = 24f, labelH = 28f;
            if (style != null)
            {
                var go = new GameObject("Folder", typeof(RectTransform), typeof(Text));
                Place(go, rowRect, -205f, y, LabelWidth, labelH);
                Text text = go.GetComponent<Text>();
                text.font = style.font;
                text.fontStyle = FontStyle.Normal;
                text.color = style.color;
                text.alignment = TextAnchor.MiddleLeft;
                // Two lines, never wrapped: the path is shortened to fit (UpdateLabel).
                text.horizontalOverflow = HorizontalWrapMode.Overflow;
                text.verticalOverflow = VerticalWrapMode.Overflow;
                text.resizeTextForBestFit = false;
                text.fontSize = Mathf.Max(1, Mathf.Min(Mathf.RoundToInt(style.fontSize * 0.8f), Mathf.FloorToInt(labelH / 2.4f)));
                text.raycastTarget = false;
                panel.label = text;
            }

            Text[] captions =
            {
                panel.AddButton(template, rowRect, "Browse", -116.5f, y, h, panel.Browse),
                panel.AddButton(template, rowRect, "Open", -72.5f, y, h, panel.Open),
                panel.AddButton(template, rowRect, "Default", -28.5f, y, h, panel.UseDefault)
            };
            SameFittingSize(captions);

            UserDataFolder.Changed += panel.UpdateLabel;
            panel.UpdateLabel();
            return panel;
        }

        private static RectTransform Place(GameObject go, RectTransform parent, float x, float y, float w, float h)
        {
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = rt.anchorMax = new Vector2(1f, 0f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(x, y);
            rt.sizeDelta = new Vector2(w, h);
            rt.localScale = Vector3.one;
            rt.localRotation = Quaternion.identity;
            return rt;
        }

        private const float ButtonWidth = 42f, LabelWidth = 124f;

        private Text AddButton(Button template, RectTransform parent, string caption, float x, float y, float h, Action click)
        {
            GameObject go = Instantiate(template.gameObject);
            go.name = caption;
            go.SetActive(true);
            Place(go, parent, x, y, ButtonWidth, h);
            Button button = go.GetComponent<Button>();
            button.onClick = new Button.ButtonClickedEvent();
            button.onClick.AddListener(() => click());
            Text text = go.GetComponentInChildren<Text>(true);
            if (text != null)
            {
                text.text = caption;
                text.resizeTextForBestFit = false;
                text.horizontalOverflow = HorizontalWrapMode.Overflow;
            }
            return text;
        }

        // One font size for all the captions: the largest (up to the
        // template's) at which each fits its button with a little room.
        private static void SameFittingSize(Text[] captions)
        {
            int size = int.MaxValue;
            foreach (Text t in captions) if (t != null) size = Mathf.Min(size, t.fontSize);
            if (size == int.MaxValue) return;
            for (; size > 4; size--)
            {
                bool fits = true;
                foreach (Text t in captions)
                {
                    if (t == null) continue;
                    t.fontSize = size;
                    float room = Mathf.Min(t.rectTransform.rect.width, ButtonWidth) - 6f;
                    if (t.preferredWidth > room) { fits = false; break; }
                }
                if (fits) break;
            }
            foreach (Text t in captions) if (t != null) t.fontSize = size;
        }

        // "Data folder:" and the path under it, shortened from the start
        // ("…/Documents/VIRTUE") if it's wider than the label.
        private void UpdateLabel()
        {
            if (label == null) return;
            string path = UserDataFolder.Folder;
            float room = label.rectTransform.rect.width > 1f ? label.rectTransform.rect.width : LabelWidth;
            string shown = path;
            label.text = shown;
            for (int cut = 1; cut < path.Length && label.preferredWidth > room; cut++)
            {
                // Three dots: the menu font may have no "…".
                shown = "..." + path.Substring(cut);
                label.text = shown;
            }
            label.text = "Data folder:\n" + shown;
        }

        private void Browse()
        {
            if (picking != null) return;
            picking = FolderPicker.PickAsync("Choose the VIRTUE data folder", UserDataFolder.Folder);
            Update();
        }

        private void Update()
        {
            if (picking == null || !picking.IsCompleted) return;
            FolderPicker.Result result = picking.Result;
            picking = null;
            if (result.Error != null)
            {
                showError?.Invoke("Couldn't choose a folder: " + result.Error);
                return;
            }
            if (string.IsNullOrEmpty(result.Folder)) return;
            try
            {
                UserDataFolder.Set(result.Folder);
                changed?.Invoke();
            }
            catch (Exception ex)
            {
                showError?.Invoke("Couldn't use " + result.Folder + ": " + ex.Message);
            }
        }

        private void Open()
        {
            string error = UserDataFolder.Open();
            if (error != null) showError?.Invoke(error);
            changed?.Invoke();
        }

        private void UseDefault()
        {
            if (UserDataFolder.IsDefault) return;
            UserDataFolder.ResetToDefault();
            changed?.Invoke();
        }

        private void OnDestroy()
        {
            UserDataFolder.Changed -= UpdateLabel;
        }
    }
}
