using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using VirtueCore.Platformer;
using VirtueCore.Shared;

namespace VirtueCore.Editor
{
    // For a Desktop standalone build, locks some StreamingAssets
    // files (see VirtueCore.Shared.LockedFiles):
    // - before the build, packs them, encrypted, into
    //   Assets/Resources/VirtueLocked/<pack>.bytes, so the build carries them
    //   inside its own asset files rather than as separate files;
    // - after it, deletes them (and any old StreamingAssets/Locked folder)
    //   from the built StreamingAssets, and the pack assets from the project.
    // In the project, and in the editor, the files stay where they are and
    // work as usual.
    //
    // Each lock: the passphrase, the message shown when it opens ({folder}
    // is the data folder), and the files or folders (relative to
    // StreamingAssets) it holds, each with where it goes in the user's data
    // folder. Folders take everything inside them.
    public sealed class LockedFilesBuild : IPreprocessBuildWithReport, IPostprocessBuildWithReport
    {
        private sealed class Lock
        {
            public string pack, passphrase, message;
            // { source in StreamingAssets, place in the data folder }
            public string[][] paths;
            // A section of a text file (from its heading to the next heading,
            // a line underlined with dashes) cut out and locked as its own
            // file: { file, heading, locked file }.
            public string[][] sections = new string[0][];
            // Extra files made here: { place in the data folder, text }.
            public string[][] extras = new string[0][];
        }

        private static readonly Lock[] Locks =
        {
            // The hidden platformer: opened by the code that starts it, in
            // memory only (LockedFiles.TryLoad) -- its finish_text gives the
            // next passphrase, so nothing is written yet.
            new Lock
            {
                pack = "a", passphrase = PlatformerGame.CodePhrase, message = "",
                paths = new[]
                {
                    new[] { "Models/Platformer.json", "Models/Platformer/Platformer.json" },
                    new[] { "Events/Platformer Events.json", "Events/Platformer/Platformer Events.json" }
                }
            },
            // The platformer's reward: the passphrase its finish_text gives.
            // Writes the SSC and the platformer's level (where the user can
            // see and change it, with a README) to the data folder, whether
            // or not the platformer was played first.
            new Lock
            {
                pack = "b", passphrase = "desertron",
                message = "The Superconducting Super Collider is unlocked",
                paths = new[]
                {
                    new[] { "Models/Particle Physics/SSC", "Models/Particle Physics/SSC" },
                    new[] { "Events/Particle Physics/SSC", "Events/Particle Physics/SSC" },
                    new[] { "Tours/SSC Tour.json", "Tours/SSC Tour.json" },
                    new[] { "Models/Platformer.json", "Models/Platformer/Platformer.json" },
                    new[] { "Events/Platformer Events.json", "Events/Platformer/Platformer Events.json" },
                    new[] { "SOURCES SSC.txt", "SOURCES SSC.txt" }
                },
                extras = new[] { new[] { "Models/Platformer/README.txt", PlatformerReadme.Text } }
            },
        };

        // The same locks for a project whose StreamingAssets is the 4.0.0
        // one-tree layout (no Models folder; see SceneFiles).
        private static readonly Lock[] TreeLocks =
        {
            new Lock
            {
                pack = "a", passphrase = PlatformerGame.CodePhrase, message = "",
                paths = new[]
                {
                    new[] { "Platformer/Platformer Model.vscene.json", "Platformer/Platformer Model.vscene.json" },
                    new[] { "Platformer/Platformer Events.vscene.json", "Platformer/Platformer Events.vscene.json" }
                }
            },
            new Lock
            {
                pack = "b", passphrase = "desertron",
                message = "The Superconducting Super Collider is unlocked",
                paths = new[]
                {
                    new[] { "Particle Physics/SSC", "Particle Physics/SSC" },
                    new[] { "Platformer/Platformer Model.vscene.json", "Platformer/Platformer Model.vscene.json" },
                    new[] { "Platformer/Platformer Events.vscene.json", "Platformer/Platformer Events.vscene.json" },
                    new[] { "SOURCES SSC.txt", "SOURCES SSC.txt" }
                },
                extras = new[] { new[] { "Platformer/README.txt", PlatformerReadme.TreeText } }
            },
        };

        private static Lock[] LocksFor(string streaming) =>
            Directory.Exists(Path.Combine(streaming, "Models")) ? Locks : TreeLocks;

        // (Lite ships without the platformer and the SSC: nothing to lock)
        private static readonly string[] Products = { "VIRTUE Desktop" };

        private const string PackFolder = "Assets/Resources/" + LockedFiles.ResourceFolder;

        public int callbackOrder => 100;

        private static bool Applies(BuildTarget target)
        {
            if (target != BuildTarget.StandaloneWindows64 && target != BuildTarget.StandaloneWindows &&
                target != BuildTarget.StandaloneOSX && target != BuildTarget.StandaloneLinux64)
                return false;
            return Products.Contains(PlayerSettings.productName);
        }

        // ---- Before the build: the packs ----

        public void OnPreprocessBuild(BuildReport report)
        {
            DeletePacks();
            if (!Applies(report.summary.platform)) return;
            MakePacks(Path.Combine(Application.dataPath, "StreamingAssets"));
        }

        public static void MakePacks(string streaming)
        {
            Directory.CreateDirectory(PackFolder);
            foreach (Lock l in LocksFor(streaming))
            {
                var files = new List<KeyValuePair<string, byte[]>>();
                foreach (string[] p in l.paths)
                {
                    string full = Path.Combine(streaming, p[0]);
                    if (File.Exists(full))
                        files.Add(new KeyValuePair<string, byte[]>(p[1], File.ReadAllBytes(full)));
                    else if (Directory.Exists(full))
                        foreach (string f in Directory.GetFiles(full, "*", SearchOption.AllDirectories)
                                     .Where(f => !f.EndsWith(".meta", StringComparison.OrdinalIgnoreCase))
                                     .OrderBy(f => f, StringComparer.Ordinal))
                            files.Add(new KeyValuePair<string, byte[]>(p[1] + "/" + Relative(full, f), File.ReadAllBytes(f)));
                    else
                        // Moved or renamed: stop, or it would ship unlocked.
                        throw new BuildFailedException("LockedFilesBuild: " + p[0] + " isn't in StreamingAssets. If it was moved, update Locks.");
                }
                if (files.Count == 0)
                {
                    Debug.LogWarning($"LockedFilesBuild: nothing to lock for pack {l.pack}");
                    continue;
                }
                foreach (string[] s in l.sections)
                {
                    string section = ReadSection(Path.Combine(streaming, s[0]), s[1], out _);
                    if (section == null)
                        Debug.LogWarning($"LockedFilesBuild: no \"{s[1]}\" section in {s[0]}");
                    else
                        files.Add(new KeyValuePair<string, byte[]>(s[2], new UTF8Encoding(false).GetBytes(section)));
                }
                foreach (string[] e in l.extras)
                    files.Add(new KeyValuePair<string, byte[]>(e[0], new UTF8Encoding(false).GetBytes(e[1].Replace("\r\n", "\n"))));

                string packPath = PackFolder + "/" + l.pack + ".bytes";
                LockedFiles.Write(packPath, l.passphrase, l.message, files);
                AssetDatabase.ImportAsset(packPath, ImportAssetOptions.ForceSynchronousImport);
                Debug.Log($"LockedFilesBuild: locked {files.Count} files in {packPath} ({new FileInfo(packPath).Length / 1024} KB)");
            }
        }

        private static void DeletePacks()
        {
            if (AssetDatabase.IsValidFolder(PackFolder)) AssetDatabase.DeleteAsset(PackFolder);
            else if (Directory.Exists(PackFolder)) Directory.Delete(PackFolder, true);
        }

        // ---- After the build: the built StreamingAssets ----

        public void OnPostprocessBuild(BuildReport report)
        {
            BuildTarget target = report.summary.platform;
            DeletePacks();
            if (!Applies(target)) return;

            string streaming = BuiltStreamingAssets(report.summary.outputPath, target);
            if (streaming == null || !Directory.Exists(streaming))
            {
                Debug.LogWarning("LockedFilesBuild: no StreamingAssets found for " + report.summary.outputPath);
                return;
            }
            Strip(streaming);
        }

        public static void Strip(string streaming)
        {
            // Packs from builds before they moved into the asset files.
            string old = Path.Combine(streaming, "Locked");
            if (Directory.Exists(old)) Directory.Delete(old, true);

            // Where the SSC was before the subject folders, in case a build
            // into the same folder kept the last build's copy.
            foreach (string was in new[] { "Models/SSC", "Events/SSC" })
                if (Directory.Exists(Path.Combine(streaming, was))) Directory.Delete(Path.Combine(streaming, was), true);

            // (by the project's layout: the built folder may still hold a
            // Models folder from a build before the one-tree layout)
            string project = Path.Combine(Application.dataPath, "StreamingAssets");
            foreach (Lock l in LocksFor(Directory.Exists(project) ? project : streaming))
            {
                foreach (string[] p in l.paths)
                {
                    string full = Path.Combine(streaming, p[0]);
                    if (File.Exists(full)) File.Delete(full);
                    else if (Directory.Exists(full)) Directory.Delete(full, true);
                    if (File.Exists(full + ".meta")) File.Delete(full + ".meta");
                    // A folder the locked files leave empty goes too (an
                    // empty "Platformer" folder would give it away).
                    for (string dir = Path.GetDirectoryName(full);
                         dir != null && dir.Length > streaming.TrimEnd('/', '\\').Length && Directory.Exists(dir)
                         && !Directory.EnumerateFileSystemEntries(dir).Any();
                         dir = Path.GetDirectoryName(dir))
                        Directory.Delete(dir);
                }
                foreach (string[] s in l.sections)
                {
                    // From the project's own copy: a build into the same
                    // folder can leave the last build's (already cut) copy.
                    string built = Path.Combine(streaming, s[0]);
                    string source = Path.Combine(Application.dataPath, "StreamingAssets", s[0]);
                    if (!File.Exists(source)) source = built;
                    if (ReadSection(source, s[1], out string rest) != null)
                        File.WriteAllText(built, rest, new UTF8Encoding(false));
                }
            }
            Debug.Log("LockedFilesBuild: removed the locked files from " + streaming);
        }

        // The section under `heading` in a text file (null if the file or
        // heading isn't there), and the file's text without it.
        private static string ReadSection(string path, string heading, out string rest)
        {
            rest = null;
            if (!File.Exists(path)) return null;
            string text = File.ReadAllText(path);
            string nl = text.Contains("\r\n") ? "\r\n" : "\n";
            List<string> lines = text.Replace("\r\n", "\n").Split('\n').ToList();
            int start = lines.FindIndex(x => x.Trim() == heading);
            if (start < 0) return null;
            int end = lines.Count;
            for (int j = start + 2; j + 1 < lines.Count; j++)
                if (lines[j].Trim().Length > 0 && lines[j + 1].TrimStart().StartsWith("---"))
                {
                    end = j;
                    break;
                }
            List<string> section = lines.GetRange(start, end - start);
            lines.RemoveRange(start, end - start);
            rest = string.Join(nl, lines);
            while (section.Count > 0 && section[section.Count - 1].Trim().Length == 0) section.RemoveAt(section.Count - 1);
            return string.Join(nl, section) + nl;
        }

        private static string Relative(string root, string file)
        {
            string r = Path.GetFullPath(root).TrimEnd('\\', '/');
            return Path.GetFullPath(file).Substring(r.Length + 1).Replace('\\', '/');
        }

        private static string BuiltStreamingAssets(string outputPath, BuildTarget target)
        {
            if (target == BuildTarget.StandaloneOSX)
                return Path.Combine(outputPath, "Contents", "Resources", "Data", "StreamingAssets");
            string dir = Path.GetDirectoryName(outputPath);
            string name = Path.GetFileNameWithoutExtension(outputPath);
            return Path.Combine(dir, name + "_Data", "StreamingAssets");
        }
    }
}
