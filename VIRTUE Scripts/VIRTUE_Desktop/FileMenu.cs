using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using VirtueCore.Shared;

// The file controls, in the settings menu (the tour menu and its button in
// the navigation menu are no longer used):
//
//                        Settings Menu
//   Tour  Beamline Tour       [ Start Tour ][ Select File ]
//        Volume  ----o----    [   Manual   ][    Reset    ]
//    Move Speed  --o------    [  Controls  ][   Credits   ]
//   Sensitivity  ---o-----    [ Fullscreen ][ Orbit Mouse ]
//
// The tour in use by name, Start Tour (the scene's, moved here) and Select
// File; Fullscreen half a row wide beside the Orbit Mouse / Fly Mouse switch
// (OrbitMouse); the version line moved into the credits' top bar.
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
        public Text name;                     // its name in the menu (the tour's only)
    }

    private readonly List<FileList> lists = new List<FileList>();
    private readonly List<(FileList list, int index)> entries = new List<(FileList, int)>();
    private FileBrowser.Source browser;
    private string lastFolder;                // the folder of the file picked last
    private RectTransform settings;
    private Text orbitText;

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
            isSelected = i => From(i, (s, j) => s.dropdown != null && s.dropdown.value == j),
            pick = Pick,
        };

        if (!BuildSettings(pause, start)) yield break;
        ShowNames();
    }

    // ---- The settings menu ----
    private bool BuildSettings(PauseMenu pause, RectTransform start)
    {
        RectTransform manual = ButtonCalled(settings, "Manual"), reset = ButtonCalled(settings, "Reset");
        RectTransform controls = ButtonCalled(settings, "Controls"), credits = ButtonCalled(settings, "Credits");
        RectTransform fullscreen = pause.fsText != null ? pause.fsText.GetComponentInParent<Button>(true)?.transform as RectTransform : null;
        if (manual == null || reset == null || controls == null || credits == null || fullscreen == null) return false;
        float row = manual.anchoredPosition.y - controls.anchoredPosition.y;
        if (row <= 1f) row = 30f;
        float top = manual.anchoredPosition.y + row;
        Text style = manual.GetComponentInChildren<Text>(true);

        // Start Tour (with its calls) and Select File on a new top row.
        start.SetParent(settings, false);
        Cell(start, manual, new Vector2(manual.anchoredPosition.x, top), style);
        Button select = Copy(manual, "Select File", reset, top, style);
        select.onClick.AddListener(OpenBrowser);

        // Fullscreen half as wide, Orbit Mouse beside it.
        Cell(fullscreen, controls, new Vector2(controls.anchoredPosition.x, fullscreen.anchoredPosition.y), null);
        Button orbit = Copy(manual, "Orbit Mouse", credits, fullscreen.anchoredPosition.y, style);
        orbitText = orbit.GetComponentInChildren<Text>(true);
        orbit.onClick.AddListener(() => { OrbitMouse.Toggle(); ShowOrbit(); });
        ShowOrbit();
        Widen(style, new[] { start, manual, controls, fullscreen },
                     new[] { (RectTransform)select.transform, reset, credits, (RectTransform)orbit.transform });

        // The tour's name, left of the new row, as the sliders' captions.
        Text captionStyle = SliderRow.CaptionOf(settings.Find("Speed")?.GetComponent<Slider>()) ?? style;
        lists[2].name = NameText(captionStyle);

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
        pause.RearrangeSettings((RectTransform)lists[2].name.transform);
        foreach (Slider s in settings.GetComponentsInChildren<Slider>(true)) SliderRow.Fit(s);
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

    // Both columns as wide as the longest caption either can show, the
    // right column's right edge and the gap between them as they were (the
    // menu widens to the left: SettingsMenuLayout).
    private static readonly string[] Captions =
        { "Start Tour", "Select File", "Manual", "Reset", "Controls", "Credits", "Fullscreen", "Windowed", "Orbit Mouse", "Fly Mouse" };
    private const float CaptionPadding = 10f;

    private static void Widen(Text style, RectTransform[] left, RectTransform[] right)
    {
        if (style == null) return;
        RectTransform l = left[1], r = right[1];
        float width = r.sizeDelta.x;
        float need = width;
        var settings = style.GetGenerationSettings(Vector2.zero);
        foreach (string c in Captions)
            need = Mathf.Max(need, style.cachedTextGeneratorForLayout.GetPreferredWidth(c, settings) / style.pixelsPerUnit
                                   + 2f * CaptionPadding);
        need = Mathf.Ceil(need);
        if (need <= width) return;
        float gap = (r.anchoredPosition.x - r.pivot.x * width) - (l.anchoredPosition.x + (1f - l.pivot.x) * l.sizeDelta.x);
        float rightEdge = r.anchoredPosition.x + (1f - r.pivot.x) * width;
        float rightX = rightEdge - (1f - r.pivot.x) * need;
        float leftX = rightEdge - need - gap - (1f - l.pivot.x) * need;
        foreach (RectTransform rt in right) rt.sizeDelta = new Vector2(need, rt.sizeDelta.y);
        foreach (RectTransform rt in right) rt.anchoredPosition = new Vector2(rightX, rt.anchoredPosition.y);
        foreach (RectTransform rt in left) rt.sizeDelta = new Vector2(need, rt.sizeDelta.y);
        foreach (RectTransform rt in left) rt.anchoredPosition = new Vector2(leftX, rt.anchoredPosition.y);
    }

    private void ShowOrbit()
    {
        // What the next press gives, as the other switches.
        string text = OrbitMouse.On ? "Fly Mouse" : "Orbit Mouse";
        if (orbitText != null && orbitText.text != text) orbitText.text = text;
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
        text.resizeTextForBestFit = true;   // a long name shrinks, then takes two lines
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
            string text = "<b>" + l.caption + "</b>   " + shown;
            if (l.name.text != text) l.name.text = text;
        }
    }

    private void Update()
    {
        if (settings != null && settings.gameObject.activeInHierarchy) { ShowNames(); ShowOrbit(); }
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
}
