using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BlackLightProgrammer.Setup.Localization;
using BlackLightProgrammer.Setup.Services;
using BlackLightProgrammer.Setup.ViewModels;
using BlackLightProgrammer.Setup.Views;
using Xunit;

namespace BlackLightProgrammer.Setup.Tests;

public sealed class SetupEngineTests : IDisposable
{
    private readonly string _tempRoot;

    public SetupEngineTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "blp-setup-tests-" + Guid.NewGuid().ToString("N"));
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
            // Ignore transient cleanup failure in temp root.
        }
    }

    [Fact]
    public void SfxPayloadService_AppendInspectExtractAndStubExtraction_RoundTripsCleanly()
    {
        var stubPath = Path.Combine(_tempRoot, "stub.exe");
        var zipPath = Path.Combine(_tempRoot, "payload.zip");
        var sfxPath = Path.Combine(_tempRoot, "BlackLightProgrammer-Setup.exe");
        var extractedStubPath = Path.Combine(_tempRoot, "Uninstall.exe");
        var extractDir = Path.Combine(_tempRoot, "out");

        var stubBytes = Encoding.ASCII.GetBytes("MZ-FAKE-PE-STUB-HEADER-0123456789ABCDEF");
        File.WriteAllBytes(stubPath, stubBytes);

        CreateSampleZip(zipPath, new Dictionary<string, string>
        {
            ["BlackLightProgrammer.App.exe"] = "fake-app-binary",
            ["adapters/BlackLightProgrammer.Adapter.Sosen.exe"] = "fake-sosen-binary",
            ["update-manifest.json"] = "{\"version\":\"0.1.0\"}"
        });

        Assert.False(SfxPayloadService.TryInspectOverlay(stubPath, out _));

        SfxPayloadService.AppendOverlay(stubPath, zipPath, sfxPath);

        Assert.True(SfxPayloadService.TryInspectOverlay(sfxPath, out var overlay));
        Assert.NotNull(overlay);
        Assert.Equal(stubBytes.Length, overlay!.PayloadOffset);
        Assert.Equal(new FileInfo(zipPath).Length, overlay.PayloadLength);

        using (var archive = SfxPayloadService.OpenEmbeddedZipArchive(sfxPath, overlay))
        {
            SfxPayloadService.ExtractZipArchiveSafely(archive, extractDir, progress: null, CancellationToken.None);
        }

        Assert.Equal("fake-app-binary", File.ReadAllText(Path.Combine(extractDir, "BlackLightProgrammer.App.exe")));
        Assert.Equal("fake-sosen-binary", File.ReadAllText(Path.Combine(extractDir, "adapters", "BlackLightProgrammer.Adapter.Sosen.exe")));

        SfxPayloadService.ExtractStubExecutable(sfxPath, extractedStubPath);
        Assert.False(SfxPayloadService.TryInspectOverlay(extractedStubPath, out _));
        Assert.Equal(stubBytes, File.ReadAllBytes(extractedStubPath));
    }

    [Fact]
    public void SfxPayloadService_RejectsCorruptTrailerAndZipPathTraversal()
    {
        var corruptPath = Path.Combine(_tempRoot, "corrupt.exe");
        var bytes = new byte[128];
        Encoding.ASCII.GetBytes("WRONGMAG").CopyTo(bytes, bytes.Length - SfxPayloadService.TrailerSizeBytes);
        File.WriteAllBytes(corruptPath, bytes);
        Assert.False(SfxPayloadService.TryInspectOverlay(corruptPath, out _));

        var badZipPath = Path.Combine(_tempRoot, "traversal.zip");
        CreateSampleZip(badZipPath, new Dictionary<string, string>
        {
            ["../evil.txt"] = "should-fail"
        });

        var targetDir = Path.Combine(_tempRoot, "safe-target");
        using var zipFs = File.OpenRead(badZipPath);
        using var archive = new ZipArchive(zipFs, ZipArchiveMode.Read);
        Assert.Throws<InvalidDataException>(() =>
            SfxPayloadService.ExtractZipArchiveSafely(archive, targetDir, progress: null, CancellationToken.None));
    }

    [Fact]
    public async Task InstallEngine_InstallsFromSfxOverlay_CreatesLightweightUninstaller_AndUninstallsPreservingUserData()
    {
        var stubPath = Path.Combine(_tempRoot, "stub.exe");
        var zipPath = Path.Combine(_tempRoot, "payload.zip");
        var sfxPath = Path.Combine(_tempRoot, "BlackLightProgrammer-v0.1.0-Setup.exe");
        var installDir = Path.Combine(_tempRoot, "ProgramFiles", "BlackLightProgrammer");
        var userDataDir = Path.Combine(_tempRoot, "UserData");
        var userSettingsFile = Path.Combine(userDataDir, "app-settings.json");

        Directory.CreateDirectory(userDataDir);
        File.WriteAllText(userSettingsFile, "{\"autoCheckUpdatesOnStartup\":true}");

        var stubBytes = new byte[512];
        Encoding.ASCII.GetBytes("MZ-STUB").CopyTo(stubBytes, 0);
        File.WriteAllBytes(stubPath, stubBytes);

        CreateSampleZip(zipPath, new Dictionary<string, string>
        {
            ["BlackLightProgrammer.App.exe"] = "app-v0.1.0",
            ["adapters/BlackLightProgrammer.Adapter.T4TP.exe"] = "t4tp-v0.1.0",
            ["update-manifest.json"] = "{\"schemaVersion\":1,\"version\":\"0.1.0\"}"
        });

        SfxPayloadService.AppendOverlay(stubPath, zipPath, sfxPath);
        Assert.True(SfxPayloadService.TryInspectOverlay(sfxPath, out var overlay));

        var fakeWin = new FakeWindowsIntegration(_tempRoot);
        var engine = new InstallEngine(fakeWin, userDataDir);
        var strings = new SetupStrings(isTurkish: true);

        var result = await engine.InstallAsync(
            currentExecutablePath: sfxPath,
            embeddedOverlay: overlay,
            downloadedZipPath: null,
            options: new InstallOptions(installDir, createDesktopShortcut: true, createStartMenuShortcut: true),
            strings: strings);

        Assert.Equal("0.1.0", result.InstalledVersion);
        Assert.True(File.Exists(Path.Combine(installDir, "BlackLightProgrammer.App.exe")));
        Assert.True(File.Exists(Path.Combine(installDir, "Uninstall.exe")));
        Assert.Equal(stubBytes.Length, new FileInfo(Path.Combine(installDir, "Uninstall.exe")).Length);
        Assert.True(fakeWin.DesktopShortcutCreated);
        Assert.True(fakeWin.StartMenuShortcutCreated);
        Assert.Equal(installDir, fakeWin.RegistryInstallLocation);

        var detected = engine.DetectExistingInstallation(installDir);
        Assert.True(detected.IsInstalled);
        Assert.Equal("0.1.0", detected.InstalledVersion);

        // Uninstall keeping user data
        await engine.UninstallAsync(
            installDir,
            removeUserData: false,
            runningExePath: null,
            strings: strings);

        Assert.False(File.Exists(Path.Combine(installDir, "BlackLightProgrammer.App.exe")));
        Assert.False(fakeWin.DesktopShortcutCreated);
        Assert.False(fakeWin.StartMenuShortcutCreated);
        Assert.Null(fakeWin.RegistryInstallLocation);
        Assert.True(File.Exists(userSettingsFile));
    }

    [Fact]
    public void SetupStrings_SwitchesBetweenTurkishAndEnglish()
    {
        var strings = new SetupStrings(isTurkish: true);
        var changedCount = 0;
        strings.PropertyChanged += (_, _) => changedCount++;

        Assert.Equal("Kur", strings.InstallButtonText);
        Assert.Equal("Çevrimdışı Kurulum", strings.OfflineBadgeText);
        Assert.Equal("158,0 GB", strings.FormatBytes(158L * 1024L * 1024L * 1024L));
        Assert.Equal("206,9 MB", strings.FormatBytes(216_974_760L));
        Assert.Equal("512,0 KB", strings.FormatBytes(512L * 1024L));

        strings.ToggleLanguage();

        Assert.False(strings.IsTurkish);
        Assert.Equal("Install", strings.InstallButtonText);
        Assert.Equal("Offline Installer", strings.OfflineBadgeText);
        Assert.Equal("158.0 GB", strings.FormatBytes(158L * 1024L * 1024L * 1024L));
        Assert.Equal("206.9 MB", strings.FormatBytes(216_974_760L));
        Assert.Equal("512.0 KB", strings.FormatBytes(512L * 1024L));
        Assert.Equal(1, changedCount);
    }

    [Fact]
    public void OnlineReleaseClient_ParsesLatestReleaseJson_AndSelectsFullZipAsset()
    {
        var json = """
        {
          "tag_name": "v0.1.0",
          "body": "İlk sürüm notları",
          "assets": [
            {
              "name": "BlackLightProgrammer-v0.1.0-app-update.zip",
              "browser_download_url": "https://example.invalid/app-update.zip",
              "size": 750000
            },
            {
              "name": "BlackLightProgrammer-v0.1.0-win-x64-full.zip",
              "browser_download_url": "https://example.invalid/full.zip",
              "size": 216900000
            }
          ]
        }
        """;

        var strings = new SetupStrings(isTurkish: false);
        var info = OnlineReleaseClient.ParseLatestReleaseJson(json, strings);

        Assert.Equal("0.1.0", info.Version);
        Assert.Equal("v0.1.0", info.TagName);
        Assert.Equal("BlackLightProgrammer-v0.1.0-win-x64-full.zip", info.AssetName);
        Assert.Equal("https://example.invalid/full.zip", info.DownloadUrl);
        Assert.Equal(216900000L, info.SizeBytes);
    }

    [Fact]
    public void SetupViewModel_ConstructsCleanly_InOfflineOnlineAndUninstallModes()
    {
        var stubPath = Path.Combine(_tempRoot, "WebSetup.exe");
        var zipPath = Path.Combine(_tempRoot, "payload.zip");
        var sfxPath = Path.Combine(_tempRoot, "OfflineSetup.exe");

        var stubBytes = Encoding.ASCII.GetBytes("MZ-STUB-TEST");
        File.WriteAllBytes(stubPath, stubBytes);
        CreateSampleZip(zipPath, new Dictionary<string, string> { ["BlackLightProgrammer.App.exe"] = "bin" });
        SfxPayloadService.AppendOverlay(stubPath, zipPath, sfxPath);

        var fakeWin = new FakeWindowsIntegration(_tempRoot);
        var engine = new InstallEngine(fakeWin, _tempRoot);
        var releaseClient = new OnlineReleaseClient();

        // Online Web-Setup mode
        var onlineVm = new SetupViewModel(stubPath, engine, releaseClient, new SetupStrings(isTurkish: true), startInUninstallMode: false, cliInstallDir: _tempRoot);
        Assert.False(onlineVm.IsOfflineMode);
        Assert.True(onlineVm.IsWelcomePage);
        Assert.NotNull(onlineVm.InstallCommand);
        Assert.NotNull(onlineVm.SwitchToUninstallCommand);

        // Offline SFX mode
        var offlineVm = new SetupViewModel(sfxPath, engine, releaseClient, new SetupStrings(isTurkish: false), startInUninstallMode: false, cliInstallDir: _tempRoot);
        Assert.True(offlineVm.IsOfflineMode);
        Assert.True(offlineVm.IsWelcomePage);
        Assert.True(offlineVm.InstallCommand.CanExecute(null));

        // Uninstall mode
        var uninstallVm = new SetupViewModel(stubPath, engine, releaseClient, new SetupStrings(isTurkish: true), startInUninstallMode: true, cliInstallDir: _tempRoot);
        Assert.True(uninstallVm.IsUninstallConfirmPage);

        // Live property & language toggle work without exceptions
        offlineVm.ToggleLanguageCommand.Execute(null);
        offlineVm.InstallDirectory = Path.Combine(_tempRoot, "CustomTarget");
    }

    [Fact]
    public void SetupWindow_ConstructsCleanly_WithoutXamlResourceErrors()
    {
        Exception? threadEx = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (System.Windows.Application.Current == null)
                {
                    var app = new BlackLightProgrammer.Setup.App();
                    app.ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
                    app.InitializeComponent();
                }

                var stubPath = Path.Combine(_tempRoot, "WindowTestSetup.exe");
                File.WriteAllBytes(stubPath, Encoding.ASCII.GetBytes("MZ-STUB"));

                var fakeWin = new FakeWindowsIntegration(_tempRoot);
                var engine = new InstallEngine(fakeWin, _tempRoot);
                var releaseClient = new OnlineReleaseClient();
                var vm = new SetupViewModel(stubPath, engine, releaseClient, new SetupStrings(isTurkish: true), startInUninstallMode: false, cliInstallDir: _tempRoot);

                var window = new SetupWindow(vm);
                Assert.NotNull(window.Title);
                window.Close();
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (threadEx != null)
        {
            ExceptionDispatchInfo.Capture(threadEx).Throw();
        }
    }

    [Fact]
    public async Task OnlineReleaseClient_UsesParallelRangeDownload_WhenServerSupportsRanges()
    {
        // 9 MB payload exercises 3 parallel 4 MB chunks (>= 8 MB ParallelDownloadThresholdBytes).
        var payload = new byte[9 * 1024 * 1024 + 123];
        for (var i = 0; i < payload.Length; i++)
        {
            payload[i] = (byte)((i * 31 + 7) & 0xFF);
        }

        var handler = new RangeStubHttpHandler(payload, supportsRanges: true);
        using var http = new HttpClient(handler);
        using var client = new OnlineReleaseClient(http);

        var destZip = Path.Combine(_tempRoot, "parallel.zip");
        var progressReports = new ConcurrentQueue<DownloadProgress>();
        var syncProgress = new SynchronousProgress<DownloadProgress>(p => progressReports.Enqueue(p));

        await client.DownloadPackageAsync(
            "https://example.invalid/full.zip",
            destZip,
            "0.1.0",
            payload.Length,
            syncProgress);

        Assert.Equal(payload, File.ReadAllBytes(destZip));
        Assert.Equal(1, handler.HeadRequestCount);
        Assert.Equal(3, handler.RangeGetCount);
        Assert.Equal(0, handler.FullGetCount);
        Assert.Contains(progressReports, p => p.Percentage == 100 && p.BytesReceived == payload.Length && p.BytesPerSecond > 0);
    }

    [Fact]
    public async Task OnlineReleaseClient_FallsBackToSingleStream_WhenRangesUnsupported()
    {
        var payload = new byte[512 * 1024];
        for (var i = 0; i < payload.Length; i++)
        {
            payload[i] = (byte)(i & 0xFF);
        }

        var handler = new RangeStubHttpHandler(payload, supportsRanges: false);
        using var http = new HttpClient(handler);
        using var client = new OnlineReleaseClient(http);

        var destZip = Path.Combine(_tempRoot, "single.zip");
        var progressReports = new ConcurrentQueue<DownloadProgress>();
        var syncProgress = new SynchronousProgress<DownloadProgress>(p => progressReports.Enqueue(p));

        await client.DownloadPackageAsync(
            "https://example.invalid/full.zip",
            destZip,
            "0.1.0",
            payload.Length,
            syncProgress);

        Assert.Equal(payload, File.ReadAllBytes(destZip));
        Assert.Equal(1, handler.HeadRequestCount);
        Assert.Equal(0, handler.RangeGetCount);
        Assert.Equal(1, handler.FullGetCount);
        Assert.Contains(progressReports, p => p.Percentage == 100 && p.BytesReceived == payload.Length);
    }

    private sealed class SynchronousProgress<T>(Action<T> callback) : IProgress<T>
    {
        public void Report(T value) => callback(value);
    }

    private sealed class RangeStubHttpHandler : HttpMessageHandler
    {
        private readonly byte[] _payload;
        private readonly bool _supportsRanges;
        private int _headCount;
        private int _rangeGetCount;
        private int _fullGetCount;

        public RangeStubHttpHandler(byte[] payload, bool supportsRanges)
        {
            _payload = payload;
            _supportsRanges = supportsRanges;
        }

        public int HeadRequestCount => _headCount;
        public int RangeGetCount => _rangeGetCount;
        public int FullGetCount => _fullGetCount;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Head)
            {
                Interlocked.Increment(ref _headCount);
                var headResp = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = request,
                    Content = new ByteArrayContent(Array.Empty<byte>())
                };
                headResp.Content.Headers.ContentLength = _payload.Length;
                if (_supportsRanges)
                {
                    headResp.Headers.AcceptRanges.Add("bytes");
                }

                return Task.FromResult(headResp);
            }

            if (_supportsRanges && request.Headers.Range?.Ranges.FirstOrDefault() is { } range)
            {
                Interlocked.Increment(ref _rangeGetCount);
                var from = range.From ?? 0;
                var to = Math.Min(_payload.Length - 1, range.To ?? (_payload.Length - 1));
                var count = (int)(to - from + 1);

                var resp = new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    RequestMessage = request,
                    Content = new ByteArrayContent(_payload, (int)from, count)
                };
                resp.Content.Headers.ContentLength = count;
                resp.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, _payload.Length);
                return Task.FromResult(resp);
            }

            Interlocked.Increment(ref _fullGetCount);
            var fullResp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new ByteArrayContent(_payload)
            };
            fullResp.Content.Headers.ContentLength = _payload.Length;
            return Task.FromResult(fullResp);
        }
    }

    private static void CreateSampleZip(string zipPath, IReadOnlyDictionary<string, string> entries)
    {
        using var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var kv in entries)
        {
            var entry = archive.CreateEntry(kv.Key);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(kv.Value);
        }
    }

    private sealed class FakeWindowsIntegration : IWindowsIntegrationService
    {
        private readonly string _desktopShortcut;
        private readonly string _startMenuShortcut;

        public FakeWindowsIntegration(string tempRoot)
        {
            _desktopShortcut = Path.Combine(tempRoot, "Desktop", "BlackLightProgrammer.lnk");
            _startMenuShortcut = Path.Combine(tempRoot, "StartMenu", "BlackLightProgrammer.lnk");
        }

        public bool DesktopShortcutCreated => File.Exists(_desktopShortcut);
        public bool StartMenuShortcutCreated => File.Exists(_startMenuShortcut);
        public string? RegistryInstallLocation { get; private set; }

        public string GetDesktopShortcutPath() => _desktopShortcut;
        public string GetStartMenuShortcutPath() => _startMenuShortcut;

        public void CreateShortcut(string shortcutPath, string targetPath, string workingDirectory, string description, string iconLocation)
        {
            var dir = Path.GetDirectoryName(shortcutPath)!;
            Directory.CreateDirectory(dir);
            File.WriteAllText(shortcutPath, $"{targetPath}|{workingDirectory}");
        }

        public void DeleteFileIfExists(string path)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        public void WriteUninstallRegistryEntry(string installDir, string version, long estimatedSizeKb)
        {
            RegistryInstallLocation = installDir;
        }

        public string? ReadInstalledLocationFromRegistry() => RegistryInstallLocation;

        public void DeleteUninstallRegistryEntry()
        {
            RegistryInstallLocation = null;
        }
    }
}
