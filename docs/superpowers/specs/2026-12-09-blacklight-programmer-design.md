# BlackLightProgrammer — Unified LED Driver Programmer Design

**Date:** 2026-12-09  
**Status:** Ready for User Approval (Builder Check Completed)  
**Target Platform:** 64-bit Windows (`win-x64`, Windows 10/11, including older low-spec HP workplace PCs)  
**Primary Stack:** C# / .NET 8 (WPF Host + Isolated Out-of-Process Brand Adapters)

---

## 1. Intent & Why

In daily workplace operations, LED drivers from multiple manufacturers—primarily **Sosen** and **Inventronics** (along with **Osram** and other drivers programmable via Inventronics tools)—are configured using three separate vendor desktop utilities:

1. **SosenProgrammerV2** (`SosenProgrammerV2_V02.261104`)
2. **Inventronics T4TP** (`Tuner4TRONIC 4`, v4.6.7)
3. **Inventronics Multi Programmer** (`v1.0.0.15`)

This creates two major sources of daily friction:
- Constant switching between three different desktop applications, each with its own UI, port handling, and workflow, while physical programmers are connected over USB-to-Serial (`COM5`, `COM7`, etc.), DALI programmers, and NFC readers.
- In **T4TP**, output current (mA) and parameter settings cannot be edited directly inside T4T-P; the operator currently has to visit a web portal, configure settings online, download a file, and open it in T4T-P.

**Goal:** Reverse-engineer and analyze these tools with **REA** (`reverse-engineer-anything`), then unify them into a single, fast, standalone 64-bit Windows desktop application (**BlackLightProgrammer**) that runs from its own folder with full access to each vendor tool's driver-programming capabilities, eliminates T4TP's web-download step, supports opening/editing existing vendor files (especially T4TP production files), and establishes a clean foundation for future brands and saved presets.

---

## 2. Goals, Non-Goals, and Anti-Goals

### Goals
- **Full Driver-Programming Feature Access (Not Basic Dimming Only):** Expose the complete driver parameter set supported by the base vendor utilities (output current/voltage, dimming curves, timer dimming, NTC/OTP thermal protection, CLO, DALI driver parameters, programmer memory read/write, driver read/write, model catalog selection, version/status inspection).
- **COM + NFC + DALI Programmer Support:**
  - USB-to-Serial COM programmers (FTDI FT232R, OT Programmer, etc.) — primary workflow.
  - NFC programmers (FEIG / OBID USB, shared across both Sosen and T4T).
  - **DALI driver programming** (both via dedicated DALI programmers such as DALI Magic / Sosen DALI interfaces and via NFC for DALI driver series that support NFC programming).
- **Single Active Session with 1-Click Switching:** When multiple programmers are attached simultaneously (e.g., Sosen on `COM5`, Inventronics on `COM7`, plus FEIG NFC), operate cleanly on one active programmer/brand session at a time with instant 1-click switching. *(Parallel simultaneous flashing is deferred as a future feature once core reliability is proven.)*
- **Standalone From Own Folder:** Must run completely from its own directory on any 64-bit Windows PC without depending on pre-installed T4TP, MultiProgrammer, or Sosen installations (beyond standard OS USB kernel drivers).
- **Offline T4TP File Generation + Existing Vendor File Editing:**
  - Eliminate T4TP's web portal dependency by driving its bundled local `OnPremise` engine (`ddf2ffconverter`, `devices.xml`, `ddstoredatabase.db`, `t4tapi`) directly from the app.
  - Support **importing, editing, and saving existing vendor configuration files**—especially previously downloaded T4T production files (`.osram`/`.t4t`/`.ddf`-derived configs) and Sosen saved model files (`OpenModelFileW`/`SaveModelFile`)—in addition to BlackLightProgrammer's own `.blp.json` profiles.
- **Safe Verification Without Local Hardware:** Include model-range validation, pre-write diff previews, raw protocol/command logging, and a Dry-Run / Mock mode before live workplace trials.
- **Snappy on Low-Spec Hardware:** Fast launch and low memory footprint suitable for an older 64-bit HP Windows PC.
- **English-First UI, Localization-Ready:** Initial UI in English with clean localization resource dictionaries so Turkish (`tr-TR`) can be added cleanly later.
- **Extensible & Incrementally Migratable:** Adding saved presets/profiles, batch programming, new brands, or swapping a vendor-engine adapter for a pure C# protocol backend must require zero UI rewrites.

### Non-Goals
- **No OS Kernel Driver Replacement:** Continue using standard OS USB drivers (FTDI CDM, FEIG OBID `obidusb.sys` / `feusbio.sys`).
- **No Peripheral Vendor Utilities:** Programmer firmware flashing (`SsUpdate.dll`, `DaliMagicUpdater`), QR/barcode label printing (`qrencode.dll`), and online vendor database auto-updaters are explicitly **out of scope**.
- **No Security/Lockout Bypass:** Never circumvent OTP lockdown passwords, licensing, or hardware write protections; only expose legitimate user-supplied password flows if the vendor tool provides them.
- **No Non-Windows Platforms or 32-bit Windows Host Support:** 64-bit Windows (`win-x64`) only.
- **No Cloud Dependency or Telemetry:** Everything runs 100% locally offline.

### Anti-Goals (Failure Conditions Even If Code Compiles)
- **Damaging or misconfiguring a physical LED driver** via unverified byte framing, silent out-of-range writes, model mismatches, or unchecked unit conversions.
- **App-wide crashes or freezes** when a vendor DLL fails or a USB cable is unplugged mid-operation.
- **Resource collisions** (`Access Denied`) between adapters competing for the same COM port or FEIG NFC handle.
- **Heavy resource usage** (no Electron/Chromium shell; keep RAM footprint low and UI responsive on an older HP machine).
- **Sosen-specific UI coupling** that forces a rewrite when T4TP (including DALI) and MultiProgrammer are integrated.

---

## 3. Observed Ground-Truth Artifacts & Constraints

Preliminary REA and workspace inspection revealed key technical facts that directly shape the design:

### Vendor Package Inventory (in Workspace)
1. **Sosen (`SosenProgrammerV2_V02.261104`):**
   - Native 32-bit (`x86`) Windows C/C++ application (`SosenProgrammerV2.exe`).
   - Uses FTDI FT232R (USB-COM) and FEIG USB (`Library\feusb.dll`, `Config\Ffeig.ini`) for NFC.
   - Ships `DllExport\bin\Programmer3.dll` (32-bit x86 PE, **75 exported `stdcall` C functions** covering `Init`/`InitW`, `EnumPorts`, `SelectPort`, `Connect`/`Disconnect`, `ReadLedDriver`/`WriteLedDriver`, `ReadProgrammer`/`WriteProgrammer`, `GetModel`/`SetModel`, `GetChannelParameter`/`SetChannelParameter`, NTC/OTP pickers, `OpenModelFileW`/`SaveModelFile`, `OnDeviceChange`, and `SetCaptureCallback`).
   - Ships C headers `DllExport\include\SosenProgrammerCodec.h` and `SosenProgrammerDef.h` (codec helpers, `SsCommStrcRequest`/`Response`, error codes `9000–9999`, event codes `8000–8999`).
   - Ships model databases (`DllExport\DBase\*.db`, including `DBase_DALI.db` and `DBase_VD4.db`, backed by `sqlite3mc.dll`) and mapping tables (`NtcMappings`, `OtpMappings`, `TrMappings`).
   - Several files named `*.dll` in `Library\` (e.g., `CommReadDrv.dll`, `CommWriteDrv.dll`) are plain-text INI configuration files.

2. **Inventronics T4TP (`T4TP`, Tuner4TRONIC 4 v4.6.7, Inventronics GmbH / OSRAM):**
   - InstallShield installer (`T4T Install.exe`, 193.9 MB) — must be unpacked/decoupled into our standalone `vendors/t4tp/` payload rather than relying on host installation.
   - USB drivers: FTDI (`OT Programmer USB driver`) and FEIG OBID USB (`obidusb.sys`, `feusbio.sys`) for NFC; DALI Magic hardware support included.
   - Ships official documentation: `User Manual\T4TProgrammingAPI.chm`, `User_Manual_T4T-CMD_4.pdf`, `User_Manual_T4T-P_4.pdf`, `Manual T4T-S.pdf`.
   - **Offline Web Engine Included:** `ISSetupPrerequisites\OnPremise\` contains the full local backend/data stack:
     - Open Python 3.9 source in `ddf2ffconverter\ddf2ffconverter\` (`converter.py`, `rawconverter.py`, `genericFeatureHandler.py`, etc.).
     - `.NET 8.0` assemblies `t4tapi.dll` and `DDStoreApi.dll` (verified via REA `inspect_managed_artifact`).
     - Complete local driver catalog (`data\devices.xml`, `data\ddstoredatabase.db`, `data\fea\*`, `data\xml\*`).

3. **Inventronics Multi Programmer (`Inventronics-Multi-Programmer-Setup-1-1`):**
   - Standard **Inno Setup** installer (`Inventronics Multi Programmer Setup.exe`, 30.5 MB, v1.0.0.15) — will be unpacked cleanly into standalone `vendors/multiprog/` payload when Phase 3 begins and inspected with REA.

### Development & Analysis Environment Constraints
- **No live hardware on hand during initial dev:** Static REA analysis + Dry-Run/Mock testing first; live hardware validation happens at the workplace with full packet/operation logging enabled.
- **Host PC toolchain:** Windows with Python 3.12 (x64), Rust/Cargo, and Node.js installed. `.NET 8 SDK` will be installed during Phase 0.
- **REA MCP server:** Built-in PE, native exports/imports, managed (.NET) metadata, and SQLite inspection tools are active. Deep native decompiler providers (Ghidra 12.1+ / IDA / Kuna) are currently unconfigured (`GHIDRA_INSTALL_DIR` not set) and can be connected if undocumented native internals require full decompilation.

---

## 4. Approaches Considered & Selected Decision

### Approach 1 — Pure Vendor-Engine Adapter Wrapping
Wrap each vendor's native engine behind isolated adapters under one UI.
- **Pros:** Fastest path to 100% feature parity across hundreds of driver models and COM/NFC/DALI; lowest risk of bricking hardware.
- **Cons:** Permanently coupled to vendor runtime payloads bundled beside the app.

### Approach 2 — Clean-Room Pure Protocol Reimplementation (No Vendor DLLs)
Decompile all three vendor suites with REA + Ghidra, extract all encrypted DB schemas, CRC/frame formats, and FEIG NFC/DALI sequences, and reimplement all protocols from scratch in one language.
- **Pros:** Zero vendor DLL dependencies; fully self-contained and tiny binary.
- **Cons:** High effort across three ecosystems and hundreds of models; high risk of subtle bit-level errors without live hardware during development; breaks whenever vendors release new driver models.

### Approach 3 — Phased Hybrid: Brand-Agnostic Adapter Architecture + Capture/RE + Incremental Pure-Protocol Migration *(Selected)*
Build a unified, brand-agnostic adapter architecture first:
1. Start with isolated per-brand adapters backed by standalone extracted vendor engines/APIs (`Programmer3.dll` for Sosen; unpacked T4T `OnPremise` + `T4TProgrammingAPI`/`T4T-CMD` for T4TP; unpacked MultiProgrammer engine/protocol for MultiProgrammer) so the operator gets **full feature parity safely**, **offline T4TP generation/editing**, and **COM + NFC + DALI support** quickly.
2. Instrument adapters with **raw frame/command capture** (e.g., Sosen's `SetCaptureCallback`, serial/command trace logging) and REA documentation.
3. Once verified against live workplace captures, selectively replace any adapter backend with a pure C# protocol implementation behind the exact same adapter interface—zero UI changes required.

**Why Selected:** Delivers working, safe, full-featured software on an older 64-bit HP PC quickly while keeping the door completely open to pure-protocol independence as live captures are gathered.

---

## 5. System Architecture (Decided Parts of the How)

```
┌──────────────────────────────────────────────────────────────────────┐
│           BlackLightProgrammer.App (C# / .NET 8 WPF, win-x64)        │
│  English-first UI (i18n-ready) • Low RAM • MVVM • Dynamic Param UI   │
│  Transport Lease Bar • Model Catalog • Feature Tabs • Curve View     │
│  Vendor File Import/Export • Write Diff Preview • Capture Console    │
└───────────────────────────────┬──────────────────────────────────────┘
                                │  JSON-RPC 2.0 over stdio (NDJSON)
                                │  (BlackLightProgrammer.Core contracts)
         ┌──────────────────────┼──────────────────────┐
         ▼                      ▼                      ▼
┌─────────────────────┐ ┌─────────────────────┐ ┌─────────────────────┐
│ Adapter.Sosen       │ │ Adapter.T4TP        │ │ Adapter.MultiProg   │
│ (.NET 8 win-x86)    │ │ (.NET 8 win-x64/x86)│ │ (.NET 8 TBD arch)   │
│ • P/Invoke          │ │ • Standalone        │ │ • Unpacked Inno     │
│   Programmer3.dll   │ │   OnPremise +       │ │   engine or direct  │
│ • COM + FEIG NFC    │ │   ddf2ffconverter   │ │   COM protocol      │
│   + Sosen DALI DBs  │ │ • T4TProgrammingAPI │ │ • Vendor File I/O   │
│ • Open/Save Model   │ │   / T4T-CMD         │ │ • Dry-Run / Mock    │
│ • CaptureCallback   │ │ • COM + NFC + DALI  │ │                     │
│ • Dry-Run / Mock    │ │ • Import/Edit T4T   │ │                     │
└─────────────────────┘ └─────────────────────┘ └─────────────────────┘
```

### Key Architectural Decisions

1. **Host Application (`BlackLightProgrammer.App`, `win-x64` Self-Contained):**
   - **C# / .NET 8 WPF** (chosen for native low-RAM Windows performance on an older 64-bit HP, direct .NET 8 alignment with T4T libraries, and clean P/Invoke + COM/USB handling).
   - **Self-Contained Standalone Layout *(Builder/Architect Call)*:** Published self-contained (`win-x64` host + `win-x86` Sosen worker + standalone `vendors/` payload folders) so copying the folder to any 64-bit Windows PC works with zero pre-installed `.NET` runtimes or vendor applications.
   - **Localization:** All UI strings live in WPF `ResourceDictionary` files (`Strings.en-US.xaml` first; `Strings.tr-TR.xaml` added in Phase 4).

2. **Schema-Driven Parameter & Transport Model (`BlackLightProgrammer.Core`):**
   - **Unified Driver Schema:** Adapters return a `DriverSchema` describing feature groups (Output Current, Dimming, Timer, Thermal/NTC/OTP, CLO, DALI Settings/Memory Banks, Protection, Info) and typed parameters (numeric with min/max/step/unit, enum, boolean, curve points, string, read-only).
   - **Transport Abstraction (COM, NFC, DALI):** Transports carry an explicit `TransportKind` (`SerialCom`, `FeigNfc`, `DaliBus`) and optional target addressing (single-driver point-to-point vs. DALI short-address / bus device selection) so Phase 0 does not lock out DALI programming in Phases 1–2.
   - **Native Vendor File I/O Contract:** Adapters expose `ImportVendorFile(path)` and `ExportVendorFile(path)` RPC methods that parse vendor files (e.g., existing T4T production files, Sosen saved model files) into the editable `DriverSchema` state and write them back cleanly.

3. **Process-Isolated Brand Adapters & Exclusive Transport Leasing *(Architect Call)*:**
   - Every brand adapter runs as a separate child process speaking **JSON-RPC 2.0 over stdin/stdout**. This bridges `win-x64` host ↔ `win-x86` Sosen `Programmer3.dll` cleanly and isolates unmanaged DLL crashes.
   - **Single Active Session + Exclusive Port/NFC Lease:** The host enforces a centralized **Transport Lease Manager**. Switching from Sosen to T4TP cleanly disconnects and releases the active COM port or FEIG NFC USB handle before the next adapter acquires it, preventing `Access Denied` collisions.
   - **Safe Port Binding (No Blind Probing):** The host enumerates Windows COM ports and USB device descriptions (VID/PID/FTDI descriptor) passively and remembers the operator's `COM port → Brand` bindings across restarts. It **never** sprays blind vendor probe packets at unknown COM ports.

4. **Live Hardware Write Safety Policy *(Architect Call)*:**
   - **Model Mismatch Protection:** If a connected physical driver reports a model ID that differs from the selected UI model, writes are **hard-blocked by default**; an explicit "Force Override (Expert)" confirmation is required to bypass.
   - **Cold Writes Allowed:** Operators may write directly from a catalog selection, imported file, or saved preset without a prior read. When no prior read exists, the **Write Diff Preview** compares edited values against model defaults; when a driver was read first, it diffs against the live read state.
   - **Automatic Readback-and-Verify:** After every write to a driver or programmer memory, the adapter executes a readback-and-verify pass (when supported by that hardware/protocol) and reports verified vs. mismatched fields clearly.
   - **Dry-Run Mode & Capture Console:** Every adapter supports a Dry-Run/Mock mode and streams timestamped RPC calls, vendor event/error codes, and captured TX/RX hex frames (`SetCaptureCallback` / serial trace) to the Capture Console and log files.

---

## 6. Phased Execution Order

- **Phase 0 — Foundation & Host Shell:**
  - Install `.NET 8 SDK` on dev machine.
  - Create solution structure (`Core`, `App`, `Adapter.Mock`, `Tests`) with `win-x64` host and `Core` abstractions supporting `SerialCom`, `FeigNfc`, and `DaliBus` targets, `ImportVendorFile`/`ExportVendorFile`, exclusive transport leasing, Write Safety state machine (`Identify → Preflight → Diff → Write → Verify`), English `ResourceDictionary`, dynamic parameter UI, curve viewer, and Capture Console — verified end-to-end with `Adapter.Mock`.
- **Phase 1 — Sosen Deep REA Analysis & Adapter (First Real Vertical Slice):**
  - Use REA to map `Programmer3.dll` exports, calling conventions, parameter IDs/names, struct/callback layouts, `DBase` schemas (including `DBase_DALI.db` / `DBase_VD4.db`), and `SosenProgrammerV2.exe` / `Config.ini` initialization flow.
  - Build standalone `win-x86` `Adapter.Sosen` wrapping `Programmer3.dll` with its own `vendors/sosen/` payload, full COM + FEIG NFC + Sosen DALI support, `OpenModelFileW`/`SaveModelFile` import/export, all channel parameters, NTC/OTP pickers, and `SetCaptureCallback` frame logging.
  - Deliver offline verification + a workplace hardware test checklist.
- **Phase 2 — Inventronics T4TP Unpacking, REA Analysis, Offline Generator/Editor & Adapter:**
  - Unpack `T4T Install.exe` into standalone `vendors/t4tp/` (no host installation dependency), read `T4TProgrammingAPI.chm` and `User_Manual_T4T-CMD_4.pdf`, inspect `OnPremise` (`t4tapi.dll`, `DDStoreApi.dll`, `ddf2ffconverter`, `devices.xml`).
  - Build `Adapter.T4TP` supporting: (a) local offline driver configuration & file generation via `ddf2ffconverter` (zero web portal), (b) **opening and editing existing T4T production files**, and (c) programming via COM (OT Programmer), FEIG NFC, and DALI (DALI Magic / DALI NFC drivers).
- **Phase 3 — Inventronics Multi Programmer Unpacking, REA Analysis & Adapter:**
  - Unpack `Inventronics Multi Programmer Setup.exe` (Inno Setup) into standalone `vendors/multiprog/`, inspect with REA, and implement `Adapter.MultiProgrammer` (including vendor file import/export if supported) behind the same contract.
- **Phase 4 — Profiles, Batch Workflow, Turkish UI, UI Redesign & Future Evolution:**
  - Apply the monochrome-modern 5-tab WPF UI redesign specified in [2026-12-10-phase4-ui-redesign-spec.md](./2026-12-10-phase4-ui-redesign-spec.md) (mockup: [phase4-ui-mockup.jpg](./assets/phase4-ui-mockup.jpg)), including favorite models, `Model Details` viewer, and dedicated `Logs`/`Connection`/`Settings` tabs.
  - Add unified saved presets/profiles (`.blp.json`) and repeatable batch programming mode.
  - Add Turkish (`tr-TR`) UI localization (`Strings.tr-TR.xaml`).
  - Optional future enhancements: parallel multi-programmer flashing and incremental pure-C# protocol migration validated against live workplace captures.

---

## 7. Left to the Builder

The following implementation details are intentionally left to the engineering plan and builder:
- Exact WPF visual styling, color palette, icon set, and window layout (must stay crisp and usable on older HP resolutions such as `1366x768` and `1920x1080`).
- NuGet package selections (e.g., `CommunityToolkit.Mvvm`, `System.Text.Json`, lightweight WPF curve plotting via native `Canvas`/`Polyline` or a minimal charting package, `xUnit` for tests).
- Exact JSON-RPC method names, payload schemas, heartbeat/timeout tuning, and log file rotation format.
- Whether to initialize a local Git repository in the workspace (with `.gitignore` excluding the large raw vendor installer folders) for clean change tracking.
- Tooling choices for unpacking Inno Setup and InstallShield archives into standalone `vendors/` folders in Phases 2 and 3.
