using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI; // For Unity's UI Text class
using VirtueCore.Tours;
using VirtueCore.Shared;

public class PlayerController : MonoBehaviour
{
    public GameObject platform;
    private float moveSpeed = 4f;
    private Vector3 moveDirection;
    private Vector3 verticalVelocity; // Gravity and jumping control
    private float lastGroundedTime = -1f;
    private const float CoyoteTime = 0.12f;
    private bool looping = false;
    public CharacterController controller;
    public GameObject player;
    private float omega = 0.2f;
    // The Radius slider's value is scaled by this before use, so its 0.1-30
    // range covers twice the distance (0.2-60) without touching the scene.
    private const float radiusScale = 2f;
    private float radius = 8f * radiusScale;
    private float height = 3f;
    private float currentAngle = 0f;

    public UnityEngine.UI.Text gravText;
    private float gravityStrength = -20f; // Gravity strength
    private float jumpStrength = 10f; // Jump force
    private bool applyGravity = false; // Gravity toggled by default

    // New variables to control jump state and ledge detection
    private bool isGroundedLastFrame = false;  // Tracks last grounded state
    private bool hasJumped = false; // To prevent toggling grounded state prematurely
    private int notGroundedFrames = 0; // Count frames player has been in the air
    private int ledgeFallThreshold = 10; // Number of frames to wait before detecting ledge fall

    private float distance = 14f;

    private int viewNum = 0;

    public bool isMoving = false;

    // Pan offset within the current ortho view's plane (reset whenever a
    // Front/Side/Top view button is pressed, so each view starts centered).
    private float panHorizontal = 0f;
    private float panVertical = 0f;
    private float panSpeed = 5f;
    private float zoomSpeed = 5f;
    private CameraController cameraController;

    // Whether the current Front/Side/Top view is looking from the opposite
    // side (e.g. Top becomes bottom-up). Reset to false whenever a view
    // button is pressed; toggled by FlipView().
    private bool viewFlipped = false;

    // Start is called before the first frame update
    void Start()
    {
        controller = GetComponent<CharacterController>();
        cameraController = FindAnyObjectByType<CameraController>();
        // The player lives in render space and moves with each floating-origin
        // recenter (WorldOrigin); positions it is given from files, presets
        // or saved settings are data space and go through ToRender.
        WorldOrigin.AddRig(player.transform);

        // The scene's starting pose, in front of the detector: where a
        // restored free camera that can't see the model goes back to.
        defaultPosition = WorldOrigin.ToWorld(player.transform.position);
        defaultRotation = player.transform.rotation;

        SavedSettings.Register(this, SaveSettings);
        StartCoroutine(RestoreSettings());
    }

    private Vector3 defaultPosition;
    private Quaternion defaultRotation;

    // ---- Saved settings ----
    // Where the camera was, which way it was looking, and its mode (free,
    // with or without gravity; Front/Side/Top view, with their zoom, pan
    // and flip; or circling) are remembered between launches.
    private const string ViewKey = "camera.view";
    private const string PositionKey = "camera.position";
    private const string RotationKey = "camera.rotation";
    private const string PitchKey = "camera.pitch";
    private const string GravityKey = "camera.gravity";
    private const string DistanceKey = "camera.viewDistance";
    private const string PanHorizontalKey = "camera.panHorizontal";
    private const string PanVerticalKey = "camera.panVertical";
    private const string FlippedKey = "camera.viewFlipped";
    private const string AngleKey = "camera.circleAngle";

    // Until the saved camera is back, so the default isn't recorded over it.
    private bool restoringSettings = true;

    private void SaveSettings()
    {
        // viewNum 5 is a tour's camera move.
        if (restoringSettings || isMoving || viewNum > 4) return;

        SavedSettings.SetInt(ViewKey, viewNum);
        SavedSettings.SetVector3(PositionKey, WorldOrigin.ToWorld(player.transform.position));
        SavedSettings.SetQuaternion(RotationKey, player.transform.rotation);
        if (cameraController != null && cameraController.pivot != null)
            SavedSettings.SetQuaternion(PitchKey, cameraController.pivot.localRotation);
        SavedSettings.SetBool(GravityKey, applyGravity);
        SavedSettings.SetFloat(DistanceKey, distance);
        SavedSettings.SetFloat(PanHorizontalKey, panHorizontal);
        SavedSettings.SetFloat(PanVerticalKey, panVertical);
        SavedSettings.SetBool(FlippedKey, viewFlipped);
        SavedSettings.SetFloat(AngleKey, currentAngle);
    }

    private IEnumerator RestoreSettings()
    {
        // One frame first, so CameraController.Start has set up its pivot.
        yield return null;

        if (SavedSettings.Has(ViewKey))
        {
            ApplySavedSettings();
            if (viewNum == 0) StartCoroutine(CheckRestoredView());
        }

        restoringSettings = false;
    }

    // A restored free camera can end up somewhere that shows nothing (e.g.
    // past the detector, looking away from it), which looks like a black
    // screen at startup. Once the model has loaded, if no part of it is in
    // the camera's view (as it is then -- turning toward the model in the
    // meantime counts), the camera goes back to the scene's starting pose.
    // Skipped if a tour is running, the view mode has changed, or there is
    // no visible model to look at.
    private IEnumerator CheckRestoredView()
    {
        ComponentMaker maker = FindAnyObjectByType<ComponentMaker>();
        if (maker == null) yield break;

        // Wait for the model (up to 20 s), then a few frames so the camera
        // has followed the player.
        float waited = 0f;
        yield return null;
        while ((maker.loadingModel || maker.ActiveModel == null) && waited < 20f)
        {
            waited += Time.unscaledDeltaTime;
            yield return null;
        }
        for (int i = 0; i < 3; i++) yield return null;

        GameObject model = maker.ActiveModel;
        if (model == null || !model.activeInHierarchy || SavedSettings.Suspended || viewNum != 0) yield break;

        Camera cam = Camera.main;
        if (cam == null) yield break;

        Renderer[] renderers = model.GetComponentsInChildren<Renderer>();
        if (renderers.Length == 0) yield break;

        Plane[] planes = GeometryUtility.CalculateFrustumPlanes(cam);
        foreach (Renderer r in renderers)
        {
            if (r.enabled && GeometryUtility.TestPlanesAABB(planes, r.bounds))
                yield break; // part of the model is in view
        }

        Debug.Log("Saved camera showed none of the model; starting from the default view.");
        controller.enabled = false;
        player.transform.position = WorldOrigin.ToRender(defaultPosition);
        player.transform.rotation = defaultRotation;
        if (cameraController != null && cameraController.pivot != null)
            cameraController.pivot.localRotation = Quaternion.identity;
        verticalVelocity = Vector3.zero;
        controller.enabled = true;
    }

    // Puts the camera back the way the matching menu buttons would.
    private void ApplySavedSettings()
    {
        int view = SavedSettings.GetInt(ViewKey, 0);
        if (view < 0 || view > 4) view = 0;

        controller.enabled = false;
        if (SavedSettings.TryGetVector3(PositionKey, out Vector3 position))
            player.transform.position = WorldOrigin.ToRender(position);
        if (SavedSettings.TryGetQuaternion(RotationKey, out Quaternion rotation))
            player.transform.rotation = rotation;
        if (cameraController != null && cameraController.pivot != null &&
            SavedSettings.TryGetQuaternion(PitchKey, out Quaternion pitch))
            cameraController.pivot.localRotation = pitch;

        distance = SavedSettings.GetFloat(DistanceKey, distance);
        if (Mathf.Abs(distance) < 0.2f) distance = 0.2f;
        cameraController?.ChangeDist(distance.ToString());

        switch (view)
        {
            case 1:
            case 2:
            case 3:
                cameraController?.SwitchToOrthographic();
                if (view == 1) FrontView();
                else if (view == 2) SideView();
                else TopView();
                panHorizontal = SavedSettings.GetFloat(PanHorizontalKey, 0f);
                panVertical = SavedSettings.GetFloat(PanVerticalKey, 0f);
                if (SavedSettings.GetBool(FlippedKey, false)) FlipView();
                break;

            case 4:
                cameraController?.Looping();
                FindAnyObjectByType<ComponentMaker>()?.OffColliders();
                Looping();
                currentAngle = SavedSettings.GetFloat(AngleKey, 0f);
                break;

            default:
                // (Gravity is the platformer levels' only: see MatchGravityToModel.)
                if (SavedSettings.GetBool(GravityKey, false) && !applyGravity && GravityWanted != null && GravityWanted())
                {
                    applyGravity = true;
                    platform.SetActive(true);
                    gravText.text = "Disable Gravity";
                }
                break;
        }

        verticalVelocity = Vector3.zero;
        controller.enabled = true;
    }

    // ---- Returning from a tour ----
    // A tour flies the player to each scene's camera position (and switches
    // off normal movement), so where the user was and how they were moving
    // is saved when the tour starts and put back when it ends.
    private struct TourReturnState
    {
        public Vector3 position;
        public Quaternion rotation;
        public int viewNum;
        public bool looping;
        public bool applyGravity;
        public bool platformActive;
        public bool controllerEnabled;
        public float distance;
        public float panHorizontal;
        public float panVertical;
        public bool viewFlipped;
        public float currentAngle;
    }

    private TourReturnState? tourReturnState;

    public void CaptureTourReturnState()
    {
        tourReturnState = new TourReturnState
        {
            position = WorldOrigin.ToWorld(player.transform.position),   // (data space)
            rotation = player.transform.rotation,
            viewNum = viewNum,
            looping = looping,
            applyGravity = applyGravity,
            platformActive = platform.activeSelf,
            controllerEnabled = controller.enabled,
            distance = distance,
            panHorizontal = panHorizontal,
            panVertical = panVertical,
            viewFlipped = viewFlipped,
            currentAngle = currentAngle
        };
    }

    public void RestoreTourReturnState()
    {
        // The only coroutine here is the tour's MovePlayerTo flight.
        StopAllCoroutines();
        moveCoroutine = null;
        isMoving = false;

        if (!tourReturnState.HasValue)
            return;

        TourReturnState state = tourReturnState.Value;
        tourReturnState = null;

        // The CharacterController has to be off while the transform is set
        // directly, or it can snap the player back (see ResetPosition).
        controller.enabled = false;
        player.transform.position = WorldOrigin.ToRender(state.position);
        player.transform.rotation = state.rotation;

        viewNum = state.viewNum;
        looping = state.looping;
        applyGravity = state.applyGravity;
        platform.SetActive(state.platformActive);
        gravText.text = applyGravity ? "Disable Gravity" : "Enable Gravity";
        distance = state.distance;
        panHorizontal = state.panHorizontal;
        panVertical = state.panVertical;
        viewFlipped = state.viewFlipped;
        currentAngle = state.currentAngle;
        verticalVelocity = Vector3.zero;

        controller.enabled = state.controllerEnabled;
    }

    private Coroutine moveCoroutine;

    // Flies the player to targetPosition. A newer call (the user skipping to
    // another tour scene mid-flight) replaces this one and sets off from
    // wherever the player has got to.
    public void MovePlayerTo(Vector3 targetPosition, float duration = 1.0f)
    {
        if (moveCoroutine != null) StopCoroutine(moveCoroutine);
        moveCoroutine = StartCoroutine(MovePlayerToCoroutine(targetPosition, duration));
    }

    // Puts the player straight at targetPosition with no flight (the first
    // scene of a tour), in the same tour movement mode MovePlayerTo uses.
    public void TeleportPlayerTo(Vector3 targetPosition)
    {
        if (moveCoroutine != null) { StopCoroutine(moveCoroutine); moveCoroutine = null; }

        viewNum = 5;
        cameraController?.ClearAxisLock();
        controller.enabled = false;
        applyGravity = false;
        player.transform.position = targetPosition;
        isMoving = false;
    }

    // A world's scene without a camera (VirtueCore.Tours.WorldTour): free
    // flying from where the camera is, as the Perspective view (gravity off,
    // as a tour's moves leave it).
    public void FreeHere()
    {
        if (moveCoroutine != null) { StopCoroutine(moveCoroutine); moveCoroutine = null; }
        isMoving = false;
        viewNum = 0;
        viewFlipped = false;
        panHorizontal = 0f;
        panVertical = 0f;
        controller.enabled = true;
    }

    private IEnumerator MovePlayerToCoroutine(Vector3 targetPosition, float duration)
    {
        isMoving = true;
        viewNum = 5;
        cameraController?.ClearAxisLock();
        // Disable normal movement
        controller.enabled = false;
        int previousView = viewNum;
                       
        applyGravity = false;
  
        Vector3 startPosition = player.transform.position;
        float elapsed = 0f;

        while (elapsed < duration)
        {
            elapsed += Time.deltaTime;
            float t = Mathf.Clamp01(elapsed / duration);

            // Eased (not linear), matching CameraController's focus/rotation
            // transition, so the move starts and stops gently.
            player.transform.position = Vector3.Lerp(startPosition, targetPosition, TourMotion.Ease(t));

            yield return null;
        }

        // Snap to final position
        player.transform.position = targetPosition;

        isMoving = false;
        moveCoroutine = null;
    }



    // Update is called once per frame
    // Longest step gravity walking takes at once: a hitch (a dragged
    // window, switching apps) otherwise makes one huge fall or jump.
    private const float MaxGravityStep = 1f / 30f;

    // Moving platforms: what the player stands on while walking with gravity
    // (an animated object, solid while a platformer level is played,
    // VirtueCore.Events.EventColliders) carries the player as it moves and
    // turns. The player's place on it is kept in its own frame (ridden,
    // riddenLocal) and followed each frame before walking; a still part
    // changes nothing. groundHit: what the last Move stood on.
    private Transform ridden, groundHit;
    private Vector3 riddenLocal;
    private Quaternion riddenRotation;

    private void OnControllerColliderHit(ControllerColliderHit hit)
    {
        if (hit.normal.y > 0.5f && hit.collider != null) groundHit = hit.collider.transform;
    }

    private void RidePlatform()
    {
        if (ridden == null || !ridden.gameObject.activeInHierarchy || !controller.isGrounded) { ridden = null; return; }
        Vector3 delta = ridden.TransformPoint(riddenLocal) - player.transform.position;
        float yaw = (ridden.rotation * Quaternion.Inverse(riddenRotation)).eulerAngles.y;
        if (delta.sqrMagnitude > 0f) controller.Move(delta);
        if (yaw != 0f) player.transform.Rotate(0f, yaw, 0f, Space.World);
    }

    private void KeepPlatform()
    {
        ridden = applyGravity && controller.isGrounded ? groundHit : null;
        if (ridden != null)
        {
            riddenLocal = ridden.InverseTransformPoint(player.transform.position);
            riddenRotation = ridden.rotation;
        }
    }

    void Update()
    {
        // A file browser is open: keys are for its search box, not movement.
        // The circling view uses no keys and must carry on: CameraController
        // counts on it to place the camera every frame, and without it the
        // camera drops to the origin.
        if (VirtueCore.Shared.FileBrowser.IsOpen && viewNum != 4) return;

        if (viewNum == 0)
        {
            float dt = applyGravity ? Mathf.Min(Time.deltaTime, MaxGravityStep) : Time.deltaTime;
            // Gravity and jumping logic
            if (applyGravity)
            {
                RidePlatform();

                // Base movement logic
                moveDirection = (transform.forward * Input.GetAxis("Vertical")) +
                                (transform.right * Input.GetAxis("Horizontal"));

                if (moveDirection.magnitude > 1)
                    moveDirection = moveDirection.normalized * moveSpeed;
                else
                    moveDirection *= moveSpeed;

                // Check for ground state and toggle hasJumped
                if (controller.isGrounded)
                {
                    lastGroundedTime = Time.time;
                    // Reset vertical velocity and jump state when grounded
                    if (!isGroundedLastFrame)
                    {
                        verticalVelocity.y = 0; // Reset vertical velocity when grounded
                        hasJumped = false; // Allow jumping again after landing
                        notGroundedFrames = 0; // Reset the "not grounded" frame counter
                    }

                    // If the jump button is pressed and player is grounded, jump
                    if (Input.GetButton("Jump") && !hasJumped)
                    {
                        verticalVelocity.y = jumpStrength;
                        hasJumped = true; // Set flag to prevent re-jumping too soon
                        notGroundedFrames = 0; // Reset the "not grounded" frame counter immediately when jumping
                    }
                }
                else
                {
                    // Apply gravity over time
                    verticalVelocity.y += gravityStrength * dt;

                    // Increment the counter when the player is not grounded
                    notGroundedFrames++;

                    // Check if the player has fallen off a ledge after staying airborne for several frames
                    if (notGroundedFrames >= ledgeFallThreshold && !hasJumped)
                    {
                        // Trigger falling off ledge behavior
                        HandleLedgeFall();
                    }

                    // No jumping in mid-air: only just after walking off an
                    // edge (a moment's grace, so a jump at the edge still counts).
                    if (Input.GetButton("Jump") && !hasJumped && Time.time - lastGroundedTime <= CoyoteTime)
                    {
                        verticalVelocity.y = jumpStrength;
                        hasJumped = true; // Set flag to prevent re-jumping too soon
                    }
                }

                // Teleport if falling below y = -10
                if (WorldOrigin.ToWorld(player.transform.position).y < -10)
                {
                    ResetPosition();
                }
            }
            else
            {
                // A gamepad works like the VR edition's thumbsticks: the left stick
                // moves and strafes (the Horizontal/Vertical joystick axes), the
                // right stick's up/down moves straight up/down (its left/right
                // turns, in CameraController).
                moveDirection = (transform.forward * Input.GetAxis("Vertical")) + (transform.right * Input.GetAxis("Horizontal")) +
                                (transform.up * (Input.GetAxis("Jump") * 0.5f + Input.GetAxis("Gamepad Right Y")));

                if (moveDirection.magnitude > 1)
                {
                    moveDirection = moveDirection.normalized * moveSpeed;
                }
                else
                {
                    moveDirection = moveDirection * moveSpeed;
                }
            }

            // Update ground state
            isGroundedLastFrame = controller.isGrounded;

            // Combine movement and vertical velocity

            groundHit = null;
            controller.Move((moveDirection + verticalVelocity) * dt);
            KeepPlatform();
        }
        else if (viewNum == 4)
        {
            // Circular movement logic
            currentAngle += omega * Time.deltaTime;

            if (currentAngle > 2 * Mathf.PI)
                currentAngle -= 2 * Mathf.PI;
            else if (currentAngle < 0)
                currentAngle += 2 * Mathf.PI;

            // Height maps to a pure elevation angle on the sphere of radius
            // `radius` (the true distance to the origin), rather than a raw
            // world-space Y offset -- an offset-based elevation has an
            // increasingly steep horizontal response as it nears +/-radius
            // and then goes fully flat (clamped) beyond it, which reads as
            // a snap. An angle has no such singularity: the Height slider's
            // full range maps smoothly across the whole tilt range, and
            // capping short of a true 90 degrees avoids the camera ever
            // sitting exactly at the pole, where LookAt's orientation is
            // ambiguous and can flip abruptly.
            const float maxElevationDeg = 85f;
            float elevationRad = Mathf.Clamp(height, -15f, 15f) / 15f * maxElevationDeg * Mathf.Deg2Rad;
            float horizontalRadius = radius * Mathf.Cos(elevationRad);

            player.transform.position = WorldOrigin.ToRender(new Vector3(
                horizontalRadius * Mathf.Cos(currentAngle),
                radius * Mathf.Sin(elevationRad),
                horizontalRadius * Mathf.Sin(currentAngle)
            ));
        }
        else
        {
            if (viewNum == 1 || viewNum == 2 || viewNum == 3)
            {
                float horizontal = Input.GetAxis("Horizontal");
                float vertical = Input.GetAxis("Vertical");
                panHorizontal += horizontal * panSpeed * Time.deltaTime;
                panVertical += vertical * panSpeed * Time.deltaTime;

                if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
                {
                    ZoomBy(-zoomSpeed * Time.deltaTime);
                }
                if (Input.GetKey(KeyCode.Space))
                {
                    ZoomBy(zoomSpeed * Time.deltaTime);
                }
            }

            // Flipping negates forward while the up reference stays fixed, so
            // screen-right (= cross(up, forward)) flips sign along with it;
            // screen-up doesn't, since up stays perpendicular to both. So the
            // same sign applies to the fixed (distance) axis and the
            // horizontal pan axis, but never to the vertical pan axis.
            float axisSign = viewFlipped ? -1f : 1f;

            if (viewNum == 1)
            {
                // Looking along X toward the origin: screen-right is +Z, screen-up is +Y
                player.transform.position = WorldOrigin.ToRender(new Vector3(axisSign * distance, panVertical, axisSign * panHorizontal));
            }
            if (viewNum == 2)
            {
                // Looking along Z toward the origin: screen-right is -X, screen-up is +Y
                player.transform.position = WorldOrigin.ToRender(new Vector3(-axisSign * panHorizontal, panVertical, axisSign * distance));
            }
            if (viewNum == 3)
            {
                // Looking down Y toward the origin: screen-right is +X, screen-up is +Z
                player.transform.position = WorldOrigin.ToRender(new Vector3(axisSign * panHorizontal, axisSign * distance, panVertical));
            }
        }

    }

    private void ZoomBy(float delta)
    {
        distance += delta;
        if (Mathf.Abs(distance) < 0.2f)
        {
            distance = 0.2f;
        }
        if (cameraController != null)
        {
            cameraController.ChangeDist(distance.ToString());
        }
    }

    private void ApplyAxisLockForCurrentView()
    {
        float sign = viewFlipped ? -1f : 1f;
        if (viewNum == 1)
        {
            cameraController?.SetAxisLock(sign * Vector3.left, Vector3.up);
        }
        else if (viewNum == 2)
        {
            cameraController?.SetAxisLock(sign * Vector3.back, Vector3.up);
        }
        else if (viewNum == 3)
        {
            cameraController?.SetAxisLock(sign * Vector3.down, Vector3.forward);
        }
    }

    // Flips the current Front/Side/Top view to look from the opposite side
    // (e.g. Top view becomes a bottom-up view instead of top-down).
    public void FlipView()
    {
        if (viewNum < 1 || viewNum > 3)
        {
            return;
        }
        viewFlipped = !viewFlipped;
        ApplyAxisLockForCurrentView();
    }

    // The camera menu's one view button (as Mobile's): Front, Back, Side,
    // Other Side, Top, Bottom, then back to perspective, each press the next.
    // Its caption names what the next press gives.
    public void CycleView()
    {
        if (viewNum == 0) SavePerspectivePose();
        if (viewNum >= 1 && viewNum <= 3 && !viewFlipped)
        {
            FlipView();
            return;
        }
        if (viewNum == 3)
        {
            PerspectiveView();
            return;
        }
        if (viewNum == 1) SideView();
        else if (viewNum == 2) TopView();
        else FrontView();
        cameraController?.SwitchToOrthographic();
    }

    public string ViewCaption =>
        viewNum == 1 ? (viewFlipped ? "Side View" : "Back View") :
        viewNum == 2 ? (viewFlipped ? "Top View" : "Other Side") :
        viewNum == 3 ? (viewFlipped ? "Perspective" : "Bottom View") : "Front View";

    // Where the camera was in perspective when the view button last took it
    // out of perspective (position in world terms, so a recentred origin
    // doesn't move it), to go back to at the end of the cycle.
    private bool hasPerspectivePose;
    private Vector3 perspectiveWorldPosition;
    private Quaternion perspectiveRotation, perspectivePitch;

    private void SavePerspectivePose()
    {
        hasPerspectivePose = true;
        perspectiveWorldPosition = WorldOrigin.ToWorld(player.transform.position);
        perspectiveRotation = player.transform.rotation;
        perspectivePitch = cameraController != null && cameraController.pivot != null
            ? cameraController.pivot.localRotation : Quaternion.identity;
    }

    // Perspective again: back where the camera last was in perspective (see
    // SavePerspectivePose). Without one, free to move from where the view
    // left the camera, facing the centre (from the top or bottom, looking as
    // far down or up as the camera can, along the top view's screen-up).
    public void PerspectiveView()
    {
        Vector3 position = hasPerspectivePose ? WorldOrigin.ToRender(perspectiveWorldPosition) : player.transform.position;
        cameraController?.StopLooping();
        cameraController?.ClearAxisLock();
        viewNum = 0;
        viewFlipped = false;
        panHorizontal = 0f;
        panVertical = 0f;

        controller.enabled = false;
        player.transform.position = position;
        if (hasPerspectivePose)
        {
            player.transform.rotation = perspectiveRotation;
            if (cameraController != null && cameraController.pivot != null)
                cameraController.pivot.localRotation = perspectivePitch;
        }
        else
        {
            Vector3 look = WorldOrigin.ToRender(Vector3.zero) - position;
            Vector3 flat = new Vector3(look.x, 0f, look.z);
            if (flat.sqrMagnitude < 1e-6f * look.sqrMagnitude) flat = Vector3.forward;
            player.transform.rotation = Quaternion.LookRotation(flat);
            if (cameraController != null && cameraController.pivot != null)
            {
                float pitch = Mathf.Atan2(-look.y, flat.magnitude) * Mathf.Rad2Deg;
                pitch = Mathf.Clamp(pitch, cameraController.minViewAngle, cameraController.maxViewAngle);
                cameraController.pivot.localRotation = Quaternion.Euler(pitch, 0f, 0f);
            }
        }
        verticalVelocity = Vector3.zero;
        controller.enabled = true;
        MatchGravityToModel();
    }

    // ---- Gravity ----
    // There's no gravity button: gravity is for the platformer's levels (a
    // model with tokens; PlatformerSetup sets GravityWanted), on when one is
    // loaded and off otherwise. A fixed view or circling turns it off; Reset
    // Camera or the view button's return to perspective turns it back on.
    public System.Func<bool> GravityWanted;

    public void MatchGravityToModel()
    {
        bool want = GravityWanted != null && GravityWanted();
        if (want == applyGravity) return;
        ComponentMaker maker = FindAnyObjectByType<ComponentMaker>();
        if (want)
        {
            StartWithGravity();
            maker?.SetColliders(true);
        }
        else
        {
            OffGravity();
            maker?.SetColliders(false);
        }
    }

    public void ChangeDist(string newValue)
    {
        try
        {
            distance = float.Parse(newValue);
        }
        catch
        {
            distance = 14f;
        }

        if (Mathf.Abs(distance) < 0.2f)
        {
            distance = 0.2f;
        }

    }

    // Handles the behavior when the player falls off a ledge
    private void HandleLedgeFall()
    {

        // Reset the counter so we don't trigger ledge fall continuously
        notGroundedFrames = 0;
    }

    public void Radius(float newValue)
    {
        radius = newValue * radiusScale;
    }

    public void Height(float newValue)
    {
        height = newValue;
    }

    // Moves the circling camera this far around its circle (CircleMouse).
    public void TurnCircle(float radians)
    {
        currentAngle = Mathf.Repeat(currentAngle + radians, 2f * Mathf.PI);
    }

    public void Speed(float newValue)
    {
        omega = newValue;
    }

    public void StopLooping()
    {

        looping = false;

    }

    public void Looping()
    {

        if (applyGravity)
        {
            ToggleGravity();
        }
        looping = true;
        viewNum = 4;
        cameraController?.ClearAxisLock();

    }

    public void ResetPosition()
    {
        currentAngle = 0f;
        viewNum = 0;
        cameraController?.ClearAxisLock();
        if (looping)
        {
            StopLooping();
        }
        controller.enabled = false; // Temporarily disable the controller
        player.transform.position = WorldOrigin.ToRender(new Vector3(10, 0, 0)); // Teleport the player
                                                           // Calculate direction to the origin
         
        Vector3 directionToOrigin = WorldOrigin.ToRender(Vector3.zero) - player.transform.position;

        // Set the player's rotation to face the origin 
        if (directionToOrigin != Vector3.zero)
        {           
            player.transform.rotation = Quaternion.LookRotation(directionToOrigin);
        }

        controller.enabled = true; // Re-enable the controller
        verticalVelocity.y = 0; // Reset velocity after teleportation
        Respawned?.Invoke();
    }

    // ---- For the platformer (PlatformerSetup) ----
    // Walking with gravity: not flying, not in a fixed view, circling or a
    // tour's camera move.
    public bool GravityWalking => applyGravity && viewNum == 0 && controller != null && controller.enabled;

    // Free to move (perspective, not circling, in a fixed view or a tour's
    // camera move): when Orbit Mouse can take the camera.
    public bool FreeView => viewNum == 0 && !isMoving && controller != null && controller.enabled;
    // Circling (Circle Camera): when CircleMouse takes the mouse.
    public bool Circling => viewNum == 4 && !isMoving;
    public bool GravityOn => applyGravity;

    // After the player is put back at the start (ResetPosition), including
    // when they fall out of the world.
    public event System.Action Respawned;

    public GameObject Floor => platform;

    // Gravity on, at the start.
    public void StartWithGravity()
    {
        // As the Enable Gravity button does: the camera stops circling too,
        // or it stays aimed at the origin and won't turn.
        cameraController?.StopLooping();
        if (applyGravity) ResetPosition();
        else ToggleGravity();
    }

    // Toggle gravity on/off
    public void ToggleGravity()
    {
 
        ResetPosition();

           
        applyGravity = !applyGravity;
        gravText.text = applyGravity ? "Disable Gravity" : "Enable Gravity";

        if (applyGravity)
        {

            platform.SetActive(true);

            if (looping)
            {
                StopLooping();
            }
        }
        else
        {
            platform.SetActive(false);
            verticalVelocity = Vector3.zero; // Reset vertical velocity when disabling gravity
        }
        viewNum = 0;
    }

    public void OffGravity()
    {
        if (applyGravity)
        {
            applyGravity = false;
            gravText.text = applyGravity ? "Disable Gravity" : "Enable Gravity";

            platform.SetActive(false);
            verticalVelocity = Vector3.zero; // Reset vertical velocity when disabling gravity

            viewNum = 0;
            cameraController?.ClearAxisLock();
        }

    }

    public void FrontView()
    {
        panHorizontal = 0f;
        panVertical = 0f;
        viewFlipped = false;
        player.transform.position = WorldOrigin.ToRender(new Vector3(distance, 0f, 0f));
        if (looping)
        {
            StopLooping();
        }
        if (applyGravity)
        {
            OffGravity();
        }
        viewNum = 1;
        ApplyAxisLockForCurrentView();
    }

    public void SideView()
    {
        panHorizontal = 0f;
        panVertical = 0f;
        viewFlipped = false;
        player.transform.position = WorldOrigin.ToRender(new Vector3(0f, 0f, distance));
        if (looping)
        {
            StopLooping();
        }
        if (applyGravity)
        {
            OffGravity();
        }
        viewNum = 2;
        ApplyAxisLockForCurrentView();
    }

    public void TopView()
    {
        panHorizontal = 0f;
        panVertical = 0f;
        viewFlipped = false;
        player.transform.position = WorldOrigin.ToRender(new Vector3(0f, distance, 0f));
        if (looping)
        {
            StopLooping();
        }
        if (applyGravity)
        {
            OffGravity();
        }
        viewNum = 3;
        ApplyAxisLockForCurrentView();
    }

    public void MoveSpeed(float newValue)
    {
        moveSpeed = newValue;
    }

    public const float DefaultMoveSpeed = 4f;

    // Back to the usual walking pace, and the menu's speed slider with it.
    public void ResetMoveSpeed()
    {
        moveSpeed = DefaultMoveSpeed;
        foreach (var slider in FindObjectsByType<UnityEngine.UI.Slider>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            var e = slider.onValueChanged;
            for (int i = 0; i < e.GetPersistentEventCount(); i++)
                if (e.GetPersistentTarget(i) == this && e.GetPersistentMethodName(i) == nameof(MoveSpeed))
                    slider.value = DefaultMoveSpeed;
        }
    }
}
