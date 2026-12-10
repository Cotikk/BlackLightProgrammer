using System.IO;
using BlackLightProgrammer.Adapter.Sosen.Native;
using Xunit;

namespace BlackLightProgrammer.Adapter.Sosen.Tests.Native;

public sealed class SosenPayloadLocatorTests : IDisposable
{
    private readonly string _tempRoot;

    public SosenPayloadLocatorTests()
    {
        _tempRoot = Path.Combine(
            Path.GetTempPath(),
            "blp-sosen-locator-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void MissingRequiredDll_ReturnsActionableDiagnostics()
    {
        var emptyDir = Path.Combine(_tempRoot, "empty-payload");
        Directory.CreateDirectory(emptyDir);

        PayloadValidationResult result = SosenPayloadLocator.Validate(emptyDir);

        Assert.False(result.IsValid);
        Assert.Equal(Path.GetFullPath(emptyDir), result.NormalizedRoot);
        Assert.Contains("Programmer3.dll", result.MissingFiles);
        Assert.Contains("sqlite3mc.dll", result.MissingFiles);
        Assert.Contains("StdHv.dll", result.MissingFiles);
        Assert.Contains(@"Config\CfgFeig.ini", result.MissingFiles);
        Assert.Contains(@"Library\feusb.dll", result.MissingFiles);
        Assert.Contains(@"Library\CfgSerial.dll", result.MissingFiles);
        Assert.Contains(@"DllExport\DBase\DBase_N1.db", result.MissingFiles);

        var message = SosenPayloadLocator.FormatValidationError(result);
        Assert.Contains("Programmer3.dll", message);
        Assert.Contains("sqlite3mc.dll", message);
    }

    [Fact]
    public void UnicodePayloadPath_PreservesUtf16PathForInitW()
    {
        var unicodeDir = Path.Combine(_tempRoot, "Belgeler", "Örnek_Şube_İĞÜÇÖ");
        CreateMinimalStagedLayout(unicodeDir);

        PayloadValidationResult result = SosenPayloadLocator.Validate(unicodeDir);

        Assert.True(result.IsValid, SosenPayloadLocator.FormatValidationError(result));
        Assert.Empty(result.MissingFiles);
        Assert.Contains("Örnek_Şube_İĞÜÇÖ", result.NormalizedRoot, StringComparison.Ordinal);
        Assert.DoesNotContain("~1", result.NormalizedRoot, StringComparison.Ordinal);

        var (dbaseDir, configDir, libraryDir) = SosenPayloadLocator.GetInitDirectories(result.NormalizedRoot);
        Assert.EndsWith(@"DllExport\DBase\", dbaseDir, StringComparison.Ordinal);
        Assert.EndsWith(@"Config\", configDir, StringComparison.Ordinal);
        Assert.EndsWith(@"Library\", libraryDir, StringComparison.Ordinal);
        Assert.Contains("Örnek_Şube_İĞÜÇÖ", dbaseDir, StringComparison.Ordinal);
        Assert.Contains("Örnek_Şube_İĞÜÇÖ", configDir, StringComparison.Ordinal);
        Assert.Contains("Örnek_Şube_İĞÜÇÖ", libraryDir, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingCfgFeigIni_ReportsSpecificMissingConfigFile()
    {
        var partialDir = Path.Combine(_tempRoot, "missing-cfgfeig");
        CreateMinimalStagedLayout(partialDir);
        File.Delete(Path.Combine(partialDir, "Config", "CfgFeig.ini"));

        PayloadValidationResult result = SosenPayloadLocator.Validate(partialDir);

        Assert.False(result.IsValid);
        Assert.Equal(new[] { @"Config\CfgFeig.ini" }, result.MissingFiles);
    }

    [Fact]
    public void ResolveDefaultPayloadRoot_PrefersEnvironmentVariableAndSearchesParents()
    {
        string overridePath = Path.Combine(_tempRoot, "env-override") + Path.DirectorySeparatorChar;
        string resolvedOverride = SosenPayloadLocator.ResolveDefaultPayloadRoot(
            getEnvironmentVariable: name => name == SosenPayloadLocator.VendorRootEnvironmentVariable ? overridePath : null,
            baseDirectory: _tempRoot);

        Assert.Equal(Path.TrimEndingDirectorySeparator(overridePath), resolvedOverride);

        string fakeBaseDir = Path.Combine(_tempRoot, "repo", "src", "Adapter", "bin", "Debug");
        Directory.CreateDirectory(fakeBaseDir);
        string stagedRoot = Path.Combine(_tempRoot, "repo", "vendors", "sosen");
        CreateMinimalStagedLayout(stagedRoot);

        string resolvedParent = SosenPayloadLocator.ResolveDefaultPayloadRoot(
            getEnvironmentVariable: _ => null,
            baseDirectory: fakeBaseDir);

        Assert.Equal(stagedRoot, resolvedParent);
    }

    [Fact]
    public void Validate_EmptyPath_ReturnsAllMissingFilesWithoutThrowing()
    {
        PayloadValidationResult result = SosenPayloadLocator.Validate("   ");

        Assert.False(result.IsValid);
        Assert.Equal(string.Empty, result.NormalizedRoot);
        Assert.Contains("Programmer3.dll", result.MissingFiles);
    }

    private static void CreateMinimalStagedLayout(string root)
    {
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(root, "Config"));
        Directory.CreateDirectory(Path.Combine(root, "Library"));
        Directory.CreateDirectory(Path.Combine(root, "DllExport", "DBase"));

        File.WriteAllBytes(Path.Combine(root, "Programmer3.dll"), [0x4D, 0x5A]);
        File.WriteAllBytes(Path.Combine(root, "sqlite3mc.dll"), [0x4D, 0x5A]);
        File.WriteAllBytes(Path.Combine(root, "StdHv.dll"), [0x4D, 0x5A]);
        File.WriteAllBytes(Path.Combine(root, "StdLibCurl.dll"), [0x4D, 0x5A]);
        File.WriteAllBytes(Path.Combine(root, "Library", "feusb.dll"), [0x4D, 0x5A]);
        File.WriteAllText(Path.Combine(root, "Library", "CfgSerial.dll"), "[Serial]\nBaudrate=38400\n");
        File.WriteAllText(Path.Combine(root, "Config", "Config.ini"), "[Config]\nDBaseCount=1\n");
        File.WriteAllText(Path.Combine(root, "Config", "CfgFeig.ini"), "[Config]\nRfDefault=Off\n");
        File.WriteAllBytes(Path.Combine(root, "DllExport", "DBase", "DBase_N1.db"), [0x00]);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup of temp directory.
        }
    }
}
