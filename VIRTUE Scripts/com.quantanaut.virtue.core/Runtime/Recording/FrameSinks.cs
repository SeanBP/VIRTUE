using System;
using System.Diagnostics;
using System.IO;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace VirtueCore.Recording
{
    // Somewhere to send a recording's frames: an MP4 (through the system's
    // own encoder) or, where there isn't one, a folder of numbered PNGs.
    // Frames are RGBA bytes, bottom row first.
    public interface IFrameSink
    {
        string OutputPath { get; }
        void Write(byte[] rgba);
        void Finish();   // throws if the file couldn't be completed
        void Abort();    // stops and deletes what was written
    }

    public static class FrameSinks
    {
        // An MP4 sink for this platform, or a PNG sequence when there is no
        // encoder (note then says why). basePath has no extension.
        public static IFrameSink OpenVideo(string basePath, int width, int height, int fps, out string note)
        {
            note = null;
            try
            {
                // In the editor, the editor's own system decides (whatever
                // platform the project builds for).
#if UNITY_EDITOR_WIN || (!UNITY_EDITOR && UNITY_STANDALONE_WIN)
                return new MediaFoundationSink(basePath + ".mp4", width, height, fps);
#elif UNITY_EDITOR_OSX || (!UNITY_EDITOR && UNITY_STANDALONE_OSX)
                return new AVFoundationSink(basePath + ".mp4", width, height, fps);
#elif UNITY_EDITOR_LINUX || (!UNITY_EDITOR && UNITY_STANDALONE_LINUX)
                string ffmpeg = FfmpegSink.Find();
                if (ffmpeg != null)
                    return new FfmpegSink(ffmpeg, basePath + ".mp4", width, height, fps);
                note = "ffmpeg isn't installed, so the video was saved as PNG frames.";
#else
                note = "This platform has no video encoder, so the video was saved as PNG frames.";
#endif
            }
            catch (Exception ex)
            {
                note = "The video encoder couldn't start (" + ex.Message + "), so the video was saved as PNG frames.";
                UnityEngine.Debug.LogWarning("Recorder: " + ex);
            }
            return new PngSequenceSink(basePath, width, height);
        }

        public static void SavePng(string path, byte[] rgba, int width, int height)
        {
            byte[] png = ImageConversion.EncodeArrayToPNG(rgba, GraphicsFormat.R8G8B8A8_UNorm, (uint)width, (uint)height);
            File.WriteAllBytes(path, png);
        }

        // RGBA, bottom row first -> BGRA, top row first (into dst).
        public static void ToBgraTopDown(byte[] rgba, byte[] dst, int width, int height)
        {
            int row = width * 4;
            for (int y = 0; y < height; y++)
            {
                int s = (height - 1 - y) * row, d = y * row;
                for (int x = 0; x < row; x += 4)
                {
                    dst[d + x] = rgba[s + x + 2];
                    dst[d + x + 1] = rgba[s + x + 1];
                    dst[d + x + 2] = rgba[s + x];
                    dst[d + x + 3] = 255;
                }
            }
        }
    }

    // Where screenshots and videos go: the user's Pictures / Videos (Movies
    // on macOS) folder, in a VIRTUE subfolder.
    public static class RecorderPaths
    {
        // Decided at run time (not by build target), so the editor saves
        // where its own system keeps them whatever platform it builds for.
        private static bool IsMac =>
            Application.platform == RuntimePlatform.OSXPlayer || Application.platform == RuntimePlatform.OSXEditor;

        public static string Pictures() => Folder(Environment.SpecialFolder.MyPictures, "Pictures");

        public static string Videos() =>
            IsMac ? Folder(null, "Movies") : Folder(Environment.SpecialFolder.MyVideos, "Videos");

        private static string Folder(Environment.SpecialFolder? special, string homeName)
        {
            string root = null;
            if (special.HasValue && !IsMac)
            {
                try { root = Environment.GetFolderPath(special.Value); } catch { root = null; }
            }
            if (string.IsNullOrEmpty(root))
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                if (string.IsNullOrEmpty(home)) home = Environment.GetEnvironmentVariable("HOME") ?? ".";
                root = Path.Combine(home, homeName);
            }
            string folder = Path.Combine(root, "VIRTUE");
            Directory.CreateDirectory(folder);
            return folder;
        }

        public static string Stamp() => DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");

        // A path in folder that doesn't exist yet: VIRTUE_<stamp><suffix>.
        public static string NewBase(string folder, string extension)
        {
            string stamp = Stamp();
            string basePath = Path.Combine(folder, "VIRTUE_" + stamp);
            int n = 2;
            while (File.Exists(basePath + extension) || Directory.Exists(basePath))
                basePath = Path.Combine(folder, "VIRTUE_" + stamp + "_" + n++);
            return basePath;
        }
    }

    // A folder of frame_00001.png, frame_00002.png, ...
    public sealed class PngSequenceSink : IFrameSink
    {
        private readonly int width, height;
        private int count;

        public string OutputPath { get; }

        public PngSequenceSink(string folder, int width, int height)
        {
            OutputPath = folder;
            this.width = width;
            this.height = height;
            Directory.CreateDirectory(folder);
        }

        public void Write(byte[] rgba)
        {
            count++;
            FrameSinks.SavePng(Path.Combine(OutputPath, "frame_" + count.ToString("00000") + ".png"), rgba, width, height);
        }

        public void Finish() { }

        public void Abort()
        {
            try { Directory.Delete(OutputPath, true); } catch { }
        }
    }

    // Pipes raw frames to the system's ffmpeg (Linux has no built-in
    // encoder; ffmpeg is in every distribution's packages).
    public sealed class FfmpegSink : IFrameSink
    {
        private readonly Process process;
        private readonly Stream input;
        private readonly System.Text.StringBuilder errors = new System.Text.StringBuilder();

        public string OutputPath { get; }

        public static string Find()
        {
            string path = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (string dir in path.Split(Path.PathSeparator))
            {
                if (string.IsNullOrEmpty(dir)) continue;
                string candidate = Path.Combine(dir, "ffmpeg");
                if (File.Exists(candidate)) return candidate;
            }
            foreach (string candidate in new[] { "/usr/bin/ffmpeg", "/usr/local/bin/ffmpeg", "/snap/bin/ffmpeg" })
                if (File.Exists(candidate)) return candidate;
            return null;
        }

        public FfmpegSink(string ffmpeg, string path, int width, int height, int fps)
        {
            OutputPath = path;
            var info = new ProcessStartInfo
            {
                FileName = ffmpeg,
                Arguments = "-y -loglevel error -f rawvideo -pix_fmt rgba -s " + width + "x" + height +
                            " -framerate " + fps + " -i - -vf vflip -c:v libx264 -preset medium -crf 18" +
                            " -pix_fmt yuv420p -movflags +faststart \"" + path + "\"",
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            process = new Process { StartInfo = info };
            process.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (errors) errors.AppendLine(e.Data); };
            process.Start();
            process.BeginErrorReadLine();
            input = process.StandardInput.BaseStream;
        }

        public void Write(byte[] rgba)
        {
            input.Write(rgba, 0, rgba.Length);
        }

        public void Finish()
        {
            input.Close();
            if (!process.WaitForExit(120000))
            {
                try { process.Kill(); } catch { }
                throw new IOException("ffmpeg didn't finish");
            }
            if (process.ExitCode != 0 || !File.Exists(OutputPath))
            {
                string message;
                lock (errors) message = errors.ToString().Trim();
                throw new IOException("ffmpeg failed" + (message.Length > 0 ? ": " + message : ""));
            }
        }

        public void Abort()
        {
            try { input.Close(); } catch { }
            try { if (!process.HasExited) process.Kill(); } catch { }
            try { process.WaitForExit(5000); } catch { }
            try { File.Delete(OutputPath); } catch { }
        }
    }
}
