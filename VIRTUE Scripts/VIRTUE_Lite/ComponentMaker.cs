using UnityEngine;
using TriLibCore;
using TriLibCore.General;

// The scene's static objects: the shared code is in the core package
// (VirtueCore.SceneLoading.ComponentMakerBase); here are Lite's FBX loading
// (TriLib, which only the editions have) and its player.
public class ComponentMaker : VirtueCore.SceneLoading.ComponentMakerBase
{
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
