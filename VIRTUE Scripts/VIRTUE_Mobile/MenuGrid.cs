using UnityEngine;

// The grid the Mobile model and event menus share, in the navigation menu's
// units (the menus sit in its MenuContainer, their scales cancelling):
// two columns of 40-unit cells, 155 wide, inside a 5-unit margin, as the
// navigation menu's buttons are inside theirs; rows centred at 25, 65, ...
// 185 like its buttons, and the title in its top row (225). Each menu is as
// tall as the navigation menu, level with it, and a margin's width to its
// left, so its rows run straight across.
public static class MenuGrid
{
    public const float Width = 320f, Margin = 5f, Cell = 155f, Row = 40f;
    public const float Right = -Margin - Cell / 2f;            // -82.5
    public const float Left = Right - Cell;                     // -237.5
    public const float Middle = (Left + Right) / 2f;            // -160
    public const float Both = 2f * Cell;                        // 310

    public static float RowY(int fromBottom) => Row / 2f + Margin + Row * fromBottom;   // 25, 65, ...

    // The menu's panel and title on the grid, beside the navigation menu:
    // `rows` rows of controls (5 makes it exactly as tall as the navigation
    // menu) and the title's row above them, its bottom level with the
    // navigation menu's. Call before PauseMenu.Start records where the
    // menus are.
    public static void Fit(RectTransform menu, RectTransform navigation, int rows = 5)
    {
        if (menu == null || navigation == null || menu.parent == null) return;
        menu.sizeDelta = new Vector2(Width, 2f * Margin + (rows + 1) * Row);

        var corners = new Vector3[4];
        navigation.GetWorldCorners(corners);
        Transform parent = menu.parent;
        Vector3 navBottomLeft = parent.InverseTransformPoint(corners[0]);
        menu.GetWorldCorners(corners);
        Vector3 bottomLeft = parent.InverseTransformPoint(corners[0]);
        Vector3 topRight = parent.InverseTransformPoint(corners[2]);
        // its right edge a margin left of the navigation menu's left edge
        float margin = Margin * menu.localScale.x;
        menu.anchoredPosition += new Vector2(navBottomLeft.x - margin - topRight.x, navBottomLeft.y - bottomLeft.y);

        if (menu.Find("Menu Text") is RectTransform title)
        {
            title.anchoredPosition = new Vector2(Middle, RowY(rows));
            title.sizeDelta = new Vector2(Both, title.sizeDelta.y);
            if (title.GetComponent<UnityEngine.UI.Text>() is UnityEngine.UI.Text text) text.alignment = TextAnchor.MiddleCenter;
        }
    }
    // A control into a cell (or across both, at Middle with width Both).
    public static void Place(Transform menu, string name, float x, int row, float width = Cell)
    {
        if (menu == null || !(menu.Find(name) is RectTransform item)) return;
        item.anchoredPosition = new Vector2(x, RowY(row));
        item.sizeDelta = new Vector2(width, Row);
    }
}
