# Path-name problems in a one-tree content folder, for every platform:
# bad characters, non-ASCII, Windows reserved names, trailing dot/space,
# leading dot, case collisions, include paths whose case differs from the
# file's (fine on Windows/macOS, missing on Linux/Android), longest paths.
# usage: path_check.py ROOT [ROOT...]
import json, os, posixpath, re, sys, unicodedata
BAD = re.compile(r'[<>:"|?*\\\x00-\x1f]')
RESERVED = {"CON", "PRN", "AUX", "NUL", *(f"COM{i}" for i in range(10)), *(f"LPT{i}" for i in range(10))}
for root in sys.argv[1:]:
    print("==", root)
    files, problems = [], []
    for d, dirs, names in os.walk(root):
        for n in dirs + names:
            rel = os.path.relpath(os.path.join(d, n), root).replace(os.sep, "/")
            if n.endswith(".meta"): continue
            if BAD.search(n): problems.append("bad character: " + rel)
            if any(ord(c) > 126 for c in n): problems.append("non-ASCII (NFC/NFD risk): " + rel)
            if n.split(".")[0].upper() in RESERVED: problems.append("reserved name: " + rel)
            if n != n.rstrip(" ."): problems.append("trailing dot/space: " + rel)
            if n.startswith("."): problems.append("leading dot: " + rel)
            if n in names: files.append(rel)
    lower = {}
    for f in files: lower.setdefault(f.lower(), []).append(f)
    for v in lower.values():
        if len(v) > 1: problems.append("case collision: " + " | ".join(v))
    exact = set(files)
    for f in files:
        if not f.endswith((".vscene.json", ".vtour.json")): continue
        try:
            with open(os.path.join(root, f), encoding="utf-8-sig") as h: d = json.load(h)
        except Exception as e:
            problems.append(f"unreadable: {f}: {e}"); continue
        for inc in (d.get("header") or {}).get("include") or []:
            name = inc["file"] if isinstance(inc, dict) else inc
            if name.startswith("app:/"): name = name[4:]
            p = posixpath.normpath(name[1:] if name.startswith("/") else posixpath.join(posixpath.dirname(f), name))
            if p not in exact:
                hit = lower.get(p.lower())
                problems.append(f"include case differs: {f} -> {name} (file is {hit[0]})" if hit else f"include missing: {f} -> {name}")
    longest = max(files, key=len)
    print(f"{len(files)} files; longest relative path {len(longest)} chars: {longest}")
    for prefix in (r"C:\Users\someone.longername\Documents\VIRTUE",
                   r"C:\Program Files (x86)\Steam\steamapps\common\VIRTUE\VIRTUE_Data\StreamingAssets"):
        print(f"  with {prefix}: {len(prefix) + 1 + len(longest)} (Windows limit 259)")
    print("\n".join(problems) if problems else "no problems")
