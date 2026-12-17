using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BlackLightProgrammer.Setup.Localization;

namespace BlackLightProgrammer.Setup.Services;

public sealed class OnlineReleaseInfo
{
    public OnlineReleaseInfo(
        string version,
        string tagName,
        string releaseNotes,
        string assetName,
        string downloadUrl,
        long sizeBytes)
    {
        Version = version;
        TagName = tagName;
        ReleaseNotes = releaseNotes;
        AssetName = assetName;
        DownloadUrl = downloadUrl;
        SizeBytes = sizeBytes;
    }

    public string Version { get; }
    public string TagName { get; }
    public string ReleaseNotes { get; }
    public string AssetName { get; }
    public string DownloadUrl { get; }
    public long SizeBytes { get; }
}

public sealed class DownloadProgress
{
    public DownloadProgress(long bytesReceived, long? totalBytes, int percentage)
    {
        BytesReceived = bytesReceived;
        TotalBytes = totalBytes;
        Percentage = percentage;
    }

    public long BytesReceived { get; }
    public long? TotalBytes { get; }
    public int Percentage { get; }
}

public sealed class OnlineReleaseClient : IDisposable
{
    public const string DefaultRepoOwner = "Cotikk";
    public const string DefaultRepoName = "BlackLightProgrammer";

    static OnlineReleaseClient()
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
    }

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly string _repoOwner;
    private readonly string _repoName;

    public OnlineReleaseClient(
        HttpClient? httpClient = null,
        string repoOwner = DefaultRepoOwner,
        string repoName = DefaultRepoName)
    {
        if (httpClient == null)
        {
            _httpClient = new HttpClient
            {
                Timeout = TimeSpan.FromMinutes(15)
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

    public async Task<OnlineReleaseInfo> FetchLatestReleaseAsync(
        string setupVersion,
        SetupStrings strings,
        CancellationToken ct = default)
    {
        var apiUrl = $"https://api.github.com/repos/{_repoOwner}/{_repoName}/releases/latest";
        using var request = new HttpRequestMessage(HttpMethod.Get, apiUrl);
        request.Headers.UserAgent.Clear();
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("BlackLightProgrammer-Setup", setupVersion));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct)
            .ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException(strings.ErrorNoReleases);
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"GitHub API HTTP {(int)response.StatusCode} ({response.ReasonPhrase})");
        }

        var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        return ParseLatestReleaseJson(json, strings);
    }

    public static OnlineReleaseInfo ParseLatestReleaseJson(string json, SetupStrings strings)
    {
        GitHubReleaseDto? root;
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json)))
        {
            var serializer = new DataContractJsonSerializer(typeof(GitHubReleaseDto));
            root = serializer.ReadObject(ms) as GitHubReleaseDto;
        }

        if (root == null)
        {
            throw new InvalidDataException("Unexpected JSON structure from GitHub Releases API.");
        }

        var tagName = root.TagName ?? "0.1.0";
        var cleanVersion = tagName.Trim().TrimStart('v', 'V');
        var releaseNotes = root.Body ?? string.Empty;

        string? fullZipUrl = null;
        string? fullZipName = null;
        long fullZipSize = 0;

        string? fallbackZipUrl = null;
        string? fallbackZipName = null;
        long fallbackZipSize = 0;

        if (root.Assets != null)
        {
            foreach (var asset in root.Assets)
            {
                if (asset == null)
                {
                    continue;
                }

                var name = asset.Name;
                var url = asset.BrowserDownloadUrl;
                var size = asset.Size;

                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
                {
                    continue;
                }

                if (name!.EndsWith("-win-x64-full.zip", StringComparison.OrdinalIgnoreCase))
                {
                    fullZipName = name;
                    fullZipUrl = url;
                    fullZipSize = size;
                    break;
                }

                if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                    !name.EndsWith("-app-update.zip", StringComparison.OrdinalIgnoreCase) &&
                    fallbackZipUrl == null)
                {
                    fallbackZipName = name;
                    fallbackZipUrl = url;
                    fallbackZipSize = size;
                }
            }
        }

        var chosenUrl = fullZipUrl ?? fallbackZipUrl;
        var chosenName = fullZipName ?? fallbackZipName;
        var chosenSize = fullZipUrl != null ? fullZipSize : fallbackZipSize;

        if (string.IsNullOrWhiteSpace(chosenUrl) || string.IsNullOrWhiteSpace(chosenName))
        {
            throw new InvalidOperationException(strings.ErrorNoFullZipAsset);
        }

        return new OnlineReleaseInfo(
            version: cleanVersion,
            tagName: tagName,
            releaseNotes: releaseNotes,
            assetName: chosenName!,
            downloadUrl: chosenUrl!,
            sizeBytes: chosenSize);
    }

    public async Task DownloadPackageAsync(
        string downloadUrl,
        string destinationZipPath,
        string setupVersion,
        long? knownTotalBytes,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct = default)
    {
        var parentDir = Path.GetDirectoryName(Path.GetFullPath(destinationZipPath));
        if (!string.IsNullOrEmpty(parentDir) && !Directory.Exists(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
        request.Headers.UserAgent.Clear();
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("BlackLightProgrammer-Setup", setupVersion));

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength ?? knownTotalBytes;

        using var contentStream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var fileStream = new FileStream(destinationZipPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920);

        var buffer = new byte[81920];
        long received = 0;
        int lastPct = -1;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var read = await contentStream.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false);
            if (read <= 0)
            {
                break;
            }

            fileStream.Write(buffer, 0, read);
            received += read;

            var pct = totalBytes.HasValue && totalBytes.Value > 0
                ? (int)Math.Min(100, Math.Max(0, (received * 100L) / totalBytes.Value))
                : 0;
            if (pct != lastPct)
            {
                lastPct = pct;
                progress?.Report(new DownloadProgress(received, totalBytes, pct));
            }
        }

        progress?.Report(new DownloadProgress(received, totalBytes, 100));
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    [DataContract]
    private sealed class GitHubReleaseDto
    {
        [DataMember(Name = "tag_name")]
        public string? TagName { get; set; }

        [DataMember(Name = "body")]
        public string? Body { get; set; }

        [DataMember(Name = "assets")]
        public List<GitHubAssetDto>? Assets { get; set; }
    }

    [DataContract]
    private sealed class GitHubAssetDto
    {
        [DataMember(Name = "name")]
        public string? Name { get; set; }

        [DataMember(Name = "browser_download_url")]
        public string? BrowserDownloadUrl { get; set; }

        [DataMember(Name = "size")]
        public long Size { get; set; }
    }
}
