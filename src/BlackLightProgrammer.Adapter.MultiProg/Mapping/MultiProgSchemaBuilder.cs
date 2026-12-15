using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Adapter.MultiProg.Mapping;

public static class MultiProgSchemaBuilder
{
    public const string KeyOutputCurrentMa = "output_current_ma";
    public const string KeyOutputVoltageV = "output_voltage_v";
    public const string KeyDimmingMode = "dimming_mode";
    public const string KeyMinDimLevelPct = "min_dim_level_pct";
    public const string KeyDimmingLogic = "dimming_logic";
    public const string KeyFadeTimeS = "fade_time_s";
    public const string KeyOtpIntTriggerC = "otp_int_trigger_c";
    public const string KeyOtpIntRecoveryC = "otp_int_recovery_c";
    public const string KeyOtpIntDeratedPct = "otp_int_derated_pct";
    public const string KeyEolEnabled = "eol_enabled";
    public const string KeyHardwareIdentityHex = "hardware_identity_hex";
    public const string KeyCpuChip = "cpu_chip";

    public static readonly IReadOnlyList<string> DimmingModeOptions =
        ["0-10V", "1-10V", "PWM", "Timer"];

    public static readonly IReadOnlyList<string> DimmingLogicOptions =
        ["Positive", "Negative"];

    public static DriverSchema BuildSchema(MultiProgCatalogModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        var maxCurrentMa = Math.Max(100.0, Math.Round(model.MaxCurrentA * 1000.0));
        var minCurrentMa = Math.Clamp(Math.Round(maxCurrentMa * model.SmallPer / 100.0), 10.0, maxCurrentMa);
        var defaultCurrentMa = Math.Clamp(Math.Round(model.DefaultCurrentA * 1000.0), minCurrentMa, maxCurrentMa);

        var maxVoltageV = Math.Max(12.0, Math.Round(model.MaxVoltageV, 1));
        var ratedPowerW = model.PowerW > 0
            ? (double)model.PowerW
            : Math.Round(maxCurrentMa / 1000.0 * maxVoltageV * 0.7, 1);

        var minFullPowerVoltage = maxCurrentMa > 0
            ? Math.Round(ratedPowerW / (maxCurrentMa / 1000.0), 1)
            : Math.Round(maxVoltageV * 0.5, 1);
        var minVoltageV = Math.Clamp(Math.Round(minFullPowerVoltage * 0.5, 1), 10.0, Math.Max(10.0, maxVoltageV * 0.8));
        var defaultVoltageV = Math.Clamp(
            defaultCurrentMa > 0 ? Math.Round(ratedPowerW / (defaultCurrentMa / 1000.0), 1) : maxVoltageV,
            minVoltageV,
            maxVoltageV);

        var parameters = new List<ParameterDescriptor>
        {
            NumericParam(
                KeyOutputCurrentMa,
                "Output Current",
                "Output",
                "mA",
                minCurrentMa,
                maxCurrentMa,
                step: 1.0,
                readOnly: false,
                defaultCurrentMa),
            NumericParam(
                "output_current_min_ma",
                "Min Output Current",
                "Output",
                "mA",
                min: null,
                max: null,
                step: null,
                readOnly: true,
                minCurrentMa),
            NumericParam(
                "output_current_max_ma",
                "Max Output Current",
                "Output",
                "mA",
                min: null,
                max: null,
                step: null,
                readOnly: true,
                maxCurrentMa),
            NumericParam(
                KeyOutputVoltageV,
                "Output Voltage",
                "Output",
                "V",
                minVoltageV,
                maxVoltageV,
                step: null,
                readOnly: true,
                defaultVoltageV),
            NumericParam(
                "output_voltage_min_v",
                "Min Output Voltage",
                "Output",
                "V",
                min: null,
                max: null,
                step: null,
                readOnly: true,
                minVoltageV),
            NumericParam(
                "output_voltage_max_v",
                "Max Output Voltage",
                "Output",
                "V",
                min: null,
                max: null,
                step: null,
                readOnly: true,
                maxVoltageV),
            NumericParam(
                "rated_power_w",
                "Rated Output Power",
                "Output",
                "W",
                min: null,
                max: null,
                step: null,
                readOnly: true,
                ratedPowerW)
        };

        var isConstantPower = string.Equals(model.Family, "ConstantPower", StringComparison.OrdinalIgnoreCase);

        if (isConstantPower &&
            (model.IsDimEnabled ||
             model.SupportsFeature("OneTenDim") ||
             model.SupportsFeature("TenDimming") ||
             model.SupportsFeature("PWMDimming") ||
             model.SupportsFeature("Timer") ||
             model.SupportsFeature("MinDimValue")))
        {
            parameters.Add(new ParameterDescriptor(
                Key: KeyDimmingMode,
                Label: "Dimming Mode",
                Group: "Dimming",
                Kind: ParameterKind.Enum,
                Unit: null,
                Min: null,
                Max: null,
                Step: null,
                EnumOptions: DimmingModeOptions,
                ReadOnly: false,
                DefaultValue: ParameterValue.FromEnum("1-10V")));

            parameters.Add(NumericParam(
                KeyMinDimLevelPct,
                "Min Dimming Level",
                "Dimming",
                "%",
                min: 0.0,
                max: 100.0,
                step: 1.0,
                readOnly: false,
                defaultVal: 10.0));

            if (model.SupportsFeature("VotDimmingLogic"))
            {
                parameters.Add(new ParameterDescriptor(
                    Key: KeyDimmingLogic,
                    Label: "Dimming Logic",
                    Group: "Dimming",
                    Kind: ParameterKind.Enum,
                    Unit: null,
                    Min: null,
                    Max: null,
                    Step: null,
                    EnumOptions: DimmingLogicOptions,
                    ReadOnly: false,
                    DefaultValue: ParameterValue.FromEnum("Positive")));
            }

            if (model.SupportsFeature("SoftFadeTime"))
            {
                parameters.Add(NumericParam(
                    KeyFadeTimeS,
                    "Soft Fade Time",
                    "Dimming",
                    "s",
                    min: 0.0,
                    max: 255.0,
                    step: 1.0,
                    readOnly: false,
                    defaultVal: 0.0));
            }
        }

        if (isConstantPower && model.SupportsFeature("IntTrigger"))
        {
            parameters.Add(NumericParam(
                KeyOtpIntTriggerC,
                "Internal OTP Trigger Temperature",
                "Thermal Protection",
                "°C",
                min: 60.0,
                max: 120.0,
                step: 1.0,
                readOnly: false,
                defaultVal: 95.0));

            parameters.Add(NumericParam(
                KeyOtpIntRecoveryC,
                "Internal OTP Recovery Temperature",
                "Thermal Protection",
                "°C",
                min: 40.0,
                max: 110.0,
                step: 1.0,
                readOnly: false,
                defaultVal: 80.0));

            parameters.Add(NumericParam(
                KeyOtpIntDeratedPct,
                "Internal OTP Derated Output",
                "Thermal Protection",
                "%",
                min: 10.0,
                max: 100.0,
                step: 1.0,
                readOnly: false,
                defaultVal: 50.0));
        }

        if (model.SupportsFeature("EOL"))
        {
            parameters.Add(new ParameterDescriptor(
                Key: KeyEolEnabled,
                Label: "End-of-Life Warning (EOL)",
                Group: "Lifecycle & Info",
                Kind: ParameterKind.Boolean,
                Unit: null,
                Min: null,
                Max: null,
                Step: null,
                EnumOptions: null,
                ReadOnly: false,
                DefaultValue: ParameterValue.FromBool(false)));
        }

        parameters.Add(new ParameterDescriptor(
            Key: KeyHardwareIdentityHex,
            Label: "Hardware Identity Code",
            Group: "Lifecycle & Info",
            Kind: ParameterKind.ReadOnly,
            Unit: null,
            Min: null,
            Max: null,
            Step: null,
            EnumOptions: null,
            ReadOnly: true,
            DefaultValue: ParameterValue.FromReadOnly(model.IdentityHex)));

        parameters.Add(new ParameterDescriptor(
            Key: KeyCpuChip,
            Label: "MCU / Chip Code",
            Group: "Lifecycle & Info",
            Kind: ParameterKind.ReadOnly,
            Unit: null,
            Min: null,
            Max: null,
            Step: null,
            EnumOptions: null,
            ReadOnly: true,
            DefaultValue: ParameterValue.FromReadOnly(model.CpuChip)));

        return new DriverSchema(
            BrandId: "multiprog",
            ModelId: model.ModelId,
            ModelName: model.ModelName,
            SupportedTransports: [TransportKind.SerialCom],
            Parameters: parameters);
    }

    private static ParameterDescriptor NumericParam(
        string key,
        string label,
        string group,
        string? unit,
        double? min,
        double? max,
        double? step,
        bool readOnly,
        double defaultVal)
    {
        return new ParameterDescriptor(
            Key: key,
            Label: label,
            Group: group,
            Kind: ParameterKind.Numeric,
            Unit: unit,
            Min: min,
            Max: max,
            Step: step,
            EnumOptions: null,
            ReadOnly: readOnly,
            DefaultValue: ParameterValue.FromNumber(defaultVal));
    }
}
