using System.Globalization;
using System.Text;
using BlackLightProgrammer.Adapter.MultiProg.Mapping;
using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Adapter.MultiProg.Protocol;

public sealed record MultiProgWireFrame(byte Command, byte AddressLo, byte[] Payload);

public sealed class MultiProgSerialProtocol
{
    public const byte FrameStart = 0x3A;
    public const byte FrameCr = 0x0D;
    public const byte FrameLf = 0x0A;

    public const byte CmdVersionProbe = 0xF0;
    public const byte CmdSelectInterface = 0x21;
    public const byte CmdSessionExtended = 0xF9;
    public const byte CmdSetHighBank = 0x51;
    public const byte CmdReadLow = 0x35;
    public const byte CmdReadHigh = 0x55;
    public const byte CmdWriteLow = 0x37;
    public const byte CmdWriteHigh = 0x57;

    public const ushort RegUnlock = 0x0000;
    public const ushort RegIdentity = 0x000B;
    public const ushort RegChipMarker = 0x0010;
    public const ushort RegIdentityExt = 0x0011;
    public const ushort RegCpuChip = 0x0012;
    public const ushort RegOutputCurrentPct = 0x0020;
    public const ushort RegEol = 0x0026;
    public const ushort RegMinDim = 0x0027;
    public const ushort RegDimLogic = 0x0029;
    public const ushort RegIntOtp = 0x002C;
    public const ushort RegDimMode = 0x0034;
    public const ushort RegFadeTime = 0x003F;
    public const ushort RegWriteMarker = 0x00FE;

    private readonly MultiProgCatalogStore _catalog;
    private readonly MultiProgRegisterCodec _codec;

    public MultiProgSerialProtocol(MultiProgCatalogStore catalog)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _codec = new MultiProgRegisterCodec(catalog.IntTempTable);
    }

    public static byte ComputeChecksum(ReadOnlySpan<byte> bytes)
    {
        byte sum = 0;
        for (var i = 0; i < bytes.Length; i++)
        {
            sum = unchecked((byte)(sum + bytes[i]));
        }

        return sum;
    }

    public static byte[] BuildWriteFrame(byte command, ushort address, ReadOnlySpan<byte> payload)
    {
        var frame = new byte[4 + payload.Length + 3];
        frame[0] = FrameStart;
        frame[1] = command;
        frame[2] = (byte)(address & 0xFF);
        frame[3] = (byte)payload.Length;
        payload.CopyTo(frame.AsSpan(4));
        frame[^3] = ComputeChecksum(frame.AsSpan(1, 3 + payload.Length));
        frame[^2] = FrameCr;
        frame[^1] = FrameLf;
        return frame;
    }

    public static byte[] BuildReadFrame(byte command, ushort address, byte readLength)
    {
        Span<byte> lenPayload = [readLength];
        return BuildWriteFrame(command, address, lenPayload);
    }

    public static bool TryParseFrame(
        ReadOnlySpan<byte> rx,
        byte sentCommand,
        byte sentAddressLo,
        out MultiProgWireFrame? frame,
        out string error)
    {
        frame = null;
        if (rx.Length < 7)
        {
            error = $"Response too short ({rx.Length} B).";
            return false;
        }

        if (rx[0] != FrameStart || rx[^2] != FrameCr || rx[^1] != FrameLf)
        {
            error = "Invalid frame delimiter bytes (expected 0x3A ... 0x0D 0x0A).";
            return false;
        }

        var respCmd = rx[1];
        if (sentCommand != CmdSelectInterface &&
            sentCommand != CmdVersionProbe &&
            respCmd != unchecked((byte)(sentCommand + 1)))
        {
            error = $"Response command mismatch: expected 0x{sentCommand + 1:X2}, received 0x{respCmd:X2}.";
            return false;
        }

        var respAddrLo = rx[2];
        if (respAddrLo != sentAddressLo)
        {
            error = $"Response address mismatch: expected 0x{sentAddressLo:X2}, received 0x{respAddrLo:X2}.";
            return false;
        }

        var payloadLen = rx[3];
        if (rx.Length != 7 + payloadLen)
        {
            error = $"Response length mismatch: header LEN={payloadLen} (expected {7 + payloadLen} B), actual {rx.Length} B.";
            return false;
        }

        var expectedSum = ComputeChecksum(rx.Slice(1, 3 + payloadLen));
        var actualSum = rx[^3];
        if (expectedSum != actualSum)
        {
            error = $"Response checksum mismatch: expected 0x{expectedSum:X2}, received 0x{actualSum:X2}.";
            return false;
        }

        var payload = rx.Slice(4, payloadLen).ToArray();
        frame = new MultiProgWireFrame(respCmd, respAddrLo, payload);
        error = string.Empty;
        return true;
    }

    public async Task<DriverSnapshot> ReadDriverAsync(
        IMultiProgTransport transport,
        string? hintModelId,
        Action<CaptureDirection, string, string, string?>? logFrame,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(transport);

        if (!transport.IsOpen)
        {
            transport.Open();
        }

        var hadError = false;
        try
        {
            await OpenOnlineSessionAsync(transport, logFrame, ct).ConfigureAwait(false);

            var chipMarker = await ReadRegisterAsync(transport, RegChipMarker, 1, logFrame, ct).ConfigureAwait(false);
            if (chipMarker.Length == 0 || (chipMarker[0] != 0xB9 && chipMarker[0] != 0x72))
            {
                var got = chipMarker.Length > 0 ? $"0x{chipMarker[0]:X2}" : "<empty>";
                throw new InvalidOperationException($"Unexpected driver chip marker {got} (expected 0xB9 or 0x72).");
            }

            var cpuBytes = await ReadRegisterAsync(transport, RegCpuChip, 2, logFrame, ct).ConfigureAwait(false);
            var cpuChip = DecodeCpuChip(cpuBytes);

            var identityBytes = await ReadRegisterAsync(transport, RegIdentity, 5, logFrame, ct).ConfigureAwait(false);
            var identityHex = Convert.ToHexString(identityBytes).ToUpperInvariant();
            if (identityBytes.Length >= 2 && (identityBytes[1] & 0xF0) == 0xF0)
            {
                _ = await ReadRegisterAsync(transport, RegIdentityExt, 1, logFrame, ct).ConfigureAwait(false);
            }

            var catalogModel = _catalog.ResolveByIdentityHex(identityHex, hintModelId);
            if (catalogModel is null && !string.IsNullOrWhiteSpace(hintModelId))
            {
                _catalog.ByModelId.TryGetValue(hintModelId.Trim(), out catalogModel);
            }

            if (catalogModel is null)
            {
                throw new InvalidOperationException(
                    $"Unrecognized Inventronics driver hardware identity '{identityHex}' (CPU='{cpuChip}').");
            }

            var schema = MultiProgSchemaBuilder.BuildSchema(catalogModel);
            var values = schema.Parameters.ToDictionary(
                p => p.Key,
                p => p.DefaultValue,
                StringComparer.OrdinalIgnoreCase);

            values[MultiProgSchemaBuilder.KeyHardwareIdentityHex] = ParameterValue.FromReadOnly(identityHex);
            if (!string.IsNullOrWhiteSpace(cpuChip))
            {
                values[MultiProgSchemaBuilder.KeyCpuChip] = ParameterValue.FromReadOnly(cpuChip);
            }

            var curRaw = await ReadRegisterAsync(transport, RegOutputCurrentPct, 1, logFrame, ct).ConfigureAwait(false);
            if (curRaw.Length >= 1)
            {
                var currentMa = MultiProgRegisterCodec.DecodeCurrentMa(catalogModel, curRaw[0]);
                values[MultiProgSchemaBuilder.KeyOutputCurrentMa] = ParameterValue.FromNumber(currentMa);
                if (catalogModel.PowerW > 0 && currentMa > 0)
                {
                    var minV = values.TryGetValue("output_voltage_min_v", out var minVVal) && minVVal.NumberValue.HasValue
                        ? minVVal.NumberValue.Value
                        : 10.0;
                    var maxV = catalogModel.MaxVoltageV > 0 ? catalogModel.MaxVoltageV : 100.0;
                    var estV = Math.Clamp(Math.Round(catalogModel.PowerW / (currentMa / 1000.0), 1), minV, maxV);
                    values[MultiProgSchemaBuilder.KeyOutputVoltageV] = ParameterValue.FromNumber(estV);
                }
            }

            if (values.ContainsKey(MultiProgSchemaBuilder.KeyMinDimLevelPct))
            {
                var minDimRaw = await ReadRegisterAsync(transport, RegMinDim, 1, logFrame, ct).ConfigureAwait(false);
                if (minDimRaw.Length >= 1)
                {
                    values[MultiProgSchemaBuilder.KeyMinDimLevelPct] =
                        ParameterValue.FromNumber(Math.Clamp((int)minDimRaw[0], 1, 100));
                }
            }

            if (values.ContainsKey(MultiProgSchemaBuilder.KeyDimmingMode))
            {
                var dimModeRaw = await ReadRegisterAsync(transport, RegDimMode, 1, logFrame, ct).ConfigureAwait(false);
                if (dimModeRaw.Length >= 1)
                {
                    values[MultiProgSchemaBuilder.KeyDimmingMode] =
                        ParameterValue.FromEnum(MultiProgRegisterCodec.DecodeDimmingMode(dimModeRaw[0]));
                }
            }

            if (values.ContainsKey(MultiProgSchemaBuilder.KeyDimmingLogic))
            {
                var dimLogicRaw = await ReadRegisterAsync(transport, RegDimLogic, 1, logFrame, ct).ConfigureAwait(false);
                if (dimLogicRaw.Length >= 1)
                {
                    values[MultiProgSchemaBuilder.KeyDimmingLogic] =
                        ParameterValue.FromEnum(MultiProgRegisterCodec.DecodeDimmingLogic(dimLogicRaw[0]));
                }
            }

            if (values.ContainsKey(MultiProgSchemaBuilder.KeyFadeTimeS))
            {
                var fadeRaw = await ReadRegisterAsync(transport, RegFadeTime, 1, logFrame, ct).ConfigureAwait(false);
                if (fadeRaw.Length >= 1)
                {
                    values[MultiProgSchemaBuilder.KeyFadeTimeS] = ParameterValue.FromNumber(fadeRaw[0]);
                }
            }

            if (values.ContainsKey(MultiProgSchemaBuilder.KeyEolEnabled))
            {
                var eolRaw = await ReadRegisterAsync(transport, RegEol, 1, logFrame, ct).ConfigureAwait(false);
                if (eolRaw.Length >= 1)
                {
                    values[MultiProgSchemaBuilder.KeyEolEnabled] = ParameterValue.FromBool(eolRaw[0] != 0);
                }
            }

            if (values.ContainsKey(MultiProgSchemaBuilder.KeyOtpIntTriggerC))
            {
                var otpRaw = await ReadRegisterAsync(transport, RegIntOtp, 3, logFrame, ct).ConfigureAwait(false);
                if (otpRaw.Length >= 3)
                {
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
                ModelId: catalogModel.ModelId,
                ReportedHardwareModelId: catalogModel.ModelId,
                Values: values,
                IsFromLiveRead: true);
        }
        catch
        {
            hadError = true;
            throw;
        }
        finally
        {
            await CloseOnlineSessionBestEffortAsync(transport, hadError, logFrame).ConfigureAwait(false);
        }
    }

    public async Task WriteDriverAsync(
        IMultiProgTransport transport,
        MultiProgCatalogModel model,
        DriverSchema schema,
        DriverSnapshot snapshot,
        Action<CaptureDirection, string, string, string?>? logFrame,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(snapshot);

        if (!transport.IsOpen)
        {
            transport.Open();
        }

        var hadError = false;
        try
        {
            await OpenOnlineSessionAsync(transport, logFrame, ct).ConfigureAwait(false);

            var chipMarker = await ReadRegisterAsync(transport, RegChipMarker, 1, logFrame, ct).ConfigureAwait(false);
            if (chipMarker.Length == 0 || (chipMarker[0] != 0xB9 && chipMarker[0] != 0x72))
            {
                var got = chipMarker.Length > 0 ? $"0x{chipMarker[0]:X2}" : "<empty>";
                throw new InvalidOperationException($"Unexpected driver chip marker {got} before write.");
            }

            var identityBytes = await ReadRegisterAsync(transport, RegIdentity, 5, logFrame, ct).ConfigureAwait(false);
            var identityHex = Convert.ToHexString(identityBytes).ToUpperInvariant();
            if (!string.IsNullOrWhiteSpace(model.IdentityHex) &&
                !string.Equals(identityHex, model.IdentityHex, StringComparison.OrdinalIgnoreCase))
            {
                var attached = _catalog.ResolveByIdentityHex(identityHex);
                var attachedLabel = attached?.ModelId ?? identityHex;
                throw new InvalidOperationException(
                    $"Hardware identity mismatch before write: connected '{attachedLabel}' ({identityHex}) does not match selected '{model.ModelId}' ({model.IdentityHex}).");
            }

            // Unlock EEPROM and write-enable marker (0x00 = 0x3A, 0xFE = 0xFF).
            await WriteRegisterAsync(transport, RegUnlock, [0x3A], logFrame, ct).ConfigureAwait(false);
            await WriteRegisterAsync(transport, RegWriteMarker, [0xFF], logFrame, ct).ConfigureAwait(false);

            var allowedKeys = new HashSet<string>(schema.Parameters.Select(p => p.Key), StringComparer.OrdinalIgnoreCase);

            if (allowedKeys.Contains(MultiProgSchemaBuilder.KeyOutputCurrentMa) &&
                snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyOutputCurrentMa, out var curVal) &&
                curVal.NumberValue is double ma)
            {
                var pctByte = MultiProgRegisterCodec.EncodeCurrentPercent(model, ma);
                await WriteRegisterAsync(transport, RegOutputCurrentPct, [pctByte], logFrame, ct).ConfigureAwait(false);
            }

            if (allowedKeys.Contains(MultiProgSchemaBuilder.KeyMinDimLevelPct) &&
                snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyMinDimLevelPct, out var minDimVal) &&
                minDimVal.NumberValue is double minDim)
            {
                var b = (byte)Math.Clamp((int)Math.Round(minDim), 1, 100);
                await WriteRegisterAsync(transport, RegMinDim, [b], logFrame, ct).ConfigureAwait(false);
            }

            if (allowedKeys.Contains(MultiProgSchemaBuilder.KeyDimmingMode) &&
                snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyDimmingMode, out var dimModeVal) &&
                !string.IsNullOrWhiteSpace(dimModeVal.StringValue))
            {
                var b = MultiProgRegisterCodec.EncodeDimmingMode(dimModeVal.StringValue);
                await WriteRegisterAsync(transport, RegDimMode, [b], logFrame, ct).ConfigureAwait(false);
            }

            if (allowedKeys.Contains(MultiProgSchemaBuilder.KeyDimmingLogic) &&
                snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyDimmingLogic, out var dimLogicVal) &&
                !string.IsNullOrWhiteSpace(dimLogicVal.StringValue))
            {
                var b = MultiProgRegisterCodec.EncodeDimmingLogic(dimLogicVal.StringValue);
                await WriteRegisterAsync(transport, RegDimLogic, [b], logFrame, ct).ConfigureAwait(false);
            }

            if (allowedKeys.Contains(MultiProgSchemaBuilder.KeyFadeTimeS) &&
                snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyFadeTimeS, out var fadeVal) &&
                fadeVal.NumberValue is double fadeS)
            {
                var b = (byte)Math.Clamp((int)Math.Round(fadeS), 0, 255);
                await WriteRegisterAsync(transport, RegFadeTime, [b], logFrame, ct).ConfigureAwait(false);
            }

            if (allowedKeys.Contains(MultiProgSchemaBuilder.KeyEolEnabled) &&
                snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyEolEnabled, out var eolVal) &&
                eolVal.BoolValue is bool eol)
            {
                await WriteRegisterAsync(transport, RegEol, [eol ? (byte)1 : (byte)0], logFrame, ct).ConfigureAwait(false);
            }

            if (allowedKeys.Contains(MultiProgSchemaBuilder.KeyOtpIntTriggerC))
            {
                var triggerC = snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyOtpIntTriggerC, out var tVal) && tVal.NumberValue is double tv
                    ? tv : 95.0;
                var recoveryC = snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyOtpIntRecoveryC, out var rVal) && rVal.NumberValue is double rv
                    ? rv : 80.0;
                var deratedPct = snapshot.Values.TryGetValue(MultiProgSchemaBuilder.KeyOtpIntDeratedPct, out var dVal) && dVal.NumberValue is double dv
                    ? dv : 50.0;

                var otpBytes = new[]
                {
                    _codec.EncodeTemperatureToAd(triggerC),
                    _codec.EncodeTemperatureToAd(recoveryC),
                    (byte)Math.Clamp((int)Math.Round(deratedPct), 10, 100)
                };
                await WriteRegisterAsync(transport, RegIntOtp, otpBytes, logFrame, ct).ConfigureAwait(false);
            }
        }
        catch
        {
            hadError = true;
            throw;
        }
        finally
        {
            await CloseOnlineSessionBestEffortAsync(transport, hadError, logFrame).ConfigureAwait(false);
        }
    }

    private async Task OpenOnlineSessionAsync(
        IMultiProgTransport transport,
        Action<CaptureDirection, string, string, string?>? logFrame,
        CancellationToken ct)
    {
        var verPayload = await TransactAsync(
            transport,
            CmdVersionProbe,
            0x0000,
            [0xF0],
            isRead: false,
            logFrame,
            ct).ConfigureAwait(false);

        var prgVersion = verPayload.Length > 0 ? verPayload[0] : (byte)0;

        try
        {
            _ = await TransactAsync(
                transport,
                CmdSelectInterface,
                0x0000,
                [0x03],
                isRead: false,
                logFrame,
                ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            // Legacy programmer revision fallback (0x01) seen in CDC.FrmCDC.readState_Task
            _ = await TransactAsync(
                transport,
                CmdSelectInterface,
                0x0000,
                [0x01],
                isRead: false,
                logFrame,
                ct).ConfigureAwait(false);
        }

        if (prgVersion >= 165)
        {
            _ = await TransactAsync(
                transport,
                CmdSessionExtended,
                0x0000,
                [0x00],
                isRead: false,
                logFrame,
                ct).ConfigureAwait(false);
        }
    }

    private async Task CloseOnlineSessionBestEffortAsync(
        IMultiProgTransport transport,
        bool hadError,
        Action<CaptureDirection, string, string, string?>? logFrame)
    {
        try
        {
            var closeFrame = hadError
                ? BuildWriteFrame(CmdSelectInterface, 0x0000, [0x02])
                : BuildWriteFrame(CmdVersionProbe, 0x0000, [0x01]);

            transport.Write(closeFrame);
            logFrame?.Invoke(
                CaptureDirection.Tx,
                transport.PortName,
                hadError ? "Close session (error end)" : "Close session (end line)",
                FormatHex(closeFrame));
            await Task.Delay(hadError ? 200 : 50).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort close frame.
        }
    }

    private async Task<byte[]> ReadRegisterAsync(
        IMultiProgTransport transport,
        ushort address,
        byte byteCount,
        Action<CaptureDirection, string, string, string?>? logFrame,
        CancellationToken ct)
    {
        var isHigh = address > 0xFF;
        if (isHigh)
        {
            await TransactAsync(
                transport,
                CmdSetHighBank,
                0x0000,
                [(byte)(address >> 8)],
                isRead: false,
                logFrame,
                ct).ConfigureAwait(false);
        }

        var cmd = isHigh ? CmdReadHigh : CmdReadLow;
        return await TransactAsync(
            transport,
            cmd,
            address,
            [byteCount],
            isRead: true,
            logFrame,
            ct).ConfigureAwait(false);
    }

    private async Task WriteRegisterAsync(
        IMultiProgTransport transport,
        ushort address,
        byte[] data,
        Action<CaptureDirection, string, string, string?>? logFrame,
        CancellationToken ct)
    {
        var isHigh = address > 0xFF;
        if (isHigh)
        {
            await TransactAsync(
                transport,
                CmdSetHighBank,
                0x0000,
                [(byte)(address >> 8)],
                isRead: false,
                logFrame,
                ct).ConfigureAwait(false);
        }

        var cmd = isHigh ? CmdWriteHigh : CmdWriteLow;
        _ = await TransactAsync(
            transport,
            cmd,
            address,
            data,
            isRead: false,
            logFrame,
            ct).ConfigureAwait(false);
    }

    private static Task<byte[]> TransactAsync(
        IMultiProgTransport transport,
        byte command,
        ushort address,
        byte[] payloadOrCount,
        bool isRead,
        Action<CaptureDirection, string, string, string?>? logFrame,
        CancellationToken ct)
    {
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();

            var tx = isRead
                ? BuildReadFrame(command, address, payloadOrCount[0])
                : BuildWriteFrame(command, address, payloadOrCount);

            transport.DiscardInBuffer();
            transport.Write(tx);
            logFrame?.Invoke(
                CaptureDirection.Tx,
                transport.PortName,
                $"{(isRead ? "Read" : "Write")} cmd=0x{command:X2} addr=0x{address:X4} len={payloadOrCount.Length}",
                FormatHex(tx));

            var rx = ReadFrameBytes(transport, timeoutMs: 3300, ct);
            var expectsIncrementedCommand =
                command != CmdSelectInterface &&
                command != CmdVersionProbe &&
                command != CmdSessionExtended;

            if (expectsIncrementedCommand && rx.AsSpan().SequenceEqual(tx))
            {
                logFrame?.Invoke(
                    CaptureDirection.Info,
                    transport.PortName,
                    $"RX half-duplex echo skipped cmd=0x{command:X2} ({rx.Length} B)",
                    FormatHex(rx));

                rx = ReadFrameBytes(transport, timeoutMs: 3300, ct);
            }

            logFrame?.Invoke(
                CaptureDirection.Rx,
                transport.PortName,
                $"RX cmd=0x{(rx.Length > 1 ? rx[1] : 0):X2} ({rx.Length} B)",
                FormatHex(rx));

            if (!TryParseFrame(rx, command, (byte)(address & 0xFF), out var parsed, out var err) || parsed is null)
            {
                throw new InvalidOperationException($"PRG-MUL2 protocol error on cmd=0x{command:X2} addr=0x{address:X4}: {err}");
            }

            return parsed.Payload;
        }, ct);
    }

    private static byte[] ReadFrameBytes(IMultiProgTransport transport, int timeoutMs, CancellationToken ct)
    {
        var buffer = new List<byte>(32);
        var started = false;
        var deadline = Environment.TickCount64 + timeoutMs;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var remaining = (int)(deadline - Environment.TickCount64);
            if (remaining <= 0)
            {
                throw new TimeoutException($"Timed out waiting for PRG-MUL2 response after {timeoutMs} ms.");
            }

            int b;
            try
            {
                b = transport.ReadByteWithTimeout(remaining);
            }
            catch (TimeoutException)
            {
                throw new TimeoutException($"Timed out waiting for PRG-MUL2 response after {timeoutMs} ms.");
            }

            if (b < 0)
            {
                throw new TimeoutException("Unexpected end of stream reading PRG-MUL2 response.");
            }

            var byteVal = (byte)b;
            if (!started)
            {
                if (byteVal == FrameStart)
                {
                    started = true;
                    buffer.Add(byteVal);
                }

                continue;
            }

            buffer.Add(byteVal);
            if (buffer.Count >= 7 &&
                buffer[^2] == FrameCr &&
                buffer[^1] == FrameLf &&
                buffer.Count >= 7 + buffer[3])
            {
                return buffer.ToArray();
            }

            if (buffer.Count > 512)
            {
                throw new InvalidOperationException("PRG-MUL2 response exceeded maximum frame size.");
            }
        }
    }

    private static string DecodeCpuChip(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return string.Empty;
        }

        var printable = bytes.All(b => b is >= 0x20 and <= 0x7E);
        return printable
            ? Encoding.ASCII.GetString(bytes).Trim()
            : Convert.ToHexString(bytes).ToUpperInvariant();
    }

    private static string FormatHex(ReadOnlySpan<byte> bytes) =>
        BitConverter.ToString(bytes.ToArray()).Replace('-', ' ');
}
