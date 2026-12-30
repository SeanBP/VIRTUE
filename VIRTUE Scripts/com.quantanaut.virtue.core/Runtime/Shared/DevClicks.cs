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
    // "Script.Method()" calls a method taking nothing (see Press).
    // "!name" saves a screenshot as name.png in the folder VIRTUE_DEV_SHOTS
    // (else the app's data folder); "!quit" quits, after any screenshot of
    // that frame is written; "!fps=N" logs the next N seconds' frame
    // times. With these, a Windows build of an edition shows
    // its screens without its device (e.g. Mobile without a phone).
    public sealed class DevClicks : MonoBehaviour
    {
        private struct Click { public float at; public string name; }
        private Click[] clicks;
        private int next;
        private float quitAt = -1f;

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
                string name = clicks[next].name;
                if (name == "!quit") quitAt = Time.realtimeSinceStartup + 1f;
                else if (name == "!sliders=min" || name == "!sliders=max") SetSliders(name.EndsWith("max"));
                else if (name == "!count3d") Count3D();
                else if (name == "!queues") Queues();
                else if (name.StartsWith("!fps=")) StartCoroutine(Fps(name.Substring(5)));
                else if (name.StartsWith("!")) StartCoroutine(Shoot(name.Substring(1)));
                else Press(name);
                next++;
            }
            if (quitAt >= 0f && Time.realtimeSinceStartup >= quitAt)
            {
                Debug.Log("DevClicks: quit");
                Application.Quit();
                quitAt = -1f;
            }
        }

        // "!sliders=min" / "!sliders=max": every slider's handle to that end,
        // without notifying (nothing changes but the handles), for checking
        // the handles' room at the ends.
        private static void SetSliders(bool max)
        {
            foreach (Slider s in FindObjectsByType<Slider>(FindObjectsInactive.Include))
                s.SetValueWithoutNotify(max ? s.maxValue : s.minValue);
            Debug.Log("DevClicks: sliders " + (max ? "max" : "min"));
        }

        // "!queues": every active renderer's object, shader, queue, sorting
        // order and depth write, for checking draw order.
        private static void Queues()
        {
            foreach (Renderer r in FindObjectsByType<Renderer>(FindObjectsInactive.Exclude))
            {
                Material m = r.sharedMaterial;
                if (m == null) continue;
                string z = m.HasProperty("_ZWrite") ? m.GetFloat("_ZWrite").ToString() : "-";
                string up = r.transform.parent != null ? r.transform.parent.name : "-";
                Debug.Log("DevClicks: queue " + r.name + " < " + up + (r.enabled ? "" : " (off)") + " | " + m.shader.name + " | q " + m.renderQueue + " | so " + r.sortingOrder + " | zw " + z);
            }
        }

        // "!count3d": the 3D model objects alive (and how many have their
        // model), and all meshes and materials in memory, for checking that
        // reloading or switching worlds leaves no 3D model behind.
        private static void Count3D()
        {
            int holders = 0, loaded = 0;
            foreach (var m in FindObjectsByType<VirtueCore.Models.ModelObject>(FindObjectsInactive.Include))
            {
                holders++;
                Transform inner = m.transform.Find("3D Model");
                if (inner != null && inner.childCount > 0) loaded++;
            }
            Debug.Log("DevClicks: 3D model objects " + holders + ", loaded " + loaded + ", pending " + ModelFiles.Pending +
                      ", meshes " + Resources.FindObjectsOfTypeAll<Mesh>().Length +
                      ", materials " + Resources.FindObjectsOfTypeAll<Material>().Length +
                      ", textures " + Resources.FindObjectsOfTypeAll<Texture2D>().Length);
        }

        // "!fps=N": the frames of the next N seconds -- how many a second,
        // the 95th-percentile and longest frame, and how many took over 33 ms
        // (missed two refreshes at 60 Hz), for checking smoothness.
        private static System.Collections.IEnumerator Fps(string seconds)
        {
            float.TryParse(seconds, NumberStyles.Float, CultureInfo.InvariantCulture, out float span);
            if (!(span > 0f)) span = 5f;
            var times = new System.Collections.Generic.List<float>();
            float start = Time.realtimeSinceStartup;
            yield return null;
            while (Time.realtimeSinceStartup - start < span)
            {
                times.Add(Time.unscaledDeltaTime);
                yield return null;
            }
            float total = 0f; int slow = 0, late = 0;
            foreach (float t in times) { total += t; if (t > 0.033f) slow++; if (t > 0.017f) late++; }
            times.Sort();
            float At(int pct) => times.Count > 0 ? times[(times.Count - 1) * pct / 100] : 0f;
            Debug.Log(string.Format(CultureInfo.InvariantCulture, "DevClicks: fps {0:F1} over {1} frames; p50 {2:F1} ms, p95 {3:F1} ms, max {4:F1} ms, {5} over 17 ms, {6} over 33 ms",
                times.Count / Mathf.Max(total, 1e-6f), times.Count, 1000f * At(50), 1000f * At(95), 1000f * At(100), late, slow));
        }

        // The screen as shown, at the end of this frame.
        private static System.Collections.IEnumerator Shoot(string name)
        {
            yield return new WaitForEndOfFrame();
            string folder = System.Environment.GetEnvironmentVariable("VIRTUE_DEV_SHOTS");
            if (string.IsNullOrEmpty(folder)) folder = Application.persistentDataPath;
            string path = System.IO.Path.Combine(folder, name + ".png");
            Texture2D tex = null;
            try
            {
                System.IO.Directory.CreateDirectory(folder);
                tex = ScreenCapture.CaptureScreenshotAsTexture();
                // (opaque, as on screen: see-through parts leave the frame's
                // alpha near 0, so they vanish wherever a viewer uses it)
                Color32[] px = tex.GetPixels32();
                for (int i = 0; i < px.Length; i++) px[i].a = 255;
                tex.SetPixels32(px);
                System.IO.File.WriteAllBytes(path, tex.EncodeToPNG());
                Debug.Log("DevClicks: shot " + path);
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("DevClicks: shot " + name + " failed: " + e.Message);
            }
            finally
            {
                if (tex != null) Destroy(tex);
            }
        }

        private static void Press(string name)
        {
            // "Script.Method=argument": calls a public method taking one
            // string on the scene's script of that name, e.g.
            // ComponentMaker.LoadModelFile=ePIC.json.
            // "Script.Method()": calls a method taking nothing, public or not,
            // e.g. PauseMenu.Pause() (Mobile's menus open with a swipe).
            if (name.EndsWith("()") && name.IndexOf('.') > 0 && name.IndexOf('/') < 0)
            {
                int d = name.IndexOf('.');
                string type = name.Substring(0, d), call = name.Substring(d + 1, name.Length - d - 3);
                const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                foreach (MonoBehaviour mb in FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Exclude))
                {
                    if (mb.GetType().Name != type) continue;
                    var m = mb.GetType().GetMethod(call, Any, null, System.Type.EmptyTypes, null);
                    if (m == null) break;
                    Debug.Log("DevClicks: " + name);
                    m.Invoke(mb, null);
                    return;
                }
                Debug.LogWarning("DevClicks: no " + name);
                return;
            }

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
