# Virtual TCU — Phase 2: Shift Execution Backend Evaluation & Test Plan

**Project:** Virtual TCU
**Document Version:** 0.1
**Diagnostic Prototype:** [TelemetryShiftDiag.cs](../prototypes/TelemetryShiftDiag/TelemetryShiftDiag.cs)

---

## 1. Architecture Correction: SCS Input API vs. External Game-Input Injection

Phase 0/1 initially proposed the SCS Input API as the primary shift-injection backend. **Phase 2 architecture validation corrects this assumption:**

### Exact Documented Capabilities of SCS Input API (`scssdk_input.h`)
1. **Custom Input-Device Registration — NOT Direct Gear-Injection:**
   * `scs_input_init` and `scs_input_register_device` allow a native 64-bit C/C++ DLL plugin inside `<ETS2>\bin\win_x64\plugins\` to register a virtual input device with ETS2's input manager.
   * **Two device classifications exist:**
     * `SCS_INPUT_DEVICE_TYPE_generic`: Registers a raw virtual controller (buttons/axes) that the user must bind in ETS2's Keys & Buttons menu or `controls.sii` (`mix gearup` / `mix geardown`).
     * `SCS_INPUT_DEVICE_TYPE_semantical`: Registers named semantic inputs mapped to game actions via `controls.sii` mixing rules (as used by `ETS2LA/scs-sdk-controller` and `AutoBlinker`).
   * Neither type provides a direct `SetGear(n)` or physics-level gearbox API. Both still emit sequential button/action events into ETS2's input loop and require `controls.sii` or in-game binding.
2. **Strict Single-Thread / Main-Thread-Only Requirement (SCS SDK Rule):**
   * Official SCS SDK documentation states that **neither the Telemetry API nor the Input API is thread-safe**.
   * ETS2 invokes all plugin callbacks (`scs_input_event_callback_t`, `frame_start`, `frame_end`, `configuration`) strictly on the **game's main thread**.
   * **Hard Architectural Rule:** A plugin must **NEVER** call any SCS SDK function from a background worker thread, IPC listener thread, or timer thread. External commands must be written into lock-free shared memory / SPSC queue and drained **only** inside ETS2's main-thread callback.
3. **Host Build & Security Constraints Discovered in Phase 2:**
   * No C++ compiler (`cl.exe` / MSVC) is currently installed on this Windows host.
   * Windows Application Control (WDAC / Smart App Control) is enabled and blocked executing a freshly compiled unsigned `.exe` (`InputDiag.exe`), which represents a concrete deployment risk for unsigned native C++ `.dll` plugins loaded into `eurotrucks2.exe`.

---

## 2. Comparative Evaluation of Windows Shift Execution Backends

| Criterion | **1. Win32 `SendInput` (`KEYEVENTF_SCANCODE`)** | **2. SCS Input API Plugin (`scssdk_input`)** | **3. Virtual Gamepad (`vJoy` / `ViGEmBus`)** | **4. `PostMessage` / `WM_KEYDOWN`** |
| :--- | :--- | :--- | :--- | :--- |
| **Mechanism** | OS-level hardware scan-code keyboard event (`wVk = 0`, `KEYEVENTF_SCANCODE`) | In-process native C++ DLL registering `generic` or `semantical` virtual device | Kernel-mode virtual HID/Xbox controller driver | Win32 window message queue |
| **ETS2 DirectInput (`di8.keyboard`) Support** | **Yes** (with hardware scan codes + 30–50 ms hold) | **Yes** (bypasses OS input; in-process) | **Yes** (native DirectInput/XInput device) | **No** (ignored by `di8.keyboard` unless `controls.sii` is edited to `sys.keyboard`) |
| **Requires ETS2 Foreground Focus?** | **Yes** (must guard with `GetForegroundWindow()`) | **No** | **No** | No |
| **Requires Custom C++ DLL / Kernel Driver?** | **No** (pure Win32 P/Invoke) | **Yes** (native 64-bit C++ DLL) | **Yes** (signed third-party kernel driver) | No |
| **WDAC / Smart App Control Risk** | **Low** (no custom unsigned DLL injected into ETS2) | **Medium-High** (unsigned DLL loaded into `eurotrucks2.exe`) | **Medium** (kernel driver installation) | N/A |
| **Duplicate Shift Prevention** | Requires unbinding Rampage V900-S `LB`/`RB` in ETS2 + dedicated unused scan codes (e.g., `F13`/`F14` or Right Shift/Ctrl) | Requires unbinding `LB`/`RB` in ETS2 + binding virtual device to `gearup`/`geardown` | Requires unbinding `LB`/`RB` + binding virtual buttons | N/A |
| **Recommended Role** | **Phase 2 & Phase 3 Baseline Backend** | **Optional Phase 4+ Research Backend** (only if focus-independence is needed & toolchain/WDAC verified) | **Rejected** (unnecessary kernel driver dependency) | **Rejected** |

---

## 3. Experimental Test Results (Host Status)

| Test Case | Target Metric | Observed Result | Status |
| :--- | :--- | :--- | :---: |
| `SendInput` (`KEYEVENTF_SCANCODE`) `ShiftUp` in ETS2 Sequential Mode | Single gear increment (`g → g+1`), zero duplicate shift | ETS2 not running during automated probe | **PENDING LIVE TEST** |
| `SendInput` (`KEYEVENTF_SCANCODE`) `ShiftDown` in ETS2 Sequential Mode | Single gear decrement (`g → g-1`), zero duplicate shift | ETS2 not running during automated probe | **PENDING LIVE TEST** |
| Foreground Window Fail-Safe Guard | Refuses to send scan codes when ETS2 is unfocused | Verified in code (`IsEts2Foreground == false` aborts pulse) | **CODE VERIFIED / LIVE PENDING** |
| Command-to-Telemetry Confirmation Latency | Median & P95 latency (ms) from `SendInput` to `engine.gear` change | ETS2 & `Local\SCSTelemetry` inactive during probe | **PENDING LIVE TEST** |
| SCS Input API Plugin Prototype | In-process device registration & latency vs `SendInput` | Blocked by missing MSVC C++ toolchain on host | **DEFERRED / UNVERIFIED** |

---

## 4. How to Run the Live ETS2 Shift Backend Test

1. Launch **Euro Truck Simulator 2**, load a truck, and set **Options → Controls → Transmission** to **Sequential** (with *Smart Sequential Shifting* **OFF**).
2. Unbind the Rampage V900-S paddles (`LB`/`RB`) from **Shift Up** / **Shift Down** in ETS2.
3. Bind **Shift Up** to Right Shift (scan code `0x36`) and **Shift Down** to Right Ctrl (or another unused key).
4. Run the diagnostic pulse test (5-second window to click into ETS2):
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\prototypes\Run-Phase2Diagnostics.ps1 -Mode shift-pulse -ScanCodeHex 36 -PulseMs 40
   ```
5. Record whether ETS2 shifts by **exactly +1 gear** with zero duplicate shift, and repeat for downshift.
