using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using VirtueCore.Events;
using VirtueCore.Shared;
using VirtueCore.Tours;

namespace VirtueCore.SceneLoading
{
    // The scene's animated objects (each edition's EventLoader): the event
    // list, loading an event file and playing its events, the event menu's
    // buttons and speed row, saved settings and tours' events. What only an
    // edition has (a phone's file tree, added files and menu grid) is reached
    // through the hooks below.
    //
    // The scenes keep the edition's EventLoader script, so the serialized
    // fields here keep their names and types.
    public abstract class EventLoaderBase : MonoBehaviour
    {
        public bool autoAnimate = true;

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

        private EventParticles particles = new EventParticles();

        // Shows and hides the current event's objects as its clock runs: only
        // those whose time has just come, not every object every frame (see
        // VirtueCore.Events.EventPlayback).
        private readonly VirtueCore.Events.EventPlayback playback = new VirtueCore.Events.EventPlayback();
        private static readonly int EventNowId = Shader.PropertyToID("_VirtueEventNow");

        private void SyncPlayback(int i)
        {
            if (hitObjects != null && i >= 0 && i < hitObjects.Length)
                playback.Sync(i, hitObjects[i], hitTime[i], blockObjects[i], blockTime[i],
                              clusterObjects[i], clusterTime[i], jetObjects[i], jetTime[i],
                              trackObjects[i], trackTime[i]);
        }

        // While looping, an event's clock stops at its end (time after) and
        // holds there until the loop moves on (EventHeaderMath.MinLoopSeconds).
        // With Loop: Off, or in a tour scene that doesn't loop, it stops at
        // the last change of the event's objects (EventSpan), or at its end if
        // that comes first, so the event holds its last frame instead of
        // running on past it. (Not the platformer's quiet file: its token
        // fireworks play out and go, as they always have.)
        private float LoopClock(float t)
        {
            if (looping || EventRepeats) return Mathf.Min(t, timeBeforeCollision + timeAfterCollision);
            if (inTour ? tourLoop : loopMode != LoopMode.Off || Quiet) return t;
            double last = lastChange != null && iEvt >= 0 && iEvt < lastChange.Length ? lastChange[iEvt] : double.PositiveInfinity;
            double stop = timeBeforeCollision + System.Math.Max(System.Math.Min((double)timeAfterCollision, last), -timeBeforeCollision);
            return double.IsInfinity(stop) || double.IsNaN(stop) ? t : Mathf.Min(t, (float)stop);
        }

        // Each event's last change (EventSpan.LastChange), in its time unit.
        private double[] lastChange;

        // ---- Looping ----
        // The event menu's Loop button cycles three modes, its label naming
        // the current one: Off (an event plays once and holds its last
        // frame: LoopClock), One (it repeats in
        // place) and All (at its end the next starts, the last
        // going round to the first). It starts at One, in every edition (a
        // scene repeats until the user moves on); Replay, Next, Previous
        // and Clear leave the mode as it is (after Clear nothing plays, so
        // nothing loops, until Replay). Files have no "loop": in a tour
        // a scene's own "loop" repeats its event (the button is hidden).
        public enum LoopMode { Off, ThisEvent, AllEvents }
        private LoopMode loopMode = LoopMode.ThisEvent;
        private bool tourLoop;
        public LoopMode Loop => loopMode;

        // The event loop going round the file's events (All Events).
        private bool looping => !inTour && loopMode == LoopMode.AllEvents;

        // A tour scene's "time_after", if given, replaces the file's.
        private float tourAfter = float.NaN;
        // The shown event replays in place at its end (This Event; a tour
        // scene's "loop").
        private bool EventRepeats => animating && (inTour ? tourLoop : loopMode == LoopMode.ThisEvent);
        // The energy scale labels, formatted once per event (Update reads them
        // every frame).
        private readonly VirtueCore.Shared.EnergyLabels maxLabels = new VirtueCore.Shared.EnergyLabels();
        private readonly VirtueCore.Shared.EnergyLabels minLabels = new VirtueCore.Shared.EnergyLabels();

        private float[][] hitTime;
        private float[][] clusterTime;
        private float[][] jetTime;
        private float[][] blockTime;
        private string[] infoTexts;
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

        // (also read by DevProbe, by name.) Not serialized: the scenes still
        // hold an old name ("BNL/ePIC Events.json") that would override this
        // and, after the renames, match no file.
        [NonSerialized] public string filename = StartupFile;
        private const string StartupFile = "Particle Physics/BNL/EIC/EIC Tour (Detailed).virtue.json";
        protected string lastFilename = null;
        private bool reloadModelToo, reloadingModel;
        private string targetVersion = VirtueCore.Shared.FileFormat.Version;
        // Only format FileFormat.Version is read: no older versions.
        private List<string> compatibleVersions = new List<string>();
        private float trackSegmentLength = 0.05f;
        public float speed = 5f; //speed of light is [speed] m/s

        // The event file's own speed and times before and after the collision
        // (its header, or defaults for any it leaves out). Outside a tour the
        // events play at fileSpeed times the event menu's speed slider.
        private float fileSpeed = 5f;
        private float fileBefore = 10f;
        private float fileAfter = 50f;
        // (as the header gives them, negative or out of range: not given)
        private float headerSpeed = -1f;
        private string headerTimeUnit = "ns", headerEnergyUnit = "GeV", headerLengthUnit = "mm";
        private float longestTime = 0f;
        private float speedScale = 1f;
        protected Slider speedSlider;
        private UnityEngine.UI.Text speedCaption;

        // The event clock, in the file's time unit: clockBase at clockStart, then
        // running at clockSpeed. Moving the speed slider during an event carries
        // on from where the clock is instead of jumping.
        private const float LightSpeed = 0.299792f;  // m per ns
        private float clockBase;
        private float clockStart;
        private float clockSpeed;

        // ---- Pause ----
        // The event menu's old load-event button ("Load Hits" in the scenes)
        // is a Pause / Resume toggle: Pause stops the event clock
        // (EventClock.Paused), every object staying as it is; Resume carries
        // on from the same time. Its label names what a press does. Any new
        // start of the clock (another event, the event again) plays.
        private Text pauseLabel;

        private void PauseButton()
        {
            Transform menu = fileDropdown != null ? fileDropdown.transform.parent : null;
            Transform t = menu != null ? (menu.Find("Load Hits") ?? menu.Find("Load Event")) : null;
            Button b = t != null ? t.GetComponent<Button>() : null;
            if (b == null) return;
            for (int i = 0; i < b.onClick.GetPersistentEventCount(); i++)
                b.onClick.SetPersistentListenerState(i, UnityEngine.Events.UnityEventCallState.Off);
            b.onClick.AddListener(TogglePause);
            pauseLabel = b.GetComponentInChildren<Text>(true);
            ShowPause();

            // (Animate Event is Replay: the event again from its start. It
            // takes the load button's place, above Clear, and Pause takes its.)
            Transform animate = menu.Find("Animate Hits") ?? menu.Find("Animate Event");
            Text replay = animate != null ? animate.GetComponentInChildren<Text>(true) : null;
            if (replay != null) replay.text = "Replay";
            if (animate is RectTransform ar && t is RectTransform pr)
            {
                Vector2 at = ar.anchoredPosition;
                ar.anchoredPosition = pr.anchoredPosition;
                pr.anchoredPosition = at;
            }
            SameButtonText(menu);
            ShowLoop();
        }

        // Every button label in the event menu sized as Clear's: a label that
        // fits is the same size as the rest; only one too long shrinks (best
        // fit, down to Clear's smallest). The scenes' labels were sized for
        // their old texts (the Loop button's longer one).
        private static void SameButtonText(Transform menu)
        {
            Transform clear = menu.Find("Clear Hits") ?? menu.Find("Clear Event");
            Text model = clear != null ? clear.GetComponentInChildren<Text>(true) : null;
            if (model == null) return;
            int size = model.resizeTextForBestFit ? Math.Max(model.fontSize, model.resizeTextMaxSize) : model.fontSize;
            int min = model.resizeTextForBestFit ? Math.Min(model.resizeTextMinSize, size) : Math.Max(1, size / 2);
            foreach (Button b in menu.GetComponentsInChildren<Button>(true))
            {
                if (b.transform.parent != menu) continue;
                foreach (Text label in b.GetComponentsInChildren<Text>(true))
                {
                    label.fontSize = size;
                    label.resizeTextForBestFit = true;
                    label.resizeTextMaxSize = size;
                    label.resizeTextMinSize = min;
                }
            }
        }

        public void TogglePause()
        {
            if (loadingEvent) return;
            VirtueCore.Events.EventClock.Paused = !VirtueCore.Events.EventClock.Paused;
            ShowPause();
        }

        private void Unpause()
        {
            VirtueCore.Events.EventClock.Paused = false;
            ShowPause();
        }

        private void ShowPause()
        {
            if (pauseLabel != null) pauseLabel.text = VirtueCore.Events.EventClock.Paused ? "Resume" : "Pause";
        }

        private void RestartClock()
        {
            Unpause();
            start_time = VirtueCore.Events.EventClock.PlayTime;
            clockStart = start_time;
            clockBase = 0f;
            clockSpeed = speed;
            clockRestarted = true;
        }

        // The clock was started since Update last looked at its speed.
        private bool clockRestarted;

        // How event i is set to play, worked out as Update does once it plays
        // (its own speed and time before, else the file's; the speed slider):
        // the event time it starts at and event time per second. A tour scene
        // sets its own afterwards; rate 0 inside a tour, as it isn't known yet.
        private void PlannedPlayback(int i, out float startAt, out float rate)
        {
            Event_Data own = eventPlayback != null && i >= 0 && i < eventPlayback.Length ? eventPlayback[i] : null;
            float evtSpeed = own != null ? EventHeaderMath.Own(own.speed, FileSpeedOf(i), EventHeaderMath.MaxSpeed) : FileSpeedOf(i);
            float s = Mathf.Min(evtSpeed * speedScale, EventHeaderMath.MaxSpeed);
            float before = own != null ? EventHeaderMath.Own(own.time_before, FileBeforeOf(i), EventHeaderMath.MaxTime) : FileBeforeOf(i);
            OverridePlayback(ref s, ref before);
            startAt = -before;
            rate = inTour ? 0f : s / LightSpeed;
        }

        private float EventClock() => sceneClocked ? sceneSeconds * clockSpeed / LightSpeed
                                                   : clockBase + (VirtueCore.Events.EventClock.PlayTime - clockStart) * clockSpeed / LightSpeed;

        // A tour transition's collision runs on the transition's clock
        // (seconds since it began, set each frame by the tour; backward when
        // Back plays the transition in reverse) rather than on real time. An
        // event that loops wraps round its span on it.
        private bool sceneClocked;
        private float sceneSeconds;

        public void SetSceneClock(float seconds)
        {
            sceneClocked = true;
            sceneSeconds = seconds;
        }

        public void ReleaseSceneClock() => sceneClocked = false;
        protected List<string> fileNames = new List<string>();
        protected List<string> displayNames = new List<string>();
        // Event files whose header has "hidden": true -- kept out of the
        // dropdown (fileNames/displayNames) but still loadable by reference.
        protected List<string> hiddenFileNames = new List<string>();
        public TMP_Dropdown fileDropdown;

        private bool animating = false;

        private float start_time = 0f;

        public UnityEngine.UI.Text loopEvents;

        private float timeBeforeCollision = 10f;  // Time to animate before collision in ns
        private float timeAfterCollision = 50f;  // Time to animate after collision in ns

        public int activeCoroutines = 0;

        private bool colorOn = true;

        public bool loadingEvent = false;
        public bool loadingTour = false;
        public bool inTour = false;

        // Tracks the currently-running event-loading coroutine, so a new load
        // request can abort it via CancelAndClearCurrentLoad instead of being
        // silently ignored.
        protected Coroutine activeLoadCoroutine;

        // Found at runtime the same way TourMaker finds both of these, since
        // the event loader and ComponentMaker are otherwise independent scripts.
        private ComponentMakerBase componentMaker;

        // ---- Edition hooks ----

        // Where the built-in scene files are, and a list name's full path.
        protected virtual string EventsFolder => UnityEngine.Application.streamingAssetsPath;
        protected virtual string FullPath(string name) => FileListing.FullPath(EventsFolder, name);

        // More settings for the file browser (an edition's Add File, say).
        protected virtual void ConfigureBrowser(VirtueCore.Shared.FileBrowser.Source source) { }

        // Whether files added while running (by full path) can be missing from
        // the list until it's read again: LoadEventFile reads it once more.
        protected virtual bool ListsAddedFiles => false;

        // Whether the file loaded is remembered for the next launch (false
        // for one that may not be there next time).
        protected virtual bool RemembersLoadedFile => true;

        // Shows an event's information line (an edition may also fit the
        // field to it).
        protected virtual void ShowInfo(string info) => EventInfo.text = info;

        // Outside a tour, after the speed and time before are worked out each
        // frame: an edition's tool may put its own in (Desktop's DEV video).
        protected virtual void OverridePlayback(ref float playSpeed, ref float timeBefore) { }

        // The event menu's controls by name in the edition's scene (VR's
        // scene names them otherwise).
        protected virtual string MenuTitleName => "Menu Text";
        protected virtual string SpeedRowLeftName => "Clear Hits";
        protected virtual string SpeedRowRightName => "Loop Animation";
        protected virtual string PreviousEventName => "Previous Event";
        protected virtual string NextEventName => "Next Event";

        // The speed row's height in the event menu, and fitting the menu
        // around it (see BuildSpeedRow).
        protected virtual float SpeedRowY(float row) => ((RectTransform)fileDropdown.transform).anchoredPosition.y + row;

        protected virtual void FitMenuToSpeedRow(RectTransform menu, RectTransform title, RectTransform leftRect,
                                                 RectTransform rightRect, float speedY, float row)
        {
            // Two columns wide, with the margin the left column has; one row
            // taller, the title above the speed row.
            float margin = leftRect.anchoredPosition.x - leftRect.sizeDelta.x / 2f;
            float width = rightRect.anchoredPosition.x + rightRect.sizeDelta.x / 2f + margin;
            menu.sizeDelta = new Vector2(width, menu.sizeDelta.y + row);
            if (title != null)
                title.anchoredPosition = new Vector2(width / 2f, speedY + row);
        }

        // The file list is built here rather than in Start, because Awake runs
        // for every script before any Start: ComponentMaker's Start can load
        // the default static objects, whose header.event_file then asks for an
        // event file by name. If that came before this list existed, the file
        // wasn't found, the event was emptied (clearing filename), and Start
        // below fell back to the first listed file instead of the default.
        protected virtual void Awake()
        {
            LoadFilesIntoDropdown();
            BuildSpeedRow();
            ArrowEventButtons();
        }

        // Clicking the event file dropdown opens a file browser window
        // (VirtueCore.Shared.FileBrowser) instead of the dropdown's list. The File
        // menu (FileMenu) lists it with the static objects and tours.
        public VirtueCore.Shared.FileBrowser.Source BrowserSource { get; private set; }

        protected virtual void AttachFileBrowser()
        {
            Transform menu = fileDropdown != null ? fileDropdown.transform.parent : null;
            if (menu == null) return;
            var source = new VirtueCore.Shared.FileBrowser.Source
            {
                dropdown = fileDropdown,
                title = "Event Files",
                // The data folder's files are listed by full path.
                isUser = i => i >= 0 && i < fileNames.Count && Path.IsPathRooted(fileNames[i]),
                reselected = ReloadSelected,
                style = menu.Find("Load Hits")?.GetComponent<Button>(),
                panel = menu.Find("Panel")?.GetComponent<Graphic>(),
                titleColour = menu.Find("Menu Text")?.GetComponent<Graphic>(),
            };
            ConfigureBrowser(source);
            VirtueCore.Shared.FileBrowser.Attach(BrowserSource = source);
        }

        // A list entry's full path (FileMenu).
        public string FullPathOf(int i) => i >= 0 && i < fileNames.Count ? FullPath(fileNames[i]) : null;

        // Previous and Next with the tour arrows' solid triangles beside their
        // words (VirtueCore.Shared.TourArrowButtons), in place of thin arrows.
        private static Sprite arrowSprite;

        protected void ArrowEventButtons()
        {
            Transform menu = fileDropdown != null ? fileDropdown.transform.parent : null;
            if (menu == null) return;
            if (arrowSprite == null) arrowSprite = VirtueCore.Shared.TourArrowButtons.MakeIcon(false);
            VirtueCore.Shared.TourArrowButtons.LabelWithArrow(menu.Find(PreviousEventName) as RectTransform, "Previous", true, arrowSprite);
            VirtueCore.Shared.TourArrowButtons.LabelWithArrow(menu.Find(NextEventName) as RectTransform, "Next", false, arrowSprite);
        }

        // ---- Event speed ----
        // The scene's event menu has three columns: two of buttons and one of
        // text fields (time after, time before, speed). The fields are hidden --
        // the times come from the event file -- and the menu narrows to the two
        // button columns, with a speed row (caption and slider, see
        // VirtueCore.Shared.EventSpeedRow) added above the event file dropdown
        // (SpeedRowY, FitMenuToSpeedRow). Done in Awake, before PauseMenu.Start
        // records the menus' places.
        protected void BuildSpeedRow()
        {
            var menu = fileDropdown != null ? fileDropdown.transform.parent as RectTransform : null;
            if (menu == null) return;
            Button left = menu.Find(SpeedRowLeftName)?.GetComponent<Button>();
            Button right = menu.Find(SpeedRowRightName)?.GetComponent<Button>();
            var title = menu.Find(MenuTitleName) as RectTransform;
            ComponentMakerBase models = FindAnyObjectByType<ComponentMakerBase>(FindObjectsInactive.Include);
            Slider template = models != null ? models.explodeSlider : null;
            if (left == null || right == null || template == null) return;

            foreach (string field in new[] { "Time Before", "Time After", "Animation Speed" })
                menu.Find(field)?.gameObject.SetActive(false);

            var leftRect = (RectTransform)left.transform;
            var rightRect = (RectTransform)right.transform;
            float row = leftRect.sizeDelta.y;
            float speedY = SpeedRowY(row);
            speedSlider = VirtueCore.Shared.EventSpeedRow.Build(left, template, title != null ? title.GetComponent<Graphic>() : null,
                new Vector2(leftRect.anchoredPosition.x, speedY), new Vector2(rightRect.anchoredPosition.x, speedY), out speedCaption);
            if (speedSlider == null) return;

            FitMenuToSpeedRow(menu, title, leftRect, rightRect, speedY, row);

            speedScale = Mathf.Clamp(SavedSettings.GetFloat(SpeedScaleKey, 1f), 0f, VirtueCore.Shared.EventSpeedRow.Max);
            ShowSpeedScale();
            speedSlider.onValueChanged.AddListener(SetSpeedScale);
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

        // The Experiment line under the scene title is always empty: the event
        // information moves up into its place, right under the title, and the
        // line is hidden (it takes no room).
        private void CloseInfoGap()
        {
            if (EventInfo == null || Experiment == null) return;
            RectTransform info = EventInfo.rectTransform, line = Experiment.rectTransform;
            if (info.parent == null) return;
            var corners = new Vector3[4];
            line.GetWorldCorners(corners);
            float lineTop = ((RectTransform)info.parent).InverseTransformPoint(corners[1]).y;
            info.GetWorldCorners(corners);
            float infoTop = ((RectTransform)info.parent).InverseTransformPoint(corners[1]).y;
            if (lineTop > infoTop) info.anchoredPosition += new Vector2(0f, lineTop - infoTop);
            Experiment.gameObject.SetActive(false);
        }

        protected virtual void Start()
        {
            CloseInfoGap();
            componentMaker = FindAnyObjectByType<ComponentMakerBase>();
            DropdownReselect.Attach(fileDropdown, ReloadSelected);
            AttachFileBrowser();
            PauseButton();
            ShowLoop();
            SavedSettings.Register(this, SaveSettings);

            if (RestoreSavedEvent())
                return;

            // (the list holds every scene file, static objects too: no other
            // file is opened in the default's place)
            int initialIndex = FileSelection.FindIndex(fileNames, filename);
            if (initialIndex != -1)
            {
                filename = fileNames[initialIndex];
            }
            else
            {
                // No listed event files (none at all, or all hidden): start
                // empty; files listed but not the startup one: a broken build.
                if (fileNames != null && fileNames.Count > 0)
                    Debug.LogError("Startup file not found: " + filename + " (" + fileNames.Count + " files listed)");
                ShowEmptyEvent();
                FileSelection.ShowSelection(fileDropdown, -1);
                return;
            }

            // Shown without notifying the dropdown, which would start a load of
            // its own alongside this one. Nothing is loaded again if the static
            // objects have already started this file as their companion.
            FileSelection.ShowSelection(fileDropdown, FileSelection.FindExact(fileNames, filename));
            LoadFile(chaseCompanion: true);
        }

        // ---- Saved settings ----
        // The event file last loaded (or none), the speed slider and the event
        // being shown are remembered between launches; the event always starts
        // out looping. The saved file's own header.model_file isn't chased on
        // startup: ComponentMaker restores the static objects loaded last time.
        private const string EventFileKey = "event.file";
        private const string SpeedScaleKey = "event.speedScale";
        private const string IndexKey = "event.index";

        // Set from startup until the saved event is back.
        private bool restoringSettings = false;

        private void SaveSettings()
        {
            // (the slider whatever is loading: a tour doesn't change it)
            SavedSettings.SetFloat(SpeedScaleKey, speedScale);
            if (restoringSettings || loadingEvent || inTour || !RemembersLoadedFile) return;

            SavedSettings.SetString(EventFileKey, lastFilename ?? "");
            SavedSettings.SetInt(IndexKey, iEvt);
        }

        // Loads the event file saved last time, if there is one and it still
        // exists. Returns false to fall back to the default event file.
        private bool RestoreSavedEvent()
        {
            if (!SavedSettings.TryGetString(EventFileKey, out string saved))
                return false;

            // None saved (a tour or a cleared load left it so): a world's
            // events are in the world itself, so the static objects' world
            // restored with it (ComponentMaker's "model.file") gives its own,
            // if it has any.
            if (string.IsNullOrEmpty(saved) && SavedSettings.TryGetString("model.file", out string world) &&
                !string.IsNullOrEmpty(world) && VirtueCore.Shared.SceneFiles.IsScenePath(world))
            {
                string w = ResolveFileReference(world);
                if (FileSelection.FindExact(fileNames, w) >= 0 || FileSelection.FindExact(hiddenFileNames, w) >= 0) saved = world;
            }

            if (string.IsNullOrEmpty(saved))
            {
                ShowEmptyEvent();
                FileSelection.ShowSelection(fileDropdown, -1);
                return true;
            }

            string resolved = ResolveFileReference(saved);
            if (FileSelection.FindExact(fileNames, resolved) < 0 && FileSelection.FindExact(hiddenFileNames, resolved) < 0)
                return false;

            filename = resolved;
            lastFilename = resolved;
            ShowCurrentSelection();
            // Replaces a load the static objects may have started as their companion.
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
            SetHUD(inTour);

            OpenScenes();
            if (autoAnimate) AnimateHits();
        }

        // ---- Returning from a tour ----
        // A tour loads its own event file and drives playback directly, so the
        // event file the user had is saved when the tour starts and put back when
        // it ends, instead of reloading the scene. (The speed slider isn't
        // touched by a tour, whose scenes set their own speeds.)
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
            VirtueCore.Events.NameTagLabel.InTour = false;
            ApplyStop(null);
            VirtueCore.Models.EventModel.SetNoEvent(false);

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
            // replaced its playback and hid its HUD.
            filename = state.loadedFile;
            lastFilename = null;
            ShowCurrentSelection();
            LoadFile(chaseCompanion: false);
        }

        // For the platformer: its event file loads quietly -- nothing plays until
        // asked (PlayEventOnce), the info line stays blank until then, and the
        // clock is never shown. Only while that file is the one loaded.
        private string quietFile;
        private bool quietShowing;
        // By file name, as PlayEventOnce: the loaded file may be listed by its
        // full path (the user's data folder) or a subfolder path (Platformer/...).
        private bool Quiet => quietFile != null && SameFileName(filename, quietFile);

        private static bool SameFileName(string a, string b) =>
            !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) &&
            string.Equals(Path.GetFileName(FileListing.Normalize(a)), Path.GetFileName(FileListing.Normalize(b)),
                          System.StringComparison.OrdinalIgnoreCase);

        public void LoadEventFileQuiet(string newFilename)
        {
            quietFile = newFilename;
            quietShowing = false;
            StopLoop();
            LoadEventFile(newFilename);
        }

        private string ShownInfo(int i) => Quiet && !quietShowing || infoTexts == null || i < 0 || i >= infoTexts.Length ? "" : infoTexts[i];

        // The shown event's HUD (its "hud_json": the events' defaults' and
        // its own; EventHud), or the scene's when the world has no event.
        // In a tour, hidden for a scene with "event": {"hud": false}, its items
        // with any of the listed tags for {"hud": [tags]}; for
        // the platformer's quiet file, none.
        private string headerHud;
        private VirtueCore.Tours.TourView tourView;
        private bool hudReady;

        public void SetTourView(VirtueCore.Tours.TourView view)
        {
            tourView = view;
        }

        // The scene a step is heading for (TourRunner sets it as Next or
        // Previous is pressed), -1 for none: its screen objects and text show
        // from the press, not from the camera's arrival, so pressing ahead a
        // few times shows each scene's at once (Sean 2027-01-01). Cleared
        // when that scene becomes the one playing, and with the file.
        public static int HudAhead = -1;
        private int HudScene => ScenesPlaying && HudAhead >= 0 ? HudAhead : iEvt;

        private void ShowHud()
        {
            if (!hudReady)
            {
                hudReady = true;
                if (EventInfo != null) VirtueCore.Shared.EventHud.Font = EventInfo.font;
                if (timeText != null) VirtueCore.Shared.EventHud.Avoid(timeText.rectTransform);
                // (the nav buttons: Settings, Scene, Model and Camera menus, Quit)
                // (each button by itself, found by its words: the editions name
                // the objects differently, and the container is wider than they are)
                var navWords = new HashSet<string> { "Settings Menu", "Main Menu", "Scene Menu", "Model Menu", "Camera Menu", "Quit" };
                foreach (UnityEngine.UI.Button navButton in FindObjectsByType<UnityEngine.UI.Button>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                {
                    string words = navButton.GetComponentInChildren<Text>(true)?.text;
                    if (words == null) words = navButton.GetComponentInChildren<TMPro.TMP_Text>(true)?.text;
                    if (words != null && navWords.Contains(words.Trim()) && navButton.transform is RectTransform nr)
                        VirtueCore.Shared.EventHud.Avoid(nr);
                }
            }
            string json = null;
            // (an old tour's scene shows a HUD only if it says so; a file's
            // scene unless it says not)
            bool hudOff = inTour ? tourView == null || !tourView.hud : tourView != null && !tourView.hud;
            if (!loadingEvent && !Quiet && !hudOff)
            {
                int shown = HudScene;
                Event_Data d = eventPlayback != null && shown >= 0 && shown < eventPlayback.Length ? eventPlayback[shown] : null;
                json = hasEventContent ? d?.hud_json : headerHud;
            }
            VirtueCore.Shared.EventHud.Show(json, tourView?.hide);
        }

        // For the platformer: plays event `index` of `file` once, if that file is
        // the one loaded (and isn't still loading). False otherwise.
        public bool PlayEventOnce(string file, int index)
        {
            // By file name: the loaded file may be listed by its full path (a
            // file in the user's data folder).
            if (loadingEvent || inTour || !SameFileName(filename, file))
                return false;
            if (hitObjects == null || index < 0 || index >= hitObjects.Length)
                return false;
            quietShowing = true;
            stepCleared = false;
            AnimateEvent(new EventSettings { index = index, time_before = timeBeforeCollision, speed = speed });
            return true;
        }

        // Starts a tour scene's event. Replaces any scene event that hasn't
        // started yet, so skipping through scenes only ever plays the one the
        // user lands on.
        // clocked: a transition's collision, on the clock SetSceneClock sets.
        public void AnimateEvent(EventSettings settings, bool clocked)
        {
            AnimateEvent(settings);
            sceneClocked = clocked;
        }

        public void AnimateEvent(EventSettings settings)
        {
            sceneClocked = false;
            if (animateEventCoroutine != null) StopCoroutine(animateEventCoroutine);
            animateEventCoroutine = StartCoroutine(AnimateEventCoroutine(settings));
        }

        // Clears the current tour scene's event (and cancels one that hasn't
        // started yet) -- used when the camera leaves for another scene, whose
        // event only starts once the camera has arrived.
        public void ClearTourEvent()
        {
            sceneClocked = false;
            if (animateEventCoroutine != null) StopCoroutine(animateEventCoroutine);
            animateEventCoroutine = null;
            // (a file's scene left for the next: whether that one plays on
            // arrival is whether this one was playing -- after Clear Event
            // the next stays cleared, until Replay)
            if (!inTour && !stepCleared)
            {
                stepCleared = true;
                stepResume = animating;
            }
            // (at once when nothing is being cleared, so the scene is
            // cleared in the frame its move starts)
            if (activeCoroutines == 0 && !loadingEvent) ClearForStep();
            else animateEventCoroutine = StartCoroutine(ClearTourEventCoroutine());
        }

        private IEnumerator ClearTourEventCoroutine()
        {
            yield return new WaitUntil(() => activeCoroutines == 0);
            ClearForStep();
            animateEventCoroutine = null;
        }

        private void ClearForStep()
        {
            tourAfter = float.NaN;
            tourLoop = false;
            ClearHitsNow();
            ApplyStop(null);
        }

        // Between a scene being cleared for a move to the next and that one's
        // arrival (ClearTourEvent): whether it plays when the camera arrives.
        private bool stepCleared, stepResume;

        // A file's scene arrived at with no transition: the step Next,
        // Previous and Loop: All have always made -- the scene left is
        // cleared, the one arrived at plays from its start (after Clear
        // Event it stays cleared, its text and its own static objects shown,
        // until Replay) -- with the scene's show and outlines.
        public void StepEvent(EventSettings settings)
        {
            if (settings == null || loadingEvent || hitObjects == null || settings.index < 0 || settings.index >= hitObjects.Length) return;
            // (something still being cleared: once it has been -- and whether
            // it plays then is whether this one was playing, as after a move)
            if (activeCoroutines != 0)
            {
                if (!stepCleared)
                {
                    stepCleared = true;
                    stepResume = animating;
                }
                AnimateEvent(settings);
                return;
            }
            sceneClocked = false;
            if (animateEventCoroutine != null) { StopCoroutine(animateEventCoroutine); animateEventCoroutine = null; }
            if (stepCleared)
            {
                stepCleared = false;
                animating = stepResume;
            }
            StartCoroutine(ClearHitsCoroutine(iEvt));
            iEvt = settings.index;
            HudAhead = -1;
            ApplyStop(settings.filtered ? settings : null);
            if (animating) RestartClock();
        }

        // The scene a file opens at: its show and outlines (the loader
        // starts it playing).
        public void OpenEvent(EventSettings settings)
        {
            if (settings == null) return;
            ApplyStop(settings.filtered ? settings : null);
        }

        // What a tour stop shows of the event's objects and outlines
        // (EventLabels); null: everything shows, nothing is outlined.
        private bool stopOutlined;
        private void ApplyStop(EventSettings settings)
        {
            if (settings == null && !EventLabels.Filtering) return;
            if (settings == null) EventLabels.SetStop(null, null, false);
            else EventLabels.SetStop(settings.show, settings.outline, true, settings.name_tags, settings.label_show);
            particles.StopChanged();
            VirtueCore.Models.EventModel.StopChanged();
            // (outlines on the objects the stop names, off on the last stop's)
            if (EventLabels.AnyOutline || stopOutlined)
            {
                if (stopOutlined) EventOutline.SetAll(false);
                SyncPlayback(iEvt);
                if (EventLabels.AnyOutline) playback.ApplyOutlines(iEvt);
                stopOutlined = EventLabels.AnyOutline;
            }
        }

        private IEnumerator AnimateEventCoroutine(EventSettings settings)
        {
            yield return new WaitUntil(() => activeCoroutines == 0);

            // (a file's scene arrived at after a move: whether it plays;
            // already cleared when the move began)
            bool play = inTour || !stepCleared || stepResume;
            bool cleared = !inTour && stepCleared && !animating;
            stepCleared = false;
            if (!cleared)
            {
                ClearHitsNow();

                yield return new WaitUntil(() => activeCoroutines == 0);
            }

            // An old tour's scene sets its own timing; a file's scenes play
            // on their own clocks (Update).
            if (inTour)
            {
                timeBeforeCollision = settings.time_before;
                speed = settings.speed;
                tourAfter = settings.time_after;
                tourLoop = settings.loop;
            }

            HudAhead = -1;
            if (settings.index != -1)
            {
                iEvt = settings.index;

                // (the scene's show and outlines for its animated objects)
                ApplyStop(settings.filtered ? settings : null);
                if (inTour) VirtueCore.Models.EventModel.SetNoEvent(false);
                if (play) AnimateHits();
            }
            else
            {
                animating = false;
                // (a tour stop with no event shows no event objects: the last
                // event's still parts go with it)
                if (inTour) VirtueCore.Models.EventModel.SetNoEvent(true);
            }
        }

        // Called when a tour starts: an event file still loading is dropped
        // straight away instead of finishing building objects the tour is about
        // to replace (which used to lag the tour start, while the tour waited
        // for it). Leaving the tour reloads it.
        public void CancelLoadForTour()
        {
            if (!loadingEvent)
                return;

            CancelAndClearCurrentLoad();
            ShowEmptyEvent();
        }

        public void LoadTourFile(string newFilename)
        {
            // (a tour started again before its file loaded: only the last one)
            if (tourLoadCoroutine != null) StopCoroutine(tourLoadCoroutine);
            tourView = null;   // (each scene sets its own)
            VirtueCore.Events.NameTagLabel.InTour = true;   // (so its events are built without tags)
            tourLoadCoroutine = StartCoroutine(LoadTourFileCoroutine(newFilename));
        }

        private IEnumerator LoadTourFileCoroutine(string newFilename)
        {
            loadingTour = true;
            inTour = true;
            yield return new WaitUntil(() => activeCoroutines == 0);
            yield return new WaitUntil(() => loadingEvent == false);
            autoAnimate = false;
            lastFilename = filename;
            filename = ResolveFileReference(newFilename);

            LoadFile();
            SetHUD();
            yield return new WaitUntil(() => loadingEvent == false);
            loadingTour = false;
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
            // One title per scene, the Model menu's (ComponentMaker's detector
            // text): the event side's line stays empty.
            Experiment.text = "";
            ShowInfo(ShownInfo(iEvt));
            if ((color_bar ?? "").Contains("log"))
            {
                LogColorbar.SetActive(true);
                LinColorbar.SetActive(false);
                colorOn = true;
            }
            else if ((color_bar ?? "").Contains("lin"))
            {
                LogColorbar.SetActive(false);
                LinColorbar.SetActive(true);
                colorOn = true;
            }
            else
            {
                LogColorbar.SetActive(false);
                LinColorbar.SetActive(false);
                colorOn = false;
            }

            timeText.text = "";
            if (inTour)
            {
                EventInfo.text = "";
                Experiment.text = "";
            }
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
        protected void CancelAndClearCurrentLoad()
        {
            eventGeneration++;
            // A restore that's replaced doesn't apply to whatever comes next.
            restoringSettings = false;

            // The file's scenes go with it: their stepper stops, and what
            // the scene showing picked, outlined and hid is forgotten.
            if (ScenesPlaying)
            {
                // (scenes that directed the view: the camera goes back to the
                // user's, so the static objects they were showing go out of
                // sight now rather than when the next file replaces them)
                if (DirectsView(loadedWorld)) componentMaker?.HoldModel();
                ScenesClosed?.Invoke();
                if (animateEventCoroutine != null) { StopCoroutine(animateEventCoroutine); animateEventCoroutine = null; }
                sceneClocked = false;
                tourView = null;
                ApplyStop(null);
            }
            stepCleared = false;
            HudAhead = -1;
            if (!inTour) loadedWorld = null;

            if (activeLoadCoroutine != null)
            {
                StopCoroutine(activeLoadCoroutine);
                activeLoadCoroutine = null;
            }

            loadingEvent = false;
            animating = false;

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
            // (the text and screen objects of the scene that has gone)
            VirtueCore.Shared.EventHud.Show(null);
            LoadingBar.For(errorText)?.Hide();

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
        // Selecting a different file while one is still loading aborts and
        // cleans up the load in progress (CancelAndClearCurrentLoad).
        private void LoadFile(bool chaseCompanion)
        {
            // A reload asked for (ReloadSelected) also rebuilds the static
            // objects it chases, even when that file is already loaded.
            bool reload = reloadModelToo;
            reloadModelToo = false;
            if (!String.Equals(filename, lastFilename))
            {
                lastFilename = filename;
                reloadingModel = reload;

                CancelAndClearCurrentLoad();

                activeLoadCoroutine = StartCoroutine(LoadJSONFile(chaseCompanion));
            }
        }

        // For external callers (e.g. ComponentMaker, when a static-object
        // file's own header.event_file names an event) that just want a named
        // event file loaded normally. This event's own header.model_file (if
        // any) is not chased, since the file that led here already takes
        // precedence.
        //
        // The event dropdown is switched to the loaded file. If the reference
        // doesn't match any available event file, the previous event is cleared
        // and the event is left empty (dropdown blank) instead.
        public void LoadEventFile(string newFilename)
        {
            int index = FileSelection.FindIndex(fileNames, newFilename);
            // (a scene just added through the Model menu's list: listed here
            // too once the list is read again)
            if (ListsAddedFiles && index < 0 && Path.IsPathRooted(newFilename ?? "") && FileSelection.FindIndex(hiddenFileNames, newFilename) < 0)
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

            ShowCurrentSelection();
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

        // Shows the current event file in the dropdown: its entry if listed,
        // its name (without adding an entry) if it's a hidden file, or blank.
        protected virtual void ShowCurrentSelection()
        {
            int index = FileSelection.FindExact(fileNames, filename);
            if (index < 0 && FileSelection.FindExact(hiddenFileNames, filename) >= 0)
                FileSelection.ShowUnlisted(fileDropdown, FileListing.DisplayName(filename));
            else
                FileSelection.ShowSelection(fileDropdown, index);
        }

        // The list entry a file reference points to -- a bare name, a path
        // relative to the scene files' folder (files can be in subfolders), or
        // an absolute path inside it -- including hidden files. Unchanged if
        // nothing matches.
        private string ResolveFileReference(string reference)
        {
            string relative = FileListing.ToRelative(EventsFolder, reference);

            int index = FileSelection.FindIndex(fileNames, relative);
            if (index >= 0) return fileNames[index];

            index = FileSelection.FindIndex(hiddenFileNames, relative);
            if (index >= 0) return hiddenFileNames[index];

            return reference;
        }

        // Puts the loader into a "no event loaded" state: one blank event slot
        // (rather than zero, since Update() and the navigation buttons index
        // infoTexts/hitObjects/etc. at iEvt every frame) and a cleared HUD.
        // Callers are responsible for having already destroyed the previous
        // event's objects (CancelAndClearCurrentLoad).
        private void ShowEmptyEvent()
        {
            InitializeEventArrays(1);
            hasEventContent = false;
            timeText.text = "";
            headerExperiment = "";
            color_bar = "";
            headerHud = null;
            SetHUD(true);
            VirtueCore.Shared.EventHud.Show(null);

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

        public IEnumerator LoadJSONFile(bool chaseCompanion = true) => LoadJSONFile(null, FullPath(filename), chaseCompanion);

        // fileText: the file's text if it has been read already (an edition's
        // file from the phone's storage), else null to read it from filePath
        // (also the path its includes are found from).
        public IEnumerator LoadJSONFile(string fileText, string filePath, bool chaseCompanion = true)
        {
            loadingEvent = true;
            // A load that's been replaced (CancelAndClearCurrentLoad) stops at its
            // next step, so it can't write into the new file's arrays.
            int generation = eventGeneration;
            EventDataWrapper eventDataWrapper = null;
            if (errorText.text.StartsWith("Loading files")) errorText.text = "";
            LoadingBar bar = LoadingBar.For(errorText);
            bar?.Show("Loading files", -1f);

            // Read and parsed on another thread (plain C#: the file, MiniJson,
            // JsonUtility), so a large file doesn't stall the app; the bar
            // shows how far it has got (ReadProgress), in the first half of
            // the bar (ReadShare): the events are built in the rest.
            var progress = new ReadProgress();
            var reading = System.Threading.Tasks.Task.Run(() => progress.Run(() =>
            {
                // From disk (or the app's own files, AppFiles), or from memory for
                // a locked file that's open but not written out (MemoryFiles, the
                // platformer's level).
                string text = fileText != null
                    ? (VirtueCore.Shared.SceneFiles.IsWorldPath(filePath) ? VirtueCore.Shared.SceneFormat.InternalNames(fileText) : fileText)
                    : MemoryFiles.ReadAllText(filePath);
                return (text, EventFile.FromJson(text, filePath));
            }));
            while (!reading.IsCompleted)
            {
                yield return null;
                if (generation != eventGeneration) yield break;
                bar?.Show("Loading files", ReadShare * progress.Value);
            }
            yield return null;
            if (generation != eventGeneration) yield break;
            try
            {
                if (reading.IsFaulted)
                    // (rethrown with the worker thread's stack, for the log)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(reading.Exception.InnerException ?? reading.Exception).Throw();
                (fileContents, eventDataWrapper) = reading.Result;

                headerVersion = eventDataWrapper.header.version;
            }
            catch (Exception ex)
            {
                bar?.Hide();
                errorText.text = "Error reading world file: " + ex.Message;
                UnityEngine.Debug.LogError("Error reading world file: " + ex);
                // Finish the load as "nothing loaded" -- leaving loadingEvent set
                // here used to leave anything waiting for the load (starting or
                // leaving a tour, the next file) waiting forever.
                loadingEvent = false;
                activeLoadCoroutine = null;
                restoringSettings = false;
                ShowEmptyEvent();
                yield break;
            }

            if (VersionCheck.IsCompatible(headerVersion, targetVersion, compatibleVersions))
            {
                LoadingBar.Mark("events read");
                bar?.Show("Loading files", ReadShare);
                ParseHeader(eventDataWrapper, chaseCompanion);

                // A file with no events (an empty "events" list, or none at all)
                // still gets one blank slot, since Update() and the navigation
                // buttons index the per-event arrays at iEvt every frame.
                int numEvents = eventDataWrapper.events != null ? eventDataWrapper.events.Count : 0;
                InitializeEventArrays(Math.Max(numEvents, 1));
                for (int i = 0; i < numEvents; i++) SetEventUnits(i, eventDataWrapper.events[i]?.event_data);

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
                        lastChange[i] = EventSpan.LastChange(eventDataWrapper.events[i], eventDataWrapper.header?.particles);
                        (hitObjects[i], hitTime[i]) = EventGeometry.CreateHitObjects(eventDataWrapper.events[i].hits, TotScaleOf(i), EventGeometry.MakeMaterial);
                    }
                    catch (Exception ex) { eventOk = false; ReportEventLoadError(ex, i); }
                    yield return null;
                    if (generation != eventGeneration) yield break;

                    if (eventOk)
                    {
                        // (stretched glows whose shape never changes go into
                        // the event's glow batches, EventParticles.AddGlows)
                        var batchedGlows = new List<GlowBatch.Item>();
                        try
                        {
                            (blockObjects[i], blockTime[i]) = EventGeometry.CreateBlockObjects(eventDataWrapper.events[i], TotScaleOf(i),
                                EventGeometry.MakeMaterial, batchedGlows, particles.Scale);
                            particles.AddGlows(i, batchedGlows);
                        }
                        catch (Exception ex) { eventOk = false; ReportEventLoadError(ex, i); }
                    }
                    yield return null;
                    if (generation != eventGeneration) yield break;

                    if (eventOk)
                    {
                        try { (clusterObjects[i], clusterTime[i]) = EventGeometry.CreateClusterObjects(eventDataWrapper.events[i].clusters, TotScaleOf(i), EventGeometry.MakeMaterial); }
                        catch (Exception ex) { eventOk = false; ReportEventLoadError(ex, i); }
                    }
                    yield return null;
                    if (generation != eventGeneration) yield break;

                    if (eventOk)
                    {
                        try { (jetObjects[i], jetTime[i]) = EventGeometry.CreateJetObjects(eventDataWrapper.events[i].jets, TotScaleOf(i), EventGeometry.MakeMaterial); }
                        catch (Exception ex) { eventOk = false; ReportEventLoadError(ex, i); }
                    }
                    yield return null;
                    if (generation != eventGeneration) yield break;

                    if (eventOk)
                    {
                        try { (trackObjects[i], trackTime[i]) = EventGeometry.CreateTrackObjects(eventDataWrapper.events[i], UnitsOf(i), ScaleOf(i), trackerGeometry, trackSegmentLength, headerBField, bFieldDirection, EScaleOf(i), NsOf(i)); }
                        catch (Exception ex) { eventOk = false; ReportEventLoadError(ex, i); }
                    }
                    yield return null;
                    if (generation != eventGeneration) yield break;

                    if (eventOk)
                    {
                        // A slice at a time: an event can have thousands of
                        // particles (a molecule's atoms, a galaxy's stars).
                        int at = i;
                        Exception problem = null;
                        yield return particles.AddEventGradually(i, eventDataWrapper.events[i], EventGeometry.MakeMaterial,
                            f => bar?.Show("Loading files", Built((at + f) / Math.Max(1, numEvents))), ex => problem = ex);
                        if (generation != eventGeneration) yield break;
                        if (problem != null) { eventOk = false; ReportEventLoadError(problem, i); }
                    }
                    yield return null;
                    if (generation != eventGeneration) yield break;

                    // Into the event root, which follows the floating origin
                    // (WorldOrigin): the objects keep their data-space places.
                    AdoptEventObjects(i);

                    if (!eventOk) break;

                    bar?.Show("Loading files", Built((float)(i + 1) / numEvents));
                }
                LoadingBar.Mark("events built");
                // Every event's glow made and readied behind the bar, each as
                // it will start (GlowBatch.Prepare): the first showing of each,
                // the loop's first time round included, then makes and works
                // out nothing in its frame.
                for (int i = 0; i < numEvents; i++)
                {
                    PlannedPlayback(i, out float startAt, out float rate);
                    // (no measure of its own: creeps over about a second, as a galaxy's takes)
                    bar?.Toward(Glowed((float)(i + 1) / numEvents), 1f);
                    yield return particles.PrepareGlow(i, startAt, rate, i == 0);
                    if (generation != eventGeneration) yield break;
                    bar?.Show("Loading files", Glowed((float)(i + 1) / numEvents));
                }

                LoadingBar.Mark("glow prepared");
                // The events' still objects, as model parts (see EventModel).
                var ownScales = new float[numEvents];
                for (int i = 0; i < numEvents; i++) ownScales[i] = EventHasOwnUnits(i) ? TotScaleOf(i) : 0f;
                VirtueCore.Models.EventModel.UseEventScales(ownScales);
                VirtueCore.Models.EventModel.Use(eventDataWrapper, totScale);
                LoadingBar.Mark("event still objects used");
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
            SetHUD(inTour);
            if (restoringSettings)
            {
                RestoreSavedPlayback();
            }
            else
            {
                OpenScenes();
                if (autoAnimate && !Quiet) AnimateHits();
            }
        }

        // The file's scenes have loaded: the edition's stepper takes the
        // one it opens at (ScenesOpened).
        private void OpenScenes()
        {
            if (inTour || ScenesOpened == null || loadedWorld?.events == null || loadedWorld.events.Count == 0 ||
                hitObjects == null || loadedWorld.events.Count != hitObjects.Length)
            {
                // (no scene to open at: static objects held back for one show)
                componentMaker?.ShowHeldModel();
                return;
            }
            ScenesOpened(filename, iEvt);
        }

        // Asked by the static objects' side as it builds them: a file's
        // scenes are still loading, and one may hold the camera or pick
        // what shows (taken so until the file is read). Such objects stay
        // hidden until the scene the file opens at is in place
        // (ComponentMakerBase.HoldModel), rather than showing whole from
        // wherever the camera was.
        public bool ScenesMayHoldView =>
            !inTour && ScenesOpened != null && loadingEvent && (loadedWorld == null || DirectsView(loadedWorld));

        private static bool DirectsView(EventDataWrapper world)
        {
            if (world?.events == null) return false;
            foreach (var e in world.events)
            {
                Event_Data d = e?.event_data;
                if (d == null) continue;
                if (!string.IsNullOrEmpty(d.camera_json) || !string.IsNullOrEmpty(d.override_show) ||
                    !string.IsNullOrEmpty(d.override_outline_on) || !string.IsNullOrEmpty(d.override_outline_off) ||
                    !string.IsNullOrEmpty(d.override_label_show)) return true;
            }
            return false;
        }

        private void ReportEventLoadError(Exception ex, int eventIndex)
        {
            errorText.text = $"Error loading event {eventIndex}: " + ex.Message;
            UnityEngine.Debug.LogError($"Error loading event {eventIndex}: " + ex);
        }

        private void ParseHeader(EventDataWrapper eventDataWrapper, bool chaseCompanion = true)
        {
            headerExperiment = LegacyField.Resolve(eventDataWrapper.header.title, eventDataWrapper.header.experiment);
            headerBField = eventDataWrapper.header.tracker_settings.B_field_T;

            energy_unit = headerEnergyUnit = eventDataWrapper.header.energy_unit;
            timeUnit = headerTimeUnit = eventDataWrapper.header.time_unit;
            headerLengthUnit = eventDataWrapper.header.length_unit;
            longestTime = EventHeaderMath.LongestTime(eventDataWrapper);
            // The clock stays on one line, however long its unit's readings.
            VirtueCore.Shared.ClockFit.Fit(timeText, timeUnit, Mathf.Max(9999f, longestTime));
            // (the grid and figures: the file's until an event of its own units plays)
            VirtueCore.Models.ModelScale.FromPlayingEvent(1f, "m", false);
            showTime = eventDataWrapper.header.show_time;
            nsPerTimeUnit = EventHeaderMath.NsPerTimeUnit(eventDataWrapper.header);
            color_bar = eventDataWrapper.header.color_bar.ToLowerInvariant();
            headerHud = eventDataWrapper.header.hud_json;
            loadedWorld = eventDataWrapper;
#if VIRTUE_DEV
            // (probes: each scene's camera and overrides, as read)
            if (eventDataWrapper.events != null)
                for (int si = 0; si < eventDataWrapper.events.Count; si++)
                {
                    Event_Data sd = eventDataWrapper.events[si]?.event_data;
                    if (sd != null && (sd.camera_json.Length > 0 || sd.transition_json.Length > 0 || sd.override_show.Length > 0 || sd.override_outline_on.Length > 0 || sd.override_label_show.Length > 0))
                        Debug.Log("[SceneView] scene " + si + " camera " + sd.camera_json + " transition " + sd.transition_json + " show " + sd.override_show.Replace('\u0003', '^').Replace('\u0004', ' ') +
                                  " on " + sd.override_outline_on.Replace('\u0003', '^').Replace('\u0004', ' ') + " off " + sd.override_outline_off.Replace('\u0003', '^').Replace('\u0004', ' ') +
                                  " labels " + sd.override_label_show.Replace('\u0003', '^').Replace('\u0004', ' ') + " scale " + eventDataWrapper.header.camera_scale);
                }
#endif
            scale = eventDataWrapper.header.scale;
            string unit = eventDataWrapper.header.length_unit;
            units = EventHeaderMath.LengthUnitToScale(unit);
            // A static-object file that gives no unit or scale takes this file's (ModelScale).
            VirtueCore.Models.ModelScale.FromEvents(scale * units, eventDataWrapper.header.length_unit, eventDataWrapper.header.units_given);
            totScale = scale * units;
            trackerGeometry = eventDataWrapper.header.tracker_settings.tracker_boundary;
            trackSegmentLength = EventHeaderMath.SegmentTime(eventDataWrapper.header);
            bFieldDirection = EventHeaderMath.NormalizeBField(eventDataWrapper.header.tracker_settings.B_field_direction);
            eScale = EventHeaderMath.EnergyUnitToScale(energy_unit.ToLowerInvariant());

            // A tour manages its own static objects (tour header.model_file) and
            // timing (per-scene event_settings.time_before/speed) -- both take
            // precedence over anything set here, so skip entirely while inTour.
            // chaseCompanion is also false when this event file was itself
            // auto-loaded via a static-object file's header.event_file -- this
            // event's own header.model_file isn't chased back, so the file the
            // user actually selected always wins and the two headers can't loop.
            if (!inTour && chaseCompanion)
            {
                if (!string.IsNullOrEmpty(eventDataWrapper.header.model_file) && componentMaker != null)
                {
                    if (reloadingModel) componentMaker.ReloadModelFile(eventDataWrapper.header.model_file);
                    else componentMaker.LoadModelFile(eventDataWrapper.header.model_file);
                }
                // A scene is one file: its static objects (and its includes')
                // are the Model menu's side of the same file.
                else if (componentMaker != null && VirtueCore.Shared.SceneFiles.IsScenePath(filename))
                {
                    if (reloadingModel) componentMaker.ReloadModelFile(filename);
                    else componentMaker.LoadModelFile(filename);
                }
            }

            // (static objects built before this file was read were held back
            // in case its scenes direct the view: they don't)
            if (!inTour && !DirectsView(eventDataWrapper)) componentMaker?.ShowHeldModel();

            // Timing applies to every event file loaded outside a tour, including
            // one auto-loaded via a static-object file's header.event_file --
            // only the model_file chase above is gated by chaseCompanion.
            if (!inTour)
            {
                ApplyTimingSettings(eventDataWrapper.header.time_before,
                                    eventDataWrapper.header.time_after,
                                    eventDataWrapper.header.speed);
            }
        }

        // The loading bar's shares of an event file's load: its read (on
        // another thread: ReadProgress), then building its events, then
        // readying their glow (GlowBatch.Prepare), each over its own part.
        // (Rough averages over the app's files: a galaxy's read is most of
        // its load, compiling its paths' formulas most of that; a detector's
        // events' build about half.)
        private const float ReadShare = 0.5f, BuildShare = 0.35f;
        private static float Built(float f) => ReadShare + BuildShare * Mathf.Clamp01(f);
        private static float Glowed(float f) => ReadShare + BuildShare + (1f - ReadShare - BuildShare) * Mathf.Clamp01(f);
        // Takes the speed and times before/after from an event file's header.
        // A speed the file doesn't set (negative) or sets out of range gets a
        // default for the file's scale, rather than keeping the previous file's.
        // A time it doesn't give means none: no time before (the clock starts
        // at 0) and no end (the clock runs on, so the event never finishes,
        // loops or hands over to the next one).
        private void ApplyTimingSettings(float timeBefore, float timeAfter, float newSpeed)
        {
            headerSpeed = newSpeed;
            fileSpeed = newSpeed >= 0f && newSpeed <= EventHeaderMath.MaxSpeed ? newSpeed : 0.001f * 5f / totScale;
            fileBefore = timeBefore >= 0f && timeBefore <= EventHeaderMath.MaxTime ? timeBefore : 0f;
            fileAfter = timeAfter >= 0f && timeAfter <= EventHeaderMath.MaxTime ? timeAfter : float.PositiveInfinity;
        }

        private void ResetTimingSettings()
        {
            ApplyTimingSettings(-1f, -1f, -1f);
        }

        // False while the loaded event file has nothing to show (no particles
        // and no hits, blocks, clusters, jets or tracks in any event) -- e.g. an
        // empty event file a static-object file loads when it has no real
        // events. The time readout stays blank then, since there's no
        // collision to count toward.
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
            lastChange = new double[numEvents];
            for (int i = 0; i < numEvents; i++) lastChange[i] = double.PositiveInfinity;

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
            evOwn = new bool[numEvents];
            evUnits = new float[numEvents];
            evScale = new float[numEvents];
            evNs = new double[numEvents];
            evEScale = new double[numEvents];
            evLengthUnit = new string[numEvents];
            evTimeUnit = new string[numEvents];
            evEnergyUnit = new string[numEvents];
            for (int i = 0; i < numEvents; i++) SetEventUnits(i, null);
            appliedUnits = -2;
        }

        // ---- Events in units of their own ----
        // A scene event may give its own "units" and "scale" (Event_Data
        // length_unit, ..., scale): it is built in them, its clock runs in its
        // time unit, its playback defaults are worked out at its scale, and
        // while it plays the grid and figures follow it (ModelScale). The
        // file's apply to everything else.
        private bool[] evOwn = new bool[0];
        private float[] evUnits = new float[0], evScale = new float[0];
        private double[] evNs = new double[0], evEScale = new double[0];
        private string[] evLengthUnit = new string[0], evTimeUnit = new string[0], evEnergyUnit = new string[0];
        private int appliedUnits = -2;   // the event whose units the clock and grid show (-1: the file's)

        private bool EventHasOwnUnits(int i) => i >= 0 && i < evOwn.Length && evOwn[i];
        private float UnitsOf(int i) => EventHasOwnUnits(i) ? evUnits[i] : units;
        private float ScaleOf(int i) => EventHasOwnUnits(i) ? evScale[i] : scale;
        private float TotScaleOf(int i) => UnitsOf(i) * ScaleOf(i);
        private double NsOf(int i) => EventHasOwnUnits(i) ? evNs[i] : nsPerTimeUnit;
        private double EScaleOf(int i) => EventHasOwnUnits(i) ? evEScale[i] : eScale;
        private string TimeUnitOf(int i) => EventHasOwnUnits(i) ? evTimeUnit[i] : headerTimeUnit;
        private string EnergyUnitOf(int i) => EventHasOwnUnits(i) ? evEnergyUnit[i] : headerEnergyUnit;

        private void SetEventUnits(int i, Event_Data own)
        {
            evOwn[i] = false;
            if (own == null || !own.OwnUnits) return;
            evOwn[i] = true;
            evLengthUnit[i] = string.IsNullOrEmpty(own.length_unit) ? headerLengthUnit : own.length_unit;
            evTimeUnit[i] = string.IsNullOrEmpty(own.time_unit) ? headerTimeUnit : own.time_unit;
            evEnergyUnit[i] = string.IsNullOrEmpty(own.energy_unit) ? headerEnergyUnit : own.energy_unit;
            evUnits[i] = EventHeaderMath.LengthUnitToScale(evLengthUnit[i]);
            evScale[i] = own.scale > 0f ? own.scale : scale;
            evNs[i] = EventHeaderMath.NsPerTimeUnit(new Header { time_unit = evTimeUnit[i] });
            evEScale[i] = EventHeaderMath.EnergyUnitToScale(evEnergyUnit[i].ToLowerInvariant());
            // (particles are shown at the file's scale: theirs as a ratio)
            particles.SetEventUnits(i, evUnits[i], scale > 0f ? evScale[i] / scale : 1f, evNs[i], evEScale[i]);
        }

        // The playing event's units on the clock, the energy labels, the
        // grid and the figures (the file's for an event without its own).
        private void ApplyEventUnits(int i)
        {
            int want = EventHasOwnUnits(i) ? i : -1;
            if (want == appliedUnits) return;
            appliedUnits = want;
            timeUnit = TimeUnitOf(i);
            energy_unit = EnergyUnitOf(i);   // (the labels follow: EnergyLabels)
            VirtueCore.Shared.ClockFit.Fit(timeText, timeUnit, Mathf.Max(9999f, longestTime));
            if (want >= 0)
                VirtueCore.Models.ModelScale.FromPlayingEvent(TotScaleOf(i), evLengthUnit[i], true);
            else
                VirtueCore.Models.ModelScale.FromPlayingEvent(1f, "m", false);
        }

        // The file's speed and times before and after for event i: the
        // header's if it gives them, else the defaults for the event's scale.
        private float FileSpeedOf(int i) =>
            EventHasOwnUnits(i) && !(headerSpeed >= 0f && headerSpeed <= EventHeaderMath.MaxSpeed) ? 0.001f * 5f / TotScaleOf(i) : fileSpeed;
        // (no time given is no time before and no end, whatever the event's units)
        private float FileBeforeOf(int i) => fileBefore;
        private float FileAfterOf(int i) => fileAfter;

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
            eventPlayback[index] = eventData;
        }

        // Update is called once per frame
        protected virtual void Update()
        {
            // The selected event's still objects (model parts) shown.
            VirtueCore.Models.EventModel.Select(iEvt);
            if (loadingEvent == false)
            {
                // Its units (an event of its own units) on the clock and grid.
                ApplyEventUnits(iEvt);
                // Another file loaded since the platformer's: no longer quiet.
                if (quietFile != null && !Quiet) quietFile = null;
                if (!inTour) ShowInfo(ShownInfo(HudScene));
                ShowHud();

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
                    float evtSpeed = own != null ? EventHeaderMath.Own(own.speed, FileSpeedOf(iEvt), EventHeaderMath.MaxSpeed) : FileSpeedOf(iEvt);
                    speed = Mathf.Min(evtSpeed * speedScale, EventHeaderMath.MaxSpeed);
                    timeBeforeCollision = own != null ? EventHeaderMath.Own(own.time_before, FileBeforeOf(iEvt), EventHeaderMath.MaxTime) : FileBeforeOf(iEvt);
                    OverridePlayback(ref speed, ref timeBeforeCollision);
                }
                float evtAfter = own != null ? EventHeaderMath.Own(own.time_after, FileAfterOf(iEvt), EventHeaderMath.MaxTime) : FileAfterOf(iEvt);
                timeAfterCollision = inTour && !float.IsNaN(tourAfter) ? tourAfter : evtAfter;
#if VIRTUE_DEV
                // (probes: each scene's clock as it plays)
                if (VirtueCore.Tours.TourRunner.Log && animating && (devClockEvt != iEvt || devClockSpeed != speed))
                {
                    devClockEvt = iEvt;
                    devClockSpeed = speed;
                    UnityEngine.Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "[TourLog] clock scene {0}: before {1} speed {2} after {3} (own {4} {5} {6}; file {7} {8} {9})", iEvt, timeBeforeCollision, speed, timeAfterCollision,
                        own != null ? own.time_before : float.NaN, own != null ? own.speed : float.NaN, own != null ? own.time_after : float.NaN, fileBefore, fileSpeed, fileAfter));
                }
#endif

                // The speed changed (the slider moved): the clock carries on
                // from where it is at the new speed.
                // (a clock just started takes its event's speed from its
                // start: the event before may have had another, and a frame
                // at that one would put this clock well ahead or behind)
                if (speed != clockSpeed)
                {
                    if (!clockRestarted)
                    {
                        clockBase = EventClock();
                        clockStart = VirtueCore.Events.EventClock.PlayTime;
                    }
                    clockSpeed = speed;
                }
                clockRestarted = false;

                ShowLoop();

                if (activeCoroutines == 0)
                {
                    if (animating)
                    {
                        float elapsedTime = EventClock();

                        timeText.text = hasEventContent && ShowsTime && !Quiet
                            ? EventHeaderMath.FormatTime(LoopClock(elapsedTime) - timeBeforeCollision, timeUnit)
                            : "";

                        if (sceneClocked)
                        {
                            // (a transition's: wrapped, not restarted, so it
                            // can run either way)
                            float span = timeBeforeCollision + timeAfterCollision;
                            if (EventRepeats && span > 0f && !float.IsInfinity(span)) elapsedTime = Mathf.Repeat(elapsedTime, span);
                        }
                        else if (looping)
                        {
                            if ((activeCoroutines == 0) && (elapsedTime > timeBeforeCollision + timeAfterCollision) &&
                                VirtueCore.Events.EventClock.PlayTime - start_time >= EventHeaderMath.MinLoopSeconds)
                            {
                                // Round to the same event (a one-event file): start
                                // it again in place, without the clear that takes
                                // frames and blanks the screen (RestartEventInPlace).
                                // Another scene: the step Next makes (its camera,
                                // show and transition: SceneStep).
                                int nextEvt = (iEvt + 1) % hitObjects.Length;
                                if (nextEvt == iEvt)
                                {
                                    RestartEventInPlace(iEvt);
                                    RestartClock();
                                }
                                else if (!(ScenesPlaying && SceneStep != null && SceneStep(1)))
                                {
                                    StartCoroutine(ClearHitsCoroutine(iEvt));
                                    RestartClock();
                                    iEvt = nextEvt;
                                }
                                elapsedTime = EventClock();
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
#if VIRTUE_DEV
                            long clock = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
                            SyncPlayback(iEvt);
                            playback.Advance(iEvt, LoopClock(elapsedTime) - timeBeforeCollision);
#if VIRTUE_DEV
                            VirtueCore.Events.EventParticles.Part("playback", ref clock);
#endif
                            // (merged event lines show each piece by this clock: LineField)
                            Shader.SetGlobalFloat(EventNowId, LoopClock(elapsedTime) - timeBeforeCollision);

                            particles.Animate(iEvt, LoopClock(elapsedTime) - timeBeforeCollision);
                        }
                    }
                }
            }
            if (inTour)
            {
                EventInfo.text = "";
                Experiment.text = "";
                // (the clock is a HUD text: EventHud)
                timeText.text = "";
            }
        }

        // ---- a file's scenes (VirtueCore.Tours.WorldTour): every file plays
        // the same way (Sean 2027-01-01: there are no tours, only scenes
        // whose camera is fixed and scenes whose camera is free). The file
        // loads here, as any file; the edition's stepper (its TourMaker, a
        // TourRunner's stage) then takes each scene's camera, show, outlines
        // and transition as the scenes are stepped through. Set by the
        // edition; null where it has none.
        //   ScenesOpened(file, scene): a file's scenes have loaded, and
        //     `scene` is about to play.
        //   ScenesClosed(): the file goes (another loads, or none).
        //   SceneStep(dir): Next (1) / Previous (-1), and Loop: All's move
        //     on at a scene's end; true if it took the step.
        public static System.Action<string, int> ScenesOpened;
        public static System.Action ScenesClosed;
        public static System.Func<int, bool> SceneStep;
        public static bool ScenesPlaying;

#if VIRTUE_DEV
        private int devClockEvt = -1;
        private float devClockSpeed = -1f;
#endif

        // The file as loaded (for WorldTour.FromWorld).
        public EventDataWrapper LoadedWorld => loadedWorld;
        private EventDataWrapper loadedWorld;

        public void NextEvent()
        {
            // (a file's scenes: the stepper takes every press, also one made
            // while the scene before is still being cleared or the camera is
            // on its way -- pressing ahead goes on from the scene headed for)
            if (!loadingEvent && ScenesPlaying && SceneStep != null && SceneStep(1)) return;
            if (activeCoroutines == 0 && loadingEvent == false)
            {
                StartCoroutine(ClearHitsCoroutine(iEvt));
                iEvt++;
                if (iEvt == hitObjects.Length)
                {
                    iEvt = 0;
                }

                // After Clear Event the new event stays cleared: its text and
                // its own static objects (EventModel.Select, each frame) but
                // none of its animated objects, the clock stopped and Pause
                // as it is, until Replay.
                if (animating)
                {
                    RestartClock();
                }
            }
        }

        public void PreviousEvent()
        {
            if (!loadingEvent && ScenesPlaying && SceneStep != null && SceneStep(-1)) return;
            if (activeCoroutines == 0 && loadingEvent == false)
            {
                StartCoroutine(ClearHitsCoroutine(iEvt));
                iEvt--;
                if (iEvt == -1)
                {
                    iEvt = hitObjects.Length - 1;
                }

                // After Clear Event the new event stays cleared: its text and
                // its own static objects (EventModel.Select, each frame) but
                // none of its animated objects, the clock stopped and Pause
                // as it is, until Replay.
                if (animating)
                {
                    RestartClock();
                }
            }
        }

#if VIRTUE_DEV
        // DEV builds only, for probes: every moving solid's outline in the
        // current objects on or off ("EventLoader.DevOutlines=1"). Moving
        // objects get outlines only through tour stops (objects.outline).
        public void DevOutlines(string arg)
        {
            bool on = arg.Trim() == "1";
            EventOutline.SetAll(on);
            particles.SetOutlines(on);
        }

        // DEV builds: the current event as it is at event time t (the clock's
        // reading), paused there, for DevProbe dumps ("EventLoader.DevAt=2.5";
        // "2.5@1": event 1 at 2.5).
        public void DevAt(string arg)
        {
            if (loadingEvent || hitObjects == null || iEvt < 0 || iEvt >= hitObjects.Length) return;
            string[] parts = arg.Split('@');
            float t = float.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture);
            animating = false;
            int next = 0;
            if (parts.Length > 1)
            {
                int want = int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
                if (want < 0 || want >= hitObjects.Length) return;
                if (want != iEvt)
                {
                    SyncPlayback(iEvt);
                    while (!playback.HideSome(iEvt, ref next, int.MaxValue)) { }
                    particles.HideAll();
                    iEvt = want;
                    next = 0;
                }
            }
            SyncPlayback(iEvt);
            while (!playback.HideSome(iEvt, ref next, int.MaxValue)) { }
            playback.Restart(iEvt);
            playback.Advance(iEvt, t);
            Shader.SetGlobalFloat(EventNowId, t);
            particles.Animate(iEvt, t);
            // (the clock as playing would show it, in the event's units)
            ApplyEventUnits(iEvt);
            timeText.text = hasEventContent && ShowsTime && !Quiet ? EventHeaderMath.FormatTime(t, timeUnit) : "";
            UnityEngine.Debug.Log("DevAt " + arg + " event " + iEvt + ", clock " + timeText.text);
        }
#endif

        // (the Loop button at One or All)
        public bool Looping => loopMode != LoopMode.Off;

        // Ends the event loop, if it's running (the platformer: no loop while a
        // level is played; its token fireworks play through PlayEventOnce).
        public void StopLoop()
        {
            if (loopMode == LoopMode.Off) return;
            loopMode = LoopMode.Off;
            ShowLoop();
        }

        // The Loop button: the next mode (Off, This Event, All Events). The
        // event plays on as it is; an event already past its end goes round
        // (This Event) or on to the next (All Events) at once.
        public void LoopAnimation()
        {
            loopMode = loopMode == LoopMode.Off ? LoopMode.ThisEvent : loopMode == LoopMode.ThisEvent ? LoopMode.AllEvents : LoopMode.Off;
            ShowLoop();
        }

        private GameObject loopButton;

        private void ShowLoop()
        {
            if (loopEvents == null) return;
            string label = loopMode == LoopMode.Off ? "Loop: Off" : loopMode == LoopMode.ThisEvent ? "Loop: One" : "Loop: All";
            if (loopEvents.text != label) loopEvents.text = label;
            // (no Loop button in a tour: a scene's own "loop" decides)
            if (loopButton == null) loopButton = loopEvents.GetComponentInParent<Button>(true)?.gameObject;
            if (loopButton != null && loopButton.activeSelf == inTour) loopButton.SetActive(!inTour);
        }

        // Replay: the current event again from its start (the loop mode as it is).
        public void AnimateHits()
        {
            if (activeCoroutines == 0 && loadingEvent == false)
            {
                StartCoroutine(ClearHitsCoroutine(iEvt));
                animating = true;
                RestartClock();
            }
            // (asked for during a move to another scene: that one plays)
            if (stepCleared) stepResume = true;
        }
        public void LoadHits()
        {
            if (loadingEvent == false)
            {
                Unpause();
                timeText.text = "";
                animating = false;

                SyncPlayback(iEvt);
                playback.ShowAll(iEvt);
                particles.HideAll();
            }
        }

        // Clear Event: the current event's animated objects go, and nothing
        // plays until Replay.
        public void StartClearHits()
        {
            // (asked for during a move to another scene: that one stays cleared)
            if (stepCleared) stepResume = false;
            ClearHitsNow();
        }

        private void ClearHitsNow()
        {
            if (activeCoroutines == 0 && loadingEvent == false)
            {
                RestartClock();   // (and plays, unpaused)
                animating = false;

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

        protected virtual void LoadFilesIntoDropdown()
        {
            string path = EventsFolder;

            if (!Directory.Exists(path))
            {
                errorText.text = "StreamingAssets not found.";
                return;
            }

            // Every scene file in the tree, as paths relative to StreamingAssets
            // ("Particle Physics/CERN/LHC/CMS.vworld.json"), then those in
            // the user's data folder, by full path (see UserDataFolder). Which
            // ones have events is only known on opening them (FileMenu).
            List<UserDataFolder.Entry> files = UserDataFolder.List(path, "", SceneFiles.IsScenePath);

            // Clear existing options and populate new ones
            fileDropdown.ClearOptions();
            fileNames.Clear();
            displayNames.Clear();
            hiddenFileNames.Clear();

            foreach (UserDataFolder.Entry entry in files)
            {
                if (entry.Hidden)
                {
                    hiddenFileNames.Add(entry.Name);
                    continue;
                }

                fileNames.Add(entry.Name); // Store for selection handling
                displayNames.Add(entry.Label); // "LHC/run1"
            }

            // Add file names to the dropdown
            fileDropdown.AddOptions(displayNames);
        }

        // Re-reads the event list from disk (PauseMenu calls this whenever the
        // menu opens), so files added or removed while the app is running show
        // up. The dropdown keeps showing the current event, or goes blank if its
        // file no longer exists. Nothing is loaded or unloaded.
        public void RefreshFileList()
        {
            LoadFilesIntoDropdown();
            ShowCurrentSelection();
        }

        public void OnFileSelected(int index)
        {
            if (index < 0 || index >= fileNames.Count)
                return;

            filename = fileNames[index];
        }

        // Picking the event file that's already selected reloads it (LoadFile
        // on its own skips a file that's already loaded).
        protected void ReloadSelected(int index)
        {
            OnFileSelected(index);
            lastFilename = null;
            reloadModelToo = true;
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
}
