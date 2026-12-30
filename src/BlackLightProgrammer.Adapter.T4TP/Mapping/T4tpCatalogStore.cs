using System.IO;
using System.Text;
using BlackLightProgrammer.Core.Models;
using Microsoft.Data.Sqlite;

namespace BlackLightProgrammer.Adapter.T4TP.Mapping;

public sealed record T4tpCatalogEntry(
    long Id,
    string ModelId,
    string BasicCode,
    string Gtin,
    string DeviceTypeName,
    string HwVersion,
    string FwVersion,
    string InterfaceTypeRaw,
    string Brand,
    string XmlRef,
    string FeaFileName,
    IReadOnlyList<TransportKind> SupportedTransports);

public static class T4tpCatalogStore
{
    public static IReadOnlyList<T4tpCatalogEntry> LoadAll(string dbPath, string feaDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dbPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(feaDir);

        var feaFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFiles(feaDir, "*.fea", SearchOption.TopDirectoryOnly))
        {
            var fileName = Path.GetFileName(path);
            feaFiles.TryAdd(fileName, fileName);
        }

        var entries = new List<T4tpCatalogEntry>(1300);
        var usedModelIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly
        };

        using var conn = new SqliteConnection(csb.ConnectionString);
        conn.Open();

        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, BasicCode, Gtin, DeviceTypeName, HwVersion, FwVersion, InterfaceType, Brand, XmlRef
            FROM Ecgs
            ORDER BY Id
            """;

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var id = reader.GetInt64(0);
            var basicCode = reader.IsDBNull(1) ? string.Empty : reader.GetString(1).Trim();
            var gtin = reader.IsDBNull(2) ? string.Empty : reader.GetString(2).Trim();
            var deviceTypeName = reader.IsDBNull(3) ? string.Empty : reader.GetString(3).Trim();
            var hwVersion = reader.IsDBNull(4) ? string.Empty : reader.GetString(4).Trim();
            var fwVersion = reader.IsDBNull(5) ? string.Empty : reader.GetString(5).Trim();
            var interfaceTypeRaw = reader.IsDBNull(6) ? string.Empty : reader.GetString(6).Trim();
            var brand = reader.IsDBNull(7) ? string.Empty : reader.GetString(7).Trim();
            var xmlRef = reader.IsDBNull(8) ? string.Empty : reader.GetString(8).Trim();

            if (string.IsNullOrWhiteSpace(xmlRef))
            {
                continue;
            }

            var expectedFeaName = Path.ChangeExtension(Path.GetFileName(xmlRef), ".fea");
            if (string.IsNullOrWhiteSpace(expectedFeaName) || !feaFiles.TryGetValue(expectedFeaName, out var actualFeaName))
            {
                continue;
            }

            var modelId = EnsureUniqueModelId(usedModelIds, id, basicCode, fwVersion, hwVersion);
            var transports = MapTransports(interfaceTypeRaw);

            entries.Add(new T4tpCatalogEntry(
                Id: id,
                ModelId: modelId,
                BasicCode: basicCode,
                Gtin: gtin,
                DeviceTypeName: deviceTypeName,
                HwVersion: hwVersion,
                FwVersion: fwVersion,
                InterfaceTypeRaw: interfaceTypeRaw,
                Brand: brand,
                XmlRef: xmlRef,
                FeaFileName: actualFeaName,
                SupportedTransports: transports));
        }

        return entries;
    }

    public static DriverModelSummary ToModelSummary(T4tpCatalogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var modelName = string.IsNullOrWhiteSpace(entry.DeviceTypeName)
            ? entry.ModelId
            : entry.DeviceTypeName;
        var series = FormatBrandSeries(entry.Brand);
        var description = $"GTIN {entry.Gtin} | FW {entry.FwVersion} / HW {entry.HwVersion} | {entry.InterfaceTypeRaw}";

        return new DriverModelSummary(
            ModelId: entry.ModelId,
            ModelName: modelName,
            Series: series,
            SupportedTransports: entry.SupportedTransports,
            Description: description);
    }

    public static string FormatBrandSeries(string? rawBrand)
    {
        if (string.IsNullOrWhiteSpace(rawBrand))
        {
            return "Inventronics";
        }

        var trimmed = rawBrand.Trim();
        if (trimmed.StartsWith("BRAND_", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed["BRAND_".Length..].Trim();
        }

        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return "Inventronics";
        }

        return trimmed.ToUpperInvariant() switch
        {
            "OSRAM" => "OSRAM",
            "INVENTRONICS" => "Inventronics",
            "TRIDONIC" => "Tridonic",
            "SOSEN" => "Sosen",
            _ => char.ToUpperInvariant(trimmed[0]) + trimmed[1..].ToLowerInvariant()
        };
    }

    public static IReadOnlyList<TransportKind> MapTransports(string interfaceTypeRaw)
    {
        var list = new List<TransportKind>(3);
        var raw = interfaceTypeRaw ?? string.Empty;

        if (raw.Contains("dali", StringComparison.OrdinalIgnoreCase))
        {
            list.Add(TransportKind.DaliBus);
        }

        if (raw.Contains("nfc", StringComparison.OrdinalIgnoreCase))
        {
            list.Add(TransportKind.FeigNfc);
        }

        if (raw.Contains("otprog", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("inv", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("bt", StringComparison.OrdinalIgnoreCase))
        {
            list.Add(TransportKind.SerialCom);
        }

        if (list.Count == 0)
        {
            list.Add(TransportKind.SerialCom);
        }

        return list;
    }

    private static string EnsureUniqueModelId(
        HashSet<string> usedModelIds,
        long id,
        string basicCode,
        string fwVersion,
        string hwVersion)
    {
        var baseId = !string.IsNullOrWhiteSpace(basicCode) ? basicCode : $"T4T-{id}";
        if (usedModelIds.Add(baseId))
        {
            return baseId;
        }

        var fwSafe = SanitizeToken(fwVersion);
        var hwSafe = SanitizeToken(hwVersion);
        var withVersions = $"{baseId}_FW{fwSafe}_HW{hwSafe}";
        if (usedModelIds.Add(withVersions))
        {
            return withVersions;
        }

        var withId = $"{baseId}_{id}";
        usedModelIds.Add(withId);
        return withId;
    }

    private static string SanitizeToken(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "0";
        }

        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (char.IsLetterOrDigit(ch) || ch == '.' || ch == '-' || ch == '_')
            {
                sb.Append(ch);
            }
        }

        return sb.Length > 0 ? sb.ToString() : "0";
    }
}
