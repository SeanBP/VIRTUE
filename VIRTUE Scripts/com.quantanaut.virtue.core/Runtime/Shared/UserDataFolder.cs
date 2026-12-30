using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace VirtueCore.Shared
{
    // The user's own VIRTUE folder: Documents/VIRTUE unless chosen otherwise
    // in the file windows' bottom bar (FileBrowser.DataFolder). Its Models, Events and Tours
    // subfolders are listed after the built-in files in StreamingAssets, and
    // whatever VIRTUE writes (unlocked files, platformer levels) goes there,
    // never into the app's own folder: inside a macOS .app that would break
    // its signature, and Program Files or a Steam install folder may not be
    // writable.
    //
    // The choice is kept in PlayerPrefs, apart from the saved settings, so
    // the menu's Reset (which forgets those) doesn't lose it.
    public static class UserDataFolder
    {
        private const string Key = "virtue.dataFolder";

        // The folders listed with the built-in ones.
        public static readonly string[] Subfolders = { "Models", "Events", "Tours" };

        // Documents/VIRTUE. Mono's MyDocuments is the home folder on macOS
        // and Linux, so there it's ~/Documents if that exists.
        public static string DefaultFolder
        {
            get
            {
                string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (Application.platform != RuntimePlatform.WindowsPlayer && Application.platform != RuntimePlatform.WindowsEditor)
                {
                    string home = Environment.GetEnvironmentVariable("HOME");
                    if (string.IsNullOrEmpty(home)) home = docs;
                    string documents = Path.Combine(home ?? "", "Documents");
                    if (string.IsNullOrEmpty(docs) || SameFolder(docs, home))
                        docs = Directory.Exists(documents) ? documents : home;
                }
                if (string.IsNullOrEmpty(docs)) docs = Application.persistentDataPath;
                return Path.Combine(docs, "VIRTUE");
            }
        }

        // The folder in use (the default unless one was chosen).
        public static string Folder
        {
            get
            {
                string chosen = PlayerPrefs.GetString(Key, "");
                return string.IsNullOrWhiteSpace(chosen) ? DefaultFolder : chosen;
            }
        }

        public static bool IsDefault => string.IsNullOrWhiteSpace(PlayerPrefs.GetString(Key, ""));

        // After the folder changes.
        public static event Action Changed;

        public static void Set(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) { ResetToDefault(); return; }
            string full = Path.GetFullPath(folder.Trim());
            if (SameFolder(full, DefaultFolder)) PlayerPrefs.DeleteKey(Key);
            else PlayerPrefs.SetString(Key, full);
            PlayerPrefs.Save();
            Changed?.Invoke();
        }

        public static void ResetToDefault()
        {
            PlayerPrefs.DeleteKey(Key);
            PlayerPrefs.Save();
            Changed?.Invoke();
        }

        public static string Subfolder(string name) => Path.Combine(Folder, name);

        // Makes the folder and its Models, Events and Tours folders if they
        // aren't there. Throws if it can't.
        public static string Ensure()
        {
            string folder = Folder;
            Directory.CreateDirectory(folder);
            // (the one-tree layout has no folders by file type)
            if (!SceneFiles.TreeLayout)
                foreach (string sub in Subfolders) Directory.CreateDirectory(Path.Combine(folder, sub));
            return folder;
        }

        // Shows the folder (made first if need be) in Explorer, Finder or the
        // file manager. Returns an error message, or null.
        public static string Open()
        {
            try
            {
                string folder = Ensure();
                Application.OpenURL(new Uri(Path.GetFullPath(folder)).AbsoluteUri);
                return null;
            }
            catch (Exception ex)
            {
                return "Couldn't open the data folder " + Folder + ": " + ex.Message;
            }
        }

        // One file in a merged list.
        public sealed class Entry
        {
            // What the loaders keep: the path relative to the built-in folder
            // for a built-in file ("LHC/ATLAS.json"), or the full path (with
            // '/' separators) for one in the data folder.
            public string Name;
            // The dropdown label: the relative path without its extension,
            // with " (user)" on a data-folder file whose label a built-in
            // file already has.
            public string Label;
            public string FullPath;
            // A JSON file whose header says "hidden": true, or a picture or 3D
            // model: assets, shown only through the world files that include
            // them (they still load by name).
            public bool Hidden;
            public bool User;
        }

        // The files `accept` lets through in builtInRoot (StreamingAssets/
        // Models etc.) and then in the data folder's `subfolder`, each part
        // listed as FileListing.ListFiles does. Both are kept when names
        // clash; references by name find the built-in one first.
        public static List<Entry> List(string builtInRoot, string subfolder, Func<string, bool> accept)
        {
            var result = new List<Entry>();
            var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string relative in FileListing.ListFiles(builtInRoot, accept))
            {
                string full = FileListing.FullPath(builtInRoot, relative);
                var entry = new Entry
                {
                    Name = relative,
                    Label = FileListing.DisplayName(relative),
                    FullPath = full,
                    Hidden = IsHidden(full)
                };
                result.Add(entry);
                labels.Add(entry.Label);
            }

            string userRoot;
            try { userRoot = Subfolder(subfolder); }
            catch (Exception) { return result; }
            if (string.IsNullOrEmpty(builtInRoot) || SameFolder(userRoot, builtInRoot)) return result;

            foreach (string relative in FileListing.ListFiles(userRoot, accept))
            {
                string full = FileListing.FullPath(userRoot, relative);
                string label = FileListing.DisplayName(relative);
                if (labels.Contains(label)) label += " (user)";
                result.Add(new Entry
                {
                    Name = FileListing.Normalize(Path.GetFullPath(full)),
                    Label = label,
                    FullPath = full,
                    Hidden = IsHidden(full),
                    User = true
                });
            }

            // Files only in memory (MemoryFiles) at a place with no real
            // file: hidden, so they load by name without being listed.
            foreach (string inMemory in MemoryFiles.Under(subfolder))
            {
                string full = Path.Combine(Folder, inMemory.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(full) || (accept != null && !accept(full))) continue;
                result.Add(new Entry
                {
                    Name = FileListing.Normalize(Path.GetFullPath(full)),
                    Label = FileListing.DisplayName(string.IsNullOrEmpty(subfolder) ? inMemory : inMemory.Substring(subfolder.Length + 1)),
                    FullPath = full,
                    Hidden = true,
                    User = true
                });
            }
            return result;
        }

        private static bool IsHidden(string full) =>
            ModelFiles.IsModelPath(full) || ImageFiles.IsImagePath(full) ||
            string.Equals(Path.GetExtension(full), ".json", StringComparison.OrdinalIgnoreCase) && FileHeaderFlags.IsHidden(full);

        public static bool SameFolder(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            try
            {
                string x = FileListing.Normalize(Path.GetFullPath(a)).TrimEnd('/');
                string y = FileListing.Normalize(Path.GetFullPath(b)).TrimEnd('/');
                return string.Equals(x, y, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception) { return false; }
        }
    }
}
