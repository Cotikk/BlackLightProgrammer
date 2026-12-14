using System.Collections.ObjectModel;
using BlackLightProgrammer.App.Services;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BlackLightProgrammer.App.ViewModels;

public enum WriteTargetKind
{
    Driver,
    Programmer
}

public sealed record DiffRowItem(
    string Key,
    string Label,
    string BaselineDisplay,
    string ProposedDisplay,
    string Unit);

public sealed partial class WriteDiffViewModel : ObservableObject
{
    private readonly Func<bool, CancellationToken, Task<WriteExecutionResult>> _executeWriteAsync;

    [ObservableProperty]
    private bool _forceOverride;

    [ObservableProperty]
    private bool _isExecuting;

    [ObservableProperty]
    private WriteExecutionResult? _executionResult;

    public WriteDiffViewModel(
        WriteTargetKind targetKind,
        DriverSchema schema,
        WritePreflightReport preflight,
        bool isDryRun,
        Func<bool, CancellationToken, Task<WriteExecutionResult>> executeWriteAsync)
    {
        TargetKind = targetKind;
        Schema = schema ?? throw new ArgumentNullException(nameof(schema));
        Preflight = preflight ?? throw new ArgumentNullException(nameof(preflight));
        IsDryRun = isDryRun;
        _executeWriteAsync = executeWriteAsync ?? throw new ArgumentNullException(nameof(executeWriteAsync));

        DiffRows = new ObservableCollection<DiffRowItem>(
            preflight.Diffs.Select(d => new DiffRowItem(
                d.Key,
                d.Label,
                d.Baseline.ToDisplayString(),
                d.Proposed.ToDisplayString(),
                d.Unit ?? string.Empty)));
    }

    public WriteTargetKind TargetKind { get; }

    public DriverSchema Schema { get; }

    public WritePreflightReport Preflight { get; }

    public bool IsDryRun { get; }

    public ObservableCollection<DiffRowItem> DiffRows { get; }

    public ObservableCollection<DiffRowItem> ReadbackMismatchRows { get; } = new();

    public string TargetDisplayName => TargetKind == WriteTargetKind.Driver
        ? AppStrings.Get("Str_TargetDriver")
        : AppStrings.Get("Str_TargetProgrammer");

    public string TitleText => AppStrings.Format("Str_WriteDiffTitleFormat", TargetDisplayName);

    public string SubtitleText => AppStrings.Format("Str_WriteDiffSubtitleFormat", TargetDisplayName, Schema.ModelName);

    public string BaselineDescriptionText => Preflight.DiffBaselineIsLiveRead
        ? AppStrings.Get("Str_WriteDiffBaselineLive")
        : AppStrings.Get("Str_WriteDiffBaselineDefaults");

    public bool HasModelMismatch => Preflight.HasModelMismatch;

    public string ModelMismatchBannerText => AppStrings.Format(
        "Str_WriteDiffMismatchBannerFormat",
        Preflight.ReportedModelId ?? AppStrings.Get("Str_UnknownHardwareModel"),
        Preflight.SelectedModelId);

    public bool HasValidationIssues => Preflight.ValidationIssues.Count > 0;

    public IReadOnlyList<ValidationIssue> ValidationIssues => Preflight.ValidationIssues;

    public bool HasDiffs => DiffRows.Count > 0;

    public bool HasNoDiffs => !HasDiffs;

    public bool HasResult => ExecutionResult is not null;

    public bool CanToggleForceOverride => !IsExecuting && !HasResult;

    public bool CanConfirmWrite =>
        !IsExecuting &&
        !HasResult &&
        Preflight.IsValid &&
        (!Preflight.HasModelMismatch || ForceOverride);

    public string ConfirmButtonText => IsDryRun
        ? AppStrings.Get("Str_WriteDiffConfirmDryRun")
        : AppStrings.Get("Str_WriteDiffConfirm");

    public string CancelOrCloseButtonText => HasResult
        ? AppStrings.Get("Str_WriteDiffClose")
        : AppStrings.Get("Str_WriteDiffCancel");

    public bool IsResultSuccess => ExecutionResult?.Succeeded ?? false;

    public bool HasReadbackMismatches => ReadbackMismatchRows.Count > 0;

    public string ReadbackMismatchHeaderText => AppStrings.Format(
        "Str_WriteDiffResultMismatchHeaderFormat",
        ReadbackMismatchRows.Count);

    public string ResultSummaryText
    {
        get
        {
            if (ExecutionResult is null)
            {
                return string.Empty;
            }

            if (ExecutionResult.Succeeded)
            {
                if (ExecutionResult.WasDryRun)
                {
                    return AppStrings.Get("Str_WriteDiffResultDryRun");
                }

                if (!ExecutionResult.VerifiedByReadback)
                {
                    return AppStrings.Get("Str_WriteDiffResultUnverified");
                }

                if (ExecutionResult.QuantizedAdjustments is { Count: > 0 } adjustments)
                {
                    var details = string.Join("; ", adjustments.Select(a =>
                    {
                        var unitSuffix = string.IsNullOrWhiteSpace(a.Unit) ? string.Empty : $" {a.Unit}";
                        return $"{a.Label}: {a.Proposed.ToDisplayString()}{unitSuffix} -> {a.Baseline.ToDisplayString()}{unitSuffix}";
                    }));
                    return AppStrings.Format("Str_WriteDiffResultVerifiedQuantizedFormat", details);
                }

                return AppStrings.Get("Str_WriteDiffResultVerified");
            }

            return AppStrings.Get("Str_WriteDiffResultErrorPrefix") + (ExecutionResult.ErrorMessage ?? string.Empty);
        }
    }

    partial void OnForceOverrideChanged(bool value)
    {
        OnPropertyChanged(nameof(CanConfirmWrite));
        ConfirmWriteCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsExecutingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanToggleForceOverride));
        OnPropertyChanged(nameof(CanConfirmWrite));
        ConfirmWriteCommand.NotifyCanExecuteChanged();
    }

    partial void OnExecutionResultChanged(WriteExecutionResult? value)
    {
        OnPropertyChanged(nameof(HasResult));
        OnPropertyChanged(nameof(CanToggleForceOverride));
        OnPropertyChanged(nameof(CanConfirmWrite));
        OnPropertyChanged(nameof(CancelOrCloseButtonText));
        OnPropertyChanged(nameof(IsResultSuccess));
        OnPropertyChanged(nameof(ResultSummaryText));
        OnPropertyChanged(nameof(HasReadbackMismatches));
        OnPropertyChanged(nameof(ReadbackMismatchHeaderText));
        ConfirmWriteCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanConfirmWrite))]
    private async Task ConfirmWriteAsync()
    {
        if (!CanConfirmWrite)
        {
            return;
        }

        IsExecuting = true;
        try
        {
            var result = await _executeWriteAsync(ForceOverride, CancellationToken.None);
            ReadbackMismatchRows.Clear();
            foreach (var mismatch in result.ReadbackMismatches)
            {
                ReadbackMismatchRows.Add(new DiffRowItem(
                    mismatch.Key,
                    mismatch.Label,
                    mismatch.Baseline.ToDisplayString(),
                    mismatch.Proposed.ToDisplayString(),
                    mismatch.Unit ?? string.Empty));
            }

            ExecutionResult = result;
        }
        catch (Exception ex)
        {
            ExecutionResult = new WriteExecutionResult(
                Succeeded: false,
                WasDryRun: IsDryRun,
                VerifiedByReadback: false,
                ReadbackMismatches: Array.Empty<ParameterDiffEntry>(),
                ErrorMessage: ex.Message);
        }
        finally
        {
            IsExecuting = false;
        }
    }
}
