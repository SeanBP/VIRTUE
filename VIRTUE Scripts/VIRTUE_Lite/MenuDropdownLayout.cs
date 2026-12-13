using TMPro;
using UnityEngine;

// Widens the event and tour dropdowns into the empty part of their menus,
// since file names are typically longer than the fields the scene gives
// them. Done in code at startup so the scene doesn't need editing:
//
//  * Event Menu: the dropdown's right edge moves to the right edge of the
//    column below it ("Time After"), filling the empty slot beside it.
//  * Tour Menu: the dropdown and Start Tour span the menu's width, with the
//    same margin on both sides; the "Tour File" label beside the dropdown is
//    hidden (the menu title already says "Tour Menu").
//  * Every dropdown's open list (which opens to the left of its field)
//    widens leftward to fit its longest name (DropdownListWidth).
//
// Anything not found (renamed objects, another layout) is left as it is.
public static class MenuDropdownLayout
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Apply()
    {
        EventLoader events = Object.FindAnyObjectByType<EventLoader>(FindObjectsInactive.Include);
        if (events != null && events.fileDropdown != null)
        {
            RectTransform dropdown = (RectTransform)events.fileDropdown.transform;
            RectTransform column = Sibling(dropdown, "Time After");
            if (column != null)
                SetRightEdge(dropdown, RightEdge(column));
        }

        TourMaker tours = Object.FindAnyObjectByType<TourMaker>(FindObjectsInactive.Include);
        if (tours != null && tours.tourDropdown != null)
        {
            RectTransform dropdown = (RectTransform)tours.tourDropdown.transform;
            RectTransform menu = dropdown.parent as RectTransform;
            if (menu != null)
            {
                float right = menu.rect.width - LeftEdge(dropdown);
                SetRightEdge(dropdown, right);
                RectTransform start = Sibling(dropdown, "Start Tour");
                if (start != null) SetRightEdge(start, right);
                RectTransform label = Sibling(dropdown, "Tour File") ?? Sibling(dropdown, "Tour Text");
                if (label != null) label.gameObject.SetActive(false);
            }
        }

        // Every dropdown's open list widens to fit its longest name.
        foreach (TMP_Dropdown d in Object.FindObjectsByType<TMP_Dropdown>(FindObjectsInactive.Include))
            if (d.GetComponent<DropdownListWidth>() == null) d.gameObject.AddComponent<DropdownListWidth>();
    }

    private static RectTransform Sibling(RectTransform rt, string name) =>
        rt.parent != null ? rt.parent.Find(name) as RectTransform : null;

    // Edges in the parent's coordinates, measured from its left edge. The
    // menus' children are anchored at a single point, so the anchored
    // position plus the pivot and size give the edges.
    private static float AnchorX(RectTransform rt) =>
        rt.anchorMin.x * ((RectTransform)rt.parent).rect.width;

    private static float LeftEdge(RectTransform rt) =>
        AnchorX(rt) + rt.anchoredPosition.x - rt.pivot.x * rt.sizeDelta.x;

    private static float RightEdge(RectTransform rt) =>
        LeftEdge(rt) + rt.sizeDelta.x;

    // Keeps the left edge, moves the right edge.
    private static void SetRightEdge(RectTransform rt, float right)
    {
        if (rt.anchorMin.x != rt.anchorMax.x) return; // stretched: leave alone
        float left = LeftEdge(rt);
        float width = right - left;
        if (width <= rt.sizeDelta.x) return; // only ever widen
        rt.sizeDelta = new Vector2(width, rt.sizeDelta.y);
        rt.anchoredPosition = new Vector2(left + rt.pivot.x * width - AnchorX(rt), rt.anchoredPosition.y);
    }
}
