#if VIRTUE_DEV
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using VirtueCore.Recording;
using VirtueCore.Shared;

// Development builds only: renders a store trailer with nobody at the
// controls. Launched with
//   "VIRTUE.exe" -storeVideo <spec.json>
// A title card (an image) fades in from black, dissolves into the first
// scene, each scene dissolves into the next, and the last one into the card,
// which fades out to black. Each scene loads a model and its events (each
// event slowed to play across the scene, or several cued one after another),
// and moves the camera along a sampled path, or from a starting
// pose (file coordinates, like a tour camera): around the focus ("orbit",
// degrees), up or down ("rise", degrees of elevation), in or out ("dolly",
// end distance over start distance), the view turning in place ("turn") and
// the focus moving ("pan", file coordinates). The expand slider can move too
// (explode -> explodeTo). A label image (the frame's size, transparent) is
// drawn over the scene.
//
// Game time runs at exactly 1/fps a frame (Time.captureFramerate), so the
// events animate at their usual speed in the video however long a frame takes
// to render. Frames are rendered off-screen like the store screenshots
// (supersampled) and encoded by the recorder's video sink.
// "stills": true saves each scene's first, middle and last frame as PNGs next
// to "out" instead, to check the camera paths quickly.
public partial class StoreShotsDev
{
    [Serializable] private class VScene
    {
        public string model; public string events; public int @event; public bool eventsFirst;
        public float[] pos; public float[] focus; public float fov;
        public float[] fitBox; public bool hideOutside;
        public float explode = 1f; public float explodeTo = -1f;
        public float duration = 7f;
        public float orbit; public float rise; public float dolly = 1f; public float turn; public float[] pan;
        // Where the move starts, relative to pos (to carry on from the
        // previous scene's last pose): degrees around, degrees up, distance factor.
        public float orbitFrom; public float riseFrom; public float dollyFrom = 1f;
        public float ease = 0.3f;   // 0: constant speed; 1: eased in and out
        public bool hud; public bool logo = true; public string label;

        // Files hidden from the dropdowns, by reference (folder/name.json
        // under Models or Events), instead of "model" / "events".
        public string modelFile; public string eventFile;
        // Which parts to show: those of a tour's scene (file under Tours, scene index).
        public string tour; public int tourScene = -1;
        public float near = -1f; public float far = -1f;
        // A camera path instead of the orbit moves: samples of (seconds,
        // position xyz, focus xyz) in file coordinates, flattened.
        public float[] path;
        // The events: each cue starts one at "start", its collision at
        // "collide" and its last moment at "end" (scene seconds), the speed
        // and the time before set to fit. No cues: one event, "event",
        // from the start, colliding at "collide", ending at "end"
        // (negative: "endBefore" seconds before the scene ends).
        public List<VCue> cues = new List<VCue>();
        public float collide = 0.9f; public float end = -1f; public float endBefore = 0.6f;
        // Labels shown for part of the scene (fading in and out).
        public List<VLabel> labels = new List<VLabel>();
        // Parts outlined for a while, one after another, each with a name
        // label kept just above it on screen (left out where it would
        // overlap another label or the scene's title).
        public List<VPart> parts = new List<VPart>();
        public float explodeTime = -1f;   // > 0: the expand slider's move takes this long, from the start
    }

    // A part to outline: by position in the model file ("parts", named by
    // the "label" image), or by file tag ("tags", e.g. "ePIC/ePIC: Solenoid
    // Magnet"), which instead shows the app's own name tags of its objects,
    // as a tour scene listing them in objects.outline and objects.name_tags.
    [Serializable] private class VPart { public string label; public int[] parts; public string[] tags; public float from; public float to; public float fade = 0.4f; }

    [Serializable] private class VCue { public int @event; public float start; public float collide = 0.9f; public float end = 5f; }
    [Serializable] private class VLabel { public string path; public float from; public float to = 1e9f; public float fade = 0.4f; }

    [Serializable] private class VSpec
    {
        public string @out; public int width = 1920; public int height = 1080; public int fps = 60;
        public string card; public float cardIn = 0.8f; public float cardHold = 2.4f; public float endHold = 2.6f; public float cardOut = 1.2f;
        public float dissolve = 0.8f;
        public bool stills; public int only = -1;
        public float stillsEvery;   // > 0: stills every so many seconds instead of first, middle, last
        public float stillsUntil = -1f;   // > 0: (with stillsEvery) only a scene's first so many seconds
        public List<VScene> scenes = new List<VScene>();
    }

    private IEnumerator RunVideo()
    {
        Debug.Log("[StoreVideo] started, spec " + videoPath);
        VSpec spec;
        try { spec = JsonUtility.FromJson<VSpec>(File.ReadAllText(videoPath)); }
        catch (Exception e) { Debug.LogError("[StoreVideo] bad spec: " + e.Message); Application.Quit(1); yield break; }

        yield return new WaitForSecondsRealtime(3f);
        models = FindAnyObjectByType<ComponentMaker>();
        events = FindAnyObjectByType<EventLoader>();
        player = FindAnyObjectByType<PlayerController>();
        cameraController = FindAnyObjectByType<CameraController>();
        Camera cam = cameraController != null && cameraController.mainCamera != null ? cameraController.mainCamera : Camera.main;
        Texture2D logo = Resources.Load<Texture2D>("RecorderLogo");
        var hud = new HudLayer(GameObject.FindGameObjectsWithTag("HUD"));
        SavedSettings.Suspended = true;
        // Events play only when a scene starts them.
        events.autoAnimate = false;

        int W = spec.width, H = spec.height, fps = spec.fps;
        int R(float seconds) => Mathf.Max(0, Mathf.RoundToInt(seconds * fps));
        int D = R(spec.dissolve);
        string outPath = Path.GetFullPath(spec.@out);
        Directory.CreateDirectory(Path.GetDirectoryName(outPath));
        bool stills = spec.stills || spec.only >= 0;

        var frames = new VideoFrames(W, H);
        byte[] card = spec.card != null ? frames.LoadImage(spec.card) : frames.Black();
        IFrameSink sink = null;
        if (!stills)
        {
            sink = FrameSinks.OpenVideo(Path.ChangeExtension(outPath, null), W, H, fps, out string note);
            if (note != null) Debug.LogWarning("[StoreVideo] " + note);
        }

        Time.captureFramerate = fps;
        int written = 0;
        void Write(byte[] px) { sink.Write(px); written++; }
        var tail = new List<byte[]>();

        if (!stills)
        {
            int n = R(spec.cardIn);
            for (int k = 0; k < n; k++) Write(VideoFrames.Scale(card, (k + 1f) / n));
            for (int k = R(spec.cardHold); k > 0; k--) Write(card);
            for (int k = 0; k < D; k++) tail.Add(card);
        }

        for (int si = 0; si < spec.scenes.Count; si++)
        {
            if (spec.only >= 0 && si != spec.only) continue;
            VScene sc = spec.scenes[si];
            float t0 = Time.realtimeSinceStartup;
            bool ok = true;
            float defaultFov = cam.fieldOfView, defaultNear = cam.nearClipPlane, defaultFar = cam.farClipPlane;
            if (sc.near > 0f) cam.nearClipPlane = sc.near;
            if (sc.far > 0f) cam.farClipPlane = sc.far;
            // Parts outlined by tag show the app's name tags: as in a tour,
            // the model is built with tags for only those objects.
            var tagParts = new List<VPart>();
            var tagNames = new HashSet<string>();
            foreach (VPart p in sc.parts)
                if (p.tags != null && p.tags.Length > 0)
                {
                    tagParts.Add(p);
                    foreach (string g in p.tags) tagNames.Add(g.Substring(g.LastIndexOf('/') + 1));
                }
            if (tagParts.Count > 0)
            {
                VirtueCore.Events.NameTagLabel.InTour = true;
                VirtueCore.Events.NameTagLabel.TourTags = true;
                VirtueCore.Events.NameTagLabel.TourStaticTags = c =>
                {
                    if (c?.tags != null) foreach (string g in c.tags) if (g != null && tagNames.Contains(g)) return true;
                    return c != null && !string.IsNullOrEmpty(c.group) && tagNames.Contains(c.group);
                };
            }
            yield return SetUpScene(sc, cam, r => ok = r);
            if (!ok)
            {
                Debug.LogError("[StoreVideo] scene " + si + " failed");
                if (tagParts.Count > 0) VirtueCore.Events.NameTagLabel.InTour = false;
                continue;
            }
            var labels = new List<(Texture2D tex, VLabel when)>();
            if (sc.label != null) labels.Add((VideoFrames.LoadTexture(sc.label), new VLabel { from = -1f, fade = 0f }));
            foreach (VLabel l in sc.labels) labels.Add((VideoFrames.LoadTexture(l.path), l));
            // Outlined parts: their name labels and renderers.
            var partLabels = new List<(Texture2D tex, VPart part, List<Renderer> renderers)>();
            foreach (VPart p in sc.parts)
                if (p.tags == null || p.tags.Length == 0) partLabels.Add((VideoFrames.LoadTexture(p.label), p, PartRenderers(p.parts)));
            string outlined = null;
            bool outlines = partLabels.Count > 0 || tagParts.Count > 0;
            if (outlines) PrepareOutlines(true);

            int N = Mathf.Max(2, R(sc.duration));
            // The events, by the frame each starts on; the first is already
            // set up and started by SetUpScene.
            List<VCue> cues = Cues(sc);
            var cueFrames = new List<int>();
            foreach (VCue c in cues) cueFrames.Add(R(c.start));
            var nextTail = new List<byte[]>();
            int everyFrames = spec.stillsEvery > 0f ? Mathf.Max(1, R(spec.stillsEvery)) : 0;
            for (int f = 0; f < N; f++)
            {
                float u = f / (N - 1f), t = f / (float)fps;
                for (int ci = 1; ci < cues.Count; ci++)
                {
                    // The timing two frames ahead (EventLoader reads it each
                    // frame), then the event.
                    if (f == Mathf.Max(0, cueFrames[ci] - 2)) SetTiming(cues[ci]);
                    if (f == cueFrames[ci]) StartCue(cues[ci]);
                }
                if (sc.explodeTo >= 0f)
                {
                    float ue = sc.explodeTime > 0f ? Mathf.Clamp01(t / sc.explodeTime) : u;
                    SetExplode(Mathf.Lerp(sc.explode, sc.explodeTo, Ease(ue, 0.8f)));
                }
                if (outlines)
                {
                    // The outlines (and, by tag, name tags) of the parts
                    // showing now (outlines fade over half a second).
                    var on = new List<int>();
                    var onTags = new List<string>();
                    foreach (VPart p in sc.parts)
                    {
                        if (t < p.from || t >= p.to) continue;
                        if (p.tags != null && p.tags.Length > 0) onTags.AddRange(p.tags);
                        else if (p.parts != null) on.AddRange(p.parts);
                    }
                    string key = string.Join(",", on) + "|" + string.Join("|", onTags);
                    if (key != outlined)
                    {
                        outlined = key;
                        var ms = new VirtueCore.Tours.ModelSettings { all_components = true };
                        ms.lines_active.AddRange(on);
                        ms.line_groups.AddRange(onTags);
                        ms.tag_groups.AddRange(onTags);
                        models.ActivateComponents(ms);
                    }
                }
                // On a path, the player and camera rig follow too, so parts
                // are culled by distance from where the camera really is.
                if (sc.path != null && sc.path.Length >= 14) PathPose(cam, sc.path, t, true);
                yield return new WaitForEndOfFrame();
                bool needed = !stills || (everyFrames > 0 ? (f % everyFrames == 0 || f == N - 1) && (spec.stillsUntil <= 0f || t <= spec.stillsUntil)
                                                          : (f == 0 || f == N / 2 || f == N - 1));
                if (!needed) continue;
                if (sc.fov > 0f) cam.fieldOfView = sc.fov;
                if (sc.path != null && sc.path.Length >= 14) PathPose(cam, sc.path, t, false); else Pose(cam, sc, u);
                var shown = new List<(Texture2D, Rect, float)>();
                var leaders = new List<(Vector2, Vector2, float)>();
                var taken = new List<Rect>();
                foreach (var (tex, when) in labels)
                {
                    float a = when.fade > 0f ? Mathf.Clamp01(Mathf.Min(t - when.from, when.to - t) / when.fade) : (t >= when.from && t <= when.to ? 1f : 0f);
                    if (a > 0f) shown.Add((tex, new Rect(0, 0, W, H), a));
                }
                if (partLabels.Count > 0)
                {
                    // The title (top left) and the logo (bottom right) stay clear.
                    taken.Add(new Rect(0, 0, W * 0.36f, H * 0.11f));
                    taken.Add(new Rect(W * 0.8f, H * 0.88f, W * 0.2f, H * 0.12f));
                    cam.aspect = (float)W / H;
                    foreach (var (tex, p, renderers) in partLabels)
                    {
                        float a = Mathf.Clamp01(Mathf.Min(t - p.from, p.to - t) / p.fade);
                        if (a <= 0f) continue;
                        var placed = LabelPlace(cam, p, renderers, tex.width, tex.height, W, H, taken);
                        if (placed == null) continue;
                        Rect r = placed.Value.rect;
                        Vector2 anchor = placed.Value.anchor;
                        taken.Add(r);
                        shown.Add((tex, r, a));
                        // The leader: from the label's near edge to the part.
                        var from = new Vector2(Mathf.Clamp(anchor.x, r.xMin + 6f, r.xMax - 6f), anchor.y < r.yMin ? r.yMin : r.yMax);
                        leaders.Add((from, anchor, a));
                    }
                    cam.ResetAspect();
                }
                byte[] px = frames.Render(cam, sc.hud ? hud : null, sc.logo ? logo : null, shown, leaders);
                if (stills && partLabels.Count > 0)
                {
                    foreach (var (_, p, rs) in partLabels)
                    {
                        if (t < p.from || t >= p.to || rs.Count == 0) continue;
                        int all = 0, active = 0; float alpha = -1f, width = -1f;
                        var seen = new HashSet<Transform>();
                        foreach (Renderer r in rs)
                        {
                            Transform root = r.transform;
                            if (!seen.Add(root)) continue;
                            foreach (LineRenderer lr in root.GetComponentsInChildren<LineRenderer>(true))
                            {
                                all++;
                                if (lr.gameObject.activeInHierarchy && lr.enabled) { active++; alpha = lr.startColor.a; width = lr.startWidth; }
                            }
                        }
                        Debug.Log($"[StoreVideo] t {t:0.0} {Path.GetFileName(p.label)}: lines {active}/{all} active, alpha {alpha:0.00}, width {width:0.0000}");
                    }
                }
                if (stills)
                {
                    string tag =everyFrames > 0 ? $"t{t:00.0}" : (f == 0 ? "a" : f == N - 1 ? "c" : "b");
                    string png = Path.Combine(Path.GetDirectoryName(outPath), $"scene{si:00}_{tag}.png");
                    FrameSinks.SavePng(png, px, W, H);
                    continue;
                }
                if (f < D && tail.Count == D) px = VideoFrames.Blend(tail[f], px, (f + 1f) / (D + 1f));
                if (f >= N - D) nextTail.Add(px); else Write(px);
            }
            cam.fieldOfView = defaultFov; cam.nearClipPlane = defaultNear; cam.farClipPlane = defaultFar;
            tail = nextTail;
            foreach (var (tex, _) in labels) Destroy(tex);
            foreach (var (tex, _, _) in partLabels) Destroy(tex);
            if (outlines) PrepareOutlines(false);
            if (tagParts.Count > 0) VirtueCore.Events.NameTagLabel.InTour = false;
            ShowHidden();
            Debug.Log($"[StoreVideo] scene {si + 1}/{spec.scenes.Count} '{models.detectorText.text}' {N} frames in {Time.realtimeSinceStartup - t0:0}s");
        }

        if (!stills)
        {
            for (int k = 0; k < D && k < tail.Count; k++) Write(VideoFrames.Blend(tail[k], card, (k + 1f) / (D + 1f)));
            for (int k = R(spec.endHold); k > 0; k--) Write(card);
            int n = R(spec.cardOut);
            for (int k = 0; k < n; k++) Write(VideoFrames.Scale(card, 1f - (k + 1f) / n));
            try
            {
                sink.Finish();
                Debug.Log($"[StoreVideo] wrote {outPath}: {written} frames, {written / (float)fps:0.00}s");
            }
            catch (Exception e) { Debug.LogError("[StoreVideo] encoder: " + e); }
        }

        Time.captureFramerate = 0;
        // Playback back to the files' own timing.
        events.videoSpeed = -1f;
        events.videoBefore = -1f;
        frames.Dispose();
        hud.Dispose();
        Debug.Log("[StoreVideo] done");
        Application.Quit(0);
    }

    private IEnumerator SetUpScene(VScene sc, Camera cam, Action<bool> done)
    {
        float t0 = Time.realtimeSinceStartup;
        Func<bool> timedOut = () => Time.realtimeSinceStartup - t0 > 180f;
        ShowHidden();
        if (events.Looping) events.StopLoop();
        yield return new WaitUntil(() => (!events.loadingEvent && events.activeCoroutines == 0) || timedOut());
        // Back to the files' own timing before anything loads: the glow is
        // readied as it will start, at the playback rate of the moment
        // (GlowBatch.Prepare), and the last scene's cue left a scene loaded
        // after another with keys worked out for that rate -- the Milky Way
        // after the EIC complex at 100 times its own, its first keys 44 Myr
        // apart and the inner stars swinging about for seconds.
        events.videoSpeed = -1f;
        events.videoBefore = -1f;
        // An event file can name its own model, which then replaces the one
        // chosen: "eventsFirst" loads the events, then the model (a scene
        // model such as the IP6 Menagerie, shown with ePIC's events).
        for (int step = 0; step < 2; step++)
        {
            bool modelStep = (step == 0) != sc.eventsFirst;
            if (modelStep && !string.IsNullOrEmpty(sc.modelFile))
            {
                models.LoadModelFile(sc.modelFile);
                yield return null;
                yield return new WaitUntil(() => !models.loadingModel || timedOut());
                yield return null;
            }
            else if (modelStep && !string.IsNullOrEmpty(sc.model))
            {
                if (!Select(models, models.fileDropdown, sc.model)) { Debug.LogError("[StoreVideo] no model " + sc.model); done(false); yield break; }
                yield return null;
                yield return new WaitUntil(() => !models.loadingModel || timedOut());
                yield return null;
            }
            if (!modelStep && !string.IsNullOrEmpty(sc.eventFile))
            {
                yield return new WaitUntil(() => (!events.loadingEvent && events.activeCoroutines == 0) || timedOut());
                events.LoadEventFile(sc.eventFile);
                yield return null;
            }
            else if (!modelStep && !string.IsNullOrEmpty(sc.events))
            {
                yield return new WaitUntil(() => (!events.loadingEvent && events.activeCoroutines == 0) || timedOut());
                if (!Select(events, events.fileDropdown, sc.events)) { Debug.LogError("[StoreVideo] no events " + sc.events); done(false); yield break; }
                yield return null;
            }
            yield return new WaitUntil(() => (!events.loadingEvent && events.activeCoroutines == 0 && !models.loadingModel) || timedOut());
            yield return null;
        }

        events.StopLoop();
        events.StartClearHits();
        yield return new WaitUntil(() => events.activeCoroutines == 0 || timedOut());

        SetExplode(sc.explode);
        yield return null;
        if (!string.IsNullOrEmpty(sc.tour) && sc.tourScene >= 0)
        {
            // The parts a tour scene shows (they fade in over half a second).
            // (a 4.0.0 tour by its path under StreamingAssets, beside its
            // world; an older one under Tours)
            string tourPath = Path.Combine(Application.streamingAssetsPath, sc.tour);
            if (!File.Exists(tourPath)) tourPath = Path.Combine(Application.streamingAssetsPath, "Tours", sc.tour);
            var tour = VirtueCore.Tours.TourFile.FromJson(File.ReadAllText(tourPath), tourPath);
            models.ActivateComponents(tour.scenes[sc.tourScene].model_settings);
            for (int k = 0; k < 60; k++) yield return null;
        }
        if (sc.hideOutside && sc.fitBox != null && sc.fitBox.Length == 6) HideOutside(sc.fitBox);

        currentUp = Vector3.up;
        if (sc.fov > 0f) cam.fieldOfView = sc.fov;
        if (sc.path != null && sc.path.Length >= 14) PathPose(cam, sc.path, 0f, true);
        else Apply(cam, FromFile(sc.pos), FromFile(sc.focus));

        bool hasEvents = !string.IsNullOrEmpty(sc.events) || !string.IsNullOrEmpty(sc.eventFile);
        if (!hasEvents)
        {
            // No events: a model's own event file may have been loaded with
            // it; let it finish, then clear it.
            yield return new WaitUntil(() => (!events.loadingEvent && events.activeCoroutines == 0) || timedOut());
            events.StopLoop();
            events.StartClearHits();
            yield return new WaitUntil(() => events.activeCoroutines == 0 || timedOut());
        }
        else
        {
            // Each event is slowed down to play across its part of the
            // scene: the collision just after the dissolve in, the last of
            // it near the end. The time after the collision is the file's.
            events.videoSpeed = -1f;
            events.videoBefore = -1f;
            yield return null;
            fileAfter = GetFloat("timeAfterCollision");
            yield return new WaitUntil(() => (!events.loadingEvent && events.activeCoroutines == 0) || timedOut());
            if (events.Looping) events.StopLoop();
            yield return new WaitUntil(() => events.activeCoroutines == 0 || timedOut());
            VCue first = Cues(sc)[0];
            SetTiming(first);
            yield return null;
            yield return null;
            // AnimateHits does nothing while the events are busy.
            yield return new WaitUntil(() => (!events.loadingEvent && events.activeCoroutines == 0) || timedOut());
            StartCue(first);
        }
        done(true);
    }

    private float fileAfter;

    private List<VCue> Cues(VScene sc)
    {
        if (sc.cues != null && sc.cues.Count > 0) return sc.cues;
        if (string.IsNullOrEmpty(sc.events) && string.IsNullOrEmpty(sc.eventFile)) return new List<VCue>();
        return new List<VCue> { new VCue { @event = sc.@event, start = 0f, collide = sc.collide, end = sc.end > 0f ? sc.end : sc.duration - sc.endBefore } };
    }

    // Speed and time before for a cue: the collision (collide - start)
    // seconds after it starts, the file's time after it lasting until "end".
    private void SetTiming(VCue c)
    {
        float secondsPerNs = Mathf.Max(0.01f, c.end - c.collide) / Mathf.Max(1e-6f, fileAfter);
        float speed = 0.299792f / secondsPerNs, before = Mathf.Max(0f, c.collide - c.start) / secondsPerNs;
        events.videoSpeed = speed;
        events.videoBefore = before;
    }

    private void StartCue(VCue c)
    {
        if (events.loadingEvent || events.activeCoroutines > 0)
            Debug.LogWarning($"[StoreVideo] event {c.@event} cued while the events are busy");
        typeof(VirtueCore.SceneLoading.EventLoaderBase).GetField("iEvt", Any).SetValue(events, c.@event);
        events.AnimateHits();
        bool animating = (bool)typeof(VirtueCore.SceneLoading.EventLoaderBase).GetField("animating", Any).GetValue(events);
        Debug.Log($"[StoreVideo] event {c.@event} at {c.start:0.00}s: speed {GetFloat("speed"):0.####}, before {GetFloat("timeBeforeCollision"):0.###} ns, after {GetFloat("timeAfterCollision"):0.###} ns, animating {animating}");
    }

    // The camera at t seconds along a path of (t, position, focus) samples
    // in file coordinates (Catmull-Rom between them). With "rig", the
    // player and camera rig move there too.
    private void PathPose(Camera cam, float[] path, float t, bool rig)
    {
        int n = path.Length / 7;
        int i = 0;
        while (i < n - 2 && path[(i + 1) * 7] <= t) i++;
        float t0 = path[i * 7], t1 = path[(i + 1) * 7];
        float s = t1 > t0 ? Mathf.Clamp01((t - t0) / (t1 - t0)) : 0f;
        Vector3 P(int k, int o) { k = Mathf.Clamp(k, 0, n - 1); return FromFile(new[] { path[k * 7 + o], path[k * 7 + o + 1], path[k * 7 + o + 2] }); }
        Vector3 CR(int o)
        {
            Vector3 a = P(i - 1, o), b = P(i, o), c = P(i + 1, o), d = P(i + 2, o);
            return 0.5f * (2f * b + (c - a) * s + (2f * a - 5f * b + 4f * c - d) * s * s + (3f * b - a - 3f * c + d) * s * s * s);
        }
        Vector3 pos = CR(1), focus = CR(4);
        // No recentering: Desktop's models aren't registered with
        // WorldOrigin (only Lite's are), and ~1 mm float steps 8 km out are
        // far below a pixel at the tens of metres the camera keeps.
        if (rig)
        {
            Vector3 p = WorldOrigin.ToRender(pos);
            player.TeleportPlayerTo(p);
            cameraController.SnapTargetTo(WorldOrigin.ToRender(focus), p);
        }
        cam.transform.position = WorldOrigin.ToRender(pos);
        cam.transform.rotation = Quaternion.LookRotation(focus - pos, Vector3.up);
    }

    // Outlines are built switched off. As a tour does, switch them all on,
    // transparent, so ActivateComponents can fade some in (start = true);
    // afterwards (start = false) back off, opaque, as built.
    private void PrepareOutlines(bool start)
    {
        var lines = (List<GameObject>)typeof(VirtueCore.SceneLoading.ComponentMakerBase).GetField("lineObjects", Any).GetValue(models);
        foreach (GameObject go in lines)
        {
            if (go == null) continue;
            LineRenderer lr = go.GetComponent<LineRenderer>();
            if (lr != null)
            {
                Color s = lr.startColor, e = lr.endColor;
                s.a = e.a = start ? 0f : 1f;
                lr.startColor = s; lr.endColor = e;
                lr.enabled = true;
            }
            go.SetActive(start);
        }
        // The fade's recorded alphas no longer hold.
        typeof(VirtueCore.SceneLoading.ComponentMakerBase).GetField("componentFadeCache", Any).SetValue(models, null);
        Debug.Log($"[StoreVideo] outlines {(start ? "ready" : "put back")}: {lines.Count}");
    }

    // The mesh renderers of parts given by their position in the model file.
    private List<Renderer> PartRenderers(int[] positions)
    {
        var lookup = (VirtueCore.Models.PartLookup)typeof(VirtueCore.SceneLoading.ComponentMakerBase).GetField("partLookup", Any).GetValue(models);
        var parts = new HashSet<int>();
        VirtueCore.Models.PartLookup.ResolveInto(lookup, positions, null, false, parts);
        var list = new List<Renderer>();
        // (the lookup gives pieces, one per file object: their parts)
        var whole = new HashSet<int>();
        foreach (int p in parts) whole.Add(lookup != null && p >= 0 && p < lookup.PieceCount ? lookup.PieceParts[p] : p);
        foreach (int i in whole)
        {
            if (i < 0 || i >= models.detectorParts.Count || models.detectorParts[i] == null) continue;
            foreach (Renderer r in models.detectorParts[i].GetComponentsInChildren<Renderer>(true))
                if (!(r is LineRenderer)) list.Add(r);
        }
        if (list.Count == 0) Debug.LogWarning("[StoreVideo] no renderers for parts " + string.Join(",", positions));
        return list;
    }

    // Mesh vertices (local, at most ~1500 a renderer) for finding where
    // a part's outline is on screen.
    private readonly Dictionary<Renderer, Vector3[]> vertexCache = new Dictionary<Renderer, Vector3[]>();

    private Vector3[] LocalVertices(Renderer r)
    {
        if (vertexCache.TryGetValue(r, out Vector3[] v)) return v;
        Mesh mesh = r.GetComponent<MeshFilter>() != null ? r.GetComponent<MeshFilter>().sharedMesh : null;
        Vector3[] all = mesh != null && mesh.isReadable ? mesh.vertices : new Vector3[0];
        int step = Mathf.Max(1, all.Length / 1500);
        var list = new List<Vector3>();
        for (int i = 0; i < all.Length; i += step) list.Add(all[i]);
        if (list.Count == 0)
        {
            // No mesh to read: the bounds' corners.
            Bounds b = r.localBounds;
            for (int k = 0; k < 8; k++)
                list.Add(new Vector3((k & 1) == 0 ? b.min.x : b.max.x, (k & 2) == 0 ? b.min.y : b.max.y, (k & 4) == 0 ? b.min.z : b.max.z));
        }
        return vertexCache[r] = list.ToArray();
    }

    // The point on a part a label stays on: a mesh vertex (so it follows the
    // part as it explodes), and whether the label sits above or below it.
    private class LabelAnchor { public Renderer r; public Vector3 local; public bool above; }
    private readonly Dictionary<VPart, LabelAnchor> labelAnchors = new Dictionary<VPart, LabelAnchor>();

    // A label's place (pixels, top left origin) and the point on the part
    // its leader line goes to. The point found when the label first shows
    // is kept while it stays on screen and its label clear, so the label
    // follows the part instead of jumping between its extremes as the
    // camera moves. A new point: above the part's highest point on screen,
    // or below its lowest; nowhere if both overlap a place already taken
    // or leave the frame.
    private (Rect rect, Vector2 anchor)? LabelPlace(Camera cam, VPart part, List<Renderer> renderers, float lw, float lh, int W, int H, List<Rect> taken)
    {
        float leader = H * 0.045f;
        Rect? Fit(Vector2 a, bool above)
        {
            float cx = Mathf.Clamp(a.x, lw * 0.5f + 8f, W - lw * 0.5f - 8f);
            var r = new Rect(cx - lw * 0.5f, above ? a.y - leader - lh : a.y + leader, lw, lh);
            if (r.yMin < 4f || r.yMax > H - 4f) return null;
            foreach (Rect o in taken) if (o.Overlaps(r)) return null;
            return r;
        }
        bool Project(Renderer r, Vector3 local, out Vector2 p)
        {
            Vector3 v = cam.WorldToViewportPoint(r.transform.localToWorldMatrix.MultiplyPoint3x4(local));
            p = new Vector2(v.x * W, (1f - v.y) * H);
            return v.z > 0f && v.x >= 0f && v.x <= 1f && v.y >= 0f && v.y <= 1f;
        }

        if (labelAnchors.TryGetValue(part, out LabelAnchor kept) && kept.r != null && kept.r.enabled
            && kept.r.gameObject.activeInHierarchy && Project(kept.r, kept.local, out Vector2 kp))
        {
            Rect? r = Fit(kp, kept.above);
            if (r != null) return (r.Value, kp);
        }

        Vector2 top = new Vector2(0f, float.MaxValue), bottom = new Vector2(0f, float.MinValue);
        LabelAnchor topA = null, bottomA = null;
        foreach (Renderer rd in renderers)
        {
            if (rd == null || !rd.enabled || !rd.gameObject.activeInHierarchy) continue;
            foreach (Vector3 lv in LocalVertices(rd))
            {
                if (!Project(rd, lv, out Vector2 p)) continue;
                if (p.y < top.y) { top = p; topA = new LabelAnchor { r = rd, local = lv, above = true }; }
                if (p.y > bottom.y) { bottom = p; bottomA = new LabelAnchor { r = rd, local = lv, above = false }; }
            }
        }
        if (topA == null) return null;
        foreach (bool above in new[] { true, false })
        {
            Vector2 a = above ? top : bottom;
            Rect? r = Fit(a, above);
            if (r == null) continue;
            labelAnchors[part] = above ? topA : bottomA;
            return (r.Value, a);
        }
        return null;
    }

    private float GetFloat(string field) => (float)typeof(VirtueCore.SceneLoading.EventLoaderBase).GetField(field, Any).GetValue(events);

    private void SetExplode(float value)
    {
        if (models.explodeSlider != null) models.explodeSlider.value = value;
        var lastValue = typeof(VirtueCore.SceneLoading.ComponentMakerBase).GetField("lastSliderValue", Any);
        if (lastValue != null && !Mathf.Approximately((float)lastValue.GetValue(models), value)) models.Explode(value);
    }

    private static float Ease(float u, float amount)
    {
        float s = u * u * (3f - 2f * u);
        return Mathf.Lerp(u, s, amount);
    }

    // The camera u (0..1) of the way through the scene.
    private static void Pose(Camera cam, VScene sc, float u)
    {
        float e = Ease(u, sc.ease);
        Vector3 focus = FromFile(sc.focus);
        Vector3 offset = FromFile(sc.pos) - focus;
        if (sc.pan != null && sc.pan.Length == 3) focus += new Vector3(-sc.pan[0], sc.pan[1], sc.pan[2]) * e;
        float rise = sc.riseFrom + sc.rise * e;
        if (rise != 0f)
        {
            Vector3 axis = Vector3.Cross(offset, Vector3.up);
            if (axis.sqrMagnitude > 1e-8f) offset = Quaternion.AngleAxis(rise, axis.normalized) * offset;
        }
        offset = Quaternion.AngleAxis(sc.orbitFrom + sc.orbit * e, Vector3.up) * offset;
        offset *= sc.dollyFrom * Mathf.Pow(sc.dolly, e);
        Vector3 pos = focus + offset;
        Vector3 dir = focus - pos;
        if (sc.turn != 0f) dir = Quaternion.AngleAxis(sc.turn * e, Vector3.up) * dir;
        Vector3 p = WorldOrigin.ToRender(pos);
        cam.transform.position = p;
        cam.transform.rotation = Quaternion.LookRotation(dir, Vector3.up);
    }

    // Off-screen rendering at the video's size, with render targets kept
    // between frames. Frames are RGBA bytes, bottom row first.
    private sealed class VideoFrames : IDisposable
    {
        private readonly int w, h;
        private readonly RenderTexture large, output;
        private readonly Texture2D readback;

        public VideoFrames(int width, int height)
        {
            w = width; h = height;
            int ss = Mathf.Max(1, Mathf.Min(2, 16384 / Mathf.Max(w, h)));
            large = new RenderTexture(w * ss, h * ss, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
            output = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32) { filterMode = FilterMode.Bilinear };
            large.Create(); output.Create();
            readback = new Texture2D(w, h, TextureFormat.RGBA32, false);
        }

        public byte[] Black()
        {
            var px = new byte[w * h * 4];
            for (int i = 3; i < px.Length; i += 4) px[i] = 255;
            return px;
        }

        public static Texture2D LoadTexture(string path)
        {
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            t.LoadImage(File.ReadAllBytes(path));
            t.filterMode = FilterMode.Bilinear;
            return t;
        }

        // An image file scaled to the frame.
        public byte[] LoadImage(string path)
        {
            Texture2D t = LoadTexture(path);
            Graphics.Blit(t, output);
            Destroy(t);
            return Read();
        }

        // labels: textures drawn at pixel rects (top left origin).
        public byte[] Render(Camera camera, HudLayer hud, Texture2D logo, List<(Texture2D tex, Rect rect, float alpha)> labels,
                             List<(Vector2 from, Vector2 to, float alpha)> leaders = null)
        {
            RenderTexture previousTarget = camera.targetTexture;
            camera.targetTexture = large;
            camera.aspect = (float)w / h;
            camera.Render();
            camera.targetTexture = previousTarget;
            camera.ResetAspect();

            Graphics.Blit(large, output);
            if (hud != null)
            {
                hud.Attach();
                hud.RenderOnto(output);
                hud.Detach();
            }

            RenderTexture previousActive = RenderTexture.active;
            RenderTexture.active = output;
            GL.PushMatrix();
            GL.LoadPixelMatrix(0, w, h, 0);
            if (logo != null)
            {
                float lh = h * FrameCapture.LogoHeight;
                float lw = lh * logo.width / logo.height;
                float margin = h * FrameCapture.LogoMargin;
                Graphics.DrawTexture(new Rect(w - margin - lw, h - margin - lh, lw, lh), logo);
            }
            if (leaders != null && leaders.Count > 0) DrawLeaders(leaders);
            // DrawTexture's neutral colour is half grey.
            foreach (var (tex, rect, alpha) in labels)
                Graphics.DrawTexture(rect, tex, new Rect(0, 0, 1, 1), 0, 0, 0, 0, new Color(0.5f, 0.5f, 0.5f, 0.5f * alpha));
            GL.PopMatrix();
            RenderTexture.active = previousActive;
            return Read();
        }

        private Material lineMaterial;

        // Leader lines (pixels, top left origin; the pixel matrix is set):
        // a dark edge under a white line, and a dot where it meets the part.
        private void DrawLeaders(List<(Vector2 from, Vector2 to, float alpha)> leaders)
        {
            if (lineMaterial == null)
            {
                Shader shader = Shader.Find("Hidden/Internal-Colored");
                if (shader == null) shader = Shader.Find("Sprites/Default");
                if (shader == null) { Debug.LogWarning("[StoreVideo] no line shader"); return; }
                Debug.Log("[StoreVideo] leader lines with " + shader.name);
                lineMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                lineMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                lineMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                lineMaterial.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
                lineMaterial.SetInt("_ZWrite", 0);
                lineMaterial.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
            }
            lineMaterial.SetPass(0);
            float s = h / 1080f;
            GL.Begin(GL.QUADS);
            foreach (var (a, b, alpha) in leaders)
            {
                Quad(a, b, 4.0f * s, new Color(0f, 0f, 0f, 0.55f * alpha));
                Dot(b, 6.5f * s, new Color(0f, 0f, 0f, 0.55f * alpha));
                Quad(a, b, 2.0f * s, new Color(1f, 1f, 1f, 0.95f * alpha));
                Dot(b, 4.5f * s, new Color(1f, 1f, 1f, 0.95f * alpha));
            }
            GL.End();
        }

        private static void Quad(Vector2 a, Vector2 b, float width, Color c)
        {
            Vector2 d = b - a;
            if (d.sqrMagnitude < 1e-4f) return;
            Vector2 n = new Vector2(-d.y, d.x).normalized * (width * 0.5f);
            GL.Color(c);
            GL.Vertex3(a.x - n.x, a.y - n.y, 0f); GL.Vertex3(a.x + n.x, a.y + n.y, 0f);
            GL.Vertex3(b.x + n.x, b.y + n.y, 0f); GL.Vertex3(b.x - n.x, b.y - n.y, 0f);
        }

        // A filled octagon of quads around p.
        private static void Dot(Vector2 p, float radius, Color c)
        {
            GL.Color(c);
            for (int k = 0; k < 8; k += 2)
            {
                float a0 = k * Mathf.PI / 4f, a1 = (k + 1) * Mathf.PI / 4f, a2 = (k + 2) * Mathf.PI / 4f;
                GL.Vertex3(p.x, p.y, 0f);
                GL.Vertex3(p.x + Mathf.Cos(a0) * radius, p.y + Mathf.Sin(a0) * radius, 0f);
                GL.Vertex3(p.x + Mathf.Cos(a1) * radius, p.y + Mathf.Sin(a1) * radius, 0f);
                GL.Vertex3(p.x + Mathf.Cos(a2) * radius, p.y + Mathf.Sin(a2) * radius, 0f);
            }
        }

        private byte[] Read()
        {
            RenderTexture previousActive = RenderTexture.active;
            RenderTexture.active = output;
            readback.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
            RenderTexture.active = previousActive;
            byte[] pixels = readback.GetRawTextureData<byte>().ToArray();
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            return pixels;
        }

        public static byte[] Blend(byte[] a, byte[] b, float t)
        {
            int k = Mathf.Clamp(Mathf.RoundToInt(t * 256f), 0, 256), j = 256 - k;
            var o = new byte[a.Length];
            for (int i = 0; i < o.Length; i++) o[i] = (byte)((a[i] * j + b[i] * k) >> 8);
            return o;
        }

        public static byte[] Scale(byte[] a, float t)
        {
            int k = Mathf.Clamp(Mathf.RoundToInt(t * 256f), 0, 256);
            var o = new byte[a.Length];
            for (int i = 0; i < o.Length; i++) o[i] = (byte)((a[i] * k) >> 8);
            for (int i = 3; i < o.Length; i += 4) o[i] = 255;
            return o;
        }

        public void Dispose()
        {
            large.Release(); output.Release();
            Destroy(large); Destroy(output); Destroy(readback);
        }
    }
}
#endif
