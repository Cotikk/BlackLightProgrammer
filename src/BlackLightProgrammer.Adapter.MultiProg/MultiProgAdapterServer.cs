using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using BlackLightProgrammer.Adapter.MultiProg.Mapping;
using BlackLightProgrammer.Adapter.MultiProg.Protocol;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Rpc;
using BlackLightProgrammer.Core.Services;

namespace BlackLightProgrammer.Adapter.MultiProg;

internal sealed class MultiProgAdapterServer : IAsyncDisposable
{
    private sealed record CaptureWorkItem(CaptureFrameEntry? Entry, TaskCompletionSource? FlushAck);

    private static readonly AdapterCapabilities Capabilities = new(
        BrandId: "multiprog",
        DisplayName: "Inventronics Multi Programmer",
        Transports: [TransportKind.SerialCom, TransportKind.FeigNfc],
        SupportsDriverReadWrite: true,
        SupportsProgrammerMemory: false,
        SupportsReadbackVerify: true,
        SupportsVendorFileImport: true,
        SupportsVendorFileExport: true,
        SupportsRawCapture: true,
        VendorFileExtensions: [".ini"]);

    private readonly JsonRpcLineChannel _channel;
    private readonly Func<string, IMultiProgTransport> _transportFactory;
    private readonly Func<IReadOnlyList<DevicePortInfo>> _portDiscovery;
    private readonly Func<string, IMultiProgNfcBridge> _nfcBridgeFactory;
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private readonly SemaphoreSlim _ioGate = new(1, 1);
    private readonly WriteSafetyCoordinator _safetyCoordinator = new();
    private readonly Dictionary<string, DriverSchema> _schemaCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, ParameterValue>> _dryRunDriverMemory = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, ParameterValue>> _dryRunProgrammerMemory = new(StringComparer.OrdinalIgnoreCase);
    private readonly Channel<CaptureWorkItem> _captureChannel = Channel.CreateUnbounded<CaptureWorkItem>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly Task _capturePumpTask;

    private MultiProgPayloadPaths? _paths;
    private MultiProgCatalogStore? _catalog;
    private MultiProgSerialProtocol? _protocol;
    private MultiProgNfcProtocol? _nfcProtocol;
    private IMultiProgNfcBridge? _nfcBridge;
    private Exception? _capturePumpFailure;
    private bool _isConnected;
    private string? _connectedPortId;
    private TransportKind _connectedTransport = TransportKind.SerialCom;
    private bool _connectedDryRun;
    private bool _disposed;

    public MultiProgAdapterServer(JsonRpcLineChannel channel)
        : this(
            channel,
            port => new SerialPortMultiProgTransport(port),
            SerialPortMultiProgTransport.DiscoverSerialPorts)
    {
    }

    internal MultiProgAdapterServer(
        JsonRpcLineChannel channel,
        Func<string, IMultiProgTransport> transportFactory,
        Func<IReadOnlyList<DevicePortInfo>> portDiscovery,
        string? explicitVendorRoot = null,
        Func<string, IMultiProgNfcBridge>? nfcBridgeFactory = null)
    {
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
        _transportFactory = transportFactory ?? throw new ArgumentNullException(nameof(transportFactory));
        _portDiscovery = portDiscovery ?? throw new ArgumentNullException(nameof(portDiscovery));
        _nfcBridgeFactory = nfcBridgeFactory ?? (dir => new MultiProgFeigNfcBridge(dir));
        if (!string.IsNullOrWhiteSpace(explicitVendorRoot))
        {
            _paths = MultiProgPayloadLocator.Resolve(explicitVendorRoot);
        }

        _capturePumpTask = Task.Run(PumpCaptureFramesAsync);
    }

    public async Task RunAsync(CancellationToken ct = default)
    {
        while (!ct.IsCancellationRequested)
        {
            using JsonDocument? doc = await _channel.ReadNextMessageAsync(onStrayStdoutLine: null, ct).ConfigureAwait(false);
            if (doc is null)
            {
                break;
            }

            JsonRpcRequest? request;
            try
            {
                request = doc.RootElement.Deserialize<JsonRpcRequest>(JsonRpcSerializer.Options);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[Adapter.MultiProg] Failed to parse JSON-RPC request: {ex.Message}");
                continue;
            }

            if (request is null || string.IsNullOrWhiteSpace(request.Id) || string.IsNullOrWhiteSpace(request.Method))
            {
                continue;
            }

            JsonRpcResponse response;
            try
            {
                response = await HandleRequestAsync(request, ct).ConfigureAwait(false);
            }
            catch (ArgumentException ex)
            {
                response = JsonRpcResponse.Failure(request.Id, -32602, ex.Message);
            }
            catch (InvalidOperationException ex)
            {
                response = JsonRpcResponse.Failure(request.Id, -32001, ex.Message);
            }
            catch (FileNotFoundException ex)
            {
                response = JsonRpcResponse.Failure(request.Id, -32002, ex.Message);
            }
            catch (Exception ex)
            {
                response = JsonRpcResponse.Failure(request.Id, -32603, ex.Message);
            }

            await _channel.WriteMessageAsync(response, ct).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _captureChannel.Writer.TryComplete();
        try
        {
            await Task.WhenAny(_capturePumpTask, Task.Delay(500)).ConfigureAwait(false);
        }
        catch
        {
            // Ignore teardown errors.
        }

        _shutdownCts.Cancel();
        _shutdownCts.Dispose();
        _nfcBridge?.Dispose();
        _initGate.Dispose();
        _ioGate.Dispose();
    }

    private async Task<JsonRpcResponse> HandleRequestAsync(JsonRpcRequest request, CancellationToken ct)
    {
        switch (request.Method)
        {
            case "adapter.getCapabilities":
                return JsonRpcResponse.Success(request.Id, Capabilities);

            case "adapter.listPorts":
                return await HandleListPortsAsync(request.Id, ct).ConfigureAwait(false);

            case "adapter.listModels":
            {
                var catalog = await EnsureCatalogLoadedAsync(ct).ConfigureAwait(false);
                return JsonRpcResponse.Success(request.Id, catalog.Summaries);
            }

            case "adapter.getModelSchema":
            {
                var modelId = ReadRequiredStringParam(request.Params, "modelId");
                var (_, schema) = await ResolveModelAndSchemaAsync(modelId, ct).ConfigureAwait(false);
                return JsonRpcResponse.Success(request.Id, schema);
            }

            case "adapter.connect":
                return await HandleConnectAsync(request, ct).ConfigureAwait(false);

            case "adapter.disconnect":
                return await HandleDisconnectAsync(request.Id, ct).ConfigureAwait(false);

            case "adapter.readDriver":
                return await HandleReadDriverAsync(request, ct).ConfigureAwait(false);

            case "adapter.writeDriver":
                return await HandleWriteDriverAsync(request, ct).ConfigureAwait(false);

            case "adapter.readProgrammer":
                return await HandleReadProgrammerAsync(request, ct).ConfigureAwait(false);

            case "adapter.writeProgrammer":
                return await HandleWriteProgrammerAsync(request, ct).ConfigureAwait(false);

            case "adapter.importVendorFile":
                return await HandleImportVendorFileAsync(request, ct).ConfigureAwait(false);

            case "adapter.exportVendorFile":
                return await HandleExportVendorFileAsync(request, ct).ConfigureAwait(false);

            default:
                return JsonRpcResponse.Failure(request.Id, -32601, $"Unknown JSON-RPC method '{request.Method}'.");
        }
    }

    private async Task<JsonRpcResponse> HandleListPortsAsync(string requestId, CancellationToken ct)
    {
        var serialPorts = await Task.Run(() => _portDiscovery(), ct).ConfigureAwait(false);
        var combined = new List<DevicePortInfo>(serialPorts.Count + 4);
        combined.AddRange(serialPorts);

        try
        {
            var bridge = await EnsureNfcBridgeAsync(ct).ConfigureAwait(false);
            var nfcPorts = await Task.Run(() => bridge.DiscoverReaders(), ct).ConfigureAwait(false);
            combined.AddRange(nfcPorts);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Console.Error.WriteLine($"[Adapter.MultiProg] FEIG NFC discovery skipped: {ex.Message}");
        }

        return JsonRpcResponse.Success(requestId, combined);
    }

    private async Task<JsonRpcResponse> HandleConnectAsync(JsonRpcRequest request, CancellationToken ct)
    {
        var portId = ReadRequiredStringParam(request.Params, "portId").Trim();
        var transport = ReadRequiredTransportParam(request.Params, "transportKind");
        var dryRun = ReadOptionalBoolParam(request.Params, "dryRun") ?? false;

        if (transport != TransportKind.SerialCom && transport != TransportKind.FeigNfc)
        {
            throw new InvalidOperationException(
                $"Transport '{transport}' is not supported by MultiProg adapter; use SerialCom or FeigNfc.");
        }

        if (transport == TransportKind.FeigNfc && !dryRun)
        {
            var bridge = await EnsureNfcBridgeAsync(ct).ConfigureAwait(false);
            await _ioGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await Task.Run(
                    () => bridge.VerifyAndConfigureReader(
                        portId,
                        msg => QueueCaptureFrame(CaptureDirection.Info, transport.ToString(), msg)),
                    ct).ConfigureAwait(false);
            }
            finally
            {
                _ioGate.Release();
            }
        }

        _isConnected = true;
        _connectedPortId = portId;
        _connectedTransport = transport;
        _connectedDryRun = dryRun;

        QueueCaptureFrame(
            CaptureDirection.Info,
            transport.ToString(),
            $"Connected port={_connectedPortId} transport={transport} dryRun={dryRun}");
        await FlushCapturesAsync(ct).ConfigureAwait(false);

        return JsonRpcResponse.Success(request.Id, new { connected = true });
    }

    private async Task<JsonRpcResponse> HandleDisconnectAsync(string requestId, CancellationToken ct)
    {
        var prevPort = _connectedPortId ?? "none";
        var prevTransport = _connectedTransport;

        if (prevTransport == TransportKind.FeigNfc && !_connectedDryRun && _nfcBridge is not null)
        {
            await _ioGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await Task.Run(() => _nfcBridge.CloseTagSession(), ct).ConfigureAwait(false);
            }
            finally
            {
                _ioGate.Release();
            }
        }

        _isConnected = false;
        _connectedPortId = null;
        _connectedDryRun = false;

        QueueCaptureFrame(
            CaptureDirection.Info,
            prevTransport.ToString(),
            $"Disconnected port={prevPort}");
        await FlushCapturesAsync(ct).ConfigureAwait(false);

        return JsonRpcResponse.Success(requestId, new { disconnected = true });
    }

    private async Task<JsonRpcResponse> HandleReadDriverAsync(JsonRpcRequest request, CancellationToken ct)
    {
        EnsureConnected();
        var modelId = ReadOptionalStringParam(request.Params, "modelId");

        if (_connectedDryRun)
        {
            var catalog = await EnsureCatalogLoadedAsync(ct).ConfigureAwait(false);
            var model = !string.IsNullOrWhiteSpace(modelId)
                ? ResolveModelFromCatalog(catalog, modelId)
                : catalog.ResolveDefaultDryRunModel();
            var schema = GetOrBuildSchema(model);
            var snapshot = BuildDryRunSnapshot(model, schema, _dryRunDriverMemory);

            QueueCaptureFrame(
                CaptureDirection.Rx,
                _connectedTransport.ToString(),
                $"Dry-Run ReadDriver model={model.ModelId} port={_connectedPortId}");
            await FlushCapturesAsync(ct).ConfigureAwait(false);

            return JsonRpcResponse.Success(request.Id, snapshot);
        }

        _ = await EnsureCatalogLoadedAsync(ct).ConfigureAwait(false);

        await _ioGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            DriverSnapshot snapshot;
            if (_connectedTransport == TransportKind.FeigNfc)
            {
                var bridge = await EnsureNfcBridgeAsync(ct).ConfigureAwait(false);
                snapshot = await _nfcProtocol!.ReadDriverAsync(
                    bridge,
                    _connectedPortId!,
                    modelId,
                    QueueCaptureFrame,
                    ct).ConfigureAwait(false);
            }
            else
            {
                using var transport = _transportFactory(_connectedPortId!);
                snapshot = await _protocol!.ReadDriverAsync(
                    transport,
                    modelId,
                    QueueCaptureFrame,
                    ct).ConfigureAwait(false);
            }

            await FlushCapturesAsync(ct).ConfigureAwait(false);
            return JsonRpcResponse.Success(request.Id, snapshot);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    private async Task<JsonRpcResponse> HandleWriteDriverAsync(JsonRpcRequest request, CancellationToken ct)
    {
        EnsureConnected();
        var snapshot = ReadRequiredParam<DriverSnapshot>(request.Params, "snapshot");
        var callDryRun = ReadOptionalBoolParam(request.Params, "dryRun") ?? false;
        var isDryRun = _connectedDryRun || callDryRun;

        var (model, schema) = await ResolveModelAndSchemaAsync(snapshot.ModelId, ct).ConfigureAwait(false);
        ValidateSnapshot(schema, snapshot);

        if (isDryRun)
        {
            SaveDryRunSnapshot(model.ModelId, schema, snapshot, _dryRunDriverMemory);
            QueueCaptureFrame(
                CaptureDirection.Tx,
                _connectedTransport.ToString(),
                $"Dry-Run WriteDriver model={model.ModelId} port={_connectedPortId} params={snapshot.Values.Count}");
            await FlushCapturesAsync(ct).ConfigureAwait(false);
            return JsonRpcResponse.Success(request.Id, new { written = true, dryRun = true });
        }

        await _ioGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_connectedTransport == TransportKind.FeigNfc)
            {
                var bridge = await EnsureNfcBridgeAsync(ct).ConfigureAwait(false);
                await _nfcProtocol!.WriteDriverAsync(
                    bridge,
                    _connectedPortId!,
                    model,
                    schema,
                    snapshot,
                    QueueCaptureFrame,
                    ct).ConfigureAwait(false);
            }
            else
            {
                using var transport = _transportFactory(_connectedPortId!);
                await _protocol!.WriteDriverAsync(
                    transport,
                    model,
                    schema,
                    snapshot,
                    QueueCaptureFrame,
                    ct).ConfigureAwait(false);
            }

            await FlushCapturesAsync(ct).ConfigureAwait(false);
            return JsonRpcResponse.Success(request.Id, new { written = true, dryRun = false });
        }
        finally
        {
            _ioGate.Release();
        }
    }

    private async Task<JsonRpcResponse> HandleReadProgrammerAsync(JsonRpcRequest request, CancellationToken ct)
    {
        EnsureConnected();
        if (!_connectedDryRun)
        {
            throw new InvalidOperationException(
                "Offline programmer memory is not supported yet by Inventronics Multi Programmer adapter; use Driver Read/Write.");
        }

        var modelId = ReadOptionalStringParam(request.Params, "modelId");
        var catalog = await EnsureCatalogLoadedAsync(ct).ConfigureAwait(false);
        var model = !string.IsNullOrWhiteSpace(modelId)
            ? ResolveModelFromCatalog(catalog, modelId)
            : catalog.ResolveDefaultDryRunModel();
        var schema = GetOrBuildSchema(model);
        var snapshot = BuildDryRunSnapshot(model, schema, _dryRunProgrammerMemory);

        QueueCaptureFrame(
            CaptureDirection.Rx,
            _connectedTransport.ToString(),
            $"Dry-Run ReadProgrammer model={model.ModelId} port={_connectedPortId}");
        await FlushCapturesAsync(ct).ConfigureAwait(false);

        return JsonRpcResponse.Success(request.Id, snapshot);
    }

    private async Task<JsonRpcResponse> HandleWriteProgrammerAsync(JsonRpcRequest request, CancellationToken ct)
    {
        EnsureConnected();
        if (!_connectedDryRun)
        {
            throw new InvalidOperationException(
                "Offline programmer memory is not supported yet by Inventronics Multi Programmer adapter; use Driver Read/Write.");
        }

        var snapshot = ReadRequiredParam<DriverSnapshot>(request.Params, "snapshot");
        var (model, schema) = await ResolveModelAndSchemaAsync(snapshot.ModelId, ct).ConfigureAwait(false);
        ValidateSnapshot(schema, snapshot);

        SaveDryRunSnapshot(model.ModelId, schema, snapshot, _dryRunProgrammerMemory);
        QueueCaptureFrame(
            CaptureDirection.Tx,
            _connectedTransport.ToString(),
            $"Dry-Run WriteProgrammer model={model.ModelId} port={_connectedPortId} params={snapshot.Values.Count}");
        await FlushCapturesAsync(ct).ConfigureAwait(false);

        return JsonRpcResponse.Success(request.Id, new { written = true, dryRun = true });
    }

    private async Task<JsonRpcResponse> HandleImportVendorFileAsync(JsonRpcRequest request, CancellationToken ct)
    {
        var filePath = Path.GetFullPath(ReadRequiredStringParam(request.Params, "path"));
        var iniDoc = MultiProgIniCodec.ParseFile(filePath);
        var (model, schema) = await ResolveModelAndSchemaAsync(iniDoc.ModelInfo, ct).ConfigureAwait(false);
        var snapshot = MultiProgIniCodec.ToSnapshot(model, schema, iniDoc);

        QueueCaptureFrame(
            CaptureDirection.Info,
            _connectedTransport.ToString(),
            $"Imported MultiProg INI '{Path.GetFileName(filePath)}' (model={model.ModelId})");
        await FlushCapturesAsync(ct).ConfigureAwait(false);

        var vendorFileData = new VendorFileData(
            BrandId: "multiprog",
            ModelId: model.ModelId,
            FilePath: filePath,
            Snapshot: snapshot);

        return JsonRpcResponse.Success(request.Id, vendorFileData);
    }

    private async Task<JsonRpcResponse> HandleExportVendorFileAsync(JsonRpcRequest request, CancellationToken ct)
    {
        var filePath = Path.GetFullPath(ReadRequiredStringParam(request.Params, "path"));
        var snapshot = ReadRequiredParam<DriverSnapshot>(request.Params, "snapshot");

        var (model, schema) = await ResolveModelAndSchemaAsync(snapshot.ModelId, ct).ConfigureAwait(false);
        ValidateSnapshot(schema, snapshot);

        var iniText = MultiProgIniCodec.SerializeToIni(model, snapshot);
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        await File.WriteAllTextAsync(filePath, iniText, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct)
            .ConfigureAwait(false);

        QueueCaptureFrame(
            CaptureDirection.Info,
            _connectedTransport.ToString(),
            $"Exported MultiProg INI '{Path.GetFileName(filePath)}' (model={model.ModelId})");
        await FlushCapturesAsync(ct).ConfigureAwait(false);

        return JsonRpcResponse.Success(request.Id, new { exported = true, path = filePath });
    }

    private void ValidateSnapshot(DriverSchema schema, DriverSnapshot snapshot)
    {
        var report = _safetyCoordinator.BuildPreflight(schema, snapshot, liveReadBaseline: null);
        if (!report.IsValid)
        {
            var summary = string.Join("; ", report.ValidationIssues.Select(i => i.Message));
            throw new InvalidOperationException($"Parameter validation failed: {summary}");
        }
    }

    private static DriverSnapshot BuildDryRunSnapshot(
        MultiProgCatalogModel model,
        DriverSchema schema,
        Dictionary<string, Dictionary<string, ParameterValue>> memory)
    {
        Dictionary<string, ParameterValue> values;
        if (memory.TryGetValue(model.ModelId, out var stored))
        {
            values = new Dictionary<string, ParameterValue>(stored, StringComparer.OrdinalIgnoreCase);
        }
        else
        {
            values = schema.Parameters.ToDictionary(
                p => p.Key,
                p => p.DefaultValue,
                StringComparer.OrdinalIgnoreCase);
            memory[model.ModelId] = new Dictionary<string, ParameterValue>(values, StringComparer.OrdinalIgnoreCase);
        }

        return new DriverSnapshot(
            BrandId: "multiprog",
            ModelId: model.ModelId,
            ReportedHardwareModelId: model.ModelId,
            Values: values,
            IsFromLiveRead: true);
    }

    private static void SaveDryRunSnapshot(
        string modelId,
        DriverSchema schema,
        DriverSnapshot incoming,
        Dictionary<string, Dictionary<string, ParameterValue>> memory)
    {
        var merged = schema.Parameters.ToDictionary(
            p => p.Key,
            p => p.DefaultValue,
            StringComparer.OrdinalIgnoreCase);

        foreach (var (key, val) in incoming.Values)
        {
            merged[key] = val;
        }

        memory[modelId] = merged;
    }

    private async Task<(MultiProgCatalogModel Model, DriverSchema Schema)> ResolveModelAndSchemaAsync(
        string modelId,
        CancellationToken ct)
    {
        var catalog = await EnsureCatalogLoadedAsync(ct).ConfigureAwait(false);
        var model = ResolveModelFromCatalog(catalog, modelId);
        return (model, GetOrBuildSchema(model));
    }

    private static MultiProgCatalogModel ResolveModelFromCatalog(MultiProgCatalogStore catalog, string modelId)
    {
        if (!catalog.ByModelId.TryGetValue(modelId.Trim(), out var model))
        {
            throw new InvalidOperationException($"Unknown MultiProg model '{modelId}'.");
        }

        return model;
    }

    private DriverSchema GetOrBuildSchema(MultiProgCatalogModel model)
    {
        if (_schemaCache.TryGetValue(model.ModelId, out var cached))
        {
            return cached;
        }

        var built = MultiProgSchemaBuilder.BuildSchema(model);
        _schemaCache[model.ModelId] = built;
        return built;
    }

    private async Task<MultiProgCatalogStore> EnsureCatalogLoadedAsync(CancellationToken ct)
    {
        if (_catalog is not null)
        {
            return _catalog;
        }

        await _initGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_catalog is not null)
            {
                return _catalog;
            }

            _paths ??= MultiProgPayloadLocator.Resolve();
            var catalog = await Task.Run(
                () => MultiProgCatalogStore.LoadFromFile(_paths.CatalogJsonPath),
                ct).ConfigureAwait(false);
            _catalog = catalog;
            _protocol = new MultiProgSerialProtocol(catalog);
            _nfcProtocol = new MultiProgNfcProtocol(catalog);
            return catalog;
        }
        finally
        {
            _initGate.Release();
        }
    }

    private async Task<IMultiProgNfcBridge> EnsureNfcBridgeAsync(CancellationToken ct)
    {
        if (_nfcBridge is not null)
        {
            return _nfcBridge;
        }

        await _initGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_nfcBridge is not null)
            {
                return _nfcBridge;
            }

            _paths ??= MultiProgPayloadLocator.Resolve();
            _nfcBridge = _nfcBridgeFactory(_paths.IntelligentDriverDir);
            return _nfcBridge;
        }
        finally
        {
            _initGate.Release();
        }
    }

    private void EnsureConnected()
    {
        if (!_isConnected || string.IsNullOrWhiteSpace(_connectedPortId))
        {
            throw new InvalidOperationException("Not connected to a MultiProg port. Connect before driver I/O.");
        }
    }

    private void QueueCaptureFrame(CaptureDirection direction, string transport, string summary) =>
        QueueCaptureFrame(direction, transport, summary, hexPayload: null);

    private void QueueCaptureFrame(CaptureDirection direction, string transport, string summary, string? hexPayload)
    {
        if (_disposed)
        {
            return;
        }

        var entry = new CaptureFrameEntry(
            TimestampUtc: DateTimeOffset.UtcNow,
            BrandId: "multiprog",
            Direction: direction,
            Transport: transport,
            Summary: summary,
            HexPayload: hexPayload);

        _captureChannel.Writer.TryWrite(new CaptureWorkItem(entry, FlushAck: null));
    }

    private async Task FlushCapturesAsync(CancellationToken ct)
    {
        if (_disposed)
        {
            return;
        }

        if (_capturePumpFailure is not null)
        {
            throw _capturePumpFailure;
        }

        var ack = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_captureChannel.Writer.TryWrite(new CaptureWorkItem(Entry: null, FlushAck: ack)))
        {
            return;
        }

        await ack.Task.WaitAsync(ct).ConfigureAwait(false);
    }

    private async Task PumpCaptureFramesAsync()
    {
        try
        {
            await foreach (var item in _captureChannel.Reader.ReadAllAsync(_shutdownCts.Token).ConfigureAwait(false))
            {
                if (item.Entry is not null)
                {
                    var notification = JsonRpcNotification.Create("capture.frame", item.Entry);
                    await _channel.WriteMessageAsync(notification, _shutdownCts.Token).ConfigureAwait(false);
                }

                item.FlushAck?.TrySetResult();
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (Exception ex)
        {
            _capturePumpFailure = ex;
        }
    }

    private static string ReadRequiredStringParam(JsonElement? @params, string name)
    {
        var value = ReadOptionalStringParam(@params, name);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"Missing required parameter '{name}'.");
        }

        return value;
    }

    private static string? ReadOptionalStringParam(JsonElement? @params, string name)
    {
        if (!@params.HasValue || @params.Value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var prop in @params.Value.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() : null;
            }
        }

        return null;
    }

    private static bool? ReadOptionalBoolParam(JsonElement? @params, string name)
    {
        if (!@params.HasValue || @params.Value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var prop in @params.Value.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return prop.Value.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => null
                };
            }
        }

        return null;
    }

    private static TransportKind ReadRequiredTransportParam(JsonElement? @params, string name)
    {
        if (!@params.HasValue || @params.Value.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException($"Missing required parameter '{name}'.");
        }

        foreach (var prop in @params.Value.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                if (prop.Value.ValueKind == JsonValueKind.String &&
                    Enum.TryParse<TransportKind>(prop.Value.GetString(), ignoreCase: true, out var parsed))
                {
                    return parsed;
                }

                if (prop.Value.ValueKind == JsonValueKind.Number &&
                    prop.Value.TryGetInt32(out var num) &&
                    Enum.IsDefined(typeof(TransportKind), num))
                {
                    return (TransportKind)num;
                }
            }
        }

        throw new ArgumentException($"Invalid or missing parameter '{name}'.");
    }

    private static T ReadRequiredParam<T>(JsonElement? @params, string name)
    {
        if (!@params.HasValue || @params.Value.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException($"Missing required parameter '{name}'.");
        }

        foreach (var prop in @params.Value.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                var result = prop.Value.Deserialize<T>(JsonRpcSerializer.Options);
                if (result is null)
                {
                    throw new ArgumentException($"Parameter '{name}' could not be deserialized.");
                }

                return result;
            }
        }

        throw new ArgumentException($"Missing required parameter '{name}'.");
    }
}
