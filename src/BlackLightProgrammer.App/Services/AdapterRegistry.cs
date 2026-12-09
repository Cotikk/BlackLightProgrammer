using System.IO;
using BlackLightProgrammer.Core.Services;

namespace BlackLightProgrammer.App.Services;

public sealed class AdapterRegistry : IAsyncDisposable
{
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
            Register(CreateMockAdapterSpec());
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
                    host = new AdapterProcessHost(spec, _leaseManager);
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

    public static AdapterLaunchSpec CreateMockAdapterSpec()
    {
        var baseDir = AppContext.BaseDirectory;
        var standaloneCandidates = new[]
        {
            Path.Combine(baseDir, "adapters", "mock", "BlackLightProgrammer.Adapter.Mock.exe"),
            Path.Combine(baseDir, "BlackLightProgrammer.Adapter.Mock.exe"),
            Path.Combine(baseDir, "adapters", "mock", "BlackLightProgrammer.Adapter.Mock.dll"),
            Path.Combine(baseDir, "BlackLightProgrammer.Adapter.Mock.dll")
        };

        foreach (var candidate in standaloneCandidates)
        {
            if (File.Exists(candidate))
            {
                return CreateLaunchSpecForTarget("mock", candidate);
            }
        }

        var devRelativeCandidates = new[]
        {
            Path.Combine("src", "BlackLightProgrammer.Adapter.Mock", "bin", "Debug", "net8.0", "BlackLightProgrammer.Adapter.Mock.dll"),
            Path.Combine("src", "BlackLightProgrammer.Adapter.Mock", "bin", "Release", "net8.0", "BlackLightProgrammer.Adapter.Mock.dll"),
            Path.Combine("src", "BlackLightProgrammer.Adapter.Mock", "bin", "Debug", "net8.0", "BlackLightProgrammer.Adapter.Mock.exe"),
            Path.Combine("src", "BlackLightProgrammer.Adapter.Mock", "bin", "Release", "net8.0", "BlackLightProgrammer.Adapter.Mock.exe")
        };

        var current = new DirectoryInfo(baseDir);
        for (var depth = 0; depth < 8 && current is not null; depth++, current = current.Parent)
        {
            foreach (var relative in devRelativeCandidates)
            {
                var fullPath = Path.Combine(current.FullName, relative);
                if (File.Exists(fullPath))
                {
                    return CreateLaunchSpecForTarget("mock", fullPath);
                }
            }
        }

        // Fallback spec referencing standard standalone location so RegisteredBrands stays populated.
        var fallbackDll = Path.Combine(baseDir, "adapters", "mock", "BlackLightProgrammer.Adapter.Mock.dll");
        return CreateLaunchSpecForTarget("mock", fallbackDll);
    }

    private static AdapterLaunchSpec CreateLaunchSpecForTarget(string brandId, string targetPath)
    {
        var workingDir = Path.GetDirectoryName(targetPath);
        if (targetPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            return new AdapterLaunchSpec(
                BrandId: brandId,
                ExecutablePath: ResolveDotnetExecutable(),
                Arguments: $"exec \"{targetPath}\"",
                WorkingDirectory: workingDir);
        }

        return new AdapterLaunchSpec(
            BrandId: brandId,
            ExecutablePath: targetPath,
            Arguments: string.Empty,
            WorkingDirectory: workingDir);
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
}
