using UnityEngine;
using UnityEngine.EventSystems;
using VirtueCore.Shared;

// Orbit Mode: CAD-style mouse controls, switched on in the camera menu
// (its button beside Fullscreen; Fly Mode, the usual look-around, is the
// other way). The cursor stays free, menu open or closed, and
//   left or middle drag      circles the camera around the pivot
//   right drag, Shift + left or middle drag, Ctrl + middle drag   pans
//   scroll wheel             zooms toward the pointer
//   double-click             makes what was clicked the pivot, turning to it
//   middle double-click      the starting view (Reset Camera), pivot at the centre
// The pivot is the centre (the origin) until it's moved by panning or a
// double-click. The keys move the camera as always (the pivot stays put).
//
// The camera is the player's, as PlayerController and CameraController
// have it: the player's position (the camera 1 cm behind it), its turn
// about the vertical, and the camera pivot's tilt (kept within the
// controller's limits, so up stays up). Only in the free view: not in a
// fixed or circling view, a tour, a platformer level (gravity) or while R
// has locked the cursor for looking around.
[DefaultExecutionOrder(-100)]   // before the camera follows the player
public class OrbitMouse : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (FindAnyObjectByType<PlayerController>(FindObjectsInactive.Include) == null) return;
        new GameObject("OrbitMouse").AddComponent<OrbitMouse>();
    }

    private const string Key = "controls.orbitMouse";
    private const float DegreesPerPixel = 0.3f;
    private const float ZoomPerNotch = 0.15f;
    private const float DoubleClickTime = 0.35f, DoubleClickPixels = 5f;
    private const float TurnTime = 0.3f;

    public static bool On { get; private set; }

    // The cursor stays free when the menu closes (PauseMenu.Resume): in
    // Orbit Mode, and while circling (CircleMouse).
    public static bool KeepsCursorFree => instance != null && instance.player != null && !instance.player.GravityOn
                                          && (On || instance.player.Circling);

    public static void Toggle()
    {
        On = !On;
        SavedSettings.SetBool(Key, On);
        if (instance != null) instance.drag = -1;
    }

    private static OrbitMouse instance;
    private PlayerController player;
    private CameraController cam;
    private Camera view;

    // What the camera circles: kept in data space, since Lite's floating
    // origin (WorldOrigin) moves render space; Desktop's never moves.
    private Vector3 pivotWorld;
    private Vector3 pivot
    {
        get => WorldOrigin.ToRender(pivotWorld);
        set => pivotWorld = WorldOrigin.ToWorld(value);
    }
    private int drag = -1;                     // the mouse button dragging
    private Vector2 lastMouse, downMouse;
    private readonly float[] lastClick = { -1f, -1f, -1f };
    private readonly Vector2[] lastClickAt = new Vector2[3];

    // Turning to a double-clicked point.
    private bool turning;
    private float turnTime, fromYaw, fromPitch, toYaw, toPitch;

    private void Awake()
    {
        instance = this;
        On = SavedSettings.GetBool(Key, false);
    }

    private void Start()
    {
        player = FindAnyObjectByType<PlayerController>(FindObjectsInactive.Include);
        cam = FindAnyObjectByType<CameraController>(FindObjectsInactive.Include);
        view = cam != null ? cam.mainCamera : Camera.main;
        if (player != null) player.Respawned += () => { pivotWorld = Vector3.zero; turning = false; };
        SavedSettings.Register(this, () => SavedSettings.SetBool(Key, On));
    }

    private bool Usable =>
        On && player != null && cam != null && view != null && cam.pivot != null
        && Cursor.lockState != CursorLockMode.Locked
        && !FileBrowser.IsOpen && !CreditsView.IsOpen
        && player.FreeView && !player.GravityOn && !cam.InTour;

    private void Update()
    {
        if (!Usable)
        {
            drag = -1;
            turning = false;
            return;
        }

        Vector2 mouse = Input.mousePosition;
        bool overUi = OverMenu(mouse);
        bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);

        for (int b = 0; b < 3 && drag < 0; b++)
        {
            if (!Input.GetMouseButtonDown(b) || overUi) continue;
            drag = b;
            lastMouse = downMouse = mouse;
            if (b != 1 && Time.unscaledTime - lastClick[b] < DoubleClickTime
                && (mouse - lastClickAt[b]).magnitude < DoubleClickPixels)
            {
                lastClick[b] = -1f;
                drag = -1;
                if (b == 0) PivotAt(mouse);
                else StartingView();
                return;
            }
        }

        if (drag >= 0)
        {
            if (!Input.GetMouseButton(drag))
            {
                // A click (not a drag) counts toward a double-click.
                if ((mouse - downMouse).magnitude < DoubleClickPixels)
                {
                    lastClick[drag] = Time.unscaledTime;
                    lastClickAt[drag] = mouse;
                }
                drag = -1;
            }
            else
            {
                Vector2 delta = mouse - lastMouse;
                lastMouse = mouse;
                if (delta.sqrMagnitude > 0f)
                {
                    turning = false;
                    bool pan = drag == 1 || shift || (drag == 2 && ctrl);
                    if (pan) Pan(delta);
                    else Orbit(delta);
                }
            }
        }

        float scroll = Input.mouseScrollDelta.y;
        if (scroll != 0f && !overUi) Zoom(scroll, mouse);

        if (turning) Turn();
    }

    // Over a menu: a control (button, slider, list) or a visible panel. Not
    // the scene's invisible full-screen containers (NavigationContainer,
    // TourTextContainer, the menus' MenuContainer) or the HUD's text, which
    // also take the pointer (EventSystem.IsPointerOverGameObject counts them).
    private readonly System.Collections.Generic.List<RaycastResult> hits = new System.Collections.Generic.List<RaycastResult>();
    private bool OverMenu(Vector2 mouse)
    {
        if (EventSystem.current == null) return false;
        var pointer = new PointerEventData(EventSystem.current) { position = mouse };
        hits.Clear();
        EventSystem.current.RaycastAll(pointer, hits);
        foreach (RaycastResult h in hits)
            if (Blocks(h.gameObject)) return true;
        return false;
    }

    private static bool Blocks(GameObject go)
    {
        if (go.GetComponentInParent<UnityEngine.UI.Selectable>() != null
            || go.GetComponentInParent<UnityEngine.UI.ScrollRect>() != null)
            return true;
        var image = go.GetComponent<UnityEngine.UI.Image>();
        return image != null && image.enabled && image.color.a > 0.01f;
    }

    // ---- The camera's pose ----
    private struct Pose
    {
        public Vector3 position;   // the camera's
        public float yaw, pitch;
        public Quaternion Rotation => Quaternion.Euler(pitch, yaw, 0f);
    }

    private Pose Read()
    {
        Transform body = player.player.transform;
        float pitch = cam.pivot.localEulerAngles.x;
        if (pitch > 180f) pitch -= 360f;
        var p = new Pose { yaw = body.eulerAngles.y, pitch = pitch };
        p.position = body.position - p.Rotation * cam.offset;
        return p;
    }

    private void Write(Pose p)
    {
        p.pitch = Mathf.Clamp(p.pitch, cam.minViewAngle, cam.maxViewAngle);
        Transform body = player.player.transform;
        bool was = player.controller != null && player.controller.enabled;
        if (was) player.controller.enabled = false;
        body.position = p.position + p.Rotation * cam.offset;
        body.rotation = Quaternion.Euler(0f, p.yaw, 0f);
        cam.pivot.localRotation = Quaternion.Euler(p.pitch, 0f, 0f);
        if (was) player.controller.enabled = true;
    }

    // ---- Moves ----
    // As if the scene were grabbed: dragging right turns it right (the
    // camera goes left around the pivot), dragging up tips its near side up.
    private void Orbit(Vector2 delta)
    {
        Pose p = Read();
        float k = DegreesPerPixel * Mathf.Max(0.1f, cam.LookSensitivity);
        float yaw = delta.x * k;
        float pitch = Mathf.Clamp(p.pitch - delta.y * k, cam.minViewAngle, cam.maxViewAngle) - p.pitch;

        Vector3 offset = Quaternion.AngleAxis(yaw, Vector3.up) * (p.position - pivot);
        p.yaw += yaw;
        Vector3 right = Quaternion.Euler(0f, p.yaw, 0f) * Vector3.right;
        offset = Quaternion.AngleAxis(pitch, right) * offset;
        p.pitch += pitch;
        p.position = pivot + offset;
        Write(p);
    }

    // The scene follows the pointer, at the pivot's depth.
    private void Pan(Vector2 delta)
    {
        Pose p = Read();
        Quaternion r = p.Rotation;
        float depth = Mathf.Max(Vector3.Dot(pivot - p.position, r * Vector3.forward), 0.05f);
        float perPixel = 2f * depth * Mathf.Tan(view.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1, Screen.height);
        Vector3 move = -(r * Vector3.right * delta.x + r * Vector3.up * delta.y) * perPixel;
        p.position += move;
        pivot += move;
        Write(p);
    }

    // Toward (or away from) what's under the pointer, a share of the way to
    // the pivot each notch, so it slows as it nears and never passes it.
    private void Zoom(float notches, Vector2 mouse)
    {
        Pose p = Read();
        Vector3 dir = view.ScreenPointToRay(mouse).direction;
        float distance = Mathf.Max((pivot - p.position).magnitude, 0.05f);
        float step = Mathf.Clamp(notches * ZoomPerNotch, -2f, 0.9f) * distance;
        p.position += dir * step;
        Write(p);
    }

    // The nearest thing under the pointer becomes the pivot, and the camera
    // turns (staying where it is) to face it.
    private void PivotAt(Vector2 mouse)
    {
        if (!ScenePick.Pick(view, mouse, player.player.transform, out Vector3 hit)) return;
        pivot = hit;
        Pose p = Read();
        Vector3 look = hit - p.position;
        if (look.sqrMagnitude < 1e-8f) return;
        fromYaw = p.yaw;
        fromPitch = p.pitch;
        toYaw = fromYaw + Mathf.DeltaAngle(fromYaw, Mathf.Atan2(look.x, look.z) * Mathf.Rad2Deg);
        float flat = new Vector2(look.x, look.z).magnitude;
        toPitch = Mathf.Clamp(-Mathf.Atan2(look.y, flat) * Mathf.Rad2Deg, cam.minViewAngle, cam.maxViewAngle);
        turnTime = 0f;
        turning = true;
    }

    private void Turn()
    {
        turnTime += Time.unscaledDeltaTime;
        float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(turnTime / TurnTime));
        Pose p = Read();
        p.yaw = Mathf.Lerp(fromYaw, toYaw, t);
        p.pitch = Mathf.Lerp(fromPitch, toPitch, t);
        Write(p);
        if (t >= 1f) turning = false;
    }

    private void StartingView()
    {
        turning = false;
        pivotWorld = Vector3.zero;
        player.ResetPosition();
        cam.pivot.localRotation = Quaternion.identity;   // level, facing the centre
    }

#if VIRTUE_DEV
    // For checks (DevClicks), the pointer given as fractions of the screen:
    // "OrbitMouse.DevOrbit=dx,dy" (pixels), "OrbitMouse.DevPan=dx,dy",
    // "OrbitMouse.DevZoom=notches,x,y", "OrbitMouse.DevPivot=x,y",
    // "OrbitMouse.DevToggle". Each logs the pose after.
    public void DevToggle() { Toggle(); Debug.Log("OrbitMouse: on=" + On); }
    public void DevStartingView() { if (Usable) StartingView(); Log("starting view"); }
    public void DevLog() => Log("now");
    // Why it would or wouldn't take the mouse: each condition, and the UI
    // under a few points of the screen.
    public void DevWhy()
    {
        Debug.Log($"OrbitMouse why: on={On} lock={Cursor.lockState} browser={FileBrowser.IsOpen} credits={CreditsView.IsOpen} "
            + $"free={(player != null ? player.FreeView.ToString() : "-")} gravity={(player != null ? player.GravityOn.ToString() : "-")} "
            + $"tour={(cam != null ? cam.InTour.ToString() : "-")} usable={Usable}");
        if (EventSystem.current == null) { Debug.Log("OrbitMouse why: no EventSystem"); return; }
        foreach (Vector2 f in new[] { new Vector2(0.5f, 0.5f), new Vector2(0.25f, 0.5f), new Vector2(0.5f, 0.25f), new Vector2(0.75f, 0.75f), new Vector2(0.2f, 0.8f), new Vector2(0.9f, 0.15f) })
        {
            var data = new PointerEventData(EventSystem.current) { position = ScreenAt(f.x, f.y) };
            var hits = new System.Collections.Generic.List<RaycastResult>();
            EventSystem.current.RaycastAll(data, hits);
            string names = "";
            foreach (RaycastResult h in hits) names += " | " + Path(h.gameObject.transform);
            Debug.Log($"OrbitMouse why: UI at {f}: {hits.Count}{names}; blocks={OverMenu(data.position)}");
        }
    }
    private static string Path(Transform t) => t.parent == null ? t.name : Path(t.parent) + "/" + t.name;
    public void DevOrbit(string s) { if (Usable) Orbit(V2(s)); Log("orbit " + s); }
    public void DevPan(string s) { if (Usable) Pan(V2(s)); Log("pan " + s); }
    public void DevZoom(string s)
    {
        string[] a = s.Split(',');
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        if (Usable) Zoom(float.Parse(a[0], inv), ScreenAt(float.Parse(a[1], inv), float.Parse(a[2], inv)));
        Log("zoom " + s);
    }
    public void DevPivot(string s)
    {
        Vector2 f = V2(s);
        if (Usable) PivotAt(ScreenAt(f.x, f.y));
        Log("pivot " + s);
    }
    private static Vector2 ScreenAt(float x, float y) => new Vector2(x * Screen.width, y * Screen.height);
    private static Vector2 V2(string s)
    {
        string[] a = s.Split(',');
        return new Vector2(float.Parse(a[0], System.Globalization.CultureInfo.InvariantCulture),
                           float.Parse(a[1], System.Globalization.CultureInfo.InvariantCulture));
    }
    private void Log(string what)
    {
        if (!Usable) { Debug.Log("OrbitMouse " + what + ": not usable"); return; }
        Pose p = Read();
        Debug.Log($"OrbitMouse {what}: camera {WorldOrigin.ToWorld(p.position).ToString("F3")} yaw {p.yaw:F1} pitch {p.pitch:F1} pivot {pivotWorld.ToString("F3")} turning {turning}");
    }
#endif
}
