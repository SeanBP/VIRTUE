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

        // Relative paths (to the data folder) of those under `subfolder`.
        public static IEnumerable<string> Under(string subfolder)
        {
            string prefix = FileListing.Normalize(subfolder).TrimEnd('/') + "/";
            foreach (string key in files.Keys)
                if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) yield return key;
        }

        // A file's text: from disk if it's there, else from memory if the
        // path is one of these, else FileNotFoundException.
        public static string ReadAllText(string path)
        {
            if (File.Exists(path) || files.Count == 0) return File.ReadAllText(path);
            if (TryGet(path, out byte[] data))
            {
                int skip = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0;
                return Encoding.UTF8.GetString(data, skip, data.Length - skip);
            }
            return File.ReadAllText(path);
        }

        public static bool TryGet(string path, out byte[] data)
        {
            data = null;
            if (string.IsNullOrEmpty(path) || files.Count == 0) return false;
            string relative;
            try
            {
                string root = FileListing.Normalize(Path.GetFullPath(UserDataFolder.Folder)).TrimEnd('/') + "/";
                string full = FileListing.Normalize(Path.GetFullPath(path));
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return false;
                relative = full.Substring(root.Length);
            }
            catch (Exception) { return false; }
            return files.TryGetValue(relative, out data);
        }
    }
}
