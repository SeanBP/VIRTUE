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
    // its end. EventPlayback reads it when the event is built and hides the
    // object once the event's clock passes it. (It used to check that itself
    // every frame, one script per object; now it only holds the time.)
    public sealed class VanishAt : MonoBehaviour
    {
        public float end;

        public static void Add(GameObject go, float end)
        {
            if (!float.IsNaN(end) && go != null)
                go.AddComponent<VanishAt>().end = end;
        }
    }
}
