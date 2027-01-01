"""Convert a 4.0.0 tour (NAME.vtour.json) into a world file (NAME.virtue.json).

A tour becomes a world file that includes the tour's world without "as"
(its objects, scenes and tags come in under the new file's own names). Each
tour scene becomes one scene of the new file:

  - a scene whose objects.show / objects.outline pick one of the world's
    scenes (by its tags) becomes a reference to it: {"scene": "TAG", ...};
  - a scene that picks none becomes a scene of its own with no objects;
  - objects.show  -> "override": [{"hidden": true}, {"tags": SHOW, "hidden": false, "show": true}]
    (its labels show whatever the Name Tags button says, as in old tours)
  - objects.outline -> {"tags": OUTLINE, "outline": true}
  - text {title, body} -> HUD texts tagged "Title" and "Text";
  - event.hud false -> "hud_defaults": false; event.hud [tags] -> "hud_defaults": [tags];
  - event time_before / speed / time_after -> the scene's own;
  - autoplay_seconds -> time_after = seconds * speed;
  - wait / loop dropped (playback is menu only);
  - camera: positions and focus from the tour's length unit into the world's
    (its length unit times its scale); transition times into seconds.

The tour's library.defaults are resolved per scene (tagged entries over
untagged ones) and written out on each scene. The tour's library functions
and params are kept.

Usage:
  python tour_to_world.py TOUR.vtour.json [...] [--write] [--keep-old-include] [--mobile]
  python tour_to_world.py FOLDER [--write]          (every *.vtour.json under it)

Without --write it prints what it would write and every warning. With
--write it writes NAME.virtue.json beside the tour; the tour itself is left
for the caller to retire. --keep-old-include keeps the include's .vworld.json
name (by default it is renamed to .virtue.json, as upgrade_v4_names.py
renames the files). --mobile writes the tour text at the sizes of Mobile's
old tour text box (larger, for phones).
"""

# The tour text (title, text) sizes and text width, in the screen's short
# side: the desktop editions' old tour text box, or Mobile's (--mobile).
TEXT_SIZES = {"title": 0.039, "text": 0.03, "width": 0.8}
MOBILE_TEXT_SIZES = {"title": 0.048, "text": 0.048, "width": 1.37}
import json
import os
import re
import sys

LENGTH_UNITS = {
    "m": 1.0, "metre": 1.0, "meter": 1.0, "metres": 1.0, "meters": 1.0,
    "km": 1e3, "cm": 1e-2, "mm": 1e-3, "um": 1e-6, "µm": 1e-6, "nm": 1e-9,
    "fm": 1e-15, "pm": 1e-12, "au": 1.495978707e11, "AU": 1.495978707e11,
    "ly": 9.4607304725808e15, "pc": 3.0856775814913673e16, "kpc": 3.0856775814913673e19,
    "Mpc": 3.0856775814913673e22, "Gpc": 3.0856775814913673e25,
    "R_earth": 6.371e6, "R_sun": 6.957e8, "R_jup": 7.1492e7,
}
TIME_UNITS = {"s": 1.0, "ms": 1e-3, "us": 1e-6, "µs": 1e-6, "ns": 1e-9, "ps": 1e-12, "fs": 1e-15,
              "min": 60.0, "h": 3600.0, "hr": 3600.0, "d": 86400.0, "day": 86400.0,
              "yr": 3.15576e7, "year": 3.15576e7, "kyr": 3.15576e10, "Myr": 3.15576e13, "Gyr": 3.15576e16}


class Problem(Exception):
    pass


def length_m(unit, where):
    if unit is None:
        return 1.0
    if unit in LENGTH_UNITS:
        return LENGTH_UNITS[unit]
    raise Problem(where + ": unknown length unit " + json.dumps(unit) + " (add it to LENGTH_UNITS)")


def time_s(unit, where):
    if unit is None:
        return 1.0
    if unit in TIME_UNITS:
        return TIME_UNITS[unit]
    raise Problem(where + ": unknown time unit " + json.dumps(unit) + " (add it to TIME_UNITS)")


# ---- tag expressions (TagExpression.cs): atoms and their place in the text

def expr_atoms(text):
    """(start, end) of each tag in a tag expression, as TagExpression.Parse reads it."""
    spans = []
    i, n, depth, expect = 0, len(text), 0, True
    while i < n:
        c = text[i]
        if c.isspace():
            i += 1
            continue
        if expect:
            if c == "!":
                i += 1
                continue
            if c == "(":
                depth += 1
                i += 1
                continue
            start = i
            while i < n:
                d = text[i]
                if d == "/" and i + 2 < n and text[i + 1] == "/" and text[i + 2] in "&|!()":
                    i += 3
                    continue
                if d == "/" and i + 1 < n and text[i + 1] == "/":
                    i += 2
                    continue
                if d in "&|" and i + 1 < n and text[i + 1] == d:
                    break
                if d == ")" and depth > 0:
                    break
                i += 1
            end = i
            while end > start and text[end - 1].isspace():
                end -= 1
            spans.append((start, end))
            expect = False
            continue
        if c == ")":
            depth -= 1
            i += 1
            continue
        if c in "&|" and i + 1 < n and text[i + 1] == c:
            expect = True
            i += 2
            continue
        raise Problem("tag expression " + json.dumps(text) + ": unexpected " + json.dumps(c))
    return spans


def decode_atom(raw):
    """A tag as written in an expression -> the reference (expression escapes off, "//" kept)."""
    out, i = [], 0
    while i < len(raw):
        if raw[i] == "/" and i + 2 < len(raw) and raw[i + 1] == "/" and raw[i + 2] in "&|!()":
            out.append(raw[i + 2])
            i += 3
        elif raw[i] == "/" and i + 1 < len(raw) and raw[i + 1] == "/":
            out.append("//")
            i += 2
        else:
            out.append(raw[i])
            i += 1
    return "".join(out)


def encode_atom(ref):
    """A reference -> a tag as an expression writes it."""
    return re.sub(r"(?<!/)([&|!()])", r"//\1", ref)


def split_ref(r):
    """SceneFormat.SplitRef: "/" separates, "//" is a slash of the label's own."""
    segs, cur, i = [], [], 0
    while i < len(r):
        if r[i] == "/":
            if i + 1 < len(r) and r[i + 1] == "/":
                cur.append("/")
                i += 2
                continue
            segs.append("".join(cur))
            cur = []
        else:
            cur.append(r[i])
        i += 1
    segs.append("".join(cur))
    return segs


def esc(label):
    return label.replace("/", "//")


def strip_alias(expr, alias):
    """The tour's own name for its file taken off each tag ("N/x" -> "x", "N/*" -> "*")."""
    if not alias or not isinstance(expr, str):
        return expr
    out, last = [], 0
    for s, e in expr_atoms(expr):
        ref = decode_atom(expr[s:e])
        segs = split_ref(ref)
        if len(segs) > 1 and segs[0] == alias:
            ref = "/".join(esc(x) for x in segs[1:])
            out.append(expr[last:s])
            out.append(encode_atom(ref))
            last = e
    out.append(expr[last:])
    return "".join(out)


def positive_atoms(expr):
    """Tags not under "!" (a rough reading, as Selects uses: atoms right after "!" or "!(" skipped)."""
    atoms = []
    for s, e in expr_atoms(expr):
        before = expr[:s].rstrip()
        negated = before.endswith("!")
        if not negated:
            # (inside "!(...)": count the open groups after the last "!(")
            k = before.rfind("!(")
            if k >= 0 and before.count("(", k) > before.count(")", k):
                negated = True
        if not negated:
            atoms.append(split_ref(decode_atom(expr[s:e])))
    return atoms


# ---- the world a tour shows

def as_list(v):
    if v is None:
        return []
    return v if isinstance(v, list) else [v]


def world_info(path):
    with open(path, encoding="utf-8-sig") as f:
        root = json.load(f)
    header = root.get("header") or {}
    lib = root.get("library") or {}
    defaults = lib.get("defaults") or []
    units = header.get("units")
    scale = header.get("scale")
    scenes_hud = None
    scenes_playback = {}
    for d in defaults if isinstance(defaults, list) else []:
        if not isinstance(d, dict):
            continue
        t = d.get("type")
        if t is None and "tags" not in d:
            if "units" in d and units is None:
                units = d["units"]
            if "scale" in d and scale is None:
                scale = d["scale"]
        if t in ("events", "scenes") and "tags" not in d:
            if "hud" in d:
                scenes_hud = d["hud"]
            for k in ("time_before", "time_after", "speed"):
                if k in d:
                    scenes_playback[k] = d[k]
    length = (units or {}).get("length") if isinstance(units, dict) else None
    metres = length_m(length, path) if length else 1.0
    if not isinstance(scale, (int, float)) or scale <= 0:
        scale = 1.0
    scenes = []
    for s in as_list(root.get("scenes", root.get("events"))):
        if not isinstance(s, dict):
            continue
        tags = [t for t in as_list(s.get("tags")) if isinstance(t, str)]
        target = s.get("scene", s.get("event"))
        if isinstance(target, str):
            # (a reference: picked by its own tags and its target's)
            for seg in positive_atoms(target):
                tags.append(seg[-1])
        own_hud_tags = []
        for h in as_list(s.get("hud")):
            if isinstance(h, dict):
                own_hud_tags += [t for t in as_list(h.get("tags")) if isinstance(t, str)]
        obj_tags = set()
        for o in as_list(s.get("objects")):
            if isinstance(o, dict):
                obj_tags.update(t for t in as_list(o.get("tags")) if isinstance(t, str))
        scenes.append({"tags": tags, "obj_tags": obj_tags, "hud_tags": own_hud_tags,
                       "speed": s.get("speed"), "reference": isinstance(target, str)})
    return {"unity_per_unit": metres * scale, "units": units, "scale": scale,
            "scenes": scenes, "hud": scenes_hud, "playback": scenes_playback}


def picked_scenes(world, show, outline):
    """Indices of the world's scenes a tour scene's show/outline pick (SceneFormat.Selects)."""
    atoms = []
    for e in (show, outline):
        if isinstance(e, str):
            atoms += [a for a in positive_atoms(e) if len(a) == 1 and a[0] != "*"]
    picked = []
    for k, sc in enumerate(world["scenes"]):
        names = {t.lower() for t in sc["tags"]} | {t.lower() for t in sc["obj_tags"]}
        if any(a[0].lower() in names for a in atoms):
            picked.append(k)
    if not picked and len(world["scenes"]) == 1:
        for e in (show, outline):
            if isinstance(e, str) and ["*"] in positive_atoms(e):
                picked = [0]
    return picked


def target_for(world, k):
    """A tag expression picking the world's scene k alone."""
    own = world["scenes"][k]["tags"]
    def picks(tag):
        return [j for j, s in enumerate(world["scenes"]) if tag.lower() in {t.lower() for t in s["tags"]}]
    for t in own:
        if picks(t) == [k]:
            return encode_atom(esc(t))
    if own:
        both = " && ".join(encode_atom(esc(t)) for t in own)
        hits = [j for j, s in enumerate(world["scenes"])
                if all(t.lower() in {x.lower() for x in s["tags"]} for t in own)]
        if hits == [k]:
            return both
    raise Problem("the world's scene %d has no tags that pick it alone (give it a unique tag)" % (k + 1))


# ---- tour defaults (SceneFormat.StopDefaults, without the clash checks)

def scene_defaults(entries, scene):
    own = [t.lower() for t in as_list(scene.get("tags")) if isinstance(t, str)]
    matched = []
    for i, e in enumerate(entries):
        tags = [t.lower() for t in as_list(e.get("tags")) if isinstance(t, str)] if "tags" in e else None
        if tags is None:
            matched.append((1, 0, i, e))
        else:
            places = [own.index(t) for t in tags if t in own]
            if places:
                matched.append((2, -min(places), i, e))
    # (lowest rank first, so the best is applied last)
    matched.sort(key=lambda m: (m[0], m[1], -m[2]))
    out = {}
    for _, _, _, e in matched:
        for k, v in e.items():
            if k == "tags":
                continue
            if isinstance(v, dict):
                out.setdefault(k, {}).update(v)
            else:
                out[k] = v
    return out


def with_defaults(scene, d):
    s = dict(scene)
    for k, v in d.items():
        if isinstance(v, dict):
            mine = s.get(k)
            if isinstance(mine, dict):
                merged = dict(v)
                merged.update(mine)
                s[k] = merged
            elif k not in s:
                s[k] = dict(v)
        elif k not in s:
            s[k] = v
    return s


# ---- one tour

def scaled_camera(cam, k, tsec, where, warnings):
    out = {}
    for key, v in cam.items():
        if key in ("position", "focus"):
            if isinstance(v, list) and all(isinstance(x, (int, float)) for x in v):
                out[key] = [round(x * k, 6) for x in v]
            elif isinstance(v, dict) and isinstance(v.get("keys"), list):
                kd = dict(v)
                rows = []
                for row in v["keys"]:
                    if isinstance(row, list) and row and all(isinstance(x, (int, float)) for x in row):
                        rows.append([round(row[0] * tsec, 6)] + [round(x * k, 6) for x in row[1:]])
                    else:
                        rows.append(row)
                        warnings.append(where + ": camera " + key + " keys with formulas kept as they are (scale them by %g by hand)" % k)
                kd["keys"] = rows
                out[key] = kd
            else:
                out[key] = v
                if k != 1.0:
                    warnings.append(where + ": camera " + key + " is a formula or a key function name; kept as it is "
                                    "(its lengths need scaling by %g by hand)" % k)
        elif key == "time":
            if isinstance(v, list) and all(isinstance(x, (int, float)) for x in v):
                out[key] = [round(x * tsec, 6) for x in v]
            elif isinstance(v, (int, float)):
                out[key] = round(v * tsec, 6)
            else:
                out[key] = v
                if tsec != 1.0:
                    warnings.append(where + ": camera time is a formula; kept as it is (convert it to seconds by hand)")
        else:
            out[key] = v
    return out


def is_path(cam, functions=None):
    """A camera with a time, keys or formulas of t (or of the cameras either side): an old transition."""
    if "time" in cam:
        return True
    for key in ("position", "focus"):
        v = cam.get(key)
        if isinstance(v, dict):
            return True
        for x in (v if isinstance(v, list) else [v]):
            if isinstance(x, str) and isinstance((functions or {}).get(x.strip()), dict):
                return True   # (keys in the library, used by name)
            if isinstance(x, str) and (re.search(r"(?<![\w.])t(?![\w(])", x) or "[" in x):
                return True
    return False


def hud_texts(text, own_hud_tags, hide_all):
    # (always both: an event's own title and text don't show in a tour, so a
    # scene without its own leaves them blank; an empty text draws nothing)
    items = []
    title = text.get("title") if isinstance(text, dict) else None
    body = text.get("body") if isinstance(text, dict) else None
    # (at the bottom left, where a tour's text box was: the text at the
    # bottom, the title just above it -- meant a little higher, so it is
    # placed after the text and stacks above it however many lines it wraps to)
    items.append({"type": "text", "tags": "Title", "text": title or "", "anchor": "bottom_left",
                  "position": [0.026, 0.023], "size": TEXT_SIZES["title"]})
    items.append({"type": "text", "tags": "Text", "text": body or "", "anchor": "bottom_left",
                  "position": [0.026, 0.022], "size": TEXT_SIZES["text"], "width": TEXT_SIZES["width"]})
    if hide_all:
        # (the tour hid the scene's HUD: its own items left blank)
        have = {t.lower() for it in items for t in as_list(it["tags"])}
        for t in own_hud_tags:
            if t.lower() not in have:
                items.append({"type": "text", "tags": t, "text": ""})
                have.add(t.lower())
    return items


def convert(tour_path, keep_old_include=False):
    warnings = []
    with open(tour_path, encoding="utf-8-sig") as f:
        tour = json.load(f)
    header = tour.get("header") or {}
    inc = as_list(header.get("include"))
    if len(inc) != 1 or not isinstance(inc[0], dict) or not isinstance(inc[0].get("file"), str):
        raise Problem("header: a tour includes one file")
    inc_file = inc[0]["file"]
    alias = inc[0].get("as")
    folder = os.path.dirname(os.path.abspath(tour_path))
    world_path = os.path.join(folder, inc_file) if not inc_file.startswith("/") else None
    if world_path is None or not os.path.exists(world_path):
        alt = re.sub(r"\.vworld\.json$", ".virtue.json", inc_file)
        world_path = os.path.join(folder, alt)
        if not os.path.exists(world_path):
            raise Problem("can't find the included file " + json.dumps(inc_file) + " beside the tour")
    world = world_info(world_path)

    lib = tour.get("library") or {}
    entries = [e for e in as_list(lib.get("defaults")) if isinstance(e, dict)]
    tour_units = None
    for e in entries:
        if "units" in e:
            tour_units = e["units"]
    units = header.get("units") or {}
    tour_len = units.get("length") if isinstance(units, dict) else None
    tour_time = tour_units.get("time") if isinstance(tour_units, dict) else None
    k = length_m(tour_len, "header units") / world["unity_per_unit"]
    tsec = time_s(tour_time, "library.defaults units")

    new_header = {"version": "4.0.0"}
    for key in ("hidden", "info", "camera_editor"):
        if key in header:
            new_header[key] = header[key]
    if "title" in header:
        warnings.append("header: \"title\" dropped (a world shows its title as a HUD text)")
    for key in header:
        if key not in ("version", "include", "units", "hidden", "info", "camera_editor", "title"):
            warnings.append("header: unknown field " + json.dumps(key) + " dropped")
    new_inc = inc_file if keep_old_include else re.sub(r"\.vworld\.json$", ".virtue.json", inc_file)
    new_header["include"] = [{"file": new_inc}]

    new_lib = {}
    for key in ("functions", "params"):
        if key in lib:
            new_lib[key] = lib[key]
    defaults_out = [{"units": world["units"], "scale": world["scale"]}] if world["units"] else []

    scenes_out = []
    hud_shown = False
    pending_path = None   # (an old transition scene's camera: the next stop's transition)
    for i, s0 in enumerate(as_list(tour.get("scenes"))):
        where = "scene %d" % i
        if not isinstance(s0, dict):
            continue
        s = with_defaults(s0, scene_defaults(entries, s0))
        if isinstance(s.get("camera"), dict) and is_path(s["camera"], lib.get("functions")):
            # An old transition (a scene of its own): its path becomes how the
            # next stop is arrived at; what it showed on the way is dropped.
            if pending_path is not None:
                warnings.append(where + ": two transitions in a row; only the last one's path is kept")
            cam = dict(s["camera"])
            cam.pop("projection", None)
            pending_path = scaled_camera(cam, k, tsec, where, warnings)
            if s.get("objects") or s.get("text") or s.get("event"):
                warnings.append(where + ": a transition's objects, text and event are dropped (its path is the next scene's transition)")
            continue
        objs = s.get("objects") or {}
        show = strip_alias(objs.get("show"), alias)
        outline = strip_alias(objs.get("outline"), alias)
        ev = dict(s.get("event") or {})
        out = {}
        picked = picked_scenes(world, show, outline)
        if len(picked) > 1:
            raise Problem(where + ": objects.show / objects.outline pick %d of the world's scenes; a scene plays one" % len(picked))
        own_hud_tags = []
        if picked:
            out["scene"] = target_for(world, picked[0])
            own_hud_tags = world["scenes"][picked[0]]["hud_tags"]
        for key in ("time_before", "speed", "time_after"):
            if key in ev:
                out[key] = ev.pop(key)
        hud = ev.pop("hud", True)
        for key in ev:
            warnings.append(where + ": event." + key + " dropped")
        if "autoplay_seconds" in s:
            speed = out.get("speed")
            if speed is None and picked:
                speed = world["scenes"][picked[0]]["speed"]
            if speed is None:
                speed = world["playback"].get("speed", 1.0)
            if picked:
                out["time_after"] = round(s["autoplay_seconds"] * speed, 6)
            else:
                warnings.append(where + ": autoplay_seconds dropped (no scene plays here)")
        if "camera" in s and isinstance(s["camera"], dict):
            out["camera"] = scaled_camera(s["camera"], k, tsec, where, warnings)
        else:
            warnings.append(where + ": no camera (the old tour used the default view; this scene is now a free view)")
        # (tours moved between stops: the fade and camera move, or the path before it)
        out["transition"] = {"camera": pending_path} if pending_path is not None else {}
        pending_path = None
        override = []
        if isinstance(show, str):
            # (labels it picks show whatever the Name Tags button says, as
            # in the old tours; Sean 2027-01-01)
            override += [{"hidden": True}, {"tags": show, "hidden": False, "show": True}]
        if isinstance(outline, str) and outline.strip():
            override.append({"tags": outline, "outline": True})
        if override:
            out["override"] = override
        if hud is False:
            out["hud_defaults"] = False
        elif isinstance(hud, list):
            out["hud_defaults"] = hud
            hud_shown = True
        else:
            hud_shown = True
        items = hud_texts(s.get("text"), own_hud_tags, hud is False)
        if items:
            out["hud"] = items
        scenes_out.append(out)
    if hud_shown and world["hud"]:
        defaults_out.append({"type": "scenes", "hud": world["hud"]})
    if defaults_out:
        new_lib["defaults"] = defaults_out
    root = {"header": new_header}
    if new_lib:
        root["library"] = new_lib
    root["scenes"] = scenes_out
    return root, warnings


def dump(root):
    """The house layout: header and library as blocks, one scene per line."""
    lines = ["{", '"header":' + json.dumps(root["header"], ensure_ascii=False) + ","]
    if "library" in root:
        lib = root["library"]
        parts = []
        for key, v in lib.items():
            if key == "defaults":
                parts.append('"defaults":[\n' + ",\n".join(json.dumps(e, ensure_ascii=False) for e in v) + "\n]")
            else:
                parts.append(json.dumps(key) + ":" + json.dumps(v, ensure_ascii=False))
        lines.append('"library":{\n' + ",\n".join(parts) + "\n},")
    lines.append('"scenes":[')
    lines.append(",\n".join(json.dumps(s, ensure_ascii=False) for s in root["scenes"]))
    lines.append("]")
    lines.append("}")
    return "\n".join(lines) + "\n"


def main(argv):
    write = "--write" in argv
    keep = "--keep-old-include" in argv
    if "--mobile" in argv:
        TEXT_SIZES.update(MOBILE_TEXT_SIZES)
    paths = [a for a in argv if not a.startswith("--")]
    tours = []
    for p in paths:
        if os.path.isdir(p):
            for d, _, fs in os.walk(p):
                tours += [os.path.join(d, f) for f in sorted(fs) if f.endswith(".vtour.json")]
        else:
            tours.append(p)
    bad = 0
    for t in tours:
        try:
            root, warnings = convert(t, keep)
        except Problem as e:
            print("FAIL", t, "--", e)
            bad += 1
            continue
        out = re.sub(r"\.vtour\.json$", ".virtue.json", t)
        print(("wrote " if write else "would write ") + out + "  (%d scenes)" % len(root["scenes"]))
        for w in warnings:
            print("  warning:", w)
        if write:
            with open(out, "w", encoding="utf-8", newline="\n") as f:
                f.write(dump(root))
        elif len(tours) == 1:
            print(dump(root))
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
