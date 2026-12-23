using UnityEngine;
using UnityEngine.UI;

// The camera menu on the grid the model and event menus use (MenuGrid), in
// three rows under its title:
//   View (Front, Back, Side, Other Side, Top, Bottom, Perspective in turn,
//   as Desktop's) | Circle Camera
//   Reset Position                               | Toggle HUD
//   Explore Mode                                 | Name Tags
// The scene's Front View button becomes the one view button; Side View and
// Top View go; Name Tags (all name tags, the model's and the events') is a
// copy of Toggle HUD. Done at run time (the scene stays as it is), from
// GyroModeController once Explore Mode exists, before PauseMenu.Start
// records where the menus are.
public static class CameraMenuLayout
{
    public static void Arrange(Transform menu)
    {
        if (!(menu is RectTransform rt)) return;
        PlayerController player = Object.FindAnyObjectByType<PlayerController>(FindObjectsInactive.Include);

        if (menu.Find("Front View")?.GetComponent<Button>() is Button view && player != null)
        {
            view.name = "Camera View";
            view.onClick = new Button.ButtonClickedEvent();
            view.onClick.AddListener(player.CycleView);
            var caption = view.gameObject.AddComponent<ViewCaption>();
            caption.player = player;
            caption.label = view.GetComponentInChildren<Text>(true);
            foreach (string gone in new[] { "Side View", "Top View" })
                if (menu.Find(gone) is Transform t) t.gameObject.SetActive(false);
        }

        MenuGrid.Place(menu, "Camera View", MenuGrid.Left, 2);
        MenuGrid.Place(menu, "Circle Camera", MenuGrid.Right, 2);
        MenuGrid.Place(menu, "Reset Position", MenuGrid.Left, 1);
        MenuGrid.Place(menu, "Toggle HUD", MenuGrid.Right, 1);
        if (menu.Find("Toggle Name Tags") == null && menu.Find("Toggle HUD")?.GetComponent<Button>() is Button hud)
        {
            Button tags = Object.Instantiate(hud, menu);
            tags.name = "Toggle Name Tags";
            tags.onClick = new Button.ButtonClickedEvent();
            tags.onClick.AddListener(() => VirtueCore.Events.NameTagLabel.Shown = !VirtueCore.Events.NameTagLabel.Shown);
            var caption = tags.gameObject.AddComponent<TagsCaption>();
            caption.label = tags.GetComponentInChildren<Text>(true);
        }
        MenuGrid.Place(menu, "Explore Mode", MenuGrid.Left, 0);
        MenuGrid.Place(menu, "Toggle Name Tags", MenuGrid.Right, 0);

        PauseMenu pause = Object.FindAnyObjectByType<PauseMenu>(FindObjectsInactive.Include);
        if (pause != null && pause.navigationMenu != null)
            MenuGrid.Fit(rt, pause.navigationMenu.GetComponent<RectTransform>(), 3);
    }

    // Keeps the name tags button's caption to what its press does.
    private class TagsCaption : MonoBehaviour
    {
        public Text label;

        void LateUpdate()
        {
            if (label == null) return;
            string text = VirtueCore.Events.NameTagLabel.Shown ? "Hide Name Tags" : "Show Name Tags";
            if (label.text != text) label.text = text;
        }
    }

    // Keeps the view button's caption to what its next press gives (the
    // view also changes from Reset Position, Circle Camera and tours).
    private class ViewCaption : MonoBehaviour
    {
        public PlayerController player;
        public Text label;

        void LateUpdate()
        {
            if (player == null || label == null) return;
            string text = player.ViewCaption;
            if (label.text != text) label.text = text;
        }
    }
}
