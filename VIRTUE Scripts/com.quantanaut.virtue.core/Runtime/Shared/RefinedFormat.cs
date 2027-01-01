using System;
using System.Collections.Generic;
using System.Text;

namespace VirtueCore.Shared
{
    // The refined 4.0.0 layout (Sean 2027-01-01; the Mac's spec, "Flat file,
    // scene units, screen objects" and after) read as the layout the rest of
    // SceneFormat takes, as the merged names are (SceneFormat.InternalNames:
    // the tree here already says "events", "event", "type": "events"):
    //   - top-level "defaults" -> library.defaults; the scenes entry's units
    //     and scale -> an entry with neither type nor tags (the file's)
    //   - "library" {"functions", "types", "tag_aliases"} on a scene or an
    //     object -> its "functions"; tag aliases written out in its tag
    //     expressions (show, references); types stay in the library for the
    //     resolver (SceneFormat.Library, fields and members)
    //   - screen objects (those with an "anchor") -> "hud" items
    //   - a text child with "line": true -> its parent's label ("text")
    //   - "clock" -> time_before / time_after / speed (clock defaults entries
    //     {"type": "clock", "tags"} filling clocks by their tags)
    //   - "camera": {..., "transition": {"clock", "position", "focus"}} ->
    //     "transition": {"camera": {"time", "position", "focus"}} (no end,
    //     or no transition: an instant switch)
    //   - "show": a tag expression -> "override": hide all, show those it
    //     picks, and force on the labels it picks by their own tags
    // A file is refined when its "defaults" are at the top, or its library
    // has none of the older fields; older files read as they always have.
    public static class RefinedFormat
    {
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Dictionary<string, object>, object> refined =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Dictionary<string, object>, object>();

        // Whether a root was read as refined (Normalize).
        public static bool Is(Dictionary<string, object> root) => root != null && refined.TryGetValue(root, out _);

        // Files whose scenes all show everything but the shapes' edges (the
        // scenes entry's "show", e.g. "**/* && !**/Wireframe", and no scene
        // with another): the same picture without the work -- read as a
        // file without a show whose shapes have no edges, its includes'
        // too, so no edge is built only to be left out.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Dictionary<string, object>, object> edgesOff =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Dictionary<string, object>, object>();

        public static bool EdgesOff(Dictionary<string, object> root) => root != null && edgesOff.TryGetValue(root, out _);

        // Whether a show picks every object and screen object, no label,
        // and leaves out only edges (the tag "Wireframe", at any depth).
        public static bool EdgesOffShow(string show, Dictionary<string, object> aliases = null)
        {
            if (string.IsNullOrWhiteSpace(show)) return false;
            List<string> post;
            try { post = Expand(TagExpression.Parse(show, "show"), aliases, "show", new List<string>()); }
            catch (FormatException) { return false; }
            bool other = false;
            bool Value(bool edge) => TagExpression.Eval(post.ToArray(), a =>
            {
                if (a == "*" || a == "**/*") return true;
                string t = a.StartsWith("**/", StringComparison.Ordinal) ? a.Substring(3) : a;
                if (string.Equals(t, WireTag, StringComparison.OrdinalIgnoreCase)) return edge;
                other = true;
                return false;
            }, (a, b) => a && b, (a, b) => a || b, a => !a, false);
            bool whole = Value(false), edges = Value(true);
            return !other && whole && !edges;
        }

        // Whether a refined file's scenes all show everything but edges:
        // that show in its scenes entry, and no other pick in it.
        private static bool ShowsAllButEdges(Dictionary<string, object> root, List<object> defs, Dictionary<string, object> scenesEntry, Dictionary<string, object> aliases)
        {
            if (scenesEntry == null || !(scenesEntry.TryGetValue("show", out object sv) && sv is string show && EdgesOffShow(show, aliases))) return false;
            foreach (object x in defs)
                if (x is Dictionary<string, object> e && e != scenesEntry && e.TryGetValue("type", out object t) && t as string == "events" &&
                    e.ContainsKey("show")) return false;
            if (root.TryGetValue("events", out object ev) && ev is List<object> scenes)
                foreach (object x in scenes)
                {
                    if (!(x is Dictionary<string, object> s)) continue;
                    if (s.TryGetValue("show", out object ss) && !(ss is string own && EdgesOffShow(own, aliases))) return false;
                }
            return true;
        }

        // A tag no object or label has (a wildcard in a label pick: labels
        // are picked only by their own tags).
        private const string NoTag = "\u0002none";

        public static bool Detect(Dictionary<string, object> root)
        {
            if (root == null) return false;
            if (root.ContainsKey("defaults")) return true;
            if (root.TryGetValue("library", out object l) && l is Dictionary<string, object> lib)
            {
                if (lib.ContainsKey("defaults") || lib.ContainsKey("collections") || lib.ContainsKey("params")) return false;
                if (lib.ContainsKey("types") || lib.ContainsKey("tag_aliases")) return true;
            }
            // (no defaults anywhere: by what its scenes use)
            if (root.TryGetValue("events", out object ev) && ev is List<object> scenes)
                foreach (object x in scenes)
                    if (x is Dictionary<string, object> s && (s.ContainsKey("clock") || s.ContainsKey("show") || s.ContainsKey("library")))
                        return true;
            return false;
        }

        public static void Normalize(Dictionary<string, object> root)
        {
            if (!Detect(root)) return;
            refined.Add(root, root);
            Dictionary<string, object> lib;
            if (root.TryGetValue("library", out object lv))
                lib = lv as Dictionary<string, object> ?? throw new FormatException("\"library\" must be an object: {\"functions\", \"types\", \"tag_aliases\"}");
            else lib = (Dictionary<string, object>)(root["library"] = new Dictionary<string, object>());
            CheckLibrary(lib, "library");
            Dictionary<string, object> aliases = TakeAliases(lib, "library");
            // (the file's functions and types, over the shapes file's types)
            if (lib.TryGetValue("functions", out object ff0)) Flatten(ff0, "library");
            // (the shapes file's functions, outside the file's own: those
            // the file doesn't name itself)
            Dictionary<string, object> shared = ShapesFile.Functions;
            if (shared != null && (ff0 == null || ff0 is Dictionary<string, object>))
            {
                var mine = ff0 as Dictionary<string, object>;
                var names = new HashSet<string>(StringComparer.Ordinal);
                if (mine != null) foreach (string k in mine.Keys) names.Add(FunctionName(k));
                foreach (var kv in shared)
                    if (!names.Contains(FunctionName(kv.Key)))
                    {
                        if (mine == null) lib["functions"] = mine = new Dictionary<string, object>();
                        mine[kv.Key] = Copy(kv.Value);
                    }
            }
            FormulaTree.Scope fileScope = FormulaTree.Functions(lib.TryGetValue("functions", out object ff) ? ff : null, null, "library");
            Dictionary<string, object> userTypes = null;
            if (lib.TryGetValue("types", out object tyv))
            {
                userTypes = tyv as Dictionary<string, object> ?? throw new FormatException("library: \"types\" must be an object of \"name\": {\"fields\", \"objects\"}");
                lib.Remove("types");
                foreach (string name in userTypes.Keys)
                    if (BuiltIn.Contains(name) || name == "clock" || name == "events" || name == "scenes")
                        throw new FormatException("library.types: a type can't be named \"" + name + "\" (a built-in type's name)");
            }
            var ex = new Expander { lib = lib, fileTypes = new Types(userTypes, new Types(ShapesFile.Types, null) { shapes = true }) };
            // (defaults at the top; the library's own place for them)
            if (root.TryGetValue("defaults", out object dv))
            {
                root.Remove("defaults");
                lib["defaults"] = dv as List<object> ?? throw new FormatException("\"defaults\" must be a list of entries");
            }
            var defs = lib.TryGetValue("defaults", out object dl) ? dl as List<object> : null;
            ex.entries = defs;
            // (clock defaults entries, taken out: clocks are filled here)
            var clockDefs = new List<Dictionary<string, object>>();
            Dictionary<string, object> scenesEntry = null;
            if (defs != null)
                for (int i = 0; i < defs.Count; i++)
                {
                    if (!(defs[i] is Dictionary<string, object> e)) continue;
                    string type = e.TryGetValue("type", out object tv) ? tv as string : null;
                    if (type == "clock") { clockDefs.Add(e); defs.RemoveAt(i--); continue; }
                    if (type == "events" && !e.ContainsKey("tags")) scenesEntry = e;
                    // (an entry's library: functions for the objects it
                    // matches, combined with theirs name by name)
                    if (e.ContainsKey("functions")) throw new FormatException("defaults " + i + ": an entry's functions go in its \"library\": {\"functions\": {...}}");
                    if (e.TryGetValue("library", out object elv))
                    {
                        var elib = elv as Dictionary<string, object> ?? throw new FormatException("defaults " + i + ": \"library\" must be an object");
                        CheckLibrary(elib, "defaults " + i + ", library");
                        if (elib.ContainsKey("types") || elib.ContainsKey("tag_aliases"))
                            throw new FormatException("defaults " + i + ": an entry's library holds \"functions\" only");
                        e.Remove("library");
                        if (elib.TryGetValue("functions", out object ef)) { Flatten(ef, "defaults " + i + ", library"); e["functions"] = ef; }
                    }
                }
            // (the scenes entry: units and scale are the file's; its clock,
            // camera and show every scene's)
            // (a file that only leaves out edges: no show, no edges)
            bool noEdges = defs != null && ShowsAllButEdges(root, defs, scenesEntry, aliases);
            if (noEdges)
            {
                edgesOff.Add(root, root);
                ex.noEdges = true;
                scenesEntry.Remove("show");
                if (root.TryGetValue("events", out object pev) && pev is List<object> pscenes)
                    foreach (object x in pscenes) if (x is Dictionary<string, object> ps) ps.Remove("show");
            }
            Dictionary<string, object> scenesClock = null, scenesTransition = null, scenesFilled = null;
            // (its show, which a scene without one goes by, and the scenes
            // entries' screen objects, which each scene's show picks from)
            List<string> scenesShow = null;
            var defaultScreen = new List<(string mark, List<string> tags)>();
            if (scenesEntry != null)
            {
                var units = new Dictionary<string, object>();
                foreach (string k in new[] { "units", "scale" })
                    if (scenesEntry.TryGetValue(k, out object uv)) { units[k] = uv; scenesEntry.Remove(k); }
                if (units.Count > 0) defs.Insert(0, units);
                if (scenesEntry.TryGetValue("clock", out object cv)) { scenesClock = ClockField(cv, "defaults (scenes), clock"); scenesEntry.Remove("clock"); }
                scenesTransition = TakeTransition(scenesEntry, "defaults (scenes)");
                scenesShow = ShowToOverride(scenesEntry, aliases, "defaults (scenes)");
                Objects(scenesEntry, "defaults (scenes)", fileScope, ex);
                MarkScreen(scenesEntry, defaultScreen, "defaults (scenes)");
                if (scenesClock != null)
                {
                    scenesFilled = FillClock(scenesClock, null, clockDefs, "defaults (scenes), clock");
                    Playback(scenesEntry, scenesFilled, "defaults (scenes)");
                }
                if (scenesTransition != null)
                {
                    object t = TransitionOf(scenesTransition, clockDefs, "defaults (scenes), camera.transition");
                    if (t != null) scenesEntry["transition"] = t;
                }
            }
            if (defs != null)
                for (int i = 0; i < defs.Count; i++)
                    if (defs[i] is Dictionary<string, object> e && e != scenesEntry && e.TryGetValue("type", out object tv) && tv as string == "events")
                    {
                        // (a tagged scenes entry: its objects, camera and show)
                        string where = "defaults " + i + " (scenes)";
                        if (e.ContainsKey("clock")) throw new FormatException(where + ": a scenes entry with tags gives no clock (clocks take defaults entries of their own: {\"type\": \"clock\", \"tags\": ...})");
                        Dictionary<string, object> tr = TakeTransition(e, where);
                        if (tr != null) { object t = TransitionOf(tr, clockDefs, where + ", camera.transition"); if (t != null) e["transition"] = t; }
                        ShowToOverride(e, aliases, where);
                        Objects(e, where, fileScope, ex);
                        MarkScreen(e, defaultScreen, where);
                    }
            // (the scenes)
            if (root.TryGetValue("events", out object ev) && ev is List<object> scenes)
                for (int i = 0; i < scenes.Count; i++)
                {
                    if (!(scenes[i] is Dictionary<string, object> s)) continue;
                    string where = "scene " + i;
                    Dictionary<string, object> sceneAliases = aliases;
                    if (s.TryGetValue("library", out object sl))
                    {
                        var slib = sl as Dictionary<string, object> ?? throw new FormatException(where + ": \"library\" must be an object");
                        CheckLibrary(slib, where + ", library");
                        if (slib.ContainsKey("types")) throw new FormatException(where + ": a scene's library \"types\" aren't read yet (give them in the file's library)");
                        sceneAliases = Overlay(aliases, TakeAliases(slib, where + ", library"));
                        if (slib.TryGetValue("functions", out object sf)) { Flatten(sf, where + ", library"); s["functions"] = sf; }
                        s.Remove("library");
                    }
                    bool reference = s.ContainsKey("event");
                    Dictionary<string, object> clock = s.TryGetValue("clock", out object sc) ? ClockField(sc, where + ", clock") : null;
                    s.Remove("clock");
                    // (a scene's clock, filled by the scenes entry's and the
                    // clock defaults; a reference's own clock only, whose
                    // fields win over the referenced scene's)
                    // (a scene without a clock has an empty, untagged one)
                    if (clock != null || !reference)
                    {
                        var filled = reference ? FillClock(clock, null, new List<Dictionary<string, object>>(), where + ", clock")
                                               : FillClock(clock, scenesClock, clockDefs, where + ", clock");
                        // (what the scenes entry gives every scene is the
                        // file's already: only what differs is the scene's)
                        if (!reference && scenesFilled != null)
                            foreach (var kv in scenesFilled)
                                if ((clock == null || !clock.ContainsKey(kv.Key)) && filled.TryGetValue(kv.Key, out object same) && Equals(same, kv.Value))
                                    filled.Remove(kv.Key);
                        if (filled.Count > 0) Playback(s, filled, where, false);
                    }
                    // (its own transition replaces the scenes entry's; one
                    // that switches at once, {} too, turns it off: null, as
                    // SceneFormat.SceneView reads it)
                    Dictionary<string, object> tr = TakeTransition(s, where);
                    if (tr != null) s["transition"] = TransitionOf(tr, clockDefs, where + ", camera.transition");
                    if (s.TryGetValue("event", out object target) && target is string ts && sceneAliases != null)
                        s["event"] = ExpandAliases(ts, sceneAliases, where + ", scene");
                    List<string> show = ShowToOverride(s, sceneAliases, where) ?? scenesShow;
                    Objects(s, where, s.TryGetValue("functions", out object sfn) ? FormulaTree.Functions(sfn, fileScope, where + ", library") : fileScope, ex);
                    ShowScreen(s, show, defaultScreen, where);
                    // (a reference: the screen objects its scene brings are
                    // picked the same way, where the reference is read)
                    if (reference && show != null) s[SceneFormat.RefShowKey] = show.ConvertAll(x => (object)x);
                }
            // (edges: the entries' "wireframe" as the app's own shapes take
            // it, "wire" 1 or -1, which reaches a shape by its own tags and
            // those of the groups it is in; last, for a shape nothing gives
            // it to, the type's own: none, white)
            if (defs == null) lib["defaults"] = defs = new List<object>();
            foreach (object x in defs)
            {
                if (!(x is Dictionary<string, object> e)) continue;
                string w = "defaults";
                if (e.TryGetValue("wireframe", out object wf))
                {
                    e.Remove("wireframe");
                    if (wf != null) e["wire"] = Expander.Switch(wf, fileScope, w) && !noEdges ? 1.0 : -1.0;
                }
                if (e.TryGetValue("wire_color", out object wc))
                {
                    List<object> rgba = Expander.Rgba(wc, w + ", wire_color");
                    if (rgba != null) e["wire_color"] = rgba; else e.Remove("wire_color");
                }
            }
            foreach (string shape in Native)
                defs.Add(new Dictionary<string, object> { ["type"] = shape, ["wire"] = -1.0 });
        }

        private static readonly HashSet<string> LibraryKeys = new HashSet<string> { "functions", "types", "tag_aliases" };

        private static void CheckLibrary(Dictionary<string, object> lib, string where)
        {
            foreach (string k in lib.Keys)
                if (!LibraryKeys.Contains(k))
                    throw new FormatException(where + ": unknown field \"" + k + "\" (a library holds \"functions\", \"types\" and \"tag_aliases\"" +
                                              (k == "defaults" ? "; defaults go at the top of the file" : k == "collections" ? "; collections are \"types\"" : "") + ")");
        }

        private static Dictionary<string, object> TakeAliases(Dictionary<string, object> lib, string where)
        {
            if (lib == null || !lib.TryGetValue("tag_aliases", out object av)) return null;
            lib.Remove("tag_aliases");
            var d = av as Dictionary<string, object> ?? throw new FormatException(where + ": \"tag_aliases\" must be an object of \"name\": \"tag expression\"");
            foreach (var kv in d)
                if (!(kv.Value is string)) throw new FormatException(where + ", tag_aliases \"" + kv.Key + "\": must be a tag expression (a string)");
            return d;
        }

        private static Dictionary<string, object> Overlay(Dictionary<string, object> outer, Dictionary<string, object> inner)
        {
            if (inner == null) return outer;
            if (outer == null) return inner;
            var o = new Dictionary<string, object>(outer);
            foreach (var kv in inner) o[kv.Key] = kv.Value;
            return o;
        }

        // ------------------------------------------------------------ objects

        // A list's objects (and the children inside them): labels, screen
        // objects (-> the holder's "hud"), object libraries, and the uses of
        // types, written out (Expander).
        private static void Objects(Dictionary<string, object> holder, string where, FormulaTree.Scope scope, Expander ex)
        {
            if (!holder.TryGetValue("objects", out object ov)) return;
            var list = ov as List<object> ?? throw new FormatException(where + ": \"objects\" must be a list of objects");
            List<object> hud = null;
            var world = new List<object>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                if (!(list[i] is Dictionary<string, object> o)) { world.Add(list[i]); continue; }
                string w = where + ", object " + i;
                if (o.ContainsKey("anchor"))
                {
                    Screen(o, w);
                    (hud ??= new List<object>()).Add(o);
                    continue;
                }
                ex.Object(o, scope, ex.fileTypes, false, w, world);
            }
            if (hud != null)
            {
                if (holder.ContainsKey("hud")) throw new FormatException(where + ": \"hud\" is gone: screen objects (with an \"anchor\") go in \"objects\"");
                holder["hud"] = hud;
            }
            if (world.Count == 0) holder.Remove("objects"); else holder["objects"] = world;
        }

        // ------------------------------------------------------------ types

        // A library's types, innermost first: a type's own, the file's, the
        // shapes file's (outside every file's own).
        private sealed class Types
        {
            public readonly Dictionary<string, object> defs;
            public readonly Types parent;
            public bool shapes;
            public Types(Dictionary<string, object> defs, Types parent) { this.defs = defs; this.parent = parent; }

            public Dictionary<string, object> Find(string name, out Types home)
            {
                for (Types t = this; t != null; t = t.parent)
                    if (t.defs != null && t.defs.TryGetValue(name, out object d))
                    {
                        home = t;
                        return d as Dictionary<string, object> ?? throw new FormatException("type \"" + name + "\" must be {\"fields\", \"objects\", \"library\"}");
                    }
                home = null;
                return null;
            }
        }

        private static readonly HashSet<string> BuiltIn = new HashSet<string> { "spheroid", "triangle", "curve", "text", "image", "model", "token" };   // (token: the platformer's, private)
        // (the shapes file's, drawn by the app itself: the same shapes)
        private static readonly HashSet<string> Native = new HashSet<string> { "hexahedron", "tube" };
        // An object's fields whatever its type (a type's own fields can't take these names).
        private static readonly HashSet<string> Shared = new HashSet<string>
        {
            "type", "tags", "position", "rotation", "color", "time", "repeat", "glow", "accept_light", "draw_order", "anchor",
            "text", "outline", "library", "info", "objects", "line", "functions",
        };
        // (those a use hands to the members that leave them out)
        private static readonly string[] Handed = { "color", "time", "glow", "accept_light", "draw_order" };
        // Fields that hold text or a switch, never a formula.
        private static readonly HashSet<string> NotFormula = new HashSet<string>
        {
            "type", "tags", "text", "file", "info", "interp", "name", "bubble", "accept_light", "anchor", "line", "library",
            "functions", "objects", "items", "collection", "projection",
        };

        private sealed class Expander
        {
            public Types fileTypes;
            public Dictionary<string, object> lib;          // (the file's library: its collections get the groups)
            public List<object> entries;                    // (the defaults entries)
            public bool noEdges;                            // (a file whose scenes leave out every edge: none is made)
            private int made;

            private Dictionary<string, object> Collections()
            {
                if (lib.TryGetValue("collections", out object c) && c is Dictionary<string, object> d) return d;
                d = new Dictionary<string, object>();
                lib["collections"] = d;
                return d;
            }

            // One object as the reader takes it, added to `into`: as it is
            // (a built-in type), its copies (repeat), or the group its type
            // stands for. inType: inside a type (its formulas written out).
            public void Object(Dictionary<string, object> o, FormulaTree.Scope scope, Types types, bool inType, string where, List<object> into)
            {
                Prepare(o, where);
                string type = o.TryGetValue("type", out object tv) ? (tv as string)?.Trim() : null;
                if (string.IsNullOrEmpty(type)) throw new FormatException(where + ": an object needs a \"type\"");
                Dictionary<string, object> def = types.Find(type, out Types home);
                bool native = def != null && home.shapes && Native.Contains(type);
                if (def != null && !native)
                {
                    FillFromEntries(o, type, def, where);
                    // (a type without fields or a library, used plainly: the
                    // collection the reader takes, made once)
                    if (!inType && !o.ContainsKey("repeat") && PlainUse(o, type, def, home)) { into.Add(o); return; }
                }
                FormulaTree.Scope own = o.TryGetValue("functions", out object fv) ? FormulaTree.Functions(fv, scope, where + ", library") : scope;
                int n = 1;
                bool repeated = o.TryGetValue("repeat", out object rv);
                if (repeated)
                {
                    var rs = new FormulaTree.Scope(own);
                    rs.Set("i", new FormulaTree.Num(0));
                    n = Count(rv, rs, where);
                    o.Remove("repeat");
                }
                if (def == null || native)
                {
                    if (def == null && !BuiltIn.Contains(type))
                        throw new FormatException(where + ": no type \"" + type + "\" (built in: spheroid, triangle, curve, text, image, model; the shapes file's; or a library's \"types\")");
                    // (its edges: the app's own lines, for the shapes file's
                    // hexahedron and tube with "wireframe" 1 -- "wire": 1, or
                    // -1 for none, as every other object of these files)
                    if (native) Wire(o, own, where);
                    else o["wire"] = -1.0;
                    if (!repeated && !inType) { into.Add(o); return; }
                    for (int i = 0; i < n; i++)
                    {
                        var c = i == n - 1 ? o : (Dictionary<string, object>)Copy(o);
                        var cs = new FormulaTree.Scope(own);
                        cs.Set("i", new FormulaTree.Num(i));
                        Fields(c, cs, where);
                        into.Add(c);
                    }
                    return;
                }
                for (int i = 0; i < n; i++)
                    into.Add(Use(i == n - 1 ? o : (Dictionary<string, object>)Copy(o), type, def, home, own, i, where));
            }

            // A type that is a collection as the reader takes one: no fields
            // and no library, its members built-in objects, the app's own
            // shapes, or uses of such types. One collection is made for it,
            // whatever the number of uses; a use hands its fields and its
            // functions to the members as a collection's use does.
            private sealed class Plain
            {
                public string name;
                public HashSet<string> below = new HashSet<string>(StringComparer.Ordinal);   // (fields its members give)
                public HashSet<string> fns = new HashSet<string>(StringComparer.Ordinal);     // (functions its members give)
                public HashSet<string> fields;     // (its own fields: each one every member takes under its own name)
                public HashSet<string> needed;     // (those without a default)
            }

            private readonly Dictionary<Dictionary<string, object>, Plain> plain = new Dictionary<Dictionary<string, object>, Plain>();
            private readonly HashSet<Dictionary<string, object>> plainBusy = new HashSet<Dictionary<string, object>>();

            private Plain PlainOf(string type, Dictionary<string, object> def, Types home)
            {
                if (plain.TryGetValue(def, out Plain p)) return p;
                if (!plainBusy.Add(def)) throw new FormatException("type \"" + type + "\" contains itself");
                try { p = MakePlain(type, def, home); }
                finally { plainBusy.Remove(def); }
                plain[def] = p;
                return p;
            }

            // Whether what a use (or a member that is one) gives can be
            // handed down as it is: the shared fields only, and none that a
            // member gives too (members win; a collection's use would).
            private static bool Hands(Dictionary<string, object> o, Plain p, HashSet<string> above = null)
            {
                if (p.needed != null)
                    foreach (string k in p.needed)
                        if (!(above != null && above.Contains(k)) && (!o.TryGetValue(k, out object nv) || nv == null)) return false;
                foreach (var kv in o)
                {
                    // (a field of the type that its members take as it is: the
                    // use's value is every member's, as a collection's use gives it)
                    if (p.fields != null && p.fields.Contains(kv.Key))
                    {
                        if (kv.Value == null || kv.Value is Dictionary<string, object> || UsesName(kv.Value, "i")) return false;
                        continue;
                    }
                    if (!Shared.Contains(kv.Key) || kv.Value == null || kv.Key == "outline") return false;
                    if (kv.Key == "functions")
                    {
                        if (kv.Value is Dictionary<string, object> fd)
                            foreach (string sig in fd.Keys) if (p.fns.Contains(FunctionName(sig))) return false;
                    }
                    else if (p.below.Contains(kv.Key) && Array.IndexOf(Handed, kv.Key) >= 0) return false;
                }
                return true;
            }

            // The index name in a value (i: 0 without "repeat", written out
            // only where formulas are).
            private static bool UsesIndex(object v) => UsesName(v, "i");

            // Whether a name stands in a value (as a whole word).
            private static bool UsesName(object v, string name)
            {
                if (v is string s)
                {
                    for (int k = s.IndexOf(name, StringComparison.Ordinal); k >= 0; k = s.IndexOf(name, k + 1, StringComparison.Ordinal))
                    {
                        int e = k + name.Length;
                        bool before = k == 0 || !(char.IsLetterOrDigit(s[k - 1]) || s[k - 1] == '_' || s[k - 1] == '.');
                        bool after = e == s.Length || !(char.IsLetterOrDigit(s[e]) || s[e] == '_' || s[e] == '.');
                        if (before && after) return true;
                    }
                    return false;
                }
                if (v is List<object> l) { foreach (object x in l) if (UsesName(x, name)) return true; return false; }
                if (v is Dictionary<string, object> d) { foreach (var kv in d) if (UsesName(kv.Value, name)) return true; }
                return false;
            }

            // (fields a collection's use doesn't give its members, or that are read here)
            private static readonly HashSet<string> NotPassed = new HashSet<string>
                { "i", "collection", "params", "name", "file", "interp", "wireframe", "wire_color", "wire", "items", "projection", "bubble" };

            private Plain MakePlain(string type, Dictionary<string, object> def, Types home)
            {
                foreach (string k in def.Keys)
                    if (k != "fields" && k != "objects" && k != "info") return null;
                // (its fields, when every member takes each under its own name
                // and nothing else is worked out from them: the members keep
                // the defaults, and a use's values are its members' -- what a
                // collection's use does)
                Dictionary<string, object> fields = null;
                if (def.TryGetValue("fields", out object fdv) && fdv != null)
                {
                    fields = fdv as Dictionary<string, object>;
                    if (fields == null) return null;
                    foreach (var kv in fields)
                        if (Shared.Contains(kv.Key) || NotPassed.Contains(kv.Key) || kv.Value is Dictionary<string, object> || UsesName(kv.Value, "i")) return null;
                    if (fields.Count == 0) fields = null;
                }
                if (!(def.TryGetValue("objects", out object mv) && mv is List<object> members)) return null;
                var p = new Plain();
                if (fields != null)
                {
                    p.fields = new HashSet<string>(fields.Keys, StringComparer.Ordinal);
                    p.needed = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var kv in fields) if (kv.Value == null) p.needed.Add(kv.Key);
                }
                var outMembers = new List<object>(members.Count);
                for (int m = 0; m < members.Count; m++)
                {
                    if (!(members[m] is Dictionary<string, object> md) || md.ContainsKey("repeat") || md.ContainsKey("anchor")) return null;
                    var c = (Dictionary<string, object>)Copy(md);
                    c.Remove("info");
                    string w = "type \"" + type + "\", object " + m;
                    Prepare(c, w);
                    string mt = c.TryGetValue("type", out object tv) ? (tv as string)?.Trim() : null;
                    if (string.IsNullOrEmpty(mt)) return null;
                    foreach (var kv in c)
                        if (kv.Key != "text" && kv.Key != "tags" && kv.Key != "type" && kv.Key != "file" && UsesIndex(kv.Value)) return null;
                    if (fields != null)
                    {
                        foreach (var fk in fields)
                        {
                            if (!(c.TryGetValue(fk.Key, out object own) && own is string os && os.Trim() == fk.Key)) return null;
                            foreach (var kv in c)
                                if (kv.Key != fk.Key && kv.Key != "text" && kv.Key != "tags" && kv.Key != "type" && kv.Key != "file" && UsesName(kv.Value, fk.Key)) return null;
                        }
                        foreach (var fk in fields)
                            if (fk.Value == null) c.Remove(fk.Key);
                            else c[fk.Key] = Copy(fk.Value);
                    }
                    Dictionary<string, object> mdef = home.Find(mt, out Types mhome);
                    if (mdef == null)
                    {
                        if (!BuiltIn.Contains(mt)) return null;
                        c["wire"] = -1.0;
                    }
                    else if (mhome.shapes && Native.Contains(mt))
                    {
                        if (c.TryGetValue("wireframe", out object wf) && wf is string) return null;   // (a formula: written out)
                        Wire(c, null, w);
                    }
                    else
                    {
                        FillFromEntries(c, mt, mdef, w);
                        Plain inner = PlainOf(mt, mdef, mhome);
                        if (inner == null || !Hands(c, inner, p.needed)) return null;
                        // (a field handed on must be one of the member's type)
                        if (fields != null)
                            foreach (string fk in fields.Keys)
                                if (inner.fields == null || !inner.fields.Contains(fk)) return null;
                        c.Remove("type");
                        c["collection"] = inner.name;
                        p.below.UnionWith(inner.below);
                        p.fns.UnionWith(inner.fns);
                    }
                    foreach (var kv in c)
                        if (kv.Key == "functions")
                        {
                            if (kv.Value is Dictionary<string, object> fd) foreach (string sig in fd.Keys) p.fns.Add(FunctionName(sig));
                        }
                        else p.below.Add(kv.Key);
                    outMembers.Add(c);
                }
                p.name = "\u0001" + type + " " + (++made);
                Collections()[p.name] = outMembers;
                return p;
            }

            // A use of a plain type, as the collection's use it is (the
            // object itself, changed).
            private bool PlainUse(Dictionary<string, object> o, string type, Dictionary<string, object> def, Types home)
            {
                Plain p = PlainOf(type, def, home);
                if (p == null || !Hands(o, p)) return false;
                o.Remove("type");
                o["collection"] = p.name;
                return true;
            }

            // A hexahedron's or tube's own "wireframe" (0 or 1, fixed) and
            // "wire_color": "wire" 1 or -1, "wire_color" r, g, b, a. One
            // that gives neither takes them from the defaults entries for
            // its type and tags, its groups' tags too (Normalize writes the
            // entries' the same way, and no edges as the last of them).
            private void Wire(Dictionary<string, object> o, FormulaTree.Scope scope, string where)
            {
                if (o.TryGetValue("wireframe", out object wf))
                {
                    o.Remove("wireframe");
                    if (wf != null) o["wire"] = Switch(wf, scope, where) && !noEdges ? 1.0 : -1.0;
                }
                if (o.TryGetValue("wire_color", out object wc))
                {
                    // (a type's field by name, or a list with formulas: written out)
                    if (scope != null && (wc is List<object> || wc is string ws && !ws.TrimStart().StartsWith("#", StringComparison.Ordinal)))
                    {
                        var cs = new FormulaTree.Scope(scope);
                        cs.Set("i", new FormulaTree.Num(0));
                        wc = FormulaTree.ToJson(FormulaTree.Expand(FormulaTree.FromJson(wc, where + ", wire_color"), cs, where + ", wire_color"));
                    }
                    List<object> rgba = Rgba(wc, where + ", wire_color");
                    if (rgba != null) o["wire_color"] = rgba; else o.Remove("wire_color");
                }
            }

            // A "wireframe": 0 or 1, fixed at load.
            public static bool Switch(object wf, FormulaTree.Scope scope, string where)
            {
                var ws = new FormulaTree.Scope(scope);
                ws.Set("i", new FormulaTree.Num(0));
                FormulaTree.Node r = FormulaTree.Expand(FormulaTree.FromJson(wf, where + ", wireframe"), ws, where + ", wireframe");
                if (!FormulaTree.TryNumber(r, out double d) || (d != 0.0 && d != 1.0))
                    throw new FormatException(where + ": \"wireframe\" must be 0 or 1, fixed at load (" + FormulaTree.Print(r) + ")");
                return d == 1.0;
            }

            // A color as r, g, b, a numbers ("#rrggbb", "#rrggbbaa" or a
            // list of 3 or 4 fixed numbers); null: none given.
            public static List<object> Rgba(object v, string where)
            {
                if (v == null) return null;
                if (v is string s)
                {
                    string h = s.Trim().TrimStart('#');
                    if (s.Trim().StartsWith("#", StringComparison.Ordinal) && (h.Length == 6 || h.Length == 8) &&
                        ulong.TryParse(h, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out ulong n))
                    {
                        if (h.Length == 6) n = (n << 8) | 0xFF;
                        return new List<object> { ((n >> 24) & 0xFF) / 255.0, ((n >> 16) & 0xFF) / 255.0, ((n >> 8) & 0xFF) / 255.0, (n & 0xFF) / 255.0 };
                    }
                }
                else if (v is List<object> l && (l.Count == 3 || l.Count == 4) && l.TrueForAll(x => x is double))
                {
                    var o = new List<object>(l);
                    if (o.Count == 3) o.Add(1.0);
                    return o;
                }
                throw new FormatException(where + ": must be \"#rrggbb\", \"#rrggbbaa\" or [r, g, b] / [r, g, b, a] numbers");
            }

            private static int Count(object v, FormulaTree.Scope scope, string where)
            {
                FormulaTree.Node r = FormulaTree.Expand(FormulaTree.FromJson(v, where + ", repeat"), scope, where + ", repeat");
                if (!FormulaTree.TryNumber(r, out double d))
                    throw new FormatException(where + ": \"repeat\" must be fixed at load (" + FormulaTree.Print(r) + ")");
                double whole = Math.Round(d);
                if (Math.Abs(d - whole) > 1e-9 || whole < 0 || whole > 1e6)
                    throw new FormatException(where + ": \"repeat\" must be a whole number, 0 or more (it is " + d.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + ")");
                return (int)whole;
            }

            // An object's formulas written out from the scopes around it.
            private static void Fields(Dictionary<string, object> o, FormulaTree.Scope scope, string where)
            {
                foreach (string k in new List<string>(o.Keys))
                {
                    if (NotFormula.Contains(k)) continue;
                    object v = o[k];
                    if (v is Dictionary<string, object> || v == null || v is bool) continue;
                    string w = where + ", " + k;
                    o[k] = FormulaTree.Write(v, scope, w);
                }
            }

            // A use of a type: the group of its members (a collection made
            // for it), placed and tagged as the use is.
            private Dictionary<string, object> Use(Dictionary<string, object> o, string type, Dictionary<string, object> def, Types home,
                                                   FormulaTree.Scope scope, int index, string where)
            {
                foreach (string k in def.Keys)
                    if (k != "fields" && k != "objects" && k != "library" && k != "info")
                        throw new FormatException("type \"" + type + "\": unknown field \"" + k + "\" (fields, objects, library)");
                var fields = def.TryGetValue("fields", out object fdv) ? fdv as Dictionary<string, object> : null;
                var members = def.TryGetValue("objects", out object mv) ? mv as List<object> : null;
                if (members == null) throw new FormatException("type \"" + type + "\": needs \"objects\" (a list of objects)");
                var tlib = def.TryGetValue("library", out object lv) ? lv as Dictionary<string, object> : null;
                if (tlib != null) CheckLibrary(tlib, "type \"" + type + "\", library");
                // (the use's own values: worked out where they are given)
                var given = new FormulaTree.Scope(scope);
                given.Set("i", new FormulaTree.Num(index));
                FormulaTree.Scope typeFns = FormulaTree.Functions(tlib != null && tlib.TryGetValue("functions", out object tf) ? tf : null, scope,
                                                                   "type \"" + type + "\", library");
                foreach (var kv in typeFns.defs)
                    if (kv.Value.opaque) throw new FormatException("type \"" + type + "\", library: keyframe functions in a type's library aren't read yet (\"" + kv.Key + "\")");
                var fieldScope = new FormulaTree.Scope(typeFns);
                foreach (string k in o.Keys)
                    if (!Shared.Contains(k) && (fields == null || !fields.ContainsKey(k)))
                        throw new FormatException(where + ": \"" + k + "\" isn't a field of type \"" + type + "\"" +
                                                  (fields != null && fields.Count > 0 ? " (" + string.Join(", ", fields.Keys) + ")" : ""));
                if (fields != null)
                    foreach (var kv in fields)
                    {
                        if (Shared.Contains(kv.Key) || kv.Key == "i")
                            throw new FormatException("type \"" + type + "\": a field can't be named \"" + kv.Key + "\"");
                        string w = where + ", " + kv.Key;
                        FormulaTree.Node value;
                        if (o.TryGetValue(kv.Key, out object gv) && gv != null) value = FormulaTree.Expand(FormulaTree.FromJson(gv, w), given, w);
                        else if (kv.Value == null) throw new FormatException(where + ": type \"" + type + "\" needs \"" + kv.Key + "\"");
                        else value = FormulaTree.Expand(FormulaTree.FromJson(kv.Value, "type \"" + type + "\", fields, " + kv.Key), typeFns, w);
                        fieldScope.Set(kv.Key, value);
                    }
                Types inner = tlib != null && tlib.TryGetValue("types", out object tt)
                    ? new Types(tt as Dictionary<string, object> ?? throw new FormatException("type \"" + type + "\", library: \"types\" must be an object"), home)
                    : home;
                // (what the use hands its members, where they leave it out)
                var handed = new Dictionary<string, object>();
                foreach (string k in Handed)
                    if (o.TryGetValue(k, out object hv) && hv != null)
                        handed[k] = hv is bool || hv is Dictionary<string, object> ? hv
                                  : FormulaTree.Write(hv, given, where + ", " + k);
                var outMembers = new List<object>();
                for (int m = 0; m < members.Count; m++)
                {
                    if (!(members[m] is Dictionary<string, object> md)) throw new FormatException("type \"" + type + "\": its objects must be objects");
                    var c = (Dictionary<string, object>)Copy(md);
                    c.Remove("info");
                    if (c.ContainsKey("anchor")) throw new FormatException("type \"" + type + "\": screen objects in a type aren't read yet");
                    foreach (var kv in handed) if (!c.ContainsKey(kv.Key)) c[kv.Key] = Copy(kv.Value);
                    var ms = new FormulaTree.Scope(fieldScope);
                    ms.Set("i", new FormulaTree.Num(0));
                    Object(c, ms, inner, true, where + " (type \"" + type + "\", object " + m + ")", outMembers);
                }
                string name = "\u0001" + type + " " + (++made);
                Collections()[name] = outMembers;
                var g = new Dictionary<string, object> { ["collection"] = name };
                foreach (string k in new[] { "position", "rotation" })
                    if (o.TryGetValue(k, out object pv) && pv != null)
                        g[k] = FormulaTree.Write(pv, given, where + ", " + k);
                // (its own functions too: for what the defaults give the
                // members, which is written where they are used)
                foreach (string k in new[] { "tags", "text", "functions" })
                    if (o.TryGetValue(k, out object kv2) && kv2 != null) g[k] = kv2;
                return g;
            }

            // A use's fields left out, from the defaults entries for its
            // type and tags: type and a tag, a tag, its type (among equals,
            // the first entry).
            private List<(string type, List<string> tags, Dictionary<string, object> e)> entryList;

            private void FillFromEntries(Dictionary<string, object> o, string type, Dictionary<string, object> def, string where)
            {
                if (entries == null) return;
                // (edges are the shapes' inside it unless the type has the
                // fields itself: those take them from the entries, Wire)
                var fields = def != null && def.TryGetValue("fields", out object fdv) ? fdv as Dictionary<string, object> : null;
                // (the entries' types and tags: read once, a file has uses by the ten thousand)
                if (entryList == null)
                {
                    entryList = new List<(string type, List<string> tags, Dictionary<string, object> e)>();
                    foreach (object x in entries)
                    {
                        if (!(x is Dictionary<string, object> xe)) continue;
                        string xt = xe.TryGetValue("type", out object xtv) ? (xtv as string)?.Trim() : null;
                        if (xt == "events" || xt == "clock") continue;
                        entryList.Add((xt, Tags(xe.TryGetValue("tags", out object xtg) ? xtg : null, "defaults"), xe));
                    }
                }
                if (entryList.Count == 0) return;
                List<string> tags = Tags(o.TryGetValue("tags", out object tv) ? tv : null, where);
                for (int pass = 0; pass < 3; pass++)
                    foreach (var (et, etags, e) in entryList)
                    {
                        bool typeMatch = et != null && et == type;
                        if (pass != 1 && !typeMatch) continue;
                        bool tagMatch = false;
                        if (etags != null && tags != null)
                            foreach (string a in etags)
                            {
                                foreach (string b in tags) if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) { tagMatch = true; break; }
                                if (tagMatch) break;
                            }
                        bool take = pass == 0 ? typeMatch && tagMatch
                                  : pass == 1 ? et == null && tagMatch
                                  : typeMatch && etags == null;
                        if (!take) continue;
                        foreach (var kv in e)
                        {
                            if (kv.Key == "type" || kv.Key == "tags" || kv.Key == "info") continue;
                            // (an entry by tag alone gives a use its type's
                            // fields here; what every object takes -- color,
                            // rotation... -- the reader gives the members,
                            // which carry the use's tags: once, not twice)
                            if (pass == 1 && (fields == null || !fields.ContainsKey(kv.Key))) continue;
                            // (functions: name by name, the object's own first)
                            if (kv.Key == "functions" && kv.Value is Dictionary<string, object> efd && o.TryGetValue("functions", out object ofv) &&
                                ofv is Dictionary<string, object> ofd)
                            {
                                var have = new HashSet<string>(StringComparer.Ordinal);
                                foreach (string sig in ofd.Keys) have.Add(FunctionName(sig));
                                foreach (var fk in efd) if (have.Add(FunctionName(fk.Key))) ofd[fk.Key] = Copy(fk.Value);
                                continue;
                            }
                            if (o.ContainsKey(kv.Key)) continue;
                            if ((kv.Key == "wireframe" || kv.Key == "wire_color") && (fields == null || !fields.ContainsKey(kv.Key))) continue;
                            o[kv.Key] = Copy(kv.Value);
                        }
                    }
            }
        }

        // The shapes file (hidden, always included): its library's types,
        // outside every file's own. Kept with the app (Resources), read once
        // on the main thread (files are parsed on others).
        public static class ShapesFile
        {
            private static Dictionary<string, object> types, functions;
            private static bool loaded;

            // Its library's functions (those with a library of their own
            // written out), which every file's formulas can use: a file's
            // own function of the same name wins.
            public static Dictionary<string, object> Functions
            {
                get
                {
                    if (!loaded) Load();
                    return functions;
                }
            }

            public static Dictionary<string, object> Types
            {
                get
                {
                    if (!loaded) Load();
                    return types;
                }
            }

            [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.BeforeSceneLoad)]
            private static void Load()
            {
                var asset = UnityEngine.Resources.Load<UnityEngine.TextAsset>("VirtueShapes/Shapes.virtue");
                if (asset != null && MiniJson.Parse(asset.text) is Dictionary<string, object> root &&
                    root.TryGetValue("library", out object l) && l is Dictionary<string, object> lib &&
                    lib.TryGetValue("types", out object t))
                {
                    types = t as Dictionary<string, object>;
                    if (lib.TryGetValue("functions", out object f) && f is Dictionary<string, object> fd)
                    {
                        Flatten(fd, "the shapes file's library");
                        functions = fd;
                    }
                }
                loaded = true;
            }
        }

        // Functions given with a library of their own ({"formula", "library"})
        // as the formula they come to, their own functions written out (the
        // reader then takes them as any formula).
        private static void Flatten(object functions, string where)
        {
            if (!(functions is Dictionary<string, object> d)) return;
            List<string> own = null;
            foreach (var kv in d)
                if (kv.Value is Dictionary<string, object> vd && vd.ContainsKey("formula")) (own ??= new List<string>()).Add(kv.Key);
            if (own == null) return;
            FormulaTree.Scope scope = FormulaTree.Functions(d, null, where);
            foreach (string sig in own)
            {
                int open = sig.IndexOf('(');
                string name = (open > 0 ? sig.Substring(0, open) : sig).Trim();
                FormulaTree.Def def = scope.defs[name];
                // (its own library only: the other names stay, for the reader)
                var inner = new FormulaTree.Scope(null);
                if (def.own != null) foreach (var kv in def.own.defs) inner.defs[kv.Key] = kv.Value;
                FormulaTree.Node body = FormulaTree.Expand(def.body, inner, where + ": \"" + sig + "\"");
                d[sig] = body is FormulaTree.Num n ? (object)n.v : FormulaTree.Print(body);
            }
        }

        // "name" or "name(args)": the name.
        private static string FunctionName(string signature)
        {
            int open = signature.IndexOf('(');
            return (open > 0 ? signature.Substring(0, open) : signature).Trim();
        }

        private static object Copy(object v)
        {
            if (v is Dictionary<string, object> d)
            {
                var o = new Dictionary<string, object>(d.Count);
                foreach (var kv in d) o[kv.Key] = Copy(kv.Value);
                return o;
            }
            if (v is List<object> l) return l.ConvertAll(Copy);
            return v;
        }

        private static void Screen(Dictionary<string, object> o, string where)
        {
            foreach (string k in new[] { "rotation", "glow", "accept_light", "draw_order", "line" })
                if (o.ContainsKey(k)) throw new FormatException(where + ": a screen object has no \"" + k + "\"");
            if (o.TryGetValue("objects", out object cv))
            {
                if (!(o.TryGetValue("type", out object tv) && tv as string == "image"))
                    throw new FormatException(where + ": screen children are an image's only (yet)");
                // (an image's screen objects: its "items" as the HUD reads them)
                var kids = cv as List<object> ?? throw new FormatException(where + ": \"objects\" must be a list of objects");
                o.Remove("objects");
                o["items"] = kids;
            }
        }

        private static void Prepare(Dictionary<string, object> o, string where)
        {
            if (o.ContainsKey("line")) throw new FormatException(where + ": \"line\" is a label's only (a text object inside another object's \"objects\")");
            if (o.ContainsKey("functions")) throw new FormatException(where + ": an object's functions go in its \"library\": {\"functions\": {...}}");
            if (o.TryGetValue("library", out object lv))
            {
                var lib = lv as Dictionary<string, object> ?? throw new FormatException(where + ": \"library\" must be an object");
                CheckLibrary(lib, where + ", library");
                if (lib.ContainsKey("types")) throw new FormatException(where + ": an object's library \"types\" aren't read yet");
                if (lib.ContainsKey("tag_aliases")) throw new FormatException(where + ": tag aliases go in a file's or a scene's library");
                if (lib.TryGetValue("functions", out object f)) { Flatten(f, where + ", library"); o["functions"] = f; }
                o.Remove("library");
            }
            if (!o.TryGetValue("objects", out object cv)) return;
            var kids = cv as List<object> ?? throw new FormatException(where + ": \"objects\" must be a list of objects");
            var rest = new List<object>();
            for (int i = 0; i < kids.Count; i++)
            {
                string w = where + ", child " + i;
                if (kids[i] is Dictionary<string, object> k && k.TryGetValue("line", out object line))
                {
                    if (!(line is bool lb)) throw new FormatException(w + ": \"line\" must be true or false");
                    if (!(k.TryGetValue("type", out object kt) && kt as string == "text"))
                        throw new FormatException(w + ": \"line\" is a label's only (a text object)");
                    if (lb)
                    {
                        if (o.ContainsKey("text") && !(o.TryGetValue("type", out object ot) && ot as string == "text"))
                            throw new FormatException(w + ": one label per object (yet)");
                        var label = new Dictionary<string, object>();
                        foreach (var kv in k)
                            switch (kv.Key)
                            {
                                case "type": case "line": case "info": break;
                                case "text": case "tags": case "position": case "size": case "color": case "bubble": label[kv.Key] = kv.Value; break;
                                default: throw new FormatException(w + ": a label has \"text\", \"tags\", \"position\", \"size\", \"color\" and \"bubble\" (not \"" + kv.Key + "\")");
                            }
                        if (string.Equals(o.TryGetValue("type", out object pt) ? pt as string : null, "text", StringComparison.Ordinal))
                            throw new FormatException(w + ": a text object has no label");
                        o["text"] = label;
                        continue;
                    }
                }
                rest.Add(kids[i]);
            }
            if (rest.Count == 0) { o.Remove("objects"); return; }
            throw new FormatException(where + ": child objects other than labels aren't read yet");
        }

        // ------------------------------------------------------------ clocks

        private static readonly HashSet<string> ClockKeys = new HashSet<string> { "type", "start", "end", "speed", "tags", "info" };

        private static Dictionary<string, object> ClockField(object v, string where)
        {
            var d = v as Dictionary<string, object>
                ?? throw new FormatException(where + ": a clock is {\"type\": \"clock\", \"start\", \"end\", \"speed\", \"tags\"}");
            if (!(d.TryGetValue("type", out object t) && t as string == "clock"))
                throw new FormatException(where + ": a clock gives \"type\": \"clock\"");
            foreach (string k in d.Keys)
                if (!ClockKeys.Contains(k)) throw new FormatException(where + ": unknown clock field \"" + k + "\" (start, end, speed, tags)");
            return d;
        }

        // A clock's fields: its own, then the scenes entry's clock's, then
        // the clock defaults entries for its tags (tagged, most tags matched
        // first, then untagged).
        private static Dictionary<string, object> FillClock(Dictionary<string, object> own, Dictionary<string, object> under,
                                                            List<Dictionary<string, object>> defs, string where)
        {
            var c = new Dictionary<string, object>();
            void Add(Dictionary<string, object> d)
            {
                if (d == null) return;
                foreach (var kv in d)
                    if (kv.Key != "type" && kv.Key != "info" && !c.ContainsKey(kv.Key)) c[kv.Key] = kv.Value;
            }
            Add(own);
            Add(under);
            List<string> tags = Tags(c.TryGetValue("tags", out object tv) ? tv : null, where);
            var ranked = new List<(int n, int order, Dictionary<string, object> e)>();
            for (int i = 0; i < defs.Count; i++)
            {
                List<string> et = Tags(defs[i].TryGetValue("tags", out object etv) ? etv : null, "defaults (clock)");
                if (et == null) { ranked.Add((0, i, defs[i])); continue; }
                int n = 0;
                foreach (string x in et) if (tags != null && tags.Exists(y => string.Equals(x, y, StringComparison.OrdinalIgnoreCase))) n++;
                if (n > 0) ranked.Add((n, i, defs[i]));
            }
            ranked.Sort((a, b) => a.n != b.n ? b.n.CompareTo(a.n) : a.order.CompareTo(b.order));
            foreach (var r in ranked) Add(r.e);
            c.Remove("tags");
            return c;
        }

        private static List<string> Tags(object v, string where)
        {
            if (v == null) return null;
            if (v is string s) return s.Trim().Length > 0 ? new List<string> { s.Trim() } : null;
            if (v is List<object> l)
            {
                var o = new List<string>();
                foreach (object x in l)
                    if (x is string xs) { if (xs.Trim().Length > 0) o.Add(xs.Trim()); }
                    else throw new FormatException(where + ": \"tags\" must be a tag or a list of tags");
                return o.Count > 0 ? o : null;
            }
            throw new FormatException(where + ": \"tags\" must be a tag or a list of tags");
        }

        // A scene clock as the loader's playback: time_before (how far
        // before 0 it starts), time_after (its end), speed.
        // (whole: a scene's own clock, which starts at 0 unless it says; a
        // reference's gives only the fields it names)
        private static void Playback(Dictionary<string, object> s, Dictionary<string, object> clock, string where, bool whole = true)
        {
            foreach (string k in new[] { "time_before", "time_after", "speed" })
                if (s.ContainsKey(k)) throw new FormatException(where + ": \"" + k + "\" is the clock's now: \"clock\": {\"type\": \"clock\", \"start\", \"end\", \"speed\"}");
            if (clock.TryGetValue("start", out object st))
            {
                if (!(st is double sd)) throw new FormatException(where + ": a scene clock's \"start\" must be a number (yet)");
                if (sd > 0) throw new FormatException(where + ": a scene clock starting after 0 isn't read yet");
                s["time_before"] = sd == 0.0 ? 0.0 : -sd;
            }
            else if (whole) s["time_before"] = 0.0;
            if (clock.TryGetValue("end", out object en))
            {
                if (!(en is double)) throw new FormatException(where + ": a scene clock's \"end\" must be a number (yet)");
                s["time_after"] = en;
            }
            if (clock.TryGetValue("speed", out object sp))
            {
                if (!(sp is double)) throw new FormatException(where + ": a clock's \"speed\" must be a number");
                s["speed"] = sp;
            }
        }

        // ------------------------------------------------------------ cameras

        // A scene's camera transition, taken out of its camera (null: none);
        // a camera giving only a transition is a free camera.
        private static Dictionary<string, object> TakeTransition(Dictionary<string, object> s, string where)
        {
            if (s.ContainsKey("transition"))
                throw new FormatException(where + ": \"transition\" is the camera's now: \"camera\": {..., \"transition\": {\"clock\", \"position\", \"focus\"}}");
            if (!(s.TryGetValue("camera", out object cv) && cv is Dictionary<string, object> cam)) return null;
            if (!cam.TryGetValue("transition", out object tv)) return null;
            var tr = tv as Dictionary<string, object> ?? throw new FormatException(where + ": camera \"transition\" must be an object: {\"clock\", \"position\", \"focus\"}");
            var rest = new Dictionary<string, object>(cam);
            rest.Remove("transition");
            if (rest.Count == 0) s.Remove("camera"); else s["camera"] = rest;
            return tr;
        }

        // A transition as the loader's: {"camera": {"time", "position",
        // "focus"}}; null when it switches at once (none, {}, or a clock
        // without an end).
        private static object TransitionOf(Dictionary<string, object> tr, List<Dictionary<string, object>> clockDefs, string where)
        {
            if (tr.Count == 0) return null;
            foreach (string k in tr.Keys)
                if (k != "clock" && k != "position" && k != "focus" && k != "info")
                    throw new FormatException(where + ": unknown transition field \"" + k + "\" (clock, position, focus)");
            Dictionary<string, object> clock = tr.TryGetValue("clock", out object cv) ? ClockField(cv, where + ", clock") : null;
            var c = FillClock(clock, null, clockDefs, where + ", clock");
            if (!c.TryGetValue("end", out object end)) return null;
            if (c.ContainsKey("speed")) throw new FormatException(where + ": a transition clock's \"speed\" isn't read yet");
            object start = c.TryGetValue("start", out object sv) ? sv : 0.0;
            var cam = new Dictionary<string, object> { ["time"] = new List<object> { start, end } };
            if (tr.TryGetValue("position", out object p)) cam["position"] = p;
            if (tr.TryGetValue("focus", out object f)) cam["focus"] = f;
            return new Dictionary<string, object> { ["camera"] = cam };
        }

        // ------------------------------------------------------------ show

        // The tag every shape's edges carry.
        private const string WireTag = "Wireframe";

        // Whether a show (postfix, aliases written out) picks a screen
        // object with these tags (its own and its scene's): a tag of an
        // include ("A/x", "A/*") picks none of them.
        private static bool PicksScreen(List<string> post, List<string> tags)
        {
            bool Atom(string a)
            {
                if (a == "*" || a == "**/*") return true;
                if (a.StartsWith("**/", StringComparison.Ordinal)) a = a.Substring(3);
                return tags != null && tags.Exists(t => string.Equals(t, a, StringComparison.OrdinalIgnoreCase));
            }
            return TagExpression.Eval(post.ToArray(), Atom, (a, b) => a && b, (a, b) => a || b, a => !a, false);
        }

        // A scene's screen objects as its show picks them: its own left out
        // where unpicked, and the scenes entries' dropped by the tag each
        // was given for it (SceneFormat's "hud_defaults").
        private static void ShowScreen(Dictionary<string, object> s, List<string> post, List<(string mark, List<string> tags)> defaults, string where)
        {
            if (post == null) return;
            List<string> sceneTags = Tags(s.TryGetValue("tags", out object stv) ? stv : null, where);
            if (s.TryGetValue("hud", out object hv) && hv is List<object> hud)
            {
                hud.RemoveAll(x =>
                {
                    if (!(x is Dictionary<string, object> o)) return false;
                    var tags = Tags(o.TryGetValue("tags", out object tv) ? tv : null, where) ?? new List<string>();
                    if (sceneTags != null) tags.AddRange(sceneTags);
                    return !PicksScreen(post, tags);
                });
                if (hud.Count == 0) s.Remove("hud");
            }
            if (defaults.Count == 0 || (s.TryGetValue("hud_defaults", out object hd) && hd is bool)) return;
            var drop = new List<object>();
            foreach (var (mark, tags) in defaults)
            {
                var all = new List<string>(tags);
                if (sceneTags != null) all.AddRange(sceneTags);
                if (!PicksScreen(post, all)) drop.Add(mark);
            }
            if (drop.Count == 0) return;
            if (hd is string hs) drop.Insert(0, hs);
            else if (hd is List<object> hl) drop.InsertRange(0, hl);
            s["hud_defaults"] = drop;
        }

        // The scenes entries' screen objects, each given a tag of its own
        // (never written in a file) that a scene's show can drop it by.
        private static void MarkScreen(Dictionary<string, object> entry, List<(string mark, List<string> tags)> into, string where)
        {
            if (!(entry.TryGetValue("hud", out object hv) && hv is List<object> hud)) return;
            foreach (object x in hud)
            {
                if (!(x is Dictionary<string, object> o)) continue;
                List<string> tags = Tags(o.TryGetValue("tags", out object tv) ? tv : null, where) ?? new List<string>();
                string mark = "\u0002screen " + into.Count;
                into.Add((mark, new List<string>(tags)));
                var with = tags.ConvertAll(t => (object)t);
                with.Add(mark);
                o["tags"] = with;
            }
        }

        private static List<string> ShowToOverride(Dictionary<string, object> s, Dictionary<string, object> aliases, string where)
        {
            if (s.ContainsKey("override")) throw new FormatException(where + ": \"override\" is gone: a scene's \"show\" (a tag expression) picks what it shows");
            if (!s.TryGetValue("show", out object sv)) return null;
            s.Remove("show");
            if (!(sv is string show) || show.Trim().Length == 0) throw new FormatException(where + ": \"show\" must be a tag expression");
            List<string> post = Expand(TagExpression.Parse(show, where + ", show"), aliases, where + ", show", new List<string>());
            string objects = Infix(post);
            // (labels: picked by their own tags only, never by a wildcard)
            var labelPost = post.ConvertAll(a => a.Length > 1 && a[0] == 'a' && (a == "a*" || a.EndsWith("/*", StringComparison.Ordinal) && !a.EndsWith("//*", StringComparison.Ordinal)) ? "a" + NoTag : a);
            // (the edges of the app's own shapes, which are inside their
            // object and tagged "Wireframe": picked as the object is with
            // that tag too -- "Wireframe" is any of an object's edges)
            var edgePost = post.ConvertAll(a =>
            {
                if (a.Length < 2 || a[0] != 'a') return a;
                string tag = a.Substring(1);
                if (string.Equals(tag, WireTag, StringComparison.OrdinalIgnoreCase)) return "a*";
                return tag.Length > WireTag.Length + 1 && tag[tag.Length - WireTag.Length - 1] == '/' &&
                       tag.EndsWith(WireTag, StringComparison.OrdinalIgnoreCase) &&
                       !tag.EndsWith("//" + WireTag, StringComparison.OrdinalIgnoreCase)
                    ? "a" + tag.Substring(0, tag.Length - WireTag.Length) + "*" : a;
            });
            s["override"] = new List<object>
            {
                new Dictionary<string, object> { ["hidden"] = true },
                new Dictionary<string, object> { ["tags"] = objects, ["hidden"] = false },
                // (the labels of what it shows: the Show Text button's; those
                // it picks by their own tags show whatever the button says)
                new Dictionary<string, object> { ["tags"] = SceneFormat.LabelsFollow, ["hidden"] = false },
                new Dictionary<string, object> { ["tags"] = Infix(labelPost), ["show"] = true },
                new Dictionary<string, object> { ["tags"] = Infix(edgePost), ["outline"] = true },
            };
            return post;
        }

        private static string ExpandAliases(string expr, Dictionary<string, object> aliases, string where) =>
            Infix(Expand(TagExpression.Parse(expr, where), aliases, where, new List<string>()));

        // Aliases written out (loops: an error).
        private static List<string> Expand(List<string> post, Dictionary<string, object> aliases, string where, List<string> within)
        {
            if (aliases == null) return post;
            var o = new List<string>(post.Count);
            foreach (string a in post)
            {
                if (a.Length > 0 && a[0] == 'a' && Find(aliases, a.Substring(1), out string name, out string body))
                {
                    if (within.Contains(name)) throw new FormatException(where + ": tag alias \"" + name + "\" uses itself");
                    within.Add(name);
                    o.AddRange(Expand(TagExpression.Parse(body, where + ", tag alias \"" + name + "\""), aliases, where, within));
                    within.RemoveAt(within.Count - 1);
                }
                else o.Add(a);
            }
            return o;
        }

        private static bool Find(Dictionary<string, object> aliases, string tag, out string name, out string body)
        {
            foreach (var kv in aliases)
                if (string.Equals(kv.Key.Trim(), tag, StringComparison.OrdinalIgnoreCase)) { name = kv.Key; body = (string)kv.Value; return true; }
            name = body = null;
            return false;
        }

        // Postfix back to an expression, parenthesized, its tags escaped.
        private static string Infix(List<string> post)
        {
            var st = new Stack<string>();
            foreach (string a in post)
            {
                if (a == "!") { st.Push("!(" + st.Pop() + ")"); continue; }
                if (a == "&" || a == "|")
                {
                    string r = st.Pop(), l = st.Pop();
                    st.Push("(" + l + (a == "&" ? " && " : " || ") + r + ")");
                    continue;
                }
                st.Push(Escape(a.Substring(1)));
            }
            if (st.Count != 1) throw new FormatException("tag expression: bad postfix");
            return st.Pop();
        }

        private static string Escape(string tag)
        {
            var sb = new StringBuilder(tag.Length + 4);
            for (int i = 0; i < tag.Length; i++)
            {
                char c = tag[i];
                if (c == '/' && i + 1 < tag.Length && tag[i + 1] == '/') { sb.Append("//"); i++; continue; }
                if ("&|!()".IndexOf(c) >= 0) sb.Append("//");
                sb.Append(c);
            }
            return sb.ToString();
        }
    }
}
