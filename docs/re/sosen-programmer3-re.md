# Sosen `Programmer3.dll` Reverse Engineering Reference (`SosenProgrammerV2_V02.261104`)

**Analysis Date:** 2026-12-10  
**Vendor Package:** `SosenProgrammerV2_V02.261104/` (strictly read-only reference directory)  
**Target Consumed By:** `BlackLightProgrammer.Adapter.Sosen` (`win-x86` out-of-process adapter; Task 7 native bridge & Task 8 schema/server)

---

## 1. REA Evidence Summary & Analysis Context

### 1.1 Environment, Methodology & Scope Discipline

- **Decompiler availability (Observed):** Ghidra, IDA Pro, and Kuna decompilers are not configured on this analysis host (`GHIDRA_INSTALL_DIR` is unset).
- **Evidence acquisition:** All PE export inventories, PE import tables, PE resource trees, binary hardening flags, and unencrypted SQLite checks were executed via the **REA (`reverse-engineer-anything`) MCP server** (`inspect_native_exports`, `inspect_pe_imports`, `inspect_pe_resources`, `inspect_binary_hardening`, `inspect_sqlite_database`, `inspect_analysis_view`). Function-level calling conventions, stack frame sizes, callback trampolines, delay-load thunks, `Model` struct offsets, and `GetChannelParameter`/`SetChannelParameter` switch dispatch tables were obtained via deterministic Python static PE and x86 instruction/xref inspection scripts (`deep_x86_probe.py`, `probe_details.py`, `probe_deep4..14.py` in the analysis scratch directory), alongside direct reading of shipped `.h`, `.ini`, `.csv`, and language INI files.
- **Evidence separation:** Throughout this document, claims are tagged as:
  - **Observed:** Directly backed by a named REA `evidence_id`, file SHA-256, plaintext file content, PE table entry, or disassembled x86 instruction sequence/VA.
  - **Inferred:** Derived logically from static control flow, caller/callee type propagation, or struct stride patterns, without live execution.
  - **Unknown:** Dynamic runtime values, hardware device state, undocumented bitfield labels, or ABI behaviors requiring live `win-x86` execution tests (`SosenNativeBridgeTests` in Task 7).
- **Read-only & out-of-scope boundaries:** Zero files in `SosenProgrammerV2_V02.261104/`, `T4TP/`, or `Inventronics-Multi-Programmer-Setup-1-1/` were modified. Firmware updaters (`SsUpdate.dll`), QR label printing (`qrencode.dll`), online DB updaters, and any encryption/password/OTP-lockdown bypass mechanisms are explicitly out of scope.

### 1.2 Analyzed PE & Database Artifacts (REA Evidence Ledger)

| Artifact Path (relative to `SosenProgrammerV2_V02.261104\`) | Size (bytes) | SHA-256 | REA Tool(s) & `evidence_id` | Key Observed Facts |
| :--- | ---: | :--- | :--- | :--- |
| `DllExport\bin\Programmer3.dll` | 4,063,744 | `cca2ab22844c3b73ad3149b27ae9ab1ac13d21463fcb5a735c2a244dad2008b5` | `inspect_native_exports`: `ev_76f3dd20d8dc72f92e71491541be39f1fdbabfae9454019ea9398151ee5d06e8`<br>`inspect_pe_imports`: `ev_0544bc14f40cd0958e96580dbb87fdbfc07ed024fe29458b74ca24ec1949fd73`<br>`inspect_binary_hardening`: `ev_6b6f1623289069b90bcee0d0d6a2a2c1ab2a99cc9e2742fa8fdc54e8e0ce061f`<br>`inspect_pe_resources`: `ev_f59f42af85b598828de5317705831ede7d01f5ccf87745bb4e94421005b576de` | PE32 x86 (32-bit), ImageBase `0x10000000`, 75 `__stdcall` exports, 12 imported DLLs / 404 imports (imphash `7407670ef5a1f442cdebd6b823263707`), 0 delay-imports, 81 resources. |
| `SosenProgrammerV2.exe` | 12,859,392 | `abd94fcae921d116814a6f4290da6002a5e47124c9be67e762ec205d16c489d4` | `inspect_pe_imports`: `ev_8a93b9c29fea16ced929b5072f2fdc412fd001d166d85cf80d14d3ff5214c19d`<br>`inspect_binary_hardening`: `ev_8c5584c3333f4b185479dea24603a14b728773ee1c69ac01857bb68642460ed81`<br>`inspect_pe_resources`: `ev_852086c2b76954c05119c3182bfac05ec240bb2b3ad021b6f61ce7b2838b74f5` | PE32 x86 host app, imphash `21d6bc1ee20608ea614d16fc7e41c509`, 19 direct DLLs / 744 imports + 4 delay DLLs / 78 imports (`Programmer3.dll`: 59, `SosenResource.dll`: 8, `StdLibCurl.dll`: 6, `SsUpdate.dll`: 5), 1,170 resources. |
| `DllExport\bin\sqlite3mc.dll` | 1,870,848 | `36f45471705fa4f703de0185ffb21a217335528b4b8c9c173354a05c3609220b` | `inspect_native_exports`: `ev_033fa54bb1e88c7d5305545a4d2abb0fafe32fdb066612bffff3a8ac226ae9ee`<br>`inspect_analysis_view`: `ev_45709a89da4d9e031fdad71212ede532fa9225f95c3e522e62ea571fb624049e`<br>`inspect_pe_imports`: `ev_ae43cf57ee4bc0cc9ef3d31448f5ccde26307263637820b8f50be91e61d73cef`<br>`inspect_binary_hardening`: `ev_c883a78a580619803b24db67924d5a50d52566d01120c2a3bcef67a523b7961c` | PE32 x86 SQLite3 Multiple Ciphers engine, 372 exports. |
| `DllExport\bin\StdHv.dll` | 968,192 | `2b587de05fdece1200a7fb63d7d1ca04263bb5b088d5c199b638efee7b21ecce` | `inspect_native_exports`: `ev_c05aaf1506f332c6da365100fddeb397b48c26deb1bb908485ba998a88f13ceb`<br>`inspect_analysis_view`: `ev_03fae7ceec05151f344c736004766b1faf084f5473da460cdd65ce8f40de5023`<br>`inspect_pe_imports`: `ev_81279e29410ecc17f4ff2c028a191c2241fdddb8e7e0b15ab415656afc3a12a7`<br>`inspect_binary_hardening`: `ev_18635bbf4553100e0380e6eb54aad6bdb84c364f4c2c54756a01cbd81b0dc984` | PE32 x86 `libhv` I/O/HTTP library (42 functions directly imported by `Programmer3.dll`), 757 exports. |
| `DllExport\bin\StdLibCurl.dll` | 854,016 | `c78d51e887d2d591a35eb10887cda74bd1dfd28860203632ee1c48e005e4c8be` | `inspect_native_exports`: `ev_288a0ad9f373fe5ee58818c1121f824e091d62b6fad881aa88b290591edc653d`<br>`inspect_analysis_view`: `ev_da4dff6e782bf655bf150c2e8efefa177b0c81fc758333577f41a191e44061d6`<br>`inspect_pe_imports`: `ev_82c58ba7ceaedd4e41c3d3196e5126517a332116f256c5edc7a2fbde80656b24`<br>`inspect_binary_hardening`: `ev_a515b4f8a5ad816f48039267922683a0d3dd5a42512c515205ef607216cd8a6a` | PE32 x86 `libcurl` build, 100 exports. |
| `Library\feusb.dll` | 1,088,512 | `65c6f47835f969fa19291d49cbb4668f26c2e5fe374237a16e77ed87cc093e61` | `inspect_native_exports`: `ev_edcb58cb9dd6c60962ce677446f51bef835b94c01dac7351a4b7cabc8ccc3cf6`<br>`inspect_analysis_view`: `ev_c0ea0c68b3f0a437547fdadf533fb2e4c7fce7f38691ae22f300051e129c77a9`<br>`inspect_pe_imports`: `ev_3b62c1de0c94e72249b9f1655c11fb8679ec3c8c094a8d66ad77398ec256e2f5`<br>`inspect_binary_hardening`: `ev_76bba88779136266df5c2828840f9c6d0be177e5b047f05e3ba5a26929dcbc80` | PE32 x86 FEIG ELECTRONIC USB reader SDK (`FEUSB_*`), dynamically loaded via `LoadLibrary` by `Programmer3.dll` (12 resolved functions), 36 exports. |
| `Library\Empty.db` | 0 | `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` | `inspect_sqlite_database`: `ev_1bb4283092727a2f1120a0c223d25733a54eb8a9daa2dc6516c61d8ade9c625f` | Valid empty SQLite container (`tables: []`). |
| `Library\log.db` | 12,288 | `469a3c5719325b503acf50d118efe83e2079ff33f4c0182b546910bab8a8b24e` | `inspect_sqlite_database` error (`invalid_format`) | Header `5ac0414cc51498c12e3d3c4183d35131`; encrypted `sqlite3mc` DB. |
| `DllExport\DBase\DBase_N1.db` | 561,152 | `45547e65ff9aa9730de9bef19e1b3ce4724bc06f09e51a4439d72ec6b7c0b71c` | `inspect_sqlite_database` error (`invalid_format`) | Header `da3b0690681590e8cf7fb9e8780fcc25`; encrypted `sqlite3mc` DB. |
| `DllExport\DBase\DBase_DALI.db` | 102,400 | `8bf9b29a6294a2d87e7cb98b2fb0bf2aa48cdcf6dfeb8f5aa00d5e077654949f` | `inspect_sqlite_database` error (`invalid_format`) | Header `ac2a5dd42b7446741589d6300ce1ad8c`; encrypted `sqlite3mc` DB. |
| `DllExport\DBase\DBase_VD4.db` | 843,776 | `0ddab5e6873f9f580e49e94b14f95e461d04423aa21f0f295a93465c98d6ba0f` | `inspect_sqlite_database` error (`invalid_format`) | Header `98732eb9654cf6424e10f4923d5e31d3`; encrypted `sqlite3mc` DB. |
| `DllExport\DBase\DBase_V12D3.db` | 225,280 | `542ebaf9d6c939175ac0ae2018a3e07ea2905561170026826edf3400626372d5` | Static SHA-256 + header read | Header `15f69d1f2cc46876b2ee72f04a90774e`; encrypted `sqlite3mc` DB. |

### 1.3 PE Imports, Hardening & Architecture Constraints

- **`Programmer3.dll` static import dependencies (Observed, `ev_0544bc...`):** Imports **404** symbols across **12** DLLs (`StdHv.dll` [42], `KERNEL32.dll` [223], `USER32.dll` [93], `GDI32.dll` [23], `SHLWAPI.dll` [4], `SETUPAPI.dll` [4], `IPHLPAPI.DLL` [1], `WS2_32.dll` [3], `OLEACC.dll` [2], `WINSPOOL.DRV` [3], `ole32.dll` [3], `OLEAUT32.dll` [3]). Note: `sqlite3mc.dll` and `StdLibCurl.dll` are not in the static PE IDT of `Programmer3.dll` (and `feusb.dll` is loaded dynamically at runtime via `0x101356c0`); ensure `StdHv.dll`, `sqlite3mc.dll`, `StdLibCurl.dll`, and `feusb.dll` are staged alongside `Programmer3.dll` / `<LibraryDir>`.
- **Binary hardening (Observed, `ev_6b6f16...`, `ev_8c5584...`):** Both `Programmer3.dll` and `SosenProgrammerV2.exe` have `dynamic_base: enabled` (ASLR), `nx_compat: enabled` (DEP), `cfg_instrumented: enabled`, `debug_record_present: enabled`, and `guard_cf: disabled`, `authenticode_present: disabled`, `force_integrity: disabled`, `no_seh: disabled`.
- **x86 hosting implication (Observed):** All native Sosen binaries are 32-bit `PE32` (`machine: 332`, `architecture: x86`). They cannot be loaded in-process by the 64-bit (`win-x64`) WPF shell and MUST execute inside an isolated `win-x86` adapter host (`BlackLightProgrammer.Adapter.Sosen.exe`).

### 1.4 Supporting Plaintext Header / INI / Language Artifacts

| Relative Path | Size (bytes) | SHA-256 | Format |
| :--- | ---: | :--- | :--- |
| `DllExport\include\SosenProgrammerCodec.h` | 3,101 | `b10366350c4b2396733997f11b9d237198de449b1a0ba71829c61ee9a13d054a` | C header (`#pragma once`, 22 codec build/decode C declarations; distinct from `Programmer3.dll`!) |
| `DllExport\include\SosenProgrammerDef.h` | 4,032 | `f790c4a3926552d4a2b919f8bcfd42cf1aa3e82729613dfba5e6ec34b4703014` | C header (`SsCommStrcPart`, `SsCommStrcRequest`, `SsCommStrcResponse`, `SsCommError_*`, `SsCommEvent_*`) |
| `Config\Config.ini` | 983 | `1c33ab18b7ff42f77174f69ee9c5e635faa72a32b85e0b0a9a26e36ccf7e0d9a` | UTF-8/ASCII INI (`[Config]`, 42 keys incl. `DBaseCount=11`) |
| `Config\Ffeig.ini` | 54 | `6cc13592f57b3c654aa06a7467bb13034935b1cc8c392c0531c21a28afdf8707` | ASCII INI (`RfDefault=Off`, `DisableRfOff=0`, `DisableRfOn=0`) |
| `Config\Version.ini` | 39 | `df1f82b0cab26753285415d1d90f641156784b870778d08094d6c3850079593b` | ASCII INI (`[Version]`, `Main=02`, `Version=02.261104`) |
| `Library\CfgSerial.dll` | 155 | `b6b90f3e0d2faef9e12297c8d45ca03fa6ca49d6155dbf5ff2e651a7982d3316` | Plaintext INI (`[Serial]`, NOT a PE DLL!) |
| `Library\CommReadDrv.dll` | 368 | `9d43232fb046f0ecce4c1fa742a5e48e4dd60782e81641dac880e32bce05aaf2` | Plaintext INI (retry/timeout config, NOT a PE DLL!) |
| `Library\CommWriteDrv.dll` | 353 | `e82ae24199161fa18d6aaaa2d7ff80a5fc9f48e72b733159c543dc2d021c5b4b` | Plaintext INI (retry/timeout config, NOT a PE DLL!) |
| `Language\1.en_US.dll` | 67,338 | `c8083961e1d16b1e0c5a7c9278441e1ea35f91d7d6624b9b34f52387339f5cac` | Plaintext INI (`[Language]`, 1,252 keys, NOT a PE DLL!) |
| `DllExport\DBase\AllDBaseSort.ini` | 181 | `587da0cc87153c69ad430d687474f6a9735e124f7426f0096289ef34e1c64640` | Plaintext INI (`DBaseCount=5`, 6 `DBaseN=` lines) |

---

## 2. `Programmer3.dll` Export Inventory (75 Exports) & P/Invoke Signatures

### 2.1 Binary Calling Convention, String ABI & Buffer Rules

1. **`__stdcall` Export Decoration (Observed):** All 75 exports use MSVC x86 `__stdcall` name decoration (`_Name@N`, where `N` is stack argument bytes cleaned via `ret` or `ret 0xN`, confirmed on all 75 export stubs in `0x100030e0..0x100044c0` and `0x10009390..0x100094a4`, plus REA export table `ev_76f3dd...`). C# `[DllImport]` MUST use `CallingConvention = CallingConvention.StdCall`, `ExactSpelling = true`, and the full decorated `EntryPoint` (e.g., `EntryPoint = "_SosenProgrammerV3InitW@12"`).
2. **`bool` Return Size (Observed):** Native functions returning booleans set `al` (`xor al, al` / `mov al, 0x01` / `movzx8 eax, al`). P/Invoke declarations MUST marshal boolean returns as `[return: MarshalAs(UnmanagedType.I1)] bool` (1-byte signed/unsigned char), NOT 4-byte Win32 `BOOL`.
3. **Asymmetric String Encodings (Observed):** String pointer parameters and returns are NOT uniformly Unicode:
   - **UTF-16LE (`const wchar_t*`):** `InitW@12` (`LPWStr`), `OpenModelFileW@4` (`LPWStr`), and **`GetPortName@4` return** (`IntPtr` -> `Marshal.PtrToStringUni`: proven by `0x10003428` `sizeof(wchar_t)=2` scaling and `SosenProgrammerV2.exe` `0x0040c320` -> `0x00410f80` `sar ecx, 1` `CStringW` assignment).
   - **ANSI (`const char*`, Windows system ACP):** `Init@12` (`LPStr`), **`SaveModelFile@4`** (`LPStr`! Proven by `0x101337f2` calling `0x1028d1b0` -> `0x100039f0` `CStringA::operator=`, matching `SosenProgrammerV2.exe` `0x009d5590` -> `0x007de2f0` wide-to-multi-byte conversion before calling `[0x00d55af4]`), `SdkVersion@0` (`IntPtr` -> `Marshal.PtrToStringAnsi`), `PrepareSaveModelFileName@0` (`IntPtr` -> `Marshal.PtrToStringAnsi`), `GetChannelParameterStr@8` (`IntPtr` -> `Marshal.PtrToStringAnsi`), `GuidsV3GetMdlName@4` / `GetMdlDescribe@4` / `GetFileName@4` / `GetVersion@4` (`IntPtr` -> `Marshal.PtrToStringAnsi`), and `NicksV3GetNick@4` (`0x10004390` copies `0x82 * 4 + 1 = 521` bytes via `rep movsd; movsb` into caller buffer).
   - **Do NOT use `[DllImport]` automatic string return marshaling on returned pointers (`const char*` / `const wchar_t*`)**, because CLR tries to `CoTaskMemFree` returned `string`s! Return `IntPtr` and read with `Marshal.PtrToStringAnsi` / `Marshal.PtrToStringUni`.
4. **Callbacks are `__cdecl`, NOT `__stdcall` (Observed):** Both `SetCallback1@4` and `SetCaptureCallback@4` invoke user callbacks via caller cleanup (`add esp, 12` at `0x1000d8d6` and `add esp, 4` at `0x100a08d0`). See Section 5 for exact `[UnmanagedFunctionPointer(CallingConvention.Cdecl)]` signatures.
5. **Active `Model`, Catalog & Translator Struct Sizes (Observed):**
   - **Active `Model` (`V2`):** `GetModel@8`, `GetModel2@4`, `SetModel@4`, and `Trans{D3,D4}ToV2` zero/copy **`0x5726` (`22,310`) bytes** (`0x10004410`, `0x10004460`, `0x100044a0`, `0x10026202`).
   - **Catalog `GuidsV3GetModelByTbId@20` Output:** **`0x572e` (`22,318`) bytes** (`[+0x0000]` `uint32` `val0`/protocol ID, **`[+0x0004..+0x5729]`** `0x5726`-byte `Model` passed to `SetModel`, `[+0x572a]` `uint32` `val1`; proven at `0x10142bc0`).
   - **Version Translator Structs (`Group E`):** `V11` = **`0x983c` (`38,972`) bytes** (`0x10073e40`), `D4` = **`0x2fd4` (`12,244`) bytes** (`0x10030822`), `D3` = **`0x2409` (`9,225`) bytes** (`0x100261e2`).
6. **Host Usage Split (Observed, `ev_8a93b9...`):** `SosenProgrammerV2.exe` delay-imports **59 of 75** exports (`[0..58]` indexed per row below). The remaining **16 exports** (`Init@12`, `OnDeviceChange@4`, `IsModelValid@0`, `IsOutsideFileNameEnable@0`, `GetOutsideFileName@4`, `GetChannelParameter@8`, `GetChannelParameterStr@8`, `GetChannelParameterU32@8`, `SetChannelParameter@12`, `IsParameterValid@0`, `PickValidOtpResistanceByChannel@8`, `PickValidOtpTemperatureByChannel@8`, `NicksV3PickTemperature@4`, `IsOtpLockdownPasswordIsConfirmed@0`, `IsOtpLockdownPasswordIsSystemCreated@0`, `IsOtpLockdownPasswordLogin@4`) are not in the EXE delay-IAT and are exposed for SDK/library callers.

### 2.2 Complete 75-Export Table

#### Group A — Initialization, Version & Callbacks (6 exports)

| Ord | Exact Export Name (`_Name@N`) | VA | `@N` / Args | C Prototype (`__stdcall`) | C# P/Invoke Declaration (`EntryPoint` = Export Name) | EXE Used |
| ---: | :--- | :---: | :---: | :--- | :--- | :---: |
| #40 | `_SosenProgrammerV3InitW@12` | `0x10003110` | `@12` (3) | `void __stdcall SosenProgrammerV3InitW(const wchar_t* dbaseDir, const wchar_t* configDir, const wchar_t* libraryDir);` | `static extern void InitW([MarshalAs(UnmanagedType.LPWStr)] string dbaseDir, [MarshalAs(UnmanagedType.LPWStr)] string configDir, [MarshalAs(UnmanagedType.LPWStr)] string libraryDir);` | Yes `[28]` |
| #39 | `_SosenProgrammerV3Init@12` | `0x10003260` | `@12` (3) | `void __stdcall SosenProgrammerV3Init(const char* dbaseDir, const char* configDir, const char* libraryDir);` | `static extern void Init([MarshalAs(UnmanagedType.LPStr)] string dbaseDir, [MarshalAs(UnmanagedType.LPStr)] string configDir, [MarshalAs(UnmanagedType.LPStr)] string libraryDir);` | No |
| #66 | `_SosenProgrammerV3SdkVersion@0` | `0x100030e0` | `@0` (0) | `const char* __stdcall SosenProgrammerV3SdkVersion(void);` | `static extern IntPtr SdkVersion();` | Yes `[27]` |
| #68 | `_SosenProgrammerV3SetAdmin@4` | `0x100033a0` | `@4` (1) | `void __stdcall SosenProgrammerV3SetAdmin(int adminLevel);` | `static extern void SetAdmin(int adminLevel);` *(Observed `0x1028da97` writes signed `int32` `[ebp+8]` -> `[0x103c9214]`; `0x1028d8e1..0x1028d9ec` check `0`, `7777`, `8888`, `9999`, `99999`; EXE `0x00a10180` pushes `DWORD` `[0x00f630e4]`)* | Yes `[39]` |
| #69 | `_SosenProgrammerV3SetCallback1@4` | `0x100034e0` | `@4` (1) | `void __stdcall SosenProgrammerV3SetCallback1(void* pCallback1);` | `static extern void SetCallback1(SosenCallback1Delegate callback);` | Yes `[29]` |
| #1 | `_SosenProgrammerCapture3SetCaptureCallback@4` | `0x100041b0` | `@4` (1) | `void __stdcall SosenProgrammerCapture3SetCaptureCallback(void* pCaptureCb);` | `static extern void SetCaptureCallback(SosenCaptureCallbackDelegate callback);` | Yes `[30]` |

#### Group B — Port Discovery, Selection & Connection Lifecycle (13 exports)

| Ord | Exact Export Name (`_Name@N`) | VA | `@N` / Args | C Prototype (`__stdcall`) | C# P/Invoke Declaration (`EntryPoint` = Export Name) | EXE Used |
| ---: | :--- | :---: | :---: | :--- | :--- | :---: |
| #73 | `_SosenProgrammerV3SetPortTypeIndex@4` | `0x100034b0` | `@4` (1) | `void __stdcall SosenProgrammerV3SetPortTypeIndex(int portTypeIndex);` | `static extern void SetPortTypeIndex(int portTypeIndex);` | Yes `[44]` |
| #35 | `_SosenProgrammerV3GetPortTypeIndex@0` | `0x100034a0` | `@0` (0) | `int __stdcall SosenProgrammerV3GetPortTypeIndex(void);` | `static extern int GetPortTypeIndex();` | Yes `[43]` |
| #26 | `_SosenProgrammerV3EnumPorts@0` | `0x100033d0` | `@0` (0) | `void __stdcall SosenProgrammerV3EnumPorts(void);` | `static extern void EnumPorts();` | Yes `[40]` |
| #36 | `_SosenProgrammerV3GetPortsCount@0` | `0x100033f0` | `@0` (0) | `int __stdcall SosenProgrammerV3GetPortsCount(void);` | `static extern int GetPortsCount();` | Yes `[41]` |
| #34 | `_SosenProgrammerV3GetPortName@4` | `0x10003410` | `@4` (1) | `const wchar_t* __stdcall SosenProgrammerV3GetPortName(int index);` | `static extern IntPtr GetPortName(int index);` *(decode via `Marshal.PtrToStringUni`)* | Yes `[31]` |
| #67 | `_SosenProgrammerV3SelectPort@4` | `0x10003440` | `@4` (1) | `int __stdcall SosenProgrammerV3SelectPort(int index);` | `static extern int SelectPort(int index);` *(returns `PortClass`: `1`=COM, `2`=FEIG, `3`=HID)* | Yes `[42]` |
| #37 | `_SosenProgrammerV3GetSelectPortClass@0` | `0x10003480` | `@0` (0) | `int __stdcall SosenProgrammerV3GetSelectPortClass(void);` | `static extern int GetSelectPortClass();` | Yes `[1]` |
| #38 | `_SosenProgrammerV3GetSelectPortIndex@0` | `0x10003460` | `@0` (0) | `int __stdcall SosenProgrammerV3GetSelectPortIndex(void);` | `static extern int GetSelectPortIndex();` | Yes `[32]` |
| #71 | `_SosenProgrammerV3SetCommSpeedIndex@4` | `0x100034d0` | `@4` (1) | `void __stdcall SosenProgrammerV3SetCommSpeedIndex(int speedIndex);` | `static extern void SetCommSpeedIndex(int speedIndex);` | Yes `[46]` |
| #30 | `_SosenProgrammerV3GetCommSpeedIndex@0` | `0x100034c0` | `@0` (0) | `int __stdcall SosenProgrammerV3GetCommSpeedIndex(void);` | `static extern int GetCommSpeedIndex();` | Yes `[45]` |
| #21 | `_SosenProgrammerV3Connect@0` | `0x100034f0` | `@0` (0) | `void __stdcall SosenProgrammerV3Connect(void);` | `static extern void Connect();` | Yes `[2]` |
| #25 | `_SosenProgrammerV3Disconnect@0` | `0x10003520` | `@0` (0) | `void __stdcall SosenProgrammerV3Disconnect(void);` | `static extern void Disconnect();` | Yes `[3]` |
| #53 | `_SosenProgrammerV3OnDeviceChange@4` | `0x100033c0` | `@4` (1) | `void __stdcall SosenProgrammerV3OnDeviceChange(void* reserved);` | `static extern void OnDeviceChange(IntPtr reserved);` *(Observed no-op: immediate `pop ebp; ret 4`)* | No |

#### Group C — Model Catalog (`GuidsV3`), Active Model State & Vendor `.ssl`/`.mdl` Files (19 exports)

| Ord | Exact Export Name (`_Name@N`) | VA | `@N` / Args | C Prototype (`__stdcall`) | C# P/Invoke Declaration (`EntryPoint` = Export Name) | EXE Used |
| ---: | :--- | :---: | :---: | :--- | :--- | :---: |
| #11 | `_SosenProgrammerGuidsV3Size@0` | `0x100041c0` | `@0` (0) | `int __stdcall SosenProgrammerGuidsV3Size(void);` | `static extern int GuidsV3Size();` | Yes `[47]` |
| #4 | `_SosenProgrammerGuidsV3GetMdlName@4` | `0x100041f0` | `@4` (1) | `const char* __stdcall SosenProgrammerGuidsV3GetMdlName(int index);` | `static extern IntPtr GuidsV3GetMdlName(int index);` | Yes `[52]` |
| #3 | `_SosenProgrammerGuidsV3GetMdlDescribe@4` | `0x10004210` | `@4` (1) | `const char* __stdcall SosenProgrammerGuidsV3GetMdlDescribe(int index);` | `static extern IntPtr GuidsV3GetMdlDescribe(int index);` | Yes `[53]` |
| #2 | `_SosenProgrammerGuidsV3GetFileName@4` | `0x10004250` | `@4` (1) | `const char* __stdcall SosenProgrammerGuidsV3GetFileName(int index);` | `static extern IntPtr GuidsV3GetFileName(int index);` | Yes `[55]` |
| #6 | `_SosenProgrammerGuidsV3GetPowerNamed@4` | `0x100041d0` | `@4` (1) | `int __stdcall SosenProgrammerGuidsV3GetPowerNamed(int index);` | `static extern int GuidsV3GetPowerNamed(int index);` | Yes `[51]` |
| #9 | `_SosenProgrammerGuidsV3GetVersion@4` | `0x10004270` | `@4` (1) | `const char* __stdcall SosenProgrammerGuidsV3GetVersion(int index);` | `static extern IntPtr GuidsV3GetVersion(int index);` | Yes `[56]` |
| #7 | `_SosenProgrammerGuidsV3GetRepeat@4` | `0x10004290` | `@4` (1) | `bool __stdcall SosenProgrammerGuidsV3GetRepeat(int index);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool GuidsV3GetRepeat(int index);` | Yes `[57]` |
| #10 | `_SosenProgrammerGuidsV3IsFileTypeValid@4` | `0x10004230` | `@4` (1) | `bool __stdcall SosenProgrammerGuidsV3IsFileTypeValid(int index);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool GuidsV3IsFileTypeValid(int index);` | Yes `[54]` |
| #8 | `_SosenProgrammerGuidsV3GetTbId@20` | `0x100042b0` | `@20` (5) | `bool __stdcall SosenProgrammerGuidsV3GetTbId(int guidIndex, uint32_t* outArg1, uint32_t* outArg2, uint32_t* outArg3, uint32_t* outArg4);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool GuidsV3GetTbId(int guidIndex, out uint outArg1, out uint outArg2, out uint outArg3, out uint outArg4);` *(ALL 4 are `out uint` pointers! `0x100042f2` unconditionally writes `*outArg4` even on `false`, so `NULL` crashes; `0x10145650` fills `*(uint*)entry`, `+0x09/+0x6ef`, `+0x0d/+0x6f3`, `+0x20b4`)* | Yes `[48]` |
| #5 | `_SosenProgrammerGuidsV3GetModelByTbId@20` | `0x10004310` | `@20` (5) | `bool __stdcall SosenProgrammerGuidsV3GetModelByTbId(uint32_t val0, uint32_t val1, uint32_t val2, uint32_t val3, void* outCatalogBuf22318);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool GuidsV3GetModelByTbId(uint val0, uint val1, uint val2, uint val3, [Out] byte[] outCatalogBuf22318);` *(MUST allocate `0x572e` [`22,318`] bytes! `0x10142bc0` writes `[+0]=val0`, `Model` (`0x5726` B) at **`+0x04`**, `[+0x572a]=val1`; slice `+0x04` before `SetModel`)* | Yes `[49]` |
| #72 | `_SosenProgrammerV3SetModel@4` | `0x100044a0` | `@4` (1) | `void __stdcall SosenProgrammerV3SetModel(const void* modelBuf);` | `static extern void SetModel(byte[] modelBuf);` *(copies `0x5726` bytes into active buffer)* | Yes `[13]` |
| #32 | `_SosenProgrammerV3GetModel@8` | `0x10004410` | `@8` (2) | `void __stdcall SosenProgrammerV3GetModel(void* outModelBuf, uint32_t* outTbId);` | `static extern void GetModel([Out] byte[] outModelBuf, out uint outTbId);` *(copies `0x5726` bytes + `*(uint32*)(buf + 0x0a)`)* | Yes `[58]` |
| #31 | `_SosenProgrammerV3GetModel2@4` | `0x10004460` | `@4` (1) | `void __stdcall SosenProgrammerV3GetModel2(void* outModelBuf);` | `static extern void GetModel2([Out] byte[] outModelBuf);` *(copies `0x5726` bytes)* | Yes `[12]` |
| #41 | `_SosenProgrammerV3IsModelValid@0` | `0x100044c0` | `@0` (0) | `bool __stdcall SosenProgrammerV3IsModelValid(void);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool IsModelValid();` | No |
| #54 | `_SosenProgrammerV3OpenModelFileW@4` | `0x10004370` | `@4` (1) | `int __stdcall SosenProgrammerV3OpenModelFileW(const wchar_t* filePath);` | `static extern int OpenModelFileW([MarshalAs(UnmanagedType.LPWStr)] string filePath);` *(EXE checks `0`=fail, `1`=ok (`GetModel2`), `2+`=variant; see Section 7 Unknowns)* | Yes `[11]` |
| #65 | `_SosenProgrammerV3SaveModelFile@4` | `0x10004350` | `@4` (1) | `bool __stdcall SosenProgrammerV3SaveModelFile(const char* filePath);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool SaveModelFile([MarshalAs(UnmanagedType.LPStr)] string filePath);` *(ANSI `char*` proven by `0x101337f2` + EXE `0x009d5590`)* | Yes `[10]` |
| #61 | `_SosenProgrammerV3PrepareSaveModelFileName@0` | `0x10004340` | `@0` (0) | `const char* __stdcall SosenProgrammerV3PrepareSaveModelFileName(void);` | `static extern IntPtr PrepareSaveModelFileName();` | Yes `[9]` |
| #51 | `_SosenProgrammerV3IsOutsideFileNameEnable@0` | `0x100043e0` | `@0` (0) | `bool __stdcall SosenProgrammerV3IsOutsideFileNameEnable(void);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool IsOutsideFileNameEnable();` | No |
| #33 | `_SosenProgrammerV3GetOutsideFileName@4` | `0x100043f0` | `@4` (1) | `const void* __stdcall SosenProgrammerV3GetOutsideFileName(void* reserved);` | `static extern IntPtr GetOutsideFileName(IntPtr reserved);` *(Observed `0x100043f0` ignores `[ebp+8]` and returns `*(void**)(0x104bb209)` via `0x1018b590 -> 0x10003960`; verify ANSI vs UTF-16LE in Task 7)* | No |

#### Group D — Driver & Programmer Operations, Control, Channel Parameters & Temperature / NTC / OTP Picks (22 exports)

| Ord | Exact Export Name (`_Name@N`) | VA | `@N` / Args | C Prototype (`__stdcall`) | C# P/Invoke Declaration (`EntryPoint` = Export Name) | EXE Used |
| ---: | :--- | :---: | :---: | :--- | :--- | :---: |
| #62 | `_SosenProgrammerV3ReadLedDriver@0` | `0x10003590` | `@0` (0) | `void __stdcall SosenProgrammerV3ReadLedDriver(void);` | `static extern void ReadLedDriver();` | Yes `[6]` |
| #74 | `_SosenProgrammerV3WriteLedDriver@0` | `0x100035c0` | `@0` (0) | `void __stdcall SosenProgrammerV3WriteLedDriver(void);` | `static extern void WriteLedDriver();` | Yes `[7]` |
| #63 | `_SosenProgrammerV3ReadProgrammer@0` | `0x10003530` | `@0` (0) | `void __stdcall SosenProgrammerV3ReadProgrammer(void);` | `static extern void ReadProgrammer();` | Yes `[4]` |
| #75 | `_SosenProgrammerV3WriteProgrammer@0` | `0x10003560` | `@0` (0) | `void __stdcall SosenProgrammerV3WriteProgrammer(void);` | `static extern void WriteProgrammer();` | Yes `[5]` |
| #24 | `_SosenProgrammerV3DeleteLedDriver@0` | `0x100035f0` | `@0` (0) | `void __stdcall SosenProgrammerV3DeleteLedDriver(void);` | `static extern void DeleteLedDriver();` | Yes `[8]` |
| #22 | `_SosenProgrammerV3Control@0` | `0x10003620` | `@0` (0) | `void __stdcall SosenProgrammerV3Control(void);` | `static extern void Control();` | Yes `[20]` |
| #23 | `_SosenProgrammerV3ControlCommand@4` | `0x10003630` | `@4` (1) | `void __stdcall SosenProgrammerV3ControlCommand(int commandCode);` | `static extern void ControlCommand(int commandCode);` *(EXE pushes `3` at `0x0061e8e8`; queues worker op `7`)* | Yes `[21]` |
| #27 | `_SosenProgrammerV3GetChannelParameter@8` | `0x10004d00` | `@8` (2) | `int __stdcall SosenProgrammerV3GetChannelParameter(int channel, int paramId);` | `static extern int GetChannelParameter(int channel, int paramId);` *(returns milli-scaled `int32`)* | No |
| #28 | `_SosenProgrammerV3GetChannelParameterStr@8` | `0x10009390` | `@8` (2) | `const char* __stdcall SosenProgrammerV3GetChannelParameterStr(int channel, int paramId);` | `static extern IntPtr GetChannelParameterStr(int channel, int paramId);` *(`1`=ModelName @ `0x92`, `2`=Comment @ `0x232`)* | No |
| #29 | `_SosenProgrammerV3GetChannelParameterU32@8` | `0x10006f00` | `@8` (2) | `uint32_t __stdcall SosenProgrammerV3GetChannelParameterU32(int channel, int paramId);` | `static extern uint GetChannelParameterU32(int channel, int paramId);` *(`1012`=`Dali.Ddid` @ `ch*44+0x22db`)* | No |
| #70 | `_SosenProgrammerV3SetChannelParameter@12` | `0x10006f40` | `@12` (3) | `bool __stdcall SosenProgrammerV3SetChannelParameter(int channel, int paramId, int milliValue);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool SetChannelParameter(int channel, int paramId, int milliValue);` | No |
| #52 | `_SosenProgrammerV3IsParameterValid@0` | `0x100093e0` | `@0` (0) | `bool __stdcall SosenProgrammerV3IsParameterValid(void);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool IsParameterValid();` *(reads `[model+0]`)* | No |
| #64 | `_SosenProgrammerV3ReadTemperature@0` | `0x10003650` | `@0` (0) | `void __stdcall SosenProgrammerV3ReadTemperature(void);` | `static extern void ReadTemperature();` | Yes `[17]` |
| #20 | `_SosenProgrammerV3ClearTemperature@0` | `0x10003820` | `@0` (0) | `void __stdcall SosenProgrammerV3ClearTemperature(void);` | `static extern void ClearTemperature();` | Yes `[50]` |
| #55 | `_SosenProgrammerV3PickValidNtcResistance@4` | `0x100036d0` | `@4` (1) | `bool __stdcall SosenProgrammerV3PickValidNtcResistance(double* outResistance);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool PickValidNtcResistance(out double outResistance);` | Yes `[22]` |
| #56 | `_SosenProgrammerV3PickValidNtcTemperature@4` | `0x10003680` | `@4` (1) | `bool __stdcall SosenProgrammerV3PickValidNtcTemperature(double* outTemperature);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool PickValidNtcTemperature(out double outTemperature);` | Yes `[18]` |
| #57 | `_SosenProgrammerV3PickValidOtpResistance@4` | `0x10003770` | `@4` (1) | `bool __stdcall SosenProgrammerV3PickValidOtpResistance(double* outResistance);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool PickValidOtpResistance(out double outResistance);` | Yes `[23]` |
| #58 | `_SosenProgrammerV3PickValidOtpResistanceByChannel@8` | `0x10003810` | `@8` (2) | `bool __stdcall SosenProgrammerV3PickValidOtpResistanceByChannel(int channel, double* outResistance);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool PickValidOtpResistanceByChannel(int channel, out double outResistance);` *(Observed stub: returns `false`)* | No |
| #59 | `_SosenProgrammerV3PickValidOtpTemperature@4` | `0x10003720` | `@4` (1) | `bool __stdcall SosenProgrammerV3PickValidOtpTemperature(double* outTemperature);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool PickValidOtpTemperature(out double outTemperature);` | Yes `[19]` |
| #60 | `_SosenProgrammerV3PickValidOtpTemperatureByChannel@8` | `0x100037c0` | `@8` (2) | `bool __stdcall SosenProgrammerV3PickValidOtpTemperatureByChannel(int channel, double* outTemperature);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool PickValidOtpTemperatureByChannel(int channel, out double outTemperature);` *(reads `ch*36 + 0x103f6152`, rounds via `0x1013fbc0`)* | No |
| #12 | `_SosenProgrammerNicksV3GetNick@4` | `0x10004390` | `@4` (1) | `void __stdcall SosenProgrammerNicksV3GetNick(char* outNick521);` | `static extern void NicksV3GetNick([Out] byte[] outBuffer521);` *(copies `521` bytes `[0x82*4+1]`)* | Yes `[0]` |
| #13 | `_SosenProgrammerNicksV3PickTemperature@4` | `0x100043c0` | `@4` (1) | `void* __stdcall SosenProgrammerNicksV3PickTemperature(void* outBuf149);` *(Observed `0x100b1b90` copies `0x95` [`149`] bytes from `0x103f614c` into `[ebp+8]` and zeros `0x103f614c`; NEVER pass an 8-byte `double*`!)* | `static extern IntPtr NicksV3PickTemperature([Out] byte[] outBuf149);` *(caller MUST allocate `>= 149` bytes)* | No |

#### Group E — Model Struct Version Translators (6 exports)

| Ord | Exact Export Name (`_Name@N`) | VA | `@N` / Args | C Prototype (`__stdcall`) | C# P/Invoke Declaration (`EntryPoint` = Export Name) | EXE Used |
| ---: | :--- | :---: | :---: | :--- | :--- | :---: |
| #14 | `_SosenProgrammerTransD3ToV2@8` | `0x10009490` | `@8` (2) | `bool __stdcall SosenProgrammerTransD3ToV2(const void* srcD3Buf9225, void* outV2ModelBuf22310);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool TransD3ToV2(byte[] srcD3Buf9225, [Out] byte[] outV2ModelBuf22310);` *(D3=`0x2409` B -> V2=`0x5726` B; `0x10026258` zeroes `[ebp+0xc]`, returns `al`)* | Yes `[38]` |
| #15 | `_SosenProgrammerTransD4ToV2@8` | `0x10009410` | `@8` (2) | `bool __stdcall SosenProgrammerTransD4ToV2(const void* srcD4Buf12244, void* outV2ModelBuf22310);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool TransD4ToV2(byte[] srcD4Buf12244, [Out] byte[] outV2ModelBuf22310);` *(D4=`0x2fd4` B -> V2=`0x5726` B; `0x10030878` zeroes `[ebp+0xc]`, passes `outV2Model+0xa`, returns `al`)* | Yes `[34]` |
| #16 | `_SosenProgrammerTransV11ToV2@8` | `0x10009450` | `@8` (2) | `bool __stdcall SosenProgrammerTransV11ToV2(const void* srcV11Buf38972, void* outV2ModelBuf22310);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool TransV11ToV2(byte[] srcV11Buf38972, [Out] byte[] outV2ModelBuf22310);` *(V11=`0x983c` B -> V2=`0x5726` B; `0x10073c20` populates `[ebp+0xc]` from `src=this+0x8` -> `out=this+0x1a42b`, pre-zero `outV2`)* | Yes `[36]` |
| #17 | `_SosenProgrammerTransV2ToD3@8` | `0x10009470` | `@8` (2) | `bool __stdcall SosenProgrammerTransV2ToD3(const void* srcV2ModelBuf22310, void* outD3Buf9225);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool TransV2ToD3(byte[] srcV2ModelBuf22310, [Out] byte[] outD3Buf9225);` *(V2=`0x5726` B -> D3=`0x2409` B; `0x100263f8` zeroes `[ebp+0xc]`, returns `al`)* | Yes `[37]` |
| #18 | `_SosenProgrammerTransV2ToD4@8` | `0x100093f0` | `@8` (2) | `bool __stdcall SosenProgrammerTransV2ToD4(const void* srcV2ModelBuf22310, void* outD4Buf12244);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool TransV2ToD4(byte[] srcV2ModelBuf22310, [Out] byte[] outD4Buf12244);` *(V2=`0x5726` B -> D4=`0x2fd4` B; `0x10030a18` zeroes `[ebp+0xc]`, returns `al`)* | Yes `[33]` |
| #19 | `_SosenProgrammerTransV2ToV11@8` | `0x10009430` | `@8` (2) | `bool __stdcall SosenProgrammerTransV2ToV11(const void* srcV2ModelBuf22310, void* outV11Buf38972);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool TransV2ToV11(byte[] srcV2ModelBuf22310, [Out] byte[] outV11Buf38972);` *(V2=`0x5726` B -> V11=`0x983c` B; `0x10073e40` zeroes `0x983c` B at `[ebp+0xc]`, returns `al`)* | Yes `[35]` |

#### Group F — OTP Lockdown Password Status / Management (9 exports — Security Bypass Out of Scope; Inventory Only)

| Ord | Exact Export Name (`_Name@N`) | VA | `@N` / Args | C Prototype (`__stdcall`) | C# P/Invoke Declaration (`EntryPoint` = Export Name) | EXE Used |
| ---: | :--- | :---: | :---: | :--- | :--- | :---: |
| #42 | `_SosenProgrammerV3IsOtpLockdownPasswordCommandline@0` | `0x10003830` | `@0` (0) | `bool __stdcall SosenProgrammerV3IsOtpLockdownPasswordCommandline(void);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool IsOtpLockdownPasswordCommandline();` | Yes `[14]` |
| #43 | `_SosenProgrammerV3IsOtpLockdownPasswordConfirm@4` | `0x100038f0` | `@4` (1) | `bool __stdcall SosenProgrammerV3IsOtpLockdownPasswordConfirm(const char* pwd);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool IsOtpLockdownPasswordConfirm([MarshalAs(UnmanagedType.LPStr)] string pwd);` | Yes `[25]` |
| #44 | `_SosenProgrammerV3IsOtpLockdownPasswordCreate@4` | `0x10003890` | `@4` (1) | `bool __stdcall SosenProgrammerV3IsOtpLockdownPasswordCreate(const char* pwd);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool IsOtpLockdownPasswordCreate([MarshalAs(UnmanagedType.LPStr)] string pwd);` | Yes `[15]` |
| #45 | `_SosenProgrammerV3IsOtpLockdownPasswordDelete@4` | `0x100038b0` | `@4` (1) | `bool __stdcall SosenProgrammerV3IsOtpLockdownPasswordDelete(const char* pwd);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool IsOtpLockdownPasswordDelete([MarshalAs(UnmanagedType.LPStr)] string pwd);` | Yes `[16]` |
| #46 | `_SosenProgrammerV3IsOtpLockdownPasswordIsConfirmed@0` | `0x10003910` | `@0` (0) | `bool __stdcall SosenProgrammerV3IsOtpLockdownPasswordIsConfirmed(void);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool IsOtpLockdownPasswordIsConfirmed();` | No |
| #47 | `_SosenProgrammerV3IsOtpLockdownPasswordIsLockdownFunctionShow@0` | `0x10003870` | `@0` (0) | `bool __stdcall SosenProgrammerV3IsOtpLockdownPasswordIsLockdownFunctionShow(void);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool IsOtpLockdownPasswordIsLockdownFunctionShow();` | Yes `[24]` |
| #48 | `_SosenProgrammerV3IsOtpLockdownPasswordIsPwdEmpty@0` | `0x10003860` | `@0` (0) | `bool __stdcall SosenProgrammerV3IsOtpLockdownPasswordIsPwdEmpty(void);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool IsOtpLockdownPasswordIsPwdEmpty();` | Yes `[26]` |
| #49 | `_SosenProgrammerV3IsOtpLockdownPasswordIsSystemCreated@0` | `0x10003880` | `@0` (0) | `bool __stdcall SosenProgrammerV3IsOtpLockdownPasswordIsSystemCreated(void);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool IsOtpLockdownPasswordIsSystemCreated();` | No |
| #50 | `_SosenProgrammerV3IsOtpLockdownPasswordLogin@4` | `0x100038d0` | `@4` (1) | `bool __stdcall SosenProgrammerV3IsOtpLockdownPasswordLogin(const char* pwd);` | `[return: MarshalAs(UnmanagedType.I1)] static extern bool IsOtpLockdownPasswordLogin([MarshalAs(UnmanagedType.LPStr)] string pwd);` | No |

### 2.3 Observed Operational Call Sequence (`SosenProgrammerV2.exe` `0x007c0671..0x007c085f`)

1. `SosenProgrammerV3SdkVersion()` -> inspect version string.
2. `SosenProgrammerV3InitW(dbaseDir, configDir, libraryDir)` -> loads encrypted `DBase` databases, INI configs, `feusb.dll`, `CoreId*.dll`, and mapping tables.
3. `SosenProgrammerV3SetAdmin(adminLevel)` (`0x00a10189`; pass signed `int` tier e.g. `8888`/`9999`/`99999` or `0` standard, NOT `bool`).
4. `SosenProgrammerV3SetCallback1(pCallback1)` & `SosenProgrammerCapture3SetCaptureCallback(pCaptureCb)` (retain GCHandle / static delegate reference for process lifetime!).
5. `SosenProgrammerV3EnumPorts()` -> `GetPortsCount()` -> loop `GetPortName(i)` -> `SelectPort(idx)` (returns `PortClass`: `1` COM, `2` FEIG NFC, `3` USB HID).
6. For serial COM (`1`): configure `SetPortTypeIndex(...)` & `SetCommSpeedIndex(...)`.
7. Load a driver model either from catalog (`GuidsV3Size()` / `GuidsV3Get*` -> `GuidsV3GetTbId(idx, out v0, out v1, out v2, out v3)` -> `GuidsV3GetModelByTbId(v0, v1, v2, v3, buf22318)` -> `SetModel(buf22318[4..0x572a])`), from disk (`OpenModelFileW(path)` -> `GetModel2(buf22310)`), or from hardware (`Connect()` -> `ReadLedDriver()` / `ReadProgrammer()` -> wait for `Callback1` event).
8. Edit/inspect fields via `SetChannelParameter(ch, id, value * 1000)` / `GetChannelParameter(ch, id)` / `GetChannelParameterU32` / `GetChannelParameterStr`, OR mutate raw `0x5726`-byte `Model` buffer + `SetModel(buf)`.
9. Execute `WriteLedDriver()`, `WriteProgrammer()`, `DeleteLedDriver()`, `ControlCommand(cmd)`, `ReadTemperature()`, `SaveModelFile(path)`, and `Disconnect()`.

---

## 3. Parameter Keys/IDs, Fixed-Point Scaling & Group Catalog

### 3.1 Dispatchers, Channel Bounds & Fixed-Point Encoding

- **`GetChannelParameter(int channel, int paramId)` (`0x10004d00`) & `SetChannelParameter(int channel, int paramId, int value)` (`0x10006f40`):**
  - Both enforce `0 <= channel < 4` via `0x10004580` (`cmp eax, 4`).
  - **Scaling convention (Observed):**
    - `0x100044e0` (used on almost every GET case): reads IEEE-754 `double` (or `uint`/`bool`/`byte` promoted via `cvtsi2sd`), multiplies by **`1000.0`**, rounds half-away/to-nearest (`call 0x1013fb80`), and returns signed **`int32`** in `EAX` (i.e. `actualValue = rawInt / 1000.0`).
    - `0x10004510` (used on double SET cases): converts `int32 value` -> `double`, divides by **`1000.0`** (`actualDouble = passedInt / 1000.0`).
    - `0x10004540` (used on `uint32` SET cases such as `paramId=3` Channels, `535..536`, `715`, `728`): divides `passedInt / 1000.0` then rounds via `0x1013fba0` to **`uint32`**. Thus `Channels = 1` MUST be passed as `1000`, boolean `true` as `1000` (check `0x1013ee90`), and `1.500 A` as `1500`!
    - DALI byte/`u16` fields (`1001..1011`): SET converts via `0x10004510` (`/ 1000.0`) -> `0x1013fc90` (`uint16` clamp); `824..825` SET masks bits `0x0C00` (`or eax, 0xc00`); `826` reads/writes bit `0x80` at `+0x3a2b` if protocol `0xd4` (`212`) else byte at `+0x3a4c` (ch stride `42`).
- **`GetChannelParameterU32(int channel, int paramId)` (`0x10006f00`):** Handles `paramId = 1012` -> returns unscaled `uint32` (`Dali.Ddid` at `model + ch*44 + 0x22db`). Returns `0` for any other `paramId`.
- **`GetChannelParameterStr(int channel, int paramId)` (`0x10009390`):** Ignores `channel`; returns ANSI `const char*`: `1` -> `model + 0x92` (`MdlName`), `2` -> `model + 0x232` (model comment/description), else empty string buffer at `0x103c7d40`.
- **Protocol ID checks observed in `0x1016e4b0..0x1016e5f5` (`[model + 0x0a]`):** Checks `10`, `0xd3` (`211`), `0xd4` (`212`), `0x4e21` (`20001`), `0x4e22` (`20002`), `0x4e24` (`20004`), `0x4e28` (`20008`).

### 3.2 Complete Parameter Group Catalog (`195` Observed Parameter IDs)

| ID Range | Native Group & Struct Stride | Exact ID -> Struct Offset + Type / Field Clue (`DbN1Inout` / `BuffD8Write`) | `Language\1.en_US.dll` UI Terminology & Units |
| :--- | :--- | :--- | :--- |
| **`1..2`** | **Model Strings** (`GetChannelParameterStr`) | `1`: `0x92` (`char[128]`, Model Name; `"SS-"` stripped in `0x10105892`); `2`: `0x232` (`char[128]`, Description/Subtitle) | Model Name, Model Description |
| **`3..21`** | **Output V/I/P & Channels** (`ch*210`, base `0x63f`) | `3`: `0x637` (`Channels`, `u32` SET / `f64` GET, `*1000`); `4`: `0xccf` (`SubchannelsTotalPowerMax`); `5`: `0x63f` (`RatedPower`); `6`: `0x64f` (`PowerMax`); `7`: `0x657` (`PowerMin`); `8`: `0x65f` (`VoltageMax`); `9`: `0x667` (`Voltage` / `CurrentMin` clue); `10`: `0x66f` (`VoltageMin`); `11`: `0x68f` (`EnableEditVoltageSetting`); `12`: `0x697` (`VoltageSetting`); `13`: `0x677` (`CurrentMax`); `14`: `0x67f` (channel limit `f64`); `15`: `0x687` (`CurrentMin`); `16`: `0x6a9` (`CurrentSetting`); `17`: `0x709` (`f64`, channel `210` stride — *Unknown label*); `18`: `0xcd7`; `19`: `0xcdf` (`SubchannelsTotalPowerMax` block); `20`: `0xcff` (`Subchannels` block); `21`: `0x3d4c` (**Read-only** `GET` only, clamped against `CurrentSetting` at `0x1006d0b0`) | `Voltage(V)`, `Current(A)`, `Output Rated Power(W)`, `Set Working Current(A)`, `Set Working Voltage(V)`, `Total Output Power Limit` |
| **`101..114`** | **Dimming (3-in-1 / 0-10V / PWM / Digital)** (`ch*120`, base `0xf83`) | `101`: `0xf8b` (`Enable`); `102`: `0xf83` (`EnableDigitalDimming`); `103..106`: `0xf93..0xfab` (*mode/flag `f64` slots*); `107`: `0xfb3` (`ConstCurrentOutput`); `108`: `0xfbb` (`VoltageResistanceMode`); `109`: `0xfc3` (`StartLevel`); `110`: `0xfcb` (`EndLevel`); `111`: `0xfd3` (`StartVoltage`); `112`: `0xfdb` (`EndVoltage`); `113`: `0xfe3` (`VolCoefficientK`); `114`: `0xfeb` (`f64` dimming calibration/mode slot) | `3-in-1 Dimming`, `0-10V dimming`, `Resistance dimming`, `Dimming Voltage(V)`, `Dimming Level(%)`, `Use PWM Dimming Only`, `Digital dimming` |
| **`201..241`** | **Timer Dimming (8-Stage + DT8 CCT)** (`ch*328`, base `0x19e7`) | `201`: `0x19e7` (`Enable`); `202`: `0x19ef` (`ModeIndex`); `203`: `0x19f7` (`ExmodeIndex`); `204`: `0x19ff` (`MidnightMinutesOffset`); `205`: `0x1a07` (`StartFadeTimeSeconds`); `206`: `0x1a0f` (`MiddleFadeTimeSeconds`); `207`: `0x1a17` (`EndFadeTimeSeconds`); `208`: `0x1a1f` (`SegmentCount`); **`209..216`**: `+0x40 + i*8` (`aLevel[0..7]`); **`217..224`**: `+0x80 + i*8` (`aKeepHours[0..7]`); **`225..232`**: `+0xc0 + i*8` (*stage fade/reserved array*); **`233..240`**: `+0x100 + i*8` (`aColorTemperature[0..7]`); `241`: `0x1b27` (`D8Write` timer flag/field) | `Timer Dimming`, `Tradition Timer Dimming`, `Adaptive Midnight Timer`, `Adaptive Percentage Timer`, `Stage %d dimming level(%)`, `Timer Dimming Default Fade Time(s)`, `Correlated Color Temperature (CCT)` |
| **`301..304`** | **SSA (Soft-Start)** (`0x1f10..0x1f28`) | `301`: `0x1f10` (`Enable`); `302`: `0x1f18` (*mode/flag `f64`*); `303`: `0x1f20` (`FadeTimeSeconds`); `304`: `0x1f28` (`ReenterAfterDimoff`) | `SSA Work Mode`, `Re-enter SSA After Dimming Off` |
| **`401..407`** | **ELA (End-of-Life Alarm)** (`ch*56`, base `0x18fe`) | `401`: `0x18fe` (`Enable`); `402`: `0x1906` (*flag/threshold `f64`*); `403`: `0x190e` (`LifeMaxTimeKh`); `404`: `0x1916` (`BlinkTimesIndex`); `405`: `0x191e` (`BlinkLowLevelIndex`); `406`: `0x1926` (`BlinkLevelHihIncrement`); `407`: `0x192e` (`ShutdownAfterElaAlarmIndex`) | `ELA Work Mode`, `ELA Life Alarm(kH)`, `ELA Blink Low Level(%)`, `ELA Flicker High Value(%)`, `Shut Down the Output When the ELA Is Triggered` |
| **`501..536`** | **CLO (Constant Lumen Output)** (`ch*280`, base `0x1495`) | `501`: `0x1495` (`Enable`); `502`: `0x149d` (*mode `f64`*); **`503..518`**: `+0x10 + i*8` (`aTime` / `CloKhours[0..15]`); **`519..534`**: `+0x90 + i*8` (`aLevel` / `CloLevel[0..15]`); `535`: `0x15a5` (`u32MileageScaleIndex`, `u32` SET); `536`: `0x15a9` (`u32` SET, adjacent runtime/scale index) | `CLO Work Mode`, `Elapsed time scale` (`240x` / `360x` / `720x speed`), `Driver cumulative run time(kH)` |
| **`701..728`** | **Thermal Protection (`NTC` / `OTP`)** (`ch*216`, base `0x2a39`) | `701`: `0x2a39` (`Enable`); `702`: `0x2a41` (`ValueModeIndex`); `703`: `0x2a49` (`LogicIndex`); `704`: `0x2a51` (`RestoreIndex`); `705`: `0x2a59` (`SensorIndex`); `706`: `0x2a61` (*slot*); `707..710`: `0x2a69..0x2a81` (`FadeStartUi`, `FadeMidUi`, `FadeEndUi`, `ShutdownUi`); `711`: `0x2a89` (`FadeEndRestore`); `712..713`: `0x2a91..0x2a99` (`FadeMidLevel`, `FadeEndLevel`); `714`: `0x2aa1` (`EnableFadeEndRestore`); `715`: `0x2aa9` (`CalibrationCount`, `u32` SET); `716..717`: `0x2aad..0x2ab5` (`Calibration`, `Calibration1`); `718..720`: `0x2abd..0x2acd` (`Resistance`, `Coefficient`, `SensorResistanceIndex`); `721`: `0x2ad5` (*slot*); `722..723`: `0x2add..0x2ae5` (`TemperatureMax`, `TemperatureMin`); `724..725`: `0x2aed..0x2af5` (*slots*); `726..727`: `0x2afd..0x2b05` (`FadeEndLevelMax`, `FadeEndLevelMin`); `728`: `0x2b0d` (`ShowUiSensorIndex`, `u32` SET) | `NTC Protection`, `OTP Protection`, `Temperature Recovery`, `Read Temperature(℃)`, `NTC/OTP sensor calibration`, `Auto-recovery after NTC/OTP protection` |
| **`801..826`** | **DALI Extended / DT8 / Bank Config** (`0x3af7..0x3ba7`, `ch*42+0x3a27..0x3a4c`) | `801..823`: `0x3af7..0x3ba7` (23 consecutive `f64` fields in DALI Bank / `Bnk` protocol copy block `0x100279dd..0x10027a2c`, exact per-slot names *Unknown*); `824..825`: `ch*42 + 0x3a27/0x3a28` (`u16`, SET masks `0x0c00`, `D8Write` DALI scene/group/DT8 bits); `826`: `ch*42 + 0x3a2b` bit 7 (`[model+0xa]==0xd4`) else `+0x3a4c` (`u8`/`bool`) | `DALI Bank`, `DALI Memory Bank 1`, `DALI Application Parameters`, `Correlated Color Temperature (CCT)` |
| **`901..906`** | **DALI/Aux Fade & Runtime Levels** (`0x3bb0..0x3bc8`, `0x4696..0x469e`) | `901..904`: `0x3bb0..0x3bc8` (`D8Write` config `f64` fields; `0x3bc8` scaled `*1000.0` at `0x1003df9a`); `905..906`: `0x4696`, `0x469e` (**Read-only** `GET` only; `0x4696` scaled `*60.0` before `D4` send at `0x1003df67`) | *Exact field labels Unknown; test against live `.ssl` fixtures in Task 7* |
| **`1001..1012`** | **Core DALI (`DaParameter`)** (`ch*44`, base `0x22d3`) | `1001`: `0x22ef` (`StartupModeLevel`, `u16`); `1002`: `0x22f3` (`FailureLevel`, `u16`); `1003`: `0x22eb` (`MaximumLevel`, `u16`); `1004`: `0x22e3` (`MinimumLevelOnBelowMinimum`, `u16`); `1005`: `0x22df` (`MinimumLevelIncreasing`, `u16`); `1006`: `0x22e1` (`MinimumLevelDecreasing`, `u16`); `1007`: `0x22d7` (`OutputResponseTimeLevel`, `u16`); `1008`: `0x22e5` (`AddressMode`, `u16`); `1009`: `0x22d3` (`Address`, `u16`); `1010`: `0x22e7` (`DimCurveIndex`, `u16`); `1011`: `0x22d9` (`Dmid`, **Read-only** `GET` only); **`1012`**: `0x22db` (`Ddid`, **`GetChannelParameterU32`**) | `DALI Parameters`, `DALI Dimming`, `Power On Level`, `SystemFailureLevel`, `Linear/Logarithmic dimming`, `Address`, `Integrated Bus Power Supply`, `DALI PUSH` |

*(Additional fields accessible only via `0x5726`-byte `GetModel`/`SetModel` or DB JSON rather than `GetChannelParameter` include **Model/Version/Device Info** [Section 3.3], **ACI/AC Input Derating** [`StartDeratingLevel`, `StartDeratingVoltage`, `OverVoltageProtection`, `0x1164..0x122c`], **PowerTransfer** [`LimitPower`, `LimitMaxCurrent`, `aTickPowerChannel0..2`, `0xd08..0xd70`], **LUX** [`OffLevel`, `OnLevel`, `WaitTimeSeconds`, `0x1f91..0x1fc9`], **Switch**, **DMX** [`DmxAddress`, `0xdbc`], and **Metering/Telemetry** [`LightSourceCurrent`, `LightSourceVoltage`, `ActivePower`, `TimerAverageOnHours`].)*

### 3.3 Model Identity, Firmware/Driver Versions & Device Info Mapping

Vendor UI strings (`Language\1.en_US.dll` lines 475–478, 884–890, 1219–1220, 1247–1266) and static inspection across `Programmer3.dll` + `SosenProgrammerV2.exe` split Version / Device Info across four sources:

1. **Active `Model` Header & Footer (`0x5726` bytes; Observed via `0x10030b70`, `0x10074030`, `0x10004410`, `0x10009390`):**
   - `+0x000`: `byte IsValid` (`IsParameterValid@0`); `+0x009`: `byte` model subclass; `+0x00a`: `uint32 ProtocolId` (`10`, `0xd3`, `0xd4`, `0x4e21..0x4e28`, returned as `*outTbId` by `GetModel@8`).
   - `+0x012`: `char[128]` `MdlCore` (core ID resolved against `CoreIdHardware*.dll` / `CoreIdSeries*.dll` / `CoreIdSuffix*.dll`); `+0x092`: `char[128]` `MdlName` (`paramId 1`); `+0x11a`: `char[128]` copied from D4 `+0x12a` / V11 `+0x777`; `+0x19e`: `char[128]` series/version text (`MdlVersionNamed` clue, copied from D4 `+0x1aa` / V11 `+0x7fe`); `+0x232`: `char[128]` `MdlDescribe` (`paramId 2`); `+0x42f`: `byte DaliEnable`.
   - Catalog pre-load version metadata is exposed before calling `SetModel` via `GuidsV3GetVersion@4` (ANSI `MdlVersion`), `GuidsV3GetMdlName@4`, `GuidsV3GetPowerNamed@4`, `GuidsV3GetMdlDescribe@4`, and DB columns `TabVer`, `MdlUid`, `MdlVersion`, `MdlVersionNamed`, `ParamProgrammerVersion`, `MdlProductZoneEnable` / `MdlProductZoneWorkMode` / `MdlProductZone`.
2. **Runtime Device / Firmware Version Buffer (`_SosenProgrammerNicksV3GetNick@4`, `521` bytes from `0x103cae18 + 4`):**
   - `buf[0]` (`this+0x04`): master validity flag, followed by **`4 × 130`-byte slots** (`0x82` B = `1`-byte valid flag + `char[129]` ANSI):
     - **Slot 0 (`+0x001`..`+0x082`, `0x100afe70`):** Active driver nick (`MdlName`, plus `"::" + Dmid + "::" + Ddid` when `[Model+0x42f]` DALI is enabled).
     - **Slot 1 (`+0x083`..`+0x104`, `0x100b0200`):** Secondary 128-char status/device field.
     - **Slot 2 (`+0x105`..`+0x186`, `0x100b0250` / `0x100afa30`):** Written by `Mp11AxParser::ParseEditorVersionResponse()` (`0x1005673b`, formatting `"V%02X.%02X.%02X.%02X"`) and `0x100604fc` (`"%02X%02X%02X.%02X"` on packet `0x81`/`0xc00e`).
     - **Slot 3 (`+0x187`..`+0x208`, `0x100b0280`):** Written at `0x100568a1` (`"V%02X.%02X.%02X.%02X"`) and `0x1006146d`.
   - *(Exact runtime assignment of `Programmer Version:`, `LED Driver Version:`, hardware vs firmware version strings, and serial/UID across Slots `0..3` during `ReadProgrammer` / `ReadLedDriver` is **Unknown** at rest; see Section 7 Unknown 7.)*
3. **DALI Core IDs, D4i Memory Bank 1 & Product ID:**
   - **DALI IDs (`GetChannelParameter*`):** `paramId 1011` (`Dmid`, `u16` @ `ch*44+0x22d9`, Read-only), `paramId 1012` (`Ddid`, `u32` @ `ch*44+0x22db` via `GetChannelParameterU32`).
   - **D4i / Bank 1 & Luminaire Product Identification (`DaliBank1` JSON & `EXE` `0x006e1080..0x006e1245`):** `GtinStr` / `GTIN`, `firmware_major_ver` / `firmware_minor_ver`, `hardware_major_ver` / `hardware_minor_ver`, `luminaire_id_number` (`id_number`), `luminaire_identification` / `luminaire_name` / `luminaire_description` / `luminaire_color` / `Product ID` (`Enable Product Identificatioin`, year/week of manufacture), `num_of_101_ver`, `num_of_102_ver`, `num_of_103_ver`.
4. **NFC UID, Runtime Counters & SDK Version:**
   - **NFC UID:** Managed internally during FEIG `FEUSB_Transceive` & driver read/write (`BuildFunc4p7UidGtin24Bytes()`, `LOG_NFC`, `"Read device UID..."` / `"Failed to recognize NFC UID"` @ `0x00bf3f90`); exposure via `NicksV3GetNick` / `Callback1` is deferred to Task 7 (`Unknown 7`).
   - **Device Metering/Run Hours (`Model.Running`):** `RunningLampRunningKhours`, `RunningTimerAverageOnHours` (plus read-only `paramId 905..906` @ `0x4696..0x469e` & UI labels `"Driver cumulative run time(kH)"` / `"Total Power Output(kWh)"`).
   - **Host Software Version:** `SosenProgrammerV3SdkVersion@0` (`const char*`), `Config\Version.ini` (`Main=02`, `Version=02.261104`).

---

## 4. Port Types (`COM` vs `FEIG NFC` vs `USB HID` vs `DALI`) & Initialization Flow

### 4.1 `SosenProgrammerV3InitW` Directory Layout & Critical Staging Mismatch

When `SosenProgrammerV2.exe` (`0x007c0677..0x007c07e4`) calls `_SosenProgrammerV3InitW@12`, it passes three trailing-backslash directory paths:
1. **`dbaseDir` (`ebp+0x8`):** `<Root>\DllExport\DBase\`
2. **`configDir` (`ebp+0xc`):** `<Root>\Config\`
3. **`libraryDir` (`ebp+0x10`):** `<Root>\Library\`

Inside `InitA` (`0x10003260`) and its helpers (`0x1018cf00..0x1018d860`, `0x101356c0`):
- **FEIG NFC DLL (`0x101356c0`):** Loads `<libraryDir>\feusb.dll` dynamically (`FEUSB_Scan`, `FEUSB_ScanAndOpen`, `FEUSB_ClearScanList`, `FEUSB_OpenDevice`, `FEUSB_CloseDevice`, `FEUSB_SetDevicePara`, `FEUSB_Transceive`, `FEUSB_Transmit`, `FEUSB_GetErrorText`, `FEUSB_GetScanListPara`, `FEUSB_GetScanListSize`, `FEUSB_Receive`).
- **CRITICAL Config Filename Mismatch (Observed):** Embedded UTF-16 string `0x10305638` shows `Programmer3.dll` (`0x1000d910..0x1000d974`) reads **`<configDir>\CfgFeig.ini`** (`[Config] RfDefault=...`), whereas the vendor distribution ships **`Config\Ffeig.ini`** (`[Config] RfDefault=Off`, `DisableRfOff=0`, `DisableRfOn=0`)! When Task 7 stages `Config\`, copying `Ffeig.ini` to `CfgFeig.ini` as well (only in the staged output folder, never modifying the vendor source) avoids missing-INI fallback.
- **Mapping & Serial INI Paths (Observed, `0x10376928..0x103769f0`, `0x10314e9c`):** `Programmer3.dll` references relative subpaths `Library\CfgSerial.dll`, `Config\Config.ini`, `DllExport\TrMappings\`, `DllExport\NtcMappingsProto2\`, `DllExport\OtpMappingsProto2\`, and `DllExport\OtpMappings\`. Therefore, Task 7's `stage-sosen-vendor.ps1` and `Adapter.Sosen` working directory MUST preserve both the `<Root>\Config\`, `<Root>\Library\`, `<Root>\DllExport\*` layout (and `InitW` directory arguments) so relative opens resolve identically to `SosenProgrammerV2.exe`.

### 4.2 Shipped Configuration Contents (`Config.ini`, `CfgSerial.dll`, `CommReadDrv.dll`, `CommWriteDrv.dll`)

- **`Config\Config.ini`:** `Key=STDV2`, `LangFileName=1.en_US.dll`, `ComListOnlyShowUsbSerialPorts_Open=0` (when `1`, `0x100b120f` filters COM ports to `"USB Serial Port"` descriptions!), `BlockForceWriteToNFC_Open=0`, `EditDriverBaudrate=40960`, `AutoWrite_ReadDrvTimeout=5000`, `AutoWrite_WriteDrvTimeout=6000`, `ComD4DefTimeoutMaxValue=7000`, `ComD4DefTimeoutMinValue=4000`, `CompositeFull=1`, `DmxBreakBaudrate=19200`, `DBaseCount=11` (`DBase1=DBase_N1.db` .. `DBase11=DBase_V12D3.db`).
- **`Library\CfgSerial.dll` (INI `[Serial]`):** `Com=0`, `Baudrate=38400`, `DataBit=8`, `StopBit=1`, `Parity=0`, `WriteTotalTimeOut=1000`, `ReadTotalTimeOut=1000`, `ReadIntervalTimeOut=2000`.
- **`Library\CommReadDrv.dll` / `CommWriteDrv.dll` (INI):** Retry counts (`Default=2`) and per-command timeouts (`4000–6000 ms`, e.g., `0x60=4000`, `0x66=6000`, `0x6A=5000/6000`, `0xFF=4000`, `0xC0=1000`) under `[CommSSPC_V10_*]`, `[CommSSMA_V10_*]`, `[CommSSPC_V11_*]`, `[CommSSMA_V11_*]`.

### 4.3 Unified Port Enumeration (`EnumPorts@0`) vs `PortClass` vs `PortTypeIndex`

`EnumPorts()` (`0x100b0f90`) scans three independent hardware providers and merges them into a unified port array capped at **`20` (`< 20`) entries** (`1726` = `0x6be` bytes per entry; `GetPortName(i)` returns `wchar_t*` at `entry + 8`, `SelectPort(i)` / `GetSelectPortClass()` returns `[entry + 0]`):

| `PortClass` (`GetSelectPortClass`) | Provider Routine | Transport / Hardware | Core `TransportKind` Mapping | Notes & Evidence |
| :---: | :--- | :--- | :--- | :--- |
| **`1`** | `0x100b1110` -> `0x100b0930` (`[+0]=1`) | **Serial COM** (`COM%d`, Windows `CreateFile`, `ComStrmHandleV1` / `ComStrmHandler` / `DmxStrmHandler`, max 48 scanned) | `TransportKind.SerialCom` *(or `DaliBus` when DALI/D4/D4i programmer attached over COM)* | Checks `ComListOnlyShowUsbSerialPorts_Open` vs `"USB Serial Port"`; EXE (`0x00a166fd`) enables baud/parity/stopbit controls only when `SelectPort == 1`. |
| **`2`** | `0x100b1430` -> `0x100b0c10` (`[+0]=2`) | **FEIG USB NFC** (`feusb.dll`, calls `FEUSB_Scan(15, 0)`) | `TransportKind.FeigNfc` | ISO/IEC 15693 RF reader; EXE (`0x00415f6c`, `0x00418444`) explicitly checks `GetSelectPortClass() == 2` for NFC UID/block workflows. |
| **`3`** | `0x100b17e0` -> `0x1028e7c0` -> `0x1028ee3d` (`[+0]=3`) | **USB HID / Direct USB (`libusb`)** (`HID: %s`, `libusb_bulk_transfer`, VID `0x5359`, PID `0x0051` [`81`]) | `TransportKind.DaliBus` / `SerialCom` *(direct USB programmer)* | `0x1028e908` compares VID `0x5359`, PID `0x0051`; hosts `ConnHid`, `ControlHid`, `HidStrmHandler` (StatusId 1..6 errors). |

- **`SetPortTypeIndex` (`0x103c92f0`) & `SetCommSpeedIndex` (`0x103c92f4`):** Neither controls `EnumPorts()`. Inside protocol packet builders (`0x1001d770`, `0x1003c6c5`), they pack into the low/high nibbles of byte `0x269`: `(PortTypeIndex & 0xF) | ((CommSpeedIndex & 0xF) << 4)`. **Inferred** from EXE port settings dialog (`0x00a160a7` `"Port Type"`, `0x00a160ed` `"Speed"`) and `DmxBreakBaudrate`: these select programmer output interface/bus timing mode rather than host transport selection (exact enum values deferred to Task 7).
- **DALI Support Path:** DALI drivers are handled via DALI/D4/DT8/D4i programmer contexts over COM/USB-HID (`ConnComPool::RebuildCtx` D4/V11/GS, `DaliEnable`, `BuffD8WriteModelRequestImpl::BuildFunc4p20DaliConfigration`, `BuffV2WriteModelRequest::BuildSetModelDT8/D4`).

---

## 5. Callback Signatures (`Callback1` & `CaptureCallback`), Events, Errors & Capture Buffer

### 5.1 `Callback1` (`_SosenProgrammerV3SetCallback1@4`)

- **Proven Calling Convention: `__cdecl` (NOT `__stdcall`!)**
  - In `Programmer3.dll` (`0x1000d8b0..0x1000d8dc`): pushes `ebp+0x10`, `ebp+0xc`, `ebp+0x8`, calls `[0x103c921c]`, and immediately executes **`0x1000d8d6: add esp, 12`**.
  - In `SosenProgrammerV2.exe` (`0x008f7450..0x008f746a`): forwards `[ebp+0x10]`, `[ebp+0xc]`, `[ebp+0x8]` and returns with bare `ret`.
  - **C# Delegate Definition (Mandatory `Cdecl`):**
    ```csharp
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void SosenCallback1Delegate(uint eventOrCmd, uint param1, uint param2);
    ```
- **Observed Dispatch Patterns (`0x1000d8b0` xrefs, 58 callers + `0x100a09c0..0x100a0cf0` event table + EXE `0x0040f620`):**
  1. **Live runtime `Callback1` event codes** *(proven by `Programmer3.dll` `0x100a09c0..0x100a0cf0` & `SosenProgrammerV2.exe` `BottomDlg::OnMsgNoticeMessage` @ `0x0040f620`)*: `Programmer3.dll` does NOT emit `8004..8027` at runtime; instead it emits:
     - **Lifecycle & Errors (`1..4`, `1700`):** `1` (op started), `2` (`Prepare`/`PortOpenFailed`), `3` (`UnrecognizedPortType`), `4` (`CommError` with `param1 = 90014..90021`), `1700` (`DeviceBusy`).
     - **Connect / Disconnect:** `100` (`ConnectStarted`), **`101`** (`ConnectSucceed` COM/HID/DMX), `102`/`104` (`NfcReaderConnectSucceed`), `103` (`NfcReaderConnectFailed`), `105` (`ConnectLedDriverFailed`), **`106`** (`ConnectFailed`), `107` (`Disconnected`), **`201`** (`PortOpenFailed`).
     - **Programmer R/W:** **`300`** (`WriteProgrammerSucceed`), `301` (`WriteProgrammerFailed`), **`302`** (`ReadProgrammerSucceed`), `303` (`ReadProgrammerFailed`).
     - **Driver R/W:** **`400`** (`WriteLedDriverSucceed`), `401..404` (`WriteLedDriverFailed`), `500`/`501` (write progress step/total), **`600`** (`ReadLedDriverSucceed`), `601`/`602`/`603..608` (`ReadLedDriverFailed`).
     - **Delete / Control / Temperature:** `700`/`701`, `900`/`901`, `1000`/`1001`.
  2. **CRC-16/CCITT-FALSE Frame Framing (Observed from live `SosenProgrammerV2` Wireshark captures & `Programmer3.dll`):**
     - `FE`/`FF` command & response frames use **CRC-16/CCITT-FALSE** (`poly=0x1021`, `init=0xFFFF`) appended **Little-Endian** (`FE 01 FF 00` -> `18 8D`, `FE 00 60 00` -> `FD B2`, `FF 00 60 60 ... D1 24 ... DE 48`, `FE 02 6A 00 56 33`, `FF 82 6A 01 00 68 14`).
     - `A5`/`5A` driver-ID/lock frames use CRC-16/CCITT-FALSE appended **Big-Endian** (`A5 02 FF 00` -> `BF 6C`, `5A C2 C0 00` -> `C7 93`).
  3. Worker queue event forwarder (`0x100a0cf0` -> `0x100a0d1c`): dispatches `[msg+0xc]` (`eventCode`), `[msg+0x10]` (`param1`, e.g., `SsCommError_*`), and `[msg+0x14]` (`param2`).

### 5.2 `CaptureCallback` (`_SosenProgrammerCapture3SetCaptureCallback@4`)

- **Proven Calling Convention: `__cdecl` (NOT `__stdcall`!)**
  - In `Programmer3.dll` (`0x100a0830..0x100a08d6`): constructs a **`0x411`-byte (`1,041`-byte)** packed struct at `this + 0xc`, pushes its address (`push edx`), calls `[this+4]` (`[0x103c9e34]`), and executes **`0x100a08d0: add esp, 4`**.
  - In `SosenProgrammerV2.exe` (`0x008f7430..0x008f7442`): reads `[ebp+0x8]`, passes to listener vector `0x008f7650`, and returns with bare `ret`.
- **Observed Raw Capture Packet Layout (`1,041` bytes = `0x411`, `Pack = 1`):**

| Offset | Size | Field Type | Populated By (`0x100a0830`) | Meaning |
| :---: | :---: | :--- | :--- | :--- |
| `0x00` | 1 B | `byte` | `[edx+0xc] = arg2` (`1` from `0x100a08e0`, `0` from `0x100a0900`) | Direction: **`1` = TX**, **`0` = RX** |
| `0x01` | 4 B | `uint32` | `[ecx+0xd] = [this+0x8]` (ctor-zeroed) | Tag / Channel / Reserved (`0` observed at ctor) |
| `0x05` | 8 B | `int64` | `call 0x1013ac00` (`_time64(0)` via `0x102b24aa`) | Unix epoch timestamp in **seconds** |
| `0x0D` | 4 B | `uint32` | `[edx+0x19] = len` | Actual packet byte length (untruncated) |
| `0x11` | 1,024 B | `byte[1024]` | `memcpy(this+0x1d, data, min(len, 0x400))` | Raw TX/RX bytes (truncated to 1,024 bytes max) |

- **C# Delegate & Marshaled Struct:**
  ```csharp
  [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
  public delegate void SosenCaptureCallbackDelegate(IntPtr packetPtr);

  [StructLayout(LayoutKind.Sequential, Pack = 1)]
  public unsafe struct SosenCapturePacket
  {
      public byte Direction;        // 1 = TX, 0 = RX
      public uint ReservedTag;      // +0x01
      public long TimestampSeconds; // +0x05 (_time64)
      public uint PayloadLength;    // +0x0D
      public fixed byte Payload[1024]; // +0x11..0x410 (total = 1041 bytes)
  }
  ```

### 5.3 `SosenProgrammerDef.h` Constants (`SsCommEvent_*` & `SsCommError_*`)

- **Struct Definitions (`SosenProgrammerDef.h`):** `STRC_SS_COMM_LINE_MAX = 300`, `STRC_SS_COMM_BLOCK_MAX = 100`; `SsCommStrcPart { int nError; uint uRetrys; uint uTimeouts; uint uLength; unsigned char aVal[300]; }`; `SsCommStrcRequest` / `SsCommStrcResponse { uint uCommand; uint uCount; SsCommStrcPart aPart[100]; }`.
- **`SsCommEvent_*` Constants (29 codes, lines 73–109):**
  - `8000` `DeviceOpenSucceed`, `8001` `DeviceOpenFailed`, `8002` `DeviceCloseSucceed`, `8003` `DeviceCloseFailed`, `8004` `DeviceConnectSucceed`, `8005` `DeviceConnectFailed`
  - `8006` `ProgrammerReadingSucceed`, `8007` `ProgrammerReadSucceed`, `8008` `ProgrammerReadFailed`, `8009` `ProgrammerWritingSucceed`, `8010` `ProgrammerWriteSucceed`, `8011` `ProgrammerWriteFailed`
  - `8012` `LedDriverReadingSucceed`, `8013` `LedDriverReadSucceed`, `8014` `LedDriverReadFailed`, `8015` `LedDriverWritingSucceed`, `8016` `LedDriverWriteSucceed`, `8017` `LedDriverWriteFailed`
  - `8018` `DecodeConnectSucceed`, `8019` `DecodeConnectFailed`, `8020` `DecodeProgrammerReadSucceed`, `8021` `DecodeProgrammerReadFailed`, `8022` `DecodeProgrammerWriteSucceed`, `8023` `DecodeProgrammerWriteFailed`, `8024` `DecodeLedDriverReadSucceed`, `8025` `DecodeLedDriverReadFailed`, `8026` `DecodeLedDriverWriteSucceed`, `8027` `DecodeLedDriverWriteFailed`, `8999` `Unkown` *(vendor spelling)*.
- **`SsCommError_*` Constants (40 codes, lines 31–70):**
  - `0` `NoError`
  - `9000` `ObjectNull`, `9001` `InvalidParameter`, `9002` `OutOfMemory`, `9003` `InvalidLength`, `9004` `Overflow`, `9005` `InvalidSigns`, `9006` `InvalidTag`, `9007` `InvalidCrc`, `9008` `InvalidCommand`, `9009` `InvalidResponseData`, `9010` `InvalidPrecision`, `9011` `FailedDecode`, `9012` `FailedEncode`, `9013` `Unrecognized`, `9014` `OutOfValidLength`, `9015` `IncompleteData`, `9016` `InvalidValueRange`, `9017` `InvalidDeviceHandle`, `9018` `DeviceOpenFailed`, `9019` `DeviceCloseFailed`, `9020` `DeviceWriteError`, `9021` `DeviceReadError`, `9022` `OpenFailedDeviceNotFound`, `9023` `OpenFailedAccessDenied`, `9024` `OpenFailedSignalTimeout`, `9025` `SetupCommBuffers`, `9026` `SetCommTimeouts`, `9027` `GetCommState`, `9028` `SetCommState`, `9029` `PurgeComm`, `9030` `ReadDataTimeout`, `9031` `ReadDataError`, `9032` `WriteDataTimeout`, `9033` `WriteDataError`, `9034` `LoadDbsFailed`, `9035` `LoadObjectFailed`, `9036` `LoadDbModelFailed`, `9037` `BuildRequestFailed`, `9999` `UnkownError` *(vendor spelling)*.

---

## 6. `DBase\*.db`, Encrypted SQLite Findings & Mapping File Schemas

### 6.1 Encrypted `sqlite3mc` Databases vs `Empty.db`

- **REA `inspect_sqlite_database` findings (Observed):**
  - `Library\Empty.db` (`0` bytes): Valid empty SQLite schema (`ev_1bb428...`, `tables: []`).
  - `Library\log.db` (`12,288` B), `DllExport\DBase\DBase_N1.db` (`561,152` B), `DBase_DALI.db` (`102,400` B), `DBase_VD4.db` (`843,776` B): All rejected with `invalid_format` (`file is not a database`). None begin with the standard `"SQLite format 3\0"` magic header; all are encrypted via `DllExport\bin\sqlite3mc.dll` (and strings in `Programmer3.dll` confirm `sqlite3mc_config*`). Decrypting them offline is unnecessary because `Programmer3.dll` natively opens and exposes all models via `GuidsV3*`.
- **SQL & JSON Schema Reconstructed from `Programmer3.dll` Strings (Observed):**
  - Core tables/views queried & updated by `Db*Update` / `DbN1Inout::Get*Part`:
    - `TB_MODEL_PARAM` (`MdlCore`, `BnkEditSetting`, etc.)
    - `VIEW_MODEL_PARAM` (`SELECT * FROM VIEW_MODEL_PARAM`, `Val26..Val31`, `Val61..Val63`, `mask15`, etc.)
    - `TB_KEY_VALUE` (referenced in embedded SQL strings)
    - `LOG_NFC` (`INSERT INTO LOG_NFC( TimeStampStr, UiCommandStr, UiCommandToken, ReadWriteDirection...`)
  - Embedded JSON column blobs parsed inside `DbN1Inout`: top-level/channel-keyed objects `"Channels"`, `"Lux"`, `"Dt8"`, `"Dali"`, `"Ssa"`, `"Timer"`, `"Ela"`, `"Clo"`, `"BnkEditSetting"` (`DaliEnable`, `DaliPushEnable`, `DaliUpdateScene`, `DaliUpdateGroup`, `DaliUpdateConfigSetting`, `DaliUpdateRandomAddress`, `DaliUpdateShortAddress`, `DaliUpdateBusPowerStatus`), `"CurrentCalibration"` / `"CustomerCurrentCal"` (`"pwm_value"`, `"current"`).

### 6.2 Database Sort Indexes & Shipped Catalog Files

- `Config\Config.ini` enumerates **11 active databases** (`DBase_N1.db`, `DBase_N2.db`, `DBase_N3.db`, `DBase_N4.db`, `DBase_VD4.db`, `DBase_LT.db`, `DBase_SS00.db`, `DBase_DVT.db`, `DBase_XD00.db`, `DBase_V10.db`, `DBase_V12D3.db`). Notice `DBase_DALI.db` (`102,400` B) exists in `DllExport\DBase\` even though it is not in `Config.ini` or `AllDBaseSort.ini`.
- `DllExport\DBase\AllDBaseSort.ini` (`DBaseCount=5` header, 6 `DBaseN=` lines: `DBase_VD4.Hide.2025.db`, `DBase_FL00.db`, `DBase_OS00.db`, `DBase_FL01(test54V).db`, `DBase_DVT(V10).db`, `DBase_V12D3.db`). Companion files: `AllDBaseSortStd.ini` (identical 181 bytes), `AllDBaseSortEmbedded.ini` (`DBaseCount=1` -> `DBase_VD4.Hide.2025.db`), `AllDBaseSortBase.ini` (`DBaseCount=0`).

### 6.3 Plaintext `CoreId*.dll` CSV Tables & Thermal Mapping Files

- **`CoreId*.dll` (UTF-8 CSV tables in `DllExport\DBase\`, matched by wildcard in `Programmer3.dll` `0x10374a18..0x10374ac4`):**
  - `CoreIdHardware.260630.dll` (67 lines, e.g., `0x01,B`, `0x02,F`, `0x03,T`, `0x04,BH`, `0x05,BP`)
  - `CoreIdSeries.261026.dll` (91 lines, e.g., `0x4741,GA-`, `M-S`, `RUN-`, `EP-M`, `NP-M`, `VH-A`, `TA-W`)
  - `CoreIdSuffix.260630.dll` (76 lines, low-byte `< 0x80` suffix codes e.g. `BHX2`, `BS`, `BHD`, `BE`, `DE`)
- **Thermal / Resistance Mapping CSVs (`DllExport\<Dir>\*.dll`, plaintext CSVs):**
  - `NtcMappingsProto2/` (`2` files, e.g. `Ntc.0.QWXS_100K_B3950K.dll`, header `#Temperature,Rnor.` / `#(C),(K)` / `#Name,...`, rows `temp_C,res_kOhm`)
  - `OtpMappings/` (`1` file: `Otp.0.OTP_100K_B4100K.dll`)
  - `OtpMappingsProto2/` (`5` files, e.g. `Otp.0.QWE_100K_B4100K.dll`, `Otp.1.MCU Sensor.dll`)
  - `TrMappings/` (`6` files, e.g. `TcResistance.0.3950B.dll`, `TcResistance1011.0.3950B.dll`, `(C, kOhm double)` pairs)
  - Note: `NtcMappings/` directory does not exist in this shipped version (`NtcMappingsProto2/` is present); code `0x1037694c..0x103769f0` specifically looks under `DllExport\TrMappings\`, `DllExport\NtcMappingsProto2\`, `DllExport\OtpMappingsProto2\`, and `DllExport\OtpMappings\`.

---

## 7. Observations / Inferences / Unknowns Matrix & Phase 1 Alignment

| Category | Claim / Item | Status | Source / Evidence or Task 7 Verification Action |
| :--- | :--- | :---: | :--- |
| Export ABI | All 75 `Programmer3.dll` exports are x86 `__stdcall` (`_Name@N`); bool returns (`al`) use `I1`; `SetAdmin@4` takes signed 32-bit `int` (`0`, `7777`, `8888`, `9999`, `99999`) | **Observed** | `ev_76f3dd...`, `0x100030e0..0x100094a4`, `0x1028da97`, `0x1028d8e1..0x1028d9ec` |
| Catalog & Translator Buffers | `GuidsV3GetTbId@20` takes 4 `out uint` pointers (`[ebp+0x18]` written unconditionally at `0x100042f2`); `GuidsV3GetModelByTbId@20` outputs `0x572e` (`22,318`) B with `0x5726`-B `Model` at `+0x04`; `V11`=`0x983c`, `D4`=`0x2fd4`, `D3`=`0x2409` | **Observed** | `0x100042b0..0x10004330`, `0x10145650`, `0x10142bc0`, `0x10073e40`, `0x10030822`, `0x100261e2` |
| Version & Device Info Fields | `Model` header (`+0x00a` `ProtocolId`, `+0x012` `MdlCore`, `+0x092` `MdlName`, `+0x19e` `MdlVersion` clue, `+0x232` `MdlDescribe`), `NicksV3GetNick` (`1 + 4x130` B = `521` B; `"V%02X.%02X.%02X.%02X"`), `Dmid`/`Ddid` (`1011`/`1012`), `DaliBank1` JSON (`GTIN`, `firmware_*`, `hardware_*`, `luminaire_*`) | **Observed** | `0x10030b70`, `0x10074030`, `0x1005673b`, `0x100568a1`, `0x100afe70`, `0x006e1080`, `1.en_US.dll` |
| Callback ABI | `Callback1` (`add esp, 12`) & `CaptureCallback` (`add esp, 4`) are **`__cdecl`** | **Observed** | `0x1000d8d6`, `0x100a08d0`, EXE `0x008f7430..0x008f746a` |
| Capture Buffer | `CaptureCallback` receives packed **`1,041`-byte (`0x411`)** struct (`dir`, `tag`, `time64`, `len`, `byte[1024]`) | **Observed** | `0x100a0830..0x100a08d0` (`dir=1` TX via `0x100a08e0`, `dir=0` RX via `0x100a0900`) |
| String ABI | `InitW`, `OpenModelFileW`, `GetPortName` ret = UTF-16LE; `SaveModelFile`, `SdkVersion`, `GuidsV3GetMdlName`, `GetChannelParameterStr`, `NicksV3GetNick` (521B) = ANSI `char*` | **Observed** | `0x10003428`, `0x10134080`, `0x101337f2`, `0x10004390`, EXE `0x009d5590` |
| Port Classes | `EnumPorts` merges COM (`PortClass=1`), FEIG NFC (`PortClass=2`), USB HID VID `0x5359`/PID `0x0051` (`PortClass=3`) up to 20 ports | **Observed** | `0x100b0f90`, `0x100b0930`, `0x100b0c10`, `0x1028ee3d` |
| Staging Paths | DLL expects `<ConfigDir>\CfgFeig.ini` while distribution ships `Config\Ffeig.ini` | **Observed** | UTF-16 string `0x10305638` vs `Config\Ffeig.ini` |
| Scaling | `GetChannelParameter` returns `round(val * 1000)`; `SetChannelParameter` divides `val / 1000.0` (including `paramId=3` Channels!) | **Observed** | `0x100044e0`, `0x10004510`, `0x10004540`, `0x10007057` |
| Unknown 1 | Exact integer semantics & UI option list for `SetPortTypeIndex(0..15)` and `SetCommSpeedIndex(0..15)` | **Partially Observed** *(Task 7)* / **Unknown** | **Task 7 live x86 (`SosenNativeBridgeTests`):** verified post-`InitW` defaults **`GetPortTypeIndex() == 0`**, **`GetCommSpeedIndex() == 1`**, `SdkVersion() == "V02.261104"`, and offline `EnumPorts() == 0`. Hardware bus-mode mapping requires Task 8/workplace capture tests. |
| Unknown 2 | Exact integer return code matrix of `OpenModelFileW` (`0`, `1`, `2`, negative?) & whether `ControlCommand(cmd)` takes other commands besides `3` | **Partially Observed** *(Task 7)* / **Unknown** | **Task 7 live x86:** `OpenModelFileW` returned **`0`** on missing path and **`1`** on valid `.ssl` files (including UTF-16 Unicode paths, preserving edited milli-current `700`). `2+` variants & `ControlCommand` require Task 8/hardware fixtures. |
| Unknown 3 | Exact field semantics for un-named `GetChannelParameter` slots (`17`, `18..20`, `103..106`, `114`, `225..232`, `241`, `302`, `402`, `502`, `536`, `706`, `721`, `724..725`, `801..823`, `901..906`) | **Unknown** | **Task 8 live probe:** load catalog models via `GuidsV3GetModelByTbId` + `SetModel(slice[4..0x572a])` and dump all `1..1012` values across N1, VD4, V12D3, DALI, DT8 models to correlate non-zero fields against `0x5726`-byte model JSON/struct. |
| Unknown 4 | Exact runtime DB semantics/values of `GuidsV3GetTbId@20`'s `outArg2` (`+0x09`/`+0x6ef`) and `outArg3` (`+0x0d`/`+0x6f3`) and `0x572e`-buf `[+0x572a]` across encrypted `DBase_*.db` models | **Observed** *(Task 7 Live x86)* | **Task 7 live x86 (`SosenNativeBridgeTests`):** `GuidsV3Size() == 1023` across all 11 DBs in `Config.ini`; `GuidsV3GetTbId` returns **`(ProtocolId, DbIndex_0_to_10, ModelRowId, 4)`** (e.g., `DBase_N1.db`=`(20001,0,49,4)`, `DBase_VD4.db`=`(212,4,114,4)`, `DBase_V12D3.db`=`(211,10,1,4)`); `GuidsV3GetModelByTbId` + `SetModel(+0x04..+0x572a)` yields `IsModelValid()==true`, `IsParameterValid()==true`. |
| Unknown 5 | Meaning of `[4] byte ReservedTag` inside `SosenCapturePacket` & exact runtime `Callback1` `eventOrCmd` codes | **Observed** *(EXE `0x40f620` & live captures)* | `Callback1` runtime table fully mapped (`100->101/106`, `201`, `300/301`, `302/303`, `400/401..404`, `500/501`, `600/601..608`, `700/701`, `900/901`, `1000/1001`, `1700`) and verified with CRC-16/CCITT-FALSE captures; `ReservedTag` (`0x07` observed on SerialCom TX/RX) reflects active stream handle index. |
| Unknown 6 | Exact string encoding of `GetOutsideFileName@4` return pointer (`0x104bb209`), internal layout of `NicksV3PickTemperature@4` (`149`-byte buffer), & failure sentinel of `SaveModelFile` | **Partially Observed** *(Task 7)* / **Unknown** | **Task 7 live x86:** `PrepareSaveModelFileName()` returned `"SS-15GA-E62D(DE)(Pro)"`; `SaveModelFile` (`LPStr`) confirmed returning **`false`** on non-ACP Unicode paths (solved in `SosenNativeBridge` via ASCII staging) and **`true`** on ASCII paths; `GetOutsideFileName` & `NicksV3PickTemperature` payload fields remain **Unknown** offline. |
| Unknown 7 | Exact runtime population paths of Programmer Version, LED Driver Firmware/Hardware Version, Product ID, and ISO 15693 NFC UID / Serial across `NicksV3GetNick` slots `0..3` vs `Model` offsets (`+0x012`, `+0x19e`, `DaliBank1`) when `ReadProgrammer()` / `ReadLedDriver()` execute | **Unknown** | **Task 7/8 live probe:** snapshot `NicksV3GetNick(buf521)` and `GetModel2(buf22310)` immediately before and after `ReadProgrammer()` / `ReadLedDriver()` on live hardware and correlate against UI fields. |

### Phase 1 Requirements Alignment Check

- **COM / FEIG NFC / DALI / USB HID:** Fully covered by `SelectPort()` / `GetSelectPortClass()` (`1`, `2`, `3`) + `SetPortTypeIndex()` / `SetCommSpeedIndex()` and Core `TransportKind` (`SerialCom`, `FeigNfc`, `DaliBus`).
- **Full Parameter Parity (`1..1012` + `0x5726` struct access + Version/Device Info):** `SosenNativeBridge` can expose milli-unit `GetChannelParameter`/`SetChannelParameter`/`GetChannelParameterU32`/`GetChannelParameterStr`, `NicksV3GetNick` (`521` B), `GuidsV3GetTbId`/`GuidsV3GetModelByTbId` (`0x572e` B, sliced at `+0x04`), and raw `0x5726`-byte `GetModel`/`SetModel` access for Model/Version/Device Info, ACI, LUX, Switch, DMX, and Telemetry fields.
- **`OpenModelFileW` / `SaveModelFile`:** ABI verified (`LPWStr` vs `LPStr`!) so Task 8 vendor file import/export avoids encoding bugs.
- **`SetCallback1` & `SetCaptureCallback`:** Both proven `__cdecl` with exact `1,041`-byte packed struct layout, ready to map cleanly to Core `CaptureFrameEntry` (`Tx`/`Rx`, UTC timestamp converted from Unix seconds `_time64`, full hex payload).
