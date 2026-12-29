using System.IO;
using System.Text.Json;
using BlackLightProgrammer.Adapter.T4TP.Mapping;
using BlackLightProgrammer.Adapter.T4TP.Native;
using BlackLightProgrammer.Adapter.T4TP.OnPrem;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Rpc;
using BlackLightProgrammer.Core.Services;
using Xunit;

namespace BlackLightProgrammer.Adapter.T4TP.Tests;

public class T4tpNfcTests
{
    private sealed class NfcExceptionEcgIsOn : Exception;
    private sealed class NfcExceptionReadingFailure : Exception;
    private sealed class NfcExceptionWritingFailure : Exception;
    private sealed class NfcExceptionCrcError : Exception;

    private sealed class FakeNfcFeigInterface
    {
        public int Type { get; init; } = 2;
        public string ID { get; init; } = "7806266";
        public string IDhex { get; init; } = "00771D3A";
        public string FormattedID { get; init; } = "ID: 0x00771D3A";
        public string Name { get; init; } = "ID CPR30-USB";
        public string Version { get; init; } = "1.07";
        public string TypeString { get; init; } = "NFC";
    }

    private sealed class FakeT4tpNfcBridge : IT4tpHardwareBridge
    {
        public string ApiVersion => "fake-4.6.7";
        public int DiscoverCallCount { get; private set; }
        public List<DevicePortInfo> Ports { get; set; } =
        [
            new(
                PortId: "00771D3A",
                DisplayName: "ID CPR30-USB (00771D3A)",
                Kind: TransportKind.FeigNfc,
                VidPid: null,
                HardwareDescription: "NFC 1.07",
                SuggestedBrandId: "t4tp")
        ];

        public T4tpResolvedInterface? LastProbedInterface { get; private set; }
        public Exception? NextProbeException { get; set; }
        public T4tpDriverIdentity? NextProbeResult { get; set; } =
            new("6977770438323", string.Empty, "1.0", "1", "E0024D41B1CD3089");

        public IReadOnlyList<DevicePortInfo> DiscoverInterfaces()
        {
            DiscoverCallCount++;
            return Ports;
        }

        public Task<T4tpDriverIdentity> ReadDriverInfoAsync(T4tpResolvedInterface iface, CancellationToken ct = default)
        {
            LastProbedInterface = iface;
            if (NextProbeException is not null)
            {
                var ex = NextProbeException;
                NextProbeException = null;
                throw ex;
            }

            if (NextProbeResult is null)
            {
                throw new InvalidOperationException("No tag detected.");
            }

            return Task.FromResult(NextProbeResult);
        }

        public Task<T4tpDriverIdentity?> ProbeDriverPresenceAsync(T4tpResolvedInterface iface, CancellationToken ct = default)
        {
            LastProbedInterface = iface;
            if (NextProbeException is not null)
            {
                var ex = NextProbeException;
                NextProbeException = null;
                if (IT4tpHardwareBridge.IsNfcInterfaceFailure(ex))
                {
                    throw ex;
                }

                return Task.FromResult<T4tpDriverIdentity?>(null);
            }

            return Task.FromResult(NextProbeResult);
        }

        public Task<byte[]> ReadbackDriverAsync(T4tpResolvedInterface iface, CancellationToken ct = default)
        {
            LastProbedInterface = iface;
            return Task.FromResult(Array.Empty<byte>());
        }

        public Task<T4tpProgramResult> ProgramFileAsync(
            string osrtupPath,
            T4tpResolvedInterface iface,
            bool allowFamilyProgramming,
            Action<int, string>? onProgress = null,
            CancellationToken ct = default)
        {
            LastProbedInterface = iface;
            return Task.FromResult(new T4tpProgramResult(0, "Success (0)", Succeeded: true));
        }

        public void Dispose()
        {
        }
    }

    private static async Task<(List<JsonRpcResponse> Responses, List<CaptureFrameEntry> Captures)> RunServerRequestsWithCapturesAsync(
        FakeT4tpNfcBridge bridge,
        params JsonRpcRequest[] requests)
    {
        var inputLines = string.Concat(requests.Select(r =>
            JsonRpcLineChannel.ProtocolPrefix + JsonSerializer.Serialize(r, JsonRpcSerializer.Options) + "\n"));

        using var reader = new StringReader(inputLines);
        using var writer = new StringWriter();
        var channel = new JsonRpcLineChannel(reader, writer);

        await using var server = new T4tpAdapterServer(channel, (_, _) => bridge);
        await server.RunAsync();

        var responses = new List<JsonRpcResponse>();
        var captures = new List<CaptureFrameEntry>();
        var output = writer.ToString();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!line.StartsWith(JsonRpcLineChannel.ProtocolPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            var json = line[JsonRpcLineChannel.ProtocolPrefix.Length..];
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("id", out _))
            {
                if (doc.RootElement.TryGetProperty("method", out var methodProp) &&
                    string.Equals(methodProp.GetString(), "capture.frame", StringComparison.Ordinal) &&
                    doc.RootElement.TryGetProperty("params", out var paramsProp))
                {
                    var entry = paramsProp.Deserialize<CaptureFrameEntry>(JsonRpcSerializer.Options);
                    if (entry is not null)
                    {
                        captures.Add(entry);
                    }
                }

                continue;
            }

            var resp = JsonSerializer.Deserialize<JsonRpcResponse>(json, JsonRpcSerializer.Options);
            if (resp is not null)
            {
                responses.Add(resp);
            }
        }

        return (responses, captures);
    }

    private static async Task<List<JsonRpcResponse>> RunServerRequestsAsync(
        FakeT4tpNfcBridge bridge,
        params JsonRpcRequest[] requests)
    {
        var (responses, _) = await RunServerRequestsWithCapturesAsync(bridge, requests);
        return responses;
    }

    private static JsonElement ToElement(object value) =>
        JsonSerializer.SerializeToElement(value, JsonRpcSerializer.Options);

    [Theory]
    [InlineData("00771D3A", "7806266", "00771D3A")]
    [InlineData("0x46762629", "1182148137", "46762629")]
    [InlineData("771d3a", null, "771D3A")]
    [InlineData(null, "7806266", "00771D3A")]
    [InlineData("", "0x00abcdef", "00ABCDEF")]
    [InlineData(null, null, null)]
    public void FormatNfcReaderIdHex_PrefersHexAndConvertsDecimalFallback(
        string? idHex,
        string? rawId,
        string? expected)
    {
        Assert.Equal(expected, T4tpHardwareBridge.FormatNfcReaderIdHex(idHex, rawId));
    }

    [Fact]
    public void MapDiscoveredInterfaces_FeigNfcObject_UsesIDhexInsteadOfDecimalId()
    {
        var raw = new object[] { new FakeNfcFeigInterface() };

        var ports = T4tpHardwareBridge.MapDiscoveredInterfaces(raw);

        var port = Assert.Single(ports);
        Assert.Equal("00771D3A", port.PortId);
        Assert.Equal(TransportKind.FeigNfc, port.Kind);
        Assert.Equal("t4tp", port.SuggestedBrandId);
        Assert.Contains("00771D3A", port.DisplayName, StringComparison.Ordinal);
        Assert.DoesNotContain("7806266", port.PortId, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatReturnCodeForInterface_Nfc_ReturnsClearGuidance()
    {
        var rc200 = T4tpErrorCodes.FormatReturnCodeForInterface(200, T4tpInterfaceResolver.InterfaceTypeNfc);
        var rc300 = T4tpErrorCodes.FormatReturnCodeForInterface(300, T4tpInterfaceResolver.InterfaceTypeNfc);
        var rc301 = T4tpErrorCodes.FormatReturnCodeForInterface(301, T4tpInterfaceResolver.InterfaceTypeNfc);
        var rc308 = T4tpErrorCodes.FormatReturnCodeForInterface(308, T4tpInterfaceResolver.InterfaceTypeNfc);
        var rc314 = T4tpErrorCodes.FormatReturnCodeForInterface(314, T4tpInterfaceResolver.InterfaceTypeNfc);
        var rc318 = T4tpErrorCodes.FormatReturnCodeForInterface(318, T4tpInterfaceResolver.InterfaceTypeNfc);
        var rc500 = T4tpErrorCodes.FormatReturnCodeForInterface(500, T4tpInterfaceResolver.InterfaceTypeNfc);

        Assert.Contains("FEIG NFC reader not found", rc200, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("antenna", rc300, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("one driver", rc301, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("steady", rc308, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("220V", rc314, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("password", rc318, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("antenna", rc500, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FormatHardwareException_Nfc_MapsExceptions()
    {
        Assert.Contains("220V", T4tpErrorCodes.FormatHardwareException(new NfcExceptionEcgIsOn(), T4tpInterfaceResolver.InterfaceTypeNfc), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("steady", T4tpErrorCodes.FormatHardwareException(new NfcExceptionReadingFailure(), T4tpInterfaceResolver.InterfaceTypeNfc), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("steady", T4tpErrorCodes.FormatHardwareException(new NfcExceptionWritingFailure(), T4tpInterfaceResolver.InterfaceTypeNfc), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("steady", T4tpErrorCodes.FormatHardwareException(new NfcExceptionCrcError(), T4tpInterfaceResolver.InterfaceTypeNfc), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task T4tpAdapterServer_SyntheticFeigPort_ResolvesCachesUsesNfcTimingAndInvalidatesOnReaderError()
    {
        var bridge = new FakeT4tpNfcBridge();
        var responses = await RunServerRequestsAsync(
            bridge,
            new JsonRpcRequest("2.0", "1", "adapter.connect", ToElement(new { portId = "FEIG-USB-0", transportKind = TransportKind.FeigNfc })),
            new JsonRpcRequest("2.0", "2", "adapter.probeDriverPresence", ToElement(new { })),
            new JsonRpcRequest("2.0", "3", "adapter.probeDriverPresence", ToElement(new { })));

        Assert.Equal(3, responses.Count);
        Assert.NotNull(bridge.LastProbedInterface);
        Assert.Equal(T4tpInterfaceResolver.InterfaceTypeNfc, bridge.LastProbedInterface!.InterfaceTypeValue);
        Assert.Equal("00771D3A", bridge.LastProbedInterface.InterfaceName);
        Assert.Equal(1, bridge.DiscoverCallCount); // Cached after first resolution.

        var probe = responses[1].Result!.Value.Deserialize<DriverPresenceProbeResult>(JsonRpcSerializer.Options)!;
        Assert.True(probe.IsPresent);
        Assert.Equal("AM15161", probe.ModelId);
        Assert.Equal(200, probe.RecommendedPollDelayMs);
        Assert.Equal(2, probe.RecommendedAttachDebounceCount);
        Assert.Equal(2, probe.RecommendedRemoveDebounceCount);

        // Reader disconnected (200) invalidates cached FEIG interface id.
        bridge.NextProbeException = new InvalidOperationException(
            T4tpErrorCodes.FormatReturnCodeForInterface(200, T4tpInterfaceResolver.InterfaceTypeNfc));
        var errorResponses = await RunServerRequestsAsync(
            bridge,
            new JsonRpcRequest("2.0", "1", "adapter.connect", ToElement(new { portId = "FEIG-USB-0", transportKind = TransportKind.FeigNfc })),
            new JsonRpcRequest("2.0", "2", "adapter.probeDriverPresence", ToElement(new { })),
            new JsonRpcRequest("2.0", "3", "adapter.probeDriverPresence", ToElement(new { })));

        Assert.Equal(3, bridge.DiscoverCallCount); // Initial + re-resolved after error.
        var errProbe = errorResponses[1].Result!.Value.Deserialize<DriverPresenceProbeResult>(JsonRpcSerializer.Options)!;
        Assert.False(errProbe.IsPresent);
        Assert.Contains("FEIG NFC reader not found", errProbe.DiagnosticDetail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task T4tpAdapterServer_FeigNfc_UnrecognizedTagReturnsFalseAndRejectsProgrammerMemory()
    {
        var bridge = new FakeT4tpNfcBridge
        {
            NextProbeResult = new T4tpDriverIdentity(string.Empty, string.Empty, string.Empty, string.Empty, "E002000011223344")
        };

        var responses = await RunServerRequestsAsync(
            bridge,
            new JsonRpcRequest("2.0", "1", "adapter.connect", ToElement(new { portId = "FEIG-USB-0", transportKind = TransportKind.FeigNfc })),
            new JsonRpcRequest("2.0", "2", "adapter.probeDriverPresence", ToElement(new { })),
            new JsonRpcRequest("2.0", "3", "adapter.readProgrammer", ToElement(new { })),
            new JsonRpcRequest("2.0", "4", "adapter.writeProgrammer", ToElement(new { snapshot = new DriverSnapshot("t4tp", "AM15161", null, new Dictionary<string, ParameterValue>(), false) })));

        var probe = responses[1].Result!.Value.Deserialize<DriverPresenceProbeResult>(JsonRpcSerializer.Options)!;
        Assert.False(probe.IsPresent);

        // Non-T4TP ISO15693 tag (e.g. Inventronics MultiProg EUM-240S105BG) whose raw EEPROM bytes
        // decode to a non-empty GTIN not present in the T4TP catalog must also return IsPresent=false
        // so the multi-brand NFC router hands off to multiprog instead of looping on T4TP.
        bridge.NextProbeResult = new T4tpDriverIdentity("9999999999999", string.Empty, "0.0", "0", "E002516735DC4E7C");
        var unknownGtinResponses = await RunServerRequestsAsync(
            bridge,
            new JsonRpcRequest("2.0", "1", "adapter.connect", ToElement(new { portId = "FEIG-USB-0", transportKind = TransportKind.FeigNfc })),
            new JsonRpcRequest("2.0", "2", "adapter.probeDriverPresence", ToElement(new { })));
        var unknownGtinProbe = unknownGtinResponses[1].Result!.Value.Deserialize<DriverPresenceProbeResult>(JsonRpcSerializer.Options)!;
        Assert.False(unknownGtinProbe.IsPresent);
        Assert.Null(unknownGtinProbe.ModelId);

        Assert.NotNull(responses[2].Error);
        Assert.Contains("offline programmer memory", responses[2].Error!.Message, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(responses[3].Error);
        Assert.Contains("offline programmer memory", responses[3].Error!.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task T4tpAdapterServer_FeigNfc_LogsDeduplicatedProbeSummaryAndReadDriverError()
    {
        var bridge = new FakeT4tpNfcBridge
        {
            NextProbeResult = new T4tpDriverIdentity("9999999999999", string.Empty, "0.0", "0", "E002516735DC4E7C")
        };

        var (responses, captures) = await RunServerRequestsWithCapturesAsync(
            bridge,
            new JsonRpcRequest("2.0", "1", "adapter.connect", ToElement(new { portId = "FEIG-USB-0", transportKind = TransportKind.FeigNfc })),
            new JsonRpcRequest("2.0", "2", "adapter.probeDriverPresence", ToElement(new { })),
            new JsonRpcRequest("2.0", "3", "adapter.probeDriverPresence", ToElement(new { })),
            new JsonRpcRequest("2.0", "4", "adapter.readDriver", ToElement(new { })));

        var probe1 = responses[1].Result!.Value.Deserialize<DriverPresenceProbeResult>(JsonRpcSerializer.Options)!;
        var probe2 = responses[2].Result!.Value.Deserialize<DriverPresenceProbeResult>(JsonRpcSerializer.Options)!;
        Assert.False(probe1.IsPresent);
        Assert.False(probe2.IsPresent);

        // Two identical unknown-GTIN probes emit exactly one deduplicated diagnostic line.
        var probeLogs = captures.Where(c => c.Summary.Contains("NFC probe saw tag:", StringComparison.Ordinal)).ToList();
        Assert.Single(probeLogs);
        Assert.Contains("9999999999999", probeLogs[0].Summary, StringComparison.Ordinal);
        Assert.Contains("resolvedModel=none", probeLogs[0].Summary, StringComparison.Ordinal);

        // ReadDriver failure (empty rawBytes from FakeT4tpNfcBridge) emits an Error capture frame.
        Assert.NotNull(responses[3].Error);
        Assert.Contains(captures, c =>
            c.Direction == CaptureDirection.Error &&
            c.Summary.Contains("ReadDriver failed:", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildSchema_Am15161_LoadsNfcDriverCleanly()
    {
        var paths = T4tpPayloadLocator.Resolve();
        var entries = T4tpCatalogStore.LoadAll(paths.DatabasePath, paths.FeaDir);
        var am15161 = Assert.Single(entries, e => string.Equals(e.ModelId, "AM15161", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("6977770438323", am15161.Gtin);
        Assert.Contains(TransportKind.FeigNfc, am15161.SupportedTransports);

        var parsed = T4tpFeaSchemaMapper.BuildSchema(am15161, Path.Combine(paths.FeaDir, am15161.FeaFileName));
        Assert.Equal("AM15161", parsed.Schema.ModelId);
        Assert.Contains(parsed.Schema.Parameters, p => p.Key == "cur.0");

        var opsTi = Assert.Single(parsed.Schema.Parameters, p => p.Key == "ops.ti");
        Assert.Null(opsTi.Step);

        var values = parsed.Schema.Parameters.ToDictionary(p => p.Key, p => p.DefaultValue);
        values["ops.ti"] = ParameterValue.FromNumber(0.0007);

        var defaultSnapshot = new DriverSnapshot(
            BrandId: "t4tp",
            ModelId: parsed.Schema.ModelId,
            ReportedHardwareModelId: null,
            Values: values,
            IsFromLiveRead: false);
        var preflight = new WriteSafetyCoordinator().BuildPreflight(parsed.Schema, defaultSnapshot, liveReadBaseline: null);
        Assert.True(preflight.IsValid, string.Join("; ", preflight.ValidationIssues.Select(i => i.Message)));
    }
}
