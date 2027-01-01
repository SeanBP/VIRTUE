using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace VirtueCore.Shared
{
    // Formulas in text (text objects, labels, HUD text): "{formula}" is
    // replaced by its value --
    //   {formula}     a short general form: up to 6 significant digits,
    //                 trailing zeros dropped, scientific (1.2E-5) below 1e-4
    //                 or from 1e6 up;
    //   {formula:N}   N decimals;
    //   {formula:eN}  scientific with N decimals ("1.0E2", as the old color
    //                 bar's labels);
    //   {{ and }}     literal braces.
    // SceneFormat writes each formula out (functions, params) and keeps the
    // text as pieces; a text whose formulas use t is worked out each frame
    // (EventHud), any other once, at load.
    public sealed class TextFormula
    {
        private readonly List<string> literal = new List<string>();      // (before each formula, and after the last)
        private readonly List<Func<double, double>> formulas = new List<Func<double, double>>();
        private readonly List<string> formats = new List<string>();

        public bool HasFormulas => formulas.Count > 0;

        // The text split into literal pieces and formulas, each formula's
        // text handed to compile (null: none in it). FormatException for
        // unmatched braces or a bad format.
        public static List<object> Split(string text, string where)
        {
            var parts = new List<object>();   // (strings, and string[2] {formula, format})
            var sb = new StringBuilder();
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '{' && i + 1 < text.Length && text[i + 1] == '{') { sb.Append('{'); i++; continue; }
                if (c == '}' && i + 1 < text.Length && text[i + 1] == '}') { sb.Append('}'); i++; continue; }
                if (c == '}') throw new FormatException(where + ": a \"}\" without its \"{\" (write }} for a brace)");
                if (c != '{') { sb.Append(c); continue; }
                int depth = 0, end = -1;
                for (int j = i + 1; j < text.Length; j++)
                {
                    if (text[j] == '(' || text[j] == '[') depth++;
                    else if (text[j] == ')' || text[j] == ']') depth--;
                    else if (text[j] == '}' && depth <= 0) { end = j; break; }
                }
                if (end < 0) throw new FormatException(where + ": a \"{\" without its \"}\" (write {{ for a brace)");
                string inner = text.Substring(i + 1, end - i - 1);
                string format = "";
                // (":N" or ":eN" at the end is the format; another ":" is the formula's own, a ? b : c)
                int colon = inner.LastIndexOf(':');
                if (colon >= 0 && ValidFormat(inner.Substring(colon + 1).Trim()))
                {
                    format = inner.Substring(colon + 1).Trim();
                    inner = inner.Substring(0, colon);
                }
                if (inner.Trim().Length == 0) throw new FormatException(where + ": \"{}\" holds no formula");
                parts.Add(sb.ToString());
                sb.Clear();
                parts.Add(new[] { inner.Trim(), format });
                i = end;
            }
            parts.Add(sb.ToString());
            return parts;
        }

        private static bool ValidFormat(string f)
        {
            if (f.Length == 0) return false;
            int from = f[0] == 'e' || f[0] == 'E' ? 1 : 0;
            if (from == f.Length) return false;
            for (int k = from; k < f.Length; k++) if (!char.IsDigit(f[k])) return false;
            return int.Parse(f.Substring(from), CultureInfo.InvariantCulture) <= 15;
        }

        // From Split's pieces with each formula already written out (a
        // formula of t at most), compiled once.
        public static TextFormula FromParts(List<object> parts)
        {
            var tf = new TextFormula();
            foreach (object p in parts)
            {
                if (p is string s) { tf.literal.Add(s); continue; }
                string formula, format;
                if (p is string[] f) { formula = f[0]; format = f[1]; }
                else if (p is List<object> l && l.Count == 2) { formula = l[0] as string; format = l[1] as string ?? ""; }
                else continue;
                if (tf.literal.Count == tf.formulas.Count) tf.literal.Add("");   // (two formulas in a row)
                tf.formulas.Add(VirtueCore.Events.PathExpression.Compile(formula ?? "0", new Dictionary<string, double>()));
                tf.formats.Add(format);
            }
            if (tf.literal.Count == tf.formulas.Count) tf.literal.Add("");
            return tf;
        }

        // FromParts' pieces as one string array, for the readers' classes
        // (a label's "name_parts"): literal, then formula, format, literal
        // for each formula.
        public static string[] Flat(List<object> parts)
        {
            var flat = new List<string>();
            foreach (object p in parts)
            {
                string formula, format;
                if (p is string s)
                {
                    if (flat.Count % 3 == 1) flat[flat.Count - 1] += s; else flat.Add(s);
                    continue;
                }
                if (p is string[] f) { formula = f[0]; format = f[1]; }
                else if (p is List<object> l && l.Count == 2) { formula = l[0] as string; format = l[1] as string ?? ""; }
                else continue;
                if (flat.Count % 3 != 1) flat.Add("");   // (the literal before it)
                flat.Add(formula ?? "0");
                flat.Add(format ?? "");
            }
            if (flat.Count % 3 != 1) flat.Add("");
            return flat.ToArray();
        }

        // From Flat's array (null when it holds no formula).
        public static TextFormula FromFlat(string[] flat)
        {
            if (flat == null || flat.Length < 4) return null;
            var parts = new List<object> { flat[0] };
            for (int i = 1; i + 2 < flat.Length; i += 3)
            {
                parts.Add(new[] { flat[i], flat[i + 1] });
                parts.Add(flat[i + 2]);
            }
            return FromParts(parts);
        }

        public string At(double t)
        {
            if (formulas.Count == 0) return literal.Count > 0 ? literal[0] : "";
            var sb = new StringBuilder();
            for (int i = 0; i < formulas.Count; i++)
            {
                sb.Append(literal[i]);
                sb.Append(Format(formulas[i](t), formats[i]));
            }
            sb.Append(literal[formulas.Count]);
            return sb.ToString();
        }

        public static string Format(double v, string format)
        {
            if (double.IsNaN(v)) return "NaN";
            if (double.IsInfinity(v)) return v > 0 ? "∞" : "-∞";
            var inv = CultureInfo.InvariantCulture;
            if (format.Length > 0 && (format[0] == 'e' || format[0] == 'E'))
            {
                int n = int.Parse(format.Substring(1), inv);
                return v.ToString((n > 0 ? "0." + new string('0', n) : "0") + "E0", inv);
            }
            if (format.Length > 0)
            {
                int n = int.Parse(format, inv);
                string s = v.ToString("F" + n, inv);
                return s.StartsWith("-") && double.Parse(s, inv) == 0 ? s.Substring(1) : s;   // (no "-0")
            }
            double a = Math.Abs(v);
            if (a == 0) return "0";
            if (a < 1e-4 || a >= 1e6) return v.ToString("0.#####E0", inv);
            double rounded = double.Parse(v.ToString("G6", inv), inv);
            return rounded.ToString("0.##########", inv);
        }
    }
}
