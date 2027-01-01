#!/usr/bin/env python3
"""4.0.0 files of the 601258b layout -> the refined 4.0.0 layout (2027-01-01).

  library.defaults          -> top-level "defaults"; the units/scale entry joins
                               the scenes entry ({"type": "scenes"} / "events")
  library.collections       -> library.types ({"objects": [...]}); a use's
                               "collection" -> "type"
  "hud" lists               -> "objects" (screen objects: those with an "anchor");
                               an image's "items" -> "objects"
  time_before/after, speed  -> "clock": {"type": "clock", "start", "end", "speed"}
  "functions" (scene, object, defaults entry) -> "library": {"functions": ...}
  a label ("text": {...})   -> a text child with "line": true
  "override" lists          -> "show" (a tag expression)
  "transition": {}          -> the shapes file's standard move, once, in the
                               scenes entry's camera (go, move_time)
  outlined parts            -> "wireframe": 1 by defaults entries in their files

A use of a collection handed any field down, its own value winning; a use of a
type hands color, time, glow, accept_light and draw_order, the members' own
winning. So a use that gave a field its members give too is written out as the
object it made (inline), and a field only uses gave (size) becomes a field of
the type.

  python refine_v4.py ROOT                 (dry run: what would change, problems)
  python refine_v4.py ROOT --out DIR       (converted copies under DIR, same tree)
  python refine_v4.py ROOT --write         (in place)
  --reach M    the move's reach in meters (30; VR 50)

ROOT is a StreamingAssets folder: tours are read with the worlds they include,
since a tour's outlines decide which parts of its worlds get wireframes.
"""
import json
import os
import sys

HANDED = ("color", "time", "glow", "accept_light", "draw_order")
PLACE = {"collection", "position", "rotation", "tags", "text", "functions", "info"}
LENGTH = {"m": 1.0, "mm": 1e-3, "cm": 1e-2, "km": 1e3, "um": 1e-6, "nm": 1e-9}
RESERVED = {"spheroid", "triangle", "curve", "text", "image", "model", "hexahedron", "tube", "clock", "events", "scenes"}
LABEL_KEYS = ("text", "tags", "position", "size", "color", "bubble")
EXT = (".vworld.json", ".virtue.json")


class Problem(Exception):
    pass


# ---------------------------------------------------------------- tag expressions

def _escaped(e, i):
    """The length of an escape at i ("//" or "//" + one of & | ! ( )), else 0."""
    if e[i] == "/" and i + 1 < len(e) and e[i + 1] == "/":
        return 3 if i + 2 < len(e) and e[i + 2] in "&|!()" else 2
    return 0


def split_or(e):
    """The terms of a top-level "a || b || c"."""
    parts, depth, i, start = [], 0, 0, 0
    while i < len(e):
        n = _escaped(e, i)
        if n:
            i += n
            continue
        c = e[i]
        if c == "(":
            depth += 1
        elif c == ")":
            depth -= 1
        elif c == "|" and e[i:i + 2] == "||" and depth == 0:
            parts.append(e[start:i].strip())
            i += 2
            start = i
            continue
        i += 1
    parts.append(e[start:].strip())
    return [p for p in parts if p]


def is_atom(term):
    i = 0
    while i < len(term):
        n = _escaped(term, i)
        if n:
            i += n
            continue
        if term[i] in "&|!()":
            return False
        i += 1
    return True


def atoms_of(e):
    """Every tag named in an expression."""
    out, i, start = [], 0, 0
    def flush(j):
        a = e[start:j].strip()
        if a:
            out.append(a)
    while i < len(e):
        n = _escaped(e, i)
        if n:
            i += n
            continue
        if e[i] in "&|!()":
            flush(i)
            i += 1
            start = i
            continue
        i += 1
    flush(len(e))
    return out


def segments(atom):
    """An atom's parts between single slashes, unescaped: "A/B/tag" -> [A, B, tag]."""
    segs, cur, i = [], "", 0
    while i < len(atom):
        n = _escaped(atom, i)
        if n == 3:
            cur += atom[i + 2]
            i += 3
        elif n == 2:
            cur += "/"
            i += 2
        elif atom[i] == "/":
            segs.append(cur.strip())
            cur = ""
            i += 1
        else:
            cur += atom[i]
            i += 1
    segs.append(cur.strip())
    return segs


def is_label_atom(atom):
    last = segments(atom)[-1].lower()
    return last == "label" or last.endswith(" label")


# ---------------------------------------------------------------- files

class File:
    """A file: read once for what the other files need of it (its includes,
    tags and overrides), and again when it is converted (files reach 49 MB)."""

    def __init__(self, path):
        self.path = path
        self.wire_tags = []
        self.wire_all = False
        self.notes = []
        self._tags = None
        self.load()
        d = self.doc
        lib = d.get("library") if isinstance(d.get("library"), dict) else {}
        self.refined = "defaults" in d or (("types" in lib or "tag_aliases" in lib) and "defaults" not in lib and "collections" not in lib)
        self.scenes_key = "scenes" if "scenes" in d else "events" if "events" in d else None
        merged = path.endswith(".virtue.json")
        self.entry_type = "scenes" if merged else "events"
        self.ref_key = "scene" if merged else "event"
        self.hidden = bool((d.get("header") or {}).get("hidden"))
        inc = (d.get("header") or {}).get("include") or []
        self._includes = [i for i in ([inc] if isinstance(inc, dict) else inc) if isinstance(i, dict) and isinstance(i.get("file"), str)]
        self.has_scenes = bool(self.scenes())
        self.overrides = [("scene %d" % i, s["override"]) for i, s in enumerate(self.scenes()) if isinstance(s, dict) and "override" in s]
        self.overrides += [("defaults", e["override"]) for e in self.defaults() if isinstance(e, dict) and "override" in e]
        self.tags()
        self.doc = None

    def load(self):
        raw = open(self.path, "rb").read()
        self.bom = raw.startswith(b"\xef\xbb\xbf")
        text = raw[3:].decode("utf-8") if self.bom else raw.decode("utf-8")
        self.crlf = "\r\n" in text
        self.doc = json.loads(text)

    def scenes(self):
        return self.doc.get(self.scenes_key) or [] if self.scenes_key else []

    def includes(self):
        return self._includes

    def defaults(self):
        return (self.doc.get("library") or {}).get("defaults") or []

    def collections(self):
        return (self.doc.get("library") or {}).get("collections") or {}

    def object_lists(self):
        for e in self.defaults():
            if isinstance(e, dict) and isinstance(e.get("objects"), list):
                yield e["objects"]
        for s in self.scenes():
            if isinstance(s, dict) and isinstance(s.get("objects"), list):
                yield s["objects"]

    def tags(self):
        """Every tag objects, members and scenes of this file carry."""
        if self._tags is None:
            t = set()
            def add(v):
                if isinstance(v, str):
                    t.add(v.strip().lower())
                elif isinstance(v, list):
                    for x in v:
                        if isinstance(x, str):
                            t.add(x.strip().lower())
            for lst in self.object_lists():
                for o in lst:
                    if isinstance(o, dict):
                        add(o.get("tags"))
            for c in self.collections().values():
                for m in (c if isinstance(c, list) else [c]):
                    if isinstance(m, dict):
                        add(m.get("tags"))
            for s in self.scenes():
                if isinstance(s, dict):
                    add(s.get("tags"))
            self._tags = t
        return self._tags


class Tree:
    def __init__(self, root):
        self.root = os.path.abspath(root)
        self.files = {}
        for dp, _, fn in os.walk(self.root):
            for f in sorted(fn):
                if f.endswith(EXT):
                    p = os.path.join(dp, f)
                    try:
                        self.files[os.path.normcase(p)] = File(p)
                    except (ValueError, UnicodeDecodeError) as e:
                        print("UNREADABLE", p, "|", e)

    def included(self, f, inc):
        name = inc["file"]
        p = os.path.join(self.root, name.lstrip("/\\")) if name[:1] in "/\\" else os.path.join(os.path.dirname(f.path), name)
        return self.files.get(os.path.normcase(os.path.normpath(p)))

    def unaliased(self, f, seen=None):
        """f and the files it includes without "as" (their tags are f's own)."""
        seen = seen if seen is not None else []
        if f in seen:
            return seen
        seen.append(f)
        for inc in f.includes():
            if not inc.get("as"):
                g = self.included(f, inc)
                if g is not None:
                    self.unaliased(g, seen)
        return seen

    def closure(self, f, seen=None):
        seen = seen if seen is not None else []
        if f in seen:
            return seen
        seen.append(f)
        for inc in f.includes():
            g = self.included(f, inc)
            if g is not None:
                self.closure(g, seen)
        return seen

    def resolve(self, f, segs):
        """The (file, tag) pairs an atom of f's expressions names."""
        if segs[0] == "**":
            return [(g, segs[-1]) for g in self.closure(f)]
        if len(segs) == 1:
            return [(g, segs[0]) for g in self.unaliased(f)]
        out = []
        for g in self.unaliased(f):
            for inc in g.includes():
                if isinstance(inc.get("as"), str) and inc["as"].strip().lower() == segs[0].lower():
                    h = self.included(g, inc)
                    if h is not None:
                        out += self.resolve(h, segs[1:])
        return out


# ---------------------------------------------------------------- overrides

def read_override(ov, where):
    """(shown, outlined, forced): the three tag expressions of an override list, None where absent."""
    if not isinstance(ov, list) or not ov or ov[0] != {"hidden": True}:
        raise Problem(where + ": override isn't hide-all first")
    shown = outlined = forced = None
    for e in ov[1:]:
        keys = set(e) - {"tags"}
        if keys == {"hidden"} and e["hidden"] is False and shown is None:
            shown = e["tags"]
        elif keys == {"outline"} and e["outline"] is True and outlined is None:
            outlined = e["tags"]
        elif keys == {"show"} and e["show"] is True and forced is None:
            forced = e["tags"]
        else:
            raise Problem(where + ": override entry not understood: " + json.dumps(e)[:120])
    if shown is None:
        raise Problem(where + ": override shows nothing")
    return shown, outlined, forced


def mark_wires(tree):
    """Each tour's outlined tags, marked on the files whose objects carry them."""
    for f in tree.files.values():
        if f.refined:
            continue
        for where, ov in f.overrides:
            try:
                _, outlined, _ = read_override(ov, where)
            except Problem as e:
                f.notes.append("PROBLEM " + str(e))
                continue
            if not outlined:
                continue
            for atom in atoms_of(outlined):
                segs = segments(atom)
                found = False
                for g, tag in tree.resolve(f, segs):
                    if tag == "*":
                        g.wire_all = found = True
                    elif tag.lower() in g.tags():
                        found = True
                        if tag.lower() not in [t.lower() for t in g.wire_tags]:
                            g.wire_tags.append(tag)
                if not found:
                    f.notes.append("%s: outlined tag \"%s\" is on no object" % (where, atom))


# ---------------------------------------------------------------- objects

def label_child(label, where):
    for k in label:
        if k not in LABEL_KEYS:
            raise Problem(where + ": label field \"" + k + "\" has no refined form")
    child = {"type": "text"}
    child.update(label)
    child["line"] = True
    return child


def conv_object(o, where):
    """An object (or a type's use, its "collection" already "type") in the refined form."""
    out, label = {}, None
    for k, v in o.items():
        if k == "functions":
            out["library"] = {"functions": v}
        elif k == "text" and isinstance(v, dict):
            label = v
        elif k == "items" and isinstance(v, list):
            out["objects"] = [conv_object(x, where) if isinstance(x, dict) else x for x in v]
        elif k == "collection":
            out["type"] = v
        else:
            out[k] = v
    if label is not None:
        out.setdefault("objects", []).append(label_child(label, where))
    return out


def fn_name(sig):
    return sig.split("(")[0].strip()


class Types:
    """A file's collections as types, and what each use becomes."""

    def __init__(self, f):
        self.f = f
        cols = f.collections()
        self.members = {n: (c if isinstance(c, list) else [c]) for n, c in cols.items()}
        for n, ms in self.members.items():
            for m in ms:
                if not isinstance(m, dict):
                    raise Problem("collection \"%s\" holds something that isn't an object" % n)
        self.rename = {n: n + " (type)" for n in self.members if n in RESERVED}
        self._chains = {}
        self.fields = {}      # name -> {field: default}
        self.given = {}       # name -> {field: [uses giving it, uses]}
        self.inlined = 0

    def chains(self, name, depth=0):
        """Below a collection: its members' chains (each a list of dicts, outer first); None if one is missing."""
        if name in self._chains:
            return self._chains[name]
        if depth > 8 or name not in self.members:
            return None
        out = []
        for m in self.members[name]:
            if "collection" in m:
                sub = self.chains(m["collection"], depth + 1)
                if sub is None:
                    out = None
                    break
                out += [[m] + ch for ch in sub]
            else:
                out.append([m])
        self._chains[name] = out
        return out

    def below(self, name):
        keys = set()
        for ch in self.chains(name) or []:
            for m in ch:
                keys |= set(m) - {"collection", "type"}
        return keys

    def uses(self):
        for lst in self.f.object_lists():
            for o in lst:
                if isinstance(o, dict) and "collection" in o:
                    yield o
        for ms in self.members.values():
            for m in ms:
                if "collection" in m:
                    yield m

    def plan(self):
        """Which uses are written out, and which fields the types get."""
        self.inline_ids = set()
        for u in self.uses():
            name = u["collection"]
            if self.chains(name) is None:
                raise Problem("no collection named \"%s\"" % name)
            given = set(u) - PLACE
            below = self.below(name)
            clash = given & below & set(HANDED)
            fclash = False
            if isinstance(u.get("functions"), dict):
                names = {fn_name(k) for k in u["functions"]}
                for ch in self.chains(name):
                    for m in ch:
                        if isinstance(m.get("functions"), dict) and names & {fn_name(k) for k in m["functions"]}:
                            fclash = True
            if clash or fclash or ("text" in u and "text" in below):
                self.inline_ids.add(id(u))
                continue
            for k in given - set(HANDED):
                g = self.given.setdefault(name, {}).setdefault(k, [0, 0])
                g[0] += 1
        for u in self.uses():
            if id(u) in self.inline_ids:
                continue
            for k, g in self.given.get(u["collection"], {}).items():
                g[1] += 1
        for name, fs in self.given.items():
            ms = self.members[name]
            for k, (gave, uses) in fs.items():
                if any("collection" in m for m in ms):
                    raise Problem("collection \"%s\": its uses give \"%s\", which a chain of collections can't pass on yet" % (name, k))
                own = [m[k] for m in ms if k in m]
                if own and len(ms) > 1:
                    raise Problem("collection \"%s\": uses replace its members' own \"%s\"" % (name, k))
                if own:
                    default = own[0]
                elif gave == uses:
                    default = None
                else:
                    default = self.entry_default(ms, k)
                    if default is None:
                        raise Problem("collection \"%s\": some uses give \"%s\" and the rest take a default that isn't in the file" % (name, k))
                self.fields.setdefault(name, {})[k] = default

    def entry_default(self, ms, k):
        types = {m.get("type") for m in ms}
        if len(types) != 1 or any("tags" in m for m in ms):
            return None
        for e in self.f.defaults():
            if isinstance(e, dict) and e.get("type") in types and "tags" not in e and k in e:
                return e[k]
        return None

    def name(self, n):
        return self.rename.get(n, n)

    def inline(self, u, where):
        """A use as the one object it made (its collection a single chain)."""
        chains = self.chains(u["collection"])
        if len(chains) != 1:
            raise Problem(where + ": a use that replaces its members' fields, of a collection with several members")
        nodes = [u] + chains[0]                       # (outermost first: its value wins)
        moved = [n for n in nodes if "position" in n or "rotation" in n]
        if len(moved) > 1 and not (len(moved) == 2 and "rotation" not in moved[0] and "position" not in moved[1]):
            raise Problem(where + ": a use to write out is placed at more than one level")
        merged = {}
        for n in nodes:
            for k, v in n.items():
                if k not in ("collection", "type", "tags", "functions", "info") and k not in merged:
                    merged[k] = v
        typ = next(n["type"] for n in reversed(nodes) if "type" in n)
        tags = []
        for n in reversed(nodes):
            t = n.get("tags")
            for x in ([t] if isinstance(t, str) else t or []):
                if x not in tags:
                    tags.append(x)
        fns, sigs = {}, {}
        for n in reversed(nodes):
            for sig, v in (n.get("functions") or {}).items():
                if fn_name(sig) in sigs:
                    del fns[sigs[fn_name(sig)]]
                sigs[fn_name(sig)] = sig
                fns[sig] = v
        out = {}
        for k in u:
            if k == "collection":
                out["type"] = typ
            elif k == "tags":
                out["tags"] = tags if len(tags) > 1 else tags[0]
            elif k == "functions":
                out["functions"] = fns
            elif k in merged:
                out[k] = merged.pop(k)
        out.update(merged)
        if tags and "tags" not in out:
            out["tags"] = tags if len(tags) > 1 else tags[0]
        if fns and "functions" not in out:
            out["functions"] = fns
        self.inlined += 1
        return out

    def convert(self, o, where):
        if "collection" in o:
            if id(o) in self.inline_ids:
                return conv_object(self.inline(o, where), where)
            c = conv_object(o, where)
            c["type"] = self.name(o["collection"])
            return c
        return conv_object(o, where)

    def types(self):
        out = {}
        for n, ms in self.members.items():
            fields = self.fields.get(n)
            new = []
            for i, m in enumerate(ms):
                c = self.convert(m, "collection \"%s\"" % n)
                if fields:
                    for k in fields:
                        c[k] = k
                new.append(c)
            t = {}
            if fields:
                t["fields"] = fields
            t["objects"] = new
            out[self.name(n)] = t
        return out


# ---------------------------------------------------------------- scenes

def move(reach):
    def go(what):
        return ["go(%s[0][%d], %s[1][%d])" % (what, i, what, i) for i in range(3)]
    return {"clock": {"type": "clock", "end": "move_time(%s)" % reach}, "position": go("position"), "focus": go("focus")}


def own_transition(tr, where):
    """A scene's own old transition (not {}) as a camera's."""
    if set(tr) == {"seconds"}:
        m = move(0)
        m["clock"] = {"type": "clock", "end": tr["seconds"]}
        return m
    if set(tr) == {"camera"} and isinstance(tr["camera"], dict):
        c = dict(tr["camera"])
        t = c.pop("time", None)
        clock = {"type": "clock"}
        if isinstance(t, list) and len(t) == 2:
            if t[0] != 0:
                clock["start"] = t[0]
            clock["end"] = t[1]
        elif t is not None:
            clock["end"] = t
        out = {"clock": clock}
        out.update(c)
        return out
    raise Problem(where + ": transition not understood: " + json.dumps(tr)[:120])


def make_show(ov, screen_tags, exclude_edges, where, stats):
    shown, outlined, forced = read_override(ov, where)
    keep_labels = set(a.lower() for a in atoms_of(forced)) if forced else set()
    terms = []
    for t in split_or(shown):
        if is_atom(t) and is_label_atom(t) and t.lower() not in keep_labels:
            stats["label tags left out of show"] += 1
            continue
        terms.append(t)
    objs = " || ".join(terms)
    parts = []
    if objs:
        if exclude_edges or outlined:
            # (shown without their edges; the outlined ones follow, whole)
            parts.append(("(%s)" % objs if len(terms) > 1 else objs) + " && !**/Wireframe")
        else:
            parts += terms
    if outlined:
        parts += split_or(outlined)
    if forced:
        parts += [t for t in split_or(forced) if t not in terms]
    for t in screen_tags:
        if t not in parts:
            parts.append(t)
    if not parts:
        raise Problem(where + ": the scene would show nothing")
    return " || ".join(parts)


def esc(tag):
    out = ""
    for c in tag:
        out += "//" + c if c in "&|!()" else "//" if c == "/" else c
    return out


def conv_scene(s, f, ty, cx, where, entry=False):
    """A scene, a reference or a scenes entry in the refined form."""
    stats = cx["stats"]
    out = {}
    clock = {"type": "clock"}
    objs = []
    slot = {}
    for k in s:
        g = "clock" if k in ("time_before", "time_after", "speed") else "objects" if k in ("hud", "objects") else \
            "camera" if k in ("camera", "transition") else None
        if g and g not in slot:
            slot[g] = k
    hud = s.get("hud") or []
    if "hud" in s and not isinstance(s["hud"], list):
        raise Problem(where + ": \"hud\" isn't a list")
    screen = [conv_object(x, where + ", hud") for x in hud]
    for x in screen:
        if "anchor" not in x:
            # (an empty text that takes the place of the referenced scene's
            # by its tag: a screen object as any, so it gets an anchor)
            if x.get("type") == "text" and x.get("text") == "":
                x["anchor"] = "center"
            else:
                raise Problem(where + ": a HUD item without an anchor")
    world = [ty.convert(o, where) if isinstance(o, dict) else o for o in s.get("objects") or []]
    cam = dict(s["camera"]) if isinstance(s.get("camera"), dict) else None
    if "camera" in s and cam is None:
        raise Problem(where + ": camera not understood")
    tr = s.get("transition")
    if tr is not None and not isinstance(tr, dict):
        raise Problem(where + ": transition not understood")
    if entry:
        if tr == {}:
            raise Problem(where + ": a scenes entry with \"transition\": {}")
        if tr:
            cam = cam or {}
            cam["transition"] = own_transition(tr, where)
    elif cx["default_move"]:
        if tr is None:
            cam = cam or {}
            cam["transition"] = {}
        elif tr != {}:
            cam = cam or {}
            cam["transition"] = own_transition(tr, where)
    elif tr:
        cam = cam or {}
        cam["transition"] = own_transition(tr, where)
    hd = s.get("hud_defaults")
    if hd is not None and hd is not False and hd is not True:
        if "override" in s:
            raise Problem(where + ": hud_defaults tags with an override")
        # (the scenes entry's screen objects with these tags left out: an
        # empty text of the same tag takes their place, as tours do for the
        # color bar's labels -- a "show" would make the world play as a tour)
        drop = [hd] if isinstance(hd, str) else hd
        if cx["default_screen"]:
            have = set()
            for x in screen:
                t = x.get("tags")
                have |= set([t] if isinstance(t, str) else t or [])
            for t in drop:
                if t not in have:
                    screen.append({"type": "text", "tags": t, "text": "", "anchor": "center"})
                    stats["hud_defaults tags -> empty texts"] += 1
    elif hd is False and cx["default_screen"]:
        if "override" not in s:
            raise Problem(where + ": \"hud_defaults\": false without an override, in a file whose scenes entry has screen objects")
    for k, v in s.items():
        if k == "time_before":
            if not isinstance(v, (int, float)):
                raise Problem(where + ": time_before isn't a number")
            # (a reference's clock gives only what it names: its 0 is said;
            # so is a scene's where the scenes entry starts earlier)
            if v != 0 or f.ref_key in s or (not entry and cx["entry_before"]):
                clock["start"] = 0 - v if v != 0 else 0
        elif k == "time_after":
            clock["end"] = v
        elif k == "speed":
            clock["speed"] = v
        elif k in ("hud", "objects", "camera", "transition", "hud_defaults"):
            pass
        elif k == "functions":
            out["library"] = {"functions": v}
        elif k == "override":
            tags = []
            for x in screen:
                t = x.get("tags")
                for y in ([t] if isinstance(t, str) else t or []):
                    if esc(y) not in tags:
                        tags.append(esc(y))
            out["show"] = make_show(v, tags, cx["edges"], where, stats)
            stats["overrides -> show"] += 1
        elif k == "\x00show":
            out["show"] = v
        else:
            out[k] = v
        if slot.get("clock") == k:
            out["clock"] = clock
        if slot.get("objects") == k and (screen or world):
            out["objects"] = screen + world
        if slot.get("camera") == k and cam is not None:
            out["camera"] = cam
    if cam is not None and "camera" not in out:
        out["camera"] = cam
    if (screen or world) and "objects" not in out:
        out["objects"] = screen + world
    return out


# ---------------------------------------------------------------- a file

def convert(f, tree, reach_m, stats):
    f.load()
    try:
        return convert_loaded(f, tree, reach_m, stats)
    finally:
        f.doc = None


def convert_loaded(f, tree, reach_m, stats):
    d = f.doc
    lib = d.get("library") or {}
    for k in lib:
        if k not in ("functions", "defaults", "collections"):
            raise Problem("library field \"%s\" has no refined form" % k)
    ty = Types(f)
    ty.plan()
    scenes = f.scenes()
    closure = tree.closure(f)
    tour = bool(f.overrides)
    edges = any(g.wire_tags or g.wire_all for g in closure)
    default_move = any(isinstance(s, dict) and s.get("transition") == {} for s in scenes)

    # defaults: the units entry joins the scenes entry
    entries, units, scenes_entry = [], None, None
    for i, e in enumerate(f.defaults()):
        if not isinstance(e, dict):
            raise Problem("defaults %d isn't an entry" % i)
        if "type" not in e and "tags" not in e:
            if set(e) - {"units", "scale"} or units is not None:
                raise Problem("defaults %d: an entry without type or tags gives more than units and scale" % i)
            units = e
            entries.append(None)          # (its place, if no scenes entry follows)
        elif e.get("type") == "events" or e.get("type") == "scenes":
            if "tags" not in e:
                if scenes_entry is not None:
                    raise Problem("two untagged scenes entries")
                scenes_entry = e
            entries.append(e)
        else:
            if isinstance(e.get("text"), dict):
                raise Problem("defaults %d: a label style in a defaults entry has no refined form" % i)
            entries.append(conv_object(e, "defaults %d" % i))
    cx = {"stats": stats, "default_move": default_move, "edges": edges and tour,
          "default_screen": bool(scenes_entry and scenes_entry.get("hud")),
          "entry_before": bool(scenes_entry and scenes_entry.get("time_before"))}
    length = ((units or {}).get("units") or {}).get("length", "m")
    new_entries = []
    for e in entries:
        if e is None:
            if scenes_entry is None:
                se = {"type": f.entry_type}
                se.update(units)
                scenes_entry = se
                new_entries.append(("scenes", se, True))
            continue
        if e.get("type") in ("events", "scenes"):
            c = conv_scene(e, f, ty, cx, "defaults (scenes)", entry=True)
            if e is scenes_entry and units is not None:
                head = {"type": c.pop("type")}
                head.update(units)
                head.update(c)
                c = head
            if "tags" in e and "clock" in c:
                raise Problem("a tagged scenes entry gives playback times")
            new_entries.append(("scenes", c, e is scenes_entry))
        else:
            new_entries.append(("object", e, False))
    main = next((c for kind, c, is_main in new_entries if is_main), None)
    if main is None and (default_move or (edges and not tour and not f.hidden and scenes)):
        main = {"type": f.entry_type}
        new_entries.insert(0, ("scenes", main, True))
    if default_move:
        if length not in LENGTH:
            raise Problem("length unit \"%s\": the move's reach can't be worked out" % length)
        scale = (units or {}).get("scale", 1)
        if not isinstance(scale, (int, float)) or scale <= 0:
            raise Problem("\"scale\" %s: the move's reach can't be worked out" % scale)
        reach = float("%.6g" % (reach_m / (LENGTH[length] * scale)))
        cam = dict(main.get("camera") or {})
        if "transition" in cam:
            raise Problem("the scenes entry has a transition, and scenes ask for the standard move")
        cam["transition"] = move(int(reach) if reach == int(reach) else reach)
        main["camera"] = cam
        stats["tours given the standard move"] += 1
    if edges and not tour and not f.hidden and scenes:
        if "show" in main:
            raise Problem("a world with a show of its own includes outlined parts")
        main["show"] = "**/* && !**/Wireframe"
        stats["worlds whose scenes leave out edges"] += 1
        f.notes.append("its scenes get \"show\": \"**/* && !**/Wireframe\" (it includes parts tours outline)")
    out_entries = [c for _, c, _ in new_entries]
    # wireframes: the tags tours outline
    kinds = set()
    def seen(o):
        if isinstance(o, dict) and o.get("type") in ("hexahedron", "tube"):
            kinds.add(o["type"])
    if f.wire_tags or f.wire_all:
        for lst in f.object_lists():
            for o in lst:
                seen(o)
        for ms in ty.members.values():
            for m in ms:
                seen(m)
        for kind in ("hexahedron", "tube"):
            if kind not in kinds:
                continue
            if f.wire_all:
                e = next((x for x in out_entries if x.get("type") == kind and "tags" not in x), None)
                if e is None:
                    out_entries.append({"type": kind, "wireframe": 1})
                else:
                    e["wireframe"] = 1
            else:
                out_entries.append({"type": kind, "tags": f.wire_tags if len(f.wire_tags) > 1 else f.wire_tags[0], "wireframe": 1})
        stats["files given wireframes"] += 1
        f.notes.append("wireframe 1 for " + ("every shape" if f.wire_all else ", ".join(f.wire_tags)))

    new = {}
    for k, v in d.items():
        if k == "library":
            nl = {}
            if "functions" in lib:
                nl["functions"] = lib["functions"]
            types = ty.types()
            if types:
                nl["types"] = types
            if nl:
                new["library"] = nl
            new["defaults"] = out_entries      # (at the top, even when empty: what marks the layout)
        elif k == f.scenes_key:
            new[k] = [conv_scene(s, f, ty, cx, "scene %d" % i) if isinstance(s, dict) else s for i, s in enumerate(v)]
        else:
            new[k] = v
    if "defaults" not in new:
        head = {}
        for k, v in new.items():
            head[k] = v
            if k == "header":
                head["defaults"] = out_entries
        new = head if "defaults" in head else dict(new, defaults=out_entries)
    stats["uses written out"] += ty.inlined
    stats["types given fields"] += len(ty.fields)
    if ty.rename:
        f.notes.append("types renamed: " + ", ".join("%s -> %s" % kv for kv in ty.rename.items()))
    return new


# ---------------------------------------------------------------- writing

def flat(o):
    return json.dumps(o, ensure_ascii=False, separators=(",", ":"))


def big(v):
    """Whether a value is too long for one line (over about 200 characters), cheaply."""
    if isinstance(v, (dict, list)):
        if len(v) > 40:
            return True
        n = 0
        for x in (v.values() if isinstance(v, dict) else v):
            if isinstance(x, (dict, list)):
                if big(x):
                    return True
                n += len(flat(x))
            else:
                n += len(x) if isinstance(x, str) else 8
            if n > 200:
                return True
        return False
    return isinstance(v, str) and len(v) > 200


def write_compact(w, obj, depth):
    """Compact JSON: the file's fields, entries, scenes and objects one per line."""
    if isinstance(obj, dict) and depth < 3 and big(obj):
        w("{")
        for i, (k, v) in enumerate(obj.items()):
            w(("," if i else "") + "\n" + json.dumps(k, ensure_ascii=False) + ":")
            write_compact(w, v, depth + 1)
        w("\n}")
    elif isinstance(obj, list) and len(obj) > 1 and all(isinstance(x, dict) for x in obj):
        w("[")
        for i, x in enumerate(obj):
            w(("," if i else "") + "\n")
            if depth < 3 and any(isinstance(v, list) and len(v) > 1 and all(isinstance(y, dict) for y in v) for v in x.values()):
                write_compact(w, x, depth + 1)
            else:
                w(flat(x))
        w("\n]")
    else:
        w(flat(obj))


def text_of(doc, crlf):
    parts = []
    write_compact(parts.append, doc, 0)
    t = "".join(parts) + "\n"
    return t.replace("\n", "\r\n") if crlf else t


def main(argv):
    args, write, out_dir, reach = [], False, None, 30.0
    i = 0
    while i < len(argv):
        a = argv[i]
        if a == "--write":
            write = True
        elif a == "--out" and i + 1 < len(argv):
            out_dir = argv[i + 1]
            i += 1
        elif a == "--reach" and i + 1 < len(argv):
            reach = float(argv[i + 1])
            i += 1
        else:
            args.append(a)
        i += 1
    if len(args) != 1:
        sys.exit(__doc__)
    tree = Tree(args[0])
    mark_wires(tree)
    import collections
    stats = collections.Counter()
    problems = 0
    for key in sorted(tree.files):
        f = tree.files[key]
        rel = os.path.relpath(f.path, tree.root)
        if f.refined:
            stats["already refined"] += 1
            if out_dir:
                q = os.path.join(out_dir, rel)
                os.makedirs(os.path.dirname(q), exist_ok=True)
                open(q, "wb").write(open(f.path, "rb").read())
            continue
        try:
            new = convert(f, tree, reach, stats)
        except Problem as e:
            problems += 1
            print("PROBLEM", rel, "|", e)
            continue
        stats["converted"] += 1
        for n in f.notes:
            print(rel, "|", n)
        if write or out_dir:
            t = text_of(new, f.crlf)
            json.loads(t)
            q = f.path if write else os.path.join(out_dir, rel)
            os.makedirs(os.path.dirname(q), exist_ok=True)
            open(q, "wb").write((b"\xef\xbb\xbf" if f.bom else b"") + t.encode("utf-8"))
    for k, n in sorted(stats.items()):
        print("%8d  %s" % (n, k))
    print("problems:", problems, "" if write or out_dir else "(dry run)")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
