using System.IO;
using System.Text;
using System.Text.Json;
using BlackLightProgrammer.Adapter.Tridonic;
using BlackLightProgrammer.Adapter.Tridonic.Catalog;
using BlackLightProgrammer.Adapter.Tridonic.Codec;
using BlackLightProgrammer.Adapter.Tridonic.Mapping;
using BlackLightProgrammer.Adapter.Tridonic.Protocol;
using BlackLightProgrammer.Adapter.Tridonic.Runtime;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Rpc;
using Xunit;

namespace BlackLightProgrammer.Adapter.Tridonic.Tests;

public sealed class TridonicAdapterTests
{
    private const string SampleTagUid = "E0022467E9A5964D";
    private const ulong SampleGtin = 9006210742038UL;
    private const string SampleOrderNr = "28003512";

    // Exact bytes captured from real Wireshark session with Tridonic LCI 150/500-850/230 flexC NF h28 EXC3:
    private static readonly byte[] WiresharkCc = Convert.FromHexString("E1423F01");
    private static readonly byte[] WiresharkNdef = Convert.FromHexString("0311D1010D5501747269646F6E69632E636F6DFE");
    private static readonly byte[] WiresharkTrdsh = Convert.FromHexString("007800FFFF000100");
    private static readonly byte[] WiresharkDeviceData = Convert.FromHexString("000830EBFDF7165805470100851200000089810809000000");
    private static readonly byte[] WiresharkWrite500Ma = Convert.FromHexString("01014C4D0315040401F40104169A1300");

    private static string? TryFindSampleTrgf(TridonicPayloadPaths paths)
    {
        var candidate = Path.GetFullPath(Path.Combine(paths.VendorRoot, "..", "samples", "tridonic", "96W-okbles.trgf"));
        return File.Exists(candidate) ? candidate : null;
    }

    [Fact]
    public void CatalogStore_Loads606Models_AndResolvesWiresharkGtin()
    {
        if (!TridonicPayloadLocator.TryResolve(out var paths) || paths is null)
        {
            return;
        }

        var tempCache = Path.Combine(Path.GetTempPath(), $"blp-trid-cat-{Guid.NewGuid():N}");
        try
        {
            var rt = TridonicVendorRuntime.GetOrLoad(paths);
            var catalog = new TridonicCatalogStore(rt, tempCache);

            Assert.True(catalog.Models.Count >= 600, $"Expected >=600 Tridonic models, got {catalog.Models.Count}.");

            var model = catalog.TryFindByGtin(SampleGtin);
            Assert.NotNull(model);
            Assert.Equal(SampleOrderNr, model.ModelId);
            Assert.Equal("LCI 150/500-850/230 flexC NF h28 EXC3", model.ModelName);
            Assert.Equal(3, model.NfcType);
        }
        finally
        {
            if (Directory.Exists(tempCache))
            {
                Directory.Delete(tempCache, recursive: true);
            }
        }
    }

    [Fact]
    public void TrgfCodec_RoundTripsSampleFile_AndProducesExactWiresharkPayload()
    {
        if (!TridonicPayloadLocator.TryResolve(out var paths) || paths is null)
        {
            return;
        }

        var sampleTrgf = TryFindSampleTrgf(paths);
        if (sampleTrgf is null)
        {
            return;
        }

        var tempDir = Path.Combine(Path.GetTempPath(), $"blp-trid-trgf-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var rt = TridonicVendorRuntime.GetOrLoad(paths);
            var catalog = new TridonicCatalogStore(rt, Path.Combine(tempDir, "cache"));
            var codec = new TridonicTrgfCodec(rt);
            var protocol = new TridonicNfcProtocol(rt, catalog, codec);

            // 1. Read & verify metadata
            var meta = codec.ReadTrgfWithMetadata(sampleTrgf);
            Assert.Equal(SampleOrderNr, meta.OrderNr);
            Assert.Equal(SampleGtin, meta.PrimaryGtin);

            var model = catalog.TryFindByGtin(SampleGtin)!;
            var schema = TridonicSchemaMapper.BuildSchema(model, meta.DeviceDataVm, "TRGF", meta.FirmwareVersion);

            Assert.True(schema.SupportsPartialProgramming);
            Assert.Contains(schema.GroupMetadata!, g => g.FeatureCode == "cur");
            var currentParam = schema.Parameters.First(p => p.Key == TridonicSchemaMapper.KeyOutputCurrentMa);
            Assert.Equal(500, currentParam.DefaultValue.NumberValue);
            Assert.Equal(500, currentParam.Min);
            Assert.Equal(850, currentParam.Max);

            // 2. Verify bit-for-bit parity with real Wireshark capture!
            var identity = new TridonicTagIdentityInfo(
                TagUidHex: SampleTagUid,
                Gtin: SampleGtin,
                FirmwareVersion: "0.8.7",
                HardwareVersion: "0.0.0",
                Batch: "0147055816",
                SerialNumber: "128500",
                NfcType: 3,
                HeaderLayoutVersion: 0,
                BlockLayoutVersion: 0,
                TransferBufferStartBlock: 0x0040,
                TransferBufferLengthBlocks: 4,
                IsOverV318: false,
                Model: model);

            var encoded = protocol.BuildTransferBufferPayload(meta.DeviceDataVm, identity, capture: null);
            Assert.Equal(WiresharkWrite500Ma, encoded);

            // 3. Round-trip export with modified current (650 mA) and re-import
            var snapshot = TridonicSchemaMapper.BuildSnapshotFromDeviceData(model, schema, meta.DeviceDataVm);
            var modifiedValues = new Dictionary<string, ParameterValue>(snapshot.Values)
            {
                [TridonicSchemaMapper.KeyOutputCurrentMa] = ParameterValue.FromNumber(650)
            };
            var modifiedSnapshot = snapshot with { Values = modifiedValues };
            var vmClone = catalog.CloneDeviceDataVm(meta.DeviceDataVm);
            TridonicSchemaMapper.ApplySnapshotToDeviceData(vmClone, schema, modifiedSnapshot);

            var exportedPath = Path.Combine(tempDir, "exported-650mA.trgf");
            codec.WriteTrgf(exportedPath, vmClone);
            Assert.True(File.Exists(exportedPath));

            var reimported = codec.ReadTrgfWithMetadata(exportedPath);
            var reSchema = TridonicSchemaMapper.BuildSchema(model, reimported.DeviceDataVm, "TRGF", reimported.FirmwareVersion);
            var reCurrent = reSchema.Parameters.First(p => p.Key == TridonicSchemaMapper.KeyOutputCurrentMa);
            Assert.Equal(650, reCurrent.DefaultValue.NumberValue);

            var encoded650 = protocol.BuildTransferBufferPayload(reimported.DeviceDataVm, identity, capture: null);
            Assert.True(TridonicNfcProtocol.TryExtractLedCurrentMa(encoded650, out var decodedMa));
            Assert.Equal(650, decodedMa);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Protocol_ReadProbeWriteAndVerify_WithExactWiresharkFrames()
    {
        if (!TridonicPayloadLocator.TryResolve(out var paths) || paths is null)
        {
            return;
        }

        var sampleTrgf = TryFindSampleTrgf(paths);
        if (sampleTrgf is null)
        {
            return;
        }

        var tempCache = Path.Combine(Path.GetTempPath(), $"blp-trid-proto-{Guid.NewGuid():N}");
        try
        {
            var rt = TridonicVendorRuntime.GetOrLoad(paths);
            var catalog = new TridonicCatalogStore(rt, tempCache);
            var codec = new TridonicTrgfCodec(rt);
            var meta = codec.ReadTrgfWithMetadata(sampleTrgf);
            catalog.RegisterCachedTrgf(sampleTrgf, meta.OrderNr, meta.PrimaryGtin, meta.RelatedGtins, meta.RelatedOrderNrs);
            var protocol = new TridonicNfcProtocol(rt, catalog, codec);

            var bridge = new FakeTridonicNfcBridge();
            bridge.SetWiresharkTridonicTag(WiresharkWrite500Ma);

            // Probe present
            var probe = await protocol.ProbeDriverPresenceAsync(bridge, SampleOrderNr);
            Assert.True(probe.IsPresent);
            Assert.Equal("tridonic", probe.BrandId);
            Assert.Equal(SampleOrderNr, probe.ModelId);
            Assert.Equal(SampleTagUid, probe.UniqueId);
            Assert.Equal(250, probe.RecommendedPollDelayMs);

            // Read driver
            var (readSnapshot, schema) = await protocol.ReadDriverAsync(bridge, capture: null);
            Assert.True(readSnapshot.IsFromLiveRead);
            Assert.Equal(SampleOrderNr, readSnapshot.ModelId);
            Assert.Equal(500, readSnapshot.Values[TridonicSchemaMapper.KeyOutputCurrentMa].NumberValue);
            Assert.Equal(SampleTagUid, readSnapshot.Values[TridonicSchemaMapper.KeyNfcUid].StringValue);
            Assert.Equal("0.8.9", readSnapshot.Values[TridonicSchemaMapper.KeyFirmwareVersion].StringValue);
            Assert.Equal(1, bridge.SuccessSignals);

            // Write 500 mA -> exact Wireshark payload + readback verify
            var model = catalog.TryFindByGtin(SampleGtin)!;
            await protocol.WriteDriverAsync(bridge, model, schema, readSnapshot, capture: null);
            Assert.Equal(0x0040u, bridge.LastWriteStartBlock);
            Assert.Equal(WiresharkWrite500Ma, bridge.LastWriteBytes);
            Assert.Equal(2, bridge.SuccessSignals);

            // Readback corruption must fail and signal error
            bridge.CorruptNextReadback = true;
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                protocol.WriteDriverAsync(bridge, model, schema, readSnapshot, capture: null));
            Assert.Equal(1, bridge.ErrorSignals);

            // Wrong model mismatch must fail before writing
            var wrongModel = catalog.Models.First(m => m.Gtin != SampleGtin && m.Gtin > 0);
            var prevWriteCount = bridge.WriteCallCount;
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                protocol.WriteDriverAsync(bridge, wrongModel, schema, readSnapshot, capture: null));
            Assert.Equal(prevWriteCount, bridge.WriteCallCount);

            // Non-Tridonic tag must be rejected cleanly (Stage 2 fast fail)
            bridge.SetNonTridonicTag();
            var nonTridonicProbe = await protocol.ProbeDriverPresenceAsync(bridge, null);
            Assert.False(nonTridonicProbe.IsPresent);

            // Empty pad
            bridge.TagPresent = false;
            var emptyProbe = await protocol.ProbeDriverPresenceAsync(bridge, null);
            Assert.False(emptyProbe.IsPresent);
        }
        finally
        {
            if (Directory.Exists(tempCache))
            {
                Directory.Delete(tempCache, recursive: true);
            }
        }
    }

    [Fact]
    public async Task AdapterServer_HandlesCapabilitiesListImportReadAndWrite()
    {
        if (!TridonicPayloadLocator.TryResolve(out var paths) || paths is null)
        {
            return;
        }

        var sampleTrgf = TryFindSampleTrgf(paths);
        if (sampleTrgf is null)
        {
            return;
        }

        var bridge = new FakeTridonicNfcBridge();
        bridge.SetWiresharkTridonicTag(WiresharkWrite500Ma);

        var requests = new[]
        {
            JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "1", method = "adapter.getCapabilities" }),
            JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "2", method = "adapter.listModels" }),
            JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "3", method = "adapter.importVendorFile", @params = new { path = sampleTrgf } }),
            JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "4", method = "adapter.connect", @params = new { portId = "CPR30-7806266", transportKind = "FeigNfc" } }),
            JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "5", method = "adapter.readDriver" })
        };

        using var reader = new StringReader(string.Join('\n', requests.Select(r => JsonRpcLineChannel.ProtocolPrefix + r)) + "\n");
        var outSb = new StringBuilder();
        using var writer = new StringWriter(outSb);
        var channel = new JsonRpcLineChannel(reader, writer);

        await using (var server = new TridonicAdapterServer(channel, paths.VendorRoot, _ => bridge))
        {
            await server.RunAsync();
        }

        var lines = outSb.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var responses = lines
            .Where(l => l.StartsWith(JsonRpcLineChannel.ProtocolPrefix, StringComparison.Ordinal))
            .Select(l => JsonDocument.Parse(l[JsonRpcLineChannel.ProtocolPrefix.Length..]))
            .Where(d => d.RootElement.TryGetProperty("id", out _))
            .ToDictionary(d => d.RootElement.GetProperty("id").GetString()!, d => d);

        try
        {
            Assert.Equal("tridonic", responses["1"].RootElement.GetProperty("result").GetProperty("brandId").GetString());
            Assert.True(responses["2"].RootElement.GetProperty("result").GetArrayLength() >= 600);
            Assert.Equal(SampleOrderNr, responses["3"].RootElement.GetProperty("result").GetProperty("modelId").GetString());
            Assert.True(responses["4"].RootElement.GetProperty("result").GetProperty("connected").GetBoolean());
            Assert.Equal(SampleOrderNr, responses["5"].RootElement.GetProperty("result").GetProperty("modelId").GetString());
        }
        finally
        {
            foreach (var d in responses.Values)
            {
                d.Dispose();
            }
        }
    }

    private sealed class FakeTridonicNfcBridge : ITridonicNfcBridge
    {
        private readonly Dictionary<uint, byte[]> _blocks = new();

        public bool TagPresent { get; set; } = true;
        public bool CorruptNextReadback { get; set; }
        public int SuccessSignals { get; private set; }
        public int ErrorSignals { get; private set; }
        public int WriteCallCount { get; private set; }
        public uint LastWriteStartBlock { get; private set; }
        public byte[] LastWriteBytes { get; private set; } = Array.Empty<byte>();

        public void SetWiresharkTridonicTag(byte[] transferBuffer)
        {
            TagPresent = true;
            _blocks.Clear();
            SetMemory(0x0000, WiresharkCc);
            SetMemory(0x0001, WiresharkNdef);
            SetMemory(0x0006, WiresharkTrdsh);
            SetMemory(0x0008, WiresharkDeviceData);
            SetMemory(0x0040, transferBuffer);
        }

        public void SetNonTridonicTag()
        {
            TagPresent = true;
            _blocks.Clear();
            SetMemory(0x0000, WiresharkCc);
            SetMemory(0x0001, Encoding.ASCII.GetBytes("http://example.com  "));
        }

        public IReadOnlyList<DevicePortInfo> DiscoverReaders() =>
            [new DevicePortInfo("CPR30-7806266", "ID CPR30-USB (7806266)", TransportKind.FeigNfc, "VID_0AB1", "FEIG ID CPR30-USB", null)];

        public void ConnectReader(string portId, Action<string>? log = null) => log?.Invoke($"Connected fake {portId}");

        public void DisconnectReader() { }

        public IReadOnlyList<string> InventoryTags() => TagPresent ? [SampleTagUid] : Array.Empty<string>();

        public byte[] ReadBlocks(string tagUidHex, uint startBlock, uint blockCount)
        {
            var result = new byte[blockCount * 4];
            for (uint i = 0; i < blockCount; i++)
            {
                if (_blocks.TryGetValue(startBlock + i, out var blk))
                {
                    Array.Copy(blk, 0, result, (int)(i * 4), Math.Min(4, blk.Length));
                }
            }

            if (CorruptNextReadback && startBlock == 0x0040)
            {
                CorruptNextReadback = false;
                result[0] ^= 0xFF;
            }

            return result;
        }

        public void WriteBlocks(string tagUidHex, uint startBlock, byte[] data)
        {
            WriteCallCount++;
            LastWriteStartBlock = startBlock;
            LastWriteBytes = data.ToArray();
            SetMemory(startBlock, data);
        }

        public void UnlockPwm(string tagUidHex) { }
        public void LockPwm() { }
        public void SignalSuccess() => SuccessSignals++;
        public void SignalError() => ErrorSignals++;
        public void Dispose() { }

        private void SetMemory(uint startBlock, byte[] data)
        {
            for (var off = 0; off < data.Length; off += 4)
            {
                var blk = new byte[4];
                Array.Copy(data, off, blk, 0, Math.Min(4, data.Length - off));
                _blocks[startBlock + (uint)(off / 4)] = blk;
            }
        }
    }
}
