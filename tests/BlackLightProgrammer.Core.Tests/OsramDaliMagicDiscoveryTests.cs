using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;
using Xunit;

namespace BlackLightProgrammer.Core.Tests;

public class OsramDaliMagicDiscoveryTests
{
    [Fact]
    public void Classify_GenericTurkishHidNameWithOsramDaliMagicVidPid_ClassifiesAsDaliBusWithFriendlyName()
    {
        var raw = new[]
        {
            new RawUsbPortDescriptor(
                PortId: "DALI-USB-0",
                PnpDeviceId: @"HID\VID_0681&PID_0049\6&23A1B2C&0&0000",
                Description: "İAC uyumlu satıcı tarafından tanımlanan cihaz",
                Manufacturer: "(Standart sistem aygıtları)")
        };

        var result = PortClassificationHelper.Classify(raw, new Dictionary<string, string>());

        var port = Assert.Single(result);
        Assert.Equal("DALI-USB-0", port.PortId);
        Assert.Equal(TransportKind.DaliBus, port.Kind);
        Assert.Equal(PortClassificationHelper.OsramDaliMagicVidPid, port.VidPid);
        Assert.Contains("OSRAM DALI magic", port.DisplayName, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("İAC uyumlu", port.DisplayName, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Classify_DuplicateUsbAndHidNodesForSingleDaliMagic_CollapsesIntoOnePreservingSerial()
    {
        var raw = new[]
        {
            new RawUsbPortDescriptor(
                PortId: "DALI-USB-0",
                PnpDeviceId: @"HID\VID_0681&PID_0049\6&23A1B2C&0&0000",
                Description: "İAC uyumlu satıcı tarafından tanımlanan cihaz",
                Manufacturer: "(Standart sistem aygıtları)"),
            new RawUsbPortDescriptor(
                PortId: "DALI-USB-1",
                PnpDeviceId: @"USB\VID_0681&PID_0049\0049170419121B34",
                Description: "USB Giriş Aygıtı",
                Manufacturer: "(Standart sistem aygıtları)")
        };

        var result = PortClassificationHelper.Classify(raw, new Dictionary<string, string>());

        var port = Assert.Single(result);
        Assert.Equal(TransportKind.DaliBus, port.Kind);
        Assert.Equal(PortClassificationHelper.OsramDaliMagicVidPid, port.VidPid);
        Assert.Contains("OSRAM DALI magic", port.DisplayName, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("0049170419121B34", port.DisplayName, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Classify_TwoDistinctOsramDaliMagicSerials_KeepsBothPorts()
    {
        var raw = new[]
        {
            new RawUsbPortDescriptor(
                PortId: "DALI-USB-0",
                PnpDeviceId: @"USB\VID_0681&PID_0049\0049170419121B34",
                Description: "OSRAM DALI magic",
                Manufacturer: "OSRAM"),
            new RawUsbPortDescriptor(
                PortId: "DALI-USB-1",
                PnpDeviceId: @"USB\VID_0681&PID_0049\0049170419121B99",
                Description: "OSRAM DALI magic",
                Manufacturer: "OSRAM"),
            new RawUsbPortDescriptor(
                PortId: "DALI-USB-2",
                PnpDeviceId: @"HID\VID_0681&PID_0049\6&23A1B2C&0&0000",
                Description: "HID-compliant vendor-defined device",
                Manufacturer: null)
        };

        var result = PortClassificationHelper.Classify(raw, new Dictionary<string, string>());

        Assert.Equal(2, result.Count);
        Assert.Contains(result, p => p.DisplayName.Contains("0049170419121B34", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result, p => p.DisplayName.Contains("0049170419121B99", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void MergePorts_ReplacesSyntheticDaliUsbWithRealAdapterId()
    {
        var winPorts = new[]
        {
            new DevicePortInfo(
                "DALI-USB-0",
                "DALI-USB-0 - OSRAM DALI magic [SN: 0049170419121B34]",
                TransportKind.DaliBus,
                PortClassificationHelper.OsramDaliMagicVidPid,
                "OSRAM DALI magic [SN: 0049170419121B34]",
                null)
        };

        var adapterPorts = new[]
        {
            new DevicePortInfo(
                "0049170419121B34",
                "DALI magic (0049170419121B34)",
                TransportKind.DaliBus,
                PortClassificationHelper.OsramDaliMagicVidPid,
                "DALI 2.1",
                "t4tp")
        };

        var merged = PortClassificationHelper.MergePorts(winPorts, adapterPorts, new Dictionary<string, string>());

        var port = Assert.Single(merged);
        Assert.Equal("0049170419121B34", port.PortId);
        Assert.Equal(TransportKind.DaliBus, port.Kind);
        Assert.Equal("t4tp", port.SuggestedBrandId);
    }

    [Fact]
    public void FormatActiveProgrammerBadge_DaliUsb_ReturnsOsramDaliMagic()
    {
        Assert.Equal(
            PortClassificationHelper.OsramDaliMagicDisplayName,
            VendorFileExtensionRouter.FormatActiveProgrammerBadge(null, ProgrammerHardwareKind.DaliUsb));
    }
}
