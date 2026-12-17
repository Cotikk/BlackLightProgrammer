using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;
using Xunit;

namespace BlackLightProgrammer.Core.Tests.Services;

public sealed class UpdateServiceTests : IDisposable
{
    private readonly string _tempRoot;

    public UpdateServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "blp-update-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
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
            // Ignore transient cleanup failures in temp directory.
        }
    }

    [Fact]
    public void AppVersionInfo_GetDisplayVersion_ReturnsVersionFromDirectoryBuildProps()
    {
        var version = AppVersionInfo.GetCurrentVersion(typeof(AppVersionInfo).Assembly);
        var display = AppVersionInfo.GetDisplayVersion(typeof(AppVersionInfo).Assembly);

        Assert.True(SemanticVersion.TryParse(version, out _));
        Assert.Equal($"v{version}", display);
    }

    [Fact]
    public void SemanticVersion_ParsesAndOrdersCorrectly()
    {
        Assert.True(SemanticVersion.TryParse("v0.1.0", out var v010));
        Assert.True(SemanticVersion.TryParse("0.1.1+abcdef", out var v011));
        Assert.True(SemanticVersion.TryParse("v0.2.0", out var v020));
        Assert.True(SemanticVersion.TryParse("v1.0.0-alpha.1", out var v100Alpha1));
        Assert.True(SemanticVersion.TryParse("v1.0.0-beta", out var v100Beta));
        Assert.True(SemanticVersion.TryParse("v1.0.0", out var v100));

        Assert.True(v010 < v011);
        Assert.True(v011 < v020);
        Assert.True(v020 < v100Alpha1);
        Assert.True(v100Alpha1 < v100Beta);
        Assert.True(v100Beta < v100);
        Assert.Equal("0.1.1", v011.ToNormalizedString());
    }

    [Fact]
    public async Task CheckForUpdateAsync_SelectsAppDelta_WhenRuntimeAndVendorsMatch()
    {
        var installDir = Path.Combine(_tempRoot, "install-delta");
        Directory.CreateDirectory(installDir);

        var unchangedBytes = Encoding.UTF8.GetBytes("core-binary-v1");
        var localChangedBytes = Encoding.UTF8.GetBytes("app-binary-v1");
        var remoteChangedBytes = Encoding.UTF8.GetBytes("app-binary-v2");

        await File.WriteAllBytesAsync(Path.Combine(installDir, "BlackLightProgrammer.Core.dll"), unchangedBytes);
        await File.WriteAllBytesAsync(Path.Combine(installDir, "BlackLightProgrammer.App.dll"), localChangedBytes);

        var unchangedHash = UpdateService.ComputeFileSha256Hex(Path.Combine(installDir, "BlackLightProgrammer.Core.dll"));
        var localChangedHash = UpdateService.ComputeFileSha256Hex(Path.Combine(installDir, "BlackLightProgrammer.App.dll"));
        var remoteChangedHash = ComputeBytesSha256Hex(remoteChangedBytes);

        var localManifest = new UpdateManifest(
            SchemaVersion: 1,
            Version: "0.1.0",
            RuntimeFingerprint: "rt-same",
            VendorsFingerprint: "vnd-same",
            AppUpdateAssetName: "BlackLightProgrammer-v0.1.0-app-update.zip",
            FullAssetName: "BlackLightProgrammer-v0.1.0-win-x64-full.zip",
            AppFiles: new Dictionary<string, string>
            {
                ["BlackLightProgrammer.Core.dll"] = unchangedHash,
                ["BlackLightProgrammer.App.dll"] = localChangedHash
            });

        var remoteManifest = new UpdateManifest(
            SchemaVersion: 1,
            Version: "0.1.1",
            RuntimeFingerprint: "rt-same",
            VendorsFingerprint: "vnd-same",
            AppUpdateAssetName: "BlackLightProgrammer-v0.1.1-app-update.zip",
            FullAssetName: "BlackLightProgrammer-v0.1.1-win-x64-full.zip",
            AppFiles: new Dictionary<string, string>
            {
                ["BlackLightProgrammer.Core.dll"] = unchangedHash,
                ["BlackLightProgrammer.App.dll"] = remoteChangedHash
            });

        await File.WriteAllTextAsync(
            Path.Combine(installDir, UpdateService.ManifestFileName),
            JsonSerializer.Serialize(localManifest));

        var releaseJson = BuildReleaseJson("v0.1.1", remoteManifest, deltaSize: 123456, fullSize: 450000000);
        var handler = new StubHttpHandler(new Dictionary<string, (HttpStatusCode, byte[])>
        {
            ["https://api.github.com/repos/Cotikk/BlackLightProgrammer/releases/latest"] =
                (HttpStatusCode.OK, Encoding.UTF8.GetBytes(releaseJson)),
            ["https://example.invalid/update-manifest.json"] =
                (HttpStatusCode.OK, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(remoteManifest)))
        });

        using var http = new HttpClient(handler);
        using var service = new UpdateService(http);

        var result = await service.CheckForUpdateAsync("0.1.0", installDir);

        Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.Equal("0.1.1", result.LatestVersion);
        Assert.Equal(UpdatePackageKind.AppDelta, result.PackageKind);
        Assert.Equal("BlackLightProgrammer-v0.1.1-app-update.zip", result.AssetName);
        Assert.Equal(123456, result.DownloadSizeBytes);
        Assert.Equal(1, result.ChangedFileCount);
    }

    [Fact]
    public async Task CheckForUpdateAsync_SelectsFullPackage_WhenVendorFingerprintChanges()
    {
        var installDir = Path.Combine(_tempRoot, "install-full");
        Directory.CreateDirectory(installDir);

        var localManifest = new UpdateManifest(
            SchemaVersion: 1,
            Version: "0.1.0",
            RuntimeFingerprint: "rt-same",
            VendorsFingerprint: "vnd-old",
            AppUpdateAssetName: "BlackLightProgrammer-v0.1.0-app-update.zip",
            FullAssetName: "BlackLightProgrammer-v0.1.0-win-x64-full.zip",
            AppFiles: new Dictionary<string, string>());

        var remoteManifest = new UpdateManifest(
            SchemaVersion: 1,
            Version: "0.2.0",
            RuntimeFingerprint: "rt-same",
            VendorsFingerprint: "vnd-new",
            AppUpdateAssetName: "BlackLightProgrammer-v0.2.0-app-update.zip",
            FullAssetName: "BlackLightProgrammer-v0.2.0-win-x64-full.zip",
            AppFiles: new Dictionary<string, string>());

        await File.WriteAllTextAsync(
            Path.Combine(installDir, UpdateService.ManifestFileName),
            JsonSerializer.Serialize(localManifest));

        var releaseJson = BuildReleaseJson("v0.2.0", remoteManifest, deltaSize: 100000, fullSize: 500000000);
        var handler = new StubHttpHandler(new Dictionary<string, (HttpStatusCode, byte[])>
        {
            ["https://api.github.com/repos/Cotikk/BlackLightProgrammer/releases/latest"] =
                (HttpStatusCode.OK, Encoding.UTF8.GetBytes(releaseJson)),
            ["https://example.invalid/update-manifest.json"] =
                (HttpStatusCode.OK, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(remoteManifest)))
        });

        using var http = new HttpClient(handler);
        using var service = new UpdateService(http);

        var result = await service.CheckForUpdateAsync("0.1.0", installDir);

        Assert.Equal(UpdateCheckStatus.UpdateAvailable, result.Status);
        Assert.Equal(UpdatePackageKind.FullPackage, result.PackageKind);
        Assert.Equal("BlackLightProgrammer-v0.2.0-win-x64-full.zip", result.AssetName);
    }

    [Fact]
    public async Task CheckForUpdateAsync_HandlesUpToDateAndNotFound()
    {
        var installDir = Path.Combine(_tempRoot, "install-uptodate");
        Directory.CreateDirectory(installDir);

        var upToDateJson = JsonSerializer.Serialize(new
        {
            tag_name = "v0.1.0",
            name = "BlackLightProgrammer v0.1.0",
            body = "Initial release",
            html_url = "https://github.com/Cotikk/BlackLightProgrammer/releases/tag/v0.1.0",
            assets = Array.Empty<object>()
        });

        using var upToDateHttp = new HttpClient(new StubHttpHandler(new Dictionary<string, (HttpStatusCode, byte[])>
        {
            ["https://api.github.com/repos/Cotikk/BlackLightProgrammer/releases/latest"] =
                (HttpStatusCode.OK, Encoding.UTF8.GetBytes(upToDateJson))
        }));
        using var upToDateService = new UpdateService(upToDateHttp);
        var upToDateResult = await upToDateService.CheckForUpdateAsync("0.1.0", installDir);
        Assert.Equal(UpdateCheckStatus.UpToDate, upToDateResult.Status);

        using var notFoundHttp = new HttpClient(new StubHttpHandler(new Dictionary<string, (HttpStatusCode, byte[])>
        {
            ["https://api.github.com/repos/Cotikk/BlackLightProgrammer/releases/latest"] =
                (HttpStatusCode.NotFound, Encoding.UTF8.GetBytes("{}"))
        }));
        using var notFoundService = new UpdateService(notFoundHttp);
        var notFoundResult = await notFoundService.CheckForUpdateAsync("0.1.0", installDir);
        Assert.Equal(UpdateCheckStatus.NoReleasesFound, notFoundResult.Status);
    }

    [Fact]
    public async Task DownloadAndPrepareUpdateAsync_StagesOnlyChangedFiles_AndVerifiesIntegrity()
    {
        var installDir = Path.Combine(_tempRoot, "install-prepare");
        Directory.CreateDirectory(Path.Combine(installDir, "adapters"));

        var unchangedBytes = Encoding.UTF8.GetBytes("same-dll-content");
        var oldAppBytes = Encoding.UTF8.GetBytes("old-app-content");
        var newAppBytes = Encoding.UTF8.GetBytes("new-app-content");

        await File.WriteAllBytesAsync(Path.Combine(installDir, "BlackLightProgrammer.Core.dll"), unchangedBytes);
        await File.WriteAllBytesAsync(Path.Combine(installDir, "adapters", "BlackLightProgrammer.Adapter.Sosen.dll"), oldAppBytes);

        var remoteManifest = new UpdateManifest(
            SchemaVersion: 1,
            Version: "9.9.1",
            RuntimeFingerprint: "rt-1",
            VendorsFingerprint: "vnd-1",
            AppUpdateAssetName: "BlackLightProgrammer-v9.9.1-app-update.zip",
            FullAssetName: "BlackLightProgrammer-v9.9.1-win-x64-full.zip",
            AppFiles: new Dictionary<string, string>
            {
                ["BlackLightProgrammer.Core.dll"] = ComputeBytesSha256Hex(unchangedBytes),
                ["adapters/BlackLightProgrammer.Adapter.Sosen.dll"] = ComputeBytesSha256Hex(newAppBytes)
            });

        var goodZip = CreateZipBytes(new Dictionary<string, byte[]>
        {
            ["BlackLightProgrammer.Core.dll"] = unchangedBytes,
            ["adapters/BlackLightProgrammer.Adapter.Sosen.dll"] = newAppBytes,
            ["update-manifest.json"] = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(remoteManifest))
        });

        using var goodHttp = new HttpClient(new StubHttpHandler(new Dictionary<string, (HttpStatusCode, byte[])>
        {
            ["https://example.invalid/delta.zip"] = (HttpStatusCode.OK, goodZip)
        }));
        using var service = new UpdateService(goodHttp);

        var update = new UpdateCheckResult(
            UpdateCheckStatus.UpdateAvailable,
            CurrentVersion: "0.1.0",
            LatestVersion: "9.9.1",
            PackageKind: UpdatePackageKind.AppDelta,
            DownloadUrl: "https://example.invalid/delta.zip",
            AssetName: remoteManifest.AppUpdateAssetName,
            DownloadSizeBytes: goodZip.Length,
            ChangedFileCount: 1,
            RemoteManifest: remoteManifest);

        var prepared = await service.DownloadAndPrepareUpdateAsync(update, installDir);

        // Only changed adapter DLL + update-manifest.json should be staged; unchanged Core.dll is skipped.
        Assert.Equal(2, prepared.FilesToUpdateCount);
        Assert.False(File.Exists(Path.Combine(prepared.StagingDirectory, "BlackLightProgrammer.Core.dll")));
        Assert.True(File.Exists(Path.Combine(prepared.StagingDirectory, "adapters", "BlackLightProgrammer.Adapter.Sosen.dll")));
        Assert.True(File.Exists(Path.Combine(prepared.StagingDirectory, "update-manifest.json")));
        Assert.True(File.Exists(prepared.UpdaterScriptPath));

        // Tampered file fails SHA-256 verification.
        var tamperedZip = CreateZipBytes(new Dictionary<string, byte[]>
        {
            ["adapters/BlackLightProgrammer.Adapter.Sosen.dll"] = Encoding.UTF8.GetBytes("tampered!"),
            ["update-manifest.json"] = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(remoteManifest))
        });
        using var tamperedHttp = new HttpClient(new StubHttpHandler(new Dictionary<string, (HttpStatusCode, byte[])>
        {
            ["https://example.invalid/tampered.zip"] = (HttpStatusCode.OK, tamperedZip)
        }));
        using var tamperedService = new UpdateService(tamperedHttp);
        await Assert.ThrowsAsync<InvalidDataException>(() => tamperedService.DownloadAndPrepareUpdateAsync(
            update with { DownloadUrl = "https://example.invalid/tampered.zip" },
            installDir));

        // Path traversal ZIP entry is rejected.
        var traversalZip = CreateZipBytes(new Dictionary<string, byte[]>
        {
            ["../evil.txt"] = Encoding.UTF8.GetBytes("nope")
        });
        using var traversalHttp = new HttpClient(new StubHttpHandler(new Dictionary<string, (HttpStatusCode, byte[])>
        {
            ["https://example.invalid/traversal.zip"] = (HttpStatusCode.OK, traversalZip)
        }));
        using var traversalService = new UpdateService(traversalHttp);
        await Assert.ThrowsAsync<InvalidDataException>(() => traversalService.DownloadAndPrepareUpdateAsync(
            update with { DownloadUrl = "https://example.invalid/traversal.zip", RemoteManifest = null },
            installDir));
    }

    [Fact]
    public async Task LaunchUpdaterScript_WithTrailingBackslashAndSpaces_AppliesFilesAndCleansUp()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var installDir = Path.Combine(_tempRoot, "Install With Spaces");
        Directory.CreateDirectory(Path.Combine(installDir, "adapters"));

        var oldAppBytes = Encoding.UTF8.GetBytes("old-app-payload");
        var newAppBytes = Encoding.UTF8.GetBytes("updated-app-payload-v012");
        await File.WriteAllBytesAsync(Path.Combine(installDir, "BlackLightProgrammer.App.dll"), oldAppBytes);

        var uniqueVersion = "9.9.2-" + Guid.NewGuid().ToString("N")[..6];
        var remoteManifest = new UpdateManifest(
            SchemaVersion: 1,
            Version: uniqueVersion,
            RuntimeFingerprint: "rt-1",
            VendorsFingerprint: "vnd-1",
            AppUpdateAssetName: $"BlackLightProgrammer-v{uniqueVersion}-app-update.zip",
            FullAssetName: $"BlackLightProgrammer-v{uniqueVersion}-win-x64-full.zip",
            AppFiles: new Dictionary<string, string>
            {
                ["BlackLightProgrammer.App.dll"] = ComputeBytesSha256Hex(newAppBytes)
            });

        var manifestBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(remoteManifest));
        var deltaZip = CreateZipBytes(new Dictionary<string, byte[]>
        {
            ["BlackLightProgrammer.App.dll"] = newAppBytes,
            ["update-manifest.json"] = manifestBytes
        });

        using var http = new HttpClient(new StubHttpHandler(new Dictionary<string, (HttpStatusCode, byte[])>
        {
            ["https://example.invalid/delta-v2.zip"] = (HttpStatusCode.OK, deltaZip)
        }));
        using var service = new UpdateService(http);

        var update = new UpdateCheckResult(
            UpdateCheckStatus.UpdateAvailable,
            CurrentVersion: "0.1.0",
            LatestVersion: uniqueVersion,
            PackageKind: UpdatePackageKind.AppDelta,
            DownloadUrl: "https://example.invalid/delta-v2.zip",
            AssetName: remoteManifest.AppUpdateAssetName,
            DownloadSizeBytes: deltaZip.Length,
            ChangedFileCount: 1,
            RemoteManifest: remoteManifest);

        // Pass trailing backslash like AppContext.BaseDirectory does.
        var prepared = await service.DownloadAndPrepareUpdateAsync(
            update,
            installDir + Path.DirectorySeparatorChar);

        Assert.False(prepared.TargetDirectory.EndsWith(Path.DirectorySeparatorChar));
        Assert.False(prepared.TargetDirectory.EndsWith(Path.AltDirectorySeparatorChar));

        var updatedDllPath = Path.Combine(installDir, "BlackLightProgrammer.App.dll");
        var updatedManifestPath = Path.Combine(installDir, "update-manifest.json");
        var updateWorkRoot = Path.GetDirectoryName(prepared.UpdaterScriptPath)!;

        try
        {
            UpdateService.LaunchUpdaterScript(
                prepared,
                currentProcessId: 99999999,
                relaunchExecutablePath: Path.Combine(installDir, "nonexistent-relaunch.exe"));

            var deadline = DateTime.UtcNow.AddSeconds(12);
            while (DateTime.UtcNow < deadline)
            {
                if (File.Exists(updatedManifestPath) &&
                    !Directory.Exists(prepared.StagingDirectory))
                {
                    var currentBytes = await File.ReadAllBytesAsync(updatedDllPath);
                    if (currentBytes.AsSpan().SequenceEqual(newAppBytes))
                    {
                        break;
                    }
                }

                await Task.Delay(150);
            }

            Assert.True(File.Exists(updatedManifestPath), "update-manifest.json was not copied by updater script.");
            Assert.Equal(newAppBytes, await File.ReadAllBytesAsync(updatedDllPath));
            Assert.False(Directory.Exists(prepared.StagingDirectory), "Updater staging directory was not cleaned up.");
        }
        finally
        {
            try
            {
                if (Directory.Exists(updateWorkRoot))
                {
                    Directory.Delete(updateWorkRoot, recursive: true);
                }
            }
            catch
            {
                // Ignore cleanup races.
            }
        }
    }

    private static string BuildReleaseJson(string tag, UpdateManifest manifest, long deltaSize, long fullSize) =>
        JsonSerializer.Serialize(new
        {
            tag_name = tag,
            name = $"BlackLightProgrammer {tag}",
            body = "Release patch notes",
            html_url = $"https://github.com/Cotikk/BlackLightProgrammer/releases/tag/{tag}",
            assets = new object[]
            {
                new
                {
                    name = UpdateService.ManifestFileName,
                    browser_download_url = "https://example.invalid/update-manifest.json",
                    size = 512L
                },
                new
                {
                    name = manifest.AppUpdateAssetName,
                    browser_download_url = "https://example.invalid/delta.zip",
                    size = deltaSize
                },
                new
                {
                    name = manifest.FullAssetName,
                    browser_download_url = "https://example.invalid/full.zip",
                    size = fullSize
                }
            }
        });

    private static byte[] CreateZipBytes(IReadOnlyDictionary<string, byte[]> entries)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = archive.CreateEntry(name);
                using var stream = entry.Open();
                stream.Write(content, 0, content.Length);
            }
        }

        return ms.ToArray();
    }

    private static string ComputeBytesSha256Hex(byte[] bytes)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private sealed class StubHttpHandler(IReadOnlyDictionary<string, (HttpStatusCode Status, byte[] Body)> responses)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri?.ToString() ?? string.Empty;
            if (!responses.TryGetValue(url, out var item))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            var resp = new HttpResponseMessage(item.Status)
            {
                Content = new ByteArrayContent(item.Body)
            };
            resp.Content.Headers.ContentLength = item.Body.Length;
            return Task.FromResult(resp);
        }
    }
}
