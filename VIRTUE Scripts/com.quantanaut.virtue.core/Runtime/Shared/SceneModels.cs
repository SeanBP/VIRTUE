using UnityEngine;
using UnityEngine.SceneManagement;

namespace VirtueCore.Shared
{
    // The models placed in the scenes (children of "Models") are listed in
    // the model menu by their object names, and the HUD shows the same name.
    // Tidies that list when a scene loads, before the menus fill it, so the
    // scenes themselves don't need editing: drops models no longer offered
    // and gives the others their display names (nothing to do once a scene
    // has been updated to match). Also marks each scene model as solid
    // (SolidModel): they're FBX walls, magnets and cut-away detectors, which
    // hide the events behind them.
    public static class SceneModels
    {
        // Where the file browser lists them (the ePIC menageries), beside
        // the model files in StreamingAssets/Models or Resources/Models.
        public const string Folder = "Particle Physics/BNL/EIC";

        private static readonly string[] Removed = { "ePIC-Bus" };

        private static readonly string[,] Renamed =
        {
            { "ePIC-IP6-Menagerie", "ePIC IP6 Menagerie" },
            { "ePIC-Menagerie", "ePIC Menagerie" },
        };

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Init()
        {
            Apply();
            SceneManager.sceneLoaded += (s, m) => Apply();
        }

        private static void Apply()
        {
            GameObject root = GameObject.Find("Models");
            if (root == null) return;
            for (int i = root.transform.childCount - 1; i >= 0; i--)
            {
                Transform child = root.transform.GetChild(i);
                if (System.Array.IndexOf(Removed, child.name) >= 0)
                {
                    // Detached first so the menus' child indexes skip it at once.
                    child.SetParent(null, false);
                    Object.Destroy(child.gameObject);
                    continue;
                }
                for (int k = 0; k < Renamed.GetLength(0); k++)
                    if (child.name == Renamed[k, 0]) { child.name = Renamed[k, 1]; break; }
                SolidModel.Mark(child.gameObject);
            }
        }
    }
}
