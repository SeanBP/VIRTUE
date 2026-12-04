using System;
using UnityEngine;

namespace VirtueCore.Recording
{
    // How the rest of VIRTUE talks to the recorder (see RecorderController).
    //
    // A recording notices on its own when something is shown, hidden or
    // moved. Colour changes it can't see that way, so whatever changes a
    // part's colour while VIRTUE runs (ComponentFade's tour fades) reports
    // it here.
    public static class RecordingHooks
    {
        public static event Action<Renderer> ColorChanged;

        // True while a recording is being rendered to video: the scene is
        // then driven from the recording, so anything animating on its own
        // (a fade still in progress) holds still until it's done.
        public static bool Rendering { get; internal set; }

        public static void NotifyColorChanged(Renderer renderer)
        {
            if (renderer != null) ColorChanged?.Invoke(renderer);
        }
    }
}
