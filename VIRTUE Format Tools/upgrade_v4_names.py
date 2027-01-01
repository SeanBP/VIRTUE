#!/usr/bin/env python3
"""Renames world files to the merged names (tours merged into worlds, 2026-12-31).

  NAME.vworld.json -> NAME.virtue.json
  keys "events" -> "scenes", a reference's "event" -> "scene",
  a defaults entry's "type": "events" -> "type": "scenes",
  include paths ending .vworld.json -> .virtue.json.

The text is changed token by token (the words have the same lengths), so the
layout of each file stays as it was; text inside strings never changes
except include paths. Tours (*.vtour.json) are not touched: they become
worlds through their own converter.

  python upgrade_v4_names.py FOLDER            (dry run: lists what changes)
  python upgrade_v4_names.py FOLDER --write    (writes NAME.virtue.json, removes NAME.vworld.json)
"""
import os
import sys

KEYS = {"events": "scenes", "event": "scene"}


def merged_names(text):
    out = list(text)
    n = len(text)
    i = 0
    last_key = None
    while i < n:
        if text[i] != '"':
            i += 1
            continue
        j = i + 1
        while j < n and text[j] != '"':
            j += 2 if text[j] == "\\" else 1
        if j >= n:
            break
        k = j + 1
        while k < n and text[k] in " \t\r\n":
            k += 1
        is_key = k < n and text[k] == ":"
        word = text[i + 1:j]
        to = None
        if is_key:
            to = KEYS.get(word)
        elif word == "events" and last_key == "type":
            to = "scenes"
        elif last_key == "file" and word.endswith(".vworld.json"):
            to = word[:-len(".vworld.json")] + ".virtue.json"
        if to is not None:
            out[i + 1:j] = list(to)
        last_key = word if is_key else None
        i = j + 1
    return "".join(out)


def main(folder, write):
    changed = 0
    for d, _, fs in os.walk(folder):
        for f in fs:
            if not f.endswith(".vworld.json"):
                continue
            p = os.path.join(d, f)
            with open(p, encoding="utf-8-sig", newline="") as fh:
                text = fh.read()
            new = merged_names(text)
            q = p[:-len(".vworld.json")] + ".virtue.json"
            changed += 1
            print(os.path.relpath(q, folder))
            if write:
                if os.path.exists(q):
                    sys.exit("already there: " + q)
                with open(q, "w", encoding="utf-8", newline="") as fh:
                    fh.write(new)
                os.remove(p)
    print("%d files%s" % (changed, "" if write else " (dry run)"))


if __name__ == "__main__":
    if len(sys.argv) < 2:
        sys.exit(__doc__)
    main(sys.argv[1], "--write" in sys.argv[2:])
