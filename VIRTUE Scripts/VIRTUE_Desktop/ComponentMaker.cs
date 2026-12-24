using UnityEngine;
using TriLibCore;
using TriLibCore.General;

// The scene's static objects: the shared code is in the core package
// (VirtueCore.SceneLoading.ComponentMakerBase); here are Desktop's FBX
// loading (TriLib, which only the editions have), its player, and the
// scene's own ePIC menageries (children of "Models").
public class ComponentMaker : VirtueCore.SceneLoading.ComponentMakerBase
{
    [Tooltip("Scene file whose animated objects play with the scene's own 3D models (the ePIC menagerie).")]
    [SerializeField] private string sceneModelEventFile = "Particle Physics/BNL/EIC/ePIC Events.vscene.json";

    protected override bool? PlayerGravityOn
    {
        get
        {
            PlayerController player = FindAnyObjectByType<PlayerController>();
            return player != null ? player.GravityOn : (bool?)null;
        }
    }

    // The menageries show in the Files browser beside the ePIC scene files.
    protected override void ConfigureBrowser(VirtueCore.Shared.FileBrowser.Source source)
    {
        source.path = i => objectIndexes.Contains(i) ? VirtueCore.Shared.SceneModels.Folder + "/" + displayNames[i] : null;
    }

    // A menagerie has no file of its own: the ePIC collisions play with it.
    protected override void OnSceneModelShown(GameObject model, bool chaseCompanion)
    {
        if (chaseCompanion && !string.IsNullOrEmpty(sceneModelEventFile) && eventLoader != null)
            eventLoader.LoadEventFile(sceneModelEventFile);
    }

    protected override void LoadFbx(string filepath, int token)
    {
        var assetLoaderOptions = AssetLoader.CreateDefaultLoaderOptions();
        assetLoaderOptions.UseUnityNativeNormalCalculator = true;
        assetLoaderOptions.AlphaMaterialMode = AlphaMaterialMode.Transparent;

        AssetLoader.LoadModelFromFile(
            filepath,
            (context) => FbxLoaded(context.RootGameObject, token),
            (context) => FbxMaterialsLoaded(context.RootGameObject, token),
            (context, progress) => FbxProgress(progress, token),
            (error) => FbxError(error.ToString(), token),
            null,
            assetLoaderOptions);
    }
}
