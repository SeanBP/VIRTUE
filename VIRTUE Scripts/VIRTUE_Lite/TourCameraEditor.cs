using System;
using UnityEngine;
using UnityEngine.UI;
using VirtueCore.Shared;
using VirtueCore.Tours;

// The camera editor: for files whose header has "camera_editor": true
// (hidden otherwise -- nothing shows or responds for other files).
//
//  * The camera goes to each scene's own camera as usual. Once it has
//    arrived, the view is the user's: the app's ordinary free camera, with
//    its ordinary controls and cursor (TourMaker.ReleaseCamera). There are
//    no controls of the editor's own.
//  * "Save camera" (top left) or P writes the scene's new camera -- this
//    position, and a focus straight ahead at the scene's own focus distance
//    -- into an edited copy of the file, "<file> (edited).json" in the data
//    folder (see TourCameraEdit). Saves add up in that copy; open the copy
//    (it keeps the flag) to carry on later.
//  * The next scene change (or Replay) flies to the file's own camera again.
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

    private float focusDistance = 1f;
    private int arrivalSeen = -1, arrivalFrame = -1;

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

        // Only once the scene's own camera is in place (and a frame later,
        // so the camera has turned to its focus): the view is then given
        // to the user where it is.
        if (!tour.SceneArrived || Moving) return;
        if (tour.ArrivalStamp != arrivalSeen)
        {
            arrivalSeen = tour.ArrivalStamp;
            arrivalFrame = Time.frameCount;
            return;
        }
        if (arrivalFrame >= 0 && Time.frameCount > arrivalFrame)
        {
            arrivalFrame = -1;
            // (the scene's focus distance, for the focus a save writes)
            focusDistance = Mathf.Max((cam.FocusPosition - player.player.transform.position).magnitude, 0.05f);
            tour.ReleaseCamera();
        }

        if (Input.GetKeyDown(KeyCode.P)) Save();
    }

    // World (Unity) -> file coordinates: x mirrored for 3.3.0+ files.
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
            // (where the user's camera is, looking straight ahead)
            Vector3 camWorld = WorldOrigin.ToWorld(player.player.transform.position);
            Vector3 focusWorld = camWorld + cam.transform.forward * focusDistance;
            // (a world file: its header and scene count, WorldTour)
            bool world = VirtueCore.Shared.SceneFiles.IsWorldPath(tour.CurrentTourPath);
            string path = TourCameraEdit.SaveCamera(tour.CurrentTourPath, i,
                ToFile(camWorld, tour.CurrentTour.header), ToFile(focusWorld, tour.CurrentTour.header),
                world ? tour.CurrentTour.header : null, world ? tour.CurrentTour.scenes.Count : -1);
            lastSaved = $"Saved scene {i + 1}" + (title.Length > 0 ? $" \"{title}\"" : "") + $" to {path}";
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
        status.text = "Camera editor: move the camera as usual, then Save camera (P)" +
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
