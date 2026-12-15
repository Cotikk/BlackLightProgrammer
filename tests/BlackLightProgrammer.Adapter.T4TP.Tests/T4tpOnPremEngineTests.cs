using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using BlackLightProgrammer.Adapter.T4TP.Mapping;
using BlackLightProgrammer.Adapter.T4TP.OnPrem;
using BlackLightProgrammer.Core.Models;
using Xunit;

namespace BlackLightProgrammer.Adapter.T4TP.Tests;

[CollectionDefinition("T4tpOnPrem", DisableParallelization = true)]
public sealed class T4tpOnPremCollection
{
}

[Collection("T4tpOnPrem")]
public class T4tpOnPremEngineTests
{
    private static string FindRepoSamplePath(string relativePath)
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i <= 8 && current is not null; i++, current = current.Parent)
        {
            var candidate = Path.Combine(current.FullName, relativePath);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException($"Sample file not found: '{relativePath}'.");
    }

    private static (T4tpPayloadPaths Paths, T4tpCatalogEntry Entry, T4tpParsedFeaSchema Schema) LoadAm52320()
    {
        var paths = T4tpPayloadLocator.Resolve();
        var entries = T4tpCatalogStore.LoadAll(paths.DatabasePath, paths.FeaDir);
        var entry = entries.Single(e => string.Equals(e.ModelId, "AM52320", StringComparison.OrdinalIgnoreCase));
        var schema = T4tpFeaSchemaMapper.BuildSchema(entry, Path.Combine(paths.FeaDir, entry.FeaFileName));
        return (paths, entry, schema);
    }

    private static Dictionary<string, ParameterValue> BuildDefaultValues(T4tpParsedFeaSchema parsedSchema) =>
        parsedSchema.Schema.Parameters.ToDictionary(
            p => p.Key,
            p => p.DefaultValue,
            StringComparer.OrdinalIgnoreCase);

    [Fact]
    public async Task ImportAndExport_Real600mASample_UpdatesCurrentTo650AndPreservesModel()
    {
        var (paths, entry, parsedSchema) = LoadAm52320();
        var samplePath = FindRepoSamplePath(Path.Combine("vendors", "samples", "t4tp", "600mA.osrtup"));
        var tempOut = Path.Combine(Path.GetTempPath(), $"blp-t4tp-650mA-{Guid.NewGuid():N}.osrtup");

        await using var engine = new T4tpOnPremEngine(paths);
        try
        {
            var imported = await engine.ImportFileAsync(samplePath);
            Assert.Equal("AM52320", imported.BasicCode, ignoreCase: true);
            Assert.Equal("600", imported.RawProperties["cur.0"]);

            var values = BuildDefaultValues(parsedSchema);
            values["cur.0"] = ParameterValue.FromNumber(650);

            var exportedBytes = await engine.BuildProductionFileAsync(
                entry,
                parsedSchema,
                values,
                existingOsrtupPath: samplePath);
            await File.WriteAllBytesAsync(tempOut, exportedBytes);

            using (var archive = ZipFile.OpenRead(tempOut))
            {
                var reportEntry = archive.Entries.FirstOrDefault(e =>
                    string.Equals(e.Name, "report.rpt", StringComparison.OrdinalIgnoreCase));
                Assert.NotNull(reportEntry);

                using var reader = new StreamReader(reportEntry!.Open());
                var reportText = await reader.ReadToEndAsync();
                Assert.Contains("Value=\"650\"", reportText);
                Assert.Contains("Adjustable Dimming", reportText);
            }

            var reimported = await engine.ImportFileAsync(tempOut);
            Assert.Equal("AM52320", reimported.BasicCode, ignoreCase: true);
            Assert.Equal("650", reimported.RawProperties["cur.0"]);
        }
        finally
        {
            if (File.Exists(tempOut))
            {
                File.Delete(tempOut);
            }
        }
    }

    [Fact]
    public async Task BuildProductionFile_FromScratchXmlRef_CreatesValidOsrtup()
    {
        var (paths, entry, parsedSchema) = LoadAm52320();
        var tempOut = Path.Combine(Path.GetTempPath(), $"blp-t4tp-scratch-{Guid.NewGuid():N}.osrtup");

        await using var engine = new T4tpOnPremEngine(paths);
        try
        {
            var values = BuildDefaultValues(parsedSchema);
            values["cur.0"] = ParameterValue.FromNumber(850);

            var bytes1 = await engine.BuildProductionFileAsync(
                entry,
                parsedSchema,
                values,
                existingOsrtupPath: null);
            var bytes1Repeat = await engine.BuildProductionFileAsync(
                entry,
                parsedSchema,
                values,
                existingOsrtupPath: null);
            Assert.Equal(bytes1, bytes1Repeat);

            values["cur.0"] = ParameterValue.FromNumber(700);
            var bytes2 = await engine.BuildProductionFileAsync(
                entry,
                parsedSchema,
                values,
                existingOsrtupPath: null);
            await File.WriteAllBytesAsync(tempOut, bytes2);

            using (var archive = ZipFile.OpenRead(tempOut))
            {
                var reportEntry = archive.Entries.FirstOrDefault(e =>
                    string.Equals(e.Name, "report.rpt", StringComparison.OrdinalIgnoreCase));
                Assert.NotNull(reportEntry);

                using var reader = new StreamReader(reportEntry!.Open());
                var reportText = await reader.ReadToEndAsync();
                Assert.Contains("700", reportText);
            }

            var reimported = await engine.ImportFileAsync(tempOut);
            Assert.Equal("700", reimported.RawProperties["cur.0"]);
        }
        finally
        {
            if (File.Exists(tempOut))
            {
                File.Delete(tempOut);
            }
        }
    }

    [Fact]
    public async Task BuildProductionFile_OutOfRangeCurrent_ThrowsAndDoesNotWrite()
    {
        var (paths, entry, parsedSchema) = LoadAm52320();

        await using var engine = new T4tpOnPremEngine(paths);
        var values = BuildDefaultValues(parsedSchema);
        values["cur.0"] = ParameterValue.FromNumber(1);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            engine.BuildProductionFileAsync(entry, parsedSchema, values, existingOsrtupPath: null));
    }

    [Fact]
    public async Task DisposeAsync_TerminatesAllSpawnedChildProcesses()
    {
        var paths = T4tpPayloadLocator.Resolve();
        var engine = new T4tpOnPremEngine(paths);

        await engine.EnsureStartedAsync();
        var pids = engine.SpawnedProcessIds;
        Assert.Equal(3, pids.Count);

        await engine.DisposeAsync();
        await Task.Delay(300);

        foreach (var pid in pids)
        {
            var exited = false;
            try
            {
                using var proc = Process.GetProcessById(pid);
                exited = proc.HasExited;
            }
            catch (ArgumentException)
            {
                exited = true;
            }

            Assert.True(exited, $"Child process PID {pid} was still running after DisposeAsync().");
        }
    }
}
