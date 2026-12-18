using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using System.IO;
using System;
using UnityEngine.UI;
using UnityEngine.SceneManagement;
using static System.Net.Mime.MediaTypeNames;
using System.Diagnostics;
using UnityEngine.EventSystems;
using System.Security.Permissions;
using VirtueCore.Shared;
#pragma warning disable 0618

public class PauseMenu : MonoBehaviour
{

    private Vector2 touchStartPos;
    private bool isSwiping = false;


    public RectTransform swipeAreaImage;

    public bool GameIsPaused = false;

    public GameObject navigationMenu;
    public GameObject mainMenu;
    public GameObject modelMenu;
    public GameObject eventMenu;
    public GameObject tourMenu;
    public GameObject cameraMenu;

    public GameObject credits;
    public GameObject controls;
    public GameObject AudioSource;
    public GameObject menuText;

    public bool HUDActive = true;
    public UnityEngine.UI.Text hudText;
    GameObject[] HUDs;

    public UnityEngine.UI.Text fsText;

    private GameObject currentActiveMenu;
    private Dictionary<GameObject, Vector3> menuPositions = new Dictionary<GameObject, Vector3>();
    private Dictionary<GameObject, Vector3> initialMenuPositions = new Dictionary<GameObject, Vector3>();
    private float slideSpeed = 10f;
    private bool isTransitioning = false;
    private float offset = 3000f;
    private float containerOffset = -1015f;
    public GameObject swiper;


    public UnityEngine.UI.Text errorText;

    private string pdfFileName = "VIRTUE_User_Guide_V4_0_0.pdf";

    public void ChangeVolume(float volume)
    {
        VirtueCore.Shared.MusicShuffle.Volume = volume;
    }

    void Start()
    {
        // Explicit frame rate, with Optimized Frame Pacing (Swappy) off in
        // Player Settings: Swappy was seen holding every frame for ~340 ms
        // (under 3 fps) with the CPU and GPU nearly idle. Without a target,
        // Android would otherwise run at Unity's 30 fps default.
        UnityEngine.Application.targetFrameRate = 60;

        VirtueCore.Shared.MusicShuffle.Volume = 0.05f;
        HUDs = GameObject.FindGameObjectsWithTag("HUD");

        AddNameTagsButton();
        InitializeMenuPositions();
        MoveMenusToUnselectedPositions();
        currentActiveMenu = null;

        SetMenu(navigationMenu, initialMenuPositions[navigationMenu] + new Vector3(0, containerOffset, 0));
        GameIsPaused = false;

        PlaceMessages();
        PlaceColorbar();
        ErrorMessage.EnableClickToDismiss(errorText);
        VirtueCore.Shared.CreditsView.Attach(credits);
        VirtueCore.Shared.CreditsView.AttachControls(controls, "mobile");

        RestoreSettings();
    }

    // The switch for all name tags (the model's and the events'), in a new
    // row of the settings menu under Reset and Credits and as wide as the
    // two. The menu grows upward by the row (its bottom edge stays put), and
    // the volume slider is centred beside the two rows of buttons.
    private const float SettingsRow = 40f;

    private void AddNameTagsButton()
    {
        var menu = mainMenu.GetComponent<RectTransform>();
        Transform credits = mainMenu.transform.Find("Credits"), reset = mainMenu.transform.Find("Reset");
        if (menu == null || !(credits is RectTransform c) || !(reset is RectTransform r)) return;
        Button button = VirtueCore.Shared.SettingsMenuButton.Add(menu, c.GetComponent<Button>(), "Name Tags",
            NameTagsCaption(), SettingsRow);
        if (button == null) return;
        menu.anchoredPosition += new Vector2(0f, menu.pivot.y * SettingsRow * menu.localScale.y);

        var b = (RectTransform)button.transform;
        float left = r.anchoredPosition.x - r.sizeDelta.x / 2f, right = c.anchoredPosition.x + c.sizeDelta.x / 2f;
        b.anchoredPosition = new Vector2((left + right) / 2f, r.anchoredPosition.y - SettingsRow);
        b.sizeDelta = new Vector2(right - left, b.sizeDelta.y);
        UnityEngine.UI.Text text = button.GetComponentInChildren<UnityEngine.UI.Text>(true);
        if (text != null)
        {
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            // One font size for both captions, the wider one fitting inside
            // the button with a margin either side.
            string shown = text.text;
            text.text = "Show Name Tags";
            float wide = Mathf.Max(LayoutUtility.GetPreferredWidth(text.rectTransform), 1f);
            text.text = "Hide Name Tags";
            wide = Mathf.Max(wide, LayoutUtility.GetPreferredWidth(text.rectTransform));
            text.text = shown;
            float room = b.sizeDelta.x - 16f;
            if (wide > room) text.fontSize = Mathf.FloorToInt(text.fontSize * room / wide);
            button.onClick.AddListener(() =>
            {
                VirtueCore.Events.NameTagLabel.Shown = !VirtueCore.Events.NameTagLabel.Shown;
                text.text = NameTagsCaption();
            });
        }
        if (mainMenu.transform.Find("Audio Slider") is RectTransform volume)
            volume.anchoredPosition -= new Vector2(0f, SettingsRow / 2f);
    }

    private static string NameTagsCaption() =>
        VirtueCore.Events.NameTagLabel.Shown ? "Hide Name Tags" : "Show Name Tags";

    // The loading and error messages were centred on the screen, where an
    // open menu covers them. Moved to the top, above the menus and between
    // the HUD's event text and its time.
    private void PlaceMessages()
    {
        var box = errorText != null ? errorText.transform.parent as RectTransform : null;
        if (box == null) return;
        box.anchorMin = box.anchorMax = new Vector2(0.5f, 1f);
        box.pivot = new Vector2(0.5f, 1f);
        box.anchoredPosition = new Vector2(20f, -5f);
    }

    // The colour bar hung right under the HUD's event text. Moved to the
    // bottom left corner, whatever the screen's height (the HUD itself only
    // follows the top). Its bar reaches a little below its own box, hence
    // the margin.
    private void PlaceColorbar()
    {
        EventLoader events = FindAnyObjectByType<EventLoader>();
        var bar = events != null && events.LogColorbar != null ? events.LogColorbar.transform.parent as RectTransform : null;
        var hud = bar != null ? bar.parent as RectTransform : null;
        if (hud == null || hud.parent == null) return;
        bar.SetParent(hud.parent, true);
        bar.SetSiblingIndex(hud.GetSiblingIndex() + 1);
        bar.localScale = hud.localScale * 0.6f;
        bar.anchorMin = bar.anchorMax = bar.pivot = Vector2.zero;
        bar.anchoredPosition = new Vector2(0f, 7f);
    }
    // ---- Saved settings ----
    // The HUD and the menu sliders (volume) are remembered between launches.
    // The explode slider is left to ComponentMaker, since loading a model
    // resets it.
    private const string HudKey = "hud.active";

    private void RestoreSettings()
    {
        if (!SavedSettings.GetBool(HudKey, true) && HUDActive)
            SetHUDActive(false);

        ComponentMaker componentMaker = FindAnyObjectByType<ComponentMaker>();
        SavedSettings.TrackSliders(gameObject, componentMaker != null ? componentMaker.explodeSlider : null);

        SavedSettings.Register(this, () =>
        {
            // VR mode hides the menus and turns the HUD off for its own
            // sake; that isn't the user's HUD setting.
            if (navigationMenu.activeInHierarchy)
                SavedSettings.SetBool(HudKey, HUDActive);
        });
    }

    private void InitializeMenuPositions()
    {
        // Store the initial position of each menu (relative to its starting position)
        initialMenuPositions[mainMenu] = mainMenu.GetComponent<RectTransform>().anchoredPosition;
        initialMenuPositions[modelMenu] = modelMenu.GetComponent<RectTransform>().anchoredPosition;
        initialMenuPositions[eventMenu] = eventMenu.GetComponent<RectTransform>().anchoredPosition;
        initialMenuPositions[tourMenu] = tourMenu.GetComponent<RectTransform>().anchoredPosition;
        initialMenuPositions[cameraMenu] = cameraMenu.GetComponent<RectTransform>().anchoredPosition;
        initialMenuPositions[navigationMenu] = navigationMenu.GetComponent<RectTransform>().anchoredPosition;

        // Set the initial positions
        menuPositions[mainMenu] = initialMenuPositions[mainMenu] + new Vector3(offset, 0, 0);
        menuPositions[modelMenu] = initialMenuPositions[modelMenu] + new Vector3(offset, 0, 0);
        menuPositions[eventMenu] = initialMenuPositions[eventMenu] + new Vector3(offset, 0, 0);
        menuPositions[tourMenu] = initialMenuPositions[tourMenu] + new Vector3(offset, 0, 0);
        menuPositions[cameraMenu] = initialMenuPositions[cameraMenu] + new Vector3(offset, 0, 0);
    }

    private void MoveMenusToUnselectedPositions()
    {
        foreach (var menu in menuPositions.Keys)
        {
            // Move unselected menus to the unselected position relative to their initial position

            var rectTransform = menu.GetComponent<RectTransform>();
            rectTransform.anchoredPosition = initialMenuPositions[menu] + new Vector3(offset, 0, 0);

        }
    }

    public void OpenMenu(GameObject menu)
    {
        if (isTransitioning)
            return;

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
            // Slide current active menu to unselected position relative to its initial position       
            StartCoroutine(SlideMenu(currentActiveMenu, initialMenuPositions[currentActiveMenu] + new Vector3(offset, 0, 0)));
  
        }

        currentActiveMenu = menu;
        StartCoroutine(SlideMenu(currentActiveMenu, initialMenuPositions[menu]));


    }

    private IEnumerator SlideMenu(GameObject menu, Vector3 targetPosition)
    {
        swiper.SetActive(false);
        isTransitioning = true; // Start transition
        RectTransform menuRect = menu.GetComponent<RectTransform>();

        // Smoothly interpolate position
        while (Vector3.Distance(menuRect.anchoredPosition, targetPosition) > 1f)
        {
            menuRect.anchoredPosition = Vector3.Lerp(menuRect.anchoredPosition, targetPosition, Time.deltaTime * slideSpeed);
            yield return null;
        }

        // Snap to the final position to avoid jitter
        menuRect.anchoredPosition = targetPosition;
        isTransitioning = false; // End transition
    }

    private void SetMenu(GameObject menu, Vector3 targetPosition)
    {
        RectTransform menuRect = menu.GetComponent<RectTransform>();
        menuRect.anchoredPosition = targetPosition;
    }

    void Update()
    {
        // Android's back button arrives as KeyCode.Escape.
        // It closes an open file browser (or its question) first.
        if (Input.GetKeyDown(KeyCode.Escape) && !VirtueCore.Shared.FileBrowser.TryClose() && !ErrorMessage.TryDismiss(errorText)
            && !VirtueCore.Shared.CreditsView.TryClose(credits))
            VirtueCore.Shared.CreditsView.TryClose(controls);

        // Swipes on the credits or the controls scroll them; they don't pause or resume;
        // touches in a file browser are its own (scrolling its list).
        if (VirtueCore.Shared.CreditsView.IsOpen || VirtueCore.Shared.FileBrowser.IsOpen)
        {
            isSwiping = false;
            hudTapCandidate = false;
            return;
        }

        HandleHudCornerTap();

        if (isTransitioning)
            return;

        if (Input.touchCount == 1)
        {
            Touch touch = Input.GetTouch(0);

            // Check if the touch is within the bounds of the swipeAreaImage
            if (RectTransformUtility.RectangleContainsScreenPoint(swipeAreaImage, touch.position))
            {
                if (touch.phase == TouchPhase.Began)
                {
                    // Store the touch starting position when the user touches down
                    touchStartPos = touch.position;
                    isSwiping = true;
                }
                else if (touch.phase == TouchPhase.Moved && isSwiping)
                {
                    // Check if it's a swipe, compare to the initial touch position
                    Vector2 swipeDelta = touch.position - touchStartPos;

                    // If the swipe is detected vertically, check if it is up or down
                    if (Mathf.Abs(swipeDelta.x) < Mathf.Abs(swipeDelta.y)) // Ensure it's mostly vertical
                    {
                        if (swipeDelta.y > 0)  // Swipe up
                        {
                            if (!GameIsPaused)
                            {
                                Pause();
                            }
                        }
                        else if (swipeDelta.y < 0)  // Swipe down
                        {
                            if (GameIsPaused)
                            {
                                Resume();
                            }
                        }
                        isSwiping = false;  // Once a swipe is detected, stop detecting further moves
                    }
                }
            }
        }


    }

    // ---- HUD corner tap ----
    // A quick tap in the top-left corner (where the HUD text sits) shows or
    // hides the HUD. Only a short, nearly still single touch counts, so a
    // camera drag that happens to start there doesn't toggle it. Not in VR
    // mode, which hides the menus and manages the HUD itself.
    private const float HudCornerFraction = 0.18f;   // of the screen height
    private const float HudTapMaxSeconds = 0.35f;
    private bool hudTapCandidate;
    private float hudTapStartTime;
    private Vector2 hudTapStartPos;

    private void HandleHudCornerTap()
    {
        if (Input.touchCount != 1)
        {
            hudTapCandidate = false;
            return;
        }
        Touch touch = Input.GetTouch(0);
        float corner = Screen.height * HudCornerFraction;
        switch (touch.phase)
        {
            case TouchPhase.Began:
                hudTapCandidate = navigationMenu.activeInHierarchy
                    && touch.position.x <= corner
                    && touch.position.y >= Screen.height - corner;
                hudTapStartTime = Time.unscaledTime;
                hudTapStartPos = touch.position;
                break;
            case TouchPhase.Moved:
                if ((touch.position - hudTapStartPos).magnitude > Screen.height * 0.03f)
                    hudTapCandidate = false;
                break;
            case TouchPhase.Ended:
                if (hudTapCandidate && Time.unscaledTime - hudTapStartTime <= HudTapMaxSeconds)
                    ToggleHUD();
                hudTapCandidate = false;
                break;
            case TouchPhase.Canceled:
                hudTapCandidate = false;
                break;
        }
    }

    public void Manual()
    {
        string filePath = System.IO.Path.Combine(UnityEngine.Application.streamingAssetsPath, pdfFileName);

        // Add "file://" for MacOS
#if UNITY_STANDALONE_OSX
        filePath = "file://" + filePath;
#endif

        UnityEngine.Application.OpenURL(filePath);


    }
    public void ToggleHUD()
    {
        SetHUDActive(!HUDActive);
    }

    public void SetHUDActive(bool active)
    {
        for (int i = 0; i < HUDs.Length; i++)
        {
            HUDs[i].SetActive(active);
        }
        HUDActive = active;
        hudText.text = active ? "Disable HUD" : "Enable HUD";
    }

    public void ToggleFullscreen()
    {
        Screen.fullScreen = !Screen.fullScreen;
        fsText.text = Screen.fullScreen ? "Exit Fullscreen" : "Enter Fullscreen";
    }

    void Resume()
    {
        if (isTransitioning)
            return;

        DropdownUtil.CloseOpenDropdowns();

        StartCoroutine(SlideMenu(navigationMenu, initialMenuPositions[navigationMenu] + new Vector3(0, containerOffset, 0)));


        credits.SetActive(false);
        controls.SetActive(false);

        GameIsPaused = false;
        Cursor.lockState = CursorLockMode.Locked;
    }

    void Pause()
    {
        if (isTransitioning)
            return;

        StartCoroutine(SlideMenu(navigationMenu, initialMenuPositions[navigationMenu]));



        GameIsPaused = true;

        Cursor.lockState = CursorLockMode.None;
    }

    // Forgets the saved settings and starts over with the defaults.
    public void Reset() => SavedSettings.ClearAndReloadScene();

    // Wired to the tour menu's Quit Tour button. Returns to the normal menu
    // and the view the user had before the tour, without reloading the
    // scene (which used to reset everything, volume and HUD included).
    public void ExitTour()
    {
        TourMaker tourMaker = FindAnyObjectByType<TourMaker>();
        if (tourMaker == null || !tourMaker.TourActive)
        {
            // Reloads without forgetting the saved settings (unlike Reset).
            SavedSettings.ReloadScene();
            return;
        }

        DropdownUtil.CloseOpenDropdowns();
        tourMaker.ExitTour();
    }

    public void MainMenu()
    {
        OpenMenu(mainMenu);
    }

    public void TourMenu()
    {
        OpenMenu(tourMenu);
    }

    public void EventMenu()
    {
        OpenMenu(eventMenu);
    }

    public void CameraMenu()
    {
        OpenMenu(cameraMenu);
    }

    public void ModelMenu()
    {
        OpenMenu(modelMenu);
    }


    public void Exit()
    {
        UnityEngine.Application.Quit();
    }

    public void CloseCredits()
    {
        credits.SetActive(false);
    }

    public void Credits()
    {
        controls.SetActive(false);
        if (credits.activeSelf)
        {
            credits.SetActive(false);
        }
        else
        {
            credits.SetActive(true);
        }
    }

    public void Controls()
    {
        credits.SetActive(false);
        if (controls.activeSelf)
        {
            controls.SetActive(false);
        }
        else
        {
            controls.SetActive(true);
        }
    }

}
