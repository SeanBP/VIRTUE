using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace VirtueCore.Shared
{
    // Files a build keeps locked until a passphrase is typed. Each pack holds
    // some files, encrypted with its passphrase; the packs are made at build
    // time (LockedFilesBuild, in the editor) and built into the app's own
    // asset files as Resources/VirtueLocked/<pack>.bytes, so a build has no
    // separate locked files. The right passphrase writes a pack's files to the
    // user's data folder (UserDataFolder: Models/..., Events/..., Tours/...),
    // where they then stay like any other file there -- never into the app's
    // own folder. A passphrase is compared as lower-case letters and digits
    // only, so "Desertron", "DESERTRON" and "deser tron" are the same; the
    // arrow characters are kept too, for codes typed with the arrow keys.
    //
    // In the editor the packs aren't used (the files are in StreamingAssets),
    // unless a test sets Root.
    public static class LockedFiles
    {
        public const string ResourceFolder = "VirtueLocked";
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("VLCK1");

        // In a pack's message, replaced by the data folder.
        public const string FolderToken = "{folder}";

        // Where the files go: the data folder, unless set otherwise (for a
        // test, which also lets the editor use packs in Resources).
        public static string Root
        {
            get => root ?? UserDataFolder.Folder;
            set { root = value; packs = null; }
        }
        private static string root;

        private sealed class Pack
        {
            public string name;
            public byte[] data;
            public int length;
            public byte[] salt, check;
        }

        private static List<Pack> packs;

        public static string Normalize(string phrase)
        {
            var sb = new StringBuilder();
            foreach (char c in phrase ?? "")
            {
                if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
                else if (c == '↑' || c == '↓' || c == '←' || c == '→') sb.Append(c);
            }
            return sb.ToString();
        }

        // The longest passphrase among the packs (0 when there are none), so
        // a listener knows how much typing to keep.
        public static int LongestPhrase
        {
            get
            {
                int n = 0;
                foreach (Pack p in Packs()) n = Math.Max(n, p.length);
                return n;
            }
        }

        // Tries a whole passphrase. True if it opened a pack; `message` is the
        // pack's message, `written` the files put in the data folder (files
        // already there are left as they are, in case they've been edited).
        public static bool TryUnlock(string phrase, out string message, out List<string> written)
        {
            message = null;
            written = new List<string>();
            string normal = Normalize(phrase);
            foreach (Pack p in Packs())
                if (p.length == normal.Length && Matches(p, normal))
                    return Open(p, normal, out message, written);
            return false;
        }

        // Like TryUnlock, but writes nothing: the pack's files are kept in
        // memory (MemoryFiles), loadable by name as if they were in the data
        // folder, until the app closes. `loaded` lists them.
        public static bool TryLoad(string phrase, out List<string> loaded)
        {
            loaded = new List<string>();
            string normal = Normalize(phrase);
            foreach (Pack p in Packs())
                if (p.length == normal.Length && Matches(p, normal))
                    return Open(p, normal, out _, loaded, toMemory: true);
            return false;
        }

        // Tries every passphrase against the end of what's been typed.
        public static bool TryUnlockEnding(string typed, out string message, out List<string> written)
        {
            message = null;
            written = new List<string>();
            string normal = Normalize(typed);
            foreach (Pack p in Packs())
            {
                if (p.length == 0 || p.length > normal.Length) continue;
                string end = normal.Substring(normal.Length - p.length);
                if (Matches(p, end))
                    return Open(p, end, out message, written);
            }
            return false;
        }

        private static List<Pack> Packs()
        {
            if (packs != null) return packs;
            packs = new List<Pack>();
            if (Application.isEditor && root == null) return packs;
            try
            {
                foreach (TextAsset asset in Resources.LoadAll<TextAsset>(ResourceFolder))
                {
                    byte[] data = asset.bytes;
                    int at = 0;
                    if (data == null || data.Length < Magic.Length + 1 + 16 + 32 + 16) continue;
                    byte[] magic = Slice(data, ref at, Magic.Length);
                    if (!Same(magic, Magic)) continue;
                    int length = data[at++];
                    byte[] salt = Slice(data, ref at, 16);
                    byte[] check = Slice(data, ref at, 32);
                    packs.Add(new Pack { name = asset.name, data = data, length = length, salt = salt, check = check });
                }
            }
            catch (Exception ex) { Debug.LogWarning("LockedFiles: " + ex.Message); }
            return packs;
        }

        private static byte[] Slice(byte[] data, ref int at, int count)
        {
            byte[] part = new byte[count];
            Array.Copy(data, at, part, 0, count);
            at += count;
            return part;
        }

        private static bool Matches(Pack p, string normal) => Same(Hash("check", p.salt, normal), p.check);

        private static bool Open(Pack p, string normal, out string message, List<string> written, bool toMemory = false)
        {
            message = null;
            string folder = Root;
            try
            {
                byte[] all = p.data;
                int at = Magic.Length + 1 + 16 + 32;
                byte[] iv = new byte[16];
                Array.Copy(all, at, iv, 0, 16);
                at += 16;

                byte[] plain;
                using (Aes aes = Aes.Create())
                {
                    aes.Key = Hash("key", p.salt, normal);
                    aes.IV = iv;
                    using (ICryptoTransform dec = aes.CreateDecryptor())
                        plain = dec.TransformFinalBlock(all, at, all.Length - at);
                }

                string baseDir = Path.GetFullPath(folder).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
                using (var z = new GZipStream(new MemoryStream(plain), CompressionMode.Decompress))
                using (var r = new BinaryReader(z, Encoding.UTF8))
                {
                    message = (r.ReadString() ?? "").Replace(FolderToken, folder);
                    int count = r.ReadInt32();
                    for (int i = 0; i < count; i++)
                    {
                        string relative = r.ReadString();
                        byte[] data = r.ReadBytes(r.ReadInt32());
                        if (toMemory)
                        {
                            MemoryFiles.Add(relative, data);
                            written.Add(relative);
                            continue;
                        }
                        string target = Path.GetFullPath(Path.Combine(baseDir, relative));
                        if (!target.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase)) continue;
                        if (File.Exists(target)) continue;
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        File.WriteAllBytes(target, data);
                        written.Add(relative);
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogError("LockedFiles: couldn't unlock " + p.name + ": " + ex.Message);
                message = "Couldn't write the unlocked files to " + folder + ":\n" + ex.Message +
                          "\nChoose another data folder (Browse, at the bottom of any file window) and try again.";
                return true;
            }
        }

        // ---- Making a pack (LockedFilesBuild) ----

        // files: path relative to the data folder ("Models/SSC/GEM.json") and contents.
        public static void Write(string packPath, string passphrase, string message, IList<KeyValuePair<string, byte[]>> files)
        {
            string normal = Normalize(passphrase);
            if (normal.Length == 0 || normal.Length > 255) throw new ArgumentException("A passphrase needs 1 to 255 letters or digits.");

            byte[] payload;
            using (var ms = new MemoryStream())
            {
                using (var z = new GZipStream(ms, CompressionMode.Compress))
                using (var w = new BinaryWriter(z, Encoding.UTF8))
                {
                    w.Write(message ?? "");
                    w.Write(files.Count);
                    foreach (var f in files)
                    {
                        w.Write(f.Key.Replace('\\', '/'));
                        w.Write(f.Value.Length);
                        w.Write(f.Value);
                    }
                }
                payload = ms.ToArray();
            }

            byte[] salt = new byte[16], iv = new byte[16];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(salt);
                rng.GetBytes(iv);
            }

            byte[] cipher;
            using (Aes aes = Aes.Create())
            {
                aes.Key = Hash("key", salt, normal);
                aes.IV = iv;
                using (ICryptoTransform enc = aes.CreateEncryptor())
                    cipher = enc.TransformFinalBlock(payload, 0, payload.Length);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(packPath));
            using (var w = new BinaryWriter(File.Create(packPath)))
            {
                w.Write(Magic);
                w.Write((byte)normal.Length);
                w.Write(salt);
                w.Write(Hash("check", salt, normal));
                w.Write(iv);
                w.Write(cipher);
            }
            packs = null;
        }

        private static byte[] Hash(string purpose, byte[] salt, string normal)
        {
            byte[] a = Encoding.UTF8.GetBytes(purpose), b = Encoding.UTF8.GetBytes(normal);
            byte[] all = new byte[a.Length + salt.Length + b.Length];
            Buffer.BlockCopy(a, 0, all, 0, a.Length);
            Buffer.BlockCopy(salt, 0, all, a.Length, salt.Length);
            Buffer.BlockCopy(b, 0, all, a.Length + salt.Length, b.Length);
            using (SHA256 sha = SHA256.Create()) return sha.ComputeHash(all);
        }

        private static bool Same(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
    }
}
