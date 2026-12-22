using System.Buffers.Binary;
using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using BlackLightProgrammer.Adapter.Tridonic.Catalog;
using BlackLightProgrammer.Adapter.Tridonic.Codec;
using BlackLightProgrammer.Adapter.Tridonic.Mapping;
using BlackLightProgrammer.Adapter.Tridonic.Runtime;
using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Adapter.Tridonic.Protocol;

internal sealed class TridonicNfcProtocol
{
    public const uint BlockCapabilityContainer = 0x0000;
    public const uint BlockNdefStart = 0x0001;
    public const uint BlockNdefCount = 5;
    public const uint BlockTrdshStart = 0x0006;
    public const uint BlockTrdshCount = 2;
    public const uint BlockDeviceDataStart = 0x0008;
    public const uint BlockDeviceDataCount = 6;
    public const uint DefaultTransferBufferStartBlock = 0x0040;
    public const int DefaultPollDelayMs = 250;

    private readonly TridonicVendorRuntime _runtime;
    private readonly TridonicCatalogStore _catalog;
    private readonly TridonicTrgfCodec _trgfCodec;
    private readonly Type _headerBlockReaderType;
    private readonly Type _nfcReaderType;
    private readonly Type _cFileInfoBaseType;

    public TridonicNfcProtocol(
        TridonicVendorRuntime runtime,
        TridonicCatalogStore catalog,
        TridonicTrgfCodec trgfCodec)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _trgfCodec = trgfCodec ?? throw new ArgumentNullException(nameof(trgfCodec));

        _headerBlockReaderType = _runtime.GetRequiredType(
            _runtime.CommonCompanionSuiteAssembly,
            "Common.CompanionSuite.BusinessLogic.BlockExtractor.HeaderBlockReader");
        _nfcReaderType = _runtime.GetRequiredType(
            _runtime.CommonCompanionSuiteAssembly,
            "Common.CompanionSuite.FileHandling.Interfaces.NFCReader");
        _cFileInfoBaseType = _runtime.GetRequiredType(
            _runtime.ViewModelsDeviceDataAgentAssembly,
            "ViewModelsDeviceDataAgent.cFileInfoBase");
    }

    public Task<DriverPresenceProbeResult> ProbeDriverPresenceAsync(
        ITridonicNfcBridge bridge,
        string? expectedModelId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var identity = TryReadTagIdentity(bridge, capture: null, out _);
                if (identity is null)
                {
                    return new DriverPresenceProbeResult(
                        IsPresent: false,
                        BrandId: "tridonic",
                        ModelId: null,
                        UniqueId: null,
                        RecommendedPollDelayMs: DefaultPollDelayMs);
                }

                return new DriverPresenceProbeResult(
                    IsPresent: true,
                    BrandId: "tridonic",
                    ModelId: identity.Model.ModelId,
                    UniqueId: identity.TagUidHex,
                    RecommendedPollDelayMs: DefaultPollDelayMs);
            }
            catch
            {
                return new DriverPresenceProbeResult(
                    IsPresent: false,
                    BrandId: "tridonic",
                    ModelId: null,
                    UniqueId: null,
                    RecommendedPollDelayMs: DefaultPollDelayMs);
            }
        }, ct);
    }

    public Task<(DriverSnapshot Snapshot, DriverSchema Schema)> ReadDriverAsync(
        ITridonicNfcBridge bridge,
        Action<CaptureDirection, string, string, string?>? capture,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var identity = TryReadTagIdentity(bridge, capture, out var errorReason);
            if (identity is null)
            {
                throw new InvalidOperationException(
                    errorReason ?? "No Tridonic NFC driver detected on the FEIG reader pad.");
            }

            var resolved = _catalog.ResolveDeviceData(identity.Model, _trgfCodec);
            var schema = TridonicSchemaMapper.BuildSchema(
                identity.Model,
                resolved.DeviceDataVm,
                resolved.SchemaSource,
                identity.FirmwareVersion);
            var snapshot = TridonicSchemaMapper.BuildSnapshotFromDeviceData(
                identity.Model,
                schema,
                resolved.DeviceDataVm,
                identity,
                isFromLiveRead: true);

            // Best-effort read of the active transfer buffer to hydrate live output current (and log hex).
            try
            {
                var readBlockCount = (uint)Math.Clamp(identity.TransferBufferLengthBlocks, 4, 16);
                var tbBytes = bridge.ReadBlocks(identity.TagUidHex, (uint)identity.TransferBufferStartBlock, readBlockCount);
                capture?.Invoke(
                    CaptureDirection.Rx,
                    TransportKind.FeigNfc.ToString(),
                    $"Read TransferBuffer 0x{identity.TransferBufferStartBlock:X4} ({readBlockCount} blocks, {tbBytes.Length} B)",
                    FormatHex(tbBytes));

                var updatedValues = new Dictionary<string, ParameterValue>(snapshot.Values, StringComparer.Ordinal);
                if (TryExtractLedCurrentMa(tbBytes, out var liveCurrentMa))
                {
                    var currentDesc = schema.Parameters.FirstOrDefault(p =>
                        string.Equals(p.Key, TridonicSchemaMapper.KeyOutputCurrentMa, StringComparison.OrdinalIgnoreCase));
                    if (currentDesc is not null && !currentDesc.ReadOnly)
                    {
                        var val = liveCurrentMa;
                        if (currentDesc.Min.HasValue && currentDesc.Max.HasValue)
                        {
                            val = Math.Clamp(val, currentDesc.Min.Value, currentDesc.Max.Value);
                        }

                        updatedValues[TridonicSchemaMapper.KeyOutputCurrentMa] = ParameterValue.FromNumber(val);
                    }
                }

                snapshot = snapshot with { Values = updatedValues };
            }
            catch (Exception ex)
            {
                capture?.Invoke(
                    CaptureDirection.Info,
                    TransportKind.FeigNfc.ToString(),
                    $"TransferBuffer readout skipped: {ex.Message}",
                    null);
            }

            bridge.SignalSuccess();
            return (snapshot, schema);
        }, ct);
    }

    public Task WriteDriverAsync(
        ITridonicNfcBridge bridge,
        TridonicCatalogModel expectedModel,
        DriverSchema schema,
        DriverSnapshot snapshot,
        Action<CaptureDirection, string, string, string?>? capture,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(bridge);
        ArgumentNullException.ThrowIfNull(expectedModel);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(snapshot);

        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var identity = TryReadTagIdentity(bridge, capture, out var errorReason);
            if (identity is null)
            {
                bridge.SignalError();
                throw new InvalidOperationException(
                    errorReason ?? "No Tridonic NFC driver detected on the FEIG reader pad.");
            }

            if (!string.Equals(identity.Model.ModelId, expectedModel.ModelId, StringComparison.OrdinalIgnoreCase) &&
                identity.Gtin != expectedModel.Gtin)
            {
                bridge.SignalError();
                throw new InvalidOperationException(
                    $"Model mismatch: expected '{expectedModel.ModelName}' ({expectedModel.ModelId}), " +
                    $"but tag reports '{identity.Model.ModelName}' ({identity.Model.ModelId}, GTIN {identity.Gtin}).");
            }

            var resolved = _catalog.ResolveDeviceData(identity.Model, _trgfCodec);
            var vmClone = _catalog.CloneDeviceDataVm(resolved.DeviceDataVm);
            TridonicSchemaMapper.ApplySnapshotToDeviceData(vmClone, schema, snapshot, identity.FirmwareVersion);

            var payload = BuildTransferBufferPayload(vmClone, identity, capture);
            if (payload.Length == 0)
            {
                bridge.SignalError();
                throw new InvalidOperationException("Tridonic NFC encoder produced an empty write payload.");
            }

            var paddedPayload = payload;
            if (paddedPayload.Length % 4 != 0)
            {
                paddedPayload = new byte[((paddedPayload.Length + 3) / 4) * 4];
                Array.Copy(payload, paddedPayload, payload.Length);
            }

            var isPwm = identity.NfcType is 4 or 5;
            try
            {
                if (isPwm)
                {
                    bridge.UnlockPwm(identity.TagUidHex);
                }

                var startBlock = (uint)identity.TransferBufferStartBlock;
                capture?.Invoke(
                    CaptureDirection.Tx,
                    TransportKind.FeigNfc.ToString(),
                    $"Write TransferBuffer 0x{startBlock:X4} ({paddedPayload.Length / 4} blocks, {paddedPayload.Length} B)",
                    FormatHex(paddedPayload));
                bridge.WriteBlocks(identity.TagUidHex, startBlock, paddedPayload);

                // Mandatory byte-for-byte readback verification.
                var verifyBlocks = (uint)(paddedPayload.Length / 4);
                var readback = bridge.ReadBlocks(identity.TagUidHex, startBlock, verifyBlocks);
                capture?.Invoke(
                    CaptureDirection.Rx,
                    TransportKind.FeigNfc.ToString(),
                    $"Verify TransferBuffer 0x{startBlock:X4} ({verifyBlocks} blocks, {readback.Length} B)",
                    FormatHex(readback));

                if (readback.Length < paddedPayload.Length ||
                    !readback.AsSpan(0, paddedPayload.Length).SequenceEqual(paddedPayload))
                {
                    bridge.SignalError();
                    throw new InvalidOperationException(
                        $"Readback verification mismatch at block 0x{startBlock:X4}. " +
                        $"Expected {FormatHex(paddedPayload)}, got {FormatHex(readback)}.");
                }
            }
            finally
            {
                if (isPwm)
                {
                    try
                    {
                        bridge.LockPwm();
                    }
                    catch
                    {
                        // Ignore best-effort lock cleanup.
                    }
                }
            }

            bridge.SignalSuccess();
        }, ct);
    }

    internal TridonicTagIdentityInfo? TryReadTagIdentity(
        ITridonicNfcBridge bridge,
        Action<CaptureDirection, string, string, string?>? capture,
        out string? errorReason)
    {
        errorReason = null;
        var tags = bridge.InventoryTags();
        if (tags.Count == 0)
        {
            errorReason = "No NFC driver tag detected on the FEIG reader pad.";
            return null;
        }

        if (tags.Count > 1)
        {
            errorReason = $"Multiple NFC tags detected ({tags.Count}). Place only one Tridonic driver on the reader pad.";
            return null;
        }

        var uid = tags[0];

        // 1. Capability Container (block 0x0000)
        var cc = bridge.ReadBlocks(uid, BlockCapabilityContainer, 1);
        capture?.Invoke(
            CaptureDirection.Rx,
            TransportKind.FeigNfc.ToString(),
            $"Read CC 0x{BlockCapabilityContainer:X4} (uid={uid})",
            FormatHex(cc));

        // 2. NDEF URI (blocks 0x0001..0x0005) — deterministic Stage 2 Tridonic brand signature!
        var ndef = bridge.ReadBlocks(uid, BlockNdefStart, BlockNdefCount);
        var ndefAscii = System.Text.Encoding.ASCII.GetString(ndef);
        if (!ndefAscii.Contains("tridonic.com", StringComparison.OrdinalIgnoreCase))
        {
            capture?.Invoke(
                CaptureDirection.Info,
                TransportKind.FeigNfc.ToString(),
                $"Non-Tridonic NDEF signature on tag {uid} — skipping.",
                FormatHex(ndef));
            errorReason = $"Tag '{uid}' is not a Tridonic NFC driver (missing tridonic.com NDEF signature).";
            return null;
        }

        // 3. TRDSH header (blocks 0x0006..0x0007)
        var trdsh = bridge.ReadBlocks(uid, BlockTrdshStart, BlockTrdshCount);
        capture?.Invoke(
            CaptureDirection.Rx,
            TransportKind.FeigNfc.ToString(),
            $"Read TRDSH 0x{BlockTrdshStart:X4}",
            FormatHex(trdsh));

        var headerLayoutVersion = trdsh.Length > 0 ? trdsh[0] : 0;
        var transferBufferLenBlocks = trdsh.Length > 1 && trdsh[1] >= 4 ? trdsh[1] / 4 : 4;
        var blockLayoutVersion = trdsh.Length > 5 ? trdsh[5] : 0;
        var nfcTypeByte = trdsh.Length > 6 ? trdsh[6] : 3;

        // 4. Device Data block (blocks 0x0008..0x000D)
        var devData = bridge.ReadBlocks(uid, BlockDeviceDataStart, BlockDeviceDataCount);
        capture?.Invoke(
            CaptureDirection.Rx,
            TransportKind.FeigNfc.ToString(),
            $"Read DeviceData 0x{BlockDeviceDataStart:X4}",
            FormatHex(devData));

        var gtin = Convert.ToUInt64(_headerBlockReaderType.GetMethod("GetGTIN")!.Invoke(null, [devData, 1]) ?? 0UL);
        var fwStr = _headerBlockReaderType.GetMethod("GetFirmwareVersion")!.Invoke(null, [devData, 1])?.ToString()?.Trim() ?? string.Empty;
        var hwStr = _headerBlockReaderType.GetMethod("GetHardwareVersion")!.Invoke(null, [devData, 1])?.ToString()?.Trim() ?? string.Empty;
        var batch = _headerBlockReaderType.GetMethod("GetBatch")!.Invoke(null, [devData, 1])?.ToString()?.Trim() ?? string.Empty;
        var serial = _headerBlockReaderType.GetMethod("GetSerial")!.Invoke(null, [devData, 1])?.ToString()?.Trim() ?? string.Empty;

        var model = _catalog.TryFindByGtin(gtin);
        if (model is null)
        {
            errorReason = $"Unrecognized Tridonic driver GTIN '{gtin}' (tag {uid}).";
            return null;
        }

        // Verified against real Wireshark capture: legacy header/block layout (0/0) uses isNFCDriverOverV318=false.
        var isOverV318 = headerLayoutVersion >= 3 || IsVersionAtLeast(fwStr, 3, 18);

        return new TridonicTagIdentityInfo(
            TagUidHex: uid,
            Gtin: gtin,
            FirmwareVersion: fwStr,
            HardwareVersion: hwStr,
            Batch: batch,
            SerialNumber: serial,
            NfcType: model.NfcType > 0 ? model.NfcType : nfcTypeByte,
            HeaderLayoutVersion: headerLayoutVersion,
            BlockLayoutVersion: blockLayoutVersion,
            TransferBufferStartBlock: (int)DefaultTransferBufferStartBlock,
            TransferBufferLengthBlocks: transferBufferLenBlocks,
            IsOverV318: isOverV318,
            Model: model);
    }

    internal byte[] BuildTransferBufferPayload(
        object deviceDataVm,
        TridonicTagIdentityInfo identity,
        Action<CaptureDirection, string, string, string?>? capture)
    {
        var fwObj = TridonicSchemaMapper.SelectFirmwareVersion(deviceDataVm, identity.FirmwareVersion)
            ?? throw new InvalidOperationException("No compatible NFC firmware definition found for this Tridonic model.");

        var listType = typeof(List<>).MakeGenericType(_cFileInfoBaseType);
        var fileInfoList = (IList)Activator.CreateInstance(listType)!;
        var ctor = _nfcReaderType.GetConstructors().First();
        var reader = ctor.Invoke([deviceDataVm, fileInfoList, TridonicSchemaMapper.NfcInterfaceId, fwObj, identity.IsOverV318, null, null])!;
        var rc = Convert.ToInt32(_nfcReaderType.GetMethod("Read")!.Invoke(reader, null) ?? 0);
        if (fileInfoList.Count == 0)
        {
            throw new InvalidOperationException($"Tridonic NFCReader.Read() returned no writable blocks (rc={rc}).");
        }

        var cfi = fileInfoList[0]!;
        var queue = _cFileInfoBaseType.GetProperty("dsData")?.GetValue(cfi) as IEnumerable
            ?? throw new InvalidOperationException("Tridonic NFCReader returned empty dsData queue.");

        var payload = new List<byte>(64);
        foreach (var ds in queue)
        {
            if (ds is null)
            {
                continue;
            }

            if (ds.GetType().GetProperty("bRawWrite")?.GetValue(ds) is byte[] raw && raw.Length > 0)
            {
                payload.AddRange(raw);
            }
        }

        capture?.Invoke(
            CaptureDirection.Info,
            TransportKind.FeigNfc.ToString(),
            $"Encoded Tridonic TransferBuffer (isOverV318={identity.IsOverV318}, rc={rc}, {payload.Count} B)",
            FormatHex(payload.ToArray()));
        return payload.ToArray();
    }

    internal static bool TryExtractLedCurrentMa(byte[] transferBuffer, out double currentMa)
    {
        currentMa = 0;
        if (transferBuffer.Length < 8 || transferBuffer[2] != 0x4C || transferBuffer[3] != 0x4D)
        {
            return false;
        }

        // Tridonic TransferBuffer TLV layout after header ("LM" at offset 2..3):
        // Each record is [blockLen:u8][blockId:u8][payload...(blockLen-2)].
        // e.g. 01 01 4C 4D | 03 15 04 | 04 01 F4 01 | 04 16 9A 13 00 -> blockId=0x01, LE u16 0x01F4 = 500 mA.
        var pos = 4;
        while (pos + 2 <= transferBuffer.Length)
        {
            int blockLen = transferBuffer[pos];
            var blockId = transferBuffer[pos + 1];
            if (blockLen < 2 || pos + blockLen > transferBuffer.Length)
            {
                break;
            }

            if (blockId == 0x16)
            {
                break;
            }

            if (blockId == 0x01 && blockLen >= 4)
            {
                var rawMa = BinaryPrimitives.ReadUInt16LittleEndian(transferBuffer.AsSpan(pos + 2, 2));
                if (rawMa is >= 50 and <= 5000)
                {
                    currentMa = rawMa;
                    return true;
                }
            }

            pos += blockLen;
        }

        return false;
    }

    private static bool IsVersionAtLeast(string versionStr, int reqMajor, int reqMinor)
    {
        if (string.IsNullOrWhiteSpace(versionStr))
        {
            return false;
        }

        var parts = versionStr.Split('.');
        if (parts.Length >= 2 &&
            int.TryParse(parts[0], out var major) &&
            int.TryParse(parts[1], out var minor))
        {
            // Note: HeaderBlockReader returns major.minor.patch; guard bogus values > 20.
            if (major > 20)
            {
                return false;
            }

            return major > reqMajor || (major == reqMajor && minor >= reqMinor);
        }

        return false;
    }

    private static string FormatHex(byte[] bytes) =>
        bytes.Length == 0 ? string.Empty : BitConverter.ToString(bytes).Replace("-", " ");
}
