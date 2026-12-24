#if VIRTUE_DEV
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEngine;
using VirtueCore.Recording;
using VirtueCore.Shared;

// Development builds only (scripting define VIRTUE_DEV): renders store and
// press images with nobody at the controls. Launched with
//   "VIRTUE.exe" -storeShots <spec.json>
// For each shot it picks the model and event file from the menus' lists (as a
// user would, so the HUD shows the detector and event as usual), shows one
// whole event, sets the expand slider, places the camera, and renders
// off-screen at the requested size like the recorder's screenshots
// (FrameCapture): supersampled, with the HUD and the VIRTUE logo each optional.
// Quits when done.
//
// The camera is given as file coordinates (like a tour's camera), either
// exactly ("pos"/"focus") or as a viewing direction to fit: "fit" places the
// camera along pos-focus so that the detector parts inside "fitBox" (file
// coordinates, xmin ymin zmin xmax ymax zmax; all parts if absent) fill the
// frame, centred, with "margin" (fraction of the frame) to spare.
// "hideOutside" hides the parts outside fitBox (far beamline elements).
// With "-storeVideo <spec.json>" it renders a video instead (StoreShotsDev.Video.cs).
public partial class StoreShotsDev : MonoBehaviour
{
    [Serializable] private class Shot
    {
        public string model; public string events; public int @event = -1;
        public float[] pos; public float[] focus;
        public bool fit; public float[] fitBox; public float margin = 0.05f; public bool hideOutside;
        // After the fit, measure the rendered picture and re-centre and zoom so
        // the solid parts (thin lines ignored) fill the frame up to these
        // margins (fractions of the frame; negative: automatic).
        public bool refine = true; public float marginX = -1f; public float marginY = -1f;
        public float fov;   // vertical field of view in degrees; 0 keeps the camera's
        public float[] up;  // the picture's up direction (file coordinates); default +y
        public float explode = 1f;
        public int width = 1920; public int height = 1080;
        public bool hud = true; public bool logo = true; public float settle = 1.5f; public string @out;
    }
    [Serializable] private class Spec { public List<Shot> shots = new List<Shot>(); }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        string[] args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, "-storeShots");
        int v = Array.IndexOf(args, "-storeVideo");
        if ((i < 0 || i + 1 >= args.Length) && (v < 0 || v + 1 >= args.Length)) return;
        // Keep running when the window isn't focused (started from a script,
        // often behind other windows; the player pauses otherwise).
        Application.runInBackground = true;
        var go = new GameObject("StoreShotsDev");
        DontDestroyOnLoad(go);
        var dev = go.AddComponent<StoreShotsDev>();
        if (v >= 0 && v + 1 < args.Length) dev.videoPath = args[v + 1];
        else dev.specPath = args[i + 1];
    }

    private string specPath, videoPath;
    // (private fields are read from the core base classes, which declare them)
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private ComponentMaker models;
    private EventLoader events;
    private PlayerController player;
    private CameraController cameraController;
    private readonly List<Renderer> hidden = new List<Renderer>();
    private static Vector3 currentUp = Vector3.up;

    IEnumerator Start()
    {
        if (videoPath != null) { yield return RunVideo(); yield break; }
        Debug.Log("[StoreShots] started, spec " + specPath);
        Spec spec;
        try { spec = JsonUtility.FromJson<Spec>(File.ReadAllText(specPath)); }
        catch (Exception e) { Debug.LogError("[StoreShots] bad spec: " + e.Message); Application.Quit(1); yield break; }

        yield return new WaitForSecondsRealtime(3f);
        models = FindAnyObjectByType<ComponentMaker>();
        events = FindAnyObjectByType<EventLoader>();
        player = FindAnyObjectByType<PlayerController>();
        cameraController = FindAnyObjectByType<CameraController>();
        Camera cam = cameraController != null && cameraController.mainCamera != null ? cameraController.mainCamera : Camera.main;
        Texture2D logo = Resources.Load<Texture2D>("RecorderLogo");
        var hud = new HudLayer(GameObject.FindGameObjectsWithTag("HUD"));
        // The settings this run changes aren't the user's.
        SavedSettings.Suspended = true;

        Debug.Log("[StoreShots] models: " + string.Join(" | ", models.fileDropdown.options.Select(o => o.text)));
        Debug.Log("[StoreShots] events: " + string.Join(" | ", events.fileDropdown.options.Select(o => o.text)));

        int n = 0;
        foreach (Shot shot in spec.shots)
        {
            n++;
            float t0 = Time.realtimeSinceStartup;
            Func<bool> timedOut = () => Time.realtimeSinceStartup - t0 > 120f;

            ShowHidden();
            if (!string.IsNullOrEmpty(shot.model))
            {
                if (!Select(models, models.fileDropdown, shot.model)) { Debug.LogError("[StoreShots] no model " + shot.model); continue; }
                yield return null;
                yield return new WaitUntil(() => !models.loadingModel || timedOut());
                yield return new WaitForSecondsRealtime(1f);
            }
            if (!string.IsNullOrEmpty(shot.events))
            {
                yield return new WaitUntil(() => (!events.loadingEvent && events.activeCoroutines == 0) || timedOut());
                if (!Select(events, events.fileDropdown, shot.events)) { Debug.LogError("[StoreShots] no events " + shot.events); continue; }
                yield return null;
            }
            yield return new WaitUntil(() => (!events.loadingEvent && events.activeCoroutines == 0) || timedOut());
            yield return new WaitForSecondsRealtime(0.5f);

            // One whole event, standing still.
            events.StopLoop();
            events.StartClearHits();
            yield return new WaitUntil(() => events.activeCoroutines == 0 || timedOut());
            if (shot.@event >= 0)
            {
                typeof(VirtueCore.SceneLoading.EventLoaderBase).GetField("iEvt", Any).SetValue(events, shot.@event);
                events.LoadHits();
            }

            // Expand, then the parts outside the fit box.
            if (models.explodeSlider != null) models.explodeSlider.value = shot.explode;
            var lastValue = typeof(VirtueCore.SceneLoading.ComponentMakerBase).GetField("lastSliderValue", Any);
            if (lastValue != null && !Mathf.Approximately((float)lastValue.GetValue(models), shot.explode)) models.Explode(shot.explode);
            yield return null;
            if (shot.hideOutside && shot.fitBox != null && shot.fitBox.Length == 6) HideOutside(shot.fitBox);

            currentUp = shot.up != null && shot.up.Length == 3 ? FromFile(shot.up).normalized : Vector3.up;
            float aspect = (float)shot.width / shot.height;
            float defaultFov = cam.fieldOfView;
            if (shot.fov > 0f) cam.fieldOfView = shot.fov;
            PlaceCamera(cam, shot, aspect);
            yield return new WaitForSecondsRealtime(shot.settle);
            if (shot.fov > 0f) cam.fieldOfView = shot.fov;
            // The fit again, in case the camera rig settled somewhere slightly different.
            PlaceCamera(cam, shot, aspect);
            yield return new WaitForEndOfFrame();
            if (shot.fit && shot.refine)
            {
                float mx = shot.marginX >= 0f ? shot.marginX : (shot.hud ? 0.1f : 0.04f);
                float my = shot.marginY >= 0f ? shot.marginY : 0.05f;
                for (int pass = 0; pass < 12; pass++)
                {
                    if (!Refine(cam, shot, aspect, mx, my)) break;
                    yield return new WaitForEndOfFrame();
                }
            }
            Debug.Log($"[StoreShots] camera pos [{shot.pos[0]:0.###}, {shot.pos[1]:0.###}, {shot.pos[2]:0.###}] focus [{shot.focus[0]:0.###}, {shot.focus[1]:0.###}, {shot.focus[2]:0.###}] (file coordinates)");

            try
            {
                Orient(cam, shot);   // the camera rig may have levelled it since
                byte[] rgba = Render(cam, shot, shot.hud ? hud : null, shot.logo ? logo : null);
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(shot.@out)));
                FrameSinks.SavePng(shot.@out, rgba, shot.width, shot.height);
                Debug.Log($"[StoreShots] {n}/{spec.shots.Count} saved {shot.@out} (detector '{models.detectorText.text}')");
            }
            catch (Exception e) { Debug.LogError("[StoreShots] " + shot.@out + ": " + e); }
            cam.fieldOfView = defaultFov;
        }

        ShowHidden();
        hud.Dispose();
        Debug.Log("[StoreShots] done");
        Application.Quit(0);
    }

    // Picks the list entry whose label matches (whole label, or its last part).
    private static bool Select(object loader, TMPro.TMP_Dropdown dropdown, string label)
    {
        int index = -1;
        for (int i = 0; i < dropdown.options.Count; i++)
        {
            string t = dropdown.options[i].text;
            if (string.Equals(t, label, StringComparison.OrdinalIgnoreCase) ||
                t.EndsWith("/" + label, StringComparison.OrdinalIgnoreCase)) { index = i; break; }
        }
        if (index < 0) return false;
        dropdown.SetValueWithoutNotify(index);
        dropdown.RefreshShownValue();
        loader.GetType().GetMethod("OnFileSelected", Any).Invoke(loader, new object[] { index });
        loader.GetType().GetField("lastFilename", Any)?.SetValue(loader, null);
        loader.GetType().GetMethod("LoadFile", Any, null, Type.EmptyTypes, null).Invoke(loader, null);
        return true;
    }

    private static Vector3 FromFile(float[] v) => new Vector3(-v[0], v[1], v[2]);

    private List<Renderer> ModelRenderers()
    {
        GameObject root = models.ActiveModel;
        var list = new List<Renderer>();
        if (root == null) return list;
        foreach (var r in root.GetComponentsInChildren<Renderer>(false))
            if (r.enabled && !(r is LineRenderer) && r.GetComponent<TextMesh>() == null) list.Add(r);
        return list;
    }

    private static bool InBox(Bounds b, float[] box)
    {
        Vector3 c = WorldOrigin.ToWorld(b.center);
        float x = -c.x;   // file coordinates
        return x >= box[0] && x <= box[3] && c.y >= box[1] && c.y <= box[4] && c.z >= box[2] && c.z <= box[5];
    }

    private void HideOutside(float[] box)
    {
        foreach (var r in ModelRenderers())
            if (!InBox(r.bounds, box)) { r.enabled = false; hidden.Add(r); }
        Debug.Log("[StoreShots] hid " + hidden.Count + " parts outside the box");
    }

    private void ShowHidden()
    {
        foreach (var r in hidden) if (r != null) r.enabled = true;
        hidden.Clear();
    }

    private void PlaceCamera(Camera cam, Shot shot, float aspect)
    {
        Vector3 pos = FromFile(shot.pos), focus = FromFile(shot.focus);
        if (shot.fit)
        {
            var points = new List<Vector3>();
            foreach (var r in ModelRenderers())
            {
                if (shot.fitBox != null && shot.fitBox.Length == 6 && !InBox(r.bounds, shot.fitBox)) continue;
                Bounds b = r.bounds;
                Vector3 mn = WorldOrigin.ToWorld(b.min), mx = WorldOrigin.ToWorld(b.max);
                for (int k = 0; k < 8; k++)
                    points.Add(new Vector3((k & 1) == 0 ? mn.x : mx.x, (k & 2) == 0 ? mn.y : mx.y, (k & 4) == 0 ? mn.z : mx.z));
            }
            if (points.Count > 0)
                Fit(points, ref pos, ref focus, cam.fieldOfView, aspect, shot.margin);
            else
                Debug.LogWarning("[StoreShots] nothing to fit");
        }
        shot.pos = ToFile(pos); shot.focus = ToFile(focus);
        Apply(cam, pos, focus);
    }

    private static float[] ToFile(Vector3 v) => new[] { -v.x, v.y, v.z };

    // Renders a small frame, finds the solid part of the picture and moves the
    // camera so that part is centred and fills the frame to the margins.
    // False when there is nothing to adjust.
    private bool Refine(Camera cam, Shot shot, float aspect, float mx, float my)
    {
        Orient(cam, shot);
        if (!Measure(cam, shot, aspect, out Rect box)) { Debug.LogWarning("[StoreShots] refine: nothing on screen"); return false; }
        Vector3 pos = FromFile(shot.pos), focus = FromFile(shot.focus);
        Vector3 fwd = (focus - pos).normalized;
        Quaternion rot = Quaternion.LookRotation(fwd, currentUp);
        Vector3 right = rot * Vector3.right, up = rot * Vector3.up;
        float dist = Vector3.Distance(pos, focus);
        float ty = Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad), tx = ty * aspect;

        float dx = box.center.x - 0.5f, dy = box.center.y - 0.5f;
        float scale = Mathf.Max(box.width / (1f - 2f * mx), box.height / (1f - 2f * my));
        // A box touching the frame's edge is clipped, so it says too little: back off a fixed step.
        bool clipped = box.xMin <= 0.001f || box.yMin <= 0.001f || box.xMax >= 0.999f || box.yMax >= 0.999f;
        if (clipped) scale = Mathf.Max(scale, 1.15f);
        bool done = !clipped && Mathf.Abs(dx) < 0.006f && Mathf.Abs(dy) < 0.006f && scale <= 1f && scale > 0.98f;
        Debug.Log($"[StoreShots] refine: box {box.xMin:0.000}-{box.xMax:0.000} x {box.yMin:0.000}-{box.yMax:0.000}, scale {scale:0.000}");
        if (done) return false;

        // Damped: near parts grow faster than far ones as the camera closes in.
        if (scale < 1f) scale = Mathf.Pow(scale, 0.7f) * 0.995f;
        focus += right * (dx * 2f * tx * dist) + up * (dy * 2f * ty * dist);
        pos = focus - fwd * (dist * scale);
        shot.pos = ToFile(pos); shot.focus = ToFile(focus);
        Apply(cam, pos, focus);
        return true;
    }

    // Fraction-of-frame box (origin bottom-left) of the columns and rows that
    // hold a fair number of non-background pixels; lone lines don't count.
    // Only the model is measured (inside fitBox, if given): the event's tracks
    // and hits, and parts outside the box, are hidden meanwhile.
    private bool Measure(Camera cam, Shot shot, float aspect, out Rect box)
    {
        box = default;
        int w = 480, h = Mathf.Max(16, Mathf.RoundToInt(w / aspect));
        var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
        var off = new List<Renderer>();
        GameObject root = models.ActiveModel;
        if (root != null)
            foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
                if (r.enabled && (!r.transform.IsChildOf(root.transform) ||
                    (shot.fitBox != null && shot.fitBox.Length == 6 && !InBox(r.bounds, shot.fitBox)))) { r.enabled = false; off.Add(r); }
        try
        {
            RenderTexture prevTarget = cam.targetTexture;
            cam.targetTexture = rt; cam.aspect = aspect; cam.Render();
            cam.targetTexture = prevTarget; cam.ResetAspect();
            RenderTexture prevActive = RenderTexture.active;
            RenderTexture.active = rt;
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
            RenderTexture.active = prevActive;
            Color32[] px = tex.GetPixels32();
            Color32 bg = px[0];
            var cols = new int[w]; var rows = new int[h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    Color32 c = px[y * w + x];
                    if (Mathf.Abs(c.r - bg.r) + Mathf.Abs(c.g - bg.g) + Mathf.Abs(c.b - bg.b) > 30) { cols[x]++; rows[y]++; }
                }
            int colMin = Mathf.Max(4, Mathf.RoundToInt(h * 0.03f)), rowMin = Mathf.Max(4, Mathf.RoundToInt(w * 0.03f));
            int x0 = Array.FindIndex(cols, c => c >= colMin), x1 = Array.FindLastIndex(cols, c => c >= colMin);
            int y0 = Array.FindIndex(rows, c => c >= rowMin), y1 = Array.FindLastIndex(rows, c => c >= rowMin);
            if (x0 < 0 || y0 < 0) return false;
            box = Rect.MinMaxRect((float)x0 / w, (float)y0 / h, (float)(x1 + 1) / w, (float)(y1 + 1) / h);
            return true;
        }
        finally
        {
            foreach (var r in off) if (r != null) r.enabled = true;
            rt.Release(); Destroy(rt); Destroy(tex);
        }
    }

    // Points the camera as the shot says, without moving the rig.
    private static void Orient(Camera cam, Shot shot)
    {
        Vector3 p = WorldOrigin.ToRender(FromFile(shot.pos)), f = WorldOrigin.ToRender(FromFile(shot.focus));
        cam.transform.position = p;
        cam.transform.rotation = Quaternion.LookRotation(f - p, currentUp);
    }

    private void Apply(Camera cam, Vector3 pos, Vector3 focus)
    {
        WorldOrigin.RecenterNear(focus);
        Vector3 p = WorldOrigin.ToRender(pos), f = WorldOrigin.ToRender(focus);
        player.TeleportPlayerTo(p);
        cameraController.SnapTargetTo(f, p);
        cam.transform.position = p;
        cam.transform.rotation = Quaternion.LookRotation(f - p, currentUp);
    }

    // Keeps the viewing direction, moves the focus to centre the points and
    // the camera back or forward until they just fill the frame.
    private static void Fit(List<Vector3> pts, ref Vector3 pos, ref Vector3 focus, float vfov, float aspect, float margin)
    {
        Vector3 fwd = (focus - pos).normalized;
        Quaternion rot = Quaternion.LookRotation(fwd, currentUp);
        Vector3 right = rot * Vector3.right, up = rot * Vector3.up;
        float ty = Mathf.Tan(vfov * 0.5f * Mathf.Deg2Rad) * (1f - 2f * margin);
        float tx = ty * aspect;

        Vector3 c = Vector3.zero;
        foreach (var p in pts) c += p;
        c /= pts.Count;

        float dist = 10f;
        for (int iter = 0; iter < 6; iter++)
        {
            // Distance: smallest that keeps every point inside the frame.
            float lo = 0.01f, hi = 1e5f;
            for (int s = 0; s < 60; s++)
            {
                float mid = Mathf.Sqrt(lo * hi);
                if (Fits(pts, c - fwd * mid, fwd, right, up, tx, ty)) hi = mid; else lo = mid;
            }
            dist = hi;
            // Centre: shift so the extents are symmetric on screen.
            Vector3 eye = c - fwd * dist;
            float minX = 1e9f, maxX = -1e9f, minY = 1e9f, maxY = -1e9f;
            foreach (var p in pts)
            {
                Vector3 d = p - eye;
                float z = Vector3.Dot(d, fwd);
                if (z <= 0.01f) continue;
                float x = Vector3.Dot(d, right) / z, y = Vector3.Dot(d, up) / z;
                minX = Mathf.Min(minX, x); maxX = Mathf.Max(maxX, x); minY = Mathf.Min(minY, y); maxY = Mathf.Max(maxY, y);
            }
            c += right * ((minX + maxX) * 0.5f * dist) + up * ((minY + maxY) * 0.5f * dist);
        }
        focus = c;
        pos = c - fwd * dist;
    }

    private static bool Fits(List<Vector3> pts, Vector3 eye, Vector3 fwd, Vector3 right, Vector3 up, float tx, float ty)
    {
        foreach (var p in pts)
        {
            Vector3 d = p - eye;
            float z = Vector3.Dot(d, fwd);
            if (z <= 0.05f) return false;
            if (Mathf.Abs(Vector3.Dot(d, right)) > tx * z || Mathf.Abs(Vector3.Dot(d, up)) > ty * z) return false;
        }
        return true;
    }

    // FrameCapture's rendering at any size: the view at twice the size with
    // anti-aliasing, scaled down, then the HUD and the logo on top.
    static byte[] Render(Camera camera, Shot shot, HudLayer hud, Texture2D logo)
    {
        int w = shot.width, h = shot.height;
        int ss = Mathf.Max(1, Mathf.Min(2, 16384 / Mathf.Max(w, h)));
        var large = new RenderTexture(w * ss, h * ss, 24, RenderTextureFormat.ARGB32) { antiAliasing = 4 };
        var output = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32) { filterMode = FilterMode.Bilinear };
        large.Create(); output.Create();
        var readback = new Texture2D(w, h, TextureFormat.RGBA32, false);
        try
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
            if (logo != null)
            {
                float lh = h * FrameCapture.LogoHeight;
                float lw = lh * logo.width / logo.height;
                float margin = h * FrameCapture.LogoMargin;
                GL.PushMatrix();
                GL.LoadPixelMatrix(0, w, h, 0);
                Graphics.DrawTexture(new Rect(w - margin - lw, h - margin - lh, lw, lh), logo);
                GL.PopMatrix();
            }
            readback.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
            RenderTexture.active = previousActive;

            byte[] pixels = readback.GetRawTextureData<byte>().ToArray();
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            return pixels;
        }
        finally
        {
            large.Release(); output.Release();
            Destroy(large); Destroy(output); Destroy(readback);
        }
    }
}
#endif
