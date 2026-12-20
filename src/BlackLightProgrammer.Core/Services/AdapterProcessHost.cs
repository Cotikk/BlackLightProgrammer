using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using BlackLightProgrammer.Core.Models;
using BlackLightProgrammer.Core.Rpc;

namespace BlackLightProgrammer.Core.Services;

public sealed record AdapterLaunchSpec(
    string BrandId,
    string ExecutablePath,
    string Arguments,
    string? WorkingDirectory = null,
    IReadOnlyDictionary<string, string>? Environment = null);

public sealed class AdapterCrashedException : Exception
{
    public AdapterCrashedException()
        : base("The adapter process terminated unexpectedly.")
    {
    }

    public AdapterCrashedException(string message)
        : base(message)
    {
    }

    public AdapterCrashedException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}

public sealed class AdapterRpcException : Exception
{
    public int ErrorCode { get; }

    public JsonElement? ErrorData { get; }

    public AdapterRpcException(int errorCode, string message, JsonElement? errorData = null)
        : base(message)
    {
        ErrorCode = errorCode;
        ErrorData = errorData;
    }
}

public sealed class AdapterProcessHost : IAdapterClient, IAsyncDisposable
{
    private sealed class ProcessSession
    {
        public Process Process { get; }
        public JsonRpcLineChannel Channel { get; }
        public CancellationTokenSource ShutdownCts { get; } = new();
        public ConcurrentDictionary<string, TaskCompletionSource<JsonRpcResponse>> PendingRequests { get; } = new(StringComparer.Ordinal);
        public TaskCompletionSource TerminationCompleted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task StdoutLoopTask { get; set; } = Task.CompletedTask;
        public Task StderrLoopTask { get; set; } = Task.CompletedTask;
        public Task ExitWatcherTask { get; set; } = Task.CompletedTask;
        public volatile bool IntentionalShutdown;
        public volatile AdapterCrashedException? CrashException;
        public int Terminated;

        public ProcessSession(Process process, JsonRpcLineChannel channel)
        {
            Process = process;
            Channel = channel;
        }
    }

    private readonly AdapterLaunchSpec _spec;
    private readonly TransportLeaseManager _leaseManager;
    private readonly TimeSpan _defaultTimeout;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly object _sessionLock = new();

    private ProcessSession? _activeSession;
    private Task? _retiredCleanupTask;
    private AdapterCrashedException? _lastCrashException;
    private bool _disposed;
    private long _nextRequestId;

    public AdapterProcessHost(
        AdapterLaunchSpec spec,
        TransportLeaseManager leaseManager)
        : this(spec, leaseManager, TimeSpan.FromSeconds(30))
    {
    }

    public AdapterProcessHost(
        AdapterLaunchSpec spec,
        TransportLeaseManager leaseManager,
        TimeSpan defaultTimeout)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentException.ThrowIfNullOrWhiteSpace(spec.BrandId);
        ArgumentException.ThrowIfNullOrWhiteSpace(spec.ExecutablePath);
        ArgumentNullException.ThrowIfNull(leaseManager);

        if (defaultTimeout <= TimeSpan.Zero && defaultTimeout != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(
                nameof(defaultTimeout),
                defaultTimeout,
                "Timeout must be positive or Timeout.InfiniteTimeSpan.");
        }

        _spec = spec;
        _leaseManager = leaseManager;
        _defaultTimeout = defaultTimeout;
    }

    public string BrandId => _spec.BrandId;

    public bool IsRunning
    {
        get
        {
            lock (_sessionLock)
            {
                return !_disposed &&
                       _activeSession is { } session &&
                       Volatile.Read(ref session.Terminated) == 0 &&
                       !SafeHasExited(session.Process);
            }
        }
    }

    public event EventHandler<string>? DiagnosticLineReceived;

    public event EventHandler<CaptureFrameEntry>? CaptureFrameReceived;

    public async Task StartAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _lifecycleLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ProcessSession? sessionToRetire = null;
            lock (_sessionLock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                if (_activeSession is { } existing)
                {
                    if (Volatile.Read(ref existing.Terminated) == 0 &&
                        !SafeHasExited(existing.Process))
                    {
                        return;
                    }

                    sessionToRetire = existing;
                }
                else
                {
                    _lastCrashException = null;
                }
            }

            if (sessionToRetire is not null)
            {
                await TerminateSessionAsync(
                    sessionToRetire,
                    "Retiring terminated adapter session before restart.",
                    innerException: null).ConfigureAwait(false);

                ct.ThrowIfCancellationRequested();

                lock (_sessionLock)
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    if (ReferenceEquals(_activeSession, sessionToRetire))
                    {
                        _activeSession = null;
                    }

                    _lastCrashException = null;
                }
            }

            var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            var startInfo = new ProcessStartInfo
            {
                FileName = _spec.ExecutablePath,
                Arguments = _spec.Arguments ?? string.Empty,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardInputEncoding = utf8NoBom,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            if (!string.IsNullOrWhiteSpace(_spec.WorkingDirectory))
            {
                startInfo.WorkingDirectory = _spec.WorkingDirectory;
            }

            if (_spec.Environment is not null)
            {
                foreach (var (key, value) in _spec.Environment)
                {
                    startInfo.Environment[key] = value;
                }
            }

            var process = new Process
            {
                StartInfo = startInfo,
                EnableRaisingEvents = true
            };

            try
            {
                if (!process.Start())
                {
                    throw new InvalidOperationException(
                        $"Failed to start adapter process '{_spec.ExecutablePath}' for brand '{_spec.BrandId}'.");
                }
            }
            catch
            {
                process.Dispose();
                throw;
            }

            var channel = new JsonRpcLineChannel(process.StandardOutput, process.StandardInput);
            var session = new ProcessSession(process, channel);

            lock (_sessionLock)
            {
                if (_disposed)
                {
                    session.IntentionalShutdown = true;
                }
                else
                {
                    _activeSession = session;
                }
            }

            if (session.IntentionalShutdown)
            {
                await TerminateSessionAsync(session, "Host disposed during startup.", innerException: null).ConfigureAwait(false);
                _leaseManager.ForceRelease(_spec.BrandId);
                throw new ObjectDisposedException(nameof(AdapterProcessHost));
            }

            session.StdoutLoopTask = Task.Run(() => ReadStdoutLoopAsync(session), CancellationToken.None);
            session.StderrLoopTask = Task.Run(() => ReadStderrLoopAsync(session), CancellationToken.None);
            session.ExitWatcherTask = Task.Run(() => WatchProcessExitAsync(session), CancellationToken.None);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public Task<AdapterCapabilities> GetCapabilitiesAsync(CancellationToken ct = default) =>
        InvokeAsync<AdapterCapabilities>("adapter.getCapabilities", null, ct);

    public async Task<IReadOnlyList<DevicePortInfo>> ListPortsAsync(CancellationToken ct = default) =>
        await InvokeAsync<List<DevicePortInfo>>("adapter.listPorts", null, ct).ConfigureAwait(false);

    public async Task<IReadOnlyList<DriverModelSummary>> ListModelsAsync(CancellationToken ct = default) =>
        await InvokeAsync<List<DriverModelSummary>>("adapter.listModels", null, ct).ConfigureAwait(false);

    public Task<DriverSchema> GetModelSchemaAsync(string modelId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);
        return InvokeAsync<DriverSchema>("adapter.getModelSchema", new { modelId }, ct);
    }

    public async Task ConnectAsync(string portId, TransportKind transportKind, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(portId);
        await InvokeRawAsync("adapter.connect", new { portId, transportKind }, ct).ConfigureAwait(false);
    }

    public async Task DisconnectAsync(CancellationToken ct = default)
    {
        await InvokeRawAsync("adapter.disconnect", null, ct).ConfigureAwait(false);
    }

    public Task<DriverSnapshot> ReadDriverAsync(string? modelId = null, TargetAddress? target = null, CancellationToken ct = default)
    {
        string? normalizedModelId = string.IsNullOrWhiteSpace(modelId) ? null : modelId.Trim();
        return InvokeAsync<DriverSnapshot>("adapter.readDriver", new { modelId = normalizedModelId, target }, ct);
    }

    public Task<DriverPresenceProbeResult> ProbeDriverPresenceAsync(
        string? hintModelId = null,
        TargetAddress? target = null,
        CancellationToken ct = default)
    {
        string? normalizedModelId = string.IsNullOrWhiteSpace(hintModelId) ? null : hintModelId.Trim();
        return InvokeAsync<DriverPresenceProbeResult>("adapter.probeDriverPresence", new { modelId = normalizedModelId, target }, ct);
    }

    public async Task WriteDriverAsync(DriverSnapshot snapshot, TargetAddress? target = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        await InvokeRawAsync("adapter.writeDriver", new { snapshot, target }, ct).ConfigureAwait(false);
    }

    public Task<DriverSnapshot> ReadProgrammerAsync(string? modelId = null, CancellationToken ct = default)
    {
        string? normalizedModelId = string.IsNullOrWhiteSpace(modelId) ? null : modelId.Trim();
        return InvokeAsync<DriverSnapshot>("adapter.readProgrammer", new { modelId = normalizedModelId }, ct);
    }

    public async Task WriteProgrammerAsync(DriverSnapshot snapshot, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        await InvokeRawAsync("adapter.writeProgrammer", new { snapshot }, ct).ConfigureAwait(false);
    }

    public Task<VendorFileData> ImportVendorFileAsync(string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return InvokeAsync<VendorFileData>("adapter.importVendorFile", new { path }, ct);
    }

    public async Task ExportVendorFileAsync(string path, DriverSnapshot snapshot, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(snapshot);
        await InvokeRawAsync("adapter.exportVendorFile", new { path, snapshot }, ct).ConfigureAwait(false);
    }

    public async Task<TResult> InvokeAsync<TResult>(
        string method,
        object? @params = null,
        CancellationToken ct = default)
    {
        var result = await InvokeRawAsync(method, @params, ct).ConfigureAwait(false);
        if (result is null ||
            result.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            throw new JsonRpcProtocolException(
                $"Adapter '{_spec.BrandId}' returned an empty result for method '{method}'.");
        }

        var value = result.Value.Deserialize<TResult>(JsonRpcSerializer.Options);
        if (value is null)
        {
            throw new JsonRpcProtocolException(
                $"Adapter '{_spec.BrandId}' returned null when deserializing '{typeof(TResult).Name}' for method '{method}'.");
        }

        return value;
    }

    public async Task<JsonElement?> InvokeRawAsync(
        string method,
        object? @params = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ct.ThrowIfCancellationRequested();

        ProcessSession? session;
        AdapterCrashedException? lastCrash;
        lock (_sessionLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            session = _activeSession;
            lastCrash = _lastCrashException;
        }

        if (session is null)
        {
            if (lastCrash is not null)
            {
                throw new AdapterCrashedException(lastCrash.Message, lastCrash);
            }

            throw new InvalidOperationException(
                $"Adapter '{_spec.BrandId}' has not been started. Call {nameof(StartAsync)} first.");
        }

        var requestId = Interlocked.Increment(ref _nextRequestId).ToString(CultureInfo.InvariantCulture);
        var request = JsonRpcRequest.Create(requestId, method, @params);
        var tcs = new TaskCompletionSource<JsonRpcResponse>(TaskCreationOptions.RunContinuationsAsynchronously);

        if (!session.PendingRequests.TryAdd(requestId, tcs))
        {
            throw new InvalidOperationException($"Duplicate JSON-RPC request ID '{requestId}'.");
        }

        // Guard against racing with session termination right as the request is registered.
        if (Volatile.Read(ref session.Terminated) != 0)
        {
            if (session.PendingRequests.TryRemove(requestId, out _))
            {
                await session.TerminationCompleted.Task.ConfigureAwait(false);
                throw CreateTerminationException(session, "Session terminated before request was sent.", null);
            }
        }

        using var timeoutCts = _defaultTimeout == Timeout.InfiniteTimeSpan
            ? new CancellationTokenSource()
            : new CancellationTokenSource(_defaultTimeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        using var registration = linkedCts.Token.Register(() =>
        {
            if (session.PendingRequests.TryRemove(requestId, out var pendingTcs))
            {
                if (ct.IsCancellationRequested)
                {
                    pendingTcs.TrySetCanceled(ct);
                }
                else
                {
                    pendingTcs.TrySetException(new TimeoutException(
                        $"JSON-RPC call '{method}' on adapter '{_spec.BrandId}' timed out after {_defaultTimeout.TotalSeconds:0.##}s."));
                }
            }
        });

        try
        {
            try
            {
                await session.Channel.WriteMessageAsync(request, linkedCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (linkedCts.IsCancellationRequested)
            {
                // Let the cancellation registration / await tcs.Task surface the cancellation or timeout consistently.
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                if (session.PendingRequests.TryRemove(requestId, out _))
                {
                    await TerminateSessionAsync(
                        session,
                        $"Failed while writing JSON-RPC method '{method}' to adapter stdin.",
                        ex).ConfigureAwait(false);
                    throw CreateTerminationException(session, $"Adapter '{_spec.BrandId}' crashed while sending '{method}'.", ex);
                }
            }

            var response = await tcs.Task.ConfigureAwait(false);
            if (response.Error is not null)
            {
                throw new AdapterRpcException(
                    response.Error.Code,
                    response.Error.Message,
                    response.Error.Data);
            }

            return response.Result;
        }
        finally
        {
            session.PendingRequests.TryRemove(requestId, out _);
        }
    }

    public async ValueTask DisposeAsync()
    {
        ProcessSession? sessionToStop;

        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_sessionLock)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                sessionToStop = _activeSession;
                _activeSession = null;
            }

            if (sessionToStop is not null)
            {
                sessionToStop.IntentionalShutdown = true;
            }
        }
        finally
        {
            _lifecycleLock.Release();
        }

        if (sessionToStop is not null)
        {
            await TerminateSessionAsync(sessionToStop, "Host disposed.", innerException: null).ConfigureAwait(false);
            _leaseManager.ForceRelease(_spec.BrandId);
        }

        Task? retiredCleanup;
        lock (_sessionLock)
        {
            retiredCleanup = _retiredCleanupTask;
            _retiredCleanupTask = null;
        }

        if (retiredCleanup is not null)
        {
            await Task.WhenAny(retiredCleanup, Task.Delay(1000)).ConfigureAwait(false);
        }

        _lifecycleLock.Dispose();
    }

    private async Task ReadStdoutLoopAsync(ProcessSession session)
    {
        try
        {
            while (!session.ShutdownCts.IsCancellationRequested)
            {
                using var doc = await session.Channel.ReadNextMessageAsync(
                    onStrayStdoutLine: EmitDiagnosticLine,
                    ct: session.ShutdownCts.Token).ConfigureAwait(false);

                if (doc is null)
                {
                    await TerminateSessionAsync(
                        session,
                        "Adapter stdout closed unexpectedly (EOF).",
                        innerException: null).ConfigureAwait(false);
                    return;
                }

                HandleIncomingDocument(session, doc);
            }
        }
        catch (OperationCanceledException) when (session.ShutdownCts.IsCancellationRequested)
        {
            // Expected during intentional shutdown.
        }
        catch (Exception ex)
        {
            await TerminateSessionAsync(
                session,
                $"Adapter RPC reader failed: {ex.Message}",
                innerException: ex).ConfigureAwait(false);
        }
    }

    private async Task ReadStderrLoopAsync(ProcessSession session)
    {
        try
        {
            while (!session.ShutdownCts.IsCancellationRequested)
            {
                var line = await session.Process.StandardError.ReadLineAsync(session.ShutdownCts.Token).ConfigureAwait(false);
                if (line is null)
                {
                    return;
                }

                if (!string.IsNullOrWhiteSpace(line))
                {
                    EmitDiagnosticLine(line);
                }
            }
        }
        catch (OperationCanceledException) when (session.ShutdownCts.IsCancellationRequested)
        {
            // Expected during shutdown.
        }
        catch (Exception ex)
        {
            EmitDiagnosticLine($"[{_spec.BrandId}] stderr reader error: {ex.Message}");
        }
    }

    private async Task WatchProcessExitAsync(ProcessSession session)
    {
        try
        {
            await session.Process.WaitForExitAsync(session.ShutdownCts.Token).ConfigureAwait(false);

            // Allow stdout loop a short window to drain buffered lines before EOF triggers termination.
            await Task.WhenAny(session.StdoutLoopTask, Task.Delay(150, session.ShutdownCts.Token)).ConfigureAwait(false);

            if (Volatile.Read(ref session.Terminated) == 0)
            {
                var exitCode = SafeExitCode(session.Process);
                var suffix = exitCode.HasValue ? $" with exit code {exitCode.Value}" : string.Empty;
                await TerminateSessionAsync(
                    session,
                    $"Adapter process exited unexpectedly{suffix}.",
                    innerException: null).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (session.ShutdownCts.IsCancellationRequested)
        {
            // Expected during shutdown.
        }
        catch (Exception ex)
        {
            if (Volatile.Read(ref session.Terminated) == 0)
            {
                await TerminateSessionAsync(
                    session,
                    $"Adapter exit watcher error: {ex.Message}",
                    innerException: ex).ConfigureAwait(false);
            }
        }
    }

    private void HandleIncomingDocument(ProcessSession session, JsonDocument doc)
    {
        var root = doc.RootElement;

        if (root.TryGetProperty("id", out var idElement) &&
            idElement.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined)
        {
            var id = idElement.ValueKind == JsonValueKind.String
                ? idElement.GetString()
                : idElement.GetRawText();

            JsonRpcResponse? response;
            try
            {
                response = root.Deserialize<JsonRpcResponse>(JsonRpcSerializer.Options);
                if (response is not null)
                {
                    if (response.Result is JsonElement resultEl)
                    {
                        response = response with { Result = resultEl.Clone() };
                    }

                    if (response.Error?.Data is JsonElement dataEl)
                    {
                        response = response with { Error = response.Error with { Data = dataEl.Clone() } };
                    }
                }
            }
            catch (Exception ex)
            {
                EmitDiagnosticLine($"[{_spec.BrandId}] Failed to parse JSON-RPC response for id '{id}': {ex.Message}");
                return;
            }

            if (!string.IsNullOrEmpty(id) &&
                response is not null &&
                session.PendingRequests.TryRemove(id, out var tcs))
            {
                tcs.TrySetResult(response);
            }
            else
            {
                EmitDiagnosticLine($"[{_spec.BrandId}] Ignoring unmatched JSON-RPC response id '{id}'.");
            }

            return;
        }

        if (root.TryGetProperty("method", out var methodElement) &&
            methodElement.ValueKind == JsonValueKind.String)
        {
            var method = methodElement.GetString();
            if (string.Equals(method, "capture.frame", StringComparison.Ordinal))
            {
                if (root.TryGetProperty("params", out var paramsElement) &&
                    paramsElement.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined)
                {
                    try
                    {
                        var frame = paramsElement.Deserialize<CaptureFrameEntry>(JsonRpcSerializer.Options);
                        if (frame is not null)
                        {
                            EmitCaptureFrame(frame);
                        }
                    }
                    catch (Exception ex)
                    {
                        EmitDiagnosticLine($"[{_spec.BrandId}] Failed to parse capture.frame notification: {ex.Message}");
                    }
                }

                return;
            }

            EmitDiagnosticLine($"[{_spec.BrandId}] Received unhandled JSON-RPC notification '{method}'.");
        }
    }

    private async Task TerminateSessionAsync(ProcessSession session, string reason, Exception? innerException)
    {
        if (Interlocked.Exchange(ref session.Terminated, 1) != 0)
        {
            await session.TerminationCompleted.Task.ConfigureAwait(false);
            return;
        }

        try
        {
            var isIntentional = session.IntentionalShutdown;

            if (isIntentional)
            {
                try
                {
                    session.Process.StandardInput.Close();
                }
                catch
                {
                    // Ignore stdin close errors if process already exited.
                }
            }

            if (!SafeHasExited(session.Process))
            {
                try
                {
                    await Task.WhenAny(
                        session.Process.WaitForExitAsync(),
                        Task.Delay(isIntentional ? 500 : 50)).ConfigureAwait(false);
                }
                catch
                {
                    // Ignore wait errors while terminating session.
                }

                if (!SafeHasExited(session.Process))
                {
                    TryKillProcessTree(session.Process);
                    await Task.WhenAny(
                        session.Process.WaitForExitAsync(),
                        Task.Delay(isIntentional ? 500 : 50)).ConfigureAwait(false);
                }
            }

            var exitCode = SafeExitCode(session.Process);
            var exitInfo = exitCode.HasValue ? $" (exit code {exitCode.Value})" : string.Empty;
            var crashMessage = $"Adapter '{_spec.BrandId}' terminated unexpectedly{exitInfo}: {reason}";
            var crashException = isIntentional
                ? null
                : new AdapterCrashedException(crashMessage, innerException);

            session.CrashException = crashException;

            // Only mutate host-level state and release the brand lease if this session still owns _activeSession.
            // Release the lease BEFORE clearing _activeSession / setting _lastCrashException inside _sessionLock,
            // and BEFORE failing pending TCSs so callers waking from AdapterCrashedException or calling StartAsync
            // never observe a released session while ActiveLease is still held or get a restarted lease revoked.
            lock (_sessionLock)
            {
                if (ReferenceEquals(_activeSession, session))
                {
                    _leaseManager.ForceRelease(_spec.BrandId);
                    _activeSession = null;
                    if (crashException is not null)
                    {
                        _lastCrashException = crashException;
                    }
                }
            }

            try
            {
                session.ShutdownCts.Cancel();
            }
            catch
            {
                // Ignore cancellation errors.
            }

            foreach (var key in session.PendingRequests.Keys)
            {
                if (session.PendingRequests.TryRemove(key, out var pendingTcs))
                {
                    pendingTcs.TrySetException(
                        isIntentional
                            ? new ObjectDisposedException(nameof(AdapterProcessHost))
                            : new AdapterCrashedException(crashMessage, innerException));
                }
            }

            var cleanupTask = Task.Run(async () =>
            {
                try
                {
                    var drain = Task.WhenAll(
                        IgnoreTaskFailure(session.StdoutLoopTask),
                        IgnoreTaskFailure(session.StderrLoopTask),
                        IgnoreTaskFailure(session.ExitWatcherTask));
                    await Task.WhenAny(drain, Task.Delay(1000)).ConfigureAwait(false);
                }
                finally
                {
                    session.ShutdownCts.Dispose();
                    session.Process.Dispose();
                }
            });

            lock (_sessionLock)
            {
                _retiredCleanupTask = cleanupTask;
            }
        }
        finally
        {
            session.TerminationCompleted.TrySetResult();
        }
    }

    private Exception CreateTerminationException(ProcessSession session, string fallbackMessage, Exception? innerException)
    {
        if (session.IntentionalShutdown)
        {
            return new ObjectDisposedException(nameof(AdapterProcessHost));
        }

        if (session.CrashException is { } sessionCrash)
        {
            return new AdapterCrashedException(sessionCrash.Message, sessionCrash);
        }

        lock (_sessionLock)
        {
            if (_lastCrashException is not null)
            {
                return new AdapterCrashedException(_lastCrashException.Message, _lastCrashException);
            }
        }

        return new AdapterCrashedException(fallbackMessage, innerException);
    }

    private void EmitDiagnosticLine(string line)
    {
        try
        {
            DiagnosticLineReceived?.Invoke(this, line);
        }
        catch
        {
            // Never let subscriber exceptions crash background reader loops.
        }
    }

    private void EmitCaptureFrame(CaptureFrameEntry frame)
    {
        try
        {
            CaptureFrameReceived?.Invoke(this, frame);
        }
        catch (Exception ex)
        {
            EmitDiagnosticLine($"[{_spec.BrandId}] CaptureFrameReceived subscriber error: {ex.Message}");
        }
    }

    private static bool SafeHasExited(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch
        {
            return true;
        }
    }

    private static int? SafeExitCode(Process process)
    {
        try
        {
            return process.HasExited ? process.ExitCode : null;
        }
        catch
        {
            return null;
        }
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Process may have exited concurrently.
        }
    }

    private static async Task IgnoreTaskFailure(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch
        {
            // Ignored during shutdown.
        }
    }
}
