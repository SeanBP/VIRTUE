"""First stage of the 2026-12-31 upgrade (after upgrade_v4.py; then upgrade_v4_text.py):
objects in events, no names or titles, the HUD. Keeps each file's formatting.

Worlds (.vworld.json):
  - top-level "objects" -> "objects" of the untagged {"type": "events"} defaults entry
    (after any already there; the entry made, at the end of library.defaults, if needed)
  - header "title" -> a HUD text tagged "Title" in that entry's "hud" (title line)
  - that entry's "text" title/body -> "Title"/"Text" HUD texts; its "color_bar"
    {"show": true, "scale"} -> an image tagged "Color bar"
  - each event's "name" -> its "info" (appended after "; " if it has one)
  - each event's (and reference's) "text" -> its own "Title"/"Text" HUD texts (they
    replace the defaults' by tag); its "color_bar" "range" -> two HUD texts tagged
    "Color bar labels" (only where the file shows the bar, as before)
  - units "energy" dropped (labels give the unit as text)
Tours (.vtour.json):
  - header "title" -> "text": {"title": ...} of the untagged library.defaults entry
  - that entry gets "event": {"hud": false} (no scene shows a color bar: none showed
    the title, info line or bar in tours before)

Usage: upgrade_v4_hud.py [--write] FILE_OR_DIR...   (dry run by default)
In code: upgrade_text(text, tour) -> the new text.
"""
import copy, json, os, struct, sys

# Where the old title line, info line and color bar were (Lite at 1600 x 720, screen heights).
TITLE = {"anchor": "top_left", "position": [0.026, -0.022], "size": 0.039, "width": 0.8}
TEXT = {"anchor": "top_left", "position": [0.026, -0.078], "size": 0.039, "width": 0.8}
BAR = {"anchor": "left", "position": [0.019, 0.006], "size": 0.579}
LABEL_SIZE = 0.033
LABEL_X, LABEL_TOP, LABEL_BOTTOM = 0.064, 0.2815, -0.2705
BAR_FILES = {"log": "/Images/Color bar (log).png", "lin": "/Images/Color bar (linear).png"}


class Node:
    __slots__ = ('kind', 'start', 'end', 'items')

    def __init__(self, kind, start, end, items):
        self.kind, self.start, self.end, self.items = kind, start, end, items


def ws(t, i):
    n = len(t)
    while i < n and t[i] in ' \t\r\n':
        i += 1
    return i


def skip_string(t, i):
    i += 1
    while True:
        c = t[i]
        if c == '\\':
            i += 2
            continue
        if c == '"':
            return i + 1
        i += 1


def skip(t, i):
    c = t[i]
    if c == '"':
        return skip_string(t, i)
    if c in '{[':
        depth = 0
        while True:
            c = t[i]
            if c == '"':
                i = skip_string(t, i)
                continue
            if c in '{[':
                depth += 1
            elif c in '}]':
                depth -= 1
                if depth == 0:
                    return i + 1
            i += 1
    j = i
    while j < len(t) and t[j] not in ',}] \t\r\n':
        j += 1
    return j


def parse(t, i, depth=0, deep=99):
    i = ws(t, i)
    c = t[i]
    if c in '{[':
        if depth >= deep:
            return Node('skip', i, skip(t, i), None)
        start = i
        i = ws(t, i + 1)
        items = []
        close = '}' if c == '{' else ']'
        while t[i] != close:
            if c == '{':
                ks = i
                ke = skip_string(t, i)
                key = json.loads(t[ks:ke])
                i = ws(t, ke)
                v = parse(t, i + 1, depth + 1, deep)
                items.append((key, ks, v))
            else:
                v = parse(t, i, depth + 1, deep)
                items.append(v)
            i = ws(t, v.end)
            if t[i] == ',':
                i = ws(t, i + 1)
        return Node('dict' if c == '{' else 'list', start, i + 1, items)
    return Node('scalar', i, skip(t, i), None)


def get(node, key):
    if node is None or node.kind != 'dict':
        return None, None
    for k, ks, v in node.items:
        if k == key:
            return ks, v
    return None, None


def member_span(node, key):
    for idx, (k, ks, v) in enumerate(node.items):
        if k != key:
            continue
        if idx + 1 < len(node.items):
            return ks, node.items[idx + 1][1]
        if idx > 0:
            return node.items[idx - 1][2].end, v.end
        return ks, v.end
    return None


def indent_of(t, i):
    j = t.rfind('\n', 0, i)
    k = j + 1
    while k < len(t) and t[k] in ' \t':
        k += 1
    return t[j + 1:k]


def val(t, node):
    return json.loads(t[node.start:node.end])


# ---- generated text: \x01 a colon, \x02 a comma, \x03 ",\n" (or ","), \x04 "\n" (or ""): apply()

def jd(v):
    if isinstance(v, dict):
        return '{' + '\x02'.join(json.dumps(k, ensure_ascii=False) + '\x01' + jd(x) for k, x in v.items()) + '}'
    if isinstance(v, list):
        return '[' + '\x02'.join(jd(x) for x in v) + ']'
    return json.dumps(v, ensure_ascii=False)


def member(key, text):
    return json.dumps(key, ensure_ascii=False) + '\x01' + text


def rebuild(t, node, drop=(), replace=None, add=(), first_of=(), put=None):
    """A dict's text with members dropped, values replaced (key -> text) and members added.
    put: a member written where the first of first_of stood (else added at the end)."""
    replace = replace or {}
    kept = []
    for k, ks, v in node.items:
        if put is not None and k in first_of:
            kept.append(put)
            put = None
            continue
        if k in drop:
            continue
        kept.append(member(k, replace[k]) if k in replace else t[ks:v.end])
    kept += list(add)
    if put is not None:
        kept.append(put)
    if node.items:
        first, last = node.items[0], node.items[-1]
        pre = t[node.start + 1:first[1]]
        post = t[last[2].end:node.end - 1]
        sep = t[node.items[0][2].end:node.items[1][1]] if len(node.items) > 1 else '\x02'
    else:
        pre = post = ''
        sep = '\x02'
    return '{' + pre + sep.join(kept) + post + '}'


def apply(t, edits):
    co = ':' if t.count('":') > 2 * t.count('": ') else ': '
    cm = ',' if t.count('",') + t.count(',"') > 2 * t.count(', "') else ', '
    multi = t.strip().count('\n') > 2

    def fix(r):
        return r.replace('\x01', co).replace('\x02', cm).replace('\x03', ',\n' if multi else ',').replace('\x04', '\n' if multi else '')
    edits = sorted(((s, e, fix(r)) for s, e, r in edits), key=lambda x: (x[0], x[1]))
    out, pos = [], 0
    for s, e, r in edits:
        assert s >= pos, ('overlapping edits', s, pos)
        out.append(t[pos:s])
        out.append(r)
        pos = e
    out.append(t[pos:])
    return ''.join(out)


# ---- HUD items

def tag_item(tag, text, place):
    d = {"type": "text", "tags": tag, "text": text}
    d.update(place)
    return d


def bar_item(scale):
    d = {"type": "image", "tags": "Color bar", "file": BAR_FILES["log" if "log" in (scale or "").lower() else "lin"]}
    d.update(BAR)
    return d


def energy_label(v):
    """As the old bar did: float, "0.0E0", then the unit."""
    f = struct.unpack('f', struct.pack('f', float(v)))[0]
    if f == 0:
        return "0.0E0"
    m, e = ('%.1E' % f).split('E')
    return m + 'E' + str(int(e))


def label_items(rng, unit):
    hi, lo = rng[1], rng[0]
    return [
        {"type": "text", "tags": "Color bar labels", "text": energy_label(hi) + " " + unit,
         "anchor": "left", "position": [LABEL_X, LABEL_TOP], "size": LABEL_SIZE},
        {"type": "text", "tags": "Color bar labels", "text": energy_label(lo) + " " + unit,
         "anchor": "left", "position": [LABEL_X, LABEL_BOTTOM], "size": LABEL_SIZE},
    ]


def text_items(text):
    items = []
    if isinstance(text, dict):
        if isinstance(text.get('title'), str):
            items.append(tag_item("Title", text['title'], TITLE))
        if isinstance(text.get('body'), str):
            items.append(tag_item("Text", text['body'], TEXT))
    return items


def units_without_energy(t, node):
    """(text of the units dict without energy or None if it'd be empty, the energy unit)"""
    _, ev = get(node, 'energy')
    if ev is None:
        return t[node.start:node.end], None
    energy = val(t, ev)
    if len(node.items) == 1:
        return None, energy
    return rebuild(t, node, drop={'energy'}), energy


# ---- worlds

def migrate_world(t):
    notes, edits = [], []
    root = parse(t, 0, 0, 3)
    _, header = get(root, 'header')
    _, objs = get(root, 'objects')
    _, lib = get(root, 'library')
    _, events = get(root, 'events')
    title = None
    if header is not None and header.kind == 'dict':
        _, tv = get(header, 'title')
        if tv is not None:
            title = val(t, tv)
            sp = member_span(header, 'title')
            edits.append((sp[0], sp[1], ''))
            notes.append('title')
    obj_text = None
    if objs is not None:
        obj_text = t[objs.start:objs.end]
        sp = member_span(root, 'objects')
        edits.append((sp[0], sp[1], ''))
        notes.append('objects(%d)' % len(json.loads(obj_text)))

    # library.defaults: the file-wide entry's energy unit, the untagged events entry
    energy = "GeV"
    entry = defs = None
    bar_shown = False
    if lib is not None and lib.kind == 'dict':
        _, defs = get(lib, 'defaults')
        if defs is not None:
            if defs.kind != 'list':
                raise ValueError('library.defaults is not a list (old form): left as it is')
            defs = parse(t, defs.start, 0, 3)     # entries, their members, one level in
            for e in defs.items:
                if e.kind != 'dict':
                    continue
                _, ty = get(e, 'type')
                _, tg = get(e, 'tags')
                typ = val(t, ty) if ty is not None else None
                if typ is None and tg is None:
                    _, uv = get(e, 'units')
                    if uv is not None and uv.kind == 'dict':
                        utext, en = units_without_energy(t, uv)
                        if en is not None:
                            energy = en
                            if utext is None:
                                new = rebuild(t, e, drop={'units'}) if len(e.items) > 1 else '{}'
                            else:
                                new = rebuild(t, e, replace={'units': utext})
                            edits.append((e.start, e.end, new))
                            notes.append('energy unit')
                elif typ == 'events' and tg is None and entry is None:
                    entry = e
    # the entry's own changes
    hud = []
    if title is not None:
        hud.append(tag_item("Title", title, TITLE))
    if entry is not None:
        _, tx = get(entry, 'text')
        if tx is not None:
            ti = text_items(val(t, tx))
            if title is not None:
                ti = [x for x in ti if x["tags"] != "Title"] if False else ti
            # (the entry's own title over the header's)
            if any(x["tags"] == "Title" for x in ti):
                hud = [x for x in hud if x["tags"] != "Title"]
            hud += ti
        _, cb = get(entry, 'color_bar')
        if cb is not None:
            c = val(t, cb)
            if isinstance(c, dict) and c.get('show') is True:
                bar_shown = True
                hud.append(bar_item(c.get('scale')))
                if isinstance(c.get('range'), list):
                    hud += label_items(c['range'], energy)
            notes.append('bar' if bar_shown else 'bar(off)')
        _, eh = get(entry, 'hud')
        if eh is not None:
            raise ValueError('already migrated (its events entry has a hud)')
    entry_changed = bool(hud) or obj_text is not None or (entry is not None and (get(entry, 'text')[1] is not None or get(entry, 'color_bar')[1] is not None))
    if entry is not None and entry_changed:
        replace, add = {}, []
        _, eo = get(entry, 'objects')
        if obj_text is not None:
            if eo is not None:
                inner = obj_text.strip()[1:-1].strip()
                cur = t[eo.start:eo.end]
                if inner:
                    body = cur.rstrip()[:-1].rstrip()
                    has = cur.strip()[1:-1].strip() != ''
                    replace['objects'] = body + (',' if has else '') + '\x04' + inner + '\x04' + ']' if has else '[' + inner + ']'
            else:
                add.append(member('objects', obj_text))
        edits.append((entry.start, entry.end, rebuild(t, entry, drop={'text', 'color_bar'}, replace=replace, add=add,
                                                      first_of={'text', 'color_bar'}, put=member('hud', jd(hud)) if hud else None)))
    elif entry is None and (hud or obj_text is not None):
        members = [member('type', '"events"')]
        if hud:
            members.append(member('hud', jd(hud)))
        if obj_text is not None:
            members.append(member('objects', obj_text))
        new_entry = '{' + '\x02'.join(members) + '}'
        if defs is not None:
            if defs.items:
                last = defs.items[-1]
                ind = indent_of(t, last.start)
                edits.append((last.end, last.end, '\x03' + ind + new_entry))
            else:
                edits.append((defs.start + 1, defs.start + 1, new_entry))
        elif lib is not None and lib.kind == 'dict':
            if lib.items:
                last_end = lib.items[-1][2].end
                ind = indent_of(t, lib.items[-1][1])
                edits.append((last_end, last_end, '\x03' + ind + member('defaults', '[\x04' + ind + '  ' + new_entry + '\x04' + ind + ']')))
            else:
                edits.append((lib.start + 1, lib.start + 1, member('defaults', '[' + new_entry + ']')))
        else:
            hk, hv = get(root, 'header')
            ind = indent_of(t, hk)
            edits.append((hv.end, hv.end, '\x03' + ind + member('library', '{' + member('defaults', '[\x04  ' + new_entry + '\x04]') + '}')))

    # events
    if events is not None and events.kind == 'list':
        ev = parse(t, events.start, 0, 3)
        changed = 0
        for e in ev.items:
            if e.kind != 'dict':
                continue
            drop, replace, add = set(), {}, []
            own = []
            _, nv = get(e, 'name')
            if nv is not None:
                name = val(t, nv)
                drop.add('name')
                _, iv = get(e, 'info')
                if iv is None:
                    add.append(member('info', json.dumps(name, ensure_ascii=False)))
                else:
                    info = val(t, iv)
                    replace['info'] = json.dumps((info + '; ' + name) if isinstance(info, str) and info else name, ensure_ascii=False)
            _, tx = get(e, 'text')
            if tx is not None:
                own += text_items(val(t, tx))
                drop.add('text')
            ev_energy = energy
            _, uv = get(e, 'units')
            if uv is not None and uv.kind == 'dict':
                utext, en = units_without_energy(t, uv)
                if en is not None:
                    ev_energy = en
                    if utext is None:
                        drop.add('units')
                    else:
                        replace['units'] = utext
            _, cb = get(e, 'color_bar')
            if cb is not None:
                c = val(t, cb)
                drop.add('color_bar')
                if bar_shown and isinstance(c, dict) and isinstance(c.get('range'), list):
                    own += label_items(c['range'], ev_energy)
            if drop or replace or add or own:
                edits.append((e.start, e.end, rebuild(t, e, drop=drop, replace=replace, add=add,
                                                      first_of={'text', 'color_bar'}, put=member('hud', jd(own)) if own else None)))
                changed += 1
        if changed:
            notes.append('events(%d)' % changed)
    return (apply(t, edits) if edits else t), notes


# ---- tours

def migrate_tour(t):
    notes, edits = [], []
    root = parse(t, 0, 0, 3)
    _, header = get(root, 'header')
    title = None
    if header is not None and header.kind == 'dict':
        _, tv = get(header, 'title')
        if tv is not None:
            title = val(t, tv)
            sp = member_span(header, 'title')
            edits.append((sp[0], sp[1], ''))
            notes.append('title')
    _, lib = get(root, 'library')
    entry = defs = None
    if lib is not None and lib.kind == 'dict':
        _, defs = get(lib, 'defaults')
        if defs is not None:
            if defs.kind != 'list':
                raise ValueError('library.defaults is not a list (old form): left as it is')
            defs = parse(t, defs.start, 0, 3)
            for e in defs.items:
                if e.kind == 'dict' and get(e, 'tags')[1] is None:
                    entry = e
                    break
    hud_off = member('hud', 'false')
    if entry is not None:
        replace, add = {}, []
        _, tx = get(entry, 'text')
        if title is not None:
            if tx is None:
                add.append(member('text', jd({"title": title})))
            elif get(tx, 'title')[1] is None:
                replace['text'] = rebuild(t, tx, add=[member('title', json.dumps(title, ensure_ascii=False))])
        _, evn = get(entry, 'event')
        if evn is None:
            add.append(member('event', '{' + hud_off + '}'))
        elif get(evn, 'hud')[1] is None:
            replace['event'] = rebuild(t, evn, add=[hud_off])
        edits.append((entry.start, entry.end, rebuild(t, entry, replace=replace, add=add)))
    else:
        members = []
        if title is not None:
            members.append(member('text', jd({"title": title})))
        members.append(member('event', '{' + hud_off + '}'))
        new_entry = '{' + '\x02'.join(members) + '}'
        if defs is not None:
            if defs.items:
                ind = indent_of(t, defs.items[-1].start)
                edits.append((defs.items[-1].end, defs.items[-1].end, '\x03' + ind + new_entry))
            else:
                edits.append((defs.start + 1, defs.start + 1, new_entry))
        elif lib is not None and lib.kind == 'dict':
            last_end = lib.items[-1][2].end if lib.items else lib.start + 1
            edits.append((last_end, last_end, ('\x02' if lib.items else '') + member('defaults', '[' + new_entry + ']')))
        else:
            hk, hv = get(root, 'header')
            edits.append((hv.end, hv.end, '\x03' + member('library', '{' + member('defaults', '[' + new_entry + ']') + '}')))
    notes.append('hud off')
    return apply(t, edits), notes


# ---- expected result (semantic), to check the text edits

def expected(before, p):
    d = copy.deepcopy(before)
    title = d['header'].pop('title', None)
    if p.endswith('.vtour.json'):
        defs = d.setdefault('library', {}).setdefault('defaults', [])
        e = next((e for e in defs if isinstance(e, dict) and 'tags' not in e), None)
        if e is None:
            e = {}
            defs.append(e)
        if title is not None:
            e.setdefault('text', {}).setdefault('title', title)
        e.setdefault('event', {}).setdefault('hud', False)
        return d
    energy = "GeV"
    defs = (d.get('library') or {}).get('defaults') or []
    for e in list(defs):
        if isinstance(e, dict) and 'type' not in e and 'tags' not in e and isinstance(e.get('units'), dict) and 'energy' in e['units']:
            energy = e['units'].pop('energy')
            if not e['units']:
                del e['units']
    e = next((e for e in defs if isinstance(e, dict) and e.get('type') == 'events' and 'tags' not in e), None)
    hud = []
    if title is not None:
        hud.append(tag_item("Title", title, TITLE))
    bar = False
    if e is not None:
        ti = text_items(e.pop('text', None))
        if any(x["tags"] == "Title" for x in ti):
            hud = [x for x in hud if x["tags"] != "Title"]
        hud += ti
        c = e.pop('color_bar', None)
        if isinstance(c, dict) and c.get('show') is True:
            bar = True
            hud.append(bar_item(c.get('scale')))
            if isinstance(c.get('range'), list):
                hud += label_items(c['range'], energy)
    objs = d.pop('objects', None)
    if hud or objs is not None:
        if e is None:
            e = {'type': 'events'}
            d.setdefault('library', {}).setdefault('defaults', []).append(e)
        if hud:
            e['hud'] = hud
        if objs is not None:
            e['objects'] = e.get('objects', []) + objs
    for ev in d.get('events') or []:
        if not isinstance(ev, dict):
            continue
        if 'name' in ev:
            name = ev.pop('name')
            info = ev.get('info')
            ev['info'] = (info + '; ' + name) if isinstance(info, str) and info else name
        own = text_items(ev.pop('text', None))
        en = energy
        if isinstance(ev.get('units'), dict) and 'energy' in ev['units']:
            en = ev['units'].pop('energy')
            if not ev['units']:
                del ev['units']
        c = ev.pop('color_bar', None)
        if bar and isinstance(c, dict) and isinstance(c.get('range'), list):
            own += label_items(c['range'], en)
        if own:
            ev['hud'] = own
    return d


def files(args):
    for a in args:
        if os.path.isdir(a):
            for dp, dn, fn in os.walk(a):
                for f in sorted(fn):
                    if f.endswith(('.vworld.json', '.vtour.json')):
                        yield os.path.join(dp, f)
        else:
            yield a


def upgrade_text(text, tour=False):
    """A file's text in this stage's form (unchanged when nothing applies)."""
    return (migrate_tour if tour else migrate_world)(text)[0]


def main():
    write = '--write' in sys.argv
    args = [a for a in sys.argv[1:] if a != '--write']
    changed = 0
    for p in files(args):
        raw = open(p, 'rb').read()
        bom = raw.startswith(b'\xef\xbb\xbf')
        t = raw[3:].decode('utf-8') if bom else raw.decode('utf-8')
        before = json.loads(t)
        try:
            new, notes = (migrate_tour if p.endswith('.vtour.json') else migrate_world)(t)
        except ValueError as e:
            print('SKIPPED', p, '|', e)
            continue
        if new == t:
            continue
        after = json.loads(new)
        if after != expected(before, p):
            raise SystemExit('MISMATCH ' + p)
        changed += 1
        print(p, '|', ' '.join(notes))
        if write:
            open(p, 'wb').write((b'\xef\xbb\xbf' if bom else b'') + new.encode('utf-8'))
    print('files changed:', changed, '(written)' if write else '(dry run)')


if __name__ == '__main__':
    main()
