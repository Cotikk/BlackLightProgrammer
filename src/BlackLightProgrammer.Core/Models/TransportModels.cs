namespace BlackLightProgrammer.Core.Models;

public enum TransportKind
{
    SerialCom,
    FeigNfc,
    DaliBus
}

public enum ProgrammerHardwareKind
{
    Unknown = 0,
    SosenCom = 1,
    InventronicsPrgMul2 = 2,
    FeigNfc = 3,
    DaliUsb = 4,
    InventronicsPrgMul2T4tp = 5
}

public sealed record DevicePortInfo(
    string PortId,
    string DisplayName,
    TransportKind Kind,
    string? VidPid,
    string? HardwareDescription,
    string? SuggestedBrandId);

public sealed record ProbedPortInfo(
    DevicePortInfo Port,
    ProgrammerHardwareKind HardwareKind,
    string? FriendlyProgrammerLabel,
    IReadOnlyList<string> CandidateBrandIds,
    bool IsConfirmedProgrammer);

public sealed record DriverRouteResolution(
    string BrandId,
    DriverSnapshot Snapshot,
    bool WasAutoDetected);

public sealed record TargetAddress(
    string? DaliShortAddress,
    int? ChannelIndex);
