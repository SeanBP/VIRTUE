using UnityEngine;
using UnityEngine.UI;
using TriLibCore;
using TriLibCore.General;
using VirtueCore.Shared;

// The scene's static objects: the shared code is in the core package
// (VirtueCore.SceneLoading.ComponentMakerBase); here are VR's 3D model loading
// (TriLib, which only the editions have), its menu's names and the figures
// remembered between launches. VR has no walking player, so the colliders
// switch as a plain toggle (PlayerGravityOn stays null).
public class ComponentMaker : VirtueCore.SceneLoading.ComponentMakerBase
{
    [Tooltip("World file whose animated objects play with the scene's own 3D models (the ePIC menagerie).")]
    [SerializeField] private string sceneModelEventFile = "Particle Physics/BNL/EIC/ePIC.vworld.json";

    // VR's menus call their title "MenuTitle". The scene's own models (the
    // ePIC menageries, children of "Models") show in the Files browser
    // beside the ePIC scene files.
    protected override void ConfigureBrowser(FileBrowser.Source source)
    {
        Transform menu = fileDropdown != null ? fileDropdown.transform.parent : null;
        if (menu != null) source.titleColour = menu.Find("MenuTitle")?.GetComponent<Graphic>();
        source.path = i => objectIndexes.Contains(i) ? SceneModels.Folder + "/" + displayNames[i] : null;
    }

    // A menagerie has no file of its own: the ePIC collisions play with it.
    protected override void OnSceneModelShown(GameObject model, bool chaseCompanion)
    {
        if (chaseCompanion && !string.IsNullOrEmpty(sceneModelEventFile) && eventLoader != null)
            eventLoader.LoadEventFile(sceneModelEventFile);
    }

    // ---- Saved settings: the figures too, as VR always had them ----
    private const string FiguresKey = "model.figures";

    protected override void SaveMoreSettings() => SavedSettings.SetBool(FiguresKey, figures.activeSelf);

    protected override void RestoreMoreSettings()
    {
        if (SavedSettings.GetBool(FiguresKey, false) != figures.activeSelf)
            ToggleFigures();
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
}
