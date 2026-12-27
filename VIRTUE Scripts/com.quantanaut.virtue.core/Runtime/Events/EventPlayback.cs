using System;
using System.Collections.Generic;
using UnityEngine;

namespace VirtueCore.Events
{
    // Shows and hides each event's hits, blocks, clusters, jets and tracks as
    // its clock runs, for every edition's EventLoader.
    //
    // Each event's renderers are looked up once, when the event is built,
    // and kept in start-time order (and, for those given an end time, in
    // end-time order). A frame then only touches the objects whose start or
    // end it has just passed, instead of checking -- and calling
    // GetComponent on -- every object of the event every frame.
    //
    // Same results as before: an object shows once the clock reaches its
    // start and (if it has an end, see VanishAt) hides once the clock passes
    // its end; one whose start and end both pass in the same frame doesn't
    // show. If the clock goes back (the speed lowered mid-event), it starts
    // over from the beginning; what's already shown stays shown, as before.
    public sealed class EventPlayback
    {
        private sealed class Ev
        {
            public Renderer[] renderers = Array.Empty<Renderer>();
            public float[] start = Array.Empty<float>();
            public float[] end = Array.Empty<float>();
            public int[] labels = Array.Empty<int>();   // each renderer's object's EventLabels label
            public int[] byStart = Array.Empty<int>();
            public int[] byEnd = Array.Empty<int>();
            public ChangingColor[] changing = Array.Empty<ChangingColor>();   // colours that change, with their renderers' index
            public int[] changingIndex = Array.Empty<int>();
            public ChangingShape[] shapes = Array.Empty<ChangingShape>();   // places and shapes that change, likewise
            public int[] shapeIndex = Array.Empty<int>();
            public int reveal, hide;
            public float lastT = float.NegativeInfinity;
        }

        private Ev[] events = Array.Empty<Ev>();

        // What each event was built from: its object and time lists, and their
        // counts. When the loader replaces or refills them (a new file, or the
        // event finishing loading), the event is built again.
        private object[][] sources = Array.Empty<object[]>();
        private int[][] counts = Array.Empty<int[]>();

        // The objects are being destroyed: forget them.
        public void Clear()
        {
            events = Array.Empty<Ev>();
            sources = Array.Empty<object[]>();
            counts = Array.Empty<int[]>();
            EventLabels.ForgetObjects();
        }

        // Event i's objects of each kind, with their start times (same
        // order). Call before using event i: it costs a few comparisons when
        // nothing has changed, and builds the event's lists when it has.
        public void Sync(int i,
            IReadOnlyList<GameObject> hits, IReadOnlyList<float> hitTimes,
            IReadOnlyList<GameObject> blocks, IReadOnlyList<float> blockTimes,
            IReadOnlyList<GameObject> clusters, IReadOnlyList<float> clusterTimes,
            IReadOnlyList<GameObject> jets, IReadOnlyList<float> jetTimes,
            IReadOnlyList<GameObject> tracks, IReadOnlyList<float> trackTimes)
        {
            if (i < 0) return;
            if (i >= events.Length)
            {
                int n = Math.Max(i + 1, events.Length * 2);
                Array.Resize(ref events, n);
                Array.Resize(ref sources, n);
                Array.Resize(ref counts, n);
            }

            object[] src = sources[i];
            int[] cnt = counts[i];
            if (events[i] != null && src != null &&
                Same(src, cnt, 0, hits) && Same(src, cnt, 1, hitTimes) &&
                Same(src, cnt, 2, blocks) && Same(src, cnt, 3, blockTimes) &&
                Same(src, cnt, 4, clusters) && Same(src, cnt, 5, clusterTimes) &&
                Same(src, cnt, 6, jets) && Same(src, cnt, 7, jetTimes) &&
                Same(src, cnt, 8, tracks) && Same(src, cnt, 9, trackTimes))
                return;

            sources[i] = new object[] { hits, hitTimes, blocks, blockTimes, clusters, clusterTimes, jets, jetTimes, tracks, trackTimes };
            counts[i] = new[] { N(hits), N(hitTimes), N(blocks), N(blockTimes), N(clusters), N(clusterTimes), N(jets), N(jetTimes), N(tracks), N(trackTimes) };

            var renderers = new List<Renderer>();
            var start = new List<float>();
            var end = new List<float>();
            var labels = new List<int>();
            var changing = new List<ChangingColor>();
            var changingIndex = new List<int>();
            var shapes = new List<ChangingShape>();
            var shapeIndex = new List<int>();
            Add(hits, hitTimes, renderers, start, end, labels, changing, changingIndex, shapes, shapeIndex);
            Add(blocks, blockTimes, renderers, start, end, labels, changing, changingIndex, shapes, shapeIndex);
            Add(clusters, clusterTimes, renderers, start, end, labels, changing, changingIndex, shapes, shapeIndex);
            Add(jets, jetTimes, renderers, start, end, labels, changing, changingIndex, shapes, shapeIndex);
            Add(tracks, trackTimes, renderers, start, end, labels, changing, changingIndex, shapes, shapeIndex);

            var ev = new Ev
            {
                renderers = renderers.ToArray(),
                start = start.ToArray(),
                end = end.ToArray(),
                labels = labels.ToArray(),
                changing = changing.ToArray(),
                changingIndex = changingIndex.ToArray(),
                shapes = shapes.ToArray(),
                shapeIndex = shapeIndex.ToArray()
            };
            ev.byStart = Order(ev.start, all: true);
            ev.byEnd = Order(ev.end, all: false);
            events[i] = ev;
        }

        private static int N<T>(IReadOnlyList<T> list) => list?.Count ?? -1;

        private static bool Same<T>(object[] src, int[] cnt, int k, IReadOnlyList<T> list) =>
            ReferenceEquals(src[k], list) && cnt[k] == N(list);

        private static void Add(IReadOnlyList<GameObject> objects, IReadOnlyList<float> times,
                                List<Renderer> renderers, List<float> start, List<float> end, List<int> labels,
                                List<ChangingColor> changing, List<int> changingIndex,
                                List<ChangingShape> shapes, List<int> shapeIndex)
        {
            if (objects == null || times == null) return;
            int n = Math.Min(objects.Count, times.Count);
            for (int k = 0; k < n; k++)
            {
                GameObject go = objects[k];
                if (go == null || !go.TryGetComponent(out Renderer r)) continue;
                if (go.TryGetComponent(out ChangingColor cc))
                {
                    changing.Add(cc);
                    changingIndex.Add(renderers.Count);
                }
                if (go.TryGetComponent(out ChangingShape cs))
                {
                    shapes.Add(cs);
                    shapeIndex.Add(renderers.Count);
                }
                renderers.Add(r);
                labels.Add(EventLabels.Of(go));
                start.Add(times[k]);
                end.Add(go.TryGetComponent(out VanishAt v) ? v.end : float.NaN);
            }
        }

        // Indices sorted by value (NaN last, or left out).
        private static int[] Order(float[] values, bool all)
        {
            var idx = new List<int>(values.Length);
            for (int k = 0; k < values.Length; k++)
                if (all || !float.IsNaN(values[k])) idx.Add(k);
            idx.Sort((a, b) =>
            {
                float x = values[a], y = values[b];
                bool nx = float.IsNaN(x), ny = float.IsNaN(y);
                if (nx || ny) return nx == ny ? a.CompareTo(b) : (nx ? 1 : -1);
                int c = x.CompareTo(y);
                return c != 0 ? c : a.CompareTo(b);
            });
            return idx.ToArray();
        }

        private Ev At(int i) => i >= 0 && i < events.Length ? events[i] : null;

        public int Count(int i) => At(i)?.renderers.Length ?? 0;

        // The event's clock starts again (its objects are being cleared).
        public void Restart(int i)
        {
            Ev ev = At(i);
            if (ev == null) return;
            ev.reveal = 0;
            ev.hide = 0;
            ev.lastT = float.NegativeInfinity;
        }

        // The event's clock is at t: show what has started, hide what has ended.
        public void Advance(int i, float t)
        {
            Ev ev = At(i);
            if (ev == null) return;
            int[] byStart = ev.byStart;
            int[] byEnd = ev.byEnd;
            if (t < ev.lastT)
            {
                // The clock gone back (a transition played backward, the
                // slider): those not started by t hidden again, and those
                // whose end is now ahead shown again (their start is before
                // t, as their end is after it).
                while (ev.reveal > 0 && !(ev.start[byStart[ev.reveal - 1]] <= t))
                {
                    Renderer r = ev.renderers[byStart[--ev.reveal]];
                    if (r != null) r.enabled = false;
                }
                while (ev.hide > 0 && !(t > ev.end[byEnd[ev.hide - 1]]))
                {
                    int k = byEnd[--ev.hide];
                    Renderer r = ev.renderers[k];
                    if (r != null && ev.start[k] <= t && EventLabels.Shows(ev.labels[k])) r.enabled = true;
                }
            }
            ev.lastT = t;

            while (ev.reveal < byStart.Length)
            {
                int k = byStart[ev.reveal];
                if (!(ev.start[k] <= t)) break;   // (NaN: never)
                ev.reveal++;
                if (t > ev.end[k]) continue;      // already over (NaN end: never)
                Renderer r = ev.renderers[k];
                if (r != null && EventLabels.Shows(ev.labels[k])) r.enabled = true;   // (a tour stop's objects.show)
            }

            while (ev.hide < byEnd.Length)
            {
                int k = byEnd[ev.hide];
                if (!(t > ev.end[k])) break;
                ev.hide++;
                Renderer r = ev.renderers[k];
                if (r != null) r.enabled = false;
            }

            // Colours that change: those showing.
            for (int c = 0; c < ev.changing.Length; c++)
            {
                Renderer r = ev.renderers[ev.changingIndex[c]];
                if (r != null && r.enabled && ev.changing[c] != null) ev.changing[c].Apply(t);
            }
            // Places and shapes that change: likewise.
            for (int c = 0; c < ev.shapes.Length; c++)
            {
                Renderer r = ev.renderers[ev.shapeIndex[c]];
                if (r != null && r.enabled && ev.shapes[c] != null) ev.shapes[c].Apply(t);
            }
        }

        // The whole event at once (nothing hides).
        public void ShowAll(int i)
        {
            Ev ev = At(i);
            if (ev == null) return;
            for (int k = 0; k < ev.renderers.Length; k++)
            {
                Renderer r = ev.renderers[k];
                if (r != null && EventLabels.Shows(ev.labels[k])) r.enabled = true;
            }
            ev.reveal = ev.byStart.Length;
            ev.hide = 0;
            ev.lastT = float.PositiveInfinity;
        }

        // The event's objects a tour stop outlines (objects.outline) get
        // their outlines, the rest none.
        public void ApplyOutlines(int i)
        {
            Ev ev = At(i);
            if (ev == null) return;
            for (int k = 0; k < ev.renderers.Length; k++)
            {
                Renderer r = ev.renderers[k];
                if (r == null) continue;
                GameObject go = r.gameObject;
                bool on = EventLabels.Outlines(ev.labels[k]);
                if (on || EventOutline.Has(go)) EventOutline.Set(go, on);
            }
        }

        // Hides up to `batch` of the event's objects from `next` on; true
        // once all are hidden.
        public bool HideSome(int i, ref int next, int batch)
        {
            Ev ev = At(i);
            if (ev == null) return true;
            Renderer[] rs = ev.renderers;
            int stop = Math.Min(rs.Length, next + Math.Max(1, batch));
            for (; next < stop; next++)
            {
                Renderer r = rs[next];
                if (r != null) r.enabled = false;
            }
            return next >= rs.Length;
        }
    }
}
