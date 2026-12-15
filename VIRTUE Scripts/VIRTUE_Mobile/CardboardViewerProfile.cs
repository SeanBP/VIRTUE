using System;
using System.Collections.Generic;
using System.Text;

// A Cardboard viewer's lens settings, as carried by the QR code printed on
// the viewer (read by VR mode's scan button; see ViewerScanner.java).
//
// The code's link is either the original Cardboard's https://g.co/cardboard
// (fixed values, below) or https://google.com/cardboard/cfg?p=<data>, where
// <data> is URL-safe base64 (no padding) of a small protocol-buffer message,
// Google's "DeviceParams" (cardboard_device.proto in the open-source
// Cardboard SDK). Lengths are in meters, angles in degrees:
//    1 vendor, 2 model (strings)
//    3 screen_to_lens_distance, 4 inter_lens_distance, 6 tray_to_lens_distance (floats)
//    5 left_eye_field_of_view_angles (packed floats: outer, inner, bottom, top)
//    7 distortion_coefficients (packed floats: k1, k2, ...)
//   11 vertical_alignment (0 bottom tray, 1 centred, 2 top tray)
//   12 primary_button (unused here)
// Decoded by hand; there's no protobuf library in the project.
public class CardboardViewerProfile
{
    public enum Alignment { Bottom = 0, Center = 1, Top = 2 }

    public string Vendor = "";
    public string Model = "";
    public float ScreenToLens;
    public float InterLens;
    public float TrayToLens;
    public Alignment VerticalAlignment = Alignment.Bottom;
    public float[] FieldOfView = new float[0];
    public float[] Distortion = new float[0];

    // The message itself, kept so the profile can be saved and re-read.
    public byte[] Encoded = new byte[0];

    public string Name
    {
        get
        {
            string name = (Vendor + " " + Model).Trim();
            return name.Length > 0 ? name : "Cardboard viewer";
        }
    }

    // The original Cardboard (2014), whose QR code holds no data. These are
    // the bytes the Cardboard SDK uses for it (cardboard_v1.cc):
    // "Google, Inc." "Cardboard v1", 42 mm to the lens, 60 mm between lenses,
    // 40 degree fields of view, 35 mm tray, k = 0.441, 0.156, bottom tray.
    private static readonly byte[] CardboardV1 =
    {
        0x0a, 0x0c, 0x47, 0x6f, 0x6f, 0x67, 0x6c, 0x65, 0x2c, 0x20, 0x49,
        0x6e, 0x63, 0x2e, 0x12, 0x0c, 0x43, 0x61, 0x72, 0x64, 0x62, 0x6f,
        0x61, 0x72, 0x64, 0x20, 0x76, 0x31, 0x1d, 0x31, 0x08, 0x2c, 0x3d,
        0x25, 0x8f, 0xc2, 0x75, 0x3d, 0x2a, 0x10, 0x00, 0x00, 0x20, 0x42,
        0x00, 0x00, 0x20, 0x42, 0x00, 0x00, 0x20, 0x42, 0x00, 0x00, 0x20,
        0x42, 0x35, 0x29, 0x5c, 0x0f, 0x3d, 0x3a, 0x08, 0xc1, 0xca, 0xe1,
        0x3e, 0x77, 0xbe, 0x1f, 0x3e, 0x58, 0x00, 0x60, 0x01,
    };

    // A scanned link -> profile. error says why not, for the on-screen hint.
    public static bool TryFromUrl(string url, out CardboardViewerProfile profile, out string error)
    {
        profile = null;
        error = null;
        string u = (url ?? "").Trim();
        string lower = u.ToLowerInvariant();
        int scheme = lower.IndexOf("://", StringComparison.Ordinal);
        string rest = scheme >= 0 ? lower.Substring(scheme + 3) : lower;

        if (rest == "g.co/cardboard" || rest.StartsWith("g.co/cardboard/", StringComparison.Ordinal)
            || rest.StartsWith("g.co/cardboard?", StringComparison.Ordinal))
        {
            return TryDecode(CardboardV1, out profile, out error);
        }

        if (!(rest.StartsWith("google.com/cardboard/cfg", StringComparison.Ordinal)
              || rest.StartsWith("www.google.com/cardboard/cfg", StringComparison.Ordinal)))
        {
            error = "Not a Cardboard viewer code";
            return false;
        }

        string p = QueryParameter(u, "p");
        if (string.IsNullOrEmpty(p))
        {
            error = "The viewer code has no settings";
            return false;
        }

        byte[] bytes;
        try
        {
            bytes = DecodeBase64Url(p);
        }
        catch (FormatException)
        {
            error = "Couldn't read the viewer code";
            return false;
        }
        return TryDecode(bytes, out profile, out error);
    }

    // The protocol-buffer message -> profile.
    public static bool TryDecode(byte[] data, out CardboardViewerProfile profile, out string error)
    {
        profile = null;
        error = null;
        var result = new CardboardViewerProfile { Encoded = (byte[])data.Clone() };
        var fov = new List<float>();
        var distortion = new List<float>();
        try
        {
            int pos = 0;
            while (pos < data.Length)
            {
                ulong key = ReadVarint(data, ref pos);
                int field = (int)(key >> 3);
                int wire = (int)(key & 7);
                switch (wire)
                {
                    case 0:   // varint
                    {
                        ulong v = ReadVarint(data, ref pos);
                        if (field == 11 && v <= 2) result.VerticalAlignment = (Alignment)(int)v;
                        break;
                    }
                    case 5:   // 32-bit: a single (unpacked) float
                    {
                        float f = ReadFloat(data, ref pos);
                        switch (field)
                        {
                            case 3: result.ScreenToLens = f; break;
                            case 4: result.InterLens = f; break;
                            case 6: result.TrayToLens = f; break;
                            case 5: fov.Add(f); break;
                            case 7: distortion.Add(f); break;
                        }
                        break;
                    }
                    case 2:   // length-delimited: string or packed floats
                    {
                        int length = checked((int)ReadVarint(data, ref pos));
                        if (length < 0 || pos + length > data.Length) throw new FormatException();
                        if (field == 1) result.Vendor = Encoding.UTF8.GetString(data, pos, length);
                        else if (field == 2) result.Model = Encoding.UTF8.GetString(data, pos, length);
                        else if (field == 5 || field == 7)
                        {
                            var list = field == 5 ? fov : distortion;
                            int end = pos + length, q = pos;
                            while (q + 4 <= end) list.Add(ReadFloat(data, ref q));
                        }
                        pos += length;
                        break;
                    }
                    case 1:   // 64-bit (not used by this message)
                        pos += 8;
                        break;
                    default:
                        throw new FormatException();
                }
                if (pos > data.Length) throw new FormatException();
            }
        }
        catch (Exception)
        {
            error = "Couldn't read the viewer code";
            return false;
        }

        result.FieldOfView = fov.ToArray();
        result.Distortion = distortion.ToArray();

        // Sanity limits: a phone viewer's lenses are a few centimetres away.
        if (!(result.ScreenToLens > 0.01f && result.ScreenToLens < 0.2f)
            || !(result.InterLens > 0.02f && result.InterLens < 0.12f))
        {
            error = "The viewer code's lens settings look wrong";
            return false;
        }
        profile = result;
        return true;
    }

    public static bool TryFromSaved(string base64, out CardboardViewerProfile profile)
    {
        profile = null;
        if (string.IsNullOrEmpty(base64)) return false;
        try
        {
            return TryDecode(Convert.FromBase64String(base64), out profile, out _);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public string ToSaved() => Convert.ToBase64String(Encoded);

    private static ulong ReadVarint(byte[] data, ref int pos)
    {
        ulong value = 0;
        for (int shift = 0; shift < 64; shift += 7)
        {
            if (pos >= data.Length) throw new FormatException();
            byte b = data[pos++];
            value |= (ulong)(b & 0x7f) << shift;
            if ((b & 0x80) == 0) return value;
        }
        throw new FormatException();
    }

    private static float ReadFloat(byte[] data, ref int pos)
    {
        if (pos + 4 > data.Length) throw new FormatException();
        // Protocol buffers are little-endian, as are Android and Windows.
        byte[] b = { data[pos], data[pos + 1], data[pos + 2], data[pos + 3] };
        if (!BitConverter.IsLittleEndian) Array.Reverse(b);
        pos += 4;
        return BitConverter.ToSingle(b, 0);
    }

    private static byte[] DecodeBase64Url(string s)
    {
        string b = Uri.UnescapeDataString(s).Replace('-', '+').Replace('_', '/');
        switch (b.Length % 4)
        {
            case 2: b += "=="; break;
            case 3: b += "="; break;
            case 1: throw new FormatException();
        }
        return Convert.FromBase64String(b);
    }

    private static string QueryParameter(string url, string name)
    {
        int q = url.IndexOf('?');
        if (q < 0) return null;
        string query = url.Substring(q + 1);
        int hash = query.IndexOf('#');
        if (hash >= 0) query = query.Substring(0, hash);
        foreach (string pair in query.Split('&'))
        {
            int eq = pair.IndexOf('=');
            string key = eq >= 0 ? pair.Substring(0, eq) : pair;
            if (key == name) return eq >= 0 ? pair.Substring(eq + 1) : "";
        }
        return null;
    }
}
