using UnityEngine;
using UnityEngine.UI;
using VirtueCore.Shared;

// The scene's animated objects: the shared code is in the core package
// (VirtueCore.SceneLoading.EventLoaderBase). The scene keeps this script, so
// its serialized fields and button calls are the base's. Here is VR's event
// menu: its own names for the controls, and the speed row under the file
// list, as VR's menus are laid out from the top down.
public class EventLoader : VirtueCore.SceneLoading.EventLoaderBase
{
    protected override string MenuTitleName => "MenuTitle";
    protected override string SpeedRowLeftName => "Clear Event";
    protected override string SpeedRowRightName => "Event Loop";
    protected override string PreviousEventName => "Previous";
    protected override string NextEventName => "Next";

    // The menu's units per button row (buttons are scaled down in VR's menus).
    private float RowScale()
    {
        Transform menu = fileDropdown != null ? fileDropdown.transform.parent : null;
        Transform left = menu != null ? menu.Find(SpeedRowLeftName) : null;
        return left != null ? left.localScale.y : 1f;
    }

    // A row under the event file list.
    protected override float SpeedRowY(float row) =>
        ((RectTransform)fileDropdown.transform).anchoredPosition.y - row * RowScale();

    // The panel a row longer at the bottom; the menu's width stays.
    protected override void FitMenuToSpeedRow(RectTransform menu, RectTransform title, RectTransform leftRect,
                                              RectTransform rightRect, float speedY, float row)
    {
        float scaled = row * leftRect.localScale.y;
        if (menu.Find("Panel") is RectTransform panel)
        {
            panel.sizeDelta += new Vector2(0f, scaled / panel.localScale.y);
            panel.anchoredPosition -= new Vector2(0f, scaled * (1f - panel.pivot.y));
        }
    }

    protected override void ConfigureBrowser(FileBrowser.Source source)
    {
        Transform menu = fileDropdown != null ? fileDropdown.transform.parent : null;
        if (menu == null) return;
        source.style = menu.Find("Load Event")?.GetComponent<Button>();
        source.titleColour = menu.Find("MenuTitle")?.GetComponent<Graphic>();
    }
}
