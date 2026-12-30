"""vformat: VIRTUE's 4.0.0 file translator, ported from C# to Python.

A port of the core's SceneFormat (Runtime/Shared/SceneFormat.cs), with the
pieces it calls (PathExpression's formulas, Rotation, EventHeaderMath's
units, MiniJson's numbers, SceneFiles' include paths) and the tour side of
Tours/TourData.cs (TourFile.FromTour): a 4.0.0 world (*.vworld.json) or tour
(*.vtour.json) read into the older internal layout the loader (and VIRTUE
Preview) reads.

    to_old_model(root, path, read_include)  -- SceneFormat.ToOldModel
    to_old_events(root, path, read_include) -- SceneFormat.ToOldEvents
    to_old_tour(root, path, read_include)   -- TourFile.FromTour (ScanEvents,
                                               ToOldTour and event picking)

root is the parsed file (load_json / read_json: numbers as floats, as
MiniJson parses them); path its full path; read_include(from_path, file)
returns (text, full_path) of an include (read_include below: relative to the
including file, "/" from the tree's root, .vworld.json only).

As in the C#, a translation changes the parsed root it is given (top-level
objects become the output objects, header numbers are worked out in place):
parse the file again (read_json) for each call, e.g. once for the model
side and once for the events side.

Numbers follow the C# exactly: doubles throughout, Unity's float
quaternions where the C# uses them (collections' and includes' rotations),
and C#'s "R" formatting where numbers are written into formula text.

CLI:  python vformat.py model|events|tour FILE OUT.json
"""

import json
import math
import os
import struct
import sys

__all__ = ["to_old_model", "to_old_events", "to_old_tour", "read_include", "load_json", "read_json",
           "FormatError", "warnings"]

sys.setrecursionlimit(max(sys.getrecursionlimit(), 20000))


class FormatError(ValueError):
    """C#'s FormatException: a load error, with the same message."""


# Debug.LogWarning messages (OldRefs), in order.
warnings = []


# ------------------------------------------------------------------ C# bits

_F32 = struct.Struct("<f")


def f32(x):
    """(float)x: a double rounded to single precision."""
    try:
        return _F32.unpack(_F32.pack(x))[0]
    except OverflowError:
        return math.copysign(math.inf, x)


def fmt_r(d):
    """double.ToString("R", InvariantCulture) as .NET Core 3.0+ writes it
    (the shortest round-trip digits; E notation below 1e-5 and from 1e15)."""
    if d != d:
        return "NaN"
    if d == math.inf:
        return "Infinity"
    if d == -math.inf:
        return "-Infinity"
    if d == 0:
        return "-0" if math.copysign(1.0, d) < 0 else "0"
    r = repr(d)
    neg = r.startswith("-")
    if neg:
        r = r[1:]
    exp = 0
    if "e" in r:
        r, e = r.split("e")
        exp = int(e)
    if "." in r:
        ip, fp = r.split(".")
    else:
        ip, fp = r, ""
    if ip.strip("0") == "":
        z = len(fp) - len(fp.lstrip("0"))
        digits = fp.lstrip("0")
        E = -(z + 1)
    else:
        ip = ip.lstrip("0")
        digits = ip + fp
        E = len(ip) - 1
    E += exp
    digits = digits.rstrip("0") or "0"
    if E < -5 + 1 or E >= 15:
        s = digits[0] + ("." + digits[1:] if len(digits) > 1 else "") + "E" + ("+" if E >= 0 else "-") + "%02d" % abs(E)
    elif E >= 0:
        if len(digits) <= E + 1:
            s = digits + "0" * (E + 1 - len(digits))
        else:
            s = digits[:E + 1] + "." + digits[E + 1:]
    else:
        s = "0." + "0" * (-E - 1) + digits
    return ("-" if neg else "") + s


def cs_str(v):
    """An object as C# string concatenation writes it."""
    if v is None:
        return ""
    if isinstance(v, bool):
        return "True" if v else "False"
    if isinstance(v, float):
        return fmt_r(v)
    if isinstance(v, str):
        return v
    if isinstance(v, list):
        return "System.Collections.Generic.List`1[System.Object]"
    if isinstance(v, dict):
        return "System.Collections.Generic.Dictionary`2[System.String,System.Object]"
    return str(v)


def cs_round(x, digits=0):
    """Math.Round(x, digits): halves to even, as .NET Core does it."""
    if digits == 0:
        if x != x or math.isinf(x):
            return x
        return math.copysign(float(round(x)), x)
    if not (abs(x) < 1e16):
        return x
    p = 10.0 ** digits
    v = x * p
    v = math.copysign(float(round(v)), v)
    return v / p


def cs_int(x):
    """(int)x for a double (.NET 9+: saturating, NaN 0)."""
    if x != x:
        return 0
    if x >= 2147483647.0:
        return 2147483647
    if x <= -2147483648.0:
        return -2147483648
    return int(x)


def _is_ws(c):
    return c.isspace()


def _ld(c):
    """char.IsLetterOrDigit."""
    return c.isalpha() or c.isdecimal()


def cs_try_parse(s):
    """double.TryParse(s, NumberStyles.Float, InvariantCulture): the number, or None."""
    t = s.strip()
    if not t:
        return None
    body = t
    sign = ""
    if body[0] in "+-":
        sign, body = body[0], body[1:]
    low = body.lower()
    if low in ("infinity", "\u221e"):
        return -math.inf if sign == "-" else math.inf
    if low == "nan":
        return math.nan
    i, n = 0, len(body)
    nd = 0
    while i < n and "0" <= body[i] <= "9":
        i += 1
        nd += 1
    if i < n and body[i] == ".":
        i += 1
        while i < n and "0" <= body[i] <= "9":
            i += 1
            nd += 1
    if nd == 0:
        return None
    if i < n and body[i] in "eE":
        j = i + 1
        if j < n and body[j] in "+-":
            j += 1
        k = j
        while k < n and "0" <= body[k] <= "9":
            k += 1
        if k == j:
            return None
        i = k
    if i != n:
        return None
    try:
        return float(sign + body)
    except ValueError:
        return None


def cs_eq(a, b):
    """object.Equals of two parsed values (a double and a bool are not equal)."""
    if type(a) is not type(b):
        return False
    if isinstance(a, float):
        return a == b or (a != a and b != b)
    return a == b


def _min(a, b):
    """Math.Min (double)."""
    if a != b:
        if a == a:
            return a if a < b else b
        return a
    return b if math.copysign(1.0, b) < 0 else a


def _max(a, b):
    """Math.Max (double)."""
    if a != b:
        if a == a:
            return a if b < a else b
        return a
    return a if math.copysign(1.0, b) < 0 else b


def _as_dict(v):
    return v if isinstance(v, dict) else None


def _as_list(v):
    return v if isinstance(v, list) else None


def _as_str(v):
    return v if isinstance(v, str) else None


# ------------------------------------------------------------- Unity math

def _qmul(a, b):
    """Unity's Quaternion * Quaternion, in floats. (x, y, z, w)."""
    ax, ay, az, aw = a
    bx, by, bz, bw = b
    x = f32(f32(f32(f32(aw * bx) + f32(ax * bw)) + f32(ay * bz)) - f32(az * by))
    y = f32(f32(f32(f32(aw * by) + f32(ay * bw)) + f32(az * bx)) - f32(ax * bz))
    z = f32(f32(f32(f32(aw * bz) + f32(az * bw)) + f32(ax * by)) - f32(ay * bx))
    w = f32(f32(f32(f32(aw * bw) - f32(ax * bx)) - f32(ay * by)) - f32(az * bz))
    return (x, y, z, w)


def _qrot(q, p):
    """Unity's Quaternion * Vector3, in floats."""
    qx, qy, qz, qw = q
    px, py, pz = p
    x = f32(qx * 2.0)
    y = f32(qy * 2.0)
    z = f32(qz * 2.0)
    xx = f32(qx * x)
    yy = f32(qy * y)
    zz = f32(qz * z)
    xy = f32(qx * y)
    xz = f32(qx * z)
    yz = f32(qy * z)
    wx = f32(qw * x)
    wy = f32(qw * y)
    wz = f32(qw * z)
    rx = f32(f32(f32(f32(1.0 - f32(yy + zz)) * px) + f32(f32(xy - wz) * py)) + f32(f32(xz + wy) * pz))
    ry = f32(f32(f32(f32(xy + wz) * px) + f32(f32(1.0 - f32(xx + zz)) * py)) + f32(f32(yz - wx) * pz))
    rz = f32(f32(f32(f32(xz - wy) * px) + f32(f32(yz + wx) * py)) + f32(f32(1.0 - f32(xx + yy)) * pz))
    return (rx, ry, rz)


def _axis(ax, ay, az, a):
    s = math.sin(a / 2)
    return (f32(ax * s), f32(ay * s), f32(az * s), f32(math.cos(a / 2)))


def _euler(x, y, z):
    """TestMath.Euler (the harness's stand-in for Quaternion.Euler: Z, then X, then Y)."""
    d = math.pi / 180.0
    qx = _axis(1.0, 0.0, 0.0, x * d)
    qy = _axis(0.0, 1.0, 0.0, y * d)
    qz = _axis(0.0, 0.0, 1.0, z * d)
    return _qmul(_qmul(qy, qx), qz)


def _angles(q):
    """TestMath.Angles (q.eulerAngles)."""
    x, y, z, w = q
    sx = 2 * (w * x - y * z)
    sx = max(-1.0, min(1.0, sx))
    ex = math.asin(sx)
    ey = math.atan2(2 * (w * y + x * z), 1 - 2 * (x * x + y * y))
    ez = math.atan2(2 * (w * z + x * y), 1 - 2 * (x * x + z * z))
    r = 180.0 / math.pi

    def F(v):
        v *= r
        v = math.fmod(v, 360)
        if v < 0:
            v += 360
        return f32(v)
    return (F(ex), F(ey), F(ez))


# ------------------------------------------------------------- Rotation.cs

def rot_matrix(xDeg, yDeg, zDeg):
    a, b, c = xDeg * math.pi / 180.0, yDeg * math.pi / 180.0, zDeg * math.pi / 180.0
    ca, sa, cb, sb, cc, sc = math.cos(a), math.sin(a), math.cos(b), math.sin(b), math.cos(c), math.sin(c)
    return [cb * cc + sb * sa * sc, -cb * sc + sb * sa * cc, sb * ca,
            ca * sc, ca * cc, -sa,
            -sb * cc + cb * sa * sc, sb * sc + cb * sa * cc, cb * ca]


def rot_mul(p, q):
    r = [0.0] * 9
    for i in range(3):
        for j in range(3):
            r[3 * i + j] = p[3 * i] * q[j] + p[3 * i + 1] * q[3 + j] + p[3 * i + 2] * q[6 + j]
    return r


def rot_is_identity(m):
    for i in range(9):
        if abs(m[i] - (1.0 if i % 4 == 0 else 0.0)) > 1e-12:
            return False
    return True


def rot_in_file(m):
    r = list(m)
    r[1] = -r[1]
    r[2] = -r[2]
    r[3] = -r[3]
    r[6] = -r[6]
    return r


def _place_from(d):
    if d is None:
        return None
    rl = d.get("rot")
    ol = d.get("off")
    if not (isinstance(rl, list) and len(rl) == 9) or not (isinstance(ol, list) and len(ol) == 3):
        return None
    pv = d.get("per")
    sv = d.get("s")
    p = {"per": pv if isinstance(pv, float) else 1.0, "s": sv if isinstance(sv, float) else 1.0,
         "rot": [x if isinstance(x, float) else 0.0 for x in rl],
         "off": [x if isinstance(x, float) else 0.0 for x in ol]}
    return p


def rot_compose(per, s, rot, off, inner):
    p = _place_from(inner) if inner is not None else None
    if p is not None:
        f = rot_in_file(rot)
        o2 = [0.0] * 3
        po = p["off"]
        for i in range(3):
            o2[i] = off[i] + s * (f[3 * i] * po[0] + f[3 * i + 1] * po[1] + f[3 * i + 2] * po[2])
        per *= p["per"]
        rot = rot_mul(rot, p["rot"])
        off = o2
        s *= p["s"]
    return {"per": per, "s": s, "rot": [x for x in rot], "off": [off[0], off[1], off[2]]}


# ------------------------------------------------------ EventHeaderMath.cs

_SI = {"q": -30, "r": -27, "y": -24, "z": -21, "a": -18, "f": -15, "p": -12, "n": -9, "u": -6, "\u00b5": -6,
       "\u03bc": -6, "m": -3, "c": -2, "d": -1, "": 0, "da": 1, "h": 2, "k": 3, "M": 6, "G": 9,
       "T": 12, "P": 15, "E": 18, "Z": 21, "Y": 24, "R": 27, "Q": 30}


def _pow(a, b):
    """Math.Pow."""
    try:
        return math.pow(a, b)
    except OverflowError:
        odd = b == b and not math.isinf(b) and float(b).is_integer() and int(b) % 2 == 1
        return -math.inf if (a < 0 and odd) else math.inf
    except (ValueError, ZeroDivisionError):
        if a == 0 and b < 0:
            odd = not math.isinf(b) and float(b).is_integer() and int(b) % 2 == 1
            return -math.inf if (odd and math.copysign(1.0, a) < 0) else math.inf
        return math.nan


def _si_prefixed(unit, symbol, shift):
    if not unit.endswith(symbol):
        return False, 1.0
    pre = unit[:len(unit) - len(symbol)]
    if pre not in _SI:
        return False, 1.0
    p = _SI[pre] + shift
    return True, (_pow(10.0, p) if p >= 0 else 1.0 / _pow(10.0, -p))


def length_unit_to_metres(unit):
    u = (unit or "").strip()
    ok, m = _si_prefixed(u, "m", 0)
    if ok:
        return True, m
    low = u.lower()
    table = {"fm": 1e-15, "fermi": 1e-15, "um": 1e-6, "\u00b5m": 1e-6, "\u03bcm": 1e-6, "a": 1e-10, "angstrom": 1e-10,
             "\u00e5": 1e-10, "nm": 1e-9, "mm": 1e-3, "cm": 1e-2, "m": 1.0, "km": 1e3, "au": 1.495978707e11,
             "ly": 9.4607304725808e15, "pc": 3.0856775814913673e16, "kpc": 3.0856775814913673e19,
             "mpc": 3.0856775814913673e22}
    if low in table:
        return True, table[low]
    return False, 1.0


def length_unit_to_scale(unit):
    """EventHeaderMath.LengthUnitToScale: a float."""
    return f32(length_unit_to_metres(unit)[1])


def time_unit_to_ns(unit):
    u = (unit or "").strip()
    ok, v = _si_prefixed(u, "s", 9)
    if ok:
        return True, v
    table = {"fm/c": 1e-15 / 299792458.0 * 1e9, "": 1.0, "min": 60e9, "h": 3600e9, "d": 86400e9, "day": 86400e9,
             "yr": 365.25 * 86400e9, "y": 365.25 * 86400e9, "kyr": 365.25 * 86400e12, "Myr": 365.25 * 86400e15,
             "Gyr": 365.25 * 86400e18}
    if u in table:
        return True, table[u]
    return False, 1e9


# --------------------------------------------------------- PathExpression

def _sin(x):
    try:
        return math.sin(x)
    except ValueError:
        return math.nan


def _cos(x):
    try:
        return math.cos(x)
    except ValueError:
        return math.nan


def _tan(x):
    try:
        return math.tan(x)
    except ValueError:
        return math.nan


def _asin(x):
    try:
        return math.asin(x)
    except ValueError:
        return math.nan


def _acos(x):
    try:
        return math.acos(x)
    except ValueError:
        return math.nan


def _sinh(x):
    try:
        return math.sinh(x)
    except OverflowError:
        return math.copysign(math.inf, x)


def _cosh(x):
    try:
        return math.cosh(x)
    except OverflowError:
        return math.inf


def _exp(x):
    try:
        return math.exp(x)
    except OverflowError:
        return math.inf


def _log(x):
    if x != x:
        return x
    if x == 0:
        return -math.inf
    if x < 0:
        return math.nan
    return math.log(x)


def _log10(x):
    if x != x:
        return x
    if x == 0:
        return -math.inf
    if x < 0:
        return math.nan
    return math.log10(x)


def _sqrt(x):
    if x != x:
        return x
    if x < 0:
        return math.nan
    return math.sqrt(x)


def _floor(x):
    if x != x or math.isinf(x):
        return x
    r = float(math.floor(x))
    return math.copysign(r, x) if r == 0 else r


def _ceil(x):
    if x != x or math.isinf(x):
        return x
    r = float(math.ceil(x))
    return math.copysign(r, x) if r == 0 else r


def _trunc(x):
    if x != x or math.isinf(x):
        return x
    r = float(math.trunc(x))
    return math.copysign(r, x) if r == 0 else r


def _acosh(x):
    try:
        return math.acosh(x)
    except ValueError:
        return math.nan


def _atanh(x):
    if x == 1:
        return math.inf
    if x == -1:
        return -math.inf
    try:
        return math.atanh(x)
    except ValueError:
        return math.nan


def _cbrt(x):
    return math.cbrt(x)


def _sign(x):
    return 1.0 if x > 0 else (-1.0 if x < 0 else x)


def _expm1(x):
    u = _exp(x)
    if u == 1.0:
        return x
    um1 = u - 1.0
    if um1 == -1.0:
        return -1.0
    return _div(um1 * x, _log(u))


def _log1p(x):
    u = 1.0 + x
    if u == 1.0:
        return x
    return _div(_log(u) * x, u - 1.0)


_LN2 = math.log(2)


def _log2(x):
    r = _log(x) / _LN2
    n = cs_round(r)
    return n if abs(r - n) < 1e-9 and _pow(2.0, n) == x else r


def _jsround(x):
    f = _floor(x)
    return f + 1 if x - f >= 0.5 else f


def _div(a, b):
    if b == 0:
        if a != a or a == 0:
            return math.nan
        return math.copysign(math.inf, a) * math.copysign(1.0, b)
    return a / b


def _atan2(a, b):
    return math.atan2(a, b)


_UNARY = ["sin", "cos", "tan", "asin", "acos", "atan", "sinh", "cosh", "tanh",
          "exp", "log", "", "log10", "sqrt", "abs", "sign", "floor", "ceil",
          "acosh", "asinh", "atanh", "cbrt", "expm1", "log1p", "log2", "round", "trunc", "fround"]
# (number 11 is unused: "" is no name)
_UNARY_FN = [_sin, _cos, _tan, _asin, _acos, math.atan, _sinh, _cosh, math.tanh,
             _exp, _log, _log, _log10, _sqrt, math.fabs, _sign, _floor, _ceil,
             _acosh, math.asinh, _atanh, _cbrt, _expm1, _log1p, _log2, _jsround, _trunc, f32]
_MATH_CONSTANTS = {"E": math.e, "LN10": math.log(10), "LN2": math.log(2), "LOG10E": 1 / math.log(10),
                   "LOG2E": 1 / math.log(2), "PI": math.pi, "SQRT1_2": math.sqrt(0.5), "SQRT2": math.sqrt(2)}
_LANGUAGE = " (formulas can use JavaScript's Math functions and constants)"

# Nodes (tuples): ("c", v)  ("t",)  ("n", name, pos)  ("neg", a)  ("bin", op, a, b)
#                 ("f1", fn, a)  ("f2", atan2, a, b)  ("mm", is_min, [args])


class _Parser:
    def __init__(self, text):
        self.text = text
        self.pos = 0

    def error(self, message):
        return FormatError(message + " at character " + str(self.pos + 1) + " of \"" + self.text + "\"")

    def at_end(self):
        return self.pos >= len(self.text)

    def skip_space(self):
        t = self.text
        while self.pos < len(t) and t[self.pos].isspace():
            self.pos += 1

    def accept(self, c):
        self.skip_space()
        if self.pos < len(self.text) and self.text[self.pos] == c:
            self.pos += 1
            return True
        return False

    def parse_expression(self):
        left = self.parse_term()
        while True:
            if self.accept("+"):
                left = ("bin", "+", left, self.parse_term())
            elif self.accept("-"):
                left = ("bin", "-", left, self.parse_term())
            else:
                return left

    def parse_term(self):
        left = self.parse_unary()
        while True:
            if self.accept("*"):
                left = ("bin", "*", left, self.parse_unary())
            elif self.accept("/"):
                left = ("bin", "/", left, self.parse_unary())
            else:
                return left

    def parse_unary(self):
        if self.accept("-"):
            return ("neg", self.parse_unary())
        if self.accept("+"):
            return self.parse_unary()
        return self.parse_power()

    def parse_power(self):
        b = self.parse_primary()
        if self.accept_power():
            return ("bin", "^", b, self.parse_unary())
        return b

    def accept_power(self):
        self.skip_space()
        t, p = self.text, self.pos
        if p + 1 < len(t) and t[p] == "*" and t[p + 1] == "*":
            self.pos += 2
            return True
        return False

    def parse_primary(self):
        self.skip_space()
        if self.at_end():
            raise self.error("formula ends too early")
        t = self.text
        c = t[self.pos]
        if c == "(":
            self.pos += 1
            inner = self.parse_expression()
            if not self.accept(")"):
                raise self.error("missing ')'")
            return inner
        if c.isdecimal() or c == ".":
            return ("c", self.read_number())
        if c.isalpha() or c == "_":
            start = self.pos
            while self.pos < len(t) and (_ld(t[self.pos]) or t[self.pos] == "_"):
                self.pos += 1
            if self.pos - start == 1 and c == "t":
                after = self.pos
                self.skip_space()
                call = self.pos < len(t) and t[self.pos] == "("
                self.pos = after
                if not call:
                    return ("t",)
            name = t[start:self.pos]
            if name == "Math" and self.pos + 1 < len(t) and t[self.pos] == "." and (t[self.pos + 1].isalpha() or t[self.pos + 1] == "_"):
                self.pos += 1
                after = self.pos
                while self.pos < len(t) and (_ld(t[self.pos]) or t[self.pos] == "_"):
                    self.pos += 1
                name = t[after:self.pos]
            if self.accept("("):
                return self.parse_call(name, start)
            return ("n", name, start)
        raise self.error("unexpected '" + c + "'")

    def parse_call(self, name, name_start):
        args = []
        if not self.accept(")"):
            while True:
                args.append(self.parse_expression())
                if not self.accept(","):
                    break
            if not self.accept(")"):
                raise self.error("missing ')' after the arguments of " + name)
        written = name
        if name in _UNARY:
            if len(args) != 1:
                self.pos = name_start
                raise self.error(written + " takes 1 argument")
            return ("f1", _UNARY.index(name), args[0])
        if name in ("atan2", "pow"):
            if len(args) != 2:
                self.pos = name_start
                raise self.error(written + " takes 2 arguments")
            return ("f2", name == "atan2", args[0], args[1])
        if name in ("min", "max"):
            if len(args) < 1:
                self.pos = name_start
                raise self.error(written + " takes 1 or more arguments")
            if len(args) == 1:
                return args[0]
            return ("mm", name == "min", args)
        if name == "hypot":
            if len(args) == 0:
                return ("c", 0.0)
            if len(args) == 1:
                return ("f1", _UNARY.index("abs"), args[0])
            s = None
            for a in args:
                sq = ("bin", "*", a, a)
                s = sq if s is None else ("bin", "+", s, sq)
            return ("f1", _UNARY.index("sqrt"), s)
        if name == "smoothstep":
            if len(args) != 3:
                self.pos = name_start
                raise self.error(name + " takes 3 arguments (a, b, x)")
            a, b, x = args
            s = ("mm", True, [("c", 1.0), ("mm", False, [("c", 0.0), ("bin", "/", ("bin", "-", x, a), ("bin", "-", b, a))])])
            return ("bin", "*", ("bin", "*", s, s), ("bin", "-", ("c", 3.0), ("bin", "*", ("c", 2.0), s)))
        self.pos = name_start
        raise self.error("unknown function '" + written + "'" + _LANGUAGE)

    def read_number(self):
        t = self.text
        start = self.pos
        p = start
        while p < len(t) and (t[p].isdecimal() or t[p] == "."):
            p += 1
        if p < len(t) and t[p] in "eE":
            q = p + 1
            if q < len(t) and t[q] in "+-":
                q += 1
            if q < len(t) and t[q].isdecimal():
                p = q
                while p < len(t) and t[p].isdecimal():
                    p += 1
        number = t[start:p]
        v = cs_try_parse(number) if number.strip() == number else None
        if v is None:
            self.pos = start
            raise self.error("bad number '" + number + "'")
        self.pos = p
        return v


_templates = {}


def _template(text):
    if text is None or text.strip() == "":
        raise FormatError("empty formula")
    tree = _templates.get(text)
    if tree is not None:
        return tree
    p = _Parser(text)
    tree = p.parse_expression()
    p.skip_space()
    if not p.at_end():
        raise p.error("unexpected '" + p.text[p.pos] + "'")
    if len(_templates) > 200000:
        _templates.clear()
    _templates[text] = tree
    return tree


_programs = {}


def _program(text, variable):
    """The template compiled to flat Python code: f(N, X, TV), its names."""
    key = (text, variable)
    got = _programs.get(key)
    if got is not None:
        return got
    tree = _template(text)
    lines = []
    names = []          # (name, pos) in the order the code uses them
    index = {}
    counter = [0]

    def new(expr):
        k = counter[0]
        counter[0] += 1
        lines.append("    v%d = %s" % (k, expr))
        return "v%d" % k

    time_is_arg = variable is None or variable == "t"
    stack = [(tree, 0)]
    # (iterative post-order, so deep formulas don't overflow)
    results = []
    while stack:
        node, state = stack.pop()
        kind = node[0]
        if kind == "c":
            results.append(repr(node[1]) if math.isfinite(node[1]) else ("float('%r')" % node[1]))
            continue
        if kind == "t":
            results.append("X" if time_is_arg else "TV")
            continue
        if kind == "n":
            name = node[1]
            if variable is not None and name == variable:
                results.append("X")
                continue
            if name not in index:
                index[name] = len(names)
                names.append((name, node[2]))
            else:
                names[index[name]] = (name, min(names[index[name]][1], node[2]))
            results.append("N[%d]" % index[name])
            continue
        if state == 0:
            stack.append((node, 1))
            if kind == "neg" or kind == "f1":
                stack.append((node[-1], 0))
            elif kind == "bin" or kind == "f2":
                stack.append((node[3], 0))
                stack.append((node[2], 0))
            elif kind == "mm":
                for a in reversed(node[2]):
                    stack.append((a, 0))
            continue
        if kind == "neg":
            a = results.pop()
            results.append(new("-" + a))
        elif kind == "f1":
            a = results.pop()
            results.append(new("_U[%d](%s)" % (node[1], a)))
        elif kind == "bin":
            b = results.pop()
            a = results.pop()
            op = node[1]
            if op == "/":
                results.append(new("_div(%s, %s)" % (a, b)))
            elif op == "^":
                results.append(new("_pow(%s, %s)" % (a, b)))
            else:
                results.append(new("%s %s %s" % (a, op, b)))
        elif kind == "f2":
            b = results.pop()
            a = results.pop()
            results.append(new(("_atan2(%s, %s)" if node[1] else "_pow(%s, %s)") % (a, b)))
        elif kind == "mm":
            n = len(node[2])
            args = results[-n:]
            del results[-n:]
            r = args[0]
            for x in args[1:]:
                r = new(("_min(%s, %s)" if node[1] else "_max(%s, %s)") % (r, x))
            results.append(r)
    src = "def _f(N, X, TV):\n" + "\n".join(lines) + ("\n" if lines else "") + "    return " + results[-1] + "\n"
    g = {"_div": _div, "_pow": _pow, "_U": _UNARY_FN, "_atan2": _atan2, "_min": _min, "_max": _max}
    exec(compile(src, "<formula>", "exec"), g)
    got = (g["_f"], names)
    if len(_programs) > 100000:
        _programs.clear()
    _programs[key] = got
    return got


def compile_formula(text, constants, variable=None, tv=0.0):
    """PathExpression.Compile: a function of t (or of `variable`, t being tv)."""
    f, names = _program(text, variable)
    vals = []
    missing = None
    for name, pos in names:
        if constants is not None and name in constants:
            vals.append(constants[name])
        elif name in _MATH_CONSTANTS:
            vals.append(_MATH_CONSTANTS[name])
        else:
            if missing is None or pos < missing[1]:
                missing = (name, pos)
            vals.append(0.0)
    if missing is not None:
        raise FormatError("unknown name '" + missing[0] + "'" + _LANGUAGE + " at character " + str(missing[1] + 1) +
                          " of \"" + text + "\"")
    return lambda x: f(vals, x, tv)


def is_linear_in(text, name):
    linear = _linear(_template(text), name)[1]
    return linear


def _linear(n, name):
    """(has the name, linear in it)."""
    kind = n[0]
    if kind == "n":
        return n[1] == name, True
    if kind == "neg":
        return _linear(n[1], name)
    if kind == "bin":
        inA, la = _linear(n[2], name)
        inB, lb = _linear(n[3], name)
        if not la or not lb:
            return inA or inB, False
        op = n[1]
        if op in "+-":
            return inA or inB, True
        if op == "*":
            return inA or inB, not (inA and inB)
        if op == "/":
            return inA or inB, not inB
        return inA or inB, not inA and not inB
    if kind == "f1":
        inA = _linear(n[2], name)[0]
        return inA, not inA
    if kind == "f2":
        inA = _linear(n[2], name)[0]
        inB = _linear(n[3], name)[0]
        return inA or inB, not inA and not inB
    if kind == "mm":
        anyin = False
        for a in n[2]:
            anyin |= _linear(a, name)[0]
        return anyin, not anyin
    return False, True


# ------------------------------------------------------------------ JSON

def load_json(text):
    """MiniJson.Parse: objects as dicts, arrays as lists, numbers as floats."""
    if text.startswith("\ufeff"):
        text = text[1:]
    return json.loads(text, parse_int=float, parse_constant=_bad_constant)


def _bad_constant(name):
    raise FormatError("Unexpected character '" + name[0] + "'")


def read_text(path):
    with open(path, "r", encoding="utf-8-sig") as f:
        return f.read()


def read_json(path):
    return load_json(read_text(path))


# ---------------------------------------------------- SceneFiles includes

SCENE_EXTENSION = ".vworld.json"


def _tree_root(path):
    d = os.path.dirname(os.path.abspath(path))
    while True:
        if os.path.basename(d).lower() == "streamingassets":
            return d
        up = os.path.dirname(d)
        if up == d:
            return None
        d = up


def resolve_include(from_path, file, root=None, _what="include"):
    """SceneFiles.Resolve: the full path an include names (the tree's root:
    the StreamingAssets folder above the including file, else its folder)."""
    if file is None or file.strip() == "":
        raise FormatError("an include has no \"file\"")
    f = file.strip()
    if "\0" in f or "\\" in f:
        raise FormatError(_what + " \"" + file + "\": paths use \"/\" only")
    if f.startswith("//") or (len(f) >= 2 and f[1] == ":" and f[0].isalpha()):
        raise FormatError(_what + " \"" + file + "\": not a path inside VIRTUE's folders")
    if _what == "include" and not f.lower().endswith(SCENE_EXTENSION):
        raise FormatError(_what + " \"" + file + "\": only world files (" + SCENE_EXTENSION + ") can be included")
    from_full = os.path.abspath(from_path)
    if root is None:
        root = _tree_root(from_full) or os.path.dirname(from_full)
    root = os.path.abspath(root)
    rel = os.path.relpath(from_full, root).replace("\\", "/")
    if rel.startswith(".."):
        raise FormatError(_what + " \"" + file + "\": the including file isn't in the app's or the data folder")
    rest = f
    named = False
    if rest.startswith("app:/"):
        named, rest = True, rest[5:]
    elif rest.startswith("user:/"):
        named, rest = True, rest[6:]
    parts = []
    if not named and not rest.startswith("/"):
        parts.extend(rel.split("/")[:-1])
    for seg in rest.split("/"):
        if seg == "" or seg == ".":
            continue
        if seg == "..":
            if not parts:
                raise FormatError(_what + " \"" + file + "\": goes above the root of its folder")
            parts.pop()
            continue
        if seg.startswith("."):
            raise FormatError(_what + " \"" + file + "\": hidden files and folders can't be included")
        parts.append(seg)
    full = os.path.abspath(os.path.join(root, *parts))
    if not os.path.isfile(full):
        raise FormatError(_what + " \"" + file + "\": no such file (" + full + ")")
    return full


IMAGE_EXTENSIONS = (".png", ".jpg", ".jpeg", ".bmp", ".tga", ".gif", ".psd", ".hdr")
IMAGE_EXTENSION_LIST = ".png, .jpg, .jpeg, .bmp, .tga, .gif, .psd, .hdr"


def is_image_path(path):
    return isinstance(path, str) and os.path.splitext(path)[1].lower() in IMAGE_EXTENSIONS


MODEL_EXTENSIONS = (".fbx", ".obj", ".gltf", ".glb", ".stl", ".ply", ".3mf", ".dae")
MODEL_EXTENSION_LIST = ".fbx, .obj, .gltf, .glb, .stl, .ply, .3mf, .dae"


def is_model_path(path):
    return isinstance(path, str) and os.path.splitext(path)[1].lower() in MODEL_EXTENSIONS


def resolve_model(from_path, file):
    """SceneFiles.ResolveModel: the full path a model object's "file" names (an include's rules)."""
    if file is None or file.strip() == "":
        raise FormatError("a 3D model needs a \"file\"")
    f = file.strip()
    if not is_model_path(f):
        raise FormatError("3D model \"" + file + "\": not a 3D model file VIRTUE reads (" + MODEL_EXTENSION_LIST + ")")
    if from_path is None:
        raise FormatError("3D model \"" + file + "\": the world isn't a file, so its 3D models can't be found")
    return resolve_include(from_path, f, _what="3D model")


def resolve_image(from_path, file):
    """SceneFiles.ResolveImage: the full path an image object's "file" names (an include's rules)."""
    if file is None or file.strip() == "":
        raise FormatError("an image needs a \"file\"")
    f = file.strip()
    if not is_image_path(f):
        raise FormatError("image \"" + file + "\": not a picture VIRTUE reads (" + IMAGE_EXTENSION_LIST + ")")
    if from_path is None:
        raise FormatError("image \"" + file + "\": the world isn't a file, so its pictures can't be found")
    return resolve_include(from_path, f, _what="image")


def image_size(full):
    """(width, height) in pixels of a picture, from its header (ImageFiles.Load decodes it whole)."""
    with open(full, "rb") as fh:
        data = fh.read(1 << 20)
    name = os.path.basename(full)
    try:
        if data[:8] == b"\x89PNG\r\n\x1a\n":
            return struct.unpack(">II", data[16:24])
        if data[:2] == b"BM":
            w, h = struct.unpack("<ii", data[18:26])
            return abs(w), abs(h)
        if data[:6] in (b"GIF87a", b"GIF89a"):
            return struct.unpack("<HH", data[6:10])
        if data[:4] == b"8BPS":
            h, w = struct.unpack(">II", data[14:22])
            return w, h
        if data[:2] == b"#?":
            for line in data.split(b"\n")[1:64]:
                p = line.split()
                if len(p) == 4 and p[0] in (b"-Y", b"+Y") and p[2] in (b"+X", b"-X"):
                    return int(p[3]), int(p[1])
        if data[:2] == b"\xff\xd8":
            i = 2
            while i + 9 < len(data):
                if data[i] != 0xFF:
                    i += 1
                    continue
                m = data[i + 1]
                if m in (0xD8, 0x01) or 0xD0 <= m <= 0xD7:
                    i += 2
                    continue
                ln = struct.unpack(">H", data[i + 2:i + 4])[0]
                if 0xC0 <= m <= 0xCF and m not in (0xC4, 0xC8, 0xCC):
                    h, w = struct.unpack(">HH", data[i + 5:i + 9])
                    return w, h
                i += 2 + ln
        if os.path.splitext(full)[1].lower() == ".tga" and len(data) >= 18:
            return struct.unpack("<HH", data[12:16])
    except struct.error:
        pass
    raise FormatError("image \"" + name + "\": isn't a picture VIRTUE can read")


def read_include(from_path, file):
    """The default include reader: (text, full path)."""
    full = resolve_include(from_path, file)
    return read_text(full), full


# ================================================================ SceneFormat

TRANSLATED = "_scene"
MAX_DEPTH = 8
FOREVER = 1e30
MAX_INCLUDE_DEPTH = 8
MOVING = "_moving"
MAX_PARTS = 2000000
GLOW_ONLY_MESSAGE = "glow is only for spheroids and curves"
PATH_OFFSET = "path_offset"


def is_scene(root):
    if root is None:
        return False
    if "library" in root or "objects" in root:
        return True
    h = root.get("header")
    if isinstance(h, dict) and "include" in h:
        return True
    ev = root.get("events")
    if isinstance(ev, list):
        for e in ev:
            if isinstance(e, dict):
                return "objects" in e
    return False


class _IdCache:
    """A dictionary by object identity (C#'s reference-keyed caches)."""

    def __init__(self):
        self.d = {}

    def get(self, key):
        got = self.d.get(id(key))
        return got[1] if got is not None else None

    def has(self, key):
        return id(key) in self.d

    def set(self, key, value):
        self.d[id(key)] = (key, value)

    def __len__(self):
        return len(self.d)

    def clear(self):
        self.d.clear()


# ------------------------------------------------------------ library

def _entry_has(e, tag):
    """(has, untagged)"""
    b = e.get("tags")
    untagged = "tags" not in e or b is None
    if untagged or tag is None:
        return False, untagged
    # (upper and lower case alike, as tours' references)
    if isinstance(b, str):
        return _same_ci(b.strip(), tag), untagged
    if isinstance(b, list):
        for x in b:
            if isinstance(x, str) and _same_ci(x.strip(), tag):
                return True, untagged
    return False, untagged


def _ci(s):
    """A key for C#'s OrdinalIgnoreCase (per character upper case)."""
    return "".join(c.upper() if len(c.upper()) == 1 else c for c in s) if not s.isascii() else s.upper()


def _same_ci(a, b):
    return a is not None and b is not None and _ci(a) == _ci(b)


class _CiSet:
    """A HashSet<string> with StringComparer.OrdinalIgnoreCase (insertion order kept)."""

    def __init__(self, items=None):
        self.d = {}
        if items is not None:
            self.update(items)

    def add(self, s):
        k = _ci(s)
        if k not in self.d:
            self.d[k] = s

    def update(self, items):
        for s in items:
            self.add(s)

    def __contains__(self, s):
        return _ci(s) in self.d

    def __iter__(self):
        return iter(list(self.d.values()))

    def __len__(self):
        return len(self.d)


def _field_keys(e):
    for k, v in e.items():
        if k == "type" or k == "tags":
            continue
        if k == "params" and isinstance(v, dict):
            for pk in v:
                yield "params." + pk
        elif k == "functions" and isinstance(v, dict):
            for fk in v:
                yield "functions." + _function_name(fk)
        else:
            yield k


def _function_of(fd, name):
    for k, v in fd.items():
        if _function_name(k) == name:
            return True, [k.replace(" ", ""), v]
    return False, None


def _field_of(e, k):
    if k.startswith("params."):
        p = e.get("params")
        if isinstance(p, dict) and k[7:] in p:
            return True, p[k[7:]]
        return False, None
    if k.startswith("functions."):
        f = e.get("functions")
        if isinstance(f, dict):
            return _function_of(f, k[10:])
        return False, None
    if k in e:
        return True, e[k]
    return False, None


def _same_value(a, b):
    if isinstance(a, list) and isinstance(b, list):
        if len(a) != len(b):
            return False
        for x, y in zip(a, b):
            if not _same_value(x, y):
                return False
        return True
    if isinstance(a, dict) and isinstance(b, dict):
        if len(a) != len(b):
            return False
        for k, v in a.items():
            if k not in b or not _same_value(v, b[k]):
                return False
        return True
    return cs_eq(a, b)


def _describe(e):
    t = ("type \"" + cs_str(e["type"]) + "\"") if "type" in e else None
    if "tags" not in e:
        g = None
    else:
        b = e["tags"]
        if isinstance(b, str):
            g = "tags \"" + b + "\""
        else:
            g = "tags [" + ", ".join("\"" + cs_str(x) + "\"" for x in b) + "]"
    return "{" + (t + ", " + g if t is not None and g is not None else (t if t is not None else (g if g is not None else ""))) + "}"


class _Library:
    def __init__(self, root):
        self.parameters = None
        self.entries = []
        self.eventsEntry = None
        self.collections = None
        self.matching = {}
        self.entryParams = _IdCache()
        self.ties = _IdCache()
        lib = _as_dict(root.get("library"))
        if lib is None:
            self.functions = _Functions(None)
            return
        self.parameters = _as_dict(lib.get("params"))
        self.collections = _as_dict(lib.get("collections"))
        self.functions = _Functions(_as_dict(lib.get("functions")))
        d = lib.get("defaults")
        if isinstance(d, list):
            for e in d:
                if not isinstance(e, dict):
                    raise FormatError("library.defaults: each entry must be an object")
                if "group" in e:
                    raise FormatError("library.defaults: \"group\" is now \"tags\"")
                if "tags" in e:
                    et = e["tags"]
                    if not isinstance(et, str) and not (isinstance(et, list) and len(et) > 0 and all(isinstance(x, str) for x in et)):
                        raise FormatError("library.defaults: an entry's \"tags\" must be a tag or a list of tags")
                if "type" in e and _as_str(e["type"]) == "events":
                    self.eventsEntry = e
                else:
                    self.entries.append(e)

    def members(self, name):
        if self.collections is None or name not in self.collections:
            return None
        d = self.collections[name]
        if isinstance(d, list):
            return d
        if isinstance(d, dict):
            return [d]
        raise FormatError("library.collections: \"" + name + "\" must be an object or a list of objects")

    def matching_(self, type_, tags):
        key = (type_ or "") + "\u0001" + ("" if tags is None else "\u0001".join(tags))
        found = self.matching.get(key)
        if found is not None:
            return found
        out = []
        seen = set()
        decided = set()
        tied = None
        for spec in (3, 2, 1):
            gs = (tags if tags is not None else []) if spec >= 2 else [None]
            for g in gs:
                group = []
                for e in self.entries:
                    if id(e) in seen:
                        continue
                    et = _as_str(e.get("type"))
                    has, untagged = _entry_has(e, g)
                    if ((spec == 3 and g is not None and et == type_ and has) or
                            (spec == 2 and g is not None and et is None and has) or
                            (spec == 1 and et == type_ and untagged)):
                        group.append(e)
                keys = {}
                for e in group:
                    for k in _field_keys(e):
                        keys[k] = True
                for k in keys:
                    if k in decided or spec < 2:
                        continue
                    for x in range(len(group)):
                        for y in range(x + 1, len(group)):
                            hx, vx = _field_of(group[x], k)
                            if not hx:
                                continue
                            hy, vy = _field_of(group[y], k)
                            if hy and not _same_value(vx, vy):
                                if tied is None:
                                    tied = []
                                tied.append((k, group[x], group[y]))
                for k in keys:
                    decided.add(k)
                for e in group:
                    seen.add(id(e))
                    out.append(e)
        found = out
        self.matching[key] = found
        if tied is not None:
            self.ties.set(found, tied)
        return found

    def base_params(self, es):
        if self.entryParams.has(es):
            return self.entryParams.get(es)
        anyp = False
        for e in es:
            if "params" in e:
                anyp = True
                break
        if not anyp:
            merged = self.parameters
        else:
            merged = dict(self.parameters) if self.parameters is not None else {}
            for i in range(len(es) - 1, -1, -1):
                p = es[i].get("params")
                if isinstance(p, dict):
                    for k, v in p.items():
                        merged[k] = v
        self.entryParams.set(es, merged)
        return merged


# ---------------------------------------------------------- functions

def _top_level_split(text):
    parts = []
    depth = 0
    frm = 0
    for i, c in enumerate(text):
        if c == "(" or c == "[":
            depth += 1
        elif c == ")" or c == "]":
            depth -= 1
        elif c == "," and depth == 0:
            parts.append(text[frm:i])
            frm = i + 1
    parts.append(text[frm:])
    return parts


class _Functions:
    def __init__(self, defs, under=None, label="library.functions"):
        self.args = {}
        self.bodies = {}
        self.done = {}
        self.defaults = {}
        self.label = label
        self.paths = None
        self.changing = None
        self.timedText = None
        self.calling = []
        if under is not None:
            self.args.update(under.args)
            self.bodies.update(under.bodies)
            self.defaults.update(under.defaults)
        if defs is None:
            return
        for key, body in defs.items():
            sig = key.strip()
            op = sig.find("(")
            if op <= 0 or not sig.endswith(")") or not isinstance(body, str):
                raise FormatError(label + ": \"" + key + "\" must be name(args): \"formula\"")
            name = sig[:op].strip()
            inner = sig[op + 1:len(sig) - 1].strip()
            names = [] if len(inner) == 0 else [s.strip() for s in _top_level_split(inner)]
            given = None
            for k in range(len(names)):
                eq = names[k].find("=")
                if eq < 0:
                    if given is not None:
                        raise FormatError(label + ": \"" + key + "\": only the last arguments can have defaults")
                    continue
                if given is None:
                    given = [None] * len(names)
                d = names[k][eq + 1:].strip()
                names[k] = names[k][:eq].strip()
                if len(d) == 0 or _uses(d, "t"):
                    raise FormatError(label + ": \"" + key + "\": a default must be a number or a formula of params, not of t")
                given[k] = d
            self.args[name] = names
            if given is not None:
                self.defaults[name] = given
            else:
                self.defaults.pop(name, None)
            self.bodies[name] = body

    @property
    def any(self):
        return len(self.bodies) > 0

    def inline(self, text):
        if len(self.bodies) == 0 or text is None:
            return text
        r = self.done.get(text)
        if r is not None:
            return r
        r = self._expand(text, 0)
        self.done[text] = r
        return r

    def _expand(self, text, depth, skip=None):
        # (skip: the argument names of the function whose body this is,
        # which a function without arguments of the same name doesn't take)
        if depth > 16:
            raise FormatError("library.functions: calls nested too deep (does a function call itself?)")
        sb = []
        i = 0
        n = len(text)
        while i < n:
            ch = text[i]
            if ch.isalpha() or ch == "_":
                start = i
                while i < n and (_ld(text[i]) or text[i] == "_"):
                    i += 1
                name = text[start:i]
                j = i
                while j < n and text[j] == " ":
                    j += 1
                call = j < n and text[j] == "("
                # (a named value that changes: a function without arguments,
                # used by its bare name)
                bare = (not call and name in self.bodies and len(self.args[name]) == 0 and
                        not (start > 0 and text[start - 1] == ".") and (skip is None or name not in skip))
                if name in self.bodies and (call or bare):
                    if call:
                        given, after = self._arguments(text, j)
                    else:
                        given, after = [], i
                    want = self.args[name]
                    defs = self.defaults.get(name)
                    required = len(want)
                    if defs is not None:
                        while required > 0 and defs[required - 1] is not None:
                            required -= 1
                    if len(given) > len(want) or len(given) < required:
                        raise FormatError("library.functions: " + name + " takes " +
                                          (str(len(want)) if required == len(want) else str(required) + " to " + str(len(want))) +
                                          " arguments, given " + str(len(given)))
                    values = {}
                    for k in range(len(want)):
                        values[want[k]] = "(" + (self._expand(given[k], depth + 1, skip) if k < len(given)
                                                 else self._expand(defs[k], depth + 1)) + ")"
                    if name in self.calling:
                        at = self.calling.index(name)
                        loop = self.calling[at:] + [name]
                        self.calling.clear()
                        raise FormatError(self.label + ": functions call each other in a loop (" + " -> ".join(loop) + "): a function can't call itself")
                    self.calling.append(name)
                    try:
                        body = self._expand(self.bodies[name], depth + 1, want)
                    finally:
                        if self.calling:
                            self.calling.pop()
                    sb.append("(" + (body if len(values) == 0 else _replace(body, values)) + ")")
                    i = after
                    continue
                sb.append(name)
                continue
            sb.append(ch)
            i += 1
        return "".join(sb)

    @staticmethod
    def _arguments(text, open_):
        lst = []
        depth = 0
        frm = open_ + 1
        for i in range(open_, len(text)):
            c = text[i]
            if c == "(":
                depth += 1
            elif c == ")":
                depth -= 1
                if depth == 0:
                    last = text[frm:i]
                    if len(last.strip()) > 0 or len(lst) > 0:
                        lst.append(last)
                    return lst, i + 1
            elif c == "," and depth == 1:
                lst.append(text[frm:i])
                frm = i + 1
        raise FormatError("unbalanced parentheses in \"" + text + "\"")


def _gives_function(defs, name):
    for sig in defs:
        if _function_name(sig) == name:
            return True
    return False


def _function_name(sig):
    op = sig.find("(")
    return (sig[:op] if op > 0 else sig).strip()


def _replace(text, values):
    sb = []
    i = 0
    n = len(text)
    while i < n:
        ch = text[i]
        if ch.isalpha() or ch == "_":
            start = i
            while i < n and (_ld(text[i]) or text[i] == "_"):
                i += 1
            name = text[start:i]
            dotted = start > 0 and text[start - 1] == "."
            v = values.get(name) if not dotted else None
            sb.append(v if v is not None else name)
            continue
        if ch.isdecimal() or (ch == "." and i + 1 < n and text[i + 1].isdecimal()):
            while i < n and (text[i].isdecimal() or text[i] == "."):
                sb.append(text[i])
                i += 1
            if i < n and text[i] in "eE" and i + 1 < n and (
                    text[i + 1].isdecimal() or (text[i + 1] in "-+" and i + 2 < n and text[i + 2].isdecimal())):
                sb.append(text[i])
                i += 1
                if text[i] in "-+":
                    sb.append(text[i])
                    i += 1
                while i < n and text[i].isdecimal():
                    sb.append(text[i])
                    i += 1
            continue
        sb.append(ch)
        i += 1
    return "".join(sb)


def _uses(text, name):
    i = 0
    n = len(name)
    while True:
        i = text.find(name, i)
        if i < 0:
            return False
        before = i > 0 and (_ld(text[i - 1]) or text[i - 1] == "_" or text[i - 1] == ".")
        e = i + n
        after = e < len(text) and (_ld(text[e]) or text[e] == "_")
        if not before and not after:
            return True
        i = e


# ------------------------------------------------------------- leaves

class _Leaf:
    __slots__ = ("type", "tags", "fields", "parameters", "position", "sharedPosition", "step", "rotation", "top", "triangle", "image", "model")

    def __init__(self, top):
        self.type = None
        self.tags = None
        self.fields = None
        self.parameters = None
        self.position = None
        self.sharedPosition = None
        self.step = None
        self.rotation = None
        self.top = top
        # a scene file's "triangle", made a hexahedron (corners A, B, C, C
        # twice) drawn as that one face (_make)
        self.triangle = False
        # a scene file's "image", made a hexahedron (its rectangle twice) drawn
        # as that one face with its picture: the picture file's full path (_make_image)
        self.image = None
        # a scene file's "model": its 3D model file's full path (_make_model)
        self.model = None


class _S:
    """The C# [ThreadStatic] caches (paths, changing, timedText)."""
    paths = None
    changing = None
    timedText = None
    lastEventTags = None
    lastEventTagObjects = None


# A collection object's name tag, kept apart from its fields (one tag for
# the group, on its first member: _Resolver._walk).
GROUP_TAG = "\u0001group_tag"

_NOT_FIELDS = ("collection", "position", "rotation", "params", "functions", "type", "tags", "info", GROUP_TAG)
_NOT_FIELDS_SET = set(_NOT_FIELDS)


def _tag_list(given, where):
    if given is None:
        return None
    if isinstance(given, str):
        return [given.strip()] if len(given.strip()) > 0 else None
    if not isinstance(given, list):
        raise FormatError(where + ": \"tags\" must be a label or a list of labels")
    tags = []
    for x in given:
        if not isinstance(x, str):
            raise FormatError(where + ": \"tags\" must be a label or a list of labels")
        t = x.strip()
        if len(t) > 0 and t not in tags:
            tags.append(t)
    return tags if tags else None


class _Resolver:
    def __init__(self, cx, eventParams=None, eventTags=None):
        self.lib = cx.lib
        self.rad = cx.rad
        self.cx = cx
        self.chain = []
        self.pendingTags = []
        self.lastEs = None
        self.lastType = None
        self.given = [None] * 4
        self.lastGiven = [None] * 4
        self.lastGivenCount = -1
        self.lastTagList = None
        self.eventParams = eventParams
        self.eventTags = eventTags
        self.eventBase = None
        self.leafFns = {}
        self.swapped = False
        self.outerFn = None
        self.outerPaths = None
        self.outerChanging = None
        self.outerTimed = None

    def _leaf_functions(self, es, where):
        fnKey = []
        for i in range(len(es) - 1, -1, -1):
            if "functions" in es[i]:
                fnKey.append(_function_defs(es[i]["functions"], "library.defaults " + _describe(es[i])))
        for i in range(len(self.chain) - 1, -1, -1):
            if "functions" in self.chain[i]:
                fnKey.append(_function_defs(self.chain[i]["functions"], where))
        if not fnKey:
            return None
        fnKey.append(self.cx.fn)
        key = tuple(id(x) for x in fnKey)
        got = self.leafFns.get(key)
        if got is not None:
            return got[1]
        merged = {}
        bySig = {}
        for k in range(len(fnKey) - 1):
            for sig, v in fnKey[k].items():
                name = _function_name(sig)
                if name in bySig:
                    merged.pop(bySig[name], None)
                bySig[name] = sig
                merged[sig] = v
        done = _Functions(merged, self.cx.fn, where + ": \"functions\"")
        self.leafFns[key] = (fnKey, done)
        return done

    def _swap(self, f):
        self.outerFn = self.cx.fn
        self.outerPaths, self.outerChanging, self.outerTimed = _S.paths, _S.changing, _S.timedText
        _S.paths, _S.changing, _S.timedText = f.paths, f.changing, f.timedText
        self.cx.fn = f
        self.swapped = True

    def _unswap(self):
        if not self.swapped:
            return
        f = self.cx.fn
        f.paths, f.changing, f.timedText = _S.paths, _S.changing, _S.timedText
        _S.paths, _S.changing, _S.timedText = self.outerPaths, self.outerChanging, self.outerTimed
        self.cx.fn = self.outerFn
        self.outerFn = self.outerPaths = self.outerChanging = self.outerTimed = None
        self.swapped = False

    def _pos(self, n, where):
        return self.cx.array(n["position"], 3, "position", where) if "position" in n else None

    def _rot(self, n, where):
        return _neg_z(self.cx.array(n["rotation"], 3, "rotation", where)) if "rotation" in n else None

    def leaves(self, obj, top, where, take, missing=None):
        self.chain.clear()
        self.pendingTags.clear()
        self._walk(obj, top, where, take, missing, 0)

    # Collection objects' name tags (GROUP_TAG) not yet given to a member,
    # with their place in the chain: each goes to the first member built
    # inside it without a name tag of its own.
    def _give_group_tag(self, leaf, where):
        if not self.pendingTags or "name" in leaf.fields:
            return
        tag, at = self.pendingTags.pop(0)
        leaf.fields["name"] = tag["text"]
        p = tag.get("position")
        if p is not None:
            leaf.fields["name_position"] = self._group_tag_place(p, at, leaf, where)

    # A group tag's position (in its collection object's frame) from the
    # member it is given to, in that member's own frame.
    def _group_tag_place(self, p, at, leaf, where):
        w = where + ", name_tag.position"
        cx = self.cx

        def three(v, what):
            if isinstance(v, dict):
                raise FormatError(w + ": the collection's members need fixed " + what + "s for a positioned name tag (not keyframes)")
            lst = _point(v, cx, leaf.parameters, w)
            d = _numbers(lst, 3)
            if d is None:
                raise FormatError(w + ": must be [x, y, z]")
            return d

        pf = three(cx.array(p, 3, "position", w), "position")
        f = self.rad * 180.0 / math.pi
        R = [1.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 1.0]
        qx = qy = qz = 0.0
        curve = leaf.type is not None and leaf.type.strip().lower() == "curve"
        chain = self.chain
        for i in range(at + 1, len(chain)):
            n = chain[i]
            np_ = self._pos(n, w)
            if np_ is not None and not (curve and i == len(chain) - 1):
                v = three(np_, "position")
                ux, uy, uz = -v[0], v[1], v[2]
                qx += R[0] * ux + R[1] * uy + R[2] * uz
                qy += R[3] * ux + R[4] * uy + R[5] * uz
                qz += R[6] * ux + R[7] * uy + R[8] * uz
            nr = self._rot(n, w)
            if nr is not None:
                e = three(nr, "rotation")
                R = rot_mul(R, rot_matrix(e[0] * f, -e[1] * f, e[2] * f))
        dx, dy, dz = -pf[0] - qx, pf[1] - qy, pf[2] - qz
        ox = R[0] * dx + R[3] * dy + R[6] * dz
        oy = R[1] * dx + R[4] * dy + R[7] * dz
        oz = R[2] * dx + R[5] * dy + R[8] * dz
        return [_tidy(-ox), _tidy(oy), _tidy(oz)]

    def _walk(self, node, top, where, take, missing, depth):
        self.chain.append(node)
        try:
            if "collection" not in node:
                try:
                    take(self._make(top, where))
                finally:
                    self._unswap()
                return
            cv = node["collection"]
            if not isinstance(cv, str) or len(cv.strip()) == 0:
                raise FormatError(where + ": \"collection\" must be a collection's name")
            name = cv.strip()
            if depth >= MAX_DEPTH:
                raise FormatError(where + ": collections nested more than " + str(MAX_DEPTH) + " deep (does \"" + name + "\" contain itself?)")
            members = self.lib.members(name)
            if members is None:
                if missing is not None and depth == 0:
                    missing(node)
                    return
                raise FormatError(where + ": no collection named \"" + name + "\" in library.collections")
            here = len(self.chain) - 1
            gt = node.get(GROUP_TAG)
            if isinstance(gt, dict):
                self.pendingTags.append((gt, here))
            for k in range(len(members)):
                m = members[k]
                if not isinstance(m, dict):
                    raise FormatError("library.collections: \"" + name + "\" must hold objects")
                try:
                    self._walk(m, top, where, take, missing, depth + 1)
                except FormatError as e:
                    msg = str(e)
                    if not msg.startswith(where):
                        raise
                    raise FormatError(where + " (collection \"" + name + "\"" + (", member " + str(k) if len(members) > 1 else "") + ")" +
                                      msg[len(where):]) from e
            # (none of its members could take it: every one tagged)
            self.pendingTags[:] = [x for x in self.pendingTags if x[1] != here]
        finally:
            self.chain.pop()

    def _combined(self, ng, where):
        if ng == 1 and self.eventTags is None:
            return _tag_list(self.given[0], where)
        if ng == 0:
            return self.eventTags
        tags = []
        for k in range(ng):
            lst = _tag_list(self.given[k], where)
            if lst is not None:
                for t in lst:
                    if t not in tags:
                        tags.append(t)
        if self.eventTags is not None:
            for t in self.eventTags:
                if t not in tags:
                    tags.append(t)
        return tags if tags else None

    def _keys_in(self, v, leaf, where):
        cx = self.cx
        if isinstance(v, dict):
            return _fixed_keys(v, cx, leaf.parameters, where) if "keys" in v else v
        if isinstance(v, list) and any(isinstance(x, dict) for x in v):
            return [(_fixed_keys(x, cx, leaf.parameters, where) if isinstance(x, dict) and "keys" in x else x) for x in v]
        return v

    def _make(self, top, where):
        cx = self.cx
        leaf = self._make_core(top, where)
        if len(self.chain) == 1:
            for k in _NOT_FIELDS:
                leaf.fields.pop(k, None)
        self._give_group_tag(leaf, where)
        # A label alone ("type": "name_tag"): a point with its name tag on it,
        # no line (a spheroid too small to see, the tag at its middle); it
        # faces the camera, so its rotation turns nothing of its own.
        if leaf.type is not None and leaf.type.strip().lower() == "name_tag":
            leaf.type = "spheroid"
            leaf.fields["size"] = 1e-6
            leaf.fields.pop("glow", None)
            leaf.fields["name_position"] = [0.0, 0.0, 0.0]
            leaf.rotation = None
        f = leaf.fields
        if "time" in f and _any_string(f["time"]):
            tv = f["time"]
            f["time"] = ([_fixed(x, cx, leaf.parameters, "time", where) for x in tv] if isinstance(tv, list)
                         else _fixed(tv, cx, leaf.parameters, "time", where))
        if isinstance(leaf.position, dict):
            leaf.position = _fixed_keys(leaf.position, cx, leaf.parameters, where)
        else:
            leaf.position = self._keys_in(leaf.position, leaf, where)
        cv = f.get("color")
        if isinstance(cv, list) and any(isinstance(x, dict) for x in cv):
            f["color"] = [(_fixed_keys(x, cx, leaf.parameters, where) if isinstance(x, dict) else x) for x in cv]
        elif isinstance(cv, dict) and "keys" in cv:
            f["color"] = _fixed_keys(cv, cx, leaf.parameters, where)
        leaf.rotation = self._keys_in(leaf.rotation, leaf, where)
        keyed = None
        for k, v in f.items():
            if k != "color" and k != "time" and k not in _NOT_FORMULAS and (isinstance(v, dict) or isinstance(v, list)):
                if keyed is None:
                    keyed = []
                keyed.append(k)
        if keyed is not None:
            for k in keyed:
                f[k] = self._keys_in(f[k], leaf, where)
        # A triangle ("vertices": its 3 corners A, B, C): a hexahedron whose
        # front and back faces are both A, B, C, C, marked to be drawn as that
        # one face (one side) with its 3 edges, so it is placed, turned,
        # animated and keyed as one is.
        if leaf.type is not None and leaf.type.strip().lower() == "triangle":
            if "glow" in f:
                raise FormatError(where + ": " + GLOW_ONLY_MESSAGE)
            tri = f.get("vertices")
            if not (isinstance(tri, list) and len(tri) == 3):
                raise FormatError(where + ": a triangle needs 3 \"vertices\"")
            for corner in tri:
                if not isinstance(corner, list) or len(corner) != 3:
                    raise FormatError(where + ": each vertex must be [x, y, z]")
            f["vertices"] = [tri[0], tri[1], tri[2], tri[2], tri[0], tri[1], tri[2], tri[2]]
            leaf.type = "hexahedron"
            leaf.triangle = True
        if leaf.type is not None and leaf.type.strip().lower() == "image":
            self._make_image(leaf, where)
        elif leaf.type is not None and leaf.type.strip().lower() == "model":
            self._make_model(leaf, where)
        elif "file" in f:
            raise FormatError(where + ": \"file\" is a field of images and 3D models only")
        if "glow" in f:
            glow = f["glow"]
            t = leaf.type.strip().lower()
            if t == "hexahedron" or t == "tube":
                raise FormatError(where + ": " + GLOW_ONLY_MESSAGE)
            if (not isinstance(glow, bool) and not isinstance(glow, str) and not (isinstance(glow, float) and 0.0 <= glow <= 1.0) and
                    not (isinstance(glow, dict) and "keys" in glow)):
                raise FormatError(where + ": \"glow\" must be true, false, a number from 0 to 1, a formula or keyframes (one value)")
        # "accept_light": true lights an opaque spheroid, hexahedron, triangle or tube by the scene's lights
        if "accept_light" in f:
            lit = f["accept_light"]
            if not isinstance(lit, bool):
                raise FormatError(where + ": \"accept_light\" must be true or false")
            if lit:
                t = leaf.type.strip().lower()
                if getattr(leaf, "image", None) is not None:
                    raise FormatError(where + ": an image shows its picture as it is: \"accept_light\" is for spheroids, hexahedrons, triangles and tubes")
                if t == "model":
                    raise FormatError(where + ": 3D models are always lit by the scene's lights: \"accept_light\" is for spheroids, hexahedrons, triangles and tubes")
                if t == "curve":
                    raise FormatError(where + ": curves aren't lit: \"accept_light\" is for spheroids, hexahedrons, triangles and tubes")
                if "glow" in f and f["glow"] is not False:
                    raise FormatError(where + ": a glowing object gives off its own light: \"accept_light\" is for objects without \"glow\"")
        return leaf

    def _make_model(self, leaf, where):
        """MakeModel: a 3D model ("file", "size" one number or [x, y, z] times the file's own numbers), static only."""
        f = leaf.fields
        if "glow" in f:
            raise FormatError(where + ": " + GLOW_ONLY_MESSAGE)
        for k in self._NOT_IMAGE_FIELDS:
            if k in f:
                raise FormatError(where + ": \"" + k + "\" isn't a field of 3D models")
        file = f.get("file")
        if not isinstance(file, str) or file.strip() == "":
            raise FormatError(where + ": a 3D model needs a \"file\" (its 3D model file)")
        try:
            leaf.model = resolve_model(self.cx.file, file)
        except FormatError as e:
            raise FormatError(where + ": " + str(e))
        if isinstance(f.get("size"), dict):
            raise FormatError(where + ": a 3D model's size can't be keyframes (3D models are static)")
        del f["file"]
        if "color" not in f:
            f["color"] = [1.0, 1.0, 1.0, 1.0]
        leaf.type = "model"

    _NOT_IMAGE_FIELDS = ("vertices", "profile", "arc", "sides", "segment", "thickness")

    def _make_image(self, leaf, where):
        """MakeImage: an image as a hexahedron whose faces are both its rectangle A, B, C, D (centered in the
        x-y plane, top toward +y; seen from -z, A is its bottom left)."""
        f = leaf.fields
        cx = self.cx
        if "glow" in f:
            raise FormatError(where + ": " + GLOW_ONLY_MESSAGE)
        for k in self._NOT_IMAGE_FIELDS:
            if k in f:
                raise FormatError(where + ": \"" + k + "\" isn't a field of images" +
                                  (" (their corners come from \"size\")" if k == "vertices" else ""))
        file = f.get("file")
        if not isinstance(file, str) or file.strip() == "":
            raise FormatError(where + ": an image needs a \"file\" (its picture)")
        try:
            full = resolve_image(cx.file, file)
            pw, ph = image_size(full)
        except FormatError as e:
            raise FormatError(where + ": " + str(e)) from None
        if not (pw > 0 and ph > 0):
            raise FormatError(where + ": image \"" + file + "\": isn't a picture VIRTUE can read")
        size = cx.array(f["size"], 0, "size", where) if "size" in f else 1.0
        tall = repr(ph / pw)
        msg = ": an image's \"size\" must be its width (a number or a formula) or [width, height]"
        if isinstance(size, list):
            if len(size) != 2:
                raise FormatError(where + msg)
            w, h = size[0], size[1]
        else:
            w = size
            h = (float(size) * ph / pw if isinstance(size, (int, float)) and not isinstance(size, bool)
                 else ("(" + size + ")*" + tall if isinstance(size, str) else None))
        for x in (w, h):
            if isinstance(x, (int, float)) and not isinstance(x, bool):
                if not (x > 0) or math.isinf(x):
                    raise FormatError(where + ": an image's size must be above 0")
            elif isinstance(x, dict):
                raise FormatError(where + ": an image's size can't be keyframes (a formula of t can change it)")
            elif not isinstance(x, str):
                raise FormatError(where + msg)

        def half(v, minus):
            if isinstance(v, str):
                return "-(" + v + ")/2" if minus else "(" + v + ")/2"
            return (-0.5 if minus else 0.5) * float(v)

        def corner(left, bottom):
            return [half(w, not left), half(h, bottom), 0.0]   # (file x: left is +x seen from -z)

        a, b, c, d = corner(True, True), corner(False, True), corner(False, False), corner(True, False)
        f["vertices"] = [a, b, c, d, a, b, c, d]
        f.pop("size", None)
        f.pop("file", None)
        if "color" not in f:
            f["color"] = [1.0, 1.0, 1.0, 1.0]
        leaf.type = "hexahedron"
        leaf.image = full

    def _make_core(self, top, where):
        cx = self.cx
        chain = self.chain
        leaf = _Leaf(top)
        for i in range(len(chain) - 1, -1, -1):
            if "type" in chain[i]:
                leaf.type = _as_str(chain[i]["type"])
                break
        if leaf.type is None:
            raise FormatError(where + ": no \"type\" (on the object or its collection)")
        ng = 0
        for i in range(len(chain) - 1, -1, -1):
            n = chain[i]
            g = n.get("tags")
            if g is not None:
                if ng == len(self.given):
                    self.given.extend([None] * len(self.given))
                self.given[ng] = g
                ng += 1
            elif "group" in n:
                raise FormatError(where + ": \"group\" is now \"tags\"")
        same = self.lastEs is not None and leaf.type == self.lastType and ng == self.lastGivenCount
        k = 0
        while same and k < ng:
            a, b = self.given[k], self.lastGiven[k]
            same = a is b or (isinstance(a, str) and isinstance(b, str) and a == b)
            k += 1
        if same:
            es = self.lastEs
            leaf.tags = self.lastTagList
        else:
            leaf.tags = self._combined(ng, where)
            es = self.lib.matching_(leaf.type, leaf.tags)
            self.lastEs, self.lastType, self.lastTagList = es, leaf.type, leaf.tags
            if len(self.lastGiven) < ng:
                self.lastGiven = [None] * len(self.given)
            self.lastGiven[:ng] = self.given[:ng]
            self.lastGivenCount = ng

        tied = self.lib.ties.get(es)
        if tied is not None:
            for field, a, b in tied:
                given = False
                for n in chain:
                    if field.startswith("params."):
                        np_ = n.get("params")
                        hit = isinstance(np_, dict) and field[7:] in np_
                    elif field.startswith("functions."):
                        nf = n.get("functions")
                        hit = isinstance(nf, dict) and _gives_function(nf, field[10:])
                    else:
                        hit = field in n
                    if hit:
                        given = True
                        break
                if not given:
                    raise FormatError(where + ": library.defaults entries " + _describe(a) + " and " + _describe(b) +
                                      " both decide \"" + field + "\" with different values (give it on the object, or make them agree)")

        own_fns = self._leaf_functions(es, where)
        if own_fns is not None:
            self._swap(own_fns)

        if len(chain) == 1:
            fields = chain[0]
        else:
            fields = {}
            for n in chain:
                for k2, v in n.items():
                    if k2 not in _NOT_FIELDS_SET and k2 not in fields:
                        fields[k2] = v
        for e in es:
            for k2, v in e.items():
                if k2 not in _NOT_FIELDS_SET and k2 not in fields:
                    fields[k2] = v
        leaf.fields = fields

        ps = self.lib.base_params(es)
        if self.eventParams is not None:
            if self.eventBase is None:
                self.eventBase = _IdCache()
            eb = self.eventBase.get(es)
            if eb is None:
                eb = dict(ps) if ps is not None else {}
                for k2, v in self.eventParams.items():
                    eb[k2] = v
                self.eventBase.set(es, eb)
            ps = eb
        own = False
        for n in chain:
            if "params" in n:
                own = True
                break
        if own:
            merged = dict(ps) if ps is not None else {}
            for i in range(len(chain) - 1, -1, -1):
                if "params" in chain[i]:
                    p = chain[i]["params"]
                    if not isinstance(p, dict):
                        raise FormatError(where + ": \"params\" must be an object of named numbers or formulas")
                    for k2, v in p.items():
                        merged[k2] = v
            ps = merged
        leaf.parameters = cx.params(ps, where)

        anyPos = anyRot = False
        for n in chain:
            anyPos |= "position" in n
            anyRot |= "rotation" in n
        # (a curve's position is its shape: its own rotation turns that,
        # about the origin it is written from, before anything else)
        rad = self.rad
        curve = leaf.type is not None and leaf.type.strip().lower() == "curve"
        defaultRot = None
        if not anyRot:
            for e in es:
                if "rotation" in e:
                    defaultRot = self._rot(e, where)
                    break
        if not anyPos and not anyRot:
            for e in es:
                if "position" in e:
                    leaf.position = self._pos(e, where)
                    break
            leaf.rotation = defaultRot
            if curve and leaf.position is not None and leaf.rotation is not None:
                leaf.position = _turned_by(leaf.position, leaf.rotation, rad, where)
            return leaf
        curveRot = None
        if curve:
            curveRot = self._rot(chain[-1], where)
            if curveRot is None:
                curveRot = defaultRot
        pos = rot = None
        shared = None
        step = None
        for i in range(len(chain) - 1, -1, -1):
            n = chain[i]
            np_ = self._pos(n, where)
            nr = self._rot(n, where)
            if i == len(chain) - 1:
                pos, rot = np_, nr
                if curveRot is not None and pos is not None:
                    pos = _turned_by(pos, curveRot, rad, where)
                continue
            if np_ is not None:
                shared = None
                step = None
            nr_zero = nr is None or ((lambda ne: ne is not None and ne[0] == 0 and ne[1] == 0 and ne[2] == 0)(_numbers(nr, 3)))
            pn = _numbers(pos, 3) if isinstance(pos, list) else None
            nn = _numbers(np_, 3) if isinstance(np_, list) else None
            if (isinstance(np_, list) and nn is None and isinstance(pos, list) and pn is not None and
                    (pn[0] != 0 or pn[1] != 0 or pn[2] != 0) and nr_zero):
                shared = np_
                step = pos
            elif (isinstance(np_, list) and nn is not None and (nn[0] != 0 or nn[1] != 0 or nn[2] != 0) and
                  isinstance(pos, list) and pn is None and nr_zero):
                shared = pos
                step = np_
            # The object's rotation turns the whole member about the object's
            # origin: numbers, formulas of t or keys, as on any object; the
            # member's own rotation stays inside it.
            turn = None
            ne3 = _numbers(nr, 3) if nr is not None else None
            changing = nr is not None and ne3 is None
            if nr is not None:
                if ne3 is not None and (ne3[0] != 0 or ne3[1] != 0 or ne3[2] != 0):
                    turn = _to_unity(ne3, rad)
                me = _numbers(rot, 3) if rot is not None else None
                if rot is None:
                    rot = nr
                elif not changing and me is not None:
                    if turn is not None:
                        rot = _from_unity(_qmul(turn, _to_unity(me, rad)), rad)
                elif changing or turn is not None:
                    rot = _composed(nr, rot, rad, where)
            if changing:
                pos = None if pos is None else _turned_by(pos, nr, rad, where)
            else:
                pos = _turned(pos, turn, where, ne3, rad)
            pos = np_ if pos is None else (pos if np_ is None else _add(np_, pos, where))
        if not anyPos:
            for e in es:
                if "position" in e:
                    pos = self._pos(e, where)
                    if curveRot is not None:
                        pos = _turned_by(pos, curveRot, rad, where)
                    break
        if not anyRot:
            rot = defaultRot
        leaf.position = pos
        if shared is not None and anyPos:
            leaf.sharedPosition = shared
            leaf.step = step
        leaf.rotation = rot
        return leaf


def _function_defs(f, where):
    if isinstance(f, dict):
        return f
    raise FormatError(where + ": \"functions\" must be an object of \"name(args)\": \"formula\"")


# -------------------------------------------------------- placement

def _numbers(v, n):
    if not isinstance(v, list) or len(v) != n:
        return None
    for x in v:
        if not isinstance(x, float):
            return None
    return list(v)


def _to_unity(e, rad):
    f = rad * 180.0 / math.pi
    return _euler(f32(e[0] * f), f32(-e[1] * f), f32(e[2] * f))


def _from_unity(q, rad):
    v = _angles(q)
    f = math.pi / 180.0 / rad
    return [_tidy(v[0] * f), _tidy(-v[1] * f), _tidy(v[2] * f)]


def _tidy(x):
    return cs_round(x, 6)


def _turned(pos, turn, where, turnE=None, rad=0.0):
    """A place turned: numbers by the turn; formulas (turnE: the turn as a
    file rotation, in units of rad) as formula text (_turned_by)."""
    if turn is None or pos is None:
        return pos
    p = _numbers(pos, 3)
    if p is None:
        if turnE is None:
            raise FormatError(where + ": a member's position that changes can't be turned (its collection's object has a rotation)")
        return _turned_by(pos, [turnE[0], turnE[1], turnE[2]], rad, where)
    r = _qrot(turn, (f32(-p[0]), f32(p[1]), f32(p[2])))
    return [_tidy(-r[0]), _tidy(r[1]), _tidy(r[2])]


def _turned_by(pos, rotation, rad, where):
    """SceneFormat.TurnedBy: a place [x, y, z] (numbers, formulas, keys)
    turned by a rotation [x, y, z] (numbers, formulas, keys) about the
    origin, as Unity's Euler(x, -y, z) turns (-x, y, z): each axis a formula
    of the three, numbers worked out. Keys go in as their formula text."""
    if _has_keys(pos):
        pos = _keys_as_text(pos)
    if _has_keys(rotation):
        rotation = _keys_as_text(rotation)
    if not isinstance(pos, list) or len(pos) != 3:
        raise FormatError(where + ": a position must be [x, y, z]")
    if not isinstance(rotation, list) or len(rotation) != 3:
        raise FormatError(where + ": rotation must be [x, y, z]")
    rs = fmt_r(rad)

    def A(v, minus):
        if isinstance(v, float):
            return (-v if minus else v) * rad
        return "(" + ("-(" + _cs_concat(v) + ")" if minus else "(" + _cs_concat(v) + ")") + ")*" + rs

    ax, ay, az = A(rotation[0], False), A(rotation[1], True), A(rotation[2], False)
    cx, sx, cy, sy, cz, sz = _s_cos(ax), _s_sin(ax), _s_cos(ay), _s_sin(ay), _s_cos(az), _s_sin(az)
    m = [[None] * 3 for _ in range(3)]
    m[0][0] = _s_add(_s_mul(cy, cz), _s_mul(_s_mul(sy, sx), sz))
    m[0][1] = _s_neg(_s_add(_s_neg(_s_mul(cy, sz)), _s_mul(_s_mul(sy, sx), cz)))
    m[0][2] = _s_neg(_s_mul(sy, cx))
    m[1][0] = _s_neg(_s_mul(cx, sz))
    m[1][1] = _s_mul(cx, cz)
    m[1][2] = _s_neg(sx)
    m[2][0] = _s_neg(_s_add(_s_neg(_s_mul(sy, cz)), _s_mul(_s_mul(cy, sx), sz)))
    m[2][1] = _s_add(_s_mul(sy, sz), _s_mul(_s_mul(cy, sx), cz))
    m[2][2] = _s_mul(cy, cx)
    o = []
    for i in range(3):
        s = 0.0
        for j in range(3):
            if isinstance(pos[j], dict):
                raise FormatError(where + ": a position must be [x, y, z]")
            s = _s_add(s, _s_mul(m[i][j], pos[j]))
        o.append(s)
    return o


def _unity_matrix(rotation, rad, where):
    """SceneFormat.UnityMatrix: a rotation [x, y, z] (numbers, formulas, keys)
    as Unity's matrix R = Ry Rx Rz of Euler(x, -y, z)."""
    if _has_keys(rotation):
        rotation = _keys_as_text(rotation)
    if not isinstance(rotation, list) or len(rotation) != 3:
        raise FormatError(where + ": rotation must be [x, y, z]")
    rs = fmt_r(rad)

    def A(v, minus):
        if isinstance(v, float):
            return (-v if minus else v) * rad
        return "(" + ("-(" + _cs_concat(v) + ")" if minus else "(" + _cs_concat(v) + ")") + ")*" + rs

    ax, ay, az = A(rotation[0], False), A(rotation[1], True), A(rotation[2], False)
    cx, sx, cy, sy, cz, sz = _s_cos(ax), _s_sin(ax), _s_cos(ay), _s_sin(ay), _s_cos(az), _s_sin(az)
    r = [[None] * 3 for _ in range(3)]
    r[0][0] = _s_add(_s_mul(cy, cz), _s_mul(_s_mul(sy, sx), sz))
    r[0][1] = _s_add(_s_neg(_s_mul(cy, sz)), _s_mul(_s_mul(sy, sx), cz))
    r[0][2] = _s_mul(sy, cx)
    r[1][0] = _s_mul(cx, sz)
    r[1][1] = _s_mul(cx, cz)
    r[1][2] = _s_neg(sx)
    r[2][0] = _s_add(_s_neg(_s_mul(sy, cz)), _s_mul(_s_mul(cy, sx), sz))
    r[2][1] = _s_add(_s_mul(sy, sz), _s_mul(_s_mul(cy, sx), cz))
    r[2][2] = _s_mul(cy, cx)
    return r


def _composed(outer, inner, rad, where):
    """SceneFormat.Composed: `inner` inside `outer` (either may change) as one
    file rotation, Unity's Q_outer * Q_inner read back as Euler formulas."""
    a, b = _unity_matrix(outer, rad, where), _unity_matrix(inner, rad, where)

    def P(i, j):
        return _s_add(_s_add(_s_mul(a[i][0], b[0][j]), _s_mul(a[i][1], b[1][j])), _s_mul(a[i][2], b[2][j]))

    r = fmt_r(rad)

    def txt(v):
        return fmt_r(v) if isinstance(v, float) else "(" + _cs_concat(v) + ")"

    x = "asin(max(-1,min(1," + txt(_s_neg(P(1, 2))) + ")))"
    y = "atan2(" + txt(P(0, 2)) + "," + txt(P(2, 2)) + ")"
    z = "atan2(" + txt(P(1, 0)) + "," + txt(P(1, 1)) + ")"
    return ["(" + x + ")/" + r, "-(" + y + ")/" + r, "(" + z + ")/" + r]


def _cs_concat(v):
    """C#'s string + object for a value of parsed JSON."""
    if isinstance(v, str):
        return v
    if isinstance(v, float):
        return cs_str(v)
    if v is None:
        return ""
    return cs_str(v)


def _s_text(v):
    return "(" + fmt_r(v) + ")" if isinstance(v, float) else "(" + _cs_concat(v) + ")"


def _s_mul(a, b):
    if isinstance(a, float) and isinstance(b, float):
        return a * b
    if (isinstance(a, float) and a == 0.0) or (isinstance(b, float) and b == 0.0):
        return 0.0
    if isinstance(a, float) and a == 1.0:
        return b
    if isinstance(b, float) and b == 1.0:
        return a
    return _s_text(a) + "*" + _s_text(b)


def _s_add(a, b):
    if isinstance(a, float) and isinstance(b, float):
        return a + b
    if isinstance(a, float) and a == 0.0:
        return b
    if isinstance(b, float) and b == 0.0:
        return a
    return _s_text(a) + "+" + _s_text(b)


def _s_neg(a):
    return -a if isinstance(a, float) else "-" + _s_text(a)


def _s_cos(a):
    return math.cos(a) if isinstance(a, float) else "cos(" + a + ")"


def _s_sin(a):
    return math.sin(a) if isinstance(a, float) else "sin(" + a + ")"


def _neg_z(rot):
    """SceneFormat.NegZ: the file's turn about z made the reader's (its sign
    changed; a formula's by "-( )", taken off again where already there)."""
    if isinstance(rot, list) and len(rot) == 3:
        return [rot[0], rot[1], _neg(rot[2])]
    if isinstance(rot, dict) and "keys" in rot and isinstance(rot["keys"], list):
        o = dict(rot)
        o["keys"] = [([r[0], r[1], r[2], _neg(r[3])] if isinstance(r, list) and len(r) == 4 else r) for r in rot["keys"]]
        return o
    return rot


def _neg(v):
    if isinstance(v, float):
        return 0.0 if v == 0.0 else -v
    if isinstance(v, str):
        t = v.strip()
        if t.startswith("-(") and t.endswith(")"):
            depth = 0
            close = -1
            for i in range(1, len(t)):
                if t[i] == "(":
                    depth += 1
                elif t[i] == ")":
                    depth -= 1
                    if depth == 0:
                        close = i
                        break
            if close == len(t) - 1:
                return t[2:len(t) - 1]
        return "-(" + v + ")"
    if isinstance(v, dict) and "keys" in v and isinstance(v["keys"], list):
        o = dict(v)
        o["keys"] = [([r[0], _neg(r[1])] if isinstance(r, list) and len(r) == 2 else r) for r in v["keys"]]
        return o
    return v


def _add(a, b, where):
    if isinstance(a, dict):
        return _add_keys(a, b, where)
    if isinstance(b, dict):
        return _add_keys(b, a, where)
    if not isinstance(a, list) or len(a) != 3 or not isinstance(b, list) or len(b) != 3:
        raise FormatError(where + ": a position must be [x, y, z]")
    return [_add_one(a[i], b[i]) for i in range(3)]


def _add_one(a, b):
    if isinstance(a, float) and isinstance(b, float):
        return a + b
    if isinstance(b, float) and b == 0:
        return a
    if isinstance(a, float) and a == 0:
        return b
    sa = fmt_r(a) if isinstance(a, float) else "(" + cs_str(a) + ")"
    if isinstance(b, float):
        return sa + ("-" if b < 0 else "+") + fmt_r(abs(b))
    return sa + "+(" + cs_str(b) + ")"


def _add_keys(keyed, point, where):
    p = _numbers(point, 3)
    if p is None:
        raise FormatError(where + ": keyframes can only be moved by a fixed position")
    copy = dict(keyed)
    keys = keyed.get("keys")
    if not isinstance(keys, list):
        raise FormatError(where + ": \"keys\" must be a list of [t, x, y, z]")
    moved = []
    for k in keys:
        if not isinstance(k, list) or len(k) != 4:
            raise FormatError(where + ": each position key must be [t, x, y, z]")
        r = [k[0]]
        for i in range(3):
            r.append(_add_one(k[i + 1], p[i]))
        moved.append(r)
    copy["keys"] = moved
    return copy


# ------------------------------------------------------ formula help

def _closes(r, i):
    depth = 0
    for j in range(i, len(r)):
        ch = r[j]
        if ch == "(" or ch == "[":
            depth += 1
        elif ch == ")" or ch == "]":
            depth -= 1
            if depth == 0:
                return j
    return -1


class _Context:
    def __init__(self, lib, fn, rad, c, file=None):
        self.file = file   # the scene file's full path (an image's picture is found from it)
        self.lib = lib
        self.fn = fn
        self.c = c
        self.rad = rad
        self.atS = None
        self.resolved = None
        self.resolvedWith = None
        self.resolvedBy = None

    def at_s(self, text, sv):
        if self.atS is None:
            self.atS = {}
        key = (text, sv)
        done = self.atS.get(key)
        if done is not None:
            return done
        done = _replace(text, {"s": sv})
        if len(self.atS) > 200000:
            self.atS.clear()
        self.atS[key] = done
        return done

    def array(self, v, n, field, where):
        if not isinstance(v, str) or not self.fn.any:
            return v
        s = v
        r = self.fn.inline(s).strip()
        while len(r) >= 2 and r[0] == "(" and _closes(r, 0) == len(r) - 1:
            r = r[1:len(r) - 1].strip()
        if len(r) < 2 or r[0] != "[":
            return v
        if _closes(r, 0) != len(r) - 1:
            raise FormatError(where + ", " + field + ": arrays can't be indexed or used in arithmetic (" + s + ")")
        parts = []
        depth = 0
        frm = 1
        for i in range(1, len(r) - 1):
            ch = r[i]
            if ch == "(" or ch == "[":
                depth += 1
            elif ch == ")" or ch == "]":
                depth -= 1
            elif ch == "," and depth == 0:
                parts.append(r[frm:i].strip())
                frm = i + 1
        parts.append(r[frm:len(r) - 1].strip())
        if n > 0 and len(parts) != n and not (n == 4 and len(parts) == 3):
            raise FormatError(where + ", " + field + ": " + s + " gives " + str(len(parts)) + " values, " + str(n) + " needed")
        for i in range(len(parts)):
            d = cs_try_parse(parts[i])
            if d is not None:
                parts[i] = d
        return parts

    def constants(self, ps, where):
        k = {}
        if ps is not None:
            for key, v in ps.items():
                if not isinstance(v, float):
                    raise FormatError(where + ": param \"" + key + "\" must be a number or a formula of other params")
                k[key] = v
        return k

    def params(self, ps, where):
        if ps is None:
            return None
        anyf = False
        for v in ps.values():
            if not isinstance(v, float):
                anyf = True
                break
        if not anyf:
            return ps
        if self.resolvedWith is not self.fn or self.resolved is None or len(self.resolved) > 4096:
            if self.resolvedBy is None:
                self.resolvedBy = {}
            if self.resolved is not None and self.resolvedWith is not None and len(self.resolved) <= 4096:
                self.resolvedBy[id(self.resolvedWith)] = (self.resolvedWith, self.resolved)
            got = self.resolvedBy.get(id(self.fn))
            if got is None or len(got[1]) > 4096:
                self.resolved = _IdCache()
                self.resolvedBy[id(self.fn)] = (self.fn, self.resolved)
            else:
                self.resolved = got[1]
            self.resolvedWith = self.fn
        done = self.resolved.get(ps)
        if done is not None:
            return done
        k = {}
        for key, v in ps.items():
            if isinstance(v, float):
                k[key] = v
        busy = set()
        for key, v in ps.items():
            if not isinstance(v, float):
                self._param(key, ps, k, busy, where)
        done = {}
        for key in ps:
            done[key] = k[key]
        self.resolved.set(ps, done)
        return done

    def _param(self, name, ps, k, busy, where):
        if name in k:
            return
        label = where + ": param \"" + name + "\""
        s = ps[name]
        if not isinstance(s, str):
            raise FormatError(label + " must be a number or a formula of other params")
        if name in busy:
            raise FormatError(label + " depends on itself")
        busy.add(name)
        text = self.fn.inline(s)
        if _uses(text, "t") or "time[" in text:
            raise FormatError(label + " can't use t: params are fixed at load (" + s + ")")
        for key in ps:
            if key in k or not _uses(text, key):
                continue
            if key == name or key in busy:
                raise FormatError(label + " depends on itself" + ("" if key == name else " (through \"" + key + "\")"))
            self._param(key, ps, k, busy, where)
        try:
            v = compile_formula(text, k)(0.0)
        except FormatError as e:
            raise FormatError(label + ": " + str(e)) from e
        busy.discard(name)
        k[name] = v


def _inline(v, cx, ut):
    """Inline(v, cx, ref usesTime): ut is a one-item list."""
    if isinstance(v, str):
        s = cx.fn.inline(v)
        if "time[" in s:
            s = s.replace("time[0]", "__t0").replace("time[1]", "__t1")
            ut[0] = True
        return s
    if isinstance(v, list):
        o = None
        for i in range(len(v)):
            x = _inline(v[i], cx, ut)
            if x is not v[i] and not (isinstance(x, str) and isinstance(v[i], str) and x == v[i]):
                if o is None:
                    o = list(v)
                o[i] = x
            elif o is not None:
                o[i] = x
        return o if o is not None else v
    return v


_LOAD_FIXED = {"draw_order", "segment"}


def _fixed(v, cx, ps, field, where):
    if isinstance(v, float):
        return v
    ut = [False]
    x = _inline(v, cx, ut)
    if isinstance(x, str) and (ut[0] or _uses(x, "t")):
        raise FormatError(where + ": \"" + field + "\" can't use t: it is fixed at load (" + cs_str(v) + ")")
    if not (isinstance(x, str) or isinstance(x, float)):
        raise FormatError(where + ": \"" + field + "\" must be a number or a formula")
    return _evaluate(x, cx.constants(ps, where), where + ", " + field)


def _fixed_keys(keyed, cx, ps, where):
    keys = keyed.get("keys")
    if not isinstance(keys, list) or not _any_string(keys):
        return keyed
    rows = []
    for r in keys:
        if isinstance(r, list) and _any_string(r):
            rows.append([(_fixed(x, cx, ps, "keys", where) if isinstance(x, str) else x) for x in r])
        else:
            rows.append(r)
    copy = dict(keyed)
    copy["keys"] = rows
    return copy


def _evaluate(v, k, where):
    if isinstance(v, float):
        return v
    if isinstance(v, str):
        try:
            return compile_formula(v, k)(0.0)
        except FormatError as e:
            raise FormatError(where + ": " + str(e)) from e
    raise FormatError(where + ": a number or formula is needed")


def _any_string(v):
    if isinstance(v, str):
        return True
    if isinstance(v, list):
        for x in v:
            if _any_string(x):
                return True
    return False


def _uses_name(v, name):
    if isinstance(v, str):
        return _uses(v, name)
    if isinstance(v, list):
        for x in v:
            if _uses_name(x, name):
                return True
    return False


# ------------------------------------------------- time dependence

_NOT_FORMULAS = {"name", "type", "tags", "collection", "interp", "text", "file"}


def _timed(leaf, cx):
    if "time" in leaf.fields or isinstance(leaf.position, dict):
        return True
    if _timed_value(leaf.position, cx) or _timed_value(leaf.rotation, cx):
        return True
    for k, v in leaf.fields.items():
        if k not in _NOT_FORMULAS and k not in _LOAD_FIXED and _timed_value(v, cx):
            return True
    return False


def _timed_value(v, cx):
    if isinstance(v, str):
        if _S.timedText is None:
            _S.timedText = {}
        known = _S.timedText.get(v)
        if known is not None:
            return known
        r = cx.fn.inline(v)
        timed = _uses(r, "t") or "time[" in r
        _S.timedText[v] = timed
        return timed
    if isinstance(v, list):
        for x in v:
            if not isinstance(x, float) and _timed_value(x, cx):
                return True
        return False
    if isinstance(v, dict):
        if "keys" in v:
            return True
        for x in v.values():
            if _timed_value(x, cx):
                return True
        return False
    return False


def _with_times(ps, time):
    p = dict(ps) if ps is not None else {}
    if isinstance(time, list) and len(time) == 2:
        p["__t0"] = time[0]
        p["__t1"] = time[1]
    elif isinstance(time, float):
        p["__t0"] = time
        p["__t1"] = FOREVER
    else:
        p["__t0"] = 0.0
        p["__t1"] = FOREVER
    return p


# ---------------------------------------------------------- file numbers

_numbers_fixed = _IdCache()


def _fix_file_numbers(root, header):
    if _numbers_fixed.has(root):
        return
    _fix_file_numbers_once(root, header)
    _numbers_fixed.set(root, root)


def _fix_file_numbers_once(root, header):
    lib = _Library(root)
    cx = _Context(lib, lib.functions, _angle_rad(header), _speed_of_light(header))
    state = {"ps": None, "done": False}

    def P():
        if not state["done"]:
            state["ps"] = cx.params(lib.parameters, "library.params")
            state["done"] = True
        return state["ps"]

    def one(d, key, p, where):
        if d is None or key not in d:
            return
        v = d[key]
        if isinstance(v, str):
            d[key] = _fixed(v, cx, p(), key, where)
        elif isinstance(v, list) and _any_string(v):
            d[key] = [(_fixed(x, cx, p(), key, where) if isinstance(x, str) else x) for x in v]

    def event(e, p, where):
        for k in ("scale", "time_before", "time_after", "speed"):
            one(e, k, p, where)
        cb = e.get("color_bar")
        if isinstance(cb, dict):
            one(cb, "range", p, where + ", color_bar")

    one(header, "scale", P, "header")
    incs = header.get("include")
    if isinstance(incs, list):
        for i in range(len(incs)):
            if isinstance(incs[i], dict):
                for k in ("position", "rotation", "scale"):
                    one(incs[i], k, P, "header.include " + str(i))
    if lib.eventsEntry is not None:
        event(lib.eventsEntry, P, "library.defaults (events)")
    events = root.get("events")
    if isinstance(events, list):
        for i in range(len(events)):
            e = events[i]
            if not isinstance(e, dict):
                continue
            ep = P
            epd = e.get("params")
            if isinstance(epd, dict) and len(epd) > 0:
                mine = {"v": None}

                def ep(epd=epd, mine=mine, i=i):
                    if mine["v"] is not None:
                        return mine["v"]
                    m = dict(lib.parameters) if P() is not None else {}
                    for k2, v2 in epd.items():
                        m[k2] = v2
                    mine["v"] = cx.params(m, "event " + str(i))
                    return mine["v"]
            event(e, ep, "event " + str(i))


# ------------------------------------------------- the file as written
#
# SceneFormat.Upgrade: the file format as written turned into the form the
# rest of the reader works with, once per parsed file:
#  - "info" taken out of every object of the file;
#  - the file-wide defaults entry (neither "type" nor "tags": its "units" and
#    "scale") made the header's units and scale, with the default units (m,
#    s, GeV, deg) for any left out;
#  - each "functions" split into params and functions;
#  - reserved names refused as function or argument names;
#  - name tags (NameTags).
# (Rotations about z: _Resolver._rot and the includes' turn.)

_upgraded = _IdCache()
_tour_time_units = _IdCache()

_DEFAULT_UNITS = ("length", "m", "time", "s", "energy", "GeV", "angle", "deg")

_RESERVED_NAMES = {
    "t", "s", "time", "position", "focus", "smoothstep", "info", "Math",
    "abs", "acos", "acosh", "asin", "asinh", "atan", "atan2", "atanh", "cbrt", "ceil", "cos", "cosh", "exp", "expm1",
    "floor", "fround", "hypot", "log", "log10", "log1p", "log2", "max", "min", "pow", "round", "sign", "sin", "sinh",
    "sqrt", "tan", "tanh", "trunc",
    "E", "LN10", "LN2", "LOG10E", "LOG2E", "PI", "SQRT1_2", "SQRT2",
}


def _upgrade(root):
    if root is None or _upgraded.has(root):
        return
    tour = "scenes" in root
    _strip_info(root)
    if tour:
        _upgrade_tour(root)
    else:
        _upgrade_world(root)
    _upgraded.set(root, root)


def _strip_info(v):
    if isinstance(v, dict):
        v.pop("info", None)
        for x in v.values():
            _strip_info(x)
    elif isinstance(v, list):
        for x in v:
            _strip_info(x)


def _upgrade_world(root):
    header = root.get("header")
    if not isinstance(header, dict):
        return
    for k in ("units", "scale"):
        if k in header:
            raise FormatError("header: \"" + k + "\" goes in library.defaults, in the entry with neither \"type\" nor \"tags\"")
    lv = root.get("library")
    lib = lv if isinstance(lv, dict) else None
    file_wide = None
    if lib is not None and isinstance(lib.get("defaults"), list):
        defs = lib["defaults"]
        i = 0
        while i < len(defs):
            e = defs[i]
            if not isinstance(e, dict) or "type" in e or "tags" in e:
                i += 1
                continue
            if file_wide is not None:
                raise FormatError("library.defaults " + str(i) + ": two entries with neither \"type\" nor \"tags\"")
            for k in e:
                if k != "units" and k != "scale":
                    raise FormatError("library.defaults " + str(i) + ": the entry with neither \"type\" nor \"tags\" gives only \"units\" and \"scale\" (not \"" + k + "\")")
            file_wide = e
            del defs[i]
    units = {}
    if file_wide is not None and "units" in file_wide:
        ud = file_wide["units"]
        if not isinstance(ud, dict):
            raise FormatError("library.defaults: \"units\" must be an object, e.g. {\"length\": \"km\"}")
        for k, v in ud.items():
            units[k] = v
    for i in range(0, len(_DEFAULT_UNITS), 2):
        if _DEFAULT_UNITS[i] not in units:
            units[_DEFAULT_UNITS[i]] = _DEFAULT_UNITS[i + 1]
    # (after the title, where the reader's header has them)
    given = list(header.items())
    header.clear()
    placed = [False]

    def place():
        header["units"] = units
        if file_wide is not None and "scale" in file_wide:
            header["scale"] = file_wide["scale"]
        placed[0] = True

    for k, v in given:
        header[k] = v
        if k == "title":
            place()
    if not placed[0]:
        place()

    # every "functions" of the file, and where it is
    maps = []

    def owner(d, where):
        if "params" in d:
            raise FormatError(where + ": \"params\" are written in \"functions\" (a function without arguments is a named value)")
        if "functions" in d:
            maps.append((d, where))

    def objects(lst, where):
        if not isinstance(lst, list):
            return
        for i in range(len(lst)):
            if isinstance(lst[i], dict):
                owner(lst[i], where + ", object " + str(i))

    if lib is not None:
        owner(lib, "library")
        defs2 = lib.get("defaults")
        if isinstance(defs2, list):
            for i in range(len(defs2)):
                e = defs2[i]
                if isinstance(e, dict):
                    owner(e, "library.defaults " + str(i))
                    if "objects" in e:
                        objects(e["objects"], "library.defaults " + str(i))
        cols = lib.get("collections")
        if isinstance(cols, dict):
            for key, v in cols.items():
                where = "library.collections \"" + key + "\""
                if isinstance(v, dict):
                    owner(v, where)
                else:
                    objects(v, where)
    if "objects" in root:
        objects(root["objects"], "objects")
    events = root.get("events")
    if isinstance(events, list):
        for i in range(len(events)):
            e = events[i]
            if isinstance(e, dict):
                owner(e, "event " + str(i))
                if "objects" in e:
                    objects(e["objects"], "event " + str(i))
    _split_functions(maps)
    _name_tags(root, lib)


def _name_tags(root, lib):
    """Name tags as the reader has them: an object's "name_tag" {"text",
    "position"} its "name" and "name_position"; a defaults entry's (a
    position only) its entries' "name_position"; a collection object's its
    GROUP_TAG; an object of type "name_tag" ("text") a named label."""

    def one(o, where, entry):
        for k in ("name", "name_position"):
            if k in o:
                raise FormatError(where + ": objects have no \"" + k + "\": \"name_tag\": {\"text\": ..., \"position\": ...} shows text beside " +
                                  "an object, and \"tags\" are how defaults and tours find it")
        tv = o.get("type")
        label = isinstance(tv, str) and tv.strip().lower() == "name_tag"
        if label and not entry:
            if "name_tag" in o:
                raise FormatError(where + ": a \"name_tag\" object is a label itself (its \"text\"), without a \"name_tag\"")
            if "collection" in o:
                raise FormatError(where + ": a \"name_tag\" object can't be a collection's")
            lt = o.get("text")
            if not (isinstance(lt, str) and len(lt.strip()) > 0):
                raise FormatError(where + ": a \"name_tag\" object needs \"text\"")
            del o["text"]
            o["name"] = lt.strip()
            return
        if "name_tag" not in o:
            return
        nt = o["name_tag"]
        if not isinstance(nt, dict):
            raise FormatError(where + ": \"name_tag\" must be {\"text\": ..., \"position\": [x, y, z]}")
        for k in nt:
            if k != "text" and k != "position":
                raise FormatError(where + ": \"name_tag\" has \"text\" and \"position\" (not \"" + k + "\")")
        del o["name_tag"]
        text = nt.get("text")
        pos = nt.get("position")
        if entry:
            if text is not None:
                raise FormatError(where + ": a defaults entry's \"name_tag\" gives only a \"position\" (each object gives its own \"text\")")
            if pos is not None:
                o["name_position"] = pos
            return
        if not isinstance(text, str) or len(text.strip()) == 0:
            raise FormatError(where + ": \"name_tag\" needs \"text\"")
        if "collection" in o:
            o[GROUP_TAG] = nt
            nt["text"] = text.strip()
            return
        o["name"] = text.strip()
        if pos is not None:
            o["name_position"] = pos

    def objects(lst, where):
        if isinstance(lst, dict):
            one(lst, where, False)
            return
        if not isinstance(lst, list):
            return
        for i in range(len(lst)):
            if isinstance(lst[i], dict):
                one(lst[i], where + ", object " + str(i), False)

    if lib is not None:
        defs = lib.get("defaults")
        if isinstance(defs, list):
            for i in range(len(defs)):
                e = defs[i]
                if isinstance(e, dict):
                    events = isinstance(e.get("type"), str) and e["type"] == "events"
                    if not events:
                        one(e, "library.defaults " + str(i), True)
                    if "objects" in e:
                        objects(e["objects"], "library.defaults " + str(i))
        cols = lib.get("collections")
        if isinstance(cols, dict):
            for key, v in cols.items():
                objects(v, "library.collections \"" + key + "\"")
    if "objects" in root:
        objects(root["objects"], "objects")
    evl = root.get("events")
    if isinstance(evl, list):
        for i in range(len(evl)):
            e = evl[i]
            if isinstance(e, dict) and "objects" in e:
                objects(e["objects"], "event " + str(i))


def _split_functions(maps):
    """Each "functions" split into the reader's params (named values that
    don't change) and functions (with arguments, or changing: a named value
    of t or s, or of one that is, anywhere in the file)."""
    if not maps:
        return
    named = {}
    changing = set()
    for owner, where in maps:
        defs = owner["functions"]
        if not isinstance(defs, dict):
            raise FormatError(where + ": \"functions\" must be an object of names and formulas")
        seen = set()
        for key, v in defs.items():
            sig = key.strip()
            op = sig.find("(")
            name = (sig[:op] if op >= 0 else sig).strip()
            if name in seen:
                raise FormatError(where + ": two functions named \"" + name + "\"")
            seen.add(name)
            if name in _RESERVED_NAMES:
                raise FormatError(where + ": \"" + name + "\" is a reserved name and can't name a function")
            if op >= 0:
                if not sig.endswith(")"):
                    raise FormatError(where + ": \"" + key + "\" must be name(args)")
                for a in sig[op + 1:len(sig) - 1].split(","):
                    an = a.split("=")[0].strip()
                    if len(an) > 0 and an in _RESERVED_NAMES:
                        raise FormatError(where + ": \"" + key + "\": \"" + an + "\" is a reserved name and can't name an argument")
                continue
            if isinstance(v, str):
                named.setdefault(name, []).append(v)
                if _uses(v, "t") or _uses(v, "s") or "time[" in v:
                    changing.add(name)
            elif not isinstance(v, float):
                raise FormatError(where + ": \"" + name + "\" must be a number or a formula")
    more = True
    while more:
        more = False
        for name, texts in named.items():
            if name in changing:
                continue
            for text in texts:
                for c in list(changing):
                    if _uses(text, c):
                        changing.add(name)
                        more = True
                        break
                if name in changing:
                    break
            if more:
                break
    for owner, where in maps:
        defs = owner["functions"]
        fns = ps = None
        for key, v in defs.items():
            sig = key.strip()
            if "(" in sig:
                if fns is None:
                    fns = {}
                fns[key] = v
            elif sig in changing:
                if fns is None:
                    fns = {}
                fns[sig + "()"] = fmt_r(v) if isinstance(v, float) else v
            else:
                if ps is None:
                    ps = {}
                ps[sig] = v
        if fns is not None:
            owner["functions"] = fns
        else:
            del owner["functions"]
        if ps is not None:
            owner["params"] = ps


def _upgrade_tour(root):
    """A tour's units ("length", "time": the defaults entry without tags)
    made the header's length unit and its time unit; its "functions" split
    as a world's."""
    header = root.get("header")
    if not isinstance(header, dict):
        return
    if "units" in header:
        raise FormatError("header: \"units\" goes in library.defaults, in the entry without \"tags\"")
    lib = root.get("library")
    if not isinstance(lib, dict):
        return
    defs = lib.get("defaults")
    if isinstance(defs, list):
        had = False
        i = 0
        while i < len(defs):
            e = defs[i]
            if not isinstance(e, dict) or "tags" in e or "units" not in e:
                i += 1
                continue
            if had:
                raise FormatError("library.defaults " + str(i) + ": the tour's units are given twice")
            had = True
            ud = e["units"]
            if not isinstance(ud, dict):
                raise FormatError("library.defaults " + str(i) + ": \"units\" must be an object, e.g. {\"length\": \"m\"}")
            for k, v in ud.items():
                if not isinstance(v, str):
                    raise FormatError("library.defaults " + str(i) + ": units." + k + " must be a name, e.g. \"m\"")
                if k == "length":
                    header["units"] = {"length": v}
                elif k == "time":
                    _tour_time_units.set(root, v)
                else:
                    raise FormatError("library.defaults " + str(i) + ": a tour's \"units\" has only \"length\" and \"time\"")
            del e["units"]
            if len(e) == 0:
                del defs[i]
            else:
                i += 1
    if "params" in lib:
        raise FormatError("library: \"params\" are written in \"functions\" (a function without arguments is a named value)")
    if "functions" in lib:
        _split_functions([(lib, "library")])


# ---------------------------------------------------------- known fields

_ROOT_FIELDS = {"header", "library", "objects", "events"}
_HEADER_FIELDS = {"version", "title", "units", "scale", "include", "hidden", "finish_text", "info"}
_INCLUDE_FIELDS = {"file", "as", "position", "rotation", "scale"}
_LIBRARY_FIELDS = {"params", "functions", "collections", "defaults"}
_EVENT_FIELDS = {"name", "tags", "objects", "units", "scale", "params", "functions", "text", "speed",
                 "time_before", "time_after", "show_time", "color_bar", "event", "info"}
_OBJECT_FIELDS = {"type", "name", "tags", "collection", "position", "rotation", "params", "functions", "time", "size", "color", "glow",
                  "draw_order", "vertices", "profile", "arc", "sides", "segment", "thickness", "info", "file", "accept_light",
                  "name_position", GROUP_TAG}   # (GROUP_TAG: the file's "name_tag", as _name_tags reads it)


def _check_fields(root):
    _check(root, _ROOT_FIELDS, "the file")
    header = root.get("header")
    if isinstance(header, dict):
        _check(header, _HEADER_FIELDS, "header")
        incs = header.get("include")
        if isinstance(incs, list):
            for i in range(len(incs)):
                if isinstance(incs[i], dict):
                    _check(incs[i], _INCLUDE_FIELDS, "header.include " + str(i))
    lib = root.get("library")
    if isinstance(lib, dict):
        _check(lib, _LIBRARY_FIELDS, "library")
        cols = lib.get("collections")
        if isinstance(cols, dict):
            for key, v in cols.items():
                if isinstance(v, dict):
                    _check(v, _OBJECT_FIELDS, "library.collections \"" + key + "\"")
                elif isinstance(v, list):
                    for k in range(len(v)):
                        if isinstance(v[k], dict):
                            _check(v[k], _OBJECT_FIELDS, "library.collections \"" + key + "\", member " + str(k))
        defs = lib.get("defaults")
        if isinstance(defs, list):
            for k in range(len(defs)):
                e = defs[k]
                if isinstance(e, dict) and not ("type" in e and _as_str(e["type"]) == "events"):
                    _check(e, _OBJECT_FIELDS, "library.defaults " + str(k))
                elif isinstance(e, dict) and isinstance(e.get("objects"), list):
                    _objects(e["objects"], "library.defaults (events)")
    objs = root.get("objects")
    if isinstance(objs, list):
        _objects(objs, "objects")
    evs = root.get("events")
    if isinstance(evs, list):
        for i in range(len(evs)):
            e = evs[i]
            if isinstance(e, dict):
                _check(e, _EVENT_FIELDS, "event " + str(i))
                if isinstance(e.get("objects"), list):
                    _objects(e["objects"], "event " + str(i))


def _objects(objs, where):
    for i in range(len(objs)):
        if isinstance(objs[i], dict):
            _check(objs[i], _OBJECT_FIELDS, where + ", object " + str(i))


def _check(d, known, where):
    for k in d:
        if k not in known:
            if k == "group":
                raise FormatError(where + ": \"group\" is now \"tags\"")
            if k == "loop":
                raise FormatError(where + ": \"loop\" isn't a file setting: the event menu's Loop button sets looping")
            raise FormatError(where + ": unknown field \"" + k + "\"" +
                              (" (notes go in \"info\", which VIRTUE never reads)" if k in ("source", "notes") else ""))


# ---------------------------------------------------------------- models

def _reset(keep=None):
    """Per public call: the C# process-wide state, as a fresh harness run has it.
    (keep: the root being read, whose upgrade -- once per parsed root, as the
    C#'s -- is kept, so the same root can be given to more than one call.)"""
    for cache in (_upgraded, _tour_time_units):
        kept = cache.d.get(id(keep)) if keep is not None else None
        cache.clear()
        if kept is not None:
            cache.d[id(keep)] = kept
    _numbers_fixed.clear()
    _S.paths = _S.changing = _S.timedText = None
    _S.lastEventTags = _S.lastEventTagObjects = None
    del warnings[:]


def to_old_model(root, path=None, read_include_fn=None):
    """SceneFormat.ToOldModel(root, path, read): the model side as the old layout.
    read_include_fn(from_path, file) -> (text, full_path); None: includes can't be read."""
    _reset(root)
    if path is not None:
        path = os.path.abspath(path)
    return _to_old_model(root, path, read_include_fn, [], 0.0)


def _to_old_model(root, path, read, chain_of_files, top_scale):
    _upgrade(root)
    header = _as_dict(root.get("header"))
    if header is None:
        raise FormatError("the file has no \"header\"")
    _check_fields(root)
    _fix_file_numbers(root, header)
    if len(chain_of_files) == 0:
        top_scale = _header_scale(header)
    old, moving = _to_old_model_own(root, header, path)
    old_header = old["header"]
    moving_box = [moving]

    def done():
        old_header.pop(MOVING, None)
        if moving_box[0]:
            old_header["scene_moving" if len(chain_of_files) == 0 else MOVING] = True

    includes = header.get("include")
    if not isinstance(includes, list) or len(includes) == 0:
        done()
        return old
    if read is None or path is None:
        raise FormatError("header.include: this build can't read included files yet")
    components = old["components"]
    rad = _angle_rad(header)
    unity = _unity_per_unit(header, len(chain_of_files) == 0, top_scale)
    aliases = set()
    for n in range(len(includes)):
        where = "header.include " + str(n)
        inc = includes[n]
        if not isinstance(inc, dict) or not isinstance(inc.get("file"), str):
            raise FormatError(where + ": needs {\"file\": ..., \"as\": ...}")
        file = inc["file"]
        alias = inc.get("as")
        if not isinstance(alias, str) or len(alias.strip()) == 0:
            raise FormatError(where + ": needs \"as\" (the name tours use for it)")
        alias = alias.strip()
        if alias.startswith("/") or alias.endswith("/") or alias == "*":
            raise FormatError(where + ": \"as\" can't start or end with \"/\" or be \"*\"")
        if alias in aliases:
            raise FormatError(where + ": two includes named \"" + alias + "\"")
        aliases.add(alias)
        if len(chain_of_files) + 1 >= MAX_INCLUDE_DEPTH:
            raise FormatError(where + ": includes nested more than " + str(MAX_INCLUDE_DEPTH) + " deep")
        text, full = read(path, file)
        for p in chain_of_files:
            if p.lower() == full.lower():
                raise FormatError(where + ": \"" + file + "\" includes itself (" + " -> ".join(chain_of_files) + " -> " + full + ")")
        inc_root = load_json(text)
        if not isinstance(inc_root, dict) or not is_scene(inc_root):
            raise FormatError(where + ": \"" + file + "\" isn't a world file")
        chain2 = list(chain_of_files) + [path]
        try:
            inc_old = _to_old_model(inc_root, full, read, chain2, top_scale)
        except FormatError as e:
            raise FormatError("\"" + file + "\": " + str(e)) from e
        ih = inc_old.get("header")
        if isinstance(ih, dict) and MOVING in ih:
            moving_box[0] = True
        inc_header = inc_root["header"]
        inc_rad = _angle_rad(inc_header)
        s = 1.0
        if "scale" in inc:
            sd = inc["scale"]
            if not isinstance(sd, float) or not (sd > 0) or math.isinf(sd):
                raise FormatError(where + ": \"scale\" must be a number above 0")
            s = sd
        if not _has_units(inc_header):
            s /= unity
        elif len(chain_of_files) > 0 and not _has_units(header):
            s *= _metres_per(inc_header) * top_scale
        else:
            s *= _metres_per(inc_header) / _metres_per(header)
        off = _numbers(inc["position"], 3) if "position" in inc else [0.0, 0.0, 0.0]
        turn_e = _numbers(inc["rotation"], 3) if "rotation" in inc else [0.0, 0.0, 0.0]
        if off is None or turn_e is None:
            raise FormatError(where + ": \"position\" and \"rotation\" must be three numbers")
        turn_e[2] = 0.0 if turn_e[2] == 0.0 else -turn_e[2]   # (the file's turn about z, counterclockwise: see _neg_z)
        turn = _to_unity(turn_e, rad)
        esc = escape_ref(alias)
        for c in inc_old["components"]:
            if not isinstance(c, dict):
                continue
            if len(components) >= MAX_PARTS:
                raise FormatError(where + ": more than " + str(MAX_PARTS) + " parts with its includes")
            _place_included(c, off, turn, s, inc_rad, rad, where)
            own = _as_str(c.get("include_ref")) if "include_ref" in c else None
            gv = c.get("group")
            g = gv if isinstance(gv, str) else ""
            lp = c.get("list_position")
            top = lp if isinstance(lp, float) else -1.0
            c["group"] = esc + "/" + g if own is not None else esc + "/" + escape_ref(g)
            tl = c.get("tags")
            if isinstance(tl, list):
                c["tags"] = [(esc + "/" + cs_str(t) if own is not None else esc + "/" + escape_ref(_as_str(t))) for t in tl]
            c["include_ref"] = esc + "/" + own if own is not None else esc + "/" + str(cs_int(top))
            c["list_position"] = -1.0
            components.append(c)
    done()
    return old


def _metres_per(header):
    units = header.get("units")
    unit = "m"
    if isinstance(units, dict) and isinstance(units.get("length"), str):
        unit = units["length"]
    m = length_unit_to_scale(unit)
    return m if m > 0 else 1.0


def _has_units(header):
    return "units" in header


def _header_scale(header):
    v = header.get("scale")
    return v if isinstance(v, float) and v > 0 and not math.isinf(v) else 1.0


def _unity_per_unit(header, opened, top_scale):
    return 1.0 if (not opened and not _has_units(header)) else _metres_per(header) * top_scale


def _place_included(c, off, turn, s, inc_rad, rad, where):
    tv = c.get("type")
    type_ = _as_str(tv) if "type" in c else ""
    if "name_position" in c:
        c["name_position"] = _moved(c["name_position"], [0.0, 0.0, 0.0], turn, s, where)
    if type_ == "line":
        # (a bent curve's piece: its neighbors' points too, for its joins)
        for k in ("start", "end", "prev", "next"):
            if k in c:
                c[k] = _moved(c[k], off, turn, s, where)
        for k in ("thickness", "width"):
            if isinstance(c.get(k), float):
                c[k] = c[k] * s
        return
    c["position"] = _moved(c["position"] if "position" in c else [0.0, 0.0, 0.0], off, turn, s, where)
    e0 = _numbers(c["rotation"], 3) if "rotation" in c else [0.0, 0.0, 0.0]
    if e0 is None:
        raise FormatError(where + ": an included part's rotation must be numbers")
    for i in range(3):
        e0[i] *= inc_rad / rad
    c["rotation"] = _from_unity(_qmul(turn, _to_unity(e0, rad)), rad)
    if s == 1.0:
        return
    if type_ in ("spheroid", "token"):
        if "size" in c:
            c["size"] = _scaled(c["size"], s)
    elif type_ == "hexahedron":
        if "vertices" in c:
            c["vertices"] = _scaled(c["vertices"], s)
    elif type_ == "toroid":
        for k in ("length", "inner_offset"):
            if k in c:
                c[k] = _scaled(c[k], s)
        radii = c.get("radii")
        if isinstance(radii, dict):
            for k in list(radii.keys()):
                radii[k] = _scaled(radii[k], s)
    elif type_ == "revolved":
        # (z, r pairs: both lengths; the arc is an angle)
        if "profile_zr" in c:
            c["profile_zr"] = _scaled(c["profile_zr"], s)


def _moved(point, off, turn, s, where):
    p = _numbers(point, 3)
    if p is None:
        raise FormatError(where + ": an included part's place must be numbers")
    scaled = [p[0] * s, p[1] * s, p[2] * s]
    t = _turned(scaled, turn, where)
    if t is None:
        t = scaled
    return [t[0] + off[0], t[1] + off[1], t[2] + off[2]]


def _scaled(v, s):
    if isinstance(v, float):
        return v * s
    if isinstance(v, list):
        return [_scaled(x, s) for x in v]
    return v


def escape_ref(label):
    return (label or "").replace("/", "//")


def split_ref(r):
    segs = []
    cur = []
    i = 0
    n = len(r)
    while i < n:
        if r[i] == "/":
            if i + 1 < n and r[i + 1] == "/":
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


# ------------------------------------------------------------------ tours

def is_tour(root):
    if "stops" in root:
        return True
    h = root.get("header")
    return "scenes" in root and isinstance(h, dict) and "include" in h


_TOUR_HEADER_FIELDS = {"version", "title", "units", "include", "hidden", "camera_editor", "info"}
TRANSITION_PATH_KEY = "transition_path"
EVENT_SHOW = "objects_show"
EVENT_OUTLINE = "objects_outline"
EVENT_NAME_TAGS = "objects_name_tags"
MODEL_NAME_TAGS = "tags_active"
REF_LABEL = "\u0001"


def to_old_tour_scanned(root, files, names, model_alias, event_labels):
    """SceneFormat.ToOldTour(root, files, names, modelAlias, eventLabels)."""
    _upgrade(root)
    header = _as_dict(root.get("header"))
    if header is None:
        raise FormatError("the tour has no \"header\"")
    if names is None:
        names = []
    tour_alias = None
    inc = header.get("include")
    if isinstance(inc, list) and len(inc) > 0 and isinstance(inc[0], dict) and "as" in inc[0]:
        tour_alias = _as_str(inc[0]["as"])
    event_alias = tour_alias
    if tour_alias == model_alias:
        tour_alias = None
    oh = dict(files) if files is not None else {"version": "4.0.0"}
    oh.pop("defaults", None)
    for k, v in header.items():
        if k not in _TOUR_HEADER_FIELDS:
            raise FormatError("header: unknown field \"" + k + "\"" + _name_tag_hint(k))
        if k != "version" and k != "include":
            oh[k] = v
    defs = _tour_defaults(root)
    old_defaults = {}
    scenes = []
    if "stops" in root:
        raise FormatError("\"stops\": the old name of a tour's list; it is \"scenes\" now")
    stops = root.get("scenes")
    if isinstance(stops, list):
        lib_state = {}
        # (the tour's time unit, for its transitions: s when it gives none)
        seconds_per_unit = 1.0
        if _tour_time_units.has(root):
            tour_time = _tour_time_units.get(root)
            ok, ns_per = time_unit_to_ns(tour_time)
            if not ok or not (ns_per > 0):
                raise FormatError("library.defaults: unknown time unit \"" + tour_time + "\"")
            seconds_per_unit = ns_per * 1e-9

        def use_library():
            if lib_state:
                return
            tl = _Library(root)
            tcx = _Context(tl, tl.functions, 1.0, 0.0)
            lib_state["cx"] = tcx
            lib_state["ps"] = tcx.params(tl.parameters, "library.params")

        stop_count = 0
        for i in range(len(stops)):
            s = stops[i]
            if not isinstance(s, dict):
                continue
            if "transition" in s:
                raise FormatError("scene " + str(i) + ": \"transition\" isn't a scene field: a transition is a scene of its own, " +
                                  "whose camera has a \"time\" or formulas of t or keys")
            if "wait" in s and not isinstance(s["wait"], bool):
                raise FormatError("scene " + str(i) + ": \"wait\" must be true or false")
            if "loop" in s and not isinstance(s["loop"], bool):
                raise FormatError("scene " + str(i) + ": \"loop\" must be true or false")
            if "autoplay_seconds" in s and not isinstance(s["autoplay_seconds"], float):
                if not isinstance(s["autoplay_seconds"], str):
                    raise FormatError("scene " + str(i) + ": \"autoplay_seconds\" must be a number or a formula without t")
                use_library()
                s["autoplay_seconds"] = _fixed(s["autoplay_seconds"], lib_state["cx"], lib_state["ps"], "autoplay_seconds", "scene " + str(i))
            path = None
            cd = s.get("camera")
            if isinstance(cd, dict):
                formulas = "time" in cd
                for k in ("position", "focus"):
                    if k in cd:
                        v = cd[k]
                        if isinstance(v, str) or isinstance(v, dict) or _any_string(v):
                            formulas = True
                if formulas:
                    use_library()
                if formulas and _is_transition_camera(cd, lib_state["cx"]):
                    path = _transition_path(cd, lib_state["cx"], lib_state["ps"], "scene " + str(i), seconds_per_unit)
                else:
                    for k in ("position", "focus"):
                        vl = cd.get(k)
                        if isinstance(vl, list) and _any_string(vl):
                            use_library()
                            cd[k] = [(_fixed(x, lib_state["cx"], lib_state["ps"], "camera " + k, "scene " + str(i))
                                      if isinstance(x, str) else x) for x in vl]
            if path is None:
                stop_count += 1
            d, key = _stop_defaults(defs, s, "scene " + str(i))
            if d is not None and isinstance(d.get("autoplay_seconds"), str):
                use_library()
                d["autoplay_seconds"] = _fixed(d["autoplay_seconds"], lib_state["cx"], lib_state["ps"], "autoplay_seconds", "library.defaults")
            def_objects = _as_dict(d.get("objects")) if d is not None and "objects" in d else None
            o = _old_scene(s, names, model_alias, tour_alias, "scene " + str(i),
                           def_objects if def_objects is not None else _NO_DEFAULTS, event_labels, event_alias)
            if d is not None:
                od = old_defaults.get(key)
                if od is None:
                    od = _old_scene(d, names, model_alias, tour_alias, "library.defaults", None, None, event_alias)
                    old_defaults[key] = od
                _fill_stop(o, od)
            if path is not None:
                o[TRANSITION_PATH_KEY] = path
                oc = o.get("camera")
                if isinstance(oc, dict):
                    kept = dict(oc)
                    kept.pop("position", None)
                    kept.pop("focus", None)
                    kept.pop("time", None)
                    o["camera"] = kept
            scenes.append(o)
        if len(stops) > 0 and stop_count == 0:
            raise FormatError("\"scenes\": a tour needs at least one stop (a scene whose camera is fixed); every scene here is a transition")
    return {"header": oh, "scenes": scenes}


def _tour_color_bar(v, where):
    if not isinstance(v, dict) or not isinstance(v.get("show"), bool):
        raise FormatError(where + " must be {\"show\": true} or {\"show\": false}")
    for k in v:
        if k == "range" or k == "scale":
            raise FormatError(where + ": \"" + k + "\" can't be set in a tour; the color bar's scale and range come from the world file")
        elif k != "show":
            raise FormatError(where + ": unknown setting \"" + k + "\"")
    return {"show": v["show"]}


def _is_keyframes(v):
    return isinstance(v, dict) and "keys" in v


def _is_transition_camera(cd, cx):
    if "time" in cd:
        return True
    for k in ("position", "focus"):
        if k not in cd:
            continue
        v = cd[k]
        if _is_keyframes(v):
            return True
        if isinstance(v, str):
            v = [v]
        if not isinstance(v, list):
            continue
        for x in v:
            if not isinstance(x, str):
                continue
            r = cx.fn.inline(x)
            if _uses(r, "t") or "[" in r:
                return True
    return False


def _transition_path(cd, cx, ps, where, seconds_per_unit):
    """A transition's camera as TourPath reads it: "start" and "end" its
    time (camera "time" [start, end], else 0 to the last key's time), in the
    tour's time unit; "seconds_per_unit" that unit."""
    for k in cd:
        if k not in ("position", "focus", "time", "projection"):
            raise FormatError(where + ": unknown camera setting \"" + k + "\"")
    path = {}
    start, end = 0.0, math.nan
    if "time" in cd:
        tv = cd["time"]
        if isinstance(tv, list) and _any_string(tv):
            tv = [(_fixed(x, cx, ps, "camera time", where) if isinstance(x, str) else x) for x in tv]
        tt = _numbers(tv, 2)
        if tt is None or not (tt[1] > tt[0]):
            raise FormatError(where + ": camera \"time\" must be [start, end] with end after start")
        start = tt[0]
        end = tt[1]
    for k in ("position", "focus"):
        if k not in cd:
            continue
        v = cd[k]
        field = where + ", camera " + k
        if _is_keyframes(v):
            fixed_keys = _fixed_keys(v, cx, ps, field) if _any_string(v["keys"]) else v
            rows = fixed_keys.get("keys")
            if (isinstance(rows, list) and len(rows) > 0 and isinstance(rows[-1], list) and len(rows[-1]) > 0 and
                    isinstance(rows[-1][0], float)):
                lt = rows[-1][0]
                if end != end or "time" not in cd:
                    end = lt if end != end else _max(end, lt)
            else:
                raise FormatError(field + ": \"keys\" must be a list of [t, x, y, z]")
            path[k] = fixed_keys
            continue
        if isinstance(v, str):
            v = cx.array(v, 3, k, where)
        if not isinstance(v, list) or len(v) != 3:
            raise FormatError(field + " must be [x, y, z] (numbers or formulas) or keys")
        out = []
        for x in v:
            if isinstance(x, float):
                out.append(x)
            elif isinstance(x, str):
                out.append(cx.fn.inline(x))
            else:
                raise FormatError(field + ": each value must be a number or a formula")
        path[k] = out
    if end != end:
        raise FormatError(where + ": a transition needs an end: camera \"time\" [start, end] or keys whose last time is the end")
    if not (end > start):
        raise FormatError(where + ": a transition's end (camera \"time\" or last key) must be after its start")
    path["start"] = start
    path["end"] = end
    path["seconds_per_unit"] = seconds_per_unit
    k2 = {}
    if ps is not None:
        for key, v in ps.items():
            if isinstance(v, float):
                k2[key] = v
    path["params"] = k2
    return path


class _StopDefault:
    def __init__(self, index):
        self.index = index
        self.tags = None
        self.fields = {}


def _tour_defaults(root):
    lst = []
    lib = root.get("library")
    if not isinstance(lib, dict) or lib.get("defaults") is None:
        return lst
    dv = lib["defaults"]
    if isinstance(dv, dict):
        raise FormatError("library.defaults: the old form (one set of stop fields); it is a list of entries now, " +
                          "e.g. [{\"type\": \"stop\", \"objects\": {\"outline\": []}}]")
    if not isinstance(dv, list):
        raise FormatError("library.defaults must be a list of entries")
    for k in range(len(dv)):
        where = "library.defaults " + str(k)
        e = dv[k]
        if not isinstance(e, dict):
            raise FormatError(where + ": an entry must be an object")
        sd = _StopDefault(k)
        for key, v in e.items():
            if key == "type":
                raise FormatError(where + ": entries have no \"type\" (the old form); they match scenes by " +
                                  "\"tags\", and one without tags matches every scene")
            elif key == "tags":
                sd.tags = _stop_tags(v, where)
            elif key == "color_bar":
                raise FormatError(where + ": \"color_bar\" isn't a scene field: a tour only shows or hides the bar, " +
                                  "with \"event\": {\"color_bar\": {\"show\": true}}")
            elif key in ("objects", "camera", "text", "event"):
                if not isinstance(v, dict):
                    raise FormatError(where + ": \"" + key + "\" must be an object")
                sd.fields[key] = v
            elif key in ("wait", "loop"):
                if not isinstance(v, bool):
                    raise FormatError(where + ": \"" + key + "\" must be true or false")
                sd.fields[key] = v
            elif key == "autoplay_seconds":
                # (a formula: worked out with the tour's functions, to_old_tour_scanned)
                if not isinstance(v, float) and not isinstance(v, str):
                    raise FormatError(where + ": \"autoplay_seconds\" must be a number or a formula without t")
                sd.fields[key] = v
            else:
                raise FormatError(where + ": unknown field \"" + key + "\"")
        lst.append(sd)
    return lst


def _stop_tags(v, where):
    if isinstance(v, str):
        return [v]
    if isinstance(v, list) and all(isinstance(x, str) for x in v):
        return list(v)
    raise FormatError(where + ": \"tags\" must be a label or a list of labels")


def _stop_defaults(defs, stop, where):
    if len(defs) == 0:
        return None, None
    own = _stop_tags(stop["tags"], where) if "tags" in stop else []
    matched = []
    for e in defs:
        tag = -1
        if e.tags is not None:
            for k in range(len(own)):
                if tag >= 0:
                    break
                if any(_same_ci(x, own[k]) for x in e.tags):
                    tag = k
            if tag < 0:
                continue
        matched.append((e, 2 if e.tags is not None else 1, 0 if tag < 0 else tag))
    if not matched:
        return None, None
    result = {}
    frm = []
    for field in ("objects", "camera", "text", "event"):
        sub_keys = []
        for m in matched:
            fv = m[0].fields.get(field)
            if field in m[0].fields:
                for sk in fv:
                    if sk not in sub_keys:
                        sub_keys.append(sk)
        if not sub_keys:
            continue
        own_field = _as_dict(stop.get(field)) if field in stop else None
        merged = {}
        for sk in sub_keys:
            best = None
            value = None
            for m in matched:
                if not (field in m[0].fields and sk in m[0].fields[field]):
                    continue
                v = m[0].fields[field][sk]
                if best is None or m[1] > best[1] or (m[1] == best[1] and m[2] < best[2]):
                    best = m
                    value = v
                elif m[1] == best[1] and m[2] == best[2] and not _same_value(v, value) and not (own_field is not None and sk in own_field):
                    raise FormatError(where + ": library.defaults " + str(best[0].index) + " and " + str(m[0].index) +
                                      " give different " + field + "." + sk + " (the stop can give its own)")
            merged[sk] = value
            frm.append(field + "." + sk + "=" + str(best[0].index))
        result[field] = merged
    for field in ("wait", "loop", "autoplay_seconds"):
        best = None
        value = None
        for m in matched:
            if field not in m[0].fields:
                continue
            v = m[0].fields[field]
            if best is None or m[1] > best[1] or (m[1] == best[1] and m[2] < best[2]):
                best = m
                value = v
            elif m[1] == best[1] and m[2] == best[2] and not _same_value(v, value) and field not in stop:
                raise FormatError(where + ": library.defaults " + str(best[0].index) + " and " + str(m[0].index) +
                                  " give different " + field + " (the scene can give its own)")
        if best is None:
            continue
        result[field] = value
        frm.append(field + "=" + str(best[0].index))
    if not result:
        return None, None
    return result, ";".join(frm)


def _fill_stop(o, d):
    for k, v in d.items():
        if isinstance(v, dict):
            if k in o:
                mine = o[k]
                if isinstance(mine, dict):
                    for ik, iv in v.items():
                        if ik not in mine:
                            mine[ik] = iv
            elif k != "event":
                o[k] = dict(v)
        elif k not in o:
            o[k] = v


_NO_DEFAULTS = {}


def _is_name_tag_field(k):
    n = k.replace("_", "").replace(" ", "").lower()
    return "nametag" in n or n == "names" or n == "shownames" or n == "labels"


def _name_tag_hint(k):
    return " (a tour scene lists the objects whose name tags it shows in \"objects\": {\"name_tags\": [...]})" if _is_name_tag_field(k) else ""


def _old_scene(s, names, alias, tour_alias, where, def_objects, event_labels=None, event_alias=None):
    o = {}
    is_defaults = def_objects is None
    has_event = len(names) > 0
    settings = None
    for k, v in s.items():
        if k == "objects":
            if not isinstance(v, dict):
                raise FormatError(where + ": \"objects\" must be {\"show\": [...], \"outline\": [...], \"name_tags\": [...]}")
            for ok in v:
                if ok not in ("show", "outline", "name_tags"):
                    raise FormatError(where + ": unknown field \"objects." + ok + "\" (\"objects\" holds show, outline and name_tags)")
            model = {}
            own_model = event_alias is not None and alias == event_alias
            if "show" in v:
                model["components"] = _old_refs(v["show"], alias, tour_alias, where, has_event, own_model)
            if "outline" in v:
                model["lines_active"] = _old_refs(v["outline"], alias, tour_alias, where, has_event, own_model)
            if "name_tags" in v:
                model[MODEL_NAME_TAGS] = _old_refs(v["name_tags"], alias, tour_alias, where, has_event, own_model)
            o["model"] = model
        elif k == "event":
            if not isinstance(v, dict):
                raise FormatError(where + ": \"event\" must be an object")
            settings = {}
            for ek, evv in v.items():
                if ek == "name":
                    raise FormatError(where + ": event.name isn't read: a stop plays the event whose objects its objects.show or " +
                                      "objects.outline select (by the event's tags)")
                if ek == "loop":
                    raise FormatError(where + ": event.loop isn't read: looping is the scene's own \"loop\": true (beside \"event\")")
                if ek == "show" or ek == "outline":
                    raise FormatError(where + ": event." + ek + " isn't read: moving objects go in the stop's objects." + ek)
                if ek == EVENT_SHOW or ek == EVENT_OUTLINE or ek == EVENT_NAME_TAGS or ek == "index":
                    raise FormatError(where + ": unknown event setting \"" + ek + "\"")
                if _is_name_tag_field(ek):
                    raise FormatError(where + ": unknown event setting \"" + ek + "\"" + _name_tag_hint(ek))
                if ek == "color_bar":
                    o["color_bar"] = _tour_color_bar(evv, where + ", event.color_bar")
                    continue
                settings[ek] = evv
            o["event"] = None
        elif k == "color_bar":
            raise FormatError(where + ": \"color_bar\" isn't a scene field: a tour only shows or hides the bar, " +
                              "with \"event\": {\"color_bar\": {\"show\": true}}")
        elif k == "file":
            raise FormatError(where + ": stops showing another include (\"file\") aren't read yet")
        elif k == "tags":
            pass
        elif k in ("camera", "text", "wait", "loop", "autoplay_seconds"):
            o[k] = v
        else:
            raise FormatError(where + ": unknown field \"" + k + "\"" + _name_tag_hint(k))
    if is_defaults:
        if settings is not None:
            o["event"] = settings
        return o
    so = _as_dict(s.get("objects")) if "objects" in s else None
    show_refs = outline_refs = tag_refs = None
    for key in ("show", "outline", "name_tags"):
        if so is not None and key in so:
            refs = so[key]
        elif def_objects is not None and key in def_objects:
            refs = def_objects[key]
        else:
            refs = None
        r = _event_refs(refs, event_alias if event_alias is not None else tour_alias)
        if key == "show":
            show_refs = r
        elif key == "outline":
            outline_refs = r
        else:
            tag_refs = r
    picked = []
    if event_labels is not None:
        for k in range(len(event_labels)):
            if _selects(event_labels[k], show_refs) or _selects(event_labels[k], outline_refs) or _selects(event_labels[k], tag_refs):
                picked.append(k)
        # ("*" shows every object, but never chooses among events: the other
        # references do, and with none it plays the only event)
        if not picked and len(event_labels) == 1 and (_has_wildcard(show_refs) or _has_wildcard(outline_refs) or _has_wildcard(tag_refs)):
            picked.append(0)
    if len(picked) > 1:
        which = [("\"" + names[k] + "\"" if k < len(names) and names[k] is not None else "event " + str(k + 1)) for k in picked]
        raise FormatError(where + ": objects.show / objects.outline / objects.name_tags select objects of " + str(len(picked)) + " events (" +
                          ", ".join(which) + "); a stop plays one")
    if len(picked) == 0:
        if settings is not None and len(settings) > 0:
            raise FormatError(where + ": event settings, but objects.show / objects.outline / objects.name_tags select no event's objects")
        o.pop("event", None)
        return o
    oe = {}
    if settings is not None:
        for k, v in settings.items():
            oe[k] = v
    oe["index"] = float(picked[0])
    oe[EVENT_SHOW] = show_refs
    oe[EVENT_OUTLINE] = outline_refs
    if len(tag_refs) > 0:
        oe[EVENT_NAME_TAGS] = tag_refs
    o["event"] = oe
    return o


def _selects(labels, refs):
    if len(labels) == 0 or refs is None:
        return False
    for x in refs:
        if isinstance(x, str) and x != "*" and _selects_one(labels, x):
            return True
    return False


def _has_wildcard(refs):
    return refs is not None and any(isinstance(x, str) and x == "*" for x in refs)


def _selects_one(labels, r):
    """One reference against an event's labels (tags only: names are for
    display; upper and lower case alike, as the labels' set compares)."""
    segs = split_ref(r)
    if len(segs) == 1:
        if segs[0] == "*":
            return len(labels) > 0
        return segs[0] in labels
    sb = REF_LABEL
    for i in range(len(segs) - 1):
        sb += escape_ref(segs[i]) + "/"
    last = segs[-1]
    if last == "*":
        p = _ci(sb)
        for l in labels:
            if _ci(l).startswith(p):
                return True
        return False
    return (sb + escape_ref(last)) in labels


def _old_refs(v, alias, tour_alias, where, with_event, own_model=False):
    lst = v if isinstance(v, list) else [v]
    o = []
    for x in lst:
        if isinstance(x, float):
            o.append(x)
            continue
        if not isinstance(x, str) or len(x.strip()) == 0:
            continue
        r = x
        if r.strip() == "*":
            o.append("all")
            continue
        segs = split_ref(r.strip())
        if tour_alias is not None and len(segs) > 1 and segs[0] == tour_alias:
            segs.pop(0)
            if len(segs) == 1 and segs[0] == "*":
                o.append("all")
                continue
            if alias is not None and len(segs) > 1 and segs[0] == alias:
                segs.pop(0)
            else:
                continue
        elif alias is not None and len(segs) > 1 and segs[0] == alias:
            segs.pop(0)
        # (a file that is its own model: a bare label is its own, and
        # "inc/label" one of its includes', resolved by the model side)
        elif alias is not None and not own_model:
            if with_event and len(segs) == 1:
                continue
            warnings.append(where + ": \"" + r.strip() + "\" names nothing the tour shows (its objects go by \"" +
                            alias + "/...\"" + (" or \"" + tour_alias + "/...\"" if tour_alias is not None else "") + ")")
            continue
        if len(segs) == 1:
            g = segs[0]
            if g == "*":
                o.append("all")
            elif 0 < len(g) < 9 and _is_digits(g):
                o.append(float(g))
            else:
                o.append(g)
        else:
            parts = []
            for i in range(len(segs)):
                parts.append("*" if i == len(segs) - 1 and segs[i] == "*" else escape_ref(segs[i]))
            o.append("/".join(parts))
    return o


def _event_refs(v, tour_alias):
    o = []
    if v is None:
        return o
    lst = v if isinstance(v, list) else [v]
    for x in lst:
        if isinstance(x, float):
            if x >= 0 and x == math.floor(x) and x < 1e9:
                o.append(str(int(x)))
            continue
        if not isinstance(x, str) or len(x.strip()) == 0:
            continue
        segs = split_ref(x.strip())
        if tour_alias is not None and len(segs) > 1 and segs[0] == tour_alias:
            segs.pop(0)
        parts = []
        for i in range(len(segs)):
            parts.append("*" if i == len(segs) - 1 and segs[i] == "*" else escape_ref(segs[i]))
        o.append("/".join(parts))
    return o


def _is_digits(s):
    for ch in s:
        if ch < "0" or ch > "9":
            return False
    return True


# ---- scans (the C# reads these from the text without parsing it; here
# they read the parsed file, which gives the same for any file without
# repeated keys)

def scan_event_names(root):
    """ScanEventNames: (names, modelAlias, modelFile)."""
    if not isinstance(root, dict):
        raise FormatError("not a world file (no JSON object)")
    alias = model_file = None
    hd = root.get("header")
    if isinstance(hd, dict):
        incs = hd.get("include")
        if isinstance(incs, list) and len(incs) > 0 and isinstance(incs[0], dict):
            first = incs[0]
            if "as" in first:
                alias = _as_str(first["as"])
            if "file" in first:
                model_file = _as_str(first["file"])
    names = []
    evs = root.get("events")
    if isinstance(evs, list):
        for e in evs:
            names.append(_as_str(e.get("name")) if isinstance(e, dict) else None)
    return names, alias, model_file


def _add_tags(v, into):
    if isinstance(v, str):
        if len(v.strip()) > 0:
            into.add(v.strip())
    elif isinstance(v, list):
        for x in v:
            if isinstance(x, str) and len(x.strip()) > 0:
                into.add(x.strip())


def _labels_of(v, labels, cols):
    if isinstance(v, dict):
        for k, x in v.items():
            if k == "tags":
                _add_tags(x, labels)
            elif k == "collection":
                if isinstance(x, str):
                    cols.add(x.strip())
            elif isinstance(x, (dict, list)):
                _labels_of(x, labels, cols)
    elif isinstance(v, list):
        for x in v:
            _labels_of(x, labels, cols)


def scan_event_labels(root, own=None):
    """ScanEventLabels: each event's labels (a set, upper and lower case
    alike): its "tags" and every tag of its objects, never names (which are
    for display). own: each event's own "tags" alone, appended."""
    if not isinstance(root, dict):
        raise FormatError("not a world file (no JSON object)")
    library = _as_dict(root.get("library"))
    per_event = []
    evs = root.get("events")
    if isinstance(evs, list):
        for e in evs:
            labels, cols, anyo = _CiSet(), set(), False
            own_set = _CiSet()
            if isinstance(e, dict):
                for k, v in e.items():
                    if k == "tags":
                        _add_tags(v, labels)
                        _add_tags(v, own_set)
                    elif k == "objects" and isinstance(v, list):
                        anyo = len(v) > 0
                        _labels_of(v, labels, cols)
            per_event.append((labels, cols, anyo))
            if own is not None:
                own.append(own_set)
    collections = _as_dict(library.get("collections")) if library is not None else None
    common, common_cols, common_any = _CiSet(), set(), False
    if library is not None and isinstance(library.get("defaults"), list):
        for d in library["defaults"]:
            if (isinstance(d, dict) and _as_str(d.get("type")) == "events" and isinstance(d.get("objects"), list)
                    and len(d["objects"]) > 0):
                common_any = True
                _labels_of(d["objects"], common, common_cols)
    result = []
    for labels, cols, anyo in per_event:
        if not anyo and not common_any:
            result.append(_CiSet())
            continue
        labels.update(common)
        cols |= common_cols
        done = set()
        todo = list(cols)
        while todo:
            c = todo.pop()
            if c in done:
                continue
            done.add(c)
            if collections is None or c not in collections:
                continue
            mv = collections[c]
            more = set()
            _labels_of(mv if isinstance(mv, list) else [mv], labels, more)
            for m in more:
                if m not in done:
                    todo.append(m)
        result.append(labels)
    return result


def _scan_event_refs(root):
    files = {}
    refs = []
    hd = root.get("header")
    if isinstance(hd, dict) and isinstance(hd.get("include"), list):
        for x in hd["include"]:
            if isinstance(x, dict) and isinstance(x.get("as"), str) and isinstance(x.get("file"), str):
                files[x["as"].strip()] = x["file"]
    evs = root.get("events")
    if isinstance(evs, list):
        for e in evs:
            target = tags = None
            if isinstance(e, dict):
                if "event" in e:
                    target = _as_str(e["event"])
                if "tags" in e:
                    st = set()
                    _add_tags(e["tags"], st)
                    tags = list(st)
            refs.append((target, tags))
    return refs, files


def scan_events(root, path, read, depth=0, own_out=None):
    """ScanEvents: (names, modelAlias, modelFile, labels), references
    ({"event": "ALIAS/tag"}) read through the includes. own_out: filled with
    each event's own tags (a referenced event's with its reference's: what
    an includer's references pick it by)."""
    names, model_alias, model_file = scan_event_names(root)
    own = []
    labels = scan_event_labels(root, own)

    def result(n, l, o):
        if own_out is not None:
            own_out[:] = o
        return n, model_alias, model_file, l

    if read is None or path is None:
        return result(names, labels, own)
    refs, files = _scan_event_refs(root)
    if not any(r[0] is not None for r in refs):
        return result(names, labels, own)
    if depth + 1 >= MAX_INCLUDE_DEPTH:
        raise FormatError("includes nested more than " + str(MAX_INCLUDE_DEPTH) + " deep")
    out_names, out_labels, out_own = [], [], []
    done = {}
    for i in range(len(refs)):
        target, tags = refs[i]
        if target is None:
            out_names.append(names[i] if i < len(names) else None)
            out_labels.append(labels[i] if i < len(labels) else _CiSet())
            out_own.append(own[i] if i < len(own) else _CiSet())
            continue
        segs = split_ref(target.strip())
        if len(segs) != 2 or segs[0] not in files:
            continue
        inc = done.get(segs[0])
        if inc is None:
            inc_text, full = read(path, files[segs[0]])
            inc_own = []
            inc_names, _, _, inc_labels = scan_events(load_json(inc_text), full, read, depth + 1, inc_own)
            inc = (inc_names, inc_labels, inc_own)
            done[segs[0]] = inc
        esc = escape_ref(segs[0])
        for k in range(len(inc[0])):
            if segs[1] != "*" and not (k < len(inc[2]) and segs[1] in inc[2][k]):
                continue
            st = _CiSet()
            if k < len(inc[1]):
                for l in inc[1][k]:
                    st.add(REF_LABEL + esc + "/" + l[1:] if len(l) > 0 and l[0] == REF_LABEL else REF_LABEL + esc + "/" + escape_ref(l))
            if tags is not None:
                st.update(tags)
            mine = _CiSet()
            if k < len(inc[2]):
                mine.update(inc[2][k])
            if tags is not None:
                mine.update(tags)
            out_names.append(inc[0][k])
            out_labels.append(st)
            out_own.append(mine)
    return result(out_names, out_labels, out_own)


def to_old_tour(root, path, read_include_fn=read_include):
    """TourFile.FromTour: a 4.0.0 tour (parsed) as the old tour layout,
    the file it includes scanned for its events (names, labels, alias)."""
    _reset(root)
    if path is None:
        raise FormatError("a 4.0.0 tour needs its own path to find what it includes")
    path = os.path.abspath(path)
    header = _as_dict(root.get("header"))
    inc = header.get("include") if header is not None else None
    if (header is None or not isinstance(inc, list) or len(inc) == 0 or not isinstance(inc[0], dict) or
            not isinstance(inc[0].get("file"), str)):
        raise FormatError("header: a tour includes the file it shows (\"include\": [{\"file\": ..., \"as\": ...}])")
    if len(inc) > 1:
        raise FormatError("header: a tour includes one file")
    first = inc[0]
    text, included = read_include_fn(path, first["file"])
    inc_root = load_json(text)
    del text
    files = {"version": "4.0.0"}
    names = labels = None
    keys = list(inc_root.keys()) if isinstance(inc_root, dict) else []
    if "events" in keys:
        names, alias, model_file, labels = scan_events(inc_root, included, read_include_fn)
        files["event_file"] = included
        # An events file made of one include (its model) and events: that
        # include is the model. Otherwise the file is its own model, its
        # includes inside it.
        hdr = _as_dict(inc_root.get("header"))
        incs = hdr.get("include") if hdr is not None else None
        own_model = "objects" in keys or (isinstance(incs, list) and len(incs) > 1)
        if model_file is not None and not own_model:
            files["model_file"] = resolve_include(included, model_file) if read_include_fn is read_include else \
                os.path.abspath(os.path.join(os.path.dirname(included), model_file.lstrip("/")))
        elif own_model:
            files["model_file"] = included
            alias = _as_str(first.get("as")) if "as" in first else None
        else:
            files["model_file"] = included
    else:
        files["model_file"] = included
        alias = _as_str(first.get("as")) if "as" in first else None
    del inc_root
    return to_old_tour_scanned(root, files, names, alias, labels)


# --------------------------------------------------------- model side

def _to_old_model_own(root, header, path=None):
    any_moving = [False]
    lib = _Library(root)
    rad = _angle_rad(header)
    cx = _Context(lib, lib.functions, rad, 0.0, path)
    resolver = _Resolver(cx)
    old_header = {}
    for k, v in header.items():
        if k == "units" and isinstance(v, dict):
            own = {}
            for u in ("length", "angle"):
                if u in v:
                    own[u] = v[u]
            old_header["units"] = own
        elif k != "include" and k != "info":
            old_header[k] = v
    components = []
    _S.timedText = None
    objects = root.get("objects")
    if isinstance(objects, list):
        for i in range(len(objects)):
            o = objects[i]
            if not isinstance(o, dict):
                continue
            where = "object " + str(i)
            top = i

            def take(leaf, where=where):
                if not _timed(leaf, cx):
                    _model_leaves(components, leaf, cx, where)
                else:
                    any_moving[0] = True

            def miss(m, top=top):
                keep = {"collection": m["collection"], "list_position": float(top)}
                if "name" in m:
                    keep["name"] = m["name"]
                if "tags" in m:
                    g = m["tags"]
                    tags = [g] if isinstance(g, str) else _as_list(g)
                    if tags is not None and len(tags) > 0:
                        keep["group"] = tags[0]
                        keep["tags"] = tags
                components.append(keep)
            resolver.leaves(o, top, where, take, miss)
    _S.timedText = None
    return {"header": old_header, "components": components, TRANSLATED: True}, any_moving[0]


_MODEL_DROP = {"segment", "profile", "vertices", "sides", "time", "arc"}
_CURVE_PIECES = "\u0001pieces"


def _model_leaves(into, leaf, cx, where):
    c = _model_leaf(leaf, cx, where)
    pts = c.get(_CURVE_PIECES)
    if not isinstance(pts, list):
        into.append(c)
        return
    del c[_CURVE_PIECES]
    n = len(pts) - 1
    mid = n // 2
    for i in range(n):
        piece = _clone(c)
        piece["start"] = pts[i]
        piece["end"] = pts[i + 1]
        if i > 0:
            piece["prev"] = pts[i - 1]
        if i + 2 < len(pts):
            piece["next"] = pts[i + 2]
        if i != mid:
            piece["no_tag"] = True
        into.append(piece)


def _clone(v):
    if isinstance(v, dict):
        return {k: _clone(x) for k, x in v.items()}
    if isinstance(v, list):
        return [_clone(x) for x in v]
    return v


def _curve_points(leaf, cx, where):
    axis = _curve_axes(leaf, cx, where, 0.0)
    n = _piece_count(leaf, cx, where, [axis])
    pts = []
    for i in range(n + 1):
        sv = i / float(n)
        pts.append([axis[0](sv), axis[1](sv), axis[2](sv)])
    return pts


def _curve_shapes(leaf, cx, where, moves, time, position=None):
    times = []
    if moves and isinstance(time, list) and len(time) == 2 and isinstance(time[0], float) and isinstance(time[1], float):
        a, b = time
        for tv in (a, 0.5 * (a + b), b):
            if abs(tv) < 1e15:
                times.append(tv)
    elif moves and isinstance(time, float):
        times.append(time)
    if not times:
        times.append(0.0)
    return [_curve_axes(leaf, cx, where, tv, position) for tv in times]


def _const_fn(d):
    return lambda _x: d


def _curve_axes(leaf, cx, where, tv, position=None):
    pos = position if position is not None else leaf.position
    if not isinstance(pos, list) or len(pos) != 3:
        raise FormatError(where + ": a curve needs \"position\": [x, y, z]")
    ut = [False]
    f = [_inline(pos[i], cx, ut) for i in range(3)]
    k = dict(cx.constants(leaf.parameters, where))
    if ut[0]:
        time = leaf.fields.get("time")
        for key, v in _with_times(None, time).items():
            if isinstance(v, float):
                k[key] = v
    axis = [None] * 3
    for i in range(3):
        if isinstance(f[i], float):
            axis[i] = _const_fn(f[i])
            continue
        if isinstance(f[i], dict) and "keys" in f[i]:
            axis[i] = _const_fn(0.0)
            continue
        if not isinstance(f[i], str):
            raise FormatError(where + ": a curve's position must be numbers, formulas or keyframes")
        try:
            axis[i] = compile_formula(f[i], k, "s", tv)
        except FormatError as e:
            raise FormatError(where + ": " + str(e)) from e
    return axis


def _piece_count(leaf, cx, where, shapes):
    probe = 64
    bent = False
    length = 0.0
    for axis in shapes:
        def P(sv):
            return [axis[0](sv), axis[1](sv), axis[2](sv)]
        a = P(0.0)
        b = P(1.0)
        prev = a
        ln = 0.0
        off = 0.0
        for i in range(1, probe + 1):
            p = P(i / float(probe))
            ln += _dist(prev, p)
            prev = p
            off = _max(off, _off_line(p, a, b))
        if off > 1e-6 * _max(ln, 1e-12):
            bent = True
        if ln > length:
            length = ln
    if not bent:
        return 1
    n = probe
    if "segment" in leaf.fields:
        seg = _fixed(leaf.fields["segment"], cx, leaf.parameters, "segment", where)
        if seg > 0:
            n = cs_int(_ceil(_div(length, seg)))
    return max(1, min(2048, n))


def _straight(position, cx):
    if not isinstance(position, list) or len(position) != 3:
        return False
    ut = [False]
    for v in position:
        x = _inline(v, cx, ut)
        if isinstance(x, float):
            continue
        if not isinstance(x, str):
            return False
        try:
            if not is_linear_in(x, "s"):
                return False
        except FormatError:
            return False
    return True


def _dist(p, q):
    x, y, z = p[0] - q[0], p[1] - q[1], p[2] - q[2]
    return _sqrt(x * x + y * y + z * z)


def _off_line(p, a, b):
    u = [b[0] - a[0], b[1] - a[1], b[2] - a[2]]
    w = [p[0] - a[0], p[1] - a[1], p[2] - a[2]]
    uu = u[0] * u[0] + u[1] * u[1] + u[2] * u[2]
    if uu <= 0:
        return _sqrt(w[0] * w[0] + w[1] * w[1] + w[2] * w[2])
    t = (w[0] * u[0] + w[1] * u[1] + w[2] * u[2]) / uu
    x, y, z = w[0] - t * u[0], w[1] - t * u[1], w[2] - t * u[2]
    return _sqrt(x * x + y * y + z * z)


def _model_leaf(leaf, cx, where):
    c = {}
    for k, v in leaf.fields.items():
        if k not in _MODEL_DROP:
            c[k] = v
    if leaf.tags is not None:
        c["group"] = leaf.tags[0]
        c["tags"] = list(leaf.tags)
    c["list_position"] = float(leaf.top)
    if "draw_order" not in c:
        c["draw_order"] = 0.0
    elif not isinstance(c["draw_order"], float):
        c["draw_order"] = _fixed(c["draw_order"], cx, leaf.parameters, "draw_order", where)
    c["draw_order_given"] = True
    if "color" in c:
        col = c["color"]
        if not (isinstance(col, str) and col.lstrip().startswith("#")):
            col = cx.array(col, 4, "color", where)
            if isinstance(col, list) and _any_string(col):
                c["color"] = _point(col, cx, leaf.parameters, where + ", color")
    if "thickness" in c and _any_string(c["thickness"]):
        thk = c["thickness"]
        c["thickness"] = (_point(thk, cx, leaf.parameters, where + ", thickness") if isinstance(thk, list)
                          else _fixed(thk, cx, leaf.parameters, "thickness", where))
    if isinstance(c.get("glow"), str):
        c["glow"] = _max(0.0, _min(1.0, _point([c["glow"]], cx, leaf.parameters, where)[0]))
    t = leaf.type.strip().lower()
    if "name_position" in c:
        np_ = cx.array(c["name_position"], 3, "name_position", where)
        if not isinstance(np_, list) or len(np_) != 3:
            raise FormatError(where + ": \"name_position\" must be [x, y, z]")
        npv = _point(np_, cx, leaf.parameters, where + ", name_position")
        # (in the object's own frame: turned with it, as an animated
        # object's tag is)
        if isinstance(leaf.rotation, list):
            re_ = _numbers(_point(leaf.rotation, cx, leaf.parameters, where), 3)
            if re_ is not None and (re_[0] != 0 or re_[1] != 0 or re_[2] != 0):
                npv = _turned(npv, _to_unity(re_, cx.rad), where)
        c["name_position"] = npv
    if t != "curve":
        if leaf.position is not None:
            c["position"] = _point(leaf.position, cx, leaf.parameters, where)
        if leaf.rotation is not None:
            c["rotation"] = _point(leaf.rotation, cx, leaf.parameters, where)
    if t in ("spheroid", "token"):
        c["type"] = t
        if "size" in c:
            sz = cx.array(c["size"], 0, "size", where)
            if _any_string(sz):
                c["size"] = (_point(sz, cx, leaf.parameters, where + ", size") if isinstance(sz, list)
                             else _fixed(sz, cx, leaf.parameters, "size", where))
    elif t == "hexahedron":
        c["type"] = "hexahedron"
        c["vertices"] = _vertices(leaf, cx, where)
        if leaf.triangle:
            c["triangle"] = True
        if leaf.image is not None:
            c["image"] = leaf.image
    elif t == "model":
        c["type"] = "model"
        c["model_file"] = leaf.model
        msz = cx.array(c["size"], 0, "size", where) if "size" in c else 1.0
        three = msz if isinstance(msz, list) else [msz, msz, msz]
        if len(three) == 1:
            three = [three[0]] * 3
        if len(three) != 3:
            raise FormatError(where + ": a 3D model's \"size\" must be one number or [x, y, z]")
        sized = _point(three, cx, leaf.parameters, where + ", size")
        for v in sized:
            if not isinstance(v, (int, float)) or isinstance(v, bool) or not (v > 0) or v == float("inf"):
                raise FormatError(where + ": a 3D model's size must be above 0")
        c["size"] = sized
    elif t == "tube":
        _toroid(leaf, c, cx, where)
    elif t == "curve":
        c["type"] = "line"
        c.pop("position", None)
        c.pop("rotation", None)
        pts = _curve_points(leaf, cx, where)
        c["start"] = pts[0]
        c["end"] = pts[-1]
        if len(pts) > 2:
            c[_CURVE_PIECES] = pts
    else:
        raise FormatError(where + ": unknown type \"" + leaf.type + "\"")
    return c


def _point(v, cx, ps, where):
    if not isinstance(v, list):
        raise FormatError(where + ": needs a list of numbers")
    if not _any_string(v):
        return v
    ut = [False]
    k = cx.constants(ps, where)
    return [_evaluate(_inline(x, cx, ut), k, where) for x in v]


_BOX_CORNERS = [["sx/2", "-sy/2", "-sz/2"], ["-sx/2", "-sy/2", "-sz/2"], ["-sx/2", "sy/2", "-sz/2"], ["sx/2", "sy/2", "-sz/2"],
                ["sx/2", "-sy/2", "sz/2"], ["-sx/2", "-sy/2", "sz/2"], ["-sx/2", "sy/2", "sz/2"], ["sx/2", "sy/2", "sz/2"]]
_BAR_CORNERS = [["sx/2", "-sy/2", "0"], ["-sx/2", "-sy/2", "0"], ["-sx/2", "sy/2", "0"], ["sx/2", "sy/2", "0"],
                ["sx/2", "-sy/2", "sz"], ["-sx/2", "-sy/2", "sz"], ["-sx/2", "sy/2", "sz"], ["sx/2", "sy/2", "sz"]]


def _box_sizes(vs, bar):
    if len(vs) != 8 or not isinstance(vs[7], list) or len(vs[7]) != 3:
        return None
    size = [None] * 3
    for i in range(3):
        x = vs[7][i]
        s = fmt_r(x) if isinstance(x, float) else _as_str(x)
        if s is None:
            return None
        if not (bar and i == 2):
            if not s.endswith("/2"):
                return None
            s = s[:-2]
        size[i] = s
    pattern = _BAR_CORNERS if bar else _BOX_CORNERS
    for k in range(8):
        v = vs[k]
        if not isinstance(v, list) or len(v) != 3:
            return None
        for i in range(3):
            want = pattern[k][i].replace("sx", size[0]).replace("sy", size[1]).replace("sz", size[2])
            got = fmt_r(v[i]) if isinstance(v[i], float) else _as_str(v[i])
            if got != want:
                return None
    return size


def _vertices_change(leaf, cx):
    vs = leaf.fields.get("vertices")
    if not isinstance(vs, list):
        return False
    if _S.changing is None:
        _S.changing = _IdCache()
    if _S.changing.has(vs):
        return _S.changing.get(vs)
    result = False
    for v in vs:
        if not result and isinstance(v, list):
            for x in v:
                ut = [False]
                if isinstance(x, dict) and "keys" in x:
                    result = True
                    break
                y = _inline(x, cx, ut)
                if isinstance(y, str) and (_uses(y, "t") or ut[0]):
                    result = True
                    break
    _S.changing.set(vs, result)
    return result


def _plain(s, k):
    """(ok, value)"""
    i, n = 0, len(s)
    minus = n > 0 and s[0] == "-"
    if minus:
        i = 1
    half = n - i > 2 and s[n - 2] == "/" and s[n - 1] == "2"
    end = n - 2 if half else n
    if end <= i:
        return False, 0.0
    if s[i].isalpha() or s[i] == "_":
        for j in range(i, end):
            if not (_ld(s[j]) or s[j] == "_"):
                return False, 0.0
        name = s[i:end]
        if name not in k:
            return False, 0.0
        value = k[name]
    else:
        value = cs_try_parse(s[i:end])
        if value is None:
            return False, 0.0
    if half:
        value /= 2
    if minus:
        value = -value
    return True, value


def _vertices(leaf, cx, where):
    vs = leaf.fields.get("vertices")
    if not (isinstance(vs, list) and len(vs) == 8):
        raise FormatError(where + ": a hexahedron needs 8 \"vertices\"")
    formulas = False
    for v in vs:
        formulas |= _any_string(v)
    if not formulas:
        return vs
    k = cx.constants(leaf.parameters, where)
    o = []
    for v in vs:
        if not isinstance(v, list) or len(v) != 3:
            raise FormatError(where + ": each vertex must be [x, y, z]")
        q = []
        for x in v:
            ut = [False]
            y = _inline(x, cx, ut)
            if isinstance(y, str):
                ok, pv = _plain(y, k)
                if ok:
                    q.append(pv)
                    continue
                if _uses(y, "t"):
                    raise FormatError(where + ": vertices that change (formulas of t) aren't read yet")
            q.append(_evaluate(y, k, where))
        o.append(q)
    return o


def _toroid(leaf, c, cx, where):
    prof = leaf.fields.get("profile")
    if not isinstance(prof, list):
        raise FormatError(where + ": a tube needs a \"profile\": a list of [z, r] points")
    k = cx.constants(leaf.parameters, where)
    arc = _tube_arc(leaf, cx, k, where)
    c.pop("arc", None)
    if arc is not None or not _old_tube_profile(prof, cx, k, where):
        _revolve(leaf, c, prof, arc, cx, k, where)
        return
    p = [[0.0, 0.0] for _ in range(4)]
    for i in range(len(prof)):
        pt = prof[i]
        if not isinstance(pt, list) or len(pt) != 2:
            raise FormatError(where + ": each profile point must be [x, r]")
        for j in range(2):
            ut = [False]
            p[i][j] = _evaluate(_inline(pt[j], cx, ut), k, where)
    if len(prof) == 3:
        if p[0][1] != 0 or p[2][1] != 0 or p[1][0] != p[2][0]:
            raise FormatError(where + ": a 3-point tube must be a cone, [[a, 0], [b, r], [b, 0]]")
        p[3][0] = p[0][0]
        p[3][1] = 0.0
    lo = p[1][0] - p[0][0]
    mid = (p[0][0] + p[1][0]) / 2.0
    if abs(mid) > 1e-9 * _max(1.0, abs(lo)):
        for i in range(4):
            p[i][0] -= mid
        e = _numbers(c["rotation"], 3) if "rotation" in c else [0.0, 0.0, 0.0]
        at = _numbers(c["position"], 3) if "position" in c else [0.0, 0.0, 0.0]
        if e is None or at is None:
            raise FormatError(where + ": a tube's position and rotation must be numbers")
        along = _turned([0.0, 0.0, mid], _to_unity(e, cx.rad), where)
        c["position"] = [at[0] + along[0], at[1] + along[1], at[2] + along[2]]
    li = p[2][0] - p[3][0]
    off = (p[2][0] + p[3][0]) / 2.0
    sides = _sides(leaf, cx, where)
    c["type"] = "toroid"
    c["sides"] = float(sides)
    c["length"] = [li, lo]
    c["inner_offset"] = off
    c["radii"] = {"left": [p[3][1], p[0][1]], "right": [p[2][1], p[1][1]]}
    step = 360.0 / sides
    T = 360 // (sides * 2) + 90 if sides % 2 == 0 else 90
    delta = math.fmod(math.fmod(float(T - 180), step) + step, step)
    if delta > step / 2:
        delta -= step
    deltaU = delta * (math.pi / 180.0) / cx.rad
    if abs(deltaU) > 0:
        rot = _as_list(c.get("rotation")) if "rotation" in c else None
        e = _numbers(rot, 3) if rot is not None else [0.0, 0.0, 0.0]
        if e is None:
            raise FormatError(where + ": a tube's rotation must be numbers")
        c["rotation"] = [e[0], e[1], cs_round(e[2] - deltaU, 10)]


def _tube_profile(prof, cx, k, where):
    o = [0.0] * (len(prof) * 2)
    for i in range(len(prof)):
        pt = prof[i]
        if not isinstance(pt, list) or len(pt) != 2:
            raise FormatError(where + ": each profile point must be [z, r]")
        for j in range(2):
            ut = [False]
            o[2 * i + j] = _evaluate(_inline(pt[j], cx, ut), k, where)
    return o


def _old_tube_profile(prof, cx, k, where):
    if len(prof) == 4:
        return True
    if len(prof) != 3:
        return False
    p = _tube_profile(prof, cx, k, where)
    return p[1] == 0 and p[5] == 0 and p[2] == p[4]


def _tube_arc(leaf, cx, k, where):
    av = leaf.fields.get("arc")
    if av is None:
        return None
    if not isinstance(av, list) or len(av) != 2:
        raise FormatError(where + ": a tube's \"arc\" must be [start, end]")
    a = [0.0, 0.0]
    for i in range(2):
        ut = [False]
        a[i] = _evaluate(_inline(av[i], cx, ut), k, where) * cx.rad
    if a[0] != a[0] or a[1] != a[1]:
        raise FormatError(where + ": a tube's \"arc\" must be numbers")
    return None if abs(a[1] - a[0]) >= 2.0 * math.pi - 1e-9 else a


def _sides(leaf, cx, where):
    """A tube's "sides": a whole number of 2 or more, fixed at load."""
    sv = leaf.fields.get("sides")
    if sv is None:
        raise FormatError(where + ": a tube needs \"sides\" (a whole number of 2 or more)")
    n = sv if isinstance(sv, float) else _fixed(sv, cx, leaf.parameters, "sides", where)
    if not (n >= 2) or n > 2147483647 or n != math.floor(n):
        raise FormatError(where + ": a tube's \"sides\" must be a whole number of 2 or more")
    return int(n)


def _revolve(leaf, c, prof, arc, cx, k, where):
    p = _tube_profile(prof, cx, k, where)
    if len(prof) < 3:
        raise FormatError(where + ": a tube's profile needs 3 or more [z, r] points")
    for i in range(1, len(p), 2):
        if not (p[i] >= 0):
            raise FormatError(where + ": a tube's profile can't have r below 0 (point " + str(i // 2 + 1) + ")")
    sides = _sides(leaf, cx, where)
    c["type"] = "revolved"
    c["sides"] = float(sides)
    c["profile_zr"] = list(p)
    if arc is not None:
        c["arc"] = [arc[0], arc[1]]


def _curve_at(leaf, cx, where, events, at, position=None):
    """(ends, moves)"""
    pos = position if position is not None else leaf.position
    if not isinstance(pos, list) or len(pos) != 3:
        raise FormatError(where + ": a curve needs \"position\": [x, y, z]")
    ut = [False]
    f = [_inline(pos[i], cx, ut) for i in range(3)]
    moves = False
    for x in f:
        if (isinstance(x, str) and _uses(x, "t")) or isinstance(x, dict):
            moves = True
    ends = [None] * len(at)
    k = cx.constants(leaf.parameters, where)
    for e in range(len(at)):
        sv = "(" + fmt_r(at[e]) + ")"
        if not moves:
            k["s"] = at[e]
            ends[e] = [_evaluate(x, k, where) for x in f]
        else:
            if not events:
                raise FormatError(where + ": a model curve can't change (t)")
            path = {}
            for i, ax in enumerate(("x", "y", "z")):
                path[ax] = cx.at_s(f[i], sv) if isinstance(f[i], str) else f[i]
            ends[e] = path
    return ends, moves


def _angle_rad(header):
    units = header.get("units")
    if isinstance(units, dict) and isinstance(units.get("angle"), str):
        s = units["angle"].strip().lower()
        if s in ("rad", "radian", "radians"):
            return 1.0
    return math.pi / 180.0


# --------------------------------------------------------------- events

EVENT_NAMES_KEY = "event_names"
EVENT_TAGS_KEY = "event_tags"   # (each event's own tags, which references pick it by)
MODEL_PARTS = "model_components"
INCLUDE_PLACE = "include_place"
INCLUDE_RAD = "include_rad"
_EVENT_KINDS = {"particles", "hits", "hexahedrons", "blocks", "clusters", "jets", "tracks", "lines"}


def to_old_events(root, path=None, read_include_fn=None):
    """SceneFormat.ToOldEvents(root, path, read): the event side as the old layout."""
    _reset(root)
    if path is not None:
        path = os.path.abspath(path)
    old = _to_old_events(root, path, read_include_fn, [], 0.0)
    old.pop(EVENT_NAMES_KEY, None)
    old.pop(EVENT_TAGS_KEY, None)
    return old


def _to_old_events(root, path, read, chain_of_files, top_scale):
    _upgrade(root)
    header = _as_dict(root.get("header"))
    if header is None:
        raise FormatError("the file has no \"header\"")
    _check_fields(root)
    _fix_file_numbers(root, header)
    if len(chain_of_files) == 0:
        top_scale = _header_scale(header)
    refs = {}
    included = _included_event_kinds(header, path, read, chain_of_files, top_scale, refs)
    lib = _Library(root)
    rad = _angle_rad(header)
    cx = _Context(lib, lib.functions, rad, _speed_of_light(header), path)
    resolver = _Resolver(cx)
    _S.paths = _S.changing = _S.timedText = None

    old_header = {}
    for k, v in header.items():
        if k == "include" or k == "info":
            continue
        old_header[k] = v
    ev = lib.eventsEntry
    event_units = None
    event_scale = None
    events_objects = None
    events_playback = None
    if ev is not None:
        playback = {}
        for k, v in ev.items():
            if k == "type":
                pass
            elif k == "units":
                if not isinstance(v, dict):
                    raise FormatError("library.defaults (events): \"units\" must be an object, e.g. {\"length\": \"km\"}")
                event_units = v
            elif k == "scale":
                event_scale = v
            elif k == "loop":
                raise FormatError("library.defaults (events): \"loop\" isn't a file setting: the event menu's Loop button sets looping")
            elif k in ("time_before", "time_after", "speed", "show_time"):
                playback[k] = v
            elif k == "color_bar":
                if isinstance(v, dict) and v.get("show") is True:
                    sc = v.get("scale")
                    old_header["color_bar"] = sc if isinstance(sc, str) else "lin"
            elif k == "objects":
                if isinstance(v, list):
                    events_objects = v
            else:
                raise FormatError("library.defaults (events): unknown setting \"" + k + "\"")
        events_playback = playback
    per_event_objects = False
    evl = root.get("events")
    if events_objects is not None and isinstance(evl, list):
        for i in range(len(evl)):
            if per_event_objects:
                break
            e = evl[i]
            if isinstance(e, dict) and ("event" in e or
                                        _event_units_header(header, event_units, event_scale, e, "event " + str(i)) is not None or
                                        "tags" in e):
                per_event_objects = True
    if events_objects is not None and not per_event_objects:
        _kinds(events_objects, resolver, cx, "header", old_header)
    if events_playback is not None and len(events_playback) > 0:
        old_header["playback"] = events_playback
    any_events = isinstance(root.get("events"), list) and len(root["events"]) > 0
    tops = root.get("objects")
    if isinstance(tops, list):
        _kinds(tops, resolver, cx, "objects", old_header, False, True)
    for k, v in included.items():
        hl = old_header.get(k)
        if not isinstance(hl, list):
            hl = []
            old_header[k] = hl
        hl.extend(v)

    events = []
    names = []
    own_tags = []
    lst = root.get("events")
    if isinstance(lst, list):
        for i in range(len(lst)):
            e = lst[i]
            if not isinstance(e, dict):
                continue
            if "event" in e:
                _referenced(e, e["event"], "event " + str(i), header, refs, events, names, own_tags)
                continue
            names.append(_as_str(e.get("name")))
            own_tags.append(_tag_list(e["tags"], "event " + str(i)) if "tags" in e else [])
            before = cx.fn
            efd = e.get("functions")
            cx.fn = _Functions(efd, lib.functions, "event " + str(i) + ": \"functions\"") if isinstance(efd, dict) else lib.functions
            if cx.fn is not before:
                _S.paths = _S.changing = _S.timedText = None
            oe = {}
            playback = {}
            ecx = cx
            eres = resolver
            ev_header = _event_units_header(header, event_units, event_scale, e, "event " + str(i))
            if ev_header is not None:
                ecx = _Context(lib, cx.fn, _angle_rad(ev_header), _speed_of_light(ev_header), cx.file)
                eres = _Resolver(ecx)
                _S.paths = _S.changing = _S.timedText = None
                oe["units"] = ev_header["units"]
                oe["scale"] = _header_scale(ev_header)
            event_params = None
            if "params" in e and e["params"] is not None:
                epd = e["params"]
                if not isinstance(epd, dict):
                    raise FormatError("event " + str(i) + ": \"params\" must be an object of named numbers or formulas")
                if len(epd) > 0:
                    event_params = epd
            event_tags = _tag_list(e["tags"], "event " + str(i)) if "tags" in e else None
            if event_params is not None or event_tags is not None:
                eres = _Resolver(ecx, event_params, event_tags)
            for k, v in e.items():
                if k == "text":
                    if isinstance(v, dict) and "body" in v:
                        oe["info_text"] = v["body"]
                elif k == "color_bar":
                    if isinstance(v, dict) and "range" in v:
                        oe["energy_scale"] = v["range"]
                elif k in ("time_before", "time_after", "speed", "show_time"):
                    playback[k] = v
                elif k == "objects":
                    if isinstance(v, list):
                        _kinds(v, eres, ecx, "event " + str(i), oe)
            if per_event_objects:
                _kinds([dict(x) if isinstance(x, dict) else x for x in events_objects],
                       eres, ecx, "event " + str(i) + " (events' defaults)", oe)
            if ecx is not cx:
                _S.paths = _S.changing = _S.timedText = None
            if len(playback) > 0:
                oe["playback"] = playback
            events.append(oe)
    if not any_events and len(events) == 0 and _has_event_kinds(old_header):
        events.append({})
    _S.paths = _S.changing = _S.timedText = None
    return {"header": old_header, "events": events, TRANSLATED: True, EVENT_NAMES_KEY: names, EVENT_TAGS_KEY: own_tags}


class _IncEvents:
    def __init__(self):
        self.used = set()


def _energy_unit(header):
    units = header.get("units")
    if isinstance(units, dict) and isinstance(units.get("energy"), str):
        return units["energy"]
    return ""


def _has_tag(tags, tag):
    if tags is not None:
        for x in tags:
            if _same_ci(x, tag):
                return True
    return False


def _referenced(e, target, where, header, refs, events, names, own_tags):
    if not isinstance(target, str) or len(target.strip()) == 0:
        raise FormatError(where + ": \"event\" must pick an included file's events by tag, e.g. \"ALIAS/tag\" or \"ALIAS/*\"")
    for k in e:
        if k in ("event", "tags", "text", "speed", "time_before", "time_after", "show_time", "color_bar", "info"):
            continue
        if k == "loop":
            raise FormatError(where + ": \"loop\" isn't a file setting: the event menu's Loop button sets looping")
        if k in ("units", "scale"):
            raise FormatError(where + ": a referenced event is in its own file's units and scale (\"" + k + "\" can't be given on a reference)")
        if k == "name":
            raise FormatError(where + ": a referenced event keeps the name it has in its file (\"name\" can't be given on a reference)")
        if k == "objects":
            raise FormatError(where + ": a referenced event has no objects of its own (add them in its file, or to the scene's \"objects\")")
        raise FormatError(where + ": \"" + k + "\" can't be given on a reference (only text, speed, time_before, " +
                          "time_after, loop, show_time, color_bar, tags and info)")
    t = target
    segs = split_ref(t.strip())
    if len(segs) != 2 or len(segs[0]) == 0 or len(segs[1]) == 0:
        raise FormatError(where + ": \"" + t + "\": a reference is \"ALIAS/tag\" or \"ALIAS/*\" (an include's include's events " +
                          "are referenced through its own events list)")
    inc = refs.get(segs[0])
    if inc is None:
        raise FormatError(where + ": no include is named \"" + segs[0] + "\"")
    if inc.energy != _energy_unit(header):
        raise FormatError(where + ": \"" + segs[0] + "\" is in another energy unit (" + (inc.energy if len(inc.energy) > 0 else "none given") +
                          "); references to its events aren't read yet")
    picked = []
    for k in range(len(inc.events)):
        if segs[1] == "*" or _has_tag(inc.tags[k] if k < len(inc.tags) and isinstance(inc.tags[k], list) else None, segs[1]):
            picked.append(k)
    if not picked:
        raise FormatError(where + ": \"" + segs[0] + "\" has " + ("no events" if segs[1] == "*" else "no event tagged \"" + segs[1] + "\""))
    tags =_tag_list(e["tags"], where) if "tags" in e else None
    ref_tags = list(tags) if tags is not None else []
    for k in picked:
        nk = _as_str(inc.names[k])
        label = segs[0] + "/" + (nk if nk is not None else "event " + str(k))
        src = inc.events[k]
        copy = k in inc.used
        inc.used.add(k)
        oe = {}
        playback = {}
        for key, v in src.items():
            if key == "units" or key == "scale":
                raise FormatError(where + ": \"" + label + "\" is in units of its own; references to such events aren't read yet")
            if key == "playback":
                if isinstance(v, dict):
                    for pk, pv in v.items():
                        playback[pk] = pv
            elif key == MODEL_PARTS and isinstance(v, list):
                placed = []
                for x in v:
                    c = _deep_copy(x)
                    if not isinstance(c, dict):
                        continue
                    _place_included(c, inc.off, inc.turn, inc.s, inc.incRad, inc.rad, where)
                    ei = c.get("event_include")
                    c["event_include"] = inc.esc + "/" + ei if isinstance(ei, str) and len(ei) > 0 else inc.esc
                    c["referenced"] = True
                    c["ref_tags"] = list(ref_tags)
                    placed.append(c)
                oe[key] = placed
            elif isinstance(v, list) and key in _EVENT_KINDS:
                marked = []
                for x in v:
                    if not isinstance(x, dict):
                        continue
                    o = _deep_copy(x) if copy else dict(x)
                    i0 = o.get("include")
                    o["include"] = inc.esc + "/" + i0 if isinstance(i0, str) and len(i0) > 0 else inc.esc
                    if inc.incRad != inc.rad and INCLUDE_RAD not in o:
                        o[INCLUDE_RAD] = inc.incRad
                    if inc.placed:
                        o[INCLUDE_PLACE] = rot_compose(inc.per, inc.s, inc.rot, inc.off, _as_dict(o.get(INCLUDE_PLACE)))
                    o["referenced"] = True
                    o["ref_tags"] = list(ref_tags)
                    marked.append(o)
                oe[key] = marked
            else:
                oe[key] = v
        if inc.playback is not None:
            for pk, pv in inc.playback.items():
                if pk not in playback:
                    playback[pk] = pv
        if inc.per != 1.0:
            for pk in ("time_before", "time_after", "speed"):
                if isinstance(playback.get(pk), float):
                    playback[pk] = playback[pk] * inc.per
        for key, v in e.items():
            if key == "text":
                if isinstance(v, dict) and "body" in v:
                    oe["info_text"] = v["body"]
            elif key == "color_bar":
                if isinstance(v, dict) and "range" in v:
                    oe["energy_scale"] = v["range"]
            elif key in ("time_before", "time_after", "speed", "show_time"):
                playback[key] = v
        if len(playback) > 0:
            oe["playback"] = playback
        else:
            oe.pop("playback", None)
        events.append(oe)
        names.append(inc.names[k])
        # (its own tags in its file, and the reference's: what an includer
        # of this file picks it by)
        own = list(inc.tags[k]) if k < len(inc.tags) and isinstance(inc.tags[k], list) else []
        if tags is not None:
            for x in tags:
                if not _has_tag(own, x):
                    own.append(x)
        own_tags.append(own)


def _deep_copy(v):
    if isinstance(v, dict):
        return {k: _deep_copy(x) for k, x in v.items()}
    if isinstance(v, list):
        return [_deep_copy(x) for x in v]
    return v


def _included_event_kinds(header, path, read, chain_of_files, top_scale, refs):
    kinds = {}
    includes = header.get("include")
    if not isinstance(includes, list) or len(includes) == 0 or read is None or path is None:
        return kinds
    for n in range(len(includes)):
        where = "header.include " + str(n)
        inc = includes[n]
        if not isinstance(inc, dict) or not isinstance(inc.get("file"), str):
            continue
        file = inc["file"]
        if len(chain_of_files) + 1 >= MAX_INCLUDE_DEPTH:
            raise FormatError(where + ": includes nested more than " + str(MAX_INCLUDE_DEPTH) + " deep")
        text, full = read(path, file)
        for p in chain_of_files:
            if p.lower() == full.lower():
                raise FormatError(where + ": \"" + file + "\" includes itself")
        if path.lower() == full.lower():
            raise FormatError(where + ": \"" + file + "\" includes itself")
        inc_root = load_json(text)
        del text
        if not isinstance(inc_root, dict) or not is_scene(inc_root):
            raise FormatError(where + ": \"" + file + "\" isn't a world file")
        try:
            inc_old = _to_old_events(inc_root, full, read, list(chain_of_files) + [path], top_scale)
        except FormatError as e:
            raise FormatError("\"" + file + "\": " + str(e)) from e
        inc_header = inc_old["header"]
        own = inc_root["header"]
        inc_names = _as_list(inc_old.get(EVENT_NAMES_KEY))
        has_events = inc_names is not None and len(inc_names) > 0
        if not _has_event_kinds(inc_header) and not has_events:
            continue
        s = 1.0
        if "scale" in inc:
            sd = inc["scale"]
            if not isinstance(sd, float) or not (sd > 0) or math.isinf(sd):
                raise FormatError(where + ": \"scale\" must be a number above 0")
            s = sd
        if not _has_units(own):
            s /= _unity_per_unit(header, len(chain_of_files) == 0, top_scale)
        elif len(chain_of_files) > 0 and not _has_units(header):
            s *= _metres_per(own) * top_scale
        else:
            s *= _metres_per(own) / _metres_per(header)
        rad = _angle_rad(header)
        inc_rad = _angle_rad(own)
        off = _numbers(inc["position"], 3) if "position" in inc else [0.0, 0.0, 0.0]
        turn_e = _numbers(inc["rotation"], 3) if "rotation" in inc else [0.0, 0.0, 0.0]
        if off is None or turn_e is None:
            raise FormatError(where + ": \"position\" and \"rotation\" must be three numbers")
        turn_e[2] = 0.0 if turn_e[2] == 0.0 else -turn_e[2]   # (the file's turn about z, counterclockwise: see _neg_z)
        per = _time_ns(own) / _time_ns(header)
        rot = rot_matrix(turn_e[0] * rad * 180.0 / math.pi, -turn_e[1] * rad * 180.0 / math.pi, turn_e[2] * rad * 180.0 / math.pi)
        placed = s != 1.0 or per != 1.0 or off[0] != 0 or off[1] != 0 or off[2] != 0 or not rot_is_identity(rot)
        asv = inc.get("as")
        alias = asv.strip() if isinstance(asv, str) else ""
        if has_events and len(alias) > 0:
            inc_events = inc_old["events"]
            r = _IncEvents()
            r.events = inc_events[0:min(len(inc_names), len(inc_events))]
            r.names = inc_names
            tgl = inc_old.get(EVENT_TAGS_KEY)
            r.tags = tgl if isinstance(tgl, list) else []
            r.esc = escape_ref(alias)
            r.s, r.per, r.rad, r.incRad, r.rot, r.off = s, per, rad, inc_rad, rot, off
            r.turn = _to_unity(turn_e, rad)
            r.placed = placed
            r.energy = _energy_unit(own)
            r.playback = _as_dict(inc_header.get("playback")) if "playback" in inc_header else None
            refs[alias] = r
        for k, v in inc_header.items():
            if isinstance(v, list) and k in _EVENT_KINDS:
                have = kinds.get(k)
                if have is None:
                    have = []
                    kinds[k] = have
                for o in v:
                    if isinstance(o, dict):
                        i0 = o.get("include")
                        o["include"] = escape_ref(alias) + "/" + i0 if isinstance(i0, str) and len(i0) > 0 else escape_ref(alias)
                        if inc_rad != rad and INCLUDE_RAD not in o:
                            o[INCLUDE_RAD] = inc_rad
                        if placed:
                            o[INCLUDE_PLACE] = rot_compose(per, s, rot, off, _as_dict(o.get(INCLUDE_PLACE)))
                have.extend(v)
    return kinds


def _event_units_header(header, default_units, default_scale, e, where):
    own = None
    if "units" in e:
        own = e["units"]
        if not isinstance(own, dict):
            raise FormatError(where + ": \"units\" must be an object, e.g. {\"length\": \"km\"}")
    scale_value = e["scale"] if "scale" in e else default_scale
    if own is None and default_units is None and scale_value is None:
        return None
    file_units = _as_dict(header.get("units"))
    units = {}
    if file_units is not None:
        units.update(file_units)
    if default_units is not None:
        units.update(default_units)
    if own is not None:
        units.update(own)
    for k, v in units.items():
        if not isinstance(v, str):
            raise FormatError(where + ": units." + k + " must be a name, e.g. \"km\"")
        if k not in ("length", "time", "energy", "angle"):
            raise FormatError(where + ": unknown unit \"" + k + "\"")
    scale = _header_scale(header)
    if scale_value is not None:
        d = scale_value
        if not isinstance(d, float) or not (d > 0) or math.isinf(d):
            raise FormatError(where + ": \"scale\" must be a number above 0")
        scale = d
    same = scale == _header_scale(header) and (len(file_units) if file_units is not None else 0) == len(units)
    if same:
        for k, v in units.items():
            if not (k in file_units and _as_str(file_units[k]) == v):
                same = False
                break
    if same:
        return None
    return {"units": units, "scale": scale}


def _time_ns(header):
    units = header.get("units")
    time = "ns"
    if isinstance(units, dict) and isinstance(units.get("time"), str):
        time = units["time"]
    return time_unit_to_ns(time)[1]


def _speed_of_light(header):
    length, time = "mm", "ns"
    units = header.get("units")
    if isinstance(units, dict):
        if isinstance(units.get("length"), str):
            length = units["length"]
        if isinstance(units.get("time"), str):
            time = units["time"]
    ns = time_unit_to_ns(time)[1]
    return (0.299792458 * ns) / length_unit_to_scale(length)


def _has_event_kinds(owner):
    for k, v in owner.items():
        if isinstance(v, list) and len(v) > 0 and k in _EVENT_KINDS:
            return True
    return False


def _kinds(objs, resolver, cx, where, owner, still=True, tops=False):
    lists = {}
    any_still = [False]

    def take(leaf):
        if not _timed(leaf, cx):
            any_still[0] = True
            if not still:
                return
            m = lists.get(MODEL_PARTS)
            if m is None:
                m = []
                lists[MODEL_PARTS] = m
            _model_leaves(m, leaf, cx, where)
            return
        kind, old = _event_leaf(leaf, cx, where)
        if tops:
            old["top"] = True
            old["list_position"] = float(leaf.top)
        lst = lists.get(kind)
        if lst is None:
            lst = []
            lists[kind] = lst
        lst.append(old)

    for i in range(len(objs)):
        o = objs[i]
        if not isinstance(o, dict):
            continue
        try:
            resolver.leaves(o, i, where, take)
        except FormatError as e:
            msg = str(e)
            if not msg.startswith(where):
                raise
            raise FormatError(where + ", object " + str(i) + msg[len(where):]) from e
    for k, v in lists.items():
        had = owner.get(k)
        if isinstance(had, list):
            had.extend(v)
        else:
            owner[k] = v
    return any_still[0]


_EVENT_DROP = ("segment", "profile", "vertices", "sides", "thickness", "interp")


def _path_of(position, cx, ut):
    if isinstance(position, dict):
        return position
    if not isinstance(position, list) or len(position) != 3:
        raise FormatError("a position must be [x, y, z]")
    if _S.paths is None:
        _S.paths = _IdCache()
    d = _S.paths.get(position)
    if d is not None:
        for x in d.values():
            if isinstance(x, str) and "__t" in x:
                ut[0] = True
        return d
    d = {"x": _inline(position[0], cx, ut), "y": _inline(position[1], cx, ut), "z": _inline(position[2], cx, ut)}
    _S.paths.set(position, d)
    return d


def _event_leaf(leaf, cx, where):
    """(kind, object)"""
    o = leaf.fields
    if leaf.tags is not None and len(leaf.tags) > 0:
        if leaf.tags is not _S.lastEventTags:
            _S.lastEventTags = leaf.tags
            _S.lastEventTagObjects = list(leaf.tags)
        o["tags"] = _S.lastEventTagObjects
    if "draw_order" in o and not isinstance(o["draw_order"], float):
        o["draw_order"] = _fixed(o["draw_order"], cx, leaf.parameters, "draw_order", where)
    time = leaf.fields.get("time")
    ut = [False]
    ps = leaf.parameters
    t = leaf.type.strip().lower()
    if t == "spheroid":
        keyed = isinstance(leaf.position, dict)
        szv = cx.array(o["size"], 0, "size", where) if "size" in o else None
        g0 = o.get("glow")
        glows = g0 if isinstance(g0, bool) else (g0 >= 0 if isinstance(g0, float) else g0 is not None)
        size_keys = _key_width(szv, where + ", size") if isinstance(szv, dict) else 0
        stretched = szv is not None and ((isinstance(szv, list) and len(szv) != 1) or size_keys == 3 or
                                         (leaf.rotation is not None and not glows))
        if stretched:
            kind = "hexahedrons"
            if size_keys == 3:
                three = szv
            elif size_keys == 1:
                three = _widen_keys(szv)
            elif size_keys > 0:
                raise FormatError(where + ": size keys must be [t, size] or [t, x, y, z]")
            else:
                sl = szv if isinstance(szv, list) else None
                if sl is not None and len(sl) == 1:
                    sl = [sl[0], sl[0], sl[0]]
                elif sl is None:
                    sl = [szv, szv, szv]
                if len(sl) != 3:
                    raise FormatError(where + ": a spheroid's \"size\" must be one number or [x, y, z]")
                three = sl
            o.pop("size", None)
            o["spheroid_size"] = _inline(three, cx, ut)
            o["position"] = _inline(leaf.position, cx, ut) if leaf.position is not None else [0.0, 0.0, 0.0]
            if leaf.rotation is not None:
                o["rotation"] = _inline(leaf.rotation, cx, ut)
        else:
            if isinstance(time, list):
                kind = "particles"
                if not keyed and leaf.step is not None:
                    o["path"] = _path_of(leaf.sharedPosition, cx, ut)
                    o[PATH_OFFSET] = leaf.step
                else:
                    o["path"] = _path_of(leaf.position if leaf.position is not None else [0.0, 0.0, 0.0], cx, ut)
            else:
                kind = "hits"
                o["position"] = _inline(leaf.position, cx, ut) if leaf.position is not None else [0.0, 0.0, 0.0]
            if "size" in o:
                o["size"] = _inline(cx.array(o["size"], 0, "size", where), cx, ut)
    elif t == "hexahedron":
        if leaf.position is not None:
            o["position"] = _inline(leaf.position, cx, ut)
        # (a triangle: a hexahedron drawn as its one face, _make)
        if leaf.triangle:
            o["triangle"] = True
        if leaf.image is not None:
            o["image"] = leaf.image
        if not _vertices_change(leaf, cx):
            kind = "hexahedrons"
            o["vertices"] = _vertices(leaf, cx, where)
            if leaf.rotation is not None:
                o["rotation"] = _inline(leaf.rotation, cx, ut)
        else:
            vs = leaf.fields["vertices"]
            face = leaf.triangle or leaf.image is not None
            box = None if face else _box_sizes(vs, False)
            bar = _box_sizes(vs, True) if box is None and not face else None
            if box is not None:
                kind = "blocks"
                o["size"] = _inline([box[0], box[1], box[2]], cx, ut)
                if leaf.rotation is not None:
                    o["rotation"] = _inline(leaf.rotation, cx, ut)
            elif bar is not None and bar[0] == bar[1]:
                kind = "clusters"
                if "position" not in o:
                    o["position"] = [0.0, 0.0, 0.0]
                o["granularity"] = _inline(bar[0], cx, ut)
                o["length"] = _inline(bar[2], cx, ut)
                if leaf.rotation is not None:
                    o["rotation"] = _inline(leaf.rotation, cx, ut)
            else:
                kind = "hexahedrons"
                if len(vs) != 8:
                    raise FormatError(where + ": a hexahedron needs 8 \"vertices\"")
                flat = []
                for v in vs:
                    if not isinstance(v, list) or len(v) != 3:
                        raise FormatError(where + ": each vertex must be [x, y, z]")
                    for x in v:
                        flat.append(_inline(x, cx, ut))
                o.pop("vertices", None)
                o["corners"] = flat
                if leaf.rotation is not None:
                    o["rotation"] = _inline(leaf.rotation, cx, ut)
    elif t == "tube":
        jp = leaf.fields.get("profile")
        if "profile" in leaf.fields and _has_keys(jp):
            o["profile"] = _keys_as_text(jp)
        if _has_keys(leaf.rotation):
            leaf.rotation = _keys_as_text(leaf.rotation)
        if _is_jet(leaf):
            kind = "jets"
            _jet(leaf, o, cx, where, ut)
        else:
            kind = "hexahedrons"
            _event_tube(leaf, o, cx, where, ut)
    elif t == "curve":
        in_s = _uses_name(_inline(leaf.position, cx, ut), "s")
        if in_s:
            kind = "lines"
            own = None
            ends = None
            moves = False
            if leaf.step is not None and leaf.sharedPosition is not None and _uses_name(_inline(leaf.sharedPosition, cx, ut), "s"):
                ends, moves = _curve_at(leaf, cx, where, True, [0.0, 1.0], leaf.sharedPosition)
                if moves:
                    own = leaf.sharedPosition
            if own is None:
                ends, moves = _curve_at(leaf, cx, where, True, [0.0, 1.0])
            else:
                o[PATH_OFFSET] = leaf.step
            o["start"] = ends[0]
            o["end"] = ends[1]
            n = 1 if _straight(own if own is not None else leaf.position, cx) else \
                _piece_count(leaf, cx, where, _curve_shapes(leaf, cx, where, moves, time, own))
            if n > 1:
                at = [i / float(n) for i in range(1, n)]
                o["middle"] = list(_curve_at(leaf, cx, where, True, at, own)[0])
            if "thickness" in leaf.fields:
                o["thickness"] = _inline(leaf.fields["thickness"], cx, ut)
        else:
            kind = "tracks"
            o["path"] = _path_of(leaf.position, cx, ut)
            if "thickness" in leaf.fields:
                o["width"] = _inline(leaf.fields["thickness"], cx, ut)
            if "segment" in leaf.fields:
                o["segment"] = _fixed(leaf.fields["segment"], cx, leaf.parameters, "segment", where)
    elif t == "model":
        raise FormatError(where + ": a 3D model is static: it can't have a \"time\", keyframes or formulas of t")
    else:
        raise FormatError(where + ": type \"" + leaf.type + "\" isn't drawn in events")
    if "color" in o:
        col = cx.array(o["color"], 4, "color", where)
        if isinstance(col, list):
            o["color"] = _inline(col, cx, ut)
    if isinstance(o.get("glow"), str):
        o["glow"] = _inline(o["glow"], cx, ut)
    if "name_position" in o:
        np_ = cx.array(o["name_position"], 3, "name_position", where)
        if not (isinstance(np_, list) and len(np_) == 3) and not (isinstance(np_, dict) and "keys" in np_):
            raise FormatError(where + ": \"name_position\" must be [x, y, z] (numbers, formulas or keys) or keys")
        # (in the object's own frame: a kind that keeps no rotation -- a
        # round glow, a curve -- has it turned here; the others' turn with
        # the object)
        if leaf.rotation is not None and "rotation" not in o:
            np_ = _turned_by(np_, leaf.rotation, cx.rad, where)
        o["name_position"] = _inline(np_, cx, ut)
    for k in _EVENT_DROP:
        if ((k == "thickness" and kind == "lines") or (k == "segment" and kind == "tracks") or
                (k == "vertices" and kind == "hexahedrons") or (k == "sides" and ("profile_zr" in o or kind == "jets"))):
            continue
        o.pop(k, None)
    if ut[0] or (ps is not None and "__t0" in ps):
        ps = _with_times(ps, o.get("time"))
    if ps is not None and len(ps) > 0:
        o["params"] = ps
    return kind, o


def _key_width(keyed, where):
    keys = keyed.get("keys")
    if not (isinstance(keys, list) and len(keys) > 0 and isinstance(keys[0], list) and len(keys[0]) >= 2):
        raise FormatError(where + ": \"keys\" must be a list of [t, values...]")
    return len(keys[0]) - 1


def _widen_keys(keyed):
    rows = [([r[0], r[1], r[1], r[1]] if isinstance(r, list) and len(r) == 2 else r) for r in keyed["keys"]]
    d = dict(keyed)
    d["keys"] = rows
    return d


def _has_keys(v):
    if isinstance(v, dict):
        return "keys" in v
    if isinstance(v, list):
        for x in v:
            if _has_keys(x):
                return True
    return False


def _keys_as_text(v):
    if isinstance(v, list):
        if not _has_keys(v):
            return v
        return [_keys_as_text(x) for x in v]
    if not isinstance(v, dict) or not isinstance(v.get("keys"), list) or len(v["keys"]) == 0:
        return v
    rows = v["keys"]
    linear = _as_str(v.get("interp")) == "linear"
    n = len(rows)
    w = len(rows[0]) - 1 if isinstance(rows[0], list) else 0
    t = [0.0] * n
    p = [[0.0] * n for _ in range(w)]
    for i in range(n):
        row = rows[i]
        if not isinstance(row, list) or len(row) != w + 1:
            return v
        for c in range(w + 1):
            x = row[c]
            if not isinstance(x, float):
                return v
            if c == 0:
                t[i] = x
            else:
                p[c - 1][i] = x

    def N(x):
        return "(" + fmt_r(x) + ")"
    texts = []
    for c in range(w):
        m = [0.0] * n
        if not linear and n >= 2:
            m[0] = _div(p[c][1] - p[c][0], t[1] - t[0])
            m[n - 1] = _div(p[c][n - 1] - p[c][n - 2], t[n - 1] - t[n - 2])
            for i in range(1, n - 1):
                m[i] = _div(p[c][i + 1] - p[c][i - 1], t[i + 1] - t[i - 1])
        sb = [N(p[c][0])]
        for i in range(n - 1):
            h = t[i + 1] - t[i]
            rise = p[c][i + 1] - p[c][i]
            s = "min(1,max(0,(t-" + N(t[i]) + ")/" + N(h) + "))"
            if linear:
                sb.append("+" + s + "*" + N(rise))
                continue
            s2 = s + "*" + s
            s3 = s2 + "*" + s
            sb.append("+(3*" + s2 + "-2*" + s3 + ")*" + N(rise) +
                      "+(" + s3 + "-2*" + s2 + "+" + s + ")*" + N(h * m[i]) +
                      "+(" + s3 + "-" + s2 + ")*" + N(h * m[i + 1]))
        texts.append("".join(sb))
    return texts[0] if w == 1 else texts


def _is_jet(leaf):
    """Whether an event tube is read as a jet: a cone's profile
    [[0, 0], [L, r], [L, 0]] (the same L twice) and no arc. Any other profile
    is a tube (_event_tube)."""
    if leaf.fields.get("arc") is not None:
        return False
    prof = leaf.fields.get("profile")
    if not (isinstance(prof, list) and len(prof) == 3):
        return False
    p0, tip, p2 = prof
    return (isinstance(p0, list) and len(p0) == 2 and _zero(p0[0]) and _zero(p0[1]) and
            isinstance(tip, list) and len(tip) == 2 and
            isinstance(p2, list) and len(p2) == 2 and _zero(p2[1]) and _same_number_or_text(p2[0], tip[0]))


def _zero(v):
    return isinstance(v, float) and v == 0.0


def _same_number_or_text(a, b):
    if isinstance(a, float):
        return isinstance(b, float) and a == b
    return isinstance(a, str) and isinstance(b, str) and a.strip() == b.strip()


def _event_tube(leaf, o, cx, where, ut):
    prof = leaf.fields.get("profile")
    if not isinstance(prof, list):
        raise FormatError(where + ": a tube needs a \"profile\": a list of [z, r] points")
    if len(prof) < 3:
        raise FormatError(where + ": a tube's profile needs 3 or more [z, r] points")
    k = None
    zr = []
    for i in range(len(prof)):
        pt = prof[i]
        if not isinstance(pt, list) or len(pt) != 2:
            raise FormatError(where + ": each profile point must be [z, r]")
        for x in pt:
            y = _inline(x, cx, ut)
            if isinstance(y, str) and not _uses(y, "t"):
                if k is None:
                    k = cx.constants(leaf.parameters, where)
                y = _evaluate(y, k, where)
            zr.append(y)
        r = zr[-1]
        if isinstance(r, float) and not (r >= 0):
            raise FormatError(where + ": a tube's profile can't have r below 0 (point " + str(i + 1) + ")")
    o["profile_zr"] = zr
    av0 = leaf.fields.get("arc")
    if isinstance(av0, dict) and "keys" in av0:
        o["arc"] = av0
    elif av0 is not None:
        av = av0
        if not isinstance(av, list) or len(av) != 2:
            raise FormatError(where + ": a tube's \"arc\" must be [start, end]")
        arc = []
        for x in av:
            y = _inline(x, cx, ut)
            if isinstance(y, str) and not _uses(y, "t"):
                if k is None:
                    k = cx.constants(leaf.parameters, where)
                y = _evaluate(y, k, where)
            arc.append(y * cx.rad if isinstance(y, float) else y)
        o["arc"] = arc
    sides = _sides(leaf, cx, where)
    o["sides"] = float(sides)
    if leaf.position is not None:
        o["position"] = _inline(leaf.position, cx, ut)
    if leaf.rotation is not None:
        o["rotation"] = _inline(leaf.rotation, cx, ut)


def _jet(leaf, o, cx, where, ut):
    prof = leaf.fields.get("profile")
    if not (isinstance(prof, list) and len(prof) == 3 and isinstance(prof[1], list) and len(prof[1]) == 2):
        raise FormatError(where + ": tubes other than jets (a cone profile) aren't read in events yet")
    tip = prof[1]
    L = _inline(tip[0], cx, ut)
    r = _inline(tip[1], cx, ut)
    rad = cx.rad

    def F(v):
        return fmt_r(v) if isinstance(v, float) else "(" + cs_str(v) + ")"
    o["length"] = L
    if isinstance(L, float) and isinstance(r, float):
        o["R"] = 0.0 if L == 0 else 2.0 * math.atan(r / L) / rad
    else:
        o["R"] = "2*atan(" + F(r) + "/" + F(L) + ")/" + F(rad)
    rot = _inline(leaf.rotation, cx, ut) if leaf.rotation is not None else [0.0, 0.0, 0.0]
    if not isinstance(rot, list) or len(rot) != 3:
        raise FormatError(where + ": rotation must be [x, y, z]")
    e = _numbers(rot, 3)
    if e is not None:
        rx, ry = e[0] * rad, e[1] * rad
        dx, dy, dz = math.cos(rx) * math.sin(ry), -math.sin(rx), math.cos(rx) * math.cos(ry)
        th = math.acos(max(-1.0, min(1.0, dz)))
        ph = math.atan2(dy, dx)
        o["angles"] = [th / rad, ph / rad]
    else:
        rx = F(rot[0]) + "*" + F(rad)
        ry = F(rot[1]) + "*" + F(rad)
        dx = "cos(" + rx + ")*sin(" + ry + ")"
        dy = "(-sin(" + rx + "))"
        dz = "cos(" + rx + ")*cos(" + ry + ")"
        o["angles"] = ["acos(" + dz + ")/" + F(rad), "atan2(" + dy + "," + dx + ")/" + F(rad)]
    sides = _sides(leaf, cx, where)
    o["sides"] = float(sides)
    if leaf.position is not None:
        o["position"] = _inline(leaf.position, cx, ut)


# ------------------------------------------------------------------ CLI

def _main(argv):
    if len(argv) != 4 or argv[1] not in ("model", "events", "tour"):
        sys.stderr.write("usage: python vformat.py model|events|tour FILE OUT.json\n")
        return 2
    kind, path, out = argv[1], os.path.abspath(argv[2]), argv[3]
    root = read_json(path)
    if kind == "model":
        old = to_old_model(root, path, read_include)
    elif kind == "events":
        old = to_old_events(root, path, read_include)
    else:
        old = to_old_tour(root, path, read_include)
    with open(out, "w", encoding="utf-8") as f:
        json.dump(old, f, ensure_ascii=False, separators=(",", ":"))
    for w in warnings:
        sys.stderr.write("warning: " + w + "\n")
    return 0


if __name__ == "__main__":
    sys.exit(_main(sys.argv))
