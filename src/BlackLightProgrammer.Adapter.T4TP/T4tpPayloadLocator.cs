using System.IO;

namespace BlackLightProgrammer.Adapter.T4TP;

public sealed record T4tpPayloadPaths(
    string RootDir,
    string ProgDir,
    string OnPremDir,
    string DatabasePath,
    string FeaDir,
    string XmlDir,
    string ProgrammingApiPath,
    string T4tApiDllPath,
    string DdStoreApiDllPath,
    string PythonExePath,
    string Ddf2FfScriptPath);

public static class T4tpPayloadLocator
{
    public static T4tpPayloadPaths Resolve(string? explicitRoot = null)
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
            var envRoot = Environment.GetEnvironmentVariable("T4TP_VENDOR_ROOT");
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
                    probeRoots.Add(Path.GetFullPath(Path.Combine(current.FullName, "vendors", "t4tp")));
                }

                searchedRoots.AddRange(probeRoots);

                foreach (var candidate in probeRoots)
                {
                    if (File.Exists(Path.Combine(candidate, "prog", "ProgrammingAPI.dll")))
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
                $"T4TP vendor payload directory not found. Probed: {string.Join("; ", searchedRoots)}");
        }

        var progDir = Path.Combine(rootDir, "prog");
        var onPremDir = Path.Combine(rootDir, "onprem");
        var dataDir = Path.Combine(onPremDir, "data");
        var databasePath = Path.Combine(dataDir, "ddstoredatabase.db");
        var feaDir = Path.Combine(dataDir, "fea");
        var xmlDir = Path.Combine(dataDir, "xml");
        var programmingApiPath = Path.Combine(progDir, "ProgrammingAPI.dll");
        var t4tApiDllPath = Path.Combine(onPremDir, "t4tapi", "t4tapi.dll");
        var ddStoreApiDllPath = Path.Combine(onPremDir, "ddstoreapi", "DDStoreApi.dll");
        var pythonExePath = Path.Combine(onPremDir, "ddf2ffconverter", "python.exe");
        var ddf2FfScriptPath = Path.Combine(onPremDir, "ddf2ffconverter", "ddf2ffconverter", "application.py");

        var missingItems = new List<string>();
        CheckFile(rootDir, programmingApiPath, @"prog\ProgrammingAPI.dll", missingItems);
        CheckFile(rootDir, databasePath, @"onprem\data\ddstoredatabase.db", missingItems);
        CheckDirectory(rootDir, feaDir, @"onprem\data\fea", missingItems);
        CheckDirectory(rootDir, xmlDir, @"onprem\data\xml", missingItems);
        CheckFile(rootDir, t4tApiDllPath, @"onprem\t4tapi\t4tapi.dll", missingItems);
        CheckFile(rootDir, ddStoreApiDllPath, @"onprem\ddstoreapi\DDStoreApi.dll", missingItems);
        CheckFile(rootDir, pythonExePath, @"onprem\ddf2ffconverter\python.exe", missingItems);
        CheckFile(rootDir, ddf2FfScriptPath, @"onprem\ddf2ffconverter\ddf2ffconverter\application.py", missingItems);

        if (missingItems.Count > 0)
        {
            throw new FileNotFoundException(
                $"T4TP vendor payload at '{rootDir}' is missing required item(s): {string.Join(", ", missingItems)}");
        }

        return new T4tpPayloadPaths(
            RootDir: rootDir,
            ProgDir: progDir,
            OnPremDir: onPremDir,
            DatabasePath: databasePath,
            FeaDir: feaDir,
            XmlDir: xmlDir,
            ProgrammingApiPath: programmingApiPath,
            T4tApiDllPath: t4tApiDllPath,
            DdStoreApiDllPath: ddStoreApiDllPath,
            PythonExePath: pythonExePath,
            Ddf2FfScriptPath: ddf2FfScriptPath);
    }

    private static void CheckFile(string rootDir, string fullPath, string relativeLabel, List<string> missingItems)
    {
        if (!File.Exists(fullPath))
        {
            missingItems.Add(relativeLabel);
        }
    }

    private static void CheckDirectory(string rootDir, string fullPath, string relativeLabel, List<string> missingItems)
    {
        if (!Directory.Exists(fullPath))
        {
            missingItems.Add(relativeLabel);
        }
    }
}
