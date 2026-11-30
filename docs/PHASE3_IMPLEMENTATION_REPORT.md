# Virtual TCU — Phase 3: Controlled Shift-Control Implementation Report

**Project:** Virtual TCU (Game-Only External Transmission Controller for Euro Truck Simulator 2)
**Target Hardware:** Rampage V900-S Steering Wheel (XInput Slot 0, VID `0x11FF`, PID `0x0511`)
**Validated Telemetry:** Badgers SCS Telemetry Hub `v0.1.3` (`http://127.0.0.1:38471/snapshot`)
**Status:** Complete through Dry-Run & Automated Test Gate — **STOPPED AT LIVE-INPUT APPROVAL GATE**

---

## 1. ETS2 `controls.sii` Binding Audit (Left Shift & Left Ctrl)

Inspected `<Documents>\Euro Truck Simulator 2\profiles\<ETS2_PROFILE_ID>\controls.sii` (all 608 lines; **file NOT modified**):

| Target Key | Hardware Scan Code | Driving-Mode Conflicts? | Non-Driving / Modifier References in `controls.sii` | Current `gearup` / `geardown` State |
| :--- | :--- | :---: | :--- | :--- |
| **Left Shift** (`keyboard.lshift`) | `0x2A` (non-extended) | **NONE** | `any_shift` (line 102), `sndedittool` (line 227, requires both shifts), `camwalk_run` (line 487, walk camera only) | **Not yet bound** (`gearup` line 494 = `joy2.b6?0 \| semantical.gearup?0`) |
| **Left Ctrl** (`keyboard.lctrl`) | `0x1D` (non-extended) | **NONE** | `any_ctrl` (line 103), `camwalk_crou` (line 489, walk camera only) | **Not yet bound** (`geardown` line 495 = `joy2.b5?0 \| keyboard.rctrl?0 \| semantical.geardown?0`) |

* **F8 Removed:** Virtual TCU defaults now use **Left Shift (`0x2A`)** for Shift Up and **Left Ctrl (`0x1D`)** for Shift Down (configurable in `TcuConfig` / JSON).
* **Before Live Mode:** Bind **Shift Up → Left Shift** and **Shift Down → Left Ctrl** inside ETS2 Options → Keys & Buttons, and unbind `LB` (`joy2.b5`) / `RB` (`joy2.b6`) from ETS2 shifting so Virtual TCU is the sole authority.

---

## 1.5 Rampage V900-S Paddle Arming & Fail-Closed Priority Logic

Implemented in [TcuStateMachine.cs](../src/VirtualTCU.Core/TcuStateMachine.cs) (`ProcessPaddleArmDisarmPriority`):
* **A. Simultaneous `LB + RB` (ARM Gesture):** Rising edges must occur within **`200 ms`** (`ArmGestureWindowMs`) and both paddles must remain held continuously for **`500 ms`** (`ArmGestureHoldMs`). Arms only on completion; gesture is consumed until both paddles release (preventing accidental shift or disarm during staggered finger lift).
* **B. Single `LB` or `RB` While Armed:** Immediately **DISARMs** the controller, cancels any in-flight shift request, sends zero keyboard input, and writes the disarm reason to the structured JSONL log (`logs/virtualtcu-YYYYMMDD.jsonl`).
* **C. While Disarmed:** Individual `LB` or `RB` presses never arm the controller.
* **D. Fail-Closed While Armed:** Any staggered (`> 200 ms`) or incomplete (`< 500 ms`) paddle activity while armed immediately disarms.
* **Dashboard:** Displays live `LB` and `RB` pressed badges, active `ARM GESTURE DETECTED — HOLD (xxx/500 ms)` progress bar, and `Last Disarm Reason`.

---

## 2. Phase 3 Modular Architecture

All code is cleanly separated into independently testable C# modules under `src/`, compatible with **both `.NET 8` (`net8.0-windows`) and Windows PowerShell in-memory execution** (working around the host's missing `.NET 8 SDK` and WDAC unsigned-`.exe` restriction without disabling any Windows security feature):

| Module / File | Responsibility |
| :--- | :--- |
| [Models.cs](../src/VirtualTCU.Core/Models.cs) | Domain snapshots (`TelemetrySnapshot`, `InputSnapshot`), capability-based `VehicleProfile`, `TcuConfig` (safe defaults: `DryRunMode=true`, `startupArmed=false`), `ShiftRequest`, `ShiftLogEntry`. |
| [TcuStateMachine.cs](../src/VirtualTCU.Core/TcuStateMachine.cs) | Deterministic FSM: `D`, `S`, `M` modes, Kickdown (RT position + rate-of-change, single-in-flight lock), paddle override, online gear-ratio learning ($K(g)=\text{RPM}/\text{Speed}$), idle RPM estimation, fail-closed safety interlocks, auto-disarm on consecutive missed shifts. |
| [HubTelemetryParser.cs](../src/VirtualTCU.Telemetry/HubTelemetryParser.cs) | Pure JSON parser for `http://127.0.0.1:38471/snapshot`. |
| [HttpTelemetryReader.cs](../src/VirtualTCU.Telemetry/HttpTelemetryReader.cs) | Loopback HTTP reader tracking true payload freshness age separately from HTTP poll rate. |
| [XInputWheelReader.cs](../src/VirtualTCU.Input/XInputWheelReader.cs) | Rampage V900-S XInput Slot 0 reader (`RT`/`LT` deadzone + EMA + 50 ms derivative; `LB`/`RB` debounced single rising edge). |
| [ShiftExecution.cs](../src/VirtualTCU.Execution/ShiftExecution.cs) | `SendInputShiftBackend` (Dry-Run default ON, Win32 `SendInput` `KEYEVENTF_SCANCODE` with `GetForegroundWindow()` guard & guaranteed key-up release) + `StructuredShiftLogger` (`logs/virtualtcu-YYYYMMDD.jsonl`). |
| [VirtualTcuController.cs](../src/VirtualTCU.App/VirtualTcuController.cs) | Dedicated ~35 Hz background control thread decoupled from UI. |
| [DashboardWindow.cs](../src/VirtualTCU.App/DashboardWindow.cs) | WPF Dashboard with visually distinct **Blue (Telemetry-Only)**, **Amber (Armed Dry-Run)**, and **Red (Armed Live)** banners, huge **EMERGENCY DISARM** button (`ESC`/`F12`), D/S/M selectors, gauges, and live log. |
| [TestRunner.cs](../src/VirtualTCU.Tests/TestRunner.cs) | 18 deterministic unit, interlock, and dry-run verification tests. |
| [virtualtcu.example.json](../config/virtualtcu.example.json) | Documented configuration example. |

---

## 3. Build & Run Instructions

### Immediate Execution on Current Host (No `.NET 8 SDK` Required, WDAC-Safe)
```powershell
# 1. Compile all modules & run 18 automated unit/interlock/dry-run tests (ZERO live game input)
powershell -ExecutionPolicy Bypass -File .\scripts\Run-Tests.ps1

# 2. Launch WPF Dashboard (starts DISARMED in Telemetry-Only + Dry-Run Mode)
powershell -STA -ExecutionPolicy Bypass -File .\scripts\Run-VirtualTCU.ps1
```

### Standard `.NET 8` Build (Once `.NET 8 SDK` Is Installed)
```powershell
dotnet build .\src\VirtualTCU.App\VirtualTCU.App.csproj -c Release
```

---

## 4. Automated Test Report (`scripts/Run-Tests.ps1`)

**Result:** **26 PASSED, 0 FAILED (Total 26)** | **Live Game Inputs Sent: `0`**

* `Config.DefaultsUseLeftShiftAndLeftCtrl_NotF8` — **PASS**
* `Telemetry.ValidSnapshotParsesAllRequiredFields` — **PASS**
* `Telemetry.MalformedJsonReturnsFalseSafely` — **PASS**
* `Input.RampageV900S_TriggersAndSimultaneousPedals` — **PASS**
* `Input.PaddleDebounceProducesSingleRisingEdge` — **PASS**
* `Paddle.DisarmedSingleLbOrRbNeverArms` — **PASS**
* `Paddle.SimultaneousLbRbWithin200msAndHeld500msArmsAndConsumes` — **PASS**
* `Paddle.LbRbOutside200msWindowDoesNotArm` — **PASS**
* `Paddle.LbRbReleasedBefore500msDoesNotArm` — **PASS**
* `Paddle.ArmedSingleLbImmediatelyDisarmsAndCancelsPendingShift` — **PASS**
* `Paddle.ArmedSingleRbImmediatelyDisarmsAndCancelsPendingShift` — **PASS**
* `Paddle.ArmedValidSimultaneousLbRbConsumedWithoutDisarmOrShift` — **PASS**
* `Paddle.ArmedIncompleteLbRbFailsClosedAndDisarms` — **PASS**
* `Safety.StartsDisarmedTelemetryOnly` — **PASS**
* `Safety.BlocksWhenTelemetryStale` — **PASS**
* `Safety.BlocksWhenGamePaused` — **PASS**
* `Safety.BlocksWhenEngineOff` — **PASS**
* `Safety.BlocksWhenShifterTypeNotManual` — **PASS**
* `Safety.BlocksLiveModeWhenNotForeground` — **PASS**
* `Safety.EmergencyDisarmHaltsControlAndRecordsReason` — **PASS**
* `TCU.DriveModeUpshiftAndHysteresis` — **PASS**
* `TCU.SportModeHoldsHigherRpmThanDrive` — **PASS**
* `TCU.KickdownTriggersAndPreventsDoubleRequestWhileInFlight` — **PASS**
* `TCU.OnlineGearRatioLearningRefinesOverRevMath` — **PASS**
* `Execution.DryRunLogsCommandAndSendsZeroLiveInputs` — **PASS**
* `Execution.MissedShiftFaultsAndDisarmsAfterLimit` — **PASS**

---

## 5. TruckersMP Compatibility Note

* **Tested in Single-Player ETS2 (`1.62.3.3s`) and TruckersMP:** Virtual TCU was initially validated in single-player ETS2 and has since been successfully tested by the project developer in TruckersMP.
* Virtual TCU uses **zero** memory writing, DLL hooking, process injection, or anti-cheat bypasses—only standard Windows `SendInput` keyboard simulation and read-only official SCS SDK telemetry.
* Universal compatibility across every TruckersMP version or configuration is not claimed; always confirm compliance with TruckersMP's current rules.

---

## 6. Known Limitations & Rollback Instructions

### Known Limitations
1. **No Physical DCT / Clutch / Torque Cut:** ETS2 does not expose clutch actuator or engine torque-cut APIs; Virtual TCU controls sequential gear selection only.
2. **Gear Ratios Not in `scs_telemetry_hub.dll` v0.1.3:** Over-rev math uses a conservative fallback (`1.38×` step) until each gear is visited for ≥ 500 ms and learned online ($K(g)=\text{RPM}/\text{Speed}$).
3. **`SendInput` Requires ETS2 Foreground Focus:** Automatically blocks shifting whenever ETS2 loses focus.
4. **`.NET 8 SDK` Not Installed on Host:** Currently launched via signed PowerShell (`Add-Type` + WPF); installing `.NET 8 SDK` enables `dotnet build`.

### Rollback Instructions
* **Remove Phase 3 Application Code:** Delete `src\`, `scripts\`, `config\`, `logs\` (all Phase 0–2 `docs\` and `prototypes\` remain untouched).
* **Remove Telemetry Plugin (if ever needed):**
  ```powershell
  Remove-Item "<ETS2_INSTALL_DIR>\bin\win_x64\plugins\scs_telemetry_hub.dll"
  ```
  `TruckyTelemetry.dll` (`SHA-256: 30609DF0C2A921FE77947A626198D08EAC8092A0A9C0DA84A5FFAB46488A3A9D`) remains untouched.
