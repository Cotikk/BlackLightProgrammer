using System.Text.Json;
using System.Text.Json.Serialization;

namespace BlackLightProgrammer.Core.Rpc;

public static class JsonRpcSerializer
{
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    public static JsonElement? ToJsonElement<T>(T? value)
    {
        if (value is null)
        {
            return null;
        }

        return value is JsonElement element
            ? element
            : JsonSerializer.SerializeToElement(value, Options);
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}

public sealed record JsonRpcError(
    int Code,
    string Message,
    JsonElement? Data = null);

public sealed record JsonRpcRequest(
    string Jsonrpc,
    string Id,
    string Method,
    JsonElement? Params = null)
{
    public static JsonRpcRequest Create(string id, string method, object? @params = null) =>
        new("2.0", id, method, JsonRpcSerializer.ToJsonElement(@params));
}

public sealed record JsonRpcResponse(
    string Jsonrpc,
    string Id,
    JsonElement? Result = null,
    JsonRpcError? Error = null)
{
    public static JsonRpcResponse Success(string id, object? result = null) =>
        new("2.0", id, JsonRpcSerializer.ToJsonElement(result));

    public static JsonRpcResponse Failure(string id, int code, string message, object? data = null) =>
        new("2.0", id, null, new JsonRpcError(code, message, JsonRpcSerializer.ToJsonElement(data)));
}

public sealed record JsonRpcNotification(
    string Jsonrpc,
    string Method,
    JsonElement? Params = null)
{
    public static JsonRpcNotification Create(string method, object? @params = null) =>
        new("2.0", method, JsonRpcSerializer.ToJsonElement(@params));
}

public sealed class JsonRpcProtocolException : Exception
{
    public string? RawLine { get; }

    public JsonRpcProtocolException(string message, string? rawLine = null, Exception? innerException = null)
        : base(message, innerException)
    {
        RawLine = rawLine;
    }
}
