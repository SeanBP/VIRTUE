using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace VirtueCore.Shared
{
    // Remembers the user's settings between launches (last files, playback,
    // camera, grids, sliders...) in a small JSON file in the app's
    // persistent data folder, one per edition since each has its own
    // product name.
    //
    // Scripts read what they need while starting up, and register a capture
    // callback that writes their current state here. Captures run every half
    // second and once more when the app is paused, loses focus or quits, so
    // the file always holds the latest state, however the app is closed.
    //
    // Nothing is recorded during a tour (the tour drives the camera, model
    // and events itself; leaving it restores the user's own state, which is
    // then recorded as usual), or between Reset and the scene reloading.
    public static class SavedSettings
    {
        private const string FileName = "settings.json";
        private const float CaptureInterval = 0.5f;

        [Serializable]
        private class Entry
        {
            public string key;
            public string value;
        }

        [Serializable]
        private class Store
        {
            public List<Entry> entries = new List<Entry>();
        }

        private static Dictionary<string, string> values;
        private static bool dirty;
        private static bool frozen;
        private static readonly List<KeyValuePair<UnityEngine.Object, Action>> captures =
            new List<KeyValuePair<UnityEngine.Object, Action>>();

        // True while a tour is running. Set by the tour code.
        public static bool Suspended { get; set; }

        // Whether captures should record right now.
        public static bool Recording => !Suspended && !frozen;

        private static string FilePath => Path.Combine(Application.persistentDataPath, FileName);

        // ---- Reading ----

        // True if there are saved settings at all (i.e. not a first launch,
        // and not since Reset).
        public static bool Any
        {
            get { Load(); return values.Count > 0; }
        }

        public static bool Has(string key)
        {
            Load();
            return values.ContainsKey(key);
        }

        public static bool TryGetString(string key, out string value)
        {
            Load();
            return values.TryGetValue(key, out value);
        }

        public static string GetString(string key, string fallback)
        {
            return TryGetString(key, out string value) ? value : fallback;
        }

        public static bool TryGetFloat(string key, out float value)
        {
            value = 0f;
            return TryGetString(key, out string text) &&
                   float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
                   !float.IsNaN(value) && !float.IsInfinity(value);
        }

        public static float GetFloat(string key, float fallback)
        {
            return TryGetFloat(key, out float value) ? value : fallback;
        }

        public static int GetInt(string key, int fallback)
        {
            return TryGetString(key, out string text) &&
                   int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
                ? value : fallback;
        }

        public static bool GetBool(string key, bool fallback)
        {
            if (!TryGetString(key, out string text)) return fallback;
            if (text == "1") return true;
            if (text == "0") return false;
            return fallback;
        }

        public static bool TryGetVector3(string key, out Vector3 value)
        {
            value = Vector3.zero;
            float[] parts = ParseFloats(key, 3);
            if (parts == null) return false;
            value = new Vector3(parts[0], parts[1], parts[2]);
            return true;
        }

        public static bool TryGetQuaternion(string key, out Quaternion value)
        {
            value = Quaternion.identity;
            float[] parts = ParseFloats(key, 4);
            if (parts == null) return false;
            Quaternion q = new Quaternion(parts[0], parts[1], parts[2], parts[3]);
            float magnitude = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            if (magnitude < 1e-4f) return false;
            value = new Quaternion(q.x / magnitude, q.y / magnitude, q.z / magnitude, q.w / magnitude);
            return true;
        }

        private static float[] ParseFloats(string key, int count)
        {
            if (!TryGetString(key, out string text) || string.IsNullOrEmpty(text)) return null;
            string[] parts = text.Split(',');
            if (parts.Length != count) return null;
            float[] result = new float[count];
            for (int i = 0; i < count; i++)
            {
                if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out result[i]) ||
                    float.IsNaN(result[i]) || float.IsInfinity(result[i]))
                    return null;
            }
            return result;
        }

        // ---- Writing (from capture callbacks) ----

        public static void SetString(string key, string value)
        {
            if (!Recording) return;
            Load();
            value ??= "";
            if (values.TryGetValue(key, out string old) && old == value) return;
            values[key] = value;
            dirty = true;
        }

        public static void SetFloat(string key, float value) =>
            SetString(key, value.ToString("R", CultureInfo.InvariantCulture));

        public static void SetInt(string key, int value) =>
            SetString(key, value.ToString(CultureInfo.InvariantCulture));

        public static void SetBool(string key, bool value) => SetString(key, value ? "1" : "0");

        public static void SetVector3(string key, Vector3 v) =>
            SetString(key, string.Join(",", F(v.x), F(v.y), F(v.z)));

        public static void SetQuaternion(string key, Quaternion q) =>
            SetString(key, string.Join(",", F(q.x), F(q.y), F(q.z), F(q.w)));

        private static string F(float value) => value.ToString("R", CultureInfo.InvariantCulture);

        // ---- Capturing ----

        // capture is called periodically (while owner exists) to record the
        // owner's current state with the Set* methods above.
        public static void Register(UnityEngine.Object owner, Action capture)
        {
            if (owner == null || capture == null) return;
            SavedSettingsRunner.Ensure();
            captures.Add(new KeyValuePair<UnityEngine.Object, Action>(owner, capture));
        }

        // Records everything now and writes the file if anything changed.
        public static void CaptureAndSave()
        {
            if (Recording)
            {
                captures.RemoveAll(c => c.Key == null);
                // A copy, in case a capture registers another.
                foreach (var c in captures.ToArray())
                {
                    if (c.Key == null) continue;
                    try { c.Value(); }
                    catch (Exception e) { Debug.LogWarning("Saving settings: " + e.Message); }
                }
            }
            Save();
        }

        // ---- Sliders ----

        // Restores every slider under root (inactive ones included) to its
        // saved value -- through slider.value, so whatever the slider is
        // wired to applies it as if the user had moved it -- and records them
        // from then on. Sliders are keyed by their path under root.
        public static void TrackSliders(GameObject root, params Slider[] exclude)
        {
            if (root == null) return;
            var excluded = new HashSet<Slider>(exclude ?? Array.Empty<Slider>());
            var tracked = new List<KeyValuePair<string, Slider>>();

            foreach (Slider slider in root.GetComponentsInChildren<Slider>(true))
            {
                if (slider == null || excluded.Contains(slider)) continue;
                string key = "slider." + PathUnder(slider.transform, root.transform);
                tracked.Add(new KeyValuePair<string, Slider>(key, slider));

                if (TryGetFloat(key, out float value))
                    slider.value = Mathf.Clamp(value, slider.minValue, slider.maxValue);
            }

            Register(root, () =>
            {
                foreach (var pair in tracked)
                {
                    if (pair.Value != null)
                        SetFloat(pair.Key, pair.Value.value);
                }
            });
        }

        private static string PathUnder(Transform t, Transform root)
        {
            var names = new List<string>();
            while (t != null && t != root)
            {
                names.Add(t.name);
                t = t.parent;
            }
            names.Reverse();
            return string.Join("/", names);
        }

        // ---- Reset ----

        // Forgets every saved setting and reloads the scene, so it starts
        // with the defaults. Nothing is recorded until the scene has loaded,
        // so the state being thrown away can't be written back meanwhile.
        public static void ClearAndReloadScene()
        {
            Clear();
            ReloadScene();
        }

        // Reloads the scene keeping the saved settings, which it then starts
        // from. Nothing is recorded until it has loaded (so a tour being
        // left this way isn't recorded on the way out).
        public static void ReloadScene()
        {
            frozen = true;
            Suspended = false;
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneLoaded += OnSceneLoaded;
            SceneManager.LoadScene(SceneManager.GetActiveScene().name);
        }

        public static void Clear()
        {
            values = new Dictionary<string, string>();
            dirty = false;
            try
            {
                if (File.Exists(FilePath)) File.Delete(FilePath);
            }
            catch (Exception e)
            {
                Debug.LogWarning("Could not delete saved settings: " + e.Message);
            }
        }

        private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            frozen = false;
        }

        // ---- File ----

        private static void Load()
        {
            if (values != null) return;
            values = new Dictionary<string, string>();
            try
            {
                if (!File.Exists(FilePath)) return;
                Store store = JsonUtility.FromJson<Store>(File.ReadAllText(FilePath));
                if (store?.entries == null) return;
                foreach (Entry e in store.entries)
                {
                    if (e != null && !string.IsNullOrEmpty(e.key))
                        values[e.key] = e.value ?? "";
                }
            }
            catch (Exception e)
            {
                // A damaged file is ignored (and replaced on the next save).
                Debug.LogWarning("Could not read saved settings: " + e.Message);
                values.Clear();
            }
        }

        private static void Save()
        {
            if (!dirty || values == null) return;
            dirty = false;
            try
            {
                var store = new Store();
                foreach (var pair in values)
                    store.entries.Add(new Entry { key = pair.Key, value = pair.Value });
                store.entries.Sort((a, b) => string.CompareOrdinal(a.key, b.key));

                // Written to a temporary file first, so a crash mid-write
                // can't leave a half-written settings file behind.
                string temp = FilePath + ".tmp";
                File.WriteAllText(temp, JsonUtility.ToJson(store, true));
                if (File.Exists(FilePath)) File.Delete(FilePath);
                File.Move(temp, FilePath);
            }
            catch (Exception e)
            {
                Debug.LogWarning("Could not save settings: " + e.Message);
            }
        }

        internal const float Interval = CaptureInterval;
    }
}
