# Virtual TCU — Phase 1: System Architecture Specification

**Project:** Virtual TCU (External Transmission Control System for Euro Truck Simulator 2)
**Document Version:** 0.1
**Phase:** Phase 1 — Architecture Design
**Companion Documents:**
- [FEASIBILITY_REPORT.md](FEASIBILITY_REPORT.md)
- [INPUT_SYSTEM.md](INPUT_SYSTEM.md)
- [TELEMETRY_SYSTEM.md](TELEMETRY_SYSTEM.md)
- [TRANSMISSION_LOGIC.md](TRANSMISSION_LOGIC.md)
- [VEHICLE_COMPATIBILITY.md](VEHICLE_COMPATIBILITY.md)
- [FAILURE_HANDLING.md](FAILURE_HANDLING.md)

---

## 1. High-Level System Architecture

Virtual TCU is architected as a **two-process, strictly decoupled, event-and-tick-driven control system**:

1. **In-Process Native Bridge (`VirtualTCU.ScsPlugin.dll` — C++17):** Loaded by `eurotrucks2.exe`. Implements the official SCS Telemetry SDK (outbound vehicle/game state) and SCS Input SDK (inbound virtual shift buttons). Communicates with the external application via lock-free Windows Named Shared Memory. Contains **zero** transmission logic.
2. **External Virtual TCU Application (`VirtualTCU.App` — C# / .NET 8):** Runs independently outside ETS2. Houses all hardware input processing, telemetry validation, deterministic TCU decision-making, shift execution & verification, vehicle profile management, structured logging, and the live WPF dashboard.

```mermaid
flowchart LR
    subgraph Hardware["Physical Hardware"]
        Wheel["Rampage V900-S<br/>(XInput Mode)"]
    end

    subgraph ExternalApp["Virtual TCU Application (.NET 8 / C#)"]
        IM["Input Manager<br/>(IInputProvider / XInput)"]
        TM["Telemetry Manager<br/>(Shared Memory Reader)"]
        PM["Vehicle Profile Manager<br/>(JSON Profiles)"]
        TCU["Transmission Control Unit<br/>(Deterministic FSM Core)"]
        SEA["Shift Execution Adapter<br/>(IShiftExecutor)"]
        UI["Desktop Dashboard<br/>(WPF MVVM, 25 Hz)"]
        LOG["Structured Logger &<br/>Flight Recorder (Serilog)"]

        IM -->|"NormalizedInputSnapshot"| TCU
        TM -->|"ValidatedTelemetrySnapshot"| TCU
        PM -->|"ActiveVehicleProfile"| TCU
        TCU -->|"ShiftCommand"| SEA
        TM -->|"Gear Feedback"| SEA
        SEA -->|"ExecutionStatus"| TCU
        TCU -.->|"Read-Only UI Snapshot"| UI
        UI -->|"Mode / Tuning Commands"| TCU
        TCU -.-> LOG
        SEA -.-> LOG
    end

    subgraph ETS2["Euro Truck Simulator 2 (eurotrucks2.exe)"]
        Plugin["VirtualTCU.ScsPlugin.dll<br/>(SCS Telemetry + Input SDK)"]
        Sim["ETS2 Sequential Gearbox<br/>(shifter.type = manual)"]
        Plugin <--> Sim
    end

    Wheel -->|"XInputGetState (200 Hz)"| IM
    Plugin -->|"MMF: Local\\VirtualTCU_Telemetry"| TM
    SEA -->|"Primary: MMF Local\\VirtualTCU_Input"| Plugin
    SEA -.->|"Fallback: Win32 SendInput (Scancodes)"| Sim
```

---

## 2. Module Boundaries & Solution Structure

To enforce strict separation of concerns and ensure the TCU core is 100% unit-testable without hardware or ETS2 running, the solution is divided into independent projects:

| Project / Module | Language | Dependencies | Responsibility |
| :--- | :--- | :--- | :--- |
| `VirtualTCU.ScsPlugin` | C++17 | Official SCS Telemetry & Input SDK headers | In-process DLL bridging ETS2 telemetry and virtual sequential shift inputs over Named Shared Memory. |
| `VirtualTCU.Core` | C# (.NET 8) | *None* (Pure domain logic) | Deterministic TCU state machine, D/S/M shift maps, kickdown engine, gear preselection, RPM protection, immutable state snapshots, interfaces (`IInputProvider`, `ITelemetryProvider`, `IShiftExecutor`). |
| `VirtualTCU.Input` | C# (.NET 8) | `VirtualTCU.Core`, Win32 (`XInput1_4.dll`, `SetupAPI`) | Hardware detection, Rampage V900-S XInput reader, pedal calibration, deadzones, low-pass filtering, throttle derivative calculation, paddle edge detection. |
| `VirtualTCU.Telemetry` | C# (.NET 8) | `VirtualTCU.Core`, `System.IO.MemoryMappedFiles` | Shared-memory reader, sequence/staleness watchdog, lifecycle tracking, idle RPM estimator, vehicle change detector. |
| `VirtualTCU.Execution` | C# (.NET 8) | `VirtualTCU.Core`, Win32 (`user32.dll`) | `ScsInputShiftExecutor` (primary), `SendInputScancodeExecutor` (fallback), pulse shaping, closed-loop gear verification, retry/fault management. |
| `VirtualTCU.Profiles` | C# (.NET 8) | `VirtualTCU.Core`, `System.Text.Json` | Capability-based vehicle matching, JSON profile persistence, generic fallback generator. |
| `VirtualTCU.App` | C# (.NET 8 WPF) | All C# modules, `Serilog` | Application host, composition root, control-loop scheduler, live MVVM dashboard, configuration UI. |
| `VirtualTCU.Tests` | C# (.NET 8 xUnit) | `VirtualTCU.Core`, `VirtualTCU.Profiles`, `VirtualTCU.Execution` | Deterministic replay tests, kickdown math verification, fail-safe state transitions, shift verification unit tests. |

**Strict Dependency Rule:** `VirtualTCU.Core` **never** references Win32, XInput, WPF, or SCS SDK memory layouts. Every external dependency is injected via interfaces.

---

## 3. Threading, Timing & Concurrency Model

A core design requirement is **non-blocking telemetry processing, responsive pedal reading, deterministic TCU evaluation, and zero UI stutter**.

| Thread / Loop | Target Rate | Priority | Mechanism | Responsibility |
| :--- | :---: | :---: | :--- | :--- |
| **Control Loop Thread** (Dedicated `Thread`, non-ThreadPool) | **100 Hz** (10 ms period; configurable up to 200 Hz) | `AboveNormal` | High-resolution `Stopwatch` + hybrid wait (`Thread.Sleep` + short spin) | 1. Poll `IInputProvider` (XInput)<br/>2. Read latest `ITelemetryProvider` snapshot<br/>3. Step `TcuStateMachine.Tick(dt)`<br/>4. Step `ShiftExecutionAdapter.Tick(dt)`<br/>5. Publish immutable `DashboardSnapshot` via `Volatile.Write` |
| **Device Watchdog Thread** | 2 Hz (500 ms) | `Normal` | Background `Task` / Win32 device notification | Detect USB attach/detach and ETS2 process launch/exit without blocking the control loop. |
| **WPF UI Dispatcher Thread** | **25 Hz** (40 ms) | `Normal` | `DispatcherTimer` | Reads the latest `DashboardSnapshot` via `Volatile.Read` and updates observable properties. Sends user UI commands (mode change, tuning change) into a lock-free `ConcurrentQueue<TcuUserCommand>` drained at the start of each Control Loop tick. |
| **Async Logging Sink** | Batched | `BelowNormal` | Serilog Async File Sink | Flushes structured JSON/text diagnostics to disk off the hot path. |

### Zero-Allocation Hot Path Principle
* All per-tick snapshots (`NormalizedInputSnapshot`, `ValidatedTelemetrySnapshot`, `TcuTickOutput`) are `readonly record struct` value types.
* No heap allocations, no locks (`lock`), and no synchronous file I/O occur inside the 100 Hz Control Loop.

---

## 4. Major Architectural Decision Records (ADRs)

### ADR-002: Authoritative Control via ETS2 Sequential Mode
1. **Requirement:** Virtual TCU must be the effective authority over gear selection without fighting ETS2's native automatic gearbox.
2. **Technical Evidence:** ETS2's `"automatic"` and `"arcade"` modes run an internal gearbox AI that continuously overrides gear selection; `gearuphint`/`geardownhint` are advisory only. In `"manual"` (Sequential) mode, ETS2 disables automatic shifting and obeys `gearup`/`geardown` exclusively. SCS Telemetry exposes `shifter.type` (`"manual"`).
3. **Proposed Solution:** Mandate ETS2 Sequential mode and verify `shifter.type == "manual"` via telemetry on every configuration event. Automatically suspend TCU output and warn the user if another mode is active.
4. **Alternative Approaches:** Attempting to counter-shift against Real Automatic mode (rejected: causes severe gear hunting and oscillation); H-Shifter direct gear slot emulation (viable future option for instant multi-gear jumps, but requires binding 16+ gear slots in ETS2 and breaks sequential compatibility required by spec).
5. **Limitations:** User must set ETS2 Transmission to Sequential and unbind Rampage V900-S paddles (`LB`/`RB`) from ETS2's native shift keys.
6. **Testing Strategy:** Verify state machine enters `StandbyIncompatibleGearbox` whenever `shifter.type != "manual"` and resumes only when `shifter.type == "manual"`.

### ADR-003: Shift Execution Backend Strategy & SCS Input API Correction
1. **Requirement:** Reliably issue sequential `ShiftUp` and `ShiftDown` commands with debouncing, cooldown, and telemetry verification without fighting ETS2 or violating SCS SDK threading rules.
2. **Technical Evidence:**
   * **SCS Input API Distinction:** The official SCS Input API (`scs_input_init` / `scs_input_register_device`) is an **in-process custom input-device registration API** (`SCS_INPUT_DEVICE_TYPE_generic` and `SCS_INPUT_DEVICE_TYPE_semantical`), **not** a direct external gear-injection API. Registered virtual inputs still route through ETS2's `controls.sii` / input-mixing pipeline, require a native 64-bit C++ DLL, and **must strictly obey SCS SDK single-thread (main-thread-only) callback rules**—never calling SDK APIs from arbitrary worker threads.
   * **Win32 `SendInput` (`KEYEVENTF_SCANCODE`, `wVk = 0`):** Documented Windows API compatible with DirectInput (`di8.keyboard`) when hardware scan codes and 30–50 ms pulse widths are used; requires ETS2 foreground focus, but requires zero custom DLLs, zero C++ compiler, and zero kernel drivers.
   * **Host Environment Findings (Phase 2):** No MSVC C++ compiler is installed on the target host, and Windows Application Control (WDAC/Smart App Control) blocks unsigned compiled `.exe` binaries—making native C++ plugin deployment a verified risk until tested.
3. **Proposed Solution:** Define an `IShiftExecutor` abstraction where **Win32 `SendInput` (`KEYEVENTF_SCANCODE`)** is the **Phase 2/3 validated baseline backend** (with strict `GetForegroundWindow() == eurotrucks2.exe` fail-safe), while **SCS Input API (`VirtualTCU.ScsPlugin.dll`)** is retained as an **optional, unverified Phase 4+ enhancement** pending native toolchain setup, WDAC/DLL load verification, and experimental latency comparison.
4. **Alternative Approaches:** `vJoy` / `ViGEmBus` virtual HID/gamepad drivers (focus-independent, requires signed third-party kernel driver installation); `PostMessage`/`WM_KEYDOWN` (fails under default `di8.keyboard`).
5. **Limitations:** `SendInput` requires ETS2 foreground focus and dedicated non-conflicting sequential key bindings. SCS Input API requires C++17 build environment and `controls.sii` / device mapping.
6. **Testing Strategy:** Execute `prototypes/TelemetryShiftDiag` against live ETS2 in Sequential mode (`shifter.type == "manual"`) to measure command-to-telemetry latency and verify zero duplicate shifts before Phase 3 Go decision.

### ADR-005: SCS SDK Single-Thread Safety Invariant
1. **Requirement:** Prevent game crashes, race conditions, and undefined behavior in any SCS Telemetry or SCS Input plugin.
2. **Technical Evidence:** Official SCS SDK documentation explicitly states that all SDK APIs are **not thread-safe** and that ETS2 executes all plugin callbacks exclusively on the **game's main thread**. Calling SDK functions from arbitrary worker threads is strictly prohibited.
3. **Proposed Solution:** Any native SCS plugin (`VirtualTCU.ScsPlugin.dll`) must perform **all** SDK interactions exclusively inside game-invoked main-thread callbacks (`frame_start`, `frame_end`, `configuration`, `input_event_callback`). Communication with the external Virtual TCU process must use non-blocking, lock-free shared memory (SeqLock / atomic ring buffer) with zero blocking I/O or mutex waits on the game thread.
4. **Alternative Approaches:** Calling SDK registration/event functions from a plugin background thread (strictly prohibited — causes crashes/UB).
5. **Limitations:** Outbound telemetry and inbound virtual input updates are quantized to ETS2's simulation frame tick.
6. **Testing Strategy:** Static code review + runtime thread-ID assertion (`GetCurrentThreadId() == g_mainThreadId`) inside every SDK call site.

### ADR-004: Decoupled WPF Dashboard Architecture
1. **Requirement:** Provide a live dashboard displaying telemetry, TCU state, and user controls while keeping UI strictly separate from the transmission engine.
2. **Technical Evidence:** WPF on .NET 8 is Windows-native (matching ETS2 + XInput), supports clean MVVM binding, and adds minimal memory/startup overhead.
3. **Proposed Solution:** `VirtualTCU.Core` publishes an immutable `DashboardSnapshot` struct every tick. The WPF UI polls this snapshot at 25 Hz and enqueues user commands via a thread-safe queue.
4. **Alternative Approaches:** Avalonia UI (strong alternative if cross-platform UI styling is later desired; can replace `VirtualTCU.App` without changing any other module).
5. **Limitations:** Windows-only UI (acceptable because XInput and ETS2 Win64 are Windows-only targets).
6. **Testing Strategy:** Verify the TCU control loop runs headlessly at 100 Hz with zero UI attached in automated integration tests.

---

## 5. User Interface Specification (Dashboard & Controls)

The UI is a read-only observer + command issuer over `VirtualTCU.Core`:

* **Live Telemetry & State Display:**
  * Current Vehicle (`Brand + Model` & Matched Profile name)
  * Current Physical Gear / Dashboard Gear / TCU Target Gear / Preselected Gear
  * Engine RPM (numeric + segmented RPM bar with Idle, Upshift, and `rpm.limit` markers)
  * Vehicle Speed (km/h)
  * Accelerator Position (%) & Throttle Rate-of-Change indicator + Brake Position (%)
  * Active Driving Mode (`D` / `S` / `M`)
  * Kickdown Status (`Idle` / `Armed` / `Active` / `Cooldown`)
  * Manual Override Status (`Inactive` / `Active` + remaining timeout countdown)
  * Connection Health Badges: Telemetry (`Connected` / `Paused` / `Stale` / `Disconnected`), Gearbox Mode (`Sequential OK` / `Incompatible`), Input Device (`Rampage V900-S Connected` / `Disconnected`), Shift Execution (`Idle` / `Shifting` / `Verifying` / `Fault`).
* **User Controls:**
  * D / S / M Mode Selector (plus optional wheel-button binding)
  * Kickdown Enable / Disable toggle
  * Shift Aggressiveness slider (scales shift map RPM offset)
  * Shift Timing / Cooldown configuration (ms)
  * Kickdown Threshold (%) & Throttle Rate Sensitivity
  * Manual Override Timeout (seconds)
  * Vehicle Profile selector & per-profile override editor
  * Input Calibration wizard (pedal min/max/deadzone capture)
