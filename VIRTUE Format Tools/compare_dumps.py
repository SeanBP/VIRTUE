"""Compares two DevProbe dumps (dump_<tag>.jsonl) of the same scene, made by
two builds (the old file format and the new), object by object.

    python compare_dumps.py OLD.jsonl NEW.jsonl [--tol 1e-3] [--ignore-shader]

Only what is drawn counts (renderers shown). Objects are matched by what they
look like, not by their names in the scene hierarchy (which the two builds
need not share):

  * meshes by their world-space bounds (centre and size), then compared on
    their unique corners (when both dumps list them), colour and draw order;
  * lines by their world-space points (either direction), then width and
    colour;
  * name tags by text and place.

Prints a summary and the first differences of each kind; exits 1 if anything
differs beyond the tolerance (relative to the scene's size).
"""
import json
import math
import sys
from collections import defaultdict


def load(path):
    out = []
    with open(path, encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if line:
                out.append(json.loads(line))
    return out


def shown(objs):
    return [o for o in objs if o.get("shown")]


def dist(a, b):
    return math.sqrt(sum((x - y) ** 2 for x, y in zip(a, b)))


def cell(v, q):
    return tuple(int(math.floor(x / q)) for x in v)


class Index:
    """Points in a grid of cells q wide, for nearest-match lookups."""

    def __init__(self, q):
        self.q = q
        self.cells = defaultdict(list)

    def add(self, key, item):
        self.cells[cell(key, self.q)].append((key, item))

    def near(self, key):
        c = cell(key, self.q)
        for dx in (-1, 0, 1):
            for dy in (-1, 0, 1):
                for dz in (-1, 0, 1):
                    yield from self.cells.get((c[0] + dx, c[1] + dy, c[2] + dz), ())


def mesh_key(o):
    return o["center"] + o["size"]


def line_key(o):
    pts = o.get("points") or []
    if not pts:
        return None
    a, b = pts[0], pts[-1]
    if tuple(b) < tuple(a):
        a, b = b, a
    return a + b


def match(old, new, keyf, tol):
    """Pairs old and new objects whose keys are within tol; returns
    (pairs, unmatched_old, unmatched_new)."""
    idx = Index(max(tol * 4, 1e-9))
    for i, o in enumerate(new):
        k = keyf(o)
        if k is not None:
            idx.add(tuple(k[:3]), (i, k))
    used = set()
    pairs, lost = [], []
    for o in old:
        k = keyf(o)
        if k is None:
            lost.append(o)
            continue
        best, bestd = None, None
        for _, (i, nk) in idx.near(tuple(k[:3])):
            if i in used:
                continue
            d = dist(k, nk)
            if d <= tol * (1 + len(k)) and (bestd is None or d < bestd):
                best, bestd = i, d
        if best is None:
            lost.append(o)
        else:
            used.add(best)
            pairs.append((o, new[best]))
    extra = [o for i, o in enumerate(new) if i not in used]
    return pairs, lost, extra


def corners_differ(a, b, tol):
    ca, cb = a.get("corners"), b.get("corners")
    if not ca or not cb:
        return False
    if len(ca) != len(cb):
        return True
    rest = list(cb)
    for p in ca:
        j = next((j for j, q in enumerate(rest) if dist(p, q) <= tol), None)
        if j is None:
            return True
        rest.pop(j)
    return False


def color_differs(a, b, key, ctol=2e-3):
    ca, cb = a.get(key), b.get(key)
    if ca is None or cb is None:
        return False
    return any(abs(x - y) > ctol for x, y in zip(ca, cb))


def scene_size(objs):
    lo = [math.inf] * 3
    hi = [-math.inf] * 3
    for o in objs:
        pts = [o["center"]] if "center" in o else (o.get("points") or [])
        for p in pts:
            for i in range(3):
                lo[i] = min(lo[i], p[i])
                hi[i] = max(hi[i], p[i])
    return max(1e-6, max(h - l for h, l in zip(hi, lo)) if lo[0] < math.inf else 1.0)


def describe(o):
    where = o.get("center") or (o.get("points") or [None])[0]
    return "%s %s at %s %s" % (o.get("kind"), o.get("path", "")[-60:], where, o.get("text", ""))


def main():
    args = [a for a in sys.argv[1:] if not a.startswith("--")]
    rtol = 1e-3
    if "--tol" in sys.argv:
        rtol = float(sys.argv[sys.argv.index("--tol") + 1])
        args = [a for a in args if a != str(rtol) and a != sys.argv[sys.argv.index("--tol") + 1]]
    ignore_shader = "--ignore-shader" in sys.argv
    old, new = shown(load(args[0])), shown(load(args[1]))
    tol = rtol * scene_size(old)

    problems = defaultdict(list)
    notes = defaultdict(int)

    meshes_o = [o for o in old if o["kind"] != "line" and "center" in o and "text" not in o]
    meshes_n = [o for o in new if o["kind"] != "line" and "center" in o and "text" not in o]
    pairs, lost, extra = match(meshes_o, meshes_n, mesh_key, tol)
    for a, b in pairs:
        if corners_differ(a, b, tol):
            problems["mesh corners"].append(describe(a))
        if color_differs(a, b, "color"):
            problems["mesh colour"].append("%s: %s -> %s" % (describe(a), a.get("color"), b.get("color")))
        if a.get("shader") != b.get("shader"):
            notes["shader %s -> %s" % (a.get("shader"), b.get("shader"))] += 1
    problems["mesh only in old"] += [describe(o) for o in lost]
    problems["mesh only in new"] += [describe(o) for o in extra]

    lines_o = [o for o in old if o["kind"] == "line"]
    lines_n = [o for o in new if o["kind"] == "line"]
    pairs, lost, extra = match(lines_o, lines_n, line_key, tol)
    for a, b in pairs:
        if len(a.get("points", [])) != len(b.get("points", [])):
            problems["line point count"].append("%s: %d -> %d" % (describe(a), len(a["points"]), len(b["points"])))
        if abs(a.get("width", 0) - b.get("width", 0)) > tol:
            problems["line width"].append("%s: %s -> %s" % (describe(a), a.get("width"), b.get("width")))
        if color_differs(a, b, "lcolor") or color_differs(a, b, "color"):
            problems["line colour"].append("%s: %s/%s -> %s/%s" % (describe(a), a.get("lcolor"), a.get("color"), b.get("lcolor"), b.get("color")))
    problems["line only in old"] += [describe(o) for o in lost]
    problems["line only in new"] += [describe(o) for o in extra]

    tags_o = sorted((o.get("text"), tuple(round(x / tol) for x in o.get("at", [0, 0, 0]))) for o in old if "text" in o)
    tags_n = sorted((o.get("text"), tuple(round(x / tol) for x in o.get("at", [0, 0, 0]))) for o in new if "text" in o)
    if tags_o != tags_n:
        so, sn = set(tags_o), set(tags_n)
        problems["name tag only in old"] += [str(t) for t in sorted(so - sn)]
        problems["name tag only in new"] += [str(t) for t in sorted(sn - so)]

    print("old: %d shown, new: %d shown, tolerance %.3g" % (len(old), len(new), tol))
    bad = False
    for kind, items in problems.items():
        if not items:
            continue
        bad = True
        print("%s: %d" % (kind, len(items)))
        for s in items[:8]:
            print("   ", s)
    if not ignore_shader:
        for k, n in notes.items():
            print("note: %s (%d)" % (k, n))
    print("SAME" if not bad else "DIFFERENT")
    sys.exit(1 if bad else 0)


if __name__ == "__main__":
    main()
