using System.Globalization;
using System.Text.Json;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Rpc;

namespace BlackLightProgrammer.Adapter.Mock;

internal sealed class MockAdapterServer
{
    private sealed record MockVendorFileDocument(
        string Format,
        string BrandId,
        string ModelId,
        string? ReportedHardwareModelId,
        Dictionary<string, ParameterValue> Values);

    private static readonly JsonSerializerOptions VendorFileJsonOptions = new(JsonRpcSerializer.Options)
    {
        WriteIndented = true
    };

    private readonly JsonRpcLineChannel _channel;
    private readonly MockDriverCatalog _catalog = new();
    private readonly Dictionary<string, Dictionary<string, ParameterValue>> _driverMemory = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, ParameterValue>> _programmerMemory = new(StringComparer.OrdinalIgnoreCase);

    private bool _isConnected;
    private string? _connectedPortId;
    private TransportKind _connectedTransport = TransportKind.SerialCom;
    private bool _connectedDryRun;

    public MockAdapterServer(JsonRpcLineChannel channel)
    {
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
    }

    public async Task RunAsync(CancellationToken ct = default)
    {
        while (!ct.IsCancellationRequested)
        {
            using var doc = await _channel.ReadNextMessageAsync(onStrayStdoutLine: null, ct).ConfigureAwait(false);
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
                Console.Error.WriteLine($"[Adapter.Mock] Failed to parse JSON-RPC request: {ex.Message}");
                continue;
            }

            if (request is null || string.IsNullOrWhiteSpace(request.Id) || string.IsNullOrWhiteSpace(request.Method))
            {
                continue;
            }

            if (string.Equals(request.Method, "debug.crash", StringComparison.Ordinal))
            {
                Console.Error.WriteLine("[Adapter.Mock] Simulating immediate process crash via debug.crash.");
                Environment.Exit(99);
                return;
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

    private async Task<JsonRpcResponse> HandleRequestAsync(JsonRpcRequest request, CancellationToken ct)
    {
        switch (request.Method)
        {
            case "adapter.getCapabilities":
                return JsonRpcResponse.Success(request.Id, _catalog.Capabilities);

            case "adapter.listPorts":
                return JsonRpcResponse.Success(request.Id, _catalog.Ports);

            case "adapter.listModels":
                return JsonRpcResponse.Success(request.Id, _catalog.ListModels());

            case "adapter.getModelSchema":
            {
                var modelId = RequireStringParam(request.Params, "modelId");
                var schema = RequireSchema(modelId);
                return JsonRpcResponse.Success(request.Id, schema);
            }

            case "adapter.connect":
            {
                var portId = RequireStringParam(request.Params, "portId");
                var transportKind = GetEnumParam(request.Params, "transportKind", TransportKind.SerialCom);
                var dryRun = GetBoolParam(request.Params, "dryRun", defaultValue: false);

                _isConnected = true;
                _connectedPortId = portId;
                _connectedTransport = transportKind;
                _connectedDryRun = dryRun;

                Console.Out.WriteLine($"[Adapter.Mock] Connected port={portId} transport={transportKind} dryRun={dryRun}");

                await EmitCaptureAsync(
                    CaptureDirection.Info,
                    $"Connected to {portId} ({transportKind}, dryRun={dryRun})",
                    hexPayload: null,
                    ct).ConfigureAwait(false);

                return JsonRpcResponse.Success(request.Id, new { connected = true });
            }

            case "adapter.disconnect":
            {
                var previousPort = _connectedPortId ?? "none";
                _isConnected = false;
                _connectedPortId = null;
                _connectedDryRun = false;

                await EmitCaptureAsync(
                    CaptureDirection.Info,
                    $"Disconnected from {previousPort}",
                    hexPayload: null,
                    ct).ConfigureAwait(false);

                return JsonRpcResponse.Success(request.Id, new { disconnected = true });
            }

            case "adapter.readDriver":
            {
                EnsureConnected(allowDryRun: false);
                var modelId = GetOptionalStringParam(request.Params, "modelId") ?? _catalog.ListModels()[0].ModelId;
                var target = GetOptionalParam<TargetAddress>(request.Params, "target");
                var schema = RequireSchema(modelId);
                var values = GetOrCreateDriverMemory(schema, target);

                var currentMa = ExtractCurrentMa(values);
                await EmitProtocolExchangeAsync(
                    txSummary: $"READ_DRIVER model={schema.ModelId} target={FormatTarget(target)}",
                    txHex: BuildFrameHex(opcode: 0x03, schema.ModelId, currentMa),
                    rxSummary: $"READ_DRIVER_OK model={schema.ModelId} current={currentMa}mA",
                    rxHex: BuildFrameHex(opcode: 0x83, schema.ModelId, currentMa),
                    ct).ConfigureAwait(false);

                var snapshot = new DriverSnapshot(
                    BrandId: MockDriverCatalog.BrandId,
                    ModelId: schema.ModelId,
                    ReportedHardwareModelId: schema.ModelId,
                    Values: new Dictionary<string, ParameterValue>(values, StringComparer.Ordinal),
                    IsFromLiveRead: true);

                return JsonRpcResponse.Success(request.Id, snapshot);
            }

            case "adapter.writeDriver":
            {
                var snapshot = RequireParam<DriverSnapshot>(request.Params, "snapshot");
                var target = GetOptionalParam<TargetAddress>(request.Params, "target");
                var dryRun = GetBoolParam(request.Params, "dryRun", defaultValue: _connectedDryRun);
                EnsureConnected(allowDryRun: dryRun);

                var schema = RequireSchema(snapshot.ModelId);
                var currentMa = ExtractCurrentMa(snapshot.Values);

                await EmitProtocolExchangeAsync(
                    txSummary: $"{(dryRun ? "DRY_RUN_" : string.Empty)}WRITE_DRIVER model={schema.ModelId} current={currentMa}mA",
                    txHex: BuildFrameHex(opcode: 0x10, schema.ModelId, currentMa),
                    rxSummary: $"{(dryRun ? "DRY_RUN_" : string.Empty)}WRITE_DRIVER_ACK model={schema.ModelId}",
                    rxHex: BuildFrameHex(opcode: 0x90, schema.ModelId, currentMa),
                    ct).ConfigureAwait(false);

                if (!dryRun)
                {
                    var stored = GetOrCreateDriverMemory(schema, target);
                    MergeValues(schema, stored, snapshot.Values);
                }

                return JsonRpcResponse.Success(request.Id, new { ok = true });
            }

            case "adapter.readProgrammer":
            {
                EnsureConnected(allowDryRun: false);
                var modelId = GetOptionalStringParam(request.Params, "modelId") ?? _catalog.ListModels()[0].ModelId;
                var schema = RequireSchema(modelId);
                var values = GetOrCreateProgrammerMemory(schema);
                var currentMa = ExtractCurrentMa(values);

                await EmitProtocolExchangeAsync(
                    txSummary: $"READ_PROGRAMMER model={schema.ModelId}",
                    txHex: BuildFrameHex(opcode: 0x04, schema.ModelId, currentMa),
                    rxSummary: $"READ_PROGRAMMER_OK model={schema.ModelId} current={currentMa}mA",
                    rxHex: BuildFrameHex(opcode: 0x84, schema.ModelId, currentMa),
                    ct).ConfigureAwait(false);

                var snapshot = new DriverSnapshot(
                    BrandId: MockDriverCatalog.BrandId,
                    ModelId: schema.ModelId,
                    ReportedHardwareModelId: schema.ModelId,
                    Values: new Dictionary<string, ParameterValue>(values, StringComparer.Ordinal),
                    IsFromLiveRead: true);

                return JsonRpcResponse.Success(request.Id, snapshot);
            }

            case "adapter.writeProgrammer":
            {
                var snapshot = RequireParam<DriverSnapshot>(request.Params, "snapshot");
                var dryRun = GetBoolParam(request.Params, "dryRun", defaultValue: _connectedDryRun);
                EnsureConnected(allowDryRun: dryRun);

                var schema = RequireSchema(snapshot.ModelId);
                var currentMa = ExtractCurrentMa(snapshot.Values);

                await EmitProtocolExchangeAsync(
                    txSummary: $"{(dryRun ? "DRY_RUN_" : string.Empty)}WRITE_PROGRAMMER model={schema.ModelId} current={currentMa}mA",
                    txHex: BuildFrameHex(opcode: 0x14, schema.ModelId, currentMa),
                    rxSummary: $"{(dryRun ? "DRY_RUN_" : string.Empty)}WRITE_PROGRAMMER_ACK model={schema.ModelId}",
                    rxHex: BuildFrameHex(opcode: 0x94, schema.ModelId, currentMa),
                    ct).ConfigureAwait(false);

                if (!dryRun)
                {
                    var stored = GetOrCreateProgrammerMemory(schema);
                    MergeValues(schema, stored, snapshot.Values);
                }

                return JsonRpcResponse.Success(request.Id, new { ok = true });
            }

            case "adapter.importVendorFile":
            {
                var path = RequireStringParam(request.Params, "path");
                var fullPath = Path.GetFullPath(path);
                if (!File.Exists(fullPath))
                {
                    throw new FileNotFoundException($"Mock vendor file not found: '{fullPath}'.", fullPath);
                }

                var json = await File.ReadAllTextAsync(fullPath, ct).ConfigureAwait(false);
                var fileDoc = JsonSerializer.Deserialize<MockVendorFileDocument>(json, VendorFileJsonOptions)
                    ?? throw new InvalidDataException($"Invalid mock vendor file content in '{fullPath}'.");

                var schema = RequireSchema(fileDoc.ModelId);
                var values = _catalog.CreateDefaultValues(schema);
                MergeValues(schema, values, fileDoc.Values);

                var snapshot = new DriverSnapshot(
                    BrandId: MockDriverCatalog.BrandId,
                    ModelId: schema.ModelId,
                    ReportedHardwareModelId: fileDoc.ReportedHardwareModelId ?? schema.ModelId,
                    Values: values,
                    IsFromLiveRead: false);

                await EmitCaptureAsync(
                    CaptureDirection.Info,
                    $"Imported vendor file '{fullPath}' ({schema.ModelId})",
                    hexPayload: null,
                    ct).ConfigureAwait(false);

                return JsonRpcResponse.Success(
                    request.Id,
                    new VendorFileData(MockDriverCatalog.BrandId, schema.ModelId, fullPath, snapshot));
            }

            case "adapter.exportVendorFile":
            {
                var path = RequireStringParam(request.Params, "path");
                var snapshot = RequireParam<DriverSnapshot>(request.Params, "snapshot");
                var schema = RequireSchema(snapshot.ModelId);
                var fullPath = Path.GetFullPath(path);

                var directory = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var document = new MockVendorFileDocument(
                    Format: "BlackLightMockDriver/1.0",
                    BrandId: MockDriverCatalog.BrandId,
                    ModelId: schema.ModelId,
                    ReportedHardwareModelId: snapshot.ReportedHardwareModelId ?? schema.ModelId,
                    Values: new Dictionary<string, ParameterValue>(snapshot.Values, StringComparer.Ordinal));

                var json = JsonSerializer.Serialize(document, VendorFileJsonOptions);
                await File.WriteAllTextAsync(fullPath, json, ct).ConfigureAwait(false);

                await EmitCaptureAsync(
                    CaptureDirection.Info,
                    $"Exported vendor file '{fullPath}' ({schema.ModelId})",
                    hexPayload: null,
                    ct).ConfigureAwait(false);

                return JsonRpcResponse.Success(request.Id, new { ok = true, path = fullPath });
            }

            default:
                return JsonRpcResponse.Failure(request.Id, -32601, $"Unknown JSON-RPC method '{request.Method}'.");
        }
    }

    private void EnsureConnected(bool allowDryRun)
    {
        if (!_isConnected && !allowDryRun)
        {
            throw new InvalidOperationException("Mock adapter is not connected to a port. Call adapter.connect first.");
        }
    }

    private DriverSchema RequireSchema(string modelId)
    {
        if (_catalog.TryGetSchema(modelId, out var schema) && schema is not null)
        {
            return schema;
        }

        throw new ArgumentException($"Unknown mock driver model '{modelId}'.", nameof(modelId));
    }

    private Dictionary<string, ParameterValue> GetOrCreateDriverMemory(DriverSchema schema, TargetAddress? target)
    {
        var key = $"{schema.ModelId}::{FormatTarget(target)}";
        if (!_driverMemory.TryGetValue(key, out var values))
        {
            values = _catalog.CreateDefaultValues(schema);
            _driverMemory[key] = values;
        }

        return values;
    }

    private Dictionary<string, ParameterValue> GetOrCreateProgrammerMemory(DriverSchema schema)
    {
        if (!_programmerMemory.TryGetValue(schema.ModelId, out var values))
        {
            values = _catalog.CreateDefaultValues(schema);
            _programmerMemory[schema.ModelId] = values;
        }

        return values;
    }

    private static void MergeValues(
        DriverSchema schema,
        Dictionary<string, ParameterValue> target,
        IReadOnlyDictionary<string, ParameterValue> incoming)
    {
        var descriptors = schema.Parameters.ToDictionary(p => p.Key, StringComparer.Ordinal);
        foreach (var (key, value) in incoming)
        {
            if (descriptors.TryGetValue(key, out var descriptor) &&
                !descriptor.ReadOnly &&
                descriptor.Kind != ParameterKind.ReadOnly)
            {
                target[key] = value;
            }
        }
    }

    private async Task EmitProtocolExchangeAsync(
        string txSummary,
        string txHex,
        string rxSummary,
        string rxHex,
        CancellationToken ct)
    {
        await EmitCaptureAsync(CaptureDirection.Tx, txSummary, txHex, ct).ConfigureAwait(false);
        await EmitCaptureAsync(CaptureDirection.Rx, rxSummary, rxHex, ct).ConfigureAwait(false);
    }

    private Task EmitCaptureAsync(
        CaptureDirection direction,
        string summary,
        string? hexPayload,
        CancellationToken ct)
    {
        var entry = new CaptureFrameEntry(
            TimestampUtc: DateTimeOffset.UtcNow,
            BrandId: MockDriverCatalog.BrandId,
            Direction: direction,
            Transport: _connectedTransport.ToString(),
            Summary: summary,
            HexPayload: hexPayload);

        return _channel.WriteMessageAsync(JsonRpcNotification.Create("capture.frame", entry), ct);
    }

    private static int ExtractCurrentMa(IReadOnlyDictionary<string, ParameterValue> values)
    {
        if (values.TryGetValue("output_current_ma", out var val) && val.NumberValue is double ma)
        {
            return (int)Math.Clamp(Math.Round(ma), 0, ushort.MaxValue);
        }

        return 0;
    }

    private static string BuildFrameHex(byte opcode, string modelId, int currentMa)
    {
        byte modelTag = 0;
        foreach (var ch in modelId)
        {
            modelTag ^= (byte)ch;
        }

        var hi = (byte)((currentMa >> 8) & 0xFF);
        var lo = (byte)(currentMa & 0xFF);
        byte checksum = (byte)(0xAA ^ 0x55 ^ opcode ^ modelTag ^ hi ^ lo);

        return $"AA 55 {opcode:X2} {modelTag:X2} {hi:X2} {lo:X2} {checksum:X2}";
    }

    private static string FormatTarget(TargetAddress? target)
    {
        if (target is null)
        {
            return "default";
        }

        var shortAddr = string.IsNullOrWhiteSpace(target.DaliShortAddress) ? "none" : target.DaliShortAddress.Trim();
        var channel = target.ChannelIndex?.ToString(CultureInfo.InvariantCulture) ?? "0";
        return $"{shortAddr}:{channel}";
    }

    private static string RequireStringParam(JsonElement? @params, string propertyName)
    {
        if (@params is not JsonElement root ||
            root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty(propertyName, out var prop) ||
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
            !root.TryGetProperty(propertyName, out var prop) ||
            prop.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var value = prop.GetString();
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static T RequireParam<T>(JsonElement? @params, string propertyName)
    {
        if (@params is not JsonElement root ||
            root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty(propertyName, out var prop) ||
            prop.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            throw new ArgumentException($"Missing required parameter '{propertyName}'.", propertyName);
        }

        var value = prop.Deserialize<T>(JsonRpcSerializer.Options);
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
            !root.TryGetProperty(propertyName, out var prop) ||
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
            !root.TryGetProperty(propertyName, out var prop) ||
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
            !root.TryGetProperty(propertyName, out var prop) ||
            prop.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return defaultValue;
        }

        return prop.Deserialize<TEnum>(JsonRpcSerializer.Options);
    }
}
