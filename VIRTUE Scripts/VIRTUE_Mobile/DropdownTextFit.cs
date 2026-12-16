using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;

// Makes file names fit the dropdowns (model, event, tour): the selected name
// (caption) and each name in the open list (item template) stay on one line
// and shrink to fit their field if they must, down to MinScale of the scene's
// font size; a name still too long after that ends in an ellipsis. Labels are
// "facility/name" without the lab (ResourceFolders.DisplayName), so most fit
// at full size. Done in code at startup so the scenes don't need editing.
public static class DropdownTextFit
{
    private const float MinScale = 0.5f;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        FitAll();
        SceneManager.sceneLoaded += (scene, mode) => FitAll();
    }

    private static void FitAll()
    {
        foreach (TMP_Dropdown dropdown in Object.FindObjectsByType<TMP_Dropdown>(FindObjectsInactive.Include))
        {
            Fit(dropdown.captionText);
            Fit(dropdown.itemText);
        }
    }

    private static void Fit(TMP_Text text)
    {
        if (text == null) return;
        // Rerun-safe: once auto-sizing is on, fontSizeMax holds the original size.
        float size = text.enableAutoSizing ? text.fontSizeMax : text.fontSize;
        text.enableAutoSizing = true;
        text.fontSizeMax = size;
        text.fontSizeMin = Mathf.Max(1f, size * MinScale);
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.overflowMode = TextOverflowModes.Ellipsis;
    }
}
