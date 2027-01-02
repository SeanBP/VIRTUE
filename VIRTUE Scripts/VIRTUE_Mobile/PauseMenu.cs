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
        VirtueCore.Shared.EventHud.UserOff = !HUDActive;

        InitializeMenuPositions();
        MoveMenusToUnselectedPositions();
        currentActiveMenu = null;
        SetUpPortrait();
        LayOutForOrientation();

        SetMenu(navigationMenu, initialMenuPositions[navigationMenu] + new Vector3(0, containerOffset, 0));
        GameIsPaused = false;

        PlaceMessages();
        ErrorMessage.EnableClickToDismiss(errorText);
        credits = VirtueCore.Shared.CreditsView.Make(errorText, "music", "viewer");   // (made here: the scene has no credits panel)
        VirtueCore.Shared.CreditsView.AttachControls(controls, "mobile");

        RestoreSettings();
    }

    // The loading and error messages (and the loading bar, centered on
    // them) sit in the middle of the screen, as in Lite: at the top they
    // ran into the HUD's event text, however many lines it wraps to.
    private void PlaceMessages()
    {
        var box = errorText != null ? errorText.transform.parent as RectTransform : null;
        if (box == null) return;
        box.anchorMin = box.anchorMax = new Vector2(0.5f, 0.5f);
        box.pivot = new Vector2(0.5f, 0.5f);
        box.anchoredPosition = Vector2.zero;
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

    // A navigation menu button taken out (FileMenu, before Start): the menu
    // a row shorter, its bottom edge and the buttons below the one taken out
    // where they were, what was above (the logo) a row lower, and the hidden
    // menu slid down a row less, so its logo shows where it did.
    public void RemoveNavButton(GameObject button)
    {
        var nav = navigationMenu.GetComponent<RectTransform>();
        var b = button != null ? button.transform as RectTransform : null;
        if (b == null || b.parent != nav) return;
        float row = b.rect.height, y = b.localPosition.y;
        var places = new List<(Transform t, Vector3 world, bool above)>();
        foreach (Transform child in nav)
        {
            var rt = child as RectTransform;
            if (child == b || (rt != null && rt.anchorMin.y != rt.anchorMax.y)) continue;   // (the stretched panel)
            places.Add((child, child.position, child.localPosition.y > y + 1f && child.name != "MenuContainer"));
        }
        button.SetActive(false);
        nav.sizeDelta -= new Vector2(0f, row);
        nav.anchoredPosition -= new Vector2(0f, nav.pivot.y * row * nav.localScale.y);
        Vector3 down = nav.TransformVector(0f, row, 0f);
        foreach (var (t, world, above) in places)
            t.position = above ? world - down : world;
        containerOffset += row * nav.localScale.y;
        if (initialMenuPositions.ContainsKey(navigationMenu))
            initialMenuPositions[navigationMenu] = nav.anchoredPosition;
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
            CloseSubmenu();
            return;
        }

        if (currentActiveMenu != null)
        {
            // Slide current active menu to unselected position relative to its initial position       
            StartCoroutine(SlideMenu(currentActiveMenu, HiddenPosition(currentActiveMenu)));
  
        }

        currentActiveMenu = menu;
        Vector3 target = ShownPosition(menu);
        StartCoroutine(SlideMenu(currentActiveMenu, target));
        // (portrait: the submenu takes the navigation menu's place; Back returns)
        if (Portrait)
        {
            ContainerInFront(true);
            StartCoroutine(FollowSlide(menu, target, true));
        }


    }

    // ---- Portrait ----
    // A portrait screen is too narrow for the navigation menu and a submenu
    // side by side: a submenu slides in over the navigation menu's buttons
    // (any part of them it doesn't cover fades out) and the logo slides along
    // to sit above the submenu, with a Back button to its right (and
    // Android's back button) to return. Landscape is as before. Turning the
    // phone with a submenu open lays it out again.
    private static bool Portrait => Screen.height > Screen.width;
    private bool? laidOutPortrait;
    private readonly List<GameObject> hiddenNavButtons = new List<GameObject>();
    private readonly List<GameObject> backButtons = new List<GameObject>();
    private RectTransform logo;
    private Vector2 logoHome;

    private Vector3 HiddenPosition(GameObject menu) => initialMenuPositions[menu] + new Vector3(offset, 0, 0);

    private Vector3 ShownPosition(GameObject menu) =>
        initialMenuPositions[menu] + (Portrait ? new Vector3(PortraitShift(menu), 0, 0) : Vector3.zero);

    private void SetUpPortrait()
    {
        logo = navigationMenu.transform.Find("Logo") as RectTransform;
        if (logo != null)
        {
            logoHome = logo.anchoredPosition;
            // (a scene's HUD stays clear of the logo and its "Menu" swiper,
            // as it does of the other editions' menu buttons)
            VirtueCore.Shared.EventHud.Avoid(logo);
            // (the swiper's arrow and words: the swiper itself is a far
            // larger area for the swipe)
            if (logo.Find("Swiper") is Transform swiper)
                foreach (Transform part in swiper)
                    if (part is RectTransform pr) VirtueCore.Shared.EventHud.Avoid(pr);
        }
        menuContainer = navigationMenu.transform.Find("MenuContainer");
        if (menuContainer != null) containerIndex = menuContainer.GetSiblingIndex();
        MakeBackButtons();
        MakeSceneArrows();
    }

    // ---- Scene arrows ----
    // Two buttons just above the logo while the menu is closed: Previous
    // (left) and Next (right). They press the Scene menu's own Previous and
    // Next buttons, and look like them (a solid triangle, no word). They
    // fade out as the menu opens and
    // back in as it closes, and are greyed out for a file with fewer than
    // two scenes. The "Menu" swipe hint sits above them.
    private CanvasGroup sceneArrows;
    private Button arrowPrevious, arrowNext;
    private EventLoader sceneLoader;
    private const float ArrowFadeSeconds = 0.25f;

    private void MakeSceneArrows()
    {
        if (logo == null || eventMenu == null) return;
        Button previous = null, next = null;
        foreach (Button b in eventMenu.GetComponentsInChildren<Button>(true))
        {
            if (b.name == "Previous Event") previous = b;
            else if (b.name == "Next Event") next = b;
        }
        if (previous == null || next == null) return;
        sceneLoader = FindAnyObjectByType<EventLoader>();

        var holder = new GameObject("Scene Arrows", typeof(RectTransform), typeof(CanvasGroup));
        var hr = (RectTransform)holder.transform;
        hr.SetParent(logo, false);
        hr.anchorMin = hr.anchorMax = hr.pivot = new Vector2(0.5f, 0.5f);
        hr.anchoredPosition = Vector2.zero;
        hr.sizeDelta = Vector2.zero;
        sceneArrows = holder.GetComponent<CanvasGroup>();

        // (all in the logo's own units: the buttons at the menu buttons'
        // scale, side by side across the navigation buttons' width -- the
        // logo's, without one -- a small gap above the logo)
        var source = (RectTransform)next.transform;
        Vector3 s = source.lossyScale, l = logo.lossyScale;
        var scale = new Vector3(s.x / Mathf.Max(1e-6f, l.x), s.y / Mathf.Max(1e-6f, l.y), 1f);
        float height = source.rect.height * scale.y, gap = 0.15f * height;
        float left = logo.rect.xMin, right = logo.rect.xMax;
        RectTransform navButton = FirstNavButton();
        if (navButton != null)
        {
            var corners = new Vector3[4];
            navButton.GetWorldCorners(corners);
            left = logo.InverseTransformPoint(corners[0]).x;
            right = logo.InverseTransformPoint(corners[2]).x;
        }
        float width = (right - left - gap) * 0.5f;
        // (above the logo as drawn: its picture is clear above and below the
        // logo -- over a quarter of its height each -- so the box's own top
        // would leave empty space under the buttons. The picture's outline
        // mesh gives the drawn part's top.)
        float logoTop = logo.rect.yMax;
        var picture = logo.GetComponent<UnityEngine.UI.Image>();
        Sprite sprite = picture != null ? picture.sprite : null;
        if (sprite != null && sprite.rect.width > 0f && sprite.rect.height > 0f)
        {
            float drawn = picture.preserveAspect
                ? Mathf.Min(logo.rect.height, logo.rect.width * sprite.rect.height / sprite.rect.width)
                : logo.rect.height;
            float top = 1f;   // the drawn part's top, as a fraction of the picture's height
            Vector2[] outline = sprite.vertices;
            if (outline != null && outline.Length > 0)
            {
                float highest = float.MinValue;
                foreach (Vector2 v in outline) highest = Mathf.Max(highest, v.y);
                top = Mathf.Clamp01((highest * sprite.pixelsPerUnit + sprite.pivot.y) / sprite.rect.height);
            }
            logoTop = logo.rect.center.y + (top - 0.5f) * drawn;
        }
        float y = logoTop + gap + height * 0.5f;
        Sprite triangle = VirtueCore.Shared.TourArrowButtons.MakeIcon(false);
        arrowPrevious = MakeSceneArrow(previous, hr, "Previous Arrow", triangle, true, scale, new Vector2(left + width * 0.5f, y), new Vector2(width, height));
        arrowNext = MakeSceneArrow(next, hr, "Next Arrow", triangle, false, scale, new Vector2(right - width * 0.5f, y), new Vector2(width, height));

        // (the swipe hint's arrow and word, up past them: the arrow's foot
        // as far above the buttons as the buttons are above the logo)
        if (logo.Find("Swiper") is Transform hint)
        {
            float foot = logo.rect.yMax;
            var corners = new Vector3[4];
            foreach (Transform part in hint)
                if (part is RectTransform pr && part.GetComponent<UnityEngine.UI.Image>() != null)
                {
                    pr.GetWorldCorners(corners);
                    foot = Mathf.Min(foot, logo.InverseTransformPoint(corners[0]).y);
                }
            float up = logoTop + height + 2f * gap - foot;
            foreach (Transform part in hint)
                if (part is RectTransform pr) pr.anchoredPosition += new Vector2(0f, up);
        }
    }

    // One arrow: a copy of the Scene menu's button, which it presses.
    // Place and size in the logo's units.
    private Button MakeSceneArrow(Button source, RectTransform parent, string name, Sprite triangle, bool left, Vector3 scale, Vector2 center, Vector2 size)
    {
        GameObject copy = Instantiate(source.gameObject, parent, false);
        copy.name = name;
        copy.SetActive(true);
        var button = copy.GetComponent<Button>();
        button.onClick = new Button.ButtonClickedEvent();   // (the menu's button does the work)
        button.onClick.AddListener(() => { if (source != null) source.onClick.Invoke(); });
        var rt = (RectTransform)copy.transform;
        rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
        rt.localScale = scale;
        rt.anchoredPosition = center;
        rt.sizeDelta = new Vector2(size.x / scale.x, size.y / scale.y);
        // (the menu buttons' solid triangle alone, in their caption's color:
        // no word, and not the copied button's own triangle beside it)
        Color ink = new Color(0.196f, 0.196f, 0.196f, 1f);
        foreach (UnityEngine.UI.Text text in copy.GetComponentsInChildren<UnityEngine.UI.Text>(true))
        {
            ink = text.color;
            text.gameObject.SetActive(false);
        }
        foreach (Transform child in copy.transform)
            if (child.name == "Icon") { child.gameObject.SetActive(false); Destroy(child.gameObject); }
        VirtueCore.Shared.TourArrowButtons.AddIcon(rt, triangle, ink, Mathf.Round(rt.rect.height * 0.45f), Vector2.zero, flip: left);
        // (a scene's HUD stays clear of them, as of the logo)
        VirtueCore.Shared.EventHud.Avoid(rt);
        return button;
    }

    private void UpdateSceneArrows()
    {
        if (sceneArrows == null) return;
        sceneArrows.alpha = Mathf.MoveTowards(sceneArrows.alpha, GameIsPaused ? 0f : 1f, Time.unscaledDeltaTime / ArrowFadeSeconds);
        sceneArrows.blocksRaycasts = !GameIsPaused;
        var world = sceneLoader != null ? sceneLoader.LoadedWorld : null;
        bool steps = world != null && world.events != null && world.events.Count > 1;
        if (arrowPrevious != null) arrowPrevious.interactable = steps;
        if (arrowNext != null) arrowNext.interactable = steps;
    }

    // In portrait an open submenu is drawn over the navigation buttons: its
    // container in front of them. Only then, since the container's image
    // takes the taps on everything behind it.
    private Transform menuContainer;
    private int containerIndex;

    private void ContainerInFront(bool front)
    {
        if (menuContainer == null) return;
        if (front) menuContainer.SetAsLastSibling();
        else menuContainer.SetSiblingIndex(containerIndex);
        containerFront = front;
        ContainerTaps();
    }

    // The container's own image takes taps only while the menu is open and
    // the container isn't in front (there the submenus take them). With the
    // menu closed it would take the taps meant for what it reaches over:
    // the Previous arrow, and the scene behind it.
    private void ContainerTaps()
    {
        if (menuContainer == null) return;
        var image = menuContainer.GetComponent<Graphic>();
        if (image == null) return;
        if (containerTakesTaps == null) containerTakesTaps = image.raycastTarget;
        image.raycastTarget = GameIsPaused && !containerFront && containerTakesTaps.Value;
    }

    private bool? containerTakesTaps;
    private bool containerFront;

#if VIRTUE_DEV
    // Development builds: what a tap at the center of each shown button of
    // the navigation menu (and of an open submenu's Back) would hit, logged
    // (DevClicks presses buttons directly, past anything covering them).
    public void DevTapCheck()
    {
        var targets = new List<GameObject>();
        foreach (GameObject part in NavParts())
            if (part.activeInHierarchy && part.GetComponent<Button>() != null) targets.Add(part);
        if (currentActiveMenu != null && currentActiveMenu.transform.Find("Back") is Transform back && back.gameObject.activeInHierarchy)
            targets.Add(back.gameObject);
        // (the scene arrows, while the menu is closed)
        if (!GameIsPaused && arrowPrevious != null && arrowNext != null)
        {
            targets.Add(arrowPrevious.gameObject);
            targets.Add(arrowNext.gameObject);
        }
        if (menuContainer != null)
            UnityEngine.Debug.Log("DevTapCheck: container at " + menuContainer.GetSiblingIndex() + " of " + navigationMenu.transform.childCount
                + " (home " + containerIndex + "), open " + (currentActiveMenu != null ? currentActiveMenu.name : "none"));
        var corners = new Vector3[4];
        var hits = new List<RaycastResult>();
        foreach (GameObject target in targets)
        {
            ((RectTransform)target.transform).GetWorldCorners(corners);
            var data = new PointerEventData(EventSystem.current) { position = (corners[0] + corners[2]) * 0.5f };
            hits.Clear();
            EventSystem.current.RaycastAll(data, hits);
            GameObject top = hits.Count > 0 ? hits[0].gameObject : null;
            bool ok = top != null && top.transform.IsChildOf(target.transform);
            UnityEngine.Debug.Log("DevTapCheck: " + target.name + (ok ? " ok" : " BLOCKED by " + (top != null ? top.name : "nothing")));
        }
    }
#endif

    // How far right a submenu moves (in its parent's units) for its right
    // edge to meet the navigation buttons' right edge.
    private float PortraitShift(GameObject menu)
    {
        var menuRect = menu.GetComponent<RectTransform>();
        var parent = menuRect.parent as RectTransform;
        RectTransform navButton = FirstNavButton();
        if (parent == null || navButton == null) return 0f;
        // (its buttons may reach past its own box: the rightmost of them all)
        var corners = new Vector3[4];
        float menuRight = float.MinValue;
        Transform back = menu.transform.Find("Back");
        foreach (RectTransform part in menu.GetComponentsInChildren<RectTransform>())
        {
            if (back != null && part.IsChildOf(back)) continue;
            if (part != menuRect && part.GetComponent<Selectable>() == null) continue;
            part.GetWorldCorners(corners);
            menuRight = Mathf.Max(menuRight, parent.InverseTransformPoint(corners[2]).x);
        }
        menuRight -= menuRect.anchoredPosition.x - initialMenuPositions[menu].x;
        navButton.GetWorldCorners(corners);
        float navRight = parent.InverseTransformPoint(corners[2]).x;
        return navRight - menuRight;
    }

    // Where the logo goes (its anchored position) for its bottom left corner
    // to sit just above the top left corner of a submenu at the given
    // position. The logo must be at home.
    private Vector2 LogoAbove(GameObject menu, Vector3 menuPosition)
    {
        var menuRect = menu.GetComponent<RectTransform>();
        var nav = navigationMenu.transform;
        var corners = new Vector3[4];
        menuRect.GetWorldCorners(corners);
        Vector3 topLeft = corners[1] + menuRect.parent.TransformVector(menuPosition - (Vector3)menuRect.anchoredPosition);
        // (the logo's left edge at the submenu's, its middle on the Back row's)
        Vector3 wanted = nav.InverseTransformPoint(new Vector3(topLeft.x, RowMiddle(menu), topLeft.z));
        logo.GetWorldCorners(corners);
        Vector3 have = nav.InverseTransformPoint(new Vector3(corners[0].x, (corners[0].y + corners[1].y) * 0.5f, corners[0].z));
        return logoHome + (Vector2)(wanted - have);
    }

    // The height (world) of the middle of the row above a submenu that holds
    // the logo and Back: a Back button's height and a small gap above its top.
    // (Submenus slide only sideways, so this holds throughout.)
    private float RowMiddle(GameObject menu)
    {
        var menuRect = (RectTransform)menu.transform;
        var corners = new Vector3[4];
        menuRect.GetWorldCorners(corners);
        float top = corners[1].y, row = 0f;
        Transform back = menu.transform.Find("Back");
        if (back != null)
        {
            var b = new Vector3[4];
            ((RectTransform)back).GetWorldCorners(b);
            row = b[1].y - b[0].y;
        }
        return top + row * 0.15f + row * 0.5f;
    }

    // A submenu's Back button on the row above it (with the logo).
    private void PlaceBack(GameObject menu)
    {
        Transform back = menu.transform.Find("Back");
        if (back == null) return;
        back.position = new Vector3(back.position.x, RowMiddle(menu), back.position.z);
    }

    // While a submenu slides (opening or closing, in portrait): the logo
    // moves along and the navigation buttons fade, in step with it.
    private IEnumerator FollowSlide(GameObject menu, Vector3 target, bool opening)
    {
        var menuRect = menu.GetComponent<RectTransform>();
        float total = Vector2.Distance(menuRect.anchoredPosition, target);
        Vector2 logoFrom = logo != null ? logo.anchoredPosition : Vector2.zero;
        Vector2 logoTo = logoHome;
        if (logo != null && opening)
        {
            logo.anchoredPosition = logoHome;
            logoTo = LogoAbove(menu, target);
            PlaceBack(menu);
            logo.anchoredPosition = logoFrom;
        }
        List<CanvasGroup> fades = opening ? HideNavButtons() : RestoreNavButtons();
        while (true)
        {
            float t = total < 1f ? 1f : Mathf.Clamp01(1f - Vector2.Distance(menuRect.anchoredPosition, target) / total);
            if (logo != null) logo.anchoredPosition = Vector2.Lerp(logoFrom, logoTo, t);
            foreach (CanvasGroup fade in fades) if (fade != null) fade.alpha = opening ? 1f - t : t;
            // (closing: done once the submenu is well off the screen; its
            // slide's last stretch, off screen, takes seconds)
            if (t >= 1f || (!opening && t >= 0.9f)) break;
            yield return null;
        }
        if (logo != null) logo.anchoredPosition = logoTo;
        if (opening)
            foreach (GameObject part in hiddenNavButtons) if (part != null) part.SetActive(false);
        else
            ContainerInFront(false);
        foreach (CanvasGroup fade in fades) if (fade != null) fade.alpha = 1f;
    }

    // The navigation menu's own buttons and panel (not its logo or the submenus' container).
    private IEnumerable<GameObject> NavParts()
    {
        foreach (Transform child in navigationMenu.transform)
            if (child.name != "Logo" && child.name != "MenuContainer")
                yield return child.gameObject;
    }

    private RectTransform FirstNavButton()
    {
        foreach (GameObject part in NavParts())
            if (part.GetComponent<Button>() != null && (part.activeSelf || hiddenNavButtons.Contains(part)))
                return part.GetComponent<RectTransform>();
        return null;
    }

    private static CanvasGroup Fader(GameObject part)
    {
        var fade = part.GetComponent<CanvasGroup>();
        return fade != null ? fade : part.AddComponent<CanvasGroup>();
    }

    // The navigation buttons to hide once a submenu covers them (still
    // shown, to fade out).
    private List<CanvasGroup> HideNavButtons()
    {
        var fades = new List<CanvasGroup>();
        foreach (GameObject part in NavParts())
            if (part.activeSelf)
            {
                hiddenNavButtons.Add(part);
                fades.Add(Fader(part));
            }
        return fades;
    }

    // The hidden navigation buttons back (faded out, to fade in).
    private List<CanvasGroup> RestoreNavButtons()
    {
        var fades = new List<CanvasGroup>();
        foreach (GameObject part in hiddenNavButtons)
            if (part != null)
            {
                part.SetActive(true);
                var fade = Fader(part);
                fade.alpha = 0f;
                fades.Add(fade);
            }
        hiddenNavButtons.Clear();
        return fades;
    }

    // A "Back" button above each submenu's top right corner, the size of a
    // navigation button, shown in portrait (the logo sits to its left).
    private void MakeBackButtons()
    {
        RectTransform template = FirstNavButton();
        if (template == null) return;
        foreach (GameObject menu in menuPositions.Keys)
        {
            if (menu.transform.Find("Back") != null) continue;
            GameObject back = Instantiate(template.gameObject, menu.transform, false);
            back.name = "Back";
            var button = back.GetComponent<Button>();
            button.onClick = new Button.ButtonClickedEvent();   // (none of the template's actions)
            button.onClick.AddListener(Back);
            var text = back.GetComponentInChildren<UnityEngine.UI.Text>(true);
            if (text != null)
            {
                text.text = "Back \u25B6";   // (the submenu leaves to the right)
                // (centered across the whole button: the navigation buttons'
                // captions, copied, sit at their left)
                text.alignment = TextAnchor.MiddleCenter;
            }
            var rt = back.GetComponent<RectTransform>();
            rt.anchorMin = rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(1f, 0.5f);
            rt.localScale = template.localScale;
            // (as wide as its caption, with the margin a row's height gives)
            float width = template.sizeDelta.x;
            if (text != null)
            {
                float toButton = text.rectTransform.lossyScale.x / Mathf.Max(1e-6f, rt.lossyScale.x);
                // (a whole row's height of margin: the phone's text ran wider than Windows')
                width = Mathf.Min(width, text.preferredWidth * toButton + template.sizeDelta.y);
            }
            rt.sizeDelta = new Vector2(width, template.sizeDelta.y);
            if (text != null)
            {
                // (the caption's box: the whole button, at the caption's scale)
                var tr = text.rectTransform;
                Vector3 s = tr.lossyScale, b = rt.lossyScale;
                tr.anchorMin = tr.anchorMax = tr.pivot = new Vector2(0.5f, 0.5f);
                tr.position = rt.TransformPoint(rt.rect.center);
                tr.sizeDelta = new Vector2(width * b.x / Mathf.Max(1e-6f, s.x), template.sizeDelta.y * b.y / Mathf.Max(1e-6f, s.y));
            }
            rt.anchoredPosition = new Vector2(0f, template.sizeDelta.y * 0.5f);   // (PlaceBack sets its height)
            back.SetActive(Portrait);
            backButtons.Add(back);
        }
    }

    // Back to the navigation menu (portrait).
    public void Back()
    {
        if (isTransitioning || currentActiveMenu == null) return;
        DropdownUtil.CloseOpenDropdowns();
        CloseSubmenu();
    }

    private void CloseSubmenu()
    {
        if (currentActiveMenu == null) return;
        GameObject menu = currentActiveMenu;
        Vector3 target = HiddenPosition(menu);
        currentActiveMenu = null;
        StartCoroutine(SlideMenu(menu, target));
        if (hiddenNavButtons.Count > 0 || (logo != null && logo.anchoredPosition != logoHome))
            StartCoroutine(FollowSlide(menu, target, false));
    }

    private void LayOutForOrientation()
    {
        bool portrait = Portrait;
        if (laidOutPortrait == portrait) return;
        if (isTransitioning) return;   // (once the slide ends)
        laidOutPortrait = portrait;
        foreach (GameObject back in backButtons) if (back != null) back.SetActive(portrait);
        // (the submenus' container clips them at the navigation menu's side,
        // where in portrait they sit)
        Transform container = navigationMenu.transform.Find("MenuContainer");
        RectMask2D clip = container != null ? container.GetComponent<RectMask2D>() : null;
        if (clip != null) clip.enabled = !portrait;
        foreach (CanvasGroup fade in RestoreNavButtons()) fade.alpha = 1f;
        if (logo != null) logo.anchoredPosition = logoHome;
        ContainerInFront(portrait && currentActiveMenu != null);
        if (currentActiveMenu == null) return;
        Vector3 target = ShownPosition(currentActiveMenu);
        SetMenu(currentActiveMenu, target);
        if (!portrait) return;
        foreach (GameObject part in NavParts())
            if (part.activeSelf)
            {
                hiddenNavButtons.Add(part);
                part.SetActive(false);
            }
        if (logo != null)
        {
            PlaceBack(currentActiveMenu);
            logo.anchoredPosition = LogoAbove(currentActiveMenu, target);
        }
    }

    private IEnumerator SlideMenu(GameObject menu, Vector3 targetPosition)
    {
        swiper.SetActive(false);
        isTransitioning = true; // Start transition
        RectTransform menuRect = menu.GetComponent<RectTransform>();

        // Smoothly interpolate position (easing out, but at least the whole
        // way per second: the easing's long tail kept the menus from taking
        // taps for seconds after a submenu left the screen)
        float minSpeed = Vector3.Distance(menuRect.anchoredPosition, targetPosition);
        while (Vector3.Distance(menuRect.anchoredPosition, targetPosition) > 1f)
        {
            Vector3 eased = Vector3.Lerp(menuRect.anchoredPosition, targetPosition, Time.deltaTime * slideSpeed);
            Vector3 least = Vector3.MoveTowards(menuRect.anchoredPosition, targetPosition, minSpeed * Time.deltaTime);
            menuRect.anchoredPosition = Vector3.Distance(eased, targetPosition) < Vector3.Distance(least, targetPosition) ? eased : least;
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
        // In portrait, with a submenu open (and nothing above it), it goes back
        // to the navigation menu.
        if (Input.GetKeyDown(KeyCode.Escape) && !VirtueCore.Shared.FileBrowser.TryClose() && !ErrorMessage.TryDismiss(errorText)
            && !VirtueCore.Shared.CreditsView.TryClose(credits) && !VirtueCore.Shared.CreditsView.TryClose(controls)
            && Portrait && currentActiveMenu != null)
            Back();

        LayOutForOrientation();
        UpdateSceneArrows();
        ContainerTaps();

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

            // A swipe starts on the logo, the scene arrows or the "Menu"
            // hint (InSwipeArea) and may leave them on its way.
            if (touch.phase == TouchPhase.Began)
            {
                touchStartPos = touch.position;
                isSwiping = InSwipeArea(touch.position);
            }
            else if (touch.phase == TouchPhase.Moved && isSwiping)
            {
                // (a tap's small wander is no swipe: a tap on a scene arrow
                // would open the menu instead of stepping the scene)
                Vector2 swipeDelta = touch.position - touchStartPos;
                if (swipeDelta.magnitude >= SwipePixels)
                {
                    if (Mathf.Abs(swipeDelta.x) < Mathf.Abs(swipeDelta.y)) // mostly vertical
                    {
                        if (swipeDelta.y > 0 && !GameIsPaused) Pause();        // up
                        else if (swipeDelta.y < 0 && GameIsPaused) Resume();   // down
                    }
                    isSwiping = false;  // decided: no further moves of this touch count
                }
            }
            else if (touch.phase == TouchPhase.Ended || touch.phase == TouchPhase.Canceled)
                isSwiping = false;
        }
        else isSwiping = false;


    }

    // How far a touch moves before it counts as a swipe: a tenth of an inch.
    private static float SwipePixels => 0.1f * (Screen.dpi > 0f ? Screen.dpi : 160f);

    // Where a menu swipe may start: one box holding the scene's swipe box
    // around the logo, the scene arrows above the logo and, until the menu's
    // first opening, the "Menu" hint over them (its height only: the word's
    // own box runs on far to its right). The canvas is an overlay, so world
    // corners are screen points, as for the swipe box's own test. A touch
    // that starts here doesn't move the camera (PlayerController).
    public bool InSwipeArea(Vector2 screenPoint)
    {
        if (swipeAreaImage == null) return false;
        var corners = new Vector3[4];
        swipeAreaImage.GetWorldCorners(corners);
        float xMin = corners[0].x, yMin = corners[0].y, xMax = corners[2].x, yMax = corners[2].y;
        foreach (Button arrow in new[] { arrowPrevious, arrowNext })
        {
            if (arrow == null) continue;
            ((RectTransform)arrow.transform).GetWorldCorners(corners);
            xMin = Mathf.Min(xMin, corners[0].x); xMax = Mathf.Max(xMax, corners[2].x);
            yMin = Mathf.Min(yMin, corners[0].y); yMax = Mathf.Max(yMax, corners[2].y);
        }
        if (swiper != null && swiper.activeInHierarchy)
            foreach (Transform part in swiper.transform)
                if (part is RectTransform pr && part.gameObject.activeInHierarchy)
                {
                    pr.GetWorldCorners(corners);
                    yMin = Mathf.Min(yMin, corners[0].y); yMax = Mathf.Max(yMax, corners[2].y);
                }
        return screenPoint.x >= xMin && screenPoint.x <= xMax && screenPoint.y >= yMin && screenPoint.y <= yMax;
    }

    // Development check (DevClicks "PauseMenu.LogSwipeArea()"): whether a
    // swipe may start at the middle of the logo, of each scene arrow and of
    // each part of the "Menu" hint, and at the middle of the screen (no).
    private void LogSwipeArea()
    {
        var parts = new List<RectTransform> { logo, swipeAreaImage };
        if (arrowPrevious != null) parts.Add((RectTransform)arrowPrevious.transform);
        if (arrowNext != null) parts.Add((RectTransform)arrowNext.transform);
        if (swiper != null) foreach (Transform part in swiper.transform) parts.Add(part as RectTransform);
        var line = new System.Text.StringBuilder("[SwipeArea] " + Screen.width + "x" + Screen.height);
        var corners = new Vector3[4];
        foreach (RectTransform part in parts)
        {
            if (part == null) continue;
            part.GetWorldCorners(corners);
            Vector2 middle = (corners[0] + corners[2]) * 0.5f;
            line.Append($"; {part.name} ({middle.x:0},{corners[0].y:0}-{corners[2].y:0}) {InSwipeArea(middle)}");
        }
        line.Append("; screen middle " + InSwipeArea(new Vector2(Screen.width * 0.5f, Screen.height * 0.5f)));
        UnityEngine.Debug.Log(line.ToString());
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
        // (the scene's HUD texts too)
        VirtueCore.Shared.EventHud.UserOff = !HUDActive;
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

        // Portrait: an open submenu (and its Back button, and the logo above
        // it) would stick out of the lowered menu: it closes at once, and the
        // menu opens again on the navigation menu.
        if (Portrait && currentActiveMenu != null)
        {
            SetMenu(currentActiveMenu, HiddenPosition(currentActiveMenu));
            currentActiveMenu = null;
            foreach (CanvasGroup fade in RestoreNavButtons()) fade.alpha = 1f;
            if (logo != null) logo.anchoredPosition = logoHome;
            ContainerInFront(false);
        }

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
