using System;
using System.IO;
using System.Net;
using System.Windows;
using BlackLightProgrammer.Setup.Localization;
using BlackLightProgrammer.Setup.Services;
using BlackLightProgrammer.Setup.ViewModels;
using BlackLightProgrammer.Setup.Views;

namespace BlackLightProgrammer.Setup;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;

        var isUninstall = false;
        var isQuiet = false;
        string? cliInstallDir = null;

        for (var i = 0; i < e.Args.Length; i++)
        {
            var arg = e.Args[i];
            if (string.Equals(arg, "--uninstall", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, "/uninstall", StringComparison.OrdinalIgnoreCase))
            {
                isUninstall = true;
            }
            else if (string.Equals(arg, "--quiet", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(arg, "/quiet", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(arg, "/S", StringComparison.Ordinal))
            {
                isQuiet = true;
            }
            else if ((string.Equals(arg, "--install-dir", StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(arg, "-d", StringComparison.OrdinalIgnoreCase)) &&
                     i + 1 < e.Args.Length)
            {
                cliInstallDir = e.Args[++i];
            }
        }

        var exePath = typeof(App).Assembly.Location;
        var exeName = Path.GetFileName(exePath);
        if (string.Equals(exeName, "Uninstall.exe", StringComparison.OrdinalIgnoreCase))
        {
            isUninstall = true;
            if (string.IsNullOrWhiteSpace(cliInstallDir))
            {
                cliInstallDir = Path.GetDirectoryName(exePath);
            }
        }

        try
        {
            var strings = new SetupStrings();
            var engine = new InstallEngine();
            var releaseClient = new OnlineReleaseClient();
            var vm = new SetupViewModel(exePath, engine, releaseClient, strings, isUninstall, cliInstallDir);

            if (isQuiet)
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                try
                {
                    var ok = await vm.RunQuietAsync();
                    Shutdown(ok ? 0 : 1);
                }
                catch
                {
                    Shutdown(1);
                }

                return;
            }

            var window = new SetupWindow(vm);
            MainWindow = window;
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            window.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                ex.ToString(),
                "BlackLightProgrammer Setup Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }
}
