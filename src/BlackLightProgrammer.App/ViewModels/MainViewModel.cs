using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Threading;
using BlackLightProgrammer.App.Services;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BlackLightProgrammer.App.ViewModels;

public enum WorkspaceTab
{
    Programming = 0,
    ModelCatalog = 1,
    ConnectionAndDevice = 2,
    Logs = 3,
    Settings = 4
}

public enum OperationBannerSeverity
{
    None = 0,
    Success = 1,
    Warning = 2,
    Error = 3
}

public sealed record TransportFilterOption(TransportKind? Transport, string DisplayText);

public sealed partial class CatalogModelItemViewModel : ObservableObject
{
    public CatalogModelItemViewModel(DriverModelSummary summary, bool isFavorite)
    {
        Summary = summary ?? throw new ArgumentNullException(nameof(summary));
        _isFavorite = isFavorite;
    }

    public DriverModelSummary Summary { get; }

    public string ModelId => Summary.ModelId;

    public string ModelName => Summary.ModelName;

    public string DisplayTitle => !string.IsNullOrWhiteSpace(ModelName) ? ModelName : ModelId;

    public string Series => Summary.Series;

    public string? Description => Summary.Description;

    public IReadOnlyList<TransportKind> SupportedTransports => Summary.SupportedTransports;

    public bool HasDistinctName =>
        !string.IsNullOrWhiteSpace(ModelName) &&
        !string.Equals(ModelId, ModelName, StringComparison.OrdinalIgnoreCase);

    [ObservableProperty]
    private bool _isFavorite;

    public string FavoriteGlyph => IsFavorite ? "★" : "☆";

    partial void OnIsFavoriteChanged(bool value)
    {
        OnPropertyChanged(nameof(FavoriteGlyph));
    }
}

public sealed partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    private readonly AppSettingsService _settingsService;
    private readonly PortBindingStore _portBindingStore;
    private readonly TransportLeaseManager _leaseManager;
    private readonly WindowsPortDiscoveryService _portDiscoveryService;
    private readonly AdapterRegistry _adapterRegistry;
    private readonly WriteSafetyCoordinator _writeSafetyCoordinator;
    private readonly UpdateService _updateService;
    private readonly bool _ownsUpdateService;
    private readonly HashSet<AdapterProcessHost> _subscribedHosts = new();
    private readonly HashSet<string> _favoriteModelIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _operationGate = new(1, 1);

    private AdapterProcessHost? _activeHost;
    private UpdateCheckResult? _latestUpdateResult;
    private readonly DispatcherTimer? _bannerElapsedTimer;
    private string? _bannerTitleKey;
    private Func<string>? _bannerDetailFactory;
    private DateTime? _bannerTimestamp;
    private int? _bannerDriverNumber;
    private string? _loadedCatalogBrandId;
    private bool _suppressBrandChange;
    private bool _suppressLanguageChange;
    private bool _initialized;

    [ObservableProperty]
    private int _selectedTabIndex;

    [ObservableProperty]
    private CatalogModelItemViewModel? _selectedModel;

    [ObservableProperty]
    private string _catalogSearchText = string.Empty;

    [ObservableProperty]
    private string _catalogFilterKey = "All";

    [ObservableProperty]
    private TransportFilterOption? _selectedTransportFilter;

    [ObservableProperty]
    private bool _isCatalogLoaded;

    [ObservableProperty]
    private bool _isCatalogLoading;

    [ObservableProperty]
    private string _statusText;

    [ObservableProperty]
    private string _leaseStatusText;

    [ObservableProperty]
    private string _activeTransferSummary;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _autoCheckUpdatesOnStartup = true;

    [ObservableProperty]
    private bool _confirmBeforeWrite;

    [ObservableProperty]
    private bool _playSoundOnWriteComplete = true;

    [ObservableProperty]
    private OperationBannerSeverity _operationBannerSeverity;

    [ObservableProperty]
    private string _operationBannerTitle = string.Empty;

    [ObservableProperty]
    private string _operationBannerDetail = string.Empty;

    [ObservableProperty]
    private string _operationBannerMetaText = string.Empty;

    [ObservableProperty]
    private int _sessionWriteCount;

    [ObservableProperty]
    private string _updateStatusText;

    [ObservableProperty]
    private bool _hasAvailableUpdate;

    [ObservableProperty]
    private string _availableUpdateVersion = string.Empty;

    [ObservableProperty]
    private string _availableUpdateNotes = string.Empty;

    [ObservableProperty]
    private string _availableUpdatePackageSummary = string.Empty;

    [ObservableProperty]
    private bool _isCheckingUpdates;

    [ObservableProperty]
    private bool _isDownloadingUpdate;

    [ObservableProperty]
    private int _updateDownloadProgressPercent;

    [ObservableProperty]
    private LanguageOption? _selectedLanguage;

    public MainViewModel(
        AppSettingsService settingsService,
        PortBindingStore portBindingStore,
        TransportLeaseManager leaseManager,
        WindowsPortDiscoveryService portDiscoveryService,
        AdapterRegistry adapterRegistry,
        WriteSafetyCoordinator writeSafetyCoordinator,
        UpdateService? updateService = null)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _portBindingStore = portBindingStore ?? throw new ArgumentNullException(nameof(portBindingStore));
        _leaseManager = leaseManager ?? throw new ArgumentNullException(nameof(leaseManager));
        _portDiscoveryService = portDiscoveryService ?? throw new ArgumentNullException(nameof(portDiscoveryService));
        _adapterRegistry = adapterRegistry ?? throw new ArgumentNullException(nameof(adapterRegistry));
        _writeSafetyCoordinator = writeSafetyCoordinator ?? throw new ArgumentNullException(nameof(writeSafetyCoordinator));
        _updateService = updateService ?? new UpdateService();
        _ownsUpdateService = updateService is null;

        DeviceBar = new DeviceBarViewModel();
        ParameterEditor = new ParameterEditorViewModel();
        CaptureConsole = new CaptureConsoleViewModel();

        _statusText = AppStrings.Get("Str_StatusReady");
        _leaseStatusText = AppStrings.Get("Str_LeaseNone");
        _activeTransferSummary = AppStrings.Format("Str_StatusBarTransferFormat", AppStrings.Get("Str_StatusBarTransferNone"));
        _updateStatusText = AppStrings.Get("Str_UpdateStatusIdle");

        TransportFilters = new ObservableCollection<TransportFilterOption>();
        RebuildTransportFilters(null);

        _suppressLanguageChange = true;
        _selectedLanguage = ResolveLanguageOption(LocalizationService.CurrentLanguageCode);
        _suppressLanguageChange = false;

        if (Application.Current?.Dispatcher is { } uiDispatcher)
        {
            _bannerElapsedTimer = new DispatcherTimer(
                TimeSpan.FromSeconds(1),
                DispatcherPriority.Background,
                (_, _) => RefreshOperationBannerMetaText(),
                uiDispatcher);
            _bannerElapsedTimer.Stop();
        }

        LocalizationService.LanguageChanged += OnLanguageChanged;
        DeviceBar.PropertyChanged += OnDeviceBarPropertyChanged;
        ParameterEditor.PropertyChanged += OnParameterEditorPropertyChanged;
    }

    public IReadOnlyList<LanguageOption> AvailableLanguages => LocalizationService.SupportedLanguages;

    public DeviceBarViewModel DeviceBar { get; }

    public ParameterEditorViewModel ParameterEditor { get; }

    public CaptureConsoleViewModel CaptureConsole { get; }

    public ObservableCollection<CatalogModelItemViewModel> AllModels { get; } = new();

    public ObservableCollection<CatalogModelItemViewModel> FilteredModels { get; } = new();

    public ObservableCollection<TransportFilterOption> TransportFilters { get; }

    public bool HasFilteredModels => FilteredModels.Count > 0;

    public bool IsProgrammingTabActive => SelectedTabIndex == (int)WorkspaceTab.Programming;
    public bool IsModelCatalogTabActive => SelectedTabIndex == (int)WorkspaceTab.ModelCatalog;
    public bool IsConnectionTabActive => SelectedTabIndex == (int)WorkspaceTab.ConnectionAndDevice;
    public bool IsLogsTabActive => SelectedTabIndex == (int)WorkspaceTab.Logs;
    public bool IsSettingsTabActive => SelectedTabIndex == (int)WorkspaceTab.Settings;

    public bool IsFilterAll => string.Equals(CatalogFilterKey, "All", StringComparison.OrdinalIgnoreCase);
    public bool IsFilterCom => string.Equals(CatalogFilterKey, "COM", StringComparison.OrdinalIgnoreCase);
    public bool IsFilterNfc => string.Equals(CatalogFilterKey, "NFC", StringComparison.OrdinalIgnoreCase);
    public bool IsFilterDali => string.Equals(CatalogFilterKey, "DALI", StringComparison.OrdinalIgnoreCase);
    public bool IsFilterFavorites => string.Equals(CatalogFilterKey, "Favorites", StringComparison.OrdinalIgnoreCase);

    public string CatalogCountText => IsCatalogLoaded
        ? AppStrings.Format("Str_CatalogCountFormat", FilteredModels.Count, AllModels.Count)
        : AppStrings.Get("Str_CatalogNotLoadedYet");

    public string FavoritesCountText => AppStrings.Format("Str_SettingsFavoritesCountFormat", _favoriteModelIds.Count);

    public string AppDataDirectory => _settingsService.BaseDirectory;

    public string AppVersionText => AppVersionInfo.GetDisplayVersion(typeof(MainViewModel).Assembly);

    public string HeaderUpdateBadgeText => string.IsNullOrWhiteSpace(AvailableUpdateVersion)
        ? string.Empty
        : AppStrings.Format("Str_UpdateAvailableBadgeFormat", AvailableUpdateVersion);

    public bool CanInstallAvailableUpdate => HasAvailableUpdate && !IsCheckingUpdates && !IsDownloadingUpdate;

    public bool CanOpenReleasePage => !string.IsNullOrWhiteSpace(_latestUpdateResult?.ReleaseHtmlUrl);

    public Func<Task>? RequestShutdownForUpdateHandler { get; set; }

    public string ActiveModelStatusText => ParameterEditor.Schema is { } schema
        ? AppStrings.Format("Str_StatusBarActiveModelFormat", schema.ModelId)
        : AppStrings.Get("Str_StatusBarActiveModelNone");

    public string WindowTitle => string.IsNullOrWhiteSpace(DeviceBar.SelectedBrandId)
        ? AppStrings.Get("Str_AppTitle")
        : AppStrings.Format("Str_WindowTitleFormat", DeviceBar.SelectedBrandId);

    public bool CanReadDriver =>
        !IsBusy &&
        DeviceBar.IsConnected &&
        (DeviceBar.ActiveCapabilities?.SupportsDriverReadWrite ?? false);

    public bool CanWriteDriver =>
        !IsBusy &&
        DeviceBar.IsConnected &&
        ParameterEditor.HasSchema &&
        (DeviceBar.ActiveCapabilities?.SupportsDriverReadWrite ?? false);

    public bool CanVerifyDriver => CanWriteDriver;

    public bool CanReadProgrammer =>
        !IsBusy &&
        DeviceBar.IsConnected &&
        (DeviceBar.ActiveCapabilities?.SupportsProgrammerMemory ?? false);

    public bool CanWriteProgrammer =>
        !IsBusy &&
        DeviceBar.IsConnected &&
        ParameterEditor.HasSchema &&
        (DeviceBar.ActiveCapabilities?.SupportsProgrammerMemory ?? false);

    public bool CanResetDefaults => !IsBusy && ParameterEditor.HasSchema;

    public bool CanLoadCatalogModel => !IsBusy && SelectedModel is not null;

    public bool ShowDisconnectedActionHint => !DeviceBar.IsConnected;

    public bool HasOperationBanner => OperationBannerSeverity != OperationBannerSeverity.None;

    public bool IsOperationBannerSuccess => OperationBannerSeverity == OperationBannerSeverity.Success;

    public bool IsOperationBannerWarning => OperationBannerSeverity == OperationBannerSeverity.Warning;

    public bool IsOperationBannerError => OperationBannerSeverity == OperationBannerSeverity.Error;

    public bool HasOperationBannerDetail => !string.IsNullOrWhiteSpace(OperationBannerDetail);

    public bool HasSessionWriteCount => SessionWriteCount > 0;

    public string WriteDriverButtonText => ConfirmBeforeWrite
        ? AppStrings.Get("Str_WriteDriver")
        : AppStrings.Get("Str_WriteDriverDirect");

    public string WriteProgrammerButtonText => ConfirmBeforeWrite
        ? AppStrings.Get("Str_WriteProgrammer")
        : AppStrings.Get("Str_WriteProgrammerDirect");

    public Func<WriteDiffViewModel, bool?>? ShowWriteDiffDialogHandler { get; set; }

    public Func<bool>? IsShiftPressedHandler { get; set; }

    public Action<bool>? PlayAudioCueHandler { get; set; }

    public Action<ParameterEditorViewModel>? ShowModelDetailsHandler { get; set; }

    public Func<IReadOnlyList<string>, string?>? PickImportFilePathHandler { get; set; }

    public Func<IReadOnlyList<string>, string, string?>? PickExportFilePathHandler { get; set; }

    public Func<string, string?>? PickSaveLogPathHandler { get; set; }

    public Action<string>? CopyTextToClipboardHandler { get; set; }

    partial void OnSelectedTabIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsProgrammingTabActive));
        OnPropertyChanged(nameof(IsModelCatalogTabActive));
        OnPropertyChanged(nameof(IsConnectionTabActive));
        OnPropertyChanged(nameof(IsLogsTabActive));
        OnPropertyChanged(nameof(IsSettingsTabActive));

        if (value == (int)WorkspaceTab.ModelCatalog &&
            !IsCatalogLoaded &&
            !IsCatalogLoading &&
            _initialized &&
            _activeHost is not null)
        {
            _ = EnsureCatalogLoadedAsync();
        }
    }

    partial void OnCatalogSearchTextChanged(string value) => ApplyModelFilter();

    partial void OnCatalogFilterKeyChanged(string value)
    {
        OnPropertyChanged(nameof(IsFilterAll));
        OnPropertyChanged(nameof(IsFilterCom));
        OnPropertyChanged(nameof(IsFilterNfc));
        OnPropertyChanged(nameof(IsFilterDali));
        OnPropertyChanged(nameof(IsFilterFavorites));
        ApplyModelFilter();
    }

    partial void OnSelectedTransportFilterChanged(TransportFilterOption? value) => ApplyModelFilter();

    partial void OnIsCatalogLoadedChanged(bool value) => OnPropertyChanged(nameof(CatalogCountText));

    partial void OnIsBusyChanged(bool value)
    {
        DeviceBar.IsBusy = value;
        NotifyActionCommands();
    }

    partial void OnSelectedModelChanged(CatalogModelItemViewModel? value)
    {
        LoadCatalogModelCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanLoadCatalogModel));
    }

    partial void OnAutoCheckUpdatesOnStartupChanged(bool value)
    {
        if (_initialized)
        {
            SaveCurrentSettings();
        }
    }

    partial void OnConfirmBeforeWriteChanged(bool value)
    {
        OnPropertyChanged(nameof(WriteDriverButtonText));
        OnPropertyChanged(nameof(WriteProgrammerButtonText));

        if (_initialized)
        {
            SaveCurrentSettings();
        }
    }

    partial void OnPlaySoundOnWriteCompleteChanged(bool value)
    {
        if (_initialized)
        {
            SaveCurrentSettings();
        }
    }

    partial void OnOperationBannerSeverityChanged(OperationBannerSeverity value)
    {
        OnPropertyChanged(nameof(HasOperationBanner));
        OnPropertyChanged(nameof(IsOperationBannerSuccess));
        OnPropertyChanged(nameof(IsOperationBannerWarning));
        OnPropertyChanged(nameof(IsOperationBannerError));
    }

    partial void OnOperationBannerDetailChanged(string value)
    {
        OnPropertyChanged(nameof(HasOperationBannerDetail));
    }

    partial void OnSessionWriteCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasSessionWriteCount));
    }

    partial void OnHasAvailableUpdateChanged(bool value) => NotifyUpdateCommands();

    partial void OnAvailableUpdateVersionChanged(string value) => OnPropertyChanged(nameof(HeaderUpdateBadgeText));

    partial void OnIsCheckingUpdatesChanged(bool value) => NotifyUpdateCommands();

    partial void OnIsDownloadingUpdateChanged(bool value) => NotifyUpdateCommands();

    partial void OnSelectedLanguageChanged(LanguageOption? value)
    {
        if (_suppressLanguageChange || value is null)
        {
            return;
        }

        if (!string.Equals(value.Code, LocalizationService.CurrentLanguageCode, StringComparison.OrdinalIgnoreCase))
        {
            LocalizationService.ApplyLanguage(value.Code);
        }

        if (_initialized)
        {
            SaveCurrentSettings();
        }
    }

    public async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }

        var settings = _settingsService.Load();
        CaptureConsole.IsExpanded = settings.IsCaptureConsoleExpanded;
        AutoCheckUpdatesOnStartup = settings.AutoCheckUpdatesOnStartup;
        ConfirmBeforeWrite = settings.ConfirmBeforeWrite;
        PlaySoundOnWriteComplete = settings.PlaySoundOnWriteComplete;

        var resolvedLang = LocalizationService.ResolveInitialLanguageCode(settings.LanguageCode);
        if (!string.Equals(resolvedLang, LocalizationService.CurrentLanguageCode, StringComparison.OrdinalIgnoreCase))
        {
            LocalizationService.ApplyLanguage(resolvedLang);
        }

        _suppressLanguageChange = true;
        SelectedLanguage = ResolveLanguageOption(resolvedLang);
        _suppressLanguageChange = false;

        _favoriteModelIds.Clear();
        if (settings.FavoriteModelIds is not null)
        {
            foreach (var fav in settings.FavoriteModelIds)
            {
                if (!string.IsNullOrWhiteSpace(fav))
                {
                    _favoriteModelIds.Add(fav.Trim());
                }
            }
        }

        OnPropertyChanged(nameof(FavoritesCountText));

        DeviceBar.Brands.Clear();
        foreach (var brand in _adapterRegistry.RegisteredBrands)
        {
            DeviceBar.Brands.Add(brand);
        }

        var initialBrand = !string.IsNullOrWhiteSpace(settings.LastBrandId) &&
                           DeviceBar.Brands.Contains(settings.LastBrandId, StringComparer.OrdinalIgnoreCase)
            ? DeviceBar.Brands.First(b => string.Equals(b, settings.LastBrandId, StringComparison.OrdinalIgnoreCase))
            : DeviceBar.Brands.FirstOrDefault();

        _suppressBrandChange = true;
        DeviceBar.SelectedBrandId = initialBrand;
        _suppressBrandChange = false;
        _initialized = true;

        OnPropertyChanged(nameof(WindowTitle));

        if (!string.IsNullOrWhiteSpace(initialBrand))
        {
            await SwitchBrandAsync(initialBrand, settings.LastPortId);
        }
    }

    [RelayCommand(CanExecute = nameof(CanRefreshPorts))]
    private async Task RefreshPortsAsync()
    {
        if (IsBusy)
        {
            return;
        }

        await ExecuteSafeAsync(async () =>
        {
            await RefreshPortsInternalAsync(preferredPortId: null);
        });
    }

    private bool CanRefreshPorts => !IsBusy;

    private bool CanBindPort => DeviceBar.CanBindPort;

    private bool CanUnbindPort => DeviceBar.CanUnbindPort;

    private bool CanToggleConnect => DeviceBar.CanConnect;

    private bool CanImportVendorFile => DeviceBar.CanImportVendorFile;

    private bool CanExportVendorFile => DeviceBar.CanExportVendorFile && ParameterEditor.HasSchema;

    [RelayCommand(CanExecute = nameof(CanBindPort))]
    private void BindPort()
    {
        var port = DeviceBar.SelectedPort?.Port;
        var brand = DeviceBar.SelectedBrandId;
        if (port is null || string.IsNullOrWhiteSpace(brand))
        {
            return;
        }

        _portBindingStore.SaveBinding(port.PortId, brand);
        RefreshPortsLocalBindingOverlay(port.PortId);
        StatusText = AppStrings.Format("Str_StatusPortBoundFormat", port.PortId, brand);
    }

    [RelayCommand(CanExecute = nameof(CanUnbindPort))]
    private void UnbindPort()
    {
        var port = DeviceBar.SelectedPort?.Port;
        if (port is null)
        {
            return;
        }

        _portBindingStore.RemoveBinding(port.PortId);
        RefreshPortsLocalBindingOverlay(port.PortId);
        StatusText = AppStrings.Format("Str_StatusPortUnboundFormat", port.PortId);
    }

    [RelayCommand(CanExecute = nameof(CanToggleConnect))]
    private async Task ToggleConnectAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (DeviceBar.IsConnected)
        {
            await ExecuteSafeAsync(DisconnectActiveAsync);
            return;
        }

        var selectedPort = DeviceBar.SelectedPort?.Port;
        var brandId = DeviceBar.SelectedBrandId;
        if (selectedPort is null || string.IsNullOrWhiteSpace(brandId))
        {
            StatusText = AppStrings.Get("Str_StatusPortRequired");
            return;
        }

        await ExecuteSafeAsync(async () =>
        {
            var host = await EnsureActiveHostAsync(brandId);
            await _leaseManager.AcquireAsync(
                brandId,
                selectedPort.PortId,
                selectedPort.Kind,
                DisconnectLeaseOwnerAsync);

            try
            {
                await host.ConnectAsync(selectedPort.PortId, selectedPort.Kind);
                DeviceBar.IsConnected = true;
                DeviceBar.ConnectedPortId = selectedPort.PortId;
                DeviceBar.ConnectedTransport = selectedPort.Kind;
                UpdateLeaseStatus();

                StatusText = AppStrings.Format(
                    "Str_StatusConnectedFormat",
                    selectedPort.PortId,
                    FormatTransportKind(selectedPort.Kind));
                SaveCurrentSettings();
            }
            catch
            {
                await _leaseManager.ReleaseAsync(brandId);
                DeviceBar.IsConnected = false;
                DeviceBar.ConnectedPortId = null;
                DeviceBar.ConnectedTransport = null;
                UpdateLeaseStatus();
                throw;
            }
        });
    }

    [RelayCommand]
    private void SelectTab(object? tabParam)
    {
        if (tabParam is int intVal && intVal is >= 0 and <= 4)
        {
            SelectedTabIndex = intVal;
        }
        else if (tabParam is string strVal && int.TryParse(strVal, out var parsed) && parsed is >= 0 and <= 4)
        {
            SelectedTabIndex = parsed;
        }
    }

    [RelayCommand]
    private void OpenModelCatalog()
    {
        SelectedTabIndex = (int)WorkspaceTab.ModelCatalog;
    }

    [RelayCommand]
    private void SelectCatalogFilter(string? filterKey)
    {
        if (!string.IsNullOrWhiteSpace(filterKey))
        {
            CatalogFilterKey = filterKey;
        }
    }

    [RelayCommand(CanExecute = nameof(CanLoadCatalogModel))]
    private async Task LoadCatalogModelAsync(CatalogModelItemViewModel? item = null)
    {
        var target = item ?? SelectedModel;
        if (target is null || _activeHost is null)
        {
            return;
        }

        SelectedModel = target;
        await ExecuteSafeAsync(async () =>
        {
            await LoadModelSchemaInternalAsync(_activeHost, target.ModelId);
            SelectedTabIndex = (int)WorkspaceTab.Programming;
        });
    }

    [RelayCommand]
    private void ToggleFavoriteModel(CatalogModelItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        var nextState = !item.IsFavorite;
        item.IsFavorite = nextState;

        if (nextState)
        {
            _favoriteModelIds.Add(item.ModelId);
        }
        else
        {
            _favoriteModelIds.Remove(item.ModelId);
        }

        OnPropertyChanged(nameof(FavoritesCountText));
        SaveCurrentSettings();
        ApplyModelFilter();
    }

    [RelayCommand]
    private void ShowModelDetails()
    {
        if (!ParameterEditor.HasSchema)
        {
            return;
        }

        ShowModelDetailsHandler?.Invoke(ParameterEditor);
    }

    [RelayCommand(CanExecute = nameof(CanReadDriver))]
    private async Task ReadDriverAsync()
    {
        if (!CanReadDriver || _activeHost is null)
        {
            if (!DeviceBar.IsConnected)
            {
                StatusText = AppStrings.Get("Str_StatusConnectRequired");
            }

            return;
        }

        if (!DeviceBar.TryBuildTargetAddress(out var target, out var targetError))
        {
            StatusText = targetError!;
            return;
        }

        await ExecuteSafeAsync(async () =>
        {
            ClearOperationBanner();
            var snapshot = await _activeHost.ReadDriverAsync(modelId: null, target);
            var resolvedModelId = string.IsNullOrWhiteSpace(snapshot.ModelId)
                ? snapshot.ReportedHardwareModelId
                : snapshot.ModelId;

            if (!string.IsNullOrWhiteSpace(resolvedModelId) &&
                (ParameterEditor.Schema is null ||
                 !string.Equals(ParameterEditor.Schema.ModelId, resolvedModelId, StringComparison.OrdinalIgnoreCase)))
            {
                SessionWriteCount = 0;
                var schema = await _activeHost.GetModelSchemaAsync(resolvedModelId);
                ParameterEditor.LoadSchema(schema);
                SyncCatalogSelection(resolvedModelId);
            }

            var hwModel = snapshot.ReportedHardwareModelId ?? resolvedModelId ?? AppStrings.Get("Str_UnknownHardwareModel");
            ParameterEditor.ApplySnapshot(
                snapshot,
                setAsLiveBaseline: true,
                AppStrings.Format("Str_BaselineLiveReadFormat", hwModel),
                "Str_BaselineLiveReadFormat",
                hwModel);
            NotifyActionCommands();
            StatusText = AppStrings.Format("Str_StatusReadDriverOkFormat", resolvedModelId ?? hwModel);
        });
    }

    [RelayCommand(CanExecute = nameof(CanVerifyDriver))]
    private async Task VerifyDriverAsync()
    {
        if (!CanVerifyDriver || _activeHost is null || ParameterEditor.Schema is null)
        {
            if (!DeviceBar.IsConnected)
            {
                StatusText = AppStrings.Get("Str_StatusConnectRequired");
            }

            return;
        }

        if (!DeviceBar.TryBuildTargetAddress(out var target, out var targetError))
        {
            StatusText = targetError!;
            return;
        }

        var schema = ParameterEditor.Schema;
        var proposed = ParameterEditor.BuildProposedSnapshot();

        await ExecuteSafeAsync(async () =>
        {
            StatusText = AppStrings.Get("Str_StatusVerifyingDriver");
            var snapshot = await _activeHost.ReadDriverAsync(modelId: null, target);

            var reportedModelId = !string.IsNullOrWhiteSpace(snapshot.ReportedHardwareModelId)
                ? snapshot.ReportedHardwareModelId
                : snapshot.ModelId;

            if (!string.IsNullOrWhiteSpace(reportedModelId) &&
                !string.Equals(reportedModelId.Trim(), schema.ModelId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                var capturedReported = reportedModelId;
                var capturedExpected = schema.ModelId;
                ShowOperationBanner(
                    OperationBannerSeverity.Warning,
                    "Str_BannerVerifyModelMismatchTitle",
                    () => AppStrings.Format("Str_BannerVerifyModelMismatchDetailFormat", capturedReported, capturedExpected),
                    driverNumber: null);
                StatusText = AppStrings.Format("Str_BannerVerifyModelMismatchDetailFormat", capturedReported, capturedExpected);
                PlayAudioCue(isSuccess: false);
                return;
            }

            var comparison = _writeSafetyCoordinator.CompareReadback(schema, proposed, snapshot);
            if (comparison.Mismatches.Count == 0)
            {
                ShowOperationBanner(
                    OperationBannerSeverity.Success,
                    "Str_BannerVerifyMatchedTitle",
                    () => AppStrings.Get("Str_BannerVerifyMatchedDetail"),
                    driverNumber: null);
                StatusText = AppStrings.Format("Str_StatusVerifyMatchedFormat", schema.ModelId);
                PlayAudioCue(isSuccess: true);
            }
            else
            {
                var capturedMismatches = comparison.Mismatches.ToArray();
                ShowOperationBanner(
                    OperationBannerSeverity.Warning,
                    "Str_BannerVerifyMismatchTitle",
                    () =>
                    {
                        var summary = string.Join("; ", capturedMismatches.Take(3).Select(m =>
                        {
                            var label = LocalizationService.TranslateParameterLabel(m.Key, m.Label);
                            var unitSuffix = string.IsNullOrWhiteSpace(m.Unit) ? string.Empty : $" {m.Unit}";
                            return $"{label}: {m.Baseline.ToDisplayString()}{unitSuffix} → {m.Proposed.ToDisplayString()}{unitSuffix}";
                        }));
                        if (capturedMismatches.Length > 3)
                        {
                            summary += $" (+{capturedMismatches.Length - 3})";
                        }

                        return AppStrings.Format("Str_BannerVerifyMismatchDetailFormat", capturedMismatches.Length, summary);
                    },
                    driverNumber: null);
                StatusText = AppStrings.Format("Str_StatusVerifyMismatchFormat", schema.ModelId, capturedMismatches.Length);
                PlayAudioCue(isSuccess: false);
            }
        });
    }

    [RelayCommand(CanExecute = nameof(CanWriteDriver))]
    private Task WriteDriverAsync() => WriteDriverInternalAsync(forcePreviewOverride: false);

    [RelayCommand(CanExecute = nameof(CanWriteDriver))]
    private Task WriteDriverWithPreviewAsync() => WriteDriverInternalAsync(forcePreviewOverride: true);

    private async Task WriteDriverInternalAsync(bool forcePreviewOverride)
    {
        if (!CanWriteDriver || ParameterEditor.Schema is null)
        {
            StatusText = AppStrings.Get("Str_StatusConnectRequired");
            return;
        }

        if (!DeviceBar.TryBuildTargetAddress(out var target, out var targetError))
        {
            StatusText = targetError!;
            return;
        }

        var schema = ParameterEditor.Schema;
        var proposed = ParameterEditor.BuildProposedSnapshot();
        var liveBaseline = ParameterEditor.LiveReadBaseline;
        var preflight = _writeSafetyCoordinator.BuildPreflight(schema, proposed, liveBaseline);

        await ExecuteWriteOrShowDialogAsync(
            WriteTargetKind.Driver,
            schema,
            preflight,
            forcePreviewOverride,
            async (forceOverride, ct) =>
            {
                try
                {
                    var host = await EnsureActiveHostAsync(schema.BrandId, ct);
                    var result = await _writeSafetyCoordinator.ExecuteWriteAsync(
                        host,
                        schema,
                        proposed,
                        liveBaseline,
                        forceOverride,
                        target,
                        ct);

                    if (result.Succeeded)
                    {
                        var hwModel = result.ReadbackSnapshot?.ReportedHardwareModelId
                            ?? liveBaseline?.ReportedHardwareModelId
                            ?? schema.ModelId;
                        var newBaseline = (result.ReadbackSnapshot ?? proposed) with
                        {
                            ReportedHardwareModelId = hwModel,
                            IsFromLiveRead = result.VerifiedByReadback
                        };
                        ParameterEditor.ApplySnapshot(
                            newBaseline,
                            setAsLiveBaseline: true,
                            AppStrings.Format("Str_BaselineLiveReadFormat", hwModel),
                            "Str_BaselineLiveReadFormat",
                            hwModel);

                        SessionWriteCount++;
                        ShowWriteResultBanner(result, schema.ModelId, SessionWriteCount);
                        PlayAudioCue(isSuccess: true);

                        StatusText = result.VerifiedByReadback
                            ? AppStrings.Format("Str_StatusWriteDriverVerifiedFormat", schema.ModelId)
                            : AppStrings.Format("Str_StatusWriteDriverUnverifiedFormat", schema.ModelId);
                    }
                    else
                    {
                        var errText = result.ErrorMessage ?? string.Empty;
                        ShowOperationBanner(
                            OperationBannerSeverity.Error,
                            "Str_BannerWriteFailedTitle",
                            () => errText,
                            driverNumber: null);
                        PlayAudioCue(isSuccess: false);
                        StatusText = AppStrings.Format("Str_StatusWriteFailedFormat", errText);
                    }

                    return result;
                }
                catch (AdapterCrashedException ex)
                {
                    HandleAdapterCrash(schema.BrandId, ex);
                    throw;
                }
            });
    }

    [RelayCommand(CanExecute = nameof(CanReadProgrammer))]
    private async Task ReadProgrammerAsync()
    {
        if (!CanReadProgrammer || _activeHost is null)
        {
            return;
        }

        await ExecuteSafeAsync(async () =>
        {
            ClearOperationBanner();
            var snapshot = await _activeHost.ReadProgrammerAsync(modelId: null);
            var resolvedModelId = string.IsNullOrWhiteSpace(snapshot.ModelId)
                ? snapshot.ReportedHardwareModelId
                : snapshot.ModelId;

            if (!string.IsNullOrWhiteSpace(resolvedModelId) &&
                (ParameterEditor.Schema is null ||
                 !string.Equals(ParameterEditor.Schema.ModelId, resolvedModelId, StringComparison.OrdinalIgnoreCase)))
            {
                var schema = await _activeHost.GetModelSchemaAsync(resolvedModelId);
                ParameterEditor.LoadSchema(schema);
                SyncCatalogSelection(resolvedModelId);
            }

            var hwModel = snapshot.ReportedHardwareModelId ?? resolvedModelId ?? AppStrings.Get("Str_UnknownHardwareModel");
            ParameterEditor.ApplySnapshot(
                snapshot,
                setAsLiveBaseline: true,
                AppStrings.Format("Str_BaselineProgrammerFormat", hwModel),
                "Str_BaselineProgrammerFormat",
                hwModel);
            NotifyActionCommands();
            StatusText = AppStrings.Format("Str_StatusReadProgrammerOkFormat", resolvedModelId ?? hwModel);
        });
    }

    [RelayCommand(CanExecute = nameof(CanWriteProgrammer))]
    private async Task WriteProgrammerAsync()
    {
        if (!CanWriteProgrammer || ParameterEditor.Schema is null)
        {
            return;
        }

        var schema = ParameterEditor.Schema;
        var proposed = ParameterEditor.BuildProposedSnapshot();
        var liveBaseline = ParameterEditor.LiveReadBaseline;
        var preflight = _writeSafetyCoordinator.BuildPreflight(schema, proposed, liveBaseline);

        await ExecuteWriteOrShowDialogAsync(
            WriteTargetKind.Programmer,
            schema,
            preflight,
            forcePreviewOverride: false,
            async (forceOverride, ct) =>
            {
                if (!preflight.IsValid)
                {
                    var details = string.Join("; ", preflight.ValidationIssues.Select(i => $"{i.Key}: {i.Message}"));
                    return new WriteExecutionResult(false, false, Array.Empty<ParameterDiffEntry>(), details);
                }

                if (preflight.HasModelMismatch && !forceOverride)
                {
                    var mismatchMsg = AppStrings.Format(
                        "Str_WriteDiffMismatchBannerFormat",
                        preflight.ReportedModelId ?? AppStrings.Get("Str_UnknownHardwareModel"),
                        preflight.SelectedModelId);
                    return new WriteExecutionResult(false, false, Array.Empty<ParameterDiffEntry>(), mismatchMsg);
                }

                try
                {
                    var host = await EnsureActiveHostAsync(schema.BrandId, ct);
                    await host.WriteProgrammerAsync(proposed, ct);

                    var caps = DeviceBar.ActiveCapabilities ?? await host.GetCapabilitiesAsync(ct);
                    if (caps.VerifiesDuringWrite)
                    {
                        var hwModel = liveBaseline?.ReportedHardwareModelId ?? schema.ModelId;
                        var verifiedBaseline = proposed with
                        {
                            ReportedHardwareModelId = hwModel,
                            IsFromLiveRead = true
                        };
                        ParameterEditor.ApplySnapshot(
                            verifiedBaseline,
                            setAsLiveBaseline: true,
                            AppStrings.Format("Str_BaselineProgrammerFormat", hwModel),
                            "Str_BaselineProgrammerFormat",
                            hwModel);
                        StatusText = AppStrings.Format("Str_StatusWriteDriverVerifiedFormat", schema.ModelId);
                        return new WriteExecutionResult(
                            Succeeded: true,
                            VerifiedByReadback: true,
                            ReadbackMismatches: Array.Empty<ParameterDiffEntry>(),
                            ErrorMessage: null,
                            ReadbackSnapshot: verifiedBaseline);
                    }

                    if (!caps.SupportsReadbackVerify)
                    {
                        StatusText = AppStrings.Format("Str_StatusWriteDriverUnverifiedFormat", schema.ModelId);
                        return new WriteExecutionResult(true, false, Array.Empty<ParameterDiffEntry>(), null);
                    }

                    var readback = await host.ReadProgrammerAsync(schema.ModelId, ct);
                    var comparison = _writeSafetyCoordinator.CompareReadback(schema, proposed, readback);
                    if (comparison.Mismatches.Count > 0)
                    {
                        var failMsg = AppStrings.Format("Str_WriteDiffResultMismatchHeaderFormat", comparison.Mismatches.Count);
                        StatusText = AppStrings.Format("Str_StatusWriteFailedFormat", failMsg);
                        return new WriteExecutionResult(
                            Succeeded: false,
                            VerifiedByReadback: false,
                            ReadbackMismatches: comparison.Mismatches,
                            ErrorMessage: failMsg,
                            ReadbackSnapshot: readback,
                            QuantizedAdjustments: comparison.QuantizedAdjustments);
                    }

                    var readbackHw = readback.ReportedHardwareModelId ?? schema.ModelId;
                    ParameterEditor.ApplySnapshot(
                        readback,
                        setAsLiveBaseline: true,
                        AppStrings.Format("Str_BaselineProgrammerFormat", readbackHw),
                        "Str_BaselineProgrammerFormat",
                        readbackHw);
                    StatusText = AppStrings.Format("Str_StatusWriteDriverVerifiedFormat", schema.ModelId);
                    return new WriteExecutionResult(
                        Succeeded: true,
                        VerifiedByReadback: true,
                        ReadbackMismatches: Array.Empty<ParameterDiffEntry>(),
                        ErrorMessage: null,
                        ReadbackSnapshot: readback,
                        QuantizedAdjustments: comparison.QuantizedAdjustments);
                }
                catch (AdapterCrashedException ex)
                {
                    HandleAdapterCrash(schema.BrandId, ex);
                    throw;
                }
            });
    }

    private async Task ExecuteWriteOrShowDialogAsync(
        WriteTargetKind targetKind,
        DriverSchema schema,
        WritePreflightReport preflight,
        bool forcePreviewOverride,
        Func<bool, CancellationToken, Task<WriteExecutionResult>> executeWriteAsync)
    {
        var dialogVm = new WriteDiffViewModel(targetKind, schema, preflight, executeWriteAsync);
        var forcePreview = forcePreviewOverride || (IsShiftPressedHandler?.Invoke() ?? false);
        var canDirectWrite = !ConfirmBeforeWrite &&
                             !forcePreview &&
                             preflight.IsValid &&
                             !preflight.HasModelMismatch;

        if (!canDirectWrite)
        {
            ShowWriteDiffDialogHandler?.Invoke(dialogVm);
            return;
        }

        WriteExecutionResult? failureResult = null;
        await ExecuteSafeAsync(async () =>
        {
            StatusText = AppStrings.Get("Str_WriteDiffExecuting");
            try
            {
                var result = await executeWriteAsync(false, CancellationToken.None);
                if (result.Succeeded)
                {
                    if (targetKind == WriteTargetKind.Programmer)
                    {
                        ShowWriteResultBanner(result, schema.ModelId, driverNumber: null);
                        PlayAudioCue(isSuccess: true);
                    }
                }
                else
                {
                    failureResult = result;
                    if (targetKind == WriteTargetKind.Programmer)
                    {
                        var errText = result.ErrorMessage ?? string.Empty;
                        ShowOperationBanner(
                            OperationBannerSeverity.Error,
                            "Str_BannerWriteFailedTitle",
                            () => errText,
                            driverNumber: null);
                        PlayAudioCue(isSuccess: false);
                    }
                }
            }
            catch (Exception ex)
            {
                failureResult = new WriteExecutionResult(
                    Succeeded: false,
                    VerifiedByReadback: false,
                    ReadbackMismatches: Array.Empty<ParameterDiffEntry>(),
                    ErrorMessage: ex.Message);
                var errMsg = ex.Message;
                ShowOperationBanner(
                    OperationBannerSeverity.Error,
                    "Str_BannerWriteFailedTitle",
                    () => errMsg,
                    driverNumber: null);
                PlayAudioCue(isSuccess: false);
                if (ex is not AdapterCrashedException)
                {
                    StatusText = AppStrings.Format("Str_StatusWriteFailedFormat", ex.Message);
                }
            }
        });

        if (failureResult is not null)
        {
            dialogVm.PopulateResult(failureResult);
            ShowWriteDiffDialogHandler?.Invoke(dialogVm);
        }
    }

    private void ShowWriteResultBanner(WriteExecutionResult result, string modelId, int? driverNumber)
    {
        var titleKey = result.VerifiedByReadback
            ? "Str_BannerWriteVerifiedTitle"
            : "Str_BannerWriteUnverifiedTitle";

        Func<string> detailFactory;
        if (result.QuantizedAdjustments is { Count: > 0 } adjustments)
        {
            var capturedAdjustments = adjustments.ToArray();
            detailFactory = () =>
            {
                var details = string.Join("; ", capturedAdjustments.Select(a =>
                {
                    var label = LocalizationService.TranslateParameterLabel(a.Key, a.Label);
                    var unitSuffix = string.IsNullOrWhiteSpace(a.Unit) ? string.Empty : $" {a.Unit}";
                    return $"{label}: {a.Proposed.ToDisplayString()}{unitSuffix} → {a.Baseline.ToDisplayString()}{unitSuffix}";
                }));
                return AppStrings.Format("Str_BannerWriteQuantizedDetailFormat", details);
            };
        }
        else
        {
            var capturedModelId = modelId;
            var verified = result.VerifiedByReadback;
            detailFactory = () => verified
                ? AppStrings.Format("Str_StatusWriteDriverVerifiedFormat", capturedModelId)
                : AppStrings.Format("Str_StatusWriteDriverUnverifiedFormat", capturedModelId);
        }

        ShowOperationBanner(OperationBannerSeverity.Success, titleKey, detailFactory, driverNumber);
    }

    private void ShowOperationBanner(
        OperationBannerSeverity severity,
        string titleResourceKey,
        Func<string>? detailFactory,
        int? driverNumber)
    {
        _bannerTitleKey = titleResourceKey;
        _bannerDetailFactory = detailFactory;
        _bannerTimestamp = DateTime.Now;
        _bannerDriverNumber = driverNumber;

        OperationBannerSeverity = severity;
        RefreshOperationBannerContent();
        _bannerElapsedTimer?.Start();
    }

    private void RefreshOperationBannerContent()
    {
        if (!HasOperationBanner || string.IsNullOrWhiteSpace(_bannerTitleKey))
        {
            return;
        }

        OperationBannerTitle = AppStrings.Get(_bannerTitleKey);
        OperationBannerDetail = _bannerDetailFactory?.Invoke() ?? string.Empty;
        RefreshOperationBannerMetaText();
    }

    private void RefreshOperationBannerMetaText()
    {
        if (!HasOperationBanner || !_bannerTimestamp.HasValue)
        {
            OperationBannerMetaText = string.Empty;
            return;
        }

        var parts = new List<string>(3);
        if (_bannerDriverNumber is > 0)
        {
            parts.Add(AppStrings.Format("Str_BannerDriverCountFormat", _bannerDriverNumber.Value));
        }

        var elapsed = DateTime.Now - _bannerTimestamp.Value;
        var elapsedSeconds = Math.Max(0, (int)elapsed.TotalSeconds);
        string elapsedText;
        if (elapsedSeconds < 2)
        {
            elapsedText = AppStrings.Get("Str_BannerElapsedJustNow");
        }
        else if (elapsedSeconds < 60)
        {
            elapsedText = AppStrings.Format("Str_BannerElapsedSecondsFormat", elapsedSeconds);
        }
        else
        {
            elapsedText = AppStrings.Format("Str_BannerElapsedMinutesFormat", Math.Max(1, (int)elapsed.TotalMinutes));
        }

        parts.Add(elapsedText);
        parts.Add(_bannerTimestamp.Value.ToString("HH:mm:ss", LocalizationService.CurrentUiCulture));
        OperationBannerMetaText = string.Join("  ·  ", parts);
    }

    private void ClearOperationBanner()
    {
        _bannerElapsedTimer?.Stop();
        _bannerTitleKey = null;
        _bannerDetailFactory = null;
        _bannerTimestamp = null;
        _bannerDriverNumber = null;
        OperationBannerSeverity = OperationBannerSeverity.None;
        OperationBannerTitle = string.Empty;
        OperationBannerDetail = string.Empty;
        OperationBannerMetaText = string.Empty;
    }

    private void PlayAudioCue(bool isSuccess)
    {
        if (!PlaySoundOnWriteComplete)
        {
            return;
        }

        if (PlayAudioCueHandler is not null)
        {
            PlayAudioCueHandler.Invoke(isSuccess);
            return;
        }

        try
        {
            if (isSuccess)
            {
                SystemSounds.Asterisk.Play();
            }
            else
            {
                SystemSounds.Hand.Play();
            }
        }
        catch
        {
            // Audio feedback is best-effort.
        }
    }

    [RelayCommand]
    private void DismissOperationBanner()
    {
        ClearOperationBanner();
    }

    [RelayCommand]
    private void ResetSessionWriteCount()
    {
        SessionWriteCount = 0;
        if (_bannerDriverNumber is not null)
        {
            _bannerDriverNumber = null;
            RefreshOperationBannerMetaText();
        }
    }

    [RelayCommand(CanExecute = nameof(CanResetDefaults))]
    private void ResetDefaults()
    {
        ClearOperationBanner();
        ParameterEditor.ResetToDefaults();
        NotifyActionCommands();
    }

    [RelayCommand(CanExecute = nameof(CanImportVendorFile))]
    private async Task ImportVendorFileAsync()
    {
        if (!DeviceBar.CanImportVendorFile || _activeHost is null)
        {
            return;
        }

        var extensions = DeviceBar.ActiveCapabilities?.VendorFileExtensions ?? Array.Empty<string>();
        var path = PickImportFilePathHandler?.Invoke(extensions);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        await ExecuteSafeAsync(async () =>
        {
            var vendorFile = await _activeHost.ImportVendorFileAsync(path);
            var matchingModel = AllModels.FirstOrDefault(m =>
                string.Equals(m.ModelId, vendorFile.ModelId, StringComparison.OrdinalIgnoreCase));

            if (matchingModel is not null)
            {
                SelectedModel = matchingModel;
            }

            var schema = await _activeHost.GetModelSchemaAsync(vendorFile.ModelId);
            SessionWriteCount = 0;
            ClearOperationBanner();
            ParameterEditor.LoadSchema(schema);
            var vendorFileName = Path.GetFileName(vendorFile.FilePath);
            ParameterEditor.ApplySnapshot(
                vendorFile.Snapshot,
                setAsLiveBaseline: false,
                AppStrings.Format("Str_BaselineVendorFileFormat", vendorFileName),
                "Str_BaselineVendorFileFormat",
                vendorFileName);

            SelectedTabIndex = (int)WorkspaceTab.Programming;
            NotifyActionCommands();
            StatusText = AppStrings.Format("Str_StatusImportOkFormat", Path.GetFileName(vendorFile.FilePath), vendorFile.ModelId);
        });
    }

    [RelayCommand(CanExecute = nameof(CanExportVendorFile))]
    private async Task ExportVendorFileAsync()
    {
        if (!DeviceBar.CanExportVendorFile || _activeHost is null || ParameterEditor.Schema is null)
        {
            return;
        }

        var invalidParams = ParameterEditor.GetInvalidParameterLabels();
        if (invalidParams.Count > 0)
        {
            StatusText = AppStrings.Format(
                "Str_StatusExportInvalidValuesFormat",
                string.Join(", ", invalidParams));
            return;
        }

        var proposedSnapshot = ParameterEditor.BuildProposedSnapshot();
        var preflight = _writeSafetyCoordinator.BuildPreflight(
            ParameterEditor.Schema,
            proposedSnapshot,
            ParameterEditor.LiveReadBaseline);
        if (!preflight.IsValid)
        {
            StatusText = AppStrings.Format(
                "Str_StatusExportInvalidValuesFormat",
                string.Join("; ", preflight.ValidationIssues.Select(i => i.Message)));
            return;
        }

        var extensions = DeviceBar.ActiveCapabilities?.VendorFileExtensions ?? Array.Empty<string>();
        var suggestedName = ParameterEditor.Schema.ModelId;
        var path = PickExportFilePathHandler?.Invoke(extensions, suggestedName);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        await ExecuteSafeAsync(async () =>
        {
            await _activeHost.ExportVendorFileAsync(path, proposedSnapshot);
            StatusText = AppStrings.Format("Str_StatusExportOkFormat", Path.GetFileName(path));
        });
    }

    [RelayCommand]
    private void CopyCaptureLog()
    {
        var text = CaptureConsole.BuildLogText(out var exportedCount);
        try
        {
            CopyTextToClipboardHandler?.Invoke(text);
            StatusText = AppStrings.Format("Str_StatusCopiedLogFormat", exportedCount);
        }
        catch (Exception ex)
        {
            var brand = DeviceBar.SelectedBrandId ?? string.Empty;
            CaptureConsole.AppendDiagnostic(brand, ex.Message, isError: true);
            StatusText = AppStrings.Format("Str_StatusCopyLogFailedFormat", ex.Message);
        }
    }

    [RelayCommand]
    private async Task SaveCaptureLogAsync()
    {
        var defaultFileName = $"blp-capture-{DateTime.Now:yyyyMMdd-HHmmss}.log";
        var path = PickSaveLogPathHandler?.Invoke(defaultFileName);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        await ExecuteSafeAsync(async () =>
        {
            var text = CaptureConsole.BuildLogText(out var exportedCount);
            await File.WriteAllTextAsync(path, text);
            StatusText = AppStrings.Format("Str_StatusSavedLogFormat", exportedCount, Path.GetFileName(path));
        });
    }

    public async Task CheckForUpdatesSilentlyInBackgroundAsync()
    {
        try
        {
            await Task.Delay(2500);
            if (!AutoCheckUpdatesOnStartup || IsCheckingUpdates || IsDownloadingUpdate)
            {
                return;
            }

            var currentVersion = AppVersionInfo.GetCurrentVersion(typeof(MainViewModel).Assembly);
            var result = await _updateService.CheckForUpdateAsync(currentVersion, AppContext.BaseDirectory);
            if (result.Status == UpdateCheckStatus.UpdateAvailable)
            {
                ApplyUpdateCheckResult(result);
            }
        }
        catch
        {
            // Startup update check is strictly best-effort and silent on network/404 failure.
        }
    }

    [RelayCommand]
    private void OpenUpdateSettings()
    {
        SelectedTabIndex = (int)WorkspaceTab.Settings;
    }

    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    private async Task CheckForUpdatesAsync()
    {
        IsCheckingUpdates = true;
        UpdateStatusText = AppStrings.Get("Str_UpdateStatusChecking");

        try
        {
            var currentVersion = AppVersionInfo.GetCurrentVersion(typeof(MainViewModel).Assembly);
            var result = await _updateService.CheckForUpdateAsync(currentVersion, AppContext.BaseDirectory);
            ApplyUpdateCheckResult(result);
        }
        catch (Exception ex)
        {
            UpdateStatusText = AppStrings.Format("Str_UpdateStatusErrorFormat", ex.Message);
        }
        finally
        {
            IsCheckingUpdates = false;
        }
    }

    private bool CanCheckForUpdates() => !IsCheckingUpdates && !IsDownloadingUpdate;

    [RelayCommand(CanExecute = nameof(CanInstallAvailableUpdate))]
    private async Task InstallAvailableUpdateAsync()
    {
        if (_latestUpdateResult is not { Status: UpdateCheckStatus.UpdateAvailable } update)
        {
            return;
        }

        IsDownloadingUpdate = true;
        UpdateDownloadProgressPercent = 0;

        try
        {
            var progress = new Progress<UpdateDownloadProgress>(p =>
            {
                UpdateDownloadProgressPercent = p.Percentage;
                UpdateStatusText = AppStrings.Format("Str_UpdateDownloadingFormat", p.StageMessage, p.Percentage);
            });

            var prepared = await _updateService.DownloadAndPrepareUpdateAsync(
                update,
                AppContext.BaseDirectory,
                progress);

            UpdateStatusText = AppStrings.Get("Str_UpdateApplyingRestart");
            SaveCurrentSettings();

            var appExePath = Path.Combine(AppContext.BaseDirectory, "BlackLightProgrammer.App.exe");
            UpdateService.LaunchUpdaterScript(prepared, Environment.ProcessId, appExePath);

            if (RequestShutdownForUpdateHandler is not null)
            {
                await RequestShutdownForUpdateHandler.Invoke();
            }
        }
        catch (Exception ex)
        {
            UpdateStatusText = AppStrings.Format("Str_UpdateStatusErrorFormat", ex.Message);
        }
        finally
        {
            IsDownloadingUpdate = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenReleasePage))]
    private void OpenReleasePage()
    {
        var url = _latestUpdateResult?.ReleaseHtmlUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        Process.Start(new ProcessStartInfo(url)
        {
            UseShellExecute = true
        });
    }

    private void ApplyUpdateCheckResult(UpdateCheckResult result)
    {
        _latestUpdateResult = result;
        OnPropertyChanged(nameof(CanOpenReleasePage));
        OpenReleasePageCommand.NotifyCanExecuteChanged();

        switch (result.Status)
        {
            case UpdateCheckStatus.UpdateAvailable:
                AvailableUpdateVersion = result.LatestVersion ?? string.Empty;
                AvailableUpdateNotes = result.ReleaseNotes ?? string.Empty;
                AvailableUpdatePackageSummary = FormatUpdatePackageSummary(result);
                HasAvailableUpdate = true;
                UpdateStatusText = AppStrings.Format("Str_UpdateStatusAvailableFormat", AvailableUpdateVersion);
                break;

            case UpdateCheckStatus.UpToDate:
                HasAvailableUpdate = false;
                AvailableUpdateVersion = string.Empty;
                AvailableUpdateNotes = string.Empty;
                AvailableUpdatePackageSummary = string.Empty;
                UpdateStatusText = AppStrings.Get("Str_UpdateStatusUpToDate");
                break;

            case UpdateCheckStatus.NoReleasesFound:
                HasAvailableUpdate = false;
                AvailableUpdateVersion = string.Empty;
                AvailableUpdateNotes = string.Empty;
                AvailableUpdatePackageSummary = string.Empty;
                UpdateStatusText = AppStrings.Get("Str_UpdateStatusNoReleases");
                break;

            default:
                HasAvailableUpdate = false;
                UpdateStatusText = AppStrings.Format(
                    "Str_UpdateStatusErrorFormat",
                    result.ErrorMessage ?? "Unknown error");
                break;
        }
    }

    private static string FormatUpdatePackageSummary(UpdateCheckResult result)
    {
        var sizeText = FormatByteSize(result.DownloadSizeBytes);
        return result.PackageKind == UpdatePackageKind.AppDelta
            ? AppStrings.Format("Str_UpdateDeltaPackageSummaryFormat", sizeText, Math.Max(1, result.ChangedFileCount))
            : AppStrings.Format("Str_UpdateFullPackageSummaryFormat", sizeText);
    }

    private static string FormatByteSize(long bytes)
    {
        if (bytes <= 0)
        {
            return "unknown size";
        }

        if (bytes < 1024 * 1024)
        {
            return $"{Math.Max(1, bytes / 1024.0):0.#} KB";
        }

        return $"{bytes / (1024.0 * 1024.0):0.#} MB";
    }

    private void NotifyUpdateCommands()
    {
        OnPropertyChanged(nameof(CanInstallAvailableUpdate));
        CheckForUpdatesCommand.NotifyCanExecuteChanged();
        InstallAvailableUpdateCommand.NotifyCanExecuteChanged();
        OpenReleasePageCommand.NotifyCanExecuteChanged();
    }

    public void SaveCurrentSettings()
    {
        try
        {
            var current = _settingsService.Load();
            _settingsService.Save(current with
            {
                LastBrandId = DeviceBar.SelectedBrandId,
                LastPortId = DeviceBar.SelectedPort?.Port.PortId,
                LastTransportKind = DeviceBar.SelectedPort?.Port.Kind,
                IsCaptureConsoleExpanded = CaptureConsole.IsExpanded,
                FavoriteModelIds = _favoriteModelIds.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToArray(),
                AutoCheckUpdatesOnStartup = AutoCheckUpdatesOnStartup,
                ConfirmBeforeWrite = ConfirmBeforeWrite,
                PlaySoundOnWriteComplete = PlaySoundOnWriteComplete,
                LanguageCode = SelectedLanguage?.Code ?? LocalizationService.CurrentLanguageCode
            });
        }
        catch
        {
            // Non-fatal settings persistence failure.
        }
    }

    public async ValueTask DisposeAsync()
    {
        _bannerElapsedTimer?.Stop();
        LocalizationService.LanguageChanged -= OnLanguageChanged;
        SaveCurrentSettings();

        try
        {
            if (DeviceBar.IsConnected && _activeHost is not null && _activeHost.IsRunning)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _activeHost.DisconnectAsync(cts.Token).ConfigureAwait(false);
                await _leaseManager.ReleaseAsync(_activeHost.BrandId, cts.Token).ConfigureAwait(false);
            }
        }
        catch
        {
            // Ignore disconnect failures during shutdown.
        }

        if (_ownsUpdateService)
        {
            _updateService.Dispose();
        }

        await _adapterRegistry.DisposeAsync().ConfigureAwait(false);
    }

    private static LanguageOption ResolveLanguageOption(string? languageCode)
    {
        var normalized = LocalizationService.ResolveInitialLanguageCode(languageCode);
        return LocalizationService.SupportedLanguages.FirstOrDefault(l =>
                   string.Equals(l.Code, normalized, StringComparison.OrdinalIgnoreCase))
               ?? LocalizationService.SupportedLanguages[0];
    }

    private void RebuildTransportFilters(TransportKind? selectedTransport)
    {
        TransportFilters.Clear();
        TransportFilters.Add(new(null, AppStrings.Get("Str_CatalogTransportAll")));
        TransportFilters.Add(new(TransportKind.SerialCom, AppStrings.Get("Str_TransportSerialCom")));
        TransportFilters.Add(new(TransportKind.FeigNfc, AppStrings.Get("Str_TransportFeigNfc")));
        TransportFilters.Add(new(TransportKind.DaliBus, AppStrings.Get("Str_TransportDaliBus")));

        SelectedTransportFilter = TransportFilters.FirstOrDefault(f => f.Transport == selectedTransport)
            ?? TransportFilters[0];
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        _suppressLanguageChange = true;
        SelectedLanguage = ResolveLanguageOption(LocalizationService.CurrentLanguageCode);
        _suppressLanguageChange = false;

        RebuildTransportFilters(SelectedTransportFilter?.Transport);

        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(CatalogCountText));
        OnPropertyChanged(nameof(FavoritesCountText));
        OnPropertyChanged(nameof(ActiveModelStatusText));
        OnPropertyChanged(nameof(HeaderUpdateBadgeText));
        OnPropertyChanged(nameof(WriteDriverButtonText));
        OnPropertyChanged(nameof(WriteProgrammerButtonText));

        RefreshOperationBannerContent();

        UpdateLeaseStatus();

        if (_latestUpdateResult is not null)
        {
            ApplyUpdateCheckResult(_latestUpdateResult);
        }
        else if (!IsCheckingUpdates && !IsDownloadingUpdate)
        {
            UpdateStatusText = AppStrings.Get("Str_UpdateStatusIdle");
        }

        DeviceBar.RefreshLocalization();
        CaptureConsole.RefreshLocalization();
        ParameterEditor.RefreshLocalization();
    }

    private void OnDeviceBarPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DeviceBarViewModel.SelectedBrandId))
        {
            OnPropertyChanged(nameof(WindowTitle));
            if (!_suppressBrandChange && _initialized && !string.IsNullOrWhiteSpace(DeviceBar.SelectedBrandId))
            {
                _ = SwitchBrandAsync(DeviceBar.SelectedBrandId, preferredPortId: null);
            }
        }
        else if (e.PropertyName is nameof(DeviceBarViewModel.IsConnected) or
                 nameof(DeviceBarViewModel.ActiveCapabilities) or
                 nameof(DeviceBarViewModel.SelectedPort) or
                 nameof(DeviceBarViewModel.IsBusy))
        {
            NotifyActionCommands();
        }
    }

    private void OnParameterEditorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ParameterEditorViewModel.Schema) or nameof(ParameterEditorViewModel.HasSchema))
        {
            OnPropertyChanged(nameof(ActiveModelStatusText));
            NotifyActionCommands();
        }
    }

    private async Task SwitchBrandAsync(string brandId, string? preferredPortId)
    {
        await ExecuteSafeAsync(async () =>
        {
            StatusText = AppStrings.Format("Str_StatusInitializingFormat", brandId);

            if (DeviceBar.IsConnected || _leaseManager.ActiveLease is not null)
            {
                await DisconnectActiveAsync();
            }

            ClearBrandSessionState();

            var host = await EnsureActiveHostAsync(brandId, setAsActiveHost: false);
            var capabilities = await host.GetCapabilitiesAsync();
            StatusText = AppStrings.Get("Str_SplashScanningPorts");
            var adapterPorts = await host.ListPortsAsync();
            var windowsPorts = await Task.Run(() => _portDiscoveryService.DiscoverPorts());
            var mergedPorts = _portDiscoveryService.MergeWithAdapterPorts(windowsPorts, adapterPorts);

            _activeHost = host;
            DeviceBar.ActiveCapabilities = capabilities;
            DeviceBar.SetPorts(mergedPorts, preferredPortId);

            StatusText = AppStrings.Get("Str_SplashPreparingWorkspace");
            ParameterEditor.Clear();

            StatusText = AppStrings.Format(
                "Str_StatusBrandReadyNoCatalogFormat",
                capabilities.DisplayName,
                DeviceBar.Ports.Count);
            SaveCurrentSettings();
        });
    }

    private async Task EnsureCatalogLoadedAsync()
    {
        if (_activeHost is null)
        {
            return;
        }

        var brandId = DeviceBar.SelectedBrandId;
        if (IsCatalogLoaded && string.Equals(_loadedCatalogBrandId, brandId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        await ExecuteSafeAsync(async () =>
        {
            if (_activeHost is null)
            {
                return;
            }

            IsCatalogLoading = true;
            try
            {
                var host = _activeHost;
                var capabilities = DeviceBar.ActiveCapabilities ?? await host.GetCapabilitiesAsync();
                StatusText = AppStrings.Format("Str_SplashLoadingCatalogFormat", capabilities.DisplayName);

                var models = await host.ListModelsAsync();
                if (!ReferenceEquals(_activeHost, host))
                {
                    return;
                }

                AllModels.Clear();
                foreach (var model in models)
                {
                    var isFav = _favoriteModelIds.Contains(model.ModelId);
                    AllModels.Add(new CatalogModelItemViewModel(model, isFav));
                }

                _loadedCatalogBrandId = brandId;
                IsCatalogLoaded = true;
                ApplyModelFilter();

                if (ParameterEditor.Schema is { } activeSchema)
                {
                    SyncCatalogSelection(activeSchema.ModelId);
                }

                StatusText = AppStrings.Format(
                    "Str_StatusBrandLoadedFormat",
                    capabilities.DisplayName,
                    AllModels.Count,
                    DeviceBar.Ports.Count);
            }
            finally
            {
                IsCatalogLoading = false;
            }
        });
    }

    private void ClearBrandSessionState()
    {
        _activeHost = null;
        _loadedCatalogBrandId = null;
        IsCatalogLoaded = false;
        IsCatalogLoading = false;
        DeviceBar.IsConnected = false;
        DeviceBar.ConnectedPortId = null;
        DeviceBar.ConnectedTransport = null;
        DeviceBar.ActiveCapabilities = null;
        DeviceBar.SetPorts(Array.Empty<DevicePortInfo>());
        AllModels.Clear();
        SelectedModel = null;
        ApplyModelFilter();
        SessionWriteCount = 0;
        ClearOperationBanner();
        ParameterEditor.Clear();
        NotifyActionCommands();
    }

    private void SyncCatalogSelection(string modelId)
    {
        if (!IsCatalogLoaded || string.IsNullOrWhiteSpace(modelId))
        {
            return;
        }

        var match = AllModels.FirstOrDefault(m =>
            string.Equals(m.ModelId, modelId, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            SelectedModel = match;
        }
    }

    private async Task LoadModelSchemaInternalAsync(AdapterProcessHost host, string modelId)
    {
        SessionWriteCount = 0;
        ClearOperationBanner();
        var schema = await host.GetModelSchemaAsync(modelId);
        ParameterEditor.LoadSchema(schema);
        NotifyActionCommands();
        StatusText = AppStrings.Format("Str_StatusSchemaLoadedFormat", schema.ModelName, schema.Parameters.Count);
    }

    private async Task RefreshPortsInternalAsync(string? preferredPortId)
    {
        var windowsPorts = await Task.Run(() => _portDiscoveryService.DiscoverPorts());
        IReadOnlyList<DevicePortInfo> adapterPorts = Array.Empty<DevicePortInfo>();
        if (_activeHost is not null)
        {
            adapterPorts = await _activeHost.ListPortsAsync();
        }

        var merged = _portDiscoveryService.MergeWithAdapterPorts(windowsPorts, adapterPorts);
        DeviceBar.SetPorts(merged, preferredPortId);
    }

    private void RefreshPortsLocalBindingOverlay(string keepSelectedPortId)
    {
        var bindings = _portBindingStore.LoadBindings();
        var updated = DeviceBar.Ports
            .Select(p =>
            {
                var boundBrand = bindings.TryGetValue(p.Port.PortId, out var saved)
                    ? saved
                    : null;
                return p.Port with { SuggestedBrandId = boundBrand };
            })
            .ToArray();

        DeviceBar.SetPorts(updated, keepSelectedPortId);
    }

    private async Task DisconnectActiveAsync()
    {
        var lease = _leaseManager.ActiveLease;
        var hostToDisconnect = _activeHost;

        if (lease is not null &&
            (hostToDisconnect is null || !string.Equals(hostToDisconnect.BrandId, lease.BrandId, StringComparison.OrdinalIgnoreCase)))
        {
            hostToDisconnect = _adapterRegistry.TryGetActiveHost(lease.BrandId);
        }

        if (hostToDisconnect is not null && hostToDisconnect.IsRunning)
        {
            try
            {
                await hostToDisconnect.DisconnectAsync();
            }
            catch (AdapterCrashedException)
            {
                // Crashed adapters release their lease automatically.
            }
        }

        if (lease is not null)
        {
            await _leaseManager.ReleaseAsync(lease.BrandId);
        }

        DeviceBar.IsConnected = false;
        DeviceBar.ConnectedPortId = null;
        DeviceBar.ConnectedTransport = null;
        UpdateLeaseStatus();
        StatusText = AppStrings.Get("Str_StatusDisconnectedMessage");
    }

    private async Task DisconnectLeaseOwnerAsync(CancellationToken ct)
    {
        var activeLease = _leaseManager.ActiveLease;
        if (activeLease is null)
        {
            return;
        }

        var ownerHost = _adapterRegistry.TryGetActiveHost(activeLease.BrandId);
        if (ownerHost is not null && ownerHost.IsRunning)
        {
            try
            {
                await ownerHost.DisconnectAsync(ct).ConfigureAwait(false);
            }
            catch (AdapterCrashedException)
            {
                // Already terminated.
            }
        }
    }

    private async Task<AdapterProcessHost> EnsureActiveHostAsync(
        string brandId,
        CancellationToken ct = default,
        bool setAsActiveHost = true)
    {
        var host = await _adapterRegistry.GetOrStartAsync(brandId, ct);
        if (_subscribedHosts.Add(host))
        {
            host.CaptureFrameReceived += (_, frame) => CaptureConsole.AppendFrame(frame);
            host.DiagnosticLineReceived += (_, line) => CaptureConsole.AppendDiagnostic(host.BrandId, line);
        }

        if (setAsActiveHost)
        {
            _activeHost = host;
        }

        return host;
    }

    private void ApplyModelFilter()
    {
        var previousSelectedId = SelectedModel?.ModelId;
        var query = CatalogSearchText.Trim();
        TransportKind? transportFilter = CatalogFilterKey switch
        {
            "COM" => TransportKind.SerialCom,
            "NFC" => TransportKind.FeigNfc,
            "DALI" => TransportKind.DaliBus,
            _ => SelectedTransportFilter?.Transport
        };
        var favoritesOnly = IsFilterFavorites;

        FilteredModels.Clear();
        IEnumerable<CatalogModelItemViewModel> ordered = AllModels
            .OrderByDescending(m => m.IsFavorite);

        foreach (var model in ordered)
        {
            if (favoritesOnly && !model.IsFavorite)
            {
                continue;
            }

            if (transportFilter.HasValue && !model.SupportedTransports.Contains(transportFilter.Value))
            {
                continue;
            }

            if (!string.IsNullOrEmpty(query))
            {
                var matches = model.ModelId.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                              model.ModelName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                              model.Series.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                              (!string.IsNullOrWhiteSpace(model.Description) &&
                               model.Description.Contains(query, StringComparison.OrdinalIgnoreCase));
                if (!matches)
                {
                    continue;
                }
            }

            FilteredModels.Add(model);
        }

        OnPropertyChanged(nameof(HasFilteredModels));
        OnPropertyChanged(nameof(CatalogCountText));

        if (!string.IsNullOrWhiteSpace(previousSelectedId))
        {
            var matching = FilteredModels.FirstOrDefault(m =>
                string.Equals(m.ModelId, previousSelectedId, StringComparison.OrdinalIgnoreCase));
            if (matching is not null && !ReferenceEquals(SelectedModel, matching))
            {
                SelectedModel = matching;
            }
        }
    }

    private void UpdateLeaseStatus()
    {
        var lease = _leaseManager.ActiveLease;
        LeaseStatusText = lease is null
            ? AppStrings.Get("Str_LeaseNone")
            : AppStrings.Format("Str_LeaseActiveFormat", lease.BrandId, lease.PortId, FormatTransportKind(lease.Kind));

        ActiveTransferSummary = lease is null
            ? AppStrings.Format("Str_StatusBarTransferFormat", AppStrings.Get("Str_StatusBarTransferNone"))
            : AppStrings.Format("Str_StatusBarTransferFormat", $"{lease.PortId} ({FormatTransportKind(lease.Kind)})");
    }

    private static string FormatTransportKind(TransportKind kind) => kind switch
    {
        TransportKind.SerialCom => AppStrings.Get("Str_TransportSerialCom"),
        TransportKind.FeigNfc => AppStrings.Get("Str_TransportFeigNfc"),
        TransportKind.DaliBus => AppStrings.Get("Str_TransportDaliBus"),
        _ => kind.ToString()
    };

    private void NotifyActionCommands()
    {
        OnPropertyChanged(nameof(CanReadDriver));
        OnPropertyChanged(nameof(CanVerifyDriver));
        OnPropertyChanged(nameof(CanWriteDriver));
        OnPropertyChanged(nameof(CanReadProgrammer));
        OnPropertyChanged(nameof(CanWriteProgrammer));
        OnPropertyChanged(nameof(CanResetDefaults));
        OnPropertyChanged(nameof(CanLoadCatalogModel));
        OnPropertyChanged(nameof(ShowDisconnectedActionHint));

        RefreshPortsCommand.NotifyCanExecuteChanged();
        BindPortCommand.NotifyCanExecuteChanged();
        UnbindPortCommand.NotifyCanExecuteChanged();
        ToggleConnectCommand.NotifyCanExecuteChanged();
        ImportVendorFileCommand.NotifyCanExecuteChanged();
        ExportVendorFileCommand.NotifyCanExecuteChanged();
        ReadDriverCommand.NotifyCanExecuteChanged();
        VerifyDriverCommand.NotifyCanExecuteChanged();
        WriteDriverCommand.NotifyCanExecuteChanged();
        WriteDriverWithPreviewCommand.NotifyCanExecuteChanged();
        ReadProgrammerCommand.NotifyCanExecuteChanged();
        WriteProgrammerCommand.NotifyCanExecuteChanged();
        ResetDefaultsCommand.NotifyCanExecuteChanged();
        LoadCatalogModelCommand.NotifyCanExecuteChanged();
    }

    private async Task ExecuteSafeAsync(Func<Task> action)
    {
        await _operationGate.WaitAsync();
        IsBusy = true;
        try
        {
            await action();
        }
        catch (AdapterCrashedException ex)
        {
            HandleAdapterCrash(DeviceBar.SelectedBrandId ?? string.Empty, ex);
        }
        catch (Exception ex)
        {
            var brand = DeviceBar.SelectedBrandId ?? string.Empty;
            CaptureConsole.AppendDiagnostic(brand, ex.Message, isError: true);
            StatusText = AppStrings.Format("Str_StatusErrorFormat", ex.Message);
        }
        finally
        {
            IsBusy = false;
            UpdateLeaseStatus();
            _operationGate.Release();
        }
    }

    private void HandleAdapterCrash(string brand, AdapterCrashedException ex)
    {
        DeviceBar.IsConnected = false;
        DeviceBar.ConnectedPortId = null;
        DeviceBar.ConnectedTransport = null;
        UpdateLeaseStatus();

        CaptureConsole.AppendDiagnostic(brand, ex.Message, isError: true);
        StatusText = AppStrings.Format("Str_StatusAdapterCrashedFormat", brand, ex.Message);
    }
}
