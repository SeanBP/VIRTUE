using System;
using System.Collections.Generic;
using UnityEngine;

namespace VirtueCore.Models
{
    // The loaded model file's length unit and scale, for the things drawn
    // alongside it: the grids are spaced in its unit (a 1 au and a 5 au grid
    // for a model in au) and the figures (people for scale) are a real
    // person's size at its scale. A model file whose header gives neither
    // takes the loaded event file's; with neither file giving them (and
    // before any file), it's metres at full size.
    public static class ModelScale
    {
        // Unity units per one of the file's length units (the unit times
        // the header's scale), and per real metre (the header's scale).
        public static float PerUnit { get; private set; } = 1f;
        public static float PerMetre { get; private set; } = 1f;
        // The unit's name as the file gives it ("m", "au", ...).
        public static string Unit { get; private set; } = "m";

        public static event Action Changed;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            PerUnit = PerMetre = 1f;
            Unit = "m";
            Changed = null;
            model = events = playing = default;
            scaled.Clear();
        }

        // Where they come from: the model file, if its header gives a length
        // unit or a scale; if not, the event file, if its header does; if
        // neither, metres at full size.
        private struct Source { public bool given; public float perUnit; public string unit; }
        private static Source model, events;

        // Called once a model file is read: `perUnit` is the scale the model
        // is built at (Unity units per file unit), `unit` its length unit,
        // `given` whether its header sets either. Also with given false
        // when the model is cleared.
        public static void FromModel(float perUnit, string unit, bool given)
        {
            model = new Source { given = given, perUnit = perUnit, unit = unit };
            Resolve();
        }

        // Likewise once an event file is read (perUnit: Unity units per
        // event-file unit).
        public static void FromEvents(float perUnit, string unit, bool given)
        {
            events = new Source { given = given, perUnit = perUnit, unit = unit };
            Resolve();
        }

        // The playing event's, when it has units or a scale of its own (a
        // scene event's "units" / "scale"): over both files' while it plays.
        // given false: none (the files' again).
        private static Source playing;

        public static void FromPlayingEvent(float perUnit, string unit, bool given)
        {
            playing = new Source { given = given, perUnit = perUnit, unit = unit };
            Resolve();
        }

        private static void Resolve()
        {
            if (playing.given) Set(playing.perUnit, playing.unit);
            else if (model.given) Set(model.perUnit, model.unit);
            else if (events.given) Set(events.perUnit, events.unit);
            else Set(1f, "m");
        }

        private static void Set(float perUnit, string unit)
        {
            string name = string.IsNullOrWhiteSpace(unit) ? "m" : unit.Trim();
            float perMetre = perUnit;
            if (VirtueCore.Events.EventHeaderMath.TryLengthUnitToMetres(name, out double metres) && metres > 0)
                perMetre = (float)(perUnit / metres);
            if (!(perUnit > 0f) || float.IsInfinity(perUnit)) return;
            if (perUnit == PerUnit && perMetre == PerMetre && name == Unit) return;
            PerUnit = perUnit;
            PerMetre = perMetre;
            Unit = name;
            Rescale();
            Changed?.Invoke();
        }

        // ---- Objects sized in real metres (the figures) ----
        // Each keeps the place and size it was given, both scaled by
        // PerMetre about the model's origin (its parent's origin).
        private struct Original { public Vector3 position, scale; }
        private static readonly Dictionary<Transform, Original> scaled = new Dictionary<Transform, Original>();

        public static void ScaleInMetres(Transform t)
        {
            if (t == null || scaled.ContainsKey(t)) return;
            scaled[t] = new Original { position = t.localPosition, scale = t.localScale };
            Apply(t, scaled[t]);
        }

        private static void Rescale()
        {
            var gone = new List<Transform>();
            foreach (var kv in scaled)
            {
                if (kv.Key == null) gone.Add(kv.Key);
                else Apply(kv.Key, kv.Value);
            }
            foreach (Transform t in gone) scaled.Remove(t);
        }

        private static void Apply(Transform t, Original o)
        {
            t.localPosition = o.position * PerMetre;
            t.localScale = o.scale * PerMetre;
        }

        // A grid button's caption: "Show 1m Grid" (metres and their
        // multiples run on, as the buttons always had them), "Hide 5 au Grid".
        public static string GridCaption(bool shown, int spacing) => GridCaption(shown, (double)spacing);

        public static string GridCaption(bool shown, double spacing)
        {
            string unit = Unit.Length <= 2 && Unit.EndsWith("m") ? Unit : " " + Unit;
            return (shown ? "Hide " : "Show ") + Number(spacing) + unit + " Grid";
        }

        // A grid's spacing as text: "1", "20", "0.5", "1e-6".
        private static string Number(double x)
        {
            double a = Math.Abs(x);
            if (a >= 1e-4 && a < 1e7)
                return x.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
            return x.ToString("0.#e0", System.Globalization.CultureInfo.InvariantCulture);
        }

        // A round number of the file's length units (1, 2 or 5 times a power
        // of ten) nearest `unity` Unity units at the model's scale: the
        // grids' spacing, so they fill about the same room whatever the unit.
        public static double RoundUnits(float unity)
        {
            double want = unity / (double)PerUnit;
            if (!(want > 0) || double.IsInfinity(want)) return 1.0;
            double p = Math.Pow(10, Math.Floor(Math.Log10(want)));
            double best = p, err = double.MaxValue;
            foreach (double m in new[] { 1.0, 2.0, 5.0, 10.0 })
            {
                double e = Math.Abs(Math.Log(m * p / want));
                if (e < err) { err = e; best = m * p; }
            }
            return best;
        }
    }
}
