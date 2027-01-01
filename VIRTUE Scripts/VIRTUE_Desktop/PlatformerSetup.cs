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
    // (the one-tree layout: in the data folder's Platformer folder once unlocked)
    private const string ModelFile = "Platformer/Platformer Model.vworld.json";
    private const string EventFile = "Platformer/Platformer.vworld.json";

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
            gravityOn = () => player.GravityOn,
            restart = player.ResetPosition,
            fairPlay = FairPlay(player, componentMaker, eventLoader),
            controller = player.GetComponent<CharacterController>(),
            floor = floor != null ? floor.GetComponent<Collider>() : null,
            modelRoot = () => componentMaker.ActiveModel,
            tokens = () => componentMaker.Tokens,
            finishText = () => componentMaker.FinishText,
            // The level's own event file (header.event_file); a 4.0.0 level
            // names none, so the level that came with VIRTUE plays its own.
            playFirework = i =>
            {
                if (eventLoader == null) return;
                string fireworks = componentMaker.EventFile;
                if (string.IsNullOrEmpty(fireworks) && (componentMaker.CurrentFile ?? "").Replace('\\', '/')
                        .EndsWith(ModelFile, System.StringComparison.OrdinalIgnoreCase))
                    fireworks = EventFile;
                if (!string.IsNullOrEmpty(fireworks)) eventLoader.PlayEventOnce(fireworks, i);
            },
            // (not while a scene's camera holds the view: the platformer needs the user's own)
            codeBlocked = () => (tourMaker != null && tourMaker.CameraHeld) || RecordingHooks.Rendering,
            tokenTexture = Resources.Load<Texture2D>("PlatformerToken"),
            hudAnchor = hudAnchor,
            start = () =>
            {
                if (tourMaker != null && tourMaker.CameraHeld) return;
                // Where the platformer's files are locked in the build, the
                // code opens them in memory only (MemoryFiles): nothing is
                // written until the passphrase its finish_text gives is typed.
                if (LockedFiles.TryLoad(PlatformerGame.CodePhrase, out _))
                    RefreshLists(componentMaker, eventLoader, tourMaker);
                // An edition without them (Lite) plays a copy in the data
                // folder, and otherwise does nothing.
                if (!componentMaker.HasModelFile(ModelFile)) return;
                if (eventLoader != null) eventLoader.LoadEventFileQuiet(EventFile);
                componentMaker.LoadModelFile(ModelFile);
                // Gravity goes on (below), so the platforms are solid, as
                // they are whenever a level is loaded.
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
        PlatformerGame game = gameObject.AddComponent<PlatformerGame>();
        game.Configure(config);

        // There's no gravity button: a level (a model with tokens) turns it
        // on, with its platforms solid, and any other model off.
        player.GravityWanted = () => componentMaker.Tokens.Count > 0;
        componentMaker.ModelChanged += () =>
        {
            game.ModelChanged();
            player.MatchGravityToModel();
            if (componentMaker.Tokens.Count > 0)
            {
                // Shown outlined; solid while walking with gravity.
                if (player.GravityOn) componentMaker.SetColliders(true);
                if (!componentMaker.LinesOn) componentMaker.ToggleLines();
            }
        };
        player.Respawned += game.Restarted;
        // A typed passphrase (such as the one the platformer ends with)
        // unlocked files: show them in the lists.
        game.Unlocked += message => RefreshLists(componentMaker, eventLoader, tourMaker);
    }

    // While a level is played (a token model, gravity on), the settings
    // that would make it easier are held at their defaults and greyed out:
    // walk speed (it sets how far a jump carries), explode (it moves the
    // platforms but not the tokens), colliders (forced on) and the figures, if they're solid (extra steps). Returns true
    // when one had to be put back, which sends the player to the start.
    private static System.Func<bool, bool> FairPlay(PlayerController player, ComponentMaker componentMaker, EventLoader eventLoader)
    {
        // The event loop isn't for the platformer either: stopped and greyed
        // out while a level is played (no restart; it doesn't change the level).
        Button loop = FindWired<Button>("LoopAnimation");
        Slider speed = FindWired<Slider>("MoveSpeed");
        Slider explode = componentMaker.explodeSlider;
        Button figuresButton = FindWired<Button>("ToggleFigures");
        GameObject figures = componentMaker.figures;
        bool solidFigures = figures != null && figures.GetComponentsInChildren<Collider>(true).Length > 0;
        bool locked = false;

        return playing =>
        {
            // (animated objects solid while a level is played: moving platforms)
            VirtueCore.Events.EventColliders.Set(playing);
            bool putBack = false;
            if (playing)
            {
                if (speed != null && !Mathf.Approximately(speed.value, PlayerController.DefaultMoveSpeed))
                {
                    player.ResetMoveSpeed();
                    putBack = true;
                }
                if (explode != null && !Mathf.Approximately(explode.value, 1f))
                {
                    explode.value = 1f;
                    putBack = true;
                }
                if (!componentMaker.CollidersOn)
                {
                    componentMaker.SetColliders(true);
                    putBack = true;
                }
                if (eventLoader != null && eventLoader.Looping) eventLoader.StopLoop();
                if (solidFigures && figures.activeSelf)
                {
                    componentMaker.ToggleFigures();
                    putBack = true;
                }
            }
            if (playing != locked)
            {
                locked = playing;
                if (speed != null) speed.interactable = !locked;
                if (explode != null) explode.interactable = !locked;
                if (loop != null) loop.interactable = !locked;
                if (solidFigures && figuresButton != null) figuresButton.interactable = !locked;
            }
            return putBack;
        };
    }

    // The scene's slider or button wired (in the scene) to a method of this name.
    private static T FindWired<T>(string method) where T : Selectable
    {
        foreach (T s in Object.FindObjectsByType<T>(FindObjectsInactive.Include))
        {
            UnityEngine.Events.UnityEventBase e =
                s is Slider slider ? slider.onValueChanged : s is Button button ? (UnityEngine.Events.UnityEventBase)button.onClick : null;
            if (e == null) continue;
            for (int i = 0; i < e.GetPersistentEventCount(); i++)
                if (e.GetPersistentMethodName(i) == method) return s;
        }
        return null;
    }

    private static void RefreshLists(ComponentMaker componentMaker, EventLoader eventLoader, TourMaker tourMaker)
    {
        if (componentMaker != null) componentMaker.RefreshFileList();
        if (eventLoader != null) eventLoader.RefreshFileList();
        if (tourMaker != null) tourMaker.RefreshFileList();
    }
}
