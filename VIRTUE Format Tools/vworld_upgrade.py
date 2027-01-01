"""The 4.0.0 file format as revised on 2026-12-28, applied to a world that a
generator builds in the earlier 4.0.0 form, just before it is written:

    from vworld_upgrade import upgrade_world
    json.dump(upgrade_world(doc), f, separators=(",", ":"))

The same rules as the batch converter that rewrote the shipped files:
  - header "units"/"scale" -> a library.defaults entry with neither "type" nor
    "tags" (time "ns" written where it was left out: it was the default);
  - "params" merged into "functions" (a name without arguments is a named value);
  - rotation about z negated (objects, collections, defaults, includes), which
    keeps the look: a file's rotation about z is counterclockwise from +z;
  - an object's "name"/"name_position" -> "name_tag": {"text", "position"}
    (a defaults entry's: the position only);
  - object fields "field", "interp", "text", "file" dropped (never read);
  - "^" in formulas -> "**";
  - a "C" function (the speed of light in the file's units, and in an event's
    own units where it has them) wherever formulas use C, which is no longer
    built in.
Run it once, on a generator's own output; never on a file already in the
revised form (it would turn rotations about z back).
Then the 2026-12-31 changes (upgrade_v4_hud.py, then upgrade_v4_text.py, which
must sit beside this file): objects only in events, no titles or event names,
the HUD (texts and images, the clock), "text" labels and text objects, keyframes
as functions, tag expressions in tours.
Copies of this file and of those two sit in each "... event tools" folder; keep
them alike.
"""
import json
import os
import re
import sys

_IDENT = re.compile(r"[A-Za-z_][A-Za-z0-9_]*")
_NONFORMULA = {"type", "name", "tags", "collection", "title", "body", "info", "text", "file", "as", "version",
               "interp", "event", "hidden", "projection", "finish_text", "show", "outline"}
_LEN_M = {"ym": 1e-24, "zm": 1e-21, "am": 1e-18, "fm": 1e-15, "pm": 1e-12, "nm": 1e-9, "um": 1e-6, "μm": 1e-6, "mm": 1e-3,
          "cm": 1e-2, "dm": 1e-1, "m": 1.0, "km": 1e3, "Mm": 1e6, "Gm": 1e9, "A": 1e-10, "au": 1.495978707e11,
          "ly": 9.4607304725808e15, "pc": 3.0856775814913673e16, "kpc": 3.0856775814913673e19, "Mpc": 3.0856775814913673e22}
_TIME_S = {"ys": 1e-24, "zs": 1e-21, "as": 1e-18, "fs": 1e-15, "ps": 1e-12, "ns": 1e-9, "us": 1e-6, "μs": 1e-6, "ms": 1e-3,
           "s": 1.0, "min": 60.0, "h": 3600.0, "d": 86400.0, "yr": 365.25 * 86400, "kyr": 365.25 * 86400e3,
           "Myr": 365.25 * 86400e6, "Gyr": 365.25 * 86400e9, "fm/c": 1e-15 / 299792458.0}
_DROP = ("field", "interp", "text", "file")


def _uses_c(v, key=""):
    if isinstance(v, dict):
        return any(_uses_c(x, k) for k, x in v.items() if k not in ("units", "header"))
    if isinstance(v, list):
        return any(_uses_c(x, key) for x in v)
    if isinstance(v, str) and key not in _NONFORMULA and not v.startswith("#"):
        return "C" in _IDENT.findall(re.sub(r"\d+\.?\d*[eE][-+]?\d+", "0", v))
    return False


def _c_value(units):
    length, time = units.get("length", "mm"), units.get("time", "ns")
    if length not in _LEN_M or time not in _TIME_S:
        raise ValueError("vworld_upgrade: no speed of light for units %s, %s" % (length, time))
    return float("%.12g" % (299792458.0 * _TIME_S[time] / _LEN_M[length]))


def _neg(v):
    if isinstance(v, (int, float)) and not isinstance(v, bool):
        return v if v == 0 else -v
    if isinstance(v, str):
        t = v.strip()
        if t.startswith("-(") and t.endswith(")"):
            depth = 0
            for i in range(1, len(t)):
                if t[i] == "(": depth += 1
                elif t[i] == ")":
                    depth -= 1
                    if depth == 0:
                        if i == len(t) - 1: return t[2:-1]
                        break
        return "-(" + v + ")"
    if isinstance(v, dict) and "keys" in v:
        o = dict(v); o["keys"] = [[r[0], _neg(r[1])] if isinstance(r, list) and len(r) == 2 else r for r in v["keys"]]
        return o
    return v


def _negz(rot):
    if isinstance(rot, list) and len(rot) == 3:
        return [rot[0], rot[1], _neg(rot[2])]
    if isinstance(rot, dict) and "keys" in rot:
        o = dict(rot)
        o["keys"] = [[r[0], r[1], r[2], _neg(r[3])] if isinstance(r, list) and len(r) == 4 else r for r in rot["keys"]]
        if any(not (isinstance(r, list) and len(r) == 4) for r in rot["keys"]):
            raise ValueError("vworld_upgrade: rotation keys must be [t, x, y, z] rows")
        return o
    raise ValueError("vworld_upgrade: a rotation given whole as one formula can't be converted: %r" % (rot,))


def _merge_params(d):
    if "params" not in d: return
    keys = list(d.keys())
    first = "params" if "functions" not in d or keys.index("params") < keys.index("functions") else "functions"
    merged = dict(d["params"]); merged.update(d.get("functions") or {})
    items = list(d.items()); d.clear()
    for k, v in items:
        if k == first: d["functions"] = merged
        elif k not in ("params", "functions"): d[k] = v


def _name_tag(o, entry):
    if "name" not in o and "name_position" not in o: return
    nt = {}
    name = o.get("name")
    if isinstance(name, str) and name.strip() and not entry: nt["text"] = name
    if "name_position" in o and (entry or "text" in nt): nt["position"] = o["name_position"]
    items = list(o.items()); o.clear(); placed = False
    for k, v in items:
        if k in ("name", "name_position"):
            if not placed and nt: o["name_tag"] = nt
            placed = True
        else: o[k] = v


def _obj(o, entry=False):
    if not isinstance(o, dict): return
    _merge_params(o)
    if "rotation" in o: o["rotation"] = _negz(o["rotation"])
    for k in _DROP: o.pop(k, None)
    _name_tag(o, entry)


def _objects(lst):
    for o in lst or []: _obj(o)


def upgrade_objects(objs):
    """Objects in the earlier form (to be added to a world already in the
    revised form), in place; returns them. No C function is added: a world
    they join must define C if they use it."""
    _powers(objs)
    _objects(objs)
    return objs


UNITLESS = ("Celestial Sphere Model.vworld.json", "Celestial Sphere Model.vscene.json")   # (the one shipped file without units)


_CARET = re.compile(r"(?<!\*)\^")


def _powers(v, key=""):
    """'^' in formulas -> '**' (the only power operator)."""
    if isinstance(v, dict):
        for k in list(v):
            v[k] = _powers(v[k], k)
        return v
    if isinstance(v, list):
        for i in range(len(v)): v[i] = _powers(v[i], key)
        return v
    if isinstance(v, str) and key not in _NONFORMULA and not v.startswith("#") and "^" in v:
        return _CARET.sub("**", v)
    return v


def upgrade_world(root, unitless_includes=UNITLESS):
    """Rewrites root (a world, as a generator built it) in place and returns it.
    unitless_includes: the file names (without folders) of includes that had no
    units of their own (they were in Unity units, and are in m since the
    batch): their include scale becomes scale / this file's scale, as the
    converter did."""
    _powers(root)
    h = root.get("header", {})
    file_uses_c = _uses_c(root)
    lib = root.get("library")
    created = lib is None
    if created: lib = {}
    units = h.pop("units", None)
    scale = h.pop("scale", None)
    file_units = dict(units) if units else {}
    if units is not None and "time" not in units:
        units = dict(units); units["time"] = "ns"
    entry = {}
    if units: entry["units"] = units
    if scale is not None: entry["scale"] = scale
    for inc in h.get("include", []) or []:
        if "rotation" in inc: inc["rotation"] = _negz(inc["rotation"])
        if str(inc.get("file", "")).replace("\\", "/").split("/")[-1] in unitless_includes:
            if units is None: raise ValueError("vworld_upgrade: includes a file without units, and has none itself")
            if isinstance(scale, str): raise ValueError("vworld_upgrade: the file's scale is a formula; the include scale can't follow it")
            inc["scale"] = inc.get("scale", 1.0) / (scale if isinstance(scale, (int, float)) else 1.0)
    _merge_params(lib)
    defs = lib.get("defaults") or []
    for d in defs:
        if d.get("type") == "events":
            _merge_params(d)
            _objects(d.get("objects"))
        else:
            _obj(d, entry=True)
    for col in (lib.get("collections") or {}).values():
        if isinstance(col, list): _objects(col)
        else: _obj(col)
    _objects(root.get("objects"))
    for e in root.get("events", []) or []:
        _merge_params(e)
        _objects(e.get("objects"))
        if file_uses_c and "units" in e:
            ev_units = dict(file_units); ev_units.update(e["units"])
            fns = e.get("functions") or {}
            if "C" not in fns:
                new = {"C": _c_value(ev_units)}; new.update(fns)
                items = list(e.items()); e.clear()
                for k, v in items:
                    if k != "functions": e[k] = v
                    if k == "units": e["functions"] = new
                if "functions" not in e: e["functions"] = new
    if file_uses_c:
        fns = lib.get("functions") or {}
        if "C" not in fns:
            new = {"C": _c_value(file_units)}; new.update(fns)
            lib["functions"] = new
    if entry:
        lib["defaults"] = [entry] + list(defs)
    if created and lib:
        items = list(root.items()); root.clear()
        for k, v in items:
            root[k] = v
            if k == "header": root["library"] = lib
    return _current(root, False)


def upgrade_tour(root):
    """A tour, in place: header "units" -> the defaults entry without tags;
    "params" merged into "functions". Returns root."""
    h = root.get("header", {})
    units = h.pop("units", None)
    lib = root.get("library")
    if lib is not None: _merge_params(lib)
    if units:
        if lib is None:
            lib = {}
            items = list(root.items()); root.clear()
            for k, v in items:
                root[k] = v
                if k == "header": root["library"] = lib
        defs = lib.setdefault("defaults", [])
        for d in defs:
            if "tags" not in d:
                d2 = {"units": units}; d2.update(d); d.clear(); d.update(d2)
                break
        else:
            defs.insert(0, {"units": units})
    return _current(root, True)


def _current(root, tour):
    """The 2026-12-31 stages on root (a world or tour in the 2026-12-28 form), in
    place; returns root."""
    here = os.path.dirname(os.path.abspath(__file__))
    if here not in sys.path: sys.path.insert(0, here)
    from upgrade_v4_hud import upgrade_text as hud
    from upgrade_v4_text import upgrade_text as text
    t = json.dumps(root, ensure_ascii=False, indent=1)
    t2 = text(hud(t, tour), tour)
    if t2 != t:
        new = json.loads(t2)
        root.clear()
        root.update(new)
    return root


def upgrade(root, path):
    """upgrade_world or upgrade_tour, by the file name being written."""
    if str(path).endswith(".vtour.json"): return upgrade_tour(root)
    if str(path).endswith((".vworld.json", ".vscene.json")): return upgrade_world(root)
    return root
