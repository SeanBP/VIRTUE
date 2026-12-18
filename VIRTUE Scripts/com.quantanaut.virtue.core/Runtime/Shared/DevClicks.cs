#if VIRTUE_DEV
using System.Globalization;
using UnityEngine;
using UnityEngine.UI;

namespace VirtueCore.Shared
{
    // Development builds only: presses buttons on a timer, for checking menus
    // without touching the mouse. VIRTUE_DEV_CLICKS holds "seconds:button"
    // pairs separated by ';', a button named by its GameObject, or by
    // "Parent/Button" when the name alone is ambiguous, e.g.
    //   3:Settings Menu;8:Event Dropdown/File Browser Opener
    public sealed class DevClicks : MonoBehaviour
    {
        private struct Click { public float at; public string name; }
        private Click[] clicks;
        private int next;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Start0()
        {
            string spec = System.Environment.GetEnvironmentVariable("VIRTUE_DEV_CLICKS");
            if (string.IsNullOrEmpty(spec)) return;
            var go = new GameObject("Dev Clicks");
            DontDestroyOnLoad(go);
            var dc = go.AddComponent<DevClicks>();
            string[] parts = spec.Split(';');
            dc.clicks = new Click[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                int colon = parts[i].IndexOf(':');
                float.TryParse(parts[i].Substring(0, colon), NumberStyles.Float, CultureInfo.InvariantCulture, out dc.clicks[i].at);
                dc.clicks[i].name = parts[i].Substring(colon + 1).Trim();
            }
        }

        private void Update()
        {
            while (clicks != null && next < clicks.Length && Time.realtimeSinceStartup >= clicks[next].at)
            {
                Press(clicks[next].name);
                next++;
            }
        }

        private static void Press(string name)
        {
            // "Script.Method=argument": calls a public method taking one
            // string on the scene's script of that name, e.g.
            // ComponentMaker.LoadModelFile=ePIC.json.
            int dot = name.IndexOf('.'), eq = name.IndexOf('=');
            if (dot > 0 && eq > dot && name.IndexOf('/') < 0)
            {
                string script = name.Substring(0, dot), method = name.Substring(dot + 1, eq - dot - 1), arg = name.Substring(eq + 1);
                foreach (MonoBehaviour mb in FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Exclude))
                {
                    if (mb.GetType().Name != script) continue;
                    var m = mb.GetType().GetMethod(method, new[] { typeof(string) });
                    if (m == null) break;
                    Debug.Log("DevClicks: " + name);
                    m.Invoke(mb, new object[] { arg });
                    return;
                }
                Debug.LogWarning("DevClicks: no " + script + "." + method + "(string)");
                return;
            }

            string parent = null;
            int slash = name.LastIndexOf('/');
            if (slash > 0) { parent = name.Substring(0, slash); name = name.Substring(slash + 1); }
            foreach (Button b in FindObjectsByType<Button>(FindObjectsInactive.Exclude))
            {
                if (b.name != name) continue;
                if (parent != null && (b.transform.parent == null || b.transform.parent.name != parent)) continue;
                Debug.Log("DevClicks: " + (parent != null ? parent + "/" : "") + name);
                b.onClick.Invoke();
                return;
            }
            Debug.LogWarning("DevClicks: no button " + name);
        }
    }
}
#endif
