#!/usr/bin/env python3
"""Checks 4.0.0 files for references that don't resolve (includes,
collections, names in formulas) and for fields the app refuses, which stop
it loading a file, in the format as revised through 2026-12-31: objects
only in events and {"type": "events"} defaults entries, no titles or event
names, "hud" lists (texts and images) in place of event text and the color
bar, "text" labels and text objects (with size and color), tag
expressions in tours, keyframes only as function bodies.

    python check_v4.py <root>
"""
import json
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from convert_v4 import tokens, MATH_FUNCS, MATH_CONSTS  # noqa: E402

KNOWN = MATH_FUNCS | MATH_CONSTS | {"t", "s", "time", "position", "focus"}   # C (2026-12-28) and smoothstep (2026-12-31) are not built in
RESERVED = MATH_FUNCS | MATH_CONSTS | {"t", "s", "time", "position", "focus", "info", "Math"}
FORMULA_FIELDS = ("position", "size", "rotation", "color", "thickness", "vertices", "profile", "glow", "arc",
                  "segment", "draw_order")


# Allowed fields. Anything else stops the load in the app. Free-form notes VIRTUE never reads go in "info".
SCENE_TOP = {"header", "library", "events"}                  # objects live in events (2026-12-31)
TOUR_TOP = {"header", "library", "scenes"}
SCENE_HEADER = {"version", "include", "hidden", "info", "finish_text", "camera_editor"}   # no title (2026-12-31); units/scale: untagged defaults entry
TOUR_HEADER = {"version", "include", "hidden", "camera_editor", "info"}
UNITS = {"length", "time", "angle"}                          # no energy unit (2026-12-31)
INCLUDE = {"file", "as", "position", "rotation", "scale"}     # + "units" for an .fbx
LIBRARY = {"functions", "defaults", "collections"}
OBJECT = {"type", "collection", "text", "tags", "draw_order", "position", "rotation", "functions",
          "time", "color", "info"}
LABEL = {"text", "tags", "position", "size", "color", "bubble"}   # an object's "text" as a dict
ENTRY_LABEL = {"position", "size", "color", "bubble"}         # a defaults entry's "text"
UNIT_ENTRY = {"units", "scale"}           # the untagged, untyped defaults entry (worlds)
TOUR_UNIT_ENTRY = {"length", "time"}      # a tour's units (untagged defaults entry)
BY_TYPE = {"spheroid": {"size", "glow", "accept_light"}, "hexahedron": {"vertices", "accept_light"},
           "tube": {"sides", "profile", "arc", "accept_light"},
           "curve": {"thickness", "segment", "glow"}, "token": set(), "text": {"size", "bubble"},
           "triangle": {"vertices", "accept_light"}, "image": {"file", "size"},
           "model": {"file", "size", "accept_light"}}
IMAGE_EXT = (".png", ".jpg", ".jpeg", ".bmp", ".tga", ".gif", ".psd", ".hdr")
MODEL_EXT = (".fbx", ".obj", ".gltf", ".glb", ".stl", ".ply", ".3mf", ".dae")   # what TriLib reads (ModelFiles)
ANY_TYPE = set().union(*BY_TYPE.values())
PLAYBACK = {"speed", "time_before", "time_after"}
EVENT = PLAYBACK | {"tags", "units", "scale", "functions", "objects", "info", "hud", "hud_defaults", "camera", "override", "transition"}
EVENT_REF = PLAYBACK | {"event", "tags", "hud", "hud_defaults", "info", "camera", "override", "transition"}
SCENE_CAMERA = {"position", "focus", "projection"}    # a scene's camera (tours merged into worlds, 2026-12-31)
TRANSITION = {"seconds", "camera", "info"}            # how a scene is arrived at; camera: a path
PATH_CAMERA = {"position", "focus", "time"}
OVERRIDE = {"tags", "hidden", "outline", "show", "info"}
HUD_TEXT = {"type", "tags", "text", "anchor", "position", "size", "color", "width", "bubble"}
HUD_IMAGE = {"type", "tags", "file", "anchor", "position", "size", "color", "items"}
HUD_ANCHORS = {"top_left", "top", "top_right", "left", "center", "right", "bottom_left", "bottom", "bottom_right"}
TEXT = {"title", "body"}
STOP = {"camera", "objects", "event", "text", "tags", "info", "autoplay_seconds", "wait", "loop"}
CAMERA = {"position", "focus", "collection", "projection", "time"}
SHOW = {"show", "outline"}                 # one tag expression each (2026-12-31)
STOP_EVENT = PLAYBACK | {"hud"}
GONE = {   # fields the app refuses with their own message
    "name_tag": "\"name_tag\" is \"text\" now", "show_time": "show_time is gone (the clock is a HUD text tagged \"Clock\")",
    "color_bar": "color_bar is gone (HUD images)", "title": "titles are gone (a HUD text, or a scene's text.title)",
    "name": "names are gone (labels are \"text\"; events go by tags)", "name_tags": "name_tags is gone (objects.show picks labels)",
}


def unknown(d, allowed, where, problems):
    if not isinstance(d, dict):
        return
    for k in d:
        if k in allowed or k == "info":     # info may go in any {} (2026-12-28)
            continue
        problems.append("%s: %s" % (where, GONE[k]) if k in GONE else "%s: unknown field \"%s\"" % (where, k))


def has_keys(v):
    return isinstance(v, dict) and "keys" in v or isinstance(v, list) and any(has_keys(x) for x in v)


def check_color(v, where, problems):
    if isinstance(v, str) and v.strip().startswith("#"):
        if not re.fullmatch(r"#([0-9a-fA-F]{6}|[0-9a-fA-F]{8})", v.strip()):
            problems.append("%s: color \"%s\" must be #rrggbb or #rrggbbaa" % (where, v))
    elif isinstance(v, list) and len(v) not in (3, 4):
        problems.append("%s: a color is [r, g, b] or [r, g, b, a]" % where)


def check_label_style(d, where, problems):
    for k in ("size", "color"):
        if has_keys(d.get(k)) or isinstance(d.get(k), str) and re.search(r"\bt\b", d[k]):
            problems.append("%s: a label's %s can't change with time" % (where, k))
    if isinstance(d.get("size"), (int, float)) and not d["size"] > 0:
        problems.append("%s: a label's size must be more than 0" % where)
    if "color" in d:
        check_color(d["color"], where + ".color", problems)


def check_object(o, where, problems, colls, entry=False):
    """An object: in an event or events entry, a collection member, or what a defaults entry gives."""
    if not isinstance(o, dict):
        return
    t = o.get("type")
    if t is None and isinstance(o.get("collection"), str) and isinstance(colls.get(o["collection"]), dict):
        t = colls[o["collection"]].get("type")
    extra = BY_TYPE.get(t, ANY_TYPE) if isinstance(t, str) else ANY_TYPE
    unknown(o, OBJECT | extra, where, problems)
    if t == "name_tag":
        problems.append("%s: type \"name_tag\" is \"text\" now" % where)
    for k, v in o.items():
        if k not in ("functions", "info", "text") and has_keys(v):
            problems.append("%s: keyframes in \"%s\" (keyframes go in a function: \"%s_keys\": {\"keys\": ...})" % (where, k, k))
    if "color" in o and t != "text":
        check_color(o["color"], where + ".color", problems)
    if t == "triangle" and "vertices" in o:
        v = o["vertices"]
        if not (isinstance(v, list) and len(v) == 3 and all(isinstance(c, list) and len(c) == 3 for c in v)):
            problems.append("%s: a triangle needs 3 \"vertices\", each [x, y, z]" % where)
    if t == "image":
        f = o.get("file")
        if not isinstance(f, str) or not f.strip():
            problems.append("%s: an image needs a \"file\" (its picture)" % where)
        elif "\\" in f or not f.strip().lower().endswith(IMAGE_EXT):
            problems.append("%s: image file \"%s\" must use \"/\" and be one of %s" % (where, f, " ".join(IMAGE_EXT)))
        sz = o.get("size")
        if isinstance(sz, list) and len(sz) != 2:
            problems.append("%s: an image's \"size\" is its width or [width, height]" % where)
    if t == "model":
        f = o.get("file")
        if not isinstance(f, str) or not f.strip():
            problems.append("%s: a 3D model needs a \"file\" (its 3D model file)" % where)
        elif "\\" in f or not f.strip().lower().endswith(MODEL_EXT):
            problems.append("%s: 3D model file \"%s\" must use \"/\" and be one of %s" % (where, f, " ".join(MODEL_EXT)))
    if "accept_light" in o:
        if not isinstance(o["accept_light"], bool):
            problems.append("%s: \"accept_light\" must be true or false" % where)
        elif o["accept_light"] and "glow" in o:
            problems.append("%s: a glowing object can't accept light" % where)
    lab = o.get("text")
    if t == "text" and not entry:
        if not (isinstance(lab, str) and lab.strip()):
            problems.append("%s: a text object needs \"text\" (a string)" % where)
        if "collection" in o:
            problems.append("%s: a text object can't be a collection's" % where)
        check_label_style(o, where, problems)
    elif isinstance(lab, dict):
        unknown(lab, ENTRY_LABEL if entry else LABEL, where + ".text", problems)
        if not entry and not (isinstance(lab.get("text"), str) and lab["text"].strip()):
            problems.append("%s: a label (\"text\") needs its text" % where)
        check_label_style(lab, where + ".text", problems)
    elif lab is not None and not (isinstance(lab, str) and not entry):
        problems.append("%s: \"text\" (a label) must be a string or {\"text\", \"tags\", \"position\", \"size\", \"color\"}" % where
                        if not entry else "%s: a defaults entry's \"text\" gives only position, size and color" % where)


def check_hud(items, where, problems):
    if items is None:
        return
    if not isinstance(items, list):
        problems.append("%s: \"hud\" is a list of items" % where)
        return
    for i, it in enumerate(items):
        w = "%s %d" % (where, i)
        if not isinstance(it, dict):
            problems.append("%s: a HUD item is {...}" % w)
            continue
        kind = it.get("type")
        if kind == "name_tag":
            problems.append("%s: HUD type \"name_tag\" is \"text\" now" % w)
        elif kind not in ("text", "image"):
            problems.append("%s: a HUD item's type is \"text\" or \"image\"" % w)
        unknown(it, HUD_IMAGE if kind == "image" else HUD_TEXT, w, problems)
        if "anchor" in it and it["anchor"] not in HUD_ANCHORS:
            problems.append("%s: anchor \"%s\" is not one of %s" % (w, it["anchor"], ", ".join(sorted(HUD_ANCHORS))))
        if "color" in it:
            check_color(it["color"], w + ".color", problems)
        if kind == "image":
            check_hud(it.get("items"), w + ".items", problems)


def check_event_part(d, where, problems):
    if "hud" in d:
        check_hud(d["hud"], where + ".hud", problems)
    if "hud_defaults" in d and not (isinstance(d["hud_defaults"], (bool, str)) or
                                    (isinstance(d["hud_defaults"], list) and all(isinstance(x, str) for x in d["hud_defaults"]))):
        problems.append("%s: hud_defaults is true, false, a tag or a list of tags" % where)
    if "camera" in d:
        if isinstance(d["camera"], dict):
            unknown(d["camera"], SCENE_CAMERA, where + ".camera", problems)
        else:
            problems.append("%s: camera is an object {position, focus, projection}" % where)
    if "transition" in d:
        tr = d["transition"]
        if not isinstance(tr, dict):
            problems.append("%s: transition is an object: {}, {seconds} or {camera}" % where)
        else:
            unknown(tr, TRANSITION, where + ".transition", problems)
            sec = tr.get("seconds")
            if "seconds" in tr and not (isinstance(sec, (int, float)) and not isinstance(sec, bool) and sec > 0):
                problems.append("%s.transition: seconds is a number above 0" % where)
            if "seconds" in tr and "camera" in tr:
                problems.append("%s.transition: seconds or camera, not both" % where)
            if "camera" in tr:
                if isinstance(tr["camera"], dict):
                    unknown(tr["camera"], PATH_CAMERA, where + ".transition.camera", problems)
                else:
                    problems.append("%s.transition: camera is an object {position, focus, time}" % where)
    if "override" in d:
        if not isinstance(d["override"], list):
            problems.append("%s: override is a list of entries" % where)
        else:
            for k, o in enumerate(d["override"]):
                w = "%s.override %d" % (where, k)
                if not isinstance(o, dict):
                    problems.append(w + ": an entry is an object")
                    continue
                unknown(o, OVERRIDE, w, problems)
                if not any(x in o for x in ("hidden", "outline", "show")):
                    problems.append(w + ": gives hidden, outline or show")
                for b in ("hidden", "outline"):
                    if b in o and not isinstance(o[b], bool):
                        problems.append("%s: %s is true or false" % (w, b))
                if "show" in o and o["show"] is not True:
                    problems.append(w + ": show can only be true")
                if "tags" in o and not (isinstance(o["tags"], str) and o["tags"].strip()):
                    problems.append(w + ": tags is a tag expression (a string)")


def internal_names(v, key=None):
    """A .virtue.json as the app reads it (SceneFormat.InternalNames): keys "scenes" -> "events",
    "scene" -> "event", and a "type" of "scenes" -> "events"."""
    if isinstance(v, dict):
        out = {}
        for k, x in v.items():
            nk = {"scenes": "events", "scene": "event"}.get(k, k)
            out[nk] = "events" if k == "type" and x == "scenes" else internal_names(x, k)
        return out
    if isinstance(v, list):
        return [internal_names(x) for x in v]
    return v


def check_fields(rel, j, problems):
    tour = rel.endswith(".vtour.json")
    unknown(j, TOUR_TOP if tour else SCENE_TOP, rel, problems)
    if not tour and "objects" in j:
        problems.append("%s: top-level \"objects\" are gone (objects live in events or {\"type\": \"events\"} defaults entries)" % rel)
    h = j.get("header") or {}
    unknown(h, TOUR_HEADER if tour else SCENE_HEADER, rel + ": header", problems)
    for i, inc in enumerate(h.get("include") or []):
        fbx = isinstance(inc, dict) and str(inc.get("file", "")).lower().endswith(".fbx")
        unknown(inc, INCLUDE | ({"units"} if fbx else set()), "%s: include %d" % (rel, i), problems)
        if fbx:
            unknown(inc.get("units"), UNITS, "%s: include %d.units" % (rel, i), problems)
    lib = j.get("library") or {}
    unknown(lib, LIBRARY, rel + ": library", problems)
    colls = lib.get("collections") or {}
    defaults = lib.get("defaults") or []
    if tour:
        def stop(s, w):
            unknown(s, STOP | ({"units"} if w.endswith("(units)") else set()), w, problems)
            if not isinstance(s, dict):
                return
            cam = s.get("camera")
            unknown(cam, CAMERA, w + ".camera", problems)
            if isinstance(cam, dict):
                for k in ("position", "focus"):
                    if has_keys(cam.get(k)):
                        problems.append("%s.camera.%s: keyframes go in the tour's library.functions (named here)" % (w, k))
            objs = s.get("objects")
            unknown(objs, SHOW, w + ".objects", problems)
            if isinstance(objs, dict):
                for k in ("show", "outline"):
                    if k in objs and not isinstance(objs[k], str):
                        problems.append("%s.objects.%s is one tag expression (a string)" % (w, k))
            ev = s.get("event")
            unknown(ev, STOP_EVENT, w + ".event", problems)
            if isinstance(ev, dict) and "hud" in ev and not (isinstance(ev["hud"], bool) or isinstance(ev["hud"], list)):
                problems.append("%s.event.hud is true, false or a list of tags to hide" % w)
            if isinstance(s.get("text"), dict):
                unknown(s["text"], TEXT, w + ".text", problems)
        for name, c in colls.items():
            stop(c, "%s: collection \"%s\"" % (rel, name))
        for i, d in enumerate(defaults if isinstance(defaults, list) else [defaults]):
            if not isinstance(d, dict):
                continue
            if "tags" in d:
                stop(d, "%s: library.defaults %d" % (rel, i))
            else:
                stop(d, "%s: library.defaults %d (units)" % (rel, i))
                unknown(d.get("units"), TOUR_UNIT_ENTRY, "%s: library.defaults %d.units" % (rel, i), problems)
        for i, s in enumerate(j.get("scenes") or []):
            stop(s, "%s: scene %d" % (rel, i))
        return
    for name, c in colls.items():
        for m in (c if isinstance(c, list) else [c]):
            check_object(m, "%s: collection \"%s\"" % (rel, name), problems, colls)
    for i, d in enumerate(defaults):
        w = "%s: library.defaults %d" % (rel, i)
        if not isinstance(d, dict):
            continue
        kind = d.get("type")
        if kind == "events":
            unknown(d, EVENT | {"type"}, w, problems)
            check_event_part(d, w, problems)
            for k, o in enumerate(d.get("objects") or []):
                check_object(o, "%s.objects %d" % (w, k), problems, colls)
        elif kind is None and "tags" not in d:
            unknown(d, UNIT_ENTRY, w + " (the untagged units entry)", problems)
            unknown(d.get("units"), UNITS, w + ".units", problems)
        else:
            check_object(d, w, problems, colls, entry=True)
    for i, e in enumerate(j.get("events") or []):
        w = "%s: event %d" % (rel, i)
        if isinstance(e, dict) and "event" in e:
            unknown(e, EVENT_REF, w + " (reference)", problems)
        else:
            unknown(e, EVENT, w, problems)
        if not isinstance(e, dict):
            continue
        unknown(e.get("units"), UNITS, w + ".units", problems)
        check_event_part(e, w, problems)
        for k, o in enumerate(e.get("objects") or []):
            check_object(o, "%s, object %d" % (w, k), problems, colls)


def names_in(text):
    out = set()
    toks = tokens(text)
    for i, tok in enumerate(toks):
        if tok[0].isalpha() or tok[0] == "_":
            name = tok[5:] if tok.startswith("Math.") else tok
            out.add(name)
    return out


def text_formulas(text):
    """The formulas of a text's "{formula}" / "{formula:N}" / "{formula:eN}" ({{ and }} literal)."""
    out = []
    for m in re.finditer(r"(?<!\{)\{(?!\{)([^{}]*)\}", text.replace("{{", "\0\0").replace("}}", "\0\0")):
        f = re.sub(r":e?\d+\s*$", "", m.group(1))
        out.append(f)
    return out


def strings(v):
    if isinstance(v, str):
        yield v
    elif isinstance(v, list):
        for x in v:
            yield from strings(x)


def resolve(rel, ref):
    """An include path as a path from the checked folder: relative to the file's folder, or from the root
    when it starts with "/" (or "app:/" / "user:/", both read as the checked folder)."""
    for root_prefix in ("app:/", "user:/", "/"):
        if ref.startswith(root_prefix):
            return os.path.normpath(ref[len(root_prefix):]).replace("\\", "/")
    return os.path.normpath(os.path.join(os.path.dirname(rel), ref)).replace("\\", "/")


def check_keys_body(k, body, rel, problems):
    """A key function's body: {"keys": [[t, v...], ...], "interp"}; times increasing."""
    unknown(body, {"keys", "interp"}, "%s: function %s" % (rel, k), problems)
    if body.get("interp", "spline") not in ("spline", "linear"):
        problems.append("%s: function %s: interp is \"spline\" or \"linear\"" % (rel, k))
    keys = body.get("keys")
    if not isinstance(keys, list) or not keys:
        problems.append("%s: function %s: \"keys\" is a list of [t, value...] rows" % (rel, k))
        return
    if "(" in k and k[k.find("(") + 1:k.rfind(")")].count(",") > 0:
        problems.append("%s: function %s: key functions take at most one argument" % (rel, k))
    last = None
    for row in keys:
        if not isinstance(row, list) or not row:
            problems.append("%s: function %s: each key is [t, value...]" % (rel, k))
            return
        if isinstance(row[0], (int, float)):
            if last is not None and not row[0] > last:
                problems.append("%s: function %s: key times must increase" % (rel, k))
                return
            last = row[0]


def main(root):
    problems = []
    files = {}
    for d, _, fs in os.walk(root):
        for f in fs:
            if f.endswith((".virtue.json", ".vworld.json", ".vtour.json")):
                p = os.path.join(d, f)
                files[os.path.relpath(p, root).replace("\\", "/")] = p
    for rel, p in sorted(files.items()):
        def pairs(kv, rel=rel):
            seen = set()
            for k, _ in kv:
                if k in seen:
                    problems.append("%s: \"%s\" twice in one map" % (rel, k))
                seen.add(k)
            return dict(kv)
        j = json.load(open(p, encoding="utf-8-sig"), object_pairs_hook=pairs)
        if rel.endswith(".virtue.json"):
            j = internal_names(j)
        h = j.get("header") or {}
        for inc in h.get("include") or []:
            target = resolve(rel, inc["file"])
            if target not in files:
                problems.append("%s: include %s not found" % (rel, inc["file"]))
        lib = j.get("library") or {}
        check_fields(rel, j, problems)
        if rel.endswith(".vtour.json"):
            for k, body in (lib.get("functions") or {}).items():
                if isinstance(body, dict):
                    check_keys_body(k, body, rel, problems)
            continue
        colls = lib.get("collections") or {}
        params = set()
        funcs = {k.split("(")[0] for k in (lib.get("functions") or {})}
        objs = []   # (object, the functions it can call)

        def walk(o, fs):
            if isinstance(o, dict):
                objs.append((o, fs))
                for k, v in o.items():
                    if k != "functions":
                        walk(v, fs)
            elif isinstance(o, list):
                for v in o:
                    walk(v, fs)
        # An event's own "functions" are visible only inside that event.
        event_fns = []
        for k, v in j.items():
            if k != "events":
                walk(v, funcs)
        for e in j.get("events") or []:
            own = e.get("functions") if isinstance(e, dict) and isinstance(e.get("functions"), dict) else {}
            fs = funcs | {n.split("(")[0] for n in own}
            event_fns.append((own, fs))
            walk(e, fs)
        for o, _ in objs:    # an object's own named values reach its collection's formulas (as params did)
            if isinstance(o.get("functions"), dict):
                params |= {n.split("(")[0] for n in o["functions"]}
        for o, fs in objs:
            if isinstance(o.get("functions"), dict):
                fs = fs | {n.split("(")[0] for n in o["functions"]}
                for k, body in o["functions"].items():
                    if isinstance(body, dict):
                        check_keys_body(k, body, rel, problems)
            c = o.get("collection")
            if isinstance(c, str) and c not in colls and c != "nowhere":
                problems.append("%s: collection \"%s\" not in library" % (rel, c))
            texts = []
            for f in FORMULA_FIELDS:
                for text in strings(o.get(f)):
                    if text.startswith("#"):
                        continue    # a color
                    texts.append((f, text))
            for lt in [o.get("text")] + ([o["text"].get("text")] if isinstance(o.get("text"), dict) else []):
                if isinstance(lt, str):
                    texts += [("text", x) for x in text_formulas(lt)]
            for f, text in texts:
                if "^" in text:
                    problems.append("%s: \"^\" in %s \"%s\" (powers are **)" % (rel, f, text[:60]))
                bad = names_in(text) - KNOWN - params - fs
                if bad:
                    problems.append("%s: unknown %s in %s \"%s\"" % (rel, sorted(bad), f, text[:60]))
        for fns, fs in [(lib.get("functions") or {}, funcs)] + event_fns:
            for k, body in fns.items():
                hd = k[:k.find("(")] if "(" in k else k
                argl = [a.split("=")[0].strip() for a in k[k.find("(") + 1:k.rfind(")")].split(",")] if "(" in k else []   # (name=default)
                for nm in [hd.strip()] + [a for a in argl if a]:
                    if nm in RESERVED:
                        problems.append("%s: function %s uses the reserved name %s" % (rel, k, nm))
                if isinstance(body, dict):
                    check_keys_body(k, body, rel, problems)
                    continue
                if not isinstance(body, str):
                    continue
                args = set(argl)
                bad = names_in(body) - KNOWN - params - fs - args
                if bad:
                    problems.append("%s: function %s uses unknown %s" % (rel, k, sorted(bad)))
    shown = {}
    for p in problems:
        key = p.split(":")[0]
        shown[key] = shown.get(key, 0) + 1
        if shown[key] <= 3:
            print(p)
    print("%d files, %d problems" % (len(files), len(problems)))
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1]))
