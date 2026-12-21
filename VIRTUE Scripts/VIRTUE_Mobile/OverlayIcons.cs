using UnityEngine;
using UnityEngine.UI;

// Explore mode's button symbols, drawn at runtime (white on clear, smoothed
// edges) so they look the same on every phone, whatever its fonts: a d-pad
// (the arrows switch), a circular arrow (reset view), a toy gyroscope (gyro:
// phone motion turns the view), two dots with an arrow between (calibrate)
// and an X (exit). Also the buttons' outline, so they stand out against a
// black sky.
public static class OverlayIcons
{
    const int Px = 64;              // texture size
    const int Sub = 4;              // samples per pixel side (smoothing)

    static Sprite dpad, refresh, gyro, close, calibrate, lens, back;
    public static Sprite Back => back != null ? back : (back = Make("Back", BackInside));

    public static Sprite DPad => dpad != null ? dpad : (dpad = Make("DPad", DPadInside));
    public static Sprite Refresh => refresh != null ? refresh : (refresh = Make("Refresh", RefreshInside));
    public static Sprite Gyro => gyro != null ? gyro : (gyro = Make("Gyro", GyroInside));
    // One d-pad arrow: "Up", "Down", "Left" or "Right".
    static readonly System.Collections.Generic.Dictionary<string, Sprite> arrows = new System.Collections.Generic.Dictionary<string, Sprite>();
    public static Sprite Arrow(string dir)
    {
        if (arrows.TryGetValue(dir, out Sprite s) && s != null) return s;
        Vector2 d = dir == "Up" ? Vector2.up : dir == "Down" ? Vector2.down : dir == "Left" ? Vector2.left : Vector2.right;
        s = Make("Arrow " + dir, (x, y) => Head(x, y, d * -0.4f, d, 0.8f, 0.5f));
        arrows[dir] = s;
        return s;
    }

    public static Sprite Close => close != null ? close : (close = Make("Close", CloseInside));
    public static Sprite Calibrate => calibrate != null ? calibrate : (calibrate = Make("Calibrate", CalibrateInside));
    public static Sprite Lens => lens != null ? lens : (lens = Make("Lens", LensInside));

    // The button shows the icon (its text hidden); the icon follows the
    // switch's on/off look (SetDim).
    public static Image Apply(Button b, Sprite icon)
    {
        if (b == null) return null;
        Text t = b.GetComponentInChildren<Text>(true);
        if (t != null) t.enabled = false;
        Transform old = b.transform.Find("Icon");
        Image img = old != null ? old.GetComponent<Image>() : null;
        if (img == null)
        {
            var go = new GameObject("Icon", typeof(RectTransform), typeof(Image));
            var r = (RectTransform)go.transform;
            r.SetParent(b.transform, false);
            r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one;
            r.offsetMin = new Vector2(3f, 3f); r.offsetMax = new Vector2(-3f, -3f);
            img = go.GetComponent<Image>();
            img.raycastTarget = false;
            img.preserveAspect = true;
        }
        img.sprite = icon;
        img.color = Color.white;
        return img;
    }

    public static void SetDim(Button b, bool on)
    {
        Transform icon = b != null ? b.transform.Find("Icon") : null;
        Image img = icon != null ? icon.GetComponent<Image>() : null;
        if (img != null) img.color = on ? Color.white : new Color(1f, 1f, 1f, 0.35f);
    }

    // A light outline round the button's own shape.
    public static void Outline(Button b)
    {
        if (b == null || b.targetGraphic == null) return;
        var o = b.targetGraphic.GetComponent<Outline>();
        if (o == null) o = b.targetGraphic.gameObject.AddComponent<Outline>();
        o.effectColor = new Color(1f, 1f, 1f, 0.55f);
        o.effectDistance = new Vector2(0.7f, -0.7f);
        o.useGraphicAlpha = false;
    }

    delegate bool Inside(float x, float y);   // x, y in -1..1, y up

    static Sprite Make(string name, Inside inside)
    {
        var tex = new Texture2D(Px, Px, TextureFormat.RGBA32, false) { name = "Icon " + name, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
        var px = new Color32[Px * Px];
        for (int j = 0; j < Px; j++)
            for (int i = 0; i < Px; i++)
            {
                int hit = 0;
                for (int sj = 0; sj < Sub; sj++)
                    for (int si = 0; si < Sub; si++)
                    {
                        float x = ((i + (si + 0.5f) / Sub) / Px) * 2f - 1f;
                        float y = ((j + (sj + 0.5f) / Sub) / Px) * 2f - 1f;
                        if (inside(x, y)) hit++;
                    }
                px[j * Px + i] = new Color32(255, 255, 255, (byte)(255 * hit / (Sub * Sub)));
            }
        tex.SetPixels32(px);
        tex.Apply(false, true);
        return Sprite.Create(tex, new Rect(0, 0, Px, Px), new Vector2(0.5f, 0.5f), Px);
    }

    // inside the triangle a, b, c
    static bool Tri(float x, float y, Vector2 a, Vector2 b, Vector2 c)
    {
        float d1 = (x - b.x) * (a.y - b.y) - (a.x - b.x) * (y - b.y);
        float d2 = (x - c.x) * (b.y - c.y) - (b.x - c.x) * (y - c.y);
        float d3 = (x - a.x) * (c.y - a.y) - (c.x - a.x) * (y - a.y);
        bool neg = d1 < 0 || d2 < 0 || d3 < 0, pos = d1 > 0 || d2 > 0 || d3 > 0;
        return !(neg && pos);
    }

    // an arrowhead at p pointing along dir (unit), of length len and half width w
    static bool Head(float x, float y, Vector2 p, Vector2 dir, float len, float w)
    {
        Vector2 n = new Vector2(-dir.y, dir.x);
        return Tri(x, y, p + dir * len, p + n * w, p - n * w);
    }

    // Four separate arrowheads pointing out, well apart: a d-pad.
    static bool DPadInside(float x, float y)
    {
        const float inner = 0.42f, outer = 0.92f, half = 0.27f;
        return Tri(x, y, new Vector2(0, outer), new Vector2(-half, inner), new Vector2(half, inner))
            || Tri(x, y, new Vector2(0, -outer), new Vector2(-half, -inner), new Vector2(half, -inner))
            || Tri(x, y, new Vector2(outer, 0), new Vector2(inner, -half), new Vector2(inner, half))
            || Tri(x, y, new Vector2(-outer, 0), new Vector2(-inner, -half), new Vector2(-inner, half));
    }

    // A return arrow: pointing left along the top, its tail curving round
    // the right and back along the bottom (back to explore, out of VR).
    static bool BackInside(float x, float y)
    {
        const float half = 0.1f, r = 0.36f, cx = 0.22f, cy = -0.08f;
        float top = cy + r, bottom = cy - r;
        bool topBar = Mathf.Abs(y - top) <= half && x >= -0.38f && x <= cx;
        bool bottomBar = Mathf.Abs(y - bottom) <= half && x >= -0.5f && x <= cx;
        float d = Mathf.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
        bool arc = x >= cx && Mathf.Abs(d - r) <= half;
        bool head = Head(x, y, new Vector2(-0.34f, top), new Vector2(-1f, 0f), 0.46f, 0.3f);
        return topBar || bottomBar || arc || head;
    }

    // An X, its strokes as thick as the refresh ring's: close.
    static bool CloseInside(float x, float y)
    {
        const float len = 0.62f, half = 0.11f;
        float u = (x + y) * 0.70710678f, v = (x - y) * 0.70710678f;
        return (Mathf.Abs(u) <= len && Mathf.Abs(v) <= half)
            || (Mathf.Abs(v) <= len && Mathf.Abs(u) <= half);
    }

    // A grid whose lines bulge outward (barrel distortion): the lens warp
    // step of calibration.
    static bool LensInside(float x, float y)
    {
        const float k = 0.6f, v = 0.95f, lim = 0.98f, half = 0.07f;
        float s = 1f + k * (x * x + y * y);
        float bx = x * s, by = y * s;
        bool vertical = Mathf.Abs(by) <= lim && (Mathf.Abs(bx - v) <= half || Mathf.Abs(bx) <= half || Mathf.Abs(bx + v) <= half);
        bool horizontal = Mathf.Abs(bx) <= lim && (Mathf.Abs(by - v) <= half || Mathf.Abs(by) <= half || Mathf.Abs(by + v) <= half);
        return vertical || horizontal;
    }

    // Two dots with a double-headed arrow between: calibrate the distance
    // between the eyes' views.
    static bool CalibrateInside(float x, float y)
    {
        const float dotX = 0.72f, dotR = 0.19f;
        bool dots = (x - dotX) * (x - dotX) + y * y <= dotR * dotR
                 || (x + dotX) * (x + dotX) + y * y <= dotR * dotR;
        bool shaft = Mathf.Abs(x) <= 0.26f && Mathf.Abs(y) <= 0.09f;
        bool heads = Head(x, y, new Vector2(0.2f, 0f), new Vector2(1f, 0f), 0.3f, 0.25f)
                  || Head(x, y, new Vector2(-0.2f, 0f), new Vector2(-1f, 0f), 0.3f, 0.25f);
        return dots || shaft || heads;
    }

    // A circle open at the top right, an arrowhead at its end: refresh.
    static bool RefreshInside(float x, float y)
    {
        const float r = 0.58f, half = 0.11f;
        float d = Mathf.Sqrt(x * x + y * y);
        float a = Mathf.Atan2(y, x) * Mathf.Rad2Deg;           // -180..180, 0 = right
        // the ring, open between the right (15 degrees) and the top (90):
        // running clockwise from the right, round, to the top
        bool ring = Mathf.Abs(d - r) <= half && !(a > 15f && a < 90f);
        // its arrowhead at the top end, pointing on clockwise (to the right)
        bool head = Head(x, y, new Vector2(-0.02f, r), new Vector2(1f, 0f), 0.36f, 0.3f);
        return ring || head;
    }

    // A toy gyroscope: a round frame, an upright axle through it with a knob
    // at each end, and the flywheel across the middle, seen edge-on (an
    // ellipse, with a gap round the axle so it reads as a disc).
    // Tilted 45 degrees, its top to the right, like a spinning top leaning.
    static bool GyroInside(float x0, float y0)
    {
        const float c = 0.70710678f;
        float x = (x0 - y0) * c, y = (x0 + y0) * c;
        const float frame = 0.66f, frameHalf = 0.065f;
        float d = Mathf.Sqrt(x * x + y * y);
        bool ring = Mathf.Abs(d - frame) <= frameHalf;
        bool axle = Mathf.Abs(x) <= 0.05f && Mathf.Abs(y) <= 0.86f;
        bool knobs = x * x + (y - 0.86f) * (y - 0.86f) <= 0.11f * 0.11f
                  || x * x + (y + 0.86f) * (y + 0.86f) <= 0.11f * 0.11f;
        const float wa = 0.52f, wb = 0.2f;                       // flywheel half width, half height
        float e = (x / wa) * (x / wa) + (y / wb) * (y / wb);
        bool wheel = e <= 1f && !(Mathf.Abs(x) > 0.05f && Mathf.Abs(x) <= 0.12f && e <= 0.55f);
        return ring || axle || knobs || wheel;
    }
}
