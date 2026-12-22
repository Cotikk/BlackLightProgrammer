using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;
using Xunit;

namespace BlackLightProgrammer.Core.Tests;

public sealed class WattmeterCalibratorTests
{
    [Fact]
    public void TryCalculate_FirstMeasurement_UsesOnePointProportional()
    {
        var result = WattmeterCalibrator.TryCalculate(
            currentMa: 900,
            measuredPowerW: 154.2,
            targetPowerW: 146,
            minMa: 450,
            maxMa: 1050,
            stepMa: 1);

        Assert.NotNull(result);
        Assert.False(result.UsedTwoPointInterpolation);
        Assert.Equal(852, result.RecommendedCurrentMa);
        Assert.Equal(-48, result.DeltaMa);
        Assert.False(result.WasClamped);
        Assert.False(result.IsWithinTargetTolerance);
        Assert.Null(result.SlopeWPerMa);
    }

    [Fact]
    public void TryCalculate_WithDistinctPriorTrial_UsesTwoPointLinearInterpolation()
    {
        var history = new[]
        {
            new WattmeterCalibrationTrial(
                TrialNumber: 1,
                CurrentMa: 900,
                MeasuredPowerW: 154.2,
                TargetPowerW: 146,
                UsedTwoPointInterpolation: false)
        };

        var result = WattmeterCalibrator.TryCalculate(
            currentMa: 852,
            measuredPowerW: 146.8,
            targetPowerW: 146,
            minMa: 450,
            maxMa: 1050,
            stepMa: 1,
            history: history);

        Assert.NotNull(result);
        Assert.True(result.UsedTwoPointInterpolation);
        Assert.NotNull(result.SlopeWPerMa);
        Assert.InRange(result.SlopeWPerMa.Value, 0.153, 0.155);
        Assert.Equal(847, result.RecommendedCurrentMa);
        Assert.Equal(-5, result.DeltaMa);
        Assert.Equal(900, result.PriorCurrentMa);
        Assert.Equal(154.2, result.PriorMeasuredPowerW);
        Assert.False(result.IsWithinTargetTolerance);
    }

    [Theory]
    [InlineData(5, 850)]
    [InlineData(10, 850)]
    [InlineData(0.5, 852)]
    public void TryCalculate_RespectsStepRounding(double step, double expected)
    {
        var result = WattmeterCalibrator.TryCalculate(
            currentMa: 900,
            measuredPowerW: 154.2,
            targetPowerW: 146,
            minMa: 450,
            maxMa: 1050,
            stepMa: step);

        Assert.NotNull(result);
        Assert.Equal(expected, result.RecommendedCurrentMa);
    }

    [Fact]
    public void TryCalculate_ClampsToMinAndMaxBounds()
    {
        var belowMin = WattmeterCalibrator.TryCalculate(
            currentMa: 500,
            measuredPowerW: 120,
            targetPowerW: 80,
            minMa: 450,
            maxMa: 1050,
            stepMa: 1);

        Assert.NotNull(belowMin);
        Assert.True(belowMin.WasClamped);
        Assert.True(belowMin.ClampedToMin);
        Assert.False(belowMin.ClampedToMax);
        Assert.Equal(450, belowMin.RecommendedCurrentMa);

        var aboveMax = WattmeterCalibrator.TryCalculate(
            currentMa: 900,
            measuredPowerW: 120,
            targetPowerW: 180,
            minMa: 450,
            maxMa: 1050,
            stepMa: 1);

        Assert.NotNull(aboveMax);
        Assert.True(aboveMax.WasClamped);
        Assert.False(aboveMax.ClampedToMin);
        Assert.True(aboveMax.ClampedToMax);
        Assert.Equal(1050, aboveMax.RecommendedCurrentMa);
    }

    [Fact]
    public void TryCalculate_ChecksTargetToleranceBoundary()
    {
        var within = WattmeterCalibrator.TryCalculate(
            currentMa: 847,
            measuredPowerW: 146.5,
            targetPowerW: 146.0,
            minMa: 450,
            maxMa: 1050,
            stepMa: 1);

        var outside = WattmeterCalibrator.TryCalculate(
            currentMa: 847,
            measuredPowerW: 146.51,
            targetPowerW: 146.0,
            minMa: 450,
            maxMa: 1050,
            stepMa: 1);

        Assert.NotNull(within);
        Assert.True(within.IsWithinTargetTolerance);
        Assert.NotNull(outside);
        Assert.False(outside.IsWithinTargetTolerance);
    }

    [Fact]
    public void TryCalculate_TinyDeltaOrBadSlope_FallsBackToOnePoint()
    {
        var tinyDeltaHistory = new[]
        {
            new WattmeterCalibrationTrial(1, 900, 154.0, 146, false)
        };

        var tinyDeltaResult = WattmeterCalibrator.TryCalculate(
            currentMa: 902,
            measuredPowerW: 154.5,
            targetPowerW: 146,
            minMa: 450,
            maxMa: 1050,
            stepMa: 1,
            history: tinyDeltaHistory);

        Assert.NotNull(tinyDeltaResult);
        Assert.False(tinyDeltaResult.UsedTwoPointInterpolation);

        var negativeSlopeHistory = new[]
        {
            new WattmeterCalibrationTrial(1, 900, 154.0, 146, false)
        };

        var negativeSlopeResult = WattmeterCalibrator.TryCalculate(
            currentMa: 850,
            measuredPowerW: 156.0,
            targetPowerW: 146,
            minMa: 450,
            maxMa: 1050,
            stepMa: 1,
            history: negativeSlopeHistory);

        Assert.NotNull(negativeSlopeResult);
        Assert.False(negativeSlopeResult.UsedTwoPointInterpolation);
    }

    [Theory]
    [InlineData(0, 100, 100)]
    [InlineData(-500, 100, 100)]
    [InlineData(500, 0, 100)]
    [InlineData(500, 100, 0)]
    [InlineData(double.NaN, 100, 100)]
    [InlineData(500, double.PositiveInfinity, 100)]
    public void TryCalculate_InvalidInputs_ReturnsNull(double currentMa, double measuredW, double targetW)
    {
        var result = WattmeterCalibrator.TryCalculate(currentMa, measuredW, targetW, 100, 1500, 1);
        Assert.Null(result);
    }

    [Fact]
    public void FindOutputCurrentDescriptor_FindsPreferredAndGenericMaDescriptors()
    {
        var sosenSchema = new DriverSchema(
            BrandId: "sosen",
            ModelId: "SS-150",
            ModelName: "SS-150",
            SupportedTransports: [TransportKind.SerialCom],
            Parameters:
            [
                new ParameterDescriptor("output_current_min_ma", "Min", "Output", ParameterKind.Numeric, "mA", null, null, null, null, true, ParameterValue.FromNumber(450)),
                new ParameterDescriptor("output_current_ma", "Output Current", "Output", ParameterKind.Numeric, "mA", 450, 1050, 1, null, false, ParameterValue.FromNumber(900))
            ]);

        var t4tpSchema = new DriverSchema(
            BrandId: "t4tp",
            ModelId: "IT-150",
            ModelName: "IT-150",
            SupportedTransports: [TransportKind.DaliBus],
            Parameters:
            [
                new ParameterDescriptor("cur.0", "Nominal Current", "Output", ParameterKind.Numeric, "mA", 300, 1050, 1, null, false, ParameterValue.FromNumber(700))
            ]);

        var genericSchema = new DriverSchema(
            BrandId: "custom",
            ModelId: "C-100",
            ModelName: "C-100",
            SupportedTransports: [TransportKind.FeigNfc],
            Parameters:
            [
                new ParameterDescriptor("min_drv_ma", "Min", "Output", ParameterKind.Numeric, "mA", null, null, null, null, false, ParameterValue.FromNumber(300)),
                new ParameterDescriptor("led_drive_value", "Drive", "Output", ParameterKind.Numeric, "mA", 300, 1000, 5, null, false, ParameterValue.FromNumber(600))
            ]);

        Assert.Equal("output_current_ma", ParameterDefaultDiffBuilder.FindOutputCurrentDescriptor(sosenSchema)?.Key);
        Assert.Equal("cur.0", ParameterDefaultDiffBuilder.FindOutputCurrentDescriptor(t4tpSchema)?.Key);
        Assert.Equal("led_drive_value", ParameterDefaultDiffBuilder.FindOutputCurrentDescriptor(genericSchema)?.Key);
    }
}
