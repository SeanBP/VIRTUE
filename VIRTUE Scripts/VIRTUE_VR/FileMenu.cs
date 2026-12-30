using TMPro;
using UnityEngine;
using UnityEngine.UI;
using VirtueCore.Shared;

// The file controls in the settings menu: the shared code is in the core
// package (VirtueCore.SceneLoading.FileMenuBase); here is VR's layout, on the
// hand-held menus (laid out from their top-left corners in their own units,
// rows 3 apart):
//
//              Settings Menu
//   Tour  EIC Tour (Detailed)
//   [   Reset    ][   Start Tour    ]
//   [  Credits   ][   Select File   ]
//   [  Controls  ] Volume ----o----
//
// The tour in use by name (in the version line's row), Start Tour (the
// scene's, moved here) and Select File (new) in the right column, on the
// scene's rows; the version line moved into the credits' top bar. Laid out
// a frame after the scene's Start. Added in code, so the scene isn't
// edited. (The name tags' switch is in the camera menu: PauseMenu.)
public class FileMenu : VirtueCore.SceneLoading.FileMenuBase
{
    // VR uses the 4.0.0 one-tree layout (SceneFiles): scene files and tours
    // together, by subject, in StreamingAssets and the data folder.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Layout() => SceneFiles.TreeLayout = true;

    // Again each time the scene reloads: VR's Quit Tour (and Reset) reload
    // it, and the File menu goes with the old scene.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        Add();
        UnityEngine.SceneManagement.SceneManager.sceneLoaded += (scene, mode) => Add();
    }

    private static void Add()
    {
        if (FindAnyObjectByType<TourMaker>(FindObjectsInactive.Include) == null) return;
        if (FindAnyObjectByType<FileMenu>(FindObjectsInactive.Include) != null) return;
        new GameObject("FileMenu").AddComponent<FileMenu>();
    }

    private const float Row = 3f;

    private TourMaker tours;
    private PauseMenu pause;

    protected override void Awake()
    {
        tours = FindAnyObjectByType<TourMaker>(FindObjectsInactive.Include);
        pause = FindAnyObjectByType<PauseMenu>(FindObjectsInactive.Include);
        base.Awake();
    }

    protected override TMP_Dropdown TourDropdown => tours != null ? tours.tourDropdown : null;
    protected override FileBrowser.Source TourSource => tours != null ? tours.BrowserSource : null;

    protected override GameObject SettingsMenu => pause != null ? pause.mainMenu : null;
    protected override GameObject NavigationMenu => pause != null ? pause.navigationMenu : null;
    protected override GameObject ControlsWindow => pause != null ? pause.controls : null;
    protected override GameObject CreditsWindow => pause != null ? pause.credits : null;

    // The navigation menu's Tour Menu button gone: the buttons below it come
    // up a row and its panel loses a row at the bottom.
    protected override void RemoveNavButton(GameObject button)
    {
        if (button == null || !(button.transform is RectTransform rt) || !(rt.parent is RectTransform nav)) return;
        float row = rt.sizeDelta.y * rt.localScale.y, y = rt.anchoredPosition.y;
        button.SetActive(false);
        foreach (RectTransform child in nav)
        {
            if (child == rt || child.name == "Panel" || child.name == "MenuContainer") continue;
            if (child.anchoredPosition.y < y - row * 0.5f)
                child.anchoredPosition += new Vector2(0f, row);
        }
        if (nav.Find("Panel") is RectTransform panel) Grow(panel, -row);
    }

    // VR's menus close up their own rows (top down), here.
    protected override bool ClosesUpListRows => false;
    protected override string NameGap => "   ";

    // In the settings menu's colors (the tour menu isn't shown in VR).
    protected override void ConfigureBrowser(FileBrowser.Source source)
    {
        source.panel = settings.Find("Panel")?.GetComponent<Graphic>();
        source.titleColour = settings.Find("MenuTitle")?.GetComponent<Graphic>();
    }

    // ---- The settings menu ----
    protected override bool LayOutMenu()
    {
        RectTransform reset = settings.Find("Reset") as RectTransform;
        RectTransform credits = settings.Find("Credits") as RectTransform;
        RectTransform controls = settings.Find("Controls") as RectTransform;
        RectTransform volume = settings.Find("Volume") as RectTransform;
        RectTransform panel = settings.Find("Panel") as RectTransform;
        if (reset == null || credits == null || controls == null || volume == null || panel == null) return false;

        // The scene's rows: the version's under the title is the tour's,
        // then Reset's and the two under it. The right column is the volume
        // slider's cell in the scene (its x and width, in menu units).
        float tourY = reset.anchoredPosition.y + Row;
        float row1 = reset.anchoredPosition.y, row2 = row1 - Row, row3 = row2 - Row;
        float rightX = volume.anchoredPosition.x, rightWidth = volume.sizeDelta.x * volume.localScale.x;
        credits.anchoredPosition = new Vector2(reset.anchoredPosition.x, row2);
        controls.anchoredPosition = new Vector2(reset.anchoredPosition.x, row3);
        PauseMenu.PlaceSliderInCell(volume, row3, 55f);

        // Start Tour (with its calls) and Select File (a copy of Reset
        // without its call) in the right column, as Reset's buttons.
        RectTransform start = startTour;
        start.SetParent(settings, false);
        start.anchorMin = reset.anchorMin;
        start.anchorMax = reset.anchorMax;
        start.pivot = reset.pivot;
        start.localScale = reset.localScale;
        start.sizeDelta = new Vector2(rightWidth / reset.localScale.x, reset.sizeDelta.y);
        start.anchoredPosition = new Vector2(rightX, row1);
        start.gameObject.SetActive(true);
        Letter(start, reset);

        var select = Instantiate(reset.gameObject, settings, false).GetComponent<Button>();
        select.name = "Select File";
        for (int i = 0; i < select.onClick.GetPersistentEventCount(); i++)
            select.onClick.SetPersistentListenerState(i, UnityEngine.Events.UnityEventCallState.Off);
        select.onClick.RemoveAllListeners();
        select.onClick.AddListener(OpenBrowser);
        var selectRect = (RectTransform)select.transform;
        selectRect.sizeDelta = new Vector2(rightWidth / selectRect.localScale.x, selectRect.sizeDelta.y);
        selectRect.anchoredPosition = new Vector2(rightX, row2);
        Text selectText = select.GetComponentInChildren<Text>(true);
        if (selectText != null) { selectText.text = "Select File"; selectText.horizontalOverflow = HorizontalWrapMode.Overflow; }

        // The tour's name across the row above them, from Start Tour's left
        // edge to Select File's right edge.
        float left = reset.anchoredPosition.x - reset.pivot.x * reset.sizeDelta.x * reset.localScale.x;
        float rightEdge = selectRect.anchoredPosition.x + (1f - selectRect.pivot.x) * selectRect.sizeDelta.x * selectRect.localScale.x;
        TourName = NameText(reset, left, rightEdge, tourY);

        // The version line into the credits panel's top right corner, as the
        // other editions have it in their credits' top bar.
        if (settings.Find("Version") is RectTransform version)
        {
            TMP_Text tmp = version.GetComponentInChildren<TMP_Text>(true);
            Text v = version.GetComponentInChildren<Text>(true);
            string text = tmp != null ? tmp.text : v != null ? v.text : null;
            if (!string.IsNullOrEmpty(text) && pause.credits != null)
            {
                CreditsView.AddVersion(pause.credits, text);
                version.gameObject.SetActive(false);
            }
        }

        // The model and event menus' file lists are the File menu's now:
        // their rows close up, and the navigation menu's Tour Menu goes.
        CloseUpRow(models.fileDropdown);
        CloseUpRow(events.fileDropdown);
        if (pause.navigationMenu != null && pause.navigationMenu.transform.Find("Tour Menu Button") is Transform tourButton)
            RemoveNavButton(tourButton.gameObject);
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
    private new static void CloseUpRow(TMP_Dropdown dropdown)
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

#if VIRTUE_DEV
    // For checks: the Select File button pressed (DevMenuShots).
    public void DevOpenBrowser() => OpenBrowser();
#endif
}
