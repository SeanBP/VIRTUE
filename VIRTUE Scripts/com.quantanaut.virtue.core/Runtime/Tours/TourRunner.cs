using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace VirtueCore.Tours
{
    // What a tour plays on: each edition's camera, model fades, event and
    // text box (its TourMaker).
    public interface ITourStage
    {
        // The camera at once at a place (world coordinates): a transition's
        // every frame, and the first stop's.
        void PlaceCamera(Vector3 worldPosition, Vector3 worldFocus);
        // The edition's own eased move there (today's move between stops);
        // returns how long it takes.
        float BeginMove(Vector3 worldPosition, Vector3 worldFocus);
        // The same move in `seconds` (a world scene's "transition": {"seconds"});
        // an edition without it moves in its own time.
        float BeginMove(Vector3 worldPosition, Vector3 worldFocus, float seconds) => BeginMove(worldPosition, worldFocus);
        bool Moving { get; }
        // The camera has arrived at a stop: its projection (orthographic if it
        // asks), and whatever counts from arrival (autoplay).
        void Arrived(int stop, TourScene scene, Vector3 worldPosition, Vector3 worldFocus);
        // The camera leaves the stop it was at.
        void Leaving();
        void Fade(ModelSettings objects, float seconds);
        void ClearEvent();
        // clocked: a transition's collision, on SetEventClock's seconds.
        void StartEvent(EventSettings settings, bool clocked);
        // A file's scene (WorldTour): the one it opens at (its show and
        // outlines; the loader starts it), and one arrived at with no
        // transition (the scene left cleared and this one playing, in one step).
        void OpenEvent(EventSettings settings) { }
        void StepEvent(EventSettings settings) => StartEvent(settings, false);
        void SetEventClock(float seconds);
        void ShowText(TourText text);
        // The scene's clock and the event's HUD (TourView).
        void ShowView(TourView view);
    }

    // A tour's scenes as they play (S9): stops, where the camera rests, and
    // transitions between them, whose cameras (and collisions) run on their
    // own clocks. Next plays the transitions after the stop, in order, and
    // arrives at the next stop; two stops with nothing between have the
    // edition's own move. Back is the exact reverse: the transitions before
    // the stop, each from its end back to 0, in reverse order; the stop
    // reached starts as if its "wait" were true. The list wraps round at its
    // ends both ways. Pressed mid-move, the same way again drops the rest
    // and moves straight to the stop after the one being approached; the
    // other way plays back what was played, to the stop just left (which
    // starts as if "wait" were true).
    //
    // Fades: at each place one scene meets the next, its parts fade to the
    // next's (ComponentMakerBase's fade time, at most half the move):
    //   - into a stop, over the end of the move, finishing as the camera
    //     arrives;
    //   - into a transition, at its start: with "wait" (the default) the
    //     camera holds while the parts fade and then its clock starts;
    //     without, the clock starts with the fade.
    // A scene's moving objects pop in when its clock starts (a stop: as the
    // camera arrives with "wait", else as the fade begins) and go when the
    // next scene's fade begins. A transition's text shows for its move (no
    // text: no text box); a stop's from its arrival after a transition, or
    // as the move to it starts.
    //
    // The edition starts each of the IEnumerators below with StartCoroutine,
    // stopping the one running first.
    public sealed class TourRunner
    {
        private readonly ITourStage stage;
        private readonly TourFile tour;
        private readonly List<TourScene> scenes;
        private readonly TourPath.Bound[] bound;
        private readonly float fadeSeconds;

        public TourRunner(ITourStage stage, TourFile tour, float fadeSeconds)
        {
            this.stage = stage;
            this.tour = tour;
            scenes = tour.scenes;
            this.fadeSeconds = fadeSeconds;
            bound = new TourPath.Bound[scenes.Count];
            for (int i = 0; i < scenes.Count; i++) if (IsTransition(i)) Bind(i, 0);
        }

        // The stop the tour is at, or last left.
        public int Stop { get; private set; } = -1;
        // The camera is moving (a transition, a move or a fade before one).
        public bool Moving { get; private set; }
        public int FirstStop
        {
            get
            {
                for (int i = 0; i < scenes.Count; i++) if (!IsTransition(i)) return i;
                return -1;
            }
        }

        private bool IsTransition(int i) => scenes[i] != null && scenes[i].IsTransition;
        // A stop without a camera (a world's scene with none): the view is free.
        private bool IsFree(int i) => scenes[i]?.camera_settings != null && scenes[i].camera_settings.free;
        private int Wrap(int i) => ((i % scenes.Count) + scenes.Count) % scenes.Count;

        // The stop after (dir 1) or before (-1) scene i, and the transitions
        // between, in the order they're met.
        private int StopFrom(int i, int dir, List<int> between)
        {
            between?.Clear();
            for (int k = 1; k <= scenes.Count; k++)
            {
                int j = Wrap(i + dir * k);
                if (!IsTransition(j)) return j;
                between?.Add(j);
            }
            return i;
        }

        // A transition's path between the cameras either side: it starts where
        // the scene before it leaves the camera, and heads for the next stop.
        private void Bind(int i, int depth)
        {
            if (bound[i] != null) return;
            if (depth > scenes.Count) throw new InvalidOperationException("tour: transitions with no stop between");
            int prev = Wrap(i - 1);
            double[] p0, f0;
            if (IsTransition(prev))
            {
                Bind(prev, depth + 1);
                p0 = new double[3]; f0 = new double[3];
                bound[prev].At(bound[prev].End, p0, f0);
            }
            else
            {
                p0 = scenes[prev].camera_settings.FilePosition(tour.header);
                f0 = scenes[prev].camera_settings.FileFocus(tour.header);
            }
            int next = StopFrom(i, 1, null);
            bound[i] = scenes[i].path.Bind(p0, f0, scenes[next].camera_settings.FilePosition(tour.header),
                                           scenes[next].camera_settings.FileFocus(tour.header), !IsTransition(Wrap(i + 1)), "scene " + i);
        }

        private Vector3 StopPosition(int s) => scenes[s].camera_settings.WorldPosition(tour.header);
        private Vector3 StopFocus(int s) => scenes[s].camera_settings.WorldFocus(tour.header);

        private float FadeFor(double length) => Mathf.Max(0.02f, Mathf.Min(fadeSeconds, (float)(length / 2.0)));

        // ---- the plan of a move: transitions (clock from -> to), else the
        // edition's move, then the stop

        private sealed class Step
        {
            public int scene;            // a transition
            public double from, to;      // its clock, either way
            public bool resumed;         // already playing (pressed mid-move): no fade or event start at its start
        }

        private readonly List<Step> plan = new List<Step>();
        private int target, origin, routeDir;
        private bool forcedWait;
        // (where the plan has got to: the step, and its clock)
        private int stepAt = -1;
        private double clock;
        private bool eventStarted;       // the target stop's event already started (no "wait")

        // Opening the tour: the first stop, in place.
        public IEnumerator Open()
        {
            int first = FirstStop;
            StopFollowing();
            if (first < 0) yield break;
            Stop = first;
            Moving = false;
            plan.Clear();
            stepAt = -1;
            TourScene s = scenes[first];
            stage.Fade(s.model_settings, fadeSeconds);
            ShowScene(s);
            stage.ClearEvent();
            if (!IsFree(first)) stage.PlaceCamera(StopPosition(first), StopFocus(first));
            yield return null;
            Arrive(first, s, true);
        }

        // A file opening at one of its scenes (the first, or the one it was
        // left at): its show, outlines and camera in place at once; the
        // loader starts it playing.
        public void OpenAt(int stop)
        {
            StopFollowing();
            if (scenes.Count == 0) return;
            stop = Mathf.Clamp(stop, 0, scenes.Count - 1);
            Stop = stop;
            Moving = false;
            plan.Clear();
            stepAt = -1;
            TourScene s = scenes[stop];
            stage.Fade(s.model_settings, 0f);
            if (!IsFree(stop)) stage.PlaceCamera(StopPosition(stop), StopFocus(stop));
            stage.OpenEvent(s.event_settings);
            Arrive(stop, s, false);
            Follow(stop);
        }

        public IEnumerator Next() => tour.world ? WorldGo(1) : Go(1);
        public IEnumerator Back() => tour.world ? WorldGo(-1) : Go(-1);

        // ---- a file's scenes (WorldTour): every scene a stop, the one
        // arrived at saying how (its WorldArrival, Sean 2026-12-31):
        //   - none: its parts and animated objects switch at once (the step
        //     Next and Previous have always made), the camera jumps to its
        //     camera (none: stays where the user has it);
        //   - Move: the parts fade and the camera makes the edition's move
        //     (in "seconds" if given); a scene without a camera fades only;
        //   - Path: the parts fade and the camera follows the path from
        //     wherever it is to the scene's camera.
        // After a move its animated objects start on arrival. Pressed
        // mid-move: on from the scene being approached. The scene's screen
        // objects and text show from the press in every case.
        private IEnumerator WorldGo(int dir)
        {
            if (Stop < 0) yield break;
            int from = Moving ? target : Stop;
            target = Wrap(from + dir);
            if (!Moving) stage.Leaving();
            StopFollowing();
            Moving = true;
            Stop = from;
            TourScene s = scenes[target];
            // (its screen objects and text show from the press, whatever the
            // arrival: pressing ahead shows each scene's at once)
            VirtueCore.SceneLoading.EventLoaderBase.HudAhead = s.event_settings != null ? s.event_settings.index : -1;
            WorldArrival a = s.arrival ?? new WorldArrival();
            bool free = IsFree(target);
#if VIRTUE_DEV
            if (Log) Debug.Log("[TourLog] world scene " + target + " arrival " + a.kind + (a.seconds > 0f ? " " + a.seconds + " s" : "") + " frame " + Time.frameCount);
#endif
            if (a.kind == WorldArrival.Kind.Instant)
            {
                stage.Fade(s.model_settings, 0f);
                if (!free) stage.PlaceCamera(StopPosition(target), StopFocus(target));
                stage.StepEvent(s.event_settings);
                Stop = target;
                Moving = false;
                Arrive(target, s, false);
                Follow(target);
                yield break;
            }
            stage.ClearEvent();
            ShowScene(s);
            if (a.kind == WorldArrival.Kind.Move)
            {
                float fade = a.seconds > 0f ? Mathf.Min(fadeSeconds, a.seconds) : fadeSeconds;
                stage.Fade(s.model_settings, fade);
                if (!free)
                {
                    if (a.seconds > 0f) stage.BeginMove(StopPosition(target), StopFocus(target), a.seconds);
                    else stage.BeginMove(StopPosition(target), StopFocus(target));
                    yield return null;
                    while (stage.Moving) yield return null;
                }
                else
                    for (float h = 0f; h < fade; h += Time.deltaTime) yield return null;
            }
            else
            {
                // (the path from the camera as it is, toward the scene's camera
                // -- none: back where it started)
                CurrentFileCamera(out double[] p0, out double[] f0);
                double[] p1 = free ? p0 : scenes[target].camera_settings.FilePosition(tour.header);
                double[] f1 = free ? f0 : scenes[target].camera_settings.FileFocus(tour.header);
                TourPath.Bound b = a.path.Bind(p0, f0, p1, f1, !free, "scene " + target);
                stage.Fade(s.model_settings, FadeFor(b.End));
                var pos = new double[3];
                var foc = new double[3];
                for (double t = 0.0; ; t += Time.deltaTime)
                {
                    if (t > b.End) t = b.End;
                    b.At(t, pos, foc);
                    stage.PlaceCamera(CameraSettings.ToWorld(pos[0], pos[1], pos[2], tour.header),
                                      CameraSettings.ToWorld(foc[0], foc[1], foc[2], tour.header));
                    if (t >= b.End) break;
                    yield return null;
                }
            }
            Stop = target;
            Moving = false;
            Arrive(target, s, true);
            Follow(target);
        }

        // ---- a world scene whose camera changes with its clock (formulas
        // of t, Sean 2027-01-01): placed every frame from the scene's time
        // while it plays, from its arrival until the next move starts or the
        // file stops playing.
        private sealed class Follower : MonoBehaviour
        {
            public Action tick;
            private void LateUpdate() => tick?.Invoke();
        }

        private static Follower follower;
        private static readonly int EventNowId = Shader.PropertyToID("_VirtueEventNow");

        private static void StopFollowing()
        {
            if (follower != null) follower.tick = null;
        }

        private void Follow(int s)
        {
            StopFollowing();
            CameraSettings cs = scenes[s]?.camera_settings;
            if (cs == null || cs.free || (cs.movingPosition == null && cs.movingFocus == null)) return;
            if (follower == null)
            {
                var go = new GameObject("Scene Camera Follower") { hideFlags = HideFlags.HideInHierarchy };
                UnityEngine.Object.DontDestroyOnLoad(go);
                follower = go.AddComponent<Follower>();
            }
            double[] p = cs.FilePosition(tour.header), f = cs.FileFocus(tour.header);
            follower.tick = () =>
            {
                if (!VirtueCore.SceneLoading.EventLoaderBase.ScenesPlaying) { StopFollowing(); return; }
                double t = Shader.GetGlobalFloat(EventNowId);
                for (int k = 0; k < 3; k++)
                {
                    if (cs.movingPosition != null) p[k] = cs.movingPosition[k](t);
                    if (cs.movingFocus != null) f[k] = cs.movingFocus[k](t);
                }
                stage.PlaceCamera(CameraSettings.ToWorld(p[0], p[1], p[2], tour.header), CameraSettings.ToWorld(f[0], f[1], f[2], tour.header));
            };
        }

        // The camera now, in file coordinates: Camera.main, its focus straight
        // ahead (as far as the camera is from the scene's own focus, else 10).
        private void CurrentFileCamera(out double[] position, out double[] focus)
        {
            Camera cam = Camera.main;
            Vector3 p = cam != null ? VirtueCore.Shared.WorldOrigin.ToWorld(cam.transform.position) : Vector3.zero;
            Vector3 fwd = cam != null ? cam.transform.forward : Vector3.forward;
            float d = 10f;
            if (Stop >= 0 && !IsFree(Stop))
                d = Mathf.Max(0.01f, Vector3.Distance(p, StopFocus(Stop)));
            position = CameraSettings.ToFile(p, tour.header);
            focus = CameraSettings.ToFile(p + fwd * d, tour.header);
        }

        // Restart Tour: the edition's move to the first stop (no transitions).
        public IEnumerator Restart()
        {
            int first = FirstStop;
            if (first < 0) return Nothing();
            origin = Stop;
            target = first;
            routeDir = 1;
            forcedWait = false;
            plan.Clear();
            return Play(true);
        }

        // Replay Scene: the stop's clock from its start (the camera stays).
        public void Replay()
        {
            if (Moving || Stop < 0) return;
            Arrive(Stop, scenes[Stop], true);
        }

        private static IEnumerator Nothing() { yield break; }

        private IEnumerator Go(int dir)
        {
            if (Stop < 0) return Nothing();
            plan.Clear();
            var between = new List<int>();
            if (!Moving)
            {
                origin = Stop;
                target = StopFrom(Stop, dir, between);
                routeDir = dir;
                forcedWait = dir < 0;
                foreach (int j in between)
                    plan.Add(new Step { scene = j, from = dir > 0 ? 0.0 : bound[j].End, to = dir > 0 ? bound[j].End : 0.0 });
                return Play(plan.Count == 0);
            }
            if (dir == routeDir)
            {
                // (the same way again: straight on to the stop after the one
                // being approached)
                origin = Stop;
                target = StopFrom(target, dir, null);
                forcedWait = dir < 0;
                if (stepAt >= 0) stage.ClearEvent();   // (a transition's collision, which would stop where it was)
                return Play(true);
            }
            // (the other way: back over what was played, to the stop just left)
            var back = new List<Step>();
            if (stepAt >= 0 && stepAt < lastPlan.Count)
            {
                Step now = lastPlan[stepAt];
                back.Add(new Step { scene = now.scene, from = clock, to = now.from, resumed = true });
                for (int k = stepAt - 1; k >= 0; k--)
                    back.Add(new Step { scene = lastPlan[k].scene, from = lastPlan[k].to, to = lastPlan[k].from });
            }
            int returnTo = origin;
            origin = target;
            target = returnTo;
            routeDir = dir;
            forcedWait = true;
            plan.AddRange(back);
            return Play(plan.Count == 0);
        }

        // (the plan being played, for a press the other way)
        private readonly List<Step> lastPlan = new List<Step>();

        private IEnumerator Play(bool edition)
        {
            lastPlan.Clear();
            lastPlan.AddRange(plan);
            if (!Moving) stage.Leaving();
            Moving = true;
            eventStarted = false;
            Stop = origin;
            for (stepAt = 0; stepAt < lastPlan.Count; stepAt++)
            {
                IEnumerator run = Transition(lastPlan[stepAt], stepAt == lastPlan.Count - 1);
                while (run.MoveNext()) yield return run.Current;
            }
            stepAt = -1;
            if (edition)
            {
                IEnumerator run = EditionMove();
                while (run.MoveNext()) yield return run.Current;
            }
            Stop = target;
            Moving = false;
            Arrive(target, scenes[target], !eventStarted);
        }

#if VIRTUE_DEV
        public static bool Log = true;
#endif

        // A scene's text box, clock and HUD.
        private void ShowScene(TourScene scene)
        {
            stage.ShowText(scene.text);
            stage.ShowView(scene.view);
        }

        private void Arrive(int s, TourScene scene, bool startEvent)
        {
#if VIRTUE_DEV
            if (Log)
            {
                Vector3 p = StopPosition(s);
                Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "[TourLog] arrive stop {0} pos {1:F3} {2:F3} {3:F3} event {4} frame {5}", s, p.x, p.y, p.z, startEvent, Time.frameCount));
            }
#endif
            if (!scene.IsTransition)
            {
                ShowScene(scene);
                if (startEvent) stage.StartEvent(scene.event_settings, false);
            }
            stage.Arrived(s, scene, StopPosition(s), StopFocus(s));
        }

        // The edition's move to the target stop, as tours always moved: its
        // text and the fade to its parts as the move starts (the scene before's
        // moving objects go then); its event starts on arrival, or with the
        // move if it doesn't wait (and Back didn't get here).
        private IEnumerator EditionMove()
        {
            TourScene s = scenes[target];
            FadeInto(target, fadeSeconds);
            ShowScene(s);
            // (a scene without a camera: the view stays where the user has it)
            float seconds = IsFree(target) ? 0f : stage.BeginMove(StopPosition(target), StopFocus(target));
#if VIRTUE_DEV
            if (Log) Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[TourLog] move to stop {0} ({1:F2} s) frame {2}", target, seconds, Time.frameCount));
#endif
            yield return null;
            while (stage.Moving) yield return null;
        }

        // Fades to a stop's parts; the scene before's moving objects go.
        private void FadeInto(int stop, float seconds)
        {
#if VIRTUE_DEV
            if (Log) Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture, "[TourLog] fade into stop {0} ({1:F2} s) frame {2}", stop, seconds, Time.frameCount));
#endif
            stage.Fade(scenes[stop].model_settings, seconds);
            if (!forcedWait && !scenes[stop].wait)
            {
                stage.StartEvent(scenes[stop].event_settings, false);
                eventStarted = true;
            }
            else stage.ClearEvent();
        }

        // One transition, its clock from step.from to step.to (either way).
        private IEnumerator Transition(Step step, bool last)
        {
            int j = step.scene;
            TourScene s = scenes[j];
            TourPath.Bound b = bound[j];
            int dir = step.to >= step.from ? 1 : -1;
            float f = FadeFor(b.End);
            ShowScene(s);
            var pos = new double[3];
            var foc = new double[3];
            void Place(double at)
            {
                b.At(at, pos, foc);
                Vector3 wp = CameraSettings.ToWorld(pos[0], pos[1], pos[2], tour.header);
                stage.PlaceCamera(wp, CameraSettings.ToWorld(foc[0], foc[1], foc[2], tour.header));
#if VIRTUE_DEV
                // (probes: the path's places, to see it never jumps)
                if (Log && (Time.frameCount % 10 == 0 || at == step.from || at == step.to))
                    Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        "[TourLog] scene {0} clock {1:F3} pos {2:F3} {3:F3} {4:F3}", j, at, wp.x, wp.y, wp.z));
#endif
            }
            clock = step.from;

            // Its start: the fade into it, and its collision's clock starting.
            if (step.resumed)
                stage.Fade(s.model_settings, f);   // (back to its own parts, if a fade had begun)
            else if (dir > 0)
            {
                stage.Fade(s.model_settings, f);
                stage.ClearEvent();
                if (s.wait)
                {
                    // (the camera holds while the parts fade)
                    for (float h = 0f; h < f; h += Time.deltaTime)
                    {
                        Place(step.from);
                        yield return null;
                    }
                }
                stage.SetEventClock((float)clock);
                stage.StartEvent(s.event_settings, true);
            }
            else
            {
                // (backward from its end: the stop after it fades back to its
                // parts as its clock runs back; a transition after it has
                // already faded to them)
                stage.Fade(s.model_settings, f);
                stage.SetEventClock((float)clock);
                stage.StartEvent(s.event_settings, true);
            }

            // The path, with the fade at its end: into the stop after it
            // (forward, the last before the stop), or back into the scene
            // before it (backward).
            bool endFaded = false;
            int before = Wrap(j - 1);
            while (true)
            {
                Place(clock);
                stage.SetEventClock((float)clock);
                if (!endFaded)
                {
                    if (dir > 0 && last && clock >= b.End - f && !IsTransition(target))
                    {
                        endFaded = true;
                        FadeInto(target, f);
                    }
                    else if (dir < 0 && !s.wait && clock <= f && step.to <= 0.0)
                    {
                        endFaded = true;
                        stage.Fade(scenes[before].model_settings, f);
                    }
                }
                if (dir > 0 ? clock >= step.to : clock <= step.to) break;
                yield return null;
                clock += dir * Time.deltaTime;
                if (dir > 0 ? clock > step.to : clock < step.to) clock = step.to;
            }

            if (dir < 0 && step.to <= 0.0)
            {
                // Back at its start: its collision goes; with "wait" the
                // camera holds while the parts fade back.
                stage.ClearEvent();
                if (!endFaded)
                {
                    stage.Fade(scenes[before].model_settings, f);
                    if (s.wait)
                        for (float h = 0f; h < f; h += Time.deltaTime)
                        {
                            Place(0.0);
                            yield return null;
                        }
                }
            }
            else if (dir > 0 && last && !endFaded)
                FadeInto(target, f);
        }
    }
}
