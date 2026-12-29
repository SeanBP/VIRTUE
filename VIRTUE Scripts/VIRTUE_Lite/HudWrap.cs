using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

// The text at the top left (detector, experiment and event information)
// wraps short of the time at the top right, and what is stacked below it
// (the lines under a wrapped one, the color bar) moves down to make room.
// Worked out again whenever the window's size, a text or its size changes.
public class HudWrap : MonoBehaviour
{
    private const float Margin = 10f;   // (canvas units: between a line and the time)

    private struct Row
    {
        public RectTransform row, textRect;
        public Text text;
        public Vector2 rowPos, rowSize, textPos, textSize;
    }
    private RectTransform canvasRect, time, colorbar;
    private Vector2 colorbarPos;
    private readonly List<Row> rows = new List<Row>();
    private string[] shownTexts;
    private int[] shownSizes;
    private float shownWidth = -1f;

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
            Transform t = canvas.transform;
            if (!canvas.isRootCanvas || canvas.GetComponent<HudWrap>() != null) continue;
            if (t.Find("Event Information") != null && t.Find("Time") != null)
            {
                canvas.gameObject.AddComponent<HudWrap>();
                return;
            }
        }
    }

    // (on the first frame, after every Start: EventLoader moves the event
    // information up under the title in its own)
    private void Capture()
    {
        canvasRect = (RectTransform)transform;
        time = transform.Find("Time") as RectTransform;
        colorbar = transform.Find("Colorbar") as RectTransform;
        if (colorbar != null) colorbarPos = colorbar.anchoredPosition;
        foreach (string name in new[] { "Detector", "Experiment", "Event Information" })
        {
            var row = transform.Find(name) as RectTransform;
            Text text = row != null ? row.GetComponentInChildren<Text>(true) : null;
            if (text == null) continue;
            rows.Add(new Row
            {
                row = row, text = text, textRect = text.rectTransform,
                rowPos = row.anchoredPosition, rowSize = row.sizeDelta,
                textPos = text.rectTransform.anchoredPosition, textSize = text.rectTransform.sizeDelta,
            });
        }        // top row first
        rows.Sort((a, b) => b.rowPos.y.CompareTo(a.rowPos.y));
        shownTexts = new string[rows.Count];
        shownSizes = new int[rows.Count];
    }

    private void LateUpdate()
    {
        if (shownTexts == null) Capture();
        if (rows.Count == 0) return;
        float width = canvasRect.rect.width;
        bool changed = !Mathf.Approximately(width, shownWidth);
        for (int i = 0; i < rows.Count && !changed; i++)
            if (!ReferenceEquals(rows[i].text.text, shownTexts[i]) || rows[i].text.fontSize != shownSizes[i]) changed = true;
        if (!changed) return;
        shownWidth = width;
        for (int i = 0; i < rows.Count; i++) { shownTexts[i] = rows[i].text.text; shownSizes[i] = rows[i].text.fontSize; }
        Layout(width);
    }

    private void Layout(float width)
    {
        float timeWidth = time != null ? time.rect.width : 0f;
        float drop = 0f;
        foreach (Row r in rows)
        {
            // (the row's left edge kept; the text's right edge short of the
            // time. A row's own text box: the row's rectangle itself.)
            bool own = r.textRect == r.row;
            float rowLeft = r.rowPos.x - r.row.pivot.x * r.rowSize.x;
            float textLeft = own ? 0f : r.textPos.x - r.textRect.pivot.x * r.textSize.x;   // (from the row's left: anchored there)
            float lineWidth = Mathf.Clamp(width - rowLeft - textLeft - timeWidth - Margin, 10f, r.textSize.x);

            r.textRect.sizeDelta = new Vector2(lineWidth, r.textSize.y);
            r.text.horizontalOverflow = HorizontalWrapMode.Overflow;
            float single = r.text.preferredHeight;
            r.text.horizontalOverflow = HorizontalWrapMode.Wrap;
            r.text.verticalOverflow = VerticalWrapMode.Overflow;
            float extra = Mathf.Max(0f, r.text.preferredHeight - single);
            float height = r.textSize.y + extra;
            r.textRect.sizeDelta = new Vector2(lineWidth, height);

            if (own)
            {
                float top = r.rowPos.y + (1f - r.row.pivot.y) * r.rowSize.y;
                r.row.anchoredPosition = new Vector2(rowLeft + r.row.pivot.x * lineWidth, top - drop - (1f - r.row.pivot.y) * height);
            }
            else
            {
                // (its top and left kept in the row, which moves down)
                r.textRect.anchoredPosition = new Vector2(textLeft + r.textRect.pivot.x * lineWidth, r.textPos.y - (1f - r.textRect.pivot.y) * extra);
                r.row.anchoredPosition = new Vector2(r.rowPos.x, r.rowPos.y - drop);
            }
            drop += extra;
        }        if (colorbar != null) colorbar.anchoredPosition = colorbarPos - new Vector2(0f, drop);
    }
}
