using System;
using System.Collections.Generic;
using UnityEngine;

namespace VirtueCore.Events
{
    // The values of an event object's fields that are formulas of t
    // (EventObject.formulas): each number its formula's value, or without
    // one the field's own (its value at the start).
    public static class FormulaValues
    {
        public static bool Has(EventObject o, string key) =>
            o?.formulas != null && o.formulas.ContainsKey(key);

        public static bool Any(EventObject o) => o?.formulas != null && o.formulas.Count > 0;

        public static float At(EventObject o, string key, float value, double t)
        {
            if (o?.formulas == null || !o.formulas.TryGetValue(key, out Func<double, double>[] f) ||
                f.Length == 0 || f[0] == null)
                return value;
            return Finite(f[0](t), value);
        }

        // (into: reused, at least as long as values)
        public static float[] At(EventObject o, string key, float[] values, double t, float[] into)
        {
            if (values == null) return null;
            if (o?.formulas == null || !o.formulas.TryGetValue(key, out Func<double, double>[] f))
                return values;
            for (int k = 0; k < values.Length; k++)
                into[k] = k < f.Length && f[k] != null ? Finite(f[k](t), values[k]) : values[k];
            return into;
        }

        // (a formula giving no number -- 0/0, log of a negative -- keeps the
        // value at the start rather than throwing the object away)
        private static float Finite(double v, float fallback) =>
            double.IsNaN(v) || double.IsInfinity(v) ? fallback : (float)v;
    }

    // On an event object some of whose fields are formulas of t: EventPlayback
    // has it rebuild the object's place and shape each frame it shows, from
    // the event's clock (as ChangingColor sets its colour).
    public sealed class ChangingShape : MonoBehaviour
    {
        public Action<double> apply;
        // Before its start a formula is read at its start, after its end at
        // its end (formulas need not hold outside an object's time).
        public float start = float.NegativeInfinity, end = float.PositiveInfinity;
        private float last = float.NaN;

        public static ChangingShape Add(GameObject go, Action<double> apply, float start, float end)
        {
            if (go == null || apply == null) return null;
            var c = go.AddComponent<ChangingShape>();
            c.apply = apply;
            c.start = float.IsNaN(start) ? float.NegativeInfinity : start;
            c.end = float.IsNaN(end) ? float.PositiveInfinity : end;
            c.Apply(c.start > -1e20f ? c.start : 0f);   // (its shape when it first shows)
            return c;
        }

        public void Apply(float t)
        {
            float at = Mathf.Clamp(t, start, end);
            if (at == last) return;
            last = at;
            apply(at);
        }
    }

    // A glow sprite's size as a multiple of its mesh's (Hidden/VIRTUE/EventGlow
    // _Grow), kept with whatever else its property block holds (ChangingColor's
    // colour).
    public static class GlowGrowth
    {
        private static MaterialPropertyBlock block;
        private static readonly int Grow = Shader.PropertyToID("_Grow");

        public static void Set(Renderer r, float multiple)
        {
            if (r == null) return;
            block ??= new MaterialPropertyBlock();
            r.GetPropertyBlock(block);
            block.SetFloat(Grow, multiple);
            r.SetPropertyBlock(block);
        }
    }
}
