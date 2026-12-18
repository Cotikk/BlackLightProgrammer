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
