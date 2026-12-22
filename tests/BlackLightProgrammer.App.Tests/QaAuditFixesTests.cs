using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using BlackLightProgrammer.App.Services;
using BlackLightProgrammer.App.ViewModels;
using BlackLightProgrammer.App.Views;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;
using Xunit;

namespace BlackLightProgrammer.App.Tests;

public sealed class QaAuditFixesTests
{
    private static readonly string[] NewResourceKeys =
    [
        "Str_EmptyStateOpenProfiles",
        "Str_ProfileStatusLoadingFormat",
        "Str_ProfileAutoDisconnectedTooltip",
        "Str_PortPlaceholderNone",
        "Str_OptionsNoPortHint",
        "Str_ConnPortsEmpty",
        "Str_CaptureEmptyState",
        "Str_SettingsOpenFolder"
    ];

    [Fact]
    public void LocalizationService_TranslatesSosenDimmingLabelsInTurkish()
    {
        var originalLang = LocalizationService.CurrentLanguageCode;
        try
        {
            LocalizationService.ApplyLanguage(LocalizationService.TurkishCode);

            Assert.Equal("Dijital Dimlemeyi Etkinleştir", LocalizationService.TranslateParameterLabel("digital_dimming_enable", "Enable Digital Dimming"));
            Assert.Equal("Sabit Akım Çıkışı", LocalizationService.TranslateParameterLabel("const_current_output", "Constant Current Output"));
            Assert.Equal("Gerilim / Direnç Modu", LocalizationService.TranslateParameterLabel("voltage_resistance_mode", "Voltage / Resistance Mode"));
        }
        finally
        {
            LocalizationService.ApplyLanguage(originalLang);
        }
    }

    [Fact]
    public void NewQaPolishKeys_ExistInTurkishAndEnglish_AndDialogsMeasureCleanly()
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
                    foreach (var key in NewResourceKeys)
                    {
                        var val = Application.Current!.TryFindResource(key) as string;
                        Assert.False(string.IsNullOrWhiteSpace(val), $"Missing key '{key}' for '{lang}'.");
                    }
                }

                var schema = new DriverSchema(
                    BrandId: "sosen",
                    ModelId: "SS-240",
                    ModelName: "SS-240",
                    SupportedTransports: [TransportKind.SerialCom],
                    Parameters:
                    [
                        new ParameterDescriptor("output_current_ma", "Output Current", "Output", ParameterKind.Numeric, "mA", 100, 1050, 1, null, false, ParameterValue.FromNumber(700)),
                        new ParameterDescriptor("dimming_curve", "Dimming Curve", "Dimming", ParameterKind.Curve, "%", 0, 100, null, null, true, ParameterValue.FromCurve([new CurvePoint(0, 0), new CurvePoint(10, 100)]))
                    ]);

                var editor = new ParameterEditorViewModel();
                editor.LoadSchema(schema);

                foreach (var theme in new[] { ThemeService.LightMode, ThemeService.DarkMode })
                {
                    ThemeService.ApplyTheme(theme);

                    var saveVm = new SaveProfileDialogViewModel(schema, "700 mA", 0, null, ["BAHAM"]);
                    var saveDialog = new SaveProfileDialog(saveVm);
                    var saveContent = (UIElement)saveDialog.Content;
                    saveContent.Measure(new Size(640, 800));
                    Assert.True(saveContent.DesiredSize.Width > 200);
                    Assert.True(saveContent.DesiredSize.Height > 200);

                    var detailsDialog = new ModelDetailsDialog(editor);
                    var detailsContent = (UIElement)detailsDialog.Content;
                    detailsContent.Measure(new Size(640, 520));
                    Assert.True(detailsContent.DesiredSize.Width > 200);
                    Assert.True(detailsContent.DesiredSize.Height > 150);
                }
            }
            finally
            {
                ThemeService.ApplyTheme(originalTheme);
                LocalizationService.ApplyLanguage(originalLang);
            }
        });
    }

    [Fact]
    public void CurvePreviewControl_ReattachesDataContextAcrossUnloadedLoadedCycle()
    {
        RunOnStaThread(() =>
        {
            EnsureWpfAppInitialized();

            var descriptor = new ParameterDescriptor(
                "dimming_curve",
                "Dimming Curve",
                "Dimming",
                ParameterKind.Curve,
                "%",
                0,
                100,
                null,
                null,
                true,
                ParameterValue.FromCurve([new CurvePoint(0, 0), new CurvePoint(10, 100)]));
            var item = new ParameterItemViewModel(descriptor, () => { });

            var control = new CurvePreviewControl
            {
                DataContext = item,
                Width = 360,
                Height = 280
            };

            control.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            try
            {
                control.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                control.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));

                var boundField = typeof(CurvePreviewControl).GetField("_boundItem", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                Assert.NotNull(boundField);
                Assert.Same(item, boundField.GetValue(control));
            }
            finally
            {
                control.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            }
        });
    }

    [Fact]
    public void OutputOperatingWindowControl_ReattachesDataContextAcrossUnloadedLoadedCycle()
    {
        RunOnStaThread(() =>
        {
            EnsureWpfAppInitialized();

            var current = new ParameterItemViewModel(
                new ParameterDescriptor("output_current_ma", "Current", "Output", ParameterKind.Numeric, "mA", 100, 1050, 1, null, false, ParameterValue.FromNumber(700)),
                () => { });
            var voltage = new ParameterItemViewModel(
                new ParameterDescriptor("output_voltage_v", "Voltage", "Output", ParameterKind.Numeric, "V", 171, 343, 1, null, false, ParameterValue.FromNumber(228)),
                () => { });
            var vm = new OutputOperatingWindowViewModel(current, voltage, null, null, null, null, null, null);

            var control = new OutputOperatingWindowControl
            {
                DataContext = vm,
                Width = 420,
                Height = 320
            };

            control.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            try
            {
                control.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                control.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));

                var boundField = typeof(OutputOperatingWindowControl).GetField("_boundVm", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                Assert.NotNull(boundField);
                Assert.Same(vm, boundField.GetValue(control));
            }
            finally
            {
                control.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            }
        });
    }

    [Fact]
    public void MainViewModel_RadioTabPropertiesAndCatalogEmptyGuardWorkCorrectly()
    {
        RunOnStaThread(() =>
        {
            EnsureWpfAppInitialized();
            var tempRoot = Path.Combine(Path.GetTempPath(), "blp-qa-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            var settings = new AppSettingsService(tempRoot);
            var bindings = new PortBindingStore(settings.PortBindingsFilePath);
            var leases = new TransportLeaseManager();
            var discovery = new WindowsPortDiscoveryService(bindings);
            var registry = new AdapterRegistry(leases);
            var safety = new WriteSafetyCoordinator();
            var vm = new MainViewModel(settings, bindings, leases, discovery, registry, safety);
            try
            {
                Assert.True(vm.IsProgrammingTabActive);
                Assert.False(vm.IsProfilesTabActive);

                vm.IsProfilesTabActive = true;
                Assert.Equal((int)WorkspaceTab.Profiles, vm.SelectedTabIndex);
                Assert.True(vm.IsProfilesTabActive);
                Assert.False(vm.IsProgrammingTabActive);

                // Catalog empty state must NOT show before load or while loading
                Assert.False(vm.ShowCatalogEmptyMessage);
                vm.IsCatalogLoading = true;
                Assert.False(vm.ShowCatalogEmptyMessage);
                vm.IsCatalogLoading = false;
                vm.IsCatalogLoaded = true;
                Assert.True(vm.ShowCatalogEmptyMessage);

                Assert.False(vm.CanStartProfileAutoMode);
            }
            finally
            {
                vm.DisposeAsync().AsTask().GetAwaiter().GetResult();
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        });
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
