using System.Collections.Generic;

namespace VirtueCore.Tours
{
    [System.Serializable]
    public class TourHeader
    {
        public string model_file;
        public string events_file;
        public string version;

        // Optional: "camera_editor": true turns on the tour camera editor for
        // this tour (Lite and Desktop): a free camera at each scene and a
        // Save button that writes the scene's new camera into an edited copy
        // of the tour (see TourCameraEdit). Off when missing.
        public bool camera_editor;

        // Metres per unit of camera positions and focus points: from
        // "units": {"length": ...} (m when missing), set by FileFormat.
        public float length_scale = 1f;

        // Tours before 3.3.0 gave camera positions in Unity's own (left-handed)
        // world coordinates; from 3.3.0 they are right-handed file coordinates
        // like model and event files (x mirrored into Unity's world). Older
        // tours are still read as they were written.
        public bool UsesUnityCoordinates =>
            version == "3.2.0" || version == "3.2.1" || version == "3.2.2";

        // Tours before 3.3.0 numbered parts by their place after sorting by
        // render index; from 3.3.0 a number is the part's position in the
        // model file's "components" list (see ModelSettings).
        public bool NumbersAreSortedPositions =>
            version == "3.2.0" || version == "3.2.1" || version == "3.2.2" || version == "3.2.3";
    }

    [System.Serializable]
    public class TourText
    {
        public string title = "";
        public string body = "";
    }

    [System.Serializable]
    public class CameraSettings
    {
        // In file coordinates: right-handed, the same frame as the model and
        // event files (pre-3.3.0 tours: Unity's world coordinates, see
        // TourHeader.UsesUnityCoordinates). Read them through WorldPosition /
        // WorldFocus. Missing: VIRTUE's default view, from Unity (10, 0, 0)
        // toward the origin.
        public float[] position;
        public float[] focus;

        public static readonly UnityEngine.Vector3 DefaultWorldPosition = new UnityEngine.Vector3(10f, 0f, 0f);

        public UnityEngine.Vector3 WorldPosition(TourHeader header) => ToWorld(position, DefaultWorldPosition, header);
        public UnityEngine.Vector3 WorldFocus(TourHeader header) => ToWorld(focus, UnityEngine.Vector3.zero, header);

        private static UnityEngine.Vector3 ToWorld(float[] v, UnityEngine.Vector3 fallback, TourHeader header)
        {
            if (v == null || v.Length < 3)
                return fallback;
            return ToWorld(v[0], v[1], v[2], header);
        }

        // A point in the tour's file coordinates as a world position.
        public static UnityEngine.Vector3 ToWorld(double x, double y, double z, TourHeader header)
        {
            bool unityCoordinates = header != null && header.UsesUnityCoordinates;
            float s = header != null && header.length_scale > 0f ? header.length_scale : 1f;
            return new UnityEngine.Vector3((float)(unityCoordinates ? x : -x) * s, (float)y * s, (float)z * s);
        }

        // The camera in file coordinates (the default view's where missing):
        // what a transition next to this stop starts from or heads for.
        public double[] FilePosition(TourHeader header) => ToFile(WorldPosition(header), header);
        public double[] FileFocus(TourHeader header) => ToFile(WorldFocus(header), header);

        public static double[] ToFile(UnityEngine.Vector3 w, TourHeader header)
        {
            bool unityCoordinates = header != null && header.UsesUnityCoordinates;
            double s = header != null && header.length_scale > 0f ? header.length_scale : 1.0;
            return new[] { (unityCoordinates ? w.x : -w.x) / s, w.y / s, w.z / s };
        }

        // Optional: "orthographic" (or "ortho") shows the scene with an
        // orthographic camera, looking from position toward focus, once the
        // camera has arrived; anything else (or nothing) is perspective.
        public string projection = "perspective";

        // A world's scene without a "camera" (WorldTour): no camera is
        // placed or moved there, and the user's camera controls work.
        [System.NonSerialized] public bool free;

        // A world's scene whose camera changes with its clock (formulas of
        // t; WorldTour): x, y, z in file coordinates at the scene's time t
        // (null: that one stays where position / focus say). TourRunner
        // follows them while the scene plays.
        [System.NonSerialized] public System.Func<double, double>[] movingPosition, movingFocus;

        public bool IsOrthographic
        {
            get
            {
                string p = projection == null ? "" : projection.Trim().ToLowerInvariant();
                return p == "orthographic" || p == "ortho";
            }
        }

        // Orthographic zoom for this scene, sized from the camera's distance
        // to its focus the same way the Front/Side/Top views size it from
        // their distance to the origin.
        public float OrthographicSize(UnityEngine.Vector3 cameraPosition, UnityEngine.Vector3 focusPosition)
        {
            return UnityEngine.Mathf.Max(UnityEngine.Vector3.Distance(cameraPosition, focusPosition), 0.2f) / 3f;
        }
    }

    [System.Serializable]
    public class EventSettings
    {
        public int index = -1;
        public float time_before = 10f;
        public float speed = 5f;
        // Optional: where the scene's event stops (default: the event file's
        // time_after).
        public float time_after = float.NaN;
        // Whether the event repeats until the scene ends: the scene's own
        // "loop" (TourScene.loop), copied in as the tour is read.
        [System.NonSerialized] public bool loop;

        // A 4.0.0 tour's stop: which of the event's moving objects (and its
        // own static ones) show and are outlined, from the stop's
        // objects.show / objects.outline (see VirtueCore.Events.EventLabels).
        // Not filtered: everything shows (older tours, and events played
        // outside tours).
        [System.NonSerialized] public bool filtered;
        [System.NonSerialized] public List<string> show = new List<string>();
        [System.NonSerialized] public List<string> outline = new List<string>();
        // ...and whose name tags show, from its objects.name_tags.
        [System.NonSerialized] public List<string> name_tags = new List<string>();
        // A world's scene (WorldTour): labels forced on by its overrides.
        [System.NonSerialized] public List<string> label_show = new List<string>();
    }

    [System.Serializable]
    public class ModelSettings
    {
        public bool all_components = false;

        // "components" and "lines_active" mix numbers and strings, which
        // JsonUtility can't read, so TourFile.FromJson fills these in:
        // numbers are positions in the model file's "components" list (from
        // 0), strings are group labels. See VirtueCore.Models.PartLookup.
        [System.NonSerialized] public List<int> components = new List<int>();
        [System.NonSerialized] public List<string> component_groups = new List<string>();
        [System.NonSerialized] public List<int> lines_active = new List<int>();
        [System.NonSerialized] public List<string> line_groups = new List<string>();
        // The static objects whose name tags the scene shows (its
        // objects.name_tags; only those it shows): "tags_active".
        [System.NonSerialized] public List<int> tags_active = new List<int>();
        [System.NonSerialized] public List<string> tag_groups = new List<string>();
        // Tours before 3.3.0: numbers count parts after sorting by render
        // index instead of in file order.
        [System.NonSerialized] public bool legacyNumbering;
        // A world's scene (WorldTour): lines follow the Toggle Lines button
        // except where its overrides force them on (line_groups) or off
        // (line_off_groups); its labels forced on (label_groups).
        [System.NonSerialized] public bool linesFollowButton;
        [System.NonSerialized] public List<string> line_off_groups = new List<string>();
        [System.NonSerialized] public List<string> label_groups = new List<string>();
        // A file's scene that picks nothing: every object shows, as built
        // (nothing to fade unless the scene before left some out).
        [System.NonSerialized] public bool plain;

        public bool HasComponents => components.Count > 0 || component_groups.Count > 0;
    }

    [System.Serializable]
    public class TourScene
    {
        public ModelSettings model_settings = new ModelSettings();
        public EventSettings event_settings = new EventSettings();
        public CameraSettings camera_settings = new CameraSettings();
        public TourText text = new TourText();

        // Optional: how long autoplay stays on this scene, in seconds, counted
        // from when the camera arrives. Missing (or 0 or less): the default,
        // 10 s. Set it higher on scenes with long text.
        public const float DefaultAutoplaySeconds = 10f;
        public float autoplay_seconds = DefaultAutoplaySeconds;

        public float AutoplaySeconds => autoplay_seconds > 0f ? autoplay_seconds : DefaultAutoplaySeconds;

        // "loop": true repeats the scene's event span until autoplay moves on
        // or Next (default false; there is no Loop button in a tour).
        public bool loop = false;

        // A transition (its camera has a "time", keys or formulas of t): its
        // camera path, on the scene's own clock (seconds). Null: a stop.
        [System.NonSerialized] public TourPath path;
        public bool IsTransition => path != null;

        // A world's scene (WorldTour): how it is arrived at, its "transition".
        [System.NonSerialized] public WorldArrival arrival;

        // When the scene's clock (its camera's, if a transition, and its
        // collision's) starts: true, once the fade into the scene is over
        // (a stop: when the camera arrives, as stops always did); false, as
        // the fade begins.
        public bool wait = true;

        // The event's HUD while the scene shows (stops and transitions
        // alike; SceneFormat moves the scene's event.hud here).
        public TourView view = new TourView();
    }

    // A tour scene's HUD switch: shown unless "event": {"hud": false}; a tag
    // list hides the items with any of those tags (Sean 2026-12-31).
    [System.Serializable]
    public class TourView
    {
        public bool hud = true;
        public List<string> hide = new List<string>();
    }

    // How a world's scene is arrived at (SceneFormat's "transition"): at once
    // (no transition), the tour move ({}; seconds > 0: in that time), or a
    // scripted camera path.
    public sealed class WorldArrival
    {
        public enum Kind { Instant, Move, Path }
        public Kind kind = Kind.Instant;
        public float seconds = -1f;
        public TourPath path;
    }
    [System.Serializable]
    public class TourFile
    {
        public TourHeader header;
        public List<TourScene> scenes;

        // A world file's scenes (WorldTour): every scene is a stop, arrived at
        // as its own transition says (TourRunner).
        [System.NonSerialized] public bool world;

        // Reads a tour: JsonUtility for everything it can, then MiniJson for
        // each scene's "components" / "lines_active", whose entries may be
        // numbers or group labels (or a single label instead of a list).
        // path: the tour's own path, so a 4.0.0 tour (*.vtour.json) can find
        // the file it includes.
        public static TourFile FromJson(string json, string path = null)
        {
            // FileFormat checks the version and renames the scene sections
            // ("model", "event", "camera") to the fields below.
            if (!(VirtueCore.Shared.MiniJson.Parse(json) is Dictionary<string, object> root))
                throw new System.FormatException("not a tour file (no JSON object)");
            if (VirtueCore.Shared.SceneFormat.IsTour(root))
                root = FromTour(root, path);
#if VIRTUE_DEV
            // DEV: play the converted (4.0.0) copy of this tour, read through
            // the translation, with the old header's files.
            string converted = VirtueCore.Shared.DevSceneFiles.TourFor(root);
            if (converted != null && root.TryGetValue("header", out object hv) && hv is Dictionary<string, object> oldHeader &&
                VirtueCore.Shared.MiniJson.Parse(System.IO.File.ReadAllText(converted)) is Dictionary<string, object> newRoot)
            {
                string ef = oldHeader.TryGetValue("event_file", out object e) ? e as string : null;
                string events = VirtueCore.Shared.DevSceneFiles.ConvertedEvents(ef);
                root = VirtueCore.Shared.SceneFormat.ToOldTour(newRoot, oldHeader, events != null ? System.IO.File.ReadAllText(events) : null);
                UnityEngine.Debug.Log("[LoadLog] tour: " + converted);
            }
#endif
            VirtueCore.Shared.FileFormat.NormalizeTour(root);
            TourFile tour = UnityEngine.JsonUtility.FromJson<TourFile>(VirtueCore.Shared.MiniJson.Serialize(root));
            if (tour?.scenes == null) return tour;

            bool legacy = tour.header != null && tour.header.NumbersAreSortedPositions;
            List<object> rawScenes = root.TryGetValue("scenes", out object scenesValue) ? scenesValue as List<object> : null;

            for (int i = 0; i < tour.scenes.Count; i++)
            {
                TourScene scene = tour.scenes[i];
                if (scene == null) continue;
                if (scene.model_settings == null) scene.model_settings = new ModelSettings();
                ModelSettings ms = scene.model_settings;
                ms.legacyNumbering = legacy;

                if (rawScenes != null && i < rawScenes.Count &&
                    rawScenes[i] is Dictionary<string, object> rawScene &&
                    rawScene.TryGetValue("model_settings", out object msValue) &&
                    msValue is Dictionary<string, object> rawModel)
                {
                    ReadPartRefs(rawModel, "components", ms.components, ms.component_groups);
                    ReadPartRefs(rawModel, "lines_active", ms.lines_active, ms.line_groups);
                    ReadPartRefs(rawModel, VirtueCore.Shared.SceneFormat.ModelNameTags, ms.tags_active, ms.tag_groups);
                }

                if (scene.event_settings != null) scene.event_settings.loop = scene.loop;

                // (a transition: its camera path, SceneFormat.TransitionPath)
                if (rawScenes != null && i < rawScenes.Count && rawScenes[i] is Dictionary<string, object> rawPath &&
                    rawPath.TryGetValue(VirtueCore.Shared.SceneFormat.TransitionPathKey, out object pathValue) &&
                    pathValue is Dictionary<string, object> pathDict)
                    scene.path = TourPath.FromJson(pathDict, "scene " + i);

                // (a 4.0.0 tour's stop with an event: its objects lists for the event side)
                if (scene.event_settings != null && rawScenes != null && i < rawScenes.Count &&
                    rawScenes[i] is Dictionary<string, object> rawStop &&
                    rawStop.TryGetValue("event_settings", out object esValue) && esValue is Dictionary<string, object> rawEvent &&
                    rawEvent.TryGetValue(VirtueCore.Shared.SceneFormat.EventShow, out object showValue))
                {
                    EventSettings es = scene.event_settings;
                    es.filtered = true;
                    ReadRefs(showValue, es.show);
                    if (rawEvent.TryGetValue(VirtueCore.Shared.SceneFormat.EventOutline, out object outlineValue)) ReadRefs(outlineValue, es.outline);
                    if (rawEvent.TryGetValue(VirtueCore.Shared.SceneFormat.EventNameTags, out object tagsValue)) ReadRefs(tagsValue, es.name_tags);
                }
            }
            return tour;
        }

        // Whether any scene lists objects in its objects.name_tags (static
        // ones, or an event's).
        public bool HasNameTags
        {
            get
            {
                if (scenes == null) return false;
                foreach (TourScene s in scenes)
                {
                    if (s == null) continue;
                    if (s.model_settings != null && (s.model_settings.tags_active.Count > 0 || s.model_settings.tag_groups.Count > 0)) return true;
                    if (s.model_settings != null && (s.model_settings.components.Count > 0 || s.model_settings.component_groups.Count > 0 || s.model_settings.all_components)) return true;
                    if (s.event_settings != null && s.event_settings.name_tags.Count > 0) return true;
                }
                return false;
            }
        }

        // Whether any scene's event side lists objects for name tags.
        public bool HasEventNameTags
        {
            get
            {
                if (scenes == null) return false;
                foreach (TourScene s in scenes)
                    if (s?.event_settings != null && (s.event_settings.name_tags.Count > 0 || s.event_settings.filtered)) return true;
                return false;
            }
        }

        // Which static objects get a name tag built while the tour plays:
        // those any scene's objects.name_tags could name (by the rules of
        // VirtueCore.Models.PartLookup, generously: a scene still shows only
        // its own). Null: none.
        public System.Func<VirtueCore.Models.Components, bool> StaticTagFilter()
        {
            if (scenes == null) return null;
            // (a 4.0.0 tour: labels are picked by their own tags, and "*"
            // picks them all, so every label may show)
            foreach (TourScene s in scenes)
                if (s?.model_settings != null && (s.model_settings.components.Count > 0 || s.model_settings.component_groups.Count > 0 || s.model_settings.all_components))
                    return c => c != null && !string.IsNullOrEmpty(c.name);
            var numbers = new HashSet<int>();
            var groups = new List<string>();
            bool legacy = false;
            foreach (TourScene s in scenes)
            {
                ModelSettings ms = s?.model_settings;
                if (ms == null) continue;
                numbers.UnionWith(ms.tags_active);
                foreach (string g in ms.tag_groups) if (!string.IsNullOrWhiteSpace(g)) groups.Add(g.Trim());
                legacy |= ms.legacyNumbering;
            }
            if (numbers.Count == 0 && groups.Count == 0) return null;
            return c => MayName(c, numbers, groups, legacy);
        }

        private static bool MayName(VirtueCore.Models.Components c, HashSet<int> numbers, List<string> groups, bool legacy)
        {
            if (c == null) return false;
            // (numbering before 3.3.0 counts built parts, unknown before the build)
            if (numbers.Count > 0 && (legacy || numbers.Contains(c.listPosition))) return true;
            foreach (string g in groups)
            {
                if (g.Equals("all", System.StringComparison.OrdinalIgnoreCase)) return true;
                if (!string.IsNullOrEmpty(c.include_ref) && c.include_ref.Equals(g, System.StringComparison.OrdinalIgnoreCase)) return true;
                bool prefix = g.Length > 2 && g.EndsWith("/*") && !g.EndsWith("//*");
                string p = prefix ? g.Substring(0, g.Length - 1) : null;
                if (prefix && !string.IsNullOrEmpty(c.include_ref) && c.include_ref.StartsWith(p, System.StringComparison.OrdinalIgnoreCase)) return true;
                if (c.tags != null && c.tags.Length > 0)
                {
                    foreach (string t in c.tags)
                    {
                        string tt = t == null ? "" : t.Trim();
                        if (tt.Equals(g, System.StringComparison.OrdinalIgnoreCase)) return true;
                        if (prefix && tt.StartsWith(p, System.StringComparison.OrdinalIgnoreCase)) return true;
                    }
                }
                else if (c.group != null)
                {
                    string gg = c.group.Trim();
                    if (gg.Equals(g, System.StringComparison.OrdinalIgnoreCase)) return true;
                    if (prefix && gg.StartsWith(p, System.StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            return false;
        }

        // A 4.0.0 tour in the layout below. Its include is an events file (whose
        // own include is the model) or a model; both are named by full path.
        private static Dictionary<string, object> FromTour(Dictionary<string, object> root, string path)
        {
            if (path == null) throw new System.FormatException("a 4.0.0 tour needs its own path to find what it includes");
            var header = root.TryGetValue("header", out object hv) ? hv as Dictionary<string, object> : null;
            if (header == null || !(header.TryGetValue("include", out object iv) && iv is List<object> inc) || inc.Count == 0 ||
                !(inc[0] is Dictionary<string, object> first) || !(first.TryGetValue("file", out object fv) && fv is string file))
                throw new System.FormatException("header: a tour includes the file it shows (\"include\": [{\"file\": ..., \"as\": ...}])");
            if (inc.Count > 1) throw new System.FormatException("header: a tour includes one file");
            string included = VirtueCore.Shared.SceneFiles.Resolve(path, file);
            string text = VirtueCore.Shared.MemoryFiles.ReadAllText(included);
            var files = new Dictionary<string, object> { { "version", "4.0.0" } };
            List<string> names = null;
            List<HashSet<string>> labels = null;
            string alias;
            List<string> keys = VirtueCore.Shared.SceneFormat.TopLevelKeys(text);
            if (keys.Contains("events"))
            {
                // (what each event's objects go by: stops pick their event by
                // it; events referenced from its includes read through them)
                VirtueCore.Shared.SceneFormat.ScanEvents(text, included, VirtueCore.Shared.SceneFiles.ReadInclude,
                                                         out names, out alias, out string modelFile, out labels);
                files["event_file"] = included;
                // An events file made of one include (its model) and events:
                // that include is the model. Otherwise the file is its own
                // model, its includes inside it.
                bool ownModel = keys.Contains("objects") || VirtueCore.Shared.SceneFormat.HeaderIncludeCount(text) > 1 ||
                                VirtueCore.Shared.SceneFormat.HasDefaultsObjects(text);
                if (modelFile != null && !ownModel) files["model_file"] = VirtueCore.Shared.SceneFiles.Resolve(included, modelFile);
                else if (ownModel)
                {
                    // Static objects in the world file itself, or several
                    // includes: the file is its own model, named by the
                    // tour's alias.
                    files["model_file"] = included;
                    alias = first.TryGetValue("as", out object av2) ? av2 as string : null;
                }
                else
                    // No static objects anywhere: still the file is its own
                    // (empty) model, so opening the tour replaces whatever
                    // model was loaded before, title included (one scene at
                    // a time).
                    files["model_file"] = included;
            }
            else
            {
                files["model_file"] = included;
                alias = first.TryGetValue("as", out object av) ? av as string : null;
            }
            return VirtueCore.Shared.SceneFormat.ToOldTour(root, files, names, alias, labels);
        }

        private static void ReadRefs(object value, List<string> into)
        {
            into.Clear();
            if (value is List<object> list)
                foreach (object x in list) { if (x is string s && s.Trim().Length > 0) into.Add(s.Trim()); }
        }

        private static void ReadPartRefs(Dictionary<string, object> model, string key, List<int> numbers, List<string> groups)
        {
            numbers.Clear();
            groups.Clear();
            if (!model.TryGetValue(key, out object value) || value == null) return;
            if (value is List<object> list)
            {
                foreach (object item in list) AddPartRef(item, numbers, groups);
            }
            else
            {
                AddPartRef(value, numbers, groups);
            }
        }

        private static void AddPartRef(object item, List<int> numbers, List<string> groups)
        {
            if (item is double d)
                numbers.Add((int)System.Math.Round(d));
            else if (item is string s && s.Trim().Length > 0)
                groups.Add(s.Trim());
        }
    }
}
