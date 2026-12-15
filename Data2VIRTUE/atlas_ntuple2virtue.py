#!/usr/bin/env python3
"""
Convert ATLAS Open Data 13 TeV ROOT ntuples (2020 release, tree "mini") into a VIRTUE event file for the
ATLAS model (Models/CERN/ATLAS.json in the VIRTUE Lite builds).

    python3 atlas_ntuple2virtue.py data_D.4lep.root [more.root ...] --out ATLAS_13TeV_4lep.json
                                   [--max-events 20] [--m4l 115:135] [--title "..."]

Input: any of the 2020 ATLAS Open Data ntuples, e.g. the four-lepton collection
https://opendata.cern.ch/record/15005 (data_A..D.4lep.root are 30-140 kB each). Read with uproot
(pip install uproot awkward); no ROOT installation is needed.

These ntuples keep only reconstructed physics objects, so the events show:
  * leptons   : electrons (green) and muons (orange) as helices from the collision point in ATLAS's 2 T
                solenoid, stopped at the inner-detector boundary (TRT, r = 1.08 m, |z| = 2.72 m). Muons then
                continue straight through the calorimeters and muon spectrometer (the toroid bends them in
                R-z, which VIRTUE's single solenoidal field can't reproduce, so that bend is left out).
  * photons   : straight yellow lines to the calorimeter.
  * clusters  : an electromagnetic-calorimeter deposit for each electron and photon (bar length ~ ET).
  * jets      : cones (blue) for anti-kt R = 0.4 jets.
  * missing ET: a white line in the transverse plane along met_phi, length ~ missing ET.
There are no inner-detector hits, other tracks or calorimeter cells in these files; for full event
displays use atlas_jive2virtue.py with the masterclass JiveXML files.
"""
import argparse
import json
import math
import os

import numpy as np

C_MM_NS = 299.792458
TRACKER = [1082.0, -2720.0, 2720.0]          # TRT outer radius, |z| of the TRT endcaps (mm)
BOUNDARY = [13000.0, -23500.0, 23500.0]      # encloses the muon spectrometer; durations stop each track
MUON_END = (10500.0, 21500.0)                # muons end at the outer barrel stations (r) / outer wheels (|z|)
B_T, B_DIR, SEGMENT_NS = 2.0, [0.0, 0.0, -1.0], 0.1   # -z in VIRTUE's frame gives ATLAS's track curvature

COL_MU = [1.00, 0.60, 0.00, 1.00]
COL_E = [0.25, 1.00, 0.35, 1.00]
COL_GAMMA = [1.00, 0.95, 0.15, 1.00]
COL_JET = [0.30, 0.55, 1.00, 0.25]
COL_MET = [1.00, 1.00, 1.00, 0.90]


def theta_of(eta):
    return 2 * math.atan(math.exp(-eta))


def color_scale(f, alpha=0.85):
    """VIRTUE's colour bar: blue (low) -> purple -> red (high)."""
    f = min(max(float(f), 0.0), 1.0)
    return [round(f, 3), 0.0, round(1.0 - f, 3), alpha]


def helix(trk, tmax=60.0):
    """the points VIRTUE draws for a track (EventGeometry.CreateTrackObjects: display frame with x negated,
    metres, ns), every SEGMENT_NS, back in the physics frame in mm."""
    qop = trk["qOverP"]
    th, ph = trk["angles"]
    v0 = np.array([-trk["position"][0], trk["position"][1], trk["position"][2]]) * 1e-3
    c = 0.299792
    t = np.arange(0.0, tmax + SEGMENT_NS, SEGMENT_NS)
    u = np.array([-math.sin(th) * math.cos(ph), math.sin(th) * math.sin(ph), math.cos(th)])
    if qop == 0:
        pts = v0 + np.outer(t * c, u)
    else:
        p = 1e9 / (2.998e8 * abs(qop))
        mom = p * u
        bdir = np.array(B_DIR)
        e1 = np.cross([0.0, 1.0, 0.0], bdir)
        e1 /= np.linalg.norm(e1)
        e2 = np.cross(bdir, e1)
        w = (math.copysign(1, qop) * B_T / p) * c
        vpar, a0, b0 = c * (mom @ bdir) / p, c * (mom @ e1) / p, c * (mom @ e2) / p
        c1 = (a0 * np.sin(w * t) + b0 * (1 - np.cos(w * t))) / w
        c2 = (a0 * (np.cos(w * t) - 1) + b0 * np.sin(w * t)) / w
        pts = v0 + np.outer(c1, e1) + np.outer(c2, e2) + np.outer(vpar * t, bdir)
    return pts * [-1e3, 1e3, 1e3]


def to_tracker_edge(trk):
    """(duration that stops the track at the inner-detector boundary, exit point (mm), exit direction)."""
    P = helix(trk)
    r = np.hypot(P[:, 0], P[:, 1])
    out = (r > TRACKER[0]) | (P[:, 2] < TRACKER[1]) | (P[:, 2] > TRACKER[2])
    k = int(np.argmax(out)) if out.any() else len(P) - 1     # first step point outside the ID
    duration = round(max(k - 2, 0) * SEGMENT_NS + 0.5 * SEGMENT_NS, 3)   # segments are drawn while t <= duration
    d = P[k] - P[max(k - 1, 0)]
    return duration, P[max(k - 1, 0)], d / max(np.linalg.norm(d), 1e-9), max(k - 1, 0) * SEGMENT_NS


def straight(start, direction, length, t0, color, width=None):
    th = math.acos(max(-1.0, min(1.0, direction[2])))
    a = round(t0, 3)                                         # time = [start, end]: end = start + duration
    tr = {"time": [a, round(a + round(max(length / C_MM_NS - 0.5 * SEGMENT_NS, 0.0), 3), 3)], "qOverP": 0.0,
          "angles": [round(th, 5), round(math.atan2(direction[1], direction[0]), 5)],
          "position": [round(float(v), 1) for v in start], "color": color}
    if width is not None:
        tr["width"] = width
    return tr


def length_to_exit(start, d, r_max, z_max):
    """distance along d from start to the cylinder r = r_max, |z| = z_max."""
    a = d[0] ** 2 + d[1] ** 2
    b = 2 * (start[0] * d[0] + start[1] * d[1])
    c = start[0] ** 2 + start[1] ** 2 - r_max ** 2
    s_r = (-b + math.sqrt(max(b * b - 4 * a * c, 0.0))) / (2 * a) if a > 1e-12 else math.inf
    s_z = (math.copysign(z_max, d[2]) - start[2]) / d[2] if abs(d[2]) > 1e-12 else math.inf
    return max(min(s_r, s_z), 0.0)


def calo_point(eta, phi):
    """where an electromagnetic shower starts: the LAr barrel (r = 1.5 m) or endcap (|z| = 3.7 m)."""
    th = theta_of(eta)
    if abs(eta) < 1.475:
        r = 1500.0
        z = r / math.tan(th)
    else:
        z = math.copysign(3700.0, eta)
        r = abs(z * math.tan(th))
    return np.array([r * math.cos(phi), r * math.sin(phi), z])


def event_number(ev):
    return int(ev["eventNumber"]) % 2 ** 32           # stored as a signed 32-bit int in these ntuples


def p4(pt, eta, phi, e):
    return np.array([e, pt * math.cos(phi), pt * math.sin(phi), pt * math.sinh(eta)])


def mass(vs):
    p = sum(vs)
    return math.sqrt(max(p[0] ** 2 - p[1] ** 2 - p[2] ** 2 - p[3] ** 2, 0.0))


def build(ev, e_max):
    """one VIRTUE event from one ntuple entry (dict of arrays; MeV, mm)."""
    out = {"info_text": "", "energy_scale": [], "hits": [], "clusters": [], "tracks": [], "jets": [], "blocks": []}
    cal = []                                                 # (position, ET) of EM deposits

    leps = []
    for i in range(int(ev["lep_n"])):
        pt, eta, phi = ev["lep_pt"][i] / 1e3, float(ev["lep_eta"][i]), float(ev["lep_phi"][i])
        q, flavour = int(ev["lep_charge"][i]), int(ev["lep_type"][i])
        leps.append(p4(pt, eta, phi, ev["lep_E"][i] / 1e3))
        p = pt * math.cosh(eta)
        trk = {"time": [0.0, 0.0], "qOverP": round(q / p, 6), "angles": [round(theta_of(eta), 5), round(phi, 5)],
               "position": [0.0, 0.0, round(float(ev["lep_z0"][i]), 2)],
               "color": COL_MU if flavour == 13 else COL_E}
        dur, exit_pt, exit_dir, t_exit = to_tracker_edge(trk)
        trk["time"][1] = dur                                  # starts at t = 0, so its end is its duration
        out["tracks"].append(trk)
        if flavour == 13:                                     # on through the calorimeters and spectrometer
            L = length_to_exit(exit_pt, exit_dir, *MUON_END)
            out["tracks"].append(straight(exit_pt, exit_dir, L, t_exit, COL_MU))
        else:
            cal.append((calo_point(eta, phi), pt))

    for i in range(int(ev["photon_n"])):
        pt, eta, phi = ev["photon_pt"][i] / 1e3, float(ev["photon_eta"][i]), float(ev["photon_phi"][i])
        P = calo_point(eta, phi)
        out["tracks"].append(straight(np.zeros(3), P / np.linalg.norm(P), float(np.linalg.norm(P)), 0.0, COL_GAMMA))
        cal.append((P, pt))

    for P, et in cal:
        out["clusters"].append({"position": [round(float(v), 1) for v in P], "granularity": 75.0,
                                "length": round(float(min(2000.0, max(60.0, 12.0 * et))), 1),
                                "time": round(float(np.linalg.norm(P)) / C_MM_NS, 3),
                                "color": color_scale(math.log(max(et, 1.0)) / math.log(e_max))})

    for i in range(int(ev["jet_n"])):
        pt, eta = ev["jet_pt"][i] / 1e3, float(ev["jet_eta"][i])
        # VIRTUE's R is the cone's full opening angle: anti-kt R=0.4 in eta-phi
        # is a half-angle of 0.4*sin(theta).
        out["jets"].append({"length": round(min(4000.0, 1500.0 + 15.0 * pt), 1),
                            "R": round(0.8 * math.sin(theta_of(eta)), 4),
                            "angles": [round(theta_of(eta), 5), round(float(ev["jet_phi"][i]), 5)],
                            "position": [0.0, 0.0, 0.0], "time": 0.0, "color": COL_JET})

    met = ev["met_et"] / 1e3
    if met > 10.0:
        d = np.array([math.cos(ev["met_phi"]), math.sin(ev["met_phi"]), 0.0])
        out["tracks"].append(straight(np.zeros(3), d, min(1500.0 + 20.0 * met, 6000.0), 0.0, COL_MET, width=40.0))

    m = mass(leps) if len(leps) >= 2 else None
    out["info_text"] = (f"{len(leps)} leptons" + (f", m = {m:.1f} GeV" if m else "")
                                      + f" | run {int(ev['runNumber'])}, event {event_number(ev)}")
    out["energy_scale"] = [1.0, round(e_max, 1)]
    return out, m


def header(title):
    return {
        "version": "4.0.0", "title": title,
        "units": {"length": "mm", "time": "ns", "energy": "GeV", "angle": "rad"},
        "color_bar": "Log", "model_file": "CERN/ATLAS.json",
        "particles": [  # the two proton beams, meeting at the origin at t = 0 (c: speed of light in mm/ns)
            {"time": [-1000.0, 0.0], "size": 300.0, "color": [1.0, 0.35, 0.2, 1.0],
             "path": {"x": "0", "y": "0", "z": "c*t"}},
            {"time": [-1000.0, 0.0], "size": 300.0, "color": [1.0, 0.35, 0.2, 1.0],
             "path": {"x": "0", "y": "0", "z": "-c*t"}}],
        "defaults": {"tracks": {"B_field": B_T, "B_field_direction": B_DIR, "boundary": BOUNDARY,
                                "segment": round(SEGMENT_NS * C_MM_NS, 4)}},
        "playback": {"time_before": 20.0, "time_after": 90.0, "speed": 2.0},
    }


BRANCHES = ["runNumber", "eventNumber", "lep_n", "lep_pt", "lep_eta", "lep_phi", "lep_E", "lep_z0", "lep_charge",
            "lep_type", "photon_n", "photon_pt", "photon_eta", "photon_phi", "jet_n", "jet_pt", "jet_eta", "jet_phi",
            "met_et", "met_phi"]


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("files", nargs="+", help="ATLAS Open Data 2020 ntuples (tree 'mini')")
    ap.add_argument("--out", required=True)
    ap.add_argument("--title", default="ATLAS Open Data, 13 TeV")
    ap.add_argument("--max-events", type=int, default=20)
    ap.add_argument("--m4l", help="keep events whose lepton invariant mass is in LO:HI GeV, e.g. 115:135")
    a = ap.parse_args()
    import uproot                                             # pip install uproot awkward

    lo, hi = (float(v) for v in a.m4l.split(":")) if a.m4l else (0.0, math.inf)
    events = []
    for path in a.files:
        with uproot.open(path) as f:
            for batch in f["mini"].iterate(BRANCHES, library="np"):
                for k in range(len(batch["runNumber"])):
                    ev = {b: batch[b][k] for b in BRANCHES}
                    leps = [p4(ev["lep_pt"][i] / 1e3, ev["lep_eta"][i], ev["lep_phi"][i], ev["lep_E"][i] / 1e3)
                            for i in range(int(ev["lep_n"]))]
                    m = mass(leps) if len(leps) >= 2 else 0.0
                    if lo <= m <= hi:
                        events.append(ev)
                    if len(events) >= a.max_events:
                        break
                if len(events) >= a.max_events:
                    break
        if len(events) >= a.max_events:
            break
    if not events:
        raise SystemExit("no events passed the selection")

    ets = [x / 1e3 for ev in events for x in list(ev["lep_pt"]) + list(ev["photon_pt"])]
    e_max = max(ets + [10.0])
    out = {"header": header(a.title), "events": []}
    for ev in events:
        e, m = build(ev, e_max)
        out["events"].append(e)
        print(f"run {int(ev['runNumber'])}, event {event_number(ev)}: {int(ev['lep_n'])} leptons"
              + (f", m = {m:.1f} GeV" if m else "") + f", {len(e['tracks'])} tracks, {len(e['jets'])} jets")
    with open(a.out, "w") as f:
        json.dump(out, f, separators=(",", ":"))
    print(f"wrote {a.out}: {len(out['events'])} events, {os.path.getsize(a.out) / 1e3:.0f} kB")


if __name__ == "__main__":
    main()
