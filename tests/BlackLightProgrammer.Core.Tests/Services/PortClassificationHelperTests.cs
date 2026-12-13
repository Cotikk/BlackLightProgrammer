using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;
using Xunit;

namespace BlackLightProgrammer.Core.Tests.Services;

public class PortClassificationHelperTests
{
    [Fact]
    public void Classify_MatchesFtdiVidPidAndSavedBindingsWithoutOpeningPorts()
    {
        var rawPorts = new RawUsbPortDescriptor[]
        {
            new(
                PortId: "COM5",
                PnpDeviceId: @"USB\VID_0403&PID_6001\A50285BI",
                Description: "USB Serial Port (COM5)",
                Manufacturer: "FTDI"),
            new(
                PortId: "FEIG-USB-0",
                PnpDeviceId: @"USB\VID_0AB1&PID_0002\FEIG001",
                Description: "FEIG OBID ISC.MR102 NFC Reader",
                Manufacturer: "FEIG ELECTRONIC GmbH")
        };

        var savedBindings = new Dictionary<string, string>
        {
            ["COM5"] = "sosen"
        };

        var classified = PortClassificationHelper.Classify(rawPorts, savedBindings);

        Assert.Equal(2, classified.Count);

        var com5 = Assert.Single(classified, p => p.PortId == "COM5");
        Assert.Equal(TransportKind.SerialCom, com5.Kind);
        Assert.Equal("VID_0403&PID_6001", com5.VidPid);
        Assert.Equal("sosen", com5.SuggestedBrandId);
        Assert.False(string.IsNullOrWhiteSpace(com5.DisplayName));
        Assert.Contains("COM5", com5.DisplayName, StringComparison.OrdinalIgnoreCase);

        var feig = Assert.Single(classified, p => p.PortId == "FEIG-USB-0");
        Assert.Equal(TransportKind.FeigNfc, feig.Kind);
        Assert.Equal("VID_0AB1&PID_0002", feig.VidPid);
        Assert.Null(feig.SuggestedBrandId);
    }

    [Fact]
    public void Classify_UnknownGenericComPort_LeavesBrandNullWithoutProbing()
    {
        var rawPorts = new RawUsbPortDescriptor[]
        {
            new(
                PortId: "COM9",
                PnpDeviceId: @"ACPI\PNP0501\1",
                Description: "Communications Port (COM9)",
                Manufacturer: "(Standard port types)")
        };

        var savedBindings = new Dictionary<string, string>
        {
            ["COM5"] = "sosen"
        };

        var classified = PortClassificationHelper.Classify(rawPorts, savedBindings);

        var com9 = Assert.Single(classified);
        Assert.Equal("COM9", com9.PortId);
        Assert.Equal(TransportKind.SerialCom, com9.Kind);
        Assert.Null(com9.VidPid);
        Assert.Null(com9.SuggestedBrandId);
    }

    [Fact]
    public void Classify_SavedBindingLookup_IsCaseInsensitive()
    {
        var rawPorts = new RawUsbPortDescriptor[]
        {
            new(
                PortId: "COM7",
                PnpDeviceId: @"usb\vid_0403&pid_6015\FT1234",
                Description: "USB Serial Port",
                Manufacturer: "FTDI")
        };

        var savedBindings = new Dictionary<string, string>
        {
            ["com7"] = "t4tp"
        };

        var classified = PortClassificationHelper.Classify(rawPorts, savedBindings);

        var com7 = Assert.Single(classified);
        Assert.Equal("t4tp", com7.SuggestedBrandId);
        Assert.Equal("VID_0403&PID_6015", com7.VidPid);
    }

    [Fact]
    public void Classify_DaliAndBoundFeigDevices_ClassifyTransportsCorrectly()
    {
        var rawPorts = new RawUsbPortDescriptor[]
        {
            new(
                PortId: "FEIG-USB-0",
                PnpDeviceId: @"USB\VID_0AB1&PID_0004\9988",
                Description: "OBID classic-pro",
                Manufacturer: "FEIG"),
            new(
                PortId: "DALI-USB-0",
                PnpDeviceId: @"USB\VID_16D0&PID_0888\DM01",
                Description: "DALI Magic Interface",
                Manufacturer: "OSRAM")
        };

        var savedBindings = new Dictionary<string, string>
        {
            ["FEIG-USB-0"] = "t4tp"
        };

        var classified = PortClassificationHelper.Classify(rawPorts, savedBindings);

        var feig = Assert.Single(classified, p => p.PortId == "FEIG-USB-0");
        Assert.Equal(TransportKind.FeigNfc, feig.Kind);
        Assert.Equal("t4tp", feig.SuggestedBrandId);

        var dali = Assert.Single(classified, p => p.PortId == "DALI-USB-0");
        Assert.Equal(TransportKind.DaliBus, dali.Kind);
        Assert.Equal("VID_16D0&PID_0888", dali.VidPid);
        Assert.Null(dali.SuggestedBrandId);
    }

    [Fact]
    public void Classify_SkipsBlankPortsAndDeduplicatesCaseInsensitively()
    {
        var rawPorts = new RawUsbPortDescriptor[]
        {
            new("  ", null, null, null),
            new("COM5", @"USB\VID_0403&PID_6001\1", "USB Serial Port (COM5)", "FTDI"),
            new("com5", null, "Duplicate entry", null)
        };

        var classified = PortClassificationHelper.Classify(
            rawPorts,
            new Dictionary<string, string>());

        var com5 = Assert.Single(classified);
        Assert.Equal("COM5", com5.PortId);
        Assert.Equal("VID_0403&PID_6001", com5.VidPid);
    }

    [Fact]
    public void Classify_ParsesWindowsFtdiPlusSyntaxAndSerialNumber()
    {
        var rawPorts = new RawUsbPortDescriptor[]
        {
            new(
                PortId: "COM5",
                PnpDeviceId: @"FTDIBUS\VID_0403+PID_6001+AQ03N6GNA\0000",
                Description: "USB Serial Port (COM5)",
                Manufacturer: "FTDI"),
            new(
                PortId: "COM7",
                PnpDeviceId: @"FTDIBUS\VID_0403+PID_6001+AG0KWZSPA\0000",
                Description: "USB Serial Port (COM7)",
                Manufacturer: "FTDI")
        };

        var classified = PortClassificationHelper.Classify(rawPorts, new Dictionary<string, string>());

        Assert.Equal(2, classified.Count);

        var com5 = Assert.Single(classified, p => p.PortId == "COM5");
        Assert.Equal("VID_0403&PID_6001", com5.VidPid);
        Assert.Equal("USB Serial Port (COM5) [SN: AQ03N6GN]", com5.DisplayName);
        Assert.Null(com5.SuggestedBrandId);

        var com7 = Assert.Single(classified, p => p.PortId == "COM7");
        Assert.Equal("VID_0403&PID_6001", com7.VidPid);
        Assert.Equal("USB Serial Port (COM7) [SN: AG0KWZSP]", com7.DisplayName);
        Assert.Null(com7.SuggestedBrandId);
    }

    [Fact]
    public void MergePorts_PrefersRichWindowsFtdiInfo_AndDoesNotLabelUnboundComAsSosen()
    {
        var windowsPorts = PortClassificationHelper.Classify(
            [
                new("COM5", @"FTDIBUS\VID_0403+PID_6001+AQ03N6GNA\0000", "USB Serial Port (COM5)", "FTDI"),
                new("COM7", @"FTDIBUS\VID_0403+PID_6001+AG0KWZSPA\0000", "USB Serial Port (COM7)", "FTDI")
            ],
            new Dictionary<string, string>());

        var adapterPorts = new DevicePortInfo[]
        {
            new("COM5", "COM5", TransportKind.SerialCom, null, "Serial COM Port", null),
            new("COM7", "COM7", TransportKind.SerialCom, null, "Serial COM Port", null),
            new("HID-DALI-0", "Sosen USB HID (HID-DALI-0)", TransportKind.DaliBus, "VID_5359&PID_0051", "Sosen UsbHid (VID_5359&PID_0051)", "sosen")
        };

        var merged = PortClassificationHelper.MergePorts(
            windowsPorts,
            adapterPorts,
            new Dictionary<string, string> { ["COM7"] = "t4tp" });

        Assert.Equal(3, merged.Count);

        var com5 = Assert.Single(merged, p => p.PortId == "COM5");
        Assert.Equal("USB Serial Port (COM5) [SN: AQ03N6GN]", com5.DisplayName);
        Assert.Equal("VID_0403&PID_6001", com5.VidPid);
        Assert.Null(com5.SuggestedBrandId);

        var com7 = Assert.Single(merged, p => p.PortId == "COM7");
        Assert.Equal("USB Serial Port (COM7) [SN: AG0KWZSP]", com7.DisplayName);
        Assert.Equal("VID_0403&PID_6001", com7.VidPid);
        Assert.Equal("t4tp", com7.SuggestedBrandId);

        var hid = Assert.Single(merged, p => p.PortId == "HID-DALI-0");
        Assert.Equal("sosen", hid.SuggestedBrandId);
    }
}
