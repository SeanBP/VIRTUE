using System;
using System.IO;

namespace VirtueCore.Shared
{
    // What kind of VIRTUE file a file is, for adding a file without saying
    // which kind (the File menu's Add File): its data folder, "Models",
    // "Events" or "Tours", or null if it's none of them.
    //
    //  * a 3D model file (ModelFiles: .fbx, .obj, .glb ...): a model.
    //  * a picture (ImageFiles): a model, a world of that one image.
    //  * .json: by the top-level key only one kind has -- "components"
    //    (models), "events" (events) or "scenes" (tours). The file is read
    //    only as far as that key, so even a large event file is quick; a
    //    nested key of the same name doesn't count.
    public static class FileKinds
    {
        public static string Folder(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string extension = Path.GetExtension(path);
            if (ModelFiles.IsModelPath(path)) return "Models";
            if (ImageFiles.IsImagePath(path)) return "Models";
            if (!string.Equals(extension, ".json", StringComparison.OrdinalIgnoreCase)) return null;
            try
            {
                using (var reader = new StreamReader(path))
                    return FromTopLevelKeys(reader);
            }
            catch (Exception)
            {
                return null;   // unreadable: not a file VIRTUE can add
            }
        }

        // Walks the JSON's characters keeping only the nesting depth and
        // whether it's inside a string; a string at depth 1 followed by ':'
        // is a top-level key.
        private static string FromTopLevelKeys(TextReader reader)
        {
            int depth = 0;
            var key = new System.Text.StringBuilder();
            bool inString = false, escaped = false, pendingKey = false;
            int c;
            while ((c = reader.Read()) >= 0)
            {
                char ch = (char)c;
                if (inString)
                {
                    if (escaped) { escaped = false; if (depth == 1) key.Append(ch); }
                    else if (ch == '\\') escaped = true;
                    else if (ch == '"') { inString = false; pendingKey = depth == 1; }
                    else if (depth == 1) key.Append(ch);
                    continue;
                }
                if (char.IsWhiteSpace(ch)) continue;
                if (pendingKey)
                {
                    pendingKey = false;
                    if (ch == ':')
                    {
                        switch (key.ToString())
                        {
                            case "components": return "Models";
                            case "events": return "Events";
                            case "scenes": return "Tours";
                        }
                    }
                }
                switch (ch)
                {
                    case '"': inString = true; key.Clear(); break;
                    case '{': case '[': depth++; break;
                    case '}': case ']': depth--; if (depth <= 0) return null; break;
                }
            }
            return null;
        }
    }
}
