using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using BlackLightProgrammer.Adapter.Sosen.Mapping;
using BlackLightProgrammer.Adapter.Sosen.Native;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Rpc;

namespace BlackLightProgrammer.Adapter.Sosen;

internal sealed class SosenAdapterServer : IAsyncDisposable
{
    private sealed record CaptureWorkItem(CaptureFrameEntry? Entry, TaskCompletionSource? FlushAck);

    private sealed class PendingNativeOperation
    {
        public PendingNativeOperation(string name, HashSet<int> successEvents, HashSet<int> failureEvents)
        {
            Name = name;
            SuccessEvents = successEvents;
            FailureEvents = failureEvents;
        }

        public string Name { get; }
        public HashSet<int> SuccessEvents { get; }
        public HashSet<int> FailureEvents { get; }
        public TaskCompletionSource<SosenCallbackEvent> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed record AdHocModelEntry(
        string ModelId,
        DriverSchema Schema,
        byte[] ModelBuffer,
        string NativeModelName);

    private sealed record ResolvedModelContext(
        string ModelId,
        string ExpectedNativeName,
        DriverSchema Schema);

    private sealed class CatalogCache
    {
        public required IReadOnlyList<SosenCatalogEntry> Entries { get; init; }
        public required IReadOnlyList<DriverModelSummary> Summaries { get; init; }
        public required Dictionary<string, SosenCatalogEntry> ByModelId { get; init; }
        public required Dictionary<string, List<SosenCatalogEntry>> ByNativeModelName { get; init; }
    }

    private static readonly TimeSpan NativeOperationTimeout = TimeSpan.FromSeconds(20);
    private static readonly Regex ParenComPortRegex = new(@"\(\s*(COM\d+)\s*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex TokenComPortRegex = new(@"\b(COM\d+)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly AdapterCapabilities Capabilities = new(
        BrandId: SosenSchemaMapper.BrandId,
        DisplayName: "Sosen Programmer",
        Transports: [TransportKind.SerialCom, TransportKind.FeigNfc, TransportKind.DaliBus],
        SupportsDriverReadWrite: true,
        SupportsProgrammerMemory: true,
        SupportsReadbackVerify: true,
        SupportsVendorFileImport: true,
        SupportsVendorFileExport: true,
        SupportsRawCapture: true,
        VendorFileExtensions: [".dbo", ".db", ".ssl", ".mdl"]);

    private readonly JsonRpcLineChannel _channel;
    private readonly SosenNativeBridge _bridge;
    private readonly string _callerBaseDirectory;
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private readonly Dictionary<string, AdHocModelEntry> _adHocModels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, byte[]> _preservedModelBuffers = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _preservedBuffersLock = new();
    private readonly Dictionary<string, Dictionary<string, ParameterValue>> _dryRunDriverMemory = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, ParameterValue>> _dryRunProgrammerMemory = new(StringComparer.OrdinalIgnoreCase);
    private readonly Channel<CaptureWorkItem> _captureChannel = Channel.CreateUnbounded<CaptureWorkItem>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly Task _capturePumpTask;
    private readonly object _callbackWaiterLock = new();

    private CatalogCache? _catalog;
    private PendingNativeOperation? _pendingNativeOp;
    private List<SosenHandshakeIdentity>? _activeConnectIdentities;
    private Exception? _capturePumpFailure;
    private bool _isConnected;
    private string? _connectedPortId;
    private TransportKind _connectedTransport = TransportKind.SerialCom;
    private bool _connectedDryRun;
    private bool _disposed;

    public SosenAdapterServer(JsonRpcLineChannel channel)
        : this(channel, new SosenNativeBridge())
    {
    }

    internal SosenAdapterServer(JsonRpcLineChannel channel, SosenNativeBridge bridge)
    {
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _callerBaseDirectory = Environment.CurrentDirectory;

        _bridge.RawFrameCaptured += OnBridgeRawFrameCaptured;
        _bridge.CallbackReceived += OnBridgeCallbackReceived;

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
                Console.Error.WriteLine($"[Adapter.Sosen] Failed to parse JSON-RPC request: {ex.Message}");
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

        _bridge.RawFrameCaptured -= OnBridgeRawFrameCaptured;
        _bridge.CallbackReceived -= OnBridgeCallbackReceived;

        lock (_callbackWaiterLock)
        {
            _pendingNativeOp?.Completion.TrySetCanceled();
            _pendingNativeOp = null;
        }

        if (_isConnected && !_connectedDryRun && _bridge.IsInitialized)
        {
            try
            {
                _bridge.Disconnect();
            }
            catch
            {
                // Best-effort hardware disconnect during shutdown.
            }
        }

        _captureChannel.Writer.TryComplete();
        try
        {
            await Task.WhenAny(_capturePumpTask, Task.Delay(500)).ConfigureAwait(false);
        }
        catch
        {
            // Ignore capture pump teardown exceptions.
        }

        _shutdownCts.Cancel();
        _shutdownCts.Dispose();
        _initGate.Dispose();
        _bridge.Dispose();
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
                CatalogCache catalog = await EnsureCatalogLoadedAsync(ct).ConfigureAwait(false);
                return JsonRpcResponse.Success(request.Id, catalog.Summaries);
            }

            case "adapter.getModelSchema":
                return await HandleGetModelSchemaAsync(request, ct).ConfigureAwait(false);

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
        await EnsureNativeInitializedAsync(ct).ConfigureAwait(false);
        IReadOnlyList<SosenPortEntry> nativePorts = await Task.Run(() => _bridge.EnumeratePorts(), ct).ConfigureAwait(false);
        if (nativePorts.Count == 0)
        {
            return JsonRpcResponse.Success(requestId, Array.Empty<DevicePortInfo>());
        }

        var result = new List<DevicePortInfo>(nativePorts.Count);
        var seenPortIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (SosenPortEntry port in nativePorts.OrderBy(p => IsDmxAlias(p) ? 1 : 0))
        {
            DevicePortInfo mapped = ToDevicePortInfo(port);
            if (!seenPortIds.Add(mapped.PortId))
            {
                continue;
            }

            result.Add(mapped);
        }

        return JsonRpcResponse.Success(requestId, result);
    }

    private async Task<JsonRpcResponse> HandleGetModelSchemaAsync(JsonRpcRequest request, CancellationToken ct)
    {
        string modelId = RequireStringParam(request.Params, "modelId");
        CatalogCache? catalog = await EnsureCatalogIfNeededForModelAsync(modelId, ct).ConfigureAwait(false);

        DriverSchema schema = await Task.Run(
            () => LoadAndBuildModelContext(catalog, modelId, channel: 0).Schema,
            ct).ConfigureAwait(false);
        return JsonRpcResponse.Success(request.Id, schema);
    }

    private async Task<JsonRpcResponse> HandleConnectAsync(JsonRpcRequest request, CancellationToken ct)
    {
        string portId = RequireStringParam(request.Params, "portId");
        var transportKind = GetEnumParam(request.Params, "transportKind", TransportKind.SerialCom);
        bool dryRun = GetBoolParam(request.Params, "dryRun", defaultValue: false);

        await DisconnectActiveLivePortIfNeededAsync(ct).ConfigureAwait(false);

        if (dryRun)
        {
            _isConnected = true;
            _connectedPortId = portId;
            _connectedTransport = transportKind;
            _connectedDryRun = true;

            await EmitCaptureAndFlushAsync(
                CaptureDirection.Info,
                $"Connected to {portId} ({transportKind}, dryRun=True)",
                hexPayload: null,
                ct).ConfigureAwait(false);

            return JsonRpcResponse.Success(request.Id, new { connected = true });
        }

        await EnsureNativeInitializedAsync(ct).ConfigureAwait(false);
        IReadOnlyList<SosenPortEntry> nativePorts = await Task.Run(() => _bridge.EnumeratePorts(), ct).ConfigureAwait(false);
        SosenPortEntry matched = MatchPort(nativePorts, portId)
            ?? throw new InvalidOperationException(
                $"Sosen hardware port '{portId}' was not found by Programmer3.dll. Connect the programmer or enable Dry-Run.");

        await Task.Run(() => _bridge.SelectPort(matched.Index), ct).ConfigureAwait(false);

        var connectIdentities = new List<SosenHandshakeIdentity>();
        lock (_callbackWaiterLock)
        {
            _activeConnectIdentities = connectIdentities;
        }

        SosenHandshakeIdentity? primaryIdentity = null;
        IReadOnlyList<string> nickSlots = Array.Empty<string>();
        try
        {
            await ExecuteNativeOperationAsync(
                operationName: "Connect",
                successEvents: [101, 102, 104, 8004, 8018],
                failureEvents: [2, 3, 4, 103, 105, 106, 201, 1700, 8001, 8005, 8019],
                invokeNative: () => _bridge.Connect(),
                ct: ct).ConfigureAwait(false);

            List<SosenHandshakeIdentity> observedIdentities;
            lock (_callbackWaiterLock)
            {
                observedIdentities = [.. connectIdentities];
            }

            primaryIdentity = observedIdentities.LastOrDefault(id => id.DriverIdHex is not null)
                              ?? observedIdentities.LastOrDefault();

            if (matched.PortClass == (int)SosenPortClass.SerialCom)
            {
                byte[] nickBuf = await Task.Run(() => _bridge.GetNickBuffer(), ct).ConfigureAwait(false);
                nickSlots = SosenProtocolVerifier.ParseNickBuffer(nickBuf);

                if (observedIdentities.Count == 0 && nickSlots.Count == 0)
                {
                    await EmitCaptureAndFlushAsync(
                        CaptureDirection.Error,
                        $"Sosen handshake identity verification failed on '{portId}': no valid Sosen programmer signature or device identity received.",
                        hexPayload: null,
                        ct).ConfigureAwait(false);

                    throw new InvalidOperationException(
                        $"Sosen programmer handshake identity verification failed on '{portId}': no valid Sosen programmer signature (D1 24 / CRC-16) or device identity was received. Check that a Sosen programmer is attached to this port.");
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            bool hadVerifiedRx;
            lock (_callbackWaiterLock)
            {
                hadVerifiedRx = connectIdentities.Count > 0;
            }

            await SafeDisconnectOnConnectFailureAsync().ConfigureAwait(false);
            await TryFlushCapturesBestEffortAsync().ConfigureAwait(false);

            if (matched.PortClass == (int)SosenPortClass.SerialCom && !hadVerifiedRx)
            {
                throw new InvalidOperationException(
                    $"No Sosen programmer responded on '{portId}' ({ex.Message}). Verify a Sosen programmer is connected to this COM port and not another brand's programmer (e.g. Inventronics).",
                    ex);
            }

            throw;
        }
        finally
        {
            lock (_callbackWaiterLock)
            {
                if (ReferenceEquals(_activeConnectIdentities, connectIdentities))
                {
                    _activeConnectIdentities = null;
                }
            }
        }

        _isConnected = true;
        _connectedPortId = portId;
        _connectedTransport = transportKind;
        _connectedDryRun = false;

        string identitySummary = FormatVerifiedIdentitySummary(primaryIdentity, nickSlots);
        await EmitCaptureAndFlushAsync(
            CaptureDirection.Info,
            $"Connected to {portId} ({transportKind}, Sosen PortClass={matched.PortClass}{identitySummary})",
            hexPayload: null,
            ct).ConfigureAwait(false);

        return JsonRpcResponse.Success(request.Id, new { connected = true });
    }

    private async Task<JsonRpcResponse> HandleDisconnectAsync(string requestId, CancellationToken ct)
    {
        string previousPort = _connectedPortId ?? "none";
        bool disconnectedHardware = await DisconnectActiveLivePortIfNeededAsync(ct).ConfigureAwait(false);
        if (!disconnectedHardware)
        {
            await EmitCaptureAndFlushAsync(
                CaptureDirection.Info,
                $"Disconnected from {previousPort}",
                hexPayload: null,
                ct).ConfigureAwait(false);
        }

        return JsonRpcResponse.Success(requestId, new { disconnected = true });
    }

    private async Task<bool> DisconnectActiveLivePortIfNeededAsync(CancellationToken ct)
    {
        string previousPort = _connectedPortId ?? "none";
        bool wasLiveConnected = _isConnected && !_connectedDryRun;

        _isConnected = false;
        _connectedPortId = null;
        _connectedDryRun = false;

        if (!wasLiveConnected || !_bridge.IsInitialized)
        {
            return false;
        }

        await Task.Run(() => _bridge.Disconnect(), ct).ConfigureAwait(false);
        await EmitCaptureAndFlushAsync(
            CaptureDirection.Info,
            $"Disconnected from {previousPort}",
            hexPayload: null,
            ct).ConfigureAwait(false);
        return true;
    }

    private async Task<JsonRpcResponse> HandleReadDriverAsync(JsonRpcRequest request, CancellationToken ct)
    {
        EnsureConnected(allowDryRun: false);
        string? requestedModelId = GetOptionalStringParam(request.Params, "modelId");
        TargetAddress? target = GetOptionalParam<TargetAddress>(request.Params, "target");
        int channel = ResolveChannel(target);

        if (_connectedDryRun)
        {
            if (string.IsNullOrWhiteSpace(requestedModelId))
            {
                throw new ArgumentException("Dry-Run ReadDriver requires a selected modelId.", "modelId");
            }

            CatalogCache? dryCatalog = await EnsureCatalogIfNeededForModelAsync(requestedModelId, ct).ConfigureAwait(false);
            ResolvedModelContext dryCtx = await Task.Run(
                () => LoadAndBuildModelContext(dryCatalog, requestedModelId, channel),
                ct).ConfigureAwait(false);

            string memKey = $"{dryCtx.ModelId}::{channel}";
            if (_dryRunDriverMemory.TryGetValue(memKey, out Dictionary<string, ParameterValue>? dryValues))
            {
                await Task.Run(
                    () => SosenSchemaMapper.ApplySnapshotToActiveModel(_bridge, dryCtx.Schema, dryValues, channel),
                    ct).ConfigureAwait(false);
            }

            DriverSnapshot drySnapshot = await Task.Run(
                () => SosenSchemaMapper.ReadCurrentSnapshot(_bridge, dryCtx.Schema, isFromLiveRead: true, reportedHardwareModelId: dryCtx.ModelId, channel),
                ct).ConfigureAwait(false);

            int dryMa = ExtractCurrentMa(drySnapshot.Values);
            await EmitSimulatedProtocolExchangeAsync(
                txSummary: $"DRY_RUN_READ_DRIVER model={dryCtx.ModelId} target={FormatTarget(target)}",
                txHex: BuildSimulatedFrameHex(0x03, dryCtx.ModelId, dryMa),
                rxSummary: $"DRY_RUN_READ_DRIVER_OK model={dryCtx.ModelId} current={dryMa}mA",
                rxHex: BuildSimulatedFrameHex(0x83, dryCtx.ModelId, dryMa),
                ct).ConfigureAwait(false);

            return JsonRpcResponse.Success(request.Id, drySnapshot);
        }

        await EnsureNativeInitializedAsync(ct).ConfigureAwait(false);

        ResolvedModelContext? preloadedCtx = null;
        if (!string.IsNullOrWhiteSpace(requestedModelId))
        {
            CatalogCache? preCatalog = await EnsureCatalogIfNeededForModelAsync(requestedModelId, ct).ConfigureAwait(false);
            preloadedCtx = await Task.Run(
                () => LoadAndBuildModelContext(preCatalog, requestedModelId, channel),
                ct).ConfigureAwait(false);
        }

        await ExecuteNativeOperationAsync(
            operationName: "ReadLedDriver",
            successEvents: [600, 8013, 8024],
            failureEvents: [2, 3, 4, 601, 602, 603, 604, 605, 606, 607, 608, 1700, 8014, 8025],
            invokeNative: () => _bridge.ReadLedDriver(),
            ct: ct).ConfigureAwait(false);

        DriverSnapshot snapshot = await ReadLiveSnapshotAndPreserveBufferAsync(preloadedCtx, channel, ct).ConfigureAwait(false);
        await FlushCapturesAsync(ct).ConfigureAwait(false);
        return JsonRpcResponse.Success(request.Id, snapshot);
    }

    private async Task<JsonRpcResponse> HandleWriteDriverAsync(JsonRpcRequest request, CancellationToken ct)
    {
        DriverSnapshot snapshot = RequireParam<DriverSnapshot>(request.Params, "snapshot");
        TargetAddress? target = GetOptionalParam<TargetAddress>(request.Params, "target");
        bool dryRunParam = GetBoolParam(request.Params, "dryRun", defaultValue: _connectedDryRun);
        bool effectiveDryRun = dryRunParam || _connectedDryRun;
        EnsureConnected(allowDryRun: effectiveDryRun);

        int channel = ResolveChannel(target);
        CatalogCache? catalog = await EnsureCatalogIfNeededForModelAsync(snapshot.ModelId, ct).ConfigureAwait(false);

        ResolvedModelContext modelCtx = await Task.Run(() =>
        {
            ResolvedModelContext ctx = LoadAndBuildModelContextForWrite(catalog, snapshot, channel);
            SosenSchemaMapper.ApplySnapshotToActiveModel(_bridge, ctx.Schema, snapshot.Values, channel);
            return ctx;
        }, ct).ConfigureAwait(false);

        int currentMa = ExtractCurrentMa(snapshot.Values);

        if (effectiveDryRun)
        {
            string memKey = $"{modelCtx.ModelId}::{channel}";
            _dryRunDriverMemory[memKey] = new Dictionary<string, ParameterValue>(snapshot.Values, StringComparer.Ordinal);

            await EmitSimulatedProtocolExchangeAsync(
                txSummary: $"DRY_RUN_WRITE_DRIVER model={modelCtx.Schema.ModelId} current={currentMa}mA",
                txHex: BuildSimulatedFrameHex(0x10, modelCtx.Schema.ModelId, currentMa),
                rxSummary: $"DRY_RUN_WRITE_DRIVER_ACK model={modelCtx.Schema.ModelId}",
                rxHex: BuildSimulatedFrameHex(0x90, modelCtx.Schema.ModelId, currentMa),
                ct).ConfigureAwait(false);

            return JsonRpcResponse.Success(request.Id, new { ok = true });
        }

        await ExecuteNativeOperationAsync(
            operationName: "WriteLedDriver",
            successEvents: [400, 8016, 8026],
            failureEvents: [2, 3, 4, 401, 402, 403, 404, 1700, 8017, 8027],
            invokeNative: () => _bridge.WriteLedDriver(),
            ct: ct).ConfigureAwait(false);

        if (!IsSnapshotModelMismatch(snapshot.ReportedHardwareModelId, modelCtx.ModelId, modelCtx.ExpectedNativeName))
        {
            byte[] writtenBuffer = await Task.Run(() => _bridge.GetModelBuffer(), ct).ConfigureAwait(false);
            StorePreservedModelBuffer(modelCtx.ModelId, writtenBuffer);
        }

        await FlushCapturesAsync(ct).ConfigureAwait(false);
        return JsonRpcResponse.Success(request.Id, new { ok = true });
    }

    private async Task<JsonRpcResponse> HandleReadProgrammerAsync(JsonRpcRequest request, CancellationToken ct)
    {
        EnsureConnected(allowDryRun: false);
        string? requestedModelId = GetOptionalStringParam(request.Params, "modelId");

        if (_connectedDryRun)
        {
            if (string.IsNullOrWhiteSpace(requestedModelId))
            {
                throw new ArgumentException("Dry-Run ReadProgrammer requires a selected modelId.", "modelId");
            }

            CatalogCache? dryCatalog = await EnsureCatalogIfNeededForModelAsync(requestedModelId, ct).ConfigureAwait(false);
            ResolvedModelContext dryCtx = await Task.Run(
                () => LoadAndBuildModelContext(dryCatalog, requestedModelId),
                ct).ConfigureAwait(false);

            if (_dryRunProgrammerMemory.TryGetValue(dryCtx.ModelId, out Dictionary<string, ParameterValue>? dryValues))
            {
                await Task.Run(
                    () => SosenSchemaMapper.ApplySnapshotToActiveModel(_bridge, dryCtx.Schema, dryValues),
                    ct).ConfigureAwait(false);
            }

            DriverSnapshot drySnapshot = await Task.Run(
                () => SosenSchemaMapper.ReadCurrentSnapshot(_bridge, dryCtx.Schema, isFromLiveRead: true, reportedHardwareModelId: dryCtx.ModelId),
                ct).ConfigureAwait(false);

            int dryMa = ExtractCurrentMa(drySnapshot.Values);
            await EmitSimulatedProtocolExchangeAsync(
                txSummary: $"DRY_RUN_READ_PROGRAMMER model={dryCtx.ModelId}",
                txHex: BuildSimulatedFrameHex(0x04, dryCtx.ModelId, dryMa),
                rxSummary: $"DRY_RUN_READ_PROGRAMMER_OK model={dryCtx.ModelId} current={dryMa}mA",
                rxHex: BuildSimulatedFrameHex(0x84, dryCtx.ModelId, dryMa),
                ct).ConfigureAwait(false);

            return JsonRpcResponse.Success(request.Id, drySnapshot);
        }

        await EnsureNativeInitializedAsync(ct).ConfigureAwait(false);

        ResolvedModelContext? preloadedCtx = null;
        if (!string.IsNullOrWhiteSpace(requestedModelId))
        {
            CatalogCache? preCatalog = await EnsureCatalogIfNeededForModelAsync(requestedModelId, ct).ConfigureAwait(false);
            preloadedCtx = await Task.Run(
                () => LoadAndBuildModelContext(preCatalog, requestedModelId),
                ct).ConfigureAwait(false);
        }

        await ExecuteNativeOperationAsync(
            operationName: "ReadProgrammer",
            successEvents: [302, 8007, 8020],
            failureEvents: [2, 3, 4, 303, 1700, 8008, 8021],
            invokeNative: () => _bridge.ReadProgrammer(),
            ct: ct).ConfigureAwait(false);

        DriverSnapshot snapshot = await ReadLiveSnapshotAndPreserveBufferAsync(preloadedCtx, channel: 0, ct).ConfigureAwait(false);
        await FlushCapturesAsync(ct).ConfigureAwait(false);
        return JsonRpcResponse.Success(request.Id, snapshot);
    }

    private async Task<JsonRpcResponse> HandleWriteProgrammerAsync(JsonRpcRequest request, CancellationToken ct)
    {
        DriverSnapshot snapshot = RequireParam<DriverSnapshot>(request.Params, "snapshot");
        bool dryRunParam = GetBoolParam(request.Params, "dryRun", defaultValue: _connectedDryRun);
        bool effectiveDryRun = dryRunParam || _connectedDryRun;
        EnsureConnected(allowDryRun: effectiveDryRun);

        CatalogCache? catalog = await EnsureCatalogIfNeededForModelAsync(snapshot.ModelId, ct).ConfigureAwait(false);
        ResolvedModelContext modelCtx = await Task.Run(() =>
        {
            ResolvedModelContext ctx = LoadAndBuildModelContextForWrite(catalog, snapshot);
            SosenSchemaMapper.ApplySnapshotToActiveModel(_bridge, ctx.Schema, snapshot.Values);
            return ctx;
        }, ct).ConfigureAwait(false);

        int currentMa = ExtractCurrentMa(snapshot.Values);

        if (effectiveDryRun)
        {
            _dryRunProgrammerMemory[modelCtx.ModelId] = new Dictionary<string, ParameterValue>(snapshot.Values, StringComparer.Ordinal);

            await EmitSimulatedProtocolExchangeAsync(
                txSummary: $"DRY_RUN_WRITE_PROGRAMMER model={modelCtx.Schema.ModelId} current={currentMa}mA",
                txHex: BuildSimulatedFrameHex(0x14, modelCtx.Schema.ModelId, currentMa),
                rxSummary: $"DRY_RUN_WRITE_PROGRAMMER_ACK model={modelCtx.Schema.ModelId}",
                rxHex: BuildSimulatedFrameHex(0x94, modelCtx.Schema.ModelId, currentMa),
                ct).ConfigureAwait(false);

            return JsonRpcResponse.Success(request.Id, new { ok = true });
        }

        await ExecuteNativeOperationAsync(
            operationName: "WriteProgrammer",
            successEvents: [300, 8010, 8022],
            failureEvents: [2, 3, 4, 301, 1700, 8011, 8023],
            invokeNative: () => _bridge.WriteProgrammer(),
            ct: ct).ConfigureAwait(false);

        if (!IsSnapshotModelMismatch(snapshot.ReportedHardwareModelId, modelCtx.ModelId, modelCtx.ExpectedNativeName))
        {
            byte[] writtenBuffer = await Task.Run(() => _bridge.GetModelBuffer(), ct).ConfigureAwait(false);
            StorePreservedModelBuffer(modelCtx.ModelId, writtenBuffer);
        }

        await FlushCapturesAsync(ct).ConfigureAwait(false);
        return JsonRpcResponse.Success(request.Id, new { ok = true });
    }

    private async Task<JsonRpcResponse> HandleImportVendorFileAsync(JsonRpcRequest request, CancellationToken ct)
    {
        string path = RequireStringParam(request.Params, "path");
        string fullPath = ResolveCallerPath(path);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"Sosen vendor model file not found: '{fullPath}'.", fullPath);
        }

        CatalogCache catalog = await EnsureCatalogLoadedAsync(ct).ConfigureAwait(false);

        var (schema, snapshot) = await Task.Run(() =>
        {
            int openResult = _bridge.OpenModelFile(fullPath);
            if (openResult <= 0)
            {
                throw new InvalidOperationException(
                    $"Failed to open Sosen model file '{fullPath}' (Programmer3.dll returned {openResult}).");
            }

            string rawName = _bridge.GetParameterString(0, 1).Trim();
            string rawDesc = _bridge.GetParameterString(0, 2).Trim();
            var (modelBuffer, tbId) = _bridge.GetModelBufferWithTbId();

            SosenCatalogEntry? matched = MatchActiveModelToCatalog(catalog, rawName, rawDesc, tbId);
            string resolvedId = matched?.ModelId ?? (!string.IsNullOrWhiteSpace(rawName) ? rawName : Path.GetFileNameWithoutExtension(fullPath));

            DriverSchema builtSchema = SosenSchemaMapper.BuildSchemaForCurrentModel(_bridge, resolvedId, matched);
            if (matched is null)
            {
                _adHocModels[builtSchema.ModelId] = new AdHocModelEntry(
                    builtSchema.ModelId,
                    builtSchema,
                    (byte[])modelBuffer.Clone(),
                    rawName);
            }

            StorePreservedModelBuffer(builtSchema.ModelId, modelBuffer);

            DriverSnapshot builtSnapshot = SosenSchemaMapper.ReadCurrentSnapshot(
                _bridge,
                builtSchema,
                isFromLiveRead: false,
                reportedHardwareModelId: resolvedId);

            return (builtSchema, builtSnapshot);
        }, ct).ConfigureAwait(false);

        await EmitCaptureAndFlushAsync(
            CaptureDirection.Info,
            $"Imported Sosen model file '{fullPath}' ({schema.ModelId})",
            hexPayload: null,
            ct).ConfigureAwait(false);

        return JsonRpcResponse.Success(
            request.Id,
            new VendorFileData(SosenSchemaMapper.BrandId, schema.ModelId, fullPath, snapshot));
    }

    private async Task<JsonRpcResponse> HandleExportVendorFileAsync(JsonRpcRequest request, CancellationToken ct)
    {
        string path = RequireStringParam(request.Params, "path");
        DriverSnapshot snapshot = RequireParam<DriverSnapshot>(request.Params, "snapshot");
        string fullPath = ResolveCallerPath(path);

        CatalogCache? catalog = await EnsureCatalogIfNeededForModelAsync(snapshot.ModelId, ct).ConfigureAwait(false);

        ResolvedModelContext modelCtx = await Task.Run(() =>
        {
            ResolvedModelContext ctx = LoadAndBuildModelContextForWrite(catalog, snapshot);
            SosenSchemaMapper.ApplySnapshotToActiveModel(_bridge, ctx.Schema, snapshot.Values);
            if (!_bridge.SaveModelFile(fullPath))
            {
                throw new InvalidOperationException($"Programmer3.dll failed to export Sosen model file '{fullPath}'.");
            }

            return ctx;
        }, ct).ConfigureAwait(false);

        await EmitCaptureAndFlushAsync(
            CaptureDirection.Info,
            $"Exported Sosen model file '{fullPath}' ({modelCtx.ModelId})",
            hexPayload: null,
            ct).ConfigureAwait(false);

        return JsonRpcResponse.Success(request.Id, new { ok = true, path = fullPath });
    }

    private async Task EnsureNativeInitializedAsync(CancellationToken ct)
    {
        if (_bridge.IsInitialized)
        {
            return;
        }

        await _initGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_bridge.IsInitialized)
            {
                return;
            }

            await Task.Run(() =>
            {
                string payloadRoot = SosenPayloadLocator.ResolveDefaultPayloadRoot();
                SosenInitResult init = _bridge.Initialize(payloadRoot);
                if (!init.Success)
                {
                    throw new InvalidOperationException(init.ErrorMessage ?? "Sosen native initialization failed.");
                }
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            _initGate.Release();
        }
    }

    private async Task<CatalogCache?> EnsureCatalogIfNeededForModelAsync(string modelId, CancellationToken ct)
    {
        CatalogCache? cached = Volatile.Read(ref _catalog);
        if (cached is not null)
        {
            return cached;
        }

        string trimmed = modelId.Trim();
        if (!string.IsNullOrEmpty(trimmed) && _adHocModels.ContainsKey(trimmed))
        {
            await EnsureNativeInitializedAsync(ct).ConfigureAwait(false);
            return Volatile.Read(ref _catalog);
        }

        return await EnsureCatalogLoadedAsync(ct).ConfigureAwait(false);
    }

    private async Task<CatalogCache> EnsureCatalogLoadedAsync(CancellationToken ct)
    {
        CatalogCache? cached = Volatile.Read(ref _catalog);
        if (cached is not null)
        {
            return cached;
        }

        await EnsureNativeInitializedAsync(ct).ConfigureAwait(false);

        await _initGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_catalog is not null)
            {
                return _catalog;
            }

            _catalog = await Task.Run(() =>
            {
                IReadOnlyList<SosenModelEntry> rawModels = _bridge.ListCatalogModels();
                IReadOnlyList<SosenCatalogEntry> entries = SosenSchemaMapper.BuildCatalog(_bridge, rawModels);

                var byModelId = new Dictionary<string, SosenCatalogEntry>(entries.Count, StringComparer.OrdinalIgnoreCase);
                var byNativeName = new Dictionary<string, List<SosenCatalogEntry>>(StringComparer.OrdinalIgnoreCase);

                foreach (SosenCatalogEntry item in entries)
                {
                    byModelId[item.ModelId] = item;

                    string nativeName = item.NativeEntry.ModelName.Trim();
                    if (!byNativeName.TryGetValue(nativeName, out List<SosenCatalogEntry>? list))
                    {
                        list = new List<SosenCatalogEntry>(1);
                        byNativeName[nativeName] = list;
                    }

                    list.Add(item);
                }

                return new CatalogCache
                {
                    Entries = entries,
                    Summaries = entries.Select(e => e.Summary).ToArray(),
                    ByModelId = byModelId,
                    ByNativeModelName = byNativeName
                };
            }, ct).ConfigureAwait(false);

            return _catalog;
        }
        finally
        {
            _initGate.Release();
        }
    }

    private async Task ExecuteNativeOperationAsync(
        string operationName,
        int[] successEvents,
        int[] failureEvents,
        Action invokeNative,
        CancellationToken ct)
    {
        var pending = new PendingNativeOperation(
            operationName,
            new HashSet<int>(successEvents),
            new HashSet<int>(failureEvents));

        lock (_callbackWaiterLock)
        {
            if (_pendingNativeOp is not null)
            {
                throw new InvalidOperationException($"Another Sosen hardware operation ('{_pendingNativeOp.Name}') is already in progress.");
            }

            _pendingNativeOp = pending;
        }

        try
        {
            await Task.Run(invokeNative, ct).ConfigureAwait(false);
            await pending.Completion.Task.WaitAsync(NativeOperationTimeout, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException(
                $"Sosen {operationName} timed out after {NativeOperationTimeout.TotalSeconds:0}s waiting for Programmer3.dll Callback1 completion.");
        }
        finally
        {
            lock (_callbackWaiterLock)
            {
                if (ReferenceEquals(_pendingNativeOp, pending))
                {
                    _pendingNativeOp = null;
                }
            }
        }
    }

    private void OnBridgeRawFrameCaptured(object? sender, CaptureFrameEntry entry)
    {
        if (entry.Direction == CaptureDirection.Rx &&
            SosenProtocolVerifier.TryParseHexPayload(entry.HexPayload, out byte[] rawBytes) &&
            SosenProtocolVerifier.TryParseHandshakeRxFrame(rawBytes, out SosenHandshakeIdentity? identity) &&
            identity is not null)
        {
            lock (_callbackWaiterLock)
            {
                _activeConnectIdentities?.Add(identity);
            }
        }

        _captureChannel.Writer.TryWrite(new CaptureWorkItem(entry, FlushAck: null));
    }

    private void OnBridgeCallbackReceived(object? sender, SosenCallbackEvent evt)
    {
        int eventCode = unchecked((int)evt.EventOrCommand);
        int param1Code = unchecked((int)evt.Param1);

        bool hasKnownError = evt.Param1 != 0 && SosenErrorCodes.IsKnownErrorCode(param1Code);
        bool isFailure = SosenErrorCodes.IsFailureEvent(eventCode) || hasKnownError;
        bool isProgress = !isFailure && SosenErrorCodes.IsProgressEvent(eventCode);

        string summary;
        if (evt.Param1ErrorDescription is not null)
        {
            summary = $"Sosen Callback1: {evt.EventDescription} [{evt.Param1ErrorDescription}] (p2={evt.Param2})";
        }
        else if (eventCode is 500 or 501)
        {
            summary = $"Sosen Callback1: {evt.EventDescription} step={evt.Param1}/{evt.Param2}";
        }
        else
        {
            summary = $"Sosen Callback1: {evt.EventDescription} (p1={evt.Param1}, p2={evt.Param2})";
        }

        var entry = new CaptureFrameEntry(
            TimestampUtc: DateTimeOffset.UtcNow,
            BrandId: SosenSchemaMapper.BrandId,
            Direction: isFailure ? CaptureDirection.Error : CaptureDirection.Info,
            Transport: _connectedTransport.ToString(),
            Summary: summary,
            HexPayload: null);

        _captureChannel.Writer.TryWrite(new CaptureWorkItem(entry, FlushAck: null));

        PendingNativeOperation? pending;
        lock (_callbackWaiterLock)
        {
            pending = _pendingNativeOp;
        }

        if (pending is null)
        {
            return;
        }

        if (isFailure || pending.FailureEvents.Contains(eventCode))
        {
            string detail = evt.Param1ErrorDescription is not null
                ? $"{evt.EventDescription}: {evt.Param1ErrorDescription}"
                : evt.EventDescription;
            pending.Completion.TrySetException(
                new InvalidOperationException($"Sosen {pending.Name} failed ({detail})."));
        }
        else if (!isProgress && pending.SuccessEvents.Contains(eventCode))
        {
            pending.Completion.TrySetResult(evt);
        }
    }

    private async Task SafeDisconnectOnConnectFailureAsync()
    {
        if (!_bridge.IsInitialized)
        {
            return;
        }

        try
        {
            await Task.Run(() => _bridge.Disconnect(), CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort native cleanup after a failed or unverified connect attempt.
        }
    }

    private async Task TryFlushCapturesBestEffortAsync()
    {
        try
        {
            using var flushCts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            await FlushCapturesAsync(flushCts.Token).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort capture flush on error path.
        }
    }

    private static string FormatVerifiedIdentitySummary(
        SosenHandshakeIdentity? identity,
        IReadOnlyList<string> nickSlots)
    {
        var parts = new List<string>(4);
        if (identity is not null)
        {
            if (!string.IsNullOrWhiteSpace(identity.ProtocolFamily))
            {
                parts.Add($"proto={identity.ProtocolFamily}");
            }

            if (!string.IsNullOrWhiteSpace(identity.ProgrammerIdHex))
            {
                parts.Add($"progId={identity.ProgrammerIdHex}");
            }

            if (!string.IsNullOrWhiteSpace(identity.DriverIdHex))
            {
                parts.Add($"driverId={identity.DriverIdHex}");
            }
        }

        if (nickSlots.Count > 0)
        {
            parts.Add($"nick={string.Join(" / ", nickSlots)}");
        }

        return parts.Count == 0
            ? string.Empty
            : ", " + string.Join(", ", parts);
    }

    private async Task PumpCaptureFramesAsync()
    {
        Exception? pumpFailure = null;
        bool canceled = false;
        CaptureWorkItem? inFlightItem = null;

        try
        {
            await foreach (CaptureWorkItem item in _captureChannel.Reader.ReadAllAsync(_shutdownCts.Token).ConfigureAwait(false))
            {
                inFlightItem = item;
                if (item.Entry is not null)
                {
                    await _channel.WriteMessageAsync(
                        JsonRpcNotification.Create("capture.frame", item.Entry),
                        _shutdownCts.Token).ConfigureAwait(false);
                }

                item.FlushAck?.TrySetResult();
                inFlightItem = null;
            }
        }
        catch (OperationCanceledException) when (_shutdownCts.IsCancellationRequested)
        {
            canceled = true;
        }
        catch (Exception ex)
        {
            pumpFailure = ex;
            Volatile.Write(ref _capturePumpFailure, ex);
            Console.Error.WriteLine($"[Adapter.Sosen] Capture pump stopped: {ex.Message}");
        }
        finally
        {
            _captureChannel.Writer.TryComplete();

            if (inFlightItem is not null)
            {
                CompletePendingFlushAck(inFlightItem, pumpFailure, canceled);
            }

            while (_captureChannel.Reader.TryRead(out CaptureWorkItem? remaining))
            {
                CompletePendingFlushAck(remaining, pumpFailure, canceled);
            }
        }
    }

    private void CompletePendingFlushAck(CaptureWorkItem item, Exception? pumpFailure, bool canceled)
    {
        if (item.FlushAck is null)
        {
            return;
        }

        if (pumpFailure is not null)
        {
            item.FlushAck.TrySetException(pumpFailure);
        }
        else if (canceled || _shutdownCts.IsCancellationRequested)
        {
            item.FlushAck.TrySetCanceled(_shutdownCts.Token);
        }
        else
        {
            item.FlushAck.TrySetResult();
        }
    }

    private async Task EmitSimulatedProtocolExchangeAsync(
        string txSummary,
        string txHex,
        string rxSummary,
        string rxHex,
        CancellationToken ct)
    {
        EnqueueCapture(CaptureDirection.Tx, txSummary, txHex);
        EnqueueCapture(CaptureDirection.Rx, rxSummary, rxHex);
        await FlushCapturesAsync(ct).ConfigureAwait(false);
    }

    private Task EmitCaptureAndFlushAsync(
        CaptureDirection direction,
        string summary,
        string? hexPayload,
        CancellationToken ct)
    {
        EnqueueCapture(direction, summary, hexPayload);
        return FlushCapturesAsync(ct);
    }

    private void EnqueueCapture(CaptureDirection direction, string summary, string? hexPayload)
    {
        var entry = new CaptureFrameEntry(
            TimestampUtc: DateTimeOffset.UtcNow,
            BrandId: SosenSchemaMapper.BrandId,
            Direction: direction,
            Transport: _connectedTransport.ToString(),
            Summary: summary,
            HexPayload: hexPayload);

        _captureChannel.Writer.TryWrite(new CaptureWorkItem(entry, FlushAck: null));
    }

    internal Task FlushCapturesAsync(CancellationToken ct)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_captureChannel.Writer.TryWrite(new CaptureWorkItem(Entry: null, FlushAck: tcs)))
        {
            Exception? failure = Volatile.Read(ref _capturePumpFailure);
            return failure is not null && !_disposed
                ? Task.FromException(failure)
                : Task.CompletedTask;
        }

        return tcs.Task.WaitAsync(ct);
    }

    private void EnsureConnected(bool allowDryRun)
    {
        if (!_isConnected && !allowDryRun)
        {
            throw new InvalidOperationException("Sosen adapter is not connected to a port. Call adapter.connect first.");
        }
    }

    private async Task<DriverSnapshot> ReadLiveSnapshotAndPreserveBufferAsync(
        ResolvedModelContext? preloadedCtx,
        int channel,
        CancellationToken ct)
    {
        if (preloadedCtx is null)
        {
            CatalogCache? cachedCatalog = Volatile.Read(ref _catalog);
            DriverSnapshot autoSnapshot = await Task.Run(() =>
            {
                string rawName = _bridge.GetParameterString(0, 1).Trim();
                string rawDesc = _bridge.GetParameterString(0, 2).Trim();
                var (liveBuffer, tbId) = _bridge.GetModelBufferWithTbId();

                SosenCatalogEntry? matched = cachedCatalog is not null
                    ? MatchActiveModelToCatalog(cachedCatalog, rawName, rawDesc, tbId)
                    : null;

                string resolvedId = matched?.ModelId
                    ?? (!string.IsNullOrWhiteSpace(rawName) ? rawName : "SOSEN-LIVE-DRIVER");

                DriverSchema liveSchema = SosenSchemaMapper.BuildSchemaForCurrentModel(
                    _bridge,
                    resolvedId,
                    matched,
                    channel);

                if (matched is null)
                {
                    _adHocModels[resolvedId] = new AdHocModelEntry(
                        resolvedId,
                        liveSchema,
                        (byte[])liveBuffer.Clone(),
                        rawName);
                }

                StorePreservedModelBuffer(resolvedId, liveBuffer);

                return SosenSchemaMapper.ReadCurrentSnapshot(
                    _bridge,
                    liveSchema,
                    isFromLiveRead: true,
                    reportedHardwareModelId: resolvedId,
                    channel: channel);
            }, ct).ConfigureAwait(false);

            return autoSnapshot;
        }

        var (snapshot, reportedHwModel, liveBuffer) = await Task.Run(() =>
        {
            string reported = ResolveReportedHardwareModel(preloadedCtx.ModelId, preloadedCtx.ExpectedNativeName);
            DriverSnapshot snap = SosenSchemaMapper.ReadCurrentSnapshot(
                _bridge,
                preloadedCtx.Schema,
                isFromLiveRead: true,
                reportedHardwareModelId: reported,
                channel: channel);
            byte[] buf = _bridge.GetModelBuffer();
            return (snap, reported, buf);
        }, ct).ConfigureAwait(false);

        if (string.Equals(reportedHwModel, preloadedCtx.ModelId, StringComparison.OrdinalIgnoreCase))
        {
            StorePreservedModelBuffer(preloadedCtx.ModelId, liveBuffer);
        }
        else
        {
            ClearPreservedModelBuffer(preloadedCtx.ModelId);
        }

        return snapshot;
    }

    private ResolvedModelContext LoadAndBuildModelContext(CatalogCache? catalog, string modelId, int channel = 0) =>
        ResolveModelContextCore(
            catalog,
            modelId,
            channel,
            usePreservedBuffer: false,
            reportedHardwareModelId: null);

    private ResolvedModelContext LoadAndBuildModelContextForWrite(
        CatalogCache? catalog,
        DriverSnapshot snapshot,
        int channel = 0) =>
        ResolveModelContextCore(
            catalog,
            snapshot.ModelId,
            channel,
            usePreservedBuffer: true,
            reportedHardwareModelId: snapshot.ReportedHardwareModelId);

    private ResolvedModelContext ResolveModelContextCore(
        CatalogCache? catalog,
        string modelId,
        int channel,
        bool usePreservedBuffer,
        string? reportedHardwareModelId)
    {
        if (catalog is not null &&
            TryResolveCatalogEntry(catalog, modelId, out SosenCatalogEntry? entry) &&
            entry is not null)
        {
            bool isMismatchOverride = usePreservedBuffer && IsSnapshotModelMismatch(
                reportedHardwareModelId,
                entry.ModelId,
                entry.NativeEntry.ModelName);

            if (usePreservedBuffer && !isMismatchOverride && TryGetPreservedModelBuffer(entry.ModelId, out byte[] preservedBuffer))
            {
                _bridge.SetModelBuffer(preservedBuffer);
                DriverSchema preservedSchema = SosenSchemaMapper.BuildSchemaForCurrentModel(
                    _bridge,
                    entry.ModelId,
                    entry,
                    channel);
                return new ResolvedModelContext(entry.ModelId, entry.NativeEntry.ModelName, preservedSchema);
            }

            DriverSchema schema = SosenSchemaMapper.BuildSchemaForModel(_bridge, entry, channel);
            return new ResolvedModelContext(entry.ModelId, entry.NativeEntry.ModelName, schema);
        }

        string trimmed = modelId.Trim();
        if (_adHocModels.TryGetValue(trimmed, out AdHocModelEntry? adHoc))
        {
            bool isMismatchOverride = usePreservedBuffer && IsSnapshotModelMismatch(
                reportedHardwareModelId,
                adHoc.ModelId,
                adHoc.NativeModelName);

            byte[] bufferToLoad = usePreservedBuffer && !isMismatchOverride && TryGetPreservedModelBuffer(adHoc.ModelId, out byte[] preservedBuffer)
                ? preservedBuffer
                : (byte[])adHoc.ModelBuffer.Clone();

            _bridge.SetModelBuffer(bufferToLoad);
            DriverSchema schema = SosenSchemaMapper.BuildSchemaForCurrentModel(
                _bridge,
                adHoc.ModelId,
                catalogEntry: null,
                channel: channel);
            return new ResolvedModelContext(adHoc.ModelId, adHoc.NativeModelName, schema);
        }

        throw new ArgumentException($"Unknown Sosen driver model '{modelId}'.", nameof(modelId));
    }

    private void StorePreservedModelBuffer(string modelId, byte[] modelBuffer)
    {
        byte[] copy = (byte[])modelBuffer.Clone();
        lock (_preservedBuffersLock)
        {
            _preservedModelBuffers[modelId] = copy;
        }
    }

    private void ClearPreservedModelBuffer(string modelId)
    {
        lock (_preservedBuffersLock)
        {
            _preservedModelBuffers.Remove(modelId);
        }
    }

    private bool TryGetPreservedModelBuffer(string modelId, out byte[] modelBuffer)
    {
        lock (_preservedBuffersLock)
        {
            if (_preservedModelBuffers.TryGetValue(modelId, out byte[]? stored))
            {
                modelBuffer = (byte[])stored.Clone();
                return true;
            }
        }

        modelBuffer = Array.Empty<byte>();
        return false;
    }

    private static bool IsSnapshotModelMismatch(
        string? reportedHardwareModelId,
        string expectedModelId,
        string expectedNativeName)
    {
        if (string.IsNullOrWhiteSpace(reportedHardwareModelId))
        {
            return false;
        }

        string reported = reportedHardwareModelId.Trim();
        return !string.Equals(reported, expectedModelId.Trim(), StringComparison.OrdinalIgnoreCase) &&
               !string.Equals(reported, expectedNativeName.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryResolveCatalogEntry(
        CatalogCache catalog,
        string modelId,
        out SosenCatalogEntry? entry)
    {
        string trimmed = modelId.Trim();
        if (catalog.ByModelId.TryGetValue(trimmed, out entry))
        {
            return true;
        }

        if (catalog.ByNativeModelName.TryGetValue(trimmed, out List<SosenCatalogEntry>? matches) && matches.Count > 0)
        {
            entry = matches[0];
            return true;
        }

        entry = null;
        return false;
    }

    private static SosenCatalogEntry? MatchActiveModelToCatalog(
        CatalogCache catalog,
        string rawName,
        string rawDesc,
        uint tbId)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return null;
        }

        if (!catalog.ByNativeModelName.TryGetValue(rawName.Trim(), out List<SosenCatalogEntry>? candidates) ||
            candidates.Count == 0)
        {
            return null;
        }

        if (candidates.Count == 1)
        {
            return candidates[0];
        }

        string trimmedDesc = rawDesc.Trim();
        return candidates.FirstOrDefault(c =>
                   c.NativeEntry.TbId0 == tbId &&
                   string.Equals(c.NativeEntry.Description.Trim(), trimmedDesc, StringComparison.OrdinalIgnoreCase))
               ?? candidates.FirstOrDefault(c =>
                   string.Equals(c.NativeEntry.Description.Trim(), trimmedDesc, StringComparison.OrdinalIgnoreCase))
               ?? candidates.FirstOrDefault(c => c.NativeEntry.TbId0 == tbId)
               ?? candidates[0];
    }

    private string ResolveReportedHardwareModel(string expectedModelId, string expectedNativeModelName)
    {
        string rawName = _bridge.GetParameterString(0, 1).Trim();
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return expectedModelId;
        }

        if (string.Equals(rawName, expectedNativeModelName.Trim(), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(rawName, expectedModelId, StringComparison.OrdinalIgnoreCase))
        {
            return expectedModelId;
        }

        return rawName;
    }

    private static bool IsDmxAlias(SosenPortEntry port) =>
        port.PortClass == (int)SosenPortClass.SerialCom &&
        port.Name.TrimStart().StartsWith("DMX:", StringComparison.OrdinalIgnoreCase);

    private static bool TryExtractComPortId(string? rawName, out string comPortId)
    {
        if (!string.IsNullOrWhiteSpace(rawName))
        {
            var paren = ParenComPortRegex.Match(rawName);
            if (paren.Success)
            {
                comPortId = paren.Groups[1].Value.ToUpperInvariant();
                return true;
            }

            var token = TokenComPortRegex.Match(rawName);
            if (token.Success)
            {
                comPortId = token.Groups[1].Value.ToUpperInvariant();
                return true;
            }
        }

        comPortId = string.Empty;
        return false;
    }

    private static DevicePortInfo ToDevicePortInfo(SosenPortEntry port)
    {
        string rawName = port.Name.Trim();
        string portId = port.PortClass switch
        {
            (int)SosenPortClass.FeigNfc => string.IsNullOrWhiteSpace(rawName) ? $"SOSEN-FEIG-{port.Index}" : rawName,
            (int)SosenPortClass.UsbHid => string.IsNullOrWhiteSpace(rawName) ? $"SOSEN-HID-{port.Index}" : rawName,
            _ => TryExtractComPortId(rawName, out var canonicalCom)
                ? canonicalCom
                : (string.IsNullOrWhiteSpace(rawName) ? $"COM-{port.Index}" : rawName)
        };

        string displayName = port.PortClass switch
        {
            (int)SosenPortClass.FeigNfc => rawName.Contains("FEIG", StringComparison.OrdinalIgnoreCase)
                ? rawName
                : $"FEIG NFC ({portId})",
            (int)SosenPortClass.UsbHid => $"Sosen USB HID ({portId})",
            _ => string.IsNullOrWhiteSpace(rawName) ? portId : rawName
        };

        string? vidPid = port.PortClass switch
        {
            (int)SosenPortClass.FeigNfc => "VID_0AB1",
            (int)SosenPortClass.UsbHid => "VID_5359&PID_0051",
            _ => null
        };

        string hardwareDescription = port.PortClass switch
        {
            (int)SosenPortClass.FeigNfc => "FEIG NFC Reader",
            (int)SosenPortClass.UsbHid => "Sosen UsbHid (VID_5359&PID_0051)",
            _ => "Serial COM Port"
        };

        // Never pre-label generic SerialCom (shared FTDI VID_0403&PID_6001) or shared FEIG NFC ports as Sosen.
        string? suggestedBrandId = port.PortClass == (int)SosenPortClass.UsbHid
            ? SosenSchemaMapper.BrandId
            : null;

        return new DevicePortInfo(
            PortId: portId,
            DisplayName: displayName,
            Kind: port.Transport,
            VidPid: vidPid,
            HardwareDescription: hardwareDescription,
            SuggestedBrandId: suggestedBrandId);
    }

    private static SosenPortEntry? MatchPort(IReadOnlyList<SosenPortEntry> ports, string requestedPortId)
    {
        string trimmed = requestedPortId.Trim();
        var ordered = ports.OrderBy(p => IsDmxAlias(p) ? 1 : 0).ToArray();

        foreach (SosenPortEntry port in ordered)
        {
            DevicePortInfo mapped = ToDevicePortInfo(port);
            if (string.Equals(mapped.PortId, trimmed, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(port.Name.Trim(), trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return port;
            }
        }

        foreach (SosenPortEntry port in ordered)
        {
            if (!string.IsNullOrWhiteSpace(port.Name) &&
                port.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return port;
            }
        }

        return null;
    }

    private static int ResolveChannel(TargetAddress? target)
    {
        int channel = target?.ChannelIndex ?? 0;
        if (channel < 0 || channel >= 4)
        {
            throw new ArgumentOutOfRangeException(
                nameof(target),
                channel,
                "Sosen target channelIndex must be between 0 and 3.");
        }

        return channel;
    }

    private static int ExtractCurrentMa(IReadOnlyDictionary<string, ParameterValue> values)
    {
        if (values.TryGetValue("output_current_ma", out ParameterValue? val) && val.NumberValue is double ma)
        {
            return (int)Math.Clamp(Math.Round(ma), 0, ushort.MaxValue);
        }

        return 0;
    }

    private static string BuildSimulatedFrameHex(byte opcode, string modelId, int currentMa)
    {
        byte modelTag = 0;
        foreach (char ch in modelId)
        {
            modelTag ^= (byte)ch;
        }

        byte hi = (byte)((currentMa >> 8) & 0xFF);
        byte lo = (byte)(currentMa & 0xFF);
        byte checksum = (byte)(0xAA ^ 0x55 ^ opcode ^ modelTag ^ hi ^ lo);

        return $"AA 55 {opcode:X2} {modelTag:X2} {hi:X2} {lo:X2} {checksum:X2}";
    }

    private static string FormatTarget(TargetAddress? target)
    {
        if (target is null)
        {
            return "default";
        }

        string shortAddr = string.IsNullOrWhiteSpace(target.DaliShortAddress) ? "none" : target.DaliShortAddress.Trim();
        string channel = target.ChannelIndex?.ToString(CultureInfo.InvariantCulture) ?? "0";
        return $"{shortAddr}:{channel}";
    }

    private string ResolveCallerPath(string path) =>
        Path.IsPathFullyQualified(path)
            ? Path.GetFullPath(path)
            : Path.GetFullPath(path, _callerBaseDirectory);

    private static string RequireStringParam(JsonElement? @params, string propertyName)
    {
        if (@params is not JsonElement root ||
            root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty(propertyName, out JsonElement prop) ||
            prop.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(prop.GetString()))
        {
            throw new ArgumentException($"Missing required string parameter '{propertyName}'.", propertyName);
        }

        return prop.GetString()!;
    }

    private static string? GetOptionalStringParam(JsonElement? @params, string propertyName)
    {
        if (@params is not JsonElement root ||
            root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty(propertyName, out JsonElement prop) ||
            prop.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        string? value = prop.GetString();
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static T RequireParam<T>(JsonElement? @params, string propertyName)
    {
        if (@params is not JsonElement root ||
            root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty(propertyName, out JsonElement prop) ||
            prop.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            throw new ArgumentException($"Missing required parameter '{propertyName}'.", propertyName);
        }

        T? value = prop.Deserialize<T>(JsonRpcSerializer.Options);
        if (value is null)
        {
            throw new ArgumentException($"Parameter '{propertyName}' could not be deserialized.", propertyName);
        }

        return value;
    }

    private static T? GetOptionalParam<T>(JsonElement? @params, string propertyName)
    {
        if (@params is not JsonElement root ||
            root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty(propertyName, out JsonElement prop) ||
            prop.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return default;
        }

        return prop.Deserialize<T>(JsonRpcSerializer.Options);
    }

    private static bool GetBoolParam(JsonElement? @params, string propertyName, bool defaultValue)
    {
        if (@params is not JsonElement root ||
            root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty(propertyName, out JsonElement prop) ||
            prop.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return defaultValue;
        }

        return prop.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => defaultValue
        };
    }

    private static TEnum GetEnumParam<TEnum>(JsonElement? @params, string propertyName, TEnum defaultValue)
        where TEnum : struct, Enum
    {
        if (@params is not JsonElement root ||
            root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty(propertyName, out JsonElement prop) ||
            prop.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return defaultValue;
        }

        return prop.Deserialize<TEnum>(JsonRpcSerializer.Options);
    }
}
