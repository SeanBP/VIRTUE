using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using System;
using System.IO;
using UnityEngine.UI;
using System.Collections.Specialized;
using System.Diagnostics;
using TMPro;
using static System.Net.Mime.MediaTypeNames;
using System.Linq;
using TriLibCore;
using TriLibCore.General;
using TriLibCore.Mappers;
using TriLibCore.Utils;
using UnityEngine.Networking;
using UnityEngine.Android;
using VirtueCore.Models;
using VirtueCore.Tours;
using VirtueCore.Shared;
#pragma warning disable 0618

public class ComponentMaker : MonoBehaviour
{
    private bool menagerieActive = false;
    public UnityEngine.UI.Text errorText;

    // (by path in the one-tree layout: TreeFiles)
    // (the same scene as EventLoader's default: one scene at a time)
    private const string DefaultModel = "Particle Physics/BNL/EIC/ePIC Events.vscene.json";
    private string filename = DefaultModel;
    private string lastFilename = null;
    private StreamReader source;
    private string fileContents;
    private List<GameObject> nameTagObjects = new List<GameObject>();  // Stores references to name tags
    private List<GameObject> detectorParts = new List<GameObject>();
    // Maps a tour's part numbers and group labels to detectorParts (JSON
    // models only; null otherwise).
    private PartLookup partLookup;
    private List<GameObject> lineObjects = new List<GameObject>();
    private List<GameObject> pivots = new List<GameObject>();
    private bool tagsActive = false;
    private float scale = 1.0f;
    private float lineThickness = 0.01f;
    public UnityEngine.UI.Text detectorText;
    private string targetVersion = VirtueCore.Shared.FileFormat.Version;
    // Only format FileFormat.Version is read: no older versions.
    private List<string> compatibleVersions = new List<string>();
    private List<string> fileNames = new List<string>();
    private List<string> displayNames = new List<string>();
    public TMP_Dropdown fileDropdown;
    public Slider explodeSlider;
    private float lastSliderValue = 1;
    private bool collidersOn = false;
    private bool wireOn = false;
    public UnityEngine.UI.Text modelText;
    public UnityEngine.UI.Text wireText;
    public UnityEngine.UI.Text nameText;
    public bool loadingModel = false;
    // Bumped every time a new load starts (ResetModelState, called by both
    // BuildSimModel and LoadFBXModel). Captured by the async FBX callbacks
    // below so a load that gets superseded by a newer selection -- from
    // either the dropdown or another file-picker pick -- can tell it's
    // stale and discard its results instead of clobbering whatever the
    // newer selection already built.
    private int modelLoadToken = 0;
    public GameObject figures;
    public UnityEngine.UI.Text figureText;
    List<int> jsonFileIndexes = new List<int>();
    // Model files whose header has "hidden": true -- kept out of the
    // dropdown (fileNames/displayNames) but still loadable by reference.
    private List<string> hiddenFileNames = new List<string>();
    List<int> objectIndexes = new List<int>();
    public GameObject models;
    private List<float> detectorPartAlphas = new List<float>();
    private string modelTextCache = "";
    private GameObject activeModel;

    // Found at runtime the same way EventLoader finds componentMaker, since
    // the two scripts are otherwise independent.
    private EventLoader eventLoader;

    [Tooltip("Event file loaded with the scene's own 3D models (the ePIC menagerie).")]
    [SerializeField] private string sceneModelEventFile = "BNL/EIC/ePIC Events.json";

    private List<string> acceptedExtensions = new List<string>
    {
        ".json"
    };

    // ---- File browser ----
    // The model list opens in a file browser window (VirtueCore.Shared.
    // FileBrowser) with folders and search. Adding a model (.json or .fbx)
    // happens there (Add File); added models are kept (AddedFiles) and
    // listed after the built-in ones until removed. The menu's Upload Model
    // button goes, and the expand slider takes its cell with an "Expand"
    // caption beside it, like the event menu's speed row.
    private VirtueCore.Shared.FileBrowser.Source browserSource;
    private readonly List<string> browserPaths = new List<string>();
    // Also listed by the File menu (FileMenu), with the other files.
    public VirtueCore.Shared.FileBrowser.Source BrowserSource => browserSource;

    // A list entry's full path (null for the scene's own models), for
    // FileMenu: a scene file with events is opened as events.
    public string FullPathOf(int i) =>
        i >= 0 && i < fileNames.Count && !objectIndexes.Contains(i) ? TreeFiles.Full(fileNames[i]) : null;

    private void AttachFileBrowser()
    {
        Transform menu = fileDropdown != null ? fileDropdown.transform.parent : null;
        if (menu == null) return;
        browserSource = new VirtueCore.Shared.FileBrowser.Source
        {
            dropdown = fileDropdown,
            title = "Model Files",
            path = i => i >= 0 && i < browserPaths.Count ? browserPaths[i] : null,
            isUser = i => i >= 0 && i < fileNames.Count && Path.IsPathRooted(fileNames[i]),
            reselected = ReloadSelected,
            addFile = AddModelFile,
            removeUser = RemoveModelFile,
            style = menu.Find("Toggle Model")?.GetComponent<Button>(),
            panel = menu.Find("Panel")?.GetComponent<Graphic>(),
            titleColour = menu.Find("Menu Text")?.GetComponent<Graphic>(),
        };
        VirtueCore.Shared.FileBrowser.Attach(browserSource);
    }

    private void MoveAddButtonIntoBrowser()
    {
        Transform menu = fileDropdown != null ? fileDropdown.transform.parent : null;
        if (menu == null) return;
        // Adding a model is in the file window, and the name tags' switch in
        // the settings menu, so those two buttons go and the rest close up in
        // the menu's 40-unit rows, laid out like the event menu: the Expand
        // row (caption left, slider right) across the top, then the grids
        // and Cutaway down the left and Model, Figures and Wireframe down the
        // right.
        foreach (string gone in new[] { "Upload Model", "Toggle Name Tags" })
        {
            Transform t = menu.Find(gone);
            if (t != null) t.gameObject.SetActive(false);
        }
        // The dropdown's old caption would sit over the row above it.
        Transform modelText = fileDropdown.transform.Find("Model Text");
        if (modelText != null) modelText.gameObject.SetActive(false);

        // The model list is the File menu's (FileMenu): the dropdown stays,
        // hidden, holding the list.
        fileDropdown.gameObject.SetActive(false);
        MenuGrid.Place(menu, "1m Grid", MenuGrid.Left, 2);
        MenuGrid.Place(menu, "5m Grid", MenuGrid.Left, 1);
        MenuGrid.Place(menu, "GridRenderToggle", MenuGrid.Left, 1);
        MenuGrid.Place(menu, "Toggle Model", MenuGrid.Right, 2);
        MenuGrid.Place(menu, "Toggle Figures", MenuGrid.Right, 1);
        MenuGrid.Place(menu, "Toggle Lines", MenuGrid.Right, 0);
        VirtueCore.Models.Cutaway.AddButton(menu.Find("Toggle Model")?.GetComponent<Button>(), ToggleCutaway);
        MenuGrid.Place(menu, "Toggle Cutaway", MenuGrid.Left, 0);
        float top = MenuGrid.RowY(ModelRows - 1);
        BuildExpandRow(menu.Find("1m Grid")?.GetComponent<Button>(), new Vector2(MenuGrid.Left, top), new Vector2(MenuGrid.Right, top));
    }

    // The Expand row, as the event menu's Speed row (VirtueCore.Shared.
    // EventSpeedRow): the caption in one cell of the grid, and the slider,
    // without its own caption, sized to the cell beside it.
    private void BuildExpandRow(Button cellTemplate, Vector2 captionPos, Vector2 sliderPos)
    {
        if (explodeSlider == null || cellTemplate == null) return;
        Transform menu = cellTemplate.transform.parent;
        if (menu.Find("Expand Caption") == null)
        {
            UnityEngine.UI.Text caption = VirtueCore.Shared.EventSpeedRow.MakeCaption(cellTemplate, menu.Find("Menu Text")?.GetComponent<Graphic>(),
                captionPos, "Expand Caption");
            if (caption != null) caption.text = "Expand";
        }
        var cell = (RectTransform)cellTemplate.transform;
        var rt = (RectTransform)explodeSlider.transform;
        if (rt.Find("Text") is Transform own) own.gameObject.SetActive(false);
        rt.anchorMin = cell.anchorMin;
        rt.anchorMax = cell.anchorMax;
        rt.pivot = cell.pivot;
        rt.sizeDelta = new Vector2(cell.sizeDelta.x * cell.localScale.x / Mathf.Max(1e-6f, rt.localScale.x), rt.sizeDelta.y);
        rt.anchoredPosition = sliderPos;
        VirtueCore.Shared.EventSpeedRow.FitHandleToCell(explodeSlider, cell);
    }


    private void AddModelFile()
    {
        errorText.text = "";
        NativeFilePicker.PickFile(path =>
        {
            if (path != null) AddPickedFile(path);
        });
    }

    // A picked model file kept (AddedFiles) and loaded; the File menu's Add
    // File calls this for a file it found to be a model (FileKinds).
    public void AddPickedFile(string path)
    {
        errorText.text = "";
        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension != ".json" && extension != ".fbx")
        {
            errorText.text = "Not a .json or .fbx file";
            return;
        }
        AddedFiles.Add("Models", path, browserSource, added =>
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

    private void RemoveModelFile(int index)
    {
        if (index < 0 || index >= fileNames.Count) return;
        if (!AddedFiles.Remove(fileNames[index])) return;
        // The loaded model stays loaded; it's just no longer listed.
        RefreshFileList();
    }

    // Lists the files again, keeping the current model shown.
    private void RefreshFileList()
    {
        LoadFilesIntoDropdown();
        int listed = FileSelection.FindExact(fileNames, filename);
        if (listed >= 0)
            FileSelection.ShowSelection(fileDropdown, listed);
        else if (!string.IsNullOrEmpty(filename))
            FileSelection.ShowUnlisted(fileDropdown, TreeFiles.Label(filename));
        else
            FileSelection.ShowSelection(fileDropdown, -1);
    }

    // The menu on the grid it shares with the event menu (MenuGrid): as tall
    // as the navigation menu, level with it and beside it, its title centred.
    // In Awake, before PauseMenu.Start records the menus' places; the slider
    // itself is placed in Start, after the event menu has copied it for its
    // speed row.
    void Awake()
    {
        Transform menu = fileDropdown != null ? fileDropdown.transform.parent : null;
        PauseMenu pause = FindAnyObjectByType<PauseMenu>(FindObjectsInactive.Include);
        if (!(menu is RectTransform rt) || pause == null || pause.navigationMenu == null) return;
        MenuGrid.Fit(rt, pause.navigationMenu.GetComponent<RectTransform>(), ModelRows);
    }

    // The Expand row, then the grid, cutaway, model, figures and wireframe
    // buttons in three rows (the model list is in the File menu).
    private const int ModelRows = 4;
    // Start is called before the first frame update
    void Start()
    {
        eventLoader = FindAnyObjectByType<EventLoader>();

        if (!Permission.HasUserAuthorizedPermission(Permission.ExternalStorageRead))
        {
            Permission.RequestUserPermission(Permission.ExternalStorageRead);
        }
        // Event objects stay hidden behind the figures (EventMaterials).
        // The figures (people for scale) are sized for the model's scale.
        VirtueCore.Models.ModelScale.ScaleInMetres(figures.transform);
        VirtueCore.Shared.EventMaterials.AddOccluders(figures);
        figures.SetActive(false);
        LoadFilesIntoDropdown();
        DropdownReselect.Attach(fileDropdown, ReloadSelected);
        AttachFileBrowser();
        MoveAddButtonIntoBrowser();
        SavedSettings.Register(this, SaveSettings);

        if (RestoreSavedModel())
            return;

        // The default ePIC (a hidden file: the ePIC events include it); no
        // other file in its place.
        int initialIndex = FileSelection.FindIndex(fileNames, DefaultModel);
        int hiddenDefault = initialIndex < 0 ? FileSelection.FindIndex(hiddenFileNames, DefaultModel) : -1;
        if (initialIndex >= 0) filename = fileNames[initialIndex];
        else if (hiddenDefault >= 0) filename = hiddenFileNames[hiddenDefault];
        else { ClearModel(); return; }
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
    private const string WireKey = "model.wireframe";
    private const string HiddenKey = "model.hidden";
    private const string FiguresKey = "model.figures";

    // True from startup until the saved model's settings are back, so the
    // defaults in between aren't recorded over them.
    private bool restoringSettings = false;
    // Loads the restored model's own event file, once the model is back.
    private System.Action restoredCompanion;

    private void SaveSettings()
    {
        if (restoringSettings || loadingModel) return;

        SavedSettings.SetString(ModelFileKey, lastFilename ?? "");
        SavedSettings.SetFloat(ExplodeKey, explodeSlider.value);
        SavedSettings.SetBool(WireKey, wireOn);
        SavedSettings.SetBool(HiddenKey, menagerieActive);
        SavedSettings.SetBool(FiguresKey, figures.activeSelf);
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
        BuildSimModel(chaseCompanion: false);
        StartCoroutine(RestoreModelSettingsAfterLoad());
        return true;
    }

    private IEnumerator RestoreModelSettingsAfterLoad()
    {
        restoringSettings = true;

        // One frame first, so every Start has run.
        yield return null;
        while (loadingModel)
            yield return null;

        if (!string.IsNullOrEmpty(lastFilename))
        {
            explodeSlider.value = Mathf.Clamp(SavedSettings.GetFloat(ExplodeKey, 1f), explodeSlider.minValue, explodeSlider.maxValue);
            if (SavedSettings.GetBool(WireKey, false) && !wireOn) ToggleLines();
            if (SavedSettings.GetBool(HiddenKey, false) && !menagerieActive) ToggleMenagerie();
        }
        if (SavedSettings.GetBool(FiguresKey, false) != figures.activeSelf)
            ToggleFigures();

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
        public bool modelHidden;
        public bool figuresActive;
    }

    private TourReturnState? tourReturnState;
    private Coroutine tourLoadCoroutine;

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
            modelHidden = menagerieActive,
            figuresActive = figures.activeSelf
        };
    }

    public void RestoreTourReturnState()
    {
        if (tourLoadCoroutine != null) { StopCoroutine(tourLoadCoroutine); tourLoadCoroutine = null; }
        PreparingTour = false;
        if (activateComponentsCoroutine != null) { StopCoroutine(activateComponentsCoroutine); activateComponentsCoroutine = null; }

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
            if (state.modelHidden) ToggleMenagerie();
        }

        if (state.figuresActive != figures.activeSelf)
            ToggleFigures();
    }

    // The list entry a tour's model reference points to -- a bare name or a
    // path with a folder and/or extension ("BNL/EIC Tour Model.json") --
    // including hidden files. Unchanged if nothing matches.
    private string ResolveFileReference(string reference)
    {
        int index = FileSelection.FindIndex(fileNames, reference);
        if (index >= 0) return fileNames[index];

        index = FileSelection.FindIndex(hiddenFileNames, reference);
        if (index >= 0) return hiddenFileNames[index];

        return reference;
    }

    // A tour's model: true from LoadTourFile until the model is built and
    // its fade prepared, so the tour can show the model and its first event
    // together. TourProgress (0..1) is how far that has got.
    public bool PreparingTour { get; private set; }
    public float TourProgress { get; private set; }

    public void LoadTourFile(string newFilename)
    {
        PreparingTour = true;
        TourProgress = 0f;
        if (tourLoadCoroutine != null) StopCoroutine(tourLoadCoroutine);
        tourLoadCoroutine = StartCoroutine(LoadTourFileCoroutine(newFilename));
    }

    private IEnumerator LoadTourFileCoroutine(string newFilename)
    {
        // Set filename and start loading the model. A tour manages its own
        // model/event pairing explicitly (per-scene), so don't chase this
        // model's header.event_file. The dropdown is updated without firing
        // its onValueChanged, which would start a second, companion-chasing
        // load.
        filename = ResolveFileReference(newFilename);
        ShowCurrentSelection();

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
    private Coroutine activateComponentsCoroutine;

    public void ActivateComponents(ModelSettings modelSettings)
    {
        if (activateComponentsCoroutine != null) StopCoroutine(activateComponentsCoroutine);
        activateComponentsCoroutine = StartCoroutine(ActivateComponentsCoroutine(modelSettings));
    }

    // Part lookups for ComponentFade, kept for the current model.
    private ComponentFade.Cache componentFadeCache;

    private IEnumerator ActivateComponentsCoroutine(ModelSettings modelSettings)
    {
        // Wait until model loading is done
        while (loadingModel)
            yield return null;

        if (componentFadeCache == null || !componentFadeCache.Matches(detectorParts))
            yield return ComponentFade.BuildCache(detectorParts, cache => componentFadeCache = cache);

        bool activateAll = modelSettings.all_components;

        // Numbers are positions in the model file's components list, strings
        // are group labels (see PartLookup).
        var unknownGroups = new List<string>();
        HashSet<int> lineActiveSet = new HashSet<int>();
        PartLookup.ResolveInto(partLookup, modelSettings.lines_active, modelSettings.line_groups,
                               modelSettings.legacyNumbering, lineActiveSet, unknownGroups);

        detectorText.text = "";

        HashSet<int> selected = null;
        if (!activateAll && modelSettings.HasComponents)
        {
            selected = new HashSet<int>();
            PartLookup.ResolveInto(partLookup, modelSettings.components, modelSettings.component_groups,
                                   modelSettings.legacyNumbering, selected, unknownGroups);
        }
        if (unknownGroups.Count > 0)
            UnityEngine.Debug.LogWarning("Tour scene names groups the model doesn't have: " + string.Join(", ", unknownGroups));

        // Where each part (and its lines) should end up.
        int count = detectorParts.Count;
        float[] meshTargets = new float[count];
        float[] lineTargets = new float[count];
        for (int i = 0; i < count; i++)
        {
            bool isSelected = activateAll || (selected != null && selected.Contains(i));
            meshTargets[i] = isSelected && i < detectorPartAlphas.Count ? detectorPartAlphas[i] : 0f;
            lineTargets[i] = isSelected && lineActiveSet.Contains(i) ? 1f : 0f;
        }

        // Spread over frames within a budget, so a scene that changes many
        // parts doesn't stall the camera moving to it.
        yield return ComponentFade.Fade(componentFadeCache, meshTargets, lineTargets, 0.5f);
    }

    public void UploadNewModel()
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
                else if (extension == ".fbx")
                {
                    // Handle FBX file
                    StartCoroutine(LoadFBXFileFromPath(path));
                }
                else
                {
                    errorText.text = "Not a .json or .fbx file";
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
            ResetModelState();
            LoadJsonFile(File.ReadAllText(path), path);
        }
        else
        {
            UnityEngine.Debug.LogError("Error loading file: File not found");
            errorText.text = "Error loading file: File not found " + path;
        }

        // Ensure coroutine exits properly
        yield break;
    }

    private IEnumerator LoadFBXFileFromPath(string path)
    {
        if (File.Exists(path))
        {
            // Read the file bytes directly from the local path
            byte[] fileData = File.ReadAllBytes(path);

            // Optionally, write the file to a temporary location
            string tempPath = Path.Combine(UnityEngine.Application.persistentDataPath, Path.GetFileName(path));
            File.WriteAllBytes(tempPath, fileData);

            // Call the function to load the FBX model using TriLib
            LoadFBXModel(tempPath);
        }
        else
        {
            UnityEngine.Debug.LogError("File not found: " + path);
            errorText.text = "Error loading file: File not found";
        }

        // Ensure the coroutine completes correctly
        yield break;
    }

    private void LoadFBXModel(string filepath)
    {
        ResetModelState();
        int myToken = modelLoadToken;
        var assetLoaderOptions = AssetLoader.CreateDefaultLoaderOptions();
        assetLoaderOptions.UseUnityNativeNormalCalculator = true;
        assetLoaderOptions.AlphaMaterialMode = AlphaMaterialMode.Transparent;

        AssetLoader.LoadModelFromFile(
            filepath,
            (context) => OnLoad(context, myToken),
            (context) => OnMaterialsLoad(context, myToken),
            (context, progress) => OnProgress(context, progress, myToken),
            (error) => OnError(error, myToken),
            null,
            assetLoaderOptions);
    }


    private void OnBeginLoad(bool anyModelSelected)
    {
        loadingModel = true;
    }


    private void OnProgress(AssetLoaderContext assetLoaderContext, float progress, int token)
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


    private void OnError(IContextualizedError contextualizedError, int token)
    {
        if (token != modelLoadToken) return;
        errorText.text = $"Error: {contextualizedError.ToString()}";
    }

    private void OnLoad(AssetLoaderContext assetLoaderContext, int token)
    {
        if (token != modelLoadToken)
        {
            // A newer model selection has since started -- this load was
            // effectively aborted. Discard what it built instead of adding
            // it on top of whatever superseded it.
            if (assetLoaderContext.RootGameObject != null)
                Destroy(assetLoaderContext.RootGameObject);
            return;
        }

        explodeSlider.value = 1f;
        var myLoadedGameObject = assetLoaderContext.RootGameObject;
        TagNthLevelChildren(myLoadedGameObject, "Detector", 2);
        TagNthLevelChildren(myLoadedGameObject, "Detector", 1);
        myLoadedGameObject.SetActive(false);
        detectorParts.Add(myLoadedGameObject);
        activeModel = myLoadedGameObject;
        loadingModel = false;
    }

    private void OnMaterialsLoad(AssetLoaderContext assetLoaderContext, int token)
    {
        if (token != modelLoadToken) return;

        var myLoadedGameObject = assetLoaderContext.RootGameObject;
        myLoadedGameObject.SetActive(true);
        myLoadedGameObject.tag = "Detector";
        // An uploaded FBX is solid: it hides the events behind it.
        VirtueCore.Shared.SolidModel.Mark(myLoadedGameObject);
        int acceptLightLayer = LayerMask.NameToLayer("Accept Light");
        SetLayerRecursively(myLoadedGameObject, acceptLightLayer);
    }
    void SetLayerRecursively(GameObject obj, int newLayer)
    {
        obj.layer = newLayer; // Set layer for the current object
        foreach (Transform child in obj.transform)
        {
            SetLayerRecursively(child.gameObject, newLayer); // Recursively set layer for children
        }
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
    private void TagNthLevelChildren(GameObject parent, string tag, int level)
    {
        try
        {
            TagChildrenAtLevel(parent.transform, tag, level, 0);
        }
        catch { }
    }

    // The model cut open, to see inside (VirtueCore.Models.Cutaway): each
    // press the next cut (side, top, none).
    public void ToggleCutaway()
    {
        VirtueCore.Models.Cutaway.Cycle(activeModel != null ? activeModel.transform : null, Camera.main);
    }

    public void ToggleFigures()
    {
        if (figures.activeSelf)
        {
            figures.SetActive(false);
            figureText.text = "Show Figures";
        }
        else
        {
            figures.SetActive(true);
            figureText.text = "Hide Figures";
        }
    }
    // Hide Model: the model, and the still objects of the events
    // (VirtueCore.Models.EventModel).
    public void ToggleMenagerie()
    {
        if (activeModel == null && !VirtueCore.Models.EventModel.Any)
            return;

        bool newState = activeModel != null ? !activeModel.activeSelf : VirtueCore.Models.EventModel.Hidden;
        if (activeModel != null) activeModel.SetActive(newState);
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
            BuildSimModel(chaseCompanion);

        }
    }

    // For external callers (e.g. EventLoader.cs, when an event file's own
    // header.model_file names a model) that just want a named model built
    // normally -- unlike LoadTourFile(), this does not hide components
    // afterward for a tour-style reveal. This model's own header.event_file
    // (if any) is not chased, since the event file that led here already
    // takes precedence.
    //
    // The model dropdown is switched to the loaded file without firing its
    // onValueChanged (which is wired to OnFileSelected + LoadFile and so
    // used to start a second, companion-chasing load). If the reference
    // doesn't match any available model, the previous model is cleared and
    // the model is left empty (dropdown blank) -- previously BuildSimModel
    // would just rebuild whatever the dropdown still had selected.
    public void LoadModelFile(string newFilename)
    {
        int index = FileSelection.FindIndex(fileNames, newFilename);
        // (a scene just added through the event list: listed here too once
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
                ClearMissingModel(newFilename);
                return;
            }
            filename = hiddenFileNames[hiddenIndex];
        }

        ShowCurrentSelection();
        LoadFile(chaseCompanion: false);
    }

    // Shows the current model in the dropdown: its entry if listed, its
    // name (without adding an entry) if it's a hidden file, or blank.
    private void ShowCurrentSelection()
    {
        int index = FileSelection.FindExact(fileNames, filename);
        if (index < 0 && FileSelection.FindExact(hiddenFileNames, filename) >= 0)
            FileSelection.ShowUnlisted(fileDropdown, TreeFiles.Label(filename));
        else
            FileSelection.ShowSelection(fileDropdown, index);
    }

    // The hidden model `filename` refers to, or null if it isn't one. Hidden
    // models have no dropdown entry, so BuildSimModel can't find them
    // through the selected index like listed ones.
    private string HiddenModelForCurrentFile()
    {
        if (FileSelection.FindIndex(fileNames, filename) >= 0) return null;
        int hiddenIndex = FileSelection.FindIndex(hiddenFileNames, filename);
        return hiddenIndex >= 0 ? hiddenFileNames[hiddenIndex] : null;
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
        // Also invalidates any FBX load still in flight (modelLoadToken).
        ResetModelState();
        loadingModel = false;
        activeModel = null;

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

    public void ResetModelState()
    {
        VirtueCore.Models.Cutaway.Clear(activeModel != null ? activeModel.transform : null);
        // The parts are about to be destroyed; stop culling them.
        Culler.Clear();

        loadingModel = true;
        // See modelLoadToken's declaration -- invalidates any FBX load
        // still in flight from a previous selection.
        modelLoadToken++;
        wireText.text = "Show Wireframe";
        wireOn = false;

        // Deactivate all name tags
        for (int i = 0; i < nameTagObjects.Count; i++)
        {
            nameTagObjects[i].SetActive(false);
        }
        nameText.text = "Show Nametags";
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

    // The container the current JSON model's parts were moved under.
    private GameObject jsonModelRoot;

    private PartCuller partCuller;
    private PartCuller Culler
    {
        get
        {
            if (partCuller == null)
            {
                partCuller = GetComponent<PartCuller>();
                if (partCuller == null) partCuller = gameObject.AddComponent<PartCuller>();
            }
            return partCuller;
        }
    }

    // The IP6 hall's floor is about 4.5 m below the beam; the camera starts
    // above it.
    private const float IP6LowestView = -3f;

    public void BuildSimModel(bool chaseCompanion = true)
    {
        ResetModelState();  // Call the new method to reset everything

        int selectedIndex = fileDropdown.value;
        string hiddenModel = HiddenModelForCurrentFile();
        string current = this.filename ?? "";

        // A model the user added (AddedFiles), by its path.
        if (Path.IsPathRooted(current))
        {
            if (!File.Exists(current))
            {
                errorText.text = "Model file not found: " + Path.GetFileName(current);
            }
            else if (string.Equals(Path.GetExtension(current), ".fbx", StringComparison.OrdinalIgnoreCase))
            {
                LoadFBXModel(current);
            }
            else
            {
                LoadJsonFile(File.ReadAllText(current), current, chaseCompanion);
            }
        }
        // A built-in file (hidden, or listed), by its path in the tree.
        else if (hiddenModel != null || jsonFileIndexes.Contains(selectedIndex))
        {
            // fileNames, not displayNames: labels can include a folder.
            string name = hiddenModel ?? fileNames[selectedIndex];
            string text = null;
            try { text = TreeFiles.Read(name); }
            catch (Exception ex) { errorText.text = "Model file not found: " + TreeFiles.Bare(name) + " (" + ex.Message + ")"; }
            if (text != null) LoadJsonFile(text, TreeFiles.Full(name), chaseCompanion);
        }
        else if (objectIndexes.Contains(selectedIndex))
        {
            GameObject modelsParent = GameObject.Find("Models");
            if (modelsParent != null)
            {
                // By name: scene models are sorted in among the JSON files,
                // so their list positions no longer follow child order.
                Transform selectedObject = modelsParent.transform.Find(fileNames[selectedIndex]);
                if (selectedObject != null)
                {
                    selectedObject.gameObject.SetActive(true);
                    activeModel = selectedObject.gameObject;
                    detectorText.text = selectedObject.name;
                    if (selectedObject.name == "ePIC IP6 Menagerie")
                        FindAnyObjectByType<PlayerController>()?.KeepAbove(IP6LowestView);
                    try
                    {
                        TagChildrenAtLevel(selectedObject.transform, "Detector", 1, 0);
                    }
                    catch { }

                    // The scene's models are the ePIC menagerie: load the
                    // ePIC events with them, as a JSON model's own
                    // header.event_file would be.
                    if (chaseCompanion && !string.IsNullOrEmpty(sceneModelEventFile) && eventLoader != null)
                        eventLoader.LoadEventFile(sceneModelEventFile);
                }
            }
        }

        loadingModel = false;
    }

    // (path: the file's full path, for its includes)
    void LoadJsonFile(string text, string path, bool chaseCompanion = true)
    {
        try
        {
            fileContents = text;

            // Parse JSON file to EventDataWrapper class
            ComponentListWrapper componentListWrapper = ModelFile.FromJson(fileContents, path);

            string version = componentListWrapper.header.version;

            if (VersionCheck.IsCompatible(version, targetVersion, compatibleVersions))
            {
                string unit = componentListWrapper.header.length_unit;
                detectorText.text = LegacyField.Resolve(componentListWrapper.header.title, componentListWrapper.header.detector);

                // An unrecognized unit leaves scale as the previous model set it.
                if (VirtueCore.Events.EventHeaderMath.TryLengthUnitToMetres(unit, out double metresPerUnit))
                    scale = (float)metresPerUnit;
                scale = scale * componentListWrapper.header.scale;
                // The grids and figures follow the model's unit and scale (or, if it
                // gives neither, the event file's).
                VirtueCore.Models.ModelScale.FromModel(scale, componentListWrapper.header.length_unit, componentListWrapper.header.units_given);

                // (a scene with moving objects: its own event side)
                string companion = componentListWrapper.header.scene_moving ? filename : componentListWrapper.header.event_file;
                if ((chaseCompanion || restoringSettings) && !string.IsNullOrEmpty(companion) && eventLoader != null)
                {
                    // On startup, once the saved model is back.
                    if (restoringSettings)
                        restoredCompanion = () => eventLoader.LoadEventFile(companion);
                    else
                        eventLoader.LoadEventFile(companion);
                }

                var sortedComponents = componentListWrapper.components
                        .OrderBy(c => c.index == -1 ? int.MaxValue : c.index)
                        .ToList();

                ComponentsBuildResult buildResult = ModelGeometry.BuildComponents(sortedComponents, scale, lineThickness, collidersOn);
                partLookup = new PartLookup(buildResult.Sources, componentListWrapper.components.Length);
                // Components the file described but that couldn't be built (e.g. a
                // hexahedron without 8 valid vertices) -- shown so the file's author
                // sees them; Escape or a click clears the message.
                if (buildResult.Warnings.Count > 0)
                    errorText.text = string.Join("\n", buildResult.Warnings);
                detectorParts.AddRange(buildResult.DetectorParts);
                lineObjects.AddRange(buildResult.LineObjects);
                nameTagObjects.AddRange(buildResult.NameTagObjects);
                pivots.AddRange(buildResult.Pivots);

                detectorPartAlphas.Clear();

                foreach (var go in detectorParts)
                {
                    var renderer = go.GetComponent<Renderer>();
                    if (renderer != null)
                    {
                        detectorPartAlphas.Add(renderer.material.color.a);
                    }
                    else
                    {
                        detectorPartAlphas.Add(0f);
                    }
                }
                GameObject root = new GameObject("Loaded JSON Model");
                jsonModelRoot = root;

                foreach (GameObject part in detectorParts)
                {
                    part.transform.SetParent(root.transform, true);
                }

                activeModel = root;

                // Large models (whole collider rings) are too much to draw
                // in full on a phone: parts out of view or only a pixel or
                // so across are skipped (see PartCuller).
                Culler.SetParts(detectorParts);
            }
            else
            {
                errorText.text = "Model JSON file is not version " + targetVersion + ".";
                UnityEngine.Debug.LogError("Model JSON file is not version " + targetVersion + ".");
            }
        }
        catch (Exception ex)
        {
            errorText.text = "Error loading model file: " + ex.Message;
            UnityEngine.Debug.LogError("Error loading model file: " + ex.Message);
        }
    }


    void Update()
    {
        // Name tags face the camera -- only worth doing while they're shown
        // (a large model has thousands of them).
        // Name tags (model and event) have one switch, NameTagLabel.Shown:
        // the model's are shown or hidden to match, once it's built.
        if (!loadingModel && tagsActive != VirtueCore.Events.NameTagLabel.Shown)
            ApplyTagsToggle();

        if (!tagsActive || Camera.main == null)
            return;

        Quaternion cameraRotation = Camera.main.transform.rotation;
        for (int i = 0; i < pivots.Count; i++)
        {
            pivots[i].transform.rotation = cameraRotation;

        }
    }

    void LoadFilesIntoDropdown()
    {
        // Every scene file in the tree (SceneFiles: which ones have events is
        // only known on opening them; FileMenu sends those to the events).
        List<string> files = TreeFiles.List(SceneFiles.IsScenePath);

        if (files.Count == 0)
        {
            errorText.text = "No scene files found.";
            return;
        }

        fileDropdown.ClearOptions();
        fileNames.Clear();
        displayNames.Clear();
        jsonFileIndexes.Clear();
        objectIndexes.Clear();
        hiddenFileNames.Clear();

        // Every model -- JSON files and the scene's own 3D models (children
        // of "Models", the ePIC menagerie) -- labelled with its name only and
        // ordered by its folder ("CERN/ATLAS"; scene models go under
        // SceneModels.Folder) like the desktop editions list files. fileNames
        // keep the bare names (Resources names, GameObject names), which
        // everything else looks models up by.
        List<(string name, string key, bool sceneModel)> listed = new List<(string, string, bool)>();

        GameObject modelsParent = GameObject.Find("Models");
        if (modelsParent != null)
        {
            foreach (Transform child in modelsParent.transform)
            {
                string childName = child.gameObject.name;
                string key = VirtueCore.Shared.SceneModels.Folder + "/" + childName;
                listed.Add((childName, key, true));
            }
        }
        else
        {
            UnityEngine.Debug.LogWarning("Models GameObject not found in the scene.");
        }

        foreach (string fileName in files)
        {
            if (TreeFiles.IsHidden(fileName))
            {
                hiddenFileNames.Add(fileName);
                continue;
            }

            listed.Add((fileName, TreeFiles.Key(fileName), false));
        }
        listed.Sort((a, b) => ResourceFolders.CompareDisplayNames(a.key, b.key));

        browserPaths.Clear();
        foreach (var (name, key, sceneModel) in listed)
        {
            fileNames.Add(name);
            displayNames.Add(sceneModel ? name : TreeFiles.Label(name));
            browserPaths.Add(key);
            // Track which entries are scene models and which JSON files
            if (sceneModel) objectIndexes.Add(displayNames.Count - 1);
            else jsonFileIndexes.Add(displayNames.Count - 1);
        }

        // Then the models the user added (by path; BuildSimModel reads them
        // from there), marked if a built-in model has the same label.
        foreach (string path in AddedFiles.List("Models", ".json", ".fbx"))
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

    // Picking the model that's already selected reloads it (LoadFile
    // on its own skips a file that's already loaded).
    private void ReloadSelected(int index)
    {
        OnFileSelected(index);
        lastFilename = null;
        LoadFile();
    }

    public void ToggleLines()
    {
        for (int i = 0; i < lineObjects.Count; i++)
        {
            lineObjects[i].SetActive(!lineObjects[i].activeSelf);
        }
        if (wireOn)
        {
            wireText.text = "Show Wireframe";
            wireOn = false;
        }
        else
        {
            wireText.text = "Hide Wireframe";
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
            nameText.text = "Show Nametags";
        }
        else
        {
            for (int i = 0; i < nameTagObjects.Count; i++)
            {
                nameTagObjects[i].SetActive(true);
            }
            nameText.text = "Hide Nametags";
        }
        tagsActive = !tagsActive;
    }

    public void Explode(float newValue)
    {
        GameObject[] detectorParts = GameObject.FindGameObjectsWithTag("Detector");

        for (int i = 0; i < detectorParts.Length; i++)
        {
            Vector3 lastPosition = detectorParts[i].transform.position;
            detectorParts[i].transform.localPosition = new Vector3((lastPosition.x / lastSliderValue) * newValue, (lastPosition.y / lastSliderValue) * newValue, (lastPosition.z / lastSliderValue) * newValue);
            // A glow field stays at the middle; its glows spread instead.
            ModelGeometry.SpreadGlowField(detectorParts[i], newValue);

        }
        lastSliderValue = newValue;
        VirtueCore.Models.EventModel.Expand(newValue);
    }
}
