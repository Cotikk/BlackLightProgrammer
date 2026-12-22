using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;
using Xunit;

namespace BlackLightProgrammer.Core.Tests;

public sealed class VendorFileExtensionRouterTests
{
    [Theory]
    [InlineData("recipe.ssl", "sosen")]
    [InlineData("C:\\files\\driver.MDL", "sosen")]
    [InlineData("production.osrtup", "t4tp")]
    [InlineData("export.OSRTUX", "t4tp")]
    [InlineData("eum150.ini", "multiprog")]
    [InlineData("96W-okbles.trgf", "tridonic")]
    [InlineData("C:\\files\\driver.TRGF", "tridonic")]
    [InlineData("notes.txt", null)]
    [InlineData("", null)]
    public void ResolveBrandForFilePath_MapsSupportedVendorExtensions(string path, string? expectedBrand)
    {
        Assert.Equal(expectedBrand, VendorFileExtensionRouter.ResolveBrandForFilePath(path));
    }

    [Fact]
    public void FormatActiveProgrammerBadge_SupportsTridonic()
    {
        Assert.Equal("Tridonic", VendorFileExtensionRouter.FormatActiveProgrammerBadge("tridonic"));
        Assert.Equal("TRIDONIC", VendorFileExtensionRouter.FormatBrandBadge("tridonic"));
        Assert.Equal("Tridonic", VendorFileExtensionRouter.FormatBrandDisplayName("tridonic"));
    }

    [Fact]
    public void SelectSingleAutoConnectPort_IgnoresUnconfirmedComPortsAndRequiresExactlyOneConfirmed()
    {
        var com1 = new ProbedPortInfo(
            new DevicePortInfo("COM1", "Communications Port (COM1)", TransportKind.SerialCom, null, null, null),
            ProgrammerHardwareKind.Unknown,
            null,
            ["sosen", "multiprog", "t4tp"],
            IsConfirmedProgrammer: false);

        var prgMul2 = new ProbedPortInfo(
            new DevicePortInfo("COM4", "USB Serial Port (COM4)", TransportKind.SerialCom, "VID_0403&PID_6001", null, null),
            ProgrammerHardwareKind.InventronicsPrgMul2,
            "Inventronics PRG-MUL2",
            ["multiprog", "t4tp"],
            IsConfirmedProgrammer: true);

        var sosen = new ProbedPortInfo(
            new DevicePortInfo("COM7", "USB Serial Port (COM7)", TransportKind.SerialCom, "VID_0403&PID_6001", null, null),
            ProgrammerHardwareKind.SosenCom,
            "Sosen Programmer",
            ["sosen"],
            IsConfirmedProgrammer: true);

        // 0 confirmed -> null
        Assert.Null(VendorFileExtensionRouter.SelectSingleAutoConnectPort([com1]));

        // 1 confirmed + 1 unconfirmed COM1 -> selects PRG-MUL2
        var single = VendorFileExtensionRouter.SelectSingleAutoConnectPort([com1, prgMul2]);
        Assert.NotNull(single);
        Assert.Equal("COM4", single!.Port.PortId);

        // 2 confirmed -> null (never guesses between two programmers)
        Assert.Null(VendorFileExtensionRouter.SelectSingleAutoConnectPort([com1, prgMul2, sosen]));
    }

    [Fact]
    public void OrderCandidateBrands_PrioritizesRememberedThenBoundThenHardwareCandidates()
    {
        var registered = new[] { "sosen", "t4tp", "multiprog" };
        var prgMul2 = new ProbedPortInfo(
            new DevicePortInfo("COM4", "USB Serial Port (COM4)", TransportKind.SerialCom, null, null, SuggestedBrandId: "multiprog"),
            ProgrammerHardwareKind.InventronicsPrgMul2,
            "Inventronics PRG-MUL2",
            ["multiprog", "t4tp"],
            IsConfirmedProgrammer: true);

        var orderedWithRemembered = VendorFileExtensionRouter.OrderCandidateBrands(prgMul2, registered, preferredBrandId: "t4tp");
        Assert.Equal(["t4tp", "multiprog"], orderedWithRemembered);

        var orderedWithoutRemembered = VendorFileExtensionRouter.OrderCandidateBrands(prgMul2, registered, preferredBrandId: null);
        Assert.Equal(["multiprog", "t4tp"], orderedWithoutRemembered);
    }
}
