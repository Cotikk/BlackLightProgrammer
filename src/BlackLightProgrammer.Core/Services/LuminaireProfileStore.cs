using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Core.Services;

public sealed class LuminaireProfileStore
{
    public const string ProfileExtension = ".blp.json";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly object _syncLock = new();

    public LuminaireProfileStore(string profilesDirectory)
    {
        if (string.IsNullOrWhiteSpace(profilesDirectory))
        {
            throw new ArgumentException("Profiles directory is required.", nameof(profilesDirectory));
        }

        ProfilesDirectory = Path.GetFullPath(profilesDirectory);
    }

    public string ProfilesDirectory { get; }

    public IReadOnlyList<LuminaireProfile> LoadAll()
    {
        lock (_syncLock)
        {
            if (!Directory.Exists(ProfilesDirectory))
            {
                return Array.Empty<LuminaireProfile>();
            }

            var profiles = new List<LuminaireProfile>();
            foreach (var filePath in Directory.EnumerateFiles(ProfilesDirectory, $"*{ProfileExtension}", SearchOption.TopDirectoryOnly))
            {
                if (TryDeserializeProfileFile(filePath, out var profile) && profile is not null)
                {
                    profiles.Add(profile);
                }
            }

            return profiles
                .OrderByDescending(p => p.UpdatedAtUtc)
                .ThenBy(p => p.ProfileName, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
    }

    public LuminaireProfile? TryLoad(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId))
        {
            return null;
        }

        lock (_syncLock)
        {
            var path = GetProfilePath(profileId);
            return TryDeserializeProfileFile(path, out var profile) ? profile : null;
        }
    }

    public LuminaireProfile Save(LuminaireProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ValidateProfile(profile);

        lock (_syncLock)
        {
            Directory.CreateDirectory(ProfilesDirectory);

            var normalizedId = SanitizeProfileId(profile.ProfileId);
            if (string.IsNullOrWhiteSpace(normalizedId))
            {
                normalizedId = CreateUniqueProfileIdCore(profile.ProfileName);
            }

            var now = DateTimeOffset.UtcNow;
            var createdAt = profile.CreatedAtUtc == default ? now : profile.CreatedAtUtc;
            var updatedAt = profile.UpdatedAtUtc == default ? now : profile.UpdatedAtUtc;

            var normalized = profile with
            {
                SchemaVersion = LuminaireProfile.CurrentSchemaVersion,
                ProfileId = normalizedId,
                ProfileName = profile.ProfileName.Trim(),
                LuminaireFamily = profile.LuminaireFamily?.Trim() ?? string.Empty,
                LedBoardSpec = string.IsNullOrWhiteSpace(profile.LedBoardSpec) ? null : profile.LedBoardSpec.Trim(),
                Notes = string.IsNullOrWhiteSpace(profile.Notes) ? null : profile.Notes.Trim(),
                Parameters = new Dictionary<string, ParameterValue>(profile.Parameters, StringComparer.Ordinal),
                SelectedProgrammingFeatures = profile.SelectedProgrammingFeatures?.ToArray(),
                DefaultChangesSummary = profile.DefaultChangesSummary?.ToArray() ?? Array.Empty<LuminaireProfileChangeSummary>(),
                CreatedAtUtc = createdAt,
                UpdatedAtUtc = updatedAt
            };

            var targetPath = GetProfilePath(normalized.ProfileId);
            WriteJsonAtomically(targetPath, normalized);
            return normalized;
        }
    }

    public LuminaireProfile Duplicate(string sourceProfileId, string? newProfileName = null)
    {
        if (string.IsNullOrWhiteSpace(sourceProfileId))
        {
            throw new ArgumentException("Source profile ID is required.", nameof(sourceProfileId));
        }

        lock (_syncLock)
        {
            var sourcePath = GetProfilePath(sourceProfileId);
            if (!TryDeserializeProfileFile(sourcePath, out var source) || source is null)
            {
                throw new FileNotFoundException($"Profile '{sourceProfileId}' was not found.", sourcePath);
            }

            var copyName = string.IsNullOrWhiteSpace(newProfileName)
                ? $"{source.ProfileName} (Kopya)"
                : newProfileName.Trim();
            var newId = CreateUniqueProfileIdCore(copyName);
            var now = DateTimeOffset.UtcNow;

            var duplicated = source with
            {
                ProfileId = newId,
                ProfileName = copyName,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };

            return Save(duplicated);
        }
    }

    public bool Delete(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId))
        {
            return false;
        }

        lock (_syncLock)
        {
            var path = GetProfilePath(profileId);
            if (!File.Exists(path))
            {
                return false;
            }

            File.Delete(path);
            return true;
        }
    }

    public void ExportProfileToFile(LuminaireProfile profile, string destinationPath)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (string.IsNullOrWhiteSpace(destinationPath))
        {
            throw new ArgumentException("Destination path is required.", nameof(destinationPath));
        }

        ValidateProfile(profile);
        var fullDest = Path.GetFullPath(destinationPath);
        var parentDir = Path.GetDirectoryName(fullDest);
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        WriteJsonAtomically(fullDest, profile);
    }

    public int ExportAllToZip(string destinationZipPath)
    {
        if (string.IsNullOrWhiteSpace(destinationZipPath))
        {
            throw new ArgumentException("Destination zip path is required.", nameof(destinationZipPath));
        }

        lock (_syncLock)
        {
            var profiles = LoadAll();
            var fullZipPath = Path.GetFullPath(destinationZipPath);
            var parentDir = Path.GetDirectoryName(fullZipPath);
            if (!string.IsNullOrWhiteSpace(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            var tempZip = Path.Combine(
                parentDir ?? ProfilesDirectory,
                $".profiles-export-{Guid.NewGuid():N}.tmp");

            try
            {
                using (var archive = ZipFile.Open(tempZip, ZipArchiveMode.Create))
                {
                    foreach (var profile in profiles)
                    {
                        var entryName = $"{SanitizeProfileId(profile.ProfileId)}{ProfileExtension}";
                        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
                        using var entryStream = entry.Open();
                        using var writer = new StreamWriter(entryStream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                        writer.Write(JsonSerializer.Serialize(profile, SerializerOptions));
                    }
                }

                File.Move(tempZip, fullZipPath, overwrite: true);
                return profiles.Count;
            }
            finally
            {
                if (File.Exists(tempZip))
                {
                    File.Delete(tempZip);
                }
            }
        }
    }

    public IReadOnlyList<LuminaireProfile> ImportFromFile(string sourcePath, bool overwriteExisting = false)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            throw new ArgumentException("Source file path is required.", nameof(sourcePath));
        }

        var fullSource = Path.GetFullPath(sourcePath);
        if (!File.Exists(fullSource))
        {
            throw new FileNotFoundException($"Import file not found: '{fullSource}'.", fullSource);
        }

        lock (_syncLock)
        {
            var imported = new List<LuminaireProfile>();

            if (fullSource.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                using var archive = ZipFile.OpenRead(fullSource);
                foreach (var entry in archive.Entries)
                {
                    if (!entry.Name.EndsWith(ProfileExtension, StringComparison.OrdinalIgnoreCase) &&
                        !entry.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    using var stream = entry.Open();
                    using var reader = new StreamReader(stream, Encoding.UTF8);
                    var json = reader.ReadToEnd();
                    if (TryDeserializeProfileJson(json, out var parsed) && parsed is not null)
                    {
                        imported.Add(SaveImportedProfileCore(parsed, overwriteExisting));
                    }
                }

                if (imported.Count == 0)
                {
                    throw new InvalidOperationException("No valid .blp.json luminaire profiles were found in the selected ZIP archive.");
                }

                return imported;
            }

            var content = File.ReadAllText(fullSource, Encoding.UTF8);
            if (!TryDeserializeProfileJson(content, out var single) || single is null)
            {
                throw new InvalidOperationException("Selected file is not a valid BlackLightProgrammer luminaire profile (.blp.json).");
            }

            imported.Add(SaveImportedProfileCore(single, overwriteExisting));
            return imported;
        }
    }

    public string CreateUniqueProfileId(string preferredName, IEnumerable<string>? additionalExistingIds = null)
    {
        lock (_syncLock)
        {
            return CreateUniqueProfileIdCore(preferredName, additionalExistingIds);
        }
    }

    public string GetProfilePath(string profileId)
    {
        var sanitized = SanitizeProfileId(profileId);
        if (string.IsNullOrWhiteSpace(sanitized))
        {
            throw new ArgumentException("Profile ID is invalid.", nameof(profileId));
        }

        return Path.Combine(ProfilesDirectory, $"{sanitized}{ProfileExtension}");
    }

    public static string SanitizeProfileId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(raw.Length);
        var prevDash = false;
        foreach (var ch in raw.Trim())
        {
            var mapped = ch switch
            {
                'ç' or 'Ç' => 'c',
                'ğ' or 'Ğ' => 'g',
                'ı' or 'İ' => 'i',
                'ö' or 'Ö' => 'o',
                'ş' or 'Ş' => 's',
                'ü' or 'Ü' => 'u',
                _ => char.ToLowerInvariant(ch)
            };

            if ((mapped is >= 'a' and <= 'z') || (mapped is >= '0' and <= '9'))
            {
                sb.Append(mapped);
                prevDash = false;
            }
            else if (!prevDash && sb.Length > 0)
            {
                sb.Append('-');
                prevDash = true;
            }
        }

        var slug = sb.ToString().Trim('-');
        if (slug.Length > 64)
        {
            slug = slug[..64].TrimEnd('-');
        }

        return slug;
    }

    private LuminaireProfile SaveImportedProfileCore(LuminaireProfile incoming, bool overwriteExisting)
    {
        ValidateProfile(incoming);
        var candidateId = SanitizeProfileId(incoming.ProfileId);
        if (string.IsNullOrWhiteSpace(candidateId))
        {
            candidateId = CreateUniqueProfileIdCore(incoming.ProfileName);
        }
        else if (!overwriteExisting && File.Exists(GetProfilePath(candidateId)))
        {
            candidateId = CreateUniqueProfileIdCore(candidateId);
        }

        return Save(incoming with { ProfileId = candidateId });
    }

    private string CreateUniqueProfileIdCore(string preferredName, IEnumerable<string>? additionalExistingIds = null)
    {
        var baseSlug = SanitizeProfileId(preferredName);
        if (string.IsNullOrWhiteSpace(baseSlug))
        {
            baseSlug = "profile";
        }

        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(ProfilesDirectory))
        {
            foreach (var path in Directory.EnumerateFiles(ProfilesDirectory, $"*{ProfileExtension}", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(path);
                if (name.EndsWith(ProfileExtension, StringComparison.OrdinalIgnoreCase))
                {
                    existing.Add(name[..^ProfileExtension.Length]);
                }
            }
        }

        if (additionalExistingIds is not null)
        {
            foreach (var id in additionalExistingIds)
            {
                if (!string.IsNullOrWhiteSpace(id))
                {
                    existing.Add(id.Trim());
                }
            }
        }

        if (!existing.Contains(baseSlug))
        {
            return baseSlug;
        }

        for (var i = 2; i < 10_000; i++)
        {
            var candidate = $"{baseSlug}-{i}";
            if (!existing.Contains(candidate))
            {
                return candidate;
            }
        }

        return $"{baseSlug}-{Guid.NewGuid():N}"[..Math.Min(64, baseSlug.Length + 9)];
    }

    private static void ValidateProfile(LuminaireProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.ProfileName))
        {
            throw new ArgumentException("Profile name is required.", nameof(profile));
        }

        if (profile.DriverBinding is null ||
            string.IsNullOrWhiteSpace(profile.DriverBinding.BrandId) ||
            string.IsNullOrWhiteSpace(profile.DriverBinding.ModelId))
        {
            throw new ArgumentException("Profile driver binding (brandId and modelId) is required.", nameof(profile));
        }

        if (profile.Parameters is null)
        {
            throw new ArgumentException("Profile parameters dictionary is required.", nameof(profile));
        }
    }

    private static bool TryDeserializeProfileFile(string filePath, out LuminaireProfile? profile)
    {
        profile = null;
        try
        {
            if (!File.Exists(filePath))
            {
                return false;
            }

            var json = File.ReadAllText(filePath, Encoding.UTF8);
            return TryDeserializeProfileJson(json, out profile);
        }
        catch
        {
            return false;
        }
    }

    private static bool TryDeserializeProfileJson(string json, out LuminaireProfile? profile)
    {
        profile = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<LuminaireProfile>(json, SerializerOptions);
            if (parsed is null ||
                string.IsNullOrWhiteSpace(parsed.ProfileName) ||
                parsed.DriverBinding is null ||
                string.IsNullOrWhiteSpace(parsed.DriverBinding.BrandId) ||
                string.IsNullOrWhiteSpace(parsed.DriverBinding.ModelId) ||
                parsed.Parameters is null)
            {
                return false;
            }

            profile = parsed;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void WriteJsonAtomically(string targetPath, LuminaireProfile profile)
    {
        var directory = Path.GetDirectoryName(targetPath)
            ?? throw new InvalidOperationException("Target file directory cannot be resolved.");
        Directory.CreateDirectory(directory);

        var json = JsonSerializer.Serialize(profile, SerializerOptions);
        var tempPath = Path.Combine(directory, $".profile-{Guid.NewGuid():N}.tmp");

        try
        {
            File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }
}
