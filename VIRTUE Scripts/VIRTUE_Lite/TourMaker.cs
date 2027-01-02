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
    public GameObject normalMenu; // The normal menu to hide
    public GameObject tourMenu;   // Tour controls
    public GameObject tourText;
    public Text titleText;
    public Text bodyText;
    public Text errorText; // for printing errors

    private List<string> tourFiles = new List<string>();
    private TourFile currentTour;
    private int currentSceneIndex = 0;
    private bool inTour = false;
    private string targetVersion = VirtueCore.Shared.FileFormat.Version;
    // Only format FileFormat.Version is read: no older versions.
    private List<string> compatibleVersions = new List<string>();
    private ComponentMaker componentMaker;
    private EventLoader eventLoader;
    [SerializeField] private CameraController cameraController;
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

    // Tracks the currently-running tour-loading coroutine, so selecting a
    // new tour while one is still loading aborts it via StopCoroutine
    // instead of racing it. tourLoadToken is a second line of defense,
    // checked right before the tour is actually applied (tourMenu shown,
    // ShowScene called) -- mirrors the modelLoadToken pattern in
    // ComponentMaker, in case this coroutine is ever kicked off some other
    // way that bypasses the StopCoroutine guard in StartTour().
    private Coroutine activeTourLoadCoroutine;
    private int tourLoadToken = 0;

    // The camera has reached the current scene (its move is over).
    private bool sceneArrived;

    void Awake()
    {
        // (before any Start: the saved file may load at startup)
        VirtueCore.SceneLoading.EventLoaderBase.ScenesOpened = OpenScenes;
        VirtueCore.SceneLoading.EventLoaderBase.ScenesClosed = CloseScenes;
        VirtueCore.SceneLoading.EventLoaderBase.SceneStep = StepScene;
        // (the camera buttons greyed out while a scene's camera holds the view)
        VirtueCore.Shared.CameraButtonLock.Locked = () => this != null && CameraHeld;
    }

    void OnDestroy()
    {
        VirtueCore.SceneLoading.EventLoaderBase.ScenesOpened = null;
        VirtueCore.SceneLoading.EventLoaderBase.ScenesClosed = null;
        VirtueCore.SceneLoading.EventLoaderBase.SceneStep = null;
        VirtueCore.Shared.CameraButtonLock.Locked = null;
        VirtueCore.SceneLoading.EventLoaderBase.ScenesPlaying = false;
    }

    // ---- A file's scenes (VirtueCore.Tours.WorldTour; Sean 2027-01-01:
    // every file plays the same way, a scene's camera fixed or free). The
    // file loads as any file does (EventLoader, ComponentMaker); this is
    // the stage its scenes are stepped through on: each scene's camera,
    // show, outlines and transition, as the Event menu's Next and Previous
    // and the Loop button step through them. A scene that gives no camera
    // leaves the view to the user; one that picks nothing shows everything.
    // No text box: on-screen text is each scene's HUD.
    private bool worldTour;
    // A scene's camera has taken the view (until a scene without one, or
    // the file's end, gives it back), and the user's own view from before
    // the file first took it is kept (put back when the file goes).
    private bool cameraTaken, viewKept;

    private void TakeCamera()
    {
        cameraTaken = true;
        if (viewKept || !worldTour) return;
        viewKept = true;
        playerController?.CaptureTourReturnState();
        cameraController?.CaptureTourReturnState();
    }

    private void OpenScenes(string file, int scene)
    {
        if (componentMaker == null) componentMaker = FindAnyObjectByType<ComponentMaker>();
        if (eventLoader == null) eventLoader = FindAnyObjectByType<EventLoader>();
        if (componentMaker == null || eventLoader == null || eventLoader.LoadedWorld == null) return;
        if (TourActive && !worldTour) return;   // (an old tour: its own file)
        if (TourActive) CloseScenes();
        try
        {
            currentTour = WorldTour.FromWorld(eventLoader.LoadedWorld, file);
            runner = new TourRunner(this, currentTour, VirtueCore.SceneLoading.ComponentMakerBase.DefaultFadeSeconds);
        }
        catch (System.Exception e)
        {
            ShowError("Error reading file: " + e.Message);
            currentTour = null;
            runner = null;
            return;
        }
        TourActive = true;
        worldTour = true;
        VirtueCore.SceneLoading.EventLoaderBase.ScenesPlaying = true;
        CurrentTourName = FileListing.StripExtension(Path.GetFileName(file));
        // (full, as the tour list's are: the camera editor reads and copies it)
        CurrentTourPath = FileListing.FullPath(Application.streamingAssetsPath, file);
        currentSceneIndex = scene;
        sceneArrived = false;
#if VIRTUE_DEV
        Debug.Log("[TourLog] scenes opened: " + file + ", " + currentTour.scenes.Count + " scenes, at " + scene);
#endif
        runner.OpenAt(scene);
    }

    // The file goes (another loads, or none): its stepper stops, and if
    // a scene's camera took the view, the user's own from before comes back
    // (the next file isn't left looking at where this one's camera was).
    private void CloseScenes()
    {
        if (!worldTour) return;
#if VIRTUE_DEV
        Debug.Log("[TourLog] scenes closed");
#endif
        StopRunning();
        cameraTaken = false;
        if (viewKept)
        {
            viewKept = false;
            cameraController?.SetTourProjection(false, 0f);
            WorldOrigin.Recenter(Vector3.zero);
            playerController?.RestoreTourReturnState();
            cameraController?.RestoreTourReturnState();
        }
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
        VirtueCore.SceneLoading.EventLoaderBase.ScenesPlaying = false;
        currentTour = null;
        currentSceneIndex = 0;
    }

    private bool StepScene(int dir)
    {
        if (!worldTour || runner == null) return false;
        Run(dir > 0 ? runner.Next() : runner.Back());
        return true;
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
        tourText.SetActive(false);
        // the text box's height follows each scene's text
        VirtueCore.Shared.TourTextFit.Attach(tourText, titleText, bodyText);
        inTour = true;
    }

    // Which tourFiles entries are from the user's data folder.
    private readonly List<bool> tourIsUser = new List<bool>();

    // The tour list opens in a file browser window (VirtueCore.Shared.FileBrowser)
    // with folders and search, built-in and user tours together. Picking a
    // tour only selects it; Start Tour starts it. The File menu (FileMenu)
    // lists it with the models and events.
    public VirtueCore.Shared.FileBrowser.Source BrowserSource { get; private set; }

    private void AttachFileBrowser()
    {
        Transform menu = tourDropdown != null ? tourDropdown.transform.parent : null;
        if (menu == null) return;
        VirtueCore.Shared.FileBrowser.Attach(BrowserSource = new VirtueCore.Shared.FileBrowser.Source
        {
            dropdown = tourDropdown,
            title = "Tour Files",
            isUser = i => i >= 0 && i < tourIsUser.Count && tourIsUser[i],
            style = menu.Find("Start Tour")?.GetComponent<Button>(),
            panel = menu.Find("Panel")?.GetComponent<Graphic>(),
            titleColour = menu.Find("Menu Text")?.GetComponent<Graphic>(),
        });
    }

    private const string TourKey = "tour.selected";

    // Selected the first time VIRTUE opens: a tour file's name.
    private const string DefaultTour = "Particle Physics/BNL/EIC/EIC Tour (Detailed)";

    private void SaveSettings()
    {
        int index = tourDropdown.value;
        if (index >= 0 && index < tourDropdown.options.Count)
            SavedSettings.SetString(TourKey, tourDropdown.options[index].text);
    }

    private void LoadTourFilesIntoDropdown()
    {
        // The one-tree layout (SceneFiles): every tour in StreamingAssets and
        // its subfolders, then in the user's data folder, labelled with their
        // folders ("Particle Physics/CERN/LHC/LHC Tour (Short)").
        string path = Application.streamingAssetsPath;

        if (!Directory.Exists(path))
        {
            if (errorText != null)
                errorText.text = "StreamingAssets not found";

            Debug.LogError("StreamingAssets not found");
            return;
        }

        List<UserDataFolder.Entry> files = UserDataFolder.List(path, "", SceneFiles.IsTourPath);

        tourDropdown.ClearOptions();
        tourFiles.Clear();
        tourIsUser.Clear();

        List<string> displayNames = new List<string>();
        int defaultIndex = -1;
        // The tour selected last time, if any, else the EIC tour.
        string defaultName = SavedSettings.GetString(TourKey, DefaultTour);
        bool defaultFound = false;

        foreach (UserDataFolder.Entry entry in files)
        {
            string name = entry.Label;
            string fullPath = entry.FullPath;

            // Tours whose header has "hidden": true are left out of the
            // list, the same as hidden model and event files.
            if (entry.Hidden)
                continue;

            tourFiles.Add(fullPath);
            tourIsUser.Add(entry.User);
            displayNames.Add(name);

            if (name == defaultName)
            {
                defaultIndex = displayNames.Count - 1;
                defaultFound = true;
            }
            else if (name == DefaultTour && !defaultFound)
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

    // Re-reads the tour list from disk (PauseMenu calls this whenever the
    // menu opens), so tours added or removed while the app is running show
    // up. Keeps the currently selected tour selected if it still exists.
    public void RefreshFileList()
    {
        int current = tourDropdown.value;
        string selected = (current >= 0 && current < tourFiles.Count) ? tourFiles[current] : null;

        LoadTourFilesIntoDropdown();

        if (selected != null)
        {
            int index = tourFiles.FindIndex(f => string.Equals(f, selected, System.StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                tourDropdown.SetValueWithoutNotify(index);
                tourDropdown.RefreshShownValue();
            }
        }
    }

    // Whether the most recent StartTour() actually started a tour. The tour
    // start button also calls PauseMenu.StartTour() (after this), which
    // checks this so a tour that failed to open doesn't switch the pause
    // menu into tour mode.
    public bool TourActive { get; private set; }

    // Whether a scene's own camera holds the view (the camera buttons greyed
    // out: CameraButtonLock): through a tour, and in a world that plays as
    // one while a scene with a camera shows (a free scene leaves it to the user).
    public bool CameraHeld
    {
        get
        {
            if (!TourActive) return false;
            if (!worldTour) return true;
            if (currentTour?.scenes == null || currentSceneIndex < 0 || currentSceneIndex >= currentTour.scenes.Count) return false;
            TourScene s = currentTour.scenes[currentSceneIndex];
            // (given back to the user by the camera editor: ReleaseCamera)
            return cameraTaken && s?.camera_settings != null && !s.camera_settings.free;
        }
    }

    // The camera editor (a file with "camera_editor"): the scene's camera has
    // arrived, and from here the view is the user's, with the app's ordinary
    // controls, as after a scene with no camera. The next scene change flies
    // to the file's own camera again.
    public void ReleaseCamera()
    {
        if (!cameraTaken) return;
        cameraTaken = false;
        playerController?.FreeHere();
        cameraController?.ReleaseToFree();
    }

    // For tools that need to know where the tour is (the dev camera picker).
    public TourFile CurrentTour => currentTour;
    public int CurrentSceneIndex => currentSceneIndex;
    public string CurrentTourName { get; private set; } = "";
    public string CurrentTourPath { get; private set; } = "";

    // The camera has arrived at the current scene (false while a tour loads
    // and during every move), and a stamp that changes with each arrival --
    // including the first scene's, which teleports with no move.
    public bool SceneArrived => sceneArrived;
    public int ArrivalStamp { get; private set; }

    public void StartTour()
    {
        if (worldTour) CloseScenes();
        int index = tourDropdown.value;
        if (index < 0 || index >= tourFiles.Count)
        {
            TourActive = false;
            return;
        }

        // The tour file is read and checked here, before any menu is hidden.
        // This used to happen after the normal menu was already hidden, so a
        // missing (deleted since the list was built), unreadable or
        // wrong-version tour file left the user with no menu at all.
        TourFile tour = ReadTourFile(index);
        if (tour == null)
        {
            TourActive = false;
            FindAnyObjectByType<PauseMenu>()?.CancelTour();
            return;
        }

        // Remember what the user had, so ExitTour can put it back. Skipped
        // if a tour is somehow already running, so its saved state (from
        // before that tour) isn't overwritten with tour state.
        if (!TourActive)
        {
            componentMaker.CaptureTourReturnState();
            eventLoader.CaptureTourReturnState();
            playerController?.CaptureTourReturnState();
            cameraController?.CaptureTourReturnState();
        }

        // An event file still loading is dropped now rather than waited for
        // (the return state above already recorded it, so ExitTour reloads it).
        eventLoader.CancelLoadForTour();

        TourActive = true;
        currentTour = tour;
        CurrentTourName = FileListing.StripExtension(Path.GetFileName(tourFiles[index]));
        CurrentTourPath = tourFiles[index];
        // The tour's camera, model and events aren't the user's settings.
        SavedSettings.Suspended = true;

        if (activeTourLoadCoroutine != null)
        {
            StopCoroutine(activeTourLoadCoroutine);
            activeTourLoadCoroutine = null;
            EndLoadingBar();
        }

        tourLoadToken++;
        sceneArrived = false;   // until the first scene is in place
        activeTourLoadCoroutine = StartCoroutine(LoadTourCoroutine(tourLoadToken));
    }

    // Leaves the tour and puts the user back where they were before it
    // started -- same model and event file, camera position and view mode,
    // menus -- without reloading the scene, so everything the tour didn't
    // touch (volume, HUD, sliders, typed fields...) is simply left as is.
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
        cameraTaken = false;

        TourActive = false;
        currentTour = null;
        currentSceneIndex = 0;

        tourMenu.SetActive(false);
        tourText.SetActive(false);
        titleText.text = "";
        bodyText.text = "";
        normalMenu.SetActive(true);

        // Back to the plain origin, which the free camera's views assume.
        WorldOrigin.Recenter(Vector3.zero);

        playerController?.RestoreTourReturnState();
        cameraController?.RestoreTourReturnState();
        componentMaker.RestoreTourReturnState();
        eventLoader.RestoreTourReturnState();

        SavedSettings.Suspended = false;
    }

    // Reads and validates the tour at tourFiles[index]. Shows an error and
    // returns null if it can't be used. A file that no longer exists is also
    // removed from the tour list.
    private TourFile ReadTourFile(int index)
    {
        string path = tourFiles[index];

        if (!File.Exists(path))
        {
            ShowError("Tour file \"" + FileListing.StripExtension(Path.GetFileName(path)) + "\" no longer exists.");
            RemoveTourOption(index);
            return null;
        }

        TourFile tour;
        try
        {
            tour = TourFile.FromJson(File.ReadAllText(path), path);
        }
        catch (System.Exception e)
        {
            ShowError("Error reading tour file: " + e.Message);
            return null;
        }

        if (tour == null || tour.header == null || tour.scenes == null)
        {
            ShowError("Error reading tour file: not a valid tour.");
            return null;
        }

        if (!VersionCheck.IsCompatible(tour.header.version, targetVersion, compatibleVersions))
        {
            ShowError("Tour JSON file is not version " + targetVersion + ".");
            Debug.LogError("Tour JSON file is not version " + targetVersion + ".");
            return null;
        }

        return tour;
    }

    private void RemoveTourOption(int index)
    {
        tourFiles.RemoveAt(index);
        tourDropdown.options.RemoveAt(index);
        tourDropdown.SetValueWithoutNotify(Mathf.Clamp(index, 0, Mathf.Max(0, tourFiles.Count - 1)));
        tourDropdown.RefreshShownValue();
    }

    private void ShowError(string message)
    {
        if (errorText != null) errorText.text = message;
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
            // Resolved by ComponentMaker like any other model reference, so
            // it can be a plain name or include a subfolder.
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
            string eventsFilePath = currentTour.header.events_file;
            yield return new WaitUntil(() => eventLoader.activeCoroutines == 0);
            yield return new WaitUntil(() => eventLoader.loadingEvent == false);
            LoadingBar.Range(modelShare, 1f);
            eventLoader.LoadTourFile(eventsFilePath);
            yield return new WaitUntil(() => eventLoader.loadingTour == false);
            LoadingBar.ClearRange();
            // (hidden here too: a tour of the world already shown reloads
            // nothing, so the event loader's own load, which hides it, never runs)
            if (bar != null) bar.Hide();

        }

        if (token != tourLoadToken)
            yield break;

        tourMenu.SetActive(true);
        TextHidden = false;
        tourText.SetActive(true);
        currentSceneIndex = 0;

        activeTourLoadCoroutine = null;

        OpenTour();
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
            ShowError("Error reading tour file: " + e.Message);
            runner = null;
            return;
        }
        Run(runner.Open());
    }

    // Fills in the scene's title and body. A scene with neither has its text
    // box hidden altogether -- tourText holds both text boxes and the
    // translucent panel behind them.
    private void ShowSceneText(TourText text)
    {
        string title = text != null && text.title != null ? text.title : "";
        string body = text != null && text.body != null ? text.body : "";

        titleText.text = title;
        bodyText.text = body;

        sceneHasText = !string.IsNullOrWhiteSpace(title) || !string.IsNullOrWhiteSpace(body);
        tourText.SetActive(sceneHasText && !TextHidden);
    }

    // Hidden by the user (H) for a clear view; stays hidden from scene to
    // scene until shown again or a new tour starts.
    public bool TextHidden { get; private set; }
    private bool sceneHasText;

    public void SetTextHidden(bool hidden)
    {
        TextHidden = hidden;
        if (TourActive) tourText.SetActive(sceneHasText && !hidden);
    }

    // ---- ITourStage

    void ITourStage.PlaceCamera(Vector3 worldPosition, Vector3 worldFocus)
    {
        // Floating origin: a scene far from (0, 0, 0) (the LHC tour's
        // miniature and CMS, ~8 km out) would jitter as the camera moves, as
        // floats there only resolve ~1 mm. The origin moves next to it first
        // (the camera rig moves along, so nothing jumps). See WorldOrigin.
        WorldOrigin.RecenterNear(worldFocus);
        Vector3 p = WorldOrigin.ToRender(worldPosition), f = WorldOrigin.ToRender(worldFocus);
        TakeCamera();
        playerController?.TeleportPlayerTo(p);
        cameraController?.SnapTargetTo(f, p);
    }

    float ITourStage.BeginMove(Vector3 worldPosition, Vector3 worldFocus) => BeginMove(worldPosition, worldFocus, -1f);
    // (a world scene's "transition": {"seconds"}: the move in that time)
    float ITourStage.BeginMove(Vector3 worldPosition, Vector3 worldFocus, float seconds) => BeginMove(worldPosition, worldFocus, seconds);

    private float BeginMove(Vector3 worldPosition, Vector3 worldFocus, float seconds)
    {
        WorldOrigin.RecenterNear(worldFocus);
        Vector3 p = WorldOrigin.ToRender(worldPosition), f = WorldOrigin.ToRender(worldFocus);
        // Every move is made in perspective; an orthographic scene switches
        // over once the camera has arrived. One duration for both, so the
        // camera arrives and finishes turning at the same moment.
        TakeCamera();
        cameraController?.SetTourProjection(false, 0f);
        float duration = seconds > 0f ? seconds : TransitionDuration(p, f);
        playerController?.MovePlayerTo(p, duration);
        cameraController?.MoveTargetTo(f, duration, p);
        return duration;
    }

    bool ITourStage.Moving =>
        (playerController != null && playerController.isMoving) || (cameraController != null && cameraController.isMoving);

    void ITourStage.Arrived(int stop, TourScene scene, Vector3 worldPosition, Vector3 worldFocus)
    {
        currentSceneIndex = stop;
        // (a scene without a camera: the view is the user's -- given back,
        // where it is, if the scene before held it; otherwise left as the
        // user has it)
        if (scene.camera_settings.free)
        {
            if (cameraTaken)
            {
                cameraTaken = false;
                playerController?.FreeHere();
                cameraController?.ReleaseToFree();
            }
        }
        else if (scene.camera_settings.IsOrthographic)
        {
            Vector3 p = WorldOrigin.ToRender(worldPosition), f = WorldOrigin.ToRender(worldFocus);
            cameraController?.SetTourProjection(true, scene.camera_settings.OrthographicSize(p, f));
        }
        sceneArrived = true;
        ArrivalStamp++;
    }

    void ITourStage.Leaving()
    {
        sceneArrived = false;
        // (a held camera moves in perspective; the user's own view stays as it is)
        if (cameraTaken || !worldTour) cameraController?.SetTourProjection(false, 0f);
    }

    void ITourStage.Fade(ModelSettings objects, float seconds) => componentMaker?.ActivateComponents(objects, seconds);
    void ITourStage.ClearEvent() => eventLoader?.ClearTourEvent();
    void ITourStage.StartEvent(EventSettings settings, bool clocked) => eventLoader?.AnimateEvent(settings, clocked);
    void ITourStage.OpenEvent(EventSettings settings) => eventLoader?.OpenEvent(settings);
    void ITourStage.StepEvent(EventSettings settings) => eventLoader?.StepEvent(settings);
    void ITourStage.SetEventClock(float seconds) => eventLoader?.SetSceneClock(seconds);
    void ITourStage.ShowText(TourText text) => ShowSceneText(text);
    void ITourStage.ShowView(TourView view) => eventLoader?.SetTourView(view);

    // How long the move to a scene's camera position/focus should take:
    // based on how far the camera and its focus travel and how far the view
    // turns (see TourMotion.Duration).
    private float TransitionDuration(Vector3 endPosition, Vector3 endFocus)
    {
        if (playerController == null || cameraController == null)
            return minMoveSeconds;

        Vector3 startPosition = playerController.player.transform.position;
        float travel = Mathf.Max(
            Vector3.Distance(startPosition, endPosition),
            Vector3.Distance(cameraController.FocusPosition, endFocus));

        Vector3 endDirection = endFocus - endPosition;
        float turn = endDirection.sqrMagnitude > 1e-8f
            ? Vector3.Angle(cameraController.transform.forward, endDirection)
            : 0f;

        return TourMotion.Duration(travel, turn, minMoveSeconds, maxMoveSeconds, moveDistanceScale);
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
    // The arrow keys step through a file's scenes, whoever has the camera:
    // Right and Left as Next and Previous, Down as Replay. (The camera
    // flies on W, A, S and D alone: the project's Horizontal and Vertical
    // axes have no arrow keys. Sean 2027-01-01.) Not while a file browser is
    // open or a text box is being typed in: the keys are its own there.
    void Update()
    {
        if (!inTour || !TourActive) return;
        if (FileBrowser.IsOpen || TypingText()) return;
        if (!worldTour)
        {
            // (an old tour)
            if (Input.GetKeyDown(KeyCode.RightArrow)) NextScene();
            if (Input.GetKeyDown(KeyCode.LeftArrow)) PreviousScene();
            if (Input.GetKeyDown(KeyCode.UpArrow)) RestartTour();
            if (Input.GetKeyDown(KeyCode.DownArrow)) ReplayScene();
            return;
        }
        if (eventLoader == null) return;
        if (Input.GetKeyDown(KeyCode.RightArrow)) eventLoader.NextEvent();
        if (Input.GetKeyDown(KeyCode.LeftArrow)) eventLoader.PreviousEvent();
        if (Input.GetKeyDown(KeyCode.DownArrow)) eventLoader.AnimateHits();
    }

    private static bool TypingText()
    {
        var system = UnityEngine.EventSystems.EventSystem.current;
        GameObject selected = system != null ? system.currentSelectedGameObject : null;
        if (selected == null) return false;
        if (selected.GetComponent<InputField>() is InputField field && field.isFocused) return true;
        return selected.GetComponent<TMP_InputField>() is TMP_InputField tmp && tmp.isFocused;
    }
}
