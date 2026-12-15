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
        fake.Registers[MultiProgSerialProtocol.RegMinDim] = [0x00];
        fake.Registers[MultiProgSerialProtocol.RegDimMode] = [0x41];
        var protocol = new MultiProgSerialProtocol(catalog);
        var logs = new List<(CaptureDirection Dir, string Summary)>();

        var readSnapshot = await protocol.ReadDriverAsync(
            fake,
            hintModelId: null,
            (dir, _, summary, _) => logs.Add((dir, summary)));

        Assert.Equal(model.ModelId, readSnapshot.ModelId);
        Assert.True(readSnapshot.IsFromLiveRead);
        Assert.Equal(704, readSnapshot.Values[MultiProgSchemaBuilder.KeyOutputCurrentMa].NumberValue);
        Assert.Equal(0, readSnapshot.Values[MultiProgSchemaBuilder.KeyMinDimLevelPct].NumberValue);
        Assert.Equal("1-10V", readSnapshot.Values[MultiProgSchemaBuilder.KeyDimmingMode].StringValue);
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
        Assert.Equal(0x00, fake.Registers[MultiProgSerialProtocol.RegMinDim][0]);
        Assert.Equal(0x41, fake.Registers[MultiProgSerialProtocol.RegDimMode][0]);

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
    public async Task SerialProtocol_PrgMul2Dali2_Nfm680S270Gx_AutoFallbackReadWriteAndReadbackVerifyPass()
    {
        var paths = MultiProgPayloadLocator.Resolve();
        var catalog = MultiProgCatalogStore.LoadFromFile(paths.CatalogJsonPath);
        var model = catalog.ByModelId["NFM-680S270Gx"];
        var schema = MultiProgSchemaBuilder.BuildSchema(model);

        var fake = new FakeDali2MultiProgTransport("COM5", initialCurrentPct: 80, eolEnabled: true);
        var protocol = new MultiProgSerialProtocol(catalog);
        var logs = new List<(CaptureDirection Dir, string Summary)>();

        var readSnapshot = await protocol.ReadDriverAsync(
            fake,
            hintModelId: null,
            (dir, _, summary, _) => logs.Add((dir, summary)));

        Assert.Equal("NFM-680S270Gx", readSnapshot.ModelId);
        Assert.True(readSnapshot.IsFromLiveRead);
        Assert.Equal("4S", readSnapshot.Values[MultiProgSchemaBuilder.KeyCpuChip].StringValue);
        Assert.Equal("1CF244010E01", readSnapshot.Values[MultiProgSchemaBuilder.KeyHardwareIdentityHex].StringValue);
        Assert.Equal(2160, readSnapshot.Values[MultiProgSchemaBuilder.KeyOutputCurrentMa].NumberValue);
        Assert.True(readSnapshot.Values[MultiProgSchemaBuilder.KeyEolEnabled].BoolValue);
        Assert.Contains(logs, l => l.Dir == CaptureDirection.Info && l.Summary.Contains("DALI bus (0x04)", StringComparison.OrdinalIgnoreCase));

        var updatedValues = new Dictionary<string, ParameterValue>(readSnapshot.Values, StringComparer.OrdinalIgnoreCase)
        {
            [MultiProgSchemaBuilder.KeyOutputCurrentMa] = ParameterValue.FromNumber(2000),
            [MultiProgSchemaBuilder.KeyEolEnabled] = ParameterValue.FromBool(false)
        };
        var writeSnapshot = readSnapshot with { Values = updatedValues };

        await protocol.WriteDriverAsync(
            fake,
            model,
            schema,
            writeSnapshot,
            (dir, _, summary, _) => logs.Add((dir, summary)));

        Assert.Equal(74, fake.ReadBankByte(MultiProgSerialProtocol.DaliBankConfig, MultiProgSerialProtocol.DaliOffsetCurrent));
        Assert.Equal(0, fake.ReadBankByte(MultiProgSerialProtocol.DaliBankConfig, MultiProgSerialProtocol.DaliOffsetEol));

        var readbackSnapshot = await protocol.ReadDriverAsync(
            fake,
            model.ModelId,
            logFrame: null);

        var coordinator = new WriteSafetyCoordinator();
        var comparison = coordinator.CompareReadback(schema, writeSnapshot, readbackSnapshot);
        Assert.Empty(comparison.Mismatches);
        Assert.Single(comparison.QuantizedAdjustments);
        Assert.Equal(1998, readbackSnapshot.Values[MultiProgSchemaBuilder.KeyOutputCurrentMa].NumberValue);
        Assert.False(readbackSnapshot.Values[MultiProgSchemaBuilder.KeyEolEnabled].BoolValue);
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

    private sealed class FakeDali2MultiProgTransport : IMultiProgTransport
    {
        private readonly Queue<byte> _rxQueue = new();
        private readonly Dictionary<byte, Dictionary<byte, byte>> _banks = new();
        private readonly Dictionary<byte, byte> _dali1Regs = new();
        private byte _activeBus;
        private byte _dtr0;
        private byte _dtr1;
        private int _enableWriteCount;
        private bool _bankUnlocked;

        public FakeDali2MultiProgTransport(string portName, byte initialCurrentPct, bool eolEnabled)
        {
            PortName = portName;

            _dali1Regs[0x12] = (byte)'4';
            _dali1Regs[0x13] = (byte)'S';

            _banks[MultiProgSerialProtocol.DaliBankIdentity] = new Dictionary<byte, byte>
            {
                [0x0E] = 0x1C,
                [0x0F] = 0xF2,
                [0x10] = 0x44,
                [0x11] = 0x01,
                [0x12] = 0x0E,
                [0x14] = 0x01
            };

            _banks[MultiProgSerialProtocol.DaliBankConfig] = new Dictionary<byte, byte>
            {
                [MultiProgSerialProtocol.DaliOffsetCurrent] = initialCurrentPct,
                [MultiProgSerialProtocol.DaliOffsetEol] = eolEnabled ? (byte)1 : (byte)0
            };
        }

        public bool IsOpen { get; private set; }

        public string PortName { get; }

        public byte ReadBankByte(byte bank, byte offset) =>
            _banks.TryGetValue(bank, out var map) && map.TryGetValue(offset, out var val) ? val : (byte)0;

        public void Open() => IsOpen = true;

        public void DiscardInBuffer() => _rxQueue.Clear();

        public int ReadByteWithTimeout(int timeoutMs)
        {
            if (_rxQueue.Count == 0)
            {
                throw new TimeoutException("No simulated DALI bytes available.");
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
                return;
            }

            if (cmd == MultiProgSerialProtocol.CmdSelectInterface && addrLo == 0 && len == 1 && data[0] == 0x02)
            {
                _activeBus = 0;
                return;
            }

            if (cmd == MultiProgSerialProtocol.CmdVersionProbe)
            {
                EnqueueFrame(cmd, addrLo, [0xA0]);
                return;
            }

            if (cmd == MultiProgSerialProtocol.CmdSelectInterface)
            {
                _activeBus = data[0];
                EnqueueFrame(0x22, 0x00, [0x55]);
                return;
            }

            if (_activeBus == MultiProgSerialProtocol.Interface1To10V)
            {
                // Reproduce 680w_log_fail.log: 1-10V bus echoes TX frame, then no driver replies.
                foreach (var b in buffer)
                {
                    _rxQueue.Enqueue(b);
                }

                return;
            }

            if (_activeBus != MultiProgSerialProtocol.InterfaceDali)
            {
                return;
            }

            if (len < 2)
            {
                return;
            }

            var hi = data[0];
            var lo = data[1];

            // Echo TX frame on half-duplex DALI bus.
            foreach (var b in buffer)
            {
                _rxQueue.Enqueue(b);
            }

            if (cmd == MultiProgSerialProtocol.CmdWriteLow)
            {
                if (hi == 0xC3)
                {
                    _dtr1 = lo;
                    _bankUnlocked = false;
                }
                else if (hi == 0xA3)
                {
                    _dtr0 = lo;
                }
                else if (hi == 0xFF && lo == 0x81)
                {
                    _enableWriteCount++;
                }
                else if (hi == 0xFF && lo == 0x23)
                {
                    _enableWriteCount = 0;
                    _bankUnlocked = false;
                }

                return;
            }

            if (cmd == MultiProgSerialProtocol.CmdReadLow)
            {
                byte reply = 0x00;
                if (hi == 0xFF && lo == 0x9D)
                {
                    reply = _dali1Regs.TryGetValue(_dtr1, out var v) ? v : (byte)0;
                }
                else if (hi == 0xFF && lo == 0xC5)
                {
                    reply = ReadBankByte(_dtr1, _dtr0);
                    _dtr0 = unchecked((byte)(_dtr0 + 1));
                }
                else if (hi == 0xC7)
                {
                    if (_dtr1 == MultiProgSerialProtocol.DaliBankConfig && _enableWriteCount >= 2)
                    {
                        if (_dtr0 == 0x02 && lo == 0x88)
                        {
                            _bankUnlocked = true;
                            reply = 0x88;
                        }
                        else if (_bankUnlocked)
                        {
                            _banks[MultiProgSerialProtocol.DaliBankConfig][_dtr0] = lo;
                            reply = lo;
                        }
                    }
                }

                EnqueueFrame(0x36, 0x00, [reply]);
            }
        }

        private void EnqueueFrame(byte cmd, byte addrLo, byte[] payload)
        {
            var frame = MultiProgSerialProtocol.BuildWriteFrame(cmd, addrLo, payload);
            foreach (var b in frame)
            {
                _rxQueue.Enqueue(b);
            }
        }

        public void Dispose() => IsOpen = false;
    }
}
