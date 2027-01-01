using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using System.IO;
using UnityEngine.UI;
using TMPro;
using VirtueCore.Tours;
using VirtueCore.Shared;

public class TourMaker : MonoBehaviour, ITourStage
{
    [Header("UI Elements")]
    public TMP_Dropdown tourDropdown;
    public GameObject normalMenu;
    public GameObject tourMenu;
    public Text titleText;
    public Text bodyText;
    [Tooltip("The translucent panel behind the tour text; hidden with it when a scene has no text.")]
    public GameObject textPanel;
    public Text errorText;

    private List<TextAsset> tourFiles = new List<TextAsset>();
    private TourFile currentTour;
    private int currentSceneIndex = 0;
    private string targetVersion = VirtueCore.Shared.FileFormat.Version;
    // Only format FileFormat.Version is read: no older versions.
    private List<string> compatibleVersions = new List<string>();

    private ComponentMaker componentMaker;
    private EventLoader eventLoader;

    [SerializeField] private PlayerController playerController;

    [Header("Scene Transitions")]
    // Every scene change takes at least minMoveSeconds; longer moves (and
    // bigger turns) take longer, levelling off toward maxMoveSeconds so
    // even a move across a whole accelerator never drags on.
    [SerializeField] private float minMoveSeconds = 1f;
    [SerializeField] private float maxMoveSeconds = 5f;
    // Metres of travel at which a move uses ~63% of the extra time between
    // min and max; smaller values reach the maximum sooner.
    [SerializeField] private float moveDistanceScale = 30f;

    // Whether a tour is currently running (set by StartTour, cleared by
    // ExitTour).
    public bool TourActive { get; private set; }

    // For tools that need to know where the tour is (the dev camera picker).
    public TourFile CurrentTour => currentTour;
    public int CurrentSceneIndex => currentSceneIndex;
    public string CurrentTourName { get; private set; } = "";

    // Tracks the currently-running tour-loading coroutine, so selecting a
    // new tour while one is still loading aborts it via StopCoroutine
    // instead of racing it. tourLoadToken is a second line of defense,
    // checked right before the tour is actually applied (tourMenu shown,
    // ShowScene called) -- mirrors the modelLoadToken pattern in
    // ComponentMaker, in case this coroutine is ever kicked off some other
    // way that bypasses the StopCoroutine guard in StartTour().
    private Coroutine activeTourLoadCoroutine;
    private int tourLoadToken = 0;

    void Awake()
    {
        ArrangeSceneButtons();
        // (before any Start: the saved world may load at startup)
        VirtueCore.SceneLoading.EventLoaderBase.WorldTourOpen = StartWorldTour;
        VirtueCore.SceneLoading.EventLoaderBase.WorldTourClose = EndWorldTour;
        VirtueCore.SceneLoading.EventLoaderBase.SceneStep = WorldTourStep;
        // (the camera buttons greyed out while a scene's camera holds the view)
        VirtueCore.Shared.CameraButtonLock.Locked = () => this != null && CameraHeld;
    }

    void OnDestroy()
    {
        VirtueCore.SceneLoading.EventLoaderBase.WorldTourOpen = null;
        VirtueCore.SceneLoading.EventLoaderBase.WorldTourClose = null;
        VirtueCore.SceneLoading.EventLoaderBase.SceneStep = null;
        VirtueCore.Shared.CameraButtonLock.Locked = null;
        VirtueCore.SceneLoading.EventLoaderBase.WorldTourPlaying = false;
    }

    // Whether the screen keeps to landscape (OrientationControl): through a
    // tour, and in a world that plays as one only while a scene with a
    // camera shows (a free scene turns with the phone).
    // Whether a scene's own camera holds the view (the camera buttons greyed
    // out: CameraButtonLock): as the landscape lock.
    public bool CameraHeld => LandscapeLocked;

    public bool LandscapeLocked
    {
        get
        {
            if (!TourActive) return false;
            if (!worldTour) return true;
            if (currentTour?.scenes == null || currentSceneIndex < 0 || currentSceneIndex >= currentTour.scenes.Count) return false;
            TourScene s = currentTour.scenes[currentSceneIndex];
            return s?.camera_settings != null && !s.camera_settings.free;
        }
    }

    // ---- Worlds that play as tours (VirtueCore.Tours.WorldTour; tours
    // merged into worlds, Sean 2026-12-31): opened from Select File like
    // any world, the menus stay, the Scene menu's Next and Previous step
    // through its scenes (cameras, transitions, overrides) on the tour
    // player below. No text box: on-screen text is each scene's HUD.
    private bool worldTour;

    private void StartWorldTour(string file)
    {
        if (componentMaker == null) componentMaker = FindAnyObjectByType<ComponentMaker>();
        if (eventLoader == null) eventLoader = FindAnyObjectByType<EventLoader>();
        if (componentMaker == null || eventLoader == null) return;
        if (TourActive) StopRunning();
        eventLoader.CancelLoadForTour();
        TourActive = true;
        worldTour = true;
        VirtueCore.SceneLoading.EventLoaderBase.WorldTourPlaying = true;
        currentTour = null;
        CurrentTourName = FileListing.StripExtension(Path.GetFileName(file));
        tourLoadToken++;
        activeTourLoadCoroutine = StartCoroutine(LoadWorldTourCoroutine(tourLoadToken, file));
    }

    private IEnumerator LoadWorldTourCoroutine(int token, string file)
    {
        LoadingBar.ClearRange();
        LoadingBar bar = LoadingBar.For(eventLoader.errorText);
        componentMaker.LoadTourFile(file, null);
        // (labels as in any world: every one built, the button showing them)
        VirtueCore.Events.NameTagLabel.WorldTour = true;
        VirtueCore.Events.NameTagLabel.TourTags = true;
        VirtueCore.Events.NameTagLabel.TourEventTags = true;
        VirtueCore.Events.NameTagLabel.TourStaticTags = c => c != null && !string.IsNullOrEmpty(c.name);
        while (componentMaker.loadingModel || componentMaker.PreparingTour)
        {
            if (token != tourLoadToken) yield break;
            if (bar != null) bar.Show("Loading files", 0.3f * componentMaker.TourProgress);
            yield return null;
        }
        if (token != tourLoadToken) yield break;
        yield return new WaitUntil(() => eventLoader.activeCoroutines == 0);
        yield return new WaitUntil(() => eventLoader.loadingEvent == false);
        LoadingBar.Range(0.3f, 1f);
        eventLoader.LoadTourFile(file);
        yield return new WaitUntil(() => eventLoader.loadingTour == false);
        LoadingBar.ClearRange();
        if (bar != null) bar.Hide();
        if (token != tourLoadToken) yield break;
        activeTourLoadCoroutine = null;
        if (eventLoader.LoadedWorld?.events == null || eventLoader.LoadedWorld.events.Count == 0)
        {
            if (errorText != null) errorText.text = "Error reading world: no scenes";
            yield break;
        }
        try { currentTour = WorldTour.FromWorld(eventLoader.LoadedWorld, file); }
        catch (System.Exception e)
        {
            if (errorText != null) errorText.text = "Error reading world: " + e.Message;
            yield break;
        }
        currentSceneIndex = 0;
        OpenTour();
    }

    // Another file picked while a world plays as a tour: its player stops
    // and the loaders leave tour mode (the new file then loads as usual).
    private void EndWorldTour()
    {
        if (!worldTour) return;
        StopRunning();
        eventLoader?.RestoreTourReturnState();
        componentMaker?.RestoreTourReturnState();
        playerController?.RestoreTourReturnState();
        playerController?.SetTourProjection(false, 0f);
        playerController?.FreeHere();
    }

    private void StopRunning()
    {
        if (activeTourLoadCoroutine != null) { StopCoroutine(activeTourLoadCoroutine); activeTourLoadCoroutine = null; EndLoadingBar(); }
        tourLoadToken++;
        if (sceneTransitionCoroutine != null) { StopCoroutine(sceneTransitionCoroutine); sceneTransitionCoroutine = null; }
        eventLoader?.ReleaseSceneClock();
        runner = null;
        TourActive = false;
        worldTour = false;
        VirtueCore.SceneLoading.EventLoaderBase.WorldTourPlaying = false;
        currentTour = null;
        currentSceneIndex = 0;
    }

    private bool WorldTourStep(int dir)
    {
        if (!worldTour) return false;
        if (runner == null) return true;   // (still loading)
        Run(dir > 0 ? runner.Next() : runner.Back());
        return true;
    }

    // Previous and Next Scene become two arrow buttons side by side in
    // Previous Scene's row (the buttons stack up from the bottom), and the
    // menu column -- its panel and the logo above it -- loses the top row
    // Next Scene used to fill. Done here so the scene file stays as it is.
    private void ArrangeSceneButtons()
    {
        if (tourMenu == null) return;
        Transform menu = tourMenu.transform;
        RectTransform next = menu.Find("Next Scene") as RectTransform;
        RectTransform previous = menu.Find("Previous Scene") as RectTransform;
        if (next == null || previous == null) return;

        float row = next.anchoredPosition.y - previous.anchoredPosition.y;
        next.anchoredPosition = previous.anchoredPosition;

        Text label = next.GetComponentInChildren<Text>(true);
        Color ink = label != null ? label.color : new Color(0.2f, 0.2f, 0.2f, 1f);
        TourArrowButtons.Arrange(previous, next, TourArrowButtons.MakeIcon(false), ink);

        if (row <= 0f) return;
        foreach (Transform child in menu)
        {
            RectTransform rect = child as RectTransform;
            if (rect == null) continue;
            if (child.name == "Logo")
            {
                rect.anchoredPosition -= new Vector2(0f, row);
            }
            else if (child.name == "Panel" && child.gameObject != textPanel)
            {
                // Bottom edge stays put; the top comes down one row.
                rect.sizeDelta -= new Vector2(0f, row);
                rect.anchoredPosition -= new Vector2(0f, row * (1f - rect.pivot.y));
            }
        }
    }

    void Start()
    {
        componentMaker = FindAnyObjectByType<ComponentMaker>();
        eventLoader = FindAnyObjectByType<EventLoader>();

        if (componentMaker == null || eventLoader == null)
        {
            if (errorText != null)
                errorText.text = "ComponentMaker or EventLoader not found!";
            return;
        }

        LoadTourFilesIntoDropdown();
        AttachFileBrowser();
        SavedSettings.Register(this, SaveSettings);
        tourMenu.SetActive(false);
        // the text box's height follows each scene's text
        if (textPanel != null)
            VirtueCore.Shared.TourTextFit.Attach(textPanel.transform as RectTransform, titleText, bodyText);
    }

    // ---- File browser ----
    // The tour list opens in a file browser window (VirtueCore.Shared.
    // FileBrowser) with folders and search. Adding a tour happens there (Add
    // File), the same as events and models; added tours are kept
    // (AddedFiles) and listed after the built-in ones until removed. Picking
    // a tour only selects it; Start Tour starts it.
    private readonly List<string> tourPaths = new List<string>();     // added tours' files (null: built in)
    private readonly List<string> tourFullPaths = new List<string>(); // every tour's file, for its include
    private readonly List<string> browserPaths = new List<string>();  // "LHC/ATLAS Tour"
    private VirtueCore.Shared.FileBrowser.Source browserSource;
    // Also listed by the File menu (FileMenu), with the other files.
    public VirtueCore.Shared.FileBrowser.Source BrowserSource => browserSource;

    private void AttachFileBrowser()
    {
        Transform menu = tourDropdown != null ? tourDropdown.transform.parent : null;
        if (menu == null) return;
        browserSource = new VirtueCore.Shared.FileBrowser.Source
        {
            dropdown = tourDropdown,
            title = "Tour Files",
            path = i => i >= 0 && i < browserPaths.Count ? browserPaths[i] : null,
            isUser = i => i >= 0 && i < tourPaths.Count && tourPaths[i] != null,
            addFile = AddTourFile,
            removeUser = RemoveTourFile,
            style = menu.Find("Start Tour")?.GetComponent<Button>(),
            panel = menu.Find("Panel")?.GetComponent<Graphic>(),
            titleColour = menu.Find("Menu Text")?.GetComponent<Graphic>(),
        };
        VirtueCore.Shared.FileBrowser.Attach(browserSource);
    }

    private void AddTourFile()
    {
        if (errorText != null) errorText.text = "";
        NativeFilePicker.PickFile(path =>
        {
            if (path != null) AddPickedFile(path);
        });
    }

    // A picked tour file kept (AddedFiles) and selected; the File menu's Add
    // File calls this for a file it found to be a tour (FileKinds).
    // `selected` runs once the added tour is listed and selected (the File
    // menu then starts it).
    public void AddPickedFile(string path, System.Action selected = null)
    {
        if (errorText != null) errorText.text = "";
        if (!string.Equals(Path.GetExtension(path), ".json", System.StringComparison.OrdinalIgnoreCase))
        {
            if (errorText != null) errorText.text = "Not a .json file";
            return;
        }
        AddedFiles.Add("Tours", path, browserSource, added =>
        {
            LoadTourFilesIntoDropdown();
            int index = tourPaths.FindIndex(p => p != null && string.Equals(p, added, System.StringComparison.OrdinalIgnoreCase));
            if (index >= 0) tourDropdown.value = index;
            tourDropdown.RefreshShownValue();
            if (index >= 0) selected?.Invoke();
        }, message => { if (errorText != null) errorText.text = message; });
    }

    private void RemoveTourFile(int index)
    {
        if (index < 0 || index >= tourPaths.Count || tourPaths[index] == null) return;
        int selected = tourDropdown.value;
        string keep = selected >= 0 && selected < tourDropdown.options.Count && selected != index
            ? tourDropdown.options[selected].text : null;
        if (!AddedFiles.Remove(tourPaths[index])) return;
        LoadTourFilesIntoDropdown();
        // The tour that was selected stays selected (the removed one falls
        // back to the default).
        int again = keep != null ? tourDropdown.options.FindIndex(o => o.text == keep) : -1;
        if (again >= 0) tourDropdown.value = again;
        tourDropdown.RefreshShownValue();
    }

    private const string TourKey = "tour.selected";

    // Selected the first time VIRTUE opens: a tour file's name.
    private const string DefaultTour = "EIC Tour (Detailed)";

    private void SaveSettings()
    {
        int index = tourDropdown.value;
        if (index >= 0 && index < tourDropdown.options.Count)
            SavedSettings.SetString(TourKey, tourDropdown.options[index].text);
    }

    private void LoadTourFilesIntoDropdown()
    {
        // Every tour in the tree (TreeFiles), by its path there.
        List<string> files = TreeFiles.List(SceneFiles.IsTourPath);

        if (files.Count == 0)
        {
            if (errorText != null)
                errorText.text = "No tour files found";

            Debug.LogError("No tour files found");
            return;
        }

        tourDropdown.ClearOptions();
        tourFiles.Clear();
        tourPaths.Clear();
        tourFullPaths.Clear();
        browserPaths.Clear();

        List<string> displayNames = new List<string>();
        int defaultIndex = -1;

        // Tours whose header has "hidden": true are left out of the list,
        // the same as hidden model and event files. The rest are labelled
        // with their name only and ordered by any subfolder like the desktop
        // editions list them.
        // (Each kept as a TextAsset named by its bare name, its full path in
        // tourPaths for its include.)
        List<(TextAsset file, string key, string path)> listed = new List<(TextAsset, string, string)>();
        foreach (string rel in files)
        {
            string text;
            try { text = TreeFiles.Read(rel); }
            catch (System.Exception ex) { Debug.LogWarning("Couldn't read " + rel + ": " + ex.Message); continue; }
            if (FileHeaderFlags.IsHiddenJson(text))
                continue;

            var asset = new TextAsset(text) { name = TreeFiles.Bare(rel) };
            listed.Add((asset, TreeFiles.Key(rel), TreeFiles.Full(rel)));
        }
        listed.Sort((a, b) => ResourceFolders.CompareDisplayNames(a.key, b.key));

        // The tour selected last time, if any, else the EIC tour.
        string savedTour = SavedSettings.GetString(TourKey, null);
        bool savedFound = false;

        // Then the tours the user added (AddedFiles), by name; marked if a
        // built-in tour has the same name.
        var all = new List<(TextAsset file, string key, string path, bool user)>();
        foreach (var (file, key, path) in listed) all.Add((file, key, path, false));
        foreach (string path in AddedFiles.List("Tours", ".json"))
        {
            TextAsset added;
            try { added = new TextAsset(File.ReadAllText(path)); }
            catch (System.Exception ex) { Debug.LogWarning("Couldn't read " + path + ": " + ex.Message); continue; }
            added.name = TreeFiles.Bare(path);
            all.Add((added, added.name, path, true));
        }

        foreach (var (file, key, path, user) in all)
        {
            string label = user ? file.name : TreeFiles.Label(key);
            if (user && displayNames.Contains(label)) label += " (user)";
            tourFiles.Add(file);
            // (an added tour's path: AddedFiles; tourFullPaths has every one)
            tourPaths.Add(user ? path : null);
            tourFullPaths.Add(path);
            browserPaths.Add(key);
            displayNames.Add(label);

            if (savedTour != null && label == savedTour)
            {
                defaultIndex = displayNames.Count - 1;
                savedFound = true;
            }
            else if (!savedFound && !user && string.Equals(file.name, DefaultTour,
                              System.StringComparison.OrdinalIgnoreCase))
            {
                defaultIndex = displayNames.Count - 1;
            }
        }

        tourDropdown.AddOptions(displayNames);

        if (defaultIndex >= 0)
        {
            tourDropdown.value = defaultIndex;
            tourDropdown.RefreshShownValue();
        }
    }

    private bool tagsBeforeTour;

    public void StartTour()
    {
        if (worldTour) EndWorldTour();
        int index = tourDropdown.value;

        if (index < 0 || index >= tourFiles.Count)
            return;

        if (activeTourLoadCoroutine != null)
        {
            StopCoroutine(activeTourLoadCoroutine);
            activeTourLoadCoroutine = null;
            EndLoadingBar();
        }

        // The tour is read and checked here, before any menu is hidden. This
        // used to happen after the normal menu was already hidden, so an
        // unreadable or wrong-version tour left the user with no menu at all.
        TourFile tour = ReadTour(tourFiles[index], index < tourFullPaths.Count ? tourFullPaths[index] : null);
        if (tour == null)
            return;

        // Remember what the user had, so ExitTour can put it back. Skipped
        // if a tour is already running, so its saved state (from before that
        // tour) isn't overwritten with tour state.
        if (!TourActive)
        {
            componentMaker.CaptureTourReturnState();
            eventLoader.CaptureTourReturnState();
            playerController?.CaptureTourReturnState();
            tagsBeforeTour = VirtueCore.Events.NameTagLabel.Shown;
        }
        TourActive = true;
        // The tour's camera, model and events aren't the user's settings.
        SavedSettings.Suspended = true;
        // The button's name tags are off during a tour (its scenes show the
        // tags their objects.name_tags list, NameTagLabel.InTour).
        VirtueCore.Events.NameTagLabel.Shown = false;

        currentTour = tour;
        CurrentTourName = tourFiles[index].name;

        // An event file still loading is dropped now rather than waited for.
        eventLoader.CancelLoadForTour();

        tourLoadToken++;
        activeTourLoadCoroutine = StartCoroutine(LoadTourCoroutine(tourLoadToken));

    }

    // Parses and validates a tour. Shows an error and returns null if it
    // can't be used.
    private TourFile ReadTour(TextAsset jsonAsset, string path)
    {
        TourFile tour;
        try
        {
            tour = TourFile.FromJson(jsonAsset.text, path);
        }
        catch (System.Exception e)
        {
            if (errorText != null)
                errorText.text = "Error reading tour file: " + e.Message;
            return null;
        }

        if (tour == null || tour.header == null || tour.scenes == null)
        {
            if (errorText != null)
                errorText.text = "Error reading tour file: not a valid tour.";
            return null;
        }

        if (!VersionCheck.IsCompatible(tour.header.version, targetVersion, compatibleVersions))
        {
            if (errorText != null)
                errorText.text = "Tour JSON file is not version " + targetVersion + ".";

            Debug.LogError("Tour JSON file is not version " + targetVersion + ".");
            return null;
        }

        return tour;
    }

    // A stopped tour load leaves no bar or bar range behind.
    private void EndLoadingBar()
    {
        LoadingBar.ClearRange();
        LoadingBar bar = LoadingBar.For(eventLoader.errorText);
        if (bar != null) bar.Hide();
    }

    private IEnumerator LoadTourCoroutine(int token)
    {
        // The tour aims the camera itself.
        GyroModeController.ExitIfActive();
        normalMenu.SetActive(false);

        // The model and the event file load under one "Loading files" bar,
        // and the model's fade is prepared before the event starts, so the
        // first scene's model and event appear together.
        LoadingBar.ClearRange();
        LoadingBar bar = LoadingBar.For(eventLoader.errorText);
        bool hasEvents = !string.IsNullOrEmpty(currentTour.header.events_file);
        float modelShare = hasEvents ? 0.3f : 1f;

        // Load model
        if (!string.IsNullOrEmpty(currentTour.header.model_file))
        {
            componentMaker.LoadTourFile(currentTour.header.model_file, currentTour);
            while (componentMaker.loadingModel || componentMaker.PreparingTour)
            {
                if (token != tourLoadToken) yield break;
                if (bar != null) bar.Show("Loading files", modelShare * componentMaker.TourProgress);
                yield return null;
            }
        }
        if (!hasEvents && bar != null) bar.Hide();

        // A newer tour selection has since started -- this load was
        // effectively aborted. Bail out before touching the shared UI/state
        // below so it can't clobber whatever the newer selection already
        // applied.
        if (token != tourLoadToken)
            yield break;

        // Load events
        if (!string.IsNullOrEmpty(currentTour.header.events_file))
        {
            yield return new WaitUntil(() => eventLoader.activeCoroutines == 0);
            yield return new WaitUntil(() => eventLoader.loadingEvent == false);

            LoadingBar.Range(modelShare, 1f);
            eventLoader.LoadTourFile(currentTour.header.events_file);

            yield return new WaitUntil(() => eventLoader.loadingTour == false);
            LoadingBar.ClearRange();
            // (hidden here too: a tour of the world already shown reloads
            // nothing, so the event loader's own load, which hides it, never runs)
            if (bar != null) bar.Hide();
        }

        if (token != tourLoadToken)
            yield break;

        tourMenu.SetActive(true);

        currentSceneIndex = 0;
        activeTourLoadCoroutine = null;

        OpenTour();
    }

    // Leaves the tour and puts the user back where they were before it
    // started -- same model and event file, camera position and view mode,
    // menus -- without reloading the scene, so everything the tour didn't
    // touch (volume, HUD...) is simply left as is.
    public void ExitTour()
    {
        if (!TourActive)
            return;

        // Stop the tour's own loading and any scene transition in progress
        // before restoring, so nothing from the tour lands afterwards.
        if (activeTourLoadCoroutine != null)
        {
            StopCoroutine(activeTourLoadCoroutine);
            activeTourLoadCoroutine = null;
            EndLoadingBar();
        }
        tourLoadToken++;
        if (sceneTransitionCoroutine != null)
        {
            StopCoroutine(sceneTransitionCoroutine);
            sceneTransitionCoroutine = null;
        }

        eventLoader.ReleaseSceneClock();
        runner = null;
        TourActive = false;
        currentTour = null;
        currentSceneIndex = 0;
        VirtueCore.Events.NameTagLabel.Shown = tagsBeforeTour;

        tourMenu.SetActive(false);
        ShowSceneText(null);
        normalMenu.SetActive(true);

        playerController?.RestoreTourReturnState();
        componentMaker.RestoreTourReturnState();
        eventLoader.RestoreTourReturnState();

        SavedSettings.Suspended = false;
    }

    // The tour as it plays (VirtueCore.Tours.TourRunner): stops and the
    // transitions between them; this is its stage (camera, fades, event,
    // text). Each command replaces the one running.
    private TourRunner runner;
    private Coroutine sceneTransitionCoroutine;

    private void Run(IEnumerator play)
    {
        if (sceneTransitionCoroutine != null) StopCoroutine(sceneTransitionCoroutine);
        sceneTransitionCoroutine = StartCoroutine(play);
    }

    // The first stop, in place: there's nothing meaningful to fly from yet.
    private void OpenTour()
    {
        try { runner = new TourRunner(this, currentTour, VirtueCore.SceneLoading.ComponentMakerBase.DefaultFadeSeconds); }
        catch (System.Exception e)
        {
            if (errorText != null) errorText.text = "Error reading tour file: " + e.Message;
            runner = null;
            return;
        }
        Run(runner.Open());
    }

    // ---- ITourStage

    void ITourStage.PlaceCamera(Vector3 worldPosition, Vector3 worldFocus)
    {
        playerController?.TeleportPlayerTo(worldPosition);
        playerController?.SnapTargetTo(worldFocus, worldPosition);
    }

    float ITourStage.BeginMove(Vector3 worldPosition, Vector3 worldFocus) => BeginMove(worldPosition, worldFocus, -1f);
    // (a world scene's "transition": {"seconds"}: the move in that time)
    float ITourStage.BeginMove(Vector3 worldPosition, Vector3 worldFocus, float seconds) => BeginMove(worldPosition, worldFocus, seconds);

    private float BeginMove(Vector3 worldPosition, Vector3 worldFocus, float seconds)
    {
        // Every move is made in perspective; an orthographic scene switches
        // over once the camera has arrived. One duration for both, so the
        // camera arrives and finishes turning at the same moment.
        playerController?.SetTourProjection(false, 0f);
        float duration = seconds > 0f ? seconds : TransitionDuration(worldPosition, worldFocus);
        playerController?.MovePlayerTo(worldPosition, duration);
        playerController?.MoveTargetTo(worldFocus, duration, worldPosition);
        return duration;
    }

    bool ITourStage.Moving => playerController != null && playerController.isMoving;

    void ITourStage.Arrived(int stop, TourScene scene, Vector3 worldPosition, Vector3 worldFocus)
    {
        currentSceneIndex = stop;
        // (a world's scene without a camera: the user's controls work)
        if (scene.camera_settings.free)
            playerController?.FreeHere();
        else if (scene.camera_settings.IsOrthographic)
            playerController?.SetTourProjection(true, scene.camera_settings.OrthographicSize(worldPosition, worldFocus));
    }

    void ITourStage.Leaving() => playerController?.SetTourProjection(false, 0f);
    void ITourStage.Fade(ModelSettings objects, float seconds) => componentMaker?.ActivateComponents(objects, seconds);
    void ITourStage.ClearEvent() => eventLoader?.ClearTourEvent();
    void ITourStage.StartEvent(EventSettings settings, bool clocked) => eventLoader?.AnimateEvent(settings, clocked);
    void ITourStage.SetEventClock(float seconds) => eventLoader?.SetSceneClock(seconds);
    void ITourStage.ShowText(TourText text) => ShowSceneText(text);
    void ITourStage.ShowView(TourView view) => eventLoader?.SetTourView(view);


    // How long the move to a scene's camera position/focus should take:
    // based on how far the camera and its focus travel and how far the view
    // turns (see TourMotion.Duration).
    private float TransitionDuration(Vector3 endPosition, Vector3 endFocus)
    {
        if (playerController == null)
            return minMoveSeconds;

        Transform player = playerController.player.transform;
        float travel = Mathf.Max(
            Vector3.Distance(player.position, endPosition),
            Vector3.Distance(playerController.FocusPosition, endFocus));

        Vector3 endDirection = endFocus - endPosition;
        float turn = endDirection.sqrMagnitude > 1e-8f
            ? Vector3.Angle(player.forward, endDirection)
            : 0f;

        return TourMotion.Duration(travel, turn, minMoveSeconds, maxMoveSeconds, moveDistanceScale);
    }

    // Fills in the scene's title and body. A scene with neither has its text
    // hidden altogether: the title and body boxes (each text's parent, which
    // carries its translucent background) and the panel behind them
    // (textPanel).
    private void ShowSceneText(TourText text)
    {
        string title = text != null && text.title != null ? text.title : "";
        string body = text != null && text.body != null ? text.body : "";

        if (titleText != null) titleText.text = title;
        if (bodyText != null) bodyText.text = body;

        bool hasText = !string.IsNullOrWhiteSpace(title) || !string.IsNullOrWhiteSpace(body);
        SetTextBoxActive(titleText, hasText);
        SetTextBoxActive(bodyText, hasText);
        if (textPanel != null) textPanel.SetActive(hasText);
    }

    private static void SetTextBoxActive(Text text, bool active)
    {
        if (text == null) return;
        Transform box = text.transform.parent != null ? text.transform.parent : text.transform;
        box.gameObject.SetActive(active);
    }

    // These work mid-move too (TourRunner): Next twice goes straight on to
    // the stop after next; Back mid-move plays back to the stop just left.
    // Next at the last stop goes round to the first, Back at the first to the
    // last.
    public void ReplayScene()
    {
        if (runner == null) return;
        runner.Replay();
    }

    public void RestartTour()
    {
        if (runner == null) return;
        Run(runner.Restart());
    }

    public void NextScene()
    {
        if (runner == null) return;
        Run(runner.Next());
    }

    public void PreviousScene()
    {
        if (runner == null) return;
        Run(runner.Back());
    }
}