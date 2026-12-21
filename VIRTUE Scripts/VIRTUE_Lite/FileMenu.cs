using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using VirtueCore.Shared;

// The File menu, in the Tour menu's place: the model, event and tour files
// in use, by name, then Select File and Start Tour.
//
//   File Menu
//   Model  CMS
//   Event  ePIC Events
//   Tour   EIC Tour (Detailed)
//   [ Select File ]
//   [ Start Tour  ]
//
// Select File is the only way in: one file browser (VirtueCore.Shared.
// FileBrowser) over every model, event and tour, in the folders Models,
// Events and Tours (so files of the same name don't meet), built-in and user
// files together. A picked file is used as from its own list: a model or
// event loads, a tour is only selected (Start Tour starts it).
//
// The three lists stay where they were -- the model and event menus' file
// dropdowns and the tour dropdown, now hidden -- so loading, saving and
// listing work as before; the model and event menus close up the dropdowns'
// rows. Built in code once every menu is laid out (a frame after the
// scene's Start), so the scene isn't edited.
public class FileMenu : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (FindAnyObjectByType<TourMaker>(FindObjectsInactive.Include) == null) return;
        new GameObject("FileMenu").AddComponent<FileMenu>();
    }

    private sealed class FileList
    {
        public string folder;                 // "Models"
        public string caption;                // "Model"
        public FileBrowser.Source source;
        public Text name;                     // its row's name
    }

    private readonly List<FileList> lists = new List<FileList>();
    private readonly List<(FileList list, int index)> entries = new List<(FileList, int)>();
    private FileBrowser.Source browser;
    private RectTransform menu;
    private string lastFolder;                // the folder of the file picked last

    private IEnumerator Start()
    {
        yield return null;   // after every Start: the lists, browsers and menu layouts are made

        TourMaker tours = FindAnyObjectByType<TourMaker>(FindObjectsInactive.Include);
        ComponentMaker models = FindAnyObjectByType<ComponentMaker>(FindObjectsInactive.Include);
        EventLoader events = FindAnyObjectByType<EventLoader>(FindObjectsInactive.Include);
        if (tours == null || tours.tourDropdown == null || models == null || events == null) yield break;
        menu = tours.tourDropdown.transform.parent as RectTransform;
        var start = menu != null ? menu.Find("Start Tour") as RectTransform : null;
        var title = menu != null ? menu.Find("Menu Text") as RectTransform : null;
        if (start == null || title == null || models.BrowserSource == null || events.BrowserSource == null
            || tours.BrowserSource == null) yield break;

        lists.Add(new FileList { folder = "Models", caption = "Model", source = models.BrowserSource });
        lists.Add(new FileList { folder = "Events", caption = "Event", source = events.BrowserSource });
        lists.Add(new FileList { folder = "Tours", caption = "Tour", source = tours.BrowserSource });

        CloseUpRow(models.fileDropdown);
        CloseUpRow(events.fileDropdown);
        BuildMenu(tours.tourDropdown, start, title);
        RenameMenu();
    }

    // ---- The File menu ----
    // Bottom up, a row apart: Start Tour where it was, Select File in the
    // tour dropdown's place, then the tour, event and model names, and the
    // title; the menu grows upward by the three name rows.
    private void BuildMenu(TMP_Dropdown tourDropdown, RectTransform start, RectTransform title)
    {
        var dropdown = (RectTransform)tourDropdown.transform;
        float row = start.sizeDelta.y;
        float y = dropdown.anchoredPosition.y;
        tourDropdown.gameObject.SetActive(false);

        // Select File: a copy of Start Tour, without Start Tour's own calls.
        var select = Instantiate(start.gameObject, menu, false).GetComponent<Button>();
        select.name = "Select File";
        var selectRect = (RectTransform)select.transform;
        selectRect.anchoredPosition = new Vector2(start.anchoredPosition.x, y);
        for (int i = 0; i < select.onClick.GetPersistentEventCount(); i++)
            select.onClick.SetPersistentListenerState(i, UnityEngine.Events.UnityEventCallState.Off);
        select.onClick.RemoveAllListeners();
        select.onClick.AddListener(OpenBrowser);
        Text selectText = select.GetComponentInChildren<Text>(true);
        if (selectText != null) selectText.text = "Select File";

        // The names: across the menu, the caption in bold.
        Text titleText = title.GetComponent<Text>();
        float left = start.anchoredPosition.x - start.sizeDelta.x * start.pivot.x;
        float width = start.sizeDelta.x;
        for (int k = lists.Count - 1; k >= 0; k--)
        {
            y += row;
            lists[k].name = NameRow(lists[k].caption, titleText, new Vector2(left, y), width, row);
        }

        menu.sizeDelta = new Vector2(menu.sizeDelta.x, menu.sizeDelta.y + row * lists.Count);
        title.anchoredPosition = new Vector2(title.anchoredPosition.x, title.anchoredPosition.y + row * lists.Count);

        // The scene's tour menu has a spare row under Start Tour: everything
        // moves down into it, so Start Tour sits on the bottom row like the
        // other menus' bottom buttons, and the menu is a row shorter.
        float spare = start.anchoredPosition.y - start.sizeDelta.y * start.pivot.y;
        if (spare >= row)
        {
            foreach (RectTransform child in menu)
                if (child.anchorMin.y == child.anchorMax.y) child.anchoredPosition -= new Vector2(0f, row);
            menu.sizeDelta -= new Vector2(0f, row);
        }

        browser = new FileBrowser.Source
        {
            title = "Files",
            style = start.GetComponent<Button>(),
            panel = menu.Find("Panel")?.GetComponent<Graphic>(),
            titleColour = titleText,
            count = () => entries.Count,
            path = Path,
            isUser = i => From(i, (s, j) => s.isUser != null && s.isUser(j)),
            isSelected = i => From(i, (s, j) => s.dropdown != null && s.dropdown.value == j),
            pick = Pick,
        };
        ShowNames();
    }

    private Text NameRow(string caption, Text style, Vector2 place, float width, float row)
    {
        var go = new GameObject(caption + " File", typeof(RectTransform));
        go.transform.SetParent(menu, false);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = rt.anchorMax = Vector2.zero;
        rt.pivot = new Vector2(0f, 0.5f);
        rt.sizeDelta = new Vector2(width, row);
        rt.anchoredPosition = place;
        var text = go.AddComponent<Text>();
        text.font = style != null ? style.font : Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        text.color = style != null ? style.color : Color.white;
        int size = style != null ? Mathf.RoundToInt(style.fontSize * 0.8f) : 14;
        text.fontSize = size;
        text.alignment = TextAnchor.MiddleLeft;
        text.supportRichText = true;
        text.horizontalOverflow = HorizontalWrapMode.Wrap;
        text.verticalOverflow = VerticalWrapMode.Truncate;
        text.resizeTextForBestFit = true;   // a long name shrinks, then takes two lines
        text.resizeTextMaxSize = size;
        text.resizeTextMinSize = Mathf.Max(1, Mathf.RoundToInt(size * 0.6f));
        text.raycastTarget = false;
        return text;
    }

    // "Model  CMS": what the list's dropdown shows (also a file loaded
    // without being listed, e.g. by a tour).
    private void ShowNames()
    {
        foreach (FileList l in lists)
        {
            if (l.name == null) continue;
            TMP_Dropdown d = l.source.dropdown;
            string shown = d != null && d.captionText != null ? d.captionText.text : "";
            if (shown.EndsWith(" (user)")) shown = shown.Substring(0, shown.Length - 7);
            shown = shown.Substring(shown.LastIndexOf('/') + 1);   // the file's own name, not its folders
            if (string.IsNullOrWhiteSpace(shown)) shown = "None";
            string text = "<b>" + l.caption + "</b>   " + shown;
            if (l.name.text != text) l.name.text = text;
        }
    }

    private void Update()
    {
        if (menu != null && menu.gameObject.activeInHierarchy) ShowNames();
    }

    // ---- The browser ----
    private void OpenBrowser()
    {
        entries.Clear();
        foreach (FileList l in lists)
        {
            int n = l.source.dropdown != null ? l.source.dropdown.options.Count : 0;
            for (int i = 0; i < n; i++) entries.Add((l, i));
        }
        FileBrowser.Open(browser, lastFolder ?? "");
    }

    private T From<T>(int i, System.Func<FileBrowser.Source, int, T> ask) =>
        i >= 0 && i < entries.Count ? ask(entries[i].list.source, entries[i].index) : default;

    // "Events/Particle Physics/CERN/LHC/CMS Events"
    private string Path(int i)
    {
        if (i < 0 || i >= entries.Count) return "";
        var (l, j) = entries[i];
        string p = l.source.path != null ? l.source.path(j) : null;
        if (string.IsNullOrEmpty(p)) p = l.source.dropdown.options[j].text ?? "";
        return l.folder + "/" + p;
    }

    // As from the list's own browser: the selected file again reloads it
    // (models and events); another is selected, and models and events load.
    private void Pick(int i)
    {
        if (i < 0 || i >= entries.Count) return;
        var (l, j) = entries[i];
        string p = Path(i);
        int slash = p.LastIndexOf('/');
        lastFolder = slash > 0 ? p.Substring(0, slash) : "";
        TMP_Dropdown d = l.source.dropdown;
        if (d.value == j) l.source.reselected?.Invoke(j);
        else d.value = j;
        ShowNames();
    }

#if VIRTUE_DEV
    // For checks (DevClicks "FileMenu.PickNamed=Models|CMS"): picks the first
    // file of that list whose own name is that, as the browser would.
    public void PickNamed(string spec)
    {
        int bar = spec.IndexOf('|');
        if (bar < 0) return;
        string folder = spec.Substring(0, bar), name = spec.Substring(bar + 1);
        OpenBrowser();
        FileBrowser.TryClose();
        for (int i = 0; i < entries.Count; i++)
        {
            string p = Path(i);
            if (p.StartsWith(folder + "/") && p.Substring(p.LastIndexOf('/') + 1) == name) { Pick(i); return; }
        }
        Debug.LogWarning("FileMenu: no " + spec);
    }
#endif

    // ---- The model and event menus ----
    // The file dropdown hidden and its row closed up: what was above it moves
    // down a row, and the menu (growing up from its bottom edge) loses a row.
    private static void CloseUpRow(TMP_Dropdown dropdown)
    {
        if (dropdown == null) return;
        var rt = (RectTransform)dropdown.transform;
        var parent = rt.parent as RectTransform;
        if (parent == null) return;
        float row = rt.sizeDelta.y, y = rt.anchoredPosition.y;
        dropdown.gameObject.SetActive(false);
        // (a row the dropdown shares with a button stays: only the dropdown goes)
        foreach (RectTransform child in parent)
            if (child != rt && child.gameObject.activeSelf && child.anchorMin.y == child.anchorMax.y
                && Mathf.Abs(child.anchoredPosition.y - y) < row * 0.5f)
                return;
        foreach (RectTransform child in parent)
        {
            if (child == rt || child.anchorMin.y != child.anchorMax.y) continue;   // (the stretched panel)
            if (child.anchoredPosition.y > y + 1f)
                child.anchoredPosition -= new Vector2(0f, row);
        }
        parent.sizeDelta -= new Vector2(0f, row);
    }

    // "Tour Menu" -> "File Menu": the menu's title and its button.
    private void RenameMenu()
    {
        foreach (Text t in FindObjectsByType<Text>(FindObjectsInactive.Include))
        {
            if (t.text == null || t.text.Trim() != "Tour Menu") continue;
            bool button = t.GetComponentInParent<Button>(true) != null;
            if (button || t.transform.IsChildOf(menu)) t.text = t.text.Replace("Tour Menu", "File Menu");
        }
    }
}
