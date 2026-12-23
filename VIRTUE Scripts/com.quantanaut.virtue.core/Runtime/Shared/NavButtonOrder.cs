using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace VirtueCore.Shared
{
    // The navigation menu's Event Menu button above its Model Menu button,
    // in every edition: the two scene buttons trade places (and their order
    // among their siblings) as each scene loads, after Awake and before any
    // Start, so the menus' own layout code sees them already swapped. The
    // scenes aren't edited.
    public static class NavButtonOrder
    {
        private static readonly string[][] Pairs =
        {
            new[] { "Model Menu", "Event Menu" },                 // Desktop, Lite, Mobile
            new[] { "Model Menu Button", "Event Menu Button" },   // VR
        };

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Install()
        {
            SceneManager.sceneLoaded -= Loaded;
            SceneManager.sceneLoaded += Loaded;
        }

        private static void Loaded(Scene scene, LoadSceneMode mode)
        {
            Button[] buttons = Object.FindObjectsByType<Button>(FindObjectsInactive.Include);
            foreach (string[] pair in Pairs)
                foreach (Button model in buttons)
                {
                    if (model.name != pair[0] || model.gameObject.scene != scene) continue;
                    Transform parent = model.transform.parent;
                    Transform evt = parent != null ? parent.Find(pair[1]) : null;
                    if (evt == null || evt.GetComponent<Button>() == null) continue;
                    Swap(model.transform, evt);
                }
        }

        private static void Swap(Transform a, Transform b)
        {
            Vector3 p = a.localPosition;
            a.localPosition = b.localPosition;
            b.localPosition = p;
            int i = a.GetSiblingIndex(), j = b.GetSiblingIndex();
            a.SetSiblingIndex(j);
            b.SetSiblingIndex(i);
        }
    }
}
