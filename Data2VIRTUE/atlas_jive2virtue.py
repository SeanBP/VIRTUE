#!/usr/bin/env python3
"""
Convert ATLAS JiveXML events (the ATLAS Open Data masterclass datasets on opendata.cern.ch, e.g.
https://opendata.cern.ch/record/363) into a VIRTUE event file for the ATLAS model (Models/CERN/ATLAS.json in
the VIRTUE Lite builds). Needs only Python 3 and numpy.

    python3 atlas_jive2virtue.py --scan "groupF/*.xml"          # list the Higgs/Z candidates in the files
    python3 atlas_jive2virtue.py --out ATLAS_Higgs_Candidates.json --title "..." \
        --event path/to/event.xml:"H->4mu candidate" [--event ...] [--pt-min 1.0] [--max-tracks N]

What is drawn (lengths in mm in the output, VIRTUE event format 3.2.2):
  * tracks    : inner-detector tracks from the primary vertex with pT > --pt-min (pileup dropped).
                VIRTUE propagates them as helices in a 2 T field (B_field_direction -z reproduces the
                measured ATLAS track polylines) out to the TRT boundary.
                Leptons/photons from the selected candidate are highlighted.
  * muons     : continued through the calorimeters and muon spectrometer along their measured
                combined-fit trajectory, as chains of straight tracks timed at path length / c (the
                toroid field bends in R-z, which VIRTUE's single solenoidal field can't reproduce).
  * hits      : MDT / RPC / TGC hits within 40 cm of a highlighted muon.
  * clusters  : calorimeter transverse energy, merged per tower (LAr EM 0.05x0.05, Tile/HEC 0.1x0.1), as bars
                pointing away from the IP with length proportional to ET; colour on a common log scale of ET.
  * jets      : anti-kt R=0.4 LC-topo jets with pT > 25 GeV (|JVF| > 0.5 inside the tracker).
"""
import argparse, glob, json, math, os
import xml.etree.ElementTree as ET
from collections import defaultdict
import numpy as np

# ----------------------------------------------------------------------------- JiveXML reader
# (ATLAS event display format; lengths in cm, energies/momenta in GeV)
NUMERIC_SKIP = {"identifier", "isEMString", "label", "author", "clusterKey", "trackKey", "sgkey", "bTagName",
                "storeGateKey"}


class Collection(dict):
    def __init__(self, tag, key, count, el):
        super().__init__()
        self.tag, self.key, self.count = tag, key, count
        for c in el:
            txt = (c.text or "").split()
            if c.tag in NUMERIC_SKIP:
                self[c.tag] = txt
            else:
                try:
                    self[c.tag] = np.array(txt, dtype=float)
                except ValueError:
                    self[c.tag] = txt


class Event:
    def __init__(self, path):
        root = ET.parse(path).getroot()
        self.path = path
        self.run = int(root.get("runNumber", 0))
        self.event = int(root.get("eventNumber", 0))
        self.lumiblock = int(root.get("lumiBlock", 0))
        self.date = root.get("dateTime", "")
        self.cols = {}
        for el in root:
            key = el.get("storeGateKey", "")
            self.cols[(el.tag, key)] = Collection(el.tag, key, int(el.get("count", 0)), el)

    def get(self, tag, key=""):
        return self.cols.get((tag, key))

    def polylines(self, col):
        """list of (N,3) arrays (cm) of track polylines in a Track collection."""
        out = []
        n = col.get("numPolyline")
        if n is None:
            return [np.zeros((0, 3))] * col.count
        X, Y, Z = col["polylineX"], col["polylineY"], col["polylineZ"]
        k = 0
        for m in n.astype(int):
            out.append(np.column_stack([X[k:k + m], Y[k:k + m], Z[k:k + m]]))
            k += m
        return out


C_MM_NS = 299.792458
TRACKER = [1082.0, -2720.0, 2720.0]          # TRT outer radius, |z| of the TRT endcaps (mm)
# VIRTUE's tracker_boundary is global, so it is set to the whole detector and each track's duration
# stops it in the right place: inner-detector tracks at TRACKER, muon segments at their next point.
BOUNDARY = [13000.0, -23500.0, 23500.0]      # encloses the muon spectrometer (outer BO / EO wheels)
B_T, B_DIR, SEGMENT_NS = 2.0, [0.0, 0.0, -1.0], 0.1

# ordinary (non-highlighted) tracks: VIRTUE's blue -> purple -> red scale on log momentum over a fixed range
# for every event; highlighted channel particles use saturated hues that are not on that scale
# (e green, mu orange, gamma yellow, hadron daughters cyan, parents/protons white)
P_RANGE = (0.5, 50.0)          # GeV
COL_PLAIN_ALPHA = 0.6


def momentum_color(p, alpha=COL_PLAIN_ALPHA):
    lo, hi = P_RANGE
    f = min(max(math.log(max(p, 1e-12) / lo) / math.log(hi / lo), 0.0), 1.0)
    return [round(f, 3), 0.0, round(1.0 - f, 3), alpha]
COL_MU = [1.00, 0.60, 0.00, 1.00]
COL_E = [0.25, 1.00, 0.35, 1.00]
COL_GAMMA = [1.00, 0.95, 0.15, 1.00]
COL_MU_HIT = [1.00, 0.75, 0.40, 0.90]
COL_JET = [0.30, 0.55, 1.00, 0.25]


# ----------------------------------------------------------------------------- helpers
def eta_of(theta):
    return -math.log(math.tan(theta / 2))


def theta_of(eta):
    return 2 * math.atan(math.exp(-eta))


def dphi(a, b):
    return (a - b + math.pi) % (2 * math.pi) - math.pi


def log_fraction(e, emin, emax):
    e = max(e, emin)
    return 0.0 if emax <= emin else math.log(e / emin) / math.log(emax / emin)


def energy_color(f, alpha=0.85):
    """VIRTUE's colour bar: blue (low) -> purple -> red (high), f = fraction of the event's energy_scale."""
    f = min(max(float(f), 0.0), 1.0)
    return [round(f, 3), 0.0, round(1.0 - f, 3), alpha]


def straight_duration(L_mm):
    """duration of a straight track of length L (its time is [start, start + duration]): VIRTUE draws
    segment-long steps while t <= the end,
    so ending half a step early stops the line within half a step (1.5 cm) of its end point."""
    return round(max(L_mm / C_MM_NS - 0.5 * SEGMENT_NS, 0.0), 3)


def id_duration(trk, tmax=40.0):
    """duration that stops a track (starting at t = 0) at the inner-detector boundary, replicating VIRTUE's helix
    (EventGeometry.CreateTrackObjects, display frame with x negated, metres, ns) so the track ends where
    VIRTUE would have stopped it at an ID-sized tracker_boundary."""
    qop = trk["qOverP"]
    th, ph = trk["angles"]
    v0 = np.array([-trk["position"][0], trk["position"][1], trk["position"][2]]) * 1e-3
    c = 0.299792
    t = np.arange(0.0, tmax + SEGMENT_NS, SEGMENT_NS)
    if qop == 0:
        u = np.array([-math.sin(th) * math.cos(ph), math.sin(th) * math.sin(ph), math.cos(th)])
        pts = v0 + np.outer(t * c, u)
    else:
        p = 1e9 / (2.998e8 * abs(qop))
        mom = p * np.array([-math.sin(th) * math.cos(ph), math.sin(th) * math.sin(ph), math.cos(th)])
        bdir = np.array(B_DIR)
        e1 = np.cross([0.0, 1.0, 0.0], bdir)
        e1 /= np.linalg.norm(e1)
        e2 = np.cross(bdir, e1)
        w = (math.copysign(1, qop) * B_T / p) * c
        vpar, a0, b0 = c * (mom @ bdir) / p, c * (mom @ e1) / p, c * (mom @ e2) / p
        c1 = (a0 * np.sin(w * t) + b0 * (1 - np.cos(w * t))) / w
        c2 = (a0 * (np.cos(w * t) - 1) + b0 * np.sin(w * t)) / w
        pts = v0 + np.outer(c1, e1) + np.outer(c2, e2) + np.outer(vpar * t, bdir)
    r = np.hypot(pts[:, 0], pts[:, 1]) * 1e3
    z = pts[:, 2] * 1e3
    out = (r > TRACKER[0]) | (z < TRACKER[1]) | (z > TRACKER[2])
    k = int(np.argmax(out)) if out.any() else len(t)      # first step point outside the ID
    # segments [t_j, t_j+1] are drawn while t_j <= duration; keep those with j + 1 < k
    return round(max(k - 2, 0) * SEGMENT_NS + 0.5 * SEGMENT_NS, 3)


def inside_tracker(P):
    return np.hypot(P[:, 0], P[:, 1]) <= TRACKER[0] and TRACKER[1] <= P[:, 2].min() and P[:, 2].max() <= TRACKER[2]


# ----------------------------------------------------------------------------- physics objects
def primary_vertex(ev):
    v = ev.get("RVx")
    if v is None or v.count == 0:
        return np.zeros(3)
    k = int(np.argmax(v["primVxCand"] == 1)) if "primVxCand" in v else 0
    return np.array([v["x"][k], v["y"][k], v["z"][k]]) * 10.0


def leptons(ev):
    """good muons and electrons: list of dicts (flavour, charge, pt, eta, phi, p4)."""
    out = []
    m = ev.get("Muon", "StacoMuonCollection")
    if m is not None:
        for i in range(m.count):
            pt, eta = m["pt"][i], m["eta"][i]
            if pt > 6 and abs(eta) < 2.7 and m["pdgId"][i] != 0:
                out.append(dict(fl="mu", q=-int(np.sign(m["pdgId"][i])), pt=pt, eta=eta, phi=m["phi"][i],
                                p4=np.array([m["energy"][i], m["px"][i], m["py"][i], m["pz"][i]])))
    e = ev.get("Electron", "ElectronAODCollection")
    if e is not None:
        for i in range(e.count):
            pt, eta = e["pt"][i], e["eta"][i]
            if pt > 7 and abs(eta) < 2.47 and e["isEMString"][i] in ("Medium", "Tight") and e["hasTrack"][i] == 1:
                out.append(dict(fl="e", q=-int(np.sign(e["pdgId"][i])) if e["pdgId"][i] else 0, pt=pt, eta=eta,
                                phi=e["phi"][i], p4=np.array([e["energy"][i], e["px"][i], e["py"][i], e["pz"][i]])))
    return out


def photons(ev, iso=True):
    out = []
    g = ev.get("Photon", "PhotonAODCollection")
    if g is None:
        return out
    for i in range(g.count):
        pt, eta = g["pt"][i], g["eta"][i]
        if pt > 25 and abs(eta) < 2.37 and not (1.37 < abs(eta) < 1.52) and g["isEMString"][i] == "Tight":
            out.append(dict(fl="gamma", q=0, pt=pt, eta=eta, phi=g["phi"][i],
                            p4=np.array([g["energy"][i], g["px"][i], g["py"][i], g["pz"][i]])))
    return out


def mass(objs):
    p = sum(o["p4"] for o in objs)
    return math.sqrt(max(p[0] ** 2 - p[1] ** 2 - p[2] ** 2 - p[3] ** 2, 0.0))


def best_4l(ls):
    """highest-pT ZZ*->4l assignment: two same-flavour opposite-charge pairs, leading pair closest to mZ."""
    best = None
    n = len(ls)
    for a in range(n):
        for b in range(a + 1, n):
            for c in range(n):
                for d in range(c + 1, n):
                    if len({a, b, c, d}) < 4:
                        continue
                    p1, p2 = (ls[a], ls[b]), (ls[c], ls[d])
                    if any(x["fl"] != y["fl"] or x["q"] + y["q"] != 0 for x, y in (p1, p2)):
                        continue
                    m1, m2 = mass(p1), mass(p2)
                    if abs(m1 - 91.19) > abs(m2 - 91.19) or m1 < 40 or m2 < 12:
                        continue
                    score = abs(m1 - 91.19)
                    if best is None or score < best[0]:
                        best = (score, [ls[a], ls[b], ls[c], ls[d]], m1, m2)
    return best


def candidate(ev):
    """(kind, objects, description) for the Higgs-like content of an event, or None."""
    ls = sorted(leptons(ev), key=lambda o: -o["pt"])
    b = best_4l(ls) if len(ls) >= 4 else None
    if b:
        _, objs, m1, m2 = b
        nm = sum(o["fl"] == "mu" for o in objs)
        kind = {4: "4mu", 2: "2e2mu", 0: "4e"}[nm]
        return kind, objs, f"m4l = {mass(objs):.1f} GeV (mZ1 = {m1:.1f}, mZ2 = {m2:.1f} GeV)"
    gs = sorted(photons(ev), key=lambda o: -o["pt"])
    if len(gs) >= 2 and gs[0]["pt"] > 40 and gs[1]["pt"] > 30:
        objs = gs[:2]
        return "2gamma", objs, f"m_gamma_gamma = {mass(objs):.1f} GeV (pT {gs[0]['pt']:.0f}, {gs[1]['pt']:.0f} GeV)"
    if len(ls) >= 2:
        for i in range(len(ls)):
            for j in range(i + 1, len(ls)):
                if ls[i]["fl"] == ls[j]["fl"] and ls[i]["q"] + ls[j]["q"] == 0:
                    objs = [ls[i], ls[j]]
                    m = mass(objs)
                    kind = ("Z" if 66 < m < 116 else "2") + ls[i]["fl"]       # a Z only near its mass
                    return kind, objs, f"m_ll = {m:.1f} GeV"
    return None



def when_utc(ev):
    """' | run R, event E | YYYY-MM-DD HH:MM:SS UTC' from the JiveXML header (dateTime is UTC, CET or CEST)."""
    import datetime
    if not ev.date:
        return ""
    d, t, tz = ev.date.split()
    off = {"UTC": 0, "GMT": 0, "CET": 1, "CEST": 2}[tz]
    u = datetime.datetime.fromisoformat(f"{d} {t}") - datetime.timedelta(hours=off)
    return f" | run {ev.run}, event {ev.event} | {u:%Y-%m-%d %H:%M:%S} UTC"


# ----------------------------------------------------------------------------- event building
def build(ev, label, pt_min, max_tracks):
    out = {"info_text": "", "energy_scale": [], "hits": [], "clusters": [], "tracks": [], "jets": [], "blocks": []}
    pv = primary_vertex(ev)
    cand = candidate(ev)
    kind, objs, desc = cand if cand else ("", [], "")
    hl = [o for o in objs]

    # ---- inner-detector tracks --------------------------------------------------------------
    T = ev.get("Track", "Tracks")
    sel = []
    for i in range(T.count):
        pt = T["pt"][i]
        if abs(pt) < pt_min or abs(T["z0"][i] * 10 - pv[2]) > 6.0 or abs(T["d0"][i] * 10) > 3.0:
            continue
        sel.append(i)
    # highlight: match each lepton to the closest track in (eta, phi)
    hl_track = {}
    for o in hl:
        if o["fl"] == "gamma":
            continue
        best, bd = None, 0.05
        for i in range(T.count):
            th = math.atan2(1, T["cotTheta"][i])
            d = math.hypot(eta_of(th) - o["eta"], dphi(T["phi0"][i], o["phi"]))
            if d < bd and abs(T["pt"][i]) > 0.3 * o["pt"]:
                best, bd = i, d
        if best is not None:
            hl_track[best] = o["fl"]
            if best not in sel:
                sel.append(best)
    others = sorted([i for i in sel if i not in hl_track], key=lambda i: -abs(T["pt"][i]))
    if max_tracks is not None:
        others = others[:max_tracks]
    for i in list(hl_track) + others:
        pt, cot, ph = T["pt"][i], T["cotTheta"][i], T["phi0"][i]
        p = abs(pt) * math.sqrt(1 + cot * cot)
        d0, z0 = T["d0"][i] * 10, T["z0"][i] * 10
        col = {"mu": COL_MU, "e": COL_E}.get(hl_track.get(i)) or momentum_color(p)
        out["tracks"].append({"time": [0.0, 0.0], "qOverP": round(float(np.sign(pt) / p), 6),
                              "angles": [round(math.atan2(1, cot), 5), round(float(ph), 5)],
                              "position": [round(-d0 * math.sin(ph), 3), round(d0 * math.cos(ph), 3), round(z0, 2)],
                              "color": col})
        out["tracks"][-1]["time"][1] = id_duration(out["tracks"][-1])   # starts at 0: end = duration
    # photons: straight highlighted lines from the primary vertex to the tracker boundary
    for o in hl:
        if o["fl"] == "gamma":
            out["tracks"].append({"time": [0.0, 0.0], "qOverP": 0.0,
                                  "angles": [round(theta_of(o["eta"]), 5), round(o["phi"], 5)],
                                  "position": [round(float(v), 2) for v in pv], "color": COL_GAMMA})
            out["tracks"][-1]["time"][1] = id_duration(out["tracks"][-1])

    # ---- muons through the spectrometer -----------------------------------------------------
    mu_polys = []
    cands = []          # (eta, phi, polyline) of every muon track that reaches the spectrometer
    for key in ("CombinedFitMuonTracks", "ConvertedStacoTracks", "MuonSpectrometerTracks"):
        MT = ev.get("Track", key)
        if MT is None:
            continue
        for i, P in enumerate(ev.polylines(MT)):
            if len(P) > 3:
                cands.append((eta_of(math.atan2(1, MT["cotTheta"][i])), MT["phi0"][i], P))
    for o in hl:
        if o["fl"] != "mu":
            continue
        best, bd = None, 0.08
        for eta, ph, P in cands:
            d = math.hypot(eta - o["eta"], dphi(ph, o["phi"]))
            if d < bd:
                best, bd = P, d
        if best is None:
            continue
        P = best * 10.0
        P = P[np.argsort(np.linalg.norm(P - pv, axis=1))]
        r = np.hypot(P[:, 0], P[:, 1])
        outside = (r > TRACKER[0]) | (P[:, 2] < TRACKER[1]) | (P[:, 2] > TRACKER[2])
        if not outside.any():
            continue
        k0 = int(np.argmax(outside))
        chain = P[max(k0 - 1, 0):]
        # thin the chain: keep points at least 25 cm apart (spectrometer hits come in dense groups)
        keep = [chain[0]]
        for q in chain[1:]:
            if np.linalg.norm(q - keep[-1]) > 250.0:
                keep.append(q)
        if np.linalg.norm(chain[-1] - keep[-1]) > 1.0:
            keep.append(chain[-1])
        mu_polys.append(np.array(keep))
        # one straight (neutral) VIRTUE track per link, starting when the muon reaches it and lasting
        # until it reaches the next point, so the muon grows outward like the helices.  The toroid bends
        # muons in the R-z plane, which a single solenoidal B cannot reproduce; the measured trajectory
        # supplies the bend instead.
        s0 = float(np.linalg.norm(keep[0] - pv))
        for a, b in zip(keep[:-1], keep[1:]):
            d = b - a
            L = float(np.linalg.norm(d))
            if L < 1.0:
                continue
            t0 = round(s0 / C_MM_NS, 3)
            out["tracks"].append({"time": [t0, round(t0 + straight_duration(L), 3)], "qOverP": 0.0,
                                  "angles": [round(math.acos(max(-1.0, min(1.0, d[2] / L))), 5),
                                             round(math.atan2(d[1], d[0]), 5)],
                                  "position": [round(float(v), 1) for v in a], "color": COL_MU})
            s0 += L

    # ---- muon-chamber hits near highlighted muons -------------------------------------------
    for tag, key in (("MDT", ""), ("RPC", "RPC_Measurements"), ("TGC", "")):
        H = ev.get(tag, key)
        if H is None or not mu_polys:
            continue
        X = np.column_stack([H["x"], H["y"], H["z"]]) * 10.0
        for x in X:
            dmin = min(np.min(np.linalg.norm(Pm - x, axis=1)) for Pm in mu_polys)
            if dmin < 400.0:
                out["hits"].append({"position": [round(float(v), 1) for v in x],
                                    "time": round(float(np.linalg.norm(x - pv)) / C_MM_NS, 3),
                                    "size": 60.0, "color": COL_MU_HIT})

    # ---- calorimeters: towers -------------------------------------------------------------------
    towers = defaultdict(float)     # (det, ieta, iphi) -> E
    spec = {"LAr": (0.05, 2 * math.pi / 128, 0.40), "HEC": (0.1, 2 * math.pi / 64, 0.60),
            "TILE": (0.1, 2 * math.pi / 64, 0.50)}
    for det, (deta, dph, emin) in spec.items():
        C = ev.get(det, "AllCalo")
        if C is None:
            continue
        for e, eta, ph in zip(C["energy"], C["eta"], C["phi"]):
            if e > 0.05:      # summed as transverse energy, so forward pileup does not dominate
                towers[(det, int(math.floor(eta / deta)), int(math.floor((ph % (2 * math.pi)) / dph)))] += e / math.cosh(eta)
    items = [(k, e) for k, e in towers.items() if e > spec[k[0]][2]]
    allE = [e for _, e in items] or [1.0]
    emin_, emax_ = max(min(allE), 0.1), max(allE)
    out["energy_scale"] = [round(emin_, 3), round(emax_, 2)]
    for (det, ie, ip), e in items:
        deta, dph, _ = spec[det]
        eta, ph = (ie + 0.5) * deta, (ip + 0.5) * dph
        th = theta_of(eta)
        if det == "LAr":
            if abs(eta) < 1.475:
                r = 1500.0; z = r / math.tan(th)
            else:
                z = math.copysign(3700.0, eta); r = abs(z * math.tan(th))
            w = 75.0
        elif det == "HEC":
            z = math.copysign(4350.0, eta); r = abs(z * math.tan(th)); w = 150.0
        else:
            r = 2300.0; z = r / math.tan(th); w = 230.0
        pos = [r * math.cos(ph), r * math.sin(ph), z]
        L = float(min(2000.0, max(40.0, 50.0 * e)))
        out["clusters"].append({"position": [round(v, 1) for v in pos], "granularity": w, "length": round(L, 1),
                                "time": round(math.hypot(r, z) / C_MM_NS, 3),
                                "color": energy_color(log_fraction(e, emin_, emax_))})

    # ---- jets ---------------------------------------------------------------------------------
    J = ev.get("Jet", "AntiKt4LCTopoJets_AOD")
    if J is not None:
        for i in range(J.count):
            pt, eta = J["pt"][i], J["eta"][i]
            if pt < 25 or abs(eta) > 4.5 or (abs(eta) < 2.4 and "jvf" in J and J["jvf"][i] < 0.5):
                continue
            if any(math.hypot(eta - o["eta"], dphi(J["phi"][i], o["phi"])) < 0.4 for o in hl if o["fl"] != "mu"):
                continue
            # VIRTUE's R is the cone's full opening angle: anti-kt R=0.4 in eta-phi
            # is a half-angle of 0.4*sin(theta).
            out["jets"].append({"length": round(min(4000.0, 1500.0 + 15.0 * pt), 1),
                                "R": round(0.8 * math.sin(theta_of(eta)), 4),
                                "angles": [round(theta_of(eta), 5), round(float(J["phi"][i]), 5)],
                                "position": [round(float(v), 2) for v in pv], "time": 0.0, "color": COL_JET})

    sym = {"4mu": "H -> ZZ* -> 4 muons", "2e2mu": "H -> ZZ* -> 2e 2mu", "4e": "H -> ZZ* -> 4e",
           "2gamma": "H -> gamma gamma", "Zmu": "Z -> mu mu", "Ze": "Z -> e e",
           "2mu": "mu mu pair", "2e": "e e pair"}.get(kind, "")
    when = f"{ev.date[:10]}, " if ev.date else "simulated event, "      # real data always carry a date"
    rts = "8 TeV" if ev.run >= 200000 else "7 TeV"          # 2010-11 runs < 200000 were at 7 TeV
    parts = [label or sym + " candidate", f"ATLAS run {ev.run}, event {ev.event} ({when}sqrt(s) = {rts})"]
    if desc:
        parts.append(desc)
    lep = ", ".join(f"{o['fl']}{'+' if o['q'] > 0 else '-' if o['q'] < 0 else ''} pT {o['pt']:.0f}" for o in hl)
    if lep:
        parts.append(lep)
    parts.append(f"{len(out['tracks'])} tracks shown (pT > {pt_min:g} GeV, primary vertex)")
    # VIRTUE shows info_text as an on-screen header, so keep it short: label and mass only
    out["info_text"] = (label or sym) + (f", m = {mass(objs):.1f} GeV" if objs else "") + when_utc(ev)
    stats = dict(kind=kind, tracks=len(out["tracks"]), hits=len(out["hits"]),
                 clusters=len(out["clusters"]), jets=len(out["jets"]), hl=len(hl_track))
    return out, stats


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
        # 2 T solenoid; end times stop ID tracks at the TRT (outer radius 1082 mm, |z| 2720 mm).  B along -z in VIRTUE's
        # display convention reproduces the curvature of the measured ATLAS tracks.
        "defaults": {"tracks": {"B_field": B_T, "B_field_direction": B_DIR, "boundary": BOUNDARY,
                                "segment": round(SEGMENT_NS * C_MM_NS, 4)}},
        "playback": {"time_before": 20.0, "time_after": 90.0, "speed": 2.0},   # muons reach the outer wheels at ~80 ns
    }


def scan(pattern):
    """print the Higgs-like (4 leptons, 2 photons) and Z content of every JiveXML file matching pattern."""
    for path in sorted(glob.glob(pattern)):
        try:
            c = candidate(Event(path))
        except ET.ParseError as e:
            print(f"{path}: unreadable ({e})")
            continue
        if c:
            print(f"{path}: {c[0]:7s} {c[2]}")


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--scan", metavar="GLOB", help="list the candidates in these JiveXML files and stop")
    ap.add_argument("--out")
    ap.add_argument("--title", default="ATLAS Open Data masterclass events")
    ap.add_argument("--event", action="append", help="path[:label]")
    ap.add_argument("--pt-min", type=float, default=1.0)
    ap.add_argument("--max-tracks", type=int, default=None, help="cap on non-highlighted tracks per event")
    a = ap.parse_args()
    if a.scan:
        scan(a.scan)
        return
    if not a.out or not a.event:
        ap.error("--out and at least one --event are needed (or --scan)")
    out = {"header": header(a.title), "events": []}
    for spec in a.event:
        path, _, label = spec.partition(":")
        ev = Event(path)
        e, st = build(ev, label, a.pt_min, a.max_tracks)
        out["events"].append(e)
        print(f"{os.path.basename(path)}: {st}")
    with open(a.out, "w") as f:
        json.dump(out, f, separators=(",", ":"))
    print(f"wrote {a.out}: {len(out['events'])} events, {os.path.getsize(a.out) / 1e6:.2f} MB")


if __name__ == "__main__":
    main()
