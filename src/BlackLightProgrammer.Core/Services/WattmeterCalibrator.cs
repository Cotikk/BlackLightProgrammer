namespace BlackLightProgrammer.Core.Services;

public sealed record WattmeterCalibrationTrial(
    int TrialNumber,
    double CurrentMa,
    double MeasuredPowerW,
    double TargetPowerW,
    bool UsedTwoPointInterpolation);

public sealed record WattmeterCalibrationResult(
    double CurrentMa,
    double MeasuredPowerW,
    double TargetPowerW,
    double RawCurrentMa,
    double RecommendedCurrentMa,
    double DeltaMa,
    bool WasClamped,
    bool ClampedToMin,
    bool ClampedToMax,
    bool UsedTwoPointInterpolation,
    double? SlopeWPerMa,
    double? PriorCurrentMa,
    double? PriorMeasuredPowerW,
    double PowerErrorW,
    bool IsWithinTargetTolerance);

public static class WattmeterCalibrator
{
    public const double DefaultTargetToleranceW = 0.5;
    public const double MinCurrentDeltaForSecantMa = 5.0;
    public const double MinPowerDeltaForSecantW = 0.3;
    public const double MinValidSlopeWPerMa = 0.01;

    public static WattmeterCalibrationResult? TryCalculate(
        double currentMa,
        double measuredPowerW,
        double targetPowerW,
        double? minMa,
        double? maxMa,
        double? stepMa,
        IReadOnlyList<WattmeterCalibrationTrial>? history = null,
        double targetToleranceW = DefaultTargetToleranceW)
    {
        if (!double.IsFinite(currentMa) || currentMa <= 0 ||
            !double.IsFinite(measuredPowerW) || measuredPowerW <= 0 ||
            !double.IsFinite(targetPowerW) || targetPowerW <= 0)
        {
            return null;
        }

        var usedTwoPoint = false;
        double? slopeWPerMa = null;
        double? priorCurrentMa = null;
        double? priorMeasuredPowerW = null;
        var rawMa = currentMa * (targetPowerW / measuredPowerW);

        if (history is { Count: > 0 })
        {
            for (var i = history.Count - 1; i >= 0; i--)
            {
                var trial = history[i];
                if (!double.IsFinite(trial.CurrentMa) || !double.IsFinite(trial.MeasuredPowerW))
                {
                    continue;
                }

                var deltaI = currentMa - trial.CurrentMa;
                var deltaW = measuredPowerW - trial.MeasuredPowerW;
                if (Math.Abs(deltaI) < MinCurrentDeltaForSecantMa ||
                    Math.Abs(deltaW) < MinPowerDeltaForSecantW)
                {
                    continue;
                }

                var slope = deltaW / deltaI;
                if (double.IsFinite(slope) && slope > MinValidSlopeWPerMa)
                {
                    var candidateRaw = currentMa + ((targetPowerW - measuredPowerW) / slope);
                    if (double.IsFinite(candidateRaw) && candidateRaw > 0)
                    {
                        rawMa = candidateRaw;
                        usedTwoPoint = true;
                        slopeWPerMa = slope;
                        priorCurrentMa = trial.CurrentMa;
                        priorMeasuredPowerW = trial.MeasuredPowerW;
                    }
                }

                break;
            }
        }

        var recommended = stepMa is double step && double.IsFinite(step) && step > 0
            ? Math.Round(Math.Round(rawMa / step, MidpointRounding.AwayFromZero) * step, 4, MidpointRounding.AwayFromZero)
            : Math.Round(rawMa, MidpointRounding.AwayFromZero);

        var clampedToMin = false;
        var clampedToMax = false;
        if (minMa is double lo && double.IsFinite(lo) && recommended < lo)
        {
            recommended = lo;
            clampedToMin = true;
        }

        if (maxMa is double hi && double.IsFinite(hi) && recommended > hi)
        {
            recommended = hi;
            clampedToMax = true;
        }

        var deltaMa = Math.Round(recommended - currentMa, 4, MidpointRounding.AwayFromZero);
        var powerErrorW = measuredPowerW - targetPowerW;
        var effectiveTolerance = double.IsFinite(targetToleranceW) && targetToleranceW >= 0
            ? targetToleranceW
            : DefaultTargetToleranceW;
        var isWithinTolerance = Math.Abs(powerErrorW) <= effectiveTolerance;

        return new WattmeterCalibrationResult(
            CurrentMa: currentMa,
            MeasuredPowerW: measuredPowerW,
            TargetPowerW: targetPowerW,
            RawCurrentMa: rawMa,
            RecommendedCurrentMa: recommended,
            DeltaMa: deltaMa,
            WasClamped: clampedToMin || clampedToMax,
            ClampedToMin: clampedToMin,
            ClampedToMax: clampedToMax,
            UsedTwoPointInterpolation: usedTwoPoint,
            SlopeWPerMa: slopeWPerMa,
            PriorCurrentMa: priorCurrentMa,
            PriorMeasuredPowerW: priorMeasuredPowerW,
            PowerErrorW: powerErrorW,
            IsWithinTargetTolerance: isWithinTolerance);
    }
}
