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
    public Text titleText;
    public Text bodyText;
    [Tooltip("The translucent panel behind the tour text; hidden with it when a scene has no text.")]
    public GameObject textPanel;
    public Text errorText; // for printing errors

    private List<string> tourFiles = new List<string>();
    private TourFile currentTour;
    private int currentSceneIndex = 0;
    private string targetVersion = VirtueCore.Shared.FileFormat.Version;
    // Only format FileFormat.Version is read: no older versions.
    private List<string> compatibleVersions = new List<string>();

    private ComponentMaker componentMaker;
    private EventLoader eventLoader;

    // Tracks the currently-running tour-loading coroutine, so selecting a
    // new tour while one is still loading aborts it via StopCoroutine
    // instead of racing it. tourLoadToken is a second line of defense,
    // checked right before the tour is actually applied (tourMenu shown,
    // ShowScene called) -- mirrors the modelLoadToken pattern in
    // ComponentMaker, in case this coroutine is ever kicked off some other
    // way that bypasses the StopCoroutine guard in StartTour().
    private Coroutine activeTourLoadCoroutine;
    private int tourLoadToken = 0;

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

        // The tour selected last time, if it's still there, else the EIC tour.
        string savedTour = SavedSettings.GetString(TourKey, null);
        int savedIndex = savedTour == null ? -1 : tourDropdown.options.FindIndex(o => o.text == savedTour);
        if (savedIndex < 0) savedIndex = tourDropdown.options.FindIndex(o => o.text == DefaultTour);
        if (savedIndex >= 0)
        {
            tourDropdown.SetValueWithoutNotify(savedIndex);
            tourDropdown.RefreshShownValue();
        }
        SavedSettings.Register(this, SaveSettings);

        tourMenu.SetActive(false);
    }

    // Which tourFiles entries are from the user's data folder.
    private readonly List<bool> tourIsUser = new List<bool>();

    // The tour list opens in a file browser window (VirtueCore.Shared.FileBrowser)
    // with folders and search, built-in and user tours together. Picking a
    // tour only selects it; Start Tour starts it. The File menu (FileMenu)
    // lists it with the scene files.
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
            titleColour = menu.Find("MenuTitle")?.GetComponent<Graphic>(),
        });
    }

    private const string TourKey = "tour.selected";

    // Selected the first time VIRTUE opens: a tour by its path in the tree.
    // (A tour saved by its name before the one-tree layout isn't found, so
    // this one is selected instead.)
    private const string DefaultTour = "Particle Physics/BNL/EIC/EIC Tour (Detailed)";

    private void SaveSettings()
    {
        int index = tourDropdown.value;
        if (index >= 0 && index < tourDropdown.options.Count)
            SavedSettings.SetString(TourKey, tourDropdown.options[index].text);
    }

    // True while a tour is running (or a world plays as one). A tour's Quit
    // button reloads the scene (PauseMenu.Reset), which then keeps the saved
    // settings.
    public bool TourActive => currentTour != null || worldTour;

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
            return s?.camera_settings != null && !s.camera_settings.free;
        }
    }

    void Awake()
    {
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
        worldTour = true;
        defaultHeadHeight = -1f;   // (measured again as the first scene places the user)
        VirtueCore.SceneLoading.EventLoaderBase.WorldTourPlaying = true;
        currentTour = null;
        tourLoadToken++;
        activeTourLoadCoroutine = StartCoroutine(LoadWorldTourCoroutine(tourLoadToken, file));
    }

    private IEnumerator LoadWorldTourCoroutine(int token, string file)
    {
#if VIRTUE_DEV
        Debug.Log("[TourLog] world tour start: " + file);
#endif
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
#if VIRTUE_DEV
        Debug.Log("[TourLog] world tour loaded: " + file + ", scenes " + (eventLoader.LoadedWorld?.events?.Count ?? -1));
#endif
        if (eventLoader.LoadedWorld?.events == null || eventLoader.LoadedWorld.events.Count == 0)
        {
            ShowError("Error reading world: no scenes");
            yield break;
        }
        try { currentTour = WorldTour.FromWorld(eventLoader.LoadedWorld, file); }
        catch (System.Exception e)
        {
            ShowError("Error reading world: " + e.Message);
            yield break;
        }
        currentSceneIndex = 0;
        OpenTour();
    }

    // Another file picked while a world plays as a tour: its player stops,
    // the loaders leave tour mode (the new file then loads as usual), and
    // the user stays where they are, free to move.
    private void EndWorldTour()
    {
        if (!worldTour) return;
#if VIRTUE_DEV
        Debug.Log("[TourLog] world tour end");
#endif
        StopRunning();
        eventLoader?.RestoreTourReturnState();
        componentMaker?.RestoreTourReturnState();
        rigMoving = false;
        placing = false;
        ResumeLocomotion();
    }

    private void StopRunning()
    {
        if (activeTourLoadCoroutine != null) { StopCoroutine(activeTourLoadCoroutine); activeTourLoadCoroutine = null; EndLoadingBar(); }
        tourLoadToken++;
        if (sceneTransitionCoroutine != null) { StopCoroutine(sceneTransitionCoroutine); sceneTransitionCoroutine = null; }
        eventLoader?.ReleaseSceneClock();
        runner = null;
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

    private void LoadTourFilesIntoDropdown()
    {
        // The one-tree layout (SceneFiles): every tour in StreamingAssets and
        // its subfolders, then in the user's data folder, labeled with their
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

        foreach (UserDataFolder.Entry entry in files)
        {
            // Tours whose header has "hidden": true are left out of the
            // list, the same as hidden scene files.
            if (entry.Hidden)
                continue;
            tourFiles.Add(entry.FullPath);
            tourIsUser.Add(entry.User);
            displayNames.Add(entry.Label);
        }

        tourDropdown.AddOptions(displayNames);
    }

    // Re-reads the tour list from disk (PauseMenu calls this whenever a
    // menu opens), so tours added or removed while the app is running show
    // up. Keeps the currently selected tour selected if it still exists.
    public void RefreshFileList()
    {
        int current = tourDropdown.value;
        string selected = (current >= 0 && current < tourFiles.Count) ? tourFiles[current] : null;

        LoadTourFilesIntoDropdown();

        int index = selected == null
            ? -1
            : tourFiles.FindIndex(f => string.Equals(f, selected, System.StringComparison.OrdinalIgnoreCase));
        tourDropdown.SetValueWithoutNotify(index >= 0 ? index : 0);
        tourDropdown.RefreshShownValue();
    }

    public bool TagsBeforeTour { get; private set; }

    public void StartTour()
    {
        EndWorldTour();
        int index = tourDropdown.value;
        if (index < 0 || index >= tourFiles.Count)
            return;

        // The tour file is read and checked here, before any menu is hidden.
        // This used to happen after the normal menu was already hidden, so a
        // missing (deleted since the list was built), unreadable or
        // wrong-version tour file left the user with no menu at all.
        TourFile tour = ReadTourFile(index);
        if (tour == null)
            return;

        // The button's name tags are off during a tour (its scenes show the
        // tags their objects.name_tags list, NameTagLabel.InTour); Quit Tour
        // puts back the user's choice (PauseMenu.Reset).
        if (currentTour == null) TagsBeforeTour = VirtueCore.Events.NameTagLabel.Shown;
        currentTour = tour;
        // The tour's rig position, model and events aren't the user's
        // settings; nothing is recorded until the tour is quit.
        SavedSettings.Suspended = true;
        VirtueCore.Events.NameTagLabel.Shown = false;

        // An event file still loading is dropped now rather than waited for.
        eventLoader.CancelLoadForTour();

        if (activeTourLoadCoroutine != null)
        {
            StopCoroutine(activeTourLoadCoroutine);
            activeTourLoadCoroutine = null;
            EndLoadingBar();
        }

        tourLoadToken++;
        activeTourLoadCoroutine = StartCoroutine(LoadTourCoroutine(tourLoadToken));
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
            // (its path, so its includes are found from its own folder)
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
        if (index < tourIsUser.Count) tourIsUser.RemoveAt(index);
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

        currentSceneIndex = 0;

        activeTourLoadCoroutine = null;

        OpenTour();
    }

    // The tour as it plays (VirtueCore.Tours.TourRunner): stops and the
    // transitions between them; this is its stage (the user's place, fades,
    // event, text). Each command replaces the one running.
    private TourRunner runner;
    private Coroutine sceneTransitionCoroutine;

    private void Run(IEnumerator play)
    {
        if (sceneTransitionCoroutine != null) StopCoroutine(sceneTransitionCoroutine);
        sceneTransitionCoroutine = StartCoroutine(play);
    }

    // The first stop, in place: there's nothing meaningful to travel from yet.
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

    // Fills in the scene's title and body. A scene with neither has its text
    // box hidden altogether: both text objects and the translucent panel
    // behind them (textPanel).
    private void ShowSceneText(TourText text)
    {
        string title = text != null && text.title != null ? text.title : "";
        string body = text != null && text.body != null ? text.body : "";

        titleText.text = title;
        bodyText.text = body;

        bool hasText = !string.IsNullOrWhiteSpace(title) || !string.IsNullOrWhiteSpace(body);
        titleText.gameObject.SetActive(hasText);
        bodyText.gameObject.SetActive(hasText);
        if (textPanel != null) textPanel.SetActive(hasText);
    }

    // ---- ITourStage

    // A transition puts the user's head on its path every frame (and the
    // first stop at once): the head offset is measured once as it starts,
    // and locomotion stays off until the user arrives at a stop.
    private bool placing;

    void ITourStage.PlaceCamera(Vector3 worldPosition, Vector3 worldFocus)
    {
        if (!ResolveRig()) return;
        float yaw = placing || rigMoving ? rigState.w : rig.eulerAngles.y;
        Quaternion yawRotation = Quaternion.Euler(0f, yaw, 0f);
        if (!placing)
        {
            placing = true;
            rigMoving = false;
            headOffset = HeadOffset(yawRotation);
            // (the CharacterController off while the rig is placed, or it
            // snaps the rig back)
            locomotion?.SetLocomotionEnabled(false);
        }
        rigState = new Vector4(worldPosition.x, worldPosition.y, worldPosition.z,
                               TargetYaw(worldPosition, worldFocus, yawRotation, yaw));
        rigVelocity = Vector4.zero;
        rigAcceleration = Vector4.zero;
        ApplyRigState(rigState);
    }

    float ITourStage.BeginMove(Vector3 worldPosition, Vector3 worldFocus) => BeginMoveFor(worldPosition, worldFocus, -1f);
    float ITourStage.BeginMove(Vector3 worldPosition, Vector3 worldFocus, float seconds) => BeginMoveFor(worldPosition, worldFocus, seconds);

    private float BeginMoveFor(Vector3 worldPosition, Vector3 worldFocus, float seconds)
    {
        if (!ResolveRig()) return 0f;
        placing = false;
        return BeginRigMove(worldPosition, worldFocus, false, seconds);
    }

    bool ITourStage.Moving => rigMoving;

    void ITourStage.Arrived(int stop, TourScene scene, Vector3 worldPosition, Vector3 worldFocus)
    {
        currentSceneIndex = stop;
        placing = false;
        // (a world's scene with a camera holds the user there -- they look
        // and move about in the headset, the joystick off; one without a
        // camera gives the joystick back)
        if (!worldTour || scene.camera_settings.free) ResumeLocomotion();
    }

    void ITourStage.Leaving() { }
    void ITourStage.Fade(ModelSettings objects, float seconds) => componentMaker?.ActivateComponents(objects, seconds);
    void ITourStage.ClearEvent() => eventLoader?.ClearTourEvent();
    void ITourStage.StartEvent(EventSettings settings, bool clocked) => eventLoader?.AnimateEvent(settings, clocked);
    void ITourStage.SetEventClock(float seconds) => eventLoader?.SetSceneClock(seconds);
    void ITourStage.ShowText(TourText text) => ShowSceneText(text);
    void ITourStage.ShowView(TourView view) => eventLoader?.SetTourView(view);

    // These work mid-move too (TourRunner): Next twice heads straight on to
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
    // ------------------------------------------------------------------
    // Moving the user between tour scenes
    //
    // In VR the user *is* the camera, so the tour's camera position is where
    // their head is put: the rig (XRRig, which carries the menus on the left
    // controller) is moved so the head lands there, and turned -- about the
    // vertical axis only, pivoting on the head -- so they face the scene's
    // focus point. The rig is never pitched or rolled, and nothing is done
    // to cancel the user's own head motion, both of which are major causes
    // of VR discomfort.
    //
    // Smoothness: the motion starts and ends with zero speed *and* zero
    // acceleration, and a redirect mid-move (Next/Previous pressed again)
    // continues from the current speed and acceleration instead of
    // restarting from rest -- so there's never a jolt. The rig is updated
    // once per frame from Time.deltaTime, and the head offset is measured
    // once at the start of each move (re-measuring it every frame would
    // feed tracking noise back into the rig). Locomotion (CharacterController,
    // joystick move/turn) is paused during the move so nothing fights it.

    [Header("VR tour movement")]
    [Tooltip("The XR rig to move. Defaults to this object.")]
    public Transform rig;
    [Tooltip("The headset camera. Defaults to Camera.main.")]
    public Transform head;
    [Tooltip("Shortest time a move between scenes takes (s).")]
    public float minMoveSeconds = 1.5f;
    [Tooltip("Longest time a move between scenes takes (s); very long moves approach this.")]
    public float maxMoveSeconds = 8f;
    [Tooltip("Distance (m) at which a move uses ~63% of the extra time above the minimum.")]
    public float moveDistanceScale = 50f;
    [Tooltip("Turn the user (about the vertical only) to face each scene's focus point.")]
    public bool turnToFocus = true;

    private VerticalMovement locomotion;

    private bool rigMoving = false;
    private TourMotion.MotionSegment rigSegment;
    private float rigSegmentTime;
    // xyz: where the head should be; w: rig yaw in degrees (unwrapped, so a
    // turn always takes the short way round).
    private Vector4 rigState, rigVelocity, rigAcceleration;
    // The head's position relative to the rig (in the rig's yaw frame),
    // measured at the start of the current move.
    private Vector3 headOffset;

    private bool ResolveRig()
    {
        if (rig == null) rig = transform;
        if (head == null && Camera.main != null) head = Camera.main.transform;
        if (locomotion == null) locomotion = rig.GetComponent<VerticalMovement>();
        if (locomotion == null) locomotion = FindAnyObjectByType<VerticalMovement>();
        return rig != null && head != null;
    }

    // The point of the rig (in its yaw frame) that a scene's camera places.
    // A world playing as a tour: where the headset sits by default -- the
    // rig's middle at the head's height as the tour started -- so the user's
    // own moves and turns in the headset carry on from the scene's view (the
    // world is placed around the headset's default spot). An older tour:
    // where the head is now, as the move starts.
    private float defaultHeadHeight = -1f;

    private Vector3 HeadOffset(Quaternion yawRotation)
    {
        if (!worldTour) return Quaternion.Inverse(yawRotation) * (head.position - rig.position);
        if (defaultHeadHeight < 0f) defaultHeadHeight = Mathf.Max(0f, head.position.y - rig.position.y);
        return new Vector3(0f, defaultHeadHeight, 0f);
    }

    // Returns how long the move takes (0: teleported); seconds > 0: that long.
    private float BeginRigMove(Vector3 headTarget, Vector3 focus, bool teleport, float seconds = -1f)
    {
        float yaw = rigMoving ? rigState.w : rig.eulerAngles.y;
        Quaternion yawRotation = Quaternion.Euler(0f, yaw, 0f);
        // (from where the placed point is now: the head itself for an older
        // tour, the headset's default spot in a world tour)
        Vector3 from = worldTour && !rigMoving ? rig.position + yawRotation * HeadOffset(yawRotation)
                     : worldTour ? new Vector3(rigState.x, rigState.y, rigState.z) : head.position;
        headOffset = HeadOffset(yawRotation);

        Vector4 start = new Vector4(from.x, from.y, from.z, yaw);
        Vector4 end = new Vector4(headTarget.x, headTarget.y, headTarget.z,
                                  TargetYaw(headTarget, focus, yawRotation, yaw));

        if (teleport)
        {
            rigMoving = false;
            rigState = end;
            rigVelocity = Vector4.zero;
            rigAcceleration = Vector4.zero;
            // The CharacterController has to be off while the rig is placed,
            // or it snaps the rig back to where it was.
            locomotion?.SetLocomotionEnabled(false);
            ApplyRigState(end);
            ResumeLocomotion();
            return 0f;
        }

        float distance = Vector3.Distance(from, headTarget);
        float turn = Mathf.Abs(end.w - yaw);
        float duration = seconds > 0f ? seconds : TourMotion.Duration(distance, turn, minMoveSeconds, maxMoveSeconds, moveDistanceScale);

        // A move already under way carries its motion into the new one.
        Vector4 v0 = rigMoving ? rigVelocity : Vector4.zero;
        Vector4 a0 = rigMoving ? rigAcceleration : Vector4.zero;

        rigSegment = new TourMotion.MotionSegment(start, v0, a0, end, duration);
        rigSegmentTime = 0f;
        rigState = start;
        rigVelocity = v0;
        rigAcceleration = a0;
        rigMoving = true;
        locomotion?.SetLocomotionEnabled(false);
        return duration;
    }

    // Rig yaw (degrees, unwrapped to the nearest equivalent of currentYaw)
    // that leaves the user looking -- horizontally -- at the focus from the
    // head target. Unchanged if turning is off or the focus is straight
    // above/below.
    private float TargetYaw(Vector3 headTarget, Vector3 focus, Quaternion yawRotation, float currentYaw)
    {
        Vector3 look = focus - headTarget;
        look.y = 0f;
        if (!turnToFocus || look.sqrMagnitude < 1e-6f)
            return currentYaw;

        // Account for which way the user is facing within the rig, so it's
        // their view (not just the rig) that ends up facing the focus.
        // (a world tour: the rig's own forward, the headset's default, faces it)
        Vector3 headForward = Quaternion.Inverse(yawRotation) * head.forward;
        headForward.y = 0f;
        float headYaw = !worldTour && headForward.sqrMagnitude > 1e-6f
            ? Mathf.Atan2(headForward.x, headForward.z) * Mathf.Rad2Deg
            : 0f;

        float desired = Mathf.Atan2(look.x, look.z) * Mathf.Rad2Deg - headYaw;
        return currentYaw + Mathf.DeltaAngle(currentYaw, desired);
    }

    private void ApplyRigState(Vector4 state)
    {
        Quaternion rotation = Quaternion.Euler(0f, state.w, 0f);
        Vector3 headPosition = new Vector3(state.x, state.y, state.z);
        rig.SetPositionAndRotation(headPosition - rotation * headOffset, rotation);
    }

    void Update()
    {
        if (!rigMoving)
            return;

        if (rig == null || head == null)
        {
            rigMoving = false;
            return;
        }

        rigSegmentTime += Time.deltaTime;
        rigSegment.Evaluate(rigSegmentTime, out rigState, out rigVelocity, out rigAcceleration);
        ApplyRigState(rigState);

        if (rigSegmentTime >= rigSegment.Duration)
        {
            rigMoving = false;
            rigVelocity = Vector4.zero;
            rigAcceleration = Vector4.zero;
            // (a world tour's stop decides: Arrived)
            if (!worldTour) ResumeLocomotion();
        }
    }

    // Physics picks up the rig's new pose before the CharacterController is
    // switched back on, so it starts from where the rig now is.
    private void ResumeLocomotion()
    {
        Physics.SyncTransforms();
        locomotion?.SetLocomotionEnabled(true);
    }

    void OnDisable()
    {
        // Never leave the user stuck without locomotion.
        if (rigMoving || placing)
        {
            rigMoving = false;
            placing = false;
            ResumeLocomotion();
        }
    }

}
