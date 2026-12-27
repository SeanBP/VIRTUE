using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using VirtueCore.Events;

namespace VirtueCore.Shared
{
    // Scene files (*.vscene.json, format 4.0.0 with "library" and
    // "objects"): read by resolving every object -- its collections, the
    // library's defaults, params and functions -- into the plain objects the
    // rest of the loader (FileFormat.NormalizeModel / NormalizeEvents) takes,
    // so a scene is drawn by the same code as before.
    //
    // Resolution, per field of a leaf object (one that names no collection):
    //   the outermost object of its chain that gives it (an instance's
    //   fields beat its members'), then the library defaults entries for
    //   its type and a tag, a tag, its type (most specific first; among
    //   equals, the object's first listed tag first). "tags" is one label or
    //   a list; tours pick objects by them ("alias/tag").
    // Params merge name by name: library params, then defaults entries
    // (least specific first), then the chain from the leaf out. Positions
    // and rotations compose down the chain (as collections always did); a
    // chain without either takes the defaults entry's.
    //
    // An object is an event object if anything about it depends on time (a
    // "time" field, keyframes, or t in a formula once functions are written
    // out), wherever it is written; anything else is a model object. So a
    // still object inside an event is a model part shown with that event
    // ("model_components" of the event, or of the header when it's in every
    // event), and a moving top-level object is shown with every event.
    //
    // Types become the loader's object kinds:
    //   events: spheroid -> particles when its time is [start, end] or its
    //           position is keyframed, else hits; hexahedron -> hexahedrons;
    //           tube (a cone profile) -> jets; curve -> tracks, or lines
    //           when its position is a formula of s.
    //   models: spheroid, hexahedron, token as they are; tube (a 4-point
    //           profile, or a cone's 3) -> toroid; curve -> line.
    public static class SceneFormat
    {
        // A scene file: "library" or "objects" at the top, an "include" in
        // the header, or an event with "objects" (older files have none).
        public static bool IsScene(Dictionary<string, object> root)
        {
            if (root == null) return false;
            if (root.ContainsKey("library") || root.ContainsKey("objects")) return true;
            if (root.TryGetValue("header", out object h) && h is Dictionary<string, object> header && header.ContainsKey("include"))
                return true;
            if (root.TryGetValue("events", out object ev) && ev is List<object> events)
                foreach (object e in events)
                    if (e is Dictionary<string, object> d) return d.ContainsKey("objects");
            return false;
        }

        // Marks a translated root for FileFormat (list positions given).
        public const string Translated = "_scene";

        private const int MaxDepth = 8;
        private const double Forever = 1e30;

        // ------------------------------------------------------------ library

        private sealed class Library
        {
            public Dictionary<string, object> parameters;
            public readonly List<Dictionary<string, object>> entries = new List<Dictionary<string, object>>();
            public Dictionary<string, object> eventsEntry;
            public Dictionary<string, object> collections;
            public readonly Functions functions;
            private readonly Dictionary<string, Dictionary<string, object>[]> matching = new Dictionary<string, Dictionary<string, object>[]>();
            private readonly Dictionary<Dictionary<string, object>[], Dictionary<string, object>> entryParams =
                new Dictionary<Dictionary<string, object>[], Dictionary<string, object>>();   // (by reference)

            public Library(Dictionary<string, object> root)
            {
                var lib = root.TryGetValue("library", out object l) ? l as Dictionary<string, object> : null;
                if (lib == null) { functions = new Functions(null); return; }
                parameters = lib.TryGetValue("params", out object p) ? p as Dictionary<string, object> : null;
                collections = lib.TryGetValue("collections", out object c) ? c as Dictionary<string, object> : null;
                functions = new Functions(lib.TryGetValue("functions", out object f) ? f as Dictionary<string, object> : null);
                if (lib.TryGetValue("defaults", out object d) && d is List<object> list)
                    foreach (object o in list)
                    {
                        if (!(o is Dictionary<string, object> e))
                            throw new FormatException("library.defaults: each entry must be an object");
                        if (e.ContainsKey("group"))
                            throw new FormatException("library.defaults: \"group\" is now \"tags\"");
                        if (e.TryGetValue("tags", out object et) && !(et is string) &&
                            !(et is List<object> etl && etl.Count == 1 && etl[0] is string))
                            throw new FormatException("library.defaults: an entry's \"tags\" is one tag (a string)");
                        if (e.TryGetValue("type", out object t) && t as string == "events") eventsEntry = e;
                        else entries.Add(e);
                    }
            }

            public List<object> Members(string name)
            {
                if (collections == null || !collections.TryGetValue(name, out object def)) return null;
                if (def is List<object> l) return l;
                if (def is Dictionary<string, object>) return new List<object> { def };
                throw new FormatException("library.collections: \"" + name + "\" must be an object or a list of objects");
            }

            private static string EntryTag(Dictionary<string, object> e) =>
                !e.TryGetValue("tags", out object b) ? null : b is List<object> l ? l[0] as string : b as string;

            // Defaults entries for a type and tags, most specific first.
            public Dictionary<string, object>[] Matching(string type, List<string> tags)
            {
                string key = (type ?? "") + "\u0001" + (tags == null ? "" : string.Join("\u0001", tags));
                if (matching.TryGetValue(key, out var found)) return found;
                var out_ = new List<Dictionary<string, object>>();
                for (int spec = 3; spec >= 1; spec--)
                {
                    IEnumerable<string> gs = spec >= 2 ? (IEnumerable<string>)(tags ?? new List<string>()) : new string[] { null };
                    foreach (string g in gs)
                        foreach (var e in entries)
                        {
                            string et = e.TryGetValue("type", out object a) ? a as string : null;
                            string eg = EntryTag(e);
                            if (spec == 3 && g != null && et == type && eg == g) out_.Add(e);
                            else if (spec == 2 && g != null && et == null && eg == g) out_.Add(e);
                            else if (spec == 1 && et == type && eg == null) out_.Add(e);
                        }
                }
                found = out_.ToArray();
                matching[key] = found;
                return found;
            }

            // Library params and the entries' params (least specific first),
            // merged once per set of entries.
            public Dictionary<string, object> BaseParams(Dictionary<string, object>[] es)
            {
                // (es is Matching's own array for its type and tags: one per set)
                if (entryParams.TryGetValue(es, out var merged)) return merged;
                bool any = false;
                foreach (var e in es) if (e.ContainsKey("params")) { any = true; break; }
                if (!any) merged = parameters;
                else
                {
                    merged = parameters != null ? new Dictionary<string, object>(parameters) : new Dictionary<string, object>();
                    for (int i = es.Length - 1; i >= 0; i--)
                        if (es[i].TryGetValue("params", out object p) && p is Dictionary<string, object> pd)
                            foreach (var kv in pd) merged[kv.Key] = kv.Value;
                }
                entryParams[es] = merged;
                return merged;
            }
        }

        // ---------------------------------------------------------- functions

        // library.functions: "name(a, b)": "formula". Calls are written out
        // in place (each argument in parentheses), so the formula compiled is
        // plain arithmetic.
        private sealed class Functions
        {
            private readonly Dictionary<string, string[]> args = new Dictionary<string, string[]>();
            private readonly Dictionary<string, string> bodies = new Dictionary<string, string>();
            private readonly Dictionary<string, string> done = new Dictionary<string, string>();

            public bool Any => bodies.Count > 0;

            public Functions(Dictionary<string, object> defs, Functions under = null)
            {
                if (under != null)
                {
                    foreach (var kv in under.args) args[kv.Key] = kv.Value;
                    foreach (var kv in under.bodies) bodies[kv.Key] = kv.Value;
                }
                if (defs == null) return;
                foreach (var kv in defs)
                {
                    string sig = kv.Key.Trim();
                    int open = sig.IndexOf('(');
                    if (open <= 0 || !sig.EndsWith(")") || !(kv.Value is string body))
                        throw new FormatException("library.functions: \"" + kv.Key + "\" must be name(args): \"formula\"");
                    string name = sig.Substring(0, open).Trim();
                    string inner = sig.Substring(open + 1, sig.Length - open - 2).Trim();
                    args[name] = inner.Length == 0 ? new string[0] : Array.ConvertAll(inner.Split(','), s => s.Trim());
                    bodies[name] = body;
                }
            }

            public string Inline(string text)
            {
                if (bodies.Count == 0 || text == null) return text;
                if (done.TryGetValue(text, out string r)) return r;
                r = Expand(text, 0);
                done[text] = r;
                return r;
            }

            private string Expand(string text, int depth)
            {
                if (depth > 16) throw new FormatException("library.functions: calls nested too deep (does a function call itself?)");
                var sb = new StringBuilder(text.Length * 2);
                int i = 0;
                while (i < text.Length)
                {
                    char ch = text[i];
                    if (char.IsLetter(ch) || ch == '_')
                    {
                        int start = i;
                        while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
                        string name = text.Substring(start, i - start);
                        int j = i;
                        while (j < text.Length && text[j] == ' ') j++;
                        if (bodies.ContainsKey(name) && j < text.Length && text[j] == '(')
                        {
                            List<string> given = Arguments(text, j, out int after);
                            string[] want = args[name];
                            if (given.Count != want.Length)
                                throw new FormatException("library.functions: " + name + " takes " + want.Length + " arguments, given " + given.Count);
                            var values = new Dictionary<string, string>();
                            for (int k = 0; k < want.Length; k++) values[want[k]] = "(" + Expand(given[k], depth + 1) + ")";
                            string body = Expand(bodies[name], depth + 1);
                            sb.Append('(').Append(values.Count == 0 ? body : Replace(body, values)).Append(')');
                            i = after;
                            continue;
                        }
                        sb.Append(name);
                        continue;
                    }
                    sb.Append(ch);
                    i++;
                }
                return sb.ToString();
            }

            private static List<string> Arguments(string text, int open, out int after)
            {
                var list = new List<string>();
                int depth = 0, from = open + 1;
                for (int i = open; i < text.Length; i++)
                {
                    char c = text[i];
                    if (c == '(') depth++;
                    else if (c == ')')
                    {
                        depth--;
                        if (depth == 0)
                        {
                            string last = text.Substring(from, i - from);
                            if (last.Trim().Length > 0 || list.Count > 0) list.Add(last);
                            after = i + 1;
                            return list;
                        }
                    }
                    else if (c == ',' && depth == 1)
                    {
                        list.Add(text.Substring(from, i - from));
                        from = i + 1;
                    }
                }
                throw new FormatException("unbalanced parentheses in \"" + text + "\"");
            }
        }

        // Names in a formula replaced by text (whole names only).
        private static string Replace(string text, Dictionary<string, string> values)
        {
            var sb = new StringBuilder(text.Length + 16);
            int i = 0;
            while (i < text.Length)
            {
                char ch = text[i];
                if (char.IsLetter(ch) || ch == '_')
                {
                    int start = i;
                    while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_')) i++;
                    string name = text.Substring(start, i - start);
                    // (Math.x and a number's exponent aren't names)
                    bool dotted = start > 0 && text[start - 1] == '.';
                    sb.Append(!dotted && values.TryGetValue(name, out string v) ? v : name);
                    continue;
                }
                if (char.IsDigit(ch) || (ch == '.' && i + 1 < text.Length && char.IsDigit(text[i + 1])))
                {
                    // a number, with its exponent (1e-3)
                    while (i < text.Length && (char.IsDigit(text[i]) || text[i] == '.')) sb.Append(text[i++]);
                    if (i < text.Length && (text[i] == 'e' || text[i] == 'E') && i + 1 < text.Length &&
                        (char.IsDigit(text[i + 1]) || ((text[i + 1] == '-' || text[i + 1] == '+') && i + 2 < text.Length && char.IsDigit(text[i + 2]))))
                    {
                        sb.Append(text[i++]);
                        if (text[i] == '-' || text[i] == '+') sb.Append(text[i++]);
                        while (i < text.Length && char.IsDigit(text[i])) sb.Append(text[i++]);
                    }
                    continue;
                }
                sb.Append(ch);
                i++;
            }
            return sb.ToString();
        }

        // Whether a formula uses a name (whole names only).
        private static bool Uses(string text, string name)
        {
            int i = 0;
            while ((i = text.IndexOf(name, i, StringComparison.Ordinal)) >= 0)
            {
                bool before = i > 0 && (char.IsLetterOrDigit(text[i - 1]) || text[i - 1] == '_' || text[i - 1] == '.');
                int e = i + name.Length;
                bool after = e < text.Length && (char.IsLetterOrDigit(text[e]) || text[e] == '_');
                // (a number's exponent: 1e5 isn't the name e)
                if (!before && !after) return true;
                i = e;
            }
            return false;
        }

        // ------------------------------------------------------------- leaves

        private sealed class Leaf
        {
            public string type;
            public List<string> tags;                 // null: none
            public object tagsGiven;                  // as given
            public Dictionary<string, object> fields; // resolved (no position, rotation, params, type, tags)
            public Dictionary<string, object> parameters;
            public object position;                   // composed; null: none
            // (when position is a formula plus a fixed step, the formula and
            // the step apart: a collection's members then share one path)
            public object sharedPosition;
            public List<object> step;
            public object rotation;
            public int top;
        }

        private sealed class Resolver
        {
            private readonly Library lib;
            private readonly double rad;
            private readonly List<Dictionary<string, object>> chain = new List<Dictionary<string, object>>();
            private readonly Context cx;
            private Dictionary<string, object>[] lastEs;
            private string lastType;
            private object lastTags;
            private List<string> lastTagList;
            public Resolver(Context cx) { lib = cx.lib; rad = cx.rad; this.cx = cx; }

            private object Pos(Dictionary<string, object> n, string where) =>
                n.TryGetValue("position", out object v) ? cx.Array(v, 3, "position", where) : null;
            private object Rot(Dictionary<string, object> n, string where) =>
                n.TryGetValue("rotation", out object v) ? cx.Array(v, 3, "rotation", where) : null;

            // Every leaf of a top-level object, in order.
            public void Leaves(Dictionary<string, object> obj, int top, string where, Action<Leaf> take, Action<Dictionary<string, object>> missing = null)
            {
                chain.Clear();
                Walk(obj, top, where, take, missing, 0);
            }

            private void Walk(Dictionary<string, object> node, int top, string where, Action<Leaf> take,
                Action<Dictionary<string, object>> missing, int depth)
            {
                chain.Add(node);
                try
                {
                    if (!node.TryGetValue("collection", out object cv))
                    {
                        take(Make(top, where));
                        return;
                    }
                    if (!(cv is string name) || name.Trim().Length == 0)
                        throw new FormatException(where + ": \"collection\" must be a collection's name");
                    name = name.Trim();
                    if (depth >= MaxDepth)
                        throw new FormatException(where + ": collections nested more than " + MaxDepth + " deep (does \"" + name + "\" contain itself?)");
                    List<object> members = lib.Members(name);
                    if (members == null)
                    {
                        if (missing != null && depth == 0) { missing(node); return; }
                        throw new FormatException(where + ": no collection named \"" + name + "\" in library.collections");
                    }
                    for (int k = 0; k < members.Count; k++)
                    {
                        if (!(members[k] is Dictionary<string, object> m))
                            throw new FormatException("library.collections: \"" + name + "\" must hold objects");
                        // (which member: added to the message only when there is one)
                        try { Walk(m, top, where, take, missing, depth + 1); }
                        catch (FormatException e) when (e.Message.StartsWith(where, StringComparison.Ordinal))
                        {
                            throw new FormatException(where + " (collection \"" + name + "\"" + (members.Count > 1 ? ", member " + k : "") + ")" +
                                e.Message.Substring(where.Length), e);
                        }
                    }
                }
                finally { chain.RemoveAt(chain.Count - 1); }
            }

            private static readonly HashSet<string> NotFields = new HashSet<string>
                { "collection", "position", "rotation", "params", "type", "tags" };

            // "tags": one label or a list of labels (null: none).
            private static List<string> TagList(object given, string where)
            {
                if (given == null) return null;
                if (given is string s) return s.Trim().Length > 0 ? new List<string> { s.Trim() } : null;
                if (!(given is List<object> l)) throw new FormatException(where + ": \"tags\" must be a label or a list of labels");
                var tags = new List<string>(l.Count);
                foreach (object x in l)
                {
                    if (!(x is string t)) throw new FormatException(where + ": \"tags\" must be a label or a list of labels");
                    if (t.Trim().Length > 0 && !tags.Contains(t.Trim())) tags.Add(t.Trim());
                }
                return tags.Count > 0 ? tags : null;
            }

            private Leaf Make(int top, string where)
            {
                Leaf leaf = MakeCore(top, where);
                if (chain.Count == 1)
                    foreach (string k in NotFields) leaf.fields.Remove(k);
                // "glow": true, false, a number from 0 to 1 or a formula (of t:
                // an animated object; its value kept within 0 to 1),
                // spheroids and curves only (FileFormat.ReadGlow reads it)
                if (leaf.fields.TryGetValue("glow", out object glow))
                {
                    string type = leaf.type.Trim().ToLowerInvariant();
                    if (type == "hexahedron" || type == "tube")
                        throw new FormatException(where + ": " + FileFormat.GlowOnlyMessage);
                    if (!(glow is bool) && !(glow is string) && !(glow is double d && d >= 0.0 && d <= 1.0))
                        throw new FormatException(where + ": \"glow\" must be true, false, a number from 0 to 1 or a formula (one value)");
                }
                return leaf;
            }

            private Leaf MakeCore(int top, string where)
            {
                var leaf = new Leaf { top = top };
                for (int i = chain.Count - 1; i >= 0; i--)
                    if (chain[i].TryGetValue("type", out object t)) { leaf.type = t as string; break; }
                if (leaf.type == null) throw new FormatException(where + ": no \"type\" (on the object or its collection)");
                foreach (var n in chain)
                {
                    if (n.TryGetValue("tags", out object g)) { leaf.tagsGiven = g; break; }
                    if (n.ContainsKey("group")) throw new FormatException(where + ": \"group\" is now \"tags\"");
                }
                // (neighbours mostly share their type and tags)
                Dictionary<string, object>[] es;
                if (lastEs != null && leaf.type == lastType &&
                    (ReferenceEquals(leaf.tagsGiven, lastTags) || leaf.tagsGiven is string tagNow && lastTags is string tagBefore && tagNow == tagBefore))
                {
                    es = lastEs;
                    leaf.tags = lastTagList;
                }
                else
                {
                    leaf.tags = TagList(leaf.tagsGiven, where);
                    es = lib.Matching(leaf.type, leaf.tags);
                    lastEs = es; lastType = leaf.type; lastTags = leaf.tagsGiven; lastTagList = leaf.tags;
                }

                // fields: outermost first, then the entries (an object outside
                // collections is used as it is: the file's tree is only read once)
                Dictionary<string, object> fields;
                if (chain.Count == 1) fields = chain[0];
                else
                {
                    fields = new Dictionary<string, object>();
                    foreach (var n in chain)
                        foreach (var kv in n)
                            if (!NotFields.Contains(kv.Key) && !fields.ContainsKey(kv.Key)) fields[kv.Key] = kv.Value;
                }
                foreach (var e in es)
                    foreach (var kv in e)
                        if (!NotFields.Contains(kv.Key) && !fields.ContainsKey(kv.Key)) fields[kv.Key] = kv.Value;
                leaf.fields = fields;

                // params: base (library, entries), then the chain from the leaf out
                Dictionary<string, object> ps = lib.BaseParams(es);
                bool own = false;
                foreach (var n in chain) if (n.ContainsKey("params")) { own = true; break; }
                if (own)
                {
                    var merged = ps != null ? new Dictionary<string, object>(ps) : new Dictionary<string, object>();
                    for (int i = chain.Count - 1; i >= 0; i--)
                        if (chain[i].TryGetValue("params", out object p))
                        {
                            if (!(p is Dictionary<string, object> pd))
                                throw new FormatException(where + ": \"params\" must be an object of named numbers");
                            foreach (var kv in pd) merged[kv.Key] = kv.Value;
                        }
                    ps = merged;
                }
                leaf.parameters = ps;

                // position and rotation: composed from the leaf out
                bool anyPos = false, anyRot = false;
                foreach (var n in chain) { anyPos |= n.ContainsKey("position"); anyRot |= n.ContainsKey("rotation"); }
                if (!anyPos && !anyRot)
                {
                    foreach (var e in es) if (e.ContainsKey("position")) { leaf.position = Pos(e, where); break; }
                    foreach (var e in es) if (e.ContainsKey("rotation")) { leaf.rotation = Rot(e, where); break; }
                    return leaf;
                }
                object pos = null, rot = null;
                object shared = null;      // (see Leaf.sharedPosition)
                List<object> step = null;
                for (int i = chain.Count - 1; i >= 0; i--)
                {
                    var n = chain[i];
                    object np = Pos(n, where);
                    object nr = Rot(n, where);
                    if (i == chain.Count - 1) { pos = np; rot = nr; continue; }
                    // (a fixed step from a formula of t: kept apart while it is the last place added)
                    if (np != null) { shared = null; step = null; }
                    if (np is List<object> npl && !(Numbers(np, 3) is double[]) && pos is List<object> pl && Numbers(pos, 3) is double[] pn &&
                        (pn[0] != 0 || pn[1] != 0 || pn[2] != 0) && (nr == null || Numbers(nr, 3) is double[] ne && ne[0] == 0 && ne[1] == 0 && ne[2] == 0))
                    {
                        shared = npl;
                        step = pl;
                    }
                    Quaternion? turn = null;
                    if (nr != null)
                    {
                        if (!(Numbers(nr, 3) is double[] e))
                            throw new FormatException(where + ": a collection's object can't have a rotation that changes (a formula of t)");
                        if (e[0] != 0 || e[1] != 0 || e[2] != 0) turn = ToUnity(e, rad);
                        if (rot != null)
                        {
                            if (!(Numbers(rot, 3) is double[] me))
                                throw new FormatException(where + ": a member turned by its collection's object can't have a rotation that changes");
                            if (turn.HasValue) rot = FromUnity(turn.Value * ToUnity(me, rad), rad);
                        }
                        else rot = nr;
                    }
                    pos = Turned(pos, turn, where);
                    pos = pos == null ? np : np == null ? pos : Add(np, pos, where);
                }
                if (!anyPos) foreach (var e in es) if (e.ContainsKey("position")) { pos = Pos(e, where); break; }
                if (!anyRot) foreach (var e in es) if (e.ContainsKey("rotation")) { rot = Rot(e, where); break; }
                leaf.position = pos;
                if (shared != null && anyPos) { leaf.sharedPosition = shared; leaf.step = step; }
                leaf.rotation = rot;
                return leaf;
            }
        }

        // -------------------------------------------------------- placement

        private static double[] Numbers(object v, int n)
        {
            if (!(v is List<object> l) || l.Count != n) return null;
            var d = new double[n];
            for (int i = 0; i < n; i++) { if (!(l[i] is double x)) return null; d[i] = x; }
            return d;
        }

        // As FileFormat: a file rotation (x, y, z) is Unity's Euler(x, -y, z)
        // and a point (x, y, z) is (-x, y, z).
        private static Quaternion ToUnity(double[] e, double rad)
        {
            double f = rad * 180.0 / Math.PI;
            return Quaternion.Euler((float)(e[0] * f), (float)(-e[1] * f), (float)(e[2] * f));
        }

        private static List<object> FromUnity(Quaternion q, double rad)
        {
            Vector3 v = q.eulerAngles;
            double f = Math.PI / 180.0 / rad;
            return new List<object> { Tidy(v.x * f), Tidy(-v.y * f), Tidy(v.z * f) };
        }

        private static double Tidy(double x) => Math.Round(x, 6);

        private static object Turned(object pos, Quaternion? turn, string where)
        {
            if (!turn.HasValue || pos == null) return pos;
            if (!(Numbers(pos, 3) is double[] p))
                throw new FormatException(where + ": a member's position that changes can't be turned (its collection's object has a rotation)");
            Vector3 r = turn.Value * new Vector3((float)-p[0], (float)p[1], (float)p[2]);
            return new List<object> { Tidy(-r.x), Tidy(r.y), Tidy(r.z) };
        }

        // Two places added: points, formulas, or keyframes and a point.
        private static object Add(object a, object b, string where)
        {
            if (a is Dictionary<string, object> ka) return AddKeys(ka, b, where);
            if (b is Dictionary<string, object> kb) return AddKeys(kb, a, where);
            if (!(a is List<object> la) || la.Count != 3 || !(b is List<object> lb) || lb.Count != 3)
                throw new FormatException(where + ": a position must be [x, y, z]");
            var sum = new List<object>(3);
            for (int i = 0; i < 3; i++) sum.Add(AddOne(la[i], lb[i]));
            return sum;
        }

        private static object AddOne(object a, object b)
        {
            if (a is double x && b is double y) return x + y;
            if (b is double y0 && y0 == 0) return a;
            if (a is double x0 && x0 == 0) return b;
            string sa = a is double da ? da.ToString("R", CultureInfo.InvariantCulture) : "(" + a + ")";
            if (b is double db)
                return sa + (db < 0 ? "-" : "+") + Math.Abs(db).ToString("R", CultureInfo.InvariantCulture);
            return sa + "+(" + b + ")";
        }

        private static Dictionary<string, object> AddKeys(Dictionary<string, object> keyed, object point, string where)
        {
            if (!(Numbers(point, 3) is double[] p))
                throw new FormatException(where + ": keyframes can only be moved by a fixed position");
            var copy = new Dictionary<string, object>(keyed);
            if (!(keyed.TryGetValue("keys", out object kv) && kv is List<object> keys))
                throw new FormatException(where + ": \"keys\" must be a list of [t, x, y, z]");
            var moved = new List<object>(keys.Count);
            foreach (object k in keys)
            {
                if (!(k is List<object> row) || row.Count != 4)
                    throw new FormatException(where + ": each position key must be [t, x, y, z]");
                var r = new List<object>(4) { row[0] };
                for (int i = 0; i < 3; i++) r.Add(AddOne(row[i + 1], p[i]));
                moved.Add(r);
            }
            copy["keys"] = moved;
            return copy;
        }

        // ------------------------------------------------------- formula help

        private sealed class Context
        {
            public Library lib;
            public Functions fn;  // the library's, or an event's on top of them
            public double c;     // the speed of light in file units
            public double rad;

            // A field of several values given as one formula: a function
            // returning an array ("position": "orbit(1, 2)") becomes its
            // values; anything else is returned as it is.
            public object Array(object v, int n, string field, string where)
            {
                if (!(v is string s) || !fn.Any) return v;
                string r = fn.Inline(s).Trim();
                while (r.Length >= 2 && r[0] == '(' && Closes(r, 0) == r.Length - 1) r = r.Substring(1, r.Length - 2).Trim();
                if (r.Length < 2 || r[0] != '[') return v;
                if (Closes(r, 0) != r.Length - 1)
                    throw new FormatException(where + ", " + field + ": arrays can't be indexed or used in arithmetic (" + s + ")");
                var parts = new List<object>();
                int depth = 0, from = 1;
                for (int i = 1; i < r.Length - 1; i++)
                {
                    char ch = r[i];
                    if (ch == '(' || ch == '[') depth++;
                    else if (ch == ')' || ch == ']') depth--;
                    else if (ch == ',' && depth == 0) { parts.Add(r.Substring(from, i - from).Trim()); from = i + 1; }
                }
                parts.Add(r.Substring(from, r.Length - 1 - from).Trim());
                if (n > 0 && parts.Count != n && !(n == 4 && parts.Count == 3))
                    throw new FormatException(where + ", " + field + ": " + s + " gives " + parts.Count + " values, " + n + " needed");
                for (int i = 0; i < parts.Count; i++)
                    if (double.TryParse((string)parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) parts[i] = d;
                return parts;
            }

            // Where the bracket at i closes, or -1.
            private static int Closes(string r, int i)
            {
                int depth = 0;
                for (int j = i; j < r.Length; j++)
                {
                    char ch = r[j];
                    if (ch == '(' || ch == '[') depth++;
                    else if (ch == ')' || ch == ']') { depth--; if (depth == 0) return j; }
                }
                return -1;
            }
            public Dictionary<string, double> Constants(Dictionary<string, object> ps, string where)
            {
                var k = new Dictionary<string, double> { { "C", c }, { "c", c } };
                if (ps != null)
                    foreach (var kv in ps)
                    {
                        if (!(kv.Value is double v))
                            throw new FormatException(where + ": param \"" + kv.Key + "\" must be a number");
                        k[kv.Key] = v;
                    }
                return k;
            }
        }

        // A value with the library's functions written out, and time[0] /
        // time[1] as the params __t0 / __t1.
        private static object Inline(object v, Context cx, ref bool usesTime)
        {
            if (v is string s)
            {
                s = cx.fn.Inline(s);
                if (s.IndexOf("time[", StringComparison.Ordinal) >= 0)
                {
                    s = s.Replace("time[0]", "__t0").Replace("time[1]", "__t1");
                    usesTime = true;
                }
                return s;
            }
            if (v is List<object> l)
            {
                List<object> o = null;
                for (int i = 0; i < l.Count; i++)
                {
                    object x = Inline(l[i], cx, ref usesTime);
                    if (!ReferenceEquals(x, l[i]) && !(x is string xs && l[i] is string ls && xs == ls))
                        (o ??= new List<object>(l))[i] = x;
                    else if (o != null) o[i] = x;
                }
                return o ?? l;
            }
            return v;
        }

        // The number a formula without t gives.
        private static double Evaluate(object v, Dictionary<string, double> k, string where)
        {
            if (v is double d) return d;
            if (v is string s)
            {
                try { return PathExpression.Compile(s, k)(0.0); }
                catch (FormatException e) { throw new FormatException(where + ": " + e.Message); }
            }
            throw new FormatException(where + ": a number or formula is needed");
        }

        private static bool AnyString(object v)
        {
            if (v is string) return true;
            if (v is List<object> l) foreach (object x in l) if (AnyString(x)) return true;
            return false;
        }

        private static bool UsesName(object v, string name)
        {
            if (v is string s) return Uses(s, name);
            if (v is List<object> l) foreach (object x in l) if (UsesName(x, name)) return true;
            return false;
        }

        // ---------------------------------------------------- time dependence

        // Fields that hold text, not formulas.
        private static readonly HashSet<string> NotFormulas = new HashSet<string>
            { "name", "type", "tags", "collection", "interp", "text", "file" };

        // Formulas already looked at (with the functions in use: cleared
        // when they change, as paths are).
        [ThreadStatic] private static Dictionary<string, bool> timedText;

        // Whether anything about a leaf depends on time: a "time" field,
        // keyframes, or t (or time[..]) in any formula once its functions are
        // written out. Such a leaf is an event object; any other a model one.
        private static bool Timed(Leaf leaf, Context cx)
        {
            if (leaf.fields.ContainsKey("time") || leaf.position is Dictionary<string, object>) return true;
            if (TimedValue(leaf.position, cx) || TimedValue(leaf.rotation, cx)) return true;
            foreach (var kv in leaf.fields)
                if (!NotFormulas.Contains(kv.Key) && TimedValue(kv.Value, cx)) return true;
            return false;
        }

        private static bool TimedValue(object v, Context cx)
        {
            switch (v)
            {
                case string s:
                    timedText ??= new Dictionary<string, bool>();
                    if (timedText.TryGetValue(s, out bool known)) return known;
                    string r = cx.fn.Inline(s);
                    bool timed = Uses(r, "t") || r.IndexOf("time[", StringComparison.Ordinal) >= 0;
                    timedText[s] = timed;
                    return timed;
                case List<object> l:
                    foreach (object x in l) if (!(x is double) && TimedValue(x, cx)) return true;
                    return false;
                case Dictionary<string, object> d:
                    foreach (var kv in d) if (TimedValue(kv.Value, cx)) return true;
                    return false;
                default:
                    return false;
            }
        }

        private static Dictionary<string, object> WithTimes(Dictionary<string, object> ps, object time)
        {
            var p = ps != null ? new Dictionary<string, object>(ps) : new Dictionary<string, object>();
            if (time is List<object> tl && tl.Count == 2) { p["__t0"] = tl[0]; p["__t1"] = tl[1]; }
            else if (time is double td) { p["__t0"] = td; p["__t1"] = Forever; }
            else { p["__t0"] = 0.0; p["__t1"] = Forever; }
            return p;
        }

        // ------------------------------------------------------------ models

        // Reads an include of the file at `from`: its text, and its full path
        // (which must be checked to stay inside its place).
        public delegate string IncludeReader(string from, string file, out string full);

        public const int MaxIncludeDepth = 8;
        private const string Moving = "_moving";   // (an included file's header: it has moving objects)
        public const int MaxParts = 2000000;

        public static Dictionary<string, object> ToOldModel(Dictionary<string, object> root) =>
            ToOldModel(root, null, null);

        // A model scene as the old model layout. Its includes are read with
        // `read` (relative to `path`) and their parts added, placed by the
        // include's position, rotation and scale, labeled "alias/label" for
        // tours ("alias/" when unlabeled) and numbered "alias/<object>".
        public static Dictionary<string, object> ToOldModel(Dictionary<string, object> root, string path, IncludeReader read) =>
            ToOldModel(root, path, read, new List<string>(), 0.0);

        // topScale: the opened file's header scale (Unity units per metre),
        // 0 for the opened file itself.
        private static Dictionary<string, object> ToOldModel(Dictionary<string, object> root, string path, IncludeReader read, List<string> chainOfFiles,
                                                             double topScale)
        {
            var header = root.TryGetValue("header", out object h) ? h as Dictionary<string, object> : null;
            if (header == null) throw new FormatException("the file has no \"header\"");
            if (chainOfFiles.Count == 0) topScale = HeaderScale(header);
            Dictionary<string, object> old = ToOldModelOwn(root, header, out bool moving);
            var oldHeader = (Dictionary<string, object>)old["header"];
            // Moving objects (its own or its includes') are the event menu's:
            // header.scene_moving asks the loader to read the scene's event
            // side too, even with no events (one unnamed event plays them).
            void Done()
            {
                oldHeader.Remove(Moving);
                if (moving) oldHeader[chainOfFiles.Count == 0 ? "scene_moving" : Moving] = true;
            }
            if (!(header.TryGetValue("include", out object iv) && iv is List<object> includes) || includes.Count == 0)
            {
                Done();
                return old;
            }
            if (read == null || path == null) throw new FormatException("header.include: this build can't read included files yet");
            var components = (List<object>)old["components"];
            double rad = AngleRad(header), unity = UnityPerUnit(header, chainOfFiles.Count == 0, topScale);
            var aliases = new HashSet<string>(StringComparer.Ordinal);
            for (int n = 0; n < includes.Count; n++)
            {
                string where = "header.include " + n;
                if (!(includes[n] is Dictionary<string, object> inc) || !(inc.TryGetValue("file", out object fv) && fv is string file))
                    throw new FormatException(where + ": needs {\"file\": ..., \"as\": ...}");
                if (!(inc.TryGetValue("as", out object av) && av is string alias) || alias.Trim().Length == 0)
                    throw new FormatException(where + ": needs \"as\" (the name tours use for it)");
                alias = alias.Trim();
                if (alias.StartsWith("/") || alias.EndsWith("/") || alias == "*")
                    throw new FormatException(where + ": \"as\" can't start or end with \"/\" or be \"*\"");
                if (!aliases.Add(alias)) throw new FormatException(where + ": two includes named \"" + alias + "\"");
                if (chainOfFiles.Count + 1 >= MaxIncludeDepth)
                    throw new FormatException(where + ": includes nested more than " + MaxIncludeDepth + " deep");
                string text = read(path, file, out string full);
                foreach (string p in chainOfFiles)
                    if (string.Equals(p, full, StringComparison.OrdinalIgnoreCase))
                        throw new FormatException(where + ": \"" + file + "\" includes itself (" + string.Join(" -> ", chainOfFiles) + " -> " + full + ")");
                if (!(MiniJson.Parse(text) is Dictionary<string, object> incRoot) || !IsScene(incRoot))
                    throw new FormatException(where + ": \"" + file + "\" isn't a scene file");
                var chain2 = new List<string>(chainOfFiles) { path };
                Dictionary<string, object> incOld;
                try { incOld = ToOldModel(incRoot, full, read, chain2, topScale); }
                catch (FormatException e) { throw new FormatException("\"" + file + "\": " + e.Message, e); }
                if (incOld["header"] is Dictionary<string, object> ih && ih.ContainsKey(Moving)) moving = true;
                var incHeader = (Dictionary<string, object>)incRoot["header"];
                double incRad = AngleRad(incHeader);
                double s = 1.0;
                if (inc.TryGetValue("scale", out object sv))
                {
                    if (!(sv is double sd) || !(sd > 0) || double.IsInfinity(sd)) throw new FormatException(where + ": \"scale\" must be a number above 0");
                    s = sd;
                }
                // (an included file with no units is in Unity units: the same
                // size in any scene, whatever its unit and scale; files with
                // units keep their unit ratio, as before)
                if (!HasUnits(incHeader)) s /= unity;
                else if (chainOfFiles.Count > 0 && !HasUnits(header)) s *= MetresPer(incHeader) * topScale;
                else s *= MetresPer(incHeader) / MetresPer(header);
                double[] off = inc.TryGetValue("position", out object pv) ? Numbers(pv, 3) : new double[3];
                double[] turnE = inc.TryGetValue("rotation", out object rv) ? Numbers(rv, 3) : new double[3];
                if (off == null || turnE == null) throw new FormatException(where + ": \"position\" and \"rotation\" must be three numbers");
                Quaternion turn = ToUnity(turnE, rad);
                string esc = EscapeRef(alias);
                foreach (object co in (List<object>)incOld["components"])
                {
                    if (!(co is Dictionary<string, object> c)) continue;
                    if (components.Count >= MaxParts) throw new FormatException(where + ": more than " + MaxParts + " parts with its includes");
                    PlaceIncluded(c, off, turn, s, incRad, rad, where);
                    // labels and numbers through the alias
                    string own = c.TryGetValue("include_ref", out object ir) ? ir as string : null;
                    string g = c.TryGetValue("group", out object gv) && gv is string gs ? gs : "";
                    double top = c.TryGetValue("list_position", out object lp) && lp is double d ? d : -1;
                    // (own != null: the part's labels already went through an alias)
                    c["group"] = own != null ? esc + "/" + g : esc + "/" + EscapeRef(g);
                    if (c.TryGetValue("tags", out object tv) && tv is List<object> tl)
                    {
                        var through = new List<object>(tl.Count);
                        foreach (object t in tl) through.Add(own != null ? esc + "/" + t : esc + "/" + EscapeRef(t as string));
                        c["tags"] = through;
                    }
                    c["include_ref"] = own != null ? esc + "/" + own : esc + "/" + ((int)top).ToString(CultureInfo.InvariantCulture);
                    c["list_position"] = -1.0;
                    components.Add(c);
                }
            }
            Done();
            return old;
        }

        private static double MetresPer(Dictionary<string, object> header)
        {
            string unit = header.TryGetValue("units", out object u) && u is Dictionary<string, object> units &&
                          units.TryGetValue("length", out object l) && l is string ls ? ls : "m";
            double m = EventHeaderMath.LengthUnitToScale(unit);
            return m > 0 ? m : 1.0;
        }

        // Whether a file declares units (header "units" at all).
        private static bool HasUnits(Dictionary<string, object> header) => header.ContainsKey("units");

        // The header's scale (Unity units per metre), 1 if it gives none.
        private static double HeaderScale(Dictionary<string, object> header) =>
            header.TryGetValue("scale", out object v) && v is double d && d > 0 && !double.IsInfinity(d) ? d : 1.0;

        // Unity units per one of a file's length units, as the loader builds
        // the opened file (its unit times its header scale). An included file
        // is at the opened file's scale; one with no units is in Unity units.
        private static double UnityPerUnit(Dictionary<string, object> header, bool opened, double topScale) =>
            !opened && !HasUnits(header) ? 1.0 : MetresPer(header) * topScale;

        // An included part in the includer's frame: scaled, turned and moved
        // (as a collection instance places its members), in the includer's
        // angle unit.
        private static void PlaceIncluded(Dictionary<string, object> c, double[] off, Quaternion turn, double s, double incRad, double rad, string where)
        {
            string type = c.TryGetValue("type", out object tv) ? tv as string : "";
            if (type == "line")
            {
                foreach (string k in new[] { "start", "end" })
                    if (c.TryGetValue(k, out object e)) c[k] = Moved(e, off, turn, s, where);
                foreach (string k in new[] { "thickness", "width" })
                    if (c.TryGetValue(k, out object w) && w is double wd) c[k] = wd * s;
                return;
            }
            c["position"] = Moved(c.TryGetValue("position", out object p) ? p : new List<object> { 0.0, 0.0, 0.0 }, off, turn, s, where);
            double[] e0 = c.TryGetValue("rotation", out object r) ? Numbers(r, 3) : new double[3];
            if (e0 == null) throw new FormatException(where + ": an included part's rotation must be numbers");
            for (int i = 0; i < 3; i++) e0[i] *= incRad / rad;
            c["rotation"] = FromUnity(turn * ToUnity(e0, rad), rad);
            if (s == 1.0) return;
            switch (type)
            {
                case "spheroid":
                case "token":
                    if (c.TryGetValue("size", out object sz)) c["size"] = Scaled(sz, s);
                    break;
                case "hexahedron":
                    if (c.TryGetValue("vertices", out object vs)) c["vertices"] = Scaled(vs, s);
                    break;
                case "toroid":
                    foreach (string k in new[] { "length", "inner_offset" })
                        if (c.TryGetValue(k, out object v)) c[k] = Scaled(v, s);
                    if (c.TryGetValue("radii", out object rr) && rr is Dictionary<string, object> radii)
                        foreach (string k in new List<string>(radii.Keys)) radii[k] = Scaled(radii[k], s);
                    break;
            }
        }

        private static object Moved(object point, double[] off, Quaternion turn, double s, string where)
        {
            if (!(Numbers(point, 3) is double[] p)) throw new FormatException(where + ": an included part's place must be numbers");
            var scaled = new List<object> { p[0] * s, p[1] * s, p[2] * s };
            var t = (List<object>)(Turned(scaled, turn, where) ?? scaled);
            return new List<object> { (double)t[0] + off[0], (double)t[1] + off[1], (double)t[2] + off[2] };
        }

        private static object Scaled(object v, double s)
        {
            if (v is double d) return d * s;
            if (v is List<object> l)
            {
                var o = new List<object>(l.Count);
                foreach (object x in l) o.Add(Scaled(x, s));
                return o;
            }
            return v;
        }

        // ---- tour references: "/" separates aliases, "//" is a slash of the label's own

        public static string EscapeRef(string label) => (label ?? "").Replace("/", "//");

        public static List<string> SplitRef(string r)
        {
            var segs = new List<string>();
            var cur = new StringBuilder();
            for (int i = 0; i < r.Length; i++)
            {
                if (r[i] == '/')
                {
                    if (i + 1 < r.Length && r[i + 1] == '/') { cur.Append('/'); i++; continue; }
                    segs.Add(cur.ToString());
                    cur.Clear();
                }
                else cur.Append(r[i]);
            }
            segs.Add(cur.ToString());
            return segs;
        }

        // ------------------------------------------------------------- tours

        public static bool IsTour(Dictionary<string, object> root) => root.ContainsKey("stops");

        // A 4.0.0 tour as the old tour layout. files: the old header's
        // model_file / event_file (the loader's names for the tour's files);
        // eventsText: the events file the tour plays (event names to indices,
        // and the alias its model goes by in references).
        public static Dictionary<string, object> ToOldTour(Dictionary<string, object> root, Dictionary<string, object> files, string eventsText)
        {
            var header = root.TryGetValue("header", out object h) ? h as Dictionary<string, object> : null;
            if (header == null) throw new FormatException("the tour has no \"header\"");
            string modelAlias = null;
            List<string> names = eventsText != null ? ScanEventNames(eventsText, out modelAlias) : new List<string>();
            return ToOldTour(root, files, names, modelAlias);
        }

        // names: the events file's event names (null where unnamed); alias:
        // the name the model goes by in the tour's references.
        public static Dictionary<string, object> ToOldTour(Dictionary<string, object> root, Dictionary<string, object> files,
                                                           List<string> names, string modelAlias)
        {
            var header = root.TryGetValue("header", out object h) ? h as Dictionary<string, object> : null;
            if (header == null) throw new FormatException("the tour has no \"header\"");
            names ??= new List<string>();
            // The tour's own name for the file it includes: references may
            // start with it ("N/*", "N/sky/Stars"), as well as with the
            // model's alias in that file ("sky/Stars").
            string tourAlias = header.TryGetValue("include", out object incv) && incv is List<object> inc && inc.Count > 0 &&
                               inc[0] is Dictionary<string, object> first && first.TryGetValue("as", out object asv) ? asv as string : null;
            if (tourAlias == modelAlias) tourAlias = null;
            // The old header as it was (its version keeps its numbering rules),
            // with the new one's own fields on top.
            var oh = files != null ? new Dictionary<string, object>(files) : new Dictionary<string, object> { { "version", "4.0.0" } };
            oh.Remove("defaults");
            foreach (var kv in header)
                if (kv.Key != "version" && kv.Key != "include") oh[kv.Key] = kv.Value;
            if (root.TryGetValue("library", out object lv) && lv is Dictionary<string, object> lib &&
                lib.TryGetValue("defaults", out object dv) && dv is Dictionary<string, object> defs)
                oh["defaults"] = OldScene(defs, names, modelAlias, tourAlias, "library.defaults");
            var scenes = new List<object>();
            if (root.TryGetValue("stops", out object sv) && sv is List<object> stops)
                for (int i = 0; i < stops.Count; i++)
                    if (stops[i] is Dictionary<string, object> s) scenes.Add(OldScene(s, names, modelAlias, tourAlias, "stop " + i));
            return new Dictionary<string, object> { { "header", oh }, { "scenes", scenes } };
        }

        private static Dictionary<string, object> OldScene(Dictionary<string, object> s, List<string> names, string alias, string tourAlias, string where)
        {
            var o = new Dictionary<string, object>();
            foreach (var kv in s)
                switch (kv.Key)
                {
                    case "objects":
                        if (!(kv.Value is Dictionary<string, object> objs)) throw new FormatException(where + ": \"objects\" must be {\"show\": [...], \"outline\": [...]}");
                        var model = new Dictionary<string, object>();
                        if (objs.TryGetValue("show", out object show)) model["components"] = OldRefs(show, alias, tourAlias, where);
                        if (objs.TryGetValue("outline", out object outline)) model["lines_active"] = OldRefs(outline, alias, tourAlias, where);
                        o["model"] = model;
                        break;
                    case "event":
                        if (!(kv.Value is Dictionary<string, object> ev)) throw new FormatException(where + ": \"event\" must be an object");
                        var oe = new Dictionary<string, object>();
                        foreach (var e in ev)
                        {
                            if (e.Key == "name")
                            {
                                int idx = e.Value is string n ? names.IndexOf(n) : -1;
                                if (idx < 0) throw new FormatException(where + ": no event named \"" + e.Value + "\"");
                                oe["index"] = (double)idx;
                            }
                            else if (e.Key == "show" || e.Key == "outline") { }   // (event objects: not in converted tours)
                            else oe[e.Key] = e.Value;
                        }
                        o["event"] = oe;
                        break;
                    case "file":
                        throw new FormatException(where + ": stops showing another include (\"file\") aren't read yet");
                    default:
                        o[kv.Key] = kv.Value;
                        break;
                }
            return o;
        }

        // References as the old lists: the model's own parts by label or
        // number; an include's by "alias/label", "alias/12" or "alias/*".
        // tourAlias: the tour's name for its included file; "tourAlias/*" is
        // everything, "tourAlias/alias/..." the same as "alias/...".
        private static List<object> OldRefs(object v, string alias, string tourAlias, string where)
        {
            var list = v is List<object> l ? l : new List<object> { v };
            var o = new List<object>();
            foreach (object x in list)
            {
                if (x is double d) { o.Add(d); continue; }
                if (!(x is string r) || r.Trim().Length == 0) continue;
                List<string> segs = SplitRef(r.Trim());
                if (tourAlias != null && segs.Count > 1 && segs[0] == tourAlias)
                {
                    segs.RemoveAt(0);
                    if (segs.Count == 1 && segs[0] == "*") { o.Add("all"); continue; }
                    if (alias != null && segs.Count > 1 && segs[0] == alias) segs.RemoveAt(0);
                    else continue;                       // (the events file's own objects: not in converted tours)
                }
                else if (alias != null && segs.Count > 1 && segs[0] == alias) segs.RemoveAt(0);
                else if (alias != null)
                {
                    // Nothing in the tour's file goes by this name: say so,
                    // rather than show nothing without a word.
                    Debug.LogWarning(where + ": \"" + r.Trim() + "\" names nothing the tour shows (its objects go by \"" +
                                     alias + "/...\"" + (tourAlias != null ? " or \"" + tourAlias + "/...\"" : "") + ")");
                    continue;
                }
                if (segs.Count == 1)
                {
                    string g = segs[0];
                    if (g == "*") o.Add("all");
                    else if (g.Length > 0 && g.Length < 9 && IsDigits(g)) o.Add(double.Parse(g, CultureInfo.InvariantCulture));
                    else o.Add(g);
                }
                else
                {
                    var sb = new StringBuilder();
                    for (int i = 0; i < segs.Count; i++)
                    {
                        if (i > 0) sb.Append('/');
                        sb.Append(i == segs.Count - 1 && segs[i] == "*" ? "*" : EscapeRef(segs[i]));
                    }
                    o.Add(sb.ToString());
                }
            }
            return o;
        }

        private static bool IsDigits(string s)
        {
            foreach (char ch in s) if (ch < '0' || ch > '9') return false;
            return true;
        }

        // An events file's event names (null where unnamed), in order, and its
        // model's alias, read without parsing the whole file.
        public static List<string> ScanEventNames(string text, out string modelAlias) => ScanEventNames(text, out modelAlias, out _);

        // The top level's keys, in order, read without parsing the values.
        public static List<string> TopLevelKeys(string text)
        {
            var keys = new List<string>();
            int i = Ws(text, 0);
            if (i >= text.Length || text[i] != '{') return keys;
            i++;
            while (true)
            {
                i = Ws(text, i);
                if (i >= text.Length || text[i] == '}') break;
                int ks = i;
                i = SkipValue(text, i);
                if (MiniJson.Parse(text.Substring(ks, i - ks)) is string key) keys.Add(key);
                i = Ws(text, i);
                if (i >= text.Length || text[i] != ':') break;
                i = SkipValue(text, Ws(text, i + 1));
                i = Ws(text, i);
                if (i < text.Length && text[i] == ',') i++;
            }
            return keys;
        }

        public static List<string> ScanEventNames(string text, out string modelAlias, out string modelFile)
        {
            modelAlias = null;
            modelFile = null;
            var names = new List<string>();
            int i = Ws(text, 0);
            if (i >= text.Length || text[i] != '{') throw new FormatException("not a scene file (no JSON object)");
            i++;
            while (true)
            {
                i = Ws(text, i);
                if (i >= text.Length) throw new FormatException("the file ends early");
                if (text[i] == '}') break;
                int ks = i;
                i = SkipValue(text, i);
                string key = MiniJson.Parse(text.Substring(ks, i - ks)) as string;
                i = Ws(text, i);
                if (i >= text.Length || text[i] != ':') throw new FormatException("a \":\" is missing near character " + i);
                i = Ws(text, i + 1);
                int vs = i;
                if (key == "header")
                {
                    i = SkipValue(text, i);
                    if (MiniJson.Parse(text.Substring(vs, i - vs)) is Dictionary<string, object> hd &&
                        hd.TryGetValue("include", out object inc) && inc is List<object> incs && incs.Count > 0 &&
                        incs[0] is Dictionary<string, object> first)
                    {
                        if (first.TryGetValue("as", out object a)) modelAlias = a as string;
                        if (first.TryGetValue("file", out object mf)) modelFile = mf as string;
                    }
                }
                else if (key == "events" && text[i] == '[')
                {
                    i = Ws(text, i + 1);
                    while (i < text.Length && text[i] != ']')
                    {
                        names.Add(ScanName(text, ref i));
                        i = Ws(text, i);
                        if (i < text.Length && text[i] == ',') i = Ws(text, i + 1);
                    }
                    i++;
                }
                else i = SkipValue(text, i);
                i = Ws(text, i);
                if (i < text.Length && text[i] == ',') i++;
            }
            return names;
        }

        // One event object's "name" (null if none); i moves past the object.
        private static string ScanName(string text, ref int i)
        {
            if (text[i] != '{') { i = SkipValue(text, i); return null; }
            string name = null;
            i++;
            while (true)
            {
                i = Ws(text, i);
                if (i >= text.Length) throw new FormatException("the file ends early");
                if (text[i] == '}') { i++; return name; }
                int ks = i;
                i = SkipValue(text, i);
                bool isName = i - ks == 6 && string.CompareOrdinal(text, ks, "\"name\"", 0, 6) == 0;
                i = Ws(text, i);
                if (i >= text.Length || text[i] != ':') throw new FormatException("a \":\" is missing near character " + i);
                i = Ws(text, i + 1);
                int vs = i;
                i = SkipValue(text, i);
                if (isName) name = MiniJson.Parse(text.Substring(vs, i - vs)) as string;
                i = Ws(text, i);
                if (i < text.Length && text[i] == ',') i++;
            }
        }

        private static int Ws(string t, int i)
        {
            while (i < t.Length && (t[i] == ' ' || t[i] == '\n' || t[i] == '\r' || t[i] == '\t')) i++;
            return i;
        }

        // Past one JSON value (string, number, literal, object or array).
        private static int SkipValue(string t, int i)
        {
            if (i >= t.Length) throw new FormatException("the file ends early");
            char c = t[i];
            if (c == '"')
            {
                i++;
                while (i < t.Length && t[i] != '"') i += t[i] == '\\' ? 2 : 1;
                return i + 1;
            }
            if (c == '{' || c == '[')
            {
                int depth = 0;
                while (i < t.Length)
                {
                    char ch = t[i];
                    if (ch == '"') { i = SkipValue(t, i); continue; }
                    if (ch == '{' || ch == '[') depth++;
                    else if (ch == '}' || ch == ']') { depth--; if (depth == 0) return i + 1; }
                    i++;
                }
                throw new FormatException("the file ends early");
            }
            while (i < t.Length && t[i] != ',' && t[i] != '}' && t[i] != ']' && t[i] != ' ' && t[i] != '\n' && t[i] != '\r' && t[i] != '\t') i++;
            return i;
        }

        // moving: whether any top-level object depends on time (left out here).
        private static Dictionary<string, object> ToOldModelOwn(Dictionary<string, object> root, Dictionary<string, object> header, out bool moving)
        {
            bool anyMoving = false;
            var lib = new Library(root);
            double rad = AngleRad(header);
            var cx = new Context { lib = lib, fn = lib.functions, c = 0.0, rad = rad };
            var resolver = new Resolver(cx);

            var oldHeader = new Dictionary<string, object>();
            foreach (var kv in header)
                if (kv.Key == "units" && kv.Value is Dictionary<string, object> units)
                {
                    // (the model side's units: length and angle; time and energy are the events')
                    var own = new Dictionary<string, object>();
                    foreach (string k in new[] { "length", "angle" })
                        if (units.TryGetValue(k, out object uv)) own[k] = uv;
                    oldHeader["units"] = own;
                }
                else if (kv.Key != "include") oldHeader[kv.Key] = kv.Value;

            var components = new List<object>();
            timedText = null;
            if (root.TryGetValue("objects", out object ov) && ov is List<object> objects)
            {
                for (int i = 0; i < objects.Count; i++)
                {
                    if (!(objects[i] is Dictionary<string, object> o)) continue;
                    string where = "object " + i;
                    int top = i;
                    resolver.Leaves(o, top, where,
                        // (one that changes is an event object: shown with the events)
                        leaf => { if (!Timed(leaf, cx)) ModelLeaves(components, leaf, cx, where); else anyMoving = true; },
                        miss =>
                        {
                            // kept in place (tours number parts by position); the loader skips it
                            var keep = new Dictionary<string, object> { { "collection", miss["collection"] }, { "list_position", (double)top } };
                            if (miss.TryGetValue("name", out object n)) keep["name"] = n;
                            if (miss.TryGetValue("tags", out object g))
                            {
                                List<object> tags = g is string gs ? new List<object> { gs } : g as List<object>;
                                if (tags != null && tags.Count > 0) { keep["group"] = tags[0]; keep["tags"] = tags; }
                            }
                            components.Add(keep);
                        });
                }
            }
            timedText = null;
            moving = anyMoving;
            return new Dictionary<string, object> { { "header", oldHeader }, { "components", components }, { Translated, true } };
        }

        private static readonly HashSet<string> ModelDrop = new HashSet<string>
            { "field", "segment", "profile", "vertices", "sides", "time" };

        // A still object as the loader's components: one, or, for a bent
        // curve, one line per piece, each with all of the curve's fields (its
        // list position too, so tours, tags and names pick the whole curve);
        // only the middle piece gets the name tag (at s = 0.5).
        private const string CurvePieces = "\u0001pieces";
        private static void ModelLeaves(List<object> into, Leaf leaf, Context cx, string where)
        {
            Dictionary<string, object> c = ModelLeaf(leaf, cx, where);
            if (!(c.TryGetValue(CurvePieces, out object pv) && pv is List<object> pts))
            {
                into.Add(c);
                return;
            }
            c.Remove(CurvePieces);
            int n = pts.Count - 1, mid = n / 2;
            for (int i = 0; i < n; i++)
            {
                var piece = (Dictionary<string, object>)Clone(c);
                piece["start"] = pts[i];
                piece["end"] = pts[i + 1];
                if (i > 0) piece["prev"] = pts[i - 1];
                if (i + 2 < pts.Count) piece["next"] = pts[i + 2];
                if (i != mid) piece["no_tag"] = true;
                into.Add(piece);
            }
        }

        private static object Clone(object v)
        {
            if (v is Dictionary<string, object> d)
            {
                var o = new Dictionary<string, object>(d.Count);
                foreach (var kv in d) o[kv.Key] = Clone(kv.Value);
                return o;
            }
            if (v is List<object> l) return l.ConvertAll(Clone);
            return v;
        }

        // A still curve's points: its two ends when it is straight, else
        // points evenly in s, about `segment` apart along it (64 pieces when
        // it gives none; at most 2048).
        private static List<object> CurvePoints(Leaf leaf, Context cx, string where)
        {
            Func<double, double>[] axis = CurveAxes(leaf, cx, where, 0.0);
            int n = PieceCount(leaf, cx, where, new List<Func<double, double>[]> { axis });
            var pts = new List<object>(n + 1);
            for (int i = 0; i <= n; i++)
            {
                double sv = i / (double)n;
                pts.Add(new List<object> { axis[0](sv), axis[1](sv), axis[2](sv) });
            }
            return pts;
        }

        // An event curve's shapes to judge its bend by: a moving one's at the
        // start, middle and end of its time (those that are finite), else at 0.
        private static List<Func<double, double>[]> CurveShapes(Leaf leaf, Context cx, string where, bool moves, object time)
        {
            var times = new List<double>();
            if (moves && time is List<object> tl && tl.Count == 2 && tl[0] is double a && tl[1] is double b)
            {
                foreach (double tv in new[] { a, 0.5 * (a + b), b })
                    if (Math.Abs(tv) < 1e15) times.Add(tv);
            }
            else if (moves && time is double ts) times.Add(ts);
            if (times.Count == 0) times.Add(0.0);
            return times.ConvertAll(tv => CurveAxes(leaf, cx, where, tv));
        }

        // A curve's x, y and z as formulas of s, at the time tv.
        private static Func<double, double>[] CurveAxes(Leaf leaf, Context cx, string where, double tv)
        {
            if (!(leaf.position is List<object> pos) || pos.Count != 3)
                throw new FormatException(where + ": a curve needs \"position\": [x, y, z]");
            bool ut = false;
            var f = new object[3];
            for (int i = 0; i < 3; i++) f[i] = Inline(pos[i], cx, ref ut);
            var k = new Dictionary<string, double>(cx.Constants(leaf.parameters, where));
            if (ut)
            {
                // (time[0] and time[1], as __t0 and __t1)
                leaf.fields.TryGetValue("time", out object time);
                foreach (var kv in WithTimes(null, time)) if (kv.Value is double d) k[kv.Key] = d;
            }
            string at = "(" + tv.ToString("R", CultureInfo.InvariantCulture) + ")";
            var axis = new Func<double, double>[3];
            for (int i = 0; i < 3; i++)
            {
                if (f[i] is double d) { axis[i] = _ => d; continue; }
                if (!(f[i] is string s)) throw new FormatException(where + ": a curve's position must be numbers or formulas");
                // (s as the formula's variable: compiled once, not once per point)
                string ins = Replace(s, new Dictionary<string, string> { { "t", at } });
                ins = Replace(ins, new Dictionary<string, string> { { "s", "t" } });
                try { axis[i] = PathExpression.Compile(ins, k); }
                catch (FormatException e) { throw new FormatException(where + ": " + e.Message); }
            }
            return axis;
        }

        // How many pieces a curve in s is drawn in: 1 when it is straight
        // (in every one of its shapes: a moving curve's at a few times), else
        // about `segment` apart along it, its longest (64 when it gives none;
        // at most 2048).
        private static int PieceCount(Leaf leaf, Context cx, string where, List<Func<double, double>[]> shapes)
        {
            const int probe = 64;
            bool bent = false;
            double length = 0;
            foreach (Func<double, double>[] axis in shapes)
            {
                double[] P(double sv) => new[] { axis[0](sv), axis[1](sv), axis[2](sv) };
                double[] a = P(0), b = P(1), prev = a;
                double len = 0, off = 0;
                for (int i = 1; i <= probe; i++)
                {
                    double[] p = P(i / (double)probe);
                    len += Dist(prev, p);
                    prev = p;
                    off = Math.Max(off, OffLine(p, a, b));
                }
                if (off > 1e-6 * Math.Max(len, 1e-12)) bent = true;
                if (len > length) length = len;
            }
            if (!bent) return 1;
            int n = probe;
            if (leaf.fields.TryGetValue("segment", out object sg))
            {
                bool ut = false;
                double seg = Evaluate(Inline(sg, cx, ref ut), cx.Constants(leaf.parameters, where), where);
                if (seg > 0) n = (int)Math.Ceiling(length / seg);
            }
            return Math.Max(1, Math.Min(2048, n));
        }

        private static double Dist(double[] p, double[] q)
        {
            double x = p[0] - q[0], y = p[1] - q[1], z = p[2] - q[2];
            return Math.Sqrt(x * x + y * y + z * z);
        }

        // How far p is from the line through a and b (from a, when they meet).
        private static double OffLine(double[] p, double[] a, double[] b)
        {
            double[] u = { b[0] - a[0], b[1] - a[1], b[2] - a[2] }, w = { p[0] - a[0], p[1] - a[1], p[2] - a[2] };
            double uu = u[0] * u[0] + u[1] * u[1] + u[2] * u[2];
            if (uu <= 0) return Math.Sqrt(w[0] * w[0] + w[1] * w[1] + w[2] * w[2]);
            double t = (w[0] * u[0] + w[1] * u[1] + w[2] * u[2]) / uu;
            double x = w[0] - t * u[0], y = w[1] - t * u[1], z = w[2] - t * u[2];
            return Math.Sqrt(x * x + y * y + z * z);
        }

        private static Dictionary<string, object> ModelLeaf(Leaf leaf, Context cx, string where)
        {
            var c = new Dictionary<string, object>();
            foreach (var kv in leaf.fields)
                if (!ModelDrop.Contains(kv.Key)) c[kv.Key] = kv.Value;
            if (leaf.tags != null)
            {
                // (group: the first tag, which glow fields go by; tags: all, for tours)
                c["group"] = leaf.tags[0];
                c["tags"] = leaf.tags.ConvertAll(x => (object)x);
            }
            c["list_position"] = (double)leaf.top;
            // (without one: 0, as for animated objects -- one draw order list;
            // equal values sort by distance, lower values draw later, on top)
            if (!c.ContainsKey("draw_order")) c["draw_order"] = 0.0;
            c["draw_order_given"] = true;   // (so -1 is a draw order, not "none": ModelData)
            // (a glow formula without t: its number, within 0 to 1)
            if (c.TryGetValue("glow", out object gf) && gf is string)
                c["glow"] = Math.Max(0.0, Math.Min(1.0, (double)Point(new List<object> { gf }, cx, leaf.parameters, where)[0]));
            string t = leaf.type.Trim().ToLowerInvariant();
            if (t != "curve")
            {
                if (leaf.position != null) c["position"] = Point(leaf.position, cx, leaf.parameters, where);
                if (leaf.rotation != null) c["rotation"] = Point(leaf.rotation, cx, leaf.parameters, where);
            }
            switch (t)
            {
                case "spheroid":
                case "token":
                    c["type"] = t;
                    if (c.TryGetValue("size", out object sz) && AnyString(sz)) c["size"] = Point(sz, cx, leaf.parameters, where);
                    break;
                case "hexahedron":
                    c["type"] = "hexahedron";
                    c["vertices"] = Vertices(leaf, cx, where);
                    break;
                case "tube":
                    Toroid(leaf, c, cx, where);
                    break;
                case "curve":
                {
                    c["type"] = "line";
                    c.Remove("position");
                    c.Remove("rotation");
                    // (drawn whole: a straight one as one line, a bent one as
                    // a line per piece, `segment` long: ModelLeaves)
                    List<object> pts = CurvePoints(leaf, cx, where);
                    c["start"] = pts[0];
                    c["end"] = pts[pts.Count - 1];
                    if (pts.Count > 2) c[CurvePieces] = pts;
                    break;
                }
                default:
                    throw new FormatException(where + ": unknown type \"" + leaf.type + "\"");
            }
            return c;
        }

        // [x, y, z] (or a list) of numbers, formulas worked out.
        private static List<object> Point(object v, Context cx, Dictionary<string, object> ps, string where)
        {
            if (!(v is List<object> l)) throw new FormatException(where + ": needs a list of numbers");
            if (!AnyString(l)) return l;
            bool ut = false;
            Dictionary<string, double> k = cx.Constants(ps, where);
            var o = new List<object>(l.Count);
            foreach (object x in l) o.Add(Evaluate(Inline(x, cx, ref ut), k, where));
            return o;
        }

        // Box corners in the file frame, as the converter writes them (blocks
        // centered; clusters' bars from z = 0), sizes sx, sy, sz.
        private static readonly string[][] BoxCorners =
        {
            new[] { "sx/2", "-sy/2", "-sz/2" }, new[] { "-sx/2", "-sy/2", "-sz/2" }, new[] { "-sx/2", "sy/2", "-sz/2" }, new[] { "sx/2", "sy/2", "-sz/2" },
            new[] { "sx/2", "-sy/2", "sz/2" }, new[] { "-sx/2", "-sy/2", "sz/2" }, new[] { "-sx/2", "sy/2", "sz/2" }, new[] { "sx/2", "sy/2", "sz/2" },
        };
        private static readonly string[][] BarCorners =
        {
            new[] { "sx/2", "-sy/2", "0" }, new[] { "-sx/2", "-sy/2", "0" }, new[] { "-sx/2", "sy/2", "0" }, new[] { "sx/2", "sy/2", "0" },
            new[] { "sx/2", "-sy/2", "sz" }, new[] { "-sx/2", "-sy/2", "sz" }, new[] { "-sx/2", "sy/2", "sz" }, new[] { "sx/2", "sy/2", "sz" },
        };

        // A box whose sizes change (formulas of t): its sizes, if the
        // vertices are the box (or bar) pattern; else null.
        private static string[] BoxSizes(List<object> vs, bool bar)
        {
            if (vs.Count != 8 || !(vs[7] is List<object> v7) || v7.Count != 3) return null;
            var size = new string[3];
            for (int i = 0; i < 3; i++)
            {
                string s = v7[i] is double d ? d.ToString("R", CultureInfo.InvariantCulture) : v7[i] as string;
                if (s == null) return null;
                if (!(bar && i == 2))
                {
                    if (!s.EndsWith("/2")) return null;
                    s = s.Substring(0, s.Length - 2);
                }
                size[i] = s;
            }
            string[][] pattern = bar ? BarCorners : BoxCorners;
            for (int k = 0; k < 8; k++)
            {
                if (!(vs[k] is List<object> v) || v.Count != 3) return null;
                for (int i = 0; i < 3; i++)
                {
                    string want = pattern[k][i].Replace("sx", size[0]).Replace("sy", size[1]).Replace("sz", size[2]);
                    string got = v[i] is double d ? d.ToString("R", CultureInfo.InvariantCulture) : v[i] as string;
                    if (got != want) return null;
                }
            }
            return size;
        }

        // Whether vertices change, once per vertex list (members share them).
        [ThreadStatic] private static Dictionary<List<object>, bool> changing;

        private static bool VerticesChange(Leaf leaf, Context cx)
        {
            if (!(leaf.fields.TryGetValue("vertices", out object vv) && vv is List<object> vs)) return false;
            changing ??= new Dictionary<List<object>, bool>(new RefEq());
            if (changing.TryGetValue(vs, out bool known)) return known;
            bool result = false;
            foreach (object v in vs)
                if (!result && v is List<object> p)
                    foreach (object x in p)
                    {
                        bool ut = false;
                        if (Inline(x, cx, ref ut) is string s && (Uses(s, "t") || ut)) { result = true; break; }
                    }
            changing[vs] = result;
            return result;
        }

        // A vertex formula of the plain kinds boxes use ("sx/2", "-sy/2", "sz",
        // "0") without compiling it; false for anything else.
        private static bool Plain(string s, Dictionary<string, double> k, out double value)
        {
            value = 0;
            int i = 0, n = s.Length;
            bool minus = n > 0 && s[0] == '-';
            if (minus) i = 1;
            bool half = n - i > 2 && s[n - 2] == '/' && s[n - 1] == '2';
            int end = half ? n - 2 : n;
            if (end <= i) return false;
            if (char.IsLetter(s[i]) || s[i] == '_')
            {
                for (int j = i; j < end; j++) if (!(char.IsLetterOrDigit(s[j]) || s[j] == '_')) return false;
                if (!k.TryGetValue(s.Substring(i, end - i), out value)) return false;
            }
            else if (!double.TryParse(s.Substring(i, end - i), NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return false;
            if (half) value /= 2;
            if (minus) value = -value;
            return true;
        }

        private static List<object> Vertices(Leaf leaf, Context cx, string where)
        {
            if (!(leaf.fields.TryGetValue("vertices", out object vv) && vv is List<object> vs && vs.Count == 8))
                throw new FormatException(where + ": a hexahedron needs 8 \"vertices\"");
            bool formulas = false;
            foreach (object v in vs) formulas |= AnyString(v);
            if (!formulas) return vs;
            Dictionary<string, double> k = cx.Constants(leaf.parameters, where);
            var o = new List<object>(8);
            foreach (object v in vs)
            {
                if (!(v is List<object> p) || p.Count != 3) throw new FormatException(where + ": each vertex must be [x, y, z]");
                var q = new List<object>(3);
                foreach (object x in p)
                {
                    bool ut = false;
                    object y = Inline(x, cx, ref ut);
                    if (y is string ys)
                    {
                        if (Plain(ys, k, out double pv)) { q.Add(pv); continue; }
                        if (Uses(ys, "t"))
                            throw new FormatException(where + ": vertices that change (formulas of t) aren't read yet");
                    }
                    q.Add(Evaluate(y, k, where));
                }
                o.Add(q);
            }
            return o;
        }

        // A model tube with the 4-point profile of a toroid:
        // [[-lo/2, ro1], [lo/2, ro2], [li/2 + off, ri2], [-li/2 + off, ri1]];
        // its facets at 360k/n in the file frame (the toroid's start angle
        // taken back out of the rotation).
        // A cone's [[a, 0], [b, r], [b, 0]] is read as [[a, 0], [b, r], [b, 0], [a, 0]];
        // a profile whose outside isn't centered on 0 is moved along the
        // tube's axis to be.
        private static void Toroid(Leaf leaf, Dictionary<string, object> c, Context cx, string where)
        {
            if (!(leaf.fields.TryGetValue("profile", out object pv) && pv is List<object> prof && (prof.Count == 4 || prof.Count == 3)))
                throw new FormatException(where + ": model tubes other than toroids (a 4-point profile) and cones aren't read yet");
            Dictionary<string, double> k = cx.Constants(leaf.parameters, where);
            var p = new double[4, 2];
            for (int i = 0; i < prof.Count; i++)
            {
                if (!(prof[i] is List<object> pt) || pt.Count != 2) throw new FormatException(where + ": each profile point must be [x, r]");
                for (int j = 0; j < 2; j++) { bool ut = false; p[i, j] = Evaluate(Inline(pt[j], cx, ref ut), k, where); }
            }
            if (prof.Count == 3)
            {
                if (p[0, 1] != 0 || p[2, 1] != 0 || p[1, 0] != p[2, 0])
                    throw new FormatException(where + ": a 3-point tube must be a cone, [[a, 0], [b, r], [b, 0]]");
                p[3, 0] = p[0, 0]; p[3, 1] = 0;
            }
            double lo = p[1, 0] - p[0, 0];
            double mid = (p[0, 0] + p[1, 0]) / 2.0;
            if (Math.Abs(mid) > 1e-9 * Math.Max(1.0, Math.Abs(lo)))
            {
                for (int i = 0; i < 4; i++) p[i, 0] -= mid;
                double[] e = c.TryGetValue("rotation", out object r0) ? Numbers(r0, 3) : new double[3];
                double[] at = c.TryGetValue("position", out object p0) ? Numbers(p0, 3) : new double[3];
                if (e == null || at == null) throw new FormatException(where + ": a tube's position and rotation must be numbers");
                var along = (List<object>)Turned(new List<object> { 0.0, 0.0, mid }, ToUnity(e, cx.rad), where);
                c["position"] = new List<object> { at[0] + (double)along[0], at[1] + (double)along[1], at[2] + (double)along[2] };
            }
            double li = p[2, 0] - p[3, 0], off = (p[2, 0] + p[3, 0]) / 2.0;
            int sides = leaf.fields.TryGetValue("sides", out object sv) && sv is double sd ? (int)sd : 0;
            if (sides <= 1) throw new FormatException(where + ": a tube needs 2 or more sides");
            c["type"] = "toroid";
            c["sides"] = (double)sides;
            c["length"] = new List<object> { li, lo };
            c["inner_offset"] = off;
            c["radii"] = new Dictionary<string, object>
            {
                { "left", new List<object> { p[3, 1], p[0, 1] } },
                { "right", new List<object> { p[2, 1], p[1, 1] } },
            };
            // facet turn (see CONVERTER_NOTES.md): rotation z had T - 180 added, reduced
            double step = 360.0 / sides;
            int T = sides % 2 == 0 ? 360 / (sides * 2) + 90 : 90;
            double delta = (((T - 180) % step) + step) % step;
            if (delta > step / 2) delta -= step;
            double deltaU = delta * (Math.PI / 180.0) / cx.rad;
            if (Math.Abs(deltaU) > 0)
            {
                // the turn was put on the leaf's own rotation, before its collections'
                // (resolved here after composing: undo it on the whole rotation's z
                // only when nothing else turns it)
                List<object> rot = c.TryGetValue("rotation", out object r) ? r as List<object> : null;
                double[] e = rot != null ? Numbers(rot, 3) : new double[3];
                if (e == null) throw new FormatException(where + ": a tube's rotation must be numbers");
                c["rotation"] = new List<object> { e[0], e[1], Math.Round(e[2] - deltaU, 10) };
            }
        }

        // A curve in s from s = 0 to s = 1, as a line's two ends: points, or
        // (events, moving) paths {x, y, z} in t.
        private static object[] LineEnds(Leaf leaf, Context cx, string where, bool events) =>
            CurveAt(leaf, cx, where, events, new[] { 0.0, 1.0 }, out _);

        // A curve's points at these values of s: points, or (events, moving)
        // paths {x, y, z} in t.
        private static object[] CurveAt(Leaf leaf, Context cx, string where, bool events, double[] at, out bool moves)
        {
            if (!(leaf.position is List<object> pos) || pos.Count != 3)
                throw new FormatException(where + ": a curve needs \"position\": [x, y, z]");
            bool ut = false;
            var f = new object[3];
            for (int i = 0; i < 3; i++) f[i] = Inline(pos[i], cx, ref ut);
            moves = false;
            foreach (object x in f) if (x is string s && Uses(s, "t")) moves = true;
            var ends = new object[at.Length];
            Dictionary<string, double> k = cx.Constants(leaf.parameters, where);
            for (int e = 0; e < at.Length; e++)
            {
                string sv = "(" + at[e].ToString("R", CultureInfo.InvariantCulture) + ")";
                if (!moves)
                {
                    k["s"] = at[e];
                    var p = new List<object>(3);
                    foreach (object x in f) p.Add(Evaluate(x, k, where));
                    ends[e] = p;
                }
                else
                {
                    if (!events) throw new FormatException(where + ": a model curve can't change (t)");
                    var subst = new Dictionary<string, string> { { "s", sv } };
                    var path = new Dictionary<string, object>();
                    string[] axes = { "x", "y", "z" };
                    for (int i = 0; i < 3; i++) path[axes[i]] = f[i] is string s ? Replace(s, subst) : f[i];
                    ends[e] = path;
                }
            }
            return ends;
        }

        private static double AngleRad(Dictionary<string, object> header)
        {
            if (header.TryGetValue("units", out object u) && u is Dictionary<string, object> units &&
                units.TryGetValue("angle", out object a) && a is string s)
            {
                s = s.Trim().ToLowerInvariant();
                if (s == "rad" || s == "radian" || s == "radians") return 1.0;
            }
            return Math.PI / 180.0;
        }

        // ------------------------------------------------------------ events

        // A scene's event side: its events, plus the moving objects of its
        // top level and of its includes (read with `read`, relative to
        // `path`), which show in every event. Still objects are the model
        // side's (ToOldModel), except an event's own, which come with it.
        public static Dictionary<string, object> ToOldEvents(Dictionary<string, object> root, string path = null, IncludeReader read = null) =>
            ToOldEvents(root, path, read, new List<string>());

        private static Dictionary<string, object> ToOldEvents(Dictionary<string, object> root, string path, IncludeReader read, List<string> chainOfFiles)
        {
            var header = root.TryGetValue("header", out object h) ? h as Dictionary<string, object> : null;
            if (header == null) throw new FormatException("the file has no \"header\"");
            var included = IncludedEventKinds(header, path, read, chainOfFiles);
            var lib = new Library(root);
            double rad = AngleRad(header);
            var cx = new Context { lib = lib, fn = lib.functions, rad = rad, c = SpeedOfLight(header) };
            var resolver = new Resolver(cx);
            paths = null; changing = null; timedText = null;

            var oldHeader = new Dictionary<string, object>();
            foreach (var kv in header)
            {
                if (kv.Key == "include") continue;
                oldHeader[kv.Key] = kv.Value;
            }
            Dictionary<string, object> ev = lib.eventsEntry;
            if (ev != null)
            {
                var playback = new Dictionary<string, object>();
                foreach (var kv in ev)
                    switch (kv.Key)
                    {
                        case "type": break;
                        case "time_before": case "time_after": case "speed": case "show_time": playback[kv.Key] = kv.Value; break;
                        case "color_bar":
                            if (kv.Value is Dictionary<string, object> cb && cb.TryGetValue("show", out object show) && show is bool b && b)
                                oldHeader["color_bar"] = cb.TryGetValue("scale", out object sc) && sc is string ss ? ss : "lin";
                            break;
                        case "objects":
                            if (kv.Value is List<object> objs) Kinds(objs, resolver, cx, "header", oldHeader);
                            break;
                        default:
                            throw new FormatException("library.defaults (events): unknown setting \"" + kv.Key + "\"");
                    }
                if (playback.Count > 0) oldHeader["playback"] = playback;
            }
            // Moving top-level objects (and includes') show with every event;
            // still ones are the model side's.
            bool anyEvents = root.TryGetValue("events", out object ev0) && ev0 is List<object> l0 && l0.Count > 0;
            if (root.TryGetValue("objects", out object tv) && tv is List<object> tops)
                Kinds(tops, resolver, cx, "objects", oldHeader, false);
            foreach (var kv in included)
            {
                if (!(oldHeader.TryGetValue(kv.Key, out object have) && have is List<object> hl)) oldHeader[kv.Key] = hl = new List<object>();
                hl.AddRange(kv.Value);
            }

            var events = new List<object>();
            if (root.TryGetValue("events", out object evv) && evv is List<object> list)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (!(list[i] is Dictionary<string, object> e)) continue;
                    // (an event's own functions, on top of the library's; the
                    // caches hold formulas written out with the functions before)
                    Functions before = cx.fn;
                    cx.fn = e.TryGetValue("functions", out object efn) && efn is Dictionary<string, object> efd
                        ? new Functions(efd, lib.functions) : lib.functions;
                    if (!ReferenceEquals(cx.fn, before)) { paths = null; changing = null; timedText = null; }
                    var oe = new Dictionary<string, object>();
                    var playback = new Dictionary<string, object>();
                    foreach (var kv in e)
                        switch (kv.Key)
                        {
                            case "text":
                                if (kv.Value is Dictionary<string, object> tx && tx.TryGetValue("body", out object body)) oe["info_text"] = body;
                                break;
                            case "color_bar":
                                if (kv.Value is Dictionary<string, object> cb && cb.TryGetValue("range", out object range)) oe["energy_scale"] = range;
                                break;
                            case "loop": oe["loop"] = kv.Value; break;
                            case "time_before": case "time_after": case "speed": case "show_time": playback[kv.Key] = kv.Value; break;
                            case "objects":
                                if (kv.Value is List<object> objs) Kinds(objs, resolver, cx, "event " + i, oe);
                                break;
                            default: break;   // name, and informational fields
                        }
                    if (playback.Count > 0) oe["playback"] = playback;
                    events.Add(oe);
                }
            }
            // A scene with moving top-level objects and no events: one
            // unnamed event, to play them.
            if (!anyEvents && events.Count == 0 && HasEventKinds(oldHeader)) events.Add(new Dictionary<string, object>());
            paths = null; changing = null; timedText = null;
            return new Dictionary<string, object> { { "header", oldHeader }, { "events", events }, { Translated, true } };
        }

        // The moving objects of a header's includes (and theirs), by kind.
        // They can't be moved, turned or rescaled yet (formulas and
        // keyframes would have to be rewritten), so such an include of a
        // file with moving objects is an error.
        private static Dictionary<string, List<object>> IncludedEventKinds(Dictionary<string, object> header, string path, IncludeReader read,
                                                                          List<string> chainOfFiles)
        {
            var kinds = new Dictionary<string, List<object>>();
            if (!(header.TryGetValue("include", out object iv) && iv is List<object> includes) || includes.Count == 0 ||
                read == null || path == null)
                return kinds;   // (the model side reports includes it can't read)
            for (int n = 0; n < includes.Count; n++)
            {
                string where = "header.include " + n;
                if (!(includes[n] is Dictionary<string, object> inc) || !(inc.TryGetValue("file", out object fv) && fv is string file)) continue;
                if (chainOfFiles.Count + 1 >= MaxIncludeDepth)
                    throw new FormatException(where + ": includes nested more than " + MaxIncludeDepth + " deep");
                string text = read(path, file, out string full);
                foreach (string p in chainOfFiles)
                    if (string.Equals(p, full, StringComparison.OrdinalIgnoreCase))
                        throw new FormatException(where + ": \"" + file + "\" includes itself");
                if (string.Equals(path, full, StringComparison.OrdinalIgnoreCase))
                    throw new FormatException(where + ": \"" + file + "\" includes itself");
                if (!(MiniJson.Parse(text) is Dictionary<string, object> incRoot) || !IsScene(incRoot))
                    throw new FormatException(where + ": \"" + file + "\" isn't a scene file");
                Dictionary<string, object> incOld;
                try { incOld = ToOldEvents(incRoot, full, read, new List<string>(chainOfFiles) { path }); }
                catch (FormatException e) { throw new FormatException("\"" + file + "\": " + e.Message, e); }
                var incHeader = (Dictionary<string, object>)incOld["header"];
                if (!HasEventKinds(incHeader)) continue;
                bool placed = inc.ContainsKey("position") || inc.ContainsKey("rotation") ||
                              (inc.TryGetValue("scale", out object sv) && !(sv is double sd && sd == 1.0));
                var own = (Dictionary<string, object>)incRoot["header"];
                // (a file with no units is in Unity units, which only a file in
                // metres at scale 1, or with no units, matches)
                bool unitless = !HasUnits(own) && (HasUnits(header) || HeaderScale(header) != 1.0);
                if (placed || unitless || MetresPer(own) != MetresPer(header) || TimeNs(own) != TimeNs(header))
                    throw new FormatException(where + ": \"" + file + "\" has moving objects, which can't yet be moved, turned, " +
                                              "rescaled or given other units by an include");
                foreach (var kv in incHeader)
                    if (kv.Value is List<object> l && EventKinds.Contains(kv.Key))
                    {
                        if (!kinds.TryGetValue(kv.Key, out List<object> have)) kinds[kv.Key] = have = new List<object>();
                        have.AddRange(l);
                    }
            }
            return kinds;
        }

        private static double TimeNs(Dictionary<string, object> header)
        {
            string time = header.TryGetValue("units", out object u) && u is Dictionary<string, object> units &&
                          units.TryGetValue("time", out object t) && t is string ts ? ts : "ns";
            return EventHeaderMath.TryTimeUnitToNs(time, out double n) ? n : 1.0;
        }

        public static string DefaultModelName(string file)
        {
            string name = file.Replace('\\', '/');
            int slash = name.LastIndexOf('/');
            if (slash >= 0) name = name.Substring(slash + 1);
            if (name.EndsWith(".vscene.json", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 12);
            if (name.EndsWith(" Model", StringComparison.Ordinal)) name = name.Substring(0, name.Length - 6);
            return name + ".json";
        }

        private static double SpeedOfLight(Dictionary<string, object> header)
        {
            string length = "mm", time = "ns";
            if (header.TryGetValue("units", out object u) && u is Dictionary<string, object> units)
            {
                if (units.TryGetValue("length", out object l) && l is string ls) length = ls;
                if (units.TryGetValue("time", out object t) && t is string ts) time = ts;
            }
            double ns = EventHeaderMath.TryTimeUnitToNs(time, out double n) ? n : 1.0;
            return EventHeaderMath.SpeedOfLightMPerUnit(ns) / EventHeaderMath.LengthUnitToScale(length);
        }

#if VIRTUE_DEV
        private static readonly Dictionary<string, long> devTicks = new Dictionary<string, long>();
        private static readonly Dictionary<string, int> devCounts = new Dictionary<string, int>();

        // Time spent per kind in EventLeaf since the last call (the rest of the
        // translation is resolving collections).
        public static string DevReport()
        {
            var sb = new StringBuilder();
            foreach (var kv in devTicks)
                sb.Append(kv.Key).Append(' ').Append(devCounts[kv.Key]).Append(": ")
                  .Append((kv.Value / (double)System.Diagnostics.Stopwatch.Frequency).ToString("0.00", CultureInfo.InvariantCulture)).Append(" s; ");
            devTicks.Clear(); devCounts.Clear();
            return sb.ToString();
        }
#endif

        // Model parts of an event (or, in the header, of every event).
        public const string ModelParts = "model_components";

        private static readonly HashSet<string> EventKinds = new HashSet<string>(StringComparer.Ordinal)
            { "particles", "hits", "hexahedrons", "blocks", "clusters", "jets", "tracks", "lines" };

        private static bool HasEventKinds(Dictionary<string, object> owner)
        {
            foreach (var kv in owner)
                if (kv.Value is List<object> l && l.Count > 0 && EventKinds.Contains(kv.Key))
                    return true;
            return false;
        }

        // An object list as the loader's kinds (lists in owner, added to any
        // it has): objects that change as event objects, still ones as model
        // parts (ModelParts), or left out when !still. Returns whether any
        // was still.
        private static bool Kinds(List<object> objs, Resolver resolver, Context cx, string where, Dictionary<string, object> owner,
                                  bool still = true)
        {
            var lists = new Dictionary<string, List<object>>();
            bool anyStill = false;
            // (one closure for the list; which object is added to a message
            // only when there is one)
            Action<Leaf> take = leaf =>
            {
                if (!Timed(leaf, cx))
                {
                    anyStill = true;
                    if (!still) return;
                    if (!lists.TryGetValue(ModelParts, out List<object> m)) lists[ModelParts] = m = new List<object>();
                    ModelLeaves(m, leaf, cx, where);
                    return;
                }
#if VIRTUE_DEV
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                string kind = EventLeaf(leaf, cx, where, out Dictionary<string, object> old);
                devTicks.TryGetValue(kind, out long acc);
                devTicks[kind] = acc + System.Diagnostics.Stopwatch.GetTimestamp() - t0;
                devCounts.TryGetValue(kind, out int cnt);
                devCounts[kind] = cnt + 1;
#else
                string kind = EventLeaf(leaf, cx, where, out Dictionary<string, object> old);
#endif
                if (!lists.TryGetValue(kind, out List<object> l)) lists[kind] = l = new List<object>();
                l.Add(old);
            };
            for (int i = 0; i < objs.Count; i++)
            {
                if (!(objs[i] is Dictionary<string, object> o)) continue;
                try { resolver.Leaves(o, i, where, take); }
                catch (FormatException e) when (e.Message.StartsWith(where, StringComparison.Ordinal))
                {
                    throw new FormatException(where + ", object " + i + e.Message.Substring(where.Length), e);
                }
            }
            foreach (var kv in lists)
            {
                if (owner.TryGetValue(kv.Key, out object had) && had is List<object> hl) hl.AddRange(kv.Value);
                else owner[kv.Key] = kv.Value;
            }
            return anyStill;
        }

        private static readonly HashSet<string> EventDrop = new HashSet<string>
            { "field", "segment", "profile", "vertices", "sides", "thickness", "interp" };

        // Path dicts made once per formula list (members share them).
        [ThreadStatic] private static Dictionary<List<object>, Dictionary<string, object>> paths;

        private sealed class RefEq : IEqualityComparer<List<object>>
        {
            public bool Equals(List<object> a, List<object> b) => ReferenceEquals(a, b);
            public int GetHashCode(List<object> a) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(a);
        }

        private static Dictionary<string, object> PathOf(object position, Context cx, ref bool usesTime)
        {
            if (position is Dictionary<string, object> keyed) return keyed;
            if (!(position is List<object> p) || p.Count != 3)
                throw new FormatException("a position must be [x, y, z]");
            paths ??= new Dictionary<List<object>, Dictionary<string, object>>(new RefEq());
            if (paths.TryGetValue(p, out var d))
            {
                foreach (object x in d.Values) if (x is string s && s.Contains("__t")) usesTime = true;
                return d;
            }
            d = new Dictionary<string, object>
            {
                { "x", Inline(p[0], cx, ref usesTime) }, { "y", Inline(p[1], cx, ref usesTime) }, { "z", Inline(p[2], cx, ref usesTime) }
            };
            paths[p] = d;
            return d;
        }

        // One leaf as an object of the loader's kind; returns the kind.
        private static string EventLeaf(Leaf leaf, Context cx, string where, out Dictionary<string, object> o)
        {
            // (the leaf's own resolved fields become the object: no copy)
            o = leaf.fields;
            // (draw_order kept: EventObject.draw_order; a number only)
            if (o.TryGetValue("draw_order", out object dro) && !(dro is double)) o.Remove("draw_order");
            leaf.fields.TryGetValue("time", out object time);
            bool usesTime = false;
            Dictionary<string, object> ps = leaf.parameters;
            string kind;
            switch (leaf.type.Trim().ToLowerInvariant())
            {
                case "spheroid":
                {
                    bool keyed = leaf.position is Dictionary<string, object>;
                    if (keyed || time is List<object>)
                    {
                        kind = "particles";
                        if (!keyed && leaf.step != null)
                        {
                            // (a collection member: its object's path, compiled once, and its step)
                            o["path"] = PathOf(leaf.sharedPosition, cx, ref usesTime);
                            o[FileFormat.PathOffset] = leaf.step;
                        }
                        else
                            o["path"] = PathOf(leaf.position ?? new List<object> { 0.0, 0.0, 0.0 }, cx, ref usesTime);
                        if (keyed)
                        {
                            // shown over its keys only (and its time, if it has one)
                            List<object> range = KeyRange((Dictionary<string, object>)leaf.position, where);
                            if (time is List<object> tl && tl.Count == 2 && tl[0] is double a && tl[1] is double b)
                                range = new List<object> { Math.Max(a, (double)range[0]), Math.Min(b, (double)range[1]) };
                            else if (time is double ts)
                                range = new List<object> { Math.Max(ts, (double)range[0]), range[1] };
                            if ((double)range[1] < (double)range[0]) range[1] = range[0];
                            o["time"] = range;
                        }
                    }
                    else
                    {
                        kind = "hits";
                        // (no position: the origin; the loader's hits have no default)
                        o["position"] = leaf.position != null ? Inline(leaf.position, cx, ref usesTime) : new List<object> { 0.0, 0.0, 0.0 };
                    }
                    if (o.TryGetValue("size", out object sz)) o["size"] = Inline(cx.Array(sz, 0, "size", where), cx, ref usesTime);
                    break;
                }
                case "hexahedron":
                    if (leaf.position != null) o["position"] = Inline(leaf.position, cx, ref usesTime);
                    if (!VerticesChange(leaf, cx))
                    {
                        kind = "hexahedrons";
                        o["vertices"] = Vertices(leaf, cx, where);
                        if (leaf.rotation != null) o["rotation"] = Inline(leaf.rotation, cx, ref usesTime);
                        break;
                    }
                    // (a box whose size changes: a block, or a cluster's bar)
                    var vs = (List<object>)leaf.fields["vertices"];
                    string[] box = BoxSizes(vs, false), bar = box == null ? BoxSizes(vs, true) : null;
                    if (box != null)
                    {
                        kind = "blocks";
                        o["size"] = Inline(new List<object> { box[0], box[1], box[2] }, cx, ref usesTime);
                        if (leaf.rotation != null) o["rotation"] = Inline(leaf.rotation, cx, ref usesTime);
                    }
                    else if (bar != null && bar[0] == bar[1])
                    {
                        // (its rotation is the cluster's own: along its position)
                        kind = "clusters";
                        if (!o.ContainsKey("position")) o["position"] = new List<object> { 0.0, 0.0, 0.0 };
                        o["granularity"] = Inline(bar[0], cx, ref usesTime);
                        o["length"] = Inline(bar[2], cx, ref usesTime);
                    }
                    else throw new FormatException(where + ": vertices that change (formulas of t) aren't read yet");
                    break;
                case "tube":
                    kind = "jets";
                    Jet(leaf, o, cx, where, ref usesTime);
                    break;
                case "curve":
                {
                    bool inS = UsesName(Inline(leaf.position, cx, ref usesTime), "s");
                    if (inS)
                    {
                        kind = "lines";
                        object[] ends = CurveAt(leaf, cx, where, true, new[] { 0.0, 1.0 }, out bool moves);
                        o["start"] = ends[0];
                        o["end"] = ends[1];
                        // (a bent one: its points between, which FileFormat makes a moving line's)
                        int n = PieceCount(leaf, cx, where, CurveShapes(leaf, cx, where, moves, time));
                        if (n > 1)
                        {
                            var at = new double[n - 1];
                            for (int i = 1; i < n; i++) at[i - 1] = i / (double)n;
                            o["middle"] = new List<object>(CurveAt(leaf, cx, where, true, at, out _));
                        }
                        if (leaf.fields.TryGetValue("thickness", out object th)) o["thickness"] = Inline(th, cx, ref usesTime);
                    }
                    else
                    {
                        kind = "tracks";
                        o["path"] = PathOf(leaf.position, cx, ref usesTime);
                        if (leaf.fields.TryGetValue("thickness", out object th)) o["width"] = Inline(th, cx, ref usesTime);
                        if (leaf.fields.TryGetValue("segment", out object sg)) o["segment"] = sg;
                    }
                    break;
                }
                default:
                    throw new FormatException(where + ": type \"" + leaf.type + "\" isn't drawn in events");
            }
            if (o.TryGetValue("color", out object col))
            {
                col = cx.Array(col, 4, "color", where);
                if (col is List<object>) o["color"] = Inline(col, cx, ref usesTime);
            }
            if (o.TryGetValue("glow", out object gl) && gl is string) o["glow"] = Inline(gl, cx, ref usesTime);
            // fields of the new format the loader's kinds don't take (those it does were set above)
            foreach (string k in EventDrop)
            {
                if ((k == "thickness" && kind == "lines") || (k == "segment" && kind == "tracks") ||
                    (k == "vertices" && kind == "hexahedrons")) continue;
                o.Remove(k);
            }
            if (usesTime || (ps != null && ps.ContainsKey("__t0"))) ps = WithTimes(ps, o.TryGetValue("time", out object tt) ? tt : null);
            if (ps != null && ps.Count > 0) o["params"] = ps;
            return kind;
        }

        private static List<object> KeyRange(Dictionary<string, object> keyed, string where)
        {
            if (!(keyed.TryGetValue("keys", out object kv) && kv is List<object> keys && keys.Count > 0 &&
                  keys[0] is List<object> a && a.Count > 0 && a[0] is double t0 &&
                  keys[keys.Count - 1] is List<object> b && b.Count > 0 && b[0] is double t1))
                throw new FormatException(where + ": \"keys\" must be a list of [t, x, y, z]");
            return new List<object> { t0, t1 };
        }

        // An event tube with a cone's profile [[0, 0], [L, r], [L, 0]] as a
        // jet: length L, R = 2 atan(r / L), its direction from the rotation
        // [-asin(dy), atan2(dx, dz), 0].
        private static void Jet(Leaf leaf, Dictionary<string, object> o, Context cx, string where, ref bool usesTime)
        {
            if (!(leaf.fields.TryGetValue("profile", out object pv) && pv is List<object> prof && prof.Count == 3 &&
                  prof[1] is List<object> tip && tip.Count == 2))
                throw new FormatException(where + ": tubes other than jets (a cone profile) aren't read in events yet");
            object L = Inline(tip[0], cx, ref usesTime), r = Inline(tip[1], cx, ref usesTime);
            double rad = cx.rad;
            string F(object v) => v is double d ? d.ToString("R", CultureInfo.InvariantCulture) : "(" + v + ")";
            o["length"] = L;
            if (L is double ld && r is double rd) o["R"] = ld == 0 ? 0.0 : 2.0 * Math.Atan(rd / ld) / rad;
            else o["R"] = "2*atan(" + F(r) + "/" + F(L) + ")/" + F(rad);
            object rot = leaf.rotation != null ? Inline(leaf.rotation, cx, ref usesTime) : new List<object> { 0.0, 0.0, 0.0 };
            if (!(rot is List<object> rl) || rl.Count != 3) throw new FormatException(where + ": rotation must be [x, y, z]");
            if (Numbers(rl, 3) is double[] e)
            {
                double rx = e[0] * rad, ry = e[1] * rad;
                double dx = Math.Cos(rx) * Math.Sin(ry), dy = -Math.Sin(rx), dz = Math.Cos(rx) * Math.Cos(ry);
                double th = Math.Acos(Math.Max(-1.0, Math.Min(1.0, dz))), ph = Math.Atan2(dy, dx);
                o["angles"] = new List<object> { th / rad, ph / rad };
            }
            else
            {
                string rx = F(rl[0]) + "*" + F(rad), ry = F(rl[1]) + "*" + F(rad);
                string dx = "cos(" + rx + ")*sin(" + ry + ")", dy = "(-sin(" + rx + "))", dz = "cos(" + rx + ")*cos(" + ry + ")";
                o["angles"] = new List<object> { "acos(" + dz + ")/" + F(rad), "atan2(" + dy + "," + dx + ")/" + F(rad) };
            }
            if (leaf.position != null) o["position"] = Inline(leaf.position, cx, ref usesTime);
        }
    }
}
