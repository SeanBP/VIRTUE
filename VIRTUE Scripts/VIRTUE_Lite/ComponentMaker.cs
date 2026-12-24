using UnityEngine;
using TriLibCore;
using TriLibCore.General;

// The scene's static objects: the shared code is in the core package
// (VirtueCore.SceneLoading.ComponentMakerBase); here are Lite's FBX loading
// (TriLib, which only the editions have) and its event loader and player.
public class ComponentMaker : VirtueCore.SceneLoading.ComponentMakerBase
{
    // Found at runtime the same way EventLoader finds componentMaker, since
    // the two scripts are otherwise independent.
    private EventLoader eventLoader;

    protected override void Start()
    {
        eventLoader = FindAnyObjectByType<EventLoader>();
        base.Start();
    }

    protected override bool HasEventLoader => eventLoader != null;

    protected override void LoadEventFile(string file, bool quiet)
    {
        if (quiet) eventLoader.LoadEventFileQuiet(file);
        else eventLoader.LoadEventFile(file);
    }

    protected override bool? PlayerGravityOn
    {
        get
        {
            PlayerController player = FindAnyObjectByType<PlayerController>();
            return player != null ? player.GravityOn : (bool?)null;
        }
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
