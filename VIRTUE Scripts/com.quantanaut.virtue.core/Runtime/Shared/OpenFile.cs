using System;
using System.Diagnostics;
using System.IO;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace VirtueCore.Shared
{
    // Opens a local file (the user guide PDF) in the system's default app.
    //
    // macOS: Application.OpenURL("file://" + path) failed in the Steam
    // builds. That string isn't a valid URL when the path has spaces (Steam's
    // library is under "~/Library/Application Support/Steam/..."), and under
    // Steam the game runs with the overlay injected. "/usr/bin/open <path>"
    // takes a plain path and is what Finder's double-click does; Steam's
    // DYLD_INSERT_LIBRARIES is removed so the overlay isn't loaded into it.
    // If open can't start, an escaped file URL goes to OpenURL instead.
    public static class OpenFile
    {
        public static void Open(string path)
        {
            path = Path.GetFullPath(path);
            if (!File.Exists(path))
            {
                Debug.LogError("[OpenFile] Not found: " + path);
                return;
            }

            if (Application.platform == RuntimePlatform.OSXPlayer || Application.platform == RuntimePlatform.OSXEditor)
            {
                try
                {
                    var info = new ProcessStartInfo("/usr/bin/open", "\"" + path.Replace("\"", "\\\"") + "\"")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    info.EnvironmentVariables.Remove("DYLD_INSERT_LIBRARIES");
                    using (Process p = Process.Start(info))
                    {
                        if (p != null)
                        {
                            Debug.Log("[OpenFile] open " + path);
                            return;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning("[OpenFile] /usr/bin/open failed (" + ex.Message + "), trying OpenURL");
                }
                Application.OpenURL(new Uri(path).AbsoluteUri);
                return;
            }

            if (Application.platform == RuntimePlatform.LinuxPlayer || Application.platform == RuntimePlatform.LinuxEditor)
            {
                Application.OpenURL(new Uri(path).AbsoluteUri);
                return;
            }

            // Windows (and anything else): a plain path, as before.
            Application.OpenURL(path);
        }
    }
}
