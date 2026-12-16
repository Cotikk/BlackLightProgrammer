using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;
using Xunit;

namespace BlackLightProgrammer.Core.Tests;

public class ScaffoldSanityTests
{
    [Fact]
    public void HostProcess_Is64Bit()
    {
        Assert.True(Environment.Is64BitProcess);
    }

    [Fact]
    public void MergePorts_DeduplicatesSosenComAndDmxAliasesAndSyntheticFeigPlaceholder()
    {
        var windowsPorts = new List<DevicePortInfo>
        {
            new("COM7", "USB Serial Port (COM7) [SN: AG0KWZSP]", TransportKind.SerialCom, "VID_0403&PID_6001", "USB Serial Port (FTDI) [SN: AG0KWZSP]", null),
            new("FEIG-USB-0", "OBID RFID Reader", TransportKind.FeigNfc, "VID_0AB1&PID_0002", "OBID RFID Reader", null),
            new("DALI-USB-0", "DALI USB Adapter", TransportKind.DaliBus, "VID_1234&PID_5678", "DALI USB Adapter", null)
        };

        var adapterPorts = new List<DevicePortInfo>
        {
            new("DMX: USB Serial Port (COM7)", "DMX: USB Serial Port (COM7)", TransportKind.SerialCom, null, "Serial COM Port", null),
            new("COM: USB Serial Port (COM7)", "COM: USB Serial Port (COM7)", TransportKind.SerialCom, null, "Serial COM Port", null),
            new("29267646", "ID CPR30.xx (29267646)", TransportKind.FeigNfc, null, "ID CPR30.xx", "multiprog")
        };

        var merged = PortClassificationHelper.MergePorts(
            windowsPorts,
            adapterPorts,
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

        Assert.Equal(3, merged.Count);

        var com7 = Assert.Single(merged, p => p.Kind == TransportKind.SerialCom);
        Assert.Equal("COM7", com7.PortId);
        Assert.Equal("USB Serial Port (COM7) [SN: AG0KWZSP]", com7.DisplayName);

        var feig = Assert.Single(merged, p => p.Kind == TransportKind.FeigNfc);
        Assert.Equal("29267646", feig.PortId);

        var dali = Assert.Single(merged, p => p.Kind == TransportKind.DaliBus);
        Assert.Equal("DALI-USB-0", dali.PortId);
    }
}
