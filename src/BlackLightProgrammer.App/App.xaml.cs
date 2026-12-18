using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using BlackLightProgrammer.App.Services;
using BlackLightProgrammer.App.ViewModels;
using BlackLightProgrammer.Core.Services;

namespace BlackLightProgrammer.App;

public partial class App : Application
{
    private MainViewModel? _mainViewModel;
    private AppSettingsService? _settingsService;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        AppSettingsService? preloadedSettingsService = null;
        AppSettings? preloadedSettings = null;
        try
        {
            preloadedSettingsService = new AppSettingsService();
            preloadedSettings = preloadedSettingsService.Load();
            LocalizationService.ApplyLanguage(preloadedSettings.LanguageCode);
            ThemeService.ApplyTheme(preloadedSettings.ThemeMode);
        }
        catch
        {
            LocalizationService.ApplyLanguage(null);
            ThemeService.ApplyTheme(null);
        }

        var splash = new Views.SplashWindow();
        var closingSplashProgrammatically = false;
        var splashClosedByUser = false;
        splash.Closed += (_, _) =>
        {
            if (!closingSplashProgrammatically)
            {
                splashClosedByUser = true;
            }
        };

        splash.Show();

        try
        {
            var stopwatch = Stopwatch.StartNew();

            _settingsService = preloadedSettingsService ?? new AppSettingsService();
            var initialSettings = preloadedSettings ?? _settingsService.Load();

            var portBindingStore = new PortBindingStore(_settingsService.PortBindingsFilePath);
            var leaseManager = new TransportLeaseManager();
            var portDiscoveryService = new WindowsPortDiscoveryService(portBindingStore);
            var adapterRegistry = new AdapterRegistry(leaseManager);
            var writeSafetyCoordinator = new WriteSafetyCoordinator();

            _mainViewModel = new MainViewModel(
                _settingsService,
                portBindingStore,
                leaseManager,
                portDiscoveryService,
                adapterRegistry,
                writeSafetyCoordinator);

            PropertyChangedEventHandler onStatusChanged = (_, args) =>
            {
                if (args.PropertyName == nameof(MainViewModel.StatusText) &&
                    !string.IsNullOrWhiteSpace(_mainViewModel.StatusText))
                {
                    splash.SetStatus(_mainViewModel.StatusText);
                }
            };

            _mainViewModel.PropertyChanged += onStatusChanged;
            try
            {
                await _mainViewModel.InitializeAsync();
            }
            finally
            {
                _mainViewModel.PropertyChanged -= onStatusChanged;
            }

            if (splashClosedByUser)
            {
                Shutdown(0);
                return;
            }

            const int minimumSplashMs = 700;
            var remainingMs = minimumSplashMs - (int)stopwatch.ElapsedMilliseconds;
            if (remainingMs > 0)
            {
                await Task.Delay(remainingMs);
            }

            if (splashClosedByUser)
            {
                Shutdown(0);
                return;
            }

            var mainWindow = new Views.MainWindow(_mainViewModel, initialSettings);
            MainWindow = mainWindow;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            mainWindow.Show();
            mainWindow.Activate();

            closingSplashProgrammatically = true;
            await splash.FadeOutAndCloseAsync();
        }
        catch (Exception ex)
        {
            closingSplashProgrammatically = true;
            if (splash.IsVisible)
            {
                splash.Close();
            }

            MessageBox.Show(
                ex.Message,
                AppStrings.Get("Str_SplashStartupErrorTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_mainViewModel is not null)
        {
            try
            {
                if (_settingsService is not null && MainWindow is not null)
                {
                    var current = _settingsService.Load();
                    _settingsService.Save(current with
                    {
                        WindowWidth = MainWindow.ActualWidth > 0 ? MainWindow.ActualWidth : current.WindowWidth,
                        WindowHeight = MainWindow.ActualHeight > 0 ? MainWindow.ActualHeight : current.WindowHeight
                    });
                }

                Task.Run(() => _mainViewModel.DisposeAsync().AsTask())
                    .Wait(TimeSpan.FromSeconds(3));
            }
            catch
            {
                // Ignore cleanup timeout during process exit.
            }
        }

        base.OnExit(e);
    }
}
