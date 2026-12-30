using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;

namespace BlackLightProgrammer.App.Services;

public sealed record LanguageOption(string Code, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public static partial class LocalizationService
{
    public const string EnglishCode = "en-US";
    public const string TurkishCode = "tr-TR";

    private const string TurkishDictionaryUriText =
        "pack://application:,,,/BlackLightProgrammer.App;component/Resources/Strings.tr-TR.xaml";
    private const string EnglishDictionaryMarker = "Strings.en-US.xaml";
    private const string TurkishDictionaryMarker = "Strings.tr-TR.xaml";

    private static readonly IReadOnlyDictionary<string, string> TurkishGroupTranslations =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Output"] = "Çıkış",
            ["Output Current"] = "Çıkış Akımı",
            ["Constant Lumen"] = "Sabit Lümen",
            ["Constant Lumen Output"] = "Sabit Lümen Çıkışı",
            ["End of Life"] = "Ömür Sonu",
            ["Driver Guard"] = "Sürücü Koruması",
            ["Adjustable DIM"] = "Ayarlanabilir Dim",
            ["PWM DIM"] = "PWM Dim",
            ["Tuning Factor"] = "Ayar Faktörü",
            ["Lamp Operating Time"] = "Lamba Çalışma Süresi",
            ["Emergency"] = "Acil Durum",
            ["Corridor"] = "Koridor",
            ["Configuration Lock"] = "Yapılandırma Kilidi",
            ["OEM Write Protection"] = "OEM Yazma Koruması",
            ["Dimming"] = "Dimleme",
            ["Timer Dimming"] = "Zamanlayıcı Dimleme",
            ["Timer"] = "Zamanlayıcı",
            ["Thermal Protection"] = "Termal Koruma",
            ["Operating Mode"] = "Çalışma Modu",
            ["Device Info"] = "Cihaz Bilgisi",
            ["Lifecycle & Info"] = "Ömür ve Bilgi",
            ["General"] = "Genel",
            ["Output Channels"] = "Çıkış Kanalları",
            ["Constant Current Output"] = "Sabit Akım Çıkışı",
            ["CLO"] = "CLO",
            ["DALI"] = "DALI"
        };

    private static readonly IReadOnlyDictionary<string, string> TurkishKeyLabelTranslations =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["output_current_ma"] = "Çıkış Akımı",
            ["output_current_min_ma"] = "Min. Çıkış Akımı",
            ["output_current_max_ma"] = "Maks. Çıkış Akımı",
            ["output_voltage_v"] = "Çıkış Gerilimi",
            ["output_voltage_min_v"] = "Min. Çıkış Gerilimi",
            ["output_voltage_max_v"] = "Maks. Çıkış Gerilimi",
            ["output_voltage_editable"] = "Gerilim Düzenlemeye İzin Ver",
            ["rated_power_w"] = "Nominal Güç",
            ["fade_time_s"] = "Yumuşak Geçiş Süresi",
            ["dimming_enable"] = "Dimlemeyi Etkinleştir",
            ["digital_dimming_enable"] = "Dijital Dimlemeyi Etkinleştir",
            ["const_current_output"] = "Sabit Akım Çıkışı",
            ["voltage_resistance_mode"] = "Gerilim / Direnç Modu",
            ["dimming_mode"] = "Dimleme Modu",
            ["dimming_logic"] = "Dimleme Mantığı",
            ["dimming_start_voltage_v"] = "Dimleme Başlangıç Gerilimi",
            ["dimming_end_voltage_v"] = "Dimleme Bitiş Gerilimi",
            ["dimming_start_level_pct"] = "Dimleme Başlangıç Seviyesi",
            ["dimming_end_level_pct"] = "Dimleme Bitiş Seviyesi",
            ["dimming_vol_coef_k"] = "Dimleme Gerilim Katsayısı (K)",
            ["dimming_curve"] = "Dimleme Eğrisi Önizleme",
            ["timer_enable"] = "Zamanlayıcı Dimlemeyi Etkinleştir",
            ["timer_mode"] = "Zamanlayıcı Modu",
            ["timer_exmode"] = "Genişletilmiş Zamanlayıcı Modu",
            ["timer_midnight_offset_min"] = "Gece Yarısı Kayması",
            ["timer_segment_count"] = "Zamanlayıcı Kademe Sayısı",
            ["timer_schedule"] = "Zamanlayıcı Dimleme Programı",
            ["thermal_enable"] = "Termal Korumayı Etkinleştir",
            ["thermal_mode"] = "Termal Koruma Modu",
            ["thermal_sensor"] = "Termal Sensör",
            ["thermal_logic"] = "Termal Koruma Mantığı",
            ["thermal_restore"] = "Termal Kurtarma",
            ["thermal_fade_start_c"] = "Güç Düşürme (Derating) Başlangıç Sıcaklığı",
            ["thermal_fade_mid_c"] = "Güç Düşürme Orta Sıcaklığı",
            ["thermal_fade_mid_level_pct"] = "Güç Düşürme Orta Seviyesi",
            ["thermal_fade_end_c"] = "Güç Düşürme Bitiş Sıcaklığı",
            ["thermal_fade_end_level_pct"] = "Güç Düşürme Bitiş Seviyesi",
            ["thermal_shutdown_c"] = "Termal Kapatma Sıcaklığı",
            ["ntc_valid_temperature_c"] = "NTC Geçerli Sıcaklık",
            ["otp_valid_temperature_c"] = "OTP Geçerli Sıcaklık",
            ["otp_int_trigger_c"] = "Dahili OTP Tetik Sıcaklığı",
            ["otp_int_recovery_c"] = "Dahili OTP Kurtarma Sıcaklığı",
            ["otp_int_derated_pct"] = "Dahili OTP Güç Düşürme (Derating) Seviyesi",
            ["clo_enable"] = "CLO Etkinleştir",
            ["clo_mileage_scale"] = "CLO Ömür Ölçeği",
            ["clo_curve"] = "CLO Telafi Eğrisi (kH -> %)",
            ["device_nick"] = "Cihaz Takma Adı",
            ["device_gtin"] = "GTIN",
            ["device_fw_version"] = "Yazılım Sürümü (FW)",
            ["device_hw_version"] = "Donanım Sürümü (HW)",
            ["device_basic_code"] = "Temel Model Kodu",
            ["device_interface_type"] = "Arayüz Tipi",
            ["operating_mode"] = "Çalışma Modu",
            ["opmode"] = "Çalışma Modu"
        };

    private static readonly IReadOnlyDictionary<string, string> TurkishExactLabelTranslations =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Operating Mode"] = "Çalışma Modu",
            ["Enable Digital Dimming"] = "Dijital Dimlemeyi Etkinleştir",
            ["Constant Current Output"] = "Sabit Akım Çıkışı",
            ["Voltage / Resistance Mode"] = "Gerilim / Direnç Modu",
            ["Power-On Level"] = "Açılış Seviyesi",
            ["System Failure Level"] = "Sistem Hatası Seviyesi",
            ["DALI Dimming Curve"] = "DALI Dimleme Eğrisi",
            ["Output Response Time Level"] = "Çıkış Tepki Süresi Seviyesi",
            ["Soft Fade Time"] = "Yumuşak Geçiş Süresi",
            ["Dimming Mode"] = "Dimleme Modu",
            ["Dimming Logic"] = "Dimleme Mantığı",
            ["End-of-Life Warning (EOL)"] = "Ömür Sonu Uyarısı (EOL)",
            ["Hardware Identity Code"] = "Donanım Kimlik Kodu",
            ["MCU / Chip Code"] = "MCU / Çip Kodu",
            ["DALI Device ID (DDID)"] = "DALI Cihaz Kimliği (DDID)",
            ["DALI Manufacturer ID (DMID)"] = "DALI Üretici Kimliği (DMID)",
            ["Rated Power"] = "Nominal Güç",
            ["Rated Min Current"] = "Min. Nominal Akım",
            ["Rated Max Current"] = "Maks. Nominal Akım",
            ["Enable"] = "Etkin",
            ["Current"] = "Akım",
            ["Voltage"] = "Gerilim",
            ["Power"] = "Güç",
            ["Load Power"] = "Yük Gücü",
            ["Min Dim Lvl"] = "Min. Dim Seviyesi",
            ["Min Dim Level"] = "Min. Dim Seviyesi",
            ["Time"] = "Çalışma Süresi",
            ["Operating Time"] = "Çalışma Süresi",
            ["Output Level"] = "Çıkış Seviyesi",
            ["End of Life"] = "Ömür Sonu",
            ["Lifetime"] = "Ömür",
            ["Start Level"] = "Başlangıç Seviyesi",
            ["End Level"] = "Bitiş Seviyesi",
            ["Fade Time"] = "Geçiş Süresi",
            ["Switch-On Level"] = "Açılış Seviyesi",
            ["Power On Level"] = "Açılış Seviyesi",
            ["Failure Level"] = "Arıza Seviyesi"
        };

    private static readonly IReadOnlyDictionary<string, (string Tr, string En)> FeatureCodeTranslations =
        new Dictionary<string, (string Tr, string En)>(StringComparer.OrdinalIgnoreCase)
        {
            ["om"] = ("Çalışma Modu", "Operating Mode"),
            ["cur"] = ("Çıkış Akımı", "Output Current"),
            ["clm"] = ("Sabit Lümen", "Constant Lumen"),
            ["eol"] = ("Ömür Sonu", "End of Life"),
            ["dgd"] = ("Sürücü Koruması", "Driver Guard"),
            ["adj"] = ("Ayarlanabilir Dim", "Adjustable Dim"),
            ["pwm"] = ("PWM Dim", "PWM Dim"),
            ["tuf"] = ("Ayar Faktörü", "Tuning Factor"),
            ["ops"] = ("Çalışma Süresi", "Operating Time"),
            ["emg"] = ("Acil Durum", "Emergency"),
            ["cor"] = ("Koridor", "Corridor"),
            ["key"] = ("Yapılandırma Kilidi", "Configuration Lock"),
            ["clk"] = ("Yapılandırma Kilidi", "Configuration Lock"),
            ["owp"] = ("OEM Koruması", "OEM Protection"),
            ["dim"] = ("Dimleme", "Dimming"),
            ["tmr"] = ("Zamanlayıcı", "Timer"),
            ["t4t"] = ("T4T", "T4T"),
            ["dali"] = ("DALI", "DALI")
        };

    public static IReadOnlyList<LanguageOption> SupportedLanguages { get; } =
    [
        new LanguageOption(EnglishCode, "English (en-US)"),
        new LanguageOption(TurkishCode, "Türkçe (tr-TR)")
    ];

    public static string CurrentLanguageCode { get; private set; } = EnglishCode;

    public static CultureInfo CurrentUiCulture { get; private set; } = CultureInfo.GetCultureInfo(EnglishCode);

    public static bool IsTurkish =>
        string.Equals(CurrentLanguageCode, TurkishCode, StringComparison.OrdinalIgnoreCase);

    public static event EventHandler? LanguageChanged;

    public static string ResolveInitialLanguageCode(string? savedLanguageCode)
    {
        if (!string.IsNullOrWhiteSpace(savedLanguageCode))
        {
            var trimmed = savedLanguageCode.Trim();
            if (trimmed.StartsWith("tr", StringComparison.OrdinalIgnoreCase))
            {
                return TurkishCode;
            }

            if (trimmed.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            {
                return EnglishCode;
            }
        }

        var osUiName = CultureInfo.CurrentUICulture.Name;
        if (string.IsNullOrWhiteSpace(osUiName))
        {
            osUiName = CultureInfo.InstalledUICulture.Name;
        }

        return osUiName.StartsWith("tr", StringComparison.OrdinalIgnoreCase)
            ? TurkishCode
            : EnglishCode;
    }

    public static void ApplyLanguage(string? languageCode)
    {
        var resolved = ResolveInitialLanguageCode(languageCode);
        CurrentLanguageCode = resolved;

        var uiCulture = CultureInfo.GetCultureInfo(resolved);
        CurrentUiCulture = uiCulture;
        CultureInfo.DefaultThreadCurrentUICulture = uiCulture;

        var merged = Application.Current?.Resources.MergedDictionaries;
        if (merged is not null)
        {
            for (var i = merged.Count - 1; i >= 0; i--)
            {
                var src = merged[i].Source?.OriginalString;
                if (!string.IsNullOrWhiteSpace(src) &&
                    src.Contains(TurkishDictionaryMarker, StringComparison.OrdinalIgnoreCase))
                {
                    merged.RemoveAt(i);
                }
            }

            if (string.Equals(resolved, TurkishCode, StringComparison.OrdinalIgnoreCase))
            {
                var trDict = new ResourceDictionary
                {
                    Source = new Uri(TurkishDictionaryUriText, UriKind.Absolute)
                };

                var englishIndex = -1;
                for (var i = 0; i < merged.Count; i++)
                {
                    var src = merged[i].Source?.OriginalString;
                    if (!string.IsNullOrWhiteSpace(src) &&
                        src.Contains(EnglishDictionaryMarker, StringComparison.OrdinalIgnoreCase))
                    {
                        englishIndex = i;
                        break;
                    }
                }

                // Place tr-TR right after en-US so tr-TR overrides en-US while preserving en-US fallback.
                if (englishIndex >= 0 && englishIndex + 1 <= merged.Count)
                {
                    merged.Insert(englishIndex + 1, trDict);
                }
                else
                {
                    merged.Add(trDict);
                }
            }
        }

        LanguageChanged?.Invoke(null, EventArgs.Empty);
    }

    public static string TranslateGroupName(string groupName)
    {
        if (!IsTurkish || string.IsNullOrWhiteSpace(groupName))
        {
            return groupName;
        }

        return TurkishGroupTranslations.TryGetValue(groupName.Trim(), out var translated)
            ? translated
            : groupName;
    }

    public static string TranslateParameterLabel(string parameterKey, string fallbackLabel)
    {
        if (!IsTurkish)
        {
            return fallbackLabel;
        }

        if (!string.IsNullOrWhiteSpace(parameterKey))
        {
            var trimmedKey = parameterKey.Trim();
            if (TurkishKeyLabelTranslations.TryGetValue(trimmedKey, out var byKey))
            {
                return byKey;
            }

            var stageMatch = TimerStageRegex().Match(trimmedKey);
            if (stageMatch.Success)
            {
                var stageNum = stageMatch.Groups["num"].Value;
                var suffix = stageMatch.Groups["suffix"].Value.ToLowerInvariant();
                return suffix switch
                {
                    "hours" => $"Kademe {stageNum} Süre",
                    "level_pct" => $"Kademe {stageNum} Seviye",
                    "cct_k" => $"Kademe {stageNum} Renk Sıcaklığı (CCT)",
                    _ => fallbackLabel
                };
            }
        }

        if (!string.IsNullOrWhiteSpace(fallbackLabel))
        {
            var trimmedLabel = fallbackLabel.Trim();
            if (TurkishExactLabelTranslations.TryGetValue(trimmedLabel, out var byLabel))
            {
                return byLabel;
            }

            var indexedMatch = IndexedParameterLabelRegex().Match(trimmedLabel);
            if (indexedMatch.Success)
            {
                var prefix = indexedMatch.Groups["prefix"].Value;
                var num = indexedMatch.Groups["num"].Value;
                return prefix.ToLowerInvariant() switch
                {
                    "operating time" => $"Çalışma Süresi {num}",
                    "output level" => $"Çıkış Seviyesi {num}",
                    "time" => $"Süre {num}",
                    "level" => $"Seviye {num}",
                    _ => fallbackLabel
                };
            }
        }

        return fallbackLabel;
    }

    public static string TranslateFeatureCode(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return string.Empty;
        }

        var trimmed = code.Trim();
        if (FeatureCodeTranslations.TryGetValue(trimmed, out var pair))
        {
            return IsTurkish ? pair.Tr : pair.En;
        }

        return trimmed.ToUpperInvariant();
    }

    [GeneratedRegex(@"^timer_stage_(?<num>\d+)_(?<suffix>hours|level_pct|cct_k)$", RegexOptions.IgnoreCase)]
    private static partial Regex TimerStageRegex();

    [GeneratedRegex(@"^(?<prefix>Operating Time|Output Level|Time|Level)\s+(?<num>\d+)$", RegexOptions.IgnoreCase)]
    private static partial Regex IndexedParameterLabelRegex();
}
