using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

// Adds a "Gyro Mode" button next to the camera menu's VR Mode button (a copy
// of it, the row split in two) after each scene load, so no scene changes are
// needed. Gyro mode itself lives in VRModeController (EnterGyroMode): phone
// motion turns the camera and the volume keys move, like VR mode, but in a
// single normal view. Its overlay's X button exits and R recenters.
public class GyroModeController : MonoBehaviour
{
    private static VRModeController vr;

    public static bool IsActive => vr != null && vr.IsGyroMode;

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
            Debug.LogWarning("[GyroMode] VR Mode button not found; no Gyro Mode button added.");
            return;
        }

        // Split the VR Mode row into the menu's two columns: VR Mode under the
        // left column (Front/Side/Top View), Gyro Mode under the right one
        // (Reset Position/Circle Camera/Toggle HUD).
        var vrRect = (RectTransform)vrButton.transform;
        Vector2 size = vrRect.sizeDelta;
        Vector2 pos = vrRect.anchoredPosition;
        float half = (size.x - 10f) / 2f;
        Vector2 vrPos = new Vector2(pos.x - (size.x - half) / 2f, pos.y), vrSize = new Vector2(half, size.y);
        Vector2 gyroPos = new Vector2(pos.x + (size.x - half) / 2f, pos.y), gyroSize = vrSize;
        Transform left = vrButton.transform.parent.Find("Top View");
        Transform right = vrButton.transform.parent.Find("Toggle HUD");
        if (left != null && right != null)
        {
            var l = (RectTransform)left;
            var r = (RectTransform)right;
            vrPos = new Vector2(l.anchoredPosition.x, pos.y);
            vrSize = new Vector2(l.sizeDelta.x, size.y);
            gyroPos = new Vector2(r.anchoredPosition.x, pos.y);
            gyroSize = new Vector2(r.sizeDelta.x, size.y);
        }

        Button gyroButton = Instantiate(vrButton, vrButton.transform.parent);
        gyroButton.name = "Gyro Mode";
        gyroButton.onClick = new Button.ButtonClickedEvent();
        VRModeController target = vr;
        gyroButton.onClick.AddListener(() =>
        {
            if (!SystemInfo.supportsGyroscope)
            {
                Debug.LogWarning("[GyroMode] This device has no gyroscope.");
                return;
            }
            target.EnterGyroMode();
        });

        vrRect.sizeDelta = vrSize;
        vrRect.anchoredPosition = vrPos;
        var gyroRect = (RectTransform)gyroButton.transform;
        gyroRect.sizeDelta = gyroSize;
        gyroRect.anchoredPosition = gyroPos;

        Text label = gyroButton.GetComponentInChildren<Text>(true);
        if (label != null) label.text = "Gyro Mode";
    }
}
