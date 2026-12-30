"""Load test: a collection's object may have a rotation that changes
(formula of t, or keys), as any object may, and a member's own rotation
(fixed or changing) stays inside it.

    python test_collection_rotation.py

1. The fixture (VIRTUE Format Tools/fixtures/v4/collection_turning.vworld.json)
   loads through vformat (the port of the core's SceneFormat).
2. Composed rotations: for random outer/inner rotations written as formulas,
   vformat._composed evaluated at t turns vectors as the quaternion product
   Q_outer * Q_inner does (the numbers path the core already used).
3. A member's place turned by a changing rotation matches the quaternion.
Exits 1 on a failure."""
import math, os, random, sys
here = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, here)
import vformat as vf

FIX = os.path.join(here, "..", "VIRTUE Format Tools", "fixtures", "v4", "collection_turning.vworld.json")
ENV = {"sin": math.sin, "cos": math.cos, "asin": math.asin, "atan2": math.atan2, "max": max, "min": min}
fails = 0


def ev(v, t):
    return v if isinstance(v, float) else eval(str(v).replace("**", "^").replace("^", "**"), dict(ENV, t=t))


def check(cond, what):
    global fails
    if not cond:
        fails += 1
        print("FAIL:", what)


# 1. the fixture loads
with open(FIX, encoding="utf-8") as f:
    root = vf.load_json(f.read())
try:
    old = vf.to_old_events(root, FIX, vf.read_include)
    print("fixture loads:", len(str(old)), "chars of old layout")
except vf.FormatError as e:
    fails += 1
    print("FAIL: fixture refused:", e)

# 2. composed rotations against quaternions
rad = math.pi / 180.0
random.seed(7)
worst = 0.0
for _ in range(200):
    o = [random.uniform(-180, 180) for _ in range(3)]
    i = [random.uniform(-180, 180) for _ in range(3)]
    t = random.uniform(0, 4)
    # as formulas of t whose value at t is the angle
    of = ["(%r+0*t)" % v for v in o]
    inf = ["(%r+0*t)" % v for v in i]
    c = vf._composed(of, inf, rad, "test")
    got = [float(ev(x, t)) for x in c]
    q_ref = vf._qmul(vf._to_unity([float(v) for v in o], rad), vf._to_unity([float(v) for v in i], rad))
    q_got = vf._to_unity(got, rad)
    for vec in ((1.0, 0.0, 0.0), (0.0, 1.0, 0.0), (0.0, 0.0, 1.0)):
        a, b = vf._qrot(q_ref, vec), vf._qrot(q_got, vec)
        worst = max(worst, max(abs(a[k] - b[k]) for k in range(3)))
check(worst < 1e-4, "composed rotation off by %g" % worst)
print("composed vs quaternion: worst %.2e over 200 cases" % worst)

# 3. a place turned by a changing rotation
worst = 0.0
for _ in range(100):
    o = [random.uniform(-180, 180) for _ in range(3)]
    p = [random.uniform(-3, 3) for _ in range(3)]
    t = random.uniform(0, 4)
    turned = vf._turned_by([float(v) for v in p], ["(%r+0*t)" % v for v in o], rad, "test")
    got = [float(ev(x, t)) for x in turned]
    r = vf._qrot(vf._to_unity([float(v) for v in o], rad), (-p[0], p[1], p[2]))
    ref = [-r[0], r[1], r[2]]
    worst = max(worst, max(abs(got[k] - ref[k]) for k in range(3)))
check(worst < 1e-4, "turned place off by %g" % worst)
print("turned place vs quaternion: worst %.2e" % worst)

print("OK" if fails == 0 else "%d failure(s)" % fails)
sys.exit(1 if fails else 0)
