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
    public const string OsramDaliMagicVidPid = "VID_0681&PID_0049";
    public const string OsramDaliMagicDisplayName = "OSRAM DALI magic";

    [GeneratedRegex(@"VID_([0-9A-Fa-f]{4})(?:[&+]PID_([0-9A-Fa-f]{4}))?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VidPidRegex();

    [GeneratedRegex(@"^FTDIBUS\\VID_[0-9A-Fa-f]{4}\+PID_[0-9A-Fa-f]{4}\+([A-Za-z0-9_-]+)\\", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FtdiSerialRegex();

    [GeneratedRegex(@"^USB\\VID_[0-9A-Fa-f]{4}&PID_[0-9A-Fa-f]{4}\\([^\\&]+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UsbSerialRegex();

    [GeneratedRegex(@"^HID\\VID_[0-9A-Fa-f]{4}&PID_[0-9A-Fa-f]{4}(?:&MI_[0-9A-Fa-f]{2})?\\([^\\&]+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HidSerialRegex();

    [GeneratedRegex(@"^COM(\d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ComPortNumberRegex();

    [GeneratedRegex(@"\(\s*(COM\d+)\s*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EmbeddedComPortRegex();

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

        var deduplicatedRawPorts = DeduplicateOsramDaliMagicRawPorts(rawPorts);
        var seenPorts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<DevicePortInfo>(deduplicatedRawPorts.Count);

        foreach (var raw in deduplicatedRawPorts)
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
            var serialNumber = ExtractDeviceSerial(raw.PnpDeviceId);
            var description = NormalizeOptional(raw.Description);
            var manufacturer = NormalizeOptional(raw.Manufacturer);

            if (IsOsramDaliMagic(vidPid) &&
                (string.IsNullOrWhiteSpace(description) ||
                 (!ContainsIgnoreCase(description, "DALI") && !ContainsIgnoreCase(description, "OSRAM"))))
            {
                description = OsramDaliMagicDisplayName;
            }

            var kind = DetermineTransportKind(portId, vidPid, description, manufacturer);

            normalizedBindings.TryGetValue(portId, out var suggestedBrandId);

            var displayName = BuildDisplayName(portId, description, serialNumber);
            var hardwareDescription = BuildHardwareDescription(description, manufacturer, serialNumber);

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

    public static bool IsOsramDaliMagic(string? vidPidOrPnpId) =>
        ContainsIgnoreCase(vidPidOrPnpId, OsramDaliMagicVidPid);

    public static IReadOnlyList<RawUsbPortDescriptor> DeduplicateOsramDaliMagicRawPorts(
        IReadOnlyList<RawUsbPortDescriptor> rawPorts)
    {
        ArgumentNullException.ThrowIfNull(rawPorts);

        var hasAnyMagic = false;
        foreach (var raw in rawPorts)
        {
            if (raw is not null && IsOsramDaliMagic(raw.PnpDeviceId))
            {
                hasAnyMagic = true;
                break;
            }
        }

        if (!hasAnyMagic)
        {
            return rawPorts;
        }

        var magicSerialSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hasUsbNode = false;

        foreach (var raw in rawPorts)
        {
            if (raw is null || !IsOsramDaliMagic(raw.PnpDeviceId))
            {
                continue;
            }

            var pnp = raw.PnpDeviceId!.Trim();
            var serial = ExtractDeviceSerial(pnp);
            if (pnp.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase))
            {
                hasUsbNode = true;
            }

            if (!string.IsNullOrWhiteSpace(serial))
            {
                magicSerialSet.Add(serial);
            }
        }

        var output = new List<RawUsbPortDescriptor>(rawPorts.Count);
        var emittedMagicSerials = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var emittedMagicNoSerial = false;

        foreach (var raw in rawPorts)
        {
            if (raw is null || !IsOsramDaliMagic(raw.PnpDeviceId))
            {
                output.Add(raw!);
                continue;
            }

            var pnp = raw.PnpDeviceId!.Trim();
            var serial = ExtractDeviceSerial(pnp);

            if (!string.IsNullOrWhiteSpace(serial))
            {
                if (emittedMagicSerials.Add(serial))
                {
                    output.Add(raw);
                }

                continue;
            }

            // No real USB serial on this node (typically HID\VID_0681&PID_0049\6&...&0000).
            // Drop it if a USB\ or serial-bearing node already represents the device.
            if (magicSerialSet.Count > 0 || (hasUsbNode && pnp.StartsWith(@"HID\", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (!emittedMagicNoSerial)
            {
                emittedMagicNoSerial = true;
                output.Add(raw);
            }
        }

        return output;
    }

    public static IReadOnlyList<DevicePortInfo> MergePorts(
        IReadOnlyList<DevicePortInfo> windowsPorts,
        IReadOnlyList<DevicePortInfo> adapterPorts,
        IReadOnlyDictionary<string, string> savedBindings)
    {
        ArgumentNullException.ThrowIfNull(windowsPorts);
        ArgumentNullException.ThrowIfNull(adapterPorts);
        ArgumentNullException.ThrowIfNull(savedBindings);

        var normalizedBindings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in savedBindings)
        {
            if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(value))
            {
                normalizedBindings[key.Trim()] = value.Trim();
            }
        }

        var hasAdapterRealFeigNfc = adapterPorts.Any(p =>
            p.Kind == TransportKind.FeigNfc &&
            !string.IsNullOrWhiteSpace(p.PortId) &&
            !p.PortId.Trim().StartsWith("FEIG-USB-", StringComparison.OrdinalIgnoreCase));
        var hasAdapterRealDaliBus = adapterPorts.Any(p =>
            p.Kind == TransportKind.DaliBus &&
            !string.IsNullOrWhiteSpace(p.PortId) &&
            !p.PortId.Trim().StartsWith("DALI-USB-", StringComparison.OrdinalIgnoreCase));

        var windowsByPortId = new Dictionary<string, DevicePortInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var winPort in windowsPorts)
        {
            if (!string.IsNullOrWhiteSpace(winPort.PortId))
            {
                windowsByPortId.TryAdd(NormalizeMergePortId(winPort), winPort);
            }
        }

        var merged = new List<DevicePortInfo>(adapterPorts.Count + windowsPorts.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var adapterPort in adapterPorts.OrderBy(p => IsDmxSerialAlias(p) ? 1 : 0))
        {
            if (string.IsNullOrWhiteSpace(adapterPort.PortId))
            {
                continue;
            }

            var portId = NormalizeMergePortId(adapterPort);
            if (!seen.Add(portId))
            {
                continue;
            }

            normalizedBindings.TryGetValue(portId, out var boundBrand);

            if (windowsByPortId.TryGetValue(portId, out var winPort))
            {
                // Prefer richer Windows WMI display/VID-PID/serial metadata over generic adapter COM labels.
                var preferredKind = adapterPort.Kind != TransportKind.SerialCom
                    ? adapterPort.Kind
                    : winPort.Kind;
                var preferredDisplayName = !string.IsNullOrWhiteSpace(winPort.DisplayName)
                    ? winPort.DisplayName
                    : adapterPort.DisplayName;
                var preferredVidPid = winPort.VidPid ?? adapterPort.VidPid;
                var preferredHwDesc = winPort.HardwareDescription ?? adapterPort.HardwareDescription;
                var effectiveBrand = boundBrand ?? adapterPort.SuggestedBrandId ?? winPort.SuggestedBrandId;

                merged.Add(new DevicePortInfo(
                    PortId: portId,
                    DisplayName: preferredDisplayName,
                    Kind: preferredKind,
                    VidPid: preferredVidPid,
                    HardwareDescription: preferredHwDesc,
                    SuggestedBrandId: effectiveBrand));
            }
            else
            {
                merged.Add(adapterPort with
                {
                    PortId = portId,
                    SuggestedBrandId = boundBrand ?? adapterPort.SuggestedBrandId
                });
            }
        }

        foreach (var winPort in windowsPorts)
        {
            if (string.IsNullOrWhiteSpace(winPort.PortId))
            {
                continue;
            }

            var portId = NormalizeMergePortId(winPort);
            if (hasAdapterRealFeigNfc &&
                winPort.Kind == TransportKind.FeigNfc &&
                portId.StartsWith("FEIG-USB-", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (hasAdapterRealDaliBus &&
                winPort.Kind == TransportKind.DaliBus &&
                portId.StartsWith("DALI-USB-", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!seen.Add(portId))
            {
                continue;
            }

            normalizedBindings.TryGetValue(portId, out var boundBrand);
            merged.Add(winPort with
            {
                PortId = portId,
                SuggestedBrandId = boundBrand ?? winPort.SuggestedBrandId
            });
        }

        merged.Sort(ComparePorts);
        return merged;
    }

    private static bool IsDmxSerialAlias(DevicePortInfo port) =>
        port.Kind == TransportKind.SerialCom &&
        (port.PortId.TrimStart().StartsWith("DMX:", StringComparison.OrdinalIgnoreCase) ||
         port.DisplayName.TrimStart().StartsWith("DMX:", StringComparison.OrdinalIgnoreCase));

    private static string NormalizeMergePortId(DevicePortInfo port)
    {
        var rawId = port.PortId.Trim();
        if (port.Kind != TransportKind.SerialCom || ComPortNumberRegex().IsMatch(rawId))
        {
            return ComPortNumberRegex().IsMatch(rawId) ? rawId.ToUpperInvariant() : rawId;
        }

        var fromId = EmbeddedComPortRegex().Match(rawId);
        if (fromId.Success)
        {
            return fromId.Groups[1].Value.ToUpperInvariant();
        }

        if (!string.IsNullOrWhiteSpace(port.DisplayName))
        {
            var fromName = EmbeddedComPortRegex().Match(port.DisplayName);
            if (fromName.Success)
            {
                return fromName.Groups[1].Value.ToUpperInvariant();
            }
        }

        return rawId;
    }

    internal static string? ExtractDeviceSerial(string? pnpDeviceId)
    {
        if (string.IsNullOrWhiteSpace(pnpDeviceId))
        {
            return null;
        }

        var ftdiMatch = FtdiSerialRegex().Match(pnpDeviceId.Trim());
        if (ftdiMatch.Success)
        {
            var token = ftdiMatch.Groups[1].Value;
            // Single-channel FTDI PnP IDs append 'A' (e.g. AQ03N6GNA -> AQ03N6GN).
            if (token.Length == 9 && token.EndsWith('A'))
            {
                return token[..^1];
            }

            return token;
        }

        var usbMatch = UsbSerialRegex().Match(pnpDeviceId.Trim());
        if (usbMatch.Success)
        {
            var instance = usbMatch.Groups[1].Value.Trim();
            if (instance.Length >= 4 && !string.Equals(instance, "0000", StringComparison.OrdinalIgnoreCase))
            {
                return instance;
            }
        }

        var hidMatch = HidSerialRegex().Match(pnpDeviceId.Trim());
        if (hidMatch.Success)
        {
            var instance = hidMatch.Groups[1].Value.Trim();
            if (instance.Length >= 4 && !string.Equals(instance, "0000", StringComparison.OrdinalIgnoreCase))
            {
                return instance;
            }
        }

        return null;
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

        if (vidPid is not null && vidPid.Equals(OsramDaliMagicVidPid, StringComparison.OrdinalIgnoreCase))
        {
            return TransportKind.DaliBus;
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

    private static string BuildDisplayName(string portId, string? description, string? serialNumber)
    {
        string baseName;
        if (string.IsNullOrWhiteSpace(description))
        {
            baseName = portId;
        }
        else if (ContainsIgnoreCase(description, portId))
        {
            baseName = description;
        }
        else
        {
            baseName = $"{portId} - {description}";
        }

        if (!string.IsNullOrWhiteSpace(serialNumber) &&
            !ContainsIgnoreCase(baseName, serialNumber))
        {
            return $"{baseName} [SN: {serialNumber}]";
        }

        return baseName;
    }

    private static string? BuildHardwareDescription(string? description, string? manufacturer, string? serialNumber)
    {
        string? combined;
        if (string.IsNullOrWhiteSpace(description))
        {
            combined = manufacturer;
        }
        else if (string.IsNullOrWhiteSpace(manufacturer) || ContainsIgnoreCase(description, manufacturer))
        {
            combined = description;
        }
        else
        {
            combined = $"{description} ({manufacturer})";
        }

        if (!string.IsNullOrWhiteSpace(serialNumber) &&
            !ContainsIgnoreCase(combined, serialNumber))
        {
            return string.IsNullOrWhiteSpace(combined)
                ? $"SN: {serialNumber}"
                : $"{combined} [SN: {serialNumber}]";
        }

        return combined;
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
