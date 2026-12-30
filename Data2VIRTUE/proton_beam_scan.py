#!/usr/bin/env python3
"""Proton beam energy scan: what a probe resolves inside a proton as the collision energy rises.

Writes one VIRTUE 4.0.0 event file with two looping events, a polarized and an unpolarized proton.
Over a 32-unit loop the collision energy (an electron on a proton at rest) rises from 0 to the top
of the EIC's reach and falls back:

  * at low energy the probe sees only a point charge (white glow, small and sharp);
  * as the elastic probe resolves it, the glow grows into the 0.84 fm proton;
  * above the pion threshold partons appear: first the three valence quarks, then a sea of
    quarks, antiquarks and, at small momentum fraction x, gluons, which multiply until they fill
    the proton; at the top the gluon density reaches the onset of saturation.

Every number that measurements set is in the MODEL INPUTS section below, with its source. The
parton densities come from LHAPDF grid files, so a newer fit (for example one that includes EIC
data) is a command-line option away; the other inputs are plain constants to edit.

Inputs (LHAPDF sets, from https://lhapdfsets.web.cern.ch/current/):
  --pdf      unpolarized PDFs used from Q^2 = 4 GeV^2 up (default CT18NNLO)
  --pdf-low  unpolarized PDFs below Q^2 = 1.69 GeV^2, blended into --pdf up to 4 GeV^2
             (default JR14NNLO08VF, fitted down to 0.8 GeV^2; "none": use --pdf alone)
  --pol      helicity PDFs for the polarized event (default NNPDFpol11_100). Member 0 is the
             central fit; members 1..N, if present, give each combination's significance
             w = mu^2 / (mu^2 + sigma^2), which scales the drawn polarization toward zero where
             the fit is unconstrained. Without replicas w = 1 (a warning is printed).

Usage:
  python3 proton_beam_scan.py --pdf-dir LHAPDF_DIR --out Proton_beam_scan.vworld.json
  LHAPDF_DIR holds the unpacked sets: CT18NNLO/CT18NNLO_0000.dat, JR14NNLO08VF/..., NNPDFpol11_100/...

Needs Python 3 and numpy. Runs in under a minute.
"""
import argparse, glob, json, math, os, sys
import numpy as np

# ================================================================ constants
M = 0.93827            # proton mass, GeV
HBARC = 0.1973270      # GeV fm
C = 0.299792458        # fm per time unit (the file's time unit is 1e-24 s)
HBAR_T = 0.6582        # hbar in GeV x time unit
R_P = 0.84             # proton charge radius, fm (muonic hydrogen, CODATA 2018)
M_PI, M_RHO2 = 0.1396, 0.7753 ** 2

# ================================================================ MODEL INPUTS (update as data improve)
# Saturation: Golec-Biernat-Wuesthoff dipole model as refitted to HERA with charm
# (Golec-Biernat & Sapeta, JHEP 03 (2018) 102): Q_s^2 = (x0/x)^lambda GeV^2, sigma_0. Used for the gluon below the
# HERA small-x data edge x = min(Q^2, 10 GeV^2)/1e5, where DGLAP fits are extrapolations.
GBW_X0, GBW_LAMBDA, GBW_SIGMA0_MB = 4.01e-5, 0.277, 29.12
# Intrinsic transverse momentum: MAPTMD24 FD (Bacchetta et al., JHEP 08 (2024) 232), eqs. (26), (28), Table 8,
# Q0 = 1 GeV, dominant Gaussian <k_T^2> = N1 (x/0.1)^sigma1 ((1-x)/0.9)^(alpha1^2). Strange and gluons use the sea
# widths (no gluon TMD has been extracted). Width growth with scale: + g2^2 ln(Q^2/Q0^2), g2 = 0.248 (same fit).
MAP_TMD = {  # N1, alpha1, sigma1
    "u": (0.35, 0.18, -0.26), "ubar": (0.48, 0.95, -0.026), "d": (0.21, 0.86, -0.21),
    "dbar": (0.68, 0.64, 0.075), "sea": (0.16, 0.65, -0.018)}
TMD_G2, TMD_Q0SQ = 0.248, 1.0
# Transverse positions <b^2> = 4 f(x) GeV^-2: valence from Diehl & Kroll, EPJC 73 (2013) 2397, eq. (44), Table 11;
# sea from the H1 DVCS t-slope (amplitude slope 2.7 GeV^-2); gluons from H1 elastic J/psi, EPJC 73 (2013) 2466
# (alpha'_g = 0.164 GeV^-2).
DK_PROFILE = {"u": (0.961, 1.264, 0.545), "d": (0.861, 4.198, 0.206)}   # alpha', A, B
SEA_SLOPE, GLUON_ALPHAP, GLUON_B0 = 2.7, 0.164, 0.67
# Orbital motion (rest-frame direction bias): Hatta & Yoshida, Wandzura-Wilczek part,
# L_q(x) = x int_x^1 (H + E)/x' dx' - x int_x^1 Delta q / x'^2 dx', E = Diehl-Kroll valence E (eq. 42).
DK_E = {"u": (1.67, 4.65, 4.0), "d": (-2.03, 5.25, 0.0)}   # kappa, beta, gamma; alpha = 0.603
DK_E_ALPHA = 0.603
# Elastic form factors: dipole G_E = (1 + Q^2/0.71)^-2, G_M = 2.79 G_E.
DIPOLE_L2, MU_P = 0.71, 2.79

# ================================================================ display choices
E_T, E_HOLD, E_RAMP = 32.0, 4.0, 12.0     # loop: low hold 0-2, ramp 2-14, top hold 14-18, ramp 18-30, low hold 30-32
E_UP0, E_DN0 = E_HOLD / 2, E_HOLD / 2 + E_RAMP + E_HOLD
E_E0 = HBARC / (2 * R_P)                  # gauge scale: log(1 + E/E0) rises at a constant rate
E_TOP = (4.6e6 - M ** 2) / (2 * M)        # top: EIC e+Au, as fixed-target energy per nucleon at gold's effective x
E_SLAC = 20.0                             # sets the lifetime scale's short end
Q2_FLOOR = (HBARC / R_P) ** 2             # smallest resolution drawn: the proton's size
Q_LO = 0.8944                             # lowest Q of the PDF tables (Q^2 = 0.8 GeV^2)
W_TH2 = (M + M_PI) ** 2                   # inelastic threshold
AMP = 0.95                                # brightest parton opacity; whole-proton glow opacity scale
TAU_FLOOR, TAU_CAP = 0.2, 2.0             # drawn lifetimes, log-compressed into this range
X_LOC = HBARC / (2 * M * R_P)             # parton glow: sharp at x >= X_LOC (localized within the proton) ...
X_GLOWMIN = Q2_FLOOR / (2 * M * E_TOP)    # ... fully soft at the smallest x resolvable at the top
SPECIES = [  # label, PDF combination, multiplicity, color, flavor (orbital bias), physics name (widths)
    ("u valence", "u_v", 1, [1.0, 0.10, 0.20], "u", "u valence"),
    ("u sea", "ubar", 1, [1.0, 0.10, 0.20], "u", "u sea"),
    ("anti-u", "ubar", 1, [0.95, 0.30, 1.0], "u", "u sea"),
    ("d valence", "d_v", 1, [0.20, 0.40, 1.0], "d", "d valence"),
    ("d sea", "dbar", 1, [0.20, 0.40, 1.0], "d", "d sea"),
    ("anti-d", "dbar", 1, [0.0, 0.85, 1.0], "d", "d sea"),
    ("strange", "s", 0.5, [1.0, 0.92, 0.10], "s", "strange"),
    ("anti-s", "s", 0.5, [1.0, 0.60, 0.0], "s", "strange"),
    ("gluon", "g", 1, [0.30, 1.0, 0.45], "g", "gluon")]
NAMES = ["u valence", "u sea", "d valence", "d sea", "strange", "gluon"]
TMD_OF = {"u valence": "u", "u sea": "ubar", "d valence": "d", "d sea": "dbar", "strange": "sea", "gluon": "sea"}
COMBO = {"u_v": lambda f: f[2] - f[-2], "d_v": lambda f: f[1] - f[-1], "ubar": lambda f: f[-2],
         "dbar": lambda f: f[-1], "s": lambda f: f[3] + f[-3], "g": lambda f: f[21]}

def smoothstep(a, b, t):
    u = np.clip((np.asarray(t, float) - a) / (b - a), 0, 1)
    return u * u * (3 - 2 * u)

# ================================================================ LHAPDF grids
class Grid:
    """One LHAPDF member file (lhagrid1): x f(x, Q) by flavor, linear in ln Q between nodes, Q clamped to the grid."""
    def __init__(self, path):
        lines = open(path).read().split("\n")
        i = lines.index("---") + 1
        self.blocks = []
        while i < len(lines) and lines[i].strip():
            xs = np.array(lines[i].split(), float); qs = np.array(lines[i + 1].split(), float)
            fl = [int(v) for v in lines[i + 2].split()]
            n = len(xs) * len(qs)
            vals = np.array(" ".join(lines[i + 3:i + 3 + n]).split(), float).reshape(len(xs), len(qs), len(fl))
            self.blocks.append((xs, qs, fl, vals))
            i += 4 + n
        self.qmin, self.qmax = self.blocks[0][1][0], self.blocks[-1][1][-1]
    def at(self, q):
        q = min(max(q, self.qmin), self.qmax)
        for xs, qs, fl, vals in self.blocks:
            if qs[0] <= q <= qs[-1]:
                j = min(max(int(np.searchsorted(qs, q)) - 1, 0), len(qs) - 2)
                w = (math.log(q) - math.log(qs[j])) / (math.log(qs[j + 1]) - math.log(qs[j]))
                xf = (1 - w) * vals[:, j, :] + w * vals[:, j + 1, :]
                return xs, {f: xf[:, k] for k, f in enumerate(fl)}

def member(pdf_dir, name, k=0):
    p = os.path.join(pdf_dir, name, f"{name}_{k:04d}.dat")
    if not os.path.exists(p):
        p = os.path.join(pdf_dir, f"{name}_{k:04d}.dat")
    if not os.path.exists(p):
        sys.exit(f"missing {name} member {k}: put the unpacked LHAPDF set in {pdf_dir}")
    return p

class Unpolarized:
    """The low-scale set below Q^2 = 1.69 GeV^2, blended smoothly in ln Q^2 into the main set by 4 GeV^2."""
    BLEND = (1.69, 4.0)
    def __init__(self, main, low):
        self.main, self.low = main, low
    def at(self, q):
        if self.low is None:
            return self.main.at(q)
        a, b = (math.log(v) for v in self.BLEND)
        w = float(smoothstep(a, b, math.log(q * q)))
        if w <= 0:
            return self.low.at(q)
        xc, fc = self.main.at(q)
        if w >= 1:
            return xc, fc
        xj, fj = self.low.at(q)
        return xc, {k: w * fc[k] + (1 - w) * np.interp(xc, xj, fj[k]) for k in fc}

# ================================================================ model pieces
def gbw_xg(x, q2):
    """GBW gluon x g = 3 sigma0 / (4 pi^2 alpha_s) Q_s^2 [1 - (1 + Q^2/Q_s^2) exp(-Q^2/Q_s^2)]."""
    s0 = GBW_SIGMA0_MB * 0.1 / 0.0389379          # mb -> GeV^-2
    qs2 = (GBW_X0 / x) ** GBW_LAMBDA; r = q2 / qs2
    als = 12 * math.pi / (25 * np.log(np.maximum(q2, 1.5) / 0.04))
    return 3 * s0 / (4 * math.pi ** 2 * als) * qs2 * (1 - (1 + r) * np.exp(-r))

def gbw_weight(x, q2):
    """0 above the HERA small-x data edge x = min(Q^2, 10)/1e5, 1 a decade below it."""
    return smoothstep(0, 1, np.log10(np.minimum(q2, 10.0) / 1e5) - np.log10(x))

def kt2_intr(name, x):
    N1, a1, s1 = MAP_TMD[TMD_OF[name]]
    return N1 * (x / 0.1) ** s1 * ((1 - x) / 0.9) ** (a1 ** 2)

def kt2_q(name, x, q2):
    return kt2_intr(name, x) + TMD_G2 ** 2 * np.log(np.maximum(q2, TMD_Q0SQ) / TMD_Q0SQ)

def mass_q(name, q):                       # constituent-like mass that falls off with resolution (drawn speed)
    if name == "gluon":
        return 0.5 / (1 + (q / 0.8) ** 2)
    m = 0.35 / (1 + (q / 0.8) ** 2)
    return math.hypot(m, 0.095) if name == "strange" else m

def b2_fm2(name, x):
    if name in ("u valence", "d valence"):
        ap, A, B = DK_PROFILE[name[0]]
        f = ap * (1 - x) ** 3 * np.log(1 / x) + B * (1 - x) ** 3 + A * x * (1 - x) ** 2
    elif name == "gluon":
        f = (GLUON_ALPHAP * np.log(1 / x) + GLUON_B0) * (1 - x) ** 3 + 1.264 * x * (1 - x) ** 2
    else:
        f = SEA_SLOPE * (1 - x) ** 3 + 1.264 * x * (1 - x) ** 2
    return 4 * f * HBARC ** 2

def directions(rng, r, eps):
    """Unit vector biased by 1 + eps (r_hat x p_hat)_y (rejection): the orbital circulation about the spin (+y)."""
    rh = r / np.linalg.norm(r)
    while True:
        v = rng.normal(size=3); v /= np.linalg.norm(v)
        if rng.random() * (1 + abs(eps)) < 1 + eps * (rh[2] * v[0] - rh[0] * v[2]):
            return v

def orbital_bias(unpol, pol_central, rng):
    """Per-flavor eps so that the mean (r x p)_y / hbar per parton equals L_q / n_q at Q = 2 GeV, x >= 0.001."""
    xs, xf = unpol.main.at(2.0); m = (xs > 1e-5) & (xs < 0.999); xs = xs[m]; xf = {k: v[m] for k, v in xf.items()}
    q = {k: c(xf) / xs for k, c in COMBO.items()}
    xP, fP = pol_central.at(2.0)
    dplus = {f: np.interp(xs, xP, fP[i] + fP[-i]) / xs for f, i in (("u", 2), ("d", 1), ("s", 3))}
    def e_shape(x, f):
        _, be, ga = DK_E[f]
        return x ** (-DK_E_ALPHA) * (1 - x) ** be * (1 + ga * np.sqrt(x))
    xg = np.logspace(-6, 0, 20001)[:-1]
    eplus = {f: DK_E[f][0] / np.trapz(e_shape(xg, f), xg) * e_shape(xs, f) for f in "ud"}; eplus["s"] = 0 * xs
    hplus = {"u": q["u_v"] + 2 * q["ubar"], "d": q["d_v"] + 2 * q["dbar"], "s": q["s"]}
    def tail(f):
        seg = 0.5 * (f[1:] + f[:-1]) * np.diff(xs)
        return np.concatenate([np.cumsum(seg[::-1])[::-1], [0.0]])
    sel = xs >= 1e-3
    spec = {"u valence": q["u_v"], "u sea": 2 * q["ubar"], "d valence": q["d_v"], "d sea": 2 * q["dbar"], "strange": q["s"]}
    eps = {"g": 0.0}
    for f, names in (("u", ("u valence", "u sea")), ("d", ("d valence", "d sea")), ("s", ("strange",))):
        Lx = xs * tail((hplus[f] + eplus[f]) / xs) - xs * tail(dplus[f] / xs ** 2)
        L_f = np.trapz(Lx[sel], xs[sel])
        num = {nm: np.trapz(np.clip(spec[nm][sel], 0, None), xs[sel]) for nm in names}; n_f = sum(num.values())
        ls_ = []
        for nm in names:                    # trial sample at eps = a: the mean L_y is linear in eps
            n = int(100000 * num[nm] / n_f)
            w = np.clip(spec[nm][sel], 0, None); cdf = np.concatenate([[0], np.cumsum(0.5 * (w[1:] + w[:-1]) * np.diff(xs[sel]))])
            x = np.interp(rng.random(n), cdf / cdf[-1], xs[sel])
            r = rng.normal(size=(n, 3)) * np.sqrt(b2_fm2(nm, x) / 2)[:, None]
            pm = np.linalg.norm(rng.normal(size=(n, 3)) * np.sqrt(kt2_intr(nm, x) / 2)[:, None], axis=1)
            for i in range(n):
                v = directions(rng, r[i], 0.5)
                ls_.append((r[i, 2] * v[0] - r[i, 0] * v[2]) * pm[i] / HBARC)
        eps[f] = float(np.clip((L_f / n_f) / (np.mean(ls_) / 0.5), -1, 1))
    return eps

def nonparton_share(unpol, Es):
    """Share of e p collisions that are not resolved parton scatterings (elastic + resonances + Q^2 < 1 GeV^2), vs E."""
    qq = np.exp(np.linspace(math.log(Q_LO), math.log(100.0), 24)); G = [unpol.at(float(q)) for q in qq]
    ech = {1: 1 / 9, 2: 4 / 9, 3: 1 / 9, 4: 4 / 9, 5: 1 / 9}
    tabs = [(np.log(gx), sum(ech[abs(k)] * v for k, v in f.items() if k != 21 and abs(k) in ech)) for gx, f in G]
    lqq = np.log(qq)
    def f2(x, Q2):
        lq = 0.5 * math.log(min(max(Q2 + 1.2, Q_LO ** 2), 100.0 ** 2))
        v = np.array([np.interp(np.log(x), lx_, t_) for lx_, t_ in tabs])
        return Q2 / (Q2 + 0.6) * np.array([np.interp(lq, lqq, v[:, j]) for j in range(v.shape[1])])
    out = []
    for E in Es:
        S = 2 * M * E
        if S + M ** 2 <= W_TH2:
            out.append(1.0); continue
        Qe = np.exp(np.linspace(math.log(Q2_FLOOR), math.log(max(S, Q2_FLOOR * 1.01)), 300))
        tau = Qe / (4 * M * M); GE = 1 / (1 + Qe / DIPOLE_L2) ** 2; GM = MU_P * GE; y = Qe / S
        el = np.trapz(((1 - y) * (GE ** 2 + tau * GM ** 2) / (1 + tau) + y * y / 2 * GM ** 2) / Qe, np.log(Qe))
        dis = rest = 0.0
        lq2s = np.linspace(math.log(Q2_FLOOR), math.log(max(S, Q2_FLOOR * 1.01)), 60)
        for lq2 in lq2s:
            Q2 = math.exp(lq2); xmin = Q2 / S; xmax = Q2 / (Q2 + W_TH2 - M ** 2)
            if xmin >= xmax:
                continue
            xs_ = np.exp(np.linspace(math.log(xmin), math.log(xmax), 50))
            yy = Q2 / (xs_ * S); W2 = M * M + Q2 * (1 - xs_) / xs_
            d = (1 - yy + yy * yy / 2) * f2(xs_, Q2) / Q2
            m = (W2 >= 4) & (Q2 >= 1)
            dis += np.trapz(np.where(m, d, 0), np.log(xs_)) * (lq2s[1] - lq2s[0])
            rest += np.trapz(np.where(m, 0, d), np.log(xs_)) * (lq2s[1] - lq2s[0])
        out.append(1 - dis / (el + dis + rest))
    return np.array(out)

# ================================================================ the event
LA = math.log1p(E_TOP / E_E0)
LU = f"({LA:.5f}*(min(max((t-{E_UP0:g})/{E_RAMP:g},0),1)-min(max((t-{E_DN0:g})/{E_RAMP:g},0),1)))"   # log(1 + E/E0)(t)
def e_of_t(t):
    l_ = LA * (min(max((t - E_UP0) / E_RAMP, 0), 1) - min(max((t - E_DN0) / E_RAMP, 0), 1))
    return E_E0 * math.expm1(max(l_, 0.0))

def box(a, b, thick, color):
    """A thin square box from a to b (static lines draw as flat ribbons, which twist toward the camera)."""
    a, b = np.array(a, float), np.array(b, float); d = (b - a) / np.linalg.norm(b - a); h = thick / 2
    e1 = np.cross(d, [1.0, 0, 0] if abs(d[0]) < 0.9 else [0, 1.0, 0]); e1 /= np.linalg.norm(e1); e2 = np.cross(e1, d)
    cs = [h * (c1 * e1 + c2 * e2) for c1, c2 in ((1, 1), (1, -1), (-1, -1), (-1, 1))]
    return {"type": "hexahedron", "position": [0, 0, 0], "rotation": [0, 0, 0], "color": color,
            "vertices": [[round(float(v), 4) for v in p] for p in [a + c for c in cs] + [b + c for c in cs]]}

def scan_event(unpol, polar, wsig, eps, spins, seed):
    rng = np.random.default_rng(seed)
    objs = []
    # whole-proton glow: a point charge that grows into the 0.84 fm proton as the elastic probe resolves it (1 - G^2
    # at the largest elastic Q^2), opacity = the share of collisions that are not parton scatterings
    us = np.linspace(0, 1, 25); sh = nonparton_share(unpol, E_E0 * np.expm1(LA * us)); cf = np.polyfit(us, sh, 4)
    share = "(" + "+".join(f"({c:.6f})*({LU}/{LA:.5f})**{4 - i}" for i, c in enumerate(cf)) + ")"
    ef = f"({E_E0:.5f}*(exp({LU})-1))"
    g2 = f"(1+(4*{ef}**2/(1+2*{ef}/{M:.5f}))/{DIPOLE_L2})**(-4)"
    grow = f"((0.12+1.56*(1-{g2}))/1.68)"
    objs.append({"type": "spheroid", "time": [0, E_T], "size": f"(0.12+1.56*(1-{g2}))", "glow": f"(1-{g2})", "draw_order": 2,
                 "color": [1.0, 1.0, 1.0, f"{AMP}*{share}"], "position": ["0", "0", "0"]})
    if spins:   # the proton's spin (+y), growing with the proton: shaft and cone head
        objs.append({"type": "curve", "thickness": f"0.03*{grow}", "color": [1.0, 1.0, 1.0, 1.0],
                     "position": ["0", f"-1.5*{grow}+s*(2.8*{grow})", "0"], "segment": 1e9, "time": [-1e30, 1e30]})
        objs.append({"type": "tube", "sides": 20, "rotation": [90, 45, 0], "color": [1.0, 1.0, 1.0, 1.0],
                     "position": ["0", f"1.5*{grow}", "0"],
                     "profile": [[0, 0], [f"0.2*{grow}", f"0.2*{grow}*tan(38.5801*PI/360)"], [f"0.2*{grow}", 0]]})
    # parton tables over x and Q
    xp = np.exp(np.linspace(math.log(Q2_FLOOR / (2 * M * E_TOP)), math.log(0.995), 400))
    qg = np.exp(np.linspace(math.log(Q_LO), math.log(math.sqrt(2 * M * E_TOP)), 40)); q2g = qg ** 2; lq2g = np.log(q2g)
    grids = [unpol.at(float(q)) for q in qg]
    def table(key, mult=1.0):                    # number density per dx, [Q, x]; gluon -> GBW below the data edge
        out = []
        for xg, xf in grids:
            m = (xg > 1e-9) & (xg < 0.999)
            out.append(np.clip(np.interp(xp, xg[m], COMBO[key]({k: v[m] for k, v in xf.items()}) / xg[m]), 0, None))
        d = np.array(out) * mult
        if key == "g":
            w = gbw_weight(xp[None, :], q2g[:, None]); d = (1 - w) * d + w * mult * gbw_xg(xp[None, :], q2g[:, None]) / xp[None, :]
        return d
    if spins:
        qpol = np.exp(np.linspace(0, math.log(300.0), 14)); polg = [polar.at(float(q)) for q in qpol]
    # drawn lifetime: light-front lifetime 2 x M hbar / k_T^2, compressed on a log scale into TAU_FLOOR..TAU_CAP
    def traw(nm, x, q2):
        return 2 * x * M * HBAR_T / np.maximum(kt2_q(nm, x, q2), q2)
    xx = np.exp(np.linspace(math.log(xp[0]), math.log(0.9), 60))
    lo = min(float(traw(n, xx, np.minimum(2 * M * E_SLAC * xx, 40.0)).min()) for n in NAMES)
    hi = max(float(traw(n, xx, np.full_like(xx, Q2_FLOOR)).max()) for n in NAMES)
    al = math.log(TAU_CAP / TAU_FLOOR) / math.log(hi / lo)
    tdisp = lambda nm, x, q2: float(np.clip(TAU_CAP * (traw(nm, np.array([x]), np.array([q2]))[0] / hi) ** al, TAU_FLOOR, TAU_CAP))
    # each parton's k_T: intrinsic share at the lowest scale, the rest from the LO real-emission (splitting) rate
    tab = {k: table(k) for k in COMBO}
    Z = xp[:, None] / xp[None, :]; dly = np.gradient(np.log(xp)); up = Z < 1 - 1e-9; soft = up & (Z <= 0.95)
    with np.errstate(divide="ignore", invalid="ignore"):
        Kqq = np.where(soft, (1 + Z ** 2) / (1 - Z), 0) * dly[None, :]
        Kqg = np.where(up, Z ** 2 + (1 - Z) ** 2, 0) * dly[None, :]
        Kgq = np.where(up, (1 + (1 - Z) ** 2) / Z, 0) * dly[None, :]
        Kgg = np.where(soft, 2 * (Z / (1 - Z) + (1 - Z) / Z + Z * (1 - Z)), 0) * dly[None, :]
    CF, CA, TR = 4 / 3, 3.0, 0.5
    conv = lambda K, f: (K @ f.T).T
    qall = tab["u_v"] + tab["d_v"] + 2 * tab["ubar"] + 2 * tab["dbar"] + tab["s"]
    gains = {"u_v": CF * conv(Kqq, tab["u_v"]), "d_v": CF * conv(Kqq, tab["d_v"]),
             "ubar": CF * conv(Kqq, tab["ubar"]) + TR * conv(Kqg, tab["g"]),
             "dbar": CF * conv(Kqq, tab["dbar"]) + TR * conv(Kqg, tab["g"]),
             "s": CF * conv(Kqq, tab["s"]) + 2 * TR * conv(Kqg, tab["g"]),
             "g": CA * conv(Kgg, tab["g"]) + CF * conv(Kgq, qall)}
    als = 12 * math.pi / (25 * np.log(np.maximum(q2g, 1.5) / 0.04)) / (2 * math.pi)
    gains = {k: np.clip(v, 0, None) * als[:, None] for k, v in gains.items()}
    counts = {}
    for label, key, mult, col, fl, nm in SPECIES:
        dens, gain = table(key, mult), gains[key] * mult
        def col_at(x, a=dens):
            j = min(max(int(np.searchsorted(xp, x)), 1), len(xp) - 1); w = (x - xp[j - 1]) / (xp[j] - xp[j - 1])
            return a[:, j - 1] * (1 - w) + a[:, j] * w
        def n_res(x, q2r):                     # how many such partons a probe of resolution q2r resolves, per dx
            return float(np.interp(math.log(min(max(q2r, q2g[0]), q2g[-1])), lq2g, col_at(x)))
        def kt_draw(x, q2r):
            gc = col_at(x, gain); lr = math.log(max(q2r, q2g[0])); i_ = int(np.searchsorted(lq2g, lr))
            lqs = list(lq2g[:i_]) + [lr]; gq = list(gc[:i_]) + [float(np.interp(lr, lq2g, gc))]
            w = np.array([col_at(x)[0]] + [0.5 * (gq[k + 1] + gq[k]) * (lqs[k + 1] - lqs[k]) for k in range(len(lqs) - 1)])
            if w.sum() <= 0:
                return Q2_FLOOR
            k = int(rng.choice(len(w), p=w / w.sum()))
            if k == 0:
                return float(np.clip(-math.log(1 - rng.random()) * kt2_q(nm, x, q2g[0]), Q2_FLOOR, q2g[0]))
            return math.exp(lqs[k - 1] + rng.random() * (lqs[k] - lqs[k - 1]))
        # envelope W(x): the most resolvable at any energy up to the top; x drawn from it, kept by N(x, E)/W(x)
        W = np.array([max([d for d, q2 in zip(dens[:, i], q2g) if q2 <= max(2 * M * E_TOP * xv, q2g[0])] or [dens[0, i]])
                      for i, xv in enumerate(xp)])
        cdf = np.concatenate([[0], np.cumsum(0.5 * (W[1:] + W[:-1]) * np.diff(xp))]); cdf /= cdf[-1]
        WI = float(np.trapz(W, xp)); valence = key in ("u_v", "d_v")
        n_slot = (2 if key == "u_v" else 1) if valence else max(1, math.ceil(WI))   # valence: exactly 2 u + 1 d
        acc = 1.0 if valence else WI / n_slot
        def reach(x, E):                       # resolution range at this x: proton size .. 2 M E x, above threshold
            lo_ = max(Q2_FLOOR, (W_TH2 - M ** 2) * x / (1 - x)); hi_ = 2 * M * E * x
            return (lo_, hi_) if hi_ > lo_ else None
        shown = 0
        for _slot in range(n_slot):
            t = rng.random() * E_T; tend = t + E_T; lives = []
            while t < tend:                     # back-to-back lives; births ~ 1/tau so presence follows W(x)
                while True:
                    x = float(np.interp(rng.random(), cdf, xp)); rg = reach(x, e_of_t(t % E_T))
                    if valence:                 # always present once resolvable: redraw until accepted
                        for _ in range(300):
                            if rg and rng.random() < n_res(x, rg[1]) / max(np.interp(x, xp, W), 1e-30):
                                break
                            x = float(np.interp(rng.random(), cdf, xp)); rg = reach(x, e_of_t(t % E_T))
                        else:
                            rg = None
                    q2 = kt_draw(x, rg[1]) if rg else Q2_FLOOR
                    du = tdisp(nm, x, q2)
                    if rng.random() < TAU_FLOOR / du:
                        break
                lives.append((t, du, x, q2, rg)); t += du
            for t0, du, x, q2, rg in lives:
                if not rg or (not valence and rng.random() > acc * n_res(x, rg[1]) / max(np.interp(x, xp, W), 1e-30)):
                    continue
                Wm = math.sqrt(M * M + rg[1] * (1 - x) / x)
                amp = AMP * q2 / (q2 + M_RHO2) * float(smoothstep(1.8, 2.2, Wm))   # parton-view accuracy, above resonances
                if amp < 0.01:
                    continue
                q = math.sqrt(q2)
                r = rng.normal(size=3) * math.sqrt(b2_fm2(nm, x) / 2)
                p_hat = directions(rng, r, eps[fl])
                k = float(np.linalg.norm(rng.normal(size=3) * math.sqrt(kt2_q(nm, x, q2) / 2)))
                v = C * k / math.hypot(k, mass_q(nm, q)) * p_hat
                size = round(min(max(2 * HBARC / q, 0.04), 1.68), 3)            # transverse extent 2 hbar c / k_T
                glow = round(min(max(math.log(X_LOC / x) / math.log(X_LOC / X_GLOWMIN), 0.0), 1.0), 3)   # x as edge softness
                if spins:   # spin measured along a random axis n: +n with chance (1 + P.n)/2, P = w (Delta q / q) y_hat
                    j = min(int(np.searchsorted(qpol, min(max(q, 1.0), qpol[-1]))), len(qpol) - 1)
                    xP, fP = polg[j]; xg, xf = grids[int(np.argmin(abs(qg - max(q, Q_LO))))]
                    dq, qq = np.interp(x, xP, COMBO[key](fP)), np.interp(x, xg, COMBO[key](xf))
                    ratio = float(np.clip(dq / qq if qq > 0 else 0, -1, 1)) * wsig(key, j, x)
                    n_ = rng.normal(size=3); n_ /= np.linalg.norm(n_)
                    dsp = (1 if rng.random() < (1 + ratio * n_[1]) / 2 else -1) * n_
                    e1 = np.cross(dsp, [1.0, 0, 0] if abs(dsp[0]) < 0.9 else [0, 0, 1.0]); e1 /= np.linalg.norm(e1); e2 = np.cross(e1, dsp)
                    L = min(max(0.75 * size, 0.09), 0.3); a0 = 0.022
                    head = [[round(float(c), 4) for c in vv] for vv in
                            [(-a0) * dsp + a0 * (c1 * e1 + c2 * e2) for c1, c2 in ((1, 1), (-1, 1), (-1, -1), (1, -1))] + [1.6 * a0 * dsp] * 4]
                t0 %= E_T
                x0 = r - v * (t0 + du / 2)
                for a, b in ([(t0, t0 + du)] if t0 + du <= E_T else [(t0, E_T), (0, t0 + du - E_T)]):   # wraps the loop
                    xs0, t0s = (x0, t0) if a >= t0 else (x0 + v * E_T, t0 - E_T)
                    fade = f"w0({amp:.3f},{t0s:.3f},{du:.3f})"
                    tm = [round(a, 3), round(b, 3)]
                    objs.append({"type": "spheroid", "time": tm, "size": size, "glow": glow, "color": list(col) + [fade],
                                 "position": [f"{xs0[i]:.3f}{v[i]:+.4f}*t" for i in range(3)]})
                    if spins:
                        at = lambda kk: [f"{xs0[i] + kk * dsp[i]:.3f}{v[i]:+.4f}*t" for i in range(3)]
                        objs.append({"type": "curve", "thickness": 0.012, "color": list(col) + [fade], "time": tm, "segment": 1e9,
                                     "position": [f"{p}+s*({0.8 * L * dsp[i]:.4f})" for i, p in enumerate(at(-L / 2))]})
                        objs.append({"type": "hexahedron", "position": at(0.3 * L), "rotation": [0, 0, 0],
                                     "color": list(col) + [fade], "time": tm, "vertices": head})
                shown += 1
        counts[label] = (n_slot, shown)
    # gauge: log(1 + E/E0) / log(1 + E_TOP/E0), one tick per decade from 1 GeV to 1e6 GeV, and the bar at the current E
    GZ, Y0, DY = -2.8, -1.4, 3.0
    objs.append(box([0, Y0, GZ], [0, Y0 + DY, GZ], 0.02, [0.8, 0.8, 0.8, 0.7]))
    for k in range(7):
        y = Y0 + DY * math.log1p(10.0 ** k / E_E0) / LA
        objs.append(box([0, round(y, 4), GZ - 0.08], [0, round(y, 4), GZ + 0.08], 0.02, [0.8, 0.8, 0.8, 0.6]))
        objs.append({"type": "name_tag", "text": ("1 GeV", "10 GeV", "100 GeV", "1 TeV", "10 TeV", "100 TeV", "1 PeV")[k],
                     "position": [0, round(y, 4), round(GZ - 0.3, 4)]})   # the tick's label, beyond its outer end
    # the scale's heading: the beam energy that would give the same collision energy on a proton at rest; the top
    # of the scale is the EIC's electron-gold reach with gold's density folded in, not a beam energy (Sean 2026-12-29)
    objs.append({"type": "name_tag", "text": "Fixed-target equivalent energy", "position": [0, round(Y0 + DY + 0.3, 4), GZ]})
    objs.append({"type": "curve", "thickness": 0.07, "color": [1.0, 1.0, 1.0, 0.9], "segment": 1e9, "time": [-1e30, 1e30],
                 "position": ["0", f"{Y0}+s*({DY}*{LU}/{LA:.5f})", f"{GZ}"]})
    print(("polarized" if spins else "unpolarized") + ": slots, partons shown per species", counts, "objects", len(objs))
    return {"text": {"body": ("Polarized" if spins else "Unpolarized") + " proton: fixed-target equivalent energy, 0 to EIC e+Au and back"},
            "functions": {"w0(a0,a1,a2)": "a0*sin(PI*(t-a1)/a2)**2"}, "objects": objs}

# ================================================================ main
def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--pdf-dir", required=True, help="folder holding the unpacked LHAPDF sets")
    ap.add_argument("--pdf", default="CT18NNLO"); ap.add_argument("--pdf-low", default="JR14NNLO08VF")
    ap.add_argument("--pol", default="NNPDFpol11_100")
    ap.add_argument("--which", choices=("both", "polarized", "unpolarized"), default="both")
    ap.add_argument("--seed", type=int, default=2026122510, help="unpolarized seed; polarized uses seed + 1")
    ap.add_argument("--out", default="Proton_beam_scan.vworld.json")
    a = ap.parse_args()
    main_ = Grid(member(a.pdf_dir, a.pdf))
    low = None if a.pdf_low.lower() == "none" else Grid(member(a.pdf_dir, a.pdf_low))
    unpol = Unpolarized(main_, low)
    polar = Grid(member(a.pdf_dir, a.pol))
    reps = sorted(glob.glob(os.path.join(a.pdf_dir, a.pol, f"{a.pol}_[0-9][0-9][0-9][0-9].dat")))[1:]
    qpol = np.exp(np.linspace(0, math.log(300.0), 14))
    if a.which != "unpolarized" and reps:
        print(f"significance from {len(reps)} replicas of {a.pol}")
        vals = {k: [] for k in COMBO}; xs0 = None
        for p in reps:
            g = Grid(p)
            for k in COMBO:
                vals[k].append([COMBO[k](g.at(float(q))[1]) for q in qpol])
            xs0 = g.at(1.0)[0]
        W_ = {}
        for k in COMBO:
            v = np.array(vals[k]); mu, sd = v.mean(0), v.std(0)
            W_[k] = mu ** 2 / np.maximum(mu ** 2 + sd ** 2, 1e-300)
        wsig = lambda key, j, x: float(np.interp(x, xs0, W_[key][j]))
    else:
        if a.which != "unpolarized":
            print(f"WARNING: no replicas of {a.pol} found: polarizations drawn at full strength (w = 1)")
        wsig = lambda key, j, x: 1.0
    eps = orbital_bias(unpol, polar, np.random.default_rng(20261221))
    print("orbital bias eps:", {k: round(v, 3) for k, v in eps.items()})
    events = []
    if a.which in ("both", "polarized"):
        events.append(scan_event(unpol, polar, wsig, eps, True, a.seed + 1))
    if a.which in ("both", "unpolarized"):
        events.append(scan_event(unpol, polar, wsig, eps, False, a.seed))
    doc = {"header": {"version": "4.0.0", "title": "Proton beam energy scan"},
           "library": {"defaults": [{"units": {"length": "fm", "time": "ys", "energy": "GeV", "angle": "deg"}, "scale": 3e15},
                                    {"type": "events", "time_before": 0, "time_after": E_T, "speed": 0.2, "show_time": False},
                                    {"type": "spheroid", "glow": False}]},
           "events": events}
    with open(a.out, "w", encoding="utf-8") as f:
        json.dump(doc, f, separators=(",", ":"), ensure_ascii=False)
    print(a.out, os.path.getsize(a.out) // 1000, "kB")

if __name__ == "__main__":
    main()
