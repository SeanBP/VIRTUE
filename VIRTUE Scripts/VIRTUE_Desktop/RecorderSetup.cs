using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using VirtueCore.Recording;

// Adds the recorder (VirtueCore.Recording.RecorderController: screenshots
// and video recordings) to the scene each time it loads, with a "Recorder"
// button in the Camera menu, and tells it which of this edition's scripts
// and controls it has to work around. Desktop and Lite only.
public static class RecorderSetup
{
    // Methods whose buttons load or unload files: locked while recording.
    private static readonly HashSet<string> LoadingMethods = new HashSet<string>
    {
        "LoadFile", "LoadTourFile", "StartTour", "ExitTour", "Reset", "ReloadScene"
    };

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Register()
    {
        SceneManager.sceneLoaded += (scene, mode) => Install();
    }

    private static void Install()
    {
        PauseMenu pauseMenu = Object.FindAnyObjectByType<PauseMenu>();
        if (pauseMenu == null || pauseMenu.cameraMenu == null) return;
        Transform resetButton = pauseMenu.cameraMenu.transform.Find("Reset Position");
        Button template = resetButton != null ? resetButton.GetComponent<Button>() : null;
        if (template == null) return;

        CameraController cameraController = Object.FindAnyObjectByType<CameraController>();
        Camera camera = cameraController != null && cameraController.mainCamera != null
            ? cameraController.mainCamera : Camera.main;
        if (camera == null) return;

        ComponentMaker componentMaker = Object.FindAnyObjectByType<ComponentMaker>();
        EventLoader eventLoader = Object.FindAnyObjectByType<EventLoader>();

        var config = new RecorderConfig
        {
            camera = camera,
            buttonTemplate = template,
            logo = Resources.Load<Texture2D>("RecorderLogo"),
            billboards = () => componentMaker != null ? componentMaker.NameTagPivots : null,
            sceneBusy = () => eventLoader != null && (eventLoader.activeCoroutines > 0 || eventLoader.loadingEvent)
        };

        AddAll<CameraController>(config.freezeWhileRendering);
        AddAll<PlayerController>(config.freezeWhileRendering);
        AddAll<EventLoader>(config.freezeWhileRendering);
        AddAll<ComponentMaker>(config.freezeWhileRendering);
        AddAll<GridMaker>(config.freezeWhileRendering);
        AddAll<TourMaker>(config.freezeWhileRendering);
        AddAll<PauseMenu>(config.freezeWhileRendering);

        foreach (TMP_Dropdown d in Object.FindObjectsByType<TMP_Dropdown>(FindObjectsInactive.Include))
            config.lockWhileRecording.Add(d);
        foreach (Dropdown d in Object.FindObjectsByType<Dropdown>(FindObjectsInactive.Include))
            config.lockWhileRecording.Add(d);
        foreach (Button b in Object.FindObjectsByType<Button>(FindObjectsInactive.Include))
        {
            for (int i = 0; i < b.onClick.GetPersistentEventCount(); i++)
            {
                if (LoadingMethods.Contains(b.onClick.GetPersistentMethodName(i)))
                {
                    config.lockWhileRecording.Add(b);
                    break;
                }
            }
        }

        // The HUD (PauseMenu toggles everything tagged HUD); found before
        // anything can hide it.
        config.hud.AddRange(GameObject.FindGameObjectsWithTag("HUD"));
        // The tour's text box too (its container, which positions it).
        TourMaker tourMaker = Object.FindAnyObjectByType<TourMaker>();
        if (tourMaker != null && tourMaker.tourText != null)
            config.hud.Add(tourMaker.tourText.transform.parent != null && tourMaker.tourText.transform.parent.GetComponent<Canvas>() == null
                ? tourMaker.tourText.transform.parent.gameObject : tourMaker.tourText);

        // The menus' logo (the main and tour menus show the VIRTUE logo on
        // top), which L hides and shows along with the captures' logo.
        foreach (Image image in Object.FindObjectsByType<Image>(FindObjectsInactive.Include))
            if (image.sprite != null && (image.sprite.name == "LibraryLogo" || (image.sprite.texture != null && image.sprite.texture.name == "LibraryLogo")))
                config.menuLogos.Add(image.gameObject);

        var recorderObject = new GameObject("Recorder");
        RecorderController recorder = recorderObject.AddComponent<RecorderController>();
        recorder.Configure(config);

        // The Camera menu's button (PauseMenu.ArrangeCameraMenu places it).
        GameObject menuButton = Object.Instantiate(template.gameObject, template.transform.parent, false);
        menuButton.name = "Recorder";
        menuButton.GetComponent<RectTransform>().anchoredPosition = new Vector2(-68f, 20f);
        Button button = menuButton.GetComponent<Button>();
        button.onClick = new Button.ButtonClickedEvent();
        button.onClick.AddListener(recorder.TogglePanel);
        Text label = menuButton.GetComponentInChildren<Text>(true);
        if (label != null) label.text = "Recorder";
    }

    private static void AddAll<T>(List<Behaviour> into) where T : Behaviour
    {
        into.AddRange(Object.FindObjectsByType<T>());
    }
}
