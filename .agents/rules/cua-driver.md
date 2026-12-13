---
description: Rules for safe, token-efficient Cua Driver desktop UI verification and vendor app inspection
---

# Cua Driver (`cua-driver` MCP) Usage Rules

1. **Target Scope:** Only inspect and interact with `BlackLightProgrammer.App.exe` (UI & Dry-Run verification) and vendor desktop apps analyzed for Phases 2–3 (`SosenProgrammerV2`, `T4TP`, `Inventronics Multi Programmer`). Never interact with unrelated desktop windows.
2. **Background-First & Fullscreen Game Safety:** Always default to `launch_app` and `delivery_mode: "background"`. Escalate to `delivery_mode: "foreground"` only after a background attempt cannot route an event (e.g., WPF `ListBoxItem` double-click, `TabItem` selection, or `CheckBox` toggle). Never launch test apps or steal foreground while the user or someone else has a fullscreen game active without explicit confirmation.
3. **Token Discipline:** Reserve `include_screenshot: true` captures (`screenshot_out_file` in scratch) for final visual checks at the end of a UI change batch (typically 1–3 targeted screenshots). Use `include_screenshot: false` with `query` for intermediate UIA checks.
4. **Hardware Safety Boundary:** Never use `cua-driver` to trigger live hardware writes (`Write Driver` / `Write Programmer` outside Dry-Run). Live COM/NFC flashing remains operator-verified via `WriteDiffDialog`.
5. **Clean Teardown:** Always close launched test windows cleanly (UIA Invoke on `✕`, fallback `kill_app(pid)`) and confirm `list_windows(pid)` returns `0` windows before finishing.
