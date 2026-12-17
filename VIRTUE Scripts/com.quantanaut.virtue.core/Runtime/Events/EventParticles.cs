using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace VirtueCore.Events
{
    // The spheres of an event file's particles: the header's (shown with
    // every event) and each event's own. Animate places and shows the ones
    // whose time has come for the current event time; everything else stays
    // hidden.
    //
    // A particle with a path is shown from time[0] to time[1] at its path's
    // position; one with qOverP/angle_rad/vertex instead moves along that
    // helix (in its own B field) from vertex at time[0] until time[1]. Either
    // may give a boundary, and is then hidden from the moment it first leaves
    // it. Both ends of the time are included, so where one particle's segment
    // ends at the time the next one's starts there's no frame without either.
    // A particle given a single start time stays until the end (FileFormat
    // gives it the end FileFormat.Forever).
    //
    // Files can have hundreds of thousands of particles (one per segment of a
    // beam's route), only a few of them showing at any moment, so particles
    // don't get a sphere each: spheres are pooled per look (size and colour),
    // one material per look, and each frame the showing particles take
    // spheres from their look's pool.
    public sealed class EventParticles
    {
        private delegate bool WorldAt(double t, out Vector3 world);

        private sealed class Item
        {
            public double start, end;   // shown for start <= t <= end
            public WorldAt at;          // Unity coordinates, metres, before display scale
            public int look;
        }

        private sealed class Look
        {
            public float size;
            public float[] color;
            public Func<float[], Material> makeMaterial;
            public readonly List<GameObject> pool = new List<GameObject>();
            public readonly List<Renderer> renderers = new List<Renderer>();
            public int used;      // spheres placed this frame
            public int shown;     // spheres left enabled last frame
        }

        private readonly List<Item> header = new List<Item>();
        private List<Item>[] perEvent = new List<Item>[0];
        private readonly List<Look> looks = new List<Look>();
        private readonly Dictionary<string, int> lookIndex = new Dictionary<string, int>();
        private float units = 1f;   // metres per file length unit
        private float scale = 1f;   // display scale
        private float lightSpeed = 0.299792458f;   // metres per file time unit
        private double eScale = 1.0;
        private float legacyB = 0f;
        private Vector3 legacyBDirection = Vector3.forward;

        public bool Any
        {
            get
            {
                if (header.Count > 0) return true;
                foreach (var list in perEvent)
                    if (list != null && list.Count > 0) return true;
                return false;
            }
        }

        // Clears everything and makes room for numEvents events' particles.
        // nsPerTimeUnit: the file's time_unit in ns (times are in that unit).
        // eScale: the file's energy unit (for helix momenta, as for tracks);
        // legacyB / legacyBDirection: the header's older tracker_settings
        // field, for helix particles that don't give their own.
        public void Reset(int numEvents, float units, float scale, double nsPerTimeUnit = 1.0,
            double eScale = 1.0, float legacyB = 0f, Vector3? legacyBDirection = null)
        {
            lightSpeed = (float)EventHeaderMath.SpeedOfLightMPerUnit(nsPerTimeUnit);
            DestroyAll();
            perEvent = new List<Item>[Math.Max(numEvents, 0)];
            for (int i = 0; i < perEvent.Length; i++)
                perEvent[i] = new List<Item>();
            this.units = units;
            this.scale = scale;
            this.eScale = eScale;
            this.legacyB = legacyB;
            this.legacyBDirection = legacyBDirection ?? Vector3.forward;
        }

        public void AddHeader(List<Particle> particles, Func<float[], Material> makeMaterial)
        {
            Build(particles, header, "header particle", makeMaterial);
        }

        public void AddEvent(int eventIndex, List<Particle> particles, Func<float[], Material> makeMaterial)
        {
            if (eventIndex < 0 || eventIndex >= perEvent.Length) return;
            Build(particles, perEvent[eventIndex], "event " + eventIndex + ", particle", makeMaterial);
        }

        private void Build(List<Particle> particles, List<Item> into, string label,
            Func<float[], Material> makeMaterial)
        {
            if (particles == null) return;
            var made = new List<Item>();
            for (int j = 0; j < particles.Count; j++)
            {
                Particle p = particles[j];
                if (p == null) continue;
                Item item = MakeItem(p, label + " " + j);
                if (item == null) continue;   // never inside its boundary
                item.look = LookFor(p, makeMaterial);
                made.Add(item);
            }
            into.AddRange(made);
            // In start order, so Place can stop at the first not yet started.
            into.Sort((a, b) => a.start.CompareTo(b.start));
        }

        private Item MakeItem(Particle p, string label)
        {
            bool hasTime = p.time != null && p.time.Length >= 2;
            bool hasAngle = p.angle_rad != null && p.angle_rad.Length >= 2;
            var item = new Item();

            if (p.path != null)
            {
                EventPath path = p.path;
                float u = units;
                item.start = path.Start;
                item.end = path.End;
                item.at = (double t, out Vector3 w) =>
                {
                    bool ok = path.TryEvaluate(t, out Vector3 f);
                    w = new Vector3(-f.x, f.y, f.z) * u;   // file -> Unity: x mirrored
                    return ok;
                };
            }
            else if (hasTime && hasAngle)
            {
                if (p.time[1] < p.time[0])
                    throw new FormatException(label + ": its time ends before it starts");
                Func<float, Vector3> motion = EventGeometry.HelixMotion(p.qOverP, p.angle_rad, p.vertex,
                    EventGeometry.FieldOf(p.B_field_T, legacyB),
                    EventGeometry.FieldDirectionOf(p.B_field_direction, legacyBDirection),
                    eScale, units, lightSpeed);
                double t0 = p.time[0];
                item.start = p.time[0];
                item.end = p.time[1];
                item.at = (double t, out Vector3 w) =>
                {
                    w = motion((float)(t - t0));
                    return IsFinite(w);
                };
            }
            else
                throw new FormatException(label + ": needs \"time\" and either a \"path\" or a helix (qOverP, angles, position)");

            EventGeometry.Boundary? boundary = EventGeometry.Boundary.From(p.boundary, units);
            if (boundary.HasValue && !ClipToBoundary(item, boundary.Value, lightSpeed))
                return null;
            return item;
        }

        // Ends the item when it first leaves the boundary (found by sampling,
        // then refined); false if it starts outside and so never shows.
        // A particle that stays (or lasts very long) is only searched over
        // 1000 times the time light takes to cross the boundary; one still
        // inside after that is taken to stay inside.
        private static bool ClipToBoundary(Item item, EventGeometry.Boundary boundary, float c)
        {
            bool Inside(double t) => !item.at(t, out Vector3 w) || boundary.Contains(w);
            if (!Inside(item.start)) return false;
            const int Samples = 512;
            double size = 2.0 * Math.Max(boundary.R, Math.Max(Math.Abs(boundary.Zn), Math.Abs(boundary.Zp)));
            double span = Math.Min(item.end - item.start, c > 0f ? 1000.0 * size / c : double.MaxValue);
            double prev = item.start;
            for (int i = 1; i <= Samples; i++)
            {
                double t = item.start + span * i / Samples;
                if (Inside(t)) { prev = t; continue; }
                double lo = prev, hi = t;
                for (int k = 0; k < 30; k++)
                {
                    double mid = 0.5 * (lo + hi);
                    if (Inside(mid)) lo = mid; else hi = mid;
                }
                item.end = lo;
                return true;
            }
            return true;
        }

        private static bool IsFinite(Vector3 v) =>
            !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) ||
              float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));

        private int LookFor(Particle p, Func<float[], Material> makeMaterial)
        {
            float[] color = p.color_rgba != null && p.color_rgba.Length >= 4 ? p.color_rgba : new float[] { 1f, 1f, 1f, 1f };
            string key = p.size.ToString("R") + "|" + color[0].ToString("R") + "," + color[1].ToString("R") + "," +
                         color[2].ToString("R") + "," + color[3].ToString("R");
            if (lookIndex.TryGetValue(key, out int index)) return index;
            looks.Add(new Look { size = p.size, color = color, makeMaterial = makeMaterial });
            lookIndex[key] = looks.Count - 1;
            return looks.Count - 1;
        }

        private Renderer Take(Look look)
        {
            if (look.used == look.pool.Count) Grow(look);
            return look.renderers[look.used++];
        }

        // One more (hidden) sphere in the look's pool.
        private void Grow(Look look)
        {
            GameObject sphere = look.pool.Count == 0
                ? EventGeometry.CreateParticleSphere(new Particle { size = look.size, color_rgba = look.color },
                    units * scale, look.makeMaterial)
                : UnityEngine.Object.Instantiate(look.pool[0]);   // shares the look's material
            sphere.name = "Event Particle";
            Renderer r = sphere.GetComponent<Renderer>();
            if (r != null) r.enabled = false;
            look.pool.Add(sphere);
            look.renderers.Add(r);
        }

        // AddEvent a slice at a time, for files with thousands of particles
        // (a molecule's atoms): at most budgetMs of work a frame, then the
        // spheres the event can show at once are made ahead, also a slice at
        // a time, so neither reading them nor first showing them stalls the
        // app. progress gets 0..1; failed gets the first problem (the event's
        // particles are then left out).
        public IEnumerator AddEventGradually(int eventIndex, List<Particle> particles,
            Func<float[], Material> makeMaterial, Action<float> progress, Action<Exception> failed,
            float budgetMs = 8f)
        {
            if (particles == null || eventIndex < 0 || eventIndex >= perEvent.Length) yield break;
            List<Item> into = perEvent[eventIndex];
            var made = new List<Item>(particles.Count);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int j = 0; j < particles.Count; j++)
            {
                Particle p = particles[j];
                if (p != null)
                {
                    Item item = null;
                    try
                    {
                        item = MakeItem(p, "event " + eventIndex + ", particle " + j);
                        if (item != null) item.look = LookFor(p, makeMaterial);
                    }
                    catch (Exception ex)
                    {
                        failed?.Invoke(ex);
                        yield break;
                    }
                    if (item != null) made.Add(item);
                }
                if (clock.Elapsed.TotalMilliseconds > budgetMs)
                {
                    progress?.Invoke(0.5f * (j + 1) / particles.Count);
                    yield return null;
                    if (into != perEvent[eventIndex]) yield break;   // reset meanwhile
                    clock.Restart();
                }
            }
            made.Sort((a, b) => a.start.CompareTo(b.start));
            into.AddRange(made);
            into.Sort((a, b) => a.start.CompareTo(b.start));

            // The spheres, made ahead: as many per look as this event has.
            var need = new int[looks.Count];
            foreach (Item item in into) need[item.look]++;
            int total = 0, done = 0;
            for (int k = 0; k < need.Length; k++) total += Math.Max(0, need[k] - looks[k].pool.Count);
            for (int k = 0; k < need.Length; k++)
            {
                Look look = looks[k];
                while (look.pool.Count < need[k])
                {
                    Grow(look);
                    done++;
                    if (clock.Elapsed.TotalMilliseconds > budgetMs)
                    {
                        progress?.Invoke(0.5f + 0.5f * done / Math.Max(1, total));
                        yield return null;
                        if (into != perEvent[eventIndex] || k >= looks.Count || looks[k] != look) yield break;
                        clock.Restart();
                    }
                }
            }
            progress?.Invoke(1f);
        }

#if VIRTUE_DEV
        private static readonly float FrozenTime =
            float.TryParse(Environment.GetEnvironmentVariable("VIRTUE_FREEZE_EVENT_T"),
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float frozen)
                ? frozen : float.NaN;
#endif

        // Shows the header's and event eventIndex's particles at event time t
        // (in the file's time unit after the collision; negative before it).
        public void Animate(int eventIndex, float t)
        {
#if VIRTUE_DEV
            // Development builds: VIRTUE_FREEZE_EVENT_T holds every particle
            // at that event time (frame-for-frame comparisons of builds).
            if (!float.IsNaN(FrozenTime)) t = FrozenTime;
#endif
            EventClock.Now = t;   // for VanishAt
            foreach (Look look in looks) look.used = 0;
            Place(header, t);
            if (eventIndex >= 0 && eventIndex < perEvent.Length)
                Place(perEvent[eventIndex], t);
            foreach (Look look in looks)
            {
                for (int k = look.used; k < look.shown; k++)
                    if (look.renderers[k] != null) look.renderers[k].enabled = false;
                look.shown = look.used;
            }
        }

        private void Place(List<Item> items, float t)
        {
            foreach (Item item in items)
            {
                if (item.start > t) break;
                if (t > item.end) continue;
                if (!item.at(t, out Vector3 world)) continue;

                Renderer r = Take(looks[item.look]);
                if (r == null) continue;
                // (world is data space; the sphere lives in render space, see WorldOrigin)
                r.transform.position = VirtueCore.Shared.WorldOrigin.ToRender(world * scale);
                if (!r.enabled) r.enabled = true;
            }
        }

        // (Called when the whole event is shown at once: VanishAt then hides
        // nothing until Animate runs again.)
        public void HideAll()
        {
            EventClock.Now = float.NegativeInfinity;
            foreach (Look look in looks)
            {
                foreach (Renderer r in look.renderers)
                    if (r != null && r.enabled) r.enabled = false;
                look.shown = 0;
            }
        }

        public void DestroyAll()
        {
            foreach (Look look in looks)
                foreach (GameObject g in look.pool)
                    if (g != null) UnityEngine.Object.Destroy(g);
            looks.Clear();
            lookIndex.Clear();
            header.Clear();
            foreach (var list in perEvent)
                list?.Clear();
        }
    }
}
