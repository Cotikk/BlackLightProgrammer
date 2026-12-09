using System.IO.Ports;
using System.Management;
using System.Text.RegularExpressions;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;

namespace BlackLightProgrammer.App.Services;

public sealed partial class WindowsPortDiscoveryService
{
    private readonly PortBindingStore _portBindingStore;

    [GeneratedRegex(@"\(\s*(COM\d+)\s*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ComInNameRegex();

    public WindowsPortDiscoveryService(PortBindingStore portBindingStore)
    {
        _portBindingStore = portBindingStore ?? throw new ArgumentNullException(nameof(portBindingStore));
    }

    public IReadOnlyList<DevicePortInfo> DiscoverPorts()
    {
        var rawPorts = new List<RawUsbPortDescriptor>();
        var discoveredComPorts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        CollectPnpEntities(rawPorts, discoveredComPorts);
        CollectRegistryComPorts(rawPorts, discoveredComPorts);

        var bindings = _portBindingStore.LoadBindings();
        return PortClassificationHelper.Classify(rawPorts, bindings);
    }

    public IReadOnlyList<DevicePortInfo> MergeWithAdapterPorts(
        IReadOnlyList<DevicePortInfo> windowsPorts,
        IReadOnlyList<DevicePortInfo> adapterPorts)
    {
        ArgumentNullException.ThrowIfNull(windowsPorts);
        ArgumentNullException.ThrowIfNull(adapterPorts);

        var bindings = _portBindingStore.LoadBindings();
        var merged = new List<DevicePortInfo>(adapterPorts.Count + windowsPorts.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var port in adapterPorts)
        {
            if (string.IsNullOrWhiteSpace(port.PortId) || !seen.Add(port.PortId))
            {
                continue;
            }

            var boundBrand = bindings.TryGetValue(port.PortId, out var savedBrand)
                ? savedBrand
                : port.SuggestedBrandId;
            merged.Add(port with { SuggestedBrandId = boundBrand });
        }

        foreach (var port in windowsPorts)
        {
            if (string.IsNullOrWhiteSpace(port.PortId) || !seen.Add(port.PortId))
            {
                continue;
            }

            merged.Add(port);
        }

        return merged;
    }

    private static void CollectPnpEntities(
        List<RawUsbPortDescriptor> rawPorts,
        HashSet<string> discoveredComPorts)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, Description, Manufacturer, PNPDeviceID FROM Win32_PnPEntity " +
                "WHERE Name LIKE '%(COM%' OR PNPDeviceID LIKE '%VID_0AB1%' OR Name LIKE '%OBID%' OR Name LIKE '%FEIG%' OR Name LIKE '%DALI%'");

            using var results = searcher.Get();
            var feigIndex = 0;
            var daliIndex = 0;

            foreach (ManagementBaseObject obj in results)
            {
                using (obj)
                {
                    var name = obj["Name"]?.ToString();
                    var description = obj["Description"]?.ToString();
                    var manufacturer = obj["Manufacturer"]?.ToString();
                    var pnpDeviceId = obj["PNPDeviceID"]?.ToString();

                    var comMatch = string.IsNullOrWhiteSpace(name) ? Match.Empty : ComInNameRegex().Match(name);
                    if (comMatch.Success)
                    {
                        var comPort = comMatch.Groups[1].Value.ToUpperInvariant();
                        discoveredComPorts.Add(comPort);
                        rawPorts.Add(new RawUsbPortDescriptor(
                            PortId: comPort,
                            PnpDeviceId: pnpDeviceId,
                            Description: name ?? description,
                            Manufacturer: manufacturer));
                        continue;
                    }

                    var isFeig = ContainsIgnoreCase(pnpDeviceId, PortClassificationHelper.FeigVendorId) ||
                                 ContainsIgnoreCase(name, "FEIG") ||
                                 ContainsIgnoreCase(name, "OBID");
                    if (isFeig)
                    {
                        var feigPortId = $"FEIG-USB-{feigIndex++}";
                        rawPorts.Add(new RawUsbPortDescriptor(
                            PortId: feigPortId,
                            PnpDeviceId: pnpDeviceId,
                            Description: name ?? description,
                            Manufacturer: manufacturer));
                        continue;
                    }

                    var isDali = ContainsIgnoreCase(name, "DALI") || ContainsIgnoreCase(description, "DALI");
                    if (isDali)
                    {
                        var daliPortId = $"DALI-USB-{daliIndex++}";
                        rawPorts.Add(new RawUsbPortDescriptor(
                            PortId: daliPortId,
                            PnpDeviceId: pnpDeviceId,
                            Description: name ?? description,
                            Manufacturer: manufacturer));
                    }
                }
            }
        }
        catch
        {
            // Passive WMI inspection is best-effort; fall back to registry COM enumeration without probing.
        }
    }

    private static void CollectRegistryComPorts(
        List<RawUsbPortDescriptor> rawPorts,
        HashSet<string> discoveredComPorts)
    {
        try
        {
            foreach (var portName in SerialPort.GetPortNames())
            {
                if (string.IsNullOrWhiteSpace(portName))
                {
                    continue;
                }

                var normalized = portName.Trim().ToUpperInvariant();
                if (!discoveredComPorts.Add(normalized))
                {
                    continue;
                }

                rawPorts.Add(new RawUsbPortDescriptor(
                    PortId: normalized,
                    PnpDeviceId: null,
                    Description: null,
                    Manufacturer: null));
            }
        }
        catch
        {
            // Ignore registry enumeration failures.
        }
    }

    private static bool ContainsIgnoreCase(string? source, string value) =>
        source is not null && source.Contains(value, StringComparison.OrdinalIgnoreCase);
}
