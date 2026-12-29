using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace VirtueCore.Recording
{
    // What an edition hands the recorder (Desktop and Lite: see their
    // RecorderSetup script).
    public sealed class RecorderConfig
    {
        public Camera camera;
        public Button buttonTemplate;          // styled like the menus' buttons; cloned for the panel
        public Texture2D logo;
        // Scripts that drive the scene; switched off while a recording is
        // rendered, so they don't fight the replay.
        public List<Behaviour> freezeWhileRendering = new List<Behaviour>();
        // Controls that load or unload files; locked while recording (a
        // load replaces the objects being recorded).
        public List<Selectable> lockWhileRecording = new List<Selectable>();
        // On-screen elements drawn into screenshots and videos as they show:
        // the HUD (titles, clock, colour bar; hidden with the HUD) and the
        // tour's text box.
        public List<GameObject> hud = new List<GameObject>();
        // The logo shown in the menus; L hides or shows it together with the
        // logo in screenshots and videos.
        public List<GameObject> menuLogos = new List<GameObject>();
        // Name tag pivots, which turn to face the camera.
        public Func<IList<GameObject>> billboards;
        // True while the scene is still settling (an event being cleared...).
        public Func<bool> sceneBusy;
    }

    // The recorder: a small panel (opened from the Camera menu) to start and
    // stop a recording or take a screenshot. Both show the 3D view with the
    // HUD (when it's on) and the tour's text box, leave out the menus and
    // cursor, and carry the VIRTUE logo in the bottom-right corner.
    //
    // A recording is made in two steps. While the user explores, the scene
    // is recorded as it changes (SceneRecorder), which costs very little, so
    // VIRTUE keeps running smoothly. After Stop, the recording is played back
    // frame by frame at 60 fps, in the window's shape when recording started
    // (short side 1080: FrameCapture.SizeFor), and saved as an MP4 (PNG frames
    // where there's no encoder), so the video is smooth however fast VIRTUE
    // ran at the time. The view is frozen with a progress bar meanwhile, and
    // afterwards everything is back exactly as it was at Stop.
    //
    // Shortcuts while the panel is open: C starts or stops recording, P
    // takes a screenshot. L, anywhere (not shown in the panel), hides or shows
    // the logo in screenshots and videos -- and the menus' logo with it, as
    // a reminder -- for images that mustn't carry it (press releases,
    // figures in papers); it's on by default and the choice is remembered.
    [DefaultExecutionOrder(32000)]
    public sealed class RecorderController : MonoBehaviour
    {
        public const int Fps = 60;
        public const float MaxSeconds = 600f;

        private enum State { Idle, Recording, Preparing, Rendering }

        private RecorderConfig config;
        private readonly SceneRecorder recorder = new SceneRecorder();
        private FrameCapture capture;
        private HudLayer hudLayer;
        private State state = State.Idle;
        private bool screenshotRequested;
        private bool cancelRequested;
        private Vector2Int recordSize;   // the video's size, fixed when recording starts
        private string lastSavedPath;

        private GameObject canvasObject, panel, overlay;
        private Button recordButton, screenshotButton, closeButton, showButton, cancelButton;
        private Text recordLabel, statusText, overlayText;
        private readonly Dictionary<Selectable, bool> lockedControls = new Dictionary<Selectable, bool>();

        // The logo setting at the start of the recording and each time L
        // changed it, as (seconds into the recording, on), so the video
        // follows it.
        private readonly List<KeyValuePair<float, bool>> logoChanges = new List<KeyValuePair<float, bool>>();

        public bool PanelOpen => panel != null && panel.activeSelf;
        public bool Busy => state != State.Idle;

        private const string LogoKey = "recorder.logo";

        // "Smooth camera motion": the video's camera path is smoothed when
        // it's rendered (SceneRecorder.SmoothCamera), over a Gaussian window of
        // this many seconds (sigma). Off by default; the live view never is.
        private const string SmoothKey = "recorder.smooth", SigmaKey = "recorder.smoothSigma";
        public const float MinSigma = 0.05f, MaxSigma = 1f, DefaultSigma = 0.3f;
        private bool smooth;
        private float sigma = DefaultSigma;
        private Button smoothButton;
        private Text smoothLabel, sigmaText;
        private Slider sigmaSlider;

        public void Configure(RecorderConfig config)
        {
            this.config = config;
            capture = new FrameCapture(config.logo)
            {
                ShowLogo = VirtueCore.Shared.SavedSettings.GetBool(LogoKey, true)
            };
            smooth = VirtueCore.Shared.SavedSettings.GetBool(SmoothKey, false);
            sigma = Mathf.Clamp(VirtueCore.Shared.SavedSettings.GetFloat(SigmaKey, DefaultSigma), MinSigma, MaxSigma);
            VirtueCore.Shared.SavedSettings.Register(this, () =>
            {
                VirtueCore.Shared.SavedSettings.SetBool(LogoKey, capture.ShowLogo);
                VirtueCore.Shared.SavedSettings.SetBool(SmoothKey, smooth);
                VirtueCore.Shared.SavedSettings.SetFloat(SigmaKey, sigma);
            });
            hudLayer = new HudLayer(config.hud);
            capture.Hud = hudLayer;
            ShowMenuLogos();
            BuildUI();
            panel.SetActive(false);
            overlay.SetActive(false);
            ShowHint();
        }

        public void TogglePanel()
        {
            if (state != State.Idle) { panel.SetActive(true); return; }
            panel.SetActive(!panel.activeSelf);
        }

        private void OnDestroy()
        {
            if (recorder.Recording) recorder.Discard();
            capture?.Dispose();
            hudLayer?.Dispose();
            if (canvasObject != null) Destroy(canvasObject);
        }

        private void Update()
        {
            if (config == null || state == State.Preparing || state == State.Rendering) return;
            if (Typing()) return;

            // L works anywhere (menus, tours, roaming), panel open or not.
            if (Input.GetKeyDown(KeyCode.L)) ToggleLogo();

            if (!PanelOpen) return;
            if (Input.GetKeyDown(KeyCode.C)) ToggleRecording();
            if (Input.GetKeyDown(KeyCode.P) && state == State.Idle) screenshotRequested = true;
        }

        // The menus' own logo follows the setting, so it's clear at a glance
        // whether screenshots and videos will carry it.
        private void ToggleLogo()
        {
            capture.ShowLogo = !capture.ShowLogo;
            if (state == State.Recording)
                logoChanges.Add(new KeyValuePair<float, bool>(recorder.Elapsed, capture.ShowLogo));
            ShowMenuLogos();
        }

        // Whether the logo was on t seconds into the recording.
        private bool LogoAt(float t)
        {
            bool on = logoChanges.Count > 0 && logoChanges[0].Value;
            foreach (KeyValuePair<float, bool> change in logoChanges)
            {
                if (change.Key > t) break;
                on = change.Value;
            }
            return on;
        }

        private void ShowMenuLogos()
        {
            foreach (GameObject logo in config.menuLogos)
                if (logo != null) logo.SetActive(capture.ShowLogo);
        }

        private static bool Typing()
        {
            GameObject selected = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
            if (selected == null) return false;
            InputField legacy = selected.GetComponent<InputField>();
            if (legacy != null && legacy.isFocused) return true;
            TMPro.TMP_InputField tmp = selected.GetComponent<TMPro.TMP_InputField>();
            return tmp != null && tmp.isFocused;
        }

        private void LateUpdate()
        {
            if (config == null) return;


            if (state == State.Recording)
            {
                recorder.Capture();
                if (recorder.ObjectsLost)
                {
                    recorder.Discard();
                    UnlockControls();
                    state = State.Idle;
                    SetRecordLabel();
                    SetStatus("The scene changed (a file was loaded), so the recording was discarded.", true);
                    return;
                }
                if (recorder.Duration >= MaxSeconds)
                    StopRecording();
                else
                    SetStatus("● REC  " + FormatDuration(recorder.Duration) + "    C: stop", false, recording: true);
            }

            if (screenshotRequested)
            {
                screenshotRequested = false;
                TakeScreenshot();
            }
        }

        // ---- Screenshot ----

        private void TakeScreenshot()
        {
            try
            {
                // (the window's shape at this moment)
                capture.SetSize(FrameCapture.SizeFor(Screen.width, Screen.height));
                hudLayer.Attach();
                byte[] rgba;
                try { rgba = capture.Render(config.camera); }
                finally { hudLayer.Detach(); }

                string path = RecorderPaths.NewBase(RecorderPaths.Pictures(), ".png") + ".png";
                FrameSinks.SavePng(path, rgba, capture.Width, capture.Height);
                Saved(path, "Screenshot saved: ");
            }
            catch (Exception ex)
            {
                Debug.LogError("Recorder: screenshot failed: " + ex);
                SetStatus("The screenshot couldn't be saved: " + ex.Message, true);
            }
        }

        // ---- Recording ----

        public void ToggleRecording()
        {
            if (state == State.Idle) StartRecording();
            else if (state == State.Recording) StopRecording();
        }

        private void StartRecording()
        {
            try
            {
                Transform[] exclude = canvasObject != null ? new[] { canvasObject.transform } : null;
                recorder.Begin(config.camera, config.billboards?.Invoke(), exclude, hudLayer.Items);
            }
            catch (Exception ex)
            {
                Debug.LogError("Recorder: couldn't start: " + ex);
                SetStatus("Recording couldn't start: " + ex.Message, true);
                return;
            }
            // The video has the window's shape as it is now, for the whole
            // recording: resizing the window later doesn't change it.
            recordSize = FrameCapture.SizeFor(Screen.width, Screen.height);
            logoChanges.Clear();
            logoChanges.Add(new KeyValuePair<float, bool>(0f, capture.ShowLogo));
            state = State.Recording;
            LockControls();
            SetRecordLabel();
            showButton.gameObject.SetActive(false);
        }

        private void StopRecording()
        {
            if (state != State.Recording) return;
            recorder.End();
            StartCoroutine(Render());
        }

        private IEnumerator Render()
        {
            state = State.Preparing;
            SetRecordLabel();
            SetStatus("Finishing…", false);

            // Let anything still settling (an event being cleared) finish
            // first, so it isn't left half-done while the scene is frozen.
            float waited = 0f;
            while (config.sceneBusy != null && config.sceneBusy() && waited < 5f)
            {
                waited += Time.unscaledDeltaTime;
                yield return null;
            }

            state = State.Rendering;
            cancelRequested = false;
            overlay.SetActive(true);
            overlayText.text = "Rendering video… 0%";
            if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);

            float previousTimeScale = Time.timeScale;
            var frozen = new List<Behaviour>();
            foreach (Behaviour b in config.freezeWhileRendering)
                if (b != null && b.enabled) { b.enabled = false; frozen.Add(b); }
            Time.timeScale = 0f;
            RecordingHooks.Rendering = true;
            hudLayer.Attach();

            IFrameSink sink = null;
            string note = null;
            string error = null;
            int total = Mathf.Max(1, Mathf.FloorToInt(recorder.Duration * Fps) + 1);
            bool replaying = false;
            bool liveLogo = capture.ShowLogo;

            try
            {
                try
                {
                    recorder.SmoothCamera(smooth ? sigma : 0f);
                    capture.SetSize(recordSize);
                    sink = FrameSinks.OpenVideo(RecorderPaths.NewBase(RecorderPaths.Videos(), ".mp4"),
                                                capture.Width, capture.Height, Fps, out note);
                    recorder.BeginReplay();
                    replaying = true;
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    Debug.LogError("Recorder: couldn't start rendering: " + ex);
                }

                for (int k = 0; error == null && k < total && !cancelRequested; k++)
                {
                    try
                    {
                        float t = k / (float)Fps;
                        recorder.ReplayTo(t);
                        capture.ShowLogo = LogoAt(t);
                        FaceBillboards();
                        sink.Write(capture.Render(config.camera));
                    }
                    catch (Exception ex)
                    {
                        error = ex.Message;
                        Debug.LogError("Recorder: rendering failed at frame " + k + ": " + ex);
                        break;
                    }
                    overlayText.text = "Rendering video… " + Mathf.FloorToInt(100f * (k + 1) / total) + "%";
                    yield return null;
                }
            }
            finally
            {
                if (replaying) recorder.EndReplay();
                capture.ShowLogo = liveLogo;
                hudLayer.Detach();
                RecordingHooks.Rendering = false;
                Time.timeScale = previousTimeScale;
                foreach (Behaviour b in frozen) if (b != null) b.enabled = true;
                overlay.SetActive(false);
            }

            if (sink != null)
            {
                if (error != null || cancelRequested)
                {
                    sink.Abort();
                }
                else
                {
                    try { sink.Finish(); }
                    catch (Exception ex)
                    {
                        error = ex.Message;
                        Debug.LogError("Recorder: couldn't finish the video: " + ex);
                        sink.Abort();
                    }
                }
            }

            recorder.Discard();
            UnlockControls();
            state = State.Idle;
            SetRecordLabel();

            if (cancelRequested)
                SetStatus("Rendering cancelled; nothing was saved.", false);
            else if (error != null)
                SetStatus("The video couldn't be saved: " + error, true);
            else
                Saved(sink.OutputPath, note != null ? note + " " : "Video saved: ");
        }

        private void FaceBillboards()
        {
            IList<GameObject> pivots = config.billboards?.Invoke();
            if (pivots == null) return;
            Quaternion rotation = config.camera.transform.rotation;
            foreach (GameObject p in pivots)
                if (p != null) p.transform.rotation = rotation;
        }

        private void LockControls()
        {
            lockedControls.Clear();
            foreach (Selectable s in config.lockWhileRecording)
                if (s != null) { lockedControls[s] = s.interactable; s.interactable = false; }
        }

        private void UnlockControls()
        {
            foreach (var kv in lockedControls) if (kv.Key != null) kv.Key.interactable = kv.Value;
            lockedControls.Clear();
        }

        // ---- Messages ----

        private void Saved(string path, string prefix)
        {
            lastSavedPath = path;
            SetStatus(prefix + Path.GetFileName(path), false);
            showButton.gameObject.SetActive(true);
        }

        private void ShowHint()
        {
            SetStatus("C: record / stop     P: screenshot", false);
        }

        private void SetStatus(string text, bool isError, bool recording = false)
        {
            if (statusText == null) return;
            statusText.text = text;
            statusText.color = isError ? new Color(1f, 0.55f, 0.5f) : recording ? new Color(1f, 0.35f, 0.3f) : Color.white;
            if (isError || recording) showButton.gameObject.SetActive(false);
        }

        private void SetRecordLabel()
        {
            recordLabel.text = state == State.Recording ? "■ Stop" : "● Record";
            bool idle = state == State.Idle;
            recordButton.interactable = idle || state == State.Recording;
            screenshotButton.interactable = idle;
            closeButton.interactable = idle;
        }

        private static string FormatDuration(float seconds)
        {
            int s = Mathf.FloorToInt(seconds);
            return (s / 60) + ":" + (s % 60).ToString("00");
        }

        private void RevealLastSaved()
        {
            if (string.IsNullOrEmpty(lastSavedPath)) return;
            try
            {
#if UNITY_EDITOR_WIN || (!UNITY_EDITOR && UNITY_STANDALONE_WIN)
                System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + lastSavedPath + "\"");
#elif UNITY_EDITOR_OSX || (!UNITY_EDITOR && UNITY_STANDALONE_OSX)
                System.Diagnostics.Process.Start("open", "-R \"" + lastSavedPath + "\"");
#else
                string folder = Directory.Exists(lastSavedPath) ? lastSavedPath : Path.GetDirectoryName(lastSavedPath);
                Application.OpenURL("file://" + folder);
#endif
            }
            catch (Exception ex)
            {
                Debug.LogWarning("Recorder: couldn't open the folder: " + ex.Message);
            }
        }

        // ---- UI ----

        private void BuildUI()
        {
            canvasObject = new GameObject("Recorder UI", typeof(RectTransform));
            Canvas canvas = canvasObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 1000;
            CanvasScaler scaler = canvasObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(800, 600);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Shrink;
            canvasObject.AddComponent<GraphicRaycaster>();

            // Top centre, but below the HUD's three information lines (the
            // HUD canvas uses this same 800x600 scaling, its lines filling the
            // top 75 units across the screen) and clear of the colour bar on
            // the left, so the panel never covers HUD text.
            panel = MakeRect("Recorder Panel", canvasObject.transform, new Vector2(0.5f, 1f), new Vector2(0, -80), new Vector2(300, 90));
            panel.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.65f);

            // Three columns, 8 apart: x from -143 to -43, -35 to 65, 73 to 143.
            recordButton = MakeButton(panel.transform, "● Record", new Vector2(-93, 26), new Vector2(100, 26), ToggleRecording);
            recordLabel = recordButton.GetComponentInChildren<Text>();
            screenshotButton = MakeButton(panel.transform, "Screenshot", new Vector2(15, 26), new Vector2(100, 26),
                                          () => screenshotRequested = true);
            closeButton = MakeButton(panel.transform, "Close", new Vector2(108, 26), new Vector2(70, 26),
                                     () => panel.SetActive(false));

            BuildSmoothingRow(-29f);

            GameObject status = MakeRect("Status", panel.transform, new Vector2(0.5f, 0.5f), new Vector2(-39, -1), new Vector2(208, 22));
            statusText = status.AddComponent<Text>();
            statusText.font = recordLabel.font;
            statusText.fontSize = 11;
            statusText.alignment = TextAnchor.MiddleLeft;
            statusText.horizontalOverflow = HorizontalWrapMode.Wrap;
            statusText.verticalOverflow = VerticalWrapMode.Truncate;
            statusText.resizeTextForBestFit = true;
            statusText.resizeTextMinSize = 8;
            statusText.resizeTextMaxSize = 11;
            statusText.raycastTarget = false;

            showButton = MakeButton(panel.transform, "Show", new Vector2(108, -1), new Vector2(70, 20), RevealLastSaved);
            showButton.gameObject.SetActive(false);

            // One caption size along the top (for every text each button can
            // show), the smoothing button's own no larger, each fitting.
            int top = FittingSize(14,
                (recordLabel, new[] { "● Record", "■ Stop" }),
                (screenshotButton.GetComponentInChildren<Text>(), new[] { "Screenshot" }),
                (closeButton.GetComponentInChildren<Text>(), new[] { "Close" }),
                (showButton.GetComponentInChildren<Text>(), new[] { "Show" }));
            FittingSize(top, (smoothLabel, new[] { "Smooth camera: On", "Smooth camera: Off" }));
            ShowSmoothing();

            overlay = MakeRect("Rendering", canvasObject.transform, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            RectTransform ort = overlay.GetComponent<RectTransform>();
            ort.anchorMin = Vector2.zero;
            ort.anchorMax = Vector2.one;
            ort.sizeDelta = Vector2.zero;
            overlay.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.35f);   // also blocks clicks on the menus

            GameObject box = MakeRect("Box", overlay.transform, new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(260, 90));
            box.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.75f);
            GameObject label = MakeRect("Progress", box.transform, new Vector2(0.5f, 0.5f), new Vector2(0, 18), new Vector2(240, 30));
            overlayText = label.AddComponent<Text>();
            overlayText.font = recordLabel.font;
            overlayText.fontSize = 16;
            overlayText.alignment = TextAnchor.MiddleCenter;
            overlayText.color = Color.white;
            overlayText.raycastTarget = false;
            cancelButton = MakeButton(box.transform, "Cancel", new Vector2(0, -20), new Vector2(100, 26), () => cancelRequested = true);
        }

        // The "Smooth camera: On/Off" button and the smoothness slider (sigma,
        // in seconds), along the panel's bottom.
        private void BuildSmoothingRow(float y)
        {
            // Under the top row's columns: button, slider, value.
            smoothButton = MakeButton(panel.transform, "", new Vector2(-93, y), new Vector2(100, 22), () =>
            {
                smooth = !smooth;
                ShowSmoothing();
            });
            smoothLabel = smoothButton.GetComponentInChildren<Text>();

            GameObject go = DefaultControls.CreateSlider(new DefaultControls.Resources());
            go.name = "Smoothness";
            go.transform.SetParent(panel.transform, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = new Vector2(15, y);
            rt.sizeDelta = new Vector2(92, 12);
            foreach (Image image in go.GetComponentsInChildren<Image>(true))
                image.color = image.name == "Background" ? new Color(1f, 1f, 1f, 0.25f)
                            : image.name == "Fill" ? new Color(0.55f, 0.75f, 1f, 0.9f)
                            : Color.white;
            Transform handle = go.transform.Find("Handle Slide Area/Handle");
            if (handle != null) ((RectTransform)handle).sizeDelta = new Vector2(10, 0);
            sigmaSlider = go.GetComponent<Slider>();
            sigmaSlider.minValue = MinSigma;
            sigmaSlider.maxValue = MaxSigma;
            sigmaSlider.SetValueWithoutNotify(sigma);
            sigmaSlider.onValueChanged.AddListener(v =>
            {
                sigma = Mathf.Round(v * 100f) / 100f;
                ShowSmoothing();
            });

            GameObject label = MakeRect("Smoothness Value", panel.transform, new Vector2(0.5f, 0.5f), new Vector2(108, y), new Vector2(70, 20));
            sigmaText = label.AddComponent<Text>();
            sigmaText.font = smoothLabel != null ? smoothLabel.font : null;
            sigmaText.fontSize = 11;
            sigmaText.alignment = TextAnchor.MiddleCenter;
            sigmaText.color = Color.white;
            sigmaText.raycastTarget = false;
            ShowSmoothing();
        }

        private void ShowSmoothing()
        {
            if (smoothLabel != null) smoothLabel.text = smooth ? "Smooth camera: On" : "Smooth camera: Off";
            if (sigmaSlider != null) sigmaSlider.interactable = smooth;
            if (sigmaText != null)
            {
                sigmaText.text = sigma.ToString("0.00") + " s";
                sigmaText.color = smooth ? Color.white : new Color(1f, 1f, 1f, 0.45f);
            }
        }

        private static GameObject MakeRect(string name, Transform parent, Vector2 anchor, Vector2 position, Vector2 size)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = rt.anchorMax = anchor;
            rt.pivot = new Vector2(0.5f, anchor.y);
            rt.anchoredPosition = position;
            rt.sizeDelta = size;
            if (anchor.y == 0.5f) rt.pivot = new Vector2(0.5f, 0.5f);
            return go;
        }

        private Button MakeButton(Transform parent, string label, Vector2 position, Vector2 size, Action onClick)
        {
            GameObject go = Instantiate(config.buttonTemplate.gameObject, parent, false);
            go.name = label;
            go.SetActive(true);
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = position;
            rt.sizeDelta = size;
            Button button = go.GetComponent<Button>();
            button.onClick = new Button.ButtonClickedEvent();
            button.onClick.AddListener(() => onClick());
            button.interactable = true;
            Text text = go.GetComponentInChildren<Text>(true);
            if (text != null)
            {
                // A fixed size, set by FittingSize where it matters (best fit
                // can't shrink text that overflows sideways).
                text.text = label;
                text.resizeTextForBestFit = false;
                text.horizontalOverflow = HorizontalWrapMode.Overflow;
                text.fontSize = 14;
            }
            return button;
        }

        // The largest font size up to `max` at which every text each caption
        // can show fits its button with a little room; sets it on all of
        // them and returns it.
        private static int FittingSize(int max, params (Text text, string[] variants)[] captions)
        {
            int size = max;
            for (; size > 6; size--)
            {
                bool fits = true;
                foreach (var c in captions)
                {
                    if (c.text == null) continue;
                    c.text.fontSize = size;
                    float room = c.text.rectTransform.rect.width - 8f;
                    string current = c.text.text;
                    foreach (string v in c.variants)
                    {
                        c.text.text = v;
                        if (c.text.preferredWidth > room) fits = false;
                    }
                    c.text.text = current;
                    if (!fits) break;
                }
                if (fits) break;
            }
            foreach (var c in captions) if (c.text != null) c.text.fontSize = size;
            return size;
        }
    }
}
