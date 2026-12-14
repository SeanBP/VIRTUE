using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace VirtueCore.Shared
{
    // The menu panels' titles ("Tour Menu", "Settings Menu", ...) are
    // left-aligned in the scenes, with leading spaces as an indent, so they
    // sit off-centre in their panels. When a scene loads, each title is
    // stretched across its panel's width and centred. Done in code so the
    // scenes don't need editing. The side-menu buttons of the same names
    // (titles inside a Button) are already centred and left alone, and so is
    // a title whose parent isn't a panel at least as wide as the title.
    public static class MenuHeadings
    {
        private static readonly Regex Title = new Regex(@"^\s*(Tour|Settings|Model|Event|Camera) Menu\s*$");

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Init()
        {
            Apply();
            SceneManager.sceneLoaded += (s, m) => Apply();
        }

        private static void Apply()
        {
            foreach (var t in Object.FindObjectsByType<Text>(FindObjectsInactive.Include))
            {
                if (!Title.IsMatch(t.text ?? "")) continue;
                if (t.GetComponentInParent<Button>(true) != null) continue;
                var rect = t.transform as RectTransform;
                var panel = rect != null ? rect.parent as RectTransform : null;
                if (panel == null || panel.GetComponent<Image>() == null) continue;
                if (panel.rect.width + 0.5f < rect.rect.width) continue;

                t.text = t.text.Trim();
                t.alignment = t.alignment switch
                {
                    TextAnchor.UpperLeft or TextAnchor.UpperRight => TextAnchor.UpperCenter,
                    TextAnchor.LowerLeft or TextAnchor.LowerRight => TextAnchor.LowerCenter,
                    TextAnchor.MiddleLeft or TextAnchor.MiddleRight => TextAnchor.MiddleCenter,
                    _ => t.alignment
                };
                // full panel width, same vertical placement
                rect.anchorMin = new Vector2(0f, rect.anchorMin.y);
                rect.anchorMax = new Vector2(1f, rect.anchorMax.y);
                rect.pivot = new Vector2(0.5f, rect.pivot.y);
                rect.offsetMin = new Vector2(0f, rect.offsetMin.y);
                rect.offsetMax = new Vector2(0f, rect.offsetMax.y);
            }
        }
    }
}
