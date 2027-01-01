using System;
using System.Collections.Generic;
using System.Text;

namespace VirtueCore.Shared
{
    // Tag expressions (event references, a tour scene's objects.show and
    // objects.outline): tags (include paths too, "Beam/Magnet") joined by
    // && (and), || (or), ! (not) and parentheses; "*" is everything.
    // //&, //|, //!, //( and //) write those characters in a tag ("//" before
    // anything else is a reference's own escape, kept). "!" and "(" are
    // operators where a tag may start, ")" where a group is open; elsewhere
    // they are part of the tag.
    //
    // Read at load into postfix form; Encode keeps it in a reference list as
    // one string (Marker first), which EventLabels and PartLookup work out.
    public static class TagExpression
    {
        public const char Marker = '\u0003';
        private const char Sep = '\u0004';

        // Postfix: atoms ("a" + reference) and operators "&", "|", "!".
        public static List<string> Parse(string text, string where)
        {
            var output = new List<string>();
            var ops = new Stack<string>();
            int depth = 0;
            bool expectOperand = true;
            int i = 0;
            string s = text ?? "";
            int Prec(string op) => op == "!" ? 3 : op == "&" ? 2 : op == "|" ? 1 : 0;
            void Pop(string op)
            {
                // (! is right-associative: a new ! never pops one)
                while (ops.Count > 0 && ops.Peek() != "(" && (op != "!" && Prec(ops.Peek()) >= Prec(op)))
                    output.Add(ops.Pop());
            }
            while (i < s.Length)
            {
                char c = s[i];
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if (expectOperand)
                {
                    if (c == '!') { ops.Push("!"); i++; continue; }
                    if (c == '(') { ops.Push("("); depth++; i++; continue; }
                    // A tag: up to an operator.
                    var sb = new StringBuilder();
                    while (i < s.Length)
                    {
                        char d = s[i];
                        if (d == '/' && i + 2 < s.Length && s[i + 1] == '/' && "&|!()".IndexOf(s[i + 2]) >= 0)
                        {
                            sb.Append(s[i + 2]);
                            i += 3;
                            continue;
                        }
                        if (d == '/' && i + 1 < s.Length && s[i + 1] == '/') { sb.Append("//"); i += 2; continue; }
                        if ((d == '&' || d == '|') && i + 1 < s.Length && s[i + 1] == d) break;
                        if (d == ')' && depth > 0) break;
                        sb.Append(d);
                        i++;
                    }
                    string tag = sb.ToString().Trim();
                    if (tag.Length == 0) throw new FormatException(where + ": \"" + s + "\": a tag is missing" + (i < s.Length ? " before \"" + s.Substring(i, Math.Min(2, s.Length - i)) + "\"" : " at the end"));
                    output.Add("a" + tag);
                    expectOperand = false;
                    continue;
                }
                if (c == ')')
                {
                    while (ops.Count > 0 && ops.Peek() != "(") output.Add(ops.Pop());
                    if (ops.Count == 0) throw new FormatException(where + ": \"" + s + "\": a \")\" without its \"(\"");
                    ops.Pop();
                    depth--;
                    i++;
                    continue;
                }
                if ((c == '&' || c == '|') && i + 1 < s.Length && s[i + 1] == c)
                {
                    string op = c == '&' ? "&" : "|";
                    Pop(op);
                    ops.Push(op);
                    i += 2;
                    expectOperand = true;
                    continue;
                }
                throw new FormatException(where + ": \"" + s + "\": && or || is missing before \"" + s.Substring(i) + "\"");
            }
            if (expectOperand) throw new FormatException(where + ": \"" + s + "\": " + (output.Count == 0 && ops.Count == 0 ? "empty" : "a tag is missing at the end"));
            while (ops.Count > 0)
            {
                string op = ops.Pop();
                if (op == "(") throw new FormatException(where + ": \"" + s + "\": a \"(\" without its \")\"");
                output.Add(op);
            }
            return output;
        }

        // The tags, in order.
        public static List<string> Atoms(List<string> postfix)
        {
            var o = new List<string>();
            foreach (string p in postfix) if (p[0] == 'a') o.Add(p.Substring(1));
            return o;
        }

        // Atoms not under a "!" (those that pick things).
        public static List<string> PositiveAtoms(List<string> postfix)
        {
            // (each item: its atoms and whether it is negated an odd number of times)
            var st = new Stack<List<(string atom, bool neg)>>();
            foreach (string p in postfix)
            {
                if (p[0] == 'a') st.Push(new List<(string, bool)> { (p.Substring(1), false) });
                else if (p == "n") st.Push(new List<(string, bool)>());
                else if (p == "!") st.Push(st.Pop().ConvertAll(x => (x.atom, !x.neg)));
                else { var b = st.Pop(); var a = st.Pop(); a.AddRange(b); st.Push(a); }
            }
            var o = new List<string>();
            if (st.Count == 1) foreach (var x in st.Pop()) if (!x.neg) o.Add(x.atom);
            return o;
        }

        // Only tags joined by ||: as a plain list of them.
        public static bool IsPlainOr(List<string> postfix)
        {
            foreach (string p in postfix) if (p == "&" || p == "!") return false;
            return true;
        }

        // Atoms mapped (null: dropped, as a reference naming nothing here --
        // it then picks nothing), kept as one string.
        public static string Encode(List<string> postfix, Func<string, string> map)
        {
            var sb = new StringBuilder();
            sb.Append(Marker);
            foreach (string p in postfix)
            {
                if (sb.Length > 1) sb.Append(Sep);
                if (p[0] == 'a')
                {
                    string m = map(p.Substring(1));
                    sb.Append(m == null ? "n" : "a" + m);
                }
                else sb.Append(p);
            }
            return sb.ToString();
        }

        public static bool IsEncoded(string r) => r != null && r.Length > 0 && r[0] == Marker;

        public static string[] Decode(string r) => r.Substring(1).Split(Sep);

        // Works one out: atom gives a value, and/or/not combine them.
        public static T Eval<T>(string[] postfix, Func<string, T> atom, Func<T, T, T> and, Func<T, T, T> or, Func<T, T> not, T none)
        {
            var st = new Stack<T>();
            foreach (string p in postfix)
            {
                if (p.Length == 0) continue;
                switch (p[0])
                {
                    case 'a': st.Push(atom(p.Substring(1))); break;
                    case 'n': st.Push(none); break;
                    case '!': st.Push(not(st.Pop())); break;
                    case '&': { T b = st.Pop(), a = st.Pop(); st.Push(and(a, b)); break; }
                    case '|': { T b = st.Pop(), a = st.Pop(); st.Push(or(a, b)); break; }
                }
            }
            return st.Count == 1 ? st.Pop() : none;
        }
    }
}
