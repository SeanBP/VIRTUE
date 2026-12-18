using UnityEngine;

namespace VirtueCore.Events
{
    // The shown event's clock: its time now, in the file's time unit (set
    // each frame by EventParticles.Animate, which every edition calls with
    // the event's time).
    public static class EventClock
    {
        public static float Now = float.NegativeInfinity;

        // Real time for an event's clock to run on: Time.time, except that a
        // long frame (loading, a hitch) counts for at most MaxStep. The
        // playback slows through it rather than jumping on: a jump there
        // left the glow particles' worked-out times behind, and they stood
        // still until new ones were ready.
        public const float MaxStep = 0.1f;
        private static float playTime, lastTime;
        private static int playFrame = -1;

        public static float PlayTime
        {
            get
            {
                int frame = Time.frameCount;
                if (frame != playFrame)
                {
                    int frames = playFrame < 0 ? 0 : frame - playFrame;
                    playTime += Mathf.Min(Time.time - lastTime, frames * MaxStep);
                    lastTime = Time.time;
                    playFrame = frame;
                }
                return playTime;
            }
        }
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
