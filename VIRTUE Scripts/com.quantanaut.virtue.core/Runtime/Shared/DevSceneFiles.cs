#if VIRTUE_DEV
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace VirtueCore.Shared
{
    // DEV builds only, for checking the scene format against the files it
    // was converted from: with VIRTUE_DEV_V4 set to a converted folder, a
    // model or event file read from StreamingAssets is read from its
    // converted copy instead (Models/X.json -> "X Model.vworld.json" or
    // "X.vworld.json", Events/Y.json -> "Y.vworld.json", the subject folders
    // as they are), so the same build, lists and saved settings show the
    // old files and the new side by side. Tours are left alone.
    public static class DevSceneFiles
    {
        private static string root;
        private static bool looked;
        private static Dictionary<string, string> oldModelNames;

        public static string Root
        {
            get
            {
                if (!looked)
                {
                    looked = true;
                    string r = Environment.GetEnvironmentVariable("VIRTUE_DEV_V4");
                    root = string.IsNullOrEmpty(r) || !Directory.Exists(r) ? null : r;
                    if (root != null) Debug.Log("DevSceneFiles: reading converted files from " + root);
                }
                return root;
            }
        }

        // Where each redirected text came from (the text object itself is the
        // key), so its includes resolve from its own folder.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<string, string> sources =
            new System.Runtime.CompilerServices.ConditionalWeakTable<string, string>();

        public static bool TryRedirect(string path, out string text)
        {
            text = null;
            if (Root == null || string.IsNullOrEmpty(path)) return false;
            string converted = Converted(path);
            if (converted == null) return false;
            text = File.ReadAllText(converted);
            sources.AddOrUpdate(text, converted);
            Debug.Log("DevSceneFiles: " + path + " -> " + converted);
            return true;
        }

        // The converted file a redirected text was read from, or null.
        public static string SourceOf(string text) =>
            text != null && sources.TryGetValue(text, out string p) ? p : null;

        // An include of the file at `from`: its full path and text. The path
        // must stay inside the converted folder ("/" starts at its root);
        // anything else is refused before it's opened.
        public static string ReadInclude(string from, string file, out string full)
        {
            full = Resolve(Root, from, file);
            return File.ReadAllText(full);
        }

        public static string Resolve(string place, string from, string file)
        {
            if (place == null) throw new FormatException("includes need a folder to read from");
            if (string.IsNullOrWhiteSpace(file) || file.IndexOf('\0') >= 0)
                throw new FormatException("an include needs a \"file\"");
            string f = file.Replace('\\', '/');
            if (f.StartsWith("//") || (f.Length > 1 && f[1] == ':'))
                throw new FormatException("include \"" + file + "\": only paths inside the file's own folder tree can be included");
            string rootFull = Path.GetFullPath(place).TrimEnd('/', '\\') + Path.DirectorySeparatorChar;
            string baseDir = f.StartsWith("/") ? rootFull : Path.GetDirectoryName(Path.GetFullPath(from)) + Path.DirectorySeparatorChar;
            string full = Path.GetFullPath(Path.Combine(baseDir, f.TrimStart('/')));
            if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
                throw new FormatException("include \"" + file + "\" points outside its folder tree");
            if (!full.EndsWith(".vworld.json", StringComparison.OrdinalIgnoreCase))
                throw new FormatException("include \"" + file + "\": only .vworld.json files can be included here");
            if (!File.Exists(full)) throw new FormatException("include \"" + file + "\" not found (looked for " + full + ")");
            // (a link inside the tree that points out of it)
            var info = new FileInfo(full);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new FormatException("include \"" + file + "\" is a link; links aren't followed");
            return full;
        }

        // The converted tour for an old tour (matched by its stops: count and
        // first title), or null.
        private static Dictionary<string, string> tours;

        public static string TourFor(Dictionary<string, object> oldRoot)
        {
            if (Root == null) return null;
            if (tours == null)
            {
                tours = new Dictionary<string, string>();
                foreach (string f in Directory.GetFiles(Root, "*.vtour.json", SearchOption.AllDirectories))
                {
                    if (!(MiniJson.Parse(File.ReadAllText(f)) is Dictionary<string, object> t)) continue;
                    string key = TourKey(t, "scenes");
                    if (key != null) tours[key] = f;
                }
            }
            string k = TourKey(oldRoot, "scenes");
            return k != null && tours.TryGetValue(k, out string p) ? p : null;
        }

        private static string TourKey(Dictionary<string, object> t, string list)
        {
            if (!(t.TryGetValue(list, out object sv) && sv is List<object> stops) || stops.Count == 0) return null;
            string title = stops[0] is Dictionary<string, object> s0 && s0.TryGetValue("text", out object tv) &&
                           tv is Dictionary<string, object> text && text.TryGetValue("title", out object ti) ? ti as string : "";
            string last = stops[stops.Count - 1] is Dictionary<string, object> sl && sl.TryGetValue("text", out object lv) &&
                          lv is Dictionary<string, object> lt && lt.TryGetValue("title", out object li) ? li as string : "";
            return stops.Count + "|" + title + "|" + last;
        }

        // The converted copy of an old events file (its name as a tour gives
        // it, relative to StreamingAssets/Events or a subfolder), or null.
        public static string ConvertedEvents(string eventFile)
        {
            if (Root == null || string.IsNullOrEmpty(eventFile)) return null;
            string events = Path.Combine(Application.streamingAssetsPath, "Events");
            string name = eventFile.Replace('\\', '/');
            foreach (string f in Directory.GetFiles(events, Path.GetFileName(name), SearchOption.AllDirectories))
                if (f.Replace('\\', '/').EndsWith(name, StringComparison.OrdinalIgnoreCase))
                    return Converted(f);
            return null;
        }

        // The converted copy of an old StreamingAssets file, or null.
        private static string Converted(string path)
        {
            string p = path.Replace('\\', '/');
            string sa = Application.streamingAssetsPath.Replace('\\', '/').TrimEnd('/') + "/";
            if (!p.StartsWith(sa, StringComparison.OrdinalIgnoreCase)) return null;
            string rel = p.Substring(sa.Length);
            int slash = rel.IndexOf('/');
            if (slash < 0 || !rel.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return null;
            string kind = rel.Substring(0, slash), rest = rel.Substring(slash + 1, rel.Length - slash - 1 - 5);
            string[] tries;
            if (kind.Equals("Models", StringComparison.OrdinalIgnoreCase))
                tries = new[] { rest + " Model.vworld.json", rest + ".vworld.json" };
            else if (kind.Equals("Events", StringComparison.OrdinalIgnoreCase))
                tries = new[] { rest + ".vworld.json" };
            else return null;
            foreach (string t in tries)
            {
                string full = Path.Combine(Root, t);
                if (File.Exists(full)) return full;
            }
            return null;
        }

        // An event file's included model, as the name the model list knows
        // (the old file it was converted from).
        public static string ModelName(string include)
        {
            string name = Path.GetFileName(include.Replace('\\', '/'));
            if (Root != null)
            {
                if (oldModelNames == null)
                {
                    oldModelNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    string models = Path.Combine(Application.streamingAssetsPath, "Models");
                    if (Directory.Exists(models))
                        foreach (string f in Directory.GetFiles(models, "*.json", SearchOption.AllDirectories))
                        {
                            string c = Converted(f);
                            if (c != null) oldModelNames[Path.GetFileName(c)] = Path.GetFileName(f);
                        }
                }
                if (oldModelNames.TryGetValue(name, out string old)) return old;
            }
            return SceneFormat.DefaultModelName(include);
        }
    }
}
#endif
