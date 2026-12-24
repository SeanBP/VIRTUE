using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using VirtueCore.Shared;

// The file controls, in the settings menu (the tour menu and its button in
// the navigation menu are no longer used):
//
//                  Settings Menu
//   Tour  Beamline Tour        Volume ----o----
//   [ Start Tour ][ Select File ][   Manual   ]
//   [   Reset    ][  Controls   ][  Credits   ]
//
// The tour in use by name, Start Tour (the scene's, moved here) and Select
// File; Move Speed and Sensitivity in the controls window (CreditsView.
// AddSliders); Fullscreen and the Orbit Mode / Fly Mode switch in the camera
// menu (PauseMenu); the version line in the credits' top bar.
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
    // Lite uses the 4.0.0 one-tree layout (SceneFiles): scene files and
    // tours together, by subject, in StreamingAssets and the data folder.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Layout() => SceneFiles.TreeLayout = true;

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
        public Text name;                     // its name in the menu (the tour's only)
    }

    private readonly List<FileList> lists = new List<FileList>();
    private readonly List<(FileList list, int index)> entries = new List<(FileList, int)>();
    private FileBrowser.Source browser;
    private string lastFolder;                // the folder of the file picked last
    private RectTransform settings;

    private IEnumerator Start()
    {
        yield return null;   // after every Start: the lists, browsers and menu layouts are made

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

        CloseUpRow(models.fileDropdown);
        CloseUpRow(events.fileDropdown);
        browser = new FileBrowser.Source
        {
            title = "Files",
            style = start.GetComponent<Button>(),
            panel = tourMenu.Find("Panel")?.GetComponent<Graphic>(),
            titleColour = tourMenu.Find("Menu Text")?.GetComponent<Text>(),
            count = () => entries.Count,
            path = Path,
            isUser = i => From(i, (s, j) => s.isUser != null && s.isUser(j)),
            isSelected = IsSelected,
            kind = i => i >= 0 && i < entries.Count ? (entries[i].list == lists[2] ? "tour" : "scene") : null,
            pick = Pick,
        };
        this.models = models;
        this.events = events;

        if (!BuildSettings(pause, start)) yield break;
        ShowNames();
    }

    // ---- The settings menu ----
    private bool BuildSettings(PauseMenu pause, RectTransform start)
    {
        RectTransform manual = ButtonCalled(settings, "Manual"), reset = ButtonCalled(settings, "Reset");
        RectTransform controls = ButtonCalled(settings, "Controls"), credits = ButtonCalled(settings, "Credits");
        if (manual == null || reset == null || controls == null || credits == null) return false;
        float row = manual.anchoredPosition.y - controls.anchoredPosition.y;
        if (row <= 1f) row = 30f;
        float bottom = controls.anchoredPosition.y - row;   // the scene's bottom row (Fullscreen's, now in the camera menu)
        Text style = manual.GetComponentInChildren<Text>(true);
        Slider volume = settings.Find("Audio Slider")?.GetComponent<Slider>();
        Slider speed = settings.Find("Speed")?.GetComponent<Slider>();
        Slider sensitivity = settings.Find("Sensitivity")?.GetComponent<Slider>();
        Text captionStyle = SliderRow.CaptionOf(volume != null ? volume : speed) ?? style;

        // Start Tour (with its calls) and Select File.
        start.SetParent(settings, false);
        Cell(start, manual, manual.anchoredPosition, style);
        Button select = Copy(manual, "Select File", reset, manual.anchoredPosition.y, style);
        select.onClick.AddListener(OpenBrowser);

        // Three columns as wide as the longest caption, the right column's
        // right edge and the gap between columns as the scene has them.
        float width = CellWidth(style, reset.sizeDelta.x);
        float gap = (reset.anchoredPosition.x - reset.pivot.x * reset.sizeDelta.x)
                  - (manual.anchoredPosition.x + (1f - manual.pivot.x) * manual.sizeDelta.x);
        float rightEdge = reset.anchoredPosition.x + (1f - reset.pivot.x) * reset.sizeDelta.x;
        float Column(int i) => rightEdge - (2 - i) * (width + gap) - width * 0.5f;   // centres, left to right
        void Put(RectTransform rt, int column, int fromBottom)
        {
            rt.sizeDelta = new Vector2(width, rt.sizeDelta.y);
            rt.anchoredPosition = new Vector2(Column(column) + (rt.pivot.x - 0.5f) * width, bottom + fromBottom * row);
        }
        Put(start, 0, 1); Put((RectTransform)select.transform, 1, 1); Put(manual, 2, 1);
        Put(reset, 0, 0); Put(controls, 1, 0); Put(credits, 2, 0);

        // The top row: Volume on the right (its slider 4/5 of a column),
        // the tour's name in the rest, on one line (a long name shrinks).
        float top = bottom + 2f * row;
        // Both captions in the buttons' size, so the name has room.
        int textSize = style != null ? style.fontSize : captionStyle.fontSize;
        float left = Column(0) - width * 0.5f, nameRight = rightEdge;
        if (volume != null)
        {
            Text caption = SliderRow.CaptionOf(volume);
            if (caption != null) caption.fontSize = textSize;
            float captionWidth = caption == null ? 0f
                : (caption.preferredWidth >= 1f ? caption.preferredWidth : caption.text.Length * caption.fontSize * 0.6f) * caption.transform.localScale.x + 4f;
            float sliderLeft = rightEdge - width * 0.8f;
            nameRight = sliderLeft - SliderRow.Gap - captionWidth;
            SliderRow.Place(volume, sliderLeft, rightEdge, top, caption, nameRight);
        }
        lists[2].name = NameText(captionStyle);
        lists[2].name.fontSize = lists[2].name.resizeTextMaxSize = textSize;
        lists[2].name.resizeTextMinSize = Mathf.Max(1, Mathf.RoundToInt(textSize * 0.6f));
        var nameRect = (RectTransform)lists[2].name.transform;
        nameRect.anchorMin = nameRect.anchorMax = new Vector2(1f, 0f);
        nameRect.pivot = new Vector2(0f, 0.5f);
        nameRect.sizeDelta = new Vector2(nameRight - 2f * SliderRow.Gap - left, Mathf.Min(row, lists[2].name.fontSize * 1.3f));
        nameRect.anchoredPosition = new Vector2(left, top);

        // Move Speed and Sensitivity into the controls window.
        CreditsView.AddSliders(pause.controls, speed, sensitivity);

        // The version line into the credits.
        if (settings.Find("Version") is Transform version)
        {
            Text v = version.GetComponent<Text>();
            if (v != null) CreditsView.AddVersion(pause.credits, v.text);
            version.gameObject.SetActive(false);
        }

        // The navigation menu's Tour Menu button goes; then the menu is laid
        // out again (as tall as the navigation menu now is).
        foreach (Button b in pause.navigationMenu.GetComponentsInChildren<Button>(true))
        {
            Text t = b.GetComponentInChildren<Text>(true);
            if (t != null && t.text != null && t.text.Trim() == "Tour Menu") { pause.RemoveNavButton(b.gameObject); break; }
        }
        pause.RearrangeSettings(nameRect);
        return true;
    }

    private static RectTransform ButtonCalled(RectTransform menu, string caption)
    {
        foreach (Button b in menu.GetComponentsInChildren<Button>(true))
        {
            if (b.transform.parent != menu) continue;
            Text t = b.GetComponentInChildren<Text>(true);
            if (t != null && t.text != null && t.text.Trim() == caption) return (RectTransform)b.transform;
        }
        return null;
    }

    // In a cell of the grid, the size and anchoring of `like`.
    private static void Cell(RectTransform rt, RectTransform like, Vector2 place, Text style)
    {
        rt.anchorMin = like.anchorMin;
        rt.anchorMax = like.anchorMax;
        rt.pivot = like.pivot;
        rt.sizeDelta = like.sizeDelta;
        rt.localScale = like.localScale;
        rt.anchoredPosition = place;
        Text t = rt.GetComponentInChildren<Text>(true);
        if (t != null && style != null) { t.font = style.font; t.fontSize = style.fontSize; }
    }

    // A copy of a settings button (without its calls), in `column`'s column.
    private Button Copy(RectTransform from, string caption, RectTransform column, float y, Text style)
    {
        var b = Instantiate(from.gameObject, settings, false).GetComponent<Button>();
        b.name = caption;
        for (int i = 0; i < b.onClick.GetPersistentEventCount(); i++)
            b.onClick.SetPersistentListenerState(i, UnityEngine.Events.UnityEventCallState.Off);
        b.onClick.RemoveAllListeners();
        Cell((RectTransform)b.transform, column, new Vector2(column.anchoredPosition.x, y), style);
        Text t = b.GetComponentInChildren<Text>(true);
        if (t != null) t.text = caption;
        return b;
    }

    // The grid's columns: as wide as the longest caption, at least `least`.
    private static readonly string[] Captions = { "Start Tour", "Select File", "Manual", "Reset", "Controls", "Credits" };
    private const float CaptionPadding = 10f;

    private static float CellWidth(Text style, float least)
    {
        float need = least;
        if (style == null) return need;
        var settings = style.GetGenerationSettings(Vector2.zero);
        foreach (string c in Captions)
            need = Mathf.Max(need, style.cachedTextGeneratorForLayout.GetPreferredWidth(c, settings) / style.pixelsPerUnit
                                   + 2f * CaptionPadding);
        return Mathf.Ceil(need);
    }

    private Text NameText(Text style)
    {
        var go = new GameObject("Tour File", typeof(RectTransform));
        go.transform.SetParent(settings, false);
        var text = go.AddComponent<Text>();
        text.font = style != null ? style.font : Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        text.color = style != null ? style.color : Color.white;
        int size = style != null ? style.fontSize : 14;
        text.fontSize = size;
        text.alignment = TextAnchor.MiddleLeft;
        text.supportRichText = true;
        text.horizontalOverflow = HorizontalWrapMode.Wrap;
        text.verticalOverflow = VerticalWrapMode.Truncate;
        text.resizeTextForBestFit = true;   // a long name shrinks (the box is one line tall)
        text.resizeTextMaxSize = size;
        text.resizeTextMinSize = Mathf.Max(1, Mathf.RoundToInt(size * 0.6f));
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
            string text = "<b>" + l.caption + "</b>  " + shown;
            if (l.name.text != text) l.name.text = text;
        }
    }

    private void Update()
    {
        if (settings != null && settings.gameObject.activeInHierarchy) ShowNames();
    }

    // ---- The browser ----
    // Each file once: the scene files (the model list holds them all; the
    // event list holds the same ones) and the tours.
    private ComponentMaker models;
    private EventLoader events;

    private void OpenBrowser()
    {
        entries.Clear();
        foreach (FileList l in lists)
        {
            if (l == lists[1]) continue;   // (the same files as the model list)
            int n = l.source.dropdown != null ? l.source.dropdown.options.Count : 0;
            for (int i = 0; i < n; i++) entries.Add((l, i));
        }
        FileBrowser.Open(browser, lastFolder ?? "");
    }

    private T From<T>(int i, System.Func<FileBrowser.Source, int, T> ask) =>
        i >= 0 && i < entries.Count ? ask(entries[i].list.source, entries[i].index) : default;

    // "Particle Physics/CERN/LHC/CMS Events"
    private string Path(int i)
    {
        if (i < 0 || i >= entries.Count) return "";
        var (l, j) = entries[i];
        string p = l.source.path != null ? l.source.path(j) : null;
        if (string.IsNullOrEmpty(p)) p = l.source.dropdown.options[j].text ?? "";
        return p;
    }

    // The event list's entry for the same file as model list entry j (by
    // its label), or -1.
    private int EventIndexOf(int j)
    {
        TMP_Dropdown m = lists[0].source.dropdown, e = lists[1].source.dropdown;
        if (m == null || e == null || j < 0 || j >= m.options.Count) return -1;
        string label = m.options[j].text;
        for (int k = 0; k < e.options.Count; k++)
            if (e.options[k].text == label) return k;
        return -1;
    }

    private bool IsSelected(int i)
    {
        if (i < 0 || i >= entries.Count) return false;
        var (l, j) = entries[i];
        if (l.source.dropdown != null && l.source.dropdown.value == j) return true;
        if (l != lists[0]) return false;
        int k = EventIndexOf(j);
        return k >= 0 && lists[1].source.dropdown.value == k;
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
        if (l == lists[0] && models != null)
        {
            string full = models.FullPathOf(j);
            int k = full != null && SceneFiles.HasEvents(full) ? EventIndexOf(j) : -1;
            if (k >= 0) { l = lists[1]; j = k; }
            else events?.ClearEventFile();
        }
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
        // ("Tours" for a tour; any other folder: a scene file)
        for (int i = 0; i < entries.Count; i++)
        {
            string p = Path(i);
            if ((entries[i].list == lists[2]) == (folder == "Tours") && p.Substring(p.LastIndexOf('/') + 1) == name) { Pick(i); return; }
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
}
