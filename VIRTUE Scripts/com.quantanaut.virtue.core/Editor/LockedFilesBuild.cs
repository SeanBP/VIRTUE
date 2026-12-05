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
    // After a Desktop or Lite standalone build, moves some of the built
    // StreamingAssets files into locked packs (StreamingAssets/Locked, see
    // VirtueCore.Shared.LockedFiles). In the project, and in the editor, the
    // files stay where they are and work as usual.
    //
    // Each lock: the passphrase, the message shown when it opens, and the
    // files or folders (relative to StreamingAssets) it holds. Folders take
    // everything inside them.
    public sealed class LockedFilesBuild : IPostprocessBuildWithReport
    {
        private sealed class Lock
        {
            public string pack, passphrase, message;
            public string[] paths;
            // A section of a text file (from its heading to the next heading,
            // a line underlined with dashes) cut out and locked as its own
            // file: { file, heading, locked file }.
            public string[][] sections = new string[0][];
        }

        private static readonly Lock[] Locks =
        {
            // The hidden platformer: opened by the code that starts it.
            new Lock
            {
                pack = "a", passphrase = PlatformerGame.CodePhrase, message = "",
                paths = new[] { "Models/Platformer.json", "Events/Platformer Events.json" }
            },
            // The platformer's reward: the passphrase its finish_text gives.
            new Lock
            {
                pack = "b", passphrase = "desertron",
                message = "The Superconducting Super Collider is unlocked:\nfind the SSC in the model, event and tour lists.",
                paths = new[] { "Models/SSC", "Events/SSC", "Tours/SSC Tour.json" },
                sections = new[] { new[] { "SOURCES.txt", "SUPERCONDUCTING SUPER COLLIDER (SSC)", "SOURCES SSC.txt" } }
            },
        };

        private static readonly string[] Products = { "VIRTUE Desktop", "VIRTUE Lite" };

        public int callbackOrder => 100;

        public void OnPostprocessBuild(BuildReport report)
        {
            BuildTarget target = report.summary.platform;
            if (target != BuildTarget.StandaloneWindows64 && target != BuildTarget.StandaloneWindows &&
                target != BuildTarget.StandaloneOSX && target != BuildTarget.StandaloneLinux64)
                return;
            if (!Products.Contains(PlayerSettings.productName)) return;

            string streaming = BuiltStreamingAssets(report.summary.outputPath, target);
            if (streaming == null || !Directory.Exists(streaming))
            {
                Debug.LogWarning("LockedFilesBuild: no StreamingAssets found for " + report.summary.outputPath);
                return;
            }
            Pack(streaming);
        }

        public static void Pack(string streaming)
        {
            foreach (Lock l in Locks)
            {
                var files = new List<KeyValuePair<string, byte[]>>();
                var sources = new List<string>();
                foreach (string rel in l.paths)
                {
                    string full = Path.Combine(streaming, rel);
                    if (File.Exists(full))
                        sources.Add(full);
                    else if (Directory.Exists(full))
                        sources.AddRange(Directory.GetFiles(full, "*", SearchOption.AllDirectories)
                            .Where(f => !f.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f, StringComparer.Ordinal));
                }
                if (sources.Count == 0)
                {
                    Debug.LogWarning($"LockedFilesBuild: nothing to lock for pack {l.pack} ({string.Join(", ", l.paths)})");
                    continue;
                }
                foreach (string f in sources)
                    files.Add(new KeyValuePair<string, byte[]>(Relative(streaming, f), File.ReadAllBytes(f)));
                foreach (string[] s in l.sections)
                {
                    string cut = CutSection(Path.Combine(streaming, s[0]), s[1]);
                    if (cut == null)
                        Debug.LogWarning($"LockedFilesBuild: no \"{s[1]}\" section in {s[0]}");
                    else
                        files.Add(new KeyValuePair<string, byte[]>(s[2], new UTF8Encoding(false).GetBytes(cut)));
                }

                string packPath = Path.Combine(streaming, LockedFiles.FolderName, l.pack + LockedFiles.Extension);
                LockedFiles.Write(packPath, l.passphrase, l.message, files);

                foreach (string f in sources) File.Delete(f);
                foreach (string rel in l.paths)
                {
                    string full = Path.Combine(streaming, rel);
                    if (Directory.Exists(full)) Directory.Delete(full, true);
                }
                Debug.Log($"LockedFilesBuild: locked {files.Count} files in {packPath} ({new FileInfo(packPath).Length / 1024} KB)");
            }
        }

        // Writes the text file without the section under `heading` and
        // returns the section, or null if the file or heading isn't there.
        // Read from the project's own copy: a build into the same folder can
        // leave the last build's (already cut) copy in place.
        private static string CutSection(string path, string heading)
        {
            string rel = Path.GetFileName(path);
            string source = Path.Combine(Application.dataPath, "StreamingAssets", rel);
            if (!File.Exists(source)) source = path;
            if (!File.Exists(source)) return null;
            string text = File.ReadAllText(source);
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
            File.WriteAllText(path, string.Join(nl, lines), new UTF8Encoding(false));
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
