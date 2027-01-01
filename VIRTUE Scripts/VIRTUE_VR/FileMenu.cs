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
//   [          Select File           ]
//   [   Reset    ][     Credits     ]
//   [  Controls  ] Volume ----o----
//
// Select File (new) across both columns; the rows start
// in the version line's row (the version line moved into the credits' top
// bar), and the panel is a row shorter. Laid out a frame after the scene's
// Start. Added in code, so the scene isn't edited. (The name tags' switch
// is in the camera menu: PauseMenu.)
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

        // The scene's rows, from the version's under the title (the version
        // goes into the credits) down: Reset's and the one under it. The
        // right column is the volume slider's cell in the scene (its x and
        // width, in menu units).
        float row1 = reset.anchoredPosition.y + Row, row2 = row1 - Row, row3 = row2 - Row;
        float rightWidth = volume.sizeDelta.x * volume.localScale.x;
        float rightLeft = volume.anchoredPosition.x - volume.pivot.x * rightWidth;   // (the right cell's left edge)
        float leftWidth = reset.sizeDelta.x * reset.localScale.x;
        float leftLeft = reset.anchoredPosition.x - reset.pivot.x * leftWidth;      // (the left cell's left edge)
        float leftX = reset.anchoredPosition.x;

        // Select File (a copy of Reset without its call) across both columns,
        // as the other editions have it at the top. The tour menu's Start
        // Tour stays there, hidden, and starts a picked older tour.
        Button select = SelectButton(reset.gameObject);
        var rt = (RectTransform)select.transform;
        float both = rightLeft + rightWidth - leftLeft;
        rt.sizeDelta = new Vector2(both / rt.localScale.x, rt.sizeDelta.y);
        rt.anchoredPosition = new Vector2(leftLeft + rt.pivot.x * both, row1);
        Text t = select.GetComponentInChildren<Text>(true);
        if (t != null) t.horizontalOverflow = HorizontalWrapMode.Overflow;

        // Reset and Credits under it, Controls and the volume slider below.
        reset.anchoredPosition = new Vector2(leftX, row2);
        credits.sizeDelta = new Vector2(rightWidth / credits.localScale.x, credits.sizeDelta.y);
        credits.anchoredPosition = new Vector2(rightLeft + credits.pivot.x * rightWidth, row2);
        controls.anchoredPosition = new Vector2(leftX, row3);
        PauseMenu.PlaceSliderInCell(volume, row3, 55f);
        // The row left empty at the bottom goes.
        Grow(panel, -Row);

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
    public void DevOpenBrowser() => OpenFiles();
#endif
}
