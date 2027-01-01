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

        // As TextMeshPro rich text: <b>, <i>, <sup>, <sub>; the text's own
        // "<" kept from being read as a tag.
        public static string ToRichText(string s)
        {
            var sb = new StringBuilder();
            foreach (Run r in Parse(s))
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
