#!/usr/bin/env python3
"""
VIRTUE Preview -- an ultra-lightweight VIRTUE Lite: renders VIRTUE worlds and tours to images, drawn the way
VIRTUE Lite draws them. Needs only Python 3, numpy and matplotlib (and vformat.py, next to this file).

    python3 virtue_preview.py --tour TOUR.vtour.json [options]
    python3 virtue_preview.py --world WORLD.vworld.json [options]
    python3 virtue_preview.py [--model WORLD.vworld.json] [--events WORLD.vworld.json] [options]

  Reads file format 4.0.0 only, as VIRTUE does. Worlds and tours are translated as VIRTUE translates them
  (vformat.py, a port of the core's SceneFormat), includes and all.

  * With a tour: one image per tour scene, using the world the tour includes (as VIRTUE does) -- the scene's
    camera (perspective or orthographic), the static objects it shows (with their highlighted lines), the
    event it plays, and its title/body text box.
  * Without a tour: one image from VIRTUE's default camera (at x = 10 m looking at the origin), every static
    object shown, event --event (default 0), and Lite's on-screen labels (title and event text, clock, color
    bar; --no-hud leaves them out). --world draws both sides of one world; --model draws only a file's static
    objects and --events only its animated ones.

Examples
    python3 virtue_preview.py --tour "StreamingAssets/Particle Physics/BNL/EIC/EIC Tour (Detailed).vtour.json"
        -o eic_tour --aspect 4:3 --format jpg
    python3 virtue_preview.py --tour T.vtour.json --scenes 0,4-6 --width 1280 --labels
    python3 virtue_preview.py --world ePIC.vworld.json --event 3 --time 5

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
    An opaque object with "accept_light": true (static parts, animated hexahedrons and hit spheres) takes
    ModelLit's light instead, face by face, as 3D models do.
  * Camera: 60 deg vertical field of view, clip planes 0.05 m and 2500 m, black background. A tour scene with
    camera.projection "orthographic"/"ortho" uses an orthographic camera of half-height
    max(|position - focus|, 0.2) / 3, as TourData.cs sizes it.
  * Glows (glowing spheroids, particles and hits; glowing lines and tracks): soft light with the glow shaders'
    profile ((1 - r^2)^2 at glow 1, a crisp edge at 0), the outline a stretched or turned spheroid has on
    screen, each over what is behind it, with the shaders' rules for glows under a pixel or filling the screen.
  * Lines: flat bands facing the camera, as Lite draws them; a band under a pixel wide is drawn a pixel wide
    and dimmer by its width's share, so it gives the same light as Lite's.
  * Images: an approximation -- the picture as a mosaic of flat cells (image_mosaic), each its part's average
    color times the image's color, clear cells left out; a picture Pillow can't read (.hdr) as a plain
    rectangle in the image's color.
  * 3D models: STL, OBJ, PLY, glTF/GLB and 3MF files drawn from their triangles (model_mesh), one flat color
    per triangle (material, averaged vertex colors, or an OBJ texture's average color), in ModelLit's light;
    FBX and DAE as a gray box of the model's size, with a warning.
  * Tour text: the translucent box at the bottom left with the scene title (bold 16) and body (14), laid
    out like the Lite UI (800x600 reference canvas, scaled to fit), its height fitted to the text as Lite's
    TourTextFit does, text wrapped and cut off where VIRTUE cuts it. A scene with no title and no body shows
    no box.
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


def glow_amount(v):
    """a "glow" value as FileFormat.ReadGlow reads it: None for none (false or not given), else g from 0 (a
    crisp edge) to 1 (soft; true)."""
    if v is None or v is False:
        return None
    if v is True:
        return 1.0
    if isinstance(v, (int, float)):
        return None if v < 0 else min(1.0, float(v))
    return None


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
    __slots__ = ("V", "T", "rgba", "lit", "queue", "center", "lines", "tag", "name", "file_pos", "group", "glow", "tags",
                 "tri_rgba", "model_lit")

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
        self.glow = None     # a glowing part's light, drawn instead of its triangles (see GlowLayer)
        self.tags = set()    # its labels, lower case (group and tags: what tour stops name parts by)
        self.tri_rgba = None  # a colour per triangle instead (an image's mosaic: image_mosaic)
        self.model_lit = False  # a 3D model: Hidden/VIRTUE/ModelLit's light (its own plus the scene's), on tri_rgba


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
# a triangle ("triangle": true, corners A, B, C, C twice): one face, seen only from the side where A, B, C run
# counterclockwise (ModelGeometry.TriangleFace), and its 3 edges
TRIANGLE_TRIS = np.array([(0, 2, 1)])
TRIANGLE_EDGES = [(0, 1), (1, 2), (2, 0)]
# an image ("image": its picture's path; corners 0-3 its rectangle, bottom left first as it reads): its 4 edges
IMAGE_EDGES = [(0, 1), (1, 2), (2, 3), (3, 0)]
IMAGE_CELLS = 48   # the mosaic's cells along the picture's longer side
_image_cells = {}


def image_cells(path):
    """An image's picture as a grid of cell colours (rows bottom to top, RGBA 0-1), at most IMAGE_CELLS a side;
    None if Pillow can't read it (Radiance HDR, or Pillow missing): the image is then drawn in its colour alone."""
    if path in _image_cells:
        return _image_cells[path]
    cells = None
    try:
        from PIL import Image
        with Image.open(path) as im:
            im = im.convert("RGBA")
            w, h = im.size
            nx, ny = (IMAGE_CELLS, max(1, round(IMAGE_CELLS * h / w))) if w >= h else (max(1, round(IMAGE_CELLS * w / h)), IMAGE_CELLS)
            nx, ny = min(nx, w), min(ny, h)
            a = np.asarray(im.resize((nx, ny), Image.BOX), float) / 255.0
            cells = a[::-1]
    except Exception as e:  # noqa: BLE001
        print(f"  warning: image {os.path.basename(path)!r} drawn in its color alone ({e.__class__.__name__})")
    _image_cells[path] = cells
    return cells


def image_mosaic(V4, path, rgba):
    """VIRTUE draws an image's picture across its rectangle (Hidden/VIRTUE/Image: unlit, both sides, tinted
    by its color). Here: a mosaic of flat cells (image_cells), each the average of its part of the picture,
    over the rectangle V4 (bottom left, bottom right, top right, top left); clear cells left out.
    Returns vertices, triangles (both windings) and a colour per triangle."""
    cells = image_cells(path)
    A, B, C, D = (np.asarray(v, float) for v in V4)
    if cells is None:
        cells = np.ones((1, 1, 4))
    ny, nx = cells.shape[:2]
    u = np.linspace(0.0, 1.0, nx + 1)
    v = np.linspace(0.0, 1.0, ny + 1)
    U, Vv = np.meshgrid(u, v)
    P = (A[None, None] * ((1 - U) * (1 - Vv))[..., None] + B[None, None] * (U * (1 - Vv))[..., None]
         + C[None, None] * (U * Vv)[..., None] + D[None, None] * ((1 - U) * Vv)[..., None]).reshape(-1, 3)
    tint = np.asarray(list(rgba) + [1.0] * (4 - len(rgba)), float)[:4]
    T, col = [], []
    for j in range(ny):
        for i in range(nx):
            c = cells[j, i] * tint
            if c[3] < 0.004:
                continue
            a, b = j * (nx + 1) + i, j * (nx + 1) + i + 1
            d, cc = a + nx + 1, b + nx + 1
            for t in ((a, b, cc), (a, cc, d), (cc, b, a), (d, cc, a)):
                T.append(t)
                col.append(c)
    return P, np.array(T, int).reshape(-1, 3), np.array(col, float).reshape(-1, 4)


# ----------------------------------------------------------------------------------------------------------
# 3D model files (a "model" object: ModelFiles / TriLib in VIRTUE)
# ----------------------------------------------------------------------------------------------------------
MODEL_AMBIENT, MODEL_DIRECT = 0.4, 0.6   # Hidden/VIRTUE/ModelLit: its own light, and its share of the scene's
OPAQUE_ALPHA = 0.99                      # EventMaterials.OpaqueAlpha: accept_light lights opaque objects only
_model_meshes = {}


def _read_stl(path):
    data = open(path, "rb").read()
    if len(data) >= 84:
        n = struct.unpack_from("<I", data, 80)[0]
        if 84 + 50 * n == len(data):
            rec = np.frombuffer(data, dtype=np.dtype([("n", "<f4", 3), ("v", "<f4", (3, 3)), ("a", "<u2")]),
                                count=n, offset=84)
            V = rec["v"].reshape(-1, 3).astype(float)
            return V, np.arange(len(V)).reshape(-1, 3), None
    pts = [[float(x) for x in ln.split()[1:4]] for ln in data.decode("latin-1").splitlines()
           if ln.strip().lower().startswith("vertex")]
    V = np.array(pts, float).reshape(-1, 3)
    return V, np.arange(len(V) - len(V) % 3).reshape(-1, 3), None


def _read_mtl(path):
    """an OBJ's .mtl: each material's colour (Kd x d), or the average of its picture (map_Kd) times Kd."""
    mats, cur = {}, None
    try:
        lines = open(path, encoding="latin-1").read().splitlines()
    except OSError:
        return mats
    for ln in lines:
        w = ln.split()
        if not w:
            continue
        key = w[0].lower()
        if key == "newmtl":
            cur = " ".join(w[1:])
            mats[cur] = [1.0, 1.0, 1.0, 1.0]
        elif cur is None:
            continue
        elif key == "kd" and len(w) >= 4:
            mats[cur][:3] = [float(x) for x in w[1:4]]
        elif key == "d" and len(w) >= 2:
            mats[cur][3] = float(w[1])
        elif key == "tr" and len(w) >= 2:
            mats[cur][3] = 1.0 - float(w[1])
        elif key == "map_kd" and len(w) >= 2:
            cells = image_cells(os.path.join(os.path.dirname(path), w[-1]))
            if cells is not None:
                avg = cells.reshape(-1, 4).mean(0)
                mats[cur] = [mats[cur][k] * avg[k] for k in range(3)] + [mats[cur][3]]
    return mats


def _read_obj(path):
    V, VC, T, TC, mats, col = [], [], [], [], {}, [1.0, 1.0, 1.0, 1.0]
    for ln in open(path, encoding="latin-1").read().splitlines():
        w = ln.split()
        if not w:
            continue
        if w[0] == "v":
            V.append([float(x) for x in w[1:4]])
            VC.append([float(x) for x in w[4:7]] if len(w) >= 7 else None)
        elif w[0] == "f":
            ids = [int(x.split("/")[0]) for x in w[1:]]
            ids = [i - 1 if i > 0 else len(V) + i for i in ids]
            for k in range(1, len(ids) - 1):
                T.append((ids[0], ids[k], ids[k + 1]))
                TC.append(col)
        elif w[0] == "mtllib":
            mats.update(_read_mtl(os.path.join(os.path.dirname(path), " ".join(w[1:]))))
        elif w[0] == "usemtl":
            col = mats.get(" ".join(w[1:]), [1.0, 1.0, 1.0, 1.0])
    V, TC = np.array(V, float).reshape(-1, 3), np.array(TC, float).reshape(-1, 4)
    T = np.array(T, int).reshape(-1, 3)
    if len(VC) and all(c is not None for c in VC):
        TC[:, :3] *= np.array(VC, float)[T].mean(1)
    return V, T, TC


_PLY_TYPES = {"char": "i1", "int8": "i1", "uchar": "u1", "uint8": "u1", "short": "i2", "int16": "i2",
              "ushort": "u2", "uint16": "u2", "int": "i4", "int32": "i4", "uint": "u4", "uint32": "u4",
              "float": "f4", "float32": "f4", "double": "f8", "float64": "f8"}


def _read_ply(path):
    data = open(path, "rb").read()
    end = data.index(b"end_header") + len(b"end_header")
    end = data.index(b"\n", end) + 1
    fmt, elements = "ascii", []
    for ln in data[:end].decode("latin-1").splitlines():
        w = ln.split()
        if not w:
            continue
        if w[0] == "format":
            fmt = w[1]
        elif w[0] == "element":
            elements.append((w[1], int(w[2]), []))
        elif w[0] == "property" and elements:
            elements[-1][2].append(("list", w[2], w[3], w[4]) if w[1] == "list" else (w[1], w[2]))
    bo = ">" if fmt == "binary_big_endian" else "<"
    out, pos = {}, end
    words = data[end:].decode("latin-1").split() if fmt == "ascii" else None
    wi = 0
    for name, count, props in elements:
        rows = []
        for _ in range(count):
            row = []
            for p in props:
                if p[0] == "list":
                    if words is not None:
                        n = int(words[wi]); wi += 1
                        row.append([float(x) for x in words[wi:wi + n]]); wi += n
                    else:
                        ct, it = np.dtype(bo + _PLY_TYPES[p[1]]), np.dtype(bo + _PLY_TYPES[p[2]])
                        n = int(np.frombuffer(data, ct, 1, pos)[0]); pos += ct.itemsize
                        row.append(np.frombuffer(data, it, n, pos).tolist()); pos += n * it.itemsize
                else:
                    if words is not None:
                        row.append(float(words[wi])); wi += 1
                    else:
                        dt = np.dtype(bo + _PLY_TYPES[p[0]])
                        row.append(float(np.frombuffer(data, dt, 1, pos)[0])); pos += dt.itemsize
            rows.append(row)
        out[name] = ([p[-1] for p in props], rows)
    names, rows = out["vertex"]
    A = np.array(rows, float).reshape(-1, len(names))
    V = A[:, [names.index(k) for k in ("x", "y", "z")]]
    T = []
    if "face" in out:
        fn, frows = out["face"]
        li = next(i for i, k in enumerate(fn) if k in ("vertex_indices", "vertex_index"))
        for r in frows:
            ids = [int(i) for i in r[li]]
            T += [(ids[0], ids[k], ids[k + 1]) for k in range(1, len(ids) - 1)]
    T = np.array(T, int).reshape(-1, 3)
    TC = None
    if all(k in names for k in ("red", "green", "blue")):
        C = A[:, [names.index(k) for k in ("red", "green", "blue")]]
        C = C / 255.0 if C.max() > 1.0 else C
        TC = np.ones((len(T), 4))
        TC[:, :3] = C[T].mean(1)
    return V, T, TC


def _gltf_matrix(node):
    if "matrix" in node:
        return np.array(node["matrix"], float).reshape(4, 4).T
    x, y, z, w = node.get("rotation", [0, 0, 0, 1])
    Rq = np.array([[1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
                   [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
                   [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])
    M = np.eye(4)
    M[:3, :3] = Rq * np.array(node.get("scale", [1, 1, 1]), float)
    M[:3, 3] = node.get("translation", [0, 0, 0])
    return M


def _read_gltf(path):
    import base64
    raw = open(path, "rb").read()
    bin_chunk = None
    if raw[:4] == b"glTF":
        pos, doc = 12, None
        while pos + 8 <= len(raw):
            n, kind = struct.unpack_from("<I4s", raw, pos)
            chunk = raw[pos + 8:pos + 8 + n]
            if kind == b"JSON":
                doc = json.loads(chunk.decode("utf-8"))
            elif kind == b"BIN\x00":
                bin_chunk = chunk
            pos += 8 + n
    else:
        doc = json.loads(raw.decode("utf-8"))
    buffers = []
    for b in doc.get("buffers", []):
        uri = b.get("uri")
        if uri is None:
            buffers.append(bin_chunk)
        elif uri.startswith("data:"):
            buffers.append(base64.b64decode(uri.split(",", 1)[1]))
        else:
            from urllib.parse import unquote
            buffers.append(open(os.path.join(os.path.dirname(path), unquote(uri)), "rb").read())
    comp = {5120: "i1", 5121: "u1", 5122: "i2", 5123: "u2", 5125: "u4", 5126: "f4"}
    width = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4}

    def accessor(i):
        a = doc["accessors"][i]
        bv = doc["bufferViews"][a["bufferView"]]
        dt, k = np.dtype("<" + comp[a["componentType"]]), width[a["type"]]
        start = bv.get("byteOffset", 0) + a.get("byteOffset", 0)
        stride = bv.get("byteStride", dt.itemsize * k)
        buf = buffers[bv["buffer"]]
        out = np.empty((a["count"], k), float)
        for r in range(a["count"]):
            out[r] = np.frombuffer(buf, dt, k, start + r * stride)
        return out

    mats = doc.get("materials", [])
    Vs, Ts, Cs, base = [], [], [], 0

    def visit(ni, M):
        nonlocal base
        node = doc["nodes"][ni]
        M = M @ _gltf_matrix(node)
        if "mesh" in node:
            for prim in doc["meshes"][node["mesh"]].get("primitives", []):
                if prim.get("mode", 4) != 4 or "POSITION" not in prim.get("attributes", {}):
                    continue
                P = accessor(prim["attributes"]["POSITION"])
                P = (M[:3, :3] @ P.T).T + M[:3, 3]
                T = (accessor(prim["indices"])[:, 0].astype(int) if "indices" in prim
                     else np.arange(len(P))).reshape(-1, 3)
                c = [1.0, 1.0, 1.0, 1.0]
                if "material" in prim:
                    c = list(mats[prim["material"]].get("pbrMetallicRoughness", {}).get("baseColorFactor", c))
                TC = np.tile(np.array(c, float), (len(T), 1))
                if "COLOR_0" in prim["attributes"]:
                    VC = accessor(prim["attributes"]["COLOR_0"])
                    TC[:, :3] *= VC[:, :3][T].mean(1) / (255.0 if VC.max() > 1.0 else 1.0)
                Vs.append(P); Ts.append(T + base); Cs.append(TC)
                base += len(P)
        for ch in node.get("children", []):
            visit(ch, M)

    scene = doc.get("scenes", [{}])[doc.get("scene", 0)] if doc.get("scenes") else {}
    for ni in scene.get("nodes", range(len(doc.get("nodes", [])))):
        visit(ni, np.eye(4))
    if not Vs:
        return np.zeros((0, 3)), np.zeros((0, 3), int), None
    C = np.vstack(Cs)
    # glTF colours are linear; TriLib hands them to VIRTUE (gamma space) as sRGB
    rgb = np.clip(C[:, :3], 0, 1)
    C[:, :3] = np.where(rgb <= 0.0031308, 12.92 * rgb, 1.055 * rgb ** (1 / 2.4) - 0.055)
    return np.vstack(Vs), np.vstack(Ts), C


def _read_3mf(path):
    import zipfile
    import xml.etree.ElementTree as ET
    with zipfile.ZipFile(path) as z:
        name = next(n for n in z.namelist() if n.lower().endswith(".model"))
        root = ET.fromstring(z.read(name))
    ns = root.tag.split("}")[0] + "}" if root.tag.startswith("{") else ""
    meshes = {}
    for obj in root.iter(ns + "object"):
        m = obj.find(ns + "mesh")
        if m is None:
            continue
        V = np.array([[float(v.get(k)) for k in "xyz"] for v in m.iter(ns + "vertex")], float).reshape(-1, 3)
        T = np.array([[int(t.get(k)) for k in ("v1", "v2", "v3")] for t in m.iter(ns + "triangle")],
                     int).reshape(-1, 3)
        meshes[obj.get("id")] = (V, T)
    Vs, Ts, base = [], [], 0
    items = list(root.iter(ns + "item")) or [None]
    for it in items:
        keys = [it.get("objectid")] if it is not None else list(meshes)
        for k in keys:
            if k not in meshes:
                continue
            V, T = meshes[k]
            tr = it.get("transform") if it is not None else None
            if tr:
                m = np.array([float(x) for x in tr.split()], float).reshape(4, 3)
                V = V @ m[:3] + m[3]
            Vs.append(V); Ts.append(T + base)
            base += len(V)
    if not Vs:
        return np.zeros((0, 3)), np.zeros((0, 3), int), None
    return np.vstack(Vs), np.vstack(Ts), None


MODEL_READERS = {".stl": _read_stl, ".obj": _read_obj, ".ply": _read_ply, ".gltf": _read_gltf,
                 ".glb": _read_gltf, ".3mf": _read_3mf}


def model_mesh(path):
    """a 3D model file's triangles in Unity space as VIRTUE shows them: (vertices, triangles, colour per triangle
    or None), or None when Preview can't read it. VIRTUE's axes: FBX, OBJ, PLY, DAE, glTF and GLB as written
    (+y up); STL and 3MF have +z up, so file (x, y, z) is VIRTUE (x, z, -y). Unity's x is VIRTUE's -x."""
    if path in _model_meshes:
        return _model_meshes[path]
    ext = os.path.splitext(path)[1].lower()
    got = None
    if ext in MODEL_READERS:
        try:
            V, T, TC = MODEL_READERS[ext](path)
            if ext in (".stl", ".3mf"):
                V = np.column_stack([V[:, 0], V[:, 2], -V[:, 1]])   # (a turn: the winding stays)
            V = np.column_stack([-V[:, 0], V[:, 1], V[:, 2]])
            T = T[:, ::-1]                      # (the mirror: the winding flips, as TriLib flips it)
            if ext == ".stl":
                TC = np.tile([0.8, 0.8, 0.8, 1.0], (len(T), 1))    # STL: no colours; VIRTUE draws it light gray
            got = (V, T, TC) if len(V) and len(T) else None
        except Exception as e:   # noqa: BLE001
            print(f"  warning: couldn't read 3D model {os.path.basename(path)!r}: {e}")
            got = None
    _model_meshes[path] = got
    return got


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
            hits = {i for i, p in enumerate(parts) if label in p.tags}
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
        lit, glow, image_rgba, model_tc = False, None, None, False
        g = glow_amount(c.get("glow"))
        if "s" in typ and "t" not in typ and "b" not in typ and "hex" not in typ and g is not None:
            # a glowing spheroid (MakeGlow / MakeGlowField, Hidden/VIRTUE/ModelGlow): soft light facing the
            # camera, the outline its spheroid has on screen
            size = c.get("size", 0)
            size = size if isinstance(size, list) else [size]
            if not (size and all(isinstance(v, (int, float)) for v in size) and max(size) > 0):
                print(f"  warning: skipped glow {name!r}: its size must be more than 0")
                continue
            half = [0.5 * s * size[0]] * 3
            for k in (1, 2):
                if len(size) > k:
                    half[k] = 0.5 * s * size[k]
            M = R @ np.diag(half)
            glow = [("blob", pos, M @ M.T, rgba, 1.0 if g is None else g, True)]
            LV, T, lines, tag_V = np.zeros((0, 3)), [], [], box_vertices([2 * max(half)] * 3)
        elif typ.strip() == "model":
            # a 3D model (MakeModel): the file's triangles, scaled by its size, in ModelLit's light; outlined by
            # its bounding box. Files Preview can't read (FBX, DAE, ...) are drawn as a gray box of its size.
            size = c.get("size", [1, 1, 1])
            size = (size if isinstance(size, list) else [size] * 3)[:3]
            got = model_mesh(str(c.get("model_file", "")))
            if got is None:
                print(f"  warning: 3D model {name or os.path.basename(str(c.get('model_file', '')))!r}: Preview "
                      f"can't draw {os.path.splitext(str(c.get('model_file', '')))[1] or 'this'} files; "
                      "drawn as a gray box of its size")
                LV = box_vertices([v * s for v in size])
                T, model_tc = BLOCK_TRIS, np.tile([0.6, 0.6, 0.6, 1.0], (len(BLOCK_TRIS), 1))
            else:
                V0, T, model_tc = got
                LV = V0 * (np.array(size, float) * s)
            lo_, hi_ = LV.min(0), LV.max(0)
            bb = np.array([[hi_[0] if i & 1 else lo_[0], hi_[1] if i & 2 else lo_[1], hi_[2] if i & 4 else lo_[2]]
                           for i in (0, 1, 3, 2, 4, 5, 7, 6)])
            lines = [bb[[a, b]] for a, b in BOX_EDGES]
            tag_V = LV
        elif typ.strip() == "line":
            rod = line_rod(c, s, name)
            if rod is None:
                continue
            LV, T, R, pos, half = rod
            euler, lines, tag_V = [0.0, 0.0, 0.0], [np.array([[0, 0, -half], [0, 0, half]], float)], LV
            # a flat band facing the camera, as Lite draws lines (LineField / ModelLine; GlowLine's band of
            # light when glowing; g -1: a plain line, solid colour), at least a pixel wide
            a, b = (to_unity(p, s) for p in (c["start"], c["end"]))
            th = c.get("thickness", -1.0)
            glow = [("seg", a, b, th * s if th >= 0 else TRACK_WIDTH, rgba, -1.0 if g is None else g)]
            T = []
        elif "hex" in typ:
            vs = c.get("vertices")
            if not (isinstance(vs, list) and len(vs) == 8 and all(isinstance(v, list) and len(v) == 3 for v in vs)):
                print(f"  warning: skipped hexahedron {name!r}: needs 8 [x, y, z] vertices")
                continue
            LV = np.array([(-v[0] * s, v[1] * s, v[2] * s) for v in vs], float)
            if c.get("image"):
                lines, tag_V = [LV[[a, b]] for a, b in IMAGE_EDGES], LV[:4]
                LV, T, image_rgba = image_mosaic(LV[:4], c["image"], rgba)
            elif c.get("triangle"):
                T, lines = TRIANGLE_TRIS, [LV[[a, b]] for a, b in TRIANGLE_EDGES]
            else:
                T, lines = HEXA_TRIS, [LV[[a, b]] for a, b in BOX_EDGES]
            if not c.get("image"):
                tag_V = LV
        elif "t" in typ:
            LV, T, lines = toroid_local(c, s)
            tag_V = LV
        elif "b" in typ:
            LV = box_vertices([v * s for v in c.get("size", [1, 1, 1])])
            T, lines, tag_V = BLOCK_TRIS, [LV[[a, b]] for a, b in BOX_EDGES], LV
        elif "s" in typ:
            size = np.broadcast_to(np.array(c.get("size", [1, 1, 1]), float).ravel()[:3], (3,)) * s   # (one number: round)
            LV, T, lit = SPHERE_V * size, SPHERE_T, True
            lines = [circle(ax) * size for ax in ((1, 0, 0), (0, 1, 0), (0, 0, 1))]
            tag_V = box_vertices(size)                          # the hidden supporting block
        else:
            continue
        part = Mesh((R @ LV.T).T + pos if len(LV) else LV, T, rgba, lit, rq, name)
        if image_rgba is not None:
            part.tri_rgba = image_rgba
        if model_tc is not False:
            part.model_lit, part.tri_rgba = True, model_tc
        elif c.get("accept_light") is True and glow is None and image_rgba is None and len(rgba) > 3 and rgba[3] >= OPAQUE_ALPHA:
            part.model_lit = True                               # accept_light: lit as a 3D model is
        if glow is not None:
            part.glow = glow
            part.center = np.asarray(pos, float) if glow[0][0] == "blob" else (glow[0][1] + glow[0][2]) / 2
        part.lines = [(R @ l.T).T + pos for l in lines]
        part.file_pos, part.group = file_pos, str(c.get("group", "") or "").strip()
        part.tags = {str(t).strip().lower() for t in (c.get("tags") or []) if str(t).strip()}
        if part.group:
            part.tags.add(part.group.lower())
        # (glowing spheroids get no tag: MakeGlow / MakeGlowField make none; nor parts marked no_tag)
        if name and len(tag_V) and not c.get("no_tag") and not (glow is not None and glow[0][0] == "blob"):
            # CreateNameTag: at its name_position, or the corner of its world bounds (stepped up and right);
            # the line to its surface's nearest point (here its nearest vertex)
            offset = c.get("name_position")
            lo_, hi_ = tag_V.min(0), tag_V.max(0)
            box_ = np.array([[hi_[0] if i & 1 else lo_[0], hi_[1] if i & 2 else lo_[1], hi_[2] if i & 4 else lo_[2]]
                             for i in range(8)])
            corner = ((R @ box_.T).T + pos).max(0)
            W_ = (R @ tag_V.T).T + pos
            if isinstance(offset, list) and len(offset) >= 3:
                at, stepped = np.asarray(pos, float) + to_unity(offset[:3], s), False
            else:
                at, stepped = corner, True
            end = W_[np.argmin(np.linalg.norm(W_ - at, axis=1))]
            part.tag = (at, end, stepped)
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
        self.glows = []      # GlowLayer items: ("blob", centre, S, rgba, g, False) or ("seg", a, b, width, rgba, g)
        self.tags = []       # name tags: (at, end, stepped, name)
        self.unit = 1.0      # metres per file length unit (with the scale)

    def tag_ball(self, o, centre, r):
        """a named object's tag (NameTagLabel.Show): up and right of its bounds' corner (or at its
        name_position, from its middle), its line to its surface (TagBall)."""
        name = o.get("name")
        if not name:
            return
        centre = np.asarray(centre, float)
        off = o.get("name_position")
        if isinstance(off, list) and len(off) >= 3 and all(isinstance(v, (int, float)) for v in off[:3]):
            at, stepped = centre + to_unity(off[:3], self.unit), False
        else:
            at, stepped = centre + r, True
        d = at - centre
        m = float(np.linalg.norm(d))
        self.tags.append((at, centre + d * (r / m) if m > 1e-9 else centre, stepped, str(name)))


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


def _floated(v):
    """numbers in keyframe rows as floats (vformat's spline writer takes floats only)"""
    if isinstance(v, list):
        return [_floated(x) for x in v]
    if isinstance(v, dict):
        return {k: _floated(x) for k, x in v.items()}
    return float(v) if isinstance(v, int) and not isinstance(v, bool) else v


def unkeyed(o):
    """an object with its keyframed values ({"keys": [[t, ...], ...], "interp"}) as the formulas of t they stand
    for (the core's cubic Hermite / linear pieces, holding the end values outside the key range); a keyed
    position or path also sets the object's time to the keys' range (within its own time, if it has one)."""
    import vformat
    if not any(vformat._has_keys(v) for k, v in o.items() if k != "time"):
        return o
    o = dict(o)
    for k, v in list(o.items()):
        if k == "time" or not vformat._has_keys(v):
            continue
        if k in ("position", "path") and isinstance(v, dict) and isinstance(v.get("keys"), list) and v["keys"]:
            ts = [float(r[0]) for r in v["keys"] if isinstance(r, list) and r]
            lo, hi = min(ts), max(ts)
            t = o.get("time")
            if isinstance(t, list) and len(t) == 2:
                lo, hi = max(lo, float(t[0])), min(hi, float(t[1]))
            elif isinstance(t, (int, float)) and not isinstance(t, bool):
                lo = max(lo, float(t))
            o["time"] = [lo, hi]
        w = vformat._keys_as_text(_floated(v))
        if k == "path" and isinstance(w, list) and len(w) == 3:
            w = dict(zip("xyz", w))
        o[k] = w
    return o


def build_event(header, ev, time=None):
    """the event's objects (the header's object lists are drawn with every event), as they stand at `time` (in
    the file's time unit; None: fully played -- objects with one time are shown, ones with a [start, end] range
    are over, tracks are whole and particles aren't drawn)."""
    # (an event's own units and scale, over the file's, apply to its own objects)
    u = ev.get("units") or header.get("units") or {}
    units = length_m(u.get("length"), "mm")
    ang = u.get("angle", "deg")
    scale = ev.get("scale", header.get("scale", 1.0))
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
                out += [unkeyed(with_defaults(m, D.get(kind))) for m in expand(o, collections, ang, f"{kind} {j}")]
            except KeyError as e:
                raise SystemExit(f"{kind} {j}: no collection named {e.args[0]!r} in header.collections")
        return out

    def shown(o):
        t = o.get("time", 0.0)
        if isinstance(t, list):                                   # [start, end]: only during that range
            return time is not None and t[0] <= time <= t[1]
        return time is None or t <= time                         # a number: appears then and stays
    out = EventScene()
    out.unit = tot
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

    def glow_of(o, label):
        """an object's glow g (a formula taken at t_now), or None for none"""
        v = o.get("glow")
        if isinstance(v, str):
            v = num(o, v, f"{label}, glow")
        return glow_amount(v)

    for k, h in enumerate(objs("hits")):
        if shown(h):
            hit = (to_unity(num(h, h["position"], f"hit {k}, position"), tot),
                   num(h, h.get("size", 0.0), f"hit {k}, size") * tot / 2,
                   colour(h, [1, 1, 1, 1], f"hit {k}, color"), h.get("accept_light") is True)
            g = glow_of(h, f"hit {k}")
            if len(hit[2]) < 4 or hit[2][3] > 0.002:
                out.tag_ball(h, hit[0], hit[1])
            if g is None:
                out.hits.append(hit)
            elif hit[1] > 0:                                     # a still glow sprite (EventGlow)
                out.glows.append(("blob", hit[0], np.eye(3) * hit[1] ** 2, hit[2], g, False))
    for k, b in enumerate(objs("blocks")):
        if shown(b):
            R = file_rotation(to_deg(num(b, b.get("rotation", [0, 0, 0]), f"block {k}, rotation"), ang))
            size = np.array(num(b, b.get("size", [1, 1, 1]), f"block {k}, size"), float) * tot
            V = (R @ (CUBE_V * size).T).T + to_unity(num(b, b.get("position", [0, 0, 0]), f"block {k}, position"), tot)
            out.meshes.append(Mesh(V, CUBE_T, colour(b, [0.5, 0.5, 0.5, 0.5], f"block {k}, color"), True, EVENT_QUEUE))
    for k, x in enumerate(objs("hexahedrons")):
        vs = x.get("vertices")
        cs = x.get("corners")                                # (corners that change: 24 values, taken at t_now)
        if vs is None and isinstance(cs, list) and len(cs) == 24:
            vs = [cs[i:i + 3] for i in range(0, 24, 3)]
        if shown(x) and isinstance(vs, list) and len(vs) == 8:
            vs = num(x, vs, f"hexahedron {k}, vertices")
            R = file_rotation(to_deg(num(x, x.get("rotation", [0, 0, 0]), f"hexahedron {k}, rotation"), ang))
            LV = np.array([(-v[0] * tot, v[1] * tot, v[2] * tot) for v in vs], float)
            V = (R @ LV.T).T + to_unity(num(x, x.get("position", [0, 0, 0]), f"hexahedron {k}, position"), tot)
            if x.get("image"):
                IV, IT, IC = image_mosaic(V[:4], x["image"], colour(x, [1, 1, 1, 1], f"hexahedron {k}, color"))
                m = Mesh(IV, IT, colour(x, [1, 1, 1, 1], f"hexahedron {k}, color"), False, EVENT_QUEUE)
                m.tri_rgba = IC
                out.meshes.append(m)
                continue
            m = Mesh(V, TRIANGLE_TRIS if x.get("triangle") else HEXA_TRIS,
                     colour(x, [0.5, 0.5, 0.5, 0.5], f"hexahedron {k}, color"), False, EVENT_QUEUE)
            m.model_lit = x.get("accept_light") is True and m.rgba[3] >= OPAQUE_ALPHA   # accept_light
            out.meshes.append(m)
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
        gk = glow_of(t, f"track {k}")
        piece = (lambda A, B, w=width, c=rgba: out.segments.append((A, B, w, c))) if gk is None else \
            (lambda A, B, w=width, c=rgba, g=gk: out.glows.append(("seg", A, B, w, c, g)))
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
                    piece(prev, w)
                prev = w
            continue
        hx = Helix(t, units, ang, escale, c_light)
        ts_, te = track_steps(t1 - t0, seg)
        A, E = hx.pos(ts_), hx.pos(te)
        gone = outside(t.get("boundary"), units, E)
        stop = int(np.argmax(gone)) if gone.any() else len(E)
        for i in range(stop):
            if upto(te[i] + t0):
                piece(A[i] * scale, E[i] * scale)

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
        seg = (to_unity(P[0], tot), to_unity(P[1], tot), width, colour(ln, [1, 1, 1, 1], f"line {k}, color"))
        if ln.get("name"):                                       # (its tag by its bounds' corner, to its middle)
            out.tags.append((np.maximum(seg[0], seg[1]) + width / 2, (seg[0] + seg[1]) / 2, True, str(ln["name"])))
        gk = glow_of(ln, f"line {k}")
        if gk is None:
            out.segments.append(seg)
        else:
            out.glows.append(("seg",) + seg + (gk,))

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
            rgba = list(parse_color(col, [1, 1, 1, 1]))
            rgba += [1.0] * (4 - len(rgba))                       # [r, g, b]: opaque
            gv = b.get("glow")
            g = glow_amount(compile_formula(gv, names, f"particle {k}, glow")(tt) if isinstance(gv, str) else gv)
            if size > 0 and (len(rgba) < 4 or rgba[3] > 0.002):
                out.tag_ball(b, U * scale, size / 2)
            if g is not None:                                     # a glow sprite (EventGlow), size across
                if size > 0:
                    out.glows.append(("blob", U * scale, np.eye(3) * (size / 2) ** 2, rgba, g, False))
                continue
            if rgba[3] < 0.002:
                continue
            out.meshes.append(Mesh(SPHERE_V * size + U * scale, SPHERE_T, rgba, True, EVENT_QUEUE))

    # the event's still parts ("model_components": static objects carried by the event, e.g. orbits drawn as
    # lines), built as the model's are, in the event's units and scale, shown with the event
    hu = header.get("units") or {}
    for comps, mh in (([c for c in header.get("model_components") or [] if "time" not in c or shown(c)],
                       {"units": {"length": hu.get("length", "mm"), "angle": hu.get("angle", "deg")},
                        "scale": header.get("scale", 1.0)}),
                      ([c for c in ev.get("model_components") or [] if "time" not in c or shown(c)],
                       {"units": {"length": u.get("length", "mm"), "angle": ang}, "scale": scale})):
        if not comps:
            continue
        for p in build_model({"header": mh, "components": comps}):
            if p.tag is not None:
                out.tags.append(p.tag + (p.name,))
            if p.glow is not None:
                out.glows += list(p.glow)
            elif len(p.T):
                p.queue = EVENT_QUEUE
                out.meshes.append(p)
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
    if mesh.model_lit:
        nw = n[idx] @ cam.R.T
        nw = nw / np.maximum(np.linalg.norm(nw, axis=1, keepdims=True), 1e-12)
        f = np.full(len(idx), MODEL_AMBIENT)
        for L, inten in LIGHTS:
            f += MODEL_DIRECT * inten * np.maximum(0.0, nw @ L)
        base = mesh.tri_rgba[idx] * mesh.rgba if mesh.tri_rgba is not None else np.tile(mesh.rgba, (len(idx), 1))
        col = base.copy()
        col[:, :3] = np.clip(base[:, :3] * f[:, None], 0, 1)
    elif mesh.tri_rgba is not None:
        col = mesh.tri_rgba[idx]
    else:
        col = shade(mesh.rgba, normals) if normals is not None else np.tile(mesh.rgba, (len(idx), 1))
    return [polys[k] for k in idx], col


def line_ends(cam, a, b, width, min_px=MIN_LINE_PX):
    """a LineRenderer segment on screen: its ends and half widths in pixels (pa, pb, wa, wb), or None."""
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
    if math.hypot(*(pb - pa)) < 1e-9:
        return None
    return pa, pb, max(width * cam.px_per_m(A[2]), min_px) / 2, max(width * cam.px_per_m(B[2]), min_px) / 2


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
    # (accept_light, opaque: ModelLit's light, its own 0.4 and 0.6 of the scene's)
    lit = np.array([len(h) > 3 and h[3] for h in hits], bool)[ok] & (rgba[:, 3] >= OPAQUE_ALPHA)
    if lit.any():
        g = np.full(len(P), MODEL_AMBIENT)
        for L, inten in LIGHTS:
            g += MODEL_DIRECT * inten * np.interp(view @ L, SPHERE_CS, SPHERE_TABLE)
        f = np.where(lit, g, f)
    rgba[:, :3] = np.clip(rgba[:, :3] * f[:, None], 0, 1)
    a = 2 * math.pi * np.arange(n) / n
    ring = np.column_stack([np.cos(a), np.sin(a)])
    polys = xy[:, None, :] + rp[:, None, None] * ring[None]
    on = (polys[:, :, 0].max(1) >= 0) & (polys[:, :, 0].min(1) <= cam.W) & \
         (polys[:, :, 1].max(1) >= 0) & (polys[:, :, 1].min(1) <= cam.H)
    dist = (C[:, 2] if cam.ortho else np.linalg.norm(P - cam.pos, axis=1))
    return [(dist[k], polys[k], rgba[k]) for k in np.flatnonzero(on)]


# ----------------------------------------------------------------------------------------------------------
# Glows (Hidden/VIRTUE/ModelGlow, EventGlow and GlowLine): soft light drawn into a picture of its own, each
# glow over what is already there (Blend One OneMinusSrcAlpha), the picture then laid over the drawing
# ----------------------------------------------------------------------------------------------------------
def _smoothstep(e0, e1, x):
    t = np.clip((x - e0) / np.maximum(e1 - e0, 1e-12), 0.0, 1.0)
    return t * t * (3.0 - 2.0 * t)


def glow_profile(r, g, fw):
    """the glow shaders' profile at r from the middle (1 at the edge): a crisp disc at g = 0, (1 - r^2)^2 at 1;
    fw: how fast r changes per screen pixel (the edge's width at g = 0)."""
    if g < 0.0:                                         # a plain line (ModelLine / LineField): solid colour
        return np.ones_like(r)
    f = np.clip(1.0 - r * r, 0.0, 1.0)
    ff = f * f
    if g >= 1.0:
        return ff
    w = np.maximum(0.3 * g, 1.5 * fw)
    sharp = 1.0 - _smoothstep(1.0 - w, 1.0, r)
    return sharp + (ff - sharp) * g


class GlowLayer:
    """premultiplied RGBA picture (ss pixels per output pixel, y up) that glows are drawn into."""

    def __init__(self, W, H, ss):
        self.W, self.H, self.ss = W, H, ss
        self.img = np.zeros((H * ss, W * ss, 4), np.float32)
        self.used = False

    def _over(self, x0, x1, y0, y1, a, rgb):
        if not np.any(a > 0.0002):
            return
        a = np.where(a > 0.0002, a, 0.0).astype(np.float32)
        box = self.img[y0:y1, x0:x1]
        box *= (1.0 - a)[..., None]
        box[..., :3] += a[..., None] * np.asarray(rgb, np.float32)
        box[..., 3] += a
        self.used = True

    def _grid(self, cx, cy, hx, hy):
        """pixel centres (raster pixels) within hx, hy of (cx, cy), cut to the picture, or None."""
        Hs, Ws = self.img.shape[:2]
        x0, x1 = max(0, int(math.floor(cx - hx))), min(Ws, int(math.ceil(cx + hx)) + 1)
        y0, y1 = max(0, int(math.floor(cy - hy))), min(Hs, int(math.ceil(cy + hy)) + 1)
        if x0 >= x1 or y0 >= y1:
            return None
        X, Y = np.meshgrid(np.arange(x0, x1) + 0.5, np.arange(y0, y1) + 0.5)
        return x0, x1, y0, y1, X - cx, Y - cy

    def blob(self, cam, centre, S, rgba, g, model):
        """a glowing spheroid: S = M M^T (M's columns its half-axes, world metres); model glows (ModelGlow)
        and event glows (EventGlow) differ in how they treat ones under a pixel."""
        C = cam.to_cam(centre)
        if not NEAR <= C[2] <= FAR:
            return
        SV = cam.R.T @ np.asarray(S, float) @ cam.R
        a, b, c = SV[0, 0], SV[0, 1], SV[1, 1]
        mid, spread = 0.5 * (a + c), math.sqrt(max(0.25 * (a - c) ** 2 + b * b, 0.0))
        r1, r2 = math.sqrt(max(mid + spread, 0.0)), math.sqrt(max(mid - spread, 0.0))
        if abs(b) > 1e-12 * (a + c):
            e1 = np.array([b, mid + spread - a])
            e1 /= np.linalg.norm(e1)
        else:
            e1 = np.array([1.0, 0.0]) if a >= c else np.array([0.0, 1.0])
        e2 = np.array([-e1[1], e1[0]])
        per = float(cam.px_per_m(C[2]))                 # output pixels per metre there
        alpha = min(max(float(rgba[3]) if len(rgba) > 3 else 1.0, 0.0), 1.0)
        p1, p2 = r1 * per, r2 * per
        if model or abs(r1 - r2) > 1e-9 * max(r1, 1e-30):
            lo = 1.0                                    # a half-axis under a pixel: a pixel, dimmer by the ratio
            if p1 < lo:
                alpha *= p1 / lo
                p1 = lo
            if p2 < lo:
                alpha *= max(p2, 0.0) / lo
                p2 = lo
            alpha *= 1.0 - float(_smoothstep(0.5, 1.0, 2.0 * p1 / self.H))
        else:                                           # a round event glow: under 2 pixels across, 2 and dimmer
            pixels = 2.0 * p1
            if pixels < 2.0:
                alpha *= (pixels / 2.0) ** 2
                p1 = p2 = 1.0
            alpha *= 1.0 - float(_smoothstep(0.5, 1.0, pixels / self.H))
        if alpha < 0.0005:
            return
        ss = self.ss
        cx, cy = cam.to_px(C) * ss
        q1, q2 = p1 * ss, p2 * ss
        hx = math.hypot(q1 * e1[0], q2 * e2[0])
        hy = math.hypot(q1 * e1[1], q2 * e2[1])
        grid = self._grid(cx, cy, hx, hy)
        if grid is None:
            return
        x0, x1, y0, y1, dx, dy = grid
        u = (dx * e1[0] + dy * e1[1]) / q1
        v = (dx * e2[0] + dy * e2[1]) / q2
        r = np.sqrt(u * u + v * v)
        rs = np.maximum(r, 1e-9)
        gx = (u * e1[0] / q1 + v * e2[0] / q2) / rs
        gy = (u * e1[1] / q1 + v * e2[1] / q2) / rs
        prof = np.where(r < 1.0, glow_profile(r, g, (np.abs(gx) + np.abs(gy)) * ss), 0.0)
        self._over(x0, x1, y0, y1, alpha * prof, np.clip(rgba[:3], 0, 1))

    def band(self, cam, a, b, width, rgba, g):
        """a glowing line or track piece (GlowLine): the profile across its width, the same all along it."""
        e = line_ends(cam, a, b, width, 0.0)
        if e is None:
            return
        # (Lite has no least width: a band under a pixel lights about its width's share of the pixels it
        # crosses. Drawn here a pixel wide and dimmer by that share, the same light, without the speckle.)
        share = 0.5 * (min(1.0, 2.0 * e[2]) + min(1.0, 2.0 * e[3]))
        ss = self.ss
        pa, pb = e[0] * ss, e[1] * ss
        wa, wb = max(e[2], 0.5) * ss, max(e[3], 0.5) * ss
        d = pb - pa
        L = math.hypot(*d)
        t_ = d / L
        n_ = np.array([-t_[1], t_[0]])
        hw = max(wa, wb)
        lo, hi = np.minimum(pa, pb) - hw, np.maximum(pa, pb) + hw
        grid = self._grid((lo[0] + hi[0]) / 2, (lo[1] + hi[1]) / 2, (hi[0] - lo[0]) / 2, (hi[1] - lo[1]) / 2)
        if grid is None:
            return
        x0, x1, y0, y1, dx, dy = grid
        cx, cy = (lo[0] + hi[0]) / 2 - pa[0], (lo[1] + hi[1]) / 2 - pa[1]
        px, py = dx + cx, dy + cy
        s_ = (px * t_[0] + py * t_[1]) / L
        w_ = wa + (wb - wa) * np.clip(s_, 0.0, 1.0)
        across = np.abs(px * n_[0] + py * n_[1]) / np.maximum(w_, 1e-9)
        inside = (s_ >= 0.0) & (s_ <= 1.0) & (across < 1.0)
        fw = (abs(n_[0]) + abs(n_[1])) * ss / np.maximum(w_, 1e-9)
        prof = np.where(inside, glow_profile(across, g, fw), 0.0)
        alpha = min(max(float(rgba[3]) if len(rgba) > 3 else 1.0, 0.0), 1.0) * share
        self._over(x0, x1, y0, y1, alpha * prof, np.clip(rgba[:3], 0, 1))

    def add(self, cam, item):
        if item[0] == "blob":
            self.blob(cam, *item[1:])
        else:
            self.band(cam, *item[1:])

    def draw(self, ax, z):
        """lay the picture over the axes at zorder z (straight alpha, as imshow wants it)."""
        if not self.used:
            return
        img = self.img
        A = np.clip(img[..., 3:4], 0.0, 1.0)
        rgb = np.where(A > 1e-6, img[..., :3] / np.maximum(A, 1e-6), 0.0)
        ax.imshow(np.concatenate([np.clip(rgb, 0, 1), A], -1), extent=(0, self.W, 0, self.H), origin="lower",
                  interpolation="bilinear", zorder=z, aspect="auto")


def paint(ax, cam, items, z0, z1, W, H, ss):
    """draw items in order, each ("poly", polygons, colours) or ("glow", glow item): runs of polygons as one
    collection, runs of glows as one picture, each over the one before (zorders from z0 towards z1)."""
    runs, cur = [], None
    for it in items:
        kind = it[0]
        if cur is None or cur[0] != kind:
            cur = (kind, [])
            runs.append(cur)
        cur[1].append(it)
    step = (z1 - z0) / max(len(runs), 1)
    for k, (kind, its) in enumerate(runs):
        z = z0 + k * step
        if kind == "poly":
            polys = [p for it in its for p in it[1]]
            if polys:
                ax.add_collection(PolyCollection(polys, facecolors=np.vstack([it[2] for it in its]),
                                                 edgecolors="none", linewidths=0, antialiased=True, zorder=z))
        else:
            layer = GlowLayer(W, H, ss)
            for it in its:
                layer.add(cam, it[1])
            layer.draw(ax, z)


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
    # TourTextFit: the box keeps its bottom edge; its top comes down by the body's unused height (room for at
    # least two lines, and below them a margin as wide as the one above the title)
    n = len(wrap(body, BODY_RECT[2] - BODY_RECT[0], BODY_SIZE)) if body.strip() else 0
    needed = (PANEL_RECT[3] - BODY_RECT[3]) + max(n, 2) * BODY_SIZE * LINE_SPACING + (PANEL_RECT[3] - TITLE_RECT[3])
    drop = max(0.0, (PANEL_RECT[3] - PANEL_RECT[1]) - needed)
    x0, y0, x1, y1 = [v * k for v in PANEL_RECT]
    y1 -= drop * k
    ax.add_patch(plt.Rectangle((x0, y0), x1 - x0, y1 - y0, facecolor=PANEL_RGBA, edgecolor="none", zorder=20))
    for text, rect, size, bold in ((title, TITLE_RECT, TITLE_SIZE, True), (body, BODY_RECT, BODY_SIZE, False)):
        r = [rect[0], rect[1] - drop, rect[2], rect[3] - drop]
        draw_text_in_rect(ax, text, [v * k for v in r], size * k, bold, pt_per_px)


# Lite's on-screen labels outside tours (EventLoaderBase.SetHUD), measured from Lite at 1920 x 1080, in
# reference-canvas units from the top left: the title and the event's info text (top left), the event clock
# (top right), and the color bar with its energy range (left).
HUD_FONT = 13.6
HUD_TITLE = (10.0, 21.7)            # x, baseline
HUD_INFO = (10.0, 40.4)
HUD_CLOCK = (7.1, 20.8, 13.1)       # inset from the right, baseline, font
HUD_BAR = (9.2, 76.3, 19.2, 279.0)  # x0, top, x1, bottom
HUD_BAR_LABEL = (26.3, 12.0)        # x, font


def format_clock(t, unit):
    """EventHeaderMath.FormatTime: whole nanoseconds, else two decimals and the unit."""
    unit = (unit or "ns").strip() or "ns"
    if unit == "ns":
        return f"{round(t):.0f} ns"
    return f"{t:.2f} {unit}"


def format_energy(e, unit):
    """EnergyLabels: C#'s "0.0E0" (6.5E0, 9.2E-5) and the unit."""
    if e == 0:
        return f"0.0E0 {unit}"
    k = math.floor(math.log10(abs(e)))
    m = round(e / 10 ** k, 1)
    if abs(m) >= 10:
        m, k = m / 10, k + 1
    return f"{m:.1f}E{k} {unit}"


def draw_hud(ax, W, H, pt_per_px, title, info, clock, bar):
    """bar: (log?, min label, max label) or None."""
    k = max(W / 800.0, H / 600.0)

    def at(x, y):
        return x * k, H - y * k
    for text, (x, y) in ((title, HUD_TITLE), (info, HUD_INFO)):
        if text:
            ax.text(*at(x, y), strip_rich(text).split("\n")[0], color="white", fontproperties=FONT,
                    fontsize=HUD_FONT * k * pt_per_px, ha="left", va="baseline", zorder=21)
    if clock:
        ax.text(W - HUD_CLOCK[0] * k, H - HUD_CLOCK[1] * k, clock, color="white", fontproperties=FONT,
                fontsize=HUD_CLOCK[2] * k * pt_per_px, ha="right", va="baseline", zorder=21)
    if bar is not None:
        log, lo, hi = bar
        x0, top, x1, bottom = HUD_BAR
        n = 64
        for i in range(n):                                       # blue (bottom) to red (top)
            f = (i + 0.5) / n
            ya, yb = bottom - (bottom - top) * i / n, bottom - (bottom - top) * (i + 1) / n
            (ax0, ay0), (ax1, ay1) = at(x0, ya), at(x1, yb)
            ax.add_patch(plt.Rectangle((ax0, ay0), ax1 - ax0, ay1 - ay0, facecolor=(f, 0.0, 1.0 - f),
                                       edgecolor="none", zorder=21))
        ticks = []
        if log:
            for d in range(10):
                for m in range(1, 10):
                    v = math.log10(m) + d
                    if v <= 5.0:
                        ticks.append(v / 5.0)
        else:
            ticks = [i / 10 for i in range(11)]
        for f in ticks:
            y = bottom - (bottom - top) * f
            (tx0, ty), (tx1, _) = at(x1, y), at(x1 + (3.0 if f in (0, 1) else 2.0), y)
            ax.plot([tx0, tx1], [ty, ty], color="white", lw=max(0.5, 0.4 * k * pt_per_px), zorder=21)
        for text, y in ((hi, top), (lo, bottom)):
            ax.text(*at(HUD_BAR_LABEL[0], y), text, color="white", fontproperties=FONT,
                    fontsize=HUD_BAR_LABEL[1] * k * pt_per_px, ha="left", va="center", zorder=21)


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
def render(path, fmt, W, H, cam, parts, visible, lines_on, event, labels, title, body, ssaa, ui="lite", hud=None):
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
    items = []
    for _, _, k in order:
        p = parts[k]
        if p.glow is not None:
            items += [("glow", g) for g in p.glow]
            continue
        P, C = mesh_polygons(cam, p)
        if P:
            items.append(("poly", P, C))
    paint(ax, cam, items, 1.0, 1.9, W, H, ss)

    # queue 3000: highlighted outlines and name tags, back to front
    items = []
    for k in visible:
        p = parts[k]
        if k in lines_on:
            for l in p.lines:
                for a, b in zip(l[:-1], l[1:]):
                    items.append((cam.sort_distance((a + b) / 2), "line", (a, b)))
        # (labels: True, every shown part's tag; in a tour, the set of parts its scene's objects.name_tags lists)
        if p.tag is not None and (k in labels if isinstance(labels, set) else labels):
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
        objs = [(d, "poly", P, C) for d, P, C in objs]
        for g in event.glows:
            objs.append((cam.sort_distance(g[1] if g[0] == "blob" else (g[1] + g[2]) / 2), "glow", g, None))
        objs.sort(key=lambda o: -o[0])
        paint(ax, cam, [o[1:] if o[1] == "poly" else ("glow", o[2]) for o in objs], 4.0, 4.9, W, H, ss)
        if labels is True:                                       # event tags: over everything, back to front
            for at, end, stepped, name in sorted(event.tags, key=lambda t: -cam.sort_distance(t[0])):
                draw_tag(ax, cam, at, end, stepped, name, pt_per_px, 5)

    if hud is not None:
        draw_hud(ax, W, H, pt_per_px, *hud)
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


# Name tags (NameTagBatch / NameTagLayout): a dark rounded bubble with a thin light border and the name in it,
# white, always facing the camera and the same size on screen (its line height a share of its distance), with
# a line to the object. Without a name_position it sits up and to the right of the object's bounds' corner.
TAG_HEIGHT = 0.024                          # line height per unit of distance
TAG_LINE = 0.06                             # the line's width, in line heights
TAG_PAD_X, TAG_PAD_Y, TAG_BORDER, TAG_CORNER = 0.32, 0.14, 0.06, 0.30
TAG_FILL = (0.05, 0.07, 0.10, 0.80)
TAG_EDGE = (0.86, 0.89, 0.93, 0.95)
TAG_DESCENT = 0.19                          # the line's part below the baseline, in line heights


def draw_tag(ax, cam, at, end, stepped, name, pt_per_px, z):
    """one name tag: at, its bubble's bottom middle (or the bounds' corner it steps up and right from), end, the
    object's point its line goes to (world)."""
    from matplotlib.patches import FancyBboxPatch
    lines = (name or "").split("\n")
    n = len(lines)
    L = max(float(np.linalg.norm(np.asarray(at, float) - cam.pos)), 2 * NEAR) * TAG_HEIGHT   # line height, m
    at = np.asarray(at, float)
    if stepped:
        at = at + np.array([0.4, 0.6, 0.0]) * (n + 2 * TAG_PAD_Y + 2 * TAG_BORDER) * L
    c = cam.to_cam(at)
    if not NEAR <= c[2] <= FAR:
        return
    q = line_quad(cam, end, at, TAG_LINE * L)
    if q is not None:
        ax.add_patch(plt.Polygon(q, closed=True, facecolor=TAG_EDGE, edgecolor="none", zorder=z))
    p = cam.to_px(c)
    Lp = L * float(cam.px_per_m(c[2]))                         # line height, pixels
    if Lp < 2 or not (-cam.W < p[0] < 2 * cam.W and -cam.H < p[1] < 2 * cam.H):
        return
    em = Lp / LINE_SPACING
    tw = max(text_width(s, em) for s in lines) if any(s.strip() for s in lines) else Lp
    bw = TAG_BORDER * Lp
    x0, x1 = p[0] - tw / 2 - TAG_PAD_X * Lp, p[0] + tw / 2 + TAG_PAD_X * Lp
    y0 = p[1] + bw
    y1 = y0 + (n + 2 * TAG_PAD_Y) * Lp
    r = min(TAG_CORNER * Lp, 0.5 * (y1 - y0), 0.5 * (x1 - x0))
    h = bw / 2                                                  # (the border drawn on the path: half out)
    ax.add_patch(FancyBboxPatch((x0 - h, y0 - h), x1 - x0 + 2 * h, y1 - y0 + 2 * h,
                                boxstyle=f"round,pad=0,rounding_size={r + h}", facecolor=TAG_FILL,
                                edgecolor=TAG_EDGE, linewidth=bw * pt_per_px, zorder=z + 0.01))
    for k, s in enumerate(lines):
        base = y0 + TAG_PAD_Y * Lp + TAG_DESCENT * Lp + (n - 1 - k) * Lp
        ax.text(p[0], base, s, color="white", fontproperties=FONT, fontsize=em * pt_per_px, ha="center",
                va="baseline", zorder=z + 0.02, clip_on=True)


def draw_name_tag(ax, cam, part, pt_per_px):
    at, end, stepped = part.tag
    draw_tag(ax, cam, at, end, stepped, part.name, pt_per_px, 3)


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


FILE_KINDS = (".vworld.json", ".vtour.json", ".vscene.json")


def load_file(path, side):
    """a file as the internal layout Preview draws: side "model", "events" or "tour". 4.0.0 worlds and tours
    (*.vworld.json, *.vtour.json) are translated as VIRTUE translates them (vformat.py, a port of the core's
    SceneFormat); other files are read as already in the internal layout."""
    if not path.lower().endswith(FILE_KINDS):
        return load_json(path, side)
    import vformat
    try:
        root = vformat.read_json(path)
        full = os.path.abspath(path)
        if side == "tour":
            out = vformat.to_old_tour(root, full)
        elif side == "model":
            out = vformat.to_old_model(root, full, vformat.read_include)
        else:
            out = vformat.to_old_events(root, full, vformat.read_include)
    except (OSError, ValueError) as e:                           # (vformat.FormatError is a ValueError)
        raise SystemExit(f"could not read {path}: {e}")
    for w in vformat.warnings:
        print(f"  warning: {w}")
    del vformat.warnings[:]
    return out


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
    ap.add_argument("--tour", help="tour (*.vtour.json): one image per scene, with the world it includes (none: "
                                   "VIRTUE's default view of --world, or --model/--events)")
    ap.add_argument("--world", help="without a tour: a world (*.vworld.json), its static and animated objects "
                                    "both drawn, as VIRTUE opens it")
    ap.add_argument("--model", help="without a tour: the file whose static objects are drawn (none: none)")
    ap.add_argument("--events", help="without a tour: the file whose animated objects are drawn (none: none)")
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
    ap.add_argument("--labels", action="store_true", help="show name tags (VIRTUE's 'Show Nametags'; a tour shows those its scenes list in objects.name_tags instead)")
    ap.add_argument("--wireframe", action="store_true",
                    help="without a tour: show every part's outline (VIRTUE's 'Show Wireframe')")
    ap.add_argument("--no-text", action="store_true", help="leave out the tour text box")
    ap.add_argument("--no-hud", action="store_true",
                    help="without a tour: leave out Lite's on-screen labels (title and event text, clock, color "
                         "bar)")
    ap.add_argument("--ui", default="lite", choices=["lite", "mobile"],
                    help="tour overlay: lite (text box at the bottom left, default) or mobile (the tour menu with "
                         "its text panel, buttons and logo, as on a phone with the menu up)")
    ap.add_argument("--ssaa", type=int, default=2, help="supersampling factor for raster images (default 2)")
    a = ap.parse_args()

    fmt = a.format.lower().lstrip(".")
    fmt = "jpg" if fmt == "jpeg" else fmt
    W = int(a.width)
    H = max(1, int(round(W / parse_aspect(a.aspect))))

    tour = load_file(a.tour, "tour") if a.tour else None
    model_path, events_path = a.model, a.events
    if a.world:
        if a.model or a.events:
            ap.error("--world draws both sides of one world; leave out --model/--events")
        model_path = events_path = a.world
    if tour is not None:
        # as in VIRTUE, a tour brings its own model and events (TourMaker.LoadTourCoroutine)
        if a.model or a.events or a.world:
            ap.error("--world/--model/--events are only used without --tour; a tour uses the files it includes")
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

    model = load_file(model_path, "model") if model_path else None
    model_header = (model or {}).get("header") or {}
    parts = build_model(model) if model else []
    del model
    events = load_file(events_path, "events") if events_path else None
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
        base = os.path.basename(model_path or events_path or "view")
        base = next((base[:-len(k)] for k in FILE_KINDS if base.lower().endswith(k)), os.path.splitext(base)[0])
        name = slug(base) or "view"
        path = os.path.join(a.out, f"{name}.{ext}")
        hud = None
        if not a.no_hud:
            ev = ev_list[a.event] if events is not None and 0 <= a.event < len(ev_list) else None
            title = (ev_header.get("title") if ev is not None else None) or model_header.get("title") or ""
            info = (ev or {}).get("info_text") or ""
            clock = ""
            pb = {**(ev_header.get("playback") or {}), **((ev or {}).get("playback") or {})}
            if ev is not None and a.time is not None and pb.get("show_time", True) is not False:
                clock = format_clock(a.time, (ev_header.get("units") or {}).get("time"))
            bar = None
            cb = str(ev_header.get("color_bar") or "").lower() if ev is not None else ""
            es = (ev or {}).get("energy_scale")
            if ("log" in cb or "lin" in cb) and isinstance(es, list) and len(es) == 2:
                eu = str((ev_header.get("units") or {}).get("energy", "GeV"))
                bar = ("log" in cb, format_energy(es[0], eu), format_energy(es[1], eu))
            hud = (title or "", info, clock, bar)
        render(path, fmt, W, H, cam, parts, vis, set(vis) if a.wireframe else set(),
               event_scene(a.event), a.labels, "", "", a.ssaa, hud=hud)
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
        listed = refs if isinstance(refs, list) else [refs]                # ("all" alone or in a list, as "*" gives)
        if any(isinstance(r, str) and r.strip().lower() == "all" for r in listed) and \
                not any(p.group.lower() == "all" for p in parts):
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
        # (tours: name tags of the shown parts the scene lists in objects.name_tags, whatever --labels says;
        # the event's tags aren't drawn in tours)
        tags_on = scene_parts(ms.get("tags_active"), k) & set(vis) if ms.get("tags_active") is not None else set()
        evi = (sc.get("event") or {}).get("index", -1)
        evi = int(round(evi)) if isinstance(evi, (int, float)) and not isinstance(evi, bool) else -1
        if evi not in cache:
            cache = {evi: event_scene(evi)}
        text = sc.get("text") or {}
        title, body = text.get("title", ""), text.get("body", "")
        path = os.path.join(a.out, f"scene_{k:02d}_{slug(text.get('title', ''))}".rstrip("_") + f".{ext}")
        render(path, fmt, W, H, cam, parts, vis, lines_on, cache[evi], tags_on, title, body, a.ssaa,
               "none" if a.no_text else a.ui)
        print(f"wrote {path}" + (" (orthographic)" if ortho else "") + (f" (event {evi})" if cache[evi] else ""))


if __name__ == "__main__":
    main()
