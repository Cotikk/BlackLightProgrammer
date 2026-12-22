using System.Collections;
using System.Reflection;
using BlackLightProgrammer.Adapter.Tridonic.Runtime;
using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Adapter.Tridonic.Protocol;

internal sealed class TridonicFeigNfcBridge : ITridonicNfcBridge
{
    private readonly TridonicVendorRuntime _runtime;
    private readonly SemaphoreSlim _sync = new(1, 1);

    private object? _readerObj;
    private object? _tagCmds;
    private object? _configs;
    private object? _signals;
    private bool _isConnected;
    private bool _disposed;

    public TridonicFeigNfcBridge(TridonicVendorRuntime runtime)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
    }

    public IReadOnlyList<DevicePortInfo> DiscoverReaders()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _sync.Wait();
        try
        {
            var reader = EnsureReaderLocked();
            reader.GetType().GetMethod("Scan", Type.EmptyTypes)?.Invoke(reader, null);

            var list = new List<DevicePortInfo>();
            var devices = ExtractNfcDevices(reader);
            foreach (var (_, name, serial) in devices)
            {
                var id = !string.IsNullOrWhiteSpace(serial) ? serial : name;
                var display = string.IsNullOrWhiteSpace(name) ? $"FEIG NFC ({id})" : $"{name} ({id})";
                list.Add(new DevicePortInfo(
                    PortId: id,
                    DisplayName: display,
                    Kind: TransportKind.FeigNfc,
                    VidPid: "VID_0AB1",
                    HardwareDescription: string.IsNullOrWhiteSpace(name) ? "FEIG NFC Reader" : name,
                    SuggestedBrandId: null));
            }

            return list;
        }
        catch
        {
            return Array.Empty<DevicePortInfo>();
        }
        finally
        {
            _sync.Release();
        }
    }

    public void ConnectReader(string portId, Action<string>? log = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(portId);
        ObjectDisposedException.ThrowIf(_disposed, this);

        _sync.Wait();
        try
        {
            DisconnectReaderLocked();

            var reader = EnsureReaderLocked();
            var rType = reader.GetType();
            rType.GetMethod("Scan", Type.EmptyTypes)?.Invoke(reader, null);

            var devices = ExtractNfcDevices(reader);
            (uint AntennaId, string Name, string Serial)? chosen = null;
            var trimmed = portId.Trim();

            foreach (var dev in devices)
            {
                if (string.Equals(dev.Serial, trimmed, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(dev.Name, trimmed, StringComparison.OrdinalIgnoreCase) ||
                    dev.Name.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    chosen = dev;
                    break;
                }
            }

            // Fallback when Windows WMI discovered FEIG-USB-0 before FEDM assigned the serial ID.
            chosen ??= devices.Count > 0 ? devices[0] : null;
            if (chosen is null)
            {
                throw new InvalidOperationException(
                    $"FEIG NFC reader '{portId}' was not found. Reconnect the USB cable and click Refresh.");
            }

            rType.GetMethod("SetConnector", [typeof(uint)])?.Invoke(reader, [chosen.Value.AntennaId]);
            var connectStr = rType.GetMethod("Connect", Type.EmptyTypes)?.Invoke(reader, null)?.ToString() ?? string.Empty;
            log?.Invoke($"Tridonic FEIG reader connected: {chosen.Value.Name} ({connectStr}).");

            // TridonicReader implements IConnectedAntena directly.
            var tagCmdType = _runtime.GetRequiredType(_runtime.TridonicNfcServicesAssembly, "TridonicNfcServices.Reader.TagCommands");
            var cfgType = _runtime.GetRequiredType(_runtime.TridonicNfcServicesAssembly, "TridonicNfcServices.Reader.Configurations");
            var sigType = _runtime.GetRequiredType(_runtime.TridonicNfcServicesAssembly, "TridonicNfcServices.Reader.Signals");

            _tagCmds = Activator.CreateInstance(tagCmdType, reader);
            _configs = Activator.CreateInstance(cfgType, reader);
            _signals = Activator.CreateInstance(sigType, reader);

            // Apply standard CPR30 configuration (non-persistent) matching companionSUITE.
            if (_configs is not null &&
                (string.IsNullOrWhiteSpace(chosen.Value.Name) ||
                 chosen.Value.Name.Contains("CPR", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    _configs.GetType().GetMethod("Setup_CPR30", [typeof(bool)])?.Invoke(_configs, [false]);
                    log?.Invoke("Applied FEIG CPR30 ISO 15693 RF configuration.");
                }
                catch (Exception ex)
                {
                    log?.Invoke($"CPR30 configuration warning: {ex.InnerException?.Message ?? ex.Message}");
                }
            }

            _isConnected = true;
        }
        finally
        {
            _sync.Release();
        }
    }

    public void DisconnectReader()
    {
        if (_disposed)
        {
            return;
        }

        _sync.Wait();
        try
        {
            DisconnectReaderLocked();
        }
        finally
        {
            _sync.Release();
        }
    }

    public IReadOnlyList<string> InventoryTags()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _sync.Wait();
        try
        {
            EnsureConnectedLocked();
            var invMethod = _tagCmds!.GetType().GetMethod("Inventory", Type.EmptyTypes)
                ?? throw new MissingMethodException("TagCommands.Inventory()");
            var raw = invMethod.Invoke(_tagCmds, null)?.ToString();

            // TagCommands.Inventory() populates field `Driver` (Dictionary<ushort, ValueTuple<byte[], string, int, string>>)
            // where Item2 is tagItem.iddToHexString(); the return string is only status text.
            var driverField = _tagCmds.GetType().GetField("Driver", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (driverField is not null)
            {
                var driverObj = driverField.GetValue(_tagCmds);
                if (driverObj is IDictionary dict)
                {
                    var uids = new List<string>();
                    foreach (DictionaryEntry entry in dict)
                    {
                        var val = entry.Value;
                        if (val is null)
                        {
                            continue;
                        }

                        var item2 = val.GetType().GetField("Item2")?.GetValue(val)?.ToString()?.Trim().ToUpperInvariant();
                        if (!string.IsNullOrWhiteSpace(item2) && item2.Length >= 8 && item2.All(Uri.IsHexDigit))
                        {
                            uids.Add(item2);
                        }
                    }

                    if (uids.Count > 0)
                    {
                        return uids.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    }
                }

                // Fallback to DriverTag (Dictionary<ushort, FEDM.TagItem>) if Driver was empty.
                var driverTagField = _tagCmds.GetType().GetField("DriverTag", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (driverTagField?.GetValue(_tagCmds) is IDictionary tagDict)
                {
                    var uids = new List<string>();
                    foreach (DictionaryEntry entry in tagDict)
                    {
                        var tagItem = entry.Value;
                        if (tagItem is null)
                        {
                            continue;
                        }

                        var uid = tagItem.GetType().GetMethod("iddToHexString", Type.EmptyTypes)?.Invoke(tagItem, null)?.ToString()?.Trim().ToUpperInvariant();
                        if (!string.IsNullOrWhiteSpace(uid) && uid.Length >= 8 && uid.All(Uri.IsHexDigit))
                        {
                            uids.Add(uid);
                        }
                    }

                    return uids.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                }

                return Array.Empty<string>();
            }

            if (string.IsNullOrWhiteSpace(raw))
            {
                return Array.Empty<string>();
            }

            return raw.Split([';', ',', '\r', '\n', ' '], StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim().ToUpperInvariant())
                .Where(s => s.Length >= 8 && s.All(Uri.IsHexDigit))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            var msg = tie.InnerException.Message;
            if (msg.Contains("no tag", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("empty", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("not selected", StringComparison.OrdinalIgnoreCase))
            {
                return Array.Empty<string>();
            }

            throw new InvalidOperationException($"FEIG NFC inventory failed: {msg}", tie.InnerException);
        }
        finally
        {
            _sync.Release();
        }
    }

    public byte[] ReadBlocks(string tagUidHex, uint startBlock, uint blockCount)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tagUidHex);
        ObjectDisposedException.ThrowIf(_disposed, this);

        _sync.Wait();
        try
        {
            EnsureConnectedLocked();
            var method = _tagCmds!.GetType().GetMethod("TransparentReadTag", [typeof(uint), typeof(uint), typeof(string)])
                ?? throw new MissingMethodException("TagCommands.TransparentReadTag(uint, uint, string)");
            var bytes = method.Invoke(_tagCmds, [startBlock, blockCount, tagUidHex.Trim().ToUpperInvariant()]) as byte[];
            if (bytes is null || bytes.Length == 0)
            {
                throw new InvalidOperationException($"FEIG NFC returned empty data reading block 0x{startBlock:X4} ({blockCount} blocks).");
            }

            var expectedLen = (int)(blockCount * 4);
            return bytes.Length > expectedLen ? bytes[..expectedLen] : bytes;
        }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            throw new InvalidOperationException(
                $"FEIG NFC read failed at block 0x{startBlock:X4}: {tie.InnerException.Message}",
                tie.InnerException);
        }
        finally
        {
            _sync.Release();
        }
    }

    public void WriteBlocks(string tagUidHex, uint startBlock, byte[] data)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tagUidHex);
        ArgumentNullException.ThrowIfNull(data);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (data.Length == 0)
        {
            return;
        }

        var padded = data;
        if (data.Length % 4 != 0)
        {
            padded = new byte[((data.Length + 3) / 4) * 4];
            Array.Copy(data, padded, data.Length);
        }

        _sync.Wait();
        try
        {
            EnsureConnectedLocked();
            var method = _tagCmds!.GetType().GetMethod("TransparentWriteTag", [typeof(byte[]), typeof(uint), typeof(string)])
                ?? throw new MissingMethodException("TagCommands.TransparentWriteTag(byte[], uint, string)");

            // Write in 8-byte (2-block) chunks matching companionSUITE Wireshark captures.
            const int chunkBytes = 8;
            var uid = tagUidHex.Trim().ToUpperInvariant();
            for (var offset = 0; offset < padded.Length; offset += chunkBytes)
            {
                var len = Math.Min(chunkBytes, padded.Length - offset);
                var chunk = new byte[len];
                Array.Copy(padded, offset, chunk, 0, len);
                var blockAddr = startBlock + (uint)(offset / 4);
                method.Invoke(_tagCmds, [chunk, blockAddr, uid]);
            }
        }
        catch (TargetInvocationException tie) when (tie.InnerException is not null)
        {
            throw new InvalidOperationException(
                $"FEIG NFC write failed at block 0x{startBlock:X4}: {tie.InnerException.Message}",
                tie.InnerException);
        }
        finally
        {
            _sync.Release();
        }
    }

    public void UnlockPwm(string tagUidHex)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _sync.Wait();
        try
        {
            EnsureConnectedLocked();
            _tagCmds!.GetType().GetMethod("TransparentUnlockPWM", [typeof(string)])
                ?.Invoke(_tagCmds, [tagUidHex.Trim().ToUpperInvariant()]);
        }
        finally
        {
            _sync.Release();
        }
    }

    public void LockPwm()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _sync.Wait();
        try
        {
            EnsureConnectedLocked();
            _tagCmds!.GetType().GetMethod("LockPWM", Type.EmptyTypes)?.Invoke(_tagCmds, null);
        }
        finally
        {
            _sync.Release();
        }
    }

    public void SignalSuccess()
    {
        if (_disposed || !_isConnected || _signals is null)
        {
            return;
        }

        _sync.Wait();
        try
        {
            BestEffortTriggerBuzzer(1);
        }
        finally
        {
            _sync.Release();
        }
    }

    public void SignalError()
    {
        if (_disposed || !_isConnected || _signals is null)
        {
            return;
        }

        _sync.Wait();
        try
        {
            BestEffortTriggerBuzzer(2);
        }
        finally
        {
            _sync.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _sync.Wait();
        try
        {
            DisconnectReaderLocked();
        }
        finally
        {
            _sync.Release();
            _sync.Dispose();
        }
    }

    private object EnsureReaderLocked()
    {
        if (_readerObj is not null)
        {
            return _readerObj;
        }

        var usbScannerType = _runtime.GetRequiredType(_runtime.TridonicNfcServicesAssembly, "TridonicNfcServices.Scans.Usb.UsbScanner");
        var scanner = Activator.CreateInstance(usbScannerType)
            ?? throw new InvalidOperationException("Failed to create TridonicNfcServices.Scans.Usb.UsbScanner.");
        var readerType = _runtime.GetRequiredType(_runtime.TridonicNfcServicesAssembly, "TridonicNfcServices.TridonicReader");
        _readerObj = Activator.CreateInstance(readerType, scanner)
            ?? throw new InvalidOperationException("Failed to create TridonicNfcServices.TridonicReader.");
        return _readerObj;
    }

    private void EnsureConnectedLocked()
    {
        if (!_isConnected || _tagCmds is null)
        {
            throw new InvalidOperationException("Tridonic FEIG NFC reader is not connected.");
        }
    }

    private void DisconnectReaderLocked()
    {
        if (_readerObj is not null && _isConnected)
        {
            try
            {
                _readerObj.GetType().GetMethod("Disconnect", Type.EmptyTypes)?.Invoke(_readerObj, null);
            }
            catch
            {
                // Best-effort disconnect.
            }
        }

        _isConnected = false;
        _tagCmds = null;
        _configs = null;
        _signals = null;
    }

    private void BestEffortTriggerBuzzer(int beeps)
    {
        try
        {
            var m = _signals!.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(x => x.Name == "TriggerBuzzer" && x.GetParameters().Length == 0);
            if (m is not null)
            {
                for (var i = 0; i < beeps; i++)
                {
                    m.Invoke(_signals, null);
                }
            }
        }
        catch
        {
            // Never fail a completed programming operation because of buzzer feedback.
        }
    }

    private static List<(uint AntennaId, string Name, string Serial)> ExtractNfcDevices(object readerObj)
    {
        var result = new List<(uint AntennaId, string Name, string Serial)>();
        var nfcDevices = readerObj.GetType().GetProperty("NfcDevices")?.GetValue(readerObj);
        if (nfcDevices is not IDictionary dict)
        {
            return result;
        }

        foreach (DictionaryEntry entry in dict)
        {
            if (entry.Key is null || entry.Value is null)
            {
                continue;
            }

            var antennaId = Convert.ToUInt32(entry.Key);
            var vtType = entry.Value.GetType();
            var item1 = vtType.GetField("Item1")?.GetValue(entry.Value)?.ToString()?.Trim() ?? string.Empty;
            var item3 = vtType.GetField("Item3")?.GetValue(entry.Value)?.ToString()?.Trim() ?? string.Empty;
            var serial = !string.IsNullOrWhiteSpace(item3) ? item3 : $"FEIG-{antennaId}";
            var name = !string.IsNullOrWhiteSpace(item1) ? item1 : $"FEIG NFC ({serial})";
            result.Add((antennaId, name, serial));
        }

        return result;
    }
}
