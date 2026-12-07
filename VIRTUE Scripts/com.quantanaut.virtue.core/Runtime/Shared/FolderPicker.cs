using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

namespace VirtueCore.Shared
{
    // The system's own choose-a-folder dialog, without a plugin: on Windows
    // through PowerShell's FolderBrowserDialog, on macOS through AppleScript
    // (choose folder), on Linux through zenity or kdialog. Runs on a worker
    // thread; poll the task (it never throws).
    public static class FolderPicker
    {
        public sealed class Result
        {
            public string Folder;   // null if cancelled or failed
            public string Error;    // why it failed, or null
        }

        public static Task<Result> PickAsync(string title, string start)
        {
#if UNITY_EDITOR
            string chosen = UnityEditor.EditorUtility.OpenFolderPanel(title, start ?? "", "");
            return Task.FromResult(new Result { Folder = string.IsNullOrEmpty(chosen) ? null : chosen });
#else
            RuntimePlatform platform = Application.platform;
            return Task.Run(() =>
            {
                try { return Pick(platform, title, start); }
                catch (Exception ex) { return new Result { Error = ex.Message }; }
            });
#endif
        }

        private static Result Pick(RuntimePlatform platform, string title, string start)
        {
            if (string.IsNullOrEmpty(start) || !Directory.Exists(start))
                start = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

            switch (platform)
            {
                case RuntimePlatform.WindowsPlayer:
                {
                    string script =
                        "Add-Type -AssemblyName System.Windows.Forms\n" +
                        "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8\n" +
                        "$d = New-Object System.Windows.Forms.FolderBrowserDialog\n" +
                        "$d.Description = " + PsQuote(title) + "\n" +
                        "$d.ShowNewFolderButton = $true\n" +
                        "$d.SelectedPath = " + PsQuote(start) + "\n" +
                        "$o = New-Object System.Windows.Forms.Form\n" +
                        "$o.TopMost = $true\n" +
                        "if ($d.ShowDialog($o) -eq [System.Windows.Forms.DialogResult]::OK) { [Console]::Out.Write($d.SelectedPath) }\n";
                    string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
                    return Run("powershell.exe", "-NoProfile -NonInteractive -STA -WindowStyle Hidden -EncodedCommand " + encoded, null);
                }
                case RuntimePlatform.OSXPlayer:
                {
                    string script =
                        "try\n" +
                        "  set f to choose folder with prompt " + AsQuote(title) + " default location (POSIX file " + AsQuote(start) + ")\n" +
                        "on error number -128\n" +
                        "  return \"\"\n" +
                        "end try\n" +
                        "return POSIX path of f\n";
                    return Run("/usr/bin/osascript", "-", script);
                }
                case RuntimePlatform.LinuxPlayer:
                {
                    Result r = Run("zenity", "--file-selection --directory --title=" + ShQuote(title) +
                                             " --filename=" + ShQuote(start.TrimEnd('/') + "/"), null);
                    if (r.Error == null) return r;
                    Result k = Run("kdialog", "--getexistingdirectory " + ShQuote(start) + " --title " + ShQuote(title), null);
                    if (k.Error == null) return k;
                    return new Result { Error = "No folder dialog found: install zenity or kdialog." };
                }
                default:
                    return new Result { Error = "Choosing a folder isn't supported here." };
            }
        }

        // Exit code 0 with a path: chosen; anything else: cancelled. A
        // program that can't start is an error.
        private static Result Run(string file, string arguments, string input)
        {
            var info = new ProcessStartInfo(file, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = input != null,
                StandardOutputEncoding = Encoding.UTF8
            };
            Process p;
            try { p = Process.Start(info); }
            catch (Win32Exception ex) { return new Result { Error = file + ": " + ex.Message }; }
            if (p == null) return new Result { Error = file + " didn't start." };
            using (p)
            {
                if (input != null)
                {
                    p.StandardInput.Write(input);
                    p.StandardInput.Close();
                }
                Task<string> errors = p.StandardError.ReadToEndAsync();
                string output = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                errors.Wait(1000);
                string folder = (output ?? "").Trim();
                if (p.ExitCode != 0 || folder.Length == 0) return new Result();
                // AppleScript and zenity end a folder with '/'.
                if (folder.Length > 1 && folder.EndsWith("/")) folder = folder.TrimEnd('/');
                if (folder.Length == 0) folder = "/";
                return new Result { Folder = folder };
            }
        }

        private static string PsQuote(string s) => "'" + (s ?? "").Replace("'", "''") + "'";

        private static string AsQuote(string s) => "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        // For Mono's argument splitting: double quotes, with \ and " escaped.
        private static string ShQuote(string s) => "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }
}
