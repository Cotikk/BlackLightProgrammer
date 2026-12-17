using System.Reflection;

namespace BlackLightProgrammer.Core.Services;

/// <summary>
/// Resolves the running application semantic version from assembly metadata without hardcoded constants.
/// </summary>
public static class AppVersionInfo
{
    public const string FallbackVersion = "0.1.0";

    public static string GetCurrentVersion(Assembly? assembly = null)
    {
        var targetAssembly = assembly ?? Assembly.GetEntryAssembly() ?? typeof(AppVersionInfo).Assembly;

        var infoVersion = targetAssembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        if (!string.IsNullOrWhiteSpace(infoVersion))
        {
            var plusIdx = infoVersion.IndexOf('+');
            var clean = (plusIdx >= 0 ? infoVersion[..plusIdx] : infoVersion).Trim().TrimStart('v', 'V');
            if (!string.IsNullOrWhiteSpace(clean))
            {
                return clean;
            }
        }

        var asmVer = targetAssembly.GetName().Version;
        if (asmVer is not null)
        {
            var patch = asmVer.Build >= 0 ? asmVer.Build : 0;
            return $"{asmVer.Major}.{asmVer.Minor}.{patch}";
        }

        return FallbackVersion;
    }

    public static string GetDisplayVersion(Assembly? assembly = null) =>
        $"v{GetCurrentVersion(assembly)}";
}
