using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using UnityEngine;

namespace VirtueCore.Shared
{
    // The app's own files (StreamingAssets) where they aren't a folder on
    // disk: on Android they're entries ("assets/...") in the APK, which is a
    // zip. Read here with System.IO.Compression, so (unlike UnityWebRequest or
    // Resources) they can be read on any thread -- files are parsed off the
    // main thread, and includes are read while parsing.
    //
    // The rest of the code sees them as files under an ordinary absolute
    // folder name, VirtualRoot (SceneFiles.AppRoot there); MemoryFiles,
    // FileListing, FileHeaderFlags and SceneFiles ask here first.
    public static class AppFiles
    {
        public const string VirtualRoot = "/virtue-app";

        private static readonly object gate = new object();
        private static string archivePath;              // null: StreamingAssets is a folder
        private static ZipArchive archive;
        private static Dictionary<string, ZipArchiveEntry> entries;   // relative path -> entry

        // Whether StreamingAssets is read from an archive. Set on the main
        // thread before anything is read (SceneFiles.CacheRoots).
        public static bool InArchive => archivePath != null;

        public static void Init()
        {
            string apk = null;
            if (Application.platform == RuntimePlatform.Android) apk = Application.dataPath;
#if VIRTUE_DEV
            // For checks on Windows: read the content from a built APK.
            string dev = Environment.GetEnvironmentVariable("VIRTUE_DEV_APK");
            if (!string.IsNullOrEmpty(dev) && File.Exists(dev)) apk = dev;
#endif
            lock (gate)
            {
                if (apk == archivePath) return;
                archive?.Dispose();
                archive = null;
                entries = null;
                archivePath = apk;
            }
        }

        private static Dictionary<string, ZipArchiveEntry> Entries()
        {
            // (called with gate held)
            if (entries != null) return entries;
            entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            try
            {
                archive = new ZipArchive(File.OpenRead(archivePath), ZipArchiveMode.Read);
                foreach (ZipArchiveEntry e in archive.Entries)
                {
                    string n = e.FullName.Replace('\\', '/');
                    // (assets/bin is Unity's own data)
                    if (!n.StartsWith("assets/", StringComparison.Ordinal) || n.StartsWith("assets/bin/", StringComparison.Ordinal)
                        || n.EndsWith("/", StringComparison.Ordinal)) continue;
                    entries[n.Substring(7)] = e;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("AppFiles: can't read " + archivePath + ": " + ex.Message);
            }
            return entries;
        }

        // The path under VirtualRoot ("Particle Physics/x.vworld.json"), or null.
        private static string Relative(string path)
        {
            if (archivePath == null || string.IsNullOrEmpty(path)) return null;
            string p = path.Replace('\\', '/');
            // (Path.GetFullPath makes it "C:/virtue-app/..." on Windows checks)
            string root = p.StartsWith(VirtualRoot + "/", StringComparison.Ordinal) ? VirtualRoot
                : p.StartsWith(FullRoot + "/", StringComparison.OrdinalIgnoreCase) ? FullRoot : null;
            if (root != null)
            {
                p = p.Substring(root.Length + 1);
                // No ".." or empty segments: paths come from SceneFiles.Resolve
                // already normalized, but a stray one finds nothing.
                foreach (string seg in p.Split('/'))
                    if (seg.Length == 0 || seg == "." || seg == "..") return null;
                return p;
            }
            return null;
        }

        private static string fullRoot;
        private static string FullRoot => fullRoot ?? (fullRoot = Path.GetFullPath(VirtualRoot).Replace('\\', '/').TrimEnd('/'));

        public static bool IsRoot(string path)
        {
            if (archivePath == null || path == null) return false;
            string p = path.Replace('\\', '/').TrimEnd('/');
            return p == VirtualRoot || string.Equals(p, FullRoot, StringComparison.OrdinalIgnoreCase);
        }

        public static bool Exists(string path)
        {
            string rel = Relative(path);
            if (rel == null) return false;
            lock (gate) return Entries().ContainsKey(rel);
        }

        // The whole file as text (a leading BOM dropped); false if it isn't one.
        public static bool TryRead(string path, out string text) => TryRead(path, int.MaxValue, out text);

        // Its first maxBytes or so, for header checks.
        public static bool TryRead(string path, int maxBytes, out string text)
        {
            text = null;
            if (!TryReadBytes(path, maxBytes, out byte[] buffer, out int read)) return false;
            int skip = read >= 3 && buffer[0] == 0xEF && buffer[1] == 0xBB && buffer[2] == 0xBF ? 3 : 0;
            text = Encoding.UTF8.GetString(buffer, skip, read - skip);
            return true;
        }

        // The whole file's bytes (an image object's picture); false if it isn't one.
        public static bool TryReadBytes(string path, out byte[] data)
        {
            data = null;
            if (!TryReadBytes(path, int.MaxValue, out byte[] buffer, out int read)) return false;
            if (read < buffer.Length) Array.Resize(ref buffer, read);
            data = buffer;
            return true;
        }

        private static bool TryReadBytes(string path, int maxBytes, out byte[] buffer, out int read)
        {
            buffer = null;
            read = 0;
            string rel = Relative(path);
            if (rel == null) return false;
            lock (gate)
            {
                if (!Entries().TryGetValue(rel, out ZipArchiveEntry e)) return false;
                using (Stream s = e.Open())
                {
                    long size = Math.Min(e.Length, maxBytes);
                    buffer = new byte[size];
                    while (read < size)
                    {
                        int n = s.Read(buffer, read, (int)(size - read));
                        if (n <= 0) break;
                        read += n;
                    }
                }
                return true;
            }
        }

        // Relative paths of the files `accept` lets through (it's given the
        // full path), sorted as FileListing sorts a folder: at each level
        // files first, then subfolders, each case-insensitively; names that
        // start with "." skipped.
        public static List<string> List(Func<string, bool> accept)
        {
            var result = new List<string>();
            if (archivePath == null) return result;
            lock (gate)
                foreach (string rel in Entries().Keys)
                {
                    bool hidden = false;
                    foreach (string seg in rel.Split('/')) if (seg.StartsWith(".")) hidden = true;
                    if (hidden) continue;
                    if (accept == null || accept(VirtualRoot + "/" + rel)) result.Add(rel);
                }
            result.Sort(CompareListed);
            return result;
        }

        private static int CompareListed(string a, string b)
        {
            string[] pa = a.Split('/'), pb = b.Split('/');
            for (int i = 0; ; i++)
            {
                bool aFile = i == pa.Length - 1, bFile = i == pb.Length - 1;
                if (aFile && !bFile) return -1;
                if (bFile && !aFile) return 1;
                int c = string.Compare(pa[i], pb[i], StringComparison.OrdinalIgnoreCase);
                if (c != 0 || aFile) return c;
            }
        }
    }
}
