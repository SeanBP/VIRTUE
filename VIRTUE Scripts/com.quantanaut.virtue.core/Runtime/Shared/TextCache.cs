namespace VirtueCore.Shared
{
    // A number typed in a text field, parsed only when the text changes
    // (the editions read their speed and time fields every frame).
    // Same rules as float.Parse: no exception, just false, when the text
    // isn't a number (or is null).
    public sealed class ParsedFloat
    {
        private string text;
        private bool ok;
        private float value;

        public bool TryGet(string s, out float v)
        {
            if (!ReferenceEquals(s, text))
            {
                if (s != text) ok = float.TryParse(s, out value);
                text = s;
            }
            v = value;
            return ok;
        }
    }

    // Each event's energy scale label ("1.2E1 GeV"), made once per event
    // rather than formatted again every frame.
    public sealed class EnergyLabels
    {
        private float?[] source;
        private string unit;
        private string[] labels;

        // values[i] must have a value.
        public string Get(float?[] values, int i, string energyUnit)
        {
            if (!ReferenceEquals(values, source) || energyUnit != unit || labels == null)
            {
                source = values;
                unit = energyUnit;
                labels = new string[values.Length];
            }
            return labels[i] ??= values[i].Value.ToString("0.0E0") + " " + energyUnit;
        }
    }
}
