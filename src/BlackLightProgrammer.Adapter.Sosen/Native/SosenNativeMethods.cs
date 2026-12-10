using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace BlackLightProgrammer.Adapter.Sosen.Native;

public enum SosenPortClass
{
    Unknown = 0,
    SerialCom = 1,
    FeigNfc = 2,
    UsbHid = 3
}

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
public delegate void SosenCallback1Delegate(uint eventOrCmd, uint param1, uint param2);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
public delegate void SosenCaptureCallbackDelegate(IntPtr packetPtr);

/// <summary>
/// Packed 1,041-byte (<c>0x411</c>) capture structure emitted by <c>_SosenProgrammerCapture3SetCaptureCallback@4</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public unsafe struct SosenCapturePacket
{
    public byte Direction;
    public uint ReservedTag;
    public long TimestampSeconds;
    public uint PayloadLength;
    public fixed byte Payload[1024];

    public readonly byte[] CopyPayloadBytes()
    {
        int length = (int)Math.Min(PayloadLength, SosenNativeMethods.MaxCapturePayloadBytes);
        if (length <= 0)
        {
            return [];
        }

        byte[] copy = new byte[length];
        fixed (byte* src = Payload)
        {
            Marshal.Copy((IntPtr)src, copy, 0, length);
        }

        return copy;
    }
}

/// <summary>
/// Exact 32-bit x86 <c>__stdcall</c> P/Invoke declarations for Sosen <c>Programmer3.dll</c>
/// verified against <c>docs/re/sosen-programmer3-re.md</c>.
/// </summary>
internal static class SosenNativeMethods
{
    public const string ProgrammerDllName = "Programmer3.dll";

    public const int ActiveModelBufferSize = 0x5726;         // 22,310 bytes
    public const int CatalogModelBufferSize = 0x572e;        // 22,318 bytes
    public const int CatalogModelPayloadOffset = 4;          // +0x04..+0x572a -> Model
    public const int NickBufferSize = 521;                   // 1 + 4 * 130 bytes
    public const int PickTemperatureBufferSize = 149;        // 0x95 bytes
    public const int TranslatorD3BufferSize = 0x2409;        // 9,225 bytes
    public const int TranslatorD4BufferSize = 0x2fd4;        // 12,244 bytes
    public const int TranslatorV11BufferSize = 0x983c;       // 38,972 bytes
    public const int CapturePacketSize = 0x411;              // 1,041 bytes
    public const int MaxCapturePayloadBytes = 1024;

    private static readonly string[] SiblingPreloadDlls =
    [
        "StdHv.dll",
        "StdLibCurl.dll",
        "sqlite3mc.dll"
    ];

    private static int _resolverRegistered;
    private static volatile string? _nativeSearchRoot;

    public static void ConfigureNativeLibraryRoot(string normalizedRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(normalizedRoot);

        _nativeSearchRoot = normalizedRoot;
        SetDllDirectoryW(normalizedRoot);

        if (Interlocked.Exchange(ref _resolverRegistered, 1) == 0)
        {
            NativeLibrary.SetDllImportResolver(typeof(SosenNativeMethods).Assembly, ResolveNativeLibrary);
        }
    }

    public static void ResetDllSearchDirectory()
    {
        SetDllDirectoryW(null);
    }

    private static IntPtr ResolveNativeLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, ProgrammerDllName, StringComparison.OrdinalIgnoreCase))
        {
            return IntPtr.Zero;
        }

        string? root = _nativeSearchRoot;
        if (string.IsNullOrWhiteSpace(root))
        {
            return IntPtr.Zero;
        }

        foreach (string sibling in SiblingPreloadDlls)
        {
            string siblingPath = Path.Combine(root, sibling);
            if (File.Exists(siblingPath))
            {
                NativeLibrary.TryLoad(siblingPath, out _);
            }
        }

        string programmerPath = Path.Combine(root, ProgrammerDllName);
        return File.Exists(programmerPath)
            ? NativeLibrary.Load(programmerPath)
            : IntPtr.Zero;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetDllDirectoryW([MarshalAs(UnmanagedType.LPWStr)] string? lpPathName);

    // --- Group A: Initialization, Version & Callbacks ---

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3InitW@12")]
    internal static extern void InitW(
        [MarshalAs(UnmanagedType.LPWStr)] string dbaseDir,
        [MarshalAs(UnmanagedType.LPWStr)] string configDir,
        [MarshalAs(UnmanagedType.LPWStr)] string libraryDir);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3Init@12")]
    internal static extern void Init(
        [MarshalAs(UnmanagedType.LPStr)] string dbaseDir,
        [MarshalAs(UnmanagedType.LPStr)] string configDir,
        [MarshalAs(UnmanagedType.LPStr)] string libraryDir);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3SdkVersion@0")]
    internal static extern IntPtr SdkVersion();

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3SetAdmin@4")]
    internal static extern void SetAdmin(int adminLevel);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3SetCallback1@4")]
    internal static extern void SetCallback1(SosenCallback1Delegate? callback);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerCapture3SetCaptureCallback@4")]
    internal static extern void SetCaptureCallback(SosenCaptureCallbackDelegate? callback);

    // --- Group B: Port Discovery, Selection & Connection Lifecycle ---

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3SetPortTypeIndex@4")]
    internal static extern void SetPortTypeIndex(int portTypeIndex);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3GetPortTypeIndex@0")]
    internal static extern int GetPortTypeIndex();

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3EnumPorts@0")]
    internal static extern void EnumPorts();

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3GetPortsCount@0")]
    internal static extern int GetPortsCount();

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3GetPortName@4")]
    internal static extern IntPtr GetPortName(int index);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3SelectPort@4")]
    internal static extern int SelectPort(int index);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3GetSelectPortClass@0")]
    internal static extern int GetSelectPortClass();

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3GetSelectPortIndex@0")]
    internal static extern int GetSelectPortIndex();

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3SetCommSpeedIndex@4")]
    internal static extern void SetCommSpeedIndex(int speedIndex);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3GetCommSpeedIndex@0")]
    internal static extern int GetCommSpeedIndex();

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3Connect@0")]
    internal static extern void Connect();

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3Disconnect@0")]
    internal static extern void Disconnect();

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3OnDeviceChange@4")]
    internal static extern void OnDeviceChange(IntPtr reserved);

    // --- Group C: Model Catalog (GuidsV3), Active Model State & Model Files ---

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerGuidsV3Size@0")]
    internal static extern int GuidsV3Size();

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerGuidsV3GetMdlName@4")]
    internal static extern IntPtr GuidsV3GetMdlName(int index);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerGuidsV3GetMdlDescribe@4")]
    internal static extern IntPtr GuidsV3GetMdlDescribe(int index);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerGuidsV3GetFileName@4")]
    internal static extern IntPtr GuidsV3GetFileName(int index);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerGuidsV3GetPowerNamed@4")]
    internal static extern int GuidsV3GetPowerNamed(int index);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerGuidsV3GetVersion@4")]
    internal static extern IntPtr GuidsV3GetVersion(int index);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerGuidsV3GetRepeat@4")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool GuidsV3GetRepeat(int index);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerGuidsV3IsFileTypeValid@4")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool GuidsV3IsFileTypeValid(int index);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerGuidsV3GetTbId@20")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool GuidsV3GetTbId(
        int guidIndex,
        out uint outArg1,
        out uint outArg2,
        out uint outArg3,
        out uint outArg4);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerGuidsV3GetModelByTbId@20")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool GuidsV3GetModelByTbId(
        uint val0,
        uint val1,
        uint val2,
        uint val3,
        [Out] byte[] outCatalogBuf22318);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3SetModel@4")]
    internal static extern void SetModel([In] byte[] modelBuf22310);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3GetModel@8")]
    internal static extern void GetModel([Out] byte[] outModelBuf22310, out uint outTbId);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3GetModel2@4")]
    internal static extern void GetModel2([Out] byte[] outModelBuf22310);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3IsModelValid@0")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool IsModelValid();

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3OpenModelFileW@4")]
    internal static extern int OpenModelFileW([MarshalAs(UnmanagedType.LPWStr)] string filePath);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3SaveModelFile@4")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool SaveModelFile([MarshalAs(UnmanagedType.LPStr)] string filePath);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3PrepareSaveModelFileName@0")]
    internal static extern IntPtr PrepareSaveModelFileName();

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3IsOutsideFileNameEnable@0")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool IsOutsideFileNameEnable();

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3GetOutsideFileName@4")]
    internal static extern IntPtr GetOutsideFileName(IntPtr reserved);

    // --- Group D: Driver/Programmer Operations, Channel Parameters & Thermal Picks ---

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3ReadLedDriver@0")]
    internal static extern void ReadLedDriver();

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3WriteLedDriver@0")]
    internal static extern void WriteLedDriver();

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3ReadProgrammer@0")]
    internal static extern void ReadProgrammer();

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3WriteProgrammer@0")]
    internal static extern void WriteProgrammer();

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3DeleteLedDriver@0")]
    internal static extern void DeleteLedDriver();

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3Control@0")]
    internal static extern void Control();

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3ControlCommand@4")]
    internal static extern void ControlCommand(int commandCode);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3GetChannelParameter@8")]
    internal static extern int GetChannelParameter(int channel, int paramId);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3GetChannelParameterStr@8")]
    internal static extern IntPtr GetChannelParameterStr(int channel, int paramId);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3GetChannelParameterU32@8")]
    internal static extern uint GetChannelParameterU32(int channel, int paramId);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3SetChannelParameter@12")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool SetChannelParameter(int channel, int paramId, int milliValue);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3IsParameterValid@0")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool IsParameterValid();

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3ReadTemperature@0")]
    internal static extern void ReadTemperature();

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3ClearTemperature@0")]
    internal static extern void ClearTemperature();

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3PickValidNtcResistance@4")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool PickValidNtcResistance(out double outResistance);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3PickValidNtcTemperature@4")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool PickValidNtcTemperature(out double outTemperature);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3PickValidOtpResistance@4")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool PickValidOtpResistance(out double outResistance);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3PickValidOtpResistanceByChannel@8")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool PickValidOtpResistanceByChannel(int channel, out double outResistance);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3PickValidOtpTemperature@4")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool PickValidOtpTemperature(out double outTemperature);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerV3PickValidOtpTemperatureByChannel@8")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool PickValidOtpTemperatureByChannel(int channel, out double outTemperature);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerNicksV3GetNick@4")]
    internal static extern void NicksV3GetNick([Out] byte[] outBuffer521);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerNicksV3PickTemperature@4")]
    internal static extern IntPtr NicksV3PickTemperature([Out] byte[] outBuf149);

    // --- Group E: Model Struct Version Translators ---

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerTransD3ToV2@8")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool TransD3ToV2([In] byte[] srcD3Buf9225, [Out] byte[] outV2ModelBuf22310);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerTransD4ToV2@8")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool TransD4ToV2([In] byte[] srcD4Buf12244, [Out] byte[] outV2ModelBuf22310);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerTransV11ToV2@8")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool TransV11ToV2([In] byte[] srcV11Buf38972, [Out] byte[] outV2ModelBuf22310);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerTransV2ToD3@8")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool TransV2ToD3([In] byte[] srcV2ModelBuf22310, [Out] byte[] outD3Buf9225);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerTransV2ToD4@8")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool TransV2ToD4([In] byte[] srcV2ModelBuf22310, [Out] byte[] outD4Buf12244);

    [DllImport(ProgrammerDllName, CallingConvention = CallingConvention.StdCall, ExactSpelling = true, EntryPoint = "_SosenProgrammerTransV2ToV11@8")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool TransV2ToV11([In] byte[] srcV2ModelBuf22310, [Out] byte[] outV11Buf38972);
}

internal interface ISosenNativeBackend
{
    void ConfigureNativeLibraryRoot(string normalizedRoot);
    void ResetDllSearchDirectory();
    void InitW(string dbaseDir, string configDir, string libraryDir);
    IntPtr SdkVersion();
    void SetAdmin(int adminLevel);
    void SetCallback1(SosenCallback1Delegate? callback);
    void SetCaptureCallback(SosenCaptureCallbackDelegate? callback);

    void SetPortTypeIndex(int portTypeIndex);
    int GetPortTypeIndex();
    void EnumPorts();
    int GetPortsCount();
    IntPtr GetPortName(int index);
    int SelectPort(int index);
    int GetSelectPortClass();
    int GetSelectPortIndex();
    void SetCommSpeedIndex(int speedIndex);
    int GetCommSpeedIndex();
    void Connect();
    void Disconnect();

    int GuidsV3Size();
    IntPtr GuidsV3GetMdlName(int index);
    IntPtr GuidsV3GetMdlDescribe(int index);
    IntPtr GuidsV3GetFileName(int index);
    int GuidsV3GetPowerNamed(int index);
    IntPtr GuidsV3GetVersion(int index);
    bool GuidsV3GetRepeat(int index);
    bool GuidsV3IsFileTypeValid(int index);
    bool GuidsV3GetTbId(int guidIndex, out uint outArg1, out uint outArg2, out uint outArg3, out uint outArg4);
    bool GuidsV3GetModelByTbId(uint val0, uint val1, uint val2, uint val3, byte[] outCatalogBuf22318);
    void SetModel(byte[] modelBuf22310);
    void GetModel(byte[] outModelBuf22310, out uint outTbId);
    void GetModel2(byte[] outModelBuf22310);
    bool IsModelValid();
    int OpenModelFileW(string filePath);
    bool SaveModelFile(string filePath);
    IntPtr PrepareSaveModelFileName();

    void ReadLedDriver();
    void WriteLedDriver();
    void ReadProgrammer();
    void WriteProgrammer();
    void DeleteLedDriver();
    void Control();
    void ControlCommand(int commandCode);
    int GetChannelParameter(int channel, int paramId);
    IntPtr GetChannelParameterStr(int channel, int paramId);
    uint GetChannelParameterU32(int channel, int paramId);
    bool SetChannelParameter(int channel, int paramId, int milliValue);
    bool IsParameterValid();
    void ReadTemperature();
    void ClearTemperature();
    bool PickValidNtcResistance(out double outResistance);
    bool PickValidNtcTemperature(out double outTemperature);
    bool PickValidOtpResistance(out double outResistance);
    bool PickValidOtpResistanceByChannel(int channel, out double outResistance);
    bool PickValidOtpTemperature(out double outTemperature);
    bool PickValidOtpTemperatureByChannel(int channel, out double outTemperature);
    void NicksV3GetNick(byte[] outBuffer521);
    IntPtr NicksV3PickTemperature(byte[] outBuf149);

    bool TransD3ToV2(byte[] srcD3Buf9225, byte[] outV2ModelBuf22310);
    bool TransD4ToV2(byte[] srcD4Buf12244, byte[] outV2ModelBuf22310);
    bool TransV11ToV2(byte[] srcV11Buf38972, byte[] outV2ModelBuf22310);
    bool TransV2ToD3(byte[] srcV2ModelBuf22310, byte[] outD3Buf9225);
    bool TransV2ToD4(byte[] srcV2ModelBuf22310, byte[] outD4Buf12244);
    bool TransV2ToV11(byte[] srcV2ModelBuf22310, byte[] outV11Buf38972);
}

internal sealed class SosenNativeBackend : ISosenNativeBackend
{
    public static readonly SosenNativeBackend Instance = new();

    private SosenNativeBackend()
    {
    }

    public void ConfigureNativeLibraryRoot(string normalizedRoot) => SosenNativeMethods.ConfigureNativeLibraryRoot(normalizedRoot);
    public void ResetDllSearchDirectory() => SosenNativeMethods.ResetDllSearchDirectory();
    public void InitW(string dbaseDir, string configDir, string libraryDir) => SosenNativeMethods.InitW(dbaseDir, configDir, libraryDir);
    public IntPtr SdkVersion() => SosenNativeMethods.SdkVersion();
    public void SetAdmin(int adminLevel) => SosenNativeMethods.SetAdmin(adminLevel);
    public void SetCallback1(SosenCallback1Delegate? callback) => SosenNativeMethods.SetCallback1(callback);
    public void SetCaptureCallback(SosenCaptureCallbackDelegate? callback) => SosenNativeMethods.SetCaptureCallback(callback);

    public void SetPortTypeIndex(int portTypeIndex) => SosenNativeMethods.SetPortTypeIndex(portTypeIndex);
    public int GetPortTypeIndex() => SosenNativeMethods.GetPortTypeIndex();
    public void EnumPorts() => SosenNativeMethods.EnumPorts();
    public int GetPortsCount() => SosenNativeMethods.GetPortsCount();
    public IntPtr GetPortName(int index) => SosenNativeMethods.GetPortName(index);
    public int SelectPort(int index) => SosenNativeMethods.SelectPort(index);
    public int GetSelectPortClass() => SosenNativeMethods.GetSelectPortClass();
    public int GetSelectPortIndex() => SosenNativeMethods.GetSelectPortIndex();
    public void SetCommSpeedIndex(int speedIndex) => SosenNativeMethods.SetCommSpeedIndex(speedIndex);
    public int GetCommSpeedIndex() => SosenNativeMethods.GetCommSpeedIndex();
    public void Connect() => SosenNativeMethods.Connect();
    public void Disconnect() => SosenNativeMethods.Disconnect();

    public int GuidsV3Size() => SosenNativeMethods.GuidsV3Size();
    public IntPtr GuidsV3GetMdlName(int index) => SosenNativeMethods.GuidsV3GetMdlName(index);
    public IntPtr GuidsV3GetMdlDescribe(int index) => SosenNativeMethods.GuidsV3GetMdlDescribe(index);
    public IntPtr GuidsV3GetFileName(int index) => SosenNativeMethods.GuidsV3GetFileName(index);
    public int GuidsV3GetPowerNamed(int index) => SosenNativeMethods.GuidsV3GetPowerNamed(index);
    public IntPtr GuidsV3GetVersion(int index) => SosenNativeMethods.GuidsV3GetVersion(index);
    public bool GuidsV3GetRepeat(int index) => SosenNativeMethods.GuidsV3GetRepeat(index);
    public bool GuidsV3IsFileTypeValid(int index) => SosenNativeMethods.GuidsV3IsFileTypeValid(index);
    public bool GuidsV3GetTbId(int guidIndex, out uint outArg1, out uint outArg2, out uint outArg3, out uint outArg4) =>
        SosenNativeMethods.GuidsV3GetTbId(guidIndex, out outArg1, out outArg2, out outArg3, out outArg4);
    public bool GuidsV3GetModelByTbId(uint val0, uint val1, uint val2, uint val3, byte[] outCatalogBuf22318) =>
        SosenNativeMethods.GuidsV3GetModelByTbId(val0, val1, val2, val3, outCatalogBuf22318);
    public void SetModel(byte[] modelBuf22310) => SosenNativeMethods.SetModel(modelBuf22310);
    public void GetModel(byte[] outModelBuf22310, out uint outTbId) => SosenNativeMethods.GetModel(outModelBuf22310, out outTbId);
    public void GetModel2(byte[] outModelBuf22310) => SosenNativeMethods.GetModel2(outModelBuf22310);
    public bool IsModelValid() => SosenNativeMethods.IsModelValid();
    public int OpenModelFileW(string filePath) => SosenNativeMethods.OpenModelFileW(filePath);
    public bool SaveModelFile(string filePath) => SosenNativeMethods.SaveModelFile(filePath);
    public IntPtr PrepareSaveModelFileName() => SosenNativeMethods.PrepareSaveModelFileName();

    public void ReadLedDriver() => SosenNativeMethods.ReadLedDriver();
    public void WriteLedDriver() => SosenNativeMethods.WriteLedDriver();
    public void ReadProgrammer() => SosenNativeMethods.ReadProgrammer();
    public void WriteProgrammer() => SosenNativeMethods.WriteProgrammer();
    public void DeleteLedDriver() => SosenNativeMethods.DeleteLedDriver();
    public void Control() => SosenNativeMethods.Control();
    public void ControlCommand(int commandCode) => SosenNativeMethods.ControlCommand(commandCode);
    public int GetChannelParameter(int channel, int paramId) => SosenNativeMethods.GetChannelParameter(channel, paramId);
    public IntPtr GetChannelParameterStr(int channel, int paramId) => SosenNativeMethods.GetChannelParameterStr(channel, paramId);
    public uint GetChannelParameterU32(int channel, int paramId) => SosenNativeMethods.GetChannelParameterU32(channel, paramId);
    public bool SetChannelParameter(int channel, int paramId, int milliValue) => SosenNativeMethods.SetChannelParameter(channel, paramId, milliValue);
    public bool IsParameterValid() => SosenNativeMethods.IsParameterValid();
    public void ReadTemperature() => SosenNativeMethods.ReadTemperature();
    public void ClearTemperature() => SosenNativeMethods.ClearTemperature();
    public bool PickValidNtcResistance(out double outResistance) => SosenNativeMethods.PickValidNtcResistance(out outResistance);
    public bool PickValidNtcTemperature(out double outTemperature) => SosenNativeMethods.PickValidNtcTemperature(out outTemperature);
    public bool PickValidOtpResistance(out double outResistance) => SosenNativeMethods.PickValidOtpResistance(out outResistance);
    public bool PickValidOtpResistanceByChannel(int channel, out double outResistance) =>
        SosenNativeMethods.PickValidOtpResistanceByChannel(channel, out outResistance);
    public bool PickValidOtpTemperature(out double outTemperature) => SosenNativeMethods.PickValidOtpTemperature(out outTemperature);
    public bool PickValidOtpTemperatureByChannel(int channel, out double outTemperature) =>
        SosenNativeMethods.PickValidOtpTemperatureByChannel(channel, out outTemperature);
    public void NicksV3GetNick(byte[] outBuffer521) => SosenNativeMethods.NicksV3GetNick(outBuffer521);
    public IntPtr NicksV3PickTemperature(byte[] outBuf149) => SosenNativeMethods.NicksV3PickTemperature(outBuf149);

    public bool TransD3ToV2(byte[] srcD3Buf9225, byte[] outV2ModelBuf22310) => SosenNativeMethods.TransD3ToV2(srcD3Buf9225, outV2ModelBuf22310);
    public bool TransD4ToV2(byte[] srcD4Buf12244, byte[] outV2ModelBuf22310) => SosenNativeMethods.TransD4ToV2(srcD4Buf12244, outV2ModelBuf22310);
    public bool TransV11ToV2(byte[] srcV11Buf38972, byte[] outV2ModelBuf22310) => SosenNativeMethods.TransV11ToV2(srcV11Buf38972, outV2ModelBuf22310);
    public bool TransV2ToD3(byte[] srcV2ModelBuf22310, byte[] outD3Buf9225) => SosenNativeMethods.TransV2ToD3(srcV2ModelBuf22310, outD3Buf9225);
    public bool TransV2ToD4(byte[] srcV2ModelBuf22310, byte[] outD4Buf12244) => SosenNativeMethods.TransV2ToD4(srcV2ModelBuf22310, outD4Buf12244);
    public bool TransV2ToV11(byte[] srcV2ModelBuf22310, byte[] outV11Buf38972) => SosenNativeMethods.TransV2ToV11(srcV2ModelBuf22310, outV11Buf38972);
}
