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
using TMPro;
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


    public bool HUDActive = true;
    public UnityEngine.UI.Text hudText;
    GameObject[] HUDs;

    private GameObject currentActiveMenu;
    private Dictionary<GameObject, Vector3> menuPositions = new Dictionary<GameObject, Vector3>();
    private Dictionary<GameObject, Vector3> initialMenuPositions = new Dictionary<GameObject, Vector3>();
    private float slideSpeed = 10f;
    private bool isTransitioning = false;
    private float offset = -50f;

    public TMP_Dropdown modelDropdown;
    public TMP_Dropdown eventDropdown;
    public TMP_Dropdown tourDropdown;


    public UnityEngine.UI.Text errorText;

    private string pdfFileName = "VIRTUE_User_Guide_V4_0_0.pdf";

    public void ChangeVolume(float volume)
    {
        VirtueCore.Shared.MusicShuffle.Volume = volume;
    }

    void Start()
    {
        VirtueCore.Shared.MusicShuffle.Volume = 0.5f;
        HUDs = GameObject.FindGameObjectsWithTag("HUD");
        VirtueCore.Shared.EventHud.UserOff = !HUDActive;

        ArrangeCameraMenu();
        ArrangeModelMenu();
        ArrangeEventMenu();
        InitializeMenuPositions();
        MoveMenusToUnselectedPositions();
        currentActiveMenu = null;

        ErrorMessage.EnableClickToDismiss(errorText);

        // The credits and the controls as in the other editions (Credits.txt,
        // Controls.txt), on the menus' grid in the settings menu's place.
        var settingsPanel = mainMenu.transform.Find("Panel") as RectTransform;
        var rowButton = mainMenu.transform.Find("Reset") as RectTransform;
        if (settingsPanel != null && rowButton != null)
        {
            credits = VirtueCore.Shared.CreditsView.MakeWorld(errorText, settingsPanel, rowButton, "music");   // (made here: the scene has no credits panel)
            VirtueCore.Shared.CreditsView.AttachControlsWorld(controls, settingsPanel, rowButton, "vr");
        }
        else credits = VirtueCore.Shared.CreditsView.Make(errorText, "music");

        componentMaker = FindAnyObjectByType<ComponentMaker>();
        eventLoader = FindAnyObjectByType<EventLoader>();
        tourMaker = FindAnyObjectByType<TourMaker>();

        StartCoroutine(RestoreSettings());
    }

    // ---- Menu layout ----
    // The menus' controls are laid out from their top-left corners in the
    // menus' own units: a button is 3 tall (its 30 at a scale of 0.1) and
    // the rows are 3 apart.
    private const float Row = 3f, ControlScale = 0.1f;

    // The camera menu, as Lite's and Desktop's have the name tags' switch:
    //
    //              Camera Menu
    //   [ Disable HUD ][ Show Text ]
    //   [ Smooth Turn ] Move Speed --o--
    //
    // The switch for all name tags (the model's and the events'), a copy of
    // Disable HUD as wide as the speed slider's cell, in that cell's column;
    // the slider, Desktop's range, a row down with its caption to its left;
    // the panel a margin under the last row (the slider's caption was under
    // it, so the scene's panel was taller).
    private const float MinMoveSpeed = 0.1f, MaxMoveSpeed = 20f;   // as Desktop's

    private void ArrangeCameraMenu()
    {
        Transform menu = cameraMenu.transform;
        var hud = menu.Find("Toggle HUD") as RectTransform;
        var turn = menu.Find("Turn") as RectTransform;
        var speed = menu.Find("Speed") as RectTransform;
        if (hud == null || turn == null || speed == null || menu.Find("Name Tags") != null) return;

        if (speed.GetComponent<Slider>() is Slider s)
        {
            s.minValue = MinMoveSpeed;
            s.maxValue = MaxMoveSpeed;
        }
        float cellX = speed.anchoredPosition.x, cell = speed.sizeDelta.x * speed.localScale.x;
        PlaceSliderInCell(speed, turn.anchoredPosition.y, 85f, "Move Speed");
        if (menu.Find("Panel") is RectTransform panel)
        {
            float top = panel.anchoredPosition.y + panel.sizeDelta.y * panel.localScale.y * (1f - panel.pivot.y);
            float bottom = turn.anchoredPosition.y - Row / 2f - 0.5f;
            panel.sizeDelta = new Vector2(panel.sizeDelta.x, (top - bottom) / panel.localScale.y);
            panel.anchoredPosition = new Vector2(panel.anchoredPosition.x, top - (top - bottom) * (1f - panel.pivot.y));
        }

        GameObject go = Instantiate(hud.gameObject, menu, false);
        go.name = "Name Tags";
        var b = (RectTransform)go.transform;
        b.anchoredPosition = new Vector2(cellX, hud.anchoredPosition.y);
        b.sizeDelta = new Vector2(cell / b.localScale.x, b.sizeDelta.y);
        Button button = go.GetComponent<Button>();
        button.onClick = new Button.ButtonClickedEvent();
        UnityEngine.UI.Text text = go.GetComponentInChildren<UnityEngine.UI.Text>(true);
        if (text != null)
        {
            text.text = NameTagsCaption();
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
        }
        button.onClick.AddListener(() =>
        {
            VirtueCore.Events.NameTagLabel.Shown = !VirtueCore.Events.NameTagLabel.Shown;
            if (text != null) text.text = NameTagsCaption();
        });
    }

    // A slider in its cell on the row at y, its caption (renamed if text is
    // given) in the cell's first captionWidth (the slider's units), to its
    // left, as the Expand and Speed rows; the cell as wide as the slider was.
    // (The settings menu's Volume too: FileMenu.)
    internal static void PlaceSliderInCell(RectTransform slider, float y, float captionWidth, string text = null)
    {
        float cell = slider.sizeDelta.x;
        float cellLeft = slider.anchoredPosition.x - cell * slider.localScale.x / 2f;
        float sliderWidth = cell - captionWidth;
        slider.sizeDelta = new Vector2(sliderWidth, slider.sizeDelta.y);
        slider.anchoredPosition = new Vector2(cellLeft + (captionWidth + sliderWidth / 2f) * slider.localScale.x, y);
        UnityEngine.UI.Text label = SliderRow.CaptionOf(slider.GetComponent<Slider>());
        if (label == null) return;
        if (text != null) label.text = text;
        var caption = (RectTransform)label.transform;
        caption.anchorMin = caption.anchorMax = caption.pivot = new Vector2(0.5f, 0.5f);
        caption.anchoredPosition = new Vector2(-(sliderWidth + captionWidth) / 2f, 0f);
        caption.sizeDelta = new Vector2(captionWidth / caption.localScale.x, caption.sizeDelta.y);
        label.alignment = TextAnchor.MiddleLeft;
        label.horizontalOverflow = HorizontalWrapMode.Overflow;
    }

    private static string NameTagsCaption() =>
        VirtueCore.Events.NameTagLabel.Shown ? "Hide Text" : "Show Text";

    // With the name tags' switch in the settings menu, the model menu's own
    // button goes and the rest close up: the model list across the top, the
    // Expand slider (its caption to its left) across the row under it, then the
    // grid button and Cutaway down the left and Model and Figures down the
    // right.
    private void ArrangeModelMenu()
    {
        Transform menu = modelMenu.transform;
        Transform tags = menu.Find("Nametags");
        if (tags != null) tags.gameObject.SetActive(false);
        ComponentMaker models = componentMaker != null ? componentMaker : FindAnyObjectByType<ComponentMaker>();
        if (models != null)
            VirtueCore.Models.Cutaway.AddButton(menu.Find("Toggle Model")?.GetComponent<UnityEngine.UI.Button>(), models.ToggleCutaway);

        const float Left = 7f, Right = 20f, Middle = 13.5f, Cell = 120f, Both = 250f;
        const float TopRow = -5f;
        PlaceMenuItem(menu, "Detector Dropdown", Middle, TopRow, Both);
        // (one grid button: GridMaker hides the other two; no edges button)
        foreach (string gone in new[] { "5m Grid", "Toggle Full Grid", "Wireframe" })
            if (menu.Find(gone) is Transform t) t.gameObject.SetActive(false);
        PlaceMenuItem(menu, "1m Grid", Left, TopRow - 2f * Row, Cell);
        PlaceMenuItem(menu, "Toggle Model", Right, TopRow - 2f * Row, Cell);
        PlaceMenuItem(menu, "Toggle Cutaway", Left, TopRow - 3f * Row, Cell);
        PlaceMenuItem(menu, "Figures", Right, TopRow - 3f * Row, Cell);

        // The slider across its row, its caption to its left (as in Lite and
        // Desktop): the caption in the first CaptionWidth of the row.
        if (menu.Find("Explode") is RectTransform slider)
        {
            const float SliderHeight = 16f, CaptionWidth = 60f;   // slider's units
            float rowLeft = Middle - (Both - 10f) * ControlScale / 2f;
            float sliderWidth = Both - 10f - CaptionWidth;
            slider.sizeDelta = new Vector2(sliderWidth, SliderHeight);
            slider.anchoredPosition = new Vector2(rowLeft + (CaptionWidth + sliderWidth / 2f) * ControlScale, TopRow - Row);
            Slider s = slider.GetComponent<Slider>();
            if (s != null && s.handleRect != null)
            {
                s.handleRect.sizeDelta = new Vector2(SliderHeight, s.handleRect.sizeDelta.y);
                if (s.handleRect.parent is RectTransform slide)
                    slide.sizeDelta = new Vector2(-SliderHeight, slide.sizeDelta.y);
            }
            if (slider.Find("Text") is RectTransform caption)
            {
                caption.anchorMin = caption.anchorMax = caption.pivot = new Vector2(0.5f, 0.5f);
                caption.anchoredPosition = new Vector2(-(sliderWidth + CaptionWidth) / 2f, 0f);
                caption.sizeDelta = new Vector2(CaptionWidth / caption.localScale.x, caption.sizeDelta.y);
                if (caption.GetComponent<UnityEngine.UI.Text>() is UnityEngine.UI.Text text)
                    text.alignment = TextAnchor.MiddleLeft;
            }
        }
    }

    // The event menu's rows in the other editions' order, from the top: the
    // speed row (EventLoader puts it under the scene's rows), Previous and
    // Next, Replay and Pause, then Clear and Loop. Only the rows' heights
    // change: the four rows keep the heights they had, sorted top down.
    // (Replay and Pause share a row, so EventLoaderBase swapping the two
    // before or after this keeps them on it.)
    private void ArrangeEventMenu()
    {
        Transform menu = eventMenu.transform;
        string[][] rows =
        {
            new[] { "Event Speed Caption", "Event Speed" },
            new[] { "Previous", "Next" },
            new[] { "Animate Event", "Load Event" },
            new[] { "Clear Event", "Event Loop" },
        };
        var heights = new List<float>();
        foreach (string[] row in rows)
        {
            if (!(menu.Find(row[0]) is RectTransform first)) return;
            heights.Add(first.anchoredPosition.y);
        }
        heights.Sort((a, b) => b.CompareTo(a));
        for (int i = 0; i < rows.Length; i++)
            foreach (string name in rows[i])
                if (menu.Find(name) is RectTransform item)
                    item.anchoredPosition = new Vector2(item.anchoredPosition.x, heights[i]);
    }

    private static void PlaceMenuItem(Transform menu, string name, float x, float y, float width)
    {
        if (!(menu.Find(name) is RectTransform item)) return;
        item.anchoredPosition = new Vector2(x, y);
        item.sizeDelta = new Vector2(width, item.sizeDelta.y);
    }

    // ---- Saved settings ----
    // The HUD and the menu sliders (volume, movement speed) are remembered
    // between launches. The explode slider is left to ComponentMaker, since
    // loading a model resets it.
    private const string HudKey = "hud.active";

    private IEnumerator RestoreSettings()
    {
        // One frame first: VerticalMovement.Start sets the speed slider to
        // its default, which the saved value then replaces.
        yield return null;

        if (!SavedSettings.GetBool(HudKey, true) && HUDActive)
            ToggleHUD();

        SavedSettings.TrackSliders(navigationMenu, componentMaker != null ? componentMaker.explodeSlider : null);
        SavedSettings.Register(this, () => SavedSettings.SetBool(HudKey, HUDActive));
    }

    private ComponentMaker componentMaker;
    private EventLoader eventLoader;
    private TourMaker tourMaker;

    // Re-reads the model/event/tour folders so files added or removed while
    // the app is running appear in (or drop out of) the dropdowns. Called
    // whenever a menu opens.
    private void RefreshFileLists()
    {
        if (componentMaker != null) componentMaker.RefreshFileList();
        if (eventLoader != null) eventLoader.RefreshFileList();
        if (tourMaker != null) tourMaker.RefreshFileList();
    }

    

    private void InitializeMenuPositions()
    {
        // Store the initial position of each menu (relative to its starting position)
        initialMenuPositions[mainMenu] = mainMenu.GetComponent<RectTransform>().anchoredPosition;
        initialMenuPositions[modelMenu] = modelMenu.GetComponent<RectTransform>().anchoredPosition;
        initialMenuPositions[eventMenu] = eventMenu.GetComponent<RectTransform>().anchoredPosition;
        initialMenuPositions[cameraMenu] = cameraMenu.GetComponent<RectTransform>().anchoredPosition;
        initialMenuPositions[tourMenu] = tourMenu.GetComponent<RectTransform>().anchoredPosition;
        initialMenuPositions[navigationMenu] = navigationMenu.GetComponent<RectTransform>().anchoredPosition;

        // Set the initial positions
        menuPositions[mainMenu] = initialMenuPositions[mainMenu] + new Vector3(offset, 0, 0);
        menuPositions[modelMenu] = initialMenuPositions[modelMenu] + new Vector3(offset, 0, 0);
        menuPositions[eventMenu] = initialMenuPositions[eventMenu] + new Vector3(offset, 0, 0);
        menuPositions[cameraMenu] = initialMenuPositions[cameraMenu] + new Vector3(offset, 0, 0);
        menuPositions[tourMenu] = initialMenuPositions[tourMenu] + new Vector3(offset, 0, 0);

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
    private void Update()
    {
        // Keyboard shortcut (e.g. when testing on desktop); in the headset,
        // pointing at the message and clicking it clears it.
        // (VR uses the Input System; UnityEngine.Input throws here.)
        var keyboard = UnityEngine.InputSystem.Keyboard.current;
        if (keyboard != null && keyboard.escapeKey.wasPressedThisFrame && !FileBrowser.TryClose())
            ErrorMessage.TryDismiss(errorText);

        // Check if eventDropdown is opened
        if (
        (IsDropdownOpen(eventDropdown) && IsDropdownOpen(modelDropdown)) ||
        (IsDropdownOpen(eventDropdown) && IsDropdownOpen(tourDropdown)) ||
        (IsDropdownOpen(modelDropdown) && IsDropdownOpen(tourDropdown))
        )
        {
            HideDrops();
        }

    }

    private bool IsDropdownOpen(TMP_Dropdown dropdown)
    {
        Transform dropdownList = dropdown.transform.Find("Dropdown List");
        return dropdownList != null && dropdownList.gameObject.activeSelf;
    }

    public void HideDrops()
    {
        modelDropdown.Hide();
        eventDropdown.Hide();
        tourDropdown.Hide();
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

        RefreshFileLists();
        currentActiveMenu = menu;
        StartCoroutine(SlideMenu(currentActiveMenu, initialMenuPositions[menu]));


    }

    private IEnumerator SlideMenu(GameObject menu, Vector3 targetPosition)
    {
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
        if (HUDActive)
        {
            for (int i = 0; i < HUDs.Length; i++)
            {
                HUDs[i].SetActive(false);
            }
            HUDActive = false;
            hudText.text = "Enable HUD";
            // (the scene's HUD texts too)
            VirtueCore.Shared.EventHud.UserOff = !HUDActive;
        }
        else
        {
            for (int i = 0; i < HUDs.Length; i++)
            {
                HUDs[i].SetActive(true);
            }
            HUDActive = true;
            hudText.text = "Disable HUD";
            // (the scene's HUD texts too)
            VirtueCore.Shared.EventHud.UserOff = !HUDActive;
        }

    }

    void Resume()
    {
        if (isTransitioning)
            return;

        DropdownUtil.CloseOpenDropdowns();

        StartCoroutine(SlideMenu(navigationMenu, initialMenuPositions[navigationMenu] + new Vector3(0, -1100f, 0)));


        credits.SetActive(false);
        controls.SetActive(false);

        GameIsPaused = false;
        Cursor.lockState = CursorLockMode.Locked;
    }



    // The settings menu's Reset forgets the saved settings and starts over
    // with the defaults. The tour menu's Quit Tour is wired here too: during
    // a tour this just reloads the scene, which brings back the settings
    // saved before the tour started.
    public void Reset()
    {
        if (tourMaker != null && tourMaker.OldTourActive)
        {
            VirtueCore.Events.NameTagLabel.Shown = tourMaker.TagsBeforeTour;
            SavedSettings.ReloadScene();
            return;
        }

        SavedSettings.ClearAndReloadScene();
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

    public void ModelMenu()
    {
        OpenMenu(modelMenu);
    }

    public void CameraMenu()
    {
        OpenMenu(cameraMenu);
    }


    public void Exit()
    {
        UnityEngine.Application.Quit();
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

    public void CloseTexts()
    {
        controls.SetActive(false);
        credits.SetActive(false);
    }

}
