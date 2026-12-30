using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using VirtueCore.Events;

namespace VirtueCore.Shared
{
    // Scene files (*.vworld.json, format 4.0.0 with "library" and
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
    //   a list. An object's tags add up: its own, then each instance it is
    //   in (inner to outer), then its event's (an event's "tags"; the events'
    //   defaults objects take each event's), a repeated tag keeping its
    //   first place. Defaults entries and tours ("alias/tag") go by these.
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
                            !(et is List<object> etl && etl.Count > 0 && etl.TrueForAll(x => x is string)))
                            throw new FormatException("library.defaults: an entry's \"tags\" must be a tag or a list of tags");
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

            // An entry's tags (null: none); it matches an object with any of them.
            private static bool EntryHas(Dictionary<string, object> e, string tag, out bool untagged)
            {
                untagged = !e.TryGetValue("tags", out object b) || b == null;
                if (untagged || tag == null) return false;
                // (upper and lower case alike, as tours' references)
                if (b is string s) return string.Equals(s.Trim(), tag, StringComparison.OrdinalIgnoreCase);
                if (b is List<object> l)
                    foreach (object x in l) if (x is string xs && string.Equals(xs.Trim(), tag, StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            }

            // Fields two entries decide alike (the same specificity, matched
            // through the same earliest tag) but give differently: a load
            // error unless something earlier or the object gives the field.
            public readonly Dictionary<Dictionary<string, object>[], List<(string field, Dictionary<string, object> a, Dictionary<string, object> b)>> ties =
                new Dictionary<Dictionary<string, object>[], List<(string, Dictionary<string, object>, Dictionary<string, object>)>>();

            // Defaults entries for a type and tags, most specific first.
            public Dictionary<string, object>[] Matching(string type, List<string> tags)
            {
                string key = (type ?? "") + "\u0001" + (tags == null ? "" : string.Join("\u0001", tags));
                if (matching.TryGetValue(key, out var found)) return found;
                var out_ = new List<Dictionary<string, object>>();
                var seen = new HashSet<Dictionary<string, object>>();
                var decided = new HashSet<string>();
                List<(string, Dictionary<string, object>, Dictionary<string, object>)> tied = null;
                for (int spec = 3; spec >= 1; spec--)
                {
                    IEnumerable<string> gs = spec >= 2 ? (IEnumerable<string>)(tags ?? new List<string>()) : new string[] { null };
                    foreach (string g in gs)
                    {
                        var group = new List<Dictionary<string, object>>();
                        foreach (var e in entries)
                        {
                            if (seen.Contains(e)) continue;
                            string et = e.TryGetValue("type", out object a) ? a as string : null;
                            bool has = EntryHas(e, g, out bool untagged);
                            if ((spec == 3 && g != null && et == type && has) ||
                                (spec == 2 && g != null && et == null && has) ||
                                (spec == 1 && et == type && untagged))
                                group.Add(e);
                        }
                        // (within a group: any field two give differently, not decided before)
                        var keys = new HashSet<string>();
                        foreach (var e in group) foreach (string k in FieldKeys(e)) keys.Add(k);
                        foreach (string k in keys)
                        {
                            if (decided.Contains(k) || spec < 2) continue;   // (the rule is for tag entries)
                            for (int x = 0; x < group.Count; x++)
                                for (int y = x + 1; y < group.Count; y++)
                                    if (FieldOf(group[x], k, out object vx) && FieldOf(group[y], k, out object vy) && !SameValue(vx, vy))
                                        (tied ??= new List<(string, Dictionary<string, object>, Dictionary<string, object>)>()).Add((k, group[x], group[y]));
                        }
                        foreach (string k in keys) decided.Add(k);
                        foreach (var e in group) { seen.Add(e); out_.Add(e); }
                    }
                }
                found = out_.ToArray();
                matching[key] = found;
                if (tied != null) ties[found] = tied;
                return found;
            }

            // An entry's fields, params and functions by name ("params.x",
            // "functions.f").
            private static IEnumerable<string> FieldKeys(Dictionary<string, object> e)
            {
                foreach (var kv in e)
                {
                    if (kv.Key == "type" || kv.Key == "tags") continue;
                    if (kv.Key == "params" && kv.Value is Dictionary<string, object> p) { foreach (var pk in p) yield return "params." + pk.Key; }
                    else if (kv.Key == "functions" && kv.Value is Dictionary<string, object> f) { foreach (var fk in f) yield return "functions." + FunctionName(fk.Key); }
                    else yield return kv.Key;
                }
            }

            private static bool FieldOf(Dictionary<string, object> e, string k, out object v)
            {
                v = null;
                if (k.StartsWith("params.", StringComparison.Ordinal))
                    return e.TryGetValue("params", out object p) && p is Dictionary<string, object> pd && pd.TryGetValue(k.Substring(7), out v);
                if (k.StartsWith("functions.", StringComparison.Ordinal))
                    return e.TryGetValue("functions", out object f) && f is Dictionary<string, object> fd && FunctionOf(fd, k.Substring(10), out v);
                return e.TryGetValue(k, out v);
            }

            // (a function compared whole: its arguments and its formula)
            private static bool FunctionOf(Dictionary<string, object> fd, string name, out object v)
            {
                foreach (var kv in fd)
                    if (FunctionName(kv.Key) == name) { v = new List<object> { kv.Key.Replace(" ", ""), kv.Value }; return true; }
                v = null;
                return false;
            }

            private static bool SameValue(object a, object b)
            {
                if (a is List<object> la && b is List<object> lb)
                {
                    if (la.Count != lb.Count) return false;
                    for (int i = 0; i < la.Count; i++) if (!SameValue(la[i], lb[i])) return false;
                    return true;
                }
                if (a is Dictionary<string, object> da && b is Dictionary<string, object> db)
                {
                    if (da.Count != db.Count) return false;
                    foreach (var kv in da) if (!db.TryGetValue(kv.Key, out object v) || !SameValue(kv.Value, v)) return false;
                    return true;
                }
                return Equals(a, b);
            }

            public static string Describe(Dictionary<string, object> e)
            {
                string t = e.TryGetValue("type", out object a) ? "type \"" + a + "\"" : null;
                string g = !e.TryGetValue("tags", out object b) ? null
                         : b is string s ? "tags \"" + s + "\""
                         : "tags [" + string.Join(", ", ((List<object>)b).ConvertAll(x => "\"" + x + "\"")) + "]";
                return "{" + (t != null && g != null ? t + ", " + g : t ?? g ?? "") + "}";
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

            // (an object's own, with the formula caches they were used with:
            // SceneFormat.Resolver swaps them in for its leaves)
            public Dictionary<List<object>, Dictionary<string, object>> paths;
            public Dictionary<List<object>, bool> changing;
            public Dictionary<string, bool> timedText;

            private readonly string label;   // (where they are given, for messages)

            public Functions(Dictionary<string, object> defs, Functions under = null, string label = "library.functions")
            {
                this.label = label;
                if (under != null)
                {
                    foreach (var kv in under.args) args[kv.Key] = kv.Value;
                    foreach (var kv in under.bodies) bodies[kv.Key] = kv.Value;
                    foreach (var kv in under.defaults) defaults[kv.Key] = kv.Value;
                }
                if (defs == null) return;
                foreach (var kv in defs)
                {
                    string sig = kv.Key.Trim();
                    int open = sig.IndexOf('(');
                    if (open <= 0 || !sig.EndsWith(")") || !(kv.Value is string body))
                        throw new FormatException(label + ": \"" + kv.Key + "\" must be name(args): \"formula\"");
                    string name = sig.Substring(0, open).Trim();
                    string inner = sig.Substring(open + 1, sig.Length - open - 2).Trim();
                    string[] names = inner.Length == 0 ? new string[0] : TopLevelSplit(inner).ConvertAll(s => s.Trim()).ToArray();
                    // "b=25": a default, for a call that leaves b out (trailing
                    // arguments only; a formula of params, never of t)
                    string[] given = null;
                    for (int k = 0; k < names.Length; k++)
                    {
                        int eq = names[k].IndexOf('=');
                        if (eq < 0)
                        {
                            if (given != null)
                                throw new FormatException(label + ": \"" + kv.Key + "\": only the last arguments can have defaults");
                            continue;
                        }
                        given ??= new string[names.Length];
                        string def = names[k].Substring(eq + 1).Trim();
                        names[k] = names[k].Substring(0, eq).Trim();
                        if (def.Length == 0 || Uses(def, "t"))
                            throw new FormatException(label + ": \"" + kv.Key + "\": a default must be a number or a formula of params, not of t");
                        given[k] = def;
                    }
                    args[name] = names;
                    if (given != null) defaults[name] = given; else defaults.Remove(name);
                    bodies[name] = body;
                }
            }

            // (per function: each argument's default, null where it has none;
            // no entry when none has one)
            private readonly Dictionary<string, string[]> defaults = new Dictionary<string, string[]>();

            // Text split at its top-level commas.
            private static List<string> TopLevelSplit(string text)
            {
                var parts = new List<string>();
                int depth = 0, from = 0;
                for (int i = 0; i < text.Length; i++)
                {
                    char c = text[i];
                    if (c == '(' || c == '[') depth++;
                    else if (c == ')' || c == ']') depth--;
                    else if (c == ',' && depth == 0) { parts.Add(text.Substring(from, i - from)); from = i + 1; }
                }
                parts.Add(text.Substring(from));
                return parts;
            }

            public string Inline(string text)
            {
                if (bodies.Count == 0 || text == null) return text;
                if (done.TryGetValue(text, out string r)) return r;
                r = Expand(text, 0);
                done[text] = r;
                return r;
            }

            // The functions being written out, outermost first (a call to one
            // of them inside itself is a loop: no recursion).
            private readonly List<string> calling = new List<string>();

            // (skip: the argument names of the function whose body this is,
            // which a function without arguments of the same name doesn't take)
            private string Expand(string text, int depth, string[] skip = null)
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
                        bool call = j < text.Length && text[j] == '(';
                        // (a named value that changes: a function without
                        // arguments, used by its bare name)
                        bool bare = !call && bodies.ContainsKey(name) && args[name].Length == 0 &&
                                    !(start > 0 && text[start - 1] == '.') && (skip == null || System.Array.IndexOf(skip, name) < 0);
                        if (bodies.ContainsKey(name) && (call || bare))
                        {
                            int after = i;
                            List<string> given = call ? Arguments(text, j, out after) : new List<string>();
                            string[] want = args[name];
                            defaults.TryGetValue(name, out string[] defs);
                            int required = want.Length;
                            if (defs != null) while (required > 0 && defs[required - 1] != null) required--;
                            if (given.Count > want.Length || given.Count < required)
                                throw new FormatException("library.functions: " + name + " takes " +
                                    (required == want.Length ? want.Length.ToString(CultureInfo.InvariantCulture)
                                                             : required + " to " + want.Length) + " arguments, given " + given.Count);
                            var values = new Dictionary<string, string>();
                            for (int k = 0; k < want.Length; k++)
                                values[want[k]] = "(" + (k < given.Count ? Expand(given[k], depth + 1, skip) : Expand(defs[k], depth + 1)) + ")";
                            int at = calling.IndexOf(name);
                            if (at >= 0)
                            {
                                var loop = calling.GetRange(at, calling.Count - at);
                                loop.Add(name);
                                calling.Clear();
                                throw new FormatException(label + ": functions call each other in a loop (" + string.Join(" -> ", loop) + "): a function can't call itself");
                            }
                            calling.Add(name);
                            string body;
                            try { body = Expand(bodies[name], depth + 1, want); }
                            finally { if (calling.Count > 0) calling.RemoveAt(calling.Count - 1); }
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

        // Whether function definitions give a function of that name.
        private static bool GivesFunction(Dictionary<string, object> defs, string name)
        {
            foreach (string sig in defs.Keys) if (FunctionName(sig) == name) return true;
            return false;
        }

        // A function's name in its signature ("f(a, b)": "f").
        private static string FunctionName(string sig)
        {
            int open = sig.IndexOf('(');
            return (open > 0 ? sig.Substring(0, open) : sig).Trim();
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
            public List<string> tags;                 // null: none (combined: its own, its instances', its event's)
            public Dictionary<string, object> fields; // resolved (no position, rotation, params, type, tags)
            public Dictionary<string, object> parameters;
            public object position;                   // composed; null: none
            // (when position is a formula plus a fixed step, the formula and
            // the step apart: a collection's members then share one path)
            public object sharedPosition;
            public List<object> step;
            public object rotation;
            public int top;
            // A "triangle": made a hexahedron (corners A, B, C, C twice:
            // Make) drawn as its one face, from one side.
            public bool triangle;
            // A "model": its 3D model file's full path (MakeModel).
            public string model;
            // An "image": made a hexahedron (its rectangle's corners twice:
            // MakeImage) drawn as that one face with its picture, the
            // picture file's full path.
            public string image;
        }

        private sealed class Resolver
        {
            private readonly Library lib;
            private readonly double rad;
            private readonly List<Dictionary<string, object>> chain = new List<Dictionary<string, object>>();
            private readonly Context cx;
            private Dictionary<string, object>[] lastEs;
            private string lastType;
            private object[] given = new object[4], lastGiven = new object[4];
            private int lastGivenCount = -1;
            private List<string> lastTagList;
            // an event's own params (over the library's and its defaults', under the objects')
            public Dictionary<string, object> eventParams;
            // an event's tags (added after its objects' own and their instances'; null: none)
            public List<string> eventTags;
            private Dictionary<Dictionary<string, object>[], Dictionary<string, object>> eventBase;
            public Resolver(Context cx) { lib = cx.lib; rad = cx.rad; this.cx = cx; }

            // An object's own "functions" -- given on it, a collection it is
            // in, or the defaults entries it matches -- merged name by name as
            // params are (entries least specific first, then the leaf out to
            // the top-level object), over the event's and the library's; null
            // when none gives any. Each set is made once (with the caches it
            // fills), so objects sharing one still share compiled formulas;
            // objects without stay exactly as before.
            private readonly Dictionary<object[], Functions> leafFns = new Dictionary<object[], Functions>(SameItems.Instance);
            private readonly List<object> fnKey = new List<object>();

            private Functions LeafFunctions(Dictionary<string, object>[] es, string where)
            {
                fnKey.Clear();
                for (int i = es.Length - 1; i >= 0; i--)
                    if (es[i].TryGetValue("functions", out object f)) fnKey.Add(FunctionDefs(f, "library.defaults " + Library.Describe(es[i])));
                for (int i = chain.Count - 1; i >= 0; i--)
                    if (chain[i].TryGetValue("functions", out object f)) fnKey.Add(FunctionDefs(f, where));
                if (fnKey.Count == 0) return null;
                fnKey.Add(cx.fn);
                object[] key = fnKey.ToArray();
                if (leafFns.TryGetValue(key, out Functions done)) return done;
                var merged = new Dictionary<string, object>();
                var bySig = new Dictionary<string, string>();   // (name to the signature it was given with)
                for (int k = 0; k < key.Length - 1; k++)
                    foreach (var kv in (Dictionary<string, object>)key[k])
                    {
                        string name = FunctionName(kv.Key);
                        if (bySig.TryGetValue(name, out string had)) merged.Remove(had);
                        bySig[name] = kv.Key;
                        merged[kv.Key] = kv.Value;
                    }
                done = new Functions(merged, cx.fn, where + ": \"functions\"");
                leafFns[key] = done;
                return done;
            }

            private static Dictionary<string, object> FunctionDefs(object f, string where) =>
                f as Dictionary<string, object>
                ?? throw new FormatException(where + ": \"functions\" must be an object of \"name(args)\": \"formula\"");

            // (the functions and caches in use outside the leaf)
            private bool swapped;
            private Functions outerFn;
            private Dictionary<List<object>, Dictionary<string, object>> outerPaths;
            private Dictionary<List<object>, bool> outerChanging;
            private Dictionary<string, bool> outerTimed;

            private void Swap(Functions f)
            {
                outerFn = cx.fn;
                outerPaths = paths; outerChanging = changing; outerTimed = timedText;
                paths = f.paths; changing = f.changing; timedText = f.timedText;
                cx.fn = f;
                swapped = true;
            }

            private void Unswap()
            {
                if (!swapped) return;
                Functions f = cx.fn;
                f.paths = paths; f.changing = changing; f.timedText = timedText;
                paths = outerPaths; changing = outerChanging; timedText = outerTimed;
                cx.fn = outerFn;
                outerFn = null; outerPaths = null; outerChanging = null; outerTimed = null;
                swapped = false;
            }

            private object Pos(Dictionary<string, object> n, string where) =>
                n.TryGetValue("position", out object v) ? cx.Array(v, 3, "position", where) : null;
            private object Rot(Dictionary<string, object> n, string where) =>
                n.TryGetValue("rotation", out object v) ? NegZ(cx.Array(v, 3, "rotation", where)) : null;

            // Every leaf of a top-level object, in order.
            public void Leaves(Dictionary<string, object> obj, int top, string where, Action<Leaf> take, Action<Dictionary<string, object>> missing = null)
            {
                chain.Clear();
                pendingTags.Clear();
                Walk(obj, top, where, take, missing, 0);
            }

            // Collection objects' name tags (GroupTag) not yet given to a
            // member, with their place in the chain: each goes to the first
            // member built inside it without a name tag of its own.
            private readonly List<(Dictionary<string, object> tag, int at)> pendingTags = new List<(Dictionary<string, object>, int)>();

            private void GiveGroupTag(Leaf leaf, string where)
            {
                if (pendingTags.Count == 0 || leaf.fields.ContainsKey("name")) return;
                var (tag, at) = pendingTags[0];
                pendingTags.RemoveAt(0);
                leaf.fields["name"] = tag["text"];
                if (tag.TryGetValue("position", out object p) && p != null)
                    leaf.fields["name_position"] = GroupTagPlace(p, at, leaf, where);
            }

            // A group tag's position (in its collection object's frame) from
            // the member it is given to, in that member's own frame: the
            // members' places and turns between them taken off (fixed at load).
            private List<object> GroupTagPlace(object p, int at, Leaf leaf, string where)
            {
                string w = where + ", name_tag.position";
                double[] Three(object v, string what)
                {
                    if (v is Dictionary<string, object>) throw new FormatException(w + ": the collection's members need fixed " + what + "s for a positioned name tag (not keyframes)");
                    List<object> l = Point(v, cx, leaf.parameters, w);
                    if (!(Numbers(l, 3) is double[] d)) throw new FormatException(w + ": must be [x, y, z]");
                    return d;
                }
                double[] pf = Three(cx.Array(p, 3, "position", w), "position");
                double f = rad * 180.0 / Math.PI;
                double[] R = { 1, 0, 0, 0, 1, 0, 0, 0, 1 };
                double qx = 0, qy = 0, qz = 0;   // (in Unity's frame: file x mirrored)
                bool curve = string.Equals(leaf.type?.Trim(), "curve", StringComparison.OrdinalIgnoreCase);
                for (int i = at + 1; i < chain.Count; i++)
                {
                    var n = chain[i];
                    object np = Pos(n, w);
                    if (np != null && !(curve && i == chain.Count - 1))
                    {
                        double[] v = Three(np, "position");
                        double ux = -v[0], uy = v[1], uz = v[2];
                        qx += R[0] * ux + R[1] * uy + R[2] * uz;
                        qy += R[3] * ux + R[4] * uy + R[5] * uz;
                        qz += R[6] * ux + R[7] * uy + R[8] * uz;
                    }
                    object nr = Rot(n, w);
                    if (nr != null)
                    {
                        double[] e = Three(nr, "rotation");
                        R = Rotation.Mul(R, Rotation.Matrix(e[0] * f, -e[1] * f, e[2] * f));
                    }
                }
                double dx = -pf[0] - qx, dy = pf[1] - qy, dz = pf[2] - qz;
                // (R's transpose: back into the member's frame)
                double ox = R[0] * dx + R[3] * dy + R[6] * dz;
                double oy = R[1] * dx + R[4] * dy + R[7] * dz;
                double oz = R[2] * dx + R[5] * dy + R[8] * dz;
                return new List<object> { Tidy(-ox), Tidy(oy), Tidy(oz) };
            }

            private void Walk(Dictionary<string, object> node, int top, string where, Action<Leaf> take,
                Action<Dictionary<string, object>> missing, int depth)
            {
                chain.Add(node);
                try
                {
                    if (!node.TryGetValue("collection", out object cv))
                    {
                        // (with its own functions, if it has any, until it is taken)
                        try { take(Make(top, where)); }
                        finally { Unswap(); }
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
                    int here = chain.Count - 1;
                    if (node.TryGetValue(GroupTag, out object gt) && gt is Dictionary<string, object> gtd) pendingTags.Add((gtd, here));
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
                    // (none of its members could take it: every one tagged)
                    pendingTags.RemoveAll(x => x.at == here);
                }
                finally { chain.RemoveAt(chain.Count - 1); }
            }

            private static readonly HashSet<string> NotFields = new HashSet<string>
                { "collection", "position", "rotation", "params", "functions", "type", "tags", "info", GroupTag };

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

            // The first ng given tags (leaf first) and the event's, as one list (null: none).
            private List<string> Combined(int ng, string where)
            {
                if (ng == 1 && eventTags == null) return TagList(given[0], where);
                if (ng == 0) return eventTags;
                var tags = new List<string>();
                for (int k = 0; k < ng; k++)
                {
                    List<string> l = TagList(given[k], where);
                    if (l != null) foreach (string t in l) if (!tags.Contains(t)) tags.Add(t);
                }
                if (eventTags != null) foreach (string t in eventTags) if (!tags.Contains(t)) tags.Add(t);
                return tags.Count > 0 ? tags : null;
            }

            // An event's "tags" (null: none).
            public static List<string> EventTagList(object given, string where) => TagList(given, where);

            // Keyframes in a value (the whole of it, or values in its list) with
            // formulas of params in their rows worked out; the same object when none.
            private object KeysIn(object v, Leaf leaf, string where)
            {
                if (v is Dictionary<string, object> d) return d.ContainsKey("keys") ? FixedKeys(d, cx, leaf.parameters, where) : v;
                if (v is List<object> l && l.Exists(x => x is Dictionary<string, object>))
                    return l.ConvertAll(x => x is Dictionary<string, object> kd && kd.ContainsKey("keys") ? FixedKeys(kd, cx, leaf.parameters, where) : x);
                return v;
            }

            private Leaf Make(int top, string where)
            {
                Leaf leaf = MakeCore(top, where);
                if (chain.Count == 1)
                    foreach (string k in NotFields) leaf.fields.Remove(k);
                GiveGroupTag(leaf, where);
                // A label alone ("type": "name_tag"): a point with its name tag
                // on it, no line (a spheroid too small to see, the tag at its
                // middle: not 0 across, as a static tag's place is kept in its
                // object's frame, ModelGeometry.CreateNameTag); it faces the
                // camera, so its rotation turns nothing of its own.
                if (string.Equals(leaf.type?.Trim(), "name_tag", StringComparison.OrdinalIgnoreCase))
                {
                    leaf.type = "spheroid";
                    leaf.fields["size"] = 1e-6;
                    leaf.fields.Remove("glow");
                    leaf.fields["name_position"] = new List<object> { 0.0, 0.0, 0.0 };
                    leaf.rotation = null;
                }
                // "time" and keyframe times fixed at load: formulas of params worked out
                if (leaf.fields.TryGetValue("time", out object tv) && AnyString(tv))
                    leaf.fields["time"] = tv is List<object> tl
                        ? (object)tl.ConvertAll(x => (object)Fixed(x, cx, leaf.parameters, "time", where))
                        : Fixed(tv, cx, leaf.parameters, "time", where);
                if (leaf.position is Dictionary<string, object> keyed) leaf.position = FixedKeys(keyed, cx, leaf.parameters, where);
                else leaf.position = KeysIn(leaf.position, leaf, where);
                if (leaf.fields.TryGetValue("color", out object cv) && cv is List<object> cl && cl.Exists(x => x is Dictionary<string, object>))
                    leaf.fields["color"] = cl.ConvertAll(x => x is Dictionary<string, object> kd ? FixedKeys(kd, cx, leaf.parameters, where) : x);
                else if (cv is Dictionary<string, object> ckd && ckd.ContainsKey("keys"))
                    leaf.fields["color"] = FixedKeys(ckd, cx, leaf.parameters, where);
                // (rotation and every other field: keys too, whole or one value
                // at a time -- size, glow, lengths, thickness, curve points ...)
                leaf.rotation = KeysIn(leaf.rotation, leaf, where);
                List<string> keyedFields = null;
                foreach (var kv in leaf.fields)
                    if (kv.Key != "color" && kv.Key != "time" && !NotFormulas.Contains(kv.Key) &&
                        (kv.Value is Dictionary<string, object> || kv.Value is List<object>))
                        (keyedFields ??= new List<string>()).Add(kv.Key);
                if (keyedFields != null)
                    foreach (string k in keyedFields) leaf.fields[k] = KeysIn(leaf.fields[k], leaf, where);
                // A triangle ("vertices": its 3 corners A, B, C): a hexahedron
                // whose front and back faces are both A, B, C, C, marked to be
                // drawn as that one face (one side) with its 3 edges
                // (ModelGeometry.BuildHexahedronMesh, EventOutline.Triangle),
                // so it is placed, turned, animated and keyed as one is.
                if (string.Equals(leaf.type?.Trim(), "triangle", StringComparison.OrdinalIgnoreCase))
                {
                    if (leaf.fields.ContainsKey("glow"))
                        throw new FormatException(where + ": " + FileFormat.GlowOnlyMessage);
                    if (!(leaf.fields.TryGetValue("vertices", out object tvv) && tvv is List<object> tri && tri.Count == 3))
                        throw new FormatException(where + ": a triangle needs 3 \"vertices\"");
                    foreach (object corner in tri)
                        if (!(corner is List<object> cp) || cp.Count != 3) throw new FormatException(where + ": each vertex must be [x, y, z]");
                    leaf.fields["vertices"] = new List<object> { tri[0], tri[1], tri[2], tri[2], tri[0], tri[1], tri[2], tri[2] };
                    leaf.type = "hexahedron";
                    leaf.triangle = true;
                }
                if (string.Equals(leaf.type?.Trim(), "image", StringComparison.OrdinalIgnoreCase)) MakeImage(leaf, where);
                else if (string.Equals(leaf.type?.Trim(), "model", StringComparison.OrdinalIgnoreCase)) MakeModel(leaf, where);
                else if (leaf.fields.ContainsKey("file"))
                    throw new FormatException(where + ": \"file\" is a field of images and 3D models only");
                // "glow": true, false, a number from 0 to 1 or a formula (of t:
                // an animated object; its value kept within 0 to 1),
                // spheroids and curves only (FileFormat.ReadGlow reads it)
                if (leaf.fields.TryGetValue("glow", out object glow))
                {
                    string type = leaf.type.Trim().ToLowerInvariant();
                    if (type == "hexahedron" || type == "tube")
                        throw new FormatException(where + ": " + FileFormat.GlowOnlyMessage);
                    if (!(glow is bool) && !(glow is string) && !(glow is double d && d >= 0.0 && d <= 1.0) &&
                        !(glow is Dictionary<string, object> gk && gk.ContainsKey("keys")))
                        throw new FormatException(where + ": \"glow\" must be true, false, a number from 0 to 1, a formula or keyframes (one value)");
                }
                // "accept_light": true lights an opaque spheroid, hexahedron,
                // triangle or tube by the scene's lights (EventMaterials.AcceptLight)
                if (leaf.fields.TryGetValue("accept_light", out object al))
                {
                    if (!(al is bool lit)) throw new FormatException(where + ": \"accept_light\" must be true or false");
                    if (lit)
                    {
                        string type = leaf.type.Trim().ToLowerInvariant();
                        if (leaf.image != null)
                            throw new FormatException(where + ": an image shows its picture as it is: \"accept_light\" is for spheroids, hexahedrons, triangles and tubes");
                        if (type == "model")
                            throw new FormatException(where + ": 3D models are always lit by the scene's lights: \"accept_light\" is for spheroids, hexahedrons, triangles and tubes");
                        if (type == "curve")
                            throw new FormatException(where + ": curves aren't lit: \"accept_light\" is for spheroids, hexahedrons, triangles and tubes");
                        if (leaf.fields.TryGetValue("glow", out object gl) && !(gl is bool gb && !gb))
                            throw new FormatException(where + ": a glowing object gives off its own light: \"accept_light\" is for objects without \"glow\"");
                    }
                }
                return leaf;
            }

            // An image ("file": its picture; "size": its width, the height
            // from the picture's proportions, or [width, height]): a
            // hexahedron whose front and back faces are both its rectangle
            // A, B, C, D (in the x-y plane, centered, its top toward +y; seen
            // from -z, A is its bottom left), marked to be drawn as that one
            // face with the picture (ModelGeometry.BuildImageMesh), so it is
            // placed, turned, animated and keyed as one is. The picture is
            // decoded here (ImageFiles.Load), on the loading thread.
            private static readonly string[] NotImageFields = { "vertices", "profile", "arc", "sides", "segment", "thickness" };

            private void MakeImage(Leaf leaf, string where)
            {
                if (leaf.fields.ContainsKey("glow"))
                    throw new FormatException(where + ": " + FileFormat.GlowOnlyMessage);
                foreach (string k in NotImageFields)
                    if (leaf.fields.ContainsKey(k))
                        throw new FormatException(where + ": \"" + k + "\" isn't a field of images" + (k == "vertices" ? " (their corners come from \"size\")" : ""));
                if (!(leaf.fields.TryGetValue("file", out object fv) && fv is string file) || file.Trim().Length == 0)
                    throw new FormatException(where + ": an image needs a \"file\" (its picture)");
                ImageFiles.Picture picture;
                string full;
                try
                {
                    full = SceneFiles.ResolveImage(cx.file, file);
                    picture = ImageFiles.Load(full);
                }
                catch (FormatException e) { throw new FormatException(where + ": " + e.Message, e); }
                object w, h;
                object size = leaf.fields.TryGetValue("size", out object sv) ? cx.Array(sv, 0, "size", where) : 1.0;
                string tall = (picture.height / (double)picture.width).ToString("R", CultureInfo.InvariantCulture);
                const string SizeMessage = ": an image's \"size\" must be its width (a number or a formula) or [width, height]";
                if (size is List<object> two)
                {
                    if (two.Count != 2) throw new FormatException(where + SizeMessage);
                    w = two[0];
                    h = two[1];
                }
                else
                {
                    w = size;
                    h = size is double d ? d * picture.height / picture.width
                      : size is string s ? (object)("(" + s + ")*" + tall) : null;
                }
                foreach (object x in new[] { w, h })
                {
                    if (x is double xd) { if (!(xd > 0) || double.IsInfinity(xd)) throw new FormatException(where + ": an image's size must be above 0"); }
                    else if (x is Dictionary<string, object>)
                        throw new FormatException(where + ": an image's size can't be keyframes (a formula of t can change it)");
                    else if (!(x is string)) throw new FormatException(where + SizeMessage);
                }
                object Half(object v, bool minus) =>
                    v is double d ? (object)((minus ? -0.5 : 0.5) * d) : (minus ? "-(" + (string)v + ")/2" : "(" + (string)v + ")/2");
                List<object> Corner(bool left, bool bottom) =>
                    new List<object> { Half(w, !left), Half(h, bottom), 0.0 };   // (file x: left is +x seen from -z)
                List<object> a = Corner(true, true), b = Corner(false, true), c = Corner(false, false), dd = Corner(true, false);
                leaf.fields["vertices"] = new List<object> { a, b, c, dd, a, b, c, dd };
                leaf.fields.Remove("size");
                leaf.fields.Remove("file");
                // (no color: the picture as it is -- white, opaque)
                if (!leaf.fields.ContainsKey("color")) leaf.fields["color"] = new List<object> { 1.0, 1.0, 1.0, 1.0 };
                leaf.type = "hexahedron";
                leaf.image = full;
            }

            // A 3D model ("file": its 3D model file, ModelFiles' kinds; "size":
            // one number or [x, y, z] multiplying the file's own numbers, which
            // count as the world's length unit): placed and turned as any
            // object, static only (ModelLeaf; EventLeaf refuses it). The file
            // is found here, on the loading thread; TriLib reads it when the
            // object is built (ModelGeometry.MakeModel).
            private static readonly string[] NotModelFields = { "vertices", "profile", "arc", "sides", "segment", "thickness" };

            private void MakeModel(Leaf leaf, string where)
            {
                if (leaf.fields.ContainsKey("glow"))
                    throw new FormatException(where + ": " + FileFormat.GlowOnlyMessage);
                foreach (string k in NotModelFields)
                    if (leaf.fields.ContainsKey(k))
                        throw new FormatException(where + ": \"" + k + "\" isn't a field of 3D models");
                if (!(leaf.fields.TryGetValue("file", out object fv) && fv is string file) || file.Trim().Length == 0)
                    throw new FormatException(where + ": a 3D model needs a \"file\" (its 3D model file)");
                try { leaf.model = SceneFiles.ResolveModel(cx.file, file); }
                catch (FormatException e) { throw new FormatException(where + ": " + e.Message, e); }
                if (leaf.fields.TryGetValue("size", out object sv) && sv is Dictionary<string, object>)
                    throw new FormatException(where + ": a 3D model's size can't be keyframes (3D models are static)");
                leaf.fields.Remove("file");
                // (no color: the model's own colors, untinted)
                if (!leaf.fields.ContainsKey("color")) leaf.fields["color"] = new List<object> { 1.0, 1.0, 1.0, 1.0 };
                leaf.type = "model";
            }

            private Leaf MakeCore(int top, string where)
            {
                var leaf = new Leaf { top = top };
                for (int i = chain.Count - 1; i >= 0; i--)
                    if (chain[i].TryGetValue("type", out object t)) { leaf.type = t as string; break; }
                if (leaf.type == null) throw new FormatException(where + ": no \"type\" (on the object or its collection)");
                // Tags add up: the object's own, then each instance it is in
                // (inner to outer), then its event's; a repeated tag keeps its
                // first place.
                int ng = 0;
                for (int i = chain.Count - 1; i >= 0; i--)
                {
                    var n = chain[i];
                    if (n.TryGetValue("tags", out object g) && g != null)
                    {
                        if (ng == given.Length) Array.Resize(ref given, ng * 2);
                        given[ng++] = g;
                    }
                    else if (n.ContainsKey("group")) throw new FormatException(where + ": \"group\" is now \"tags\"");
                }
                // (neighbours mostly share their type and tags)
                bool same = lastEs != null && leaf.type == lastType && ng == lastGivenCount;
                for (int k = 0; same && k < ng; k++)
                    same = ReferenceEquals(given[k], lastGiven[k]) || given[k] is string tagNow && lastGiven[k] is string tagBefore && tagNow == tagBefore;
                Dictionary<string, object>[] es;
                if (same)
                {
                    es = lastEs;
                    leaf.tags = lastTagList;
                }
                else
                {
                    leaf.tags = Combined(ng, where);
                    es = lib.Matching(leaf.type, leaf.tags);
                    lastEs = es; lastType = leaf.type; lastTagList = leaf.tags;
                    if (lastGiven.Length < ng) lastGiven = new object[given.Length];
                    Array.Copy(given, lastGiven, ng);
                    lastGivenCount = ng;
                }

                // (two tag entries that decide a field alike but differ: an error,
                // unless the object gives it -- looked at before the entries' fields
                // are added, into the object itself when it is outside collections)
                if (lib.ties.TryGetValue(es, out var tied))
                    foreach (var (field, a, b) in tied)
                    {
                        bool given = false;
                        foreach (var n in chain)
                            if (field.StartsWith("params.", StringComparison.Ordinal)
                                    ? n.TryGetValue("params", out object np) && np is Dictionary<string, object> npd && npd.ContainsKey(field.Substring(7))
                                    : field.StartsWith("functions.", StringComparison.Ordinal)
                                    ? n.TryGetValue("functions", out object nf) && nf is Dictionary<string, object> nfd && GivesFunction(nfd, field.Substring(10))
                                    : n.ContainsKey(field))
                            { given = true; break; }
                        if (!given)
                            throw new FormatException(where + ": library.defaults entries " + Library.Describe(a) + " and " + Library.Describe(b) +
                                                      " both decide \"" + field + "\" with different values (give it on the object, or make them agree)");
                    }

                // functions: the object's own (see LeafFunctions), in use from
                // here until the leaf is taken (Walk)
                if (LeafFunctions(es, where) is Functions ownFns) Swap(ownFns);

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

                // params: base (library, entries), the event's, then the chain from the leaf out
                Dictionary<string, object> ps = lib.BaseParams(es);
                if (eventParams != null)
                {
                    eventBase ??= new Dictionary<Dictionary<string, object>[], Dictionary<string, object>>();
                    if (!eventBase.TryGetValue(es, out var eb))
                    {
                        eb = ps != null ? new Dictionary<string, object>(ps) : new Dictionary<string, object>();
                        foreach (var kv in eventParams) eb[kv.Key] = kv.Value;
                        eventBase[es] = eb;
                    }
                    ps = eb;
                }
                bool own = false;
                foreach (var n in chain) if (n.ContainsKey("params")) { own = true; break; }
                if (own)
                {
                    var merged = ps != null ? new Dictionary<string, object>(ps) : new Dictionary<string, object>();
                    for (int i = chain.Count - 1; i >= 0; i--)
                        if (chain[i].TryGetValue("params", out object p))
                        {
                            if (!(p is Dictionary<string, object> pd))
                                throw new FormatException(where + ": \"params\" must be an object of named numbers or formulas");
                            foreach (var kv in pd) merged[kv.Key] = kv.Value;
                        }
                    ps = merged;
                }
                leaf.parameters = cx.Params(ps, where);

                // position and rotation: composed from the leaf out
                bool anyPos = false, anyRot = false;
                foreach (var n in chain) { anyPos |= n.ContainsKey("position"); anyRot |= n.ContainsKey("rotation"); }
                // (a curve's position is its shape: its own rotation turns that,
                // about the origin it is written from, before anything else)
                bool curve = string.Equals(leaf.type?.Trim(), "curve", StringComparison.OrdinalIgnoreCase);
                object defaultRot = null;
                if (!anyRot) foreach (var e in es) if (e.ContainsKey("rotation")) { defaultRot = Rot(e, where); break; }
                if (!anyPos && !anyRot)
                {
                    foreach (var e in es) if (e.ContainsKey("position")) { leaf.position = Pos(e, where); break; }
                    leaf.rotation = defaultRot;
                    if (curve && leaf.position != null && leaf.rotation != null) leaf.position = TurnedBy(leaf.position, leaf.rotation, rad, where);
                    return leaf;
                }
                object curveRot = curve ? Rot(chain[chain.Count - 1], where) ?? defaultRot : null;
                object pos = null, rot = null;
                object shared = null;      // (see Leaf.sharedPosition)
                List<object> step = null;
                for (int i = chain.Count - 1; i >= 0; i--)
                {
                    var n = chain[i];
                    object np = Pos(n, where);
                    object nr = Rot(n, where);
                    if (i == chain.Count - 1)
                    {
                        pos = np; rot = nr;
                        if (curveRot != null && pos != null) pos = TurnedBy(pos, curveRot, rad, where);
                        continue;
                    }
                    // (a fixed step from a formula of t: kept apart while it is the last place added)
                    if (np != null) { shared = null; step = null; }
                    if (np is List<object> npl && !(Numbers(np, 3) is double[]) && pos is List<object> pl && Numbers(pos, 3) is double[] pn &&
                        (pn[0] != 0 || pn[1] != 0 || pn[2] != 0) && (nr == null || Numbers(nr, 3) is double[] ne && ne[0] == 0 && ne[1] == 0 && ne[2] == 0))
                    {
                        shared = npl;
                        step = pl;
                    }
                    // (and the other way round: a member that moves, in an
                    // object at a fixed place -- its formula then the same
                    // text in every object)
                    else if (np is List<object> npf && Numbers(np, 3) is double[] nn && (nn[0] != 0 || nn[1] != 0 || nn[2] != 0) &&
                             pos is List<object> pf && !(Numbers(pos, 3) is double[]) &&
                             (nr == null || Numbers(nr, 3) is double[] ze && ze[0] == 0 && ze[1] == 0 && ze[2] == 0))
                    {
                        shared = pf;
                        step = npf;
                    }
                    // The object's rotation turns the whole member about the
                    // object's origin: numbers, formulas of t or keys, as on
                    // any object; the member's own rotation stays inside it.
                    Quaternion? turn = null;
                    double[] ne3 = nr != null ? Numbers(nr, 3) : null;
                    bool changing = nr != null && ne3 == null;
                    if (nr != null)
                    {
                        if (ne3 != null && (ne3[0] != 0 || ne3[1] != 0 || ne3[2] != 0)) turn = ToUnity(ne3, rad);
                        if (rot == null) rot = nr;
                        else if (!changing && Numbers(rot, 3) is double[] me)
                        {
                            if (turn.HasValue) rot = FromUnity(turn.Value * ToUnity(me, rad), rad);
                        }
                        else if (changing || turn.HasValue) rot = Composed(nr, rot, rad, where);
                    }
                    pos = changing ? (pos == null ? null : TurnedBy(pos, nr, rad, where)) : Turned(pos, turn, where, ne3, rad);
                    pos = pos == null ? np : np == null ? pos : Add(np, pos, where);
                }
                if (!anyPos)
                    foreach (var e in es)
                        if (e.ContainsKey("position"))
                        {
                            pos = Pos(e, where);
                            if (curveRot != null) pos = TurnedBy(pos, curveRot, rad, where);
                            break;
                        }
                if (!anyRot) rot = defaultRot;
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

        // A place turned: numbers by the turn; formulas (turnE: the turn as a
        // file rotation, in units of rad) as formula text, each axis a sum of
        // the three, so a member that moves or a curve turns too.
        private static object Turned(object pos, Quaternion? turn, string where, double[] turnE = null, double rad = 0.0)
        {
            if (!turn.HasValue || pos == null) return pos;
            if (!(Numbers(pos, 3) is double[] p))
            {
                if (turnE == null)
                    throw new FormatException(where + ": a member's position that changes can't be turned (its collection's object has a rotation)");
                var e = new List<object> { turnE[0], turnE[1], turnE[2] };
                return TurnedBy(pos, e, rad, where);
            }
            Vector3 r = turn.Value * new Vector3((float)-p[0], (float)p[1], (float)p[2]);
            return new List<object> { Tidy(-r.x), Tidy(r.y), Tidy(r.z) };
        }

        // A place [x, y, z] (numbers, formulas, keys) turned by a rotation
        // [x, y, z] (numbers, formulas, keys) about the origin, as Unity's
        // Euler(x, -y, z) turns (-x, y, z): each axis a formula of the
        // three, numbers worked out. Keys go in as their formula text.
        private static object TurnedBy(object pos, object rotation, double rad, string where)
        {
            if (HasKeys(pos)) pos = KeysAsText(pos);
            if (HasKeys(rotation)) rotation = KeysAsText(rotation);
            if (!(pos is List<object> pl) || pl.Count != 3) throw new FormatException(where + ": a position must be [x, y, z]");
            if (!(rotation is List<object> rl) || rl.Count != 3) throw new FormatException(where + ": rotation must be [x, y, z]");
            object A(object v, bool minus) =>
                v is double d ? (minus ? -d : d) * rad : "(" + (minus ? "-(" + v + ")" : "(" + v + ")") + ")*" + rad.ToString("R", CultureInfo.InvariantCulture);
            object ax = A(rl[0], false), ay = A(rl[1], true), az = A(rl[2], false);
            object cx = Cos(ax), sx = Sin(ax), cy = Cos(ay), sy = Sin(ay), cz = Cos(az), sz = Sin(az);
            // R = Ry Rx Rz (Unity's), then the file's mirrored x: M = S R S, S = diag(-1, 1, 1)
            var m = new object[3, 3];
            m[0, 0] = SAdd(SMul(cy, cz), SMul(SMul(sy, sx), sz));
            m[0, 1] = SNeg(SAdd(SNeg(SMul(cy, sz)), SMul(SMul(sy, sx), cz)));
            m[0, 2] = SNeg(SMul(sy, cx));
            m[1, 0] = SNeg(SMul(cx, sz));
            m[1, 1] = SMul(cx, cz);
            m[1, 2] = SNeg(sx);
            m[2, 0] = SNeg(SAdd(SNeg(SMul(sy, cz)), SMul(SMul(cy, sx), sz)));
            m[2, 1] = SAdd(SMul(sy, sz), SMul(SMul(cy, sx), cz));
            m[2, 2] = SMul(cy, cx);
            var o = new List<object>(3);
            for (int i = 0; i < 3; i++)
            {
                object sum = 0.0;
                for (int j = 0; j < 3; j++)
                {
                    if (pl[j] is Dictionary<string, object>) throw new FormatException(where + ": a position must be [x, y, z]");
                    sum = SAdd(sum, SMul(m[i, j], pl[j]));
                }
                o.Add(sum);
            }
            return o;
        }

        // A rotation [x, y, z] (numbers, formulas, keys) as Unity's matrix
        // R = Ry Rx Rz of Euler(x, -y, z), entries numbers or formula text.
        private static object[,] UnityMatrix(object rotation, double rad, string where)
        {
            if (HasKeys(rotation)) rotation = KeysAsText(rotation);
            if (!(rotation is List<object> rl) || rl.Count != 3) throw new FormatException(where + ": rotation must be [x, y, z]");
            object A(object v, bool minus) =>
                v is double d ? (minus ? -d : d) * rad : "(" + (minus ? "-(" + v + ")" : "(" + v + ")") + ")*" + rad.ToString("R", CultureInfo.InvariantCulture);
            object ax = A(rl[0], false), ay = A(rl[1], true), az = A(rl[2], false);
            object cx = Cos(ax), sx = Sin(ax), cy = Cos(ay), sy = Sin(ay), cz = Cos(az), sz = Sin(az);
            var r = new object[3, 3];
            r[0, 0] = SAdd(SMul(cy, cz), SMul(SMul(sy, sx), sz));
            r[0, 1] = SAdd(SNeg(SMul(cy, sz)), SMul(SMul(sy, sx), cz));
            r[0, 2] = SMul(sy, cx);
            r[1, 0] = SMul(cx, sz);
            r[1, 1] = SMul(cx, cz);
            r[1, 2] = SNeg(sx);
            r[2, 0] = SAdd(SNeg(SMul(sy, cz)), SMul(SMul(cy, sx), sz));
            r[2, 1] = SAdd(SMul(sy, sz), SMul(SMul(cy, sx), cz));
            r[2, 2] = SMul(cy, cx);
            return r;
        }

        // The rotation `inner` inside `outer` (either may change: formulas
        // or keys) as one file rotation: Unity's Q_outer * Q_inner, its
        // Euler angles read back from the product matrix as formulas.
        private static List<object> Composed(object outer, object inner, double rad, string where)
        {
            object[,] a = UnityMatrix(outer, rad, where), b = UnityMatrix(inner, rad, where);
            object P(int i, int j) => SAdd(SAdd(SMul(a[i, 0], b[0, j]), SMul(a[i, 1], b[1, j])), SMul(a[i, 2], b[2, j]));
            string r = rad.ToString("R", CultureInfo.InvariantCulture);
            string Txt(object v) => v is double d ? d.ToString("R", CultureInfo.InvariantCulture) : "(" + v + ")";
            // R = Ry Rx Rz: R12 = -sin x, R02/R22 = tan y, R10/R11 = tan z
            object x = "asin(max(-1,min(1," + Txt(SNeg(P(1, 2))) + ")))";
            object y = "atan2(" + Txt(P(0, 2)) + "," + Txt(P(2, 2)) + ")";
            object z = "atan2(" + Txt(P(1, 0)) + "," + Txt(P(1, 1)) + ")";
            return new List<object> { "(" + x + ")/" + r, "-(" + y + ")/" + r, "(" + z + ")/" + r };
        }

        // (formula text with numbers worked out: a, b numbers or text)
        private static string SText(object v) => v is double d ? "(" + d.ToString("R", CultureInfo.InvariantCulture) + ")" : "(" + v + ")";
        private static object SMul(object a, object b)
        {
            if (a is double da && b is double db) return da * db;
            if (a is double z1 && z1 == 0.0 || b is double z2 && z2 == 0.0) return 0.0;
            if (a is double o1 && o1 == 1.0) return b;
            if (b is double o2 && o2 == 1.0) return a;
            return SText(a) + "*" + SText(b);
        }
        private static object SAdd(object a, object b)
        {
            if (a is double da && b is double db) return da + db;
            if (a is double z1 && z1 == 0.0) return b;
            if (b is double z2 && z2 == 0.0) return a;
            return SText(a) + "+" + SText(b);
        }
        private static object SNeg(object a) => a is double d ? -d : "-" + SText(a);
        private static object Cos(object a) => a is double d ? Math.Cos(d) : "cos(" + a + ")";
        private static object Sin(object a) => a is double d ? Math.Sin(d) : "sin(" + a + ")";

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
            public string file;  // the scene file's full path (an image's picture is found from it)

            // A curve's formula at a value of s (sv, written "(0.25)"): one
            // text for every curve that has that formula -- the members of a
            // collection in each of its objects -- rather than a copy each.
            private Dictionary<(string, string), string> atS;
            public string AtS(string text, string sv)
            {
                atS ??= new Dictionary<(string, string), string>();
                if (atS.TryGetValue((text, sv), out string done)) return done;
                done = Replace(text, new Dictionary<string, string> { { "s", sv } });
                if (atS.Count > 200000) atS.Clear();
                atS[(text, sv)] = done;
                return done;
            }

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
                var k = new Dictionary<string, double>();
                if (ps != null)
                    foreach (var kv in ps)
                    {
                        if (!(kv.Value is double v))
                            throw new FormatException(where + ": param \"" + kv.Key + "\" must be a number or a formula of other params");
                        k[kv.Key] = v;
                    }
                return k;
            }

            // Params with their formulas worked out: each a formula of the
            // other params (and the functions, Math's), never of t, so
            // fixed at load. The same set (by reference) is worked out once.
            private Dictionary<Dictionary<string, object>, Dictionary<string, object>> resolved;
            private Functions resolvedWith;
            private Dictionary<Functions, Dictionary<Dictionary<string, object>, Dictionary<string, object>>> resolvedBy;
            public Dictionary<string, object> Params(Dictionary<string, object> ps, string where)
            {
                if (ps == null) return null;
                bool any = false;
                foreach (var kv in ps) if (!(kv.Value is double)) { any = true; break; }
                if (!any) return ps;
                if (!ReferenceEquals(resolvedWith, fn) || resolved == null || resolved.Count > 4096)
                {
                    // (one set per functions in use: an object's own come and go)
                    resolvedBy ??= new Dictionary<Functions, Dictionary<Dictionary<string, object>, Dictionary<string, object>>>();
                    if (resolved != null && resolvedWith != null && resolved.Count <= 4096) resolvedBy[resolvedWith] = resolved;
                    if (!resolvedBy.TryGetValue(fn, out resolved) || resolved.Count > 4096)
                        resolvedBy[fn] = resolved = new Dictionary<Dictionary<string, object>, Dictionary<string, object>>(SameDictionary.Instance);
                    resolvedWith = fn;
                }
                if (resolved.TryGetValue(ps, out var done)) return done;
                var k = new Dictionary<string, double>();
                foreach (var kv in ps) if (kv.Value is double d) k[kv.Key] = d;
                var busy = new HashSet<string>();
                foreach (var kv in ps) if (!(kv.Value is double)) Param(kv.Key, ps, k, busy, where);
                done = new Dictionary<string, object>(ps.Count);
                foreach (var kv in ps) done[kv.Key] = k[kv.Key];
                resolved[ps] = done;
                return done;
            }

            private void Param(string name, Dictionary<string, object> ps, Dictionary<string, double> k, HashSet<string> busy, string where)
            {
                if (k.ContainsKey(name)) return;   // (a number, or worked out already)
                string label = where + ": param \"" + name + "\"";
                if (!(ps[name] is string s))
                    throw new FormatException(label + " must be a number or a formula of other params");
                if (!busy.Add(name))
                    throw new FormatException(label + " depends on itself");
                string text = fn.Inline(s);
                if (Uses(text, "t") || text.IndexOf("time[", StringComparison.Ordinal) >= 0)
                    throw new FormatException(label + " can't use t: params are fixed at load (" + s + ")");
                foreach (var kv in ps)
                {
                    if (k.ContainsKey(kv.Key) || !Uses(text, kv.Key)) continue;
                    if (kv.Key == name || busy.Contains(kv.Key))
                        throw new FormatException(label + " depends on itself" + (kv.Key == name ? "" : " (through \"" + kv.Key + "\")"));
                    Param(kv.Key, ps, k, busy, where);
                }
                double v;
                try { v = PathExpression.Compile(text, k)(0.0); }
                catch (FormatException e) { throw new FormatException(label + ": " + e.Message); }
                busy.Remove(name);
                k[name] = v;
            }
        }

        // Arrays alike item by item (each the same object).
        private sealed class SameItems : IEqualityComparer<object[]>
        {
            public static readonly SameItems Instance = new SameItems();
            public bool Equals(object[] a, object[] b)
            {
                if (a.Length != b.Length) return false;
                for (int i = 0; i < a.Length; i++) if (!ReferenceEquals(a[i], b[i])) return false;
                return true;
            }
            public int GetHashCode(object[] a)
            {
                int h = a.Length;
                foreach (object x in a) h = h * 31 + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(x);
                return h;
            }
        }

        private sealed class SameDictionary : IEqualityComparer<Dictionary<string, object>>
        {
            public static readonly SameDictionary Instance = new SameDictionary();
            public bool Equals(Dictionary<string, object> a, Dictionary<string, object> b) => ReferenceEquals(a, b);
            public int GetHashCode(Dictionary<string, object> d) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(d);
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

        // Fields fixed at load: formulas of params and functions, never of t
        // (they don't make an object animated).
        private static readonly HashSet<string> LoadFixed = new HashSet<string> { "draw_order", "segment" };

        // A field fixed at load as its number (a formula worked out once).
        private static double Fixed(object v, Context cx, Dictionary<string, object> ps, string field, string where)
        {
            if (v is double d) return d;
            bool ut = false;
            object x = Inline(v, cx, ref ut);
            if (x is string s && (ut || Uses(s, "t")))
                throw new FormatException(where + ": \"" + field + "\" can't use t: it is fixed at load (" + v + ")");
            if (!(x is string || x is double))
                throw new FormatException(where + ": \"" + field + "\" must be a number or a formula");
            return Evaluate(x, cx.Constants(ps, where), where + ", " + field);
        }

        // Keyframes ({"keys": [[t, ...], ...]}) with formulas of params in
        // their rows worked out (fixed at load); the same object when none.
        private static Dictionary<string, object> FixedKeys(Dictionary<string, object> keyed, Context cx, Dictionary<string, object> ps, string where)
        {
            if (!(keyed.TryGetValue("keys", out object kv) && kv is List<object> keys) || !AnyString(keys)) return keyed;
            var rows = new List<object>(keys.Count);
            foreach (object r in keys)
                rows.Add(r is List<object> row && AnyString(row)
                    ? row.ConvertAll(x => x is string ? (object)Fixed(x, cx, ps, "keys", where) : x)
                    : r);
            var copy = new Dictionary<string, object>(keyed) { ["keys"] = rows };
            return copy;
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
                if (!NotFormulas.Contains(kv.Key) && !LoadFixed.Contains(kv.Key) && TimedValue(kv.Value, cx)) return true;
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
                    if (d.ContainsKey("keys")) return true;   // (keyframes: a value that changes)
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
        // A file's numbers fixed at load outside its objects, given as
        // formulas of the library's params (an event's: its own over them)
        // and functions, never of t: header and event scale, includes'
        // position, rotation and scale, playback (time_before, time_after,
        // speed) and color_bar.range. Worked out in place, once.
        private static void FixFileNumbers(Dictionary<string, object> root, Dictionary<string, object> header)
        {
            lock (numbersFixed)
            {
                if (numbersFixed.TryGetValue(root, out _)) return;
                FixFileNumbersOnce(root, header);
                numbersFixed.Add(root, root);
            }
        }

        private static void FixFileNumbersOnce(Dictionary<string, object> root, Dictionary<string, object> header)
        {
            var lib = new Library(root);
            var cx = new Context { lib = lib, fn = lib.functions, rad = AngleRad(header), c = SpeedOfLight(header) };
            Dictionary<string, object> ps = null;
            bool psDone = false;
            Dictionary<string, object> P() { if (!psDone) { ps = cx.Params(lib.parameters, "library.params"); psDone = true; } return ps; }
            void One(Dictionary<string, object> d, string key, Func<Dictionary<string, object>> p, string where)
            {
                if (d == null || !d.TryGetValue(key, out object v)) return;
                if (v is string) d[key] = Fixed(v, cx, p(), key, where);
                else if (v is List<object> l && AnyString(l))
                    d[key] = l.ConvertAll(x => x is string ? (object)Fixed(x, cx, p(), key, where) : x);
            }
            void Event(Dictionary<string, object> e, Func<Dictionary<string, object>> p, string where)
            {
                foreach (string k in new[] { "scale", "time_before", "time_after", "speed" }) One(e, k, p, where);
                if (e.TryGetValue("color_bar", out object cb) && cb is Dictionary<string, object> cbd) One(cbd, "range", p, where + ", color_bar");
            }
            One(header, "scale", P, "header");
            if (header.TryGetValue("include", out object iv) && iv is List<object> incs)
                for (int i = 0; i < incs.Count; i++)
                    if (incs[i] is Dictionary<string, object> inc)
                        foreach (string k in new[] { "position", "rotation", "scale" }) One(inc, k, P, "header.include " + i);
            if (lib.eventsEntry != null) Event(lib.eventsEntry, P, "library.defaults (events)");
            if (root.TryGetValue("events", out object ev) && ev is List<object> events)
                for (int i = 0; i < events.Count; i++)
                {
                    if (!(events[i] is Dictionary<string, object> e)) continue;
                    Func<Dictionary<string, object>> ep = P;
                    if (e.TryGetValue("params", out object epv) && epv is Dictionary<string, object> epd && epd.Count > 0)
                    {
                        Dictionary<string, object> mine = null;
                        ep = () =>
                        {
                            if (mine != null) return mine;
                            var m = P() != null ? new Dictionary<string, object>(lib.parameters) : new Dictionary<string, object>();
                            foreach (var kv in epd) m[kv.Key] = kv.Value;
                            return mine = cx.Params(m, "event " + i);
                        };
                    }
                    Event(e, ep, "event " + i);
                }
        }
        // (files already done, by reference; events read at once share it)
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Dictionary<string, object>, object> numbersFixed =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Dictionary<string, object>, object>();

        // ------------------------------------------------- the file as written
        //
        // The file format as written turned into the form the rest of the
        // reader works with, once per parsed file:
        //  - "info" taken out of every object of the file (notes, never read);
        //  - the file-wide defaults entry (neither "type" nor "tags": its
        //    "units" and "scale") made the header's units and scale, with the
        //    default units (m, s, GeV, deg) for any left out;
        //  - each "functions" split: a name with arguments ("f(a)") is a
        //    function; one without is a named value, a param when nothing it
        //    uses changes with t or s (in this file), else a function without
        //    arguments, used by its bare name;
        //  - reserved names refused as function or argument names.
        // (Rotations about z: Rot and the includes' turn, which take the
        // file's turn, counterclockwise, to the reader's.)

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Dictionary<string, object>, object> upgraded =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Dictionary<string, object>, object>();

        private static readonly string[] DefaultUnits = { "length", "m", "time", "s", "energy", "GeV", "angle", "deg" };

        // Names a formula already gives a meaning: never a function's or an argument's.
        private static readonly HashSet<string> ReservedNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "t", "s", "time", "position", "focus", "smoothstep", "info", "Math",
            "abs", "acos", "acosh", "asin", "asinh", "atan", "atan2", "atanh", "cbrt", "ceil", "cos", "cosh", "exp", "expm1",
            "floor", "fround", "hypot", "log", "log10", "log1p", "log2", "max", "min", "pow", "round", "sign", "sin", "sinh",
            "sqrt", "tan", "tanh", "trunc",
            "E", "LN10", "LN2", "LOG10E", "LOG2E", "PI", "SQRT1_2", "SQRT2",
        };

        private static void Upgrade(Dictionary<string, object> root)
        {
            if (root == null) return;
            lock (upgraded)
            {
                if (upgraded.TryGetValue(root, out _)) return;
                bool tour = root.ContainsKey("scenes");
                StripInfo(root);
                if (tour) UpgradeTour(root); else UpgradeWorld(root);
                upgraded.Add(root, root);
            }
        }

        private static void StripInfo(object v)
        {
            if (v is Dictionary<string, object> d)
            {
                d.Remove("info");
                foreach (var kv in d) StripInfo(kv.Value);
            }
            else if (v is List<object> l)
                foreach (object x in l) StripInfo(x);
        }

        private static void UpgradeWorld(Dictionary<string, object> root)
        {
            if (!(root.TryGetValue("header", out object hv) && hv is Dictionary<string, object> header)) return;
            foreach (string k in new[] { "units", "scale" })
                if (header.ContainsKey(k))
                    throw new FormatException("header: \"" + k + "\" goes in library.defaults, in the entry with neither \"type\" nor \"tags\"");
            var lib = root.TryGetValue("library", out object lv) ? lv as Dictionary<string, object> : null;
            Dictionary<string, object> fileWide = null;
            if (lib != null && lib.TryGetValue("defaults", out object dv) && dv is List<object> defs)
                for (int i = 0; i < defs.Count; i++)
                {
                    if (!(defs[i] is Dictionary<string, object> e) || e.ContainsKey("type") || e.ContainsKey("tags")) continue;
                    if (fileWide != null) throw new FormatException("library.defaults " + i + ": two entries with neither \"type\" nor \"tags\"");
                    foreach (string k in e.Keys)
                        if (k != "units" && k != "scale")
                            throw new FormatException("library.defaults " + i + ": the entry with neither \"type\" nor \"tags\" gives only \"units\" and \"scale\" (not \"" + k + "\")");
                    fileWide = e;
                    defs.RemoveAt(i--);
                }
            var units = new Dictionary<string, object>();
            if (fileWide != null && fileWide.TryGetValue("units", out object uv))
            {
                if (!(uv is Dictionary<string, object> ud)) throw new FormatException("library.defaults: \"units\" must be an object, e.g. {\"length\": \"km\"}");
                foreach (var kv in ud) units[kv.Key] = kv.Value;
            }
            for (int i = 0; i < DefaultUnits.Length; i += 2)
                if (!units.ContainsKey(DefaultUnits[i])) units[DefaultUnits[i]] = DefaultUnits[i + 1];
            // (after the title, where the reader's header has them)
            var given = new List<KeyValuePair<string, object>>(header);
            header.Clear();
            bool placed = false;
            void Place()
            {
                header["units"] = units;
                if (fileWide != null && fileWide.TryGetValue("scale", out object sv)) header["scale"] = sv;
                placed = true;
            }
            foreach (var kv in given)
            {
                header[kv.Key] = kv.Value;
                if (kv.Key == "title") Place();
            }
            if (!placed) Place();

            // every "functions" of the file, and where it is
            var maps = new List<(Dictionary<string, object> owner, string where)>();
            void Owner(Dictionary<string, object> d, string where)
            {
                if (d.ContainsKey("params"))
                    throw new FormatException(where + ": \"params\" are written in \"functions\" (a function without arguments is a named value)");
                if (d.ContainsKey("functions")) maps.Add((d, where));
            }
            void Objects(object list, string where)
            {
                if (!(list is List<object> l)) return;
                for (int i = 0; i < l.Count; i++)
                    if (l[i] is Dictionary<string, object> o) Owner(o, where + ", object " + i);
            }
            if (lib != null)
            {
                Owner(lib, "library");
                if (lib.TryGetValue("defaults", out object dv2) && dv2 is List<object> defs2)
                    for (int i = 0; i < defs2.Count; i++)
                        if (defs2[i] is Dictionary<string, object> e)
                        {
                            Owner(e, "library.defaults " + i);
                            if (e.TryGetValue("objects", out object eo)) Objects(eo, "library.defaults " + i);
                        }
                if (lib.TryGetValue("collections", out object cv) && cv is Dictionary<string, object> cols)
                    foreach (var kv in cols)
                    {
                        string where = "library.collections \"" + kv.Key + "\"";
                        if (kv.Value is Dictionary<string, object> one) Owner(one, where);
                        else Objects(kv.Value, where);
                    }
            }
            if (root.TryGetValue("objects", out object ov)) Objects(ov, "objects");
            if (root.TryGetValue("events", out object ev) && ev is List<object> events)
                for (int i = 0; i < events.Count; i++)
                    if (events[i] is Dictionary<string, object> e)
                    {
                        Owner(e, "event " + i);
                        if (e.TryGetValue("objects", out object eo)) Objects(eo, "event " + i);
                    }
            SplitFunctions(maps);
            NameTags(root, lib);
        }

        // A collection object's name tag, kept apart from its fields (one tag
        // for the group, on its first member: Resolver.Walk).
        internal const string GroupTag = "\u0001group_tag";

        // Name tags as the reader has them: an object's "name_tag" {"text",
        // "position"} its "name" and "name_position"; a defaults entry's (a
        // position only) its entries' "name_position"; a collection object's
        // its GroupTag; an object of type "name_tag" ("text") a named label.
        // Objects have no "name" or "name_position" of their own (events keep
        // their names).
        private static void NameTags(Dictionary<string, object> root, Dictionary<string, object> lib)
        {
            void One(Dictionary<string, object> o, string where, bool entry)
            {
                foreach (string k in new[] { "name", "name_position" })
                    if (o.ContainsKey(k))
                        throw new FormatException(where + ": objects have no \"" + k + "\": \"name_tag\": {\"text\": ..., \"position\": ...} shows text beside " +
                                                  "an object, and \"tags\" are how defaults and tours find it");
                bool label = o.TryGetValue("type", out object tv) && tv is string ts && string.Equals(ts.Trim(), "name_tag", StringComparison.OrdinalIgnoreCase);
                if (label && !entry)
                {
                    if (o.ContainsKey("name_tag")) throw new FormatException(where + ": a \"name_tag\" object is a label itself (its \"text\"), without a \"name_tag\"");
                    if (o.ContainsKey("collection")) throw new FormatException(where + ": a \"name_tag\" object can't be a collection's");
                    if (!(o.TryGetValue("text", out object lt) && lt is string lts && lts.Trim().Length > 0))
                        throw new FormatException(where + ": a \"name_tag\" object needs \"text\"");
                    o.Remove("text");
                    o["name"] = lts.Trim();
                    return;
                }
                if (!o.TryGetValue("name_tag", out object nv)) return;
                if (!(nv is Dictionary<string, object> nt))
                    throw new FormatException(where + ": \"name_tag\" must be {\"text\": ..., \"position\": [x, y, z]}");
                foreach (string k in nt.Keys)
                    if (k != "text" && k != "position")
                        throw new FormatException(where + ": \"name_tag\" has \"text\" and \"position\" (not \"" + k + "\")");
                o.Remove("name_tag");
                nt.TryGetValue("text", out object text);
                nt.TryGetValue("position", out object pos);
                if (entry)
                {
                    if (text != null) throw new FormatException(where + ": a defaults entry's \"name_tag\" gives only a \"position\" (each object gives its own \"text\")");
                    if (pos != null) o["name_position"] = pos;
                    return;
                }
                if (!(text is string s) || s.Trim().Length == 0) throw new FormatException(where + ": \"name_tag\" needs \"text\"");
                if (o.ContainsKey("collection")) { o[GroupTag] = nt; nt["text"] = s.Trim(); return; }
                o["name"] = s.Trim();
                if (pos != null) o["name_position"] = pos;
            }
            void Objects(object list, string where)
            {
                if (list is Dictionary<string, object> d1) { One(d1, where, false); return; }
                if (!(list is List<object> l)) return;
                for (int i = 0; i < l.Count; i++)
                    if (l[i] is Dictionary<string, object> o) One(o, where + ", object " + i, false);
            }
            if (lib != null)
            {
                if (lib.TryGetValue("defaults", out object dv) && dv is List<object> defs)
                    for (int i = 0; i < defs.Count; i++)
                        if (defs[i] is Dictionary<string, object> e)
                        {
                            bool events = e.TryGetValue("type", out object et) && et as string == "events";
                            if (!events) One(e, "library.defaults " + i, true);
                            if (e.TryGetValue("objects", out object eo)) Objects(eo, "library.defaults " + i);
                        }
                if (lib.TryGetValue("collections", out object cv) && cv is Dictionary<string, object> cols)
                    foreach (var kv in cols) Objects(kv.Value, "library.collections \"" + kv.Key + "\"");
            }
            if (root.TryGetValue("objects", out object ov)) Objects(ov, "objects");
            if (root.TryGetValue("events", out object ev) && ev is List<object> evl)
                for (int i = 0; i < evl.Count; i++)
                    if (evl[i] is Dictionary<string, object> e && e.TryGetValue("objects", out object eo)) Objects(eo, "event " + i);
        }

        // Each "functions" split into the reader's params (named values that
        // don't change) and functions (with arguments, or changing: a named
        // value of t or s, or of one that is, anywhere in the file).
        private static void SplitFunctions(List<(Dictionary<string, object> owner, string where)> maps)
        {
            if (maps.Count == 0) return;
            var named = new Dictionary<string, List<string>>(StringComparer.Ordinal);   // (a named value's formulas, everywhere)
            var changing = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (owner, where) in maps)
            {
                if (!(owner["functions"] is Dictionary<string, object> defs))
                    throw new FormatException(where + ": \"functions\" must be an object of names and formulas");
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var kv in defs)
                {
                    string sig = kv.Key.Trim();
                    int open = sig.IndexOf('(');
                    string name = (open >= 0 ? sig.Substring(0, open) : sig).Trim();
                    if (!seen.Add(name))
                        throw new FormatException(where + ": two functions named \"" + name + "\"");
                    if (ReservedNames.Contains(name))
                        throw new FormatException(where + ": \"" + name + "\" is a reserved name and can't name a function");
                    if (open >= 0)
                    {
                        if (!sig.EndsWith(")")) throw new FormatException(where + ": \"" + kv.Key + "\" must be name(args)");
                        foreach (string a in sig.Substring(open + 1, sig.Length - open - 2).Split(','))
                        {
                            string an = a.Split('=')[0].Trim();
                            if (an.Length > 0 && ReservedNames.Contains(an))
                                throw new FormatException(where + ": \"" + kv.Key + "\": \"" + an + "\" is a reserved name and can't name an argument");
                        }
                        continue;
                    }
                    if (kv.Value is string text)
                    {
                        if (!named.TryGetValue(name, out var list)) named[name] = list = new List<string>();
                        list.Add(text);
                        if (Uses(text, "t") || Uses(text, "s") || text.IndexOf("time[", StringComparison.Ordinal) >= 0) changing.Add(name);
                    }
                    else if (!(kv.Value is double))
                        throw new FormatException(where + ": \"" + name + "\" must be a number or a formula");
                }
            }
            for (bool more = true; more;)
            {
                more = false;
                foreach (var kv in named)
                {
                    if (changing.Contains(kv.Key)) continue;
                    foreach (string text in kv.Value)
                    {
                        foreach (string c in changing)
                            if (Uses(text, c)) { changing.Add(kv.Key); more = true; break; }
                        if (changing.Contains(kv.Key)) break;
                    }
                    if (more) break;
                }
            }
            foreach (var (owner, where) in maps)
            {
                var defs = (Dictionary<string, object>)owner["functions"];
                Dictionary<string, object> fns = null, ps = null;
                foreach (var kv in defs)
                {
                    string sig = kv.Key.Trim();
                    if (sig.IndexOf('(') >= 0) (fns ??= new Dictionary<string, object>())[kv.Key] = kv.Value;
                    else if (changing.Contains(sig)) (fns ??= new Dictionary<string, object>())[sig + "()"] = kv.Value is double d ? d.ToString("R", CultureInfo.InvariantCulture) : kv.Value;
                    else (ps ??= new Dictionary<string, object>())[sig] = kv.Value;
                }
                if (fns != null) owner["functions"] = fns; else owner.Remove("functions");
                if (ps != null) owner["params"] = ps;
            }
        }

        // A tour's units ("length", "time": the defaults entry without tags)
        // made the header's length unit and its time unit (TourTimeUnit);
        // its "functions" split as a world's.
        private static void UpgradeTour(Dictionary<string, object> root)
        {
            if (!(root.TryGetValue("header", out object hv) && hv is Dictionary<string, object> header)) return;
            if (header.ContainsKey("units"))
                throw new FormatException("header: \"units\" goes in library.defaults, in the entry without \"tags\"");
            var lib = root.TryGetValue("library", out object lv) ? lv as Dictionary<string, object> : null;
            if (lib == null) return;
            if (lib.TryGetValue("defaults", out object dv) && dv is List<object> defs)
            {
                bool had = false;
                for (int i = 0; i < defs.Count; i++)
                {
                    if (!(defs[i] is Dictionary<string, object> e) || e.ContainsKey("tags") || !e.TryGetValue("units", out object uv)) continue;
                    if (had) throw new FormatException("library.defaults " + i + ": the tour's units are given twice");
                    had = true;
                    if (!(uv is Dictionary<string, object> ud)) throw new FormatException("library.defaults " + i + ": \"units\" must be an object, e.g. {\"length\": \"m\"}");
                    foreach (var kv in ud)
                    {
                        if (!(kv.Value is string s)) throw new FormatException("library.defaults " + i + ": units." + kv.Key + " must be a name, e.g. \"m\"");
                        if (kv.Key == "length") header["units"] = new Dictionary<string, object> { { "length", s } };
                        else if (kv.Key == "time") tourTimeUnits.AddOrUpdate(root, s);
                        else throw new FormatException("library.defaults " + i + ": a tour's \"units\" has only \"length\" and \"time\"");
                    }
                    e.Remove("units");
                    if (e.Count == 0) defs.RemoveAt(i--);
                }
            }
            if (lib.ContainsKey("params"))
                throw new FormatException("library: \"params\" are written in \"functions\" (a function without arguments is a named value)");
            if (lib.ContainsKey("functions")) SplitFunctions(new List<(Dictionary<string, object>, string)> { (lib, "library") });
        }

        // A tour's time unit, for its transitions (s when it gives none).
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Dictionary<string, object>, string> tourTimeUnits =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Dictionary<string, object>, string>();

        // The file's turn about z made the reader's: its sign changed (a
        // formula's by "-( )", taken off again where it is already there).
        private static object NegZ(object rot)
        {
            if (rot is List<object> l && l.Count == 3)
                return new List<object> { l[0], l[1], Neg(l[2]) };
            if (Keyframes.Is(rot) && rot is Dictionary<string, object> kd && kd.TryGetValue("keys", out object kv) && kv is List<object> rows)
            {
                var o = new Dictionary<string, object>(kd);
                o["keys"] = rows.ConvertAll(r => r is List<object> row && row.Count == 4
                    ? (object)new List<object> { row[0], row[1], row[2], Neg(row[3]) } : r);
                return o;
            }
            return rot;
        }

        private static object Neg(object v)
        {
            if (v is double d) return d == 0.0 ? 0.0 : -d;
            if (v is string s)
            {
                string t = s.Trim();
                if (t.StartsWith("-(") && t.EndsWith(")"))
                {
                    int depth = 0, close = -1;
                    for (int i = 1; i < t.Length; i++)
                    {
                        if (t[i] == '(') depth++;
                        else if (t[i] == ')' && --depth == 0) { close = i; break; }
                    }
                    if (close == t.Length - 1) return t.Substring(2, t.Length - 3);
                }
                return "-(" + s + ")";
            }
            if (Keyframes.Is(v) && v is Dictionary<string, object> kd && kd.TryGetValue("keys", out object kv) && kv is List<object> rows)
            {
                var o = new Dictionary<string, object>(kd);
                o["keys"] = rows.ConvertAll(r => r is List<object> row && row.Count == 2
                    ? (object)new List<object> { row[0], Neg(row[1]) } : r);
                return o;
            }
            return v;
        }

        // ------------------------------------------------------- known fields

        // Every field a scene file may give, per place. "info" is the one
        // home for notes VIRTUE never reads (header, events, objects).
        private static readonly HashSet<string> RootFields = new HashSet<string> { "header", "library", "objects", "events" };
        private static readonly HashSet<string> HeaderFields = new HashSet<string>
            { "version", "title", "units", "scale", "include", "hidden", "finish_text", "info" };
        private static readonly HashSet<string> IncludeFields = new HashSet<string> { "file", "as", "position", "rotation", "scale" };
        private static readonly HashSet<string> LibraryFields = new HashSet<string> { "params", "functions", "collections", "defaults" };
        private static readonly HashSet<string> EventFields = new HashSet<string>
        {
            "name", "tags", "objects", "units", "scale", "params", "functions", "text", "speed",
            "time_before", "time_after", "show_time", "color_bar", "event", "info"
        };
        private static readonly HashSet<string> ObjectFields = new HashSet<string>
        {
            "type", "name", "tags", "collection", "position", "rotation", "params", "functions", "time", "size", "color", "glow",
            "draw_order", "vertices", "profile", "arc", "sides", "segment", "thickness", "info", "file", "accept_light",
            "name_position", GroupTag   // (the file's "name_tag", as NameTags reads it)
        };

        // Whether a scene file gives only fields VIRTUE knows (a load error
        // names the first that isn't, and where).
        private static void CheckFields(Dictionary<string, object> root)
        {
            Check(root, RootFields, "the file");
            if (root.TryGetValue("header", out object hv) && hv is Dictionary<string, object> header)
            {
                Check(header, HeaderFields, "header");
                if (header.TryGetValue("include", out object iv) && iv is List<object> incs)
                    for (int i = 0; i < incs.Count; i++)
                        if (incs[i] is Dictionary<string, object> inc) Check(inc, IncludeFields, "header.include " + i);
            }
            if (root.TryGetValue("library", out object lv) && lv is Dictionary<string, object> lib)
            {
                Check(lib, LibraryFields, "library");
                if (lib.TryGetValue("collections", out object cv) && cv is Dictionary<string, object> cols)
                    foreach (var kv in cols)
                    {
                        if (kv.Value is Dictionary<string, object> one) Check(one, ObjectFields, "library.collections \"" + kv.Key + "\"");
                        else if (kv.Value is List<object> members)
                            for (int k = 0; k < members.Count; k++)
                                if (members[k] is Dictionary<string, object> m) Check(m, ObjectFields, "library.collections \"" + kv.Key + "\", member " + k);
                    }
                if (lib.TryGetValue("defaults", out object dv) && dv is List<object> defs)
                    for (int k = 0; k < defs.Count; k++)
                        if (defs[k] is Dictionary<string, object> e && !(e.TryGetValue("type", out object t) && t as string == "events"))
                            Check(e, ObjectFields, "library.defaults " + k);
                        else if (defs[k] is Dictionary<string, object> ee && ee.TryGetValue("objects", out object eov) && eov is List<object> eol)
                            Objects(eol, "library.defaults (events)", true);
            }
            if (root.TryGetValue("objects", out object ov) && ov is List<object> objs) Objects(objs, "objects");
            if (root.TryGetValue("events", out object ev) && ev is List<object> evs)
                for (int i = 0; i < evs.Count; i++)
                    if (evs[i] is Dictionary<string, object> e)
                    {
                        Check(e, EventFields, "event " + i);
                        if (e.TryGetValue("objects", out object eo) && eo is List<object> el) Objects(el, "event " + i, true);
                    }
        }

        private static void Objects(List<object> objs, string where, bool inEvent = false)
        {
            for (int i = 0; i < objs.Count; i++)
                if (objs[i] is Dictionary<string, object> o)
                    Check(o, ObjectFields, where + ", object " + i);
        }

        private static void Check(Dictionary<string, object> d, HashSet<string> known, string where)
        {
            foreach (string k in d.Keys)
                if (!known.Contains(k))
                {
                    if (k == "group") throw new FormatException(where + ": \"group\" is now \"tags\"");
                    if (k == "loop") throw new FormatException(where + ": \"loop\" isn't a file setting: the event menu's Loop button sets looping");
                    throw new FormatException(where + ": unknown field \"" + k + "\"" +
                                              (k == "source" || k == "notes" ? " (notes go in \"info\", which VIRTUE never reads)" : ""));
                }
        }

        private static Dictionary<string, object> ToOldModel(Dictionary<string, object> root, string path, IncludeReader read, List<string> chainOfFiles,
                                                             double topScale)
        {
            Upgrade(root);
            var header = root.TryGetValue("header", out object h) ? h as Dictionary<string, object> : null;
            if (header == null) throw new FormatException("the file has no \"header\"");
            CheckFields(root);
            FixFileNumbers(root, header);
            if (chainOfFiles.Count == 0) topScale = HeaderScale(header);
            Dictionary<string, object> old = ToOldModelOwn(root, header, path, out bool moving);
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
                    throw new FormatException(where + ": \"" + file + "\" isn't a world file");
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
                turnE[2] = turnE[2] == 0.0 ? 0.0 : -turnE[2];   // (the file's turn about z, counterclockwise: see NegZ)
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
            // (its tag's place is from the part, so turned and scaled, not moved)
            if (c.TryGetValue("name_position", out object np)) c["name_position"] = Moved(np, new double[3], turn, s, where);
            if (type == "line")
            {
                // (a bent curve's piece: its neighbours' points too, for its joins)
                foreach (string k in new[] { "start", "end", "prev", "next" })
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
                case "revolved":
                    // (z, r pairs: both lengths; the arc is an angle)
                    if (c.TryGetValue("profile_zr", out object zr)) c["profile_zr"] = Scaled(zr, s);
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

        // A 4.0.0 tour: its "scenes" and a header that includes the world it
        // shows (the old layout's "scenes" came with model_file/event_file);
        // "stops", the old name, is read only to say so.
        public static bool IsTour(Dictionary<string, object> root) =>
            root.ContainsKey("stops") ||
            root.ContainsKey("scenes") && root.TryGetValue("header", out object h) && h is Dictionary<string, object> hd && hd.ContainsKey("include");

        private static readonly HashSet<string> TourHeaderFields = new HashSet<string>
            { "version", "title", "units", "include", "hidden", "camera_editor", "info" };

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
            return ToOldTour(root, files, names, modelAlias, eventsText != null ? ScanEventLabels(eventsText) : null);
        }

        // names: the events file's event names (null where unnamed); alias:
        // the name the model goes by in the tour's references; eventLabels:
        // what each event's objects go by (ScanEventLabels), which pick the
        // event a stop plays.
        public static Dictionary<string, object> ToOldTour(Dictionary<string, object> root, Dictionary<string, object> files,
                                                           List<string> names, string modelAlias, List<HashSet<string>> eventLabels)
        {
            Upgrade(root);
            var header = root.TryGetValue("header", out object h) ? h as Dictionary<string, object> : null;
            if (header == null) throw new FormatException("the tour has no \"header\"");
            names ??= new List<string>();
            // The tour's own name for the file it includes: references may
            // start with it ("N/*", "N/sky/Stars"), as well as with the
            // model's alias in that file ("sky/Stars").
            string tourAlias = header.TryGetValue("include", out object incv) && incv is List<object> inc && inc.Count > 0 &&
                               inc[0] is Dictionary<string, object> first && first.TryGetValue("as", out object asv) ? asv as string : null;
            // (the moving objects' references take it off even when the
            // file is its own model, named by the same alias: "S/shaped" is
            // the top file's event "shaped", as the bare "shaped" is)
            string eventAlias = tourAlias;
            if (tourAlias == modelAlias) tourAlias = null;
            // The old header as it was (its version keeps its numbering rules),
            // with the new one's own fields on top.
            var oh = files != null ? new Dictionary<string, object>(files) : new Dictionary<string, object> { { "version", "4.0.0" } };
            oh.Remove("defaults");
            foreach (var kv in header)
            {
                if (!TourHeaderFields.Contains(kv.Key))
                    throw new FormatException("header: unknown field \"" + kv.Key + "\"" + NameTagHint(kv.Key));
                if (kv.Key != "version" && kv.Key != "include") oh[kv.Key] = kv.Value;
            }
            List<StopDefault> defs = TourDefaults(root);
            // (each distinct set of defaults a stop gets, in the old layout)
            var oldDefaults = new Dictionary<string, Dictionary<string, object>>();
            var scenes = new List<object>();
            if (root.ContainsKey("stops"))
                throw new FormatException("\"stops\": the old name of a tour's list; it is \"scenes\" now");
            if (root.TryGetValue("scenes", out object sv) && sv is List<object> stops)
            {
                // (a stop's camera position and focus: fixed at load, formulas of the
                // library's params and functions worked out, never of t)
                Library tl = null; Context tcx = null; Dictionary<string, object> tps = null;
                // (the tour's time unit, for its transitions: s when it gives none)
                double secondsPerUnit = 1.0;
                if (tourTimeUnits.TryGetValue(root, out string tourTime))
                {
                    if (!VirtueCore.Events.EventHeaderMath.TryTimeUnitToNs(tourTime, out double nsPer) || !(nsPer > 0))
                        throw new FormatException("library.defaults: unknown time unit \"" + tourTime + "\"");
                    secondsPerUnit = nsPer * 1e-9;
                }
                void UseLibrary()
                {
                    if (tl != null) return;
                    tl = new Library(root);
                    tcx = new Context { lib = tl, fn = tl.functions, rad = 1.0, c = 0.0 };
                    tps = tcx.Params(tl.parameters, "library.params");
                }
                int stopCount = 0;
                for (int i = 0; i < stops.Count; i++)
                {
                    if (!(stops[i] is Dictionary<string, object> s)) continue;
                    if (s.ContainsKey("transition"))
                        throw new FormatException("scene " + i + ": \"transition\" isn't a scene field: a transition is a scene of its own, " +
                                                  "whose camera has a \"time\" or formulas of t or keys");
                    if (s.TryGetValue("wait", out object wv) && !(wv is bool))
                        throw new FormatException("scene " + i + ": \"wait\" must be true or false");
                    if (s.TryGetValue("loop", out object lpv) && !(lpv is bool))
                        throw new FormatException("scene " + i + ": \"loop\" must be true or false");
                    if (s.TryGetValue("autoplay_seconds", out object apv) && !(apv is double))
                    {
                        if (!(apv is string)) throw new FormatException("scene " + i + ": \"autoplay_seconds\" must be a number or a formula without t");
                        UseLibrary();
                        s["autoplay_seconds"] = Fixed(apv, tcx, tps, "autoplay_seconds", "scene " + i);
                    }
                    // (a camera of t or keys: a transition, its path read at
                    // load and worked out as it plays; else a stop's camera,
                    // fixed at load)
                    Dictionary<string, object> path = null;
                    if (s.TryGetValue("camera", out object cam) && cam is Dictionary<string, object> cd)
                    {
                        bool formulas = cd.ContainsKey("time");
                        foreach (string k in new[] { "position", "focus" })
                            if (cd.TryGetValue(k, out object v) && (v is string || v is Dictionary<string, object> || AnyString(v))) formulas = true;
                        if (formulas) UseLibrary();
                        if (formulas && IsTransitionCamera(cd, tcx))
                            path = TransitionPath(cd, tcx, tps, "scene " + i, secondsPerUnit);
                        else
                            foreach (string k in new[] { "position", "focus" })
                                if (cd.TryGetValue(k, out object v) && v is List<object> vl && AnyString(vl))
                                {
                                    UseLibrary();
                                    cd[k] = vl.ConvertAll(x => x is string ? (object)Fixed(x, tcx, tps, "camera " + k, "scene " + i) : x);
                                }
                    }
                    if (path == null) stopCount++;
                    Dictionary<string, object> d = StopDefaults(defs, s, "scene " + i, out string key);
                    if (d != null && d.TryGetValue("autoplay_seconds", out object dap) && dap is string)
                    {
                        UseLibrary();
                        d["autoplay_seconds"] = Fixed(dap, tcx, tps, "autoplay_seconds", "library.defaults");
                    }
                    var defObjects = d != null && d.TryGetValue("objects", out object dov) ? dov as Dictionary<string, object> : null;
                    Dictionary<string, object> o = OldScene(s, names, modelAlias, tourAlias, "scene " + i, defObjects ?? NoDefaults, eventLabels, eventAlias);
                    if (d != null)
                    {
                        if (!oldDefaults.TryGetValue(key, out Dictionary<string, object> od))
                            oldDefaults[key] = od = OldScene(d, names, modelAlias, tourAlias, "library.defaults", null, null, eventAlias);
                        FillStop(o, od);
                    }
                    if (path != null)
                    {
                        // (the path read on its own: TourPath; the old camera
                        // keeps only what a stop's has)
                        o[TransitionPathKey] = path;
                        if (o.TryGetValue("camera", out object oc) && oc is Dictionary<string, object> ocd)
                        {
                            var kept = new Dictionary<string, object>(ocd);
                            kept.Remove("position"); kept.Remove("focus"); kept.Remove("time");
                            o["camera"] = kept;
                        }
                    }
                    scenes.Add(o);
                }
                if (stops.Count > 0 && stopCount == 0)
                    throw new FormatException("\"scenes\": a tour needs at least one stop (a scene whose camera is fixed); every scene here is a transition");
            }
            return new Dictionary<string, object> { { "header", oh }, { "scenes", scenes } };
        }

        // A tour scene's event.color_bar, checked: {"show": true | false} and
        // nothing else -- a tour only turns the bar on or off; its scale,
        // range and labels are the world file's (Sean 2026-12-27).
        private static Dictionary<string, object> TourColorBar(object v, string where)
        {
            if (!(v is Dictionary<string, object> d) || !(d.TryGetValue("show", out object sv) && sv is bool))
                throw new FormatException(where + " must be {\"show\": true} or {\"show\": false}");
            foreach (string k in d.Keys)
                if (k == "range" || k == "scale")
                    throw new FormatException(where + ": \"" + k + "\" can't be set in a tour; the color bar's scale and range come from the world file");
                else if (k != "show")
                    throw new FormatException(where + ": unknown setting \"" + k + "\"");
            return new Dictionary<string, object> { { "show", sv } };
        }

        // ---- tour transitions (S9): a scene whose camera moves on its own clock

        // Where a transition's camera path goes in the old layout (TourPath reads it).
        public const string TransitionPathKey = "transition_path";

        // A camera with a "time", keys, or formulas of t (or of the cameras
        // either side: position[a][b], focus[a][b]) makes a transition.
        private static bool IsTransitionCamera(Dictionary<string, object> cd, Context cx)
        {
            if (cd.ContainsKey("time")) return true;
            foreach (string k in new[] { "position", "focus" })
            {
                if (!cd.TryGetValue(k, out object v)) continue;
                if (Keyframes.Is(v)) return true;
                if (v is string one) v = new List<object> { one };
                if (!(v is List<object> l)) continue;
                foreach (object x in l)
                {
                    if (!(x is string s)) continue;
                    string r = cx.fn.Inline(s);
                    if (Uses(r, "t") || r.Contains("[")) return true;
                }
            }
            return false;
        }

        // A transition's camera as TourPath reads it: "position" and "focus"
        // each three values (numbers, or formulas with the library's
        // functions written out) or keys; "start" and "end": its time
        // (camera "time" [start, end], else 0 to the last key's time), in
        // the tour's time unit; "seconds_per_unit": that unit; "params": the
        // library's params, worked out. A formula may use t (the tour's time),
        // position[0][i] / focus[0][i] (the camera it starts from),
        // position[1][i] / focus[1][i] (the next stop's camera), time[0] and
        // time[1].
        private static Dictionary<string, object> TransitionPath(Dictionary<string, object> cd, Context cx, Dictionary<string, object> ps, string where,
                                                                 double secondsPerUnit)
        {
            foreach (string k in cd.Keys)
                if (k != "position" && k != "focus" && k != "time" && k != "projection")
                    throw new FormatException(where + ": unknown camera setting \"" + k + "\"");
            var path = new Dictionary<string, object>();
            double start = 0.0, end = double.NaN;
            if (cd.TryGetValue("time", out object tv))
            {
                if (tv is List<object> tl0 && AnyString(tl0))
                    tv = tl0.ConvertAll(x => x is string ? (object)Fixed(x, cx, ps, "camera time", where) : x);
                if (!(Numbers(tv, 2) is double[] tt) || !(tt[1] > tt[0]))
                    throw new FormatException(where + ": camera \"time\" must be [start, end] with end after start");
                start = tt[0];
                end = tt[1];
            }
            foreach (string k in new[] { "position", "focus" })
            {
                if (!cd.TryGetValue(k, out object v)) continue;
                string field = where + ", camera " + k;
                if (Keyframes.Is(v))
                {
                    var kd = (Dictionary<string, object>)v;
                    var fixedKeys = AnyString(kd["keys"]) ? FixedKeys(kd, cx, ps, field) : kd;
                    // (the last key's time ends the path, unless "time" does)
                    if (fixedKeys.TryGetValue("keys", out object kl) && kl is List<object> rows && rows.Count > 0 &&
                        rows[rows.Count - 1] is List<object> lastRow && lastRow.Count > 0 && lastRow[0] is double lt)
                    {
                        if (double.IsNaN(end) || !cd.ContainsKey("time")) end = double.IsNaN(end) ? lt : Math.Max(end, lt);
                    }
                    else throw new FormatException(field + ": \"keys\" must be a list of [t, x, y, z]");
                    path[k] = fixedKeys;
                    continue;
                }
                if (v is string one) v = cx.Array(one, 3, k, where);
                if (!(v is List<object> l) || l.Count != 3)
                    throw new FormatException(field + " must be [x, y, z] (numbers or formulas) or keys");
                path[k] = l.ConvertAll(x => x is double ? x : x is string s ? (object)cx.fn.Inline(s)
                                                 : throw new FormatException(field + ": each value must be a number or a formula"));
            }
            if (double.IsNaN(end))
                throw new FormatException(where + ": a transition needs an end: camera \"time\" [start, end] or keys whose last time is the end");
            if (!(end > start)) throw new FormatException(where + ": a transition's end (camera \"time\" or last key) must be after its start");
            path["start"] = start;
            path["end"] = end;
            path["seconds_per_unit"] = secondsPerUnit;
            var k2 = new Dictionary<string, object>();
            if (ps != null) foreach (var kv in ps) if (kv.Value is double d) k2[kv.Key] = d;
            path["params"] = k2;
            return path;
        }

        // A tour's library.defaults entry: {"tags": ...} (none: every scene),
        // then scene fields.
        private sealed class StopDefault
        {
            public int index;
            public List<string> tags;   // null: none
            public Dictionary<string, object> fields;
        }

        private static List<StopDefault> TourDefaults(Dictionary<string, object> root)
        {
            var list = new List<StopDefault>();
            if (!(root.TryGetValue("library", out object lv) && lv is Dictionary<string, object> lib &&
                  lib.TryGetValue("defaults", out object dv) && dv != null)) return list;
            if (dv is Dictionary<string, object>)
                throw new FormatException("library.defaults: the old form (one set of stop fields); it is a list of entries now, " +
                                          "e.g. [{\"type\": \"stop\", \"objects\": {\"outline\": []}}]");
            if (!(dv is List<object> entries)) throw new FormatException("library.defaults must be a list of entries");
            for (int k = 0; k < entries.Count; k++)
            {
                string where = "library.defaults " + k;
                if (!(entries[k] is Dictionary<string, object> e)) throw new FormatException(where + ": an entry must be an object");
                var sd = new StopDefault { index = k, fields = new Dictionary<string, object>() };
                foreach (var kv in e)
                    switch (kv.Key)
                    {
                        case "type":
                            throw new FormatException(where + ": entries have no \"type\" (the old form); they match scenes by " +
                                                      "\"tags\", and one without tags matches every scene");
                        case "tags":
                            sd.tags = StopTags(kv.Value, where);
                            break;
                        case "color_bar":
                            throw new FormatException(where + ": \"color_bar\" isn't a scene field: a tour only shows or hides the bar, " +
                                                      "with \"event\": {\"color_bar\": {\"show\": true}}");
                        case "objects":
                        case "camera":
                        case "text":
                        case "event":
                            if (!(kv.Value is Dictionary<string, object>)) throw new FormatException(where + ": \"" + kv.Key + "\" must be an object");
                            sd.fields[kv.Key] = kv.Value;
                            break;
                        case "wait":
                        case "loop":
                            if (!(kv.Value is bool)) throw new FormatException(where + ": \"" + kv.Key + "\" must be true or false");
                            sd.fields[kv.Key] = kv.Value;
                            break;
                        case "autoplay_seconds":
                            // (a formula: worked out with the tour's functions, ToOldTour)
                            if (!(kv.Value is double) && !(kv.Value is string))
                                throw new FormatException(where + ": \"autoplay_seconds\" must be a number or a formula without t");
                            sd.fields[kv.Key] = kv.Value;
                            break;
                        default:
                            throw new FormatException(where + ": unknown field \"" + kv.Key + "\"");
                    }
                list.Add(sd);
            }
            return list;
        }

        private static List<string> StopTags(object v, string where)
        {
            if (v is string one) return new List<string> { one };
            if (v is List<object> many && many.TrueForAll(x => x is string)) return many.ConvertAll(x => (string)x);
            throw new FormatException(where + ": \"tags\" must be a label or a list of labels");
        }

        // The defaults a stop gets (null: none), decided field by field (inside
        // objects, camera, text and event, key by key): tagged entries over
        // untagged ones; among entries as specific, the stop's earliest tag; two
        // such entries giving different values is an error unless the stop
        // gives the field. key: which entries gave what (one per distinct set).
        private static Dictionary<string, object> StopDefaults(List<StopDefault> defs, Dictionary<string, object> stop, string where, out string key)
        {
            key = null;
            if (defs.Count == 0) return null;
            List<string> own = stop.TryGetValue("tags", out object tv) ? StopTags(tv, where) : new List<string>();
            // (each matching entry's rank: specificity, then -tag place)
            var matched = new List<(StopDefault e, int level, int tag)>();
            foreach (StopDefault e in defs)
            {
                int tag = -1;
                if (e.tags != null)
                {
                    for (int k = 0; k < own.Count && tag < 0; k++)
                        if (e.tags.Exists(x => string.Equals(x, own[k], StringComparison.OrdinalIgnoreCase))) tag = k;
                    if (tag < 0) continue;
                }
                matched.Add((e, e.tags != null ? 2 : 1, tag < 0 ? 0 : tag));
            }
            if (matched.Count == 0) return null;
            var result = new Dictionary<string, object>();
            var from = new List<string>();
            foreach (string field in new[] { "objects", "camera", "text", "event" })
            {
                var subKeys = new List<string>();
                foreach (var m in matched)
                    if (m.e.fields.TryGetValue(field, out object fv))
                        foreach (string sk in ((Dictionary<string, object>)fv).Keys) if (!subKeys.Contains(sk)) subKeys.Add(sk);
                if (subKeys.Count == 0) continue;
                var ownField = stop.TryGetValue(field, out object of) ? of as Dictionary<string, object> : null;
                var merged = new Dictionary<string, object>();
                foreach (string sk in subKeys)
                {
                    (StopDefault e, int level, int tag)? best = null;
                    object value = null;
                    foreach (var m in matched)
                    {
                        if (!(m.e.fields.TryGetValue(field, out object fv) && ((Dictionary<string, object>)fv).TryGetValue(sk, out object v))) continue;
                        if (best == null || m.level > best.Value.level || m.level == best.Value.level && m.tag < best.Value.tag)
                        {
                            best = m;
                            value = v;
                        }
                        else if (m.level == best.Value.level && m.tag == best.Value.tag && !SameValue(v, value) &&
                                 !(ownField != null && ownField.ContainsKey(sk)))
                            throw new FormatException(where + ": library.defaults " + best.Value.e.index + " and " + m.e.index +
                                                      " give different " + field + "." + sk + " (the stop can give its own)");
                    }
                    merged[sk] = value;
                    from.Add(field + "." + sk + "=" + best.Value.e.index);
                }
                result[field] = merged;
            }
            // (single values, by the same ranking)
            foreach (string field in new[] { "wait", "loop", "autoplay_seconds" })
            {
                (StopDefault e, int level, int tag)? best = null;
                object value = null;
                foreach (var m in matched)
                {
                    if (!m.e.fields.TryGetValue(field, out object v)) continue;
                    if (best == null || m.level > best.Value.level || m.level == best.Value.level && m.tag < best.Value.tag)
                    {
                        best = m;
                        value = v;
                    }
                    else if (m.level == best.Value.level && m.tag == best.Value.tag && !SameValue(v, value) && !stop.ContainsKey(field))
                        throw new FormatException(where + ": library.defaults " + best.Value.e.index + " and " + m.e.index +
                                                  " give different " + field + " (the scene can give its own)");
                }
                if (best == null) continue;
                result[field] = value;
                from.Add(field + "=" + best.Value.e.index);
            }
            if (result.Count == 0) return null;
            key = string.Join(";", from);
            return result;
        }

        private static bool SameValue(object a, object b)
        {
            if (a is List<object> la && b is List<object> lb)
            {
                if (la.Count != lb.Count) return false;
                for (int i = 0; i < la.Count; i++) if (!SameValue(la[i], lb[i])) return false;
                return true;
            }
            if (a is Dictionary<string, object> da && b is Dictionary<string, object> db)
            {
                if (da.Count != db.Count) return false;
                foreach (var kv in da) if (!db.TryGetValue(kv.Key, out object v) || !SameValue(kv.Value, v)) return false;
                return true;
            }
            return Equals(a, b);
        }

        // A scene's defaults (old layout) into it: inside model, camera, text,
        // color_bar and event key by key, the scene's own value winning; a
        // field the scene lacks is added whole (Sean 2026-12-27). Not "event":
        // the scene plays an event only when its objects select one (OldScene).
        private static void FillStop(Dictionary<string, object> o, Dictionary<string, object> d)
        {
            foreach (var kv in d)
            {
                if (kv.Value is Dictionary<string, object> inner)
                {
                    if (o.TryGetValue(kv.Key, out object v))
                    {
                        if (v is Dictionary<string, object> mine)
                            foreach (var ikv in inner)
                                if (!mine.ContainsKey(ikv.Key)) mine[ikv.Key] = ikv.Value;
                    }
                    else if (kv.Key != "event")
                        o[kv.Key] = new Dictionary<string, object>(inner);
                }
                else if (!o.ContainsKey(kv.Key))
                    o[kv.Key] = kv.Value;
            }
        }

        // Keys of a stop's "event" (old layout) holding its objects.show /
        // objects.outline / objects.name_tags for the event side
        // (EventLabels), the tour's own name for its file taken off.
        public const string EventShow = "objects_show", EventOutline = "objects_outline", EventNameTags = "objects_name_tags";

        // Key of a stop's "model" (old layout) holding its objects.name_tags
        // for the static side (TourData.ModelSettings.tags_active).
        public const string ModelNameTags = "tags_active";

        private static readonly Dictionary<string, object> NoDefaults = new Dictionary<string, object>();

        // Outside tours name tags have one switch, the menu's Show Name Tags
        // button; in a tour a scene's objects.name_tags lists the objects
        // whose tags it shows (Sean 2026-12-27, 2026-12-29). No other field
        // turns them on or off.
        private static bool IsNameTagField(string k)
        {
            string n = k.Replace("_", "").Replace(" ", "").ToLowerInvariant();
            return n.Contains("nametag") || n == "names" || n == "shownames" || n == "labels";
        }

        private static string NameTagHint(string k) =>
            IsNameTagField(k) ? " (a tour scene lists the objects whose name tags it shows in \"objects\": {\"name_tags\": [...]})" : "";

        // defObjects: the tour's library.defaults.objects (NoDefaults: none);
        // null for library.defaults itself.
        private static Dictionary<string, object> OldScene(Dictionary<string, object> s, List<string> names, string alias, string tourAlias, string where,
                                                           Dictionary<string, object> defObjects, List<HashSet<string>> eventLabels = null,
                                                           string eventAlias = null)
        {
            var o = new Dictionary<string, object>();
            bool isDefaults = defObjects == null;
            // (a file with events: a label nothing static has may be an event's)
            bool hasEvent = names.Count > 0;
            Dictionary<string, object> settings = null;
            foreach (var kv in s)
                switch (kv.Key)
                {
                    case "objects":
                        if (!(kv.Value is Dictionary<string, object> objs))
                            throw new FormatException(where + ": \"objects\" must be {\"show\": [...], \"outline\": [...], \"name_tags\": [...]}");
                        foreach (string ok in objs.Keys)
                            if (ok != "show" && ok != "outline" && ok != "name_tags")
                                throw new FormatException(where + ": unknown field \"objects." + ok + "\" (\"objects\" holds show, outline and name_tags)");
                        var model = new Dictionary<string, object>();
                        bool ownModel = eventAlias != null && alias == eventAlias;
                        if (objs.TryGetValue("show", out object show)) model["components"] = OldRefs(show, alias, tourAlias, where, hasEvent, ownModel);
                        if (objs.TryGetValue("outline", out object outline)) model["lines_active"] = OldRefs(outline, alias, tourAlias, where, hasEvent, ownModel);
                        if (objs.TryGetValue("name_tags", out object tagged)) model[ModelNameTags] = OldRefs(tagged, alias, tourAlias, where, hasEvent, ownModel);
                        o["model"] = model;
                        break;
                    case "event":
                        if (!(kv.Value is Dictionary<string, object> ev)) throw new FormatException(where + ": \"event\" must be an object");
                        settings = new Dictionary<string, object>();
                        foreach (var e in ev)
                        {
                            if (e.Key == "name")
                                throw new FormatException(where + ": event.name isn't read: a stop plays the event whose objects its objects.show or " +
                                                          "objects.outline select (by the event's tags)");
                            if (e.Key == "loop")
                                throw new FormatException(where + ": event.loop isn't read: looping is the scene's own \"loop\": true (beside \"event\")");
                            if (e.Key == "show" || e.Key == "outline")
                                throw new FormatException(where + ": event." + e.Key + " isn't read: moving objects go in the stop's objects." + e.Key);
                            if (e.Key == EventShow || e.Key == EventOutline || e.Key == EventNameTags || e.Key == "index")
                                throw new FormatException(where + ": unknown event setting \"" + e.Key + "\"");
                            if (IsNameTagField(e.Key))
                                throw new FormatException(where + ": unknown event setting \"" + e.Key + "\"" + NameTagHint(e.Key));
                            if (e.Key == "color_bar")
                            {
                                // (the scene's color bar switch; TourScene.color_bar)
                                o["color_bar"] = TourColorBar(e.Value, where + ", event.color_bar");
                                continue;
                            }
                            settings[e.Key] = e.Value;
                        }
                        o["event"] = null;   // (its place kept; filled below)
                        break;
                    case "color_bar":
                        throw new FormatException(where + ": \"color_bar\" isn't a scene field: a tour only shows or hides the bar, " +
                                                  "with \"event\": {\"color_bar\": {\"show\": true}}");
                    case "file":
                        throw new FormatException(where + ": stops showing another include (\"file\") aren't read yet");
                    case "tags":
                        break;   // (what library.defaults entries match it by: StopDefaults)
                    case "camera":
                    case "text":
                    case "wait":
                    case "loop":
                    case "autoplay_seconds":
                        o[kv.Key] = kv.Value;
                        break;
                    default:
                        throw new FormatException(where + ": unknown field \"" + kv.Key + "\"" + NameTagHint(kv.Key));
                }
            if (isDefaults)
            {
                if (settings != null) o["event"] = settings;
                return o;
            }
            // The scene's objects lists, for its moving objects (one its
            // "objects" leaves out from the defaults, as FillStop fills the
            // static side's), pick the event it plays: the one whose own
            // objects they select.
            var so = s.TryGetValue("objects", out object sov) ? sov as Dictionary<string, object> : null;
            List<object> showRefs = null, outlineRefs = null, tagRefs = null;
            foreach (string key in new[] { "show", "outline", "name_tags" })
            {
                object refs = so != null && so.TryGetValue(key, out object r0) ? r0
                            : defObjects != null && defObjects.TryGetValue(key, out object r1) ? r1 : null;
                List<object> er = EventRefs(refs, eventAlias ?? tourAlias);
                if (key == "show") showRefs = er; else if (key == "outline") outlineRefs = er; else tagRefs = er;
            }
            var picked = new List<int>();
            if (eventLabels != null)
            {
                for (int k = 0; k < eventLabels.Count; k++)
                    if (Selects(eventLabels[k], showRefs) || Selects(eventLabels[k], outlineRefs) || Selects(eventLabels[k], tagRefs)) picked.Add(k);
                // ("*" shows every object, but never chooses among events: the
                // other references do, and with none it plays the only event)
                if (picked.Count == 0 && eventLabels.Count == 1 && (HasWildcard(showRefs) || HasWildcard(outlineRefs) || HasWildcard(tagRefs))) picked.Add(0);
            }
            if (picked.Count > 1)
            {
                var which = picked.ConvertAll(k => k < names.Count && names[k] != null ? "\"" + names[k] + "\"" : "event " + (k + 1));
                throw new FormatException(where + ": objects.show / objects.outline / objects.name_tags select objects of " + picked.Count + " events (" +
                                          string.Join(", ", which) + "); a stop plays one");
            }
            if (picked.Count == 0)
            {
                if (settings != null && settings.Count > 0)
                    throw new FormatException(where + ": event settings, but objects.show / objects.outline / objects.name_tags select no event's objects");
                o.Remove("event");
                return o;
            }
            var oe = new Dictionary<string, object>();
            if (settings != null) foreach (var kv in settings) oe[kv.Key] = kv.Value;
            oe["index"] = (double)picked[0];
            oe[EventShow] = showRefs;
            oe[EventOutline] = outlineRefs;
            if (tagRefs.Count > 0) oe[EventNameTags] = tagRefs;
            o["event"] = oe;
            return o;
        }

        // Whether references select any of an event's objects (by its labels:
        // ScanEventLabels), choosing it as the event the stop plays. "*" (the
        // top file's every object) chooses none: it shows the chosen event's
        // objects with the rest (HasWildcard). References into includes select
        // only events the file references from them (ScanEvents), and numbers
        // (top-level objects) no event's.
        private static bool Selects(HashSet<string> labels, List<object> refs)
        {
            if (labels.Count == 0 || refs == null) return false;
            foreach (object x in refs)
                if (x is string r && r != "*" && SelectsOne(labels, r)) return true;
            return false;
        }

        private static bool HasWildcard(List<object> refs) => refs != null && refs.Exists(x => x is string r && r == "*");

        // One reference against an event's labels (tags only: names are for
        // display; upper and lower case alike, as the labels' set compares).
        private static bool SelectsOne(HashSet<string> labels, string r)
        {
            List<string> segs = SplitRef(r);
            if (segs.Count == 1)
            {
                if (segs[0] == "*") return labels.Count > 0;
                return labels.Contains(segs[0]);
            }
            // (an event referenced from an include: its labels through
            // the alias, ScanEvents)
            var sb = new StringBuilder();
            sb.Append(RefLabel);
            for (int i = 0; i < segs.Count - 1; i++) sb.Append(EscapeRef(segs[i])).Append('/');
            string last = segs[segs.Count - 1];
            if (last == "*")
            {
                string p = sb.ToString();
                foreach (string l in labels)
                    if (l.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            }
            return labels.Contains(sb.Append(EscapeRef(last)).ToString());
        }

        // References as the old lists: the model's own parts by label or
        // number; an include's by "alias/label", "alias/12" or "alias/*".
        // tourAlias: the tour's name for its included file; "tourAlias/*" is
        // everything, "tourAlias/alias/..." the same as "alias/...".
        // withEvent: the stop plays an event, whose objects a bare label may
        // name too (EventLabels), so a label nothing static has isn't wrong.
        // ownModel: the tour's top file is its own model (named by the tour's
        // alias), so a bare label is its own, as "alias/label" is.
        private static List<object> OldRefs(object v, string alias, string tourAlias, string where, bool withEvent, bool ownModel = false)
        {
            var list = v is List<object> l ? l : new List<object> { v };
            var o = new List<object>();
            foreach (object x in list)
            {
                if (x is double d) { o.Add(d); continue; }
                if (!(x is string r) || r.Trim().Length == 0) continue;
                if (r.Trim() == "*") { o.Add("all"); continue; }   // (the top file's: everything, as "N/*")
                List<string> segs = SplitRef(r.Trim());
                if (tourAlias != null && segs.Count > 1 && segs[0] == tourAlias)
                {
                    segs.RemoveAt(0);
                    if (segs.Count == 1 && segs[0] == "*") { o.Add("all"); continue; }
                    if (alias != null && segs.Count > 1 && segs[0] == alias) segs.RemoveAt(0);
                    else continue;                       // (the events file's own objects: not in converted tours)
                }
                else if (alias != null && segs.Count > 1 && segs[0] == alias) segs.RemoveAt(0);
                // (a file that is its own model: a bare label is its own, and
                // "inc/label" one of its includes', resolved by the model side)
                else if (alias != null && !ownModel)
                {
                    // Nothing in the tour's file goes by this name: say so,
                    // rather than show nothing without a word.
                    if (withEvent && segs.Count == 1) continue;   // (perhaps the event's: EventLabels)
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

        // A stop's references for its moving objects (EventLabels), as
        // strings: the tour's own name for its file taken off ("N/x" is "x",
        // "N/*" is "*"); numbers ("12", "ALIAS/12") name top-level objects
        // by their place in their file. An event's objects are named by its
        // tags (SceneFormat: an event's tags are added to each of its objects').
        private static List<object> EventRefs(object v, string tourAlias)
        {
            var o = new List<object>();
            if (v == null) return o;
            var list = v is List<object> l ? l : new List<object> { v };
            foreach (object x in list)
            {
                if (x is double d)
                {
                    if (d >= 0 && d == Math.Floor(d) && d < 1e9) o.Add(((long)d).ToString(CultureInfo.InvariantCulture));
                    continue;
                }
                if (!(x is string r) || r.Trim().Length == 0) continue;
                List<string> segs = SplitRef(r.Trim());
                if (tourAlias != null && segs.Count > 1 && segs[0] == tourAlias) segs.RemoveAt(0);
                var sb = new StringBuilder();
                for (int i = 0; i < segs.Count; i++)
                {
                    if (i > 0) sb.Append('/');
                    sb.Append(i == segs.Count - 1 && segs[i] == "*" ? "*" : EscapeRef(segs[i]));
                }
                o.Add(sb.ToString());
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

        // How many files a world's header includes (the header only is read).
        public static int HeaderIncludeCount(string text)
        {
            int i = Ws(text, 0);
            if (i >= text.Length || text[i] != '{') return 0;
            i++;
            while (true)
            {
                i = Ws(text, i);
                if (i >= text.Length || text[i] == '}') return 0;
                int ks = i;
                i = SkipValue(text, i);
                string key = MiniJson.Parse(text.Substring(ks, i - ks)) as string;
                i = Ws(text, i);
                if (i >= text.Length || text[i] != ':') return 0;
                i = Ws(text, i + 1);
                int vs = i;
                i = SkipValue(text, i);
                if (key == "header")
                    return MiniJson.Parse(text.Substring(vs, i - vs)) is Dictionary<string, object> hd &&
                           hd.TryGetValue("include", out object inc) && inc is List<object> incs ? incs.Count : 0;
                i = Ws(text, i);
                if (i < text.Length && text[i] == ',') i++;
            }
        }

        public static List<string> ScanEventNames(string text, out string modelAlias, out string modelFile)
        {
            modelAlias = null;
            modelFile = null;
            var names = new List<string>();
            int i = Ws(text, 0);
            if (i >= text.Length || text[i] != '{') throw new FormatException("not a world file (no JSON object)");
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

        // Each event's labels, in order: what a tour stop's objects.show /
        // objects.outline can select it by -- its "tags", and every tag of
        // its objects (the members of collections they use, and the events'
        // defaults objects, included); never names, which are for display.
        // Upper and lower case alike. Empty for an event with no objects.
        // Read without building the objects.
        public static List<HashSet<string>> ScanEventLabels(string text) => ScanEventLabels(text, null);

        // (own: each event's own "tags" alone, which references pick it by)
        private static List<HashSet<string>> ScanEventLabels(string text, List<HashSet<string>> own)
        {
            var perEvent = new List<(HashSet<string> labels, HashSet<string> collections, bool any)>();
            Dictionary<string, object> library = null;
            int i = Ws(text, 0);
            if (i >= text.Length || text[i] != '{') throw new FormatException("not a world file (no JSON object)");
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
                if (key == "library")
                {
                    i = SkipValue(text, i);
                    library = MiniJson.Parse(text.Substring(vs, i - vs)) as Dictionary<string, object>;
                }
                else if (key == "events" && text[i] == '[')
                {
                    i = Ws(text, i + 1);
                    while (i < text.Length && text[i] != ']')
                    {
                        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        var ownSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        var cols = new HashSet<string>(StringComparer.Ordinal);
                        bool any = false;
                        if (text[i] == '{')
                        {
                            // (its own "tags", and what its "objects" hold)
                            i++;
                            while (true)
                            {
                                i = Ws(text, i);
                                if (i >= text.Length) throw new FormatException("the file ends early");
                                if (text[i] == '}') { i++; break; }
                                int eks = i;
                                i = SkipValue(text, i);
                                string ek = MiniJson.Parse(text.Substring(eks, i - eks)) as string;
                                i = Ws(text, i);
                                if (i >= text.Length || text[i] != ':') throw new FormatException("a \":\" is missing near character " + i);
                                i = Ws(text, i + 1);
                                int evs = i;
                                if (ek == "tags")
                                {
                                    i = SkipValue(text, i);
                                    object tv = MiniJson.Parse(text.Substring(evs, i - evs));
                                    AddTags(tv, labels);
                                    AddTags(tv, ownSet);
                                }
                                else if (ek == "objects" && text[i] == '[') { any = text[Ws(text, i + 1)] != ']'; i = ScanLabels(text, i, labels, cols); }
                                else i = SkipValue(text, i);
                                i = Ws(text, i);
                                if (i < text.Length && text[i] == ',') i++;
                            }
                        }
                        else i = SkipValue(text, i);
                        perEvent.Add((labels, cols, any));
                        own?.Add(ownSet);
                        i = Ws(text, i);
                        if (i < text.Length && text[i] == ',') i = Ws(text, i + 1);
                    }
                    i++;
                }
                else i = SkipValue(text, i);
                i = Ws(text, i);
                if (i < text.Length && text[i] == ',') i++;
            }
            // The library: collections' members, and the events' defaults objects (in every event).
            var collections = library != null && library.TryGetValue("collections", out object cv) ? cv as Dictionary<string, object> : null;
            var common = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var commonCols = new HashSet<string>(StringComparer.Ordinal);
            bool commonAny = false;
            if (library != null && library.TryGetValue("defaults", out object dv) && dv is List<object> defs)
                foreach (object d in defs)
                    if (d is Dictionary<string, object> e && e.TryGetValue("type", out object t) && t as string == "events" &&
                        e.TryGetValue("objects", out object ov) && ov is List<object> ol && ol.Count > 0)
                    { commonAny = true; LabelsOf(ol, common, commonCols); }
            var result = new List<HashSet<string>>(perEvent.Count);
            foreach (var (labels, cols, any) in perEvent)
            {
                if (!any && !commonAny) { result.Add(new HashSet<string>(StringComparer.OrdinalIgnoreCase)); continue; }
                labels.UnionWith(common);
                cols.UnionWith(commonCols);
                // (members of the collections used, and theirs)
                var done = new HashSet<string>(StringComparer.Ordinal);
                var todo = new Stack<string>(cols);
                while (todo.Count > 0)
                {
                    string c = todo.Pop();
                    if (!done.Add(c) || collections == null || !collections.TryGetValue(c, out object mv)) continue;
                    var more = new HashSet<string>(StringComparer.Ordinal);
                    LabelsOf(mv is List<object> ml ? ml : new List<object> { mv }, labels, more);
                    foreach (string m in more) if (!done.Contains(m)) todo.Push(m);
                }
                result.Add(labels);
            }
            return result;
        }

        // ScanEventNames and ScanEventLabels with an events list's references
        // ({"event": "ALIAS/tag"}, "ALIAS/*") read through the includes
        // (read, from path): one entry per event the file plays. A referenced
        // event goes by its include's labels through the alias -- kept as
        // RefLabel + "ALIAS/label" (escaped, as references are written), which
        // Selects matches against "ALIAS/label" -- and by its reference's own
        // tags. Without read, references are left as they are scanned.
        public static void ScanEvents(string text, string path, IncludeReader read, out List<string> names, out string modelAlias,
                                      out string modelFile, out List<HashSet<string>> labels) =>
            ScanEvents(text, path, read, 0, out names, out modelAlias, out modelFile, out labels, out _);

        public const char RefLabel = '\u0001';

        // (own: each event's own tags, a referenced event's with its
        // reference's: what an includer's references pick it by)
        private static void ScanEvents(string text, string path, IncludeReader read, int depth, out List<string> names, out string modelAlias,
                                       out string modelFile, out List<HashSet<string>> labels, out List<HashSet<string>> own)
        {
            names = ScanEventNames(text, out modelAlias, out modelFile);
            own = new List<HashSet<string>>();
            labels = ScanEventLabels(text, own);
            if (read == null || path == null) return;
            List<(string target, List<string> tags)> refs = ScanEventRefs(text, out Dictionary<string, string> files);
            bool any = false;
            foreach (var r in refs) if (r.target != null) { any = true; break; }
            if (!any) return;
            if (depth + 1 >= MaxIncludeDepth) throw new FormatException("includes nested more than " + MaxIncludeDepth + " deep");
            var outNames = new List<string>();
            var outLabels = new List<HashSet<string>>();
            var outOwn = new List<HashSet<string>>();
            var done = new Dictionary<string, (List<string> n, List<HashSet<string>> l, List<HashSet<string>> o)>(StringComparer.Ordinal);
            for (int i = 0; i < refs.Count; i++)
            {
                var (target, tags) = refs[i];
                if (target == null)
                {
                    outNames.Add(i < names.Count ? names[i] : null);
                    outLabels.Add(i < labels.Count ? labels[i] : new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                    outOwn.Add(i < own.Count ? own[i] : new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                    continue;
                }
                List<string> segs = SplitRef(target.Trim());
                if (segs.Count != 2 || !files.TryGetValue(segs[0], out string file)) continue;   // (ToOldEvents says what's wrong)
                if (!done.TryGetValue(segs[0], out var inc))
                {
                    string incText = read(path, file, out string full);
                    ScanEvents(incText, full, read, depth + 1, out List<string> incNames, out _, out _, out List<HashSet<string>> incLabels,
                               out List<HashSet<string>> incOwn);
                    done[segs[0]] = inc = (incNames, incLabels, incOwn);
                }
                string esc = EscapeRef(segs[0]);
                for (int k = 0; k < inc.n.Count; k++)
                {
                    if (segs[1] != "*" && !(k < inc.o.Count && inc.o[k].Contains(segs[1]))) continue;
                    var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (k < inc.l.Count)
                        foreach (string l in inc.l[k])
                            set.Add(l.Length > 0 && l[0] == RefLabel ? RefLabel + esc + "/" + l.Substring(1) : RefLabel + esc + "/" + EscapeRef(l));
                    if (tags != null) set.UnionWith(tags);
                    var mine = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (k < inc.o.Count) mine.UnionWith(inc.o[k]);
                    if (tags != null) mine.UnionWith(tags);
                    outNames.Add(inc.n[k]);
                    outLabels.Add(set);
                    outOwn.Add(mine);
                }
            }
            names = outNames;
            labels = outLabels;
            own = outOwn;
        }

        // Each event entry's reference ("event", null for none) and own tags,
        // and the header's includes (alias to file), read without building
        // the events.
        private static List<(string target, List<string> tags)> ScanEventRefs(string text, out Dictionary<string, string> files)
        {
            files = new Dictionary<string, string>(StringComparer.Ordinal);
            var refs = new List<(string, List<string>)>();
            int i = Ws(text, 0);
            if (i >= text.Length || text[i] != '{') throw new FormatException("not a world file (no JSON object)");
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
                        hd.TryGetValue("include", out object inc) && inc is List<object> incs)
                        foreach (object x in incs)
                            if (x is Dictionary<string, object> d && d.TryGetValue("as", out object a) && a is string an &&
                                d.TryGetValue("file", out object f) && f is string fs)
                                files[an.Trim()] = fs;
                }
                else if (key == "events" && text[i] == '[')
                {
                    i = Ws(text, i + 1);
                    while (i < text.Length && text[i] != ']')
                    {
                        string target = null;
                        List<string> tags = null;
                        if (text[i] == '{')
                        {
                            i++;
                            while (true)
                            {
                                i = Ws(text, i);
                                if (i >= text.Length) throw new FormatException("the file ends early");
                                if (text[i] == '}') { i++; break; }
                                int eks = i;
                                i = SkipValue(text, i);
                                int klen = i - eks;
                                bool isEvent = klen == 7 && string.CompareOrdinal(text, eks, "\"event\"", 0, 7) == 0;
                                bool isTags = klen == 6 && string.CompareOrdinal(text, eks, "\"tags\"", 0, 6) == 0;
                                i = Ws(text, i);
                                if (i >= text.Length || text[i] != ':') throw new FormatException("a \":\" is missing near character " + i);
                                i = Ws(text, i + 1);
                                int evs = i;
                                i = SkipValue(text, i);
                                if (isEvent) target = MiniJson.Parse(text.Substring(evs, i - evs)) as string;
                                else if (isTags)
                                {
                                    var set = new HashSet<string>(StringComparer.Ordinal);
                                    AddTags(MiniJson.Parse(text.Substring(evs, i - evs)), set);
                                    tags = new List<string>(set);
                                }
                                i = Ws(text, i);
                                if (i < text.Length && text[i] == ',') i++;
                            }
                        }
                        else i = SkipValue(text, i);
                        refs.Add((target, tags));
                        i = Ws(text, i);
                        if (i < text.Length && text[i] == ',') i = Ws(text, i + 1);
                    }
                    i++;
                }
                else i = SkipValue(text, i);
                i = Ws(text, i);
                if (i < text.Length && text[i] == ',') i++;
            }
            return refs;
        }

        private static void AddTags(object v, HashSet<string> into)
        {
            if (v is string s) { if (s.Trim().Length > 0) into.Add(s.Trim()); }
            else if (v is List<object> l) foreach (object x in l) if (x is string t && t.Trim().Length > 0) into.Add(t.Trim());
        }

        // Tags, names and collections named anywhere in parsed objects.
        private static void LabelsOf(object v, HashSet<string> labels, HashSet<string> cols)
        {
            if (v is Dictionary<string, object> d)
            {
                foreach (var kv in d)
                {
                    if (kv.Key == "tags") AddTags(kv.Value, labels);
                    else if (kv.Key == "collection") { if (kv.Value is string c) cols.Add(c.Trim()); }
                    else if (kv.Value is Dictionary<string, object> || kv.Value is List<object>) LabelsOf(kv.Value, labels, cols);
                }
            }
            else if (v is List<object> l) foreach (object x in l) LabelsOf(x, labels, cols);
        }

        // The same over text from i (an object or array): returns the end.
        private static int ScanLabels(string text, int i, HashSet<string> labels, HashSet<string> cols)
        {
            char open = text[i];
            if (open != '{' && open != '[') return SkipValue(text, i);
            i++;
            while (true)
            {
                i = Ws(text, i);
                if (i >= text.Length) throw new FormatException("the file ends early");
                if (text[i] == (open == '{' ? '}' : ']')) return i + 1;
                if (open == '{')
                {
                    int ks = i;
                    i = SkipValue(text, i);
                    int klen = i - ks;
                    string key = klen == 6 && string.CompareOrdinal(text, ks, "\"tags\"", 0, 6) == 0 ? "tags"
                               : klen == 12 && string.CompareOrdinal(text, ks, "\"collection\"", 0, 12) == 0 ? "collection" : null;
                    i = Ws(text, i);
                    if (i >= text.Length || text[i] != ':') throw new FormatException("a \":\" is missing near character " + i);
                    i = Ws(text, i + 1);
                    int vs = i;
                    if (key != null)
                    {
                        i = SkipValue(text, i);
                        object v = MiniJson.Parse(text.Substring(vs, i - vs));
                        if (key == "tags") AddTags(v, labels);
                        else if (v is string c) cols.Add(c.Trim());
                    }
                    else if (text[i] == '{' || text[i] == '[') i = ScanLabels(text, i, labels, cols);
                    else i = SkipValue(text, i);
                }
                else if (text[i] == '{' || text[i] == '[') i = ScanLabels(text, i, labels, cols);
                else i = SkipValue(text, i);
                i = Ws(text, i);
                if (i < text.Length && text[i] == ',') i++;
            }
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
        private static Dictionary<string, object> ToOldModelOwn(Dictionary<string, object> root, Dictionary<string, object> header, string path, out bool moving)
        {
            bool anyMoving = false;
            var lib = new Library(root);
            double rad = AngleRad(header);
            var cx = new Context { lib = lib, fn = lib.functions, c = 0.0, rad = rad, file = path };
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
                else if (kv.Key != "include" && kv.Key != "info") oldHeader[kv.Key] = kv.Value;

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
            { "segment", "profile", "vertices", "sides", "time", "arc" };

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
        private static List<Func<double, double>[]> CurveShapes(Leaf leaf, Context cx, string where, bool moves, object time,
            object position = null)
        {
            var times = new List<double>();
            if (moves && time is List<object> tl && tl.Count == 2 && tl[0] is double a && tl[1] is double b)
            {
                foreach (double tv in new[] { a, 0.5 * (a + b), b })
                    if (Math.Abs(tv) < 1e15) times.Add(tv);
            }
            else if (moves && time is double ts) times.Add(ts);
            if (times.Count == 0) times.Add(0.0);
            return times.ConvertAll(tv => CurveAxes(leaf, cx, where, tv, position));
        }

        // A curve's x, y and z as formulas of s, at the time tv.
        private static Func<double, double>[] CurveAxes(Leaf leaf, Context cx, string where, double tv, object position = null)
        {
            if (!((position ?? leaf.position) is List<object> pos) || pos.Count != 3)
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
            var axis = new Func<double, double>[3];
            for (int i = 0; i < 3; i++)
            {
                if (f[i] is double d) { axis[i] = _ => d; continue; }
                // (a keyed axis: the same all along the curve, so its shape is
                // the same whatever its value)
                if (f[i] is Dictionary<string, object> kd && kd.ContainsKey("keys")) { axis[i] = _ => 0.0; continue; }
                if (!(f[i] is string s)) throw new FormatException(where + ": a curve's position must be numbers, formulas or keyframes");
                // (s as the formula's variable, t the time tv: compiled once, not once per point)
                try { axis[i] = PathExpression.Compile(s, k, "s", tv); }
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
                double seg = Fixed(sg, cx, leaf.parameters, "segment", where);
                if (seg > 0) n = (int)Math.Ceiling(length / seg);
            }
            return Math.Max(1, Math.Min(2048, n));
        }

        // A curve's position linear in s in each axis: a straight line.
        private static bool Straight(object position, Context cx)
        {
            if (!(position is List<object> pos) || pos.Count != 3) return false;
            bool ut = false;
            foreach (object v in pos)
            {
                object x = Inline(v, cx, ref ut);
                if (x is double) continue;
                if (!(x is string s)) return false;
                try { if (!PathExpression.IsLinearIn(s, "s")) return false; }
                catch (FormatException) { return false; }   // (its error comes with the shapes)
            }
            return true;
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
            if (!c.TryGetValue("draw_order", out object dro)) c["draw_order"] = 0.0;
            else if (!(dro is double)) c["draw_order"] = Fixed(dro, cx, leaf.parameters, "draw_order", where);
            c["draw_order_given"] = true;   // (so -1 is a draw order, not "none": ModelData)
            // (other numbers given as formulas without t: worked out once)
            if (c.TryGetValue("color", out object col) && !(col is string hex && hex.TrimStart().StartsWith("#")))
            {
                col = cx.Array(col, 4, "color", where);
                if (col is List<object> && AnyString(col)) c["color"] = Point(col, cx, leaf.parameters, where + ", color");
            }
            if (c.TryGetValue("thickness", out object thk) && AnyString(thk))
                c["thickness"] = thk is List<object> ? (object)Point(thk, cx, leaf.parameters, where + ", thickness")
                                                     : Fixed(thk, cx, leaf.parameters, "thickness", where);
            // (a glow formula without t: its number, within 0 to 1)
            if (c.TryGetValue("glow", out object gf) && gf is string)
                c["glow"] = Math.Max(0.0, Math.Min(1.0, (double)Point(new List<object> { gf }, cx, leaf.parameters, where)[0]));
            string t = leaf.type.Trim().ToLowerInvariant();
            if (c.TryGetValue("name_position", out object np))
            {
                np = cx.Array(np, 3, "name_position", where);
                if (!(np is List<object> npl) || npl.Count != 3) throw new FormatException(where + ": \"name_position\" must be [x, y, z]");
                List<object> npv = Point(np, cx, leaf.parameters, where + ", name_position");
                // (in the object's own frame: turned with it, as an animated
                // object's tag is -- EventNameTags)
                if (leaf.rotation is List<object> lr && Numbers(Point(lr, cx, leaf.parameters, where), 3) is double[] re &&
                    (re[0] != 0 || re[1] != 0 || re[2] != 0))
                    npv = (List<object>)Turned(npv, ToUnity(re, cx.rad), where);
                c["name_position"] = npv;
            }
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
                    if (c.TryGetValue("size", out object sz))
                    {
                        sz = cx.Array(sz, 0, "size", where);
                        if (AnyString(sz))
                            c["size"] = sz is List<object> ? (object)Point(sz, cx, leaf.parameters, where + ", size")
                                                           : Fixed(sz, cx, leaf.parameters, "size", where);
                    }
                    break;
                case "hexahedron":
                    c["type"] = "hexahedron";
                    c["vertices"] = Vertices(leaf, cx, where);
                    if (leaf.triangle) c["triangle"] = true;
                    if (leaf.image != null) c["image"] = leaf.image;
                    break;
                case "model":
                {
                    // (its file's full path; size always [x, y, z], 1 if not given)
                    c["type"] = "model";
                    c["model_file"] = leaf.model;
                    object msz = c.TryGetValue("size", out object ms) ? cx.Array(ms, 0, "size", where) : 1.0;
                    List<object> three = msz is List<object> ml ? ml : new List<object> { msz, msz, msz };
                    if (three.Count == 1) three = new List<object> { three[0], three[0], three[0] };
                    if (three.Count != 3) throw new FormatException(where + ": a 3D model's \"size\" must be one number or [x, y, z]");
                    List<object> sized = Point(three, cx, leaf.parameters, where + ", size");
                    foreach (object v in sized)
                        if (!(v is double d) || !(d > 0) || double.IsInfinity(d))
                            throw new FormatException(where + ": a 3D model's size must be above 0");
                    c["size"] = sized;
                    break;
                }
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
                        // (a keyed vertex value: the mesh's corners set each frame)
                        if (x is Dictionary<string, object> kd && kd.ContainsKey("keys")) { result = true; break; }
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
            if (!(leaf.fields.TryGetValue("profile", out object pv) && pv is List<object> prof))
                throw new FormatException(where + ": a tube needs a \"profile\": a list of [z, r] points");
            Dictionary<string, double> k = cx.Constants(leaf.parameters, where);
            double[] arc = TubeArc(leaf, cx, k, where);
            c.Remove("arc");
            if (arc != null || !OldTubeProfile(prof, cx, k, where))
            {
                Revolve(leaf, c, prof, arc, cx, k, where);
                return;
            }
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
            int sides = Sides(leaf, cx, where);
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

        // A tube's profile points, evaluated: z, r pairs.
        private static double[] TubeProfile(List<object> prof, Context cx, Dictionary<string, double> k, string where)
        {
            var o = new double[prof.Count * 2];
            for (int i = 0; i < prof.Count; i++)
            {
                if (!(prof[i] is List<object> pt) || pt.Count != 2) throw new FormatException(where + ": each profile point must be [z, r]");
                for (int j = 0; j < 2; j++) { bool ut = false; o[2 * i + j] = Evaluate(Inline(pt[j], cx, ref ut), k, where); }
            }
            return o;
        }

        // Whether a full-turn profile is read as before (a toroid's 4 points,
        // or a cone's [[a, 0], [b, r], [b, 0]]), so it draws as it always has.
        private static bool OldTubeProfile(List<object> prof, Context cx, Dictionary<string, double> k, string where)
        {
            if (prof.Count == 4) return true;
            if (prof.Count != 3) return false;
            double[] p = TubeProfile(prof, cx, k, where);
            return p[1] == 0 && p[5] == 0 && p[2] == p[4];
        }

        // A tube's "arc", [start, end] in the file's angle unit, as radians
        // (null: none, or a full turn).
        private static double[] TubeArc(Leaf leaf, Context cx, Dictionary<string, double> k, string where)
        {
            if (!leaf.fields.TryGetValue("arc", out object av) || av == null) return null;
            if (!(av is List<object> al) || al.Count != 2) throw new FormatException(where + ": a tube's \"arc\" must be [start, end]");
            var a = new double[2];
            for (int i = 0; i < 2; i++) { bool ut = false; a[i] = Evaluate(Inline(al[i], cx, ref ut), k, where) * cx.rad; }
            if (double.IsNaN(a[0]) || double.IsNaN(a[1])) throw new FormatException(where + ": a tube's \"arc\" must be numbers");
            return Math.Abs(a[1] - a[0]) >= 2.0 * Math.PI - 1e-9 ? null : a;
        }

        // A tube's "sides": a whole number of 2 or more, fixed at load.
        private static int Sides(Leaf leaf, Context cx, string where)
        {
            if (!leaf.fields.TryGetValue("sides", out object sv) || sv == null)
                throw new FormatException(where + ": a tube needs \"sides\" (a whole number of 2 or more)");
            double n = sv is double d ? d : Fixed(sv, cx, leaf.parameters, "sides", where);
            if (!(n >= 2) || n != Math.Floor(n) || n > int.MaxValue)
                throw new FormatException(where + ": a tube's \"sides\" must be a whole number of 2 or more");
            return (int)n;
        }

        // A tube of any profile or a partial arc: a "revolved" object (see Revolved).
        private static void Revolve(Leaf leaf, Dictionary<string, object> c, List<object> prof, double[] arc, Context cx,
            Dictionary<string, double> k, string where)
        {
            double[] p = TubeProfile(prof, cx, k, where);
            if (prof.Count < 3) throw new FormatException(where + ": a tube's profile needs 3 or more [z, r] points");
            for (int i = 1; i < p.Length; i += 2)
                if (!(p[i] >= 0)) throw new FormatException(where + ": a tube's profile can't have r below 0 (point " + (i / 2 + 1) + ")");
            int sides = Sides(leaf, cx, where);
            c["type"] = "revolved";   // (Models.Revolved.Type)
            c["sides"] = (double)sides;
            var zr = new List<object>(p.Length);
            foreach (double x in p) zr.Add(x);
            c["profile_zr"] = zr;
            if (arc != null) c["arc"] = new List<object> { arc[0], arc[1] };
        }

        // A curve in s from s = 0 to s = 1, as a line's two ends: points, or
        // (events, moving) paths {x, y, z} in t.
        private static object[] LineEnds(Leaf leaf, Context cx, string where, bool events) =>
            CurveAt(leaf, cx, where, events, new[] { 0.0, 1.0 }, out _);

        // A curve's points at these values of s: points, or (events, moving)
        // paths {x, y, z} in t.
        // (position: the curve's own, without its object's step -- see
        // Leaf.sharedPosition; null: leaf.position)
        private static object[] CurveAt(Leaf leaf, Context cx, string where, bool events, double[] at, out bool moves,
            object position = null)
        {
            if (!((position ?? leaf.position) is List<object> pos) || pos.Count != 3)
                throw new FormatException(where + ": a curve needs \"position\": [x, y, z]");
            bool ut = false;
            var f = new object[3];
            for (int i = 0; i < 3; i++) f[i] = Inline(pos[i], cx, ref ut);
            moves = false;
            // (an axis keyed, {"keys": [[t, v], ...]}: the same along the
            // curve, moving with t)
            foreach (object x in f) if (x is string s && Uses(s, "t") || x is Dictionary<string, object>) moves = true;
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
                    var path = new Dictionary<string, object>();
                    string[] axes = { "x", "y", "z" };
                    for (int i = 0; i < 3; i++) path[axes[i]] = f[i] is string s ? cx.AtS(s, sv) : f[i];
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
        public static Dictionary<string, object> ToOldEvents(Dictionary<string, object> root, string path = null, IncludeReader read = null)
        {
            var old = ToOldEvents(root, path, read, new List<string>(), 0.0);
            old.Remove(EventNamesKey);
            old.Remove(EventTagsKey);
            return old;
        }

        // (on a translation inside: its events' names, and their own tags,
        // which references pick them by)
        private const string EventNamesKey = "event_names";
        private const string EventTagsKey = "event_tags";

        private static Dictionary<string, object> ToOldEvents(Dictionary<string, object> root, string path, IncludeReader read, List<string> chainOfFiles,
                                                              double topScale)
        {
            Upgrade(root);
            var header = root.TryGetValue("header", out object h) ? h as Dictionary<string, object> : null;
            if (header == null) throw new FormatException("the file has no \"header\"");
            CheckFields(root);
            FixFileNumbers(root, header);
            if (chainOfFiles.Count == 0) topScale = HeaderScale(header);
            var refs = new Dictionary<string, IncEvents>(StringComparer.Ordinal);
            var included = IncludedEventKinds(header, path, read, chainOfFiles, topScale, refs);
            var lib = new Library(root);
            double rad = AngleRad(header);
            var cx = new Context { lib = lib, fn = lib.functions, rad = rad, c = SpeedOfLight(header), file = path };
            var resolver = new Resolver(cx);
            paths = null; changing = null; timedText = null;

            var oldHeader = new Dictionary<string, object>();
            foreach (var kv in header)
            {
                if (kv.Key == "include" || kv.Key == "info") continue;
                oldHeader[kv.Key] = kv.Value;
            }
            Dictionary<string, object> ev = lib.eventsEntry;
            // Every event's units and scale (the events' defaults), over the
            // file's; an event's own go over these.
            Dictionary<string, object> eventUnits = null;
            object eventScale = null;
            List<object> eventsObjects = null;
            Dictionary<string, object> eventsPlayback = null;
            if (ev != null)
            {
                var playback = new Dictionary<string, object>();
                foreach (var kv in ev)
                    switch (kv.Key)
                    {
                        case "type": break;
                        case "units":
                            eventUnits = kv.Value as Dictionary<string, object>
                                ?? throw new FormatException("library.defaults (events): \"units\" must be an object, e.g. {\"length\": \"km\"}");
                            break;
                        case "scale": eventScale = kv.Value; break;
                        case "loop":
                            throw new FormatException("library.defaults (events): \"loop\" isn't a file setting: the event menu's Loop button sets looping");
                        case "time_before": case "time_after": case "speed": case "show_time": playback[kv.Key] = kv.Value; break;
                        case "color_bar":
                            if (kv.Value is Dictionary<string, object> cb && cb.TryGetValue("show", out object show) && show is bool b && b)
                                oldHeader["color_bar"] = cb.TryGetValue("scale", out object sc) && sc is string ss ? ss : "lin";
                            break;
                        case "objects":
                            if (kv.Value is List<object> objs) eventsObjects = objs;
                            break;
                        default:
                            throw new FormatException("library.defaults (events): unknown setting \"" + kv.Key + "\"");
                    }
                eventsPlayback = playback;
            }
            // The events' defaults objects belong to each event they land in,
            // in its units and scale: shared through the header while every
            // event is in the file's (the same for each), else read into each.
            // (and into each when the file references events from its
            // includes, which they don't land in: those are sealed)
            bool perEventObjects = false;
            if (eventsObjects != null && root.TryGetValue("events", out object evs) && evs is List<object> evl)
                for (int i = 0; i < evl.Count && !perEventObjects; i++)
                    if (evl[i] is Dictionary<string, object> e &&
                        (e.ContainsKey("event") ||
                         EventUnitsHeader(header, eventUnits, eventScale, e, "event " + i) != null || e.ContainsKey("tags")))
                        perEventObjects = true;   // (tags too: each event's added to them)
            if (eventsObjects != null && !perEventObjects) Kinds(eventsObjects, resolver, cx, "header", oldHeader);
            if (eventsPlayback != null && eventsPlayback.Count > 0) oldHeader["playback"] = eventsPlayback;
            // Moving top-level objects (and includes') show with every event;
            // still ones are the model side's.
            bool anyEvents = root.TryGetValue("events", out object ev0) && ev0 is List<object> l0 && l0.Count > 0;
            if (root.TryGetValue("objects", out object tv) && tv is List<object> tops)
            {
                // (marked as the file's top-level objects: tours name them
                // apart from the events' own, see EventLabels)
                Kinds(tops, resolver, cx, "objects", oldHeader, false, true);
            }
            foreach (var kv in included)
            {
                if (!(oldHeader.TryGetValue(kv.Key, out object have) && have is List<object> hl)) oldHeader[kv.Key] = hl = new List<object>();
                hl.AddRange(kv.Value);
            }

            var events = new List<object>();
            var names = new List<object>();
            var ownTags = new List<object>();
            if (root.TryGetValue("events", out object evv) && evv is List<object> list)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    if (!(list[i] is Dictionary<string, object> e)) continue;
                    if (e.TryGetValue("event", out object target))
                    {
                        Referenced(e, target, "event " + i, header, refs, events, names, ownTags);
                        continue;
                    }
                    names.Add(e.TryGetValue("name", out object nm) && nm is string ns ? ns : null);
                    ownTags.Add(e.TryGetValue("tags", out object otv) ? Resolver.EventTagList(otv, "event " + i) : new List<string>());
                    // (an event's own functions, on top of the library's; the
                    // caches hold formulas written out with the functions before)
                    Functions before = cx.fn;
                    cx.fn = e.TryGetValue("functions", out object efn) && efn is Dictionary<string, object> efd
                        ? new Functions(efd, lib.functions, "event " + i + ": \"functions\"") : lib.functions;
                    if (!ReferenceEquals(cx.fn, before)) { paths = null; changing = null; timedText = null; }
                    var oe = new Dictionary<string, object>();
                    var playback = new Dictionary<string, object>();
                    // The event's own units and scale (its field, else the
                    // events' defaults), over the file's: its objects are read
                    // in them, and the loader shows it at its scale.
                    Context ecx = cx;
                    Resolver eres = resolver;
                    Dictionary<string, object> evHeader = EventUnitsHeader(header, eventUnits, eventScale, e, "event " + i);
                    if (evHeader != null)
                    {
                        // (moving top-level and included objects keep the file's units
                        // and scale in this event too: EventFile.SpreadHeaderObjects)
                        ecx = new Context { lib = lib, fn = cx.fn, rad = AngleRad(evHeader), c = SpeedOfLight(evHeader), file = cx.file };
                        eres = new Resolver(ecx);
                        paths = null; changing = null; timedText = null;
                        oe["units"] = evHeader["units"];
                        oe["scale"] = HeaderScale(evHeader);
                    }
                    Dictionary<string, object> eventParams = null;
                    if (e.TryGetValue("params", out object epv) && epv != null)
                    {
                        if (!(epv is Dictionary<string, object> epd))
                            throw new FormatException("event " + i + ": \"params\" must be an object of named numbers or formulas");
                        if (epd.Count > 0) eventParams = epd;
                    }
                    // (its tags: added to each of its objects', the events'
                    // defaults' included; tours show the event by them)
                    List<string> eventTags = e.TryGetValue("tags", out object etv) ? Resolver.EventTagList(etv, "event " + i) : null;
                    if (eventParams != null || eventTags != null) eres = new Resolver(ecx) { eventParams = eventParams, eventTags = eventTags };
                    foreach (var kv in e)
                        switch (kv.Key)
                        {
                            case "text":
                                if (kv.Value is Dictionary<string, object> tx && tx.TryGetValue("body", out object body)) oe["info_text"] = body;
                                break;
                            case "color_bar":
                                if (kv.Value is Dictionary<string, object> cb && cb.TryGetValue("range", out object range)) oe["energy_scale"] = range;
                                break;
                            case "time_before": case "time_after": case "speed": case "show_time": playback[kv.Key] = kv.Value; break;
                            case "objects":
                                if (kv.Value is List<object> objs) Kinds(objs, eres, ecx, "event " + i, oe);
                                break;
                            default: break;   // name, units, scale, and informational fields
                        }
                    // (copies: reading an object takes fields out of its own dictionary)
                    if (perEventObjects)
                        Kinds(eventsObjects.ConvertAll(x => x is Dictionary<string, object> d ? new Dictionary<string, object>(d) : x),
                              eres, ecx, "event " + i + " (events' defaults)", oe);
                    if (!ReferenceEquals(ecx, cx)) { paths = null; changing = null; timedText = null; }
                    if (playback.Count > 0) oe["playback"] = playback;
                    events.Add(oe);
                }
            }
            // A scene with moving top-level objects and no events: one
            // unnamed event, to play them.
            if (!anyEvents && events.Count == 0 && HasEventKinds(oldHeader)) events.Add(new Dictionary<string, object>());
            paths = null; changing = null; timedText = null;
            return new Dictionary<string, object> { { "header", oldHeader }, { "events", events }, { Translated, true }, { EventNamesKey, names }, { EventTagsKey, ownTags } };
        }

        // An include's events, for the includer's references to them
        // ({"event": "ALIAS/tag"} or "ALIAS/*"), with what places them.
        private sealed class IncEvents
        {
            public List<object> events;     // its translation's, one per name
            public List<object> names;      // (null where unnamed)
            public List<object> tags;       // each event's own tags (List<string>)
            public string esc;              // its alias, escaped
            public double s, per, rad, incRad;
            public double[] rot, off;
            public Quaternion turn;
            public bool placed;
            public string energy;           // its energy unit ("" for none given)
            public Dictionary<string, object> playback;   // its events' defaults' (its time unit)
            public readonly HashSet<int> used = new HashSet<int>();
        }

        private static string EnergyUnit(Dictionary<string, object> header) =>
            header.TryGetValue("units", out object u) && u is Dictionary<string, object> units &&
            units.TryGetValue("energy", out object e) && e is string es ? es : "";

        // A reference in the events list: the event(s) it names, as its
        // include's translation has them, placed as the include is (its
        // moving objects as IncludedEventKinds places them, its still ones
        // as ToOldModel), named through the alias. Only display settings
        // can be given over theirs; the includer's events' defaults don't
        // reach them.
        private static void Referenced(Dictionary<string, object> e, object target, string where, Dictionary<string, object> header,
                                       Dictionary<string, IncEvents> refs, List<object> events, List<object> names, List<object> ownTags)
        {
            if (!(target is string t) || t.Trim().Length == 0)
                throw new FormatException(where + ": \"event\" must pick an included file's events by tag, e.g. \"ALIAS/tag\" or \"ALIAS/*\"");
            foreach (var kv in e)
                switch (kv.Key)
                {
                    case "event": case "tags": case "text": case "speed": case "time_before": case "time_after":
                    case "show_time": case "color_bar": case "info":
                        break;
                    case "units": case "scale":
                        throw new FormatException(where + ": a referenced event is in its own file's units and scale (\"" + kv.Key + "\" can't be given on a reference)");
                    case "name":
                        throw new FormatException(where + ": a referenced event keeps the name it has in its file (\"name\" can't be given on a reference)");
                    case "objects":
                        throw new FormatException(where + ": a referenced event has no objects of its own (add them in its file, or to the scene's \"objects\")");
                    default:
                        if (kv.Key == "loop") throw new FormatException(where + ": \"loop\" isn't a file setting: the event menu's Loop button sets looping");
                        throw new FormatException(where + ": \"" + kv.Key + "\" can't be given on a reference (only text, speed, time_before, " +
                                                  "time_after, show_time, color_bar, tags and info)");
                }
            List<string> segs = SplitRef(t.Trim());
            if (segs.Count != 2 || segs[0].Length == 0 || segs[1].Length == 0)
                throw new FormatException(where + ": \"" + t + "\": a reference is \"ALIAS/tag\" or \"ALIAS/*\" (an include's include's events " +
                                          "are referenced through its own events list)");
            if (!refs.TryGetValue(segs[0], out IncEvents inc))
                throw new FormatException(where + ": no include is named \"" + segs[0] + "\"");
            if (inc.energy != EnergyUnit(header))
                throw new FormatException(where + ": \"" + segs[0] + "\" is in another energy unit (" + (inc.energy.Length > 0 ? inc.energy : "none given") +
                                          "); references to its events aren't read yet");
            var picked = new List<int>();
            for (int k = 0; k < inc.events.Count; k++)
                if (segs[1] == "*" || HasTag(k < inc.tags.Count ? inc.tags[k] as List<string> : null, segs[1])) picked.Add(k);
            if (picked.Count == 0)
                throw new FormatException(where + ": \"" + segs[0] + "\" has " + (segs[1] == "*" ? "no events" : "no event tagged \"" + segs[1] + "\""));
            List<string> tags = e.TryGetValue("tags", out object tv) ? Resolver.EventTagList(tv, where) : null;
            List<object> refTags = tags != null ? tags.ConvertAll(x => (object)x) : new List<object>();
            foreach (int k in picked)
            {
                string label = segs[0] + "/" + (inc.names[k] as string ?? "event " + k);
                var src = (Dictionary<string, object>)inc.events[k];
                // (the same event twice: the second copied through, as reading
                // takes objects apart; translation is over before that)
                bool copy = !inc.used.Add(k);
                var oe = new Dictionary<string, object>();
                var playback = new Dictionary<string, object>();
                foreach (var kv in src)
                {
                    if (kv.Key == "units" || kv.Key == "scale")
                        throw new FormatException(where + ": \"" + label + "\" is in units of its own; references to such events aren't read yet");
                    if (kv.Key == "playback")
                    {
                        if (kv.Value is Dictionary<string, object> pd) foreach (var p in pd) playback[p.Key] = p.Value;
                    }
                    else if (kv.Key == ModelParts && kv.Value is List<object> parts)
                    {
                        var placed = new List<object>(parts.Count);
                        foreach (object x in parts)
                        {
                            if (!(DeepCopy(x) is Dictionary<string, object> c)) continue;
                            PlaceIncluded(c, inc.off, inc.turn, inc.s, inc.incRad, inc.rad, where);
                            c["event_include"] = c.TryGetValue("event_include", out object ei) && ei is string eis && eis.Length > 0
                                ? inc.esc + "/" + eis : inc.esc;
                            c["referenced"] = true;
                            c["ref_tags"] = new List<object>(refTags);
                            placed.Add(c);
                        }
                        oe[kv.Key] = placed;
                    }
                    else if (kv.Value is List<object> l && EventKinds.Contains(kv.Key))
                    {
                        var marked = new List<object>(l.Count);
                        foreach (object x in l)
                        {
                            // (marked on a copy, the include's left as it was for another reference)
                            if (!(x is Dictionary<string, object> xo)) continue;
                            var o = copy ? (Dictionary<string, object>)DeepCopy(xo) : new Dictionary<string, object>(xo);
                            o["include"] = o.TryGetValue("include", out object inner0) && inner0 is string i0 && i0.Length > 0
                                ? inc.esc + "/" + i0 : inc.esc;
                            if (inc.incRad != inc.rad && !o.ContainsKey(IncludeRad)) o[IncludeRad] = inc.incRad;
                            if (inc.placed) o[IncludePlace] = Rotation.Compose(inc.per, inc.s, inc.rot, inc.off,
                                o.TryGetValue(IncludePlace, out object inner) ? inner as Dictionary<string, object> : null);
                            o["referenced"] = true;
                            o["ref_tags"] = new List<object>(refTags);
                            marked.Add(o);
                        }
                        oe[kv.Key] = marked;
                    }
                    else oe[kv.Key] = kv.Value;   // (info_text, energy_scale)
                }
                // Its playback: its own, else its file's events' defaults', in
                // this file's time unit; then the reference's.
                if (inc.playback != null)
                    foreach (var p in inc.playback) if (!playback.ContainsKey(p.Key)) playback[p.Key] = p.Value;
                if (inc.per != 1.0)
                    foreach (string pk in new[] { "time_before", "time_after", "speed" })
                        if (playback.TryGetValue(pk, out object pv) && pv is double pdv) playback[pk] = pdv * inc.per;
                foreach (var kv in e)
                    switch (kv.Key)
                    {
                        case "text":
                            if (kv.Value is Dictionary<string, object> tx && tx.TryGetValue("body", out object body)) oe["info_text"] = body;
                            break;
                        case "color_bar":
                            if (kv.Value is Dictionary<string, object> cb && cb.TryGetValue("range", out object range)) oe["energy_scale"] = range;
                            break;
                        case "time_before": case "time_after": case "speed": case "show_time": playback[kv.Key] = kv.Value; break;
                    }
                if (playback.Count > 0) oe["playback"] = playback; else oe.Remove("playback");
                events.Add(oe);
                names.Add(inc.names[k]);
                // (its own tags in its file, and the reference's: what an
                // includer of this file picks it by)
                var own = new List<string>(k < inc.tags.Count && inc.tags[k] is List<string> it ? it : new List<string>());
                if (tags != null) foreach (string x in tags) if (!HasTag(own, x)) own.Add(x);
                ownTags.Add(own);
            }
        }

        private static bool HasTag(List<string> tags, string tag)
        {
            if (tags != null) foreach (string x in tags) if (string.Equals(x, tag, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // A copy of parsed JSON (objects and lists copied, values shared).
        private static object DeepCopy(object v)
        {
            if (v is Dictionary<string, object> d)
            {
                var o = new Dictionary<string, object>(d.Count);
                foreach (var kv in d) o[kv.Key] = DeepCopy(kv.Value);
                return o;
            }
            if (v is List<object> l)
            {
                var o = new List<object>(l.Count);
                foreach (object x in l) o.Add(DeepCopy(x));
                return o;
            }
            return v;
        }

        // On an included moving object: its include's placement (see
        // Rotation.Compose), and the angle unit its own file is in (radians
        // per unit) when that isn't the includer's (FileFormat reads its
        // angles in it).
        public const string IncludePlace = "include_place", IncludeRad = "include_rad";

        // The moving objects of a header's includes (and theirs), by kind,
        // each with its include's placement on it.
        private static Dictionary<string, List<object>> IncludedEventKinds(Dictionary<string, object> header, string path, IncludeReader read,
                                                                          List<string> chainOfFiles, double topScale,
                                                                          Dictionary<string, IncEvents> refs)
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
                    throw new FormatException(where + ": \"" + file + "\" isn't a world file");
                Dictionary<string, object> incOld;
                try { incOld = ToOldEvents(incRoot, full, read, new List<string>(chainOfFiles) { path }, topScale); }
                catch (FormatException e) { throw new FormatException("\"" + file + "\": " + e.Message, e); }
                var incHeader = (Dictionary<string, object>)incOld["header"];
                var own = (Dictionary<string, object>)incRoot["header"];
                var incNames = incOld.TryGetValue(EventNamesKey, out object nv) ? nv as List<object> : null;
                bool hasEvents = incNames != null && incNames.Count > 0;
                if (!HasEventKinds(incHeader) && !hasEvents) continue;
                // Placed as its still objects are (ToOldModel): scaled (its
                // unit in the includer's, and the include's scale), turned and
                // moved, its times in the includer's unit; EventFile applies it.
                double s = 1.0;
                if (inc.TryGetValue("scale", out object sv))
                {
                    if (!(sv is double sd) || !(sd > 0) || double.IsInfinity(sd)) throw new FormatException(where + ": \"scale\" must be a number above 0");
                    s = sd;
                }
                if (!HasUnits(own)) s /= UnityPerUnit(header, chainOfFiles.Count == 0, topScale);
                else if (chainOfFiles.Count > 0 && !HasUnits(header)) s *= MetresPer(own) * topScale;
                else s *= MetresPer(own) / MetresPer(header);
                double rad = AngleRad(header), incRad = AngleRad(own);
                double[] off = inc.TryGetValue("position", out object pv) ? Numbers(pv, 3) : new double[3];
                double[] turnE = inc.TryGetValue("rotation", out object rv) ? Numbers(rv, 3) : new double[3];
                if (off == null || turnE == null) throw new FormatException(where + ": \"position\" and \"rotation\" must be three numbers");
                turnE[2] = turnE[2] == 0.0 ? 0.0 : -turnE[2];   // (the file's turn about z, counterclockwise: see NegZ)
                double per = TimeNs(own) / TimeNs(header);
                double[] rot = Rotation.Matrix(turnE[0] * rad * 180.0 / Math.PI, -turnE[1] * rad * 180.0 / Math.PI, turnE[2] * rad * 180.0 / Math.PI);
                bool placed = s != 1.0 || per != 1.0 || off[0] != 0 || off[1] != 0 || off[2] != 0 || !Rotation.IsIdentity(rot);
                // (the include's name: tours name its objects "ALIAS/...")
                string alias = inc.TryGetValue("as", out object asv) && asv is string asn ? asn.Trim() : "";
                if (hasEvents && alias.Length > 0)
                {
                    var incEvents = (List<object>)incOld["events"];
                    refs[alias] = new IncEvents
                    {
                        events = incEvents.GetRange(0, Math.Min(incNames.Count, incEvents.Count)),
                        names = incNames, esc = EscapeRef(alias),
                        tags = incOld.TryGetValue(EventTagsKey, out object tgv) && tgv is List<object> tgl ? tgl : new List<object>(),
                        s = s, per = per, rad = rad, incRad = incRad, rot = rot, off = off, turn = ToUnity(turnE, rad), placed = placed,
                        energy = EnergyUnit(own),
                        playback = incHeader.TryGetValue("playback", out object ipb) ? ipb as Dictionary<string, object> : null,
                    };
                }
                foreach (var kv in incHeader)
                    if (kv.Value is List<object> l && EventKinds.Contains(kv.Key))
                    {
                        if (!kinds.TryGetValue(kv.Key, out List<object> have)) kinds[kv.Key] = have = new List<object>();
                        foreach (object x in l)
                            if (x is Dictionary<string, object> o)
                            {
                                o["include"] = o.TryGetValue("include", out object inner0) && inner0 is string i0 && i0.Length > 0
                                    ? EscapeRef(alias) + "/" + i0 : EscapeRef(alias);
                                if (incRad != rad && !o.ContainsKey(IncludeRad)) o[IncludeRad] = incRad;
                                if (placed) o[IncludePlace] = Rotation.Compose(per, s, rot, off,
                                    o.TryGetValue(IncludePlace, out object inner) ? inner as Dictionary<string, object> : null);
                            }
                        have.AddRange(l);
                    }
            }
            return kinds;
        }

        // An event's units and scale, as a header of its own ("units", with
        // each unit the event's, the events' defaults' or the file's, and
        // "scale" likewise); null when they are all the file's.
        private static Dictionary<string, object> EventUnitsHeader(Dictionary<string, object> header,
            Dictionary<string, object> defaultUnits, object defaultScale, Dictionary<string, object> e, string where)
        {
            Dictionary<string, object> own = null;
            if (e.TryGetValue("units", out object uv))
                own = uv as Dictionary<string, object>
                      ?? throw new FormatException(where + ": \"units\" must be an object, e.g. {\"length\": \"km\"}");
            object scaleValue = e.TryGetValue("scale", out object sv) ? sv : defaultScale;
            if (own == null && defaultUnits == null && scaleValue == null) return null;

            var fileUnits = header.TryGetValue("units", out object fu) ? fu as Dictionary<string, object> : null;
            var units = new Dictionary<string, object>();
            if (fileUnits != null) foreach (var kv in fileUnits) units[kv.Key] = kv.Value;
            if (defaultUnits != null) foreach (var kv in defaultUnits) units[kv.Key] = kv.Value;
            if (own != null) foreach (var kv in own) units[kv.Key] = kv.Value;
            foreach (var kv in units)
            {
                if (!(kv.Value is string))
                    throw new FormatException(where + ": units." + kv.Key + " must be a name, e.g. \"km\"");
                if (kv.Key != "length" && kv.Key != "time" && kv.Key != "energy" && kv.Key != "angle")
                    throw new FormatException(where + ": unknown unit \"" + kv.Key + "\"");
            }
            double scale = HeaderScale(header);
            if (scaleValue != null)
            {
                if (!(scaleValue is double d) || !(d > 0) || double.IsInfinity(d))
                    throw new FormatException(where + ": \"scale\" must be a number above 0");
                scale = d;
            }

            bool same = scale == HeaderScale(header) && (fileUnits?.Count ?? 0) == units.Count;
            if (same)
                foreach (var kv in units)
                    if (!(fileUnits.TryGetValue(kv.Key, out object f) && f as string == kv.Value as string)) { same = false; break; }
            if (same) return null;
            return new Dictionary<string, object> { { "units", units }, { "scale", scale } };
        }

        private static double TimeNs(Dictionary<string, object> header)
        {
            string time = header.TryGetValue("units", out object u) && u is Dictionary<string, object> units &&
                          units.TryGetValue("time", out object t) && t is string ts ? ts : "ns";
            EventHeaderMath.TryTimeUnitToNs(time, out double n);   // (one VIRTUE doesn't know: seconds)
            return n;
        }

        public static string DefaultModelName(string file)
        {
            string name = file.Replace('\\', '/');
            int slash = name.LastIndexOf('/');
            if (slash >= 0) name = name.Substring(slash + 1);
            if (name.EndsWith(".vworld.json", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 12);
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
            EventHeaderMath.TryTimeUnitToNs(time, out double ns);
            return EventHeaderMath.SpeedOfLightMPerUnit(ns) / EventHeaderMath.LengthUnitToScale(length);
        }

#if VIRTUE_DEV
        private static readonly Dictionary<string, long> devTicks = new Dictionary<string, long>();
        private static readonly Dictionary<string, int> devCounts = new Dictionary<string, int>();

        // Time spent per kind in EventLeaf since the last call (the rest of the
        // translation is resolving collections). Locked: a tour reads its
        // static and animated objects on two threads at once.
        public static string DevReport()
        {
            var sb = new StringBuilder();
            lock (devTicks)
            {
                foreach (var kv in devTicks)
                    sb.Append(kv.Key).Append(' ').Append(devCounts[kv.Key]).Append(": ")
                      .Append((kv.Value / (double)System.Diagnostics.Stopwatch.Frequency).ToString("0.00", CultureInfo.InvariantCulture)).Append(" s; ");
                devTicks.Clear(); devCounts.Clear();
            }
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
        // tops: the file's top-level objects, marked as such with their place
        // in the list (tours name them apart, and by number: EventLabels).
        private static bool Kinds(List<object> objs, Resolver resolver, Context cx, string where, Dictionary<string, object> owner,
                                  bool still = true, bool tops = false)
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
                long spent = System.Diagnostics.Stopwatch.GetTimestamp() - t0;
                lock (devTicks)
                {
                    devTicks.TryGetValue(kind, out long acc);
                    devTicks[kind] = acc + spent;
                    devCounts.TryGetValue(kind, out int cnt);
                    devCounts[kind] = cnt + 1;
                }
#else
                string kind = EventLeaf(leaf, cx, where, out Dictionary<string, object> old);
#endif
                if (tops) { old["top"] = true; old["list_position"] = (double)leaf.top; }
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
            { "segment", "profile", "vertices", "sides", "thickness", "interp" };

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

        [ThreadStatic] private static List<string> lastEventTags;
        [ThreadStatic] private static List<object> lastEventTagObjects;

        // One leaf as an object of the loader's kind; returns the kind.
        private static string EventLeaf(Leaf leaf, Context cx, string where, out Dictionary<string, object> o)
        {
            // (the leaf's own resolved fields become the object: no copy)
            o = leaf.fields;
            // (its tags: what tour stops name it by; one list for leaves sharing theirs)
            if (leaf.tags != null && leaf.tags.Count > 0)
            {
                if (!ReferenceEquals(leaf.tags, lastEventTags)) { lastEventTags = leaf.tags; lastEventTagObjects = leaf.tags.ConvertAll(x => (object)x); }
                o["tags"] = lastEventTagObjects;
            }
            // (draw_order kept: EventObject.draw_order; fixed at load, a formula worked out once)
            if (o.TryGetValue("draw_order", out object dro) && !(dro is double))
                o["draw_order"] = Fixed(dro, cx, leaf.parameters, "draw_order", where);
            leaf.fields.TryGetValue("time", out object time);
            bool usesTime = false;
            Dictionary<string, object> ps = leaf.parameters;
            string kind;
            switch (leaf.type.Trim().ToLowerInvariant())
            {
                case "spheroid":
                {
                    bool keyed = leaf.position is Dictionary<string, object>;
                    object szv = o.TryGetValue("size", out object sz0) ? cx.Array(sz0, 0, "size", where) : null;
                    o.TryGetValue("glow", out object g0);
                    bool glows = g0 is bool gb ? gb : g0 is double gd ? gd >= 0 : g0 != null;
                    // (keyframes for the whole size: [t, s] keys are round, [t, x, y, z] stretched)
                    int sizeKeys = szv is Dictionary<string, object> skd ? KeyWidth(skd, where + ", size") : 0;
                    // (a glow is drawn facing the camera: turning a round one changes nothing)
                    bool stretched = szv != null && ((szv is List<object> szl && szl.Count != 1) || sizeKeys == 3 ||
                                                     (leaf.rotation != null && !glows));
                    if (stretched)
                    {
                        // (stretched or turned: a sphere's mesh scaled by its three sizes,
                        // or a glow shaped to that spheroid's outline, turned as a
                        // hexahedron is; position, size and rotation may be formulas
                        // of t or keyframes, each set again only while it changes)
                        kind = "hexahedrons";
                        object three;
                        if (sizeKeys == 3) three = szv;
                        else if (sizeKeys == 1) three = WidenKeys((Dictionary<string, object>)szv);
                        else if (sizeKeys > 0) throw new FormatException(where + ": size keys must be [t, size] or [t, x, y, z]");
                        else
                        {
                            List<object> sl = szv as List<object>;
                            if (sl != null && sl.Count == 1) sl = new List<object> { sl[0], sl[0], sl[0] };
                            else if (sl == null) sl = new List<object> { szv, szv, szv };
                            if (sl.Count != 3)
                                throw new FormatException(where + ": a spheroid's \"size\" must be one number or [x, y, z]");
                            three = sl;
                        }
                        o.Remove("size");
                        o["spheroid_size"] = Inline(three, cx, ref usesTime);
                        o["position"] = leaf.position != null ? Inline(leaf.position, cx, ref usesTime) : new List<object> { 0.0, 0.0, 0.0 };
                        if (leaf.rotation != null) o["rotation"] = Inline(leaf.rotation, cx, ref usesTime);
                        break;
                    }
                    // (keys, like formulas, hold their end values: when the
                    // object shows is its time alone -- a particle over its
                    // time, else a hit, shown throughout; Sean 2026-12-27)
                    if (time is List<object>)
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
                    // (a triangle: a hexahedron drawn as its one face, Make)
                    if (leaf.triangle) o["triangle"] = true;
                    if (leaf.image != null) o["image"] = leaf.image;
                    if (!VerticesChange(leaf, cx))
                    {
                        kind = "hexahedrons";
                        o["vertices"] = Vertices(leaf, cx, where);
                        if (leaf.rotation != null) o["rotation"] = Inline(leaf.rotation, cx, ref usesTime);
                        break;
                    }
                    // (a box whose size changes: a block, or a cluster's bar)
                    var vs = (List<object>)leaf.fields["vertices"];
                    bool face = leaf.triangle || leaf.image != null;
                    string[] box = face ? null : BoxSizes(vs, false), bar = box == null && !face ? BoxSizes(vs, true) : null;
                    if (box != null)
                    {
                        kind = "blocks";
                        o["size"] = Inline(new List<object> { box[0], box[1], box[2] }, cx, ref usesTime);
                        if (leaf.rotation != null) o["rotation"] = Inline(leaf.rotation, cx, ref usesTime);
                    }
                    else if (bar != null && bar[0] == bar[1])
                    {
                        // (a bar from its position along its own z, turned by its
                        // rotation: placed exactly as the hexahedron would be)
                        kind = "clusters";
                        if (!o.ContainsKey("position")) o["position"] = new List<object> { 0.0, 0.0, 0.0 };
                        o["granularity"] = Inline(bar[0], cx, ref usesTime);
                        o["length"] = Inline(bar[2], cx, ref usesTime);
                        if (leaf.rotation != null) o["rotation"] = Inline(leaf.rotation, cx, ref usesTime);
                    }
                    else
                    {
                        // (any other shape: its 24 numbers, the mesh's corners set each frame)
                        kind = "hexahedrons";
                        if (vs.Count != 8) throw new FormatException(where + ": a hexahedron needs 8 \"vertices\"");
                        var flat = new List<object>(24);
                        foreach (object v in vs)
                        {
                            if (!(v is List<object> pt) || pt.Count != 3) throw new FormatException(where + ": each vertex must be [x, y, z]");
                            foreach (object x in pt) flat.Add(Inline(x, cx, ref usesTime));
                        }
                        o.Remove("vertices");
                        o["corners"] = flat;
                        if (leaf.rotation != null) o["rotation"] = Inline(leaf.rotation, cx, ref usesTime);
                    }
                    break;
                case "tube":
                    // (a jet's length, angle and direction are worked out from
                    // its profile and rotation as formula text: keys in those
                    // go in as the formulas they are, so a keyed jet is a jet)
                    if (leaf.fields.TryGetValue("profile", out object jp) && HasKeys(jp)) o["profile"] = KeysAsText(jp);
                    if (HasKeys(leaf.rotation)) leaf.rotation = KeysAsText(leaf.rotation);
                    if (IsJet(leaf))
                    {
                        kind = "jets";
                        Jet(leaf, o, cx, where, ref usesTime);
                    }
                    else
                    {
                        // (any other profile, or an arc: a hexahedron's mesh made
                        // from its profile, rebuilt when that or its arc changes)
                        kind = "hexahedrons";
                        EventTube(leaf, o, cx, where, ref usesTime);
                    }
                    break;
                case "curve":
                {
                    bool inS = UsesName(Inline(leaf.position, cx, ref usesTime), "s");
                    if (inS)
                    {
                        kind = "lines";
                        // (a collection member that moves: its own curve, the
                        // same text in every object, and its object's step)
                        object own = null;
                        object[] ends = null;
                        bool moves = false;
                        if (leaf.step != null && leaf.sharedPosition != null &&
                            UsesName(Inline(leaf.sharedPosition, cx, ref usesTime), "s"))
                        {
                            ends = CurveAt(leaf, cx, where, true, new[] { 0.0, 1.0 }, out moves, leaf.sharedPosition);
                            if (moves) own = leaf.sharedPosition;
                        }
                        if (own == null) ends = CurveAt(leaf, cx, where, true, new[] { 0.0, 1.0 }, out moves);
                        else o[FileFormat.PathOffset] = leaf.step;
                        o["start"] = ends[0];
                        o["end"] = ends[1];
                        // (a bent one: its points between, which FileFormat makes a moving line's)
                        // (straight for certain: a + b*s in each of x, y and z -- the
                        // ends are enough, without trying it at many points)
                        int n = Straight(own ?? leaf.position, cx) ? 1 : PieceCount(leaf, cx, where, CurveShapes(leaf, cx, where, moves, time, own));
                        if (n > 1)
                        {
                            var at = new double[n - 1];
                            for (int i = 1; i < n; i++) at[i - 1] = i / (double)n;
                            o["middle"] = new List<object>(CurveAt(leaf, cx, where, true, at, out _, own));
                        }
                        if (leaf.fields.TryGetValue("thickness", out object th)) o["thickness"] = Inline(th, cx, ref usesTime);
                    }
                    else
                    {
                        kind = "tracks";
                        o["path"] = PathOf(leaf.position, cx, ref usesTime);
                        if (leaf.fields.TryGetValue("thickness", out object th)) o["width"] = Inline(th, cx, ref usesTime);
                        if (leaf.fields.TryGetValue("segment", out object sg)) o["segment"] = Fixed(sg, cx, leaf.parameters, "segment", where);
                    }
                    break;
                }
                case "model":
                    throw new FormatException(where + ": a 3D model is static: it can't have a \"time\", keyframes or formulas of t");
                default:
                    throw new FormatException(where + ": type \"" + leaf.type + "\" isn't drawn in events");
            }
            if (o.TryGetValue("color", out object col))
            {
                col = cx.Array(col, 4, "color", where);
                if (col is List<object>) o["color"] = Inline(col, cx, ref usesTime);
            }
            if (o.TryGetValue("glow", out object gl) && gl is string) o["glow"] = Inline(gl, cx, ref usesTime);
            // (its tag's place from its position: numbers, formulas of t or
            // keys, whole or per axis; EventObject.name_position)
            if (o.TryGetValue("name_position", out object np))
            {
                np = cx.Array(np, 3, "name_position", where);
                if (!(np is List<object> npl && npl.Count == 3) && !(np is Dictionary<string, object> npd && npd.ContainsKey("keys")))
                    throw new FormatException(where + ": \"name_position\" must be [x, y, z] (numbers, formulas or keys) or keys");
                // (in the object's own frame: a kind that keeps no rotation --
                // a round glow, a curve -- has it turned here; the others' turn
                // with the object, EventNameTags)
                if (leaf.rotation != null && !o.ContainsKey("rotation")) np = TurnedBy(np, leaf.rotation, cx.rad, where);
                o["name_position"] = Inline(np, cx, ref usesTime);
            }
            // fields of the new format the loader's kinds don't take (those it does were set above)
            foreach (string k in EventDrop)
            {
                if ((k == "thickness" && kind == "lines") || (k == "segment" && kind == "tracks") ||
                    (k == "vertices" && kind == "hexahedrons") || (k == "sides" && (o.ContainsKey("profile_zr") || kind == "jets"))) continue;
                o.Remove(k);
            }
            if (usesTime || (ps != null && ps.ContainsKey("__t0"))) ps = WithTimes(ps, o.TryGetValue("time", out object tt) ? tt : null);
            if (ps != null && ps.Count > 0) o["params"] = ps;
            return kind;
        }

        // How many values each key has after its time.
        private static int KeyWidth(Dictionary<string, object> keyed, string where)
        {
            if (!(keyed.TryGetValue("keys", out object kv) && kv is List<object> keys && keys.Count > 0 && keys[0] is List<object> row && row.Count >= 2))
                throw new FormatException(where + ": \"keys\" must be a list of [t, values...]");
            return row.Count - 1;
        }

        // [t, s] keys as [t, s, s, s].
        private static Dictionary<string, object> WidenKeys(Dictionary<string, object> keyed)
        {
            var rows = ((List<object>)keyed["keys"]).ConvertAll(r =>
                r is List<object> row && row.Count == 2 ? (object)new List<object> { row[0], row[1], row[1], row[1] } : r);
            return new Dictionary<string, object>(keyed) { ["keys"] = rows };
        }

        private static bool HasKeys(object v)
        {
            if (v is Dictionary<string, object> d) return d.ContainsKey("keys");
            if (v is List<object> l) foreach (object x in l) if (HasKeys(x)) return true;
            return false;
        }

        // Keyframes as the formula of t they are (Keyframes' curves exactly:
        // the first value plus each interval's rise so far, its s held within
        // 0 to 1, so the end values hold outside the keys), for fields worked
        // out from others as formula text (a jet's length, angle and
        // direction): one formula per value, a list when there are several.
        private static object KeysAsText(object v)
        {
            if (v is List<object> l)
            {
                if (!HasKeys(l)) return l;
                return l.ConvertAll(KeysAsText);
            }
            if (!(v is Dictionary<string, object> d) || !(d.TryGetValue("keys", out object kv) && kv is List<object> rows) || rows.Count == 0)
                return v;
            bool linear = d.TryGetValue("interp", out object iv) && iv as string == "linear";
            int n = rows.Count, w = rows[0] is List<object> r0 ? r0.Count - 1 : 0;
            var t = new double[n];
            var p = new double[w, n];
            for (int i = 0; i < n; i++)
            {
                if (!(rows[i] is List<object> row) || row.Count != w + 1)
                    return v;   // (its error comes as Keyframes reads it)
                for (int c = 0; c <= w; c++)
                {
                    if (!(row[c] is double x)) return v;
                    if (c == 0) t[i] = x; else p[c - 1, i] = x;
                }
            }
            string N(double x) => "(" + x.ToString("R", CultureInfo.InvariantCulture) + ")";
            var texts = new List<object>(w);
            for (int c = 0; c < w; c++)
            {
                var m = new double[n];
                if (!linear && n >= 2)
                {
                    m[0] = (p[c, 1] - p[c, 0]) / (t[1] - t[0]);
                    m[n - 1] = (p[c, n - 1] - p[c, n - 2]) / (t[n - 1] - t[n - 2]);
                    for (int i = 1; i < n - 1; i++) m[i] = (p[c, i + 1] - p[c, i - 1]) / (t[i + 1] - t[i - 1]);
                }
                var sb = new System.Text.StringBuilder(N(p[c, 0]));
                for (int i = 0; i + 1 < n; i++)
                {
                    double h = t[i + 1] - t[i], rise = p[c, i + 1] - p[c, i];
                    string s = "min(1,max(0,(t-" + N(t[i]) + ")/" + N(h) + "))";
                    if (linear) { sb.Append("+").Append(s).Append("*").Append(N(rise)); continue; }
                    string s2 = s + "*" + s, s3 = s2 + "*" + s;
                    sb.Append("+(3*").Append(s2).Append("-2*").Append(s3).Append(")*").Append(N(rise))
                      .Append("+(").Append(s3).Append("-2*").Append(s2).Append("+").Append(s).Append(")*").Append(N(h * m[i]))
                      .Append("+(").Append(s3).Append("-").Append(s2).Append(")*").Append(N(h * m[i + 1]));
                }
                texts.Add(sb.ToString());
            }
            return w == 1 ? texts[0] : texts;
        }

        // Whether an event tube is read as a jet: a cone's profile
        // [[0, 0], [L, r], [L, 0]] (the same L twice) and no arc. Any other
        // profile is a tube (EventTube).
        private static bool IsJet(Leaf leaf) =>
            !(leaf.fields.TryGetValue("arc", out object av) && av != null) &&
            leaf.fields.TryGetValue("profile", out object pv) && pv is List<object> prof && prof.Count == 3 &&
            prof[0] is List<object> p0 && p0.Count == 2 && Zero(p0[0]) && Zero(p0[1]) &&
            prof[1] is List<object> tip && tip.Count == 2 &&
            prof[2] is List<object> p2 && p2.Count == 2 && Zero(p2[1]) && Same(p2[0], tip[0]);

        private static bool Zero(object v) => v is double d && d == 0.0;
        private static bool Same(object a, object b) =>
            a is double da ? b is double db && da == db : a is string sa && b is string sb && sa.Trim() == sb.Trim();

        // An event tube of any profile and arc: "profile_zr" (z, r pairs),
        // "arc" ([start, end] in radians; numbers, or formulas of t that give
        // the file's angle unit -- FileFormat's "arc" formulas are scaled) and
        // "sides" (fixed at load), placed by position and rotation as a
        // hexahedron is.
        private static void EventTube(Leaf leaf, Dictionary<string, object> o, Context cx, string where, ref bool usesTime)
        {
            if (!(leaf.fields.TryGetValue("profile", out object pv) && pv is List<object> prof))
                throw new FormatException(where + ": a tube needs a \"profile\": a list of [z, r] points");
            if (prof.Count < 3) throw new FormatException(where + ": a tube's profile needs 3 or more [z, r] points");
            Dictionary<string, double> k = null;
            var zr = new List<object>(prof.Count * 2);
            for (int i = 0; i < prof.Count; i++)
            {
                if (!(prof[i] is List<object> pt) || pt.Count != 2) throw new FormatException(where + ": each profile point must be [z, r]");
                foreach (object x in pt)
                {
                    object y = Inline(x, cx, ref usesTime);
                    if (y is string ys && !Uses(ys, "t"))
                        y = Evaluate(y, k ??= cx.Constants(leaf.parameters, where), where);
                    zr.Add(y);
                }
                if (zr[zr.Count - 1] is double r && !(r >= 0))
                    throw new FormatException(where + ": a tube's profile can't have r below 0 (point " + (i + 1) + ")");
            }
            o["profile_zr"] = zr;
            // (the whole arc keyed, {"keys": [[t, start, end], ...]}, in the
            // file's angle unit as its formulas are)
            leaf.fields.TryGetValue("arc", out object av0);
            if (av0 is Dictionary<string, object> akd && akd.ContainsKey("keys")) o["arc"] = akd;
            else if (leaf.fields.TryGetValue("arc", out object av) && av != null)
            {
                if (!(av is List<object> al) || al.Count != 2) throw new FormatException(where + ": a tube's \"arc\" must be [start, end]");
                var arc = new List<object>(2);
                foreach (object x in al)
                {
                    object y = Inline(x, cx, ref usesTime);
                    if (y is string ys && !Uses(ys, "t"))
                        y = Evaluate(y, k ??= cx.Constants(leaf.parameters, where), where);
                    arc.Add(y is double d ? d * cx.rad : y);
                }
                o["arc"] = arc;
            }
            int sides = Sides(leaf, cx, where);
            o["sides"] = (double)sides;
            if (leaf.position != null) o["position"] = Inline(leaf.position, cx, ref usesTime);
            if (leaf.rotation != null) o["rotation"] = Inline(leaf.rotation, cx, ref usesTime);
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
            int sides = Sides(leaf, cx, where);
            o["sides"] = (double)sides;
            if (leaf.position != null) o["position"] = Inline(leaf.position, cx, ref usesTime);
        }
    }
}
