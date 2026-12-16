using System.Collections.ObjectModel;
using System.Globalization;
using BlackLightProgrammer.App.Services;
using BlackLightProgrammer.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BlackLightProgrammer.App.ViewModels;

public sealed record PortOptionItem(DevicePortInfo Port)
{
    public string TransportTag => Port.Kind switch
    {
        TransportKind.SerialCom => AppStrings.Get("Str_TransportSerialCom"),
        TransportKind.FeigNfc => AppStrings.Get("Str_TransportFeigNfc"),
        TransportKind.DaliBus => AppStrings.Get("Str_TransportDaliBus"),
        _ => Port.Kind.ToString()
    };

    public string BoundBadge => string.IsNullOrWhiteSpace(Port.SuggestedBrandId)
        ? string.Empty
        : AppStrings.Format("Str_PortBoundBadgeFormat", Port.SuggestedBrandId);

    public string DisplayText => string.IsNullOrWhiteSpace(BoundBadge)
        ? $"[{TransportTag}] {Port.DisplayName}"
        : $"[{TransportTag}] {Port.DisplayName} {BoundBadge}";

    public override string ToString() => DisplayText;
}

public sealed partial class DeviceBarViewModel : ObservableObject
{
    [ObservableProperty]
    private string? _selectedBrandId;

    [ObservableProperty]
    private PortOptionItem? _selectedPort;

    [ObservableProperty]
    private bool _isConnected;

    [ObservableProperty]
    private string? _connectedPortId;

    [ObservableProperty]
    private TransportKind? _connectedTransport;

    [ObservableProperty]
    private bool _dryRunEnabled;

    [ObservableProperty]
    private string _daliShortAddressText = string.Empty;

    [ObservableProperty]
    private string _channelIndexText = string.Empty;

    [ObservableProperty]
    private AdapterCapabilities? _activeCapabilities;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private bool _isAdvancedBarOpen;

    public ObservableCollection<string> Brands { get; } = new();

    public ObservableCollection<PortOptionItem> Ports { get; } = new();

    public bool HasPorts => Ports.Count > 0;

    public bool CanSelectBrand => !IsBusy && Brands.Count > 0;

    public bool CanEditConnectionSettings => !IsBusy && !IsConnected;

    public bool CanConnect => !IsBusy && (IsConnected || SelectedPort is not null);

    public bool CanBindPort => !IsBusy && SelectedPort is not null && !string.IsNullOrWhiteSpace(SelectedBrandId);

    public bool CanUnbindPort => !IsBusy && SelectedPort is not null && !string.IsNullOrWhiteSpace(SelectedPort.Port.SuggestedBrandId);

    public bool CanImportVendorFile => !IsBusy && (ActiveCapabilities?.SupportsVendorFileImport ?? false);

    public bool CanExportVendorFile => !IsBusy && (ActiveCapabilities?.SupportsVendorFileExport ?? false);

    public bool SupportsSerialCom => ActiveCapabilities?.Transports.Contains(TransportKind.SerialCom) ?? false;

    public bool SupportsFeigNfc => ActiveCapabilities?.Transports.Contains(TransportKind.FeigNfc) ?? false;

    public bool SupportsDaliBus => ActiveCapabilities?.Transports.Contains(TransportKind.DaliBus) ?? false;

    public bool SupportsReadbackVerify => ActiveCapabilities?.SupportsReadbackVerify ?? false;

    public bool SupportsProgrammerMemory => ActiveCapabilities?.SupportsProgrammerMemory ?? false;

    public bool SupportsVendorIo =>
        (ActiveCapabilities?.SupportsVendorFileImport ?? false) ||
        (ActiveCapabilities?.SupportsVendorFileExport ?? false);

    public bool ShowDaliTargeting =>
        SelectedPort?.Port.Kind == TransportKind.DaliBus || SupportsDaliBus;

    public string ConnectionStatusText => IsConnected
        ? (DryRunEnabled
            ? AppStrings.Get("Str_StatusConnectedDryRun")
            : AppStrings.Get("Str_StatusConnected"))
        : AppStrings.Get("Str_StatusDisconnected");

    public string ConnectButtonText => IsConnected
        ? AppStrings.Get("Str_Disconnect")
        : AppStrings.Get("Str_Connect");

    partial void OnSelectedBrandIdChanged(string? value)
    {
        OnPropertyChanged(nameof(CanBindPort));
    }

    partial void OnSelectedPortChanged(PortOptionItem? value)
    {
        OnPropertyChanged(nameof(CanConnect));
        OnPropertyChanged(nameof(CanBindPort));
        OnPropertyChanged(nameof(CanUnbindPort));
        OnPropertyChanged(nameof(ShowDaliTargeting));
    }

    partial void OnIsConnectedChanged(bool value)
    {
        OnPropertyChanged(nameof(CanConnect));
        OnPropertyChanged(nameof(CanEditConnectionSettings));
        OnPropertyChanged(nameof(ConnectionStatusText));
        OnPropertyChanged(nameof(ConnectButtonText));
    }

    partial void OnDryRunEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(ConnectionStatusText));
    }

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanSelectBrand));
        OnPropertyChanged(nameof(CanEditConnectionSettings));
        OnPropertyChanged(nameof(CanConnect));
        OnPropertyChanged(nameof(CanBindPort));
        OnPropertyChanged(nameof(CanUnbindPort));
        OnPropertyChanged(nameof(CanImportVendorFile));
        OnPropertyChanged(nameof(CanExportVendorFile));
    }

    partial void OnActiveCapabilitiesChanged(AdapterCapabilities? value)
    {
        OnPropertyChanged(nameof(CanImportVendorFile));
        OnPropertyChanged(nameof(CanExportVendorFile));
        OnPropertyChanged(nameof(SupportsSerialCom));
        OnPropertyChanged(nameof(SupportsFeigNfc));
        OnPropertyChanged(nameof(SupportsDaliBus));
        OnPropertyChanged(nameof(SupportsReadbackVerify));
        OnPropertyChanged(nameof(SupportsProgrammerMemory));
        OnPropertyChanged(nameof(SupportsVendorIo));
        OnPropertyChanged(nameof(ShowDaliTargeting));
    }

    public void SetPorts(IReadOnlyList<DevicePortInfo> discoveredPorts, string? preferredPortId = null)
    {
        var previousSelectedId = SelectedPort?.Port.PortId;
        Ports.Clear();
        foreach (var port in discoveredPorts)
        {
            Ports.Add(new PortOptionItem(port));
        }

        OnPropertyChanged(nameof(HasPorts));

        PortOptionItem? match = null;
        if (!string.IsNullOrWhiteSpace(preferredPortId))
        {
            match = Ports.FirstOrDefault(p =>
                string.Equals(p.Port.PortId, preferredPortId, StringComparison.OrdinalIgnoreCase));
        }

        match ??= !string.IsNullOrWhiteSpace(previousSelectedId)
            ? Ports.FirstOrDefault(p =>
                string.Equals(p.Port.PortId, previousSelectedId, StringComparison.OrdinalIgnoreCase))
            : null;

        match ??= !string.IsNullOrWhiteSpace(SelectedBrandId)
            ? Ports.FirstOrDefault(p =>
                string.Equals(p.Port.SuggestedBrandId, SelectedBrandId, StringComparison.OrdinalIgnoreCase))
            : null;

        SelectedPort = match ?? Ports.FirstOrDefault();
    }

    public bool TryBuildTargetAddress(out TargetAddress? target, out string? errorMessage)
    {
        target = null;
        errorMessage = null;

        string? shortAddr = null;
        if (!string.IsNullOrWhiteSpace(DaliShortAddressText))
        {
            var trimmed = DaliShortAddressText.Trim();
            if (!int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedAddr) ||
                parsedAddr < 0 ||
                parsedAddr > 63)
            {
                errorMessage = AppStrings.Get("Str_StatusInvalidDaliAddress");
                return false;
            }

            shortAddr = parsedAddr.ToString(CultureInfo.InvariantCulture);
        }

        int? channelIndex = null;
        if (!string.IsNullOrWhiteSpace(ChannelIndexText))
        {
            var trimmedChannel = ChannelIndexText.Trim();
            if (!int.TryParse(trimmedChannel, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedChannel) ||
                parsedChannel < 0)
            {
                errorMessage = AppStrings.Get("Str_StatusInvalidChannelIndex");
                return false;
            }

            channelIndex = parsedChannel;
        }

        if (shortAddr is not null || channelIndex is not null)
        {
            target = new TargetAddress(shortAddr, channelIndex);
        }

        return true;
    }
}
