#!/usr/bin/env python3
"""Rebuilds the labs' tour models with includes of the files they copy.

    python tour_includes.py <converted root> [--only <tour model substring>] [--dry]

Run on a converted tree (convert_v4.py output), before compact_v4.py.

A tour model holds copies of detector files and of the lab's complex file
(full size, or as miniatures). Each copy in PLAN becomes an include of its
file, placed by a transform fitted to the copy (rotation about the vertical,
offset, uniform scale), and the copied objects are removed:
  - a tour part that matches a file part (same type, every shape point within
    the tolerance) is the file's part;
  - a tour part of the copy's groups that matches none, but lies near an
    unmatched file part of the same type, is an older version of that part:
    the file's version wins (decisions of 2026-12-23);
  - other tour parts stay in the tour model.
The included files take the tour copy's group labels (where they have none)
and names (where they differ), so tours can name them through the alias:
"LHC tour/G" becomes "LHC tour/CMS/G". Each tour's references are rewritten
to select the same parts, then every stop is checked: the parts shown and
outlined before and after are matched by world geometry, and anything other
than the intended differences is reported.
"""
import argparse
import collections
import copy
import json
import math
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import compact_v4 as cp   # noqa: E402
import convert_v4 as cv   # noqa: E402

PP = "Particle Physics"

# Per tour model: the copies, in order. kind "detector": scale 1, the tour
# groups are the alias's ("CMS", "CMS: ..."); kind "mini": the groups listed.
# pair: how far (m, at the file's own size) an unmatched tour part may lie
# from an unmatched file part to count as an older version of it.
PLAN = {
    "CERN/LHC/LHC Tour Model.vscene.json": [
        ("detector", "ATLAS Model.vscene.json", "ATLAS", None),
        ("detector", "CMS Model.vscene.json", "CMS", None),
        ("detector", "ALICE Model.vscene.json", "ALICE", None),
        ("detector", "LHCb Model.vscene.json", "LHCb", None),
        ("detector", "MoEDAL.vscene.json", "MoEDAL", ["LHC forward region*"]),
        ("detector", "FASER.vscene.json", "FASER", ["LHC forward region*"]),
        ("detector", "SND_LHC.vscene.json", "SND@LHC", ["LHC forward region*"]),
        ("detector", "LHCf.vscene.json", "LHCf", ["LHC forward region*"]),
        ("detector", "TOTEM.vscene.json", "TOTEM", ["LHC forward region*"]),
        ("mini", "LHC Complex Model.vscene.json", "mini_open",
         ["LHC complex", "Large Hadron Collider", "Lead Ions", "TI8", "TT2/TT10", "SPS and TI2",
          "Experiments", "PS Booster", "Linac4", "Proton Synchrotron"]),
        ("mini", "LHC Complex Model.vscene.json", "mini_close", ["Closing miniature*"]),
    ],
    "BNL/EIC/EIC Tour Model.vscene.json": [
        ("detector", "ePIC Model.vscene.json", "ePIC", None),
        ("mini", "EIC Complex Model.vscene.json", "mini_open",
         ["EIC complex", "AGS Booster", "Alternating Gradient Synchrotron", "EBIS and the Linac",
          "Electron Cooling", "Electron Injector", "Two Storage Rings", "Experiments"]),
        ("mini", "EIC Complex Model.vscene.json", "mini_close", ["Closing miniature*"]),
    ],
    "BNL/RHIC/RHIC Tour Model.vscene.json": [
        ("detector", "STAR Model.vscene.json", "STAR", None),
        ("detector", "sPHENIX Model.vscene.json", "sPHENIX", None),
        ("mini", "RHIC Complex Model.vscene.json", "mini_open",
         ["RHIC complex", "AGS Booster", "Alternating Gradient Synchrotron", "EBIS and the Linac",
          "Relativistic Heavy Ion Collider", "Tandem Van de Graaff", "Experiments"]),
        ("mini", "RHIC Complex Model.vscene.json", "mini_close", ["RHIC complex, closing scenes", "RHIC miniature"]),
    ],
    "CERN/LEP/LEP Tour Model.vscene.json": [
        ("detector", "ALEPH Model.vscene.json", "ALEPH", None),
        ("detector", "DELPHI Model.vscene.json", "DELPHI", None),
        ("detector", "L3 Model.vscene.json", "L3", None),
        ("detector", "OPAL Model.vscene.json", "OPAL", None),
        ("mini", "LEP Complex Model.vscene.json", "mini_open",
         ["LEP complex", "LEP Ring", "Making the Beams", "PS and SPS", "Experiments"]),
        ("mini", "LEP Complex Model.vscene.json", "mini_close", ["LEP complex, closing scenes", "LEP miniature"]),
    ],
    "DESY/HERA Tour Model.vscene.json": [
        ("detector", "H1 Model.vscene.json", "H1", None),
        ("detector", "HERA-B Model.vscene.json", "HERA-B", None),
        ("detector", "HERMES Model.vscene.json", "HERMES", None),
        ("detector", "ZEUS Model.vscene.json", "ZEUS", None),
        ("mini", "HERA Complex Model.vscene.json", "mini_close", ["Closing miniature*"]),
    ],
    "Fermilab/Tevatron Tour Model.vscene.json": [
        ("detector", "CDF Model.vscene.json", "CDF", None),
        ("detector", "D0 Model.vscene.json", "D0", None),
        ("mini", "Tevatron Complex Model.vscene.json", "mini_open",
         ["Fermilab complex", "Booster", "Linac", "Main Injector and Recycler", "Making Antiprotons",
          "Tevatron", "Experiments", ""]),
    ],
    "JLab/JLab Tour Model.vscene.json": [
        ("detector", "CLAS12 Model.vscene.json", "CLAS12", None),
        ("detector", "GlueX Model.vscene.json", "GlueX", None),
        ("detector", "Hall A Model.vscene.json", "Hall A", None),
        ("detector", "Hall C Model.vscene.json", "Hall C", None),
        ("mini", "CEBAF Complex Model.vscene.json", "mini_close", ["Closing miniature*"]),
    ],
    "SLAC/SLAC Tour Model.vscene.json": [
        ("detector", "BaBar Model.vscene.json", "BaBar", None),
        ("detector", "Mark I Model.vscene.json", "Mark I", None),
        ("detector", "SLAC-MIT Experiment Model.vscene.json", "SLAC-MIT", None),
        ("detector", "SLD Model.vscene.json", "SLD", None),
        ("mini", "SLAC Complex Model.vscene.json", "mini_open",
         ["SLAC complex", "SLAC Linear Collider", "Two-Mile Linac", "SPEAR", "SPEAR injection line",
          "PEP and PEP-II", "End Station A", "Experiments"]),
        ("mini", "SLAC Complex Model.vscene.json", "mini_close", ["Closing miniature*"]),
    ],
}
MATCH_TOL = 0.02      # m at the file's own size: the same part (detectors)
MINI_TOL = 0.06       # the same, for miniatures (their places were rounded in the tour)
PAIR_TOL = 3.0        # m at the file's own size: an older version of it


# ------------------------------------------------------------ world space

def euler(r):
    """A file-frame rotation (deg, the object convention) as a 3x3 matrix."""
    x, y, z = (math.radians(a) for a in r)
    cx, sx, cy, sy, cz, sz = math.cos(x), math.sin(x), math.cos(y), math.sin(y), math.cos(z), math.sin(z)
    rx = [[1, 0, 0], [0, cx, -sx], [0, sx, cx]]
    ry = [[cy, 0, sy], [0, 1, 0], [-sy, 0, cy]]
    rz = [[cz, -sz, 0], [sz, cz, 0], [0, 0, 1]]
    return mul(ry, mul(rx, rz))


def mul(a, b):
    return [[sum(a[i][k] * b[k][j] for k in range(3)) for j in range(3)] for i in range(3)]


def app(a, v):
    return [a[i][0] * v[0] + a[i][1] * v[1] + a[i][2] * v[2] for i in range(3)]


I3 = [[1, 0, 0], [0, 1, 0], [0, 0, 1]]


def num3(v):
    return isinstance(v, list) and len(v) == 3 and all(isinstance(x, (int, float)) for x in v)


def ev(v, params):
    f = cv.value_fn(v, params, 1.0)
    return f(0.0) if f else None


def shape_points(r):
    """Points that pin down a leaf's shape in its own frame (None: unknown)."""
    t = r.get("type")
    prm = r.get("params") or {}
    loc = []
    try:
        if t == "hexahedron":
            for v in r.get("vertices") or []:
                loc.append([ev(x, prm) for x in v])
        elif t == "tube":
            n = int(ev(r.get("sides", 24), prm) or 24)
            for z, rad in r.get("profile") or []:
                z, rad = ev(z, prm), ev(rad, prm)
                for k in range(n):
                    a = 2 * math.pi * k / n
                    loc.append([rad * math.cos(a), rad * math.sin(a), z])
        elif t == "spheroid":
            s = r.get("size", 1)
            s = s if isinstance(s, list) else [s, s, s]
            s = [ev(x, prm) for x in s]
            loc = [[0, 0, 0]] + [[(s[0] if i == 0 else 0) * g / 2, (s[1] if i == 1 else 0) * g / 2,
                                  (s[2] if i == 2 else 0) * g / 2] for i in range(3) for g in (-1, 1)]
        elif t == "curve":
            pos = r.get("_curve")
            if pos is None:
                return None
            for k in range(9):
                s = k / 8
                f = [cv.value_fn(x, dict(prm, s=s), 1.0) if isinstance(x, str) else None for x in pos]
                loc.append([f[i](0.0) if f[i] else pos[i] for i in range(3)])
        else:
            return None
    except (TypeError, ValueError, ZeroDivisionError):
        return None
    if not loc or any(x is None for p in loc for x in p):
        return None
    return loc


class Leaf:
    __slots__ = ("top", "r", "pts", "cen", "type", "group", "name", "inc", "key")

    def style(self):
        return {k: self.r.get(k) for k in ("color", "glow", "field", "name")}


def leaves_of(scene):
    """World-space leaves of a scene's top-level objects (its own frame)."""
    lib = cp.Lib(scene)
    out = []
    for path, chain in cp.leaves(scene, lib):
        if path[0] != "objects":
            continue
        r = cp.record(chain, lib, path[1], True)
        ents = lib.matching(r.get("type"), cp.groups_of(chain))
        rots = [n.get("rotation") for n in chain]
        if all(x is None for x in rots):
            rots = [None] * (len(chain) - 1) + [next((e["rotation"] for e in ents if "rotation" in e), None)]
        poss = [n.get("position") for n in chain]
        if r.get("type") == "curve":
            # a curve's position is its formula in s: the leaf is placed by its chain above it
            r["_curve"] = poss[-1] if poss[-1] is not None else next((e["position"] for e in ents if "position" in e), None)
            poss = poss[:-1] + [None]
        elif all(x is None for x in poss):
            poss = [None] * (len(chain) - 1) + [next((e["position"] for e in ents if "position" in e), None)]
        p, m, ok = [0.0, 0.0, 0.0], I3, True
        for rot, pos in zip(rots, poss):
            if pos is not None:
                if not num3(pos):
                    ok = False
                    break
                q = app(m, pos)
                p = [p[i] + q[i] for i in range(3)]
            if rot is not None:
                if not num3(rot):
                    ok = False
                    break
                m = mul(m, euler(rot))
        lf = Leaf()
        lf.top, lf.r, lf.type = path[1], r, r.get("type")
        g = r.get("group") or []
        lf.group = g[0] if g else ""
        lf.name = r.get("name") or ""
        lf.inc, lf.key = None, path
        loc = shape_points(r) if ok else None
        if loc is None:
            lf.pts = None
            lf.cen = None
        else:
            lf.pts = [[p[i] + app(m, v)[i] for i in range(3)] for v in loc]
            lf.cen = [sum(v[i] for v in lf.pts) / len(lf.pts) for i in range(3)]
        for k in ("_pos", "_rot", "_curve", "draw_order"):
            r.pop(k, None)
        out.append(lf)
    return out


def place(pts, tr):
    ang, off, sc = tr
    m = euler([0, ang, 0])
    return [[app(m, [v[0] * sc, v[1] * sc, v[2] * sc])[i] + off[i] for i in range(3)] for v in pts]


# ---------------------------------------------------------------- fitting

def procrustes(a, b, with_scale):
    """y rotation (deg), offset, scale taking points a onto points b."""
    n = len(a)
    ca = [sum(p[i] for p in a) / n for i in range(3)]
    cb = [sum(p[i] for p in b) / n for i in range(3)]
    sxx = sum((p[0] - ca[0]) * (q[0] - cb[0]) + (p[2] - ca[2]) * (q[2] - cb[2]) for p, q in zip(a, b))
    sxz = sum((p[2] - ca[2]) * (q[0] - cb[0]) - (p[0] - ca[0]) * (q[2] - cb[2]) for p, q in zip(a, b))
    ang = math.degrees(math.atan2(sxz, sxx))
    m = euler([0, ang, 0])
    sc = 1.0
    if with_scale:
        num = sum(sum(app(m, [p[i] - ca[i] for i in range(3)])[i] * (q[i] - cb[i]) for i in range(3)) for p, q in zip(a, b))
        den = sum(sum((p[i] - ca[i]) ** 2 for i in range(3)) for p in a)
        sc = num / den if den else 1.0
    q = app(m, ca)
    return ang, [cb[i] - sc * q[i] for i in range(3)], sc


def unique_names(xs):
    d = collections.defaultdict(list)
    for x in xs:
        if x.name and x.cen is not None:
            d[x.name].append(x.cen)
    return {k: v[0] for k, v in d.items() if len(v) == 1}


def match(S, T, tr, tol, used=None):
    """File leaves S placed by tr against tour leaves T: [(s, t or None, err)]."""
    used = set() if used is None else used
    cell = max(tol * 8, 1e-3)
    grid = collections.defaultdict(list)
    for j, y in enumerate(T):
        if y.cen is not None:
            grid[tuple(int(math.floor(v / cell)) for v in y.cen)].append(j)
    res = []
    for x in S:
        if x.pts is None:
            res.append((x, None, None))
            continue
        pts = place(x.pts, tr)
        cen = [sum(v[i] for v in pts) / len(pts) for i in range(3)]
        key = tuple(int(math.floor(v / cell)) for v in cen)
        cand = [j for dx in (-1, 0, 1) for dy in (-1, 0, 1) for dz in (-1, 0, 1)
                for j in grid.get((key[0] + dx, key[1] + dy, key[2] + dz), ())
                if j not in used and T[j].type == x.type and len(T[j].pts) == len(pts)]
        cand.sort(key=lambda j: math.dist(T[j].cen, cen))
        hit = None
        ok = []
        for j in cand[:60]:
            if math.dist(T[j].cen, cen) > tol:
                break
            e = max(math.dist(p, q) for p, q in zip(pts, T[j].pts))
            if e < tol:
                ok.append((T[j].name != x.name, e, j))
        if ok:
            # (parts with the same shape in one place: the same name first)
            _, e, j = min(ok)
            hit = (j, e)
        if hit is None:
            for j in cand[:8]:
                if math.dist(T[j].cen, cen) > tol:
                    break
                e = hausdorff(pts, T[j].pts)
                if e < tol:
                    hit = (j, e)
                    break
        if hit:
            used.add(hit[0])
            res.append((x, T[hit[0]], hit[1]))
        else:
            res.append((x, None, None))
    return res


def hausdorff(a, b):
    return max(max(min(math.dist(p, q) for q in b) for p in a), max(min(math.dist(p, q) for q in a) for p in b))


def fit(S, T, with_scale, report, scale_hint=None):
    sn, tn = unique_names(S), unique_names(T)
    common = sorted(set(sn) & set(tn))
    trs = []
    if len(common) >= 3:
        trs.append(procrustes([sn[k] for k in common], [tn[k] for k in common], with_scale))
    if not with_scale:
        trs.append((0.0, [0.0, 0.0, 0.0], 1.0))
    sample = S[:: max(1, len(S) // 150)]

    def score(tr):
        return sum(1 for _, y, _ in match(sample, T, tr, max(0.3 * tr[2], 0.002) if tr[2] < 0.5 else 0.3) if y is not None)
    if trs:
        trs = [refine(S, T, tr, with_scale) for tr in trs]
        best = max(trs, key=score)
        if score(best) >= max(3, len(sample) // 4):
            return finish(S, T, best, with_scale)
        trs = []
    if not trs and (not with_scale or scale_hint):
        # no shared names: search the angle about the centroids (a miniature
        # at the scale of the file's other copy)
        cs = [sum(x.cen[i] for x in S if x.cen) / len(S) for i in range(3)]
        ct = [sum(x.cen[i] for x in T if x.cen) / len(T) for i in range(3)]
        sample = S[:: max(1, len(S) // 120)]
        best = None
        s0 = scale_hint or 1.0
        for k in range(720):
            ang = k * 0.5
            m = euler([0, ang, 0])
            q = app(m, cs)
            tr = (ang, [ct[i] - s0 * q[i] for i in range(3)], s0)
            n = sum(1 for _, y, _ in match(sample, T, tr, 0.3 * s0 if s0 < 0.5 else 0.3) if y is not None)
            if best is None or n > best[0]:
                best = (n, tr)
        trs.append(best[1])
    if not trs:
        return None
    return finish(S, T, refine(S, T, trs[0], with_scale), with_scale)


def refine(S, T, tr, with_scale):
    """Least squares on the centers of the parts matched loosely."""
    for _ in range(3):
        tol = max(0.3 * tr[2], 0.002) if tr[2] < 0.5 else 0.3
        res = [(x, y) for x, y, _ in match(S, T, tr, tol) if y is not None]
        if len(res) < 3:
            break
        tr = procrustes([x.cen for x, _ in res], [y.cen for _, y in res], with_scale)
    return tr


def finish(S, T, tr, with_scale):
    """Least squares on every shape point of the parts that match closely."""
    for tol in (0.1, MATCH_TOL, MATCH_TOL):
        res = [(x, y) for x, y, _ in match(S, T, tr, tol * tr[2]) if y is not None]
        if len(res) < 3:
            break
        # (tubes turned by whole facets have their points in another order: centers only)
        a, b = [], []
        for x, y in res:
            if max(math.dist(p, q) for p, q in zip(place(x.pts, tr), y.pts)) < tol * tr[2]:
                a += x.pts
                b += y.pts
            else:
                a.append(x.cen)
                b.append(y.cen)
        tr = procrustes(a, b, with_scale)
    if not with_scale:
        tr = (tr[0], tr[1], 1.0)
    return tr


# ---------------------------------------------------------------- the plan

def in_groups(g, pats):
    for p in pats:
        if p.endswith("*") and g.startswith(p[:-1]):
            return True
        if g == p:
            return True
    return False


def detector_groups(alias):
    return [alias, alias + ":*", alias + " *"]


def load(p):
    with open(p, encoding="utf-8-sig") as f:
        return json.load(f)


def dump(obj, p):
    cv.dump(obj, p)


def fmt_tr(tr):
    return "y %.6f deg, offset [%s], scale %.9g" % (tr[0], ", ".join("%.6f" % v for v in tr[1]), tr[2])


class Rebuild:
    def __init__(self, root, rel, plan, out):
        self.root, self.rel, self.plan, self.out = root, rel, plan, out
        self.path = os.path.join(root, PP, rel)
        self.dir = os.path.dirname(self.path)
        self.scene = load(self.path)
        self.leaves = leaves_of(self.scene)
        self.files = {}         # file -> (scene, leaves)
        self.copies = []        # dicts per include
        self.moved = {}         # tour leaf index -> (copy index, file leaf index, how)
        self.notes = []

    def say(self, *a):
        line = " ".join(str(x) for x in a)
        self.notes.append(line)
        print(line)

    def file(self, fn):
        if fn not in self.files:
            sc = load(os.path.join(self.dir, fn))
            u = (sc["header"].get("units") or {}).get("length", "m")
            if u != (self.scene["header"].get("units") or {}).get("length", "m"):
                raise SystemExit("%s: units %s differ from the tour model's" % (fn, u))
            self.files[fn] = (sc, leaves_of(sc))
        return self.files[fn]

    def run(self):
        T = self.leaves
        self.say("##", self.rel, "-", len(self.scene["objects"]), "objects,", len(T), "leaves")
        for kind, fn, alias, extra in self.plan:
            pats = detector_groups(alias) + (extra or []) if kind == "detector" else extra
            pool_idx = [i for i, t in enumerate(T) if i not in self.moved and t.cen is not None and in_groups(t.group, pats)]
            pool = [T[i] for i in pool_idx]
            scene, S = self.file(fn)
            S_ok = [x for x in S if x.cen is not None]
            hint = next((c["tr"][2] for c in self.copies if c["file"] == fn), None)
            tr = fit(S_ok, pool, kind == "mini", self.say, hint) if pool else None
            if tr is None:
                self.say("  %s (%s): no copy found (%d candidate parts)" % (alias, fn, len(pool)))
                continue
            sc = tr[2]
            res = match(S, pool, tr, (MINI_TOL if kind == "mini" else MATCH_TOL) * sc)
            ci = len(self.copies)
            pos_of = {id(t): i for i, t in zip(pool_idx, pool)}
            fidx = {id(x): k for k, x in enumerate(S)}
            matched = [(x, y, e) for x, y, e in res if y is not None]
            if len(matched) < 0.5 * min(len(S_ok), len(pool)):
                self.say("  %s (%s): PROBLEM: only %d of %d parts match (%s): no include made"
                         % (alias, fn, len(matched), len(S_ok), fmt_tr(tr)))
                continue
            # shared groups (another file's beamline, say): only a file group
            # whose every part is an exact copy moves; otherwise the tour keeps its own
            own = detector_groups(alias) if kind == "detector" else extra
            if kind == "detector" and extra:
                by_fg = collections.defaultdict(list)
                for x in S:
                    by_fg[x.group].append(x)
                shared = collections.defaultdict(list)
                for x, y, e in matched:
                    if not in_groups(y.group, own):
                        shared[x.group].append((x, y, e))
                undo = set()
                for fg, ms in shared.items():
                    if fg and len(ms) < len(by_fg[fg]):
                        undo |= {id(y) for _, y, _ in ms}
                        self.say("    %s's own %r (%d parts) isn't the tour's (%d match): the tour keeps its parts, the file's aren't shown"
                                 % (alias, fg, len(by_fg[fg]), len(ms)))
                matched = [m for m in matched if id(m[1]) not in undo]
            for x, y, e in matched:
                self.moved[pos_of[id(y)]] = (ci, fidx[id(x)], "same")
            # older versions: unmatched copy parts near unmatched file parts
            un_s = [x for x, y, _ in res if y is None and x.pts is not None]
            taken = {pos_of[id(y)] for _, y, _ in matched}
            un_t = [i for i in pool_idx if i not in taken and i not in self.moved and in_groups(T[i].group, own)]
            pairs = []
            cand = []
            for x in un_s:
                cen = [sum(v[i] for v in place(x.pts, tr)) / len(x.pts) for i in range(3)]
                for i in un_t:
                    if T[i].type == x.type:
                        d = math.dist(T[i].cen, cen) / sc
                        if d < PAIR_TOL:
                            cand.append((T[i].name != x.name, d, fidx[id(x)], i))
            cand.sort()
            used_s, used_t = set(), set()
            for _, d, k, i in cand:
                if k in used_s or i in used_t:
                    continue
                used_s.add(k)
                used_t.add(i)
                pairs.append((k, i, d))
                self.moved[i] = (ci, k, "replaced")
            errs = [e / sc for _, _, e in matched]
            self.copies.append({"kind": kind, "file": fn, "alias": alias, "tr": tr, "groups": pats})
            self.say("  %s <- %s: %s" % (alias, fn, fmt_tr(tr)))
            self.say("    file %d leaves, copy candidates %d; same %d (max error %.2g m at file size); older versions replaced %d"
                     % (len(S), len(pool), len(matched), max(errs, default=0), len(pairs)))
            for k, i, d in pairs:
                self.say("      replaced: tour %s %r (%s) by file %r, %.3g m apart"
                         % (T[i].type, T[i].name, T[i].group, S[k].name, d))
            only_s = [S[k] for k in range(len(S)) if k not in {fidx[id(x)] for x, _, _ in matched} and k not in used_s]
            if only_s:
                self.say("    file only (now shown with the include): %d %s"
                         % (len(only_s), dict(collections.Counter("%s %s" % (x.type, x.name or "-") for x in only_s).most_common(8))))
            rest = [T[i] for i in un_t if i not in used_t]
            if rest:
                self.say("    copy-group parts kept in the tour model: %d %s"
                         % (len(rest), dict(collections.Counter("%s/%s" % (x.group, x.name or "-") for x in rest).most_common(8))))
            st = collections.Counter()
            for x, y, _ in matched:
                for f in ("color", "glow", "field"):
                    a, b = json.dumps(x.r.get(f)), json.dumps(y.r.get(f))
                    if a != b:
                        st[(f, b, a)] += 1
            for (f, b, a), n in st.most_common(10):
                self.say("    style now the file's: %d %s %s -> %s" % (n, f, b[:50], a[:50]))
        # objects: removed only when every leaf moved
        by_top = collections.defaultdict(list)
        for i, t in enumerate(T):
            by_top[t.top].append(i)
        self.remove = set()
        for top, idx in by_top.items():
            m = [i in self.moved for i in idx]
            if all(m):
                self.remove.add(top)
            elif any(m):
                self.say("  PROBLEM: object %d is partly a copy (%d of %d leaves): kept, its moved leaves undone"
                         % (top, sum(m), len(m)))
                for i in idx:
                    self.moved.pop(i, None)

    # ---- the included files take the tour's labels
    def label_files(self):
        T = self.leaves
        want_g = collections.defaultdict(dict)   # file -> top -> set of groups
        want_n = collections.defaultdict(dict)   # file -> leaf index -> name
        first = {}
        for ci, c in enumerate(self.copies):
            first.setdefault(c["file"], ci)
        for i, (ci, k, how) in sorted(self.moved.items()):
            fn = self.copies[ci]["file"]
            x = self.files[fn][1][k]
            if ci != first[fn]:
                continue    # labels from a file's first copy; the others are named through them
            want_g[fn].setdefault(x.top, collections.Counter())[T[i].group] += 1
            if T[i].name and T[i].name != x.name:
                prev = want_n[fn].get(k)
                if prev is not None and prev != T[i].name:
                    self.say("  PROBLEM: %s leaf %d named %r and %r by two copies" % (fn, k, prev, T[i].name))
                want_n[fn].setdefault(k, T[i].name)
        self.changed = set()
        for fn, tops in want_g.items():
            scene, S = self.files[fn]
            objs = scene["objects"]
            n_set = 0
            for top, cnt in tops.items():
                have = {S[k].group for k in range(len(S)) if S[k].top == top}
                if have != {""}:
                    continue        # labeled already: the file's labels stay
                if len(cnt) > 1:
                    self.say("  PROBLEM: %s object %d: its leaves are in tour groups %s" % (fn, top, dict(cnt)))
                g = cnt.most_common(1)[0][0]
                if g:
                    objs[top]["group"] = g
                    n_set += 1
            # file-only objects (no copy in the tour): the label of the nearest
            # labeled object, so they show with the parts around them
            labeled = [(x.cen, objs[x.top]["group"]) for x in S
                       if x.cen is not None and isinstance(objs[x.top].get("group"), str) and objs[x.top]["group"]]
            n_near = collections.Counter()
            if labeled and n_set:
                for top in sorted({x.top for x in S} - set(tops)):
                    if "group" in objs[top] or any(S[k].group for k in range(len(S)) if S[k].top == top):
                        continue
                    cs = [x.cen for x in S if x.top == top and x.cen is not None]
                    if not cs:
                        continue
                    c = [sum(v[i] for v in cs) / len(cs) for i in range(3)]
                    g = min(labeled, key=lambda cg: math.dist(cg[0], c))[1]
                    objs[top]["group"] = g
                    n_near[g] += 1
            if n_set:
                self.changed.add(fn)
                self.say("  %s: %d objects take the tour's group labels" % (fn, n_set))
            if n_near:
                self.say("  %s: %d file-only objects take their nearest neighbor's label: %s"
                         % (fn, sum(n_near.values()), dict(n_near)))
            names = want_n.get(fn) or {}
            n_names = 0
            per_top = collections.defaultdict(list)
            for k in range(len(S)):
                per_top[S[k].top].append(k)
            for k, nm in sorted(names.items()):
                top = S[k].top
                ks = per_top[top]
                if len(ks) == 1 or all(names.get(j) == nm for j in ks):
                    if objs[top].get("name") != nm:
                        old = S[k].name
                        objs[top]["name"] = nm
                        n_names += 1
                        self.say("    %s: name %r -> %r" % (fn, old, nm))
                else:
                    self.say("  PROBLEM: %s object %d: its members would need different names (%r)" % (fn, top, nm))
            if n_names:
                self.changed.add(fn)
        # leaves again, with the new labels
        for fn in list(self.files):
            scene = self.files[fn][0]
            self.files[fn] = (scene, leaves_of(scene))

    # ---- the tour model itself
    def write_model(self):
        sc = self.scene
        keep = [o for i, o in enumerate(sc["objects"]) if i not in self.remove]
        sc["objects"] = keep
        inc = []
        for c in self.copies:
            ang, off, s = c["tr"]
            e = {"file": c["file"], "as": c["alias"], "position": [round(v, 6) for v in off]}
            if abs(ang) > 1e-9:
                e["rotation"] = [0, round(ang, 7), 0]
            if abs(s - 1) > 1e-12:
                e["scale"] = float("%.10g" % s)
            inc.append(e)
        hdr = sc["header"]
        new_h = {}
        for k, v in hdr.items():
            new_h[k] = v
            if k == "units":
                new_h["include"] = inc
        if "include" not in new_h:
            new_h["include"] = inc
        sc["header"] = new_h
        lib = sc.get("library") or {}
        # collections and group defaults nothing uses any more
        colls = lib.get("collections") or {}
        used = set()

        def visit(o):
            c = o.get("collection")
            if c and c not in used:
                used.add(c)
                ms = colls.get(c)
                for m in ([ms] if isinstance(ms, dict) else ms or []):
                    visit(m)
        for o in keep:
            visit(o)
        for d in lib.get("defaults") or []:
            if "collection" in d:
                visit(d)
        n_c = len(colls)
        if colls:
            lib["collections"] = {k: v for k, v in colls.items() if k in used}
        groups = set()
        lf = leaves_of(sc)
        for x in lf:
            groups.update(x.r.get("group") or [])
        defs = lib.get("defaults") or []
        n_d = len(defs)
        lib["defaults"] = [d for d in defs if "group" not in d or d["group"] in groups]
        self.say("  tour model: %d objects (was %d), collections %d (was %d), defaults %d (was %d)"
                 % (len(keep), len(keep) + len(self.remove), len(lib.get("collections") or {}), n_c, len(lib["defaults"]), n_d))
        if not self.out:
            return
        dump(sc, self.path)
        for fn in sorted(self.changed):
            dump(self.files[fn][0], os.path.join(self.dir, fn))


# --------------------------------------------------------------- the tours

def tours_of(root, model_path):
    """(tour path, alias of the model in the tour's references)."""
    out = []
    for dp, _, fs in os.walk(root):
        for f in fs:
            if not f.endswith(".vtour.json"):
                continue
            tp = os.path.join(dp, f)
            t = load(tp)
            for inc in t["header"].get("include") or []:
                ep = os.path.normpath(os.path.join(dp, inc["file"]))
                if not os.path.exists(ep):
                    continue
                e = load(ep)
                for mi in e["header"].get("include") or []:
                    if os.path.normpath(os.path.join(os.path.dirname(ep), mi["file"])) == os.path.normpath(model_path):
                        out.append((tp, mi["as"]))
                break
    return sorted(out)


def ref_lists(tour):
    """Every objects.show / objects.outline list: (holder dict, key)."""
    out = []
    lib = tour.get("library") or {}
    d = lib.get("defaults") or {}
    if isinstance(d, dict) and isinstance(d.get("objects"), dict):
        for k in ("show", "outline"):
            if k in d["objects"]:
                out.append((d["objects"], k, "defaults"))
    for i, s in enumerate(tour.get("stops") or []):
        o = s.get("objects")
        if isinstance(o, dict):
            for k in ("show", "outline"):
                if k in o:
                    out.append((o, k, "stop %d" % i))
    return out


def split_ref(r):
    """A tour reference's parts: "/" separates, "//" is a slash of the
    label's own (read left to right)."""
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


def join_ref(*parts):
    return "/".join(p.replace("/", "//") for p in parts)


def as_list(v):
    return v if isinstance(v, list) else [v]


def rewrite_tours(rb, root):
    T = rb.leaves
    by_group = collections.defaultdict(list)
    for i, t in enumerate(T):
        by_group[t.group.lower()].append(i)
    # included files' leaves by group label (their own labels, after label_files)
    inc_groups = []
    for c in rb.copies:
        S = rb.files[c["file"]][1]
        d = collections.defaultdict(set)
        for k, x in enumerate(S):
            d[x.group.lower()].add(k)
        inc_groups.append(d)
    copy_leaves = [{k for i, (ci, k, _) in rb.moved.items() if ci == c} for c in range(len(rb.copies))]
    rb.numbered = {}
    results = []
    for tp, alias in tours_of(root, rb.path):
        tour = load(tp)
        old_tour = copy.deepcopy(tour)
        problems = []
        cache = {}

        def new_refs(ref):
            if ref in cache:
                return cache[ref]
            segs = split_ref(ref) if isinstance(ref, str) else None
            if not segs or len(segs) != 2 or segs[0] != alias or segs[1] == "*":
                cache[ref] = [ref]
                return cache[ref]
            g = segs[1]
            idx = by_group.get(g.lower(), [])
            if not idx:
                cache[ref] = [ref]
                return cache[ref]
            kept = [i for i in idx if i not in rb.moved or T[i].top not in rb.remove]
            out = [ref] if kept else []
            per = collections.defaultdict(set)
            for i in idx:
                if i in rb.moved and T[i].top in rb.remove:
                    ci, k, _ = rb.moved[i]
                    per[ci].add(k)
            for ci, X in sorted(per.items()):
                a = rb.copies[ci]["alias"]
                if X == copy_leaves[ci]:
                    out.append(join_ref(alias, a, "*"))
                    continue
                S = rb.files[rb.copies[ci]["file"]][1]
                only = set(range(len(S))) - copy_leaves[ci]     # file-only: they go with their label
                covered = set()
                for gg in sorted(inc_groups[ci]):
                    ks = inc_groups[ci][gg] - only
                    if gg and ks and ks <= X:
                        covered |= ks
                        real = next(x.group for x in S if x.group.lower() == gg)
                        out.append(join_ref(alias, a, real))
                # the rest by number: the file's top-level objects
                left = X - covered
                tops = sorted({S[k].top for k in left})
                for top in tops:
                    ks = {k for k in range(len(S)) if S[k].top == top} - only
                    if not ks <= X or ks & covered:
                        problems.append("%r: %s object %d is only partly shown" % (ref, a, top))
                    out.append(join_ref(alias, a, str(top)))
                if tops:
                    rb.numbered[a] = rb.numbered.get(a, 0) + len(tops)
            cache[ref] = out
            return out

        for holder, key, where in ref_lists(tour):
            refs = []
            for r in as_list(holder[key]):
                for n in new_refs(r):
                    if n not in refs:
                        refs.append(n)
            # a whole include named through all its groups is just "alias/*"
            holder[key] = refs
        results.append((tp, alias, old_tour, tour, problems))
    return results


# ---------------------------------------------------------------- the check

def shown(tour, alias, where_leaves, default_key):
    """Per stop: (show set, outline set) of leaf ids via where_leaves(ref)."""
    lib = tour.get("library") or {}
    d = (lib.get("defaults") or {}).get("objects") or {}
    out = []
    for s in tour.get("stops") or []:
        o = s.get("objects") or {}
        res = []
        for k in ("show", "outline"):
            refs = as_list(o[k]) if k in o else as_list(d.get(k, []))
            ids = set()
            for r in refs:
                ids |= where_leaves(r)
            res.append(ids)
        out.append(res)
    return out


def check(rb, root, results):
    """Old tour model + old refs against new model + includes + new refs,
    part by part in world space."""
    T = rb.leaves
    # the new world: kept tour leaves (from the written model) and placed include leaves
    new_scene = rb.scene
    NT = leaves_of(new_scene)
    world = []        # (label, leaf, pts)
    for x in NT:
        world.append(("", x, x.pts))
    rb.file_how = {}
    for ci, c in enumerate(rb.copies):
        e = next(i for i in new_scene["header"]["include"] if i["as"] == c["alias"])
        tr = (e.get("rotation", [0, 0, 0])[1], e["position"], e.get("scale", 1.0))
        S = rb.files[c["file"]][1]
        hows = {}
        for i, (cc, k, how) in rb.moved.items():
            if cc == ci:
                hows[k] = how if hows.get(k) != "same" else "same"
        for k, x in enumerate(S):
            world.append((c["alias"], x, place(x.pts, tr) if x.pts else None))
            if k in hows:
                rb.file_how[(c["alias"], id(x))] = hows[k]
    old_by_g = collections.defaultdict(set)
    for i, t in enumerate(T):
        old_by_g[t.group.lower()].add(i)
    new_by = collections.defaultdict(set)
    for j, (a, x, _) in enumerate(world):
        new_by[(a, x.group.lower())].add(j)
        new_by[(a, "*")].add(j)
        if a:
            new_by[(a, str(x.top))].add(j)
    lines = []
    for tp, alias, old_tour, tour, problems in results:
        name = os.path.relpath(tp, root)
        lines.append("== %s" % name)
        for p in problems:
            lines.append("  PROBLEM %s" % p)

        def old_where(r):
            segs = split_ref(r) if isinstance(r, str) else None
            if not segs or len(segs) != 2 or segs[0] != alias:
                return set()
            return set(range(len(T))) if segs[1] == "*" else old_by_g.get(segs[1].lower(), set())

        def new_where(r):
            segs = split_ref(r) if isinstance(r, str) else None
            if not segs or segs[0] != alias or len(segs) not in (2, 3):
                return set()
            if segs[1:] == ["*"]:
                return set(range(len(world)))
            if len(segs) == 3:
                return new_by.get((segs[1], segs[2].lower()), set())
            return new_by.get(("", segs[1].lower()), set())

        olds = shown(old_tour, alias, old_where, None)
        news = shown(tour, alias, new_where, None)
        unexpected = 0
        intended = collections.Counter()
        memo = {}
        for si, ((os_, oo), (ns, no)) in enumerate(zip(olds, news)):
            for kind, a, b in (("show", os_, ns), ("outline", oo, no)):
                k_ = (frozenset(a), frozenset(b))
                if k_ not in memo:
                    memo[k_] = compare_sets(a, b, T, world)
                miss, extra, sty = memo[k_]
                for i in miss:
                    tag = rb.moved.get(i)
                    if tag and tag[2] == "replaced":
                        intended["older version replaced (%s)" % kind] += 1
                    else:
                        unexpected += 1
                        lines.append("  stop %d %s: missing %s %r (%s)" % (si, kind, T[i].type, T[i].name, T[i].group))
                for j in extra:
                    a_, x, _ = world[j]
                    how = rb.file_how.get((a_, id(x))) if a_ else None
                    if a_ and how in (None, "replaced"):
                        intended["%s (%s)" % ("file's version of a replaced part" if how else "file-only part", kind)] += 1
                    else:
                        unexpected += 1
                        lines.append("  stop %d %s: extra %s %r (%s/%s)" % (si, kind, x.type, x.name, a_, x.group))
                for k, v in sty.items():
                    intended["style %s (%s)" % (k, kind)] += v
        for k, v in sorted(intended.items()):
            lines.append("  intended: %d %s" % (v, k))
        lines.append("  unexpected differences: %d" % unexpected)
    for ln in lines:
        print(ln)
    return lines


def compare_sets(old_ids, new_ids, T, world):
    """Tour leaves (ids into T) against world entries (ids into world):
    matched by geometry, then style. Returns (missing T ids, extra world ids,
    style differences)."""
    tol = 1e-3
    cell = 0.05
    grid = collections.defaultdict(list)
    for j in new_ids:
        pts = world[j][2]
        if pts:
            c = [sum(v[i] for v in pts) / len(pts) for i in range(3)]
            grid[tuple(int(math.floor(v / cell)) for v in c)].append((j, c))
    used = set()
    miss, sty = [], collections.Counter()
    for i in sorted(old_ids):
        x = T[i]
        if x.pts is None:
            continue
        key = tuple(int(math.floor(v / cell)) for v in x.cen)
        hit = None
        near = [(j, c) for dx in (-1, 0, 1) for dy in (-1, 0, 1) for dz in (-1, 0, 1)
                for j, c in grid.get((key[0] + dx, key[1] + dy, key[2] + dz), ())
                if j not in used and world[j][1].type == x.type and len(world[j][2]) == len(x.pts)
                and math.dist(c, x.cen) <= tol]
        near.sort(key=lambda jc: math.dist(jc[1], x.cen))
        for j, c in near:
            if max(math.dist(p, q) for p, q in zip(x.pts, world[j][2])) < tol:
                hit = j
                break
        if hit is None:
            # (the same points in another order: a tube turned by whole facets)
            for j, c in near[:8]:
                if hausdorff(x.pts, world[j][2]) < tol:
                    hit = j
                    break
        if hit is None:
            miss.append(i)
            continue
        used.add(hit)
        a, b = x.style(), world[hit][1].style()
        for k in ("color", "glow", "field", "name"):
            if json.dumps(a[k]) != json.dumps(b[k]):
                sty["%s %s -> %s" % (k, json.dumps(a[k])[:40], json.dumps(b[k])[:40])] += 1
    extra = [j for j in sorted(new_ids) if j not in used and world[j][2]]
    return miss, extra, sty


def main(argv):
    ap = argparse.ArgumentParser()
    ap.add_argument("root")
    ap.add_argument("--only")
    ap.add_argument("--dry", action="store_true", help="report only; write nothing")
    ap.add_argument("--report")
    a = ap.parse_args(argv)
    lines = []
    for rel, plan in PLAN.items():
        if a.only and a.only not in rel:
            continue
        if not os.path.exists(os.path.join(a.root, PP, rel)):
            continue
        rb = Rebuild(a.root, rel, plan, not a.dry)
        rb.run()
        rb.label_files()
        results = rewrite_tours(rb, a.root)
        rb.write_model()
        lines += rb.notes
        lines += check(rb, a.root, results)
        if not a.dry:
            for tp, alias, old_tour, tour, problems in results:
                dump(tour, tp)
    if a.report:
        with open(a.report, "w", encoding="utf-8") as f:
            f.write("\n".join(lines) + "\n")


if __name__ == "__main__":
    main(sys.argv[1:])
