using System.Collections.ObjectModel;
using System.Text.Json;

namespace BlackLightProgrammer.Core.Services;

public sealed class PortBindingStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _filePath;
    private readonly object _syncLock = new();

    public PortBindingStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = Path.GetFullPath(filePath);
    }

    public IReadOnlyDictionary<string, string> LoadBindings()
    {
        lock (_syncLock)
        {
            var map = ReadMapUnsafe();
            return new ReadOnlyDictionary<string, string>(map);
        }
    }

    public void SaveBinding(string portId, string brandId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(portId);
        ArgumentException.ThrowIfNullOrWhiteSpace(brandId);

        lock (_syncLock)
        {
            var map = ReadMapUnsafe();
            map.Remove(portId);
            map[portId] = brandId;
            WriteMapUnsafe(map);
        }
    }

    public void RemoveBinding(string portId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(portId);

        lock (_syncLock)
        {
            var map = ReadMapUnsafe();
            if (map.Remove(portId))
            {
                WriteMapUnsafe(map);
            }
        }
    }

    public string? ResolveBrandForPort(string portId)
    {
        if (string.IsNullOrWhiteSpace(portId))
        {
            return null;
        }

        lock (_syncLock)
        {
            var map = ReadMapUnsafe();
            return map.TryGetValue(portId, out var brandId) ? brandId : null;
        }
    }

    private Dictionary<string, string> ReadMapUnsafe()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(_filePath))
        {
            return result;
        }

        var json = File.ReadAllText(_filePath);
        if (string.IsNullOrWhiteSpace(json))
        {
            return result;
        }

        var raw = JsonSerializer.Deserialize<Dictionary<string, string>>(json, SerializerOptions);
        if (raw is null)
        {
            return result;
        }

        foreach (var kvp in raw)
        {
            if (!string.IsNullOrWhiteSpace(kvp.Key) && !string.IsNullOrWhiteSpace(kvp.Value))
            {
                result[kvp.Key] = kvp.Value;
            }
        }

        return result;
    }

    private void WriteMapUnsafe(Dictionary<string, string> map)
    {
        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(map, SerializerOptions);
        var tempPath = Path.Combine(
            string.IsNullOrWhiteSpace(directory) ? "." : directory,
            $".{Path.GetFileName(_filePath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }
}
