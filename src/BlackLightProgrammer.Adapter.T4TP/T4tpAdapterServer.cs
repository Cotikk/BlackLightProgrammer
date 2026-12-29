using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading.Channels;
using BlackLightProgrammer.Adapter.T4TP.Mapping;
using BlackLightProgrammer.Adapter.T4TP.Native;
using BlackLightProgrammer.Adapter.T4TP.OnPrem;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Rpc;
using BlackLightProgrammer.Core.Services;

namespace BlackLightProgrammer.Adapter.T4TP;

internal sealed class T4tpAdapterServer : IAsyncDisposable
{
    private sealed record CaptureWorkItem(CaptureFrameEntry? Entry, TaskCompletionSource? FlushAck);

    private sealed class CatalogCache
    {
        public required IReadOnlyList<T4tpCatalogEntry> Entries { get; init; }
        public required IReadOnlyList<DriverModelSummary> Summaries { get; init; }
        public required Dictionary<string, T4tpCatalogEntry> ByModelId { get; init; }
        public required Dictionary<string, T4tpCatalogEntry> ByBasicCode { get; init; }
        public required Dictionary<string, T4tpCatalogEntry> ByGtin { get; init; }
        public required Dictionary<string, T4tpCatalogEntry> ByXmlRef { get; init; }
    }

    private static readonly AdapterCapabilities Capabilities = new(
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
    {
        VerifiesDuringWrite = true
    };

    private readonly JsonRpcLineChannel _channel;
    private readonly Func<T4tpPayloadPaths, Action<string>, IT4tpHardwareBridge> _bridgeFactory;
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private readonly WriteSafetyCoordinator _safetyCoordinator = new();
    private readonly Dictionary<string, T4tpParsedFeaSchema> _schemaCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _cachedOsrtupPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Channel<CaptureWorkItem> _captureChannel = Channel.CreateUnbounded<CaptureWorkItem>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly Task _capturePumpTask;

    private T4tpPayloadPaths? _paths;
    private CatalogCache? _catalog;
    private T4tpOnPremEngine? _onPremEngine;
    private IT4tpHardwareBridge? _bridge;
    private Exception? _capturePumpFailure;
    private bool _isConnected;
    private string? _connectedPortId;
    private string? _resolvedDaliInterfaceId;
    private string? _resolvedFeigInterfaceId;
    private string? _lastNfcProbeSummary;
    private TransportKind _connectedTransport = TransportKind.SerialCom;
    private bool _disposed;

    public T4tpAdapterServer(JsonRpcLineChannel channel)
        : this(channel, (paths, log) => new T4tpHardwareBridge(paths, log))
    {
    }

    internal T4tpAdapterServer(
        JsonRpcLineChannel channel,
        Func<T4tpPayloadPaths, Action<string>, IT4tpHardwareBridge> bridgeFactory)
    {
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
        _bridgeFactory = bridgeFactory ?? throw new ArgumentNullException(nameof(bridgeFactory));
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
                Console.Error.WriteLine($"[Adapter.T4TP] Failed to parse JSON-RPC request: {ex.Message}");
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
            // Ignore capture pump teardown exceptions.
        }

        _shutdownCts.Cancel();

        if (_onPremEngine is not null)
        {
            try
            {
                await _onPremEngine.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // Best-effort OnPrem teardown.
            }

            _onPremEngine = null;
        }

        _bridge?.Dispose();
        _bridge = null;

        _shutdownCts.Dispose();
        _initGate.Dispose();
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
                return await HandleGetModelSchemaAsync(request, ct).ConfigureAwait(false);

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
        var bridge = await EnsureBridgeAsync(ct).ConfigureAwait(false);
        var ports = await Task.Run(() => bridge.DiscoverInterfaces(), ct).ConfigureAwait(false);
        return JsonRpcResponse.Success(requestId, ports);
    }

    private async Task<JsonRpcResponse> HandleGetModelSchemaAsync(JsonRpcRequest request, CancellationToken ct)
    {
        var modelId = ReadRequiredStringParam(request.Params, "modelId");
        var (_, parsedSchema) = await ResolveCatalogAndSchemaAsync(modelId, ct).ConfigureAwait(false);
        return JsonRpcResponse.Success(request.Id, parsedSchema.Schema);
    }

    private async Task<JsonRpcResponse> HandleConnectAsync(JsonRpcRequest request, CancellationToken ct)
    {
        var portId = ReadRequiredStringParam(request.Params, "portId");
        var transport = ReadRequiredTransportParam(request.Params, "transportKind");

        _isConnected = true;
        _connectedPortId = portId.Trim();
        _resolvedDaliInterfaceId = null;
        _resolvedFeigInterfaceId = null;
        _lastNfcProbeSummary = null;
        _connectedTransport = transport;

        QueueCaptureFrame(
            CaptureDirection.Info,
            transport.ToString(),
            $"Connected port={_connectedPortId} transport={transport}");
        await FlushCapturesAsync(ct).ConfigureAwait(false);

        if (transport != TransportKind.FeigNfc)
        {
            _ = PrewarmOnPremSafeAsync();
        }

        return JsonRpcResponse.Success(request.Id, new { connected = true });
    }

    private async Task<JsonRpcResponse> HandleDisconnectAsync(string requestId, CancellationToken ct)
    {
        var prevPort = _connectedPortId ?? "none";
        var prevTransport = _connectedTransport.ToString();

        _isConnected = false;
        _connectedPortId = null;
        _resolvedDaliInterfaceId = null;
        _resolvedFeigInterfaceId = null;
        _lastNfcProbeSummary = null;
        _bridge?.InvalidateCachedSession();

        QueueCaptureFrame(
            CaptureDirection.Info,
            prevTransport,
            $"Disconnected port={prevPort}");
        await FlushCapturesAsync(ct).ConfigureAwait(false);

        return JsonRpcResponse.Success(requestId, new { disconnected = true });
    }

    private async Task<JsonRpcResponse> HandleImportVendorFileAsync(JsonRpcRequest request, CancellationToken ct)
    {
        var filePath = Path.GetFullPath(ReadRequiredStringParam(request.Params, "path"));
        var engine = await EnsureOnPremEngineAsync(ct).ConfigureAwait(false);
        var imported = await engine.ImportFileAsync(filePath, ct).ConfigureAwait(false);

        var (entry, parsedSchema) = await ResolveEntryFromImportedProjectAsync(imported, ct).ConfigureAwait(false);
        var snapshot = BuildSnapshotFromImportedProject(entry, parsedSchema, imported, isFromLiveRead: false);

        if (string.Equals(Path.GetExtension(filePath), ".osrtup", StringComparison.OrdinalIgnoreCase))
        {
            _cachedOsrtupPaths[entry.ModelId] = filePath;
        }

        QueueCaptureFrame(
            CaptureDirection.Info,
            _connectedTransport.ToString(),
            $"Imported T4TP file '{Path.GetFileName(filePath)}' (model={entry.ModelId})");
        await FlushCapturesAsync(ct).ConfigureAwait(false);

        var vendorFileData = new VendorFileData(
            BrandId: "t4tp",
            ModelId: entry.ModelId,
            FilePath: filePath,
            Snapshot: snapshot);

        return JsonRpcResponse.Success(request.Id, vendorFileData);
    }

    private async Task<JsonRpcResponse> HandleExportVendorFileAsync(JsonRpcRequest request, CancellationToken ct)
    {
        var filePath = Path.GetFullPath(ReadRequiredStringParam(request.Params, "path"));
        var snapshot = ReadRequiredParam<DriverSnapshot>(request.Params, "snapshot");

        var (entry, parsedSchema) = await ResolveCatalogAndSchemaAsync(snapshot.ModelId, ct).ConfigureAwait(false);
        ValidateSnapshot(parsedSchema.Schema, snapshot);

        var engine = await EnsureOnPremEngineAsync(ct).ConfigureAwait(false);
        _cachedOsrtupPaths.TryGetValue(entry.ModelId, out var existingPath);
        if (existingPath is not null && !File.Exists(existingPath))
        {
            existingPath = null;
        }

        var osrtupBytes = await engine.BuildProductionFileAsync(
            entry,
            parsedSchema,
            snapshot.Values,
            existingOsrtupPath: existingPath,
            selectedProgrammingFeatures: snapshot.SelectedProgrammingFeatures,
            ct: ct).ConfigureAwait(false);

        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        await File.WriteAllBytesAsync(filePath, osrtupBytes, ct).ConfigureAwait(false);
        _cachedOsrtupPaths[entry.ModelId] = filePath;

        QueueCaptureFrame(
            CaptureDirection.Info,
            _connectedTransport.ToString(),
            $"Exported .osrtup '{Path.GetFileName(filePath)}' (model={entry.ModelId}, bytes={osrtupBytes.Length})");
        await FlushCapturesAsync(ct).ConfigureAwait(false);

        return JsonRpcResponse.Success(request.Id, new { exported = true, path = filePath });
    }

    private async Task<JsonRpcResponse> HandleReadDriverAsync(JsonRpcRequest request, CancellationToken ct)
    {
        EnsureConnected();
        var modelId = ReadOptionalStringParam(request.Params, "modelId");

        try
        {
            var liveSnapshot = await ReadLiveHardwareAsync(modelId, isOfflineProgrammerTarget: false, ct).ConfigureAwait(false);
            await FlushCapturesAsync(ct).ConfigureAwait(false);
            return JsonRpcResponse.Success(request.Id, liveSnapshot);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            QueueCaptureFrame(
                CaptureDirection.Error,
                _connectedTransport.ToString(),
                $"ReadDriver failed: {ex.Message}");
            await FlushCapturesAsync(ct).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<JsonRpcResponse> HandleProbeDriverPresenceAsync(JsonRpcRequest request, CancellationToken ct)
    {
        EnsureConnected();
        var hintModelId = ReadOptionalStringParam(request.Params, "modelId");

        T4tpCatalogEntry? hintEntry = null;
        CatalogCache? catalog = null;
        if (!string.IsNullOrWhiteSpace(hintModelId))
        {
            catalog = await EnsureCatalogLoadedAsync(ct).ConfigureAwait(false);
            catalog.ByModelId.TryGetValue(hintModelId.Trim(), out hintEntry);
        }

        var isDaliTransport = _connectedTransport == TransportKind.DaliBus;
        var isNfcTransport = _connectedTransport == TransportKind.FeigNfc;
        var pollDelayMs = isDaliTransport ? 400 : isNfcTransport ? 200 : 120;
        var attachDebounce = isDaliTransport || isNfcTransport ? 2 : 3;
        var removeDebounce = isDaliTransport || isNfcTransport ? 2 : 3;

        T4tpResolvedInterface? iface = null;
        try
        {
            iface = await ResolveLiveInterfaceAsync(
                hintEntry?.InterfaceTypeRaw,
                isOfflineProgrammerTarget: false,
                ct).ConfigureAwait(false);

            var bridge = await EnsureBridgeAsync(ct).ConfigureAwait(false);
            var info = await bridge.ProbeDriverPresenceAsync(iface, ct).ConfigureAwait(false);
            if (info is null)
            {
                var notPresent = new DriverPresenceProbeResult(
                    IsPresent: false,
                    BrandId: Capabilities.BrandId,
                    RecommendedPollDelayMs: pollDelayMs,
                    RecommendedAttachDebounceCount: attachDebounce,
                    RecommendedRemoveDebounceCount: removeDebounce);
                return JsonRpcResponse.Success(request.Id, notPresent);
            }

            catalog ??= await EnsureCatalogLoadedAsync(ct).ConfigureAwait(false);
            string? resolvedModelId = null;
            if (!string.IsNullOrWhiteSpace(info.Gtin) &&
                catalog.ByGtin.TryGetValue(info.Gtin.Trim(), out var byGtin))
            {
                resolvedModelId = byGtin.ModelId;
            }
            else if (!string.IsNullOrWhiteSpace(info.ModelId))
            {
                var rawModel = info.ModelId.Trim();
                if (catalog.ByModelId.TryGetValue(rawModel, out var byModel))
                {
                    resolvedModelId = byModel.ModelId;
                }
                else if (catalog.ByBasicCode.TryGetValue(rawModel, out var byBasic))
                {
                    resolvedModelId = byBasic.ModelId;
                }
                else
                {
                    resolvedModelId = rawModel;
                }
            }

            var normalizedSerial = BlackLightProgrammer.Core.Services.AutoProgrammingSessionStore.NormalizeUniqueId(info.SerialNumber);
            var capability = normalizedSerial is not null
                ? DriverIdentityCapability.HardwareSerial
                : DriverIdentityCapability.None;

            if (isNfcTransport)
            {
                var summary = $"NFC probe saw tag: GTIN={info.Gtin}, resolvedModel={resolvedModelId ?? "none"}";
                if (!string.Equals(_lastNfcProbeSummary, summary, StringComparison.Ordinal))
                {
                    _lastNfcProbeSummary = summary;
                    QueueCaptureFrame(CaptureDirection.Info, "FeigNfc", summary);
                    await FlushCapturesAsync(ct).ConfigureAwait(false);
                }
            }

            if (isNfcTransport && resolvedModelId is null)
            {
                var unrecognizedNfc = new DriverPresenceProbeResult(
                    IsPresent: false,
                    BrandId: Capabilities.BrandId,
                    RecommendedPollDelayMs: pollDelayMs,
                    RecommendedAttachDebounceCount: attachDebounce,
                    RecommendedRemoveDebounceCount: removeDebounce);
                return JsonRpcResponse.Success(request.Id, unrecognizedNfc);
            }

            var result = new DriverPresenceProbeResult(
                IsPresent: true,
                BrandId: Capabilities.BrandId,
                ModelId: resolvedModelId,
                UniqueId: normalizedSerial,
                IdentityCapability: capability,
                RecommendedPollDelayMs: pollDelayMs,
                RecommendedAttachDebounceCount: attachDebounce,
                RecommendedRemoveDebounceCount: removeDebounce);

            return JsonRpcResponse.Success(request.Id, result);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (iface is not null)
            {
                InvalidateHardwareCacheIfNeeded(iface, ex.Message);
            }

            var absent = new DriverPresenceProbeResult(
                IsPresent: false,
                BrandId: Capabilities.BrandId,
                RecommendedPollDelayMs: pollDelayMs,
                RecommendedAttachDebounceCount: attachDebounce,
                RecommendedRemoveDebounceCount: removeDebounce,
                DiagnosticDetail: ex.Message);
            return JsonRpcResponse.Success(request.Id, absent);
        }
    }

    private async Task<JsonRpcResponse> HandleWriteDriverAsync(JsonRpcRequest request, CancellationToken ct)
    {
        EnsureConnected();
        var snapshot = ReadRequiredParam<DriverSnapshot>(request.Params, "snapshot");

        var (entry, parsedSchema) = await ResolveCatalogAndSchemaAsync(snapshot.ModelId, ct).ConfigureAwait(false);
        ValidateSnapshot(parsedSchema.Schema, snapshot);

        await WriteLiveHardwareAsync(entry, parsedSchema, snapshot, isOfflineProgrammerTarget: false, ct).ConfigureAwait(false);
        await FlushCapturesAsync(ct).ConfigureAwait(false);
        return JsonRpcResponse.Success(request.Id, new { written = true });
    }

    private async Task<JsonRpcResponse> HandleReadProgrammerAsync(JsonRpcRequest request, CancellationToken ct)
    {
        EnsureConnected();
        EnsureOfflineProgrammerSupported();
        var modelId = ReadOptionalStringParam(request.Params, "modelId");

        var liveSnapshot = await ReadLiveHardwareAsync(modelId, isOfflineProgrammerTarget: true, ct).ConfigureAwait(false);
        await FlushCapturesAsync(ct).ConfigureAwait(false);
        return JsonRpcResponse.Success(request.Id, liveSnapshot);
    }

    private async Task<JsonRpcResponse> HandleWriteProgrammerAsync(JsonRpcRequest request, CancellationToken ct)
    {
        EnsureConnected();
        EnsureOfflineProgrammerSupported();
        var snapshot = ReadRequiredParam<DriverSnapshot>(request.Params, "snapshot");

        var (entry, parsedSchema) = await ResolveCatalogAndSchemaAsync(snapshot.ModelId, ct).ConfigureAwait(false);
        ValidateSnapshot(parsedSchema.Schema, snapshot);

        await WriteLiveHardwareAsync(entry, parsedSchema, snapshot, isOfflineProgrammerTarget: true, ct).ConfigureAwait(false);
        await FlushCapturesAsync(ct).ConfigureAwait(false);
        return JsonRpcResponse.Success(request.Id, new { written = true });
    }

    private void EnsureOfflineProgrammerSupported()
    {
        if (_connectedTransport == TransportKind.DaliBus &&
            (_connectedPortId is null || !_connectedPortId.StartsWith("COM", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("OSRAM DALI magic does not support offline programmer memory.");
        }

        if (_connectedTransport == TransportKind.FeigNfc)
        {
            throw new InvalidOperationException("FEIG NFC reader does not support offline programmer memory.");
        }
    }

    private static bool IsSyntheticDaliPortId(string portId) =>
        portId.Trim().StartsWith("DALI-USB-", StringComparison.OrdinalIgnoreCase);

    private static bool IsSyntheticFeigPortId(string portId) =>
        portId.Trim().StartsWith("FEIG-USB-", StringComparison.OrdinalIgnoreCase);

    private async Task<T4tpResolvedInterface> ResolveLiveInterfaceAsync(
        string? driverInterfaceTypeRaw,
        bool isOfflineProgrammerTarget,
        CancellationToken ct)
    {
        var iface = T4tpInterfaceResolver.ResolveInterface(
            _connectedTransport,
            _connectedPortId!,
            driverInterfaceTypeRaw,
            isOfflineProgrammerTarget);

        if (iface.InterfaceTypeValue == T4tpInterfaceResolver.InterfaceTypeNfc &&
            IsSyntheticFeigPortId(iface.InterfaceName))
        {
            if (!string.IsNullOrWhiteSpace(_resolvedFeigInterfaceId))
            {
                return iface with
                {
                    InterfaceName = _resolvedFeigInterfaceId,
                    DisplayLabel = $"FEIG NFC ({_resolvedFeigInterfaceId})"
                };
            }

            var feigBridge = await EnsureBridgeAsync(ct).ConfigureAwait(false);
            var feigDiscovered = await Task.Run(() => feigBridge.DiscoverInterfaces(), ct).ConfigureAwait(false);
            var feigPorts = feigDiscovered
                .Where(p => p.Kind == TransportKind.FeigNfc && !string.IsNullOrWhiteSpace(p.PortId))
                .ToList();

            if (feigPorts.Count == 0)
            {
                QueueCaptureFrame(
                    CaptureDirection.Info,
                    "FeigNfc",
                    $"DiscoverInterfaces returned {feigDiscovered.Count} total interface(s), 0 FEIG NFC.");
                await FlushCapturesAsync(ct).ConfigureAwait(false);
                throw new InvalidOperationException(
                    T4tpErrorCodes.FormatReturnCodeForInterface(200, T4tpInterfaceResolver.InterfaceTypeNfc));
            }

            DevicePortInfo feigMatched;
            if (feigPorts.Count == 1)
            {
                feigMatched = feigPorts[0];
            }
            else
            {
                var suffix = _connectedPortId!.Trim()["FEIG-USB-".Length..];
                if (int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out var index) &&
                    index >= 0 && index < feigPorts.Count)
                {
                    feigMatched = feigPorts[index];
                }
                else
                {
                    feigMatched = feigPorts[0];
                }
            }

            _resolvedFeigInterfaceId = feigMatched.PortId.Trim();
            QueueCaptureFrame(
                CaptureDirection.Info,
                "FeigNfc",
                $"Resolved synthetic port '{_connectedPortId}' -> T4TP FEIG NFC interface '{_resolvedFeigInterfaceId}'");

            return iface with
            {
                InterfaceName = _resolvedFeigInterfaceId,
                DisplayLabel = $"FEIG NFC ({_resolvedFeigInterfaceId})"
            };
        }

        if (iface.InterfaceTypeValue != T4tpInterfaceResolver.InterfaceTypeDali ||
            !IsSyntheticDaliPortId(iface.InterfaceName))
        {
            return iface;
        }

        if (!string.IsNullOrWhiteSpace(_resolvedDaliInterfaceId))
        {
            return iface with
            {
                InterfaceName = _resolvedDaliInterfaceId,
                DisplayLabel = $"{PortClassificationHelper.OsramDaliMagicDisplayName} ({_resolvedDaliInterfaceId})"
            };
        }

        var bridge = await EnsureBridgeAsync(ct).ConfigureAwait(false);
        var discovered = await Task.Run(() => bridge.DiscoverInterfaces(), ct).ConfigureAwait(false);
        var daliPorts = discovered
            .Where(p => p.Kind == TransportKind.DaliBus && !string.IsNullOrWhiteSpace(p.PortId))
            .ToList();

        if (daliPorts.Count == 0)
        {
            QueueCaptureFrame(
                CaptureDirection.Info,
                "DaliBus",
                $"DiscoverInterfaces returned {discovered.Count} total interface(s), 0 DALI.");
            await FlushCapturesAsync(ct).ConfigureAwait(false);
            throw new InvalidOperationException(
                T4tpErrorCodes.FormatReturnCodeForInterface(200, T4tpInterfaceResolver.InterfaceTypeDali));
        }

        DevicePortInfo matched;
        if (daliPorts.Count == 1)
        {
            matched = daliPorts[0];
        }
        else
        {
            var suffix = _connectedPortId!.Trim()["DALI-USB-".Length..];
            if (int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out var index) &&
                index >= 0 && index < daliPorts.Count)
            {
                matched = daliPorts[index];
            }
            else
            {
                matched = daliPorts[0];
            }
        }

        _resolvedDaliInterfaceId = matched.PortId.Trim();
        QueueCaptureFrame(
            CaptureDirection.Info,
            "DaliBus",
            $"Resolved synthetic port '{_connectedPortId}' -> T4TP DALI interface '{_resolvedDaliInterfaceId}'");

        return iface with
        {
            InterfaceName = _resolvedDaliInterfaceId,
            DisplayLabel = $"{PortClassificationHelper.OsramDaliMagicDisplayName} ({_resolvedDaliInterfaceId})"
        };
    }

    private void InvalidateHardwareCacheIfNeeded(T4tpResolvedInterface iface, string? message, int? returnCode = null)
    {
        var isDali = iface.InterfaceTypeValue == T4tpInterfaceResolver.InterfaceTypeDali;
        var isNfc = iface.InterfaceTypeValue is T4tpInterfaceResolver.InterfaceTypeNfc or T4tpInterfaceResolver.InterfaceTypeNfcCom;
        if (!isDali && !isNfc)
        {
            return;
        }

        var isInterfaceFailure = (returnCode.HasValue && returnCode.Value is >= 200 and <= 206) ||
                                 (!string.IsNullOrWhiteSpace(message) &&
                                  (message.Contains("Specified PI not found", StringComparison.OrdinalIgnoreCase) ||
                                   message.Contains("disconnected", StringComparison.OrdinalIgnoreCase) ||
                                   message.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
                                   message.Contains("Cannot parse the ReaderID", StringComparison.OrdinalIgnoreCase) ||
                                   message.Contains("ReaderID", StringComparison.OrdinalIgnoreCase) ||
                                   message.Contains("(200)", StringComparison.OrdinalIgnoreCase) ||
                                   message.Contains("(205)", StringComparison.OrdinalIgnoreCase) ||
                                   message.Contains("(206)", StringComparison.OrdinalIgnoreCase)));

        if (isInterfaceFailure)
        {
            if (isDali)
            {
                _resolvedDaliInterfaceId = null;
            }

            if (isNfc)
            {
                _resolvedFeigInterfaceId = null;
            }

            _bridge?.InvalidateCachedSession();
        }
    }

    private async Task<DriverSnapshot> ReadLiveHardwareAsync(
        string? modelId,
        bool isOfflineProgrammerTarget,
        CancellationToken ct)
    {
        T4tpCatalogEntry? hintEntry = null;
        if (!string.IsNullOrWhiteSpace(modelId))
        {
            var catalog = await EnsureCatalogLoadedAsync(ct).ConfigureAwait(false);
            catalog.ByModelId.TryGetValue(modelId.Trim(), out hintEntry);
        }

        var iface = await ResolveLiveInterfaceAsync(
            hintEntry?.InterfaceTypeRaw,
            isOfflineProgrammerTarget,
            ct).ConfigureAwait(false);

        var onPremTask = StartOnPremInBackgroundAsync(ct);
        byte[] rawBytes;
        try
        {
            var bridge = await EnsureBridgeAsync(ct).ConfigureAwait(false);
            rawBytes = await bridge.ReadbackDriverAsync(iface, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            InvalidateHardwareCacheIfNeeded(iface, ex.Message);
            ObserveInBackground(onPremTask);
            throw;
        }

        if (rawBytes.Length == 0)
        {
            ObserveInBackground(onPremTask);
            throw new InvalidOperationException(
                $"No readback payload returned from {iface.DisplayLabel}.");
        }

        var tempPath = Path.Combine(Path.GetTempPath(), $"blp-t4tp-rb-{Guid.NewGuid():N}.osrtur");
        try
        {
            await File.WriteAllBytesAsync(tempPath, rawBytes, ct).ConfigureAwait(false);
            var engine = await onPremTask.ConfigureAwait(false);
            var imported = await engine.ImportFileAsync(tempPath, ct).ConfigureAwait(false);

            var (resolvedEntry, parsedSchema) = await ResolveEntryFromImportedProjectAsync(imported, ct)
                .ConfigureAwait(false);
            var snapshot = BuildSnapshotFromImportedProject(resolvedEntry, parsedSchema, imported, isFromLiveRead: true);

            QueueCaptureFrame(
                CaptureDirection.Rx,
                iface.DisplayLabel,
                $"Readback OK: model={resolvedEntry.ModelId} gtin={resolvedEntry.Gtin} ({rawBytes.Length} B)");

            return snapshot;
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Best-effort temp cleanup.
                }
            }
        }
    }

    private async Task WriteLiveHardwareAsync(
        T4tpCatalogEntry entry,
        T4tpParsedFeaSchema parsedSchema,
        DriverSnapshot snapshot,
        bool isOfflineProgrammerTarget,
        CancellationToken ct)
    {
        var engine = await EnsureOnPremEngineAsync(ct).ConfigureAwait(false);
        _cachedOsrtupPaths.TryGetValue(entry.ModelId, out var existingPath);
        if (existingPath is not null && !File.Exists(existingPath))
        {
            existingPath = null;
        }

        var osrtupBytes = await engine.BuildProductionFileAsync(
            entry,
            parsedSchema,
            snapshot.Values,
            existingOsrtupPath: existingPath,
            selectedProgrammingFeatures: snapshot.SelectedProgrammingFeatures,
            ct: ct).ConfigureAwait(false);

        var tempPath = Path.Combine(Path.GetTempPath(), $"blp-t4tp-wr-{Guid.NewGuid():N}.osrtup");
        try
        {
            await File.WriteAllBytesAsync(tempPath, osrtupBytes, ct).ConfigureAwait(false);
            var iface = await ResolveLiveInterfaceAsync(
                entry.InterfaceTypeRaw,
                isOfflineProgrammerTarget,
                ct).ConfigureAwait(false);

            QueueCaptureFrame(
                CaptureDirection.Tx,
                iface.DisplayLabel,
                $"Programming model={entry.ModelId} ({osrtupBytes.Length} B) via {iface.DisplayLabel}");

            var bridge = await EnsureBridgeAsync(ct).ConfigureAwait(false);
            T4tpProgramResult result;
            try
            {
                result = await bridge.ProgramFileAsync(
                    tempPath,
                    iface,
                    allowFamilyProgramming: false,
                    onProgress: (_, msg) => QueueCaptureFrame(CaptureDirection.Info, iface.DisplayLabel, msg),
                    ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                InvalidateHardwareCacheIfNeeded(iface, ex.Message);
                throw;
            }

            if (!result.Succeeded)
            {
                InvalidateHardwareCacheIfNeeded(iface, result.Message, result.ReturnCode);
                QueueCaptureFrame(CaptureDirection.Error, iface.DisplayLabel, result.Message);
                throw new InvalidOperationException(result.Message);
            }

            QueueCaptureFrame(
                CaptureDirection.Info,
                iface.DisplayLabel,
                $"Write verified cleanly: model={entry.ModelId} ({result.Message})");
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Best-effort temp cleanup.
                }
            }
        }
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

    private static DriverSnapshot BuildSnapshotFromImportedProject(
        T4tpCatalogEntry entry,
        T4tpParsedFeaSchema parsedSchema,
        T4tpImportedProject imported,
        bool isFromLiveRead)
    {
        var values = parsedSchema.Schema.Parameters.ToDictionary(
            p => p.Key,
            p => p.DefaultValue,
            StringComparer.OrdinalIgnoreCase);

        if (parsedSchema.Schema.Parameters.FirstOrDefault(p => p.Key == T4tpFeaSchemaMapper.OperatingModeKey) is ParameterDescriptor opModeDesc &&
            opModeDesc.EnumOptions is not null)
        {
            var match = opModeDesc.EnumOptions.FirstOrDefault(opt =>
                !string.IsNullOrWhiteSpace(imported.SelectedOperatingModeDisplayName) &&
                string.Equals(opt.Trim(), imported.SelectedOperatingModeDisplayName.Trim(), StringComparison.OrdinalIgnoreCase));

            if (match is null && !string.IsNullOrWhiteSpace(imported.SelectedOperatingModeName))
            {
                var spec = parsedSchema.OperatingModes.FirstOrDefault(m =>
                    string.Equals(m.Name, imported.SelectedOperatingModeName.Trim(), StringComparison.OrdinalIgnoreCase));
                if (spec is not null)
                {
                    match = spec.DisplayName;
                }
            }

            if (match is not null)
            {
                values[T4tpFeaSchemaMapper.OperatingModeKey] = ParameterValue.FromEnum(match);
            }
        }

        foreach (var descriptor in parsedSchema.Schema.Parameters)
        {
            if (string.Equals(descriptor.Key, T4tpFeaSchemaMapper.OperatingModeKey, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!imported.RawProperties.TryGetValue(descriptor.Key, out var rawText))
            {
                continue;
            }

            if (descriptor.ReadOnly || descriptor.Kind == ParameterKind.ReadOnly)
            {
                continue;
            }

            if (string.Equals(rawText.Trim(), "Off", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            switch (descriptor.Kind)
            {
                case ParameterKind.Boolean:
                {
                    var boolVal = string.Equals(rawText.Trim(), "true", StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(rawText.Trim(), "1", StringComparison.Ordinal);
                    values[descriptor.Key] = ParameterValue.FromBool(boolVal);
                    break;
                }

                case ParameterKind.Enum:
                {
                    var optMatch = descriptor.EnumOptions?.FirstOrDefault(opt =>
                        string.Equals(opt.Trim(), rawText.Trim(), StringComparison.OrdinalIgnoreCase));
                    if (optMatch is null &&
                        parsedSchema.PropertiesByKey.TryGetValue(descriptor.Key, out var meta) &&
                        meta.EnumRawValueToLabel is not null &&
                        meta.EnumRawValueToLabel.TryGetValue(rawText.Trim(), out var mappedLabel))
                    {
                        optMatch = mappedLabel;
                    }

                    if (optMatch is null &&
                        descriptor.EnumOptions is not null &&
                        double.TryParse(rawText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var rawNum) &&
                        double.IsFinite(rawNum))
                    {
                        optMatch = descriptor.EnumOptions.FirstOrDefault(opt =>
                            double.TryParse(opt.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var optNum) &&
                            double.IsFinite(optNum) &&
                            Math.Abs(optNum - rawNum) <= 1e-6);
                    }

                    if (optMatch is not null)
                    {
                        values[descriptor.Key] = ParameterValue.FromEnum(optMatch);
                    }

                    break;
                }

                case ParameterKind.Numeric:
                {
                    if (double.TryParse(rawText.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var numVal) &&
                        double.IsFinite(numVal))
                    {
                        values[descriptor.Key] = ParameterValue.FromNumber(numVal);
                    }

                    break;
                }
            }
        }

        return new DriverSnapshot(
            BrandId: "t4tp",
            ModelId: entry.ModelId,
            ReportedHardwareModelId: entry.ModelId,
            Values: values,
            IsFromLiveRead: isFromLiveRead)
        {
            SelectedProgrammingFeatures = !isFromLiveRead && imported.SelectedProgrammingFeatures is { Count: > 0 }
                ? imported.SelectedProgrammingFeatures
                : null
        };
    }

    private async Task<(T4tpCatalogEntry Entry, T4tpParsedFeaSchema Schema)> ResolveEntryFromImportedProjectAsync(
        T4tpImportedProject imported,
        CancellationToken ct)
    {
        var catalog = await EnsureCatalogLoadedAsync(ct).ConfigureAwait(false);
        T4tpCatalogEntry? entry = null;

        if (!string.IsNullOrWhiteSpace(imported.BasicCode))
        {
            catalog.ByModelId.TryGetValue(imported.BasicCode.Trim(), out entry);
            entry ??= catalog.ByBasicCode.TryGetValue(imported.BasicCode.Trim(), out var byBc) ? byBc : null;
        }

        if (entry is null && !string.IsNullOrWhiteSpace(imported.Gtin))
        {
            catalog.ByGtin.TryGetValue(imported.Gtin.Trim(), out entry);
        }

        if (entry is null && !string.IsNullOrWhiteSpace(imported.XmlRef))
        {
            catalog.ByXmlRef.TryGetValue(Path.GetFileName(imported.XmlRef.Trim()), out entry);
        }

        if (entry is null)
        {
            throw new InvalidOperationException(
                $"Imported T4TP device (BasicCode='{imported.BasicCode}', GTIN='{imported.Gtin}') was not found in the local catalog.");
        }

        var parsedSchema = GetOrBuildSchema(entry);
        return (entry, parsedSchema);
    }

    private async Task<(T4tpCatalogEntry Entry, T4tpParsedFeaSchema Schema)> ResolveCatalogAndSchemaAsync(
        string modelId,
        CancellationToken ct)
    {
        var catalog = await EnsureCatalogLoadedAsync(ct).ConfigureAwait(false);
        if (!catalog.ByModelId.TryGetValue(modelId.Trim(), out var entry))
        {
            throw new InvalidOperationException($"Unknown T4TP model '{modelId}'.");
        }

        return (entry, GetOrBuildSchema(entry));
    }

    private T4tpParsedFeaSchema GetOrBuildSchema(T4tpCatalogEntry entry)
    {
        if (_schemaCache.TryGetValue(entry.ModelId, out var cached))
        {
            return cached;
        }

        var feaPath = Path.Combine(_paths!.FeaDir, entry.FeaFileName);
        var built = T4tpFeaSchemaMapper.BuildSchema(entry, feaPath);
        _schemaCache[entry.ModelId] = built;
        return built;
    }

    private async Task<CatalogCache> EnsureCatalogLoadedAsync(CancellationToken ct)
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

            _paths ??= T4tpPayloadLocator.Resolve();
            var entries = await Task.Run(
                () => T4tpCatalogStore.LoadAll(_paths.DatabasePath, _paths.FeaDir),
                ct).ConfigureAwait(false);

            var byModelId = new Dictionary<string, T4tpCatalogEntry>(StringComparer.OrdinalIgnoreCase);
            var byBasicCode = new Dictionary<string, T4tpCatalogEntry>(StringComparer.OrdinalIgnoreCase);
            var byGtin = new Dictionary<string, T4tpCatalogEntry>(StringComparer.OrdinalIgnoreCase);
            var byXmlRef = new Dictionary<string, T4tpCatalogEntry>(StringComparer.OrdinalIgnoreCase);
            var summaries = new List<DriverModelSummary>(entries.Count);

            foreach (var e in entries)
            {
                byModelId[e.ModelId] = e;
                if (!string.IsNullOrWhiteSpace(e.BasicCode))
                {
                    byBasicCode.TryAdd(e.BasicCode, e);
                }

                if (!string.IsNullOrWhiteSpace(e.Gtin))
                {
                    byGtin.TryAdd(e.Gtin, e);
                }

                if (!string.IsNullOrWhiteSpace(e.XmlRef))
                {
                    byXmlRef.TryAdd(Path.GetFileName(e.XmlRef), e);
                }

                summaries.Add(T4tpCatalogStore.ToModelSummary(e));
            }

            _catalog = new CatalogCache
            {
                Entries = entries,
                Summaries = summaries,
                ByModelId = byModelId,
                ByBasicCode = byBasicCode,
                ByGtin = byGtin,
                ByXmlRef = byXmlRef
            };

            return _catalog;
        }
        finally
        {
            _initGate.Release();
        }
    }

    private async Task<T4tpOnPremEngine> EnsureOnPremEngineAsync(CancellationToken ct)
    {
        if (_onPremEngine is not null)
        {
            return _onPremEngine;
        }

        await EnsureCatalogLoadedAsync(ct).ConfigureAwait(false);
        await _initGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _onPremEngine ??= new T4tpOnPremEngine(
                _paths!,
                msg => QueueCaptureFrame(CaptureDirection.Info, "OnPrem", msg));
            return _onPremEngine;
        }
        finally
        {
            _initGate.Release();
        }
    }

    private async Task<T4tpOnPremEngine> StartOnPremInBackgroundAsync(CancellationToken ct)
    {
        var engine = await EnsureOnPremEngineAsync(ct).ConfigureAwait(false);
        await engine.EnsureStartedAsync(ct).ConfigureAwait(false);
        return engine;
    }

    private async Task PrewarmOnPremSafeAsync()
    {
        try
        {
            var token = _shutdownCts.Token;
            var engine = await EnsureOnPremEngineAsync(token).ConfigureAwait(false);
            await engine.EnsureStartedAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown during pre-warm.
        }
        catch (ObjectDisposedException)
        {
            // Normal shutdown during pre-warm.
        }
        catch (Exception ex)
        {
            QueueCaptureFrame(CaptureDirection.Error, "OnPrem", $"Background pre-warm failed: {ex.Message}");
        }
    }

    private static void ObserveInBackground(Task task)
    {
        _ = task.ContinueWith(
            static t => _ = t.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private async Task<IT4tpHardwareBridge> EnsureBridgeAsync(CancellationToken ct)
    {
        if (_bridge is not null)
        {
            return _bridge;
        }

        await EnsureCatalogLoadedAsync(ct).ConfigureAwait(false);
        _bridge ??= _bridgeFactory(
            _paths!,
            msg => QueueCaptureFrame(CaptureDirection.Error, "Hardware", msg));
        return _bridge;
    }

    private void EnsureConnected()
    {
        if (!_isConnected || string.IsNullOrWhiteSpace(_connectedPortId))
        {
            throw new InvalidOperationException("Not connected to a T4TP port. Connect before driver/programmer I/O.");
        }
    }

    private void QueueCaptureFrame(CaptureDirection direction, string transport, string summary)
    {
        if (_disposed)
        {
            return;
        }

        var entry = new CaptureFrameEntry(
            TimestampUtc: DateTimeOffset.UtcNow,
            BrandId: "t4tp",
            Direction: direction,
            Transport: transport,
            Summary: summary,
            HexPayload: null);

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
