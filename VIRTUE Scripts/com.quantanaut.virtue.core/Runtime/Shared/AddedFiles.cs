using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace VirtueCore.Shared
{
    // Files the user adds on Mobile (the file browser's Add File): copied
    // into the app's own storage, <persistentDataPath>/<kind> ("Events",
    // "Models", "Tours"), so they are listed again the next time the app
    // opens without being picked again. The loaders list them by full path
    // after the built-in files.
    public static class AddedFiles
    {
        // In the one-tree layout (SceneFiles.TreeLayout) every kind goes to
        // the user's root, "user:/", where includes look: scene files are
        // told apart from tours by their extension, not their folder.
        public static string Folder(string kind) =>
            SceneFiles.TreeLayout ? SceneFiles.UserRoot : Path.Combine(Application.persistentDataPath, kind);

        // The added files of a kind with one of the extensions (".json"),
        // by name. (One-tree layout: scene files for "Models" and "Events",
        // tours for "Tours", and any other extension given, such as ".fbx".)
        public static List<string> List(string kind, params string[] extensions)
        {
            var found = new List<string>();
            string folder = Folder(kind);
            if (!Directory.Exists(folder)) return found;
            try
            {
                foreach (string file in Directory.GetFiles(folder))
                {
                    if (Path.GetFileName(file).StartsWith(".")) continue;
                    if (SceneFiles.TreeLayout)
                    {
                        bool tour = SceneFiles.IsTourPath(file), scene = SceneFiles.IsScenePath(file);
                        if (tour || scene)
                        {
                            if (tour == (kind == "Tours")) found.Add(file);
                            continue;
                        }
                        if (Array.Exists(extensions, e => string.Equals(e, ".json", StringComparison.OrdinalIgnoreCase)))
                            extensions = Array.FindAll(extensions, e => !string.Equals(e, ".json", StringComparison.OrdinalIgnoreCase));
                    }
                    string ext = Path.GetExtension(file);
                    foreach (string e in extensions)
                    {
                        if (string.Equals(ext, e, StringComparison.OrdinalIgnoreCase)) { found.Add(file); break; }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("Couldn't list " + folder + ": " + ex.Message);
            }
            found.Sort((a, b) => string.Compare(Path.GetFileName(a), Path.GetFileName(b), StringComparison.OrdinalIgnoreCase));
            return found;
        }

        // Whether path is one of the added files.
        public static bool IsAdded(string path)
        {
            if (string.IsNullOrEmpty(path) || !Path.IsPathRooted(path)) return false;
            string full = Path.GetFullPath(path);
            if (full.StartsWith(Path.GetFullPath(Application.persistentDataPath), StringComparison.OrdinalIgnoreCase)) return true;
            return SceneFiles.TreeLayout && !string.IsNullOrEmpty(SceneFiles.UserRoot)
                && full.StartsWith(Path.GetFullPath(SceneFiles.UserRoot).TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        // Copies a picked file in. A file of the same name already added is
        // only replaced if the user says so (asked in the browser's style).
        // added gets the copy's path; failed gets a message.
        public static void Add(string kind, string picked, FileBrowser.Source style,
                               Action<string> added, Action<string> failed)
        {
            if (string.IsNullOrEmpty(picked) || !File.Exists(picked))
            {
                failed?.Invoke("Couldn't read the picked file.");
                return;
            }
            string dest = Path.Combine(Folder(kind), Path.GetFileName(picked));
            if (File.Exists(dest) && !SamePath(dest, picked))
            {
                FileBrowser.Ask(style, "\"" + Path.GetFileNameWithoutExtension(dest) + "\" is already added. Replace it?",
                                "Replace", () => Copy(picked, dest, added, failed));
                return;
            }
            Copy(picked, dest, added, failed);
        }

        private static void Copy(string picked, string dest, Action<string> added, Action<string> failed)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                if (!SamePath(dest, picked)) File.Copy(picked, dest, true);
            }
            catch (Exception ex)
            {
                failed?.Invoke("Couldn't add the file: " + ex.Message);
                return;
            }
            added?.Invoke(dest);
        }

        // Deletes an added file (and nothing else).
        public static bool Remove(string path)
        {
            if (!IsAdded(path)) return false;
            try
            {
                if (File.Exists(path)) File.Delete(path);
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning("Couldn't remove " + path + ": " + ex.Message);
                return false;
            }
        }

        private static bool SamePath(string a, string b) =>
            string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
    }
}
