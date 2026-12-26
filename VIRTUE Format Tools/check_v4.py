#!/usr/bin/env python3
"""Checks converted 4.0.0 files for references that don't resolve:
includes, collections, tour event names, and names in formulas.

    python check_v4.py <converted root>
"""
import json
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from convert_v4 import tokens, MATH_FUNCS, MATH_CONSTS  # noqa: E402

KNOWN = MATH_FUNCS | MATH_CONSTS | {"smoothstep", "t", "s", "C", "time"}
FORMULA_FIELDS = ("position", "size", "rotation", "color", "thickness", "vertices", "profile", "glow")


def names_in(text):
    out = set()
    toks = tokens(text)
    for i, tok in enumerate(toks):
        if tok[0].isalpha() or tok[0] == "_":
            name = tok[5:] if tok.startswith("Math.") else tok
            out.add(name)
    return out


def strings(v):
    if isinstance(v, str):
        yield v
    elif isinstance(v, list):
        for x in v:
            yield from strings(x)


def main(root):
    problems = []
    files = {}
    for d, _, fs in os.walk(root):
        for f in fs:
            if f.endswith((".vscene.json", ".vtour.json")):
                p = os.path.join(d, f)
                files[os.path.relpath(p, root).replace("\\", "/")] = p
    events_of = {}
    for rel, p in files.items():
        if rel.endswith(".vscene.json"):
            j = json.load(open(p, encoding="utf-8"))
            events_of[rel] = {e.get("name") for e in j.get("events") or [] if e.get("name")}
    for rel, p in sorted(files.items()):
        j = json.load(open(p, encoding="utf-8"))
        h = j.get("header") or {}
        for inc in h.get("include") or []:
            target = os.path.normpath(os.path.join(os.path.dirname(rel), inc["file"])).replace("\\", "/")
            if target not in files:
                problems.append("%s: include %s not found" % (rel, inc["file"]))
        lib = j.get("library") or {}
        if rel.endswith(".vtour.json"):
            top = os.path.normpath(os.path.join(os.path.dirname(rel), h["include"][0]["file"])).replace("\\", "/")
            for i, s in enumerate(j.get("stops") or []):
                n = (s.get("event") or {}).get("name")
                if n and n not in events_of.get(top, set()):
                    problems.append("%s: stop %d: no event \"%s\" in %s" % (rel, i, n, top))
            continue
        colls = lib.get("collections") or {}
        params = set((lib.get("params") or {}))
        funcs = {k.split("(")[0] for k in (lib.get("functions") or {})}
        objs = []   # (object, the functions it can call)

        def walk(o, fs):
            if isinstance(o, dict):
                objs.append((o, fs))
                for v in o.values():
                    walk(v, fs)
            elif isinstance(o, list):
                for v in o:
                    walk(v, fs)
        # An event's own "functions" are visible only inside that event.
        event_fns = []
        for k, v in j.items():
            if k != "events":
                walk(v, funcs)
        for e in j.get("events") or []:
            own = e.get("functions") if isinstance(e, dict) and isinstance(e.get("functions"), dict) else {}
            fs = funcs | {n.split("(")[0] for n in own}
            event_fns.append((own, fs))
            walk(e, fs)
        for o, _ in objs:
            if isinstance(o.get("params"), dict):
                params |= set(o["params"])
        for o, fs in objs:
            c = o.get("collection")
            if isinstance(c, str) and c not in colls and c != "nowhere":
                problems.append("%s: collection \"%s\" not in library" % (rel, c))
            for f in FORMULA_FIELDS:
                for text in strings(o.get(f)):
                    if text.startswith("#"):
                        continue    # a color
                    bad = names_in(text) - KNOWN - params - fs
                    if bad:
                        problems.append("%s: unknown %s in %s \"%s\"" % (rel, sorted(bad), f, text[:60]))
        for fns, fs in [(lib.get("functions") or {}, funcs)] + event_fns:
            for k, body in fns.items():
                args = {a.strip() for a in k[k.find("(") + 1:k.rfind(")")].split(",")} if "(" in k else set()
                bad = names_in(body) - KNOWN - params - fs - args
                if bad:
                    problems.append("%s: function %s uses unknown %s" % (rel, k, sorted(bad)))
    shown = {}
    for p in problems:
        key = p.split(":")[0]
        shown[key] = shown.get(key, 0) + 1
        if shown[key] <= 3:
            print(p)
    print("%d files, %d problems" % (len(files), len(problems)))
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1]))
