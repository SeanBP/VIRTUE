using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

// Gyro mode's on-screen d-pads (read each frame by VRModeController), mapped as
// the VR edition's thumbsticks. Left one, in the lower left corner: up/down move
// forward/back along the view, left/right strafe. Right one, just left of the
// X/R buttons: up/down move the camera up/down, left/right turn. Built at runtime from the VR
// overlay's R button so it matches the overlay's style.
public class GyroDpad
{
    public GameObject root;
    public DpadHoldButton up, down, left, right;

    const float Size = 22f;       // button size, canvas units
    const float Gap = 2f;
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

        float step = Size + Gap;
        d.up = Make(template, rootRect, "Up", "▲", new Vector2(0f, step));
        d.down = Make(template, rootRect, "Down", "▼", new Vector2(0f, -step));
        d.left = Make(template, rootRect, "Left", "◄", new Vector2(-step, 0f));
        d.right = Make(template, rootRect, "Right", "►", new Vector2(step, 0f));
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
        return b.gameObject.AddComponent<DpadHoldButton>();
    }

    public void Release()
    {
        foreach (var b in new[] { up, down, left, right })
            if (b != null) b.held = false;
    }
}

// Held while a finger is down on the button (and still over it).
public class DpadHoldButton : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerExitHandler
{
    public bool held;

    public void OnPointerDown(PointerEventData e) { held = true; }
    public void OnPointerUp(PointerEventData e) { held = false; }
    public void OnPointerExit(PointerEventData e) { held = false; }
    void OnDisable() { held = false; }
}
