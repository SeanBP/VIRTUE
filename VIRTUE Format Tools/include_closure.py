# Prints the include closure of the given scene/tour files (paths relative to
# the StreamingAssets root), one per line.  usage: include_closure.py SA file...
import json, posixpath, sys
sa, todo, seen = sys.argv[1], list(sys.argv[2:]), set()
while todo:
    f = todo.pop()
    if f in seen: continue
    seen.add(f)
    with open(posixpath.join(sa, f), encoding="utf-8-sig") as h: d = json.load(h)
    for inc in (d.get("header") or {}).get("include") or []:
        name = inc["file"] if isinstance(inc, dict) else inc
        if name.startswith("app:/"): name = name[4:]
        p = name[1:] if name.startswith("/") else posixpath.join(posixpath.dirname(f), name)
        p = posixpath.normpath(p)
        if p.startswith(".."): sys.exit("above root: " + f + " -> " + name)
        todo.append(p)
for f in sorted(seen): print(f)
