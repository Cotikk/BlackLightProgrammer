using System.Collections;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using BlackLightProgrammer.Adapter.Tridonic.Runtime;

namespace BlackLightProgrammer.Adapter.Tridonic.Codec;

internal sealed record TridonicTrgfMetadata(
    string OrderNr,
    ulong PrimaryGtin,
    string DeviceName,
    IReadOnlyList<ulong> RelatedGtins,
    IReadOnlyList<string> RelatedOrderNrs,
    string? FirmwareVersion,
    object DeviceDataVm);

internal sealed class TridonicTrgfCodec
{
    private const string ConfigurationEntryName = "configuration";

    private readonly TridonicVendorRuntime _runtime;
    private readonly string _zipPassword;
    private readonly Type _vmType;
    private readonly Type _zipFileType;
    private readonly Type _zipOutputStreamType;
    private readonly Type _zipEntryType;
    private readonly Type _useZip64EnumType;

    public TridonicTrgfCodec(TridonicVendorRuntime runtime)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));

        var zckType = _runtime.GetRequiredType(_runtime.KeychainAssembly, "Keychain.ZipCryptoKey");
        var z0 = (byte[])zckType.GetField("z0", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        _zipPassword = Encoding.UTF8.GetString(z0);

        _vmType = _runtime.GetRequiredType(_runtime.ViewModelsDeviceDataAgentAssembly, "ViewModelsDeviceDataAgent.TridonicDeviceDataVM");
        _zipFileType = _runtime.GetRequiredType(_runtime.SharpZipLibAssembly, "ICSharpCode.SharpZipLib.Zip.ZipFile");
        _zipOutputStreamType = _runtime.GetRequiredType(_runtime.SharpZipLibAssembly, "ICSharpCode.SharpZipLib.Zip.ZipOutputStream");
        _zipEntryType = _runtime.GetRequiredType(_runtime.SharpZipLibAssembly, "ICSharpCode.SharpZipLib.Zip.ZipEntry");
        _useZip64EnumType = _runtime.GetRequiredType(_runtime.SharpZipLibAssembly, "ICSharpCode.SharpZipLib.Zip.UseZip64");
    }

    public object DeserializeTrgf(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException($"Tridonic configuration file not found: '{filePath}'.", filePath);
        }

        var zf = Activator.CreateInstance(_zipFileType, filePath)!;
        try
        {
            _zipFileType.GetProperty("Password")!.SetValue(zf, _zipPassword);
            var getEntry = _zipFileType.GetMethod("GetEntry", [typeof(string)])!;
            var entry = getEntry.Invoke(zf, [ConfigurationEntryName])
                ?? throw new InvalidOperationException($"Invalid .trgf file '{Path.GetFileName(filePath)}': missing '{ConfigurationEntryName}' entry.");
            var getInputStream = _zipFileType.GetMethod("GetInputStream", [_zipEntryType])!;
            using var entryStream = (Stream)getInputStream.Invoke(zf, [entry])!;
            var dcs = new DataContractSerializer(_vmType);
            return dcs.ReadObject(entryStream)
                ?? throw new InvalidOperationException($"Failed to deserialize TridonicDeviceDataVM from '{Path.GetFileName(filePath)}'.");
        }
        finally
        {
            (zf as IDisposable)?.Dispose();
        }
    }

    public TridonicTrgfMetadata ReadTrgfWithMetadata(string filePath)
    {
        var vm = DeserializeTrgf(filePath);
        var dev = vm.GetType().GetProperty("Device")?.GetValue(vm)
            ?? throw new InvalidOperationException("TRGF file does not contain Device metadata.");
        var devType = dev.GetType();

        var orderNr = Convert.ToString(devType.GetProperty("OrderNr")?.GetValue(dev), System.Globalization.CultureInfo.InvariantCulture)?.Trim() ?? string.Empty;
        ulong.TryParse(Convert.ToString(devType.GetProperty("EanNr")?.GetValue(dev), System.Globalization.CultureInfo.InvariantCulture), out var gtin);
        var name = devType.GetProperty("Name")?.GetValue(dev)?.ToString()?.Trim() ?? orderNr;

        var relatedGtins = new List<ulong>();
        var relatedOrderNrs = new List<string>();
        if (devType.GetProperty("RelatedDevices")?.GetValue(dev) is IEnumerable related)
        {
            foreach (var r in related)
            {
                if (r is null)
                {
                    continue;
                }

                var rType = r.GetType();
                var rOrd = rType.GetProperty("OrderNr")?.GetValue(r)?.ToString()?.Trim();
                if (!string.IsNullOrWhiteSpace(rOrd))
                {
                    relatedOrderNrs.Add(rOrd);
                }

                if (ulong.TryParse(Convert.ToString(rType.GetProperty("EanNr")?.GetValue(r), System.Globalization.CultureInfo.InvariantCulture), out var rGtin) && rGtin > 0)
                {
                    relatedGtins.Add(rGtin);
                }
            }
        }

        string? fwVer = null;
        if (devType.GetProperty("FirmwareVersions")?.GetValue(dev) is IList fws && fws.Count > 0 && fws[0] is not null)
        {
            fwVer = fws[0]!.GetType().GetProperty("VersionName")?.GetValue(fws[0])?.ToString()?.Trim();
        }

        return new TridonicTrgfMetadata(
            OrderNr: orderNr,
            PrimaryGtin: gtin,
            DeviceName: name,
            RelatedGtins: relatedGtins,
            RelatedOrderNrs: relatedOrderNrs,
            FirmwareVersion: fwVer,
            DeviceDataVm: vm);
    }

    public void WriteTrgf(string filePath, object deviceDataVm)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(deviceDataVm);

        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        byte[] xmlBytes;
        using (var ms = new MemoryStream())
        {
            var dcs = new DataContractSerializer(_vmType);
            dcs.WriteObject(ms, deviceDataVm);
            xmlBytes = ms.ToArray();
        }

        using var outFs = File.Create(filePath);
        var zos = Activator.CreateInstance(_zipOutputStreamType, outFs)!;
        try
        {
            _zipOutputStreamType.GetProperty("Password")?.SetValue(zos, _zipPassword);
            var setLevel = _zipOutputStreamType.GetMethod("SetLevel", [typeof(int)]);
            setLevel?.Invoke(zos, [6]);

            var useZip64Prop = _zipOutputStreamType.GetProperty("UseZip64");
            if (useZip64Prop is not null)
            {
                useZip64Prop.SetValue(zos, Enum.Parse(_useZip64EnumType, "On"));
            }

            var entry = Activator.CreateInstance(_zipEntryType, ConfigurationEntryName)!;
            _zipEntryType.GetProperty("DateTime")?.SetValue(entry, DateTime.Now);
            _zipEntryType.GetProperty("Size")?.SetValue(entry, (long)xmlBytes.Length);

            var putNextEntry = _zipOutputStreamType.GetMethod("PutNextEntry", [_zipEntryType])!;
            putNextEntry.Invoke(zos, [entry]);

            ((Stream)zos).Write(xmlBytes, 0, xmlBytes.Length);
            _zipOutputStreamType.GetMethod("CloseEntry", Type.EmptyTypes)?.Invoke(zos, null);
            _zipOutputStreamType.GetMethod("Finish", Type.EmptyTypes)?.Invoke(zos, null);
        }
        finally
        {
            (zos as IDisposable)?.Dispose();
        }
    }
}
