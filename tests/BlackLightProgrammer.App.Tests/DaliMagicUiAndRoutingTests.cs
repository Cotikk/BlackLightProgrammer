using System.IO;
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

        vm.ConnectedTransport = TransportKind.FeigNfc;
        Assert.False(vm.SupportsProgrammerMemory);
        Assert.False(vm.IsDaliMagicConnected);
    }

    [Fact]
    public void DeviceBarViewModel_SetPorts_FeigNfc_IncludesAllCandidatesAndHidesProgrammerMemory()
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

        var feigPort = new DevicePortInfo(
            PortId: "FEIG-USB-0",
            DisplayName: "FEIG ID CPR30-USB",
            Kind: TransportKind.FeigNfc,
            VidPid: "VID_0AB1",
            HardwareDescription: "FEIG USB",
            SuggestedBrandId: null);

        vm.SetPorts([feigPort]);

        var selected = Assert.Single(vm.Ports);
        Assert.Equal(["tridonic", "multiprog", "t4tp", "sosen"], selected.Probed.CandidateBrandIds);
        Assert.False(vm.SupportsProgrammerMemory);
    }

    [Fact]
    public async Task DeviceRouterService_FeigNfc_PrioritizesMultiProgBeforeT4tp()
    {
        var router = new DeviceRouterService();
        var feigPort = new DevicePortInfo(
            PortId: "FEIG-USB-0",
            DisplayName: "FEIG ID CPR30-USB",
            Kind: TransportKind.FeigNfc,
            VidPid: "VID_0AB1",
            HardwareDescription: "FEIG USB",
            SuggestedBrandId: null);

        var probed = await router.DiscoverAndProbePortsAsync(
            [feigPort],
            connectedPortId: null,
            forceReprobeUnconnected: false);

        var single = Assert.Single(probed);
        Assert.Equal(["tridonic", "multiprog", "t4tp", "sosen"], single.CandidateBrandIds);
        var ordered = router.GetOrderedCandidates(single, ["sosen", "t4tp", "multiprog", "tridonic"]);
        Assert.Equal(["tridonic", "multiprog", "t4tp", "sosen"], ordered);
    }

    [Fact]
    public void LocalizationDictionaries_ContainAllWaitForDriverReadKeys()
    {
        var repoRoot = FindRepoRoot();
        var tr = File.ReadAllText(Path.Combine(repoRoot, "src", "BlackLightProgrammer.App", "Resources", "Strings.tr-TR.xaml"));
        var en = File.ReadAllText(Path.Combine(repoRoot, "src", "BlackLightProgrammer.App", "Resources", "Strings.en-US.xaml"));

        string[] requiredKeys =
        [
            "Str_CancelWaitRead",
            "Str_ReadingDriver",
            "Str_StatusReadCancelled",
            "Str_WaitReadDaliFormat",
            "Str_WaitReadDaliRetryFormat",
            "Str_WaitReadNfcFormat",
            "Str_WaitReadNfcRetryFormat",
            "Str_WaitReadGenericFormat",
            "Str_WaitReadGenericRetryFormat",
            "Str_WaitReadDetectedFormat",
            "Str_WaitReadDetectedGeneric"
        ];

        foreach (var key in requiredKeys)
        {
            Assert.Contains($"x:Key=\"{key}\"", tr, StringComparison.Ordinal);
            Assert.Contains($"x:Key=\"{key}\"", en, StringComparison.Ordinal);
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i <= 8 && dir is not null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "BlackLightProgrammer.sln")))
            {
                return dir.FullName;
            }
        }

        throw new DirectoryNotFoundException("Repository root not found.");
    }
}
