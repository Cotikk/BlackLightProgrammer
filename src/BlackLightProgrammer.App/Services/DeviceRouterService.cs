using System.Collections.Concurrent;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;

namespace BlackLightProgrammer.App.Services;

public sealed class DeviceRouterService
{
    private readonly ISerialPortProbe _serialProbe;
    private readonly ConcurrentDictionary<string, ProbedPortInfo> _probeCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _lastMatchedBrandByPort = new(StringComparer.OrdinalIgnoreCase);

    public DeviceRouterService(ISerialPortProbe? serialProbe = null)
    {
        _serialProbe = serialProbe ?? new SerialProgrammerProbe();
    }

    public string? GetLastMatchedBrand(string? portId)
    {
        if (string.IsNullOrWhiteSpace(portId))
        {
            return null;
        }

        return _lastMatchedBrandByPort.TryGetValue(portId.Trim(), out var brand) ? brand : null;
    }

    public void RememberMatchedBrand(string? portId, string? brandId)
    {
        if (string.IsNullOrWhiteSpace(portId) || string.IsNullOrWhiteSpace(brandId))
        {
            return;
        }

        _lastMatchedBrandByPort[portId.Trim()] = brandId.Trim();
    }

    public void InvalidatePortCache(string? portId = null)
    {
        if (string.IsNullOrWhiteSpace(portId))
        {
            _probeCache.Clear();
            return;
        }

        _probeCache.TryRemove(portId.Trim(), out _);
    }

    public void PruneDisconnectedPorts(IEnumerable<string> activePortIds)
    {
        var activeSet = new HashSet<string>(
            activePortIds.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()),
            StringComparer.OrdinalIgnoreCase);

        foreach (var cachedPort in _probeCache.Keys.ToArray())
        {
            if (!activeSet.Contains(cachedPort))
            {
                _probeCache.TryRemove(cachedPort, out _);
                _lastMatchedBrandByPort.TryRemove(cachedPort, out _);
            }
        }
    }

    public async Task<IReadOnlyList<ProbedPortInfo>> DiscoverAndProbePortsAsync(
        IReadOnlyList<DevicePortInfo> passivePorts,
        string? connectedPortId,
        bool forceReprobeUnconnected,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(passivePorts);

        PruneDisconnectedPorts(passivePorts.Select(p => p.PortId));

        var results = new List<ProbedPortInfo>(passivePorts.Count);
        foreach (var port in passivePorts)
        {
            if (ct.IsCancellationRequested)
            {
                break;
            }

            if (port.Kind == TransportKind.FeigNfc)
            {
                var nfcInfo = new ProbedPortInfo(
                    Port: port,
                    HardwareKind: ProgrammerHardwareKind.FeigNfc,
                    FriendlyProgrammerLabel: "FEIG NFC",
                    CandidateBrandIds: ["tridonic", "t4tp", "multiprog", "sosen"],
                    IsConfirmedProgrammer: true);
                _probeCache[port.PortId] = nfcInfo;
                results.Add(nfcInfo);
                continue;
            }

            if (port.Kind == TransportKind.DaliBus)
            {
                var label = PortClassificationHelper.IsOsramDaliMagic(port.VidPid) ||
                            (port.DisplayName?.Contains("DALI magic", StringComparison.OrdinalIgnoreCase) ?? false)
                    ? PortClassificationHelper.OsramDaliMagicDisplayName
                    : "DALI USB";
                var daliInfo = new ProbedPortInfo(
                    Port: port,
                    HardwareKind: ProgrammerHardwareKind.DaliUsb,
                    FriendlyProgrammerLabel: label,
                    CandidateBrandIds: ["t4tp"],
                    IsConfirmedProgrammer: true);
                _probeCache[port.PortId] = daliInfo;
                results.Add(daliInfo);
                continue;
            }

            // Never open an already-connected COM port during background/refresh probing.
            var isCurrentlyConnected = !string.IsNullOrWhiteSpace(connectedPortId) &&
                string.Equals(port.PortId, connectedPortId.Trim(), StringComparison.OrdinalIgnoreCase);

            if ((isCurrentlyConnected || !forceReprobeUnconnected) &&
                _probeCache.TryGetValue(port.PortId, out var cached))
            {
                var refreshedCached = cached with { Port = port };
                _probeCache[port.PortId] = refreshedCached;
                results.Add(refreshedCached);
                continue;
            }

            if (isCurrentlyConnected)
            {
                results.Add(BuildComResultFromHint(port, ProgrammerHardwareKind.Unknown));
                continue;
            }

            var hwKind = await _serialProbe.ProbeComPortAsync(port.PortId, ct).ConfigureAwait(false);
            var probed = BuildComResultFromHint(port, hwKind);
            _probeCache[port.PortId] = probed;
            results.Add(probed);
        }

        return results;
    }

    public static ProbedPortInfo BuildComResultFromHint(DevicePortInfo port, ProgrammerHardwareKind hwKind)
    {
        return hwKind switch
        {
            ProgrammerHardwareKind.SosenCom => new ProbedPortInfo(
                Port: port,
                HardwareKind: ProgrammerHardwareKind.SosenCom,
                FriendlyProgrammerLabel: "Sosen Programmer",
                CandidateBrandIds: ["sosen"],
                IsConfirmedProgrammer: true),

            ProgrammerHardwareKind.InventronicsPrgMul2T4tp => new ProbedPortInfo(
                Port: port,
                HardwareKind: ProgrammerHardwareKind.InventronicsPrgMul2T4tp,
                FriendlyProgrammerLabel: "Inventronics Programmer (T4TP)",
                CandidateBrandIds: ["t4tp", "multiprog"],
                IsConfirmedProgrammer: true),

            ProgrammerHardwareKind.InventronicsPrgMul2 => new ProbedPortInfo(
                Port: port,
                HardwareKind: ProgrammerHardwareKind.InventronicsPrgMul2,
                FriendlyProgrammerLabel: "Inventronics Programmer",
                CandidateBrandIds: ["multiprog", "t4tp"],
                IsConfirmedProgrammer: true),

            _ => new ProbedPortInfo(
                Port: port,
                HardwareKind: ProgrammerHardwareKind.Unknown,
                FriendlyProgrammerLabel: null,
                CandidateBrandIds: !string.IsNullOrWhiteSpace(port.SuggestedBrandId)
                    ? [port.SuggestedBrandId]
                    : ["sosen", "multiprog", "t4tp", "tridonic"],
                IsConfirmedProgrammer: !string.IsNullOrWhiteSpace(port.SuggestedBrandId))
        };
    }

    public IReadOnlyList<string> GetOrderedCandidates(
        ProbedPortInfo probedPort,
        IReadOnlyList<string> registeredBrands)
    {
        var remembered = GetLastMatchedBrand(probedPort.Port.PortId);
        return VendorFileExtensionRouter.OrderCandidateBrands(probedPort, registeredBrands, remembered);
    }
}
