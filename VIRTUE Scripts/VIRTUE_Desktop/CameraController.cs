using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using VirtueCore.Tours;
using VirtueCore.Shared;

public class CameraController : MonoBehaviour
{
    public Transform target;

    public Vector3 offset;

    public bool useOffsetValues;

    public float rotateSpeed;

    public Transform pivot;
    private bool looping = false;

    public float maxViewAngle;
    public float minViewAngle;
    public PauseMenu pauseMenu;
    private bool isPaused;
    public Camera mainCamera;
    private bool orthoView = false;

    private float sensitivity = 1f;
    [SerializeField] private float gamepadTurnDegreesPerSecond = 90f;
    [SerializeField] private float gamepadTiltDegreesPerSecond = 45f;
    private float distance = 14f;

    private bool inTour = false;
    public float targetMoveDuration = 1.0f;
    private int activeCoroutines = 0;
    private Vector3 focusPosition;
    public bool isMoving = false;

    // Front/Side/Top view: camera sits directly at target's position and
    // holds a fixed look direction, bypassing the orbit offset/LookAt(target)
    // logic below entirely (that logic also resets target to the origin
    // every frame while looping, which fights a panned position).
    private bool axisLocked = false;
    private Vector3 lockedForward = Vector3.forward;
    private Vector3 lockedUp = Vector3.up;

    public void SetAxisLock(Vector3 forward, Vector3 upwards)
    {
        axisLocked = true;
        lockedForward = forward;
        lockedUp = upwards;
    }

    public void ClearAxisLock()
    {
        axisLocked = false;
    }

    // ---- Returning from a tour ----
    // A tour takes over where the camera looks (and turns off loop/ortho
    // modes), so how the camera was set up is saved when the tour starts and
    // put back when it ends.
    private struct TourReturnState
    {
        public bool looping;
        public bool orthoView;
        public bool orthographic;
        public bool axisLocked;
        public Vector3 lockedForward;
        public Vector3 lockedUp;
        public Quaternion pivotLocalRotation;
    }

    private TourReturnState? tourReturnState;

    public void CaptureTourReturnState()
    {
        tourReturnState = new TourReturnState
        {
            looping = looping,
            orthoView = orthoView,
            orthographic = mainCamera != null && mainCamera.orthographic,
            axisLocked = axisLocked,
            lockedForward = lockedForward,
            lockedUp = lockedUp,
            pivotLocalRotation = pivot.localRotation
        };
    }

    public void RestoreTourReturnState()
    {
        // The only coroutine here is the tour's SmoothMoveFocus.
        StopAllCoroutines();
        focusCoroutine = null;
        activeCoroutines = 0;
        isMoving = false;
        inTour = false;
        tourRotationActive = false;
        tourRotationProgress = 1f;

        if (!tourReturnState.HasValue)
            return;

        TourReturnState state = tourReturnState.Value;
        tourReturnState = null;

        looping = state.looping;
        orthoView = state.orthoView;
        if (mainCamera != null) mainCamera.orthographic = state.orthographic;
        axisLocked = state.axisLocked;
        lockedForward = state.lockedForward;
        lockedUp = state.lockedUp;
        pivot.localRotation = state.pivotLocalRotation;
    }

    // A world's scene without a camera (VirtueCore.Tours.WorldTour): the
    // user's controls back, looking the way the camera looks now.
    public void ReleaseToFree()
    {
        if (focusCoroutine != null) { StopCoroutine(focusCoroutine); focusCoroutine = null; }
        isMoving = false;
        Vector3 f = transform.forward;
        Vector3 flat = new Vector3(f.x, 0f, f.z);
        if (flat.sqrMagnitude < 1e-8f) flat = target.forward;
        float pitch = Mathf.Clamp(Mathf.Atan2(-f.y, flat.magnitude) * Mathf.Rad2Deg, minViewAngle, maxViewAngle);
        target.rotation = Quaternion.LookRotation(flat.normalized);
        pivot.localRotation = Quaternion.Euler(pitch, 0f, 0f);
        inTour = false;
        tourRotationActive = false;
        tourRotationProgress = 1f;
        looping = false;
        axisLocked = false;
        if (mainCamera != null) mainCamera.orthographic = false;
    }

    public Vector3 FocusPosition => focusPosition;

    // During a tour the camera's rotation is driven from here rather than by
    // re-aiming at the focus every frame: it turns smoothly from where it
    // was looking to where it will look from the end position. Re-aiming
    // every frame made the view swing sharply whenever the camera passed
    // near the focus point or near the vertical axis through it.
    private bool tourRotationActive = false;
    private Quaternion tourRotationStart;
    private Quaternion tourRotationEnd;
    private float tourRotationProgress = 1f;

    public void MoveTargetTo(Vector3 worldPosition)
    {
        MoveTargetTo(worldPosition, targetMoveDuration, target.position);
    }

    // Moves the focus to worldPosition over `duration` seconds, while the
    // camera (on its way to endCameraPosition) turns to face it.
    public void MoveTargetTo(Vector3 worldPosition, float duration, Vector3 endCameraPosition)
    {
        if (!inTour)
        {
            mainCamera.orthographic = false;
            looping = false;
            axisLocked = false;
        }

        // A newer move (the user skipping to another tour scene mid-flight)
        // replaces this one; it sets off from the focus and rotation the
        // camera has reached, so the redirect is smooth.
        if (focusCoroutine != null) StopCoroutine(focusCoroutine);
        focusCoroutine = StartCoroutine(SmoothMoveFocus(worldPosition, duration, endCameraPosition));
    }

    // Points the camera straight at worldPosition from cameraPosition with
    // no transition (the first scene of a tour).
    public void SnapTargetTo(Vector3 worldPosition, Vector3 cameraPosition)
    {
        if (focusCoroutine != null) { StopCoroutine(focusCoroutine); focusCoroutine = null; }

        if (!inTour)
        {
            mainCamera.orthographic = false;
            looping = false;
            axisLocked = false;
        }

        focusPosition = worldPosition;
        tourRotationEnd = TourMotion.LookRotation(cameraPosition, worldPosition, transform.rotation);
        tourRotationStart = tourRotationEnd;
        tourRotationProgress = 1f;
        tourRotationActive = true;
        inTour = true;
        isMoving = false;
        transform.rotation = tourRotationEnd;
    }

    private Coroutine focusCoroutine;

    // A tour scene's projection: orthographic (with the given size) once the
    // camera has arrived at a scene that asks for it, perspective otherwise.
    // Leaving the tour puts back the user's own projection.
    public void SetTourProjection(bool orthographic, float size)
    {
        if (mainCamera == null) return;
        mainCamera.orthographic = orthographic;
        if (orthographic)
            mainCamera.orthographicSize = size;
    }

    private IEnumerator SmoothMoveFocus(Vector3 destination, float duration, Vector3 endCameraPosition)
    {
        isMoving = true;

        Vector3 startPos = focusPosition;
        tourRotationStart = transform.rotation;
        tourRotationEnd = TourMotion.LookRotation(endCameraPosition, destination, tourRotationStart);
        tourRotationProgress = 0f;
        tourRotationActive = true;
        inTour = true;

        float elapsed = 0f;
        while (elapsed < duration)
        {
            elapsed += Time.deltaTime;
            float eased = TourMotion.Ease(duration > 0f ? elapsed / duration : 1f);

            focusPosition = Vector3.Lerp(startPos, destination, eased);
            tourRotationProgress = eased;
            yield return null;
        }

        focusPosition = destination;
        tourRotationProgress = 1f;
        isMoving = false;
        focusCoroutine = null;
    }


    // Start is called before the first frame update
    void Start()
    {

        if (!useOffsetValues)
        {
            offset = target.position - transform.position;
        }
        pivot.transform.position = target.transform.position;
        pivot.transform.parent = target.transform;

        // The camera rig lives in render space and moves with each floating-
        // origin recenter (WorldOrigin), as does the focus point.
        WorldOrigin.AddRig(target);
        WorldOrigin.AddRig(transform);
        WorldOrigin.Shifted += OnOriginShifted;
    }

    private void OnDestroy()
    {
        WorldOrigin.Shifted -= OnOriginShifted;
    }

    private void OnOriginShifted(Vector3 delta)
    {
        focusPosition -= delta;
    }

    // Update is called once per frame
    void Update()
    {
        if (Cursor.lockState == CursorLockMode.None)
            isPaused = true;
        else
            isPaused = false;

        if (axisLocked)
        {
            transform.position = target.position;
            transform.rotation = Quaternion.LookRotation(lockedForward, lockedUp);

            if (orthoView)
            {
                mainCamera.orthographicSize = distance / 3f;
            }
            return;
        }

        string[] texts = Input.GetJoystickNames();
        for (int i = 0; i < texts.Length; i++)
        {
            if (!string.IsNullOrEmpty(texts[i]))
            {
                sensitivity = 0.1f;
            }
        }
        float horizontal = Input.GetAxis("Mouse X") * rotateSpeed * sensitivity;
        float vertical = Input.GetAxis("Mouse Y") * rotateSpeed * sensitivity;
        // Gamepad, as the VR edition's right thumbstick: left/right turns (up/down
        // moves vertically, in PlayerController). The d-pad's up/down tilts the
        // view, which the VR edition leaves to the headset.
        horizontal += Input.GetAxis("Gamepad Right X") * gamepadTurnDegreesPerSecond * Time.deltaTime;
        vertical += Input.GetAxis("Gamepad Dpad Y") * gamepadTiltDegreesPerSecond * Time.deltaTime;
        // The tilt is kept as an angle and clamped before it's applied. (It
        // used to be read back from the pivot's world Euler angles and
        // clamped after turning: a turn past straight up or down flips those
        // angles, so the clamp could swing the view the wrong way -- tilting
        // up would start tilting back down.)
        float pitch = pivot.localEulerAngles.x;
        if (pitch > 180f) pitch -= 360f;
        if (!isPaused && !looping && !inTour)
        {
            pitch -= vertical;
            target.Rotate(0, horizontal, 0);
        }
        pitch = Mathf.Clamp(pitch, minViewAngle, maxViewAngle);
        pivot.localRotation = Quaternion.Euler(pitch, 0f, 0f);

        float desiredYAngle = target.eulerAngles.y;
        float desiredXAngle = pitch;

        Quaternion rotation = Quaternion.Euler(desiredXAngle, desiredYAngle, 0);
        Vector3 toTarget = rotation * offset;
        transform.position = target.position - toTarget;

        if (transform.position.y < target.position.y - 0.5f)
        {
            transform.position = new Vector3(transform.position.x, target.position.y - 0.5f, transform.position.z);
            toTarget = target.position - transform.position;
        }
        if (looping == true)
        {
            target.transform.position = WorldOrigin.ToRender(Vector3.zero);
            toTarget = target.position - transform.position;
        }
        // Aim along the offset itself rather than LookAt(target): the camera
        // sits only ~1 cm from the target, and subtracting two world
        // positions that close loses precision far from the origin (out
        // along a collider ring), which made turning move in visible steps.
        if (!inTour)
            transform.rotation = Quaternion.LookRotation(toTarget);
        else if (tourRotationActive)
            transform.rotation = Quaternion.Slerp(tourRotationStart, tourRotationEnd, tourRotationProgress);
        else
            transform.LookAt(focusPosition);

        // A tour sizes its own orthographic scenes (SetTourProjection).
        if (orthoView && !inTour)
        {
            mainCamera.orthographicSize = distance / 3f;
        }

    }

    public void ChangeDist(string newValue)
    {
        try
        {
            distance = Mathf.Abs(float.Parse(newValue));
        }
        catch
        {
            distance = 14f;
        }
        
        if (distance < 0.2f)
        {
            distance = 0.2f;
        }

    }

    public void StopLooping()
    {
        if (mainCamera != null)
        {
            mainCamera.orthographic = false; 
        }
        if (looping)
        {
            if (!useOffsetValues)
            {
                offset = target.position - transform.position;
            }

        }
        orthoView = false;
        looping = false;

        target.transform.position = WorldOrigin.ToRender(Vector3.zero);
        // Reset pivot rotation
        pivot.localRotation = Quaternion.identity;

        // Reset camera offset
        transform.position = target.position - offset;
        transform.LookAt(target);
    }

    public void Looping()
    {
        orthoView = false;
        looping = true;
        if (mainCamera != null)
        {
            mainCamera.orthographic = false; 
        }
    }

    public void SwitchToOrthographic()
    {
        looping = true;
        orthoView = true;
        if (mainCamera != null)
        {
            mainCamera.orthographic = true; // Enable orthographic mode
        }
    }

    public void Sensitivity(float newValue)
    {
        sensitivity = newValue;
        sliderSensitivity = newValue;
    }

    // As the slider set it (a gamepad lowers `sensitivity` for its sticks).
    private float sliderSensitivity = 1f;

    // The Sensitivity slider's value (Orbit Mouse turns by it too).
    public float LookSensitivity => sliderSensitivity;
    public bool InTour => inTour;

}
