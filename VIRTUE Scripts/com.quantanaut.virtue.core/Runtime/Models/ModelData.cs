namespace VirtueCore.Models
{
    [System.Serializable]
    public class ComponentListWrapper
    {
        public Header header;
        public Components[] components;
    }

    [System.Serializable]
    public class Header
    {
        public string version;
        public string title;
        // Legacy alias for "title" from model files written before the
        // 3.2.1 rename; still accepted so older files keep working.
        public string detector;
        public string length_unit = "m";
        public float scale = 1.0f;
        // Whether the file's header gives a length unit or a scale (set by
        // ModelFile.FromJson). If neither, the grids and figures take the
        // event file's (ModelScale).
        [System.NonSerialized] public bool units_given;
        // Optional: event file (StreamingAssets/Events) to auto-load alongside
        // this model file, mirroring EventLoader's header.model_file. Only
        // followed on a direct/manual model load -- if this model was itself
        // auto-loaded via an event file's header.model_file, we don't chase
        // this back, so the event file the user actually selected always
        // takes precedence and the two headers can't loop off each other.
        public string event_file = "";
        // A scene file with moving objects (its own or its includes'): its
        // event side is loaded with it (set by SceneFormat, not written in files).
        public bool scene_moving = false;
        // Optional: true leaves this file out of the model dropdown; it can
        // still be loaded by an event file's header.model_file or a tour.
        // Read by FileHeaderFlags when the list is built.
        public bool hidden = false;
        // Shown when every token in the file has been collected.
        public string finish_text = "";
    }

    [System.Serializable]
    public class Components
    {
        public string type;
        // Set by FileFormat.NormalizeModel when the component can't be drawn
        // (e.g. its "collection" isn't in header.collections): the part is skipped with
        // this as its warning, keeping its place in the list for tours.
        public string skip_reason = "";
        // Render order only ("draw_order" in the file) (lower draws later, i.e. on top). Parts may share
        // a value. Tours don't use it: see listPosition and group.
        public int index = -1;
        // Set by SceneFormat (4.0.0 files): index is a draw order (0 when the
        // file gave none), so -1 is a real draw order, not "not given".
        public bool draw_order_given;
        // The file gave no draw_order: index is the shared default, 0, which
        // batches; separate parts draw by default_order, the object's place in
        // its own file, as when that was the default (see ModelGeometry.OrderKey).
        public bool draw_order_default;
        public int default_order = -1;
        // Optional ("accept_light"): an opaque part lit by the scene's
        // lights (EventMaterials.AcceptLight); off by default.
        public bool accept_light;
        public string name = "";
        // Optional label a tour can use to show or outline every part that
        // carries it, instead of listing the parts by number. Never shown.
        public string group = "";
        // A scene file's "tags": every label the part carries (group is the
        // first). Null for older model files, which have group only.
        public string[] tags;
        // A part brought in by an include: "alias/<object>" (its object's
        // position in the included file; nested includes "a/b/<object>"),
        // what a tour's "alias/12" names. Empty for the file's own parts.
        public string include_ref = "";
        // A still part of an event the file references from an include
        // (EventModel): the include it came from ("ALIAS", "A/B" nested), and
        // the reference's tags (see EventObject.referenced).
        public string event_include = "";
        public bool referenced;
        public string[] ref_tags;
        // This entry's position in the file's "components" list, from 0 --
        // what a tour's numbers refer to. Set by ModelFile.FromJson. The
        // members of a collection a component names all share its position.
        [System.NonSerialized] public int listPosition = -1;
        // (internal: listPosition as FileFormat.NormalizeModel gives it)
        public int list_position = -1;
        public int sides;
        public float[] position = new float[] { 0f, 0f, 0f };
        public Radii radii;
        public float[] length = new float[] { -1f, -1f };
        public float inner_offset = 0f;
        public float[] euler_angles_deg = new float[] { 0f, 0f, 0f };
        // A "revolved" tube (a scene tube that isn't an old toroid or cone):
        // its profile as z, r pairs (a closed polygon, r >= 0) turned about
        // local z, and its arc [start, end] in radians from local +x towards
        // +y (null: a full turn). See ModelGeometry.MakeRevolved.
        public float[] profile_zr;
        public float[] arc;

        public float[] size = new float[] { 1f, 1f, 1f };

        public float[] color_rgba = new float[] { 0.5f, 0.5f, 0.5f, 0.5f };

        // Line only: its two ends [x, y, z] (it has no position or rotation of
        // its own) and how thick it is (negative: not set, the standard
        // track width).
        public float[] start;
        public float[] end;
        public float thickness = -1f;
        // A piece of a bent curve other than its middle one: named as the
        // curve (so it is picked with it) but without a name tag of its own.
        public bool no_tag;
        // Where its name tag's bubble sits (the bottom of it), [x, y, z] from
        // its position (a line's middle), in the file's units; null or empty:
        // up and to the right of its corner, as every tag. ModelGeometry.CreateNameTag.
        public float[] name_position;
        // ... and its neighbours' points past its ends (null at the curve's
        // own ends), so the pieces join mitred (LineSpec.PrevA, NextB).
        public float[] prev;
        public float[] next;

        // Light instead of a lit surface (as "glow" in events), spheroids
        // and lines only: g from 0 (crisp) to 1 (soft; the file's true), or
        // negative for none (false, or not given; FileFormat.ReadGlow). A
        // spheroid is then a sprite that always faces the camera, the
        // outline of its spheroid on screen (it can't be clicked), at g = 1
        // brightest in the middle and fading to nothing at its edge; a line
        // a band, at g = 1 fading to nothing at its edges. See
        // Hidden/VIRTUE/ModelGlow and GlowLine.
        public float glow = -1f;
        public bool Glows => glow >= 0f;

        // Hexahedron only: 8 corners [x, y, z] in the component's local frame
        // (before position/euler_angles_deg are applied) -- 4 front-face
        // corners, then the 4 back-face corners in the same winding, so
        // corner i of the front face connects to corner i + 4 of the back.
        // JsonUtility can't read nested arrays, so this is filled in by
        // ModelFile.FromJson rather than by JsonUtility itself.
        [System.NonSerialized] public float[][] vertices;
        // A scene file's "triangle" (SceneFormat): a hexahedron whose corners
        // are A, B, C, C twice, drawn as that one face, from one side,
        // outlined by its 3 edges.
        public bool triangle;
        // A scene file's "image" (SceneFormat): a hexahedron whose front and
        // back faces are both its rectangle, drawn as that one face with this
        // picture (its file's full path; ImageFiles), outlined by its 4 edges.
        public string image;
        // A scene file's "model" (SceneFormat): its 3D model file's full path
        // (ModelFiles), placed by position, euler_angles_deg and size (the
        // file's numbers times size, in the file's length unit), its colors
        // times color_rgba. Static only. See ModelGeometry.MakeModel.
        public string model_file;
    }

    // Turns a tour scene's part references into built pieces (indices into
    // ModelGeometry's ComponentsBuildResult.Pieces: one per file object, each
    // a part of its own or one of many in a field part's mesh). A number is
    // the object's position in the model file's "components" list, from 0; a
    // string is a group label and stands for every object carrying it
    // (case-insensitive). Tours older than 3.3.0 (legacyNumbering) meant the
    // part's place after sorting by render index, which is simply its
    // detectorParts index: every piece of that part.
    public sealed class PartLookup
    {
        private readonly System.Collections.Generic.List<int>[] byListPosition;
        private readonly System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<int>> byGroup =
            new System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<int>>(System.StringComparer.OrdinalIgnoreCase);
        private readonly int partCount;
        private readonly System.Collections.Generic.Dictionary<int, System.Collections.Generic.List<int>> byPart =
            new System.Collections.Generic.Dictionary<int, System.Collections.Generic.List<int>>();

        // The built pieces: each one's part and its place in that part's mesh
        // (-1: the whole part).
        public readonly int[] PieceParts, PieceSlots;
        // ...and the file object each one is (null: none known).
        public readonly Components[] PieceSources;
        public int PieceCount => partCount;

        public PartLookup(System.Collections.Generic.IList<BuiltPiece> pieces, int componentCount)
        {
            partCount = pieces.Count;
            byListPosition = new System.Collections.Generic.List<int>[System.Math.Max(componentCount, 0)];
            PieceParts = new int[pieces.Count];
            PieceSlots = new int[pieces.Count];
            PieceSources = new Components[pieces.Count];

            for (int part = 0; part < pieces.Count; part++)
            {
                PieceParts[part] = pieces[part].Part;
                PieceSlots[part] = pieces[part].Slot;
                PieceSources[part] = pieces[part].Source;
                if (!byPart.TryGetValue(pieces[part].Part, out var ofPart))
                    byPart[pieces[part].Part] = ofPart = new System.Collections.Generic.List<int>();
                ofPart.Add(part);
                Components c = pieces[part].Source;
                if (c == null) continue;
                if (c.listPosition >= 0 && c.listPosition < byListPosition.Length)
                    (byListPosition[c.listPosition] ??= new System.Collections.Generic.List<int>()).Add(part);
                if (!string.IsNullOrEmpty(c.include_ref))
                {
                    if (!byRef.TryGetValue(c.include_ref, out var refs))
                        byRef[c.include_ref] = refs = new System.Collections.Generic.List<int>();
                    refs.Add(part);
                }
                if (c.tags != null && c.tags.Length > 0)
                    foreach (string t in c.tags) Label(t, part);
                else
                    Label(c.group, part);
            }
        }

        private void Label(string label, int part)
        {
            label = label == null ? "" : label.Trim();
            if (label.Length == 0) return;
            if (!byGroup.TryGetValue(label, out var parts))
                byGroup[label] = parts = new System.Collections.Generic.List<int>();
            parts.Add(part);
        }

        // Included parts by "alias/<object>" (see Components.include_ref).
        private readonly System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<int>> byRef =
            new System.Collections.Generic.Dictionary<string, System.Collections.Generic.List<int>>(System.StringComparer.OrdinalIgnoreCase);

        // "alias/*" (any depth of alias): every part an include brings. Their
        // labels all start with the alias path and a "/".
        private void AddPrefix(string prefix, System.Collections.Generic.HashSet<int> into)
        {
            foreach (var kv in byGroup)
                if (kv.Key.StartsWith(prefix, System.StringComparison.OrdinalIgnoreCase))
                    into.UnionWith(kv.Value);
            foreach (var kv in byRef)
                if (kv.Key.StartsWith(prefix, System.StringComparison.OrdinalIgnoreCase))
                    into.UnionWith(kv.Value);
        }

        // Adds the parts that numbers and groups name to `into`. Labels that
        // match no part go to unknownGroups (if given). A null lookup (a
        // model that isn't a JSON model) takes numbers as part indices.
        public static void ResolveInto(PartLookup lookup,
                                       System.Collections.Generic.IEnumerable<int> numbers,
                                       System.Collections.Generic.IEnumerable<string> groups,
                                       bool legacyNumbering,
                                       System.Collections.Generic.HashSet<int> into,
                                       System.Collections.Generic.List<string> unknownGroups = null)
        {
            if (numbers != null)
            {
                foreach (int n in numbers)
                {
                    if (lookup == null)
                        into.Add(n);
                    else if (legacyNumbering)
                    {
                        if (lookup.byPart.TryGetValue(n, out var ofPart)) into.UnionWith(ofPart);
                    }
                    else if (n >= 0 && n < lookup.byListPosition.Length && lookup.byListPosition[n] != null)
                        into.UnionWith(lookup.byListPosition[n]);
                }
            }

            if (groups == null) return;
            foreach (string g in groups)
            {
                string label = g == null ? "" : g.Trim();
                if (label.Length == 0) continue;
                if (lookup != null && lookup.byGroup.TryGetValue(label, out var parts))
                    into.UnionWith(parts);
                else if (lookup != null && lookup.byRef.TryGetValue(label, out var refs))
                    into.UnionWith(refs);
                else if (lookup != null && label.Length > 2 && label.EndsWith("/*") && !label.EndsWith("//*"))
                {
                    int before = into.Count;
                    lookup.AddPrefix(label.Substring(0, label.Length - 1), into);
                    if (into.Count == before) unknownGroups?.Add(label);
                }
                // "all" (when no group has that name): every part.
                else if (label.Equals("all", System.StringComparison.OrdinalIgnoreCase))
                {
                    int count = lookup != null ? lookup.partCount : 0;
                    for (int p = 0; p < count; p++) into.Add(p);
                }
                else
                    unknownGroups?.Add(label);
            }
        }
    }

    [System.Serializable]
    public class Radii
    {
        public float[] left = new float[] { -1f, -1f };  // Array for left side radii [rmin1, rmax1]
        public float[] right = new float[] { -1f, -1f }; // Array for right side radii [rmin2, rmax2]
    }
}
