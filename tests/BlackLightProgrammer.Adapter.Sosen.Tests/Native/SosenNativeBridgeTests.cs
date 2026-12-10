using System.IO;
using System.Runtime.InteropServices;
using BlackLightProgrammer.Adapter.Sosen.Native;
using BlackLightProgrammer.Core.Models;
using Xunit;
using Xunit.Abstractions;

namespace BlackLightProgrammer.Adapter.Sosen.Tests.Native;

[Collection("SosenNative")]
public sealed class SosenNativeBridgeTests(ITestOutputHelper output)
{
    [Fact]
    public void ErrorCodes_MatchHeaderDefinitions()
    {
        Assert.Contains("NoError", SosenErrorCodes.DescribeError(0), StringComparison.Ordinal);
        Assert.Contains("InvalidCrc", SosenErrorCodes.DescribeError(9007), StringComparison.Ordinal);
        Assert.Contains("BuildRequestFailed", SosenErrorCodes.DescribeError(9037), StringComparison.Ordinal);
        Assert.Contains("UnkownError", SosenErrorCodes.DescribeError(9999), StringComparison.Ordinal);
        Assert.Contains("DeviceOpenFailed", SosenErrorCodes.DescribeError(90018), StringComparison.Ordinal);

        Assert.Contains("DeviceOpenSucceed", SosenErrorCodes.DescribeEvent(8000), StringComparison.Ordinal);
        Assert.Contains("LedDriverReadSucceed", SosenErrorCodes.DescribeEvent(8013), StringComparison.Ordinal);
        Assert.Contains("DecodeLedDriverWriteFailed", SosenErrorCodes.DescribeEvent(8027), StringComparison.Ordinal);
        Assert.Contains("Unkown", SosenErrorCodes.DescribeEvent(8999), StringComparison.Ordinal);
        Assert.Contains("1700", SosenErrorCodes.DescribeEvent(1700), StringComparison.Ordinal);
        Assert.Contains("UnknownError", SosenErrorCodes.DescribeError(123456), StringComparison.Ordinal);
        Assert.Contains("UnknownEvent", SosenErrorCodes.DescribeEvent(123456), StringComparison.Ordinal);

        Assert.True(SosenErrorCodes.IsFailureEvent(8014));
        Assert.False(SosenErrorCodes.IsFailureEvent(8013));
        Assert.True(SosenErrorCodes.IsKnownErrorCode(9007));
        Assert.False(SosenErrorCodes.IsKnownErrorCode(123456));
    }

    [Fact]
    public void BridgeGuards_ThrowCleanlyBeforeInitializeAndAfterDispose()
    {
        var bridge = new SosenNativeBridge();
        Assert.Throws<InvalidOperationException>(() => bridge.GetSdkVersion());
        Assert.Throws<InvalidOperationException>(() => bridge.ListCatalogModels());
        Assert.Throws<ArgumentException>(() => bridge.SetModelBuffer(new byte[16]));

        bridge.Dispose();
        bridge.Dispose(); // Idempotent dispose

        Assert.Throws<ObjectDisposedException>(() => bridge.GetSdkVersion());
    }

    [Fact]
    public void CapturePacketLayout_IsExact1041BytesAndMarshalsFrame()
    {
        Assert.Equal(1041, Marshal.SizeOf<SosenCapturePacket>());

        var ptr = Marshal.AllocHGlobal(1041);
        try
        {
            var zeroBytes = new byte[1041];
            Marshal.Copy(zeroBytes, 0, ptr, zeroBytes.Length);

            Marshal.WriteByte(ptr, 0x00, 1); // TX
            Marshal.WriteInt32(ptr, 0x01, 0x11223344);
            Marshal.WriteInt64(ptr, 0x05, 1700000000L);
            Marshal.WriteInt32(ptr, 0x0D, 4);
            Marshal.Copy(new byte[] { 0xAA, 0x55, 0x0D, 0x0A }, 0, ptr + 0x11, 4);

            CaptureFrameEntry entry = SosenNativeBridge.MarshalCapturePacket(ptr, "SerialCom");

            Assert.Equal("sosen", entry.BrandId);
            Assert.Equal(CaptureDirection.Tx, entry.Direction);
            Assert.Equal("SerialCom", entry.Transport);
            Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000000L), entry.TimestampUtc);
            Assert.Equal("AA 55 0D 0A", entry.HexPayload);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    [Fact]
    public void Initialize_MissingPayloadFiles_ReturnsDiagnosticsWithoutDllNotFound()
    {
        var emptyDir = Path.Combine(Path.GetTempPath(), "blp-missing-sosen-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(emptyDir);
        try
        {
            using var bridge = new SosenNativeBridge();
            SosenInitResult result = bridge.Initialize(emptyDir);

            Assert.False(result.Success);
            Assert.False(bridge.IsInitialized);
            Assert.Contains("Programmer3.dll", result.MissingFiles);
            Assert.Contains("sqlite3mc.dll", result.MissingFiles);
            Assert.NotNull(result.ErrorMessage);
            Assert.Contains("Programmer3.dll", result.ErrorMessage, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(emptyDir, recursive: true);
        }
    }

    [Fact]
    public void LiveDllSmoke_InitAndLoadModelCatalog_WithoutHardware()
    {
        string payloadRoot = SosenPayloadLocator.ResolveDefaultPayloadRoot();
        PayloadValidationResult validation = SosenPayloadLocator.Validate(payloadRoot);
        Assert.True(validation.IsValid, SosenPayloadLocator.FormatValidationError(validation));

        using var bridge = new SosenNativeBridge();
        SosenInitResult init = bridge.Initialize(payloadRoot);

        Assert.True(init.Success, init.ErrorMessage);
        Assert.True(bridge.IsInitialized);
        string sdkVersion = bridge.GetSdkVersion();
        Assert.False(string.IsNullOrWhiteSpace(sdkVersion));
        output.WriteLine($"SDK Version: {sdkVersion}");
        output.WriteLine($"Default PortTypeIndex={bridge.GetPortTypeIndex()}, CommSpeedIndex={bridge.GetCommSpeedIndex()}");

        IReadOnlyList<SosenModelEntry> models = bridge.ListCatalogModels();
        Assert.NotEmpty(models);
        output.WriteLine($"Catalog Count: {models.Count}");

        foreach (var grp in models.GroupBy(m => (m.FileName, m.Version)))
        {
            var sample = grp.First();
            output.WriteLine($"  DB={grp.Key.FileName} Ver={grp.Key.Version} Count={grp.Count()} Sample={sample.ModelName} Desc='{sample.Description}' Tb=({sample.TbId0},{sample.TbId1},{sample.TbId2},{sample.TbId3})");
        }

        var daliTagged = models.Where(m =>
            m.ModelName.Contains("DALI", StringComparison.OrdinalIgnoreCase) ||
            m.Description.Contains("DALI", StringComparison.OrdinalIgnoreCase) ||
            m.FileName.Contains("DALI", StringComparison.OrdinalIgnoreCase) ||
            m.FileName.Contains("VD4", StringComparison.OrdinalIgnoreCase) ||
            m.Version is "211" or "212").Take(5).ToList();
        foreach (var d in daliTagged)
        {
            output.WriteLine($"  DALI/VD4 candidate [{d.Index}]: {d.ModelName} ({d.FileName}, ver={d.Version}, desc='{d.Description}')");
        }

        Assert.NotEmpty(daliTagged);

        SosenModelEntry standardModel = models.First(m => m.IsFileTypeValid && m.Version == "20001");
        Assert.True(bridge.LoadCatalogModel(standardModel.Index));
        Assert.True(bridge.IsModelValid());
        Assert.True(bridge.IsParameterValid());

        string activeModelName = bridge.GetParameterString(0, 1);
        Assert.False(string.IsNullOrWhiteSpace(activeModelName));

        int channelsMilli = bridge.GetParameterInt(0, 3);
        Assert.True(channelsMilli >= 1000, $"Expected Channels >= 1000 milli-units, got {channelsMilli}.");

        // Load a DALI-capable VD4 model (Protocol 212 / 0xD4) via SelectModel and verify DALI fields + parameter round-trip.
        SosenModelEntry daliModel = models.First(m => m.IsFileTypeValid && m.FileName.Equals("DBase_VD4.db", StringComparison.OrdinalIgnoreCase));
        Assert.True(bridge.SelectModel(daliModel.ModelName));
        Assert.True(bridge.IsModelValid());
        var (daliModelBuf, modelTbId) = bridge.GetModelBufferWithTbId();
        Assert.Equal(22310, daliModelBuf.Length);
        output.WriteLine($"Loaded DALI/VD4 '{bridge.GetParameterString(0, 1)}': TbId={modelTbId}, DaliEnableByte={daliModelBuf[0x42f]}, Current={bridge.GetParameterInt(0, 16)}, DaliAddr={bridge.GetParameterInt(0, 1009)}, Ddid={bridge.GetParameterU32(0, 1012)}");

        // Exercise GetChannelParameter/SetChannelParameter + SaveModelFile + OpenModelFileW (including UTF-16 Unicode path)
        int originalCurrent = bridge.GetParameterInt(0, 16);
        int editedCurrent = originalCurrent == 700 ? 750 : 700;
        Assert.True(bridge.SetParameterInt(0, 16, editedCurrent));
        Assert.Equal(editedCurrent, bridge.GetParameterInt(0, 16));

        string suggestedName = bridge.PrepareSaveModelFileName();
        output.WriteLine($"PrepareSaveModelFileName: '{suggestedName}'");

        string tempWorkDir = Path.Combine(Path.GetTempPath(), "blp-sosen-io-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempWorkDir);
        try
        {
            string asciiSavePath = Path.Combine(tempWorkDir, "edited_model.ssl");
            Assert.True(bridge.SaveModelFile(asciiSavePath));
            Assert.True(File.Exists(asciiSavePath));

            string unicodeDir = Path.Combine(tempWorkDir, "Örnek_Şube");
            Directory.CreateDirectory(unicodeDir);
            string unicodeModelPath = Path.Combine(unicodeDir, "edited_model_ğüş.ssl");
            File.Copy(asciiSavePath, unicodeModelPath, overwrite: true);

            // Reset active model back to original before reopening from Unicode path
            Assert.True(bridge.LoadCatalogModel(standardModel.Index));
            Assert.Equal(0, bridge.OpenModelFile(Path.Combine(unicodeDir, "missing_does_not_exist.ssl")));

            int openResult = bridge.OpenModelFile(unicodeModelPath);
            output.WriteLine($"OpenModelFileW(unicode) returned {openResult}, Model='{bridge.GetParameterString(0, 1)}', Current={bridge.GetParameterInt(0, 16)}");
            Assert.True(openResult > 0);
            Assert.Equal(editedCurrent, bridge.GetParameterInt(0, 16));

            // SaveModelFile natively uses ANSI LPStr; saving to non-ACP path (CJK + Turkish) must still succeed cleanly.
            string nonAcpUnicodePath = Path.Combine(unicodeDir, "测试_ğüş_model.ssl");
            Assert.True(bridge.SaveModelFile(nonAcpUnicodePath));
            Assert.True(File.Exists(nonAcpUnicodePath));
            Assert.True(bridge.LoadCatalogModel(standardModel.Index));
            Assert.True(bridge.OpenModelFile(nonAcpUnicodePath) > 0);
            Assert.Equal(editedCurrent, bridge.GetParameterInt(0, 16));
        }
        finally
        {
            Directory.Delete(tempWorkDir, recursive: true);
        }

        // Probe Nick / PickTemperature offline behavior
        byte[] nickBuf = bridge.GetNickBuffer();
        Assert.Equal(521, nickBuf.Length);
        byte[] pickTempBuf = bridge.PickTemperatureBuffer();
        Assert.Equal(149, pickTempBuf.Length);
        output.WriteLine($"Nick[0]={nickBuf[0]}, NickSlot0Valid={nickBuf[1]}");

        // Offline port enumeration should succeed cleanly without hardware attached.
        IReadOnlyList<SosenPortEntry> ports = bridge.EnumeratePorts();
        Assert.NotNull(ports);
        output.WriteLine($"Enumerated ports: {ports.Count}");
        foreach (var p in ports)
        {
            output.WriteLine($"  Port[{p.Index}]: '{p.Name}' class={p.PortClass} transport={p.Transport}");
        }
    }
}
