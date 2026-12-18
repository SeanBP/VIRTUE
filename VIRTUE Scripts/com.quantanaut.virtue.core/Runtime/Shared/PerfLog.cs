#if VIRTUE_DEV
using UnityEngine;

namespace VirtueCore.Shared
{
    // DEV builds only: logs the frame rate Unity actually reaches every two
    // seconds ("[Perf] ..."), for checking heavy event files on devices where
    // the compositor's counters don't tell the app's frames apart.
    public class PerfLog : MonoBehaviour
    {
        private float elapsed, worst;
        private int frames, lastGc;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Init()
        {
            GameObject go = new GameObject("PerfLog");
            DontDestroyOnLoad(go);
            go.AddComponent<PerfLog>();
        }

        private void Update()
        {
            float dt = Time.unscaledDeltaTime;
            elapsed += dt; frames++;
            if (dt > worst) worst = dt;
            int gc = System.GC.CollectionCount(0);
            if (dt > 0.04f)
                Debug.Log(string.Format("[Slow] frame {0} {1:F0} ms, gc {2}", Time.frameCount, dt * 1000f, gc - lastGc));
            lastGc = gc;
            if (elapsed < 2f) return;
            Debug.Log(string.Format("[Perf] {0:F1} fps, worst frame {1:F0} ms", frames / elapsed, worst * 1000f));
            elapsed = 0f; frames = 0; worst = 0f;
        }
    }
}
#endif
