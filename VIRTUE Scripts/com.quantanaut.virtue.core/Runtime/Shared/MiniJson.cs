using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace VirtueCore.Shared
{
    // Minimal JSON reader for the few spots JsonUtility can't handle --
    // chiefly nested arrays such as a hexahedron's "vertices": [[x,y,z], ...].
    // Parses into plain objects:
    //   object -> Dictionary<string, object>
    //   array  -> List<object>
    //   number -> double
    //   string -> string
    //   true/false -> bool, null -> null
    // Throws FormatException on malformed input.
    public static class MiniJson
    {
        // [[x, y, z], ...] (as parsed) -> float[][]; anything that isn't a
        // list of numeric lists becomes null so the caller can report it.
        public static float[][] ReadPoints(object value)
        {
            if (!(value is List<object> list)) return null;

            var points = new float[list.Count][];
            for (int i = 0; i < list.Count; i++)
            {
                if (!(list[i] is List<object> point)) return null;
                points[i] = new float[point.Count];
                for (int j = 0; j < point.Count; j++)
                {
                    if (!(point[j] is double number)) return null;
                    points[i][j] = (float)number;
                }
            }
            return points;
        }

        public static object Parse(string json)
        {
            if (json == null) throw new ArgumentNullException(nameof(json));
            var reader = new Reader(json);
            object value = reader.ReadValue();
            reader.SkipWhitespace();
            if (!reader.AtEnd)
                throw reader.Error("Unexpected trailing content");
            return value;
        }

        // Writes a tree of the types Parse makes back out as compact JSON
        // (numbers round-trip exactly).
        public static string Serialize(object value)
        {
            var sb = new StringBuilder(1 << 16);
            Write(sb, value);
            return sb.ToString();
        }

        private static void Write(StringBuilder sb, object value)
        {
            switch (value)
            {
                case null: sb.Append("null"); break;
                case bool b: sb.Append(b ? "true" : "false"); break;
                case double d: WriteNumber(sb, d); break;
                case float f: WriteNumber(sb, f); break;
                case int i: sb.Append(i.ToString(CultureInfo.InvariantCulture)); break;
                case string s: WriteString(sb, s); break;
                case Dictionary<string, object> obj:
                    sb.Append('{');
                    bool first = true;
                    foreach (var kv in obj)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        WriteString(sb, kv.Key);
                        sb.Append(':');
                        Write(sb, kv.Value);
                    }
                    sb.Append('}');
                    break;
                case List<object> list:
                    sb.Append('[');
                    for (int k = 0; k < list.Count; k++)
                    {
                        if (k > 0) sb.Append(',');
                        Write(sb, list[k]);
                    }
                    sb.Append(']');
                    break;
                default: WriteString(sb, value.ToString()); break;
            }
        }

        // Exact powers of ten (all exactly representable up to 1e22).
        private static readonly double[] Pow10 =
        {
            1e0, 1e1, 1e2, 1e3, 1e4, 1e5, 1e6, 1e7, 1e8, 1e9, 1e10, 1e11,
            1e12, 1e13, 1e14, 1e15, 1e16, 1e17, 1e18, 1e19, 1e20, 1e21, 1e22
        };


        // A number as the shortest "digits.digits" (at most 15 digits, 9 decimals)
        // that reads back as exactly d (m / 10^k with m and 10^k exact is
        // correctly rounded, so any correct reader gets d back); else "R".
        // Most file numbers are short decimals, and this is far faster.
        private static void WriteNumber(StringBuilder sb, double d)
        {
            if (d == 0) { sb.Append('0'); return; }
            double a = Math.Abs(d);
            if (a < 1e15 && a >= 1e-9)
            {
                for (int k = 0; k <= 9; k++)
                {
                    double m = Math.Round(a * Pow10[k]);
                    if (m >= 1e15) break;   // (so Parse's exact path reads it back)
                    if (m / Pow10[k] != a) continue;
                    if (d < 0) sb.Append('-');
                    long digits = (long)m;
                    if (k == 0) { sb.Append(digits); return; }
                    long div = (long)Pow10[k];
                    sb.Append(digits / div).Append('.');
                    long frac = digits % div;
                    // leading zeros of the fraction
                    for (long z = div / 10; z > frac && z > 0; z /= 10) sb.Append('0');
                    if (frac > 0) sb.Append(frac);
                    return;
                }
            }
            sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        private class Reader
        {
            private readonly string text;
            private int pos;
            private int sinceReport;

            public Reader(string text)
            {
                this.text = text;
                // Skip a UTF-8 byte order mark if the file had one.
                if (text.Length > 0 && text[0] == '﻿') pos = 1;
            }

            public bool AtEnd => pos >= text.Length;

            public FormatException Error(string message)
            {
                return new FormatException(message + " at character " + pos + ".");
            }

            public void SkipWhitespace()
            {
                while (pos < text.Length)
                {
                    char c = text[pos];
                    if (c == ' ' || c == '\n' || c == '\r' || c == '\t' || (c > 127 && char.IsWhiteSpace(c))) pos++;
                    else break;
                }
            }

            // Object keys repeat endlessly in big files; share one string each.
            private readonly Dictionary<string, string> keys = new Dictionary<string, string>();

            public object ReadValue()
            {
                SkipWhitespace();
                if (AtEnd) throw Error("Unexpected end of JSON");

                char c = text[pos];
                switch (c)
                {
                    case '{': return ReadObject();
                    case '[': return ReadArray();
                    case '"': return ReadString();
                    case 't': ExpectWord("true"); return true;
                    case 'f': ExpectWord("false"); return false;
                    case 'n': ExpectWord("null"); return null;
                    default:
                        if (c == '-' || (c >= '0' && c <= '9')) return ReadNumber();
                        throw Error("Unexpected character '" + c + "'");
                }
            }

            private void ExpectWord(string word)
            {
                if (string.CompareOrdinal(text, pos, word, 0, word.Length) != 0)
                    throw Error("Expected '" + word + "'");
                pos += word.Length;
            }

            private Dictionary<string, object> ReadObject()
            {
                var result = new Dictionary<string, object>();
                pos++; // {
                SkipWhitespace();
                if (!AtEnd && text[pos] == '}') { pos++; return result; }

                while (true)
                {
                    SkipWhitespace();
                    if (AtEnd || text[pos] != '"') throw Error("Expected property name");
                    string key = ReadString();
                    if (keys.TryGetValue(key, out string shared)) key = shared;
                    else if (keys.Count < 4096) keys[key] = key;
                    SkipWhitespace();
                    if (AtEnd || text[pos] != ':') throw Error("Expected ':'");
                    pos++;
                    result[key] = ReadValue();
                    SkipWhitespace();
                    if (AtEnd) throw Error("Unterminated object");
                    if (text[pos] == ',') { pos++; continue; }
                    if (text[pos] == '}') { pos++; return result; }
                    throw Error("Expected ',' or '}'");
                }
            }

            private List<object> ReadArray()
            {
                var result = new List<object>();
                pos++; // [
                SkipWhitespace();
                if (!AtEnd && text[pos] == ']') { pos++; return result; }

                while (true)
                {
                    result.Add(ReadValue());
                    // (how far it has got, now and then, for the loading bar)
                    if (++sinceReport >= 4096) { sinceReport = 0; ReadProgress.Parsing(text, pos); }
                    SkipWhitespace();
                    if (AtEnd) throw Error("Unterminated array");
                    if (text[pos] == ',') { pos++; continue; }
                    if (text[pos] == ']') { pos++; return result; }
                    throw Error("Expected ',' or ']'");
                }
            }

            private string ReadString()
            {
                pos++; // opening quote
                // Fast path: no escapes before the closing quote.
                for (int i = pos; i < text.Length; i++)
                {
                    char ch = text[i];
                    if (ch == '"') { string s = text.Substring(pos, i - pos); pos = i + 1; return s; }
                    if (ch == '\\') break;
                }
                var sb = new StringBuilder();
                while (true)
                {
                    if (AtEnd) throw Error("Unterminated string");
                    char c = text[pos++];
                    if (c == '"') return sb.ToString();
                    if (c != '\\') { sb.Append(c); continue; }

                    if (AtEnd) throw Error("Unterminated escape");
                    char e = text[pos++];
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (pos + 4 > text.Length) throw Error("Bad unicode escape");
                            sb.Append((char)int.Parse(text.Substring(pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                            pos += 4;
                            break;
                        default: throw Error("Bad escape '\\" + e + "'");
                    }
                }
            }

            private double ReadNumber()
            {
                int start = pos;
                // Fast exact path (Clinger): up to 15 significant digits and a
                // decimal exponent within +-22 -- one exact integer times or
                // divided by an exact power of ten, correctly rounded.
                {
                    int i = pos;
                    bool neg = false;
                    if (text[i] == '-') { neg = true; i++; }
                    long mant = 0;
                    int digits = 0, scale = 0;
                    bool any = false;
                    while (i < text.Length && text[i] >= '0' && text[i] <= '9')
                    {
                        if (digits < 16) { mant = mant * 10 + (text[i] - '0'); if (mant != 0) digits++; }
                        else scale++;
                        any = true; i++;
                    }
                    if (i < text.Length && text[i] == '.')
                    {
                        i++;
                        while (i < text.Length && text[i] >= '0' && text[i] <= '9')
                        {
                            if (digits < 16) { mant = mant * 10 + (text[i] - '0'); if (mant != 0) digits++; scale--; }
                            any = true; i++;
                        }
                    }
                    bool ok = any && digits <= 15;
                    if (ok && i < text.Length && (text[i] == 'e' || text[i] == 'E'))
                    {
                        i++;
                        bool eneg = false;
                        if (i < text.Length && (text[i] == '+' || text[i] == '-')) { eneg = text[i] == '-'; i++; }
                        int ex = 0, ed = 0;
                        while (i < text.Length && text[i] >= '0' && text[i] <= '9') { if (ex < 10000) ex = ex * 10 + (text[i] - '0'); ed++; i++; }
                        if (ed == 0) ok = false;
                        scale += eneg ? -ex : ex;
                    }
                    if (ok && (i >= text.Length || "0123456789+-.eE".IndexOf(text[i]) < 0))
                    {
                        double v = mant;
                        if (mant == 0) v = 0;
                        else if (scale >= 0 && scale <= 22) v *= Pow10[scale];
                        else if (scale < 0 && scale >= -22) v /= Pow10[-scale];
                        else ok = false;
                        if (ok) { pos = i; return neg ? -v : v; }
                    }
                }
                if (text[pos] == '-') pos++;
                while (pos < text.Length && "0123456789+-.eE".IndexOf(text[pos]) >= 0) pos++;
                string number = text.Substring(start, pos - start);
                if (!double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                    throw Error("Bad number '" + number + "'");
                return value;
            }
        }
    }
}
