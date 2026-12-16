using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using BlackLightProgrammer.Adapter.Sosen.Native;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Rpc;
using Xunit;

namespace BlackLightProgrammer.Adapter.Sosen.Tests;

[Collection("SosenNative")]
public sealed class SosenAdapterServerTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _savedCwd;

    public SosenAdapterServerTests()
    {
        _savedCwd = Environment.CurrentDirectory;
        _tempRoot = Path.Combine(Path.GetTempPath(), "blp-sosen-srv-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public async Task LivePortMapping_NativeCallbacks_And_RawCaptureForwarding_WorkEndToEnd()
    {
        string payloadRoot = CreateMinimalStagedLayout();
        string? prevEnv = Environment.GetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable);
        Environment.SetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable, payloadRoot);

        try
        {
            using var backend = new SimulatedHardwareBackend();
            using var bridge = new SosenNativeBridge(backend);

            var c2s = new InMemoryLinePipe();
            var s2c = new InMemoryLinePipe();

            var serverChannel = new JsonRpcLineChannel(c2s.Reader, s2c.Writer);
            var clientChannel = new JsonRpcLineChannel(s2c.Reader, c2s.Writer);

            await using var server = new SosenAdapterServer(serverChannel, bridge);
            using var runCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            Task serverTask = server.RunAsync(runCts.Token);

            var notifications = new List<JsonRpcNotification>();

            async Task<JsonRpcResponse> CallAsync(string id, string method, object? @params = null)
            {
                await clientChannel.WriteMessageAsync(JsonRpcRequest.Create(id, method, @params), runCts.Token);
                while (true)
                {
                    using JsonDocument? doc = await clientChannel.ReadNextMessageAsync(null, runCts.Token);
                    Assert.NotNull(doc);
                    if (doc.RootElement.TryGetProperty("id", out JsonElement idEl) &&
                        idEl.ValueKind == JsonValueKind.String)
                    {
                        JsonRpcResponse? resp = doc.RootElement.Deserialize<JsonRpcResponse>(JsonRpcSerializer.Options);
                        Assert.NotNull(resp);
                        if (resp.Result is JsonElement rEl)
                        {
                            resp = resp with { Result = rEl.Clone() };
                        }

                        if (resp.Error?.Data is JsonElement dEl)
                        {
                            resp = resp with { Error = resp.Error with { Data = dEl.Clone() } };
                        }

                        return resp;
                    }

                    JsonRpcNotification? notif = doc.RootElement.Deserialize<JsonRpcNotification>(JsonRpcSerializer.Options);
                    if (notif is not null)
                    {
                        if (notif.Params is JsonElement pEl)
                        {
                            notif = notif with { Params = pEl.Clone() };
                        }

                        notifications.Add(notif);
                    }
                }
            }

            // 1. listPorts maps PortClass 1, 2, 3 -> SerialCom, FeigNfc, DaliBus without pre-labeling shared COM/FEIG ports as Sosen
            JsonRpcResponse portsResp = await CallAsync("1", "adapter.listPorts");
            Assert.Null(portsResp.Error);
            List<DevicePortInfo> ports = portsResp.Result!.Value.Deserialize<List<DevicePortInfo>>(JsonRpcSerializer.Options)!;
            Assert.Equal(3, ports.Count);
            DevicePortInfo com5Port = Assert.Single(ports, p => p.PortId == "COM5");
            Assert.Equal(TransportKind.SerialCom, com5Port.Kind);
            Assert.Equal("COM5", com5Port.DisplayName);
            Assert.Null(com5Port.SuggestedBrandId);

            DevicePortInfo feigPort = Assert.Single(ports, p => p.PortId == "FEIG-USB-0");
            Assert.Equal(TransportKind.FeigNfc, feigPort.Kind);
            Assert.Null(feigPort.SuggestedBrandId);

            DevicePortInfo hidPort = Assert.Single(ports, p => p.PortId == "HID-DALI-0");
            Assert.Equal(TransportKind.DaliBus, hidPort.Kind);
            Assert.Equal("sosen", hidPort.SuggestedBrandId);

            // 2. Live connect over FEIG NFC waits for Callback1 (100 -> 101)
            JsonRpcResponse connectResp = await CallAsync(
                "2",
                "adapter.connect",
                new { portId = "FEIG-USB-0", transportKind = TransportKind.FeigNfc, dryRun = false });
            Assert.Null(connectResp.Error);
            Assert.Equal(1, backend.SelectedPortIndex);

            // 3. Live readDriver emits native raw TX/RX capture packet via SetCaptureCallback + returns snapshot
            notifications.Clear();
            JsonRpcResponse readResp = await CallAsync("3", "adapter.readDriver", new { modelId = "SS-FAKE-DALI" });
            Assert.Null(readResp.Error);
            DriverSnapshot readSnapshot = readResp.Result!.Value.Deserialize<DriverSnapshot>(JsonRpcSerializer.Options)!;
            Assert.True(readSnapshot.IsFromLiveRead);
            Assert.Equal(750, readSnapshot.Values["output_current_ma"].NumberValue);

            var frames = notifications
                .Where(n => n.Method == "capture.frame" && n.Params.HasValue)
                .Select(n => n.Params!.Value.Deserialize<CaptureFrameEntry>(JsonRpcSerializer.Options)!)
                .ToList();
            Assert.Contains(frames, f => f.Direction == CaptureDirection.Tx && f.HexPayload == "AA 55 03");
            Assert.Contains(frames, f => f.Direction == CaptureDirection.Rx && f.HexPayload == "AA 55 83");

            // 4. Failure event on Callback1 (602 + 9021) translates to JSON-RPC error -32001 + CaptureDirection.Error
            notifications.Clear();
            backend.FailNextReadWithError = true;
            JsonRpcResponse failResp = await CallAsync("4", "adapter.readDriver", new { modelId = "SS-FAKE-DALI" });
            Assert.NotNull(failResp.Error);
            Assert.Equal(-32001, failResp.Error.Code);
            Assert.Contains("9021", failResp.Error.Message, StringComparison.Ordinal);

            var errorFrames = notifications
                .Where(n => n.Method == "capture.frame" && n.Params.HasValue)
                .Select(n => n.Params!.Value.Deserialize<CaptureFrameEntry>(JsonRpcSerializer.Options)!)
                .ToList();
            Assert.Contains(errorFrames, f => f.Direction == CaptureDirection.Error);
            Assert.Contains(errorFrames, f => f.Direction == CaptureDirection.Error && f.Summary.Contains("602", StringComparison.Ordinal));

            // 5. Disconnect and clean EOF shutdown
            JsonRpcResponse discResp = await CallAsync("5", "adapter.disconnect");
            Assert.Null(discResp.Error);
            Assert.Equal(1, backend.DisconnectCalls);

            c2s.Complete();
            await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
            s2c.Complete();
        }
        finally
        {
            Environment.SetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable, prevEnv);
        }
    }

    [Fact]
    public async Task Connect_WhileLiveConnected_DisconnectsPriorLivePort_IncludingSwitchToDryRun()
    {
        string payloadRoot = CreateMinimalStagedLayout();
        string? prevEnv = Environment.GetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable);
        Environment.SetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable, payloadRoot);

        try
        {
            using var backend = new SimulatedHardwareBackend();
            using var bridge = new SosenNativeBridge(backend);

            var c2s = new InMemoryLinePipe();
            var s2c = new InMemoryLinePipe();
            var serverChannel = new JsonRpcLineChannel(c2s.Reader, s2c.Writer);
            var clientChannel = new JsonRpcLineChannel(s2c.Reader, c2s.Writer);

            await using var server = new SosenAdapterServer(serverChannel, bridge);
            using var runCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            Task serverTask = server.RunAsync(runCts.Token);

            async Task<JsonRpcResponse> CallAsync(string id, string method, object? @params = null)
            {
                await clientChannel.WriteMessageAsync(JsonRpcRequest.Create(id, method, @params), runCts.Token);
                while (true)
                {
                    using JsonDocument? doc = await clientChannel.ReadNextMessageAsync(null, runCts.Token);
                    Assert.NotNull(doc);
                    if (doc.RootElement.TryGetProperty("id", out JsonElement idEl) &&
                        idEl.ValueKind == JsonValueKind.String)
                    {
                        JsonRpcResponse? resp = doc.RootElement.Deserialize<JsonRpcResponse>(JsonRpcSerializer.Options);
                        Assert.NotNull(resp);
                        if (resp.Result is JsonElement rEl)
                        {
                            resp = resp with { Result = rEl.Clone() };
                        }

                        if (resp.Error?.Data is JsonElement dEl)
                        {
                            resp = resp with { Error = resp.Error with { Data = dEl.Clone() } };
                        }

                        return resp;
                    }
                }
            }

            // Live connect -> live connect (different port): must disconnect prior live port first.
            Assert.Null((await CallAsync("1", "adapter.connect", new { portId = "FEIG-USB-0", transportKind = TransportKind.FeigNfc, dryRun = false })).Error);
            Assert.Equal(0, backend.DisconnectCalls);

            Assert.Null((await CallAsync("2", "adapter.connect", new { portId = "COM5", transportKind = TransportKind.SerialCom, dryRun = false })).Error);
            Assert.Equal(1, backend.DisconnectCalls);
            Assert.Equal(0, backend.SelectedPortIndex);

            // Live connect -> dryRun connect: must ALSO disconnect active live port instead of leaking it.
            Assert.Null((await CallAsync("3", "adapter.connect", new { portId = "DRYRUN-1", transportKind = TransportKind.SerialCom, dryRun = true })).Error);
            Assert.Equal(2, backend.DisconnectCalls);

            // Disconnect from dryRun must not call native Disconnect again.
            Assert.Null((await CallAsync("4", "adapter.disconnect")).Error);
            Assert.Equal(2, backend.DisconnectCalls);

            c2s.Complete();
            await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
            s2c.Complete();
        }
        finally
        {
            Environment.SetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable, prevEnv);
        }
    }

    [Fact]
    public async Task ImportedAdHocVendorFile_SupportsSchemaReadWriteProgrammerAndExportEndToEnd()
    {
        string payloadRoot = CreateMinimalStagedLayout();
        string adHocImportPath = Path.Combine(_tempRoot, "custom_adhoc_model.ssl");
        string adHocExportPath = Path.Combine(_tempRoot, "exported_adhoc_model.ssl");
        File.WriteAllText(adHocImportPath, "AD-HOC-SSL-PLACEHOLDER");

        string? prevEnv = Environment.GetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable);
        Environment.SetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable, payloadRoot);

        try
        {
            using var backend = new SimulatedHardwareBackend();
            using var bridge = new SosenNativeBridge(backend);

            var c2s = new InMemoryLinePipe();
            var s2c = new InMemoryLinePipe();
            var serverChannel = new JsonRpcLineChannel(c2s.Reader, s2c.Writer);
            var clientChannel = new JsonRpcLineChannel(s2c.Reader, c2s.Writer);

            await using var server = new SosenAdapterServer(serverChannel, bridge);
            using var runCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            Task serverTask = server.RunAsync(runCts.Token);

            async Task<JsonRpcResponse> CallAsync(string id, string method, object? @params = null)
            {
                await clientChannel.WriteMessageAsync(JsonRpcRequest.Create(id, method, @params), runCts.Token);
                while (true)
                {
                    using JsonDocument? doc = await clientChannel.ReadNextMessageAsync(null, runCts.Token);
                    Assert.NotNull(doc);
                    if (doc.RootElement.TryGetProperty("id", out JsonElement idEl) &&
                        idEl.ValueKind == JsonValueKind.String)
                    {
                        JsonRpcResponse? resp = doc.RootElement.Deserialize<JsonRpcResponse>(JsonRpcSerializer.Options);
                        Assert.NotNull(resp);
                        if (resp.Result is JsonElement rEl)
                        {
                            resp = resp with { Result = rEl.Clone() };
                        }

                        if (resp.Error?.Data is JsonElement dEl)
                        {
                            resp = resp with { Error = resp.Error with { Data = dEl.Clone() } };
                        }

                        return resp;
                    }
                }
            }

            // 1. Import external model not in catalog -> stored in _adHocModels.
            JsonRpcResponse importResp = await CallAsync("1", "adapter.importVendorFile", new { path = adHocImportPath });
            Assert.Null(importResp.Error);
            VendorFileData imported = importResp.Result!.Value.Deserialize<VendorFileData>(JsonRpcSerializer.Options)!;
            Assert.Equal("SS-AD-HOC-EXT", imported.ModelId);
            Assert.Equal(600, imported.Snapshot.Values["output_current_ma"].NumberValue);

            // 2. Switch active native state away to a catalog model so subsequent ad-hoc calls must restore its buffer.
            JsonRpcResponse catalogSchemaResp = await CallAsync("2", "adapter.getModelSchema", new { modelId = "SS-FAKE-DALI" });
            Assert.Null(catalogSchemaResp.Error);

            // 3. getModelSchema on ad-hoc model succeeds after switching away.
            JsonRpcResponse adHocSchemaResp = await CallAsync("3", "adapter.getModelSchema", new { modelId = "SS-AD-HOC-EXT" });
            Assert.Null(adHocSchemaResp.Error);
            DriverSchema adHocSchema = adHocSchemaResp.Result!.Value.Deserialize<DriverSchema>(JsonRpcSerializer.Options)!;
            Assert.Equal("SS-AD-HOC-EXT", adHocSchema.ModelId);

            // 4. Dry-run writeDriver + readDriver + writeProgrammer + readProgrammer + exportVendorFile on ad-hoc model.
            Assert.Null((await CallAsync("4", "adapter.connect", new { portId = "DRYRUN-COM1", transportKind = TransportKind.SerialCom, dryRun = true })).Error);

            var editedValues = adHocSchema.Parameters.ToDictionary(p => p.Key, p => p.DefaultValue, StringComparer.Ordinal);
            editedValues["output_current_ma"] = ParameterValue.FromNumber(650);
            var proposedDriver = new DriverSnapshot("sosen", "SS-AD-HOC-EXT", null, editedValues, false);

            Assert.Null((await CallAsync("5", "adapter.writeDriver", new { snapshot = proposedDriver, dryRun = true })).Error);
            JsonRpcResponse readDrvResp = await CallAsync("6", "adapter.readDriver", new { modelId = "SS-AD-HOC-EXT" });
            Assert.Null(readDrvResp.Error);
            DriverSnapshot readDrv = readDrvResp.Result!.Value.Deserialize<DriverSnapshot>(JsonRpcSerializer.Options)!;
            Assert.Equal(650, readDrv.Values["output_current_ma"].NumberValue);

            var progValues = new Dictionary<string, ParameterValue>(editedValues, StringComparer.Ordinal)
            {
                ["output_current_ma"] = ParameterValue.FromNumber(700)
            };
            var proposedProg = new DriverSnapshot("sosen", "SS-AD-HOC-EXT", null, progValues, false);
            Assert.Null((await CallAsync("7", "adapter.writeProgrammer", new { snapshot = proposedProg, dryRun = true })).Error);

            JsonRpcResponse readProgResp = await CallAsync("8", "adapter.readProgrammer", new { modelId = "SS-AD-HOC-EXT" });
            Assert.Null(readProgResp.Error);
            DriverSnapshot readProg = readProgResp.Result!.Value.Deserialize<DriverSnapshot>(JsonRpcSerializer.Options)!;
            Assert.Equal(700, readProg.Values["output_current_ma"].NumberValue);

            JsonRpcResponse exportResp = await CallAsync("9", "adapter.exportVendorFile", new { path = adHocExportPath, snapshot = proposedProg });
            Assert.Null(exportResp.Error);
            Assert.Equal(adHocExportPath, backend.LastSavedPath);
            Assert.Equal("SS-AD-HOC-EXT", backend.LastSavedModelName);
            Assert.True(File.Exists(adHocExportPath));

            // 5. Live connect + readDriver on ad-hoc model succeeds after clearing dry-run state.
            Assert.Null((await CallAsync("10", "adapter.connect", new { portId = "FEIG-USB-0", transportKind = TransportKind.FeigNfc, dryRun = false })).Error);
            JsonRpcResponse liveReadResp = await CallAsync("11", "adapter.readDriver", new { modelId = "SS-AD-HOC-EXT" });
            Assert.Null(liveReadResp.Error);
            DriverSnapshot liveRead = liveReadResp.Result!.Value.Deserialize<DriverSnapshot>(JsonRpcSerializer.Options)!;
            Assert.Equal("SS-AD-HOC-EXT", liveRead.ReportedHardwareModelId);
            Assert.True(liveRead.IsFromLiveRead);

            Assert.Null((await CallAsync("12", "adapter.disconnect")).Error);
            c2s.Complete();
            await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
            s2c.Complete();
        }
        finally
        {
            Environment.SetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable, prevEnv);
        }
    }

    [Fact]
    public async Task PreservedModelBuffer_SurvivesWriteAndExportAfterReadOrImport_AndFallsBackOnColdOrMismatch()
    {
        string payloadRoot = CreateMinimalStagedLayout();
        string seedSslPath = Path.Combine(_tempRoot, "catalog_seed.ssl");
        string exportedSslPath = Path.Combine(_tempRoot, "catalog_exported.ssl");
        File.WriteAllText(seedSslPath, "CATALOG-SEED");

        string? prevEnv = Environment.GetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable);
        Environment.SetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable, payloadRoot);

        try
        {
            using var backend = new SimulatedHardwareBackend();
            using var bridge = new SosenNativeBridge(backend);

            var c2s = new InMemoryLinePipe();
            var s2c = new InMemoryLinePipe();
            var serverChannel = new JsonRpcLineChannel(c2s.Reader, s2c.Writer);
            var clientChannel = new JsonRpcLineChannel(s2c.Reader, c2s.Writer);

            await using var server = new SosenAdapterServer(serverChannel, bridge);
            using var runCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            Task serverTask = server.RunAsync(runCts.Token);

            async Task<JsonRpcResponse> CallAsync(string id, string method, object? @params = null)
            {
                await clientChannel.WriteMessageAsync(JsonRpcRequest.Create(id, method, @params), runCts.Token);
                while (true)
                {
                    using JsonDocument? doc = await clientChannel.ReadNextMessageAsync(null, runCts.Token);
                    Assert.NotNull(doc);
                    if (doc.RootElement.TryGetProperty("id", out JsonElement idEl) &&
                        idEl.ValueKind == JsonValueKind.String)
                    {
                        JsonRpcResponse? resp = doc.RootElement.Deserialize<JsonRpcResponse>(JsonRpcSerializer.Options);
                        Assert.NotNull(resp);
                        if (resp.Result is JsonElement rEl)
                        {
                            resp = resp with { Result = rEl.Clone() };
                        }

                        if (resp.Error?.Data is JsonElement dEl)
                        {
                            resp = resp with { Error = resp.Error with { Data = dEl.Clone() } };
                        }

                        return resp;
                    }
                }
            }

            const int unmappedOffsetA = 0x1200;
            const int unmappedOffsetB = 0x3B00;

            JsonRpcResponse schemaResp = await CallAsync("1", "adapter.getModelSchema", new { modelId = "SS-FAKE-DALI" });
            Assert.Null(schemaResp.Error);
            DriverSchema schema = schemaResp.Result!.Value.Deserialize<DriverSchema>(JsonRpcSerializer.Options)!;

            var editedValues = schema.Parameters.ToDictionary(p => p.Key, p => p.DefaultValue, StringComparer.Ordinal);
            editedValues["output_current_ma"] = ParameterValue.FromNumber(820);
            var cleanSnapshot = new DriverSnapshot("sosen", "SS-FAKE-DALI", null, editedValues, false);

            Assert.Null((await CallAsync("2", "adapter.connect", new { portId = "FEIG-USB-0", transportKind = TransportKind.FeigNfc, dryRun = false })).Error);

            // 1. Cold write / export before any read or import uses catalog defaults (zeros at unmapped offsets).
            Assert.Null((await CallAsync("3", "adapter.writeDriver", new { snapshot = cleanSnapshot })).Error);
            Assert.NotNull(backend.LastDriverWrittenBuffer);
            Assert.Equal((byte)0x00, backend.LastDriverWrittenBuffer[unmappedOffsetA]);
            Assert.Equal((byte)0x00, backend.LastDriverWrittenBuffer[unmappedOffsetB]);

            Assert.Null((await CallAsync("4", "adapter.exportVendorFile", new { path = exportedSslPath, snapshot = cleanSnapshot })).Error);
            Assert.NotNull(backend.LastSavedModelBuffer);
            Assert.Equal((byte)0x00, backend.LastSavedModelBuffer[unmappedOffsetA]);

            // 2. Live ReadDriver populates unmapped offsets; subsequent WriteDriver, WriteProgrammer, ExportVendorFile preserve them.
            backend.NextDriverReadUnmappedBytes[unmappedOffsetA] = 0x5A;
            backend.NextDriverReadUnmappedBytes[unmappedOffsetB] = 0xC3;
            JsonRpcResponse readDrvResp = await CallAsync("5", "adapter.readDriver", new { modelId = "SS-FAKE-DALI" });
            Assert.Null(readDrvResp.Error);

            // Simulate intermediate catalog reset via getModelSchema before writing/exporting.
            Assert.Null((await CallAsync("6", "adapter.getModelSchema", new { modelId = "SS-FAKE-DALI" })).Error);

            editedValues["output_current_ma"] = ParameterValue.FromNumber(840);
            var afterReadSnapshot = new DriverSnapshot("sosen", "SS-FAKE-DALI", "SS-FAKE-DALI", editedValues, false);

            Assert.Null((await CallAsync("7", "adapter.writeDriver", new { snapshot = afterReadSnapshot })).Error);
            Assert.Equal((byte)0x5A, backend.LastDriverWrittenBuffer![unmappedOffsetA]);
            Assert.Equal((byte)0xC3, backend.LastDriverWrittenBuffer![unmappedOffsetB]);
            Assert.Equal(840, backend.GetChannelParameter(0, 16));

            Assert.Null((await CallAsync("8", "adapter.writeProgrammer", new { snapshot = afterReadSnapshot })).Error);
            Assert.NotNull(backend.LastProgrammerWrittenBuffer);
            Assert.Equal((byte)0x5A, backend.LastProgrammerWrittenBuffer[unmappedOffsetA]);
            Assert.Equal((byte)0xC3, backend.LastProgrammerWrittenBuffer[unmappedOffsetB]);

            Assert.Null((await CallAsync("9", "adapter.exportVendorFile", new { path = exportedSslPath, snapshot = afterReadSnapshot })).Error);
            Assert.Equal((byte)0x5A, backend.LastSavedModelBuffer![unmappedOffsetA]);
            Assert.Equal((byte)0xC3, backend.LastSavedModelBuffer![unmappedOffsetB]);

            // 3. Live ReadProgrammer populates unmapped offsets; WriteDriver, WriteProgrammer, ExportVendorFile preserve them.
            backend.NextProgrammerReadUnmappedBytes[unmappedOffsetA] = 0x7E;
            backend.NextProgrammerReadUnmappedBytes[unmappedOffsetB] = 0x41;
            Assert.Null((await CallAsync("10", "adapter.readProgrammer", new { modelId = "SS-FAKE-DALI" })).Error);

            Assert.Null((await CallAsync("11", "adapter.getModelSchema", new { modelId = "SS-FAKE-DALI" })).Error);
            Assert.Null((await CallAsync("12", "adapter.writeDriver", new { snapshot = afterReadSnapshot })).Error);
            Assert.Equal((byte)0x7E, backend.LastDriverWrittenBuffer![unmappedOffsetA]);
            Assert.Equal((byte)0x41, backend.LastDriverWrittenBuffer![unmappedOffsetB]);

            // 4. ImportVendorFile on a catalog model preserves unmapped offsets across getModelSchema + write/export.
            backend.NextOpenedFileUnmappedBytes[unmappedOffsetA] = 0x99;
            backend.NextOpenedFileUnmappedBytes[unmappedOffsetB] = 0x24;
            JsonRpcResponse importResp = await CallAsync("13", "adapter.importVendorFile", new { path = seedSslPath });
            Assert.Null(importResp.Error);

            Assert.Null((await CallAsync("14", "adapter.getModelSchema", new { modelId = "SS-FAKE-DALI" })).Error);

            Assert.Null((await CallAsync("15", "adapter.writeDriver", new { snapshot = cleanSnapshot })).Error);
            Assert.Equal((byte)0x99, backend.LastDriverWrittenBuffer![unmappedOffsetA]);
            Assert.Equal((byte)0x24, backend.LastDriverWrittenBuffer![unmappedOffsetB]);

            Assert.Null((await CallAsync("16", "adapter.writeProgrammer", new { snapshot = cleanSnapshot })).Error);
            Assert.Equal((byte)0x99, backend.LastProgrammerWrittenBuffer![unmappedOffsetA]);
            Assert.Equal((byte)0x24, backend.LastProgrammerWrittenBuffer![unmappedOffsetB]);

            Assert.Null((await CallAsync("17", "adapter.exportVendorFile", new { path = exportedSslPath, snapshot = cleanSnapshot })).Error);
            Assert.Equal((byte)0x99, backend.LastSavedModelBuffer![unmappedOffsetA]);
            Assert.Equal((byte)0x24, backend.LastSavedModelBuffer![unmappedOffsetB]);

            // 5. Model mismatch override on WriteDriver must fall back to catalog defaults instead of stale preserved bytes.
            var mismatchOverrideSnapshot = new DriverSnapshot("sosen", "SS-FAKE-DALI", "SS-OTHER-MODEL", editedValues, false);
            Assert.Null((await CallAsync("18", "adapter.writeDriver", new { snapshot = mismatchOverrideSnapshot })).Error);
            Assert.Equal((byte)0x00, backend.LastDriverWrittenBuffer![unmappedOffsetA]);
            Assert.Equal((byte)0x00, backend.LastDriverWrittenBuffer![unmappedOffsetB]);

            // 6. Mismatched live ReadDriver must not store mismatched buffer under selected ModelId and clears stale preserved state.
            backend.NextReadReportedModelNameOverride = "SS-OTHER-MODEL";
            backend.NextDriverReadUnmappedBytes[unmappedOffsetA] = 0xEE;
            JsonRpcResponse mismatchedReadResp = await CallAsync("19", "adapter.readDriver", new { modelId = "SS-FAKE-DALI" });
            Assert.Null(mismatchedReadResp.Error);
            backend.NextReadReportedModelNameOverride = null;

            Assert.Null((await CallAsync("20", "adapter.writeDriver", new { snapshot = cleanSnapshot })).Error);
            Assert.Equal((byte)0x00, backend.LastDriverWrittenBuffer![unmappedOffsetA]);

            Assert.Null((await CallAsync("21", "adapter.disconnect")).Error);
            c2s.Complete();
            await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
            s2c.Complete();
        }
        finally
        {
            Environment.SetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable, prevEnv);
        }
    }

    [Fact]
    public async Task RealNativeDll_ImportAndExportVendorFile_PreservesUnmappedModelFields()
    {
        string seedSslPath = Path.Combine(_tempRoot, "real_seed.ssl");
        string exportedSslPath = Path.Combine(_tempRoot, "real_exported.ssl");
        string payloadRoot = SosenPayloadLocator.ResolveDefaultPayloadRoot();
        string? prevEnv = Environment.GetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable);
        Environment.SetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable, payloadRoot);

        try
        {
            using var bridge = new SosenNativeBridge();
            var c2s = new InMemoryLinePipe();
            var s2c = new InMemoryLinePipe();
            var serverChannel = new JsonRpcLineChannel(c2s.Reader, s2c.Writer);
            var clientChannel = new JsonRpcLineChannel(s2c.Reader, c2s.Writer);

            await using var server = new SosenAdapterServer(serverChannel, bridge);
            using var runCts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            Task serverTask = server.RunAsync(runCts.Token);

            async Task<JsonRpcResponse> CallAsync(string id, string method, object? @params = null)
            {
                await clientChannel.WriteMessageAsync(JsonRpcRequest.Create(id, method, @params), runCts.Token);
                while (true)
                {
                    using JsonDocument? doc = await clientChannel.ReadNextMessageAsync(null, runCts.Token);
                    Assert.NotNull(doc);
                    if (doc.RootElement.TryGetProperty("id", out JsonElement idEl) &&
                        idEl.ValueKind == JsonValueKind.String)
                    {
                        JsonRpcResponse? resp = doc.RootElement.Deserialize<JsonRpcResponse>(JsonRpcSerializer.Options);
                        Assert.NotNull(resp);
                        if (resp.Result is JsonElement rEl)
                        {
                            resp = resp with { Result = rEl.Clone() };
                        }

                        if (resp.Error?.Data is JsonElement dEl)
                        {
                            resp = resp with { Error = resp.Error with { Data = dEl.Clone() } };
                        }

                        return resp;
                    }
                }
            }

            const string targetModelId = "SS-15GA-E62D(DE)";
            JsonRpcResponse schemaResp = await CallAsync("1", "adapter.getModelSchema", new { modelId = targetModelId });
            Assert.Null(schemaResp.Error);
            DriverSchema schema = schemaResp.Result!.Value.Deserialize<DriverSchema>(JsonRpcSerializer.Options)!;

            // Create a seed .ssl file with an unmapped field (paramId 205 = StartFadeTimeSeconds) mutated away from factory default.
            int defaultFade205 = bridge.GetParameterInt(0, 205);
            int customFade205 = defaultFade205 == 77000 ? 88000 : 77000;
            Assert.True(bridge.SetParameterInt(0, 205, customFade205));
            Assert.True(bridge.SaveModelFile(seedSslPath));

            // Import seed .ssl -> reset active native model via getModelSchema -> export edited mapped parameter.
            JsonRpcResponse importResp = await CallAsync("2", "adapter.importVendorFile", new { path = seedSslPath });
            Assert.Null(importResp.Error);

            JsonRpcResponse postImportSchemaResp = await CallAsync("3", "adapter.getModelSchema", new { modelId = targetModelId });
            Assert.Null(postImportSchemaResp.Error);

            ParameterDescriptor currentParam = schema.Parameters.First(p => p.Key == "output_current_ma");
            double defaultMa = currentParam.DefaultValue.NumberValue!.Value;
            double minMa = currentParam.Min ?? 100;
            double maxMa = currentParam.Max ?? 400;
            double editedMa = Math.Abs(defaultMa - minMa) >= 10 ? minMa : maxMa;

            var editedValues = schema.Parameters.ToDictionary(p => p.Key, p => p.DefaultValue, StringComparer.Ordinal);
            editedValues["output_current_ma"] = ParameterValue.FromNumber(editedMa);
            var exportSnapshot = new DriverSnapshot("sosen", targetModelId, null, editedValues, false);

            JsonRpcResponse exportResp = await CallAsync("4", "adapter.exportVendorFile", new { path = exportedSslPath, snapshot = exportSnapshot });
            Assert.Null(exportResp.Error);

            Assert.True(bridge.OpenModelFile(exportedSslPath) > 0);
            Assert.Equal((int)editedMa, bridge.GetParameterInt(0, 16));
            Assert.Equal(customFade205, bridge.GetParameterInt(0, 205));

            c2s.Complete();
            await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
            s2c.Complete();
        }
        finally
        {
            Environment.SetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable, prevEnv);
        }
    }

    [Fact]
    public async Task PumpCaptureFramesAsync_WhenChannelWriteFails_UnblocksFlushCapturesWithoutHanging()
    {
        string payloadRoot = CreateMinimalStagedLayout();
        string? prevEnv = Environment.GetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable);
        Environment.SetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable, payloadRoot);

        try
        {
            using var backend = new SimulatedHardwareBackend();
            using var bridge = new SosenNativeBridge(backend);

            var c2s = new InMemoryLinePipe();
            var s2c = new InMemoryLinePipe();
            var failingCaptureWriter = new FailingOnCaptureWriter(s2c.Writer);

            var serverChannel = new JsonRpcLineChannel(c2s.Reader, failingCaptureWriter);
            var clientChannel = new JsonRpcLineChannel(s2c.Reader, c2s.Writer);

            await using var server = new SosenAdapterServer(serverChannel, bridge);
            using var runCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            Task serverTask = server.RunAsync(runCts.Token);

            await clientChannel.WriteMessageAsync(
                JsonRpcRequest.Create("1", "adapter.connect", new { portId = "DRYRUN-COM1", transportKind = TransportKind.SerialCom, dryRun = true }),
                runCts.Token);

            // Connect emits a capture.frame whose write fails; FlushCapturesAsync must complete promptly with the exception instead of hanging.
            using JsonDocument? doc = await clientChannel.ReadNextMessageAsync(null, runCts.Token).WaitAsync(TimeSpan.FromSeconds(3));
            Assert.NotNull(doc);
            JsonRpcResponse? resp = doc.RootElement.Deserialize<JsonRpcResponse>(JsonRpcSerializer.Options);
            Assert.NotNull(resp);
            Assert.NotNull(resp.Error);
            Assert.Equal(-32603, resp.Error.Code);
            Assert.Contains("Simulated capture pipe failure", resp.Error.Message, StringComparison.Ordinal);

            // Calling FlushCapturesAsync after the pump has already faulted must also return immediately without hanging.
            await Assert.ThrowsAsync<IOException>(() => server.FlushCapturesAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2)));

            c2s.Complete();
            await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
            s2c.Complete();
        }
        finally
        {
            Environment.SetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable, prevEnv);
        }
    }

    [Fact]
    public async Task Connect_SerialCom_VerifiesHandshakeIdentity_AndLogsRealCallback1Codes()
    {
        string payloadRoot = CreateMinimalStagedLayout();
        string? prevEnv = Environment.GetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable);
        Environment.SetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable, payloadRoot);

        try
        {
            using var backend = new SimulatedHardwareBackend();
            using var bridge = new SosenNativeBridge(backend);

            var c2s = new InMemoryLinePipe();
            var s2c = new InMemoryLinePipe();
            var serverChannel = new JsonRpcLineChannel(c2s.Reader, s2c.Writer);
            var clientChannel = new JsonRpcLineChannel(s2c.Reader, c2s.Writer);

            await using var server = new SosenAdapterServer(serverChannel, bridge);
            using var runCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            Task serverTask = server.RunAsync(runCts.Token);

            var notifications = new List<JsonRpcNotification>();

            async Task<JsonRpcResponse> CallAsync(string id, string method, object? @params = null)
            {
                await clientChannel.WriteMessageAsync(JsonRpcRequest.Create(id, method, @params), runCts.Token);
                while (true)
                {
                    using JsonDocument? doc = await clientChannel.ReadNextMessageAsync(null, runCts.Token);
                    Assert.NotNull(doc);
                    if (doc.RootElement.TryGetProperty("id", out JsonElement idEl) &&
                        idEl.ValueKind == JsonValueKind.String)
                    {
                        JsonRpcResponse? resp = doc.RootElement.Deserialize<JsonRpcResponse>(JsonRpcSerializer.Options);
                        Assert.NotNull(resp);
                        return resp;
                    }

                    JsonRpcNotification? notif = doc.RootElement.Deserialize<JsonRpcNotification>(JsonRpcSerializer.Options);
                    if (notif is not null)
                    {
                        if (notif.Params is JsonElement pEl)
                        {
                            notif = notif with { Params = pEl.Clone() };
                        }

                        notifications.Add(notif);
                    }
                }
            }

            JsonRpcResponse resp = await CallAsync(
                "1",
                "adapter.connect",
                new { portId = "COM5", transportKind = TransportKind.SerialCom, dryRun = false });
            Assert.Null(resp.Error);

            var frames = notifications
                .Where(n => n.Method == "capture.frame" && n.Params.HasValue)
                .Select(n => n.Params!.Value.Deserialize<CaptureFrameEntry>(JsonRpcSerializer.Options)!)
                .ToList();

            Assert.Contains(frames, f => f.Summary.Contains("Callback1_ConnectStarted (100)", StringComparison.Ordinal));
            Assert.Contains(frames, f => f.Summary.Contains("Callback1_ConnectSucceed (101)", StringComparison.Ordinal));
            Assert.Contains(frames, f => f.Summary.Contains("proto=V11-Status (0x60)", StringComparison.Ordinal) &&
                                         f.Summary.Contains("progId=D1 24", StringComparison.Ordinal));

            c2s.Complete();
            await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
            s2c.Complete();
        }
        finally
        {
            Environment.SetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable, prevEnv);
        }
    }

    [Fact]
    public async Task Connect_SerialCom_FailsFastOnCallback106_AndCallsDisconnect()
    {
        string payloadRoot = CreateMinimalStagedLayout();
        string? prevEnv = Environment.GetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable);
        Environment.SetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable, payloadRoot);

        try
        {
            using var backend = new SimulatedHardwareBackend
            {
                FailNextConnectWithCode = 106,
                EmitValidHandshakeRx = false,
                PopulateNickOnConnect = false
            };
            using var bridge = new SosenNativeBridge(backend);

            var c2s = new InMemoryLinePipe();
            var s2c = new InMemoryLinePipe();
            var serverChannel = new JsonRpcLineChannel(c2s.Reader, s2c.Writer);
            var clientChannel = new JsonRpcLineChannel(s2c.Reader, c2s.Writer);

            await using var server = new SosenAdapterServer(serverChannel, bridge);
            using var runCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            Task serverTask = server.RunAsync(runCts.Token);

            await clientChannel.WriteMessageAsync(
                JsonRpcRequest.Create("1", "adapter.connect", new { portId = "COM5", transportKind = TransportKind.SerialCom, dryRun = false }),
                runCts.Token);

            JsonRpcResponse? connectResp = null;
            while (connectResp is null)
            {
                using JsonDocument? doc = await clientChannel.ReadNextMessageAsync(null, runCts.Token);
                Assert.NotNull(doc);
                if (doc.RootElement.TryGetProperty("id", out _))
                {
                    connectResp = doc.RootElement.Deserialize<JsonRpcResponse>(JsonRpcSerializer.Options);
                }
            }

            Assert.NotNull(connectResp.Error);
            Assert.Contains("No Sosen programmer responded", connectResp.Error.Message, StringComparison.Ordinal);
            Assert.Equal(1, backend.DisconnectCalls);

            c2s.Complete();
            await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
            s2c.Complete();
        }
        finally
        {
            Environment.SetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable, prevEnv);
        }
    }

    [Fact]
    public async Task Connect_SerialCom_RejectsUnverifiedPort_WhenNoSosenSignatureOrNickReceived()
    {
        string payloadRoot = CreateMinimalStagedLayout();
        string? prevEnv = Environment.GetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable);
        Environment.SetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable, payloadRoot);

        try
        {
            using var backend = new SimulatedHardwareBackend
            {
                EmitValidHandshakeRx = false,
                PopulateNickOnConnect = false
            };
            using var bridge = new SosenNativeBridge(backend);

            var c2s = new InMemoryLinePipe();
            var s2c = new InMemoryLinePipe();
            var serverChannel = new JsonRpcLineChannel(c2s.Reader, s2c.Writer);
            var clientChannel = new JsonRpcLineChannel(s2c.Reader, c2s.Writer);

            await using var server = new SosenAdapterServer(serverChannel, bridge);
            using var runCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            Task serverTask = server.RunAsync(runCts.Token);

            await clientChannel.WriteMessageAsync(
                JsonRpcRequest.Create("1", "adapter.connect", new { portId = "COM5", transportKind = TransportKind.SerialCom, dryRun = false }),
                runCts.Token);

            JsonRpcResponse? connectResp = null;
            while (connectResp is null)
            {
                using JsonDocument? doc = await clientChannel.ReadNextMessageAsync(null, runCts.Token);
                Assert.NotNull(doc);
                if (doc.RootElement.TryGetProperty("id", out _))
                {
                    connectResp = doc.RootElement.Deserialize<JsonRpcResponse>(JsonRpcSerializer.Options);
                }
            }

            Assert.NotNull(connectResp.Error);
            Assert.Contains("No Sosen programmer responded", connectResp.Error.Message, StringComparison.Ordinal);
            Assert.Equal(1, backend.DisconnectCalls);

            c2s.Complete();
            await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
            s2c.Complete();
        }
        finally
        {
            Environment.SetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable, prevEnv);
        }
    }

    [Fact]
    public async Task WriteDriver_HandlesProgressEvents500And501_BeforeSuccess400()
    {
        string payloadRoot = CreateMinimalStagedLayout();
        string? prevEnv = Environment.GetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable);
        Environment.SetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable, payloadRoot);

        try
        {
            using var backend = new SimulatedHardwareBackend
            {
                EmitWriteProgressEvents = true
            };
            using var bridge = new SosenNativeBridge(backend);

            var c2s = new InMemoryLinePipe();
            var s2c = new InMemoryLinePipe();
            var serverChannel = new JsonRpcLineChannel(c2s.Reader, s2c.Writer);
            var clientChannel = new JsonRpcLineChannel(s2c.Reader, c2s.Writer);

            await using var server = new SosenAdapterServer(serverChannel, bridge);
            using var runCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            Task serverTask = server.RunAsync(runCts.Token);

            var notifications = new List<JsonRpcNotification>();

            async Task<JsonRpcResponse> CallAsync(string id, string method, object? @params = null)
            {
                await clientChannel.WriteMessageAsync(JsonRpcRequest.Create(id, method, @params), runCts.Token);
                while (true)
                {
                    using JsonDocument? doc = await clientChannel.ReadNextMessageAsync(null, runCts.Token);
                    Assert.NotNull(doc);
                    if (doc.RootElement.TryGetProperty("id", out JsonElement idEl) &&
                        idEl.ValueKind == JsonValueKind.String)
                    {
                        JsonRpcResponse? resp = doc.RootElement.Deserialize<JsonRpcResponse>(JsonRpcSerializer.Options);
                        Assert.NotNull(resp);
                        return resp;
                    }

                    JsonRpcNotification? notif = doc.RootElement.Deserialize<JsonRpcNotification>(JsonRpcSerializer.Options);
                    if (notif is not null)
                    {
                        if (notif.Params is JsonElement pEl)
                        {
                            notif = notif with { Params = pEl.Clone() };
                        }

                        notifications.Add(notif);
                    }
                }
            }

            Assert.Null((await CallAsync("1", "adapter.connect", new { portId = "COM5", transportKind = TransportKind.SerialCom, dryRun = false })).Error);

            JsonRpcResponse schemaResp = await CallAsync("2", "adapter.getModelSchema", new { modelId = "SS-FAKE-DALI" });
            Assert.Null(schemaResp.Error);
            DriverSchema schema = schemaResp.Result!.Value.Deserialize<DriverSchema>(JsonRpcSerializer.Options)!;
            var values = schema.Parameters.ToDictionary(p => p.Key, p => p.DefaultValue, StringComparer.Ordinal);
            values["output_current_ma"] = ParameterValue.FromNumber(800);
            var snapshot = new DriverSnapshot("sosen", "SS-FAKE-DALI", null, values, false);

            notifications.Clear();
            JsonRpcResponse writeResp = await CallAsync("3", "adapter.writeDriver", new { snapshot, dryRun = false });
            Assert.Null(writeResp.Error);

            var frames = notifications
                .Where(n => n.Method == "capture.frame" && n.Params.HasValue)
                .Select(n => n.Params!.Value.Deserialize<CaptureFrameEntry>(JsonRpcSerializer.Options)!)
                .ToList();

            Assert.Contains(frames, f => f.Summary.Contains("Callback1_WriteProgress_500", StringComparison.Ordinal) &&
                                         f.Summary.Contains("step=1/3", StringComparison.Ordinal));
            Assert.Contains(frames, f => f.Summary.Contains("Callback1_WriteLedDriverSucceed (400)", StringComparison.Ordinal));

            c2s.Complete();
            await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
            s2c.Complete();
        }
        finally
        {
            Environment.SetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable, prevEnv);
        }
    }

    [Fact]
    public void ProtocolVerifier_ValidatesWorkplaceCrc16_AndParsesV11FramesAndNicks()
    {
        // Known workplace CRC-16/CCITT-FALSE vectors from log2.txt
        Assert.True(SosenProtocolVerifier.VerifyCrc16LittleEndian(Convert.FromHexString("FE01FF00188D")));
        Assert.True(SosenProtocolVerifier.VerifyCrc16LittleEndian(Convert.FromHexString("FE006000FDB2")));
        Assert.True(SosenProtocolVerifier.VerifyCrc16LittleEndian(Convert.FromHexString("FE026A005633")));
        Assert.True(SosenProtocolVerifier.VerifyCrc16LittleEndian(Convert.FromHexString("FF826A01006814")));
        Assert.True(SosenProtocolVerifier.VerifyCrc16BigEndian(Convert.FromHexString("A502FF00BF6C")));
        Assert.True(SosenProtocolVerifier.VerifyCrc16BigEndian(Convert.FromHexString("5AC2C000C793")));

        // 38-byte V11 Probe response from log2.txt
        byte[] probeRx = Convert.FromHexString(
            "FF01FF20D12402020FEA500007BBFFFFFFFFFFFF00000000000000000000000000000000956C");
        Assert.True(SosenProtocolVerifier.TryParseHandshakeRxFrame(probeRx, out SosenHandshakeIdentity? probeId));
        Assert.NotNull(probeId);
        Assert.Equal("V11-Probe (0xFF)", probeId.ProtocolFamily);
        Assert.Equal("D1 24 02 02 0F EA 50 00", probeId.ProgrammerIdHex);

        // 102-byte V11 Status response from log2.txt
        byte[] statusRx = Convert.FromHexString(
            "FF006060D12402020FEA500007BBFFFFFFFFFFFF00000000000000000000000093150100" +
            "1F044254F0005701F00057011A040089" +
            "D12112F90F11AA23FFFFFFFFFFFFFFFF335400000000000000000000000000001F044254" +
            "4B006C004B006C001A040089DE48");
        Assert.True(SosenProtocolVerifier.TryParseHandshakeRxFrame(statusRx, out SosenHandshakeIdentity? statusId));
        Assert.NotNull(statusId);
        Assert.Equal("V11-Status (0x60)", statusId.ProtocolFamily);
        Assert.Equal("D1 24 02 02 0F EA 50 00", statusId.ProgrammerIdHex);
        Assert.Equal("D1 21 12 F9 0F 11 AA 23", statusId.DriverIdHex);

        // Corrupted CRC must be rejected
        byte[] corrupted = (byte[])statusRx.Clone();
        corrupted[^1] ^= 0xFF;
        Assert.False(SosenProtocolVerifier.TryParseHandshakeRxFrame(corrupted, out _));

        // 521-byte NicksV3GetNick buffer parsing
        byte[] nickBuf = new byte[SosenNativeMethods.NickBufferSize];
        nickBuf[0] = 1;
        nickBuf[1] = 1;
        byte[] slot0Text = Encoding.ASCII.GetBytes("SS-75VH-E108B");
        Array.Copy(slot0Text, 0, nickBuf, 2, slot0Text.Length);
        IReadOnlyList<string> nicks = SosenProtocolVerifier.ParseNickBuffer(nickBuf);
        Assert.Equal(["SS-75VH-E108B"], nicks);
    }

    [Fact]
    public async Task ReadDriver_And_ReadProgrammer_WithBlankModelId_AutoDetectWithoutLoadingCatalog()
    {
        string payloadRoot = CreateMinimalStagedLayout();
        string? prevEnv = Environment.GetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable);
        Environment.SetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable, payloadRoot);

        try
        {
            using var backend = new SimulatedHardwareBackend
            {
                NextReadReportedModelNameOverride = "SS-75VH-E108B"
            };
            using var bridge = new SosenNativeBridge(backend);

            var c2s = new InMemoryLinePipe();
            var s2c = new InMemoryLinePipe();
            var serverChannel = new JsonRpcLineChannel(c2s.Reader, s2c.Writer);
            var clientChannel = new JsonRpcLineChannel(s2c.Reader, c2s.Writer);

            await using var server = new SosenAdapterServer(serverChannel, bridge);
            using var runCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            Task serverTask = server.RunAsync(runCts.Token);

            async Task<JsonRpcResponse> CallAsync(string id, string method, object? @params = null)
            {
                await clientChannel.WriteMessageAsync(JsonRpcRequest.Create(id, method, @params), runCts.Token);
                while (true)
                {
                    using JsonDocument? doc = await clientChannel.ReadNextMessageAsync(null, runCts.Token);
                    Assert.NotNull(doc);
                    if (doc.RootElement.TryGetProperty("id", out JsonElement idEl) &&
                        idEl.ValueKind == JsonValueKind.String)
                    {
                        JsonRpcResponse? resp = doc.RootElement.Deserialize<JsonRpcResponse>(JsonRpcSerializer.Options);
                        Assert.NotNull(resp);
                        return resp;
                    }
                }
            }

            // 1. listPorts and connect must NOT trigger the heavy GuidsV3Size catalog load.
            Assert.Null((await CallAsync("1", "adapter.listPorts")).Error);
            Assert.Null((await CallAsync("2", "adapter.connect", new { portId = "COM5", transportKind = TransportKind.SerialCom, dryRun = false })).Error);
            Assert.Equal(0, backend.GuidsV3SizeCalls);

            // 2. Live readDriver with null modelId must auto-detect hardware model WITHOUT loading catalog.
            JsonRpcResponse readDrvResp = await CallAsync("3", "adapter.readDriver", new { modelId = (string?)null });
            Assert.Null(readDrvResp.Error);
            DriverSnapshot drvSnap = readDrvResp.Result!.Value.Deserialize<DriverSnapshot>(JsonRpcSerializer.Options)!;
            Assert.Equal("SS-75VH-E108B", drvSnap.ModelId);
            Assert.Equal("SS-75VH-E108B", drvSnap.ReportedHardwareModelId);
            Assert.True(drvSnap.IsFromLiveRead);
            Assert.Equal(0, backend.GuidsV3SizeCalls);

            // 3. Subsequent getModelSchema for the auto-detected model serves immediately WITHOUT loading catalog.
            JsonRpcResponse schemaResp = await CallAsync("4", "adapter.getModelSchema", new { modelId = "SS-75VH-E108B" });
            Assert.Null(schemaResp.Error);
            DriverSchema detectedSchema = schemaResp.Result!.Value.Deserialize<DriverSchema>(JsonRpcSerializer.Options)!;
            Assert.Equal("SS-75VH-E108B", detectedSchema.ModelId);
            Assert.Equal(0, backend.GuidsV3SizeCalls);

            // 4. Live readProgrammer with blank modelId also auto-detects without loading catalog.
            backend.NextReadReportedModelNameOverride = "SS-240VH-E343B";
            JsonRpcResponse readProgResp = await CallAsync("5", "adapter.readProgrammer", new { modelId = "" });
            Assert.Null(readProgResp.Error);
            DriverSnapshot progSnap = readProgResp.Result!.Value.Deserialize<DriverSnapshot>(JsonRpcSerializer.Options)!;
            Assert.Equal("SS-240VH-E343B", progSnap.ModelId);
            Assert.Equal(0, backend.GuidsV3SizeCalls);

            // 5. Explicit adapter.listModels DOES load the catalog lazily on demand.
            JsonRpcResponse listModelsResp = await CallAsync("6", "adapter.listModels");
            Assert.Null(listModelsResp.Error);
            Assert.True(backend.GuidsV3SizeCalls >= 1);

            c2s.Complete();
            await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
            s2c.Complete();
        }
        finally
        {
            Environment.SetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable, prevEnv);
        }
    }

    [Fact]
    public async Task AdapterListPorts_And_Connect_DeduplicateDmxAliasAndPreferComPort()
    {
        string payloadRoot = CreateMinimalStagedLayout();
        string? prevEnv = Environment.GetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable);
        Environment.SetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable, payloadRoot);

        try
        {
            using var backend = new SimulatedHardwareBackend(
            [
                ("DMX: USB Serial Port (COM7)", 1),
                ("COM: USB Serial Port (COM7)", 1),
                ("FEIG-USB-0", 2)
            ]);
            using var bridge = new SosenNativeBridge(backend);

            var c2s = new InMemoryLinePipe();
            var s2c = new InMemoryLinePipe();

            var serverChannel = new JsonRpcLineChannel(c2s.Reader, s2c.Writer);
            var clientChannel = new JsonRpcLineChannel(s2c.Reader, c2s.Writer);

            await using var server = new SosenAdapterServer(serverChannel, bridge);
            using var runCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            Task serverTask = server.RunAsync(runCts.Token);

            async Task<JsonRpcResponse> CallAsync(string id, string method, object? @params = null)
            {
                await clientChannel.WriteMessageAsync(JsonRpcRequest.Create(id, method, @params), runCts.Token);
                while (true)
                {
                    using JsonDocument? doc = await clientChannel.ReadNextMessageAsync(null, runCts.Token);
                    Assert.NotNull(doc);
                    if (doc.RootElement.TryGetProperty("id", out JsonElement idEl) &&
                        idEl.ValueKind == JsonValueKind.String)
                    {
                        JsonRpcResponse? resp = doc.RootElement.Deserialize<JsonRpcResponse>(JsonRpcSerializer.Options);
                        Assert.NotNull(resp);
                        if (resp.Result is JsonElement rEl)
                        {
                            resp = resp with { Result = rEl.Clone() };
                        }

                        if (resp.Error?.Data is JsonElement dEl)
                        {
                            resp = resp with { Error = resp.Error with { Data = dEl.Clone() } };
                        }

                        return resp;
                    }
                }
            }

            JsonRpcResponse portsResp = await CallAsync("1", "adapter.listPorts");
            Assert.Null(portsResp.Error);
            List<DevicePortInfo> ports = portsResp.Result!.Value.Deserialize<List<DevicePortInfo>>(JsonRpcSerializer.Options)!;
            Assert.Equal(2, ports.Count);

            DevicePortInfo com7 = Assert.Single(ports, p => p.Kind == TransportKind.SerialCom);
            Assert.Equal("COM7", com7.PortId);
            Assert.Equal("COM: USB Serial Port (COM7)", com7.DisplayName);

            JsonRpcResponse connResp = await CallAsync(
                "2",
                "adapter.connect",
                new { portId = "COM7", transportKind = TransportKind.SerialCom, dryRun = false });
            Assert.Null(connResp.Error);
            Assert.Equal(1, backend.SelectedPortIndex);

            c2s.Complete();
            await serverTask.WaitAsync(TimeSpan.FromSeconds(5));
            s2c.Complete();
        }
        finally
        {
            Environment.SetEnvironmentVariable(SosenPayloadLocator.VendorRootEnvironmentVariable, prevEnv);
        }
    }

    private string CreateMinimalStagedLayout()
    {
        string root = Path.Combine(_tempRoot, "staged");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(root, "Config"));
        Directory.CreateDirectory(Path.Combine(root, "Library"));
        Directory.CreateDirectory(Path.Combine(root, "DllExport", "DBase"));

        File.WriteAllBytes(Path.Combine(root, "Programmer3.dll"), [0x4D, 0x5A]);
        File.WriteAllBytes(Path.Combine(root, "sqlite3mc.dll"), [0x4D, 0x5A]);
        File.WriteAllBytes(Path.Combine(root, "StdHv.dll"), [0x4D, 0x5A]);
        File.WriteAllBytes(Path.Combine(root, "StdLibCurl.dll"), [0x4D, 0x5A]);
        File.WriteAllBytes(Path.Combine(root, "Library", "feusb.dll"), [0x4D, 0x5A]);
        File.WriteAllText(Path.Combine(root, "Library", "CfgSerial.dll"), "[Serial]\nBaudrate=38400\n");
        File.WriteAllText(Path.Combine(root, "Config", "Config.ini"), "[Config]\nDBaseCount=1\n");
        File.WriteAllText(Path.Combine(root, "Config", "CfgFeig.ini"), "[Config]\nRfDefault=Off\n");
        File.WriteAllBytes(Path.Combine(root, "DllExport", "DBase", "DBase_N1.db"), [0x00]);
        return root;
    }

    public void Dispose()
    {
        if (Directory.Exists(_savedCwd))
        {
            Environment.CurrentDirectory = _savedCwd;
        }

        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private sealed class InMemoryLinePipe
    {
        private readonly Channel<string> _lines = Channel.CreateUnbounded<string>();

        public InMemoryLinePipe()
        {
            Reader = new PipeReader(_lines.Reader);
            Writer = new PipeWriter(_lines.Writer);
        }

        public TextReader Reader { get; }
        public TextWriter Writer { get; }

        public void Complete() => _lines.Writer.TryComplete();

        private sealed class PipeReader(ChannelReader<string> channelReader) : TextReader
        {
            public override async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
            {
                while (await channelReader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    if (channelReader.TryRead(out string? line))
                    {
                        return line;
                    }
                }

                return null;
            }
        }

        private sealed class PipeWriter(ChannelWriter<string> channelWriter) : TextWriter
        {
            private readonly StringBuilder _buffer = new();

            public override Encoding Encoding => Encoding.UTF8;

            public override void Write(char value)
            {
                if (value == '\n')
                {
                    channelWriter.TryWrite(_buffer.ToString().TrimEnd('\r'));
                    _buffer.Clear();
                }
                else
                {
                    _buffer.Append(value);
                }
            }

            public override Task WriteAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
            {
                foreach (char c in buffer.Span)
                {
                    Write(c);
                }

                return Task.CompletedTask;
            }

            public override Task FlushAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        }
    }

    private sealed class FailingOnCaptureWriter(TextWriter inner) : TextWriter
    {
        public override Encoding Encoding => inner.Encoding;

        public override Task WriteAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
        {
            string text = new(buffer.Span);
            if (text.Contains("\"capture.frame\"", StringComparison.Ordinal))
            {
                throw new IOException("Simulated capture pipe failure");
            }

            return inner.WriteAsync(buffer, cancellationToken);
        }

        public override Task FlushAsync(CancellationToken cancellationToken = default) =>
            inner.FlushAsync(cancellationToken);
    }

    private sealed class SimulatedHardwareBackend((string Name, int PortClass)[]? customPorts = null) : ISosenNativeBackend, IDisposable
    {
        private readonly (string Name, int PortClass)[] _ports = customPorts ??
        [
            ("COM5", 1),
            ("FEIG-USB-0", 2),
            ("HID-DALI-0", 3)
        ];

        private readonly Dictionary<int, int> _params = new()
        {
            [3] = 1000,
            [5] = 100000,
            [8] = 56000,
            [10] = 28000,
            [12] = 48000,
            [13] = 1200,
            [15] = 250,
            [16] = 750,
            [101] = 1000,
            [110] = 100000,
            [112] = 10000,
            [208] = 1000,
            [209] = 100000,
            [217] = 2000,
            [503] = 10000,
            [519] = 80000,
            [701] = 1000,
            [707] = 85000,
            [709] = 95000,
            [710] = 105000,
            [713] = 50000,
            [1001] = 255000,
            [1002] = 255000,
            [1003] = 254000,
            [1004] = 1000,
            [1009] = 3000,
            [1011] = 1979000
        };

        private readonly byte[] _activeModelBuffer = new byte[SosenNativeMethods.ActiveModelBufferSize];
        private readonly List<IntPtr> _ansiAllocs = [];
        private readonly List<IntPtr> _uniAllocs = [];
        private SosenCallback1Delegate? _cb1;
        private SosenCaptureCallbackDelegate? _capCb;
        private byte _activeModelSlot;

        public int SelectedPortIndex { get; private set; } = -1;
        public int DisconnectCalls { get; private set; }
        public int GuidsV3SizeCalls { get; private set; }
        public bool FailNextReadWithError { get; set; }
        public uint? FailNextConnectWithCode { get; set; }
        public bool EmitValidHandshakeRx { get; set; } = true;
        public bool PopulateNickOnConnect { get; set; } = true;
        public bool EmitWriteProgressEvents { get; set; }
        public string? LastSavedPath { get; private set; }
        public string? LastSavedModelName { get; private set; }
        public string? NextReadReportedModelNameOverride { get; set; }
        public Dictionary<int, byte> NextDriverReadUnmappedBytes { get; } = [];
        public Dictionary<int, byte> NextProgrammerReadUnmappedBytes { get; } = [];
        public Dictionary<int, byte> NextOpenedFileUnmappedBytes { get; } = [];
        public byte[]? LastDriverWrittenBuffer { get; private set; }
        public byte[]? LastProgrammerWrittenBuffer { get; private set; }
        public byte[]? LastSavedModelBuffer { get; private set; }
        private bool _nickPopulated;

        public void ConfigureNativeLibraryRoot(string normalizedRoot) { }
        public void ResetDllSearchDirectory() { }
        public void InitW(string dbaseDir, string configDir, string libraryDir) { }
        public IntPtr SdkVersion() => AllocAnsi("V02.261104");
        public void SetAdmin(int adminLevel) { }
        public void SetCallback1(SosenCallback1Delegate? callback) => _cb1 = callback;
        public void SetCaptureCallback(SosenCaptureCallbackDelegate? callback) => _capCb = callback;
        public void SetPortTypeIndex(int portTypeIndex) { }
        public int GetPortTypeIndex() => 0;
        public void EnumPorts() { }
        public int GetPortsCount() => _ports.Length;

        public IntPtr GetPortName(int index)
        {
            IntPtr ptr = Marshal.StringToHGlobalUni(_ports[index].Name);
            _uniAllocs.Add(ptr);
            return ptr;
        }

        public int SelectPort(int index)
        {
            SelectedPortIndex = index;
            return _ports[index].PortClass;
        }

        public int GetSelectPortClass() => SelectedPortIndex >= 0 ? _ports[SelectedPortIndex].PortClass : 0;
        public int GetSelectPortIndex() => SelectedPortIndex;
        public void SetCommSpeedIndex(int speedIndex) { }
        public int GetCommSpeedIndex() => 1;

        public void Connect()
        {
            SosenCallback1Delegate? cb = _cb1;
            SosenCaptureCallbackDelegate? cap = _capCb;
            uint? failCode = FailNextConnectWithCode;
            FailNextConnectWithCode = null;
            bool emitHandshake = EmitValidHandshakeRx;
            bool populateNick = PopulateNickOnConnect;
            int selectedClass = GetSelectPortClass();

            if (cb is not null)
            {
                _ = Task.Run(() =>
                {
                    cb(100, 0, 0);

                    if (failCode.HasValue)
                    {
                        _nickPopulated = false;
                        cb(failCode.Value, 0, 0);
                        return;
                    }

                    if (selectedClass == (int)SosenPortClass.SerialCom && emitHandshake)
                    {
                        byte[] statusRx = Convert.FromHexString(
                            "FF006060D12402020FEA500007BBFFFFFFFFFFFF00000000000000000000000093150100" +
                            "1F044254F0005701F00057011A040089" +
                            "D12112F90F11AA23FFFFFFFFFFFFFFFF335400000000000000000000000000001F044254" +
                            "4B006C004B006C001A040089DE48");
                        EmitCapturePacket(cap, direction: 1, Convert.FromHexString("FE006000FDB2"));
                        EmitCapturePacket(cap, direction: 0, statusRx);
                    }

                    _nickPopulated = populateNick;
                    cb(101, 0, 0);
                });
            }
        }

        public void Disconnect()
        {
            _nickPopulated = false;
            DisconnectCalls++;
        }

        public int GuidsV3Size()
        {
            GuidsV3SizeCalls++;
            return 1;
        }
        public IntPtr GuidsV3GetMdlName(int index) => AllocAnsi("SS-FAKE-DALI");
        public IntPtr GuidsV3GetMdlDescribe(int index) => AllocAnsi(string.Empty);
        public IntPtr GuidsV3GetFileName(int index) => AllocAnsi("DBase_N1.db");
        public int GuidsV3GetPowerNamed(int index) => 100;
        public IntPtr GuidsV3GetVersion(int index) => AllocAnsi("20001");
        public bool GuidsV3GetRepeat(int index) => false;
        public bool GuidsV3IsFileTypeValid(int index) => true;

        public bool GuidsV3GetTbId(int guidIndex, out uint outArg1, out uint outArg2, out uint outArg3, out uint outArg4)
        {
            outArg1 = 20001;
            outArg2 = 0;
            outArg3 = 1;
            outArg4 = 4;
            return true;
        }

        public bool GuidsV3GetModelByTbId(uint val0, uint val1, uint val2, uint val3, byte[] outCatalogBuf22318)
        {
            Array.Clear(outCatalogBuf22318);
            outCatalogBuf22318[8] = 0;
            return true;
        }

        public void SetModel(byte[] modelBuf22310)
        {
            Array.Clear(_activeModelBuffer);
            Array.Copy(modelBuf22310, _activeModelBuffer, Math.Min(modelBuf22310.Length, _activeModelBuffer.Length));
            _activeModelSlot = modelBuf22310.Length > 0 ? modelBuf22310[0] : (byte)0;
            if (_activeModelSlot == 0 && _params[16] == 600)
            {
                _params[16] = 750;
            }
            else if (_activeModelSlot == 1 && _params[16] == 750)
            {
                _params[16] = 600;
            }
        }

        public void GetModel(byte[] outModelBuf22310, out uint outTbId)
        {
            Array.Clear(outModelBuf22310);
            Array.Copy(_activeModelBuffer, outModelBuf22310, Math.Min(_activeModelBuffer.Length, outModelBuf22310.Length));
            if (outModelBuf22310.Length > 0)
            {
                outModelBuf22310[0] = _activeModelSlot;
            }

            outTbId = _activeModelSlot == 1 ? 202u : 20001u;
        }

        public void GetModel2(byte[] outModelBuf22310) => GetModel(outModelBuf22310, out _);
        public bool IsModelValid() => true;

        public int OpenModelFileW(string filePath)
        {
            Array.Clear(_activeModelBuffer);
            if (filePath.Contains("adhoc", StringComparison.OrdinalIgnoreCase))
            {
                _activeModelSlot = 1;
                _activeModelBuffer[0] = 1;
                _params[16] = 600;
            }
            else
            {
                _activeModelSlot = 0;
            }

            foreach (var (offset, val) in NextOpenedFileUnmappedBytes)
            {
                _activeModelBuffer[offset] = val;
            }

            NextOpenedFileUnmappedBytes.Clear();
            return 1;
        }

        public bool SaveModelFile(string filePath)
        {
            LastSavedPath = filePath;
            LastSavedModelName = _activeModelSlot == 1 ? "SS-AD-HOC-EXT" : "SS-FAKE-DALI";
            LastSavedModelBuffer = (byte[])_activeModelBuffer.Clone();
            File.WriteAllText(filePath, LastSavedModelName);
            return true;
        }
        public IntPtr PrepareSaveModelFileName() => AllocAnsi("SS-FAKE-DALI");

        public void ReadLedDriver()
        {
            SosenCallback1Delegate? cb = _cb1;
            SosenCaptureCallbackDelegate? cap = _capCb;
            bool fail = FailNextReadWithError;
            FailNextReadWithError = false;

            var unmapped = new Dictionary<int, byte>(NextDriverReadUnmappedBytes);
            NextDriverReadUnmappedBytes.Clear();

            _ = Task.Run(() =>
            {
                cb?.Invoke(1, 0, 0);
                if (fail)
                {
                    cb?.Invoke(602, 9021, 0);
                    return;
                }

                foreach (var (offset, val) in unmapped)
                {
                    _activeModelBuffer[offset] = val;
                }

                EmitCapturePacket(cap, direction: 1, [0xAA, 0x55, 0x03]);
                EmitCapturePacket(cap, direction: 0, [0xAA, 0x55, 0x83]);
                cb?.Invoke(600, 0, 0);
            });
        }

        public void WriteLedDriver()
        {
            LastDriverWrittenBuffer = (byte[])_activeModelBuffer.Clone();
            if (EmitWriteProgressEvents)
            {
                _cb1?.Invoke(500, 1, 3);
                _cb1?.Invoke(501, 2, 3);
            }

            _cb1?.Invoke(400, 0, 0);
        }

        public void ReadProgrammer()
        {
            foreach (var (offset, val) in NextProgrammerReadUnmappedBytes)
            {
                _activeModelBuffer[offset] = val;
            }

            NextProgrammerReadUnmappedBytes.Clear();
            _cb1?.Invoke(302, 0, 0);
        }

        public void WriteProgrammer()
        {
            LastProgrammerWrittenBuffer = (byte[])_activeModelBuffer.Clone();
            _cb1?.Invoke(300, 0, 0);
        }

        public void DeleteLedDriver() { }
        public void Control() { }
        public void ControlCommand(int commandCode) { }
        public int GetChannelParameter(int channel, int paramId) => _params.GetValueOrDefault(paramId, 0);
        public IntPtr GetChannelParameterStr(int channel, int paramId)
        {
            if (paramId != 1)
            {
                return AllocAnsi(string.Empty);
            }

            if (NextReadReportedModelNameOverride is not null)
            {
                return AllocAnsi(NextReadReportedModelNameOverride);
            }

            return AllocAnsi(_activeModelSlot == 1 ? "SS-AD-HOC-EXT" : "SS-FAKE-DALI");
        }
        public uint GetChannelParameterU32(int channel, int paramId) => paramId == 1012 ? 0x12345678u : 0u;

        public bool SetChannelParameter(int channel, int paramId, int milliValue)
        {
            _params[paramId] = milliValue;
            return true;
        }

        public bool IsParameterValid() => true;
        public void ReadTemperature() { }
        public void ClearTemperature() { }
        public bool PickValidNtcResistance(out double outResistance) { outResistance = 0; return false; }
        public bool PickValidNtcTemperature(out double outTemperature) { outTemperature = 0; return false; }
        public bool PickValidOtpResistance(out double outResistance) { outResistance = 0; return false; }
        public bool PickValidOtpResistanceByChannel(int channel, out double outResistance) { outResistance = 0; return false; }
        public bool PickValidOtpTemperature(out double outTemperature) { outTemperature = 0; return false; }
        public bool PickValidOtpTemperatureByChannel(int channel, out double outTemperature) { outTemperature = 0; return false; }
        public void NicksV3GetNick(byte[] outBuffer521)
        {
            Array.Clear(outBuffer521);
            if (!_nickPopulated || outBuffer521.Length < 131)
            {
                return;
            }

            outBuffer521[0] = 1;
            outBuffer521[1] = 1;
            byte[] slot0 = Encoding.ASCII.GetBytes(_activeModelSlot == 1 ? "SS-AD-HOC-EXT" : "SS-FAKE-DALI");
            Array.Copy(slot0, 0, outBuffer521, 2, Math.Min(slot0.Length, 128));
        }
        public IntPtr NicksV3PickTemperature(byte[] outBuf149) => IntPtr.Zero;
        public bool TransD3ToV2(byte[] srcD3Buf9225, byte[] outV2ModelBuf22310) => true;
        public bool TransD4ToV2(byte[] srcD4Buf12244, byte[] outV2ModelBuf22310) => true;
        public bool TransV11ToV2(byte[] srcV11Buf38972, byte[] outV2ModelBuf22310) => true;
        public bool TransV2ToD3(byte[] srcV2ModelBuf22310, byte[] outD3Buf9225) => true;
        public bool TransV2ToD4(byte[] srcV2ModelBuf22310, byte[] outD4Buf12244) => true;
        public bool TransV2ToV11(byte[] srcV2ModelBuf22310, byte[] outV11Buf38972) => true;

        private IntPtr AllocAnsi(string text)
        {
            IntPtr ptr = Marshal.StringToHGlobalAnsi(text);
            _ansiAllocs.Add(ptr);
            return ptr;
        }

        private static void EmitCapturePacket(SosenCaptureCallbackDelegate? callback, byte direction, byte[] payload)
        {
            if (callback is null)
            {
                return;
            }

            IntPtr ptr = Marshal.AllocHGlobal(SosenNativeMethods.CapturePacketSize);
            try
            {
                byte[] zeros = new byte[SosenNativeMethods.CapturePacketSize];
                Marshal.Copy(zeros, 0, ptr, zeros.Length);
                Marshal.WriteByte(ptr, 0x00, direction);
                Marshal.WriteInt32(ptr, 0x01, 0);
                Marshal.WriteInt64(ptr, 0x05, 1700000000L);
                Marshal.WriteInt32(ptr, 0x0D, payload.Length);
                Marshal.Copy(payload, 0, ptr + 0x11, payload.Length);
                callback(ptr);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }

        public void Dispose()
        {
            foreach (IntPtr ptr in _ansiAllocs)
            {
                Marshal.FreeHGlobal(ptr);
            }

            foreach (IntPtr ptr in _uniAllocs)
            {
                Marshal.FreeHGlobal(ptr);
            }

            _ansiAllocs.Clear();
            _uniAllocs.Clear();
        }
    }
}
