namespace BlackLightProgrammer.Adapter.Sosen.Native;

/// <summary>
/// Maps Sosen <c>Programmer3.dll</c> error and event codes from <c>SosenProgrammerDef.h</c>
/// and observed <c>Callback1</c> dispatches into human-readable diagnostic descriptions.
/// </summary>
public static class SosenErrorCodes
{
    public const int NoError = 0;

    private static readonly IReadOnlyDictionary<int, string> ErrorNames = new Dictionary<int, string>
    {
        [0] = "SsCommError_NoError",
        [9000] = "SsCommError_ObjectNull",
        [9001] = "SsCommError_InvalidParameter",
        [9002] = "SsCommError_OutOfMemory",
        [9003] = "SsCommError_InvalidLength",
        [9004] = "SsCommError_Overflow",
        [9005] = "SsCommError_InvalidSigns",
        [9006] = "SsCommError_InvalidTag",
        [9007] = "SsCommError_InvalidCrc",
        [9008] = "SsCommError_InvalidCommand",
        [9009] = "SsCommError_InvalidResponseData",
        [9010] = "SsCommError_InvalidPrecision",
        [9011] = "SsCommError_FailedDecode",
        [9012] = "SsCommError_FailedEncode",
        [9013] = "SsCommError_Unrecognized",
        [9014] = "SsCommError_OutOfValidLength",
        [9015] = "SsCommError_IncompleteData",
        [9016] = "SsCommError_InvalidValueRange",
        [9017] = "SsCommError_InvalidDeviceHandle",
        [9018] = "SsCommError_DeviceOpenFailed",
        [9019] = "SsCommError_DeviceCloseFailed",
        [9020] = "SsCommError_DeviceWriteError",
        [9021] = "SsCommError_DeviceReadError",
        [9022] = "SsCommError_OpenFailedDeviceNotFound",
        [9023] = "SsCommError_OpenFailedAccessDenied",
        [9024] = "SsCommError_OpenFailedSignalTimeout",
        [9025] = "SsCommError_SetupCommBuffers",
        [9026] = "SsCommError_SetCommTimeouts",
        [9027] = "SsCommError_GetCommState",
        [9028] = "SsCommError_SetCommState",
        [9029] = "SsCommError_PurgeComm",
        [9030] = "SsCommError_ReadDataTimeout",
        [9031] = "SsCommError_ReadDataError",
        [9032] = "SsCommError_WriteDataTimeout",
        [9033] = "SsCommError_WriteDataError",
        [9034] = "SsCommError_LoadDbsFailed",
        [9035] = "SsCommError_LoadObjectFailed",
        [9036] = "SsCommError_LoadDbModelFailed",
        [9037] = "SsCommError_BuildRequestFailed",
        [9999] = "SsCommError_UnkownError",

        // Observed Callback1 offset error codes (90000 + SsCommError offset 14..21)
        [90014] = "CallbackError_OutOfValidLength (90000 + 14)",
        [90015] = "CallbackError_IncompleteData (90000 + 15)",
        [90016] = "CallbackError_InvalidValueRange (90000 + 16)",
        [90017] = "CallbackError_InvalidDeviceHandle (90000 + 17)",
        [90018] = "CallbackError_DeviceOpenFailed (90000 + 18)",
        [90019] = "CallbackError_DeviceCloseFailed (90000 + 19)",
        [90020] = "CallbackError_DeviceWriteError (90000 + 20)",
        [90021] = "CallbackError_DeviceReadError (90000 + 21)"
    };

    private static readonly IReadOnlyDictionary<int, string> EventNames = new Dictionary<int, string>
    {
        [8000] = "SsCommEvent_DeviceOpenSucceed",
        [8001] = "SsCommEvent_DeviceOpenFailed",
        [8002] = "SsCommEvent_DeviceCloseSucceed",
        [8003] = "SsCommEvent_DeviceCloseFailed",
        [8004] = "SsCommEvent_DeviceConnectSucceed",
        [8005] = "SsCommEvent_DeviceConnectFailed",
        [8006] = "SsCommEvent_ProgrammerReadingSucceed",
        [8007] = "SsCommEvent_ProgrammerReadSucceed",
        [8008] = "SsCommEvent_ProgrammerReadFailed",
        [8009] = "SsCommEvent_ProgrammerWritingSucceed",
        [8010] = "SsCommEvent_ProgrammerWriteSucceed",
        [8011] = "SsCommEvent_ProgrammerWriteFailed",
        [8012] = "SsCommEvent_LedDriverReadingSucceed",
        [8013] = "SsCommEvent_LedDriverReadSucceed",
        [8014] = "SsCommEvent_LedDriverReadFailed",
        [8015] = "SsCommEvent_LedDriverWritingSucceed",
        [8016] = "SsCommEvent_LedDriverWriteSucceed",
        [8017] = "SsCommEvent_LedDriverWriteFailed",
        [8018] = "SsCommEvent_DecodeConnectSucceed",
        [8019] = "SsCommEvent_DecodeConnectFailed",
        [8020] = "SsCommEvent_DecodeProgrammerReadSucceed",
        [8021] = "SsCommEvent_DecodeProgrammerReadFailed",
        [8022] = "SsCommEvent_DecodeProgrammerWriteSucceed",
        [8023] = "SsCommEvent_DecodeProgrammerWriteFailed",
        [8024] = "SsCommEvent_DecodeLedDriverReadSucceed",
        [8025] = "SsCommEvent_DecodeLedDriverReadFailed",
        [8026] = "SsCommEvent_DecodeLedDriverWriteSucceed",
        [8027] = "SsCommEvent_DecodeLedDriverWriteFailed",
        [8999] = "SsCommEvent_Unkown",

        // Observed Callback1 real runtime event codes from Programmer3.dll (0x100a09c0..0x100a0cf0) & SosenProgrammerV2.exe (0x0040f620)
        [1] = "Callback1_OperationStarted",
        [2] = "Callback1_PrepareOrPortOpenFailed",
        [3] = "Callback1_UnrecognizedPortType",
        [4] = "Callback1_CommError",
        [100] = "Callback1_ConnectStarted",
        [101] = "Callback1_ConnectSucceed",
        [102] = "Callback1_NfcReaderConnectSucceed",
        [103] = "Callback1_NfcReaderConnectFailed",
        [104] = "Callback1_NfcReaderConnectSucceedAlt",
        [105] = "Callback1_ConnectLedDriverFailed",
        [106] = "Callback1_ConnectFailed",
        [107] = "Callback1_Disconnected",
        [201] = "Callback1_PortOpenFailed",
        [300] = "Callback1_WriteProgrammerSucceed",
        [301] = "Callback1_WriteProgrammerFailed",
        [302] = "Callback1_ReadProgrammerSucceed",
        [303] = "Callback1_ReadProgrammerFailed",
        [400] = "Callback1_WriteLedDriverSucceed",
        [401] = "Callback1_WriteLedDriverFailed",
        [402] = "Callback1_WriteLedDriverFailed_402",
        [403] = "Callback1_WriteLedDriverFailed_403",
        [404] = "Callback1_WriteLedDriverFailed_404",
        [500] = "Callback1_WriteProgress_500",
        [501] = "Callback1_WriteProgress_501",
        [600] = "Callback1_ReadLedDriverSucceed",
        [601] = "Callback1_ReadLedDriverFailed_601",
        [602] = "Callback1_ReadLedDriverFailed",
        [603] = "Callback1_ReadLedDriverFailed_603",
        [604] = "Callback1_ReadLedDriverFailed_604",
        [605] = "Callback1_ReadLedDriverFailed_605",
        [606] = "Callback1_ReadLedDriverFailed_606",
        [607] = "Callback1_ReadLedDriverFailed_607",
        [608] = "Callback1_ReadLedDriverFailed_608",
        [700] = "Callback1_DeleteLedDriverSucceed",
        [701] = "Callback1_DeleteLedDriverFailed",
        [900] = "Callback1_ControlSucceed",
        [901] = "Callback1_ControlFailed",
        [1000] = "Callback1_ReadTemperatureSucceed",
        [1001] = "Callback1_ReadTemperatureFailed",
        [1700] = "Callback1_DeviceBusy"
    };

    private static readonly IReadOnlySet<int> FailureEventCodes = new HashSet<int>
    {
        2, 3, 4,
        103, 105, 106, 201,
        301, 303,
        401, 402, 403, 404,
        601, 602, 603, 604, 605, 606, 607, 608,
        701, 901, 1001, 1700,
        8001, 8003, 8005, 8008, 8011, 8014, 8017, 8019, 8021, 8023, 8025, 8027
    };

    private static readonly IReadOnlySet<int> ProgressEventCodes = new HashSet<int>
    {
        1, 100, 500, 501,
        8000, 8006, 8009, 8012, 8015
    };

    public static string DescribeError(int code) =>
        ErrorNames.TryGetValue(code, out var name)
            ? $"{name} ({code})"
            : $"UnknownError ({code})";

    public static string DescribeEvent(int code) =>
        EventNames.TryGetValue(code, out var name)
            ? $"{name} ({code})"
            : $"UnknownEvent ({code})";

    public static bool IsFailureEvent(int code) => FailureEventCodes.Contains(code);

    public static bool IsProgressEvent(int code) => ProgressEventCodes.Contains(code);

    public static bool IsKnownErrorCode(int code) => code != NoError && ErrorNames.ContainsKey(code);
}
