using BlackLightProgrammer.Adapter.MultiProg.Mapping;

namespace BlackLightProgrammer.Adapter.MultiProg.Protocol;

public sealed class MultiProgRegisterCodec
{
    private readonly IReadOnlyList<MultiProgTempEntry> _tempTable;

    public MultiProgRegisterCodec(IReadOnlyList<MultiProgTempEntry> tempTable)
    {
        _tempTable = tempTable ?? Array.Empty<MultiProgTempEntry>();
    }

    public static byte EncodeCurrentPercent(MultiProgCatalogModel model, double currentMa)
    {
        ArgumentNullException.ThrowIfNull(model);

        var maxMa = Math.Max(100.0, Math.Round(model.MaxCurrentA * 1000.0));
        var minPct = (int)Math.Clamp(Math.Round(model.SmallPer), 1.0, 100.0);
        var pct = (int)Math.Round(currentMa / maxMa * 100.0);
        return (byte)Math.Clamp(pct, minPct, 100);
    }

    public static double DecodeCurrentMa(MultiProgCatalogModel model, byte rawPercent)
    {
        ArgumentNullException.ThrowIfNull(model);

        var maxMa = Math.Max(100.0, Math.Round(model.MaxCurrentA * 1000.0));
        var pct = Math.Clamp((int)rawPercent, 0, 100);
        return Math.Round(pct / 100.0 * maxMa);
    }

    public byte EncodeTemperatureToAd(double tempCelsius)
    {
        if (_tempTable.Count == 0)
        {
            var clamped = Math.Clamp((int)Math.Round(tempCelsius), -40, 125);
            return (byte)Math.Clamp(252 - (clamped + 40) * 237 / 165, 0, 255);
        }

        var best = _tempTable[0];
        var bestDiff = Math.Abs(best.TemValue - tempCelsius);
        for (var i = 1; i < _tempTable.Count; i++)
        {
            var diff = Math.Abs(_tempTable[i].TemValue - tempCelsius);
            if (diff < bestDiff)
            {
                best = _tempTable[i];
                bestDiff = diff;
            }
        }

        return (byte)Math.Clamp(best.AdValue, 0, 255);
    }

    public double DecodeAdToTemperature(byte adByte)
    {
        if (_tempTable.Count == 0)
        {
            return 95.0;
        }

        var best = _tempTable[0];
        var bestDiff = Math.Abs(best.AdValue - adByte);
        for (var i = 1; i < _tempTable.Count; i++)
        {
            var diff = Math.Abs(_tempTable[i].AdValue - adByte);
            if (diff < bestDiff)
            {
                best = _tempTable[i];
                bestDiff = diff;
            }
        }

        return best.TemValue;
    }

    public static byte EncodeDimmingMode(string modeLabel)
    {
        if (string.Equals(modeLabel, "0-10V", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        if (string.Equals(modeLabel, "1-10V", StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }

        if (string.Equals(modeLabel, "PWM", StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }

        if (string.Equals(modeLabel, "Timer", StringComparison.OrdinalIgnoreCase))
        {
            return 3;
        }

        return 1;
    }

    public static byte EncodeDimmingModePreservingUpperBits(string modeLabel, byte existingRaw) =>
        (byte)((existingRaw & 0xF0) | (EncodeDimmingMode(modeLabel) & 0x0F));

    public static string DecodeDimmingMode(byte rawValue) => (rawValue & 0x0F) switch
    {
        0 => "0-10V",
        1 => "1-10V",
        2 => "PWM",
        3 => "Timer",
        _ => "1-10V"
    };

    public static byte EncodeDimmingLogic(string logicLabel) =>
        string.Equals(logicLabel, "Negative", StringComparison.OrdinalIgnoreCase) ? (byte)1 : (byte)0;

    public static string DecodeDimmingLogic(byte rawValue) =>
        rawValue == 1 ? "Negative" : "Positive";
}
