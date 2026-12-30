using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Android;
using TriLibCore;
using TriLibCore.General;
using VirtueCore.Models;
using VirtueCore.Shared;

// The scene's static objects: the shared code is in the core package
// (VirtueCore.SceneLoading.ComponentMakerBase); here is what the phone needs: the
// built-in files read from the app (TreeFiles), models the user adds
// (AddedFiles), the model menu laid out on the phone's grid (MenuGrid), the
// scene's own ePIC menagerie, culling large models, and 3D model loading (TriLib).
public class ComponentMaker : VirtueCore.SceneLoading.ComponentMakerBase
{
    [Tooltip("Event file loaded with the scene's own 3D models (the ePIC menagerie).")]
    [SerializeField] private string sceneModelEventFile = "Particle Physics/BNL/EIC/ePIC.vworld.json";

    // The browser's folder path for each list entry (the File menu shows the
    // files by it).
    private readonly List<string> browserPaths = new List<string>();

    // The menu on the grid it shares with the event menu (MenuGrid): as tall
    // as the navigation menu, level with it and beside it, its title centered.
    // In Awake, before PauseMenu.Start records the menus' places; the slider
    // itself is placed in Start, after the event menu has copied it for its
    // speed row.
    protected override void Awake()
    {
        base.Awake();
        Transform menu = fileDropdown != null ? fileDropdown.transform.parent : null;
        PauseMenu pause = FindAnyObjectByType<PauseMenu>(FindObjectsInactive.Include);
        if (!(menu is RectTransform rt) || pause == null || pause.navigationMenu == null) return;
        MenuGrid.Fit(rt, pause.navigationMenu.GetComponent<RectTransform>(), ModelRows);
    }

    // The Expand row, then the grid, cutaway, model, figures and wireframe
    // buttons in three rows (the model list is in the File menu).
    private const int ModelRows = 4;

    protected override void Start()
    {
        if (!Permission.HasUserAuthorizedPermission(Permission.ExternalStorageRead))
        {
            Permission.RequestUserPermission(Permission.ExternalStorageRead);
        }
        base.Start();
    }

    // ---- Files: built-in ones from the app, by path in the tree ----

    protected override string ModelsFolder => SceneFiles.AppRoot;
    protected override string FullPath(string name) => TreeFiles.Full(name);
    // (innermost folder and name, to fit the phone's narrow fields)
    protected override string LabelOf(string name) => TreeFiles.Label(name);
    protected override bool ListsAddedFiles => true;

    protected override void LoadFilesIntoDropdown()
    {
        // Every scene file in the tree (SceneFiles: which ones have events is
        // only known on opening them; FileMenu sends those to the events).
        List<string> files = TreeFiles.List(SceneFiles.IsScenePath);

        if (files.Count == 0)
        {
            errorText.text = "No world files found.";
            return;
        }

        fileDropdown.ClearOptions();
        fileNames.Clear();
        displayNames.Clear();
        objectIndexes.Clear();
        hiddenFileNames.Clear();

        // Every model -- JSON files and the scene's own 3D models (children
        // of "Models", the ePIC menagerie) -- labeled with its name only and
        // ordered by its folder ("CERN/ATLAS"; scene models go under
        // SceneModels.Folder) like the desktop editions list files. fileNames
        // keep the files' paths in the tree and the scene models' GameObject
        // names, which everything else looks models up by.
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
            if (sceneModel) objectIndexes.Add(displayNames.Count - 1);
        }

        // Then the models the user added (by path; buildSimModel reads them
        // from there), marked if a built-in model has the same label. Their
        // pictures and 3D models are assets, as the built-in ones: not
        // listed, shown through a world file that includes them (they still
        // load by path, as when just added).
        var kinds = new List<string> { ".json" };
        kinds.AddRange(ImageFiles.Extensions);   // (a picture: a world of that one image)
        kinds.AddRange(ModelFiles.Extensions);
        foreach (string path in AddedFiles.List("Models", kinds.ToArray()))
        {
            if (ImageFiles.IsImagePath(path) || ModelFiles.IsModelPath(path))
            {
                hiddenFileNames.Add(path);
                continue;
            }
            string label = TreeFiles.Bare(path);
            fileNames.Add(path);
            displayNames.Add(displayNames.Contains(label) ? label + " (user)" : label);
            browserPaths.Add(label);
        }

        fileDropdown.AddOptions(displayNames);
    }

    // Lists the files again, keeping the current model shown (an added model
    // just removed stays loaded and shown, though no longer listed).
    public override void RefreshFileList()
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

    // ---- File browser ----
    // Adding a model (.json, a 3D model file or a picture) happens in the file browser (Add File);
    // added models are kept (AddedFiles) and listed after the built-in ones
    // until removed. The menu's Upload Model button goes, and the expand
    // slider takes its cell with an "Expand" caption beside it, like the
    // event menu's speed row.
    protected override void ConfigureBrowser(VirtueCore.Shared.FileBrowser.Source source)
    {
        source.path = i => i >= 0 && i < browserPaths.Count ? browserPaths[i] : null;
        source.addFile = AddModelFile;
        source.removeUser = RemoveModelFile;
    }

    protected override void AttachFileBrowser()
    {
        base.AttachFileBrowser();
        MoveAddButtonIntoBrowser();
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
        if (extension != ".json" && !ModelFiles.IsModelPath(path) && !ImageFiles.IsImagePath(path))
        {
            errorText.text = "Not a world, 3D model or picture file";
            return;
        }
        AddedFiles.Add("Models", path, BrowserSource, added =>
        {
            RefreshFileList();
            int index = fileNames.IndexOf(added);
            // (a picture or 3D model: not listed, opened as it is)
            if (index < 0) { if (hiddenFileNames.Contains(added)) ReloadModelFile(added); return; }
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

    // The scene's Upload Model button (hidden: adding is in the file
    // browser), loading a picked file without keeping it.
    public void UploadNewModel()
    {
        errorText.text = "";
        NativeFilePicker.PickFile((string path) =>
        {
            if (path == null)
            {
                UnityEngine.Debug.Log("No file picked.");
                return;
            }
            string extension = Path.GetExtension(path).ToLower();
            if (extension == ".json") StartCoroutine(LoadJsonFileFromPath(path));
            else if (ModelFiles.IsModelPath(path)) StartCoroutine(LoadFBXFileFromPath(path));
            else errorText.text = "Not a world or 3D model file";
        });
    }

    private IEnumerator LoadJsonFileFromPath(string path)
    {
        if (File.Exists(path))
        {
            ResetModelState();
            modelLoadToken++;
            try { BuildJsonModel(File.ReadAllText(path), path, chaseCompanion: true); }
            catch (Exception ex)
            {
                errorText.text = "Error loading world file: " + ex.Message;
                UnityEngine.Debug.LogError(errorText.text);
            }
            loadingModel = false;
        }
        else
        {
            UnityEngine.Debug.LogError("Error loading file: File not found");
            errorText.text = "Error loading file: File not found " + path;
        }
        yield break;
    }

    private IEnumerator LoadFBXFileFromPath(string path)
    {
        if (File.Exists(path))
        {
            // Copied to the app's own folder first, where TriLib can read it.
            string tempPath = Path.Combine(UnityEngine.Application.persistentDataPath, Path.GetFileName(path));
            File.WriteAllBytes(tempPath, File.ReadAllBytes(path));

            ResetModelState();
            LoadFbx(tempPath, ++modelLoadToken);
        }
        else
        {
            UnityEngine.Debug.LogError("File not found: " + path);
            errorText.text = "Error loading file: File not found";
        }
        yield break;
    }

    protected override void Load3DModel(string filepath, bool fileUnits, System.Action<GameObject> loaded, System.Action<GameObject> ready,
                                        System.Action<float> progress, System.Action<string> failed)
    {
        var assetLoaderOptions = AssetLoader.CreateDefaultLoaderOptions(false, true);
        assetLoaderOptions.UseUnityNativeNormalCalculator = true;
        assetLoaderOptions.AlphaMaterialMode = AlphaMaterialMode.Transparent;
        assetLoaderOptions.UseFileScale = fileUnits;

        AssetLoader.LoadModelFromFile(
            filepath,
            (context) => loaded?.Invoke(context.RootGameObject),
            (context) => ready?.Invoke(context.RootGameObject),
            (context, amount) => progress?.Invoke(amount),
            (error) => failed?.Invoke(error.GetInnerException()?.Message ?? error.ToString()),
            null,
            assetLoaderOptions);
    }

    // ---- Saved settings: the figures too ----

    private const string FiguresKey = "model.figures";

    protected override bool SettingsWithoutModel => true;
    protected override void SaveMoreSettings() => SavedSettings.SetBool(FiguresKey, figures.activeSelf);

    protected override void RestoreMoreSettings()
    {
        if (SavedSettings.GetBool(FiguresKey, false) != figures.activeSelf)
            ToggleFigures();
    }

    // ---- Tours ----

    // The dropdown shows the tour's model (without firing onValueChanged,
    // which would start a second, companion-chasing load).
    protected override void OnTourModelChosen() => ShowCurrentSelection();

    protected override void OnTourSceneStarting() => detectorText.text = "";

    // ---- Large models and the scene's menagerie ----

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

    // The parts are about to be destroyed; stop culling them.
    protected override void OnModelReset() => Culler.Clear();

    // Large models (whole collider rings) are too much to draw in full on a
    // phone: parts out of view or only a pixel or so across are skipped (see
    // PartCuller).
    protected override void OnJsonModelBuilt() => Culler.SetParts(detectorParts);

    // The IP6 hall's floor is about 4.5 m below the beam; the camera starts
    // above it.
    private const float IP6LowestView = -3f;

    protected override void OnSceneModelShown(GameObject model, bool chaseCompanion)
    {
        if (model.name == "ePIC IP6 Menagerie")
            FindAnyObjectByType<PlayerController>()?.KeepAbove(IP6LowestView);

        // The scene's models are the ePIC menagerie: load the ePIC events
        // with them, as a JSON model's own header.event_file would be.
        if (chaseCompanion && !string.IsNullOrEmpty(sceneModelEventFile) && eventLoader != null)
            eventLoader.LoadEventFile(sceneModelEventFile);
    }
}
