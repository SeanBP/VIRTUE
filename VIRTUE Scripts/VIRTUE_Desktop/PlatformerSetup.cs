using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using VirtueCore.Platformer;
using VirtueCore.Recording;
using VirtueCore.Shared;

// The hidden platformer (VirtueCore.Platformer.PlatformerGame), added to the
// scene each time it loads. A secret code loads the platformer model and its
// collisions and starts the player at the bottom with gravity. Desktop and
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

        PlatformerGame game = null;
        GameObject floor = player.Floor;
        var config = new PlatformerConfig
        {
            gravityWalking = () => player.GravityWalking,
            controller = player.GetComponent<CharacterController>(),
            floor = floor != null ? floor.GetComponent<Collider>() : null,
            modelRoot = () => componentMaker.ActiveModel,
            tokens = () => componentMaker.Tokens,
            finishText = () => componentMaker.FinishText,
            // The level's own event file (header.event_file), whichever level it is.
            playFirework = i => { if (eventLoader != null) eventLoader.PlayEventOnce(componentMaker.EventFile, i); },
            codeBlocked = () => (tourMaker != null && tourMaker.TourActive) || RecordingHooks.Rendering,
            tokenTexture = Resources.Load<Texture2D>("PlatformerToken"),
            hudAnchor = hudAnchor,
            start = () =>
            {
                if (tourMaker != null && tourMaker.TourActive) return;
                // In a build the platformer's files are locked until the code
                // is first entered; then they're written to the user's data
                // folder (Models/Platformer, Events/Platformer), where they
                // stay and can be changed. Said once, when they're written
                // (or if they couldn't be).
                if (LockedFiles.TryUnlock(PlatformerGame.CodePhrase, out string unlocked, out List<string> written))
                {
                    RefreshLists(componentMaker, eventLoader, tourMaker);
                    if (game != null && !string.IsNullOrEmpty(unlocked) && (written.Count > 0 || unlocked.StartsWith("Couldn't")))
                        game.ShowMessage(unlocked);
                }
                if (eventLoader != null) eventLoader.LoadEventFileQuiet(EventFile);
                componentMaker.LoadModelFile(ModelFile);
                // Gravity goes on (below), so the platforms are solid, as
                // the Enable Gravity button would make them.
                componentMaker.SetColliders(true);
                if (componentMaker.Tokens.Count > 0 && !componentMaker.LinesOn) componentMaker.ToggleLines();
                // Out of the menu, to play.
                if (pauseMenu != null && pauseMenu.GameIsPaused)
                    pauseMenu.SendMessage("Resume", SendMessageOptions.DontRequireReceiver);
                player.ResetMoveSpeed();   // the levels are made for the usual pace
                player.StartWithGravity();
            }
        };

        var gameObject = new GameObject("Platformer");
        game = gameObject.AddComponent<PlatformerGame>();
        game.Configure(config);

        componentMaker.ModelChanged += () =>
        {
            game.ModelChanged();
            if (componentMaker.Tokens.Count > 0)
            {
                // Shown outlined; solid while walking with gravity (the
                // Enable Gravity button makes them solid otherwise -- that's
                // how any level file is played).
                if (player.GravityOn) componentMaker.SetColliders(true);
                if (!componentMaker.LinesOn) componentMaker.ToggleLines();
            }
        };
        player.Respawned += game.ResetRun;
        // A typed passphrase (such as the one the platformer ends with)
        // unlocked files: show them in the lists.
        game.Unlocked += message => RefreshLists(componentMaker, eventLoader, tourMaker);
    }

    private static void RefreshLists(ComponentMaker componentMaker, EventLoader eventLoader, TourMaker tourMaker)
    {
        if (componentMaker != null) componentMaker.RefreshFileList();
        if (eventLoader != null) eventLoader.RefreshFileList();
        if (tourMaker != null) tourMaker.RefreshFileList();
    }
}
