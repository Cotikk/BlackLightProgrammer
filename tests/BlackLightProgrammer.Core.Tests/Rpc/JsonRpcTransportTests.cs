using System.Text.Json;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Rpc;
using Xunit;

namespace BlackLightProgrammer.Core.Tests.Rpc;

public class JsonRpcTransportTests
{
    [Fact]
    public void RoundTrip_DriverSchemaWithCurvesAndDali_PreservesAllFields()
    {
        var curvePoints = new List<CurvePoint>
        {
            new(0.0, 10.0),
            new(5.0, 50.0),
            new(10.0, 100.0)
        };

        var schema = new DriverSchema(
            BrandId: "sosen",
            ModelId: "SS-150VA-DALI",
            ModelName: "Sosen 150W DALI-2",
            SupportedTransports: new[] { TransportKind.SerialCom, TransportKind.FeigNfc, TransportKind.DaliBus },
            Parameters: new[]
            {
                new ParameterDescriptor(
                    Key: "output_current_ma",
                    Label: "Output Current",
                    Group: "Output",
                    Kind: ParameterKind.Numeric,
                    Unit: "mA",
                    Min: 300,
                    Max: 1400,
                    Step: 10,
                    EnumOptions: null,
                    ReadOnly: false,
                    DefaultValue: ParameterValue.FromNumber(1050)),
                new ParameterDescriptor(
                    Key: "dimming_mode",
                    Label: "Dimming Mode",
                    Group: "Dimming",
                    Kind: ParameterKind.Enum,
                    Unit: null,
                    Min: null,
                    Max: null,
                    Step: null,
                    EnumOptions: new[] { "DALI-2", "0-10V", "Timer" },
                    ReadOnly: false,
                    DefaultValue: ParameterValue.FromEnum("DALI-2")),
                new ParameterDescriptor(
                    Key: "clo_enabled",
                    Label: "Constant Lumen Output",
                    Group: "CLO",
                    Kind: ParameterKind.Boolean,
                    Unit: null,
                    Min: null,
                    Max: null,
                    Step: null,
                    EnumOptions: null,
                    ReadOnly: false,
                    DefaultValue: ParameterValue.FromBool(true)),
                new ParameterDescriptor(
                    Key: "dimming_curve",
                    Label: "Dimming Curve",
                    Group: "Dimming",
                    Kind: ParameterKind.Curve,
                    Unit: "%",
                    Min: 0,
                    Max: 100,
                    Step: 1,
                    EnumOptions: null,
                    ReadOnly: false,
                    DefaultValue: ParameterValue.FromCurve(curvePoints))
            });

        var json = JsonSerializer.Serialize(schema, JsonRpcSerializer.Options);
        var roundTripped = JsonSerializer.Deserialize<DriverSchema>(json, JsonRpcSerializer.Options);

        Assert.NotNull(roundTripped);
        Assert.Equal("sosen", roundTripped.BrandId);
        Assert.Equal("SS-150VA-DALI", roundTripped.ModelId);
        Assert.Equal("Sosen 150W DALI-2", roundTripped.ModelName);
        Assert.Equal(
            new[] { TransportKind.SerialCom, TransportKind.FeigNfc, TransportKind.DaliBus },
            roundTripped.SupportedTransports);

        Assert.Equal(4, roundTripped.Parameters.Count);

        var numericParam = roundTripped.Parameters[0];
        Assert.Equal("output_current_ma", numericParam.Key);
        Assert.Equal(ParameterKind.Numeric, numericParam.Kind);
        Assert.Equal("mA", numericParam.Unit);
        Assert.Equal(300, numericParam.Min);
        Assert.Equal(1400, numericParam.Max);
        Assert.Equal(10, numericParam.Step);
        Assert.Equal(1050, numericParam.DefaultValue.NumberValue);

        var enumParam = roundTripped.Parameters[1];
        Assert.Equal(ParameterKind.Enum, enumParam.Kind);
        Assert.Equal(new[] { "DALI-2", "0-10V", "Timer" }, enumParam.EnumOptions);
        Assert.Equal("DALI-2", enumParam.DefaultValue.StringValue);

        var boolParam = roundTripped.Parameters[2];
        Assert.Equal(ParameterKind.Boolean, boolParam.Kind);
        Assert.True(boolParam.DefaultValue.BoolValue);

        var curveParam = roundTripped.Parameters[3];
        Assert.Equal(ParameterKind.Curve, curveParam.Kind);
        Assert.NotNull(curveParam.DefaultValue.CurvePoints);
        Assert.Equal(3, curveParam.DefaultValue.CurvePoints.Count);
        Assert.Equal(curvePoints, curveParam.DefaultValue.CurvePoints);
        Assert.True(schema.Parameters[3].DefaultValue.ValueEquals(curveParam.DefaultValue));
        Assert.Equal(schema.Parameters[3].DefaultValue, curveParam.DefaultValue);
    }

    [Fact]
    public async Task WriteAndReadMessage_UsesProtocolPrefix()
    {
        var writer = new StringWriter();
        var writeChannel = new JsonRpcLineChannel(TextReader.Null, writer);

        var request = JsonRpcRequest.Create("42", "adapter.getModelSchema", new { modelId = "SS-150" });
        await writeChannel.WriteMessageAsync(request, CancellationToken.None);

        var rawOutput = writer.ToString();
        Assert.StartsWith(JsonRpcLineChannel.ProtocolPrefix, rawOutput, StringComparison.Ordinal);

        var readChannel = new JsonRpcLineChannel(new StringReader(rawOutput), TextWriter.Null);
        using var doc = await readChannel.ReadNextMessageAsync(onStrayStdoutLine: null, CancellationToken.None);

        Assert.NotNull(doc);
        var parsed = doc.Deserialize<JsonRpcRequest>(JsonRpcSerializer.Options);
        Assert.NotNull(parsed);
        Assert.Equal("2.0", parsed.Jsonrpc);
        Assert.Equal("42", parsed.Id);
        Assert.Equal("adapter.getModelSchema", parsed.Method);
        Assert.True(parsed.Params.HasValue);
        Assert.Equal("SS-150", parsed.Params.Value.GetProperty("modelId").GetString());
    }

    [Fact]
    public async Task StrayNativeStdoutLines_DoNotBreakRpcParsing()
    {
        const string input =
            "DEBUG: sqlite3mc init ok\n" +
            "[Programmer3] port opened\n" +
            "BLP-RPC:{\"jsonrpc\":\"2.0\",\"id\":\"7\",\"result\":{\"ok\":true}}\n";

        var strayLines = new List<string>();
        var channel = new JsonRpcLineChannel(new StringReader(input), TextWriter.Null);

        using var doc = await channel.ReadNextMessageAsync(line => strayLines.Add(line), CancellationToken.None);

        Assert.Equal(2, strayLines.Count);
        Assert.Equal("DEBUG: sqlite3mc init ok", strayLines[0]);
        Assert.Equal("[Programmer3] port opened", strayLines[1]);

        Assert.NotNull(doc);
        var response = doc.Deserialize<JsonRpcResponse>(JsonRpcSerializer.Options);
        Assert.NotNull(response);
        Assert.Equal("7", response.Id);
        Assert.Null(response.Error);
        Assert.True(response.Result.HasValue);
        Assert.True(response.Result.Value.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task MalformedPrefixedJson_ThrowsJsonRpcProtocolException()
    {
        const string input = "BLP-RPC:{broken\n";
        var channel = new JsonRpcLineChannel(new StringReader(input), TextWriter.Null);

        await Assert.ThrowsAsync<JsonRpcProtocolException>(
            () => channel.ReadNextMessageAsync(onStrayStdoutLine: null, CancellationToken.None));
    }
}
