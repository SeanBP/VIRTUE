using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using VirtueCore.Shared;

// The scene's animated objects: the shared code is in the core package
// (VirtueCore.SceneLoading.EventLoaderBase); here is what the phone needs:
// the built-in files read from the app (TreeFiles), event files the user
// adds (AddedFiles), the event menu laid out on the phone's grid (MenuGrid)
// and the information line fitted to the phone's HUD.
public class EventLoader : VirtueCore.SceneLoading.EventLoaderBase
{
    // The menu on the grid it shares with the model menu (MenuGrid): the
    // speed row (added by BuildSpeedRow) at the top, then Load/Animate,
    // Clear/Loop and Previous/Next. The event list is the File menu's
    // (FileMenu): the dropdown stays, hidden, holding the list.
    private const int EventRows = 4;

    // The browser's folder path for each list entry (the File menu shows the
    // files by it).
    private readonly List<string> browserPaths = new List<string>();

    // In Awake, before PauseMenu.Start records the menus' places: the
    // buttons on the grid first, since the speed row is placed from them.
    protected override void Awake()
    {
        LoadFilesIntoDropdown();
        PlaceOnGrid();
        BuildSpeedRow();
        ArrowEventButtons();
        MoveAddButtonIntoBrowser();
        FitMenu();
    }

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

    // ---- Event speed ----
    // The speed row on the event menu's top row, as the model menu has its
    // expand slider on its top row (FitMenu then fits the menu to its rows).

    // (the top row: the event list is in the File menu)
    protected override float SpeedRowY(float row) => MenuGrid.RowY(EventRows - 1);

    protected override void FitMenuToSpeedRow(RectTransform menu, RectTransform title, RectTransform leftRect,
                                              RectTransform rightRect, float speedY, float row)
    {
        VirtueCore.Shared.EventSpeedRow.FitHandleToCell(speedSlider, rightRect);

        // The title row above the speed row; the menu up to its top.
        if (title != null)
            title.anchoredPosition = new Vector2(title.anchoredPosition.x, speedY + row);
        float height = speedY + row / 2f + row;
        float grow = height - menu.sizeDelta.y;
        menu.sizeDelta = new Vector2(menu.sizeDelta.x, height);
        menu.anchoredPosition += new Vector2(0f, menu.pivot.y * grow * menu.localScale.y);
    }

    // ---- Event information ----
    // In the HUD's left part, clear of the event in the middle of the
    // screen: a text too long for one line there is split over two about
    // equal ones, only as wide as that takes (a third line would run into
    // the color bar below).
    private const float InfoWidth = 240f, InfoMaxWidth = 530f, InfoOneLine = 20f, InfoTwoLines = 36f;
    private string shownInfo;

    protected override void ShowInfo(string info)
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

    // ---- Files: built-in ones from the app, by path in the tree ----

    protected override string EventsFolder => SceneFiles.AppRoot;
    // An added file (AddedFiles) by its path; a built-in one by its path in
    // the tree (TreeFiles).
    protected override string FullPath(string name) => TreeFiles.Full(name);
    protected override bool ListsAddedFiles => true;

    protected override void LoadFilesIntoDropdown()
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

        // Labeled with their name only and ordered by subfolder ("CERN/ATLAS
        // Events") like the desktop editions list them.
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

    // The current file shown: its entry if listed, else its label (an added
    // file just removed from the list stays loaded and named), else blank.
    protected override void ShowCurrentSelection()
    {
        int listed = FileSelection.FindExact(fileNames, filename);
        if (listed >= 0)
            FileSelection.ShowSelection(fileDropdown, listed);
        else if (!string.IsNullOrEmpty(filename))
            FileSelection.ShowUnlisted(fileDropdown, TreeFiles.Label(filename));
        else
            FileSelection.ShowSelection(fileDropdown, -1);
    }

    // ---- File browser ----
    // The event list opens in a file browser window with folders and search.
    // Adding a file happens there (Add File), so the menu's Upload Event
    // button goes and the dropdown takes its cell too. Added files are kept
    // (AddedFiles) and listed after the built-in ones until removed.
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

    protected override void ConfigureBrowser(VirtueCore.Shared.FileBrowser.Source source)
    {
        source.path = i => i >= 0 && i < browserPaths.Count ? browserPaths[i] : null;
        source.addFile = AddEventFile;
        source.removeUser = RemoveEventFile;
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
        AddedFiles.Add("Events", path, BrowserSource, added =>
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

    // ---- A file opened from the phone's storage ----
    // (the scene's Upload Event button, hidden: Add File replaces it)
    // Not remembered for the next launch, since it may not be there then;
    // the file before it stays saved.
    protected override bool RemembersLoadedFile => lastFilename != "";

    public void UploadNewEvents()
    {
        errorText.text = "";
        NativeFilePicker.PickFile((string path) =>
        {
            if (path == null)
            {
                Debug.Log("No file picked.");
                return;
            }
            if (Path.GetExtension(path).ToLower() == ".json")
                StartCoroutine(LoadJsonFileFromPath(path));
            else
                errorText.text = "Not a .json file";
        });
    }

    private IEnumerator LoadJsonFileFromPath(string path)
    {
        if (File.Exists(path))
        {
            // ("" is a file opened from storage; null is no event at all)
            lastFilename = "";

            CancelAndClearCurrentLoad();

            activeLoadCoroutine = StartCoroutine(LoadJSONFile(File.ReadAllText(path), path));
        }
        else
        {
            Debug.LogError("Error loading file: File not found");
            errorText.text = "Error loading file: File not found " + path;
        }

        yield break;
    }
}
