using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using System.IO;
using UnityEngine.UI;
using System;
using static System.Net.Mime.MediaTypeNames;
using System.Diagnostics;
using System.Linq;
using System.Collections.Specialized;
using TMPro;
using System.CodeDom;
using VirtueCore.Events;
using VirtueCore.Tours;
using VirtueCore.Shared;



public class EventLoader : MonoBehaviour
{
    public UnityEngine.UI.Text timeText;
    // From the event file header: the HUD clock's unit (display only)
    // and whether it is shown at all.
    private string timeUnit = "ns";
    private bool showTime = true;
    // ns per unit of that time_unit; every time in the event file (and a
    // tour scene's time_before) is in it, and so is the event clock here.
    private double nsPerTimeUnit = 1.0;
    public UnityEngine.UI.Text errorText;
    public UnityEngine.UI.Text EventInfo;
    public UnityEngine.UI.Text Experiment;
    public UnityEngine.UI.Text MaxText;
    public UnityEngine.UI.Text MinText;
    public GameObject LogColorbar;
    public GameObject LinColorbar;
    private StreamReader source;

    private EventParticles particles = new EventParticles();

    // Shows and hides the current event's objects as its clock runs: only
    // those whose time has just come, not every object every frame (see
    // VirtueCore.Events.EventPlayback).
    private readonly VirtueCore.Events.EventPlayback playback = new VirtueCore.Events.EventPlayback();

    private void SyncPlayback(int i)
    {
        if (hitObjects != null && i >= 0 && i < hitObjects.Length)
            playback.Sync(i, hitObjects[i], hitTime[i], blockObjects[i], blockTime[i],
                          clusterObjects[i], clusterTime[i], jetObjects[i], jetTime[i],
                          trackObjects[i], trackTime[i]);
    }

    // While looping, an event's clock stops at its end (time after) and
    // holds there until the loop moves on (EventHeaderMath.MinLoopSeconds).
    private float LoopClock(float t) =>
        looping || EventRepeats ? Mathf.Min(t, timeBeforeCollision + timeAfterCollision) : t;

    // An event with "loop": true (its event file) replays in place at its
    // end while it plays on its own (Animate Event, or a tour scene); the
    // event loop, going round the file's events, plays it once as any other.
    // A tour scene's "time_after", if given, replaces the file's.
    private float tourAfter = float.NaN;
    private bool EventRepeats => animating && !looping && eventLoops != null && iEvt >= 0 && iEvt < eventLoops.Length && eventLoops[iEvt];
    // The energy scale labels, formatted once per event (Update reads them
    // every frame).
    private readonly VirtueCore.Shared.EnergyLabels maxLabels = new VirtueCore.Shared.EnergyLabels();
    private readonly VirtueCore.Shared.EnergyLabels minLabels = new VirtueCore.Shared.EnergyLabels();

    private string[] events;
    private float[][] hitTime;
    private float[][] clusterTime;
    private float[][] jetTime;
    private float[][] blockTime;
    private string[] infoTexts;
    private bool[] eventLoops;   // each event's own "loop" (EventRepeats)
    // Each event's own "playback" (time_before, time_after, speed,
    // show_time): over the header's for that event; a tour scene's over both.
    private Event_Data[] eventPlayback;
    private Event_Data OwnPlayback => eventPlayback != null && iEvt >= 0 && iEvt < eventPlayback.Length ? eventPlayback[iEvt] : null;
    private bool ShowsTime => OwnPlayback is Event_Data own && own.show_time >= 0 ? own.show_time == 1 : showTime;
    private float?[] maxTexts;
    private float?[] minTexts;
    private double eScale = 1;
    private float scale = 1.0f;
    private float units = 1.0f;
    private float totScale = 1.0f;
    private GameObject[][] hitObjects;
    private GameObject[][] clusterObjects;
    private GameObject[][] jetObjects;
    // Holds every event object (not the particles, which place themselves
    // through WorldOrigin.ToRender): it follows the floating origin, so a tour
    // far from (0, 0, 0) renders its events steadily, and discards a replaced
    // file's objects without stalling.
    private readonly EventObjectGroups eventGroups = new EventObjectGroups();
    private int adoptedEvents = 0;   // events whose objects eventGroups holds

    private void AdoptEventObjects(int i)
    {
        eventGroups.Take(i, hitObjects[i], blockObjects[i], clusterObjects[i], jetObjects[i], trackObjects[i]);
        adoptedEvents = i + 1;
    }
    private GameObject[][] blockObjects;
    private List<GameObject>[] trackObjects;
    private List<float>[] trackTime;


    private int iEvt = 0;
    private int clearingiEvt = -1;
    private string fileContents;
    private string energy_unit;
    private string color_bar;
    private string headerVersion;
    private string headerExperiment;
    private float headerBField;
    private Vector3 bFieldDirection = Vector3.forward;
    private float[] trackerGeometry;

    // (by path in the one-tree layout: TreeFiles)
    private string filename = "Particle Physics/BNL/EIC/ePIC Events.vscene.json";
    private string lastFilename = null;
    private string targetVersion = VirtueCore.Shared.FileFormat.Version;
    // Only format FileFormat.Version is read: no older versions.
    private List<string> compatibleVersions = new List<string>();
    private float trackSegmentLength = 0.05f;
    public float speed = 5; //speed of light is [speed] m/s

    // The event file's own speed and times before and after the collision
    // (its header, or defaults for any it leaves out). Outside a tour the
    // events play at fileSpeed times the event menu's speed slider.
    private float fileSpeed = 5f;
    private float fileBefore = 10f;
    private float fileAfter = 50f;
    private float speedScale = 1f;
    private Slider speedSlider;
    private UnityEngine.UI.Text speedCaption;

    // The event clock, in the file's time unit: clockBase at clockStart, then
    // running at clockSpeed. Moving the speed slider during an event carries
    // on from where the clock is instead of jumping.
    private const float LightSpeed = 0.299792f;  // m per ns
    private float clockBase;
    private float clockStart;
    private float clockSpeed;

    private void RestartClock()
    {
        start_time = VirtueCore.Events.EventClock.PlayTime;
        clockStart = start_time;
        clockBase = 0f;
        clockSpeed = speed;
    }

    private float EventClock() => clockBase + (VirtueCore.Events.EventClock.PlayTime - clockStart) * clockSpeed / LightSpeed;
    private List<string> fileNames = new List<string>();
    private List<string> displayNames = new List<string>();
    // Event files whose header has "hidden": true -- kept out of the
    // dropdown (fileNames/displayNames) but still loadable by reference.
    private List<string> hiddenFileNames = new List<string>();
    public TMP_Dropdown fileDropdown;

    private bool animating = false;
    private bool looping = false;

    private float start_time = 0f;

    public UnityEngine.UI.Text loopEvents;

    private float timeBeforeCollision = 10f;  // Time to animate before collision in ns
    private float timeAfterCollision = 50f;  // Time to animate after collision in ns

    public int activeCoroutines = 0;

    private bool colorOn = true;

    public bool loadingEvent = false;
    public bool loadingTour = false;
    public bool inTour = false;
    public bool autoAnimate = true;

    // Tracks whichever event-loading coroutine (dropdown/Resources-driven or
    // file-picker-driven) is currently running, so a new load request can
    // abort it via CancelAndClearCurrentLoad instead of being silently
    // ignored or racing it with a second concurrent coroutine.
    private Coroutine activeLoadCoroutine;

    // Found at runtime the same way TourMaker finds both of these, since
    // EventLoader and ComponentMaker are otherwise independent scripts.
    private ComponentMaker componentMaker;

    // Start is called before the first frame update
    // The file list is built here rather than in Start, because Awake runs
    // for every script before any Start: ComponentMaker's Start can load
    // the default model, whose header.event_file then asks for an event
    // file by name. If that came before this list existed, the file wasn't
    // found, the event was emptied (clearing filename), and Start below
    // fell back to the first listed file instead of the default.
    void Awake()
    {
        LoadFilesIntoDropdown();
        PlaceOnGrid();
        BuildSpeedRow();
        ArrowEventButtons();
        MoveAddButtonIntoBrowser();
        FitMenu();
    }

    // The menu on the grid it shares with the model menu (MenuGrid): the
    // speed row (added by BuildSpeedRow) at the top, then Load/Animate,
    // Clear/Loop and Previous/Next. The event list is the File menu's
    // (FileMenu): the dropdown stays, hidden, holding the list.
    private const int EventRows = 4;

    private void PlaceOnGrid()
    {
        Transform menu = fileDropdown != null ? fileDropdown.transform.parent : null;
        if (menu == null) return;
        fileDropdown.gameObject.SetActive(false);
        menu.Find("Upload Event")?.gameObject.SetActive(false);
        MenuGrid.Place(menu, "Load Hits", MenuGrid.Left, 2);
        MenuGrid.Place(menu, "Animate Hits", MenuGrid.Right, 2);
        MenuGrid.Place(menu, "Clear Hits", MenuGrid.Left, 1);
        MenuGrid.Place(menu, "Loop Animation", MenuGrid.Right, 1);
        MenuGrid.Place(menu, "Previous Event", MenuGrid.Left, 0);
        MenuGrid.Place(menu, "Next Event", MenuGrid.Right, 0);
    }

    private void FitMenu()
    {
        var menu = fileDropdown != null ? fileDropdown.transform.parent as RectTransform : null;
        PauseMenu pause = FindAnyObjectByType<PauseMenu>(FindObjectsInactive.Include);
        if (menu == null || pause == null || pause.navigationMenu == null) return;
        MenuGrid.Fit(menu, pause.navigationMenu.GetComponent<RectTransform>(), EventRows);
    }

    // ---- Event information ----
    // In the HUD's left part, clear of the event in the middle of the
    // screen: a text too long for one line there is split over two about
    // equal ones, only as wide as that takes (a third line would run into
    // the colour bar below).
    private const float InfoWidth = 240f, InfoMaxWidth = 530f, InfoOneLine = 20f, InfoTwoLines = 36f;
    private string shownInfo;

    private void ShowInfo(string info)
    {
        EventInfo.text = info;
        if (info == shownInfo) return;
        shownInfo = info;

        float width = InfoWidth;
        if (InfoHeight(info, width) > InfoOneLine)
            for (width = InfoWidth / 2f; width < InfoMaxWidth && InfoHeight(info, width) > InfoTwoLines;)
                width += 10f;
        width = Mathf.Min(width, InfoMaxWidth);
        RectTransform rect = EventInfo.rectTransform;
        rect.sizeDelta = new Vector2(width, rect.sizeDelta.y);
        rect.anchoredPosition = new Vector2(width * rect.pivot.x, rect.anchoredPosition.y);
    }

    private float InfoHeight(string info, float width)
    {
        TextGenerationSettings settings = EventInfo.GetGenerationSettings(new Vector2(width, 0f));
        return EventInfo.cachedTextGeneratorForLayout.GetPreferredHeight(info ?? "", settings) / EventInfo.pixelsPerUnit;
    }

    // ---- File browser ----
    // The event list opens in a file browser window (VirtueCore.Shared.
    // FileBrowser) with folders and search. Adding a file happens there
    // (Add File), so the menu's Upload Event button goes and the dropdown
    // takes its cell too. Added files are kept (AddedFiles) and listed after
    // the built-in ones until removed.
    private VirtueCore.Shared.FileBrowser.Source browserSource;
    private readonly List<string> browserPaths = new List<string>();
    // Also listed by the File menu (FileMenu), with the other files.
    public VirtueCore.Shared.FileBrowser.Source BrowserSource => browserSource;

    private void MoveAddButtonIntoBrowser()
    {
        Transform menu = fileDropdown != null ? fileDropdown.transform.parent : null;
        var upload = menu != null ? menu.Find("Upload Event") as RectTransform : null;
        if (upload == null) return;
        var dropdownRect = (RectTransform)fileDropdown.transform;
        float left = dropdownRect.anchoredPosition.x - dropdownRect.sizeDelta.x / 2f;
        float right = upload.anchoredPosition.x + upload.sizeDelta.x / 2f;
        upload.gameObject.SetActive(false);
        dropdownRect.sizeDelta = new Vector2(right - left, dropdownRect.sizeDelta.y);
        dropdownRect.anchoredPosition = new Vector2((left + right) / 2f, dropdownRect.anchoredPosition.y);
    }

    private void AttachFileBrowser()
    {
        Transform menu = fileDropdown != null ? fileDropdown.transform.parent : null;
        if (menu == null) return;
        browserSource = new VirtueCore.Shared.FileBrowser.Source
        {
            dropdown = fileDropdown,
            title = "Event Files",
            path = i => i >= 0 && i < browserPaths.Count ? browserPaths[i] : null,
            isUser = i => i >= 0 && i < fileNames.Count && Path.IsPathRooted(fileNames[i]),
            reselected = ReloadSelected,
            addFile = AddEventFile,
            removeUser = RemoveEventFile,
            style = menu.Find("Load Hits")?.GetComponent<Button>(),
            panel = menu.Find("Panel")?.GetComponent<Graphic>(),
            titleColour = menu.Find("Menu Text")?.GetComponent<Graphic>(),
        };
        VirtueCore.Shared.FileBrowser.Attach(browserSource);
    }

    private void AddEventFile()
    {
        errorText.text = "";
        NativeFilePicker.PickFile(path =>
        {
            if (path != null) AddPickedFile(path);
        });
    }

    // A picked event file kept (AddedFiles) and loaded; the File menu's Add
    // File calls this for a file it found to be an event file (FileKinds).
    public void AddPickedFile(string path)
    {
        errorText.text = "";
        if (!string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
        {
            errorText.text = "Not a .json file";
            return;
        }
        AddedFiles.Add("Events", path, browserSource, added =>
        {
            RefreshFileList();
            int index = fileNames.IndexOf(added);
            if (index < 0) return;
            // Selecting it loads it (the dropdown's onValueChanged); the
            // file already selected (replaced) is loaded again.
            if (fileDropdown.value == index) ReloadSelected(index);
            else fileDropdown.value = index;
        }, message => errorText.text = message);
    }

    private void RemoveEventFile(int index)
    {
        if (index < 0 || index >= fileNames.Count) return;
        if (!AddedFiles.Remove(fileNames[index])) return;
        // The loaded event stays loaded; it's just no longer listed.
        RefreshFileList();
    }

    // Lists the files again, keeping the current file shown.
    private void RefreshFileList()
    {
        LoadFilesIntoDropdown();
        int listed = FileSelection.FindExact(fileNames, filename);
        if (listed >= 0)
            FileSelection.ShowSelection(fileDropdown, listed);
        else if (!string.IsNullOrEmpty(filename))
            FileSelection.ShowUnlisted(fileDropdown, ListLabel(filename));
        else
            FileSelection.ShowSelection(fileDropdown, -1);
    }

    // A file's label: an added file by its name, a built-in one by its folder.
    private static string ListLabel(string name) => TreeFiles.Label(name);

    // The list entry (listed or hidden) a reference names -- a tree path, a
    // full path, or a name with or without folders -- else the reference.
    private string ListedName(string reference)
    {
        int i = FileSelection.FindIndex(fileNames, reference);
        if (i >= 0) return fileNames[i];
        i = FileSelection.FindIndex(hiddenFileNames, reference);
        return i >= 0 ? hiddenFileNames[i] : reference;
    }

    // A list entry's full path, for FileMenu.
    public string FullPathOf(int i) => i >= 0 && i < fileNames.Count ? TreeFiles.Full(fileNames[i]) : null;

    // Previous and Next with the tour arrows' solid triangles beside their
    // words (VirtueCore.Shared.TourArrowButtons), in place of thin arrows.
    private static Sprite arrowSprite;

    private void ArrowEventButtons()
    {
        Transform menu = fileDropdown != null ? fileDropdown.transform.parent : null;
        if (menu == null) return;
        if (arrowSprite == null) arrowSprite = VirtueCore.Shared.TourArrowButtons.MakeIcon(false);
        VirtueCore.Shared.TourArrowButtons.LabelWithArrow(menu.Find("Previous Event") as RectTransform, "Previous", true, arrowSprite);
        VirtueCore.Shared.TourArrowButtons.LabelWithArrow(menu.Find("Next Event") as RectTransform, "Next", false, arrowSprite);
    }

    // ---- Event speed ----
    // A speed row (caption and slider, see VirtueCore.Shared.EventSpeedRow)
    // on the event menu's top row, as the model menu has its expand slider on
    // its top row. Done in Awake, before PauseMenu.Start records the menus'
    // places (FitMenu then fits the menu to its rows).
    private void BuildSpeedRow()
    {
        var menu = fileDropdown != null ? fileDropdown.transform.parent as RectTransform : null;
        if (menu == null) return;
        Button left = menu.Find("Clear Hits")?.GetComponent<Button>();
        Button right = menu.Find("Loop Animation")?.GetComponent<Button>();
        var title = menu.Find("Menu Text") as RectTransform;
        ComponentMaker models = FindAnyObjectByType<ComponentMaker>(FindObjectsInactive.Include);
        Slider template = models != null ? models.explodeSlider : null;
        if (left == null || right == null || template == null) return;

        var leftRect = (RectTransform)left.transform;
        var rightRect = (RectTransform)right.transform;
        float row = leftRect.sizeDelta.y;
        // the top row: the event list is in the File menu (FileMenu)
        float speedY = MenuGrid.RowY(EventRows - 1);
        speedSlider = VirtueCore.Shared.EventSpeedRow.Build(left, template, title != null ? title.GetComponent<Graphic>() : null,
            new Vector2(leftRect.anchoredPosition.x, speedY), new Vector2(rightRect.anchoredPosition.x, speedY), out speedCaption);
        if (speedSlider == null) return;
        VirtueCore.Shared.EventSpeedRow.FitHandleToCell(speedSlider, rightRect);

        // The title row above the speed row; the menu up to its top.
        if (title != null)
            title.anchoredPosition = new Vector2(title.anchoredPosition.x, speedY + row);
        float height = speedY + row / 2f + row;
        float grow = height - menu.sizeDelta.y;
        menu.sizeDelta = new Vector2(menu.sizeDelta.x, height);
        menu.anchoredPosition += new Vector2(0f, menu.pivot.y * grow * menu.localScale.y);

        speedScale = Mathf.Clamp(SavedSettings.GetFloat(SpeedScaleKey, 1f), 0f, VirtueCore.Shared.EventSpeedRow.Max);
        ShowSpeedScale();
        speedSlider.onValueChanged.AddListener(SetSpeedScale);
        SavedSettings.Register(this, () => SavedSettings.SetFloat(SpeedScaleKey, speedScale));
    }

    // In steps of 0.1, so 1.0 (the file's speed) is easy to get back to.
    private void SetSpeedScale(float value)
    {
        speedScale = Mathf.Round(value * 10f) / 10f;
        ShowSpeedScale();
    }

    private void ShowSpeedScale()
    {
        if (speedSlider != null) speedSlider.SetValueWithoutNotify(speedScale);
        if (speedCaption != null) speedCaption.text = VirtueCore.Shared.EventSpeedRow.Caption(speedScale);
    }

    void Start()
    {
        componentMaker = FindAnyObjectByType<ComponentMaker>();
        DropdownReselect.Attach(fileDropdown, ReloadSelected);
        AttachFileBrowser();
        SavedSettings.Register(this, SaveSettings);

        if (RestoreSavedEvent())
            return;

        // (the list holds every scene file, models too: no other file is
        // opened in the default's place)
        int initialIndex = FileSelection.FindIndex(fileNames, filename);
        if (initialIndex != -1)
        {
            filename = fileNames[initialIndex];
        }
        else
        {
            // No listed event files (none at all, or all hidden): start empty.
            ShowEmptyEvent();
            FileSelection.ShowSelection(fileDropdown, -1);
            return;
        }

        // Shown without notifying the dropdown, which would start a load of
        // its own alongside this one. Nothing is loaded again if the model
        // has already started this file as its companion.
        FileSelection.ShowSelection(fileDropdown, FileSelection.FindExact(fileNames, filename));
        LoadFile(chaseCompanion: true);
    }

    // ---- Saved settings ----
    // The event file last loaded (or none) and the event being shown are
    // remembered between launches; the event always starts out looping. A
    // file opened from the phone's storage isn't remembered (it may not be
    // there next time); the one before it stays. The
    // saved file's own header.model_file isn't chased on startup:
    // ComponentMaker restores the model that was loaded last time instead.
    private const string EventFileKey = "event.file";
    private const string SpeedScaleKey = "event.speedScale";   // the speed slider
    private const string IndexKey = "event.index";

    // Set from startup until the saved event is back.
    private bool restoringSettings = false;

    private void SaveSettings()
    {
        if (restoringSettings || loadingEvent || inTour) return;
        // "" is a file opened from storage (null is no event at all).
        if (lastFilename == "") return;

        SavedSettings.SetString(EventFileKey, lastFilename ?? "");
        SavedSettings.SetInt(IndexKey, iEvt);
    }

    // Loads the event file saved last time, if there is one and it still
    // exists. Returns false to fall back to the default event file.
    private bool RestoreSavedEvent()
    {
        if (!SavedSettings.TryGetString(EventFileKey, out string saved))
            return false;

        if (string.IsNullOrEmpty(saved))
        {
            ShowEmptyEvent();
            FileSelection.ShowSelection(fileDropdown, -1);
            return true;
        }

        int listed = FileSelection.FindExact(fileNames, saved);
        if (listed < 0 && FileSelection.FindExact(hiddenFileNames, saved) < 0)
            return false;

        filename = saved;
        lastFilename = saved;
        if (listed >= 0)
            FileSelection.ShowSelection(fileDropdown, listed);
        else
            FileSelection.ShowUnlisted(fileDropdown, TreeFiles.Label(filename));
        // Replaces a load the model may have started as its companion.
        CancelAndClearCurrentLoad();
        restoringSettings = true;
        activeLoadCoroutine = StartCoroutine(LoadJSONFile(chaseCompanion: false));
        return true;
    }

    // Called by LoadJSONFile once the restored file has loaded: the saved
    // event comes back, looping as after any other load.
    private void RestoreSavedPlayback()
    {
        restoringSettings = false;

        int count = hitObjects != null ? hitObjects.Length : 1;
        iEvt = Mathf.Clamp(SavedSettings.GetInt(IndexKey, 0), 0, Mathf.Max(0, count - 1));
        SetHUD();

        LoopAnimation();
    }

    // ---- Returning from a tour ----
    // A tour loads its own event file and drives playback directly, so the
    // event file the user had is saved when the tour starts and reloaded
    // when it ends, instead of reloading the scene.
    private struct TourReturnState
    {
        public string loadedFile;   // "" if no event file was loaded
        public bool autoAnimate;
    }

    private TourReturnState? tourReturnState;
    private Coroutine tourLoadCoroutine;
    private Coroutine animateEventCoroutine;

    public void CaptureTourReturnState()
    {
        tourReturnState = new TourReturnState
        {
            // lastFilename is the file actually loaded (null once a missing
            // companion has emptied the event).
            loadedFile = lastFilename ?? "",
            autoAnimate = autoAnimate
        };
    }

    public void RestoreTourReturnState()
    {
        if (tourLoadCoroutine != null) { StopCoroutine(tourLoadCoroutine); tourLoadCoroutine = null; }
        if (animateEventCoroutine != null) { StopCoroutine(animateEventCoroutine); animateEventCoroutine = null; }
        loadingTour = false;
        inTour = false;

        if (!tourReturnState.HasValue)
            return;

        TourReturnState state = tourReturnState.Value;
        tourReturnState = null;
        autoAnimate = state.autoAnimate;

        if (string.IsNullOrEmpty(state.loadedFile))
        {
            CancelAndClearCurrentLoad();
            ShowEmptyEvent();
            FileSelection.ShowSelection(fileDropdown, -1);
            return;
        }

        // Reloaded even when the tour used this same file, since the tour
        // replaced its playback and HUD.
        filename = state.loadedFile;
        lastFilename = null;
        int listed = FileSelection.FindExact(fileNames, filename);
        if (listed >= 0)
            FileSelection.ShowSelection(fileDropdown, listed);
        else
            FileSelection.ShowUnlisted(fileDropdown, TreeFiles.Label(filename));
        LoadFile(chaseCompanion: false);
    }

    // Starts a tour scene's event. Replaces any scene event that hasn't
    // started yet, so skipping through scenes only ever plays the one the
    // user lands on.
    public void AnimateEvent(EventSettings settings)
    {
        if (animateEventCoroutine != null) StopCoroutine(animateEventCoroutine);
        animateEventCoroutine = StartCoroutine(AnimateEventCoroutine(settings));
    }

    // Clears the current tour scene's event (and cancels one that hasn't
    // started yet) -- used when the camera leaves for another scene, whose
    // event only starts once the camera has arrived.
    public void ClearTourEvent()
    {
        if (animateEventCoroutine != null) StopCoroutine(animateEventCoroutine);
        animateEventCoroutine = StartCoroutine(ClearTourEventCoroutine());
    }

    private IEnumerator ClearTourEventCoroutine()
    {
        yield return new WaitUntil(() => activeCoroutines == 0);
        tourAfter = float.NaN;
        StartClearHits();
        animateEventCoroutine = null;
    }

    private IEnumerator AnimateEventCoroutine(EventSettings settings)
    {
        yield return new WaitUntil(() => activeCoroutines == 0);

        StartClearHits();

        yield return new WaitUntil(() => activeCoroutines == 0);

        // Apply per-scene event settings
        timeBeforeCollision = settings.time_before;
        speed = settings.speed;
        tourAfter = settings.time_after;

        if (settings.index != -1)
        {
            iEvt = settings.index;
            SetHUD();
            AnimateHits();
        }
        else
        {
            SetHUD(true); // no-event scene
            looping = false;
            animating = false;
        }

        animateEventCoroutine = null;
    }


    // Called when a tour starts: an event file still loading is dropped
    // straight away instead of finishing building objects the tour is about
    // to replace (which used to lag the tour start, while the tour waited
    // for it).
    public void CancelLoadForTour()
    {
        if (!loadingEvent)
            return;

        CancelAndClearCurrentLoad();
        ShowEmptyEvent();
    }

    public void LoadTourFile(string newFilename)
    {
        if (tourLoadCoroutine != null) StopCoroutine(tourLoadCoroutine);
        tourLoadCoroutine = StartCoroutine(LoadTourFileCoroutine(newFilename));
    }

    private IEnumerator LoadTourFileCoroutine(string newFilename)
    {
        timeText.text = "";
        EventInfo.text = "";
        Experiment.text = "";
        MaxText.text = "";
        MinText.text = "";
        LogColorbar.SetActive(false);
        LinColorbar.SetActive(false);
        loadingTour = true;
        inTour = true;
        yield return new WaitUntil(() => activeCoroutines == 0);
        yield return new WaitUntil(() => loadingEvent == false);
        autoAnimate = false;
        lastFilename = filename;
        filename = ListedName(newFilename);
        LoadFile();
        yield return new WaitUntil(() => loadingEvent == false);
        loadingTour = false;
    }

    public void UploadNewEvents()
    {
        errorText.text = "";
        // Open file picker to select an FBX or JSON file
        NativeFilePicker.PickFile((string path) =>
        {
            if (path != null)
            {
                string extension = Path.GetExtension(path).ToLower();
                if (extension == ".json")
                {
                    // Handle JSON file
                    StartCoroutine(LoadJsonFileFromPath(path));

                }
                else
                {
                    errorText.text = "Not a .json file";
                }
            }
            else
            {
                UnityEngine.Debug.Log("No file picked.");
            }
        });  // Allow both json and fbx files to be selected
    }

    private IEnumerator LoadJsonFileFromPath(string path)
    {
        if (File.Exists(path))
        {
            lastFilename = "";

            CancelAndClearCurrentLoad();

            activeLoadCoroutine = StartCoroutine(LoadJSONFile(File.ReadAllText(path), path));
        }
        else
        {
            UnityEngine.Debug.LogError("Error loading file: File not found");
            errorText.text = "Error loading file: File not found " + path;
        }

        // Ensure coroutine exits properly
        yield break;
    }

    void SetHUD(bool forceHide = false)
    {
        if (forceHide)
        {
            // Hide colorbars and clear all text
            LogColorbar.SetActive(false);
            LinColorbar.SetActive(false);
            colorOn = false;

            timeText.text = "";
            EventInfo.text = "";
            Experiment.text = "";
            MaxText.text = "";
            MinText.text = "";
            return;
        }

        // Otherwise, normal HUD update
        // One title per scene, the model menu's (ComponentMaker's detector
        // text): the event side's line stays empty.
        Experiment.text = "";
        ShowInfo(infoTexts[iEvt]);
        if (color_bar.Contains("log"))
        {
            LogColorbar.SetActive(true);
            LinColorbar.SetActive(false);
            colorOn = true;
            if (maxTexts[iEvt] != null || minTexts[iEvt] != null)
            {
                MaxText.text = maxLabels.Get(maxTexts, iEvt, energy_unit);
                MinText.text = minLabels.Get(minTexts, iEvt, energy_unit);
            }
        }
        else if (color_bar.Contains("lin"))
        {
            LogColorbar.SetActive(false);
            LinColorbar.SetActive(true);
            colorOn = true;
            if (maxTexts[iEvt] != null || minTexts[iEvt] != null)
            {
                MaxText.text = maxLabels.Get(maxTexts, iEvt, energy_unit);
                MinText.text = minLabels.Get(minTexts, iEvt, energy_unit);
            }
        }
        else
        {
            LogColorbar.SetActive(false);
            LinColorbar.SetActive(false);
            colorOn = false;
        }
        if (inTour)
        {
            LogColorbar.SetActive(false);
            LinColorbar.SetActive(false);
            timeText.text = "";
            EventInfo.text = "";
            Experiment.text = "";
            MaxText.text = "";
            MinText.text = "";
        }

        timeText.text = "";
    }



    // Kept as a genuine zero-parameter method (not a default-value overload)
    // because it's wired directly to UI Button.onClick in the scene, and
    // Unity's persistent-call resolver only binds to an exact-arity match --
    // a default parameter here would silently break that binding.
    public void LoadFile()
    {
        LoadFile(true);
    }

    // Stops whatever event-loading coroutine is currently running (a no-op
    // if none is) and destroys anything it had created so far, so a new
    // load always starts from a clean slate. Safe to call regardless of
    // whether the previous load finished naturally, was still in progress,
    // or never started -- it tolerates null arrays, which
    // covers the case where this runs before any load has ever populated
    // them.
    private void CancelAndClearCurrentLoad()
    {
        eventGeneration++;
        // A restore that's replaced doesn't apply to whatever comes next.
        restoringSettings = false;

        if (activeLoadCoroutine != null)
        {
            StopCoroutine(activeLoadCoroutine);
            activeLoadCoroutine = null;
        }

        loadingEvent = false;
        animating = false;
        looping = false;

        eventGroups.Clear(iEvt, clearingiEvt);
        start_time = 0f;
        iEvt = 0;
        clearingiEvt = -1;
        // An event that was still being made isn't in eventGroups yet. The
        // rest of the arrays are emptied: their objects are on their way out.
        for (int i = 0; hitObjects != null && i < hitObjects.Length; i++)
        {
            if (i >= adoptedEvents)
            {
                DestroyGameObjects(hitObjects[i]);
                DestroyGameObjects(blockObjects[i]);
                DestroyGameObjects(clusterObjects[i]);
                DestroyGameObjects(jetObjects[i]);
                DestroyGameObjects(trackObjects[i]);
            }
            EmptyEventArrays(i);
        }
        adoptedEvents = 0;
        particles.DestroyAll();
        VirtueCore.Models.EventModel.Use(null, 1f);
        playback.Clear();

        // The destroyed objects' materials and meshes aren't freed with them.
        AssetCleanup.UnloadUnusedSoon(this);
    }

    // chaseCompanion controls whether a successfully-loaded event's own
    // header.model_file gets auto-loaded afterward. Direct/manual loads
    // (via the parameterless LoadFile() above) chase it; companion loads
    // triggered the other way (LoadEventFile, below) don't, so the two
    // headers can never chase each other in a loop and the file the user
    // actually selected always wins.
    //
    // No longer gated on loadingEvent == false: selecting a different file
    // while one is still loading now aborts and cleans up the in-progress
    // load (via CancelAndClearCurrentLoad) instead of the request being
    // silently ignored.
    private void LoadFile(bool chaseCompanion)
    {
        if (!String.Equals(filename, lastFilename))
        {
            lastFilename = filename;

            CancelAndClearCurrentLoad();

            activeLoadCoroutine = StartCoroutine(LoadJSONFile(chaseCompanion));
        }
    }

    // For external callers (e.g. ComponentMaker.cs, when a model file's own
    // header.event_file names an event) that just want a named event file
    // loaded normally. This event's own header.model_file (if any) is not
    // chased, since the model file that led here already takes precedence.
    //
    // The event dropdown is switched to the loaded file. If the reference
    // doesn't match any available event file, the previous event is cleared
    // and the event is left empty (dropdown blank) instead. Resolving the
    // name here also matters on Mobile specifically: fileNames are
    // Resources names without an extension, and LoadJSONFile falls back to
    // the first file in Resources/Events when filename matches nothing, so
    // a header reference like "foo.json" (or a missing file) used to load
    // an unrelated event.
    public void LoadEventFile(string newFilename)
    {
        int index = FileSelection.FindIndex(fileNames, newFilename);
        // (a scene just added through the model list: listed here too once
        // the list is read again)
        if (index < 0 && Path.IsPathRooted(newFilename ?? "") && FileSelection.FindIndex(hiddenFileNames, newFilename) < 0)
        {
            RefreshFileList();
            index = FileSelection.FindIndex(fileNames, newFilename);
        }
        if (index >= 0)
        {
            filename = fileNames[index];
        }
        else
        {
            // A file hidden from the list still loads when referenced.
            int hiddenIndex = FileSelection.FindIndex(hiddenFileNames, newFilename);
            if (hiddenIndex < 0)
            {
                UnityEngine.Debug.LogWarning($"Event file \"{newFilename}\" not found -- leaving the event empty.");
                ClearEventFile();
                return;
            }
            filename = hiddenFileNames[hiddenIndex];
        }

        int listed = FileSelection.FindExact(fileNames, filename);
        if (listed >= 0)
            FileSelection.ShowSelection(fileDropdown, listed);
        else
            FileSelection.ShowUnlisted(fileDropdown, TreeFiles.Label(filename));
        LoadFile(chaseCompanion: false);
    }

    // No events (the File menu opening a scene without any): the previous
    // scene's are cleared.
    public void ClearEventFile()
    {
        CancelAndClearCurrentLoad();
        ShowEmptyEvent();
        FileSelection.ShowSelection(fileDropdown, -1);
    }

    // Puts the loader into a "no event loaded" state: one blank event slot
    // (rather than zero, since Update() and the navigation buttons index
    // infoTexts/hitObjects/etc. at iEvt every frame) and a cleared HUD.
    // Callers are responsible for having already destroyed the previous
    // event's objects (CancelAndClearCurrentLoad).
    private void ShowEmptyEvent()
    {
        // Nothing is loaded, so there's no saved playback left to restore.
        restoringSettings = false;
        InitializeEventArrays(1);
        hasEventContent = false;
        timeText.text = "";
        headerExperiment = "";
        color_bar = "";
        SetHUD(true);

        if (errorText.text.StartsWith("Loading files"))
            errorText.text = "";

        // No event file is loaded, so drop the previous file's timing too.
        if (!inTour)
            ResetTimingSettings();

        // Cleared rather than left at the previous file, so selecting any
        // dropdown entry afterward -- including the one that was loaded
        // before -- actually loads it.
        filename = "";
        lastFilename = null;
    }

    private Material MakeMaterial(float[] color_rgba)
    {
        Material material = new Material(Shader.Find("Transparent/Diffuse"))
        {
            color = new Color(
                    color_rgba[0],
                    color_rgba[1],
                    color_rgba[2],
                    color_rgba[3]
                )
        };
        return material;
    }

    // (path: the file's full path, for its includes)
    public IEnumerator LoadJSONFile(string fileText, string path, bool chaseCompanion = true)
    {

        loadingEvent = true;
        EventDataWrapper eventDataWrapper = null;
        int generation = eventGeneration;
        if (errorText.text.StartsWith("Loading files")) errorText.text = "";
        LoadingBar bar = LoadingBar.For(errorText);
        bar?.Show("Loading files", -1f);
        yield return null;
        // Read here and parsed on another thread, so a large file doesn't
        // stall the app; the bar moves meanwhile.
        string text = null;
        Exception readProblem = null;
        try
        {
            text = fileText;

        }
        catch (Exception ex) { readProblem = ex; }
        var parsing = System.Threading.Tasks.Task.Run(() => readProblem == null ? EventFile.FromJson(text, path) : null);
        while (!parsing.IsCompleted)
        {
            yield return null;
            if (generation != eventGeneration) yield break;
        }
        try
        {
            if (readProblem != null) throw readProblem;
            if (parsing.IsFaulted) throw parsing.Exception.InnerException ?? parsing.Exception;
            fileContents = text;
            eventDataWrapper = parsing.Result;

            // Store header data into public variables

            headerVersion = eventDataWrapper.header.version;
        }
        catch (Exception ex)
        {
            bar?.Hide();
            errorText.text = "Error reading event file: " + ex.Message;
            UnityEngine.Debug.LogError("Error reading event file: " + ex.Message);
            // Finish the load as "nothing loaded" -- leaving loadingEvent set
            // here used to leave anything waiting for the load (starting or
            // leaving a tour, the next file) waiting forever.
            loadingEvent = false;
            activeLoadCoroutine = null;
            ShowEmptyEvent();
            yield break;
        }

        if (VersionCheck.IsCompatible(headerVersion, targetVersion, compatibleVersions))
        {
            bar?.Show("Loading files", 0f);
            ParseHeader(eventDataWrapper, chaseCompanion);

            // A file with no events (an empty "events" list, or none at all)

            // still gets one blank slot, since Update() and the navigation

            // buttons index the per-event arrays at iEvt every frame.

            int numEvents = eventDataWrapper.events != null ? eventDataWrapper.events.Count : 0;

            InitializeEventArrays(Math.Max(numEvents, 1));

            try { particles.AddHeader(eventDataWrapper.header.particles, EventGeometry.MakeMaterial); }
            catch (Exception ex)
            {
                errorText.text = "Error loading header particles: " + ex.Message;
                UnityEngine.Debug.LogError("Error loading header particles: " + ex);
            }

            for (int i = 0; i < numEvents; i++)
            {
                // yield return isn't allowed inside a try/catch block in C#
                // iterators, so each step below is caught individually
                // (rather than wrapping the whole per-event body) -- without
                // this, one malformed event (e.g. a stray null from a JSON
                // field JsonUtility couldn't populate) would throw
                // uncaught, silently killing this coroutine mid-loop:
                // loadingEvent would never reset to false and errorText
                // would stay stuck at whatever percentage it last reached,
                // with no error message and no way to recover short of
                // restarting the app.
                bool eventOk = true;
                try
                {
                    ParseEnergyScale(eventDataWrapper.events[i].event_data, i);
                    SetHUD();
                    (hitObjects[i], hitTime[i]) = EventGeometry.CreateHitObjects(eventDataWrapper.events[i].hits, totScale, MakeMaterial);
                }
                catch (Exception ex) { eventOk = false; ReportEventLoadError(ex, i); }
                yield return null;

                if (eventOk)
                {
                    try { (blockObjects[i], blockTime[i]) = EventGeometry.CreateBlockObjects(eventDataWrapper.events[i], totScale, MakeMaterial); }
                    catch (Exception ex) { eventOk = false; ReportEventLoadError(ex, i); }
                }
                yield return null;

                if (eventOk)
                {
                    try { (clusterObjects[i], clusterTime[i]) = EventGeometry.CreateClusterObjects(eventDataWrapper.events[i].clusters, totScale, MakeMaterial); }
                    catch (Exception ex) { eventOk = false; ReportEventLoadError(ex, i); }
                }
                yield return null;

                if (eventOk)
                {
                    try { (jetObjects[i], jetTime[i]) = EventGeometry.CreateJetObjects(eventDataWrapper.events[i].jets, totScale, MakeMaterial); }
                    catch (Exception ex) { eventOk = false; ReportEventLoadError(ex, i); }
                }
                yield return null;

                if (eventOk)
                {
                    try { (trackObjects[i], trackTime[i]) = EventGeometry.CreateTrackObjects(eventDataWrapper.events[i], units, scale, trackerGeometry, trackSegmentLength, headerBField, bFieldDirection, eScale, nsPerTimeUnit); }
                    catch (Exception ex) { eventOk = false; ReportEventLoadError(ex, i); }
                }
                yield return null;

                AdoptEventObjects(i);
                if (eventOk)
                {
                    // A slice at a time: an event can have thousands of
                    // particles (a molecule's atoms, a galaxy's stars).
                    int at = i;
                    Exception problem = null;
                    yield return particles.AddEventGradually(i, eventDataWrapper.events[i], EventGeometry.MakeMaterial,
                        f => bar?.Show("Loading files", (at + f) / Math.Max(1, numEvents)), ex => problem = ex);
                    if (problem != null) { eventOk = false; ReportEventLoadError(problem, i); }
                }
                yield return null;

                if (!eventOk) break;

                bar?.Show("Loading files", (float)(i + 1) / numEvents);
            }
            // The events' still objects, as model parts (see EventModel).
            VirtueCore.Models.EventModel.Use(eventDataWrapper, totScale);
        }
        else
        {
            errorText.text = "Event JSON file is not version " + targetVersion + ".";
            UnityEngine.Debug.LogError("Event JSON file is not version " + targetVersion + ".");
        }

        bar?.Hide();
        RestartClock();

        hasEventContent = EventsHaveContent();

        if (!hasEventContent)

            timeText.text = "";
        loadingEvent = false;
        activeLoadCoroutine = null;

        SetHUD();
        LoopAnimation();
    }

    private void ReportEventLoadError(Exception ex, int eventIndex)
    {
        errorText.text = $"Error loading event {eventIndex}: " + ex.Message;
        UnityEngine.Debug.LogError($"Error loading event {eventIndex}: " + ex);
    }

    public IEnumerator LoadJSONFile(bool chaseCompanion = true)
    {
        loadingEvent = true;

        // An added file (AddedFiles) by its path; a built-in one by its path
        // in the tree (TreeFiles).
        string fullPath = TreeFiles.Full(filename);


        EventDataWrapper eventDataWrapper = null;
        int generation = eventGeneration;
        if (errorText.text.StartsWith("Loading files")) errorText.text = "";
        LoadingBar bar = LoadingBar.For(errorText);
        bar?.Show("Loading files", -1f);
        yield return null;
        // Read here and parsed on another thread, so a large file doesn't
        // stall the app; the bar moves meanwhile.
        string text = null;
        Exception readProblem = null;
        try
        {

            text = MemoryFiles.ReadAllText(fullPath);

        }
        catch (Exception ex) { readProblem = ex; }
        var parsing = System.Threading.Tasks.Task.Run(() => readProblem == null ? EventFile.FromJson(text, fullPath) : null);
        while (!parsing.IsCompleted)
        {
            yield return null;
            if (generation != eventGeneration) yield break;
        }
        try
        {
            if (readProblem != null) throw readProblem;
            if (parsing.IsFaulted) throw parsing.Exception.InnerException ?? parsing.Exception;
            fileContents = text;
            eventDataWrapper = parsing.Result;

            // Store header data into public variables

            headerVersion = eventDataWrapper.header.version;
        }
        catch (Exception ex)
        {
            bar?.Hide();
            errorText.text = "Error reading event file: " + ex.Message;
            UnityEngine.Debug.LogError("Error reading event file: " + ex.Message);
            // Finish the load as "nothing loaded" -- leaving loadingEvent set
            // here used to leave anything waiting for the load (starting or
            // leaving a tour, the next file) waiting forever.
            loadingEvent = false;
            activeLoadCoroutine = null;
            ShowEmptyEvent();
            yield break;
        }

        if (VersionCheck.IsCompatible(headerVersion, targetVersion, compatibleVersions))
        {
            bar?.Show("Loading files", 0f);
            ParseHeader(eventDataWrapper, chaseCompanion);

            // A file with no events (an empty "events" list, or none at all)

            // still gets one blank slot, since Update() and the navigation

            // buttons index the per-event arrays at iEvt every frame.

            int numEvents = eventDataWrapper.events != null ? eventDataWrapper.events.Count : 0;

            InitializeEventArrays(Math.Max(numEvents, 1));

            try { particles.AddHeader(eventDataWrapper.header.particles, EventGeometry.MakeMaterial); }
            catch (Exception ex)
            {
                errorText.text = "Error loading header particles: " + ex.Message;
                UnityEngine.Debug.LogError("Error loading header particles: " + ex);
            }
            SetHUD();
            for (int i = 0; i < numEvents; i++)
            {
                // See the matching loop in LoadJSONFile(TextAsset, bool) for
                // why each step is caught individually instead of wrapping
                // the whole per-event body: yield return isn't allowed
                // inside a try/catch block in C# iterators.
                bool eventOk = true;
                try
                {
                    ParseEnergyScale(eventDataWrapper.events[i].event_data, i);
                    SetHUD();
                    (hitObjects[i], hitTime[i]) = EventGeometry.CreateHitObjects(eventDataWrapper.events[i].hits, totScale, MakeMaterial);
                }
                catch (Exception ex) { eventOk = false; ReportEventLoadError(ex, i); }
                yield return null;

                if (eventOk)
                {
                    try { (blockObjects[i], blockTime[i]) = EventGeometry.CreateBlockObjects(eventDataWrapper.events[i], totScale, MakeMaterial); }
                    catch (Exception ex) { eventOk = false; ReportEventLoadError(ex, i); }
                }
                yield return null;

                if (eventOk)
                {
                    try { (clusterObjects[i], clusterTime[i]) = EventGeometry.CreateClusterObjects(eventDataWrapper.events[i].clusters, totScale, MakeMaterial); }
                    catch (Exception ex) { eventOk = false; ReportEventLoadError(ex, i); }
                }
                yield return null;

                if (eventOk)
                {
                    try { (jetObjects[i], jetTime[i]) = EventGeometry.CreateJetObjects(eventDataWrapper.events[i].jets, totScale, MakeMaterial); }
                    catch (Exception ex) { eventOk = false; ReportEventLoadError(ex, i); }
                }
                yield return null;

                if (eventOk)
                {
                    try { (trackObjects[i], trackTime[i]) = EventGeometry.CreateTrackObjects(eventDataWrapper.events[i], units, scale, trackerGeometry, trackSegmentLength, headerBField, bFieldDirection, eScale, nsPerTimeUnit); }
                    catch (Exception ex) { eventOk = false; ReportEventLoadError(ex, i); }
                }
                yield return null;

                AdoptEventObjects(i);
                if (eventOk)
                {
                    // A slice at a time: an event can have thousands of
                    // particles (a molecule's atoms, a galaxy's stars).
                    int at = i;
                    Exception problem = null;
                    yield return particles.AddEventGradually(i, eventDataWrapper.events[i], EventGeometry.MakeMaterial,
                        f => bar?.Show("Loading files", (at + f) / Math.Max(1, numEvents)), ex => problem = ex);
                    if (problem != null) { eventOk = false; ReportEventLoadError(problem, i); }
                }
                yield return null;

                if (!eventOk) break;

                bar?.Show("Loading files", (float)(i + 1) / numEvents);
            }
            // The events' still objects, as model parts (see EventModel).
            VirtueCore.Models.EventModel.Use(eventDataWrapper, totScale);
        }
        else
        {
            errorText.text = "Event JSON file is not version " + targetVersion + ".";
            UnityEngine.Debug.LogError("Event JSON file is not version " + targetVersion + ".");
        }

        bar?.Hide();
        RestartClock();

        hasEventContent = EventsHaveContent();

        if (!hasEventContent)

            timeText.text = "";
        loadingEvent = false;
        activeLoadCoroutine = null;

        SetHUD();
        if (restoringSettings)
            RestoreSavedPlayback();
        else
            LoopAnimation();
    }

    private void ParseHeader(EventDataWrapper eventDataWrapper, bool chaseCompanion = true)
    {
        headerExperiment = LegacyField.Resolve(eventDataWrapper.header.title, eventDataWrapper.header.experiment);
        headerBField = eventDataWrapper.header.tracker_settings.B_field_T;


        energy_unit = eventDataWrapper.header.energy_unit;
        timeUnit = eventDataWrapper.header.time_unit;
        // The clock stays on one line, however long its unit's readings.
        VirtueCore.Shared.ClockFit.Fit(timeText, timeUnit, Mathf.Max(9999f, EventHeaderMath.LongestTime(eventDataWrapper)));
        showTime = eventDataWrapper.header.show_time;
        nsPerTimeUnit = EventHeaderMath.NsPerTimeUnit(eventDataWrapper.header);
        color_bar = eventDataWrapper.header.color_bar.ToLowerInvariant();
        scale = eventDataWrapper.header.scale;
        string unit = eventDataWrapper.header.length_unit;
        units = EventHeaderMath.LengthUnitToScale(unit);
        // A model file that gives no unit or scale takes this file's (ModelScale).
        VirtueCore.Models.ModelScale.FromEvents(scale * units, eventDataWrapper.header.length_unit, eventDataWrapper.header.units_given);
        totScale = scale * units;
        trackerGeometry = eventDataWrapper.header.tracker_settings.tracker_boundary;
        trackSegmentLength = EventHeaderMath.SegmentTime(eventDataWrapper.header);
        bFieldDirection = EventHeaderMath.NormalizeBField(eventDataWrapper.header.tracker_settings.B_field_direction);
        eScale = EventHeaderMath.EnergyUnitToScale(energy_unit.ToLowerInvariant());

        // A tour manages its own model (tour header.model_file) and timing
        // (per-scene event_settings.time_before/speed) -- both take
        // precedence over anything set here, so skip entirely while inTour.
        // chaseCompanion is also false when this event file was itself
        // auto-loaded via a model file's header.event_file -- we don't chase
        // this event's own header.model_file back, so the model the user
        // actually selected always wins and the two headers can't loop.
        if (!inTour && chaseCompanion)
        {
            if (!string.IsNullOrEmpty(eventDataWrapper.header.model_file) && componentMaker != null)
            {
                componentMaker.LoadModelFile(eventDataWrapper.header.model_file);
            }
            // A scene is one file: its still objects (and its includes') are
            // the model side of the same file.
            else if (componentMaker != null && filename.EndsWith(".vscene.json", StringComparison.OrdinalIgnoreCase))
            {
                componentMaker.LoadModelFile(filename);
            }
        }

        // Timing applies to every event file loaded outside a tour, including
        // one auto-loaded via a model's header.event_file -- only the
        // model_file chase above is gated by chaseCompanion.
        if (!inTour)
        {
            ApplyTimingSettings(eventDataWrapper.header.time_before,
                                eventDataWrapper.header.time_after,
                                eventDataWrapper.header.speed);
        }
    }

    // Takes the speed and times before/after from an event file's header.
    // Any the file doesn't set (negative) or sets out of range gets a default
    // for the file's scale, rather than keeping the previous file's.
    private void ApplyTimingSettings(float timeBefore, float timeAfter, float newSpeed)
    {
        fileSpeed = newSpeed >= 0f && newSpeed <= EventHeaderMath.MaxSpeed ? newSpeed : 0.001f * 5f / totScale;
        fileBefore = timeBefore >= 0f && timeBefore <= EventHeaderMath.MaxTime ? timeBefore : 0.001f * 15f / totScale;
        fileAfter = timeAfter >= 0f && timeAfter <= EventHeaderMath.MaxTime ? timeAfter : 0.001f * 60f / totScale;
    }

    private void ResetTimingSettings()
    {
        ApplyTimingSettings(-1f, -1f, -1f);
    }

    // False while the loaded event file has nothing to show (no particles
    // and no hits, blocks, clusters, jets or tracks in any event) -- e.g. an
    // empty event file a model loads when it has no real events. The time
    // readout stays blank then, since there's no collision to count toward.
    private bool hasEventContent = false;

    private bool EventsHaveContent()
    {
        if (particles != null && particles.Any) return true;
        if (hitObjects == null) return false;

        for (int i = 0; i < hitObjects.Length; i++)
        {
            if (hitObjects[i].Length > 0 || blockObjects[i].Length > 0 ||
                clusterObjects[i].Length > 0 || jetObjects[i].Length > 0 ||
                trackObjects[i].Count > 0)
                return true;
        }
        return false;
    }

    private void InitializeEventArrays(int numEvents)
    {
        minTexts = new float?[numEvents];
        maxTexts = new float?[numEvents];
        infoTexts = new string[numEvents];
        eventLoops = new bool[numEvents];
        eventPlayback = new Event_Data[numEvents];
        hitObjects = new GameObject[numEvents][];
        blockObjects = new GameObject[numEvents][];
        clusterObjects = new GameObject[numEvents][];
        jetObjects = new GameObject[numEvents][];
        trackObjects = new List<GameObject>[numEvents];
        hitTime = new float[numEvents][];
        blockTime = new float[numEvents][];
        clusterTime = new float[numEvents][];
        jetTime = new float[numEvents][];
        trackTime = new List<float>[numEvents];

        // Pre-filled with empty (non-null) placeholders rather than left
        // null, so that if the per-event loading loop bails out early on a
        // malformed event, every later index is still safe for Update()
        // and event navigation to iterate over instead of null-refing.
        for (int i = 0; i < numEvents; i++)
        {
            EmptyEventArrays(i);
            infoTexts[i] = "";
        }
        adoptedEvents = 0;


        particles.Reset(numEvents, units, scale, nsPerTimeUnit, eScale, headerBField, bFieldDirection);
    }

    private void EmptyEventArrays(int i)
    {
        hitObjects[i] = Array.Empty<GameObject>();
        blockObjects[i] = Array.Empty<GameObject>();
        clusterObjects[i] = Array.Empty<GameObject>();
        jetObjects[i] = Array.Empty<GameObject>();
        trackObjects[i] = new List<GameObject>();
        hitTime[i] = Array.Empty<float>();
        blockTime[i] = Array.Empty<float>();
        clusterTime[i] = Array.Empty<float>();
        jetTime[i] = Array.Empty<float>();
        trackTime[i] = new List<float>();
    }

    private void ParseEnergyScale(Event_Data eventData, int index)
    {
        // JsonUtility leaves this null (not a default-constructed instance)
        // when an event's JSON simply omits the "event_data" key.
        eventData ??= new Event_Data();

        if (eventData.energy_scale != null && eventData.energy_scale.Length == 2)
        {
            minTexts[index] = eventData.energy_scale[0];
            maxTexts[index] = eventData.energy_scale[1];
        }
        else
        {
            minTexts[index] = null;
            maxTexts[index] = null;
        }

        infoTexts[index] = eventData.info_text;
        eventLoops[index] = eventData.loop;
        eventPlayback[index] = eventData;
    }

    // Update is called once per frame
    void Update()
    {
        // The selected event's still objects (model parts) shown.
        VirtueCore.Models.EventModel.Select(iEvt);
        if (loadingEvent == false)
        {


            if (colorOn)
            {
                if (maxTexts[iEvt] != null || minTexts[iEvt] != null)
                {
                    MaxText.text = maxLabels.Get(maxTexts, iEvt, energy_unit);
                    MinText.text = minLabels.Get(minTexts, iEvt, energy_unit);
                }
                else
                {
                    MaxText.text = "";
                    MinText.text = "";
                }
            }
            else
            {
                MaxText.text = "";
                MinText.text = "";
            }

            // A tour scene sets its own speed and time before (AnimateEvent);
            // otherwise the event's own playback, else the file's.
            Event_Data own = OwnPlayback;
            if (!inTour)
            {
                float evtSpeed = own != null ? EventHeaderMath.Own(own.speed, fileSpeed, EventHeaderMath.MaxSpeed) : fileSpeed;
                speed = Mathf.Min(evtSpeed * speedScale, EventHeaderMath.MaxSpeed);
                timeBeforeCollision = own != null ? EventHeaderMath.Own(own.time_before, fileBefore, EventHeaderMath.MaxTime) : fileBefore;
            }
            float evtAfter = own != null ? EventHeaderMath.Own(own.time_after, fileAfter, EventHeaderMath.MaxTime) : fileAfter;
            timeAfterCollision = inTour && !float.IsNaN(tourAfter) ? tourAfter : evtAfter;

            // The speed changed (the slider moved): the clock carries on
            // from where it is at the new speed.
            if (speed != clockSpeed)
            {
                clockBase = EventClock();
                clockStart = VirtueCore.Events.EventClock.PlayTime;
                clockSpeed = speed;
            }

            if (looping)
            {
                loopEvents.text = "Stop Event Loop";
            }
            else
            {
                loopEvents.text = "Start Event Loop";
            }

            if (activeCoroutines == 0)
            {
                if (animating)
                {
                    float elapsedTime = EventClock();

                    timeText.text = hasEventContent && ShowsTime ? EventHeaderMath.FormatTime(LoopClock(elapsedTime) - timeBeforeCollision, timeUnit) : "";

                    if (looping)
                    {

                        if ((activeCoroutines == 0) && (elapsedTime > timeBeforeCollision + timeAfterCollision) &&
                            VirtueCore.Events.EventClock.PlayTime - start_time >= EventHeaderMath.MinLoopSeconds)
                        {
                            // Round to the same event (a one-event file): start
                            // it again in place, without the clear that takes
                            // frames and blanks the screen (RestartEventInPlace).
                            int nextEvt = (iEvt + 1) % hitObjects.Length;
                            if (nextEvt == iEvt) RestartEventInPlace(iEvt);
                            else StartCoroutine(ClearHitsCoroutine(iEvt));
                            RestartClock();
                            elapsedTime = EventClock();
                            iEvt = nextEvt;
                        }
                    }
                    else if (EventRepeats && elapsedTime > timeBeforeCollision + timeAfterCollision &&
                             VirtueCore.Events.EventClock.PlayTime - start_time >= EventHeaderMath.MinLoopSeconds)
                    {
                        // An event that loops (its file's "loop"): the same event again, in place.
                        RestartEventInPlace(iEvt);
                        RestartClock();
                        elapsedTime = EventClock();
                    }

                    if (activeCoroutines == 0)
                    {
                        SyncPlayback(iEvt);
                        playback.Advance(iEvt, LoopClock(elapsedTime) - timeBeforeCollision);

                        particles.Animate(iEvt, LoopClock(elapsedTime) - timeBeforeCollision);
                    }
                }
            }
        }
        if (!inTour && infoTexts != null)
        {
            ShowInfo(infoTexts[iEvt]);
        }
        else if(infoTexts != null)
        {
            timeText.text = "";
            EventInfo.text = "";
            Experiment.text = "";
            MaxText.text = "";
            MinText.text = "";
        }
    }

    public void NextEvent()
    {
        if (activeCoroutines == 0 && loadingEvent == false)
        {
            looping = false;
            StartCoroutine(ClearHitsCoroutine(iEvt));


            iEvt++;
            if (iEvt == hitObjects.Length)
            {
                iEvt = 0;
            }

            if (animating == false)
            {
                LoadHits();
            }
            else
            {
                RestartClock();
            }
        }
    }

    public void PreviousEvent()
    {
        if (activeCoroutines == 0 && loadingEvent == false)
        {
            looping = false;
            StartCoroutine(ClearHitsCoroutine(iEvt));

            iEvt--;
            if (iEvt == -1)
            {
                iEvt = hitObjects.Length - 1;
            }

            if (animating == false)
            {
                LoadHits();
            }
            else
            {
                RestartClock();
            }
        }
    }

    public void LoopAnimation()
    {
        if (activeCoroutines == 0 && loadingEvent == false)
        {
            RestartClock();
            if (looping == true)
            {
                StartCoroutine(ClearHitsCoroutine(iEvt));
                looping = false;
            }
            else
            {
                StartCoroutine(ClearHitsCoroutine(iEvt));
                looping = true;
                animating = true;
            }
        }
    }

    public void AnimateHits()
    {
        if (activeCoroutines == 0 && loadingEvent == false)
        {
            StartCoroutine(ClearHitsCoroutine(iEvt));
            looping = false;
            animating = true;
            RestartClock();
        }
    }

    public void LoadHits()
    {
        timeText.text = ShowsTime ? EventHeaderMath.FormatTime(0, timeUnit) : "";
        animating = false;
        looping = false;

        SyncPlayback(iEvt);
        playback.ShowAll(iEvt);
        particles.HideAll();

    }

    public void StartClearHits()
    {
        if (activeCoroutines == 0 && loadingEvent == false)
        {
            RestartClock();
            animating = false;
            looping = false;

            StartCoroutine(ClearHitsCoroutine(iEvt));

            particles.HideAll();
            timeText.text = "";
        }
    }

    public void EnterField()
    {
        if (activeCoroutines == 0 && loadingEvent == false)
        {
            RestartClock();

            StartCoroutine(ClearHitsCoroutine(iEvt));

            particles.HideAll();

        }
    }

    void LoadFilesIntoDropdown()
    {
        // Every scene file in the tree (TreeFiles; which ones have events is
        // only known on opening them: FileMenu).
        List<string> files = TreeFiles.List(SceneFiles.IsScenePath);

        if (files.Count == 0)
        {
            errorText.text = "No scene files found.";
            return;
        }

        fileDropdown.ClearOptions();
        fileNames.Clear();
        displayNames.Clear();
        hiddenFileNames.Clear();

        // Labelled with their name only and ordered by subfolder ("CERN/ATLAS
        // Events") like the desktop editions list them. fileNames keep the
        // bare Resources names, which everything else looks files up by.
        List<(string name, string key)> listed = new List<(string, string)>();
        foreach (string fileName in files)
        {
            if (TreeFiles.IsHidden(fileName))
            {
                hiddenFileNames.Add(fileName);
                continue;
            }

            listed.Add((fileName, TreeFiles.Key(fileName)));
        }
        listed.Sort((a, b) => ResourceFolders.CompareDisplayNames(a.key, b.key));

        browserPaths.Clear();
        foreach (var (name, key) in listed)
        {
            fileNames.Add(name);
            displayNames.Add(TreeFiles.Label(name));
            browserPaths.Add(key);
        }

        // Then the files the user added (by path, so they can't be taken
        // for built-in ones), marked if a built-in file has the same label.
        foreach (string path in AddedFiles.List("Events", ".json"))
        {
            string label = TreeFiles.Bare(path);
            fileNames.Add(path);
            displayNames.Add(displayNames.Contains(label) ? label + " (user)" : label);
            browserPaths.Add(label);
        }

        fileDropdown.AddOptions(displayNames);
    }

    public void OnFileSelected(int index)
    {
        if (index < 0 || index >= fileNames.Count)
            return;

        filename = fileNames[index];

    }

    // Picking the event file that's already selected reloads it (LoadFile
    // on its own skips a file that's already loaded).
    private void ReloadSelected(int index)
    {
        OnFileSelected(index);
        lastFilename = null;
        LoadFile();
    }

    void DestroyGameObjects(IEnumerable<GameObject> objects)
    {
        if (objects == null) return;
        foreach (GameObject obj in objects)
            if (obj != null) Destroy(obj);
    }
    // Bumped whenever the current event's objects are destroyed (a new
    // load, or leaving a tour). A ClearHitsCoroutine still working through
    // the old objects in batches then stops at its next batch -- instead of
    // hitting a destroyed object, dying, and leaving activeCoroutines stuck
    // above zero, which kept every later event from ever animating.
    private int eventGeneration = 0;

    private IEnumerator ClearHitsCoroutine(int ievt)
    {
        activeCoroutines++;
        int generation = eventGeneration;

        particles.HideAll();

        // Every object of the event, hidden a batch a frame.
        SyncPlayback(ievt);
        playback.Restart(ievt);
        int next = 0;
        bool cleared = playback.Count(ievt) == 0;
        while (!cleared)
        {
            cleared = playback.HideSome(ievt, ref next, 2000);
            yield return null;
            if (generation != eventGeneration) { activeCoroutines--; yield break; }
        }

        // When done, set clearing to false to allow moving to the next event

        clearingiEvt = ievt;
        activeCoroutines--;
    }

    // The loop going round to the same event: its objects hidden and its
    // clock started again within this frame, so the frame shows the event at
    // its start rather than nothing. Particles are placed afresh from the
    // clock each frame, so they need no hiding.
    private void RestartEventInPlace(int ievt)
    {
        SyncPlayback(ievt);
        playback.Restart(ievt);
        int next = 0;
        playback.HideSome(ievt, ref next, playback.Count(ievt));
    }
}
