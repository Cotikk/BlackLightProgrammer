using System.IO;

namespace BlackLightProgrammer.Adapter.MultiProg;

public sealed record MultiProgPayloadPaths(
    string RootDir,
    string CatalogJsonPath,
    string IntelligentDriverDir);

public static class MultiProgPayloadLocator
{
    public static MultiProgPayloadPaths Resolve(string? explicitRoot = null)
    {
        var searchedRoots = new List<string>();
        string? rootDir = null;

        if (!string.IsNullOrWhiteSpace(explicitRoot))
        {
            var candidate = Path.GetFullPath(explicitRoot.Trim());
            searchedRoots.Add(candidate);
            if (Directory.Exists(candidate))
            {
                rootDir = candidate;
            }
        }
        else
        {
            var envRoot = Environment.GetEnvironmentVariable("MULTIPROG_VENDOR_ROOT");
            if (!string.IsNullOrWhiteSpace(envRoot))
            {
                var candidate = Path.GetFullPath(envRoot.Trim());
                searchedRoots.Add(candidate);
                if (Directory.Exists(candidate))
                {
                    rootDir = candidate;
                }
            }
            else
            {
                var probeRoots = new List<string>(10);
                var current = new DirectoryInfo(AppContext.BaseDirectory);
                for (var depth = 0; depth <= 8 && current is not null; depth++, current = current.Parent)
                {
                    probeRoots.Add(Path.GetFullPath(Path.Combine(current.FullName, "vendors", "multiprog")));
                }

                searchedRoots.AddRange(probeRoots);

                foreach (var candidate in probeRoots)
                {
                    if (File.Exists(Path.Combine(candidate, "multiprog-catalog.json")))
                    {
                        rootDir = candidate;
                        break;
                    }
                }

                if (rootDir is null)
                {
                    foreach (var candidate in probeRoots)
                    {
                        if (Directory.Exists(candidate))
                        {
                            rootDir = candidate;
                            break;
                        }
                    }
                }
            }
        }

        if (rootDir is null)
        {
            throw new DirectoryNotFoundException(
                $"MultiProg vendor payload directory not found. Probed: {string.Join("; ", searchedRoots)}");
        }

        var catalogJsonPath = Path.Combine(rootDir, "multiprog-catalog.json");
        if (!File.Exists(catalogJsonPath))
        {
            throw new FileNotFoundException(
                $"MultiProg catalog JSON not found at '{catalogJsonPath}'. Run scripts/stage-multiprog-vendor.ps1 to generate it.",
                catalogJsonPath);
        }

        var intelligentDriverDir = Path.Combine(rootDir, "ProductName", "Intelligent Driver");
        return new MultiProgPayloadPaths(rootDir, catalogJsonPath, intelligentDriverDir);
    }
}
