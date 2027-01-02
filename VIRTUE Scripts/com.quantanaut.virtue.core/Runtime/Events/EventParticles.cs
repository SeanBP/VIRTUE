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
    //
    // Glow particles ("glow": a number from 0 to 1, or true) are not spheres: a GlowBatch draws all of
    // a list's in one mesh.
    //
    // A sphere whose colour changes (formulas of t, Particle.colorAt) has a
    // look of its own kind, and its colour is set each frame it shows (see-
    // through throughout if its alpha changes).
    //
    // Lines whose ends follow paths ("lines" with a path for "start" or "end")
    // are moved and shown here too.
    public sealed class EventParticles
    {
        private delegate bool WorldAt(double t, out Vector3 world);

        private sealed class Item
        {
            public double start, end;   // shown for start <= t <= end
            public WorldAt at;          // Unity coordinates, metres, before display scale
            public int look;
            public float[] color;                  // with colorAt: the channels without a formula
            public Func<double, double>[] colorAt; // null = its look's colour
            public Func<double, double> grows;     // size as a multiple of its look's; null = the look's
            public int label;                      // its particle's EventLabels label
        }

        // One list's glow particles, in file order, and the batch drawing
        // them, made when they first show.
        private sealed class Glow
        {
            public readonly List<GlowBatch.Item> items = new List<GlowBatch.Item>();
            // One set of batches per label (EventLabels: a tour stop shows
            // or hides each apart); most lists have only label 0.
            private List<Set> sets;

            private sealed class Set
            {
                public int label;
                public GlowBatch batch;
                // (one more batch per draw order band its items use: a batch
                // sorts as one unit, in its band)
                public List<GlowBatch> banded;
            }

            public void Show(float t, float scale)
            {
                if (items.Count == 0) return;
#if VIRTUE_DEV
                long clock = System.Diagnostics.Stopwatch.GetTimestamp();
                if (sets == null) { Make(scale); Part("glow make", ref clock); }
#else
                if (sets == null) Make(scale);
#endif
                foreach (Set s in sets)
                {
                    if (!EventLabels.Shows(s.label)) { Hide(s); continue; }
                    s.batch?.Show(t);
                    if (s.banded != null) foreach (GlowBatch b in s.banded) b.Show(t);
                }
            }

            // The batches made and readied behind the loading bar
            // (GlowBatch.Prepare), rather than in the frame they first show.
            public IEnumerator Prepare(float scale, double t, double rate)
            {
                if (items.Count == 0) yield break;
                if (sets == null) Make(scale);
                yield return null;
                foreach (Set s in sets.ToArray())
                {
                    if (s.batch != null) yield return s.batch.Prepare(t, rate);
                    if (s.banded != null)
                        foreach (GlowBatch b in s.banded.ToArray()) yield return b.Prepare(t, rate);
                }
            }

            private void Make(float scale)
            {
                sets = new List<Set>();
                // (a batch holds the items a scene shows or hides together,
                // EventLabels.ShowGroup: within a batch glows sort by depth,
                // between batches they do not, so a glow with a name tag
                // stays in the batch of the glows round it)
                bool mixed = false;
                foreach (GlowBatch.Item item in items) if (EventLabels.ShowGroup(item.label) != 0) { mixed = true; break; }
                if (!mixed) { sets.Add(Make(items, 0, scale)); return; }
                var byLabel = new SortedDictionary<int, List<GlowBatch.Item>>();
                foreach (GlowBatch.Item item in items)
                {
                    int group = EventLabels.ShowGroup(item.label);
                    if (!byLabel.TryGetValue(group, out var list)) byLabel[group] = list = new List<GlowBatch.Item>();
                    list.Add(item);
                }
                foreach (var kv in byLabel) sets.Add(Make(kv.Value, kv.Key, scale));
            }

            private static Set Make(List<GlowBatch.Item> items, int label, float scale)
            {
                var s = new Set { label = label };
                var plain = new List<GlowBatch.Item>(items.Count);
                List<GlowBatch.Item> plainStretched = null, plainShaped = null;
                Dictionary<float, List<GlowBatch.Item>> bands = null, bandsStretched = null, bandsShaped = null;
                foreach (GlowBatch.Item item in items)
                {
                    // (stretched glows, GlowBatch.Item.axes, go in batches of
                    // their own: another vertex layout and shader variant;
                    // those whose shape changes, Item.shapeAt, in others again)
                    bool shaped = item.shapeAt != null, stretched = !shaped && item.axes != null;
                    if (!VirtueCore.Shared.EventMaterials.InBand(item.drawOrder))
                    {
                        if (shaped) (plainShaped ??= new List<GlowBatch.Item>()).Add(item);
                        else if (stretched) (plainStretched ??= new List<GlowBatch.Item>()).Add(item);
                        else plain.Add(item);
                        continue;
                    }
                    var into = shaped ? (bandsShaped ??= new Dictionary<float, List<GlowBatch.Item>>())
                             : stretched ? (bandsStretched ??= new Dictionary<float, List<GlowBatch.Item>>())
                             : (bands ??= new Dictionary<float, List<GlowBatch.Item>>());
                    if (!into.TryGetValue(item.drawOrder, out var list)) into[item.drawOrder] = list = new List<GlowBatch.Item>();
                    list.Add(item);
                }
                if (plain.Count > 0) s.batch = new GlowBatch(plain, scale);
                s.banded = new List<GlowBatch>();
                if (bands != null)
                    foreach (var kv in bands) s.banded.Add(new GlowBatch(kv.Value, scale, kv.Key));
                if (plainStretched != null) s.banded.Add(new GlowBatch(plainStretched, scale));
                if (bandsStretched != null)
                    foreach (var kv in bandsStretched) s.banded.Add(new GlowBatch(kv.Value, scale, kv.Key));
                if (plainShaped != null) s.banded.Add(new GlowBatch(plainShaped, scale));
                if (bandsShaped != null)
                    foreach (var kv in bandsShaped) s.banded.Add(new GlowBatch(kv.Value, scale, kv.Key));
                return s;
            }

            private static void Hide(Set s)
            {
                s.batch?.Hide();
                if (s.banded != null) foreach (GlowBatch b in s.banded) b.Hide();
            }

            public void Hide()
            {
                if (sets != null) foreach (Set s in sets) Hide(s);
            }

            public void Destroy()
            {
                if (sets != null)
                    foreach (Set s in sets)
                    {
                        s.batch?.Destroy();
                        if (s.banded != null) foreach (GlowBatch b in s.banded) b.Destroy();
                    }
                sets = null;
            }
        }

        private sealed class Look
        {
            public float size;    // metres across, before display scale
            public float[] color;
            public Func<float[], Material> makeMaterial;
            public readonly List<GameObject> pool = new List<GameObject>();
            public readonly List<Renderer> renderers = new List<Renderer>();
            public readonly List<bool> lineOn = new List<bool>();   // each sphere's outline, as last set
            public int used;      // spheres placed this frame
            public int shown;     // spheres left enabled last frame
            public bool grows;    // some of its spheres change size (see Item.grows)
            public Vector3 scale; // a sphere's own scale, while it doesn't
            public float drawOrder = float.NaN;   // its spheres' draw_order (VirtueCore.Shared.EventMaterials.Band)
        }

        // A line joining two moving ends.
        private sealed class MovingLine
        {
            public Lines line;
            public int index;
            public LineRenderer renderer;   // made when it first shows
            public ChangingColor color;     // its, if its colour changes
            public ChangingShape shape;     // its, if its thickness changes
            public NameTagLabel tag;        // made when it first shows, if it has a name
            public float peak = -1f;        // its alpha formula's highest value (NameTagLabel.PeakAlpha)
            public Vector3[] points;        // a bent curve's, as last placed
            public bool still;              // a bent curve none of whose points move
            public bool placed;             // (still, and placed)
            public float units = 1f;        // metres per its event's length unit (EventParticles.Units)
            public TagPoint point;          // (its tag's line end)
            public float[] offsetNow;       // (its name_position now)
        }

        // A particle given a "name": its tag follows it while it shows.
        private sealed class Tagged
        {
            public Item item;
            public string name;
            public float radius;                    // metres, before display scale
            public float units;                     // metres per its file length unit, before display scale
            public Particle particle;               // (its name_position)
            public Func<double, double>[] colorAt;
            public float peak;
            public NameTagLabel tag;                // made when it first shows
            public TagBall ball;
            public float[] offsetNow;
        }

        private readonly List<Tagged> headerTags = new List<Tagged>();
        private List<Tagged>[] perEventTags = new List<Tagged>[0];

        private readonly List<Item> header = new List<Item>();
        private List<Item>[] perEvent = new List<Item>[0];
        private Glow headerGlow = new Glow();
        private Glow[] perEventGlow = new Glow[0];
        private List<MovingLine>[] perEventLines = new List<MovingLine>[0];   // (the header's are in every event's)
        private Transform lineRoot;   // follows the floating origin
        private readonly List<Look> looks = new List<Look>();
        private readonly Dictionary<string, int> lookIndex = new Dictionary<string, int>();
        private float units = 1f;   // metres per file length unit
        private float scale = 1f;   // display scale
        private float lightSpeed = 0.299792458f;   // metres per file time unit
        private double eScale = 1.0;

        // The units a list's particles and lines are read in: the file's, or
        // an event's own (SetEventUnits). An event at another display scale
        // has its metres scaled by its scale over the file's, so everything
        // is shown at the file's `scale`.
        // (toFile: a time on the event's clock in the file's time unit, for
        // the header's particles, which keep the file's units in every event)
        private struct Units { public float units, light; public double eScale, toFile; }
        private Units[] eventUnits = new Units[0];
        private double fileNs = 1.0;
        private Units FileUnits => new Units { units = units, light = lightSpeed, eScale = eScale, toFile = 1.0 };
        private Units UnitsOf(int eventIndex) =>
            eventIndex >= 0 && eventIndex < eventUnits.Length && eventUnits[eventIndex].units > 0f ? eventUnits[eventIndex] : FileUnits;

        // Event eventIndex in units of its own (after Reset, before its
        // particles are added): metres per its length unit, its display
        // scale over the file's, ns per its time unit, its energy unit.
        public void SetEventUnits(int eventIndex, float metresPerUnit, float scaleRatio, double nsPerTimeUnit, double energyScale)
        {
            if (eventIndex < 0 || eventIndex >= eventUnits.Length) return;
            eventUnits[eventIndex] = new Units
            {
                units = metresPerUnit * scaleRatio,
                light = (float)(EventHeaderMath.SpeedOfLightMPerUnit(nsPerTimeUnit) * scaleRatio),
                eScale = energyScale,
                toFile = fileNs > 0 ? nsPerTimeUnit / fileNs : 1.0
            };
        }
        private float legacyB = 0f;
        private Vector3 legacyBDirection = Vector3.forward;

        public bool Any
        {
            get
            {
                if (header.Count > 0 || headerGlow.items.Count > 0) return true;
                foreach (Glow glow in perEventGlow)
                    if (glow.items.Count > 0) return true;
                foreach (var list in perEventLines)
                    if (list.Count > 0) return true;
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
            fileNs = nsPerTimeUnit;
            DestroyAll();
            perEvent = new List<Item>[Math.Max(numEvents, 0)];
            for (int i = 0; i < perEvent.Length; i++)
                perEvent[i] = new List<Item>();
            perEventGlow = new Glow[perEvent.Length];
            for (int i = 0; i < perEventGlow.Length; i++)
                perEventGlow[i] = new Glow();
            perEventLines = new List<MovingLine>[perEvent.Length];
            for (int i = 0; i < perEventLines.Length; i++)
                perEventLines[i] = new List<MovingLine>();
            perEventTags = new List<Tagged>[perEvent.Length];
            for (int i = 0; i < perEventTags.Length; i++)
                perEventTags[i] = new List<Tagged>();
            eventUnits = new Units[perEvent.Length];
            this.units = units;
            this.scale = scale;
            this.eScale = eScale;
            this.legacyB = legacyB;
            this.legacyBDirection = legacyBDirection ?? Vector3.forward;
        }

        public void AddHeader(List<Particle> particles, Func<float[], Material> makeMaterial)
        {
            Build(particles, header, headerGlow, headerTags, "header particle", makeMaterial, FileUnits);
        }

        // The display scale (Reset's): GlowBatch.Item places and sizes are
        // in metres before it.
        public float Scale => scale;

        // Glows made elsewhere (EventGeometry's stretched glowing spheroids
        // whose shape never changes), drawn in event eventIndex's batches.
        public void AddGlows(int eventIndex, List<GlowBatch.Item> items)
        {
            if (eventIndex < 0 || eventIndex >= perEventGlow.Length || items == null || items.Count == 0) return;
            perEventGlow[eventIndex].items.AddRange(items);
        }

        public void AddEvent(int eventIndex, List<Particle> particles, Func<float[], Material> makeMaterial)
        {
            if (eventIndex < 0 || eventIndex >= perEvent.Length) return;
            Build(particles, perEvent[eventIndex], perEventGlow[eventIndex], perEventTags[eventIndex],
                "event " + eventIndex + ", particle", makeMaterial, UnitsOf(eventIndex));
        }

        private static Tagged TagFor(Particle p, Item item, Units u)
        {
            if (string.IsNullOrEmpty(p.name)) return null;
            return new Tagged
            {
                item = item, name = p.name, radius = 0.5f * p.size * u.units, units = u.units, particle = p, colorAt = p.colorAt,
                peak = NameTagLabel.PeakAlpha(p.colorAt, p.color_rgba, item.start, item.end)
            };
        }

        private void ShowTags(List<Tagged> tags, double t)
        {
            foreach (Tagged g in tags)
            {
                Item item = g.item;
                if (t < item.start || t > item.end || !item.at(t, out Vector3 world) || !EventLabels.TagsShown(g.particle.label))
                {
                    g.tag?.Hide();
                    continue;
                }
                if (g.tag == null)
                {
                    // (while name tags are off, none is made: each is a
                    // text and a line, and an event can have thousands)
                    if (!MakeTags) continue;
                    g.tag = new NameTagLabel(g.name, g.particle);
                }
                // (a ball: its tag up and to the right of its bounds' corner,
                // or at its name_position, the line to its surface)
                Vector3 centre = VirtueCore.Shared.WorldOrigin.ToRender(world * scale);
                float r = g.radius * scale;
                g.ball ??= new TagBall();
                g.ball.centre = centre;
                g.ball.radius = r;
                g.tag.Show(new Bounds(centre, Vector3.one * (2f * r)), centre, Quaternion.identity, g.units * scale,
                    EventNameTag.OffsetAt(g.particle, t, ref g.offsetNow), g.ball, NameTagLabel.AlphaOf(g.colorAt, t, g.peak));
            }
        }

        private static void HideTags(List<Tagged> tags)
        {
            foreach (Tagged g in tags) g.tag?.Hide();
        }

        private static void DestroyTags(List<Tagged> tags)
        {
            foreach (Tagged g in tags) g.tag?.Destroy();
            tags.Clear();
        }

        // Everything of an event that moves: its particles and the lines
        // whose ends follow paths.
        public void AddEvent(int eventIndex, EventData evt, Func<float[], Material> makeMaterial)
        {
            AddLines(eventIndex, evt);
            AddEvent(eventIndex, evt?.particles, makeMaterial);
        }

        public IEnumerator AddEventGradually(int eventIndex, EventData evt, Func<float[], Material> makeMaterial,
            Action<float> progress, Action<Exception> failed, float budgetMs = 8f)
        {
            AddLines(eventIndex, evt);
            return AddEventGradually(eventIndex, evt?.particles, makeMaterial, progress, failed, budgetMs);
        }

        private void AddLines(int eventIndex, EventData evt)
        {
            if (evt?.lines == null || eventIndex < 0 || eventIndex >= perEventLines.Length) return;
            float u = UnitsOf(eventIndex).units;
            for (int j = 0; j < evt.lines.Count; j++)
                if (evt.lines[j]?.startPath != null)
                    perEventLines[eventIndex].Add(new MovingLine
                        { line = evt.lines[j], index = (evt.tracks?.Count ?? 0) + j, still = evt.lines[j].stillCurve, units = u });
        }

        private void ShowLines(List<MovingLine> lines, double t)
        {
            foreach (MovingLine m in lines)
            {
                if (!EventLabels.Shows(m.line.label) || !m.line.startPath.Covers(t) ||
                    !m.line.startPath.TryEvaluate(t, out Vector3 a) || !m.line.endPath.TryEvaluate(t, out Vector3 b))
                {
                    Hide(m);
                    continue;
                }
                if (m.renderer == null) MakeRenderer(m);
                Vector3 la = new Vector3(-a.x, a.y, a.z) * (m.units * scale);   // file -> Unity: x mirrored
                Vector3 lb = new Vector3(-b.x, b.y, b.z) * (m.units * scale);
                EventPath[] middle = m.line.middlePaths;
                if (middle == null)
                {
                    m.renderer.SetPosition(0, la);
                    m.renderer.SetPosition(1, lb);
                }
                else if (!PlaceCurve(m, middle, t, la, lb))
                {
                    Hide(m);
                    continue;
                }
                if (m.color != null) m.color.Apply((float)t);
                if (m.shape != null) m.shape.Apply((float)t);
                if (!m.renderer.enabled) m.renderer.enabled = true;
                if (!string.IsNullOrEmpty(m.line.name) && !EventLabels.TagsShown(m.line.label))
                    m.tag?.Hide();   // (a tour: only the objects its scene lists)
                else if (!string.IsNullOrEmpty(m.line.name) && (m.tag != null || MakeTags))
                {
                    if (m.peak < 0f)
                        m.peak = NameTagLabel.PeakAlpha(m.line.colorAt, m.line.color_rgba, m.line.startPath.Start, m.line.startPath.End);
                    m.tag ??= new NameTagLabel(m.line.name, m.line);
                    // (at its middle point along it, s = 0.5 by length)
                    Vector3 mid = m.renderer.transform.TransformPoint(
                        middle != null ? EventNameTag.MiddleAlong(m.points, m.points.Length) : 0.5f * (la + lb));
                    m.point ??= new TagPoint();
                    m.point.at = mid;
                    m.tag.Show(new Bounds(mid, Vector3.one * m.renderer.startWidth), mid, Quaternion.identity, m.units * scale,
                        EventNameTag.OffsetAt(m.line, t, ref m.offsetNow), m.point, NameTagLabel.AlphaOf(m.line.colorAt, t, m.peak));
                }
            }
        }

        // A bent curve's points at t, its ends la and lb (Unity's frame, under
        // the root) and its middle points between; false if a formula gives no
        // number there. A curve none of whose points move is placed once.
        private bool PlaceCurve(MovingLine m, EventPath[] middle, double t, Vector3 la, Vector3 lb)
        {
            if (m.placed) return true;
            int n = middle.Length + 2;
            if (m.points == null || m.points.Length != n) m.points = new Vector3[n];
            m.points[0] = la;
            m.points[n - 1] = lb;
            float k = m.units * scale;
            for (int i = 0; i < middle.Length; i++)
            {
                if (!middle[i].TryEvaluate(t, out Vector3 p)) return false;
                m.points[i + 1] = new Vector3(-p.x, p.y, p.z) * k;
            }
            if (m.renderer.positionCount != n) m.renderer.positionCount = n;
            m.renderer.SetPositions(m.points);
            m.placed = m.still;
            return true;
        }

        // A moving line's renderer, made hidden (the loading bar makes them
        // ahead; ShowLines makes any still missing).
        private void MakeRenderer(MovingLine m)
        {
            if (lineRoot == null) lineRoot = VirtueCore.Shared.WorldOrigin.CreateRoot("Event Moving Lines");
            GameObject go = EventGeometry.MakeLine(m.line, m.units, scale, m.index);
            go.transform.SetParent(lineRoot, false);
            m.renderer = go.GetComponent<LineRenderer>();
            m.renderer.useWorldSpace = false;   // data space, under the root
            m.renderer.enabled = false;
            m.color = go.GetComponent<ChangingColor>();
            m.shape = go.GetComponent<ChangingShape>();
        }

        private static bool MakeTags => NameTagLabel.Visible;

        private static void Hide(MovingLine m)
        {
            if (m.renderer != null && m.renderer.enabled) m.renderer.enabled = false;
            m.tag?.Hide();
        }

        private void Build(List<Particle> particles, List<Item> into, Glow glow, List<Tagged> tags, string label,
            Func<float[], Material> makeMaterial, Units u)
        {
            if (particles == null) return;
            var made = new List<Item>();
            var glowing = new List<GlowBatch.Item>();
            for (int j = 0; j < particles.Count; j++)
            {
                Particle p = particles[j];
                if (p == null) continue;
                Item item = MakeItem(p, label + " " + j, u);
                if (item == null) continue;   // never inside its boundary
                Tagged tagged = TagFor(p, item, u);
                if (tagged != null) tags.Add(tagged);
                if (p.Glows)
                {
                    glowing.Add(GlowItem(p, item, u));
                    continue;
                }
                item.look = LookFor(p, item, makeMaterial, u);
                made.Add(item);
            }
            into.AddRange(made);
            glow.items.AddRange(glowing);
            // In start order, so Place can stop at the first not yet started.
            into.Sort((a, b) => a.start.CompareTo(b.start));
        }

        private static GlowBatch.Item GlowItem(Particle p, Item item, Units u) => new GlowBatch.Item
        {
            start = item.start, end = item.end,
            at = new GlowBatch.PlaceAt(item.at),
            colorAt = p.colorAt,
            size = p.size * u.units,
            glow = p.glow,
            glowAt = FormulaValues.GlowAt(p, item.start, item.end),
            drawOrder = p.draw_order,
            grows = GrowthOf(p),
            label = p.label,
            color = p.color_rgba != null && p.color_rgba.Length >= 4 ? p.color_rgba : new float[] { 1f, 1f, 1f, 1f }
        };

        // A size that changes, as a multiple of its size at the start
        // (Particle.size); null when it doesn't.
        private static Func<double, double> GrowthOf(Particle p)
        {
            if (p.formulas == null || !p.formulas.TryGetValue("size", out Func<double, double>[] sizes) ||
                sizes.Length == 0 || sizes[0] == null || !(p.size > 0f)) return null;
            Func<double, double> f = sizes[0];
            double baseSize = p.size;
            return t =>
            {
                double g = f(t) / baseSize;
                // (never 0: the glow shader reads that as a still sprite)
                return g > 1e-6 ? Math.Min(g, 1e6) : 1e-6;
            };
        }

        private Item MakeItem(Particle p, string label, Units units)
        {
            bool hasTime = p.time != null && p.time.Length >= 2;
            bool hasAngle = p.angle_rad != null && p.angle_rad.Length >= 2;
            var item = new Item();
            float lightSpeed = units.light;
            double eScale = units.eScale;

            if (p.path != null)
            {
                EventPath path = p.path;
                float u = units.units;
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
                    eScale, units.units, lightSpeed);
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

            EventGeometry.Boundary? boundary = EventGeometry.Boundary.From(p.boundary, units.units);
            if (boundary.HasValue && !ClipToBoundary(item, boundary.Value, lightSpeed))
                return null;
            item.label = p.label;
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

        private int LookFor(Particle p, Item item, Func<float[], Material> makeMaterial, Units u)
        {
            float[] color = p.color_rgba != null && p.color_rgba.Length >= 4 ? p.color_rgba : new float[] { 1f, 1f, 1f, 1f };
            // (its size in metres: events in other units share a look only at the same size)
            float metres = p.size * u.units;
            string key = metres.ToString("R") + "|" + color[0].ToString("R") + "," + color[1].ToString("R") + "," +
                         color[2].ToString("R") + "," + color[3].ToString("R");
            if (p.colorAt != null)
            {
                item.color = color;
                item.colorAt = p.colorAt;
                // (one look for all of a size: the colour is set per sphere)
                bool fades = p.colorAt.Length > 3 && p.colorAt[3] != null;
                color = new float[] { 1f, 1f, 1f, fades ? 0.5f : 1f };
                key = metres.ToString("R") + "|changing" + (fades ? ", fading" : "");
            }
            item.grows = GrowthOf(p);
            bool banded = VirtueCore.Shared.EventMaterials.InBand(p.draw_order);
            if (banded) key += "|band " + p.draw_order.ToString("R");
            if (!lookIndex.TryGetValue(key, out int index))
            {
                looks.Add(new Look { size = metres, color = color, makeMaterial = makeMaterial,
                    drawOrder = banded ? p.draw_order : float.NaN });
                index = lookIndex[key] = looks.Count - 1;
            }
            if (item.grows != null) looks[index].grows = true;
            return index;
        }

        // Every solid particle's outline (spheres made later too).
        private bool outlined;

        // A tour stop's objects.outline names particles (EventLabels): each
        // frame, a sphere is outlined as the particle that takes it is.
        private bool byLabel;

        // A tour stop has started or ended (EventLabels.SetStop).
        public void StopChanged()
        {
            byLabel = EventLabels.AnyOutline;
            if (byLabel) return;
            foreach (Look look in looks)
                for (int k = 0; k < look.pool.Count; k++)
                    if (look.lineOn[k] != outlined) { EventOutline.Set(look.pool[k], outlined); look.lineOn[k] = outlined; }
        }
        public void SetOutlines(bool on)
        {
            outlined = on;
            foreach (Look look in looks)
                for (int k = 0; k < look.pool.Count; k++) { EventOutline.Set(look.pool[k], on); look.lineOn[k] = on; }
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
                    scale, look.makeMaterial)
                : UnityEngine.Object.Instantiate(look.pool[0]);   // shares the look's material
            sphere.name = "Event Particle";
            if (look.pool.Count > 0 && sphere.TryGetComponent(out EventOutline copied))
            {
                // (a copy of an outlined sphere: its own outline, not the copied lines)
                UnityEngine.Object.DestroyImmediate(copied);
                for (int i = sphere.transform.childCount - 1; i >= 0; i--)
                    if (sphere.transform.GetChild(i).name == "Line") UnityEngine.Object.DestroyImmediate(sphere.transform.GetChild(i).gameObject);
            }
            EventOutline.Register(sphere, EventOutline.Sphere, true);
            if (outlined) EventOutline.Set(sphere, true);
            Renderer r = sphere.GetComponent<Renderer>();
            if (r != null) r.enabled = false;
            if (look.pool.Count == 0) look.scale = sphere.transform.localScale;
            if (r != null && VirtueCore.Shared.EventMaterials.InBand(look.drawOrder))
                VirtueCore.Shared.EventMaterials.Band(look.pool.Count == 0 ? r.sharedMaterial : null, r, look.drawOrder,
                    VirtueCore.Shared.EventMaterials.IsOpaque(new Color(1f, 1f, 1f, look.color[3])));
            look.pool.Add(sphere);
            look.renderers.Add(r);
            look.lineOn.Add(outlined);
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
            Units u = UnitsOf(eventIndex);
            var made = new List<Item>(particles.Count);
            Glow glow = perEventGlow[eventIndex];
            var glowing = new List<GlowBatch.Item>();
            var tagged = new List<Tagged>();
            var clock = System.Diagnostics.Stopwatch.StartNew();
#if VIRTUE_DEV
            var whole = System.Diagnostics.Stopwatch.StartNew();
#endif
            for (int j = 0; j < particles.Count; j++)
            {
                Particle p = particles[j];
                if (p != null)
                {
                    Item item = null;
                    try
                    {
                        item = MakeItem(p, "event " + eventIndex + ", particle " + j, u);
                        Tagged g = item != null ? TagFor(p, item, u) : null;
                        if (g != null) tagged.Add(g);
                        if (item != null && p.Glows) glowing.Add(GlowItem(p, item, u));
                        else if (item != null) item.look = LookFor(p, item, makeMaterial, u);
                    }
                    catch (Exception ex)
                    {
                        failed?.Invoke(ex);
                        yield break;
                    }
                    if (item != null && !p.Glows) made.Add(item);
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
            glow.items.AddRange(glowing);
            perEventTags[eventIndex].AddRange(tagged);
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

            // Its moving lines, and (while name tags are on) its tags, also
            // made ahead: made when they first show, a busy moment makes
            // hundreds in one frame.
            {
                List<MovingLine> lines = perEventLines[eventIndex];
                for (int j = 0; j < lines.Count; j++)
                {
                    if (lines[j].renderer == null) MakeRenderer(lines[j]);
                    if (MakeTags && lines[j].tag == null && !string.IsNullOrEmpty(lines[j].line.name))
                        lines[j].tag = new NameTagLabel(lines[j].line.name, lines[j].line);
                    if (clock.Elapsed.TotalMilliseconds > budgetMs)
                    {
                        yield return null;
                        if (into != perEvent[eventIndex] || lines != perEventLines[eventIndex]) yield break;
                        clock.Restart();
                    }
                }
                if (MakeTags)
                    for (int j = 0; j < tagged.Count; j++)
                    {
                        tagged[j].tag ??= new NameTagLabel(tagged[j].name, tagged[j].particle);
                        if (clock.Elapsed.TotalMilliseconds > budgetMs)
                        {
                            yield return null;
                            if (into != perEvent[eventIndex]) yield break;
                            clock.Restart();
                        }
                    }
            }
            progress?.Invoke(1f);
#if VIRTUE_DEV
            Debug.Log("[LoadLog] particles: " + particles.Count + " (" + glowing.Count + " glows) made in " +
                whole.Elapsed.TotalSeconds.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + " s (frames included); managed memory " +
                (GC.GetTotalMemory(false) / 1e6).ToString("F0", System.Globalization.CultureInfo.InvariantCulture) + " MB");
#endif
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
#if VIRTUE_DEV
            long clock = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
            foreach (Look look in looks) look.used = 0;
            // (the header's particles on the file's clock: the same in every event)
            double toFile = UnitsOf(eventIndex).toFile;
            float ht = toFile == 1.0 ? t : (float)(t * toFile);
            Place(header, ht);
            if (eventIndex >= 0 && eventIndex < perEvent.Length)
                Place(perEvent[eventIndex], t);
            foreach (Look look in looks)
            {
                for (int k = look.used; k < look.shown; k++)
                    if (look.renderers[k] != null) look.renderers[k].enabled = false;
                look.shown = look.used;
            }
#if VIRTUE_DEV
            Part("spheres", ref clock);
#endif

            ShowGlow(headerGlow, ht);
            for (int i = 0; i < perEventGlow.Length; i++)
                if (i == eventIndex) ShowGlow(perEventGlow[i], t);
                else perEventGlow[i].Hide();
#if VIRTUE_DEV
            Part("glow", ref clock);
#endif
            for (int i = 0; i < perEventLines.Length; i++)
                if (i == eventIndex) ShowLines(perEventLines[i], t);
                else foreach (MovingLine m in perEventLines[i]) Hide(m);
#if VIRTUE_DEV
            Part("lines", ref clock);
#endif
            ShowTags(headerTags, ht);
            for (int i = 0; i < perEventTags.Length; i++)
                if (i == eventIndex) ShowTags(perEventTags[i], t);
                else HideTags(perEventTags[i]);
#if VIRTUE_DEV
            Part("tags", ref clock);
#endif
        }

#if VIRTUE_DEV
        // Adds the time since `clock` to the frame's part `name` (PerfLog), and restarts it.
        internal static void Part(string name, ref long clock)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            VirtueCore.Shared.PerfLog.Add(name, (now - clock) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            clock = now;
        }
#endif

        private void ShowGlow(Glow glow, float t) => glow.Show(t, scale);

        // Behind the loading bar: event eventIndex's glow (and the header's,
        // with the first event) made and readied, as it will start, at event
        // time t playing `rate` event time per second (0: not known). See
        // GlowBatch.Prepare.
        public IEnumerator PrepareGlow(int eventIndex, double t, double rate, bool withHeader)
        {
            if (withHeader) yield return headerGlow.Prepare(scale, t, rate);
            if (eventIndex >= 0 && eventIndex < perEventGlow.Length)
                yield return perEventGlow[eventIndex].Prepare(scale, t, rate);
        }

        private void Place(List<Item> items, float t)
        {
            foreach (Item item in items)
            {
                if (item.start > t) break;
                if (t > item.end) continue;
                if (!EventLabels.Shows(item.label)) continue;   // (a tour stop's objects.show)
                if (!item.at(t, out Vector3 world)) continue;

                Look look = looks[item.look];
                Renderer r = Take(look);
                if (r == null) continue;
                if (byLabel)
                {
                    // (a tour stop's objects.outline: the sphere it takes this frame outlined or not)
                    int k = look.used - 1;
                    bool want = outlined || EventLabels.Outlines(item.label);
                    if (look.lineOn[k] != want) { EventOutline.Set(look.pool[k], want); look.lineOn[k] = want; }
                }
                // (world is data space; the sphere lives in render space, see WorldOrigin)
                r.transform.position = VirtueCore.Shared.WorldOrigin.ToRender(world * scale);
                // (a look's spheres are shared: one that grew is set back for the next)
                if (look.grows)
                    r.transform.localScale = item.grows == null ? look.scale : look.scale * (float)item.grows(t);
                if (item.colorAt != null) SetColor(r, item, t);
                if (!r.enabled) r.enabled = true;
            }
        }

        private static MaterialPropertyBlock block;

        private static void SetColor(Renderer r, Item item, double t)
        {
            float Channel(int k)
            {
                Func<double, double> f = k < item.colorAt.Length ? item.colorAt[k] : null;
                if (f == null) return item.color[k];
                double v = f(t);
                return !(v > 0.0) ? 0f : v >= 1.0 ? 1f : (float)v;
            }
            block ??= new MaterialPropertyBlock();
            block.SetColor("_Color", new Color(Channel(0), Channel(1), Channel(2), Channel(3)));
            r.SetPropertyBlock(block);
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
            headerGlow.Hide();
            foreach (Glow glow in perEventGlow) glow.Hide();
            foreach (var list in perEventLines)
                foreach (MovingLine m in list) Hide(m);
            HideTags(headerTags);
            foreach (var list in perEventTags) HideTags(list);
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
            headerGlow.Destroy();
            headerGlow = new Glow();
            foreach (Glow glow in perEventGlow) glow.Destroy();
            perEventGlow = new Glow[0];
            foreach (var list in perEventLines)
                foreach (MovingLine m in list)
                {
                    if (m.renderer != null) UnityEngine.Object.Destroy(m.renderer.gameObject);
                    m.tag?.Destroy();
                }
            perEventLines = new List<MovingLine>[0];
            DestroyTags(headerTags);
            foreach (var list in perEventTags) DestroyTags(list);
            perEventTags = new List<Tagged>[0];
        }
    }
}
