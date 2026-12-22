using System.IO;
using System.Text.Json;
using System.Threading.Channels;
using BlackLightProgrammer.Adapter.Tridonic.Catalog;
using BlackLightProgrammer.Adapter.Tridonic.Codec;
using BlackLightProgrammer.Adapter.Tridonic.Mapping;
using BlackLightProgrammer.Adapter.Tridonic.Protocol;
using BlackLightProgrammer.Adapter.Tridonic.Runtime;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Rpc;
using BlackLightProgrammer.Core.Services;

namespace BlackLightProgrammer.Adapter.Tridonic;

internal sealed class TridonicAdapterServer : IAsyncDisposable
{
    private sealed record CaptureWorkItem(CaptureFrameEntry? Entry, TaskCompletionSource? FlushAck);

    private static readonly AdapterCapabilities Capabilities = new(
        BrandId: "tridonic",
        DisplayName: "Tridonic",
        Transports: [TransportKind.FeigNfc],
        SupportsDriverReadWrite: true,
        SupportsProgrammerMemory: false,
        SupportsReadbackVerify: true,
        SupportsVendorFileImport: true,
        SupportsVendorFileExport: true,
        SupportsRawCapture: true,
        VendorFileExtensions: [".trgf"])
    {
        VerifiesDuringWrite = true
    };

    private readonly JsonRpcLineChannel _channel;
    private readonly string? _explicitVendorRoot;
    private readonly Func<TridonicVendorRuntime, ITridonicNfcBridge> _nfcBridgeFactory;
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private readonly SemaphoreSlim _ioGate = new(1, 1);
    private readonly WriteSafetyCoordinator _safetyCoordinator = new();
    private readonly Channel<CaptureWorkItem> _captureChannel = Channel.CreateUnbounded<CaptureWorkItem>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly Task _capturePumpTask;

    private TridonicVendorRuntime? _runtime;
    private TridonicCatalogStore? _catalog;
    private TridonicTrgfCodec? _trgfCodec;
    private TridonicNfcProtocol? _protocol;
    private ITridonicNfcBridge? _nfcBridge;
    private Exception? _capturePumpFailure;
    private bool _isConnected;
    private string? _connectedPortId;
    private bool _disposed;

    public TridonicAdapterServer(JsonRpcLineChannel channel)
        : this(channel, explicitVendorRoot: null, nfcBridgeFactory: null)
    {
    }

    internal TridonicAdapterServer(
        JsonRpcLineChannel channel,
        string? explicitVendorRoot,
        Func<TridonicVendorRuntime, ITridonicNfcBridge>? nfcBridgeFactory = null)
    {
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
        _explicitVendorRoot = explicitVendorRoot;
        _nfcBridgeFactory = nfcBridgeFactory ?? (rt => new TridonicFeigNfcBridge(rt));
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
                Console.Error.WriteLine($"[Adapter.Tridonic] Failed to parse JSON-RPC request: {ex.Message}");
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
                await EnsureInitializedAsync(ct).ConfigureAwait(false);
                return JsonRpcResponse.Success(request.Id, _catalog!.Summaries);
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

            case "adapter.probeDriverPresence":
                return await HandleProbeDriverPresenceAsync(request, ct).ConfigureAwait(false);

            case "adapter.writeDriver":
                return await HandleWriteDriverAsync(request, ct).ConfigureAwait(false);

            case "adapter.importVendorFile":
                return await HandleImportVendorFileAsync(request, ct).ConfigureAwait(false);

            case "adapter.exportVendorFile":
                return await HandleExportVendorFileAsync(request, ct).ConfigureAwait(false);

            case "adapter.readProgrammer":
            case "adapter.writeProgrammer":
                throw new InvalidOperationException("Offline programmer memory is not supported by Tridonic FEIG NFC adapter.");

            default:
                return JsonRpcResponse.Failure(request.Id, -32601, $"Unknown JSON-RPC method '{request.Method}'.");
        }
    }

    private async Task<JsonRpcResponse> HandleListPortsAsync(string requestId, CancellationToken ct)
    {
        try
        {
            await EnsureInitializedAsync(ct).ConfigureAwait(false);
            var ports = await Task.Run(() => _nfcBridge!.DiscoverReaders(), ct).ConfigureAwait(false);
            return JsonRpcResponse.Success(requestId, ports);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Console.Error.WriteLine($"[Adapter.Tridonic] FEIG NFC discovery skipped: {ex.Message}");
            return JsonRpcResponse.Success(requestId, Array.Empty<DevicePortInfo>());
        }
    }

    private async Task<JsonRpcResponse> HandleConnectAsync(JsonRpcRequest request, CancellationToken ct)
    {
        var portId = ReadRequiredStringParam(request.Params, "portId").Trim();
        var transport = ReadRequiredTransportParam(request.Params, "transportKind");
        if (transport != TransportKind.FeigNfc)
        {
            throw new InvalidOperationException(
                $"Transport '{transport}' is not supported by Tridonic adapter; use FeigNfc.");
        }

        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        await _ioGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await Task.Run(
                () => _nfcBridge!.ConnectReader(
                    portId,
                    msg => QueueCaptureFrame(CaptureDirection.Info, TransportKind.FeigNfc.ToString(), msg, null)),
                ct).ConfigureAwait(false);
        }
        finally
        {
            _ioGate.Release();
        }

        _isConnected = true;
        _connectedPortId = portId;
        QueueCaptureFrame(
            CaptureDirection.Info,
            TransportKind.FeigNfc.ToString(),
            $"Connected Tridonic FEIG NFC reader port={portId}",
            null);
        await FlushCapturesAsync(ct).ConfigureAwait(false);

        return JsonRpcResponse.Success(request.Id, new { connected = true });
    }

    private async Task<JsonRpcResponse> HandleDisconnectAsync(string requestId, CancellationToken ct)
    {
        var prevPort = _connectedPortId ?? "none";
        if (_nfcBridge is not null)
        {
            await _ioGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                await Task.Run(() => _nfcBridge.DisconnectReader(), ct).ConfigureAwait(false);
            }
            finally
            {
                _ioGate.Release();
            }
        }

        _isConnected = false;
        _connectedPortId = null;

        QueueCaptureFrame(
            CaptureDirection.Info,
            TransportKind.FeigNfc.ToString(),
            $"Disconnected port={prevPort}",
            null);
        await FlushCapturesAsync(ct).ConfigureAwait(false);

        return JsonRpcResponse.Success(requestId, new { disconnected = true });
    }

    private async Task<JsonRpcResponse> HandleReadDriverAsync(JsonRpcRequest request, CancellationToken ct)
    {
        EnsureConnected();
        await EnsureInitializedAsync(ct).ConfigureAwait(false);

        await _ioGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var (snapshot, _) = await _protocol!.ReadDriverAsync(
                _nfcBridge!,
                QueueCaptureFrame,
                ct).ConfigureAwait(false);
            await FlushCapturesAsync(ct).ConfigureAwait(false);
            return JsonRpcResponse.Success(request.Id, snapshot);
        }
        finally
        {
            _ioGate.Release();
        }
    }

    private async Task<JsonRpcResponse> HandleProbeDriverPresenceAsync(JsonRpcRequest request, CancellationToken ct)
    {
        EnsureConnected();
        var modelId = ReadOptionalStringParam(request.Params, "modelId");
        await EnsureInitializedAsync(ct).ConfigureAwait(false);

        await _ioGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var probe = await _protocol!.ProbeDriverPresenceAsync(_nfcBridge!, modelId, ct).ConfigureAwait(false);
            return JsonRpcResponse.Success(request.Id, probe);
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
        var (model, schema) = await ResolveModelAndSchemaAsync(snapshot.ModelId, ct).ConfigureAwait(false);

        var preflight = _safetyCoordinator.BuildPreflight(schema, snapshot, liveReadBaseline: null);
        if (!preflight.IsValid)
        {
            var summary = string.Join("; ", preflight.ValidationIssues.Select(i => i.Message));
            throw new InvalidOperationException($"Parameter validation failed: {summary}");
        }

        await _ioGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _protocol!.WriteDriverAsync(
                _nfcBridge!,
                model,
                schema,
                snapshot,
                QueueCaptureFrame,
                ct).ConfigureAwait(false);
            await FlushCapturesAsync(ct).ConfigureAwait(false);
            return JsonRpcResponse.Success(request.Id, new { written = true });
        }
        finally
        {
            _ioGate.Release();
        }
    }

    private async Task<JsonRpcResponse> HandleImportVendorFileAsync(JsonRpcRequest request, CancellationToken ct)
    {
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        var filePath = Path.GetFullPath(ReadRequiredStringParam(request.Params, "path"));
        var meta = await Task.Run(() => _trgfCodec!.ReadTrgfWithMetadata(filePath), ct).ConfigureAwait(false);

        var model = _catalog!.TryFindByGtin(meta.PrimaryGtin)
                    ?? _catalog.TryFindByModelId(meta.OrderNr)
                    ?? new TridonicCatalogModel(
                        ModelId: string.IsNullOrWhiteSpace(meta.OrderNr) ? meta.PrimaryGtin.ToString() : meta.OrderNr,
                        ModelName: meta.DeviceName,
                        Series: "Tridonic",
                        Gtin: meta.PrimaryGtin,
                        ArticleId: 0,
                        NfcType: 3,
                        OutputPowerW: 0,
                        DataFileName: string.Empty,
                        NumberOfLogicalGearUnits: 1,
                        OemLockInfoAddr: 0,
                        TunableWhite: false);

        _catalog.RegisterCachedTrgf(filePath, model.ModelId, meta.PrimaryGtin, meta.RelatedGtins, meta.RelatedOrderNrs);

        var schema = TridonicSchemaMapper.BuildSchema(model, meta.DeviceDataVm, "TRGF", meta.FirmwareVersion);
        var snapshot = TridonicSchemaMapper.BuildSnapshotFromDeviceData(model, schema, meta.DeviceDataVm, tagIdentity: null, isFromLiveRead: false);

        QueueCaptureFrame(
            CaptureDirection.Info,
            TransportKind.FeigNfc.ToString(),
            $"Imported Tridonic TRGF '{Path.GetFileName(filePath)}' (model={model.ModelId}, gtin={meta.PrimaryGtin})",
            null);
        await FlushCapturesAsync(ct).ConfigureAwait(false);

        return JsonRpcResponse.Success(
            request.Id,
            new VendorFileData(
                BrandId: "tridonic",
                ModelId: model.ModelId,
                FilePath: filePath,
                Snapshot: snapshot));
    }

    private async Task<JsonRpcResponse> HandleExportVendorFileAsync(JsonRpcRequest request, CancellationToken ct)
    {
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        var filePath = Path.GetFullPath(ReadRequiredStringParam(request.Params, "path"));
        var snapshot = ReadRequiredParam<DriverSnapshot>(request.Params, "snapshot");

        var (model, schema) = await ResolveModelAndSchemaAsync(snapshot.ModelId, ct).ConfigureAwait(false);
        var resolved = _catalog!.ResolveDeviceData(model, _trgfCodec!);
        var vmClone = _catalog.CloneDeviceDataVm(resolved.DeviceDataVm);
        TridonicSchemaMapper.ApplySnapshotToDeviceData(vmClone, schema, snapshot);

        await Task.Run(() => _trgfCodec!.WriteTrgf(filePath, vmClone), ct).ConfigureAwait(false);

        QueueCaptureFrame(
            CaptureDirection.Info,
            TransportKind.FeigNfc.ToString(),
            $"Exported Tridonic TRGF '{Path.GetFileName(filePath)}' (model={model.ModelId})",
            null);
        await FlushCapturesAsync(ct).ConfigureAwait(false);

        return JsonRpcResponse.Success(request.Id, new { exported = true, path = filePath });
    }

    private async Task<(TridonicCatalogModel Model, DriverSchema Schema)> ResolveModelAndSchemaAsync(
        string modelId,
        CancellationToken ct)
    {
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        var model = _catalog!.TryFindByModelId(modelId)
            ?? throw new InvalidOperationException($"Unknown Tridonic model '{modelId}'.");
        var resolved = _catalog.ResolveDeviceData(model, _trgfCodec!);
        var schema = TridonicSchemaMapper.BuildSchema(model, resolved.DeviceDataVm, resolved.SchemaSource);
        return (model, schema);
    }

    private async Task EnsureInitializedAsync(CancellationToken ct)
    {
        if (_catalog is not null && _trgfCodec is not null && _protocol is not null && _nfcBridge is not null)
        {
            return;
        }

        await _initGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_catalog is not null && _trgfCodec is not null && _protocol is not null && _nfcBridge is not null)
            {
                return;
            }

            await Task.Run(() =>
            {
                var paths = TridonicPayloadLocator.Resolve(_explicitVendorRoot);
                _runtime = TridonicVendorRuntime.GetOrLoad(paths);
                _catalog = new TridonicCatalogStore(_runtime);
                _trgfCodec = new TridonicTrgfCodec(_runtime);
                _protocol = new TridonicNfcProtocol(_runtime, _catalog, _trgfCodec);
                _nfcBridge = _nfcBridgeFactory(_runtime);
            }, ct).ConfigureAwait(false);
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
            throw new InvalidOperationException("Not connected to a FEIG NFC reader. Connect before Tridonic driver I/O.");
        }
    }

    private void QueueCaptureFrame(CaptureDirection direction, string transport, string summary, string? hexPayload)
    {
        if (_disposed)
        {
            return;
        }

        var entry = new CaptureFrameEntry(
            TimestampUtc: DateTimeOffset.UtcNow,
            BrandId: "tridonic",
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
