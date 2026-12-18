using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using BlackLightProgrammer.Adapter.T4TP.Mapping;
using BlackLightProgrammer.Core.Models;

namespace BlackLightProgrammer.Adapter.T4TP.OnPrem;

public sealed record T4tpImportedProject(
    long DriverId,
    string BasicCode,
    string Gtin,
    string XmlRef,
    string? SelectedOperatingModeName,
    string? SelectedOperatingModeDisplayName,
    IReadOnlyDictionary<string, string> RawProperties,
    IReadOnlyList<string>? SelectedProgrammingFeatures = null);

public sealed class T4tpOnPremEngine : IAsyncDisposable
{
    private const int DdStorePort = 5002;
    private const int Ddf2FfPort = 5005;
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(60);

    private sealed record CachedProjectSlot(string ModelId, string XmlRef, long ProjectId, long DriverId);
    private sealed record CachedOsrtupPayload(string CacheKey, byte[] Bytes);

    private readonly T4tpPayloadPaths _paths;
    private readonly Action<string>? _diagnosticLog;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly SemaphoreSlim _projectGate = new(1, 1);
    private readonly List<Process> _processes = new();
    private readonly List<int> _spawnedProcessIds = new();
    private readonly ConcurrentQueue<string> _logBuffer = new();
    private readonly HttpClient _http;

    private WindowsJobObject? _jobObject;
    private CachedProjectSlot? _cachedProject;
    private bool _cachedProjectHasCustomSelection;
    private CachedOsrtupPayload? _lastBuiltOsrtup;
    private string? _t4tBaseUrl;
    private bool _started;
    private bool _disposed;

    public T4tpOnPremEngine(T4tpPayloadPaths paths, Action<string>? diagnosticLog = null)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _diagnosticLog = diagnosticLog;
        _http = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(60)
        };
    }

    internal IReadOnlyList<int> SpawnedProcessIds
    {
        get
        {
            lock (_spawnedProcessIds)
            {
                return _spawnedProcessIds.ToArray();
            }
        }
    }

    public async Task EnsureStartedAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started)
        {
            return;
        }

        await _lifecycleLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started)
            {
                return;
            }

            EnsurePortAvailable(DdStorePort, "DDStoreApi");
            EnsurePortAvailable(Ddf2FfPort, "ddf2ffconverter");
            var t4tPort = AllocateEphemeralLoopbackPort();

            var runnerExe = FindSelfContainedRunnerExecutable();
            _jobObject = new WindowsJobObject();

            try
            {
                SpawnManagedProcess(
                    "ddstoreapi",
                    runnerExe,
                    $"--run-assembly \"{_paths.DdStoreApiDllPath}\" --server.urls=http://127.0.0.1:{DdStorePort}/ onprem=True",
                    Path.GetDirectoryName(_paths.DdStoreApiDllPath)!);

                SpawnManagedProcess(
                    "ddf2ffconverter",
                    _paths.PythonExePath,
                    $"\"{_paths.Ddf2FfScriptPath}\" 127.0.0.1 {Ddf2FfPort}",
                    Path.GetDirectoryName(_paths.PythonExePath)!);

                SpawnManagedProcess(
                    "t4tapi",
                    runnerExe,
                    $"--run-assembly \"{_paths.T4tApiDllPath}\" --server.urls=http://127.0.0.1:{t4tPort}/ onprem=True",
                    Path.GetDirectoryName(_paths.T4tApiDllPath)!);

                var t4tBaseUrl = $"http://127.0.0.1:{t4tPort}";
                await WaitForServicesHealthyAsync(t4tBaseUrl, ct).ConfigureAwait(false);

                _t4tBaseUrl = t4tBaseUrl;
                _started = true;
            }
            catch
            {
                await StopChildrenAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task<T4tpImportedProject> ImportFileAsync(string filePath, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException($"Production or readback file not found: '{filePath}'.", filePath);
        }

        await EnsureStartedAsync(ct).ConfigureAwait(false);

        long? projectId = null;
        try
        {
            projectId = await UploadImportProjectAsync(filePath, "blp-import", ct).ConfigureAwait(false);
            var (driverId, basicCode, gtin, xmlRef) = await GetPrimaryDriverAsync(projectId.Value, ct).ConfigureAwait(false);
            var (opModeName, opModeDisplayName) = await GetSelectedOperatingModeAsync(projectId.Value, driverId, ct).ConfigureAwait(false);
            var selectedFeatures = await GetProgrammingSelectionAsync(projectId.Value, driverId, ct).ConfigureAwait(false);
            var rawProps = await GetPropertiesMapAsync(projectId.Value, driverId, ct).ConfigureAwait(false);

            return new T4tpImportedProject(
                DriverId: driverId,
                BasicCode: basicCode,
                Gtin: gtin,
                XmlRef: xmlRef,
                SelectedOperatingModeName: opModeName,
                SelectedOperatingModeDisplayName: opModeDisplayName,
                RawProperties: rawProps,
                SelectedProgrammingFeatures: selectedFeatures);
        }
        finally
        {
            if (projectId.HasValue)
            {
                await DeleteProjectBestEffortAsync(projectId.Value).ConfigureAwait(false);
            }
        }
    }

    public async Task<byte[]> BuildProductionFileAsync(
        T4tpCatalogEntry entry,
        T4tpParsedFeaSchema parsedSchema,
        IReadOnlyDictionary<string, ParameterValue> values,
        string? existingOsrtupPath = null,
        IReadOnlyList<string>? selectedProgrammingFeatures = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(parsedSchema);
        ArgumentNullException.ThrowIfNull(values);

        await EnsureStartedAsync(ct).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(existingOsrtupPath) && File.Exists(existingOsrtupPath))
        {
            long? projectId = null;
            try
            {
                projectId = await UploadImportProjectAsync(existingOsrtupPath, "blp-edit", ct).ConfigureAwait(false);
                var (driverId, _, _, _) = await GetPrimaryDriverAsync(projectId.Value, ct).ConfigureAwait(false);
                return await PatchAndGenerateProductionFileAsync(
                        projectId.Value,
                        driverId,
                        parsedSchema,
                        values,
                        selectedProgrammingFeatures,
                        forceApplyProgrammingSelection: true,
                        ct)
                    .ConfigureAwait(false);
            }
            finally
            {
                if (projectId.HasValue)
                {
                    await DeleteProjectBestEffortAsync(projectId.Value).ConfigureAwait(false);
                }
            }
        }

        var cacheKey = BuildProductionCacheKey(entry, values, selectedProgrammingFeatures);
        await _projectGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_lastBuiltOsrtup is { } cached &&
                string.Equals(cached.CacheKey, cacheKey, StringComparison.Ordinal))
            {
                return cached.Bytes.ToArray();
            }

            if (_cachedProject is not null &&
                string.Equals(_cachedProject.ModelId, entry.ModelId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(_cachedProject.XmlRef, entry.XmlRef, StringComparison.OrdinalIgnoreCase))
            {
                var reusedSlot = _cachedProject;
                try
                {
                    var reusedBytes = await PatchAndGenerateProductionFileAsync(
                            reusedSlot.ProjectId,
                            reusedSlot.DriverId,
                            parsedSchema,
                            values,
                            selectedProgrammingFeatures,
                            forceApplyProgrammingSelection: _cachedProjectHasCustomSelection,
                            ct)
                        .ConfigureAwait(false);
                    _cachedProjectHasCustomSelection = selectedProgrammingFeatures is not null;
                    _lastBuiltOsrtup = new CachedOsrtupPayload(cacheKey, reusedBytes.ToArray());
                    return reusedBytes;
                }
                catch (Exception ex) when (
                    !ct.IsCancellationRequested &&
                    !ex.Message.Contains("validation failed", StringComparison.OrdinalIgnoreCase))
                {
                    _cachedProject = null;
                    _cachedProjectHasCustomSelection = false;
                    await DeleteProjectBestEffortAsync(reusedSlot.ProjectId).ConfigureAwait(false);
                }
            }
            else if (_cachedProject is { } staleSlot)
            {
                _cachedProject = null;
                _cachedProjectHasCustomSelection = false;
                await DeleteProjectBestEffortAsync(staleSlot.ProjectId).ConfigureAwait(false);
            }

            var newProjectId = await CreateEmptyProjectAsync("blp-new", ct).ConfigureAwait(false);
            long newDriverId;
            try
            {
                newDriverId = await AddDriverFromXmlRefAsync(newProjectId, entry.XmlRef, ct).ConfigureAwait(false);
            }
            catch
            {
                await DeleteProjectBestEffortAsync(newProjectId).ConfigureAwait(false);
                throw;
            }

            var slot = new CachedProjectSlot(entry.ModelId, entry.XmlRef, newProjectId, newDriverId);
            _cachedProject = slot;
            _cachedProjectHasCustomSelection = false;

            var fileBytes = await PatchAndGenerateProductionFileAsync(
                    slot.ProjectId,
                    slot.DriverId,
                    parsedSchema,
                    values,
                    selectedProgrammingFeatures,
                    forceApplyProgrammingSelection: false,
                    ct)
                .ConfigureAwait(false);
            _cachedProjectHasCustomSelection = selectedProgrammingFeatures is not null;
            _lastBuiltOsrtup = new CachedOsrtupPayload(cacheKey, fileBytes.ToArray());
            return fileBytes;
        }
        finally
        {
            _projectGate.Release();
        }
    }

    private async Task<byte[]> PatchAndGenerateProductionFileAsync(
        long projectId,
        long driverId,
        T4tpParsedFeaSchema parsedSchema,
        IReadOnlyDictionary<string, ParameterValue> values,
        IReadOnlyList<string>? selectedProgrammingFeatures,
        bool forceApplyProgrammingSelection,
        CancellationToken ct)
    {
        if (values.TryGetValue(T4tpFeaSchemaMapper.OperatingModeKey, out var requestedModeValue) &&
            !string.IsNullOrWhiteSpace(requestedModeValue.StringValue))
        {
            await ApplyOperatingModeIfNeededAsync(projectId, driverId, requestedModeValue.StringValue, ct)
                .ConfigureAwait(false);
        }

        if (selectedProgrammingFeatures is not null)
        {
            var normalizedFeatures = NormalizeFeatureSelection(selectedProgrammingFeatures);
            if (normalizedFeatures.Count > 0)
            {
                await SetProgrammingSelectionAsync(projectId, driverId, normalizedFeatures, ct)
                    .ConfigureAwait(false);
            }
        }
        else if (forceApplyProgrammingSelection)
        {
            var allActiveFeatures = CollectAllActiveFeatureCodes(parsedSchema.Schema, values);
            if (allActiveFeatures.Count > 0)
            {
                await SetProgrammingSelectionAsync(projectId, driverId, allActiveFeatures, ct)
                    .ConfigureAwait(false);
            }
        }

        var currentRawProps = await GetPropertiesMapAsync(projectId, driverId, ct).ConfigureAwait(false);
        var descriptorsByKey = parsedSchema.Schema.Parameters
            .ToDictionary(p => p.Key, p => p, StringComparer.OrdinalIgnoreCase);

        var updates = new List<object>();
        foreach (var kvp in values)
        {
            var key = kvp.Key;
            if (string.Equals(key, T4tpFeaSchemaMapper.OperatingModeKey, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!descriptorsByKey.TryGetValue(key, out var descriptor) || descriptor.ReadOnly)
            {
                continue;
            }

            if (!parsedSchema.Schema.IsParameterActive(descriptor, values, selectedProgrammingFeatures))
            {
                continue;
            }

            if (!parsedSchema.PropertiesByKey.TryGetValue(key, out var meta) || meta.IsReadOnly)
            {
                continue;
            }

            if (!currentRawProps.TryGetValue(key, out var currentRawValue))
            {
                continue;
            }

            var targetApiValue = ConvertToApiPropertyString(kvp.Value, descriptor, meta, currentRawValue);
            if (targetApiValue is null)
            {
                continue;
            }

            if (AreApiValuesEquivalent(targetApiValue, currentRawValue))
            {
                continue;
            }

            updates.Add(new { name = key, value = targetApiValue });
        }

        if (updates.Count > 0)
        {
            await PatchNamedPropertiesAsync(projectId, driverId, updates, ct).ConfigureAwait(false);
        }

        var downloadId = await GenerateProductionFileAsync(projectId, ct).ConfigureAwait(false);
        var fileBytes = await DownloadProductionFileAsync(projectId, downloadId, ct).ConfigureAwait(false);

        if (fileBytes.Length < 4 || fileBytes[0] != (byte)'P' || fileBytes[1] != (byte)'K')
        {
            throw new InvalidDataException("Generated .osrtup payload is not a valid ZIP archive.");
        }

        return fileBytes;
    }

    private static IReadOnlyList<string> NormalizeFeatureSelection(IReadOnlyList<string> raw) =>
        raw
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static IReadOnlyList<string> CollectAllActiveFeatureCodes(
        DriverSchema schema,
        IReadOnlyDictionary<string, ParameterValue> values)
    {
        var controllerValue = schema.ResolveControllerValue(values);
        var codes = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (schema.ModeControllerSupportsPartialProgramming &&
            !string.IsNullOrWhiteSpace(schema.ModeControllerFeatureCode) &&
            seen.Add(schema.ModeControllerFeatureCode))
        {
            codes.Add(schema.ModeControllerFeatureCode);
        }

        if (schema.GroupMetadata is not null)
        {
            foreach (var group in schema.GroupMetadata)
            {
                if (!group.SupportsPartialProgramming ||
                    string.IsNullOrWhiteSpace(group.FeatureCode) ||
                    !schema.IsGroupVisible(group.GroupName, controllerValue))
                {
                    continue;
                }

                if (group.LockProgramming && !group.DefaultProgrammed)
                {
                    continue;
                }

                if (seen.Add(group.FeatureCode))
                {
                    codes.Add(group.FeatureCode);
                }
            }
        }

        return codes;
    }

    private static string BuildProductionCacheKey(
        T4tpCatalogEntry entry,
        IReadOnlyDictionary<string, ParameterValue> values,
        IReadOnlyList<string>? selectedProgrammingFeatures)
    {
        var sb = new StringBuilder();
        sb.Append(entry.ModelId).Append('|').Append(entry.XmlRef);
        sb.Append("|sel=");
        if (selectedProgrammingFeatures is null)
        {
            sb.Append('*');
        }
        else
        {
            sb.Append(string.Join(",", NormalizeFeatureSelection(selectedProgrammingFeatures)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)));
        }

        foreach (var kvp in values.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            sb.Append(';').Append(kvp.Key).Append('=').Append((int)kvp.Value.Kind).Append(':').Append(kvp.Value.ToDisplayString());
        }

        return sb.ToString();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cachedProject = null;
        _cachedProjectHasCustomSelection = false;
        _lastBuiltOsrtup = null;
        await StopChildrenAsync().ConfigureAwait(false);
        _http.Dispose();
        _projectGate.Dispose();
        _lifecycleLock.Dispose();
    }

    private static string? ConvertToApiPropertyString(
        ParameterValue value,
        ParameterDescriptor descriptor,
        T4tpFeaPropertyMeta meta,
        string currentApiValue)
    {
        if (string.Equals(currentApiValue.Trim(), "Off", StringComparison.OrdinalIgnoreCase) &&
            value.ValueEquals(descriptor.DefaultValue))
        {
            return null;
        }

        if (descriptor.Kind == ParameterKind.Enum)
        {
            return value.StringValue;
        }

        if (descriptor.Kind == ParameterKind.Boolean || meta.IsBoolean)
        {
            var boolVal = value.BoolValue ?? false;
            var usesWordBool = string.Equals(currentApiValue, "true", StringComparison.OrdinalIgnoreCase) ||
                               string.Equals(currentApiValue, "false", StringComparison.OrdinalIgnoreCase);
            if (usesWordBool)
            {
                return boolVal ? "true" : "false";
            }

            return boolVal ? "1" : "0";
        }

        if (descriptor.Kind == ParameterKind.Numeric && value.NumberValue is double num && double.IsFinite(num))
        {
            if (meta.OffRawValue.HasValue &&
                TryParseDouble(currentApiValue, out var currentRawNum) &&
                Math.Abs(currentRawNum - meta.OffRawValue.Value) < 1e-6 &&
                value.ValueEquals(descriptor.DefaultValue))
            {
                return null;
            }

            return Math.Round(num, 6).ToString("G", CultureInfo.InvariantCulture);
        }

        return value.ToDisplayString();
    }

    private static bool AreApiValuesEquivalent(string targetApiValue, string currentApiValue)
    {
        if (string.Equals(targetApiValue.Trim(), currentApiValue.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return TryParseDouble(targetApiValue, out var targetNum) &&
               TryParseDouble(currentApiValue, out var currentNum) &&
               Math.Abs(targetNum - currentNum) <= 1e-6;
    }

    private async Task<long> UploadImportProjectAsync(string filePath, string projectName, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        var bytes = await File.ReadAllBytesAsync(filePath, ct).ConfigureAwait(false);
        var fileContent = new ByteArrayContent(bytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(fileContent, "file", Path.GetFileName(filePath));

        var url = $"{_t4tBaseUrl}/t4t/api/v1/projects/import?projectName={Uri.EscapeDataString(projectName)}";
        using var response = await _http.PostAsync(url, form, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"t4tapi ImportProject failed ({(int)response.StatusCode}): {body}");
        }

        using var doc = JsonDocument.Parse(body);
        return ExtractLongId(doc.RootElement, "id", "projectId");
    }

    private async Task<long> CreateEmptyProjectAsync(string projectName, CancellationToken ct)
    {
        var url = $"{_t4tBaseUrl}/t4t/api/v1/projects?name={Uri.EscapeDataString(projectName)}";
        using var response = await _http.PostAsync(url, content: null, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"t4tapi CreateProject failed ({(int)response.StatusCode}): {body}");
        }

        using var doc = JsonDocument.Parse(body);
        return ExtractLongId(doc.RootElement, "id", "projectId");
    }

    private async Task<long> AddDriverFromXmlRefAsync(long projectId, string xmlRef, CancellationToken ct)
    {
        var url = $"{_t4tBaseUrl}/t4t/api/v1/drivers/xmlref?projectId={projectId}&xmlRef={Uri.EscapeDataString(xmlRef)}";
        using var response = await _http.PostAsync(url, content: null, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"t4tapi AddDriverFromXmlRef failed ({(int)response.StatusCode}) for '{xmlRef}': {body}");
        }

        if (!string.IsNullOrWhiteSpace(body))
        {
            using var doc = JsonDocument.Parse(body);
            if (TryExtractLongId(doc.RootElement, out var parsedId, "driverId", "id"))
            {
                return parsedId;
            }
        }

        var (driverId, _, _, _) = await GetPrimaryDriverAsync(projectId, ct).ConfigureAwait(false);
        return driverId;
    }

    private async Task<(long DriverId, string BasicCode, string Gtin, string XmlRef)> GetPrimaryDriverAsync(
        long projectId,
        CancellationToken ct)
    {
        var url = $"{_t4tBaseUrl}/t4t/api/v1/drivers?projectId={projectId}";
        using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"t4tapi GetDrivers failed ({(int)response.StatusCode}): {body}");
        }

        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
        {
            throw new InvalidOperationException($"t4tapi returned no drivers for project {projectId}.");
        }

        var first = doc.RootElement[0];
        var driverId = ExtractLongId(first, "driverId", "id");
        var basicCode = GetOptionalString(first, "basicCode") ?? string.Empty;
        var gtin = GetOptionalString(first, "gtin") ?? string.Empty;
        var xmlRef = GetOptionalString(first, "xmlRef") ?? string.Empty;
        return (driverId, basicCode, gtin, xmlRef);
    }

    private async Task<(string? Name, string? DisplayName)> GetSelectedOperatingModeAsync(
        long projectId,
        long driverId,
        CancellationToken ct)
    {
        var url = $"{_t4tBaseUrl}/t4t/api/v1/drivers/{driverId}/opmodes/selected?projectId={projectId}";
        using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return (null, null);
        }

        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(body))
        {
            return (null, null);
        }

        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.ValueKind == JsonValueKind.String)
        {
            var s = doc.RootElement.GetString();
            return (s, s);
        }

        if (doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            var name = GetOptionalString(doc.RootElement, "name");
            var displayName = GetOptionalString(doc.RootElement, "displayName")
                ?? GetOptionalString(doc.RootElement, "dName")
                ?? name;
            return (name, displayName);
        }

        return (null, null);
    }

    private async Task ApplyOperatingModeIfNeededAsync(
        long projectId,
        long driverId,
        string requestedDisplayName,
        CancellationToken ct)
    {
        var (_, currentDisplayName) = await GetSelectedOperatingModeAsync(projectId, driverId, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(currentDisplayName) &&
            string.Equals(currentDisplayName.Trim(), requestedDisplayName.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var listUrl = $"{_t4tBaseUrl}/t4t/api/v1/drivers/{driverId}/opmodes?projectId={projectId}";
        using var listResp = await _http.GetAsync(listUrl, ct).ConfigureAwait(false);
        var listBody = await listResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!listResp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"t4tapi GetOperatingModes failed ({(int)listResp.StatusCode}): {listBody}");
        }

        using var doc = JsonDocument.Parse(listBody);
        string? targetName = null;
        long? targetId = null;

        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var name = GetOptionalString(item, "name");
                var display = GetOptionalString(item, "displayName") ?? GetOptionalString(item, "dName") ?? name;
                if (string.Equals(display?.Trim(), requestedDisplayName.Trim(), StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name?.Trim(), requestedDisplayName.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    targetName = name;
                    if (TryExtractLongId(item, out var parsedId, "id", "opModeId"))
                    {
                        targetId = parsedId;
                    }

                    break;
                }
            }
        }

        if (targetName is null && !targetId.HasValue)
        {
            throw new InvalidOperationException(
                $"Operating mode '{requestedDisplayName}' was not found on driver {driverId}.");
        }

        if (!string.IsNullOrWhiteSpace(targetName))
        {
            var byNameUrl = $"{_t4tBaseUrl}/t4t/api/v1/drivers/{driverId}/opmodes/selectbyname?projectId={projectId}&opModeName={Uri.EscapeDataString(targetName)}";
            using var putResp = await _http.PutAsync(byNameUrl, content: null, ct).ConfigureAwait(false);
            if (putResp.IsSuccessStatusCode)
            {
                await EnsureValidationSucceededAsync(putResp, "SetOperatingModeByName", ct).ConfigureAwait(false);
                return;
            }

            if (putResp.StatusCode == HttpStatusCode.MethodNotAllowed)
            {
                using var postResp = await _http.PostAsync(byNameUrl, content: null, ct).ConfigureAwait(false);
                await EnsureValidationSucceededAsync(postResp, "SetOperatingModeByName", ct).ConfigureAwait(false);
                return;
            }
        }

        if (targetId.HasValue)
        {
            var byIdUrl = $"{_t4tBaseUrl}/t4t/api/v1/drivers/{driverId}/opmodes?projectId={projectId}&opModeId={targetId.Value}";
            using var putResp = await _http.PutAsync(byIdUrl, content: null, ct).ConfigureAwait(false);
            if (putResp.StatusCode == HttpStatusCode.MethodNotAllowed)
            {
                using var postResp = await _http.PostAsync(byIdUrl, content: null, ct).ConfigureAwait(false);
                await EnsureValidationSucceededAsync(postResp, "SetOperatingMode", ct).ConfigureAwait(false);
                return;
            }

            await EnsureValidationSucceededAsync(putResp, "SetOperatingMode", ct).ConfigureAwait(false);
        }
    }

    private async Task<IReadOnlyList<string>?> GetProgrammingSelectionAsync(
        long projectId,
        long driverId,
        CancellationToken ct)
    {
        var url = $"{_t4tBaseUrl}/t4t/api/v1/drivers/{driverId}/programmingselection?projectId={projectId}";
        using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var body = (await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Trim();
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        string? csv = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.String)
            {
                csv = doc.RootElement.GetString();
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                csv = GetOptionalString(doc.RootElement, "programmingSelections")
                    ?? GetOptionalString(doc.RootElement, "features")
                    ?? GetOptionalString(doc.RootElement, "value");
            }
        }
        catch (JsonException)
        {
            csv = body.Trim('"');
        }

        if (string.IsNullOrWhiteSpace(csv))
        {
            return null;
        }

        var items = csv
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return items.Length > 0 ? items : null;
    }

    private async Task SetProgrammingSelectionAsync(
        long projectId,
        long driverId,
        IReadOnlyList<string> features,
        CancellationToken ct)
    {
        var csv = string.Join(",", features);
        var url = $"{_t4tBaseUrl}/t4t/api/v1/drivers/{driverId}/programmingselection?projectId={projectId}&features={Uri.EscapeDataString(csv)}";
        using var putResp = await _http.PutAsync(url, content: null, ct).ConfigureAwait(false);
        if (putResp.StatusCode == HttpStatusCode.MethodNotAllowed)
        {
            using var postResp = await _http.PostAsync(url, content: null, ct).ConfigureAwait(false);
            await EnsureValidationSucceededAsync(postResp, "SetProgrammingSelection", ct).ConfigureAwait(false);
            return;
        }

        await EnsureValidationSucceededAsync(putResp, "SetProgrammingSelection", ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyDictionary<string, string>> GetPropertiesMapAsync(
        long projectId,
        long driverId,
        CancellationToken ct)
    {
        var url = $"{_t4tBaseUrl}/t4t/api/v1/drivers/{driverId}/properties?projectId={projectId}";
        using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"t4tapi GetProperties failed ({(int)response.StatusCode}): {body}");
        }

        using var doc = JsonDocument.Parse(body);
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return map;
        }

        foreach (var item in doc.RootElement.EnumerateArray())
        {
            string? propName = null;
            if (item.TryGetProperty("info", out var infoElem) && infoElem.ValueKind == JsonValueKind.Object)
            {
                propName = GetOptionalString(infoElem, "name");
            }

            propName ??= GetOptionalString(item, "name");
            if (string.IsNullOrWhiteSpace(propName))
            {
                continue;
            }

            var valText = GetPropertyValueString(item, "value") ?? string.Empty;
            map[propName] = valText;
        }

        return map;
    }

    private async Task PatchNamedPropertiesAsync(
        long projectId,
        long driverId,
        List<object> updates,
        CancellationToken ct)
    {
        var url = $"{_t4tBaseUrl}/t4t/api/v1/drivers/{driverId}/namedproperties?projectId={projectId}";
        using var content = JsonContent.Create(updates);
        using var response = await _http.PatchAsync(url, content, ct).ConfigureAwait(false);
        await EnsureValidationSucceededAsync(response, "UpdatePropertiesByName", ct).ConfigureAwait(false);
    }

    private async Task<long> GenerateProductionFileAsync(long projectId, CancellationToken ct)
    {
        var url = $"{_t4tBaseUrl}/t4t/api/v1/projects/{projectId}/generate";
        using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"t4tapi GenerateProductionFile failed ({(int)response.StatusCode}): {body}");
        }

        using var doc = JsonDocument.Parse(body);
        return ExtractLongId(doc.RootElement, "downloadId", "id");
    }

    private async Task<byte[]> DownloadProductionFileAsync(long projectId, long downloadId, CancellationToken ct)
    {
        var url = $"{_t4tBaseUrl}/t4t/api/v1/projects/{projectId}/productionfile?downloadId={downloadId}";
        using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var errBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw new InvalidOperationException(
                $"t4tapi DownloadProductionFile failed ({(int)response.StatusCode}): {errBody}");
        }

        return await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    private async Task DeleteProjectBestEffortAsync(long projectId)
    {
        try
        {
            if (_t4tBaseUrl is null)
            {
                return;
            }

            var url = $"{_t4tBaseUrl}/t4t/api/v1/projects/{projectId}";
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _http.DeleteAsync(url, cts.Token).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort project cleanup.
        }
    }

    private static async Task EnsureValidationSucceededAsync(HttpResponseMessage response, string operation, CancellationToken ct)
    {
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"t4tapi {operation} failed ({(int)response.StatusCode}): {body}");
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            return;
        }

        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var isValid = true;
        if (TryGetPropertyIgnoreCase(doc.RootElement, "isValid", out var isValidElem) &&
            (isValidElem.ValueKind == JsonValueKind.False || isValidElem.ValueKind == JsonValueKind.True))
        {
            isValid = isValidElem.GetBoolean();
        }

        var errorMessages = new List<string>();
        foreach (var errPropName in new[] { "errors", "validationErrors" })
        {
            if (TryGetPropertyIgnoreCase(doc.RootElement, errPropName, out var errorsElem) &&
                errorsElem.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in errorsElem.EnumerateArray())
                {
                    errorMessages.Add(item.ValueKind == JsonValueKind.String ? item.GetString() ?? string.Empty : item.GetRawText());
                }
            }
        }

        if (!isValid || errorMessages.Count > 0)
        {
            var detail = errorMessages.Count > 0 ? string.Join("; ", errorMessages) : body;
            throw new InvalidOperationException($"t4tapi {operation} validation failed: {detail}");
        }
    }

    private async Task WaitForServicesHealthyAsync(string t4tBaseUrl, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(StartupTimeout);

        var ddfHealthy = false;
        var ddStoreHealthy = false;
        var t4tHealthy = false;

        while (!timeoutCts.IsCancellationRequested)
        {
            foreach (var proc in _processes)
            {
                if (proc.HasExited)
                {
                    throw new InvalidOperationException(
                        $"T4TP OnPrem service PID {proc.Id} exited prematurely with code {proc.ExitCode}. Recent logs:\n{FormatRecentLogs()}");
                }
            }

            if (!ddfHealthy)
            {
                try
                {
                    using var resp = await _http.GetAsync($"http://127.0.0.1:{Ddf2FfPort}/ddf2ff/ping", timeoutCts.Token)
                        .ConfigureAwait(false);
                    ddfHealthy = resp.IsSuccessStatusCode;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    ddfHealthy = false;
                }
            }

            if (!ddStoreHealthy)
            {
                try
                {
                    using var resp = await _http.GetAsync($"http://127.0.0.1:{DdStorePort}/ddstore/api/v1/version", timeoutCts.Token)
                        .ConfigureAwait(false);
                    ddStoreHealthy = true;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    ddStoreHealthy = false;
                }
            }

            if (!t4tHealthy)
            {
                try
                {
                    using var resp = await _http.GetAsync($"{t4tBaseUrl}/t4t/api/v1/version", timeoutCts.Token)
                        .ConfigureAwait(false);
                    t4tHealthy = resp.IsSuccessStatusCode;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    t4tHealthy = false;
                }
            }

            if (ddfHealthy && ddStoreHealthy && t4tHealthy)
            {
                return;
            }

            await Task.Delay(150, timeoutCts.Token).ConfigureAwait(false);
        }

        throw new TimeoutException(
            $"Timed out waiting for T4TP OnPrem services (ddf={ddfHealthy}, ddstore={ddStoreHealthy}, t4t={t4tHealthy}). Recent logs:\n{FormatRecentLogs()}");
    }

    private void SpawnManagedProcess(string label, string fileName, string arguments, string workingDirectory)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        var proc = new Process { StartInfo = psi };
        proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                RecordLog($"[{label}] {e.Data}");
            }
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                RecordLog($"[{label}:err] {e.Data}");
            }
        };

        if (!proc.Start())
        {
            throw new InvalidOperationException($"Failed to start T4TP OnPrem service '{label}'.");
        }

        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        _jobObject!.AssignProcess(proc);
        _processes.Add(proc);
        lock (_spawnedProcessIds)
        {
            _spawnedProcessIds.Add(proc.Id);
        }

        RecordLog($"Started {label} (PID {proc.Id})");
    }

    private async Task StopChildrenAsync()
    {
        foreach (var proc in _processes)
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                }

                using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await proc.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort process cleanup.
            }
            finally
            {
                proc.Dispose();
            }
        }

        _processes.Clear();
        _jobObject?.Dispose();
        _jobObject = null;
        _started = false;
        _t4tBaseUrl = null;
    }

    private void RecordLog(string line)
    {
        _logBuffer.Enqueue(line);
        while (_logBuffer.Count > 60)
        {
            _logBuffer.TryDequeue(out _);
        }

        _diagnosticLog?.Invoke(line);
    }

    private string FormatRecentLogs() => string.Join(Environment.NewLine, _logBuffer.ToArray());

    private static string FindSelfContainedRunnerExecutable()
    {
        var assemblyDir = Path.GetDirectoryName(typeof(T4tpOnPremEngine).Assembly.Location);
        if (!string.IsNullOrWhiteSpace(assemblyDir))
        {
            var assemblyRelativeCandidate = Path.Combine(assemblyDir, "BlackLightProgrammer.Adapter.T4TP.exe");
            if (File.Exists(assemblyRelativeCandidate))
            {
                return assemblyRelativeCandidate;
            }
        }

        var candidate = Path.Combine(AppContext.BaseDirectory, "BlackLightProgrammer.Adapter.T4TP.exe");
        if (File.Exists(candidate))
        {
            return candidate;
        }

        throw new FileNotFoundException(
            $"Self-contained assembly runner executable not found at '{candidate}'.");
    }

    private static void EnsurePortAvailable(int port, string serviceName)
    {
        var listener = new TcpListener(IPAddress.Loopback, port);
        try
        {
            listener.Start();
        }
        catch (SocketException ex)
        {
            throw new InvalidOperationException(
                $"Loopback TCP port {port} required for {serviceName} is already occupied.", ex);
        }
        finally
        {
            listener.Stop();
        }
    }

    private static int AllocateEphemeralLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    private static long ExtractLongId(JsonElement element, params string[] names)
    {
        if (TryExtractLongId(element, out var result, names))
        {
            return result;
        }

        throw new InvalidOperationException($"Expected numeric ID in JSON response: {element.GetRawText()}");
    }

    private static bool TryExtractLongId(JsonElement element, out long id, params string[] names)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out id))
        {
            return true;
        }

        if (element.ValueKind == JsonValueKind.String &&
            long.TryParse(element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out id))
        {
            return true;
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var name in names)
            {
                if (TryGetPropertyIgnoreCase(element, name, out var prop))
                {
                    if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out id))
                    {
                        return true;
                    }

                    if (prop.ValueKind == JsonValueKind.String &&
                        long.TryParse(prop.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out id))
                    {
                        return true;
                    }
                }
            }
        }

        id = 0;
        return false;
    }

    private static string? GetOptionalString(JsonElement obj, string propertyName)
    {
        if (obj.ValueKind != JsonValueKind.Object || !TryGetPropertyIgnoreCase(obj, propertyName, out var prop))
        {
            return null;
        }

        return prop.ValueKind switch
        {
            JsonValueKind.String => prop.GetString(),
            JsonValueKind.Number => prop.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };
    }

    private static string? GetPropertyValueString(JsonElement obj, string propertyName)
    {
        if (obj.ValueKind != JsonValueKind.Object || !TryGetPropertyIgnoreCase(obj, propertyName, out var prop))
        {
            return null;
        }

        return prop.ValueKind switch
        {
            JsonValueKind.String => prop.GetString(),
            JsonValueKind.Number => prop.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Null => null,
            _ => prop.GetRawText()
        };
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static bool TryParseDouble(string raw, out double result) =>
        double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out result) &&
        double.IsFinite(result);
}
