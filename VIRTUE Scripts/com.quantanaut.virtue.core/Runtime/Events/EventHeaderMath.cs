using System;
using UnityEngine;

namespace VirtueCore.Events
{
    public static class EventHeaderMath
    {
        // SI prefixes (BIPM SI Brochure), quecto to quetta; u stands in for µ.
        // (Powers of ten.)
        private static readonly System.Collections.Generic.Dictionary<string, int> SiPrefixes =
            new System.Collections.Generic.Dictionary<string, int>(StringComparer.Ordinal)
            {
                { "q", -30 }, { "r", -27 }, { "y", -24 }, { "z", -21 }, { "a", -18 },
                { "f", -15 }, { "p", -12 }, { "n", -9 }, { "u", -6 }, { "µ", -6 },
                { "μ", -6 }, { "m", -3 }, { "c", -2 }, { "d", -1 }, { "", 0 },
                { "da", 1 }, { "h", 2 }, { "k", 3 }, { "M", 6 }, { "G", 9 },
                { "T", 12 }, { "P", 15 }, { "E", 18 }, { "Z", 21 }, { "Y", 24 },
                { "R", 27 }, { "Q", 30 },
            };

        // An SI-prefixed symbol ("km", "ys", "Mm"; case matters), as
        // 10^shift times a multiple of the plain symbol (shift 9 gives a
        // second in ns), computed so whole powers like 1 or 1e-9 are exact.
        private static bool TrySiPrefixed(string unit, string symbol, int shift, out double value)
        {
            value = 1.0;
            if (!unit.EndsWith(symbol, StringComparison.Ordinal)
                || !SiPrefixes.TryGetValue(unit.Substring(0, unit.Length - symbol.Length), out int power))
                return false;
            int p = power + shift;
            value = p >= 0 ? Math.Pow(10, p) : 1.0 / Math.Pow(10, -p);
            return true;
        }

        // Metres per length unit, for events, models and tours: the metre
        // with any SI prefix ("nm", "Mm"; case matters there), or a named
        // unit below, whose case doesn't ("Mpc" or "mpc"). Large units are
        // for scenes far bigger than a detector (a solar system in au, say);
        // give the file a small header scale too, so it's shown at a size
        // that can be explored. Returns false for a name VIRTUE doesn't know,
        // which counts as meters (1; shown as given).
        public static bool TryLengthUnitToMetres(string unit, out double metres)
        {
            string u = (unit ?? "").Trim();
            if (TrySiPrefixed(u, "m", 0, out metres)) return true;
            switch (u.ToLowerInvariant())
            {
                // The common metric ones again, so older files' spellings in
                // any case ("MM", "Km") still load. Nuclei and their collisions:
                case "fm":
                case "fermi": metres = 1e-15; return true;
                case "um":
                case "µm":
                case "μm": metres = 1e-6; return true;
                // Molecules (with a large header scale to be explorable).
                case "a":
                case "angstrom":
                case "å": metres = 1e-10; return true;
                case "nm": metres = 1e-9; return true;
                case "mm": metres = 1e-3; return true;
                case "cm": metres = 1e-2; return true;
                case "m": metres = 1.0; return true;
                case "km": metres = 1e3; return true;
                case "au": metres = 1.495978707e11; return true;
                case "ly": metres = 9.4607304725808e15; return true;
                case "pc": metres = 3.0856775814913673e16; return true;
                case "kpc": metres = 3.0856775814913673e19; return true;
                case "mpc": metres = 3.0856775814913673e22; return true;
                default: metres = 1.0; return false;
            }
        }

        // Metres per length unit; 1 (metres) for an unknown one.
        public static float LengthUnitToScale(string unit)
        {
            TryLengthUnitToMetres(unit, out double metres);
            return (float)metres;
        }

        // Radians per angle unit: the radian with any SI prefix ("mrad",
        // "urad"; case matters there), or a named unit below, whose case
        // doesn't: degrees, arcminutes (1/60 degree), arcseconds (1/3600)
        // and milliarcseconds. None: degrees. Returns false for a name
        // VIRTUE doesn't know, which counts as radians.
        public static bool TryAngleUnitToRadians(string unit, out double radians)
        {
            const double Degree = Math.PI / 180.0;
            string u = (unit ?? "").Trim();
            if (u.Length == 0) { radians = Degree; return true; }
            if (TrySiPrefixed(u, "rad", 0, out radians)) return true;
            switch (u.ToLowerInvariant())
            {
                case "rad":
                case "radian":
                case "radians": radians = 1.0; return true;
                case "deg":
                case "degree":
                case "degrees": radians = Degree; return true;
                case "arcmin":
                case "arcminute":
                case "arcminutes": radians = Degree / 60.0; return true;
                case "arcsec":
                case "arcsecond":
                case "arcseconds": radians = Degree / 3600.0; return true;
                case "mas": radians = Degree / 3600000.0; return true;
                default: radians = 1.0; return false;
            }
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

        // An event's own playback value (time_before, time_after or speed:
        // its "playback" in the file) if it sets one in range, else the
        // file's (header) value.
        public static float Own(float own, float file, float max) => own >= 0f && own <= max ? own : file;

        // The longest time before or after in a file, the header's or any
        // event's own: what the HUD clock is sized for (ClockFit).
        public static float LongestTime(EventDataWrapper w)
        {
            float longest = Math.Max(w.header.time_before, w.header.time_after);
            if (w.events != null)
                foreach (EventData e in w.events)
                    if (e?.event_data != null)
                        longest = Math.Max(longest, Math.Max(Own(e.event_data.time_before, 0f, MaxTime), Own(e.event_data.time_after, 0f, MaxTime)));
            return longest;
        }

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

        // Nanoseconds per time unit: the second with any SI prefix ("ys",
        // "ms", "ks"; case matters) or a named unit below; none: ns. Returns
        // false for a name VIRTUE doesn't know, which counts as seconds (and
        // is shown as given: TimeUnitLabel).
        public static bool TryTimeUnitToNs(string unit, out double nsPerUnit)
        {
            string u = (unit ?? "").Trim();
            if (TrySiPrefixed(u, "s", 9, out nsPerUnit)) return true;
            switch (u)
            {
                // The time light takes to cross a femtometer (nuclear collisions).
                case "fm/c": nsPerUnit = 1e-15 / 299792458.0 * 1e9; return true;
                case "": nsPerUnit = 1.0; return true;
                case "min": nsPerUnit = 60e9; return true;
                case "h": nsPerUnit = 3600e9; return true;
                case "d":
                case "day": nsPerUnit = 86400e9; return true;
                case "yr":
                case "y": nsPerUnit = 365.25 * 86400e9; return true;
                // Astronomical spans (star clusters, galaxies).
                case "kyr": nsPerUnit = 365.25 * 86400e12; return true;
                case "Myr": nsPerUnit = 365.25 * 86400e15; return true;
                case "Gyr": nsPerUnit = 365.25 * 86400e18; return true;
                default: nsPerUnit = 1e9; return false;
            }
        }

        public static double NsPerTimeUnit(Header header)
        {
            TryTimeUnitToNs(header?.time_unit, out double nsPerUnit);
            return nsPerUnit;
        }

        // The unit as shown in the UI: as given (one VIRTUE doesn't know
        // too), "ns" for none, "µs" for us.
        public static string TimeUnitLabel(string unit)
        {
            string u = (unit ?? "").Trim();
            if (u.Length == 0) return "ns";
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
