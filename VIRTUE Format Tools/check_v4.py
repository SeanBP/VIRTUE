#!/usr/bin/env python3
"""Checks converted 4.0.0 files for references that don't resolve
(includes, collections, names in formulas) and for unknown fields, which
stop the app loading a file (Sean 2026-12-26/27), in the format as revised
on 2026-12-28 (vworld_upgrade.py): units/scale in an untagged defaults entry,
params merged into functions, name_tag, no built-in C, reserved names, ** only.

    python check_v4.py <converted root>
"""
import json
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from convert_v4 import tokens, MATH_FUNCS, MATH_CONSTS  # noqa: E402

KNOWN = MATH_FUNCS | MATH_CONSTS | {"smoothstep", "t", "s", "time", "position", "focus"}   # C is not built in (2026-12-28)
RESERVED = MATH_FUNCS | MATH_CONSTS | {"t", "s", "time", "position", "focus", "smoothstep", "info", "Math"}
FORMULA_FIELDS = ("position", "size", "rotation", "color", "thickness", "vertices", "profile", "glow", "arc",
                  "segment", "draw_order")


# Allowed fields (spec 4.0.0 with the 2026-12-26/27 decisions). Anything else stops the load in the app.
# Free-form notes VIRTUE never reads go in "info" (header, events, objects); "source" moved into it (Sean 2026-12-27).
SCENE_TOP = {"header", "library", "objects", "events"}
TOUR_TOP = {"header", "library", "scenes"}
SCENE_HEADER = {"version", "title", "include", "hidden", "info", "finish_text"}   # units/scale: untagged defaults entry
TOUR_HEADER = {"version", "title", "include", "hidden", "camera_editor", "info"}
UNITS = {"length", "time", "energy", "angle"}
INCLUDE = {"file", "as", "position", "rotation", "scale"}     # + "units" for an .fbx
LIBRARY = {"functions", "defaults", "collections"}
OBJECT = {"type", "collection", "name_tag", "tags", "draw_order", "position", "rotation", "functions",
          "time", "color", "info"}
NAME_TAG = {"text", "position"}
UNIT_ENTRY = {"units", "scale"}           # the untagged, untyped defaults entry (worlds)
TOUR_UNIT_ENTRY = {"length", "time"}      # a tour's units (untagged defaults entry)
BY_TYPE = {"spheroid": {"size", "glow", "accept_light"}, "hexahedron": {"vertices", "accept_light"},
           "tube": {"sides", "profile", "arc", "accept_light"},
           "curve": {"thickness", "segment", "glow"}, "token": set(), "name_tag": {"text"},
           "triangle": {"vertices", "accept_light"}, "image": {"file", "size"},
           "model": {"file", "size"}}   # bb719bd; accept_light 2026-12-29; 3D models 0155b3e
IMAGE_EXT = (".png", ".jpg", ".jpeg", ".bmp", ".tga", ".gif", ".psd", ".hdr")
MODEL_EXT = (".fbx", ".obj", ".gltf", ".glb", ".stl", ".ply", ".3mf", ".dae")   # what TriLib reads (ModelFiles)
ANY_TYPE = set().union(*BY_TYPE.values())
DISPLAY = {"text", "speed", "time_before", "time_after", "show_time", "color_bar"}   # "loop" left files 2026-12-29 (Loop button)
EVENT = DISPLAY | {"name", "tags", "units", "scale", "functions", "objects", "info"}
EVENT_REF = DISPLAY | {"event", "tags"}
TEXT = {"title", "body"}
COLOR_BAR = {"show", "scale", "range"}
STOP = {"camera", "objects", "event", "text", "file", "tags", "info", "autoplay_seconds", "wait", "loop"}   # S9; loop = scene setting 2026-12-29
CAMERA = {"position", "focus", "collection", "projection", "time"}
SHOW = {"show", "outline", "name_tags"}
STOP_EVENT = DISPLAY - {"text"}
TOUR_COLOR_BAR = {"show"}   # a tour only turns the bar on or off (Sean 2026-12-27)


def unknown(d, allowed, where, problems):
    if not isinstance(d, dict):
        return
    for k in d:
        if k not in allowed and k != "info":     # info may go in any {} (2026-12-28)
            problems.append("%s: unknown field \"%s\"" % (where, k))


def check_object(o, where, problems, colls, allowed_extra=frozenset()):
    """An object: top level, in an event, a collection member, or what a defaults entry gives."""
    if not isinstance(o, dict):
        return
    t = o.get("type")
    if t is None and isinstance(o.get("collection"), str) and isinstance(colls.get(o["collection"]), dict):
        t = colls[o["collection"]].get("type")
    extra = BY_TYPE.get(t, ANY_TYPE) if isinstance(t, str) else ANY_TYPE
    unknown(o, OBJECT | extra | allowed_extra, where, problems)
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
        if isinstance(o.get("size"), dict):
            problems.append("%s: a 3D model's size can't be keyframes (3D models are static)" % where)
    if "accept_light" in o:
        if not isinstance(o["accept_light"], bool):
            problems.append("%s: \"accept_light\" must be true or false" % where)
        elif o["accept_light"] and "glow" in o:
            problems.append("%s: a glowing object can't accept light" % where)
    if t == "name_tag" and "name_tag" in o:
        problems.append("%s: a name_tag object has no name_tag (name tags don't nest)" % where)
    elif isinstance(o.get("name_tag"), dict):
        unknown(o["name_tag"], NAME_TAG, where + ".name_tag", problems)
    elif "name_tag" in o:
        problems.append("%s: name_tag must be {\"text\", \"position\"}" % where)


def check_text_and_bar(d, where, problems):
    if isinstance(d.get("text"), dict):
        unknown(d["text"], TEXT, where + ".text", problems)
    if isinstance(d.get("color_bar"), dict):
        unknown(d["color_bar"], COLOR_BAR, where + ".color_bar", problems)


def check_fields(rel, j, problems):
    tour = rel.endswith(".vtour.json")
    unknown(j, TOUR_TOP if tour else SCENE_TOP, rel, problems)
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
        for name, c in colls.items():
            unknown(c, STOP | CAMERA | SHOW, "%s: collection \"%s\"" % (rel, name), problems)
        for i, d in enumerate(defaults if isinstance(defaults, list) else [defaults]):
            w = "%s: library.defaults %d" % (rel, i)
            if not isinstance(d, dict):
                continue
            if "tags" in d:
                unknown(d, STOP, w, problems)
            else:
                unknown(d, STOP | {"units"}, w, problems)
                unknown(d.get("units"), TOUR_UNIT_ENTRY, w + ".units", problems)
        for i, s in enumerate(j.get("scenes") or []):
            w = "%s: scene %d" % (rel, i)
            unknown(s, STOP, w, problems)
            if not isinstance(s, dict):
                continue
            unknown(s.get("camera"), CAMERA, w + ".camera", problems)
            unknown(s.get("objects"), SHOW, w + ".objects", problems)
            unknown(s.get("event"), STOP_EVENT, w + ".event", problems)
            check_text_and_bar(s, w, problems)
            if isinstance(s.get("event"), dict) and isinstance(s["event"].get("color_bar"), dict):
                unknown(s["event"]["color_bar"], TOUR_COLOR_BAR, w + ".event.color_bar", problems)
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
            check_text_and_bar(d, w, problems)
        elif kind is None and "tags" not in d:
            unknown(d, UNIT_ENTRY, w + " (the untagged units entry)", problems)
            unknown(d.get("units"), UNITS, w + ".units", problems)
        elif kind is None:
            unknown(d, EVENT | OBJECT | ANY_TYPE, w, problems)
        else:
            check_object(d, w, problems, colls)
        for k, o in enumerate(d.get("objects") or [] if kind in ("events", None) else []):
            check_object(o, "%s.objects %d" % (w, k), problems, colls)
    for k, o in enumerate(j.get("objects") or []):
        check_object(o, "%s: object %d" % (rel, k), problems, colls)
    for i, e in enumerate(j.get("events") or []):
        w = "%s: event %d" % (rel, i)
        if isinstance(e, dict) and "event" in e:
            unknown(e, EVENT_REF, w + " (reference)", problems)
        else:
            unknown(e, EVENT, w, problems)
        if not isinstance(e, dict):
            continue
        unknown(e.get("units"), UNITS, w + ".units", problems)
        check_text_and_bar(e, w, problems)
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


def main(root):
    problems = []
    files = {}
    for d, _, fs in os.walk(root):
        for f in fs:
            if f.endswith((".vworld.json", ".vtour.json")):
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
        h = j.get("header") or {}
        for inc in h.get("include") or []:
            target = resolve(rel, inc["file"])
            if target not in files:
                problems.append("%s: include %s not found" % (rel, inc["file"]))
        lib = j.get("library") or {}
        check_fields(rel, j, problems)
        if rel.endswith(".vtour.json"):
            continue
        colls = lib.get("collections") or {}
        params = set()
        funcs = {k.split("(")[0] for k in (lib.get("functions") or {})}
        objs = []   # (object, the functions it can call)

        def walk(o, fs):
            if isinstance(o, dict):
                objs.append((o, fs))
                for v in o.values():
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
            c = o.get("collection")
            if isinstance(c, str) and c not in colls and c != "nowhere":
                problems.append("%s: collection \"%s\" not in library" % (rel, c))
            for f in FORMULA_FIELDS:
                for text in strings(o.get(f)):
                    if text.startswith("#"):
                        continue    # a color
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
