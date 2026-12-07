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
        private const float RowHeight = 30f;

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
            // the sliders on the left, the buttons under the right column.
            const float y = 17f, h = 24f;
            if (style != null)
            {
                var go = new GameObject("Folder", typeof(RectTransform), typeof(Text));
                var rt = Place(go, rowRect, -205f, y, 124f, h + 4f);
                Text text = go.GetComponent<Text>();
                text.font = style.font;
                text.fontStyle = FontStyle.Normal;
                text.color = style.color;
                text.alignment = TextAnchor.MiddleLeft;
                text.horizontalOverflow = HorizontalWrapMode.Wrap;
                text.verticalOverflow = VerticalWrapMode.Truncate;
                text.resizeTextForBestFit = true;
                text.resizeTextMaxSize = Mathf.Max(1, Mathf.RoundToInt(style.fontSize * 0.8f));
                text.resizeTextMinSize = Mathf.Max(1, style.fontSize / 3);
                text.fontSize = text.resizeTextMaxSize;
                text.raycastTarget = false;
                panel.label = text;
            }

            panel.AddButton(template, rowRect, "Browse", -116.5f, y, h, panel.Browse);
            panel.AddButton(template, rowRect, "Open", -72.5f, y, h, panel.Open);
            panel.AddButton(template, rowRect, "Default", -28.5f, y, h, panel.UseDefault);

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

        private void AddButton(Button template, RectTransform parent, string caption, float x, float y, float h, Action click)
        {
            GameObject go = Instantiate(template.gameObject);
            go.name = caption;
            go.SetActive(true);
            Place(go, parent, x, y, 42f, h);
            Button button = go.GetComponent<Button>();
            button.onClick = new Button.ButtonClickedEvent();
            button.onClick.AddListener(() => click());
            Text text = go.GetComponentInChildren<Text>(true);
            if (text != null)
            {
                text.text = caption;
                text.resizeTextForBestFit = true;
                text.resizeTextMaxSize = text.fontSize;
                text.resizeTextMinSize = Mathf.Max(1, text.fontSize / 3);
            }
        }

        private void UpdateLabel()
        {
            if (label != null) label.text = "Data folder:\n" + UserDataFolder.Folder;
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
