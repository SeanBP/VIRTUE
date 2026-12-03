using System;
using System.Collections.Generic;
using System.Globalization;

namespace VirtueCore.Events
{
    // A formula of the time t (ns), as written in an event file's "path":
    // "x": "R*(1 - cos(w*t))". Parsed once into a tree of delegates, then
    // evaluated as often as needed.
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
            Func<double, double> f = parser.ParseExpression();
            parser.SkipSpace();
            if (!parser.AtEnd)
                throw parser.Error("unexpected '" + parser.Current + "'");
            return f;
        }

        private static readonly Dictionary<string, Func<double, double>> Unary = new Dictionary<string, Func<double, double>>
        {
            { "sin", Math.Sin }, { "cos", Math.Cos }, { "tan", Math.Tan },
            { "asin", Math.Asin }, { "acos", Math.Acos }, { "atan", Math.Atan },
            { "sinh", Math.Sinh }, { "cosh", Math.Cosh }, { "tanh", Math.Tanh },
            { "exp", Math.Exp }, { "log", Math.Log }, { "ln", Math.Log }, { "log10", Math.Log10 },
            { "sqrt", Math.Sqrt }, { "abs", Math.Abs }, { "sign", x => Math.Sign(x) },
            { "floor", Math.Floor }, { "ceil", Math.Ceiling },
        };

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
            public Func<double, double> ParseExpression()
            {
                Func<double, double> left = ParseTerm();
                while (true)
                {
                    if (Accept('+')) { var a = left; var b = ParseTerm(); left = t => a(t) + b(t); }
                    else if (Accept('-')) { var a = left; var b = ParseTerm(); left = t => a(t) - b(t); }
                    else return left;
                }
            }

            // term := unary (('*' | '/') unary)*
            private Func<double, double> ParseTerm()
            {
                Func<double, double> left = ParseUnary();
                while (true)
                {
                    if (Accept('*')) { var a = left; var b = ParseUnary(); left = t => a(t) * b(t); }
                    else if (Accept('/')) { var a = left; var b = ParseUnary(); left = t => a(t) / b(t); }
                    else return left;
                }
            }

            // unary := ('-' | '+') unary | power
            private Func<double, double> ParseUnary()
            {
                if (Accept('-')) { var a = ParseUnary(); return t => -a(t); }
                if (Accept('+')) return ParseUnary();
                return ParsePower();
            }

            // power := primary ('^' unary)?
            private Func<double, double> ParsePower()
            {
                Func<double, double> b = ParsePrimary();
                if (Accept('^'))
                {
                    var e = ParseUnary();
                    return t => Math.Pow(b(t), e(t));
                }
                return b;
            }

            private Func<double, double> ParsePrimary()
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
                {
                    double value = ReadNumber();
                    return t => value;
                }
                if (char.IsLetter(c) || c == '_')
                {
                    int start = pos;
                    while (pos < text.Length && (char.IsLetterOrDigit(text[pos]) || text[pos] == '_')) pos++;
                    string name = text.Substring(start, pos - start);

                    if (Accept('('))
                        return ParseCall(name, start);

                    if (name == "t") return t => t;
                    if (constants != null && constants.TryGetValue(name, out double k)) return t => k;
                    if (name == "pi") return t => Math.PI;
                    if (name == "e") return t => Math.E;
                    pos = start;
                    throw Error("unknown name '" + name + "'");
                }
                throw Error("unexpected '" + c + "'");
            }

            private Func<double, double> ParseCall(string name, int nameStart)
            {
                var args = new List<Func<double, double>>();
                if (!Accept(')'))
                {
                    do { args.Add(ParseExpression()); } while (Accept(','));
                    if (!Accept(')')) throw Error("missing ')' after the arguments of " + name);
                }

                if (Unary.TryGetValue(name, out Func<double, double> f1))
                {
                    if (args.Count != 1) { pos = nameStart; throw Error(name + " takes 1 argument"); }
                    var a = args[0];
                    return t => f1(a(t));
                }
                switch (name)
                {
                    case "atan2":
                    case "pow":
                        if (args.Count != 2) { pos = nameStart; throw Error(name + " takes 2 arguments"); }
                        var y = args[0];
                        var x = args[1];
                        if (name == "atan2") return t => Math.Atan2(y(t), x(t));
                        return t => Math.Pow(y(t), x(t));
                    case "min":
                    case "max":
                        if (args.Count < 2) { pos = nameStart; throw Error(name + " takes 2 or more arguments"); }
                        var list = args.ToArray();
                        bool isMin = name == "min";
                        return t =>
                        {
                            double r = list[0](t);
                            for (int i = 1; i < list.Length; i++)
                            {
                                double v = list[i](t);
                                r = isMin ? Math.Min(r, v) : Math.Max(r, v);
                            }
                            return r;
                        };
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
