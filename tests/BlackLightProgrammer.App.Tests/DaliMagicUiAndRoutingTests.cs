using BlackLightProgrammer.App.Services;
using BlackLightProgrammer.App.ViewModels;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;
using Xunit;

namespace BlackLightProgrammer.App.Tests;

public class DaliMagicUiAndRoutingTests
{
    [Fact]
    public async Task DeviceRouterService_OsramDaliMagic_ReturnsConfirmedT4tpDaliUsb()
    {
        var router = new DeviceRouterService();
        var port = new DevicePortInfo(
            PortId: "DALI-USB-0",
            DisplayName: "DALI-USB-0 - OSRAM DALI magic [SN: 0049170419121B34]",
            Kind: TransportKind.DaliBus,
            VidPid: PortClassificationHelper.OsramDaliMagicVidPid,
            HardwareDescription: "OSRAM DALI magic [SN: 0049170419121B34]",
            SuggestedBrandId: null);

        var probed = await router.DiscoverAndProbePortsAsync([port], connectedPortId: null, forceReprobeUnconnected: false);

        var item = Assert.Single(probed);
        Assert.Equal(ProgrammerHardwareKind.DaliUsb, item.HardwareKind);
        Assert.Equal(PortClassificationHelper.OsramDaliMagicDisplayName, item.FriendlyProgrammerLabel);
        Assert.True(item.IsConfirmedProgrammer);
        Assert.Equal(["t4tp"], item.CandidateBrandIds);
    }

    [Fact]
    public void DeviceBarViewModel_SupportsProgrammerMemory_HiddenForDaliBus_ShownForSerialCom()
    {
        var vm = new DeviceBarViewModel
        {
            ActiveCapabilities = new AdapterCapabilities(
                BrandId: "t4tp",
                DisplayName: "Inventronics T4TP",
                Transports: [TransportKind.SerialCom, TransportKind.FeigNfc, TransportKind.DaliBus],
                SupportsDriverReadWrite: true,
                SupportsProgrammerMemory: true,
                SupportsReadbackVerify: true,
                SupportsVendorFileImport: true,
                SupportsVendorFileExport: true,
                SupportsRawCapture: true,
                VendorFileExtensions: [".osrtup", ".osrtur"])
        };

        vm.IsConnected = true;
        vm.ConnectedTransport = TransportKind.DaliBus;
        Assert.False(vm.SupportsProgrammerMemory);
        Assert.True(vm.IsDaliMagicConnected);

        vm.ConnectedTransport = TransportKind.SerialCom;
        Assert.True(vm.SupportsProgrammerMemory);
        Assert.False(vm.IsDaliMagicConnected);
    }
}
