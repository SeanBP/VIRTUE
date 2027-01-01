using System.Collections.Generic;
using VirtueCore.Events;
using VirtueCore.Shared;

namespace VirtueCore.Tours
{
    // A world file's scenes as a tour plays them (tours merged into worlds,
    // Sean 2026-12-31): scene i is stop i, playing the world's scene i. A
    // scene's "camera" (SceneFormat.CompiledCamera) locks the view there; a
    // scene without one is a free stop (CameraSettings.free). Its
    // "transition" (WorldArrival) says how it is arrived at: at once, the
    // tour move, or a path (TourRunner). Its overrides (SceneFormat.SceneViewStrings)
    // pick what shows and what is outlined, static and animated objects
    // alike. Nothing is loaded again: the world already is.
    public static class WorldTour
    {
        // Whether a world plays as a tour: any scene with a camera or
        // overrides. Others play as worlds always have.
        public static bool Plays(EventDataWrapper world)
        {
            if (world?.events == null) return false;
            foreach (EventData e in world.events)
            {
                Event_Data d = e?.event_data;
                if (d == null) continue;
                if (!string.IsNullOrEmpty(d.camera_json) || !string.IsNullOrEmpty(d.transition_json) || !string.IsNullOrEmpty(d.override_show) ||
                    !string.IsNullOrEmpty(d.override_outline_on) || !string.IsNullOrEmpty(d.override_outline_off) ||
                    !string.IsNullOrEmpty(d.override_label_show)) return true;
            }
            return false;
        }

        public static TourFile FromWorld(EventDataWrapper world, string path)
        {
            var tour = new TourFile
            {
                header = new TourHeader
                {
                    version = "4.0.0",
                    events_file = path,
                    model_file = path,
                    length_scale = world.header != null && world.header.camera_scale > 0f ? world.header.camera_scale : 1f,
                    camera_editor = world.header != null && world.header.camera_editor,
                },
                scenes = new List<TourScene>(),
                world = true,
            };
            Header h = world.header;
            for (int i = 0; i < world.events.Count; i++)
            {
                Event_Data d = world.events[i]?.event_data ?? new Event_Data();
                var s = new TourScene();
                string show = string.IsNullOrEmpty(d.override_show) ? SceneFormat.AnyDepthAll : d.override_show;
                // (static objects: what shows, and the outlines asked for)
                s.model_settings.component_groups.Add(show);
                s.model_settings.linesFollowButton = true;
                if (!string.IsNullOrEmpty(d.override_outline_on)) s.model_settings.line_groups.Add(d.override_outline_on);
                if (!string.IsNullOrEmpty(d.override_outline_off)) s.model_settings.line_off_groups.Add(d.override_outline_off);
                if (!string.IsNullOrEmpty(d.override_label_show)) s.model_settings.label_groups.Add(d.override_label_show);
                // (its animated objects: the scene's own event)
                EventSettings es = s.event_settings;
                es.index = i;
                es.time_before = Pick(d.time_before, h != null ? h.time_before : -1f, es.time_before);
                es.speed = Pick(d.speed, h != null ? h.speed : -1f, es.speed);
                float after = Pick(d.time_after, h != null ? h.time_after : -1f, -1f);
                es.time_after = after >= 0f ? after : float.NaN;
                es.filtered = true;
                es.show.Add(show);
                if (!string.IsNullOrEmpty(d.override_outline_on)) es.outline.Add(d.override_outline_on);
                if (!string.IsNullOrEmpty(d.override_label_show)) es.label_show.Add(d.override_label_show);
                // (its camera: fixed, or none)
                s.camera_settings.free = true;
                if (!string.IsNullOrEmpty(d.camera_json) && MiniJson.Parse(d.camera_json) is Dictionary<string, object> cam)
                {
                    if (cam.TryGetValue("projection", out object pj) && pj is string ps) s.camera_settings.projection = ps;
                    s.camera_settings.position = Floats(cam, "position");
                    s.camera_settings.focus = Floats(cam, "focus");
                    s.camera_settings.free = s.camera_settings.position == null && s.camera_settings.focus == null;
                    // (formulas of t: followed as the scene plays)
                    if (cam.TryGetValue("moving", out object mv) && mv is Dictionary<string, object> moving)
                    {
                        var constants = new Dictionary<string, double>();
                        if (moving.TryGetValue("params", out object pv0) && pv0 is Dictionary<string, object> pd0)
                            foreach (var kv in pd0) if (kv.Value is double x) constants[kv.Key] = x;
                        s.camera_settings.movingPosition = Formulas(moving, "position", constants);
                        s.camera_settings.movingFocus = Formulas(moving, "focus", constants);
                    }
                }
                // (how it is arrived at: at once, the tour move, or a path)
                s.arrival = new WorldArrival();
                if (!string.IsNullOrEmpty(d.transition_json) && MiniJson.Parse(d.transition_json) is Dictionary<string, object> tr)
                {
                    if (tr.TryGetValue(SceneFormat.TransitionPathKey, out object pv) && pv is Dictionary<string, object> pd)
                    {
                        s.arrival.kind = WorldArrival.Kind.Path;
                        s.arrival.path = TourPath.FromJson(pd, "scene " + (i + 1));
                    }
                    else
                    {
                        s.arrival.kind = WorldArrival.Kind.Move;
                        if (tr.TryGetValue("seconds", out object sv) && sv is double sd) s.arrival.seconds = (float)sd;
                    }
                }
                // (the clock starts as the camera arrives; no text box: on-screen
                // text is the scene's HUD)
                s.wait = true;
                s.loop = false;
                es.loop = false;
                tour.scenes.Add(s);
            }
            return tour;
        }

        private static float Pick(float own, float file, float fallback) => own >= 0f ? own : file >= 0f ? file : fallback;

        private static System.Func<double, double>[] Formulas(Dictionary<string, object> d, string key, Dictionary<string, double> constants)
        {
            if (!(d.TryGetValue(key, out object v) && v is List<object> l) || l.Count != 3) return null;
            var o = new System.Func<double, double>[3];
            for (int k = 0; k < 3; k++)
            {
                if (l[k] is double x) o[k] = _ => x;
                else o[k] = VirtueCore.Events.PathExpression.Compile(l[k] as string ?? "0", constants);
            }
            return o;
        }

        private static float[] Floats(Dictionary<string, object> d, string key)
        {
            if (!(d.TryGetValue(key, out object v) && v is List<object> l) || l.Count != 3) return null;
            var o = new float[3];
            for (int k = 0; k < 3; k++) o[k] = l[k] is double x ? (float)x : 0f;
            return o;
        }
    }
}
