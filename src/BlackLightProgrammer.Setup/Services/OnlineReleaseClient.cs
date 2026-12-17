using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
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
    public DownloadProgress(long bytesReceived, long? totalBytes, int percentage, double bytesPerSecond = 0)
    {
        BytesReceived = bytesReceived;
        TotalBytes = totalBytes;
        Percentage = percentage;
        BytesPerSecond = bytesPerSecond;
    }

    public long BytesReceived { get; }
    public long? TotalBytes { get; }
    public int Percentage { get; }
    public double BytesPerSecond { get; }
}

public sealed class OnlineReleaseClient : IDisposable
{
    public const string DefaultRepoOwner = "Cotikk";
    public const string DefaultRepoName = "BlackLightProgrammer";
    internal const int DefaultMaxParallelStreams = 12;
    internal const int DefaultChunkSizeBytes = 4 * 1024 * 1024;
    internal const long ParallelDownloadThresholdBytes = 8L * 1024L * 1024L;

    static OnlineReleaseClient()
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        ServicePointManager.DefaultConnectionLimit = 32;
        ServicePointManager.Expect100Continue = false;
        ServicePointManager.UseNagleAlgorithm = false;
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

        var probe = await TryProbeRangeSupportAsync(downloadUrl, setupVersion, knownTotalBytes, ct)
            .ConfigureAwait(false);

        try
        {
            if (probe.SupportsRanges &&
                probe.ContentLength.HasValue &&
                probe.ContentLength.Value >= ParallelDownloadThresholdBytes)
            {
                await DownloadParallelRangesAsync(
                    downloadUrl,
                    probe.FinalUrl,
                    destinationZipPath,
                    setupVersion,
                    probe.ContentLength.Value,
                    progress,
                    ct).ConfigureAwait(false);
                return;
            }

            await DownloadSingleStreamAsync(
                probe.FinalUrl,
                destinationZipPath,
                setupVersion,
                probe.ContentLength ?? knownTotalBytes,
                progress,
                ct).ConfigureAwait(false);
        }
        catch
        {
            if (File.Exists(destinationZipPath))
            {
                try { File.Delete(destinationZipPath); } catch { }
            }

            throw;
        }
    }

    private async Task<RangeProbeResult> TryProbeRangeSupportAsync(
        string downloadUrl,
        string setupVersion,
        long? fallbackTotalBytes,
        CancellationToken ct)
    {
        try
        {
            using var headReq = new HttpRequestMessage(HttpMethod.Head, downloadUrl);
            headReq.Headers.UserAgent.Clear();
            headReq.Headers.UserAgent.Add(new ProductInfoHeaderValue("BlackLightProgrammer-Setup", setupVersion));

            using var headResp = await _httpClient.SendAsync(headReq, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            if (!headResp.IsSuccessStatusCode)
            {
                return new RangeProbeResult(downloadUrl, fallbackTotalBytes, false);
            }

            var finalUrl = headResp.RequestMessage?.RequestUri?.AbsoluteUri ?? downloadUrl;
            var total = headResp.Content.Headers.ContentLength ?? fallbackTotalBytes;
            var supportsRanges = headResp.Headers.AcceptRanges != null &&
                                 headResp.Headers.AcceptRanges.Any(v =>
                                     string.Equals(v, "bytes", StringComparison.OrdinalIgnoreCase));

            return new RangeProbeResult(finalUrl, total, supportsRanges);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return new RangeProbeResult(downloadUrl, fallbackTotalBytes, false);
        }
    }

    private async Task DownloadParallelRangesAsync(
        string originalDownloadUrl,
        string initialFinalUrl,
        string destinationZipPath,
        string setupVersion,
        long totalBytes,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct)
    {
        using (var preAlloc = new FileStream(destinationZipPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
        {
            preAlloc.SetLength(totalBytes);
        }

        var chunks = new ConcurrentQueue<ChunkRange>();
        for (long start = 0; start < totalBytes; start += DefaultChunkSizeBytes)
        {
            var end = Math.Min(totalBytes - 1, start + DefaultChunkSizeBytes - 1);
            chunks.Enqueue(new ChunkRange(start, end));
        }

        var workerCount = Math.Min(DefaultMaxParallelStreams, chunks.Count);
        var activeUrl = initialFinalUrl;
        var urlLock = new object();
        var progressLock = new object();
        var stopwatch = Stopwatch.StartNew();
        long totalReceived = 0;
        long lastProgressTicks = 0;

        async Task RefreshUrlIfNeededAsync()
        {
            var refreshed = await TryProbeRangeSupportAsync(originalDownloadUrl, setupVersion, totalBytes, ct)
                .ConfigureAwait(false);
            lock (urlLock)
            {
                activeUrl = refreshed.FinalUrl;
            }
        }

        void ReportThrottled(bool force = false)
        {
            if (progress == null)
            {
                return;
            }

            var current = Interlocked.Read(ref totalReceived);
            var elapsedMs = stopwatch.ElapsedMilliseconds;
            lock (progressLock)
            {
                if (!force && elapsedMs - lastProgressTicks < 150)
                {
                    return;
                }

                lastProgressTicks = elapsedMs;
                var pct = force ? 100 : (int)Math.Min(99, Math.Max(0, (current * 100L) / totalBytes));
                var speed = current / Math.Max(0.05, stopwatch.Elapsed.TotalSeconds);
                progress.Report(new DownloadProgress(current, totalBytes, pct, speed));
            }
        }

        var workers = new Task[workerCount];
        for (var w = 0; w < workerCount; w++)
        {
            workers[w] = Task.Run(async () =>
            {
                var buffer = new byte[262144];
                using var fileStream = new FileStream(
                    destinationZipPath,
                    FileMode.Open,
                    FileAccess.Write,
                    FileShare.ReadWrite,
                    262144,
                    useAsync: false);

                while (chunks.TryDequeue(out var chunk))
                {
                    ct.ThrowIfCancellationRequested();

                    Exception? lastEx = null;
                    var completed = false;
                    for (var attempt = 1; attempt <= 3 && !completed; attempt++)
                    {
                        long writtenThisAttempt = 0;
                        try
                        {
                            string urlToUse;
                            lock (urlLock)
                            {
                                urlToUse = activeUrl;
                            }

                            using var req = new HttpRequestMessage(HttpMethod.Get, urlToUse);
                            req.Headers.UserAgent.Clear();
                            req.Headers.UserAgent.Add(new ProductInfoHeaderValue("BlackLightProgrammer-Setup", setupVersion));
                            req.Headers.Range = new RangeHeaderValue(chunk.Start, chunk.End);

                            using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
                                .ConfigureAwait(false);

                            if ((resp.StatusCode == HttpStatusCode.Forbidden ||
                                 resp.StatusCode == HttpStatusCode.NotFound ||
                                 resp.StatusCode == HttpStatusCode.Gone) &&
                                attempt < 3)
                            {
                                await RefreshUrlIfNeededAsync().ConfigureAwait(false);
                                continue;
                            }

                            resp.EnsureSuccessStatusCode();
                            if (resp.StatusCode != HttpStatusCode.PartialContent && chunk.Start > 0)
                            {
                                throw new IOException($"Server ignored Range header (HTTP {(int)resp.StatusCode}).");
                            }

                            using var contentStream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
                            fileStream.Position = chunk.Start;

                            var expectedLen = chunk.End - chunk.Start + 1;
                            while (writtenThisAttempt < expectedLen)
                            {
                                ct.ThrowIfCancellationRequested();
                                var toRead = (int)Math.Min(buffer.Length, expectedLen - writtenThisAttempt);
                                var read = await contentStream.ReadAsync(buffer, 0, toRead, ct).ConfigureAwait(false);
                                if (read <= 0)
                                {
                                    break;
                                }

                                fileStream.Write(buffer, 0, read);
                                writtenThisAttempt += read;
                                Interlocked.Add(ref totalReceived, read);
                                ReportThrottled();
                            }

                            if (writtenThisAttempt != expectedLen)
                            {
                                throw new IOException($"Incomplete range chunk [{chunk.Start}-{chunk.End}]: got {writtenThisAttempt}/{expectedLen} bytes.");
                            }

                            completed = true;
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            lastEx = ex;
                            if (writtenThisAttempt > 0)
                            {
                                Interlocked.Add(ref totalReceived, -writtenThisAttempt);
                            }

                            if (attempt < 3)
                            {
                                await Task.Delay(300 * attempt, ct).ConfigureAwait(false);
                            }
                        }
                    }

                    if (!completed)
                    {
                        throw lastEx ?? new IOException($"Failed to download chunk [{chunk.Start}-{chunk.End}].");
                    }
                }
            }, ct);
        }

        await Task.WhenAll(workers).ConfigureAwait(false);
        ReportThrottled(force: true);
    }

    private async Task DownloadSingleStreamAsync(
        string downloadUrl,
        string destinationZipPath,
        string setupVersion,
        long? knownTotalBytes,
        IProgress<DownloadProgress>? progress,
        CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
        request.Headers.UserAgent.Clear();
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("BlackLightProgrammer-Setup", setupVersion));

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength ?? knownTotalBytes;

        using var contentStream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var fileStream = new FileStream(destinationZipPath, FileMode.Create, FileAccess.Write, FileShare.None, 262144);

        var buffer = new byte[262144];
        long received = 0;
        long lastReportMs = -1000;
        var stopwatch = Stopwatch.StartNew();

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

            var elapsedMs = stopwatch.ElapsedMilliseconds;
            if (elapsedMs - lastReportMs >= 150)
            {
                lastReportMs = elapsedMs;
                var pct = totalBytes.HasValue && totalBytes.Value > 0
                    ? (int)Math.Min(99, Math.Max(0, (received * 100L) / totalBytes.Value))
                    : 0;
                var speed = received / Math.Max(0.05, stopwatch.Elapsed.TotalSeconds);
                progress?.Report(new DownloadProgress(received, totalBytes, pct, speed));
            }
        }

        var finalSpeed = received / Math.Max(0.05, stopwatch.Elapsed.TotalSeconds);
        progress?.Report(new DownloadProgress(received, totalBytes, 100, finalSpeed));
    }

    private sealed class RangeProbeResult
    {
        public RangeProbeResult(string finalUrl, long? contentLength, bool supportsRanges)
        {
            FinalUrl = finalUrl;
            ContentLength = contentLength;
            SupportsRanges = supportsRanges;
        }

        public string FinalUrl { get; }
        public long? ContentLength { get; }
        public bool SupportsRanges { get; }
    }

    private readonly struct ChunkRange
    {
        public ChunkRange(long start, long end)
        {
            Start = start;
            End = end;
        }

        public long Start { get; }
        public long End { get; }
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
