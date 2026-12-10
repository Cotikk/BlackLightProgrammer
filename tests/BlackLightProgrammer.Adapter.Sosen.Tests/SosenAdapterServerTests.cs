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

            // 1. listPorts maps PortClass 1, 2, 3 -> SerialCom, FeigNfc, DaliBus
            JsonRpcResponse portsResp = await CallAsync("1", "adapter.listPorts");
            Assert.Null(portsResp.Error);
            List<DevicePortInfo> ports = portsResp.Result!.Value.Deserialize<List<DevicePortInfo>>(JsonRpcSerializer.Options)!;
            Assert.Equal(3, ports.Count);
            Assert.Contains(ports, p => p.PortId == "COM5" && p.Kind == TransportKind.SerialCom);
            Assert.Contains(ports, p => p.PortId == "FEIG-USB-0" && p.Kind == TransportKind.FeigNfc);
            Assert.Contains(ports, p => p.PortId == "HID-DALI-0" && p.Kind == TransportKind.DaliBus);

            // 2. Live connect over FEIG NFC waits for Callback1 (8004)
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

            // 4. Failure event on Callback1 (8014 + 9021) translates to JSON-RPC error -32001 + CaptureDirection.Error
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

    private sealed class SimulatedHardwareBackend : ISosenNativeBackend, IDisposable
    {
        private readonly (string Name, int PortClass)[] _ports =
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

        private readonly List<IntPtr> _ansiAllocs = [];
        private readonly List<IntPtr> _uniAllocs = [];
        private SosenCallback1Delegate? _cb1;
        private SosenCaptureCallbackDelegate? _capCb;
        private byte _activeModelSlot;

        public int SelectedPortIndex { get; private set; } = -1;
        public int DisconnectCalls { get; private set; }
        public bool FailNextReadWithError { get; set; }
        public string? LastSavedPath { get; private set; }
        public string? LastSavedModelName { get; private set; }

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
            if (cb is not null)
            {
                _ = Task.Run(() =>
                {
                    cb(8000, 0, 0);
                    cb(8004, 0, 0);
                });
            }
        }

        public void Disconnect()
        {
            DisconnectCalls++;
        }

        public int GuidsV3Size() => 1;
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
            if (filePath.Contains("adhoc", StringComparison.OrdinalIgnoreCase))
            {
                _activeModelSlot = 1;
                _params[16] = 600;
            }
            else
            {
                _activeModelSlot = 0;
            }

            return 1;
        }

        public bool SaveModelFile(string filePath)
        {
            LastSavedPath = filePath;
            LastSavedModelName = _activeModelSlot == 1 ? "SS-AD-HOC-EXT" : "SS-FAKE-DALI";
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

            _ = Task.Run(() =>
            {
                if (fail)
                {
                    cb?.Invoke(8014, 9021, 0);
                    return;
                }

                EmitCapturePacket(cap, direction: 1, [0xAA, 0x55, 0x03]);
                EmitCapturePacket(cap, direction: 0, [0xAA, 0x55, 0x83]);
                cb?.Invoke(8012, 0, 0);
                cb?.Invoke(8013, 0, 0);
            });
        }

        public void WriteLedDriver() => _cb1?.Invoke(8016, 0, 0);
        public void ReadProgrammer() => _cb1?.Invoke(8007, 0, 0);
        public void WriteProgrammer() => _cb1?.Invoke(8010, 0, 0);
        public void DeleteLedDriver() { }
        public void Control() { }
        public void ControlCommand(int commandCode) { }
        public int GetChannelParameter(int channel, int paramId) => _params.GetValueOrDefault(paramId, 0);
        public IntPtr GetChannelParameterStr(int channel, int paramId) =>
            AllocAnsi(paramId == 1 ? (_activeModelSlot == 1 ? "SS-AD-HOC-EXT" : "SS-FAKE-DALI") : string.Empty);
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
        public void NicksV3GetNick(byte[] outBuffer521) { }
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
