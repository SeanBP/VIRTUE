#!/usr/bin/env python3
"""Rewrites converted 4.0.0 worlds and tours into the format as revised on
2026-12-28 and then 2026-12-31 (see vworld_upgrade.py, upgrade_v4_hud.py and
upgrade_v4_text.py for the rules). The last step, after
convert_v4, tour_includes, compact_v4 and tags_v4:

    python upgrade_v4.py <converted root> [--out <root>]

Every *.vworld.json, *.vscene.json and *.vtour.json under the root is
rewritten in place (or written to --out, in the same tree). Run it once on a
tree: run on files already in the revised form, it would turn their
rotations about z back.
"""
import argparse
import json
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from vworld_upgrade import upgrade  # noqa: E402


def main(argv):
    ap = argparse.ArgumentParser()
    ap.add_argument("root")
    ap.add_argument("--out", default=None)
    a = ap.parse_args(argv)
    n = 0
    for d, _, fs in os.walk(a.root):
        for f in sorted(fs):
            if not f.endswith((".vworld.json", ".vscene.json", ".vtour.json")):
                continue
            src = os.path.join(d, f)
            with open(src, encoding="utf-8-sig") as fh:
                root = json.load(fh)
            upgrade(root, f)
            dst = src if a.out is None else os.path.join(a.out, os.path.relpath(src, a.root))
            os.makedirs(os.path.dirname(dst), exist_ok=True)
            with open(dst, "w", encoding="utf-8", newline="\n") as fh:
                json.dump(root, fh, ensure_ascii=False, separators=(",", ":"))
                fh.write("\n")
            n += 1
    print("upgraded", n)


if __name__ == "__main__":
    main(sys.argv[1:])
