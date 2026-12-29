using System.Collections.Generic;
using UnityEngine;

// Keeps the screen's text, color bar, logo and menus clear of a phone's
// camera cutout (notch or punch hole) and rounded corners: the parts of a
// screen-space canvas that sit at its edges are put in a "Safe Area" box
// that follows Screen.safeArea, as the phone reports it. Turning the phone
// moves the cutout to the other side; the box follows. Parts that cover the
// whole screen (backgrounds, VR overlays) stay as they are. Works from the
// phone's own report, so it fits any cutout, not one phone's.
//
// DEV builds: VIRTUE_DEV_SAFEAREA = "left,right,top,bottom" (pixels) gives
// a made-up cutout, to check layouts on Windows without a phone.
public class SafeAreaFit : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        foreach (Canvas c in Object.FindObjectsByType<Canvas>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            if (c.isRootCanvas && c.renderMode == RenderMode.ScreenSpaceOverlay && c.GetComponent<SafeAreaFit>() == null)
                c.gameObject.AddComponent<SafeAreaFit>();
    }

    private readonly List<RectTransform> boxes = new List<RectTransform>();
    private Rect applied;
    private Vector2Int appliedScreen;

    private void Awake()
    {
        // (the canvas's own order kept: one box per run of edge parts
        // between whole-screen parts)
        var children = new List<RectTransform>();
        foreach (Transform t in transform)
            if (t is RectTransform rt) children.Add(rt);
        RectTransform box = null;
        Canvas.ForceUpdateCanvases();
        foreach (RectTransform rt in children)
        {
            if (WholeScreen(rt)) { box = null; continue; }
            AnchorToNearSide(rt);
            if (box == null)
            {
                box = new GameObject("Safe Area", typeof(RectTransform)).GetComponent<RectTransform>();
                box.SetParent(transform, false);
                box.SetSiblingIndex(rt.GetSiblingIndex());
                box.anchorMin = Vector2.zero;
                box.anchorMax = Vector2.one;
                box.offsetMin = box.offsetMax = Vector2.zero;
                boxes.Add(box);
            }
            rt.SetParent(box, false);
        }
        Fit();
    }

    private void LateUpdate() => Fit();

    // A part placed from the left edge but sitting wholly in the right half
    // (the event clock, say) is placed from the right edge instead, where it
    // is: a cutout on the left then doesn't push it off the screen, and one
    // on the right moves it clear. (Likewise from the right edge, in the left half.)
    private void AnchorToNearSide(RectTransform rt)
    {
        if (rt.anchorMin.x != rt.anchorMax.x) return;   // (stretched across: fits the box as it is)
        var canvasRect = (RectTransform)transform;
        var corners = new Vector3[4];
        rt.GetWorldCorners(corners);
        float left = canvasRect.InverseTransformPoint(corners[0]).x - canvasRect.rect.xMin;
        float right = canvasRect.InverseTransformPoint(corners[2]).x - canvasRect.rect.xMin;
        float width = canvasRect.rect.width;
        if (width <= 0f) return;
        float side = left >= width / 2f ? 1f : right <= width / 2f ? 0f : -1f;
        if (side < 0f || Mathf.Approximately(rt.anchorMin.x, side)) return;
        Vector3 at = rt.position;
        rt.anchorMin = new Vector2(side, rt.anchorMin.y);
        rt.anchorMax = new Vector2(side, rt.anchorMax.y);
        rt.position = at;
    }

    private static bool WholeScreen(RectTransform rt) =>
        rt.anchorMin.x <= 0f && rt.anchorMin.y <= 0f && rt.anchorMax.x >= 1f && rt.anchorMax.y >= 1f;

    private void Fit()
    {
        var screen = new Vector2Int(Screen.width, Screen.height);
        Rect safe = SafeArea();
        if (safe == applied && screen == appliedScreen) return;
        applied = safe;
        appliedScreen = screen;
        if (screen.x <= 0 || screen.y <= 0) return;
        var min = new Vector2(safe.xMin / screen.x, safe.yMin / screen.y);
        var max = new Vector2(safe.xMax / screen.x, safe.yMax / screen.y);
        foreach (RectTransform box in boxes)
        {
            if (box == null) continue;
            box.anchorMin = min;
            box.anchorMax = max;
            box.offsetMin = box.offsetMax = Vector2.zero;
        }
    }

    private static Rect SafeArea()
    {
#if VIRTUE_DEV
        string fake = System.Environment.GetEnvironmentVariable("VIRTUE_DEV_SAFEAREA");
        if (!string.IsNullOrEmpty(fake))
        {
            string[] p = fake.Split(',');
            if (p.Length == 4 &&
                float.TryParse(p[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float l) &&
                float.TryParse(p[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float r) &&
                float.TryParse(p[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float t) &&
                float.TryParse(p[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float b))
                return new Rect(l, b, Screen.width - l - r, Screen.height - t - b);
        }
#endif
        return Screen.safeArea;
    }
}
