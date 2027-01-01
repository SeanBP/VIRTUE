"""Second stage of the 2026-12-31 upgrade (after upgrade_v4_hud.py): labels and text objects,
the HUD clock, keyframes as functions, tag expressions in tours. Keeps each file's formatting.

Worlds:
  - the clock is a HUD text tagged "Clock": the untagged events entry gets one (files with
    events, unless its show_time is false); an event whose time unit differs, or whose
    show_time is true under a false default, gets its own; an event with show_time false
    (default true) gets "hud_defaults": ["Clock"]; "show_time" dropped everywhere
  - an object's "name_tag": {"text", "position"} -> "text": {"text", "tags", "position"};
    the label's tags: "<tag> label" for each of the object's tags (and its event's, or its
    tagged events entry's) and "Label"
  - type "name_tag" -> "text" (tags gain "<tag> label" and "Label", as labels' do)
  - a defaults entry's "name_tag": {"position"} -> "text": {"position"}
  - keyframes in a field -> the owner's "functions" as "<field>_keys" (per axis
    "<field>_keys_x" etc. in a list); numbered when the name is taken
Tours:
  - objects.show / objects.outline lists -> one expression (" || "), tags escaped;
    empty lists dropped
  - objects.name_tags -> label picks added to show ("X label", "*" -> "Label"); a show
    with "*" / "A/*" leaves out the labels name_tags didn't pick ("&& !Label")
  - camera keyframes -> library.functions "<field>_keys"
  - "event": {"show_time"} dropped (none in shipped tours)

Usage: upgrade_v4_text.py [--write] FILE_OR_DIR...
In code: upgrade_text(text, tour) -> the new text.
"""
import copy, json, os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from upgrade_v4_hud import parse, get, jd, member, files

CLOCK_PLACE = {"anchor": "top_right", "position": [-0.016, -0.024], "size": 0.039}
AXES = {"color": "rgba"}


def unit_label(u):
    u = (u or "").strip() or "ns"
    return "\u00b5s" if u in ("us", "\u03bcs") else u


def clock_item(unit):
    lab = unit_label(unit)
    d = {"type": "text", "tags": "Clock", "text": ("{t:0} ns" if lab == "ns" else "{t:2} " + lab)}
    d.update(CLOCK_PLACE)
    return d


def tags_of(v):
    if isinstance(v, str):
        return [v]
    if isinstance(v, list):
        return [x for x in v if isinstance(x, str)]
    return []


def label_tags(obj_tags):
    return [t + " label" for t in obj_tags] + ["Label"]


def fn_name(sig):
    return sig.split('(')[0].strip()


class Render:
    """Text of a node with changes applied: change(node, ctx) -> (drop set, replace {key: text},
    add [member text], first_of, put) or None for dicts; children rendered by visit."""

    def __init__(self, t):
        self.t = t

    def list_text(self, node, kids):
        t = self.t
        if not node.items or all(k is None for k in kids):
            return None
        out = [t[node.start:node.items[0].start]]
        for i, (it, k) in enumerate(zip(node.items, kids)):
            out.append(k if k is not None else t[it.start:it.end])
            nxt = node.items[i + 1].start if i + 1 < len(node.items) else node.end
            out.append(t[it.end:nxt])
        return ''.join(out)

    def dict_text(self, node, kids, drop=(), replace=None, add=(), first_of=(), put=None):
        t = self.t
        replace = replace or {}
        if not drop and not replace and not add and put is None and all(k is None for k in kids):
            return None
        if not drop and not add and put is None and node.items:
            out = [t[node.start:node.items[0][1]]]
            for i, ((key, ks, v), k) in enumerate(zip(node.items, kids)):
                if key in replace:
                    out.append(member(key, replace[key]))
                else:
                    out.append(t[ks:v.start] + (k if k is not None else t[v.start:v.end]))
                nxt = node.items[i + 1][1] if i + 1 < len(node.items) else node.end
                out.append(t[v.end:nxt])
            return ''.join(out)
        kept = []
        for (key, ks, v), k in zip(node.items, kids):
            if put is not None and key in first_of:
                kept.append(put)
                put = None
                continue
            if key in drop:
                continue
            if key in replace:
                kept.append(member(key, replace[key]))
            else:
                kept.append(t[ks:v.start] + (k if k is not None else t[v.start:v.end]))
        kept += list(add)
        if put is not None:
            kept.append(put)
        if node.items:
            pre = t[node.start + 1:node.items[0][1]]
            post = t[node.items[-1][2].end:node.end - 1]
            sep = t[node.items[0][2].end:node.items[1][1]] if len(node.items) > 1 else '\x02'
        else:
            pre = post = ''
            sep = '\x02'
        if not kept:
            return '{}'
        return '{' + pre + sep.join(kept) + post + '}'


def fix(t, r):
    co = ':' if t.count('":') > 2 * t.count('": ') else ': '
    cm = ',' if t.count('",') + t.count(',"') > 2 * t.count(', "') else ', '
    multi = t.strip().count('\n') > 2
    return r.replace('\x01', co).replace('\x02', cm).replace('\x03', ',\n' if multi else ',').replace('\x04', '\n' if multi else '')


def append_items(t, R, node, items):
    """A list node's text with generated items added at the end."""
    gen = '\x02'.join(jd(x) for x in items)
    if not node.items:
        return '[' + gen + ']'
    last = node.items[-1]
    return t[node.start:last.end] + '\x02' + gen + t[last.end:node.end]


# ---- worlds

class World:
    def __init__(self, t):
        self.t = t
        self.R = Render(t)
        self.notes = set()
        self.lib_fns = set()
        self.event_fns = set()
        self.ctx_tags = []   # (the event's tags, or a tagged events entry's: its objects carry them)

    def taken(self, own):
        return own | self.lib_fns | self.event_fns

    def keys_to_functions(self, node, drop, replace, add, kids):
        """Fields of an object or entry holding keyframes -> its functions."""
        t = self.t
        _, fv = get(node, 'functions')
        own = set(fn_name(k) for k, _, _ in fv.items) if fv is not None and fv.kind == 'dict' else set()
        taken = self.taken(own)
        new_fns = []

        def name(base):
            n, i = base, 2
            while n in taken:
                n, i = base + str(i), i + 1
            taken.add(n)
            return n
        for idx, (k, ks, v) in enumerate(node.items):
            if k in ('functions', 'hud'):
                continue
            if v.kind == 'dict' and get(v, 'keys')[1] is not None:
                n = name(k + '_keys')
                new_fns.append(member(n, t[v.start:v.end]))
                replace[k] = json.dumps(n)
                self.notes.add('keys')
            elif v.kind == 'list' and any(x.kind == 'dict' and get(x, 'keys')[1] is not None for x in v.items):
                axes = AXES.get(k, 'xyz')
                parts = []
                for i, x in enumerate(v.items):
                    if x.kind == 'dict' and get(x, 'keys')[1] is not None:
                        n = name(k + '_keys_' + (axes[i] if i < len(axes) else str(i)))
                        new_fns.append(member(n, t[x.start:x.end]))
                        parts.append(json.dumps(n))
                    else:
                        parts.append(t[x.start:x.end])
                replace[k] = '[' + '\x02'.join(parts) + ']'
                self.notes.add('keys')
        if new_fns:
            if fv is not None and fv.kind == 'dict' and fv.items:
                last = fv.items[-1][2]
                replace['functions'] = t[fv.start:last.end] + '\x02' + '\x02'.join(new_fns) + t[last.end:fv.end]
            else:
                if fv is not None:
                    drop.add('functions')
                add.append(member('functions', '{' + '\x02'.join(new_fns) + '}'))

    def obj(self, node, entry=False):
        """An object (or an object defaults entry): labels, text objects, keys."""
        if node.kind != 'dict':
            return None
        t = self.t
        drop, replace, add = set(), {}, []
        _, tg = get(node, 'tags')
        otags = tags_of(val_or_none(t, tg))
        _, ty = get(node, 'type')
        typ = val_or_none(t, ty)
        if typ == 'name_tag':
            replace['type'] = '"text"'
            if not entry:
                nt = otags + [x for x in label_tags(otags + [c for c in self.ctx_tags if c not in otags]) if x not in otags]
                if tg is None:
                    add.append(member('tags', jd(nt)))
                else:
                    replace['tags'] = jd(nt)
            self.notes.add('text objects')
        _, nv = get(node, 'name_tag')
        if nv is not None:
            nt = val_or_none(t, nv)
            lab = {}
            if isinstance(nt, dict):
                if 'text' in nt and not entry:
                    lab['text'] = nt['text']
                if not entry:
                    lab['tags'] = label_tags(otags + [c for c in self.ctx_tags if c not in otags])
                if 'position' in nt:
                    lab['position'] = nt['position']
            drop.add('name_tag')
            put = member('text', jd(lab))
            self.notes.add('labels')
        else:
            put = None
        self.keys_to_functions(node, drop, replace, add, None)
        kids = [None] * len(node.items)
        # (a collection object's members are other objects: in library.collections)
        return self.R.dict_text(node, kids, drop=drop, replace=replace, add=add, first_of={'name_tag'}, put=put)

    def objects(self, node, entry=False):
        if node is None:
            return None
        if node.kind == 'dict':
            return self.obj(node, entry)
        if node.kind != 'list':
            return None
        return self.R.list_text(node, [self.obj(x, entry) for x in node.items])


def val_or_none(t, node):
    return json.loads(t[node.start:node.end]) if node is not None else None


def migrate_world(t):
    root = parse(t, 0)
    W = World(t)
    R = W.R
    _, lib = get(root, 'library')
    _, events = get(root, 'events')
    has_events = events is not None and events.kind == 'list' and len(events.items) > 0
    if lib is not None:
        _, fv = get(lib, 'functions')
        if fv is not None and fv.kind == 'dict':
            W.lib_fns = set(fn_name(k) for k, _, _ in fv.items)
    # the file's time unit and the untagged events entry
    file_unit = "ns"
    entry = None
    defs = get(lib, 'defaults')[1] if lib is not None else None
    if defs is not None and defs.kind == 'list':
        for e in defs.items:
            if e.kind != 'dict':
                continue
            typ = val_or_none(t, get(e, 'type')[1])
            if typ is None and get(e, 'tags')[1] is None:
                u = val_or_none(t, get(e, 'units')[1])
                if isinstance(u, dict) and isinstance(u.get('time'), str):
                    file_unit = u['time']
            if typ == 'events' and get(e, 'tags')[1] is None and entry is None:
                entry = e
    default_show = True
    if entry is not None:
        st = val_or_none(t, get(entry, 'show_time')[1])
        if st is False:
            default_show = False
    clock_default = has_events and default_show

    # library: defaults entries (events entries: objects, hud, show_time), collections
    lib_kids = None
    if lib is not None and lib.kind == 'dict':
        lib_kids = []
        for k, ks, v in lib.items:
            if k == 'defaults' and v.kind == 'list':
                ek = []
                for e in v.items:
                    if e.kind != 'dict':
                        ek.append(None)
                        continue
                    typ = val_or_none(t, get(e, 'type')[1])
                    if typ == 'events':
                        W.ctx_tags = tags_of(val_or_none(t, get(e, 'tags')[1]))
                        drop, replace, add = set(), {}, []
                        kids = []
                        for kk, kks, vv in e.items:
                            kids.append(W.objects(vv) if kk == 'objects' else None)
                        if get(e, 'show_time')[1] is not None:
                            drop.add('show_time')
                            W.notes.add('show_time')
                        if e is entry and clock_default:
                            _, hv = get(e, 'hud')
                            if hv is not None and hv.kind == 'list':
                                replace['hud'] = append_items(t, R, hv, [clock_item(file_unit)])
                            else:
                                add.append(member('hud', jd([clock_item(file_unit)])))
                            W.notes.add('clock')
                        W.ctx_tags = []
                        ek.append(R.dict_text(e, kids, drop=drop, replace=replace, add=add))
                    else:
                        ek.append(W.obj(e, entry=True))
                lib_kids.append(R.list_text(v, ek))
            elif k == 'collections' and v.kind == 'dict':
                ck = [W.objects(cv) for _, _, cv in v.items]
                lib_kids.append(R.dict_text(v, ck))
            else:
                lib_kids.append(None)
    new_entry_needed = clock_default and entry is None

    # events
    ev_kids = None
    if has_events:
        ev_kids = []
        for e in events.items:
            if e.kind != 'dict':
                ev_kids.append(None)
                continue
            _, efv = get(e, 'functions')
            W.event_fns = set(fn_name(k) for k, _, _ in efv.items) if efv is not None and efv.kind == 'dict' else set()
            W.ctx_tags = tags_of(val_or_none(t, get(e, 'tags')[1]))
            drop, replace, add = set(), {}, []
            kids = [W.objects(vv) if kk == 'objects' else None for kk, _, vv in e.items]
            W.ctx_tags = []
            st = val_or_none(t, get(e, 'show_time')[1])
            if st is not None:
                drop.add('show_time')
                W.notes.add('show_time')
            show = default_show if st is None else bool(st)
            u = val_or_none(t, get(e, 'units')[1])
            unit = u['time'] if isinstance(u, dict) and isinstance(u.get('time'), str) else file_unit
            is_ref = get(e, 'event')[1] is not None
            if show and (not default_show or (unit_label(unit) != unit_label(file_unit) and not is_ref)):
                _, hv = get(e, 'hud')
                if hv is not None and hv.kind == 'list':
                    replace['hud'] = append_items(t, R, hv, [clock_item(unit)])
                else:
                    add.append(member('hud', jd([clock_item(unit)])))
                W.notes.add('event clock')
            if not show and default_show and has_events:
                _, hd = get(e, 'hud_defaults')
                if hd is None:
                    add.append(member('hud_defaults', jd(["Clock"])))
                elif hd.kind == 'list':
                    replace['hud_defaults'] = append_items(t, R, hd, ["Clock"])
                W.notes.add('clock off')
            ev_kids.append(R.dict_text(e, kids, drop=drop, replace=replace, add=add))
        W.event_fns = set()

    # assemble
    kids = []
    for k, ks, v in root.items:
        if k == 'library' and lib_kids is not None:
            lt = R.dict_text(lib, lib_kids)
            if new_entry_needed:
                lt = add_events_entry(t, lib, lt, defs, file_unit)
            kids.append(lt)
        elif k == 'events' and ev_kids is not None:
            kids.append(R.list_text(events, ev_kids))
        else:
            kids.append(None)
    out = R.dict_text(root, kids)
    if new_entry_needed and lib is None:
        # (no library: one made after the header)
        hk, hv = get(root, 'header')
        base = out if out is not None else t
        # re-parse is simplest: insert after the header member
        r2 = parse(base, 0)
        _, hv2 = get(r2, 'header')
        ins = '\x03' + member('library', '{' + member('defaults', '[' + jd({"type": "events", "hud": [clock_item(file_unit)]}) + ']') + '}')
        out = base[:hv2.end] + ins + base[hv2.end:]
        W.notes.add('clock')
    elif new_entry_needed:
        W.notes.add('clock')
    if out is None:
        return t, []
    return fix(t, out), sorted(W.notes)


def add_events_entry(t, lib, lt, defs, unit):
    """The library's text (lt, rendered) with an untagged events entry holding the clock."""
    entry = jd({"type": "events", "hud": [clock_item(unit)]})
    r = parse(lt if lt is not None else t[lib.start:lib.end], 0)
    src = lt if lt is not None else t[lib.start:lib.end]
    _, d = get(r, 'defaults')
    if d is not None and d.kind == 'list':
        if d.items:
            last = d.items[-1]
            return src[:last.end] + '\x02' + entry + src[last.end:]
        return src[:d.start + 1] + entry + src[d.start + 1:]
    if r.items:
        last_end = r.items[-1][2].end
        return src[:last_end] + '\x02' + member('defaults', '[' + entry + ']') + src[last_end:]
    return '{' + member('defaults', '[' + entry + ']') + '}'




# ---- tours

SPECIAL = '&|!()'


def esc(atom):
    out = []
    for c in atom:
        out.append('//' + c if c in SPECIAL else c)
    return ''.join(out)


def is_wild(r):
    return r == '*' or r.endswith('/*')


def label_ref(r):
    if r == '*':
        return 'Label'
    if r.endswith('/*'):
        return r[:-1] + 'Label'
    return r + ' label'


def tour_expr(show, name_tags):
    show = [r for r in (show or []) if isinstance(r, str) and r.strip()]
    picks = [label_ref(r.strip()) for r in (name_tags or []) if isinstance(r, str) and r.strip()]
    if not show and not picks:
        return None
    s = ' || '.join(esc(r.strip()) for r in show)
    wild = [label_ref(r.strip()) for r in show if is_wild(r.strip())]
    if wild:
        s = ('(' + s + ')' if len(show) > 1 else s) + ''.join(' && !' + esc(w) for w in wild)
    if picks:
        p = ' || '.join(esc(x) for x in picks)
        s = (s + ' || ' + p) if s else p
    return s


def migrate_tour(t):
    root = parse(t, 0)
    R = Render(t)
    notes = set()
    _, lib = get(root, 'library')
    lib_fn_names = set()
    if lib is not None:
        _, fv = get(lib, 'functions')
        if fv is not None and fv.kind == 'dict':
            lib_fn_names = set(fn_name(k) for k, _, _ in fv.items)
    new_fns = []

    def fname(base):
        n, i = base, 2
        while n in lib_fn_names:
            n, i = base + str(i), i + 1
        lib_fn_names.add(n)
        return n

    def objects_text(o, scene=True):
        """A scene's (or defaults entry's) objects dict -> its new text, or '' to drop it."""
        d = json.loads(t[o.start:o.end])
        if 'name_tags' in d:
            notes.add('name_tags')
        show = d.get('show') if isinstance(d.get('show'), list) else None
        outline = d.get('outline') if isinstance(d.get('outline'), list) else None
        new = {}
        se = tour_expr(show, d.get('name_tags'))
        if se is not None:
            new['show'] = se
        elif isinstance(d.get('show'), str):
            new['show'] = d['show']
        oe = tour_expr(outline, None)
        if oe is not None:
            new['outline'] = oe
        elif isinstance(d.get('outline'), str):
            new['outline'] = d['outline']
        if new == d:
            return None
        notes.add('expressions')
        return jd(new) if new else ''

    def scene(s, entry=False):
        if s.kind != 'dict':
            return None
        drop, replace, add = set(), {}, []
        _, o = get(s, 'objects')
        if o is not None and o.kind == 'dict':
            ot = objects_text(o)
            if ot == '':
                drop.add('objects')
            elif ot is not None:
                replace['objects'] = ot
        _, ev = get(s, 'event')
        if ev is not None and ev.kind == 'dict' and get(ev, 'show_time')[1] is not None:
            replace['event'] = R.dict_text(ev, [None] * len(ev.items), drop={'show_time'})
            notes.add('show_time')
        _, cam = get(s, 'camera')
        if cam is not None and cam.kind == 'dict':
            crep = {}
            for k, ks, v in cam.items:
                if k in ('position', 'focus') and v.kind == 'dict' and get(v, 'keys')[1] is not None:
                    n = fname(k + '_keys')
                    new_fns.append(member(n, t[v.start:v.end]))
                    crep[k] = json.dumps(n)
                elif k in ('position', 'focus') and v.kind == 'list' and any(x.kind == 'dict' for x in v.items):
                    parts = []
                    for i, x in enumerate(v.items):
                        if x.kind == 'dict':
                            n = fname(k + '_keys_' + 'xyz'[i])
                            new_fns.append(member(n, t[x.start:x.end]))
                            parts.append(json.dumps(n))
                        else:
                            parts.append(t[x.start:x.end])
                    crep[k] = '[' + '\x02'.join(parts) + ']'
            if crep:
                replace['camera'] = R.dict_text(cam, [None] * len(cam.items), replace=crep)
                notes.add('camera keys')
        return R.dict_text(s, [None] * len(s.items), drop=drop, replace=replace, add=add)

    kids = []
    for k, ks, v in root.items:
        if k == 'scenes' and v.kind == 'list':
            kids.append(R.list_text(v, [scene(x) for x in v.items]))
        elif k == 'library' and v.kind == 'dict':
            lk = []
            for lk_k, _, lv in v.items:
                if lk_k == 'defaults' and lv.kind == 'list':
                    lk.append(R.list_text(lv, [scene(x, True) for x in lv.items]))
                else:
                    lk.append(None)
            kids.append(('lib', lk))
        else:
            kids.append(None)
    # library text after scenes (camera functions known)
    final = []
    for (k, ks, v), kid in zip(root.items, kids):
        if isinstance(kid, tuple):
            lt = R.dict_text(v, kid[1])
            if new_fns:
                src = lt if lt is not None else t[v.start:v.end]
                r = parse(src, 0)
                _, fv = get(r, 'functions')
                if fv is not None and fv.kind == 'dict' and fv.items:
                    last = fv.items[-1][2]
                    src = src[:last.end] + '\x02' + '\x02'.join(new_fns) + src[last.end:]
                elif fv is not None:
                    src = src[:fv.start] + '{' + '\x02'.join(new_fns) + '}' + src[fv.end:]
                else:
                    src = '{' + member('functions', '{' + '\x02'.join(new_fns) + '}') + ('\x02' + src[1:] if len(r.items) else '}')
                lt = src
            final.append(lt)
        else:
            final.append(kid)
    if new_fns and lib is None:
        raise ValueError('camera keys but no library (not expected)')
    out = R.dict_text(root, final)
    if out is None:
        return t, []
    return fix(t, out), sorted(notes)


def check(before, after, p):
    """A light semantic check: no keys left in fields, no name_tag/show_time left."""
    bad = []

    def walk(v, path):
        if isinstance(v, dict):
            for k, x in v.items():
                if k in ('name_tag', 'show_time', 'name_tags'):
                    bad.append(path + '.' + k)
                if k == 'type' and x == 'name_tag':
                    bad.append(path + '.type')
                if k != 'functions' and isinstance(x, dict) and 'keys' in x:
                    bad.append(path + '.' + k + ' keys')
                if k != 'functions' and isinstance(x, list) and any(isinstance(y, dict) and 'keys' in y for y in x):
                    bad.append(path + '.' + k + ' axis keys')
                if k != 'functions':
                    walk(x, path + '.' + k)
        elif isinstance(v, list):
            for i, x in enumerate(v):
                walk(x, path + '[%d]' % i)
    walk(after, '')
    if p.endswith('.vtour.json'):
        for i, s in enumerate(after.get('scenes') or []):
            for k, x in (s.get('objects') or {}).items():
                if isinstance(x, list):
                    bad.append('scene %d objects.%s list' % (i, k))
    return bad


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
        try:
            after = json.loads(new)
        except Exception as e:
            raise SystemExit('BAD JSON ' + p + ' ' + str(e))
        bad = check(before, after, p)
        if bad:
            raise SystemExit('LEFT ' + p + ' ' + ', '.join(bad[:5]))
        changed += 1
        print(p, '|', ' '.join(notes))
        if write:
            open(p, 'wb').write((b'\xef\xbb\xbf' if bom else b'') + new.encode('utf-8'))
    print('files changed:', changed, '(written)' if write else '(dry run)')


if __name__ == '__main__':
    main()
