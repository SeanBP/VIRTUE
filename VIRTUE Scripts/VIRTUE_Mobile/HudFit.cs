using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

// The HUD (detector, experiment and event text at the top left, the time at
// the top right) as wide as the screen in portrait: it was laid out for a
// landscape screen and ran off a portrait one's right edge, the time with
// it. In portrait each line wraps short of the time, and the lines below a
// wrapped one move down to make room, and the color bar under them with
// them (as Lite's HudWrap). Landscape keeps the layout as made.
public class HudFit : MonoBehaviour
{
    private const float Margin = 5f;   // (HUD units: the rows' own inset)

    private struct Row
    {
        public RectTransform row, textRect;
        public Text text;
        public Vector2 rowPos, rowSize, textPos, textSize;
        public HorizontalWrapMode wrap;
        public VerticalWrapMode vwrap;
    }

    private RectTransform hud, time, colorbar;
    private Vector2 hudPos, hudSize, colorbarPos;
    private readonly List<Row> rows = new List<Row>();
    private string[] shownTexts;
    private int shownWidth, shownHeight;
    private float shownParentWidth;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        UnityEngine.SceneManagement.SceneManager.sceneLoaded += (s, m) => Attach();
        Attach();
    }

    private static void Attach()
    {
        foreach (Canvas canvas in FindObjectsByType<Canvas>(FindObjectsInactive.Include))
        {
            if (!canvas.isRootCanvas) continue;
            foreach (RectTransform rt in canvas.GetComponentsInChildren<RectTransform>(true))
                if (rt.name == "HUD" && rt.Find("Time") != null && rt.GetComponent<HudFit>() == null)
                {
                    rt.gameObject.AddComponent<HudFit>();
                    return;
                }
        }
    }

    // (in Start: SafeAreaFit moves the HUD into its box in its Awake)
    private void Start()
    {
        hud = (RectTransform)transform;
        hudPos = hud.anchoredPosition;
        hudSize = hud.sizeDelta;
        time = hud.Find("Time") as RectTransform;
        // (under the event text, as in Lite)
        colorbar = hud.Find("Colorbar") as RectTransform;
        if (colorbar != null) colorbarPos = colorbar.anchoredPosition;
        foreach (string name in new[] { "Detector", "Experiment", "Event Information" })
        {
            var row = hud.Find(name) as RectTransform;
            Text text = row != null ? row.GetComponentInChildren<Text>(true) : null;
            if (text == null) continue;
            rows.Add(new Row
            {
                row = row, text = text, textRect = text.rectTransform,
                rowPos = row.anchoredPosition, rowSize = row.sizeDelta,
                textPos = text.rectTransform.anchoredPosition, textSize = text.rectTransform.sizeDelta,
                wrap = text.horizontalOverflow,
                vwrap = text.verticalOverflow,
            });
        }
        // top row first
        rows.Sort((a, b) => b.rowPos.y.CompareTo(a.rowPos.y));
        shownTexts = new string[rows.Count];
    }

    private void LateUpdate()
    {
        var parent = hud.parent as RectTransform;
        if (parent == null || shownTexts == null || rows.Count == 0) return;
        bool changed = Screen.width != shownWidth || Screen.height != shownHeight || parent.rect.width != shownParentWidth;
        for (int i = 0; i < rows.Count && !changed; i++)
            if (!ReferenceEquals(rows[i].text.text, shownTexts[i])) changed = true;
        if (!changed) return;
        shownWidth = Screen.width;
        shownHeight = Screen.height;
        shownParentWidth = parent.rect.width;
        for (int i = 0; i < rows.Count; i++) shownTexts[i] = rows[i].text.text;

        if (Screen.height > Screen.width) Portrait(parent);
        else Landscape();
    }

    private void Landscape()
    {
        hud.sizeDelta = hudSize;
        hud.anchoredPosition = hudPos;
        if (colorbar != null) colorbar.anchoredPosition = colorbarPos;
        foreach (Row r in rows)
        {
            r.row.anchoredPosition = r.rowPos;
            r.row.sizeDelta = r.rowSize;
            r.textRect.anchoredPosition = r.textPos;
            r.textRect.sizeDelta = r.textSize;
            r.text.horizontalOverflow = r.wrap;
            r.text.verticalOverflow = r.vwrap;
        }
    }

    private void Portrait(RectTransform parent)
    {
        float scale = Mathf.Max(1e-6f, hud.localScale.x);
        // (its left edge kept; its right edge at the screen's)
        float left = hudPos.x - hud.pivot.x * hudSize.x * scale;
        float width = (parent.rect.width - left) / scale;
        if (width >= hudSize.x) { Landscape(); return; }
        hud.sizeDelta = new Vector2(width, hudSize.y);
        hud.anchoredPosition = new Vector2(left + hud.pivot.x * width * scale, hudPos.y);

        float timeWidth = time != null ? time.rect.width : 0f;
        float drop = 0f;
        foreach (Row r in rows)
        {
            float lineWidth = Mathf.Max(10f, width - r.rowPos.x - Margin - timeWidth);
            r.row.sizeDelta = new Vector2(lineWidth, r.rowSize.y);
            r.textRect.sizeDelta = new Vector2(lineWidth, r.textSize.y);
            // (the text's box from the row's left, as made)
            r.textRect.anchoredPosition = new Vector2(r.textPos.x - (r.textSize.x - lineWidth) * r.textRect.pivot.x, r.textPos.y);
            r.row.anchoredPosition = new Vector2(r.rowPos.x, r.rowPos.y - drop);

            // (lines past the text's box show: the rows under it move down
            // for them, so none is cut off)
            r.text.verticalOverflow = VerticalWrapMode.Overflow;
            r.text.horizontalOverflow = HorizontalWrapMode.Overflow;
            float single = r.text.preferredHeight;
            r.text.horizontalOverflow = HorizontalWrapMode.Wrap;
            float wrapped = r.text.preferredHeight;
            drop += Mathf.Max(0f, wrapped - single);
        }
        if (colorbar != null) colorbar.anchoredPosition = new Vector2(colorbarPos.x, colorbarPos.y - drop);
    }
}
