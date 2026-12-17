using System.Globalization;
using System.Windows;

namespace BlackLightProgrammer.App.Services;

internal static class AppStrings
{
    public static string Get(string key)
    {
        if (Application.Current?.TryFindResource(key) is string resourceValue)
        {
            return resourceValue;
        }

        return key;
    }

    public static string Format(string key, params object?[] args) =>
        string.Format(LocalizationService.CurrentUiCulture, Get(key), args);
}
