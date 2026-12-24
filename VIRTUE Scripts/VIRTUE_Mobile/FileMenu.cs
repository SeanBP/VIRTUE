using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using VirtueCore.Shared;

// The file controls, in the settings menu, on the menus' grid (MenuGrid);
// the tour menu and its button in the navigation menu are not used:
//
//           Settings Menu
//      Volume     ------o------
//   Tour  EIC Tour (Detailed)
//   [ Start Tour ][ Select File ]
//   [   Reset    ][   Credits   ]
//
// The tour in use by name, Start Tour (the scene's, moved here) and Select
// File; the volume slider as the model menu's Expand row; the version line
// moved into the credits' top bar. Four rows, as the model and event menus,
// and the navigation menu, one button shorter, as tall as they are.
//
// Select File is the only way in: one file browser (VirtueCore.Shared.
// FileBrowser) over every scene file and tour, in their subject folders (the
// one-tree layout, SceneFiles), each with its kind, built-in and added files
// together. A picked file is used as from its own list: a model
// or event loads, a tour is only selected (Start Tour starts it). Add File
// finds what kind of file was picked (FileKinds) and adds it to that list;
// Remove takes an added file off its list.
//
// The three lists stay where they were -- the model and event menus' file
// dropdowns (hidden by ComponentMaker and EventLoader, whose menus lose
// their list rows) and the tour dropdown, hidden here -- so loading, saving
// and listing work as before. Laid out after every Awake and before any
// Start (PauseMenu.Start records where the menus are); joined to the lists
// a frame later, once they're made. The scene isn't edited.
public class FileMenu : MonoBehaviour
{
    private const int Rows = 4;   // as the model and event menus

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        TourMaker tours = FindAnyObjectByType<TourMaker>(FindObjectsInactive.Include);
        if (tours == null || tours.tourDropdown == null) return;
        var menu = new GameObject("FileMenu").AddComponent<FileMenu>();
        menu.Layout(tours);
    }

    private sealed class FileList
    {
        public string folder;                 // "Models"
        public string caption;                // "Model"
        public System.Func<FileBrowser.Source> source;
        public Text name;                     // its row's name
    }

    private readonly List<FileList> lists = new List<FileList>();
    private readonly List<(FileList list, int index)> entries = new List<(FileList, int)>();
    private FileBrowser.Source browser;
    private RectTransform menu;               // the settings menu
    private RectTransform tourMenu;
    private Button start;
    private Text titleText;
    private Transform version;                // the settings menu's version line, hidden
    private PauseMenu pause;
    private string lastFolder;                // the folder of the file picked last
    private ComponentMaker models;
    private EventLoader events;
    private TourMaker tours;

    // ---- The menu, on the grid ----
    // Bottom up: Reset and Credits, Start Tour and Select File, the tour's
    // name across both columns, the Volume row; the title above them.
    private void Layout(TourMaker tourMaker)
    {
        tours = tourMaker;
        models = FindAnyObjectByType<ComponentMaker>(FindObjectsInactive.Include);
        events = FindAnyObjectByType<EventLoader>(FindObjectsInactive.Include);
        pause = FindAnyObjectByType<PauseMenu>(FindObjectsInactive.Include);
        tourMenu = tours.tourDropdown.transform.parent as RectTransform;
        menu = pause != null && pause.mainMenu != null ? pause.mainMenu.transform as RectTransform : null;
        start = tourMenu != null ? tourMenu.Find("Start Tour")?.GetComponent<Button>() : null;
        titleText = menu != null ? menu.Find("Menu Text")?.GetComponent<Text>() : null;
        Button reset = menu != null ? menu.Find("Reset")?.GetComponent<Button>() : null;
        Slider volume = menu != null ? menu.Find("Audio Slider")?.GetComponent<Slider>() : null;
        if (menu == null || tourMenu == null || start == null || reset == null || models == null || events == null
            || pause.navigationMenu == null)
            return;

        lists.Add(new FileList { folder = "Models", caption = "Model", source = () => models.BrowserSource });
        lists.Add(new FileList { folder = "Events", caption = "Event", source = () => events.BrowserSource });
        lists.Add(new FileList { folder = "Tours", caption = "Tour", source = () => tours.BrowserSource });

        tours.tourDropdown.gameObject.SetActive(false);

        // The navigation menu loses its Tour Menu (File Menu) button first:
        // the settings menu is fitted to it.
        if (pause.navigationMenu.transform.Find("Tour Menu") is Transform tourButton)
            pause.RemoveNavButton(tourButton.gameObject);
        MenuGrid.Fit(menu, pause.navigationMenu.GetComponent<RectTransform>(), Rows);
        version = titleText != null ? titleText.transform.Find("Version") : null;
        if (version != null) version.gameObject.SetActive(false);   // into the credits, in Start

        MenuGrid.Place(menu, "Reset", MenuGrid.Left, 0);
        MenuGrid.Place(menu, "Credits", MenuGrid.Right, 0);
        var resetRect = (RectTransform)reset.transform;

        // Start Tour (with its calls) and Select File, a copy of it without
        // them, sized and lettered as the settings buttons.
        start.transform.SetParent(menu, false);
        start.transform.localScale = reset.transform.localScale;
        Restyle(start, reset);
        MenuGrid.Place(menu, "Start Tour", MenuGrid.Left, 1);
        var select = Instantiate(start.gameObject, menu, false).GetComponent<Button>();
        select.name = "Select File";
        for (int i = 0; i < select.onClick.GetPersistentEventCount(); i++)
            select.onClick.SetPersistentListenerState(i, UnityEngine.Events.UnityEventCallState.Off);
        select.onClick.RemoveAllListeners();
        select.onClick.AddListener(OpenBrowser);
        Text selectText = select.GetComponentInChildren<Text>(true);
        if (selectText != null) selectText.text = "Select File";
        MenuGrid.Place(menu, "Select File", MenuGrid.Right, 1);

        // Volume: the caption in the left cell, the slider in the right one.
        if (volume != null)
        {
            Text caption = EventSpeedRow.MakeCaption(reset, titleText, new Vector2(MenuGrid.Left, MenuGrid.RowY(Rows - 1)), "Volume Caption");
            if (caption != null) caption.text = "Volume";
            if (volume.transform.Find("Volume") is Transform own) own.gameObject.SetActive(false);
            var rt = (RectTransform)volume.transform;
            rt.anchorMin = resetRect.anchorMin;
            rt.anchorMax = resetRect.anchorMax;
            rt.pivot = resetRect.pivot;
            rt.sizeDelta = new Vector2(MenuGrid.Cell * resetRect.localScale.x / Mathf.Max(1e-6f, rt.localScale.x), rt.sizeDelta.y);
            rt.anchoredPosition = new Vector2(MenuGrid.Right, MenuGrid.RowY(Rows - 1));
            EventSpeedRow.FitHandleToCell(volume, resetRect);
        }

        lists[2].name = NameRow(lists[2].caption, 2);
    }

    // A button lettered as another (font and size).
    private static void Restyle(Button button, Button like)
    {
        Text t = button.GetComponentInChildren<Text>(true), l = like.GetComponentInChildren<Text>(true);
        if (t == null || l == null) return;
        t.font = l.font;
        t.fontSize = l.fontSize;
        t.resizeTextForBestFit = l.resizeTextForBestFit;
        t.resizeTextMaxSize = l.resizeTextMaxSize;
        t.resizeTextMinSize = l.resizeTextMinSize;
    }

    private Text NameRow(string caption, int row)
    {
        var go = new GameObject(caption + " File", typeof(RectTransform));
        go.transform.SetParent(menu, false);
        var rt = (RectTransform)go.transform;
        var startRect = (RectTransform)start.transform;
        rt.anchorMin = startRect.anchorMin;
        rt.anchorMax = startRect.anchorMax;
        rt.pivot = new Vector2(0.5f, 0.5f);
        float inset = MenuGrid.Margin * 2f;   // the text in from the panel's edges
        rt.sizeDelta = new Vector2(MenuGrid.Both - 2f * inset, MenuGrid.Row);
        rt.anchoredPosition = new Vector2(MenuGrid.Middle, MenuGrid.RowY(row));
        var text = go.AddComponent<Text>();
        Text buttonText = menu.Find("Reset")?.GetComponentInChildren<Text>(true);
        text.font = titleText != null ? titleText.font : Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        text.color = titleText != null ? titleText.color : Color.white;
        int size = buttonText != null ? buttonText.fontSize : 24;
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

    // "Model  ePIC": what the list's dropdown shows (also a file loaded
    // without being listed, e.g. by a tour).
    private void ShowNames()
    {
        foreach (FileList l in lists)
        {
            if (l.name == null) continue;
            FileBrowser.Source s = l.source();
            TMP_Dropdown d = s != null ? s.dropdown : null;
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
    private IEnumerator Start()
    {
        yield return null;   // after every Start: the lists and their browsers are made
        if (lists.Count == 0) yield break;
        // the version line (set by now) into the credits' top bar
        if (version != null && version.GetComponent<Text>() is Text v) CreditsView.AddVersion(pause.credits, v.text);
        foreach (FileList l in lists) if (l.source() == null) yield break;
        browser = new FileBrowser.Source
        {
            title = "Files",
            style = start,
            panel = menu.Find("Panel")?.GetComponent<Graphic>(),
            titleColour = titleText,
            count = () => { ListEntries(); return entries.Count; },
            path = Path,
            isUser = i => From(i, (s, j) => s.isUser != null && s.isUser(j)),
            isSelected = IsSelected,
            kind = i => i >= 0 && i < entries.Count ? (entries[i].list == lists[2] ? "tour" : "scene") : null,
            pick = Pick,
            addFile = AddFile,
            removeUser = i => { if (i >= 0 && i < entries.Count) entries[i].list.source().removeUser?.Invoke(entries[i].index); },
        };
        ShowNames();
    }

    private void OpenBrowser()
    {
        if (browser != null) FileBrowser.Open(browser, lastFolder ?? "");
    }

    // Every list's entries, afresh (files are added and removed). The event
    // list is left out: it has the same scene files as the model list (the
    // one-tree layout, SceneFiles), and Pick sends those with events there.
    private void ListEntries()
    {
        entries.Clear();
        foreach (FileList l in lists)
        {
            if (l == lists[1]) continue;
            FileBrowser.Source s = l.source();
            int n = s != null && s.dropdown != null ? s.dropdown.options.Count : 0;
            for (int i = 0; i < n; i++) entries.Add((l, i));
        }
    }

    private T From<T>(int i, System.Func<FileBrowser.Source, int, T> ask) =>
        i >= 0 && i < entries.Count ? ask(entries[i].list.source(), entries[i].index) : default;

    // "Particle Physics/BNL/EIC/ePIC Events"
    private string Path(int i)
    {
        if (i < 0 || i >= entries.Count) return "";
        var (l, j) = entries[i];
        FileBrowser.Source s = l.source();
        string p = s.path != null ? s.path(j) : null;
        if (string.IsNullOrEmpty(p)) p = s.dropdown.options[j].text ?? "";
        return p;
    }

    // The event list's entry for the same file as model list entry j, or -1.
    private int EventIndexOf(int j)
    {
        string full = models.FullPathOf(j);
        TMP_Dropdown e = events.BrowserSource?.dropdown;
        if (full == null || e == null) return -1;
        for (int k = 0; k < e.options.Count; k++)
            if (string.Equals(events.FullPathOf(k), full, System.StringComparison.OrdinalIgnoreCase)) return k;
        return -1;
    }

    private bool IsSelected(int i)
    {
        if (i < 0 || i >= entries.Count) return false;
        var (l, j) = entries[i];
        FileBrowser.Source s = l.source();
        if (s.dropdown != null && s.dropdown.value == j) return true;
        if (l != lists[0]) return false;
        int k = EventIndexOf(j);
        return k >= 0 && events.BrowserSource.dropdown.value == k;
    }

    // As from the list's own browser: the selected file again reloads it;
    // another is selected, and it loads. One scene at a time: a scene file
    // with events goes to the event list (which loads its still objects as
    // the model); any other to the model list, after the previous scene's
    // events are cleared (its moving objects, if any, then load as its events).
    private void Pick(int i)
    {
        if (i < 0 || i >= entries.Count) return;
        var (l, j) = entries[i];
        string p = Path(i);
        int slash = p.LastIndexOf('/');
        lastFolder = slash > 0 ? p.Substring(0, slash) : "";
        if (l == lists[0])
        {
            string full = models.FullPathOf(j);
            int k = full != null && SceneFiles.HasEvents(full) ? EventIndexOf(j) : -1;
            if (k >= 0) { l = lists[1]; j = k; }
            else events.ClearEventFile();
        }
        FileBrowser.Source s = l.source();
        if (s.dropdown.value == j) s.reselected?.Invoke(j);
        else s.dropdown.value = j;
        ShowNames();
    }

#if VIRTUE_DEV
    // For checks (DevClicks "FileMenu.PickNamed=x|Rose Galaxy"): picks the
    // first file of that name, as the browser would ("Tours|..." a tour,
    // any other folder text a scene file).
    public void PickNamed(string spec)
    {
        int bar = spec.IndexOf('|');
        if (bar < 0 || browser == null) return;
        string folder = spec.Substring(0, bar), name = spec.Substring(bar + 1);
        ListEntries();
        for (int i = 0; i < entries.Count; i++)
        {
            string p = Path(i);
            if ((entries[i].list == lists[2]) == (folder == "Tours") && p.Substring(p.LastIndexOf('/') + 1) == name) { Pick(i); return; }
        }
        Debug.LogWarning("FileMenu: no " + spec);
    }
#endif

    // Add File: the picked file goes to the list of its kind (FileKinds).
    private void AddFile()
    {
        NativeFilePicker.PickFile(path =>
        {
            if (path == null) return;
            // One-tree files by their extension; a scene with events to the
            // event list. Anything else by its contents (FileKinds).
            string kind = SceneFiles.IsTourPath(path) ? "Tours"
                : SceneFiles.IsScenePath(path) ? (SceneFiles.HasEvents(path) ? "Events" : "Models")
                : FileKinds.Folder(path);
            switch (kind)
            {
                case "Models": lastFolder = ""; events.ClearEventFile(); models.AddPickedFile(path); break;
                case "Events": lastFolder = ""; events.AddPickedFile(path); break;
                case "Tours": lastFolder = ""; tours.AddPickedFile(path); break;
                default:
                    if (models.errorText != null)
                        models.errorText.text = "Not a VIRTUE model, event or tour file";
                    break;
            }
        });
    }

}
