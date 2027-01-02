using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI; // For Unity's UI Text class
using UnityEngine.EventSystems;
using System.Collections.Specialized;
using VirtueCore.Tours;
using VirtueCore.Shared;

public class PlayerController : MonoBehaviour
{
    public Camera mainCamera;
    private bool orthoView = false;
    public GameObject platform;
    private float moveSpeed = 10f;
    private Vector3 moveDirection;
    private Vector3 verticalVelocity; // Gravity and jumping control
    public CharacterController controller;
    public GameObject player;
    private float omega = 0.2f;
    private float currentAngle = 0f;

    private float distance = 14f;

    private int viewNum = 0;
    // A Front/Side/Top view seen from the other side (Back, Other Side,
    // Bottom), as Desktop's.
    private bool viewFlipped = false;

    // Touch input
    private Vector2 initialTouchPos1;
    private Vector2 initialTouchPos2;
    private float initialDistance;
    private float theta = Mathf.PI / 2f;
    private bool isPinching = false;
    // The point the camera orbits and looks at. A two-finger drag moves it
    // (with the camera), so the scene follows the fingers; Reset puts it
    // back at the center.
    private Vector3 pivot = Vector3.zero;
    private Vector2 lastPinchMid;
    private Vector3 focusPosition;
    private bool inTour = false;
    public float targetMoveDuration = 1.0f;
    public bool isMoving = false;

    // The camera position the app starts up in, captured once in Start()
    // before any user zoom/orbit input can change `distance`.
    public Vector3 DefaultPosition { get; private set; }

    // Start is called before the first frame update
    void Start()
    {
        controller = GetComponent<CharacterController>();
        DefaultPosition = new Vector3(distance, 0f, 0f);

        SavedSettings.Register(this, SaveSettings);
        StartCoroutine(RestoreSettings());
    }

    // ---- Saved settings ----
    // The camera's view (orbiting, Front/Side/Top, or circling), its
    // distance, orbit angles and an ortho view's pan are remembered between
    // launches.
    private const string ViewKey = "camera.view";
    private const string DistanceKey = "camera.distance";
    private const string ThetaKey = "camera.theta";
    private const string AngleKey = "camera.angle";
    private const string PanKey = "camera.pan";
    private const string FlippedKey = "camera.viewFlipped";
    private const string PivotKey = "camera.pivot";

    // Until the saved camera is back, so the default isn't recorded over it.
    private bool restoringSettings = true;

    private void SaveSettings()
    {
        // Disabled while VR mode drives the camera; viewNum 5 is a tour move.
        if (restoringSettings || !enabled || inTour || viewNum > 4) return;

        SavedSettings.SetInt(ViewKey, viewNum);
        SavedSettings.SetFloat(DistanceKey, distance);
        SavedSettings.SetFloat(ThetaKey, theta);
        SavedSettings.SetFloat(AngleKey, currentAngle);
        SavedSettings.SetVector3(PanKey, mainCamera.transform.localPosition);
        SavedSettings.SetBool(FlippedKey, viewFlipped);
        SavedSettings.SetVector3(PivotKey, pivot);
    }

    private IEnumerator RestoreSettings()
    {
        yield return null;

        if (SavedSettings.Has(ViewKey))
            ApplySavedSettings();

        restoringSettings = false;
    }

    // Puts the camera back the way the matching menu buttons would.
    private void ApplySavedSettings()
    {
        int view = SavedSettings.GetInt(ViewKey, 0);
        if (view < 0 || view > 4) view = 0;

        if (view == 4) Looping();
        else if (view == 1) FrontView();
        else if (view == 2) SideView();
        else if (view == 3) TopView();
        if (view >= 1 && view <= 3) viewFlipped = SavedSettings.GetBool(FlippedKey, false);

        distance = Mathf.Max(SavedSettings.GetFloat(DistanceKey, distance), 0.2f);
        theta = Mathf.Clamp(SavedSettings.GetFloat(ThetaKey, theta), 0.001f, Mathf.PI - 0.001f);
        currentAngle = SavedSettings.GetFloat(AngleKey, currentAngle);
        if (SavedSettings.TryGetVector3(PivotKey, out Vector3 savedPivot)) pivot = savedPivot;

        // An ortho view's pan is the camera's offset from the player.
        if (orthoView && SavedSettings.TryGetVector3(PanKey, out Vector3 pan))
            mainCamera.transform.localPosition = pan;
    }

    // A tour scene's projection: orthographic (with the given size) once the
    // camera has arrived at a scene that asks for it, perspective otherwise.
    // Leaving the tour puts back the user's own projection.
    public void SetTourProjection(bool orthographic, float size)
    {
        mainCamera.orthographic = orthographic;
        if (orthographic)
            mainCamera.orthographicSize = size;
    }

    // ---- Returning from a tour ----
    // A tour flies the camera to each scene (and switches off normal touch
    // orbiting), so where the user was and how they were viewing is saved
    // when the tour starts and put back when it ends.
    private struct TourReturnState
    {
        public Vector3 position;
        public Quaternion rotation;
        public Vector3 cameraPosition;
        public int viewNum;
        public bool viewFlipped;
        public bool orthoView;
        public bool orthographic;
        public bool controllerEnabled;
        public float distance;
        public float theta;
        public float currentAngle;
        public Vector3 focusPosition;
    }

    private TourReturnState? tourReturnState;

    public void CaptureTourReturnState()
    {
        tourReturnState = new TourReturnState
        {
            position = player.transform.position,
            rotation = player.transform.rotation,
            cameraPosition = mainCamera.transform.position,
            viewNum = viewNum,
            viewFlipped = viewFlipped,
            orthoView = orthoView,
            orthographic = mainCamera.orthographic,
            controllerEnabled = controller != null && controller.enabled,
            distance = distance,
            theta = theta,
            currentAngle = currentAngle,
            focusPosition = focusPosition
        };
    }

    public void RestoreTourReturnState()
    {
        // The only coroutines here are the tour's camera moves.
        StopAllCoroutines();
        moveCoroutine = null;
        focusCoroutine = null;
        playerMoving = false;
        focusMoving = false;
        isMoving = false;
        inTour = false;

        if (!tourReturnState.HasValue)
            return;

        TourReturnState state = tourReturnState.Value;
        tourReturnState = null;

        player.transform.position = state.position;
        player.transform.rotation = state.rotation;
        mainCamera.transform.position = state.cameraPosition;
        viewNum = state.viewNum;
        viewFlipped = state.viewFlipped;
        orthoView = state.orthoView;
        mainCamera.orthographic = state.orthographic;
        distance = state.distance;
        theta = state.theta;
        currentAngle = state.currentAngle;
        focusPosition = state.focusPosition;
        if (controller != null) controller.enabled = state.controllerEnabled;
    }

    // A world's scene without a camera (VirtueCore.Tours.WorldTour): touch
    // orbiting again, round the point the camera was looking at, from where
    // it is (the Front View's orbit).
    public void FreeHere()
    {
        if (moveCoroutine != null) { StopCoroutine(moveCoroutine); moveCoroutine = null; }
        if (focusCoroutine != null) { StopCoroutine(focusCoroutine); focusCoroutine = null; }
        playerMoving = false;
        focusMoving = false;
        isMoving = false;
        inTour = false;
        viewNum = 0;
        viewFlipped = false;
        orthoView = false;
        mainCamera.orthographic = false;
        Vector3 d = player.transform.position - focusPosition;
        float r = d.magnitude;
        if (r < 1e-4f) { d = new Vector3(distance, 0f, 0f); r = distance; }
        pivot = focusPosition;
        distance = r;
        theta = Mathf.Acos(Mathf.Clamp(d.y / r, -1f, 1f));
        currentAngle = Mathf.Atan2(d.z, d.x);
        if (currentAngle < 0f) currentAngle += 2f * Mathf.PI;
    }

    public Vector3 FocusPosition => focusPosition;

    // isMoving is true while either the position or the focus/rotation is
    // still in transit.
    private bool playerMoving = false;
    private bool focusMoving = false;
    private Coroutine moveCoroutine;
    private Coroutine focusCoroutine;

    private void UpdateMoving()
    {
        isMoving = playerMoving || focusMoving;
    }

    // Puts the camera into tour mode: normal touch orbiting off, perspective.
    private void EnterTourMode()
    {
        inTour = true;
        viewNum = 5;
        if (controller != null) controller.enabled = false;
        mainCamera.orthographic = false;
        orthoView = false;
    }

    public void MoveTargetTo(Vector3 worldPosition)
    {
        MoveTargetTo(worldPosition, targetMoveDuration, player.transform.position);
    }

    // Moves the focus to worldPosition over `duration` seconds, while the
    // camera (on its way to endCameraPosition) turns smoothly to face it.
    // The rotation is driven directly rather than by re-aiming at the focus
    // every frame, which swung the view sharply whenever the camera passed
    // near the focus point. A newer call (skipping to another tour scene
    // mid-flight) replaces this one and sets off from where the view is.
    public void MoveTargetTo(Vector3 worldPosition, float duration, Vector3 endCameraPosition)
    {
        EnterTourMode();
        if (focusCoroutine != null) StopCoroutine(focusCoroutine);
        focusCoroutine = StartCoroutine(SmoothMoveFocus(worldPosition, duration, endCameraPosition));
    }

    // Points the camera straight at worldPosition from cameraPosition with
    // no transition (the first scene of a tour).
    public void SnapTargetTo(Vector3 worldPosition, Vector3 cameraPosition)
    {
        if (focusCoroutine != null) { StopCoroutine(focusCoroutine); focusCoroutine = null; }
        EnterTourMode();

        focusPosition = worldPosition;
        player.transform.rotation = TourMotion.LookRotation(cameraPosition, worldPosition, player.transform.rotation);
        focusMoving = false;
        UpdateMoving();
    }

    private IEnumerator SmoothMoveFocus(Vector3 destination, float duration, Vector3 endCameraPosition)
    {
        focusMoving = true;
        UpdateMoving();

        Vector3 startPos = focusPosition;
        Quaternion startRotation = player.transform.rotation;
        Quaternion endRotation = TourMotion.LookRotation(endCameraPosition, destination, startRotation);

        float elapsed = 0f;
        while (elapsed < duration)
        {
            elapsed += Time.deltaTime;
            float eased = TourMotion.Ease(duration > 0f ? elapsed / duration : 1f);

            focusPosition = Vector3.Lerp(startPos, destination, eased);
            player.transform.rotation = Quaternion.Slerp(startRotation, endRotation, eased);
            yield return null;
        }

        focusPosition = destination;
        player.transform.rotation = endRotation;
        focusMoving = false;
        focusCoroutine = null;
        UpdateMoving();
    }

    // Flies the player to targetPosition. A newer call (the user skipping to
    // another tour scene mid-flight) replaces this one and sets off from
    // wherever the player has got to.
    public void MovePlayerTo(Vector3 targetPosition, float duration = 1.0f)
    {
        EnterTourMode();
        if (moveCoroutine != null) StopCoroutine(moveCoroutine);
        moveCoroutine = StartCoroutine(MovePlayerToCoroutine(targetPosition, duration));
    }

    // Puts the player straight at targetPosition with no flight (the first
    // scene of a tour), in the same tour mode MovePlayerTo uses.
    public void TeleportPlayerTo(Vector3 targetPosition)
    {
        if (moveCoroutine != null) { StopCoroutine(moveCoroutine); moveCoroutine = null; }
        EnterTourMode();

        player.transform.position = targetPosition;
        playerMoving = false;
        UpdateMoving();
    }

    private IEnumerator MovePlayerToCoroutine(Vector3 targetPosition, float duration)
    {
        playerMoving = true;
        UpdateMoving();

        Vector3 startPosition = player.transform.position;
        float elapsed = 0f;

        while (elapsed < duration)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.Clamp01(elapsed / duration);

            // Eased (not linear), matching the focus/rotation transition, so
            // the move starts and stops gently.
            player.transform.position = Vector3.Lerp(startPosition, targetPosition, TourMotion.Ease(t));

            yield return null;
        }

        // Snap to final position
        player.transform.position = targetPosition;

        playerMoving = false;
        moveCoroutine = null;
        UpdateMoving();
    }

    // Update is called once per frame
    void Update()
    {
        TrackUITouches();

        if (!inTour)
        {


            if (viewNum == 4)
            {
                // Circular movement logic for looping camera
                currentAngle += omega * Time.deltaTime;

                if (currentAngle > 2 * Mathf.PI)
                    currentAngle -= 2 * Mathf.PI;
                else if (currentAngle < 0)
                    currentAngle += 2 * Mathf.PI;
            }

            // Touches in an open file browser are its own (scrolling its list).
            if (!VirtueCore.Shared.FileBrowser.IsOpen)
            {
                HandleTouchInput();
                DetectTwoFingerDoubleTap();
            }

            // Flipped: from the other side (Back, Other Side, Bottom).
            float side = viewFlipped ? -1f : 1f;
            if (viewNum == 1)  // Front view
            {
                player.transform.position = pivot + new Vector3(side * distance, 0f, 0f);
            }
            else if (viewNum == 2)  // Side view (from +Z, as Desktop's)
            {
                player.transform.position = pivot + new Vector3(0f, 0f, side * distance);
            }
            else if (viewNum == 3)  // Top view
            {
                player.transform.position = pivot + new Vector3(0f, side * distance, 0f);
            }
            else
            {
                player.transform.position = pivot + new Vector3(
                        distance * Mathf.Cos(currentAngle) * Mathf.Sin(theta), // Calculate new X
                        distance * Mathf.Cos(theta), // Calculate new Y (height based on polar angle)
                        distance * Mathf.Sin(currentAngle) * Mathf.Sin(theta) // Calculate new Z
                );
            }

            if (orthoView)
            {
                mainCamera.orthographicSize = distance / 3f;
            }


            // Looking straight down or up, screen-up is +Z (as Desktop's top
            // view); the world's up would leave the turn undefined.
            player.transform.LookAt(pivot, viewNum == 3 ? Vector3.forward : Vector3.up);
        }
    }

    void HandleTouchInput()
    {
        // Swipes on the credits scroll them, not the camera.
        if (VirtueCore.Shared.CreditsView.IsOpen)
        {
            isPinching = false;
            return;
        }

        if (Input.touchCount == 2)
        {
            Touch touch1 = Input.GetTouch(0);
            Touch touch2 = Input.GetTouch(1);

            if (IsTouchOverUIElement(touch1) || IsTouchOverUIElement(touch2))
            {
                isPinching = false;
                return; // Ignore input if touching UI elements
            }

            if (!isPinching)
            {
                initialTouchPos1 = touch1.position;
                initialTouchPos2 = touch2.position;
                initialDistance = Vector2.Distance(initialTouchPos1, initialTouchPos2);
                lastPinchMid = (touch1.position + touch2.position) * 0.5f;
                isPinching = true;
            }

            // Both fingers moving together drag the scene (it follows the
            // fingers' midpoint); spreading or closing them zooms.
            Vector2 mid = (touch1.position + touch2.position) * 0.5f;
            Pan(mid - lastPinchMid);
            lastPinchMid = mid;

            float currentDistance = Vector2.Distance(touch1.position, touch2.position);
            float pinchDelta = Mathf.Clamp(currentDistance - initialDistance, -100f, 100f);

            distance -= pinchDelta * 0.01f * (distance / 10f);
            distance = Mathf.Max(distance, 0.2f);

            initialDistance = currentDistance;
        }
        else
        {
            isPinching = false;
        }

        if (orthoView && Input.touchCount == 1)
        {
            Touch touch = Input.GetTouch(0);

            if (IsTouchOverUIElement(touch))
                return;

            if (touch.phase == TouchPhase.Moved)
            {
                Vector2 delta = touch.deltaPosition;

                float orthoSize = mainCamera.orthographicSize;
                float aspect = mainCamera.aspect;

                float unitsPerPixelX = 2f * orthoSize * aspect / Screen.width;
                float unitsPerPixelY = 2f * orthoSize / Screen.height;

                float dx = -delta.x * unitsPerPixelX;
                float dy = -delta.y * unitsPerPixelY;

                // Pan along the camera's own screen axes, so a horizontal
                // swipe always moves the view horizontally on screen. Fixed
                // world axes per view got the top view wrong: looking
                // straight down, which world axis ends up screen-right
                // depends on how LookAt resolves the orientation.
                Transform cam = mainCamera.transform;
                Vector3 move = cam.right * dx + cam.up * dy;

                mainCamera.transform.position += move;
 
            }
        }

        if (viewNum == 0 || viewNum == 4)
        {
            if (Input.touchCount == 1)
            {
                Touch touch = Input.GetTouch(0);

                if (IsTouchOverUIElement(touch))
                    return; // Ignore input if touching UI elements

                if (touch.phase == TouchPhase.Moved)
                {
                    float xyDistance = distance * Mathf.Sin(theta);

                    float swipeSpeedX = touch.deltaPosition.x * moveSpeed / Time.deltaTime;
                    float newAngle = Mathf.Clamp(swipeSpeedX * 0.0003f / xyDistance, -0.06f, 0.06f);
                    currentAngle -= newAngle;

                    if (currentAngle > 2 * Mathf.PI) currentAngle -= 2 * Mathf.PI;
                    else if (currentAngle < 0) currentAngle += 2 * Mathf.PI;

                    float swipeSpeedY = touch.deltaPosition.y * moveSpeed / Time.deltaTime;
                    float newTheta = Mathf.Clamp(swipeSpeedY * 0.0003f / distance, -0.06f, 0.06f);
                    theta += newTheta;

                    theta = Mathf.Clamp(theta, 0.001f, Mathf.PI - 0.001f);
                }
            }
        }
    }

    // ---- Two-finger double tap: reset the view ----
    // A tap is two fingers down and up again quickly without moving much;
    // two taps close together reset the view, as the camera menu's Reset.
    private const float TapMaxSeconds = 0.35f;
    private const float DoubleTapGapSeconds = 0.45f;
    private bool tapTracking, tapSpoiled;
    private float tapStart, lastTapEnd = -10f;
    private Vector2 tapStart1, tapStart2;

    private void DetectTwoFingerDoubleTap()
    {
        int count = Input.touchCount;
        if (count == 0)
        {
            if (tapTracking && !tapSpoiled && Time.unscaledTime - tapStart <= TapMaxSeconds)
            {
                if (Time.unscaledTime - lastTapEnd <= DoubleTapGapSeconds)
                {
                    lastTapEnd = -10f;
                    StopLooping();
                }
                else lastTapEnd = Time.unscaledTime;
            }
            tapTracking = false;
            return;
        }

        if (count > 2 || VirtueCore.Shared.CreditsView.IsOpen) { tapSpoiled = true; return; }
        if (count != 2) return;

        Touch t1 = Input.GetTouch(0), t2 = Input.GetTouch(1);
        if (!tapTracking)
        {
            // Only a fresh pair (from no fingers down, or one just placed).
            tapTracking = true;
            tapSpoiled = IsTouchOverUIElement(t1) || IsTouchOverUIElement(t2);
            tapStart = Time.unscaledTime;
            tapStart1 = t1.position;
            tapStart2 = t2.position;
            return;
        }

        float slop = Mathf.Max(30f, (Screen.dpi > 0f ? Screen.dpi : 400f) * 0.12f);
        if ((t1.position - tapStart1).magnitude > slop || (t2.position - tapStart2).magnitude > slop)
            tapSpoiled = true;
    }

    // Moves the pivot (and so the camera) so the scene follows a drag of
    // `pixels` on screen, at the pivot's depth (as Desktop's pan).
    private void Pan(Vector2 pixels)
    {
        if (pixels.sqrMagnitude <= 0f) return;
        float perPixel = mainCamera.orthographic
            ? 2f * mainCamera.orthographicSize / Mathf.Max(1, Screen.height)
            : 2f * distance * Mathf.Tan(mainCamera.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1, Screen.height);
        Transform cam = mainCamera.transform;
        pivot -= (cam.right * pixels.x + cam.up * pixels.y) * perPixel;
    }

    // Touches that began on a menu or in an open window. They stay the UI's
    // until lifted: a swipe up from the Menu label leaves the label on its
    // way, and used to swing the camera down (below a hall's floor) from
    // there on.
    private readonly HashSet<int> uiTouches = new HashSet<int>();

    private void TrackUITouches()
    {
        if (Input.touchCount == 0)
        {
            uiTouches.Clear();
            return;
        }
        for (int i = 0; i < Input.touchCount; i++)
        {
            Touch touch = Input.GetTouch(i);
            if (touch.phase != TouchPhase.Began) continue;
            uiTouches.Remove(touch.fingerId);
            if (VirtueCore.Shared.FileBrowser.IsOpen || VirtueCore.Shared.CreditsView.IsOpen || IsTouchOverUIElement(touch)
                || StartsMenuSwipe(touch.position))
                uiTouches.Add(touch.fingerId);
        }
    }

    // A touch that may become the menu swipe is the menu's too: on the logo,
    // the scene arrows above it and the "Menu" hint, and in the gaps between
    // them (PauseMenu.InSwipeArea).
    private PauseMenu menuForSwipes;

    private bool StartsMenuSwipe(Vector2 position)
    {
        if (menuForSwipes == null) menuForSwipes = FindAnyObjectByType<PauseMenu>(FindObjectsInactive.Include);
        return menuForSwipes != null && menuForSwipes.InSwipeArea(position);
    }

    // Raises an orbiting camera to at least this height (metres), for models
    // with a floor: from below it there's only concrete to see.
    public void KeepAbove(float height)
    {
        if (inTour || (viewNum != 0 && viewNum != 4) || distance <= 0f) return;
        float lowest = Mathf.Acos(Mathf.Clamp((height - pivot.y) / distance, -1f, 1f));
        if (theta > lowest) theta = Mathf.Max(lowest, 0.001f);
    }

    bool IsTouchOverUIElement(Touch touch)
    {
        if (uiTouches.Contains(touch.fingerId)) return true;

        PointerEventData eventData = new PointerEventData(EventSystem.current)
        {
            position = touch.position
        };

        List<RaycastResult> results = new List<RaycastResult>();
        EventSystem.current.RaycastAll(eventData, results);

        foreach (RaycastResult result in results)
        {
            if (result.gameObject.CompareTag("UIBlockInput")) // Check for a specific tag
            {
                return true; // Touch is over a tagged UI element
            }
        }

        return false;
    }

    public void StopLooping()
    {
        mainCamera.transform.position = new Vector3(0f, 0f, 0f);
        mainCamera.orthographic = false;
        orthoView = false;
        viewNum = 0;
        theta = Mathf.PI / 2f;
        currentAngle = 0f;
        distance = 14f;
        pivot = Vector3.zero;
        player.transform.position = new Vector3(distance, 0f, 0f);
        mainCamera.transform.position = new Vector3(distance, 0f, 0f);
    }

    public void Looping()
    {
        mainCamera.transform.position = new Vector3(0f, 0f, 0f);
        viewNum = 4;
        mainCamera.orthographic = false;
        orthoView = false;
        theta = Mathf.PI / 2f;
        currentAngle = 0f;
        distance = 14f;
        pivot = Vector3.zero;
        player.transform.position = new Vector3(distance, 0f, 0f);
        mainCamera.transform.position = new Vector3(distance, 0f, 0f);
    }

    public void FrontView()
    {
        player.transform.position = new Vector3(distance, 0f, 0f);
  
        mainCamera.orthographic = true;
        viewNum = 1;
        viewFlipped = false;
        orthoView = true;
    }

    public void SideView()
    {
        player.transform.position = new Vector3(0f, 0f, distance);

        mainCamera.orthographic = true;
        viewNum = 2;
        viewFlipped = false;
        orthoView = true;
    }

    public void TopView()
    {
        player.transform.position = new Vector3(0f, distance, 0f);

        mainCamera.orthographic = true;
        viewNum = 3;
        viewFlipped = false;
        orthoView = true;
    }

    // The camera menu's one view button (as Desktop's): Front, Back, Side,
    // Other Side, Top, Bottom, then back to perspective, each press the
    // next. Its caption names what the next press gives.
    public void CycleView()
    {
        if (viewNum == 0)
        {
            hasPerspectivePose = true;
            perspectiveTheta = theta;
            perspectiveAngle = currentAngle;
            perspectiveDistance = distance;
        }
        if (viewNum >= 1 && viewNum <= 3 && !viewFlipped) viewFlipped = true;
        else if (viewNum == 1) SideView();
        else if (viewNum == 2) TopView();
        else if (viewNum == 3) PerspectiveView();
        else FrontView();
    }

    public string ViewCaption =>
        viewNum == 1 ? (viewFlipped ? "Side View" : "Back View") :
        viewNum == 2 ? (viewFlipped ? "Top View" : "Other Side") :
        viewNum == 3 ? (viewFlipped ? "Perspective" : "Bottom View") : "Front View";

    // Where the orbit was in perspective when the view button last took it
    // out of perspective, to go back to at the end of the cycle.
    private bool hasPerspectivePose;
    private float perspectiveTheta, perspectiveAngle, perspectiveDistance;

    // Perspective again: back to the orbit it last had in perspective (see
    // CycleView). Without one, orbiting from where the view left the camera
    // (the top view eased just off the pole, where orbiting has no direction).
    public void PerspectiveView()
    {
        if (hasPerspectivePose)
        {
            theta = perspectiveTheta;
            currentAngle = perspectiveAngle;
            distance = perspectiveDistance;
        }
        else
        {
            Vector3 p = player.transform.position - pivot;
            float d = Mathf.Max(p.magnitude, 1e-4f);
            theta = Mathf.Clamp(Mathf.Acos(Mathf.Clamp(p.y / d, -1f, 1f)), 0.05f, Mathf.PI - 0.05f);
            currentAngle = Mathf.Atan2(p.z, p.x);
            if (currentAngle < 0f) currentAngle += 2f * Mathf.PI;
        }
        mainCamera.orthographic = false;
        orthoView = false;
        viewNum = 0;
        viewFlipped = false;
    }

}
