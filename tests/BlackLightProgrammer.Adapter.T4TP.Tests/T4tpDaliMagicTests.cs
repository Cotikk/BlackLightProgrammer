using System.IO;
using System.Reflection;
using System.Text.Json;
using BlackLightProgrammer.Adapter.T4TP.Mapping;
using BlackLightProgrammer.Adapter.T4TP.Native;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Rpc;
using BlackLightProgrammer.Core.Services;
using Xunit;

namespace BlackLightProgrammer.Adapter.T4TP.Tests;

public class T4tpDaliMagicTests
{
    private sealed class FakeMagicNotFoundException : Exception;
    private sealed class FakeMagicDisconnectedException : Exception;
    private sealed class FakeMagicDaliLineFailure : Exception;
    private sealed class FakeMagicDaliTimeout : Exception;

    private sealed class FakeT4tpBridge : IT4tpHardwareBridge
    {
        public string ApiVersion => "fake-4.6.7";
        public int DiscoverCallCount { get; private set; }
        public List<DevicePortInfo> Ports { get; set; } =
        [
            new(
                PortId: "0049170419121B34",
                DisplayName: "DALI magic (0049170419121B34)",
                Kind: TransportKind.DaliBus,
                VidPid: PortClassificationHelper.OsramDaliMagicVidPid,
                HardwareDescription: "DALI 2.1",
                SuggestedBrandId: "t4tp")
        ];

        public T4tpResolvedInterface? LastProbedInterface { get; private set; }
        public Exception? NextProbeException { get; set; }
        public T4tpDriverIdentity? NextProbeResult { get; set; } =
            new("4052899620353", "AM38509", "2", "2", "1234567890");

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

            return Task.FromResult(NextProbeResult ?? new T4tpDriverIdentity(string.Empty, string.Empty, string.Empty, string.Empty, string.Empty));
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

    private static async Task<List<JsonRpcResponse>> RunServerRequestsAsync(
        FakeT4tpBridge bridge,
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
                continue;
            }

            var resp = JsonSerializer.Deserialize<JsonRpcResponse>(json, JsonRpcSerializer.Options);
            if (resp is not null)
            {
                responses.Add(resp);
            }
        }

        return responses;
    }

    private static JsonElement ToElement(object value) =>
        JsonSerializer.SerializeToElement(value, JsonRpcSerializer.Options);

    [Fact]
    public void FormatReturnCodeForInterface_Dali_Includes220VAndDaGuidance()
    {
        var rc200 = T4tpErrorCodes.FormatReturnCodeForInterface(200, T4tpInterfaceResolver.InterfaceTypeDali);
        var rc206 = T4tpErrorCodes.FormatReturnCodeForInterface(206, T4tpInterfaceResolver.InterfaceTypeDali);
        var rc300 = T4tpErrorCodes.FormatReturnCodeForInterface(300, T4tpInterfaceResolver.InterfaceTypeDali);
        var rc308 = T4tpErrorCodes.FormatReturnCodeForInterface(308, T4tpInterfaceResolver.InterfaceTypeDali);
        var rc309 = T4tpErrorCodes.FormatReturnCodeForInterface(309, T4tpInterfaceResolver.InterfaceTypeDali);
        var rc500 = T4tpErrorCodes.FormatReturnCodeForInterface(500, T4tpInterfaceResolver.InterfaceTypeDali);

        Assert.Contains("DALI magic", rc200, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("DA+/DA-", rc206, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("220V", rc300, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("DA+/DA-", rc300, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("220V", rc308, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("DA+/DA-", rc309, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("220V", rc500, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("DA+/DA-", rc500, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FormatHardwareException_Dali_MapsMagicExceptions()
    {
        Assert.Contains("OSRAM DALI magic", T4tpErrorCodes.FormatHardwareException(new FakeMagicNotFoundException(), T4tpInterfaceResolver.InterfaceTypeDali));
        Assert.Contains("disconnected", T4tpErrorCodes.FormatHardwareException(new FakeMagicDisconnectedException(), T4tpInterfaceResolver.InterfaceTypeDali), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("220V", T4tpErrorCodes.FormatHardwareException(new FakeMagicDaliLineFailure(), T4tpInterfaceResolver.InterfaceTypeDali), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("220V", T4tpErrorCodes.FormatHardwareException(new FakeMagicDaliTimeout(), T4tpInterfaceResolver.InterfaceTypeDali), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task T4tpAdapterServer_SyntheticDaliPort_ResolvesRealIdAndSetsDaliAutoModeTiming()
    {
        var bridge = new FakeT4tpBridge();
        var responses = await RunServerRequestsAsync(
            bridge,
            new JsonRpcRequest("2.0", "1", "adapter.connect", ToElement(new { portId = "DALI-USB-0", transportKind = TransportKind.DaliBus })),
            new JsonRpcRequest("2.0", "2", "adapter.probeDriverPresence", ToElement(new { })));

        Assert.Equal(2, responses.Count);
        Assert.Null(responses[0].Error);
        Assert.Null(responses[1].Error);

        Assert.Equal(1, bridge.DiscoverCallCount);
        Assert.NotNull(bridge.LastProbedInterface);
        Assert.Equal(T4tpInterfaceResolver.InterfaceTypeDali, bridge.LastProbedInterface!.InterfaceTypeValue);
        Assert.Equal("0049170419121B34", bridge.LastProbedInterface.InterfaceName);

        var probeResult = responses[1].Result!.Value.Deserialize<DriverPresenceProbeResult>(JsonRpcSerializer.Options)!;
        Assert.True(probeResult.IsPresent);
        Assert.Equal("AM38509", probeResult.ModelId);
        Assert.Equal(400, probeResult.RecommendedPollDelayMs);
        Assert.Equal(2, probeResult.RecommendedAttachDebounceCount);
        Assert.Equal(2, probeResult.RecommendedRemoveDebounceCount);
    }

    [Fact]
    public async Task T4tpAdapterServer_DaliBus_RejectsOfflineProgrammerMemoryOperations()
    {
        var bridge = new FakeT4tpBridge();
        var responses = await RunServerRequestsAsync(
            bridge,
            new JsonRpcRequest("2.0", "1", "adapter.connect", ToElement(new { portId = "DALI-USB-0", transportKind = TransportKind.DaliBus })),
            new JsonRpcRequest("2.0", "2", "adapter.readProgrammer", ToElement(new { })),
            new JsonRpcRequest("2.0", "3", "adapter.writeProgrammer", ToElement(new { })));

        Assert.Equal(3, responses.Count);
        Assert.Null(responses[0].Error);
        Assert.NotNull(responses[1].Error);
        Assert.Contains("offline programmer memory", responses[1].Error!.Message, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(responses[2].Error);
        Assert.Contains("offline programmer memory", responses[2].Error!.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task T4tpAdapterServer_DaliInterfaceError_InvalidatesCachedIdAndRediscovers()
    {
        var bridge = new FakeT4tpBridge
        {
            NextProbeException = new InvalidOperationException(">>> Specified PI not found (200)")
        };

        var responses = await RunServerRequestsAsync(
            bridge,
            new JsonRpcRequest("2.0", "1", "adapter.connect", ToElement(new { portId = "DALI-USB-0", transportKind = TransportKind.DaliBus })),
            new JsonRpcRequest("2.0", "2", "adapter.probeDriverPresence", ToElement(new { })),
            new JsonRpcRequest("2.0", "3", "adapter.probeDriverPresence", ToElement(new { })));

        Assert.Equal(3, responses.Count);
        Assert.Equal(2, bridge.DiscoverCallCount);

        var firstProbe = responses[1].Result!.Value.Deserialize<DriverPresenceProbeResult>(JsonRpcSerializer.Options)!;
        Assert.False(firstProbe.IsPresent);
        Assert.Equal(400, firstProbe.RecommendedPollDelayMs);

        var secondProbe = responses[2].Result!.Value.Deserialize<DriverPresenceProbeResult>(JsonRpcSerializer.Options)!;
        Assert.True(secondProbe.IsPresent);
        Assert.Equal(400, secondProbe.RecommendedPollDelayMs);
    }

    [Fact]
    public void BuildSchema_Am38509_ResolvesSharedEnumRefTables()
    {
        var paths = T4tpPayloadLocator.Resolve();
        var catalog = T4tpCatalogStore.LoadAll(paths.DatabasePath, paths.FeaDir);
        var entry = catalog.FirstOrDefault(e => string.Equals(e.ModelId, "AM38509", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(entry);

        var feaPath = Path.Combine(paths.FeaDir, Path.GetFileNameWithoutExtension(entry!.XmlRef) + ".fea");
        var parsed = T4tpFeaSchemaMapper.BuildSchema(entry, feaPath);

        var fadeRate = Assert.Single(parsed.Schema.Parameters, p => p.Key == "da.fr");
        Assert.Equal(ParameterKind.Enum, fadeRate.Kind);
        Assert.Equal("44.7", fadeRate.DefaultValue.StringValue);
        Assert.NotNull(fadeRate.EnumOptions);
        Assert.Equal(15, fadeRate.EnumOptions!.Count);
        Assert.Contains("358", fadeRate.EnumOptions);
        Assert.Contains("2.8", fadeRate.EnumOptions);

        var extFade = Assert.Single(parsed.Schema.Parameters, p => p.Key == "da.ef");
        Assert.Equal(ParameterKind.Enum, extFade.Kind);
        Assert.Equal("0", extFade.DefaultValue.StringValue);

        var daliAddr = Assert.Single(parsed.Schema.Parameters, p => p.Key == "dadr.adr");
        Assert.Equal(ParameterKind.Enum, daliAddr.Kind);
        Assert.Equal("Keep", daliAddr.DefaultValue.StringValue);
        Assert.NotNull(daliAddr.EnumOptions);
        Assert.Contains("Unassign", daliAddr.EnumOptions!);
        Assert.Contains("0", daliAddr.EnumOptions!);
        Assert.Contains("63", daliAddr.EnumOptions!);
    }

    private sealed class FakeProgrammingInterfaceItem
    {
        public int Type { get; init; }
        public string? ID { get; init; }
        public string? FormattedID { get; init; }
        public string? Name { get; init; }
        public string? Version { get; init; }
        public string? TypeString { get; init; }
    }

    [Fact]
    public void MapDiscoveredInterfaces_MapsRealProgrammingInterfaceBaseShape_AndIgnoresStrings()
    {
        var items = new object[]
        {
            new FakeProgrammingInterfaceItem
            {
                Type = 1,
                ID = "0049170419121B34",
                FormattedID = "0049170419121B34",
                Name = "DALI magic",
                Version = "2.6",
                TypeString = "DALI"
            },
            new FakeProgrammingInterfaceItem
            {
                Type = 2,
                ID = "1FE27FEC",
                Name = "FEIG Reader",
                Version = "1.0",
                TypeString = "NFC"
            }
        };

        var mapped = T4tpHardwareBridge.MapDiscoveredInterfaces(items);
        Assert.Equal(2, mapped.Count);

        var dali = Assert.Single(mapped, p => p.Kind == TransportKind.DaliBus);
        Assert.Equal("0049170419121B34", dali.PortId);
        Assert.Equal(PortClassificationHelper.OsramDaliMagicVidPid, dali.VidPid);
        Assert.Equal("t4tp", dali.SuggestedBrandId);

        var nfc = Assert.Single(mapped, p => p.Kind == TransportKind.FeigNfc);
        Assert.Equal("1FE27FEC", nfc.PortId);

        // Passing List<string> (what ProgrammingAPI.GetInterfaceList() actually returns) yields empty without throwing.
        var fromStrings = T4tpHardwareBridge.MapDiscoveredInterfaces(new List<string> { "DALI magic 0049170419121B34" });
        Assert.Empty(fromStrings);
    }

    [Fact]
    public void T4tpHardwareBridge_DiscoverInterfaces_ResolvesCommonHwInterfacesScan()
    {
        var paths = T4tpPayloadLocator.Resolve();
        var logs = new List<string>();
        using var bridge = new T4tpHardwareBridge(paths, msg => logs.Add(msg));

        var commonHwAsm = bridge.LoadContext.LoadFromAssemblyName(new AssemblyName("CommonHw"));
        var scannerType = commonHwAsm.GetType("T4Tproduction.CommonHw.InterfacesScan", throwOnError: true)!;
        var commonAsm = bridge.LoadContext.LoadFromAssemblyName(new AssemblyName("Common"));
        var scanTypeEnum = commonAsm.GetType("T4Tproduction.Common.InterfaceScanType", throwOnError: true)!;

        Assert.NotNull(scannerType.GetMethod("scanEverything", BindingFlags.Public | BindingFlags.Static, [scanTypeEnum]));
        Assert.NotNull(scannerType.GetMethod("ScanDaliMagic", BindingFlags.Public | BindingFlags.Static, Type.EmptyTypes));

        var discovered = bridge.DiscoverInterfaces();
        Assert.NotNull(discovered);
        Assert.Empty(logs);
    }
}
