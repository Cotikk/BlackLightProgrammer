using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using BlackLightProgrammer.App.Services;
using BlackLightProgrammer.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BlackLightProgrammer.App.ViewModels;

public sealed partial class EditableCurvePoint : ObservableObject
{
    [ObservableProperty]
    private int _index;

    [ObservableProperty]
    private double _x;

    [ObservableProperty]
    private double _y;

    public EditableCurvePoint(int index, double x, double y)
    {
        _index = index;
        _x = x;
        _y = y;
    }
}

public sealed partial class ParameterItemViewModel : ObservableObject
{
    private readonly Action _onChanged;
    private bool _suppressCallbacks;
    private ParameterValue _baselineValue;

    [ObservableProperty]
    private double _numberValue;

    [ObservableProperty]
    private string _numberText = string.Empty;

    [ObservableProperty]
    private string _textValue = string.Empty;

    [ObservableProperty]
    private string? _selectedEnumOption;

    [ObservableProperty]
    private bool _boolValue;

    [ObservableProperty]
    private EditableCurvePoint? _selectedCurvePoint;

    [ObservableProperty]
    private bool _isModified;

    [ObservableProperty]
    private bool _hasNumericParseError;

    public ParameterItemViewModel(ParameterDescriptor descriptor, Action onChanged)
    {
        Descriptor = descriptor ?? throw new ArgumentNullException(nameof(descriptor));
        _onChanged = onChanged ?? throw new ArgumentNullException(nameof(onChanged));
        _baselineValue = descriptor.DefaultValue;

        CurvePoints.CollectionChanged += OnCurveCollectionChanged;
        ApplyValue(descriptor.DefaultValue, updateBaseline: true);
    }

    public ParameterDescriptor Descriptor { get; }

    public string Key => Descriptor.Key;

    public string Label => Descriptor.Label;

    public string Group => Descriptor.Group;

    public ParameterKind Kind => Descriptor.Kind;

    public string Unit => Descriptor.Unit ?? string.Empty;

    public bool HasUnit => !string.IsNullOrWhiteSpace(Descriptor.Unit);

    public bool IsReadOnly => Descriptor.ReadOnly || Descriptor.Kind == ParameterKind.ReadOnly;

    public bool IsNumericOutOfRange =>
        !HasNumericParseError &&
        Descriptor.Kind == ParameterKind.Numeric &&
        double.IsFinite(NumberValue) &&
        ((Descriptor.Min.HasValue && NumberValue < Descriptor.Min.Value - 1e-9) ||
         (Descriptor.Max.HasValue && NumberValue > Descriptor.Max.Value + 1e-9));

    public IReadOnlyList<string> EnumOptions => Descriptor.EnumOptions ?? Array.Empty<string>();

    public bool HasNumericRange =>
        Descriptor.Kind == ParameterKind.Numeric &&
        Descriptor.Min.HasValue &&
        Descriptor.Max.HasValue &&
        double.IsFinite(Descriptor.Min.Value) &&
        double.IsFinite(Descriptor.Max.Value) &&
        Descriptor.Max.Value > Descriptor.Min.Value;

    public double SliderMin => Descriptor.Min ?? 0;

    public double SliderMax => Descriptor.Max ?? 100;

    public double SliderTickFrequency => Descriptor.Step is > 0 ? Descriptor.Step.Value : 1;

    public bool IsSnapToTickEnabled => Descriptor.Step is > 0;

    public string RangeHint
    {
        get
        {
            if (!Descriptor.Min.HasValue || !Descriptor.Max.HasValue)
            {
                return string.Empty;
            }

            var minStr = Descriptor.Min.Value.ToString("G", CultureInfo.InvariantCulture);
            var maxStr = Descriptor.Max.Value.ToString("G", CultureInfo.InvariantCulture);
            if (Descriptor.Step is > 0)
            {
                var stepStr = Descriptor.Step.Value.ToString("G", CultureInfo.InvariantCulture);
                return AppStrings.Format("Str_RangeStepHintFormat", minStr, maxStr, stepStr);
            }

            return AppStrings.Format("Str_RangeHintFormat", minStr, maxStr);
        }
    }

    public ObservableCollection<EditableCurvePoint> CurvePoints { get; } = new();

    public string CurvePointCountText => AppStrings.Format("Str_CurvePointCountFormat", CurvePoints.Count);

    public bool CanEditCurve => !IsReadOnly;

    public bool CanRemoveCurvePoint => !IsReadOnly && CurvePoints.Count > 1;

    public void ApplyValue(ParameterValue value, bool updateBaseline)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (updateBaseline)
        {
            _baselineValue = value;
        }

        _suppressCallbacks = true;
        try
        {
            HasNumericParseError = false;
            switch (Descriptor.Kind)
            {
                case ParameterKind.Numeric:
                    var num = value.NumberValue ?? Descriptor.DefaultValue.NumberValue ?? 0;
                    NumberValue = num;
                    NumberText = num.ToString("G", CultureInfo.InvariantCulture);
                    TextValue = HasUnit ? $"{NumberText} {Unit}" : NumberText;
                    break;

                case ParameterKind.Enum:
                    var enumOption = value.StringValue ?? Descriptor.DefaultValue.StringValue ?? EnumOptions.FirstOrDefault();
                    SelectedEnumOption = enumOption;
                    TextValue = enumOption ?? string.Empty;
                    break;

                case ParameterKind.Boolean:
                    var boolVal = value.BoolValue ?? Descriptor.DefaultValue.BoolValue ?? false;
                    BoolValue = boolVal;
                    TextValue = boolVal.ToString();
                    break;

                case ParameterKind.Curve:
                    ReplaceCurvePoints(value.CurvePoints ?? Descriptor.DefaultValue.CurvePoints ?? Array.Empty<CurvePoint>());
                    break;

                case ParameterKind.Text:
                case ParameterKind.ReadOnly:
                    TextValue = value.StringValue ?? Descriptor.DefaultValue.StringValue ?? string.Empty;
                    break;
            }
        }
        finally
        {
            _suppressCallbacks = false;
        }

        RefreshModifiedState();
        OnPropertyChanged(nameof(IsNumericOutOfRange));
    }

    public void SetBaseline(ParameterValue baseline)
    {
        _baselineValue = baseline ?? throw new ArgumentNullException(nameof(baseline));
        RefreshModifiedState();
        OnPropertyChanged(nameof(IsNumericOutOfRange));
    }

    public ParameterValue ToParameterValue()
    {
        return Descriptor.Kind switch
        {
            ParameterKind.Numeric => HasNumericParseError
                ? ParameterValue.FromNumber(double.NaN)
                : ParameterValue.FromNumber(NumberValue),
            ParameterKind.Enum => ParameterValue.FromEnum(SelectedEnumOption ?? string.Empty),
            ParameterKind.Boolean => ParameterValue.FromBool(BoolValue),
            ParameterKind.Curve => ParameterValue.FromCurve(
                CurvePoints.Select(p => new CurvePoint(p.X, p.Y)).ToArray()),
            ParameterKind.Text => ParameterValue.FromString(TextValue),
            ParameterKind.ReadOnly => ParameterValue.FromReadOnly(TextValue),
            _ => Descriptor.DefaultValue
        };
    }

    public void UpdateCurvePointFromGraph(int index, double newX, double newY)
    {
        if (IsReadOnly || index < 0 || index >= CurvePoints.Count)
        {
            return;
        }

        var clampedY = ClampToDescriptorY(newY);
        var roundedX = Math.Round(newX, 2);
        var roundedY = Descriptor.Step is > 0
            ? Math.Round(clampedY / Descriptor.Step.Value) * Descriptor.Step.Value
            : Math.Round(clampedY, 2);
        roundedY = ClampToDescriptorY(roundedY);

        var point = CurvePoints[index];
        point.X = roundedX;
        point.Y = roundedY;
    }

    [RelayCommand(CanExecute = nameof(CanEditCurve))]
    private void AddCurvePoint()
    {
        if (IsReadOnly)
        {
            return;
        }

        var nextX = CurvePoints.Count == 0 ? 0 : Math.Round(CurvePoints[^1].X + 1, 2);
        var nextY = CurvePoints.Count == 0
            ? ClampToDescriptorY(50)
            : CurvePoints[^1].Y;

        var pt = new EditableCurvePoint(CurvePoints.Count, nextX, nextY);
        HookCurvePoint(pt);
        CurvePoints.Add(pt);
        SelectedCurvePoint = pt;
        NotifyCurveUpdated();
    }

    [RelayCommand(CanExecute = nameof(CanRemoveCurvePoint))]
    private void RemoveCurvePoint()
    {
        if (!CanRemoveCurvePoint)
        {
            return;
        }

        var target = SelectedCurvePoint ?? CurvePoints[^1];
        UnhookCurvePoint(target);
        CurvePoints.Remove(target);
        ReindexCurvePoints();
        SelectedCurvePoint = CurvePoints.LastOrDefault();
        NotifyCurveUpdated();
    }

    [RelayCommand(CanExecute = nameof(CanEditCurve))]
    private void SortCurvePoints()
    {
        if (IsReadOnly || CurvePoints.Count <= 1)
        {
            return;
        }

        var sorted = CurvePoints
            .OrderBy(p => p.X)
            .Select((p, idx) => new CurvePoint(p.X, p.Y))
            .ToArray();

        _suppressCallbacks = true;
        try
        {
            ReplaceCurvePoints(sorted);
        }
        finally
        {
            _suppressCallbacks = false;
        }

        NotifyCurveUpdated();
    }

    partial void OnNumberValueChanged(double value)
    {
        if (_suppressCallbacks)
        {
            return;
        }

        var formatted = value.ToString("G", CultureInfo.InvariantCulture);
        if (!string.Equals(NumberText, formatted, StringComparison.Ordinal))
        {
            _suppressCallbacks = true;
            try
            {
                NumberText = formatted;
                HasNumericParseError = false;
            }
            finally
            {
                _suppressCallbacks = false;
            }
        }

        OnPropertyChanged(nameof(IsNumericOutOfRange));
        NotifyValueEdited();
    }

    partial void OnNumberTextChanged(string value)
    {
        if (_suppressCallbacks)
        {
            return;
        }

        if (TryParseNumber(value, out var parsed) && double.IsFinite(parsed))
        {
            HasNumericParseError = false;
            _suppressCallbacks = true;
            try
            {
                NumberValue = parsed;
            }
            finally
            {
                _suppressCallbacks = false;
            }
        }
        else
        {
            HasNumericParseError = true;
        }

        OnPropertyChanged(nameof(IsNumericOutOfRange));
        NotifyValueEdited();
    }

    partial void OnTextValueChanged(string value)
    {
        if (!_suppressCallbacks)
        {
            NotifyValueEdited();
        }
    }

    partial void OnSelectedEnumOptionChanged(string? value)
    {
        if (!_suppressCallbacks)
        {
            NotifyValueEdited();
        }
    }

    partial void OnBoolValueChanged(bool value)
    {
        if (!_suppressCallbacks)
        {
            NotifyValueEdited();
        }
    }

    private void ReplaceCurvePoints(IReadOnlyList<CurvePoint> points)
    {
        foreach (var existing in CurvePoints)
        {
            UnhookCurvePoint(existing);
        }

        CurvePoints.Clear();
        for (var i = 0; i < points.Count; i++)
        {
            var pt = new EditableCurvePoint(i, points[i].X, points[i].Y);
            HookCurvePoint(pt);
            CurvePoints.Add(pt);
        }

        SelectedCurvePoint = CurvePoints.FirstOrDefault();
        OnPropertyChanged(nameof(CurvePointCountText));
        OnPropertyChanged(nameof(CanRemoveCurvePoint));
        RemoveCurvePointCommand.NotifyCanExecuteChanged();
    }

    private void HookCurvePoint(EditableCurvePoint point) =>
        point.PropertyChanged += OnCurvePointPropertyChanged;

    private void UnhookCurvePoint(EditableCurvePoint point) =>
        point.PropertyChanged -= OnCurvePointPropertyChanged;

    private void OnCurvePointPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_suppressCallbacks && e.PropertyName is nameof(EditableCurvePoint.X) or nameof(EditableCurvePoint.Y))
        {
            NotifyValueEdited();
        }
    }

    private void OnCurveCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(CurvePointCountText));
        OnPropertyChanged(nameof(CanRemoveCurvePoint));
        RemoveCurvePointCommand.NotifyCanExecuteChanged();
    }

    private void ReindexCurvePoints()
    {
        for (var i = 0; i < CurvePoints.Count; i++)
        {
            CurvePoints[i].Index = i;
        }
    }

    private void NotifyCurveUpdated()
    {
        OnPropertyChanged(nameof(CurvePointCountText));
        OnPropertyChanged(nameof(CanRemoveCurvePoint));
        RemoveCurvePointCommand.NotifyCanExecuteChanged();
        NotifyValueEdited();
    }

    private void NotifyValueEdited()
    {
        RefreshModifiedState();
        _onChanged();
    }

    private void RefreshModifiedState()
    {
        IsModified = !IsReadOnly && !ToParameterValue().ValueEquals(_baselineValue);
    }

    private double ClampToDescriptorY(double value)
    {
        var clamped = value;
        if (Descriptor.Min.HasValue && clamped < Descriptor.Min.Value)
        {
            clamped = Descriptor.Min.Value;
        }

        if (Descriptor.Max.HasValue && clamped > Descriptor.Max.Value)
        {
            clamped = Descriptor.Max.Value;
        }

        return clamped;
    }

    private static bool TryParseNumber(string? text, out double value)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            value = double.NaN;
            return false;
        }

        var trimmed = text.Trim();
        return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
               double.TryParse(trimmed, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
    }
}

public sealed class ParameterGroupViewModel
{
    private static readonly HashSet<string> RedundantOutputReadOnlyKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "output_current_min_ma",
        "output_current_max_ma",
        "output_voltage_min_v",
        "output_voltage_max_v",
        "rated_power_w"
    };

    public ParameterGroupViewModel(string groupName, IReadOnlyList<ParameterItemViewModel> parameters)
    {
        GroupName = groupName;
        Parameters = new ObservableCollection<ParameterItemViewModel>(parameters);
        VisibleParameters = string.Equals(groupName, "Output", StringComparison.OrdinalIgnoreCase)
            ? parameters.Where(p => !(p.IsReadOnly && RedundantOutputReadOnlyKeys.Contains(p.Key))).ToArray()
            : parameters.ToArray();
    }

    public string GroupName { get; }

    public ObservableCollection<ParameterItemViewModel> Parameters { get; }

    public IReadOnlyList<ParameterItemViewModel> VisibleParameters { get; }
}

public sealed partial class ParameterEditorViewModel : ObservableObject
{
    [ObservableProperty]
    private DriverSchema? _schema;

    [ObservableProperty]
    private DriverSnapshot? _liveReadBaseline;

    [ObservableProperty]
    private ParameterGroupViewModel? _selectedGroup;

    [ObservableProperty]
    private string _baselineBannerText = string.Empty;

    [ObservableProperty]
    private int _modifiedCount;

    public ObservableCollection<ParameterGroupViewModel> Groups { get; } = new();

    public IEnumerable<ParameterItemViewModel> Parameters => EnumerateItems();

    public bool HasSchema => Schema is not null;

    public bool HasModifications => ModifiedCount > 0;

    public string ModifiedSummaryText => AppStrings.Format("Str_ModifiedCountFormat", ModifiedCount);

    public string ModelSummaryText => BuildModelSummaryText();

    public bool HasModelSummary => !string.IsNullOrWhiteSpace(ModelSummaryText);

    public IReadOnlyList<(string Key, string Value)> GetModelDetailsSummary()
    {
        var details = new List<(string, string)>();
        if (Schema is null)
        {
            return details;
        }

        details.Add((AppStrings.Get("Str_ModelDetailsBrand"), Schema.BrandId));
        details.Add((AppStrings.Get("Str_ModelDetailsModelId"), Schema.ModelId));
        details.Add((AppStrings.Get("Str_ModelDetailsModelName"), Schema.ModelName));
        details.Add((AppStrings.Get("Str_ModelDetailsTransports"), string.Join(", ", Schema.SupportedTransports)));
        details.Add((AppStrings.Get("Str_ModelDetailsParamCount"), Schema.Parameters.Count.ToString(CultureInfo.InvariantCulture)));

        if (!string.IsNullOrWhiteSpace(LiveReadBaseline?.ReportedHardwareModelId))
        {
            details.Add((AppStrings.Get("Str_ModelDetailsHardwareId"), LiveReadBaseline.ReportedHardwareModelId));
        }

        foreach (var item in EnumerateItems().Where(i => i.IsReadOnly))
        {
            var valText = string.IsNullOrWhiteSpace(item.TextValue) ? item.NumberText : item.TextValue;
            if (!string.IsNullOrWhiteSpace(valText))
            {
                details.Add((item.Label, valText));
            }
        }

        return details;
    }

    partial void OnSchemaChanged(DriverSchema? value)
    {
        OnPropertyChanged(nameof(HasSchema));
        OnPropertyChanged(nameof(ModelSummaryText));
        OnPropertyChanged(nameof(HasModelSummary));
    }

    partial void OnModifiedCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasModifications));
        OnPropertyChanged(nameof(ModifiedSummaryText));
    }

    public void LoadSchema(DriverSchema schema)
    {
        ArgumentNullException.ThrowIfNull(schema);

        var previousGroupName = SelectedGroup?.GroupName;

        Schema = schema;
        LiveReadBaseline = null;
        BaselineBannerText = AppStrings.Get("Str_BaselineDefaults");
        Groups.Clear();

        var orderedGroups = new List<string>();
        var groupedItems = new Dictionary<string, List<ParameterItemViewModel>>(StringComparer.Ordinal);

        foreach (var descriptor in schema.Parameters)
        {
            var groupName = string.IsNullOrWhiteSpace(descriptor.Group)
                ? AppStrings.Get("Str_ParametersHeader")
                : descriptor.Group;

            if (!groupedItems.TryGetValue(groupName, out var list))
            {
                list = new List<ParameterItemViewModel>();
                groupedItems[groupName] = list;
                orderedGroups.Add(groupName);
            }

            list.Add(new ParameterItemViewModel(descriptor, RecalculateModifiedCount));
        }

        foreach (var groupName in orderedGroups)
        {
            Groups.Add(new ParameterGroupViewModel(groupName, groupedItems[groupName]));
        }

        SelectedGroup = (!string.IsNullOrWhiteSpace(previousGroupName)
            ? Groups.FirstOrDefault(g => string.Equals(g.GroupName, previousGroupName, StringComparison.Ordinal))
            : null) ?? Groups.FirstOrDefault();

        OnPropertyChanged(nameof(ModelSummaryText));
        OnPropertyChanged(nameof(HasModelSummary));
        RecalculateModifiedCount();
    }

    public void ApplySnapshot(DriverSnapshot snapshot, bool setAsLiveBaseline, string baselineDescription)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        LiveReadBaseline = setAsLiveBaseline ? snapshot : null;
        BaselineBannerText = baselineDescription;

        foreach (var item in EnumerateItems())
        {
            if (snapshot.Values.TryGetValue(item.Key, out var value))
            {
                item.ApplyValue(value, updateBaseline: setAsLiveBaseline);
            }
            else if (setAsLiveBaseline)
            {
                item.SetBaseline(item.Descriptor.DefaultValue);
            }
        }

        OnPropertyChanged(nameof(ModelSummaryText));
        OnPropertyChanged(nameof(HasModelSummary));
        RecalculateModifiedCount();
    }

    public void ResetToDefaults()
    {
        if (Schema is null)
        {
            return;
        }

        LiveReadBaseline = null;
        BaselineBannerText = AppStrings.Get("Str_BaselineDefaults");

        foreach (var item in EnumerateItems())
        {
            item.ApplyValue(item.Descriptor.DefaultValue, updateBaseline: true);
        }

        OnPropertyChanged(nameof(ModelSummaryText));
        OnPropertyChanged(nameof(HasModelSummary));
        RecalculateModifiedCount();
    }

    public DriverSnapshot BuildProposedSnapshot()
    {
        if (Schema is null)
        {
            throw new InvalidOperationException("No driver schema is loaded.");
        }

        var values = new Dictionary<string, ParameterValue>(StringComparer.Ordinal);
        foreach (var item in EnumerateItems())
        {
            values[item.Key] = item.ToParameterValue();
        }

        return new DriverSnapshot(
            BrandId: Schema.BrandId,
            ModelId: Schema.ModelId,
            ReportedHardwareModelId: LiveReadBaseline?.ReportedHardwareModelId,
            Values: values,
            IsFromLiveRead: false);
    }

    public IReadOnlyList<string> GetInvalidParameterLabels()
    {
        var invalid = new List<string>();
        foreach (var item in EnumerateItems())
        {
            if (item.HasNumericParseError ||
                (item.Kind == ParameterKind.Numeric && !double.IsFinite(item.NumberValue)) ||
                (item.Kind == ParameterKind.Curve && item.CurvePoints.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y))))
            {
                invalid.Add($"{item.Label} ({item.Key})");
            }
        }

        return invalid;
    }

    public void Clear()
    {
        Schema = null;
        LiveReadBaseline = null;
        SelectedGroup = null;
        Groups.Clear();
        BaselineBannerText = string.Empty;
        ModifiedCount = 0;
        OnPropertyChanged(nameof(ModelSummaryText));
        OnPropertyChanged(nameof(HasModelSummary));
    }

    private string BuildModelSummaryText()
    {
        if (Schema is null)
        {
            return string.Empty;
        }

        var parts = new List<string>(3);
        var itemsByKey = EnumerateItems()
            .GroupBy(i => i.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        if (itemsByKey.TryGetValue("rated_power_w", out var powerItem) &&
            double.IsFinite(powerItem.NumberValue) &&
            powerItem.NumberValue > 0)
        {
            parts.Add($"{powerItem.NumberValue.ToString("G", CultureInfo.InvariantCulture)} W");
        }

        if (itemsByKey.TryGetValue("output_current_ma", out var currentItem) &&
            currentItem.Descriptor.Min is double iMin &&
            currentItem.Descriptor.Max is double iMax &&
            double.IsFinite(iMin) &&
            double.IsFinite(iMax))
        {
            parts.Add($"{iMin.ToString("G", CultureInfo.InvariantCulture)}–{iMax.ToString("G", CultureInfo.InvariantCulture)} mA");
        }

        if (itemsByKey.TryGetValue("output_voltage_v", out var voltageItem) &&
            voltageItem.Descriptor.Min is double vMin &&
            voltageItem.Descriptor.Max is double vMax &&
            double.IsFinite(vMin) &&
            double.IsFinite(vMax))
        {
            parts.Add($"{vMin.ToString("G", CultureInfo.InvariantCulture)}–{vMax.ToString("G", CultureInfo.InvariantCulture)} V");
        }

        return string.Join("  •  ", parts);
    }

    private IEnumerable<ParameterItemViewModel> EnumerateItems() =>
        Groups.SelectMany(g => g.Parameters);

    private void RecalculateModifiedCount()
    {
        ModifiedCount = EnumerateItems().Count(i => i.IsModified);
    }
}
