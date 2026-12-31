using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace VirtueCore.Shared
{
    // A file browser window in place of a file dropdown's list: a folder at a
    // time (folders first, then files), a back button and the folder's path,
    // and a search box that looks through every folder. Clicking the dropdown
    // opens it; picking a file sets the dropdown's value (or, for the file
    // already selected, calls `reselected`), so the loaders load it exactly
    // as they do from the dropdown.
    //
    // The entries are the dropdown's own: built-in files listed by their path
    // inside StreamingAssets ("BNL/EIC/ePIC") and the user's files by
    // their path inside the data folder (UserDataFolder), so a folder that is
    // in both shows both sets of files together. The user's files are marked.
    // On Mobile the window also adds files (Add File) and removes the ones
    // added (Remove, after asking); see AddedFiles. On Desktop and Lite its
    // bottom bar shows the data folder and changes it (DataFolder).
    //
    // Built in code from a button of the menu (rows, font, colours) and the
    // menu's panel (the window), so it matches the menus; the scenes stay as
    // they are. A row is only picked when the pointer is released without
    // having scrolled the list (the EventSystem's drag threshold, raised on
    // touch screens), so scrolling doesn't pick files by mistake.
    //
    // In VR the menus are small panels on the left controller, too short for
    // a list, so there the window gets a panel of its own (MakeWorldCanvas),
    // and has no search box: there's no keyboard to type with.
    public class FileBrowser : MonoBehaviour
    {
        // ---- Open browsers ----
        private static FileBrowser current;

        // While a browser is open, keys are for its search box: the menu's
        // shortcuts and movement should ignore them.
        public static bool IsOpen => current != null;

        // Closes the open browser, if any (Escape, or a menu sliding away).
        public static bool TryClose()
        {
            if (current == null) return false;
            current.Close();
            return true;
        }

        // ---- Attaching to a dropdown ----
        public sealed class Source
        {
            public TMP_Dropdown dropdown;
            public string title;                 // "Event Files"
            public Func<int, bool> isUser;       // entry index -> a user's file
            public Action<int> reselected;       // the selected entry picked again
            public Button style;                 // a button of the menu
            public Graphic panel;                // the menu's panel (window look)
            public Graphic titleColour;          // the menu's title (window text colour)
            public string userTag = "user";      // shown on the user's files
            // Optional: entry index -> its type, shown in italics ("scene", "tour").
            public Func<int, string> kind;
            // Optional: entry index -> its path in the browser ("CERN/LHC/ATLAS"),
            // in place of the dropdown's label (Mobile's labels drop the lab).
            public Func<int, string> path;
            // Optional: an Add File button in the window (Mobile), which
            // closes the window and calls this.
            public Action addFile;
            // Optional: a Remove button on the user's files, which asks first
            // and then calls this with the entry's index (Mobile).
            public Action<int> removeUser;

            // ---- A list of its own (the File menu: models, events and tours
            // together), in place of the dropdown's: then `dropdown` may be
            // null (the window takes its canvas from `style`), and `path`
            // gives every entry's place in the browser. ----
            // The number of entries.
            public Func<int> count;
            // A picked entry, in place of setting the dropdown's value.
            public Action<int> pick;
            // The entries shown as selected (bold), in place of the dropdown's value.
            public Func<int, bool> isSelected;

            internal int Count => count != null ? count() : dropdown != null ? dropdown.options.Count : 0;
            internal bool Selected(int i) => isSelected != null ? isSelected(i) : dropdown != null && dropdown.value == i;
            internal Component Anchor => dropdown != null ? dropdown : (Component)style;
        }

        private const string UserSuffix = " (user)";

        // ---- The data folder ----
        // Desktop and Lite: the window's bottom bar shows the data folder
        // (UserDataFolder), with Browse (choose another), Open (show it in
        // Explorer/Finder) and Default (back to Documents/VIRTUE). `changed`
        // runs after the folder changes (the loaders list their files again);
        // `showError` shows a message. Null (Mobile, VR): no bar.
        public sealed class FolderBar
        {
            public Action changed;
            public Action<string> showError;
        }

        public static FolderBar DataFolder;

        // Puts an invisible button over the dropdown that opens the browser,
        // so the dropdown's own list never opens.
        public static void Attach(Source source)
        {
            if (source == null || source.dropdown == null || source.style == null) return;
            var dropdownRect = (RectTransform)source.dropdown.transform;
            Transform old = dropdownRect.Find("File Browser Opener");
            if (old != null) Destroy(old.gameObject);

            var go = new GameObject("File Browser Opener", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Button));
            var rt = (RectTransform)go.transform;
            rt.SetParent(dropdownRect, false);
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
            rt.SetAsLastSibling();
            go.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0f);
            var button = go.GetComponent<Button>();
            button.transition = Selectable.Transition.None;
            button.onClick.AddListener(() => Open(source));
        }

        // startFolder: the folder to show (null: the selected file's folder).
        public static void Open(Source source, string startFolder = null)
        {
            TryClose();
            if (source.dropdown != null && source.dropdown.IsExpanded) source.dropdown.Hide();
            Canvas canvas = RootCanvas(source);
            if (canvas == null) return;
            bool world = canvas.renderMode == RenderMode.WorldSpace;
            float minRows = 0f;
            if (world) canvas = MakeWorldCanvas(canvas, source, out minRows);

            var go = new GameObject("File Browser", typeof(RectTransform));
            go.layer = canvas.gameObject.layer;
            go.transform.SetParent(canvas.transform, false);
            var browser = go.AddComponent<FileBrowser>();
            if (world) { browser.ownCanvas = canvas.gameObject; browser.worldMinRows = minRows; }
            browser.Build(source, (RectTransform)canvas.transform, startFolder);
            current = browser;
        }

        // A question in the browser's style, over everything else: the
        // message, a button that calls onYes, and Cancel (or Escape, or a
        // click outside) that does nothing.
        public static void Ask(Source style, string message, string yes, Action onYes)
        {
            Canvas canvas = RootCanvas(style);
            if (canvas == null) return;
            var go = new GameObject("File Browser Question", typeof(RectTransform));
            go.transform.SetParent(canvas.transform, false);
            var dialog = go.AddComponent<FileBrowser>();
            dialog.under = current;
            dialog.BuildQuestion(style, (RectTransform)canvas.transform, message, yes, onYes);
            current = dialog;
        }

        private static Canvas RootCanvas(Source source)
        {
            if (source == null || source.style == null) return null;
            Canvas parentCanvas = source.Anchor.GetComponentInParent<Canvas>();
            return parentCanvas != null ? parentCanvas.rootCanvas : null;
        }

        // ---- VR's panel ----
        // The window on the menus' own grid: their rows are one button apart
        // (the gap between buttons is in the button's sprite), with a sixth
        // of a row around them. As wide as the menu it opens from (at least
        // WorldWidth rows); as tall as the folder's rows need, up to
        // WorldRows of them (then the list scrolls), but never shorter than
        // the menu.
        private const float WorldWidth = 9f, WorldRows = 12f, WorldMargin = 1f / 6f;   // in rows
        private const float WorldTextPixels = 20f;   // the text's pixels per unit, so it's sharp up close

        private GameObject ownCanvas;   // VR's panel, which goes when the window does
        private bool InWorld => ownCanvas != null;
        // VR's window is as tall as its rows need (FitWorldHeight), from the
        // panel's top: at most the panel, at least the submenu it covers.
        private float worldMinRows;
        private RectTransform window, listView, listBar;
        private float listTop, listMax;

        // A panel the size of the window, beside the menu's own canvas, with
        // the same scale, facing the same way and taking the same pointers.
        // It takes the open submenu's place: its left and right edges and its
        // top (level with the navigation menu's top), growing downward, so
        // its rows line up with the navigation menu's buttons, which stay
        // uncovered and usable, and no part of the submenu shows beside it.
        // Where a VR panel goes on the menus' grid, in the menus' canvas's
        // units: the open submenu's left edge, top and width (VR's credits
        // and controls use it too: CreditsView).
        internal const float WorldPanelRows = WorldRows + 2f * WorldMargin, WorldPanelMinWidth = WorldWidth;

        internal static void MenuGridSpot(RectTransform from, RectTransform submenu, out float left, out float top, out float width) =>
            MenuGridSpot(from, submenu, out left, out top, out width, out _);

        // (and the submenu's height: a panel is never shorter, so no part of
        // the submenu shows under it)
        internal static void MenuGridSpot(RectTransform from, RectTransform submenu, out float left, out float top, out float width,
                                          out float height)
        {
            Rect r = submenu.rect;
            Vector3 lowLeft = from.InverseTransformPoint(submenu.TransformPoint(new Vector3(r.xMin, r.yMin, 0f)));
            Vector3 upRight = from.InverseTransformPoint(submenu.TransformPoint(new Vector3(r.xMax, r.yMax, 0f)));
            left = lowLeft.x;
            top = upRight.y;
            width = upRight.x - lowLeft.x;
            height = upRight.y - lowLeft.y;
        }

        // (minRows: the submenu's height in rows, the least the window's is)
        private static Canvas MakeWorldCanvas(Canvas menus, Source source, out float minRows)
        {
            var from = (RectTransform)menus.transform;
            var styleRect = (RectTransform)source.style.transform;
            float unit = styleRect.rect.height * styleRect.lossyScale.y / Mathf.Max(1e-6f, from.lossyScale.y);
            RectTransform submenu = source.panel != null ? source.panel.rectTransform : styleRect;
            MenuGridSpot(from, submenu, out float left, out float top, out float menuWidth, out float menuHeight);
            var size = new Vector2(Mathf.Max(unit * WorldWidth, menuWidth), unit * (WorldRows + 2f * WorldMargin));
            minRows = Mathf.Min(menuHeight / Mathf.Max(1e-6f, unit), WorldRows + 2f * WorldMargin);

            var go = new GameObject("File Browser Panel", typeof(RectTransform));
            go.layer = menus.gameObject.layer;
            var rt = (RectTransform)go.transform;
            rt.SetParent(from.parent, false);
            rt.localRotation = from.localRotation;
            rt.localScale = from.localScale;
            rt.sizeDelta = size;
            Vector3 centre = from.TransformPoint(new Vector3(left + size.x * 0.5f, top - size.y * 0.5f, 0f));
            rt.position = centre - from.forward * 0.001f;   // just in front of the menus
            var canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = menus.worldCamera;
            canvas.sortingLayerID = menus.sortingLayerID;
            canvas.sortingOrder = menus.sortingOrder + 100;
            go.AddComponent<CanvasScaler>().dynamicPixelsPerUnit = WorldTextPixels;
            foreach (BaseRaycaster raycaster in menus.GetComponents<BaseRaycaster>())
                go.AddComponent(raycaster.GetType());
            return canvas;
        }

        // ---- The window ----
        private Source source;
        private Text pathText;
        private Button backButton;
        private InputField search;
        private RectTransform content;
        private ScrollRect scroll;
        private string folder = "";
        private Sprite folderIcon, arrowIcon;
        private float row, gap, fontSize;
        private float margin, spacing;   // around the window's contents, and between rows
        private Font font;
        private Color rowInk, ink;
        private int savedDragThreshold = -1;

        private struct Item { public int index; public string label; public bool user; }
        private readonly List<Item> items = new List<Item>();

        // A question's browser underneath, if it was asked from one.
        private FileBrowser under;

        private void Close()
        {
            if (current == this) current = under != null ? under : null;
            if (savedDragThreshold >= 0 && EventSystem.current != null)
                EventSystem.current.pixelDragThreshold = savedDragThreshold;
            if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
            Destroy(gameObject);
        }

        private void OnDestroy()
        {
            if (current == this) current = under != null ? under : null;
            if (ownCanvas != null) Destroy(ownCanvas);
            if (folderIcon != null) Destroy(folderIcon.texture);
            if (arrowIcon != null) Destroy(arrowIcon.texture);
        }

        // Font, colours and row size from the menu's button and title.
        private void TakeStyle(Source src)
        {
            source = src;
            var styleRect = (RectTransform)src.style.transform;
            Text styleText = src.style.GetComponentInChildren<Text>(true);
            font = styleText != null ? styleText.font : Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            fontSize = styleText != null ? styleText.fontSize : 14;
            // (VR's menus draw their text large and scale it down.)
            if (styleText != null && InWorld) fontSize *= styleText.transform.localScale.x;
            rowInk = styleText != null ? styleText.color : Color.black;
            ink = src.titleColour != null ? src.titleColour.color : Color.white;
            row = styleRect.rect.height;
            gap = Mathf.Round(row * 0.15f);
            margin = InWorld ? row * WorldMargin : gap * 2f;
            spacing = InWorld ? 0f : gap;
        }

        // The dimmed canvas and a window on it, at most maxWidth by
        // maxHeight (in the style button's units), centred.
        private RectTransform MakeWindow(RectTransform canvas, float maxWidth, float maxHeight, out float width, out float height)
        {
            // The whole canvas: dims the view; a click outside the window
            // closes it. (Beside the window, not its parent, so clicks on the
            // window don't reach it.)
            var root = (RectTransform)transform;
            Stretch(root);
            if (!InWorld)   // (VR's canvas is only the window)
            {
                RectTransform dimRect = NewRect("Dim", root);
                Stretch(dimRect);
                var dim = dimRect.gameObject.AddComponent<Image>();
                dim.color = new Color(0f, 0f, 0f, 0.45f);
                var outside = dimRect.gameObject.AddComponent<Button>();
                outside.transition = Selectable.Transition.None;
                outside.onClick.AddListener(Close);
            }

            // The window, in the style button's units (its scale relative to
            // the canvas), so rows are the size of the menu's buttons.
            var styleRect = (RectTransform)source.style.transform;
            float scale = styleRect.lossyScale.x / Mathf.Max(1e-6f, canvas.lossyScale.x);
            Vector2 avail = canvas.rect.size / Mathf.Max(1e-6f, scale);
            width = InWorld ? avail.x : Mathf.Min(avail.x * 0.92f, maxWidth);
            height = InWorld ? avail.y : Mathf.Min(avail.y * 0.88f, maxHeight);
            RectTransform window = NewRect("Window", root);
            // (VR's from the panel's top, so its height can follow its rows)
            window.anchorMin = window.anchorMax = window.pivot = new Vector2(0.5f, InWorld ? 1f : 0.5f);
            window.anchoredPosition = Vector2.zero;
            window.sizeDelta = new Vector2(width, height);
            window.localScale = Vector3.one * scale;
            Image windowImage = window.gameObject.AddComponent<Image>();
            if (source.panel is Image panelImage)
            {
                windowImage.sprite = panelImage.sprite;
                windowImage.type = panelImage.type;
                windowImage.pixelsPerUnitMultiplier = panelImage.pixelsPerUnitMultiplier;
            }
            Color panelColour = source.panel != null ? source.panel.color : new Color(0.17f, 0.17f, 0.17f);
            panelColour.a = 1f;   // opaque: the menus behind mustn't show through
            windowImage.color = panelColour;
            return window;
        }

        private void BuildQuestion(Source src, RectTransform canvas, string message, string yes, Action onYes)
        {
            TakeStyle(src);
            float m = gap * 2f;
            float textHeight = row * 2.6f;
            RectTransform window = MakeWindow(canvas, row * 11f, m * 2f + textHeight + gap * 2f + row, out float width, out _);

            float y = -m;
            Text text = NewText("Message", window, message, fontSize, ink, TextAnchor.MiddleCenter);
            Place((RectTransform)text.transform, m, y, width - 2f * m, textHeight);
            y -= textHeight + gap * 2f;

            float buttonWidth = (width - 2f * m - gap * 2f) / 2f;
            Button cancel = NewButton("Cancel", window, "Cancel");
            Place((RectTransform)cancel.transform, m, y, buttonWidth, row);
            cancel.onClick.AddListener(Close);
            Button ok = NewButton("Yes", window, yes);
            Place((RectTransform)ok.transform, width - m - buttonWidth, y, buttonWidth, row);
            ok.onClick.AddListener(() => { Close(); onYes?.Invoke(); });
        }

        private void Build(Source src, RectTransform canvas, string startFolder)
        {
            TakeStyle(src);

            // Taps on a touch screen move a little: a few mm before a drag
            // starts, so a tap isn't taken for a scroll (or a scroll for a tap).
            if (EventSystem.current != null && Application.isMobilePlatform && Screen.dpi > 0f)
            {
                savedDragThreshold = EventSystem.current.pixelDragThreshold;
                EventSystem.current.pixelDragThreshold = Mathf.Max(savedDragThreshold, Mathf.RoundToInt(Screen.dpi * 0.1f));
            }

            int count = src.Count;
            for (int i = 0; i < count; i++)
            {
                string label = src.path != null ? src.path(i) : null;
                if (string.IsNullOrEmpty(label)) label = src.dropdown != null ? src.dropdown.options[i].text ?? "" : "";
                bool user = src.isUser != null && src.isUser(i);
                if (user && label.EndsWith(UserSuffix)) label = label.Substring(0, label.Length - UserSuffix.Length);
                items.Add(new Item { index = i, label = label, user = user });
            }

            RectTransform window = this.window = MakeWindow(canvas, row * 15f, row * 18f, out float width, out float height);

            float m = margin;
            float y = -m;

            // Title, Add File (if the edition adds files here) and Close.
            float closeWidth = row * 3f;
            float addWidth = src.addFile != null ? row * 3.5f : 0f;
            float titleWidth = width - 2f * m - closeWidth - gap - (addWidth > 0f ? addWidth + gap : 0f);
            Text title = NewText("Title", window, src.title, Mathf.Round(fontSize * 1.3f), ink, TextAnchor.MiddleLeft);
            Place((RectTransform)title.transform, m, y, titleWidth, row);
            // One line, smaller if need be ("Worlds" broke as "Worl/ds" on narrow portrait phones).
            // (Best fit off, or preferredWidth measures at its smallest size and it overflows.)
            title.resizeTextForBestFit = false;
            title.horizontalOverflow = HorizontalWrapMode.Overflow;
            while (title.fontSize > 8 && title.preferredWidth > titleWidth) title.fontSize--;
            if (src.addFile != null)
            {
                Button add = NewButton("Add File", window, "Add File");
                Place((RectTransform)add.transform, width - m - closeWidth - gap - addWidth, y, addWidth, row);
                Action addFile = src.addFile;
                add.onClick.AddListener(() => { Close(); addFile(); });
            }
            Button close = NewButton("Close", window, "Close");
            Place((RectTransform)close.transform, width - m - closeWidth, y, closeWidth, row);
            close.onClick.AddListener(Close);
            y -= row + spacing;

            // Back and the folder's path.
            arrowIcon = TourArrowButtons.MakeIcon(false);
            float backWidth = row * 3f;
            backButton = NewButton("Back", window, "Back");
            Place((RectTransform)backButton.transform, m, y, backWidth, row);
            TourArrowButtons.LabelWithArrow((RectTransform)backButton.transform, "Back", true, arrowIcon);
            backButton.onClick.AddListener(GoUp);
            pathText = NewText("Path", window, "", fontSize, ink, TextAnchor.MiddleLeft);
            Place((RectTransform)pathText.transform, m + backWidth + gap * 2f, y, width - 2f * m - backWidth - gap * 2f, row);
            y -= row + spacing;

            // Search.
            if (!InWorld)
            {
                search = NewSearch(window);
                Place((RectTransform)search.transform, m, y, width - 2f * m, row);
                search.onValueChanged.AddListener(_ => Refresh());
                y -= row;
            }
            if (!InWorld) y -= gap * 2f;

            // The list, and under it the data folder's bar (Desktop, Lite).
            folderIcon = MakeFolderIcon();
            bool bar = DataFolder != null && !InWorld;
            float barHeight = bar ? row + gap * 2f : 0f;
            BuildList(window, m, y, width - 2f * m, height + y - m - barHeight);
            if (bar) BuildFolderBar(window, m, -(height - m - row), width - 2f * m);

            // Starts in the folder of the selected file.
            Item? sel = src.dropdown != null ? FindItem(src.dropdown.value) : null;
            folder = startFolder ?? (sel.HasValue ? FolderOf(sel.Value.label) : "");
            Refresh();
        }

        // ---- The data folder's bar ----
        private Text folderText;
        private System.Threading.Tasks.Task<FolderPicker.Result> picking;

        // "Data folder: ..." on the left, then Browse, Open and Default.
        private void BuildFolderBar(RectTransform window, float x, float y, float width)
        {
            float buttonWidth = row * 2.6f;
            string[] captions = { "Browse", "Open", "Default" };
            Action[] clicks = { BrowseFolder, OpenFolder, DefaultFolder };
            float right = x + width;
            for (int i = captions.Length - 1; i >= 0; i--)
            {
                right -= buttonWidth;
                Button b = NewButton(captions[i], window, captions[i]);
                Place((RectTransform)b.transform, right, y, buttonWidth, row);
                Action click = clicks[i];
                b.onClick.AddListener(() => click());
                right -= gap;
            }
            folderText = NewText("Data Folder", window, "", fontSize, ink, TextAnchor.MiddleLeft);
            folderText.resizeTextForBestFit = false;
            folderText.horizontalOverflow = HorizontalWrapMode.Overflow;
            Place((RectTransform)folderText.transform, x, y, right - x - gap, row);
            ShowFolder();
        }

        // "Data folder: " and the path, shortened from the start
        // ("...Documents/VIRTUE") if it's wider than its place.
        private void ShowFolder()
        {
            if (folderText == null) return;
            const string prefix = "Data folder: ";
            string path = UserDataFolder.Folder;
            float room = folderText.rectTransform.rect.width;
            folderText.text = prefix + path;
            for (int cut = 1; cut < path.Length && room > 1f && folderText.preferredWidth > room; cut++)
                // Three dots: the menu font may have no "…".
                folderText.text = prefix + "..." + path.Substring(cut);
        }

        private void BrowseFolder()
        {
            if (picking != null) return;
            picking = FolderPicker.PickAsync("Choose the VIRTUE data folder", UserDataFolder.Folder);
        }

        private void Update()
        {
            if (picking == null || !picking.IsCompleted) return;
            FolderPicker.Result result = picking.Result;
            picking = null;
            if (result.Error != null)
            {
                DataFolder?.showError?.Invoke("Couldn't choose a folder: " + result.Error);
                return;
            }
            if (string.IsNullOrEmpty(result.Folder)) return;
            try
            {
                UserDataFolder.Set(result.Folder);
                FolderChanged("");
            }
            catch (Exception ex)
            {
                DataFolder?.showError?.Invoke("Couldn't use " + result.Folder + ": " + ex.Message);
            }
        }

        private void OpenFolder()
        {
            string error = UserDataFolder.Open();
            if (error != null) DataFolder?.showError?.Invoke(error);
            FolderChanged(folder);   // (opening it may have made its folders)
        }

        private void DefaultFolder()
        {
            if (UserDataFolder.IsDefault) return;
            UserDataFolder.ResetToDefault();
            FolderChanged("");
        }

        // The loaders list their files again; the window opens again on them.
        private void FolderChanged(string at)
        {
            DataFolder?.changed?.Invoke();
            Source src = source;
            Close();
            Open(src, at);
        }

        private Item? FindItem(int index)
        {
            foreach (Item it in items) if (it.index == index) return it;
            return null;
        }

        private static string FolderOf(string label)
        {
            int slash = label.LastIndexOf('/');
            return slash > 0 ? label.Substring(0, slash) : "";
        }

        private void GoUp()
        {
            if (string.IsNullOrEmpty(folder)) return;
            folder = FolderOf(folder);
            Refresh();
        }

        private void Enter(string sub)
        {
            folder = string.IsNullOrEmpty(folder) ? sub : folder + "/" + sub;
            if (search != null) search.SetTextWithoutNotify("");
            Refresh();
        }

        // Asks, then removes the user's file and shows the list again.
        private void AskRemove(int index, string name)
        {
            Source src = source;
            Ask(src, "Remove \"" + name + "\" from this device?", "Remove", () =>
            {
                string at = folder;
                src.removeUser(index);
                Close();
                Open(src, at);
            });
        }

        private void Pick(int index)
        {
            TMP_Dropdown dropdown = source.dropdown;
            Action<int> reselected = source.reselected;
            Action<int> pick = source.pick;
            Close();
            if (pick != null) pick(index);
            else if (dropdown.value == index) reselected?.Invoke(index);
            else dropdown.value = index;
        }

        // ---- Listing ----
        private void Refresh()
        {
            for (int i = content.childCount - 1; i >= 0; i--)
            {
                GameObject old = content.GetChild(i).gameObject;
                old.SetActive(false);   // (out of the layout now: Destroy waits for the frame's end)
                Destroy(old);
            }

            string query = search != null ? search.text.Trim() : "";
            bool searching = query.Length > 0;
            backButton.interactable = !searching && !string.IsNullOrEmpty(folder);
            pathText.text = searching ? "Search results"
                : string.IsNullOrEmpty(folder) ? "All files"
                : InWorld ? folder.Substring(folder.LastIndexOf('/') + 1)   // (no room for the path)
                : folder.Replace("/", "  /  ");

            if (searching)
            {
                var found = new List<Item>();
                foreach (Item it in items)
                    if (it.label.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) found.Add(it);
                found.Sort(CompareItems);
                foreach (Item it in found) AddFileRow(it, it.label, source.Selected(it.index));
                if (found.Count == 0) AddNote("No files match \"" + query + "\"");
            }
            else
            {
                string prefix = string.IsNullOrEmpty(folder) ? "" : folder + "/";
                var folders = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                var files = new List<Item>();
                foreach (Item it in items)
                {
                    if (!it.label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    string rest = it.label.Substring(prefix.Length);
                    int slash = rest.IndexOf('/');
                    if (slash > 0) folders.Add(rest.Substring(0, slash));
                    else files.Add(it);
                }
                files.Sort(CompareItems);
                foreach (string f in folders) AddFolderRow(f);
                foreach (Item it in files)
                    AddFileRow(it, it.label.Substring(prefix.Length), source.Selected(it.index));
                if (folders.Count == 0 && files.Count == 0) AddNote("This folder is empty");
            }

            Canvas.ForceUpdateCanvases();
            if (InWorld)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(content);
                FitWorldHeight();
                Canvas.ForceUpdateCanvases();
            }
            scroll.verticalNormalizedPosition = 1f;
        }

        // By name; a built-in file before a user's file of the same name.
        private static int CompareItems(Item a, Item b)
        {
            int c = string.Compare(a.label, b.label, StringComparison.OrdinalIgnoreCase);
            return c != 0 ? c : a.user.CompareTo(b.user);
        }

        private void AddFolderRow(string name)
        {
            Button b = NewRow(name, folderIcon, false);
            string sub = name;
            b.onClick.AddListener(() => Enter(sub));
        }

        private void AddFileRow(Item it, string text, bool selectedRow)
        {
            Button b = NewRow(text, null, selectedRow);
            var label = (RectTransform)b.GetComponentInChildren<Text>().transform;
            int index = it.index;
            // The file's type ("scene", "tour"), in italics at the right end
            // (before the user tag, if any).
            string kind = source.kind != null ? source.kind(index) : null;
            if (!string.IsNullOrEmpty(kind))
            {
                float before = it.user ? row * 2f + gap * 2f + (source.removeUser != null ? row * 2.8f : 0f) : gap * 2f;
                Text k = NewText("Kind", b.transform, kind, Mathf.Round(fontSize * 0.8f),
                                 new Color(rowInk.r, rowInk.g, rowInk.b, 0.55f), TextAnchor.MiddleRight);
                k.fontStyle = FontStyle.Italic;
                var kr = (RectTransform)k.transform;
                kr.anchorMin = new Vector2(1f, 0f); kr.anchorMax = new Vector2(1f, 1f); kr.pivot = new Vector2(1f, 0.5f);
                kr.sizeDelta = new Vector2(row * 2.2f, 0f);
                kr.anchoredPosition = new Vector2(-before, 0f);
                label.offsetMax = new Vector2(-(row * 2.2f + before), label.offsetMax.y);
            }
            if (it.user)
            {
                // Remove (Mobile's added files), at the row's right end.
                float right = gap * 2f;
                if (source.removeUser != null)
                {
                    float removeWidth = row * 2.8f;
                    Button remove = NewButton("Remove", b.transform, "Remove");
                    var r = (RectTransform)remove.transform;
                    r.anchorMin = r.anchorMax = r.pivot = new Vector2(1f, 0.5f);
                    r.sizeDelta = new Vector2(removeWidth, row - gap * 2f);
                    r.anchoredPosition = new Vector2(-gap, 0f);
                    Text removeText = remove.GetComponentInChildren<Text>(true);
                    if (removeText != null) removeText.fontSize = Mathf.RoundToInt(fontSize * 0.85f);
                    if (remove.targetGraphic != null) remove.targetGraphic.color *= new Color(1f, 0.85f, 0.85f, 1f);
                    string name = text;
                    remove.onClick.AddListener(() => AskRemove(index, name));
                    right = gap * 2f + removeWidth;
                }
                Text tag = NewText("User", b.transform, source.userTag, Mathf.Round(fontSize * 0.8f),
                                   new Color(rowInk.r, rowInk.g, rowInk.b, 0.55f), TextAnchor.MiddleRight);
                var t = (RectTransform)tag.transform;
                t.anchorMin = new Vector2(1f, 0f); t.anchorMax = new Vector2(1f, 1f); t.pivot = new Vector2(1f, 0.5f);
                t.sizeDelta = new Vector2(row * 2f, 0f);
                t.anchoredPosition = new Vector2(-right, 0f);
                label.offsetMax = new Vector2(Mathf.Min(label.offsetMax.x, -(row * 2f + right)), label.offsetMax.y);
            }
            b.onClick.AddListener(() => Pick(index));
        }

        private void AddNote(string text)
        {
            Text note = NewText("Note", content, text, fontSize, new Color(ink.r, ink.g, ink.b, 0.7f), TextAnchor.MiddleCenter);
            note.gameObject.AddComponent<LayoutElement>().preferredHeight = row * 1.5f;
        }

        // A row: a copy of the style button, its text left-aligned after an
        // optional icon.
        private Button NewRow(string text, Sprite icon, bool selectedRow)
        {
            Button b = NewButton("Row", content, text);
            b.gameObject.AddComponent<LayoutElement>().preferredHeight = row;
            Text label = b.GetComponentInChildren<Text>(true);
            var lr = (RectTransform)label.transform;
            lr.anchorMin = Vector2.zero; lr.anchorMax = Vector2.one; lr.pivot = new Vector2(0.5f, 0.5f);
            lr.localScale = Vector3.one;
            float left = icon != null ? row * 1.25f : gap * 2.5f;
            lr.offsetMin = new Vector2(left, 0f);
            lr.offsetMax = new Vector2(-gap * 2f, 0f);
            label.alignment = TextAnchor.MiddleLeft;
            label.fontSize = Mathf.RoundToInt(fontSize);
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Truncate;
            label.resizeTextForBestFit = true;
            label.resizeTextMaxSize = Mathf.RoundToInt(fontSize);
            label.resizeTextMinSize = Mathf.Max(1, Mathf.RoundToInt(fontSize * 0.6f));
            if (icon != null)
                TourArrowButtons.AddIcon((RectTransform)b.transform, icon, rowInk, Mathf.Round(row * 0.55f), Vector2.zero,
                                         leftInset: row * 0.6f);
            if (selectedRow)
            {
                label.fontStyle = FontStyle.Bold;
                if (b.targetGraphic != null) b.targetGraphic.color *= new Color(0.78f, 0.87f, 1f, 1f);
            }
            return b;
        }

        // ---- Building blocks ----
        private Button NewButton(string name, Transform parent, string text)
        {
            GameObject go = Instantiate(source.style.gameObject, parent, false);
            go.name = name;
            var rt = (RectTransform)go.transform;
            rt.localScale = Vector3.one;
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            // Only its text: no icons or other children the style button has.
            Text keep = go.GetComponentInChildren<Text>(true);
            for (int i = rt.childCount - 1; i >= 0; i--)
            {
                Transform child = rt.GetChild(i);
                if (keep == null || child != keep.transform) DestroyImmediate(child.gameObject);
            }
            Button b = go.GetComponent<Button>();
            b.onClick = new Button.ButtonClickedEvent();
            b.interactable = true;
            if (keep != null)
            {
                keep.text = text;
                var kr = (RectTransform)keep.transform;
                // In the button's own units (the style button's text may be
                // scaled, as in VR).
                kr.anchorMin = Vector2.zero; kr.anchorMax = Vector2.one;
                kr.offsetMin = kr.offsetMax = Vector2.zero;
                kr.anchoredPosition = Vector2.zero;
                kr.localScale = Vector3.one;
                keep.fontSize = Mathf.RoundToInt(fontSize);
            }
            return b;
        }

        private Text NewText(string name, Transform parent, string text, float size, Color colour, TextAnchor align)
        {
            RectTransform rt = NewRect(name, parent);
            Text t = rt.gameObject.AddComponent<Text>();
            t.font = font;
            t.fontSize = Mathf.RoundToInt(size);
            t.color = colour;
            t.alignment = align;
            t.text = text;
            t.raycastTarget = false;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Truncate;
            t.resizeTextForBestFit = true;
            t.resizeTextMaxSize = Mathf.RoundToInt(size);
            t.resizeTextMinSize = Mathf.Max(1, Mathf.RoundToInt(size * 0.6f));
            return t;
        }

        private InputField NewSearch(Transform parent)
        {
            RectTransform rt = NewRect("Search", parent);
            Image bg = rt.gameObject.AddComponent<Image>();
            if (source.style.targetGraphic is Image styleImage)
            {
                bg.sprite = styleImage.sprite;
                bg.type = styleImage.type;
                bg.pixelsPerUnitMultiplier = styleImage.pixelsPerUnitMultiplier;
            }
            bg.color = Color.white;
            InputField field = rt.gameObject.AddComponent<InputField>();
            field.targetGraphic = bg;

            Text text = NewText("Text", rt, "", fontSize, rowInk, TextAnchor.MiddleLeft);
            text.resizeTextForBestFit = false;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.supportRichText = false;
            Text hint = NewText("Placeholder", rt, "Search all folders", fontSize,
                                new Color(rowInk.r, rowInk.g, rowInk.b, 0.45f), TextAnchor.MiddleLeft);
            hint.fontStyle = FontStyle.Italic;
            foreach (Text t in new[] { text, hint })
            {
                var r = (RectTransform)t.transform;
                r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one;
                r.offsetMin = new Vector2(gap * 2.5f, 0f); r.offsetMax = new Vector2(-gap * 2.5f, 0f);
            }
            field.textComponent = text;
            field.placeholder = hint;
            field.lineType = InputField.LineType.SingleLine;
            return field;
        }

        private void BuildList(RectTransform window, float x, float y, float width, float height)
        {
            float bar = Mathf.Round(row * 0.35f);

            RectTransform view = NewRect("List", window);
            Place(view, x, y, width - bar - gap, height);
            view.gameObject.AddComponent<Image>().color = new Color(1f, 1f, 1f, 0f);   // drags on empty space too
            view.gameObject.AddComponent<RectMask2D>();

            content = NewRect("Content", view);
            content.anchorMin = new Vector2(0f, 1f); content.anchorMax = new Vector2(1f, 1f);
            content.pivot = new Vector2(0.5f, 1f);
            content.offsetMin = content.offsetMax = Vector2.zero;
            var layout = content.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.spacing = spacing;
            layout.childControlWidth = true; layout.childControlHeight = true;
            layout.childForceExpandWidth = true; layout.childForceExpandHeight = false;
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            scroll = view.gameObject.AddComponent<ScrollRect>();
            scroll.content = content;
            scroll.viewport = view;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = row;

            // The scroll bar, in the style button's colours.
            RectTransform track = NewRect("Scroll Bar", window);
            Place(track, x + width - bar, y, bar, height);
            Image trackImage = track.gameObject.AddComponent<Image>();
            Color normal = source.style.colors.normalColor;
            trackImage.color = new Color(normal.r, normal.g, normal.b, 0.25f);
            RectTransform area = NewRect("Sliding Area", track);
            Stretch(area);
            RectTransform handle = NewRect("Handle", area);
            Stretch(handle);
            Image handleImage = handle.gameObject.AddComponent<Image>();
            if (source.style.targetGraphic is Image styleImage)
            {
                handleImage.sprite = styleImage.sprite;
                handleImage.type = styleImage.type;
            }
            handleImage.color = new Color(normal.r, normal.g, normal.b, 0.9f);
            Scrollbar sb = track.gameObject.AddComponent<Scrollbar>();
            sb.handleRect = handle;
            sb.targetGraphic = handleImage;
            sb.direction = Scrollbar.Direction.BottomToTop;
            scroll.verticalScrollbar = sb;
            scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            listView = view; listBar = track; listTop = y; listMax = height;
        }

        // VR: the list as tall as its rows (up to the room it was built
        // with), the window ending a margin under it, never shorter than
        // the submenu it covers.
        private void FitWorldHeight()
        {
            if (!InWorld || window == null || listView == null) return;
            float list = Mathf.Min(listMax, content.rect.height);
            float height = Mathf.Max(-listTop + list + margin, worldMinRows * row);
            list = height - margin + listTop;   // (a taller window: the list fills it)
            listView.sizeDelta = new Vector2(listView.sizeDelta.x, list);
            listBar.sizeDelta = new Vector2(listBar.sizeDelta.x, list);
            window.sizeDelta = new Vector2(window.sizeDelta.x, height);
        }

        private static RectTransform NewRect(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = parent.gameObject.layer;
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            return rt;
        }

        private static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
            rt.offsetMin = rt.offsetMax = Vector2.zero;
        }

        // At (x, -y down) from the window's top-left corner, w by h.
        private static void Place(RectTransform rt, float x, float y, float w, float h)
        {
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(x, y);
            rt.sizeDelta = new Vector2(w, h);
        }

        // A folder shape, white, to be tinted.
        private static Sprite MakeFolderIcon()
        {
            const int n = 64;
            var tex = new Texture2D(n, n, TextureFormat.RGBA32, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            var px = new Color32[n * n];
            for (int py = 0; py < n; py++)
            {
                for (int x = 0; x < n; x++)
                {
                    float fx = x + 0.5f, fy = py + 0.5f;
                    bool body = fx >= 4 && fx <= 60 && fy >= 10 && fy <= 48;
                    bool tab = fx >= 4 && fx <= 28 && fy > 48 && fy <= 55;
                    px[py * n + x] = body || tab ? new Color32(255, 255, 255, 255) : new Color32(255, 255, 255, 0);
                }
            }
            tex.SetPixels32(px);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), 100f);
        }
    }
}
