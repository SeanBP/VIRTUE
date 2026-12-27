#if VIRTUE_DEV
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace VirtueCore.Shared
{
    // DEV builds only: logs the frame rate Unity actually reaches every two
    // seconds ("[Perf] ..."), for checking heavy event files on devices where
    // the compositor's counters don't tell the app's frames apart. A slow
    // frame ("[Slow] ...") also lists the parts of the app's own work that
    // were timed in it (PerfLog.Add), so what's left is Unity's.
    [DefaultExecutionOrder(-32000)]
    public class PerfLog : MonoBehaviour
    {
        private float elapsed, worst;
        private int frames, lastGc;

        // The timed parts of the frame being run, and of the one before.
        private static Dictionary<string, double> parts = new Dictionary<string, double>();
        private static Dictionary<string, double> before = new Dictionary<string, double>();

        // Adds ms to the part `name` of this frame's work.
        public static void Add(string name, double ms)
        {
            parts.TryGetValue(name, out double had);
            parts[name] = had + ms;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Init()
        {
            GameObject go = new GameObject("PerfLog");
            DontDestroyOnLoad(go);
            go.AddComponent<PerfLog>();
            go.AddComponent<PerfLogEnd>();
        }

        private static long lastNow;

        // When this frame's scripts began (the first Update) and ended (the
        // last LateUpdate): what lies between the end and the next frame's
        // first Update is Unity's rendering, waiting on the graphics card,
        // input and physics.
        private static long scriptsFrom, scriptsTo;
        internal static void ScriptsEnded()
        {
            scriptsTo = System.Diagnostics.Stopwatch.GetTimestamp();
            Add("scripts (all)", (scriptsTo - scriptsFrom) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
        }

        private void Update()
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            double f = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            if (scriptsTo > scriptsFrom)
                Add("render+wait", (now - scriptsTo) * f);
            if (lastNow > 0) Add("wall", (now - lastNow) * f);   // (this clock's, Update to Update)
            lastNow = now;
            scriptsFrom = now;
            // (first of every Update: the parts so far were the last frame's)
            var swap = before; before = parts; parts = swap; parts.Clear();
            float dt = Time.unscaledDeltaTime;
            elapsed += dt; frames++;
            if (dt > worst) worst = dt;
            int gc = System.GC.CollectionCount(0);
            // (by this clock, Update to Update: Unity's deltaTime gives a
            // frame's length one frame late)
            if (before.TryGetValue("wall", out double wall) && wall > 40.0)
            {
                var s = new StringBuilder();
                s.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "[Slow] frame {0} {1:F0} ms, gc {2}",
                    Time.frameCount - 1, wall, gc - lastGc);
                foreach (var kv in before)
                    if (kv.Value >= 1.0 && kv.Key != "wall")
                        s.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "; {0} {1:F0}", kv.Key, kv.Value);
                Debug.Log(s.ToString());
            }
            lastGc = gc;
            if (elapsed < 2f) return;
            Debug.Log(string.Format("[Perf] {0:F1} fps, worst frame {1:F0} ms", frames / elapsed, worst * 1000f));
            elapsed = 0f; frames = 0; worst = 0f;
        }
    }

    // The last LateUpdate of every frame (PerfLog.ScriptsEnded).
    [DefaultExecutionOrder(32000)]
    public class PerfLogEnd : MonoBehaviour
    {
        private void LateUpdate() => PerfLog.ScriptsEnded();
    }
}
#endif
