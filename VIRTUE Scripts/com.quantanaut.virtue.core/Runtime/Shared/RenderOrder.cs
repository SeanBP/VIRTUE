using UnityEngine;

namespace VirtueCore.Shared
{
    // Central render-queue layout shared by model and event geometry.
    //
    // Detector components get per-component queues (count - index) so they
    // draw in a stable, file-defined order. Those queues are clamped into
    // [DetectorQueueMin, DetectorQueueMax], which sits entirely below the
    // built-in Transparent queue (3000) -- so however many components a model
    // has, and whatever index values it uses, a detector part can never reach
    // the event band.
    //
    // Every event object (hits, blocks, clusters, jets, particles, tracks)
    // uses EventQueue (ordered within it by EventSortingOrder, below),
    // which is above both the detector band and the default
    // Transparent queue (TriLib-loaded FBX detectors, wireframe lines, grid,
    // name tags), so events are always drawn after -- i.e. on top of --
    // detector geometry.
    //
    // Once a model is built (ModelGeometry.MoveToTransparentBand), every
    // part goes into one transparent queue, DetectorTransparentQueue, and
    // its file order moves into Renderer.sortingOrder instead
    // (DetectorSortingOrder). Unity sorts objects that share a queue by
    // distance only above 2500 -- back to front there, front to back at or
    // below it (the "opaque" range), where see-through parts on a shared
    // layer drew far parts over near ones. With the order in sortingOrder
    // (room for 65536 values, unlike the 499 transparent queues), parts
    // with different indices keep a strict order -- nested parts never swap
    // -- while parts given the same index sort back to front by distance,
    // the nearest on top (e.g. FASER's line of stations). Sorting orders
    // are negative, so detector parts still draw before everything at the
    // default 0 (events, lines, grid, name tags).
    public static class RenderOrder
    {
        public const int DetectorQueueMin = 1;
        public const int DetectorQueueMax = 2999;
        public const int TransparentBandMin = 2501;
        public const int EventQueue = 3500;

        public static int DetectorQueue(int requested)
        {
            return Mathf.Clamp(requested, DetectorQueueMin, DetectorQueueMax);
        }

        public const int DetectorTransparentQueue = DetectorQueueMax;

        // The sorting order for the rank-th (from 0, drawn first) of
        // `distinct` different part queues in a model: -distinct .. -1.
        public static int DetectorSortingOrder(int rank, int distinct)
        {
            return Mathf.Clamp(rank - distinct, short.MinValue, -1);
        }

        // Event objects get a fixed draw order too, rather than Unity's
        // back-to-front sort by each object's centre: long tracks and large
        // see-through boxes overlap, so a small camera move used to swap
        // which drew on top (flicker in STAR's forward region). The order
        // is by kind -- big shapes first (furthest back), small bright ones
        // last (on top) -- then by position in the file. All sorting orders
        // here are >= 0, so events still draw after every detector part.
        // Objects past the end of their kind's band share its last value
        // and sort by distance among themselves.
        public enum EventKind { Block = 0, Cluster = 1, Jet = 2, Track = 3, Particle = 4, Hit = 5 }

        public const int EventBandSize = 5000;   // 6 bands: 0 .. 29999, inside short.MaxValue

        public static int EventSortingOrder(EventKind kind, int index)
        {
            return (int)kind * EventBandSize + Mathf.Clamp(index, 0, EventBandSize - 1);
        }
    }
}
