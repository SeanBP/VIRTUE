using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using System.IO;
using UnityEngine.UI;
using UnityEngine.SceneManagement;
using VirtueCore.Shared;
#pragma warning disable 0618

public class PauseMenu : MonoBehaviour
{
    public bool GameIsPaused = false;

    public GameObject navigationMenu;
    public GameObject mainMenu;
    public GameObject modelMenu;
    public GameObject eventMenu;
    public GameObject cameraMenu;
    public GameObject tourMenu;

    public GameObject credits;
    public GameObject controls;
    public GameObject menuText;

    // Unlike Desktop, Lite isn't distributed through Steam, so the
    // macOS-Steam manual-opening breakage this button works around there
    // doesn't apply here -- it stays active on every platform.
    public GameObject manualButton;

    public bool HUDActive = true;
    public UnityEngine.UI.Text hudText;
    GameObject[] HUDs;

    public UnityEngine.UI.Text fsText;
    public UnityEngine.UI.Text errorText;

    private GameObject currentActiveMenu;
    private Dictionary<GameObject, Vector3> menuPositions = new Dictionary<GameObject, Vector3>();
    private Dictionary<GameObject, Vector3> initialMenuPositions = new Dictionary<GameObject, Vector3>();
    private float slideSpeed = 10f;
    private bool isTransitioning = false;
    // How far right a closed submenu waits: past the screen's edge even for
    // the widest (the camera menu's three columns).
    private float offset = 4000f;
    private bool inTour = false;
    public GameObject tourNavigationMenu;
    private float navigationMenuHideOffset = -920f;
    private float tourNavigationMenuHideOffset = -754f;

    private string pdfFileName = "VIRTUE_User_Guide_V4_0_0.pdf";

    private bool isMuted = false;
    private const float MaxMoveSpeed = 20f;

    private float previousVolume = 0.05f;

    private TourMaker tourMaker;
    private ComponentMaker componentMaker;
    private EventLoader eventLoader;

    public void ChangeVolume(float volume)
    {
        VirtueCore.Shared.MusicShuffle.Volume = volume;
    }

    public void ToggleMute()
    {
        if (isMuted)
        {
            VirtueCore.Shared.MusicShuffle.Volume = previousVolume;
            isMuted = false;
        }
        else
        {
            previousVolume = VirtueCore.Shared.MusicShuffle.Volume;
            VirtueCore.Shared.MusicShuffle.Volume = 0f;
            isMuted = true;
        }
    }

    // Lite's music (three tracks, played by MusicShuffle) has a volume
    // slider as Desktop's (0 to 0.1), which the scene doesn't have: a copy
    // of the Speed slider, above it, captioned "Volume".
    private void AddVolumeSlider()
    {
        Transform menu = mainMenu.transform;
        Slider speed = menu.Find("Speed")?.GetComponent<Slider>();
        if (speed == null || menu.Find("Audio Slider") != null) return;
        Slider volume = Instantiate(speed, menu);
        volume.name = "Audio Slider";
        volume.onValueChanged = new Slider.SliderEvent();
        volume.wholeNumbers = false;
        volume.minValue = 0f;
        volume.maxValue = 0.1f;
        volume.SetValueWithoutNotify(previousVolume);
        volume.onValueChanged.AddListener(ChangeVolume);
        var rt = (RectTransform)volume.transform;
        rt.anchoredPosition = ((RectTransform)speed.transform).anchoredPosition + new Vector2(0f, 50f);
        SetSliderCaption(volume.transform, "Volume");
    }

    void Start()
    {
        VirtueCore.Shared.MusicShuffle.Volume = previousVolume;
        HUDs = GameObject.FindGameObjectsWithTag("HUD");

        InitializeMenuPositions();
        MoveMenusToUnselectedPositions();
        currentActiveMenu = null;
        fsText.text = FullscreenCaption;
        Pause();

        // Found after the initial Pause() above on purpose: that first
        // Pause() runs before the loaders have built their lists, so its
        // RefreshFileLists() call is skipped (these are still null).
        tourMaker = FindAnyObjectByType<TourMaker>();
        componentMaker = FindAnyObjectByType<ComponentMaker>();
        eventLoader = FindAnyObjectByType<EventLoader>();
        ErrorMessage.EnableClickToDismiss(errorText);
        VirtueCore.Shared.CreditsView.Attach(credits, "platformer");
        VirtueCore.Shared.CreditsView.AttachControls(controls, "lite");

        // The data folder (Browse / Open / Default) is in the file windows'
        // bottom bar.
        VirtueCore.Shared.FileBrowser.DataFolder = new VirtueCore.Shared.FileBrowser.FolderBar
        {
            changed = RefreshFileLists,
            showError = message => { if (errorText != null) errorText.text = message; }
        };
        // The switch for all name tags (the model's and the events'), in the
        // camera menu (a copy of the gravity button, which goes: see
        // ArrangeCameraMenu); then the settings menu laid out around its grid
        // (SettingsMenuLayout).
        Transform gravityButton = cameraMenu.transform.Find("Toggle Gravity");
        if (gravityButton != null && cameraMenu.transform.Find("Toggle Name Tags") == null)
        {
            Button tagsButton = Instantiate(gravityButton.GetComponent<Button>(), cameraMenu.transform);
            tagsButton.name = "Toggle Name Tags";
            tagsButton.onClick = new Button.ButtonClickedEvent();
            var gravityRect = (RectTransform)gravityButton;
            ((RectTransform)tagsButton.transform).anchoredPosition = gravityRect.anchoredPosition - new Vector2(0f, gravityRect.sizeDelta.y);
            tagsText = tagsButton.GetComponentInChildren<Text>(true);
            if (tagsText != null) tagsText.text = NameTagsCaption();
            tagsButton.onClick.AddListener(() =>
            {
                VirtueCore.Events.NameTagLabel.Shown = !VirtueCore.Events.NameTagLabel.Shown;
                if (tagsText != null) tagsText.text = NameTagsCaption();
            });
        }
        ArrangeModelMenu();
        ArrangeCameraMenu();
        ArrangeEventMenu();
        MakeLogosToggleMenu();
        // Short captions for the walking and turning sliders (the scene's
        // "Movement Speed" and "Mouse Sensitivity"), beside Volume.
        SetSliderCaption(mainMenu.transform.Find("Speed"), "Move Speed");
        SetSliderCaption(mainMenu.transform.Find("Sensitivity"), "Sensitivity");
        AddVolumeSlider();
        // Level with the navigation menu; the slide-in position moves with it.
        float settingsShift = VirtueCore.Shared.SettingsMenuLayout.Arrange(mainMenu.GetComponent<RectTransform>(),
            navigationMenu.GetComponent<RectTransform>());
        initialMenuPositions[mainMenu] += new Vector3(0f, settingsShift, 0f);
        // The event menu too (its speed row made it about as tall already).
        float eventShift = VirtueCore.Shared.SettingsMenuLayout.MatchHeight(eventMenu.GetComponent<RectTransform>(),
            navigationMenu.GetComponent<RectTransform>());
        initialMenuPositions[eventMenu] += new Vector3(0f, eventShift, 0f);
        FitMenuSliders();

        // The models are scaled-down complexes, not full-size sites, so the
        // movement speed tops out lower than the scene's 100. Before the
        // saved settings are restored, so a saved speed is clamped to it.
        Slider speedSlider = mainMenu.transform.Find("Speed")?.GetComponent<Slider>();
        if (speedSlider != null) speedSlider.maxValue = MaxMoveSpeed;
        RestoreSettings();
    }

    // ---- Saved settings ----
    // The HUD, mute and every menu slider (volume, sensitivity, movement and
    // circling speeds...) are remembered between launches. The explode
    // slider is left to ComponentMaker, since loading a model resets it.
    private const string HudKey = "hud.active";
    private const string MutedKey = "audio.muted";

    private void RestoreSettings()
    {
        if (!SavedSettings.GetBool(HudKey, true) && HUDActive)
            ToggleHUD();

        SavedSettings.TrackSliders(gameObject, componentMaker != null ? componentMaker.explodeSlider : null);

        // After the volume slider, so muting remembers its volume.
        if (SavedSettings.GetBool(MutedKey, false) && !isMuted)
            ToggleMute();

        SavedSettings.Register(this, () =>
        {
            SavedSettings.SetBool(HudKey, HUDActive);
            SavedSettings.SetBool(MutedKey, isMuted);
        });
    }

    private static string NameTagsCaption() =>
        VirtueCore.Events.NameTagLabel.Shown ? "Hide Name Tags" : "Show Name Tags";

    // Name tags are off during a tour (its scenes are framed without them)
    // and come back as they were when it ends.
    private Text tagsText;
    private bool tagsBeforeTour;

    private void SetNameTags(bool on)
    {
        if (VirtueCore.Events.NameTagLabel.Shown != on) VirtueCore.Events.NameTagLabel.Shown = on;
        if (tagsText != null) tagsText.text = NameTagsCaption();
    }

    // The name tags' switch is in the settings menu, so the model menu's own
    // button goes, and a Figures button (the scene has no button for them)
    // is added, made like the Model one, and a Cutaway one. Then, as in
    // Desktop: the model list across the top, the Expand slider (its caption
    // above it) across the row under it, then the grids and Cutaway down the
    // left and Model, Figures and Wireframe down the right.
    private void ArrangeModelMenu()
    {
        Transform menu = modelMenu.transform;
        Transform tags = menu.Find("Toggle Name Tags");
        if (tags != null) tags.gameObject.SetActive(false);
        AddFiguresButton(menu);
        if (componentMaker != null)
            VirtueCore.Models.Cutaway.AddButton(menu.Find("Toggle Model")?.GetComponent<Button>(), componentMaker.ToggleCutaway);

        PlaceModelMenuItem(menu, "Model Dropdown", -130f, 140f, 230f);
        // The Expand slider on the row above the buttons, its caption to its left.
        Slider explode = menu.Find("Explode")?.GetComponent<Slider>();
        Text expandCaption = VirtueCore.Shared.SliderRow.CaptionOf(explode);
        Text cameraCaption = VirtueCore.Shared.SliderRow.CaptionOf(cameraMenu.transform.Find("Camera Radius")?.GetComponent<Slider>());
        if (expandCaption != null && cameraCaption != null) expandCaption.fontSize = cameraCaption.fontSize;
        VirtueCore.Shared.SliderRow.Place(explode, -170f, -20f, 110f, expandCaption, -245f);
        PlaceModelMenuItem(menu, "1m Grid", -190f, 80f, 110f);
        PlaceModelMenuItem(menu, "5m Grid", -190f, 50f, 110f);
        PlaceModelMenuItem(menu, "GridRenderToggle", -190f, 50f, 110f);
        PlaceModelMenuItem(menu, "Toggle Model", -75f, 80f, 120f);
        PlaceModelMenuItem(menu, "Toggle Figures", -75f, 50f, 120f);
        PlaceModelMenuItem(menu, "Toggle Lines", -75f, 20f, 120f);
        PlaceModelMenuItem(menu, "Toggle Cutaway", -190f, 20f, 110f);
    }

    private void AddFiguresButton(Transform menu)
    {
        Button template = menu.Find("Toggle Model")?.GetComponent<Button>();
        if (template == null || componentMaker == null || menu.Find("Toggle Figures") != null) return;
        GameObject go = Instantiate(template.gameObject, menu, false);
        go.name = "Toggle Figures";
        Button button = go.GetComponent<Button>();
        button.onClick = new Button.ButtonClickedEvent();
        button.onClick.AddListener(componentMaker.ToggleFigures);
        Text text = go.GetComponentInChildren<Text>(true);
        componentMaker.figureText = text;
        if (text != null)
            text.text = componentMaker.figures != null && componentMaker.figures.activeSelf ? "Hide Figures" : "Show Figures";
    }

    private static void SetSliderCaption(Transform slider, string text)
    {
        Text caption = slider != null ? VirtueCore.Shared.SliderRow.CaptionOf(slider.GetComponent<Slider>()) : null;
        if (caption != null) caption.text = text;
    }

    private static void PlaceModelMenuItem(Transform menu, string name, float x, float y, float width)
    {
        if (!(menu.Find(name) is RectTransform item)) return;
        item.anchoredPosition = new Vector2(x, y);
        item.sizeDelta = new Vector2(width, item.sizeDelta.y);
    }

    // The camera menu: one view button for the Front, Side and Top views and
    // their flips, then perspective (PlayerController.CycleView, as Mobile's),
    // and no gravity button (gravity comes with a platformer level:
    // PlayerController.MatchGravityToModel). On the menus' 30-unit rows:
    //   View          | Reset Camera
    //   Circle Camera | Disable HUD
    //   Recorder      | Show Name Tags
    //   Fullscreen    | Orbit Mode
    private void ArrangeCameraMenu()
    {
        Transform menu = cameraMenu.transform;
        PlayerController player = FindAnyObjectByType<PlayerController>(FindObjectsInactive.Include);
        Transform front = menu.Find("Front View");
        Button view = front != null ? front.GetComponent<Button>() : null;
        if (player != null && view != null)
        {
            view.name = "Camera View";
            view.onClick = new Button.ButtonClickedEvent();
            view.onClick.AddListener(player.CycleView);
            var caption = view.gameObject.AddComponent<ViewCaption>();
            caption.player = player;
            caption.label = view.GetComponentInChildren<Text>(true);
            foreach (string gone in new[] { "Side View", "Top View", "Flip View", "Toggle Gravity" })
            {
                Transform t = menu.Find(gone);
                if (t != null) t.gameObject.SetActive(false);
            }
            // Back on a level's ground with gravity, as at its start.
            Transform reset = menu.Find("Reset Position");
            Button resetButton = reset != null ? reset.GetComponent<Button>() : null;
            if (resetButton != null) resetButton.onClick.AddListener(player.MatchGravityToModel);
        }

        AddDisplayButtons(menu);

        // Four rows of two 120-wide button columns, Fullscreen and the
        // Orbit / Fly Mode switch on the last, the title above the rows.
        PlaceModelMenuItem(menu, "Camera View", -188f, 110f, 120f);
        PlaceModelMenuItem(menu, "Circle Camera", -188f, 80f, 120f);
        PlaceModelMenuItem(menu, "Recorder", -188f, 50f, 120f);
        PlaceModelMenuItem(menu, "Toggle Fullscreen", -188f, 20f, 120f);
        PlaceModelMenuItem(menu, "Reset Position", -68f, 110f, 120f);
        PlaceModelMenuItem(menu, "Toggle HUD", -68f, 80f, 120f);
        PlaceModelMenuItem(menu, "Toggle Name Tags", -68f, 50f, 120f);
        PlaceModelMenuItem(menu, "Orbit Mode", -68f, 20f, 120f);
        // The circling sliders are hidden: Circle Camera is set with the
        // mouse (CircleMouse), which keeps them for their values and limits.
        foreach (string name in new[] { "Camera Radius", "Camera Height", "Camera Speed" })
            if (menu.Find(name) is Transform s) s.gameObject.SetActive(false);
        const float width = 255.5f, height = 155f;
        if (menu is RectTransform rt)
        {
            rt.anchoredPosition -= new Vector2((width - rt.sizeDelta.x) * (1f - rt.pivot.x), 0f);
            rt.sizeDelta = new Vector2(width, height);
        }
        if (menu.Find("Menu Text") is RectTransform title)
        {
            // Across the menu, centred.
            title.anchorMin = new Vector2(0f, 0f);
            title.anchorMax = new Vector2(1f, 0f);
            title.pivot = new Vector2(0.5f, 0.5f);
            title.sizeDelta = new Vector2(-15f, 30f);
            title.anchoredPosition = new Vector2(0f, 140f);
            if (title.GetComponent<Text>() is Text titleText) titleText.alignment = TextAnchor.MiddleCenter;
        }
    }

    // Fullscreen, moved here from the settings menu, and the Orbit Mode /
    // Fly Mode switch (OrbitMouse), a copy of the name tags' button, both
    // made like the camera menu's own buttons.
    private void AddDisplayButtons(Transform menu)
    {
        Transform style = menu.Find("Toggle Name Tags");
        if (style == null) return;
        Text styleText = style.GetComponentInChildren<Text>(true);
        Transform fullscreen = fsText != null ? fsText.GetComponentInParent<Button>(true)?.transform : null;
        if (fullscreen != null && fullscreen.parent != menu)
        {
            fullscreen.SetParent(menu, false);
            var f = (RectTransform)fullscreen;
            var s = (RectTransform)style;
            f.anchorMin = s.anchorMin;
            f.anchorMax = s.anchorMax;
            f.pivot = s.pivot;
            f.localScale = s.localScale;
            f.sizeDelta = s.sizeDelta;
            if (styleText != null) { fsText.font = styleText.font; fsText.fontSize = styleText.fontSize; }
        }
        if (menu.Find("Orbit Mode") == null)
        {
            Button orbit = Instantiate(style.GetComponent<Button>(), menu);
            orbit.name = "Orbit Mode";
            orbit.onClick = new Button.ButtonClickedEvent();
            orbit.onClick.AddListener(OrbitMouse.Toggle);
            orbit.gameObject.AddComponent<OrbitCaption>().label = orbit.GetComponentInChildren<Text>(true);
        }
    }

    // What the switch's next press gives, as the other switches.
    private class OrbitCaption : MonoBehaviour
    {
        public Text label;

        void LateUpdate()
        {
            string text = OrbitMouse.On ? "Fly Mode" : "Orbit Mode";
            if (label != null && label.text != text) label.text = text;
        }
    }

    // Keeps the view button's caption to what its next press gives (the
    // view also changes from Reset Camera, Circle Camera and tours).
    private class ViewCaption : MonoBehaviour
    {
        public PlayerController player;
        public Text label;

        void LateUpdate()
        {
            if (player == null || label == null) return;
            string text = player.ViewCaption;
            if (label.text != text) label.text = text;
        }
    }

    // The event menu's rows, from the top under the speed row: Previous and
    // Next, Load and Animate, then Clear and the loop.
    private void ArrangeEventMenu()
    {
        Transform menu = eventMenu.transform;
        if (!(menu.Find("Load Hits") is RectTransform load) || !(menu.Find("Clear Hits") is RectTransform clear)
            || !(menu.Find("Previous Event") is RectTransform previous)) return;
        float top = load.anchoredPosition.y, middle = clear.anchoredPosition.y, bottom = previous.anchoredPosition.y;
        SetRow(menu, top, "Previous Event", "Next Event");
        SetRow(menu, middle, "Load Hits", "Animate Hits");
        SetRow(menu, bottom, "Clear Hits", "Loop Animation");
    }

    private static void SetRow(Transform menu, float y, params string[] names)
    {
        foreach (string name in names)
            if (menu.Find(name) is RectTransform item)
                item.anchoredPosition = new Vector2(item.anchoredPosition.x, y);
    }

    // Every menu slider alike (VirtueCore.Shared.SliderRow): the camera
    // menu's round handle, kept inside the slider at either end.
    private void FitMenuSliders()
    {
        foreach (GameObject menu in new[] { mainMenu, modelMenu, eventMenu, cameraMenu, tourMenu })
        {
            if (menu == null) continue;
            foreach (Slider s in menu.GetComponentsInChildren<Slider>(true))
                VirtueCore.Shared.SliderRow.Fit(s);
        }
    }

    private void InitializeMenuPositions()
    {
        initialMenuPositions[tourMenu] = tourMenu.GetComponent<RectTransform>().anchoredPosition;
        initialMenuPositions[mainMenu] = mainMenu.GetComponent<RectTransform>().anchoredPosition;
        initialMenuPositions[modelMenu] = modelMenu.GetComponent<RectTransform>().anchoredPosition;
        initialMenuPositions[eventMenu] = eventMenu.GetComponent<RectTransform>().anchoredPosition;
        initialMenuPositions[cameraMenu] = cameraMenu.GetComponent<RectTransform>().anchoredPosition;
        initialMenuPositions[navigationMenu] = navigationMenu.GetComponent<RectTransform>().anchoredPosition;
        initialMenuPositions[tourNavigationMenu] = tourNavigationMenu.GetComponent<RectTransform>().anchoredPosition;

        foreach (var menu in initialMenuPositions.Keys)
        {
            menuPositions[menu] = initialMenuPositions[menu] + new Vector3(offset, 0, 0);
        }
        
    }

    private void MoveMenusToUnselectedPositions()
    {
        foreach (var menu in menuPositions.Keys)
        {
            if ((menu == tourNavigationMenu) || (menu == navigationMenu))
            {
                menu.GetComponent<RectTransform>().anchoredPosition =
                    initialMenuPositions[menu];
                continue;
            }

            menu.GetComponent<RectTransform>().anchoredPosition =
                initialMenuPositions[menu] + new Vector3(offset, 0, 0);
        }
    }

    public void OpenMenu(GameObject menu)
    {
        if (isTransitioning) return;

        // A submenu is about to slide away (closed or swapped for another).
        DropdownUtil.CloseOpenDropdowns();

        if (currentActiveMenu == menu)
        {
            StartCoroutine(SlideMenu(currentActiveMenu, initialMenuPositions[menu] + new Vector3(offset, 0, 0)));
            currentActiveMenu = null;
            return;
        }

        if (currentActiveMenu != null)
        {
            StartCoroutine(SlideMenu(currentActiveMenu, initialMenuPositions[currentActiveMenu] + new Vector3(offset, 0, 0)));
        }

        RefreshFileLists();
        currentActiveMenu = menu;
        StartCoroutine(SlideMenu(currentActiveMenu, initialMenuPositions[menu]));
    }

    // Re-reads the model/event/tour folders so files added or removed while
    // the app is running appear in (or drop out of) the dropdowns. Called
    // whenever the menu or one of its submenus opens.
    private void RefreshFileLists()
    {
        if (componentMaker != null) componentMaker.RefreshFileList();
        if (eventLoader != null) eventLoader.RefreshFileList();
        if (tourMaker != null) tourMaker.RefreshFileList();
    }

    private IEnumerator SlideMenu(GameObject menu, Vector3 targetPosition)
    {
        isTransitioning = true;
        RectTransform menuRect = menu.GetComponent<RectTransform>();

        while (Vector3.Distance(menuRect.anchoredPosition, targetPosition) > 20f)
        {
            menuRect.anchoredPosition = Vector3.Lerp(menuRect.anchoredPosition, targetPosition, Time.deltaTime * slideSpeed);
            yield return null;
        }

        menuRect.anchoredPosition = targetPosition;
        isTransitioning = false;
    }


    void Update()
    {
        // Escape first clears an error message if one is showing; only when
        // there's nothing to clear does it toggle the menu as usual.
        bool escapePressed = Input.GetKeyDown(KeyCode.Escape);
        if (escapePressed && (VirtueCore.Shared.FileBrowser.TryClose() || ErrorMessage.TryDismiss(errorText) || VirtueCore.Shared.CreditsView.TryClose(credits)
            || VirtueCore.Shared.CreditsView.TryClose(controls)))
            escapePressed = false;
        // A file browser is open: keys are for its search box.
        if (VirtueCore.Shared.FileBrowser.IsOpen) return;

        if (!inTour)
        {
            fsText.text = FullscreenCaption;

            if (isTransitioning) return;

            if (Input.GetKeyDown(KeyCode.E) || Input.GetKeyDown(KeyCode.M) || escapePressed)
                ToggleMenu();

            if (!GameIsPaused && Input.GetKeyDown(KeyCode.R))
            {
                Cursor.lockState = Cursor.lockState == CursorLockMode.None ? CursorLockMode.Locked : CursorLockMode.None;
            }
            if (Input.GetKeyDown(KeyCode.H)) ToggleHUD();
        }
        else
        {
            if (isTransitioning) return;

            if (Input.GetKeyDown(KeyCode.E) || Input.GetKeyDown(KeyCode.M) || escapePressed)
                ToggleMenu();

            // In tours, H hides or shows the scene text box and the HUD together.
            if (Input.GetKeyDown(KeyCode.H) && tourMaker != null)
            {
                bool hide = !tourMaker.TextHidden;
                tourMaker.SetTextHidden(hide);
                if (HUDActive == hide) ToggleHUD();
            }
        }

        if (Input.GetKeyDown(KeyCode.F)) ToggleFullscreen();
        if (Input.GetKeyDown(KeyCode.V)) ToggleMute();
    }

    // Opens or closes the menu, as E, M and Escape do. Closed from the logo,
    // the cursor stays free (the keys lock it for looking around).
    private void ToggleMenu() => ToggleMenu(false);

    private void ToggleMenu(bool keepCursor)
    {
        if (isTransitioning || VirtueCore.Shared.FileBrowser.IsOpen) return;
        if (!inTour) menuText.SetActive(false);
        if (GameIsPaused)
        {
            Resume();
            if (keepCursor) Cursor.lockState = CursorLockMode.None;
        }
        else Pause();
    }

    // The VIRTUE logo on top of the menus (the normal and the tour menu)
    // opens and closes the menu too when clicked, as E does.
    private static bool IsLogo(Image image)
    {
        Sprite s = image.sprite;
        return s != null && (s.name == "LibraryLogo" || (s.texture != null && s.texture.name == "LibraryLogo"));
    }

    private void MakeLogosToggleMenu()
    {
        foreach (Image image in FindObjectsByType<Image>(FindObjectsInactive.Include))
        {
            if (!IsLogo(image)) continue;
            image.raycastTarget = true;
            Button button = image.GetComponent<Button>();
            if (button == null)
            {
                button = image.gameObject.AddComponent<Button>();
                button.transition = Selectable.Transition.None;
                Navigation none = button.navigation;
                none.mode = Navigation.Mode.None;
                button.navigation = none;
            }
            button.onClick.AddListener(() => ToggleMenu(true));
        }
    }

    // Wired to the tour start button after TourMaker.StartTour, so
    // TourMaker has already decided whether the tour could be opened.
    public void StartTour()
    {
        if (tourMaker != null && !tourMaker.TourActive) return;

        CloseTexts();
        if (!inTour) tagsBeforeTour = VirtueCore.Events.NameTagLabel.Shown;
        SetNameTags(false);
        inTour = true;
    }

    // Wired to the tour menu's Exit button. Returns to the normal menu and
    // the view the user had before the tour, without reloading the scene
    // (which used to reset everything, volume and HUD included).
    public void ExitTour()
    {
        if (inTour) SetNameTags(tagsBeforeTour);
        if (tourMaker == null)
        {
            // Reloads without forgetting the saved settings (unlike Reset).
            SavedSettings.ReloadScene();
            return;
        }

        DropdownUtil.CloseOpenDropdowns();
        tourMaker.ExitTour();
        inTour = false;

        // Exit is pressed from the open tour menu, so the game is paused;
        // the normal menu comes back open, as it was when the tour started.
        GameIsPaused = true;
        Cursor.lockState = CursorLockMode.None;
        navigationMenu.GetComponent<RectTransform>().anchoredPosition = initialMenuPositions[navigationMenu];
    }

    // Called by TourMaker when a tour fails to open, in case this ever runs
    // before TourMaker.StartTour instead of after.
    public void CancelTour()
    {
        if (inTour) SetNameTags(tagsBeforeTour);
        inTour = false;
    }

    public void Manual()
    {
        VirtueCore.Shared.OpenFile.Open(Path.Combine(Application.streamingAssetsPath, pdfFileName));
    }

    public void ToggleHUD()
    {
        HUDActive = !HUDActive;
        foreach (var hud in HUDs) hud.SetActive(HUDActive);
        hudText.text = HUDActive ? "Disable HUD" : "Enable HUD";
    }

    public void ToggleFullscreen()
    {
        Screen.fullScreen = !Screen.fullScreen;
        fsText.text = FullscreenCaption;
    }

    // What the button's next press gives (in the camera menu, beside Orbit Mode).
    private static string FullscreenCaption => Screen.fullScreen ? "Windowed" : "Fullscreen";

    // ---- The settings menu with the file controls (FileMenu) ----
    // The navigation menu's button for a menu that's no longer used, gone,
    // and its row closed up. The logo above the buttons comes down a row, so
    // the hidden menu slides down a row less, its logo showing where it did.
    public void RemoveNavButton(GameObject button)
    {
        if (button == null) return;
        var rt = button.GetComponent<RectTransform>();
        float row = rt.rect.height * navigationMenu.transform.localScale.y;
        Vector2 move = VirtueCore.Shared.SettingsMenuLayout.RemoveRow(rt);
        initialMenuPositions[navigationMenu] += (Vector3)move;
        navigationMenuHideOffset += row;
    }

    // The settings menu laid out again (FileMenu has added to its grid), and
    // the event menu made as tall as the navigation menu again.
    public void RearrangeSettings(RectTransform topLeft)
    {
        float shift = VirtueCore.Shared.SettingsMenuLayout.Arrange(mainMenu.GetComponent<RectTransform>(),
            navigationMenu.GetComponent<RectTransform>(), topLeft, false);
        initialMenuPositions[mainMenu] += new Vector3(0f, shift, 0f);
        float eventShift = VirtueCore.Shared.SettingsMenuLayout.MatchHeight(eventMenu.GetComponent<RectTransform>(),
            navigationMenu.GetComponent<RectTransform>());
        initialMenuPositions[eventMenu] += new Vector3(0f, eventShift, 0f);
    }

    void Resume()
    {
        if (isTransitioning) return;

        DropdownUtil.CloseOpenDropdowns();

        GameObject navMenu = inTour ? tourNavigationMenu : navigationMenu;

        float hideOffset = inTour
            ? tourNavigationMenuHideOffset
            : navigationMenuHideOffset;

        StartCoroutine(
            SlideMenu(
                navMenu,
                initialMenuPositions[navMenu] + new Vector3(0, hideOffset, 0)
            )
        );

        credits.SetActive(false);
        controls.SetActive(false);

        GameIsPaused = false;
        if (!inTour)
        {
            // Orbit Mouse works the camera with the cursor (OrbitMouse).
            Cursor.lockState = OrbitMouse.KeepsCursorFree ? CursorLockMode.None : CursorLockMode.Locked;
        }
    }

    void Pause()
    {
        if (isTransitioning) return;

        GameObject navMenu = inTour ? tourNavigationMenu : navigationMenu;

        RefreshFileLists();

        StartCoroutine(
            SlideMenu(
                navMenu,
                initialMenuPositions[navMenu]
            )
        );

        GameIsPaused = true;
        Cursor.lockState = CursorLockMode.None;
    }

    // Forgets the saved settings and starts over with the defaults.
    public void Reset() => SavedSettings.ClearAndReloadScene();

    public void MainMenu() => OpenMenu(mainMenu);
    public void EventMenu() => OpenMenu(eventMenu);
    public void CameraMenu() => OpenMenu(cameraMenu);
    public void ModelMenu() => OpenMenu(modelMenu);
    public void TourMenu() => OpenMenu(tourMenu);

    public void Exit() => Application.Quit();

    public void Credits()
    {
        controls.SetActive(false);
        credits.SetActive(!credits.activeSelf);
    }

    public void Controls()
    {
        credits.SetActive(false);
        controls.SetActive(!controls.activeSelf);
    }

    public void CloseTexts()
    {
        controls.SetActive(false);
        credits.SetActive(false);
    }
}
