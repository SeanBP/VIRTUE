using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using VirtueCore.Shared;

// Mobile's files in the 4.0.0 one-tree layout (SceneFiles): the built-in
// ones in StreamingAssets (inside the APK on a phone: AppFiles), listed by
// their path in the tree ("Particle Physics/BNL/EIC/ePIC Events.vscene.json"),
// and the ones the user added (AddedFiles), by full path.
public static class TreeFiles
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void Layout() => SceneFiles.TreeLayout = true;

    // A listed name's full path.
    public static string Full(string name) =>
        string.IsNullOrEmpty(name) || Path.IsPathRooted(name) ? name : Path.Combine(SceneFiles.AppRoot, name);

    public static string Read(string name) => MemoryFiles.ReadAllText(Full(name));

    public static bool Exists(string name) => SceneFiles.FileExists(Full(name));

    // The built-in files `accept` lets through, by path in the tree.
    public static List<string> List(Func<string, bool> accept) => FileListing.ListFiles(SceneFiles.AppRoot, accept);

    // Whether a file is marked hidden (read from its start only).
    public static bool IsHidden(string name) => FileHeaderFlags.IsHidden(Full(name));

    // The name without folders or extension ("ePIC Events").
    public static string Bare(string name)
    {
        string file = Path.GetFileName((name ?? "").Replace('\\', '/'));
        return SceneFiles.StripExtension(file) ?? Path.GetFileNameWithoutExtension(file);
    }

    // The dropdown label: the innermost folder and the name ("EIC/ePIC
    // Events"), so names fit the phone's narrow fields; an added file's
    // own name.
    public static string Label(string name)
    {
        if (string.IsNullOrEmpty(name) || Path.IsPathRooted(name)) return Bare(name);
        string p = name.Replace('\\', '/');
        int slash = p.LastIndexOf('/');
        if (slash < 0) return Bare(p);
        string folder = p.Substring(0, slash);
        int up = folder.LastIndexOf('/');
        return (up >= 0 ? folder.Substring(up + 1) : folder) + "/" + Bare(p);
    }

    // The order key: the path without the extension ("Particle Physics/BNL/
    // EIC/ePIC Events"), for ResourceFolders.CompareDisplayNames; the
    // browser shows files by it.
    public static string Key(string name)
    {
        if (string.IsNullOrEmpty(name) || Path.IsPathRooted(name)) return Bare(name);
        string p = name.Replace('\\', '/');
        return SceneFiles.StripExtension(p) ?? p;
    }
}
