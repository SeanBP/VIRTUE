using System.Collections.Generic;
using System.Text;

namespace VirtueCore.Shared
{
    // The Markdown subset in VIRTUE's text (text objects, labels, HUD text),
    // Pandoc's forms: **bold**, *italic*, ^superscript^, ~subscript~; \*, \^
    // and \~ the characters themselves. A marker without its closing one is
    // shown as written. Applied after a text's formulas are filled in
    // (TextFormula: a number never holds * ^ ~). New lines ("\n") pass
    // through.
    public static class TextMarkup
    {
        public struct Run
        {
            public string text;
            public bool bold, italic;
            public int script;   // +1 superscript, -1 subscript, 0 neither
        }

        private enum Kind { Text, Bold, Italic, Sup, Sub }

        private struct Token
        {
            public Kind kind;
            public string text;   // (as written, for an unpaired marker)
        }

        // Quick check: no markup or escapes in it.
        public static bool Plain(string s) => s.IndexOfAny(Marks) < 0;
        private static readonly char[] Marks = { '*', '^', '~', '\\' };

        public static List<Run> Parse(string s)
        {
            var tokens = new List<Token>();
            var sb = new StringBuilder();
            void Flush() { if (sb.Length > 0) { tokens.Add(new Token { kind = Kind.Text, text = sb.ToString() }); sb.Clear(); } }
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\' && i + 1 < s.Length && (s[i + 1] == '*' || s[i + 1] == '^' || s[i + 1] == '~' || s[i + 1] == '\\'))
                {
                    sb.Append(s[++i]);
                    continue;
                }
                Kind k;
                string written;
                if (c == '*' && i + 1 < s.Length && s[i + 1] == '*') { k = Kind.Bold; written = "**"; i++; }
                else if (c == '*') { k = Kind.Italic; written = "*"; }
                else if (c == '^') { k = Kind.Sup; written = "^"; }
                else if (c == '~') { k = Kind.Sub; written = "~"; }
                else { sb.Append(c); continue; }
                Flush();
                tokens.Add(new Token { kind = k, text = written });
            }
            Flush();

            // Markers paired in order, kind by kind; one left over is text.
            var count = new Dictionary<Kind, int>();
            foreach (Token t in tokens) if (t.kind != Kind.Text) count[t.kind] = count.TryGetValue(t.kind, out int n) ? n + 1 : 1;
            var seen = new Dictionary<Kind, int>();
            bool bold = false, italic = false;
            int script = 0;
            var runs = new List<Run>();
            void Add(string text)
            {
                if (text.Length == 0) return;
                if (runs.Count > 0)
                {
                    Run last = runs[runs.Count - 1];
                    if (last.bold == bold && last.italic == italic && last.script == script)
                    {
                        last.text += text;
                        runs[runs.Count - 1] = last;
                        return;
                    }
                }
                runs.Add(new Run { text = text, bold = bold, italic = italic, script = script });
            }
            foreach (Token t in tokens)
            {
                if (t.kind == Kind.Text) { Add(t.text); continue; }
                int at = seen.TryGetValue(t.kind, out int s0) ? s0 : 0;
                seen[t.kind] = at + 1;
                bool paired = at + 1 < count[t.kind] || at % 2 == 1;
                if (!paired) { Add(t.text); continue; }
                switch (t.kind)
                {
                    case Kind.Bold: bold = !bold; break;
                    case Kind.Italic: italic = !italic; break;
                    case Kind.Sup: script = script == 1 ? 0 : 1; break;
                    case Kind.Sub: script = script == -1 ? 0 : -1; break;
                }
            }
            return runs;
        }

        // Unicode's superscript and subscript characters (² ⁰ ⁺ ⁻ ₂ ...) as
        // their plain characters, raised or lowered like ^...^ and ~...~: a
        // system font may lack them (Android's has no ⁺ or ⁻, and "e⁻" showed
        // an empty box). `minus`: the character drawn for ⁻ and ₋.
        public static bool ScriptChar(char c, char minus, out char plain, out int script)
        {
            plain = c;
            script = 0;
            if (c < '\u00B2' || c > '\u208E') return false;
            switch (c)
            {
                case '\u00B2': plain = '2'; script = 1; return true;
                case '\u00B3': plain = '3'; script = 1; return true;
                case '\u00B9': plain = '1'; script = 1; return true;
                case '\u2070': plain = '0'; script = 1; return true;
                case '\u2071': plain = 'i'; script = 1; return true;
                case '\u207F': plain = 'n'; script = 1; return true;
            }
            int n;
            if (c >= '\u2074' && c <= '\u207E') { n = c - '\u2070'; script = 1; }
            else if (c >= '\u2080') { n = c - '\u2080'; script = -1; }
            else return false;
            plain = n < 10 ? (char)('0' + n) : n == 10 ? '+' : n == 11 ? minus : n == 12 ? '=' : n == 13 ? '(' : ')';
            return true;
        }

        public static bool HasScriptChars(string s)
        {
            foreach (char c in s)
                if (c >= '\u00B2' && ScriptChar(c, '-', out _, out _)) return true;
            return false;
        }

        // `runs` with those characters in runs of their own (the same list
        // when it has none). In a run already raised or lowered, only the
        // character changes.
        public static List<Run> Scripted(List<Run> runs, char minus)
        {
            bool any = false;
            foreach (Run r in runs) if (HasScriptChars(r.text)) { any = true; break; }
            if (!any) return runs;
            var result = new List<Run>();
            var sb = new StringBuilder();
            foreach (Run r in runs)
            {
                int script = r.script;
                sb.Clear();
                foreach (char c in r.text)
                {
                    int s = r.script;
                    char p = c;
                    if (ScriptChar(c, minus, out char plain, out int own)) { p = plain; if (r.script == 0) s = own; }
                    if (s != script && sb.Length > 0)
                    {
                        result.Add(new Run { text = sb.ToString(), bold = r.bold, italic = r.italic, script = script });
                        sb.Clear();
                    }
                    script = s;
                    sb.Append(p);
                }
                if (sb.Length > 0) result.Add(new Run { text = sb.ToString(), bold = r.bold, italic = r.italic, script = script });
            }
            return result;
        }

        // As TextMeshPro rich text: <b>, <i>, <sup>, <sub>; the text's own
        // "<" kept from being read as a tag.
        // minus: given, Unicode's superscript and subscript characters are
        // written as <sup> and <sub> of plain ones (Scripted).
        public static string ToRichText(string s, char minus = '\0')
        {
            var sb = new StringBuilder();
            List<Run> runs = Parse(s);
            if (minus != '\0') runs = Scripted(runs, minus);
            foreach (Run r in runs)
            {
                if (r.bold) sb.Append("<b>");
                if (r.italic) sb.Append("<i>");
                if (r.script > 0) sb.Append("<sup>");
                else if (r.script < 0) sb.Append("<sub>");
                sb.Append(r.text.Replace("<", "<noparse><</noparse>"));
                if (r.script > 0) sb.Append("</sup>");
                else if (r.script < 0) sb.Append("</sub>");
                if (r.italic) sb.Append("</i>");
                if (r.bold) sb.Append("</b>");
            }
            return sb.ToString();
        }

        // The text without markup (as shown, styles aside).
        public static string Stripped(string s)
        {
            var sb = new StringBuilder();
            foreach (Run r in Parse(s)) sb.Append(r.text);
            return sb.ToString();
        }
    }
}
