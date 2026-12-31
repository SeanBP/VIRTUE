using System.Collections.Generic;

namespace VirtueCore.Events
{
    // When an event's objects last change -- one appears, one goes, or one
    // moves or changes along a path, keyframes or formulas of t -- so that
    // with Loop: Off its clock can stop there (EventLoaderBase.LoopClock)
    // instead of running on past everything.
    public static class EventSpan
    {
        // (a time this large stands for "no end": SceneFormat writes 1e30)
        private const double NoEnd = 1e19;

        // The event's time (in its own time unit, as the clock's t) at which
        // its last change happens; just before it when that change is an
        // object going, so the frame held still shows it. +infinity: something
        // changes without end (a formula of t with no end time). -infinity:
        // nothing changes.
        public static double LastChange(EventData e, List<Particle> headerParticles)
        {
            var s = new Scan();
            if (e != null)
            {
                Each(e.hits, ref s);
                Each(e.clusters, ref s);
                Each(e.jets, ref s);
                Each(e.blocks, ref s);
                Each(e.hexahedrons, ref s);
                if (e.particles != null) foreach (Particle p in e.particles) Particle(p, ref s);
                if (e.tracks != null) foreach (Tracks k in e.tracks) Track(k, ref s);
                if (e.lines != null) foreach (Lines l in e.lines) Line(l, ref s);
            }
            if (headerParticles != null) foreach (Particle p in headerParticles) Particle(p, ref s);
            if (!s.started) return double.NegativeInfinity;
            if (double.IsInfinity(s.last)) return s.last;
            if (!s.lastGoes) return s.last;
            // (a hair before it: the clock is a float)
            return s.last - 1e-4 * System.Math.Max(System.Math.Abs(s.last), 1e-3);
        }

        private struct Scan
        {
            public double last;
            public bool lastGoes;
            public bool started;

            // A change at t; goes: an object leaves then.
            public void At(double t, bool goes)
            {
                if (double.IsNaN(t)) return;
                if (!started) { last = double.NegativeInfinity; started = true; }
                if (double.IsPositiveInfinity(last)) return;
                if (t >= NoEnd) { last = double.PositiveInfinity; lastGoes = false; return; }
                // (at the same time, a change that stays wins: hold that frame)
                if (t > last || (t == last && !goes)) { last = t; lastGoes = goes; }
            }
        }

        private static bool Changes(EventObject o) =>
            o.colorAt != null || (o.formulas != null && o.formulas.Count > 0);

        // An object shown from its time until its end (NaN: it stays), changing
        // all the while if it has formulas of t.
        private static void Timed(EventObject o, float start, float end, ref Scan s)
        {
            s.At(start, false);
            if (Changes(o)) s.At(float.IsNaN(end) ? double.PositiveInfinity : end, !float.IsNaN(end));
            else if (!float.IsNaN(end)) s.At(end, true);
        }

        private static void Each<T>(List<T> list, ref Scan s) where T : EventObject
        {
            if (list == null) return;
            foreach (T o in list)
            {
                if (o == null) continue;
                switch (o)
                {
                    case Hits h: Timed(h, h.time_ns, h.time_end, ref s); break;
                    case Clusters c: Timed(c, c.time_ns, c.time_end, ref s); break;
                    case Jets j: Timed(j, j.time_ns, j.time_end, ref s); break;
                    case Blocks b: Timed(b, b.time_ns, b.time_end, ref s); break;
                    case Hexahedrons x: Timed(x, x.time_ns, x.time_end, ref s); break;
                }
            }
        }

        // A particle moves over its time and is gone at its end; an older
        // header beam (no time) moves on without end.
        private static void Particle(Particle p, ref Scan s)
        {
            if (p == null) return;
            if (p.path != null) { s.At(p.path.Start, false); s.At(p.path.End, true); }
            else if (p.time != null && p.time.Length == 2) { s.At(p.time[0], false); s.At(p.time[1], true); }
            else s.At(double.PositiveInfinity, false);
        }

        // A track grows over its time, then stays.
        private static void Track(Tracks k, ref Scan s)
        {
            if (k == null) return;
            if (k.path != null) { s.At(k.path.Start, false); s.At(k.path.End, false); }
            else if (k.duration_ns != null && k.duration_ns.Length == 2)
            {
                // ([start, length], as EventGeometry draws it)
                s.At(k.duration_ns[0], false);
                s.At(k.duration_ns[0] + k.duration_ns[1], false);
            }
            if (Changes(k)) s.At(double.PositiveInfinity, false);
        }

        // A line with moving ends moves over its paths' times; a still one
        // shows from its time until its end.
        private static void Line(Lines l, ref Scan s)
        {
            if (l == null) return;
            bool moving = false;
            foreach (EventPath p in new[] { l.startPath, l.endPath })
                if (p != null) { s.At(p.Start, false); s.At(p.End, true); moving = true; }
            if (l.middlePaths != null)
                foreach (EventPath p in l.middlePaths)
                    if (p != null) { s.At(p.Start, false); s.At(p.End, true); moving = true; }
            if (!moving) Timed(l, l.time_ns, l.time_end, ref s);
            else if (Changes(l)) s.At(double.PositiveInfinity, false);
        }
    }
}
