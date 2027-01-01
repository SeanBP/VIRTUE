using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace VirtueCore.Shared
{
    // Files that exist only in memory, as if they were in the user's data
    // folder (UserDataFolder) -- the platformer's level while it's open but not
    // yet written out (LockedFiles.TryLoad). Kept by their path relative to
    // the data folder ("Models/Platformer/Platformer.json"); the lists show
    // them as hidden files there (loadable by name, not listed), and a real
    // file at the same place takes precedence.
    public static class MemoryFiles
    {
        private static readonly Dictionary<string, byte[]> files =
            new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

        public static void Add(string relative, byte[] data) => files[FileListing.Normalize(relative)] = data;

        public static bool Any => files.Count > 0;

        // Relative paths (to the data folder) of those under `subfolder`
        // ("" or null: all of them).
        public static IEnumerable<string> Under(string subfolder)
        {
            string s = FileListing.Normalize(subfolder ?? "").TrimEnd('/');
            string prefix = s.Length == 0 ? "" : s + "/";
            foreach (string key in files.Keys)
                if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) yield return key;
        }

        // A file's text: from disk if it's there, else from memory if the
        // path is one of these, else FileNotFoundException. A world file
        // (*.virtue.json) comes with its names as the loaders read them
        // (SceneFormat.InternalNames: "scenes" as "events" and so on).
        public static string ReadAllText(string path)
        {
            string text = ReadRaw(path);
            return SceneFiles.IsWorldPath(path) ? SceneFormat.InternalNames(text) : text;
        }

        private static string ReadRaw(string path)
        {
#if VIRTUE_DEV
            if (DevSceneFiles.TryRedirect(path, out string converted)) return converted;
#endif
            if (AppFiles.TryRead(path, out string inApp)) return inApp;
            if (File.Exists(path) || files.Count == 0) return File.ReadAllText(path);
            if (TryGet(path, out byte[] data))
            {
                int skip = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0;
                return Encoding.UTF8.GetString(data, skip, data.Length - skip);
            }
            return File.ReadAllText(path);
        }

        // A file's bytes, looked for as ReadAllText looks (the app's files,
        // disk, memory); FileNotFoundException if none has it.
        public static byte[] ReadAllBytes(string path)
        {
            if (AppFiles.TryReadBytes(path, out byte[] inApp)) return inApp;
            if (File.Exists(path) || files.Count == 0) return File.ReadAllBytes(path);
            if (TryGet(path, out byte[] data)) return data;
            return File.ReadAllBytes(path);
        }

        public static bool TryGet(string path, out byte[] data)
        {
            data = null;
            if (string.IsNullOrEmpty(path) || files.Count == 0) return false;
            string relative;
            try
            {
                // (SceneFiles keeps the folder: this also runs off the main thread)
                string root = FileListing.Normalize(Path.GetFullPath(SceneFiles.UserRoot)).TrimEnd('/') + "/";
                string full = FileListing.Normalize(Path.GetFullPath(path));
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return false;
                relative = full.Substring(root.Length);
            }
            catch (Exception) { return false; }
            return files.TryGetValue(relative, out data);
        }
    }
}
