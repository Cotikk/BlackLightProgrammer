using System.Text.Json;

namespace BlackLightProgrammer.Core.Rpc;

public sealed class JsonRpcLineChannel
{
    public const string ProtocolPrefix = "BLP-RPC:";

    private readonly TextReader _reader;
    private readonly TextWriter _writer;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public JsonRpcLineChannel(TextReader reader, TextWriter writer)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
    }

    public async Task WriteMessageAsync<T>(T message, CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(message, JsonRpcSerializer.Options);
        var framedLine = ProtocolPrefix + json + "\n";

        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _writer.WriteAsync(framedLine.AsMemory(), ct).ConfigureAwait(false);
            await _writer.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<JsonDocument?> ReadNextMessageAsync(
        Action<string>? onStrayStdoutLine,
        CancellationToken ct = default)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var line = await _reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null)
            {
                return null;
            }

            if (!line.StartsWith(ProtocolPrefix, StringComparison.Ordinal))
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    onStrayStdoutLine?.Invoke(line);
                }

                continue;
            }

            var payload = line[ProtocolPrefix.Length..];
            if (string.IsNullOrWhiteSpace(payload))
            {
                throw new JsonRpcProtocolException("Empty JSON-RPC payload after protocol prefix.", line);
            }

            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(payload);
            }
            catch (JsonException ex)
            {
                throw new JsonRpcProtocolException($"Malformed JSON-RPC payload: {ex.Message}", line, ex);
            }

            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                document.Dispose();
                throw new JsonRpcProtocolException("JSON-RPC payload must be a JSON object.", line);
            }

            return document;
        }
    }
}
