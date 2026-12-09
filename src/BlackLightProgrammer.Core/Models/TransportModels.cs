namespace BlackLightProgrammer.Core.Models;

public enum TransportKind
{
    SerialCom,
    FeigNfc,
    DaliBus
}

public sealed record DevicePortInfo(
    string PortId,
    string DisplayName,
    TransportKind Kind,
    string? VidPid,
    string? HardwareDescription,
    string? SuggestedBrandId);

public sealed record TargetAddress(
    string? DaliShortAddress,
    int? ChannelIndex);
