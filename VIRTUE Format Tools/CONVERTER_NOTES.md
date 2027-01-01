# 4.0.0 converter: concrete decisions

Working notes for `convert_v4.py` and the new loader. The agreed spec
(consolidated proposal, 2026-12-23) is the authority; this file pins down
what it leaves open, and how each old construct maps exactly.

## Files and includes
- Model `X.json` -> `X Model.vscene.json` when an events file pairs with it
  (then `"hidden": true`), else `X.vscene.json`. Events `Y.json` -> `Y.vscene.json`.
  Tours -> `.vtour.json`. Subject folders: the Models/Events/Tours level is dropped.
- An events file includes its model: `{"file": "<rel>", "as": "<alias>"}`.
  Alias: the model's title (or file stem), with `/` replaced by `-`. Celestial Sphere is `"sky"`.
  Empty Model / Empty Events are dropped; no include is made for them.
- An include may carry `position`, `rotation` (the object convention) and a uniform `scale`.
  These compose down the chain. The same file included twice is read once and drawn once per include.
- Old event defaults units (mm, ns, GeV, deg) are written explicitly.
- Tour references: `/` separates aliases (`"LHC tour/CMS/CMS: Pixel Detector"`). A slash in a
  label or name is written `//` there (`"LHC tour/mini_open/TT2//TT10"` is group "TT2/TT10");
  references are read left to right, so `//` is always a literal slash. Labels and names keep
  their slashes in scene files; they can't start or end with one (a load error).
- `"alias/*"` is everything the alias brings, its own includes too. `"alias/12"` is the
  included file's object 12 (its position in `objects`).

## Formulas
- Rewritten token by token: `^` -> `**`, `pi` -> `PI`, `e` -> `E`, `c` -> `C`,
  `ln(` -> `log(`, `arcsin(`.. -> `asin(`.., `arctan2(` -> `atan2(`, `power(` -> `pow(`,
  `absolute(` -> `abs(`.
- A param whose name is an alias or a reserved name (`s`, `time`, `C`, `t`, a Math name) is renamed `p_<name>`.
- Precedence is unchanged (power binds tighter than unary minus, right side unary), so the new parser keeps the old grammar.
- `C` is the speed of light in the object's file length per time unit (old `c`).

## Tags (was group)
- Objects carry `"tags"`: one label or a list (an object can have several). The old
  `group` becomes a one-tag `tags`. Tours pick parts by any of their tags ("alias/tag").
- A defaults entry's `"tags"` is one tag; it applies to objects that carry it.
- convert_v4, compact_v4 and tour_includes still work in `group`; `tags_v4.py` renames
  it as the last step (only the key's text changes; each file is checked before it's written).
- A file that still says `group` fails to load with "\"group\" is now \"tags\"".

## The format as revised 2026-12-28 (upgrade_v4.py, the very last step)
- After `tags_v4.py`, `upgrade_v4.py <root>` rewrites every world and tour into the
  revised 4.0.0 form (rules in `vworld_upgrade.py`, the same as the batch converter
  that rewrote the shipped files):
  - header `units`/`scale` go to the `library.defaults` entry with no `type` or `tags`;
  - `params` merge into `functions`;
  - rotation about z is negated;
  - `name`/`name_position` become `name_tag` {text, position};
  - `field`/`interp`/`text`/`file` are dropped from objects;
  - `^` becomes `**`;
  - a `C` function is added wherever formulas use C;
  - tours: header `units` go to the untagged defaults entry.
- Run it once per tree: on files already revised, it would turn rotations about z back.
- Generators that write 4.0.0 themselves call `vworld_upgrade.upgrade_world` before they
  write; copies of `vworld_upgrade.py` sit in the Astrophysics and Biochemistry event
  tools folders. Keep the copies alike.

## Model objects and event objects (new loader)
- Anything that depends on time (a `time` field, keyframes, or `t` / `time[..]` in a
  formula after functions are written out) is an event object, wherever it is written;
  anything else is a model object.
- A still object inside an event (or in `{"type":"events","objects"}`) is a model part
  shown while that event is selected (core `EventModel`): it stays after Clear Event, and
  Hide Model, Wireframe, Expand, name tags and the cut act on it. It isn't faded by tours yet.
- A moving top-level object (its own file's or an included file's) is shown with every
  event. A file with moving top-level objects and no events gets one unnamed event, which
  plays on open (give it `{"type":"events"}` playback: the app's default loop length
  suits detectors).
- One scene at a time (Lite, Mobile): the File menu opens a file and its includes,
  replacing what was open. There is no model_file/event_file link: the app's two loaders
  read the same file, one for its static objects (ToOldModel; header.scene_moving asks
  for the other) and one for its animated objects (ToOldEvents). One title: the file's
  header title.
- Not yet: moving objects in an include that is moved, turned, rescaled or in other
  units stop the load with a message (Sean 2026-12-24: later, by placing their evaluated
  results, not by rewriting formulas).

## Precedence (new loader, matches old)
For each field: own (an instance's fields beat its members') > collection member >
type+tag > tag > type defaults (among equals, the object's first listed tag first).
Params merge name by name at every level.
Old: instance > member > group (models only) > type > built-in.
Old built-ins are written into the converted type defaults, so the new built-ins never apply to converted files.
Where two old kinds share a new type in one file (hits+particles -> spheroid; blocks, clusters
and hexahedrons -> hexahedron; tracks+lines -> curve; model block+hexahedron -> hexahedron),
fields whose defaults differ are written onto that kind's objects.
`verify` re-resolves every leaf both ways and fails on any difference.

## Shapes
- Box collection `box`, a hexahedron from params `sx, sy, sz`, centered.
  File-frame vertices (x mirrored from MakeBlock's Unity corners):
  (+,-,-) (-,-,-) (-,+,-) (+,+,-) then the same with +z, each `/2`.
  Old block -> `{"collection": "box", "params": {"sx","sy","sz"}}` (its outline edge order matches MakeBlock's).
- Collection `bar`: the same box from z = 0 to sz. A cluster becomes `bar` with
  sx = sy = granularity and sz = length, at its position, with rotation
  [-asin(py/|p|), atan2(px, pz), 0] (LookRotation of the radial direction; x mirror folded in).
- Jet -> tube, sides 20, profile [[0,0],[L, L*tan(R/2)],[L,0]], rotation
  [-asin(dy), atan2(dx, dz), 0] with d = (sin th cos ph, sin th sin ph, cos th).
- Toroid -> tube with a 4-point profile:
  [[-lo/2, ro1], [lo/2, ro2], [li/2+off, ri2], [-li/2+off, ri1]].
  -1 radii and lengths are resolved as the old code did: left[0] == -1 takes right; else right[0] == -1 takes left.
  The same rule applies to length. Facet turn: old Unity facet angles are 360i/n + T,
  with T = 90 + 360//(2n) for even n (integer division) and 90 for odd n.
  New tubes put facets at 360k/n in the file frame, so rotation z gets T - 180, reduced mod 360/n.
- Helix (tracks, particles): params x0,y0,z0 (vertex), ux,uy,uz (momentum direction, file frame),
  k = B*2.998e8*qOverP/eScale*metresPerUnit (0 = straight). Library params bx,by,bz come from
  the field direction (file frame = (-dx, dy, dz) normalized, because the old code used it
  unmirrored), and smax = 1e30. Functions:
  hd() = min(C*(t-time[0]), smax); hp() = ux*bx+uy*by+uz*bz;
  h{x,y,z}() = x0 + hp()*hd()*bx + sin(k*hd())/k*(ux-hp()*bx) + (1-cos(k*hd()))/k*(b x u)_x.
  Straight: x0+ux*hd().
- A helix track's boundary sets smax to the end of the last piece the old loop drew
  (its pieces: `segment` long, else 0.05 time units, the old default segment time).
  A path track's boundary replaces t with min(t, tcut), where tcut is the last sample inside.
  Track times stay as written.
- A helix particle's boundary ends its time at the exit time the old ClipToBoundary found.
- Event line -> curve with position x0+s*(x1-x0) and segment = its length.
  A moving line uses its ends' formulas in t.

## Trails (new loader)
Pieces: without `segment`, 200 pieces over the time the curve moves (from its
first sampled move to where it stops for good, e.g. at a boundary cut; its
whole time if it never stops). With `segment`, the time step is segment / v,
where v is the mean speed over the sampled intervals that move (256 samples).
The cap is 20000 pieces over the moving time. Zero-length pieces are skipped,
and nothing is sampled after the curve stops.
(First written as "(t1-t0)/200": a track with time [0, 1000] that stops at the
detector edge after a few ns then got two pieces while moving.)

## Events
- info_text -> text.body. energy_scale -> color_bar.range.
- A header color_bar containing log or lin -> `{"type":"events","color_bar":{"show":true,"scale":...}}`.
- playback -> fields on `{"type":"events"}` (header) or on the event.
- Header object lists -> `{"type":"events","objects":[...]}`.
- Events referenced by tours are named "Event <n>" (1-based).
- Unread informational fields (source, shifted_by, generated, fit, repeat, spills) are kept as is.

## Keyframes (new loader)
`"position": {"keys": [[t,x,y,z], ...], "interp": "spline" | "linear"}`.
- "spline" is the default: Catmull-Rom (cubic Hermite) through the keys.
  It isn't called "smooth", so it isn't confused with smoothstep().
- The same form works for any time-varying value, including color.
- Keys add to formulas; they don't replace them.
- An object isn't shown outside its key range. Trails follow the interpolated path.
- Evaluation uses a binary search or a cached cursor.

## Compaction (compact_v4.py, after conversion)
- **Rounding:**
  - lengths to 1e-4 m or 5 significant digits, whichever is finer;
  - times to 7 significant digits, because a time error moves a track by C*dt;
  - everything else to 5 significant digits.
- **Instancing:** identical repeated objects (ignoring place, name, group, draw_order and time) become a collection and its instances.
- **Hoisting:** a type's most common value goes into the defaults wherever that saves space; objects that differ say so themselves.
- **Dropping:** a field equal to what the object would get without it is removed.
- **Check:** every object is resolved under the new rules before and after the last three passes, and the file is only written if all of them match.
- **Output:** compact JSON, one object per line.

## Untrusted files (loader hardening, to do)
Every scene and tour file is untrusted input. Formulas are already safe: PathExpression is
VIRTUE's own parser with a fixed function list, never a script engine. Still to do, each
with a hostile fixture that must fail with a message (no hang, no crash):
- Includes resolve to full paths inside their own place (StreamingAssets or the data
  folder); `..` past the root, drive letters, UNC paths and links outside are rejected
  before anything is opened.
- Caps: total objects after collections and includes, formula length after function
  inlining (a function calling itself twice per level), include count, keys per object,
  `sides`, file size, JSON nesting depth (MiniJson recursion).
- Numbers: NaN/Infinity and absurd sizes rejected or clamped at load.
- Names, labels and tour text shown without rich-text tags (TextMeshPro `<size>`, `<link>`...).
- Writes (camera editor, Mobile Add File) only inside the data folder.

## Intended differences (to list in reports)
- Helix tracks end at their end time. The old loop could draw up to one more piece past it.
- Trail piece ends can shift slightly, where the old sampled length differs.
- Lighting and normals (unlit shader), per spec.
- Still objects inside events (Solar System orbits, Mysterium edges, Sarcomere, Cross-bridge,
  the first object of most Example Events events) are model parts: they stay after Clear
  Event and go with Hide Model.

## The format as revised 2026-12-31 (upgrade_v4_hud.py, upgrade_v4_text.py)
- `upgrade_v4.py` (through `vworld_upgrade.upgrade_world` / `upgrade_tour`) applies both stages after
  the 2026-12-28 rules, so the pipeline's output is the current form. Generators get them the same way.
- Files already in the 2026-12-28 form (the shipped files) take the two stages directly, in order;
  both keep each file's formatting (dry run by default, `--write` to save):
  `python upgrade_v4_hud.py --write <root>` then `python upgrade_v4_text.py --write <root>`.
- `upgrade_v4_hud.py`: objects only in events (top-level objects go to the untagged `{"type": "events"}`
  entry); header titles and event text become HUD texts tagged "Title"/"Text"; the color bar becomes an
  image tagged "Color bar" with "Color bar labels" texts; event names go to "info"; no energy unit.
  Tours: the header title goes to the untagged defaults entry's text, with `"event": {"hud": false}`.
- `upgrade_v4_text.py`: the clock is a HUD text tagged "Clock" (show_time dropped; an event with
  show_time false gets `"hud_defaults": ["Clock"]`); `name_tag` becomes the object's `"text"` label, with
  tags "<tag> label" for each object tag (and its event's) plus "Label"; type `name_tag` becomes `text`;
  keyframes in a field move to the owner's functions as "<field>_keys"; tour show/outline lists become
  one tag expression, and name_tags become label picks in show. Tour camera keyframes go to
  library.functions.
- `check_v4.py` checks the current form.
## Tours merged into worlds (2026-12-31)
- `upgrade_v4_names.py [--write] <root>`: NAME.vworld.json -> NAME.virtue.json; keys "events" -> "scenes",
  "event" -> "scene", "type": "events" -> "scenes"; include "file" paths renamed too.
- `tour_to_world.py [--write] [--keep-old-include] <tour or folder>`: NAME.vtour.json -> NAME.virtue.json,
  a world file including the tour's world without "as". Each tour scene becomes a reference
  (`"scene": "<tag>"`, the world scene its show/outline picked) or, picking none, a scene of its own
  with no objects. show -> `"override": [{"hidden": true}, {"tags": SHOW, "hidden": false}]`; outline ->
  `{"tags": OUTLINE, "outline": true}`; the tour's alias prefix comes off every tag. text -> HUD texts
  "Title"/"Text" at the bottom left, where the tour text box was (Text at the bottom, wrapping at width 0.8;
  Title stacked above it), always written: a scene the tour gives no text has both
  blank, so a world scene's own title and text never show in the tour; `event.hud` false -> `"hud_defaults": false` (and the
  referenced scene's own HUD items blanked), a tag list -> `"hud_defaults": [tags]`; autoplay_seconds ->
  time_after = seconds x speed; wait/loop dropped. Cameras go from the tour's length unit into the
  world's (its unit times its scale) and transition times into seconds; formula cameras are kept and
  warned about. Tour library.defaults are resolved per scene; library functions/params are kept.
- Transitions: every converted scene gets `"transition": {}` (the tour fade and camera move), as the
  arrived-at scene decides how it is reached (none: an instant switch, as events). An old transition scene
  (time, keys or formulas of t, or a key function) becomes the next stop's `"transition": {"camera": ...}`,
  rescaled, with a warning. A scene "camera" is a fixed view only.
- Bubbles: every text is in a bubble unless `"bubble": false` (HUD texts and image items, labels, text
  objects); the converter writes none (bubbles on).

## The refined format (2027-01-01, refine_v4.py)

`refine_v4.py ROOT` lists what it would change; `--out DIR` writes converted copies; `--write` converts in
place; `--reach M` sets the standard move's reach in meters (30; VR 50). Files already in the refined layout
are left as they are. Names and extensions stay.

- library.defaults -> top-level `defaults`; the units/scale entry joins the scenes entry (`"type": "scenes"`,
  or `"events"` in a .vworld.json).
- library.collections -> library.types (`{"fields"?, "objects"}`); a use's `collection` -> `type`. A use can
  hand its members only color, time, glow, accept_light and draw_order, so a shape field that uses give
  (size) becomes a field of the type: every member gets `"size": "size"`, the field's default is what the
  member had (null when every use gives it). The app keeps such a type as one shared collection; anything
  more involved is expanded use by use, which is slow for tens of thousands of uses. A use that gives what
  its chain also gives (or a second label) is written out as the merged object.
- An object's `functions` -> `library.functions`; a label (`text` as an object) -> a text child with
  `"line": true`; an image's `items` -> `objects`.
- Scenes: time_before/time_after/speed -> `clock` (start = -time_before; a reference writes its start even
  when 0); `hud` and `objects` -> `objects` (screen objects have an anchor; an empty text without one gets
  "center"); `hud_defaults` false is dropped, a tag list becomes empty texts with those tags.
- `override` -> `show`: the unhidden tags; label tags are left out unless forced (`"show": true`), since a
  show forces the labels it picks and the rest follow Show Text; outlined tags are added after
  `(T) && !**/Wireframe`; then the scene's own screen tags (`Title || Text`).
- Edges (Sean): parts some tour scene outlines get `"wireframe": 1` through a defaults entry in their world
  file; a world whose includes have such parts gets `"show": "**/* && !**/Wireframe"` in its scenes entry,
  which the app reads as "no edges" without making the file play as a tour.
- `"transition": {}` -> the standard move in the scenes entry (`move_time(reach)` and `go(a, b)` from the
  shapes file, reach = meters / (unit x scale)); a scene without a transition in such a file gets an empty
  one in its camera. `{"seconds"}` and `{"camera"}` transitions are carried over.
- Checked by translating each original and its converted copy in the app's loader (Editor
  `VirtueCore.Editor.FormatCheck.Run`) and comparing the results as data, formulas by value.
