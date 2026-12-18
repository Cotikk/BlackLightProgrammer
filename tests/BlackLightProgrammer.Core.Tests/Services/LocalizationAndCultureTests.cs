using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;
using Xunit;

namespace BlackLightProgrammer.Core.Tests.Services;

public sealed class LocalizationAndCultureTests
{
    private static readonly XNamespace XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void StringsDictionaries_HaveExactKeyAndPlaceholderParity()
    {
        var repoRoot = FindRepoRoot();
        var enPath = Path.Combine(repoRoot, "src", "BlackLightProgrammer.App", "Resources", "Strings.en-US.xaml");
        var trPath = Path.Combine(repoRoot, "src", "BlackLightProgrammer.App", "Resources", "Strings.tr-TR.xaml");

        Assert.True(File.Exists(enPath), $"Missing English resource dictionary: {enPath}");
        Assert.True(File.Exists(trPath), $"Missing Turkish resource dictionary: {trPath}");

        var enMap = LoadStringDictionary(enPath);
        var trMap = LoadStringDictionary(trPath);

        var missingInTurkish = enMap.Keys.Except(trMap.Keys, StringComparer.Ordinal).ToArray();
        var extraInTurkish = trMap.Keys.Except(enMap.Keys, StringComparer.Ordinal).ToArray();

        Assert.True(missingInTurkish.Length == 0, "Keys missing in Strings.tr-TR.xaml: " + string.Join(", ", missingInTurkish));
        Assert.True(extraInTurkish.Length == 0, "Unexpected extra keys in Strings.tr-TR.xaml: " + string.Join(", ", extraInTurkish));

        foreach (var (key, enValue) in enMap)
        {
            var trValue = trMap[key];
            Assert.False(string.IsNullOrWhiteSpace(enValue), $"English string for '{key}' is empty.");
            Assert.False(string.IsNullOrWhiteSpace(trValue), $"Turkish string for '{key}' is empty.");

            var enPlaceholders = ExtractPlaceholders(enValue);
            var trPlaceholders = ExtractPlaceholders(trValue);
            Assert.Equal(enPlaceholders, trPlaceholders);
        }

        // User-verified glossary terminology checks.
        Assert.Equal("Aralık İçinde", trMap["Str_OutputWindowInRange"]);
        Assert.Equal("Aralık Dışında", trMap["Str_OutputWindowOutOfRange"]);
        Assert.Equal("Çalışma Aralığı (V–I)", trMap["Str_OutputWindowTitle"]);
        Assert.Equal("Dosyayı İçe Aktar...", trMap["Str_ImportVendorFile"]);
        Assert.Equal("Dosyayı Dışa Aktar...", trMap["Str_ExportVendorFile"]);
        Assert.Equal("Henüz Sürücü Okunmadı", trMap["Str_EmptyStateTitle"]);
    }

    [Fact]
    public void CoreServices_UnderTurkishCulture_RemainInvariantSafe()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;

        try
        {
            var trCulture = CultureInfo.GetCultureInfo("tr-TR");
            CultureInfo.CurrentCulture = trCulture;
            CultureInfo.CurrentUICulture = trCulture;

            Assert.True(SemanticVersion.TryParse("v0.2.0-beta.1", out var semVer));
            Assert.Equal("0.2.0-beta.1", semVer.ToNormalizedString());

            var schema = new DriverSchema(
                BrandId: "sosen",
                ModelId: "TEST-TR-100",
                ModelName: "Test Turkish Culture",
                SupportedTransports: new[] { TransportKind.SerialCom },
                Parameters: new[]
                {
                    new ParameterDescriptor(
                        Key: "output_current_ma",
                        Label: "Output Current",
                        Group: "Output",
                        Kind: ParameterKind.Numeric,
                        Unit: "mA",
                        Min: 200,
                        Max: 1050,
                        Step: 1,
                        EnumOptions: null,
                        ReadOnly: false,
                        DefaultValue: ParameterValue.FromNumber(700)),
                    new ParameterDescriptor(
                        Key: "dimming_vol_coef_k",
                        Label: "Dimming Coefficient",
                        Group: "Dimming",
                        Kind: ParameterKind.Numeric,
                        Unit: null,
                        Min: 0.5,
                        Max: 12.5,
                        Step: 0.5,
                        EnumOptions: null,
                        ReadOnly: false,
                        DefaultValue: ParameterValue.FromNumber(1.5)),
                    new ParameterDescriptor(
                        Key: "dali_id",
                        Label: "DALI ID",
                        Group: "DALI",
                        Kind: ParameterKind.Enum,
                        Unit: null,
                        Min: null,
                        Max: null,
                        Step: null,
                        EnumOptions: new[] { "ii_ID", "I_ALT" },
                        ReadOnly: false,
                        DefaultValue: ParameterValue.FromEnum("ii_ID"))
                });

            var baseline = new DriverSnapshot(
                BrandId: "sosen",
                ModelId: "TEST-TR-100",
                ReportedHardwareModelId: "test-tr-100",
                Values: new Dictionary<string, ParameterValue>(StringComparer.OrdinalIgnoreCase)
                {
                    ["OUTPUT_CURRENT_MA"] = ParameterValue.FromNumber(700),
                    ["dimming_vol_coef_k"] = ParameterValue.FromNumber(1.5),
                    ["DALI_ID"] = ParameterValue.FromEnum("ii_ID")
                },
                IsFromLiveRead: true);

            var proposed = new DriverSnapshot(
                BrandId: "sosen",
                ModelId: "TEST-TR-100",
                ReportedHardwareModelId: "test-tr-100",
                Values: new Dictionary<string, ParameterValue>(StringComparer.OrdinalIgnoreCase)
                {
                    ["output_current_ma"] = ParameterValue.FromNumber(850),
                    ["dimming_vol_coef_k"] = ParameterValue.FromNumber(2.5),
                    ["dali_id"] = ParameterValue.FromEnum("ii_ID")
                },
                IsFromLiveRead: false);

            var coordinator = new WriteSafetyCoordinator();
            var preflight = coordinator.BuildPreflight(schema, proposed, baseline);

            Assert.True(preflight.IsValid);
            Assert.False(preflight.HasModelMismatch);
            Assert.Equal(2, preflight.Diffs.Count);

            var comparison = coordinator.CompareReadback(schema, proposed, proposed);
            Assert.Empty(comparison.Mismatches);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    private static Dictionary<string, string> LoadStringDictionary(string path)
    {
        var doc = XDocument.Load(path);
        var root = doc.Root ?? throw new InvalidOperationException($"Empty XAML file: {path}");
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var element in root.Elements())
        {
            var key = element.Attribute(XamlNs + "Key")?.Value;
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            Assert.False(dict.ContainsKey(key), $"Duplicate x:Key '{key}' found in {path}.");
            dict[key] = element.Value;
        }

        return dict;
    }

    private static string[] ExtractPlaceholders(string template)
    {
        return Regex.Matches(template, @"\{(\d+)(?:[^}]*)\}")
            .Select(m => m.Value)
            .OrderBy(v => v, StringComparer.Ordinal)
            .ToArray();
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "BlackLightProgrammer.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate BlackLightProgrammer.sln from test base directory.");
    }
}
