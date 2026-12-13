using UnityEngine;

namespace VirtueCore.Events
{
    // The shown event's clock: its time now, in the file's time unit (set
    // each frame by EventParticles.Animate, which every edition calls with
    // the event's time).
    public static class EventClock
    {
        public static float Now = float.NegativeInfinity;
    }

    // On a hit, cluster, jet, block or hexahedron given "time": [start, end]:
    // the editions show it from start on, and this hides it again once the
    // clock passes end (LateUpdate runs after their Update has shown it).
    public sealed class VanishAt : MonoBehaviour
    {
        public float end;
        private Renderer shape;

        private void Awake() => shape = GetComponent<Renderer>();

        private void LateUpdate()
        {
            if (shape != null && shape.enabled && EventClock.Now > end)
                shape.enabled = false;
        }

        public static void Add(GameObject go, float end)
        {
            if (!float.IsNaN(end) && go != null)
                go.AddComponent<VanishAt>().end = end;
        }
    }
}
