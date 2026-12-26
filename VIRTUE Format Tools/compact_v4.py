#!/usr/bin/env python3
"""Makes converted 4.0.0 files smaller without changing what they draw.

    python compact_v4.py <converted root> [--only <substring>]

Passes, per scene file:
  round   - lengths to 1e-4 m or 5 significant digits, whichever is finer;
            times to 7 significant digits; everything else to 5;
  shared  - identical repeated objects (same shape and style, another place)
            become one collection and its instances;
  hoist   - per type, the most common value of a field goes into
            library.defaults when that saves space;
  drop    - fields equal to what the object would get without them.
Then every object is resolved (the new loader's rules, see resolve()) before
and after shared/hoist/drop, and the file is only rewritten if every field
of every object comes out the same. Tours get only round. Output is
compact JSON, one object per line.
"""
import argparse
import copy
import hashlib
import json
import math
import os
import re
import sys

MISSING = object()
NEW_BUILTIN = {"glow": False, "field": False}
NON_STYLE = {"collection", "type", "name", "group", "position", "rotation", "params", "objects"}
LENGTH_M = {"am": 1e-18, "fm": 1e-15, "pm": 1e-12, "nm": 1e-9, "um": 1e-6, "mm": 1e-3, "cm": 1e-2,
            "dm": 1e-1, "m": 1.0, "km": 1e3}
LENGTH_PARAMS = {"sx", "sy", "sz", "x0", "y0", "z0", "x1", "y1", "z1", "hx0", "hy0", "hz0", "hsmax"}


# ------------------------------------------------------------------ resolve

class Lib:
    def __init__(self, scene):
        lib = scene.get("library") or {}
        self.colls = lib.get("collections") or {}
        self.entries = [d for d in lib.get("defaults") or [] if d.get("type") != "events"]

    def members(self, name):
        d = self.colls.get(name)
        if d is None:
            return None
        return [d] if isinstance(d, dict) else d

    def matching(self, typ, groups):
        """Defaults entries for a leaf, most specific first."""
        out = []
        for spec in (3, 2, 1):
            for g in (groups if spec in (3, 2) else [None]):
                for e in self.entries:
                    et, eg = e.get("type"), e.get("group")
                    if spec == 3 and et == typ and eg == g and g is not None:
                        out.append(e)
                    elif spec == 2 and et is None and eg == g and g is not None:
                        out.append(e)
                    elif spec == 1 and et == typ and eg is None:
                        out.append(e)
        return out


def groups_of(chain):
    for n in chain:
        if "group" in n:
            g = n["group"]
            return g if isinstance(g, list) else [g]
    return []


def containers(scene):
    """(key, list) of every object list: top-level, common, each event's."""
    out = [("objects", scene.get("objects") or [])]
    for d in (scene.get("library") or {}).get("defaults") or []:
        if d.get("type") == "events" and d.get("objects"):
            out.append(("common", d["objects"]))
    for i, e in enumerate(scene.get("events") or []):
        out.append(("event %d" % i, e.get("objects") or []))
    return out


def leaves(scene, lib):
    """Yields (key, chain of nodes outer -> leaf) for every leaf object."""
    for key, objs in containers(scene):
        for i, o in enumerate(objs):
            def expand(chain, path, depth):
                node = chain[-1]
                c = node.get("collection")
                if c is None:
                    yield path, chain
                    return
                ms = lib.members(c)
                if ms is None or depth > 8:
                    yield path, chain    # a missing collection: kept as is
                    return
                for k, m in enumerate(ms):
                    yield from expand(chain + [m], path + (k,), depth + 1)
            for path, chain in expand([o], (key, i), 0):
                yield path, chain


def leaf_type(chain):
    for n in reversed(chain):
        if "type" in n:
            return n["type"]
    return None


def resolve_field(chain, f, entries, top_index, is_model):
    for n in chain:
        if f in n:
            return n[f]
    for e in entries:
        if f in e:
            return e[f]
    if f == "draw_order" and is_model:
        # (one draw order list: a static object without one is at 0, as an
        # animated one is; explicit_order_v4.py wrote the old places out)
        return 0
    return NEW_BUILTIN.get(f, MISSING)


def record(chain, lib, top_index, is_model):
    typ = leaf_type(chain)
    groups = groups_of(chain)
    entries = lib.matching(typ, groups)
    fields = set(NEW_BUILTIN)     # these always resolve, given or not
    for n in chain:
        fields |= set(n)
    for e in entries:
        fields |= set(e)
    fields -= {"collection", "position", "rotation", "params", "type", "group"}
    r = {"type": typ, "group": groups}
    for f in sorted(fields):
        v = resolve_field(chain, f, entries, top_index, is_model)
        if v is not MISSING:
            r[f] = v
    if is_model and "draw_order" not in r:
        r["draw_order"] = 0
    params = {}
    for e in reversed(entries):
        params.update(e.get("params") or {})
    for n in reversed(chain):
        params.update(n.get("params") or {})
    if params:
        r["params"] = params
    rots = [n.get("rotation") for n in chain]
    if all(x is None for x in rots):
        d = next((e["rotation"] for e in entries if "rotation" in e), None)
        rots = [d]
    pos = [n.get("position") for n in chain]
    if all(x is None for x in pos):
        d = next((e["position"] for e in entries if "position" in e), None)
        pos = [d]
    r["_rot"] = [x for x in rots if x is not None and x != [0, 0, 0]]
    r["_pos"] = [x for x in pos if x is not None and x != [0, 0, 0]]
    return r


def records(scene, is_model):
    """Per (container, top-level index): a digest of every leaf's resolved
    record, in order. Digests keep the memory small on the big files."""
    lib = Lib(scene)
    h = {}
    for path, chain in leaves(scene, lib):
        r = record(chain, lib, path[1], is_model)
        if "color" in r:
            r["color"] = norm_color(r["color"])
        d = h.setdefault(path[:2], hashlib.sha1())
        d.update(json.dumps(numbers(r), sort_keys=True, separators=(",", ":")).encode())
        d.update(b"|")
    return {k: v.digest() for k, v in h.items()}


def numbers(v):
    """1.0 and 1 are the same number to the loader."""
    if isinstance(v, float) and v == int(v) and abs(v) < 1e15:
        return int(v)
    if isinstance(v, dict):
        return {k: numbers(x) for k, x in v.items()}
    if isinstance(v, list):
        return [numbers(x) for x in v]
    return v


def norm_color(c):
    if isinstance(c, list) and len(c) == 3:
        return c + [1]
    return c


def same(a, b):
    # (a flag is never a number: "glow": 0 is the glow shader at its crisp
    # end, "glow": false no glow; Python's False == 0 would drop the 0)
    if isinstance(a, bool) != isinstance(b, bool):
        return False
    if isinstance(a, float) or isinstance(b, float):
        if isinstance(a, (int, float)) and isinstance(b, (int, float)):
            return a == b or abs(a - b) <= 1e-12 * max(abs(a), abs(b))
        return False
    if isinstance(a, dict) and isinstance(b, dict):
        return a.keys() == b.keys() and all(same(a[k], b[k]) for k in a)
    if isinstance(a, list) and isinstance(b, list):
        return len(a) == len(b) and all(same(x, y) for x, y in zip(a, b))
    return a == b


def compare(before, after):
    """Instancing nests a leaf one level deeper, so leaves are matched by
    container and top-level index, in order."""
    if before.keys() != after.keys():
        return "objects differ in number"
    bad = [k for k in before if before[k] != after[k]]
    return ("%d objects resolve differently, first %s" % (len(bad), bad[0])) if bad else None


# -------------------------------------------------------------------- round

def sig(x, digits):
    if x == 0:
        return 0
    if not math.isfinite(x):
        return x
    r = float("%.*g" % (digits, x))
    return int(r) if r == int(r) and abs(r) < 1e15 else r


DIGITS = 5          # significant digits for values that aren't lengths or times
TIME_DIGITS = 7     # a time error moves a track by C*dt, so times keep float32's


def round_length(x, eps):
    """To eps (1e-4 m in file units), or DIGITS significant digits,
    whichever is finer: big coordinates keep 1e-4 m, small sizes keep
    their digits."""
    if x == 0 or not math.isfinite(x):
        return 0 if x == 0 else x
    s = sig(x, DIGITS)
    if eps:
        a = round(x, max(0, math.ceil(-math.log10(eps))))
        r = a if abs(a - x) < abs(s - x) else s
    else:
        r = s
    r = float(r)
    return int(r) if r == int(r) and abs(r) < 1e15 else r


def round_value(v, kind, eps):
    if isinstance(v, bool) or v is None:
        return v
    if isinstance(v, (int, float)):
        if isinstance(v, int):
            return v
        if kind == "length":
            return round_length(v, eps)
        if kind == "time":
            return sig(v, TIME_DIGITS)
        return sig(v, DIGITS)
    if isinstance(v, list):
        return [round_value(x, kind, eps) for x in v]
    if isinstance(v, dict) and isinstance(v.get("keys"), list):
        # keyframes: [t, values...]; t is a time
        out = dict(v)
        out["keys"] = [[round_value(k[0], "time", eps)] + round_value(k[1:], kind, eps)
                       if isinstance(k, list) and k else k for k in v["keys"]]
        return out
    return v


def round_obj(o, eps):
    for k, v in list(o.items()):
        if k in ("position", "size", "vertices", "profile", "segment", "thickness"):
            o[k] = round_value(v, "length", eps)
        elif k == "color":
            o[k] = round_value(v, "color", eps)
        elif k == "params" and isinstance(v, dict):
            o[k] = {pk: round_value(pv, "length" if pk in LENGTH_PARAMS else "other", eps) for pk, pv in v.items()}
        elif k == "time":
            o[k] = round_value(v, "time", eps)
        elif k in ("rotation", "draw_order", "sides"):
            o[k] = round_value(v, "other", eps)
        elif isinstance(v, dict):
            round_obj(v, eps)
        elif isinstance(v, list) and v and all(isinstance(x, dict) for x in v):
            for x in v:
                round_obj(x, eps)
        if k == "color" and isinstance(o[k], list) and len(o[k]) == 4 and o[k][3] == 1:
            o[k] = o[k][:3]


# ------------------------------------------------------------------- shared

def share(scene, min_chars=40):
    """Identical repeated objects -> a collection and its instances. The
    instance keeps its place, name, group, draw_order and time; the shape and
    style move into the collection."""
    lib = scene.setdefault("library", {})
    colls = lib.setdefault("collections", {})
    keep = {"position", "rotation", "name", "group", "draw_order", "time"}
    # Functions an event defines for itself exist only inside that event (and
    # the same name can mean different things in two events), so an object
    # calling one stays where it is.
    own = set()
    for e in scene.get("events") or []:
        if isinstance(e, dict) and isinstance(e.get("functions"), dict):
            own |= {n.split("(")[0].strip() for n in e["functions"]}
    calls_own = re.compile(r"\b(?:%s)\s*\(" % "|".join(map(re.escape, sorted(own)))) if own else None
    saved = 0
    for key, objs in containers(scene):
        sigs = {}
        for i, o in enumerate(objs):
            if "collection" in o and len(o) <= 4:
                continue
            body = {k: v for k, v in o.items() if k not in keep}
            if not body:
                continue
            s = json.dumps(body, sort_keys=True, separators=(",", ":"))
            if calls_own and calls_own.search(s):
                continue
            if len(s) >= min_chars:
                sigs.setdefault(s, []).append(i)
        for s, idx in sigs.items():
            if len(idx) < 2:
                continue
            body = json.loads(s)
            name = None
            for k, d in colls.items():
                if d == body:
                    name = k
            if name is None:
                n = 1
                base = body.get("type") or "part"
                while "%s %d" % (base, n) in colls:
                    n += 1
                name = "%s %d" % (base, n)
                colls[name] = body
            for i in idx:
                o = objs[i]
                inst = {k: v for k, v in o.items() if k in keep}
                inst["collection"] = name
                objs[i] = inst
            saved += (len(idx) - 1) * len(s) - len(idx) * (len(name) + 16)
    if not colls:
        del lib["collections"]
    return saved


# ----------------------------------------------------------- drop and hoist

def fallbacks(scene, is_model, field_filter=None):
    """For every (node, field) that is some leaf's source: whether removing
    it would leave every such leaf with the same value."""
    lib = Lib(scene)
    ok = {}       # id(node), f -> bool
    nodes = {}
    for path, chain in leaves(scene, lib):
        typ = leaf_type(chain)
        entries = lib.matching(typ, groups_of(chain))
        seen = set()
        for i, n in enumerate(chain):
            nodes[id(n)] = n
            for f, v in n.items():
                composes = f in ("rotation", "position")
                if f in ("collection", "type", "name", "group", "params", "objects") or (f in seen and not composes):
                    if f in seen:
                        ok.setdefault((id(n), f), True)     # shadowed by an outer one
                    continue
                if field_filter and f not in field_filter:
                    seen.add(f)
                    continue
                seen.add(f)
                if f in ("rotation", "position"):
                    others = any(f in m for j, m in enumerate(chain) if j != i)
                    if v != [0, 0, 0]:
                        ok[(id(n), f)] = False
                        continue
                    if others:
                        good = True
                    else:
                        d = next((e[f] for e in entries if f in e), None)
                        good = d is None or d == [0, 0, 0]
                    ok[(id(n), f)] = ok.get((id(n), f), True) and good
                    continue
                nxt = MISSING
                for m in chain[i + 1:]:
                    if f in m:
                        nxt = m[f]
                        break
                if nxt is MISSING:
                    nxt = resolve_field([], f, entries, path[1], is_model)
                mine = norm_color(v) if f == "color" else v
                other = norm_color(nxt) if f == "color" and nxt is not MISSING else nxt
                good = other is not MISSING and same(mine, other)
                ok[(id(n), f)] = ok.get((id(n), f), True) and good
    return ok, nodes


def drop(scene, is_model):
    ok, nodes = fallbacks(scene, is_model)
    n = 0
    for (nid, f), good in ok.items():
        if good and f in nodes[nid]:
            del nodes[nid][f]
            n += 1
    return n


def hoist(scene, is_model):
    """Type defaults from the most common values, where that saves."""
    lib = Lib(scene)
    entries = (scene.setdefault("library", {})).setdefault("defaults", [])
    # leaves by type, with where each field comes from
    by_type = {}
    for path, chain in leaves(scene, lib):
        if chain[-1].get("collection"):
            continue
        typ = leaf_type(chain)
        by_type.setdefault(typ, []).append((path, chain))
    added = 0
    for typ, items in by_type.items():
        if typ is None:
            continue
        fields = {}
        for path, chain in items:
            for n in chain:
                for f, v in n.items():
                    if f in NON_STYLE or f == "draw_order" or f == "field":
                        continue
                    fields.setdefault(f, {}).setdefault(json.dumps(v, sort_keys=True), 0)
                    fields[f][json.dumps(v, sort_keys=True)] += 1
        for f, counts in fields.items():
            vtext, count = max(counts.items(), key=lambda kv: kv[1])
            v = json.loads(vtext)
            if count < 3:
                continue
            # leaves that reach the type level for f, and what they get now
            lib = Lib(scene)
            entry = next((e for e in lib.entries if e.get("type") == typ and "group" not in e), None)
            if entry is not None and f in entry:
                continue
            fix = {}          # id(leaf node) -> value it must now say itself
            bad = False
            for path, chain in leaves(scene, lib):
                if leaf_type(chain) != typ or chain[-1].get("collection"):
                    continue
                if any(f in n for n in chain):
                    continue
                ents = lib.matching(typ, groups_of(chain))
                if any(f in e for e in ents):
                    continue
                cur = resolve_field([], f, ents, path[1], is_model)
                if cur is not MISSING and same(cur, v):
                    continue
                leaf = chain[-1]
                if cur is MISSING:
                    bad = True
                    break
                if id(leaf) in fix and not same(fix[id(leaf)][1], cur):
                    bad = True
                    break
                fix[id(leaf)] = (leaf, cur)
            if bad or len(fix) * (len(f) + len(vtext) + 4) >= count * (len(f) + len(vtext) + 4) // 2:
                continue
            for leaf, cur in fix.values():
                leaf[f] = copy.deepcopy(cur)
            if entry is None:
                entry = {"type": typ}
                entries.append(entry)
            entry[f] = v
            added += 1
    if not entries:
        del scene["library"]["defaults"]
    return added


# -------------------------------------------------------------------- write

def write(obj, path):
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        write_compact(f, obj, 0)
        f.write("\n")


def write_compact(f, obj, depth):
    """Compact JSON; containers of objects one per line, two levels deep."""
    flat = lambda o: json.dumps(o, ensure_ascii=False, separators=(",", ":"))
    if isinstance(obj, dict) and depth < 2 and any(isinstance(v, (dict, list)) and len(flat(v)) > 200 for v in obj.values()):
        f.write("{")
        for i, (k, v) in enumerate(obj.items()):
            f.write(("," if i else "") + "\n" + json.dumps(k, ensure_ascii=False) + ":")
            write_compact(f, v, depth + 1)
        f.write("\n}")
    elif isinstance(obj, list) and obj and all(isinstance(x, dict) for x in obj) and len(obj) > 1:
        f.write("[")
        for i, x in enumerate(obj):
            f.write(("," if i else "") + "\n")
            if depth < 2 and isinstance(x, dict) and any(isinstance(v, list) and len(v) > 1 and all(isinstance(y, dict) for y in v) for v in x.values()):
                write_compact(f, x, depth + 1)
            else:
                f.write(flat(x))
        f.write("\n]")
    elif isinstance(obj, dict) and depth < 3 and len(flat(obj)) > 200:
        f.write("{")
        for i, (k, v) in enumerate(obj.items()):
            f.write(("," if i else "") + "\n" + json.dumps(k, ensure_ascii=False) + ":")
            write_compact(f, v, depth + 1)
        f.write("\n}")
    else:
        f.write(flat(obj))


# --------------------------------------------------------------------- main

def length_eps(scene):
    u = ((scene.get("header") or {}).get("units") or {}).get("length", "m")
    m = LENGTH_M.get(u.strip()) if isinstance(u, str) else None
    return (1e-4 / m) if m else None


def compact_file(path, stats):
    with open(path, encoding="utf-8") as f:
        scene = json.load(f)
    size0 = os.path.getsize(path)
    kind = "tours" if path.endswith(".vtour.json") else ("events" if scene.get("events") else "models")
    eps = length_eps(scene)
    if kind == "tours":
        for s in scene.get("stops") or []:
            cam = s.get("camera") or {}
            for k in ("position", "focus"):
                if k in cam:
                    cam[k] = round_value(cam[k], "length", eps)
    else:
        is_model = kind == "models"
        round_obj(scene, eps)
        before = records(scene, is_model)
        shared = share(scene)
        hoisted = hoist(scene, is_model)
        dropped = drop(scene, is_model)
        after = records(scene, is_model)
        problem = compare(before, after)
        if problem:
            raise RuntimeError("%s: compaction changed it: %s" % (path, problem))
        stats.setdefault("shared", 0)
        stats["shared"] += shared
    write(scene, path)
    size1 = os.path.getsize(path)
    s = stats.setdefault(kind, [0, 0])
    s[0] += size0
    s[1] += size1
    return size0, size1


def peak_mb():
    if os.name != "nt":
        return 0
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
        return pmc.PeakWorkingSetSize // 2 ** 20
    return 0


def main(argv):
    ap = argparse.ArgumentParser()
    ap.add_argument("root")
    ap.add_argument("--only")
    ap.add_argument("--min-mb", type=float, default=0)
    ap.add_argument("--max-mb", type=float, default=1e9)
    ap.add_argument("--verbose", action="store_true")
    a = ap.parse_args(argv)
    stats = {}
    bad = 0
    todo = []
    for d, _, fs in os.walk(a.root):
        for f in fs:
            if f.endswith((".vscene.json", ".vtour.json")):
                p = os.path.join(d, f)
                mb = os.path.getsize(p) / 2 ** 20
                if (not a.only or a.only in p) and a.min_mb <= mb < a.max_mb:
                    todo.append((mb, p))
    for mb, p in sorted(todo):
        try:
            s0, s1 = compact_file(p, stats)
            if a.verbose:
                print("%7.2f -> %7.2f MB  peak %4d MB  %s" % (s0 / 1e6, s1 / 1e6, peak_mb(), os.path.basename(p)), flush=True)
        except RuntimeError as e:
            print("ERROR", e)
            bad += 1
    print("files %d, peak memory %d MB" % (len(todo), peak_mb()))
    for k in ("models", "events", "tours"):
        if k in stats:
            o, n = stats[k]
            print("%-6s %8.1f MB -> %8.1f MB  x%.2f" % (k, o / 1e6, n / 1e6, n / o))
    print("shared (instancing) saved about %.1f MB" % (stats.get("shared", 0) / 1e6))
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
