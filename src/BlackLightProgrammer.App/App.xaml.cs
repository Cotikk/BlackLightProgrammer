using System.Windows;
using BlackLightProgrammer.App.Services;
using BlackLightProgrammer.App.ViewModels;
using BlackLightProgrammer.Core.Services;

namespace BlackLightProgrammer.App;

public partial class App : Application
{
    private MainViewModel? _mainViewModel;
    private AppSettingsService? _settingsService;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _settingsService = new AppSettingsService();
        var initialSettings = _settingsService.Load();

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

        var mainWindow = new Views.MainWindow(_mainViewModel, initialSettings);
        MainWindow = mainWindow;
        mainWindow.Show();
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
