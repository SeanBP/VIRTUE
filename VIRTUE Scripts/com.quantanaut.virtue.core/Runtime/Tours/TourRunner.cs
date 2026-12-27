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
        void SetEventClock(float seconds);
        void ShowText(TourText text);
        // The scene's color bar (hidden unless it asks: TourColorBar.show).
        void ShowColorBar(TourColorBar bar);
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
            if (first < 0) yield break;
            Stop = first;
            Moving = false;
            plan.Clear();
            stepAt = -1;
            TourScene s = scenes[first];
            stage.Fade(s.model_settings, fadeSeconds);
            ShowScene(s);
            stage.ClearEvent();
            stage.PlaceCamera(StopPosition(first), StopFocus(first));
            yield return null;
            Arrive(first, s, true);
        }

        public IEnumerator Next() => Go(1);
        public IEnumerator Back() => Go(-1);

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

        // A scene's text box and color bar.
        private void ShowScene(TourScene scene)
        {
            stage.ShowText(scene.text);
            stage.ShowColorBar(scene.color_bar);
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
            float seconds = stage.BeginMove(StopPosition(target), StopFocus(target));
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
