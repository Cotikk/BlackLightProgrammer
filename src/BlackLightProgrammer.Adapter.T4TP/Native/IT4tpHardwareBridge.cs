using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Adapter.T4TP.Native;

public sealed record T4tpResolvedInterface(
    int InterfaceTypeValue,
    string InterfaceName,
    string DisplayLabel);

public sealed record T4tpDriverIdentity(
    string Gtin,
    string ModelId,
    string FwVersion,
    string HwVersion,
    string SerialNumber);

public sealed record T4tpProgramResult(
    int ReturnCode,
    string Message,
    bool Succeeded);

public static class T4tpInterfaceResolver
{
    public const int InterfaceTypeNone = 0;
    public const int InterfaceTypeDali = 1;
    public const int InterfaceTypeOsrSer = 2;
    public const int InterfaceTypeNfc = 4;
    public const int InterfaceTypeNfcCom = 5;
    public const int InterfaceTypePrgMul2Dali = 7;
    public const int InterfaceTypePrgMul2_1To10 = 8;
    public const int InterfaceTypePrgMul2_1To10Offline = 9;

    public static T4tpResolvedInterface ResolveInterface(
        TransportKind transport,
        string portId,
        string? driverInterfaceTypeRaw,
        bool isOfflineProgrammerTarget)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(portId);

        var normalizedPort = portId.Trim();
        var raw = driverInterfaceTypeRaw ?? string.Empty;

        switch (transport)
        {
            case TransportKind.FeigNfc:
                if (normalizedPort.StartsWith("COM", StringComparison.OrdinalIgnoreCase))
                {
                    return new T4tpResolvedInterface(
                        InterfaceTypeNfcCom,
                        normalizedPort,
                        $"FEIG NFC COM ({normalizedPort})");
                }

                return new T4tpResolvedInterface(
                    InterfaceTypeNfc,
                    normalizedPort,
                    $"FEIG NFC ({normalizedPort})");

            case TransportKind.DaliBus:
                if (normalizedPort.StartsWith("COM", StringComparison.OrdinalIgnoreCase) &&
                    raw.Contains("inv", StringComparison.OrdinalIgnoreCase))
                {
                    return new T4tpResolvedInterface(
                        InterfaceTypePrgMul2Dali,
                        normalizedPort,
                        $"PRG-MUL2 DALI ({normalizedPort})");
                }

                return new T4tpResolvedInterface(
                    InterfaceTypeDali,
                    normalizedPort,
                    $"DALI Magic ({normalizedPort})");

            case TransportKind.SerialCom:
            default:
                if (raw.Contains("otprog", StringComparison.OrdinalIgnoreCase))
                {
                    return new T4tpResolvedInterface(
                        InterfaceTypeOsrSer,
                        normalizedPort,
                        $"OT Programmer ({normalizedPort})");
                }

                if (isOfflineProgrammerTarget)
                {
                    return new T4tpResolvedInterface(
                        InterfaceTypePrgMul2_1To10Offline,
                        normalizedPort,
                        $"PRG-MUL2 Offline ({normalizedPort})");
                }

                return new T4tpResolvedInterface(
                    InterfaceTypePrgMul2_1To10,
                    normalizedPort,
                    $"PRG-MUL2 1-10V ({normalizedPort})");
        }
    }
}

public interface IT4tpHardwareBridge : IDisposable
{
    string ApiVersion { get; }

    IReadOnlyList<DevicePortInfo> DiscoverInterfaces();

    Task<T4tpDriverIdentity> ReadDriverInfoAsync(T4tpResolvedInterface iface, CancellationToken ct = default);

    async Task<T4tpDriverIdentity?> ProbeDriverPresenceAsync(T4tpResolvedInterface iface, CancellationToken ct = default)
    {
        try
        {
            return await ReadDriverInfoAsync(iface, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (
            (iface.InterfaceTypeValue == T4tpInterfaceResolver.InterfaceTypeDali && IsDaliInterfaceFailure(ex)) ||
            (iface.InterfaceTypeValue is T4tpInterfaceResolver.InterfaceTypeNfc or T4tpInterfaceResolver.InterfaceTypeNfcCom && IsNfcInterfaceFailure(ex)))
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    static bool IsDaliInterfaceFailure(Exception ex)
    {
        var typeName = ex.GetType().Name;
        var msg = ex.Message;
        return typeName.Contains("MagicNotFound", StringComparison.OrdinalIgnoreCase) ||
               typeName.Contains("MagicDisconnected", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("Specified PI not found", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("disconnected", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("(200)", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("(205)", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("(206)", StringComparison.OrdinalIgnoreCase);
    }

    static bool IsNfcInterfaceFailure(Exception ex)
    {
        var typeName = ex.GetType().Name;
        var msg = ex.Message;
        return typeName.Contains("ReaderNotFound", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("Specified PI not found", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("Cannot parse the ReaderID", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("FEIG NFC reader", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("disconnected", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("(200)", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("(205)", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("(206)", StringComparison.OrdinalIgnoreCase);
    }

    Task<byte[]> ReadbackDriverAsync(T4tpResolvedInterface iface, CancellationToken ct = default);

    Task<T4tpProgramResult> ProgramFileAsync(
        string osrtupPath,
        T4tpResolvedInterface iface,
        bool allowFamilyProgramming,
        Action<int, string>? onProgress = null,
        CancellationToken ct = default);

    void InvalidateCachedSession() { }
}
