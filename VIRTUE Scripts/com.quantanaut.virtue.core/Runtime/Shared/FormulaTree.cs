using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace VirtueCore.Shared
{
    // Formulas as trees, for what writing functions out as text
    // (SceneFormat.Functions) can't do: values that are lists (a type's
    // field "vertices", a function giving [[0, 1], [1, 2]]), indexed by
    // formulas fixed at load (vertices[face[f][k]]), count(list), and a
    // repeated object's index i. Used by RefinedFormat for a type's members
    // and repeated objects: each formula is read, its names written out from
    // the scopes around it (innermost first), its indexing and counts worked
    // out, and the result written back as plain arithmetic -- a number when
    // nothing in it changes -- for the rest of the reader.
    //
    // Names it doesn't know (t, s, time, position, focus, Math's, and the
    // file's keyframe functions) are left as they are.
    public static class FormulaTree
    {
        public abstract class Node { }
        public sealed class Num : Node { public double v; public Num(double v) { this.v = v; } }
        public sealed class Name : Node { public string n; public Name(string n) { this.n = n; } }
        public sealed class Call : Node { public string n; public List<Node> args; }
        public sealed class Neg : Node { public Node x; }
        public sealed class Bin : Node { public string op; public Node l, r; }
        public sealed class Seq : Node { public List<Node> items; public Seq(List<Node> items) { this.items = items; } }
        public sealed class Index : Node { public Node target, at; }
        // (text that isn't a formula: "#rrggbb")
        public sealed class Str : Node { public string s; public Str(string s) { this.s = s; } }

        // A named value or function, with the library given with it.
        public sealed class Def
        {
            public string name;
            public string[] args = new string[0];
            public Node[] defaults;     // (per argument, null where none; null: none has one)
            public Node body;
            public Scope own;           // (its own library's functions; null: none)
            public bool opaque;         // (keyframes: used by name, left for the reader)
            public bool final;          // (written out already: an argument, a type's field, i)
        }

        public sealed class Scope
        {
            public readonly Dictionary<string, Def> defs = new Dictionary<string, Def>(StringComparer.Ordinal);
            public readonly Scope parent;
            // (one function's arguments or own library: seen only inside it)
            public bool local;
            public Scope(Scope parent) { this.parent = parent; }

            public Def Find(string name) => Find(name, out _);

            public Def Find(string name, out Scope found)
            {
                for (Scope s = this; s != null; s = s.parent)
                    if (s.defs.TryGetValue(name, out Def d)) { found = s; return d; }
                found = null;
                return null;
            }

            // The nearest scope that isn't one function's own.
            public Scope Outside()
            {
                Scope s = this;
                while (s != null && s.local) s = s.parent;
                return s;
            }

            // (a value already written out where it was given)
            public void Set(string name, Node value) => defs[name] = new Def { name = name, body = value, final = true };
        }

        // ------------------------------------------------------------ reading

        // A library's "functions" as a scope over `parent`.
        public static Scope Functions(object functions, Scope parent, string where)
        {
            var scope = new Scope(parent);
            if (functions == null) return scope;
            var d = functions as Dictionary<string, object>
                ?? throw new FormatException(where + ": \"functions\" must be an object of \"name(args)\": \"formula\"");
            foreach (var kv in d)
            {
                string sig = kv.Key.Trim();
                string w = where + ": \"" + kv.Key + "\"";
                var def = new Def();
                int open = sig.IndexOf('(');
                if (open < 0) def.name = sig;
                else
                {
                    if (open == 0 || !sig.EndsWith(")")) throw new FormatException(w + " must be name or name(args)");
                    def.name = sig.Substring(0, open).Trim();
                    string inner = sig.Substring(open + 1, sig.Length - open - 2).Trim();
                    if (inner.Length > 0)
                    {
                        string[] parts = inner.Split(',');
                        def.args = new string[parts.Length];
                        for (int k = 0; k < parts.Length; k++)
                        {
                            string p = parts[k].Trim();
                            int eq = p.IndexOf('=');
                            if (eq >= 0)
                            {
                                def.defaults ??= new Node[parts.Length];
                                def.defaults[k] = Parse(p.Substring(eq + 1), w);
                                p = p.Substring(0, eq).Trim();
                            }
                            def.args[k] = p;
                        }
                    }
                }
                object value = kv.Value;
                if (value is Dictionary<string, object> vd && vd.ContainsKey("formula"))
                {
                    foreach (string k in vd.Keys)
                        if (k != "formula" && k != "library" && k != "info") throw new FormatException(w + ": a function is a formula, keyframes {\"keys\"} or {\"formula\", \"library\"} (not \"" + k + "\")");
                    if (vd.TryGetValue("library", out object lv))
                    {
                        var lib = lv as Dictionary<string, object> ?? throw new FormatException(w + ": \"library\" must be an object");
                        foreach (string k in lib.Keys)
                            if (k != "functions") throw new FormatException(w + ": a function's library holds \"functions\" (not \"" + k + "\")");
                        def.own = Functions(lib.TryGetValue("functions", out object lf) ? lf : null, null, w + ", library");
                    }
                    value = vd["formula"];
                }
                if (value is Dictionary<string, object> keys)
                {
                    if (!keys.ContainsKey("keys")) throw new FormatException(w + " must be a number, a formula or keyframes {\"keys\": ...}");
                    def.opaque = true;
                }
                else def.body = FromJson(value, w);
                scope.defs[def.name] = def;
            }
            return scope;
        }

        // A JSON value (a number, a formula, a list of values) as a tree.
        public static Node FromJson(object v, string where)
        {
            if (v is double d) return new Num(d);
            if (v is bool b) return new Num(b ? 1 : 0);
            if (v is string s) return s.TrimStart().StartsWith("#") ? (Node)new Str(s) : Parse(s, where);
            if (v is List<object> l) return new Seq(l.ConvertAll(x => FromJson(x, where)));
            throw new FormatException(where + ": must be a number, a formula or a list of them");
        }

        public static Node Parse(string text, string where)
        {
            var p = new Parser { s = text ?? "", where = where };
            Node n = p.Expr();
            p.Skip();
            if (p.i < p.s.Length) throw new FormatException(where + ": \"" + text + "\": unexpected \"" + p.s.Substring(p.i) + "\"");
            return n;
        }

        private sealed class Parser
        {
            public string s, where;
            public int i;

            public void Skip() { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }
            private bool At(char c) { Skip(); return i < s.Length && s[i] == c; }
            private FormatException Bad(string what) => new FormatException(where + ": \"" + s + "\": " + what);

            public Node Expr()
            {
                Node l = Term();
                while (true)
                {
                    Skip();
                    if (i < s.Length && (s[i] == '+' || s[i] == '-'))
                    {
                        string op = s[i++].ToString();
                        l = new Bin { op = op, l = l, r = Term() };
                    }
                    else return l;
                }
            }

            private Node Term()
            {
                Node l = Unary();
                while (true)
                {
                    Skip();
                    if (i < s.Length && (s[i] == '/' || (s[i] == '*' && !(i + 1 < s.Length && s[i + 1] == '*'))))
                    {
                        string op = s[i++].ToString();
                        l = new Bin { op = op, l = l, r = Unary() };
                    }
                    else return l;
                }
            }

            private Node Unary()
            {
                Skip();
                if (i < s.Length && s[i] == '-') { i++; return new Neg { x = Unary() }; }
                if (i < s.Length && s[i] == '+') { i++; return Unary(); }
                Node b = Postfix();
                Skip();
                if (i + 1 < s.Length && s[i] == '*' && s[i + 1] == '*')
                {
                    i += 2;
                    return new Bin { op = "**", l = b, r = Unary() };
                }
                return b;
            }

            private Node Postfix()
            {
                Node n = Primary();
                while (At('['))
                {
                    i++;
                    Node at = Expr();
                    if (!At(']')) throw Bad("a \"]\" is missing");
                    i++;
                    n = new Index { target = n, at = at };
                }
                return n;
            }

            private Node Primary()
            {
                Skip();
                if (i >= s.Length) throw Bad("something is missing at the end");
                char c = s[i];
                if (c == '(')
                {
                    i++;
                    Node n = Expr();
                    if (!At(')')) throw Bad("a \")\" is missing");
                    i++;
                    return n;
                }
                if (c == '[')
                {
                    i++;
                    var items = new List<Node>();
                    if (At(']')) { i++; return new Seq(items); }
                    while (true)
                    {
                        items.Add(Expr());
                        if (At(',')) { i++; continue; }
                        if (At(']')) { i++; return new Seq(items); }
                        throw Bad("a \"]\" is missing");
                    }
                }
                if (char.IsDigit(c) || c == '.')
                {
                    int start = i;
                    while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.')) i++;
                    if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
                    {
                        int j = i + 1;
                        if (j < s.Length && (s[j] == '+' || s[j] == '-')) j++;
                        if (j < s.Length && char.IsDigit(s[j]))
                        {
                            i = j;
                            while (i < s.Length && char.IsDigit(s[i])) i++;
                        }
                    }
                    if (!double.TryParse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
                        throw Bad("\"" + s.Substring(start, i - start) + "\" isn't a number");
                    return new Num(v);
                }
                if (char.IsLetter(c) || c == '_')
                {
                    int start = i;
                    while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_' || s[i] == '.')) i++;
                    string name = s.Substring(start, i - start);
                    if (At('('))
                    {
                        i++;
                        var args = new List<Node>();
                        if (At(')')) { i++; return new Call { n = name, args = args }; }
                        while (true)
                        {
                            args.Add(Expr());
                            if (At(',')) { i++; continue; }
                            if (At(')')) { i++; return new Call { n = name, args = args }; }
                            throw Bad("a \")\" is missing");
                        }
                    }
                    return new Name(name);
                }
                throw Bad("unexpected \"" + c + "\"");
            }
        }

        // ---------------------------------------------------------- expanding

        private const int MaxDepth = 64;

        // A tree with the scopes' names written out, its lists indexed and
        // counted. `where` names the place, for messages.
        public static Node Expand(Node n, Scope scope, string where) => Expand(n, scope, where, 0, null);

        private static Node Expand(Node n, Scope scope, string where, int depth, List<string> calling)
        {
            if (depth > MaxDepth) throw new FormatException(where + ": functions nested too deep (does one use itself?)");
            switch (n)
            {
                case Num _: case Str _: return n;
                case Name nm:
                {
                    Scope found = null;
                    Def d = scope?.Find(nm.n, out found);
                    if (d == null || d.opaque) return n;
                    // (a function named without its arguments: its defaults)
                    return Apply(d, d.args.Length > 0 ? new List<Node>() : null, scope, found, where, depth, calling);
                }
                case Call c:
                {
                    if (c.n == "count")
                    {
                        if (c.args.Count != 1) throw new FormatException(where + ": count takes one list");
                        Node a = Expand(c.args[0], scope, where, depth + 1, calling);
                        if (a is Seq sq) return new Num(sq.items.Count);
                        throw new FormatException(where + ": count needs a list (count(" + Print(c.args[0]) + "))");
                    }
                    Scope found = null;
                    Def d = scope?.Find(c.n, out found);
                    var args = c.args.ConvertAll(x => Expand(x, scope, where, depth + 1, calling));
                    if (d == null || d.opaque) return Same(args, c.args) ? c : new Call { n = c.n, args = args };
                    return Apply(d, args, scope, found, where, depth, calling);
                }
                case Neg ng:
                {
                    Node x = Expand(ng.x, scope, where, depth + 1, calling);
                    return x is Num xn ? (Node)new Num(-xn.v) : ReferenceEquals(x, ng.x) ? ng : new Neg { x = x };
                }
                case Bin b:
                    {
                    Node l = Expand(b.l, scope, where, depth + 1, calling), r = Expand(b.r, scope, where, depth + 1, calling);
                    return ReferenceEquals(l, b.l) && ReferenceEquals(r, b.r) ? b : new Bin { op = b.op, l = l, r = r };
                }
                case Seq s:
                    {
                    var items = s.items.ConvertAll(x => Expand(x, scope, where, depth + 1, calling));
                    return Same(items, s.items) ? s : new Seq(items);
                }
                case Index ix:
                {
                    Node target = Expand(ix.target, scope, where, depth + 1, calling);
                    Node at = Expand(ix.at, scope, where, depth + 1, calling);
                    if (target is Seq list)
                    {
                        if (!TryNumber(at, out double k))
                            throw new FormatException(where + ": a list's index must be fixed at load (" + Print(ix.at) + ")");
                        double r = Math.Round(k);
                        if (Math.Abs(k - r) > 1e-9) throw new FormatException(where + ": a list's index must be a whole number (" + Print(ix.at) + " is " + k.ToString("R", CultureInfo.InvariantCulture) + ")");
                        int idx = (int)r;
                        if (idx < 0 || idx >= list.items.Count)
                            throw new FormatException(where + ": index " + idx + " is outside the list (" + list.items.Count + " long): " + Print(ix));
                        return list.items[idx];
                    }
                    // (a plain number indexed is the number)
                    if (target is Num) return target;
                    return ReferenceEquals(target, ix.target) && ReferenceEquals(at, ix.at) ? ix : new Index { target = target, at = at };
                }
            }
            return n;
        }

        // (a tree nothing was written into is handed back itself)
        private static bool Same(List<Node> a, List<Node> b)
        {
            for (int k = 0; k < a.Count; k++) if (!ReferenceEquals(a[k], b[k])) return false;
            return true;
        }

        private static Node Apply(Def d, List<Node> args, Scope scope, Scope found, string where, int depth, List<string> calling)
        {
            if (d.final) return d.body;
            calling ??= new List<string>();
            if (calling.Contains(d.name))
                throw new FormatException(where + ": \"" + d.name + "\" uses itself (" + string.Join(" -> ", calling) + " -> " + d.name + ")");
            // (its body sees the place it is used from, innermost out, but
            // not another function's arguments or own library -- unless it
            // is one of that library's own functions)
            Scope inner = found != null && found.local ? found : scope.Outside();
            if (d.own != null)
            {
                inner = new Scope(inner) { local = true };
                foreach (var kv in d.own.defs) inner.defs[kv.Key] = kv.Value;
            }
            if (d.args.Length > 0)
            {
                int given = args?.Count ?? 0;
                int required = d.args.Length;
                if (d.defaults != null) while (required > 0 && d.defaults[required - 1] != null) required--;
                if (given > d.args.Length || given < required)
                    throw new FormatException(where + ": " + d.name + " takes " + (required == d.args.Length ? d.args.Length.ToString() : required + " to " + d.args.Length) +
                                              " arguments, given " + given);
                inner = new Scope(inner) { local = true };
                for (int k = 0; k < d.args.Length; k++)
                    inner.Set(d.args[k], k < given ? args[k] : Expand(d.defaults[k], scope, where, depth + 1, calling));
            }
            else if (args != null && args.Count > 0)
                throw new FormatException(where + ": " + d.name + " takes no arguments, given " + args.Count);
            calling.Add(d.name);
            try { return Expand(d.body, inner, where, depth + 1, calling); }
            finally { calling.RemoveAt(calling.Count - 1); }
        }

        // ------------------------------------------------------------ numbers

        private static readonly Dictionary<string, double> NoConstants = new Dictionary<string, double>();

        // Whether nothing in the tree can change or is unknown.
        private static bool IsFixed(Node n)
        {
            switch (n)
            {
                case Num _: return true;
                case Name nm: return MathConstants.Contains(nm.n);
                case Call c: return MathFunctions.Contains(c.n) && c.args.TrueForAll(IsFixed);
                case Neg ng: return IsFixed(ng.x);
                case Bin b: return IsFixed(b.l) && IsFixed(b.r);
                default: return false;
            }
        }

        private static readonly HashSet<string> MathConstants = new HashSet<string> { "E", "LN10", "LN2", "LOG10E", "LOG2E", "PI", "SQRT1_2", "SQRT2" };
        private static readonly HashSet<string> MathFunctions = new HashSet<string>
        {
            "abs", "acos", "acosh", "asin", "asinh", "atan", "atan2", "atanh", "cbrt", "ceil", "cos", "cosh", "exp", "expm1",
            "floor", "fround", "hypot", "log", "log10", "log1p", "log2", "max", "min", "pow", "round", "sign", "sin", "sinh",
            "sqrt", "tan", "tanh", "trunc",
        };

        // The tree's number, when it is fixed (worked out by the formula
        // reader itself, so it is the number the app would get).
        public static bool TryNumber(Node n, out double v)
        {
            if (n is Num x) { v = x.v; return true; }
            v = 0;
            if (!IsFixed(n)) return false;
            v = VirtueCore.Events.PathExpression.Compile(Print(n), NoConstants)(0.0);
            return true;
        }

        // ------------------------------------------------------------ writing

        // A tree as a JSON value for the reader: a number when fixed, a list
        // of values, else its formula.
        public static object ToJson(Node n)
        {
            if (n is Str s) return s.s;
            if (n is Seq q) return q.items.ConvertAll(ToJson);
            if (TryNumber(n, out double v)) return v;
            return Print(n);
        }

        // A JSON value with the scopes' names written out. A formula that
        // nothing is written into stays as it was given.
        public static object Write(object v, Scope scope, string where)
        {
            if (v is List<object> l) return l.ConvertAll(x => Write(x, scope, where));
            Node n = FromJson(v, where);
            Node e = Expand(n, scope, where);
            if (v is string && ReferenceEquals(e, n) && !IsFixed(e)) return v;
            return ToJson(e);
        }

        // A tree as a formula, with the parentheses its order needs and no
        // others (the formula reader's order: + and -, then * and /, then a
        // leading -, then **; ** takes what follows it first).
        public static string Print(Node n)
        {
            var sb = new StringBuilder();
            Print(n, sb, 0);
            return sb.ToString();
        }

        // `need`: what the place takes without parentheses -- 0 anything,
        // 1 no + or - outside, 2 no * or / either (and no leading -), 3 only
        // a name, a number, a call, a list or something in parentheses.
        private static void Print(Node n, StringBuilder sb, int need)
        {
            switch (n)
            {
                case Num x:
                    if (x.v < 0 && need > 0) sb.Append('(').Append(x.v.ToString("R", CultureInfo.InvariantCulture)).Append(')');
                    else sb.Append(x.v.ToString("R", CultureInfo.InvariantCulture));
                    break;
                case Name nm: sb.Append(nm.n); break;
                case Str s: sb.Append(s.s); break;
                case Call c:
                    sb.Append(c.n).Append('(');
                    for (int k = 0; k < c.args.Count; k++) { if (k > 0) sb.Append(", "); Print(c.args[k], sb, 0); }
                    sb.Append(')');
                    break;
                case Neg ng:
                    if (need > 0) sb.Append('(');
                    sb.Append('-'); Print(ng.x, sb, 2);
                    if (need > 0) sb.Append(')');
                    break;
                case Bin b:
                {
                    int level = b.op == "+" || b.op == "-" ? 0 : b.op == "**" ? 2 : 1;
                    bool wrap = level < need;
                    if (wrap) sb.Append('(');
                    if (level == 2) { Print(b.l, sb, 3); sb.Append(b.op); Print(b.r, sb, 2); }
                    else { Print(b.l, sb, level); sb.Append(b.op); Print(b.r, sb, level + 1); }
                    if (wrap) sb.Append(')');
                    break;
                }
                case Seq q:
                    sb.Append('[');
                    for (int k = 0; k < q.items.Count; k++) { if (k > 0) sb.Append(", "); Print(q.items[k], sb, 0); }
                    sb.Append(']');
                    break;
                case Index ix: Print(ix.target, sb, 3); sb.Append('['); Print(ix.at, sb, 0); sb.Append(']'); break;
            }
        }
    }
}
