#!/usr/bin/env python3
"""Converts VIRTUE dev-4.0.0 model, event and tour files (*.json) to the
4.0.0 scene and tour format (*.vscene.json, *.vtour.json).

    python convert_v4.py <old StreamingAssets or fixture root> <output root> [--only <substring>]

The old root holds Models/, Events/ and Tours/; the output is one tree
organized by subject. See CONVERTER_NOTES.md for how each old construct
maps, and why. Nothing is written into the old root.
"""
import argparse
import copy
import json
import math
import os
import re
import sys

VERSION = "4.0.0"

# ------------------------------------------------------------------ formulas

_TOKEN = re.compile(r"\s+|(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?|[A-Za-z_][A-Za-z_0-9]*(?:\.[A-Za-z_][A-Za-z_0-9]*)?|\*\*|.")

FUNC_ALIASES = {"arcsin": "asin", "arccos": "acos", "arctan": "atan", "arctan2": "atan2",
                "arcsinh": "asinh", "arccosh": "acosh", "arctanh": "atanh",
                "power": "pow", "absolute": "abs", "ln": "log"}
NAME_ALIASES = {"pi": "PI", "e": "E", "c": "C"}
MATH_FUNCS = {"sin", "cos", "tan", "asin", "acos", "atan", "sinh", "cosh", "tanh", "exp", "log", "log10",
              "sqrt", "abs", "sign", "floor", "ceil", "acosh", "asinh", "atanh", "cbrt", "expm1", "log1p",
              "log2", "round", "trunc", "fround", "atan2", "pow", "min", "max", "hypot"}
MATH_CONSTS = {"E", "LN10", "LN2", "LOG10E", "LOG2E", "PI", "SQRT1_2", "SQRT2"}
RESERVED = MATH_FUNCS | MATH_CONSTS | {"smoothstep", "t", "C", "time", "s", "Math"} | set(NAME_ALIASES) | set(FUNC_ALIASES)   # (smoothstep: written as a library function)
# Params the converter itself writes.
OWN_PARAMS = {"sx", "sy", "sz", "x0", "y0", "z0", "x1", "y1", "z1", "hx0", "hy0", "hz0", "hux", "huy", "huz",
              "hk", "hbx", "hby", "hbz", "hsmax", "tcut"}


def tokens(text):
    return [m.group(0) for m in _TOKEN.finditer(text)]


def rewrite(text, renames=None, t_as=None):
    """Old formula spelling -> JavaScript's. renames: param renames.
    t_as: replace the time t by this text (a clamp)."""
    renames = renames or {}
    out = []
    toks = tokens(text)
    for i, tok in enumerate(toks):
        if tok == "^":
            out.append("**")
            continue
        if tok[0].isalpha() or tok[0] == "_":
            j = i + 1
            while j < len(toks) and toks[j].isspace():
                j += 1
            call = j < len(toks) and toks[j] == "("
            name = tok[5:] if tok.startswith("Math.") else tok
            if call:
                out.append(FUNC_ALIASES.get(name, name))
            elif name in renames:
                out.append(renames[name])
            elif name == "t" and t_as:
                out.append(t_as)
            else:
                out.append(NAME_ALIASES.get(name, name))
            continue
        out.append(tok)
    return "".join(out)


def has_t(text):
    return any(tok == "t" for tok in tokens(text))


def _js_round(x):
    f = math.floor(x)
    return f + 1 if x - f >= 0.5 else f


def _smoothstep(a, b, x):
    s = min(1.0, max(0.0, (x - a) / (b - a)))
    return s * s * (3 - 2 * s)


_PY_FUNCS = {"sin": math.sin, "cos": math.cos, "tan": math.tan, "asin": math.asin, "acos": math.acos,
             "atan": math.atan, "sinh": math.sinh, "cosh": math.cosh, "tanh": math.tanh, "exp": math.exp,
             "log": math.log, "log10": math.log10, "sqrt": math.sqrt, "abs": abs,
             "sign": lambda x: (1.0 if x > 0 else -1.0 if x < 0 else x), "floor": math.floor, "ceil": math.ceil,
             "acosh": math.acosh, "asinh": math.asinh, "atanh": math.atanh,
             "cbrt": lambda x: math.copysign(abs(x) ** (1 / 3), x), "expm1": math.expm1, "log1p": math.log1p,
             "log2": math.log2, "round": _js_round, "trunc": math.trunc, "fround": lambda x: x,
             "atan2": math.atan2, "pow": math.pow, "min": min, "max": max, "hypot": math.hypot,
             "smoothstep": _smoothstep}
_PY_CONSTS = {"E": math.e, "LN10": math.log(10), "LN2": math.log(2), "LOG10E": 1 / math.log(10),
              "LOG2E": 1 / math.log(2), "PI": math.pi, "SQRT1_2": math.sqrt(0.5), "SQRT2": math.sqrt(2)}


def compile_new(text, params, C):
    """A new-spelling formula as a Python function of t (for the converter's
    own boundary searches). Returns f(t) -> float or None (no number)."""
    env = dict(_PY_CONSTS)
    env.update({k: float(v) for k, v in (params or {}).items() if isinstance(v, (int, float))})
    env["C"] = C
    code = compile(text, "<formula>", "eval")

    def f(t):
        env["t"] = t
        try:
            v = eval(code, {"__builtins__": {}, **_PY_FUNCS}, env)
            v = float(v)
            return v if math.isfinite(v) else None
        except (ValueError, ZeroDivisionError, OverflowError, TypeError):
            return None
    return f


def value_fn(v, params, C):
    if isinstance(v, (int, float)):
        x = float(v)
        return lambda t: x
    return compile_new(v, params, C)


# --------------------------------------------------------------------- units

LENGTH_M = {"am": 1e-18, "fm": 1e-15, "pm": 1e-12, "nm": 1e-9, "um": 1e-6, "μm": 1e-6, "mm": 1e-3, "cm": 1e-2,
            "dm": 1e-1, "m": 1.0, "km": 1e3}


def length_m(unit):
    u = (unit or "").strip()
    if u in LENGTH_M:
        return LENGTH_M[u]
    if u.lower() in LENGTH_M:
        return LENGTH_M[u.lower()]
    return None   # astronomical units etc.: only needed for helices


def energy_ev(unit):
    return {"ev": 1, "kev": 1e3, "mev": 1e6, "gev": 1e9, "tev": 1e12, "pev": 1e15}.get((unit or "GeV").strip().lower())


TIME_NS = {"ys": 1e-15, "zs": 1e-12, "as": 1e-9, "fs": 1e-6, "ps": 1e-3, "ns": 1.0, "us": 1e3, "μs": 1e3,
           "ms": 1e6, "s": 1e9}


def time_ns(unit):
    return TIME_NS.get((unit or "ns").strip())


def angle_rad(units):
    a = (units or {}).get("angle", "deg").strip().lower()
    return 1.0 if a in ("rad", "radian", "radians") else math.pi / 180.0


# ------------------------------------------------------------------- helpers

PLACEMENT = {"position", "rotation", "path", "start", "end", "params", "collection"}


class ConvertError(Exception):
    pass


def tidy(x, digits=10):
    if isinstance(x, float):
        if x == 0:
            return 0.0
        r = float("%.*g" % (digits, x))
        return int(r) if r == int(r) and abs(r) < 1e15 else r
    return x


def overlay(member, outer):
    """A member with an outer object's non-placement fields winning, params merged."""
    m = dict(member)
    for k, v in outer.items():
        if k not in PLACEMENT:
            m[k] = v
    if isinstance(outer.get("params"), dict):
        p = dict(m.get("params") or {})
        p.update(outer["params"])
        m["params"] = p
    return m


def fill(obj, defaults):
    if defaults:
        for k, v in defaults.items():
            if k not in obj:
                obj[k] = v
    return obj


def rx_ry(d):
    """Euler angles (radians) [rx, ry] turning local +z onto direction d
    (file frame), as Unity's LookRotation does after the x mirror."""
    n = math.sqrt(d[0] ** 2 + d[1] ** 2 + d[2] ** 2)
    if n == 0:
        return 0.0, 0.0
    return -math.asin(max(-1.0, min(1.0, d[1] / n))), math.atan2(d[0], d[2])


def fmt(v):
    """A number or formula as formula text."""
    if isinstance(v, str):
        return "(" + v + ")"
    return repr(tidy(float(v)))


def is_formula_list(v):
    return isinstance(v, list) and any(isinstance(x, str) for x in v)


# --------------------------------------------------------- collection variants

class Collections:
    """The new file's library.collections, made on demand from the old ones.
    An old collection can become several new ones when its members bake
    differently by context (kind, an instance's overrides): identical
    results share one name."""

    def __init__(self, old):
        self.old = old or {}
        self.new = {}
        self.by_content = {}

    def add(self, base, definition):
        key = json.dumps(definition, sort_keys=True)
        if key in self.by_content:
            return self.by_content[key]
        name = base
        n = 2
        while name in self.new or name in ("box", "bar"):   # the converter's own
            name = "%s~%d" % (base, n)
            n += 1
        self.new[name] = definition
        self.by_content[key] = name
        return name

    def members(self, name, where):
        if name not in self.old:
            return None
        d = self.old[name]
        return [d] if isinstance(d, dict) else d


BOX = [["sx/2", "-sy/2", "-sz/2"], ["-sx/2", "-sy/2", "-sz/2"], ["-sx/2", "sy/2", "-sz/2"], ["sx/2", "sy/2", "-sz/2"],
       ["sx/2", "-sy/2", "sz/2"], ["-sx/2", "-sy/2", "sz/2"], ["-sx/2", "sy/2", "sz/2"], ["sx/2", "sy/2", "sz/2"]]
BAR = [["sx/2", "-sy/2", "0"], ["-sx/2", "-sy/2", "0"], ["-sx/2", "sy/2", "0"], ["sx/2", "sy/2", "0"],
       ["sx/2", "-sy/2", "sz"], ["-sx/2", "-sy/2", "sz"], ["-sx/2", "sy/2", "sz"], ["sx/2", "sy/2", "sz"]]


def box_vertices(sx, sy, sz, bar=False):
    """Box corners for given sizes (numbers or formulas)."""
    out = []
    for corner in (BAR if bar else BOX):
        row = []
        for c in corner:
            txt = c.replace("sx", fmt(sx)).replace("sy", fmt(sy)).replace("sz", fmt(sz))
            row.append(txt)
        out.append(row)
    return out


# --------------------------------------------------------------- the models

MODEL_BUILTIN = {"color": [0.5, 0.5, 0.5, 0.5], "size": [1, 1, 1], "length": [-1, -1],
                 "radii": {"left": [-1, -1], "right": [-1, -1]}, "inner_offset": 0}
TOROID_ONLY = {"radii", "length", "inner_offset", "sides"}
MODEL_TYPES = {"block": "hexahedron", "hexahedron": "hexahedron", "spheroid": "spheroid", "toroid": "tube",
               "line": "curve", "token": "token"}


def model_type(t, where):
    t0 = str(t or "").strip().lower()
    if t0 == "sphereoid":
        raise ConvertError(where + ": type \"sphereoid\"")
    if t0 not in MODEL_TYPES:
        raise ConvertError(where + ": unknown type \"%s\"" % t)
    return t0


def toroid_turn(sides):
    """Old MakeToroid's facet start (degrees, Unity local), integer division as in C#."""
    return (360 // (sides * 2)) + 90 if sides % 2 == 0 else 90


def resolve_pair(a, b):
    """The old -1 rule: a[0] == -1 takes b; else b[0] == -1 takes a."""
    a = list(a)
    b = list(b)
    if a[0] == -1:
        a = b
    elif b[0] == -1:
        b = a
    return a, b


class ModelConverter:
    def __init__(self, root, rel, warnings):
        self.root = root
        self.rel = rel
        self.warn = warnings
        h = root.get("header", {})
        self.header = h
        defaults = dict(h.get("defaults") or {})
        self.groups = {k.strip(): v for k, v in (defaults.pop("groups", None) or {}).items()}
        self.types = {k.strip().lower(): v for k, v in defaults.items()}
        self.rad = angle_rad(h.get("units"))
        self.colls = Collections(h.get("collections"))
        self.top_index = 0
        self.field_count = None
        self.counting = {}

    # The old effective fields of a leaf: merged (outer wins), then its
    # group's defaults, its type's, the built-ins.
    def resolved(self, merged, where):
        r = dict(merged)
        g = r.get("group")
        if isinstance(g, str) and g.strip() in self.groups:
            fill(r, self.groups[g.strip()])
        t = model_type(r.get("type"), where)
        fill(r, self.types.get(t))
        fill(r, MODEL_BUILTIN)
        r["type"] = t
        return r

    def leaf(self, member, ctx, anc_rot, where):
        """New dict for an old leaf member (no collection) under ancestors' ctx."""
        merged = overlay(member, ctx)
        r = self.resolved(merged, where)
        t = r["type"]
        new = {}
        for k, v in member.items():
            if k in ("type",) or k in TOROID_ONLY:
                continue
            if k == "size" and t == "block":
                continue
            if k in ("start", "end", "thickness") and t == "line":
                continue
            new[k] = copy.deepcopy(v)
        new["type"] = MODEL_TYPES[t]
        # A type default's group was only a fallback in 3.x (instance > member
        # > type default): written onto each object of the type with no group
        # of its own or from an enclosing instance, since a defaults entry's
        # tag only selects in 4.0.0 (the type entry itself drops it, see build).
        tg = (self.types.get(t) or {}).get("group")
        if isinstance(tg, str) and tg.strip() and "group" not in merged:
            new["group"] = tg
            if tg.strip() in self.groups:
                self.warn.append("%s: %s: type default group \"%s\" also has group defaults, which 3.x didn't apply to it"
                                 % (self.rel, where, tg.strip()))
        if t == "block":
            size = r["size"] if isinstance(r["size"], list) else [r["size"]] * 3
            new = {k: v for k, v in new.items() if k != "type"}
            new["collection"] = "box"
            p = dict(new.get("params") or {})
            p.update({"sx": size[0], "sy": size[1], "sz": size[2]})
            new["params"] = p
            self.need_box = True
        elif t == "toroid":
            sides = int(r.get("sides", 0))
            if sides <= 1:
                raise ConvertError(where + ": a toroid needs 2 or more sides")
            radii = r["radii"]
            left = list(radii.get("left", [-1, -1]))
            right = list(radii.get("right", [-1, -1]))
            left, right = resolve_pair(left, right)
            length = list(r["length"])
            if length[0] == -1:
                length[0] = length[1]
            elif length[1] == -1:
                length[1] = length[0]
            li, lo = length
            off = r.get("inner_offset", 0)
            new["sides"] = sides
            new["profile"] = [[tidy(-lo / 2), left[1]], [tidy(lo / 2), right[1]],
                              [tidy(li / 2 + off), right[0]], [tidy(-li / 2 + off), left[0]]]
            # facet turn folded into the rotation (see notes)
            step = 360.0 / sides
            delta = (toroid_turn(sides) - 180) % step
            if delta > step / 2:
                delta -= step
            delta_u = delta * (math.pi / 180.0) / self.rad
            if "rotation" in member:
                rot = list(member["rotation"])
            elif anc_rot:
                rot = [0, 0, 0]
            else:
                rot = list(r.get("rotation", [0, 0, 0]))
            rot[2] = tidy(rot[2] + delta_u)
            new["rotation"] = rot
        elif t == "line":
            s, e = r.get("start"), r.get("end")
            if not (isinstance(s, list) and isinstance(e, list)):
                raise ConvertError(where + ": a line needs start and end")
            new["params"] = dict(new.get("params") or {})
            new["params"].update({"x0": s[0], "y0": s[1], "z0": s[2], "x1": e[0], "y1": e[1], "z1": e[2]})
            new["position"] = ["x0+s*(x1-x0)", "y0+s*(y1-y0)", "z0+s*(z1-z0)"]
            new["segment"] = tidy(math.dist(s, e)) or 1
            if "thickness" in r:
                new["thickness"] = r["thickness"]
        # block and hexahedron share one type: the other one's type defaults
        g = r.get("group")
        gd = self.groups.get(g.strip(), {}) if isinstance(g, str) else {}
        for f, v in self.hex_bake.get(t, {}).items():
            if f in merged or f in gd or f in new or (f == "rotation" and anc_rot):
                continue
            if v is MISSING:
                if f not in NEUTRAL:
                    raise ConvertError(where + ": would take \"%s\" from the hexahedron defaults" % f)
                v = NEUTRAL[f]
            new[f] = copy.deepcopy(v)
        if t == "spheroid" and r.get("glow") and isinstance(r.get("group"), str) and r["group"].strip():
            key = (r["group"].strip().lower(), r.get("draw_order", self.top_index))
            if self.field_count is None:
                self.counting[key] = self.counting.get(key, 0) + 1
            elif self.field_count.get(key, 0) > 1:
                new["field"] = True
        return new, t

    def subtree(self, name, ctx, anc_rot, where, depth=0):
        """New collection name for old collection `name` under ctx."""
        members = self.colls.members(name, where)
        if depth >= 8:
            raise ConvertError(where + ": collections nested more than 8 deep")
        out = []
        types = set()
        for k, m in enumerate(members):
            at = "%s (collection \"%s\" member %d)" % (where, name, k)
            if "collection" in m:
                inner_ctx = overlay({k2: v for k2, v in m.items() if k2 not in PLACEMENT}, ctx)
                inner_ctx.pop("collection", None)
                if self.colls.members(m["collection"], at) is None:
                    raise ConvertError(at + ": no collection named \"%s\"" % m["collection"])
                sub, ts = self.subtree(m["collection"], inner_ctx, anc_rot or "rotation" in m, at, depth + 1)
                nm = self.instance_fields(m, ts)
                nm["collection"] = sub
                out.append(nm)
                types |= ts
            else:
                nm, t = self.leaf(m, ctx, anc_rot, at)
                out.append(nm)
                types.add(t)
        return self.colls.add(name, out if len(out) > 1 else out[0]), types

    @staticmethod
    def instance_fields(obj, types):
        """An instance's own fields, minus those only its old toroid/block
        leaves read (baked into them)."""
        new = {}
        for k, v in obj.items():
            if k == "type" or k in TOROID_ONLY:
                continue
            if k == "size" and not (types & {"spheroid"}):
                continue
            new[k] = copy.deepcopy(v)
        return new

    def plan_hex(self):
        """Old block and hexahedron type defaults become one hexahedron
        entry (the more common type's); the other type's objects get the
        differing fields written onto them."""
        count = {"block": 0, "hexahedron": 0}

        def walk(objs):
            for o in objs:
                t = str(o.get("type", "")).strip().lower()
                if t in count:
                    count[t] += 1
        walk(self.root.get("components") or [])
        for d in self.colls.old.values():
            walk([d] if isinstance(d, dict) else d)
        ent = {}
        for t in count:
            # (a type default's group goes onto the objects: see leaf)
            e = {k: v for k, v in (self.types.get(t) or {}).items() if not (t == "block" and k == "size") and k != "group"}
            ent[t] = e
        self.hex_bake = {}
        present = [t for t in count if count[t]]
        primary = max(count, key=lambda t: count[t]) if present else "block"
        self.hex_entry = ent[primary]
        other = "hexahedron" if primary == "block" else "block"
        if count[other]:
            diff = {}
            for f in set(ent[other]) | set(ent[primary]):
                mine = ent[other].get(f, MODEL_BUILTIN.get(f, MISSING))
                theirs = ent[primary].get(f, MODEL_BUILTIN.get(f, MISSING))
                if mine is MISSING or mine != theirs:
                    diff[f] = mine
            self.hex_bake[other] = diff

    def convert(self):
        self.plan_hex()
        # pass 1 counts the glow spheroids of each (group, draw order): two or
        # more were drawn as one field; pass 2 builds.
        self.field_count = None
        self.counting = {}
        self.build_objects()
        self.field_count = self.counting
        self.colls = Collections(self.header.get("collections"))
        objects = self.build_objects()
        return self.build(objects)

    def build_objects(self):
        self.need_box = False
        objects = []
        for i, c in enumerate(self.root.get("components") or []):
            self.top_index = i
            where = "component %d" % i
            if "collection" in c:
                name = c["collection"]
                if self.colls.members(name, where) is None:
                    objects.append(copy.deepcopy(c))   # kept (part numbering); the loader skips it
                    self.warn.append("%s: %s: no collection \"%s\" (kept, skipped when drawn)" % (self.rel, where, name))
                    continue
                ctx = {k: v for k, v in c.items() if k not in PLACEMENT}
                sub, types = self.subtree(name, ctx, "rotation" in c, where)
                nc = self.instance_fields(c, types)
                nc["collection"] = sub
                objects.append(nc)
            else:
                new, _ = self.leaf(c, {}, False, where)
                objects.append(new)
        return objects

    def build(self, objects):
        h = self.header
        header = {"version": VERSION}
        for k in ("title", "units", "scale", "hidden", "source", "shifted_by", "finish_text"):
            if k in h:
                header[k] = h[k]
        library = {}
        defaults = []
        if self.hex_entry:
            defaults.append(dict(type="hexahedron", **self.hex_entry))
        for t, d in self.types.items():
            nt = MODEL_TYPES.get(t)
            if nt is None:
                raise ConvertError("defaults for unknown type \"%s\"" % t)
            if nt == "hexahedron":
                continue
            # (its group is on the objects: see leaf; nothing else, no entry)
            dd = {k: v for k, v in d.items() if k not in TOROID_ONLY and k != "group"}
            if t == "toroid":
                dd.pop("rotation", None)
            if dd:
                defaults.append(dict(type=nt, **dd))
        for g, d in self.groups.items():
            dd = {k: v for k, v in (d or {}).items() if k not in TOROID_ONLY}
            if dd:
                defaults.append(dict(group=g, **dd))
        if defaults:
            library["defaults"] = defaults
        colls = dict(self.colls.new)
        if self.need_box:
            colls = dict({"box": {"type": "hexahedron", "vertices": BOX}}, **colls)
        if colls:
            library["collections"] = colls
        out = {"header": header}
        if library:
            out["library"] = library
        out["objects"] = objects
        return out

# --------------------------------------------------------------- the events

EVENT_KINDS = ["blocks", "hexahedrons", "clusters", "jets", "tracks", "lines", "particles", "hits"]   # old band order
EVENT_BUILTIN = {
    "hits": {"color": [1, 1, 1, 1], "size": 0},
    "particles": {"color": [1, 1, 1, 1], "size": 100},
    "blocks": {"color": [0.5, 0.5, 0.5, 0.5], "size": [1, 1, 1]},
    "hexahedrons": {"color": [0.5, 0.5, 0.5, 0.5]},
    "clusters": {"color": [1, 1, 1, 1], "granularity": 0, "length": 0},
    "tracks": {"color": [1, 1, 1, 1]},
    "jets": {"color": [1, 1, 1, 0.5], "length": 100, "R": 0},
    "lines": {"color": [1, 1, 1, 1]},
}
NEW_TYPE = {"hits": "spheroid", "particles": "spheroid", "blocks": "hexahedron", "hexahedrons": "hexahedron",
            "clusters": "hexahedron", "jets": "tube", "tracks": "curve", "lines": "curve"}
# Kinds baked whole on every object (their fields combine into new ones).
BAKED = {"clusters", "jets"}
TRACK_PHYSICS = ("qOverP", "angles", "B_field", "B_field_direction", "boundary", "path", "position")
FORMULA_KEYS = {"position", "size", "rotation", "color", "length", "R", "angles", "width", "thickness",
                "granularity", "vertices"}
FOREVER = 1e30
# The old loader's piece time for a track without a segment (file time
# units; EventHeaderMath.SegmentTime with no tracker_settings): where the old
# loop found a boundary exit.
OLD_SEGMENT_TIME = 0.05
MISSING = object()
# A field's value meaning "as if not given".
NEUTRAL = {"glow": False, "thickness": -1, "params": {}, "rotation": [0, 0, 0]}
OLD_NAMES = {"position": ("position", "path"), "thickness": ("thickness", "width")}
UNUSED_IN_DEFAULTS = ("boundary", "qOverP", "angles", "B_field", "B_field_direction")
# (a track's path default stays: as the curve's position default it gives the same)


class EventConverter:
    def __init__(self, root, rel, warnings, renames):
        self.root = root
        self.rel = rel
        self.warn = warnings
        self.renames = renames
        h = root.get("header", {})
        self.header = h
        u = dict(h.get("units") or {})
        u.setdefault("length", "mm")
        u.setdefault("time", "ns")
        u.setdefault("energy", "GeV")
        u.setdefault("angle", "deg")
        self.units = u
        self.rad = angle_rad(u)
        self.m = length_m(u["length"])
        self.ns = time_ns(u["time"])
        self.ev = energy_ev(u["energy"])
        # speed of light, file length per file time
        self.C = (0.299792458 * self.ns / self.m) if (self.m and self.ns) else None
        self.defaults = {}
        for k in EVENT_KINDS:
            d = dict(EVENT_BUILTIN[k])
            d.update((h.get("defaults") or {}).get(k) or {})
            self.defaults[k] = d
        for k in (h.get("defaults") or {}):
            if k not in EVENT_KINDS:
                raise ConvertError("defaults for unknown kind \"%s\"" % k)
        self.colls = Collections(h.get("collections"))
        self.need = set()
        self.helix_b = None
        self.counts = {k: 0 for k in EVENT_KINDS}

    # ---- field conversion

    def rw(self, v, t_as=None):
        if isinstance(v, str):
            return rewrite(v, self.renames, t_as)
        if isinstance(v, list):
            return [self.rw(x, t_as) for x in v]
        if isinstance(v, dict):
            return {k: self.rw(x, t_as) for k, x in v.items()}
        return v

    def path_position(self, path, t_as=None):
        if "keys" in path:
            # keyframed (4.0.0 keys written into an old file): passed through
            return copy.deepcopy(path)
        return [self.rw(path.get(a, 0), t_as) if isinstance(path.get(a, 0), str) else path.get(a, 0)
                for a in ("x", "y", "z")]

    def params(self, p):
        return {self.renames.get(k, k): v for k, v in p.items()}

    def local(self, kind, obj):
        """Field-by-field conversion (fields that keep their meaning)."""
        new = {}
        for k, v in obj.items():
            if k == "collection":
                continue
            if k == "params":
                new["params"] = self.params(v)
            elif k == "path":
                new["position"] = self.path_position(v)
            elif k == "width" and kind == "tracks":
                new["thickness"] = self.rw(v)
            elif k == "size" and kind == "blocks":
                continue   # baked
            elif k in ("start", "end") and kind == "lines":
                continue   # baked
            elif k in FORMULA_KEYS:
                new[k] = self.rw(v)
            else:
                new[k] = copy.deepcopy(v)
        return new

    # ---- baked kinds

    def num3(self, v, where):
        if not (isinstance(v, list) and len(v) == 3):
            raise ConvertError(where + ": needs [x, y, z]")
        return v

    def jet(self, r, where):
        new = {"type": "tube", "sides": 20}
        L = self.rw(r.get("length", 100))
        R = self.rw(r.get("R", 0))
        if isinstance(L, str) or isinstance(R, str):
            rr = "%s*tan(%s*%s/2)" % (fmt(L), fmt(R), repr(self.rad))
            new["profile"] = [[0, 0], [L, rr], [L, 0]]
        else:
            new["profile"] = [[0, 0], [tidy(L), tidy(L * math.tan(R * self.rad / 2))], [tidy(L), 0]]
        ang = self.rw(r.get("angles", [0, 0]))
        if is_formula_list(ang):
            th, ph = (fmt(a) + "*" + repr(self.rad) for a in ang)
            dx, dy, dz = ("sin(%s)*cos(%s)" % (th, ph), "sin(%s)*sin(%s)" % (th, ph), "cos(%s)" % th)
            k = 1 / self.rad
            new["rotation"] = ["-asin(%s)*%r" % (dy, k), "atan2(%s,%s)*%r" % (dx, dz, k), 0]
        else:
            th, ph = (a * self.rad for a in ang)
            d = (math.sin(th) * math.cos(ph), math.sin(th) * math.sin(ph), math.cos(th))
            a, b = rx_ry(d)
            new["rotation"] = [tidy(a / self.rad), tidy(b / self.rad), 0]
        if "position" in r:
            new["position"] = self.rw(r["position"])
        return new

    def cluster(self, r, where):
        p = self.rw(r.get("position", [0, 0, 0]))
        g = self.rw(r.get("granularity", 0))
        L = self.rw(r.get("length", 0))
        new = {"position": p}
        if isinstance(g, str) or isinstance(L, str):
            new["type"] = "hexahedron"
            new["vertices"] = box_vertices(g, g, L, bar=True)
        else:
            new["collection"] = "bar"
            new["params"] = {"sx": g, "sy": g, "sz": L}
            self.need.add("bar")
        k = 1 / self.rad
        if is_formula_list(p):
            px, py, pz = (fmt(a) for a in p)
            new["rotation"] = ["-asin(%s/hypot(%s,%s,%s))*%r" % (py, px, py, pz, k),
                               "atan2(%s,%s)*%r" % (px, pz, k), 0]
        else:
            a, b = rx_ry(p)
            new["rotation"] = [tidy(a * k), tidy(b * k), 0]
        return new

    def field_dir(self, r):
        d = r.get("B_field_direction")
        if not (isinstance(d, list) and len(d) >= 3):
            d = [0, 0, 1]
        n = math.sqrt(d[0] ** 2 + d[1] ** 2 + d[2] ** 2)
        if n == 0:
            return (0.0, 0.0, 1.0)
        return (-d[0] / n, d[1] / n, d[2] / n)   # used unmirrored by the old code

    def helix(self, r, where, kind):
        """Params and position of a helix (or straight) object; also its motion."""
        if self.C is None:
            raise ConvertError(where + ": a helix needs a length unit in metres and a time unit")
        q = r.get("qOverP", 0)
        ang = r.get("angles")
        if not (isinstance(ang, list) and len(ang) >= 2) or any(isinstance(a, str) for a in ang):
            raise ConvertError(where + ": a helix needs angles [theta, phi] (numbers)")
        th, ph = ang[0] * self.rad, ang[1] * self.rad
        u = (math.sin(th) * math.cos(ph), math.sin(th) * math.sin(ph), math.cos(th))
        v = r.get("position", [0, 0, 0])
        if is_formula_list(v):
            raise ConvertError(where + ": a helix's position must be numbers")
        B = r.get("B_field", 0) or 0
        if isinstance(B, str) or isinstance(q, str):
            raise ConvertError(where + ": B_field and qOverP must be numbers")
        b = self.field_dir(r)
        k = 0.0 if (q == 0 or B == 0) else B * 2.998e8 * q / self.ev * self.m
        params = {"hux": tidy(u[0], 8), "huy": tidy(u[1], 8), "huz": tidy(u[2], 8)}
        for name, x in zip(("hx0", "hy0", "hz0"), v):
            if x != 0:
                params[name] = x
        if k != 0:
            params["hk"] = tidy(k, 8)
            if self.helix_b is None:
                self.helix_b = b
            if tuple(tidy(x) for x in b) != tuple(tidy(x) for x in self.helix_b):
                params.update({"hbx": tidy(b[0]), "hby": tidy(b[1]), "hbz": tidy(b[2])})
            pos = ["hx()", "hy()", "hz()"]
            self.need.add("helix")
        else:
            pos = ["hx0+hux*hd()", "hy0+huy*hd()", "hz0+huz*hd()"]
            self.need.add("hd")

        def at(tau):   # file coordinates, tau after the start
            d = self.C * tau
            if k == 0:
                return tuple(v[i] + u[i] * d for i in range(3))
            par = u[0] * b[0] + u[1] * b[1] + u[2] * b[2]
            cr = (b[1] * u[2] - b[2] * u[1], b[2] * u[0] - b[0] * u[2], b[0] * u[1] - b[1] * u[0])
            sn, cs = math.sin(k * d) / k, (1 - math.cos(k * d)) / k
            return tuple(v[i] + par * d * b[i] + sn * (u[i] - par * b[i]) + cs * cr[i] for i in range(3))
        return params, pos, at

    @staticmethod
    def inside(p, bd):
        return bd[1] <= p[2] <= bd[2] and math.hypot(p[0], p[1]) <= bd[0]

    def track(self, r, where):
        new = {"type": "curve"}
        tm = r.get("time")
        if not (isinstance(tm, list) and len(tm) == 2):
            raise ConvertError(where + ": a track needs time [start, end]")
        ts, te = tm
        bd = r.get("boundary") if isinstance(r.get("boundary"), list) and len(r.get("boundary")) >= 3 else None
        seg = r.get("segment", -1)
        if isinstance(seg, str):
            raise ConvertError(where + ": segment must be a number")
        for k in ("color", "glow", "name", "group"):
            if k in r:
                new[k] = self.rw(r[k])
        if "width" in r:
            new["thickness"] = self.rw(r["width"])
        new["time"] = [ts, te]
        if seg is not None and seg > 0:
            new["segment"] = seg
        if "path" in r:
            params = self.params(r.get("params") or {})
            pos = self.path_position(r["path"])
            if bd is not None and isinstance(pos, list):
                tcut = self.path_cut(pos, params, ts, te, seg, bd, where)
                if tcut is not None:
                    params["tcut"] = tidy(tcut, 12)
                    pos = self.path_position(r["path"], t_as="min(t,tcut)")
            if params:
                new["params"] = params
            new["position"] = pos
            return new
        params, pos, at = self.helix(r, where, "tracks")
        if bd is not None:
            smax = self.helix_cut(at, te - ts, seg, bd)
            if smax is not None:
                params["hsmax"] = tidy(smax, 12)
        new["params"] = params
        new["position"] = pos
        new["_motion"] = "helix" if pos[0] == "hx()" else "straight"
        return new

    def helix_cut(self, at, end_time, seg, bd):
        c_m = 0.299792458 * self.ns          # m per time unit
        if seg is not None and seg > 0:
            step = seg * self.m / c_m
        else:
            step = OLD_SEGMENT_TIME   # the old loader's segment time (tracker_settings' default)
        if end_time / step > 20000:
            step = end_time / 20000.0
        last = 0.0
        i = 0
        while i <= 20000 and i * step <= end_time:
            t = i * step
            if not self.inside(at(t + step), bd):
                return self.C * last
            last = t + step
            i += 1
        return None

    def path_cut(self, pos, params, ts, te, seg, bd, where):
        fs = [value_fn(p, params, self.C) for p in pos]
        if any(f is None for f in fs):
            raise ConvertError(where + ": a path formula the converter can't read")

        def P(t):
            vals = [f(t) for f in fs]
            return None if any(x is None for x in vals) else vals
        span = te - ts
        if span <= 0:
            return None
        if seg is not None and seg > 0:
            length, prev = 0.0, None
            for i in range(257):
                p = P(ts + span * i / 256)
                if p is not None and prev is not None:
                    length += math.dist(p, prev) * self.m
                prev = p
            step = span * (seg * self.m) / length if length > 0 else span / 200.0
        else:
            step = OLD_SEGMENT_TIME
        if span / step > 20000:
            step = span / 20000.0
        times = []
        t = ts
        while t < te:
            times.append(t)
            t += step
        times.append(te)
        prev_t = None
        for t in times:
            if prev_t is not None and t - prev_t < 1e-9:
                continue
            p = P(t)
            if p is None:
                continue
            if not self.inside(p, bd):
                return prev_t if prev_t is not None else ts
            prev_t = t
        return None

    def particle_helix(self, r, where):
        tm = r.get("time")
        if not (isinstance(tm, list) and len(tm) == 2):
            raise ConvertError(where + ": a helix particle needs time [start, end]")
        params, pos, at = self.helix(r, where, "particles")
        new = {"type": "spheroid"}
        for k in ("size", "color", "glow", "name", "group"):
            if k in r:
                new[k] = self.rw(r[k])
        user = self.params(r.get("params") or {})
        user.update(params)
        new["params"] = user
        new["position"] = pos
        start, end = tm
        bd = r.get("boundary") if isinstance(r.get("boundary"), list) and len(r.get("boundary")) >= 3 else None
        if bd is not None:
            end = self.clip(lambda t: at(t - start), start, end, bd)
            if end is None:
                return None
        new["time"] = [start, tidy(end, 12)]
        return new

    def clip(self, P, start, end, bd):
        """Old ClipToBoundary: the end time, or None if it starts outside."""
        def inside(t):
            p = P(t)
            return p is None or self.inside(p, bd)
        if not inside(start):
            return None
        size = 2.0 * max(bd[0], abs(bd[1]), abs(bd[2]))
        span = min(end - start, 1000.0 * size / self.C)
        prev = start
        for i in range(1, 513):
            t = start + span * i / 512
            if inside(t):
                prev = t
                continue
            lo, hi = prev, t
            for _ in range(30):
                mid = 0.5 * (lo + hi)
                if inside(mid):
                    lo = mid
                else:
                    hi = mid
            return lo
        return end

    def path_particle_clip(self, r, new, where):
        bd = r.get("boundary")
        if not (isinstance(bd, list) and len(bd) >= 3) or not isinstance(new.get("position"), list):
            return new
        tm = r.get("time")
        start, end = (tm, FOREVER) if not isinstance(tm, list) else tm
        params = new.get("params") or {}
        fs = [value_fn(p, params, self.C) for p in new["position"]]

        def P(t):
            vals = [f(t) for f in fs]
            return None if any(x is None for x in vals) else vals
        e = self.clip(P, start, end, bd)
        if e is None:
            return None
        new["time"] = [start, tidy(e, 12)]
        return new

    def line(self, r, where):
        s, e = r.get("start"), r.get("end")
        new = {}
        if isinstance(s, list) and isinstance(e, list) and not is_formula_list(s) and not is_formula_list(e):
            new["params"] = {"x0": s[0], "y0": s[1], "z0": s[2], "x1": e[0], "y1": e[1], "z1": e[2]}
            new["position"] = ["x0+s*(x1-x0)", "y0+s*(y1-y0)", "z0+s*(z1-z0)"]
            new["segment"] = tidy(math.dist(s, e)) or 1
            return new
        ends = []
        for p in (s, e):
            if isinstance(p, dict):
                ends.append(self.path_position(p))
            elif isinstance(p, list):
                ends.append(self.rw(p))
            else:
                raise ConvertError(where + ": a line needs start and end")
        new["position"] = ["%s+s*(%s-%s)" % (fmt(a), fmt(b), fmt(a)) for a, b in zip(*ends)]
        new["segment"] = 1e9   # one piece
        if "time" not in r:
            new["time"] = [-FOREVER, FOREVER]
        return new

    # ---- one object (leaf), resolved

    def leaf(self, kind, member, ctx, anc_rot, where):
        merged = overlay(member, ctx)
        r = fill(dict(merged), self.defaults[kind])
        if kind in BAKED or (kind == "particles" and "path" not in r and not ctx.get("_path")):
            if anc_rot and kind != "tracks":
                raise ConvertError(where + ": a turned collection holding %s" % kind)
            if kind == "jets":
                new = self.jet(r, where)
            elif kind == "clusters":
                if ctx.get("_placed"):
                    raise ConvertError(where + ": clusters in a placed collection")
                new = self.cluster(r, where)
            elif kind == "tracks":
                if anc_rot:
                    raise ConvertError(where + ": a turned collection holding tracks")
                new = self.track(r, where)
            else:
                new = self.particle_helix(r, where)
                if new is None:
                    return None
            # the rest it has, as is
            for k in ("time", "color", "glow", "name", "group"):
                if k in r and k not in new:
                    new[k] = self.rw(r[k])
            return self.baked_fields(kind, merged, new, where)
        new = self.local(kind, member)
        if kind == "tracks":
            # own fields stay; the motion (helix or path, boundary) is written whole
            if anc_rot:
                raise ConvertError(where + ": a turned collection holding tracks")
            phys = self.track(r, where)
            for k in TRACK_PHYSICS:
                new.pop(k, None)
            new["position"] = phys["position"]
            if "params" in phys:
                new["params"] = dict(new.get("params") or {}, **phys["params"])
            if "_motion" in phys:
                new["_motion"] = phys["_motion"]
            new["type"] = "curve"
            return self.baked_fields(kind, merged, new, where)
        if kind == "blocks":
            size = r.get("size", [1, 1, 1])
            if is_formula_list(size) or isinstance(size, str):
                size = size if isinstance(size, list) else [size] * 3
                new["type"] = "hexahedron"
                new["vertices"] = box_vertices(*self.rw(size))
            else:
                new["collection"] = "box"
                p = dict(new.get("params") or {})
                p.update({"sx": size[0], "sy": size[1], "sz": size[2]})
                new["params"] = p
                self.need.add("box")
        elif kind == "lines":
            new.update(self.line(r, where))
            if "params" in member:
                new["params"] = dict(self.params(member["params"]), **new.get("params", {}))
        elif kind == "particles":
            if isinstance(r.get("boundary"), list):
                rr = self.local(kind, r)
                nn = self.path_particle_clip(r, rr, where)
                if nn is None:
                    return None
                if "time" in nn:      # (keyframed paths aren't clipped)
                    new["time"] = nn["time"]
                new.pop("boundary", None)
        if "collection" not in new and "type" not in new:
            new["type"] = NEW_TYPE[kind]
        new.pop("boundary", None)
        return self.baked_fields(kind, merged, new, where)

    def baked_fields(self, kind, merged, new, where):
        """Writes the fields the shared type's defaults would give it wrongly
        (see plan_types)."""
        for f, v in self.bake.get(kind, {}).items():
            olds = OLD_NAMES.get(f, (f,))
            if f in new or (kind not in BAKED and any(o in merged for o in olds)):
                continue
            if v is MISSING:
                if f not in NEUTRAL:
                    raise ConvertError(where + ": would take \"%s\" from the %s defaults it shares" % (f, NEW_TYPE[kind]))
                new[f] = copy.deepcopy(NEUTRAL[f])
            else:
                new[f] = copy.deepcopy(v)
        return new

    def subtree(self, kind, name, ctx, anc_rot, where, depth=0):
        members = self.colls.members(name, where)
        if members is None:
            raise ConvertError(where + ": no collection named \"%s\"" % name)
        if depth >= 8:
            raise ConvertError(where + ": collections nested more than 8 deep")
        out = []
        for k, m in enumerate(members):
            at = "%s (collection \"%s\" member %d)" % (where, name, k)
            if "collection" in m:
                inner = overlay({k2: v for k2, v in m.items() if k2 not in PLACEMENT}, ctx)
                inner.pop("collection", None)
                if "path" in m:
                    inner["_path"] = True
                if "position" in m or "path" in m:
                    inner["_placed"] = True
                sub = self.subtree(kind, m["collection"], inner, anc_rot or "rotation" in m, at, depth + 1)
                nm = self.instance(kind, m)
                nm["collection"] = sub
                out.append(nm)
            else:
                nm = self.leaf(kind, m, ctx, anc_rot, at)
                if nm is not None:
                    out.append(nm)
        if not out:
            raise ConvertError(where + ": every member of \"%s\" is outside its boundary" % name)
        return self.colls.add(name, out if len(out) > 1 else out[0])

    def instance(self, kind, obj):
        new = self.local(kind, obj)
        if kind in BAKED or kind in ("blocks", "tracks"):
            for k in ("size", "length", "R", "angles", "granularity", "qOverP", "B_field",
                      "B_field_direction", "boundary", "segment"):
                new.pop(k, None)
        new.pop("boundary", None)
        return new

    def obj(self, kind, o, where):
        self.counts[kind] += 1
        if "collection" in o:
            ctx = {k: v for k, v in o.items() if k not in PLACEMENT}
            if "position" in o or "path" in o:
                ctx["_placed"] = True
            if "path" in o:
                ctx["_path"] = True
            sub = self.subtree(kind, o["collection"], ctx, "rotation" in o, where)
            n = self.instance(kind, o)
            n["collection"] = sub
            return n
        return self.leaf(kind, o, {}, False, where)

    def object_list(self, owner, where):
        out = []
        for kind in EVENT_KINDS:
            for j, o in enumerate(owner.get(kind) or []):
                n = self.obj(kind, o, "%s, %s %d" % (where, kind, j))
                if n is not None:
                    out.append(n)
        return out

    def default_entry(self, kind):
        d = self.local(kind, self.defaults[kind])
        for k in UNUSED_IN_DEFAULTS:
            d.pop(k, None)
        return d

    def plan_types(self):
        """One defaults entry per new type, from the old kind with the most
        objects; other kinds of that type get the differing fields written
        onto their objects (self.bake)."""
        used = {k: 0 for k in EVENT_KINDS}
        for owner in [self.header] + list(self.root.get("events") or []):
            for k in EVENT_KINDS:
                used[k] += len(owner.get(k) or [])
        self.entries = []
        self.bake = {}
        for nt in ("spheroid", "hexahedron", "curve"):
            present = [k for k in EVENT_KINDS if NEW_TYPE[k] == nt and used[k]]
            local = [k for k in present if k not in BAKED]
            if not local:
                continue
            primary = max(local, key=lambda k: used[k])
            entry = self.default_entry(primary)
            if entry:
                self.entries.append(dict(type=nt, **entry))
            for k in present:
                if k == primary:
                    continue
                conv = {} if k in BAKED else self.default_entry(k)
                diff = {}
                for f in set(conv) | set(entry):
                    mine = conv.get(f, MISSING)
                    if mine is MISSING or mine != entry.get(f, MISSING):
                        if f in entry or mine is not MISSING:
                            diff[f] = mine
                self.bake[k] = diff

    def share_track_motion(self, roots):
        """The tracks' motion written once: the more common one's position
        formulas, and the helix params most tracks share, go in the curve
        defaults entry; each track keeps what differs."""
        tracks = []

        def walk(v):
            if isinstance(v, dict):
                if "_motion" in v:
                    tracks.append(v)
                for x in v.values():
                    walk(x)
            elif isinstance(v, list):
                for x in v:
                    walk(x)
        walk(roots)
        if not tracks:
            return
        b = self.helix_b or (0, 0, 1)
        fallback = {"hx0": 0, "hy0": 0, "hz0": 0, "hsmax": FOREVER,
                    "hbx": tidy(b[0]), "hby": tidy(b[1]), "hbz": tidy(b[2])}
        motions = {}
        for t in tracks:
            motions[t["_motion"]] = motions.get(t["_motion"], 0) + 1
        major = max(motions, key=lambda m: motions[m])
        pos = ["hx()", "hy()", "hz()"] if major == "helix" else ["hx0+hux*hd()", "hy0+huy*hd()", "hz0+huz*hd()"]
        entry = next((e for e in self.entries if e.get("type") == "curve"), None)
        if entry is None:
            entry = {"type": "curve"}
            self.entries.append(entry)
        if "position" in entry:
            raise ConvertError("tracks' position default and helix tracks together")
        entry["position"] = pos
        for t in tracks:
            if t.get("position") == pos:
                del t["position"]

        def eff(t, name):
            p = t.get("params") or {}
            return p[name] if name in p else fallback.get(name, MISSING)
        shared = {}
        for name in ("hux", "huy", "huz", "hx0", "hy0", "hz0", "hk", "hbx", "hby", "hbz", "hsmax"):
            counts = {}
            for t in tracks:
                if name in ("hk", "hbx", "hby", "hbz") and t["_motion"] != "helix":
                    continue
                v = eff(t, name)
                if v is not MISSING:
                    counts[v] = counts.get(v, 0) + 1
            if not counts:
                continue
            v, n = max(counts.items(), key=lambda kv: kv[1])
            if n >= 2 and v != fallback.get(name, MISSING):
                shared[name] = v
        if shared:
            if set(shared) & set(entry.get("params") or {}):
                raise ConvertError("track defaults params clash with the helix params")
            entry["params"] = dict(entry.get("params") or {}, **shared)
        for t in tracks:
            p = dict(t.get("params") or {})
            for name, v in shared.items():
                if name in ("hk", "hbx", "hby", "hbz") and t["_motion"] != "helix":
                    p.pop(name, None)
                    continue
                e = eff(t, name)
                if e == v:
                    p.pop(name, None)
                elif e is not MISSING:
                    p[name] = e
            if p:
                t["params"] = p
            else:
                t.pop("params", None)
            del t["_motion"]

    def convert(self, model_include, event_names):
        self.plan_types()
        h = self.header
        header = {"version": VERSION}
        for k in ("title",):
            if k in h:
                header[k] = h[k]
        header["units"] = self.units
        for k in ("scale", "hidden", "source"):
            if k in h:
                header[k] = h[k]
        if model_include:
            header["include"] = [model_include]

        events_defaults = {"type": "events"}
        for k, v in (h.get("playback") or {}).items():
            events_defaults[k] = v
        cb = str(h.get("color_bar") or "").lower()
        if "log" in cb:
            events_defaults["color_bar"] = {"show": True, "scale": "log"}
        elif "lin" in cb:
            events_defaults["color_bar"] = {"show": True, "scale": "lin"}
        header_objects = self.object_list(h, "header")
        if header_objects:
            events_defaults["objects"] = header_objects

        events = []
        old_events = self.root.get("events") or []
        for i in range(len(old_events)):
            e = old_events[i]
            old_events[i] = None          # (freed as it goes: big files)
            ne = {}
            if i in event_names:
                ne["name"] = event_names[i]
            if "info_text" in e:
                ne["text"] = {"body": e["info_text"]}
            if "energy_scale" in e:
                ne["color_bar"] = {"range": e["energy_scale"]}
            if "loop" in e:
                ne["loop"] = e["loop"]
            for k, v in (e.get("playback") or {}).items():
                ne[k] = v
            for k, v in e.items():
                if k not in EVENT_KINDS and k not in ("info_text", "energy_scale", "loop", "playback"):
                    ne[k] = copy.deepcopy(v)   # informational (generated, fit, repeat, spills)
            ne["objects"] = self.object_list(e, "event %d" % i)
            events.append(ne)

        self.share_track_motion([events, events_defaults, self.colls.new])

        library = {}
        params = {}
        functions = {}
        if "helix" in self.need or "hd" in self.need:
            params.update({"hx0": 0, "hy0": 0, "hz0": 0, "hsmax": FOREVER})
            functions["hd()"] = "min(C*(t-time[0]),hsmax)"
        if "helix" in self.need:
            b = self.helix_b
            params.update({"hbx": tidy(b[0]), "hby": tidy(b[1]), "hbz": tidy(b[2])})
            functions["hp()"] = "hux*hbx+huy*hby+huz*hbz"
            cr = {"x": "hby*huz-hbz*huy", "y": "hbz*hux-hbx*huz", "z": "hbx*huy-hby*hux"}
            for a in "xyz":
                functions["h%s()" % a] = ("h{a}0+hp()*hd()*hb{a}+sin(hk*hd())/hk*(hu{a}-hp()*hb{a})"
                                          "+(1-cos(hk*hd()))/hk*({cr})").format(a=a, cr=cr[a])
        # functions (and params) an old file already gives in its header's
        # "library" (4.0.0 functions written into an old file): passed through
        old_lib = h.get("library") or {}
        for name, body in (old_lib.get("functions") or {}).items():
            if name in functions and functions[name] != body:
                raise ConvertError("header.library.functions: \"%s\" clashes with the converter's own" % name)
            functions[name] = body
        for name, v in (old_lib.get("params") or {}).items():
            if name in params and params[name] != v:
                raise ConvertError("header.library.params: \"%s\" clashes with the converter's own" % name)
            params[name] = v
        if params:
            library["params"] = params
        if functions:
            library["functions"] = functions
        defaults = list(self.entries)
        if len(events_defaults) > 1:
            defaults.insert(0, events_defaults)
        if defaults:
            library["defaults"] = defaults
        colls = {}
        if "box" in self.need:
            colls["box"] = {"type": "hexahedron", "vertices": BOX}
        if "bar" in self.need:
            colls["bar"] = {"type": "hexahedron", "vertices": BAR}
        colls.update(self.colls.new)
        if colls:
            library["collections"] = colls
        out = {"header": header}
        if library:
            out["library"] = library
        out["events"] = events
        return out


def param_renames(root):
    """Params named like a reserved or converter name, file-wide."""
    names = set()

    def walk(v):
        if isinstance(v, dict):
            p = v.get("params")
            if isinstance(p, dict):
                names.update(p)
            for x in v.values():
                walk(x)
        elif isinstance(v, list):
            for x in v:
                walk(x)
    walk(root)
    return {n: "p_" + n for n in names if n in RESERVED or n in OWN_PARAMS}


# ----------------------------------------------------------------- the tours

def prefixed(items, alias):
    if items == "all":
        return [alias + "/*"] if alias else ["*"]
    if not isinstance(items, list):
        items = [items]
    out = []
    for x in items:
        if isinstance(x, bool):
            raise ConvertError("a part reference that is true/false")
        if isinstance(x, (int, float)):
            out.append("%s/%d" % (alias, int(x)) if alias else int(x))
        else:
            out.append("%s/%s" % (alias, label(x)) if alias else label(x))
    return out


def tour_stop(s, alias, names, where):
    n = {}
    for k, v in s.items():
        if k == "model":
            objs = {}
            if "components" in v:
                objs["show"] = prefixed(v["components"], alias)
            if "lines_active" in v:
                objs["outline"] = prefixed(v["lines_active"], alias)
            for kk in v:
                if kk not in ("components", "lines_active"):
                    raise ConvertError(where + ": model." + kk)
            n["objects"] = objs
        elif k == "event":
            ev = {}
            for kk, vv in v.items():
                if kk == "index" and vv == -1:
                    continue      # no event at this stop (the old default)
                if kk == "index":
                    if vv not in names:
                        raise ConvertError(where + ": event index %r has no name" % vv)
                    ev["name"] = names[vv]
                else:
                    ev[kk] = vv
            if "name" in ev:
                n["event"] = ev
        else:
            n[k] = copy.deepcopy(v)
    return n


# ------------------------------------------------------------------- driver

def load(path):
    with open(path, encoding="utf-8-sig") as f:
        return json.load(f)


def label(g):
    """A label or name in a tour reference: "/" separates aliases, so a
    slash of its own is written "//" ("TT2/TT10" -> "TT2//TT10")."""
    if not isinstance(g, str):
        return g
    if g.startswith("/") or g.endswith("/"):
        raise ConvertError("a label or name can't start or end with \"/\": %r" % g)
    return g.replace("/", "//")


SMOOTHSTEP_KEY = "smoothstep(a, b, x)"
SMOOTHSTEP_DEF = "min(1,max(0,(x-a)/(b-a)))**2*(3-2*min(1,max(0,(x-a)/(b-a))))"


def with_smoothstep(obj):
    """smoothstep isn't built in (2026-12-31): a file whose formulas call it
    carries the definition first among its own library functions (libraries
    don't cross includes, so each file its own copy)."""
    if not isinstance(obj, dict) or "smoothstep(" not in json.dumps(obj):
        return obj
    if "library" not in obj:   # the library goes after the header
        obj = {k: v for k, v in [(k, v) for k, v in obj.items() if k == "header"] + [("library", {})]
               + [(k, v) for k, v in obj.items() if k != "header"]}
    lib = obj["library"]
    fns = lib.get("functions") or {}
    if SMOOTHSTEP_KEY not in fns:
        lib["functions"] = {SMOOTHSTEP_KEY: SMOOTHSTEP_DEF, **fns}
    return obj


def dump(obj, path):
    obj = with_smoothstep(obj)
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        write_pretty(f, obj, 0)
        f.write("\n")


def flat(obj):
    return json.dumps(obj, ensure_ascii=False, separators=(", ", ": "))


def short(obj, budget=100):
    """True if obj's JSON is at most budget characters (stops counting early)."""
    def size(o, left):
        if isinstance(o, dict):
            n = 2
            for k, v in o.items():
                n += len(k) + 6 + size(v, left - n)
                if n > left:
                    return n
            return n
        if isinstance(o, list):
            n = 2
            for v in o:
                n += 2 + size(v, left - n)
                if n > left:
                    return n
            return n
        return len(json.dumps(o, ensure_ascii=False))
    return size(obj, budget) <= budget


def write_pretty(f, obj, depth):
    """Dicts opened up to three levels deep when long; lists of objects one
    per line; everything deeper on one line. Written piece by piece."""
    pad = " " * depth
    if short(obj):
        f.write(flat(obj))
    elif isinstance(obj, dict) and depth < 3:
        f.write("{")
        for i, (k, v) in enumerate(obj.items()):
            f.write(("," if i else "") + "\n" + pad + " " + json.dumps(k, ensure_ascii=False) + ": ")
            write_pretty(f, v, depth + 1)
        f.write("\n" + pad + "}")
    elif isinstance(obj, list) and obj and depth < 4 and all(isinstance(x, dict) for x in obj):
        f.write("[")
        for i, x in enumerate(obj):
            f.write(("," if i else "") + "\n" + pad + " ")
            if depth < 2:
                write_pretty(f, x, depth + 1)
            else:
                f.write(flat(x))
        f.write("\n" + pad + "]")
    else:
        f.write(flat(obj))


def alias_for(model_rel, model_title):
    stem = os.path.splitext(os.path.basename(model_rel))[0]
    if stem == "Celestial Sphere":
        return "sky"
    return (model_title or stem).replace("/", "-").strip()


EMPTY = {"Empty Model.json", "Empty Events.json"}


def main(argv):
    ap = argparse.ArgumentParser()
    ap.add_argument("old")
    ap.add_argument("out")
    ap.add_argument("--only", default=None, help="convert only files whose path contains this")
    ap.add_argument("--max-mb", type=float, default=60)
    a = ap.parse_args(argv)
    old = a.old
    files = {"Models": {}, "Events": {}, "Tours": {}}
    for kind in files:
        base = os.path.join(old, kind)
        for d, _, fs in os.walk(base):
            for f in fs:
                if f.endswith(".json"):
                    rel = os.path.relpath(os.path.join(d, f), base).replace("\\", "/")
                    files[kind][rel] = os.path.join(d, f)

    def heads(kind):
        out = {}
        for rel, p in files[kind].items():
            with open(p, encoding="utf-8-sig") as f:
                txt = f.read(200000)
            h = {}
            for k in ("model_file", "event_file", "title", "hidden"):
                m = re.search(r'"%s"\s*:\s*("(?:[^"\\]|\\.)*"|true|false)' % k, txt)
                if m:
                    h[k] = json.loads(m.group(1))
            out[rel] = h
        return out
    mh, eh, th = heads("Models"), heads("Events"), heads("Tours")

    def find(kind, ref, where):
        """A header reference: a path under the kind's root, else a unique file name."""
        if not ref:
            return None
        ref = ref.replace("\\", "/").lstrip("/")
        if ref in files[kind]:
            return ref
        same = [r for r in files[kind] if os.path.basename(r) == os.path.basename(ref)]
        if len(same) == 1:
            return same[0]
        raise ConvertError("%s: %s \"%s\" %s" % (where, kind, ref, "is ambiguous" if same else "not found"))

    for hs, kind in ((eh, "Events"), (mh, "Models"), (th, "Tours")):
        for rel, h in hs.items():
            for key, target in (("model_file", "Models"), ("event_file", "Events")):
                if h.get(key) and os.path.basename(h[key]) not in EMPTY:
                    h[key] = find(target, h[key], "%s/%s" % (kind, rel))
                elif h.get(key):
                    h[key] = None

    # pairing: an events file includes its model
    paired_models = {}
    for rel, h in eh.items():
        mf = h.get("model_file")
        if mf:
            paired_models.setdefault(mf, []).append(rel)

    def new_model_rel(rel):
        stem = rel[:-5]
        if rel in paired_models and not stem.endswith("Model"):
            stem += " Model"
        return stem + ".vscene.json"

    def new_event_rel(rel):
        return rel[:-5] + ".vscene.json"

    targets = {}
    for rel in files["Models"]:
        if os.path.basename(rel) not in EMPTY:
            targets.setdefault(new_model_rel(rel), []).append("Models/" + rel)
    for rel in files["Events"]:
        if os.path.basename(rel) not in EMPTY:
            targets.setdefault(new_event_rel(rel), []).append("Events/" + rel)
    clash = {k: v for k, v in targets.items() if len(v) > 1}
    if clash:
        raise ConvertError("new paths that clash: %r" % clash)

    # tours: which event indices they name, and where they go
    event_names = {}
    tour_plan = {}
    for rel, p in files["Tours"].items():
        h = th[rel]
        mf, ef = h.get("model_file"), h.get("event_file")
        if ef and os.path.basename(ef) in EMPTY:
            ef = None
        if ef:
            if ef not in files["Events"]:
                raise ConvertError("Tours/%s: event_file %s not found" % (rel, ef))
            emf = eh[ef].get("model_file")
            if mf and emf != mf:
                raise ConvertError("Tours/%s: its model %s isn't its events' model %s" % (rel, mf, emf))
            top = new_event_rel(ef)
            alias = alias_for(mf, mh.get(mf, {}).get("title")) if mf else None
        elif mf:
            top = new_model_rel(mf)
            alias = None
        else:
            raise ConvertError("Tours/%s: no model or events" % rel)
        tour_plan[rel] = (top, alias, ef)
        if ef:
            if a.only is None or a.only in rel or a.only in ef:
                tour = load(p)
                for s in tour.get("scenes") or []:
                    ev = (s.get("event") or {})
                    if ev.get("index", -1) != -1:
                        event_names.setdefault(ef, set()).add(ev["index"])
                for dd in ((tour.get("header") or {}).get("defaults") or {}).get("event", {}), :
                    if "index" in dd:
                        event_names.setdefault(ef, set()).add(dd["index"])

    warnings = []
    errors = []
    written = 0

    def rel_include(from_new, to_new):
        return os.path.relpath(to_new, os.path.dirname(from_new) or ".").replace("\\", "/")

    def wanted(path):
        return a.only is None or a.only in path

    for rel, p in sorted(files["Models"].items()):
        if os.path.basename(rel) in EMPTY or not wanted("Models/" + rel):
            continue
        if os.path.getsize(p) > a.max_mb * 1e6:
            warnings.append("Models/%s: skipped (over %g MB)" % (rel, a.max_mb))
            continue
        try:
            root = load(p)
            new = ModelConverter(root, rel, warnings).convert()
            if rel in paired_models:
                new["header"]["hidden"] = True
            dump(new, os.path.join(a.out, new_model_rel(rel)))
            written += 1
        except ConvertError as e:
            errors.append("Models/%s: %s" % (rel, e))

    for rel, p in sorted(files["Events"].items()):
        if os.path.basename(rel) in EMPTY or not wanted("Events/" + rel):
            continue
        if os.path.getsize(p) > a.max_mb * 1e6:
            warnings.append("Events/%s: skipped (over %g MB)" % (rel, a.max_mb))
            continue
        try:
            root = load(p)
            mf = eh[rel].get("model_file")
            inc = None
            if mf:
                inc = {"file": rel_include(new_event_rel(rel), new_model_rel(mf)),
                       "as": alias_for(mf, mh.get(mf, {}).get("title"))}
            names = {i: "Event %d" % (i + 1) for i in sorted(event_names.get(rel, ()))}
            new = EventConverter(root, rel, warnings, param_renames(root)).convert(inc, names)
            dump(new, os.path.join(a.out, new_event_rel(rel)))
            written += 1
            del root, new
        except ConvertError as e:
            errors.append("Events/%s: %s" % (rel, e))

    for rel, p in sorted(files["Tours"].items()):
        if not wanted("Tours/" + rel) and not (tour_plan[rel][2] and wanted(tour_plan[rel][2])):
            continue
        top, alias, ef = tour_plan[rel]
        try:
            tour = load(p)
            names = {i: "Event %d" % (i + 1) for i in sorted(event_names.get(ef, ()))} if ef else {}
            h = tour.get("header") or {}
            new_rel = os.path.join(os.path.dirname(top), os.path.basename(rel)[:-5] + ".vtour.json").replace("\\", "/")
            header = {"version": VERSION}
            for k in ("title",):
                if k in h:
                    header[k] = h[k]
            if "units" in h:
                header["units"] = h["units"]
            for k in ("hidden", "camera_editor"):
                if k in h:
                    header[k] = h[k]
            header["include"] = [{"file": rel_include(new_rel, top),
                                  "as": os.path.basename(top)[:-len(".vscene.json")].replace("/", "-")}]
            for k in h:
                if k not in ("version", "title", "units", "hidden", "camera_editor", "model_file", "event_file", "defaults"):
                    header[k] = h[k]
            out = {"header": header}
            if h.get("defaults"):
                out["library"] = {"defaults": tour_stop(h["defaults"], alias, names, "header.defaults")}
            out["stops"] = [tour_stop(s, alias, names, "scene %d" % i) for i, s in enumerate(tour.get("scenes") or [])]
            dump(out, os.path.join(a.out, new_rel))
            written += 1
        except ConvertError as e:
            errors.append("Tours/%s: %s" % (rel, e))

    print("written %d" % written)
    if os.name == "nt":
        import ctypes
        from ctypes import wintypes

        class PMC(ctypes.Structure):
            _fields_ = [("cb", wintypes.DWORD), ("PageFaultCount", wintypes.DWORD),
                        ("PeakWorkingSetSize", ctypes.c_size_t), ("WorkingSetSize", ctypes.c_size_t),
                        ("QuotaPeakPagedPoolUsage", ctypes.c_size_t), ("QuotaPagedPoolUsage", ctypes.c_size_t),
                        ("QuotaPeakNonPagedPoolUsage", ctypes.c_size_t), ("QuotaNonPagedPoolUsage", ctypes.c_size_t),
                        ("PagefileUsage", ctypes.c_size_t), ("PeakPagefileUsage", ctypes.c_size_t)]
        pmc = PMC()
        pmc.cb = ctypes.sizeof(PMC)
        k32 = ctypes.WinDLL("kernel32")
        psapi = ctypes.WinDLL("psapi")
        k32.GetCurrentProcess.restype = wintypes.HANDLE
        psapi.GetProcessMemoryInfo.argtypes = [wintypes.HANDLE, ctypes.c_void_p, wintypes.DWORD]
        if psapi.GetProcessMemoryInfo(k32.GetCurrentProcess(), ctypes.byref(pmc), pmc.cb):
            print("peak memory %d MB" % (pmc.PeakWorkingSetSize // 2 ** 20))
    for w in dict.fromkeys(warnings):
        print("WARN  " + w)
    for e in errors:
        print("ERROR " + e)
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
