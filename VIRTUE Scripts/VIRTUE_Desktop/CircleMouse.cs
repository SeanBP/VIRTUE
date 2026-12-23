using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using VirtueCore.Shared;

// Circle Camera's mouse controls, in place of the camera menu's sliders:
//   scroll wheel              moves the camera in or out (the radius)
//   left drag, up and down    raises or lowers it (the height)
//   left drag, left and right moves it around the circle
//   right drag, left and right sets the speed and direction: from the
//                             speed it had, faster the further the drag,
//                             through a stop (it holds still near zero) to
//                             the other way
// As with Orbit Mode, the scene follows the pointer: dragging right turns
// it right. The cursor stays free while circling (OrbitMouse.
// KeepsCursorFree), with the menu open or closed, and these work in either
// mouse mode; not over a menu, in a tour, or with a window open.
//
// The scene's three sliders (Camera Radius, Height and Speed) are kept,
// hidden (PauseMenu), and moved here: they hold the values, their limits
// and their calls into PlayerController, and are saved as before.
public class CircleMouse : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (FindAnyObjectByType<PlayerController>(FindObjectsInactive.Include) == null) return;
        new GameObject("CircleMouse").AddComponent<CircleMouse>();
    }

    private const float DegreesPerPixel = 0.3f;     // as Orbit Mode's
    private const float HeightDegrees = 85f / 15f;  // the camera's tilt per unit of height (PlayerController)
    private const float ZoomPerNotch = 0.12f;
    private const float SpeedPerPixel = 0.003f;     // radians a second, per pixel
    private const float Stop = 0.02f;               // speeds this close to zero are a stop

    private PlayerController player;
    private CameraController cam;
    private PauseMenu pause;
    private Slider radius, height, speed;
    private int drag = -1;
    private Vector2 lastMouse, downMouse;
    private float downSpeed;
    private bool wasCircling;

    private void Start()
    {
        player = FindAnyObjectByType<PlayerController>(FindObjectsInactive.Include);
        cam = FindAnyObjectByType<CameraController>(FindObjectsInactive.Include);
        pause = FindAnyObjectByType<PauseMenu>(FindObjectsInactive.Include);
        if (pause != null && pause.cameraMenu != null)
        {
            Transform menu = pause.cameraMenu.transform;
            radius = menu.Find("Camera Radius")?.GetComponent<Slider>();
            height = menu.Find("Camera Height")?.GetComponent<Slider>();
            speed = menu.Find("Camera Speed")?.GetComponent<Slider>();
        }
    }

    private bool Circling => player != null && cam != null && player.Circling && !cam.InTour;

    private bool Usable =>
        Circling && Cursor.lockState != CursorLockMode.Locked
        && !FileBrowser.IsOpen && !CreditsView.IsOpen;

    private void Update()
    {
        bool circling = Circling;
        // Circling ended with the menu closed: back to looking around with
        // the mouse, unless Orbit Mode keeps the cursor free anyway.
        if (wasCircling && !circling && pause != null && !pause.GameIsPaused
            && cam != null && !cam.InTour && !OrbitMouse.KeepsCursorFree)
            Cursor.lockState = CursorLockMode.Locked;
        wasCircling = circling;

        if (!Usable)
        {
            drag = -1;
            return;
        }

        Vector2 mouse = Input.mousePosition;
        bool overUi = OverMenu(mouse);

        if (drag < 0)
        {
            for (int b = 0; b < 2; b++)
            {
                if (!Input.GetMouseButtonDown(b) || overUi) continue;
                drag = b;
                lastMouse = downMouse = mouse;
                downSpeed = speed != null ? speed.value : 0f;
                break;
            }
        }
        else if (!Input.GetMouseButton(drag))
            drag = -1;
        else
        {
            Vector2 delta = mouse - lastMouse;
            lastMouse = mouse;
            if (drag == 0 && delta.sqrMagnitude > 0f) Move(delta);
            else if (drag == 1) SetSpeed(mouse.x - downMouse.x);
        }

        float scroll = Input.mouseScrollDelta.y;
        if (scroll != 0f && !overUi && radius != null)
            radius.value = Mathf.Clamp(radius.value * Mathf.Pow(1f - ZoomPerNotch, scroll), radius.minValue, radius.maxValue);
    }

    // Around the circle and up or down, the scene following the pointer.
    private void Move(Vector2 delta)
    {
        float k = DegreesPerPixel * Mathf.Max(0.1f, cam.LookSensitivity);
        player.TurnCircle(-delta.x * k * Mathf.Deg2Rad);
        if (height != null)
            height.value = Mathf.Clamp(height.value - delta.y * k / HeightDegrees, height.minValue, height.maxValue);
    }

    private void SetSpeed(float dx)
    {
        if (speed == null) return;
        float s = Mathf.Clamp(downSpeed - dx * SpeedPerPixel, speed.minValue, speed.maxValue);
        if (Mathf.Abs(s) < Stop) s = 0f;
        speed.value = s;
    }

    // Over a menu, as Orbit Mode counts it (OrbitMouse.OverMenu).
    private readonly System.Collections.Generic.List<RaycastResult> hits = new System.Collections.Generic.List<RaycastResult>();
    private bool OverMenu(Vector2 mouse)
    {
        if (EventSystem.current == null) return false;
        var pointer = new PointerEventData(EventSystem.current) { position = mouse };
        hits.Clear();
        EventSystem.current.RaycastAll(pointer, hits);
        foreach (RaycastResult h in hits)
        {
            GameObject go = h.gameObject;
            if (go.GetComponentInParent<Selectable>() != null || go.GetComponentInParent<ScrollRect>() != null) return true;
            var image = go.GetComponent<Image>();
            if (image != null && image.enabled && image.color.a > 0.01f) return true;
        }
        return false;
    }

#if VIRTUE_DEV
    // For checks (DevClicks): "CircleMouse.DevMove=dx,dy" (pixels),
    // "CircleMouse.DevSpeed=dx" (a right drag that far from its start),
    // "CircleMouse.DevZoom=notches". Each logs the values after.
    public void DevMove(string s) { string[] a = s.Split(','); if (Usable) Move(new Vector2(F(a[0]), F(a[1]))); Log("move " + s); }
    public void DevSpeed(string s) { if (Usable) { downSpeed = speed != null ? speed.value : 0f; SetSpeed(F(s)); } Log("speed " + s); }
    public void DevZoom(string s)
    {
        if (Usable && radius != null)
            radius.value = Mathf.Clamp(radius.value * Mathf.Pow(1f - ZoomPerNotch, F(s)), radius.minValue, radius.maxValue);
        Log("zoom " + s);
    }
    private static float F(string s) => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
    private void Log(string what) =>
        Debug.Log($"CircleMouse {what}: usable={Usable} radius={(radius != null ? radius.value : -1f):F2} "
                  + $"height={(height != null ? height.value : -1f):F2} speed={(speed != null ? speed.value : -1f):F3} lock={Cursor.lockState}");
#endif
}
