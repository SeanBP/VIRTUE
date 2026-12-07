using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace VirtueCore.Platformer
{
    // What the platformer needs from an edition (see each edition's
    // PlatformerSetup).
    public sealed class PlatformerConfig
    {
        // True while the player walks with gravity.
        public Func<bool> gravityWalking;
        // True while gravity is on (walking, or in a view or tour meanwhile).
        public Func<bool> gravityOn;
        // Sends the player back to the start (which then calls Restarted).
        public Action restart;
        // Called every frame with whether a level is being played (a model
        // with tokens, gravity on): locks the settings that could make it
        // easier (walk speed, explode, colliders...) at their defaults while
        // it is, and unlocks them after. Returns true if any setting had to be
        // put back, which ends the run.
        public Func<bool, bool> fairPlay;
        // The player's controller (its transform moves with the player).
        public CharacterController controller;
        // The ground the player walks on with gravity; landing on it ends a run.
        public Collider floor;
        // The current model's root, which the tokens are put under.
        public Func<GameObject> modelRoot;
        // The current model's tokens (Unity space, relative to the model root).
        public Func<IList<Vector3>> tokens;
        public Func<string> finishText;
        // Plays the firework for the token at this place in the file.
        public Action<int> playFirework;
        // Loads the platformer and starts the player at the bottom with gravity.
        public Action start;
        // True while the secret code shouldn't start anything (a tour, a render).
        public Func<bool> codeBlocked;
        public Texture2D tokenTexture;
        // A HUD text (the model title) the token counter goes under, so it is
        // hidden with the HUD and included in recordings.
        public Text hudAnchor;
    }

    // A hidden game: in a model with "token" entries, walking with gravity,
    // the player collects the tokens. The count goes back to 0 (and every
    // token comes back) when gravity goes off in any way, when the player
    // lands on the ground or is put back at the start.
    //
    // Only a fair run counts: one that began at the start (Restarted) or on
    // the ground, with the usual settings. A run ends -- and the player is
    // sent back to the start -- when it stops being one: walking with
    // gravity again without passing the start (a view, a tour or restored
    // settings left the player mid-air), a setting put back by fairPlay, the
    // level changing, or a video being rendered.
    public sealed class PlatformerGame : MonoBehaviour
    {
        public const float TokenSize = 1.3f;
        public const float PickupDistance = 1.4f;
        private const float FinishSeconds = 15f;
        private const float MessageSeconds = 10f;

        // The code as a passphrase (see VirtueCore.Shared.LockedFiles): the
        // pack that holds the platformer's own files opens with it.
        public const string CodePhrase = "↑↑↓↓←→←→ba";

        private static readonly KeyCode[] Code =
        {
            KeyCode.UpArrow, KeyCode.UpArrow, KeyCode.DownArrow, KeyCode.DownArrow,
            KeyCode.LeftArrow, KeyCode.RightArrow, KeyCode.LeftArrow, KeyCode.RightArrow,
            KeyCode.B, KeyCode.A
        };

        private PlatformerConfig config;
        private Sprite tokenSprite;
        private readonly List<GameObject> tokenObjects = new List<GameObject>();
        private readonly List<Vector3> tokenPlaces = new List<Vector3>();
        private bool[] collected = new bool[0];
        private int count;
        private int codeProgress;
        private float finishUntil = -1f;
        private string typed = "";
        private string message;
        private float messageUntil = -1f;

        // A typed passphrase unlocked files (the pack's message, if any).
        public event Action<string> Unlocked;

        private GameObject counter;
        private Text counterText, finishLabel;

        public int Count => count;
        public int Total => tokenObjects.Count;
        public bool Active => tokenObjects.Count > 0;

        public void Configure(PlatformerConfig config)
        {
            this.config = config;
            if (config.tokenTexture != null)
            {
                Texture2D t = config.tokenTexture;
                tokenSprite = Sprite.Create(t, new Rect(0, 0, t.width, t.height), new Vector2(0.5f, 0.5f), t.width / TokenSize);
            }
            BuildUI();
            ModelChanged();
        }

        // ---- Tokens ----

        // Whether the current run is a fair one (see above).
        private bool armed;

        // The player was put back at the start: a fair run begins.
        public void Restarted()
        {
            ResetRun();
            armed = true;
        }

        // The model changed: tokens for the new one (if it has any).
        public void ModelChanged()
        {
            armed = false;
            foreach (GameObject t in tokenObjects)
                if (t != null) Destroy(t);
            tokenObjects.Clear();
            tokenPlaces.Clear();

            GameObject root = config?.modelRoot?.Invoke();
            IList<Vector3> places = config?.tokens?.Invoke();
            if (root != null && places != null)
            {
                for (int i = 0; i < places.Count; i++)
                {
                    GameObject token = new GameObject("Token " + (i + 1));
                    token.transform.SetParent(root.transform, false);
                    token.transform.localPosition = places[i];
                    SpriteRenderer sr = token.AddComponent<SpriteRenderer>();
                    sr.sprite = tokenSprite;
                    tokenObjects.Add(token);
                    tokenPlaces.Add(places[i]);
                }
            }

            collected = new bool[tokenObjects.Count];
            count = 0;
            finishUntil = -1f;
            UpdateUI();
        }

        // Every token back, the count to 0.
        public void ResetRun()
        {
            if (count == 0 && finishUntil < 0f) return;
            count = 0;
            for (int i = 0; i < tokenObjects.Count; i++)
            {
                collected[i] = false;
                if (tokenObjects[i] != null) tokenObjects[i].SetActive(true);
            }
            finishUntil = -1f;
            UpdateUI();
        }

        private void Collect(int i)
        {
            collected[i] = true;
            tokenObjects[i].SetActive(false);
            count++;
            try { config.playFirework?.Invoke(i); }
            catch (Exception ex) { Debug.LogWarning("Platformer: firework failed: " + ex.Message); }
            if (count == tokenObjects.Count)
                finishUntil = Time.unscaledTime + FinishSeconds;
            UpdateUI();
        }

        private void Update()
        {
            // While a recording renders, the recorder puts the tokens where
            // they were; nothing here may move them or count anything.
            if (config == null) return;
            if (VirtueCore.Recording.RecordingHooks.Rendering)
            {
                armed = false;
                return;
            }

            ReadCode();
            ReadPassphrase();

            bool playing = Active && config.gravityOn != null && config.gravityOn();
            bool settingPutBack = false;
            try { settingPutBack = config.fairPlay != null && config.fairPlay(playing); }
            catch (Exception ex) { Debug.LogWarning("Platformer: " + ex.Message); }

            if (messageUntil > 0f && Time.unscaledTime > messageUntil)
            {
                messageUntil = -1f;
                UpdateUI();
            }

            if (!Active)
            {
                if (counter != null && counter.activeSelf) UpdateUI();
                return;
            }

            // Spin and bob.
            float spin = Time.time * 120f;
            float bob = Mathf.Sin(Time.time * 2f) * 0.12f;
            for (int i = 0; i < tokenObjects.Count; i++)
            {
                GameObject t = tokenObjects[i];
                if (t == null || !t.activeSelf) continue;
                t.transform.localPosition = tokenPlaces[i] + new Vector3(0f, bob, 0f);
                t.transform.rotation = Quaternion.Euler(0f, spin + i * 37f, 0f);
            }

            if (finishUntil > 0f && Time.unscaledTime > finishUntil)
            {
                finishUntil = -1f;
                UpdateUI();
            }

            bool walking = config.gravityWalking != null && config.gravityWalking();
            if (!walking)
            {
                ResetRun();
                armed = false;
                return;
            }

            // Walking, but not on a fair run: back to the start.
            if (settingPutBack || !armed)
            {
                armed = false;
                ResetRun();
                if (config.restart != null)
                {
                    try { config.restart(); }
                    catch (Exception ex) { Debug.LogError("Platformer: couldn't restart: " + ex); }
                }
                return;
            }

            CharacterController cc = config.controller;
            if (cc == null) return;

            if (OnFloor(cc))
            {
                ResetRun();
                armed = true;
                return;
            }

            Vector3 centre = cc.transform.TransformPoint(cc.center);
            float reach = PickupDistance * PickupDistance;
            for (int i = 0; i < tokenObjects.Count; i++)
            {
                if (collected[i] || tokenObjects[i] == null || !tokenObjects[i].activeInHierarchy) continue;
                if ((tokenObjects[i].transform.position - centre).sqrMagnitude <= reach)
                    Collect(i);
            }
        }

        private bool OnFloor(CharacterController cc)
        {
            Collider floor = config.floor;
            if (floor == null || !floor.enabled || !floor.gameObject.activeInHierarchy || !cc.isGrounded)
                return false;
            Vector3 centre = cc.transform.TransformPoint(cc.center);
            float down = cc.height * 0.5f * cc.transform.lossyScale.y + 0.5f;
            return Physics.Raycast(centre, Vector3.down, out RaycastHit hit, down, ~0, QueryTriggerInteraction.Ignore)
                && hit.collider == floor;
        }

        // ---- The secret code ----

        private void ReadCode()
        {
            if (!Input.anyKeyDown) return;
            if (Typing() || (config.codeBlocked != null && config.codeBlocked()))
            {
                codeProgress = 0;
                return;
            }

            for (int k = 0; k < 2; k++)
            {
                KeyCode expected = Code[codeProgress];
                if (Input.GetKeyDown(expected))
                {
                    codeProgress++;
                    if (codeProgress == Code.Length)
                    {
                        codeProgress = 0;
                        try { config.start?.Invoke(); }
                        catch (Exception ex) { Debug.LogError("Platformer: couldn't start: " + ex); }
                    }
                    return;
                }
                // A wrong key: start again (it may itself begin the code).
                if (codeProgress == 0) return;
                codeProgress = 0;
            }
        }

        // Typed letters, checked against the locked packs' passphrases.
        private void ReadPassphrase()
        {
            string s = Input.inputString;
            if (string.IsNullOrEmpty(s)) return;
            if (Typing() || (config.codeBlocked != null && config.codeBlocked()))
            {
                typed = "";
                return;
            }
            int keep = VirtueCore.Shared.LockedFiles.LongestPhrase;
            if (keep == 0) return;
            typed = VirtueCore.Shared.LockedFiles.Normalize(typed + s);
            if (typed.Length > keep) typed = typed.Substring(typed.Length - keep);
            if (VirtueCore.Shared.LockedFiles.TryUnlockEnding(typed, out string text, out _))
            {
                typed = "";
                try { Unlocked?.Invoke(text); }
                catch (Exception ex) { Debug.LogError("Platformer: after unlocking: " + ex); }
                if (!string.IsNullOrEmpty(text)) ShowMessage(text);
            }
        }

        // A line in the middle of the screen for a while.
        public void ShowMessage(string text, float seconds = MessageSeconds)
        {
            message = text;
            messageUntil = Time.unscaledTime + seconds;
            UpdateUI();
        }

        private static bool Typing()
        {
            GameObject selected = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
            if (selected == null) return false;
            InputField legacy = selected.GetComponent<InputField>();
            if (legacy != null && legacy.isFocused) return true;
            TMPro.TMP_InputField tmp = selected.GetComponent<TMPro.TMP_InputField>();
            return tmp != null && tmp.isFocused;
        }

        // ---- HUD ----

        private void BuildUI()
        {
            Text anchor = config.hudAnchor;
            if (anchor == null) return;

            // At the top centre of the screen (placed in LateUpdate), clear of
            // the title, event and info lines down the left.
            counter = new GameObject("Token Counter", typeof(RectTransform));
            RectTransform rt = (RectTransform)counter.transform;
            rt.SetParent(anchor.transform, false);
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.sizeDelta = new Vector2(anchor.fontSize * 7f, anchor.fontSize * 1.6f);

            float icon = anchor.fontSize * 1.4f;
            GameObject iconObject = new GameObject("Icon", typeof(RectTransform), typeof(RawImage));
            RectTransform irt = (RectTransform)iconObject.transform;
            irt.SetParent(rt, false);
            irt.anchorMin = irt.anchorMax = new Vector2(0f, 0.5f);
            irt.pivot = new Vector2(0f, 0.5f);
            irt.anchoredPosition = Vector2.zero;
            irt.sizeDelta = new Vector2(icon, icon);
            RawImage image = iconObject.GetComponent<RawImage>();
            image.texture = config.tokenTexture;
            image.raycastTarget = false;

            counterText = MakeText("Count", rt, anchor, anchor.fontSize, TextAnchor.MiddleLeft);
            RectTransform crt = counterText.rectTransform;
            crt.anchorMin = new Vector2(0f, 0f);
            crt.anchorMax = new Vector2(1f, 1f);
            crt.offsetMin = new Vector2(icon + 8f, 0f);
            crt.offsetMax = Vector2.zero;

            // The finish phrase: centred on the screen, though it hangs off the
            // same HUD text (placed in LateUpdate).
            finishLabel = MakeText("Finish", anchor.transform, anchor, Mathf.RoundToInt(anchor.fontSize * 2.2f), TextAnchor.MiddleCenter);
            finishLabel.rectTransform.sizeDelta = new Vector2(1400f, 400f);
            finishLabel.horizontalOverflow = HorizontalWrapMode.Wrap;
            // Shrinks to fit the box (sized to the screen in LateUpdate).
            finishLabel.verticalOverflow = VerticalWrapMode.Truncate;
            finishLabel.resizeTextForBestFit = true;
            finishLabel.resizeTextMinSize = Mathf.Max(8, anchor.fontSize / 2);
            finishLabel.resizeTextMaxSize = finishLabel.fontSize;
            Outline outline = finishLabel.gameObject.AddComponent<Outline>();
            outline.effectColor = new Color(0f, 0f, 0f, 0.85f);
            outline.effectDistance = new Vector2(2f, -2f);
            finishLabel.gameObject.SetActive(false);
        }

        private static Text MakeText(string name, Transform parent, Text style, int size, TextAnchor alignment)
        {
            GameObject go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            Text text = go.GetComponent<Text>();
            text.font = style.font;
            text.fontStyle = style.fontStyle;
            text.fontSize = size;
            text.color = style.color;
            text.alignment = alignment;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.raycastTarget = false;
            return text;
        }

        private void LateUpdate()
        {
            if (counter != null && counter.activeSelf)
            {
                RectTransform canvasRect = RootCanvas(counter.transform);
                if (canvasRect != null)
                {
                    Rect r = canvasRect.rect;
                    ((RectTransform)counter.transform).position = canvasRect.TransformPoint(new Vector2(r.center.x, r.yMax - 6f));
                }
            }
            if (finishLabel != null && finishLabel.gameObject.activeSelf)
            {
                RectTransform canvasRect = RootCanvas(finishLabel.transform);
                if (canvasRect != null)
                {
                    // Within the screen, whatever its size.
                    Rect r = canvasRect.rect;
                    finishLabel.rectTransform.sizeDelta = new Vector2(r.width * 0.9f, Mathf.Min(400f, r.height * 0.5f));
                    finishLabel.rectTransform.position = canvasRect.TransformPoint(r.center);
                }
            }
        }

        private static RectTransform RootCanvas(Transform t)
        {
            Canvas canvas = t.GetComponentInParent<Canvas>();
            return canvas != null ? (RectTransform)canvas.rootCanvas.transform : null;
        }

        private void UpdateUI()
        {
            if (counter != null)
            {
                counter.SetActive(Active);
                if (counterText != null)
                    counterText.text = count + " / " + tokenObjects.Count;
            }
            if (finishLabel != null)
            {
                bool showMessage = messageUntil > 0f && !string.IsNullOrEmpty(message);
                string phrase = showMessage ? message : config?.finishText?.Invoke();
                bool show = showMessage || (Active && finishUntil > 0f && !string.IsNullOrEmpty(phrase));
                finishLabel.text = phrase ?? "";
                finishLabel.gameObject.SetActive(show);
                if (show) LateUpdate();
            }
        }

        private void OnDestroy()
        {
            foreach (GameObject t in tokenObjects)
                if (t != null) Destroy(t);
            if (counter != null) Destroy(counter);
            if (finishLabel != null) Destroy(finishLabel.gameObject);
        }
    }
}
