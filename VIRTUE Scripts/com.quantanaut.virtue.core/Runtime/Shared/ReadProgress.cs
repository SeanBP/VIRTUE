using System;
using System.Diagnostics;
using System.Threading;

namespace VirtueCore.Shared
{
    // How far a file read on a worker thread has got (0..1), for the loading
    // bar to show while it waits: the reader (EventFile.FromJson) marks its
    // steps with Step(from, to), and the long ones report how far into the
    // step they are -- the JSON parse by its place in the text (MiniJson),
    // the paths' compiling by items done (Items/Done). A step with nothing
    // to report creeps toward its end over the time it's expected to take,
    // never quite reaching it. The waiting coroutine reads Value each frame.
    // One per read; Current is the read on this thread (null: none).
    public sealed class ReadProgress
    {
        [ThreadStatic] private static ReadProgress current;
        public static ReadProgress Current => current;

        // (written on the worker, read on the main thread: locked)
        private float value, from, to = 1f;
        private double expect;
        private long stepStart;
        // The text whose parse reports into the step (the file's top-level
        // parse; an include's own parse doesn't).
        private string text;
        private readonly Stopwatch clock = Stopwatch.StartNew();

        public float Value
        {
            get
            {
                lock (this)
                {
                    if (expect <= 0.0) return value;
                    // (90% of the way at most, 60% of that by the expected time)
                    double s = (clock.ElapsedTicks - stepStart) / (double)Stopwatch.Frequency;
                    float creep = from + (to - from) * (float)(0.9 * (1.0 - Math.Exp(-s / expect)));
                    return Math.Max(value, creep);
                }
            }
        }

        // Seconds since the read began.
        public double Seconds => clock.Elapsed.TotalSeconds;

        // Runs read on this thread with this progress as Current.
        public T Run<T>(Func<T> read)
        {
            ReadProgress before = current;
            current = this;
            try { return read(); }
            finally { current = before; }
        }

        // The next step covers from..to of the read; expectSeconds > 0: it
        // creeps on over that long; parsing: the text whose parse reports.
        public void Step(float from, float to, double expectSeconds = 0.0, string parsing = null)
        {
            lock (this)
            {
                float reached = Value;
                this.from = Math.Max(from, reached);
                this.to = Math.Max(to, this.from);
                value = this.from;
                expect = expectSeconds;
                stepStart = clock.ElapsedTicks;
                text = parsing;
                items = 0;
            }
        }

        // How far into the current step (0..1); never moves back.
        public void Within(double f)
        {
            lock (this)
            {
                float v = from + (to - from) * (float)Math.Max(0.0, Math.Min(1.0, f));
                if (v > value) value = v;
            }
        }

        // A step of count items, read on any threads: each reports what it
        // has done with Done.
        private int items, itemsDone;
        public void Items(int count) { lock (this) { items = count; itemsDone = 0; expect = 0.0; } }
        public void Done(int n)
        {
            int total = items;
            if (total <= 0) return;
            Within((double)Interlocked.Add(ref itemsDone, n) / total);
        }

        // From a parse of `parsed`, at character pos: counts only for the
        // step's own text.
        internal static void Parsing(string parsed, int pos)
        {
            ReadProgress p = current;
            if (p != null && ReferenceEquals(p.text, parsed) && parsed.Length > 0) p.Within((double)pos / parsed.Length);
        }
    }
}
