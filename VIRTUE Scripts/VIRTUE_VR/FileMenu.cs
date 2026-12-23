using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using VirtueCore.Shared;

// The file controls, in the settings menu, as in the other editions (the
// tour menu and its button in the navigation menu are no longer used):
//
//              Settings Menu
//   Tour  EIC Tour (Detailed)
//   [ Start Tour ][   Select File   ]
//   [   Reset    ]  -----o-----
//                       Volume
//   [  Controls  ]  VIRTUE VR v4.0.0
//   [  Credits   ][ Show Name Tags  ]
//
// The tour in use by name (in the version line's row), Start Tour (the
// scene's, moved here) and Select File (a new row); the version line in the
// empty cell beside Controls.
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
// rows. Built in code a frame after the scene's Start (once PauseMenu has
// added its Name Tags button), so the scene isn't edited. The menus are laid
// out from their top-left corners in their own units, rows 3 apart.
public class FileMenu : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (FindAnyObjectByType<TourMaker>(FindObjectsInactive.Include) == null) return;
        new GameObject("FileMenu").AddComponent<FileMenu>();
    }

    private const float Row = 3f;

    private sealed class FileList
    {
        public string folder;                 // "Models"
        public string caption;                // "Model"
        public FileBrowser.Source source;
        public Text name;                     // its name in the menu (the tour's only)
    }

    private readonly List<FileList> lists = new List<FileList>();
    private readonly List<(FileList list, int index)> entries = new List<(FileList, int)>();
    private FileBrowser.Source browser;
    private string lastFolder;                // the folder of the file picked last
    private RectTransform settings;

    private IEnumerator Start()
    {
        yield return null;   // after every Start: the lists, browsers and Name Tags are made

        TourMaker tours = FindAnyObjectByType<TourMaker>(FindObjectsInactive.Include);
        ComponentMaker models = FindAnyObjectByType<ComponentMaker>(FindObjectsInactive.Include);
        EventLoader events = FindAnyObjectByType<EventLoader>(FindObjectsInactive.Include);
        PauseMenu pause = FindAnyObjectByType<PauseMenu>(FindObjectsInactive.Include);
        if (tours == null || tours.tourDropdown == null || models == null || events == null || pause == null) yield break;
        var tourMenu = tours.tourDropdown.transform.parent as RectTransform;
        var start = tourMenu != null ? tourMenu.Find("Start Tour") as RectTransform : null;
        settings = pause.mainMenu != null ? pause.mainMenu.transform as RectTransform : null;
        if (start == null || settings == null || models.BrowserSource == null || events.BrowserSource == null
            || tours.BrowserSource == null) yield break;

        lists.Add(new FileList { folder = "Models", caption = "Model", source = models.BrowserSource });
        lists.Add(new FileList { folder = "Events", caption = "Event", source = events.BrowserSource });
        lists.Add(new FileList { folder = "Tours", caption = "Tour", source = tours.BrowserSource });

        if (!BuildSettings(start)) yield break;

        CloseUpRow(models.fileDropdown);
        CloseUpRow(events.fileDropdown);
        RemoveNavButton(pause.navigationMenu.transform.Find("Tour Menu Button"));

        browser = new FileBrowser.Source
        {
            title = "Files",
            style = start.GetComponent<Button>(),
            panel = settings.Find("Panel")?.GetComponent<Graphic>(),
            titleColour = settings.Find("MenuTitle")?.GetComponent<Graphic>(),
            count = () => entries.Count,
            path = Path,
            isUser = i => From(i, (s, j) => s.isUser != null && s.isUser(j)),
            isSelected = i => From(i, (s, j) => s.dropdown != null && s.dropdown.value == j),
            pick = Pick,
        };
        ShowNames();
    }

    // ---- The settings menu ----
    private bool BuildSettings(RectTransform start)
    {
        var reset = settings.Find("Reset") as RectTransform;
        var tags = settings.Find("Name Tags") as RectTransform;
        var panel = settings.Find("Panel") as RectTransform;
        if (reset == null || panel == null) return false;
        RectTransform right = tags != null ? tags : settings.Find("Volume") as RectTransform;
        if (right == null) return false;

        // The version's row under the title is the tour's; one row more for
        // Start Tour and Select File: what's below goes down a row, and the
        // panel grows down by as much.
        float tourY = reset.anchoredPosition.y + Row;   // the first row, under the title
        float startY = reset.anchoredPosition.y;
        foreach (RectTransform child in settings)
        {
            if (child == panel || child.name == "MenuTitle" || child.name == "Version") continue;
            child.anchoredPosition -= new Vector2(0f, Row);
        }
        Grow(panel, Row);

        // Start Tour (with its calls) left, Select File (a copy of Reset
        // without its call) right, as wide as Name Tags.
        start.SetParent(settings, false);
        start.anchorMin = reset.anchorMin;
        start.anchorMax = reset.anchorMax;
        start.pivot = reset.pivot;
        start.localScale = reset.localScale;
        start.sizeDelta = reset.sizeDelta;
        start.anchoredPosition = new Vector2(reset.anchoredPosition.x, startY);
        start.gameObject.SetActive(true);
        Letter(start, reset);

        var select = Instantiate(reset.gameObject, settings, false).GetComponent<Button>();
        select.name = "Select File";
        for (int i = 0; i < select.onClick.GetPersistentEventCount(); i++)
            select.onClick.SetPersistentListenerState(i, UnityEngine.Events.UnityEventCallState.Off);
        select.onClick.RemoveAllListeners();
        select.onClick.AddListener(OpenBrowser);
        var selectRect = (RectTransform)select.transform;
        selectRect.sizeDelta = new Vector2(right.sizeDelta.x * right.localScale.x / selectRect.localScale.x, selectRect.sizeDelta.y);
        selectRect.anchoredPosition = new Vector2(right.anchoredPosition.x, startY);
        Text selectText = select.GetComponentInChildren<Text>(true);
        if (selectText != null) { selectText.text = "Select File"; selectText.horizontalOverflow = HorizontalWrapMode.Overflow; }

        // The tour's name across the row above them, from Start Tour's left
        // edge to Select File's right edge.
        float left = reset.anchoredPosition.x - reset.pivot.x * reset.sizeDelta.x * reset.localScale.x;
        float rightEdge = selectRect.anchoredPosition.x + (1f - selectRect.pivot.x) * selectRect.sizeDelta.x * selectRect.localScale.x;
        lists[2].name = NameText(reset, left, rightEdge, tourY);

        // The version line in the right column's empty cell, beside Controls.
        if (settings.Find("Version") is RectTransform version && settings.Find("Controls") is RectTransform controls)
        {
            float w = version.sizeDelta.x * version.localScale.x;
            float cellCentre = selectRect.anchoredPosition.x
                + (0.5f - selectRect.pivot.x) * selectRect.sizeDelta.x * selectRect.localScale.x;
            // on the row's bottom edge, clear of the Volume caption above
            float h = version.sizeDelta.y * version.localScale.y;
            float bottom = controls.anchoredPosition.y - controls.pivot.y * controls.sizeDelta.y * controls.localScale.y;
            version.anchoredPosition = new Vector2(cellCentre + (version.pivot.x - 0.5f) * w, bottom + Row * 0.05f + version.pivot.y * h);
            foreach (Text v in version.GetComponentsInChildren<Text>(true)) v.alignment = TextAnchor.LowerCenter;
        }
        return true;
    }

    // Lettered as another button (font and size).
    private static void Letter(RectTransform button, RectTransform like)
    {
        Text t = button.GetComponentInChildren<Text>(true), l = like.GetComponentInChildren<Text>(true);
        if (t == null || l == null) return;
        t.font = l.font;
        t.fontSize = l.fontSize;
        t.color = l.color;
        var tr = (RectTransform)t.transform;
        var lr = (RectTransform)l.transform;
        tr.localScale = lr.localScale;
        tr.sizeDelta = lr.sizeDelta;
        tr.anchoredPosition = lr.anchoredPosition;
    }

    // "Tour  EIC Tour (Detailed)": a caption made from a settings button
    // (its look, without its background or click), stretched across the row.
    private Text NameText(RectTransform like, float left, float right, float y)
    {
        Graphic titleColour = settings.Find("MenuTitle")?.GetComponent<Graphic>();
        Text text = EventSpeedRow.MakeCaption(like.GetComponent<Button>(), titleColour,
            new Vector2((left + right) / 2f, y), "Tour File");
        if (text == null) return null;
        var rt = (RectTransform)text.transform.parent;
        float scale = Mathf.Max(1e-6f, rt.localScale.x);
        float widen = (right - left) / scale / Mathf.Max(1e-6f, rt.sizeDelta.x);
        rt.pivot = new Vector2(0.5f, rt.pivot.y);
        rt.sizeDelta = new Vector2((right - left) / scale, rt.sizeDelta.y);
        var tr = (RectTransform)text.transform;
        if (tr.anchorMin == tr.anchorMax) tr.sizeDelta = new Vector2(tr.sizeDelta.x * widen, tr.sizeDelta.y);
        text.alignment = TextAnchor.MiddleLeft;
        text.supportRichText = true;
        text.horizontalOverflow = HorizontalWrapMode.Wrap;
        text.verticalOverflow = VerticalWrapMode.Truncate;
        text.resizeTextForBestFit = true;   // a long name shrinks
        text.resizeTextMaxSize = text.fontSize;
        text.resizeTextMinSize = Mathf.Max(1, Mathf.RoundToInt(text.fontSize * 0.6f));
        text.raycastTarget = false;
        return text;
    }

    // "Tour  EIC Tour (Detailed)": what the tour list's dropdown shows.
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
        if (settings != null && settings.gameObject.activeInHierarchy) ShowNames();
    }

    // ---- The browser ----
    private void OpenBrowser()
    {
        if (browser == null) return;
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

    // "Events/Particle Physics/BNL/EIC/ePIC Events"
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

    // ---- The other menus (laid out from the top down) ----
    // A panel `by` taller (or shorter, if negative), its top edge kept.
    private static void Grow(RectTransform panel, float by)
    {
        float scale = Mathf.Max(1e-6f, panel.localScale.y);
        panel.sizeDelta += new Vector2(0f, by / scale);
        panel.anchoredPosition -= new Vector2(0f, by * (1f - panel.pivot.y));
    }

    // The file dropdown hidden (its caption is its child) and its row closed
    // up: what was below it comes up a row and the panel loses a row.
    private static void CloseUpRow(TMP_Dropdown dropdown)
    {
        if (dropdown == null) return;
        var rt = (RectTransform)dropdown.transform;
        var menu = rt.parent as RectTransform;
        if (menu == null) return;
        float row = rt.sizeDelta.y * rt.localScale.y, y = rt.anchoredPosition.y;
        dropdown.gameObject.SetActive(false);
        foreach (RectTransform child in menu)
        {
            if (child == rt || child.name == "Panel" || !child.gameObject.activeSelf) continue;
            if (child.anchoredPosition.y < y - row * 0.5f)
                child.anchoredPosition += new Vector2(0f, row);
        }
        if (menu.Find("Panel") is RectTransform panel) Grow(panel, -row);
    }

    // The navigation menu's Tour Menu button gone: the buttons below it come
    // up a row and its panel loses a row at the bottom.
    private static void RemoveNavButton(Transform button)
    {
        if (!(button is RectTransform rt) || !(rt.parent is RectTransform nav)) return;
        float row = rt.sizeDelta.y * rt.localScale.y, y = rt.anchoredPosition.y;
        button.gameObject.SetActive(false);
        foreach (RectTransform child in nav)
        {
            if (child == rt || child.name == "Panel" || child.name == "MenuContainer") continue;
            if (child.anchoredPosition.y < y - row * 0.5f)
                child.anchoredPosition += new Vector2(0f, row);
        }
        if (nav.Find("Panel") is RectTransform panel) Grow(panel, -row);
    }

#if VIRTUE_DEV
    // For checks: the Select File button pressed (DevMenuShots).
    public void DevOpenBrowser() => OpenBrowser();
#endif
}
