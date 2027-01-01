using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using VirtueCore.Shared;
using VirtueCore.Tours;

// The tour camera editor: for tours whose header has "camera_editor": true
// (hidden otherwise -- nothing shows or responds for ordinary tours).
//
// Once the tour camera arrives at a scene:
//  * Free camera, as in the main view: WASD fly, Space rises, Shift sinks, the mouse
//    looks (right button held, or R to lock the cursor), the scroll wheel
//    sets the flying speed.
//  * "Save camera" (top left) or P writes the scene's new camera -- this
//    position, and a focus straight ahead at the scene's own focus distance
//    -- into an edited copy of the tour, "<tour> (edited).json" in the
//    Tours folder of the data folder (see TourCameraEdit). Saves add up in
//    that copy; open the copy (it keeps the flag) to carry on later.
//  * The next scene change (or Replay Scene) flies to the tour's own camera
//    as usual.
public class TourCameraEditor : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        var go = new GameObject("TourCameraEditor");
        DontDestroyOnLoad(go);
        go.AddComponent<TourCameraEditor>();
    }

    private TourMaker tour;
    private PlayerController player;
    private CameraController cam;
    private GameObject ui;
    private Text status;
    private string lastSaved = "";

    private Vector3 focusWorld;          // world (not render) space
    private Vector3 camWorld;
    private float yaw, pitchDeg, focusDistance = 1f, speed = 4f;
    private int arrivalSeen = -1;

    void Start()
    {
        tour = FindAnyObjectByType<TourMaker>();
        player = FindAnyObjectByType<PlayerController>();
        cam = FindAnyObjectByType<CameraController>();
    }

    bool Active => tour != null && player != null && cam != null && tour.TourActive &&
                   tour.CurrentTour?.header != null && tour.CurrentTour.header.camera_editor;

    bool Moving => player.isMoving || cam.isMoving;

    void Update()
    {
        if (!Active)
        {
            if (ui != null && ui.activeSelf) ui.SetActive(false);
            arrivalSeen = -1;
            return;
        }
        if (ui == null) BuildUi();
        if (!ui.activeSelf) ui.SetActive(true);

        // Only once the tour's own camera is in place at a scene. (Starting
        // from whatever the camera was doing -- e.g. while the tour was still
        // loading, before the first scene's camera was applied -- left the
        // free camera far from the model: a black screen until Restart.)
        if (!tour.SceneArrived || Moving) return;
        if (tour.ArrivalStamp != arrivalSeen)
        {
            arrivalSeen = tour.ArrivalStamp;
            StartFreeCamera();
        }

        if (Input.GetKeyDown(KeyCode.P)) Save();
        if (Input.GetKeyDown(KeyCode.R))
            Cursor.lockState = Cursor.lockState == CursorLockMode.Locked ? CursorLockMode.None : CursorLockMode.Locked;

        bool overUi = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
        bool changed = false;

        float scroll = Input.mouseScrollDelta.y;
        if (Mathf.Abs(scroll) > 0f && !overUi)
        {
            speed = Mathf.Clamp(speed * Mathf.Pow(1.25f, scroll), 0.01f, 5000f);
            ShowStatus();
        }

        if (Cursor.lockState == CursorLockMode.Locked || (Input.GetMouseButton(1) && !overUi))
        {
            float mx = Input.GetAxis("Mouse X"), my = Input.GetAxis("Mouse Y");
            yaw += mx * 2f;
            pitchDeg = Mathf.Clamp(pitchDeg - my * 2f, -89f, 89f);
            changed |= Mathf.Abs(mx) + Mathf.Abs(my) > 0f;
        }
        Quaternion rot = Quaternion.Euler(pitchDeg, yaw, 0f);
        Vector3 fwd = rot * Vector3.forward, right = rot * Vector3.right;

        float rise = (Input.GetKey(KeyCode.Space) ? 1f : 0f) -
                     (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift) ? 1f : 0f);
        Vector3 move = fwd * Input.GetAxis("Vertical") + right * Input.GetAxis("Horizontal") + Vector3.up * rise;
        if (move.sqrMagnitude > 0f)
        {
            if (move.sqrMagnitude > 1f) move.Normalize();
            camWorld += move * speed * Time.deltaTime;
            changed = true;
        }

        if (changed)
        {
            focusWorld = camWorld + fwd * focusDistance;
            Vector3 posRender = WorldOrigin.ToRender(camWorld);
            player.TeleportPlayerTo(posRender);
            cam.SnapTargetTo(WorldOrigin.ToRender(focusWorld), posRender);
        }
    }

    // From the tour's camera as it arrived at the scene.
    void StartFreeCamera()
    {
        camWorld = WorldOrigin.ToWorld(player.player.transform.position);
        focusWorld = WorldOrigin.ToWorld(cam.FocusPosition);
        Vector3 toFocus = focusWorld - camWorld;
        focusDistance = Mathf.Max(toFocus.magnitude, 0.05f);
        Vector3 f = toFocus / focusDistance;
        yaw = Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
        pitchDeg = -Mathf.Asin(Mathf.Clamp(f.y, -1f, 1f)) * Mathf.Rad2Deg;
        speed = Mathf.Clamp(focusDistance * 0.5f, 0.05f, 2000f);   // crosses the scene in a few seconds
        ShowStatus();
    }

    // World (Unity) -> tour-file coordinates: x mirrored for 3.3.0+ tours.
    static Vector3 ToFile(Vector3 w, TourHeader header)
    {
        bool unity = header != null && header.UsesUnityCoordinates;
        return new Vector3(unity ? w.x : -w.x, w.y, w.z);
    }

    void Save()
    {
        if (!Active) return;
        int i = tour.CurrentSceneIndex;
        string title = tour.CurrentTour.scenes[i].text?.title ?? "";
        try
        {
            // (a world file playing as a tour: its header and scene count, WorldTour)
            bool world = VirtueCore.Shared.SceneFiles.IsWorldPath(tour.CurrentTourPath);
            string path = TourCameraEdit.SaveCamera(tour.CurrentTourPath, i,
                ToFile(camWorld, tour.CurrentTour.header), ToFile(focusWorld, tour.CurrentTour.header),
                world ? tour.CurrentTour.header : null, world ? tour.CurrentTour.scenes.Count : -1);
            lastSaved = $"Saved scene {i + 1} \"{title}\" to {path}";
        }
        catch (Exception e)
        {
            lastSaved = "Save failed: " + e.Message;
        }
        ShowStatus();
    }

    void ShowStatus()
    {
        if (status == null) return;
        status.text = $"Camera editor: WASD fly, Space up, Shift down, right-drag or R to look, scroll = speed ({speed:0.###} m/s)" +
                      (string.IsNullOrEmpty(lastSaved) ? "" : "\n" + lastSaved);
    }

    void BuildUi()
    {
        ui = new GameObject("TourCameraEditor Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        DontDestroyOnLoad(ui);
        var canvas = ui.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 1000;
        var scaler = ui.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.matchWidthOrHeight = 1f;
        Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

        var buttonGo = new GameObject("Save camera", typeof(RectTransform), typeof(Image), typeof(Button));
        buttonGo.transform.SetParent(ui.transform, false);
        var rect = (RectTransform)buttonGo.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = new Vector2(16f, -16f);
        rect.sizeDelta = new Vector2(220f, 56f);
        buttonGo.GetComponent<Image>().color = new Color(0.85f, 0.25f, 0.25f, 0.9f);
        buttonGo.GetComponent<Button>().onClick.AddListener(Save);
        var label = NewText(buttonGo.transform, font, "Save camera (P)", 26, TextAnchor.MiddleCenter);
        var lr = label.rectTransform; lr.anchorMin = Vector2.zero; lr.anchorMax = Vector2.one; lr.offsetMin = lr.offsetMax = Vector2.zero;

        status = NewText(ui.transform, font, "", 20, TextAnchor.UpperLeft);
        var sr = status.rectTransform;
        sr.anchorMin = sr.anchorMax = sr.pivot = new Vector2(0f, 1f);
        sr.anchoredPosition = new Vector2(250f, -16f);
        sr.sizeDelta = new Vector2(1600f, 60f);
        ShowStatus();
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
}
