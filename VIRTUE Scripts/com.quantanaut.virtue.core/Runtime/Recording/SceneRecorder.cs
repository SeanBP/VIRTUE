using System;
using System.Collections.Generic;
using UnityEngine;

namespace VirtueCore.Recording
{
    // Records what the scene looks like, frame by frame, while the user
    // explores it, so it can be rendered afterwards at full quality and an
    // even frame rate, however fast VIRTUE ran at the time.
    //
    // What it keeps: every frame's camera (position, rotation, projection),
    // for every renderer in the scene the moments it was shown or hidden,
    // moved, or changed colour, and for the HUD's graphics when they were
    // shown or hidden and what text they showed. That covers everything VIRTUE draws
    // (models, outlines, name tags, the grid, hits, tracks, particles...)
    // without knowing about any of them. Renderers are found once, when
    // recording starts, so loading another file while recording (which
    // destroys and creates objects) can't be recorded: the recorder notices
    // (ObjectsLost) and the controller ends the take.
    //
    // Replay drives the same objects: BeginReplay saves how they are now,
    // ReplayTo(t) puts them as they were t seconds into the recording, and
    // EndReplay puts everything back.
    public sealed class SceneRecorder
    {
        private struct CameraSample
        {
            public float time;
            public Vector3 position;
            public Quaternion rotation;
            public bool orthographic;
            public float fieldOfView, orthographicSize, near, far;
        }

        private enum Kind : byte { Show, Hide, Move, Recolor, UiShow, UiHide, UiText }

        private struct Change
        {
            public int frame;
            public int index;   // into renderers, or into ui for the Ui kinds
            public Kind kind;
            public Vector3 position, scale;
            public Quaternion rotation;
            public Color color0, color1;
            public string text;
        }

        // The HUD's graphics: shown or hidden, and the text they show (the
        // clock, event information, the colour bar's range).
        private UnityEngine.UI.Graphic[] ui = new UnityEngine.UI.Graphic[0];
        private bool[] uiVisible, uiStartVisible;
        private string[] uiText, uiStartText;

        private static readonly int ColorId = Shader.PropertyToID("_Color");

        private Camera camera;
        private Renderer[] renderers;
        private Transform[] transforms;
        private GameObject[] objects;
        private LineRenderer[] lines;       // null where the renderer isn't a LineRenderer
        private bool[] colorable;
        private bool[] tracksTransform;     // false under a billboard (turned to the camera at replay)
        private bool[] visible;
        private Dictionary<Renderer, int> indexOf;

        private bool[] startVisible;
        private Vector3[] startPosition, startScale;
        private Quaternion[] startRotation;
        private Color[] startColor0, startColor1;

        private readonly List<CameraSample> frames = new List<CameraSample>();
        private readonly List<Change> changes = new List<Change>();
        private float startTime;

        // Seconds, for timing frames (replaceable for tests).
        public Func<float> Clock = () => Time.unscaledTime;

        public bool Recording { get; private set; }
        public bool ObjectsLost { get; private set; }
        public int FrameCount => frames.Count;
        public float Duration => frames.Count > 0 ? frames[frames.Count - 1].time : 0f;

        // Seconds since Begin, on the clock frames are timed by (for marking
        // other things that change during the recording).
        public float Elapsed => Recording ? Clock() - startTime : Duration;
        public int RendererCount => renderers != null ? renderers.Length : 0;

        // Starts a recording of what `cam` sees. Renderers under `billboards`
        // (name tags, which turn to face the camera every frame) aren't
        // tracked as they turn; the replay turns them itself. Renderers
        // under `exclude` are ignored.
        public void Begin(Camera cam, IList<GameObject> billboards, IList<Transform> exclude,
                          IEnumerable<Transform> hud = null)
        {
            var uiList = new List<UnityEngine.UI.Graphic>();
            if (hud != null)
                foreach (Transform h in hud)
                    if (h != null) uiList.AddRange(h.GetComponentsInChildren<UnityEngine.UI.Graphic>(true));
            ui = uiList.ToArray();
            uiVisible = new bool[ui.Length];
            uiStartVisible = new bool[ui.Length];
            uiText = new string[ui.Length];
            uiStartText = new string[ui.Length];
            for (int i = 0; i < ui.Length; i++)
            {
                uiVisible[i] = uiStartVisible[i] = ui[i].enabled && ui[i].gameObject.activeInHierarchy;
                uiText[i] = uiStartText[i] = TextOf(ui[i]);
            }

            camera = cam;
            frames.Clear();
            changes.Clear();
            ObjectsLost = false;

            var billboardSet = new HashSet<Transform>();
            if (billboards != null)
                foreach (GameObject b in billboards) if (b != null) billboardSet.Add(b.transform);
            var excludeSet = new HashSet<Transform>();
            if (exclude != null)
                foreach (Transform t in exclude) if (t != null) excludeSet.Add(t);

            Renderer[] found = UnityEngine.Object.FindObjectsByType<Renderer>(FindObjectsInactive.Include);
            var kept = new List<Renderer>(found.Length);
            var underBillboard = new List<bool>(found.Length);
            foreach (Renderer r in found)
            {
                if (r == null || !r.gameObject.scene.IsValid()) continue;
                if (HasAncestorIn(r.transform, excludeSet)) continue;
                kept.Add(r);
                underBillboard.Add(billboardSet.Count > 0 && HasAncestorIn(r.transform, billboardSet));
            }

            int n = kept.Count;
            renderers = kept.ToArray();
            transforms = new Transform[n];
            objects = new GameObject[n];
            lines = new LineRenderer[n];
            colorable = new bool[n];
            tracksTransform = new bool[n];
            visible = new bool[n];
            indexOf = new Dictionary<Renderer, int>(n);
            startVisible = new bool[n];
            startPosition = new Vector3[n];
            startScale = new Vector3[n];
            startRotation = new Quaternion[n];
            startColor0 = new Color[n];
            startColor1 = new Color[n];

            for (int i = 0; i < n; i++)
            {
                Renderer r = renderers[i];
                indexOf[r] = i;
                transforms[i] = r.transform;
                objects[i] = r.gameObject;
                tracksTransform[i] = !underBillboard[i];
                visible[i] = startVisible[i] = r.enabled && objects[i].activeInHierarchy;

                Transform t = transforms[i];
                startPosition[i] = t.position;
                startRotation[i] = t.rotation;
                startScale[i] = t.localScale;
                t.hasChanged = false;

                lines[i] = r as LineRenderer;
                if (lines[i] != null)
                {
                    colorable[i] = true;
                    startColor0[i] = lines[i].startColor;
                    startColor1[i] = lines[i].endColor;
                }
                else
                {
                    Material m = r.sharedMaterial;
                    colorable[i] = m != null && m.HasProperty(ColorId);
                    if (colorable[i]) startColor0[i] = m.color;
                }
            }

            startTime = Clock();
            RecordingHooks.ColorChanged += OnColorChanged;
            Recording = true;
            Capture();
        }

        private static bool HasAncestorIn(Transform t, HashSet<Transform> set)
        {
            if (set.Count == 0) return false;
            for (Transform p = t; p != null; p = p.parent)
                if (set.Contains(p)) return true;
            return false;
        }

        // Call once per frame while recording, after everything else has
        // moved (LateUpdate, late in the execution order).
        public void Capture()
        {
            if (!Recording) return;
            int frame = frames.Count;

            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null)
                {
                    ObjectsLost = true;
                    continue;
                }

                bool v = r.enabled && objects[i].activeInHierarchy;
                if (v != visible[i])
                {
                    visible[i] = v;
                    changes.Add(new Change { frame = frame, index = i, kind = v ? Kind.Show : Kind.Hide });
                }

                if (tracksTransform[i])
                {
                    Transform t = transforms[i];
                    if (t.hasChanged)
                    {
                        t.hasChanged = false;
                        changes.Add(new Change
                        {
                            frame = frame, index = i, kind = Kind.Move,
                            position = t.position, rotation = t.rotation, scale = t.localScale
                        });
                    }
                }
            }

            for (int i = 0; i < ui.Length; i++)
            {
                UnityEngine.UI.Graphic g = ui[i];
                if (g == null) continue;
                bool v = g.enabled && g.gameObject.activeInHierarchy;
                if (v != uiVisible[i])
                {
                    uiVisible[i] = v;
                    changes.Add(new Change { frame = frame, index = i, kind = v ? Kind.UiShow : Kind.UiHide });
                }
                if (uiText[i] != null)
                {
                    string s = TextOf(g);
                    if (s != uiText[i])
                    {
                        uiText[i] = s;
                        changes.Add(new Change { frame = frame, index = i, kind = Kind.UiText, text = s });
                    }
                }
            }

            Transform ct = camera.transform;
            frames.Add(new CameraSample
            {
                time = Clock() - startTime,
                position = ct.position,
                rotation = ct.rotation,
                orthographic = camera.orthographic,
                fieldOfView = camera.fieldOfView,
                orthographicSize = camera.orthographicSize,
                near = camera.nearClipPlane,
                far = camera.farClipPlane
            });
        }

        // A text graphic's text (null for anything else, which isn't tracked).
        private static string TextOf(UnityEngine.UI.Graphic g)
        {
            if (g is UnityEngine.UI.Text t) return t.text ?? "";
            if (g is TMPro.TMP_Text tmp) return tmp.text ?? "";
            return null;
        }

        private static void SetText(UnityEngine.UI.Graphic g, string s)
        {
            if (g is UnityEngine.UI.Text t) t.text = s;
            else if (g is TMPro.TMP_Text tmp) tmp.text = s;
        }

        private void OnColorChanged(Renderer r)
        {
            if (!Recording || !indexOf.TryGetValue(r, out int i) || !colorable[i]) return;
            var change = new Change { frame = frames.Count, index = i, kind = Kind.Recolor };
            if (lines[i] != null)
            {
                change.color0 = lines[i].startColor;
                change.color1 = lines[i].endColor;
            }
            else
            {
                change.color0 = r.sharedMaterial.color;
            }
            changes.Add(change);
        }

        public void End()
        {
            if (!Recording) return;
            Capture();
            Recording = false;
            RecordingHooks.ColorChanged -= OnColorChanged;
        }

        // Drops the recording (and stops it, if it's running).
        public void Discard()
        {
            if (Recording) RecordingHooks.ColorChanged -= OnColorChanged;
            Recording = false;
            frames.Clear();
            changes.Clear();
        }

        // ---- Replay ----

        private bool[] savedEnabled;
        private bool[] savedForceOff;
        private Vector3[] savedPosition, savedScale;
        private Quaternion[] savedRotation;
        private Color[] savedColor0, savedColor1;
        private List<GameObject> activated;
        private bool[] savedUiEnabled, savedUiCull;
        private string[] savedUiText;
        private CameraSample savedCamera;
        private int nextFrame, nextChange;

        // Saves the scene as it is now and puts it back to how it was when
        // the recording started. Every recorded renderer is switched on (and
        // any inactive object holding one activated) so that showing and
        // hiding during replay only needs Renderer.forceRenderingOff.
        public void BeginReplay()
        {
            int n = renderers.Length;
            savedEnabled = new bool[n];
            savedForceOff = new bool[n];
            savedPosition = new Vector3[n];
            savedScale = new Vector3[n];
            savedRotation = new Quaternion[n];
            savedColor0 = new Color[n];
            savedColor1 = new Color[n];
            savedCamera = SampleCamera();

            var toActivate = new HashSet<GameObject>();
            for (int i = 0; i < n; i++)
            {
                Renderer r = renderers[i];
                if (r == null) continue;
                savedEnabled[i] = r.enabled;
                savedForceOff[i] = r.forceRenderingOff;
                Transform t = transforms[i];
                savedPosition[i] = t.position;
                savedRotation[i] = t.rotation;
                savedScale[i] = t.localScale;
                if (lines[i] != null)
                {
                    savedColor0[i] = lines[i].startColor;
                    savedColor1[i] = lines[i].endColor;
                }
                else if (colorable[i])
                {
                    savedColor0[i] = r.sharedMaterial.color;
                }

                for (Transform p = t; p != null; p = p.parent)
                    if (!p.gameObject.activeSelf) toActivate.Add(p.gameObject);
            }

            savedUiEnabled = new bool[ui.Length];
            savedUiCull = new bool[ui.Length];
            savedUiText = new string[ui.Length];
            for (int i = 0; i < ui.Length; i++)
            {
                UnityEngine.UI.Graphic g = ui[i];
                if (g == null) continue;
                savedUiEnabled[i] = g.enabled;
                savedUiCull[i] = g.canvasRenderer.cull;
                savedUiText[i] = TextOf(g);
                for (Transform p = g.transform; p != null; p = p.parent)
                    if (!p.gameObject.activeSelf) toActivate.Add(p.gameObject);
            }

            activated = new List<GameObject>(toActivate);
            foreach (GameObject go in activated) go.SetActive(true);

            for (int i = 0; i < ui.Length; i++)
            {
                UnityEngine.UI.Graphic g = ui[i];
                if (g == null) continue;
                // Shown or hidden by the Graphic itself: CanvasRenderer.cull is
                // reset whenever the UI rebuilds.
                g.enabled = uiStartVisible[i];
                if (uiStartText[i] != null) SetText(g, uiStartText[i]);
            }

            for (int i = 0; i < n; i++)
            {
                Renderer r = renderers[i];
                if (r == null) continue;
                r.enabled = true;
                r.forceRenderingOff = !startVisible[i];
                if (tracksTransform[i])
                {
                    transforms[i].SetPositionAndRotation(startPosition[i], startRotation[i]);
                    transforms[i].localScale = startScale[i];
                }
                if (lines[i] != null)
                {
                    lines[i].startColor = startColor0[i];
                    lines[i].endColor = startColor1[i];
                }
                else if (colorable[i])
                {
                    r.sharedMaterial.color = startColor0[i];
                }
            }

            nextFrame = 0;
            nextChange = 0;
        }

        // Puts the scene as it was `t` seconds into the recording (t only
        // ever increases between BeginReplay and EndReplay).
        public void ReplayTo(float t)
        {
            while (nextFrame < frames.Count && frames[nextFrame].time <= t)
            {
                while (nextChange < changes.Count && changes[nextChange].frame <= nextFrame)
                {
                    Apply(changes[nextChange]);
                    nextChange++;
                }
                nextFrame++;
            }

            // The camera between the two recorded frames around t.
            int j = Mathf.Max(nextFrame - 1, 0);
            CameraSample a = frames[j];
            CameraSample b = j + 1 < frames.Count ? frames[j + 1] : a;
            float span = b.time - a.time;
            float u = span > 1e-6f ? Mathf.Clamp01((t - a.time) / span) : 0f;
            ApplyCamera(a, b, u);
        }

        private void Apply(Change c)
        {
            if (c.kind == Kind.UiShow || c.kind == Kind.UiHide || c.kind == Kind.UiText)
            {
                UnityEngine.UI.Graphic g = ui[c.index];
                if (g == null) return;
                if (c.kind == Kind.UiText) SetText(g, c.text);
                else g.enabled = c.kind == Kind.UiShow;
                return;
            }

            Renderer r = renderers[c.index];
            if (r == null) return;
            switch (c.kind)
            {
                case Kind.Show: r.forceRenderingOff = false; break;
                case Kind.Hide: r.forceRenderingOff = true; break;
                case Kind.Move:
                    transforms[c.index].SetPositionAndRotation(c.position, c.rotation);
                    transforms[c.index].localScale = c.scale;
                    break;
                case Kind.Recolor:
                    if (lines[c.index] != null)
                    {
                        lines[c.index].startColor = c.color0;
                        lines[c.index].endColor = c.color1;
                    }
                    else
                    {
                        r.sharedMaterial.color = c.color0;
                    }
                    break;
            }
        }

        private void ApplyCamera(CameraSample a, CameraSample b, float u)
        {
            camera.transform.SetPositionAndRotation(Vector3.Lerp(a.position, b.position, u),
                                                    Quaternion.Slerp(a.rotation, b.rotation, u));
            camera.orthographic = a.orthographic;
            camera.fieldOfView = Mathf.Lerp(a.fieldOfView, b.fieldOfView, u);
            camera.orthographicSize = Mathf.Lerp(a.orthographicSize, b.orthographicSize, u);
            camera.nearClipPlane = a.near;
            camera.farClipPlane = a.far;
        }

        private CameraSample SampleCamera()
        {
            Transform ct = camera.transform;
            return new CameraSample
            {
                position = ct.position, rotation = ct.rotation, orthographic = camera.orthographic,
                fieldOfView = camera.fieldOfView, orthographicSize = camera.orthographicSize,
                near = camera.nearClipPlane, far = camera.farClipPlane
            };
        }

        // Puts everything back as BeginReplay found it.
        public void EndReplay()
        {
            if (savedEnabled == null) return;
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null) continue;
                Transform t = transforms[i];
                t.SetPositionAndRotation(savedPosition[i], savedRotation[i]);
                t.localScale = savedScale[i];
                if (lines[i] != null)
                {
                    lines[i].startColor = savedColor0[i];
                    lines[i].endColor = savedColor1[i];
                }
                else if (colorable[i])
                {
                    r.sharedMaterial.color = savedColor0[i];
                }
                r.forceRenderingOff = savedForceOff[i];
                r.enabled = savedEnabled[i];
                t.hasChanged = false;
            }
            for (int i = 0; i < ui.Length; i++)
            {
                UnityEngine.UI.Graphic g = ui[i];
                if (g == null) continue;
                if (savedUiText[i] != null) SetText(g, savedUiText[i]);
                g.canvasRenderer.cull = savedUiCull[i];
                g.enabled = savedUiEnabled[i];
            }
            foreach (GameObject go in activated)
                if (go != null) go.SetActive(false);
            ApplyCamera(savedCamera, savedCamera, 0f);
            savedEnabled = null;
            activated = null;
        }
    }
}
