# VIRTUE Preview

A very small command-line version of VIRTUE. It reads VIRTUE model, event and tour JSON files in format 4.0.0 (the only format VIRTUE reads) and saves an image of each tour scene, drawn the way VIRTUE draws it. You don't need Unity or a VIRTUE build, so it's handy for checking new files or making figures. It needs Python 3 with numpy and matplotlib (Pillow, which matplotlib already installs, writes the raster formats).

```
python3 virtue_preview.py --tour TOUR.json [options]
python3 virtue_preview.py [--model MODEL.json] [--events EVENTS.json] [options]
```

| Given | Result |
|---|---|
| `--tour` | One image per scene, named `scene_NN_<title>`. As in VIRTUE, the tour brings its own model and events: the files its header names (`model_file`, `event_file`), looked for next to the tour, in `../Models` and `../Events` (the StreamingAssets layout) and in the current folder. Each image uses the scene's camera (perspective or orthographic), shows the model components it lists with their `lines_active` outlines, plays its event, and has its title/body text box. `--model`/`--events` can't be combined with `--tour`. |
| `--model` and/or `--events` (no tour) | One image from VIRTUE's default camera (at x = 10 m, looking at the origin), with every component shown and event `--event` (default 0). A file that isn't given isn't drawn: no `--model`, no detector; no `--events`, no event. |

Options

- `-o DIR`: output folder (default `./virtue_preview`)
- `--format png|jpg|tif|webp|bmp|pdf|svg|eps`: output format (default `png`; pdf/svg/eps are vector)
- `--aspect 16:9`: screen aspect ratio, as `W:H` or a number. The field of view stays 60° vertical, as in Unity.
- `--width 1920`: image width in pixels
- `--scenes 0,3,5-8`: render only these tour scenes
- `--event N`: the event shown when there is no tour (default 0)
- `--time T`: show events as they stand T after the collision (negative: before it), in the event file's `units.time` (ns unless its header says otherwise). An object with one `time` is drawn once that time has come; one with `[start, end]` only while T is inside that range. Tracks are drawn as far as they have grown, and particles (header and per-event) at their path or helix position. Without `--time` the event is shown fully played, like VIRTUE's "Load Event": every object with a single time and every whole track; objects with a time range, and particles, are not drawn.
- `--labels`: name tags (VIRTUE's *Show Nametags*)
- `--wireframe`: outlines of every part, used when there is no tour (VIRTUE's *Show Wireframe*)
- `--no-text`: leave out the tour text box
- `--ssaa 2`: supersampling for raster images

Examples

```
python3 virtue_preview.py --tour "StreamingAssets/Tours/EIC Tour.json" -o eic --aspect 4:3 --format jpg
python3 virtue_preview.py --tour T.json --scenes 0,4-6 --width 1280 --labels
python3 virtue_preview.py --model ePIC.json --events "ePIC Events.json" --event 3
```
