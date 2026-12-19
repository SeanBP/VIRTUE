using UnityEngine;

// The 3D view is drawn at RenderScale of the screen's resolution and scaled
// up, so a detailed scene (the ePIC detector, see-through shells and all)
// keeps the phone's 60 frames a second; menus and text, drawn on top, stay
// at full resolution. Uses dynamic resolution (Vulkan, Metal); where the
// graphics API has none, everything is simply drawn at full resolution.
// Set up from code, so no scene needs it added.
public class RenderScale : MonoBehaviour
{
    public const float Scale = 0.85f;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Create()
    {
        if (FindAnyObjectByType<RenderScale>() != null) return;
        GameObject go = new GameObject("Render Scale");
        DontDestroyOnLoad(go);
        go.AddComponent<RenderScale>();
    }

    private void Update()
    {
        // Cameras come and go (tours, the stereo view), so every frame.
        foreach (Camera c in Camera.allCameras)
            if (!c.allowDynamicResolution) c.allowDynamicResolution = true;
        if (!Mathf.Approximately(ScalableBufferManager.widthScaleFactor, Scale))
            ScalableBufferManager.ResizeBuffers(Scale, Scale);
    }
}
