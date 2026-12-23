using System.IO;
using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Core.Services;

public static class VendorFileExtensionRouter
{
    public static IReadOnlyList<string> AllSupportedExtensions { get; } =
    [
        ".ssl",
        ".mdl",
        ".osrtup",
        ".osrtux",
        ".ini",
        ".trgf"
    ];

    public static string? ResolveBrandForFilePath(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return null;
        }

        var ext = Path.GetExtension(filePath.Trim());
        if (string.IsNullOrWhiteSpace(ext))
        {
            return null;
        }

        return ext.ToLowerInvariant() switch
        {
            ".ssl" or ".mdl" => "sosen",
            ".osrtup" or ".osrtux" => "t4tp",
            ".ini" => "multiprog",
            ".trgf" => "tridonic",
            _ => null
        };
    }

    public static string FormatBrandDisplayName(string? brandId)
    {
        if (string.IsNullOrWhiteSpace(brandId))
        {
            return string.Empty;
        }

        return brandId.Trim().ToLowerInvariant() switch
        {
            "sosen" => "Sosen",
            "t4tp" => "T4TP",
            "multiprog" => "Multi-Prog",
            "tridonic" => "Tridonic",
            _ => brandId.Trim()
        };
    }

    public static string FormatBrandBadge(string? brandId)
    {
        if (string.IsNullOrWhiteSpace(brandId))
        {
            return string.Empty;
        }

        return brandId.Trim().ToLowerInvariant() switch
        {
            "sosen" => "SOSEN",
            "t4tp" => "T4TP",
            "multiprog" => "MULTI-PROG",
            "tridonic" => "TRIDONIC",
            _ => brandId.Trim().ToUpperInvariant()
        };
    }

    public static string FormatActiveProgrammerBadge(
        string? brandId,
        ProgrammerHardwareKind hardwareKind = ProgrammerHardwareKind.Unknown)
    {
        if (!string.IsNullOrWhiteSpace(brandId))
        {
            return brandId.Trim().ToLowerInvariant() switch
            {
                "sosen" => "Sosen",
                "t4tp" => "Inventronics (T4TP)",
                "multiprog" => "Inventronics (Multi-Prog)",
                "tridonic" => "Tridonic",
                _ => FormatBrandDisplayName(brandId)
            };
        }

        return hardwareKind switch
        {
            ProgrammerHardwareKind.SosenCom => "Sosen",
            ProgrammerHardwareKind.InventronicsPrgMul2 => "Inventronics",
            ProgrammerHardwareKind.InventronicsPrgMul2T4tp => "Inventronics (T4TP)",
            ProgrammerHardwareKind.FeigNfc => "FEIG NFC",
            ProgrammerHardwareKind.DaliUsb => PortClassificationHelper.OsramDaliMagicDisplayName,
            _ => string.Empty
        };
    }

    /// <summary>
    /// Returns the single confirmed programmer port when exactly one real programmer is present.
    /// Ignores unconfirmed motherboard/Bluetooth COM ports; returns null when 0 or 2+ confirmed programmers exist.
    /// </summary>
    public static ProbedPortInfo? SelectSingleAutoConnectPort(IReadOnlyList<ProbedPortInfo> ports)
    {
        ArgumentNullException.ThrowIfNull(ports);

        ProbedPortInfo? candidate = null;
        foreach (var port in ports)
        {
            if (!port.IsConfirmedProgrammer)
            {
                continue;
            }

            if (candidate is not null)
            {
                return null;
            }

            candidate = port;
        }

        return candidate;
    }

    /// <summary>
    /// Orders candidate brand IDs for Stage 2 driver discovery, prioritizing any user-bound or previously matched brand.
    /// </summary>
    public static IReadOnlyList<string> OrderCandidateBrands(
        ProbedPortInfo probedPort,
        IReadOnlyList<string> registeredBrands,
        string? preferredBrandId = null)
    {
        ArgumentNullException.ThrowIfNull(probedPort);
        ArgumentNullException.ThrowIfNull(registeredBrands);

        var registeredSet = new HashSet<string>(registeredBrands, StringComparer.OrdinalIgnoreCase);
        var ordered = new List<string>(registeredBrands.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string? brandId)
        {
            if (!string.IsNullOrWhiteSpace(brandId) &&
                registeredSet.Contains(brandId.Trim()) &&
                seen.Add(brandId.Trim()))
            {
                ordered.Add(registeredBrands.First(b => string.Equals(b, brandId.Trim(), StringComparison.OrdinalIgnoreCase)));
            }
        }

        TryAdd(preferredBrandId);
        TryAdd(probedPort.Port.SuggestedBrandId);

        foreach (var candidate in probedPort.CandidateBrandIds)
        {
            TryAdd(candidate);
        }

        // If hardware was completely unknown (no probe signature), allow fallback across all registered COM-capable brands.
        if (ordered.Count == 0)
        {
            foreach (var brand in registeredBrands)
            {
                TryAdd(brand);
            }
        }

        return ordered;
    }
}
