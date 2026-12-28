"""Writing VIRTUE 4.0.0 world files of detector events: helices in a solenoid, straight tracks, calorimeter
towers, jet cones and hits. Used by atlas_jive2virtue.py and atlas_ntuple2virtue.py; copy it for converters of
other experiments.

A world file has a header, a library and a list of events (the format as revised on 2026-12-28: units in an
untagged library.defaults entry, named values in "functions", no built-in C). The header's "include" brings in the
detector's model
world file, so events line up with the detector without generating it; a path that starts with "/" is resolved
from the root of the place the events file is in (VIRTUE's data folder or the app), so the file can sit anywhere.
Lengths here are in mm, times in ns, energies in GeV and angles in radians (the file's units entry); the file
defines C, the speed of light in those units, itself.
"""
import json
import math

C_MM_NS = 299.792458                 # speed of light, mm per ns


def tidy(x, digits=10):
    """A number rounded to `digits` significant figures (0 stays 0)."""
    x = float(x)
    if x == 0 or not math.isfinite(x):
        return 0 if x == 0 else x
    return float(f"{x:.{digits}g}")


def helix_library(b_dir):
    """Named values and functions every track uses. A track is a curve whose position is a function of time: it starts
    at (hx0, hy0, hz0) along the unit vector (hux, huy, huz) and has travelled hd() = C (t - time[0]) (C is the
    speed of light in the file's units). With curvature hk (1/mm) it turns about the field direction (hbx, hby,
    hbz); with hk = 0 it is straight."""
    params = {"C": C_MM_NS, "hx0": 0, "hy0": 0, "hz0": 0, "hbx": tidy(b_dir[0]), "hby": tidy(b_dir[1]), "hbz": tidy(b_dir[2])}
    cr = {"x": "hby*huz-hbz*huy", "y": "hbz*hux-hbx*huz", "z": "hbx*huy-hby*hux"}
    functions = {"hd()": "C*(t-time[0])", "hp()": "hux*hbx+huy*hby+huz*hbz"}
    for a in "xyz":
        functions[f"h{a}()"] = (f"h{a}0+hp()*hd()*hb{a}+sin(hk*hd())/hk*(hu{a}-hp()*hb{a})"
                               f"+(1-cos(hk*hd()))/hk*({cr[a]})")
    return {**params, **functions}


def direction(theta, phi):
    return (math.sin(theta) * math.cos(phi), math.sin(theta) * math.sin(phi), math.cos(theta))


def track(position, theta, phi, q_over_p, time, color, B_T=0.0, thickness=None):
    """A charged track (q/p in 1/GeV) as a helix in a solenoid of B_T tesla, or a straight line when q/p or B is 0.
    time = [start, end]: the track grows from its start point while t runs from start to end."""
    u = direction(theta, phi)
    params = {"hux": tidy(u[0], 8), "huy": tidy(u[1], 8), "huz": tidy(u[2], 8)}
    for name, x in zip(("hx0", "hy0", "hz0"), position):
        if x != 0:
            params[name] = x
    k = B_T * 2.998e8 * q_over_p * 1e-9 * 1e-3      # curvature, 1/mm: 0.2998 B q/p per metre
    if k != 0:
        params["hk"] = tidy(k, 8)
        pos = ["hx()", "hy()", "hz()"]
    else:
        pos = ["hx0+hux*hd()", "hy0+huy*hd()", "hz0+huz*hd()"]
    obj = {"type": "curve", "time": list(time), "color": color, "position": pos, "functions": params}
    if thickness is not None:
        obj["thickness"] = thickness
    return obj


def look_rotation(d):
    """Rotation [rx, ry, 0] (radians) that turns an object's local +z onto direction d."""
    n = math.sqrt(d[0] ** 2 + d[1] ** 2 + d[2] ** 2)
    if n == 0:
        return [0, 0, 0]
    return [tidy(-math.asin(max(-1.0, min(1.0, d[1] / n)))), tidy(math.atan2(d[0], d[2])), 0]


BAR = {"type": "hexahedron",          # a sx x sy bar rising sz along its local +z from its position
       "vertices": [["sx/2", "-sy/2", "0"], ["-sx/2", "-sy/2", "0"], ["-sx/2", "sy/2", "0"], ["sx/2", "sy/2", "0"],
                    ["sx/2", "-sy/2", "sz"], ["-sx/2", "-sy/2", "sz"], ["-sx/2", "sy/2", "sz"], ["sx/2", "sy/2", "sz"]]}


def tower(position, width, length, time, color):
    """A calorimeter tower: a width x width bar of the given length, pointing away from the origin."""
    return {"collection": "bar", "position": list(position), "functions": {"sx": width, "sy": width, "sz": length},
            "rotation": look_rotation(position), "time": time, "color": color}


def cone(apex, theta, phi, length, R, time, color):
    """A jet cone from apex along (theta, phi): full opening angle R (radians), the given length."""
    return {"type": "tube", "sides": 20, "profile": [[0, 0], [tidy(length), tidy(length * math.tan(R / 2))], [tidy(length), 0]],
            "rotation": look_rotation(direction(theta, phi)), "position": list(apex), "time": time, "color": color}


def hit(position, time, size, color):
    """A detector hit, shown from `time` on."""
    return {"type": "spheroid", "position": list(position), "time": time, "size": size, "color": color}


def beams(size=300.0, color=(1.0, 0.35, 0.2, 1.0), t0=-1000.0):
    """The two colliding beams along z, meeting at the origin at t = 0."""
    return [{"type": "spheroid", "time": [t0, 0.0], "size": size, "color": list(color), "position": ["0", "0", z]}
            for z in ("C*t", "-C*t")]


def world(title, model, events, b_dir=(0.0, 0.0, 1.0), source=None, playback=None, segment=None):
    """The whole file. model = (path of the detector's model world file, alias); events = list of
    {"text", "color_bar", "objects"}; playback = event defaults (time_before, time_after, speed); segment = the
    length of the straight pieces tracks are drawn with (mm)."""
    header = {"version": "4.0.0", "title": title}
    units = {"units": {"length": "mm", "time": "ns", "energy": "GeV", "angle": "rad"}}
    if source:
        header["info"] = {"source": source}
    header["include"] = [{"file": model[0], "as": model[1]}]
    functions = helix_library(b_dir)
    ev_defaults = {"type": "events", **(playback or {}), "color_bar": {"show": True, "scale": "log"}, "objects": beams()}
    curve = {"type": "curve", "color": [1, 1, 1, 1]}
    if segment:
        curve["segment"] = segment
    library = {"functions": functions, "defaults": [units, ev_defaults, curve], "collections": {"bar": BAR}}
    return {"header": header, "library": library, "events": events}


ORDER = {"bar": 0, "hexahedron": 0, "tube": 1, "curve": 2, "spheroid": 3}   # towers, jet cones, tracks, hits


def event(text, objects, energy_range=None):
    """One event. Objects are written towers first, then jet cones, tracks and hits (the order VIRTUE's earlier
    formats drew them in, so see-through objects layer the same); energy_range = the color bar's [low, high]."""
    ev = {"text": {"body": text}}
    if energy_range:
        ev["color_bar"] = {"range": list(energy_range)}
    ev["objects"] = sorted(objects, key=lambda o: ORDER.get(o.get("type", o.get("collection")), 4))
    return ev


def write(doc, path):
    with open(path, "w", encoding="utf-8") as f:
        json.dump(doc, f, separators=(",", ":"), ensure_ascii=False)
