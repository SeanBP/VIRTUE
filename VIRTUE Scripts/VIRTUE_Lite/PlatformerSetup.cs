using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using VirtueCore.Platformer;
using VirtueCore.Recording;

// The hidden platformer (VirtueCore.Platformer.PlatformerGame), added to the
// scene each time it loads. A secret code loads the platformer model and its
// fireworks and starts the player at the bottom with gravity. Desktop and
// Lite only.
public static class PlatformerSetup
{
    private const string ModelFile = "Platformer.json";
    private const string EventFile = "Platformer Events.json";

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Register()
    {
        SceneManager.sceneLoaded += (scene, mode) => Install();
    }

    private static void Install()
    {
        PlayerController player = Object.FindAnyObjectByType<PlayerController>();
        ComponentMaker componentMaker = Object.FindAnyObjectByType<ComponentMaker>();
        if (player == null || componentMaker == null) return;
        EventLoader eventLoader = Object.FindAnyObjectByType<EventLoader>();
        TourMaker tourMaker = Object.FindAnyObjectByType<TourMaker>();
        PauseMenu pauseMenu = Object.FindAnyObjectByType<PauseMenu>();

        Text hudAnchor = componentMaker.detectorText;
        foreach (GameObject hud in GameObject.FindGameObjectsWithTag("HUD"))
        {
            if (hud.name == "Detector" && hud.GetComponent<Text>() != null)
            {
                hudAnchor = hud.GetComponent<Text>();
                break;
            }
        }

        GameObject floor = player.Floor;
        var config = new PlatformerConfig
        {
            gravityWalking = () => player.GravityWalking,
            controller = player.GetComponent<CharacterController>(),
            floor = floor != null ? floor.GetComponent<Collider>() : null,
            modelRoot = () => componentMaker.ActiveModel,
            tokens = () => componentMaker.Tokens,
            finishText = () => componentMaker.FinishText,
            playFirework = i => { if (eventLoader != null) eventLoader.PlayEventOnce(EventFile, i); },
            codeBlocked = () => (tourMaker != null && tourMaker.TourActive) || RecordingHooks.Rendering,
            tokenTexture = Resources.Load<Texture2D>("PlatformerToken"),
            hudAnchor = hudAnchor,
            start = () =>
            {
                if (tourMaker != null && tourMaker.TourActive) return;
                if (eventLoader != null) eventLoader.LoadEventFile(EventFile);
                componentMaker.LoadModelFile(ModelFile);
                if (componentMaker.Tokens.Count > 0)
                {
                    if (!componentMaker.CollidersOn) componentMaker.ToggleColliders();
                    if (!componentMaker.LinesOn) componentMaker.ToggleLines();
                }
                // Out of the menu, to play.
                if (pauseMenu != null && pauseMenu.GameIsPaused)
                    pauseMenu.SendMessage("Resume", SendMessageOptions.DontRequireReceiver);
                player.StartWithGravity();
            }
        };

        var gameObject = new GameObject("Platformer");
        PlatformerGame game = gameObject.AddComponent<PlatformerGame>();
        game.Configure(config);

        componentMaker.ModelChanged += () =>
        {
            game.ModelChanged();
            if (componentMaker.Tokens.Count > 0)
            {
                // The platforms have to be solid, and are shown outlined.
                if (!componentMaker.CollidersOn) componentMaker.ToggleColliders();
                if (!componentMaker.LinesOn) componentMaker.ToggleLines();
            }
        };
        player.Respawned += game.ResetRun;
    }
}
