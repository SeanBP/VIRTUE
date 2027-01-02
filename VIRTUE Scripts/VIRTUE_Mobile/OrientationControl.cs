using UnityEngine;

// Portrait and landscape.
// The phone may be turned either way, except during a tour or in VR mode,
// which are landscape only: the screen turns to landscape when one starts
// and may turn back once it ends. (Tours are fixed camera tracks made for
// a landscape screen.)
// In portrait the free camera's view widens to show the same width of the
// scene as in landscape, up to an 85 degree tall view.
public class OrientationControl : MonoBehaviour
{
    private const float MaxPortraitFov = 85f;
    private const float LandscapeAspect = 20f / 9f;   // (a typical phone)

    private TourMaker tours;
    private VRModeController vr;
    private Camera view;
    private float baseFov;
    private bool? wasPortrait, wasBusy;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (FindAnyObjectByType<OrientationControl>() != null) return;
        var go = new GameObject("Orientation Control");
        DontDestroyOnLoad(go);
        go.AddComponent<OrientationControl>();
        UnityEngine.SceneManagement.SceneManager.sceneLoaded += (scene, mode) =>
        {
            var control = go != null ? go.GetComponent<OrientationControl>() : null;
            if (control != null && control.started) control.Restart();
        };
    }

    private bool started;

    private void Restart()
    {
        scalerModes.Clear();
        scaledWidth = scaledHeight = 0;
        wasPortrait = wasBusy = null;
        Start();
    }

    private void Start()
    {
        started = true;
        tours = FindAnyObjectByType<TourMaker>();
        vr = FindAnyObjectByType<VRModeController>();
        view = Camera.main;
        baseFov = view != null ? view.fieldOfView : 60f;
        Screen.autorotateToLandscapeLeft = Screen.autorotateToLandscapeRight = true;
        Screen.autorotateToPortraitUpsideDown = false;
        Screen.orientation = ScreenOrientation.AutoRotation;
    }

    // The screen menus and text are the same size on the screen either way
    // up: in portrait, the scale the same phone has in landscape (the
    // canvases scale to a 360 x 800 reference, which alone would make them
    // under half as big in portrait).
    private int scaledWidth, scaledHeight;

    private void ScaleCanvases()
    {
        if (Screen.width == scaledWidth && Screen.height == scaledHeight) return;
        scaledWidth = Screen.width;
        scaledHeight = Screen.height;
        bool portrait = Screen.height > Screen.width;
        foreach (var scaler in FindObjectsByType<UnityEngine.UI.CanvasScaler>(FindObjectsInactive.Include))
        {
            if (!scalerModes.ContainsKey(scaler)) scalerModes[scaler] = scaler.uiScaleMode;
            var mode = scalerModes[scaler];
            if (mode != UnityEngine.UI.CanvasScaler.ScaleMode.ScaleWithScreenSize
                || scaler.screenMatchMode != UnityEngine.UI.CanvasScaler.ScreenMatchMode.Shrink) continue;
            if (!portrait) { scaler.uiScaleMode = mode; continue; }
            Vector2 reference = scaler.referenceResolution;
            // (landscape: the long side across, the short side up; "Shrink"
            // takes the larger of the two ratios)
            float landscapeScale = Mathf.Max(Screen.height / reference.x, Screen.width / reference.y);
            scaler.uiScaleMode = UnityEngine.UI.CanvasScaler.ScaleMode.ConstantPixelSize;
            scaler.scaleFactor = landscapeScale;
        }
    }

    private readonly System.Collections.Generic.Dictionary<UnityEngine.UI.CanvasScaler, UnityEngine.UI.CanvasScaler.ScaleMode> scalerModes =
        new System.Collections.Generic.Dictionary<UnityEngine.UI.CanvasScaler, UnityEngine.UI.CanvasScaler.ScaleMode>();

    private void Update()
    {
        ScaleCanvases();

        // (a world playing as a tour: only while a scene with a camera shows)
        bool busy = (tours != null && tours.LandscapeLocked) || (vr != null && vr.IsActive);
        if (busy != wasBusy)
        {
            wasBusy = busy;
            Screen.autorotateToPortrait = !busy;
            // Changing what auto-rotation allows wasn't enough on Android (the
            // app stayed held in portrait): while busy, the landscape is set
            // outright, following which way up the phone is held.
            if (busy)
                Screen.orientation = Input.deviceOrientation == DeviceOrientation.LandscapeRight
                    ? ScreenOrientation.LandscapeRight : ScreenOrientation.LandscapeLeft;
            else
                Screen.orientation = ScreenOrientation.AutoRotation;
        }
        if (busy)
        {
            DeviceOrientation held = Input.deviceOrientation;
            if (held == DeviceOrientation.LandscapeLeft && Screen.orientation != ScreenOrientation.LandscapeLeft)
                Screen.orientation = ScreenOrientation.LandscapeLeft;
            else if (held == DeviceOrientation.LandscapeRight && Screen.orientation != ScreenOrientation.LandscapeRight)
                Screen.orientation = ScreenOrientation.LandscapeRight;
        }

        // The view is left to VR mode while it runs. A tour's is the
        // landscape view, set as it starts: one that started with the phone
        // upright used to keep the wider portrait view all the way through,
        // every scene far smaller than its camera was made for.
        if (vr != null && vr.IsActive) return;
        bool portrait = Screen.height > Screen.width && !busy;
        if (portrait == wasPortrait) return;
        wasPortrait = portrait;
        if (view == null) view = Camera.main;
        if (view != null) view.fieldOfView = portrait ? PortraitFov() : baseFov;
    }

    // The tall view whose width matches a landscape screen's at the base view.
    private float PortraitFov()
    {
        float halfWidth = Mathf.Tan(baseFov * 0.5f * Mathf.Deg2Rad) * LandscapeAspect;
        float aspect = (float)Screen.width / Mathf.Max(1, Screen.height);
        float fov = 2f * Mathf.Atan(halfWidth / aspect) * Mathf.Rad2Deg;
        return Mathf.Min(MaxPortraitFov, fov);
    }
}
