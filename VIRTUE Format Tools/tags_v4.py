#!/usr/bin/env python3
"""Renames the scene files' "group" field to "tags" (4.0.0), in place.

    python tags_v4.py <root> [--dry]

Every "group" key in every *.vscene.json under root becomes "tags" (its
value, one label or a list, is kept). Only the key's text is changed, so
the files keep their layout. A file is checked before it is written: the
parsed file with the key renamed must equal the parsed result (files over
60 MB, too big to parse twice here, are checked by count: every "group"
in the text is a key). Run after convert_v4 / compact_v4 / tour_includes.
"""
import json
import os
import re
import sys

KEY = re.compile(r'"group"(\s*):')
BIG = 60e6


def rename(v):
    if isinstance(v, dict):
        return {("tags" if k == "group" else k): rename(x) for k, x in v.items()}
    if isinstance(v, list):
        return [rename(x) for x in v]
    return v


def main():
    root = sys.argv[1]
    dry = "--dry" in sys.argv
    files = changed = keys = 0
    for d, _, fs in os.walk(root):
        for f in sorted(fs):
            if not f.endswith(".vscene.json"):
                continue
            p = os.path.join(d, f)
            files += 1
            with open(p, "rb") as fh:
                raw = fh.read()
            bom = raw.startswith(b"\xef\xbb\xbf")
            text = raw[3:].decode("utf-8") if bom else raw.decode("utf-8")
            n = len(KEY.findall(text))
            if n == 0:
                continue
            if text.count('"group"') != n:
                print("SKIP (\"group\" also used as a value):", p)
                continue
            new = KEY.sub(r'"tags"\1:', text)
            if os.path.getsize(p) <= BIG:
                if rename(json.loads(text)) != json.loads(new):
                    print("SKIP (check failed):", p)
                    continue
            if '"tags"' in text:
                print("note: already had \"tags\":", p)
            changed += 1
            keys += n
            print("%7d  %s" % (n, os.path.relpath(p, root)))
            if not dry:
                out = new.encode("utf-8")
                with open(p, "wb") as fh:
                    fh.write((b"\xef\xbb\xbf" if bom else b"") + out)
    print("%d scene files, %d changed, %d keys renamed%s" % (files, changed, keys, " (dry run)" if dry else ""))


main()
