using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using BlackLightProgrammer.Adapter.T4TP.Native;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Rpc;
using Xunit;

namespace BlackLightProgrammer.Adapter.T4TP.Tests;

public class T4tpHardwareMappingTests
{
    [Fact]
    public void ResolveInterface_CoversOtProgrammerPrgMul2DaliAndFeigNfc()
    {
        var ot = T4tpInterfaceResolver.ResolveInterface(
            TransportKind.SerialCom, "COM5", "otprog", isOfflineProgrammerTarget: false);
        Assert.Equal(T4tpInterfaceResolver.InterfaceTypeOsrSer, ot.InterfaceTypeValue);
        Assert.Equal("COM5", ot.InterfaceName);

        var prgDriver = T4tpInterfaceResolver.ResolveInterface(
            TransportKind.SerialCom, "COM7", "inv", isOfflineProgrammerTarget: false);
        Assert.Equal(T4tpInterfaceResolver.InterfaceTypePrgMul2_1To10, prgDriver.InterfaceTypeValue);
        Assert.Equal("COM7", prgDriver.InterfaceName);

        var prgOffline = T4tpInterfaceResolver.ResolveInterface(
            TransportKind.SerialCom, "COM7", "inv", isOfflineProgrammerTarget: true);
        Assert.Equal(T4tpInterfaceResolver.InterfaceTypePrgMul2_1To10Offline, prgOffline.InterfaceTypeValue);
        Assert.Equal("COM7", prgOffline.InterfaceName);

        var prgDali = T4tpInterfaceResolver.ResolveInterface(
            TransportKind.DaliBus, "COM7", "inv;nfc", isOfflineProgrammerTarget: false);
        Assert.Equal(T4tpInterfaceResolver.InterfaceTypePrgMul2Dali, prgDali.InterfaceTypeValue);
        Assert.Equal("COM7", prgDali.InterfaceName);

        var daliMagic = T4tpInterfaceResolver.ResolveInterface(
            TransportKind.DaliBus, "DALIMAGIC1", "dali", isOfflineProgrammerTarget: false);
        Assert.Equal(T4tpInterfaceResolver.InterfaceTypeDali, daliMagic.InterfaceTypeValue);
        Assert.Equal("DALIMAGIC1", daliMagic.InterfaceName);

        var nfc = T4tpInterfaceResolver.ResolveInterface(
            TransportKind.FeigNfc, "1FE27FEC", "nfc", isOfflineProgrammerTarget: false);
        Assert.Equal(T4tpInterfaceResolver.InterfaceTypeNfc, nfc.InterfaceTypeValue);
        Assert.Equal("1FE27FEC", nfc.InterfaceName);
    }

    [Fact]
    public void FormatReturnCode_MapsAllCriticalHardwareFailures()
    {
        Assert.Contains("Wrong", T4tpErrorCodes.FormatReturnCode(303), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("protected", T4tpErrorCodes.FormatReturnCode(304), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("NFC", T4tpErrorCodes.FormatReturnCode(314), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("interface", T4tpErrorCodes.FormatReturnCode(200), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("connected", T4tpErrorCodes.FormatReturnCode(500), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Success", T4tpErrorCodes.FormatReturnCode(0), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void T4tpHardwareBridge_LoadsRealProgrammingApiDllInProcess()
    {
        var paths = T4tpPayloadLocator.Resolve();
        using var bridge = new T4tpHardwareBridge(paths);

        Assert.False(string.IsNullOrWhiteSpace(bridge.ApiVersion));
        Assert.True(bridge.SupportsFastReload);
        var interfaces = bridge.DiscoverInterfaces();
        Assert.NotNull(interfaces);
    }

    [Fact]
    public void T4tpHardwareBridge_ResolvesWindowsSystemIoPortsAndManagementImplementations()
    {
        var paths = T4tpPayloadLocator.Resolve();
        using var bridge = new T4tpHardwareBridge(paths);

        var portsAsm = bridge.LoadContext.LoadFromAssemblyName(new AssemblyName("System.IO.Ports"));
        var portsLoc = portsAsm.Location.Replace('\\', '/');
        Assert.Contains("/runtimes/win", portsLoc, StringComparison.OrdinalIgnoreCase);

        var serialPortType = portsAsm.GetType("System.IO.Ports.SerialPort", throwOnError: true)!;
        var getPortNames = serialPortType.GetMethod("GetPortNames", BindingFlags.Public | BindingFlags.Static)!;
        var portNames = Assert.IsType<string[]>(getPortNames.Invoke(null, null));
        Assert.NotNull(portNames);

        var mgmtAsm = bridge.LoadContext.LoadFromAssemblyName(new AssemblyName("System.Management"));
        var mgmtLoc = mgmtAsm.Location.Replace('\\', '/');
        Assert.Contains("/runtimes/win", mgmtLoc, StringComparison.OrdinalIgnoreCase);

        var searcherType = mgmtAsm.GetType("System.Management.ManagementObjectSearcher", throwOnError: true)!;
        using var searcher = (IDisposable)Activator.CreateInstance(
            searcherType,
            "SELECT Name FROM Win32_PnPEntity")!;
        Assert.NotNull(searcher);
    }

    [Fact]
    public async Task T4tpHardwareBridge_ReadbackOnMissingComPort_DoesNotThrowPlatformNotSupported()
    {
        var paths = T4tpPayloadLocator.Resolve();
        using var bridge = new T4tpHardwareBridge(paths);

        var iface = T4tpInterfaceResolver.ResolveInterface(
            TransportKind.SerialCom,
            "COM99",
            "inv",
            isOfflineProgrammerTarget: false);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            var bytes = await bridge.ReadbackDriverAsync(iface, cts.Token);
            Assert.NotNull(bytes);
        }
        catch (Exception ex)
        {
            AssertNoPlatformNotSupported(ex);
        }
    }

    [Fact]
    public async Task T4tpAdapterServer_ProbeDriverPresence_ReturnsSerialAndModelOrAbsentCleanly()
    {
        var fakeBridge = new FakeT4tpHardwareBridge(
            new T4tpDriverIdentity(
                Gtin: "6937186127587",
                ModelId: "AM52320",
                FwVersion: "1.0",
                HwVersion: "1.0",
                SerialNumber: "987654321012345"));

        var requests = new StringBuilder()
            .AppendLine("BLP-RPC:{\"id\":\"1\",\"method\":\"adapter.connect\",\"params\":{\"portId\":\"COM7\",\"transportKind\":\"SerialCom\"}}")
            .AppendLine("BLP-RPC:{\"id\":\"2\",\"method\":\"adapter.probeDriverPresence\",\"params\":{\"modelId\":\"AM52320\"}}")
            .AppendLine("BLP-RPC:{\"id\":\"3\",\"method\":\"adapter.probeDriverPresence\",\"params\":{\"modelId\":\"AM52320\"}}")
            .AppendLine("BLP-RPC:{\"id\":\"4\",\"method\":\"adapter.disconnect\",\"params\":{}}")
            .ToString();

        using var input = new StringReader(requests);
        var outputSb = new StringBuilder();
        await using var output = new StringWriter(outputSb);
        var channel = new JsonRpcLineChannel(input, output);

        await using (var server = new T4tpAdapterServer(channel, (_, _) => fakeBridge))
        {
            await server.RunAsync();
        }

        var responses = outputSb.ToString()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => line.StartsWith(JsonRpcLineChannel.ProtocolPrefix, StringComparison.Ordinal))
            .Select(line => JsonDocument.Parse(line[JsonRpcLineChannel.ProtocolPrefix.Length..]))
            .Where(doc => doc.RootElement.TryGetProperty("id", out _))
            .ToDictionary(doc => doc.RootElement.GetProperty("id").GetString()!);

        try
        {
            var probe1 = responses["2"].RootElement.GetProperty("result").Deserialize<DriverPresenceProbeResult>(JsonRpcSerializer.Options)!;
            Assert.True(probe1.IsPresent);
            Assert.Equal("t4tp", probe1.BrandId);
            Assert.Equal("AM52320", probe1.ModelId, ignoreCase: true);
            Assert.Equal("987654321012345", probe1.UniqueId);
            Assert.Equal(DriverIdentityCapability.HardwareSerial, probe1.IdentityCapability);

            var probe2 = responses["3"].RootElement.GetProperty("result").Deserialize<DriverPresenceProbeResult>(JsonRpcSerializer.Options)!;
            Assert.False(probe2.IsPresent);
        }
        finally
        {
            foreach (var doc in responses.Values)
            {
                doc.Dispose();
            }
        }
    }

    private sealed class FakeT4tpHardwareBridge(T4tpDriverIdentity firstIdentity) : IT4tpHardwareBridge
    {
        private int _calls;

        public string ApiVersion => "4.6.7.331";

        public IReadOnlyList<DevicePortInfo> DiscoverInterfaces() => Array.Empty<DevicePortInfo>();

        public Task<T4tpDriverIdentity> ReadDriverInfoAsync(T4tpResolvedInterface iface, CancellationToken ct = default)
        {
            _calls++;
            if (_calls == 1)
            {
                return Task.FromResult(firstIdentity);
            }

            throw new InvalidOperationException("No ECG connected");
        }

        public Task<byte[]> ReadbackDriverAsync(T4tpResolvedInterface iface, CancellationToken ct = default) =>
            Task.FromResult(Array.Empty<byte>());

        public Task<T4tpProgramResult> ProgramFileAsync(
            string osrtupPath,
            T4tpResolvedInterface iface,
            bool allowFamilyProgramming,
            Action<int, string>? onProgress = null,
            CancellationToken ct = default) =>
            Task.FromResult(new T4tpProgramResult(0, "OK", true));

        public void Dispose()
        {
        }
    }

    private static void AssertNoPlatformNotSupported(Exception ex)
    {
        for (Exception? current = ex; current is not null; current = current.InnerException)
        {
            Assert.IsNotType<PlatformNotSupportedException>(current);
            Assert.DoesNotContain("only supported on Windows", current.Message, StringComparison.OrdinalIgnoreCase);

            if (current is AggregateException agg)
            {
                foreach (var inner in agg.Flatten().InnerExceptions)
                {
                    AssertNoPlatformNotSupported(inner);
                }
            }
        }
    }
}
