using TMPro;
using UnityEngine;
using UnityEngine.UI;
using VirtueCore.Shared;

// The file controls in the settings menu: the shared code is in the core
// package (VirtueCore.SceneLoading.FileMenuBase); here is what the phone
// needs: the menu on the phone's grid (MenuGrid), and Add File (the native
// file picker).
//
//            Settings Menu
//      Volume      ------o------
//   [ Select File ][   Controls   ]
//   [    Reset    ][   Credits    ]
//
// Three rows and the title, level with the navigation menu's bottom (no
// taller than its rows need). Laid out after every Awake and before
// any Start (PauseMenu.Start records where the menus are). The model and
// event menus close up their own list rows (ComponentMaker, EventLoader).
public class FileMenu : VirtueCore.SceneLoading.FileMenuBase
{
    private const int Rows = 3;

    // Again each time the scene reloads (Settings > Reset reloads it, and
    // the File menu goes with the old scene).
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        Add();
        UnityEngine.SceneManagement.SceneManager.sceneLoaded += (scene, mode) => Add();
    }

    private static void Add()
    {
        TourMaker tours = FindAnyObjectByType<TourMaker>(FindObjectsInactive.Include);
        if (tours == null || tours.tourDropdown == null) return;
        if (FindAnyObjectByType<FileMenu>(FindObjectsInactive.Include) != null) return;
        new GameObject("FileMenu").AddComponent<FileMenu>();
    }

    private TourMaker tours;
    private PauseMenu pause;
    private Text titleText;
    private Transform version;                // the settings menu's version line, hidden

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
    protected override void RemoveNavButton(GameObject button) => pause.RemoveNavButton(button);

    protected override bool LaysOutBeforeStart => true;
    protected override bool ClosesUpListRows => false;

    // ---- The menu, on the grid ----
    // Bottom up: Reset and Credits, Select File and Controls, the Volume
    // row; the title above them.
    protected override bool LayOutMenu()
    {
        RectTransform menu = settings;
        Button start = startTour.GetComponent<Button>();
        titleText = menu.Find("Menu Text")?.GetComponent<Text>();
        Button reset = menu.Find("Reset")?.GetComponent<Button>();
        Slider volume = menu.Find("Audio Slider")?.GetComponent<Slider>();
        if (start == null || reset == null || pause.navigationMenu == null) return false;

        tours.tourDropdown.gameObject.SetActive(false);

        // The navigation menu loses its Tour Menu (File Menu) button first:
        // the settings menu is fitted to it.
        if (pause.navigationMenu.transform.Find("Tour Menu") is Transform tourButton)
            pause.RemoveNavButton(tourButton.gameObject);
        MenuGrid.Fit(menu, pause.navigationMenu.GetComponent<RectTransform>(), Rows);
        version = titleText != null ? titleText.transform.Find("Version") : null;
        if (version != null) version.gameObject.SetActive(false);   // into the credits, in OnListsMade

        MenuGrid.Place(menu, "Reset", MenuGrid.Left, 0);
        MenuGrid.Place(menu, "Credits", MenuGrid.Right, 0);
        var resetRect = (RectTransform)reset.transform;

        // Select File: a copy of the tour menu's Start Tour without its calls
        // (it stays there, hidden, and starts a picked older tour), sized and
        // lettered as the settings buttons. Controls beside it (the touch
        // controls window, as Lite's Controls button opens its own).
        Button select = SelectButton(start.gameObject);
        select.transform.localScale = reset.transform.localScale;
        Restyle(select, reset);
        MenuGrid.Place(menu, SelectCaption, MenuGrid.Left, 1);
        if (pause.controls != null)
        {
            Button controls = Copy((RectTransform)reset.transform, "Controls", resetRect, resetRect.anchoredPosition.y, null);
            controls.onClick.AddListener(pause.Controls);
            controls.gameObject.SetActive(true);
            Restyle(controls, reset);
            MenuGrid.Place(menu, "Controls", MenuGrid.Right, 1);
        }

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
        return true;
    }

    // The version line (set by now) into the credits' top bar.
    protected override void OnListsMade()
    {
        if (version != null && version.GetComponent<Text>() is Text v) CreditsView.AddVersion(pause.credits, v.text);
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

    // ---- The browser: in the settings menu's colors, with Add File and
    // Remove ----
    protected override void ConfigureBrowser(FileBrowser.Source source)
    {
        source.panel = settings.Find("Panel")?.GetComponent<Graphic>();
        source.titleColour = titleText;
        source.addFile = AddFile;
        source.removeUser = RemoveUserEntry;
    }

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
                case "Models": lastFolder = ""; events.ClearEventFile(); ((ComponentMaker)models).AddPickedFile(path); break;
                case "Events": lastFolder = ""; ((EventLoader)events).AddPickedFile(path); break;
                case "Tours":
                    // Started at once, as a tour picked in the window.
                    tours.AddPickedFile(path, () =>
                    {
                        FileBrowser.TryClose();
                        startTour.GetComponent<Button>()?.onClick.Invoke();
                    });
                    break;
                default:
                    if (models.errorText != null)
                        models.errorText.text = "Not a VIRTUE scene or tour file";
                    break;
            }
        });
    }
}
