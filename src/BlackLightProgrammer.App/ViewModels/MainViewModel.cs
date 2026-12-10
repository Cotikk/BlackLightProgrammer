using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using BlackLightProgrammer.App.Services;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BlackLightProgrammer.App.ViewModels;

public sealed record TransportFilterOption(TransportKind? Transport, string DisplayText);

public sealed partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    private readonly AppSettingsService _settingsService;
    private readonly PortBindingStore _portBindingStore;
    private readonly TransportLeaseManager _leaseManager;
    private readonly WindowsPortDiscoveryService _portDiscoveryService;
    private readonly AdapterRegistry _adapterRegistry;
    private readonly WriteSafetyCoordinator _writeSafetyCoordinator;
    private readonly HashSet<AdapterProcessHost> _subscribedHosts = new();
    private readonly SemaphoreSlim _operationGate = new(1, 1);

    private AdapterProcessHost? _activeHost;
    private long _schemaLoadGeneration;
    private bool _suppressBrandChange;
    private bool _suppressModelChange;
    private bool _initialized;

    [ObservableProperty]
    private DriverModelSummary? _selectedModel;

    [ObservableProperty]
    private string _catalogSearchText = string.Empty;

    [ObservableProperty]
    private TransportFilterOption? _selectedTransportFilter;

    [ObservableProperty]
    private string _statusText;

    [ObservableProperty]
    private string _leaseStatusText;

    [ObservableProperty]
    private bool _isBusy;

    public MainViewModel(
        AppSettingsService settingsService,
        PortBindingStore portBindingStore,
        TransportLeaseManager leaseManager,
        WindowsPortDiscoveryService portDiscoveryService,
        AdapterRegistry adapterRegistry,
        WriteSafetyCoordinator writeSafetyCoordinator)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _portBindingStore = portBindingStore ?? throw new ArgumentNullException(nameof(portBindingStore));
        _leaseManager = leaseManager ?? throw new ArgumentNullException(nameof(leaseManager));
        _portDiscoveryService = portDiscoveryService ?? throw new ArgumentNullException(nameof(portDiscoveryService));
        _adapterRegistry = adapterRegistry ?? throw new ArgumentNullException(nameof(adapterRegistry));
        _writeSafetyCoordinator = writeSafetyCoordinator ?? throw new ArgumentNullException(nameof(writeSafetyCoordinator));

        DeviceBar = new DeviceBarViewModel();
        ParameterEditor = new ParameterEditorViewModel();
        CaptureConsole = new CaptureConsoleViewModel();

        _statusText = AppStrings.Get("Str_StatusReady");
        _leaseStatusText = AppStrings.Get("Str_LeaseNone");

        TransportFilters = new ObservableCollection<TransportFilterOption>
        {
            new(null, AppStrings.Get("Str_CatalogTransportAll")),
            new(TransportKind.SerialCom, AppStrings.Get("Str_TransportSerialCom")),
            new(TransportKind.FeigNfc, AppStrings.Get("Str_TransportFeigNfc")),
            new(TransportKind.DaliBus, AppStrings.Get("Str_TransportDaliBus"))
        };
        _selectedTransportFilter = TransportFilters[0];

        DeviceBar.PropertyChanged += OnDeviceBarPropertyChanged;
    }

    public DeviceBarViewModel DeviceBar { get; }

    public ParameterEditorViewModel ParameterEditor { get; }

    public CaptureConsoleViewModel CaptureConsole { get; }

    public ObservableCollection<DriverModelSummary> AllModels { get; } = new();

    public ObservableCollection<DriverModelSummary> FilteredModels { get; } = new();

    public ObservableCollection<TransportFilterOption> TransportFilters { get; }

    public bool HasFilteredModels => FilteredModels.Count > 0;

    public string CatalogCountText => AppStrings.Format("Str_CatalogCountFormat", FilteredModels.Count, AllModels.Count);

    public string WindowTitle => string.IsNullOrWhiteSpace(DeviceBar.SelectedBrandId)
        ? AppStrings.Get("Str_AppTitle")
        : AppStrings.Format("Str_WindowTitleFormat", DeviceBar.SelectedBrandId);

    public bool CanReadDriver =>
        !IsBusy &&
        ParameterEditor.HasSchema &&
        DeviceBar.IsConnected &&
        (DeviceBar.ActiveCapabilities?.SupportsDriverReadWrite ?? false);

    public bool CanWriteDriver =>
        !IsBusy &&
        ParameterEditor.HasSchema &&
        (DeviceBar.IsConnected || DeviceBar.DryRunEnabled) &&
        (DeviceBar.ActiveCapabilities?.SupportsDriverReadWrite ?? false);

    public bool CanReadProgrammer =>
        !IsBusy &&
        ParameterEditor.HasSchema &&
        DeviceBar.IsConnected &&
        (DeviceBar.ActiveCapabilities?.SupportsProgrammerMemory ?? false);

    public bool CanWriteProgrammer =>
        !IsBusy &&
        ParameterEditor.HasSchema &&
        (DeviceBar.IsConnected || DeviceBar.DryRunEnabled) &&
        (DeviceBar.ActiveCapabilities?.SupportsProgrammerMemory ?? false);

    public bool CanResetDefaults => !IsBusy && ParameterEditor.HasSchema;

    public bool ShowDisconnectedActionHint => ParameterEditor.HasSchema && !DeviceBar.IsConnected && !DeviceBar.DryRunEnabled;

    public Func<WriteDiffViewModel, bool?>? ShowWriteDiffDialogHandler { get; set; }

    public Func<IReadOnlyList<string>, string?>? PickImportFilePathHandler { get; set; }

    public Func<IReadOnlyList<string>, string, string?>? PickExportFilePathHandler { get; set; }

    public Func<string, string?>? PickSaveLogPathHandler { get; set; }

    public Action<string>? CopyTextToClipboardHandler { get; set; }

    partial void OnCatalogSearchTextChanged(string value) => ApplyModelFilter();

    partial void OnSelectedTransportFilterChanged(TransportFilterOption? value) => ApplyModelFilter();

    partial void OnIsBusyChanged(bool value)
    {
        DeviceBar.IsBusy = value;
        NotifyActionCommands();
    }

    partial void OnSelectedModelChanged(DriverModelSummary? value)
    {
        if (_suppressModelChange || !_initialized)
        {
            return;
        }

        var generation = Interlocked.Increment(ref _schemaLoadGeneration);
        if (value is not null)
        {
            _ = LoadModelSchemaAsync(value.ModelId, generation);
        }
        else
        {
            ParameterEditor.Clear();
            NotifyActionCommands();
        }
    }

    public async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }

        var settings = _settingsService.Load();
        DeviceBar.DryRunEnabled = settings.DryRunEnabled;
        CaptureConsole.IsExpanded = settings.IsCaptureConsoleExpanded;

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
                await host.ConnectAsync(selectedPort.PortId, selectedPort.Kind, DeviceBar.DryRunEnabled);
                DeviceBar.IsConnected = true;
                DeviceBar.ConnectedPortId = selectedPort.PortId;
                DeviceBar.ConnectedTransport = selectedPort.Kind;
                UpdateLeaseStatus();

                var drySuffix = DeviceBar.DryRunEnabled ? AppStrings.Get("Str_StatusDryRunSuffix") : string.Empty;
                StatusText = AppStrings.Format(
                    "Str_StatusConnectedFormat",
                    selectedPort.PortId,
                    FormatTransportKind(selectedPort.Kind),
                    drySuffix);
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

    [RelayCommand(CanExecute = nameof(CanReadDriver))]
    private async Task ReadDriverAsync()
    {
        if (!CanReadDriver || ParameterEditor.Schema is null || _activeHost is null)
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

        var modelId = ParameterEditor.Schema.ModelId;
        await ExecuteSafeAsync(async () =>
        {
            var snapshot = await _activeHost.ReadDriverAsync(modelId, target);
            var hwModel = snapshot.ReportedHardwareModelId ?? AppStrings.Get("Str_UnknownHardwareModel");
            ParameterEditor.ApplySnapshot(
                snapshot,
                setAsLiveBaseline: true,
                AppStrings.Format("Str_BaselineLiveReadFormat", hwModel));
            StatusText = AppStrings.Format("Str_StatusReadDriverOkFormat", modelId);
        });
    }

    [RelayCommand(CanExecute = nameof(CanWriteDriver))]
    private void WriteDriver()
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

        var dialogVm = new WriteDiffViewModel(
            WriteTargetKind.Driver,
            schema,
            preflight,
            DeviceBar.DryRunEnabled,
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
                        DeviceBar.DryRunEnabled,
                        forceOverride,
                        target,
                        ct);

                    if (result.Succeeded)
                    {
                        if (result.WasDryRun)
                        {
                            LogDryRunCaptureSummary(schema, WriteTargetKind.Driver, preflight.Diffs.Count);
                        }
                        else
                        {
                            var hwModel = liveBaseline?.ReportedHardwareModelId ?? schema.ModelId;
                            var newBaseline = proposed with
                            {
                                ReportedHardwareModelId = hwModel,
                                IsFromLiveRead = result.VerifiedByReadback
                            };
                            ParameterEditor.ApplySnapshot(
                                newBaseline,
                                setAsLiveBaseline: true,
                                AppStrings.Format("Str_BaselineLiveReadFormat", hwModel));
                        }

                        StatusText = result.WasDryRun
                            ? AppStrings.Format("Str_StatusWriteDriverDryRunFormat", schema.ModelId)
                            : result.VerifiedByReadback
                                ? AppStrings.Format("Str_StatusWriteDriverVerifiedFormat", schema.ModelId)
                                : AppStrings.Format("Str_StatusWriteDriverUnverifiedFormat", schema.ModelId);
                    }
                    else
                    {
                        StatusText = AppStrings.Format("Str_StatusWriteFailedFormat", result.ErrorMessage ?? string.Empty);
                    }

                    return result;
                }
                catch (AdapterCrashedException ex)
                {
                    HandleAdapterCrash(schema.BrandId, ex);
                    throw;
                }
            });

        ShowWriteDiffDialogHandler?.Invoke(dialogVm);
    }

    [RelayCommand(CanExecute = nameof(CanReadProgrammer))]
    private async Task ReadProgrammerAsync()
    {
        if (!CanReadProgrammer || ParameterEditor.Schema is null || _activeHost is null)
        {
            return;
        }

        var modelId = ParameterEditor.Schema.ModelId;
        await ExecuteSafeAsync(async () =>
        {
            var snapshot = await _activeHost.ReadProgrammerAsync(modelId);
            var hwModel = snapshot.ReportedHardwareModelId ?? modelId;
            ParameterEditor.ApplySnapshot(
                snapshot,
                setAsLiveBaseline: true,
                AppStrings.Format("Str_BaselineProgrammerFormat", hwModel));
            StatusText = AppStrings.Format("Str_StatusReadProgrammerOkFormat", modelId);
        });
    }

    [RelayCommand(CanExecute = nameof(CanWriteProgrammer))]
    private void WriteProgrammer()
    {
        if (!CanWriteProgrammer || ParameterEditor.Schema is null)
        {
            return;
        }

        var schema = ParameterEditor.Schema;
        var proposed = ParameterEditor.BuildProposedSnapshot();
        var liveBaseline = ParameterEditor.LiveReadBaseline;
        var preflight = _writeSafetyCoordinator.BuildPreflight(schema, proposed, liveBaseline);

        var dialogVm = new WriteDiffViewModel(
            WriteTargetKind.Programmer,
            schema,
            preflight,
            DeviceBar.DryRunEnabled,
            async (forceOverride, ct) =>
            {
                if (!preflight.IsValid)
                {
                    var details = string.Join("; ", preflight.ValidationIssues.Select(i => $"{i.Key}: {i.Message}"));
                    return new WriteExecutionResult(false, DeviceBar.DryRunEnabled, false, Array.Empty<ParameterDiffEntry>(), details);
                }

                if (preflight.HasModelMismatch && !forceOverride)
                {
                    var mismatchMsg = AppStrings.Format(
                        "Str_WriteDiffMismatchBannerFormat",
                        preflight.ReportedModelId ?? AppStrings.Get("Str_UnknownHardwareModel"),
                        preflight.SelectedModelId);
                    return new WriteExecutionResult(false, DeviceBar.DryRunEnabled, false, Array.Empty<ParameterDiffEntry>(), mismatchMsg);
                }

                if (DeviceBar.DryRunEnabled)
                {
                    LogDryRunCaptureSummary(schema, WriteTargetKind.Programmer, preflight.Diffs.Count);
                    StatusText = AppStrings.Format("Str_StatusWriteDriverDryRunFormat", schema.ModelId);
                    return new WriteExecutionResult(true, true, false, Array.Empty<ParameterDiffEntry>(), null);
                }

                try
                {
                    var host = await EnsureActiveHostAsync(schema.BrandId, ct);
                    await host.WriteProgrammerAsync(proposed, dryRun: false, ct);

                    var caps = DeviceBar.ActiveCapabilities ?? await host.GetCapabilitiesAsync(ct);
                    if (!caps.SupportsReadbackVerify)
                    {
                        StatusText = AppStrings.Format("Str_StatusWriteDriverUnverifiedFormat", schema.ModelId);
                        return new WriteExecutionResult(true, false, false, Array.Empty<ParameterDiffEntry>(), null);
                    }

                    var readback = await host.ReadProgrammerAsync(schema.ModelId, ct);
                    var mismatches = CompareSnapshotMismatches(schema, proposed, readback);
                    if (mismatches.Count > 0)
                    {
                        var failMsg = AppStrings.Format("Str_WriteDiffResultMismatchHeaderFormat", mismatches.Count);
                        StatusText = AppStrings.Format("Str_StatusWriteFailedFormat", failMsg);
                        return new WriteExecutionResult(false, false, false, mismatches, failMsg);
                    }

                    ParameterEditor.ApplySnapshot(
                        readback,
                        setAsLiveBaseline: true,
                        AppStrings.Format("Str_BaselineProgrammerFormat", readback.ReportedHardwareModelId ?? schema.ModelId));
                    StatusText = AppStrings.Format("Str_StatusWriteDriverVerifiedFormat", schema.ModelId);
                    return new WriteExecutionResult(true, false, true, Array.Empty<ParameterDiffEntry>(), null);
                }
                catch (AdapterCrashedException ex)
                {
                    HandleAdapterCrash(schema.BrandId, ex);
                    throw;
                }
            });

        ShowWriteDiffDialogHandler?.Invoke(dialogVm);
    }

    [RelayCommand(CanExecute = nameof(CanResetDefaults))]
    private void ResetDefaults()
    {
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
                _suppressModelChange = true;
                SelectedModel = matchingModel;
                _suppressModelChange = false;
            }

            var schema = await _activeHost.GetModelSchemaAsync(vendorFile.ModelId);
            ParameterEditor.LoadSchema(schema);
            ParameterEditor.ApplySnapshot(
                vendorFile.Snapshot,
                setAsLiveBaseline: false,
                AppStrings.Format("Str_BaselineVendorFileFormat", Path.GetFileName(vendorFile.FilePath)));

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

    private void LogDryRunCaptureSummary(DriverSchema schema, WriteTargetKind targetKind, int diffCount)
    {
        var targetName = targetKind == WriteTargetKind.Driver
            ? AppStrings.Get("Str_TargetDriver")
            : AppStrings.Get("Str_TargetProgrammer");
        var summary = AppStrings.Format(
            "Str_CaptureDryRunSummaryFormat",
            schema.ModelId,
            targetName,
            diffCount);

        CaptureConsole.AppendFrame(new CaptureFrameEntry(
            TimestampUtc: DateTimeOffset.UtcNow,
            BrandId: schema.BrandId,
            Direction: CaptureDirection.Info,
            Transport: AppStrings.Get("Str_DryRun"),
            Summary: summary,
            HexPayload: null));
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
                DryRunEnabled = DeviceBar.DryRunEnabled,
                IsCaptureConsoleExpanded = CaptureConsole.IsExpanded
            });
        }
        catch
        {
            // Non-fatal settings persistence failure.
        }
    }

    public async ValueTask DisposeAsync()
    {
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

        await _adapterRegistry.DisposeAsync().ConfigureAwait(false);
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
                 nameof(DeviceBarViewModel.DryRunEnabled) or
                 nameof(DeviceBarViewModel.ActiveCapabilities) or
                 nameof(DeviceBarViewModel.SelectedPort) or
                 nameof(DeviceBarViewModel.IsBusy))
        {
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
            StatusText = AppStrings.Format("Str_SplashLoadingCatalogFormat", capabilities.DisplayName);
            var models = await host.ListModelsAsync();
            StatusText = AppStrings.Get("Str_SplashScanningPorts");
            var adapterPorts = await host.ListPortsAsync();
            var windowsPorts = await Task.Run(() => _portDiscoveryService.DiscoverPorts());
            var mergedPorts = _portDiscoveryService.MergeWithAdapterPorts(windowsPorts, adapterPorts);

            _activeHost = host;
            DeviceBar.ActiveCapabilities = capabilities;

            AllModels.Clear();
            foreach (var model in models)
            {
                AllModels.Add(model);
            }

            DeviceBar.SetPorts(mergedPorts, preferredPortId);

            _suppressModelChange = true;
            ApplyModelFilter();
            var initialModel = FilteredModels.FirstOrDefault() ?? AllModels.FirstOrDefault();
            SelectedModel = initialModel;
            _suppressModelChange = false;

            StatusText = AppStrings.Get("Str_SplashPreparingWorkspace");
            if (initialModel is not null)
            {
                await LoadModelSchemaInternalAsync(host, initialModel.ModelId);
            }
            else
            {
                ParameterEditor.Clear();
            }

            StatusText = AppStrings.Format(
                "Str_StatusBrandLoadedFormat",
                capabilities.DisplayName,
                AllModels.Count,
                DeviceBar.Ports.Count);
            SaveCurrentSettings();
        });
    }

    private void ClearBrandSessionState()
    {
        Interlocked.Increment(ref _schemaLoadGeneration);
        _activeHost = null;
        DeviceBar.IsConnected = false;
        DeviceBar.ConnectedPortId = null;
        DeviceBar.ConnectedTransport = null;
        DeviceBar.ActiveCapabilities = null;
        DeviceBar.SetPorts(Array.Empty<DevicePortInfo>());
        AllModels.Clear();
        _suppressModelChange = true;
        SelectedModel = null;
        _suppressModelChange = false;
        ApplyModelFilter();
        ParameterEditor.Clear();
        NotifyActionCommands();
    }

    private async Task LoadModelSchemaAsync(string modelId, long generation)
    {
        await ExecuteSafeAsync(async () =>
        {
            if (_activeHost is null ||
                generation != Volatile.Read(ref _schemaLoadGeneration) ||
                !string.Equals(SelectedModel?.ModelId, modelId, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var host = _activeHost;
            var schema = await host.GetModelSchemaAsync(modelId);
            if (!ReferenceEquals(_activeHost, host) ||
                generation != Volatile.Read(ref _schemaLoadGeneration) ||
                !string.Equals(SelectedModel?.ModelId, modelId, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            ParameterEditor.LoadSchema(schema);
            NotifyActionCommands();
            StatusText = AppStrings.Format("Str_StatusSchemaLoadedFormat", schema.ModelName, schema.Parameters.Count);
        });
    }

    private async Task LoadModelSchemaInternalAsync(AdapterProcessHost host, string modelId)
    {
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
        var transportFilter = SelectedTransportFilter?.Transport;

        FilteredModels.Clear();
        foreach (var model in AllModels)
        {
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
                _suppressModelChange = true;
                SelectedModel = matching;
                _suppressModelChange = false;
            }
        }
    }

    private void UpdateLeaseStatus()
    {
        var lease = _leaseManager.ActiveLease;
        LeaseStatusText = lease is null
            ? AppStrings.Get("Str_LeaseNone")
            : AppStrings.Format("Str_LeaseActiveFormat", lease.BrandId, lease.PortId, FormatTransportKind(lease.Kind));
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
        OnPropertyChanged(nameof(CanWriteDriver));
        OnPropertyChanged(nameof(CanReadProgrammer));
        OnPropertyChanged(nameof(CanWriteProgrammer));
        OnPropertyChanged(nameof(CanResetDefaults));
        OnPropertyChanged(nameof(ShowDisconnectedActionHint));

        RefreshPortsCommand.NotifyCanExecuteChanged();
        BindPortCommand.NotifyCanExecuteChanged();
        UnbindPortCommand.NotifyCanExecuteChanged();
        ToggleConnectCommand.NotifyCanExecuteChanged();
        ImportVendorFileCommand.NotifyCanExecuteChanged();
        ExportVendorFileCommand.NotifyCanExecuteChanged();
        ReadDriverCommand.NotifyCanExecuteChanged();
        WriteDriverCommand.NotifyCanExecuteChanged();
        ReadProgrammerCommand.NotifyCanExecuteChanged();
        WriteProgrammerCommand.NotifyCanExecuteChanged();
        ResetDefaultsCommand.NotifyCanExecuteChanged();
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

    private static IReadOnlyList<ParameterDiffEntry> CompareSnapshotMismatches(
        DriverSchema schema,
        DriverSnapshot expected,
        DriverSnapshot actual)
    {
        var mismatches = new List<ParameterDiffEntry>();
        foreach (var descriptor in schema.Parameters)
        {
            if (descriptor.ReadOnly || descriptor.Kind == ParameterKind.ReadOnly)
            {
                continue;
            }

            if (!expected.Values.TryGetValue(descriptor.Key, out var expectedVal))
            {
                continue;
            }

            if (!actual.Values.TryGetValue(descriptor.Key, out var actualVal))
            {
                mismatches.Add(new ParameterDiffEntry(
                    descriptor.Key,
                    descriptor.Label,
                    descriptor.Unit,
                    ParameterValue.FromReadOnly(string.Empty),
                    expectedVal));
                continue;
            }

            if (!expectedVal.ValueEquals(actualVal))
            {
                mismatches.Add(new ParameterDiffEntry(
                    descriptor.Key,
                    descriptor.Label,
                    descriptor.Unit,
                    actualVal,
                    expectedVal));
            }
        }

        return mismatches;
    }
}
