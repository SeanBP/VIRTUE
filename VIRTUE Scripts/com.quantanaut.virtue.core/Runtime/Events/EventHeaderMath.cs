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

        // Upper limit for time_before / time_after (ns) and speed. Events
        // used to be capped at 9999 ns; this is only a guard against
        // nonsense input (about 3000 years), not a real limit.
        public const float MaxTimeNs = 1e20f;
        public const float MaxSpeed = 1e20f;

        // Nanoseconds per unit of the header's time_unit, which only sets how
        // the HUD clock is shown: every time in the file stays in ns.
        // Returns false for an unknown unit.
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

        // The HUD clock text for t ns after the collision. ns keeps the old
        // whole-number display; other units show up to 3 significant
        // decimals so short events in large units don't sit at "0".
        public static string FormatTime(double tNs, string unit)
        {
            if (!TryTimeUnitToNs(unit, out double nsPerUnit)) unit = "ns";
            string label = string.IsNullOrWhiteSpace(unit) ? "ns" : unit.Trim();
            if (label == "us") label = "µs";
            double v = tNs / nsPerUnit;
            if (nsPerUnit == 1.0)
                return Math.Round(v).ToString("f0", System.Globalization.CultureInfo.InvariantCulture) + " " + label;
            double a = Math.Abs(v);
            string fmt = a >= 100 ? "f0" : a >= 10 ? "f1" : a >= 1 ? "f2" : "0.###";
            return v.ToString(fmt, System.Globalization.CultureInfo.InvariantCulture) + " " + label;
        }

        public static Vector3 NormalizeBField(float[] direction)
        {
            Vector3 bDir = new Vector3(direction[0], direction[1], direction[2]);
            return bDir.sqrMagnitude > 0f ? bDir.normalized : Vector3.forward;
        }
    }
}
