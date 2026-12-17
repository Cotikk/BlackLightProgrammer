using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Core.Services;

/// <summary>
/// Checks GitHub Releases for newer application versions and prepares minimal delta or full updates.
/// </summary>
public sealed class UpdateService : IDisposable
{
    public const string DefaultRepoOwner = "Cotikk";
    public const string DefaultRepoName = "BlackLightProgrammer";
    public const string ManifestFileName = "update-manifest.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly string _repoOwner;
    private readonly string _repoName;

    public UpdateService(
        HttpClient? httpClient = null,
        string repoOwner = DefaultRepoOwner,
        string repoName = DefaultRepoName)
    {
        if (httpClient is null)
        {
            _httpClient = new HttpClient
            {
                Timeout = TimeSpan.FromMinutes(10)
            };
            _ownsHttpClient = true;
        }
        else
        {
            _httpClient = httpClient;
            _ownsHttpClient = false;
        }

        _repoOwner = string.IsNullOrWhiteSpace(repoOwner) ? DefaultRepoOwner : repoOwner.Trim();
        _repoName = string.IsNullOrWhiteSpace(repoName) ? DefaultRepoName : repoName.Trim();
    }

    public async Task<UpdateCheckResult> CheckForUpdateAsync(
        string currentVersion,
        string appInstallDirectory,
        CancellationToken ct = default)
    {
        var normalizedCurrent = SemanticVersion.TryParse(currentVersion, out var parsedCurrent)
            ? parsedCurrent.ToNormalizedString()
            : currentVersion.Trim().TrimStart('v', 'V');

        if (!SemanticVersion.TryParse(normalizedCurrent, out parsedCurrent))
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.Error,
                CurrentVersion: currentVersion,
                ErrorMessage: $"Invalid current version '{currentVersion}'.");
        }

        try
        {
            var releaseUrl = $"https://api.github.com/repos/{_repoOwner}/{_repoName}/releases/latest";
            using var request = new HttpRequestMessage(HttpMethod.Get, releaseUrl);
            request.Headers.UserAgent.Clear();
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("BlackLightProgrammer", normalizedCurrent));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct)
                .ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new UpdateCheckResult(UpdateCheckStatus.NoReleasesFound, CurrentVersion: normalizedCurrent);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.Error,
                    CurrentVersion: normalizedCurrent,
                    ErrorMessage: $"GitHub API returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).");
            }

            var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tagName = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() : null;
            if (!SemanticVersion.TryParse(tagName, out var latestSemVer))
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.Error,
                    CurrentVersion: normalizedCurrent,
                    ErrorMessage: $"Release tag '{tagName}' is not a valid semantic version.");
            }

            var latestNormalized = latestSemVer.ToNormalizedString();
            var releaseTitle = root.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
            var releaseNotes = root.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() : null;
            var releaseHtmlUrl = root.TryGetProperty("html_url", out var htmlEl) ? htmlEl.GetString() : null;

            if (latestSemVer <= parsedCurrent)
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.UpToDate,
                    CurrentVersion: normalizedCurrent,
                    LatestVersion: latestNormalized,
                    ReleaseTitle: releaseTitle,
                    ReleaseNotes: releaseNotes,
                    ReleaseHtmlUrl: releaseHtmlUrl);
            }

            var assets = ParseAssets(root);
            UpdateManifest? remoteManifest = null;
            var manifestAsset = assets.FirstOrDefault(a =>
                string.Equals(a.Name, ManifestFileName, StringComparison.OrdinalIgnoreCase));

            if (manifestAsset is not null && !string.IsNullOrWhiteSpace(manifestAsset.DownloadUrl))
            {
                remoteManifest = await DownloadManifestAsync(manifestAsset.DownloadUrl, normalizedCurrent, ct)
                    .ConfigureAwait(false);
            }

            var localManifest = await TryLoadLocalManifestAsync(appInstallDirectory, ct).ConfigureAwait(false);

            ReleaseAssetInfo? selectedAsset = null;
            var packageKind = UpdatePackageKind.FullPackage;
            var changedFileCount = 0;

            if (localManifest is not null &&
                remoteManifest is not null &&
                string.Equals(localManifest.RuntimeFingerprint, remoteManifest.RuntimeFingerprint, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(localManifest.VendorsFingerprint, remoteManifest.VendorsFingerprint, StringComparison.OrdinalIgnoreCase))
            {
                var deltaAsset = FindDeltaAsset(assets, remoteManifest.AppUpdateAssetName);
                if (deltaAsset is not null)
                {
                    selectedAsset = deltaAsset;
                    packageKind = UpdatePackageKind.AppDelta;
                    changedFileCount = CountChangedAppFiles(appInstallDirectory, remoteManifest);
                }
            }

            if (selectedAsset is null)
            {
                selectedAsset = FindFullAsset(assets, remoteManifest?.FullAssetName);
                packageKind = UpdatePackageKind.FullPackage;
                changedFileCount = remoteManifest?.AppFiles.Count ?? 0;
            }

            if (selectedAsset is null || string.IsNullOrWhiteSpace(selectedAsset.DownloadUrl))
            {
                return new UpdateCheckResult(
                    UpdateCheckStatus.Error,
                    CurrentVersion: normalizedCurrent,
                    LatestVersion: latestNormalized,
                    ReleaseTitle: releaseTitle,
                    ReleaseNotes: releaseNotes,
                    ReleaseHtmlUrl: releaseHtmlUrl,
                    ErrorMessage: "Release does not contain a compatible update ZIP package.");
            }

            return new UpdateCheckResult(
                UpdateCheckStatus.UpdateAvailable,
                CurrentVersion: normalizedCurrent,
                LatestVersion: latestNormalized,
                ReleaseTitle: string.IsNullOrWhiteSpace(releaseTitle) ? $"v{latestNormalized}" : releaseTitle,
                ReleaseNotes: string.IsNullOrWhiteSpace(releaseNotes) ? "No release notes provided." : releaseNotes,
                ReleaseHtmlUrl: releaseHtmlUrl,
                PackageKind: packageKind,
                DownloadUrl: selectedAsset.DownloadUrl,
                AssetName: selectedAsset.Name,
                DownloadSizeBytes: selectedAsset.SizeBytes,
                ChangedFileCount: changedFileCount,
                RemoteManifest: remoteManifest);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(
                UpdateCheckStatus.Error,
                CurrentVersion: normalizedCurrent,
                ErrorMessage: ex.Message);
        }
    }

    public async Task<PreparedUpdate> DownloadAndPrepareUpdateAsync(
        UpdateCheckResult update,
        string appInstallDirectory,
        IProgress<UpdateDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        if (update.Status != UpdateCheckStatus.UpdateAvailable || string.IsNullOrWhiteSpace(update.DownloadUrl))
        {
            throw new InvalidOperationException("No downloadable update is available.");
        }

        var version = string.IsNullOrWhiteSpace(update.LatestVersion) ? "latest" : update.LatestVersion;
        var installRoot = NormalizeDirectoryPath(appInstallDirectory);
        var updateWorkRoot = Path.Combine(
            Path.GetTempPath(),
            "BlackLightProgrammer-Update",
            $"v{version}");

        if (Directory.Exists(updateWorkRoot))
        {
            Directory.Delete(updateWorkRoot, recursive: true);
        }

        Directory.CreateDirectory(updateWorkRoot);
        var packageZipPath = Path.Combine(updateWorkRoot, "package.zip");
        var extractedDir = Path.Combine(updateWorkRoot, "extracted");
        var stagedDir = NormalizeDirectoryPath(Path.Combine(updateWorkRoot, "staged"));
        Directory.CreateDirectory(extractedDir);
        Directory.CreateDirectory(stagedDir);

        progress?.Report(new UpdateDownloadProgress(0, update.DownloadSizeBytes > 0 ? update.DownloadSizeBytes : null, 0, "Downloading update package..."));

        using (var request = new HttpRequestMessage(HttpMethod.Get, update.DownloadUrl))
        {
            request.Headers.UserAgent.Clear();
            request.Headers.UserAgent.Add(new ProductInfoHeaderValue("BlackLightProgrammer", update.CurrentVersion));

            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength
                             ?? (update.DownloadSizeBytes > 0 ? update.DownloadSizeBytes : null);

            await using var contentStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var fileStream = new FileStream(packageZipPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

            var buffer = new byte[81920];
            long received = 0;
            int read;
            var lastReportedPct = -1;

            while ((read = await contentStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                received += read;

                var pct = totalBytes is > 0
                    ? (int)Math.Clamp((received * 80L) / totalBytes.Value, 0, 80)
                    : 0;
                if (pct != lastReportedPct)
                {
                    lastReportedPct = pct;
                    progress?.Report(new UpdateDownloadProgress(received, totalBytes, pct, "Downloading update package..."));
                }
            }
        }

        progress?.Report(new UpdateDownloadProgress(1, 1, 85, "Extracting and verifying files..."));

        ExtractZipSafely(packageZipPath, extractedDir);

        Dictionary<string, string>? expectedAppHashes = null;
        if (update.RemoteManifest?.AppFiles is { Count: > 0 } manifestFiles)
        {
            expectedAppHashes = new Dictionary<string, string>(manifestFiles, StringComparer.OrdinalIgnoreCase);
        }

        var stagedCount = 0;
        var extractedRootFull = Path.GetFullPath(extractedDir);
        foreach (var extractedFile in Directory.EnumerateFiles(extractedRootFull, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();

            var relNative = Path.GetRelativePath(extractedRootFull, extractedFile);
            var relForward = relNative.Replace('\\', '/');
            var isManifestFile = string.Equals(relForward, ManifestFileName, StringComparison.OrdinalIgnoreCase);
            var extractedHash = ComputeFileSha256Hex(extractedFile);

            if (update.PackageKind == UpdatePackageKind.AppDelta &&
                expectedAppHashes is not null &&
                !isManifestFile &&
                expectedAppHashes.TryGetValue(relForward, out var expectedSha256) &&
                !string.Equals(extractedHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"SHA-256 verification failed for '{relForward}'. Expected {expectedSha256}, got {extractedHash}.");
            }

            var targetExistingPath = Path.Combine(installRoot, relNative);
            var needsCopy = isManifestFile || !File.Exists(targetExistingPath);
            if (!needsCopy)
            {
                var existingHash = ComputeFileSha256Hex(targetExistingPath);
                needsCopy = !string.Equals(existingHash, extractedHash, StringComparison.OrdinalIgnoreCase);
            }

            if (needsCopy)
            {
                var stagedDestPath = Path.Combine(stagedDir, relNative);
                var stagedDestParent = Path.GetDirectoryName(stagedDestPath);
                if (!string.IsNullOrEmpty(stagedDestParent))
                {
                    Directory.CreateDirectory(stagedDestParent);
                }

                File.Copy(extractedFile, stagedDestPath, overwrite: true);
                stagedCount++;
            }
        }

        var updaterScriptPath = Path.Combine(updateWorkRoot, "apply-update.ps1");
        await File.WriteAllTextAsync(
            updaterScriptPath,
            BuildApplyUpdateScriptText(),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            ct).ConfigureAwait(false);

        progress?.Report(new UpdateDownloadProgress(1, 1, 100, "Update ready to install."));

        return new PreparedUpdate(
            Version: version,
            StagingDirectory: stagedDir,
            TargetDirectory: installRoot,
            UpdaterScriptPath: updaterScriptPath,
            FilesToUpdateCount: stagedCount,
            PackageKind: update.PackageKind);
    }

    public static void LaunchUpdaterScript(
        PreparedUpdate prepared,
        int currentProcessId,
        string? relaunchExecutablePath = null)
    {
        ArgumentNullException.ThrowIfNull(prepared);

        var stagedDir = NormalizeDirectoryPath(prepared.StagingDirectory);
        var targetDir = NormalizeDirectoryPath(prepared.TargetDirectory);
        var relaunchExe = !string.IsNullOrWhiteSpace(relaunchExecutablePath)
            ? Path.GetFullPath(relaunchExecutablePath)
            : Path.Combine(targetDir, "BlackLightProgrammer.App.exe");

        var cleanupDir = NormalizeDirectoryPath(
            Path.GetDirectoryName(prepared.UpdaterScriptPath) ?? stagedDir);

        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetTempPath()
        };

        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-WindowStyle");
        psi.ArgumentList.Add("Hidden");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(Path.GetFullPath(prepared.UpdaterScriptPath));
        psi.ArgumentList.Add("-ParentPid");
        psi.ArgumentList.Add(currentProcessId.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("-StagedDir");
        psi.ArgumentList.Add(stagedDir);
        psi.ArgumentList.Add("-TargetDir");
        psi.ArgumentList.Add(targetDir);
        psi.ArgumentList.Add("-RelaunchExe");
        psi.ArgumentList.Add(relaunchExe);
        psi.ArgumentList.Add("-CleanupDir");
        psi.ArgumentList.Add(cleanupDir);
        psi.ArgumentList.Add("-NewVersion");
        psi.ArgumentList.Add(prepared.Version ?? string.Empty);

        Process.Start(psi);
    }

    private static string NormalizeDirectoryPath(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(root) &&
            string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
        {
            return full;
        }

        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static string ComputeFileSha256Hex(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    private async Task<UpdateManifest?> DownloadManifestAsync(
        string manifestUrl,
        string currentVersion,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, manifestUrl);
        request.Headers.UserAgent.Clear();
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("BlackLightProgrammer", currentVersion));

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<UpdateManifest>(json, JsonOptions);
    }

    private static async Task<UpdateManifest?> TryLoadLocalManifestAsync(
        string appInstallDirectory,
        CancellationToken ct)
    {
        try
        {
            var localPath = Path.Combine(appInstallDirectory, ManifestFileName);
            if (!File.Exists(localPath))
            {
                return null;
            }

            var json = await File.ReadAllTextAsync(localPath, ct).ConfigureAwait(false);
            return JsonSerializer.Deserialize<UpdateManifest>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private static int CountChangedAppFiles(string appInstallDirectory, UpdateManifest remoteManifest)
    {
        if (remoteManifest.AppFiles is null || remoteManifest.AppFiles.Count == 0)
        {
            return 0;
        }

        var changed = 0;
        foreach (var (relForward, expectedSha256) in remoteManifest.AppFiles)
        {
            var localPath = Path.Combine(appInstallDirectory, relForward.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(localPath))
            {
                changed++;
                continue;
            }

            var localHash = ComputeFileSha256Hex(localPath);
            if (!string.Equals(localHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                changed++;
            }
        }

        return changed;
    }

    private static List<ReleaseAssetInfo> ParseAssets(JsonElement root)
    {
        var assets = new List<ReleaseAssetInfo>();
        if (!root.TryGetProperty("assets", out var assetsEl) || assetsEl.ValueKind != JsonValueKind.Array)
        {
            return assets;
        }

        foreach (var item in assetsEl.EnumerateArray())
        {
            var name = item.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
            var url = item.TryGetProperty("browser_download_url", out var uEl) ? uEl.GetString() : null;
            var size = item.TryGetProperty("size", out var sEl) && sEl.TryGetInt64(out var parsedSize) ? parsedSize : 0L;

            if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(url))
            {
                assets.Add(new ReleaseAssetInfo(name, url, size));
            }
        }

        return assets;
    }

    private static ReleaseAssetInfo? FindDeltaAsset(IReadOnlyList<ReleaseAssetInfo> assets, string? preferredName)
    {
        if (!string.IsNullOrWhiteSpace(preferredName))
        {
            var exact = assets.FirstOrDefault(a => string.Equals(a.Name, preferredName, StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
            {
                return exact;
            }
        }

        return assets.FirstOrDefault(a => a.Name.EndsWith("-app-update.zip", StringComparison.OrdinalIgnoreCase));
    }

    private static ReleaseAssetInfo? FindFullAsset(IReadOnlyList<ReleaseAssetInfo> assets, string? preferredName)
    {
        if (!string.IsNullOrWhiteSpace(preferredName))
        {
            var exact = assets.FirstOrDefault(a => string.Equals(a.Name, preferredName, StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
            {
                return exact;
            }
        }

        return assets.FirstOrDefault(a => a.Name.EndsWith("-win-x64-full.zip", StringComparison.OrdinalIgnoreCase))
               ?? assets.FirstOrDefault(a =>
                   a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                   !a.Name.EndsWith("-app-update.zip", StringComparison.OrdinalIgnoreCase));
    }

    private static void ExtractZipSafely(string packageZipPath, string extractedDir)
    {
        var fullRoot = Path.GetFullPath(extractedDir);
        var fullRootPrefix = fullRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                             + Path.DirectorySeparatorChar;

        using var archive = ZipFile.OpenRead(packageZipPath);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
            {
                continue;
            }

            var normalizedRel = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            var destinationPath = Path.GetFullPath(Path.Combine(fullRoot, normalizedRel));
            if (!destinationPath.StartsWith(fullRootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"ZIP entry '{entry.FullName}' escapes target directory.");
            }

            var destDir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(destDir))
            {
                Directory.CreateDirectory(destDir);
            }

            entry.ExtractToFile(destinationPath, overwrite: true);
        }
    }

    private static string BuildApplyUpdateScriptText() => """
        param(
            [Parameter(Mandatory = $true)][int]$ParentPid,
            [Parameter(Mandatory = $true)][string]$StagedDir,
            [Parameter(Mandatory = $true)][string]$TargetDir,
            [Parameter(Mandatory = $true)][string]$RelaunchExe,
            [Parameter(Mandatory = $true)][string]$CleanupDir,
            [string]$NewVersion = ''
        )

        $ErrorActionPreference = 'Stop'

        $logPath = Join-Path $env:LOCALAPPDATA 'BlackLightProgrammer\last-update.log'
        function Write-UpdateLog([string]$Message) {
            try {
                $logDir = [System.IO.Path]::GetDirectoryName($logPath)
                if (-not [string]::IsNullOrEmpty($logDir) -and -not (Test-Path -LiteralPath $logDir -PathType Container)) {
                    [void][System.IO.Directory]::CreateDirectory($logDir)
                }
                Add-Content -LiteralPath $logPath -Value ("[{0:yyyy-MM-dd HH:mm:ss}] {1}" -f (Get-Date), $Message) -Encoding UTF8
            }
            catch {
            }
        }

        try {
            Write-UpdateLog "Updater started (ParentPid=$ParentPid, NewVersion='$NewVersion', TargetDir='$TargetDir')."

            # Wait up to 30 seconds for the main app and adapter processes to exit cleanly.
            for ($i = 0; $i -lt 120; $i++) {
                $proc = Get-Process -Id $ParentPid -ErrorAction SilentlyContinue
                if ($null -eq $proc -or $proc.HasExited) {
                    break
                }
                Start-Sleep -Milliseconds 250
            }

            Start-Sleep -Milliseconds 250

            $stagedFull = [System.IO.Path]::GetFullPath($StagedDir).TrimEnd('\', '/')
            $targetFull = [System.IO.Path]::GetFullPath($TargetDir).TrimEnd('\', '/')
            $copiedCount = 0

            foreach ($file in Get-ChildItem -LiteralPath $stagedFull -Recurse -File) {
                $rel = $file.FullName.Substring($stagedFull.Length).TrimStart('\', '/')
                $dest = Join-Path $targetFull $rel
                $destParent = [System.IO.Path]::GetDirectoryName($dest)
                if (-not [string]::IsNullOrEmpty($destParent) -and -not (Test-Path -LiteralPath $destParent -PathType Container)) {
                    [void][System.IO.Directory]::CreateDirectory($destParent)
                }

                for ($attempt = 0; $attempt -lt 20; $attempt++) {
                    try {
                        [System.IO.File]::Copy($file.FullName, $dest, $true)
                        $copiedCount++
                        break
                    }
                    catch {
                        if ($attempt -eq 19) { throw }
                        Start-Sleep -Milliseconds 300
                    }
                }
            }

            Write-UpdateLog "Copied $copiedCount staged file(s) to '$targetFull'."

            if (-not [string]::IsNullOrWhiteSpace($NewVersion)) {
                try {
                    $uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\BlackLightProgrammer'
                    if (Test-Path -LiteralPath $uninstallKey) {
                        Set-ItemProperty -LiteralPath $uninstallKey -Name 'DisplayVersion' -Value $NewVersion.TrimStart('v', 'V') -ErrorAction SilentlyContinue
                    }
                }
                catch {
                }
            }

            if (Test-Path -LiteralPath $RelaunchExe -PathType Leaf) {
                Write-UpdateLog "Relaunching '$RelaunchExe'."
                Start-Process -FilePath $RelaunchExe -WorkingDirectory $targetFull | Out-Null
            }
            else {
                Write-UpdateLog "Relaunch executable not found at '$RelaunchExe' (skipping relaunch)."
            }

            Start-Sleep -Milliseconds 400
            if (-not [string]::IsNullOrWhiteSpace($CleanupDir) -and (Test-Path -LiteralPath $CleanupDir -PathType Container)) {
                Remove-Item -LiteralPath $CleanupDir -Recurse -Force -ErrorAction SilentlyContinue
            }

            Write-UpdateLog "Updater finished successfully."
        }
        catch {
            Write-UpdateLog ("ERROR: " + $_.Exception.ToString())
            throw
        }
        """;

    private sealed record ReleaseAssetInfo(string Name, string DownloadUrl, long SizeBytes);
}
