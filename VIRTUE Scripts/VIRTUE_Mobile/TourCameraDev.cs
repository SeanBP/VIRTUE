#if VIRTUE_DEV
using System;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using VirtueCore.Tours;

// Development builds only (scripting define VIRTUE_DEV, set by
// MobileBuildScript when VIRTUE_DEV=1): lets the camera be moved freely
// during a tour, to pick better phone framings by hand, and saves them.
//
//  * One-finger drag: orbit around the focus point (the scene's target).
//  * Pinch: move closer / farther from the focus.
//  * Two-finger drag: pan -- the focus and camera move together.
//  * "Save camera" (top left): appends the tour, scene index, title and the
//    camera's position and focus, in tour-file coordinates, to
//    <persistentDataPath>/camera_picks.txt and to the log ("[CameraPick]").
//    Format: tour|index|title|px,py,pz|fx,fy,fz -- ready to apply.
//
// It only acts once the camera has arrived at a scene; the next scene change
// (or Replay Scene) flies to the tour's own camera as usual.
public class TourCameraDev : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        // not in screenshots taken without a phone (DevClicks, VIRTUE_DEV_SHOTS)
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VIRTUE_DEV_SHOTS"))) return;
        var go = new GameObject("TourCameraDev");
        DontDestroyOnLoad(go);
        go.AddComponent<TourCameraDev>();
    }

    private TourMaker tour;
    private PlayerController player;
    private Text status;
    private Vector3 focus;
    private int sceneSeen = -1;
    private bool wasMoving;
    private float lastPinch;
    private Vector2 lastMid;
    private bool twoFinger;

    private string PicksPath => Path.Combine(Application.persistentDataPath, "camera_picks.txt");

    void Start()
    {
        tour = FindAnyObjectByType<TourMaker>();
        player = FindAnyObjectByType<PlayerController>();
        BuildUi();
    }

    void BuildUi()
    {
        var canvasGo = new GameObject("TourCameraDev Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        DontDestroyOnLoad(canvasGo);
        var canvas = canvasGo.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 1000;
        var scaler = canvasGo.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(2400, 1080);
        scaler.matchWidthOrHeight = 1f;

        Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        var buttonGo = new GameObject("Save camera", typeof(RectTransform), typeof(Image), typeof(Button));
        buttonGo.transform.SetParent(canvasGo.transform, false);
        var rect = (RectTransform)buttonGo.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = new Vector2(20f, -20f);
        rect.sizeDelta = new Vector2(300f, 90f);
        buttonGo.GetComponent<Image>().color = new Color(0.85f, 0.25f, 0.25f, 0.9f);
        buttonGo.GetComponent<Button>().onClick.AddListener(Save);
        var label = NewText(buttonGo.transform, font, "Save camera", 40, TextAnchor.MiddleCenter);
        var lr = label.rectTransform; lr.anchorMin = Vector2.zero; lr.anchorMax = Vector2.one; lr.offsetMin = lr.offsetMax = Vector2.zero;

        status = NewText(canvasGo.transform, font, "Dev camera: drag to orbit, pinch to zoom, two fingers to pan", 30, TextAnchor.UpperLeft);
        var sr = status.rectTransform;
        sr.anchorMin = sr.anchorMax = sr.pivot = new Vector2(0f, 1f);
        sr.anchoredPosition = new Vector2(340f, -25f);
        sr.sizeDelta = new Vector2(1500f, 90f);
    }

    static Text NewText(Transform parent, Font font, string s, int size, TextAnchor anchor)
    {
        var go = new GameObject("Text", typeof(RectTransform), typeof(Text));
        go.transform.SetParent(parent, false);
        var t = go.GetComponent<Text>();
        t.font = font; t.text = s; t.fontSize = size; t.alignment = anchor; t.color = Color.white;
        t.raycastTarget = false;
        return t;
    }

    void Update()
    {
        if (tour == null || player == null || !tour.TourActive || tour.CurrentTour == null)
        {
            sceneSeen = -1;
            return;
        }

        bool moving = player.isMoving;
        // A new arrival: start from the scene's own focus.
        if ((wasMoving && !moving) || sceneSeen != tour.CurrentSceneIndex)
        {
            if (!moving)
            {
                focus = player.FocusPosition;
                sceneSeen = tour.CurrentSceneIndex;
            }
        }
        wasMoving = moving;
        if (moving || sceneSeen != tour.CurrentSceneIndex) return;

        Transform cam = player.player.transform;
        Vector3 offset = cam.position - focus;
        float dist = offset.magnitude;
        if (dist < 1e-4f) return;

        if (Input.touchCount == 1)
        {
            twoFinger = false;
            Touch t = Input.GetTouch(0);
            if (t.phase != TouchPhase.Moved || OverUi(t)) return;
            // Degrees per pixel, so a swipe across the screen is ~180 degrees.
            float k = 180f / Screen.width;
            Quaternion yaw = Quaternion.AngleAxis(t.deltaPosition.x * k, Vector3.up);
            Vector3 right = Vector3.Cross(Vector3.up, -offset).normalized;
            Quaternion pitch = Quaternion.AngleAxis(-t.deltaPosition.y * k, right);
            Vector3 next = yaw * (pitch * offset);
            // Keep away from straight up/down, where LookAt flips.
            float elevation = Vector3.Angle(next, Vector3.up);
            if (elevation > 2f && elevation < 178f) offset = next;
            else offset = yaw * offset;
            Apply(cam, offset);
        }
        else if (Input.touchCount == 2)
        {
            Touch a = Input.GetTouch(0), b = Input.GetTouch(1);
            if (OverUi(a) || OverUi(b)) return;
            float pinch = Vector2.Distance(a.position, b.position);
            Vector2 mid = (a.position + b.position) / 2f;
            if (!twoFinger)
            {
                twoFinger = true; lastPinch = pinch; lastMid = mid;
                return;
            }
            // Zoom: distance scales with the pinch ratio.
            if (lastPinch > 1f && pinch > 1f)
                offset *= Mathf.Clamp(lastPinch / pinch, 0.8f, 1.25f);
            // Pan: the focus slides along the screen, by the matching distance at its depth.
            Vector2 d = mid - lastMid;
            float worldPerPixel = 2f * offset.magnitude * Mathf.Tan(player.mainCamera.fieldOfView * 0.5f * Mathf.Deg2Rad) / Screen.height;
            focus -= (cam.right * d.x + cam.up * d.y) * worldPerPixel;
            lastPinch = pinch; lastMid = mid;
            Apply(cam, offset);
        }
        else
        {
            twoFinger = false;
        }
    }

    void Apply(Transform cam, Vector3 offset)
    {
        cam.position = focus + offset;
        cam.rotation = Quaternion.LookRotation(focus - cam.position, Vector3.up);
    }

    // Touches on the menu/tour controls (tagged UIBlockInput, as for the
    // normal camera in PlayerController) or on any button don't move the
    // camera. Other UI -- the tour's text box, panels, labels -- doesn't block
    // it: IsPointerOverGameObject counted all of those, so drags over the
    // (large) tour text never reached the camera.
    static readonly System.Collections.Generic.List<RaycastResult> hits = new System.Collections.Generic.List<RaycastResult>();

    static bool OverUi(Touch t)
    {
        if (EventSystem.current == null) return false;
        var data = new PointerEventData(EventSystem.current) { position = t.position };
        hits.Clear();
        EventSystem.current.RaycastAll(data, hits);
        foreach (RaycastResult r in hits)
        {
            if (r.gameObject == null) continue;
            if (r.gameObject.CompareTag("UIBlockInput")) return true;
            if (r.gameObject.GetComponentInParent<Selectable>() != null) return true;
        }
        return false;
    }

    // World (Unity) -> tour-file coordinates: x mirrored for 3.3.0+ tours.
    static Vector3 ToFile(Vector3 w, TourHeader header)
    {
        bool unity = header != null && header.UsesUnityCoordinates;
        return new Vector3(unity ? w.x : -w.x, w.y, w.z);
    }

    static string Fmt(Vector3 v)
    {
        return string.Format(CultureInfo.InvariantCulture, "{0:0.0000},{1:0.0000},{2:0.0000}", v.x, v.y, v.z);
    }

    void Save()
    {
        if (tour == null || player == null || tour.CurrentTour == null || !tour.TourActive)
        {
            status.text = "Not in a tour";
            return;
        }
        int i = tour.CurrentSceneIndex;
        TourScene scene = tour.CurrentTour.scenes[i];
        string title = scene.text != null ? scene.text.title : "";
        Vector3 pos = ToFile(player.player.transform.position, tour.CurrentTour.header);
        Vector3 foc = ToFile(focus, tour.CurrentTour.header);
        string line = $"{tour.CurrentTourName}|{i}|{title}|{Fmt(pos)}|{Fmt(foc)}";
        try
        {
            File.AppendAllText(PicksPath, line + "\n");
            status.text = "Saved: " + tour.CurrentTourName + " #" + i + " " + title;
        }
        catch (Exception e)
        {
            status.text = "Save failed: " + e.Message;
        }
        Debug.Log("[CameraPick] " + line);
    }
}
#endif
