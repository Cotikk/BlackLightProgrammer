using System.Collections;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using BlackLightProgrammer.Adapter.Tridonic.Runtime;
using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Adapter.Tridonic.Catalog;

internal sealed record TridonicCatalogModel(
    string ModelId,
    string ModelName,
    string Series,
    ulong Gtin,
    int ArticleId,
    int NfcType,
    double OutputPowerW,
    string DataFileName,
    int NumberOfLogicalGearUnits,
    int OemLockInfoAddr,
    bool TunableWhite);

internal sealed record TridonicResolvedDeviceData(
    object DeviceDataVm,
    string SchemaSource,
    string? SourceFilePath = null);

internal sealed partial class TridonicCatalogStore
{
    private readonly TridonicVendorRuntime _runtime;
    private readonly string _cacheDir;
    private readonly Dictionary<int, object> _embeddedTemplatesByNfcType = new();
    private readonly Dictionary<string, string> _cachedTrgfPathsByOrderNr = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<ulong, string> _cachedTrgfPathsByGtin = new();
    private readonly object _cacheLock = new();

    public IReadOnlyList<TridonicCatalogModel> Models { get; }
    public IReadOnlyList<DriverModelSummary> Summaries { get; }
    public IReadOnlyDictionary<string, TridonicCatalogModel> ByModelId { get; }
    public IReadOnlyDictionary<ulong, TridonicCatalogModel> ByGtin { get; }

    public TridonicCatalogStore(TridonicVendorRuntime runtime, string? cacheDirectory = null)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _cacheDir = !string.IsNullOrWhiteSpace(cacheDirectory)
            ? cacheDirectory
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BlackLightProgrammer",
                "tridonic-cache");

        var xml = runtime.ReadTrifCatalogXml();
        var models = ParseTrifCatalog(xml);
        Models = models;

        var byId = new Dictionary<string, TridonicCatalogModel>(StringComparer.OrdinalIgnoreCase);
        var byGtin = new Dictionary<ulong, TridonicCatalogModel>();
        var summaries = new List<DriverModelSummary>(models.Count);

        foreach (var m in models)
        {
            byId.TryAdd(m.ModelId, m);
            if (m.Gtin > 0)
            {
                byGtin.TryAdd(m.Gtin, m);
            }

            var desc = $"{(m.OutputPowerW > 0 ? $"{m.OutputPowerW:0.#} W" : "NFC")} · GTIN {m.Gtin} · Art. {m.ModelId}";
            summaries.Add(new DriverModelSummary(
                ModelId: m.ModelId,
                ModelName: m.ModelName,
                Series: m.Series,
                SupportedTransports: [TransportKind.FeigNfc],
                Description: desc));
        }

        ByModelId = byId;
        ByGtin = byGtin;
        Summaries = summaries;

        LoadEmbeddedTemplates();
        ScanLocalTrgfCache();
    }

    public TridonicCatalogModel? TryFindByGtin(ulong gtin) =>
        gtin > 0 && ByGtin.TryGetValue(gtin, out var model) ? model : null;

    public TridonicCatalogModel? TryFindByModelId(string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId))
        {
            return null;
        }

        var trimmed = modelId.Trim();
        if (ByModelId.TryGetValue(trimmed, out var exact))
        {
            return exact;
        }

        if (ulong.TryParse(trimmed, out var gtin) && ByGtin.TryGetValue(gtin, out var byGtin))
        {
            return byGtin;
        }

        return Models.FirstOrDefault(m => string.Equals(m.ModelName, trimmed, StringComparison.OrdinalIgnoreCase));
    }

    public void RegisterCachedTrgf(string sourceFilePath, string orderNr, ulong primaryGtin, IEnumerable<ulong> relatedGtins, IEnumerable<string> relatedOrderNrs)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
        {
            return;
        }

        lock (_cacheLock)
        {
            try
            {
                Directory.CreateDirectory(_cacheDir);
                var safeName = string.IsNullOrWhiteSpace(orderNr)
                    ? (primaryGtin > 0 ? primaryGtin.ToString() : Path.GetFileNameWithoutExtension(sourceFilePath))
                    : orderNr.Trim();
                var destPath = Path.Combine(_cacheDir, $"{safeName}.trgf");
                if (!string.Equals(Path.GetFullPath(sourceFilePath), Path.GetFullPath(destPath), StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(sourceFilePath, destPath, overwrite: true);
                }

                if (!string.IsNullOrWhiteSpace(orderNr))
                {
                    _cachedTrgfPathsByOrderNr[orderNr.Trim()] = destPath;
                }

                if (primaryGtin > 0)
                {
                    _cachedTrgfPathsByGtin[primaryGtin] = destPath;
                }

                foreach (var g in relatedGtins)
                {
                    if (g > 0)
                    {
                        _cachedTrgfPathsByGtin[g] = destPath;
                    }
                }

                foreach (var o in relatedOrderNrs)
                {
                    if (!string.IsNullOrWhiteSpace(o))
                    {
                        _cachedTrgfPathsByOrderNr[o.Trim()] = destPath;
                    }
                }
            }
            catch
            {
                // Best-effort local cache write; never fail import.
            }
        }
    }

    public TridonicResolvedDeviceData ResolveDeviceData(TridonicCatalogModel model, Codec.TridonicTrgfCodec trgfCodec)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(trgfCodec);

        // 1. Check cached .trgf (populated automatically on import)
        string? cachedPath = null;
        lock (_cacheLock)
        {
            if (!_cachedTrgfPathsByOrderNr.TryGetValue(model.ModelId, out cachedPath) && model.Gtin > 0)
            {
                _cachedTrgfPathsByGtin.TryGetValue(model.Gtin, out cachedPath);
            }
        }

        if (!string.IsNullOrWhiteSpace(cachedPath) && File.Exists(cachedPath))
        {
            try
            {
                var vm = trgfCodec.DeserializeTrgf(cachedPath);
                return new TridonicResolvedDeviceData(vm, "TRGF", cachedPath);
            }
            catch
            {
                // Fall through if cached file is corrupt.
            }
        }

        // 2. Check local companionSUITE ProgramData cache (optional bonus when installed on workplace PC)
        var programDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Tridonic",
            "deviceCONFIGURATOR",
            "DeviceData");
        if (Directory.Exists(programDataDir))
        {
            var localCandidates = new[]
            {
                Path.Combine(programDataDir, $"{model.Gtin}.trdpf"),
                Path.Combine(programDataDir, model.DataFileName),
                Path.Combine(programDataDir, Path.ChangeExtension(model.DataFileName, ".trdpf"))
            };

            foreach (var cand in localCandidates)
            {
                if (!string.IsNullOrWhiteSpace(cand) && File.Exists(cand))
                {
                    var vm = TryDecodeLocalDeviceDataFile(cand);
                    if (vm is not null)
                    {
                        return new TridonicResolvedDeviceData(vm, "DeviceData", cand);
                    }
                }
            }
        }

        // 3. Fallback to embedded .trdpf template matched by NfcType
        if (_embeddedTemplatesByNfcType.TryGetValue(model.NfcType, out var exactTemplate))
        {
            return new TridonicResolvedDeviceData(CloneDeviceDataVm(exactTemplate), "Template");
        }

        if (_embeddedTemplatesByNfcType.TryGetValue(3, out var lightTemplate))
        {
            return new TridonicResolvedDeviceData(CloneDeviceDataVm(lightTemplate), "Template");
        }

        var anyTemplate = _embeddedTemplatesByNfcType.Values.FirstOrDefault()
            ?? throw new InvalidOperationException("No embedded Tridonic device templates available.");
        return new TridonicResolvedDeviceData(CloneDeviceDataVm(anyTemplate), "Template");
    }

    public object CloneDeviceDataVm(object source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var vmType = _runtime.GetRequiredType(_runtime.ViewModelsDeviceDataAgentAssembly, "ViewModelsDeviceDataAgent.TridonicDeviceDataVM");
        var dcs = new DataContractSerializer(vmType);
        using var ms = new MemoryStream();
        dcs.WriteObject(ms, source);
        ms.Position = 0;
        return dcs.ReadObject(ms)!;
    }

    private void LoadEmbeddedTemplates()
    {
        var secType = _runtime.GetRequiredType(_runtime.SecurityManagementAssembly, "Common.Security.Management.SecurityTrdpf");
        var trdpfType = _runtime.GetRequiredType(_runtime.FileIOServicesAssembly, "FileIOServices.FileIOTridonicDeviceProtectedFile");
        var secObj = Activator.CreateInstance(secType)!;
        var trdpfSvc = Activator.CreateInstance(trdpfType, secObj)!;
        var unlockMethod = trdpfType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .First(m => m.Name == "UnlockBytes" && m.GetParameters()[0].ParameterType == typeof(byte[]));
        var vmType = _runtime.GetRequiredType(_runtime.ViewModelsDeviceDataAgentAssembly, "ViewModelsDeviceDataAgent.TridonicDeviceDataVM");
        var dcs = new DataContractSerializer(vmType);

        var resourceMap = new (string Suffix, int NfcType)[]
        {
            ("1108152157446.trdpf", 1), // NFC PRO
            ("1108152157450.trdpf", 2), // NFC OTD MC (Multi)
            ("1108152157445.trdpf", 3), // NFC LIGHT
            ("1108152157447.trdpf", 4), // NFC PWM
            ("1108152157448.trdpf", 5), // NFC PWM Linear
            ("1872834805972.trdpf", 0), // NFC tag default
        };

        var resources = _runtime.DeviceServiceDataAssembly.GetManifestResourceNames();
        foreach (var (suffix, nfcType) in resourceMap)
        {
            var resName = resources.FirstOrDefault(r => r.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
            if (resName is null)
            {
                continue;
            }

            try
            {
                using var stream = _runtime.DeviceServiceDataAssembly.GetManifestResourceStream(resName);
                if (stream is null)
                {
                    continue;
                }

                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                var unlocked = (byte[])unlockMethod.Invoke(trdpfSvc, [ms.ToArray()])!;
                using var xmlMs = new MemoryStream(unlocked);
                var vm = dcs.ReadObject(xmlMs);
                if (vm is not null)
                {
                    _embeddedTemplatesByNfcType[nfcType] = vm;
                }
            }
            catch
            {
                // Keep loading remaining templates.
            }
        }
    }

    private void ScanLocalTrgfCache()
    {
        if (!Directory.Exists(_cacheDir))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(_cacheDir, "*.trgf"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            _cachedTrgfPathsByOrderNr[name] = file;
            if (TryFindByModelId(name) is { Gtin: > 0 } model)
            {
                _cachedTrgfPathsByGtin[model.Gtin] = file;
            }
        }
    }

    private object? TryDecodeLocalDeviceDataFile(string filePath)
    {
        try
        {
            var vmType = _runtime.GetRequiredType(_runtime.ViewModelsDeviceDataAgentAssembly, "ViewModelsDeviceDataAgent.TridonicDeviceDataVM");
            var dcs = new DataContractSerializer(vmType);
            var raw = File.ReadAllBytes(filePath);
            if (filePath.EndsWith(".trdpf", StringComparison.OrdinalIgnoreCase))
            {
                var secType = _runtime.GetRequiredType(_runtime.SecurityManagementAssembly, "Common.Security.Management.SecurityTrdpf");
                var trdpfType = _runtime.GetRequiredType(_runtime.FileIOServicesAssembly, "FileIOServices.FileIOTridonicDeviceProtectedFile");
                var trdpfSvc = Activator.CreateInstance(trdpfType, Activator.CreateInstance(secType)!)!;
                var unlockMethod = trdpfType.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                    .First(m => m.Name == "UnlockBytes" && m.GetParameters()[0].ParameterType == typeof(byte[]));
                raw = (byte[])unlockMethod.Invoke(trdpfSvc, [raw])!;
            }

            using var ms = new MemoryStream(raw);
            return dcs.ReadObject(ms);
        }
        catch
        {
            return null;
        }
    }

    private static List<TridonicCatalogModel> ParseTrifCatalog(string xml)
    {
        var doc = XDocument.Parse(xml);
        XNamespace ns = "http://schemas.datacontract.org/2004/07/ViewModelsDeviceDataAgent";
        var devices = doc.Descendants(ns + "Device");
        var list = new List<TridonicCatalogModel>();

        foreach (var el in devices)
        {
            var orderNr = el.Element(ns + "OrderNr")?.Value?.Trim();
            var name = el.Element(ns + "Name")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(orderNr) || string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            ulong.TryParse(el.Element(ns + "EanNr")?.Value, out var gtin);
            int.TryParse(el.Element(ns + "ArticleId")?.Value, out var articleId);
            int.TryParse(el.Element(ns + "NfcType")?.Value, out var nfcType);
            double.TryParse(el.Element(ns + "OutputPower")?.Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var powerW);
            int.TryParse(el.Element(ns + "NumberOfLogicalGearUnits")?.Value, out var gearUnits);
            int.TryParse(el.Element(ns + "OemLockInfoAddr")?.Value, out var oemLockAddr);
            bool.TryParse(el.Element(ns + "TunnableWhite")?.Value, out var tunableWhite);
            var dataFile = el.Element(ns + "DataFileName")?.Value?.Trim() ?? string.Empty;

            list.Add(new TridonicCatalogModel(
                ModelId: orderNr,
                ModelName: name,
                Series: ExtractSeries(name),
                Gtin: gtin,
                ArticleId: articleId,
                NfcType: nfcType,
                OutputPowerW: powerW,
                DataFileName: dataFile,
                NumberOfLogicalGearUnits: gearUnits <= 0 ? 1 : gearUnits,
                OemLockInfoAddr: oemLockAddr,
                TunableWhite: tunableWhite));
        }

        return list.OrderBy(m => m.Series, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.ModelName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string ExtractSeries(string name)
    {
        var match = SeriesRegex().Match(name);
        if (match.Success)
        {
            return match.Groups[1].Value.ToUpperInvariant();
        }

        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 ? parts[0] : "Tridonic";
    }

    [GeneratedRegex(@"\b(EXC\d*|ADV\d*|TOP\d*|PRE\d*|ESS\d*|ONE4ALL|flexC|DALI-2|DALI|IND)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SeriesRegex();
}
