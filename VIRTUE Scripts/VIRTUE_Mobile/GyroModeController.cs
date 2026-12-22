using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

// Makes the camera menu's VR Mode button the Explore Mode button after each
// scene load (no scene changes needed), and lays the menu out
// (CameraMenuLayout). Explore mode lives in VRModeController
// (EnterExploreMode): phone motion turns the camera; its overlay switches
// split-screen VR, following the phone (G) and the on-screen arrows on and
// off; X exits and R recenters. Tours leave it (ExitIfActive).
public class GyroModeController : MonoBehaviour
{
    private static VRModeController vr;

    public static bool IsActive => vr != null && vr.IsActive;

    public static void ExitIfActive()
    {
        if (IsActive)
            vr.ExitVRMode();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Hook()
    {
        SceneManager.sceneLoaded += (scene, mode) => AddButton();
    }

    private static void AddButton()
    {
        vr = FindAnyObjectByType<VRModeController>();
        if (vr == null)
            return;

        Button vrButton = null;
        foreach (Button b in Resources.FindObjectsOfTypeAll<Button>())
        {
            if (b.name == "VR Mode" && b.gameObject.scene.IsValid())
            {
                vrButton = b;
                break;
            }
        }
        if (vrButton == null)
        {
            Debug.LogWarning("[GyroMode] VR Mode button not found; no Explore Mode button.");
            return;
        }

        // One button for the merged mode (VR, phone motion and arrows are
        // switched on its overlay): the scene's VR Mode button, renamed.
        vrButton.name = "Explore Mode";
        vrButton.onClick = new Button.ButtonClickedEvent();
        VRModeController target = vr;
        vrButton.onClick.AddListener(target.EnterExploreMode);
        Text label = vrButton.GetComponentInChildren<Text>(true);
        if (label != null) label.text = "Explore Mode";

        CameraMenuLayout.Arrange(vrButton.transform.parent);
    }
}
