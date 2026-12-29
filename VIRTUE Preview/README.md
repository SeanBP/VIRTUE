# VIRTUE Preview

A very small command-line version of VIRTUE Lite. It reads VIRTUE worlds (`.vworld.json`) and tours (`.vtour.json`) in format 4.0.0, the only format VIRTUE reads, and saves images drawn the way VIRTUE Lite draws them. You don't need Unity or a VIRTUE build, so it's handy for checking new files or making figures. It needs Python 3 with numpy and matplotlib (Pillow, which matplotlib already installs, writes the raster formats). Keep `vformat.py` next to `virtue_preview.py`: it translates worlds and tours exactly as VIRTUE does, includes and all.

```
python3 virtue_preview.py --tour TOUR.vtour.json [options]
python3 virtue_preview.py --world WORLD.vworld.json [options]
python3 virtue_preview.py [--model WORLD.vworld.json] [--events WORLD.vworld.json] [options]
```

| Given | Result |
|---|---|
| `--tour` | One image per scene, named `scene_NN_<title>`. As in VIRTUE, the tour shows the world it includes. Each image uses the scene's camera (perspective or orthographic), shows the static objects the scene lists with their outlines, plays its event, and has its title/body text box. `--world`/`--model`/`--events` can't be combined with `--tour`. |
| `--world` (no tour) | One image from VIRTUE's default camera (at x = 10 m, looking at the origin), with every static object shown, event `--event` (default 0), and Lite's on-screen labels: the title and the event's text at the top left, the clock at the top right (with `--time`), and the color bar with its energy range when the world has one. |
| `--model` and/or `--events` (no tour) | The same view, drawing only a file's static objects (`--model`) or only its animated objects (`--events`). |

Options

- `-o DIR`: output folder (default `./virtue_preview`)
- `--format png|jpg|tif|webp|bmp|pdf|svg|eps`: output format (default `png`; pdf/svg/eps are vector)
- `--aspect 16:9`: screen aspect ratio, as `W:H` or a number. The field of view stays 60° vertical, as in Unity.
- `--width 1920`: image width in pixels
- `--scenes 0,3,5-8`: render only these tour scenes
- `--event N`: the event shown when there is no tour (default 0)
- `--time T`: show events as they stand at time T (negative: before the collision), in the world's time unit (ns unless it says otherwise). An object with one `time` is drawn once that time has come; one with `[start, end]` only while T is inside that range. Tracks are drawn as far as they have grown, and particles at their path or helix position. Without `--time` the event is shown fully played, like VIRTUE's "Load Event": every object with a single time and every whole track; objects with a time range, and particles, are not drawn.
- `--labels`: name tags (VIRTUE's *Show Nametags*)
- `--wireframe`: outlines of every part, used when there is no tour (VIRTUE's *Show Wireframe*)
- `--no-text`: leave out the tour text box
- `--no-hud`: leave out Lite's on-screen labels (title, event text, clock, color bar) when there is no tour
- `--ui lite|mobile`: the tour overlay as Lite shows it (text box at the bottom left) or as VIRTUE Mobile shows it with its menu up
- `--ssaa 2`: supersampling for raster images

How it draws

- Glows (glowing spheroids, particles and hits, and glowing lines and tracks) are soft light with the same profile as Lite's glow shaders, shaped to the outline a stretched or turned spheroid has on screen.
- Lines are flat bands facing the camera, as in Lite. A band thinner than a pixel is drawn a pixel wide and dimmer, so it gives the same light as Lite's.
- Images (`"type": "image"`) are an approximation: the picture is drawn as a mosaic of flat cells (at most 48 along its longer side), each the average color of its part of the picture, tinted by the image's color; fully clear cells are left out, and see-through ones stay see-through. Lite draws the picture itself at full resolution. Pillow reads the picture, so a Radiance HDR file (`.hdr`), which Pillow can't read, is drawn as a plain rectangle in the image's color, with a warning. Images are put in order with the other parts the same way Preview orders every part, without the depth Lite writes inside a draw order band, so where objects overlap, Preview can draw an image over an object that Lite shows in front of it (or the other way round).
- 3D models (`"type": "model"`) are drawn from their files for STL, OBJ, PLY, glTF, GLB and 3MF, on the same axes as VIRTUE, scaled by `size`, tinted by `color`, and lit as VIRTUE lights them. Each triangle gets one flat color: the material's color, the vertex colors averaged over the triangle, or, for a textured OBJ, the average color of its texture. Textures themselves aren't drawn. STL is light gray, as in VIRTUE. 3MF files are read without their colors and components. FBX and DAE files can't be read, so Preview draws a gray box of the model's size in their place and prints a warning. A model's outline is its bounding box, as in VIRTUE.
- The tour text box fits its height to the scene's text, as Lite's does.
- Lite's menu buttons and logo aren't drawn.

`vformat.py` also works alone: `python3 vformat.py model|events|tour FILE OUT.json` writes the translated layout.

Examples

```
python3 virtue_preview.py --tour "StreamingAssets/Particle Physics/BNL/EIC/EIC Tour (Detailed).vtour.json" -o eic --aspect 4:3 --format jpg
python3 virtue_preview.py --tour T.vtour.json --scenes 0,4-6 --width 1280 --labels
python3 virtue_preview.py --world ePIC.vworld.json --event 3 --time 5
python3 virtue_preview.py --world "Solar System.vworld.json" --time 10
```
