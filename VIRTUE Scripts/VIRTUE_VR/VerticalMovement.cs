using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit;
using static System.Net.Mime.MediaTypeNames;
using VirtueCore.Shared;
public class VerticalMovement : MonoBehaviour
{
    public GameObject player;
    public CharacterController controller;
    public ActionBasedSnapTurnProvider snapTurnProvider;
    public ActionBasedContinuousTurnProvider continuousTurnProvider;
    public ActionBasedContinuousMoveProvider moveProvider;
    public Button turnButton;
    public UnityEngine.UI.Text turnButtonText;
    public Slider moveSpeedSlider;
    private bool isSmoothTurning = false; // Default to Snap Turn

    private float moveSpeed = 3f;

    // Start is called before the first frame update
    void Start()
    {
        // Set initial states
        UpdateTurnMode();
        moveSpeedSlider.value = moveProvider.moveSpeed;

        // Add listeners
        //turnButton.onClick.AddListener(ToggleTurnMode);
        //moveSpeedSlider.onValueChanged.AddListener(SetMoveSpeed);

        controller = GetComponent<CharacterController>();
        XRSettings.eyeTextureResolutionScale = 2f;

        StartCoroutine(RestoreSettings());
    }

    // ---- Saved settings ----
    // Where the rig was, which way it faced, and snap/smooth turning are
    // remembered between launches. (The headset itself is tracked.)
    private const string PositionKey = "rig.position";
    private const string RotationKey = "rig.rotation";
    private const string SmoothTurnKey = "rig.smoothTurn";

    private IEnumerator RestoreSettings()
    {
        yield return null;

        if (SavedSettings.GetBool(SmoothTurnKey, false) != isSmoothTurning)
            ToggleTurnMode();

        if (SavedSettings.TryGetVector3(PositionKey, out Vector3 position))
        {
            // The CharacterController would snap a directly-moved transform back.
            bool wasEnabled = controller != null && controller.enabled;
            if (controller != null) controller.enabled = false;
            player.transform.position = position;
            if (SavedSettings.TryGetQuaternion(RotationKey, out Quaternion rotation))
                player.transform.rotation = rotation;
            if (controller != null) controller.enabled = wasEnabled;
        }

        SavedSettings.Register(this, () =>
        {
            // A tour moving the rig has locomotion off.
            if (!locomotionEnabled) return;
            SavedSettings.SetVector3(PositionKey, player.transform.position);
            SavedSettings.SetQuaternion(RotationKey, player.transform.rotation);
            SavedSettings.SetBool(SmoothTurnKey, isSmoothTurning);
        });
    }

    // Update is called once per frame
    void Update()
    {
        // A tour is moving the rig -- see SetLocomotionEnabled.
        if (!locomotionEnabled || controller == null || !controller.enabled)
            return;

       float vertMag = 0f;

       var rightHandDevices = new List<UnityEngine.XR.InputDevice>();
       UnityEngine.XR.InputDevices.GetDevicesAtXRNode(UnityEngine.XR.XRNode.RightHand, rightHandDevices);
       foreach (var device in rightHandDevices)
       {       
           Vector2 joyPos;
           if (device.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primary2DAxis, out joyPos))
           {
                vertMag = moveSpeed * joyPos.y;
           }
       }


        controller.Move(new Vector3(0f, vertMag * Time.deltaTime, 0f));
    
    }

    private bool locomotionEnabled = true;

    // Turned off while a tour moves the rig between scenes, then back on.
    // Off, nothing else moves or turns the rig: the joystick (move, turn,
    // vertical) can't fight the tour's motion, and the CharacterController
    // -- which would otherwise snap a directly-moved transform back, and
    // push against model colliders along the way -- is disabled.
    public void SetLocomotionEnabled(bool enabled)
    {
        if (locomotionEnabled == enabled)
            return;
        locomotionEnabled = enabled;

        if (controller != null) controller.enabled = enabled;
        if (moveProvider != null) moveProvider.enabled = enabled;

        if (enabled)
        {
            UpdateTurnMode();
        }
        else
        {
            if (continuousTurnProvider != null) continuousTurnProvider.enabled = false;
            if (snapTurnProvider != null) snapTurnProvider.enabled = false;
        }
    }

    public void ChangeSpeed(float speed)
    {
        moveProvider.moveSpeed = speed;
        moveSpeed = speed;
    }

    public void ToggleTurnMode()
    {
        isSmoothTurning = !isSmoothTurning;
        // Mid tour-move, the new mode takes effect when locomotion returns.
        if (locomotionEnabled)
            UpdateTurnMode();
        else
            turnButtonText.text = isSmoothTurning ? "Snap Turn" : "Smooth Turn";
    }

    private void UpdateTurnMode()
    {
        continuousTurnProvider.enabled = isSmoothTurning;
        snapTurnProvider.enabled = !isSmoothTurning;
        turnButtonText.text = isSmoothTurning ? "Snap Turn" : "Smooth Turn";
    }

    private void SetMoveSpeed(float speed)
    {
        moveProvider.moveSpeed = speed;
    }
}
