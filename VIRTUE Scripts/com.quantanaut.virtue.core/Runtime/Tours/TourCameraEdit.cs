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
            string name = Path.GetFileNameWithoutExtension(sourcePath);
            string tours = UserDataFolder.Subfolder("Tours");
            if (name.EndsWith(EditedSuffix, StringComparison.Ordinal) &&
                UserDataFolder.SameFolder(Path.GetDirectoryName(Path.GetFullPath(sourcePath)), tours))
                return sourcePath;
            return Path.Combine(tours, name + EditedSuffix + ".json");
        }

        // Saves the camera (tour-file coordinates) of scene sceneIndex.
        // Returns the file written. Throws with a readable message if it can't.
        public static string SaveCamera(string sourcePath, int sceneIndex, Vector3 position, Vector3 focus)
        {
            string target = EditedPath(sourcePath);
            UserDataFolder.Ensure();
            string text = File.ReadAllText(File.Exists(target) ? target : sourcePath);

            // Positions are in metres; the file may give them in another unit.
            TourFile before = TourFile.FromJson(text);
            float metres = before?.header != null && before.header.length_scale > 0f ? before.header.length_scale : 1f;
            position /= metres;
            focus /= metres;

            int start = FindCameraObject(text, sceneIndex);
            if (start < 0)
                throw new InvalidOperationException("scene " + sceneIndex + " has no \"camera\" in the tour file");
            int end = MatchBrace(text, start);

            string block = text.Substring(start, end - start + 1);
            block = SetArray(block, "position", position);
            block = SetArray(block, "focus", focus);
            string edited = text.Substring(0, start) + block + text.Substring(end + 1);

            // Must still read as the same tour.
            TourFile after = TourFile.FromJson(edited);
            if (after?.scenes == null || before?.scenes == null || after.scenes.Count != before.scenes.Count)
                throw new InvalidOperationException("the edited tour didn't read back correctly");

            File.WriteAllText(target, edited, new UTF8Encoding(false));
            return target;
        }

        // Start (the '{') of the sceneIndex-th "camera" object, or -1.
        private static int FindCameraObject(string text, int sceneIndex)
        {
            int from = 0, found = -1;
            for (int i = 0; i <= sceneIndex; i++)
            {
                int k = IndexOfKey(text, "camera", from);
                if (k < 0) return -1;
                found = text.IndexOf('{', k);
                from = MatchBrace(text, found) + 1;
            }
            return found;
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
