using System.IO;
using System.Reflection;
using System.Runtime.Loader;

namespace BlackLightProgrammer.Adapter.T4TP.OnPrem;

internal static class T4tpAssemblyRunner
{
    public static int? RunIfRequested(string[] args)
    {
        if (args.Length < 2 || !string.Equals(args[0], "--run-assembly", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var assemblyPath = Path.GetFullPath(args[1]);
        if (!File.Exists(assemblyPath))
        {
            Console.Error.WriteLine($"Assembly not found: '{assemblyPath}'");
            return 1;
        }

        var asmDir = Path.GetDirectoryName(assemblyPath)!;
        Directory.SetCurrentDirectory(asmDir);
        AppDomain.CurrentDomain.SetData("APP_CONTEXT_BASE_DIRECTORY", asmDir);

        // SwaggerCommon reads <EntryAssemblyName>.xml from AppContext.BaseDirectory.
        var entryAsmName = Assembly.GetEntryAssembly()?.GetName().Name;
        if (!string.IsNullOrWhiteSpace(entryAsmName))
        {
            var expectedXmlPath = Path.Combine(asmDir, entryAsmName + ".xml");
            if (!File.Exists(expectedXmlPath))
            {
                var sourceXmlPath = Path.ChangeExtension(assemblyPath, ".xml");
                if (File.Exists(sourceXmlPath))
                {
                    File.Copy(sourceXmlPath, expectedXmlPath, overwrite: false);
                }
                else
                {
                    File.WriteAllText(expectedXmlPath, "<?xml version=\"1.0\"?><doc><members/></doc>");
                }
            }
        }

        var innerArgs = args.Skip(2).ToArray();
        var alc = new HostedAssemblyLoadContext(assemblyPath, asmDir);
        var assembly = alc.LoadFromAssemblyPath(assemblyPath);
        var entryPoint = assembly.EntryPoint
            ?? throw new InvalidOperationException($"Assembly '{assemblyPath}' does not define an entry point.");

        using var contextualScope = alc.EnterContextualReflection();
        AssemblyLoadContext.Default.Resolving += (_, name) => alc.ResolveForDefaultContext(name, assembly);

        var parameters = entryPoint.GetParameters();
        object?[] invokeArgs = parameters.Length == 0
            ? Array.Empty<object?>()
            : new object?[] { innerArgs };

        var result = entryPoint.Invoke(null, invokeArgs);
        return result switch
        {
            int code => code,
            Task<int> taskInt => taskInt.GetAwaiter().GetResult(),
            Task task => CompleteTask(task),
            _ => 0
        };
    }

    private static int CompleteTask(Task task)
    {
        task.GetAwaiter().GetResult();
        return 0;
    }

    private sealed class HostedAssemblyLoadContext : AssemblyLoadContext
    {
        [ThreadStatic]
        private static bool _probingDefault;

        private readonly AssemblyDependencyResolver _resolver;
        private readonly string _asmDir;

        public HostedAssemblyLoadContext(string mainAssemblyPath, string asmDir)
            : base(name: $"T4tpHosted:{Path.GetFileNameWithoutExtension(mainAssemblyPath)}", isCollectible: false)
        {
            _resolver = new AssemblyDependencyResolver(mainAssemblyPath);
            _asmDir = asmDir;
        }

        public Assembly? ResolveForDefaultContext(AssemblyName assemblyName, Assembly mainAssembly)
        {
            if (_probingDefault)
            {
                return null;
            }

            if (string.Equals(assemblyName.Name, mainAssembly.GetName().Name, StringComparison.OrdinalIgnoreCase))
            {
                return mainAssembly;
            }

            return Load(assemblyName);
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (!_probingDefault)
            {
                try
                {
                    _probingDefault = true;
                    if (Default.LoadFromAssemblyName(assemblyName) is not null)
                    {
                        return null;
                    }
                }
                catch
                {
                    // Not in host framework / Default ALC; resolve from hosted app directory below.
                }
                finally
                {
                    _probingDefault = false;
                }
            }

            var resolved = _resolver.ResolveAssemblyToPath(assemblyName);
            if (!string.IsNullOrWhiteSpace(resolved) && File.Exists(resolved))
            {
                return LoadFromAssemblyPath(resolved);
            }

            var simpleName = assemblyName.Name ?? string.Empty;
            var localCandidate = Path.Combine(_asmDir, simpleName + ".dll");
            if (File.Exists(localCandidate))
            {
                return LoadFromAssemblyPath(localCandidate);
            }

            return null;
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            var resolved = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            return !string.IsNullOrWhiteSpace(resolved) && File.Exists(resolved)
                ? LoadUnmanagedDllFromPath(resolved)
                : IntPtr.Zero;
        }
    }
}
