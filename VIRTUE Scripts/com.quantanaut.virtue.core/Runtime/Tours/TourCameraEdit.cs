using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using VirtueCore.Shared;

namespace VirtueCore.Tours
{
    // Writes a scene's new camera into an edited copy of a tour file, for the
    // tour camera editor (tours whose header has "camera_editor": true).
    //
    // The copy is "<tour name> (edited).json" in the Tours folder of the
    // user's data folder (UserDataFolder). Every save goes into that same
    // copy, so a whole tour can be reframed one scene at a time; an edited
    // copy that is itself open is saved in place. Only the scene's
    // "camera" "position" and "focus" numbers change: everything else
    // in the file -- layout, other scenes, the header with its
    // "camera_editor" flag -- is copied as it is.
    public static class TourCameraEdit
    {
        public const string EditedSuffix = " (edited)";

        // Where saves from the tour at sourcePath go.
        public static string EditedPath(string sourcePath)
        {
            if (SceneFiles.IsTourPath(sourcePath)) return EditedTourPath(sourcePath, SceneFiles.TourExtension);
            if (SceneFiles.IsWorldPath(sourcePath)) return EditedTourPath(sourcePath, SceneFiles.WorldExtension);
            string name = Path.GetFileNameWithoutExtension(sourcePath);
            string tours = UserDataFolder.Subfolder("Tours");
            if (name.EndsWith(EditedSuffix, StringComparison.Ordinal) &&
                UserDataFolder.SameFolder(Path.GetDirectoryName(Path.GetFullPath(sourcePath)), tours))
                return sourcePath;
            return Path.Combine(tours, name + EditedSuffix + ".json");
        }

        // A 4.0.0 tour (*.vtour.json) or world (*.virtue.json): "<name>
        // (edited)" with its extension, in the same subject folder of the data
        // folder, so its include (relative to it) still finds the files (a
        // data-folder file falls back to the app's).
        private static string EditedTourPath(string sourcePath, string extension)
        {
            string full = FileListing.Normalize(Path.GetFullPath(sourcePath));
            string user = FileListing.Normalize(Path.GetFullPath(UserDataFolder.Folder)).TrimEnd('/') + "/";
            string app = FileListing.Normalize(Path.GetFullPath(Application.streamingAssetsPath)).TrimEnd('/') + "/";
            string name = FileListing.StripExtension(Path.GetFileName(full));
            if (full.StartsWith(user, StringComparison.OrdinalIgnoreCase) && name.EndsWith(EditedSuffix, StringComparison.Ordinal))
                return sourcePath;   // (an edited copy: saved in place)
            string relative = full.StartsWith(user, StringComparison.OrdinalIgnoreCase) ? full.Substring(user.Length)
                            : full.StartsWith(app, StringComparison.OrdinalIgnoreCase) ? full.Substring(app.Length)
                            : Path.GetFileName(full);
            int slash = relative.LastIndexOf('/');
            string folder = slash >= 0 ? relative.Substring(0, slash) : "";
            return Path.Combine(UserDataFolder.Folder, folder.Replace('/', Path.DirectorySeparatorChar), name + EditedSuffix + extension);
        }

        // Saves the camera (tour-file coordinates) of scene sceneIndex.
        // Returns the file written. Throws with a readable message if it can't.
        // A world file playing as a tour (WorldTour) gives its tour's header
        // (cameras in the file's length unit after its scale) and scene count:
        // its scenes list must be the scenes as they play, one for one.
        public static string SaveCamera(string sourcePath, int sceneIndex, Vector3 position, Vector3 focus,
                                        TourHeader worldHeader = null, int worldScenes = -1)
        {
            string target = EditedPath(sourcePath);
            UserDataFolder.Ensure();
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            string read = File.Exists(target) ? target : sourcePath;
            string text = File.ReadAllText(read);
            bool world = SceneFiles.IsWorldPath(sourcePath);

            // Positions are in metres; the file may give them in another unit.
            TourFile before = world ? null : TourFile.FromJson(text, read);
            TourHeader h = world ? worldHeader : before?.header;
            float metres = h != null && h.length_scale > 0f ? h.length_scale : 1f;
            position /= metres;
            focus /= metres;
            if (world && WorldSceneCount(text) != worldScenes)
                throw new InvalidOperationException("the file's scenes list isn't the scenes as they play (a reference picks several, or " +
                                                    "scenes come from elsewhere); edit its cameras by hand");

            int sceneStart = FindScene(text, sceneIndex, "scenes");
            if (sceneStart < 0)
                throw new InvalidOperationException("the tour file has no scene " + sceneIndex);
            int sceneEnd = MatchBrace(text, sceneStart);
            // (the scene's own "camera", not one inside its "transition" or
            // objects)
            int key = IndexOfOwnKey(text, "camera", sceneStart);
            if (key < 0)
            {
                // a scene on the default view: give it a camera of its own
                string body = text.Substring(sceneStart + 1, sceneEnd - sceneStart - 1);
                string sep = body.Trim().Length == 0 ? "" : ",";
                text = text.Substring(0, sceneStart + 1) + " \"camera\": {}" + sep + text.Substring(sceneStart + 1);
                key = IndexOfOwnKey(text, "camera", sceneStart);
            }
            int start = text.IndexOf('{', key);
            int end = MatchBrace(text, start);

            string block = text.Substring(start, end - start + 1);
            block = SetArray(block, "position", position);
            block = SetArray(block, "focus", focus);
            string edited = text.Substring(0, start) + block + text.Substring(end + 1);

            // Must still read as the same tour.
            if (world)
            {
                if (WorldSceneCount(edited) != worldScenes)
                    throw new InvalidOperationException("the edited file didn't read back correctly");
            }
            else
            {
                TourFile after = TourFile.FromJson(edited, target);
                if (after?.scenes == null || before?.scenes == null || after.scenes.Count != before.scenes.Count)
                    throw new InvalidOperationException("the edited tour didn't read back correctly");
            }

            File.WriteAllText(target, edited, new UTF8Encoding(false));
            return target;
        }

        // The number of entries in a world file's "scenes" list (-1: none).
        private static int WorldSceneCount(string text)
        {
            if (!(MiniJson.Parse(text) is System.Collections.Generic.Dictionary<string, object> root) ||
                !(root.TryGetValue("scenes", out object v) && v is System.Collections.Generic.List<object> l)) return -1;
            return l.Count;
        }

        // Start (the '{') of scene sceneIndex in the "scenes" list, or -1.
        // (Counting scenes, not "camera" keys: a header's defaults can have a
        // camera, and a scene can have none.)
        private static int FindScene(string text, int sceneIndex, string list)
        {
            int k = IndexOfKey(text, list, 0);
            if (k < 0) return -1;
            int i = text.IndexOf('[', k);
            if (i < 0) return -1;
            for (int n = 0; ; n++)
            {
                i++;
                while (i < text.Length && (char.IsWhiteSpace(text[i]) || text[i] == ',')) i++;
                if (i >= text.Length || text[i] != '{') return -1;
                if (n == sceneIndex) return i;
                i = MatchBrace(text, i);
            }
        }
        // Index of "key" (as a JSON key, outside strings) at or after `from`.
        private static int IndexOfKey(string text, string key, int from)
        {
            string quoted = "\"" + key + "\"";
            bool inString = false;
            for (int i = from; i < text.Length; i++)
            {
                char c = text[i];
                if (inString)
                {
                    if (c == '\\') i++;
                    else if (c == '"') inString = false;
                    continue;
                }
                if (c == '"')
                {
                    if (string.CompareOrdinal(text, i, quoted, 0, quoted.Length) == 0)
                    {
                        int j = i + quoted.Length;
                        while (j < text.Length && char.IsWhiteSpace(text[j])) j++;
                        if (j < text.Length && text[j] == ':') return i;
                    }
                    inString = true;
                }
            }
            return -1;
        }

        // Index of "key" as a key of the object opening at `open` itself
        // (not of an object or list inside it), or -1.
        private static int IndexOfOwnKey(string text, string key, int open)
        {
            string quoted = "\"" + key + "\"";
            int depth = 0;
            bool inString = false;
            for (int i = open; i < text.Length; i++)
            {
                char c = text[i];
                if (inString)
                {
                    if (c == '\\') i++;
                    else if (c == '"') inString = false;
                    continue;
                }
                if (c == '{' || c == '[') depth++;
                else if (c == '}' || c == ']') { if (--depth == 0) return -1; }
                else if (c == '"')
                {
                    if (depth == 1 && string.CompareOrdinal(text, i, quoted, 0, quoted.Length) == 0)
                    {
                        int j = i + quoted.Length;
                        while (j < text.Length && char.IsWhiteSpace(text[j])) j++;
                        if (j < text.Length && text[j] == ':') return i;
                    }
                    inString = true;
                }
            }
            return -1;
        }

        private static int MatchBrace(string text, int open)
        {
            int depth = 0;
            bool inString = false;
            for (int i = open; i < text.Length; i++)
            {
                char c = text[i];
                if (inString)
                {
                    if (c == '\\') i++;
                    else if (c == '"') inString = false;
                    continue;
                }
                if (c == '"') inString = true;
                else if (c == '{') depth++;
                else if (c == '}' && --depth == 0) return i;
            }
            throw new InvalidOperationException("unbalanced braces in the tour file");
        }

        // Replaces the numbers of `key`'s array inside this camera object,
        // keeping the array's own layout; adds the key if it's missing.
        private static string SetArray(string block, string key, Vector3 v)
        {
            string[] nums = { F(v.x), F(v.y), F(v.z) };
            int k = IndexOfKey(block, key, 0);
            if (k < 0)
            {
                int open = block.IndexOf('{');
                string body = block.Substring(open + 1).TrimStart();
                string sep = body.StartsWith("}") ? "" : ",";
                return block.Substring(0, open + 1) + " \"" + key + "\": [" + string.Join(", ", nums) + "]" + sep + block.Substring(open + 1);
            }
            int a = block.IndexOf('[', k), b = block.IndexOf(']', a);
            string inner = block.Substring(a + 1, b - a - 1);
            var sb = new StringBuilder();
            int n = 0, i = 0;
            while (i < inner.Length)
            {
                char c = inner[i];
                if (n < 3 && (char.IsDigit(c) || c == '-' || c == '+' || c == '.'))
                {
                    int j = i;
                    while (j < inner.Length && (char.IsDigit(inner[j]) || "+-.eE".IndexOf(inner[j]) >= 0)) j++;
                    sb.Append(nums[n++]);
                    i = j;
                }
                else { sb.Append(c); i++; }
            }
            if (n != 3) // unexpected layout: write a plain array
                return block.Substring(0, a + 1) + string.Join(", ", nums) + block.Substring(b);
            return block.Substring(0, a + 1) + sb + block.Substring(b);
        }

        private static string F(float x) => x.ToString("0.0###", CultureInfo.InvariantCulture);
    }
}
