using System.Globalization;
using System.Text.Json.Serialization;

namespace BlackLightProgrammer.Core.Models;

public readonly record struct SemanticVersion(
    int Major,
    int Minor,
    int Patch,
    string? PreRelease = null) : IComparable<SemanticVersion>
{
    public static bool TryParse(string? raw, out SemanticVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var cleaned = raw.Trim().TrimStart('v', 'V');
        var plusIdx = cleaned.IndexOf('+');
        if (plusIdx >= 0)
        {
            cleaned = cleaned[..plusIdx];
        }

        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return false;
        }

        string corePart;
        string? preRelease = null;
        var dashIdx = cleaned.IndexOf('-');
        if (dashIdx >= 0)
        {
            corePart = cleaned[..dashIdx];
            preRelease = cleaned[(dashIdx + 1)..];
            if (string.IsNullOrWhiteSpace(preRelease))
            {
                return false;
            }
        }
        else
        {
            corePart = cleaned;
        }

        var segments = corePart.Split('.');
        if (segments.Length is < 2 or > 4)
        {
            return false;
        }

        if (!int.TryParse(segments[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major))
        {
            return false;
        }

        if (!int.TryParse(segments[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor))
        {
            return false;
        }

        var patch = 0;
        if (segments.Length >= 3 &&
            !int.TryParse(segments[2], NumberStyles.None, CultureInfo.InvariantCulture, out patch))
        {
            return false;
        }

        version = new SemanticVersion(major, minor, patch, preRelease);
        return true;
    }

    public string ToNormalizedString() =>
        PreRelease is null
            ? $"{Major}.{Minor}.{Patch}"
            : $"{Major}.{Minor}.{Patch}-{PreRelease}";

    public int CompareTo(SemanticVersion other)
    {
        var c = Major.CompareTo(other.Major);
        if (c != 0)
        {
            return c;
        }

        c = Minor.CompareTo(other.Minor);
        if (c != 0)
        {
            return c;
        }

        c = Patch.CompareTo(other.Patch);
        if (c != 0)
        {
            return c;
        }

        if (PreRelease is null && other.PreRelease is null)
        {
            return 0;
        }

        if (PreRelease is null)
        {
            return 1;
        }

        if (other.PreRelease is null)
        {
            return -1;
        }

        var leftParts = PreRelease.Split('.');
        var rightParts = other.PreRelease.Split('.');
        var count = Math.Min(leftParts.Length, rightParts.Length);
        for (var i = 0; i < count; i++)
        {
            var leftIsNum = int.TryParse(leftParts[i], NumberStyles.None, CultureInfo.InvariantCulture, out var leftNum);
            var rightIsNum = int.TryParse(rightParts[i], NumberStyles.None, CultureInfo.InvariantCulture, out var rightNum);

            if (leftIsNum && rightIsNum)
            {
                var numCmp = leftNum.CompareTo(rightNum);
                if (numCmp != 0)
                {
                    return numCmp;
                }
            }
            else if (leftIsNum != rightIsNum)
            {
                return leftIsNum ? -1 : 1;
            }
            else
            {
                var strCmp = string.CompareOrdinal(leftParts[i], rightParts[i]);
                if (strCmp != 0)
                {
                    return strCmp;
                }
            }
        }

        return leftParts.Length.CompareTo(rightParts.Length);
    }

    public static bool operator <(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) < 0;
    public static bool operator >(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) > 0;
    public static bool operator <=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) <= 0;
    public static bool operator >=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) >= 0;
}

public sealed record UpdateManifest(
    [property: JsonPropertyName("schemaVersion")] int SchemaVersion,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("runtimeFingerprint")] string RuntimeFingerprint,
    [property: JsonPropertyName("vendorsFingerprint")] string VendorsFingerprint,
    [property: JsonPropertyName("appUpdateAssetName")] string AppUpdateAssetName,
    [property: JsonPropertyName("fullAssetName")] string FullAssetName,
    [property: JsonPropertyName("appFiles")] Dictionary<string, string> AppFiles);

public enum UpdatePackageKind
{
    AppDelta,
    FullPackage
}

public enum UpdateCheckStatus
{
    UpToDate,
    UpdateAvailable,
    NoReleasesFound,
    Error
}

public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    string CurrentVersion,
    string? LatestVersion = null,
    string? ReleaseTitle = null,
    string? ReleaseNotes = null,
    string? ReleaseHtmlUrl = null,
    UpdatePackageKind PackageKind = UpdatePackageKind.FullPackage,
    string? DownloadUrl = null,
    string? AssetName = null,
    long DownloadSizeBytes = 0,
    int ChangedFileCount = 0,
    UpdateManifest? RemoteManifest = null,
    string? ErrorMessage = null);

public sealed record UpdateDownloadProgress(
    long BytesReceived,
    long? TotalBytes,
    int Percentage,
    string StageMessage);

public sealed record PreparedUpdate(
    string Version,
    string StagingDirectory,
    string TargetDirectory,
    string UpdaterScriptPath,
    int FilesToUpdateCount,
    UpdatePackageKind PackageKind);
