using System.IO;
using System.Runtime.InteropServices;
using BlackLightProgrammer.Adapter.Sosen.Native;
using Xunit;

namespace BlackLightProgrammer.Adapter.Sosen.Tests.Native;

[Collection("SosenNative")]
public sealed class SosenNativeBridgeLifecycleTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _savedTestCwd;

    public SosenNativeBridgeLifecycleTests()
    {
        _savedTestCwd = Environment.CurrentDirectory;
        _tempRoot = Path.Combine(
            Path.GetTempPath(),
            "blp-sosen-lifecycle-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void Initialize_WhenNativeInitThrows_RollsBackCurrentDirectoryAndDllDirectoryAndOwner()
    {
        string payloadDir = CreateMinimalStagedLayout("payload-rollback");
        string callerCwd = Path.Combine(_tempRoot, "caller-cwd");
        Directory.CreateDirectory(callerCwd);
        Environment.CurrentDirectory = callerCwd;

        using var failingBackend = new FakeNativeBackend
        {
            ThrowOnInitW = new InvalidOperationException("Simulated InitW failure")
        };

        using var failingBridge = new SosenNativeBridge(failingBackend);
        var ex = Assert.Throws<InvalidOperationException>(() => failingBridge.Initialize(payloadDir));
        Assert.Equal("Simulated InitW failure", ex.Message);

        Assert.False(failingBridge.IsInitialized);
        Assert.Null(failingBridge.ActivePayloadRoot);
        Assert.Equal(callerCwd, Environment.CurrentDirectory);
        Assert.True(failingBackend.ResetDllSearchDirectoryCalls >= 1);

        // Active singleton ownership must have been rolled back so a fresh bridge can initialize.
        using var healthyBackend = new FakeNativeBackend();
        using var healthyBridge = new SosenNativeBridge(healthyBackend);
        SosenInitResult result = healthyBridge.Initialize(payloadDir);

        Assert.True(result.Success);
        Assert.True(healthyBridge.IsInitialized);
        Assert.Equal(payloadDir, Environment.CurrentDirectory);
    }

    [Fact]
    public void ConcurrentBridgeInstances_EnforceSingleActiveOwnerAndPreserveEnvironmentOnNonOwnerDispose()
    {
        string payloadDir = CreateMinimalStagedLayout("payload-owner");
        string callerCwd = Path.Combine(_tempRoot, "caller-owner");
        Directory.CreateDirectory(callerCwd);
        Environment.CurrentDirectory = callerCwd;

        using var backend = new FakeNativeBackend();
        using var ownerBridge = new SosenNativeBridge(backend);
        Assert.True(ownerBridge.Initialize(payloadDir).Success);
        Assert.Equal(payloadDir, Environment.CurrentDirectory);

        int resetsBeforeNonOwner = backend.ResetDllSearchDirectoryCalls;

        using (var secondBridge = new SosenNativeBridge(backend))
        {
            Assert.Throws<InvalidOperationException>(() => secondBridge.Initialize(payloadDir));
        }

        // Disposing an uninitialized/non-owner bridge must NOT disturb the active owner's CWD or DLL search path.
        Assert.Equal(payloadDir, Environment.CurrentDirectory);
        Assert.Equal(resetsBeforeNonOwner, backend.ResetDllSearchDirectoryCalls);
        Assert.True(ownerBridge.IsInitialized);

        ownerBridge.Dispose();

        Assert.Equal(callerCwd, Environment.CurrentDirectory);
        Assert.Equal(resetsBeforeNonOwner + 1, backend.ResetDllSearchDirectoryCalls);
    }

    [Fact]
    public void SaveModelFile_BeforeInitializeOrAfterDispose_DoesNotCreateDirectories()
    {
        string uninitializedDir = Path.Combine(_tempRoot, "must-not-exist-uninit");
        string disposedDir = Path.Combine(_tempRoot, "must-not-exist-disposed");
        using var backend = new FakeNativeBackend();

        var bridge = new SosenNativeBridge(backend);
        Assert.Throws<InvalidOperationException>(() =>
            bridge.SaveModelFile(Path.Combine(uninitializedDir, "model.ssl")));
        Assert.False(Directory.Exists(uninitializedDir));

        bridge.Dispose();
        Assert.Throws<ObjectDisposedException>(() =>
            bridge.SaveModelFile(Path.Combine(disposedDir, "model.ssl")));
        Assert.False(Directory.Exists(disposedDir));
    }

    [Fact]
    public void OpenAndSaveModelFile_WithRelativePaths_ResolveAgainstPreInitWorkingDirectory()
    {
        string payloadDir = CreateMinimalStagedLayout("payload-relpaths");
        string callerCwd = Path.Combine(_tempRoot, "caller-relpaths");
        Directory.CreateDirectory(callerCwd);
        Environment.CurrentDirectory = callerCwd;

        using var backend = new FakeNativeBackend();
        using var bridge = new SosenNativeBridge(backend);
        Assert.True(bridge.Initialize(payloadDir).Success);
        Assert.Equal(payloadDir, Environment.CurrentDirectory);

        Assert.True(bridge.SaveModelFile(Path.Combine("exports", "nested", "driver.ssl")));
        int openResult = bridge.OpenModelFile(Path.Combine("imports", "incoming.ssl"));

        Assert.Equal(1, openResult);
        Assert.Equal(Path.Combine(callerCwd, "exports", "nested", "driver.ssl"), backend.LastSavedPath);
        Assert.Equal(Path.Combine(callerCwd, "imports", "incoming.ssl"), backend.LastOpenedPath);
        Assert.True(Directory.Exists(Path.Combine(callerCwd, "exports", "nested")));
        Assert.False(Directory.Exists(Path.Combine(payloadDir, "exports")));
    }

    [Fact]
    public void SelectModel_ScansNamesUnderSingleLockWithoutMarshalingFullCatalogMetadata()
    {
        string payloadDir = CreateMinimalStagedLayout("payload-select");
        using var backend = new FakeNativeBackend(["SS-FIRST", "SS-SECOND", "SS-TARGET-DALI", "SS-FOURTH  ", "SS-FIFTH"]);

        using var bridge = new SosenNativeBridge(backend);
        Assert.True(bridge.Initialize(payloadDir).Success);

        bool selectedExact = bridge.SelectModel("ss-target-dali");

        Assert.True(selectedExact);
        Assert.Equal(2, bridge.SelectedCatalogIndex);
        Assert.Equal("SS-TARGET-DALI", bridge.SelectedModelName);

        // Exact match at index 2 must short-circuit scanning and never query unused metadata fields.
        Assert.Equal(3, backend.GuidsV3GetMdlNameCalls);
        Assert.Equal(0, backend.GuidsV3GetMdlDescribeCalls);
        Assert.Equal(0, backend.GuidsV3GetFileNameCalls);
        Assert.Equal(0, backend.GuidsV3GetPowerNamedCalls);
        Assert.Equal(0, backend.GuidsV3GetVersionCalls);
        Assert.Equal(0, backend.GuidsV3GetRepeatCalls);
        Assert.Equal(0, backend.GuidsV3IsFileTypeValidCalls);
        Assert.Equal(1, backend.GuidsV3GetTbIdCalls);

        backend.ResetCounters();

        // Trimmed fallback when no exact match exists
        bool selectedTrimmed = bridge.SelectModel("SS-FOURTH");
        Assert.True(selectedTrimmed);
        Assert.Equal(3, bridge.SelectedCatalogIndex);
        Assert.Equal(5, backend.GuidsV3GetMdlNameCalls);
        Assert.Equal(1, backend.GuidsV3GetTbIdCalls);
        Assert.Equal(0, backend.GuidsV3GetMdlDescribeCalls);

        Assert.False(bridge.SelectModel("DOES-NOT-EXIST"));
    }

    private string CreateMinimalStagedLayout(string folderName)
    {
        string root = Path.Combine(_tempRoot, folderName);
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(root, "Config"));
        Directory.CreateDirectory(Path.Combine(root, "Library"));
        Directory.CreateDirectory(Path.Combine(root, "DllExport", "DBase"));

        File.WriteAllBytes(Path.Combine(root, "Programmer3.dll"), [0x4D, 0x5A]);
        File.WriteAllBytes(Path.Combine(root, "sqlite3mc.dll"), [0x4D, 0x5A]);
        File.WriteAllBytes(Path.Combine(root, "StdHv.dll"), [0x4D, 0x5A]);
        File.WriteAllBytes(Path.Combine(root, "StdLibCurl.dll"), [0x4D, 0x5A]);
        File.WriteAllBytes(Path.Combine(root, "Library", "feusb.dll"), [0x4D, 0x5A]);
        File.WriteAllText(Path.Combine(root, "Library", "CfgSerial.dll"), "[Serial]\nBaudrate=38400\n");
        File.WriteAllText(Path.Combine(root, "Config", "Config.ini"), "[Config]\nDBaseCount=1\n");
        File.WriteAllText(Path.Combine(root, "Config", "CfgFeig.ini"), "[Config]\nRfDefault=Off\n");
        File.WriteAllBytes(Path.Combine(root, "DllExport", "DBase", "DBase_N1.db"), [0x00]);
        return root;
    }

    public void Dispose()
    {
        if (Directory.Exists(_savedTestCwd))
        {
            Environment.CurrentDirectory = _savedTestCwd;
        }

        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    private sealed class FakeNativeBackend : ISosenNativeBackend, IDisposable
    {
        private readonly string[] _modelNames;
        private readonly List<IntPtr> _allocatedStrings = [];

        public FakeNativeBackend(string[]? modelNames = null)
        {
            _modelNames = modelNames ?? ["SS-DEFAULT"];
        }

        public Exception? ThrowOnInitW { get; init; }
        public int ResetDllSearchDirectoryCalls { get; private set; }
        public int GuidsV3GetMdlNameCalls { get; private set; }
        public int GuidsV3GetMdlDescribeCalls { get; private set; }
        public int GuidsV3GetFileNameCalls { get; private set; }
        public int GuidsV3GetPowerNamedCalls { get; private set; }
        public int GuidsV3GetVersionCalls { get; private set; }
        public int GuidsV3GetRepeatCalls { get; private set; }
        public int GuidsV3IsFileTypeValidCalls { get; private set; }
        public int GuidsV3GetTbIdCalls { get; private set; }
        public string? LastSavedPath { get; private set; }
        public string? LastOpenedPath { get; private set; }

        public void ResetCounters()
        {
            GuidsV3GetMdlNameCalls = 0;
            GuidsV3GetMdlDescribeCalls = 0;
            GuidsV3GetFileNameCalls = 0;
            GuidsV3GetPowerNamedCalls = 0;
            GuidsV3GetVersionCalls = 0;
            GuidsV3GetRepeatCalls = 0;
            GuidsV3IsFileTypeValidCalls = 0;
            GuidsV3GetTbIdCalls = 0;
        }

        private IntPtr AllocAnsi(string text)
        {
            IntPtr ptr = Marshal.StringToHGlobalAnsi(text);
            _allocatedStrings.Add(ptr);
            return ptr;
        }

        public void ConfigureNativeLibraryRoot(string normalizedRoot) { }
        public void ResetDllSearchDirectory() => ResetDllSearchDirectoryCalls++;

        public void InitW(string dbaseDir, string configDir, string libraryDir)
        {
            if (ThrowOnInitW is not null)
            {
                throw ThrowOnInitW;
            }
        }

        public IntPtr SdkVersion() => AllocAnsi("V02.261104");
        public void SetAdmin(int adminLevel) { }
        public void SetCallback1(SosenCallback1Delegate? callback) { }
        public void SetCaptureCallback(SosenCaptureCallbackDelegate? callback) { }

        public void SetPortTypeIndex(int portTypeIndex) { }
        public int GetPortTypeIndex() => 0;
        public void EnumPorts() { }
        public int GetPortsCount() => 0;
        public IntPtr GetPortName(int index) => IntPtr.Zero;
        public int SelectPort(int index) => 0;
        public int GetSelectPortClass() => 0;
        public int GetSelectPortIndex() => -1;
        public void SetCommSpeedIndex(int speedIndex) { }
        public int GetCommSpeedIndex() => 1;
        public void Connect() { }
        public void Disconnect() { }

        public int GuidsV3Size() => _modelNames.Length;

        public IntPtr GuidsV3GetMdlName(int index)
        {
            GuidsV3GetMdlNameCalls++;
            return AllocAnsi(_modelNames[index]);
        }

        public IntPtr GuidsV3GetMdlDescribe(int index)
        {
            GuidsV3GetMdlDescribeCalls++;
            return AllocAnsi(string.Empty);
        }

        public IntPtr GuidsV3GetFileName(int index)
        {
            GuidsV3GetFileNameCalls++;
            return AllocAnsi("DBase_N1.db");
        }

        public int GuidsV3GetPowerNamed(int index)
        {
            GuidsV3GetPowerNamedCalls++;
            return 100;
        }

        public IntPtr GuidsV3GetVersion(int index)
        {
            GuidsV3GetVersionCalls++;
            return AllocAnsi("20001");
        }

        public bool GuidsV3GetRepeat(int index)
        {
            GuidsV3GetRepeatCalls++;
            return false;
        }

        public bool GuidsV3IsFileTypeValid(int index)
        {
            GuidsV3IsFileTypeValidCalls++;
            return true;
        }

        public bool GuidsV3GetTbId(int guidIndex, out uint outArg1, out uint outArg2, out uint outArg3, out uint outArg4)
        {
            GuidsV3GetTbIdCalls++;
            outArg1 = 20001;
            outArg2 = 0;
            outArg3 = (uint)(guidIndex + 1);
            outArg4 = 4;
            return true;
        }

        public bool GuidsV3GetModelByTbId(uint val0, uint val1, uint val2, uint val3, byte[] outCatalogBuf22318) => true;
        public void SetModel(byte[] modelBuf22310) { }
        public void GetModel(byte[] outModelBuf22310, out uint outTbId) => outTbId = 20001;
        public void GetModel2(byte[] outModelBuf22310) { }
        public bool IsModelValid() => true;

        public int OpenModelFileW(string filePath)
        {
            LastOpenedPath = filePath;
            return 1;
        }

        public bool SaveModelFile(string filePath)
        {
            LastSavedPath = filePath;
            return true;
        }

        public IntPtr PrepareSaveModelFileName() => AllocAnsi("model");
        public void ReadLedDriver() { }
        public void WriteLedDriver() { }
        public void ReadProgrammer() { }
        public void WriteProgrammer() { }
        public void DeleteLedDriver() { }
        public void Control() { }
        public void ControlCommand(int commandCode) { }
        public int GetChannelParameter(int channel, int paramId) => 0;
        public IntPtr GetChannelParameterStr(int channel, int paramId) => AllocAnsi("SS-DEFAULT");
        public uint GetChannelParameterU32(int channel, int paramId) => 0;
        public bool SetChannelParameter(int channel, int paramId, int milliValue) => true;
        public bool IsParameterValid() => true;
        public void ReadTemperature() { }
        public void ClearTemperature() { }
        public bool PickValidNtcResistance(out double outResistance) { outResistance = 0; return false; }
        public bool PickValidNtcTemperature(out double outTemperature) { outTemperature = 0; return false; }
        public bool PickValidOtpResistance(out double outResistance) { outResistance = 0; return false; }
        public bool PickValidOtpResistanceByChannel(int channel, out double outResistance) { outResistance = 0; return false; }
        public bool PickValidOtpTemperature(out double outTemperature) { outTemperature = 0; return false; }
        public bool PickValidOtpTemperatureByChannel(int channel, out double outTemperature) { outTemperature = 0; return false; }
        public void NicksV3GetNick(byte[] outBuffer521) { }
        public IntPtr NicksV3PickTemperature(byte[] outBuf149) => IntPtr.Zero;
        public bool TransD3ToV2(byte[] srcD3Buf9225, byte[] outV2ModelBuf22310) => true;
        public bool TransD4ToV2(byte[] srcD4Buf12244, byte[] outV2ModelBuf22310) => true;
        public bool TransV11ToV2(byte[] srcV11Buf38972, byte[] outV2ModelBuf22310) => true;
        public bool TransV2ToD3(byte[] srcV2ModelBuf22310, byte[] outD3Buf9225) => true;
        public bool TransV2ToD4(byte[] srcV2ModelBuf22310, byte[] outD4Buf12244) => true;
        public bool TransV2ToV11(byte[] srcV2ModelBuf22310, byte[] outV11Buf38972) => true;

        public void Dispose()
        {
            foreach (IntPtr ptr in _allocatedStrings)
            {
                Marshal.FreeHGlobal(ptr);
            }

            _allocatedStrings.Clear();
        }
    }
}
