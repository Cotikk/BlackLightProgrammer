using System.IO;
using System.Text;
using BlackLightProgrammer.Adapter.MultiProg.Mapping;
using BlackLightProgrammer.Adapter.MultiProg.Protocol;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Services;
using Xunit;

namespace BlackLightProgrammer.Adapter.MultiProg.Tests;

public class MultiProgProtocolAndIniTests
{
    [Fact]
    public void BuildFrame_And_TryParseFrame_RoundTripsAndRejectsCorruption()
    {
        var readMarkerFrame = MultiProgSerialProtocol.BuildReadFrame(
            MultiProgSerialProtocol.CmdReadLow,
            MultiProgSerialProtocol.RegChipMarker,
            1);

        Assert.Equal([0x3A, 0x35, 0x10, 0x01, 0x01, 0x47, 0x0D, 0x0A], readMarkerFrame);

        var rxValid = new byte[] { 0x3A, 0x36, 0x10, 0x01, 0xB9, 0x00, 0x0D, 0x0A };
        rxValid[^3] = MultiProgSerialProtocol.ComputeChecksum(rxValid.AsSpan(1, 4));

        var ok = MultiProgSerialProtocol.TryParseFrame(rxValid, 0x35, 0x10, out var parsed, out var error);
        Assert.True(ok, error);
        Assert.NotNull(parsed);
        Assert.Equal([0xB9], parsed!.Payload);

        var rxBadChecksum = (byte[])rxValid.Clone();
        rxBadChecksum[^3] ^= 0xFF;
        Assert.False(MultiProgSerialProtocol.TryParseFrame(rxBadChecksum, 0x35, 0x10, out _, out _));

        var rxWrongAddr = (byte[])rxValid.Clone();
        rxWrongAddr[2] = 0x11;
        rxWrongAddr[^3] = MultiProgSerialProtocol.ComputeChecksum(rxWrongAddr.AsSpan(1, 4));
        Assert.False(MultiProgSerialProtocol.TryParseFrame(rxWrongAddr, 0x35, 0x10, out _, out _));
    }

    [Fact]
    public async Task SerialProtocol_SimulatedEumDriver_ReadWriteAndReadbackVerifyPass()
    {
        var paths = MultiProgPayloadLocator.Resolve();
        var catalog = MultiProgCatalogStore.LoadFromFile(paths.CatalogJsonPath);
        var codec = new MultiProgRegisterCodec(catalog.IntTempTable);
        var model = catalog.ByModelId["EUM-075S105D(G/T/B/F/E)"];
        var schema = MultiProgSchemaBuilder.BuildSchema(model);

        var fake = new FakeEumSerialTransport("COM7", model, codec, initialCurrentPct: 67);
        var protocol = new MultiProgSerialProtocol(catalog);
        var logs = new List<(CaptureDirection Dir, string Summary)>();

        var readSnapshot = await protocol.ReadDriverAsync(
            fake,
            hintModelId: null,
            (dir, _, summary, _) => logs.Add((dir, summary)));

        Assert.Equal(model.ModelId, readSnapshot.ModelId);
        Assert.True(readSnapshot.IsFromLiveRead);
        Assert.Equal(704, readSnapshot.Values[MultiProgSchemaBuilder.KeyOutputCurrentMa].NumberValue);
        Assert.Contains(logs, l => l.Dir == CaptureDirection.Tx);
        Assert.Contains(logs, l => l.Dir == CaptureDirection.Rx);

        var updatedValues = new Dictionary<string, ParameterValue>(readSnapshot.Values, StringComparer.OrdinalIgnoreCase)
        {
            [MultiProgSchemaBuilder.KeyOutputCurrentMa] = ParameterValue.FromNumber(852)
        };
        var writeSnapshot = readSnapshot with { Values = updatedValues };

        await protocol.WriteDriverAsync(
            fake,
            model,
            schema,
            writeSnapshot,
            (dir, _, summary, _) => logs.Add((dir, summary)));

        Assert.True(fake.Unlocked);
        Assert.True(fake.WriteMarked);
        Assert.Equal(81, fake.Registers[MultiProgSerialProtocol.RegOutputCurrentPct][0]);

        var readbackSnapshot = await protocol.ReadDriverAsync(
            fake,
            model.ModelId,
            logFrame: null);

        var coordinator = new WriteSafetyCoordinator();
        var comparison = coordinator.CompareReadback(schema, writeSnapshot, readbackSnapshot);
        Assert.Empty(comparison.Mismatches);
        Assert.Single(comparison.QuantizedAdjustments);
        Assert.Equal(850, readbackSnapshot.Values[MultiProgSchemaBuilder.KeyOutputCurrentMa].NumberValue);
    }

    [Fact]
    public async Task SerialProtocol_PrgMul2HalfDuplexEcho_ReadWriteAndReadbackVerifyPass()
    {
        var paths = MultiProgPayloadLocator.Resolve();
        var catalog = MultiProgCatalogStore.LoadFromFile(paths.CatalogJsonPath);
        var codec = new MultiProgRegisterCodec(catalog.IntTempTable);
        var model = catalog.ByModelId["EUM-075S105D(G/T/B/F/E)"];
        var schema = MultiProgSchemaBuilder.BuildSchema(model);

        var fake = new FakeEumSerialTransport("COM5", model, codec, initialCurrentPct: 67, simulateHalfDuplexEcho: true);
        var protocol = new MultiProgSerialProtocol(catalog);
        var logs = new List<(CaptureDirection Dir, string Summary)>();

        var readSnapshot = await protocol.ReadDriverAsync(
            fake,
            hintModelId: null,
            (dir, _, summary, _) => logs.Add((dir, summary)));

        Assert.Equal(model.ModelId, readSnapshot.ModelId);
        Assert.True(readSnapshot.IsFromLiveRead);
        Assert.Equal(704, readSnapshot.Values[MultiProgSchemaBuilder.KeyOutputCurrentMa].NumberValue);
        Assert.Contains(logs, l => l.Dir == CaptureDirection.Info && l.Summary.Contains("echo skipped", StringComparison.OrdinalIgnoreCase));

        var updatedValues = new Dictionary<string, ParameterValue>(readSnapshot.Values, StringComparer.OrdinalIgnoreCase)
        {
            [MultiProgSchemaBuilder.KeyOutputCurrentMa] = ParameterValue.FromNumber(852)
        };
        var writeSnapshot = readSnapshot with { Values = updatedValues };

        await protocol.WriteDriverAsync(
            fake,
            model,
            schema,
            writeSnapshot,
            (dir, _, summary, _) => logs.Add((dir, summary)));

        Assert.True(fake.Unlocked);
        Assert.True(fake.WriteMarked);
        Assert.Equal(81, fake.Registers[MultiProgSerialProtocol.RegOutputCurrentPct][0]);

        var readbackSnapshot = await protocol.ReadDriverAsync(
            fake,
            model.ModelId,
            logFrame: null);

        var coordinator = new WriteSafetyCoordinator();
        var comparison = coordinator.CompareReadback(schema, writeSnapshot, readbackSnapshot);
        Assert.Empty(comparison.Mismatches);
        Assert.Single(comparison.QuantizedAdjustments);
        Assert.Equal(850, readbackSnapshot.Values[MultiProgSchemaBuilder.KeyOutputCurrentMa].NumberValue);
    }

    [Fact]
    public void IniCodec_ExportAndImport_RoundTripsEumParameters()
    {
        var paths = MultiProgPayloadLocator.Resolve();
        var catalog = MultiProgCatalogStore.LoadFromFile(paths.CatalogJsonPath);
        var model = catalog.ByModelId["EUM-150S105D(G/T/B/F/E)"];
        var schema = MultiProgSchemaBuilder.BuildSchema(model);

        var values = schema.Parameters.ToDictionary(p => p.Key, p => p.DefaultValue, StringComparer.OrdinalIgnoreCase);
        values[MultiProgSchemaBuilder.KeyOutputCurrentMa] = ParameterValue.FromNumber(900);
        values[MultiProgSchemaBuilder.KeyMinDimLevelPct] = ParameterValue.FromNumber(15);
        values[MultiProgSchemaBuilder.KeyDimmingLogic] = ParameterValue.FromEnum("Negative");
        values[MultiProgSchemaBuilder.KeyOtpIntTriggerC] = ParameterValue.FromNumber(98);

        var snapshot = new DriverSnapshot("multiprog", model.ModelId, model.ModelId, values, IsFromLiveRead: false);
        var iniContent = MultiProgIniCodec.SerializeToIni(model, snapshot);

        var tempFile = Path.Combine(Path.GetTempPath(), $"blp-multiprog-{Guid.NewGuid():N}.ini");
        try
        {
            File.WriteAllText(tempFile, iniContent, new UTF8Encoding(false));
            var parsed = MultiProgIniCodec.ParseFile(tempFile);
            var roundTripped = MultiProgIniCodec.ToSnapshot(model, schema, parsed);

            Assert.Equal(model.ModelId, roundTripped.ModelId);
            Assert.Equal(900, roundTripped.Values[MultiProgSchemaBuilder.KeyOutputCurrentMa].NumberValue);
            Assert.Equal(15, roundTripped.Values[MultiProgSchemaBuilder.KeyMinDimLevelPct].NumberValue);
            Assert.Equal("Negative", roundTripped.Values[MultiProgSchemaBuilder.KeyDimmingLogic].StringValue);
            Assert.Equal(98, roundTripped.Values[MultiProgSchemaBuilder.KeyOtpIntTriggerC].NumberValue);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    private sealed class FakeEumSerialTransport : IMultiProgTransport
    {
        private readonly Queue<byte> _rxQueue = new();
        private readonly bool _simulateHalfDuplexEcho;

        public FakeEumSerialTransport(
            string portName,
            MultiProgCatalogModel model,
            MultiProgRegisterCodec codec,
            byte initialCurrentPct,
            bool simulateHalfDuplexEcho = false)
        {
            PortName = portName;
            _simulateHalfDuplexEcho = simulateHalfDuplexEcho;

            Registers[MultiProgSerialProtocol.RegChipMarker] = [0xB9];
            Registers[MultiProgSerialProtocol.RegCpuChip] = Encoding.ASCII.GetBytes(model.CpuChip.PadRight(2)[..2]);
            Registers[MultiProgSerialProtocol.RegIdentity] = Convert.FromHexString(model.IdentityHex);
            Registers[MultiProgSerialProtocol.RegOutputCurrentPct] = [initialCurrentPct];
            Registers[MultiProgSerialProtocol.RegMinDim] = [10];
            Registers[MultiProgSerialProtocol.RegDimLogic] = [0];
            Registers[MultiProgSerialProtocol.RegDimMode] = [1];
            Registers[MultiProgSerialProtocol.RegFadeTime] = [0];
            Registers[MultiProgSerialProtocol.RegEol] = [0];
            Registers[MultiProgSerialProtocol.RegIntOtp] =
            [
                codec.EncodeTemperatureToAd(95),
                codec.EncodeTemperatureToAd(80),
                50
            ];
        }

        public Dictionary<ushort, byte[]> Registers { get; } = new();

        public bool Unlocked { get; private set; }

        public bool WriteMarked { get; private set; }

        public bool IsOpen { get; private set; }

        public string PortName { get; }

        public void Open() => IsOpen = true;

        public void DiscardInBuffer() => _rxQueue.Clear();

        public int ReadByteWithTimeout(int timeoutMs)
        {
            if (_rxQueue.Count == 0)
            {
                throw new TimeoutException("No simulated bytes available.");
            }

            return _rxQueue.Dequeue();
        }

        public void Write(ReadOnlySpan<byte> buffer)
        {
            if (buffer.Length < 7 || buffer[0] != MultiProgSerialProtocol.FrameStart)
            {
                return;
            }

            var cmd = buffer[1];
            var addrLo = buffer[2];
            var len = buffer[3];
            var data = buffer.Slice(4, len);

            if (cmd == MultiProgSerialProtocol.CmdVersionProbe && addrLo == 0 && len == 1 && data[0] == 0x01)
            {
                // EndLineFrame expects no RX.
                return;
            }

            if (cmd == MultiProgSerialProtocol.CmdSelectInterface && addrLo == 0 && len == 1 && data[0] == 0x02)
            {
                // EndFrame expects no RX.
                return;
            }

            byte respCmd = cmd;
            byte[] respPayload;
            var isBusCommand = false;

            switch (cmd)
            {
                case MultiProgSerialProtocol.CmdVersionProbe:
                    respPayload = [_simulateHalfDuplexEcho ? (byte)0xA0 : (byte)0x90];
                    break;
                case MultiProgSerialProtocol.CmdSelectInterface:
                    if (_simulateHalfDuplexEcho)
                    {
                        respCmd = 0x22;
                        respPayload = [0x55];
                    }
                    else
                    {
                        respPayload = [data[0]];
                    }
                    break;
                case MultiProgSerialProtocol.CmdReadLow:
                case MultiProgSerialProtocol.CmdReadHigh:
                    isBusCommand = true;
                    respCmd = unchecked((byte)(cmd + 1));
                    respPayload = Registers.TryGetValue(addrLo, out var regData)
                        ? regData.Take(data[0]).ToArray()
                        : new byte[data[0]];
                    break;
                case MultiProgSerialProtocol.CmdWriteLow:
                case MultiProgSerialProtocol.CmdWriteHigh:
                    isBusCommand = true;
                    respCmd = unchecked((byte)(cmd + 1));
                    if (addrLo == MultiProgSerialProtocol.RegUnlock && data.Length >= 1 && data[0] == 0x3A)
                    {
                        Unlocked = true;
                    }
                    else if (addrLo == MultiProgSerialProtocol.RegWriteMarker && data.Length >= 1 && data[0] == 0xFF)
                    {
                        WriteMarked = true;
                    }
                    else
                    {
                        Registers[addrLo] = data.ToArray();
                    }

                    respPayload = [_simulateHalfDuplexEcho ? (byte)0x55 : (byte)0x00];
                    break;
                case MultiProgSerialProtocol.CmdSetHighBank:
                    isBusCommand = true;
                    respCmd = unchecked((byte)(cmd + 1));
                    respPayload = [_simulateHalfDuplexEcho ? (byte)0x55 : (byte)0x00];
                    break;
                default:
                    respCmd = unchecked((byte)(cmd + 1));
                    respPayload = [0x00];
                    break;
            }

            if (_simulateHalfDuplexEcho && isBusCommand)
            {
                foreach (var b in buffer)
                {
                    _rxQueue.Enqueue(b);
                }
            }

            var frame = MultiProgSerialProtocol.BuildWriteFrame(respCmd, addrLo, respPayload);
            foreach (var b in frame)
            {
                _rxQueue.Enqueue(b);
            }
        }

        public void Dispose() => IsOpen = false;
    }
}
