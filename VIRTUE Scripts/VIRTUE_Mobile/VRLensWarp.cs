using UnityEngine;

// Lens correction for VR mode in a Cardboard-style viewer.
//
// A viewer's lenses magnify with pincushion distortion: a point on the
// screen r (in tan-angle units: distance from the lens axis divided by the
// screen-to-lens distance) from the lens centre is seen at tan-angle
//     f(r) = r * (1 + k1 r^2 + k2 r^4).
// So each eye camera renders into a square texture, and the screen shows
// that texture on a grid where the vertex at r samples the scene direction
// at f(r) -- the "fish-eye" (barrel) image that the lens straightens out
// again. Everything past the lens's circle fades to black.
//
// The lens centres are the eye positions from VRModeController's eye
// distance setting (normalized screen x); strength scales k1 and k2
// (0 = no warp, 1 = the default lens). All of this is built in code; the
// scene is untouched.
public class VRLensWarp : MonoBehaviour
{
    // Cardboard viewer defaults (the 2015 "Cardboard 2" profile): distance
    // from the screen to the lenses, and the lens's distortion coefficients.
    // Viewers differ; strength lets the user tune k1/k2 by eye.
    public float screenToLensMeters = 0.039f;
    public float k1 = 0.34f;
    public float k2 = 0.55f;

    // Where the lenses sit vertically. Without a scanned viewer they're taken
    // as centred on the screen; a viewer's QR code says whether the phone
    // rests on a bottom (or top) tray and how far above it the lenses are.
    public CardboardViewerProfile.Alignment verticalAlignment = CardboardViewerProfile.Alignment.Center;
    public float trayToLensMeters = 0.035f;
    // The lens's own field of view (degrees from its centre; 0 = no limit):
    // the image is faded out where the lens can't show it.
    public float lensFieldOfViewDegrees = 0f;
    // Phones' screen edge below the picture, as the Cardboard SDK assumes.
    private const float ScreenBorderMeters = 0.003f;

    // Applies a scanned viewer's lens settings.
    public void ApplyViewer(CardboardViewerProfile viewer)
    {
        screenToLensMeters = viewer.ScreenToLens;
        k1 = viewer.Distortion.Length > 0 ? viewer.Distortion[0] : 0f;
        k2 = viewer.Distortion.Length > 1 ? viewer.Distortion[1] : 0f;
        verticalAlignment = viewer.VerticalAlignment;
        trayToLensMeters = viewer.TrayToLens;
        float fov = 0f;
        foreach (float a in viewer.FieldOfView) fov = Mathf.Max(fov, a);
        lensFieldOfViewDegrees = fov;
        builtStrength = float.NaN;   // forces a rebuild
        if (Active) Refresh();
    }

    // The screen's real pixel density. Android's own figure (xdpi/ydpi) is
    // used where possible: Unity's Screen.dpi can be a rounded density bucket.
    private static Vector2 dpi;
    public static Vector2 ScreenDpi
    {
        get
        {
            if (dpi.x > 50f && dpi.y > 50f) return dpi;
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var scanner = new AndroidJavaClass("com.Quantanaut.VIRTUE.viewer.ViewerScanner"))
                {
                    string[] parts = scanner.CallStatic<string>("screenDpi", activity).Split(',');
                    dpi = new Vector2(float.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture),
                                      float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture));
                }
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[VRLensWarp] Couldn't read the screen density: " + e.Message);
            }
#endif
            if (!(dpi.x > 50f && dpi.y > 50f))
            {
                float d = Screen.dpi > 50f ? Screen.dpi : 400f;
                dpi = new Vector2(d, d);
            }
            return dpi;
        }
    }

    // Grid resolution per eye. Fine enough that the fade at the lens edge
    // and the warp both look smooth.
    private const int GridX = 64;
    private const int GridY = 64;
    // Fraction of the lens radius over which the edge fades to black.
    private const float EdgeFade = 0.04f;
    // Where the warp meshes live: far from any model, on their own layer.
    private static readonly Vector3 Origin = new Vector3(0f, -200000f, 0f);

    private Camera left, right, warpCamera;
    private RenderTexture leftTexture, rightTexture;
    private GameObject leftMesh, rightMesh;
    private Material leftMaterial, rightMaterial;
    private int layer = -1;
    private int leftMaskBefore, rightMaskBefore;

    private float leftCenterX, rightCenterX, strength = 1f;
    private int builtWidth, builtHeight;
    private float builtLeft, builtRight, builtStrength = float.NaN;

    public bool Active { get; private set; }

    // Starts rendering through the lens correction: the two eye cameras
    // draw into textures, and a warp camera draws those to the screen.
    public void Begin(Camera leftEye, Camera rightEye)
    {
        if (Active) End();
        left = leftEye;
        right = rightEye;
        layer = FreeLayer();
        if (layer < 0)
        {
            Debug.LogWarning("[VRLensWarp] No free layer for the warp meshes; lens correction is off.");
            return;
        }

        leftMaskBefore = left.cullingMask;
        rightMaskBefore = right.cullingMask;
        left.cullingMask &= ~(1 << layer);
        right.cullingMask &= ~(1 << layer);

        var camObject = new GameObject("VR Lens Warp Camera");
        camObject.transform.SetParent(transform, false);
        camObject.transform.position = Origin;
        camObject.transform.rotation = Quaternion.identity;
        warpCamera = camObject.AddComponent<Camera>();
        warpCamera.orthographic = true;
        warpCamera.clearFlags = CameraClearFlags.SolidColor;
        warpCamera.backgroundColor = Color.black;
        warpCamera.cullingMask = 1 << layer;
        warpCamera.nearClipPlane = 0.1f;
        warpCamera.farClipPlane = 100f;
        warpCamera.depth = Mathf.Max(left.depth, right.depth) + 1f;
        warpCamera.allowHDR = false;
        warpCamera.allowMSAA = false;

        leftMaterial = NewMaterial();
        rightMaterial = NewMaterial();
        leftMesh = NewMeshObject("VR Lens Warp (left)", leftMaterial);
        rightMesh = NewMeshObject("VR Lens Warp (right)", rightMaterial);

        Active = true;
        builtWidth = builtHeight = 0;   // forces textures and meshes to be built
        Refresh();
    }

    public void End()
    {
        if (left != null) { left.targetTexture = null; left.cullingMask = leftMaskBefore; left.rect = new Rect(0f, 0f, 1f, 1f); }
        if (right != null) { right.targetTexture = null; right.cullingMask = rightMaskBefore; }
        if (warpCamera != null) Destroy(warpCamera.gameObject);
        if (leftMesh != null) Destroy(leftMesh);
        if (rightMesh != null) Destroy(rightMesh);
        if (leftMaterial != null) Destroy(leftMaterial);
        if (rightMaterial != null) Destroy(rightMaterial);
        ReleaseTextures();
        Active = false;
    }

    // The two lens centres (normalized screen x) and the warp strength.
    public void SetLayout(float leftCenter, float rightCenter, float warpStrength)
    {
        leftCenterX = leftCenter;
        rightCenterX = rightCenter;
        strength = Mathf.Max(0f, warpStrength);
        if (Active) Refresh();
    }

    void LateUpdate()
    {
        // Rotation or a resized window: rebuild for the new screen.
        if (Active && (Screen.width != builtWidth || Screen.height != builtHeight)) Refresh();
    }

    void OnDestroy() => End();

    private void Refresh()
    {
        if (!Active) return;
        int w = Screen.width, h = Screen.height;
        bool screenChanged = w != builtWidth || h != builtHeight;
        if (!screenChanged && leftCenterX == builtLeft && rightCenterX == builtRight && strength == builtStrength) return;

        if (screenChanged)
        {
            ReleaseTextures();
            // Square, a little sharper than the screen: the warp stretches the
            // middle of the image.
            int size = Mathf.Clamp(Mathf.RoundToInt(h * 1.25f), 256, 2048);
            leftTexture = NewTexture(size);
            rightTexture = NewTexture(size);
            left.targetTexture = leftTexture;
            right.targetTexture = rightTexture;
            left.rect = right.rect = new Rect(0f, 0f, 1f, 1f);
            leftMaterial.mainTexture = leftTexture;
            rightMaterial.mainTexture = rightTexture;
            warpCamera.orthographicSize = h * 0.5f;
        }

        // Physical size of a pixel, to turn screen distances into tan-angles.
        Vector2 screenDpi = ScreenDpi;
        float metersPerPixelY = 0.0254f / screenDpi.y;
        float tanPerPixel = (0.0254f / ((screenDpi.x + screenDpi.y) * 0.5f)) / screenToLensMeters;

        // Lens height on the screen (pixels from the bottom).
        float lensY = h * 0.5f;
        if (verticalAlignment == CardboardViewerProfile.Alignment.Bottom)
            lensY = (trayToLensMeters - ScreenBorderMeters) / metersPerPixelY;
        else if (verticalAlignment == CardboardViewerProfile.Alignment.Top)
            lensY = h - (trayToLensMeters - ScreenBorderMeters) / metersPerPixelY;
        lensY = Mathf.Clamp(lensY, 0f, h);

        // The lens circle reaches the top and bottom of the screen, or the
        // edge of the lens's own field of view if that's nearer.
        float rMax = h * 0.5f * tanPerPixel;
        if (lensFieldOfViewDegrees > 1f && lensFieldOfViewDegrees < 89f)
            rMax = Mathf.Min(rMax, Undistort(Mathf.Tan(lensFieldOfViewDegrees * Mathf.Deg2Rad), rMax));
        float tMax = Distort(rMax);
        float fov = 2f * Mathf.Atan(tMax) * Mathf.Rad2Deg;
        left.fieldOfView = right.fieldOfView = Mathf.Clamp(fov, 20f, 170f);

        BuildMesh(leftMesh, 0f, 0.5f, leftCenterX, lensY, w, h, tanPerPixel, rMax, tMax);
        BuildMesh(rightMesh, 0.5f, 1f, rightCenterX, lensY, w, h, tanPerPixel, rMax, tMax);

        builtWidth = w; builtHeight = h;
        builtLeft = leftCenterX; builtRight = rightCenterX; builtStrength = strength;
    }

    private float Distort(float r)
    {
        float r2 = r * r;
        return r * (1f + strength * (k1 * r2 + k2 * r2 * r2));
    }

    // The r (up to hi) that Distort takes to t, by bisection; hi if t is out of reach.
    private float Undistort(float t, float hi)
    {
        if (Distort(hi) <= t) return hi;
        float lo = 0f;
        for (int i = 0; i < 40; i++)
        {
            float mid = 0.5f * (lo + hi);
            if (Distort(mid) < t) lo = mid; else hi = mid;
        }
        return 0.5f * (lo + hi);
    }

    // One eye's grid over its half of the screen (normalized x from x0 to
    // x1), centred on the lens at normalized x cx and lensY pixels up.
    private void BuildMesh(GameObject target, float x0, float x1, float cx, float lensY, int w, int h,
                           float tanPerPixel, float rMax, float tMax)
    {
        var vertices = new Vector3[(GridX + 1) * (GridY + 1)];
        var uv = new Vector2[vertices.Length];
        var colors = new Color[vertices.Length];
        float lensX = cx * w;

        for (int j = 0, k = 0; j <= GridY; j++)
        {
            float py = h * (float)j / GridY;
            for (int i = 0; i <= GridX; i++, k++)
            {
                float px = w * Mathf.Lerp(x0, x1, (float)i / GridX);
                vertices[k] = new Vector3(px - w * 0.5f, py - h * 0.5f, 10f);

                Vector2 d = new Vector2(px - lensX, py - lensY) * tanPerPixel;
                float r = d.magnitude;
                Vector2 e = r > 1e-6f ? d * (Distort(r) / r) : Vector2.zero;
                uv[k] = new Vector2(0.5f + 0.5f * e.x / tMax, 0.5f + 0.5f * e.y / tMax);

                float fade = Mathf.Clamp01((rMax - r) / (EdgeFade * rMax));
                colors[k] = new Color(fade, fade, fade, 1f);
            }
        }

        var triangles = new int[GridX * GridY * 6];
        for (int j = 0, t = 0; j < GridY; j++)
        {
            for (int i = 0; i < GridX; i++)
            {
                int a = j * (GridX + 1) + i, b = a + 1, c = a + GridX + 1, dd = c + 1;
                triangles[t++] = a; triangles[t++] = c; triangles[t++] = b;
                triangles[t++] = b; triangles[t++] = c; triangles[t++] = dd;
            }
        }

        Mesh mesh = target.GetComponent<MeshFilter>().sharedMesh;
        mesh.Clear();
        mesh.vertices = vertices;
        mesh.uv = uv;
        mesh.colors = colors;
        mesh.triangles = triangles;
        mesh.bounds = new Bounds(Vector3.zero, new Vector3(w * 2f, h * 2f, 100f));
    }

    private GameObject NewMeshObject(string name, Material material)
    {
        var go = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer));
        go.layer = layer;
        go.transform.SetParent(transform, false);
        go.transform.position = Origin;
        go.transform.rotation = Quaternion.identity;
        go.GetComponent<MeshFilter>().sharedMesh = new Mesh { name = name };
        var r = go.GetComponent<MeshRenderer>();
        r.sharedMaterial = material;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        r.receiveShadows = false;
        return go;
    }

    // Texture times vertex colour (the colours fade the lens edge to black),
    // opaque: Assets/Resources/Shaders/VRLensWarp.shader (in Resources, so
    // builds include it).
    private static Material NewMaterial()
    {
        Shader shader = Shader.Find("Hidden/VIRTUE/VRLensWarp");
        if (shader == null) shader = Resources.Load<Shader>("Shaders/VRLensWarp");
        if (shader == null) shader = Shader.Find("Unlit/Texture");
        return new Material(shader) { name = "VR Lens Warp" };
    }

    private static RenderTexture NewTexture(int size)
    {
        var rt = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32)
        {
            name = "VR Eye",
            antiAliasing = Mathf.Max(1, QualitySettings.antiAliasing),
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp,
        };
        rt.Create();
        return rt;
    }

    private void ReleaseTextures()
    {
        if (leftTexture != null) { leftTexture.Release(); Destroy(leftTexture); leftTexture = null; }
        if (rightTexture != null) { rightTexture.Release(); Destroy(rightTexture); rightTexture = null; }
    }

    // A layer with no name (unused by the project), from the top down.
    private static int FreeLayer()
    {
        for (int i = 31; i >= 8; i--)
            if (string.IsNullOrEmpty(LayerMask.LayerToName(i))) return i;
        return -1;
    }
}
