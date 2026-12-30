using System.Windows;
using Microsoft.Win32;

namespace BlackLightProgrammer.App.Services;

public sealed record ThemeOption(string Mode, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public static class ThemeService
{
    public const string SystemMode = "System";
    public const string LightMode = "Light";
    public const string DarkMode = "Dark";
    public const string WarmStoneMode = "WarmStone";
    public const string TechBlueMode = "TechBlue";
    public const string DualToneMode = "DualTone";

    private const string LightPaletteMarker = "Theme.Palette.Light.xaml";
    private const string DarkPaletteUriText =
        "pack://application:,,,/BlackLightProgrammer.App;component/Resources/Theme.Palette.Dark.xaml";
    private const string WarmStonePaletteUriText =
        "pack://application:,,,/BlackLightProgrammer.App;component/Resources/Theme.Palette.WarmStone.xaml";
    private const string TechBluePaletteUriText =
        "pack://application:,,,/BlackLightProgrammer.App;component/Resources/Theme.Palette.TechBlue.xaml";
    private const string DualTonePaletteUriText =
        "pack://application:,,,/BlackLightProgrammer.App;component/Resources/Theme.Palette.DualTone.xaml";

    private static readonly string[] OverridePaletteMarkers =
    [
        "Theme.Palette.Dark.xaml",
        "Theme.Palette.WarmStone.xaml",
        "Theme.Palette.TechBlue.xaml",
        "Theme.Palette.DualTone.xaml"
    ];

    public static string CurrentThemeMode { get; private set; } = LightMode;

    public static bool IsDarkActive { get; private set; }

    public static event EventHandler? ThemeChanged;

    public static IReadOnlyList<ThemeOption> BuildLocalizedOptions() =>
    [
        new ThemeOption(SystemMode, AppStrings.Get("Str_ThemeSystem")),
        new ThemeOption(LightMode, AppStrings.Get("Str_ThemeLight")),
        new ThemeOption(DarkMode, AppStrings.Get("Str_ThemeDark")),
        new ThemeOption(WarmStoneMode, AppStrings.Get("Str_ThemeWarmStone")),
        new ThemeOption(TechBlueMode, AppStrings.Get("Str_ThemeTechBlue")),
        new ThemeOption(DualToneMode, AppStrings.Get("Str_ThemeDualTone"))
    ];

    public static string NormalizeThemeMode(string? savedMode)
    {
        if (string.IsNullOrWhiteSpace(savedMode))
        {
            return SystemMode;
        }

        var trimmed = savedMode.Trim();
        if (trimmed.Equals(DarkMode, StringComparison.OrdinalIgnoreCase))
        {
            return DarkMode;
        }

        if (trimmed.Equals(LightMode, StringComparison.OrdinalIgnoreCase))
        {
            return LightMode;
        }

        if (trimmed.Equals(WarmStoneMode, StringComparison.OrdinalIgnoreCase))
        {
            return WarmStoneMode;
        }

        if (trimmed.Equals(TechBlueMode, StringComparison.OrdinalIgnoreCase))
        {
            return TechBlueMode;
        }

        if (trimmed.Equals(DualToneMode, StringComparison.OrdinalIgnoreCase))
        {
            return DualToneMode;
        }

        return SystemMode;
    }

    public static bool DetectWindowsDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                writable: false);
            var raw = key?.GetValue("AppsUseLightTheme");
            if (raw is int intVal)
            {
                return intVal == 0;
            }
        }
        catch
        {
            // Fall back to light mode if registry access fails.
        }

        return false;
    }

    public static void ApplyTheme(string? requestedMode)
    {
        var normalized = NormalizeThemeMode(requestedMode);
        string? overrideUri = null;
        var useDark = false;

        switch (normalized)
        {
            case DarkMode:
                useDark = true;
                overrideUri = DarkPaletteUriText;
                break;
            case WarmStoneMode:
                overrideUri = WarmStonePaletteUriText;
                break;
            case TechBlueMode:
                overrideUri = TechBluePaletteUriText;
                break;
            case DualToneMode:
                overrideUri = DualTonePaletteUriText;
                break;
            case LightMode:
                overrideUri = null;
                break;
            default:
                useDark = DetectWindowsDarkMode();
                overrideUri = useDark ? DarkPaletteUriText : null;
                break;
        }

        CurrentThemeMode = normalized;
        IsDarkActive = useDark;

        var merged = Application.Current?.Resources.MergedDictionaries;
        if (merged is not null)
        {
            for (var i = merged.Count - 1; i >= 0; i--)
            {
                var src = merged[i].Source?.OriginalString;
                if (!string.IsNullOrWhiteSpace(src) &&
                    OverridePaletteMarkers.Any(m => src.Contains(m, StringComparison.OrdinalIgnoreCase)))
                {
                    merged.RemoveAt(i);
                }
            }

            if (overrideUri is not null)
            {
                var insertIndex = 0;
                for (var i = 0; i < merged.Count; i++)
                {
                    var src = merged[i].Source?.OriginalString;
                    if (!string.IsNullOrWhiteSpace(src) &&
                        src.Contains(LightPaletteMarker, StringComparison.OrdinalIgnoreCase))
                    {
                        insertIndex = i + 1;
                        break;
                    }
                }

                merged.Insert(insertIndex, new ResourceDictionary
                {
                    Source = new Uri(overrideUri, UriKind.Absolute)
                });
            }
        }

        ThemeChanged?.Invoke(null, EventArgs.Empty);
    }
}
