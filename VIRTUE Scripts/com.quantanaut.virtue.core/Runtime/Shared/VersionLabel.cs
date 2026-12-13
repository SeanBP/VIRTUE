using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace VirtueCore.Shared
{
    // Each edition's scene has a label such as "VIRTUE Lite v3.3.0". The
    // number written there goes stale, so whenever a scene loads, any such
    // label is set to the app's own version (Project Settings > Player >
    // Version, i.e. Application.version) -- the one place to change it.
    public static class VersionLabel
    {
        private static readonly Regex Label = new Regex(@"^(VIRTUE\b[^\n]*?) v\d+(\.\d+)*$");

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Init()
        {
            Apply();
            SceneManager.sceneLoaded += (s, m) => Apply();
        }

        public static string Fix(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            Match m = Label.Match(text.Trim());
            return m.Success ? m.Groups[1].Value + " v" + Application.version : text;
        }

        private static void Apply()
        {
            foreach (var t in Object.FindObjectsByType<UnityEngine.UI.Text>(FindObjectsInactive.Include))
            {
                string f = Fix(t.text);
                if (f != t.text) t.text = f;
            }
            foreach (var t in Object.FindObjectsByType<TMPro.TMP_Text>(FindObjectsInactive.Include))
            {
                string f = Fix(t.text);
                if (f != t.text) t.text = f;
            }
        }
    }
}
