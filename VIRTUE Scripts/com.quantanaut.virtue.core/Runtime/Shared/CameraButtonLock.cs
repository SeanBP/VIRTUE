using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace VirtueCore.Shared
{
    // While a scene's own camera holds the view (a world scene with a
    // "camera", and the moves between such scenes), the buttons that would
    // move or turn the camera are greyed out: the views, Reset Position,
    // Circle Camera, gravity, and on the phone VR and gyro modes. Each
    // edition's tours say when (Locked); every button gets back the state it
    // had, so a button another lock holds (recording, say) stays held.
    public sealed class CameraButtonLock : MonoBehaviour
    {
        // Whether the camera is held now (set by the edition's TourMaker).
        public static Func<bool> Locked;

        // The camera buttons, by their objects' names in every edition.
        private static readonly HashSet<string> Names = new HashSet<string>
        {
            "Camera View", "Top View", "Front View", "Side View", "Flip View", "Reset Position",
            "Circle Camera", "Toggle Gravity", "VR Mode", "Gyro Toggle Button"
        };

        private static CameraButtonLock instance;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if (instance != null) return;
            var go = new GameObject("Camera Button Lock");
            DontDestroyOnLoad(go);
            instance = go.AddComponent<CameraButtonLock>();
            // (a reloaded scene has new buttons: looked for again)
            UnityEngine.SceneManagement.SceneManager.sceneLoaded += (scene, mode) =>
            {
                if (instance == null) return;
                instance.held.Clear();
                instance.shown = false;
            };
        }

        // The buttons greyed out, with whether each could be pressed before.
        private readonly Dictionary<Button, bool> held = new Dictionary<Button, bool>();
        private bool shown;

        private void LateUpdate()
        {
            bool locked = false;
            try { locked = Locked != null && Locked(); }
            catch (MissingReferenceException) { Locked = null; }
            if (locked == shown) return;
            shown = locked;
            if (locked)
            {
                held.Clear();
                foreach (Button b in FindObjectsByType<Button>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                {
                    if (!Names.Contains(b.name)) continue;
                    held[b] = b.interactable;
                    b.interactable = false;
                }
            }
            else
            {
                foreach (var kv in held) if (kv.Key != null) kv.Key.interactable = kv.Value;
                held.Clear();
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Locked = null;
            instance = null;
        }
    }
}
