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
    // The language is JavaScript's arithmetic and Math functions, so users
    // can be pointed at its documentation rather than a list of VIRTUE's:
    //   numbers      1, 0.5, 2.5e-3
    //   operators    + - * / ** (power, right-associative; -2**2 is -(2**2)), ( )
    //   functions    every function of JavaScript's Math, without "Math.",
    //                but random (a path must come out the same each time)
    //                and the integer ones (clz32, imul): abs acos acosh asin
    //                asinh atan atan2 atanh cbrt ceil cos cosh exp expm1
    //                floor fround hypot log (natural) log10 log1p log2 max
    //                min pow round sign sin sinh sqrt tan tanh trunc, with
    //                JavaScript's meanings (round: halves up; sign: 0 and
    //                NaN as given)
    //   constants    Math's: E LN10 LN2 LOG10E LOG2E PI SQRT1_2 SQRT2
    // VIRTUE's own additions:
    //   names        t (the time), C (the speed of light in the file's units),
    //                and the object's own "params"
    //   smoothstep(a, b, x): 0 up to a, 1 from b, easing in and out between
    // Also read, for files written before this or by habit from Python or
    // other languages: ^ (power), pi, e, c, ln, and NumPy's arcsin arccos arctan
    // arctan2 arcsinh arccosh arctanh power absolute.
    //
    // Compile throws FormatException naming the problem and where it is.
    public static class PathExpression
    {
        public static Func<double, double> Compile(string text, IDictionary<string, double> constants) =>
            Make(Parse(text, constants), null);

        // Formulas that are always evaluated one after the other, in this
        // order and at the same t (a path's x, y and z). What they have in
        // common -- the angle of a circling particle, say -- is worked out
        // once, by the first that needs it.
        public sealed class Group
        {
            private readonly List<Node> trees = new List<Node>();

            public void Add(string text, IDictionary<string, double> constants) => trees.Add(Parse(text, constants));

            public Func<double, double>[] Compile()
            {
                // (only costly parts are shared: none, nothing to look for)
                bool costly = false;
                foreach (Node tree in trees) costly |= Shared.Costly(tree);
                Shared shared = costly ? new Shared(trees) : null;
                var made = new Func<double, double>[trees.Count];
                for (int i = 0; i < made.Length; i++) made[i] = Make(trees[i], shared);
                return made;
            }
        }

        private static Node Parse(string text, IDictionary<string, double> constants)
        {
            if (string.IsNullOrWhiteSpace(text))
                throw new FormatException("empty formula");
            var parser = new Parser(text, constants);
            Node tree = parser.ParseExpression();
            parser.SkipSpace();
            if (!parser.AtEnd)
                throw parser.Error("unexpected '" + parser.Current + "'");

            return Fold(tree);
        }

        private static Func<double, double> Make(Node tree, Shared shared)
        {
            if (tree is Const k)
            {
                double value = k.Value;
                return t => value;
            }
            if (tree is TimeNode)
                return t => t;
            return new Program(tree, shared).Evaluate;
        }

        // ---- The parsed formula -------------------------------------------

        private abstract class Node { }
        private sealed class Const : Node { public double Value; }
        private sealed class TimeNode : Node { }
        private static readonly TimeNode Time = new TimeNode();   // (it holds nothing: one for all)
        private sealed class Neg : Node { public Node A; }
        private sealed class Bin : Node { public char Op; public Node A, B; }       // + - * / ^
        private sealed class Fn1 : Node { public int Fn; public Node A; }           // sin, cos, ...
        private sealed class Fn2 : Node { public bool Atan2; public Node A, B; }    // atan2, pow
        private sealed class MinMax : Node { public bool Min; public Node[] Args; }

        // The one-argument functions, by number (Apply), and the other
        // spellings read for some of them.
        private static readonly string[] Unary =
            { "sin", "cos", "tan", "asin", "acos", "atan", "sinh", "cosh", "tanh",
              "exp", "log", "ln", "log10", "sqrt", "abs", "sign", "floor", "ceil",
              "acosh", "asinh", "atanh", "cbrt", "expm1", "log1p", "log2", "round", "trunc", "fround" };

        private static readonly Dictionary<string, string> Aliases = new Dictionary<string, string>
        {
            { "arcsin", "asin" }, { "arccos", "acos" }, { "arctan", "atan" }, { "arctan2", "atan2" },
            { "arcsinh", "asinh" }, { "arccosh", "acosh" }, { "arctanh", "atanh" },
            { "power", "pow" }, { "absolute", "abs" },
        };

        // Math's constants (and the older pi and e).
        private static readonly Dictionary<string, double> MathConstants = new Dictionary<string, double>
        {
            { "E", Math.E }, { "LN10", Math.Log(10) }, { "LN2", Math.Log(2) },
            { "LOG10E", 1 / Math.Log(10) }, { "LOG2E", 1 / Math.Log(2) }, { "PI", Math.PI },
            { "SQRT1_2", Math.Sqrt(0.5) }, { "SQRT2", Math.Sqrt(2) },
            { "pi", Math.PI }, { "e", Math.E },
        };

        private const string Language = " (formulas can use JavaScript's Math functions and constants)";

        private static readonly double Ln2 = Math.Log(2);

        private static double Apply(int fn, double x)
        {
            switch (fn)
            {
                case 15: return x > 0 ? 1 : x < 0 ? -1 : x;   // (0, -0 and NaN as given)
                case 18: return Math.Acosh(x);
                case 19: return Math.Asinh(x);
                case 20: return Math.Atanh(x);
                case 21: return Math.Cbrt(x);
                case 22:   // exp(x) - 1, exactly for small x
                {
                    double u = Math.Exp(x);
                    if (u == 1.0) return x;
                    double um1 = u - 1.0;
                    if (um1 == -1.0) return -1.0;
                    return um1 * x / Math.Log(u);
                }
                case 23:   // log(1 + x), exactly for small x
                {
                    double u = 1.0 + x;
                    if (u == 1.0) return x;
                    return Math.Log(u) * x / (u - 1.0);
                }
                case 24:   // (powers of 2 exactly)
                {
                    double r = Math.Log(x) / Ln2, n = Math.Round(r);
                    return Math.Abs(r - n) < 1e-9 && Math.Pow(2, n) == x ? n : r;
                }
                case 25:   // halves up, as JavaScript's
                {
                    double f = Math.Floor(x);
                    return x - f >= 0.5 ? f + 1 : f;
                }
                case 26: return Math.Truncate(x);
                case 27: return (float)x;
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
                    return f.A is Const v ? new Const { Value = Apply(f.Fn, v.Value) } : (Node)f;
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

        // ---- Parts that several formulas have in common ---------------------

        private sealed class Shared
        {
            // Where the value of each repeated part (by its hash) is kept.
            private readonly Dictionary<ulong, int> slots = new Dictionary<ulong, int>();
            private readonly HashSet<int> filled = new HashSet<int>();
            public readonly double[] Values;

            public Shared(List<Node> trees)
            {
                var seen = new HashSet<ulong>();
                foreach (Node tree in trees) Count(tree, seen);
                Values = new double[slots.Count];
            }

            // Notes the parts met a second time (and not what's inside them).
            private void Count(Node node, HashSet<ulong> seen)
            {
                if (!Costly(node)) return;
                ulong hash = Hash(node);
                if (!seen.Add(hash))
                {
                    if (!slots.ContainsKey(hash)) slots[hash] = slots.Count;
                    return;
                }
                switch (node)
                {
                    case Neg n: Count(n.A, seen); break;
                    case Bin b: Count(b.A, seen); Count(b.B, seen); break;
                    case Fn1 f: Count(f.A, seen); break;
                    case Fn2 f2: Count(f2.A, seen); Count(f2.B, seen); break;
                    case MinMax m: foreach (Node a in m.Args) Count(a, seen); break;
                }
            }

            // The slot of a repeated part, or -1; `first`: it isn't filled yet.
            public int Slot(Node node, out bool first)
            {
                first = false;
                if (slots.Count == 0 || !Costly(node) || !slots.TryGetValue(Hash(node), out int slot)) return -1;
                first = filled.Add(slot);
                return slot;
            }

            // Worth keeping: has a function (or power) in it.
            public static bool Costly(Node node)
            {
                switch (node)
                {
                    case Fn1 _: case Fn2 _: case MinMax _: return true;
                    case Neg n: return Costly(n.A);
                    case Bin b: return b.Op == '^' || Costly(b.A) || Costly(b.B);
                    default: return false;
                }
            }

            private static ulong Mix(ulong h, ulong v)
            {
                h = (h ^ v) * 0x9E3779B97F4A7C15UL;
                return h ^ (h >> 29);
            }

            public static ulong Hash(Node node)
            {
                switch (node)
                {
                    case Const k: return Mix(1, (ulong)BitConverter.DoubleToInt64Bits(k.Value));
                    case TimeNode _: return Mix(2, 0);
                    case Neg n: return Mix(3, Hash(n.A));
                    case Bin b: return Mix(Mix(Mix(4, b.Op), Hash(b.A)), Hash(b.B));
                    case Fn1 f: return Mix(Mix(5, (ulong)f.Fn), Hash(f.A));
                    case Fn2 f2: return Mix(Mix(f2.Atan2 ? 6UL : 7UL, Hash(f2.A)), Hash(f2.B));
                    case MinMax m:
                        ulong h = Mix(m.Min ? 8UL : 9UL, (ulong)m.Args.Length);
                        foreach (Node a in m.Args) h = Mix(h, Hash(a));
                        return h;
                    default: throw new InvalidOperationException("unknown formula node");
                }
            }
        }

        // ---- Parts that many objects' formulas have in common ---------------
        //
        // Thousands of particles often share most of their formula -- the
        // universe's expansion, a fade every one of them has -- and are all
        // worked out at the same t, one after another. A costly part met in
        // more than one formula is remembered with the t it was worked out
        // for (each thread its own), and the next formula at that t uses it.
        // Only parts met in many formulas are remembered: one shared by a
        // handful saves little, and thousands of those make the remembered
        // values too many to stay at hand. (The formulas a part is met in
        // before then work it out each time.)
        private static class Remembered
        {
            private const int Often = 16;
            private static readonly object gate = new object();
            private static readonly Dictionary<ulong, int> seen = new Dictionary<ulong, int>();
            private static readonly Dictionary<ulong, int> slots = new Dictionary<ulong, int>();
            public static volatile int Count;

            // The part's slot, or -1 when it hasn't been met often enough.
            public static int SlotFor(Node node)
            {
                if (!Shared.Costly(node)) return -1;
                ulong hash = Shared.Hash(node);
                lock (gate)
                {
                    if (slots.TryGetValue(hash, out int slot)) return slot;
                    seen.TryGetValue(hash, out int times);
                    if (++times < Often)
                    {
                        // (a file of particles each with its own formulas would
                        // fill this for nothing: started over now and then)
                        if (seen.Count > 1000000) seen.Clear();
                        seen[hash] = times;
                        return -1;
                    }
                    seen.Remove(hash);
                    slot = slots.Count;
                    slots[hash] = slot;
                    Count = slots.Count;
                    return slot;
                }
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
                Sin = 26, Cos = 27,
                // A part shared with the other formulas of a Group: keep the
                // value just worked out, or use the one kept.
                Keep = 28, UseKept = 29,
                // A part other objects' formulas have too (see Remembered):
                // its slot and how many entries to skip when its value at
                // this t is known; then, after its steps, keep the value.
                Recall = 30, Remember = 31;

            private readonly int[] code;
            private readonly double[] k;
            // The stack, and the parts kept for the group's next formula, are
            // each thread's own: glow particles are worked out on several
            // threads, and two working out the same particle at once (the
            // next key, and the loop's start kept ready) used to overwrite
            // each other's values -- a particle flung somewhere for a step.
            // (A group's formulas run one after the other on one thread.)
            // All in one object, as reaching a thread's own field is slow.
            private sealed class Scratch
            {
                public double[] stack = new double[64], kept = new double[64];
                // the remembered parts, with the t each was worked out for
                public double[] memoValue = Array.Empty<double>(), memoTime = Array.Empty<double>();
            }
            [ThreadStatic] private static Scratch scratch;
            [ThreadStatic] private static List<int> emitCode;
            [ThreadStatic] private static List<double> emitConstants;
            private readonly int stackSize, keptSize;
            private readonly bool remembers;   // has Recall steps

            public Program(Node tree, Shared shared)
            {
                keptSize = shared != null ? shared.Values.Length : 0;
                // (each thread's lists, used again for every formula it compiles)
                var c = emitCode ??= new List<int>();
                var ks = emitConstants ??= new List<double>();
                c.Clear();
                ks.Clear();
                int depth = 0, max = 0;
                Emit(tree, shared, c, ks, ref depth, ref max);
                code = c.ToArray();
                k = ks.ToArray();
                stackSize = Math.Max(1, max);
                for (int i = 0; i < code.Length; i++)
                    if (code[i] == Recall) { remembers = true; break; }
                // (a step's argument could equal Recall too: then it only
                // checks the remembered values' room, needlessly)
            }

            private static int K(List<double> ks, double v)
            {
                ks.Add(v);
                return ks.Count - 1;
            }

            // k*t or t*k: the constant's value, else null.
            private static Const KTimesT(Node n) =>
                n is Bin b && b.Op == '*' ? (b.A is Const k1 && b.B is TimeNode ? k1 : b.A is TimeNode && b.B is Const k2 ? k2 : null) : null;

            private static void Emit(Node node, Shared shared, List<int> c, List<double> ks, ref int depth, ref int max)
            {
                bool first = false;
                int slot = shared != null ? shared.Slot(node, out first) : -1;
                if (slot >= 0 && !first)
                {
                    c.Add(UseKept); c.Add(slot);
                    max = Math.Max(max, ++depth);
                    return;
                }
                int memo = Remembered.SlotFor(node);
                if (memo >= 0)
                {
                    c.Add(Recall); c.Add(memo);
                    int skipAt = c.Count;
                    c.Add(0);
                    // (nothing inside is kept for the group: it's skipped when
                    // recalled, so the group's next use works it out instead)
                    EmitSteps(node, null, c, ks, ref depth, ref max);
                    c.Add(Remember); c.Add(memo);
                    c[skipAt] = c.Count - 1 - skipAt;
                }
                else
                    EmitSteps(node, shared, c, ks, ref depth, ref max);
                if (slot >= 0) { c.Add(Keep); c.Add(slot); }
            }

            private static void EmitSteps(Node node, Shared shared, List<int> c, List<double> ks, ref int depth, ref int max)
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
                        Emit(n.A, shared, c, ks, ref depth, ref max);
                        c.Add(Negate);
                        return;
                    case Bin b:
                        // One side a constant or t: one step instead of
                        // two (the same operation on the same values).
                        if (b.Op != '^')
                        {
                            if (b.B is Const kb)
                            {
                                Emit(b.A, shared, c, ks, ref depth, ref max);
                                c.Add(b.Op == '+' ? AddK : b.Op == '-' ? SubK : b.Op == '*' ? MulK : DivK);
                                c.Add(K(ks, kb.Value));
                                return;
                            }
                            if (b.A is Const ka && b.Op != '/')
                            {
                                Emit(b.B, shared, c, ks, ref depth, ref max);
                                // k + x == x + k and k * x == x * k exactly.
                                c.Add(b.Op == '+' ? AddK : b.Op == '-' ? KSub : MulK);
                                c.Add(K(ks, ka.Value));
                                return;
                            }
                            if (b.A is Const kd)   // k / x
                            {
                                Emit(b.B, shared, c, ks, ref depth, ref max);
                                c.Add(KDiv); c.Add(K(ks, kd.Value));
                                return;
                            }
                            if (b.B is TimeNode && b.Op != '/')
                            {
                                Emit(b.A, shared, c, ks, ref depth, ref max);
                                c.Add(b.Op == '+' ? AddT : b.Op == '-' ? SubT : MulT);
                                return;
                            }
                            if (b.A is TimeNode && b.Op != '/')
                            {
                                Emit(b.B, shared, c, ks, ref depth, ref max);
                                c.Add(b.Op == '+' ? AddT : b.Op == '-' ? TSub : MulT);
                                return;
                            }
                        }
                        Emit(b.A, shared, c, ks, ref depth, ref max);
                        Emit(b.B, shared, c, ks, ref depth, ref max);
                        c.Add(b.Op == '+' ? Add : b.Op == '-' ? Sub : b.Op == '*' ? Mul : b.Op == '/' ? Div : Pow);
                        depth--;
                        return;
                    case Fn1 f:
                        Emit(f.A, shared, c, ks, ref depth, ref max);
                        if (f.Fn == 0) c.Add(Sin);
                        else if (f.Fn == 1) c.Add(Cos);
                        else { c.Add(Func1); c.Add(f.Fn); }
                        return;
                    case Fn2 f2:
                        Emit(f2.A, shared, c, ks, ref depth, ref max);
                        Emit(f2.B, shared, c, ks, ref depth, ref max);
                        c.Add(f2.Atan2 ? Atan2 : Pow);
                        depth--;
                        return;
                    case MinMax m:
                        foreach (Node a in m.Args) Emit(a, shared, c, ks, ref depth, ref max);
                        c.Add(m.Min ? Min : Max); c.Add(m.Args.Length);
                        depth -= m.Args.Length - 1;
                        return;
                }
                throw new InvalidOperationException("unknown formula node");
            }

            public double Evaluate(double t)
            {
                int[] c = code;
                Scratch own = scratch ??= new Scratch();
                double[] s = own.stack;
                if (s.Length < stackSize) own.stack = s = new double[stackSize];
                double[] kept = own.kept;
                if (kept.Length < keptSize) own.kept = kept = new double[keptSize];
                double[] mv = own.memoValue, mt = own.memoTime;
                if (remembers)
                {
                    int memos = Remembered.Count;
                    if (mt.Length < memos)
                    {
                        int size = Math.Max(memos * 2, 64), had = mt.Length;
                        Array.Resize(ref own.memoValue, size);
                        Array.Resize(ref own.memoTime, size);
                        mv = own.memoValue; mt = own.memoTime;
                        for (int i = had; i < size; i++) mt[i] = double.NaN;   // (nothing remembered yet)
                    }
                }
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
                        case Keep: kept[c[++pc]] = s[sp]; break;
                        case UseKept: s[++sp] = kept[c[++pc]]; break;
                        case Recall:
                        {
                            int slot = c[++pc];
                            int skip = c[++pc];
                            if (mt[slot] == t) { s[++sp] = mv[slot]; pc += skip; }
                            break;
                        }
                        case Remember:
                        {
                            int slot = c[++pc];
                            mv[slot] = s[sp];
                            mt[slot] = t;
                            break;
                        }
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

            // power := primary (('**' | '^') unary)?
            private Node ParsePower()
            {
                Node b = ParsePrimary();
                if (AcceptPower())
                    return new Bin { Op = '^', A = b, B = ParseUnary() };
                return b;
            }

            private bool AcceptPower()
            {
                SkipSpace();
                if (pos < text.Length && text[pos] == '^') { pos++; return true; }
                if (pos + 1 < text.Length && text[pos] == '*' && text[pos + 1] == '*') { pos += 2; return true; }
                return false;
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
                    // (t, the commonest name by far: no string made for it)
                    if (pos - start == 1 && c == 't')
                    {
                        int after = pos;
                        SkipSpace();
                        bool call = pos < text.Length && text[pos] == '(';
                        pos = after;
                        if (!call) return Time;
                    }
                    string name = text.Substring(start, pos - start);
                    // "Math.sin", "Math.PI", as written in JavaScript: the same.
                    if (name == "Math" && pos + 1 < text.Length && text[pos] == '.' && (char.IsLetter(text[pos + 1]) || text[pos + 1] == '_'))
                    {
                        int after = ++pos;
                        while (pos < text.Length && (char.IsLetterOrDigit(text[pos]) || text[pos] == '_')) pos++;
                        name = text.Substring(after, pos - after);
                    }

                    if (Accept('('))
                        return ParseCall(name, start);

                    if (name == "t") return Time;
                    if (constants != null && constants.TryGetValue(name, out double k)) return new Const { Value = k };
                    if (MathConstants.TryGetValue(name, out double m)) return new Const { Value = m };
                    pos = start;
                    throw Error("unknown name '" + name + "'" + Language);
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

                string written = name;
                if (Aliases.TryGetValue(name, out string same)) name = same;
                int fn = Array.IndexOf(Unary, name);
                if (fn >= 0)
                {
                    if (args.Count != 1) { pos = nameStart; throw Error(written + " takes 1 argument"); }
                    return new Fn1 { Fn = fn, A = args[0] };
                }
                switch (name)
                {
                    case "atan2":
                    case "pow":
                        if (args.Count != 2) { pos = nameStart; throw Error(written + " takes 2 arguments"); }
                        return new Fn2 { Atan2 = name == "atan2", A = args[0], B = args[1] };
                    case "min":
                    case "max":
                        if (args.Count < 1) { pos = nameStart; throw Error(written + " takes 1 or more arguments"); }
                        if (args.Count == 1) return args[0];
                        return new MinMax { Min = name == "min", Args = args.ToArray() };
                    case "hypot":
                    {
                        // sqrt(a*a + b*b + ...); hypot() is 0, hypot(a) is abs(a)
                        if (args.Count == 0) return new Const { Value = 0 };
                        if (args.Count == 1) return new Fn1 { Fn = Array.IndexOf(Unary, "abs"), A = args[0] };
                        Node sum = null;
                        foreach (Node a in args)
                        {
                            Node square = new Bin { Op = '*', A = a, B = a };
                            sum = sum == null ? square : new Bin { Op = '+', A = sum, B = square };
                        }
                        return new Fn1 { Fn = Array.IndexOf(Unary, "sqrt"), A = sum };
                    }
                    case "smoothstep":
                    {
                        if (args.Count != 3) { pos = nameStart; throw Error(name + " takes 3 arguments (a, b, x)"); }
                        // s = min(1, max(0, (x - a) / (b - a))); s*s*(3 - 2*s), with
                        // s one part (worked out once, as any repeated part is)
                        Node a = args[0], b = args[1], x = args[2];
                        Node s = new MinMax { Min = true, Args = new Node[] { new Const { Value = 1 },
                            new MinMax { Min = false, Args = new Node[] { new Const { Value = 0 },
                                new Bin { Op = '/', A = new Bin { Op = '-', A = x, B = a }, B = new Bin { Op = '-', A = b, B = a } } } } } };
                        return new Bin { Op = '*', A = new Bin { Op = '*', A = s, B = s },
                            B = new Bin { Op = '-', A = new Const { Value = 3 }, B = new Bin { Op = '*', A = new Const { Value = 2 }, B = s } } };
                    }
                }
                pos = nameStart;
                throw Error("unknown function '" + written + "'" + Language);
            }

            // Powers of ten a double holds exactly.
            private static readonly double[] Tens =
                { 1e0, 1e1, 1e2, 1e3, 1e4, 1e5, 1e6, 1e7, 1e8, 1e9, 1e10, 1e11, 1e12, 1e13, 1e14, 1e15,
                  1e16, 1e17, 1e18, 1e19, 1e20, 1e21, 1e22 };

            private double ReadNumber()
            {
                // Most numbers in one pass with no string made: up to 15
                // digits and a power of ten up to 22 are both exact doubles,
                // so one multiply or divide rounds as parsing the text would.
                int at = pos;
                long digits = 0;
                int count = 0, scale = 0, dots = 0;
                bool any = false;
                while (at < text.Length)
                {
                    char ch = text[at];
                    if (ch >= '0' && ch <= '9')
                    {
                        any = true;
                        if (count > 0 || ch != '0') count++;
                        if (count > 15) break;
                        digits = digits * 10 + (ch - '0');
                        if (dots == 1) scale--;
                    }
                    else if (ch == '.') { if (++dots > 1) break; }
                    else break;
                    at++;
                }
                if (any && count <= 15 && dots <= 1 && (at >= text.Length || !char.IsDigit(text[at]) && text[at] != '.'))
                {
                    int end = at;
                    if (at < text.Length && (text[at] == 'e' || text[at] == 'E'))
                    {
                        int p = at + 1;
                        bool negative = false;
                        if (p < text.Length && (text[p] == '+' || text[p] == '-')) { negative = text[p] == '-'; p++; }
                        if (p < text.Length && char.IsDigit(text[p]))
                        {
                            int e = 0;
                            while (p < text.Length && char.IsDigit(text[p]) && e < 1000) e = e * 10 + (text[p++] - '0');
                            if (p < text.Length && char.IsDigit(text[p])) e = 100000;   // (too long: the slow way)
                            scale += negative ? -e : e;
                            end = p;
                        }
                    }
                    if (scale >= -22 && scale <= 22)
                    {
                        pos = end;
                        double v = digits;
                        return scale >= 0 ? v * Tens[scale] : v / Tens[-scale];
                    }
                }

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
