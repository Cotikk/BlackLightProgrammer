using System.Globalization;
using System.Text.RegularExpressions;
using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Core.Services;

public sealed record RawUsbPortDescriptor(
    string PortId,
    string? PnpDeviceId,
    string? Description,
    string? Manufacturer);

public static partial class PortClassificationHelper
{
    public const string FtdiVendorId = "VID_0403";
    public const string FeigVendorId = "VID_0AB1";

    [GeneratedRegex(@"VID_([0-9A-Fa-f]{4})(?:&PID_([0-9A-Fa-f]{4}))?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VidPidRegex();

    [GeneratedRegex(@"^COM(\d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ComPortNumberRegex();

    public static IReadOnlyList<DevicePortInfo> Classify(
        IReadOnlyList<RawUsbPortDescriptor> rawPorts,
        IReadOnlyDictionary<string, string> savedBindings)
    {
        ArgumentNullException.ThrowIfNull(rawPorts);
        ArgumentNullException.ThrowIfNull(savedBindings);

        var normalizedBindings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in savedBindings)
        {
            if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(value))
            {
                normalizedBindings[key.Trim()] = value.Trim();
            }
        }

        var seenPorts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<DevicePortInfo>(rawPorts.Count);

        foreach (var raw in rawPorts)
        {
            if (raw is null || string.IsNullOrWhiteSpace(raw.PortId))
            {
                continue;
            }

            var portId = raw.PortId.Trim();
            if (!seenPorts.Add(portId))
            {
                continue;
            }

            var vidPid = ExtractVidPid(raw.PnpDeviceId);
            var description = NormalizeOptional(raw.Description);
            var manufacturer = NormalizeOptional(raw.Manufacturer);
            var kind = DetermineTransportKind(portId, vidPid, description, manufacturer);

            normalizedBindings.TryGetValue(portId, out var suggestedBrandId);

            var displayName = BuildDisplayName(portId, description);
            var hardwareDescription = BuildHardwareDescription(description, manufacturer);

            results.Add(new DevicePortInfo(
                PortId: portId,
                DisplayName: displayName,
                Kind: kind,
                VidPid: vidPid,
                HardwareDescription: hardwareDescription,
                SuggestedBrandId: suggestedBrandId));
        }

        results.Sort(ComparePorts);
        return results;
    }

    private static string? ExtractVidPid(string? pnpDeviceId)
    {
        if (string.IsNullOrWhiteSpace(pnpDeviceId))
        {
            return null;
        }

        var match = VidPidRegex().Match(pnpDeviceId);
        if (!match.Success)
        {
            return null;
        }

        var vid = match.Groups[1].Value.ToUpperInvariant();
        if (match.Groups[2].Success && !string.IsNullOrEmpty(match.Groups[2].Value))
        {
            var pid = match.Groups[2].Value.ToUpperInvariant();
            return $"VID_{vid}&PID_{pid}";
        }

        return $"VID_{vid}";
    }

    private static TransportKind DetermineTransportKind(
        string portId,
        string? vidPid,
        string? description,
        string? manufacturer)
    {
        if ((vidPid is not null && vidPid.StartsWith(FeigVendorId, StringComparison.OrdinalIgnoreCase)) ||
            portId.StartsWith("FEIG", StringComparison.OrdinalIgnoreCase) ||
            ContainsIgnoreCase(description, "OBID") ||
            ContainsIgnoreCase(description, "FEIG") ||
            ContainsIgnoreCase(manufacturer, "FEIG"))
        {
            return TransportKind.FeigNfc;
        }

        if (!portId.StartsWith("COM", StringComparison.OrdinalIgnoreCase) &&
            (portId.StartsWith("DALI", StringComparison.OrdinalIgnoreCase) ||
             ContainsIgnoreCase(description, "DALI") ||
             ContainsIgnoreCase(manufacturer, "DALI")))
        {
            return TransportKind.DaliBus;
        }

        return TransportKind.SerialCom;
    }

    private static string BuildDisplayName(string portId, string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
        {
            return portId;
        }

        if (ContainsIgnoreCase(description, portId))
        {
            return description;
        }

        return $"{portId} - {description}";
    }

    private static string? BuildHardwareDescription(string? description, string? manufacturer)
    {
        if (string.IsNullOrWhiteSpace(description))
        {
            return manufacturer;
        }

        if (string.IsNullOrWhiteSpace(manufacturer) || ContainsIgnoreCase(description, manufacturer))
        {
            return description;
        }

        return $"{description} ({manufacturer})";
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool ContainsIgnoreCase(string? source, string token) =>
        source is not null && source.Contains(token, StringComparison.OrdinalIgnoreCase);

    private static int ComparePorts(DevicePortInfo left, DevicePortInfo right)
    {
        var kindCmp = left.Kind.CompareTo(right.Kind);
        if (kindCmp != 0)
        {
            return kindCmp;
        }

        var leftMatch = ComPortNumberRegex().Match(left.PortId);
        var rightMatch = ComPortNumberRegex().Match(right.PortId);
        if (leftMatch.Success && rightMatch.Success &&
            int.TryParse(leftMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var leftNum) &&
            int.TryParse(rightMatch.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var rightNum))
        {
            return leftNum.CompareTo(rightNum);
        }

        return StringComparer.OrdinalIgnoreCase.Compare(left.PortId, right.PortId);
    }
}
