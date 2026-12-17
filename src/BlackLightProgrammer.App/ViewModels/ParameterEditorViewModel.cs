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

    [ObservableProperty]
    private bool _isLockedByDependency;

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

    public string Label => LocalizationService.TranslateParameterLabel(Descriptor.Key, Descriptor.Label);

    public string Group => Descriptor.Group;

    public ParameterKind Kind => Descriptor.Kind;

    public string Unit => Descriptor.Unit ?? string.Empty;

    public bool HasUnit => !string.IsNullOrWhiteSpace(Descriptor.Unit);

    public bool IsReadOnly => Descriptor.ReadOnly || Descriptor.Kind == ParameterKind.ReadOnly;

    public bool IsEditable => !IsReadOnly && !IsLockedByDependency;

    public bool IsEffectivelyReadOnly => IsReadOnly || IsLockedByDependency;

    partial void OnIsLockedByDependencyChanged(bool value)
    {
        OnPropertyChanged(nameof(IsEditable));
        OnPropertyChanged(nameof(IsEffectivelyReadOnly));
    }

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

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(RangeHint));
        OnPropertyChanged(nameof(CurvePointCountText));
    }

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

    public void UpdateReadOnlyPreviewCurve(IReadOnlyList<CurvePoint> points)
    {
        ArgumentNullException.ThrowIfNull(points);

        if (Descriptor.Kind != ParameterKind.Curve || !IsReadOnly)
        {
            return;
        }

        _suppressCallbacks = true;
        try
        {
            ReplaceCurvePoints(points);
        }
        finally
        {
            _suppressCallbacks = false;
        }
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

public sealed partial class OutputOperatingWindowViewModel : ObservableObject
{
    private readonly ParameterItemViewModel _currentItem;
    private readonly ParameterItemViewModel _voltageItem;
    private readonly ParameterItemViewModel? _currentMinItem;
    private readonly ParameterItemViewModel? _currentMaxItem;
    private readonly ParameterItemViewModel? _voltageMinItem;
    private readonly ParameterItemViewModel? _voltageMaxItem;
    private readonly ParameterItemViewModel? _ratedPowerItem;
    private readonly ParameterItemViewModel? _voltageEditableItem;

    public OutputOperatingWindowViewModel(
        ParameterItemViewModel currentItem,
        ParameterItemViewModel voltageItem,
        ParameterItemViewModel? currentMinItem,
        ParameterItemViewModel? currentMaxItem,
        ParameterItemViewModel? voltageMinItem,
        ParameterItemViewModel? voltageMaxItem,
        ParameterItemViewModel? ratedPowerItem,
        ParameterItemViewModel? voltageEditableItem)
    {
        _currentItem = currentItem ?? throw new ArgumentNullException(nameof(currentItem));
        _voltageItem = voltageItem ?? throw new ArgumentNullException(nameof(voltageItem));
        _currentMinItem = currentMinItem;
        _currentMaxItem = currentMaxItem;
        _voltageMinItem = voltageMinItem;
        _voltageMaxItem = voltageMaxItem;
        _ratedPowerItem = ratedPowerItem;
        _voltageEditableItem = voltageEditableItem;

        Hook(_currentItem);
        Hook(_voltageItem);
        Hook(_currentMinItem);
        Hook(_currentMaxItem);
        Hook(_voltageMinItem);
        Hook(_voltageMaxItem);
        Hook(_ratedPowerItem);
        Hook(_voltageEditableItem);

        Refresh();
    }

    public event EventHandler? WindowChanged;

    public double MinCurrentMa { get; private set; }
    public double MaxCurrentMa { get; private set; }
    public double CurrentMa { get; private set; }
    public double MinVoltageV { get; private set; }
    public double MaxVoltageV { get; private set; }
    public double VoltageV { get; private set; }
    public double RatedPowerW { get; private set; }
    public bool IsVoltageEditable { get; private set; }
    public double EffectiveMaxVoltageAtCurrentV { get; private set; }
    public double KneeCurrentMa { get; private set; }
    public double ActivePointVoltageV { get; private set; }
    public double ActivePowerW { get; private set; }
    public bool IsWithinWindow { get; private set; }

    public string CurrentSummaryText => double.IsFinite(CurrentMa)
        ? string.Create(CultureInfo.InvariantCulture, $"{CurrentMa:0.##} mA")
        : "—";

    public string MaxVoltageSummaryText => double.IsFinite(EffectiveMaxVoltageAtCurrentV)
        ? string.Create(CultureInfo.InvariantCulture, $"{EffectiveMaxVoltageAtCurrentV:0.#} V")
        : "—";

    public string PowerSummaryText => double.IsFinite(ActivePowerW)
        ? string.Create(CultureInfo.InvariantCulture, $"{ActivePowerW:0.#} W")
        : "—";

    public string RatedPowerLabelText => RatedPowerW > 0
        ? string.Create(CultureInfo.InvariantCulture, $"{RatedPowerW:0.#} W")
        : string.Empty;

    public string StatusBadgeText => IsWithinWindow
        ? AppStrings.Get("Str_OutputWindowInRange")
        : AppStrings.Get("Str_OutputWindowOutOfRange");

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(StatusBadgeText));
    }

    public void Refresh()
    {
        var iMin = ReadBound(_currentMinItem, _currentItem.Descriptor.Min, 0);
        var iMax = ReadBound(_currentMaxItem, _currentItem.Descriptor.Max, Math.Max(iMin, _currentItem.NumberValue));
        if (iMax < iMin)
        {
            (iMin, iMax) = (iMax, iMin);
        }

        var vMin = ReadBound(_voltageMinItem, _voltageItem.Descriptor.Min, 0);
        var vMax = ReadBound(_voltageMaxItem, _voltageItem.Descriptor.Max, Math.Max(vMin, _voltageItem.NumberValue));
        if (vMax < vMin)
        {
            (vMin, vMax) = (vMax, vMin);
        }

        MinCurrentMa = iMin;
        MaxCurrentMa = iMax;
        MinVoltageV = vMin;
        MaxVoltageV = vMax;

        CurrentMa = _currentItem.HasNumericParseError ? double.NaN : _currentItem.NumberValue;
        VoltageV = _voltageItem.HasNumericParseError ? double.NaN : _voltageItem.NumberValue;
        RatedPowerW = _ratedPowerItem is not null &&
                      !_ratedPowerItem.HasNumericParseError &&
                      double.IsFinite(_ratedPowerItem.NumberValue) &&
                      _ratedPowerItem.NumberValue > 0
            ? _ratedPowerItem.NumberValue
            : 0;
        IsVoltageEditable = _voltageEditableItem?.BoolValue ?? false;

        if (RatedPowerW > 0 && double.IsFinite(CurrentMa) && CurrentMa > 0)
        {
            EffectiveMaxVoltageAtCurrentV = Math.Clamp(RatedPowerW / (CurrentMa / 1000.0), MinVoltageV, MaxVoltageV);
        }
        else
        {
            EffectiveMaxVoltageAtCurrentV = MaxVoltageV;
        }

        if (RatedPowerW > 0 && MaxVoltageV > 0)
        {
            KneeCurrentMa = Math.Clamp((RatedPowerW / MaxVoltageV) * 1000.0, MinCurrentMa, MaxCurrentMa);
        }
        else
        {
            KneeCurrentMa = MaxCurrentMa;
        }

        if (IsVoltageEditable)
        {
            ActivePointVoltageV = VoltageV;
        }
        else if (RatedPowerW > 0 && double.IsFinite(CurrentMa) && CurrentMa > 0)
        {
            ActivePointVoltageV = EffectiveMaxVoltageAtCurrentV;
        }
        else
        {
            ActivePointVoltageV = VoltageV;
        }

        ActivePowerW = double.IsFinite(CurrentMa) && double.IsFinite(ActivePointVoltageV)
            ? Math.Max(0, (CurrentMa / 1000.0) * ActivePointVoltageV)
            : double.NaN;

        IsWithinWindow =
            !_currentItem.HasNumericParseError &&
            !(IsVoltageEditable && _voltageItem.HasNumericParseError) &&
            double.IsFinite(CurrentMa) &&
            double.IsFinite(ActivePointVoltageV) &&
            CurrentMa >= MinCurrentMa - 1e-6 &&
            CurrentMa <= MaxCurrentMa + 1e-6 &&
            ActivePointVoltageV >= MinVoltageV - 1e-6 &&
            ActivePointVoltageV <= MaxVoltageV + 1e-6 &&
            (RatedPowerW <= 0 || ActivePowerW <= RatedPowerW * 1.005 + 0.05);

        OnPropertyChanged(string.Empty);
        WindowChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Hook(ParameterItemViewModel? item)
    {
        if (item is not null)
        {
            item.PropertyChanged += OnWatchedItemPropertyChanged;
        }
    }

    private void OnWatchedItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ParameterItemViewModel.NumberValue) or
            nameof(ParameterItemViewModel.BoolValue) or
            nameof(ParameterItemViewModel.HasNumericParseError))
        {
            Refresh();
        }
    }

    private static double ReadBound(ParameterItemViewModel? item, double? descriptorBound, double fallback)
    {
        if (descriptorBound.HasValue && double.IsFinite(descriptorBound.Value))
        {
            return descriptorBound.Value;
        }

        if (item is not null && !item.HasNumericParseError && double.IsFinite(item.NumberValue))
        {
            return item.NumberValue;
        }

        return double.IsFinite(fallback) ? fallback : 0;
    }
}

public sealed partial class ParameterGroupViewModel : ObservableObject
{
    private const int MaxTimerStages = 8;

    private static readonly HashSet<string> RedundantOutputReadOnlyKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "output_current_min_ma",
        "output_current_max_ma",
        "output_voltage_min_v",
        "output_voltage_max_v",
        "rated_power_w"
    };

    private readonly Dictionary<string, ParameterItemViewModel> _itemsByKey;

    public ParameterGroupViewModel(string groupName, IReadOnlyList<ParameterItemViewModel> parameters)
    {
        GroupName = groupName;
        Parameters = new ObservableCollection<ParameterItemViewModel>(parameters);
        _itemsByKey = new Dictionary<string, ParameterItemViewModel>(parameters.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var item in parameters)
        {
            _itemsByKey.TryAdd(item.Key, item);
        }

        PrimaryCurveParameter = parameters.FirstOrDefault(p => p.Kind == ParameterKind.Curve);
        OutputOperatingWindow = TryCreateOutputOperatingWindow(groupName, _itemsByKey);

        VisibleParameters = parameters
            .Where(p => !(HasCurveChart && ReferenceEquals(p, PrimaryCurveParameter)))
            .Where(p => !(string.Equals(groupName, "Output", StringComparison.OrdinalIgnoreCase) &&
                          p.IsReadOnly &&
                          RedundantOutputReadOnlyKeys.Contains(p.Key)))
            .ToArray();

        HookDerivedPreviewSources();
        RefreshDerivedVisuals();
    }

    public string GroupName { get; }

    public string DisplayName => LocalizationService.TranslateGroupName(GroupName);

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(DisplayName));
        OutputOperatingWindow?.RefreshLocalization();
        foreach (var item in Parameters)
        {
            item.RefreshLocalization();
        }
    }

    public ObservableCollection<ParameterItemViewModel> Parameters { get; }

    public IReadOnlyList<ParameterItemViewModel> VisibleParameters { get; }

    public ParameterItemViewModel? PrimaryCurveParameter { get; }

    public OutputOperatingWindowViewModel? OutputOperatingWindow { get; }

    public bool HasOutputWindowChart => OutputOperatingWindow is not null;

    public bool HasCurveChart => !HasOutputWindowChart && PrimaryCurveParameter is not null;

    public bool HasSideChart => HasOutputWindowChart || HasCurveChart;

    public void RefreshDerivedVisuals()
    {
        UpdateDependencyLocks();
        OutputOperatingWindow?.Refresh();

        if (PrimaryCurveParameter is not { IsReadOnly: true })
        {
            return;
        }

        if (string.Equals(PrimaryCurveParameter.Key, "dimming_curve", StringComparison.OrdinalIgnoreCase))
        {
            PrimaryCurveParameter.UpdateReadOnlyPreviewCurve(BuildDimmingPreviewPoints());
        }
        else if (string.Equals(PrimaryCurveParameter.Key, "timer_schedule", StringComparison.OrdinalIgnoreCase))
        {
            PrimaryCurveParameter.UpdateReadOnlyPreviewCurve(BuildTimerPreviewPoints());
        }
    }

    private void UpdateDependencyLocks()
    {
        if (string.Equals(GroupName, "Output", StringComparison.OrdinalIgnoreCase) &&
            _itemsByKey.TryGetValue("output_voltage_v", out var voltageItem) &&
            _itemsByKey.TryGetValue("output_voltage_editable", out var editableItem))
        {
            voltageItem.IsLockedByDependency = !editableItem.BoolValue;
        }
    }

    private void HookDerivedPreviewSources()
    {
        if (string.Equals(GroupName, "Output", StringComparison.OrdinalIgnoreCase) &&
            _itemsByKey.ContainsKey("output_voltage_v") &&
            _itemsByKey.TryGetValue("output_voltage_editable", out var editableItem))
        {
            editableItem.PropertyChanged += OnDependencySourceChanged;
        }

        if (PrimaryCurveParameter is not { IsReadOnly: true })
        {
            return;
        }

        if (string.Equals(PrimaryCurveParameter.Key, "dimming_curve", StringComparison.OrdinalIgnoreCase))
        {
            HookScalar("dimming_start_voltage_v");
            HookScalar("dimming_start_level_pct");
            HookScalar("dimming_end_voltage_v");
            HookScalar("dimming_end_level_pct");
        }
        else if (string.Equals(PrimaryCurveParameter.Key, "timer_schedule", StringComparison.OrdinalIgnoreCase))
        {
            HookScalar("timer_segment_count");
            for (int i = 1; i <= MaxTimerStages; i++)
            {
                HookScalar($"timer_stage_{i}_level_pct");
                HookScalar($"timer_stage_{i}_hours");
            }
        }
    }

    private void HookScalar(string key)
    {
        if (_itemsByKey.TryGetValue(key, out var item))
        {
            item.PropertyChanged += OnDerivedPreviewSourceChanged;
        }
    }

    private void OnDerivedPreviewSourceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ParameterItemViewModel.NumberValue))
        {
            RefreshDerivedVisuals();
        }
    }

    private void OnDependencySourceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ParameterItemViewModel.BoolValue))
        {
            UpdateDependencyLocks();
        }
    }

    private IReadOnlyList<CurvePoint> BuildDimmingPreviewPoints()
    {
        var startV = ReadScalarOr("dimming_start_voltage_v", 0);
        var startLvl = ReadScalarOr("dimming_start_level_pct", 0);
        var endV = ReadScalarOr("dimming_end_voltage_v", 10);
        var endLvl = ReadScalarOr("dimming_end_level_pct", 100);

        if (endV < startV)
        {
            endV = startV;
        }

        if (Math.Abs(endV - startV) < 1e-6)
        {
            return [new CurvePoint(startV, startLvl)];
        }

        return
        [
            new CurvePoint(startV, startLvl),
            new CurvePoint(endV, endLvl)
        ];
    }

    private IReadOnlyList<CurvePoint> BuildTimerPreviewPoints()
    {
        var rawSegCount = ReadScalarOr("timer_segment_count", 0);
        int segmentCount = Math.Clamp((int)Math.Round(rawSegCount), 0, MaxTimerStages);
        if (segmentCount == 0)
        {
            return [new CurvePoint(0, 100)];
        }

        var points = new List<CurvePoint>(segmentCount);
        double cumulativeHours = 0;
        for (int i = 1; i <= segmentCount; i++)
        {
            double level = ReadScalarOr($"timer_stage_{i}_level_pct", 100);
            double holdHours = Math.Max(0, ReadScalarOr($"timer_stage_{i}_hours", 0));
            points.Add(new CurvePoint(cumulativeHours, level));
            cumulativeHours += holdHours;
        }

        return points;
    }

    private double ReadScalarOr(string key, double fallback)
    {
        if (_itemsByKey.TryGetValue(key, out var item) &&
            !item.HasNumericParseError &&
            double.IsFinite(item.NumberValue))
        {
            return item.NumberValue;
        }

        return fallback;
    }

    private static OutputOperatingWindowViewModel? TryCreateOutputOperatingWindow(
        string groupName,
        IReadOnlyDictionary<string, ParameterItemViewModel> itemsByKey)
    {
        if (!string.Equals(groupName, "Output", StringComparison.OrdinalIgnoreCase) ||
            !itemsByKey.TryGetValue("output_current_ma", out var currentItem) ||
            !itemsByKey.TryGetValue("output_voltage_v", out var voltageItem))
        {
            return null;
        }

        itemsByKey.TryGetValue("output_current_min_ma", out var currentMinItem);
        itemsByKey.TryGetValue("output_current_max_ma", out var currentMaxItem);
        itemsByKey.TryGetValue("output_voltage_min_v", out var voltageMinItem);
        itemsByKey.TryGetValue("output_voltage_max_v", out var voltageMaxItem);
        itemsByKey.TryGetValue("rated_power_w", out var ratedPowerItem);
        itemsByKey.TryGetValue("output_voltage_editable", out var voltageEditableItem);

        bool hasCurrentBounds = currentItem.HasNumericRange ||
                                (currentMaxItem is not null && double.IsFinite(currentMaxItem.NumberValue) && currentMaxItem.NumberValue > 0);
        bool hasVoltageBounds = voltageItem.HasNumericRange ||
                                (voltageMaxItem is not null && double.IsFinite(voltageMaxItem.NumberValue) && voltageMaxItem.NumberValue > 0);

        if (!hasCurrentBounds || !hasVoltageBounds)
        {
            return null;
        }

        return new OutputOperatingWindowViewModel(
            currentItem,
            voltageItem,
            currentMinItem,
            currentMaxItem,
            voltageMinItem,
            voltageMaxItem,
            ratedPowerItem,
            voltageEditableItem);
    }
}

public sealed partial class ParameterEditorViewModel : ObservableObject
{
    private string? _baselineResourceKey;
    private string? _baselineResourceArg;
    private string? _customBaselineText;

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
        SetBaselineResource("Str_BaselineDefaults");
        Groups.Clear();

        var orderedGroups = new List<string>();
        var groupedItems = new Dictionary<string, List<ParameterItemViewModel>>(StringComparer.Ordinal);

        foreach (var descriptor in schema.Parameters)
        {
            var groupName = string.IsNullOrWhiteSpace(descriptor.Group)
                ? "General"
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
        foreach (var group in Groups)
        {
            group.RefreshDerivedVisuals();
        }

        RecalculateModifiedCount();
    }

    public void ApplySnapshot(
        DriverSnapshot snapshot,
        bool setAsLiveBaseline,
        string baselineDescription,
        string? baselineResourceKey = null,
        string? baselineResourceArg = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        LiveReadBaseline = setAsLiveBaseline ? snapshot : null;
        if (!string.IsNullOrWhiteSpace(baselineResourceKey))
        {
            SetBaselineResource(baselineResourceKey, baselineResourceArg);
        }
        else
        {
            _baselineResourceKey = null;
            _baselineResourceArg = null;
            _customBaselineText = baselineDescription;
            BaselineBannerText = baselineDescription;
        }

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
        foreach (var group in Groups)
        {
            group.RefreshDerivedVisuals();
        }

        RecalculateModifiedCount();
    }

    public void ResetToDefaults()
    {
        if (Schema is null)
        {
            return;
        }

        LiveReadBaseline = null;
        SetBaselineResource("Str_BaselineDefaults");

        foreach (var item in EnumerateItems())
        {
            item.ApplyValue(item.Descriptor.DefaultValue, updateBaseline: true);
        }

        OnPropertyChanged(nameof(ModelSummaryText));
        OnPropertyChanged(nameof(HasModelSummary));
        foreach (var group in Groups)
        {
            group.RefreshDerivedVisuals();
        }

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
        _baselineResourceKey = null;
        _baselineResourceArg = null;
        _customBaselineText = null;
        BaselineBannerText = string.Empty;
        ModifiedCount = 0;
        OnPropertyChanged(nameof(ModelSummaryText));
        OnPropertyChanged(nameof(HasModelSummary));
    }

    public void RefreshLocalization()
    {
        if (!string.IsNullOrWhiteSpace(_baselineResourceKey))
        {
            BaselineBannerText = string.IsNullOrWhiteSpace(_baselineResourceArg)
                ? AppStrings.Get(_baselineResourceKey)
                : AppStrings.Format(_baselineResourceKey, _baselineResourceArg);
        }
        else if (_customBaselineText is not null)
        {
            BaselineBannerText = _customBaselineText;
        }

        OnPropertyChanged(nameof(ModifiedSummaryText));
        foreach (var group in Groups)
        {
            group.RefreshLocalization();
        }
    }

    private void SetBaselineResource(string resourceKey, string? formatArg = null)
    {
        _baselineResourceKey = resourceKey;
        _baselineResourceArg = formatArg;
        _customBaselineText = null;
        BaselineBannerText = string.IsNullOrWhiteSpace(formatArg)
            ? AppStrings.Get(resourceKey)
            : AppStrings.Format(resourceKey, formatArg);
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
