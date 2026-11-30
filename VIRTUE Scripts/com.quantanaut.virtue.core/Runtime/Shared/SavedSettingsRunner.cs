using UnityEngine;

namespace VirtueCore.Shared
{
    // Runs SavedSettings' captures on a timer and when the app is left
    // (paused, unfocused or quit). Created on demand; lives across scene
    // reloads.
    internal class SavedSettingsRunner : MonoBehaviour
    {
        private static SavedSettingsRunner instance;
        private float nextCapture;

        public static void Ensure()
        {
            if (instance != null) return;
            var go = new GameObject("Saved Settings");
            go.hideFlags = HideFlags.HideInHierarchy;
            DontDestroyOnLoad(go);
            instance = go.AddComponent<SavedSettingsRunner>();
        }

        private void LateUpdate()
        {
            if (Time.unscaledTime < nextCapture) return;
            nextCapture = Time.unscaledTime + SavedSettings.Interval;
            SavedSettings.CaptureAndSave();
        }

        private void OnApplicationPause(bool paused)
        {
            if (paused) SavedSettings.CaptureAndSave();
        }

        private void OnApplicationFocus(bool focused)
        {
            if (!focused) SavedSettings.CaptureAndSave();
        }

        private void OnApplicationQuit()
        {
            SavedSettings.CaptureAndSave();
        }
    }
}
