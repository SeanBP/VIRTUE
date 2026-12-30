using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;
using VirtueCore.Models;
using VirtueCore.Shared;

namespace VirtueCore.Events
{
    // Draws one event's glow particles ("glow": a number from 0 to 1, or true) in a single mesh of
    // camera-facing sprites (Hidden/VIRTUE/EventGlow), so tens of thousands
    // can show and move at once: a galaxy's stars, gas and dust.
    //
    // Their formulas aren't worked out every frame but at times a short step
    // apart, on background threads; the shader moves each sprite along a
    // smooth curve between the two times around the current one (a cubic
    // through its neighbours, so it turns without corners). The step is a
    // fraction of a second of real time, whatever the playback speed, and
    // shorter when the particles curve too much within it. A colour that
    // changes (formulas of t) is worked out at the same times and blended
    // straight between them; the step is shorter, too, when that blend is
    // too far off the formula, and never longer than a sixth of the short
    // showings of particles whose color or size changes. A glow that changes
    // (a formula of t) is worked out and blended the same way as a colour.
    //
    // Neither the work nor its data may hold a frame up: the work runs on
    // part of the processor's cores, at low priority, and the data for the
    // next pair of times goes to the graphics card a slice a frame, into one
    // of three meshes that isn't being drawn. A jump in time shows the
    // particles still at once and works the moving curve out behind; the
    // start of the event, where the loop goes back to, is worked out ahead,
    // so the loop carries straight on.
    //
    // They draw back to front, the furthest from the camera first (near ones
    // cover far ones), sorted at the latest key's places: on a background
    // thread for a large batch, the order then sent a slice a frame into the
    // half of each mesh's index buffer not being drawn (SortStep).
    public sealed class GlowBatch
    {
        public delegate bool PlaceAt(double t, out Vector3 world);

        public sealed class Item
        {
            public double start, end;
            public PlaceAt at;                  // Unity coordinates, metres, before display scale
            public float size;                  // metres, before display scale
            public float[] color;               // rgba
            public Func<double, double>[] colorAt;   // per channel, null = color's; null = none change
            public Func<double, double> grows;  // size as a multiple of `size`; null = it doesn't change
            public float glow = 1f;             // g, 0 (crisp) to 1 (soft): Hidden/VIRTUE/EventGlow's profile
            public Func<double, double> glowAt; // g at time t, 0 to 1 (FormulaValues.GlowAt); null = glow's
            public float drawOrder = float.NaN; // its draw_order: a batch holds one band's items (EventMaterials.Band)
            public int label;                   // its EventLabels label: a batch holds one label's items
            // A stretched or turned glow's spheroid as S = M M^T (M's columns
            // its turned half-axes): xx, yy, zz, xy, xz, yz, Unity space,
            // metres squared before display scale, times grows squared; null:
            // round, size across. A batch holds round items or stretched ones.
            public float[] axes;
            // A glow whose stretch or turn changes: S at time t, as `axes`
            // (into the buffer given, which it returns), worked out on the
            // worker threads at each key and blended straight between keys
            // (EventGlow's VIRTUE_SHAPED). A batch holds such items alone.
            public Func<double, float[], float[]> shapeAt;
        }

        // Real time between worked-out positions, in seconds.
        private const double LongestStep = 0.25, ShortestStep = 0.016;
        private const int EveryFrame = 256;
        // ... unless working out a key takes longer than that: the step is
        // then kept above the time it takes, so a frame never waits for one.
        private const double LongestStepWhenSlow = 1.5;
        private double workSeconds;   // how long the last key took, real time
        private double workPeak;      // the slowest key of late (each key's own, or 0.9 of the one before)
#if VIRTUE_DEV
        // (VIRTUE_GLOW_ROOM, development builds: another room, for trying)
        private static readonly double SlowKeyRoom =
            double.TryParse(Environment.GetEnvironmentVariable("VIRTUE_GLOW_ROOM"), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double room) && room > 0.0 ? room : 2.5;
#else
        private const double SlowKeyRoom = 2.5;
#endif
#if VIRTUE_DEV
        private int waitFrames;       // frames the particles waited at a key not yet worked out
#endif
#if VIRTUE_DEV
        private double fillPart, cornersPart;
#endif

        // A colour, as four halves.
        [StructLayout(LayoutKind.Sequential)]
        private struct Half4
        {
            public ushort r, g, b, a;
        }

        // One corner's data at one time: place, how fast it changes, colour,
        // glow (a half, and one unused).
        [StructLayout(LayoutKind.Sequential)]
        private struct Corner
        {
            public Vector4 place, velocity;
            public Half4 color;
            public ushort glow, unused;
        }

        // In a batch of glows whose shape changes, one corner's data at one
        // time: as Corner, with S (display units squared): xx, yy, zz on
        // their own (NORMAL in stream 1, COLOR in 2), xy in the place's w,
        // xz in the change's w, yz beside the glow -- all four blended
        // straight between the two times. (In the order of the attributes,
        // as Unity lays them out: place, S's diagonal, change, colour, glow.)
        [StructLayout(LayoutKind.Sequential)]
        private struct ShapedCorner
        {
            public Vector4 place;
            public Vector3 diagonal;
            public Vector4 velocity;
            public Half4 color;
            public float glow, yz;
        }

        // A stream's data for every corner: Corners, or ShapedCorners in a
        // batch of glows whose shape changes.
        private sealed class Data
        {
            public readonly Corner[] plain;
            public readonly ShapedCorner[] shaped;
            public readonly int Length;

            public Data(int corners, bool isShaped)
            {
                Length = corners;
                if (isShaped) shaped = new ShapedCorner[corners];
                else plain = new Corner[corners];
            }
        }

        // Every particle's place, colour and glow at one time (and in a
        // batch of glows whose shape changes, S: six numbers each).
        private sealed class Key
        {
            public double time;
            public readonly Vector4[] places;
            public readonly Half4[] colors;
            public readonly ushort[] glows;
            public readonly float[] shapes;

            public Key(int n, bool shaped)
            {
                places = new Vector4[n];
                colors = new Half4[n];
                glows = new ushort[n];
                if (shaped) shapes = new float[6 * n];
            }

            public void CopyFrom(Key other)
            {
                time = other.time;
                Array.Copy(other.places, places, places.Length);
                Array.Copy(other.colors, colors, colors.Length);
                Array.Copy(other.glows, glows, glows.Length);
                if (shapes != null) Array.Copy(other.shapes, shapes, shapes.Length);
            }
        }

        private readonly Item[] items;
        private readonly float scale;
        private readonly GameObject go;
        private readonly Renderer renderer;
        // Three meshes, in turn: new data goes to one the graphics card
        // hasn't drawn for a few frames, as writing to one it may still be
        // drawing makes the frame wait for it.
        private readonly Mesh[] meshes = new Mesh[3];
        private readonly MeshFilter filter;
        private int current;
        private readonly Material material;

        // Four keys in time order; the particles show between [1] and [2],
        // and the outer two give the curve's direction there. [2]'s data is
        // in vertex stream 1 + slot, [1]'s in the other. `next` follows [3]
        // and is worked out meanwhile, with `ready`, the vertex data of [3].
        private readonly Key[] keys = new Key[4];
        private Key next;
        private int slot;
        private Data ready;
        private Data shown;   // [2]'s vertex data
        private double span = 1.0;      // how long a step the keys are meant for
        private bool started, moving;
        // The keys of the last jump, kept for the next one: it is usually to
        // the same place, the start of the event.
        private readonly Key[] jump = new Key[JumpKeys];   // (and the one after, ready to go on to)
        private bool jumpKept;
        private Task<double> working;   // gives the curves' error within a step
        // (starting short: it grows while the curves stay close, and a step
        // too long at the start shows as pulsing until it has shrunk)
        private double realStep = 0.05;
        private double lastT = double.NaN, lastRate, rate;
        private int lastFrame = -10;

        // The longest step, in event time, that colors and sizes changing
        // within a short showing can take: a sixth of the shortest showings
        // (the tenth shortest in a hundred) of the particles whose color or
        // size changes. Blended straight between keys two or three to a
        // showing, every particle would brighten towards the same key times
        // and fade after them, all together. Only the time a key takes to
        // work out may make the step longer.
        private readonly double spanCeiling;
        private const int StepsPerShowing = 6;

        private static double SpanCeiling(Item[] items)
        {
            var lengths = new List<double>();
            foreach (Item item in items)
            {
                if (item.colorAt == null && item.grows == null && item.glowAt == null) continue;
                double length = item.end - item.start;
                if (length > 0.0 && length < 1e20) lengths.Add(length);
            }
            if (lengths.Count == 0) return double.PositiveInfinity;
            lengths.Sort();
            return lengths[(lengths.Count - 1) / 10] / StepsPerShowing;
        }

        private static Shader shader;
        private readonly bool stretched;   // a batch of stretched glows (Item.axes; EventGlow's VIRTUE_STRETCHED)
        private readonly bool shaped;      // a batch of glows whose shape changes (Item.shapeAt; VIRTUE_SHAPED)

        public GlowBatch(List<Item> list, float scale, float drawOrder = float.NaN)
        {
            items = list.ToArray();
            this.scale = scale;
            int n = items.Length;
            double first = double.PositiveInfinity;
            foreach (Item item in items)
                if (item.start < first && Math.Abs(item.start) < 1e20) first = item.start;
            if (first < 1e20) loopStart = first;
            spanCeiling = SpanCeiling(items);

            // (stream 0 never changes; 1 and 2 hold the two times, the same
            // way: place, its change, colour, glow; stream 0: size, start,
            // end, dither offset, corner -- and, in a batch of stretched
            // glows, first S: xx, yy, zz (NORMAL), xy, xz, yz, unused (COLOR))
            shaped = n > 0 && items[0].shapeAt != null;
            stretched = !shaped && n > 0 && items[0].axes != null;
            int Floats = stretched ? 13 : 6, s0 = stretched ? 7 : 0;
            var still = new float[4 * n * Floats];
            var triangles = new int[6 * n];
            float scale2 = scale * scale;
            for (int i = 0; i < n; i++)
            {
                Item item = items[i];
                for (int k = 0; k < 4; k++)
                {
                    int o = (4 * i + k) * Floats;
                    if (stretched)
                    {
                        float[] s = item.axes;
                        still[o] = s[0] * scale2; still[o + 1] = s[1] * scale2; still[o + 2] = s[2] * scale2;
                        still[o + 3] = s[3] * scale2; still[o + 4] = s[4] * scale2; still[o + 5] = s[5] * scale2; still[o + 6] = 0f;
                        o += s0;
                    }
                    still[o] = item.size * scale;
                    still[o + 1] = (float)item.start;
                    still[o + 2] = (float)item.end;
                    still[o + 3] = (i * 37) % 1009;
                    still[o + 4] = k == 1 || k == 2 ? 1f : -1f;
                    still[o + 5] = k >= 2 ? 1f : -1f;
                }
                int v = 4 * i, q = 6 * i;
                triangles[q] = v; triangles[q + 1] = v + 2; triangles[q + 2] = v + 1;
                triangles[q + 3] = v; triangles[q + 4] = v + 3; triangles[q + 5] = v + 2;
            }
            for (int m = 0; m < meshes.Length; m++)
            {
                Mesh mesh = meshes[m] = new Mesh { name = "Event Glow", indexFormat = IndexFormat.UInt32 };
                // (in the attributes' order, as Unity needs; streams 1 and 2
                // each hold place, change, colour, glow in that order, as
                // Corner does)
                if (shaped)
                    // (streams 1 and 2 laid out alike: place, S's diagonal,
                    // change, colour, glow and S's yz -- ShapedCorner)
                    mesh.SetVertexBufferParams(4 * n,
                        new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 4, 1),
                        new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3, 1),
                        new VertexAttributeDescriptor(VertexAttribute.Tangent, VertexAttributeFormat.Float32, 4, 2),
                        new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.Float32, 3, 2),
                        new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 4, 0),
                        new VertexAttributeDescriptor(VertexAttribute.TexCoord1, VertexAttributeFormat.Float32, 4, 1),
                        new VertexAttributeDescriptor(VertexAttribute.TexCoord2, VertexAttributeFormat.Float32, 2, 0),
                        new VertexAttributeDescriptor(VertexAttribute.TexCoord3, VertexAttributeFormat.Float16, 4, 1),
                        new VertexAttributeDescriptor(VertexAttribute.TexCoord4, VertexAttributeFormat.Float32, 2, 1),
                        new VertexAttributeDescriptor(VertexAttribute.TexCoord5, VertexAttributeFormat.Float32, 4, 2),
                        new VertexAttributeDescriptor(VertexAttribute.TexCoord6, VertexAttributeFormat.Float16, 4, 2),
                        new VertexAttributeDescriptor(VertexAttribute.TexCoord7, VertexAttributeFormat.Float32, 2, 2));
                else if (stretched)
                    mesh.SetVertexBufferParams(4 * n,
                        new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 4, 1),
                        new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3, 0),
                        new VertexAttributeDescriptor(VertexAttribute.Tangent, VertexAttributeFormat.Float32, 4, 2),
                        new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.Float32, 4, 0),
                        new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 4, 0),
                        new VertexAttributeDescriptor(VertexAttribute.TexCoord1, VertexAttributeFormat.Float32, 4, 1),
                        new VertexAttributeDescriptor(VertexAttribute.TexCoord2, VertexAttributeFormat.Float32, 2, 0),
                        new VertexAttributeDescriptor(VertexAttribute.TexCoord3, VertexAttributeFormat.Float16, 4, 1),
                        new VertexAttributeDescriptor(VertexAttribute.TexCoord4, VertexAttributeFormat.Float16, 2, 1),
                        new VertexAttributeDescriptor(VertexAttribute.TexCoord5, VertexAttributeFormat.Float32, 4, 2),
                        new VertexAttributeDescriptor(VertexAttribute.TexCoord6, VertexAttributeFormat.Float16, 4, 2),
                        new VertexAttributeDescriptor(VertexAttribute.TexCoord7, VertexAttributeFormat.Float16, 2, 2));
                else
                mesh.SetVertexBufferParams(4 * n,
                    new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 4, 1),
                    new VertexAttributeDescriptor(VertexAttribute.Tangent, VertexAttributeFormat.Float32, 4, 2),
                    new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 4, 0),
                    new VertexAttributeDescriptor(VertexAttribute.TexCoord1, VertexAttributeFormat.Float32, 4, 1),
                    new VertexAttributeDescriptor(VertexAttribute.TexCoord2, VertexAttributeFormat.Float32, 2, 0),
                    new VertexAttributeDescriptor(VertexAttribute.TexCoord3, VertexAttributeFormat.Float16, 4, 1),
                    new VertexAttributeDescriptor(VertexAttribute.TexCoord4, VertexAttributeFormat.Float16, 2, 1),
                    new VertexAttributeDescriptor(VertexAttribute.TexCoord5, VertexAttributeFormat.Float32, 4, 2),
                    new VertexAttributeDescriptor(VertexAttribute.TexCoord6, VertexAttributeFormat.Float16, 4, 2),
                    new VertexAttributeDescriptor(VertexAttribute.TexCoord7, VertexAttributeFormat.Float16, 2, 2));
                // (not marked dynamic: written a slice at a time, a dynamic
                // buffer can lose the rest)
                mesh.SetVertexBufferData(still, 0, 0, still.Length, 0, Quiet);
                // (two halves: the drawn order and the next, SortStep)
                mesh.SetIndexBufferParams(2 * triangles.Length, IndexFormat.UInt32);
                mesh.SetIndexBufferData(triangles, 0, 0, triangles.Length, Quiet);
                mesh.SetIndexBufferData(triangles, 0, triangles.Length, triangles.Length, Quiet);
                mesh.SetSubMesh(0, new SubMeshDescriptor(0, triangles.Length), Quiet);
                mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 1e8f);   // never culled
            }
            if (shader == null) shader = Resources.Load<Shader>("VirtueShaders/EventGlow");
            if (shader == null) Debug.LogWarning("[GlowBatch] Glow shader not found; glow particles won't show.");
            else
            {
                material = new Material(shader) { name = "Event Glow", renderQueue = RenderOrder.EventQueue };
                if (stretched) material.EnableKeyword("VIRTUE_STRETCHED");
                if (shaped) material.EnableKeyword("VIRTUE_SHAPED");
                EventMaterials.PrepareDepth();
            }

            Transform root = WorldOrigin.CreateRoot("Event Glow");
            go = root.gameObject;
            filter = go.AddComponent<MeshFilter>();
            filter.sharedMesh = meshes[0];
            renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.sortingOrder = RenderOrder.EventSortingOrder(RenderOrder.EventKind.Particle, 0);
            // (a draw order band's batch: its band's queue and place; glow is never solid)
            if (EventMaterials.InBand(drawOrder)) EventMaterials.Band(material, renderer, drawOrder, false, glow: true);
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            renderer.enabled = false;

            for (int i = 0; i < 4; i++)
            {
                keys[i] = new Key(n, shaped);
                jump[i] = new Key(n, shaped);
            }
            jump[4] = new Key(n, shaped);
            next = new Key(n, shaped);
            ready = new Data(4 * n, shaped);
            shown = new Data(4 * n, shaped);
        }

        // ---- Back to front ----
        // Small batches are sorted on the spot; larger ones on a background
        // thread, at most one at a time, from the camera's latest place, the
        // order then sent a slice a frame to the free half of all three
        // meshes' index buffers and drawn once all of it is there.
        private const int SortInlineMost = 5000;
        private int sortHalf;                 // the half being drawn
        private Task<int[]> sorting;
        private int[] sortSending;
        private int sortSent;
        private Vector3 sortedEye = new Vector3(float.NaN, 0f, 0f);
        private double sortedKey = double.NaN;
        private readonly GraphicsBuffer[] indexBuffers = new GraphicsBuffer[3];
        private bool indexDirect = true;
        private DepthOrder sortWork;          // the sort's arrays, kept (one sort at a time)
        private Vector4[] sortPlaces;         // the places sorted (the keys change behind)
        private static readonly int[] SpriteQuad = { 0, 2, 1, 0, 3, 2 };

        private void SortStep()
        {
            Camera cam = Camera.main;
            if (cam == null || go == null) return;
            int n = items.Length, total = 6 * n;
            if (sortSending != null)
            {
                int count = Math.Min(6 * Math.Max(16384, n / 8), total - sortSent);
                for (int m = 0; m < meshes.Length; m++)
                    SendIndices(m, sortSending, sortSent, (1 - sortHalf) * total + sortSent, count);
                sortSent += count;
                if (sortSent >= total)
                {
                    sortHalf = 1 - sortHalf;
                    for (int m = 0; m < meshes.Length; m++)
                        meshes[m].SetSubMesh(0, new SubMeshDescriptor(sortHalf * total, total) { bounds = meshes[m].bounds }, Quiet);
                    sortSending = null;
                }
                return;
            }
            if (sorting != null)
            {
                if (!sorting.IsCompleted) return;
                try { sortSending = sorting.Result; sortSent = 0; }
                catch (AggregateException ex) { Debug.LogException(ex.InnerException ?? ex); }
                sorting = null;
                return;
            }
            Vector3 eye = go.transform.InverseTransformPoint(cam.transform.position);
            Vector3 look = go.transform.InverseTransformDirection(cam.transform.forward);
            Key key = keys[1];
            if (eye == sortedEye && key.time == sortedKey) return;
            sortedEye = eye;
            sortedKey = key.time;
            bool ortho = cam.orthographic;
            sortWork ??= new DepthOrder(n);
            sortPlaces ??= new Vector4[n];
            Array.Copy(key.places, sortPlaces, n);
            Vector4[] places = sortPlaces;
            DepthOrder work = sortWork;
            if (n <= SortInlineMost)
            {
                int[] order = SortedIndices(work, places, eye, look, ortho);
                for (int m = 0; m < meshes.Length; m++)
                    SendIndices(m, order, 0, (1 - sortHalf) * total, total);
                sortHalf = 1 - sortHalf;
                for (int m = 0; m < meshes.Length; m++)
                    meshes[m].SetSubMesh(0, new SubMeshDescriptor(sortHalf * total, total) { bounds = meshes[m].bounds }, Quiet);
                return;
            }
            sorting = Task.Run(() =>
            {
                int[] result = null;
                InBackground(() => result = SortedIndices(work, places, eye, look, ortho));
                return result;
            });
        }

        // Each sprite's six indices, furthest first (a radix sort on the
        // distances, DepthOrder; the indices are its array); sprites not
        // showing (Nowhere) go first, as they draw nothing.
        private static int[] SortedIndices(DepthOrder work, Vector4[] places, Vector3 eye, Vector3 look, bool ortho)
        {
            uint[] keys = work.Keys;
            for (int i = 0; i < places.Length; i++)
            {
                Vector4 p4 = places[i];
                float d;
                if (p4.x > 1e20f) d = float.MaxValue;
                else
                {
                    var p = new Vector3(p4.x, p4.y, p4.z);
                    d = ortho ? Vector3.Dot(p - eye, look) : (p - eye).sqrMagnitude;
                }
                keys[i] = DepthOrder.Key(d);
            }
            return work.Finish(SpriteQuad);
        }
        private void SendIndices(int mesh, int[] data, int from, int to, int count)
        {
            if (indexDirect)
            {
                try
                {
                    indexBuffers[mesh] ??= meshes[mesh].GetIndexBuffer();
                    indexBuffers[mesh].SetData(data, from, to, count);
                    return;
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[GlowBatch] Writing index buffers directly failed; using the mesh: " + ex.Message);
                    indexDirect = false;
                }
            }
            meshes[mesh].SetIndexBufferData(data, from, to, count, Quiet);
        }

        private const MeshUpdateFlags Quiet = MeshUpdateFlags.DontRecalculateBounds |
            MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontNotifyMeshUsers;

        // Played backward (a tour's transition run in reverse), the keys work
        // on mirrored time u = -t: everything below goes on as forward in u
        // (keys after keys, the step ahead), and only the places, colours and
        // glows are worked out at the real time (Fill, Error); speeds come
        // from keys either side, so they are per unit of u. dir: +1 forward,
        // -1 backward; turned after two frames running the other way (one
        // frame back is the loop starting over).
        private int dir = 1, backFrames, dirFrame = -10;
        private double lastRaw = double.NaN;

        private void FollowDirection(double raw)
        {
            if (Time.frameCount == dirFrame) return;
            if (Time.frameCount == dirFrame + 1 && !double.IsNaN(lastRaw))
            {
                double d = raw - lastRaw;
                if (d * dir < 0.0) backFrames++;
                else if (d != 0.0) backFrames = 0;
                if (backFrames >= 2)
                {
                    backFrames = 0;
                    FinishWork();
                    FinishJump();
                    FinishRefresh();
                    dir = -dir;
                    started = false;    // (a jump, in the other direction)
                    jumpKept = false;
                    moving = false;
                    lastT = double.NaN;
                }
            }
            else backFrames = 0;
            dirFrame = Time.frameCount;
            lastRaw = raw;
        }

        // Shows the particles at event time t.
        public void Show(float eventTime)
        {
            if (material == null || go == null) return;
            FollowDirection(eventTime);
            double t = dir * (double)eventTime;
            FollowRate(t);
            // (at least a frame or so long, however much the paths bend; but
            // not the long frames of loading, which the smoothed time still
            // remembers just after)
            double frame = 1.5 * Math.Min(Time.smoothDeltaTime, 0.05f);
            double step = rate * Math.Max(realStep, frame);
            // (no longer than the showings allow, whatever the step grew to,
            // a jump's included; unless a key takes longer than that to work
            // out, or than a frame)
            // (and then with room for a slow key: by the slowest of late,
            // 2.5 times over. Closer, a key a little slower than the last
            // left the particles waiting at one key a frame or two and then
            // all jumping ahead at once.)
            if (step > spanCeiling)
                step = Math.Max(spanCeiling, rate * Math.Max(frame, Math.Min(LongestStepWhenSlow, SlowKeyRoom * workPeak)));

            // A few particles are simply worked out every frame, as spheres
            // are: keys can't be closer than a frame or so, and a glow round
            // a black hole circling faster than that would cut across its
            // orbit and trail the hole.
            if (items.Length <= EveryFrame)
            {
                if (!started || t != keys[1].time) Jump(t, 0.0);
                ShowAt(t, eventTime);
                return;
            }

            if (jumping != null)
            {
                bool between = t >= jump[1].time && t < jump[2].time;
                // (the jump's keys start a little ahead of the clock: until
                // it gets there the particles wait at the first of them)
                bool waiting = t >= jumpFrom && t < jump[1].time;
                if (!jumping.IsCompleted || waiting)
                {
                    // (still the one key of the jump; and if the clock has
                    // run past the keys being worked out, or back, a new
                    // jump once they're done: the frame doesn't wait)
                    ShowAt(t, eventTime);
                    return;
                }
                FinishJump();
                if (between) UseJumpKeys(step);
                // (else on to another jump, below: the clock has run past)
            }

            // (the key after [3] counts once it's being worked out: waiting
            // for it is quicker than jumping)
            double last = working != null ? next.time : keys[3].time;
            if (!started || t < keys[1].time || (!moving && t != keys[1].time) || t > last)
                Jump(t, step);   // the first time, or the event starting over
            // (With the next key not ready yet -- the computer busy with
            // something else -- the particles wait at this one a frame or
            // two, rather than the frame waiting for them; unless they'd
            // fall behind.)
            else if (t > keys[2].time && (working == null || working.IsCompleted || t > keys[3].time))
            {
                // On to the next pair.
#if VIRTUE_DEV
                long swapClock = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
                FinishWork();
#if VIRTUE_DEV
                long waited = System.Diagnostics.Stopwatch.GetTimestamp();
                int unsent = (shown.Length - shownSent) + (shown.Length - readySent);
#endif
                Key old = keys[0];
                keys[0] = keys[1]; keys[1] = keys[2]; keys[2] = keys[3]; keys[3] = next;
                next = old;
                SendAhead(true);   // (the rest of it)
#if VIRTUE_DEV
                if (Log)
                {
                    double tick = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                    Debug.Log(string.Format("[GlowLog] swap frame {0}: wait {1:F2} ms, send {2:F2} ms ({3} of {4} corners x2 left)",
                        Time.frameCount, (waited - swapClock) * tick, (System.Diagnostics.Stopwatch.GetTimestamp() - waited) * tick, unsent, shown.Length));
                }
#endif
                slot = 1 - slot;
                NextMesh();
                Data free = shown; shown = ready; ready = free;
#if VIRTUE_DEV
                CheckBuffers();
#endif
                StartWork(step);
            }
#if VIRTUE_DEV
            else if (t > keys[2].time) waitFrames++;
#endif
            if (moving)
            {
                SendAhead(false, t);
                KeepStartKeys();
            }
            ShowAt(t, eventTime);
        }

        private void ShowAt(double t, float eventTime)
        {
            SortStep();
            double length = keys[2].time - keys[1].time;
            float f = length > 0.0 ? Mathf.Clamp01((float)((t - keys[1].time) / length)) : 0f;
#if VIRTUE_DEV
            if (Log && logFrames > 0)
            {
                logFrames--;
                Debug.Log(string.Format("[GlowLog] frame {0} t={1:F4} now={2:F4} k1={3:F4} k2={4:F4} f={5:F3} slot={6} mesh={7} jumping={8}",
                    Time.frameCount, t, eventTime, keys[1].time, keys[2].time, f, slot, current, jumping != null));
            }
#endif
            material.SetFloat("_Blend", slot == 1 ? f : 1f - f);
            material.SetFloat("_Length", (float)(slot == 1 ? length : -length));
            material.SetFloat("_Now", eventTime);
            if (!renderer.enabled) renderer.enabled = true;
        }

        public void Hide()
        {
            if (renderer != null && renderer.enabled) renderer.enabled = false;
        }

        // Behind the loading bar, what a first showing would otherwise do in
        // its frame (a stutter of up to a second in a large batch):
        //  - each of the three meshes drawn once, a frame apiece, with the
        //    clock where no sprite shows: the graphics card gets their
        //    buffers, and the glow shader is readied for this batch's
        //    material, as for the real thing;
        //  - with the time the event starts at and how fast it will play
        //    (event time per second of real time; 0 if not known), the keys
        //    it starts with, worked out on background threads while the bar
        //    shows: the first frames then need no key worked out. Played at
        //    another speed (a tour scene's, the slider moved), a jump works
        //    them out again, as before.
        public System.Collections.IEnumerator Prepare(double t, double expectedRate)
        {
            if (material == null || go == null) yield break;
            for (int m = 0; m < meshes.Length; m++)
            {
                for (int stream = 1; stream <= 2; stream++)
                {
                    try { buffers[2 * m + stream - 1] ??= meshes[m].GetVertexBuffer(stream); }
                    catch (Exception) { }
                }
                try { indexBuffers[m] ??= meshes[m].GetIndexBuffer(); }
                catch (Exception) { }
                filter.sharedMesh = meshes[m];
                material.SetFloat("_Now", -3e38f);   // (no sprite shows: all are off screen)
                renderer.enabled = true;
                yield return null;
                if (go == null || material == null) yield break;   // (destroyed meanwhile)
            }
            renderer.enabled = false;
            filter.sharedMesh = meshes[current];

            if (!(expectedRate > 0.0) || double.IsNaN(t) || double.IsInfinity(t) || items.Length <= EveryFrame || started)
                yield break;
            rate = expectedRate;
            // The step learned here too: started short, it grows a key at a
            // time while the curves stay close, and each key in that first
            // second sends the whole batch to the graphics card (a stutter
            // every other frame in a large one). Here it doubles while the
            // curves of the start keys stay close (as FinishWork would grow
            // it), and steps back once if it went too far.
            double step = 0.0, seconds = 0.0, error = double.NaN, lastGood = realStep;
            bool steppedBack = false;
            for (int tries = 0; ; tries++)
            {
                step = rate * Math.Max(realStep, 1.5 / 60.0);
                if (step > spanCeiling) step = Math.Max(spanCeiling, rate * 1.5 / 60.0);
                // (from t itself: the clock starts there and counts up)
                // (on mirrored time if last played backward: see dir)
                for (int i = 0; i < JumpKeys; i++) jump[i].time = dir * t + (i - 1) * step;
                jumpKept = false;
                Task<double> task = Task.Run(() =>
                {
                    double e = double.NaN;
                    InBackground(() =>
                    {
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        for (int i = 0; i < JumpKeys; i++) Fill(jump[i]);
                        seconds = clock.Elapsed.TotalSeconds;
                        // (the curve after the first: the one before the
                        // start has nothing showing at its first key yet)
                        e = Error(jump[1], jump[2], jump[3], jump[4]);
                    });
                    return e;
                });
                while (!task.IsCompleted) yield return null;
                if (go == null || material == null || started) yield break;   // (destroyed, or shown meanwhile)
                try { error = task.Result; }
                catch (AggregateException ex) { Debug.LogException(ex.InnerException ?? ex); yield break; }
                bool tooFar = error > 0.2;
                if (tooFar && !steppedBack && realStep > lastGood) { realStep = lastGood; steppedBack = true; continue; }   // (back to the last close one)
                if (steppedBack || tooFar || double.IsNaN(error) || error >= 0.05 || tries >= 6 ||
                    realStep >= LongestStep || step >= spanCeiling) break;
                lastGood = realStep;
                realStep = Math.Min(LongestStep, 2.0 * realStep);
            }
#if VIRTUE_DEV
            if (Log) Debug.Log(string.Format("[GlowLog] prepared from t={0:F4} step={1:F4} realStep={2:F3} error={3:F3} fill={4:F3}s",
                t, step, realStep, error, seconds / JumpKeys));
#endif
            jumpSeconds = seconds;
            fillSeconds = seconds / JumpKeys;
            jumpKept = true;
            started = true;
            jumpFrom = dir * t;
            UseJumpKeys(step);
            renderer.enabled = false;   // (until shown)
        }

        public void Destroy()
        {
            try { working?.Wait(); } catch (Exception) { }
            working = null;
            try { jumping?.Wait(); } catch (Exception) { }
            jumping = null;
            try { refreshing?.Wait(); } catch (Exception) { }
            refreshing = null;
            try { sorting?.Wait(); } catch (Exception) { }
            sorting = null;
            foreach (GraphicsBuffer buffer in indexBuffers) buffer?.Dispose();
            if (go != null)
            {
                WorldOrigin.Unregister(go.transform);
                UnityEngine.Object.Destroy(go);
            }
            foreach (GraphicsBuffer buffer in buffers) buffer?.Dispose();
            foreach (Mesh mesh in meshes) if (mesh != null) UnityEngine.Object.Destroy(mesh);
            if (material != null) UnityEngine.Object.Destroy(material);
        }

        // Event time per second of real time: the smaller of the last two
        // frames', so one jump doesn't count -- the first frame moving after
        // a still one included (a jump of the slider, or to a time, while
        // paused: taken as the speed it would send the keys far ahead of the
        // clock, where the particles don't show).
        private void FollowRate(double t)
        {
            double dt = Time.unscaledDeltaTime;
            // (only from one frame to the next: shown again after frames
            // without -- jumps while paused -- the time between says nothing)
            if (Time.frameCount == lastFrame) return;   // (shown twice in a frame: once counts)
            bool next = Time.frameCount == lastFrame + 1;
            lastFrame = Time.frameCount;
            double now = next && !double.IsNaN(lastT) && t > lastT && dt > 0.0 ? (t - lastT) / dt : 0.0;
            if (now > 0.0)
            {
                if (lastRate > 0.0)
                {
                    double smaller = Math.Min(now, lastRate);
                    rate = rate > 0.0 ? rate + 0.2 * (smaller - rate) : smaller;
                }
                lastRate = now;
            }
            else lastRate = 0.0;
            lastT = t;
        }

        // To time t at once: the first time, the event starting over, or
        // the slider moved. Working out the four keys of a moving curve takes
        // a few frames' time, and a frame that long lets the clock run past
        // them. Keys that far apart would make a poor curve -- gas circling a
        // black hole goes round several times between them, and the sprites
        // swing wildly -- so the keys are as far apart as while playing, but
        // start a little ahead, where the clock will be once they're worked
        // out; until then the particles show there, still. (The start of the
        // event, where the loop goes back to, has its keys worked out ahead:
        // KeepStartKeys.)
        private void Jump(double t, double step)
        {
#if VIRTUE_DEV
            long clock = System.Diagnostics.Stopwatch.GetTimestamp();
            try { JumpTimed(t, step); }
            finally { EventParticles.Part("glow jump", ref clock); }
        }

        private void JumpTimed(double t, double step)
        {
#endif
            FinishWork();
            FinishJump();
            FinishRefresh();
            started = true;
            moving = step > 0.0;
            jumpFrom = t;
#if VIRTUE_DEV
            logFrames = 6;
#endif
#if VIRTUE_DEV
            if (Log) Debug.Log(string.Format("[GlowLog] jump t={0:F4} step={1:F4} kept={2} keptSpan={3:F4} jumpSeconds={4:F3} rate={5:F4} fillSeconds={6:F3} items={7}",
                t, step, jumpKept && t >= jump[1].time && t < jump[2].time, jump[2].time - jump[1].time, jumpSeconds, rate, fillSeconds, items.Length) +
                (items.Length <= 4 ? string.Format(" first: size={0:G4} color={1} at={2} batch={3}", items[0].size,
                    items[0].color != null ? string.Join(",", items[0].color) : "-", PlaceOf(items[0], t), GetHashCode()) : ""));
#endif
            // (kept keys closer together than the step are only more exact;
            // much further apart, they'd make a poor curve)
            if (moving && jumpKept && t >= jump[1].time && t < jump[2].time &&
                step > 0.25 * (jump[2].time - jump[1].time) && step < 4.0 * (jump[2].time - jump[1].time))
            {
                UseJumpKeys(step);
                return;
            }

            // (as far apart as the keys while playing: never closer than the
            // time one takes to work out allows, once that's known; before,
            // the step itself -- a guess there made the first keys several
            // times too far apart, and the first loop's gas swung about)
            double length = workSeconds > 0.0 ? Math.Max(step, rate * 1.6 * workSeconds) : step;
            // The first time the particles move, if four keys are quick to
            // work out, they're worked out at once (this frame waits for them,
            // just after loading): the particles move from the start rather
            // than standing still while the keys are worked out behind.
            bool atOnce = moving && !everMoved && fillSeconds > 0.0 && 4.0 * fillSeconds < AtOnceSeconds;
            double ahead = moving && !atOnce ? rate * 1.5 * jumpSeconds : 0.0;
            keys[1].time = t + ahead;
            var fillClock = System.Diagnostics.Stopwatch.StartNew();
            Fill(keys[1]);
            fillSeconds = fillClock.Elapsed.TotalSeconds;
            for (int i = 0; i < 4; i++) if (i != 1) keys[i].CopyFrom(keys[1]);
            slot = 1;
            Corners(keys[1], keys[1], keys[1], shown);   // (not moving)
            NextMesh();
            Upload(shown, 0);
            Upload(shown, 1);
            if (!moving) return;   // standing still, or the speed isn't known yet

            jumpKept = false;
            for (int i = 0; i < JumpKeys; i++) jump[i].time = t + ahead + (i - 1) * length;
            span = length;
            if (atOnce)
            {
                jump[1].CopyFrom(keys[1]);
                for (int i = 0; i < JumpKeys; i++) if (i != 1) Fill(jump[i]);
                jumpKept = true;
                UseJumpKeys(step);
                return;
            }
            jumping = Task.Run(() => InBackground(() =>
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < JumpKeys; i++) Fill(jump[i]);
                jumpSeconds = clock.Elapsed.TotalSeconds;
            }));
        }

        // The keys of a jump, worked out: on from them.
        private void UseJumpKeys(double step)
        {
            for (int i = 0; i < 4; i++) keys[i].CopyFrom(jump[i]);
            span = jump[2].time - jump[1].time;
#if VIRTUE_DEV
            if (Log) Debug.Log(string.Format("[GlowLog] jump keys used from t={0:F4} span={1:F4} step={2:F4} jumpSeconds={3:F3}",
                jump[1].time, span, step, jumpSeconds));
#endif
            slot = 1;
            NextMesh();
            Corners(keys[0], keys[1], keys[2], ready);
            Upload(ready, 0);
            Corners(keys[1], keys[2], keys[3], shown);
            Upload(shown, 1);
            moving = true;
            everMoved = true;
            // (the start keys wait a while: worked out now, alongside the
            // first keys on, both come late and the particles wait)
            lastRefresh = Time.realtimeSinceStartup;
            // (the first key behind, before one has been timed: never
            // shorter than the jump's key took, on half the cores, allows)
            if (!(workSeconds > 0.0) && fillSeconds > 0.0)
                realStep = Math.Max(realStep, Math.Min(LongestStepWhenSlow, 1.6 * 2.0 * fillSeconds));
            // The key after [3] comes with them, as if worked out behind: the
            // first step on needn't wait for one (just after a jump, the
            // frames are the busiest, and the particles stood still for a
            // few of them as the loop came round).
            next.CopyFrom(jump[4]);
            Key c = keys[3], d = next;
            Corners(keys[2], c, d, ready);
            working = Task.FromResult(double.NaN);
        }

        private const int JumpKeys = 5;

        // Has moved at least once; how long a key took on this thread, all
        // cores (the last jump's); how long the first move may hold a frame.
        private bool everMoved;
        private double fillSeconds;
        // (worked out behind instead, the first move's keys come late: the
        // speed isn't known yet, the clock runs past them, and a second jump
        // follows -- a longer wait than this frame's)
        private const double AtOnceSeconds = 0.6;

        private Task jumping;
        private double jumpSeconds = 0.5;   // (a guess, until one is timed)
        private double jumpFrom;            // the clock when the jump began

        // The keys at the start of the event, the loop's usual jump, worked
        // out behind the playback while it runs, as far apart as the keys of
        // the moment: when the loop goes round the particles carry straight
        // on. (The start: the earliest any particle shows, which is where an
        // event file's loop begins.) Kept up to date as the step changes,
        // though not more than every few seconds.
        private Task refreshing;
        private readonly double loopStart = double.NaN;
        private double lastRefresh = double.NegativeInfinity;

        private void KeepStartKeys()
        {
            if (refreshing != null)
            {
                if (refreshing.IsCompleted) FinishRefresh();
                return;
            }
            // (backward, there's no loop to come round to)
            if (dir < 0 || double.IsNaN(loopStart) || jumping != null || !(span > 0.0)) return;
            double kept = jump[2].time - jump[1].time;
            if (jumpKept && jump[1].time == loopStart && kept > span / 2.0 && kept < span * 2.0) return;
            if (Time.realtimeSinceStartup - lastRefresh < 3.0) return;
            lastRefresh = Time.realtimeSinceStartup;
            jumpKept = false;
            double s = span;
            for (int i = 0; i < JumpKeys; i++) jump[i].time = loopStart + (i - 1) * s;
            refreshing = Task.Run(() => InBackground(() =>
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < JumpKeys; i++) Fill(jump[i]);
                jumpSeconds = clock.Elapsed.TotalSeconds;   // (the same work as a jump's: its time, as it is now)
            }));
        }

        private void FinishRefresh()
        {
            if (refreshing == null) return;
            try
            {
                refreshing.Wait();
                jumpKept = true;
#if VIRTUE_DEV
                if (Log) Debug.Log(string.Format("[GlowLog] start keys ready from t={0:F4} span={1:F4}", jump[1].time, jump[2].time - jump[1].time));
#endif
            }
            catch (AggregateException ex) { Debug.LogException(ex.InnerException ?? ex); }
            refreshing = null;
        }

        private void FinishJump()
        {
            if (jumping == null) return;
            try
            {
                jumping.Wait();
                jumpKept = true;
            }
            catch (AggregateException ex) { Debug.LogException(ex.InnerException ?? ex); }
            jumping = null;
        }

        // Background work, at a lower priority than Unity's own threads.
        private static void InBackground(Action work)
        {
            System.Threading.Thread thread = System.Threading.Thread.CurrentThread;
            System.Threading.ThreadPriority was = thread.Priority;
            TrySetPriority(thread, System.Threading.ThreadPriority.BelowNormal);
            inBackground = true;
            try { work(); }
            finally
            {
                inBackground = false;
                TrySetPriority(thread, was);
            }
        }

        private void StartWork(double step)
        {
            if (step > 0.0) span = step;
            next.time = keys[3].time + span;
            Key a = keys[1], b = keys[2], c = keys[3], d = next;
            Data into = ready;
            working = Task.Run(() =>
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                double error = 0.0;
                InBackground(() =>
                {
                    Fill(d);
#if VIRTUE_DEV
                    fillPart = clock.Elapsed.TotalSeconds;
#endif
                    Corners(b, c, d, into);
#if VIRTUE_DEV
                    cornersPart = clock.Elapsed.TotalSeconds - fillPart;
#endif
                    error = Error(a, b, c, d);
                });
                workSeconds = clock.Elapsed.TotalSeconds;
                return error;
            });
        }

        private void FinishWork()
        {
            if (working == null) return;
            try
            {
                double error = working.Result;   // (waits, if it isn't done)
                // (the further off, the shorter at once; unknown, as it was:
                // growing it there left the loop's start with keys far too
                // far apart)
                if (double.IsNaN(error)) { }
                else if (error > 0.2) realStep = Math.Max(ShortestStep, realStep * Math.Max(0.25, Math.Min(0.6, 0.15 / error)));
                else if (error < 0.05) realStep = Math.Min(LongestStep, 1.2 * realStep);
                // (never shorter than the work, with room to spare)
                realStep = Math.Max(realStep, Math.Min(LongestStepWhenSlow, 1.6 * workSeconds));
                workPeak = Math.Max(workSeconds, 0.9 * workPeak);
                if (shaped)
                {
                    double thin;
                    lock (thinLock) { thin = keyThinning; keyThinning = 0.0; }
#if VIRTUE_DEV
                    if (thin > WorstThinning + 0.005)
                        Debug.Log(string.Format("[GlowShape] worst thinning so far {0:P1} (key t={1:F4}, span={2:F4}, error={3:F3})",
                            thin, keys[3].time, span, error));
#endif
                    if (thin > WorstThinning) WorstThinning = thin;
                }
#if VIRTUE_DEV
                if (Log) Debug.Log(string.Format("[GlowLog] key t={0:F4} span={1:F4} error={2:F3} realStep={3:F3} work={4:F3}s rate={5:F4} fill={6:F3} corners={7:F3} ceiling={8:F4} waits={9}",
                    keys[3].time, span, error, realStep, workSeconds, rate, fillPart, cornersPart, spanCeiling, waitFrames));
#endif
            }
            catch (AggregateException ex) { Debug.LogException(ex.InnerException ?? ex); }
            working = null;
        }


        // Vertex data to the shown mesh, all at once (a jump).
        private void Upload(Data corners, int to) => Send(current, 1 + to, corners, 0, corners.Length);

        // The next mesh's data, a slice a frame: shown (to be [1]'s) as
        // soon as there's a next mesh, ready ([2]'s) once worked out; all
        // of what's left when it's needed. (All at once, it's a stutter.)
        private int shownSent, readySent;

        // (a slice of at least an eighth, or of what's left spread over the
        // frames until the keys change, t being the clock: with keys a few
        // frames apart, eighths left half of it to the change's own frame,
        // a stutter every key)
        private void SendAhead(bool all, double t = double.NaN)
        {
            int target = (current + 1) % meshes.Length, n = shown.Length;
            int budget = all ? int.MaxValue : Math.Max(32768, n / 8);
            if (!all && !double.IsNaN(t))
            {
                int left = (n - shownSent) + (n - readySent);
                double perFrame = rate * Math.Max(Time.smoothDeltaTime, 1e-3f);
                double frames = perFrame > 0.0 ? (keys[2].time - t) / perFrame : 8.0;
                budget = (int)Math.Max(budget, Math.Ceiling(left / Math.Max(1.0, frames - 1.0)));
            }
            if (shownSent < n)
            {
                int count = Math.Min(budget, n - shownSent);
                Send(target, 1 + slot, shown, shownSent, count);
                shownSent += count;
                budget -= count;
            }
            if (budget > 0 && readySent < n && (working == null || working.IsCompleted))
            {
                int count = Math.Min(budget, n - readySent);
                Send(target, 2 - slot, ready, readySent, count);
                readySent += count;
            }
        }

        // Vertex buffers written directly: through the mesh, every write
        // takes the graphics card a few frames' time, however small.
        private readonly GraphicsBuffer[] buffers = new GraphicsBuffer[6];
        private bool direct = true;

        private void Send(int mesh, int stream, Data corners, int from, int count)
        {
            if (direct)
            {
                try
                {
                    int k = 2 * mesh + stream - 1;
                    buffers[k] ??= meshes[mesh].GetVertexBuffer(stream);
                    if (corners.shaped != null) buffers[k].SetData(corners.shaped, from, from, count);
                    else buffers[k].SetData(corners.plain, from, from, count);
                    return;
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[GlowBatch] Writing vertex buffers directly failed; using the mesh: " + ex.Message);
                    direct = false;
                }
            }
            if (corners.shaped != null) meshes[mesh].SetVertexBufferData(corners.shaped, from, from, count, stream, Quiet);
            else meshes[mesh].SetVertexBufferData(corners.plain, from, from, count, stream, Quiet);
        }

#if VIRTUE_DEV
        // VIRTUE_GLOW_CHECK=1: reads the shown mesh back after each change of
        // keys and logs whether it holds what it should.
        private static readonly bool Check = Environment.GetEnvironmentVariable("VIRTUE_GLOW_CHECK") == "1";
        // VIRTUE_GLOW_LOG=1: logs each jump and each key's step and error.
        private static readonly bool Log = Environment.GetEnvironmentVariable("VIRTUE_GLOW_LOG") == "1";
        private int checks;
        private int logFrames;   // frames still to log after a jump

        private void CheckBuffers()
        {
            if (!Check || checks++ > 40 || shown.plain == null) return;
            var back = new Corner[shown.Length];
            int Bad(int stream, Data wanted)
            {
                Corner[] want = wanted.plain;
                using (GraphicsBuffer b = meshes[current].GetVertexBuffer(stream)) b.GetData(back);
                int bad = 0;
                for (int i = 0; i < want.Length; i++)
                    if (back[i].place != want[i].place || back[i].velocity != want[i].velocity) bad++;
                return bad;
            }
            Debug.Log(string.Format("[GlowCheck] frame {0} mesh {1} slot {2}: [1] wrong {3}, [2] wrong {4} of {5}",
                Time.frameCount, current, slot, Bad(2 - slot, ready), Bad(1 + slot, shown), shown.Length));
        }
#endif

        private void NextMesh()
        {
            current = (current + 1) % meshes.Length;
            filter.sharedMesh = meshes[current];
            shownSent = readySent = 0;
        }

        private static readonly Vector4 Nowhere = new Vector4(1e30f, 1e30f, 1e30f, 0f);
        private const ushort HalfZero = 0, HalfOne = 0x3C00;

        [StructLayout(LayoutKind.Explicit)]
        private struct FloatBits
        {
            [FieldOffset(0)] public float value;
            [FieldOffset(0)] public int bits;
        }

        // A number from 0 up as a half (in C#, as background threads use it).
        private static ushort ToHalf(float v)
        {
            if (!(v > 6.1e-5f)) return HalfZero;   // (and too small to matter)
            if (v >= 65504f) return 0x7BFF;
            int bits = new FloatBits { value = v }.bits;
            int exponent = ((bits >> 23) & 0xFF) - 127 + 15;
            int mantissa = (bits >> 13) & 0x3FF;
            if ((bits & 0x1000) != 0 && ++mantissa == 0x400) { mantissa = 0; exponent++; }   // (rounded)
            return (ushort)((exponent << 10) | mantissa);
        }

        // Each item's colour and glow that never change, ready to copy.
        private Half4[] fixedColors;
        private ushort[] fixedGlows;

        // A glow g, 0 to 1, as a half.
        private static ushort GlowHalf(double g) => !(g > 0.0) ? HalfZero : g >= 1.0 ? HalfOne : ToHalf((float)g);

        private const int Chunk = 512;

        // Background work leaves cores, and the time slices, to Unity's own
        // threads: with every core busy their frames wait, and the playback
        // stutters each time a key is worked out.
        // (A jump, on the main thread, has every core: the frame waits for
        // it anyway.)
        private static readonly ParallelOptions Workers = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2 - 1)
        };
        private static readonly ParallelOptions AllCores = new ParallelOptions();

        // (the pool's threads ready from the start: it adds them slowly, and
        // the first keys behind waited for them)
        static GlowBatch()
        {
            System.Threading.ThreadPool.GetMinThreads(out int workers, out int io);
            int want = Environment.ProcessorCount + 2;
            if (workers < want) System.Threading.ThreadPool.SetMinThreads(want, io);
        }

        private void InChunks(Action<int, int> work)
        {
            int n = items.Length;
            bool background = inBackground;
            Parallel.For(0, (n + Chunk - 1) / Chunk, background ? Workers : AllCores, c =>
            {
                System.Threading.Thread thread = System.Threading.Thread.CurrentThread;
                System.Threading.ThreadPriority was = thread.Priority;
                if (background) TrySetPriority(thread, System.Threading.ThreadPriority.BelowNormal);
                try { work(c * Chunk, Math.Min(n, (c + 1) * Chunk)); }
                finally { if (background) TrySetPriority(thread, was); }
            });
        }

        private static void TrySetPriority(System.Threading.Thread thread, System.Threading.ThreadPriority priority)
        {
            try { if (thread.Priority != priority) thread.Priority = priority; }
            catch (Exception) { }   // (where it can't be set, it stays)
        }

        // Set on the thread working out the next key behind the playback.
        [ThreadStatic] private static bool inBackground;

        // Every particle's place and colour at the key's time; only those
        // that show at some time near enough for the key to be used.
        private void Fill(Key key)
        {
            if (fixedColors == null)
            {
                fixedColors = new Half4[items.Length];
                fixedGlows = new ushort[items.Length];
                for (int i = 0; i < items.Length; i++)
                {
                    fixedColors[i] = Halves(items[i].color, null, 0.0);
                    fixedGlows[i] = GlowHalf(items[i].glow);
                }
            }
            Vector4[] into = key.places;
            Half4[] colors = key.colors;
            ushort[] glows = key.glows;
            // (the real time of the key, which is on mirrored time backward)
            double t = dir * key.time, lo = t - 4.0 * span, hi = t + 4.0 * span;
            float[] shapes = key.shapes;
            float scale2 = scale * scale;
            InChunks((i, end) =>
            {
                float[] s = shapes != null ? new float[6] : null;
                for (; i < end; i++)
                {
                    Item item = items[i];
                    if (item.start > hi || item.end < lo)
                    {
                        into[i] = Nowhere;
                        continue;
                    }
                    into[i] = PlaceOf(item, t);
                    colors[i] = item.colorAt == null ? fixedColors[i]
                        : Halves(item.color, item.colorAt, Math.Min(Math.Max(t, item.start), item.end));
                    glows[i] = item.glowAt == null ? fixedGlows[i] : GlowHalf(item.glowAt(t));
                    if (s != null)
                    {
                        // (S at the key, in display units squared; its own
                        // shapeAt keeps to its time, as the place does)
                        float[] at = item.shapeAt(t, s);
                        for (int k = 0; k < 6; k++) shapes[6 * i + k] = at[k] * scale2;
                    }
                }
            });
        }

        // A colour at time t: each channel its formula's value (0 to 1) or,
        // without one, its number.
        private static Half4 Halves(float[] color, Func<double, double>[] at, double t)
        {
            ushort Channel(int k)
            {
                Func<double, double> f = at != null && k < at.Length ? at[k] : null;
                if (f == null) return ToHalf(color[k]);
                double v = f(t);
                return !(v > 0.0) ? HalfZero : v >= 1.0 ? HalfOne : ToHalf((float)v);
            }
            return new Half4 { r = Channel(0), g = Channel(1), b = Channel(2), a = Channel(3) };
        }

        // A mesh stream's data at key b: each sprite's place, how fast it
        // changes there (from the keys either side) and colour, four times
        // over.
        private void Corners(Key a, Key b, Key c, Data data)
        {
            if (data.shaped != null)
            {
                ShapedCorners(a, b, c, data.shaped);
                return;
            }
            Corner[] into = data.plain;
            InChunks((i, end) =>
            {
                for (; i < end; i++)
                {
                    var corner = new Corner { place = b.places[i], velocity = Velocity(a, b, c, i), color = b.colors[i], glow = b.glows[i] };
                    for (int o = 4 * i, last = o + 4; o < last; o++) into[o] = corner;
                }
            });
        }

        // The same with S at key b (ShapedCorner).
        private void ShapedCorners(Key a, Key b, Key c, ShapedCorner[] into)
        {
            InChunks((i, end) =>
            {
                for (; i < end; i++)
                {
                    float[] s = b.shapes;
                    int k = 6 * i;
                    Vector4 place = b.places[i], velocity = Velocity(a, b, c, i);
                    place.w = s[k + 3];
                    velocity.w = s[k + 4];
                    var corner = new ShapedCorner
                    {
                        place = place,
                        diagonal = new Vector3(s[k], s[k + 1], s[k + 2]),
                        velocity = velocity,
                        color = b.colors[i],
                        glow = HalfToFloat(b.glows[i]),
                        yz = s[k + 5]
                    };
                    for (int o = 4 * i, last = o + 4; o < last; o++) into[o] = corner;
                }
            });
        }

        // A half from 0 up as a float (GlowHalf's back; in C#, for the
        // worker threads).
        private static float HalfToFloat(ushort h)
        {
            int exponent = (h >> 10) & 0x1F, mantissa = h & 0x3FF;
            if (exponent == 0) return mantissa * (1f / (1 << 24));
            return new FloatBits { bits = ((exponent - 15 + 127) << 23) | (mantissa << 13) }.value;
        }

        private static Vector4 Velocity(Key a, Key b, Key c, int i)
        {
            Vector4 pa = a.places[i], pb = b.places[i], pc = c.places[i];
            if (pb.x > 1e20f) return Vector4.zero;
            float before = (float)(b.time - a.time), after = (float)(c.time - b.time);
            bool hasA = pa.x < 1e20f && before > 0f, hasC = pc.x < 1e20f && after > 0f;
            if (hasA && hasC)   // the parabola through all three
                return ((pb - pa) * (after / before) + (pc - pb) * (before / after)) / (before + after);
            return hasA ? (pb - pa) / before : hasC ? (pc - pb) / after : Vector4.zero;
        }

        private Vector4 PlaceOf(Item item, double t)
        {
            // Just before it starts or after it ends it carries on in a
            // straight line, at its speed there: its formulas outside its time
            // may give anything (a fitted polynomial's run wild), and a key
            // there starts the curve it follows when it shows.
            Vector3 w;
            if (t < item.start || t > item.end)
            {
                double edge = t < item.start ? item.start : item.end;
                double d = 1e-3 * (item.end - item.start);
                if (!(d > 0.0)) d = 1e-6;
                double inside = t < item.start ? edge + d : edge - d;
                if (!item.at(edge, out w)) return Nowhere;
                if (item.at(inside, out Vector3 near))
                    w += (w - near) * (float)(Math.Abs(t - edge) / d);
            }
            else if (!item.at(t, out w)) return Nowhere;
            // (w: the size, as a multiple of item.size; the shader follows
            // it along the same curve as the place)
            float grown = item.grows == null ? 1f : (float)item.grows(Math.Min(Math.Max(t, item.start), item.end));
            return new Vector4(w.x * scale, w.y * scale, w.z * scale, grown);
        }

        // How far the curve between keys b and c is from the true path at its
        // middle, in particle sizes: what 199 in 200 of the particles showing
        // are within (from up to about 1500 of them). Strict, as a few percent
        // of the particles moving much faster than the rest -- the gas at the
        // inner edge of a disc -- would otherwise be left to cut corners: the
        // curves fall inside their circles, and the ring pulses.
        private int lastShowing;
        private float[] measured;

        private double Error(Key a, Key b, Key c, Key d)
        {
            // (real times: the keys' are mirrored backward)
            int sign = dir;
            double middle = sign * 0.5 * (b.time + c.time);
            double ra = sign * a.time, rb = sign * b.time, rc = sign * c.time, rd = sign * d.time;
            double curveLo = Math.Min(ra, rd), curveHi = Math.Max(ra, rd), blendLo = Math.Min(rb, rc), blendHi = Math.Max(rb, rc);
            float length = (float)(c.time - b.time);
            int n = items.Length, every = Math.Max(1, lastShowing / 1500), showing = 0;
            // (on the worker threads, as the keys are: one thread alone took
            // a third of a key's time; every so many of all the particles,
            // those showing measured)
            if (measured == null || measured.Length != n) measured = new float[n];
            float[] into = measured;
            InChunks((i, end) =>
            {
                int shown = 0;
                for (; i < end; i++)
                {
                    into[i] = float.NaN;
                    Item item = items[i];
                    // (the place curves between b and c with a and d either
                    // side; a color is blended straight from b to c)
                    bool curves = item.start <= curveLo && item.end >= curveHi;
                    bool blends = (item.colorAt != null || item.glowAt != null) && item.start <= blendLo && item.end >= blendHi;
                    if (!(item.size > 0f) || !(curves || blends)) continue;
                    shown++;
                    if (i % every != 0) continue;
                    float error = float.NaN;
                    Vector4 pb = b.places[i], pc = c.places[i];
                    if (curves && pb.x < 1e20f && pc.x < 1e20f && item.at(middle, out Vector3 w))
                    {
                        Vector4 curve = 0.5f * (pb + pc) + length / 8f * (Velocity(a, b, c, i) - Velocity(b, c, d, i));
                        Vector3 off = w * scale - new Vector3(curve.x, curve.y, curve.z);
                        error = off.magnitude / (item.size * Math.Max(pb.w, 1e-3f) * scale);
                    }
                    if (blends)
                    {
                        float blend = Math.Max(item.colorAt != null ? BlendError(item.colorAt, rb, middle, rc) : 0f,
                            item.glowAt != null ? BlendError(new[] { item.glowAt }, rb, middle, rc) : 0f);
                        if (!(error >= blend)) error = blend;
                    }
                    if (curves && b.shapes != null && pb.x < 1e20f && pc.x < 1e20f)
                    {
                        // (S blended straight from b to c, halfway, against S
                        // there: twice its widest axis's shrink -- the thinning
                        // of a fast turn -- or of its change in S at large,
                        // counted as the places' error is)
                        float thin = ShapeError(item, b.shapes, c.shapes, i, middle, out double shrink);
                        if (!(error >= thin)) error = thin;
                        if (shrink > 0.0)
                            lock (thinLock) if (shrink > keyThinning) keyThinning = shrink;
                    }
                    into[i] = error;
                }
                System.Threading.Interlocked.Add(ref showing, shown);
            });
            var errors = new List<double>();
            for (int i = 0; i < n; i += every) if (!float.IsNaN(into[i])) errors.Add(into[i]);
            lastShowing = showing;
            errors.Sort();
            // (none to measure -- every particle starting or ending within the
            // keys, as at the end of a loop -- says nothing about the step)
            return errors.Count > 0 ? errors[(errors.Count - 1) * 199 / 200] : double.NaN;
        }

        // How far a color blended straight from b to c is off its formula
        // halfway, in the units of the places' error: a channel off by 0.1
        // (of 0 to 1) counts as a sprite off by a fifth of its size.
        private static float BlendError(Func<double, double>[] at, double tb, double middle, double tc)
        {
            static double Clamped(double v) => !(v > 0.0) ? 0.0 : v >= 1.0 ? 1.0 : v;
            double worst = 0.0;
            foreach (Func<double, double> f in at)
            {
                if (f == null) continue;
                double off = Math.Abs(Clamped(f(middle)) - 0.5 * (Clamped(f(tb)) + Clamped(f(tc))));
                if (off > worst) worst = off;
            }
            return (float)(2.0 * worst);
        }

        // The largest shrink of a shape-changing glow's widest axis seen in
        // the keys' blends: within the last key (worked out behind), and the
        // worst since the batch was made (both fractions, 0.03 = 3%).
        private readonly object thinLock = new object();
        private double keyThinning;
        public double WorstThinning { get; private set; }

        // How far S blended straight from keys b to c is off S halfway (in
        // the places' error units, 0.2 too far), and how much its widest axis
        // shrinks there (`shrink`, a fraction).
        private float ShapeError(Item item, float[] sb, float[] sc, int i, double middle, out double shrink)
        {
            shrink = 0.0;
            var s = new float[6];
            float[] at = item.shapeAt(middle, s);
            double scale2 = (double)scale * scale;
            int k = 6 * i;
            double t0 = at[0] * scale2, t1 = at[1] * scale2, t2 = at[2] * scale2, t3 = at[3] * scale2, t4 = at[4] * scale2, t5 = at[5] * scale2;
            double b0 = 0.5 * (sb[k] + sc[k]), b1 = 0.5 * (sb[k + 1] + sc[k + 1]), b2 = 0.5 * (sb[k + 2] + sc[k + 2]);
            double b3 = 0.5 * (sb[k + 3] + sc[k + 3]), b4 = 0.5 * (sb[k + 4] + sc[k + 4]), b5 = 0.5 * (sb[k + 5] + sc[k + 5]);
            double trueWide = LargestEigen(t0, t1, t2, t3, t4, t5), blendWide = LargestEigen(b0, b1, b2, b3, b4, b5);
            if (!(trueWide > 0.0)) return 0f;
            // (axes are square roots of S's eigenvalues)
            shrink = Math.Max(0.0, 1.0 - Math.Sqrt(Math.Max(blendWide, 0.0) / trueWide));
            // How far off its radius is in the worst direction, as a fraction
            // of the true radius there: the blend's S against the true S (the
            // eigenvalues of L^-1 Sb L^-T, St = L L^T). A thin axis doubled
            // shows edge-on as much as the widest halved. (Both with axes
            // under a twentieth of the widest counted as a twentieth, so a
            // flat glow's thickness isn't judged to the hair.)
            double floor = 0.0025 * trueWide;
            t0 += floor; t1 += floor; t2 += floor; b0 += floor; b1 += floor; b2 += floor;
            // (Cholesky of the true S: xx yy zz xy xz yz = t0 t1 t2 t3 t4 t5)
            double l00 = Math.Sqrt(t0), l10 = t3 / l00, l20 = t4 / l00;
            double l11 = Math.Sqrt(Math.Max(t1 - l10 * l10, 1e-30)), l21 = (t5 - l20 * l10) / l11;
            double l22 = Math.Sqrt(Math.Max(t2 - l20 * l20 - l21 * l21, 1e-30));
            // (its inverse, lower triangular)
            double i00 = 1.0 / l00, i11 = 1.0 / l11, i22 = 1.0 / l22;
            double i10 = -l10 * i00 * i11, i21 = -l21 * i11 * i22, i20 = -(l20 * i00 + l21 * i10) * i22;
            // (rows of Linv times Sb, then times Linv^T)
            double r0x = i00 * b0, r0y = i00 * b3, r0z = i00 * b4;
            double r1x = i10 * b0 + i11 * b3, r1y = i10 * b3 + i11 * b1, r1z = i10 * b4 + i11 * b5;
            double r2x = i20 * b0 + i21 * b3 + i22 * b4, r2y = i20 * b3 + i21 * b1 + i22 * b5, r2z = i20 * b4 + i21 * b5 + i22 * b2;
            double m00 = r0x * i00;
            double m11 = r1x * i10 + r1y * i11;
            double m22 = r2x * i20 + r2y * i21 + r2z * i22;
            double m01 = r0x * i10 + r0y * i11;
            double m02 = r0x * i20 + r0y * i21 + r0z * i22;
            double m12 = r1x * i20 + r1y * i21 + r1z * i22;
            double most = LargestEigen(m00, m11, m22, m01, m02, m12);
            double least = (m00 + m11 + m22) - most - MiddleEigen(m00, m11, m22, m01, m02, m12);
            double off = Math.Max(Math.Sqrt(Math.Max(most, 0.0)) - 1.0, 1.0 - Math.Sqrt(Math.Max(least, 0.0)));
            return (float)(2.0 * Math.Max(shrink, off));
        }

        // The middle eigenvalue of the same (as LargestEigen, the next root).
        private static double MiddleEigen(double a, double b, double c, double d, double e, double f)
        {
            double p1 = d * d + e * e + f * f;
            if (p1 <= 1e-30 * (a * a + b * b + c * c))
            {
                double hi = Math.Max(a, Math.Max(b, c)), lo = Math.Min(a, Math.Min(b, c));
                return a + b + c - hi - lo;
            }
            double q = (a + b + c) / 3.0;
            double p2 = (a - q) * (a - q) + (b - q) * (b - q) + (c - q) * (c - q) + 2.0 * p1;
            double p = Math.Sqrt(p2 / 6.0);
            if (!(p > 0.0)) return q;
            double ba = (a - q) / p, bb = (b - q) / p, bc = (c - q) / p, bd = d / p, be = e / p, bf = f / p;
            double det = ba * (bb * bc - bf * bf) - bd * (bd * bc - bf * be) + be * (bd * bf - bb * be);
            double r = Math.Max(-1.0, Math.Min(1.0, 0.5 * det));
            double phi = Math.Acos(r) / 3.0;
            double largest = q + 2.0 * p * Math.Cos(phi), smallest = q + 2.0 * p * Math.Cos(phi + 2.0 * Math.PI / 3.0);
            return 3.0 * q - largest - smallest;
        }

        // The largest eigenvalue of the symmetric 3 x 3 with diagonal a, b, c
        // and xy d, xz e, yz f (closed form, by the angle of its deviator).
        private static double LargestEigen(double a, double b, double c, double d, double e, double f)
        {
            double p1 = d * d + e * e + f * f;
            if (p1 <= 1e-30 * (a * a + b * b + c * c)) return Math.Max(a, Math.Max(b, c));
            double q = (a + b + c) / 3.0;
            double p2 = (a - q) * (a - q) + (b - q) * (b - q) + (c - q) * (c - q) + 2.0 * p1;
            double p = Math.Sqrt(p2 / 6.0);
            if (!(p > 0.0)) return q;
            double ba = (a - q) / p, bb = (b - q) / p, bc = (c - q) / p, bd = d / p, be = e / p, bf = f / p;
            double det = ba * (bb * bc - bf * bf) - bd * (bd * bc - bf * be) + be * (bd * bf - bb * be);
            double r = Math.Max(-1.0, Math.Min(1.0, 0.5 * det));
            return q + 2.0 * p * Math.Cos(Math.Acos(r) / 3.0);
        }
    }
}
