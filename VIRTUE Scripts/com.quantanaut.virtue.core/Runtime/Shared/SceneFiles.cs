using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace VirtueCore.Shared
{
    // The 4.0.0 one-tree layout: scene files (*.vworld.json) and tours
    // (*.vtour.json) organised by subject in one tree, in two places -- the
    // app's own (StreamingAssets, "app:/") and the user's data folder
    // (UserDataFolder, "user:/").
    //
    // An include is a path relative to the including file's folder, in that
    // file's own place: "RHIC.vworld.json", "../EIC/EIC.vworld.json",
    // "/Particle Physics/CERN/LHC/LHC.vworld.json" (from the root of its own
    // place), or in a named place: "app:/...", "user:/...". ".." stops at the
    // root. A data-folder file looks for an include in the data folder first,
    // then at the same path in the app; an app file looks only in the app.
    //
    // Files are untrusted (anyone can share one), so an include can't leave
    // its place: drive letters, "\\server" and "//server" paths, NUL, links
    // (reparse points) and anything that isn't a .vworld.json are refused.
    public static class SceneFiles
    {
        // World files are NAME.virtue.json (tours are world files too, Sean
        // 2026-12-31); the two older extensions still load: .vworld.json as
        // a world in the old names ("events", "event"), .vtour.json as an
        // old tour.
        public const string WorldExtension = ".virtue.json";
        public const string SceneExtension = ".vworld.json";
        public const string TourExtension = ".vtour.json";

        public static bool IsWorldPath(string path) =>
            path != null && path.EndsWith(WorldExtension, StringComparison.OrdinalIgnoreCase);

        // Set by an edition that uses the one-tree layout (Lite), before its
        // lists are made; the others keep Models / Events / Tours.
        public static bool TreeLayout;

        // Read once on the main thread (files are parsed on others, where
        // PlayerPrefs can't be read), and again when the data folder changes.
        private static string appRoot, userRoot;

        public static void CacheRoots()
        {
            AppFiles.Init();
            appRoot = AppFiles.InArchive ? AppFiles.VirtualRoot : Application.streamingAssetsPath;
            userRoot = UserDataFolder.Folder;
        }

        // A folder read as the app's own (the editor's format check reads
        // files outside the project so: VirtueCore.Editor.FormatCheck).
        public static void UseAppRoot(string folder) => appRoot = folder;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Init()
        {
            CacheRoots();
            UserDataFolder.Changed += CacheRoots;
        }

        // (on Android, AppFiles.VirtualRoot: the files are in the APK)
        public static string AppRoot => appRoot ?? Application.streamingAssetsPath;
        public static string UserRoot => userRoot ?? UserDataFolder.Folder;

        public static bool IsScenePath(string path) =>
            path != null && (path.EndsWith(SceneExtension, StringComparison.OrdinalIgnoreCase) || IsWorldPath(path));
        public static bool IsTourPath(string path) =>
            path != null && path.EndsWith(TourExtension, StringComparison.OrdinalIgnoreCase);

        // "LHC/ATLAS.vworld.json" -> "LHC/ATLAS"; other names unchanged.
        public static string StripExtension(string path)
        {
            if (IsWorldPath(path)) return path.Substring(0, path.Length - WorldExtension.Length);
            if (IsScenePath(path)) return path.Substring(0, path.Length - SceneExtension.Length);
            if (IsTourPath(path)) return path.Substring(0, path.Length - TourExtension.Length);
            return null;
        }

        // ---- Includes ----

        // SceneFormat.IncludeReader: an include's text, and its full path.
        public static string ReadInclude(string from, string file, out string full)
        {
            full = Resolve(from, file);
            return MemoryFiles.ReadAllText(full);
        }

        // The full path an include names, or FormatException saying why not.
        public static string Resolve(string from, string file)
        {
            if (string.IsNullOrWhiteSpace(file)) throw new FormatException("an include has no \"file\"");
            if (!IsScenePath(file.Trim()))
                throw new FormatException("include \"" + file + "\": only world files (" + WorldExtension + ") can be included");
            return Resolve(from, file, "include");
        }

        // The full path an image object's "file" names (the same rules as an
        // include's, for ImageFiles' kinds), or FormatException saying why not.
        public static string ResolveImage(string from, string file)
        {
            if (string.IsNullOrWhiteSpace(file)) throw new FormatException("an image needs a \"file\"");
            if (!ImageFiles.IsImagePath(file.Trim()))
                throw new FormatException("image \"" + file + "\": not a picture VIRTUE reads (" + ImageFiles.ExtensionList + ")");
            if (string.IsNullOrEmpty(from))
                throw new FormatException("image \"" + file + "\": the world isn't a file, so its pictures can't be found");
            return Resolve(from, file, "image");
        }

        // The full path a model object's "file" names (the same rules as an
        // include's, for ModelFiles' kinds), or FormatException saying why not.
        public static string ResolveModel(string from, string file)
        {
            if (string.IsNullOrWhiteSpace(file)) throw new FormatException("a 3D model needs a \"file\"");
            if (!ModelFiles.IsModelPath(file.Trim()))
                throw new FormatException("3D model \"" + file + "\": not a 3D model file VIRTUE reads (" + ModelFiles.ExtensionList + ")");
            if (string.IsNullOrEmpty(from))
                throw new FormatException("3D model \"" + file + "\": the world isn't a file, so its 3D models can't be found");
            return Resolve(from, file, "3D model");
        }

        private static string Resolve(string from, string file, string what)
        {
            string f = file.Trim();
            if (f.IndexOf('\0') >= 0 || f.IndexOf('\\') >= 0)
                throw new FormatException(what + " \"" + file + "\": paths use \"/\" only");
            if (f.StartsWith("//") || (f.Length >= 2 && f[1] == ':' && char.IsLetter(f[0])))
                throw new FormatException(what + " \"" + file + "\": not a path inside VIRTUE's folders");

            bool fromUser = Under(UserRoot, from, out string fromRel);
            if (!fromUser && !Under(AppRoot, from, out fromRel))
                throw new FormatException(what + " \"" + file + "\": the file it's in isn't in the app's or the data folder");

            // The place and the path in it, as folder names.
            bool user = fromUser, named = false;
            string rest = f;
            if (rest.StartsWith("app:/", StringComparison.Ordinal)) { user = false; named = true; rest = rest.Substring(5); }
            else if (rest.StartsWith("user:/", StringComparison.Ordinal)) { user = true; named = true; rest = rest.Substring(6); }
            var parts = new List<string>();
            if (!named && !rest.StartsWith("/"))
            {
                string[] dir = fromRel.Split('/');
                for (int i = 0; i < dir.Length - 1; i++) parts.Add(dir[i]);   // (the file's folder)
            }
            foreach (string seg in rest.Split('/'))
            {
                if (seg.Length == 0 || seg == ".") continue;
                if (seg == "..")
                {
                    if (parts.Count == 0) throw new FormatException(what + " \"" + file + "\": goes above the root of its folder");
                    parts.RemoveAt(parts.Count - 1);
                    continue;
                }
                if (seg.StartsWith(".")) throw new FormatException(what + " \"" + file + "\": hidden files and folders can't be used");
                parts.Add(seg);
            }
            string relative = string.Join("/", parts);

            string tried = null;
            if (user)
            {
                string full = Place(UserRoot, relative);
                if (Exists(full)) return full;
                tried = full;
                if (named) throw new FormatException(what + " \"" + file + "\": no such file (" + full + ")");
            }
            string app = Place(AppRoot, relative);
            if (Exists(app)) return app;
            throw new FormatException(what + " \"" + file + "\": no such file (" + (tried != null ? tried + ", " : "") + app + ")");
        }

        // Whether path is inside root, and its path there ("a/b.vworld.json").
        private static bool Under(string root, string path, out string relative)
        {
            relative = null;
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(path)) return false;
            try
            {
                string r = FileListing.Normalize(Path.GetFullPath(root)).TrimEnd('/') + "/";
                string p = FileListing.Normalize(Path.GetFullPath(path));
                if (!p.StartsWith(r, StringComparison.OrdinalIgnoreCase)) return false;
                relative = p.Substring(r.Length);
                return true;
            }
            catch (Exception) { return false; }
        }

        // root + relative, checked to stay inside root and not to pass
        // through a link.
        private static string Place(string root, string relative)
        {
            string full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!Under(root, full, out _)) throw new FormatException("include \"" + relative + "\": outside its folder");
            string r = Path.GetFullPath(root).TrimEnd('\\', '/');
            for (string d = Path.GetDirectoryName(full); d != null && d.Length > r.Length; d = Path.GetDirectoryName(d))
                if (Directory.Exists(d) && (File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0)
                    throw new FormatException("include \"" + relative + "\": goes through a link");
            if (File.Exists(full) && (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                throw new FormatException("include \"" + relative + "\": is a link");
            return full;
        }

        private static bool Exists(string full) => File.Exists(full) || AppFiles.Exists(full) || MemoryFiles.TryGet(full, out _);

        // Whether a listed file can be read: on disk, in the APK (AppFiles)
        // or in memory (MemoryFiles).
        public static bool FileExists(string path) => !string.IsNullOrEmpty(path) && Exists(path);

        // ---- What a scene file is ----

        // Whether a scene file has scenes (its top level has "scenes", or
        // "events" in the older names), read without parsing the file. False
        // if it can't be read.
        public static bool HasEvents(string path)
        {
            if (ImageFiles.IsImagePath(path)) return false;   // (a picture: a world of one static image)
            if (ModelFiles.IsModelPath(path)) return false;   // (a 3D model file: no events)
            try
            {
                string text = MemoryFiles.ReadAllText(path);
                return SceneFormat.TopLevelKeys(text).Contains("events");
            }
            catch (Exception) { return false; }
        }
    }
}
