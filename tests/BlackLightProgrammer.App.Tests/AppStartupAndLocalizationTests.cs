using System.Globalization;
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

public sealed class AppStartupAndLocalizationTests : IDisposable
{
    private readonly string _tempRoot;

    public AppStartupAndLocalizationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "blp-app-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Ignore transient cleanup failure in temp root.
        }
    }

    [Fact]
    public void CaptureConsoleViewModel_ConstructsAndFiltersCleanly()
    {
        RunOnStaThread(() =>
        {
            EnsureWpfAppInitialized();

            var vm = new CaptureConsoleViewModel(action => action());
            vm.AppendDiagnostic("sosen", "info line", isError: false);
            vm.AppendDiagnostic("sosen", "error line", isError: true);

            Assert.Equal(2, vm.TotalCount);
            Assert.Equal(1, vm.ErrorCount);
            Assert.Equal(2, vm.FilteredCount);

            var errorFilter = vm.DirectionFilters.First(f => f.Direction == CaptureDirection.Error);
            vm.SelectedDirectionFilter = errorFilter;
            Assert.Equal(1, vm.FilteredCount);

            LocalizationService.ApplyLanguage(LocalizationService.TurkishCode);
            vm.RefreshLocalization();
            Assert.Equal(CaptureDirection.Error, vm.SelectedDirectionFilter?.Direction);

            LocalizationService.ApplyLanguage(LocalizationService.EnglishCode);
            vm.RefreshLocalization();
        });
    }

    [Fact]
    public void LocalizationService_TranslatesHybridGroupsAndParameters()
    {
        var originalCode = LocalizationService.CurrentLanguageCode;
        try
        {
            LocalizationService.ApplyLanguage(LocalizationService.TurkishCode);

            Assert.Equal("Çıkış", LocalizationService.TranslateGroupName("Output"));
            Assert.Equal("CLO", LocalizationService.TranslateGroupName("CLO"));
            Assert.Equal("DALI", LocalizationService.TranslateGroupName("DALI"));
            Assert.Equal("Çıkış Akımı", LocalizationService.TranslateParameterLabel("output_current_ma", "Output Current"));
            Assert.Equal("Kademe 3 Süre", LocalizationService.TranslateParameterLabel("timer_stage_3_hours", "Stage 3 Duration"));

            LocalizationService.ApplyLanguage(LocalizationService.EnglishCode);
            Assert.Equal("Output", LocalizationService.TranslateGroupName("Output"));
            Assert.Equal("Output Current", LocalizationService.TranslateParameterLabel("output_current_ma", "Output Current"));
        }
        finally
        {
            LocalizationService.ApplyLanguage(originalCode);
        }
    }

    [Fact]
    public void ParameterEditor_T4tpModeSwitchAndPartialProgramming_UpdatesVisibleGroupsAndSnapshot()
    {
        RunOnStaThread(() =>
        {
            EnsureWpfAppInitialized();
            LocalizationService.ApplyLanguage(LocalizationService.TurkishCode);

            try
            {
                var schema = new DriverSchema(
                    BrandId: "t4tp",
                    ModelId: "AM52320",
                    ModelName: "IT 0-10 150/100-277/1A05 P67 E",
                    SupportedTransports: [TransportKind.SerialCom],
                    Parameters:
                    [
                        new ParameterDescriptor("opmode", "Operating Mode", "Operating Mode", ParameterKind.Enum, null, null, null, null,
                            ["Adjustable Dimming", "PWM Dimming", "AstroDIM(Timer)+Override"], false, ParameterValue.FromEnum("Adjustable Dimming")),
                        new ParameterDescriptor("cur.0", "Current", "Output Current", ParameterKind.Numeric, "mA", 70, 1050, 1, null, false, ParameterValue.FromNumber(700)),
                        new ParameterDescriptor("cur.u0", "Voltage", "Output Current", ParameterKind.Numeric, "V", 72, 214, 0.1, null, false, ParameterValue.FromNumber(72)),
                        new ParameterDescriptor("clm.en", "Enable", "Constant Lumen", ParameterKind.Boolean, null, null, null, null, null, false, ParameterValue.FromBool(false)),
                        new ParameterDescriptor("ast.l1", "Output Level 1", "AstroDIM", ParameterKind.Numeric, "%", 10, 100, 1, null, false, ParameterValue.FromNumber(100)),
                        new ParameterDescriptor("ajdim.xv", "X Point Voltage", "Adjustable DIM", ParameterKind.Numeric, "V", 0, 10, 0.01, null, false, ParameterValue.FromNumber(1)),
                        new ParameterDescriptor("pwmdim.logic", "Dimming Logic", "PWM DIM", ParameterKind.Enum, null, null, null, null,
                            ["Negative", "Positive"], false, ParameterValue.FromEnum("Positive")),
                        new ParameterDescriptor("rated_power_w", "Rated Power", "Device Info", ParameterKind.ReadOnly, "W", null, null, null, null, true, ParameterValue.FromReadOnly("150"))
                    ])
                {
                    ModeControllerParameterKey = "opmode",
                    ModeControllerFeatureCode = "om",
                    ModeControllerSupportsPartialProgramming = true,
                    ModeControllerDefaultProgrammed = true,
                    ModeControllerLockProgramming = false,
                    ModeControllerDependentFeatureCodes = ["ajdim", "ast", "pwmdim"],
                    GroupMetadata =
                    [
                        new ParameterGroupMetadata("Output Current", "cur", false, ["Adjustable Dimming", "PWM Dimming", "AstroDIM(Timer)+Override"], true, true, false, null),
                        new ParameterGroupMetadata("Constant Lumen", "clm", false, ["Adjustable Dimming", "PWM Dimming", "AstroDIM(Timer)+Override"], true, true, false, null),
                        new ParameterGroupMetadata("AstroDIM", "ast", true, ["AstroDIM(Timer)+Override"], true, true, false, null),
                        new ParameterGroupMetadata("Adjustable DIM", "ajdim", true, ["Adjustable Dimming", "AstroDIM(Timer)+Override"], true, true, false, ["ajdim", "pwmdim"]),
                        new ParameterGroupMetadata("PWM DIM", "pwmdim", true, ["PWM Dimming"], true, true, false, ["ajdim", "pwmdim"]),
                        new ParameterGroupMetadata("Device Info", null, false, null, false, true, false, null)
                    ]
                };

                var editor = new ParameterEditorViewModel();
                editor.LoadSchema(schema);

                Assert.True(editor.HasPinnedModeController);
                Assert.True(editor.SupportsPartialProgramming);
                Assert.DoesNotContain(editor.Groups, g => g.GroupName == "Operating Mode");
                Assert.Equal(
                    ["Output Current", "Constant Lumen", "Adjustable DIM", "Device Info"],
                    editor.Groups.Select(g => g.GroupName).ToArray());
                Assert.Equal("Output Current", editor.SelectedGroup?.GroupName);
                Assert.Contains("150 W", editor.ModelSummaryText);
                Assert.Contains("70–1050 mA", editor.ModelSummaryText);
                Assert.Contains("72–214 V", editor.ModelSummaryText);

                // Select Adjustable DIM, then switch Operating Mode -> PWM Dimming: tab swaps to PWM DIM automatically.
                editor.SelectedGroup = editor.Groups.Single(g => g.GroupName == "Adjustable DIM");
                editor.ModeControllerParameter!.SelectedEnumOption = "PWM Dimming";
                Assert.Equal(
                    ["Output Current", "Constant Lumen", "PWM DIM", "Device Info"],
                    editor.Groups.Select(g => g.GroupName).ToArray());
                Assert.Equal("PWM DIM", editor.SelectedGroup?.GroupName);

                // Switch to AstroDIM(Timer)+Override: both AstroDIM and Adjustable DIM appear.
                editor.ModeControllerParameter.SelectedEnumOption = "AstroDIM(Timer)+Override";
                Assert.Equal(
                    ["Output Current", "Constant Lumen", "AstroDIM", "Adjustable DIM", "Device Info"],
                    editor.Groups.Select(g => g.GroupName).ToArray());

                // Unchecking Adjustable DIM also unchecks dependent Operating Mode (om) and enables partial programming.
                var ajdimGroup = editor.Groups.Single(g => g.GroupName == "Adjustable DIM");
                ajdimGroup.IsProgrammed = false;
                Assert.False(editor.IsModeControllerProgrammed);
                Assert.True(editor.IsPartialProgrammingActive);

                // Modifying a parameter inside an unchecked category does not inflate ModifiedCount.
                var beforeModCount = editor.ModifiedCount;
                ajdimGroup.Parameters.Single(p => p.Key == "ajdim.xv").NumberValue = 2.5;
                Assert.Equal(beforeModCount, editor.ModifiedCount);

                // Quick shortcut: Output Current Only.
                editor.SelectOnlyOutputCurrentCommand.Execute(null);
                Assert.Equal("Output Current", editor.SelectedGroup?.GroupName);
                var partialSnap = editor.BuildProposedSnapshot();
                Assert.NotNull(partialSnap.SelectedProgrammingFeatures);
                Assert.Equal(["cur"], partialSnap.SelectedProgrammingFeatures);

                // Select All restores full programming (SelectedProgrammingFeatures == null fast path).
                editor.SelectAllProgrammingFeaturesCommand.Execute(null);
                Assert.False(editor.IsPartialProgrammingActive);
                var fullSnap = editor.BuildProposedSnapshot();
                Assert.Null(fullSnap.SelectedProgrammingFeatures);

                // Importing a snapshot with partial programming restores checkbox states cleanly.
                var imported = fullSnap with { SelectedProgrammingFeatures = ["cur", "clm"] };
                editor.ApplySnapshot(imported, setAsLiveBaseline: false, baselineDescription: "import.osrtup");
                Assert.False(editor.IsModeControllerProgrammed);
                Assert.True(editor.Groups.Single(g => g.GroupName == "Output Current").IsProgrammed);
                Assert.True(editor.Groups.Single(g => g.GroupName == "Constant Lumen").IsProgrammed);
                Assert.False(editor.Groups.Single(g => g.GroupName == "AstroDIM").IsProgrammed);
                Assert.False(editor.Groups.Single(g => g.GroupName == "Adjustable DIM").IsProgrammed);
            }
            finally
            {
                LocalizationService.ApplyLanguage(LocalizationService.EnglishCode);
            }
        });
    }

    [Fact]
    public void MainViewModelAndMainWindow_ConstructInitializeAndSwitchLanguageOnStaThread()
    {
        RunOnStaThread(() =>
        {
            EnsureWpfAppInitialized();
            LocalizationService.ApplyLanguage(LocalizationService.TurkishCode);

            var settingsService = new AppSettingsService(_tempRoot);
            var initialSettings = settingsService.Load();
            var portBindingStore = new PortBindingStore(settingsService.PortBindingsFilePath);
            var leaseManager = new TransportLeaseManager();
            var portDiscoveryService = new WindowsPortDiscoveryService(portBindingStore);
            var adapterRegistry = new AdapterRegistry(leaseManager);
            var writeSafetyCoordinator = new WriteSafetyCoordinator();

            var vm = new MainViewModel(
                settingsService,
                portBindingStore,
                leaseManager,
                portDiscoveryService,
                adapterRegistry,
                writeSafetyCoordinator);

            vm.InitializeAsync().GetAwaiter().GetResult();

            var window = new MainWindow(vm, initialSettings);
            try
            {
                Assert.NotNull(vm.SelectedLanguage);
                Assert.Equal(LocalizationService.TurkishCode, LocalizationService.CurrentLanguageCode);

                // Verify monochrome vector icon resources resolve cleanly.
                Assert.NotNull(Application.Current.TryFindResource("Icon_Import"));
                Assert.NotNull(Application.Current.TryFindResource("Icon_Export"));
                Assert.NotNull(Application.Current.TryFindResource("Icon_Settings"));
                Assert.NotNull(Application.Current.TryFindResource("Icon_ReadDriver"));
                Assert.NotNull(Application.Current.TryFindResource("Icon_WriteDriver"));
                Assert.NotNull(Application.Current.TryFindResource("Icon_Verify"));
                Assert.NotNull(Application.Current.TryFindResource("Icon_CheckCircle"));
                Assert.NotNull(Application.Current.TryFindResource("Icon_AlertTriangle"));

                // Direct write is primary by default (ConfirmBeforeWrite = false, audio feedback = true).
                Assert.False(vm.ConfirmBeforeWrite);
                Assert.True(vm.PlaySoundOnWriteComplete);
                Assert.Equal("Sürücüye Yaz", vm.WriteDriverButtonText);

                // Verify layout measurement succeeds cleanly at minimum width (1024px) in Turkish.
                window.Measure(new Size(1024, 720));
                window.Arrange(new Rect(0, 0, 1024, 720));
                window.UpdateLayout();

                // Exercise live language switch both ways after MainWindow bindings are hooked.
                LocalizationService.ApplyLanguage(LocalizationService.EnglishCode);
                Assert.Equal("Write Driver", vm.WriteDriverButtonText);

                vm.ConfirmBeforeWrite = true;
                Assert.Equal("Write Driver...", vm.WriteDriverButtonText);

                LocalizationService.ApplyLanguage(LocalizationService.TurkishCode);
                Assert.Equal("Sürücüye Yaz...", vm.WriteDriverButtonText);

                vm.ConfirmBeforeWrite = false;
                Assert.Equal("Sürücüye Yaz", vm.WriteDriverButtonText);
            }
            finally
            {
                window.Close();
                vm.DisposeAsync().AsTask().GetAwaiter().GetResult();
                LocalizationService.ApplyLanguage(LocalizationService.EnglishCode);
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
