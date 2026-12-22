using System.IO;

namespace BlackLightProgrammer.Adapter.Tridonic;

internal sealed record TridonicPayloadPaths(string VendorRoot)
{
    public string DeviceServiceDataDll => Path.Combine(VendorRoot, "DeviceServiceData.dll");
    public string CommonCompanionSuiteDll => Path.Combine(VendorRoot, "Common.CompanionSuite.dll");
    public string TridonicNfcServicesDll => Path.Combine(VendorRoot, "TridonicNfcServices.dll");
    public string FileIOServicesDll => Path.Combine(VendorRoot, "FileIOServices.dll");
    public string SecurityManagementDll => Path.Combine(VendorRoot, "Common.Security.Management.dll");
    public string KeychainDll => Path.Combine(VendorRoot, "Keychain.dll");
    public string SharpZipLibDll => Path.Combine(VendorRoot, "ICSharpCode.SharpZipLib.dll");
    public string ViewModelsDeviceDataAgentDll => Path.Combine(VendorRoot, "ViewModelsDeviceDataAgent.dll");
}

internal static class TridonicPayloadLocator
{
    public const string VendorRootEnvVar = "TRIDONIC_VENDOR_ROOT";

    public static TridonicPayloadPaths Resolve(string? explicitRoot = null)
    {
        var candidates = new List<string>(10);

        if (!string.IsNullOrWhiteSpace(explicitRoot))
        {
            candidates.Add(Path.GetFullPath(explicitRoot.Trim()));
        }

        var envRoot = Environment.GetEnvironmentVariable(VendorRootEnvVar);
        if (!string.IsNullOrWhiteSpace(envRoot))
        {
            candidates.Add(Path.GetFullPath(envRoot.Trim()));
        }

        var current = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; depth < 8 && current is not null; depth++, current = current.Parent)
        {
            candidates.Add(Path.Combine(current.FullName, "vendors", "tridonic"));
        }

        foreach (var candidate in candidates)
        {
            var paths = new TridonicPayloadPaths(candidate);
            if (File.Exists(paths.DeviceServiceDataDll) &&
                File.Exists(paths.CommonCompanionSuiteDll) &&
                File.Exists(paths.TridonicNfcServicesDll))
            {
                return paths;
            }
        }

        var searched = string.Join("; ", candidates.Distinct(StringComparer.OrdinalIgnoreCase));
        throw new FileNotFoundException(
            $"Tridonic vendor payload not found. Run scripts/stage-tridonic-vendor.ps1 or set {VendorRootEnvVar}. Searched: {searched}");
    }

    public static bool TryResolve(out TridonicPayloadPaths? paths, string? explicitRoot = null)
    {
        try
        {
            paths = Resolve(explicitRoot);
            return true;
        }
        catch (FileNotFoundException)
        {
            paths = null;
            return false;
        }
    }
}
