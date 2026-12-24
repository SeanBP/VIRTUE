using TMPro;
using UnityEngine;
using UnityEngine.UI;
using VirtueCore.Shared;

// The file controls in the settings menu: the shared code is in the core
// package (VirtueCore.SceneLoading.FileMenuBase); here is what the phone
// needs: the menu on the phone's grid (MenuGrid), and Add File (the native
// file picker).
//
//           Settings Menu
//      Volume     ------o------
//   Tour  EIC Tour (Detailed)
//   [ Start Tour ][ Select File ]
//   [   Reset    ][   Credits   ]
//
// Four rows, as the model and event menus, and the navigation menu, one
// button shorter, as tall as they are. Laid out after every Awake and before
// any Start (PauseMenu.Start records where the menus are). The model and
// event menus close up their own list rows (ComponentMaker, EventLoader).
public class FileMenu : VirtueCore.SceneLoading.FileMenuBase
{
    private const int Rows = 4;   // as the model and event menus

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
    protected override string NameGap => "   ";

    // ---- The menu, on the grid ----
    // Bottom up: Reset and Credits, Start Tour and Select File, the tour's
    // name across both columns, the Volume row; the title above them.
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

        TourName = NameRow("Tour", 2);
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

    private Text NameRow(string caption, int row)
    {
        var go = new GameObject(caption + " File", typeof(RectTransform));
        go.transform.SetParent(settings, false);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = startTour.anchorMin;
        rt.anchorMax = startTour.anchorMax;
        rt.pivot = new Vector2(0.5f, 0.5f);
        float inset = MenuGrid.Margin * 2f;   // the text in from the panel's edges
        rt.sizeDelta = new Vector2(MenuGrid.Both - 2f * inset, MenuGrid.Row);
        rt.anchoredPosition = new Vector2(MenuGrid.Middle, MenuGrid.RowY(row));
        var text = go.AddComponent<Text>();
        Text buttonText = settings.Find("Reset")?.GetComponentInChildren<Text>(true);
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
                case "Tours": lastFolder = ""; tours.AddPickedFile(path); break;
                default:
                    if (models.errorText != null)
                        models.errorText.text = "Not a VIRTUE model, event or tour file";
                    break;
            }
        });
    }
}
