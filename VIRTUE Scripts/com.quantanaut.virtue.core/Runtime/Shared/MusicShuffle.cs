using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace VirtueCore.Shared
{
    // Background music: plays the clips in a project's Resources/Music folder
    // in shuffled order on the scene's AudioSource, one after another.
    //
    // The order is a shuffle bag: every track plays once before any repeats,
    // and a fresh bag never starts with the track that just ended. The bag is
    // saved, so a new launch carries on with tracks not yet heard instead of
    // starting over. Editions without a Resources/Music folder are left
    // alone. (Lite has three tracks, to keep its download small.)
    //
    // It also swaps the old music credit for the current one and centres the
    // "Volume" label over its slider, both at runtime so the scenes stay as
    // they are.
    public class MusicShuffle : MonoBehaviour
    {
        private const string ResourceFolder = "Music";
        private const string BagKey = "music.bag";
        private const string LastKey = "music.last";

        private const string OldCredit = "Music: Josh Puddington";
        private const string NewCredit = "Music: Kevin MacLeod (CC BY 4.0)"; // one line, like the old credit; full credits in the guide

        // Loudness matching, in dB per track: brings each one up to the level
        // of the original VIRTUE track (Electric Atmosphere), so the volume
        // slider means the same as before. Measured as the RMS of each
        // peak-normalised track (Unity's import normalises the peak).
        private static readonly Dictionary<string, float> TrackGainDb = new Dictionary<string, float>
        {
            { "Arcadia", 4.2f }, { "Beauty Flow", 4.4f }, { "Brittle Rille", 2.0f },
            { "Clean Soul", 2.4f }, { "Deliberate Thought", 3.7f }, { "Dreams Become Real", 2.1f },
            { "Eternal Hope", 4.3f }, { "Floating Cities", 1.0f }, { "Frost Waltz", 3.9f },
            { "Lightless Dawn", 8.4f },
        };

        private static MusicShuffle current;
        private static float volume = -1f; // the user's setting; -1 until set

        // The user's music volume (the menu slider). The AudioSource gets
        // this times the current track's loudness correction.
        public static float Volume
        {
            get { return volume >= 0f ? volume : (current != null && current.source != null ? current.source.volume : 0f); }
            set { volume = Mathf.Max(0f, value); if (current != null) current.ApplyVolume(); }
        }

        private AudioSource source;
        private AudioClip[] clips;
        private readonly List<string> bag = new List<string>();
        private float startedAt;
        private float silentFor;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Init()
        {
            Apply();
            SceneManager.sceneLoaded += (s, m) => Apply();
        }

        private static void Apply()
        {
            FixCredits();
            CentreVolumeLabels();

            AudioClip[] clips = Resources.LoadAll<AudioClip>(ResourceFolder);
            if (clips == null || clips.Length == 0) return;

            // Each VIRTUE scene has a single AudioSource: the music. Lite's
            // scene has none (nor a listener), so one is made here.
            AudioSource[] sources = Object.FindObjectsByType<AudioSource>(FindObjectsInactive.Include);
            AudioSource source;
            if (sources.Length > 0) source = sources[0];
            else
            {
                var go = new GameObject("Music");
                source = go.AddComponent<AudioSource>();
                source.playOnAwake = false;
                source.spatialBlend = 0f;
                source.volume = 0.05f;   // the settings menu's default (its slider runs 0 to 0.1)
            }
            if (Object.FindAnyObjectByType<AudioListener>(FindObjectsInactive.Exclude) == null)
                source.gameObject.AddComponent<AudioListener>();
            if (source.GetComponent<MusicShuffle>() != null) return;

            MusicShuffle player = source.gameObject.AddComponent<MusicShuffle>();
            player.source = source;
            System.Array.Sort(clips, (a, b) => string.CompareOrdinal(a.name, b.name));
            player.clips = clips;
        }

        private void OnDestroy()
        {
            if (current == this) current = null;
        }

        private void ApplyVolume()
        {
            if (source == null) return;
            float gainDb = 0f;
            if (source.clip != null) TrackGainDb.TryGetValue(source.clip.name, out gainDb);
            source.volume = Mathf.Clamp01(volume * Mathf.Pow(10f, gainDb / 20f));
        }

        private void Start()
        {
            if (source == null) return;
            current = this;
            // Whatever the scene or menu set before this took over is the
            // user's volume.
            if (volume < 0f) volume = source.volume;
            source.Stop();
            source.loop = false;
            LoadBag();
            PlayNext();
        }

        private void Update()
        {
            if (source == null || clips == null) return;
            // Only an ended track counts: paused audio or a clip still
            // streaming in is not silence. (A paused app doesn't update.)
            if (source.isPlaying || AudioListener.pause)
            {
                silentFor = 0f;
                return;
            }
            silentFor += Time.unscaledDeltaTime;
            if (silentFor > 0.5f && Time.realtimeSinceStartup - startedAt > 2f)
                PlayNext();
        }

        private void PlayNext()
        {
            silentFor = 0f;
            if (bag.Count == 0) Refill(PlayerPrefs.GetString(LastKey, ""));

            string name = bag[0];
            bag.RemoveAt(0);
            source.clip = Find(name); // the bag only ever holds loaded names
            ApplyVolume();
            source.Play();
            Debug.Log("[Music] Playing " + name);
#if VIRTUE_DEV
            // Testing the hand-off between tracks: -musicSkip starts each one
            // a few seconds before its end.
            if (System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-musicSkip") >= 0)
                source.time = Mathf.Max(0f, source.clip.length - 4f);
#endif
            startedAt = Time.realtimeSinceStartup;
            PlayerPrefs.SetString(LastKey, name);
            SaveBag();
        }

        // A new random order of every track, never starting with the last one
        // played (so the same track can't play twice in a row).
        private void Refill(string last)
        {
            bag.Clear();
            foreach (AudioClip c in clips) bag.Add(c.name);
            for (int i = bag.Count - 1; i > 0; i--)
            {
                int j = Random.Range(0, i + 1);
                string t = bag[i]; bag[i] = bag[j]; bag[j] = t;
            }
            if (bag.Count > 1 && bag[0] == last)
            {
                int j = Random.Range(1, bag.Count);
                string t = bag[0]; bag[0] = bag[j]; bag[j] = t;
            }
        }

        private void LoadBag()
        {
            bag.Clear();
            string saved = PlayerPrefs.GetString(BagKey, "");
            if (saved.Length > 0)
                foreach (string name in saved.Split('|'))
                    if (Find(name) != null && !bag.Contains(name)) bag.Add(name);
            // Launching always starts on a random track from what's left.
            if (bag.Count > 1)
            {
                int j = Random.Range(0, bag.Count);
                string t = bag[0]; bag[0] = bag[j]; bag[j] = t;
            }
        }

        private void SaveBag()
        {
            PlayerPrefs.SetString(BagKey, string.Join("|", bag));
            PlayerPrefs.Save();
        }

        private AudioClip Find(string name)
        {
            foreach (AudioClip c in clips) if (c.name == name) return c;
            return null;
        }

        private static void FixCredits()
        {
            foreach (Text t in Object.FindObjectsByType<Text>(FindObjectsInactive.Include))
                if (t.text != null && t.text.Contains(OldCredit))
                    t.text = t.text.Replace(OldCredit, NewCredit);
        }

        // The label sat in a box centred over the slider but was drawn
        // left-aligned, so it looked off-centre. Centre the text and line the
        // box up with the slider.
        private static void CentreVolumeLabels()
        {
            foreach (Text t in Object.FindObjectsByType<Text>(FindObjectsInactive.Include))
            {
                if (t.text == null || t.text.Trim() != "Volume") continue;
                Transform parent = t.transform.parent;
                Slider slider = t.GetComponentInParent<Slider>(true);
                if (slider == null && parent != null) slider = parent.GetComponentInChildren<Slider>(true);
                if (slider == null) continue;

                t.alignment = CentreOf(t.alignment);
                RectTransform label = t.rectTransform;
                RectTransform bar = (RectTransform)slider.transform;
                Vector3[] corners = new Vector3[4];
                bar.GetWorldCorners(corners);
                Vector3 barCentre = (corners[0] + corners[2]) * 0.5f;
                label.GetWorldCorners(corners);
                Vector3 labelCentre = (corners[0] + corners[2]) * 0.5f;
                Vector3 shift = label.parent != null
                    ? label.parent.InverseTransformVector(new Vector3(barCentre.x - labelCentre.x, 0f, 0f))
                    : new Vector3(barCentre.x - labelCentre.x, 0f, 0f);
                label.anchoredPosition += new Vector2(shift.x, 0f);
            }
        }

        private static TextAnchor CentreOf(TextAnchor a)
        {
            switch (a)
            {
                case TextAnchor.UpperLeft: case TextAnchor.UpperRight: return TextAnchor.UpperCenter;
                case TextAnchor.LowerLeft: case TextAnchor.LowerRight: return TextAnchor.LowerCenter;
                case TextAnchor.MiddleLeft: case TextAnchor.MiddleRight: return TextAnchor.MiddleCenter;
                default: return a;
            }
        }
    }
}
