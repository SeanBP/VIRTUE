#!/usr/bin/env python3
"""
VIRTUE Preview -- an ultra-lightweight VIRTUE Lite: renders VIRTUE model, event and tour JSON files to images,
drawn the way VIRTUE Lite draws them. Needs only Python 3, numpy and matplotlib.

    python3 virtue_preview.py --tour TOUR.json [options]
    python3 virtue_preview.py [--model MODEL.json] [--events EVENTS.json] [options]

  Reads file format 4.0.0 only, as VIRTUE does.

  * With a tour: one image per tour scene, using the model and events files the tour header names (as VIRTUE
    does) -- the scene's camera (perspective or orthographic), the model components it shows (with its
    highlighted lines), the event it plays, and its title/body text box. The header's files are looked for
    next to the tour, in ../Models and ../Events (the StreamingAssets layout), and in the current folder.
  * Without a tour: one image from VIRTUE's default camera (at x = 10 m looking at the origin), every model
    component shown, and event --event (default 0). A file that isn't given isn't drawn: no --model, no
    detector; no --events, no event.

Examples
    python3 virtue_preview.py --tour "StreamingAssets/Tours/EIC Tour.json" -o eic_tour --aspect 4:3 --format jpg
    python3 virtue_preview.py --tour T.json --scenes 0,4-6 --width 1280 --labels
    python3 virtue_preview.py --model ePIC.json --events "ePIC Events.json" --event 3

How it matches VIRTUE (VIRTUE Scripts/com.quantanaut.virtue.core and VIRTUE_Lite, and the Lite scene)
  * Geometry: blocks, toroids, hexahedra and spheroids are built with the same vertices and triangles, in the
    same order, as ModelGeometry.cs (so toroids keep their bore open); hits, blocks, hexahedra, clusters, jets
    and helical tracks as EventGeometry.cs. Units, header scale and the mirrored x axis as in the loaders.
  * Draw order: every part is see-through (Transparent/Diffuse: no depth writes, back faces culled), so the
    picture is purely the order things are drawn in. Model component k (in draw_order order) gets render queue
    count - k clamped to 1..2999, so earlier components draw later, i.e. on top; parts sharing a queue are
    sorted back to front above queue 2500 and front to back at or below it, as Unity does. Inside a part,
    triangles draw in mesh order. Then highlighted lines and name tags (queue 3000), then the event (3500,
    sorted back to front).
  * Lighting: flat white ambient plus the scene's two directional lights. Model meshes carry no normals in
    VIRTUE, so they show their plain colour; spheres, cubes and cones of events (and spheroids) are lit.
  * Camera: 60 deg vertical field of view, clip planes 0.05 m and 2500 m, black background. A tour scene with
    camera.projection "orthographic"/"ortho" uses an orthographic camera of half-height
    max(|position - focus|, 0.2) / 3, as TourData.cs sizes it.
  * Tour text: the translucent box at the bottom left with the scene title (bold 16) and body (14), laid
    out like the Lite UI (800x600 reference canvas, scaled to fit), text wrapped and cut off where VIRTUE
    cuts it. A scene with no title and no body shows no box.
  * Events are drawn as they stand once fully played (everything shown, beam particles gone); --time T
    shows the event at that time after the collision instead (in the event file's units.time) (negative times show the incoming beams).
"""
import argparse
import json
import math
import os
import re
import sys

import numpy as np
import matplotlib

matplotlib.use("Agg")
import matplotlib.pyplot as plt  # noqa: E402
from matplotlib.collections import PolyCollection  # noqa: E402
from matplotlib import font_manager  # noqa: E402
from matplotlib.font_manager import FontProperties  # noqa: E402
from matplotlib.textpath import TextPath  # noqa: E402

# ----------------------------------------------------------------------------------------------------------
# VIRTUE Lite constants (scripts and the level0 scene)
# ----------------------------------------------------------------------------------------------------------
FOV_DEG = 60.0                     # Main Camera field of view (vertical)
NEAR, FAR = 0.05, 2500.0           # Main Camera clip planes
DEFAULT_POSITION = (10.0, 0.0, 0.0)  # PlayerController.ResetPosition, looking at the origin
DEFAULT_FOCUS = (0.0, 0.0, 0.0)
AMBIENT = 1.0                      # RenderSettings: flat ambient, white
LIGHTS = [                         # the two directional lights: (unit vector towards the light, intensity)
    (np.array([-0.4472, 0.1256, -0.8856]), 0.6698),
    (np.array([0.3214, 0.7660, -0.5567]), 0.6792),
]
DETECTOR_QUEUE_MIN, DETECTOR_QUEUE_MAX = 1, 2999   # RenderOrder.cs
LINE_QUEUE, EVENT_QUEUE = 3000, 3500
LINE_WIDTH = 0.01                  # ComponentMaker.lineThickness (m)
TRACK_WIDTH = 0.04                 # EventGeometry.DefaultTrackWidth (m)
TAG_LINE_HEIGHT = 0.144            # name-tag TextMesh line height (fontSize 48 x characterSize 0.1 x scale 0.3, m)
C_LIGHT = 0.299792                 # m/ns, as in EventGeometry
FORMAT = "4.0.0"                   # the only file format VIRTUE (and this preview) reads
# SI prefixes as powers of ten (EventHeaderMath.SiPrefixes): any of them on m or s, case-sensitive
SI_PREFIX = {"q": -30, "r": -27, "y": -24, "z": -21, "a": -18, "f": -15, "p": -12, "n": -9, "u": -6, "µ": -6,
             "μ": -6, "m": -3, "c": -2, "d": -1, "": 0, "da": 1, "h": 2, "k": 3, "M": 6, "G": 9, "T": 12,
             "P": 15, "E": 18, "Z": 21, "Y": 24, "R": 27, "Q": 30}
# named length units, any case (with the common metric ones again for older files' spellings)
LENGTH_M = {"fm": 1e-15, "fermi": 1e-15, "a": 1e-10, "angstrom": 1e-10, "å": 1e-10,
            "nm": 1e-9, "um": 1e-6, "µm": 1e-6, "μm": 1e-6, "mm": 1e-3, "cm": 1e-2, "m": 1.0, "km": 1e3,
            # large systems (a solar system in au, ...); with a small header scale
            "au": 1.495978707e11, "ly": 9.4607304725808e15, "pc": 3.0856775814913673e16,
            "kpc": 3.0856775814913673e19, "mpc": 3.0856775814913673e22}

# Tour text box (Canvas/TourTextContainer), in reference-canvas units (800 x 600, CanvasScaler "shrink"),
# origin at the bottom left of the screen: panel rectangle, title and body text rectangles.
PANEL_RECT = (0.0, 0.0, 375.0, 156.25)
PANEL_RGBA = (0.075, 0.075, 0.075, 0.737)
TITLE_RECT, TITLE_SIZE = (22.5, 123.5, 372.5, 146.0), 16
BODY_RECT, BODY_SIZE = (24.0, 0.2, 354.0, 122.7), 14
LINE_SPACING = 1.15                # Arial line height / font size

MIN_LINE_PX = 1.0                  # thinnest line drawn (output pixels), so far lines/tracks stay visible
MIN_HIT_PX = 0.6                   # smallest hit radius drawn (output pixels)
VECTOR_FORMATS = {"pdf", "svg", "eps", "ps"}


# ----------------------------------------------------------------------------------------------------------
# Unity maths
# ----------------------------------------------------------------------------------------------------------
def Rx(a):
    a = math.radians(a)
    c, s = math.cos(a), math.sin(a)
    return np.array([[1, 0, 0], [0, c, -s], [0, s, c]])


def Ry(a):
    a = math.radians(a)
    c, s = math.cos(a), math.sin(a)
    return np.array([[c, 0, s], [0, 1, 0], [-s, 0, c]])


def Rz(a):
    a = math.radians(a)
    c, s = math.cos(a), math.sin(a)
    return np.array([[c, -s, 0], [s, c, 0], [0, 0, 1]])


def file_rotation(e):
    """rotation of a part with file euler angles e: VIRTUE sets transform.eulerAngles = (e0, -e1, e2),
    which Unity applies as Z, then X, then Y."""
    e = list(e) if e is not None else [0.0, 0.0, 0.0]
    return Ry(-e[1]) @ Rx(e[0]) @ Rz(e[2])


def parse_color(c, default):
    """a 4.0.0 colour: "#rrggbb", "#rrggbbaa" or [r, g, b, a] (0..1)."""
    if c is None:
        return list(default)
    if isinstance(c, str):
        h = c.strip().lstrip("#")
        if len(h) not in (6, 8):
            raise ValueError(f"colour {c!r}: use #rrggbb, #rrggbbaa or [r, g, b, a]")
        v = [int(h[i:i + 2], 16) / 255.0 for i in range(0, len(h), 2)]
        return v + ([1.0] if len(h) == 6 else [])
    return list(c)


def si_prefixed(unit, symbol, shift=0):
    """an SI-prefixed symbol ("km", "ys") as 10**shift times a multiple of the symbol, else None"""
    if not unit.endswith(symbol) or unit[:len(unit) - len(symbol)] not in SI_PREFIX:
        return None
    p = SI_PREFIX[unit[:len(unit) - len(symbol)]] + shift
    return 10.0 ** p if p >= 0 else 1.0 / 10.0 ** -p


def length_m(unit, default):
    u = str(unit if unit is not None else default).strip()
    m = si_prefixed(u, "m")
    if m is not None:
        return m
    if u.lower() not in LENGTH_M:
        raise ValueError(f"unknown length unit {unit!r}")
    return LENGTH_M[u.lower()]


def to_deg(v, unit):
    """an angle (or list of angles) in the file's angle unit -> degrees"""
    f = (lambda x: x) if unit == "deg" else math.degrees
    return [f(x) for x in v] if isinstance(v, (list, tuple)) else f(v)


def to_rad(v, unit):
    f = (lambda x: x) if unit == "rad" else math.radians
    return [f(x) for x in v] if isinstance(v, (list, tuple)) else f(v)


def with_defaults(obj, *layers):
    """4.0.0 defaults: the object's own fields win, then the layers in reverse order (last layer = most specific)."""
    r = {}
    for layer in layers:
        r.update(layer or {})
    r.update(obj)
    return r


# ----------------------------------------------------------------------------------------------------------
# Collections (header.collections; "collection": name on a component or event object), as FileFormat.Expand
# ----------------------------------------------------------------------------------------------------------
PLACEMENT = ("position", "rotation", "path", "start", "end", "params", "collection")


def euler_of(R):
    """file euler angles (degrees) of a rotation matrix made by file_rotation"""
    a = math.degrees(math.asin(max(-1.0, min(1.0, -R[1][2]))))
    b = math.degrees(math.atan2(R[0][2], R[2][2]))
    c = math.degrees(math.atan2(R[1][0], R[1][1]))
    return [a, -b, c]


def _add(a, b):
    """two numbers or formulas of t, added"""
    num = lambda v: isinstance(v, (int, float)) and not isinstance(v, bool)
    if num(a) and num(b):
        return a + b
    if num(b) and b == 0:
        return a
    if num(a) and a == 0:
        return b
    sa = repr(float(a)) if num(a) else f"({a})"
    if num(b):
        return f"{sa}{'-' if b < 0 else '+'}{abs(b)!r}"
    return f"{sa}+({b})"


def _axis(place, i, ax):
    return place.get(ax, 0.0) if isinstance(place, dict) else place[i]


def _sum(at, off):
    if isinstance(at, dict) or isinstance(off, dict):
        return {ax: _add(_axis(at, i, ax), _axis(off, i, ax)) for i, ax in enumerate("xyz")}
    return [_add(at[i], off[i]) for i in range(3)]


def _numbers(v):
    return isinstance(v, (list, tuple)) and len(v) == 3 and all(isinstance(x, (int, float)) for x in v)


def _place(m, user, ang, where):
    for k, v in user.items():
        if k not in PLACEMENT:
            m[k] = v
    if isinstance(user.get("params"), dict):
        m["params"] = {**(m.get("params") or {}), **user["params"]}
    turn = None
    if "rotation" in user:
        ur = user["rotation"]
        if not _numbers(ur):
            raise SystemExit(f"{where}: a collection's object can't have a rotation that changes")
        if any(x != 0 for x in ur):
            turn = file_rotation(to_deg(ur, ang))
        if "rotation" in m:
            if not _numbers(m["rotation"]):
                raise SystemExit(f"{where}: a member turned by its collection's object can't have a rotation that changes")
            if turn is not None:
                e = euler_of(turn @ file_rotation(to_deg(m["rotation"], ang)))
                m["rotation"] = e if ang == "deg" else [math.radians(x) for x in e]
        else:
            m["rotation"] = ur

    def turned(p):
        if turn is None:
            return p
        if not _numbers(p):
            raise SystemExit(f"{where}: a position that changes can't be turned (its collection's object has a rotation)")
        r = turn @ np.array([-p[0], p[1], p[2]], float)
        return [-r[0], r[1], r[2]]

    upos, upath = user.get("position"), user.get("path")
    placed = "position" in m or "path" in m
    off = None
    if "path" in m:
        if turn is not None:
            raise SystemExit(f"{where}: a member with a path can't be turned")
        off = m.pop("path")
    elif "position" in m:
        off = turned(m["position"])
    m.pop("position", None)
    at = upath if upath is not None else upos
    line = "start" in m or "end" in m
    if line:
        if placed:
            raise SystemExit(f"{where}: a line member has ends, not a position or path")
    elif not placed:
        if upath is not None:
            m["path"] = upath
        elif upos is not None:
            m["position"] = upos
    elif at is None:
        m["path" if isinstance(off, dict) else "position"] = off
    else:
        r = _sum(at, off)
        m["path" if isinstance(r, dict) else "position"] = r
    for end in ("start", "end"):
        if end in m:
            e0 = m[end] if isinstance(m[end], dict) else turned(m[end])
            m[end] = e0 if at is None else _sum(at, e0)
    if not line:
        for end in ("start", "end"):
            if end in user:
                m[end] = user[end]
    return m


def expand(o, collections, ang, where, depth=0):
    """the objects o stands for: itself, or, if it names a collection, each member placed relative to it"""
    if "shape" in o:
        raise SystemExit(f"{where}: \"shape\" is now \"collection\" (format {FORMAT})")
    if "collection" not in o:
        return [o]
    name = str(o["collection"]).strip()
    if depth >= 8:
        raise SystemExit(f"{where}: collections nested more than 8 deep")
    if name not in (collections or {}):
        raise KeyError(name)
    d = collections[name]
    out = []
    for k, mem in enumerate(d if isinstance(d, list) else [d]):
        mem = json.loads(json.dumps(mem))
        at = f"{where} (collection {name!r}, member {k})"
        for inner in (expand(mem, collections, ang, at, depth + 1) if "collection" in mem else [mem]):
            out.append(_place(inner, o, ang, at))
    return out


def to_unity(p, s):
    """file position -> Unity world position (x mirrored, scaled)."""
    return np.array([-p[0] * s, p[1] * s, p[2] * s], float)


def look_rotation(forward, up=(0.0, 1.0, 0.0)):
    """Unity Quaternion.LookRotation as a matrix with columns (right, up, forward)."""
    f = np.asarray(forward, float)
    f = f / np.linalg.norm(f)
    r = np.cross(up, f)
    if np.linalg.norm(r) < 1e-9:
        r = np.cross([1.0, 0.0, 0.0], f) if abs(f[0]) < 0.9 else np.cross([0.0, 0.0, 1.0], f)
    r = r / np.linalg.norm(r)
    return np.column_stack([r, np.cross(f, r), f])


def tour_look(cam_pos, focus, reference):
    """TourMotion.LookRotation: world up unless looking (nearly) straight up or down, then the previous
    camera's up (or forward)."""
    d = np.asarray(focus, float) - np.asarray(cam_pos, float)
    if d @ d < 1e-8:
        return reference
    d = d / np.linalg.norm(d)
    up = np.array([0.0, 1.0, 0.0])
    if abs(d @ up) > 0.995:
        up = reference[:, 1]
        if abs(d @ up) > 0.995:
            up = reference[:, 2]
    return look_rotation(d, up)


# ----------------------------------------------------------------------------------------------------------
# Meshes
# ----------------------------------------------------------------------------------------------------------
class Mesh:
    """one renderer: world vertices, triangles (drawn in this order, back faces culled), colour, queue."""
    __slots__ = ("V", "T", "rgba", "lit", "queue", "center", "lines", "tag", "name", "file_pos", "group")

    def __init__(self, V, T, rgba, lit, queue, name=""):
        self.V = np.asarray(V, float).reshape(-1, 3)
        self.T = np.asarray(T, int).reshape(-1, 3)
        self.rgba = np.asarray(list(rgba) + [1.0] * (4 - len(rgba)), float)[:4]
        self.lit = lit
        self.queue = queue
        self.center = (self.V.min(0) + self.V.max(0)) / 2 if len(self.V) else np.zeros(3)
        self.lines = []      # world polylines shown when the part's lines are active
        self.tag = None      # (text pivot, text below pivot?, nearest vertex) for the name tag
        self.name = name
        self.file_pos = -1   # position in the model file's "components" list (detector parts)
        self.group = ""      # the part's group label, if any


def both_windings(quads):
    """triangles of quads (a, b, c, d) in both windings, as MakeHexahedron builds them."""
    out = []
    for a, b, c, d in quads:
        q = [a, b, c, a, c, d]
        out += q + q[::-1]
    return np.array(out).reshape(-1, 3)


BLOCK_TRIS = np.array([
    0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 2, 3, 7, 2, 7, 6, 0, 4, 7, 0, 7, 3, 1, 2, 6, 1, 6, 5,
    2, 3, 0, 1, 2, 0, 7, 6, 4, 6, 5, 4, 4, 5, 0, 5, 1, 0, 6, 7, 2, 7, 3, 2, 3, 7, 0, 7, 4, 0, 5, 6, 1, 6, 2, 1,
]).reshape(-1, 3)
BOX_EDGES = [(0, 1), (1, 2), (2, 3), (3, 0), (4, 5), (5, 6), (6, 7), (7, 4), (0, 4), (1, 5), (2, 6), (3, 7)]
HEXA_TRIS = both_windings([(0, 1, 2, 3), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)])


def box_vertices(size):
    sx, sy, sz = [v / 2 for v in size]
    return np.array([(-sx, -sy, -sz), (sx, -sy, -sz), (sx, sy, -sz), (-sx, sy, -sz),
                     (-sx, -sy, sz), (sx, -sy, sz), (sx, sy, sz), (-sx, sy, sz)])


def outward(V, T):
    """triangles reordered so each is clockwise seen from outside a convex mesh centred on the origin
    (Unity's front faces), as the built-in primitives are."""
    T = T.copy()
    a, b, c = V[T[:, 0]], V[T[:, 1]], V[T[:, 2]]
    flip = np.einsum("ij,ij->i", np.cross(b - a, c - a), a + b + c) < 0
    T[flip] = T[flip][:, [0, 2, 1]]
    return T


def unit_sphere(n_lon=24, n_lat=16):
    """Unity's built-in sphere (diameter 1): 24 x 16 bands."""
    V = [(0.0, 0.5, 0.0)]
    for i in range(1, n_lat):
        th = math.pi * i / n_lat
        for j in range(n_lon):
            ph = 2 * math.pi * j / n_lon
            V.append((0.5 * math.sin(th) * math.cos(ph), 0.5 * math.cos(th), 0.5 * math.sin(th) * math.sin(ph)))
    V.append((0.0, -0.5, 0.0))
    V = np.array(V)
    T, last = [], len(V) - 1
    ring = lambda i, j: 1 + (i - 1) * n_lon + (j % n_lon)  # noqa: E731
    for j in range(n_lon):
        T.append((0, ring(1, j), ring(1, j + 1)))
        T.append((last, ring(n_lat - 1, j + 1), ring(n_lat - 1, j)))
    for i in range(1, n_lat - 1):
        for j in range(n_lon):
            a, b, c, d = ring(i, j), ring(i, j + 1), ring(i + 1, j + 1), ring(i + 1, j)
            T += [(a, b, c), (a, c, d)]
    return V, outward(V, np.array(T))


SPHERE_V, SPHERE_T = unit_sphere()
CUBE_V = box_vertices([1, 1, 1])
CUBE_T = outward(CUBE_V, np.array([(0, 1, 2), (0, 2, 3), (4, 6, 5), (4, 7, 6), (0, 4, 5), (0, 5, 1),
                                   (3, 2, 6), (3, 6, 7), (0, 3, 7), (0, 7, 4), (1, 5, 6), (1, 6, 2)]))


def circle(axis, n=64):
    """CreateCircle: a radius-0.5 circle perpendicular to axis."""
    R = look_rotation(axis)
    a = np.linspace(0, 2 * math.pi, n + 1)
    return (R @ np.column_stack([0.5 * np.cos(a), 0.5 * np.sin(a), 0 * a]).T).T


def toroid_local(c, s):
    """MakeToroid: vertices, triangles (in VIRTUE's order) and outline lines, in local coordinates."""
    n = int(c.get("sides", 0))
    radii = c.get("radii") or {}
    rl = list(radii.get("left", [-1.0, -1.0]))
    rr = list(radii.get("right", [-1.0, -1.0]))
    if rl[0] == -1:
        rl = rr
    elif rr[0] == -1:
        rr = rl
    L = list(c.get("length", [-1.0, -1.0]))
    if L[0] == -1:
        L[0] = L[1]
    elif L[1] == -1:
        L[1] = L[0]
    l_in, l_out, off = s * L[0], s * L[1], s * c.get("inner_offset", 0.0)
    r_in, r_out, r_in2, r_out2 = s * rl[0], s * rl[1], s * rr[0], s * rr[1]
    if n <= 0:
        return np.zeros((0, 3)), np.zeros((0, 3), int), []
    rot = (360 // (n * 2)) + 90 if n % 2 == 0 else 90          # C# integer division
    V, lines = [], []
    for i in range(n):
        t = math.radians(360.0 / n * i + rot)
        t2 = math.radians(360.0 / n * (i + 1) + rot)
        ct, st = math.cos(t), math.sin(t)
        V += [(r_out * ct, r_out * st, -l_out / 2), (r_in * ct, r_in * st, -l_in / 2 + off),
              (r_out2 * ct, r_out2 * st, l_out / 2), (r_in2 * ct, r_in2 * st, l_in / 2 + off)]
        c2, s2 = math.cos(t2), math.sin(t2)
        for j in (-0.5, 0.5):
            ro, ri = (r_out, r_in) if j < 0 else (r_out2, r_in2)
            lines.append([(ro * ct, ro * st, j * l_out), (ro * c2, ro * s2, j * l_out)])
            if (r_in != 0 and j < 0) ^ (r_in2 != 0 and j > 0):
                lines.append([(ri * ct, ri * st, j * l_in + off), (ri * c2, ri * s2, j * l_in + off)])
                if n <= 1:
                    lines.append([(ro * ct, ro * st, j * l_out), (ri * ct, ri * st, j * l_in + off)])
    T, m = [], n * 4
    for i in range(n):                                          # front and back faces
        nx = ((i + 1) * 4) % m
        for j in (0, 2):
            T += [i * 4 + j, nx + j, i * 4 + 1 + j, i * 4 + 1 + j, nx + j, nx + 1 + j,
                  nx + 1 + j, nx + j, i * 4 + 1 + j, i * 4 + 1 + j, nx + j, i * 4 + j]
    for i in range(n):                                          # outer and inner faces
        nx = ((i + 1) * 4) % m
        for j in (0, 1):
            T += [i * 4 + j, nx + j, i * 4 + 2 + j, i * 4 + 2 + j, nx + j, (i * 4 + 6) % m + j,
                  (i * 4 + 6) % m + j, nx + j, i * 4 + 2 + j, i * 4 + 2 + j, nx + j, i * 4 + j]
    return np.array(V), np.array(T).reshape(-1, 3), [np.array(l) for l in lines]


def name_tag(local_V, R, pos, queue, euler, name):
    """CreateNameTag: (text pivot, text above the pivot?, nearest vertex) in world coordinates."""
    mx, mn = local_V.max(0), local_V.min(0)
    if queue % 2 == 0:
        corner = np.array([mx[0], mn[1], mx[2]]) - [0.2, 0.2, 0.0]
    else:
        corner = np.array([mx[0], mx[1], mx[2]]) + [0.2, 0.2, 0.0]
    top_left = R @ corner + pos
    width, h = text_width(name, TAG_LINE_HEIGHT / LINE_SPACING), TAG_LINE_HEIGHT
    flip = any(90 < (a % 360) < 270 for a in (euler or [0, 0, 0]))
    from_bottom = not ((flip and queue % 2 == 1) or (not flip and queue % 2 == 0))
    centre = top_left + [width / 2, -h / 2, 0.0]
    pivot = centre + [0.0, -h / 2 if from_bottom else h / 2, 0.0]
    W = (R @ local_V.T).T + pos
    near = W[np.argmin(np.linalg.norm(W - pivot, axis=1))]
    return pivot, from_bottom, near


def resolve_parts(refs, parts, legacy_numbers, scene):
    """indices into parts for a scene's "components" / "lines_active": numbers are positions in the model
    file's "components" list, strings are group labels (every part carrying that group, any case)."""
    if refs is None:
        return set()
    if not isinstance(refs, list):
        refs = [refs]
    by_pos = {p.file_pos: i for i, p in enumerate(parts)}
    out = set()
    for r in refs:
        if isinstance(r, bool):
            continue
        if isinstance(r, (int, float)):
            n = int(round(r))
            if legacy_numbers:
                if 0 <= n < len(parts):
                    out.add(n)
            elif n in by_pos:
                out.add(by_pos[n])
        elif isinstance(r, str) and r.strip():
            label = r.strip().lower()
            hits = {i for i, p in enumerate(parts) if p.group.lower() == label}
            if not hits:
                print(f"  warning: scene {scene} names group {r.strip()!r}, which no part has")
            out |= hits
    return out


LINE_SIDES = 12                 # ModelGeometry.MakeLine


def line_rod(c, s, name):
    """MakeLine: a rod from start to end: local vertices (along z, centred), triangles, rotation, centre; or None."""
    ends = [c.get("start"), c.get("end")]
    if not all(isinstance(p, list) and len(p) == 3 for p in ends) or ends[0] == ends[1]:
        print(f"  warning: skipped line {name!r}: needs two different ends, start and end, each [x, y, z]")
        return None
    a, b = (to_unity(p, s) for p in ends)
    half, n = float(np.linalg.norm(b - a)) / 2, LINE_SIDES
    r = (c["thickness"] * s if c.get("thickness", -1.0) >= 0 else TRACK_WIDTH) / 2
    ang = 2 * math.pi * np.arange(n) / n
    ring = np.column_stack([r * np.cos(ang), r * np.sin(ang)])
    V = np.vstack([np.column_stack([ring, np.full(n, -half)]), np.column_stack([ring, np.full(n, half)])])
    T = []
    for i in range(n):
        j = (i + 1) % n
        T += [(i, j, n + j), (i, n + j, n + i)]
    for i in range(1, n - 1):
        T += [(0, i + 1, i), (n, n + i, n + i + 1)]
    return V, T, look_rotation((b - a) / (2 * half)), (a + b) / 2, half


def build_model(model):
    """the model's parts in VIRTUE's render order; each keeps its position in the file's "components" list
    (file_pos, what a tour's numbers mean) and its group label."""
    h = model.get("header", {})
    u = h.get("units") or {}
    s = length_m(u.get("length"), "m") * h.get("scale", 1.0)
    ang = u.get("angle", "deg")
    D = h.get("defaults") or {}
    groups = D.get("groups") or {}
    if "shapes" in h:
        raise SystemExit(f"header: \"shapes\" is now \"collections\" (format {FORMAT})")
    collections = h.get("collections") or {}
    # a component naming a collection stands for its members, each keeping its place in the list; a field
    # comes from the component itself, then its collection, then its group's defaults, then its type's
    # (draw_order: its place in the list)
    comps = []
    for i, c in enumerate(model.get("components", [])):
        if "index" in c:
            raise SystemExit(f"component {c.get('name', i)!r}: \"index\" is now \"draw_order\" (format {FORMAT})")
        try:
            members = expand(c, collections, ang, f"component {i}")
        except KeyError as e:
            print(f"  warning: skipped component {c.get('name', i)!r}: unknown collection {e.args[0]!r}")
            continue
        for m in members:
            comps.append((i, with_defaults(m, D.get(m.get("type")), groups.get(m.get("group")))))
    comps.sort(key=lambda pc: pc[1].get("draw_order", pc[0]) if pc[1].get("draw_order", pc[0]) != -1
               else sys.maxsize)
    count, built, parts = len(comps), 0, []
    for file_pos, c in comps:
        typ = str(c.get("type", "")).lower()
        idx = c.get("draw_order", file_pos)
        queue = count - (built if idx == -1 else idx)
        rq = min(max(queue, DETECTOR_QUEUE_MIN), DETECTOR_QUEUE_MAX)
        euler = to_deg(c.get("rotation", [0.0, 0.0, 0.0]), ang)
        R, pos = file_rotation(euler), to_unity(c.get("position", [0, 0, 0]), s)
        rgba = parse_color(c.get("color"), [0.5, 0.5, 0.5, 0.5])
        name = c.get("name", "") or ""
        lit = False
        if "s" in typ and "t" not in typ and "b" not in typ and "hex" not in typ and c.get("glow"):
            # a glowing spheroid (MakeGlow): a soft sprite facing the camera;
            # drawn here, as event glows are, as a ball about its bright
            # middle's size
            size = c.get("size", 0)
            size = max(size) if isinstance(size, list) else size
            if not (isinstance(size, (int, float)) and size > 0):
                print(f"  warning: skipped glow {name!r}: its size must be more than 0")
                continue
            d = 0.55 * size * s
            LV, T, lines, tag_V = SPHERE_V * d, SPHERE_T, [], box_vertices([d, d, d])
        elif typ.strip() == "line":
            rod = line_rod(c, s, name)
            if rod is None:
                continue
            LV, T, R, pos, half = rod
            euler, lines, tag_V = [0.0, 0.0, 0.0], [np.array([[0, 0, -half], [0, 0, half]], float)], LV
        elif "hex" in typ:
            vs = c.get("vertices")
            if not (isinstance(vs, list) and len(vs) == 8 and all(isinstance(v, list) and len(v) == 3 for v in vs)):
                print(f"  warning: skipped hexahedron {name!r}: needs 8 [x, y, z] vertices")
                continue
            LV = np.array([(-v[0] * s, v[1] * s, v[2] * s) for v in vs], float)
            T, lines = HEXA_TRIS, [LV[[a, b]] for a, b in BOX_EDGES]
            tag_V = LV
        elif "t" in typ:
            LV, T, lines = toroid_local(c, s)
            tag_V = LV
        elif "b" in typ:
            LV = box_vertices([v * s for v in c.get("size", [1, 1, 1])])
            T, lines, tag_V = BLOCK_TRIS, [LV[[a, b]] for a, b in BOX_EDGES], LV
        elif "s" in typ:
            size = np.array(c.get("size", [1, 1, 1]), float) * s
            LV, T, lit = SPHERE_V * size, SPHERE_T, True
            lines = [circle(ax) * size for ax in ((1, 0, 0), (0, 1, 0), (0, 0, 1))]
            tag_V = box_vertices(size)                          # the hidden supporting block
        else:
            continue
        part = Mesh((R @ LV.T).T + pos if len(LV) else LV, T, rgba, lit, rq, name)
        part.lines = [(R @ l.T).T + pos for l in lines]
        part.file_pos, part.group = file_pos, str(c.get("group", "") or "").strip()
        if name and len(tag_V):
            part.tag = name_tag(tag_V, R, pos, queue, euler, name)
        parts.append(part)
        built += 1
    return parts


# ----------------------------------------------------------------------------------------------------------
# Events
# ----------------------------------------------------------------------------------------------------------
class EventScene:
    def __init__(self):
        self.meshes = []     # lit / unlit meshes (event blocks, hexahedra, clusters, jets, beam particles)
        self.hits = []       # (centre, radius, rgba)
        self.segments = []   # (start, end, width, rgba)


MAX_TRACK_SEGMENTS = 20000      # EventGeometry.MaxTrackSegments
# named time units; the second with any SI prefix (si_prefixed) besides
TIME_UNIT_NS = {"fm/c": 1e-15 / 299792458.0 * 1e9, "": 1.0, "min": 60e9, "h": 3600e9, "d": 86400e9, "day": 86400e9, "y": 365.25 * 86400e9,
                "yr": 365.25 * 86400e9, "kyr": 365.25 * 86400e12, "Myr": 365.25 * 86400e15,
                "Gyr": 365.25 * 86400e18}


def ns_per_time_unit(header):
    """the header's units.time in ns: every time in an event file (and --time) is in that unit."""
    u = str((header.get("units") or {}).get("time", "ns")).strip()
    ns = si_prefixed(u, "s", 9)
    return ns if ns is not None else TIME_UNIT_NS.get(u, 1.0)


def segment_time(obj, c_len):
    """a track's drawn-piece length ("segment", in the file's length unit) as a time; default 0.05 time units."""
    seg = obj.get("segment")
    return seg / c_len if seg and seg > 0 and c_len > 0 else 0.05


def track_steps(end, seg):
    """start and end times of a helix/straight track's segments, as EventGeometry.CreateTrackObjects counts them."""
    step = seg if seg > 0 else (end / 200 if end > 0 else 1.0)
    if end / step > MAX_TRACK_SEGMENTS:
        step = end / MAX_TRACK_SEGMENTS
    n = min(MAX_TRACK_SEGMENTS, int(end / step) + 1) if end >= 0 else 0
    i = np.arange(n + 1, dtype=float)
    i = i[i * step <= end][:MAX_TRACK_SEGMENTS + 1]
    ts = (i * step).astype(np.float32)
    te = (ts + np.float32(step)).astype(np.float32)
    return ts.astype(float), te.astype(float)


# ----------------------------------------------------------------------------------------------------------
# Paths: particles and path tracks (VirtueCore.Events.EventPath / PathExpression)
# ----------------------------------------------------------------------------------------------------------
import ast  # noqa: E402

import struct  # noqa: E402


def _js_round(x):
    f = math.floor(x)
    return f + 1 if x - f >= 0.5 else f


# As PathExpression: JavaScript's Math functions (but random and the integer
# ones), with JavaScript's meanings, plus smoothstep; and the older or other
# languages' spellings it also reads.
_PATH_FUNCS = {
    "sin": math.sin, "cos": math.cos, "tan": math.tan, "asin": math.asin, "acos": math.acos, "atan": math.atan,
    "sinh": math.sinh, "cosh": math.cosh, "tanh": math.tanh, "asinh": math.asinh, "acosh": math.acosh,
    "atanh": math.atanh, "exp": math.exp, "expm1": math.expm1, "log": math.log, "ln": math.log,
    "log10": math.log10, "log2": math.log2, "log1p": math.log1p, "sqrt": math.sqrt,
    "cbrt": lambda x: math.copysign(abs(x) ** (1.0 / 3.0), x) if x == x and abs(x) != math.inf else x,
    "abs": abs, "absolute": abs, "floor": math.floor, "ceil": math.ceil, "round": _js_round, "trunc": math.trunc,
    "fround": lambda x: struct.unpack("f", struct.pack("f", x))[0],
    "sign": lambda x: 1.0 if x > 0 else -1.0 if x < 0 else x,
    "atan2": math.atan2, "pow": math.pow, "power": math.pow,
    "min": lambda *a: a[0] if len(a) == 1 else min(a), "max": lambda *a: a[0] if len(a) == 1 else max(a),
    "hypot": lambda *a: math.sqrt(sum(v * v for v in a)),
    "arcsin": math.asin, "arccos": math.acos, "arctan": math.atan, "arctan2": math.atan2,
    "arcsinh": math.asinh, "arccosh": math.acosh, "arctanh": math.atanh,
    "smoothstep": lambda a, b, x: (lambda s: s * s * (3 - 2 * s))(min(1.0, max(0.0, (x - a) / (b - a)))),
}
_PATH_CONSTS = {
    "E": math.e, "LN10": math.log(10), "LN2": math.log(2), "LOG10E": 1 / math.log(10), "LOG2E": 1 / math.log(2),
    "PI": math.pi, "SQRT1_2": math.sqrt(0.5), "SQRT2": math.sqrt(2), "pi": math.pi, "e": math.e,
}
_PATH_NODES = (ast.Expression, ast.BinOp, ast.UnaryOp, ast.Call, ast.Name, ast.Constant, ast.Load,
               ast.Add, ast.Sub, ast.Mult, ast.Div, ast.Pow, ast.USub, ast.UAdd)
_PATH_LANGUAGE = " (formulas can use JavaScript's Math functions and constants)"


def compile_formula(text, names, label):
    """a path formula (x, y or z) -> f(t). ** (or ^) is power; names: params plus C (or c); Math. is optional."""
    if isinstance(text, (int, float)):
        value = float(text)
        return lambda t: value
    if not isinstance(text, str) or not text.strip():
        raise ValueError(f"{label}: needs a formula")
    try:
        tree = ast.parse(re.sub(r"\bMath\.(?=[A-Za-z_])", "", text).replace("^", "**"), mode="eval")
    except SyntaxError as e:
        raise ValueError(f"{label}: can't read formula {text!r} ({e.msg})")
    for node in ast.walk(tree):
        if not isinstance(node, _PATH_NODES):
            raise ValueError(f"{label}: {type(node).__name__} isn't allowed in {text!r}")
        if isinstance(node, ast.Call) and not (isinstance(node.func, ast.Name) and node.func.id in _PATH_FUNCS):
            raise ValueError(f"{label}: unknown function in {text!r}{_PATH_LANGUAGE}")
        if isinstance(node, ast.Name) and node.id not in _PATH_FUNCS and node.id != "t" and node.id not in names \
                and node.id not in _PATH_CONSTS:
            raise ValueError(f"{label}: unknown name {node.id!r} in {text!r}{_PATH_LANGUAGE}")
        if isinstance(node, ast.Constant) and not isinstance(node.value, (int, float)):
            raise ValueError(f"{label}: only numbers are allowed in {text!r}")
    code = compile(tree, "<path>", "eval")
    scope = {**_PATH_FUNCS, **_PATH_CONSTS, **names}

    def f(t):
        try:
            return float(eval(code, {"__builtins__": {}}, dict(scope, t=t)))
        except (ValueError, ZeroDivisionError, OverflowError):
            return float("nan")
    return f


class EventPath:
    """an object's time, params and path; position(t) in file coordinates (or None)."""

    def __init__(self, obj, c, label):
        tr = obj.get("time")
        if isinstance(tr, list) and len(tr) == 2:
            self.start, self.end = float(tr[0]), float(tr[1])
        elif isinstance(tr, (int, float)) and not isinstance(tr, bool):
            self.start, self.end = float(tr), math.inf          # one time: appears then and stays
        else:
            raise ValueError(f"{label}: needs \"time\": a number or [start, end]")
        names = {"pi": math.pi, "e": math.e, "c": c, "C": c}
        names.update({k: float(v) for k, v in (obj.get("params") or {}).items()})
        p = obj["path"]
        if not isinstance(p, dict):
            raise ValueError(f"{label}: \"path\" is one {{x, y, z}} object in format {FORMAT} (one object per piece)")
        if "from" in p:
            raise ValueError(f"{label}: \"from\" is gone in format {FORMAT}: give each piece its own object and time")
        self.fx, self.fy, self.fz = (compile_formula(p.get(a), names, f"{label}, {a}") for a in "xyz")

    def covers(self, t):
        return self.start <= t <= self.end

    def position(self, t):
        p = np.array([self.fx(t), self.fy(t), self.fz(t)])
        return p if np.all(np.isfinite(p)) else None


class Helix:
    """helix (or straight line) motion of a track or particle from qOverP, angles, position (the vertex at the
    start time) and B_field / B_field_direction: pos(tau) in Unity metres (unscaled), tau = time since the start."""

    def __init__(self, o, units, ang, escale, c_light):
        qop = o.get("qOverP", 0.0)
        q = -1 if qop < 0 else (1 if qop > 0 else 0)
        p = escale / (2.998e8 * abs(qop)) if qop != 0 else 1.0
        th, ph = to_rad(o.get("angles", [0.0, 0.0]), ang)
        mom = np.array([-p * math.sin(th) * math.cos(ph), p * math.sin(th) * math.sin(ph), p * math.cos(th)])
        P = np.linalg.norm(mom)
        self.v0 = to_unity(o.get("position", [0, 0, 0]), units)
        B = o.get("B_field", 0.0)
        bdir = np.array(o.get("B_field_direction", [0.0, 0.0, 1.0]), float)
        bdir = bdir / np.linalg.norm(bdir) if np.linalg.norm(bdir) > 0 else np.array([0.0, 0.0, 1.0])
        self.straight = q == 0 or B == 0 or P == 0
        if self.straight:
            self.v = mom / P * c_light if P > 0 else np.zeros(3)
        else:
            e1 = np.cross([0.0, 1.0, 0.0], bdir)
            if e1 @ e1 < 1e-6:
                e1 = np.cross([1.0, 0.0, 0.0], bdir)
            e1 /= np.linalg.norm(e1)
            self.e1, self.e2, self.bdir = e1, np.cross(bdir, e1), bdir
            self.w = (q * B / P) * c_light
            self.vpar, self.a0, self.b0 = (c_light * (mom @ x) / P for x in (bdir, e1, self.e2))

    def pos(self, tau):
        tau = np.atleast_1d(np.asarray(tau, float))
        if self.straight:
            return self.v0 + np.outer(tau, self.v)
        w = self.w
        sw, cw = np.sin(w * tau), np.cos(w * tau)
        return self.v0 + np.outer((self.a0 * sw + self.b0 * (1 - cw)) / w, self.e1) \
            + np.outer((self.a0 * (cw - 1) + self.b0 * sw) / w, self.e2) + np.outer(self.vpar * tau, self.bdir)


def outside(boundary, units, U):
    """Unity-metre points U (unscaled) outside a boundary [radius, z_min, z_max] in the file's length unit."""
    if not boundary:
        return np.zeros(len(U), bool)
    r, z0, z1 = (b * units for b in boundary)
    return (U[:, 2] < z0) | (U[:, 2] > z1) | (np.hypot(U[:, 0], U[:, 1]) > r)


OBJECT_TYPES = ("hits", "clusters", "tracks", "particles", "jets", "blocks", "hexahedrons", "lines")


def build_event(header, ev, time=None):
    """the event's objects (the header's object lists are drawn with every event), as they stand at `time` (in
    the file's time unit; None: fully played -- objects with one time are shown, ones with a [start, end] range
    are over, tracks are whole and particles aren't drawn)."""
    u = header.get("units") or {}
    units = length_m(u.get("length"), "mm")
    ang = u.get("angle", "deg")
    scale = header.get("scale", 1.0)
    tot = units * scale
    escale = {"ev": 1e0, "kev": 1e3, "mev": 1e6, "gev": 1e9, "tev": 1e12, "pev": 1e15, "eev": 1e18}.get(
        str(u.get("energy", "GeV")).lower(), 1e9)
    D = header.get("defaults") or {}
    if "shapes" in header:
        raise SystemExit(f"header: \"shapes\" is now \"collections\" (format {FORMAT})")
    collections = header.get("collections") or {}

    def objs(kind):
        out = []
        for j, o in enumerate((header.get(kind) or []) + (ev.get(kind) or [])):
            try:
                out += [with_defaults(m, D.get(kind)) for m in expand(o, collections, ang, f"{kind} {j}")]
            except KeyError as e:
                raise SystemExit(f"{kind} {j}: no collection named {e.args[0]!r} in header.collections")
        return out

    def shown(o):
        t = o.get("time", 0.0)
        if isinstance(t, list):                                   # [start, end]: only during that range
            return time is not None and t[0] <= time <= t[1]
        return time is None or t <= time                         # a number: appears then and stays
    out = EventScene()
    tu = ns_per_time_unit(header)
    c_light = C_LIGHT * tu                                        # m per time unit
    c_unit = 0.299792458 * tu / units                             # path formulas' c: length unit per time unit

    def t_now(o):
        """the time an object's formulas are taken at: the scene time, kept within the object's own time
        (fully played: its end, or the time it appears)"""
        t = o.get("time", 0.0)
        if isinstance(t, list):
            lo, hi = float(t[0]), float(t[1])
            return hi if time is None else min(max(time, lo), hi)
        return float(t) if time is None else max(time, float(t))

    def num(o, v, label):
        """a field's value, any formula strings in it (or in its lists) taken at t_now"""
        if isinstance(v, str):
            names = {"pi": math.pi, "e": math.e, "c": c_unit, "C": c_unit, **(o.get("params") or {})}
            return compile_formula(v, names, label)(t_now(o))
        if isinstance(v, list):
            return [num(o, x, label) for x in v]
        return v

    def colour(o, default, label):
        col = o.get("color")
        if isinstance(col, list) and any(isinstance(v, str) for v in col):   # channels that are formulas of t
            col = [min(1.0, max(0.0, num(o, v, label))) if isinstance(v, str) else v for v in col]
        return parse_color(col, default)

    for k, h in enumerate(objs("hits")):
        if shown(h):
            out.hits.append((to_unity(num(h, h["position"], f"hit {k}, position"), tot),
                             num(h, h.get("size", 0.0), f"hit {k}, size") * tot / 2,
                             colour(h, [1, 1, 1, 1], f"hit {k}, color")))
    for k, b in enumerate(objs("blocks")):
        if shown(b):
            R = file_rotation(to_deg(num(b, b.get("rotation", [0, 0, 0]), f"block {k}, rotation"), ang))
            size = np.array(num(b, b.get("size", [1, 1, 1]), f"block {k}, size"), float) * tot
            V = (R @ (CUBE_V * size).T).T + to_unity(num(b, b.get("position", [0, 0, 0]), f"block {k}, position"), tot)
            out.meshes.append(Mesh(V, CUBE_T, colour(b, [0.5, 0.5, 0.5, 0.5], f"block {k}, color"), True, EVENT_QUEUE))
    for k, x in enumerate(objs("hexahedrons")):
        vs = x.get("vertices")
        if shown(x) and isinstance(vs, list) and len(vs) == 8:
            vs = num(x, vs, f"hexahedron {k}, vertices")
            R = file_rotation(to_deg(num(x, x.get("rotation", [0, 0, 0]), f"hexahedron {k}, rotation"), ang))
            LV = np.array([(-v[0] * tot, v[1] * tot, v[2] * tot) for v in vs], float)
            V = (R @ LV.T).T + to_unity(num(x, x.get("position", [0, 0, 0]), f"hexahedron {k}, position"), tot)
            out.meshes.append(Mesh(V, HEXA_TRIS, colour(x, [0.5, 0.5, 0.5, 0.5], f"hexahedron {k}, color"), False,
                                   EVENT_QUEUE))
    for k, c in enumerate(objs("clusters")):
        if shown(c):
            p = to_unity(num(c, c["position"], f"cluster {k}, position"), tot)
            d = p / np.linalg.norm(p) if np.linalg.norm(p) > 0 else np.array([0.0, 0.0, 1.0])
            L = num(c, c.get("length", 0.0), f"cluster {k}, length") * tot
            g = num(c, c.get("granularity", 0.0), f"cluster {k}, granularity") * tot
            V = (look_rotation(d) @ (CUBE_V * [g, g, L]).T).T + p + d * L / 2
            out.meshes.append(Mesh(V, CUBE_T, colour(c, [1, 1, 1, 1], f"cluster {k}, color"), True, EVENT_QUEUE))
    for k, j in enumerate(objs("jets")):
        if shown(j):
            th, ph = to_rad(num(j, j["angles"], f"jet {k}, angles"), ang)
            L = num(j, j.get("length", 100.0), f"jet {k}, length") * tot
            r = L * math.tan(to_rad(num(j, j.get("R", 0.0), f"jet {k}, R"), ang) / 2)
            d = np.array([-math.sin(th) * math.cos(ph), math.sin(th) * math.sin(ph), math.cos(th)])
            a = 2 * math.pi * np.arange(20) / 20
            LV = np.vstack([[0, 0, 0], np.column_stack([np.cos(a) * r, np.full(20, L), np.sin(a) * r]), [0, L, 0]])
            T = [(0, 1 if i == 19 else i + 2, i + 1) for i in range(20)] + \
                [(21, i + 1, 1 if i == 19 else i + 2) for i in range(20)]          # CreateConeMesh
            R = look_rotation(d) @ Rx(90)
            V = (R @ LV.T).T + to_unity(num(j, j.get("position", [0, 0, 0]), f"jet {k}, position"), tot)
            out.meshes.append(Mesh(V, T, colour(j, [1, 1, 1, 0.5], f"jet {k}, color"), True, EVENT_QUEUE))

    upto = (lambda tt: True) if time is None else (lambda tt: tt <= time)
    for k, t in enumerate(objs("tracks")):
        tr = t.get("time")
        if not (isinstance(tr, list) and len(tr) == 2):
            raise ValueError(f"track {k}: needs \"time\": [start, end]")
        t0, t1 = float(tr[0]), float(tr[1])
        seg = segment_time(t, c_unit)
        w_ = num(t, t.get("width", -1.0), f"track {k}, width")
        width = w_ * units * scale if w_ >= 0 else TRACK_WIDTH
        rgba = colour(t, [1, 1, 1, 1], f"track {k}, color")
        if "path" in t:                                           # EventGeometry.AddPathTrack
            path = EventPath(t, c_unit, f"track {k}")
            span = t1 - t0
            if span <= 0:
                continue
            step = max(seg, span / MAX_TRACK_SEGMENTS)
            samples = sorted(set(list(np.arange(t0, t1, step)) + [t1]))
            prev = None
            for tt in samples:
                p = path.position(tt)
                if p is None:
                    prev = None
                    continue
                if outside(t.get("boundary"), units, to_unity(p, units)[None])[0]:
                    break                                         # ends on leaving its boundary
                w = to_unity(p, tot)
                if prev is not None and upto(tt):
                    out.segments.append((prev, w, width, rgba))
                prev = w
            continue
        hx = Helix(t, units, ang, escale, c_light)
        ts_, te = track_steps(t1 - t0, seg)
        A, E = hx.pos(ts_), hx.pos(te)
        gone = outside(t.get("boundary"), units, E)
        stop = int(np.argmax(gone)) if gone.any() else len(E)
        for i in range(stop):
            if upto(te[i] + t0):
                out.segments.append((A[i] * scale, E[i] * scale, width, rgba))

    # lines: between two points they show like any object; with a path for an end they are drawn at --time only
    for k, ln in enumerate(objs("lines")):
        ends = [ln.get("start"), ln.get("end")]
        if not all(isinstance(p, dict) or (isinstance(p, list) and len(p) == 3) for p in ends):
            raise ValueError(f"line {k}: needs \"start\" and \"end\", each [x, y, z] or a path {{x, y, z}}")
        if any(isinstance(p, dict) for p in ends):
            if time is None or ("time" in ln and not shown(ln)):
                continue
            P = [EventPath({"time": -math.inf, "params": ln.get("params"),
                            "path": p if isinstance(p, dict) else dict(zip("xyz", p))}, c_unit, f"line {k}").position(time)
                 for p in ends]
            if any(p is None for p in P):
                continue
        elif shown(ln):
            P = ends
        else:
            continue
        th_ = num(ln, ln.get("thickness", -1.0), f"line {k}, thickness")
        width = th_ * tot if th_ >= 0 else TRACK_WIDTH
        out.segments.append((to_unity(P[0], tot), to_unity(P[1], tot), width, colour(ln, [1, 1, 1, 1], f"line {k}, color")))

    # particles (the header's with every event, and the event's own): drawn at --time while it is inside their
    # time; a particle with one time stays once it has appeared. Without --time (fully played) none are drawn.
    if time is not None:
        for k, b in enumerate(objs("particles")):
            if "path" in b:
                mover = EventPath(b, c_unit, f"particle {k}")
                start, end = mover.start, mover.end
                at = lambda tt, m=mover: (lambda p: None if p is None else to_unity(p, units))(m.position(tt))  # noqa
            else:
                tr = b.get("time")
                if isinstance(tr, list) and len(tr) == 2:
                    start, end = float(tr[0]), float(tr[1])
                elif isinstance(tr, (int, float)) and not isinstance(tr, bool):
                    start, end = float(tr), math.inf
                else:
                    raise ValueError(f"particle {k}: needs \"time\": a number or [start, end]")
                hx = Helix(b, units, ang, escale, c_light)
                at = lambda tt, h=hx, s0=start: h.pos(tt - s0)[0]  # noqa: E731
            if not start <= time <= end:
                continue
            if b.get("boundary"):                                 # hidden from first leaving it
                seg = segment_time(b, c_unit)
                n = int(min(MAX_TRACK_SEGMENTS, max(1, (time - start) / seg)))
                pts = [at(tt) for tt in np.linspace(start, time, n + 1)]
                pts = np.array([q for q in pts if q is not None])
                if len(pts) and outside(b["boundary"], units, pts).any():
                    continue
            U = at(time)
            if U is None or not np.all(np.isfinite(U)):
                continue
            names = {"pi": math.pi, "e": math.e, "c": c_unit, "C": c_unit, **(b.get("params") or {})}
            tt = min(max(time, start), end)
            size = b.get("size", 100.0)
            if isinstance(size, str):
                size = compile_formula(size, names, f"particle {k}, size")(tt)
            size *= tot
            col = b.get("color")
            if isinstance(col, list) and any(isinstance(v, str) for v in col):   # channels that are formulas of t
                col = [min(1.0, max(0.0, compile_formula(v, names, f"particle {k}, color")(tt))) if isinstance(v, str)
                       else v for v in col]
            rgba = parse_color(col, [1, 1, 1, 1])
            if b.get("glow"):                                     # a soft glow: a see-through ball of about its visible size
                size *= 0.55
            if rgba[3] < 0.002:
                continue
            out.meshes.append(Mesh(SPHERE_V * size + U * scale, SPHERE_T, rgba, True, EVENT_QUEUE))
    return out


# ----------------------------------------------------------------------------------------------------------
# Camera and rasterising (painter's algorithm in VIRTUE's draw order)
# ----------------------------------------------------------------------------------------------------------
class Camera:
    def __init__(self, position, focus, rotation, ortho, W, H):
        self.pos = np.asarray(position, float)
        self.R = rotation                         # columns: right, up, forward
        self.ortho = ortho
        self.size = max(float(np.linalg.norm(np.asarray(focus, float) - self.pos)), 0.2) / 3.0
        self.f = 1.0 / math.tan(math.radians(FOV_DEG) / 2)
        self.W, self.H = W, H

    def to_cam(self, P):
        return (np.asarray(P, float) - self.pos) @ self.R

    def to_px(self, C):
        C = np.asarray(C, float)
        if self.ortho:
            x, y = C[..., 0] / self.size, C[..., 1] / self.size
        else:
            x, y = self.f * C[..., 0] / C[..., 2], self.f * C[..., 1] / C[..., 2]
        return np.stack([self.W / 2 + x * self.H / 2, self.H / 2 + y * self.H / 2], -1)

    def px_per_m(self, z):
        return self.H / 2 / self.size if self.ortho else self.f * self.H / 2 / np.maximum(z, 1e-9)

    def sort_distance(self, centre):
        d = np.asarray(centre, float) - self.pos
        return float(d @ self.R[:, 2]) if self.ortho else float(np.linalg.norm(d))


def clip_depth(P):
    """clip a camera-space polygon to NEAR <= z <= FAR."""
    for sign, d in ((1.0, NEAR), (-1.0, FAR)):
        out, n = [], len(P)
        for i in range(n):
            a, b = P[i], P[(i + 1) % n]
            da, db = sign * (a[2] - d), sign * (b[2] - d)
            if da >= 0:
                out.append(a)
            if (da >= 0) != (db >= 0):
                out.append(a + da / (da - db) * (b - a))
        if len(out) < 3:
            return None
        P = out
    return np.array(P)


def shade(rgba, normals):
    """Transparent/Diffuse: albedo x (ambient + lights), one colour per face normal."""
    f =np.full(len(normals), AMBIENT)
    for L, inten in LIGHTS:
        f += inten * np.maximum(0.0, normals @ L)
    col = np.empty((len(normals), 4))
    col[:, :3] = np.clip(rgba[:3] * f[:, None], 0, 1)
    col[:, 3] = rgba[3]
    return col


def mesh_polygons(cam, mesh):
    """screen polygons and colours of a mesh's front-facing triangles, in triangle order."""
    if not len(mesh.T) or mesh.rgba[3] <= 0:
        return [], np.zeros((0, 4))
    C = cam.to_cam(mesh.V)
    tri = C[mesh.T]
    n = np.cross(tri[:, 1] - tri[:, 0], tri[:, 2] - tri[:, 0])
    front = (n[:, 2] < 0) if cam.ortho else (np.einsum("ij,ij->i", n, -tri[:, 0]) > 0)
    z = tri[:, :, 2]
    keep = front & (z.max(1) >= NEAR) & (z.min(1) <= FAR)
    if not keep.any():
        return [], np.zeros((0, 4))
    full = keep & (z.min(1) >= NEAR) & (z.max(1) <= FAR)
    polys = [None] * len(tri)
    if full.any():
        P = cam.to_px(tri[full])
        for k, p in zip(np.flatnonzero(full), P):
            polys[k] = p
    for k in np.flatnonzero(keep & ~full):
        clipped = clip_depth(list(tri[k]))
        if clipped is not None:
            polys[k] = cam.to_px(clipped)
    idx = [k for k in range(len(tri)) if polys[k] is not None]
    # drop polygons wholly off screen
    W, H = cam.W, cam.H
    idx = [k for k in idx if not (polys[k][:, 0].max() < 0 or polys[k][:, 0].min() > W
                                  or polys[k][:, 1].max() < 0 or polys[k][:, 1].min() > H)]
    if not idx:
        return [], np.zeros((0, 4))
    normals = None
    if mesh.lit:
        nw = n[idx] @ cam.R.T
        normals = nw / np.maximum(np.linalg.norm(nw, axis=1, keepdims=True), 1e-12)
    col = shade(mesh.rgba, normals) if normals is not None else np.tile(mesh.rgba, (len(idx), 1))
    return [polys[k] for k in idx], col


def line_quad(cam, a, b, width, min_px=MIN_LINE_PX):
    """screen quad of a LineRenderer segment (camera-facing, `width` m wide), or None."""
    A, B = cam.to_cam(a), cam.to_cam(b)
    for lo, sign in ((NEAR, 1), (FAR, -1)):
        da, db = sign * (A[2] - lo), sign * (B[2] - lo)
        if da < 0 and db < 0:
            return None
        if da < 0:
            A = A + da / (da - db) * (B - A)
        elif db < 0:
            B = B + db / (db - da) * (A - B)
    pa, pb = cam.to_px(A), cam.to_px(B)
    d = pb - pa
    L = math.hypot(*d)
    if L < 1e-9:
        return None
    nrm = np.array([-d[1], d[0]]) / L
    wa = max(width * cam.px_per_m(A[2]), min_px) / 2
    wb = max(width * cam.px_per_m(B[2]), min_px) / 2
    return np.array([pa + nrm * wa, pb + nrm * wb, pb - nrm * wb, pa - nrm * wa])


def sphere_light_table(n=2000):
    """mean brightness factor of a lit sphere's visible disc, against cos(view, light)."""
    rng = np.random.default_rng(1)
    u = rng.uniform(-1, 1, (n * 2, 2))
    u = u[(u ** 2).sum(1) < 1][:n]
    N = np.column_stack([u, np.sqrt(1 - (u ** 2).sum(1))])        # normals of the visible disc, view = +z
    cs = np.linspace(-1, 1, 41)
    table = []
    for c in cs:
        L = np.array([math.sqrt(max(0.0, 1 - c * c)), 0.0, c])
        table.append(np.maximum(0, N @ L).mean())
    return cs, np.array(table)


SPHERE_CS, SPHERE_TABLE = sphere_light_table()


def hit_polygons(cam, hits, n=20):
    """screen discs (distance, polygon, colour) of hit spheres."""
    if not hits:
        return []
    P = np.array([h[0] for h in hits])
    r = np.array([h[1] for h in hits])
    rgba = np.array([list(h[2]) + [1.0] * (4 - len(h[2])) for h in hits], float)[:, :4]
    C = cam.to_cam(P)
    ok = (C[:, 2] >= NEAR) & (C[:, 2] <= FAR)
    if not ok.any():
        return []
    C, r, rgba, P = C[ok], r[ok], rgba[ok], P[ok]
    xy = cam.to_px(C)
    rp = np.maximum(r * cam.px_per_m(C[:, 2]), MIN_HIT_PX)
    view = -np.tile(cam.R[:, 2], (len(P), 1)) if cam.ortho else cam.pos - P
    view /= np.maximum(np.linalg.norm(view, axis=1, keepdims=True), 1e-12)
    f = np.full(len(P), AMBIENT)
    for L, inten in LIGHTS:
        f += inten * np.interp(view @ L, SPHERE_CS, SPHERE_TABLE)
    rgba[:, :3] = np.clip(rgba[:, :3] * f[:, None], 0, 1)
    a = 2 * math.pi * np.arange(n) / n
    ring = np.column_stack([np.cos(a), np.sin(a)])
    polys = xy[:, None, :] + rp[:, None, None] * ring[None]
    on = (polys[:, :, 0].max(1) >= 0) & (polys[:, :, 0].min(1) <= cam.W) & \
         (polys[:, :, 1].max(1) >= 0) & (polys[:, :, 1].min(1) <= cam.H)
    dist = (C[:, 2] if cam.ortho else np.linalg.norm(P - cam.pos, axis=1))
    return [(dist[k], polys[k], rgba[k]) for k in np.flatnonzero(on)]


# ----------------------------------------------------------------------------------------------------------
# Text
# ----------------------------------------------------------------------------------------------------------
_installed = {f.name for f in font_manager.fontManager.ttflist}
FAMILY = next((f for f in ("Arial", "Liberation Sans", "Arimo", "Helvetica") if f in _installed), "DejaVu Sans")
FONT = FontProperties(family=FAMILY)             # VIRTUE's UI and name tags use Unity's built-in Arial
FONT_BOLD = FontProperties(family=FAMILY, weight="bold")
_width_cache = {}


def text_width(s, size, bold=False):
    """width of s set in Arial at font size `size` (same units)."""
    key = (s, bold)
    if key not in _width_cache:
        _width_cache[key] = TextPath((0, 0), s, size=1.0, prop=FONT_BOLD if bold else FONT).get_extents().width \
            if s.strip() else 0.27 * len(s)
    return _width_cache[key] * size


def wrap(text, width, size, bold=False):
    """Unity Text horizontal wrap: greedy, on spaces; explicit newlines kept."""
    lines = []
    for para in text.split("\n"):
        words, cur = para.split(" "), ""
        for w in words:
            cand = w if not cur else cur + " " + w
            if text_width(cand, size, bold) <= width or not cur:
                cur = cand
            else:
                lines.append(cur)
                cur = w
        lines.append(cur)
    return lines


def strip_rich(s):
    return re.sub(r"</?(b|i|color|size|material|quad)(=[^>]*)?>", "", s or "")


def draw_text_in_rect(ax, text, rect, fs, bold, pt_per_px, color="white"):
    """Unity Text, upper-left aligned and wrapped in rect (x0, y0, x1, y1, pixels); overflow is cut."""
    rx0, ry0, rx1, ry1 = rect
    lh = fs * LINE_SPACING
    for i, line in enumerate(wrap(text, rx1 - rx0, fs, bold)):
        if ry1 - (i + 1) * lh < ry0 - 0.5:             # vertical overflow: truncate
            break
        ax.text(rx0, ry1 - i * lh - 0.92 * fs, line, color=color,
                fontproperties=FONT_BOLD if bold else FONT, fontsize=fs * pt_per_px, va="baseline",
                ha="left", zorder=21)


def draw_text_box(ax, W, H, title, body, pt_per_px, ui="lite"):
    """the tour text box, as the Lite UI lays it out (bottom left), or Mobile's tour menu (see below)."""
    title, body = strip_rich(title), strip_rich(body)
    if ui == "mobile":
        draw_mobile_tour_menu(ax, W, H, title, body, pt_per_px)
        return
    if not title.strip() and not body.strip():
        return
    # CanvasScaler: 800 x 600 reference, "Shrink" -- scaled by the larger of the two ratios, so the canvas is
    # never larger than the reference (at 16:9 it is 800 x 450 units)
    k = max(W / 800.0, H / 600.0)
    x0, y0, x1, y1 = [v * k for v in PANEL_RECT]
    ax.add_patch(plt.Rectangle((x0, y0), x1 - x0, y1 - y0, facecolor=PANEL_RGBA, edgecolor="none", zorder=20))
    for text, rect, size, bold in ((title, TITLE_RECT, TITLE_SIZE, True), (body, BODY_RECT, BODY_SIZE, False)):
        draw_text_in_rect(ax, text, [v * k for v in rect], size * k, bold, pt_per_px)


# VIRTUE Mobile's tour menu (Canvas/NavigationContainer/Tour Menu), shown while a tour runs with the menu up.
# Rectangles are in the Tour Menu's own units; the Canvas is "Shrink" with a 360 x 800 reference, and
# NavigationContainer (scale 0.1, anchored bottom right at (-180, 108.25)) holds Tour Menu (scale 4, centred at
# (0, -492.5) in the container), so a point (x, y) of the menu is at canvas (Wc - 180 + 0.4 x, 59 + 0.4 y).
M_REF = (360.0, 800.0)
M_TEXT_PANEL = (-446.0, -142.5, 134.0, 22.5)
M_TITLE_RECT = (-438.8, -15.7, 113.2, 17.7)
M_BODY_RECT = (-438.8, -145.0, 113.2, -7.0)
M_FONT = 19.2                                   # font size 16 in a rect scaled 1.2
M_BUTTON_PANEL = (289.0, -145.0, 450.0, 70.0)
M_BUTTON_RGBA = (0.498, 0.498, 0.498, 1.0)
M_BUTTONS = [("Next Scene", 40.0), ("Previous Scene", 0.0), ("Replay Scene", -40.0), ("Restart Tour", -80.0),
             ("Quit Tour", -120.0)]            # centre y; each 150 x 40 at centre x 370
M_LOGO = (271.85, 47.5, 437.75, 142.5)


def draw_mobile_tour_menu(ax, W, H, title, body, pt_per_px):
    s = max(W / M_REF[0], H / M_REF[1])          # "Shrink"
    Wc = W / s

    def px(x, y):
        return (Wc - 180.0 + 0.4 * x) * s, (59.0 + 0.4 * y) * s

    def rect(r):
        (x0, y0), (x1, y1) = px(r[0], r[1]), px(r[2], r[3])
        return x0, y0, x1, y1

    def box(r, rgba, z=20):
        x0, y0, x1, y1 = rect(r)
        ax.add_patch(plt.Rectangle((x0, y0), x1 - x0, y1 - y0, facecolor=rgba, edgecolor="none", zorder=z))

    fs = M_FONT * 0.4 * s
    if title.strip() or body.strip():
        box(M_TEXT_PANEL, PANEL_RGBA)
        draw_text_in_rect(ax, title, rect(M_TITLE_RECT), fs, True, pt_per_px)
        draw_text_in_rect(ax, body, rect(M_BODY_RECT), fs, False, pt_per_px)
    box(M_BUTTON_PANEL, M_BUTTON_RGBA)
    for label, cy in M_BUTTONS:
        box((295.0, cy - 20.0, 445.0, cy + 20.0), (1, 1, 1, 1), z=21)
        x, y = px(370.0, cy)
        ax.text(x, y, label, color=(0.196, 0.196, 0.196), fontproperties=FONT, fontsize=14 * 0.4 * s * pt_per_px,
                ha="center", va="center", zorder=22)
    x0, y0, x1, y1 = rect(M_LOGO)                 # the VIRTUE logo, drawn as its word mark
    ax.text((x0 + x1) / 2, (y0 + y1) / 2, "VIRTUE", color="white", fontproperties=FONT,
            fontsize=(y1 - y0) * 0.3 * pt_per_px, ha="center", va="center", zorder=22)


# ----------------------------------------------------------------------------------------------------------
# One frame
# ----------------------------------------------------------------------------------------------------------
def render(path, fmt, W, H, cam, parts, visible, lines_on, event, labels, title, body, ssaa, ui="lite"):
    vector = fmt in VECTOR_FORMATS
    ss = 1 if vector else max(1, ssaa)
    dpi = 100
    fig = plt.figure(figsize=(W * ss / dpi, H * ss / dpi), dpi=dpi)
    fig.patch.set_facecolor("black")
    ax = fig.add_axes([0, 0, 1, 1])
    ax.set_xlim(0, W)
    ax.set_ylim(0, H)
    ax.set_facecolor("black")
    ax.axis("off")
    pt_per_px = ss * 72.0 / dpi

    # model parts: render queue, then Unity's per-queue sort (back to front above 2500, front to back below)
    order = []
    for k in visible:
        p = parts[k]
        d = cam.sort_distance(p.center)
        order.append((p.queue, -d if p.queue > 2500 else d, k))
    order.sort()
    polys, cols = [], []
    for _, _, k in order:
        P, C = mesh_polygons(cam, parts[k])
        polys += P
        cols.append(C)
    if polys:
        ax.add_collection(PolyCollection(polys, facecolors=np.vstack(cols), edgecolors="none", linewidths=0,
                                         antialiased=True, zorder=1))

    # queue 3000: highlighted outlines and name tags, back to front
    items = []
    for k in visible:
        p = parts[k]
        if k in lines_on:
            for l in p.lines:
                for a, b in zip(l[:-1], l[1:]):
                    items.append((cam.sort_distance((a + b) / 2), "line", (a, b)))
        if labels and p.tag is not None:
            items.append((cam.sort_distance(p.tag[0]), "tag", p))
    items.sort(key=lambda it: -it[0])
    q_polys = []
    for _, kind, obj in items:
        if kind == "line":
            q = line_quad(cam, obj[0], obj[1], LINE_WIDTH)
            if q is not None:
                q_polys.append(q)
        else:
            draw_name_tag(ax, cam, obj, pt_per_px)
    if q_polys:
        ax.add_collection(PolyCollection(q_polys, facecolors="white", edgecolors="none", linewidths=0,
                                         antialiased=True, zorder=2))

    # queue 3500: the event, back to front
    if event is not None:
        objs = []
        for m in event.meshes:
            P, C = mesh_polygons(cam, m)
            if P:
                objs.append((cam.sort_distance(m.center), P, C))
        for d, poly, col in hit_polygons(cam, event.hits):
            objs.append((d, [poly], col[None]))
        for a, b, w, rgba in event.segments:
            q = line_quad(cam, a, b, w)
            if q is not None:
                objs.append((cam.sort_distance((a + b) / 2), [q], np.array([list(rgba) + [1.0] * (4 - len(rgba))])[:, :4]))
        objs.sort(key=lambda o: -o[0])
        polys = [p for o in objs for p in o[1]]
        if polys:
            ax.add_collection(PolyCollection(polys, facecolors=np.vstack([o[2] for o in objs]), edgecolors="none",
                                             linewidths=0, antialiased=True, zorder=4))

    if ui != "none":
        draw_text_box(ax, W, H, title, body, pt_per_px, ui)

    if vector:
        fig.savefig(path, format=fmt, facecolor="black")
    else:
        fig.canvas.draw()
        img = np.asarray(fig.canvas.buffer_rgba())[:, :, :3]
        from PIL import Image
        im = Image.fromarray(img)
        if ss > 1:
            im = im.resize((W, H), Image.LANCZOS)
        im.save(path, **({"quality": 95} if fmt in ("jpg", "jpeg") else {}))
    plt.close(fig)


def draw_name_tag(ax, cam, part, pt_per_px):
    pivot, from_bottom, near = part.tag
    c = cam.to_cam(pivot)
    if not NEAR <= c[2] <= FAR:
        return
    q = line_quad(cam, pivot, near, LINE_WIDTH)
    if q is not None:
        ax.add_patch(plt.Polygon(q, closed=True, facecolor="white", edgecolor="none", zorder=3))
    p = cam.to_px(c)
    fs = TAG_LINE_HEIGHT / LINE_SPACING * cam.px_per_m(c[2])
    if fs < 1.5 or not (-cam.W < p[0] < 2 * cam.W and -cam.H < p[1] < 2 * cam.H):
        return
    ax.text(p[0], p[1], part.name, color="white", fontproperties=FONT, fontsize=fs * pt_per_px, ha="center",
            va="bottom" if from_bottom else "top", zorder=3, clip_on=True)


# ----------------------------------------------------------------------------------------------------------
# Command line
# ----------------------------------------------------------------------------------------------------------
def find_file(name, tour_path, kind):
    """a file named in a tour header: next to the tour, in ../<kind> (StreamingAssets layout) or ./<kind>."""
    if not name:
        return None
    if os.path.isabs(name) and os.path.exists(name):
        return name
    base = os.path.dirname(os.path.abspath(tour_path))
    for d in (base, os.path.join(base, "..", kind), os.path.join(base, kind), os.getcwd()):
        p = os.path.join(d, name)
        if os.path.exists(p):
            return os.path.normpath(p)
    return None


def parse_aspect(s):
    if ":" in s:
        a, b = s.split(":")
        return float(a) / float(b)
    return float(s)


def parse_scenes(s, n):
    if s is None:
        return list(range(n))
    out = []
    for part in s.split(","):
        if "-" in part:
            a, b = part.split("-")
            out += range(int(a), int(b) + 1)
        elif part.strip():
            out.append(int(part))
    return [k for k in out if 0 <= k < n]


def slug(text):
    return re.sub(r"[^A-Za-z0-9]+", "_", text or "").strip("_")[:40]


def load_json(path, what):
    try:
        with open(path, encoding="utf-8-sig") as f:
            d = json.load(f)
    except (OSError, ValueError) as e:
        raise SystemExit(f"could not read {what} file {path}: {e}")
    v = (d.get("header") or {}).get("version") if isinstance(d, dict) else None
    if v != FORMAT:                                               # as VIRTUE: one format only
        raise SystemExit(f"{path}: format {v} is no longer supported; VIRTUE reads format {FORMAT} only")
    return d


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--tour", help="tour JSON file: one image per scene, with the model and events files its "
                                   "header names (none: VIRTUE's default view of --model/--events)")
    ap.add_argument("--model", help="without a tour: model JSON file (none: no detector drawn)")
    ap.add_argument("--events", help="without a tour: events JSON file (none: no event drawn)")
    ap.add_argument("-o", "--out", default="virtue_preview", help="output directory (default ./virtue_preview)")
    ap.add_argument("--format", default="png", help="png (default), jpg, tif, webp, bmp, pdf, svg, eps")
    ap.add_argument("--aspect", default="16:9", help="screen aspect ratio, W:H or a number (default 16:9)")
    ap.add_argument("--width", type=int, default=1920, help="image width in pixels (default 1920)")
    ap.add_argument("--scenes", help="tour scenes to render, e.g. 0,3,5-8 (default: all)")
    ap.add_argument("--event", type=int, default=0, help="event shown without a tour (default 0)")
    ap.add_argument("--time", type=float, default=None,
                    help="show events as they stand this long after the collision, in the event file's units.time (ns by default), particles included while "
                         "inside their time (default: fully played: objects with one time, whole tracks, "
                         "no particles)")
    ap.add_argument("--labels", action="store_true", help="show name tags (VIRTUE's 'Show Nametags')")
    ap.add_argument("--wireframe", action="store_true",
                    help="without a tour: show every part's outline (VIRTUE's 'Show Wireframe')")
    ap.add_argument("--no-text", action="store_true", help="leave out the tour text box")
    ap.add_argument("--ui", default="lite", choices=["lite", "mobile"],
                    help="tour overlay: lite (text box at the bottom left, default) or mobile (the tour menu with "
                         "its text panel, buttons and logo, as on a phone with the menu up)")
    ap.add_argument("--ssaa", type=int, default=2, help="supersampling factor for raster images (default 2)")
    a = ap.parse_args()

    fmt = a.format.lower().lstrip(".")
    fmt = "jpg" if fmt == "jpeg" else fmt
    W = int(a.width)
    H = max(1, int(round(W / parse_aspect(a.aspect))))

    tour = load_json(a.tour, "tour") if a.tour else None
    model_path, events_path = a.model, a.events
    if tour is not None:
        # as in VIRTUE, a tour brings its own model and events (TourMaker.LoadTourCoroutine)
        if a.model or a.events:
            ap.error("--model/--events are only used without --tour; a tour uses the files its header names")
        th = tour.get("header", {})
        model_path = events_path = None
        if th.get("model_file"):
            model_path = find_file(th["model_file"], a.tour, "Models")
            if not model_path:
                print(f"warning: tour model {th['model_file']!r} not found; drawing no model")
        if th.get("event_file"):
            events_path = find_file(th["event_file"], a.tour, "Events")
            if not events_path:
                print(f"warning: tour events {th['event_file']!r} not found; drawing no events")

    parts = build_model(load_json(model_path, "model")) if model_path else []
    events = load_json(events_path, "events") if events_path else None
    ev_header = (events or {}).get("header", {})
    ev_list = (events or {}).get("events") or []
    os.makedirs(a.out, exist_ok=True)
    ext = fmt

    def event_scene(i):
        if events is None or i is None or not 0 <= i < len(ev_list):
            return None
        return build_event(ev_header, ev_list[i], a.time)

    if tour is None:
        rot = look_rotation(np.array(DEFAULT_FOCUS) - DEFAULT_POSITION)
        cam = Camera(DEFAULT_POSITION, DEFAULT_FOCUS, rot, False, W, H)
        vis = list(range(len(parts)))
        name = slug(os.path.splitext(os.path.basename(model_path or events_path or "view"))[0]) or "view"
        path = os.path.join(a.out, f"{name}.{ext}")
        render(path, fmt, W, H, cam, parts, vis, set(vis) if a.wireframe else set(),
               event_scene(a.event), a.labels, "", "", a.ssaa)
        print(f"wrote {path}")
        return

    scenes = tour.get("scenes") or []
    wanted = set(parse_scenes(a.scenes, len(scenes)))
    # tour cameras are right-handed file coordinates like the model and events (x mirrored into Unity's world),
    # in the tour's units.length (default m)
    cam_m = length_m((tour.get("header", {}).get("units") or {}).get("length"), "m")

    def tour_point(v, default):
        if not isinstance(v, list) or len(v) < 3:
            return np.array(default, float)
        return to_unity(v[:3], cam_m)

    def scene_parts(refs, k):
        """"all" (unless a group is named "all"), or numbers (positions in the model file) and group labels"""
        if isinstance(refs, str) and refs.strip().lower() == "all" and not any(p.group.lower() == "all" for p in parts):
            return set(range(len(parts)))
        return resolve_parts(refs, parts, False, k)
    # the camera's orientation carries over from scene to scene (it matters only when looking straight down)
    rot = look_rotation(np.array(DEFAULT_FOCUS) - DEFAULT_POSITION)
    cache = {}
    TD = tour.get("header", {}).get("defaults") or {}

    def with_tour_defaults(sc):
        """a scene's own fields win; defaults fill top-level fields it lacks and keys inside the objects it has
        (a scene without an event still shows none, one without a camera still uses the default view)"""
        sc = dict(sc)
        for key, v in TD.items():
            if isinstance(v, dict):
                if isinstance(sc.get(key), dict):
                    sc[key] = {**v, **sc[key]}
            elif key not in sc:
                sc[key] = v
        return sc
    for k, sc in enumerate(scenes):
        sc = with_tour_defaults(sc)
        cs = sc.get("camera") or {}
        pos = tour_point(cs.get("position"), [10.0, 0.0, 0.0])          # Unity world coordinates from here on
        foc = tour_point(cs.get("focus"), [0.0, 0.0, 0.0])
        rot = tour_look(pos, foc, rot)
        if k not in wanted:
            continue
        ortho = str(cs.get("projection") or "").strip().lower() in ("orthographic", "ortho")
        cam = Camera(pos, foc, rot, ortho, W, H)
        ms = sc.get("model") or {}
        vis = sorted(scene_parts(ms.get("components"), k))
        lines_on = scene_parts(ms.get("lines_active"), k)
        evi = (sc.get("event") or {}).get("index", -1)
        if evi not in cache:
            cache = {evi: event_scene(evi)}
        text = sc.get("text") or {}
        title, body = text.get("title", ""), text.get("body", "")
        path = os.path.join(a.out, f"scene_{k:02d}_{slug(text.get('title', ''))}".rstrip("_") + f".{ext}")
        render(path, fmt, W, H, cam, parts, vis, lines_on, cache[evi], a.labels, title, body, a.ssaa,
               "none" if a.no_text else a.ui)
        print(f"wrote {path}" + (" (orthographic)" if ortho else "") + (f" (event {evi})" if cache[evi] else ""))


if __name__ == "__main__":
    main()
