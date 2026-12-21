using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.App.Services;

public sealed record AppSettings(
    string? LastBrandId = null,
    string? LastPortId = null,
    TransportKind? LastTransportKind = null,
    bool IsCaptureConsoleExpanded = true,
    double WindowWidth = 1280,
    double WindowHeight = 720,
    IReadOnlyList<string>? FavoriteModelIds = null,
    bool AutoCheckUpdatesOnStartup = true,
    bool ConfirmBeforeWrite = false,
    bool PlaySoundOnWriteComplete = true,
    string? LanguageCode = null,
    bool AllowManualBrandSelection = false,
    bool AutoConnectSingleProgrammer = true,
    string? ThemeMode = null);

public sealed class AppSettingsService
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _settingsFilePath;
    private readonly object _syncLock = new();

    public AppSettingsService(string? baseDirectory = null)
    {
        var rootDir = string.IsNullOrWhiteSpace(baseDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BlackLightProgrammer")
            : Path.GetFullPath(baseDirectory);

        BaseDirectory = rootDir;
        _settingsFilePath = Path.Combine(rootDir, "app-settings.json");
        PortBindingsFilePath = Path.Combine(rootDir, "port-bindings.json");
        ProfilesDirectory = Path.Combine(rootDir, "profiles");
    }

    public string BaseDirectory { get; }

    public string PortBindingsFilePath { get; }

    public string ProfilesDirectory { get; }

    public AppSettings Load()
    {
        lock (_syncLock)
        {
            try
            {
                if (!File.Exists(_settingsFilePath))
                {
                    return new AppSettings();
                }

                var json = File.ReadAllText(_settingsFilePath);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return new AppSettings();
                }

                return JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions) ?? new AppSettings();
            }
            catch
            {
                return new AppSettings();
            }
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        lock (_syncLock)
        {
            Directory.CreateDirectory(BaseDirectory);

            var json = JsonSerializer.Serialize(settings, SerializerOptions);
            var tempPath = Path.Combine(
                BaseDirectory,
                $".app-settings.{Guid.NewGuid():N}.tmp");

            try
            {
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, _settingsFilePath, overwrite: true);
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
}
