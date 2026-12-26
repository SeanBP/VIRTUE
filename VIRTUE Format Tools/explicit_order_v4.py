#!/usr/bin/env python3
"""Gives static objects explicit draw orders, so files look as they did once
every object without a draw_order counts as 0.

    python explicit_order_v4.py <scene file or folder> [--shift 3] [--dry-run]

Static and animated objects share one draw order list (lower drawn later, on
top), and an object without a draw_order is at 0. Before, a static object
without one drew at its place in the file's "objects" list, and every static
object drew behind every animated one. To keep that look, each static object
gets the draw order it had plus a shift (3 by default, the same in every file,
so included files keep their order among each other and every static value
stays above 0, behind the animated objects):

  - a top-level object's own draw_order: + shift;
  - a library default (or collection member) giving draw_order: + shift,
    when it only reaches static objects;
  - a top-level object none of whose leaves gets a draw_order: its place in
    "objects" + shift, written on the object.

Animated objects (in "events", or top-level objects that change with time)
are left as they are. The file is only rewritten if every static leaf comes
out at its old draw order + shift and every animated leaf unchanged; a file
that can't be written that way (a top-level object whose leaves get draw
orders from different places) is reported and left alone. Output: the
compact JSON compact_v4 writes.
"""
import argparse
import json
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from compact_v4 import write  # noqa: E402

T_NAME = re.compile(r"(?<![A-Za-z0-9_.])t(?![A-Za-z0-9_(])")


def entry_tag(e):
    t = e.get("tags")
    if isinstance(t, list):
        return t[0] if t else None
    return t


class Lib:
    def __init__(self, scene):
        lib = scene.get("library") or {}
        self.colls = lib.get("collections") or {}
        self.entries = [d for d in lib.get("defaults") or [] if isinstance(d, dict) and d.get("type") != "events"]

    def members(self, name):
        d = self.colls.get(name)
        if d is None:
            return None
        return [d] if isinstance(d, dict) else d

    def matching(self, typ, tags):
        """SceneFormat's Matching: most specific first."""
        out = []
        for spec in (3, 2, 1):
            for g in (tags if spec >= 2 else [None]):
                for e in self.entries:
                    et, eg = e.get("type"), entry_tag(e)
                    if spec == 3 and g is not None and et == typ and eg == g:
                        out.append(e)
                    elif spec == 2 and g is not None and et is None and eg == g:
                        out.append(e)
                    elif spec == 1 and et == typ and eg is None:
                        out.append(e)
        return out


def chains(obj, lib, depth=0, chain=None):
    """Every leaf of one object: its chain of nodes, outermost first."""
    chain = (chain or []) + [obj]
    c = obj.get("collection")
    if c is None:
        yield chain
        return
    ms = lib.members(c)
    if ms is None or depth > 8:
        yield chain
        return
    for m in ms:
        if isinstance(m, dict):
            yield from chains(m, lib, depth + 1, chain)


def leaf_type(chain):
    for n in reversed(chain):
        if "type" in n:
            return n["type"]
    return None


def leaf_tags(chain):
    for n in chain:
        if "tags" in n:
            t = n["tags"]
            if isinstance(t, str):
                return [t.strip()] if t.strip() else []
            return [x.strip() for x in t if isinstance(x, str) and x.strip()]
    return []


def source(chain, lib):
    """(where the draw_order comes from, node, value): 'chain' (outermost node
    giving one), 'entry' (the first matching default giving one) or None."""
    for n in chain:
        if "draw_order" in n:
            return "chain", n, n["draw_order"]
    for e in lib.matching(leaf_type(chain), leaf_tags(chain)):
        if "draw_order" in e:
            return "entry", e, e["draw_order"]
    return None, None, None


def changes_with_time(chain, lib):
    """A leaf the app draws as animated: a "time", keyed positions, or a
    formula of t anywhere in its fields (approximates SceneFormat.Timed)."""
    nodes = list(chain) + lib.matching(leaf_type(chain), leaf_tags(chain))
    for n in nodes:
        if "time" in n:
            return True
        for k, v in n.items():
            if k in ("collection", "type", "tags", "name"):
                continue
            if isinstance(v, dict) and "keys" in v:
                return True
            s = json.dumps(v) if not isinstance(v, str) else v
            if isinstance(v, str) and T_NAME.search(v):
                return True
            if not isinstance(v, str) and '"' in s and any(T_NAME.search(x) for x in re.findall(r'"([^"]*)"', s)):
                return True
    return False


def effective(chain, lib, top, rule):
    kind, _, v = source(chain, lib)
    if kind:
        return v
    return top if rule == "old" else 0


def plus(v, shift):
    r = v + shift
    return int(r) if isinstance(v, int) and float(r).is_integer() else r


def convert(scene, shift):
    """Returns (changed, report)."""
    lib = Lib(scene)
    objs = scene.get("objects") or []
    if not objs:
        return False, "no static objects"
    # every leaf: (top index, chain, animated?)
    leaves = []
    for i, o in enumerate(objs):
        if not isinstance(o, dict) or "include" in o:
            continue
        for ch in chains(o, lib):
            leaves.append((i, ch, changes_with_time(ch, lib)))
    old = [(effective(ch, lib, i, "old") if not anim else effective(ch, lib, i, "new")) for i, ch, anim in leaves]

    # what each draw_order source reaches
    reach = {}
    for (i, ch, anim) in leaves:
        kind, node, _ = source(ch, lib)
        if kind:
            reach.setdefault(id(node), [node, kind, set()])[2].add(anim)
    # (events' objects matching a default reach it too)
    for e in scene.get("events") or []:
        for o in e.get("objects") or []:
            if isinstance(o, dict):
                for ch in chains(o, lib):
                    kind, node, _ = source(ch, lib)
                    if kind and id(node) in reach:
                        reach[id(node)][2].add(True)
    for node, kind, anims in reach.values():
        if True in anims and False in anims:
            return False, "SKIPPED: a draw_order source (%s) reaches static and animated objects" % kind

    # top-level objects with no source anywhere get their place; mixed ones can't be written
    per_top = {}
    for (i, ch, anim) in leaves:
        if anim:
            continue
        kind, _, _ = source(ch, lib)
        per_top.setdefault(i, set()).add(kind is not None)
    for i, has in per_top.items():
        if len(has) > 1:
            return False, "SKIPPED: object %d's leaves get draw orders from different places" % i

    shifted, added = 0, 0
    for node, kind, anims in reach.values():
        if anims == {False}:
            node["draw_order"] = plus(node["draw_order"], shift)
            shifted += 1
    for i, has in per_top.items():
        if has == {False}:
            objs[i]["draw_order"] = plus(i, shift)
            added += 1

    # check: every static leaf at old + shift, every animated leaf unchanged
    lib2 = Lib(scene)
    k = 0
    for i, o in enumerate(objs):
        if not isinstance(o, dict) or "include" in o:
            continue
        for ch in chains(o, lib2):
            anim = leaves[k][2]
            want = old[k] if anim else plus(old[k], shift)
            got = effective(ch, lib2, i, "new")
            if abs(float(got) - float(want)) > 1e-9:
                raise SystemExit("check failed at object %d: %r, wanted %r" % (i, got, want))
            k += 1
    return shifted + added > 0, "shifted %d, added %d (%d static leaves, %d animated)" % (
        shifted, added, sum(1 for x in leaves if not x[2]), sum(1 for x in leaves if x[2]))


def main(argv):
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("path")
    ap.add_argument("--shift", type=float, default=3)
    ap.add_argument("--dry-run", action="store_true")
    ap.add_argument("--first-pass", action="store_true",
                    help="required to write: the shipped files were converted on 2026-12-25, and a second "
                         "pass shifts every static draw_order again")
    a = ap.parse_args(argv)
    if not a.dry_run and not a.first_pass:
        raise SystemExit("Refusing to write: this converter is not idempotent and the shipped files are already "
                         "converted. Use --dry-run to inspect, or --first-pass only on files never converted.")
    shift = int(a.shift) if a.shift.is_integer() else a.shift
    files = []
    if os.path.isdir(a.path):
        for d, _, fs in os.walk(a.path):
            files += [os.path.join(d, f) for f in fs if f.endswith(".vscene.json") and not f.startswith("._")]
    else:
        files = [a.path]
    for f in sorted(files):
        with open(f, encoding="utf-8") as fh:
            scene = json.load(fh)
        changed, report = convert(scene, shift)
        print("%s: %s" % (os.path.relpath(f, a.path) if os.path.isdir(a.path) else f, report))
        if changed and not a.dry_run:
            write(scene, f)


if __name__ == "__main__":
    main(sys.argv[1:])
