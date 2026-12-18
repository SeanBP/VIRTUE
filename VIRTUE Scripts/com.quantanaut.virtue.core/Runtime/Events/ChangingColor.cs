using System;
using UnityEngine;

namespace VirtueCore.Events
{
    // An event object's colour whose channels are formulas of t (see
    // EventObject.colorAt), worked out once per time however many pieces
    // share it (a track's segments).
    public sealed class ColorFormula
    {
        private readonly Func<double, double>[] at;
        private readonly float[] fixedRgba;
        private double lastT = double.NaN;
        private Color last;

        public ColorFormula(Func<double, double>[] at, float[] rgba)
        {
            this.at = at;
            fixedRgba = rgba != null && rgba.Length >= 4 ? rgba : new float[] { 1f, 1f, 1f, 1f };
        }

        public static ColorFormula For(EventObject o, float[] rgba) =>
            o?.colorAt == null ? null : new ColorFormula(o.colorAt, rgba);

        public Color At(double t)
        {
            if (t == lastT) return last;
            lastT = t;
            float Channel(int k)
            {
                Func<double, double> f = k < at.Length ? at[k] : null;
                if (f == null) return fixedRgba[k];
                double v = f(t);
                return !(v > 0.0) ? 0f : v >= 1.0 ? 1f : (float)v;
            }
            last = new Color(Channel(0), Channel(1), Channel(2), Channel(3));
            return last;
        }
    }

    // On an event object whose colour changes: EventPlayback sets it each
    // frame the object shows, from the event's clock. A LineRenderer (track
    // or line) takes it as its vertex colour; anything else as its
    // material's _Color, through a property block.
    public sealed class ChangingColor : MonoBehaviour
    {
        public ColorFormula formula;
        // Before its start a formula is read at its start, after its end at
        // its end (formulas need not hold outside an object's time).
        public float start = float.NegativeInfinity, end = float.PositiveInfinity;

        private Renderer target;
        private LineRenderer line;
        private static MaterialPropertyBlock block;

        public static void Add(GameObject go, ColorFormula formula, float start = float.NegativeInfinity, float end = float.NaN)
        {
            if (go == null || formula == null) return;
            var c = go.AddComponent<ChangingColor>();
            c.formula = formula;
            c.start = start;
            c.end = float.IsNaN(end) ? float.PositiveInfinity : end;
        }

        public void Apply(float t)
        {
            if (formula == null) return;
            if (target == null)
            {
                target = GetComponent<Renderer>();
                line = target as LineRenderer;
                if (target == null) return;
            }
            Color c = formula.At(Mathf.Clamp(t, start, end));
            if (line != null)
            {
                line.startColor = c;
                line.endColor = c;
                return;
            }
            block ??= new MaterialPropertyBlock();
            target.GetPropertyBlock(block);   // (keeping what else it holds: a glow's size, GlowGrowth)
            block.SetColor("_Color", c);
            target.SetPropertyBlock(block);
        }
    }
}
