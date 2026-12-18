using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Data;
using BlackLightProgrammer.App.Services;
using BlackLightProgrammer.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BlackLightProgrammer.App.ViewModels;

public sealed record CaptureDirectionFilterOption(CaptureDirection? Direction, string DisplayText)
{
    public override string ToString() => DisplayText;
}

public sealed record CaptureEntryItem(
    DateTimeOffset TimestampUtc,
    CaptureDirection Direction,
    string DirectionLabel,
    string BrandId,
    string Transport,
    string Summary,
    string HexPayload)
{
    public string TimeDisplay => TimestampUtc.ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
}

public sealed partial class CaptureConsoleViewModel : ObservableObject
{
    private const int MaxEntries = 5000;
    private readonly Action<Action> _dispatchToUi;

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private bool _autoScroll = true;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private CaptureDirectionFilterOption? _selectedDirectionFilter;

    [ObservableProperty]
    private int _totalCount;

    [ObservableProperty]
    private int _errorCount;

    public CaptureConsoleViewModel(Action<Action>? dispatchToUi = null)
    {
        _dispatchToUi = dispatchToUi ?? DefaultDispatchToUi;

        FilteredEntries = CollectionViewSource.GetDefaultView(Entries);
        FilteredEntries.Filter = FilterEntry;

        DirectionFilters = new ObservableCollection<CaptureDirectionFilterOption>();
        RebuildDirectionFilters(null);
    }

    public void RefreshLocalization()
    {
        var currentDirection = SelectedDirectionFilter?.Direction;
        RebuildDirectionFilters(currentDirection);
        OnPropertyChanged(nameof(StatsText));
    }

    private void RebuildDirectionFilters(CaptureDirection? selectedDirection)
    {
        DirectionFilters.Clear();
        DirectionFilters.Add(new(null, AppStrings.Get("Str_CaptureAllDirections")));
        DirectionFilters.Add(new(CaptureDirection.Tx, AppStrings.Get("Str_CaptureDirTx")));
        DirectionFilters.Add(new(CaptureDirection.Rx, AppStrings.Get("Str_CaptureDirRx")));
        DirectionFilters.Add(new(CaptureDirection.Info, AppStrings.Get("Str_CaptureDirInfo")));
        DirectionFilters.Add(new(CaptureDirection.Error, AppStrings.Get("Str_CaptureDirError")));

        SelectedDirectionFilter = DirectionFilters.FirstOrDefault(f => f.Direction == selectedDirection)
            ?? DirectionFilters[0];
    }

    public ObservableCollection<CaptureEntryItem> Entries { get; } = new();

    public ICollectionView FilteredEntries { get; }

    public ObservableCollection<CaptureDirectionFilterOption> DirectionFilters { get; }

    public string StatsText => AppStrings.Format("Str_CaptureStatsFormat", TotalCount, ErrorCount);

    public bool HasEntries => TotalCount > 0;

    public bool HasErrors => ErrorCount > 0;

    public string TabBadgeText => ErrorCount > 0
        ? $"{TotalCount} ({ErrorCount}!)"
        : (TotalCount > 0 ? TotalCount.ToString(CultureInfo.InvariantCulture) : string.Empty);

    public event EventHandler? EntryAdded;

    partial void OnSearchTextChanged(string value) => FilteredEntries?.Refresh();

    partial void OnSelectedDirectionFilterChanged(CaptureDirectionFilterOption? value) => FilteredEntries?.Refresh();

    partial void OnTotalCountChanged(int value)
    {
        OnPropertyChanged(nameof(StatsText));
        OnPropertyChanged(nameof(HasEntries));
        OnPropertyChanged(nameof(TabBadgeText));
    }

    partial void OnErrorCountChanged(int value)
    {
        OnPropertyChanged(nameof(StatsText));
        OnPropertyChanged(nameof(HasErrors));
        OnPropertyChanged(nameof(TabBadgeText));
    }

    public void AppendFrame(CaptureFrameEntry frame)
    {
        ArgumentNullException.ThrowIfNull(frame);

        var item = new CaptureEntryItem(
            TimestampUtc: frame.TimestampUtc,
            Direction: frame.Direction,
            DirectionLabel: ResolveDirectionLabel(frame.Direction),
            BrandId: frame.BrandId,
            Transport: frame.Transport,
            Summary: frame.Summary,
            HexPayload: frame.HexPayload ?? string.Empty);

        _dispatchToUi(() => AddEntryOnUi(item));
    }

    public void AppendDiagnostic(string brandId, string message, bool isError = false)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        var direction = isError ? CaptureDirection.Error : CaptureDirection.Info;
        var item = new CaptureEntryItem(
            TimestampUtc: DateTimeOffset.UtcNow,
            Direction: direction,
            DirectionLabel: ResolveDirectionLabel(direction),
            BrandId: brandId,
            Transport: AppStrings.Get("Str_AdapterDiagTransport"),
            Summary: message.Trim(),
            HexPayload: string.Empty);

        _dispatchToUi(() => AddEntryOnUi(item));
    }

    [RelayCommand]
    public void Clear()
    {
        Entries.Clear();
        TotalCount = 0;
        ErrorCount = 0;
    }

    public int FilteredCount => FilteredEntries.OfType<CaptureEntryItem>().Count();

    public string BuildLogText() => BuildLogText(out _);

    public string BuildLogText(out int exportedCount)
    {
        exportedCount = 0;
        var sb = new StringBuilder();
        foreach (var obj in FilteredEntries)
        {
            if (obj is not CaptureEntryItem entry)
            {
                continue;
            }

            exportedCount++;
            sb.Append('[')
              .Append(entry.TimeDisplay)
              .Append("] [")
              .Append(entry.DirectionLabel)
              .Append("] [")
              .Append(entry.BrandId)
              .Append('/')
              .Append(entry.Transport)
              .Append("] ")
              .Append(entry.Summary);

            if (!string.IsNullOrWhiteSpace(entry.HexPayload))
            {
                sb.Append(" | HEX: ").Append(entry.HexPayload);
            }

            sb.AppendLine();
        }

        return sb.ToString();
    }

    private void AddEntryOnUi(CaptureEntryItem item)
    {
        if (Entries.Count >= MaxEntries)
        {
            var removed = Entries[0];
            Entries.RemoveAt(0);
            if (removed.Direction == CaptureDirection.Error && ErrorCount > 0)
            {
                ErrorCount--;
            }
        }

        Entries.Add(item);
        TotalCount = Entries.Count;
        if (item.Direction == CaptureDirection.Error)
        {
            ErrorCount++;
        }

        EntryAdded?.Invoke(this, EventArgs.Empty);
    }

    private bool FilterEntry(object obj)
    {
        if (obj is not CaptureEntryItem entry)
        {
            return false;
        }

        if (SelectedDirectionFilter?.Direction is CaptureDirection filterDir &&
            entry.Direction != filterDir)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            var query = SearchText.Trim();
            return entry.Summary.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                   entry.HexPayload.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                   entry.BrandId.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                   entry.Transport.Contains(query, StringComparison.OrdinalIgnoreCase);
        }

        return true;
    }

    private static string ResolveDirectionLabel(CaptureDirection direction) => direction switch
    {
        CaptureDirection.Tx => AppStrings.Get("Str_CaptureDirTx"),
        CaptureDirection.Rx => AppStrings.Get("Str_CaptureDirRx"),
        CaptureDirection.Error => AppStrings.Get("Str_CaptureDirError"),
        _ => AppStrings.Get("Str_CaptureDirInfo")
    };

    private static void DefaultDispatchToUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return;
        }

        _ = dispatcher.InvokeAsync(action);
    }
}
