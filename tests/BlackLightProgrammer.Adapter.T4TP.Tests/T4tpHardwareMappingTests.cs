using System.Reflection;
using BlackLightProgrammer.Adapter.T4TP.Native;
using BlackLightProgrammer.Core.Models;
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
    public void ParseDali2Bank0Identity_Decodes48BitGtinAnd64BitSerialNumber()
    {
        // Build an IEC 62386-102 Bank 0 frame:
        //   0x03..0x08: GTIN = 6937186127587 (0x064F28636EE3)
        //   0x09..0x0A: FW = 1.2
        //   0x0B..0x12: SN = 987654321012345 (0x000382436A04B679)
        //   0x13..0x14: HW = 1.0
        var bank0 = new byte[21];
        ulong gtin = 6937186127587UL;
        for (var i = 8; i >= 3; i--)
        {
            bank0[i] = (byte)(gtin & 0xFF);
            gtin >>= 8;
        }

        bank0[9] = 1;
        bank0[10] = 2;

        ulong sn = 987654321012345UL;
        for (var i = 18; i >= 11; i--)
        {
            bank0[i] = (byte)(sn & 0xFF);
            sn >>= 8;
        }

        bank0[19] = 1;
        bank0[20] = 0;

        var parsed = T4tpHardwareBridge.ParseDali2Bank0Identity(bank0);

        Assert.Equal("6937186127587", parsed.Gtin);
        Assert.Equal("1.2", parsed.FwVersion);
        Assert.Equal("987654321012345", parsed.SerialNumber);
        Assert.Equal("1.0", parsed.HwVersion);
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
