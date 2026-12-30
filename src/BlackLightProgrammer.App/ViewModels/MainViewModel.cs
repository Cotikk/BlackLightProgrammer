using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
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
    Profiles = 1,
    ModelCatalog = 2,
    ConnectionAndDevice = 3,
    Logs = 4,
    Settings = 5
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
    public CatalogModelItemViewModel(DriverModelSummary summary, bool isFavorite, string brandId = "")
    {
        Summary = summary ?? throw new ArgumentNullException(nameof(summary));
        _isFavorite = isFavorite;
        BrandId = brandId ?? string.Empty;
    }

    public DriverModelSummary Summary { get; }

    public string BrandId { get; }

    public string BrandBadge => VendorFileExtensionRouter.FormatBrandBadge(BrandId);

    public string BrandDisplayName => VendorFileExtensionRouter.FormatBrandDisplayName(BrandId);

    public bool HasBrandBadge => !string.IsNullOrWhiteSpace(BrandId);

    public string CompositeFavoriteKey => string.IsNullOrWhiteSpace(BrandId)
        ? ModelId
        : $"{BrandId}:{ModelId}";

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
    private readonly AutoProgrammingSessionStore _autoSessionStore = new();
    private readonly AutoProgrammingEngine _autoProgrammingEngine;
    private readonly DeviceRouterService _deviceRouter;
    private readonly LuminaireProfileStore _profileStore;
    private readonly UpdateService _updateService;
    private readonly bool _ownsUpdateService;
    private readonly HashSet<AdapterProcessHost> _subscribedHosts = new();
    private readonly HashSet<string> _favoriteModelIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _operationGate = new(1, 1);

    private AdapterProcessHost? _activeHost;
    private readonly DriverReadWaitCoordinator _readWaitCoordinator = new();
    private CancellationTokenSource? _waitReadCts;
    private DateTimeOffset _waitReadStartedUtc;
    private DriverReadWaitPhase _waitReadPhase = DriverReadWaitPhase.Idle;
    private string? _waitReadLastModelId;
    private bool _waitReadContactLost;
    private DispatcherTimer? _waitReadElapsedTimer;
    private CancellationTokenSource? _autoModeCts;
    private Task? _autoModeTask;
    private string? _autoLastRawUniqueId;
    private UpdateCheckResult? _latestUpdateResult;
    private readonly DispatcherTimer? _bannerElapsedTimer;
    private string? _bannerTitleKey;
    private Func<string>? _bannerDetailFactory;
    private DateTime? _bannerTimestamp;
    private int? _bannerDriverNumber;
    private string? _loadedCatalogScopeKey;
    private string? _lastPassivePortSignature;
    private bool _userManuallyDisconnected;
    private bool _pendingUsbTopologyRefresh;
    private bool _suppressBrandChange;
    private bool _suppressLanguageChange;
    private bool _suppressThemeChange;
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
    private string _catalogBrandFilterKey = "All";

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
    private bool _allowManualBrandSelection;

    [ObservableProperty]
    private bool _autoConnectSingleProgrammer = true;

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
    private bool _isAutoModeRunning;

    [ObservableProperty]
    private bool _isAutoModeBarVisible;

    [ObservableProperty]
    private AutoProgrammingPhase _autoModePhase = AutoProgrammingPhase.Idle;

    [ObservableProperty]
    private int _autoCompletedCount;

    [ObservableProperty]
    private int _autoFailedCount;

    [ObservableProperty]
    private string _autoBatchTargetText = string.Empty;

    [ObservableProperty]
    private string _autoStatusHeadline = string.Empty;

    [ObservableProperty]
    private string _autoLastSerialText = string.Empty;

    [ObservableProperty]
    private bool _isAutoAnonymousDriver;

    [ObservableProperty]
    private bool _isWaitingForDriverRead;

    [ObservableProperty]
    private bool _isReadingDetectedDriver;

    [ObservableProperty]
    private string _waitReadStatusText = string.Empty;

    [ObservableProperty]
    private string _profileSearchText = string.Empty;

    [ObservableProperty]
    private string _profileBrandFilterKey = "All";

    [ObservableProperty]
    private int? _profileKelvinFilter;

    [ObservableProperty]
    private bool _isProfileCategorySidebarOpen = true;

    [ObservableProperty]
    private ProfileCategoryNodeKind _selectedProfileCategoryKind = ProfileCategoryNodeKind.All;

    [ObservableProperty]
    private string? _selectedProfileFamily;

    [ObservableProperty]
    private string? _selectedProfileVariant;

    private readonly HashSet<string> _collapsedProfileFamilies = new(StringComparer.OrdinalIgnoreCase);
    private bool _suppressKelvinFilterChange;
    private bool _suppressStatusKeyReset;
    private string? _lastStatusResourceKey;
    private object[]? _lastStatusArgs;

    [ObservableProperty]
    private LuminaireProfile? _activeProfile;

    [ObservableProperty]
    private bool _isActiveProfileDirty;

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

    [ObservableProperty]
    private ThemeOption? _selectedTheme;

    public MainViewModel(
        AppSettingsService settingsService,
        PortBindingStore portBindingStore,
        TransportLeaseManager leaseManager,
        WindowsPortDiscoveryService portDiscoveryService,
        AdapterRegistry adapterRegistry,
        WriteSafetyCoordinator writeSafetyCoordinator,
        UpdateService? updateService = null,
        DeviceRouterService? deviceRouter = null,
        LuminaireProfileStore? profileStore = null)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _portBindingStore = portBindingStore ?? throw new ArgumentNullException(nameof(portBindingStore));
        _leaseManager = leaseManager ?? throw new ArgumentNullException(nameof(leaseManager));
        _portDiscoveryService = portDiscoveryService ?? throw new ArgumentNullException(nameof(portDiscoveryService));
        _adapterRegistry = adapterRegistry ?? throw new ArgumentNullException(nameof(adapterRegistry));
        _writeSafetyCoordinator = writeSafetyCoordinator ?? throw new ArgumentNullException(nameof(writeSafetyCoordinator));
        _autoProgrammingEngine = new AutoProgrammingEngine(_writeSafetyCoordinator);
        _deviceRouter = deviceRouter ?? new DeviceRouterService();
        _profileStore = profileStore ?? new LuminaireProfileStore(_settingsService.ProfilesDirectory);
        _updateService = updateService ?? new UpdateService();
        _ownsUpdateService = updateService is null;

        DeviceBar = new DeviceBarViewModel();
        ParameterEditor = new ParameterEditorViewModel();
        WattCalibrator = new WattmeterCalibratorViewModel(
            ParameterEditor,
            canWriteDriver: () => CanWriteDriver,
            writeDriverAsync: () => WriteDriverAsync(),
            openSaveProfileWithCalibration: (targetW, measuredW) =>
                SaveProfileWithDialogCore(
                    seedProfile: ActiveProfile,
                    saveAsNew: ActiveProfile is null,
                    overrideTargetPowerW: targetW,
                    overrideMeasuredPowerW: measuredW));
        CaptureConsole = new CaptureConsoleViewModel();

        _statusText = AppStrings.Get("Str_StatusReady");
        _lastStatusResourceKey = "Str_StatusReady";
        _leaseStatusText = AppStrings.Get("Str_LeaseNone");
        _activeTransferSummary = AppStrings.Format("Str_StatusBarTransferFormat", AppStrings.Get("Str_StatusBarTransferNone"));
        _updateStatusText = AppStrings.Get("Str_UpdateStatusIdle");
        _autoStatusHeadline = AppStrings.Get("Str_AutoPhaseIdle");

        TransportFilters = new ObservableCollection<TransportFilterOption>();
        RebuildTransportFilters(null);

        AvailableThemes = new ObservableCollection<ThemeOption>();
        RebuildThemeOptions(ThemeService.CurrentThemeMode);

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
        ParameterEditor.ParameterValuesChanged += (_, _) => RefreshActiveProfileDirtyState();
    }

    public IReadOnlyList<LanguageOption> AvailableLanguages => LocalizationService.SupportedLanguages;

    public ObservableCollection<ThemeOption> AvailableThemes { get; }

    public DeviceBarViewModel DeviceBar { get; }

    public ParameterEditorViewModel ParameterEditor { get; }

    public WattmeterCalibratorViewModel WattCalibrator { get; }

    public CaptureConsoleViewModel CaptureConsole { get; }

    public ObservableCollection<CatalogModelItemViewModel> AllModels { get; } = new();

    public ObservableCollection<CatalogModelItemViewModel> FilteredModels { get; } = new();

    public ObservableCollection<ProfileCardViewModel> AllProfiles { get; } = new();

    public ObservableCollection<ProfileCardViewModel> FilteredProfiles { get; } = new();

    public ObservableCollection<ProfileCardViewModel> CompatibleProfiles { get; } = new();

    public ObservableCollection<ProfileCardViewModel> OtherProfiles { get; } = new();

    public ObservableCollection<ProfileCategoryNodeViewModel> ProfileCategoryTree { get; } = new();

    public ObservableCollection<ProfileKelvinFilterOption> ProfileKelvinFilterOptions { get; } = new();

    public ObservableCollection<TransportFilterOption> TransportFilters { get; }

    public bool HasFilteredModels => FilteredModels.Count > 0;

    public bool ShowCatalogEmptyMessage => IsCatalogLoaded && !IsCatalogLoading && !HasFilteredModels;

    public bool IsProgrammingTabActive
    {
        get => SelectedTabIndex == (int)WorkspaceTab.Programming;
        set { if (value) SelectedTabIndex = (int)WorkspaceTab.Programming; }
    }

    public bool IsProfilesTabActive
    {
        get => SelectedTabIndex == (int)WorkspaceTab.Profiles;
        set { if (value) SelectedTabIndex = (int)WorkspaceTab.Profiles; }
    }

    public bool IsModelCatalogTabActive
    {
        get => SelectedTabIndex == (int)WorkspaceTab.ModelCatalog;
        set { if (value) SelectedTabIndex = (int)WorkspaceTab.ModelCatalog; }
    }

    public bool IsConnectionTabActive
    {
        get => SelectedTabIndex == (int)WorkspaceTab.ConnectionAndDevice;
        set { if (value) SelectedTabIndex = (int)WorkspaceTab.ConnectionAndDevice; }
    }

    public bool IsLogsTabActive
    {
        get => SelectedTabIndex == (int)WorkspaceTab.Logs;
        set { if (value) SelectedTabIndex = (int)WorkspaceTab.Logs; }
    }

    public bool IsSettingsTabActive
    {
        get => SelectedTabIndex == (int)WorkspaceTab.Settings;
        set { if (value) SelectedTabIndex = (int)WorkspaceTab.Settings; }
    }

    public bool IsProfileBrandFilterAll
    {
        get => string.Equals(ProfileBrandFilterKey, "All", StringComparison.OrdinalIgnoreCase);
        set { if (value) ProfileBrandFilterKey = "All"; }
    }
    public bool IsProfileBrandFilterSosen
    {
        get => string.Equals(ProfileBrandFilterKey, "sosen", StringComparison.OrdinalIgnoreCase);
        set { if (value) ProfileBrandFilterKey = "sosen"; }
    }
    public bool IsProfileBrandFilterT4tp
    {
        get => string.Equals(ProfileBrandFilterKey, "t4tp", StringComparison.OrdinalIgnoreCase);
        set { if (value) ProfileBrandFilterKey = "t4tp"; }
    }
    public bool IsProfileBrandFilterMultiProg
    {
        get => string.Equals(ProfileBrandFilterKey, "multiprog", StringComparison.OrdinalIgnoreCase);
        set { if (value) ProfileBrandFilterKey = "multiprog"; }
    }
    public bool IsProfileBrandFilterTridonic
    {
        get => string.Equals(ProfileBrandFilterKey, "tridonic", StringComparison.OrdinalIgnoreCase);
        set { if (value) ProfileBrandFilterKey = "tridonic"; }
    }

    public bool ShowProfileKelvinFilter => ProfileKelvinFilterOptions.Count > 0;
    public bool ShowProfileCategorySidebar => HasAnyProfiles && IsProfileCategorySidebarOpen;
    public bool ShowProfileSidebarReopenButton => HasAnyProfiles && !IsProfileCategorySidebarOpen;

    public bool HasAnyProfiles => AllProfiles.Count > 0;
    public bool HasFilteredProfiles => FilteredProfiles.Count > 0;
    public bool ShowProfilesNoMatchMessage => HasAnyProfiles && !HasFilteredProfiles;
    public bool HasCompatibleProfiles => CompatibleProfiles.Count > 0;
    public bool HasOtherProfiles => OtherProfiles.Count > 0;
    public bool CanExportProfilesZip => !IsBusy && AllProfiles.Count > 0;
    public bool CanSaveProfile => !IsBusy && ParameterEditor.HasSchema;
    public bool HasActiveProfile => ActiveProfile is not null;
    public string ActiveProfileName => ActiveProfile?.ProfileName ?? string.Empty;
    public bool HasActiveProfileWattmeter => ActiveProfile?.MeasuredPowerW.HasValue == true;
    public string ActiveProfileWattmeterText => ActiveProfile?.MeasuredPowerW is double w
        ? $"{w.ToString("G", System.Globalization.CultureInfo.InvariantCulture)} W"
        : string.Empty;
    public string ProfilesCountText => AppStrings.Format("Str_ProfilesCountFormat", FilteredProfiles.Count, AllProfiles.Count);
    public bool HasLiveDriverForProfiles => ParameterEditor.LiveReadBaseline is not null && ParameterEditor.Schema is not null;
    public string ProfilesLiveDriverBannerText => HasLiveDriverForProfiles && ParameterEditor.Schema is { } liveSchema
        ? AppStrings.Format(
            "Str_ProfilesLiveBannerFormat",
            VendorFileExtensionRouter.FormatBrandBadge(liveSchema.BrandId),
            string.IsNullOrWhiteSpace(liveSchema.ModelName) ? liveSchema.ModelId : liveSchema.ModelName)
        : string.Empty;

    public bool IsFilterAll
    {
        get => string.Equals(CatalogFilterKey, "All", StringComparison.OrdinalIgnoreCase);
        set { if (value) CatalogFilterKey = "All"; }
    }
    public bool IsFilterCom
    {
        get => string.Equals(CatalogFilterKey, "COM", StringComparison.OrdinalIgnoreCase);
        set { if (value) CatalogFilterKey = "COM"; }
    }
    public bool IsFilterNfc
    {
        get => string.Equals(CatalogFilterKey, "NFC", StringComparison.OrdinalIgnoreCase);
        set { if (value) CatalogFilterKey = "NFC"; }
    }
    public bool IsFilterDali
    {
        get => string.Equals(CatalogFilterKey, "DALI", StringComparison.OrdinalIgnoreCase);
        set { if (value) CatalogFilterKey = "DALI"; }
    }
    public bool IsFilterFavorites
    {
        get => string.Equals(CatalogFilterKey, "Favorites", StringComparison.OrdinalIgnoreCase);
        set { if (value) CatalogFilterKey = "Favorites"; }
    }

    public bool IsBrandFilterAll
    {
        get => string.Equals(CatalogBrandFilterKey, "All", StringComparison.OrdinalIgnoreCase);
        set { if (value) CatalogBrandFilterKey = "All"; }
    }
    public bool IsBrandFilterSosen
    {
        get => string.Equals(CatalogBrandFilterKey, "sosen", StringComparison.OrdinalIgnoreCase);
        set { if (value) CatalogBrandFilterKey = "sosen"; }
    }
    public bool IsBrandFilterT4tp
    {
        get => string.Equals(CatalogBrandFilterKey, "t4tp", StringComparison.OrdinalIgnoreCase);
        set { if (value) CatalogBrandFilterKey = "t4tp"; }
    }
    public bool IsBrandFilterMultiProg
    {
        get => string.Equals(CatalogBrandFilterKey, "multiprog", StringComparison.OrdinalIgnoreCase);
        set { if (value) CatalogBrandFilterKey = "multiprog"; }
    }
    public bool IsBrandFilterTridonic
    {
        get => string.Equals(CatalogBrandFilterKey, "tridonic", StringComparison.OrdinalIgnoreCase);
        set { if (value) CatalogBrandFilterKey = "tridonic"; }
    }
    public bool ShowCatalogBrandFilters => !AllowManualBrandSelection;

    public string CatalogCountText => IsCatalogLoading
        ? AppStrings.Get("Str_CatalogLoading")
        : IsCatalogLoaded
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

    public string WindowTitle => !string.IsNullOrWhiteSpace(DeviceBar.SelectedBrandId)
        ? AppStrings.Format("Str_WindowTitleFormat", VendorFileExtensionRouter.FormatBrandDisplayName(DeviceBar.SelectedBrandId))
        : AppStrings.Get("Str_AppTitle");

    public bool IsReadDriverActive => IsWaitingForDriverRead || IsReadingDetectedDriver;

    public string ReadDriverButtonText => IsWaitingForDriverRead
        ? AppStrings.Get("Str_CancelWaitRead")
        : IsReadingDetectedDriver
            ? AppStrings.Get("Str_ReadingDriver")
            : AppStrings.Get("Str_ReadDriver");

    public bool ShowDaliMagicIdleHint => DeviceBar.IsDaliMagicConnected && !IsReadDriverActive;

    public bool CanReadDriver =>
        IsWaitingForDriverRead ||
        (!IsBusy &&
         ((DeviceBar.IsConnected && (DeviceBar.IsAutoReadyMode || (DeviceBar.ActiveCapabilities?.SupportsDriverReadWrite ?? false))) ||
          (!DeviceBar.IsConnected && DeviceBar.SelectedPort is not null)));

    public bool CanWriteDriver =>
        !IsBusy &&
        DeviceBar.IsConnected &&
        ParameterEditor.HasSchema &&
        (DeviceBar.IsAutoReadyMode || (DeviceBar.ActiveCapabilities?.SupportsDriverReadWrite ?? false));

    public bool CanVerifyDriver => CanWriteDriver;

    public bool CanReadProgrammer =>
        !IsBusy &&
        DeviceBar.IsConnected &&
        DeviceBar.SupportsProgrammerMemory;

    public bool CanWriteProgrammer =>
        !IsBusy &&
        DeviceBar.IsConnected &&
        ParameterEditor.HasSchema &&
        DeviceBar.SupportsProgrammerMemory;

    public bool CanResetDefaults => !IsBusy && ParameterEditor.HasSchema;

    public bool CanLoadCatalogModel => !IsBusy && SelectedModel is not null;

    public bool ShowDisconnectedActionHint => !DeviceBar.IsConnected && DeviceBar.SelectedPort is null;

    public bool HasOperationBanner => OperationBannerSeverity != OperationBannerSeverity.None;

    public bool IsOperationBannerSuccess => OperationBannerSeverity == OperationBannerSeverity.Success;

    public bool IsOperationBannerWarning => OperationBannerSeverity == OperationBannerSeverity.Warning;

    public bool IsOperationBannerError => OperationBannerSeverity == OperationBannerSeverity.Error;

    public bool HasOperationBannerDetail => !string.IsNullOrWhiteSpace(OperationBannerDetail);

    public bool HasSessionWriteCount => SessionWriteCount > 0;

    public bool CanToggleAutoMode => IsAutoModeRunning || CanWriteDriver;

    public bool CanEditAutoBatchTarget => !IsAutoModeRunning;

    public bool CanResetAutoCounters =>
        !IsAutoModeRunning &&
        (AutoCompletedCount > 0 || AutoFailedCount > 0 || !string.IsNullOrEmpty(AutoLastSerialText));

    public bool CanDismissAutoModeBar => !IsAutoModeRunning;

    public bool ShowAutoModeBar => IsAutoModeRunning || IsAutoModeBarVisible;

    public bool HasAutoFailedCount => AutoFailedCount > 0;

    public bool HasAutoLastSerial => !string.IsNullOrWhiteSpace(AutoLastSerialText);

    public bool ShowAutoNoSerialBadge => IsAutoAnonymousDriver && !HasAutoLastSerial;

    public bool IsAutoModeErrorState => AutoModePhase == AutoProgrammingPhase.StoppedOnError;

    public bool IsAutoModeBatchDoneState => AutoModePhase == AutoProgrammingPhase.CompletedBatch;

    public string AutoModeButtonText => IsAutoModeRunning
        ? AppStrings.Get("Str_AutoModeStop")
        : AppStrings.Get("Str_AutoModeStart");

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

    public Func<string, bool>? ConfirmDiscardUnsavedChangesHandler { get; set; }

    public Func<SaveProfileDialogViewModel, bool?>? ShowSaveProfileDialogHandler { get; set; }

    public Func<string?>? PickImportProfilePathHandler { get; set; }

    public Func<string, string?>? PickExportSingleProfilePathHandler { get; set; }

    public Func<string, string?>? PickExportProfilesZipPathHandler { get; set; }

    public Func<string, bool>? ConfirmDeleteProfileHandler { get; set; }

    partial void OnSelectedTabIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsProgrammingTabActive));
        OnPropertyChanged(nameof(IsProfilesTabActive));
        OnPropertyChanged(nameof(IsModelCatalogTabActive));
        OnPropertyChanged(nameof(IsConnectionTabActive));
        OnPropertyChanged(nameof(IsLogsTabActive));
        OnPropertyChanged(nameof(IsSettingsTabActive));

        if (value == (int)WorkspaceTab.Profiles && _initialized)
        {
            ApplyProfileFilterAndSorting();
        }

        if (value == (int)WorkspaceTab.ModelCatalog &&
            !IsCatalogLoaded &&
            !IsCatalogLoading &&
            _initialized &&
            (!AllowManualBrandSelection || _activeHost is not null))
        {
            _ = EnsureCatalogLoadedAsync();
        }
    }

    partial void OnCatalogSearchTextChanged(string value) => ApplyModelFilter();

    partial void OnProfileSearchTextChanged(string value) => ApplyProfileFilterAndSorting();

    partial void OnProfileBrandFilterKeyChanged(string value)
    {
        OnPropertyChanged(nameof(IsProfileBrandFilterAll));
        OnPropertyChanged(nameof(IsProfileBrandFilterSosen));
        OnPropertyChanged(nameof(IsProfileBrandFilterT4tp));
        OnPropertyChanged(nameof(IsProfileBrandFilterMultiProg));
        OnPropertyChanged(nameof(IsProfileBrandFilterTridonic));
        ApplyProfileFilterAndSorting();
    }

    partial void OnProfileKelvinFilterChanged(int? value)
    {
        if (!_suppressKelvinFilterChange)
        {
            ApplyProfileFilterAndSorting();
        }
    }

    partial void OnIsProfileCategorySidebarOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowProfileCategorySidebar));
        OnPropertyChanged(nameof(ShowProfileSidebarReopenButton));
    }

    partial void OnActiveProfileChanged(LuminaireProfile? value)
    {
        OnPropertyChanged(nameof(HasActiveProfile));
        OnPropertyChanged(nameof(ActiveProfileName));
        OnPropertyChanged(nameof(HasActiveProfileWattmeter));
        OnPropertyChanged(nameof(ActiveProfileWattmeterText));
        UpdateActiveProfileCommand.NotifyCanExecuteChanged();
        SaveActiveProfileAsCommand.NotifyCanExecuteChanged();
        ClearActiveProfileCommand.NotifyCanExecuteChanged();
        ApplyProfileFilterAndSorting();
    }

    partial void OnIsActiveProfileDirtyChanged(bool value)
    {
        UpdateActiveProfileCommand.NotifyCanExecuteChanged();
    }

    partial void OnCatalogFilterKeyChanged(string value)
    {
        OnPropertyChanged(nameof(IsFilterAll));
        OnPropertyChanged(nameof(IsFilterCom));
        OnPropertyChanged(nameof(IsFilterNfc));
        OnPropertyChanged(nameof(IsFilterDali));
        OnPropertyChanged(nameof(IsFilterFavorites));
        ApplyModelFilter();
    }

    partial void OnCatalogBrandFilterKeyChanged(string value)
    {
        OnPropertyChanged(nameof(IsBrandFilterAll));
        OnPropertyChanged(nameof(IsBrandFilterSosen));
        OnPropertyChanged(nameof(IsBrandFilterT4tp));
        OnPropertyChanged(nameof(IsBrandFilterMultiProg));
        OnPropertyChanged(nameof(IsBrandFilterTridonic));
        ApplyModelFilter();
    }

    partial void OnSelectedTransportFilterChanged(TransportFilterOption? value) => ApplyModelFilter();

    partial void OnIsCatalogLoadedChanged(bool value)
    {
        OnPropertyChanged(nameof(CatalogCountText));
        OnPropertyChanged(nameof(ShowCatalogEmptyMessage));
    }

    partial void OnIsCatalogLoadingChanged(bool value)
    {
        OnPropertyChanged(nameof(CatalogCountText));
        OnPropertyChanged(nameof(ShowCatalogEmptyMessage));
    }

    partial void OnStatusTextChanged(string value)
    {
        if (!_suppressStatusKeyReset)
        {
            _lastStatusResourceKey = null;
            _lastStatusArgs = null;
        }
    }

    private void SetLocalizedStatus(string resourceKey, params object[] args)
    {
        _lastStatusResourceKey = resourceKey;
        _lastStatusArgs = args.Length > 0 ? args : null;
        _suppressStatusKeyReset = true;
        try
        {
            StatusText = args.Length > 0
                ? AppStrings.Format(resourceKey, args)
                : AppStrings.Get(resourceKey);
        }
        finally
        {
            _suppressStatusKeyReset = false;
        }
    }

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

    partial void OnAllowManualBrandSelectionChanged(bool value)
    {
        DeviceBar.AllowManualBrandSelection = value;
        OnPropertyChanged(nameof(ShowCatalogBrandFilters));

        if (!_initialized)
        {
            return;
        }

        IsCatalogLoaded = false;
        _loadedCatalogScopeKey = null;
        SaveCurrentSettings();

        if (value && string.IsNullOrWhiteSpace(DeviceBar.SelectedBrandId) && DeviceBar.Brands.Count > 0)
        {
            DeviceBar.SelectedBrandId = DeviceBar.Brands[0];
        }
        else if (!value)
        {
            CatalogBrandFilterKey = "All";
            _ = RefreshPortsAsync();
        }

        if (SelectedTabIndex == (int)WorkspaceTab.ModelCatalog)
        {
            _ = EnsureCatalogLoadedAsync();
        }
    }

    partial void OnAutoConnectSingleProgrammerChanged(bool value)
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

    partial void OnSelectedThemeChanged(ThemeOption? value)
    {
        if (_suppressThemeChange || value is null)
        {
            return;
        }

        if (!string.Equals(value.Mode, ThemeService.CurrentThemeMode, StringComparison.OrdinalIgnoreCase))
        {
            ThemeService.ApplyTheme(value.Mode);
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
        AllowManualBrandSelection = settings.AllowManualBrandSelection;
        AutoConnectSingleProgrammer = settings.AutoConnectSingleProgrammer;
        DeviceBar.AllowManualBrandSelection = AllowManualBrandSelection;

        var resolvedLang = LocalizationService.ResolveInitialLanguageCode(settings.LanguageCode);
        if (!string.Equals(resolvedLang, LocalizationService.CurrentLanguageCode, StringComparison.OrdinalIgnoreCase))
        {
            LocalizationService.ApplyLanguage(resolvedLang);
        }

        _suppressLanguageChange = true;
        SelectedLanguage = ResolveLanguageOption(resolvedLang);
        _suppressLanguageChange = false;

        var resolvedTheme = ThemeService.NormalizeThemeMode(settings.ThemeMode);
        if (!string.Equals(resolvedTheme, ThemeService.CurrentThemeMode, StringComparison.OrdinalIgnoreCase))
        {
            ThemeService.ApplyTheme(resolvedTheme);
        }

        RebuildThemeOptions(resolvedTheme);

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

        ReloadProfilesFromStore();

        DeviceBar.Brands.Clear();
        foreach (var brand in _adapterRegistry.RegisteredBrands)
        {
            DeviceBar.Brands.Add(brand);
        }

        if (AllowManualBrandSelection)
        {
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

            return;
        }

        // Faz B: Brand-less lazy startup (0 adapter processes spawned up front).
        _suppressBrandChange = true;
        DeviceBar.SelectedBrandId = null;
        _suppressBrandChange = false;
        _initialized = true;

        OnPropertyChanged(nameof(WindowTitle));

        await ExecuteSafeAsync(async () =>
        {
            await DiscoverPortsAndMaybeAutoConnectAsync(
                preferredPortId: settings.LastPortId,
                forceReprobeUnconnected: true,
                allowAutoConnect: AutoConnectSingleProgrammer);
        });
    }

    [RelayCommand(CanExecute = nameof(CanRefreshPorts))]
    private async Task RefreshPortsAsync()
    {
        if (IsBusy)
        {
            return;
        }

        _userManuallyDisconnected = false;
        await ExecuteSafeAsync(async () =>
        {
            if (AllowManualBrandSelection)
            {
                await RefreshPortsInternalAsync(preferredPortId: DeviceBar.SelectedPort?.Port.PortId);
            }
            else
            {
                await DiscoverPortsAndMaybeAutoConnectAsync(
                    preferredPortId: DeviceBar.SelectedPort?.Port.PortId,
                    forceReprobeUnconnected: true,
                    allowAutoConnect: !DeviceBar.IsConnected && AutoConnectSingleProgrammer);
            }
        });
    }

    public async Task HandleUsbTopologyChangedAsync()
    {
        if (!_initialized)
        {
            return;
        }

        if (IsBusy)
        {
            if (IsWaitingForDriverRead &&
                DeviceBar.IsConnected &&
                !string.IsNullOrWhiteSpace(DeviceBar.ConnectedPortId))
            {
                var passiveDuringWait = await Task.Run(() => _portDiscoveryService.DiscoverPorts());
                var waitPortStillPresent = passiveDuringWait.Any(p =>
                    string.Equals(p.PortId, DeviceBar.ConnectedPortId, StringComparison.OrdinalIgnoreCase));
                if (!waitPortStillPresent)
                {
                    RequestCancelWaitRead();
                }
            }

            if (IsAutoModeRunning &&
                DeviceBar.IsConnected &&
                !string.IsNullOrWhiteSpace(DeviceBar.ConnectedPortId))
            {
                var passiveDuringAuto = await Task.Run(() => _portDiscoveryService.DiscoverPorts());
                var stillPresent = passiveDuringAuto.Any(p =>
                    string.Equals(p.PortId, DeviceBar.ConnectedPortId, StringComparison.OrdinalIgnoreCase));
                if (!stillPresent)
                {
                    RequestStopAutoMode();
                }
            }

            _pendingUsbTopologyRefresh = true;
            return;
        }

        // Fast passive scan first: completely ignores USB mice, keyboards, flash drives, etc.
        var passivePorts = await Task.Run(() => _portDiscoveryService.DiscoverPorts());
        var newSignature = BuildPassivePortSignature(passivePorts);
        var hasUnconfirmedWhenDisconnected = !DeviceBar.IsConnected &&
            DeviceBar.Ports.Any(p => !p.Probed.IsConfirmedProgrammer && p.Port.Kind == TransportKind.SerialCom);
        if (string.Equals(newSignature, _lastPassivePortSignature, StringComparison.Ordinal) &&
            !hasUnconfirmedWhenDisconnected)
        {
            return;
        }

        var hadPortIds = new HashSet<string>(
            DeviceBar.Ports.Select(p => p.Port.PortId),
            StringComparer.OrdinalIgnoreCase);
        var currentPortIds = new HashSet<string>(
            passivePorts.Select(p => p.PortId),
            StringComparer.OrdinalIgnoreCase);
        var newlyArrivedPortIds = currentPortIds
            .Where(id => !hadPortIds.Contains(id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hasNewPortArrival = newlyArrivedPortIds.Count > 0;

        await ExecuteSafeAsync(async () =>
        {
            _lastPassivePortSignature = newSignature;

            if (DeviceBar.IsConnected &&
                !string.IsNullOrWhiteSpace(DeviceBar.ConnectedPortId) &&
                !currentPortIds.Contains(DeviceBar.ConnectedPortId))
            {
                var lostPort = DeviceBar.ConnectedPortId;
                await DisconnectActiveInternalAsync(silent: true);
                _deviceRouter.InvalidatePortCache(lostPort);
                StatusText = AppStrings.Format("Str_StatusPortRemovedDisconnectedFormat", lostPort);
            }

            // Force re-probe when new ports arrived or when disconnected with unconfirmed ports
            // so a newly powered USB programmer is never stuck as cached Unknown.
            var forceReprobe = hasNewPortArrival || hasUnconfirmedWhenDisconnected;
            var probed = await _deviceRouter.DiscoverAndProbePortsAsync(
                passivePorts,
                DeviceBar.IsConnected ? DeviceBar.ConnectedPortId : null,
                forceReprobeUnconnected: forceReprobe);

            // USB-UART programmers (FTDI/CH340/MCU) often need ~800ms after COM port creation
            // to finish power-on reset; if a newly arrived COM port came back Unknown, retry once.
            var needsBootRetry = !DeviceBar.IsConnected &&
                probed.Any(p =>
                    p.Port.Kind == TransportKind.SerialCom &&
                    !p.IsConfirmedProgrammer &&
                    (newlyArrivedPortIds.Contains(p.Port.PortId) || hasUnconfirmedWhenDisconnected));
            if (needsBootRetry)
            {
                await Task.Delay(850);
                passivePorts = await Task.Run(() => _portDiscoveryService.DiscoverPorts());
                _lastPassivePortSignature = BuildPassivePortSignature(passivePorts);
                probed = await _deviceRouter.DiscoverAndProbePortsAsync(
                    passivePorts,
                    connectedPortId: null,
                    forceReprobeUnconnected: true);
            }

            var preferredPortId = DeviceBar.IsConnected
                ? DeviceBar.ConnectedPortId
                : probed.FirstOrDefault(p => p.IsConfirmedProgrammer)?.Port.PortId;
            DeviceBar.SetProbedPorts(probed, preferredPortId);

            if (hasNewPortArrival)
            {
                _userManuallyDisconnected = false;
            }

            if (!DeviceBar.IsConnected && AutoConnectSingleProgrammer && !_userManuallyDisconnected)
            {
                await TryAutoConnectSingleProgrammerAsync(probed);
            }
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
            _userManuallyDisconnected = true;
            await ExecuteSafeAsync(DisconnectActiveAsync);
            return;
        }

        var selectedItem = DeviceBar.SelectedPort;
        if (selectedItem is null)
        {
            StatusText = AppStrings.Get("Str_StatusPortRequired");
            return;
        }

        _userManuallyDisconnected = false;
        await ExecuteSafeAsync(async () =>
        {
            await ConnectToPortInternalAsync(selectedItem.Probed);
        });
    }

    [RelayCommand]
    private void SelectTab(object? tabParam)
    {
        if (tabParam is int intVal && intVal is >= 0 and <= 5)
        {
            SelectedTabIndex = intVal;
        }
        else if (tabParam is string strVal && int.TryParse(strVal, out var parsed) && parsed is >= 0 and <= 5)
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

    [RelayCommand]
    private void SelectCatalogBrandFilter(string? brandKey)
    {
        if (!string.IsNullOrWhiteSpace(brandKey))
        {
            CatalogBrandFilterKey = brandKey;
        }
    }

    [RelayCommand(CanExecute = nameof(CanLoadCatalogModel))]
    private async Task LoadCatalogModelAsync(CatalogModelItemViewModel? item = null)
    {
        var target = item ?? SelectedModel;
        if (target is null)
        {
            return;
        }

        if (!ConfirmDiscardUnsavedChangesIfNeeded())
        {
            return;
        }

        SelectedModel = target;
        await ExecuteSafeAsync(async () =>
        {
            var targetBrand = !string.IsNullOrWhiteSpace(target.BrandId)
                ? target.BrandId
                : DeviceBar.SelectedBrandId;
            if (string.IsNullOrWhiteSpace(targetBrand))
            {
                return;
            }

            var host = await EnsureActiveHostAsync(targetBrand);
            var capabilities = await host.GetCapabilitiesAsync();
            SetActiveBrandSilently(targetBrand, capabilities);
            await LoadModelSchemaInternalAsync(host, target.ModelId);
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
            _favoriteModelIds.Add(item.CompositeFavoriteKey);
        }
        else
        {
            _favoriteModelIds.Remove(item.CompositeFavoriteKey);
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

    public void RequestCancelWaitRead()
    {
        try
        {
            _waitReadCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Ignore already-disposed CTS.
        }
    }

    private void StartWaitReadElapsedTimer()
    {
        _waitReadStartedUtc = DateTimeOffset.UtcNow;
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            return;
        }

        StopWaitReadElapsedTimer();
        var timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        timer.Tick += OnWaitReadElapsedTick;
        timer.Start();
        _waitReadElapsedTimer = timer;
    }

    private void StopWaitReadElapsedTimer()
    {
        if (_waitReadElapsedTimer is not null)
        {
            _waitReadElapsedTimer.Stop();
            _waitReadElapsedTimer.Tick -= OnWaitReadElapsedTick;
            _waitReadElapsedTimer = null;
        }
    }

    private void OnWaitReadElapsedTick(object? sender, EventArgs e)
    {
        if (!IsWaitingForDriverRead)
        {
            return;
        }

        UpdateWaitReadStatusTexts(_waitReadContactLost);
    }

    private void UpdateWaitReadStatusTexts(bool contactLost = false)
    {
        _waitReadContactLost = contactLost;
        string text;
        if (_waitReadPhase == DriverReadWaitPhase.DriverDetectedReading)
        {
            text = !string.IsNullOrWhiteSpace(_waitReadLastModelId)
                ? AppStrings.Format("Str_WaitReadDetectedFormat", _waitReadLastModelId)
                : AppStrings.Get("Str_WaitReadDetectedGeneric");
        }
        else
        {
            var elapsedSec = Math.Max(0, (int)(DateTimeOffset.UtcNow - _waitReadStartedUtc).TotalSeconds);
            var transport = DeviceBar.ConnectedTransport ?? DeviceBar.SelectedPort?.Port.Kind ?? TransportKind.SerialCom;
            text = transport switch
            {
                TransportKind.DaliBus => AppStrings.Format(
                    contactLost ? "Str_WaitReadDaliRetryFormat" : "Str_WaitReadDaliFormat",
                    elapsedSec),
                TransportKind.FeigNfc => AppStrings.Format(
                    contactLost ? "Str_WaitReadNfcRetryFormat" : "Str_WaitReadNfcFormat",
                    elapsedSec),
                _ => AppStrings.Format(
                    contactLost ? "Str_WaitReadGenericRetryFormat" : "Str_WaitReadGenericFormat",
                    elapsedSec)
            };
        }

        WaitReadStatusText = text;
        StatusText = text;
    }

    [RelayCommand(CanExecute = nameof(CanReadDriver), AllowConcurrentExecutions = true)]
    private async Task ReadDriverAsync()
    {
        if (IsWaitingForDriverRead)
        {
            RequestCancelWaitRead();
            return;
        }

        if (!CanReadDriver)
        {
            if (!DeviceBar.IsConnected && DeviceBar.SelectedPort is null)
            {
                StatusText = AppStrings.Get("Str_StatusConnectRequired");
            }

            return;
        }

        if (!ConfirmDiscardUnsavedChangesIfNeeded())
        {
            return;
        }

        if (!DeviceBar.TryBuildTargetAddress(out var target, out var targetError))
        {
            StatusText = targetError!;
            return;
        }

        _userManuallyDisconnected = false;
        await ExecuteSafeAsync(async () =>
        {
            ClearOperationBanner();

            var selectedItem = DeviceBar.SelectedPort;
            if (!DeviceBar.IsConnected)
            {
                if (selectedItem is null)
                {
                    StatusText = AppStrings.Get("Str_StatusPortRequired");
                    return;
                }

                await ConnectToPortInternalAsync(selectedItem.Probed);
            }

            using var cts = new CancellationTokenSource();
            _waitReadCts = cts;
            _waitReadPhase = DriverReadWaitPhase.WaitingForDriver;
            _waitReadLastModelId = null;
            _waitReadContactLost = false;
            IsWaitingForDriverRead = true;
            IsReadingDetectedDriver = false;
            StartWaitReadElapsedTimer();
            UpdateWaitReadStatusTexts();
            NotifyActionCommands();

            var isMultiBrandAutoReady = false;
            ProbedPortInfo? probedPort = null;
            AdapterProcessHost? resolvedHost = null;
            DriverSnapshot? snapshot = null;

            try
            {
                var progress = new Progress<DriverReadWaitProgress>(p =>
                {
                    DispatchToUi(() =>
                    {
                        _waitReadPhase = p.Phase;
                        switch (p.Phase)
                        {
                            case DriverReadWaitPhase.WaitingForDriver:
                                IsWaitingForDriverRead = true;
                                IsReadingDetectedDriver = false;
                                UpdateWaitReadStatusTexts(contactLost: false);
                                NotifyActionCommands();
                                break;
                            case DriverReadWaitPhase.DriverDetectedReading:
                                IsWaitingForDriverRead = false;
                                IsReadingDetectedDriver = true;
                                _waitReadLastModelId = p.DetectedModelId;
                                PlayAudioCue(isSuccess: true);
                                UpdateWaitReadStatusTexts();
                                NotifyActionCommands();
                                break;
                            case DriverReadWaitPhase.ContactLostRetrying:
                                IsWaitingForDriverRead = true;
                                IsReadingDetectedDriver = false;
                                PlayAudioCue(isSuccess: false);
                                UpdateWaitReadStatusTexts(contactLost: true);
                                NotifyActionCommands();
                                break;
                        }
                    });
                });

                if (AllowManualBrandSelection && _activeHost is not null && !DeviceBar.IsAutoReadyMode)
                {
                    var fixedHost = _activeHost;
                    var (_, readSnap) = await _readWaitCoordinator.WaitAndReadAsync(
                        probeOnceAsync: async _ =>
                        {
                            var probe = await fixedHost.ProbeDriverPresenceAsync(hintModelId: null, target, CancellationToken.None);
                            if (probe.IsPresent)
                            {
                                return (new DriverReadProbeHit(fixedHost.BrandId, probe.ModelId, probe.RecommendedPollDelayMs), probe.RecommendedPollDelayMs);
                            }

                            if (DriverReadWaitCoordinator.IsFatalProgrammerDiagnostic(probe.DiagnosticDetail))
                            {
                                throw new InvalidOperationException(probe.DiagnosticDetail!);
                            }

                            return (null, probe.RecommendedPollDelayMs);
                        },
                        readDriverAsync: (_, readCt) => fixedHost.ReadDriverAsync(modelId: null, target, readCt),
                        progress: progress,
                        ct: cts.Token);

                    resolvedHost = fixedHost;
                    snapshot = readSnap;
                }
                else
                {
                    probedPort = selectedItem?.Probed ?? BuildFallbackProbedPortFromConnection();
                    if (probedPort is null)
                    {
                        StatusText = AppStrings.Get("Str_StatusPortRequired");
                        return;
                    }

                    var port = probedPort.Port;
                    var candidates = _deviceRouter.GetOrderedCandidates(probedPort, _adapterRegistry.RegisteredBrands);
                    if (candidates.Count == 0)
                    {
                        throw new InvalidOperationException(AppStrings.Get("Str_StatusNoAdapterCandidates"));
                    }

                    if (candidates.Count == 1)
                    {
                        var singleBrand = candidates[0];
                        var singleHost = await EnsureBrandConnectedOnActivePortAsync(singleBrand, cts.Token);
                        var (_, readSnap) = await _readWaitCoordinator.WaitAndReadAsync(
                            probeOnceAsync: async _ =>
                            {
                                var probe = await singleHost.ProbeDriverPresenceAsync(hintModelId: null, target, CancellationToken.None);
                                if (probe.IsPresent)
                                {
                                    return (new DriverReadProbeHit(singleHost.BrandId, probe.ModelId, probe.RecommendedPollDelayMs), probe.RecommendedPollDelayMs);
                                }

                                if (DriverReadWaitCoordinator.IsFatalProgrammerDiagnostic(probe.DiagnosticDetail))
                                {
                                    throw new InvalidOperationException(probe.DiagnosticDetail!);
                                }

                                return (null, probe.RecommendedPollDelayMs);
                            },
                            readDriverAsync: (_, readCt) => singleHost.ReadDriverAsync(modelId: null, target, readCt),
                            progress: progress,
                            ct: cts.Token);

                        _deviceRouter.RememberMatchedBrand(port.PortId, singleBrand);
                        resolvedHost = singleHost;
                        snapshot = readSnap;
                    }
                    else
                    {
                        isMultiBrandAutoReady = true;
                        AdapterProcessHost? matchedHost = null;
                        string? demotedBrand = null;
                        var loggedProbeErrors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        var (_, readSnap) = await _readWaitCoordinator.WaitAndReadAsync(
                            probeOnceAsync: async _ =>
                            {
                                var ordered = candidates;
                                if (probedPort.HardwareKind == ProgrammerHardwareKind.InventronicsPrgMul2 &&
                                    ordered.Any(b => string.Equals(b, "t4tp", StringComparison.OrdinalIgnoreCase)) &&
                                    !string.Equals(ordered[0], "t4tp", StringComparison.OrdinalIgnoreCase))
                                {
                                    var dx2Attached = await SerialProgrammerProbe.ProbePrgMul2Dx2AttachedAsync(port.PortId);
                                    if (dx2Attached)
                                    {
                                        ordered = ordered
                                            .OrderByDescending(b => string.Equals(b, "t4tp", StringComparison.OrdinalIgnoreCase))
                                            .ToArray();
                                    }
                                }

                                if (!string.IsNullOrWhiteSpace(demotedBrand) &&
                                    ordered.Count > 1 &&
                                    ordered.Any(b => string.Equals(b, demotedBrand, StringComparison.OrdinalIgnoreCase)))
                                {
                                    ordered = ordered
                                        .Where(b => !string.Equals(b, demotedBrand, StringComparison.OrdinalIgnoreCase))
                                        .Append(ordered.First(b => string.Equals(b, demotedBrand, StringComparison.OrdinalIgnoreCase)))
                                        .ToArray();
                                }

                                var minDelay = 250;
                                foreach (var candidateBrand in ordered)
                                {
                                    if (cts.IsCancellationRequested)
                                    {
                                        return (null, minDelay);
                                    }

                                    var alreadyConnected =
                                        !DeviceBar.IsAutoReadyMode &&
                                        DeviceBar.IsConnected &&
                                        _activeHost is not null &&
                                        string.Equals(_activeHost.BrandId, candidateBrand, StringComparison.OrdinalIgnoreCase) &&
                                        string.Equals(DeviceBar.ConnectedPortId, port.PortId, StringComparison.OrdinalIgnoreCase);

                                    AdapterProcessHost? candidateHost = null;
                                    try
                                    {
                                        if (alreadyConnected)
                                        {
                                            candidateHost = _activeHost!;
                                        }
                                        else
                                        {
                                            if (_leaseManager.ActiveLease is not null)
                                            {
                                                await DisconnectActiveInternalAsync(silent: true, preserveAutoReadyUi: true);
                                            }

                                            candidateHost = await ConnectBrandToPortInternalAsync(
                                                candidateBrand,
                                                port,
                                                CancellationToken.None,
                                                preserveAutoReadyUi: true);
                                        }

                                        var probe = await candidateHost.ProbeDriverPresenceAsync(hintModelId: null, target, CancellationToken.None);
                                        minDelay = Math.Min(minDelay, Math.Clamp(probe.RecommendedPollDelayMs, 100, 1000));
                                        if (probe.IsPresent)
                                        {
                                            matchedHost = candidateHost;
                                            return (new DriverReadProbeHit(candidateBrand, probe.ModelId, probe.RecommendedPollDelayMs), probe.RecommendedPollDelayMs);
                                        }

                                        if (DriverReadWaitCoordinator.IsFatalProgrammerDiagnostic(probe.DiagnosticDetail))
                                        {
                                            throw new InvalidOperationException(probe.DiagnosticDetail!);
                                        }
                                    }
                                    catch (Exception ex) when (DriverReadWaitCoordinator.IsFatalProgrammerError(ex))
                                    {
                                        throw;
                                    }
                                    catch (Exception ex)
                                    {
                                        if (loggedProbeErrors.Add($"{candidateBrand}|{ex.Message}"))
                                        {
                                            CaptureConsole.AppendDiagnostic(
                                                candidateBrand,
                                                $"Wait-read probe skipped on {port.PortId}: {ex.Message}",
                                                isError: false);
                                        }

                                        if (!alreadyConnected && candidateHost is not null)
                                        {
                                            await DisconnectActiveInternalAsync(silent: true, preserveAutoReadyUi: true);
                                        }
                                    }
                                }

                                if (port.Kind == TransportKind.FeigNfc && _leaseManager.ActiveLease is not null)
                                {
                                    await DisconnectActiveInternalAsync(silent: true, preserveAutoReadyUi: true);
                                }

                                return (null, minDelay);
                            },
                            readDriverAsync: async (_, readCt) =>
                            {
                                var hostToRead = matchedHost ?? _activeHost
                                    ?? throw new InvalidOperationException(AppStrings.Get("Str_StatusConnectRequired"));
                                try
                                {
                                    return await hostToRead.ReadDriverAsync(modelId: null, target, readCt);
                                }
                                catch (OperationCanceledException) when (readCt.IsCancellationRequested)
                                {
                                    throw;
                                }
                                catch (Exception ex) when (DriverReadWaitCoordinator.IsFatalProgrammerError(ex))
                                {
                                    throw;
                                }
                                catch (Exception ex)
                                {
                                    demotedBrand = hostToRead.BrandId;
                                    if (loggedProbeErrors.Add($"read|{hostToRead.BrandId}|{ex.Message}"))
                                    {
                                        CaptureConsole.AppendDiagnostic(
                                            hostToRead.BrandId,
                                            $"Read retry after probe match failed: {ex.Message}",
                                            isError: true);
                                    }

                                    if (port.Kind == TransportKind.FeigNfc && _leaseManager.ActiveLease is not null)
                                    {
                                        await DisconnectActiveInternalAsync(silent: true, preserveAutoReadyUi: true);
                                    }

                                    throw;
                                }
                            },
                            progress: progress,
                            ct: cts.Token);

                        resolvedHost = matchedHost ?? _activeHost!;
                        snapshot = readSnap;
                        _deviceRouter.RememberMatchedBrand(port.PortId, resolvedHost.BrandId);
                    }
                }
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                if (isMultiBrandAutoReady && probedPort is not null)
                {
                    DeviceBar.IsConnected = true;
                    DeviceBar.IsAutoReadyMode = true;
                    DeviceBar.ConnectedPortId = probedPort.Port.PortId;
                    DeviceBar.ConnectedTransport = probedPort.Port.Kind;
                    DeviceBar.ActiveBrandBadgeText = VendorFileExtensionRouter.FormatActiveProgrammerBadge(
                        brandId: null,
                        hardwareKind: probedPort.HardwareKind);
                }

                StatusText = AppStrings.Get("Str_StatusReadCancelled");
                return;
            }
            finally
            {
                StopWaitReadElapsedTimer();
                _waitReadCts = null;
                _waitReadPhase = DriverReadWaitPhase.Idle;
                _waitReadLastModelId = null;
                _waitReadContactLost = false;
                IsWaitingForDriverRead = false;
                IsReadingDetectedDriver = false;
                WaitReadStatusText = string.Empty;
                NotifyActionCommands();
            }

            if (resolvedHost is null || snapshot is null)
            {
                return;
            }

            if (isMultiBrandAutoReady && probedPort is not null)
            {
                var resolvedCaps = await resolvedHost.GetCapabilitiesAsync();
                SetActiveBrandSilently(resolvedHost.BrandId, resolvedCaps);
                DeviceBar.IsAutoReadyMode = false;
                DeviceBar.IsConnected = true;
                DeviceBar.ConnectedPortId = probedPort.Port.PortId;
                DeviceBar.ConnectedTransport = probedPort.Port.Kind;
                UpdateLeaseStatus();
                SaveCurrentSettings();
            }

            var resolvedModelId = string.IsNullOrWhiteSpace(snapshot.ModelId)
                ? snapshot.ReportedHardwareModelId
                : snapshot.ModelId;

            if (!string.IsNullOrWhiteSpace(resolvedModelId) &&
                (ParameterEditor.Schema is null ||
                 !string.Equals(ParameterEditor.Schema.BrandId, resolvedHost.BrandId, StringComparison.OrdinalIgnoreCase) ||
                 !string.Equals(ParameterEditor.Schema.ModelId, resolvedModelId, StringComparison.OrdinalIgnoreCase)))
            {
                SessionWriteCount = 0;
                var schema = await resolvedHost.GetModelSchemaAsync(resolvedModelId);
                ParameterEditor.LoadSchema(schema);
                SyncCatalogSelection(resolvedModelId, resolvedHost.BrandId);
            }

            var hwModel = snapshot.ReportedHardwareModelId ?? resolvedModelId ?? AppStrings.Get("Str_UnknownHardwareModel");
            ParameterEditor.ApplySnapshot(
                snapshot,
                setAsLiveBaseline: true,
                AppStrings.Format("Str_BaselineLiveReadFormat", hwModel),
                "Str_BaselineLiveReadFormat",
                hwModel);
            NotifyActionCommands();
            TryMatchReadDriverToSavedProfile(snapshot);
            ApplyProfileFilterAndSorting();
            PlayAudioCue(isSuccess: true);
            StatusText = AppStrings.Format("Str_StatusReadDriverOkFormat", resolvedModelId ?? hwModel);
        });
    }

    [RelayCommand(CanExecute = nameof(CanVerifyDriver))]
    private async Task VerifyDriverAsync()
    {
        if (!CanVerifyDriver || ParameterEditor.Schema is null)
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
            var host = await EnsureBrandConnectedOnActivePortAsync(schema.BrandId);
            var snapshot = await host.ReadDriverAsync(modelId: null, target);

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
                    var host = await EnsureBrandConnectedOnActivePortAsync(schema.BrandId, ct);
                    var result = await _writeSafetyCoordinator.ExecuteWriteAsync(
                        host,
                        schema,
                        proposed,
                        liveBaseline,
                        forceOverride,
                        target,
                        ct,
                        verifyIdentityWhenBaselineMissing: true);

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

    [RelayCommand(CanExecute = nameof(CanToggleAutoMode), AllowConcurrentExecutions = true)]
    private async Task ToggleAutoModeAsync()
    {
        if (IsAutoModeRunning)
        {
            AutoStatusHeadline = AppStrings.Get("Str_AutoPhaseStopping");
            StatusText = AutoStatusHeadline;
            RequestStopAutoMode();
            return;
        }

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

        if (!TryParseAutoBatchTarget(AutoBatchTargetText, out var batchTarget))
        {
            var errMsg = AppStrings.Get("Str_AutoInvalidBatchTarget");
            ShowOperationBanner(
                OperationBannerSeverity.Warning,
                "Str_AutoBannerErrorTitle",
                () => errMsg,
                driverNumber: null);
            StatusText = errMsg;
            return;
        }

        var schema = ParameterEditor.Schema;
        var proposed = ParameterEditor.BuildProposedSnapshot();
        var preflight = _writeSafetyCoordinator.BuildPreflight(schema, proposed, liveReadBaseline: null);
        if (!preflight.IsValid)
        {
            var details = string.Join("; ", preflight.ValidationIssues.Select(i => $"{i.Key}: {i.Message}"));
            ShowOperationBanner(
                OperationBannerSeverity.Error,
                "Str_AutoBannerErrorTitle",
                () => details,
                driverNumber: null);
            PlayAudioCue(isSuccess: false);
            StatusText = AppStrings.Format("Str_StatusWriteFailedFormat", details);
            return;
        }

        // If the previous batch target was already reached, reset counters automatically so a fresh run starts cleanly.
        _autoSessionStore.BatchTargetCount = batchTarget;
        if (_autoSessionStore.IsBatchReached)
        {
            _autoSessionStore.Reset();
            AutoCompletedCount = 0;
            AutoFailedCount = 0;
            _autoLastRawUniqueId = null;
            AutoLastSerialText = string.Empty;
        }

        await _operationGate.WaitAsync();
        var cts = new CancellationTokenSource();
        _autoModeCts = cts;
        IsBusy = true;
        IsAutoModeRunning = true;
        IsAutoModeBarVisible = true;
        IsAutoAnonymousDriver = string.Equals(schema.BrandId, "sosen", StringComparison.OrdinalIgnoreCase);
        AutoModePhase = AutoProgrammingPhase.WaitingForDriver;
        AutoStatusHeadline = FormatAutoPhaseHeadline(AutoProgrammingPhase.WaitingForDriver, AutoCompletedCount, batchTarget);
        StatusText = AppStrings.Format("Str_AutoStatusStartedFormat", schema.ModelId);
        NotifyAutoModeProperties();

        try
        {
            var host = await EnsureBrandConnectedOnActivePortAsync(schema.BrandId, cts.Token);
            var options = new AutoProgrammingOptions(
                BatchTargetCount: batchTarget,
                StopOnError: true,
                AllowDuplicateSerials: false);

            var progress = new InlineProgress<AutoProgrammingProgress>(p =>
                DispatchToUi(() => ApplyAutoModeProgress(p, schema.ModelId)));

            var runTask = _autoProgrammingEngine.RunAsync(
                host,
                schema,
                proposed,
                _autoSessionStore,
                target,
                options,
                progress,
                cts.Token);
            _autoModeTask = runTask;

            var finalProgress = await runTask;
            ApplyAutoModeProgress(finalProgress, schema.ModelId);
        }
        catch (OperationCanceledException)
        {
            AutoModePhase = AutoProgrammingPhase.StoppedByUser;
            AutoStatusHeadline = FormatAutoPhaseHeadline(AutoProgrammingPhase.StoppedByUser, _autoSessionStore.CompletedCount, _autoSessionStore.BatchTargetCount);
        }
        catch (AdapterCrashedException ex)
        {
            HandleAdapterCrash(schema.BrandId, ex);
            AutoModePhase = AutoProgrammingPhase.StoppedOnError;
            AutoStatusHeadline = FormatAutoPhaseHeadline(AutoProgrammingPhase.StoppedOnError, _autoSessionStore.CompletedCount, _autoSessionStore.BatchTargetCount);
            ShowOperationBanner(
                OperationBannerSeverity.Error,
                "Str_AutoBannerErrorTitle",
                () => ex.Message,
                driverNumber: null);
            PlayAudioCue(isSuccess: false);
        }
        catch (Exception ex)
        {
            CaptureConsole.AppendDiagnostic(schema.BrandId, ex.Message, isError: true);
            AutoModePhase = AutoProgrammingPhase.StoppedOnError;
            AutoStatusHeadline = FormatAutoPhaseHeadline(AutoProgrammingPhase.StoppedOnError, _autoSessionStore.CompletedCount, _autoSessionStore.BatchTargetCount);
            ShowOperationBanner(
                OperationBannerSeverity.Error,
                "Str_AutoBannerErrorTitle",
                () => ex.Message,
                driverNumber: null);
            PlayAudioCue(isSuccess: false);
            StatusText = AppStrings.Format("Str_StatusErrorFormat", ex.Message);
        }
        finally
        {
            _autoModeTask = null;
            if (ReferenceEquals(_autoModeCts, cts))
            {
                _autoModeCts = null;
            }

            cts.Dispose();
            IsAutoModeRunning = false;
            IsBusy = false;
            UpdateLeaseStatus();
            NotifyAutoModeProperties();
            _operationGate.Release();
        }

        if (_pendingUsbTopologyRefresh)
        {
            _pendingUsbTopologyRefresh = false;
            _ = HandleUsbTopologyChangedAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(CanResetAutoCounters))]
    private void ResetAutoCounters()
    {
        if (IsAutoModeRunning)
        {
            return;
        }

        _autoSessionStore.Reset();
        AutoCompletedCount = 0;
        AutoFailedCount = 0;
        _autoLastRawUniqueId = null;
        AutoLastSerialText = string.Empty;
        IsAutoAnonymousDriver = false;
        AutoModePhase = AutoProgrammingPhase.Idle;
        AutoStatusHeadline = AppStrings.Get("Str_AutoPhaseIdle");
        NotifyAutoModeProperties();
    }

    [RelayCommand(CanExecute = nameof(CanDismissAutoModeBar))]
    private void DismissAutoModeBar()
    {
        if (IsAutoModeRunning)
        {
            return;
        }

        IsAutoModeBarVisible = false;
        NotifyAutoModeProperties();
    }

    private void RequestStopAutoMode()
    {
        try
        {
            _autoModeCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Ignore already-disposed CTS.
        }
    }

    private void ApplyAutoModeProgress(AutoProgrammingProgress p, string modelId)
    {
        AutoModePhase = p.Phase;
        AutoCompletedCount = p.CompletedCount;
        AutoFailedCount = p.FailedCount;
        AutoStatusHeadline = FormatAutoPhaseHeadline(p.Phase, p.CompletedCount, p.BatchTargetCount);

        if (!string.IsNullOrWhiteSpace(p.ActiveUniqueId))
        {
            _autoLastRawUniqueId = p.ActiveUniqueId;
            AutoLastSerialText = AppStrings.Format("Str_AutoLastSnFormat", p.ActiveUniqueId);
            IsAutoAnonymousDriver = false;
        }
        else if (p.Phase is AutoProgrammingPhase.VerifyingIdentity
                 or AutoProgrammingPhase.Writing
                 or AutoProgrammingPhase.WaitingForRemoval
                 or AutoProgrammingPhase.CompletedBatch &&
                 p.ActiveIdentityCapability == DriverIdentityCapability.None)
        {
            IsAutoAnonymousDriver = true;
        }

        switch (p.Phase)
        {
            case AutoProgrammingPhase.WaitingForRemoval when string.IsNullOrWhiteSpace(p.ErrorMessage):
            {
                SessionWriteCount = p.CompletedCount;
                var durationSec = p.LastWriteDuration?.TotalSeconds ?? 0;
                if (p.WasDuplicateRewrite && !string.IsNullOrWhiteSpace(p.ActiveUniqueId))
                {
                    var sn = p.ActiveUniqueId;
                    ShowOperationBanner(
                        OperationBannerSeverity.Warning,
                        "Str_AutoBannerDuplicateTitle",
                        () => AppStrings.Format("Str_AutoBannerDuplicateDetailFormat", modelId, sn),
                        p.CompletedCount);
                }
                else if (p.RecoveredFromFailure && !string.IsNullOrWhiteSpace(p.ActiveUniqueId))
                {
                    var sn = p.ActiveUniqueId;
                    ShowOperationBanner(
                        OperationBannerSeverity.Success,
                        "Str_AutoBannerRecoveredTitle",
                        () => AppStrings.Format("Str_AutoBannerRecoveredDetailFormat", modelId, sn),
                        p.CompletedCount);
                }
                else
                {
                    ShowOperationBanner(
                        OperationBannerSeverity.Success,
                        "Str_AutoBannerPassTitle",
                        () => AppStrings.Format("Str_AutoBannerPassDetailFormat", modelId, durationSec),
                        p.CompletedCount);
                }

                PlayAudioCue(isSuccess: true);
                StatusText = AutoStatusHeadline;
                break;
            }

            case AutoProgrammingPhase.CompletedBatch:
            {
                SessionWriteCount = p.CompletedCount;
                var targetCount = p.BatchTargetCount ?? p.CompletedCount;
                ShowOperationBanner(
                    OperationBannerSeverity.Success,
                    "Str_AutoBannerBatchTitle",
                    () => AppStrings.Format("Str_AutoBannerBatchDetailFormat", p.CompletedCount, targetCount, modelId),
                    p.CompletedCount);
                PlayAudioCue(isSuccess: true);
                StatusText = AutoStatusHeadline;
                break;
            }

            case AutoProgrammingPhase.StoppedOnError:
            {
                var errText = p.ErrorMessage ?? AppStrings.Get("Str_AutoPhaseStoppedOnError");
                ShowOperationBanner(
                    OperationBannerSeverity.Error,
                    "Str_AutoBannerErrorTitle",
                    () => errText,
                    driverNumber: null);
                PlayAudioCue(isSuccess: false);
                StatusText = AppStrings.Format("Str_StatusWriteFailedFormat", errText);
                break;
            }

            case AutoProgrammingPhase.StoppedByUser:
            {
                StatusText = AppStrings.Format("Str_AutoStatusStoppedFormat", p.CompletedCount, p.FailedCount);
                break;
            }

            default:
            {
                StatusText = AutoStatusHeadline;
                break;
            }
        }

        NotifyAutoModeProperties();
    }

    public static bool TryParseAutoBatchTarget(string? text, out int? target)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            target = null;
            return true;
        }

        if (int.TryParse(text.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
        {
            if (parsed == 0)
            {
                target = null;
                return true;
            }

            if (parsed > 0)
            {
                target = parsed;
                return true;
            }
        }

        target = null;
        return false;
    }

    private static string FormatAutoPhaseHeadline(AutoProgrammingPhase phase, int completed, int? batchTarget) => phase switch
    {
        AutoProgrammingPhase.WaitingForDriver => AppStrings.Get("Str_AutoPhaseWaitingForDriver"),
        AutoProgrammingPhase.VerifyingIdentity => AppStrings.Get("Str_AutoPhaseVerifying"),
        AutoProgrammingPhase.Writing => AppStrings.Get("Str_AutoPhaseWriting"),
        AutoProgrammingPhase.WaitingForRemoval => AppStrings.Get("Str_AutoPhaseWaitingForRemoval"),
        AutoProgrammingPhase.CompletedBatch => AppStrings.Format("Str_AutoPhaseCompletedBatchFormat", completed, batchTarget ?? completed),
        AutoProgrammingPhase.StoppedOnError => AppStrings.Get("Str_AutoPhaseStoppedOnError"),
        AutoProgrammingPhase.StoppedByUser => AppStrings.Get("Str_AutoPhaseStoppedByUser"),
        _ => AppStrings.Get("Str_AutoPhaseIdle")
    };

    partial void OnIsAutoModeRunningChanged(bool value) => NotifyAutoModeProperties();

    partial void OnIsAutoModeBarVisibleChanged(bool value) => NotifyAutoModeProperties();

    partial void OnAutoModePhaseChanged(AutoProgrammingPhase value) => NotifyAutoModeProperties();

    partial void OnAutoCompletedCountChanged(int value) => NotifyAutoModeProperties();

    partial void OnAutoFailedCountChanged(int value) => NotifyAutoModeProperties();

    partial void OnAutoLastSerialTextChanged(string value) => NotifyAutoModeProperties();

    partial void OnIsAutoAnonymousDriverChanged(bool value) => NotifyAutoModeProperties();

    private void NotifyAutoModeProperties()
    {
        OnPropertyChanged(nameof(CanToggleAutoMode));
        OnPropertyChanged(nameof(CanStartProfileAutoMode));
        OnPropertyChanged(nameof(ProfileAutoStartTooltip));
        OnPropertyChanged(nameof(CanEditAutoBatchTarget));
        OnPropertyChanged(nameof(CanResetAutoCounters));
        OnPropertyChanged(nameof(CanDismissAutoModeBar));
        OnPropertyChanged(nameof(ShowAutoModeBar));
        OnPropertyChanged(nameof(HasAutoFailedCount));
        OnPropertyChanged(nameof(HasAutoLastSerial));
        OnPropertyChanged(nameof(ShowAutoNoSerialBadge));
        OnPropertyChanged(nameof(IsAutoModeErrorState));
        OnPropertyChanged(nameof(IsAutoModeBatchDoneState));
        OnPropertyChanged(nameof(AutoModeButtonText));

        ToggleAutoModeCommand.NotifyCanExecuteChanged();
        ResetAutoCountersCommand.NotifyCanExecuteChanged();
        DismissAutoModeBarCommand.NotifyCanExecuteChanged();
    }

    private static void DispatchToUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null ||
            dispatcher.CheckAccess() ||
            dispatcher.HasShutdownStarted ||
            dispatcher.HasShutdownFinished ||
            !dispatcher.Thread.IsAlive)
        {
            action();
        }
        else
        {
            dispatcher.Invoke(action);
        }
    }

    private sealed class InlineProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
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
        if (!DeviceBar.CanImportVendorFile)
        {
            return;
        }

        if (!ConfirmDiscardUnsavedChangesIfNeeded())
        {
            return;
        }

        var extensions = AllowManualBrandSelection && DeviceBar.ActiveCapabilities is not null
            ? DeviceBar.ActiveCapabilities.VendorFileExtensions
            : VendorFileExtensionRouter.AllSupportedExtensions;
        var path = PickImportFilePathHandler?.Invoke(extensions);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        await ExecuteSafeAsync(async () =>
        {
            var resolvedBrand = AllowManualBrandSelection && _activeHost is not null
                ? _activeHost.BrandId
                : VendorFileExtensionRouter.ResolveBrandForFilePath(path)
                  ?? _activeHost?.BrandId;

            if (string.IsNullOrWhiteSpace(resolvedBrand))
            {
                throw new InvalidOperationException(
                    AppStrings.Format("Str_StatusUnsupportedImportExtFormat", Path.GetExtension(path)));
            }

            var host = await EnsureActiveHostAsync(resolvedBrand);
            var capabilities = await host.GetCapabilitiesAsync();
            SetActiveBrandSilently(resolvedBrand, capabilities);

            var vendorFile = await host.ImportVendorFileAsync(path);
            var matchingModel = AllModels.FirstOrDefault(m =>
                string.Equals(m.ModelId, vendorFile.ModelId, StringComparison.OrdinalIgnoreCase) &&
                (string.IsNullOrWhiteSpace(m.BrandId) || string.Equals(m.BrandId, resolvedBrand, StringComparison.OrdinalIgnoreCase)));

            if (matchingModel is not null)
            {
                SelectedModel = matchingModel;
            }

            var schema = await host.GetModelSchemaAsync(vendorFile.ModelId);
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
                LanguageCode = SelectedLanguage?.Code ?? LocalizationService.CurrentLanguageCode,
                AllowManualBrandSelection = AllowManualBrandSelection,
                AutoConnectSingleProgrammer = AutoConnectSingleProgrammer,
                ThemeMode = SelectedTheme?.Mode ?? ThemeService.CurrentThemeMode
            });
        }
        catch
        {
            // Non-fatal settings persistence failure.
        }
    }

    public async ValueTask DisposeAsync()
    {
        RequestCancelWaitRead();
        StopWaitReadElapsedTimer();
        RequestStopAutoMode();
        if (_autoModeTask is { } runningAuto)
        {
            try
            {
                await Task.WhenAny(runningAuto, Task.Delay(1500)).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort auto mode shutdown.
            }
        }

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

    private void RebuildThemeOptions(string? selectedMode)
    {
        var normalized = ThemeService.NormalizeThemeMode(selectedMode);
        _suppressThemeChange = true;
        try
        {
            AvailableThemes.Clear();
            foreach (var option in ThemeService.BuildLocalizedOptions())
            {
                AvailableThemes.Add(option);
            }

            SelectedTheme = AvailableThemes.FirstOrDefault(t =>
                                string.Equals(t.Mode, normalized, StringComparison.OrdinalIgnoreCase))
                            ?? AvailableThemes[0];
        }
        finally
        {
            _suppressThemeChange = false;
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        _suppressLanguageChange = true;
        SelectedLanguage = ResolveLanguageOption(LocalizationService.CurrentLanguageCode);
        _suppressLanguageChange = false;

        RebuildThemeOptions(SelectedTheme?.Mode ?? ThemeService.CurrentThemeMode);
        RebuildTransportFilters(SelectedTransportFilter?.Transport);

        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(CatalogCountText));
        OnPropertyChanged(nameof(FavoritesCountText));
        OnPropertyChanged(nameof(ActiveModelStatusText));
        OnPropertyChanged(nameof(HeaderUpdateBadgeText));
        OnPropertyChanged(nameof(WriteDriverButtonText));
        OnPropertyChanged(nameof(WriteProgrammerButtonText));
        AutoStatusHeadline = FormatAutoPhaseHeadline(AutoModePhase, AutoCompletedCount, _autoSessionStore.BatchTargetCount);
        if (!string.IsNullOrWhiteSpace(_autoLastRawUniqueId))
        {
            AutoLastSerialText = AppStrings.Format("Str_AutoLastSnFormat", _autoLastRawUniqueId);
        }
        NotifyAutoModeProperties();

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
        WattCalibrator.RefreshLocalization();

        foreach (var card in AllProfiles)
        {
            card.RefreshLocalization();
        }

        ApplyProfileFilterAndSorting();
        OnPropertyChanged(nameof(ProfilesCountText));
        OnPropertyChanged(nameof(ProfilesLiveDriverBannerText));
        OnPropertyChanged(nameof(ProfileAutoStartTooltip));
        OnPropertyChanged(nameof(ReadDriverButtonText));
        if (IsReadDriverActive)
        {
            UpdateWaitReadStatusTexts(_waitReadContactLost);
        }
        else if (!string.IsNullOrWhiteSpace(_lastStatusResourceKey))
        {
            SetLocalizedStatus(_lastStatusResourceKey, _lastStatusArgs ?? Array.Empty<object>());
        }
    }

    private void OnDeviceBarPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DeviceBarViewModel.SelectedBrandId))
        {
            OnPropertyChanged(nameof(WindowTitle));
            if (!_suppressBrandChange && _initialized && AllowManualBrandSelection && !string.IsNullOrWhiteSpace(DeviceBar.SelectedBrandId))
            {
                _ = SwitchBrandAsync(DeviceBar.SelectedBrandId, preferredPortId: null);
            }
        }
        else if (e.PropertyName is nameof(DeviceBarViewModel.IsConnected) or
                 nameof(DeviceBarViewModel.IsAutoReadyMode) or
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
            OnPropertyChanged(nameof(HasLiveDriverForProfiles));
            OnPropertyChanged(nameof(ProfilesLiveDriverBannerText));
            NotifyActionCommands();
            ApplyProfileFilterAndSorting();
        }
        else if (e.PropertyName == nameof(ParameterEditorViewModel.LiveReadBaseline))
        {
            OnPropertyChanged(nameof(HasLiveDriverForProfiles));
            OnPropertyChanged(nameof(ProfilesLiveDriverBannerText));
            ApplyProfileFilterAndSorting();
        }
        else if (e.PropertyName is nameof(ParameterEditorViewModel.ModifiedCount) or
                 nameof(ParameterEditorViewModel.IsPartialProgrammingActive) or
                 nameof(ParameterEditorViewModel.SelectedProgrammableCount) or
                 nameof(ParameterEditorViewModel.IsModeControllerProgrammed))
        {
            RefreshActiveProfileDirtyState();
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
        var scopeKey = AllowManualBrandSelection
            ? (DeviceBar.SelectedBrandId ?? string.Empty)
            : "__unified__";
        if (AllowManualBrandSelection && _activeHost is null)
        {
            return;
        }

        if (IsCatalogLoaded && string.Equals(_loadedCatalogScopeKey, scopeKey, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        await ExecuteSafeAsync(async () =>
        {
            IsCatalogLoading = true;
            try
            {
                AllModels.Clear();

                if (AllowManualBrandSelection)
                {
                    if (_activeHost is null)
                    {
                        return;
                    }

                    var host = _activeHost;
                    var capabilities = DeviceBar.ActiveCapabilities ?? await host.GetCapabilitiesAsync();
                    StatusText = AppStrings.Format("Str_SplashLoadingCatalogFormat", capabilities.DisplayName);

                    var models = await host.ListModelsAsync();
                    if (!ReferenceEquals(_activeHost, host))
                    {
                        return;
                    }

                    foreach (var model in models)
                    {
                        var isFav = IsFavoriteModel(host.BrandId, model.ModelId);
                        AllModels.Add(new CatalogModelItemViewModel(model, isFav, host.BrandId));
                    }

                    _loadedCatalogScopeKey = scopeKey;
                    IsCatalogLoaded = true;
                    ApplyModelFilter();

                    if (ParameterEditor.Schema is { } activeSchema)
                    {
                        SyncCatalogSelection(activeSchema.ModelId, activeSchema.BrandId);
                    }

                    StatusText = AppStrings.Format(
                        "Str_StatusBrandLoadedFormat",
                        capabilities.DisplayName,
                        AllModels.Count,
                        DeviceBar.Ports.Count);
                    return;
                }

                // Unified catalog across all registered brands (lazy loaded on tab open).
                StatusText = AppStrings.Get("Str_StatusLoadingUnifiedCatalog");
                var loadedBrandCount = 0;
                foreach (var brandId in _adapterRegistry.RegisteredBrands)
                {
                    try
                    {
                        var host = await EnsureActiveHostAsync(brandId, setAsActiveHost: false);
                        var models = await host.ListModelsAsync();
                        foreach (var model in models)
                        {
                            var isFav = IsFavoriteModel(brandId, model.ModelId);
                            AllModels.Add(new CatalogModelItemViewModel(model, isFav, brandId));
                        }

                        loadedBrandCount++;
                    }
                    catch (Exception ex)
                    {
                        CaptureConsole.AppendDiagnostic(brandId, $"Catalog load skipped: {ex.Message}", isError: true);
                    }
                }

                _loadedCatalogScopeKey = scopeKey;
                IsCatalogLoaded = true;
                ApplyModelFilter();

                if (ParameterEditor.Schema is { } schema)
                {
                    SyncCatalogSelection(schema.ModelId, schema.BrandId);
                }

                SetLocalizedStatus("Str_StatusUnifiedCatalogLoadedFormat", AllModels.Count, loadedBrandCount);
            }
            finally
            {
                IsCatalogLoading = false;
            }
        });
    }

    private bool IsFavoriteModel(string brandId, string modelId) =>
        _favoriteModelIds.Contains($"{brandId}:{modelId}") ||
        _favoriteModelIds.Contains(modelId);

    private void ClearBrandSessionState()
    {
        _activeHost = null;
        _loadedCatalogScopeKey = null;
        IsCatalogLoaded = false;
        IsCatalogLoading = false;
        DeviceBar.IsConnected = false;
        DeviceBar.IsAutoReadyMode = false;
        DeviceBar.ConnectedPortId = null;
        DeviceBar.ConnectedTransport = null;
        DeviceBar.ActiveCapabilities = null;
        DeviceBar.ActiveBrandBadgeText = string.Empty;
        DeviceBar.SetPorts(Array.Empty<DevicePortInfo>());
        AllModels.Clear();
        SelectedModel = null;
        ApplyModelFilter();
        SessionWriteCount = 0;
        ActiveProfile = null;
        IsActiveProfileDirty = false;
        ClearOperationBanner();
        ParameterEditor.Clear();
        NotifyActionCommands();
    }

    private void SyncCatalogSelection(string modelId, string? brandId = null)
    {
        if (!IsCatalogLoaded || string.IsNullOrWhiteSpace(modelId))
        {
            return;
        }

        var match = AllModels.FirstOrDefault(m =>
            string.Equals(m.ModelId, modelId, StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrWhiteSpace(brandId) ||
             string.IsNullOrWhiteSpace(m.BrandId) ||
             string.Equals(m.BrandId, brandId, StringComparison.OrdinalIgnoreCase)));
        if (match is not null)
        {
            SelectedModel = match;
        }
    }

    private async Task LoadModelSchemaInternalAsync(AdapterProcessHost host, string modelId)
    {
        SessionWriteCount = 0;
        ActiveProfile = null;
        IsActiveProfileDirty = false;
        ClearOperationBanner();
        var schema = await host.GetModelSchemaAsync(modelId);
        ParameterEditor.LoadSchema(schema);
        NotifyActionCommands();
        SetLocalizedStatus("Str_StatusSchemaLoadedFormat", schema.ModelName, schema.Parameters.Count);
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
                var updatedPort = p.Port with { SuggestedBrandId = boundBrand };
                return p.Probed with
                {
                    Port = updatedPort,
                    IsConfirmedProgrammer = p.Probed.HardwareKind != ProgrammerHardwareKind.Unknown ||
                                            !string.IsNullOrWhiteSpace(boundBrand)
                };
            })
            .ToArray();

        DeviceBar.SetProbedPorts(updated, keepSelectedPortId);
    }

    private async Task DiscoverPortsAndMaybeAutoConnectAsync(
        string? preferredPortId,
        bool forceReprobeUnconnected,
        bool allowAutoConnect)
    {
        StatusText = AppStrings.Get("Str_SplashScanningPorts");
        var passivePorts = await Task.Run(() => _portDiscoveryService.DiscoverPorts());
        _lastPassivePortSignature = BuildPassivePortSignature(passivePorts);

        var probed = await _deviceRouter.DiscoverAndProbePortsAsync(
            passivePorts,
            DeviceBar.IsConnected ? DeviceBar.ConnectedPortId : null,
            forceReprobeUnconnected);
        DeviceBar.SetProbedPorts(probed, preferredPortId);

        if (allowAutoConnect && !DeviceBar.IsConnected && !_userManuallyDisconnected)
        {
            var autoConnected = await TryAutoConnectSingleProgrammerAsync(probed);
            if (autoConnected)
            {
                return;
            }
        }

        var confirmedCount = probed.Count(p => p.IsConfirmedProgrammer);
        StatusText = confirmedCount > 0
            ? AppStrings.Format("Str_StatusAutoDiscoveryFoundFormat", confirmedCount, probed.Count)
            : AppStrings.Format("Str_StatusAutoDiscoveryReadyFormat", probed.Count);
    }

    private async Task<bool> TryAutoConnectSingleProgrammerAsync(IReadOnlyList<ProbedPortInfo> probedPorts)
    {
        var single = VendorFileExtensionRouter.SelectSingleAutoConnectPort(probedPorts);
        if (single is null)
        {
            return false;
        }

        var matchingOption = DeviceBar.Ports.FirstOrDefault(p =>
            string.Equals(p.Port.PortId, single.Port.PortId, StringComparison.OrdinalIgnoreCase));
        if (matchingOption is not null)
        {
            DeviceBar.SelectedPort = matchingOption;
        }

        try
        {
            await ConnectToPortInternalAsync(single);
            return true;
        }
        catch (Exception ex)
        {
            CaptureConsole.AppendDiagnostic("router", $"Auto-connect skipped on {single.Port.PortId}: {ex.Message}", isError: true);
            return false;
        }
    }

    private async Task ConnectToPortInternalAsync(ProbedPortInfo probed)
    {
        var port = probed.Port;

        if (AllowManualBrandSelection && !string.IsNullOrWhiteSpace(DeviceBar.SelectedBrandId))
        {
            await ConnectBrandToPortInternalAsync(DeviceBar.SelectedBrandId, port);
            return;
        }

        var candidates = _deviceRouter.GetOrderedCandidates(probed, _adapterRegistry.RegisteredBrands);
        if (candidates.Count == 1)
        {
            await ConnectBrandToPortInternalAsync(candidates[0], port);
            return;
        }

        // If Stage 1 confirmed a T4TP Dx2 driver is already attached on PRG-MUL2, connect t4tp
        // immediately so its OnPrem engine starts warming up in the background before Read Driver.
        if (probed.HardwareKind == ProgrammerHardwareKind.InventronicsPrgMul2T4tp &&
            candidates.Any(b => string.Equals(b, "t4tp", StringComparison.OrdinalIgnoreCase)))
        {
            await ConnectBrandToPortInternalAsync("t4tp", port);
            return;
        }

        // Multi-family programmer (e.g. PRG-MUL2 or FEIG NFC): enter Auto-Ready mode without locking to one brand yet.
        if (DeviceBar.IsConnected || _leaseManager.ActiveLease is not null)
        {
            await DisconnectActiveInternalAsync(silent: true);
        }

        DeviceBar.IsConnected = true;
        DeviceBar.IsAutoReadyMode = true;
        DeviceBar.ConnectedPortId = port.PortId;
        DeviceBar.ConnectedTransport = port.Kind;
        DeviceBar.ActiveBrandBadgeText = VendorFileExtensionRouter.FormatActiveProgrammerBadge(
            brandId: null,
            hardwareKind: probed.HardwareKind);
        UpdateLeaseStatus();

        var hwName = !string.IsNullOrWhiteSpace(probed.FriendlyProgrammerLabel)
            ? probed.FriendlyProgrammerLabel
            : FormatTransportKind(port.Kind);
        StatusText = AppStrings.Format("Str_StatusConnectedAutoReadyFormat", port.PortId, hwName);
        SaveCurrentSettings();
    }

    private async Task<AdapterProcessHost> ConnectBrandToPortInternalAsync(
        string brandId,
        DevicePortInfo port,
        CancellationToken ct = default,
        bool preserveAutoReadyUi = false)
    {
        var host = await EnsureActiveHostAsync(brandId, ct);
        await _leaseManager.AcquireAsync(
            brandId,
            port.PortId,
            port.Kind,
            DisconnectLeaseOwnerAsync,
            ct);

        var hostConnected = false;
        try
        {
            await host.ConnectAsync(port.PortId, port.Kind, ct);
            hostConnected = true;
            var capabilities = await host.GetCapabilitiesAsync(ct);
            if (!preserveAutoReadyUi)
            {
                SetActiveBrandSilently(brandId, capabilities);
                DeviceBar.IsAutoReadyMode = false;
                DeviceBar.IsConnected = true;
                DeviceBar.ConnectedPortId = port.PortId;
                DeviceBar.ConnectedTransport = port.Kind;
                if (port.Kind == TransportKind.DaliBus)
                {
                    DeviceBar.ActiveBrandBadgeText = $"{PortClassificationHelper.OsramDaliMagicDisplayName} ({VendorFileExtensionRouter.FormatBrandDisplayName(brandId)})";
                }
                UpdateLeaseStatus();

                StatusText = port.Kind == TransportKind.DaliBus
                    ? AppStrings.Get("Str_StatusDaliMagicConnectedHint")
                    : AppStrings.Format(
                        "Str_StatusConnectedFormat",
                        port.PortId,
                        FormatTransportKind(port.Kind));
                SaveCurrentSettings();
            }
            else
            {
                UpdateLeaseStatus();
            }

            return host;
        }
        catch
        {
            if (hostConnected)
            {
                try
                {
                    await host.DisconnectAsync(CancellationToken.None);
                }
                catch
                {
                    // Best-effort cleanup so failed post-connect steps do not leak USB handles.
                }
            }

            await _leaseManager.ReleaseAsync(brandId, ct);
            if (!preserveAutoReadyUi)
            {
                DeviceBar.IsConnected = false;
                DeviceBar.IsAutoReadyMode = false;
                DeviceBar.ConnectedPortId = null;
                DeviceBar.ConnectedTransport = null;
            }

            UpdateLeaseStatus();
            throw;
        }
    }

    private async Task<(AdapterProcessHost Host, DriverSnapshot Snapshot)> ReadDriverWithAutoRoutingAsync(
        ProbedPortInfo probedPort,
        TargetAddress? target)
    {
        var port = probedPort.Port;
        var candidates = _deviceRouter.GetOrderedCandidates(probedPort, _adapterRegistry.RegisteredBrands);
        if (candidates.Count == 0)
        {
            throw new InvalidOperationException(AppStrings.Get("Str_StatusNoAdapterCandidates"));
        }

        // Fast (~100 ms) Bank 0 check on PRG-MUL2 when no brand is locked yet: if a T4TP Dx2
        // driver (e.g. IT 0-10 series) is attached, jump straight to t4tp without failing multiprog first.
        if (probedPort.HardwareKind == ProgrammerHardwareKind.InventronicsPrgMul2 &&
            DeviceBar.IsAutoReadyMode &&
            candidates.Any(b => string.Equals(b, "t4tp", StringComparison.OrdinalIgnoreCase)) &&
            !string.Equals(candidates[0], "t4tp", StringComparison.OrdinalIgnoreCase))
        {
            var dx2Attached = await SerialProgrammerProbe.ProbePrgMul2Dx2AttachedAsync(port.PortId);
            if (dx2Attached)
            {
                candidates = candidates
                    .OrderByDescending(b => string.Equals(b, "t4tp", StringComparison.OrdinalIgnoreCase))
                    .ToArray();
            }
        }

        var errors = new List<string>();
        foreach (var candidateBrand in candidates)
        {
            var isAlreadyConnectedCandidate =
                !DeviceBar.IsAutoReadyMode &&
                DeviceBar.IsConnected &&
                _activeHost is not null &&
                string.Equals(_activeHost.BrandId, candidateBrand, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(DeviceBar.ConnectedPortId, port.PortId, StringComparison.OrdinalIgnoreCase);

            AdapterProcessHost? host = null;
            try
            {
                StatusText = AppStrings.Format(
                    "Str_StatusAutoRoutingProbeFormat",
                    VendorFileExtensionRouter.FormatBrandDisplayName(candidateBrand),
                    port.PortId);

                if (isAlreadyConnectedCandidate)
                {
                    host = _activeHost!;
                }
                else
                {
                    if (_leaseManager.ActiveLease is not null)
                    {
                        await DisconnectActiveInternalAsync(silent: true);
                    }

                    host = await ConnectBrandToPortInternalAsync(candidateBrand, port);
                }

                var snapshot = await host.ReadDriverAsync(modelId: null, target);
                _deviceRouter.RememberMatchedBrand(port.PortId, candidateBrand);
                return (host, snapshot);
            }
            catch (Exception ex)
            {
                CaptureConsole.AppendDiagnostic(
                    candidateBrand,
                    $"Auto-route probe on {port.PortId} did not match: {ex.Message}",
                    isError: false);
                errors.Add($"{VendorFileExtensionRouter.FormatBrandDisplayName(candidateBrand)}: {ex.Message}");

                if (!isAlreadyConnectedCandidate && host is not null)
                {
                    await DisconnectActiveInternalAsync(silent: true);
                }
            }
        }

        // Restore auto-ready state on multi-family programmers so user can reseat driver and click Read again.
        if (candidates.Count > 1)
        {
            DeviceBar.IsConnected = true;
            DeviceBar.IsAutoReadyMode = true;
            DeviceBar.ConnectedPortId = port.PortId;
            DeviceBar.ConnectedTransport = port.Kind;
        }

        throw new InvalidOperationException(
            AppStrings.Format("Str_StatusAutoRouteFailedFormat", port.PortId, string.Join(" | ", errors)));
    }

    private async Task<AdapterProcessHost> EnsureBrandConnectedOnActivePortAsync(
        string brandId,
        CancellationToken ct = default)
    {
        var portId = DeviceBar.ConnectedPortId ?? DeviceBar.SelectedPort?.Port.PortId;
        var kind = DeviceBar.ConnectedTransport ?? DeviceBar.SelectedPort?.Port.Kind ?? TransportKind.SerialCom;

        if (!DeviceBar.IsAutoReadyMode &&
            DeviceBar.IsConnected &&
            _activeHost is not null &&
            string.Equals(_activeHost.BrandId, brandId, StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(portId) &&
            string.Equals(DeviceBar.ConnectedPortId, portId, StringComparison.OrdinalIgnoreCase))
        {
            return _activeHost;
        }

        if (string.IsNullOrWhiteSpace(portId))
        {
            throw new InvalidOperationException(AppStrings.Get("Str_StatusConnectRequired"));
        }

        var portInfo = DeviceBar.SelectedPort?.Port ?? new DevicePortInfo(portId, portId, kind, null, null, brandId);
        if (_leaseManager.ActiveLease is not null)
        {
            await DisconnectActiveInternalAsync(silent: true);
        }

        return await ConnectBrandToPortInternalAsync(brandId, portInfo, ct);
    }

    private void SetActiveBrandSilently(string brandId, AdapterCapabilities? capabilities)
    {
        _suppressBrandChange = true;
        DeviceBar.SelectedBrandId = brandId;
        _suppressBrandChange = false;

        if (capabilities is not null)
        {
            DeviceBar.ActiveCapabilities = capabilities;
        }

        DeviceBar.ActiveBrandBadgeText = VendorFileExtensionRouter.FormatActiveProgrammerBadge(brandId);
        OnPropertyChanged(nameof(WindowTitle));
    }

    private bool ConfirmDiscardUnsavedChangesIfNeeded()
    {
        if (!ParameterEditor.HasModifications)
        {
            return true;
        }

        if (ConfirmDiscardUnsavedChangesHandler is null)
        {
            return true;
        }

        var message = AppStrings.Format("Str_UnsavedChangesPromptFormat", ParameterEditor.ModifiedCount);
        return ConfirmDiscardUnsavedChangesHandler(message);
    }

    private ProbedPortInfo? BuildFallbackProbedPortFromConnection()
    {
        if (string.IsNullOrWhiteSpace(DeviceBar.ConnectedPortId) || !DeviceBar.ConnectedTransport.HasValue)
        {
            return null;
        }

        var port = new DevicePortInfo(
            DeviceBar.ConnectedPortId,
            DeviceBar.ConnectedPortId,
            DeviceBar.ConnectedTransport.Value,
            null,
            null,
            DeviceBar.SelectedBrandId);
        return DeviceRouterService.BuildComResultFromHint(port, ProgrammerHardwareKind.Unknown);
    }

    private static string BuildPassivePortSignature(IReadOnlyList<DevicePortInfo> ports) =>
        string.Join(";", ports
            .OrderBy(p => p.PortId, StringComparer.OrdinalIgnoreCase)
            .Select(p => $"{p.PortId}|{(int)p.Kind}|{p.VidPid ?? string.Empty}"));

    private Task DisconnectActiveAsync() => DisconnectActiveInternalAsync(silent: false);

    private async Task DisconnectActiveInternalAsync(bool silent, bool preserveAutoReadyUi = false)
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

        if (!preserveAutoReadyUi)
        {
            DeviceBar.IsConnected = false;
            DeviceBar.IsAutoReadyMode = false;
            DeviceBar.ConnectedPortId = null;
            DeviceBar.ConnectedTransport = null;
            if (!AllowManualBrandSelection)
            {
                _suppressBrandChange = true;
                DeviceBar.SelectedBrandId = null;
                _suppressBrandChange = false;
                DeviceBar.ActiveCapabilities = null;
                DeviceBar.ActiveBrandBadgeText = string.Empty;
                OnPropertyChanged(nameof(WindowTitle));
            }
        }

        UpdateLeaseStatus();

        if (!silent && !preserveAutoReadyUi)
        {
            SetLocalizedStatus("Str_StatusDisconnectedMessage");
        }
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
            if (!AllowManualBrandSelection &&
                !IsBrandFilterAll &&
                !string.Equals(model.BrandId, CatalogBrandFilterKey, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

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
                              model.BrandBadge.Contains(query, StringComparison.OrdinalIgnoreCase) ||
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
        OnPropertyChanged(nameof(ShowCatalogEmptyMessage));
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
        OnPropertyChanged(nameof(IsReadDriverActive));
        OnPropertyChanged(nameof(ReadDriverButtonText));
        OnPropertyChanged(nameof(ShowDaliMagicIdleHint));
        OnPropertyChanged(nameof(CanVerifyDriver));
        OnPropertyChanged(nameof(CanWriteDriver));
        OnPropertyChanged(nameof(CanReadProgrammer));
        OnPropertyChanged(nameof(CanWriteProgrammer));
        OnPropertyChanged(nameof(CanResetDefaults));
        OnPropertyChanged(nameof(CanLoadCatalogModel));
        OnPropertyChanged(nameof(CanSaveProfile));
        OnPropertyChanged(nameof(CanExportProfilesZip));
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
        ToggleAutoModeCommand.NotifyCanExecuteChanged();
        ResetAutoCountersCommand.NotifyCanExecuteChanged();
        DismissAutoModeBarCommand.NotifyCanExecuteChanged();
        OpenSaveProfileDialogCommand.NotifyCanExecuteChanged();
        SaveActiveProfileAsCommand.NotifyCanExecuteChanged();
        UpdateActiveProfileCommand.NotifyCanExecuteChanged();
        ClearActiveProfileCommand.NotifyCanExecuteChanged();
        ImportProfilesCommand.NotifyCanExecuteChanged();
        ExportProfilesZipCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanToggleAutoMode));
        OnPropertyChanged(nameof(CanStartProfileAutoMode));
        OnPropertyChanged(nameof(ProfileAutoStartTooltip));
        OnPropertyChanged(nameof(CanEditAutoBatchTarget));
        OnPropertyChanged(nameof(CanResetAutoCounters));
        OnPropertyChanged(nameof(CanDismissAutoModeBar));
        ReadProgrammerCommand.NotifyCanExecuteChanged();
        WriteProgrammerCommand.NotifyCanExecuteChanged();
        ResetDefaultsCommand.NotifyCanExecuteChanged();
        LoadCatalogModelCommand.NotifyCanExecuteChanged();
        WattCalibrator.NotifyCanWriteChanged();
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

        if (_pendingUsbTopologyRefresh)
        {
            _pendingUsbTopologyRefresh = false;
            _ = HandleUsbTopologyChangedAsync();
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

    // -------------------------------------------------------------------------
    // Phase C: Luminaire Profiles Library & Same-Brand Variant Transfer
    // -------------------------------------------------------------------------

    [RelayCommand]
    private void SelectProfileBrandFilter(string? brandKey)
    {
        if (!string.IsNullOrWhiteSpace(brandKey))
        {
            ProfileBrandFilterKey = brandKey;
        }
    }

    [RelayCommand]
    private void SelectProfileKelvinFilter(object? param)
    {
        switch (param)
        {
            case ProfileKelvinFilterOption opt:
                ProfileKelvinFilter = opt.KelvinValue;
                break;

            case int k:
                ProfileKelvinFilter = k;
                break;

            case string kelvinText when string.IsNullOrWhiteSpace(kelvinText) || string.Equals(kelvinText, "All", StringComparison.OrdinalIgnoreCase):
                ProfileKelvinFilter = null;
                break;

            case string kelvinText when int.TryParse(kelvinText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed):
                ProfileKelvinFilter = parsed;
                break;

            case null:
                ProfileKelvinFilter = null;
                break;
        }
    }

    [RelayCommand]
    private void ToggleProfileCategorySidebar() =>
        IsProfileCategorySidebarOpen = !IsProfileCategorySidebarOpen;

    [RelayCommand]
    private void SelectProfileCategory(ProfileCategoryNodeViewModel? node)
    {
        if (node is null)
        {
            return;
        }

        SelectedProfileCategoryKind = node.NodeKind;
        SelectedProfileFamily = node.FamilyKey;
        SelectedProfileVariant = node.VariantKey;
        ApplyProfileCategorySelectionInPlace();
        ApplyProfileFilterAndSorting(rebuildCategoryTree: false);
    }

    [RelayCommand]
    private void ToggleProfileCategoryExpand(ProfileCategoryNodeViewModel? node)
    {
        if (node is null || node.NodeKind != ProfileCategoryNodeKind.Family || string.IsNullOrWhiteSpace(node.FamilyKey))
        {
            return;
        }

        node.IsExpanded = !node.IsExpanded;
        if (node.IsExpanded)
        {
            _collapsedProfileFamilies.Remove(node.FamilyKey);
        }
        else
        {
            _collapsedProfileFamilies.Add(node.FamilyKey);
        }
    }

    [RelayCommand(CanExecute = nameof(CanSaveProfile))]
    private void OpenSaveProfileDialog()
    {
        SaveProfileWithDialogCore(seedProfile: ActiveProfile, saveAsNew: ActiveProfile is null);
    }

    [RelayCommand(CanExecute = nameof(CanSaveProfile))]
    private void SaveActiveProfileAs()
    {
        SaveProfileWithDialogCore(seedProfile: ActiveProfile, saveAsNew: true);
    }

    [RelayCommand(CanExecute = nameof(CanUpdateActiveProfile))]
    private void UpdateActiveProfile()
    {
        if (ActiveProfile is null || ParameterEditor.Schema is null)
        {
            return;
        }

        var schema = ParameterEditor.Schema;
        var proposed = ParameterEditor.BuildProposedSnapshot();
        var diffs = ParameterDefaultDiffBuilder.BuildDefaultChanges(schema, proposed, LocalizationService.TranslateParameterLabel);
        var currentDisplay = ParameterDefaultDiffBuilder.ExtractOutputCurrentDisplay(schema, proposed.Values);

        var updated = ActiveProfile with
        {
            DriverBinding = new LuminaireDriverBinding(schema.BrandId, schema.ModelId, schema.ModelName),
            Parameters = proposed.Values,
            SelectedProgrammingFeatures = proposed.SelectedProgrammingFeatures,
            DefaultChangesSummary = diffs,
            OutputCurrentDisplay = currentDisplay,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        var saved = _profileStore.Save(updated);
        ActiveProfile = saved;
        IsActiveProfileDirty = false;
        ReloadProfilesFromStore();
        SetLocalizedStatus("Str_ProfileStatusUpdatedFormat", saved.ProfileName);
    }

    private bool CanUpdateActiveProfile => !IsBusy && HasActiveProfile && IsActiveProfileDirty && ParameterEditor.HasSchema;

    [RelayCommand(CanExecute = nameof(HasActiveProfile))]
    private void ClearActiveProfile()
    {
        ActiveProfile = null;
        IsActiveProfileDirty = false;
    }

    [RelayCommand]
    private async Task LoadProfileToEditorAsync(ProfileCardViewModel? card)
    {
        if (card is null || IsBusy)
        {
            return;
        }

        if (!ConfirmDiscardUnsavedChangesIfNeeded())
        {
            return;
        }

        await LoadProfileToEditorInternalAsync(card.Profile, startAutoModeAfterLoad: false);
    }

    [RelayCommand]
    private async Task StartAutoModeFromProfileAsync(ProfileCardViewModel? card)
    {
        if (card is null || IsBusy)
        {
            return;
        }

        if (!ConfirmDiscardUnsavedChangesIfNeeded())
        {
            return;
        }

        await LoadProfileToEditorInternalAsync(card.Profile, startAutoModeAfterLoad: true);
    }

    [RelayCommand]
    private void TransferProfileSettings(ProfileCardViewModel? card)
    {
        if (card is null || IsBusy || ParameterEditor.Schema is null)
        {
            return;
        }

        var targetSchema = ParameterEditor.Schema;
        if (!string.Equals(card.BrandId, targetSchema.BrandId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var result = ParameterTransferHelper.TransferWithinBrand(
            card.Profile,
            targetSchema,
            ParameterEditor.LiveReadBaseline);

        ParameterEditor.ApplyTransferredValues(result.TransferredSnapshot);
        ActiveProfile = null;
        IsActiveProfileDirty = false;
        SelectedTabIndex = (int)WorkspaceTab.Programming;

        var sourceName = card.ProfileName;
        var appliedCount = result.AppliedChangedCount > 0 ? result.AppliedChangedCount : result.AppliedCount;
        if (result.SkippedEntries.Count == 0)
        {
            ShowOperationBanner(
                OperationBannerSeverity.Success,
                "Str_ProfileTransferBannerTitle",
                () => AppStrings.Format("Str_ProfileTransferOkDetailFormat", sourceName, appliedCount),
                driverNumber: null);
        }
        else
        {
            var skippedSummary = string.Join(", ", result.SkippedEntries.Take(4).Select(s => $"{s.Label} ({s.Reason})"));
            var skippedCount = result.SkippedEntries.Count;
            ShowOperationBanner(
                OperationBannerSeverity.Warning,
                "Str_ProfileTransferBannerTitle",
                () => AppStrings.Format("Str_ProfileTransferSkippedDetailFormat", sourceName, appliedCount, skippedCount, skippedSummary),
                driverNumber: null);
        }

        StatusText = AppStrings.Format("Str_ProfileStatusLoadedFormat", sourceName);
    }

    [RelayCommand]
    private void DuplicateProfile(ProfileCardViewModel? card)
    {
        if (card is null || IsBusy)
        {
            return;
        }

        try
        {
            var copy = _profileStore.Duplicate(card.ProfileId);
            ReloadProfilesFromStore();
            StatusText = AppStrings.Format("Str_ProfileStatusDuplicatedFormat", copy.ProfileName);
        }
        catch (Exception ex)
        {
            StatusText = AppStrings.Format("Str_StatusErrorFormat", ex.Message);
        }
    }

    [RelayCommand]
    private void DeleteProfile(ProfileCardViewModel? card)
    {
        if (card is null || IsBusy)
        {
            return;
        }

        if (ConfirmDeleteProfileHandler is not null)
        {
            var prompt = AppStrings.Format("Str_ProfileConfirmDeletePromptFormat", card.ProfileName);
            if (!ConfirmDeleteProfileHandler(prompt))
            {
                return;
            }
        }

        if (_profileStore.Delete(card.ProfileId))
        {
            if (ActiveProfile is not null &&
                string.Equals(ActiveProfile.ProfileId, card.ProfileId, StringComparison.OrdinalIgnoreCase))
            {
                ActiveProfile = null;
                IsActiveProfileDirty = false;
            }

            ReloadProfilesFromStore();
            StatusText = AppStrings.Format("Str_ProfileStatusDeletedFormat", card.ProfileName);
        }
    }

    [RelayCommand]
    private void ExportSingleProfile(ProfileCardViewModel? card)
    {
        if (card is null || IsBusy || PickExportSingleProfilePathHandler is null)
        {
            return;
        }

        var suggested = $"{card.ProfileId}{LuminaireProfileStore.ProfileExtension}";
        var targetPath = PickExportSingleProfilePathHandler(suggested);
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            return;
        }

        try
        {
            _profileStore.ExportProfileToFile(card.Profile, targetPath);
            StatusText = AppStrings.Format("Str_ProfileStatusExportedSingleFormat", Path.GetFileName(targetPath));
        }
        catch (Exception ex)
        {
            StatusText = AppStrings.Format("Str_StatusErrorFormat", ex.Message);
        }
    }

    [RelayCommand(CanExecute = nameof(CanExportProfilesZip))]
    private void ExportProfilesZip()
    {
        if (IsBusy || PickExportProfilesZipPathHandler is null)
        {
            return;
        }

        var defaultName = $"BlackLight-Profiller-{DateTime.Now:yyyyMMdd}.zip";
        var targetPath = PickExportProfilesZipPathHandler(defaultName);
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            return;
        }

        try
        {
            var count = _profileStore.ExportAllToZip(targetPath);
            StatusText = AppStrings.Format("Str_ProfileStatusExportedZipFormat", count);
        }
        catch (Exception ex)
        {
            StatusText = AppStrings.Format("Str_StatusErrorFormat", ex.Message);
        }
    }

    [RelayCommand]
    private void ImportProfiles()
    {
        if (IsBusy || PickImportProfilePathHandler is null)
        {
            return;
        }

        var sourcePath = PickImportProfilePathHandler();
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return;
        }

        try
        {
            var imported = _profileStore.ImportFromFile(sourcePath, overwriteExisting: false);
            ReloadProfilesFromStore();
            StatusText = AppStrings.Format("Str_ProfileStatusImportedFormat", imported.Count);
        }
        catch (Exception ex)
        {
            StatusText = AppStrings.Format("Str_StatusErrorFormat", ex.Message);
        }
    }

    private void SaveProfileWithDialogCore(
        LuminaireProfile? seedProfile,
        bool saveAsNew,
        double? overrideTargetPowerW = null,
        double? overrideMeasuredPowerW = null)
    {
        if (!CanSaveProfile || ParameterEditor.Schema is null)
        {
            return;
        }

        var schema = ParameterEditor.Schema;
        var proposed = ParameterEditor.BuildProposedSnapshot();
        var diffs = ParameterDefaultDiffBuilder.BuildDefaultChanges(schema, proposed, LocalizationService.TranslateParameterLabel);
        var currentDisplay = ParameterDefaultDiffBuilder.ExtractOutputCurrentDisplay(schema, proposed.Values) ?? "—";

        var existingFamilies = AllProfiles
            .Select(c => c.ResolvedFamily)
            .Where(f => !string.IsNullOrWhiteSpace(f));
        var useCalibFallback = seedProfile is null && (WattCalibrator.IsOpen || WattCalibrator.HasTrials);
        var prefillTargetW = overrideTargetPowerW ?? (useCalibFallback ? WattCalibrator.ParsedTargetPowerW : null);
        var prefillMeasuredW = overrideMeasuredPowerW ?? (useCalibFallback ? WattCalibrator.ParsedMeasuredPowerW : null);
        var dialogVm = new SaveProfileDialogViewModel(
            schema,
            currentDisplay,
            diffs.Count,
            seedProfile,
            existingFamilies,
            prefillTargetW,
            prefillMeasuredW);
        if (ShowSaveProfileDialogHandler is not null && ShowSaveProfileDialogHandler(dialogVm) != true)
        {
            return;
        }

        if (!dialogVm.TryBuildMetadata(
                out var profileName,
                out var family,
                out var variant,
                out var targetW,
                out var measuredW,
                out var ledBoard,
                out var colorTempK,
                out var notes))
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var profileId = !saveAsNew && seedProfile is not null
            ? seedProfile.ProfileId
            : _profileStore.CreateUniqueProfileId(profileName);

        var profile = new LuminaireProfile(
            SchemaVersion: LuminaireProfile.CurrentSchemaVersion,
            ProfileId: profileId,
            ProfileName: profileName,
            LuminaireFamily: family,
            TargetPowerW: targetW,
            MeasuredPowerW: measuredW,
            LedBoardSpec: ledBoard,
            Notes: notes,
            DriverBinding: new LuminaireDriverBinding(schema.BrandId, schema.ModelId, schema.ModelName),
            Parameters: proposed.Values,
            SelectedProgrammingFeatures: proposed.SelectedProgrammingFeatures,
            DefaultChangesSummary: diffs,
            CreatedAtUtc: !saveAsNew && seedProfile is not null ? seedProfile.CreatedAtUtc : now,
            UpdatedAtUtc: now)
        {
            OutputCurrentDisplay = currentDisplay,
            ColorTemperatureK = colorTempK,
            LuminaireVariant = variant
        };

        var saved = _profileStore.Save(profile);
        ActiveProfile = saved;
        IsActiveProfileDirty = false;
        ReloadProfilesFromStore();
        SetLocalizedStatus("Str_ProfileStatusSavedFormat", saved.ProfileName);
    }

    public bool CanStartProfileAutoMode => !IsBusy && DeviceBar.IsConnected;

    public string ProfileAutoStartTooltip => DeviceBar.IsConnected
        ? AppStrings.Get("Str_ProfileBtnAutoStart")
        : AppStrings.Get("Str_ProfileAutoDisconnectedTooltip");

    [RelayCommand]
    private void OpenAppDataFolder()
    {
        try
        {
            Directory.CreateDirectory(AppDataDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = AppDataDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            StatusText = AppStrings.Format("Str_StatusErrorFormat", ex.Message);
        }
    }

    private async Task LoadProfileToEditorInternalAsync(LuminaireProfile profile, bool startAutoModeAfterLoad)
    {
        var loadedSuccessfully = false;
        await ExecuteSafeAsync(async () =>
        {
            StatusText = AppStrings.Format("Str_ProfileStatusLoadingFormat", profile.ProfileName);
            var binding = profile.DriverBinding;
            var sameSchemaAlreadyLoaded =
                ParameterEditor.Schema is { } existingSchema &&
                string.Equals(existingSchema.BrandId, binding.BrandId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(existingSchema.ModelId, binding.ModelId, StringComparison.OrdinalIgnoreCase);

            var preserveLiveBaseline = sameSchemaAlreadyLoaded && ParameterEditor.LiveReadBaseline is not null;

            if (!sameSchemaAlreadyLoaded)
            {
                var host = await EnsureActiveHostAsync(binding.BrandId);
                var capabilities = await host.GetCapabilitiesAsync();
                SetActiveBrandSilently(binding.BrandId, capabilities);
                var schema = await host.GetModelSchemaAsync(binding.ModelId);
                SessionWriteCount = 0;
                ClearOperationBanner();
                ParameterEditor.LoadSchema(schema);
                SyncCatalogSelection(binding.ModelId, binding.BrandId);
            }

            var profileSnapshot = new DriverSnapshot(
                BrandId: binding.BrandId,
                ModelId: binding.ModelId,
                ReportedHardwareModelId: preserveLiveBaseline ? ParameterEditor.LiveReadBaseline?.ReportedHardwareModelId : null,
                Values: profile.Parameters,
                IsFromLiveRead: false)
            {
                SelectedProgrammingFeatures = profile.SelectedProgrammingFeatures
            };

            if (preserveLiveBaseline)
            {
                ParameterEditor.ApplyTransferredValues(profileSnapshot);
            }
            else
            {
                ParameterEditor.ApplySnapshot(
                    profileSnapshot,
                    setAsLiveBaseline: false,
                    AppStrings.Format("Str_ProfileBaselineFormat", profile.ProfileName),
                    "Str_ProfileBaselineFormat",
                    profile.ProfileName);
            }

            ActiveProfile = profile;
            IsActiveProfileDirty = false;
            NotifyActionCommands();
            SelectedTabIndex = (int)WorkspaceTab.Programming;
            SetLocalizedStatus("Str_ProfileStatusLoadedFormat", profile.ProfileName);
            loadedSuccessfully = true;
        });

        if (loadedSuccessfully && startAutoModeAfterLoad)
        {
            if (CanToggleAutoMode && !IsAutoModeRunning)
            {
                await ToggleAutoModeAsync();
            }
            else if (!DeviceBar.IsConnected)
            {
                StatusText = AppStrings.Get("Str_StatusConnectRequired");
            }
        }
    }

    public void ReloadProfilesFromStore()
    {
        var loaded = _profileStore.LoadAll();
        AllProfiles.Clear();
        foreach (var profile in loaded)
        {
            AllProfiles.Add(new ProfileCardViewModel(profile));
        }

        ApplyProfileFilterAndSorting();
        OnPropertyChanged(nameof(HasAnyProfiles));
        OnPropertyChanged(nameof(CanExportProfilesZip));
        ExportProfilesZipCommand.NotifyCanExecuteChanged();
    }

    private void ApplyProfileFilterAndSorting(bool rebuildCategoryTree = true)
    {
        var liveBrandId = HasLiveDriverForProfiles ? ParameterEditor.Schema?.BrandId : null;
        var liveModelId = HasLiveDriverForProfiles ? ParameterEditor.Schema?.ModelId : null;
        var activeProfileId = ActiveProfile?.ProfileId;
        var query = ProfileSearchText.Trim();

        foreach (var card in AllProfiles)
        {
            card.UpdateLiveContext(liveBrandId, liveModelId, activeProfileId);
        }

        if (rebuildCategoryTree)
        {
            RebuildProfileCategoryTree();
        }
        else
        {
            ApplyProfileCategorySelectionInPlace();
        }
        RebuildProfileKelvinFilterOptions();

        FilteredProfiles.Clear();
        CompatibleProfiles.Clear();
        OtherProfiles.Clear();

        foreach (var card in AllProfiles)
        {
            if (!MatchesSelectedProfileCategory(card))
            {
                continue;
            }

            if (!IsProfileBrandFilterAll &&
                !string.Equals(card.BrandId, ProfileBrandFilterKey, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (ProfileKelvinFilter.HasValue && card.ColorTemperatureK != ProfileKelvinFilter.Value)
            {
                continue;
            }

            if (!card.MatchesSearch(query))
            {
                continue;
            }

            FilteredProfiles.Add(card);
            if (HasLiveDriverForProfiles)
            {
                if (card.IsCompatibleWithReadDriver)
                {
                    CompatibleProfiles.Add(card);
                }
                else
                {
                    OtherProfiles.Add(card);
                }
            }
        }

        OnPropertyChanged(nameof(HasAnyProfiles));
        OnPropertyChanged(nameof(ShowProfileCategorySidebar));
        OnPropertyChanged(nameof(ShowProfileSidebarReopenButton));
        OnPropertyChanged(nameof(HasFilteredProfiles));
        OnPropertyChanged(nameof(ShowProfilesNoMatchMessage));
        OnPropertyChanged(nameof(HasCompatibleProfiles));
        OnPropertyChanged(nameof(HasOtherProfiles));
        OnPropertyChanged(nameof(ProfilesCountText));
        OnPropertyChanged(nameof(HasLiveDriverForProfiles));
        OnPropertyChanged(nameof(ProfilesLiveDriverBannerText));
    }

    private void RebuildProfileCategoryTree()
    {
        ProfileCategoryTree.Clear();
        if (AllProfiles.Count == 0)
        {
            SelectedProfileCategoryKind = ProfileCategoryNodeKind.All;
            SelectedProfileFamily = null;
            SelectedProfileVariant = null;
            return;
        }

        var totalCompat = AllProfiles.Count(c => c.IsCompatibleWithReadDriver);
        var allNode = new ProfileCategoryNodeViewModel(
            ProfileCategoryNodeKind.All,
            AppStrings.Get("Str_ProfileCategoryAll"),
            totalCount: AllProfiles.Count,
            compatibleCount: totalCompat);
        ProfileCategoryTree.Add(allNode);

        var standardLabel = AppStrings.Get("Str_ProfileVariantStandard");
        var uncategorizedCards = new List<ProfileCardViewModel>();
        var familyGroups = new Dictionary<string, List<ProfileCardViewModel>>(StringComparer.OrdinalIgnoreCase);

        foreach (var card in AllProfiles)
        {
            var fam = card.ResolvedFamily;
            if (string.IsNullOrWhiteSpace(fam))
            {
                uncategorizedCards.Add(card);
                continue;
            }

            if (!familyGroups.TryGetValue(fam, out var list))
            {
                list = new List<ProfileCardViewModel>();
                familyGroups[fam] = list;
            }

            list.Add(card);
        }

        ProfileCategoryNodeViewModel? matchedSelectedNode = null;

        foreach (var kv in familyGroups.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            var familyName = kv.Key;
            var familyCards = kv.Value;
            var familyNode = new ProfileCategoryNodeViewModel(
                ProfileCategoryNodeKind.Family,
                familyName,
                familyKey: familyName,
                variantKey: null,
                totalCount: familyCards.Count,
                compatibleCount: familyCards.Count(c => c.IsCompatibleWithReadDriver))
            {
                IsExpanded = !_collapsedProfileFamilies.Contains(familyName)
            };

            if (SelectedProfileCategoryKind == ProfileCategoryNodeKind.Family &&
                string.Equals(SelectedProfileFamily, familyName, StringComparison.OrdinalIgnoreCase))
            {
                matchedSelectedNode = familyNode;
            }

            var variantGroups = familyCards
                .GroupBy(c => c.ResolvedVariant ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => LuminaireProfile.GetVariantSortOrder(g.Key))
                .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var showChildren = variantGroups.Count > 1 || variantGroups.Any(g => !string.IsNullOrEmpty(g.Key));
            if (showChildren)
            {
                foreach (var vg in variantGroups)
                {
                    var varKey = vg.Key;
                    var display = string.IsNullOrEmpty(varKey)
                        ? $"{familyName} ({standardLabel})"
                        : $"{familyName}-{varKey}";
                    var childNode = new ProfileCategoryNodeViewModel(
                        ProfileCategoryNodeKind.Variant,
                        display,
                        familyKey: familyName,
                        variantKey: varKey,
                        totalCount: vg.Count(),
                        compatibleCount: vg.Count(c => c.IsCompatibleWithReadDriver));
                    familyNode.Children.Add(childNode);

                    if (SelectedProfileCategoryKind == ProfileCategoryNodeKind.Variant &&
                        string.Equals(SelectedProfileFamily, familyName, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(SelectedProfileVariant ?? string.Empty, varKey, StringComparison.OrdinalIgnoreCase))
                    {
                        matchedSelectedNode = childNode;
                    }
                }
            }

            ProfileCategoryTree.Add(familyNode);
        }

        if (uncategorizedCards.Count > 0)
        {
            var uncatNode = new ProfileCategoryNodeViewModel(
                ProfileCategoryNodeKind.Uncategorized,
                AppStrings.Get("Str_ProfileCategoryUncategorized"),
                totalCount: uncategorizedCards.Count,
                compatibleCount: uncategorizedCards.Count(c => c.IsCompatibleWithReadDriver));
            ProfileCategoryTree.Add(uncatNode);

            if (SelectedProfileCategoryKind == ProfileCategoryNodeKind.Uncategorized)
            {
                matchedSelectedNode = uncatNode;
            }
        }

        if (matchedSelectedNode is null)
        {
            SelectedProfileCategoryKind = ProfileCategoryNodeKind.All;
            SelectedProfileFamily = null;
            SelectedProfileVariant = null;
            allNode.IsSelected = true;
        }
        else
        {
            matchedSelectedNode.IsSelected = true;
        }
    }

    private void RebuildProfileKelvinFilterOptions()
    {
        var distinctKelvins = AllProfiles
            .Where(MatchesSelectedProfileCategory)
            .Where(c => c.ColorTemperatureK.HasValue)
            .Select(c => c.ColorTemperatureK!.Value)
            .Distinct()
            .OrderBy(k => k)
            .ToList();

        ProfileKelvinFilterOptions.Clear();

        if (distinctKelvins.Count < 2)
        {
            if (ProfileKelvinFilter.HasValue)
            {
                _suppressKelvinFilterChange = true;
                try
                {
                    ProfileKelvinFilter = null;
                }
                finally
                {
                    _suppressKelvinFilterChange = false;
                }
            }
        }
        else
        {
            if (ProfileKelvinFilter.HasValue && !distinctKelvins.Contains(ProfileKelvinFilter.Value))
            {
                _suppressKelvinFilterChange = true;
                try
                {
                    ProfileKelvinFilter = null;
                }
                finally
                {
                    _suppressKelvinFilterChange = false;
                }
            }

            ProfileKelvinFilterOptions.Add(new ProfileKelvinFilterOption(
                null,
                AppStrings.Get("Str_CatalogTransportAll"),
                isSelected: !ProfileKelvinFilter.HasValue,
                onSelected: OnProfileKelvinOptionSelected));

            foreach (var k in distinctKelvins)
            {
                ProfileKelvinFilterOptions.Add(new ProfileKelvinFilterOption(
                    k,
                    $"{k.ToString(CultureInfo.InvariantCulture)}K",
                    isSelected: ProfileKelvinFilter == k,
                    onSelected: OnProfileKelvinOptionSelected));
            }
        }

        OnPropertyChanged(nameof(ShowProfileKelvinFilter));
    }

    private void OnProfileKelvinOptionSelected(int? kelvinValue)
    {
        if (_suppressKelvinFilterChange || ProfileKelvinFilter == kelvinValue)
        {
            return;
        }

        ProfileKelvinFilter = kelvinValue;
    }

    private void ApplyProfileCategorySelectionInPlace()
    {
        bool Matches(ProfileCategoryNodeViewModel node) => node.NodeKind switch
        {
            ProfileCategoryNodeKind.All => SelectedProfileCategoryKind == ProfileCategoryNodeKind.All,
            ProfileCategoryNodeKind.Uncategorized => SelectedProfileCategoryKind == ProfileCategoryNodeKind.Uncategorized,
            ProfileCategoryNodeKind.Family =>
                SelectedProfileCategoryKind == ProfileCategoryNodeKind.Family &&
                string.Equals(node.FamilyKey, SelectedProfileFamily, StringComparison.OrdinalIgnoreCase),
            ProfileCategoryNodeKind.Variant =>
                SelectedProfileCategoryKind == ProfileCategoryNodeKind.Variant &&
                string.Equals(node.FamilyKey, SelectedProfileFamily, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(node.VariantKey ?? string.Empty, SelectedProfileVariant ?? string.Empty, StringComparison.OrdinalIgnoreCase),
            _ => false
        };

        var anySelected = false;
        foreach (var node in ProfileCategoryTree)
        {
            var selected = Matches(node);
            node.IsSelected = selected;
            anySelected |= selected;

            foreach (var child in node.Children)
            {
                var childSelected = Matches(child);
                child.IsSelected = childSelected;
                anySelected |= childSelected;
            }
        }

        if (!anySelected && ProfileCategoryTree.Count > 0)
        {
            ProfileCategoryTree[0].IsSelected = true;
        }
    }

    private bool MatchesSelectedProfileCategory(ProfileCardViewModel card) =>
        SelectedProfileCategoryKind switch
        {
            ProfileCategoryNodeKind.All => true,
            ProfileCategoryNodeKind.Uncategorized => string.IsNullOrWhiteSpace(card.ResolvedFamily),
            ProfileCategoryNodeKind.Family => string.Equals(card.ResolvedFamily, SelectedProfileFamily, StringComparison.OrdinalIgnoreCase),
            ProfileCategoryNodeKind.Variant =>
                string.Equals(card.ResolvedFamily, SelectedProfileFamily, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(card.ResolvedVariant ?? string.Empty, SelectedProfileVariant ?? string.Empty, StringComparison.OrdinalIgnoreCase),
            _ => true
        };

    private void TryMatchReadDriverToSavedProfile(DriverSnapshot liveSnapshot)
    {
        if (ParameterEditor.Schema is null)
        {
            return;
        }

        var schema = ParameterEditor.Schema;
        foreach (var card in AllProfiles)
        {
            if (ParameterDefaultDiffBuilder.MatchesLiveSnapshot(schema, liveSnapshot, card.Profile))
            {
                ActiveProfile = card.Profile;
                IsActiveProfileDirty = false;
                var matchedName = card.ProfileName;
                ShowOperationBanner(
                    OperationBannerSeverity.Success,
                    "Str_ProfileMatchedBannerTitle",
                    () => AppStrings.Format("Str_ProfileMatchedBannerDetailFormat", matchedName),
                    driverNumber: null);
                return;
            }
        }

        if (ActiveProfile is not null)
        {
            ActiveProfile = null;
            IsActiveProfileDirty = false;
        }
    }

    private void RefreshActiveProfileDirtyState()
    {
        if (ActiveProfile is null || ParameterEditor.Schema is null)
        {
            IsActiveProfileDirty = false;
            return;
        }

        var current = ParameterEditor.BuildProposedSnapshot();
        IsActiveProfileDirty = !ParameterDefaultDiffBuilder.MatchesLiveSnapshot(
            ParameterEditor.Schema,
            current,
            ActiveProfile);
    }
}
