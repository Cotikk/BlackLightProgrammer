using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using BlackLightProgrammer.App.Services;
using BlackLightProgrammer.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BlackLightProgrammer.App.ViewModels;

public sealed partial class CalibrationTrialRowViewModel : ObservableObject
{
    public CalibrationTrialRowViewModel(WattmeterCalibrationTrial trial)
    {
        Trial = trial ?? throw new ArgumentNullException(nameof(trial));
    }

    public WattmeterCalibrationTrial Trial { get; }

    public string TrialLabel => $"#{Trial.TrialNumber}";

    public string CurrentText => string.Create(CultureInfo.InvariantCulture, $"{Trial.CurrentMa:0.##} mA");

    public string MeasuredPowerText => string.Create(CultureInfo.InvariantCulture, $"{Trial.MeasuredPowerW:0.##} W");

    public string ErrorText
    {
        get
        {
            var err = Trial.MeasuredPowerW - Trial.TargetPowerW;
            var sign = err > 0.005 ? "+" : string.Empty;
            return string.Create(CultureInfo.InvariantCulture, $"{sign}{err:0.##} W");
        }
    }

    public bool UsedTwoPointInterpolation => Trial.UsedTwoPointInterpolation;

    public string MethodBadgeText => Trial.UsedTwoPointInterpolation
        ? AppStrings.Get("Str_CalibMethodTwoPoint")
        : AppStrings.Get("Str_CalibMethodOnePoint");

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(MethodBadgeText));
    }
}

public sealed partial class WattmeterCalibratorViewModel : ObservableObject
{
    private readonly ParameterEditorViewModel _parameterEditor;
    private readonly Func<bool> _canWriteDriver;
    private readonly Func<Task> _writeDriverAsync;
    private readonly Action<double?, double?> _openSaveProfileWithCalibration;
    private readonly List<WattmeterCalibrationTrial> _history = new();

    private ParameterItemViewModel? _watchedCurrentItem;
    private string? _boundModelKey;

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private string _measuredPowerText = string.Empty;

    [ObservableProperty]
    private string _targetPowerText = string.Empty;

    [ObservableProperty]
    private WattmeterCalibrationResult? _latestResult;

    public WattmeterCalibratorViewModel(
        ParameterEditorViewModel parameterEditor,
        Func<bool> canWriteDriver,
        Func<Task> writeDriverAsync,
        Action<double?, double?> openSaveProfileWithCalibration)
    {
        _parameterEditor = parameterEditor ?? throw new ArgumentNullException(nameof(parameterEditor));
        _canWriteDriver = canWriteDriver ?? throw new ArgumentNullException(nameof(canWriteDriver));
        _writeDriverAsync = writeDriverAsync ?? throw new ArgumentNullException(nameof(writeDriverAsync));
        _openSaveProfileWithCalibration = openSaveProfileWithCalibration ?? throw new ArgumentNullException(nameof(openSaveProfileWithCalibration));

        _parameterEditor.PropertyChanged += OnParameterEditorPropertyChanged;
        SyncBoundModel();
        AttachCurrentItem(_parameterEditor.OutputCurrentParameter);
        Recalculate();
    }

    public ObservableCollection<CalibrationTrialRowViewModel> Trials { get; } = new();

    public bool HasOutputCurrentParameter => _parameterEditor.OutputCurrentParameter is { IsEditable: true };

    public string CurrentMaDisplayText
    {
        get
        {
            var item = _parameterEditor.OutputCurrentParameter;
            if (item is null || item.HasNumericParseError || !double.IsFinite(item.NumberValue))
            {
                return "—";
            }

            var unit = string.IsNullOrWhiteSpace(item.Unit) ? "mA" : item.Unit.Trim();
            return string.Create(CultureInfo.InvariantCulture, $"{item.NumberValue:0.##} {unit}");
        }
    }

    public string RangeHintText
    {
        get
        {
            var item = _parameterEditor.OutputCurrentParameter;
            if (item is null)
            {
                return string.Empty;
            }

            var parts = new List<string>(2);
            if (!string.IsNullOrWhiteSpace(item.RangeHint))
            {
                parts.Add(item.RangeHint);
            }

            if (item.Descriptor.Step is double step && double.IsFinite(step) && step > 0 &&
                (item.RangeHint?.Contains("step", StringComparison.OrdinalIgnoreCase) != true) &&
                (item.RangeHint?.Contains("adım", StringComparison.OrdinalIgnoreCase) != true))
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"step {step:0.##}"));
            }

            return string.Join("  •  ", parts);
        }
    }

    public bool HasRecommendation => LatestResult is not null;

    public string RecommendedMaText => LatestResult is { } r
        ? string.Create(CultureInfo.InvariantCulture, $"{r.RecommendedCurrentMa:0.##} mA")
        : "—";

    public string DeltaText
    {
        get
        {
            if (LatestResult is not { } r)
            {
                return string.Empty;
            }

            var sign = r.DeltaMa > 0 ? "+" : string.Empty;
            return string.Create(CultureInfo.InvariantCulture, $"{sign}{r.DeltaMa:0.##} mA");
        }
    }

    public bool UsedTwoPointInterpolation => LatestResult?.UsedTwoPointInterpolation ?? false;

    public string MethodBadgeText => UsedTwoPointInterpolation
        ? AppStrings.Get("Str_CalibMethodTwoPoint")
        : AppStrings.Get("Str_CalibMethodOnePoint");

    public bool WasClamped => LatestResult?.WasClamped ?? false;

    public string ClampWarningText
    {
        get
        {
            if (LatestResult is not { WasClamped: true } r)
            {
                return string.Empty;
            }

            var rawText = r.RawCurrentMa.ToString("0.#", CultureInfo.InvariantCulture);
            var recText = r.RecommendedCurrentMa.ToString("0.##", CultureInfo.InvariantCulture);
            return r.ClampedToMin
                ? AppStrings.Format("Str_CalibClampMinFormat", rawText, recText)
                : AppStrings.Format("Str_CalibClampMaxFormat", rawText, recText);
        }
    }

    public bool IsTargetReached => LatestResult?.IsWithinTargetTolerance ?? false;

    public string TargetReachedText
    {
        get
        {
            if (LatestResult is not { IsWithinTargetTolerance: true } r)
            {
                return string.Empty;
            }

            var measuredText = r.MeasuredPowerW.ToString("0.##", CultureInfo.InvariantCulture);
            var targetText = r.TargetPowerW.ToString("0.##", CultureInfo.InvariantCulture);
            var sign = r.PowerErrorW > 0.005 ? "+" : string.Empty;
            var errText = string.Create(CultureInfo.InvariantCulture, $"{sign}{r.PowerErrorW:0.##}");
            return AppStrings.Format("Str_CalibTargetReachedFormat", measuredText, targetText, errText);
        }
    }

    public string FormulaText
    {
        get
        {
            if (LatestResult is not { } r)
            {
                return AppStrings.Get("Str_CalibFormulaHint");
            }

            var curText = r.CurrentMa.ToString("0.##", CultureInfo.InvariantCulture);
            var measText = r.MeasuredPowerW.ToString("0.##", CultureInfo.InvariantCulture);
            var tgtText = r.TargetPowerW.ToString("0.##", CultureInfo.InvariantCulture);
            var rawText = r.RawCurrentMa.ToString("0.#", CultureInfo.InvariantCulture);
            var recText = r.RecommendedCurrentMa.ToString("0.##", CultureInfo.InvariantCulture);

            if (r.UsedTwoPointInterpolation && r.SlopeWPerMa is double slope)
            {
                var slopeText = slope.ToString("0.####", CultureInfo.InvariantCulture);
                return AppStrings.Format("Str_CalibFormulaTwoPointFormat", slopeText, curText, tgtText, measText, rawText, recText);
            }

            return AppStrings.Format("Str_CalibFormulaOnePointFormat", curText, tgtText, measText, rawText, recText);
        }
    }

    public bool HasTrials => Trials.Count > 0;

    public double? ParsedTargetPowerW => TryParsePositivePower(TargetPowerText, out var v) ? v : null;

    public double? ParsedMeasuredPowerW => TryParsePositivePower(MeasuredPowerText, out var v) ? v : null;

    public bool CanApplyRecommended =>
        LatestResult is { } r &&
        _parameterEditor.OutputCurrentParameter is { IsEditable: true } &&
        !(r.IsWithinTargetTolerance && Math.Abs(r.DeltaMa) < 0.0001);

    public bool CanApplyAndWrite => CanApplyRecommended && _canWriteDriver();

    public bool CanTransferToSaveProfile =>
        _parameterEditor.HasSchema &&
        (ParsedTargetPowerW is > 0 || ParsedMeasuredPowerW is > 0);

    public void NotifyCanWriteChanged()
    {
        OnPropertyChanged(nameof(CanApplyAndWrite));
        OnPropertyChanged(nameof(CanTransferToSaveProfile));
        ApplyAndWriteCommand.NotifyCanExecuteChanged();
        TransferToSaveProfileCommand.NotifyCanExecuteChanged();
    }

    public void RefreshLocalization()
    {
        OnPropertyChanged(nameof(MethodBadgeText));
        OnPropertyChanged(nameof(ClampWarningText));
        OnPropertyChanged(nameof(TargetReachedText));
        OnPropertyChanged(nameof(FormulaText));
        foreach (var row in Trials)
        {
            row.RefreshLocalization();
        }
    }

    [RelayCommand]
    private void ToggleOpen()
    {
        if (!IsOpen && !HasOutputCurrentParameter)
        {
            return;
        }

        IsOpen = !IsOpen;
    }

    [RelayCommand(CanExecute = nameof(CanApplyRecommended))]
    private void ApplyRecommended()
    {
        if (LatestResult is not { } result ||
            _parameterEditor.OutputCurrentParameter is not { IsEditable: true } item)
        {
            return;
        }

        RecordTrialIfDistinct(result);
        item.NumberValue = result.RecommendedCurrentMa;
        MeasuredPowerText = string.Empty;
        Recalculate();
    }

    [RelayCommand(CanExecute = nameof(CanApplyAndWrite))]
    private async Task ApplyAndWriteAsync()
    {
        if (!CanApplyAndWrite)
        {
            return;
        }

        ApplyRecommended();
        await _writeDriverAsync();
    }

    [RelayCommand]
    private void ClearHistory()
    {
        _history.Clear();
        Trials.Clear();
        OnPropertyChanged(nameof(HasTrials));
        Recalculate();
    }

    [RelayCommand(CanExecute = nameof(CanTransferToSaveProfile))]
    private void TransferToSaveProfile()
    {
        if (LatestResult is { } result)
        {
            RecordTrialIfDistinct(result);
        }

        _openSaveProfileWithCalibration(ParsedTargetPowerW, ParsedMeasuredPowerW);
    }

    partial void OnMeasuredPowerTextChanged(string value) => Recalculate();

    partial void OnTargetPowerTextChanged(string value) => Recalculate();

    partial void OnLatestResultChanged(WattmeterCalibrationResult? value)
    {
        OnPropertyChanged(nameof(HasRecommendation));
        OnPropertyChanged(nameof(RecommendedMaText));
        OnPropertyChanged(nameof(DeltaText));
        OnPropertyChanged(nameof(UsedTwoPointInterpolation));
        OnPropertyChanged(nameof(MethodBadgeText));
        OnPropertyChanged(nameof(WasClamped));
        OnPropertyChanged(nameof(ClampWarningText));
        OnPropertyChanged(nameof(IsTargetReached));
        OnPropertyChanged(nameof(TargetReachedText));
        OnPropertyChanged(nameof(FormulaText));
        OnPropertyChanged(nameof(CanApplyRecommended));
        OnPropertyChanged(nameof(CanApplyAndWrite));
        ApplyRecommendedCommand.NotifyCanExecuteChanged();
        ApplyAndWriteCommand.NotifyCanExecuteChanged();
    }

    private void OnParameterEditorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ParameterEditorViewModel.Schema))
        {
            SyncBoundModel();
            Recalculate();
        }
        else if (e.PropertyName == nameof(ParameterEditorViewModel.OutputCurrentParameter))
        {
            AttachCurrentItem(_parameterEditor.OutputCurrentParameter);
            Recalculate();
        }
    }

    private void OnWatchedCurrentItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ParameterItemViewModel.NumberValue) or
            nameof(ParameterItemViewModel.HasNumericParseError) or
            nameof(ParameterItemViewModel.IsEditable))
        {
            OnPropertyChanged(nameof(HasOutputCurrentParameter));
            OnPropertyChanged(nameof(CurrentMaDisplayText));
            OnPropertyChanged(nameof(RangeHintText));
            if (!HasOutputCurrentParameter && IsOpen)
            {
                IsOpen = false;
            }

            Recalculate();
        }
    }

    private void SyncBoundModel()
    {
        var schema = _parameterEditor.Schema;
        var nextKey = schema is null ? null : $"{schema.BrandId}:{schema.ModelId}";
        if (!string.Equals(_boundModelKey, nextKey, StringComparison.OrdinalIgnoreCase))
        {
            _boundModelKey = nextKey;
            _history.Clear();
            Trials.Clear();
            OnPropertyChanged(nameof(HasTrials));
            MeasuredPowerText = string.Empty;
            TargetPowerText = string.Empty;
            if (schema is null)
            {
                IsOpen = false;
            }
        }
    }

    private void AttachCurrentItem(ParameterItemViewModel? item)
    {
        if (ReferenceEquals(_watchedCurrentItem, item))
        {
            return;
        }

        if (_watchedCurrentItem is not null)
        {
            _watchedCurrentItem.PropertyChanged -= OnWatchedCurrentItemPropertyChanged;
        }

        _watchedCurrentItem = item;
        if (_watchedCurrentItem is not null)
        {
            _watchedCurrentItem.PropertyChanged += OnWatchedCurrentItemPropertyChanged;
        }

        OnPropertyChanged(nameof(HasOutputCurrentParameter));
        OnPropertyChanged(nameof(CurrentMaDisplayText));
        OnPropertyChanged(nameof(RangeHintText));
        if (!HasOutputCurrentParameter && IsOpen)
        {
            IsOpen = false;
        }
    }

    private void RecordTrialIfDistinct(WattmeterCalibrationResult result)
    {
        if (_history.Count > 0)
        {
            var last = _history[^1];
            if (Math.Abs(last.CurrentMa - result.CurrentMa) < 0.01 &&
                Math.Abs(last.MeasuredPowerW - result.MeasuredPowerW) < 0.01)
            {
                return;
            }
        }

        var trial = new WattmeterCalibrationTrial(
            TrialNumber: _history.Count + 1,
            CurrentMa: result.CurrentMa,
            MeasuredPowerW: result.MeasuredPowerW,
            TargetPowerW: result.TargetPowerW,
            UsedTwoPointInterpolation: result.UsedTwoPointInterpolation);

        _history.Add(trial);
        Trials.Add(new CalibrationTrialRowViewModel(trial));
        OnPropertyChanged(nameof(HasTrials));
    }

    private void Recalculate()
    {
        OnPropertyChanged(nameof(CurrentMaDisplayText));
        OnPropertyChanged(nameof(RangeHintText));
        OnPropertyChanged(nameof(ParsedTargetPowerW));
        OnPropertyChanged(nameof(ParsedMeasuredPowerW));
        OnPropertyChanged(nameof(CanTransferToSaveProfile));
        TransferToSaveProfileCommand.NotifyCanExecuteChanged();

        var item = _parameterEditor.OutputCurrentParameter;
        if (item is null ||
            !item.IsEditable ||
            item.HasNumericParseError ||
            !double.IsFinite(item.NumberValue) ||
            item.NumberValue <= 0 ||
            !TryParsePositivePower(MeasuredPowerText, out var measuredW) ||
            !TryParsePositivePower(TargetPowerText, out var targetW))
        {
            LatestResult = null;
            return;
        }

        LatestResult = WattmeterCalibrator.TryCalculate(
            currentMa: item.NumberValue,
            measuredPowerW: measuredW,
            targetPowerW: targetW,
            minMa: item.Descriptor.Min,
            maxMa: item.Descriptor.Max,
            stepMa: item.Descriptor.Step,
            history: _history);
    }

    private static bool TryParsePositivePower(string? text, out double value)
    {
        value = double.NaN;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var normalized = text.Trim().Replace(',', '.');
        return double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
               double.IsFinite(value) &&
               value > 0;
    }
}
