using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Adapter.Mock;

internal sealed class MockDriverCatalog
{
    public const string BrandId = "mock";

    private sealed record CatalogEntry(DriverModelSummary Summary, DriverSchema Schema);

    private readonly Dictionary<string, CatalogEntry> _entries;
    private readonly IReadOnlyList<DriverModelSummary> _summaries;

    public MockDriverCatalog()
    {
        var entries = new[]
        {
            BuildConstantCurrent150W(),
            BuildNfc75W(),
            BuildDali2100W()
        };

        _entries = entries.ToDictionary(e => e.Summary.ModelId, StringComparer.OrdinalIgnoreCase);
        _summaries = entries.Select(e => e.Summary).ToArray();
    }

    public AdapterCapabilities Capabilities { get; } = new(
        BrandId: BrandId,
        DisplayName: "BlackLight Reference Mock Adapter",
        Transports: new[] { TransportKind.SerialCom, TransportKind.FeigNfc, TransportKind.DaliBus },
        SupportsDriverReadWrite: true,
        SupportsProgrammerMemory: true,
        SupportsReadbackVerify: true,
        SupportsVendorFileImport: true,
        SupportsVendorFileExport: true,
        SupportsRawCapture: true,
        VendorFileExtensions: new[] { ".mockdrv.json" });

    public IReadOnlyList<DevicePortInfo> Ports { get; } = new[]
    {
        new DevicePortInfo(
            PortId: "MOCK-COM1",
            DisplayName: "Mock USB-Serial Programmer (COM1)",
            Kind: TransportKind.SerialCom,
            VidPid: "VID_0403&PID_6001",
            HardwareDescription: "Simulated FTDI FT232R Serial Programmer",
            SuggestedBrandId: BrandId),
        new DevicePortInfo(
            PortId: "MOCK-FEIG-0",
            DisplayName: "Mock FEIG OBID NFC Reader",
            Kind: TransportKind.FeigNfc,
            VidPid: "VID_0AB1&PID_0002",
            HardwareDescription: "Simulated FEIG ISC.MR102 USB NFC Reader",
            SuggestedBrandId: BrandId),
        new DevicePortInfo(
            PortId: "MOCK-DALI-0",
            DisplayName: "Mock DALI-2 Bus Master",
            Kind: TransportKind.DaliBus,
            VidPid: "VID_16D0&PID_0888",
            HardwareDescription: "Simulated DALI-2 Interface",
            SuggestedBrandId: BrandId)
    };

    public IReadOnlyList<DriverModelSummary> ListModels() => _summaries;

    public bool TryGetSchema(string modelId, out DriverSchema? schema)
    {
        if (_entries.TryGetValue(modelId, out var entry))
        {
            schema = entry.Schema;
            return true;
        }

        schema = null;
        return false;
    }

    public Dictionary<string, ParameterValue> CreateDefaultValues(DriverSchema schema)
    {
        var values = new Dictionary<string, ParameterValue>(StringComparer.Ordinal);
        foreach (var parameter in schema.Parameters)
        {
            values[parameter.Key] = parameter.DefaultValue;
        }

        return values;
    }

    private static CatalogEntry BuildConstantCurrent150W()
    {
        const string modelId = "MOCK-CC-150W";
        const string modelName = "Mock 150W Constant Current LED Driver";
        var transports = new[] { TransportKind.SerialCom };

        var parameters = BuildCommonParameters(
            minCurrentMa: 350,
            maxCurrentMa: 1400,
            defaultCurrentMa: 1050,
            minVoltageV: 60,
            maxVoltageV: 214,
            defaultVoltageV: 142,
            dimmingModes: new[] { "0-10V", "PWM", "Timer", "Disabled" },
            defaultDimmingMode: "0-10V",
            defaultCurve: new[]
            {
                new CurvePoint(0, 10),
                new CurvePoint(2, 10),
                new CurvePoint(5, 50),
                new CurvePoint(8, 90),
                new CurvePoint(10, 100)
            },
            firmwareVersion: "MOCK-CC-2.4.1",
            serialNumber: "BLP-CC150-0001");

        return new CatalogEntry(
            new DriverModelSummary(
                ModelId: modelId,
                ModelName: modelName,
                Series: "Mock CC-Pro",
                SupportedTransports: transports,
                Description: "150W programmable constant-current driver over USB-Serial COM."),
            new DriverSchema(
                BrandId: BrandId,
                ModelId: modelId,
                ModelName: modelName,
                SupportedTransports: transports,
                Parameters: parameters));
    }

    private static CatalogEntry BuildNfc75W()
    {
        const string modelId = "MOCK-NFC-75W";
        const string modelName = "Mock 75W FEIG NFC LED Driver";
        var transports = new[] { TransportKind.FeigNfc };

        var parameters = BuildCommonParameters(
            minCurrentMa: 200,
            maxCurrentMa: 1050,
            defaultCurrentMa: 700,
            minVoltageV: 30,
            maxVoltageV: 108,
            defaultVoltageV: 72,
            dimmingModes: new[] { "0-10V", "PWM", "Timer", "Disabled" },
            defaultDimmingMode: "0-10V",
            defaultCurve: new[]
            {
                new CurvePoint(0, 10),
                new CurvePoint(2, 15),
                new CurvePoint(5, 55),
                new CurvePoint(8, 85),
                new CurvePoint(10, 100)
            },
            firmwareVersion: "MOCK-NFC-1.8.0",
            serialNumber: "BLP-NFC75-0001");

        return new CatalogEntry(
            new DriverModelSummary(
                ModelId: modelId,
                ModelName: modelName,
                Series: "Mock NFC-Lite",
                SupportedTransports: transports,
                Description: "75W NFC-programmable driver using FEIG OBID reader."),
            new DriverSchema(
                BrandId: BrandId,
                ModelId: modelId,
                ModelName: modelName,
                SupportedTransports: transports,
                Parameters: parameters));
    }

    private static CatalogEntry BuildDali2100W()
    {
        const string modelId = "MOCK-DALI2-100W";
        const string modelName = "Mock 100W DALI-2 DT6 LED Driver";
        var transports = new[] { TransportKind.DaliBus };

        var parameters = new List<ParameterDescriptor>(BuildCommonParameters(
            minCurrentMa: 250,
            maxCurrentMa: 1200,
            defaultCurrentMa: 800,
            minVoltageV: 40,
            maxVoltageV: 145,
            defaultVoltageV: 100,
            dimmingModes: new[] { "DALI-2", "0-10V", "Timer", "Disabled" },
            defaultDimmingMode: "DALI-2",
            defaultCurve: new[]
            {
                new CurvePoint(0, 1),
                new CurvePoint(64, 25),
                new CurvePoint(128, 50),
                new CurvePoint(192, 75),
                new CurvePoint(254, 100)
            },
            firmwareVersion: "MOCK-DALI-3.1.0",
            serialNumber: "BLP-DALI100-0001"));

        parameters.AddRange(new[]
        {
            new ParameterDescriptor(
                Key: "dali_short_address",
                Label: "DALI Short Address",
                Group: "DALI Short Address",
                Kind: ParameterKind.Numeric,
                Unit: "addr",
                Min: 0,
                Max: 63,
                Step: 1,
                EnumOptions: null,
                ReadOnly: false,
                DefaultValue: ParameterValue.FromNumber(1)),
            new ParameterDescriptor(
                Key: "dali_power_on_level_pct",
                Label: "Power-On Level",
                Group: "DALI Short Address",
                Kind: ParameterKind.Numeric,
                Unit: "%",
                Min: 0,
                Max: 100,
                Step: 1,
                EnumOptions: null,
                ReadOnly: false,
                DefaultValue: ParameterValue.FromNumber(100)),
            new ParameterDescriptor(
                Key: "dali_system_failure_level_pct",
                Label: "System Failure Level",
                Group: "DALI Short Address",
                Kind: ParameterKind.Numeric,
                Unit: "%",
                Min: 0,
                Max: 100,
                Step: 1,
                EnumOptions: null,
                ReadOnly: false,
                DefaultValue: ParameterValue.FromNumber(100)),
            new ParameterDescriptor(
                Key: "dali_fade_time",
                Label: "Fade Time",
                Group: "DALI Short Address",
                Kind: ParameterKind.Enum,
                Unit: null,
                Min: null,
                Max: null,
                Step: null,
                EnumOptions: new[] { "0s", "0.7s", "1.0s", "1.4s", "2.0s", "2.8s", "4.0s" },
                ReadOnly: false,
                DefaultValue: ParameterValue.FromEnum("1.4s")),
            new ParameterDescriptor(
                Key: "dali_group_mask",
                Label: "DALI Group Mask",
                Group: "DALI Short Address",
                Kind: ParameterKind.Text,
                Unit: null,
                Min: null,
                Max: null,
                Step: null,
                EnumOptions: null,
                ReadOnly: false,
                DefaultValue: ParameterValue.FromString("0x0001"))
        });

        return new CatalogEntry(
            new DriverModelSummary(
                ModelId: modelId,
                ModelName: modelName,
                Series: "Mock DALI-2",
                SupportedTransports: transports,
                Description: "100W DALI-2 driver with short addressing, dimming curve, timer, NTC/OTP, and CLO."),
            new DriverSchema(
                BrandId: BrandId,
                ModelId: modelId,
                ModelName: modelName,
                SupportedTransports: transports,
                Parameters: parameters));
    }

    private static IReadOnlyList<ParameterDescriptor> BuildCommonParameters(
        double minCurrentMa,
        double maxCurrentMa,
        double defaultCurrentMa,
        double minVoltageV,
        double maxVoltageV,
        double defaultVoltageV,
        IReadOnlyList<string> dimmingModes,
        string defaultDimmingMode,
        IReadOnlyList<CurvePoint> defaultCurve,
        string firmwareVersion,
        string serialNumber)
    {
        return new[]
        {
            // Output Current
            new ParameterDescriptor(
                Key: "output_current_ma",
                Label: "Output Current",
                Group: "Output Current",
                Kind: ParameterKind.Numeric,
                Unit: "mA",
                Min: minCurrentMa,
                Max: maxCurrentMa,
                Step: 10,
                EnumOptions: null,
                ReadOnly: false,
                DefaultValue: ParameterValue.FromNumber(defaultCurrentMa)),
            new ParameterDescriptor(
                Key: "output_voltage_max_v",
                Label: "Max Output Voltage",
                Group: "Output Current",
                Kind: ParameterKind.Numeric,
                Unit: "V",
                Min: minVoltageV,
                Max: maxVoltageV,
                Step: 1,
                EnumOptions: null,
                ReadOnly: false,
                DefaultValue: ParameterValue.FromNumber(defaultVoltageV)),
            new ParameterDescriptor(
                Key: "soft_start_enabled",
                Label: "Soft Start",
                Group: "Output Current",
                Kind: ParameterKind.Boolean,
                Unit: null,
                Min: null,
                Max: null,
                Step: null,
                EnumOptions: null,
                ReadOnly: false,
                DefaultValue: ParameterValue.FromBool(true)),

            // Dimming Curve
            new ParameterDescriptor(
                Key: "dimming_mode",
                Label: "Dimming Mode",
                Group: "Dimming Curve",
                Kind: ParameterKind.Enum,
                Unit: null,
                Min: null,
                Max: null,
                Step: null,
                EnumOptions: dimmingModes,
                ReadOnly: false,
                DefaultValue: ParameterValue.FromEnum(defaultDimmingMode)),
            new ParameterDescriptor(
                Key: "min_dim_level_pct",
                Label: "Minimum Dimming Level",
                Group: "Dimming Curve",
                Kind: ParameterKind.Numeric,
                Unit: "%",
                Min: 1,
                Max: 50,
                Step: 1,
                EnumOptions: null,
                ReadOnly: false,
                DefaultValue: ParameterValue.FromNumber(10)),
            new ParameterDescriptor(
                Key: "dimming_curve",
                Label: "Dimming Curve",
                Group: "Dimming Curve",
                Kind: ParameterKind.Curve,
                Unit: "%",
                Min: 0,
                Max: 100,
                Step: 1,
                EnumOptions: null,
                ReadOnly: false,
                DefaultValue: ParameterValue.FromCurve(defaultCurve)),

            // Timer Dimming
            new ParameterDescriptor(
                Key: "timer_dimming_enabled",
                Label: "Enable Timer Dimming",
                Group: "Timer Dimming",
                Kind: ParameterKind.Boolean,
                Unit: null,
                Min: null,
                Max: null,
                Step: null,
                EnumOptions: null,
                ReadOnly: false,
                DefaultValue: ParameterValue.FromBool(false)),
            new ParameterDescriptor(
                Key: "timer_mode",
                Label: "Timer Mode",
                Group: "Timer Dimming",
                Kind: ParameterKind.Enum,
                Unit: null,
                Min: null,
                Max: null,
                Step: null,
                EnumOptions: new[] { "Traditional", "Self-Adapting Midnight", "Astro-Clock" },
                ReadOnly: false,
                DefaultValue: ParameterValue.FromEnum("Self-Adapting Midnight")),
            new ParameterDescriptor(
                Key: "timer_step1_hours",
                Label: "Step 1 Duration",
                Group: "Timer Dimming",
                Kind: ParameterKind.Numeric,
                Unit: "h",
                Min: 0,
                Max: 12,
                Step: 0.5,
                EnumOptions: null,
                ReadOnly: false,
                DefaultValue: ParameterValue.FromNumber(4.0)),
            new ParameterDescriptor(
                Key: "timer_step1_level_pct",
                Label: "Step 1 Output Level",
                Group: "Timer Dimming",
                Kind: ParameterKind.Numeric,
                Unit: "%",
                Min: 10,
                Max: 100,
                Step: 5,
                EnumOptions: null,
                ReadOnly: false,
                DefaultValue: ParameterValue.FromNumber(70)),
            new ParameterDescriptor(
                Key: "timer_step2_hours",
                Label: "Step 2 Duration",
                Group: "Timer Dimming",
                Kind: ParameterKind.Numeric,
                Unit: "h",
                Min: 0,
                Max: 12,
                Step: 0.5,
                EnumOptions: null,
                ReadOnly: false,
                DefaultValue: ParameterValue.FromNumber(6.0)),
            new ParameterDescriptor(
                Key: "timer_step2_level_pct",
                Label: "Step 2 Output Level",
                Group: "Timer Dimming",
                Kind: ParameterKind.Numeric,
                Unit: "%",
                Min: 10,
                Max: 100,
                Step: 5,
                EnumOptions: null,
                ReadOnly: false,
                DefaultValue: ParameterValue.FromNumber(50)),

            // Thermal NTC/OTP
            new ParameterDescriptor(
                Key: "ntc_protection_enabled",
                Label: "NTC Thermal Protection",
                Group: "Thermal NTC/OTP",
                Kind: ParameterKind.Boolean,
                Unit: null,
                Min: null,
                Max: null,
                Step: null,
                EnumOptions: null,
                ReadOnly: false,
                DefaultValue: ParameterValue.FromBool(true)),
            new ParameterDescriptor(
                Key: "ntc_curve_type",
                Label: "NTC Curve Type",
                Group: "Thermal NTC/OTP",
                Kind: ParameterKind.Enum,
                Unit: null,
                Min: null,
                Max: null,
                Step: null,
                EnumOptions: new[] { "10kOhm-B3950", "47kOhm-B4100", "100kOhm-B3950", "Custom" },
                ReadOnly: false,
                DefaultValue: ParameterValue.FromEnum("10kOhm-B3950")),
            new ParameterDescriptor(
                Key: "otp_derate_start_c",
                Label: "OTP Derate Start",
                Group: "Thermal NTC/OTP",
                Kind: ParameterKind.Numeric,
                Unit: "°C",
                Min: 65,
                Max: 105,
                Step: 5,
                EnumOptions: null,
                ReadOnly: false,
                DefaultValue: ParameterValue.FromNumber(85)),
            new ParameterDescriptor(
                Key: "otp_cutoff_c",
                Label: "OTP Cutoff Temp",
                Group: "Thermal NTC/OTP",
                Kind: ParameterKind.Numeric,
                Unit: "°C",
                Min: 80,
                Max: 120,
                Step: 5,
                EnumOptions: null,
                ReadOnly: false,
                DefaultValue: ParameterValue.FromNumber(105)),
            new ParameterDescriptor(
                Key: "otp_min_current_pct",
                Label: "OTP Min Current",
                Group: "Thermal NTC/OTP",
                Kind: ParameterKind.Numeric,
                Unit: "%",
                Min: 10,
                Max: 80,
                Step: 5,
                EnumOptions: null,
                ReadOnly: false,
                DefaultValue: ParameterValue.FromNumber(30)),

            // CLO
            new ParameterDescriptor(
                Key: "clo_enabled",
                Label: "Constant Lumen Output",
                Group: "CLO",
                Kind: ParameterKind.Boolean,
                Unit: null,
                Min: null,
                Max: null,
                Step: null,
                EnumOptions: null,
                ReadOnly: false,
                DefaultValue: ParameterValue.FromBool(false)),
            new ParameterDescriptor(
                Key: "clo_initial_factor_pct",
                Label: "CLO Initial Factor",
                Group: "CLO",
                Kind: ParameterKind.Numeric,
                Unit: "%",
                Min: 70,
                Max: 100,
                Step: 1,
                EnumOptions: null,
                ReadOnly: false,
                DefaultValue: ParameterValue.FromNumber(80)),
            new ParameterDescriptor(
                Key: "clo_lifetime_hours",
                Label: "CLO Target Lifetime",
                Group: "CLO",
                Kind: ParameterKind.Numeric,
                Unit: "kh",
                Min: 20,
                Max: 100,
                Step: 5,
                EnumOptions: null,
                ReadOnly: false,
                DefaultValue: ParameterValue.FromNumber(50)),

            // Device Info (Read-Only)
            new ParameterDescriptor(
                Key: "firmware_version",
                Label: "Firmware Version",
                Group: "Device Info",
                Kind: ParameterKind.ReadOnly,
                Unit: null,
                Min: null,
                Max: null,
                Step: null,
                EnumOptions: null,
                ReadOnly: true,
                DefaultValue: ParameterValue.FromReadOnly(firmwareVersion)),
            new ParameterDescriptor(
                Key: "serial_number",
                Label: "Serial Number",
                Group: "Device Info",
                Kind: ParameterKind.ReadOnly,
                Unit: null,
                Min: null,
                Max: null,
                Step: null,
                EnumOptions: null,
                ReadOnly: true,
                DefaultValue: ParameterValue.FromReadOnly(serialNumber))
        };
    }
}
