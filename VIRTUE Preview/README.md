# VIRTUE Preview

A very small command-line version of VIRTUE Lite. It reads VIRTUE model, event and tour JSON files and saves an image of each tour scene, drawn the way VIRTUE Lite draws it. You don't need Unity or a VIRTUE build, so it's handy for checking new files or making figures. It needs Python 3 with numpy and matplotlib (Pillow, which matplotlib already installs, writes the raster formats).

```
python3 virtue_preview.py [--model MODEL.json] [--events EVENTS.json] [--tour TOUR.json] [options]
```

| Given | Result |
|---|---|
| `--tour` | One image per scene, named `scene_NN_<title>`. Each image uses the scene's camera (perspective or orthographic), shows the model components it lists with their `lines_active` outlines, plays its event, and has its title/body text box. |
| no `--tour` | One image from VIRTUE's default camera (at x = 10 m, looking at the origin), with every component shown and event `--event` (default 0). |
| no `--model` / no `--events` | No detector / no event is drawn. Add `--tour-files` to load the files the tour header names instead, as VIRTUE does. Those files are looked for next to the tour, in `../Models` and `../Events` (the StreamingAssets layout) and in the current folder. |

Options

- `-o DIR`: output folder (default `./virtue_preview`)
- `--format png|jpg|tif|webp|bmp|pdf|svg|eps`: output format (default `png`; pdf/svg/eps are vector)
- `--aspect 16:9`: screen aspect ratio, as `W:H` or a number. The field of view stays 60° vertical, as in Unity.
- `--width 1920`: image width in pixels
- `--scenes 0,3,5-8`: render only these tour scenes
- `--event N`: the event shown when there is no tour
- `--time NS`: show events as they stand NS ns after the collision. By default they are shown fully played; negative times show the incoming beam particles.
- `--labels`: name tags (VIRTUE's *Show Nametags*)
- `--wireframe`: outlines of every part, used when there is no tour (VIRTUE's *Show Wireframe*)
- `--no-text`: leave out the tour text box
- `--ssaa 2`: supersampling for raster images

Examples

```
python3 virtue_preview.py --model ePIC.json --events "ePIC Events.json" --event 3
python3 virtue_preview.py --tour "Tours/EIC Tour.json" --tour-files -o eic --aspect 4:3 --format jpg
python3 virtue_preview.py --tour T.json --model M.json --scenes 0,4-6 --width 1280 --labels
```

## How it matches VIRTUE

The rules below come from `VIRTUE Scripts/com.quantanaut.virtue.core` and `VIRTUE_Lite`, and from the Lite scene.

- **Geometry.** Blocks, toroids, hexahedra and spheroids are built from the same vertices and triangles, in the same order, as `ModelGeometry.cs`, so toroids keep their bore open. Hits, blocks, hexahedra, clusters, jets and helical tracks follow `EventGeometry.cs`. Units, the header `scale` and the mirrored x axis are handled as in the loaders.
- **Draw order.** Every surface is see-through: the Transparent/Diffuse shader writes no depth and culls back faces. What you see therefore depends only on the order things are drawn in:
  - Model component *k* (in `index` order) gets render queue `count − k`, clamped to 1..2999. Earlier components are drawn later, so they appear on top.
  - Parts that share a queue are sorted back to front above queue 2500 and front to back at or below it, as Unity does.
  - Inside a part, triangles are drawn in mesh order.
  - Highlighted outlines and name tags come next (queue 3000), then the event (queue 3500, sorted back to front).
- **Lighting.** The scene has a flat white ambient light and two directional lights. VIRTUE's model meshes have no normals, so they show their plain colour. Event spheres, cubes and cones, and model spheroids, are lit.
- **Camera.** 60° vertical field of view, clip planes at 0.05 m and 2500 m, and a black background. For a scene with `"projection": "orthographic"` (or `"ortho"`) in `camera_settings`, the orthographic half-height is `max(|position − focus|, 0.2) / 3`, as in `TourData.cs`.
- **Tour text.** The translucent box at the bottom left holds the title (bold, 16) and the body (14). It is laid out like the Lite UI, on an 800×600 reference canvas scaled to fit. Text wraps and is cut off where VIRTUE cuts it. Rich-text tags are removed. A scene with no title and no body has no box.

It is a 2-D painter's-algorithm approximation, not Unity, so small differences in antialiasing, sphere shading, name-tag text size and font metrics are expected.
