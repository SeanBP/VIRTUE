using System;
using System.Collections.Generic;
using UnityEngine;

namespace VirtueCore.Events
{
    // Name tags on event objects: any event object given a "name" (the same
    // field model components use) gets its name written beside it, with a
    // line to it, as model components' names are drawn. The tag
    // follows the object, shows only while the object shows, and fades with
    // it when its colour's alpha is a formula of t.
    //
    // Every tag, model or event, keeps the same size on screen however near
    // or far its object is, and always faces the camera; all are drawn
    // together (NameTagBatch). Outside tours all name tags are shown or
    // hidden together (NameTagLabel.Shown); in a tour each scene shows those
    // of the objects its objects.name_tags lists (NameTagLabel.InTour).

    // One event tag: a slot in the event tags' batch (NameTagBatch), placed
    // each frame its object shows. Made only when first shown.
    public sealed class NameTagLabel
    {
        private readonly string name;
        private readonly float size;      // (its letters' height in screen heights; <= 0: the standard)
        private readonly float[] color;   // (its letters' color; null: white)
        private readonly bool plain;      // (no bubble round its letters)
        private readonly VirtueCore.Shared.TextFormula formula;   // (its text, when it changes with time)
        private NameTagBatch batch;
        private int slot = -1;

        // The event's time now, as the HUD's clock reads it (a label's
        // formulas of t).
        private static readonly int EventNowId = Shader.PropertyToID("_VirtueEventNow");
        public static double LabelTime => Shader.GetGlobalFloat(EventNowId);

        // A label's text now: `formula`'s at the event's time, else `text`.
        public static string TextNow(VirtueCore.Shared.TextFormula formula, string text) =>
            formula != null ? formula.At(LabelTime) : text;

        // The one switch for all name tags, the model's and the events'
        // (the menus' Show Text button),
        // remembered between launches. Off by default, as a large model has
        // thousands of tags; the model's own switch from before carries over.
        private const string ShownKey = "nameTags", OldModelKey = "model.nameTags";
        private static bool? shown;
        public static bool Shown
        {
            get
            {
                shown ??= VirtueCore.Shared.SavedSettings.GetBool(ShownKey,
                    VirtueCore.Shared.SavedSettings.GetBool(OldModelKey, false));
                return shown.Value;
            }
            set { shown = value; VirtueCore.Shared.SavedSettings.SetBool(ShownKey, value); }
        }

        // From a tour's loading until it ends, Shown (the button) counts for
        // nothing: a tour scene shows the name tags of the objects it lists in
        // objects.name_tags (and shows), none other, and the tour's model and
        // events are built with tags for only the objects some scene lists.
        // Set by the core tour loaders (LoadTourFile / RestoreTourReturnState);
        // the model and events are rebuilt after a tour, so the user's tags
        // come back with them. Ending a tour forgets its lists.
        private static bool inTour;
        public static bool InTour
        {
            get => inTour;
            set
            {
                inTour = value;
                if (!value) { TourTags = TourEventTags = false; TourStaticTags = null; WorldTour = false; }
            }
        }

        // A world playing as a tour (VirtueCore.Tours.WorldTour): labels
        // follow the button as in any world, each scene's overrides hiding
        // some (EventLabels.TagsShown, ModelNameTag.TourOn).
        public static bool WorldTour { get; set; }

        // The world's scene showing forces some labels on (its overrides'
        // "show": true), whatever the button says (EventLabels.SetStop).
        public static bool ForcedAny { get; set; }

        // The playing tour's lists (ComponentMakerBase.LoadTourFile): whether
        // any scene lists objects for tags; whether any lists an event's; and
        // which static objects get a tag built (null: none).
        public static bool TourTags { get; set; }
        public static bool TourEventTags { get; set; }
        public static Func<VirtueCore.Models.Components, bool> TourStaticTags { get; set; }

        // Whether name tags may show (and so are worth making) right now:
        // outside tours, the button's; in a tour, whether it lists any (each
        // object's own: ModelNameTag.TourOn, EventLabels.TagsShown).
        public static bool Visible => InTour && !WorldTour ? TourTags : Shown || WorldTour && ForcedAny;

        // o: the object labelled, for its label's style (name_size, name_color).
        public NameTagLabel(string name, EventObject o = null)
        {
            this.name = name ?? "";
            size = o != null ? o.name_size : -1f;
            color = o?.name_color;
            plain = o != null && o.name_plain;
            formula = VirtueCore.Shared.TextFormula.FromFlat(o?.name_parts);
        }

        // Shows the tag by its object (render space): `bounds` the object's;
        // `origin` and `turn` its position and rotation; `unity` Unity units
        // per file length unit; `offset` its name_position now (file units,
        // null or short: the standard place, up and to the right of the
        // bounds' corner); `shape` finds the object's point nearest the tag,
        // where the line ends. alpha 0..1.
        public void Show(Bounds bounds, Vector3 origin, Quaternion turn, float unity, float[] offset, ITagShape shape, float alpha)
        {
            if (!Visible)
            {
                Hide();
                return;
            }
            if (batch == null)
            {
                batch = NameTagBatch.Get(true);
                slot = batch.Add(TextNow(formula, name), size, color, !plain);
            }
            else if (formula != null) batch.SetText(slot, TextNow(formula, name));
            bool hasOffset = offset != null && offset.Length >= 3;
            // (the bubble's bottom at the name_position, from the object's
            // position, turned and scaled with it -- file x mirrored -- else
            // up and to the right of its bounds' corner by the bubble's size)
            Vector3 at = hasOffset ? origin + turn * (new Vector3(-offset[0], offset[1], offset[2]) * unity) : bounds.max;
            Vector3 end = shape != null ? shape.Nearest(at) : bounds.ClosestPoint(at);
            batch.Set(slot, at, end, !hasOffset, Mathf.Clamp01(alpha));
        }

        public void Hide()
        {
            if (batch != null) batch.Hide(slot);
        }

        public void Destroy()
        {
            if (batch != null) batch.Remove(slot);
            batch = null;
            slot = -1;
        }

        // How far a colour's alpha formula climbs over [start, end]: a tag's
        // alpha is the object's alpha over this, so the tag is fully clear
        // while the object is at its brightest and fades as it fades.
        public static float PeakAlpha(Func<double, double>[] colorAt, float[] rgba, double start, double end)
        {
            Func<double, double> f = colorAt != null && colorAt.Length > 3 ? colorAt[3] : null;
            if (f == null) return 1f;
            if (double.IsInfinity(start) || double.IsNaN(start)) start = 0;
            if (double.IsInfinity(end) || double.IsNaN(end) || end < start) end = start;
            double peak = 0;
            const int Samples = 128;
            for (int i = 0; i <= Samples; i++)
            {
                double v = f(start + (end - start) * i / Samples);
                if (v > peak) peak = v;
            }
            return peak > 1e-4 ? (float)Math.Min(peak, 1.0) : 1f;
        }

        public static float AlphaOf(Func<double, double>[] colorAt, double t, float peak)
        {
            Func<double, double> f = colorAt != null && colorAt.Length > 3 ? colorAt[3] : null;
            if (f == null) return 1f;
            double v = f(t);
            return !(v > 0.0) ? 0f : Mathf.Clamp01((float)(v / peak));
        }
    }

    // An object's point nearest a tag (where the tag's line ends).
    public interface ITagShape
    {
        Vector3 Nearest(Vector3 p);
    }

    // A point (a curve's middle, a trail's head): the line ends on it.
    public sealed class TagPoint : ITagShape
    {
        public Vector3 at;
        public Vector3 Nearest(Vector3 p) => at;
    }

    // A ball (a particle, a round glow): the line ends on its surface.
    public sealed class TagBall : ITagShape
    {
        public Vector3 centre;
        public float radius;
        public Vector3 Nearest(Vector3 p)
        {
            Vector3 d = p - centre;
            float m = d.magnitude;
            return m > 1e-6f ? centre + d * (radius / m) : centre;
        }
    }

    // A solid's mesh: its surface point nearest the tag, worked out again
    // only when the tag moves in the object's own space (an object moving
    // or turning with its tag keeps its point). A sphere-like mesh (a glow's
    // quad, the sphere primitive) is the ball of radius 0.5 its transform
    // stretches; a very large mesh uses its bounds.
    public sealed class TagMesh : ITagShape
    {
        private readonly Transform t;
        private readonly Renderer r;
        private Vector3[] v;
        private int[] tri;
        private readonly bool ball;
        private Vector3 lastLocal = new Vector3(float.NaN, 0f, 0f), lastNearest;
        private Vector3[] w;
        private const int MaxVertices = 4096;

        public TagMesh(Transform t, Renderer r)
        {
            this.t = t;
            this.r = r;
            MeshFilter f = t.GetComponent<MeshFilter>();
            Mesh mesh = f != null ? f.sharedMesh : null;
            if (mesh == null || mesh.vertexCount > MaxVertices) return;
            // (a glow's quad only: an image's quad or a triangle is a surface)
            Material m = r != null ? r.sharedMaterial : null;
            bool glowQuad = mesh.vertexCount <= 4 && m != null && m.shader != null && m.shader.name.IndexOf("Glow", StringComparison.Ordinal) >= 0;
            ball = glowQuad || mesh.name.IndexOf("Sphere", StringComparison.OrdinalIgnoreCase) >= 0;
            if (ball) return;
            this.mesh = mesh;
            Reread();
        }

        // (a mesh whose corners or profile change with t: read again when
        // its bounds change)
        private readonly Mesh mesh;
        private Bounds lastBounds;
        private readonly List<Vector3> readV = new List<Vector3>();

        private void Reread()
        {
            lastBounds = mesh.bounds;
            mesh.GetVertices(readV);
            if (v == null || v.Length != readV.Count)
            {
                v = new Vector3[readV.Count];
                w = new Vector3[readV.Count];
                tri = mesh.triangles;
            }
            readV.CopyTo(v);
            lastLocal = new Vector3(float.NaN, 0f, 0f);
        }

        public Vector3 Nearest(Vector3 p)
        {
            if (t == null) return p;
            Vector3 local = t.InverseTransformPoint(p);
            if (ball)
            {
                float m = local.magnitude;
                return t.TransformPoint(m > 1e-6f ? local * (0.5f / m) : local);
            }
            if (v == null || v.Length == 0) return r != null ? r.bounds.ClosestPoint(p) : t.position;
            if (mesh != null && mesh.bounds != lastBounds) Reread();
            if ((local - lastLocal).sqrMagnitude > 1e-10f)
            {
                for (int i = 0; i < v.Length; i++) w[i] = t.TransformPoint(v[i]);
                Vector3 best = w[0];
                float bestD = (p - best).sqrMagnitude;
                for (int i = 0; i + 2 < tri.Length; i += 3)
                {
                    Vector3 q = VirtueCore.Models.ModelGeometry.NearestOnTriangle(p, w[tri[i]], w[tri[i + 1]], w[tri[i + 2]]);
                    float d = (p - q).sqrMagnitude;
                    if (d < bestD) { bestD = d; best = q; }
                }
                lastLocal = local;
                lastNearest = t.InverseTransformPoint(best);
            }
            return t.TransformPoint(lastNearest);
        }
    }

    // On a hit, block, hexahedron, cluster, jet, line or a track's first
    // segment given a "name": shows its tag while its renderer shows (as
    // EventPlayback reveals and hides it), each frame where the object is
    // now. A track's tag is at its head (its newest shown segment's end), a
    // line's or curve's at its middle point along it (s = 0.5), anything
    // else's up and to the right of the corner of its bounds -- or at the
    // object's name_position (NameTagLabel.Show).
    public sealed class EventNameTag : MonoBehaviour
    {
        private string label;
        private NameTagLabel tag;
        private Renderer target;
        private LineRenderer line;
        private Renderer[] segments;   // a track's, in drawing order
        private int newest = -1;
        private ColorFormula colorAt;
        private float start, end, peak = 1f;
        private EventObject obj;
        private float unity = 1f;      // Unity units per file length unit
        private bool turns;            // (follows its transform's rotation: not a hit, whose glow faces the camera)
        private ITagShape shape;
        private TagPoint point;
        private float[] offsetNow;

        // unity: Unity units per the object's file length unit.
        public static void Add(GameObject go, EventObject o, float[] rgba, float start, float end, float unity)
        {
            if (go == null || o == null || string.IsNullOrEmpty(o.name)) return;
            var t = go.AddComponent<EventNameTag>();
            t.label = o.name;
            t.obj = o;
            t.unity = unity;
            t.turns = !(o is Hits);
            t.Timing(o, rgba, start, end);
        }

        // segments: the track's own segments (its first carries the tag).
        public static void AddTrack(List<GameObject> segments, int first, Tracks track, float start, float end, float unity)
        {
            if (track == null || string.IsNullOrEmpty(track.name) || segments == null || first >= segments.Count) return;
            var t = segments[first].AddComponent<EventNameTag>();
            t.label = track.name;
            t.obj = track;
            t.unity = unity;
            t.segments = new Renderer[segments.Count - first];
            for (int k = first; k < segments.Count; k++)
                t.segments[k - first] = segments[k] != null ? segments[k].GetComponent<Renderer>() : null;
            t.Timing(track, track.color_rgba, start, end);
        }

        private void Timing(EventObject o, float[] rgba, float start, float end)
        {
            this.start = start;
            this.end = float.IsNaN(end) ? float.PositiveInfinity : end;
            if (o.colorAt != null)
            {
                colorAt = ColorFormula.For(o, rgba);
                peak = NameTagLabel.PeakAlpha(o.colorAt, rgba, start, float.IsInfinity(this.end) ? start : this.end);
            }
        }

        private void LateUpdate()
        {
            // (none made while tags are off: each is a text, a bubble and a line)
            if (tag == null && !NameTagLabel.Visible) return;
            // (a tour: only the objects its scene lists)
            if (!EventLabels.TagsShown(obj != null ? obj.label : 0))
            {
                Hide();
                return;
            }
            if (target == null && segments == null)
            {
                target = GetComponent<Renderer>();
                line = target as LineRenderer;
            }

            Bounds b;
            Vector3 origin;
            Quaternion turn = Quaternion.identity;
            ITagShape at;
            if (segments != null)
            {
                // The newest segment showing (they show in order and hide all
                // at once, so look from the last one found).
                if (newest >= segments.Length || newest >= 0 && (segments[newest] == null || !segments[newest].enabled)) newest = -1;
                int k = newest < 0 ? 0 : newest;
                while (k < segments.Length && segments[k] != null && segments[k].enabled) k++;
                newest = k - 1;
                if (newest < 0) { Hide(); return; }
                var lr = segments[newest] as LineRenderer;
                if (lr == null) { Hide(); return; }
                origin = Point(lr, lr.positionCount - 1);
                b = new Bounds(origin, Vector3.one * lr.startWidth);
                at = PointAt(origin);
            }
            else if (target != null && target.enabled && gameObject.activeInHierarchy)
            {
                if (line != null)
                {
                    origin = MiddleAlong(line);
                    b = new Bounds(origin, Vector3.one * line.startWidth);
                    at = PointAt(origin);
                }
                else
                {
                    b = target.bounds;
                    origin = transform.position;
                    if (turns) turn = transform.rotation;
                    at = shape ??= new TagMesh(transform, target);
                }
            }
            else
            {
                Hide();
                return;
            }

            float t = Mathf.Clamp(EventClock.Now, start, end);
            float alpha = colorAt != null ? Mathf.Clamp01(colorAt.At(t).a / peak) : 1f;
            tag ??= new NameTagLabel(label, obj);
            tag.Show(b, origin, turn, unity, OffsetAt(obj, t, ref offsetNow), at, alpha);
        }

        private TagPoint PointAt(Vector3 p)
        {
            point ??= new TagPoint();
            point.at = p;
            return point;
        }

        // An object's name_position at t (file units; null: none given).
        public static float[] OffsetAt(EventObject o, double t, ref float[] buffer)
        {
            float[] np = o?.name_position;
            if (np == null || np.Length < 3) return null;
            if (!FormulaValues.Has(o, "name_position")) return np;
            buffer ??= new float[3];
            return FormulaValues.At(o, "name_position", np, t, buffer);
        }

        // The point halfway along a line or bent curve (s = 0.5 by length
        // along its points), in world space.
        private static Vector3 MiddleAlong(LineRenderer lr)
        {
            int n = lr.positionCount;
            if (n <= 0) return lr.transform.position;
            if (n == 1) return Point(lr, 0);
            float total = 0f;
            for (int i = 1; i < n; i++) total += Vector3.Distance(lr.GetPosition(i - 1), lr.GetPosition(i));
            float half = 0.5f * total, run = 0f;
            for (int i = 1; i < n; i++)
            {
                Vector3 a = lr.GetPosition(i - 1), c = lr.GetPosition(i);
                float d = Vector3.Distance(a, c);
                if (run + d >= half && d > 0f)
                {
                    Vector3 p = Vector3.Lerp(a, c, (half - run) / d);
                    return lr.useWorldSpace ? p : lr.transform.TransformPoint(p);
                }
                run += d;
            }
            return Point(lr, n - 1);
        }

        // The same along points already in one space.
        public static Vector3 MiddleAlong(Vector3[] pts, int n)
        {
            if (n <= 0) return Vector3.zero;
            if (n == 1) return pts[0];
            float total = 0f;
            for (int i = 1; i < n; i++) total += Vector3.Distance(pts[i - 1], pts[i]);
            float half = 0.5f * total, run = 0f;
            for (int i = 1; i < n; i++)
            {
                float d = Vector3.Distance(pts[i - 1], pts[i]);
                if (run + d >= half && d > 0f) return Vector3.Lerp(pts[i - 1], pts[i], (half - run) / d);
                run += d;
            }
            return pts[n - 1];
        }

        private static Vector3 Point(LineRenderer lr, int i)
        {
            Vector3 p = lr.GetPosition(i);
            return lr.useWorldSpace ? p : lr.transform.TransformPoint(p);
        }

        private void Hide() => tag?.Hide();

        private void OnDisable() => Hide();

        private void OnDestroy() => tag?.Destroy();
    }

    // A model object's tag (ModelGeometry.CreateNameTag), on its handle
    // object: while tags show and its object shows, a slot in the model tags'
    // batch (NameTagBatch, hidden behind solid parts), at its place by the
    // object in the object's own space, so it follows the explode slider.
    // The handle is turned on and off with the tag switch; it goes with its
    // object (ModelNameTagOwner).
    public sealed class ModelNameTag : MonoBehaviour
    {
        private Transform part;
        private Renderer partRenderer;
        private string label;
        private Vector3 at, end;    // in the part's space
        private bool stepped;       // (up and to the right of `at`: no name_position)
        private NameTagBatch batch;
        private int slot = -1;
        private float alpha;        // (shown now, 0..1: fading in tours)
        private VirtueCore.Shared.TextFormula formula;   // (its text, when it changes with time)

        // The file object the tag is for (a field part's member, or the
        // part's own), and, in a tour, whether the scene lists and shows it.
        public VirtueCore.Models.Components Source { get; set; }
        public bool TourOn { get; set; }
        // A world's scene forces it on ("show": true in its overrides).
        public bool TourForced { get; set; }

        // In a tour a model tag fades in or out over the scene's fade, with
        // its parts and lines (set by ActivateComponents); elsewhere it shows
        // or hides at once, with the Show Text button.
        public static float TourFadeSeconds { get; set; } = 0.5f;

        public void Set(Transform part, string label, Vector3 at, Vector3 end, bool stepped)
        {
            this.part = part;
            this.label = label ?? "";
            this.at = at;
            this.end = end;
            this.stepped = stepped;
            partRenderer = part.GetComponent<Renderer>();
            var owner = part.GetComponent<ModelNameTagOwner>();
            if (owner == null) owner = part.gameObject.AddComponent<ModelNameTagOwner>();
            owner.Add(gameObject);
        }

        // Moves the tag and its line's end (in the part's space): a 3D model
        // object's tag, once its file has loaded (ModelGeometry.MakeModel).
        public Vector3 LocalAt => at;

        public void Place(Vector3 at, Vector3 end)
        {
            this.at = at;
            this.end = end;
        }

        private void LateUpdate()
        {
            if (part == null)
            {
                Destroy(gameObject);
                return;
            }
            bool picked = !NameTagLabel.InTour || (NameTagLabel.WorldTour ? NameTagLabel.Shown && TourOn || TourForced : TourOn);
            bool on = NameTagLabel.Visible && picked &&
                      part.gameObject.activeInHierarchy && (partRenderer == null || partRenderer.enabled);
            float target = on ? 1f : 0f;
            float fade = NameTagLabel.InTour ? TourFadeSeconds : 0f;
            alpha = fade > 0f ? Mathf.MoveTowards(alpha, target, Time.deltaTime / fade) : target;
            if (alpha <= 0f)
            {
                Hide();
                return;
            }
            if (batch == null)
            {
                batch = NameTagBatch.Get(false);
                formula = VirtueCore.Shared.TextFormula.FromFlat(Source?.name_parts);
                string text = NameTagLabel.TextNow(formula, label);
                slot = Source != null ? batch.Add(text, Source.name_size, Source.name_color, !Source.name_plain) : batch.Add(text);
            }
            else if (formula != null) batch.SetText(slot, NameTagLabel.TextNow(formula, label));
            batch.Set(slot, part.TransformPoint(at), part.TransformPoint(end), stepped, alpha);
        }

        private void Hide()
        {
            if (batch != null) batch.Hide(slot);
        }

        private void OnDisable()
        {
            alpha = 0f;
            Hide();
        }

        private void OnDestroy()
        {
            if (batch != null) batch.Remove(slot);
            batch = null;
        }
    }

    // On a model object with tags: takes them away with it.
    public sealed class ModelNameTagOwner : MonoBehaviour
    {
        private readonly List<GameObject> pivots = new List<GameObject>();

        public void Add(GameObject pivot) => pivots.Add(pivot);

        private void OnDestroy()
        {
            foreach (GameObject p in pivots) if (p != null) Destroy(p);
        }
    }
}
