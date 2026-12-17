using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using BlackLightProgrammer.Setup.Localization;
using BlackLightProgrammer.Setup.Services;

namespace BlackLightProgrammer.Setup.ViewModels;

public enum SetupPage
{
    Welcome,
    Progress,
    Completed,
    UninstallConfirm,
    UninstallCompleted,
    Error
}

public sealed class SetupRelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Func<object?, bool>? _canExecute;

    public SetupRelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => _canExecute == null || _canExecute(parameter);

    public void Execute(object? parameter) => _execute(parameter);

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public sealed class SetupViewModel : INotifyPropertyChanged
{
    private readonly string _currentExePath;
    private readonly InstallEngine _installEngine;
    private readonly OnlineReleaseClient _releaseClient;
    private readonly SfxOverlayInfo? _embeddedOverlay;

    private CancellationTokenSource? _activeCts;
    private OnlineReleaseInfo? _onlineReleaseInfo;
    private string? _onlineFetchError;
    private bool _isFetchingOnlineInfo;
    private string _installDirectory;
    private bool _createDesktopShortcut = true;
    private bool _createStartMenuShortcut = true;
    private bool _launchAfterInstall = true;
    private bool _removeUserDataOnUninstall;
    private SetupPage _currentPage;
    private int _progressPercent;
    private string _progressPhaseText = string.Empty;
    private string _progressDetailText = string.Empty;
    private string _errorMessage = string.Empty;
    private string _installedVersionResult;
    private bool _isExistingInstallation;
    private string? _existingVersion;
    private bool _pendingSelfCleanup;
    private bool _isRunningOperation;

    public SetupViewModel(
        string currentExePath,
        InstallEngine installEngine,
        OnlineReleaseClient releaseClient,
        SetupStrings strings,
        bool startInUninstallMode,
        string? cliInstallDir)
    {
        _currentExePath = string.IsNullOrWhiteSpace(currentExePath)
            ? typeof(SetupViewModel).Assembly.Location
            : Path.GetFullPath(currentExePath);
        _installEngine = installEngine ?? throw new ArgumentNullException(nameof(installEngine));
        _releaseClient = releaseClient ?? throw new ArgumentNullException(nameof(releaseClient));
        Strings = strings ?? throw new ArgumentNullException(nameof(strings));

        SetupVersion = InstallEngine.GetCurrentSetupVersion();
        _installedVersionResult = SetupVersion;

        IsOfflineMode = SfxPayloadService.TryInspectOverlay(_currentExePath, out _embeddedOverlay) && _embeddedOverlay != null;

        _installDirectory = _installEngine.ResolvePreferredInstallDirectory(cliInstallDir);
        _currentPage = startInUninstallMode ? SetupPage.UninstallConfirm : SetupPage.Welcome;

        InstallCommand = new SetupRelayCommand(_ => _ = StartInstallAsync(), _ => CanStartInstall);
        BrowseFolderCommand = new SetupRelayCommand(_ => BrowseFolder(), _ => !_isRunningOperation);
        CancelCommand = new SetupRelayCommand(_ => HandleCancel());
        FinishCommand = new SetupRelayCommand(_ => HandleFinish());
        SwitchToUninstallCommand = new SetupRelayCommand(_ => CurrentPage = SetupPage.UninstallConfirm, _ => IsExistingInstallation && !_isRunningOperation);
        BackToWelcomeCommand = new SetupRelayCommand(_ => CurrentPage = SetupPage.Welcome, _ => !_isRunningOperation && !IsOfflineMode || !startInUninstallMode);
        ConfirmUninstallCommand = new SetupRelayCommand(_ => _ = StartUninstallAsync(), _ => !_isRunningOperation);
        RetryCommand = new SetupRelayCommand(_ => HandleRetry());
        ToggleLanguageCommand = new SetupRelayCommand(_ => ToggleLanguage());

        RefreshInstallLocationDiagnostics();

        Strings.PropertyChanged += (_, _) => NotifyAllStringsChanged();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public Func<string, string?>? PickInstallFolderHandler { get; set; }
    public Action? RequestCloseWindowHandler { get; set; }

    public SetupStrings Strings { get; }
    public string SetupVersion { get; }
    public bool IsOfflineMode { get; }
    public string VersionPillText => IsOfflineMode ? $"v{SetupVersion}" : $"v{_onlineReleaseInfo?.Version ?? SetupVersion}";

    public string HeaderSubtitle => IsUninstallContext
        ? Strings.HeaderSubtitleUninstall
        : Strings.HeaderSubtitleInstall;

    public string ModeBadgeText => IsOfflineMode
        ? Strings.OfflineBadgeText
        : Strings.OnlineBadgeText;

    public SetupPage CurrentPage
    {
        get => _currentPage;
        set
        {
            if (_currentPage == value)
            {
                return;
            }

            _currentPage = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsWelcomePage));
            OnPropertyChanged(nameof(IsProgressPage));
            OnPropertyChanged(nameof(IsCompletedPage));
            OnPropertyChanged(nameof(IsUninstallConfirmPage));
            OnPropertyChanged(nameof(IsUninstallCompletedPage));
            OnPropertyChanged(nameof(IsErrorPage));
            OnPropertyChanged(nameof(IsUninstallContext));
            OnPropertyChanged(nameof(HeaderSubtitle));
            OnPropertyChanged(nameof(ShowModeBadge));
        }
    }

    public bool IsWelcomePage => CurrentPage == SetupPage.Welcome;
    public bool IsProgressPage => CurrentPage == SetupPage.Progress;
    public bool IsCompletedPage => CurrentPage == SetupPage.Completed;
    public bool IsUninstallConfirmPage => CurrentPage == SetupPage.UninstallConfirm;
    public bool IsUninstallCompletedPage => CurrentPage == SetupPage.UninstallCompleted;
    public bool IsErrorPage => CurrentPage == SetupPage.Error;
    public bool IsUninstallContext => CurrentPage == SetupPage.UninstallConfirm || CurrentPage == SetupPage.UninstallCompleted;
    public bool ShowModeBadge => !IsUninstallContext;

    public string InstallDirectory
    {
        get => _installDirectory;
        set
        {
            if (string.Equals(_installDirectory, value, StringComparison.Ordinal))
            {
                return;
            }

            _installDirectory = value;
            OnPropertyChanged();
            RefreshInstallLocationDiagnostics();
            InstallCommand?.RaiseCanExecuteChanged();
        }
    }

    public bool CreateDesktopShortcut
    {
        get => _createDesktopShortcut;
        set { _createDesktopShortcut = value; OnPropertyChanged(); }
    }

    public bool CreateStartMenuShortcut
    {
        get => _createStartMenuShortcut;
        set { _createStartMenuShortcut = value; OnPropertyChanged(); }
    }

    public bool LaunchAfterInstall
    {
        get => _launchAfterInstall;
        set { _launchAfterInstall = value; OnPropertyChanged(); }
    }

    public bool RemoveUserDataOnUninstall
    {
        get => _removeUserDataOnUninstall;
        set { _removeUserDataOnUninstall = value; OnPropertyChanged(); }
    }

    public bool IsExistingInstallation
    {
        get => _isExistingInstallation;
        private set
        {
            _isExistingInstallation = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ExistingInstallBannerText));
            OnPropertyChanged(nameof(InstallPrimaryButtonText));
            SwitchToUninstallCommand?.RaiseCanExecuteChanged();
        }
    }

    public string ExistingInstallBannerText => IsExistingInstallation
        ? Strings.ExistingInstallFormat(_existingVersion)
        : string.Empty;

    public string InstallPrimaryButtonText => IsExistingInstallation
        ? Strings.UpdateRepairButtonText
        : Strings.InstallButtonText;

    public string DiskSpaceText
    {
        get
        {
            var freeBytes = _installEngine.GetAvailableFreeSpaceBytes(InstallDirectory);
            var formatted = freeBytes >= 0 ? Strings.FormatBytes(freeBytes) : "?";
            return Strings.DiskSpaceFormat(formatted);
        }
    }

    public bool ShowOnlineStatusBanner => !IsOfflineMode && IsWelcomePage;

    public string OnlineStatusBannerText
    {
        get
        {
            if (_isFetchingOnlineInfo)
            {
                return Strings.OnlineFetchingText;
            }

            if (_onlineReleaseInfo != null)
            {
                return Strings.OnlineReadyFormat(
                    _onlineReleaseInfo.Version,
                    Strings.FormatBytes(_onlineReleaseInfo.SizeBytes));
            }

            if (!string.IsNullOrWhiteSpace(_onlineFetchError))
            {
                return Strings.OnlineFetchErrorFormat(_onlineFetchError!);
            }

            return Strings.OnlineFetchingText;
        }
    }

    public bool CanStartInstall =>
        !_isRunningOperation &&
        !string.IsNullOrWhiteSpace(InstallDirectory) &&
        (IsOfflineMode || _onlineReleaseInfo != null || !_isFetchingOnlineInfo);

    public int ProgressPercent
    {
        get => _progressPercent;
        private set { _progressPercent = value; OnPropertyChanged(); }
    }

    public string ProgressPhaseText
    {
        get => _progressPhaseText;
        private set { _progressPhaseText = value; OnPropertyChanged(); }
    }

    public string ProgressDetailText
    {
        get => _progressDetailText;
        private set { _progressDetailText = value; OnPropertyChanged(); }
    }

    public string CompletedSummaryText => Strings.CompletedBodyFormat(_installedVersionResult, InstallDirectory);

    public string UninstallConfirmSummaryText => Strings.UninstallConfirmBodyFormat(InstallDirectory);

    public string ErrorMessage
    {
        get => _errorMessage;
        private set { _errorMessage = value; OnPropertyChanged(); }
    }

    public SetupRelayCommand InstallCommand { get; }
    public SetupRelayCommand BrowseFolderCommand { get; }
    public SetupRelayCommand CancelCommand { get; }
    public SetupRelayCommand FinishCommand { get; }
    public SetupRelayCommand SwitchToUninstallCommand { get; }
    public SetupRelayCommand BackToWelcomeCommand { get; }
    public SetupRelayCommand ConfirmUninstallCommand { get; }
    public SetupRelayCommand RetryCommand { get; }
    public SetupRelayCommand ToggleLanguageCommand { get; }

    public async Task InitializeAsync()
    {
        if (!IsOfflineMode && CurrentPage == SetupPage.Welcome)
        {
            await FetchOnlineMetadataAsync();
        }
    }

    public async Task<bool> RunQuietAsync()
    {
        try
        {
            if (CurrentPage == SetupPage.UninstallConfirm)
            {
                await ExecuteUninstallCoreAsync(CancellationToken.None);
                OnWindowClosed();
                return true;
            }

            if (!IsOfflineMode)
            {
                _onlineReleaseInfo = await _releaseClient.FetchLatestReleaseAsync(SetupVersion, Strings);
            }

            await ExecuteInstallCoreAsync(CancellationToken.None);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void OnWindowClosed()
    {
        _activeCts?.Cancel();

        if (_pendingSelfCleanup)
        {
            _pendingSelfCleanup = false;
            try
            {
                InstallEngine.ScheduleSelfCleanup(_currentExePath, InstallDirectory);
            }
            catch
            {
                // Best-effort post-exit cleanup.
            }
        }
    }

    private async Task FetchOnlineMetadataAsync()
    {
        if (_isFetchingOnlineInfo)
        {
            return;
        }

        _isFetchingOnlineInfo = true;
        _onlineFetchError = null;
        OnPropertyChanged(nameof(OnlineStatusBannerText));
        InstallCommand.RaiseCanExecuteChanged();

        try
        {
            _onlineReleaseInfo = await _releaseClient.FetchLatestReleaseAsync(SetupVersion, Strings);
            OnPropertyChanged(nameof(VersionPillText));
        }
        catch (Exception ex)
        {
            _onlineReleaseInfo = null;
            _onlineFetchError = ex.Message;
        }
        finally
        {
            _isFetchingOnlineInfo = false;
            OnPropertyChanged(nameof(OnlineStatusBannerText));
            InstallCommand.RaiseCanExecuteChanged();
        }
    }

    private async Task StartInstallAsync()
    {
        if (_isRunningOperation)
        {
            return;
        }

        _isRunningOperation = true;
        _activeCts?.Dispose();
        _activeCts = new CancellationTokenSource();

        CurrentPage = SetupPage.Progress;
        ProgressPercent = 0;
        ProgressPhaseText = IsOfflineMode ? Strings.PhaseExtractingApp : Strings.PhaseCheckingRelease;
        ProgressDetailText = string.Empty;

        try
        {
            await ExecuteInstallCoreAsync(_activeCts.Token);
            OnPropertyChanged(nameof(CompletedSummaryText));
            CurrentPage = SetupPage.Completed;
        }
        catch (OperationCanceledException)
        {
            ErrorMessage = Strings.ErrorCancelled;
            CurrentPage = SetupPage.Error;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            CurrentPage = SetupPage.Error;
        }
        finally
        {
            _isRunningOperation = false;
            InstallCommand.RaiseCanExecuteChanged();
        }
    }

    private async Task ExecuteInstallCoreAsync(CancellationToken ct)
    {
        string? downloadedZip = null;
        var tempDownloadDir = Path.Combine(
            Path.GetTempPath(),
            "BlackLightProgrammer-WebSetup-" + Guid.NewGuid().ToString("N"));

        try
        {
            if (!IsOfflineMode)
            {
                if (_onlineReleaseInfo == null)
                {
                    ProgressPhaseText = Strings.PhaseCheckingRelease;
                    _onlineReleaseInfo = await _releaseClient.FetchLatestReleaseAsync(SetupVersion, Strings, ct);
                }

                Directory.CreateDirectory(tempDownloadDir);
                downloadedZip = Path.Combine(tempDownloadDir, _onlineReleaseInfo.AssetName);

                var dlProgress = new Progress<DownloadProgress>(dp =>
                {
                    var dlPct = (int)Math.Min(45, (dp.Percentage * 45) / 100);
                    ProgressPercent = dlPct;
                    var recvMb = dp.BytesReceived / (1024.0 * 1024.0);
                    if (dp.TotalBytes.HasValue && dp.TotalBytes.Value > 0)
                    {
                        var totalMb = dp.TotalBytes.Value / (1024.0 * 1024.0);
                        ProgressPhaseText = Strings.PhaseDownloadingFormat(recvMb, totalMb, dp.BytesPerSecond);
                    }
                    else
                    {
                        ProgressPhaseText = Strings.PhaseDownloadingUnknownFormat(recvMb, dp.BytesPerSecond);
                    }

                    ProgressDetailText = _onlineReleaseInfo.AssetName;
                });

                await _releaseClient.DownloadPackageAsync(
                    _onlineReleaseInfo.DownloadUrl,
                    downloadedZip,
                    SetupVersion,
                    _onlineReleaseInfo.SizeBytes > 0 ? _onlineReleaseInfo.SizeBytes : null,
                    dlProgress,
                    ct);
            }

            var installProgress = new Progress<InstallProgress>(ip =>
            {
                var mappedPct = IsOfflineMode
                    ? ip.Percentage
                    : 45 + ((ip.Percentage * 55) / 100);
                ProgressPercent = mappedPct;
                ProgressPhaseText = ip.PhaseText;
                ProgressDetailText = ip.DetailText;
            });

            var options = new InstallOptions(
                InstallDirectory,
                CreateDesktopShortcut,
                CreateStartMenuShortcut);

            var result = await _installEngine.InstallAsync(
                _currentExePath,
                _embeddedOverlay,
                downloadedZip,
                options,
                Strings,
                installProgress,
                ct);

            _installedVersionResult = result.InstalledVersion;
            RefreshInstallLocationDiagnostics();
        }
        finally
        {
            if (Directory.Exists(tempDownloadDir))
            {
                try
                {
                    Directory.Delete(tempDownloadDir, recursive: true);
                }
                catch
                {
                    // Ignore transient cleanup failures.
                }
            }
        }
    }

    private async Task StartUninstallAsync()
    {
        if (_isRunningOperation)
        {
            return;
        }

        _isRunningOperation = true;
        _activeCts?.Dispose();
        _activeCts = new CancellationTokenSource();

        CurrentPage = SetupPage.Progress;
        ProgressPercent = 5;
        ProgressPhaseText = Strings.PhaseUninstalling;
        ProgressDetailText = string.Empty;

        try
        {
            await ExecuteUninstallCoreAsync(_activeCts.Token);
            _pendingSelfCleanup = true;
            CurrentPage = SetupPage.UninstallCompleted;
        }
        catch (OperationCanceledException)
        {
            ErrorMessage = Strings.ErrorCancelled;
            CurrentPage = SetupPage.Error;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            CurrentPage = SetupPage.Error;
        }
        finally
        {
            _isRunningOperation = false;
        }
    }

    private Task ExecuteUninstallCoreAsync(CancellationToken ct)
    {
        var progress = new Progress<InstallProgress>(ip =>
        {
            ProgressPercent = ip.Percentage;
            ProgressPhaseText = ip.PhaseText;
            ProgressDetailText = ip.DetailText;
        });

        return _installEngine.UninstallAsync(
            InstallDirectory,
            RemoveUserDataOnUninstall,
            _currentExePath,
            Strings,
            progress,
            ct);
    }

    private void BrowseFolder()
    {
        var picked = PickInstallFolderHandler?.Invoke(InstallDirectory);
        if (!string.IsNullOrWhiteSpace(picked))
        {
            InstallDirectory = picked!;
        }
    }

    private void HandleCancel()
    {
        if (_isRunningOperation && CurrentPage == SetupPage.Progress)
        {
            _activeCts?.Cancel();
            return;
        }

        RequestCloseWindowHandler?.Invoke();
    }

    private void HandleFinish()
    {
        if (CurrentPage == SetupPage.Completed && LaunchAfterInstall)
        {
            var appExe = Path.Combine(InstallDirectory, "BlackLightProgrammer.App.exe");
            if (File.Exists(appExe))
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = appExe,
                        WorkingDirectory = InstallDirectory,
                        UseShellExecute = true
                    });
                }
                catch
                {
                    // Ignore launch error when closing installer.
                }
            }
        }

        RequestCloseWindowHandler?.Invoke();
    }

    private void HandleRetry()
    {
        CurrentPage = SetupPage.Welcome;
        if (!IsOfflineMode)
        {
            _ = FetchOnlineMetadataAsync();
        }
    }

    private void ToggleLanguage()
    {
        Strings.ToggleLanguage();
    }

    private void RefreshInstallLocationDiagnostics()
    {
        var existing = _installEngine.DetectExistingInstallation(_installDirectory);
        _existingVersion = existing.InstalledVersion;
        IsExistingInstallation = existing.IsInstalled;
        OnPropertyChanged(nameof(DiskSpaceText));
        OnPropertyChanged(nameof(UninstallConfirmSummaryText));
    }

    private void NotifyAllStringsChanged()
    {
        OnPropertyChanged(nameof(HeaderSubtitle));
        OnPropertyChanged(nameof(ModeBadgeText));
        OnPropertyChanged(nameof(ExistingInstallBannerText));
        OnPropertyChanged(nameof(InstallPrimaryButtonText));
        OnPropertyChanged(nameof(DiskSpaceText));
        OnPropertyChanged(nameof(OnlineStatusBannerText));
        OnPropertyChanged(nameof(CompletedSummaryText));
        OnPropertyChanged(nameof(UninstallConfirmSummaryText));
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
