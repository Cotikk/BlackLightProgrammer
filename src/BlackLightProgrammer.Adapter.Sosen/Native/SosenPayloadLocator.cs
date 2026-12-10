using System.IO;

namespace BlackLightProgrammer.Adapter.Sosen.Native;

public sealed record PayloadValidationResult(
    bool IsValid,
    string NormalizedRoot,
    IReadOnlyList<string> MissingFiles);

/// <summary>
/// Validates staged Sosen runtime directories and preserves full UTF-16 paths
/// required by <c>SosenProgrammerV3InitW</c>.
/// </summary>
public static class SosenPayloadLocator
{
    public const string VendorRootEnvironmentVariable = "SOSEN_VENDOR_ROOT";

    private static readonly string[] RequiredRelativeFiles =
    [
        "Programmer3.dll",
        "sqlite3mc.dll",
        "StdHv.dll",
        "StdLibCurl.dll",
        @"Library\feusb.dll",
        @"Library\CfgSerial.dll",
        @"Config\Config.ini",
        @"Config\CfgFeig.ini",
        @"DllExport\DBase\DBase_N1.db"
    ];

    public static PayloadValidationResult Validate(string payloadRoot)
    {
        if (string.IsNullOrWhiteSpace(payloadRoot))
        {
            return new PayloadValidationResult(
                IsValid: false,
                NormalizedRoot: string.Empty,
                MissingFiles: RequiredRelativeFiles.ToArray());
        }

        string normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(payloadRoot));
        var missing = new List<string>();

        foreach (string relativeFile in RequiredRelativeFiles)
        {
            string fullPath = Path.Combine(normalizedRoot, relativeFile);
            if (!File.Exists(fullPath))
            {
                missing.Add(relativeFile);
            }
        }

        return new PayloadValidationResult(
            IsValid: missing.Count == 0,
            NormalizedRoot: normalizedRoot,
            MissingFiles: missing);
    }

    public static (string DbaseDir, string ConfigDir, string LibraryDir) GetInitDirectories(string normalizedRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(normalizedRoot);

        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(normalizedRoot));
        return (
            EnsureTrailingSeparator(Path.Combine(root, "DllExport", "DBase")),
            EnsureTrailingSeparator(Path.Combine(root, "Config")),
            EnsureTrailingSeparator(Path.Combine(root, "Library")));
    }

    public static string ResolveDefaultPayloadRoot(
        Func<string, string?>? getEnvironmentVariable = null,
        string? baseDirectory = null)
    {
        var envLookup = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        string? envRoot = envLookup(VendorRootEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(envRoot))
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(envRoot));
        }

        string effectiveBaseDir = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(baseDirectory ?? AppContext.BaseDirectory));

        var probeRoots = new List<string>();
        var current = new DirectoryInfo(effectiveBaseDir);
        for (int depth = 0; depth < 8 && current is not null; depth++, current = current.Parent)
        {
            probeRoots.Add(Path.Combine(current.FullName, "vendors", "sosen"));
        }

        string cwdCandidate = Path.Combine(Directory.GetCurrentDirectory(), "vendors", "sosen");
        if (!probeRoots.Contains(cwdCandidate, StringComparer.OrdinalIgnoreCase))
        {
            probeRoots.Add(cwdCandidate);
        }

        foreach (string candidate in probeRoots)
        {
            if (File.Exists(Path.Combine(candidate, "Programmer3.dll")))
            {
                return Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
            }
        }

        foreach (string candidate in probeRoots)
        {
            if (Directory.Exists(candidate))
            {
                return Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
            }
        }

        return Path.Combine(effectiveBaseDir, "vendors", "sosen");
    }

    public static string FormatValidationError(PayloadValidationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (result.IsValid)
        {
            return string.Empty;
        }

        string rootDisplay = string.IsNullOrWhiteSpace(result.NormalizedRoot) ? "<empty>" : result.NormalizedRoot;
        string missingList = string.Join(", ", result.MissingFiles);
        return $"Sosen runtime payload validation failed under '{rootDisplay}'. Missing required files: {missingList}. " +
               $"Run scripts/stage-sosen-vendor.ps1 or set {VendorRootEnvironmentVariable}.";
    }

    private static string EnsureTrailingSeparator(string directoryPath) =>
        directoryPath.EndsWith(Path.DirectorySeparatorChar)
            ? directoryPath
            : directoryPath + Path.DirectorySeparatorChar;
}
