using System.Runtime.ExceptionServices;
using System.Windows;
using BlackLightProgrammer.App.Services;
using BlackLightProgrammer.App.ViewModels;
using BlackLightProgrammer.App.Views;
using BlackLightProgrammer.Core.Models;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace BlackLightProgrammer.App.Tests;

public sealed class WattmeterCalibratorViewModelTests
{
    private static readonly string[] ExpectedCalibKeys =
    [
        "Str_CalibToggleButton",
        "Str_CalibToggleTooltip",
        "Str_CalibTitle",
        "Str_CalibMethodOnePoint",
        "Str_CalibMethodTwoPoint",
        "Str_CalibCurrentLabel",
        "Str_CalibMeasuredLabel",
        "Str_CalibTargetLabel",
        "Str_CalibRecommendedLabel",
        "Str_CalibBtnApply",
        "Str_CalibBtnApplyAndWrite",
        "Str_CalibBtnTransferProfile",
        "Str_CalibBtnClearHistory",
        "Str_CalibClampMinFormat",
        "Str_CalibClampMaxFormat",
        "Str_CalibTargetReachedFormat",
        "Str_CalibFormulaHint",
        "Str_CalibFormulaOnePointFormat",
        "Str_CalibFormulaTwoPointFormat",
        "Str_CalibHistoryHeader",
        "Str_CalibHistoryColTrial",
        "Str_CalibHistoryColCurrent",
        "Str_CalibHistoryColMeasured",
        "Str_CalibHistoryColError",
        "Str_CalibHistoryColMethod"
    ];

    [Fact]
    public void Calibrator_BindsSosenAndT4tpSchemas_HandlesCommaDecimalsAndTwoPointFlow()
    {
        RunOnStaThread(() =>
        {
            EnsureWpfAppInitialized();
            var originalLang = LocalizationService.CurrentLanguageCode;
            try
            {
                LocalizationService.ApplyLanguage(LocalizationService.TurkishCode);

                var editor = new ParameterEditorViewModel();
                var canWrite = false;
                var writeCalls = 0;
                double? transferredTarget = null;
                double? transferredMeasured = null;

                var calib = new WattmeterCalibratorViewModel(
                    editor,
                    canWriteDriver: () => canWrite,
                    writeDriverAsync: () =>
                    {
                        writeCalls++;
                        return Task.CompletedTask;
                    },
                    openSaveProfileWithCalibration: (tw, mw) =>
                    {
                        transferredTarget = tw;
                        transferredMeasured = mw;
                    });

                Assert.False(calib.HasOutputCurrentParameter);
                calib.ToggleOpenCommand.Execute(null);
                Assert.False(calib.IsOpen);

                var sosenSchema = CreateSchema("sosen", "SS-150", "output_current_ma", 900, 450, 1050, 1);
                editor.LoadSchema(sosenSchema);
                Assert.True(calib.HasOutputCurrentParameter);
                calib.ToggleOpenCommand.Execute(null);
                Assert.True(calib.IsOpen);
                Assert.Equal("900 mA", calib.CurrentMaDisplayText);

                // Comma decimal input (Turkish locale style)
                calib.TargetPowerText = "146,0";
                calib.MeasuredPowerText = "154,2";
                Assert.True(calib.HasRecommendation);
                Assert.False(calib.UsedTwoPointInterpolation);
                Assert.Equal("852 mA", calib.RecommendedMaText);
                Assert.Equal("-48 mA", calib.DeltaText);
                Assert.False(calib.CanApplyAndWrite);

                // Apply recommendation records trial #1 and clears measured input
                calib.ApplyRecommendedCommand.Execute(null);
                Assert.Equal(852, editor.OutputCurrentParameter!.NumberValue);
                Assert.Equal(string.Empty, calib.MeasuredPowerText);
                Assert.Single(calib.Trials);
                Assert.Equal("#1", calib.Trials[0].TrialLabel);

                // Second reading automatically upgrades to 2-point linear interpolation
                canWrite = true;
                calib.NotifyCanWriteChanged();
                calib.MeasuredPowerText = "146.8";
                Assert.True(calib.UsedTwoPointInterpolation);
                Assert.Equal("847 mA", calib.RecommendedMaText);
                Assert.True(calib.CanApplyAndWrite);

                calib.ApplyAndWriteCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                Assert.Equal(1, writeCalls);
                Assert.Equal(847, editor.OutputCurrentParameter!.NumberValue);
                Assert.Equal(2, calib.Trials.Count);

                // Target reached reading transfers cleanly to Save Profile callback
                calib.MeasuredPowerText = "146.1";
                Assert.True(calib.IsTargetReached);
                Assert.True(calib.CanTransferToSaveProfile);
                calib.TransferToSaveProfileCommand.Execute(null);
                Assert.Equal(146.0, transferredTarget);
                Assert.Equal(146.1, transferredMeasured);
                Assert.Equal(3, calib.Trials.Count);

                // Switching to a different model resets trial history and power fields
                var t4tpSchema = CreateSchema("t4tp", "IT-150", "cur.0", 700, 300, 1050, 5);
                editor.LoadSchema(t4tpSchema);
                Assert.True(calib.HasOutputCurrentParameter);
                Assert.Empty(calib.Trials);
                Assert.Equal(string.Empty, calib.TargetPowerText);
                Assert.Equal(string.Empty, calib.MeasuredPowerText);
                Assert.Equal("700 mA", calib.CurrentMaDisplayText);

                // Clearing editor closes calibrator and hides availability
                editor.Clear();
                Assert.False(calib.HasOutputCurrentParameter);
                Assert.False(calib.IsOpen);
            }
            finally
            {
                LocalizationService.ApplyLanguage(originalLang);
            }
        });
    }

    [Fact]
    public void SaveProfileDialogViewModel_PrefillsCalibrationPowers()
    {
        RunOnStaThread(() =>
        {
            EnsureWpfAppInitialized();
            var schema = CreateSchema("sosen", "SS-150", "output_current_ma", 847, 450, 1050, 1);

            var dlg = new SaveProfileDialogViewModel(
                schema,
                outputCurrentDisplay: "847 mA",
                defaultChangesCount: 1,
                seedProfile: null,
                existingFamilies: ["BAHAM"],
                prefillTargetPowerW: 146,
                prefillMeasuredPowerW: 146.1);

            Assert.Equal("146", dlg.TargetPowerText);
            Assert.Equal("146.1", dlg.MeasuredPowerText);
            Assert.Contains("146W", dlg.ProfileName);
        });
    }

    [Fact]
    public void CalibrationStringsAndPanel_LoadCleanlyInTurkishAndEnglish()
    {
        RunOnStaThread(() =>
        {
            EnsureWpfAppInitialized();
            var originalLang = LocalizationService.CurrentLanguageCode;
            var originalTheme = ThemeService.CurrentThemeMode;
            try
            {
                foreach (var lang in new[] { LocalizationService.TurkishCode, LocalizationService.EnglishCode })
                {
                    LocalizationService.ApplyLanguage(lang);
                    foreach (var key in ExpectedCalibKeys)
                    {
                        var value = Application.Current!.TryFindResource(key) as string;
                        Assert.False(string.IsNullOrWhiteSpace(value), $"Missing localization key '{key}' for '{lang}'.");
                    }
                }

                Assert.NotNull(Application.Current!.TryFindResource("Icon_Bolt"));

                ThemeService.ApplyTheme(ThemeService.LightMode);
                var lightPanel = new DynamicParameterPanel();
                lightPanel.Measure(new Size(1100, 760));

                ThemeService.ApplyTheme(ThemeService.DarkMode);
                var darkPanel = new DynamicParameterPanel();
                darkPanel.Measure(new Size(1100, 760));
            }
            finally
            {
                ThemeService.ApplyTheme(originalTheme);
                LocalizationService.ApplyLanguage(originalLang);
            }
        });
    }

    private static DriverSchema CreateSchema(
        string brandId,
        string modelId,
        string currentKey,
        double defaultMa,
        double minMa,
        double maxMa,
        double stepMa)
    {
        return new DriverSchema(
            BrandId: brandId,
            ModelId: modelId,
            ModelName: modelId,
            SupportedTransports: [TransportKind.SerialCom],
            Parameters:
            [
                new ParameterDescriptor(
                    currentKey,
                    "Output Current",
                    "Output",
                    ParameterKind.Numeric,
                    "mA",
                    minMa,
                    maxMa,
                    stepMa,
                    null,
                    false,
                    ParameterValue.FromNumber(defaultMa))
            ]);
    }

    private static void EnsureWpfAppInitialized()
    {
        if (Application.Current is null)
        {
            var app = new BlackLightProgrammer.App.App();
            app.InitializeComponent();
        }
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
        {
            ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }
}
