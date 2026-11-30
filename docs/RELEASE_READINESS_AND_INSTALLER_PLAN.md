# Virtual TCU — Release-Readiness Audit & Windows Installer Plan

**Project:** Virtual TCU (External Transmission Control System for Euro Truck Simulator 2)
**Target Release:** `v1.0.0` (Windows x64)
**Status:** Release-Preparation Complete — **Installer Build & Publish Paused Pending `LET IT COOK`**

---

## 1. Universal Wheel Configuration Summary

The Dashboard (`src/VirtualTCU.App/DashboardWindow.cs`) now includes a dedicated **Universal Wheel Configuration** tab alongside **Live Telemetry & Control**, while keeping the global **ARMED / DISARMED Banner** and **EMERGENCY DISARM** button permanently visible at the top of the window.

### Capabilities Implemented
- **Device Discovery (`DeviceDiscoveryService`):**
  - Enumerates connected XInput slots (`0–3`) via `xinput1_4.dll` (`XInputGetState` / `XInputGetCapabilities`) and USB HID devices via Win32 Raw Input (`GetRawInputDeviceList` / `GetRawInputDeviceInfo`) to display Device Name, XInput Slot, USB VID, USB PID, and subtype.
  - Explicitly distinguishes physically bench-verified hardware (`Rampage V900-S`, `VID 0x11FF`, `PID 0x0511` → `[VERIFIED COMPATIBLE]`) from all other connected controllers (`[DETECTED (UNVERIFIED)]`).
- **Universal Input Mapping (`WheelProfile` & `XInputWheelReader`):**
  - Configurable **Accelerator Axis** and **Brake Axis** (`RightTrigger`, `LeftTrigger`, `LeftStickX/Y`, `RightStickX/Y`).
  - Configurable **Left Paddle**, **Right Paddle**, and **Optional Mode Button** (cycles `D -> S -> M -> D` on rising edge).
  - Per-axis **Inversion**, **Inner/Outer Deadzones**, and **Raw Min/Max Calibration**.
- **Interactive Configuration & Live Testing:**
  - `Detect...` capture buttons listen to `RawControllerState` and assign the active axis or button automatically (`ESC` cancels).
  - Live Input Testing panel displays `Currently Detected Input`, mapped Accelerator/Brake bars, and mapped Paddle/Connection/Profile-Validity indicators without sending any game input.
- **Validation & Persistence (`WheelProfileValidator`, `WheelProfileStore`, `AppSettingsStore`):**
  - Blocks missing or duplicate accelerator/brake axes, duplicate left/right paddles, mode-button collisions, invalid XInput slots, and invalid deadzone/calibration ranges.
  - Supports **Apply**, **Save**, **Load**, **Reset (Rampage V900-S)**, **Import JSON**, and **Export JSON** (`schemaVersion: 1`).
  - Persists `activeWheelProfilePath` alongside `enableInGameHud` in `config/virtualtcu.settings.json`.
- **Safety Guarantees:**
  - Applying a new profile automatically disarms the controller if currently armed.
  - Invalid or incomplete profiles fail closed (`IsConnected = false`), immediately disarming the TCU and preventing any shift output.
  - Device disconnect immediately invalidates input state and disarms; reconnecting **never** auto-arms.

---

## 2. Supported Input APIs & Hardware Compatibility Gaps

| Input API | Status | Notes |
|---|---|---|
| **XInput (`xinput1_4.dll`)** | **Supported (Active)** | Native zero-dependency P/Invoke. Supports up to 4 slots, 2 triggers, 2 thumbsticks, 14 buttons. Default verified profile: **Rampage V900-S** (`Slot 0`, `VID 0x11FF`, `PID 0x0511`). |
| **Win32 Raw Input HID** | **Discovery Only** | Used to enumerate USB VID/PID and device names for connected HID gamepads/wheels. |
| **DirectInput / HID Axis Polling** | **Not Yet Implemented (Gap)** | Pure DirectInput wheels without an XInput mode (e.g., Logitech G29/G920/G923, Thrustmaster T150/T300/T248, Fanatec CSL DD, Moza R5/R9) are detected by HID VID/PID if present, **not** polled for axes/buttons yet. |
| **Dual-Device Split (Wheel + Separate USB Pedals)** | **Not Yet Implemented (Gap)** | Current profile binds one XInput slot (`0–3`) per profile. |
| **Force Feedback (FFB)** | **Out of Scope** | Virtual TCU never writes FFB/rumble; ETS2 retains exclusive FFB ownership. |

---

## 3. Release-Readiness Audit

| Area | Status | Findings & Verification |
|---|---|---|
| **1. Architecture & Threading** | **PASS** | Single `VirtualTcuController` background thread (~35 Hz) owns HTTP telemetry, XInput polling, foreground guard, and FSM. UI subscribes via `CoalescedUiGate` (~20 Hz latest-state, zero queue buildup). |
| **2. Borderless Windowed ETS2 & Freezes** | **PASS** | Process-wide `RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly`, pre-frozen brushes, diff-only `UiDiffHelper`, `HttpWebRequest.Proxy = null`, compiled regexes, and HWND fast-path caching eliminate DX11/D3D9Ex composition stalls. Exclusive Fullscreen remains unsupported by design (Windowed / Borderless Windowed required). |
| **3. Memory, Timer & Task Leaks** | **PASS** | Zero per-tick brush allocations, bounded log queue (100 items) and UI list (80 items), single worker thread joined cleanly on `Dispose()`, overlay closed cleanly when HUD is disabled or Dashboard closes. |
| **4. Unhandled Exception Safety** | **PASS** | `AppDomain.CurrentDomain.UnhandledException` and `Application.DispatcherUnhandledException` hooks in `DashboardWindow.LaunchApp` immediately invoke `EmergencyDisarm` and log diagnostics. |
| **5. Dashboard + Optional HUD** | **PASS** | Always starts with Dashboard; single `Enable in-game HUD` checkbox (default `false`); non-activating click-through overlay (`WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_TOPMOST`) auto-shows on `eurotrucks2.exe` foreground and auto-hides on focus loss. |
| **6. Config Persistence & Migration** | **PASS** | `schemaVersion: 1` on both `AppUserSettings` and `WheelProfile`. Corrupted or missing files fall back safely to `EnableInGameHud = false` and verified `Rampage V900-S` defaults. |
| **7. Logging & Error Visibility** | **PASS** | Structured JSONL shift & diagnostic logs (`StructuredShiftLogger`), live Dashboard event log, and explicit UI validation banner for invalid wheel profiles. |
| **8. Clean Shutdown & Restart** | **PASS** | Window `Closed` unsubscribes snapshot events, closes overlay, calls `EmergencyDisarm("Dashboard closed")`, and disposes controller thread. Restart always boots **DISARMED**. |
| **9. Automated Test Suite** | **PASS (51/51)** | `scripts/Run-Tests.ps1`: **51 PASSED, 0 FAILED**, zero live game inputs sent. Includes 6 new Universal Wheel Configuration tests. |
| **10. External Dependencies & Licenses** | **PASS** | Core app has **zero NuGet dependencies** (pure .NET + Win32 P/Invoke). External ETS2 plugin: **Badgers SCS Telemetry Hub v0.1.3** (`scs_telemetry_hub.dll`, MIT License, SHA-256 `357B97ADAFA8A3F9648E155FA4B07BBA43A4D610D3E15B229D2CAC102A817371`). |
| **11. ETS2 Telemetry Plugin Setup** | **PASS** | Exact path: `<ETS2>\bin\win_x64\plugins\scs_telemetry_hub.dll`. Coexists with `TruckyTelemetry.dll` unchanged. Reversible by deleting `scs_telemetry_hub.dll`. Never modifies `controls.sii` or `config.cfg`. |
| **12. First-Run Defaults** | **PASS** | Starts **DISARMED**, `Enable in-game HUD = false`, Rampage V900-S verified default profile, Left Shift (`0x2A`) / Left Ctrl (`0x1D`) bindings. |

### Pre-Build Packaging Items (Queued for After `LET IT COOK`)
1. Add `src/VirtualTCU.App/Program.cs` (`[STAThread] static void Main`) so `VirtualTCU.exe` launches directly without PowerShell.
2. Add release metadata to `src/VirtualTCU.App/VirtualTCU.App.csproj` (`Version 1.0.0`, `Product`, `AssemblyTitle`, `ApplicationIcon`, `PublishSingleFile`/`SelfContained` profile).
3. Resolve per-user `%AppData%\VirtualTCU\config` and `%LocalAppData%\VirtualTCU\logs` paths when installed under `%ProgramFiles%\Virtual TCU` (avoiding UAC write failures in Program Files).
4. Install `.NET 8 SDK` and `Inno Setup 6` on the build host to compile and package the installer.
5. Note on Windows Smart App Control / WDAC: unsigned locally built `.exe` installers will trigger SmartScreen/WDAC warnings unless code-signed with an Authenticode certificate (or explicitly allowed on the local machine).

---

## 4. Windows Installer Plan (Not Executed Until `LET IT COOK`)

### 4.1 .NET 8 Runtime Packaging Decision
- **Recommended:** **Self-Contained `.NET 8` (`win-x64`)** build (`dotnet publish -c Release -r win-x64 --self-contained true`).
  - **Why:** Zero prerequisite runtime failures on end-user PCs; immune to missing `.NET Desktop Runtime 8.0` installations; predictable WPF `SoftwareOnly` behavior. (~65–80 MB compressed in installer.)
  - **Alternative:** Framework-dependent (`--self-contained false`, ~2 MB) if the user specifically prefers a tiny installer and already has `.NET 8 Desktop Runtime` installed.

### 4.2 Installer Technology Decision
- **Recommended:** **Inno Setup 6 (`ISCC.exe`)**.
  - **Why:** Mature, zero-overhead native Windows installer (`VirtualTCU-Setup-1.0.0-win-x64.exe`), clean wizard UI, built-in per-machine (`%ProgramFiles%`) or per-user (`%LocalAppData%\Programs`) install mode, optional tasks (Start Menu shortcut, Desktop shortcut, optional opt-in ETS2 telemetry plugin copy), and standard Windows `Add/Remove Programs` uninstaller.

### 4.3 Directory & Data Layout
- **Application Binaries (Read-Only):** `%ProgramFiles%\Virtual TCU\` (or `%LocalAppData%\Programs\Virtual TCU\` for non-admin install)
  - `VirtualTCU.exe` + runtime files
  - `config\virtualtcu.example.json` (template)
  - `plugins\scs_telemetry_hub.dll` (staged copy + `SHA256SUMS.txt` for optional opt-in installation)
  - `LICENSE.txt`, `THIRD_PARTY_NOTICES.txt`
- **User Config & Wheel Profiles (Preserved on Upgrade):** `%AppData%\VirtualTCU\`
  - `config\virtualtcu.settings.json`
  - `config\wheel_profiles\*.json`
- **Logs (Diagnostic JSONL):** `%LocalAppData%\VirtualTCU\logs\`

### 4.4 Shortcuts, Upgrade & Uninstaller Behavior
- **Start Menu:** `Virtual TCU\Virtual TCU` and `Virtual TCU\Uninstall Virtual TCU`.
- **Desktop Shortcut:** Optional unchecked-by-default checkbox in installer wizard.
- **Upgrade Behavior:** Replaces binaries in `%ProgramFiles%\Virtual TCU\` cleanly while **preserving** `%AppData%\VirtualTCU\config\` and user wheel profiles.
- **Uninstall Behavior:** Removes program files, Start Menu/Desktop shortcuts, and registry uninstall entries. Prompts user whether to keep or delete `%AppData%\VirtualTCU\` profiles and `%LocalAppData%\VirtualTCU\logs\`. Never deletes `TruckyTelemetry.dll` or modifies ETS2 `controls.sii`.

### 4.5 Optional ETS2 Telemetry Plugin Setup
- Installer provides an **opt-in** wizard step (unchecked or explicitly confirmed) to locate the ETS2 `bin\win_x64\plugins\` folder (auto-detecting common Steam library paths, with manual Browse), verify `scs_telemetry_hub.dll` SHA-256, and copy **only** `scs_telemetry_hub.dll` without touching `TruckyTelemetry.dll` or `controls.sii`.

---

## 5. Exact Actions Queued Strictly After `LET IT COOK`

No installer, release binary, or ETS2 file change will be performed until the user sends the exact command **`LET IT COOK`**. After authorization, the following steps will execute in order:

1. Add `src/VirtualTCU.App/Program.cs` (`Main` entrypoint with `%AppData%\VirtualTCU` / `%LocalAppData%\VirtualTCU` path resolution) and version `1.0.0` metadata to `src/VirtualTCU.App/VirtualTCU.App.csproj`.
2. Add `LICENSE.txt` and `THIRD_PARTY_NOTICES.txt` (including Badgers SCS Telemetry Hub MIT license & SHA-256).
3. Re-run the full automated test suite (`51/51` tests) to confirm zero regressions.
4. Ensure `.NET 8 SDK` and `Inno Setup 6` are available on the build host (installing if needed with user approval).
5. Publish the Release `win-x64` self-contained `.NET 8` application (`dist/win-x64/`).
6. Author `installer/VirtualTCU.iss` (Inno Setup 6 script) implementing the exact directory layout, shortcuts, upgrade-safe profile preservation, optional `scs_telemetry_hub.dll` setup, and clean uninstaller.
7. Compile `dist/VirtualTCU-Setup-1.0.0-win-x64.exe` and record its SHA-256 checksum.
8. Verify installer contents, manifest, and uninstall script cleanly without sending live game inputs.
