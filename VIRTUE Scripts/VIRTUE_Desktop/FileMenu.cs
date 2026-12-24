using TMPro;
using UnityEngine;
using VirtueCore.Shared;

// The file controls in the settings menu: the shared code is in the core
// package (VirtueCore.SceneLoading.FileMenuBase, laid out as Lite has them,
// which Desktop's menus match); here are Desktop's tours (TourMaker) and
// menus (PauseMenu). Added in code, so the scene isn't edited.
public class FileMenu : VirtueCore.SceneLoading.FileMenuBase
{
    // Desktop uses the 4.0.0 one-tree layout (SceneFiles): scene files and
    // tours together, by subject, in StreamingAssets and the data folder.
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Layout() => SceneFiles.TreeLayout = true;

    // Again each time the scene reloads (Settings > Reset reloads it, and
    // the File menu goes with the old scene).
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        Add();
        UnityEngine.SceneManagement.SceneManager.sceneLoaded += (scene, mode) => Add();
    }

    private static void Add()
    {
        if (FindAnyObjectByType<TourMaker>(FindObjectsInactive.Include) == null) return;
        if (FindAnyObjectByType<FileMenu>(FindObjectsInactive.Include) != null) return;
        new GameObject("FileMenu").AddComponent<FileMenu>();
    }

    private TourMaker tours;
    private PauseMenu pause;

    protected override void Awake()
    {
        tours = FindAnyObjectByType<TourMaker>(FindObjectsInactive.Include);
        pause = FindAnyObjectByType<PauseMenu>(FindObjectsInactive.Include);
        base.Awake();
    }

    protected override TMP_Dropdown TourDropdown => tours != null ? tours.tourDropdown : null;
    protected override FileBrowser.Source TourSource => tours != null ? tours.BrowserSource : null;

    protected override GameObject SettingsMenu => pause != null ? pause.mainMenu : null;
    protected override GameObject NavigationMenu => pause != null ? pause.navigationMenu : null;
    protected override GameObject ControlsWindow => pause != null ? pause.controls : null;
    protected override GameObject CreditsWindow => pause != null ? pause.credits : null;
    protected override void RemoveNavButton(GameObject button) => pause.RemoveNavButton(button);
    protected override void RearrangeSettings(RectTransform topLeft) => pause.RearrangeSettings(topLeft);
}
