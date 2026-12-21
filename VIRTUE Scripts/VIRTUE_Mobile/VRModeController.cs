using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using VirtueCore.Shared;

// VR mode (split-screen stereo for a cardboard-style viewer) and gyro mode
// (the same phone-motion camera and volume-key movement, in a single normal
// view). Both show the overlay with the X (exit) and R (recenter) buttons;
// VR mode also has C, which toggles eye-separation calibration.
public class VRModeController : MonoBehaviour
{
    public PlayerController playerController;
    public Camera mainCamera;
    public Camera vrCamera;
    // Renders nothing (empty culling mask) and just clears the full screen
    // to black every frame, at a lower depth than mainCamera/vrCamera. Each
    // eye camera only clears within its own square viewport, so without
    // this the space outside both squares (the gaps at the edges and
    // between them) would never get cleared and would show stale pixels
    // from whatever was last rendered there instead of solid black.
    public Camera backgroundCamera;
    public GameObject navigationContainer;
    public GameObject vrOverlay;
    public PauseMenu pauseMenu;
    public GameObject[] logos;
    public RectTransform calibrationDotLeft;
    public RectTransform calibrationDotRight;

    // Horizontal shift (normalized screen-width units) applied symmetrically
    // to each eye's square viewport, moving them closer together or farther
    // apart from their default position (centered in their half of the
    // screen). This is purely a 2D screen-space adjustment for aligning the
    // two rendered squares with the user's actual eye spacing when viewed
    // through a cardboard-style viewer -- it's unrelated to the 3D stereo
    // separation below, and never touches camera position or rotation.
    // Positive values move the squares apart.
    public float eyeSeparation = -0.08f;

    // How far apart the two eye cameras sit in 3D world space, as a ratio
    // of the camera-to-model viewing distance at the moment VR mode is
    // entered, so each eye renders a genuinely different viewpoint (real
    // stereo parallax) instead of both eyes seeing the identical image.
    // Expressed as a ratio of view distance rather than a fixed world-unit
    // separation because zoom (PlayerController) is disabled while in VR
    // mode, so the view distance at entry could be anywhere the user last
    // left it in normal mode -- scaling by that distance keeps the stereo
    // effect at a roughly consistent strength instead of being subtle at
    // one zoom level and extreme at another. Unverified: the right value
    // depends on how this scene's world units relate to a comfortable
    // stereo effect, which needs eyes-on tuning on-device.
    public float stereoEyeSeparationRatio = 0.03f;

    // Vertical field of view (degrees) used for both eye cameras while in
    // VR mode, wider than the normal (non-VR) FOV to better fill a
    // cardboard-style viewer's field of vision. mainCamera's normal-mode
    // FOV is captured on entry and restored on exit. Only used without the
    // lens correction (VRLensWarp), which sets the eye cameras' FOV from the
    // lens and the screen's physical size instead.
    public float vrFieldOfView = 90f;

    // Hold-to-move along the gaze direction while in VR mode: volume-up
    // moves forward, volume-down moves back. Speeds and limits are ratios of
    // the camera-to-model viewing distance at the moment VR mode is entered
    // (the same reference stereoEyeSeparationRatio uses), so movement feels
    // the same regardless of model scale or the zoom level the user left
    // normal mode at. Unverified: these are starting points that need
    // on-device tuning for comfort.
    //
    // Top speed, in view-distances per second.
    public float moveSpeedRatio = 0.25f;
    // Time (seconds) to ease from stopped to top speed and back. A short ramp
    // instead of an instant start/stop reduces motion sickness.
    public float moveEaseSeconds = 0.3f;
    // Furthest the head may get from the world origin (where the model is
    // centered), in view-distances, so the user can't fly off into empty
    // space and lose the model entirely.
    public float maxDistanceRatio = 3f;

    // How long the calibration dots stay visible after eyeSeparation was
    // last changed, so they read as "while adjusting" without needing
    // separate start/end event wiring.
    private const float calibrationDotsHoldSeconds = 1f;

    // How much eyeSeparation changes per volume button press in calibration
    // mode. Android-only. UnityEngine.Input has no way to read hardware
    // volume keys, so this is driven by a native plugin
    // (Assets/Plugins/Android/VRVolumeActivity.java) that intercepts them at
    // the Activity level while VR mode is active and forwards them via the
    // OnVolume*Pressed/Released handlers below.
    private const float eyeSeparationStep = 0.01f;

    // Bounds for eyeSeparation. These previously came from the on-screen
    // slider's min/max, which was removed -- kept as the same values here.
    private const float eyeSeparationMin = -0.2f;
    private const float eyeSeparationMax = 0.05f;

    // Lens correction (VRLensWarp): the barrel warp that a viewer's lenses
    // straighten out. lensStrength scales the default lens's distortion
    // (0 = none, 1 = default); tuned with the volume keys in the C button's
    // second calibration step.
    public float lensStrength = 1f;
    private const float lensStrengthStep = 0.1f;
    private const float lensStrengthMax = 2f;
    private VRLensWarp lensWarp;

    // What the volume keys adjust while calibrating (C cycles off -> eye
    // distance -> lens warp -> off).
    private enum Calibration { EyeDistance, Lens }
    private Calibration calibrationTarget = Calibration.EyeDistance;

    // Saved between launches.
    private const string EyeSeparationKey = "vr.eyeSeparation";
    private const string LensStrengthKey = "vr.lensStrength";
    private const string ViewerKey = "vr.viewer";   // the scanned viewer's settings (base64)

    // The scan-viewer button (Cardboard icon, above C): reads the QR code on
    // a Cardboard viewer and sets the lens warp and eye distance from it.
    // See ViewerScanner.java and CardboardViewerProfile.cs.
    private Button scanButton;
    private const string ScanIconResource = "UI/CardboardViewerIcon";
    // Scan results arrive on an Android thread; handled in Update.
    private readonly System.Collections.Generic.Queue<string[]> scanResults = new System.Collections.Generic.Queue<string[]>();
    private bool scanning = false;
    // A short message in the hint line (scan results), then back to the usual hint.
    private float hintMessageTimer = 0f;
    private const float HintMessageSeconds = 5f;

    private bool vrModeActive = false;
    // Gyro mode: vrModeActive with a single full-screen view (no stereo, no
    // calibration, normal field of view), starting from the current view.
    private bool monoMode = false;
    private Quaternion monoLookRotation;
    private bool orthographicBeforeVR;
    private Button calibrateButton;              // eye distance
    private Button lensButton;                   // lens warp (shown while the lens correction is on)
    private Button resetViewButton;
    private Button exitButton;
    private Button backButton;                   // VR: back to explore (in X's place)
    private Text volumeHintText;
    private GyroDpad dpad;                       // gyro mode's on-screen d-pad (built in Start)
    private GyroDpad strafePad;                  // gyro mode's left d-pad: up/down/left/right moves
    private Button gyroToggleButton;             // G button (gyro and VR modes): phone motion on/off
    private Vector2 resetButtonPosition;         // R's place; the others are positioned from it
    // Explore mode's switches (VR and arrows; G above): split-screen stereo,
    // and the on-screen d-pads, each on or off while in the mode.
    private Button stereoToggleButton;
    private Button arrowsToggleButton;
    private bool arrowsOn = false;
    private float entryDistance;                 // the camera's distance at entry (stereo eye separation)
    private bool gyroFollow = true;
    private Quaternion frozenGyroRotation = Quaternion.identity;
    private Vector2 strafeVelocity = Vector2.zero;
    private float dpadYaw = 0f;                  // degrees the d-pad has turned the view
    [SerializeField] private float dpadTurnDegreesPerSecond = 60f;

    public bool IsActive => vrModeActive;
    public bool IsGyroMode => vrModeActive && monoMode;

    private Quaternion gyroCalibration = Quaternion.identity;
    private bool hudWasActiveBeforeVR = true;
    private float calibrationDotsTimer = 0f;

    // The shared "head" position both eye cameras are offset from, and
    // mainCamera's local position before VR mode overwrote it with a
    // world-space eye position -- restored on exit so PlayerController's
    // normal orbit-camera behavior isn't left permanently offset.
    private Vector3 vrHeadPosition;
    private Vector3 entryHeadPosition;   // where the head started (the default position); R returns here
    private Quaternion mainCameraLocalRotationBeforeVR;
    private Vector3 mainCameraLocalPositionBeforeVR;
    private float mainCameraFovBeforeVR;
    private float stereoEyeSeparation;

    // Volume-key state. In movement mode, holding a key moves; in
    // calibration mode, each press adjusts eyeSeparation. Pressing both keys
    // together toggles between the two modes (a "chord"), which works with
    // the phone inside a headset where the on-screen toggle can't be reached.
    private bool volumeUpHeld = false;
    private bool volumeDownHeld = false;
    // Set when both keys were down together during the current press; keeps
    // the chord's individual key presses/releases from also moving or
    // adjusting, until both keys are released again.
    private bool volumeChordActive = false;
    private bool calibrationModeActive = false;

    private float viewDistanceAtEntry;
    private float moveVelocity = 0f;

    void Start()
    {
        lensWarp = gameObject.AddComponent<VRLensWarp>();

        // The eye distance and lens strength are remembered between launches.
        eyeSeparation = Mathf.Clamp(SavedSettings.GetFloat(EyeSeparationKey, eyeSeparation), eyeSeparationMin, eyeSeparationMax);
        lensStrength = Mathf.Clamp(SavedSettings.GetFloat(LensStrengthKey, lensStrength), 0f, lensStrengthMax);
        if (SavedSettings.TryGetString(ViewerKey, out string savedViewer)
            && CardboardViewerProfile.TryFromSaved(savedViewer, out CardboardViewerProfile viewer))
            lensWarp.ApplyViewer(viewer);
        SavedSettings.Register(this, () =>
        {
            SavedSettings.SetFloat(EyeSeparationKey, eyeSeparation);
            SavedSettings.SetFloat(LensStrengthKey, lensStrength);
        });

        // The C (calibrate) button: a copy of the R button, just above it.
        Transform reset = vrOverlay.transform.Find("VR Reset View Button");
        if (reset != null)
        {
            Button resetButton = reset.GetComponent<Button>();
            calibrateButton = Instantiate(resetButton, reset.parent);
            calibrateButton.name = "VR Calibrate Button";
            calibrateButton.onClick = new Button.ButtonClickedEvent();
            calibrateButton.onClick.AddListener(ToggleCalibrationMode);
            var rect = (RectTransform)calibrateButton.transform;
            var resetRect = (RectTransform)reset;
            rect.anchoredPosition = resetRect.anchoredPosition + new Vector2(0f, 30f);
            Text label = calibrateButton.GetComponentInChildren<Text>(true);
            if (label != null) label.text = "C";

            lensButton = Instantiate(resetButton, reset.parent);
            lensButton.name = "VR Lens Button";
            lensButton.onClick = new Button.ButtonClickedEvent();
            lensButton.onClick.AddListener(ToggleLensCalibration);
            lensButton.gameObject.SetActive(false);

            scanButton = BuildScanButton(resetButton, resetRect.anchoredPosition + new Vector2(0f, 90f));
        }
        else
        {
            Debug.LogWarning("[VRMode] VR Reset View Button not found; no calibrate button added.");
        }
        CreditScanIcon();

        if (reset != null)
        {
            Button resetButton = reset.GetComponent<Button>();
            dpad = GyroDpad.Build(resetButton, reset.parent, false);
            dpad.root.SetActive(false);
            strafePad = GyroDpad.Build(resetButton, reset.parent, true);
            strafePad.root.SetActive(false);

            // G toggles following the phone's motion, in the X/R/C column (placed in
            // EnterMode). Gyro mode: in C's place above R (C is VR-only). VR mode: above
            // C, below the scan-viewer button at the top.
            gyroToggleButton = Instantiate(resetButton, reset.parent);
            gyroToggleButton.name = "Gyro Toggle Button";
            gyroToggleButton.onClick = new Button.ButtonClickedEvent();
            gyroToggleButton.onClick.AddListener(ToggleGyroFollow);
            resetButtonPosition = ((RectTransform)reset).anchoredPosition;
            resetViewButton = resetButton;
            Text g = gyroToggleButton.GetComponentInChildren<Text>(true);
            if (g != null) g.text = "G";
            gyroToggleButton.gameObject.SetActive(false);

            stereoToggleButton = MakeOverlayToggle(resetButton, reset.parent, "VR Toggle Button", "VR", ToggleStereo);
            arrowsToggleButton = MakeOverlayToggle(resetButton, reset.parent, "Arrows Toggle Button", "\u2194", ToggleArrows);
            backButton = MakeOverlayToggle(resetButton, reset.parent, "VR Back Button", "", () => SetStereo(false));
            backButton.gameObject.SetActive(false);

            // Symbols for reset (a circular arrow), gyro (a toy gyroscope), the
            // arrows switch (a d-pad), calibrate (two dots, an arrow between)
            // and exit (an X), and an outline
            // on every overlay button (d-pads' too), so they read as buttons
            // against a black sky.
            OverlayIcons.Apply(resetButton, OverlayIcons.Refresh);
            OverlayIcons.Apply(gyroToggleButton, OverlayIcons.Gyro);
            OverlayIcons.Apply(arrowsToggleButton, OverlayIcons.DPad);
            OverlayIcons.Apply(calibrateButton, OverlayIcons.Calibrate);
            OverlayIcons.Apply(lensButton, OverlayIcons.Lens);
            OverlayIcons.Apply(backButton, OverlayIcons.Back);
            Transform exit = reset.parent.Find("VR Exit Button");
            exitButton = exit != null ? exit.GetComponent<Button>() : null;
            OverlayIcons.Apply(exitButton, OverlayIcons.Close);
            foreach (Button b in reset.parent.GetComponentsInChildren<Button>(true))
                OverlayIcons.Outline(b);
        }

        Transform hint = vrOverlay.transform.Find("VR Volume Hint Text");
        if (hint != null)
        {
            volumeHintText = hint.GetComponent<Text>();
            // Small, centred along the bottom edge: clear of the X/R/C buttons on
            // the right and of a camera notch on either side.
            var hintRect = (RectTransform)hint;
            hintRect.localRotation = Quaternion.identity;   // the scene had it vertical
            hintRect.anchorMin = hintRect.anchorMax = new Vector2(0.5f, 0f);
            hintRect.pivot = new Vector2(0.5f, 0f);
            hintRect.sizeDelta = new Vector2(120f, 8f);
            hintRect.anchoredPosition = new Vector2(0f, 2f);
            if (volumeHintText != null)
            {
                volumeHintText.fontSize = 5;
                volumeHintText.alignment = TextAnchor.LowerCenter;
                volumeHintText.horizontalOverflow = HorizontalWrapMode.Overflow;
                volumeHintText.verticalOverflow = VerticalWrapMode.Overflow;
            }
        }
    }

    void Update()
    {
        while (true)
        {
            string[] r;
            lock (scanResults)
            {
                if (scanResults.Count == 0) break;
                r = scanResults.Dequeue();
            }
            OnScanResult(r[0], r[1]);
        }

        if (!vrModeActive) return;

        if (hintMessageTimer > 0f)
        {
            hintMessageTimer -= Time.deltaTime;
            if (hintMessageTimer <= 0f) UpdateVolumeHint();
        }

        // The right d-pad's left/right turn the view about the vertical.
        if (arrowsOn && dpad != null)
        {
            float turn = (dpad.right.held ? 1f : 0f) - (dpad.left.held ? 1f : 0f);
            dpadYaw += turn * dpadTurnDegreesPerSecond * Time.deltaTime;
        }

        if (!gyroFollow)
        {
            // G toggled off: the view holds still; only the d-pads (gyro mode) turn it.
            mainCamera.transform.rotation = Quaternion.AngleAxis(dpadYaw, Vector3.up) * frozenGyroRotation;
        }
        else if (SystemInfo.supportsGyroscope && Input.gyro.enabled && !IsZeroQuaternion(Input.gyro.attitude))
        {
            Quaternion current = ConvertGyroRotation(Input.gyro.attitude);
            mainCamera.transform.rotation = Quaternion.AngleAxis(dpadYaw, Vector3.up) * gyroCalibration * current;
        }

        UpdateMovement();

        // Offset each eye camera symmetrically from the shared head
        // position along its own local right axis, so mainCamera (left
        // eye, rendered into the left screen square) and vrCamera (right
        // eye, right square) see genuinely different viewpoints instead of
        // an identical image -- real stereo parallax rather than a flat
        // stereogram.
        Vector3 right = mainCamera.transform.rotation * Vector3.right;
        Vector3 eyeOffset = right * (stereoEyeSeparation * 0.5f);
        mainCamera.transform.position = vrHeadPosition - eyeOffset;
        vrCamera.transform.position = vrHeadPosition + eyeOffset;
        vrCamera.transform.rotation = mainCamera.transform.rotation;

        // While calibration mode is on, the dots stay up the whole time
        // instead of on SetEyeSeparation's short hold timer.
        if (!calibrationModeActive && calibrationDotsTimer > 0f)
        {
            calibrationDotsTimer -= Time.deltaTime;
            if (calibrationDotsTimer <= 0f)
            {
                calibrationDotLeft.gameObject.SetActive(false);
                calibrationDotRight.gameObject.SetActive(false);
            }
        }
    }

    // Applies a new eyeSeparation value. (The red calibration dots are no
    // longer shown: the hint line gives the eye distance in mm instead.)
    public void SetEyeSeparation(float value)
    {
        eyeSeparation = value;
        UpdateStereoLayout();
    }

    // Called by the native Android plugin (VRVolumeActivity.java, under
    // Assets/Plugins/Android) via UnitySendMessage when a hardware volume
    // button goes down or up (auto-repeat while held is filtered out on the
    // Java side). The string parameter is required by UnitySendMessage's
    // calling convention even though it's unused here.
    //
    // Movement mode (default): hold up = forward, hold down = back, along
    // the gaze direction (applied each frame in UpdateMovement).
    // Calibration mode: each up/down press nudges eyeSeparation, applied on
    // release so a two-key chord never also counts as an adjustment.
    // Both keys together: toggle between the two modes.
    public void OnVolumeUpPressed(string message)
    {
        if (!vrModeActive) return;
        volumeUpHeld = true;
        if (volumeDownHeld) OnVolumeChord();
    }

    public void OnVolumeDownPressed(string message)
    {
        if (!vrModeActive) return;
        volumeDownHeld = true;
        if (volumeUpHeld) OnVolumeChord();
    }

    public void OnVolumeUpReleased(string message)
    {
        if (!volumeUpHeld) return;
        volumeUpHeld = false;
        if (vrModeActive && calibrationModeActive && !volumeChordActive)
            AdjustCalibration(+1);
        EndChordIfReleased();
    }

    public void OnVolumeDownReleased(string message)
    {
        if (!volumeDownHeld) return;
        volumeDownHeld = false;
        if (vrModeActive && calibrationModeActive && !volumeChordActive)
            AdjustCalibration(-1);
        EndChordIfReleased();
    }

    // Both keys down together: neither moves nor adjusts until both are
    // released. (Calibration is toggled with the on-screen C button.)
    private void OnVolumeChord()
    {
        volumeChordActive = true;
    }

    private void EndChordIfReleased()
    {
        if (!volumeUpHeld && !volumeDownHeld) volumeChordActive = false;
    }

    private void ReleaseVolumeKeys()
    {
        volumeUpHeld = false;
        volumeDownHeld = false;
        volumeChordActive = false;
    }

    // If the app loses focus mid-press (notification shade, app switch),
    // the matching key-up may never arrive -- don't keep moving forever.
    void OnApplicationFocus(bool hasFocus)
    {
        if (!hasFocus) ReleaseVolumeKeys();
    }

    void OnDestroy()
    {
        SetAndroidVolumeInterception(false);
    }

    // The eye distance button (two dots) and the lens warp button (a bulging
    // grid; only while the lens correction is on) each switch the volume keys
    // between moving and adjusting their setting. Tapping the other button
    // switches straight to it; calibration stays on until its button is tapped
    // again (or VR mode is left).
    public void ToggleCalibrationMode() => ToggleCalibration(Calibration.EyeDistance);
    public void ToggleLensCalibration() => ToggleCalibration(Calibration.Lens);

    private void ToggleCalibration(Calibration target)
    {
        if (!vrModeActive || monoMode) return;
        if (target == Calibration.Lens && (lensWarp == null || !lensWarp.Active)) return;
        if (calibrationModeActive && calibrationTarget == target)
        {
            SetCalibrationMode(false);
            return;
        }
        calibrationTarget = target;
        SetCalibrationMode(true);
    }

    private void AdjustCalibration(int direction)
    {
        if (calibrationTarget == Calibration.Lens)
        {
            lensStrength = Mathf.Clamp(Mathf.Round((lensStrength + direction * lensStrengthStep) * 10f) / 10f, 0f, lensStrengthMax);
            UpdateStereoLayout();
            UpdateVolumeHint();
        }
        else
        {
            AdjustEyeSeparation(direction * eyeSeparationStep);
        }
    }

    private void UpdateVolumeHint()
    {
        if (volumeHintText == null) return;
        hintMessageTimer = 0f;
        if (!calibrationModeActive)
            volumeHintText.text = "Volume: move";
        else if (calibrationTarget == Calibration.Lens)
            volumeHintText.text = "Volume: lens warp " + lensStrength.ToString("0.0") + "  (tap again: done)";
        else
            volumeHintText.text = "Volume: eye distance " + EyeDistanceLabel() + "  (tap again: done)";
    }

    // The eye distance as the spacing between the two eye images' centres on
    // the screen, in mm (the inverse of ApplyViewer's lens-spacing formula);
    // the raw setting if the screen size is unknown.
    private string EyeDistanceLabel()
    {
        float screenWidthMeters = Screen.width / VRLensWarp.ScreenDpi.x * 0.0254f;
        if (screenWidthMeters > 0.01f)
            return ((eyeSeparation + 0.25f) * 2f * screenWidthMeters * 1000f).ToString("0") + " mm";
        return eyeSeparation.ToString("0.00");
    }

    // A short message in the hint line, for a few seconds.
    private void ShowHintMessage(string message)
    {
        if (volumeHintText == null) return;
        volumeHintText.text = message;
        hintMessageTimer = HintMessageSeconds;
    }

    // The scan button: a copy of the R button showing a Cardboard viewer
    // icon (Font Awesome Free's "vr-cardboard", CC BY 4.0; credited in the
    // app's credits) instead of a letter.
    private Button BuildScanButton(Button template, Vector2 position)
    {
        Button button = Instantiate(template, template.transform.parent);
        button.name = "VR Scan Viewer Button";
        button.onClick = new Button.ButtonClickedEvent();
        button.onClick.AddListener(ScanViewer);
        ((RectTransform)button.transform).anchoredPosition = position;

        Text label = button.GetComponentInChildren<Text>(true);
        Sprite icon = Resources.Load<Sprite>(ScanIconResource);
        if (icon == null)
        {
            Debug.LogWarning("[VRMode] Scan icon " + ScanIconResource + " not found; using text.");
            if (label != null) label.text = "QR";
            return button;
        }
        if (label != null) label.gameObject.SetActive(false);

        var iconObject = new GameObject("Icon", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        iconObject.layer = button.gameObject.layer;
        var iconRect = (RectTransform)iconObject.transform;
        iconRect.SetParent(button.transform, false);
        iconRect.anchorMin = Vector2.zero;
        iconRect.anchorMax = Vector2.one;
        iconRect.offsetMin = new Vector2(2.5f, 2.5f);
        iconRect.offsetMax = new Vector2(-2.5f, -2.5f);
        var image = iconObject.GetComponent<Image>();
        image.sprite = icon;
        image.preserveAspect = true;
        image.raycastTarget = false;
        return button;
    }

    // The scan icon's licence (CC BY 4.0) asks for credit: one line in the
    // credits panel, after TriLib's (added here, so the scene is untouched).
    private void CreditScanIcon()
    {
        const string after = "TriLib 2: Ricardo Reis";
        const string credit = "Viewer icon: Font Awesome Free (CC BY 4.0)";
        if (pauseMenu == null || pauseMenu.credits == null) return;
        foreach (Text t in pauseMenu.credits.GetComponentsInChildren<Text>(true))
        {
            int i = t.text.IndexOf(after, System.StringComparison.Ordinal);
            if (i < 0 || t.text.Contains(credit)) continue;
            int end = i + after.Length;
            while (end < t.text.Length && t.text[end] == ' ') end++;   // the scene has a trailing space
            t.text = t.text.Substring(0, i) + after + "\n" + credit + t.text.Substring(end);
            return;
        }
        Debug.LogWarning("[VRMode] Credits text not found; scan icon not credited.");
    }

    // Opens Google's code scanner for the viewer's QR code (Android only).
    public void ScanViewer()
    {
        if (!vrModeActive || monoMode || scanning) return;
#if UNITY_ANDROID && !UNITY_EDITOR
        try
        {
            scanning = true;
            ShowHintMessage("Point the camera at the QR code on your viewer");
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
            using (var scanner = new AndroidJavaClass("com.Quantanaut.VIRTUE.viewer.ViewerScanner"))
            {
                scanner.CallStatic("scan", activity, new ScanCallback(this));
            }
        }
        catch (System.Exception e)
        {
            scanning = false;
            Debug.LogWarning("[VRMode] Couldn't start the viewer scan: " + e.Message);
            ShowHintMessage("Couldn't open the code scanner");
        }
#else
        ShowHintMessage("Scanning a viewer needs the Android app");
#endif
    }

    private class ScanCallback : AndroidJavaProxy
    {
        private readonly VRModeController owner;
        public ScanCallback(VRModeController owner) : base("com.Quantanaut.VIRTUE.viewer.ViewerScanner$Callback")
        {
            this.owner = owner;
        }

        // Called on an Android thread: hand over to Update.
        public void onResult(string status, string value)
        {
            lock (owner.scanResults) owner.scanResults.Enqueue(new[] { status ?? "", value ?? "" });
        }
    }

    private void OnScanResult(string status, string value)
    {
        scanning = false;
        if (status == "cancelled")
        {
            ShowHintMessage("Scan cancelled");
            return;
        }
        if (status == "network")
        {
            ShowHintMessage("Couldn't follow the viewer code's link (no internet?)");
            return;
        }
        if (status != "ok")
        {
            Debug.LogWarning("[VRMode] Viewer scan failed: " + value);
            ShowHintMessage("Scan failed");
            return;
        }

        if (!CardboardViewerProfile.TryFromUrl(value, out CardboardViewerProfile viewer, out string error))
        {
            Debug.Log("[VRMode] Scanned code not used (" + error + "): " + value);
            ShowHintMessage(error);
            return;
        }
        ApplyViewer(viewer);
        ShowHintMessage("Viewer set: " + viewer.Name);
    }

    // Lens settings to the warp; the lens spacing to the eye distance; saved.
    private void ApplyViewer(CardboardViewerProfile viewer)
    {
        lensWarp.ApplyViewer(viewer);
        lensStrength = 1f;

        // Lens centres are inter_lens_distance apart, centred on the screen:
        // leftCenterX = 0.25 - eyeSeparation = 0.5 - (IPD / 2) / screen width.
        float screenWidthMeters = Screen.width / VRLensWarp.ScreenDpi.x * 0.0254f;
        if (screenWidthMeters > 0.01f)
            eyeSeparation = Mathf.Clamp(viewer.InterLens * 0.5f / screenWidthMeters - 0.25f, eyeSeparationMin, eyeSeparationMax);

        SavedSettings.SetString(ViewerKey, viewer.ToSaved());
        SavedSettings.CaptureAndSave();
        Debug.Log($"[VRMode] Viewer {viewer.Name}: lens {viewer.ScreenToLens:0.000} m, IPD {viewer.InterLens:0.000} m, " +
                  $"tray {viewer.TrayToLens:0.000} m ({viewer.VerticalAlignment}), k {string.Join(",", viewer.Distortion)}, " +
                  $"fov {string.Join(",", viewer.FieldOfView)}; eye separation {eyeSeparation:0.000}");
        if (vrModeActive && !monoMode)
        {
            UpdateStereoLayout();
            if (lensButton != null) lensButton.gameObject.SetActive(lensWarp != null && lensWarp.Active);
            LayoutOverlayButtons();
        }
    }

    // The G button (gyro and VR modes): stop or resume following the phone's motion.
    // On resume the view carries on from where it was held, not where the phone points.
    public void ToggleGyroFollow()
    {
        if (!vrModeActive) return;
        SetGyroFollow(!gyroFollow);
    }

    private void SetGyroFollow(bool follow)
    {
        if (follow == gyroFollow) return;
        if (!follow)
        {
            frozenGyroRotation = Quaternion.Inverse(Quaternion.AngleAxis(dpadYaw, Vector3.up)) * mainCamera.transform.rotation;
        }
        else if (SystemInfo.supportsGyroscope)
        {
            StartCoroutine(CalibrateGyro(frozenGyroRotation));
        }
        SetGyroFollowFlagOnly(follow);
    }

    // Sets the G state and its label without recalibrating (entry calibrates anyway).
    private void SetGyroFollowFlagOnly(bool follow)
    {
        gyroFollow = follow;
        if (gyroToggleButton != null)
        {
            Text g = gyroToggleButton.GetComponentInChildren<Text>(true);
            if (g != null) g.color = follow ? Color.white : new Color(1f, 1f, 1f, 0.35f);
            OverlayIcons.SetDim(gyroToggleButton, follow);
        }
    }

    private void SetCalibrationMode(bool active)
    {
        calibrationModeActive = active;
        calibrationDotsTimer = 0f;
        calibrationDotLeft.gameObject.SetActive(false);
        calibrationDotRight.gameObject.SetActive(false);
        // while one setting is being adjusted, the other's button is dimmed
        OverlayIcons.SetDim(calibrateButton, !(active && calibrationTarget == Calibration.Lens));
        OverlayIcons.SetDim(lensButton, !(active && calibrationTarget == Calibration.EyeDistance));
        UpdateVolumeHint();
    }

    // Volume-button shortcut for SetEyeSeparation.
    private void AdjustEyeSeparation(float delta)
    {
        float newValue = Mathf.Clamp(eyeSeparation + delta, eyeSeparationMin, eyeSeparationMax);
        SetEyeSeparation(newValue);
        UpdateVolumeHint();
    }

    // Moves the shared head position (which both eye cameras are offset
    // from in Update) along the current gaze direction while a volume key
    // is held in movement mode, easing in and out over moveEaseSeconds.
    private void UpdateMovement()
    {
        // Left d-pad up/down: forward/back (as the VR edition's left stick);
        // in stereo the volume keys too (up forward, down back).
        float input = 0f;
        if (arrowsOn && strafePad != null)
            input = (strafePad.up.held ? 1f : 0f) - (strafePad.down.held ? 1f : 0f);
        if (!monoMode && !calibrationModeActive && !volumeChordActive)
            input += (volumeUpHeld ? 1f : 0f) - (volumeDownHeld ? 1f : 0f);
        input = Mathf.Clamp(input, -1f, 1f);

        float maxSpeed = moveSpeedRatio * viewDistanceAtEntry;
        float acceleration = moveEaseSeconds > 0f ? maxSpeed / moveEaseSeconds : float.PositiveInfinity;
        moveVelocity = Mathf.MoveTowards(moveVelocity, input * maxSpeed, acceleration * Time.deltaTime);

        // Gyro mode, as the VR edition's sticks: left d-pad left/right strafes along
        // the view's horizontal right; right d-pad up/down moves straight up/down.
        Vector2 strafeInput = Vector2.zero;
        if (arrowsOn && strafePad != null && dpad != null)
            strafeInput = new Vector2((strafePad.right.held ? 1f : 0f) - (strafePad.left.held ? 1f : 0f),
                                      (dpad.up.held ? 1f : 0f) - (dpad.down.held ? 1f : 0f));
        strafeVelocity = Vector2.MoveTowards(strafeVelocity, strafeInput * maxSpeed, acceleration * Time.deltaTime);

        if (moveVelocity == 0f && strafeVelocity == Vector2.zero) return;

        vrHeadPosition += mainCamera.transform.forward * (moveVelocity * Time.deltaTime);
        Vector3 flatRight = Vector3.ProjectOnPlane(mainCamera.transform.right, Vector3.up);
        if (flatRight.sqrMagnitude < 1e-6f) flatRight = mainCamera.transform.right;
        vrHeadPosition += (flatRight.normalized * strafeVelocity.x + Vector3.up * strafeVelocity.y) * Time.deltaTime;

        float maxDistance = maxDistanceRatio * viewDistanceAtEntry;
        if (vrHeadPosition.magnitude > maxDistance)
            vrHeadPosition = vrHeadPosition.normalized * maxDistance;
    }

    // Tells the Android plugin whether to intercept the volume keys. Only
    // while VR mode is active -- otherwise they reach Android normally and
    // change the phone's volume as usual.
    private static void SetAndroidVolumeInterception(bool active)
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        try
        {
            using (var activityClass = new AndroidJavaClass("com.Quantanaut.VIRTUE.VRVolumeActivity"))
            {
                activityClass.CallStatic("setVRModeActive", active);
            }
        }
        catch (System.Exception e)
        {
            Debug.LogWarning("[VRMode] Could not toggle volume-key interception: " + e.Message);
        }
#endif
    }

    // Recomputes each eye's square viewport (sized to exactly fill the
    // screen height, so it renders as a perfect square regardless of screen
    // aspect ratio) and repositions the calibration dots to match, based on
    // the current eyeSeparation. Purely 2D screen-space layout -- camera
    // position/rotation are never touched here.
    private void UpdateStereoLayout()
    {
        float squareWidth = (float)Screen.height / Screen.width;
        float halfSquare = squareWidth * 0.5f;

        float leftCenterX = 0.25f - eyeSeparation;
        float rightCenterX = 0.75f + eyeSeparation;

        // With the lens correction, each eye's warped image is centred on its
        // lens; the eye cameras render to textures, not screen viewports.
        if (lensWarp != null && lensWarp.Active)
        {
            lensWarp.SetLayout(leftCenterX, rightCenterX, lensStrength);
            SetDotCenterX(calibrationDotLeft, leftCenterX);
            SetDotCenterX(calibrationDotRight, rightCenterX);
            return;
        }

        float leftMin = leftCenterX - halfSquare;
        float leftMax = leftCenterX + halfSquare;
        float rightMin = rightCenterX - halfSquare;
        float rightMax = rightCenterX + halfSquare;

        // If the two squares would overlap, crop each one at the screen's
        // vertical midline instead of letting mainCamera/vrCamera paint over
        // each other there (which, at equal camera depth, made the left
        // square appear to shrink while the right stayed full-size instead
        // of both narrowing symmetrically).
        leftMax = Mathf.Min(leftMax, 0.5f);
        rightMin = Mathf.Max(rightMin, 0.5f);

        mainCamera.rect = new Rect(leftMin, 0f, Mathf.Max(0f, leftMax - leftMin), 1f);
        vrCamera.rect = new Rect(rightMin, 0f, Mathf.Max(0f, rightMax - rightMin), 1f);

        SetDotCenterX(calibrationDotLeft, leftCenterX);
        SetDotCenterX(calibrationDotRight, rightCenterX);
    }

    private static void SetDotCenterX(RectTransform dot, float normalizedX)
    {
        dot.anchorMin = new Vector2(normalizedX, 0.5f);
        dot.anchorMax = new Vector2(normalizedX, 0.5f);
    }

    // Input.gyro.attitude reads as the degenerate zero quaternion (0,0,0,0)
    // for at least the first frame after Input.gyro.enabled is set, before
    // the sensor produces its first real reading. Computing gyroCalibration
    // from that zero reading poisons it permanently: any quaternion
    // multiplied by a zero quaternion is itself zero, so every frame's
    // mainCamera.transform.rotation assignment in Update() would evaluate
    // to zero and get silently normalized to the same fallback rotation --
    // camera frozen forever, even though the live sensor data is fine. Wait
    // for a real (non-zero) reading before calibrating.
    private IEnumerator CalibrateGyro(Quaternion lookRotation)
    {
        Quaternion attitude = Input.gyro.attitude;
        int framesWaited = 0;
        while (IsZeroQuaternion(attitude) && framesWaited < 30)
        {
            yield return null;
            attitude = Input.gyro.attitude;
            framesWaited++;
        }
        gyroCalibration = lookRotation * Quaternion.Inverse(ConvertGyroRotation(attitude));
    }

    internal static bool IsZeroQuaternion(Quaternion q)
    {
        return (q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w) < 0.0001f;
    }

    // Explore mode: the phone's motion turns the camera, from the default
    // camera position, in one normal view; its overlay switches split-screen
    // stereo for a headset (VR), following the phone's motion (G) and the
    // on-screen d-pads (arrows) on and off, in any mix. It starts with G and
    // the arrows on, stereo off.
    public void EnterExploreMode() => EnterMode(true);

    public void EnterVRMode() => EnterMode(false);
    public void EnterGyroMode() => EnterMode(true);

    private void EnterMode(bool mono)
    {
        if (vrModeActive) return;
        vrModeActive = true;
        monoMode = true;   // stereo, if asked, is switched on at the end

        playerController.enabled = false;
        playerController.player.transform.position = playerController.DefaultPosition;

        // Captured before mainCamera's rotation is touched below -- the
        // normal (non-VR) camera relies on mainCamera keeping this fixed
        // local rotation relative to the player while PlayerController
        // orients the player itself via LookAt each frame. Restored in
        // ExitVRMode.
        mainCameraLocalRotationBeforeVR = mainCamera.transform.localRotation;
        mainCameraLocalPositionBeforeVR = mainCamera.transform.localPosition;
        orthographicBeforeVR = mainCamera.orthographic;

        Quaternion lookRotation = Quaternion.LookRotation(-playerController.DefaultPosition.normalized, Vector3.up);
        monoLookRotation = lookRotation;
        mainCamera.orthographic = false;
        mainCamera.transform.rotation = lookRotation;

        mainCameraFovBeforeVR = mainCamera.fieldOfView;
        vrHeadPosition = mainCamera.transform.position;
        entryHeadPosition = vrHeadPosition;
        entryDistance = playerController.player.transform.position.magnitude;
        stereoEyeSeparation = 0f;

        // Reference distance for movement speed/limits. Floored so a head
        // that somehow starts at the origin still gets usable movement.
        viewDistanceAtEntry = Mathf.Max(entryDistance, vrHeadPosition.magnitude, 0.01f);
        moveVelocity = 0f;
        ReleaseVolumeKeys();
        calibrationModeActive = false;
        dpadYaw = 0f;

        // Recenter the gyro so "forward" at the moment VR mode is entered
        // matches the app's default view direction, instead of whatever
        // absolute heading the phone happens to be pointed at.
        if (SystemInfo.supportsGyroscope)
        {
            Input.gyro.enabled = true;
            StartCoroutine(CalibrateGyro(lookRotation));
        }
        else
        {
            Debug.LogWarning("[VRMode] SystemInfo.supportsGyroscope is false -- the camera will never respond to phone movement.");
        }

        navigationContainer.SetActive(false);
        vrOverlay.SetActive(true);
        if (calibrateButton != null) calibrateButton.gameObject.SetActive(false);
        if (lensButton != null) lensButton.gameObject.SetActive(false);
        if (scanButton != null) scanButton.gameObject.SetActive(false);
        if (volumeHintText != null) volumeHintText.gameObject.SetActive(false);
        SetArrows(mono);
        strafeVelocity = Vector2.zero;
        // Explore (mono) starts on the d-pads with the phone's motion off (G turns
        // it on); VR follows the head from the start.
        if (mono) frozenGyroRotation = lookRotation;
        SetGyroFollowFlagOnly(!mono);
        if (gyroToggleButton != null) gyroToggleButton.gameObject.SetActive(true);
        if (stereoToggleButton != null) stereoToggleButton.gameObject.SetActive(true);
        if (arrowsToggleButton != null) arrowsToggleButton.gameObject.SetActive(true);

        hudWasActiveBeforeVR = pauseMenu.HUDActive;
        pauseMenu.SetHUDActive(false);

        foreach (GameObject logo in logos)
            logo.SetActive(false);

        calibrationDotLeft.gameObject.SetActive(false);
        calibrationDotRight.gameObject.SetActive(false);
        calibrationDotsTimer = 0f;

        if (!mono) SetStereo(true);
        LayoutOverlayButtons();
        ShowToggleState(stereoToggleButton, !monoMode);
    }

    // The VR switch: split-screen stereo (each eye its own camera, the lens
    // correction, the volume keys moving and calibrating) on or off.
    public void ToggleStereo()
    {
        if (!vrModeActive) return;
        SetStereo(monoMode);
    }

    private void SetStereo(bool on)
    {
        if (!vrModeActive || on == !monoMode) return;
        monoMode = !on;
        if (on)
        {
            mainCamera.fieldOfView = vrFieldOfView;
            stereoEyeSeparation = stereoEyeSeparationRatio * entryDistance;
            vrCamera.CopyFrom(mainCamera);
            vrCamera.gameObject.SetActive(true);
            // The lens correction's own camera clears the screen; without it
            // (no free layer), the plain side-by-side squares need the
            // background camera.
            if (lensWarp != null) lensWarp.Begin(mainCamera, vrCamera);
            backgroundCamera.gameObject.SetActive(lensWarp == null || !lensWarp.Active);
            UpdateStereoLayout();
            SetAndroidVolumeInterception(true);
            // a headset needs the view to follow the head, and the d-pads
            // would sit in the eye images
            SetGyroFollow(true);
            SetArrows(false);
        }
        else
        {
            if (lensWarp != null) lensWarp.End();
            vrCamera.gameObject.SetActive(false);
            backgroundCamera.gameObject.SetActive(false);
            mainCamera.rect = new Rect(0f, 0f, 1f, 1f);
            mainCamera.fieldOfView = mainCameraFovBeforeVR;
            stereoEyeSeparation = 0f;
            SetAndroidVolumeInterception(false);
            ReleaseVolumeKeys();
            SetCalibrationMode(false);
            SetArrows(true);                     // back to explore's d-pads
        }
        if (calibrateButton != null) calibrateButton.gameObject.SetActive(on);
        if (lensButton != null) lensButton.gameObject.SetActive(on && lensWarp != null && lensWarp.Active);
        if (scanButton != null) scanButton.gameObject.SetActive(on);
        if (volumeHintText != null)
        {
            UpdateVolumeHint();
            volumeHintText.gameObject.SetActive(on);
        }
        ShowToggleState(stereoToggleButton, on);
        LayoutOverlayButtons();
    }

    // The arrows switch: the two on-screen d-pads (move, strafe, turn).
    public void ToggleArrows()
    {
        if (!vrModeActive) return;
        SetArrows(!arrowsOn);
    }

    private void SetArrows(bool on)
    {
        arrowsOn = on;
        foreach (GyroDpad pad in new[] { dpad, strafePad })
        {
            if (pad == null) continue;
            pad.Release();
            pad.root.SetActive(on);
        }
        if (!on) strafeVelocity = Vector2.zero;
        ShowToggleState(arrowsToggleButton, on);
    }

    // The overlay's buttons, one column up the right edge, 24 apart (20-unit
    // buttons), from the scene's X place at the bottom. Explore (mono): X, R,
    // G, arrows, VR. VR (stereo): back (to explore), R, G, eye distance, lens
    // warp (while the lens correction is on) and viewer scan -- the arrows,
    // X and VR hidden, so the column stays by the edge, out of the eye images.
    private void LayoutOverlayButtons()
    {
        const float step = 24f;
        bool stereo = vrModeActive && !monoMode;
        Vector2 bottom = resetButtonPosition + new Vector2(0f, -30f);   // the scene's R sits 30 above X
        void Show(Button b, bool on) { if (b != null) b.gameObject.SetActive(on); }
        Show(exitButton, !stereo);
        Show(arrowsToggleButton, !stereo);
        Show(stereoToggleButton, !stereo);
        Show(backButton, stereo);
        Button[] column = stereo
            ? new[] { backButton, resetViewButton, gyroToggleButton, calibrateButton, lensButton, scanButton }
            : new[] { exitButton, resetViewButton, gyroToggleButton, arrowsToggleButton, stereoToggleButton };
        float y = 0f;
        foreach (Button b in column)
        {
            if (b == null || !b.gameObject.activeSelf) continue;
            ((RectTransform)b.transform).anchoredPosition = bottom + new Vector2(0f, y);
            y += step;
        }
    }

    // A switch's letter bright when on, dimmed when off (as G).
    private static void ShowToggleState(Button b, bool on)
    {
        Text t = b != null ? b.GetComponentInChildren<Text>(true) : null;
        if (t != null) t.color = on ? Color.white : new Color(1f, 1f, 1f, 0.35f);
        OverlayIcons.SetDim(b, on);
    }

    // A switch on the overlay: a copy of the R button with its own letter.
    private static Button MakeOverlayToggle(Button template, Transform parent, string name, string letter,
                                            UnityEngine.Events.UnityAction press)
    {
        Button b = Instantiate(template, parent);
        b.name = name;
        b.onClick = new Button.ButtonClickedEvent();
        b.onClick.AddListener(press);
        Text t = b.GetComponentInChildren<Text>(true);
        if (t != null)
        {
            t.text = letter;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
        }
        b.gameObject.SetActive(false);
        return b;
    }
    // Re-centers the gyro so "forward" is wherever the phone is currently
    // pointing, the same recentering EnterVRMode does on entry. Bound to the
    // reset-view button shown in VR mode, for when drift or an awkward
    // starting pose has thrown off the view.
    public void ResetView()
    {
        if (!vrModeActive) return;

        Quaternion lookRotation = monoMode
            ? monoLookRotation
            : Quaternion.LookRotation(-playerController.DefaultPosition.normalized, Vector3.up);
        dpadYaw = 0f;
        // Back to where VR/gyro mode started (the default position), not just realigned.
        vrHeadPosition = entryHeadPosition;
        moveVelocity = 0f;
        strafeVelocity = Vector2.zero;
        if (!gyroFollow)
        {
            frozenGyroRotation = lookRotation;
        }
        else if (SystemInfo.supportsGyroscope)
        {
            StartCoroutine(CalibrateGyro(lookRotation));
        }
        else
        {
            mainCamera.transform.rotation = lookRotation;
        }
    }

    public void ExitVRMode()
    {
        if (!vrModeActive) return;
        vrModeActive = false;

        SetAndroidVolumeInterception(false);
        ReleaseVolumeKeys();
        moveVelocity = 0f;
        calibrationModeActive = false;

        if (lensWarp != null) lensWarp.End();
        vrCamera.gameObject.SetActive(false);
        backgroundCamera.gameObject.SetActive(false);
        mainCamera.rect = new Rect(0f, 0f, 1f, 1f);
        mainCamera.transform.localPosition = mainCameraLocalPositionBeforeVR;
        mainCamera.transform.localRotation = mainCameraLocalRotationBeforeVR;
        mainCamera.fieldOfView = mainCameraFovBeforeVR;
        mainCamera.orthographic = orthographicBeforeVR;

        if (SystemInfo.supportsGyroscope) Input.gyro.enabled = false;

        navigationContainer.SetActive(true);
        vrOverlay.SetActive(false);
        SetArrows(false);
        foreach (Button b in new[] { gyroToggleButton, stereoToggleButton, arrowsToggleButton })
            if (b != null) b.gameObject.SetActive(false);
        dpadYaw = 0f;
        strafeVelocity = Vector2.zero;

        pauseMenu.SetHUDActive(hudWasActiveBeforeVR);
        monoMode = false;

        foreach (GameObject logo in logos)
            logo.SetActive(true);

        calibrationDotLeft.gameObject.SetActive(false);
        calibrationDotRight.gameObject.SetActive(false);
        calibrationDotsTimer = 0f;

        playerController.enabled = true;
    }

    // Converts a device attitude quaternion (right-handed, Z out of the
    // screen) into Unity's left-handed coordinate convention.
    //
    // This used to also apply a +/-90 degree correction around Z depending
    // on Screen.orientation, on the assumption that Input.gyro.attitude is
    // always relative to the device's portrait-native reference frame. That
    // assumption doesn't hold on every device: some phones/tablets have
    // landscape as their sensor's natural orientation, in which case the
    // raw attitude is already landscape-relative and adding a further +/-90
    // correction on top introduces a spurious swap between pitch and yaw
    // (confirmed on-device: tilting the phone panned the view instead of
    // pitching it, and turning the phone pitched it instead of panning --
    // both directions of the swap were present, and persisted after flipping
    // the correction's sign, which pointed at the correction itself being
    // the wrong thing to apply here rather than its sign being wrong).
    internal static Quaternion ConvertGyroRotation(Quaternion q)
    {
        return new Quaternion(q.x, q.y, -q.z, -q.w);
    }
}
