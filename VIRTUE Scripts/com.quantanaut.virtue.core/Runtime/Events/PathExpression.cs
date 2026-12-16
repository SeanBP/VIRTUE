using System;
using System.Collections.Generic;
using System.Globalization;

namespace VirtueCore.Events
{
    // A formula of the time t (ns), as written in an event file's "path":
    // "x": "R*(1 - cos(w*t))". Parsed once, then evaluated as often as needed
    // -- every frame, for every particle showing, so evaluation is kept cheap:
    // parts that don't depend on t are worked out once (constant folding),
    // and the rest becomes a flat list of steps run in one loop, rather than
    // a tree of nested function calls. The arithmetic is the same, in the
    // same order, so the results are identical to evaluating the tree.
    //
    //   numbers      1, 0.5, 2.5e-3
    //   operators    + - * / ^ (power, right-associative; -2^2 is -(2^2)), ( )
    //   names        t (the time, ns), pi, e, c (the speed of light in the
    //                file's length unit per ns), and the object's own
    //                "params"
    //   functions    sin cos tan asin acos atan sinh cosh tanh exp log (or ln,
    //                natural) log10 sqrt abs sign floor ceil, atan2(y, x),
    //                pow(a, b), min(a, b, ...), max(a, b, ...)
    //
    // Compile throws FormatException naming the problem and where it is.
    public static class PathExpression
    {
        public static Func<double, double> Compile(string text, IDictionary<string, double> constants)
        {
            if (string.IsNullOrWhiteSpace(text))
                throw new FormatException("empty formula");
            var parser = new Parser(text, constants);
            Node tree = parser.ParseExpression();
            parser.SkipSpace();
            if (!parser.AtEnd)
                throw parser.Error("unexpected '" + parser.Current + "'");

            tree = Fold(tree);
            if (tree is Const k)
            {
                double value = k.Value;
                return t => value;
            }
            if (tree is TimeNode)
                return t => t;
            return new Program(tree).Evaluate;
        }

        // ---- The parsed formula -------------------------------------------

        private abstract class Node { }
        private sealed class Const : Node { public double Value; }
        private sealed class TimeNode : Node { }
        private sealed class Neg : Node { public Node A; }
        private sealed class Bin : Node { public char Op; public Node A, B; }       // + - * / ^
        private sealed class Fn1 : Node { public int Fn; public Node A; }           // sin, cos, ...
        private sealed class Fn2 : Node { public bool Atan2; public Node A, B; }    // atan2, pow
        private sealed class MinMax : Node { public bool Min; public Node[] Args; }

        private static readonly string[] Unary =
            { "sin", "cos", "tan", "asin", "acos", "atan", "sinh", "cosh", "tanh",
              "exp", "log", "ln", "log10", "sqrt", "abs", "sign", "floor", "ceil" };

        private static double Apply(int fn, double x)
        {
            switch (fn)
            {
                case 0: return Math.Sin(x);
                case 1: return Math.Cos(x);
                case 2: return Math.Tan(x);
                case 3: return Math.Asin(x);
                case 4: return Math.Acos(x);
                case 5: return Math.Atan(x);
                case 6: return Math.Sinh(x);
                case 7: return Math.Cosh(x);
                case 8: return Math.Tanh(x);
                case 9: return Math.Exp(x);
                case 10: return Math.Log(x);
                case 11: return Math.Log(x);
                case 12: return Math.Log10(x);
                case 13: return Math.Sqrt(x);
                case 14: return Math.Abs(x);
                case 15: return Math.Sign(x);
                case 16: return Math.Floor(x);
                default: return Math.Ceiling(x);
            }
        }

        private static double ApplyBin(char op, double a, double b)
        {
            switch (op)
            {
                case '+': return a + b;
                case '-': return a - b;
                case '*': return a * b;
                case '/': return a / b;
                default: return Math.Pow(a, b);
            }
        }

        // Works out every part that doesn't depend on t, with the same
        // operations the evaluation would use.
        private static Node Fold(Node node)
        {
            switch (node)
            {
                case Neg n:
                    n.A = Fold(n.A);
                    return n.A is Const a ? new Const { Value = -a.Value } : (Node)n;
                case Bin b:
                    b.A = Fold(b.A);
                    b.B = Fold(b.B);
                    return b.A is Const x && b.B is Const y ? new Const { Value = ApplyBin(b.Op, x.Value, y.Value) } : (Node)b;
                case Fn1 f:
                    f.A = Fold(f.A);
                    // (sign of NaN throws: left for evaluation, as before)
                    return f.A is Const v && !(f.Fn == 15 && double.IsNaN(v.Value))
                        ? new Const { Value = Apply(f.Fn, v.Value) } : (Node)f;
                case Fn2 f2:
                    f2.A = Fold(f2.A);
                    f2.B = Fold(f2.B);
                    if (f2.A is Const p && f2.B is Const q)
                        return new Const { Value = f2.Atan2 ? Math.Atan2(p.Value, q.Value) : Math.Pow(p.Value, q.Value) };
                    return f2;
                case MinMax m:
                    bool all = true;
                    for (int i = 0; i < m.Args.Length; i++)
                    {
                        m.Args[i] = Fold(m.Args[i]);
                        all &= m.Args[i] is Const;
                    }
                    if (!all) return m;
                    double r = ((Const)m.Args[0]).Value;
                    for (int i = 1; i < m.Args.Length; i++)
                    {
                        double v2 = ((Const)m.Args[i]).Value;
                        r = m.Min ? Math.Min(r, v2) : Math.Max(r, v2);
                    }
                    return new Const { Value = r };
                default:
                    return node;
            }
        }

        // ---- Evaluation: a flat list of steps on a small stack -------------

        private sealed class Program
        {
            // Steps. Most take an argument (the next entry): a constant's
            // index, a function's number or an argument count.
            private const int PushConst = 0, PushT = 1, Negate = 2,
                Add = 3, Sub = 4, Mul = 5, Div = 6, Pow = 7,
                AddK = 8, SubK = 9, KSub = 10, MulK = 11, DivK = 12, KDiv = 13,   // with a constant operand
                AddT = 14, SubT = 15, TSub = 16, MulT = 17,                      // with t as an operand
                Func1 = 18, Atan2 = 19, Min = 20, Max = 21,
                // The commonest shapes in one step each: b*t, a + b*t,
                // a - b*t, b*t - a (two constants' indices follow), and
                // sin / cos without the function-number lookup.
                PushKT = 22, PushLinAdd = 23, PushLinKSub = 24, PushLinSubK = 25,
                Sin = 26, Cos = 27;

            private readonly int[] code;
            private readonly double[] k;
            private readonly double[] stack;

            public Program(Node tree)
            {
                var c = new List<int>();
                var ks = new List<double>();
                int depth = 0, max = 0;
                Emit(tree, c, ks, ref depth, ref max);
                code = c.ToArray();
                k = ks.ToArray();
                stack = new double[Math.Max(1, max)];
            }

            private static int K(List<double> ks, double v)
            {
                ks.Add(v);
                return ks.Count - 1;
            }

            // k*t or t*k: the constant's value, else null.
            private static Const KTimesT(Node n) =>
                n is Bin b && b.Op == '*' ? (b.A is Const k1 && b.B is TimeNode ? k1 : b.A is TimeNode && b.B is Const k2 ? k2 : null) : null;

            private static void Emit(Node node, List<int> c, List<double> ks, ref int depth, ref int max)
            {
                // b*t, and a +/- b*t: one step (k*t == t*k, and the sum is
                // the same operation on the same values).
                Const kt = KTimesT(node);
                if (kt != null)
                {
                    c.Add(PushKT); c.Add(K(ks, kt.Value));
                    max = Math.Max(max, ++depth);
                    return;
                }
                if (node is Bin lin && (lin.Op == '+' || lin.Op == '-'))
                {
                    Const a = lin.A as Const, b = KTimesT(lin.B);
                    if (a != null && b != null)          // a + b*t, a - b*t
                    {
                        c.Add(lin.Op == '+' ? PushLinAdd : PushLinKSub); c.Add(K(ks, a.Value)); c.Add(K(ks, b.Value));
                        max = Math.Max(max, ++depth);
                        return;
                    }
                    a = lin.B as Const; b = KTimesT(lin.A);
                    if (a != null && b != null)          // b*t + a, b*t - a
                    {
                        c.Add(lin.Op == '+' ? PushLinAdd : PushLinSubK); c.Add(K(ks, a.Value)); c.Add(K(ks, b.Value));
                        max = Math.Max(max, ++depth);
                        return;
                    }
                }
                switch (node)
                {
                    case Const n:
                        c.Add(PushConst); c.Add(K(ks, n.Value));
                        max = Math.Max(max, ++depth);
                        return;
                    case TimeNode _:
                        c.Add(PushT);
                        max = Math.Max(max, ++depth);
                        return;
                    case Neg n:
                        Emit(n.A, c, ks, ref depth, ref max);
                        c.Add(Negate);
                        return;
                    case Bin b:
                        // One side a constant or t: one step instead of
                        // two (the same operation on the same values).
                        if (b.Op != '^')
                        {
                            if (b.B is Const kb)
                            {
                                Emit(b.A, c, ks, ref depth, ref max);
                                c.Add(b.Op == '+' ? AddK : b.Op == '-' ? SubK : b.Op == '*' ? MulK : DivK);
                                c.Add(K(ks, kb.Value));
                                return;
                            }
                            if (b.A is Const ka && b.Op != '/')
                            {
                                Emit(b.B, c, ks, ref depth, ref max);
                                // k + x == x + k and k * x == x * k exactly.
                                c.Add(b.Op == '+' ? AddK : b.Op == '-' ? KSub : MulK);
                                c.Add(K(ks, ka.Value));
                                return;
                            }
                            if (b.A is Const kd)   // k / x
                            {
                                Emit(b.B, c, ks, ref depth, ref max);
                                c.Add(KDiv); c.Add(K(ks, kd.Value));
                                return;
                            }
                            if (b.B is TimeNode && b.Op != '/')
                            {
                                Emit(b.A, c, ks, ref depth, ref max);
                                c.Add(b.Op == '+' ? AddT : b.Op == '-' ? SubT : MulT);
                                return;
                            }
                            if (b.A is TimeNode && b.Op != '/')
                            {
                                Emit(b.B, c, ks, ref depth, ref max);
                                c.Add(b.Op == '+' ? AddT : b.Op == '-' ? TSub : MulT);
                                return;
                            }
                        }
                        Emit(b.A, c, ks, ref depth, ref max);
                        Emit(b.B, c, ks, ref depth, ref max);
                        c.Add(b.Op == '+' ? Add : b.Op == '-' ? Sub : b.Op == '*' ? Mul : b.Op == '/' ? Div : Pow);
                        depth--;
                        return;
                    case Fn1 f:
                        Emit(f.A, c, ks, ref depth, ref max);
                        if (f.Fn == 0) c.Add(Sin);
                        else if (f.Fn == 1) c.Add(Cos);
                        else { c.Add(Func1); c.Add(f.Fn); }
                        return;
                    case Fn2 f2:
                        Emit(f2.A, c, ks, ref depth, ref max);
                        Emit(f2.B, c, ks, ref depth, ref max);
                        c.Add(f2.Atan2 ? Atan2 : Pow);
                        depth--;
                        return;
                    case MinMax m:
                        foreach (Node a in m.Args) Emit(a, c, ks, ref depth, ref max);
                        c.Add(m.Min ? Min : Max); c.Add(m.Args.Length);
                        depth -= m.Args.Length - 1;
                        return;
                }
                throw new InvalidOperationException("unknown formula node");
            }

            public double Evaluate(double t)
            {
                int[] c = code;
                double[] s = stack;
                int sp = -1;
                for (int pc = 0; pc < c.Length; pc++)
                {
                    switch (c[pc])
                    {
                        case PushConst: s[++sp] = k[c[++pc]]; break;
                        case PushT: s[++sp] = t; break;
                        case Negate: s[sp] = -s[sp]; break;
                        case Add: sp--; s[sp] = s[sp] + s[sp + 1]; break;
                        case Sub: sp--; s[sp] = s[sp] - s[sp + 1]; break;
                        case Mul: sp--; s[sp] = s[sp] * s[sp + 1]; break;
                        case Div: sp--; s[sp] = s[sp] / s[sp + 1]; break;
                        case Pow: sp--; s[sp] = Math.Pow(s[sp], s[sp + 1]); break;
                        case AddK: s[sp] = s[sp] + k[c[++pc]]; break;
                        case SubK: s[sp] = s[sp] - k[c[++pc]]; break;
                        case KSub: s[sp] = k[c[++pc]] - s[sp]; break;
                        case MulK: s[sp] = s[sp] * k[c[++pc]]; break;
                        case DivK: s[sp] = s[sp] / k[c[++pc]]; break;
                        case KDiv: s[sp] = k[c[++pc]] / s[sp]; break;
                        case AddT: s[sp] = s[sp] + t; break;
                        case SubT: s[sp] = s[sp] - t; break;
                        case TSub: s[sp] = t - s[sp]; break;
                        case MulT: s[sp] = s[sp] * t; break;
                        case PushKT: s[++sp] = k[c[++pc]] * t; break;
                        case PushLinAdd: { double a = k[c[++pc]]; s[++sp] = a + k[c[++pc]] * t; break; }
                        case PushLinKSub: { double a = k[c[++pc]]; s[++sp] = a - k[c[++pc]] * t; break; }
                        case PushLinSubK: { double a = k[c[++pc]]; s[++sp] = k[c[++pc]] * t - a; break; }
                        case Sin: s[sp] = Math.Sin(s[sp]); break;
                        case Cos: s[sp] = Math.Cos(s[sp]); break;
                        case Func1: s[sp] = Apply(c[++pc], s[sp]); break;
                        case Atan2: sp--; s[sp] = Math.Atan2(s[sp], s[sp + 1]); break;
                        case Min:
                        case Max:
                        {
                            bool min = c[pc] == Min;
                            int n = c[++pc];
                            int first = sp - n + 1;
                            double r = s[first];
                            for (int i = first + 1; i <= sp; i++)
                                r = min ? Math.Min(r, s[i]) : Math.Max(r, s[i]);
                            sp = first;
                            s[sp] = r;
                            break;
                        }
                    }
                }
                return s[0];
            }
        }

        // ---- Parsing ----------------------------------------------------------

        private class Parser
        {
            private readonly string text;
            private readonly IDictionary<string, double> constants;
            private int pos;

            public Parser(string text, IDictionary<string, double> constants)
            {
                this.text = text;
                this.constants = constants;
            }

            public bool AtEnd => pos >= text.Length;
            public char Current => text[pos];

            public FormatException Error(string message)
            {
                return new FormatException(message + " at character " + (pos + 1) + " of \"" + text + "\"");
            }

            public void SkipSpace()
            {
                while (pos < text.Length && char.IsWhiteSpace(text[pos])) pos++;
            }

            private bool Accept(char c)
            {
                SkipSpace();
                if (pos < text.Length && text[pos] == c) { pos++; return true; }
                return false;
            }

            // expression := term (('+' | '-') term)*
            public Node ParseExpression()
            {
                Node left = ParseTerm();
                while (true)
                {
                    if (Accept('+')) left = new Bin { Op = '+', A = left, B = ParseTerm() };
                    else if (Accept('-')) left = new Bin { Op = '-', A = left, B = ParseTerm() };
                    else return left;
                }
            }

            // term := unary (('*' | '/') unary)*
            private Node ParseTerm()
            {
                Node left = ParseUnary();
                while (true)
                {
                    if (Accept('*')) left = new Bin { Op = '*', A = left, B = ParseUnary() };
                    else if (Accept('/')) left = new Bin { Op = '/', A = left, B = ParseUnary() };
                    else return left;
                }
            }

            // unary := ('-' | '+') unary | power
            private Node ParseUnary()
            {
                if (Accept('-')) return new Neg { A = ParseUnary() };
                if (Accept('+')) return ParseUnary();
                return ParsePower();
            }

            // power := primary ('^' unary)?
            private Node ParsePower()
            {
                Node b = ParsePrimary();
                if (Accept('^'))
                    return new Bin { Op = '^', A = b, B = ParseUnary() };
                return b;
            }

            private Node ParsePrimary()
            {
                SkipSpace();
                if (AtEnd) throw Error("formula ends too early");
                char c = text[pos];

                if (c == '(')
                {
                    pos++;
                    var inner = ParseExpression();
                    if (!Accept(')')) throw Error("missing ')'");
                    return inner;
                }
                if (char.IsDigit(c) || c == '.')
                    return new Const { Value = ReadNumber() };
                if (char.IsLetter(c) || c == '_')
                {
                    int start = pos;
                    while (pos < text.Length && (char.IsLetterOrDigit(text[pos]) || text[pos] == '_')) pos++;
                    string name = text.Substring(start, pos - start);

                    if (Accept('('))
                        return ParseCall(name, start);

                    if (name == "t") return new TimeNode();
                    if (constants != null && constants.TryGetValue(name, out double k)) return new Const { Value = k };
                    if (name == "pi") return new Const { Value = Math.PI };
                    if (name == "e") return new Const { Value = Math.E };
                    pos = start;
                    throw Error("unknown name '" + name + "'");
                }
                throw Error("unexpected '" + c + "'");
            }

            private Node ParseCall(string name, int nameStart)
            {
                var args = new List<Node>();
                if (!Accept(')'))
                {
                    do { args.Add(ParseExpression()); } while (Accept(','));
                    if (!Accept(')')) throw Error("missing ')' after the arguments of " + name);
                }

                int fn = Array.IndexOf(Unary, name);
                if (fn >= 0)
                {
                    if (args.Count != 1) { pos = nameStart; throw Error(name + " takes 1 argument"); }
                    return new Fn1 { Fn = fn, A = args[0] };
                }
                switch (name)
                {
                    case "atan2":
                    case "pow":
                        if (args.Count != 2) { pos = nameStart; throw Error(name + " takes 2 arguments"); }
                        return new Fn2 { Atan2 = name == "atan2", A = args[0], B = args[1] };
                    case "min":
                    case "max":
                        if (args.Count < 2) { pos = nameStart; throw Error(name + " takes 2 or more arguments"); }
                        return new MinMax { Min = name == "min", Args = args.ToArray() };
                }
                pos = nameStart;
                throw Error("unknown function '" + name + "'");
            }

            private double ReadNumber()
            {
                int start = pos;
                while (pos < text.Length && (char.IsDigit(text[pos]) || text[pos] == '.')) pos++;
                // An exponent only when 'e'/'E' is followed by a digit (or a
                // sign and a digit): "2e3" is a number, "2*e" uses the constant.
                if (pos < text.Length && (text[pos] == 'e' || text[pos] == 'E'))
                {
                    int p = pos + 1;
                    if (p < text.Length && (text[p] == '+' || text[p] == '-')) p++;
                    if (p < text.Length && char.IsDigit(text[p]))
                    {
                        pos = p;
                        while (pos < text.Length && char.IsDigit(text[pos])) pos++;
                    }
                }
                string number = text.Substring(start, pos - start);
                if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                {
                    pos = start;
                    throw Error("bad number '" + number + "'");
                }
                return value;
            }
        }
    }
}
