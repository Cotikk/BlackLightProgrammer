using BlackLightProgrammer.Adapter.MultiProg.Mapping;
using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Adapter.MultiProg.Protocol;

public sealed class MultiProgNfcProtocol
{
    public const ushort RegDaliNfcOutputCurrentPct = 0x00C0;
    private const uint AddrChipSpaceMarker1Kb = 960;
    private const byte StatusInterrupted = 0xDD;
    private const byte StatusPendingApply = 0xCC;
    private const byte StatusApplied = 0xBB;
    private const int MaxJournalEntries = 250;

    private readonly MultiProgCatalogStore _catalog;
    private readonly MultiProgSerialProtocol _serialHelper;
    private readonly MultiProgRegisterCodec _codec;

    public MultiProgNfcProtocol(MultiProgCatalogStore catalog)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _serialHelper = new MultiProgSerialProtocol(catalog);
        _codec = new MultiProgRegisterCodec(catalog.IntTempTable);
    }

    public static bool IsLegacyDirectTag(int icRef) => icRef == 56 || icRef == 57;

    public static bool IsDaliNfcModel(MultiProgCatalogModel model) =>
        string.Equals(model.Family, "DaliConstantPower", StringComparison.OrdinalIgnoreCase);

    public static ushort GetNfcOutputCurrentRegister(MultiProgCatalogModel model, string cpuChip)
    {
        if (MultiProgSerialProtocol.IsHighEepromCpuChip(cpuChip))
        {
            return MultiProgSerialProtocol.GetOutputCurrentRegister(cpuChip);
        }

        return IsDaliNfcModel(model)
            ? RegDaliNfcOutputCurrentPct
            : MultiProgSerialProtocol.RegOutputCurrentPct;
    }

    internal static (int ChipSpace, int StartNfcAdr) ResolveNfcChipLayout(
        IMultiProgNfcBridge bridge,
        MultiProgNfcTagInfo tag,
        MultiProgCatalogModel model,
        string portId,
        Action<CaptureDirection, string, string, string?>? logFrame)
    {
        var defaultSpace = model.NfcChipSpace > 0 ? model.NfcChipSpace : 2048;
        var defaultStart = model.StartNfcAdr > 0 ? model.StartNfcAdr : 1024;
        if (IsLegacyDirectTag(tag.IcRef))
        {
            return (defaultSpace, defaultStart);
        }

        var rawCandidates = string.Equals(model.Family, "IntelligentDriver", StringComparison.OrdinalIgnoreCase)
            ? new[] { (defaultSpace, defaultStart), (1024, 512), (2048, 1024) }
            : new[] { (1024, 512), (2048, 1024), (defaultSpace, defaultStart) };

        var seen = new HashSet<(int, int)>();
        foreach (var candidate in rawCandidates)
        {
            if (candidate.Item1 < 128 || !seen.Add(candidate))
            {
                continue;
            }

            try
            {
                var status = bridge.ReadBytes((uint)(candidate.Item1 - 50), 1);
                if (status.Length >= 1 && status[0] is StatusApplied or StatusPendingApply or StatusInterrupted)
                {
                    logFrame?.Invoke(
                        CaptureDirection.Info,
                        portId,
                        $"NFC chip layout resolved: ChipSpace={candidate.Item1} B StartNfcAdr=0x{candidate.Item2:X4} (status=0x{status[0]:X2})",
                        null);
                    return candidate;
                }
            }
            catch
            {
                // Ignore out-of-range read failures when probing candidate EEPROM layouts.
            }
        }

        try
        {
            var marker = bridge.ReadBytes(AddrChipSpaceMarker1Kb, 4);
            if (marker.Length == 4)
            {
                if (marker[3] == 0x04)
                {
                    logFrame?.Invoke(
                        CaptureDirection.Info,
                        portId,
                        "NFC chip layout resolved: ChipSpace=1024 B StartNfcAdr=0x0200 (marker=0x04)",
                        null);
                    return (1024, 512);
                }

                if (marker[3] == 0x08)
                {
                    logFrame?.Invoke(
                        CaptureDirection.Info,
                        portId,
                        "NFC chip layout resolved: ChipSpace=2048 B StartNfcAdr=0x0400 (marker=0x08)",
                        null);
                    return (2048, 1024);
                }
            }
        }
        catch
        {
            // Ignore marker read failures and fall back to catalog defaults.
        }

        return (defaultSpace, defaultStart);
    }

    public static byte ComputeNfcChecksum(ushort address, byte length, ReadOnlySpan<byte> data)
    {
        var sum = (address >> 8) + (address & 0xFF) + length;
        for (var i = 0; i < data.Length; i++)
        {
            sum += data[i];
        }

        return unchecked((byte)sum);
    }

    public static byte[] BuildJournalEntry(ushort address, ReadOnlySpan<byte> data)
    {
        var len = checked((byte)data.Length);
        return
        [
            (byte)(address >> 8),
            (byte)(address & 0xFF),
            len,
            ComputeNfcChecksum(address, len, data)
        ];
    }

    public Task<DriverPresenceProbeResult> ProbeDriverPresenceAsync(
        IMultiProgNfcBridge bridge,
        string portId,
        string? hintModelId,
        Action<CaptureDirection, string, string, string?>? logFrame = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        ArgumentException.ThrowIfNullOrWhiteSpace(portId);

        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                bridge.OpenTagSession(portId, msg => logFrame?.Invoke(CaptureDirection.Info, portId, msg, null));
                try
                {
                    ct.ThrowIfCancellationRequested();
                    var tag = bridge.GetTagSystemInfo();
                    var identityBytes = ReadNfcIdentity(bridge, portId, logFrame: null);
                    var model = _catalog.ResolveByIdentityBytes(identityBytes, hintModelId, preferDali: true);
                    if (model is null)
                    {
                        var identityHex = Convert.ToHexString(identityBytes).ToUpperInvariant();
                        return new DriverPresenceProbeResult(
                            IsPresent: false,
                            BrandId: "multiprog",
                            RecommendedPollDelayMs: 120,
                            RecommendedAttachDebounceCount: 2,
                            RecommendedRemoveDebounceCount: 2,
                            DiagnosticDetail: $"Unrecognized Inventronics NFC driver identity '{identityHex}'.");
                    }

                    var uid = BlackLightProgrammer.Core.Services.AutoProgrammingSessionStore.NormalizeUniqueId(tag.Uid);

                    return new DriverPresenceProbeResult(
                        IsPresent: true,
                        BrandId: "multiprog",
                        ModelId: model.ModelId,
                        UniqueId: uid,
                        IdentityCapability: uid is not null ? DriverIdentityCapability.TagUid : DriverIdentityCapability.None,
                        RecommendedPollDelayMs: 120,
                        RecommendedAttachDebounceCount: 2,
                        RecommendedRemoveDebounceCount: 2);
                }
                finally
                {
                    bridge.CloseTagSession();
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new DriverPresenceProbeResult(
                    IsPresent: false,
                    BrandId: "multiprog",
                    RecommendedPollDelayMs: 120,
                    RecommendedAttachDebounceCount: 2,
                    RecommendedRemoveDebounceCount: 2,
                    DiagnosticDetail: ex.Message);
            }
        }, ct);
    }

    public Task<DriverSnapshot> ReadDriverAsync(
        IMultiProgNfcBridge bridge,
        string portId,
        string? hintModelId,
        Action<CaptureDirection, string, string, string?>? logFrame,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        ArgumentException.ThrowIfNullOrWhiteSpace(portId);

        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            bridge.OpenTagSession(portId, msg => logFrame?.Invoke(CaptureDirection.Info, portId, msg, null));
            try
            {
                ct.ThrowIfCancellationRequested();
                var tag = bridge.GetTagSystemInfo();
                logFrame?.Invoke(
                    CaptureDirection.Info,
                    portId,
                    $"NFC Tag UID={tag.Uid} MemSize={tag.MemorySize} B IcRef=0x{tag.IcRef:X2}",
                    null);

                var identityBytes = ReadNfcIdentity(bridge, portId, logFrame);
                var identityHex = Convert.ToHexString(identityBytes).ToUpperInvariant();

                var cpuBytes = ReadChecked(bridge, portId, MultiProgSerialProtocol.RegCpuChip, 2, logFrame);
                var cpuChip = MultiProgSerialProtocol.DecodeCpuChip(cpuBytes);

                var model = _catalog.ResolveByIdentityBytes(identityBytes, hintModelId, preferDali: true);
                if (model is null)
                {
                    throw new InvalidOperationException(
                        $"Unrecognized Inventronics NFC driver identity '{identityHex}' (CPU='{cpuChip}').");
                }

                var (chipSpace, _) = ResolveNfcChipLayout(bridge, tag, model, portId, logFrame);
                bridge.SetChipEndSpace(chipSpace);

                if (!IsLegacyDirectTag(tag.IcRef))
                {
                    var statusAddr = (uint)(chipSpace - 50);
                    var status = ReadChecked(bridge, portId, statusAddr, 1, logFrame);
                    if (status[0] == StatusInterrupted)
                    {
                        throw new InvalidOperationException(
                            "Previous NFC write was interrupted (status 0xDD). Re-write the driver to restore valid EEPROM state.");
                    }
                }

                var schema = MultiProgSchemaBuilder.BuildSchema(model);
                var values = schema.Parameters.ToDictionary(
                    p => p.Key,
                    p => p.DefaultValue,
                    StringComparer.OrdinalIgnoreCase);

                values[MultiProgSchemaBuilder.KeyHardwareIdentityHex] = ParameterValue.FromReadOnly(identityHex);
                if (!string.IsNullOrWhiteSpace(cpuChip))
                {
                    values[MultiProgSchemaBuilder.KeyCpuChip] = ParameterValue.FromReadOnly(cpuChip);
                }

                var isHighEeprom = MultiProgSerialProtocol.IsHighEepromCpuChip(cpuChip);
                var currentReg = GetNfcOutputCurrentRegister(model, cpuChip);
                var curRaw = ReadChecked(bridge, portId, currentReg, 1, logFrame);
                MultiProgSerialProtocol.ApplyDecodedCurrentAndVoltage(model, values, curRaw[0]);

                if (!isHighEeprom)
                {
                    if (values.ContainsKey(MultiProgSchemaBuilder.KeyMinDimLevelPct))
                    {
                        var minDimRaw = ReadChecked(bridge, portId, MultiProgSerialProtocol.RegMinDim, 1, logFrame);
                        values[MultiProgSchemaBuilder.KeyMinDimLevelPct] =
                            ParameterValue.FromNumber(Math.Clamp((int)minDimRaw[0], 0, 100));
                    }

                    if (values.ContainsKey(MultiProgSchemaBuilder.KeyDimmingMode))
                    {
                        var dimModeRaw = ReadChecked(bridge, portId, MultiProgSerialProtocol.RegDimMode, 1, logFrame);
                        values[MultiProgSchemaBuilder.KeyDimmingMode] =
                            ParameterValue.FromEnum(MultiProgRegisterCodec.DecodeDimmingMode(dimModeRaw[0]));
                    }

                    if (values.ContainsKey(MultiProgSchemaBuilder.KeyDimmingLogic))
                    {
                        var dimLogicRaw = ReadChecked(bridge, portId, MultiProgSerialProtocol.RegDimLogic, 1, logFrame);
                        values[MultiProgSchemaBuilder.KeyDimmingLogic] =
                            ParameterValue.FromEnum(MultiProgRegisterCodec.DecodeDimmingLogic(dimLogicRaw[0]));
                    }

                    if (values.ContainsKey(MultiProgSchemaBuilder.KeyFadeTimeS))
                    {
                        var fadeRaw = ReadChecked(bridge, portId, MultiProgSerialProtocol.RegFadeTime, 1, logFrame);
                        values[MultiProgSchemaBuilder.KeyFadeTimeS] = ParameterValue.FromNumber(fadeRaw[0]);
                    }

                    if (values.ContainsKey(MultiProgSchemaBuilder.KeyEolEnabled))
                    {
                        var eolRaw = ReadChecked(bridge, portId, MultiProgSerialProtocol.RegEol, 1, logFrame);
                        values[MultiProgSchemaBuilder.KeyEolEnabled] = ParameterValue.FromBool(eolRaw[0] != 0);
                    }

                    if (values.ContainsKey(MultiProgSchemaBuilder.KeyOtpIntTriggerC))
                    {
                        var otpRaw = ReadChecked(bridge, portId, MultiProgSerialProtocol.RegIntOtp, 3, logFrame);
                        values[MultiProgSchemaBuilder.KeyOtpIntTriggerC] =
                            ParameterValue.FromNumber(Math.Clamp(_codec.DecodeAdToTemperature(otpRaw[0]), 60.0, 120.0));
                        values[MultiProgSchemaBuilder.KeyOtpIntRecoveryC] =
                            ParameterValue.FromNumber(Math.Clamp(_codec.DecodeAdToTemperature(otpRaw[1]), 40.0, 110.0));
                        values[MultiProgSchemaBuilder.KeyOtpIntDeratedPct] =
                            ParameterValue.FromNumber(Math.Clamp((int)otpRaw[2], 10, 100));
                    }
                }

                return new DriverSnapshot(
                    BrandId: "multiprog",
                    ModelId: model.ModelId,
                    ReportedHardwareModelId: model.ModelId,
                    Values: values,
                    IsFromLiveRead: true);
            }
            finally
            {
                bridge.CloseTagSession();
            }
        }, ct);
    }

    public Task WriteDriverAsync(
        IMultiProgNfcBridge bridge,
        string portId,
        MultiProgCatalogModel model,
        DriverSchema schema,
        DriverSnapshot snapshot,
        Action<CaptureDirection, string, string, string?>? logFrame,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        ArgumentException.ThrowIfNullOrWhiteSpace(portId);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(snapshot);

        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            bridge.OpenTagSession(portId, msg => logFrame?.Invoke(CaptureDirection.Info, portId, msg, null));
            try
            {
                ct.ThrowIfCancellationRequested();
                var tag = bridge.GetTagSystemInfo();
                var identityBytes = ReadNfcIdentity(bridge, portId, logFrame);
                _serialHelper.VerifyHardwareIdentityForWrite(model, identityBytes);

                var cpuBytes = ReadChecked(bridge, portId, MultiProgSerialProtocol.RegCpuChip, 2, logFrame);
                var cpuChip = MultiProgSerialProtocol.DecodeCpuChip(cpuBytes);
                var (chipSpace, startNfcAdr) = ResolveNfcChipLayout(bridge, tag, model, portId, logFrame);
                bridge.SetChipEndSpace(chipSpace);

                var chunks = BuildWriteChunks(bridge, portId, model, schema, snapshot, cpuChip, logFrame);
                if (chunks.Count == 0)
                {
                    return;
                }

                if (IsLegacyDirectTag(tag.IcRef))
                {
                    foreach (var (addr, data) in chunks)
                    {
                        ct.ThrowIfCancellationRequested();
                        WriteAndVerify(bridge, portId, addr, data, "register", logFrame);
                    }

                    return;
                }

                CommitJournaledWrite(bridge, portId, chipSpace, startNfcAdr, chunks, logFrame, ct);
            }
            finally
            {
                bridge.CloseTagSession();
            }
        }, ct);
    }

    private List<(ushort Address, byte[] Data)> BuildWriteChunks(
        IMultiProgNfcBridge bridge,
        string portId,
        MultiProgCatalogModel model,
        DriverSchema schema,
        DriverSnapshot snapshot,
        string cpuChip,
        Action<CaptureDirection, string, string, string?>? logFrame)
    {
        var chunks = new List<(ushort Address, byte[] Data)>();
        var allowedKeys = new HashSet<string>(schema.Parameters.Select(p => p.Key), StringComparer.OrdinalIgnoreCase);
        var isHighEeprom = MultiProgSerialProtocol.IsHighEepromCpuChip(cpuChip);

        if (isHighEeprom)
        {
            if (allowedKeys.Contains(MultiProgSchemaBuilder.KeyOutputCurrentMa) &&
                snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyOutputCurrentMa, out var curValHigh) &&
                curValHigh.NumberValue is double maHigh)
            {
                var pctByte = MultiProgRegisterCodec.EncodeCurrentPercent(model, maHigh);
                chunks.Add((MultiProgSerialProtocol.GetOutputCurrentRegister(cpuChip), [pctByte]));
            }

            return chunks;
        }

        byte existingDimMode = 0;
        if (allowedKeys.Contains(MultiProgSchemaBuilder.KeyDimmingMode) &&
            snapshot.Values.ContainsKey(MultiProgSchemaBuilder.KeyDimmingMode))
        {
            existingDimMode = ReadChecked(bridge, portId, MultiProgSerialProtocol.RegDimMode, 1, logFrame)[0];
        }

        if (allowedKeys.Contains(MultiProgSchemaBuilder.KeyOutputCurrentMa) &&
            snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyOutputCurrentMa, out var curVal) &&
            curVal.NumberValue is double ma)
        {
            var currentReg = GetNfcOutputCurrentRegister(model, cpuChip);
            chunks.Add((currentReg, [MultiProgRegisterCodec.EncodeCurrentPercent(model, ma)]));
        }

        if (allowedKeys.Contains(MultiProgSchemaBuilder.KeyMinDimLevelPct) &&
            snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyMinDimLevelPct, out var minDimVal) &&
            minDimVal.NumberValue is double minDim)
        {
            chunks.Add((MultiProgSerialProtocol.RegMinDim, [(byte)Math.Clamp((int)Math.Round(minDim), 0, 100)]));
        }

        if (allowedKeys.Contains(MultiProgSchemaBuilder.KeyDimmingMode) &&
            snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyDimmingMode, out var dimModeVal) &&
            !string.IsNullOrWhiteSpace(dimModeVal.StringValue))
        {
            var b = MultiProgRegisterCodec.EncodeDimmingModePreservingUpperBits(dimModeVal.StringValue, existingDimMode);
            chunks.Add((MultiProgSerialProtocol.RegDimMode, [b]));
        }

        if (allowedKeys.Contains(MultiProgSchemaBuilder.KeyDimmingLogic) &&
            snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyDimmingLogic, out var dimLogicVal) &&
            !string.IsNullOrWhiteSpace(dimLogicVal.StringValue))
        {
            chunks.Add((MultiProgSerialProtocol.RegDimLogic, [MultiProgRegisterCodec.EncodeDimmingLogic(dimLogicVal.StringValue)]));
        }

        if (allowedKeys.Contains(MultiProgSchemaBuilder.KeyFadeTimeS) &&
            snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyFadeTimeS, out var fadeVal) &&
            fadeVal.NumberValue is double fadeS)
        {
            chunks.Add((MultiProgSerialProtocol.RegFadeTime, [(byte)Math.Clamp((int)Math.Round(fadeS), 0, 255)]));
        }

        if (allowedKeys.Contains(MultiProgSchemaBuilder.KeyEolEnabled) &&
            snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyEolEnabled, out var eolVal) &&
            eolVal.BoolValue is bool eol)
        {
            chunks.Add((MultiProgSerialProtocol.RegEol, [eol ? (byte)1 : (byte)0]));
        }

        if (allowedKeys.Contains(MultiProgSchemaBuilder.KeyOtpIntTriggerC))
        {
            var triggerC = snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyOtpIntTriggerC, out var tVal) && tVal.NumberValue is double tv
                ? tv : 95.0;
            var recoveryC = snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyOtpIntRecoveryC, out var rVal) && rVal.NumberValue is double rv
                ? rv : 80.0;
            var deratedPct = snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyOtpIntDeratedPct, out var dVal) && dVal.NumberValue is double dv
                ? dv : 50.0;

            chunks.Add((
                MultiProgSerialProtocol.RegIntOtp,
                [
                    _codec.EncodeTemperatureToAd(triggerC),
                    _codec.EncodeTemperatureToAd(recoveryC),
                    (byte)Math.Clamp((int)Math.Round(deratedPct), 10, 100)
                ]));
        }

        return chunks;
    }

    private static void CommitJournaledWrite(
        IMultiProgNfcBridge bridge,
        string portId,
        int chipSpace,
        int startNfcAdr,
        List<(ushort Address, byte[] Data)> chunks,
        Action<CaptureDirection, string, string, string?>? logFrame,
        CancellationToken ct)
    {
        var nfcEnd = (uint)(chipSpace > 0 ? chipSpace : 2048);
        var startAdr = (uint)(startNfcAdr > 0 ? startNfcAdr : 1024);
        var backupAdr = nfcEnd - 76;
        var statusAdr = nfcEnd - 50;
        var clearFlagAdr = nfcEnd - 49;

        var initialStatus = ReadChecked(bridge, portId, statusAdr, 1, logFrame)[0];
        var journal = new List<byte[]>();

        if (initialStatus == StatusPendingApply || initialStatus == 0x00)
        {
            for (var slot = startAdr + 4; slot + 4 <= backupAdr && journal.Count < MaxJournalEntries; slot += 4)
            {
                ct.ThrowIfCancellationRequested();
                var existing = ReadChecked(bridge, portId, slot, 4, logFrame);
                if (IsAllZeroOrAllFf(existing))
                {
                    break;
                }

                journal.Add(existing);
            }
        }

        WriteAndVerify(bridge, portId, statusAdr, [StatusPendingApply], "journal status=0xCC", logFrame);

        var clearStart = startAdr + 4 + (uint)(journal.Count * 4);
        if (clearStart < backupAdr)
        {
            var clearLen = (int)Math.Min(12u, backupAdr - clearStart);
            if (clearLen > 0)
            {
                bridge.WriteBytes(clearStart, new byte[clearLen]);
            }
        }

        foreach (var (addr, data) in chunks)
        {
            ct.ThrowIfCancellationRequested();
            var entry = BuildJournalEntry(addr, data);
            var existingIdx = journal.FindIndex(e => e.Length >= 2 && e[0] == entry[0] && e[1] == entry[1]);

            uint slotAdr;
            if (existingIdx >= 0)
            {
                journal[existingIdx] = entry;
                slotAdr = startAdr + 4 + (uint)(existingIdx * 4);
            }
            else
            {
                if (journal.Count >= MaxJournalEntries)
                {
                    throw new InvalidOperationException("NFC write journal overflow (exceeded 250 entries).");
                }

                slotAdr = startAdr + 4 + (uint)(journal.Count * 4);
                if (slotAdr + 4 > backupAdr)
                {
                    throw new InvalidOperationException(
                        $"NFC write journal exhausted available EEPROM space at 0x{slotAdr:X4}.");
                }

                journal.Add(entry);
                if (slotAdr + 16 <= backupAdr)
                {
                    bridge.WriteBytes(slotAdr + 12, new byte[4]);
                }
            }

            WriteAndVerify(bridge, portId, slotAdr, entry, $"journal slot 0x{slotAdr:X4}", logFrame);
            WriteAndVerify(bridge, portId, addr, data, $"register 0x{addr:X4} (slot 0x{slotAdr:X4})", logFrame);
        }

        var count = checked((byte)journal.Count);
        WriteAndVerify(bridge, portId, startAdr, [count, count, count, count], $"journal count={count}", logFrame);
        bridge.WriteBytes(clearFlagAdr, [0x00]);
        WriteAndVerify(bridge, portId, statusAdr, [StatusPendingApply], "journal confirm status=0xCC", logFrame);
        bridge.WriteBytes(backupAdr, [0xFF, 0xFF, 0xFF, 0xFF]);

        logFrame?.Invoke(
            CaptureDirection.Info,
            portId,
            $"Committed NFC journal count={count} across {chunks.Count} register block(s) (status=0xCC).",
            null);
    }

    private static byte[] ReadNfcIdentity(
        IMultiProgNfcBridge bridge,
        string portId,
        Action<CaptureDirection, string, string, string?>? logFrame)
    {
        var identityBytes = ReadChecked(bridge, portId, MultiProgSerialProtocol.RegIdentity, 5, logFrame);
        if (identityBytes.Length >= 2 && (identityBytes[1] & 0xF0) == 0xF0)
        {
            var ext = ReadChecked(bridge, portId, MultiProgSerialProtocol.RegIdentityExt, 1, logFrame);
            if (ext.Length >= 1)
            {
                identityBytes = [.. identityBytes, ext[0]];
            }
        }

        return identityBytes;
    }

    private static byte[] ReadChecked(
        IMultiProgNfcBridge bridge,
        string portId,
        uint address,
        uint length,
        Action<CaptureDirection, string, string, string?>? logFrame)
    {
        var bytes = bridge.ReadBytes(address, length);
        logFrame?.Invoke(
            CaptureDirection.Rx,
            portId,
            $"NFC Read 0x{address:X4} ({length} B)",
            MultiProgSerialProtocol.FormatHex(bytes));
        return bytes;
    }

    private static void WriteAndVerify(
        IMultiProgNfcBridge bridge,
        string portId,
        uint address,
        byte[] data,
        string description,
        Action<CaptureDirection, string, string, string?>? logFrame)
    {
        bridge.WriteBytes(address, data);
        logFrame?.Invoke(
            CaptureDirection.Tx,
            portId,
            $"NFC Write 0x{address:X4} [{description}]",
            MultiProgSerialProtocol.FormatHex(data));

        var verify = bridge.ReadBytes(address, (uint)data.Length);
        if (!verify.AsSpan().SequenceEqual(data))
        {
            throw new InvalidOperationException(
                $"NFC write verification failed at 0x{address:X4} ({description}): expected [{MultiProgSerialProtocol.FormatHex(data)}], read [{MultiProgSerialProtocol.FormatHex(verify)}].");
        }
    }

    private static bool IsAllZeroOrAllFf(ReadOnlySpan<byte> slot)
    {
        if (slot.Length == 0)
        {
            return true;
        }

        var allZero = true;
        var allFf = true;
        for (var i = 0; i < slot.Length; i++)
        {
            if (slot[i] != 0x00)
            {
                allZero = false;
            }

            if (slot[i] != 0xFF)
            {
                allFf = false;
            }
        }

        return allZero || allFf;
    }
}
