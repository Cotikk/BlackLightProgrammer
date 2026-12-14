using System.IO;
using Xunit;

namespace BlackLightProgrammer.Adapter.T4TP.Tests;

public class T4tpPayloadLocatorTests
{
    [Fact]
    public void Resolve_WithStagedPayload_LocatesAllRequiredT4tpFiles()
    {
        var paths = T4tpPayloadLocator.Resolve();

        Assert.True(Directory.Exists(paths.RootDir));
        Assert.True(Directory.Exists(paths.ProgDir));
        Assert.True(Directory.Exists(paths.OnPremDir));
        Assert.True(Directory.Exists(paths.FeaDir));
        Assert.True(Directory.Exists(paths.XmlDir));
        Assert.True(File.Exists(paths.DatabasePath));
        Assert.True(File.Exists(paths.ProgrammingApiPath));
        Assert.True(File.Exists(paths.T4tApiDllPath));
        Assert.True(File.Exists(paths.DdStoreApiDllPath));
        Assert.True(File.Exists(paths.PythonExePath));
        Assert.True(File.Exists(paths.Ddf2FfScriptPath));
    }

    [Fact]
    public void Resolve_WithMissingProgrammingApi_ThrowsDetailedDiagnostics()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"blp-t4tp-loc-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var ex = Assert.Throws<FileNotFoundException>(() => T4tpPayloadLocator.Resolve(tempRoot));
            Assert.Contains("prog\\ProgrammingAPI.dll", ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("onprem\\data\\ddstoredatabase.db", ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("onprem\\t4tapi\\t4tapi.dll", ex.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }
}
