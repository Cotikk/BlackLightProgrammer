using BlackLightProgrammer.Core.Services;
using Xunit;

namespace BlackLightProgrammer.Core.Tests.Services;

public class PortBindingStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _storeFilePath;

    public PortBindingStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"blp-port-bindings-{Guid.NewGuid():N}");
        _storeFilePath = Path.Combine(_tempDir, "nested", "port-bindings.json");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void SaveAndReload_PersistsComPortToBrandMapping()
    {
        var store = new PortBindingStore(_storeFilePath);

        Assert.Empty(store.LoadBindings());
        Assert.Null(store.ResolveBrandForPort("COM5"));

        store.SaveBinding("COM5", "sosen");
        store.SaveBinding("COM7", "t4tp");

        var reloadedStore = new PortBindingStore(_storeFilePath);
        var bindings = reloadedStore.LoadBindings();

        Assert.Equal(2, bindings.Count);
        Assert.Equal("sosen", reloadedStore.ResolveBrandForPort("COM5"));
        Assert.Equal("sosen", reloadedStore.ResolveBrandForPort("com5"));
        Assert.Equal("t4tp", reloadedStore.ResolveBrandForPort("COM7"));
        Assert.Null(reloadedStore.ResolveBrandForPort("COM9"));
    }

    [Fact]
    public void RemoveBinding_PersistsRemovalAcrossReload()
    {
        var store = new PortBindingStore(_storeFilePath);
        store.SaveBinding("COM5", "sosen");
        store.SaveBinding("COM7", "t4tp");

        store.RemoveBinding("com5");

        var reloadedStore = new PortBindingStore(_storeFilePath);
        var bindings = reloadedStore.LoadBindings();

        Assert.Single(bindings);
        Assert.Null(reloadedStore.ResolveBrandForPort("COM5"));
        Assert.Equal("t4tp", reloadedStore.ResolveBrandForPort("COM7"));
    }
}
