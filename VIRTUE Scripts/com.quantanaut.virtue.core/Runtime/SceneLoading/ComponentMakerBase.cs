using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using VirtueCore.Models;
using VirtueCore.Shared;
using VirtueCore.Tours;

namespace VirtueCore.SceneLoading
{
    // The model side of the scene (each edition's ComponentMaker): the model
    // list, loading and clearing models, the model menu's buttons, saved
    // settings and tours' model fades. What only an edition has (TriLib for
    // FBX files, its PlayerController, phone storage) is reached through the
    // hooks below; the event side is the edition's EventLoader, an
    // EventLoaderBase.
    //
    // The scenes keep the edition's ComponentMaker script, so the serialized
    // fields here keep their names and types.
    public abstract class ComponentMakerBase : MonoBehaviour
    {
        protected bool menagerieActive = false;
        public UnityEngine.UI.Text errorText;

        // (the same scene as EventLoader's default: one scene at a time)
        protected const string DefaultModel = "Particle Physics/BNL/EIC/EIC Tour (Detailed).virtue.json";
        // (also read by DevProbe, by name)
        protected string filename = DefaultModel;
        protected string lastFilename = null;
        private string fileContents;
        private List<GameObject> nameTagObjects = new List<GameObject>();  // Stores references to name tags
        public List<GameObject> detectorParts = new List<GameObject>();
        // Maps a tour's part numbers and group labels to detectorParts (JSON
        // models only; null otherwise).
        private PartLookup partLookup;
        private List<GameObject> lineObjects = new List<GameObject>();
        private List<GameObject> pivots = new List<GameObject>();
        // The name tags' pivots, which turn to face the camera (the recorder
        // turns them itself while it renders a recording).
        public List<GameObject> NameTagPivots => pivots;
        private bool tagsActive = false;
        private float scale = 1.0f;
        private float lineThickness = 0.01f;
        public UnityEngine.UI.Text detectorText;
        protected string targetVersion = VirtueCore.Shared.FileFormat.Version;
        // Only format FileFormat.Version is read: no older versions.
        private List<string> compatibleVersions = new List<string>();
        protected List<string> fileNames = new List<string>();
        protected List<string> displayNames = new List<string>();
        // Model files whose header has "hidden": true -- kept out of the
        // dropdown (fileNames/displayNames) but still loadable by reference.
        protected List<string> hiddenFileNames = new List<string>();
        public TMP_Dropdown fileDropdown;
        public Slider explodeSlider;
        private float lastSliderValue = 1;
        private bool collidersOn = false;
        protected bool wireOn = false;
        public UnityEngine.UI.Text modelText;
        public UnityEngine.UI.Text wireText;
        public UnityEngine.UI.Text nameText;
        public bool loadingModel = false;

        // The current JSON model's "token" entries (Unity space, in file order)
        // and its header's finish_text, for the platformer (PlatformerSetup).
        public List<Vector3> Tokens { get; private set; } = new List<Vector3>();
        public string FinishText { get; private set; } = "";
        // The current model's header.event_file (its fireworks, for a level).
        public string EventFile { get; private set; } = "";
        // The model file selected (its list name: relative, or a full path).
        public string CurrentFile => filename;
        // After a model is built or cleared.
        public event Action ModelChanged;
        public GameObject ActiveModel => activeModel;
        public bool CollidersOn => collidersOn;
        public bool LinesOn => wireOn;
        // Bumped every time a new load starts (buildSimModel). Captured by the
        // async FBX callbacks so a load that gets superseded by a newer
        // selection can tell it's stale and discard its results instead of
        // clobbering whatever the newer selection already built.
        protected int modelLoadToken = 0;
        public GameObject figures;
        public GameObject models;
        public UnityEngine.UI.Text figureText;
        // The list entries that are the scene's own models (children of "Models").
        protected List<int> objectIndexes = new List<int>();
        private List<float> detectorPartAlphas = new List<float>();
        private string modelTextCache = "";
        protected GameObject activeModel;

        // ---- Edition hooks ----

        // Starts loading a 3D model file (TriLib, in the edition; any of
        // ModelFiles' kinds). fileUnits: whether units the file records are
        // used (false: its numbers as they are). loaded(root) comes first,
        // without its materials; then ready(root) with them, or failed;
        // progress (0 to 1) meanwhile. All on the main thread.
        protected abstract void Load3DModel(string filePath, bool fileUnits, Action<GameObject> loaded, Action<GameObject> ready,
                                            Action<float> progress, Action<string> failed);

        // A 3D model file opened on its own: its callbacks come back through
        // FbxProgress, FbxError, FbxLoaded and FbxMaterialsLoaded with the
        // same token.
        protected void LoadFbx(string filePath, int token) =>
            Load3DModel(filePath, true, root => FbxLoaded(root, token), root => FbxMaterialsLoaded(root, token),
                        progress => FbxProgress(progress, token), message => FbxError(message, token));

        // Model objects' models (ModelFiles) load through the same hook, and
        // their errors show on this side's message line.
        protected virtual void OnEnable()
        {
            ModelFiles.Loader = (path, fileUnits, ready, failed) =>
                Load3DModel(path, fileUnits, root => { if (root != null) root.SetActive(false); }, ready, null, failed);
            ModelFiles.Failed = message => { if (errorText != null) errorText.text = message; };
        }

        // Whether the player's gravity is on (null: no player).
        protected virtual bool? PlayerGravityOn => null;

        // Where the built-in model files are, and a list name's full path.
        protected virtual string ModelsFolder => UnityEngine.Application.streamingAssetsPath;
        protected virtual string FullPath(string name) => FileListing.FullPath(ModelsFolder, name);
        // How a hidden file's name shows in the dropdown.
        protected virtual string LabelOf(string name) => FileListing.DisplayName(name);

        // More settings for the file browser (an edition's Add File, say).
        protected virtual void ConfigureBrowser(VirtueCore.Shared.FileBrowser.Source source) { }

        // Whether files added while running (by full path) can be missing from
        // the list until it's read again: LoadModelFile reads it once more.
        protected virtual bool ListsAddedFiles => false;

        // Saved settings beyond the model's own, and whether they're restored
        // when no model was saved.
        protected virtual bool SettingsWithoutModel => false;
        protected virtual void SaveMoreSettings() { }
        protected virtual void RestoreMoreSettings() { }

        // Called when the model is reset (before its parts are destroyed),
        // after a JSON model is built, and after one of the scene's own
        // models is shown.
        protected virtual void OnModelReset() { }
        protected virtual void OnJsonModelBuilt() { }
        protected virtual void OnSceneModelShown(GameObject model, bool chaseCompanion) { }

        // Called when a tour's model file is chosen (before it loads), and
        // when a tour scene's components start to fade in.
        protected virtual void OnTourModelChosen() { }
        protected virtual void OnTourSceneStarting() { }

        // ---- File browser ----
        // The model list opens in a file browser window (VirtueCore.Shared.FileBrowser)
        // with folders and search, built-in and user models together. The File
        // menu (FileMenu) lists it with the events and tours.
        public VirtueCore.Shared.FileBrowser.Source BrowserSource { get; private set; }

        protected virtual void AttachFileBrowser()
        {
            Transform menu = fileDropdown != null ? fileDropdown.transform.parent : null;
            if (menu == null) return;
            var source = new VirtueCore.Shared.FileBrowser.Source
            {
                dropdown = fileDropdown,
                title = "Model Files",
                // The data folder's files are listed by full path.
                isUser = i => i >= 0 && i < fileNames.Count && Path.IsPathRooted(fileNames[i]),
                reselected = ReloadSelected,
                style = menu.Find("Toggle Model")?.GetComponent<Button>(),
                panel = menu.Find("Panel")?.GetComponent<Graphic>(),
                titleColour = menu.Find("Menu Text")?.GetComponent<Graphic>(),
            };
            ConfigureBrowser(source);
            VirtueCore.Shared.FileBrowser.Attach(BrowserSource = source);
        }

        protected virtual void Awake() { }

        // The scene's animated objects (the edition's EventLoader), found at
        // runtime as the event loader finds this script: for a file's own
        // event side.
        protected EventLoaderBase eventLoader;

        // Start is called before the first frame update
        protected virtual void Start()
        {
            eventLoader = FindAnyObjectByType<EventLoaderBase>();

            // The scene's own models follow the floating origin too (WorldOrigin).
            GameObject sceneModels = GameObject.Find("Models");
            if (sceneModels != null)
                WorldOrigin.Register(sceneModels.transform, WorldOrigin.ToWorld(sceneModels.transform.position));

            // The figures (two people for scale, from Resources/Figures), placed
            // as in the other editions' scenes, and sized for the model's scale.
            AddFigure("Figures/Figure", Vector3.zero);
            AddFigure("Figures/Figure2", Vector3.right);
            VirtueCore.Models.ModelScale.ScaleInMetres(figures.transform);
            // Event objects stay hidden behind the figures (EventMaterials).
            VirtueCore.Shared.EventMaterials.AddOccluders(figures);
            figures.SetActive(false);
            LoadFilesIntoDropdown();
            DropdownReselect.Attach(fileDropdown, ReloadSelected);
            AttachFileBrowser();
            SavedSettings.Register(this, SaveSettings);

            if (RestoreSavedModel())
                return;

            // (a model an events file includes is hidden from the list: picking
            // the events file brings it)
            int initialIndex = FileSelection.FindIndex(fileNames, DefaultModel);
            int hiddenIndex = initialIndex < 0 ? FileSelection.FindIndex(hiddenFileNames, DefaultModel) : -1;
            if (initialIndex != -1)
                filename = fileNames[initialIndex];
            else if (hiddenIndex != -1)
                filename = hiddenFileNames[hiddenIndex];
            else
            {
                ClearModel();
                return;
            }
            // Shown without notifying the dropdown, which would build the model a
            // second time.
            ShowCurrentSelection();
            LoadFile(chaseCompanion: true);
        }

        // ---- Saved settings ----
        // The model last loaded (or none) and how it was shown are remembered
        // between launches. A saved model with its own header.event_file brings
        // that event back with it; otherwise EventLoader restores the event file
        // that was loaded last time.
        private const string ModelFileKey = "model.file";
        private const string ExplodeKey = "model.explode";
        private const string CollidersKey = "model.colliders";
        private const string HiddenKey = "model.hidden";

        // True from startup until the saved model's settings are back, so the
        // defaults in between aren't recorded over them.
        protected bool restoringSettings = false;
        // Loads the restored model's own event file, once the model is back.
        private System.Action restoredCompanion;

        private void SaveSettings()
        {
            if (restoringSettings || loadingModel) return;

            SavedSettings.SetString(ModelFileKey, lastFilename ?? "");
            SavedSettings.SetFloat(ExplodeKey, explodeSlider.value);
            SavedSettings.SetBool(CollidersKey, collidersOn);
            SavedSettings.SetBool(HiddenKey, menagerieActive);
            SaveMoreSettings();
        }

        // Loads the model saved last time, if there is one and it still exists.
        // Returns false to fall back to the default model.
        private bool RestoreSavedModel()
        {
            if (!SavedSettings.TryGetString(ModelFileKey, out string saved))
                return false;

            if (string.IsNullOrEmpty(saved))
            {
                ClearModel();
                if (SettingsWithoutModel)
                    StartCoroutine(RestoreModelSettingsAfterLoad());
                return true;
            }

            string resolved = ResolveFileReference(saved);
            if (FileSelection.FindExact(fileNames, resolved) < 0 && FileSelection.FindExact(hiddenFileNames, resolved) < 0)
                return false;

            filename = resolved;
            lastFilename = resolved;
            ShowCurrentSelection();
            restoringSettings = true;
            buildSimModel(chaseCompanion: false);
            StartCoroutine(RestoreModelSettingsAfterLoad());
            return true;
        }

        private IEnumerator RestoreModelSettingsAfterLoad()
        {
            restoringSettings = true;

            // One frame first, so every Start (the camera's included) has run.
            yield return null;
            while (loadingModel)
                yield return null;

            if (!string.IsNullOrEmpty(lastFilename))
            {
                explodeSlider.value = Mathf.Clamp(SavedSettings.GetFloat(ExplodeKey, 1f), explodeSlider.minValue, explodeSlider.maxValue);
                if (SavedSettings.GetBool(CollidersKey, false) && !collidersOn) SetColliders(true);
                if (SavedSettings.GetBool(HiddenKey, false) && !menagerieActive) ToggleMenagerie();
            }
            RestoreMoreSettings();

            // The model's own event file (header.event_file) comes back with it,
            // over the event saved last time; loaded now that every Start has run.
            if (restoredCompanion != null)
            {
                restoredCompanion();
                restoredCompanion = null;
            }

            restoringSettings = false;
        }

        // ---- Returning from a tour ----
        // A tour swaps in its own model and fades components/lines, so the
        // model the user had (and how they had it set up) is saved when the tour
        // starts and rebuilt when it ends, instead of reloading the whole scene.
        private struct TourReturnState
        {
            public string loadedFile;   // "" if no model was loaded
            public float explode;
            public bool wireOn;
            public bool tagsActive;
            public bool collidersOn;
            public bool modelHidden;
            public bool figuresActive;
        }

        private TourReturnState? tourReturnState;
        private Coroutine tourLoadCoroutine;
        private Coroutine activateComponentsCoroutine;

        public void CaptureTourReturnState()
        {
            tourReturnState = new TourReturnState
            {
                // lastFilename is the model actually built (null once a missing
                // companion has emptied it); filename may only be a selection.
                loadedFile = lastFilename ?? "",
                explode = explodeSlider.value,
                wireOn = wireOn,
                tagsActive = tagsActive,
                collidersOn = collidersOn,
                modelHidden = menagerieActive,
                figuresActive = figures.activeSelf
            };
        }

        public void RestoreTourReturnState()
        {
            if (tourLoadCoroutine != null) { StopCoroutine(tourLoadCoroutine); tourLoadCoroutine = null; }
            PreparingTour = false;
            VirtueCore.Events.NameTagLabel.InTour = false;   // (the rebuild below makes the user's tags again)
            if (activateComponentsCoroutine != null) { StopCoroutine(activateComponentsCoroutine); activateComponentsCoroutine = null; }
            activatingComponents = false;

            if (!tourReturnState.HasValue)
                return;

            TourReturnState state = tourReturnState.Value;
            tourReturnState = null;
            StartCoroutine(RestoreTourReturnStateCoroutine(state));
        }

        private IEnumerator RestoreTourReturnStateCoroutine(TourReturnState state)
        {
            if (string.IsNullOrEmpty(state.loadedFile))
            {
                ClearModel();
            }
            else
            {
                // Rebuilt even when the tour used this same file, since the tour
                // faded its components and lines.
                filename = state.loadedFile;
                lastFilename = null;
                ShowCurrentSelection();
                LoadFile(chaseCompanion: false);

                while (loadingModel)
                    yield return null;

                // A rebuild starts with every toggle off and explode at 1, so
                // put back whatever the user had.
                explodeSlider.value = state.explode;
                if (state.wireOn) ToggleLines();
                if (state.collidersOn) SetColliders(true);
                if (state.modelHidden) ToggleMenagerie();
            }

            if (state.figuresActive != figures.activeSelf)
                ToggleFigures();
        }

        // A tour's model: true from LoadTourFile until the model is built and
        // its fade prepared, so the tour can show the model and its first event
        // together. TourProgress (0..1) is how far that has got.
        public bool PreparingTour { get; private set; }
        public float TourProgress { get; private set; }

        // tour: the tour being started, whose scenes' objects.name_tags say
        // which objects get name tags (null: none does).
        public void LoadTourFile(string newFilename, VirtueCore.Tours.TourFile tour = null)
        {
            // (so the tour's model is built with tags for only the objects its
            // scenes list, and the button's tags stay off)
            VirtueCore.Events.NameTagLabel.InTour = true;
            VirtueCore.Events.NameTagLabel.TourTags = tour != null && tour.HasNameTags;
            VirtueCore.Events.NameTagLabel.TourEventTags = tour != null && tour.HasEventNameTags;
            VirtueCore.Events.NameTagLabel.TourStaticTags = tour?.StaticTagFilter();
            PreparingTour = true;
            TourProgress = 0f;
            // (a second call replaces the first, rather than both running)
            if (tourLoadCoroutine != null) StopCoroutine(tourLoadCoroutine);
            tourLoadCoroutine = StartCoroutine(LoadTourFileCoroutine(newFilename));
        }

        private IEnumerator LoadTourFileCoroutine(string newFilename)
        {
            // Set filename and start loading the model. A tour manages its own
            // model/event pairing explicitly (per-scene), so don't chase this
            // model's header.event_file.
            filename = ResolveFileReference(newFilename);
            OnTourModelChosen();
            LoadFile(chaseCompanion: false);  // This should set loadingModel = true internally

            // Wait until loading is done
            while (loadingModel)
                yield return null;

            modelTextCache = detectorText.text;
            detectorText.text = "";


            // Alphas are written directly below, so the fade cache's recorded
            // values no longer hold; the next fade rebuilds it.
            componentFadeCache = null;

            // Immediately hide all components by setting their alpha to 0
            for (int i = 0; i < detectorParts.Count; i++)
            {
                Renderer renderer = detectorParts[i].GetComponent<Renderer>();
                if (renderer == null) continue;

                Color c = renderer.material.color;
                c.a = 0f;
                renderer.material.color = c;
            }
            if (!wireOn)
            {
                for (int i = 0; i < lineObjects.Count; i++)
                {

                    LineRenderer line = lineObjects[i].GetComponent<LineRenderer>();
                    if (line == null) continue;

                    // Set both start and end color alpha to 0
                    Color start = line.startColor;
                    Color end = line.endColor;
                    start.a = 0f;
                    end.a = 0f;
                    line.startColor = start;
                    line.endColor = end;
                    lineObjects[i].SetActive(lineObjects[i]);
                }
            }

            // If figures are active, toggle them off
            if (figures.activeSelf)
                ToggleFigures();

            // The fade's part lookups are built here, behind the loading bar,
            // rather than when the first scene starts (slow on phones, and the
            // event would start first).
            yield return ComponentFade.BuildCache(detectorParts, cache => componentFadeCache = cache, 8f,
                                                  f => TourProgress = 0.8f + 0.2f * f);
            PreparingTour = false;
        }


        // Fades to a tour scene's components. A newer call (the user skipping
        // ahead) replaces a fade still in progress; it starts from whatever
        // alphas that fade had reached, so nothing jumps.
        public void ActivateComponents(ModelSettings modelSettings) => ActivateComponents(modelSettings, DefaultFadeSeconds);

        // The fade between tour scenes' parts; seconds: a shorter one, for a
        // move too short for it (each fade at most half the move).
        public const float DefaultFadeSeconds = 0.5f;

        public void ActivateComponents(ModelSettings modelSettings, float seconds)
        {
            if (activateComponentsCoroutine != null) StopCoroutine(activateComponentsCoroutine);
            activatingComponents = true;
            activateComponentsCoroutine = StartCoroutine(ActivateComponentsCoroutine(modelSettings, seconds));
        }

        // Static objects built while their file's scenes are still loading,
        // where a scene may hold the camera or pick what shows: kept hidden
        // until the scene the file opens at has placed the camera and made
        // its picks, so they aren't seen whole from wherever the camera was.
        private GameObject heldModel;
        private bool activatingComponents;

        private void HoldModel(GameObject root)
        {
            heldModel = root;
            root.SetActive(false);
            StartCoroutine(ShowHeldModelWhenIdle(root));
        }

        // A file whose scenes directed the view is closing (the camera goes
        // back to the user's): its objects go out of sight until the next
        // file replaces them, or its scenes open on these same objects.
        public void HoldModel()
        {
            if (activeModel != null && heldModel == null && activeModel.activeSelf && !PreparingTour) HoldModel(activeModel);
        }

        // Shows the objects HoldModel hid (unless Hide Model has them hidden).
        public void ShowHeldModel()
        {
            if (heldModel == null) return;
            if (!menagerieActive) heldModel.SetActive(true);
            heldModel = null;
        }

        // (no scene came to show them -- the scenes' load failed or was
        // replaced: shown once nothing is loading any more)
        private IEnumerator ShowHeldModelWhenIdle(GameObject root)
        {
            int idle = 0;
            while (root != null && ReferenceEquals(heldModel, root))
            {
                bool busy = loadingModel || restoringSettings || activatingComponents || (eventLoader != null && eventLoader.loadingEvent);
                idle = busy ? 0 : idle + 1;
                if (idle > 3) { ShowHeldModel(); yield break; }
                yield return null;
            }
        }

        // Part lookups for ComponentFade, kept for the current model.
        private ComponentFade.Cache componentFadeCache;
        // The built objects a scene's picks were last applied to (null: none
        // since they were built, or a scene that picks nothing since).
        private GameObject sceneViewParts;

        private IEnumerator ActivateComponentsCoroutine(ModelSettings modelSettings, float seconds)
        {
            // Wait until model loading is done
            while (loadingModel)
                yield return null;

            // A scene that picks nothing shows the objects as they were
            // built: nothing to do, unless a scene before it left some out
            // of these same objects.
            if (modelSettings.plain && (sceneViewParts == null || !ReferenceEquals(sceneViewParts, activeModel)))
            {
                activatingComponents = false;
                ShowHeldModel();
                yield break;
            }
            sceneViewParts = modelSettings.plain ? null : activeModel;

            // (a scene shown at once -- the one a file opens at -- isn't
            // left showing every object while the lookups are made)
            if (componentFadeCache == null || !componentFadeCache.Matches(detectorParts))
                yield return ComponentFade.BuildCache(detectorParts, cache => componentFadeCache = cache,
                                                      seconds <= 0f ? 1000f : ComponentFade.DefaultFrameBudgetMs);

            bool activateAll = modelSettings.all_components;

            // Numbers are positions in the model file's components list, strings
            // are group labels (see PartLookup).
            var unknownGroups = new List<string>();
            HashSet<int> lineActiveSet = new HashSet<int>();
            PartLookup.ResolveInto(partLookup, modelSettings.lines_active, modelSettings.line_groups,
                                   modelSettings.legacyNumbering, lineActiveSet, unknownGroups);

            OnTourSceneStarting();

            HashSet<int> selected = null;
            if (!activateAll && modelSettings.HasComponents)
            {
                selected = new HashSet<int>();
                PartLookup.ResolveInto(partLookup, modelSettings.components, modelSettings.component_groups,
                                       modelSettings.legacyNumbering, selected, unknownGroups);
            }
            // (the labels objects.show picks by their own tags, of objects shown)
            HashSet<int> tagSet = new HashSet<int>();
            PartLookup.ResolveLabels(partLookup, modelSettings.component_groups, tagSet);
            // (a world's scene: labels forced on, and lines forced off, by its overrides)
            HashSet<int> forcedSet = new HashSet<int>();
            if (modelSettings.label_groups.Count > 0) PartLookup.ResolveLabels(partLookup, modelSettings.label_groups, forcedSet);
            HashSet<int> lineOffSet = new HashSet<int>();
            if (modelSettings.line_off_groups.Count > 0)
                PartLookup.ResolveInto(partLookup, null, modelSettings.line_off_groups, false, lineOffSet, unknownGroups);
            bool linesByButton = modelSettings.linesFollowButton && wireOn;
            bool wireAll = modelSettings.line_groups.Count == 0 && (modelSettings.lines_active == null || modelSettings.lines_active.Count == 0);
            if (unknownGroups.Count > 0)
                UnityEngine.Debug.LogWarning("Tour scene names groups the model doesn't have: " + string.Join(", ", unknownGroups));

            // The resolved numbers are pieces (file objects): a part is shown if
            // any of its pieces is; a field part's pieces each fade on their
            // own inside it (PieceStates), at the same time as the parts.
            int count = detectorParts.Count;
            var partSelected = new bool[count];
            var partLines = new bool[count];
            Dictionary<int, float[]> pieceTargets = null;
            var tagged = new HashSet<Components>();   // (the objects whose tags show: listed and shown)
            var forcedTags = new HashSet<Components>();
            if (partLookup != null)
            {
                var slots = new Dictionary<int, int>();   // field part: how many pieces its mesh holds
                for (int p = 0; p < partLookup.PieceCount; p++)
                    if (partLookup.PieceSlots[p] >= 0)
                        slots[partLookup.PieceParts[p]] = Math.Max(slots.TryGetValue(partLookup.PieceParts[p], out int s) ? s : 0, partLookup.PieceSlots[p] + 1);
                for (int p = 0; p < partLookup.PieceCount; p++)
                {
                    int part = partLookup.PieceParts[p], slot = partLookup.PieceSlots[p];
                    if (part < 0 || part >= count) continue;
                    bool on = activateAll || (selected != null && selected.Contains(p));
                    if (on) partSelected[part] = true;
                    // (edges the file asks for, Components.wire 1: on, or where
                    // the scene's "show" picks -- its outline list -- those it picks)
                    bool wired = wireAll && partLookup.PieceSources[p] != null && partLookup.PieceSources[p].wire > 0;
                    if (on && (lineActiveSet.Contains(p) || wired || linesByButton && !lineOffSet.Contains(p))) partLines[part] = true;
                    if (on && tagSet.Contains(p) && partLookup.PieceSources[p] != null) tagged.Add(partLookup.PieceSources[p]);
                    if (on && forcedSet.Contains(p) && partLookup.PieceSources[p] != null) forcedTags.Add(partLookup.PieceSources[p]);
                    if (slot < 0) continue;
                    pieceTargets ??= new Dictionary<int, float[]>();
                    if (!pieceTargets.TryGetValue(part, out float[] targets))
                        pieceTargets[part] = targets = new float[slots[part]];
                    if (slot < targets.Length) targets[slot] = on ? 1f : 0f;
                }
            }
            else
                for (int i = 0; i < count; i++)
                {
                    partSelected[i] = activateAll || (selected != null && selected.Contains(i));
                    partLines[i] = partSelected[i] && (lineActiveSet.Contains(i) || linesByButton && !lineOffSet.Contains(i));
                }

            // Where each part (and its lines) should end up.
            float[] meshTargets = new float[count];
            float[] lineTargets = new float[count];
            for (int i = 0; i < count; i++)
            {
                meshTargets[i] = partSelected[i] && i < detectorPartAlphas.Count ? detectorPartAlphas[i] : 0f;
                lineTargets[i] = partLines[i] ? 1f : 0f;
            }
            if (pieceTargets != null)
                foreach (var kv in pieceTargets)
                    if (detectorParts[kv.Key] != null)
                        VirtueCore.Models.PieceStates.For(detectorParts[kv.Key], kv.Value.Length).FadeTo(kv.Value, seconds);

            // The scene's name tags: those of the objects it lists and shows
            // (only listed objects have tags in a tour: NameTagLabel.TourStaticTags),
            // fading in and out with the parts and lines.
            VirtueCore.Events.ModelNameTag.TourFadeSeconds = seconds;
            VirtueCore.Events.ModelNameTag.SceneFadeSeconds = seconds;
            for (int i = 0; i < nameTagObjects.Count; i++)
                if (nameTagObjects[i] != null && nameTagObjects[i].TryGetComponent(out VirtueCore.Events.ModelNameTag tag))
                {
                    tag.TourOn = tag.Source != null && tagged.Contains(tag.Source);
                    tag.TourForced = tag.Source != null && forcedTags.Contains(tag.Source);
                }

            // (3D model objects have no renderer of their own to fade: shown
            // or hidden whole)
            for (int i = 0; i < count; i++)
                if (detectorParts[i] != null && detectorParts[i].TryGetComponent(out VirtueCore.Models.ModelObject _))
                    detectorParts[i].SetActive(partSelected[i]);

            // Spread over frames within a budget, so a scene that changes many
            // parts doesn't stall the camera moving to it.
            yield return ComponentFade.Fade(componentFadeCache, meshTargets, lineTargets, seconds);
            // (the scene a file opens at: its picks made, the objects show)
            activatingComponents = false;
            ShowHeldModel();
            // (the fade over: the Show Text button's tags show and hide at once)
            if (seconds > 0f) yield return new WaitForSeconds(seconds);
            VirtueCore.Events.ModelNameTag.SceneFadeSeconds = 0f;
        }


        // The model cut open, to see inside (VirtueCore.Models.Cutaway): each
        // press the next cut (side, top, none).
        public void ToggleCutaway()
        {
            VirtueCore.Models.Cutaway.Cycle(activeModel != null ? activeModel.transform : null, Camera.main);
        }

        public void ToggleFigures()
        {
            figures.SetActive(!figures.activeSelf);
            if (figureText != null) figureText.text = figures.activeSelf ? "Hide Figures" : "Show Figures";
        }

        private void AddFigure(string resource, Vector3 localPosition)
        {
            if (figures == null || figures.transform.Find(System.IO.Path.GetFileName(resource)) != null) return;
            GameObject prefab = Resources.Load<GameObject>(resource);
            if (prefab == null) return;
            GameObject figure = Instantiate(prefab, figures.transform, false);
            figure.name = System.IO.Path.GetFileName(resource);
            figure.transform.localPosition = localPosition;
            figure.transform.localRotation = Quaternion.identity;
        }

        // ---- FBX callbacks (from the edition's LoadFbx) ----

        protected void FbxProgress(float progress, int token)
        {
            if (token != modelLoadToken) return;

            if (PreparingTour) { TourProgress = 0.8f * Mathf.Clamp01(progress); return; }

            if (progress < 1f)
            {
                // Display the loading progress rounded to the nearest integer
                if (errorText != null)
                {
                    errorText.text = $"Loading model: {Math.Round(progress * 100)}%";
                }
            }
            else
            {
                // Clear the error text once loading is complete
                if (errorText != null)
                {
                    errorText.text = "";
                }
            }
        }

        protected void FbxError(string message, int token)
        {
            if (token != modelLoadToken) return;
            errorText.text = $"Error: {message}";
        }

        protected void FbxLoaded(GameObject root, int token)
        {
            if (token != modelLoadToken)
            {
                // A newer model selection has since started -- this load was
                // effectively aborted. Discard what it built instead of adding
                // it on top of whatever superseded it.
                if (root != null)
                    Destroy(root);
                return;
            }

            explodeSlider.value = 1f;
            WorldOrigin.Register(root.transform, WorldOrigin.ToWorld(root.transform.position));
            TagNthLevelChildren(root, "Detector", 2);
            TagNthLevelChildren(root, "Detector", 1);
            root.SetActive(false);
            detectorParts.Add(root);
            activeModel = root;
            loadingModel = false;
        }

        protected void FbxMaterialsLoaded(GameObject root, int token)
        {
            if (token != modelLoadToken) return;

            // Lit by the scene's lights (the "Accept Light" layer, VIRTUE's lit
            // materials: ModelFiles.Light), then shown.
            ModelFiles.Orient(root, filename);
            ModelFiles.Light(root, Color.white, filename);
            root.SetActive(true);
            root.tag = "Detector";
            // An opened 3D model is solid: it hides the events behind it.
            VirtueCore.Shared.SolidModel.Mark(root);
        }

        private void TagNthLevelChildren(GameObject parent, string tag, int level)
        {
            try
            {
                TagChildrenAtLevel(parent.transform, tag, level, 0);
            }
            catch { }
        }

        private void TagChildrenAtLevel(Transform parent, string tag, int targetLevel, int currentLevel)
        {
            if (currentLevel == targetLevel)
            {
                // Tag all children at the target level
                foreach (Transform child in parent)
                {
                    if (child.childCount > 0)
                    {
                        // Tag the child if it has children
                        child.gameObject.tag = tag;
                    }
                }
            }
            else
            {
                // Recursively check deeper levels
                foreach (Transform child in parent)
                {
                    TagChildrenAtLevel(child, tag, targetLevel, currentLevel + 1);
                }
            }
        }

        // Hide Model: the model, and the still objects of the events
        // (VirtueCore.Models.EventModel).
        public void ToggleMenagerie()
        {
            if (activeModel == null && !VirtueCore.Models.EventModel.Any)
                return;

            // (objects held back until their file's scenes open, HoldModel:
            // the button's state is kept and applied when they show)
            bool held = activeModel != null && ReferenceEquals(heldModel, activeModel);
            bool newState = held ? menagerieActive : activeModel != null ? !activeModel.activeSelf : VirtueCore.Models.EventModel.Hidden;
            if (activeModel != null && !held) activeModel.SetActive(newState);
            VirtueCore.Models.EventModel.SetHidden(!newState);

            menagerieActive = !newState;
            modelText.text = newState ? "Hide Model" : "Show Model";
        }

        // Kept as a genuine zero-parameter method (not a default-value overload)
        // because it's wired directly to UI Button.onClick in the scene, and
        // Unity's persistent-call resolver only binds to an exact-arity match --
        // a default parameter here would silently break that binding.
        public void LoadFile()
        {
            LoadFile(true);
        }

        // chaseCompanion controls whether a successfully-loaded model's own
        // header.event_file gets auto-loaded afterward. Direct/manual loads
        // (via the parameterless LoadFile() above) chase it; companion loads
        // triggered the other way (LoadModelFile, below) and tour loads don't,
        // so the two headers can never chase each other in a loop and the file
        // the user actually selected always wins.
        private void LoadFile(bool chaseCompanion)
        {

            if (!String.Equals(filename, lastFilename))
            {
                explodeSlider.value = 1f;
                lastSliderValue = 1f;
                lastFilename = filename;
                buildSimModel(chaseCompanion);

            }
        }

        // Whether LoadModelFile would find the file (listed or hidden).
        public bool HasModelFile(string name) =>
            FileSelection.FindIndex(fileNames, name) >= 0 || FileSelection.FindIndex(hiddenFileNames, name) >= 0;

        // For external callers (e.g. EventLoader.cs, when an event file's own
        // header.model_file names a model) that just want a named model built
        // normally -- unlike LoadTourFile(), this does not hide components
        // afterward for a tour-style reveal. This model's own header.event_file
        // (if any) is not chased, since the event file that led here already
        // takes precedence.
        //
        // The model dropdown is switched to the loaded file. If the reference
        // doesn't match any available model, the previous model is cleared and
        // the model is left empty (dropdown blank) instead of loading anything.
        public void LoadModelFile(string newFilename)
        {
            int index = FileSelection.FindIndex(fileNames, newFilename);
            // (a scene just added through the event list: listed here too once
            // the list is read again)
            if (index < 0 && ListsAddedFiles && Path.IsPathRooted(newFilename ?? "") && FileSelection.FindIndex(hiddenFileNames, newFilename) < 0)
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
                    ClearMissingModel(newFilename);
                    return;
                }
                filename = hiddenFileNames[hiddenIndex];
            }

            ShowCurrentSelection();
            LoadFile(chaseCompanion: false);
        }

        // As LoadModelFile, but builds the file again even if it's the one
        // already loaded (an event file reopened from the list reads its
        // static objects from disk again too).
        public void ReloadModelFile(string newFilename)
        {
            lastFilename = null;
            LoadModelFile(newFilename);
        }

        // Shows the current model in the dropdown: its entry if listed, its
        // name (without adding an entry) if it's a hidden file, or blank.
        protected void ShowCurrentSelection()
        {
            int index = FileSelection.FindExact(fileNames, filename);
            if (index < 0 && FileSelection.FindExact(hiddenFileNames, filename) >= 0)
                FileSelection.ShowUnlisted(fileDropdown, LabelOf(filename));
            else
                FileSelection.ShowSelection(fileDropdown, index);
        }

        // The full path of list entry `index` (null for a model placed in the
        // scene rather than read from a file).
        public string FullPathOf(int index)
        {
            if (index < 0 || index >= fileNames.Count || objectIndexes.Contains(index)) return null;
            return FullPath(fileNames[index]);
        }

        // The one-tree layout (SceneFiles): every scene file, 3D model files
        // (ModelFiles), and pictures (ImageFiles), each opened as a world of
        // that one image.
        private static bool Listed(string file) =>
            SceneFiles.IsScenePath(file) || ModelFiles.IsModelPath(file) || ImageFiles.IsImagePath(file);

        // The list entry a file reference points to -- a bare name, a path
        // relative to Models (files can be in subfolders), or an absolute path
        // inside Models -- including hidden files. Unchanged if nothing matches.
        private string ResolveFileReference(string reference)
        {
            string relative = FileListing.ToRelative(ModelsFolder, reference);

            int index = FileSelection.FindIndex(fileNames, relative);
            if (index >= 0) return fileNames[index];

            index = FileSelection.FindIndex(hiddenFileNames, relative);
            if (index >= 0) return hiddenFileNames[index];

            return reference;
        }

        // Empties the scene of the current model and its title text, for a
        // companion reference that points to a model that doesn't exist.
        private void ClearMissingModel(string missingFilename)
        {
            UnityEngine.Debug.LogWarning($"Model file \"{missingFilename}\" not found -- leaving the model empty.");
            ClearModel();
        }

        // Empties the scene of the current model and its title text, leaving
        // nothing loaded and the dropdown blank.
        private void ClearModel()
        {
            // Invalidates any FBX load still in flight, same as buildSimModel.
            modelLoadToken++;
            ResetModelState();
            loadingModel = false;
            ModelChanged?.Invoke();

            detectorText.text = "";
            detectorPartAlphas.Clear();
            if (errorText != null && errorText.text.StartsWith("Loading model"))
                errorText.text = "";

            explodeSlider.value = 1f;
            lastSliderValue = 1f;

            // Cleared rather than left at the previous file, so selecting any
            // dropdown entry afterward -- including the one that was loaded
            // before -- actually loads it.
            filename = "";
            lastFilename = null;
            FileSelection.ShowSelection(fileDropdown, -1);
        }

        // The container the current JSON model's parts were moved under.
        private GameObject jsonModelRoot;

        public void ResetModelState()
        {
            VirtueCore.Models.Cutaway.Clear(activeModel != null ? activeModel.transform : null);
            OnModelReset();
            activeModel = null;
            heldModel = null;
            loadingModel = true;
            wireText.text = "Show Wireframe";
            wireOn = false;

            // Deactivate all name tags
            for (int i = 0; i < nameTagObjects.Count; i++)
            {
                nameTagObjects[i].SetActive(false);
            }
            nameText.text = "Show Text";
            tagsActive = false;
            collidersOn = false;
            modelText.text = "Hide Model";
            menagerieActive = false;
            // (the events' still objects follow the buttons, shown and unwired)
            VirtueCore.Models.EventModel.SetHidden(false);
            VirtueCore.Models.EventModel.SetWire(false);

            // Deactivate all models under the "Models" parent
            GameObject modelsParent = GameObject.Find("Models");
            if (modelsParent != null)
            {
                foreach (Transform child in modelsParent.transform)
                {
                    child.gameObject.SetActive(false);
                }
            }

            // Find and deactivate all objects tagged "Detector" that are not part of the "Models" root
            // (by tag, not through every object: an event file can have hundreds
            // of thousands)
            GameObject[] allObjects = GameObject.FindGameObjectsWithTag("Detector");
            List<GameObject> detectorObjects = new List<GameObject>();
            foreach (var obj in allObjects)
            {
                if ((obj.transform.parent == null || obj.transform.root.name != "Models"))
                {
                    detectorObjects.Add(obj);
                }
            }

            GameObject[] components = detectorObjects.ToArray();

            // FindGameObjectsWithTag above only returns active objects, so a model
            // hidden with Hide Model (or an FBX still waiting for its materials)
            // would be left in memory. Destroy everything this model owns, active
            // or not; never the scene's own models under "Models".
            foreach (GameObject part in detectorParts)
            {
                if (part != null && part.transform.root.name != "Models")
                    Destroy(part);
            }
            if (jsonModelRoot != null)
            {
                Destroy(jsonModelRoot);
                jsonModelRoot = null;
            }

            // Clear and destroy any detector components
            detectorParts = new List<GameObject>();
            partLookup = null;
            Tokens = new List<Vector3>();
            FinishText = "";
            EventFile = "";
            lineObjects = new List<GameObject>();
            pivots = new List<GameObject>();
            for (int i = 0; i < components.Length; i++)
            {
                Destroy(components[i]);
            }

            menagerieActive = false;

            // Destroy any remaining name tags
            for (int i = 0; i < nameTagObjects.Count; i++)
            {
                Destroy(nameTagObjects[i]);
            }
            nameTagObjects = new List<GameObject>();
            tagsActive = false;

            // The destroyed parts' materials and meshes aren't freed with them.
            AssetCleanup.UnloadUnusedSoon(this);
        }

        public void buildSimModel(bool chaseCompanion = true)
        {
            ResetModelState();

            // See modelLoadToken's declaration -- this makes the FBX branch's
            // async callbacks able to detect a since-superseded load.
            modelLoadToken++;
            int myToken = modelLoadToken;
            bool startedAsyncLoad = false;

            int selectedIndex = fileDropdown.value;

            string filePath = FullPath(filename);

            try
            {
                string fileExtension = Path.GetExtension(filePath).ToLower();

                // ================= JSON MODEL =================
                if (fileExtension == ".json" || ImageFiles.IsImagePath(filePath))
                {
                    // Read and parsed on another thread, under the loading bar
                    // (a large file used to stall the app with no sign of it).
                    StartCoroutine(LoadJsonModel(filePath, chaseCompanion, myToken));
                    startedAsyncLoad = true;
                }

                // ================= SCENE MODEL =================
                else if (objectIndexes.Contains(selectedIndex))
                {
                    GameObject modelsParent = GameObject.Find("Models");

                    if (modelsParent != null)
                    {
                        // By name: an edition may sort the scene's models in
                        // among the files, so list positions needn't follow
                        // child order.
                        Transform selectedObject = null;
                        foreach (Transform child in modelsParent.transform)
                            if (child.name == fileNames[selectedIndex]) { selectedObject = child; break; }

                        if (selectedObject != null)
                        {
                            selectedObject.gameObject.SetActive(true);
                            detectorText.text = selectedObject.name;

                            try
                            {
                                TagChildrenAtLevel(selectedObject.transform, "Detector", 1, 0);
                            }
                            catch { }

                            activeModel = selectedObject.gameObject;
                            OnSceneModelShown(activeModel, chaseCompanion);
                        }
                    }
                }

                // ================= 3D MODEL FILE (ModelFiles) =================
                else
                {
                    detectorText.text = Path.GetFileNameWithoutExtension(filename);
                    detectorPartAlphas.Clear();

                    LoadFbx(filePath, myToken);
                    startedAsyncLoad = true;
                    // activeModel is assigned in FbxLoaded()
                }
            }
            catch (Exception ex)
            {
                errorText.text = "Error loading world file: " + ex.Message;
                UnityEngine.Debug.LogError(errorText.text);
            }

            // The FBX branch is still running its async load -- FbxLoaded/FbxError
            // (if not superseded by then) will clear loadingModel when it
            // actually finishes, rather than the near-instant false this line
            // used to set right after merely kicking the load off.
            if (!startedAsyncLoad)
            {
                loadingModel = false;
            }
            ModelChanged?.Invoke();
        }

        // A JSON model's file read and parsed off the main thread (plain C#:
        // the file, MiniJson, the scene translation, JsonUtility, as the event
        // loader does), then built here. A newer load (token) supersedes it.
        private IEnumerator LoadJsonModel(string filePath, bool chaseCompanion, int token)
        {
            // (in a tour, TourMaker's bar covers the whole load)
            LoadingBar bar = PreparingTour ? null : LoadingBar.For(errorText);
            if (!EventsLoading()) bar?.Show("Loading files", -1f);

            // From disk, or from memory for a locked file that's open but not
            // written out (MemoryFiles, the platformer's level).
            var reading = System.Threading.Tasks.Task.Run(() =>
            {
                // (a picture: a world of that one image, ImageFiles.WorldFor)
                string text = ImageFiles.IsImagePath(filePath) ? ImageFiles.WorldFor(filePath) : MemoryFiles.ReadAllText(filePath);
                return (text, ModelFile.FromJson(text, filePath));
            });
            // (the event side may have its own load under the same bar)
            bool EventsLoading() => eventLoader != null && eventLoader.loadingEvent;
            while (!reading.IsCompleted)
            {
                yield return null;
                // Replaced: the bar is the newer load's now, unless nothing replaced
                // it (the model cleared).
                if (token != modelLoadToken) { if (bar != null && !loadingModel && !EventsLoading()) bar.Hide(); yield break; }
            }
            LoadingBar.Mark("model read");
            // (one frame with the bar full-width before the build's own frame;
            // unless the events are loading: the bar shows theirs, still to come)
            if (!EventsLoading()) bar?.Show("Loading files", 1f);
            yield return null;
            if (token != modelLoadToken) { if (bar != null && !loadingModel && !EventsLoading()) bar.Hide(); yield break; }

            try
            {
                if (reading.IsFaulted)
                    throw reading.Exception.InnerException ?? reading.Exception;
                BuildJsonModel(reading.Result.text, reading.Result.Item2, chaseCompanion);
                LoadingBar.Mark("model built");
            }
            catch (Exception ex)
            {
                errorText.text = "Error loading world file: " + ex.Message;
                UnityEngine.Debug.LogError(errorText.text);
            }
            // (its 3D models arrive later, TriLib loading them on its own
            // threads: still under the bar, and still loading, until they do)
            while (ModelFiles.Pending > 0 && token == modelLoadToken)
            {
                if (!EventsLoading()) bar?.Show("Loading 3D models", -1f);
                yield return null;
            }
            if (token != modelLoadToken) { if (bar != null && !loadingModel && !EventsLoading()) bar.Hide(); yield break; }
            if (bar != null && !EventsLoading()) bar.Hide();
            loadingModel = false;
            ModelChanged?.Invoke();
        }

        // Builds a JSON model from its text (path: the file's full path, for
        // its includes). Throws on a file it can't read.
        protected void BuildJsonModel(string text, string filePath, bool chaseCompanion) =>
            BuildJsonModel(text, ModelFile.FromJson(text, filePath), chaseCompanion);

        // Builds a JSON model already parsed (componentListWrapper) from text.
        protected void BuildJsonModel(string text, ComponentListWrapper componentListWrapper, bool chaseCompanion)
        {
            fileContents = text;

            string version = componentListWrapper.header.version;

            if (VersionCheck.IsCompatible(version, targetVersion, compatibleVersions))
            {
                string modelTitle = LegacyField.Resolve(componentListWrapper.header.title, componentListWrapper.header.detector);
                detectorText.text = modelTitle;

                // A unit name VIRTUE doesn't know counts as meters (and is
                // shown as given); EventHeaderMath lists the known ones.
                VirtueCore.Events.EventHeaderMath.TryLengthUnitToMetres(componentListWrapper.header.length_unit, out double metresPerUnit);
                scale = (float)metresPerUnit;

                scale *= componentListWrapper.header.scale;

                // The grids and figures follow the model's unit and scale (or, if it
                // gives neither, the event file's).
                VirtueCore.Models.ModelScale.FromModel(scale, componentListWrapper.header.length_unit, componentListWrapper.header.units_given);

                // (a scene with moving objects: its own event side)
                string companion = componentListWrapper.header.scene_moving ? filename : componentListWrapper.header.event_file;
                if ((chaseCompanion || restoringSettings) && !string.IsNullOrEmpty(companion) && eventLoader != null)
                {
                    // A level (a model with tokens): its event file is the
                    // fireworks, played one by one as tokens are collected --
                    // loaded quietly (no autoplay, no info line, no clock).
                    bool level = componentListWrapper.components != null && componentListWrapper.components.Any(
                        c => c != null && c.type != null && c.type.Trim().Equals("token", System.StringComparison.OrdinalIgnoreCase));
                    System.Action loadCompanion = () =>
                    {
                        if (level) eventLoader.LoadEventFileQuiet(companion);
                        else eventLoader.LoadEventFile(companion);
                    };
                    if (restoringSettings)
                        restoredCompanion = loadCompanion;
                    else
                        loadCompanion();
                }

                var sortedComponents = componentListWrapper.components
                    .OrderBy(c => c.index == -1 && !c.draw_order_given ? int.MaxValue : c.index)
                    .ToList();

                ComponentsBuildResult buildResult = ModelGeometry.BuildComponents(sortedComponents, scale, lineThickness, collidersOn);
                partLookup = new PartLookup(buildResult.Pieces, componentListWrapper.components.Length);
                // Components the file described but that couldn't be built (e.g. a
                // hexahedron without 8 valid vertices) -- shown so the file's author
                // sees them; Escape or a click clears the message.
                if (buildResult.Warnings.Count > 0)
                    errorText.text = string.Join("\n", buildResult.Warnings);
                detectorParts.AddRange(buildResult.DetectorParts);
                lineObjects.AddRange(buildResult.LineObjects);
                nameTagObjects.AddRange(buildResult.NameTagObjects);
                pivots.AddRange(buildResult.Pivots);
                Tokens = buildResult.Tokens;
                FinishText = componentListWrapper.header.finish_text ?? "";
                EventFile = componentListWrapper.header.event_file ?? "";

                // Store original alpha values for tour mode
                detectorPartAlphas.Clear();

                foreach (GameObject go in detectorParts)
                {
                    Renderer renderer = go.GetComponent<Renderer>();

                    if (renderer != null)
                        detectorPartAlphas.Add(renderer.material.color.a);
                    else
                        detectorPartAlphas.Add(0f);
                }

                // Create a parent object for hiding/showing the entire model.
                // IMPORTANT: detectorParts is left unchanged so tour mode still
                // has access to every individual detector component.
                GameObject jsonRoot = new GameObject(modelTitle);
                jsonModelRoot = jsonRoot;

                foreach (GameObject part in detectorParts)
                {
                    part.transform.SetParent(jsonRoot.transform, true);
                }
                // (the name tags beside them, which follow their parts: ModelNameTag)
                foreach (GameObject pivot in buildResult.Pivots)
                    if (pivot != null) pivot.transform.SetParent(jsonRoot.transform, true);
                // The parts keep their data-space places as local
                // positions; the root follows the floating origin
                // (WorldOrigin), at -Offset while a far tour scene shows.
                WorldOrigin.Register(jsonRoot.transform, Vector3.zero);

                activeModel = jsonRoot;
                OnJsonModelBuilt();
                // (a scene already waiting to make its picks of these, or
                // scenes still loading that may direct the view)
                if (!PreparingTour && (activatingComponents || eventLoader != null && eventLoader.ScenesMayHoldView)) HoldModel(jsonRoot);
            }
            else
            {
                errorText.text = "Model JSON file is not version " + targetVersion + ".";
                UnityEngine.Debug.LogError(errorText.text);
            }
        }


        protected virtual void Update()
        {
            // Name tags face the camera -- only worth doing while they're shown
            // (a large model has thousands of them).
            // Name tags (model and event) have one switch, NameTagLabel.Shown:
            // the model's are shown or hidden to match, once it's built (in
            // tours, each scene's objects.name_tags instead: NameTagLabel.Visible,
            // ModelNameTag.TourOn).
            if (!loadingModel && tagsActive != VirtueCore.Events.NameTagLabel.Visible)
                ApplyTagsToggle();

            if (!tagsActive || Camera.main == null)
                return;

            Quaternion cameraRotation = Camera.main.transform.rotation;
            for (int i = 0; i < pivots.Count; i++)
            {
                pivots[i].transform.rotation = cameraRotation;

            }
        }

        protected virtual void LoadFilesIntoDropdown()
        {
            string path = ModelsFolder;
            if (!Directory.Exists(path))
            {
                errorText.text = "StreamingAssets not found.";
                return;
            }

            // Clear existing options and populate new ones
            fileDropdown.ClearOptions();
            fileNames.Clear();
            displayNames.Clear();
            hiddenFileNames.Clear();
            objectIndexes.Clear();

            // The scene's own models (children of "Models")
            GameObject modelsParent = GameObject.Find("Models");
            if (modelsParent != null)
            {
                foreach (Transform child in modelsParent.transform)
                {
                    string childName = child.gameObject.name;
                    fileNames.Add(childName);
                    displayNames.Add(childName);
                    objectIndexes.Add(displayNames.Count - 1); // Track 3D object index
                }
            }
            else
            {
                UnityEngine.Debug.LogWarning("Models GameObject not found in the scene.");
            }

            // All accepted files in Models and its subfolders, as paths relative
            // to Models ("LHC/ATLAS.json"; top-level files keep plain names),
            // then those in the user's data folder's Models, by full path (see
            // UserDataFolder).
            foreach (UserDataFolder.Entry entry in UserDataFolder.List(path, "", Listed))
            {
                if (entry.Hidden)
                {
                    hiddenFileNames.Add(entry.Name);
                    continue;
                }

                fileNames.Add(entry.Name); // Store for selection handling
                displayNames.Add(entry.Label); // "LHC/ATLAS"
            }

            // Add file names to the dropdown
            fileDropdown.AddOptions(displayNames);
        }

        // Re-reads the model list from disk (PauseMenu calls this whenever the
        // menu opens), so files added or removed while the app is running show
        // up. The dropdown keeps showing the current model, or goes blank if its
        // file no longer exists. Nothing is loaded or unloaded.
        public virtual void RefreshFileList()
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

        // Picking the model that's already selected reloads it (LoadFile on its
        // own skips a file that's already loaded).
        protected void ReloadSelected(int index)
        {
            OnFileSelected(index);
            lastFilename = null;
            LoadFile();
        }

        // Every edge of the static objects on or off. No menu button and not
        // saved: scenes pick the edges they show (their outlines); the
        // platformer turns them all on for its tokens.
        public void ToggleLines()
        {
            for (int i = 0; i < lineObjects.Count; i++)
            {
                lineObjects[i].SetActive(!lineObjects[i].activeSelf);
            }
            // (changed outside a scene's fade: its lookups are read again)
            componentFadeCache = null;
            if (wireOn)
            {
                if (wireText != null) wireText.text = "Show Wireframe";
                wireOn = false;
            }
            else
            {
                if (wireText != null) wireText.text = "Hide Wireframe";
                wireOn = true;
            }
            VirtueCore.Models.EventModel.SetWire(wireOn);
        }

        // The model menu's name tag button: the switch for all name tags, model
        // and event (Update shows or hides the model's to match).
        public void ToggleTags() => VirtueCore.Events.NameTagLabel.Shown = !VirtueCore.Events.NameTagLabel.Shown;

        private void ApplyTagsToggle()
        {
            if (tagsActive)
            {
                for (int i = 0; i < nameTagObjects.Count; i++)
                {
                    nameTagObjects[i].SetActive(false);
                }
                nameText.text = "Show Text";
            }
            else
            {
                for (int i = 0; i < nameTagObjects.Count; i++)
                {
                    nameTagObjects[i].SetActive(true);
                }
                nameText.text = "Hide Text";
            }
            tagsActive = !tagsActive;
        }

        public void Explode(float newValue)
        {
            GameObject[] detectorParts = GameObject.FindGameObjectsWithTag("Detector");

            for (int i = 0; i < detectorParts.Length; i++)
            {
                Vector3 lastPosition = WorldOrigin.ToWorld(detectorParts[i].transform.position);   // (data space)
                detectorParts[i].transform.localPosition = new Vector3((lastPosition.x / lastSliderValue) * newValue, (lastPosition.y / lastSliderValue) * newValue, (lastPosition.z / lastSliderValue) * newValue);
                // A glow field stays at the middle; its glows spread instead.
                ModelGeometry.SpreadGlowField(detectorParts[i], newValue);

            }
            lastSliderValue = newValue;
            VirtueCore.Models.EventModel.Expand(newValue);
        }

        // Called by the Enable/Disable Gravity button, just before it toggles
        // gravity: the colliders go on when gravity is about to go on, and off
        // when it's about to go off. (A plain toggle could fall out of step --
        // after gravity went off some other way, or the platformer turned the
        // colliders on -- and then enabling gravity turned them off.) With
        // gravity on, any model is solid to walk on, which is also how a model
        // with tokens (a platformer level) is played.
        public void ToggleColliders()
        {
            bool? gravityOn = PlayerGravityOn;
            SetColliders(gravityOn.HasValue ? !gravityOn.Value : !collidersOn);
        }

        public void SetColliders(bool on)
        {
            foreach (var obj in GameObject.FindGameObjectsWithTag("Detector"))
            {
                // (a line field's rods: built now, dropped when off)
                VirtueCore.Models.ModelGeometry.SetFieldColliders(obj, on);
                Collider collider = obj.GetComponent<Collider>();
                if (collider != null)
                    collider.enabled = on;
            }
            collidersOn = on;
        }

        public void OffColliders()
        {
            GameObject[] components = GameObject.FindGameObjectsWithTag("Detector");
            foreach (var obj in components)
            {
                VirtueCore.Models.ModelGeometry.SetFieldColliders(obj, false);
                Collider collider = obj.GetComponent<Collider>();
                if (collider != null)
                {
                    collider.enabled = false;  // Toggle collider state
                }
            }
            collidersOn = false;
        }
    }
}
