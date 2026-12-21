using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

// Gyro mode's on-screen d-pads (read each frame by VRModeController), mapped as
// the VR edition's thumbsticks. Left one, in the lower left corner: up/down move
// forward/back along the view, left/right strafe. Right one, just left of the
// X/R buttons: up/down move the camera up/down, left/right turn. Built at runtime from the VR
// overlay's R button so it matches the overlay's style.
//
// A finger that lands anywhere on a pad drives it until lifted, and can slide
// between the arrows without lifting: the arrow whose cell is under the finger
// is held, the corner cells hold both neighbouring arrows (diagonals), and the
// centre holds none (see GyroDpadSlide).
public class GyroDpad
{
    public GameObject root;
    public DpadHoldButton up, down, left, right;

    public const float Size = 22f;       // button size, canvas units
    public const float Gap = 2f;
    // centre of the right d-pad, from the bottom-right corner (the X/R column sits at
    // x -14), and of the left one, from the bottom-left corner
    static readonly Vector2 RightCentre = new Vector2(-64f, 34f);
    static readonly Vector2 LeftCentre = new Vector2(40f, 34f);

    public static GyroDpad Build(Button template, Transform parent, bool leftSide)
    {
        var d = new GyroDpad();
        d.root = new GameObject(leftSide ? "Gyro Dpad Left" : "Gyro Dpad", typeof(RectTransform));
        var rootRect = (RectTransform)d.root.transform;
        rootRect.SetParent(parent, false);
        rootRect.anchorMin = rootRect.anchorMax = new Vector2(leftSide ? 0f : 1f, 0f);
        rootRect.pivot = new Vector2(0.5f, 0.5f);
        rootRect.anchoredPosition = leftSide ? LeftCentre : RightCentre;
        rootRect.sizeDelta = new Vector2(3 * Size + 2 * Gap, 3 * Size + 2 * Gap);
        // invisible backing, so touches in the gaps and corners land on the pad
        // too (and not on whatever is behind it)
        var backing = d.root.AddComponent<Image>();
        backing.color = Color.clear;
        backing.raycastTarget = true;

        float step = Size + Gap;
        d.up = Make(template, rootRect, "Up", "▲", new Vector2(0f, step));
        d.down = Make(template, rootRect, "Down", "▼", new Vector2(0f, -step));
        d.left = Make(template, rootRect, "Left", "◄", new Vector2(-step, 0f));
        d.right = Make(template, rootRect, "Right", "►", new Vector2(step, 0f));
        d.root.AddComponent<GyroDpadSlide>().pad = d;
        return d;
    }

    static DpadHoldButton Make(Button template, RectTransform parent, string name, string label, Vector2 pos)
    {
        Button b = Object.Instantiate(template, parent);
        b.name = "Dpad " + name;
        b.onClick = new Button.ButtonClickedEvent();
        var rect = (RectTransform)b.transform;
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.sizeDelta = new Vector2(Size, Size);
        rect.anchoredPosition = pos;
        Text t = b.GetComponentInChildren<Text>(true);
        if (t != null) t.text = label;
        // a drawn arrow, the same size in every direction (font arrows aren't)
        OverlayIcons.Apply(b, OverlayIcons.Arrow(name));
        var hold = b.gameObject.AddComponent<DpadHoldButton>();
        hold.Init(b);
        return hold;
    }

    public void Release()
    {
        var slide = root != null ? root.GetComponent<GyroDpadSlide>() : null;
        if (slide != null) slide.ReleaseAll();
        foreach (var b in new[] { up, down, left, right })
            if (b != null) b.SetHeld(false);
    }
}

// One arrow. GyroDpadSlide sets held; the arrow shows the pressed tint while
// held (the Button's own tint follows only the finger that went down on it, so
// it's switched off and done here instead).
public class DpadHoldButton : MonoBehaviour
{
    public bool held { get; private set; }

    Graphic graphic;
    Color normal = Color.white, pressed = Color.white;
    bool tint;

    public void Init(Button b)
    {
        if (b.transition == Selectable.Transition.ColorTint && b.targetGraphic != null)
        {
            graphic = b.targetGraphic;
            normal = b.colors.normalColor * b.colors.colorMultiplier;
            pressed = b.colors.pressedColor * b.colors.colorMultiplier;
            b.transition = Selectable.Transition.None;
            graphic.CrossFadeColor(normal, 0f, true, true);
            tint = true;
        }
    }

    public void SetHeld(bool h)
    {
        if (h == held) return;
        held = h;
        if (tint && graphic != null) graphic.CrossFadeColor(h ? pressed : normal, 0.05f, true, true);
    }

    void OnDisable() { SetHeld(false); }
}

// Tracks the fingers that went down on this pad and holds the arrows under them.
public class GyroDpadSlide : MonoBehaviour
{
    [System.NonSerialized] public GyroDpad pad;   // set at runtime by GyroDpad.Build

    const int MouseId = -1;                      // editor / desktop testing
    // how far outside the pad a finger can stray before it stops driving it
    // (it starts again if the finger comes back), in canvas units
    const float Slack = GyroDpad.Size;
    readonly HashSet<int> fingers = new HashSet<int>();
    RectTransform rect;
    Camera uiCamera;

    void Awake() { rect = (RectTransform)transform; }

    void OnEnable()
    {
        Canvas c = GetComponentInParent<Canvas>();
        if (c != null) c = c.rootCanvas;
        uiCamera = c != null && c.renderMode != RenderMode.ScreenSpaceOverlay ? c.worldCamera : null;
    }

    void OnDisable() { ReleaseAll(); }

    public void ReleaseAll()
    {
        fingers.Clear();
        if (pad == null) return;
        foreach (var b in new[] { pad.up, pad.down, pad.left, pad.right })
            if (b != null) b.SetHeld(false);
    }

    void Update()
    {
        bool up = false, down = false, left = false, right = false;

        if (Input.touchSupported && Input.touchCount > 0)
        {
            for (int i = 0; i < Input.touchCount; i++)
            {
                Touch t = Input.GetTouch(i);
                if (t.phase == TouchPhase.Ended || t.phase == TouchPhase.Canceled)
                {
                    fingers.Remove(t.fingerId);
                    continue;
                }
                Track(t.fingerId, t.position, t.phase == TouchPhase.Began, ref up, ref down, ref left, ref right);
            }
            // fingers lifted without an Ended phase reaching us (app paused, etc.)
            if (fingers.Count > 0)
            {
                var live = new HashSet<int>();
                for (int i = 0; i < Input.touchCount; i++) live.Add(Input.GetTouch(i).fingerId);
                fingers.IntersectWith(live);
            }
        }
        else if (!Input.touchSupported)
        {
            if (Input.GetMouseButton(0))
                Track(MouseId, Input.mousePosition, Input.GetMouseButtonDown(0), ref up, ref down, ref left, ref right);
            else
                fingers.Remove(MouseId);
        }
        else
        {
            fingers.Clear();
        }

        pad.up.SetHeld(up);
        pad.down.SetHeld(down);
        pad.left.SetHeld(left);
        pad.right.SetHeld(right);
    }

    void Track(int id, Vector2 screen, bool began, ref bool up, ref bool down, ref bool left, ref bool right)
    {
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rect, screen, uiCamera, out Vector2 p))
            return;
        // the pad's centre, whatever its pivot
        p -= rect.rect.center;
        Vector2 half = rect.rect.size * 0.5f;

        if (began)
        {
            if (Mathf.Abs(p.x) <= half.x && Mathf.Abs(p.y) <= half.y) fingers.Add(id);
            else return;
        }
        if (!fingers.Contains(id)) return;
        if (Mathf.Abs(p.x) > half.x + Slack || Mathf.Abs(p.y) > half.y + Slack) return;

        // 3x3 cells; the middle column/row is one button wide (plus half the gap each side)
        float edge = (GyroDpad.Size + GyroDpad.Gap) * 0.5f;
        int cx = p.x > edge ? 1 : p.x < -edge ? -1 : 0;
        int cy = p.y > edge ? 1 : p.y < -edge ? -1 : 0;
        if (cy > 0) up = true;
        if (cy < 0) down = true;
        if (cx > 0) right = true;
        if (cx < 0) left = true;
    }
}
