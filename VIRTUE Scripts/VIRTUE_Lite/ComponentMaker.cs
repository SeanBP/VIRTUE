using UnityEngine;
using TriLibCore;
using TriLibCore.General;

// The scene's static objects: the shared code is in the core package
// (VirtueCore.SceneLoading.ComponentMakerBase); here is Lite's 3D model
// loading (TriLib, which only the editions have).
public class ComponentMaker : VirtueCore.SceneLoading.ComponentMakerBase
{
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
