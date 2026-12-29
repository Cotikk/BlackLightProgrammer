using System.IO;
using System.Text;
using System.Text.Json;
using BlackLightProgrammer.Adapter.MultiProg.Mapping;
using BlackLightProgrammer.Adapter.MultiProg.Protocol;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Rpc;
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

    [Fact]
    public async Task NfcReadDriver_Nfm680S270Gx_ReadsCurrentFrom0x0200()
    {
        var paths = MultiProgPayloadLocator.Resolve();
        var catalog = MultiProgCatalogStore.LoadFromFile(paths.CatalogJsonPath);
        var fake = CreateNfm680FakeNfcBridge(initialPct: 0x4A, initialStatus: 0xBB);
        var protocol = new MultiProgNfcProtocol(catalog);

        var snapshot = await protocol.ReadDriverAsync(fake, "29267646", hintModelId: null, logFrame: null);

        Assert.Equal("NFM-680S270Gx", snapshot.ModelId);
        Assert.True(snapshot.IsFromLiveRead);
        Assert.Equal("4S", snapshot.Values[MultiProgSchemaBuilder.KeyCpuChip].StringValue);
        Assert.Equal("1CF244010E01", snapshot.Values[MultiProgSchemaBuilder.KeyHardwareIdentityHex].StringValue);
        Assert.Equal(1998, snapshot.Values[MultiProgSchemaBuilder.KeyOutputCurrentMa].NumberValue);
        Assert.Equal(2048, fake.EndSpace);
        Assert.Equal(1, fake.OpenCount);
        Assert.Equal(1, fake.CloseCount);
    }

    [Fact]
    public async Task NfcWriteDriver_Nfm680S270Gx_CommitsExactJournalAndRegisters()
    {
        var paths = MultiProgPayloadLocator.Resolve();
        var catalog = MultiProgCatalogStore.LoadFromFile(paths.CatalogJsonPath);
        var model = catalog.ByModelId["NFM-680S270Gx"];
        var schema = MultiProgSchemaBuilder.BuildSchema(model);
        var fake = CreateNfm680FakeNfcBridge(initialPct: 0x64, initialStatus: 0xBB);
        var protocol = new MultiProgNfcProtocol(catalog);

        var initialRead = await protocol.ReadDriverAsync(fake, "29267646", hintModelId: null, logFrame: null);
        var updatedValues = new Dictionary<string, ParameterValue>(initialRead.Values, StringComparer.OrdinalIgnoreCase)
        {
            [MultiProgSchemaBuilder.KeyOutputCurrentMa] = ParameterValue.FromNumber(2000)
        };
        var writeSnapshot = initialRead with { Values = updatedValues };

        await protocol.WriteDriverAsync(fake, "29267646", model, schema, writeSnapshot, logFrame: null);

        Assert.Equal(0x4A, fake.Eeprom[0x0200]);
        Assert.Equal([0x02, 0x00, 0x01, 0x4D], fake.Eeprom[1028..1032]);
        Assert.Equal([0x01, 0x01, 0x01, 0x01], fake.Eeprom[1024..1028]);
        Assert.Equal(0xCC, fake.Eeprom[1998]);
        Assert.Equal(0x00, fake.Eeprom[1999]);
        Assert.Equal([0xFF, 0xFF, 0xFF, 0xFF], fake.Eeprom[1972..1976]);
        Assert.Equal(2048, fake.EndSpace);

        var readback = await protocol.ReadDriverAsync(fake, "29267646", model.ModelId, logFrame: null);
        Assert.Equal(1998, readback.Values[MultiProgSchemaBuilder.KeyOutputCurrentMa].NumberValue);
    }

    [Fact]
    public async Task NfcWriteDriver_StatusCC_PreservesExistingJournalEntryAndUpdatesMatchingAddrInPlace()
    {
        var paths = MultiProgPayloadLocator.Resolve();
        var catalog = MultiProgCatalogStore.LoadFromFile(paths.CatalogJsonPath);
        var model = catalog.ByModelId["NFM-680S270Gx"];
        var schema = MultiProgSchemaBuilder.BuildSchema(model);
        var fake = CreateNfm680FakeNfcBridge(initialPct: 0x50, initialStatus: 0xCC);
        byte[] existingOtherEntry = [0x02, 0x01, 0x01, 0x10];
        Array.Copy(existingOtherEntry, 0, fake.Eeprom, 1028, 4);

        var protocol = new MultiProgNfcProtocol(catalog);
        var readSnapshot = await protocol.ReadDriverAsync(fake, "29267646", model.ModelId, logFrame: null);
        var v1 = new Dictionary<string, ParameterValue>(readSnapshot.Values, StringComparer.OrdinalIgnoreCase)
        {
            [MultiProgSchemaBuilder.KeyOutputCurrentMa] = ParameterValue.FromNumber(2000)
        };
        await protocol.WriteDriverAsync(fake, "29267646", model, schema, readSnapshot with { Values = v1 }, logFrame: null);

        Assert.Equal(existingOtherEntry, fake.Eeprom[1028..1032]);
        Assert.Equal([0x02, 0x00, 0x01, 0x4D], fake.Eeprom[1032..1036]);
        Assert.Equal([0x02, 0x02, 0x02, 0x02], fake.Eeprom[1024..1028]);

        var v2 = new Dictionary<string, ParameterValue>(readSnapshot.Values, StringComparer.OrdinalIgnoreCase)
        {
            [MultiProgSchemaBuilder.KeyOutputCurrentMa] = ParameterValue.FromNumber(1350) // 50% = 0x32 -> CS = 0x35
        };
        await protocol.WriteDriverAsync(fake, "29267646", model, schema, readSnapshot with { Values = v2 }, logFrame: null);

        Assert.Equal(existingOtherEntry, fake.Eeprom[1028..1032]);
        Assert.Equal([0x02, 0x00, 0x01, 0x35], fake.Eeprom[1032..1036]);
        Assert.Equal([0x02, 0x02, 0x02, 0x02], fake.Eeprom[1024..1028]);
    }

    [Fact]
    public async Task NfcReadDriver_StatusDD_ThrowsInterruptedWriteError()
    {
        var paths = MultiProgPayloadLocator.Resolve();
        var catalog = MultiProgCatalogStore.LoadFromFile(paths.CatalogJsonPath);
        var fake = CreateNfm680FakeNfcBridge(initialPct: 0x4A, initialStatus: 0xDD);
        var protocol = new MultiProgNfcProtocol(catalog);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => protocol.ReadDriverAsync(fake, "29267646", hintModelId: null, logFrame: null));

        Assert.Contains("0xDD", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AdapterServer_FeigNfc_CapabilitiesListPortsAndReadWriteRoundTrip()
    {
        var paths = MultiProgPayloadLocator.Resolve();
        var fakeNfc = CreateNfm680FakeNfcBridge(initialPct: 0x50, initialStatus: 0xBB);

        var inputJson = new StringBuilder()
            .AppendLine("BLP-RPC:{\"id\":\"1\",\"method\":\"adapter.getCapabilities\",\"params\":{}}")
            .AppendLine("BLP-RPC:{\"id\":\"2\",\"method\":\"adapter.listPorts\",\"params\":{}}")
            .AppendLine("BLP-RPC:{\"id\":\"3\",\"method\":\"adapter.connect\",\"params\":{\"portId\":\"29267646\",\"transportKind\":\"FeigNfc\"}}")
            .AppendLine("BLP-RPC:{\"id\":\"4\",\"method\":\"adapter.readDriver\",\"params\":{}}")
            .AppendLine("BLP-RPC:{\"id\":\"5\",\"method\":\"adapter.writeDriver\",\"params\":{\"snapshot\":{\"brandId\":\"multiprog\",\"modelId\":\"NFM-680S270Gx\",\"reportedHardwareModelId\":\"NFM-680S270Gx\",\"values\":{\"output_current_ma\":{\"numberValue\":2000,\"readOnly\":false}},\"isFromLiveRead\":true}}}")
            .AppendLine("BLP-RPC:{\"id\":\"6\",\"method\":\"adapter.readDriver\",\"params\":{}}")
            .AppendLine("BLP-RPC:{\"id\":\"7\",\"method\":\"adapter.disconnect\",\"params\":{}}")
            .ToString();

        using var inputReader = new StringReader(inputJson);
        var outputSb = new StringBuilder();
        await using var outputWriter = new StringWriter(outputSb);
        var channel = new JsonRpcLineChannel(inputReader, outputWriter);

        await using var server = new MultiProgAdapterServer(
            channel,
            port => throw new InvalidOperationException($"Serial transport unexpected for port '{port}'."),
            () => [],
            paths.RootDir,
            _ => fakeNfc);

        await server.RunAsync();

        var responses = outputSb
            .ToString()
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.StartsWith(JsonRpcLineChannel.ProtocolPrefix, StringComparison.Ordinal))
            .Select(line => JsonDocument.Parse(line[JsonRpcLineChannel.ProtocolPrefix.Length..]))
            .Where(doc => doc.RootElement.TryGetProperty("id", out _))
            .ToDictionary(doc => doc.RootElement.GetProperty("id").GetString()!, doc => doc);

        try
        {
            Assert.Equal(7, responses.Count);

            var capsTransports = responses["1"].RootElement.GetProperty("result").GetProperty("transports").EnumerateArray().Select(e => e.GetString()).ToArray();
            Assert.Contains("FeigNfc", capsTransports);

            var ports = responses["2"].RootElement.GetProperty("result").EnumerateArray().ToArray();
            Assert.Single(ports);
            Assert.Equal("29267646", ports[0].GetProperty("portId").GetString());
            Assert.Equal("FeigNfc", ports[0].GetProperty("kind").GetString());

            Assert.True(responses["3"].RootElement.GetProperty("result").GetProperty("connected").GetBoolean());
            Assert.True(fakeNfc.Configured);

            Assert.Equal("NFM-680S270Gx", responses["4"].RootElement.GetProperty("result").GetProperty("modelId").GetString());
            Assert.Equal(2160, responses["4"].RootElement.GetProperty("result").GetProperty("values").GetProperty("output_current_ma").GetProperty("numberValue").GetDouble());

            Assert.True(responses["5"].RootElement.GetProperty("result").GetProperty("written").GetBoolean());
            Assert.Equal(0x4A, fakeNfc.Eeprom[0x0200]);

            Assert.Equal(1998, responses["6"].RootElement.GetProperty("result").GetProperty("values").GetProperty("output_current_ma").GetProperty("numberValue").GetDouble());
            Assert.True(responses["7"].RootElement.GetProperty("result").GetProperty("disconnected").GetBoolean());
        }
        finally
        {
            foreach (var doc in responses.Values)
            {
                doc.Dispose();
            }
        }
    }

    [Fact]
    public async Task NfcProtocol_ProbeDriverPresenceAsync_ReturnsTagUidWhenPresentAndFalseWhenAbsent()
    {
        var paths = MultiProgPayloadLocator.Resolve();
        var catalog = MultiProgCatalogStore.LoadFromFile(paths.CatalogJsonPath);
        var nfcProtocol = new MultiProgNfcProtocol(catalog);
        var fakeNfc = CreateNfm680FakeNfcBridge(initialPct: 0x3A, initialStatus: 0xBB);

        var present = await nfcProtocol.ProbeDriverPresenceAsync(fakeNfc, "29267646", hintModelId: null);
        Assert.True(present.IsPresent);
        Assert.Equal("multiprog", present.BrandId);
        Assert.Equal("E002223344556677", present.UniqueId);
        Assert.Equal(DriverIdentityCapability.TagUid, present.IdentityCapability);
        Assert.False(string.IsNullOrWhiteSpace(present.ModelId));
        Assert.Equal(1, fakeNfc.OpenCount);
        Assert.Equal(1, fakeNfc.CloseCount);

        fakeNfc.ThrowOnOpen = new InvalidOperationException("No tag in RF field");
        var absent = await nfcProtocol.ProbeDriverPresenceAsync(fakeNfc, "29267646", hintModelId: null);
        Assert.False(absent.IsPresent);
        Assert.Null(absent.UniqueId);
    }

    [Fact]
    public async Task NfcProtocol_ProbeDriverPresenceAsync_ReturnsFalseForUnrecognizedIso15693Tag()
    {
        var paths = MultiProgPayloadLocator.Resolve();
        var catalog = MultiProgCatalogStore.LoadFromFile(paths.CatalogJsonPath);
        var nfcProtocol = new MultiProgNfcProtocol(catalog);
        var unknownTagNfc = new FakeMultiProgNfcBridge("29267646", "ID CPR30.xx", icRef: 36, memorySize: 2048);
        // Leave identity bytes as non-matching pattern (e.g. T4TP/Tridonic tag on FEIG pad).
        unknownTagNfc.Eeprom[0x000B] = 0xAA;
        unknownTagNfc.Eeprom[0x000C] = 0xBB;
        unknownTagNfc.Eeprom[0x000D] = 0xCC;
        unknownTagNfc.Eeprom[0x000E] = 0xDD;
        unknownTagNfc.Eeprom[0x000F] = 0xEE;

        var result = await nfcProtocol.ProbeDriverPresenceAsync(unknownTagNfc, "29267646", hintModelId: null);

        Assert.False(result.IsPresent);
        Assert.Equal("multiprog", result.BrandId);
        Assert.Null(result.ModelId);
        Assert.Equal(1, unknownTagNfc.OpenCount);
        Assert.Equal(1, unknownTagNfc.CloseCount);
    }

    private static FakeMultiProgNfcBridge CreateNfm680FakeNfcBridge(byte initialPct, byte initialStatus)
    {
        var bridge = new FakeMultiProgNfcBridge("29267646", "ID CPR30.xx", icRef: 36, memorySize: 2048);
        byte[] id = [0x1C, 0xF2, 0x44, 0x01, 0x0E];
        Array.Copy(id, 0, bridge.Eeprom, 0x000B, id.Length);
        bridge.Eeprom[0x0011] = 0x01;
        bridge.Eeprom[0x0012] = (byte)'4';
        bridge.Eeprom[0x0013] = (byte)'S';
        bridge.Eeprom[0x0200] = initialPct;
        bridge.Eeprom[2048 - 50] = initialStatus;
        return bridge;
    }

    [Fact]
    public void FeigNfcBridge_TryMatchReader_ResolvesExactAndSyntheticPorts()
    {
        var single = new List<(string Id, string Name)> { ("29267646", "ID CPR30.xx") };
        Assert.True(MultiProgFeigNfcBridge.TryMatchReader(single, "29267646", out var exactKey, out var exactName));
        Assert.Equal("29267646", exactKey);
        Assert.Equal("ID CPR30.xx", exactName);

        Assert.True(MultiProgFeigNfcBridge.TryMatchReader(single, "FEIG-USB-0", out var synKey, out var synName));
        Assert.Equal("29267646", synKey);
        Assert.Equal("ID CPR30.xx", synName);

        var multi = new List<(string Id, string Name)>
        {
            ("11111111", "Reader A"),
            ("22222222", "Reader B")
        };
        Assert.True(MultiProgFeigNfcBridge.TryMatchReader(multi, "FEIG-USB-1", out var idxKey, out var idxName));
        Assert.Equal("22222222", idxKey);
        Assert.Equal("Reader B", idxName);

        Assert.True(MultiProgFeigNfcBridge.TryMatchReader(multi, "FEIG-USB-9", out var fallbackKey, out var fallbackName));
        Assert.Equal("11111111", fallbackKey);
        Assert.Equal("Reader A", fallbackName);

        Assert.False(MultiProgFeigNfcBridge.TryMatchReader([], "FEIG-USB-0", out _, out _));
        Assert.False(MultiProgFeigNfcBridge.TryMatchReader(multi, "99999999", out _, out _));
    }

    [Fact]
    public async Task NfcProtocol_Eum240S105B_1KbDali2_ReadWriteAndProbeMatchOfficialCapture()
    {
        var paths = MultiProgPayloadLocator.Resolve();
        var catalog = MultiProgCatalogStore.LoadFromFile(paths.CatalogJsonPath);
        var protocol = new MultiProgNfcProtocol(catalog);
        var model = catalog.ByModelId["EUM-240S105B(G/T/B)"];
        var schema = MultiProgSchemaBuilder.BuildSchema(model);

        var fake = new FakeMultiProgNfcBridge(
            "29267646",
            "ID CPR30.xx",
            icRef: 0x51,
            memorySize: 1024,
            tagUid: "E002516735DC4E7C",
            strictBounds: true);

        byte[] id = [0x0F, 0x48, 0xF0, 0x00, 0x69];
        Array.Copy(id, 0, fake.Eeprom, 0x000B, id.Length);
        fake.Eeprom[0x0012] = (byte)'2';
        fake.Eeprom[0x0013] = (byte)'S';
        fake.Eeprom[0x00C0] = 0x43; // 67% -> 704 mA
        fake.Eeprom[974] = 0xBB;    // 1024 - 50

        var probe = await protocol.ProbeDriverPresenceAsync(fake, "29267646", hintModelId: null);
        Assert.True(probe.IsPresent);
        Assert.Equal("EUM-240S105B(G/T/B)", probe.ModelId);
        Assert.Equal("E002516735DC4E7C", probe.UniqueId);

        fake.ReadAddresses.Clear();
        var read = await protocol.ReadDriverAsync(fake, "29267646", hintModelId: null, logFrame: null);
        Assert.Equal("EUM-240S105B(G/T/B)", read.ModelId);
        Assert.Equal(1024, fake.EndSpace);
        Assert.Equal(704, read.Values[MultiProgSchemaBuilder.KeyOutputCurrentMa].NumberValue);
        Assert.Contains(0x00C0u, fake.ReadAddresses);
        Assert.DoesNotContain(1998u, fake.ReadAddresses);
        Assert.DoesNotContain(0x0020u, fake.ReadAddresses);

        var updated = new Dictionary<string, ParameterValue>(read.Values, StringComparer.OrdinalIgnoreCase)
        {
            [MultiProgSchemaBuilder.KeyOutputCurrentMa] = ParameterValue.FromNumber(1008) // 96% = 0x60
        };
        await protocol.WriteDriverAsync(fake, "29267646", model, schema, read with { Values = updated }, logFrame: null);

        Assert.Equal(1024, fake.EndSpace);
        Assert.Equal(0x60, fake.Eeprom[0x00C0]);
        Assert.Equal([0x00, 0xC0, 0x01, 0x21], fake.Eeprom[516..520]);
        Assert.Equal([0x01, 0x01, 0x01, 0x01], fake.Eeprom[512..516]);
        Assert.Equal(0xCC, fake.Eeprom[974]);
        Assert.Equal(0x00, fake.Eeprom[975]);
        Assert.Equal([0xFF, 0xFF, 0xFF, 0xFF], fake.Eeprom[948..952]);
    }

    [Fact]
    public async Task NfcProtocol_ConstantPower_2KbTag_Uses2048LayoutAnd0x0020()
    {
        var paths = MultiProgPayloadLocator.Resolve();
        var catalog = MultiProgCatalogStore.LoadFromFile(paths.CatalogJsonPath);
        var protocol = new MultiProgNfcProtocol(catalog);
        var model = catalog.ByModelId["EUM-240S105L(G/T/B)"];
        var schema = MultiProgSchemaBuilder.BuildSchema(model);

        var fake = new FakeMultiProgNfcBridge(
            "29267646",
            "ID CPR30.xx",
            icRef: 0x51,
            memorySize: 2048,
            tagUid: "E002516735DC4E7D",
            strictBounds: true);

        byte[] id = [0x0F, 0x48, 0xF0, 0x00, 0x69];
        Array.Copy(id, 0, fake.Eeprom, 0x000B, id.Length);
        fake.Eeprom[0x0012] = (byte)'2';
        fake.Eeprom[0x0013] = (byte)'S';
        fake.Eeprom[0x0020] = 0x43; // 67% -> 704 mA
        fake.Eeprom[974] = 0x00;    // Not a 1KB layout status byte
        fake.Eeprom[1998] = 0xBB;   // 2048 - 50

        var read = await protocol.ReadDriverAsync(fake, "29267646", hintModelId: model.ModelId, logFrame: null);
        Assert.Equal("EUM-240S105L(G/T/B)", read.ModelId);
        Assert.Equal(2048, fake.EndSpace);
        Assert.Equal(704, read.Values[MultiProgSchemaBuilder.KeyOutputCurrentMa].NumberValue);
        Assert.Contains(0x0020u, fake.ReadAddresses);

        var updated = new Dictionary<string, ParameterValue>(read.Values, StringComparer.OrdinalIgnoreCase)
        {
            [MultiProgSchemaBuilder.KeyOutputCurrentMa] = ParameterValue.FromNumber(1008) // 96% = 0x60
        };
        await protocol.WriteDriverAsync(fake, "29267646", model, schema, read with { Values = updated }, logFrame: null);

        Assert.Equal(2048, fake.EndSpace);
        Assert.Equal(0x60, fake.Eeprom[0x0020]);
        Assert.Equal(0xCC, fake.Eeprom[1998]);
        Assert.Equal([0xFF, 0xFF, 0xFF, 0xFF], fake.Eeprom[1972..1976]);
    }

    private sealed class FakeMultiProgNfcBridge : IMultiProgNfcBridge
    {
        private readonly string _readerId;
        private readonly string _readerName;
        private readonly int _icRef;
        private readonly int _memorySize;
        private readonly string _tagUid;
        private readonly bool _strictBounds;

        public FakeMultiProgNfcBridge(
            string readerId,
            string readerName,
            int icRef,
            int memorySize,
            string tagUid = "E002223344556677",
            bool strictBounds = false)
        {
            _readerId = readerId;
            _readerName = readerName;
            _icRef = icRef;
            _memorySize = memorySize;
            _tagUid = tagUid;
            _strictBounds = strictBounds;
            Eeprom = new byte[memorySize];
        }

        public byte[] Eeprom { get; }
        public List<uint> ReadAddresses { get; } = [];
        public int EndSpace { get; private set; }
        public bool Configured { get; private set; }
        public int OpenCount { get; private set; }
        public int CloseCount { get; private set; }
        public Exception? ThrowOnOpen { get; set; }

        public IReadOnlyList<DevicePortInfo> DiscoverReaders() =>
        [
            new DevicePortInfo(_readerId, $"{_readerName} ({_readerId})", TransportKind.FeigNfc, null, _readerName, "multiprog")
        ];

        public void VerifyAndConfigureReader(string portId, Action<string>? log = null)
        {
            if (!string.Equals(portId, _readerId, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Unknown reader '{portId}'.");
            }

            Configured = true;
            log?.Invoke($"Configured {_readerName}");
        }

        public void OpenTagSession(string portId, Action<string>? log = null)
        {
            if (ThrowOnOpen is not null)
            {
                throw ThrowOnOpen;
            }

            OpenCount++;
        }

        public void CloseTagSession() => CloseCount++;

        public void SetChipEndSpace(int nfcChipSpace) => EndSpace = nfcChipSpace;

        public MultiProgNfcTagInfo GetTagSystemInfo() => new(_tagUid, _memorySize, _icRef);

        public byte[] ReadBytes(uint address, uint length)
        {
            ReadAddresses.Add(address);
            if (_strictBounds && address + length > _memorySize)
            {
                throw new InvalidOperationException($"NFC read out of bounds: 0x{address:X4} ({length} B) >= {_memorySize}");
            }

            var slice = new byte[length];
            Array.Copy(Eeprom, (int)address, slice, 0, (int)length);
            return slice;
        }

        public void WriteBytes(uint address, byte[] data)
        {
            if (_strictBounds && address + data.Length > _memorySize)
            {
                throw new InvalidOperationException($"NFC write out of bounds: 0x{address:X4} ({data.Length} B) >= {_memorySize}");
            }

            Array.Copy(data, 0, Eeprom, (int)address, data.Length);
        }

        public void Dispose()
        {
        }
    }

    [Fact]
    public async Task AdapterServer_FeigNfcConnect_BridgeFactoryFailure_EmitsErrorCaptureFrame()
    {
        var connectReq = new JsonRpcRequest(
            "2.0",
            "1",
            "adapter.connect",
            JsonSerializer.SerializeToElement(new { portId = "FEIG-USB-0", transportKind = TransportKind.FeigNfc }, JsonRpcSerializer.Options));

        var input = JsonRpcLineChannel.ProtocolPrefix + JsonSerializer.Serialize(connectReq, JsonRpcSerializer.Options) + "\n";
        using var reader = new StringReader(input);
        using var writer = new StringWriter();
        var channel = new JsonRpcLineChannel(reader, writer);

        await using var server = new MultiProgAdapterServer(
            channel,
            port => throw new InvalidOperationException($"Serial unexpected: {port}"),
            () => Array.Empty<DevicePortInfo>(),
            explicitVendorRoot: MultiProgPayloadLocator.Resolve().RootDir,
            nfcBridgeFactory: _ => throw new InvalidOperationException("Simulated bridge init failure"));

        await server.RunAsync();

        var lines = writer.ToString()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => l.StartsWith(JsonRpcLineChannel.ProtocolPrefix, StringComparison.Ordinal))
            .Select(l => l[JsonRpcLineChannel.ProtocolPrefix.Length..])
            .ToList();

        Assert.Contains(lines, json =>
            json.Contains("FEIG NFC connect failed: Simulated bridge init failure", StringComparison.Ordinal) &&
            json.Contains("\"Error\"", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(lines, json =>
            json.Contains("\"error\"", StringComparison.Ordinal) &&
            json.Contains("Simulated bridge init failure", StringComparison.Ordinal));
    }
}
