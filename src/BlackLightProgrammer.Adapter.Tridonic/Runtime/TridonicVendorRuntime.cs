using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text;

namespace BlackLightProgrammer.Adapter.Tridonic.Runtime;

internal sealed class TridonicVendorRuntime
{
    private static readonly ConcurrentDictionary<string, TridonicVendorRuntime> Instances =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly TridonicLoadContext _loadContext;
    private readonly object _initLock = new();
    private bool _dllDirSet;

    public TridonicPayloadPaths Paths { get; }
    public Assembly DeviceServiceDataAssembly { get; }
    public Assembly CommonCompanionSuiteAssembly { get; }
    public Assembly TridonicNfcServicesAssembly { get; }
    public Assembly FileIOServicesAssembly { get; }
    public Assembly SecurityManagementAssembly { get; }
    public Assembly KeychainAssembly { get; }
    public Assembly SharpZipLibAssembly { get; }
    public Assembly ViewModelsDeviceDataAgentAssembly { get; }
    public Assembly TridonicTagAssembly { get; }
    public Assembly TridonicTagCoreAssembly { get; }
    public Assembly TridonicTagProceduresAssembly { get; }

    private TridonicVendorRuntime(TridonicPayloadPaths paths)
    {
        Paths = paths;
        EnsureNativeSearchPath();

        _loadContext = new TridonicLoadContext(paths.VendorRoot);
        DeviceServiceDataAssembly = _loadContext.LoadFromAssemblyPath(paths.DeviceServiceDataDll);
        ViewModelsDeviceDataAgentAssembly = _loadContext.LoadFromAssemblyPath(paths.ViewModelsDeviceDataAgentDll);
        SecurityManagementAssembly = _loadContext.LoadFromAssemblyPath(paths.SecurityManagementDll);
        KeychainAssembly = _loadContext.LoadFromAssemblyPath(paths.KeychainDll);
        SharpZipLibAssembly = _loadContext.LoadFromAssemblyPath(paths.SharpZipLibDll);
        FileIOServicesAssembly = _loadContext.LoadFromAssemblyPath(paths.FileIOServicesDll);
        CommonCompanionSuiteAssembly = _loadContext.LoadFromAssemblyPath(paths.CommonCompanionSuiteDll);
        TridonicNfcServicesAssembly = _loadContext.LoadFromAssemblyPath(paths.TridonicNfcServicesDll);
        TridonicTagAssembly = _loadContext.LoadFromAssemblyPath(Path.Combine(paths.VendorRoot, "TridonicTag.dll"));
        TridonicTagCoreAssembly = _loadContext.LoadFromAssemblyPath(Path.Combine(paths.VendorRoot, "TridonicTagCore.dll"));
        TridonicTagProceduresAssembly = _loadContext.LoadFromAssemblyPath(Path.Combine(paths.VendorRoot, "TridonicTagProcedures.dll"));
    }

    public static TridonicVendorRuntime GetOrLoad(TridonicPayloadPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return Instances.GetOrAdd(Path.GetFullPath(paths.VendorRoot), _ => new TridonicVendorRuntime(paths));
    }

    public Type GetRequiredType(Assembly assembly, string fullName) =>
        assembly.GetType(fullName, throwOnError: true)!;

    public string ReadTrifCatalogXml()
    {
        const string resourceName = "DeviceServiceData.FileRepository.TridonicDevices.trif";
        using var stream = DeviceServiceDataAssembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{resourceName}' missing from DeviceServiceData.dll.");
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private void EnsureNativeSearchPath()
    {
        lock (_initLock)
        {
            if (_dllDirSet)
            {
                return;
            }

            SetDllDirectoryW(Paths.VendorRoot);
            _dllDirSet = true;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetDllDirectoryW(string lpPathName);

    private sealed class TridonicLoadContext : AssemblyLoadContext
    {
        private readonly string _vendorDir;

        public TridonicLoadContext(string vendorDir)
            : base(name: $"Tridonic:{vendorDir}", isCollectible: false)
        {
            _vendorDir = Path.GetFullPath(vendorDir);
            Resolving += (_, name) => ResolveManaged(name);
            ResolvingUnmanagedDll += (_, name) => ResolveUnmanaged(name);
        }

        protected override Assembly? Load(AssemblyName assemblyName) => ResolveManaged(assemblyName);

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName) => ResolveUnmanaged(unmanagedDllName);

        private Assembly? ResolveManaged(AssemblyName assemblyName)
        {
            var simpleName = assemblyName.Name;
            if (string.IsNullOrWhiteSpace(simpleName))
            {
                return null;
            }

            // Always let .NET 8 default ALC serve core BCL/runtime facade assemblies.
            if (string.Equals(simpleName, "mscorlib", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(simpleName, "netstandard", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(simpleName, "Microsoft.CSharp", StringComparison.OrdinalIgnoreCase) ||
                simpleName.StartsWith("System.", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(simpleName, "System.Runtime.CompilerServices.Unsafe", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var candidate = Path.Combine(_vendorDir, simpleName + ".dll");
            return File.Exists(candidate) ? LoadFromAssemblyPath(candidate) : null;
        }

        private IntPtr ResolveUnmanaged(string unmanagedDllName)
        {
            var direct = Path.Combine(_vendorDir, unmanagedDllName);
            if (File.Exists(direct))
            {
                return LoadUnmanagedDllFromPath(direct);
            }

            if (!unmanagedDllName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                var withExt = Path.Combine(_vendorDir, unmanagedDllName + ".dll");
                if (File.Exists(withExt))
                {
                    return LoadUnmanagedDllFromPath(withExt);
                }
            }

            return IntPtr.Zero;
        }
    }
}
