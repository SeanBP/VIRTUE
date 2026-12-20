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
    public GameObject AudioSource;
    public GameObject menuText;

    // Was hidden on macOS when opening the manual failed in Steam builds; the
    // manual now opens through VirtueCore.Shared.OpenFile. Kept so the
    // scene's reference stays valid.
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
    private float offset = 2000f;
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

    void Start()
    {
        VirtueCore.Shared.MusicShuffle.Volume = previousVolume;
        HUDs = GameObject.FindGameObjectsWithTag("HUD");

        InitializeMenuPositions();
        MoveMenusToUnselectedPositions();
        currentActiveMenu = null;
        fsText.text = Screen.fullScreen ? "Exit Fullscreen" : "Enter Fullscreen";
        Pause();

        // Found after the initial Pause() above on purpose: that first
        // Pause() runs before the loaders have built their lists, so its
        // RefreshFileLists() call is skipped (these are still null).
        tourMaker = FindAnyObjectByType<TourMaker>();
        componentMaker = FindAnyObjectByType<ComponentMaker>();
        eventLoader = FindAnyObjectByType<EventLoader>();
        ErrorMessage.EnableClickToDismiss(errorText);
        VirtueCore.Shared.CreditsView.Attach(credits, "platformer");
        VirtueCore.Shared.CreditsView.AttachControls(controls, "desktop");

        // The data folder (Browse / Open / Default) is in the file windows'
        // bottom bar.
        VirtueCore.Shared.FileBrowser.DataFolder = new VirtueCore.Shared.FileBrowser.FolderBar
        {
            changed = RefreshFileLists,
            showError = message => { if (errorText != null) errorText.text = message; }
        };
        // The switch for all name tags (the model's and the events'), made
        // like the fullscreen button and in the row under it; then the menu
        // laid out around its grid (SettingsMenuLayout).
        Transform fullscreenButton = mainMenu.transform.Find("Toggle Fullscreen");
        Button tagsButton = VirtueCore.Shared.SettingsMenuButton.Add(mainMenu.GetComponent<RectTransform>(),
            fullscreenButton != null ? fullscreenButton.GetComponent<Button>() : null,
            "Name Tags", NameTagsCaption());
        if (tagsButton != null)
        {
            tagsText = tagsButton.GetComponentInChildren<Text>(true);
            tagsButton.onClick.AddListener(() =>
            {
                VirtueCore.Events.NameTagLabel.Shown = !VirtueCore.Events.NameTagLabel.Shown;
                if (tagsText != null) tagsText.text = NameTagsCaption();
            });
        }
        ArrangeModelMenu();
        MakeLogosToggleMenu();
        // Level with the navigation menu; the slide-in position moves with it.
        float settingsShift = VirtueCore.Shared.SettingsMenuLayout.Arrange(mainMenu.GetComponent<RectTransform>(),
            navigationMenu.GetComponent<RectTransform>());
        initialMenuPositions[mainMenu] += new Vector3(0f, settingsShift, 0f);
        // The event menu too (its speed row made it about as tall already).
        float eventShift = VirtueCore.Shared.SettingsMenuLayout.MatchHeight(eventMenu.GetComponent<RectTransform>(),
            navigationMenu.GetComponent<RectTransform>());
        initialMenuPositions[eventMenu] += new Vector3(0f, eventShift, 0f);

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
    // button goes and the rest close up: the model list across the top, the
    // Expand slider (its caption above it) across the row under it, then the
    // grids and Cutaway down the left and Model, Figures and Wireframe down
    // the right.
    private void ArrangeModelMenu()
    {
        Transform menu = modelMenu.transform;
        Transform tags = menu.Find("Toggle Name Tags");
        if (tags != null) tags.gameObject.SetActive(false);
        if (componentMaker != null)
            VirtueCore.Models.Cutaway.AddButton(menu.Find("Toggle Model")?.GetComponent<Button>(), componentMaker.ToggleCutaway);
        PlaceModelMenuItem(menu, "Model Dropdown", -130f, 140f, 230f);
        VirtueCore.Shared.SettingsMenuLayout.PlaceSliderInCell(menu.Find("Explode")?.GetComponent<Slider>(), -130f, 95f, 220f, 30f);
        PlaceModelMenuItem(menu, "1m Grid", -190f, 80f, 110f);
        PlaceModelMenuItem(menu, "5m Grid", -190f, 50f, 110f);
        PlaceModelMenuItem(menu, "GridRenderToggle", -190f, 50f, 110f);
        PlaceModelMenuItem(menu, "Toggle Model", -75f, 80f, 120f);
        PlaceModelMenuItem(menu, "Toggle Figures", -75f, 50f, 120f);
        PlaceModelMenuItem(menu, "Toggle Lines", -75f, 20f, 120f);
        PlaceModelMenuItem(menu, "Toggle Cutaway", -190f, 20f, 110f);
    }

    private static void PlaceModelMenuItem(Transform menu, string name, float x, float y, float width)
    {
        if (!(menu.Find(name) is RectTransform item)) return;
        item.anchoredPosition = new Vector2(x, y);
        item.sizeDelta = new Vector2(width, item.sizeDelta.y);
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
            fsText.text = Screen.fullScreen ? "Exit Fullscreen" : "Enter Fullscreen";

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
        if (Input.GetKeyDown(KeyCode.V)) ToggleMute(); // Mute/unmute feature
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
        fsText.text = Screen.fullScreen ? "Exit Fullscreen" : "Enter Fullscreen";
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
            Cursor.lockState = CursorLockMode.Locked;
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
