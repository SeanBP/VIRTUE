using System;
using System.Collections.Generic;
using UnityEngine;

// Which subfolder each bundled model/event/tour file is in, for the
// dropdowns. Mobile's files are Resources assets, and at runtime a
// TextAsset only knows its bare name ("ATLAS"), not that it sat in
// Resources/Models/CERN -- so the folders come from an index,
// Resources/VirtueFileFolders.json, which Editor/ResourceFolderIndex.cs
// regenerates whenever those files change and before every build.
//
// Only the labels change: files are still looked up by their bare name
// everywhere else (Resources names, header references, tours).
public static class ResourceFolders
{
    public const string IndexResource = "VirtueFileFolders";

    [Serializable]
    public class Entry
    {
        public string category;   // "Models", "Events" or "Tours"
        public string name;       // Resources name, no extension
        public string folder;     // e.g. "CERN" (or "A/B"), '/'-separated
    }

    [Serializable]
    public class Index
    {
        public List<Entry> entries = new List<Entry>();
    }

    private static Dictionary<string, string> folders;

    private static void EnsureLoaded()
    {
        if (folders != null) return;

        folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        TextAsset asset = Resources.Load<TextAsset>(IndexResource);
        if (asset == null) return;

        try
        {
            Index index = JsonUtility.FromJson<Index>(asset.text);
            if (index?.entries == null) return;
            foreach (Entry e in index.entries)
            {
                if (e != null && !string.IsNullOrEmpty(e.name) && !string.IsNullOrEmpty(e.folder))
                    folders[e.category + "/" + e.name] = e.folder;
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning("Couldn't read " + IndexResource + ": " + ex.Message);
        }
    }

    // The dropdown label for a file: its innermost folder (the facility,
    // e.g. "LHC/ATLAS", "EIC/ePIC", "DESY/H1") and its name. Mobile leaves
    // the lab out ("CERN/LHC/ATLAS" on desktop) so names fit the narrow
    // dropdown fields at a readable size; the full path still orders the
    // list (SortKey).
    public static string DisplayName(string category, string name)
    {
        EnsureLoaded();
        if (string.IsNullOrEmpty(name) || !folders.TryGetValue(category + "/" + name, out string folder))
            return name;
        int slash = folder.LastIndexOf('/');
        return (slash >= 0 ? folder.Substring(slash + 1) : folder) + "/" + name;
    }

    // The file's folder path, "CERN/ATLAS" if it's in a subfolder, otherwise
    // just its name -- what the desktop editions show, used here to keep the
    // list grouped by lab (CompareDisplayNames).
    public static string SortKey(string category, string name)
    {
        EnsureLoaded();
        return !string.IsNullOrEmpty(name) && folders.TryGetValue(category + "/" + name, out string folder)
            ? folder + "/" + name
            : name;
    }

    // Orders sort keys the way the desktop editions list files: at each
    // level, files before subfolders, each alphabetically (so top-level
    // files come first, then CERN/..., Fermilab/..., and so on).
    public static int CompareDisplayNames(string a, string b)
    {
        string[] pa = (a ?? "").Split('/');
        string[] pb = (b ?? "").Split('/');

        for (int i = 0; ; i++)
        {
            bool aFile = i == pa.Length - 1;
            bool bFile = i == pb.Length - 1;

            if (aFile && !bFile) return -1;
            if (bFile && !aFile) return 1;

            int c = string.Compare(pa[i], pb[i], StringComparison.OrdinalIgnoreCase);
            if (c != 0 || aFile) return c;
        }
    }
}
