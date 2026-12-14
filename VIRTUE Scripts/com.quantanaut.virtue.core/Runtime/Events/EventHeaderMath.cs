using System;
using UnityEngine;

namespace VirtueCore.Events
{
    public static class EventHeaderMath
    {
        public static float LengthUnitToScale(string unit)
        {
            return unit switch
            {
                "m" => 1.0f,
                "cm" => 0.01f,
                "mm" => 0.001f,
                _ => 1.0f,
            };
        }

        public static double EnergyUnitToScale(string unit)
        {
            return unit switch
            {
                "ev" => Math.Pow(10, 0),
                "kev" => Math.Pow(10, 3),
                "mev" => Math.Pow(10, 6),
                "gev" => Math.Pow(10, 9),
                "tev" => Math.Pow(10, 12),
                "pev" => Math.Pow(10, 15),
                "eev" => Math.Pow(10, 18),
                _ => Math.Pow(10, 9),
            };
        }

        // Upper limit for time_before / time_after (in the file's time unit)
        // and speed. Events used to be capped at 9999 ns; this is only a
        // guard against nonsense input, not a real limit.
        public const float MaxTime = 1e20f;
        public const float MaxSpeed = 1e20f;

        // While the event loop runs, each event stays on screen at least
        // this long (real seconds): it plays at its own speed and, if that
        // was quicker, is held complete for the rest. So a file whose times
        // are very short doesn't flash through its events, and any
        // time_after of 0 or more can be used.
        public const float MinLoopSeconds = 2f;

        // An event file's times -- every "time" (or its older names time_ns
        // and duration_ns), path "from"
        // and formula t, segment_time/segment_ns, time_before, time_after,
        // and a tour scene's time_before -- are all in its header's
        // time_unit (ns by default). VIRTUE works in that unit throughout;
        // only the speed of light needs converting (see SpeedOfLightMPerUnit).

        // Nanoseconds per time unit. Returns false (and 1) for an unknown unit.
        public static bool TryTimeUnitToNs(string unit, out double nsPerUnit)
        {
            switch ((unit ?? "").Trim())
            {
                case "fs": nsPerUnit = 1e-6; return true;
                case "ps": nsPerUnit = 1e-3; return true;
                case "":
                case "ns": nsPerUnit = 1.0; return true;
                case "us":
                case "µs":
                case "μs": nsPerUnit = 1e3; return true;
                case "ms": nsPerUnit = 1e6; return true;
                case "s": nsPerUnit = 1e9; return true;
                case "min": nsPerUnit = 60e9; return true;
                case "h": nsPerUnit = 3600e9; return true;
                case "d":
                case "day": nsPerUnit = 86400e9; return true;
                case "yr":
                case "y": nsPerUnit = 365.25 * 86400e9; return true;
                default: nsPerUnit = 1.0; return false;
            }
        }

        public static double NsPerTimeUnit(Header header)
        {
            TryTimeUnitToNs(header?.time_unit, out double nsPerUnit);
            return nsPerUnit;
        }

        // The unit as shown in the UI: "ns" for a missing or unknown one,
        // "µs" for us.
        public static string TimeUnitLabel(string unit)
        {
            string u = (unit ?? "").Trim();
            if (u.Length == 0 || !TryTimeUnitToNs(u, out _)) return "ns";
            return u == "us" || u == "μs" ? "µs" : u;
        }

        // Speed of light in metres per time unit.
        public static double SpeedOfLightMPerUnit(double nsPerUnit) => 0.299792458 * nsPerUnit;

        // The HUD clock text for t (in the file's time unit) after the
        // collision. ns keeps the old whole-number display; other units always
        // show 2 decimals, so the digit count stays fixed during playback and
        // short events in large units don't sit at "0".
        public static string FormatTime(double t, string unit)
        {
            string label = TimeUnitLabel(unit);
            if (label == "ns")
                return Math.Round(t).ToString("f0", System.Globalization.CultureInfo.InvariantCulture) + " ns";
            return t.ToString("f2", System.Globalization.CultureInfo.InvariantCulture) + " " + label;
        }

        // The track segment duration, in the file's time unit:
        // tracker_settings.segment_time when set (> 0), else segment_ns.
        public static float SegmentTime(Header header)
        {
            TrackerSettings ts = header?.tracker_settings;
            if (ts == null) return 0.05f;
            return ts.segment_time > 0f ? ts.segment_time : ts.segment_ns;
        }
        public static Vector3 NormalizeBField(float[] direction)
        {
            Vector3 bDir = new Vector3(direction[0], direction[1], direction[2]);
            return bDir.sqrMagnitude > 0f ? bDir.normalized : Vector3.forward;
        }
    }
}
