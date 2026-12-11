using UnityEngine;

namespace VirtueCore.Shared
{
    // 4x MSAA in every app. Thin lines (part outlines, beam tracks, grid)
    // shimmer as the camera moves without it; the quality levels the apps
    // start in have it off (Android, VR) or at 2x (desktop). Set in code at
    // startup so the projects' quality settings stay as they are.
    public static class AntiAliasing
    {
        public const int Samples = 4;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Apply()
        {
            QualitySettings.antiAliasing = Samples;
        }
    }
}
