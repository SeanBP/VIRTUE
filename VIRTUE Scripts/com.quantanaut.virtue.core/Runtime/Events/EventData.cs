using System.Collections.Generic;

namespace VirtueCore.Events
{
    [System.Serializable]
    public class Header
    {
        public string version;
        public string title = "";
        // Legacy alias for "title" from event files written before the
        // 3.2.1 rename; still accepted so older files keep working.
        public string experiment = "";
        public List<Particle> particles;
        // Any other event object list can go in the header too; those
        // objects appear with every event (EventFile.FromJson appends them to
        // each event's own lists). Header particles are kept apart, as before,
        // and drawn by each edition's EventLoader with every event.
        public List<Hits> hits;
        public List<Clusters> clusters;
        public List<Tracks> tracks;
        public List<Jets> jets;
        public List<Blocks> blocks;
        public List<Hexahedrons> hexahedrons;
        public List<Lines> lines;
        public TrackerSettings tracker_settings;
        public string energy_unit = "GeV";
        public string color_bar = "";
        // The scene's HUD (SceneFormat's "hud_json": the events' defaults'),
        // shown when the world has no event (EventHud).
        public string hud_json = "";
        // Unity units per one of the file's length units after its scale:
        // what scene cameras (Event_Data.camera_json) are given in.
        public float camera_scale = 1f;
        // The header's "camera_editor": true turns on the tour camera editor
        // while the file's scenes play as a tour (WorldTour).
        public bool camera_editor;
        public string length_unit = "mm";
        public float scale = 1.0f;
        // Whether the file's header gives a length unit or a scale (set by
        // EventFile.FromJson): a model file that gives neither is drawn
        // alongside in the event file's (ModelScale).
        [System.NonSerialized] public bool units_given;
        // Optional: model file (StreamingAssets/Models) to auto-load alongside
        // this event file. Ignored during a tour, which manages its own model
        // via the tour file's own header.model_file.
        public string model_file = "";
        // Optional: same convention as TourMaker's EventSettings (time_before,
        // speed) plus time_after, which the tour format doesn't have. Negative
        // (default) means "not set" -- these populate the UI text fields once
        // when the file loads, but don't touch them afterward, so the user can
        // still type over them. Ignored during a tour, which takes precedence
        // via its own scene event_settings (time_before/speed only).
        public float time_before = -1f;
        public float time_after = -1f;
        public float speed = -1f;
        // Optional: the unit of every time in this file -- every "time"
        // (or its older names time_ns and duration_ns), path "from" times
        // and formula t, segment_time / segment_ns, time_before and
        // time_after -- and of the HUD clock: ys, zs, as, fs, ps, ns (default),
        // us/µs, ms, s, min, h, day, yr, kyr, Myr, Gyr or fm/c.
        public string time_unit = "ns";
        // Optional: false hides the HUD clock for this file altogether.
        public bool show_time = true;
        // Optional: true leaves this file out of the event dropdown; it can
        // still be loaded by a model file's header.event_file or a tour.
        // Read by FileHeaderFlags when the list is built.
        public bool hidden = false;
    }

    // A sphere moving along a path: in the header's "particles" (shown with
    // every event, e.g. the incoming beams) or in an event's own "particles".
    // It has "time": [start, end], optional "params" and a "path" (see
    // EventPath), all read by EventFile.FromJson into `path`.
    //
    // Older header particles have no path: ip and angle_rad instead, moving
    // in a straight line at the speed of light and reaching ip at t = 0.
    //
    // Or a helix, like a track's: "time": [start, end], qOverP, angle_rad and
    // vertex (where it is at the start time), in its B field (B_field_T,
    // B_field_direction). Either kind may give a "boundary"
    // [radius, z_min, z_max]: the particle is hidden from the moment it first
    // leaves it, or at its end time, whichever comes first.
    [System.Serializable]
    public class Particle : EventObject
    {
        public float[] ip = new float[] { 0f, 0f, 0f };
        public float[] angle_rad;
        public float[] color_rgba = new float[] { 1f, 1f, 1f, 1f };
        public float size = 100f;
        public float[] time;                 // [start, end]; null on older header particles
        public float qOverP = 0f;
        public float[] vertex = new float[] { 0f, 0f, 0f };
        public float B_field_T = float.NaN;  // NaN = not set: tracker_settings' value, else 0
        public float[] B_field_direction;    // null = not set: tracker_settings' value, else +z
        public float[] boundary;             // [radius, z_min, z_max], length_unit; null = none
        [System.NonSerialized] public EventPath path;
    }

    // Not in the file format any more (FileFormat rejects
    // "tracker_settings"): the header always has this object with these
    // values, which are what a track or particle that doesn't give its own
    // B_field, B_field_direction, boundary or segment gets -- no field, +z,
    // no boundary, and pieces 0.05 time units long.
    [System.Serializable]
    public class TrackerSettings
    {
        public float B_field_T = 0f;
        public float[] tracker_boundary = null;
        // Time each drawn track segment covers when the track gives no
        // segment length. Read it through EventHeaderMath.SegmentTime.
        public float segment_time = -1f;
        public float segment_ns = 0.05f;
        public float[] B_field_direction = new float[] { 0f, 0f, 1f };
    }

    // What every event object has.
    [System.Serializable]
    public class EventObject
    {
        // Light instead of a lit surface, particles, hits, tracks and lines
        // only: g from 0 (crisp) to 1 (soft; the file's true), or negative
        // for none (false, or not given; FileFormat.ReadGlow). A particle or
        // hit is then a round sprite facing the camera, its size across
        // (particles: see GlowBatch), at g = 1 brightest in the middle and
        // fading to nothing at its edge; a track or line a band, at g = 1
        // fading to nothing at its edges.
        public float glow = -1f;
        public bool Glows => glow >= 0f;
        // Optional, as on model components: a name tag shown over the object
        // while it shows, following it (see EventNameTags).
        public string name = "";
        // Optional: where its tag's bubble sits (its bottom), from the
        // object's position, in the file's length unit, turned with the
        // object; numbers, or formulas of t / keys (FormulaFields). Fewer than
        // 3 values: the standard place (EventNameTags).
        public float[] name_position;
        // Its label's style: the height of its letters in screen heights
        // (<= 0: the standard, NameTagBatch.StandardSize) and their color
        // (r, g, b, a; null: white). SceneFormat (the label's "size", "color").
        public float name_size = -1f;
        public float[] name_color;
        // Its label's letters with no bubble round them (the label's
        // "bubble": false; the line to its object stays). SceneFormat.
        public bool name_plain;
        // Its label's text when it changes with time (formulas of t:
        // TextFormula.Flat, worked out each frame; null: "name" as it is).
        public string[] name_parts;
        // What a tour stop's objects.show / objects.outline name it by
        // (SceneFormat; see EventLabels): its tags, whether it is one of the
        // top file's top-level objects rather than an event's own, and the
        // include it came from ("ALIAS", or "A/B" nested; "" for none).
        public string[] tags;
        public bool top;
        public string include = "";
        // An object of an event the file references from an include
        // ({"event": "ALIAS/tag"}): what the top file's "*" shows, and the
        // reference's own tags, which name it from the top file as well.
        public bool referenced;
        public string[] ref_tags;
        // Its label's own tags (a scene file's "text": {"tags"}): what a
        // tour's objects.show picks the label by (SceneFormat.LabelOfObject:
        // a text object's, picked with the object). Null: none.
        public string[] label_tags;
        // A top-level object's place in its file's "objects", from 0, static
        // and moving objects counted together (a collection instance is one):
        // what a tour's "12" / "ALIAS/12" names. -1 for others.
        public int list_position = -1;
        // (its EventLabels label, set when it is read)
        [System.NonSerialized] public int label;
        // Optional: its draw order among event objects (lower drawn later,
        // on top); NaN, not given, is 0. See EventMaterials' bands.
        public float draw_order = float.NaN;
        // Optional ("accept_light"): an opaque object lit by the scene's
        // lights (EventMaterials.AcceptLight); off by default.
        public bool accept_light;
        // A colour that changes: in the [r, g, b, a] form any of the four can
        // be a formula of t (read by EventFile.FromJson). colorAt[k] is
        // channel k's formula, null where it is the number in color_rgba;
        // colorAt itself is null when none changes.
        [System.NonSerialized] public System.Func<double, double>[] colorAt;
        // Other fields given as formulas of t (FileFormat.FormulaFields), by
        // their file name ("position", "size", ...): one entry per number,
        // null where it's a number. Angles' already give radians (rotation
        // degrees). The fields themselves hold the values at the start. Null
        // when there are none. See FormulaValues.
        [System.NonSerialized] public System.Collections.Generic.Dictionary<string, System.Func<double, double>[]> formulas;

        // (a copy sharing its lists: EventFile changes what it replaces)
        public EventObject ShallowCopy() => (EventObject)MemberwiseClone();
    }

    [System.Serializable]
    public class Event_Data
    {
        public string info_text = "";
        // The event's HUD items (SceneFormat's "hud_json"; EventHud), ""
        // for none.
        public string hud_json = "";
        // The scene's camera (SceneFormat.CompiledCamera, as JSON: fixed
        // "position"/"focus", or a transition's path; "projection"), "" for
        // none: the view is free.
        public string camera_json = "";
        // How the scene is arrived at (SceneFormat.CompiledTransition): "" switches at
        // once; {} the tour move; {"seconds"} that move timed; {transition_path} a path.
        public string transition_json = "";
        // The scene's overrides folded into tag expressions (encoded,
        // TagExpression; SceneFormat.SceneViewStrings), "" where none:
        // what shows, objects forced outlined / not, labels forced on.
        public string override_show = "";
        public string override_outline_on = "";
        public string override_outline_off = "";
        public string override_label_show = "";
        public float[] energy_scale = null;
        // Optional: the event replays in place at its end while it plays on
        // its own (Animate Event, a tour scene); the event loop plays it once.
        public bool loop = false;
        // Optional: the event's own "playback" (time_before, time_after,
        // speed, show_time), each over the header's playback for this event
        // only. Negative = not set (the header's value); show_time:
        // -1 not set, 0 hidden, 1 shown. A tour scene's own values win over
        // both (scene > event > header).
        public float time_before = -1f;
        public float time_after = -1f;
        public float speed = -1f;
        public int show_time = -1;
        // Optional: the event's own units and display scale (a scene
        // event's "units" and "scale"), over the header's for this event:
        // its objects are in them, its clock runs in its time unit, and the
        // grid and figures follow them while it plays. "" / not above 0 =
        // the header's.
        public string length_unit = "";
        public string time_unit = "";
        public string energy_unit = "";
        public float scale = -1f;
        public bool OwnUnits => !string.IsNullOrEmpty(length_unit) || scale > 0f;
    }

    [System.Serializable]
    public class Hits : EventObject
    {
        public float[] position;
        // When it shows, in the header's time_unit ("time"; "time_ns" is its
        // older name). EventFile.FromJson copies time into time_ns.
        public float time = float.NaN;
        public float time_ns = 0f;
        public float time_end = float.NaN;   // "time": [start, end] in the file; NaN = stays
        public float size;
        public float[] color_rgba = new float[] { 1f, 1f, 1f, 1f };
    }

    [System.Serializable]
    public class Clusters : EventObject
    {
        public float[] position;
        public float granularity;
        public float length;
        // A bar from position along its own z (length long, granularity
        // across), turned by its rotation ("rotation" in the file), as the
        // hexahedron it was written as (SceneFormat).
        public float[] euler_angles_deg = new float[] { 0f, 0f, 0f };
        // When it shows, in the header's time_unit ("time"; "time_ns" is its
        // older name). EventFile.FromJson copies time into time_ns.
        public float time = float.NaN;
        public float time_ns = 0f;
        public float time_end = float.NaN;   // "time": [start, end] in the file; NaN = stays
        public float[] color_rgba = new float[] { 1f, 1f, 1f, 1f };
    }

    // Either a helix from qOverP, angle_rad, vertex and time in the
    // header's B field, or -- when the track has a "path" -- the line traced
    // by that path over its "time": [start, end] (see EventPath, read by
    // EventFile.FromJson into `path`).
    [System.Serializable]
    public class Tracks : EventObject
    {
        [System.NonSerialized] public EventPath path;
        public float qOverP = 0f;
        public float[] angle_rad;
        public float[] vertex = new float[] { 0f, 0f, 0f };
        // [start, end] of a helix track, in the header's time_unit: "time"
        // ("duration_ns" is its older name; EventFile.FromJson copies time
        // into duration_ns). A path track's own "time" is read by EventPath.
        public float[] time;
        public float[] duration_ns = new float[] { 0f, 100f };
        public float[] color_rgba = new float[] { 1f, 1f, 1f, 1f };
        // Optional: line width in the file's length unit (scaled like
        // positions and hit sizes). Negative (default) = not set, which
        // keeps the standard track width.
        public float width = -1f;
        // Optional, per track (or for every track via defaults.tracks):
        // the helix's field (NaN / null = not set: the older header
        // tracker_settings' value, else 0 T along +z); the length of each
        // drawn piece in length_unit (not set: tracker_settings' segment
        // time, else 0.05 time units); and a cylinder [radius, z_min, z_max]
        // the track ends at if it leaves it before its end time (not set:
        // tracker_settings' tracker_boundary, for helix tracks only, as
        // before; else none).
        public float B_field_T = float.NaN;
        public float[] B_field_direction;
        public float segment = -1f;
        public float[] boundary;
    }

    [System.Serializable]
    public class Jets : EventObject
    {
        public float length = 100f;
        public float R_rad;
        // When it shows, in the header's time_unit ("time"; "time_ns" is its
        // older name). EventFile.FromJson copies time into time_ns.
        public float time = float.NaN;
        public float time_ns = 0f;
        public float time_end = float.NaN;   // "time": [start, end] in the file; NaN = stays
        public float[] angle_rad;
        public float[] vertex = new float[] { 0f, 0f, 0f };
        public float[] color_rgba = new float[] { 1f, 1f, 1f, 0.5f };
        // Facets around its cone (the tube's "sides").
        public int sides = 20;
    }

    [System.Serializable]
    public class Blocks : EventObject
    {
        public float[] position = new float[] { 0f, 0f, 0f };
        public float[] euler_angles_deg = new float[] { 0f, 0f, 0f };
        public float[] size = new float[] { 1f, 1f, 1f };
        // When it shows, in the header's time_unit ("time"; "time_ns" is its
        // older name). EventFile.FromJson copies time into time_ns.
        public float time = float.NaN;
        public float time_ns = 0f;
        public float time_end = float.NaN;   // "time": [start, end] in the file; NaN = stays
        public float[] color_rgba = new float[] { 0.5f, 0.5f, 0.5f, 0.5f };
    }

    // An 8-cornered solid, like the model file's "hexahedron" component:
    // vertices are 8 [x, y, z] corners in a local frame (front face 0-3,
    // back face 4-7 in the same winding), placed by position and
    // euler_angles_deg exactly as a block is.
    [System.Serializable]
    public class Hexahedrons : EventObject
    {
        public float[] position = new float[] { 0f, 0f, 0f };
        public float[] euler_angles_deg = new float[] { 0f, 0f, 0f };
        // When it shows, in the header's time_unit ("time"; "time_ns" is its
        // older name). EventFile.FromJson copies time into time_ns.
        public float time = float.NaN;
        public float time_ns = 0f;
        public float time_end = float.NaN;   // "time": [start, end] in the file; NaN = stays
        public float[] color_rgba = new float[] { 0.5f, 0.5f, 0.5f, 0.5f };
        // Nested array -- JsonUtility can't read it, so EventFile.FromJson
        // fills it in with a second pass.
        [System.NonSerialized] public float[][] vertices;
        // Vertices that change: the 8 corners' x, y, z in one list of 24,
        // some formulas of t (EventObject.formulas "corners"); vertices then
        // hold their values at the start, and the mesh follows each frame.
        public float[] corners;
        // A tube instead (SceneFormat's event tubes other than jets), when
        // profile_zr is given: its profile's z, r pairs, its arc [start, end]
        // in radians (none: a full turn) and its sides (see Models.Revolved).
        // Either may be formulas of t ("profile_zr", "arc"): the mesh is then
        // made again when they change.
        public float[] profile_zr;
        public float[] arc;
        public int sides;
        // A stretched or turned spheroid instead (SceneFormat's solid event
        // spheroids with three sizes or a rotation), when spheroid_size is
        // given: a sphere's mesh scaled by its x, y, z sizes (as a model
        // spheroid's), placed by position and rotation as a hexahedron is.
        // Its sizes may be formulas of t ("spheroid_size"): its scale is then
        // set again each frame.
        public float[] spheroid_size;
        // A scene file's "triangle" (SceneFormat): corners A, B, C, C twice,
        // drawn as that one face from one side, outlined by its 3 edges.
        public bool triangle;
        // A scene file's "image" (SceneFormat): its rectangle's corners twice,
        // drawn as that one face with this picture (its file's full path;
        // ImageFiles), outlined by its 4 edges.
        public string image;

        public bool IsTube => profile_zr != null && profile_zr.Length > 0;
        public bool IsSpheroid => spheroid_size != null && spheroid_size.Length == 3;
    }

    // One straight segment between two ends. Between two points ("start" and
    // "end") it stays in place and shows at its time, like a block; if either
    // end is a path it moves while the event plays, like a particle (both
    // ends are then in startPath and endPath, read by EventFile.FromJson).
    // A bent curve also has points between its ends ("middle"): it is then
    // drawn through them, always as a moving line (middlePaths, in order).
    [System.Serializable]
    public class Lines : EventObject
    {
        public float[] start;
        public float[] end;
        [System.NonSerialized] public EventPath startPath;
        [System.NonSerialized] public EventPath endPath;
        [System.NonSerialized] public EventPath[] middlePaths;
        [System.NonSerialized] public bool stillCurve;   // bent, and none of its points moves
        // In the header's time_unit; EventFile.FromJson copies time into time_ns.
        public float time = float.NaN;
        public float time_ns = 0f;
        public float time_end = float.NaN;   // "time": [start, end] in the file; NaN = stays
        public float[] color_rgba = new float[] { 1f, 1f, 1f, 1f };
        // In the file's length unit; negative (not set) is the standard track width.
        public float thickness = -1f;
    }

    [System.Serializable]
    public class EventData
    {
        public Event_Data event_data;
        public List<Hits> hits;
        public List<Clusters> clusters;
        public List<Tracks> tracks;
        public List<Particle> particles;
        public List<Jets> jets;
        public List<Blocks> blocks;
        public List<Hexahedrons> hexahedrons;
        public List<Lines> lines;
        // A scene file's still objects in this event: model parts shown while
        // it is the selected event (see VirtueCore.Models.EventModel). Null
        // if none.
        [System.NonSerialized] public VirtueCore.Models.ComponentListWrapper model;
    }

    [System.Serializable]
    public class EventDataWrapper
    {
        public Header header;
        public List<EventData> events;
        // Still objects in every event of a scene file (as EventData.model).
        [System.NonSerialized] public VirtueCore.Models.ComponentListWrapper model;
    }
}
