using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BlackLightProgrammer.Setup.Localization;

namespace BlackLightProgrammer.Setup.Services;

public sealed class InstallOptions
{
    public InstallOptions(
        string installDirectory,
        bool createDesktopShortcut,
        bool createStartMenuShortcut)
    {
        InstallDirectory = installDirectory;
        CreateDesktopShortcut = createDesktopShortcut;
        CreateStartMenuShortcut = createStartMenuShortcut;
    }

    public string InstallDirectory { get; }
    public bool CreateDesktopShortcut { get; }
    public bool CreateStartMenuShortcut { get; }
}

public sealed class InstallProgress
{
    public InstallProgress(int percentage, string phaseText, string detailText)
    {
        Percentage = percentage;
        PhaseText = phaseText;
        DetailText = detailText;
    }

    public int Percentage { get; }
    public string PhaseText { get; }
    public string DetailText { get; }
}

public sealed class ExistingInstallInfo
{
    public ExistingInstallInfo(bool isInstalled, string installDirectory, string? installedVersion)
    {
        IsInstalled = isInstalled;
        InstallDirectory = installDirectory;
        InstalledVersion = installedVersion;
    }

    public bool IsInstalled { get; }
    public string InstallDirectory { get; }
    public string? InstalledVersion { get; }
}

public sealed class InstallResult
{
    public InstallResult(string installDirectory, string installedVersion)
    {
        InstallDirectory = installDirectory;
        InstalledVersion = installedVersion;
    }

    public string InstallDirectory { get; }
    public string InstalledVersion { get; }
}

public sealed class InstallEngine
{
    public const long MinimumRequiredFreeBytesFresh = 700L * 1024L * 1024L;

    private static readonly string[] TargetProcessNames =
    {
        "BlackLightProgrammer.App",
        "BlackLightProgrammer.Adapter.Sosen",
        "BlackLightProgrammer.Adapter.T4TP",
        "BlackLightProgrammer.Adapter.MultiProg"
    };

    private readonly IWindowsIntegrationService _windowsIntegration;
    private readonly string _userDataDirectory;

    public InstallEngine(
        IWindowsIntegrationService? windowsIntegration = null,
        string? userDataDirectory = null)
    {
        _windowsIntegration = windowsIntegration ?? new WindowsIntegrationService();
        _userDataDirectory = string.IsNullOrWhiteSpace(userDataDirectory)
            ? DefaultUserDataDirectory
            : Path.GetFullPath(userDataDirectory);
    }

    public static string DefaultInstallDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs",
        "BlackLightProgrammer");

    public static string DefaultUserDataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BlackLightProgrammer");

    public string ResolvePreferredInstallDirectory(string? cliInstallDir = null)
    {
        if (!string.IsNullOrWhiteSpace(cliInstallDir))
        {
            return Path.GetFullPath(cliInstallDir!.Trim());
        }

        var regDir = _windowsIntegration.ReadInstalledLocationFromRegistry();
        if (!string.IsNullOrWhiteSpace(regDir))
        {
            return Path.GetFullPath(regDir!);
        }

        return DefaultInstallDirectory;
    }

    public ExistingInstallInfo DetectExistingInstallation(string candidateDir)
    {
        if (string.IsNullOrWhiteSpace(candidateDir))
        {
            return new ExistingInstallInfo(false, DefaultInstallDirectory, null);
        }

        var fullDir = Path.GetFullPath(candidateDir.Trim());
        var appExe = Path.Combine(fullDir, "BlackLightProgrammer.App.exe");
        if (!File.Exists(appExe))
        {
            return new ExistingInstallInfo(false, fullDir, null);
        }

        var version = ReadInstalledVersion(fullDir);
        return new ExistingInstallInfo(true, fullDir, version);
    }

    public long GetAvailableFreeSpaceBytes(string targetPath)
    {
        try
        {
            var full = Path.GetFullPath(targetPath);
            var root = Path.GetPathRoot(full);
            if (string.IsNullOrWhiteSpace(root))
            {
                return -1;
            }

            var drive = new DriveInfo(root);
            return drive.IsReady ? drive.AvailableFreeSpace : -1;
        }
        catch
        {
            return -1;
        }
    }

    public static string GetCurrentSetupVersion()
    {
        var asm = typeof(InstallEngine).Assembly;
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            var plusIdx = info!.IndexOf('+');
            var clean = (plusIdx >= 0 ? info.Substring(0, plusIdx) : info).Trim().TrimStart('v', 'V');
            if (!string.IsNullOrWhiteSpace(clean))
            {
                return clean;
            }
        }

        var ver = asm.GetName().Version;
        if (ver != null)
        {
            return $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}";
        }

        return "0.1.0";
    }

    public Task<InstallResult> InstallAsync(
        string currentExecutablePath,
        SfxOverlayInfo? embeddedOverlay,
        string? downloadedZipPath,
        InstallOptions options,
        SetupStrings strings,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (options == null)
        {
            throw new ArgumentNullException(nameof(options));
        }

        return Task.Run(() =>
        {
            var installDir = Path.GetFullPath(options.InstallDirectory.Trim());
            var existedBefore = Directory.Exists(installDir) &&
                                File.Exists(Path.Combine(installDir, "BlackLightProgrammer.App.exe"));

            if (!existedBefore)
            {
                var freeBytes = GetAvailableFreeSpaceBytes(installDir);
                if (freeBytes >= 0 && freeBytes < MinimumRequiredFreeBytesFresh)
                {
                    throw new InvalidOperationException(
                        strings.ErrorInsufficientSpaceFormat(strings.FormatBytes(freeBytes)));
                }
            }

            progress?.Report(new InstallProgress(5, strings.PhaseClosingProcesses, string.Empty));
            CloseRunningAppProcesses();

            var createdFiles = new List<string>();
            var createdRootDir = !Directory.Exists(installDir);
            Directory.CreateDirectory(installDir);

            try
            {
                var extractProgress = new Progress<ExtractionProgress>(ep =>
                {
                    var pct = ep.TotalFiles > 0
                        ? 10 + (int)Math.Min(80, (ep.CurrentFile * 80L) / ep.TotalFiles)
                        : 50;

                    var phase = strings.PhaseExtractingApp;
                    if (ep.RelativePath.StartsWith("adapters/", StringComparison.OrdinalIgnoreCase) ||
                        ep.RelativePath.StartsWith("adapters\\", StringComparison.OrdinalIgnoreCase))
                    {
                        phase = strings.PhaseExtractingAdapters;
                    }
                    else if (ep.RelativePath.StartsWith("vendors/", StringComparison.OrdinalIgnoreCase) ||
                             ep.RelativePath.StartsWith("vendors\\", StringComparison.OrdinalIgnoreCase))
                    {
                        phase = strings.PhaseExtractingVendors;
                    }

                    progress?.Report(new InstallProgress(
                        pct,
                        phase,
                        strings.FileProgressFormat(ep.CurrentFile, ep.TotalFiles, ep.RelativePath)));
                });

                if (embeddedOverlay != null)
                {
                    using var archive = SfxPayloadService.OpenEmbeddedZipArchive(currentExecutablePath, embeddedOverlay);
                    SfxPayloadService.ExtractZipArchiveSafely(
                        archive,
                        installDir,
                        extractProgress,
                        ct,
                        createdPath => createdFiles.Add(createdPath));
                }
                else if (!string.IsNullOrWhiteSpace(downloadedZipPath) && File.Exists(downloadedZipPath))
                {
                    using var zipFs = new FileStream(downloadedZipPath!, FileMode.Open, FileAccess.Read, FileShare.Read);
                    using var archive = new ZipArchive(zipFs, ZipArchiveMode.Read, leaveOpen: false);
                    SfxPayloadService.ExtractZipArchiveSafely(
                        archive,
                        installDir,
                        extractProgress,
                        ct,
                        createdPath => createdFiles.Add(createdPath));
                }
                else
                {
                    throw new InvalidOperationException("No installation archive payload is available.");
                }

                ct.ThrowIfCancellationRequested();

                progress?.Report(new InstallProgress(92, strings.PhaseRegisteringShortcuts, string.Empty));
                var uninstallerExe = Path.Combine(installDir, "Uninstall.exe");
                var uninstallerExisted = File.Exists(uninstallerExe);
                SfxPayloadService.ExtractStubExecutable(currentExecutablePath, uninstallerExe);
                if (!uninstallerExisted)
                {
                    createdFiles.Add(uninstallerExe);
                }

                var appExe = Path.Combine(installDir, "BlackLightProgrammer.App.exe");
                if (options.CreateDesktopShortcut)
                {
                    _windowsIntegration.CreateShortcut(
                        _windowsIntegration.GetDesktopShortcutPath(),
                        appExe,
                        installDir,
                        "BlackLightProgrammer LED Driver Configurator",
                        $"{appExe},0");
                }
                else
                {
                    _windowsIntegration.DeleteFileIfExists(_windowsIntegration.GetDesktopShortcutPath());
                }

                if (options.CreateStartMenuShortcut)
                {
                    _windowsIntegration.CreateShortcut(
                        _windowsIntegration.GetStartMenuShortcutPath(),
                        appExe,
                        installDir,
                        "BlackLightProgrammer LED Driver Configurator",
                        $"{appExe},0");
                }
                else
                {
                    _windowsIntegration.DeleteFileIfExists(_windowsIntegration.GetStartMenuShortcutPath());
                }

                var installedVersion = ReadInstalledVersion(installDir) ?? GetCurrentSetupVersion();
                var totalSizeKb = ComputeDirectorySizeBytes(installDir) / 1024L;
                _windowsIntegration.WriteUninstallRegistryEntry(installDir, installedVersion, totalSizeKb);

                progress?.Report(new InstallProgress(100, strings.PhaseFinalizing, string.Empty));
                return new InstallResult(installDir, installedVersion);
            }
            catch (OperationCanceledException)
            {
                RollbackCreatedFiles(createdFiles, createdRootDir ? installDir : null);
                throw;
            }
        }, ct);
    }

    public Task UninstallAsync(
        string installDir,
        bool removeUserData,
        string? runningExePath,
        SetupStrings strings,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var fullInstallDir = Path.GetFullPath(installDir.Trim());
            var rootPath = Path.GetPathRoot(fullInstallDir);
            if (!string.IsNullOrEmpty(rootPath) &&
                fullInstallDir.TrimEnd('\\', '/').Equals(rootPath.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Cannot uninstall from a drive root directory.");
            }

            var runningFull = !string.IsNullOrWhiteSpace(runningExePath)
                ? Path.GetFullPath(runningExePath!)
                : string.Empty;

            progress?.Report(new InstallProgress(10, strings.PhaseClosingProcesses, string.Empty));
            CloseRunningAppProcesses();

            progress?.Report(new InstallProgress(30, strings.PhaseUninstalling, string.Empty));
            _windowsIntegration.DeleteFileIfExists(_windowsIntegration.GetDesktopShortcutPath());
            _windowsIntegration.DeleteFileIfExists(_windowsIntegration.GetStartMenuShortcutPath());
            _windowsIntegration.DeleteUninstallRegistryEntry();

            if (Directory.Exists(fullInstallDir))
            {
                var allFiles = Directory.GetFiles(fullInstallDir, "*", SearchOption.AllDirectories);
                var total = Math.Max(1, allFiles.Length);
                var current = 0;

                foreach (var file in allFiles)
                {
                    ct.ThrowIfCancellationRequested();
                    current++;

                    var fullFile = Path.GetFullPath(file);
                    if (!string.IsNullOrEmpty(runningFull) &&
                        string.Equals(fullFile, runningFull, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    try
                    {
                        File.SetAttributes(fullFile, FileAttributes.Normal);
                        File.Delete(fullFile);
                    }
                    catch
                    {
                        // Locked self or transient handle will be removed on scheduled cleanup.
                    }

                    if (current == total || current % 50 == 0)
                    {
                        var pct = 30 + (int)Math.Min(60, (current * 60L) / total);
                        progress?.Report(new InstallProgress(pct, strings.PhaseUninstalling, $"{current:N0} / {total:N0}"));
                    }
                }

                // Clean empty subdirectories bottom-up
                var dirs = Directory.GetDirectories(fullInstallDir, "*", SearchOption.AllDirectories);
                Array.Sort(dirs, (a, b) => b.Length.CompareTo(a.Length));
                foreach (var dir in dirs)
                {
                    try
                    {
                        if (Directory.GetFiles(dir).Length == 0 && Directory.GetDirectories(dir).Length == 0)
                        {
                            Directory.Delete(dir, recursive: false);
                        }
                    }
                    catch
                    {
                        // Ignore non-empty dir still holding running Uninstall.exe.
                    }
                }

                if (string.IsNullOrEmpty(runningFull) &&
                    Directory.Exists(fullInstallDir) &&
                    Directory.GetFiles(fullInstallDir).Length == 0 &&
                    Directory.GetDirectories(fullInstallDir).Length == 0)
                {
                    Directory.Delete(fullInstallDir, recursive: false);
                }
            }

            if (removeUserData && Directory.Exists(_userDataDirectory))
            {
                try
                {
                    Directory.Delete(_userDataDirectory, recursive: true);
                }
                catch
                {
                    // Best-effort cleanup of user settings folder.
                }
            }

            progress?.Report(new InstallProgress(100, strings.PhaseFinalizing, string.Empty));
        }, ct);
    }

    public static void ScheduleSelfCleanup(string uninstallExePath, string installDir)
    {
        if (string.IsNullOrWhiteSpace(uninstallExePath) || string.IsNullOrWhiteSpace(installDir))
        {
            return;
        }

        var exeFull = Path.GetFullPath(uninstallExePath);
        var dirFull = Path.GetFullPath(installDir);
        var cmdArgs = $"/c ping 127.0.0.1 -n 3 > nul & del /f /q \"{exeFull}\" & rmdir /s /q \"{dirFull}\"";

        var psi = new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = cmdArgs,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetTempPath()
        };

        Process.Start(psi);
    }

    private static string? ReadInstalledVersion(string installDir)
    {
        try
        {
            var manifestPath = Path.Combine(installDir, "update-manifest.json");
            if (File.Exists(manifestPath))
            {
                using var fs = File.OpenRead(manifestPath);
                var serializer = new DataContractJsonSerializer(typeof(ManifestVersionDto));
                if (serializer.ReadObject(fs) is ManifestVersionDto dto &&
                    !string.IsNullOrWhiteSpace(dto.Version))
                {
                    return dto.Version!.Trim().TrimStart('v', 'V');
                }
            }

            var exePath = Path.Combine(installDir, "BlackLightProgrammer.App.exe");
            if (File.Exists(exePath))
            {
                var fvi = FileVersionInfo.GetVersionInfo(exePath);
                if (!string.IsNullOrWhiteSpace(fvi.ProductVersion))
                {
                    var pv = fvi.ProductVersion;
                    var plusIdx = pv.IndexOf('+');
                    return (plusIdx >= 0 ? pv.Substring(0, plusIdx) : pv).Trim().TrimStart('v', 'V');
                }
            }
        }
        catch
        {
            // Ignore unreadable manifest.
        }

        return null;
    }

    private static void CloseRunningAppProcesses()
    {
        foreach (var procName in TargetProcessNames)
        {
            Process[] processes;
            try
            {
                processes = Process.GetProcessesByName(procName);
            }
            catch
            {
                continue;
            }

            foreach (var proc in processes)
            {
                try
                {
                    if (!proc.HasExited)
                    {
                        proc.CloseMainWindow();
                        if (!proc.WaitForExit(1500))
                        {
                            proc.Kill();
                            proc.WaitForExit(1500);
                        }
                    }
                }
                catch
                {
                    // Best-effort process close.
                }
                finally
                {
                    proc.Dispose();
                }
            }
        }
    }

    private static long ComputeDirectorySizeBytes(string directoryPath)
    {
        long total = 0;
        foreach (var file in Directory.GetFiles(directoryPath, "*", SearchOption.AllDirectories))
        {
            try
            {
                total += new FileInfo(file).Length;
            }
            catch
            {
                // Ignore transient file access issue.
            }
        }

        return total;
    }

    private static void RollbackCreatedFiles(List<string> createdFiles, string? createdRootDir)
    {
        for (var i = createdFiles.Count - 1; i >= 0; i--)
        {
            try
            {
                if (File.Exists(createdFiles[i]))
                {
                    File.Delete(createdFiles[i]);
                }
            }
            catch
            {
                // Best-effort rollback.
            }
        }

        if (!string.IsNullOrEmpty(createdRootDir) && Directory.Exists(createdRootDir))
        {
            try
            {
                Directory.Delete(createdRootDir, recursive: true);
            }
            catch
            {
                // Best-effort cleanup.
            }
        }
    }

    [DataContract]
    private sealed class ManifestVersionDto
    {
        [DataMember(Name = "version")]
        public string? Version { get; set; }
    }
}
