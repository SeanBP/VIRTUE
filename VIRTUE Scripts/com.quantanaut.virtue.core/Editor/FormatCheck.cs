using System;
using System.Collections.Generic;
using System.IO;
using VirtueCore.Shared;

namespace VirtueCore.Editor
{
    // Command-line check of the world-file reader, without building the app:
    // each file is read as the app reads it (MemoryFiles.ReadAllText, then
    // SceneFormat's translation to the loaders' layout) and the translation
    // is written out as JSON, or the error that stopped it.
    //
    //   set VIRTUE_FC_IN=<file>;<file>...   (world files, full paths)
    //   set VIRTUE_FC_OUT=<folder>
    //   set VIRTUE_FC_ROOT=<folder>         (optional: read as the app's folder)
    //   Unity.exe -batchmode -nographics -quit -projectPath "<project>" ^
    //     -executeMethod VirtueCore.Editor.FormatCheck.Run -logFile "<log>"
    //
    // For each NAME.virtue.json / .vworld.json: NAME.events.json (the event
    // loader's layout), NAME.model.json (the model loader's), or
    // NAME.error.txt.
    public static class FormatCheck
    {
        public static void Run()
        {
            string input = Environment.GetEnvironmentVariable("VIRTUE_FC_IN") ?? "";
            string output = Environment.GetEnvironmentVariable("VIRTUE_FC_OUT") ?? "";
            if (output.Length == 0) throw new InvalidOperationException("VIRTUE_FC_OUT isn't set");
            Directory.CreateDirectory(output);
            // (VIRTUE_FC_ROOT: a folder read as the app's own, for files
            // outside the project and their includes)
            string rootFolder = Environment.GetEnvironmentVariable("VIRTUE_FC_ROOT") ?? "";
            if (rootFolder.Length > 0) SceneFiles.UseAppRoot(rootFolder);
            foreach (string raw in input.Split(';'))
            {
                string path = raw.Trim();
                if (path.Length == 0) continue;
                string name = Path.GetFileName(path);
                foreach (string ext in new[] { ".virtue.json", ".vworld.json", ".json" })
                    if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) { name = name.Substring(0, name.Length - ext.Length); break; }
                string outBase = Path.Combine(output, name);
                foreach (string kind in new[] { "events", "model" })
                {
                    string file = outBase + "." + kind + ".json";
                    string err = outBase + "." + kind + ".error.txt";
                    if (File.Exists(file)) File.Delete(file);
                    if (File.Exists(err)) File.Delete(err);
                    try
                    {
                        string text = MemoryFiles.ReadAllText(path);
                        if (!(MiniJson.Parse(text) is Dictionary<string, object> root))
                            throw new FormatException("not a world file (no JSON object)");
                        if (!SceneFormat.IsScene(root)) throw new FormatException("not read as a scene file (SceneFormat.IsScene)");
                        Dictionary<string, object> old = kind == "events"
                            ? SceneFormat.ToOldEvents(root, path, SceneFiles.ReadInclude)
                            : SceneFormat.ToOldModel(root, path, SceneFiles.ReadInclude);
                        File.WriteAllText(file, Pretty(MiniJson.Serialize(old)));
                    }
                    catch (Exception e)
                    {
                        File.WriteAllText(err, e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace);
                    }
                }
            }
        }

        // One value per line where it helps a diff: a break after each
        // top-level comma and brace (strings left as they are).
        private static string Pretty(string json)
        {
            var sb = new System.Text.StringBuilder(json.Length + json.Length / 8);
            int depth = 0;
            bool inString = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                sb.Append(c);
                if (inString)
                {
                    if (c == '\\' && i + 1 < json.Length) sb.Append(json[++i]);
                    else if (c == '"') inString = false;
                    continue;
                }
                if (c == '"') inString = true;
                else if (c == '{' || c == '[') depth++;
                else if (c == '}' || c == ']') depth--;
                else if (c == ',' && depth <= 3) sb.Append('\n');
            }
            return sb.ToString();
        }
    }
}
