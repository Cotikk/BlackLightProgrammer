using System.IO;
using BlackLightProgrammer.Core.Services;

namespace BlackLightProgrammer.App.Services;

public sealed class AdapterRegistry : IAsyncDisposable
{
    private static readonly TimeSpan DefaultRpcTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SosenRpcTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan T4tpRpcTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan MultiProgRpcTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan TridonicRpcTimeout = TimeSpan.FromSeconds(90);

    private readonly TransportLeaseManager _leaseManager;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly Dictionary<string, AdapterLaunchSpec> _specs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AdapterProcessHost> _hosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _registeredBrands = new();
    private bool _disposed;

    public AdapterRegistry(TransportLeaseManager leaseManager, bool registerBuiltInAdapters = true)
    {
        _leaseManager = leaseManager ?? throw new ArgumentNullException(nameof(leaseManager));

        if (registerBuiltInAdapters)
        {
            Register(CreateSosenAdapterSpec());
            Register(CreateT4tpAdapterSpec());
            Register(CreateMultiProgAdapterSpec());
            Register(CreateTridonicAdapterSpec());
        }
    }

    public TransportLeaseManager LeaseManager => _leaseManager;

    public IReadOnlyList<string> RegisteredBrands
    {
        get
        {
            lock (_specs)
            {
                return _registeredBrands.ToArray();
            }
        }
    }

    public void Register(AdapterLaunchSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentException.ThrowIfNullOrWhiteSpace(spec.BrandId);
        ArgumentException.ThrowIfNullOrWhiteSpace(spec.ExecutablePath);

        lock (_specs)
        {
            if (!_specs.ContainsKey(spec.BrandId))
            {
                _registeredBrands.Add(spec.BrandId);
            }

            _specs[spec.BrandId] = spec;
        }
    }

    public AdapterProcessHost? TryGetActiveHost(string brandId)
    {
        if (string.IsNullOrWhiteSpace(brandId))
        {
            return null;
        }

        lock (_hosts)
        {
            return _hosts.TryGetValue(brandId, out var host) ? host : null;
        }
    }

    public async Task<AdapterProcessHost> GetOrStartAsync(string brandId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(brandId);
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _lifecycleLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            AdapterLaunchSpec? spec;
            lock (_specs)
            {
                _specs.TryGetValue(brandId, out spec);
            }

            if (spec is null)
            {
                throw new KeyNotFoundException($"No adapter is registered for brand '{brandId}'.");
            }

            AdapterProcessHost? host;
            lock (_hosts)
            {
                if (!_hosts.TryGetValue(brandId, out host))
                {
                    var timeout = ResolveRpcTimeout(spec.BrandId);
                    host = new AdapterProcessHost(spec, _leaseManager, timeout);
                    _hosts[brandId] = host;
                }
            }

            if (!host.IsRunning)
            {
                await host.StartAsync(ct).ConfigureAwait(false);
            }

            return host;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task StopBrandAsync(string brandId)
    {
        if (string.IsNullOrWhiteSpace(brandId) || _disposed)
        {
            return;
        }

        AdapterProcessHost? hostToStop = null;
        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_hosts)
            {
                if (_hosts.TryGetValue(brandId, out var existing))
                {
                    hostToStop = existing;
                    _hosts.Remove(brandId);
                }
            }
        }
        finally
        {
            _lifecycleLock.Release();
        }

        if (hostToStop is not null)
        {
            try
            {
                await hostToStop.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // Best-effort adapter cleanup.
            }
        }
    }

    public int ActiveHostCount
    {
        get
        {
            lock (_hosts)
            {
                return _hosts.Values.Count(h => h.IsRunning);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        List<AdapterProcessHost> hostsToDispose;

        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            lock (_hosts)
            {
                hostsToDispose = _hosts.Values.ToList();
                _hosts.Clear();
            }
        }
        finally
        {
            _lifecycleLock.Release();
        }

        foreach (var host in hostsToDispose)
        {
            try
            {
                await host.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // Best-effort cleanup of child adapters on shutdown.
            }
        }

        _lifecycleLock.Dispose();
    }

    public static AdapterLaunchSpec CreateSosenAdapterSpec()
    {
        var baseDir = AppContext.BaseDirectory;
        var vendorRoot = ResolveSosenVendorRoot(baseDir);

        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["SOSEN_VENDOR_ROOT"] = vendorRoot
        };

        var x86Root = ResolveX86DotnetRoot();
        if (!string.IsNullOrWhiteSpace(x86Root))
        {
            environment["DOTNET_ROOT_X86"] = x86Root;
            environment["DOTNET_ROOT(x86)"] = x86Root;
        }

        // Prefer shared win-x86 apphost .exe in adapters\ first, then legacy per-brand folder / .dll fallbacks.
        var standaloneCandidates = new[]
        {
            Path.Combine(baseDir, "adapters", "BlackLightProgrammer.Adapter.Sosen.exe"),
            Path.Combine(baseDir, "adapters", "sosen", "BlackLightProgrammer.Adapter.Sosen.exe"),
            Path.Combine(baseDir, "BlackLightProgrammer.Adapter.Sosen.exe"),
            Path.Combine(baseDir, "adapters", "BlackLightProgrammer.Adapter.Sosen.dll"),
            Path.Combine(baseDir, "adapters", "sosen", "BlackLightProgrammer.Adapter.Sosen.dll"),
            Path.Combine(baseDir, "BlackLightProgrammer.Adapter.Sosen.dll")
        };

        foreach (var candidate in standaloneCandidates)
        {
            if (File.Exists(candidate))
            {
                return CreateLaunchSpecForTarget("sosen", candidate, environment);
            }
        }

        var isReleaseBuild = baseDir.Contains(
            $"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}",
            StringComparison.OrdinalIgnoreCase);
        var configs = isReleaseBuild ? new[] { "Release", "Debug" } : new[] { "Debug", "Release" };

        var devRelativeCandidates = new List<string>(8);
        foreach (var config in configs)
        {
            devRelativeCandidates.Add(Path.Combine("src", "BlackLightProgrammer.Adapter.Sosen", "bin", config, "net8.0", "win-x86", "BlackLightProgrammer.Adapter.Sosen.exe"));
        }

        foreach (var config in configs)
        {
            devRelativeCandidates.Add(Path.Combine("src", "BlackLightProgrammer.Adapter.Sosen", "bin", config, "net8.0", "BlackLightProgrammer.Adapter.Sosen.exe"));
        }

        foreach (var config in configs)
        {
            devRelativeCandidates.Add(Path.Combine("src", "BlackLightProgrammer.Adapter.Sosen", "bin", config, "net8.0", "win-x86", "BlackLightProgrammer.Adapter.Sosen.dll"));
        }

        foreach (var config in configs)
        {
            devRelativeCandidates.Add(Path.Combine("src", "BlackLightProgrammer.Adapter.Sosen", "bin", config, "net8.0", "BlackLightProgrammer.Adapter.Sosen.dll"));
        }

        var current = new DirectoryInfo(baseDir);
        for (var depth = 0; depth < 8 && current is not null; depth++, current = current.Parent)
        {
            foreach (var relative in devRelativeCandidates)
            {
                var fullPath = Path.Combine(current.FullName, relative);
                if (File.Exists(fullPath))
                {
                    return CreateLaunchSpecForTarget("sosen", fullPath, environment);
                }
            }
        }

        var fallbackExe = Path.Combine(baseDir, "adapters", "BlackLightProgrammer.Adapter.Sosen.exe");
        return CreateLaunchSpecForTarget("sosen", fallbackExe, environment);
    }

    public static AdapterLaunchSpec CreateT4tpAdapterSpec()
    {
        var baseDir = AppContext.BaseDirectory;
        var vendorRoot = ResolveT4tpVendorRoot(baseDir);

        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["T4TP_VENDOR_ROOT"] = vendorRoot
        };

        var x86Root = ResolveX86DotnetRoot();
        if (!string.IsNullOrWhiteSpace(x86Root))
        {
            environment["DOTNET_ROOT_X86"] = x86Root;
            environment["DOTNET_ROOT(x86)"] = x86Root;
        }

        // Prefer shared win-x86 apphost .exe in adapters\ first so 32-bit ProgrammingAPI.dll loads cleanly.
        var standaloneCandidates = new[]
        {
            Path.Combine(baseDir, "adapters", "BlackLightProgrammer.Adapter.T4TP.exe"),
            Path.Combine(baseDir, "adapters", "t4tp", "BlackLightProgrammer.Adapter.T4TP.exe"),
            Path.Combine(baseDir, "BlackLightProgrammer.Adapter.T4TP.exe"),
            Path.Combine(baseDir, "adapters", "BlackLightProgrammer.Adapter.T4TP.dll"),
            Path.Combine(baseDir, "adapters", "t4tp", "BlackLightProgrammer.Adapter.T4TP.dll"),
            Path.Combine(baseDir, "BlackLightProgrammer.Adapter.T4TP.dll")
        };

        foreach (var candidate in standaloneCandidates)
        {
            if (File.Exists(candidate))
            {
                return CreateLaunchSpecForTarget("t4tp", candidate, environment);
            }
        }

        var isReleaseBuild = baseDir.Contains(
            $"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}",
            StringComparison.OrdinalIgnoreCase);
        var configs = isReleaseBuild ? new[] { "Release", "Debug" } : new[] { "Debug", "Release" };

        var devRelativeCandidates = new List<string>(8);
        foreach (var config in configs)
        {
            devRelativeCandidates.Add(Path.Combine("src", "BlackLightProgrammer.Adapter.T4TP", "bin", config, "net8.0-windows", "win-x86", "BlackLightProgrammer.Adapter.T4TP.exe"));
        }

        foreach (var config in configs)
        {
            devRelativeCandidates.Add(Path.Combine("src", "BlackLightProgrammer.Adapter.T4TP", "bin", config, "net8.0-windows", "BlackLightProgrammer.Adapter.T4TP.exe"));
        }

        foreach (var config in configs)
        {
            devRelativeCandidates.Add(Path.Combine("src", "BlackLightProgrammer.Adapter.T4TP", "bin", config, "net8.0-windows", "win-x86", "BlackLightProgrammer.Adapter.T4TP.dll"));
        }

        foreach (var config in configs)
        {
            devRelativeCandidates.Add(Path.Combine("src", "BlackLightProgrammer.Adapter.T4TP", "bin", config, "net8.0-windows", "BlackLightProgrammer.Adapter.T4TP.dll"));
        }

        var current = new DirectoryInfo(baseDir);
        for (var depth = 0; depth < 8 && current is not null; depth++, current = current.Parent)
        {
            foreach (var relative in devRelativeCandidates)
            {
                var fullPath = Path.Combine(current.FullName, relative);
                if (File.Exists(fullPath))
                {
                    return CreateLaunchSpecForTarget("t4tp", fullPath, environment);
                }
            }
        }

        var fallbackExe = Path.Combine(baseDir, "adapters", "BlackLightProgrammer.Adapter.T4TP.exe");
        return CreateLaunchSpecForTarget("t4tp", fallbackExe, environment);
    }

    public static AdapterLaunchSpec CreateMultiProgAdapterSpec()
    {
        var baseDir = AppContext.BaseDirectory;
        var vendorRoot = ResolveMultiProgVendorRoot(baseDir);

        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["MULTIPROG_VENDOR_ROOT"] = vendorRoot
        };

        var standaloneCandidates = new[]
        {
            Path.Combine(baseDir, "adapters", "BlackLightProgrammer.Adapter.MultiProg.exe"),
            Path.Combine(baseDir, "adapters", "multiprog", "BlackLightProgrammer.Adapter.MultiProg.exe"),
            Path.Combine(baseDir, "BlackLightProgrammer.Adapter.MultiProg.exe"),
            Path.Combine(baseDir, "adapters", "BlackLightProgrammer.Adapter.MultiProg.dll"),
            Path.Combine(baseDir, "adapters", "multiprog", "BlackLightProgrammer.Adapter.MultiProg.dll"),
            Path.Combine(baseDir, "BlackLightProgrammer.Adapter.MultiProg.dll")
        };

        foreach (var candidate in standaloneCandidates)
        {
            if (File.Exists(candidate))
            {
                return CreateLaunchSpecForTarget("multiprog", candidate, environment);
            }
        }

        var isReleaseBuild = baseDir.Contains(
            $"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}",
            StringComparison.OrdinalIgnoreCase);
        var configs = isReleaseBuild ? new[] { "Release", "Debug" } : new[] { "Debug", "Release" };

        var devRelativeCandidates = new List<string>(8);
        foreach (var config in configs)
        {
            devRelativeCandidates.Add(Path.Combine("src", "BlackLightProgrammer.Adapter.MultiProg", "bin", config, "net8.0", "BlackLightProgrammer.Adapter.MultiProg.dll"));
        }

        foreach (var config in configs)
        {
            devRelativeCandidates.Add(Path.Combine("src", "BlackLightProgrammer.Adapter.MultiProg", "bin", config, "net8.0", "BlackLightProgrammer.Adapter.MultiProg.exe"));
        }

        var current = new DirectoryInfo(baseDir);
        for (var depth = 0; depth < 8 && current is not null; depth++, current = current.Parent)
        {
            foreach (var relative in devRelativeCandidates)
            {
                var fullPath = Path.Combine(current.FullName, relative);
                if (File.Exists(fullPath))
                {
                    return CreateLaunchSpecForTarget("multiprog", fullPath, environment);
                }
            }
        }

        var fallbackExe = Path.Combine(baseDir, "adapters", "BlackLightProgrammer.Adapter.MultiProg.exe");
        return CreateLaunchSpecForTarget("multiprog", fallbackExe, environment);
    }

    public static AdapterLaunchSpec CreateTridonicAdapterSpec()
    {
        var baseDir = AppContext.BaseDirectory;
        var vendorRoot = ResolveTridonicVendorRoot(baseDir);

        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["TRIDONIC_VENDOR_ROOT"] = vendorRoot
        };

        var x86Root = ResolveX86DotnetRoot();
        if (!string.IsNullOrWhiteSpace(x86Root))
        {
            environment["DOTNET_ROOT_X86"] = x86Root;
            environment["DOTNET_ROOT(x86)"] = x86Root;
        }

        var standaloneCandidates = new[]
        {
            Path.Combine(baseDir, "adapters", "BlackLightProgrammer.Adapter.Tridonic.exe"),
            Path.Combine(baseDir, "adapters", "tridonic", "BlackLightProgrammer.Adapter.Tridonic.exe"),
            Path.Combine(baseDir, "BlackLightProgrammer.Adapter.Tridonic.exe"),
            Path.Combine(baseDir, "adapters", "BlackLightProgrammer.Adapter.Tridonic.dll"),
            Path.Combine(baseDir, "adapters", "tridonic", "BlackLightProgrammer.Adapter.Tridonic.dll"),
            Path.Combine(baseDir, "BlackLightProgrammer.Adapter.Tridonic.dll")
        };

        foreach (var candidate in standaloneCandidates)
        {
            if (File.Exists(candidate))
            {
                return CreateLaunchSpecForTarget("tridonic", candidate, environment);
            }
        }

        var isReleaseBuild = baseDir.Contains(
            $"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}",
            StringComparison.OrdinalIgnoreCase);
        var configs = isReleaseBuild ? new[] { "Release", "Debug" } : new[] { "Debug", "Release" };

        var devRelativeCandidates = new List<string>(8);
        foreach (var config in configs)
        {
            devRelativeCandidates.Add(Path.Combine("src", "BlackLightProgrammer.Adapter.Tridonic", "bin", config, "net8.0", "win-x86", "BlackLightProgrammer.Adapter.Tridonic.exe"));
        }

        foreach (var config in configs)
        {
            devRelativeCandidates.Add(Path.Combine("src", "BlackLightProgrammer.Adapter.Tridonic", "bin", config, "net8.0", "BlackLightProgrammer.Adapter.Tridonic.exe"));
        }

        foreach (var config in configs)
        {
            devRelativeCandidates.Add(Path.Combine("src", "BlackLightProgrammer.Adapter.Tridonic", "bin", config, "net8.0", "win-x86", "BlackLightProgrammer.Adapter.Tridonic.dll"));
        }

        foreach (var config in configs)
        {
            devRelativeCandidates.Add(Path.Combine("src", "BlackLightProgrammer.Adapter.Tridonic", "bin", config, "net8.0", "BlackLightProgrammer.Adapter.Tridonic.dll"));
        }

        var current = new DirectoryInfo(baseDir);
        for (var depth = 0; depth < 8 && current is not null; depth++, current = current.Parent)
        {
            foreach (var relative in devRelativeCandidates)
            {
                var fullPath = Path.Combine(current.FullName, relative);
                if (File.Exists(fullPath))
                {
                    return CreateLaunchSpecForTarget("tridonic", fullPath, environment);
                }
            }
        }

        var fallbackExe = Path.Combine(baseDir, "adapters", "BlackLightProgrammer.Adapter.Tridonic.exe");
        return CreateLaunchSpecForTarget("tridonic", fallbackExe, environment);
    }

    internal static TimeSpan ResolveRpcTimeout(string brandId)
    {
        if (string.Equals(brandId, "sosen", StringComparison.OrdinalIgnoreCase))
        {
            return SosenRpcTimeout;
        }

        if (string.Equals(brandId, "t4tp", StringComparison.OrdinalIgnoreCase))
        {
            return T4tpRpcTimeout;
        }

        if (string.Equals(brandId, "multiprog", StringComparison.OrdinalIgnoreCase))
        {
            return MultiProgRpcTimeout;
        }

        if (string.Equals(brandId, "tridonic", StringComparison.OrdinalIgnoreCase))
        {
            return TridonicRpcTimeout;
        }

        return DefaultRpcTimeout;
    }

    private static string ResolveMultiProgVendorRoot(string baseDir)
    {
        var probeRoots = new List<string>(8);
        var current = new DirectoryInfo(baseDir);
        for (var depth = 0; depth < 8 && current is not null; depth++, current = current.Parent)
        {
            probeRoots.Add(Path.Combine(current.FullName, "vendors", "multiprog"));
        }

        foreach (var candidate in probeRoots)
        {
            if (File.Exists(Path.Combine(candidate, "multiprog-catalog.json")))
            {
                return candidate;
            }
        }

        foreach (var candidate in probeRoots)
        {
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(baseDir, "vendors", "multiprog");
    }

    private static string ResolveTridonicVendorRoot(string baseDir)
    {
        var probeRoots = new List<string>(8);
        var current = new DirectoryInfo(baseDir);
        for (var depth = 0; depth < 8 && current is not null; depth++, current = current.Parent)
        {
            probeRoots.Add(Path.Combine(current.FullName, "vendors", "tridonic"));
        }

        foreach (var candidate in probeRoots)
        {
            if (File.Exists(Path.Combine(candidate, "DeviceServiceData.dll")))
            {
                return candidate;
            }
        }

        foreach (var candidate in probeRoots)
        {
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(baseDir, "vendors", "tridonic");
    }

    private static string ResolveT4tpVendorRoot(string baseDir)
    {
        var probeRoots = new List<string>(8);
        var current = new DirectoryInfo(baseDir);
        for (var depth = 0; depth < 8 && current is not null; depth++, current = current.Parent)
        {
            probeRoots.Add(Path.Combine(current.FullName, "vendors", "t4tp"));
        }

        foreach (var candidate in probeRoots)
        {
            if (File.Exists(Path.Combine(candidate, "prog", "ProgrammingAPI.dll")))
            {
                return candidate;
            }
        }

        foreach (var candidate in probeRoots)
        {
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(baseDir, "vendors", "t4tp");
    }

    private static string ResolveSosenVendorRoot(string baseDir)
    {
        var probeRoots = new List<string>(8);
        var current = new DirectoryInfo(baseDir);
        for (var depth = 0; depth < 8 && current is not null; depth++, current = current.Parent)
        {
            probeRoots.Add(Path.Combine(current.FullName, "vendors", "sosen"));
        }

        foreach (var candidate in probeRoots)
        {
            if (File.Exists(Path.Combine(candidate, "Programmer3.dll")))
            {
                return candidate;
            }
        }

        foreach (var candidate in probeRoots)
        {
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(baseDir, "vendors", "sosen");
    }

    private static AdapterLaunchSpec CreateLaunchSpecForTarget(
        string brandId,
        string targetPath,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var workingDir = Path.GetDirectoryName(targetPath);
        if (targetPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            var isX86Brand = string.Equals(brandId, "sosen", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(brandId, "t4tp", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(brandId, "multiprog", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(brandId, "tridonic", StringComparison.OrdinalIgnoreCase);
            var dotnetExe = isX86Brand
                ? ResolveX86DotnetExecutable()
                : ResolveDotnetExecutable();

            return new AdapterLaunchSpec(
                BrandId: brandId,
                ExecutablePath: dotnetExe,
                Arguments: $"exec \"{targetPath}\"",
                WorkingDirectory: workingDir,
                Environment: environment);
        }

        return new AdapterLaunchSpec(
            BrandId: brandId,
            ExecutablePath: targetPath,
            Arguments: string.Empty,
            WorkingDirectory: workingDir,
            Environment: environment);
    }

    private static string ResolveDotnetExecutable()
    {
        var hostPath = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (!string.IsNullOrWhiteSpace(hostPath) && File.Exists(hostPath))
        {
            return hostPath;
        }

        var localAppDataDotnet = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft",
            "dotnet",
            "dotnet.exe");

        return File.Exists(localAppDataDotnet) ? localAppDataDotnet : "dotnet";
    }

    private static string? ResolveX86DotnetRoot()
    {
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("DOTNET_ROOT_X86"),
            Environment.GetEnvironmentVariable("DOTNET_ROOT(x86)"),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft",
                "dotnet-x86"),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "dotnet")
        };

        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate) &&
                File.Exists(Path.Combine(candidate, "dotnet.exe")))
            {
                return candidate;
            }
        }

        return null;
    }

    private static string ResolveX86DotnetExecutable()
    {
        var x86Root = ResolveX86DotnetRoot();
        if (!string.IsNullOrWhiteSpace(x86Root))
        {
            return Path.Combine(x86Root, "dotnet.exe");
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft",
            "dotnet-x86",
            "dotnet.exe");
    }
}
