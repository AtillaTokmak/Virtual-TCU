# Virtual TCU

**External Transmission Control Unit (TCU) for Euro Truck Simulator 2 (ETS2)**

Virtual TCU is a deterministic, safety-first external transmission controller for Euro Truck Simulator 2 on Windows x64. It reads live vehicle telemetry from ETS2 via a local SCS Telemetry SDK HTTP bridge, reads wheel/pedal/paddle inputs via XInput, and drives ETS2's native Sequential transmission (`R / N / 1..N`) using configurable **D (Drive)**, **S (Sport)**, and **M (Manual)** shift strategies—without modifying game memory, injecting DLLs, or bypassing anti-cheat protections.

> **Game-Only Disclaimer:** Virtual TCU is strictly a PC simulation controller for Euro Truck Simulator 2. Never use this software with real vehicle hardware.

---

## Architecture Overview

```
ETS2 (Sequential Mode)
  │
  ▼  SCS Telemetry SDK (Read-Only)
scs_telemetry_hub.dll  ──►  http://127.0.0.1:38471/snapshot (~32 Hz)
                                     │
                                     ▼
Wheel / Pedals (XInput) ──► VirtualTcuController (~35 Hz background loop)
                               ├── HttpTelemetryReader + HubTelemetryParser
                               ├── XInputWheelReader (Universal Wheel Profile)
                               ├── ForegroundWindowGuard (eurotrucks2.exe only)
                               ├── TcuStateMachine (D / S / M, Kickdown, Over-Rev Guard)
                               └── SendInputShiftBackend (Left Shift 0x2A / Left Ctrl 0x1D)
                                     │
                                     ▼  Coalesced Latest-State UI Gate (~20 Hz, SoftwareOnly)
                           WPF DashboardWindow (+ optional non-activating OverlayWindow)
```

### Repository Structure

| Path | Description |
|---|---|
| `src/VirtualTCU.Core/` | Domain models (`Models.cs`) and deterministic FSM (`TcuStateMachine.cs`) |
| `src/VirtualTCU.Telemetry/` | Compiled-regex JSON parser (`HubTelemetryParser.cs`) and HTTP reader (`HttpTelemetryReader.cs`) |
| `src/VirtualTCU.Input/` | Universal wheel profiles, validator, HID/XInput discovery (`WheelConfiguration.cs`), and XInput reader (`XInputWheelReader.cs`) |
| `src/VirtualTCU.Execution/` | Foreground window safety guard (`ForegroundWindowGuard.cs`) and scan-code `SendInput` backend (`ShiftExecution.cs`) |
| `src/VirtualTCU.App/` | Controller loop, WPF Dashboard, optional click-through HUD overlay, diagnostics, and settings store |
| `src/VirtualTCU.Tests/` | 51 automated safety, FSM, telemetry, UI-policy, and wheel-configuration unit tests (`TestRunner.cs`) |
| `config/` | Reference template (`virtualtcu.example.json`). Runtime configuration defaults are created by the application code (`TcuConfig`); `virtualtcu.live.json` is a local reference file and is not required or included publicly |
| `scripts/` | PowerShell launcher (`Run-VirtualTCU.ps1`) and test runner (`Run-Tests.ps1`) |
| `docs/` | Architecture specs, feasibility analysis, hardware/telemetry validation reports, and release plan |
| `prototypes/` | Read-only Phase 2 diagnostic tools used during hardware and telemetry verification |

---

## Features

- **ETS2-Native Sequential Integration:** Operates directly on top of ETS2's actual gearbox (`R`, `N`, `1..N`) with online gear-ratio learning and over-rev downshift protection.
- **Three Driving Modes:**
  - **D (Drive):** Balanced automatic upshift/downshift scheduling with hysteresis and kickdown.
  - **S (Sport):** Higher RPM shift schedule and faster kickdown response.
  - **M (Manual):** Full paddle-controlled sequential shifting with over-rev protection.
- **Safety-First Arming & Interlocks:**
  - Always boots **DISARMED (Telemetry-Only)** — never auto-arms on startup or reconnect.
  - Explicit **LB + RB** hold gesture (`200 ms` simultaneous window, `500 ms` hold) or Dashboard **ARM** button required.
  - Global **ESC / F12** emergency disarm hotkeys + Dashboard **EMERGENCY DISARM** button.
  - Automatic disarm on stale telemetry, paused game, engine off, incompatible shifter mode, wheel disconnect, missed-shift fault, or ETS2 focus loss.
  - Guaranteed key-up scan-code pulses (`Left Shift 0x2A`, `Left Ctrl 0x1D`) with strict foreground verification (`eurotrucks2.exe`).
- **Single-Dashboard UI + Optional In-Game HUD:**
  - Always launches with the full WPF Dashboard.
  - Single **`Enable in-game HUD`** checkbox (default off, persisted) automatically shows a compact, non-activating, click-through overlay when `eurotrucks2.exe` is in the foreground and hides it when focus leaves ETS2.
  - Process-wide WPF `SoftwareOnly` rendering + coalesced latest-state UI updates prevent freezes under ETS2 Borderless Windowed DX11.
- **Universal Wheel Configuration:** Built-in device discovery, interactive control capture, axis inversion, deadzone/calibration tuning, live input testing, profile validation, and JSON Save/Load/Import/Export.

---

## Supported Input APIs & Hardware Verification

### Explicitly Verified Hardware
- **Rampage V900-S** (XInput Mode, Slot `0`, USB `VID 0x11FF`, `PID 0x0511`)
  - Physically bench-tested: `RT` (Accelerator, 0–255), `LT` (Brake, 0–255), simultaneous `LT + RT` verified, `LB` / `RB` single rising-edge verified, zero resting noise. Included as the default verified profile.

### Input API Support & Limitations
| API | Status | Details |
|---|---|---|
| **XInput (`xinput1_4.dll`)** | **Supported** | Up to 4 controller slots, triggers, thumbsticks, and 14 buttons. Any XInput-compatible wheel/controller can be mapped via Universal Wheel Configuration, though non-Rampage V900-S hardware is explicitly marked `DETECTED (UNVERIFIED)` until tested. |
| **Win32 Raw Input HID** | **Discovery Only** | Used to read USB VID/PID and device names. |
| **DirectInput-Only Wheels** | **Not Yet Supported** | Pure DirectInput wheels without an XInput mode (e.g., Logitech G29/G920/G923, Thrustmaster T150/T300/T248, Fanatec, Moza) are **not** polled for axes/buttons yet. Do not assume compatibility with unverified wheels. |

---

## Prerequisites & ETS2 Setup

### 1. Install the ETS2 Telemetry Plugin (Read-Only, Reversible)
Virtual TCU reads local JSON telemetry from **Badgers SCS Telemetry Hub (`v0.1.3`, Windows x64)**:
1. Download the official `v0.1.3` Windows x64 release of `scs_telemetry_hub.dll` (MIT License).
2. Verify SHA-256: `357B97ADAFA8A3F9648E155FA4B07BBA43A4D610D3E15B229D2CAC102A817371`.
3. Copy `scs_telemetry_hub.dll` into:
   ```text
   <ETS2_INSTALL_DIR>\bin\win_x64\plugins\scs_telemetry_hub.dll
   ```
   *(Coexists cleanly with `TruckyTelemetry.dll`. To uninstall, simply delete `scs_telemetry_hub.dll`.)*
4. Launch ETS2 and confirm telemetry is reachable at `http://127.0.0.1:38471/snapshot`.

### 2. Configure ETS2 Controls & Display (Manual — Never Modified Automatically)
- **Transmission:** Set ETS2 transmission type to **Sequential**.
- **Keyboard Shift Bindings:**
  - **Shift Up:** `Left Shift` (`0x2A`)
  - **Shift Down:** `Left Ctrl` (`0x1D`)
- **Wheel Paddles:** Unbind your wheel's `LB` and `RB` paddles from ETS2's in-game shift bindings so Virtual TCU has exclusive control of shift requests.
- **Display Mode (if using the optional HUD):** Run ETS2 in **Borderless Windowed** or **Windowed** mode. Exclusive Fullscreen prevents third-party WPF overlays from rendering on top of ETS2.

---

## Running Virtual TCU & Using the Dashboard / HUD

### Quick Start (Windows 10/11 x64 — No SDK Required)
Run in **Dry-Run Mode** (recommended for first-time testing — logs shift decisions without sending keys to ETS2):
```powershell
powershell.exe -STA -ExecutionPolicy Bypass -File .\scripts\Run-VirtualTCU.ps1 -DryRun
```

Run in **Live Mode** (still starts **DISARMED** until you explicitly arm):
```powershell
powershell.exe -STA -ExecutionPolicy Bypass -File .\scripts\Run-VirtualTCU.ps1
```

### Dashboard & Optional In-Game HUD
1. On startup, Virtual TCU opens the main **Dashboard** in **TELEMETRY-ONLY (DISARMED)** state.
2. Check **`Enable in-game HUD`** if you want the compact status overlay to appear automatically whenever `eurotrucks2.exe` is focused (and hide automatically when you switch windows).
3. Select **D**, **S**, or **M**, then hold **LB + RB** for `500 ms` (or click **ARM**) to activate.
4. Press **ESC**, **F12**, or **EMERGENCY DISARM** at any time to immediately disarm.

### Universal Wheel Configuration Guide
1. Open the **`Universal Wheel Configuration`** tab in the Dashboard.
2. Click **`Refresh Devices`** to list connected XInput slots and USB HID VID/PIDs, then click **`Use Selected Slot`** if needed.
3. Use the dropdowns or click **`Detect...`** next to Accelerator, Brake, Left Paddle, Right Paddle, or optional Mode Button, then press/move the desired control (`ESC` cancels capture).
4. Adjust **Invert**, **Inner/Outer Deadzones**, and **Raw Min/Max** calibration as needed.
5. Verify your pedals and paddles in the **Live Input Testing** panel (safe — never sends game input).
6. Check the green **Profile Valid** banner, then click **`Apply Profile`** or **`Save`** (`Reset (Rampage V900-S)`, `Load`, `Import JSON`, and `Export JSON` are also available).

---

## Build & Automated Testing

### Run All 51 Automated Tests (Zero Live Game Input)
```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\Run-Tests.ps1
```
All 51 unit tests compile the complete C# codebase and validate config safety, telemetry parsing, input debouncing, universal wheel profiles, arming gestures, ETS2-native `N/R/Forward` transitions, DCT scheduling, foreground guards, overlay styles, HUD policies, and freeze diagnostics without dispatching any live OS keyboard input.

### .NET 8 Project File
A standard .NET 8 WPF project file is provided at `src/VirtualTCU.App/VirtualTCU.App.csproj`. All C# sources maintain dual compatibility with both Windows PowerShell compilation and `.NET 8` SDK builds.

---

## Known Limitations

- **Windows Only:** Relies on Win32 `SendInput`, `GetForegroundWindow`, `xinput1_4.dll`, and WPF.
- **Exclusive Fullscreen:** Optional in-game HUD requires ETS2 in **Borderless Windowed** or **Windowed** mode.
- **DirectInput-Only Wheels:** Not yet supported for axis/button polling (XInput wheels/controllers only).
- **TruckersMP Compatibility:** Virtual TCU has been successfully tested by the project developer in TruckersMP. It uses only the standard read-only SCS telemetry interface and standard Windows keyboard input simulation (`SendInput`), without memory writing, DLL hooking, or anti-cheat bypasses. Universal compatibility across every TruckersMP version or configuration is not claimed.
- **Single-Slot Profiles:** Dual-device split setups (wheel + separate USB pedal set on another controller slot) are not yet supported.

---

## License & Third-Party Notices

- Licensed under the **MIT License** — see [LICENSE](LICENSE).
- Third-party runtime dependency details (Badgers SCS Telemetry Hub `v0.1.3`) are documented in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
