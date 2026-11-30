# Virtual TCU — Phase 0: Technical Feasibility Report

**Project:** Virtual TCU (External Transmission Control System for Euro Truck Simulator 2)
**Document Version:** 0.1
**Phase:** Phase 0 — Technical Feasibility (Research Only)
**Target Hardware:** Rampage V900-S Steering Wheel (XInput Mode)
**Target Simulator:** Euro Truck Simulator 2 (ETS2, 64-bit Windows)

---

## 1. Executive Verdict — Critical Feasibility Question

> **Critical Question:** *Can an external application reliably read Rampage V900-S inputs, monitor ETS2 telemetry, and issue sequential gear commands without fighting the game's native transmission controller?*

### Verdict: **FEASIBLE (Conditional on Configuration & Phase 2 Bench Validation)**

An external Virtual Transmission Control Unit (Virtual TCU) for Euro Truck Simulator 2 is **technically feasible** without modifying the ETS2 physics engine or game binaries, **provided four architectural invariants are enforced**:

1. **ETS2 Must Run in Sequential Transmission Mode (`shifter.type == "manual"`):** In ETS2's *Real Automatic* (`"automatic"`) or *Simple Automatic* (`"arcade"`) modes, the game's internal gearbox AI continuously overrides gear selection and will fight any external controller. In *Sequential* mode (`"manual"`), ETS2's automatic shifting logic is completely disabled and the simulation strictly obeys sequential `gearup` / `geardown` commands. Crucially, the official SCS Telemetry SDK exposes `shifter.type` via configuration events, allowing Virtual TCU to **programmatically verify** that ETS2 is in Sequential mode and refuse automatic engagement if it is not.
2. **Paddle Inputs Must Be Decoupled from ETS2 Native Shift Bindings:** Because Rampage V900-S paddles report as XInput `LB`/`RB`, binding `LB`/`RB` directly to `gearup`/`geardown` inside ETS2 would cause double-shifts and bypass TCU RPM protection. `LB`/`RB` must remain unbound in ETS2; Virtual TCU reads `LB`/`RB` via XInput and acts as the **sole authority** issuing `gearup`/`geardown` commands to ETS2.
3. **Authoritative Telemetry Verification Loop:** The official SCS Telemetry SDK exposes engine RPM, maximum RPM (`rpm.limit`), vehicle speed, physical gear, dashboard gear, forward/reverse gear counts, per-gear ratios (`forward.ratio`, `reverse.ratio`), differential ratio (`differential.ratio`), pedal inputs, effective throttle/brake/clutch, engine state, and pause state. Every shift issued by Virtual TCU can be closed-loop verified against telemetry.
4. **Reliable Shift Injection via SCS Input SDK (Primary) with Scan-Code `SendInput` (Fallback):** The official SCS SDK includes an Input API (`scs_input_init` / virtual input devices) capable of registering a dedicated semantic/virtual device directly inside ETS2's input loop—eliminating window-focus fragility and kernel-driver dependencies. Win32 `SendInput` with `KEYEVENTF_SCANCODE` serves as a zero-plugin fallback for rapid prototyping.

### Summary of Feasibility Status by Area

| Area | Feasibility | Verification Status | Key Constraint / Risk |
| :--- | :---: | :--- | :--- |
| ETS2 Telemetry Access (SCS SDK) | **High** | Verified (Official SDK Docs) | `idle_rpm` and torque curves are **not** exported; must be estimated/profiled. |
| Native Gearbox Authority (No Fighting) | **High** | Verified (ETS2 Sequential Mode + `shifter.type`) | Requires user to select Sequential mode in ETS2; enforced via telemetry check. |
| Sequential Shift Command Execution | **High** | Verified (SCS Input SDK & `SendInput` Scancodes) | SCS Input SDK requires a thin native C++ plugin DLL in ETS2's `plugins/` folder. |
| Rampage V900-S XInput Reading | **Medium-High** | Partially Verified (Manual) / **Bench Test Required** | Exact VID/PID, pedal linearity/noise, simultaneous Gas+Brake behavior, and `PR` state must be verified on physical hardware in Phase 2. |
| Aggressive DCT Logic & Kickdown | **High** | Verified (Ratio math + Closed-loop telemetry) | Shift speed is bounded by ETS2's internal gearbox transition latency. |
| Torque Interruption Approximation | **Low-Medium** | **Unverified / Experimental** | ETS2 does not expose direct clutch/torque control; throttle-dip via SCS Input SDK may conflict with physical pedal axis unless properly mixed. |

---

## 2. Official SCS Telemetry SDK Analysis

### 2.1 SDK Architecture & Transport
* **Source:** Official SCS Modding Wiki — *Documentation/Engine/SDK/Telemetry* (`scssdk_telemetry.h`, `scssdk_telemetry_truck_common_channels.h`, `scssdk_telemetry_common_configs.h`).
* **Mechanism:** ETS2 loads native 64-bit DLL plugins from `<ETS2_Install_Dir>\bin\win_x64\plugins\`. The plugin registers event callbacks (`frame_start`, `frame_end`, `paused`, `started`, `configuration`) and channel callbacks (`register_for_channel`).
* **External Process Bridge:** Because Virtual TCU runs as an external .NET desktop application, a lightweight native C++ telemetry plugin publishes a lock-free / double-buffered snapshot to Windows Named Shared Memory (e.g., `Local\VirtualTCU_Telemetry` or compatible with the widely used community plugin `RenCloud/scs-sdk-plugin` at `Local\SCSTelemetry` for Phase 2 prototyping).

### 2.2 Telemetry Field Availability Matrix

Every required field from the project specification is classified below as **Directly Available**, **Estimated / Derived**, or **Unavailable**. No unavailable SDK fields are fabricated.

| Required Parameter | SDK Availability | Official SDK Channel / Attribute | Data Type & Unit | Notes / Estimation Method |
| :--- | :--- | :--- | :--- | :--- |
| **Engine RPM** | **Directly Available** | `truck.engine.rpm` (`SCS_TELEMETRY_TRUCK_CHANNEL_engine_rpm`) | `float` (RPM) | Updated every simulation frame. |
| **Engine Max RPM** | **Directly Available** | `rpm.limit` (`SCS_TELEMETRY_CONFIG_ATTRIBUTE_rpm_limit`) | `float` (RPM) | Sent via `configuration` event (`truck` config). |
| **Engine Idle RPM** | **Not Available** | *None in standard SCS SDK* | N/A | Defined in game `.sii` engine files (`rpm_idle`), not exported by SDK. **Must be estimated** at runtime (EMA of `engine.rpm` when `engine.enabled == true`, `gear == 0`, `speed < 0.2 m/s`, `input.throttle < 0.02`) and/or configured per vehicle profile (default fallback: 550–650 RPM). |
| **Vehicle Speed** | **Directly Available** | `truck.speed` (`SCS_TELEMETRY_TRUCK_CHANNEL_speed`) | `float` (m/s) | Signed longitudinal speed; convert to km/h via `× 3.6`. |
| **Current Physical Gear** | **Directly Available** | `truck.engine.gear` (`SCS_TELEMETRY_TRUCK_CHANNEL_engine_gear`) | `s32` | `0` = Neutral, `> 0` = Forward (`1..N`), `< 0` = Reverse (`-1..-R`). |
| **Dashboard Displayed Gear** | **Directly Available** | `truck.displayed.gear` (`SCS_TELEMETRY_TRUCK_CHANNEL_displayed_gear`) | `s32` | May differ briefly from `engine.gear` during transitions. |
| **Forward Gear Count** | **Directly Available** | `gears.forward` (`SCS_TELEMETRY_CONFIG_ATTRIBUTE_forward_gear_count`) | `u32` | Sent via `configuration` event (`truck` config). |
| **Reverse Gear Count** | **Directly Available** | `gears.reverse` (`SCS_TELEMETRY_CONFIG_ATTRIBUTE_reverse_gear_count`) | `u32` | Sent via `configuration` event (`truck` config). |
| **Forward Gear Ratios** | **Directly Available** | `forward.ratio` (`SCS_TELEMETRY_CONFIG_ATTRIBUTE_forward_ratio`) | `float[]` (indexed) | Enables exact target-gear RPM prediction: `RPM_target = RPM_current × (ratio[target] / ratio[current])`. |
| **Reverse Gear Ratios** | **Directly Available** | `reverse.ratio` (`SCS_TELEMETRY_CONFIG_ATTRIBUTE_reverse_ratio`) | `float[]` (indexed) | Indexed array of reverse ratios. |
| **Differential Ratio** | **Directly Available** | `differential.ratio` (`SCS_TELEMETRY_CONFIG_ATTRIBUTE_differential_ratio`) | `float` | Final drive ratio; useful for vehicle fingerprinting and speed-RPM validation. |
| **Shifter / Gearbox Mode** | **Directly Available** | `shifter.type` (`SCS_TELEMETRY_CONFIG_ATTRIBUTE_shifter_type`) | `string` | Values: `"arcade"`, `"automatic"`, `"manual"`, `"hshifter"`. Critical for authority verification. |
| **Vehicle Identity** | **Directly Available** | `id`, `brand.id`, `brand`, `name` (`truck` config) | `string` | Used for vehicle profile lookup and change detection. |
| **Accelerator Position** | **Directly Available** | `truck.input.throttle` & `truck.effective.throttle` | `float` (`0.0..1.0`) | Raw input vs. physics-applied throttle (includes cruise control/curves). |
| **Brake Position** | **Directly Available** | `truck.input.brake` & `truck.effective.brake` | `float` (`0.0..1.0`) | Raw input vs. physics-applied brake. |
| **Clutch Position** | **Directly Available** | `truck.input.clutch` & `truck.effective.clutch` | `float` (`0.0..1.0`) | Useful to detect if ETS2 auto-clutch is slipping during a shift. |
| **Engine / Ignition State** | **Directly Available** | `truck.engine.enabled`, `truck.electric.enabled` | `bool` | Distinguishes engine running vs. stalled/off. |
| **Game Pause State** | **Directly Available** | `SCS_TELEMETRY_EVENT_paused` / `SCS_TELEMETRY_EVENT_started` | Event (`bool` flag) | Fires when entering/exiting menus, map, or pause. |
| **Longitudinal Acceleration** | **Directly Available** | `truck.local.linear.acceleration` | `fvector` (m/s²) | Used to detect hill climbing, heavy deceleration, and braking intensity. |
| **Engine Braking / Retarder** | **Directly Available** | `truck.motor.brake` (`bool`), `truck.retarder` (`u32`) | `bool` / `u32` | Informs engine-braking downshift logic. |
| **Cargo / Load Mass** | **Directly Available** | `cargo.mass` (`job` config) | `float` (kg) | `0` when bobtailing; enables load-aware shift aggressiveness. |
| **Engine Torque Curve** | **Not Available** | *None in standard SCS SDK* | N/A | Must be approximated via `rpm.limit` classification + vehicle profiles. |
| **Road Slope / Grade** | **Estimated** | Derived from `world.placement.orientation.pitch` + `local.linear.acceleration` | `float` (rad / %) | Optional enhancement; not required for core shifting. |

### 2.3 Key Telemetry Findings
* **Exact Ratio-Based Kickdown Math Is Verified Possible:** Because `forward.ratio[]` is directly provided in `truck` configuration events, Virtual TCU can predict post-shift RPM for any candidate lower gear $g'$ using:
  $$\text{RPM}_{\text{pred}}(g') = \text{RPM}_{\text{curr}} \times \frac{R(g')}{R(g_{\text{curr}})}$$
  This is independent of wheel radius and differential ratio because both cancel out in the ratio quotient. A conservative fallback is only needed if a modded vehicle omits or corrupts `forward.ratio[]`.
* **Stale Telemetry Detection:** The plugin must write a monotonic frame counter (`sequence_id`) and high-resolution timestamp (`frame_timestamp_us`) on every `frame_end`. If `sequence_id` stops advancing while `paused == false`, Virtual TCU detects a game freeze/crash/disconnect within a configurable watchdog window (e.g., 250 ms) and immediately halts shifting.

---

## 3. Rampage V900-S Hardware & Windows Input Feasibility

> **Hardware Identification Rule:** The target device is strictly the **Rampage V900-S**. Any similarity to other OEM wheels (such as PXN V900) is treated strictly as non-authoritative background context and is never assumed to share identical firmware, USB descriptors, or axis behavior.

### 3.1 Verified Rampage V900-S Specifications (Manufacturer Documentation)
Based on official Rampage / Segment Bilgisayar documentation (`desteksegment.com`) and user manuals for the **Rampage V900-S**:

1. **Default PC Operating Mode:** Connects in **XInput** mode by default (indicated by a solid **Red LED**; enumerated in Windows as an XInput-compatible controller / `"PC Game Wheel (Controller)"`). Holding the **MODE** button for 3 seconds switches to DirectInput (`LS-USBMX`).
2. **Pedal Hardware:** 2-pedal unit (Accelerator + Brake; no clutch pedal). Connects directly to the wheel base.
3. **Documented XInput Control Mapping:**
   * **Steering Axis:** Left Analog Stick X-axis (`sThumbLX`, signed 16-bit `-32768..32767`).
   * **Accelerator Pedal (Right Pedal):** Right Trigger (`RT` / `bRightTrigger`, unsigned 8-bit `0..255`).
   * **Brake Pedal (Left Pedal):** Left Trigger (`LT` / `bLeftTrigger`, unsigned 8-bit `0..255`).
   * **Left Paddle Shifter (L-Wing):** Left Bumper (`LB` / `XINPUT_GAMEPAD_LEFT_SHOULDER`, bitmask `0x0100`).
   * **Right Paddle Shifter (R-Wing):** Right Bumper (`RB` / `XINPUT_GAMEPAD_RIGHT_SHOULDER`, bitmask `0x0200`).
   * **Face & Auxiliary Buttons:** Standard XInput gamepad buttons (`A`, `B`, `X`, `Y`, `D-Pad`, `Start`, `Back`, `L3`, `R3`).
4. **Hardware Remapping Feature (`PR` Button):** The Rampage V900-S supports onboard remapping of 6 inputs (Left Paddle, Right Paddle, Gas Pedal, Brake Pedal, `L3`, `R3`) via the `PR` button (Blue LED). If a user has remapped paddles or pedals in hardware, XInput reports will reflect the remapped signals.
5. **Rotation & Feedback:** Physical 270°/900° toggle switch; dual-motor vibration only (no true Force Feedback).

### 3.2 Microsoft Windows Input API Analysis

| Windows API | Capabilities | Pros for Virtual TCU | Limitations |
| :--- | :--- | :--- | :--- |
| **XInput (`XInput1_4.dll`, `XInputGetState`)** | Polls up to 4 controller slots (`0..3`). Returns `XINPUT_STATE` with `bLeftTrigger` (0–255), `bRightTrigger` (0–255), `sThumbLX` (-32768..32767), `wButtons` bitmask. | Lowest latency, zero driver overhead, native support for Rampage V900-S default mode, independent `LT`/`RT` trigger channels (no combined Z-axis issue unlike legacy DirectInput on XInput devices). | **Does not expose USB VID/PID or product string** via standard `XInputGetState`. Limited to 4 slots and standard Xbox button set. |
| **Raw Input / HID (`GetRawInputDeviceList`, `SetupAPI`)** | Enumerates physical HID/USB devices with VID, PID, and product name strings. | Can verify physical presence of the Rampage V900-S USB device and detect plug/unplug (`WM_INPUT_DEVICE_CHANGE`). | Reading XInput devices via Raw Input has Microsoft-documented quirks (triggers combined into a single Z-axis on standard HID descriptor). |
| **DirectInput (`dinput8.dll`)** | Legacy joystick API supporting up to 128 buttons and 8 axes. | Required if the wheel is switched to D-Input mode (`LS-USBMX`) or for future non-XInput wheels (e.g., Logitech G29, Thrustmaster). | On XInput devices, Microsoft's DirectInput wrapper **combines `LT` and `RT` into a single Z-axis**, breaking simultaneous gas + brake detection! |
| **Windows.Gaming.Input (WinRT)** | Modern UWP/Win32 gamepad API (`RawGameController` exposes VID/PID). | Exposes VID/PID alongside gamepad readings. | Higher marshaling overhead and WinRT interop complexity compared to direct P/Invoke to `XInput1_4.dll`. |

### 3.3 Input Architecture Recommendation
* **Primary Reading Interface:** **XInput (`XInput1_4.dll`)** for polling `bRightTrigger`, `bLeftTrigger`, `wButtons` (`LB`/`RB` paddles + optional mode-switch buttons), and `sThumbLX`. Because XInput keeps `bLeftTrigger` and `bRightTrigger` as separate 8-bit channels (`0..255`), it avoids DirectInput's combined-trigger flaw.
* **Device Presence & Identification:** Pair XInput polling with **SetupAPI / Raw Input device enumeration** (or `Windows.Gaming.Input.RawGameController` metadata) to detect USB connect/disconnect and allow explicit slot/device binding in the UI.
* **Hardware Abstraction:** Wrap all device access behind an `IInputProvider` interface so future DirectInput/HID wheels can be added without touching the TCU engine.
* **Redundant Pedal Validation:** Because ETS2 telemetry also reports `truck.input.throttle` and `truck.input.brake`, Phase 2 must compare XInput `bRightTrigger`/`bLeftTrigger` against ETS2 telemetry inputs to confirm calibration alignment and measure input-to-telemetry latency.

### 3.4 Phase 2 Hardware Verification Status (Rampage V900-S)
Physical bench testing on the user's actual **Rampage V900-S** in XInput mode (`2026-11-30`) resolved the primary hardware unknowns:

1. **XInput Slot & Connection — VERIFIED:** Connected on **XInput Slot 0**; ETS2 `game.log.txt` (line 505, 532) confirms Windows enumerates the wheel as `Controller (Wired Wheel)` with USB **VID = `0x11FF`, PID = `0x0511`** (`{051111FF-0000-0000-0000-504944564944}`).
2. **Pedal Mappings & Resting Noise — VERIFIED:** Accelerator maps to `RT` (`bRightTrigger`, peak `255`), Brake maps to `LT` (`bLeftTrigger`, peak `255`), resting noise = `0` on both triggers.
3. **Simultaneous Gas + Brake (Left-Foot Braking) — VERIFIED:** Pressing Accelerator (`RT`) and Brake (`LT`) simultaneously reports both triggers independently without axis cancellation.
4. **Paddle Independence & Edge Detection — VERIFIED:** Left Wing maps to `LB` (`0x0100`, single clean rising edge), Right Wing maps to `RB` (`0x0200`, single clean rising edge).
5. **Remaining Unresolved Telemetry Transport Item (Phase 2 Discovery):** The pre-installed plugin `TruckyTelemetry.dll` v2.0.2.0 loads cleanly under ETS2 `1.62.3.3s` (including under TruckersMP), **but does not create `Local\SCSTelemetry` shared memory**—it runs an embedded WebSocket server (`[TRUCKY] [Websocket Server]`) instead. A shared-memory SCS telemetry plugin (e.g., `RenCloud/scs-sdk-plugin` `scs-telemetry.dll`, or a custom `VirtualTCU.ScsPlugin.dll`) is required to expose `Local\SCSTelemetry`.

---

## 4. Shift Execution & ETS2 Native Gearbox Conflict Analysis

### 4.1 Avoiding Conflicts with ETS2's Native Automatic Gearbox
ETS2 offers four transmission modes (reflected in `shifter.type`):

| ETS2 Mode | `shifter.type` | Native AI Active? | Compatibility with Virtual TCU |
| :--- | :--- | :---: | :--- |
| Simple Automatic | `"arcade"` | **Yes** | **Incompatible** — ETS2 shifts automatically and reverses on brake. |
| Real Automatic | `"automatic"` | **Yes** | **Incompatible** — ETS2 overrides gear selection and fights external shift hints (`gearuphint`/`geardownhint` are temporary hints, not authoritative control). |
| **Sequential** | **`"manual"`** | **No** | **REQUIRED & OPTIMAL** — ETS2 obeys every `gearup` and `geardown` command deterministically with zero native AI interference. |
| H-Shifter | `"hshifter"` | No | **Not Targeted** — Expects discrete gear-slot switches (`gear1..gear16`) rather than sequential up/down pulses. |

**Key Architectural Control:** Virtual TCU reads `shifter.type` on every configuration event. If `shifter.type != "manual"`, Virtual TCU enters a safe **STANDBY / INCOMPATIBLE_MODE** state, disables automatic shifting, and displays an actionable dashboard banner instructing the user to switch ETS2's Transmission setting to **Sequential**.

### 4.2 Shift Command Execution Mechanisms Evaluated

| Mechanism | How It Works | Focus Required? | External Driver? | Latency & Reliability | Verdict |
| :--- | :--- | :---: | :---: | :--- | :--- |
| **1. SCS Input SDK Plugin (Virtual Input Device)** | Native C++ DLL (`scs_input_init`) registers a virtual device inside ETS2. External C# app writes shift flags to shared memory (`Local\VirtualTCU_Input`). Mapped to `gearup`/`geardown` in ETS2 `controls.sii`. | **No** (in-process) | **No** | **Highest** (frame-synchronized, immune to DirectInput/focus quirks). | **PRIMARY RECOMMENDED** |
| **2. Win32 `SendInput` (`KEYEVENTF_SCANCODE`)** | Sends hardware scan-code key press/release (`wVk = 0`, `dwFlags = KEYEVENTF_SCANCODE`) to ETS2 bound to dedicated keys (e.g., F13/F14 or unused keys). | **Yes** (ETS2 must be foreground) | **No** | **Medium-High** (works with `di8.keyboard` when scan codes + 30–50 ms pulse width are used). | **SECONDARY FALLBACK** (and Phase 2 prototype path) |
| **3. Virtual Gamepad (`vJoy` / `ViGEmBus`)** | Kernel driver emulates an extra joystick/controller whose buttons bind to `gearup`/`geardown`. | No | **Yes** (kernel driver) | High, but adds driver installation, signing, and anti-cheat friction. | **REJECTED** |
| **4. `WM_KEYDOWN` / `PostMessage`** | Sends Win32 window messages to ETS2 HWND. | No | No | **Fails** under default `di8.keyboard` DirectInput mode. | **REJECTED** |

### 4.3 Multi-Gear Kickdown & ETS2 Sequential Shift Timing
* In Sequential mode, ETS2 accepts one `gearup` or `geardown` per pulse. Multi-gear kickdowns (e.g., dropping from Gear 10 to Gear 7 = 3 downshifts) must be executed as a **verified sequential pulse train** (issue pulse → hold 30–50 ms → release → await telemetry gear decrement or timeout → repeat until `current_gear == target_gear`).
* **Smart Sequential Shifting Setting:** ETS2 has an optional *"Smart Sequential Shifting"* setting that skips multiple gears on a single tap. **This setting must be documented as OFF** (or detected/handled via closed-loop gear verification, which naturally stops issuing pulses as soon as `current_gear <= target_gear`).

### 4.4 Torque Interruption Approximation — Feasibility Assessment
* **Fact:** ETS2's Telemetry SDK is read-only and does **not** expose direct engine torque, ignition cut, or clutch actuator APIs.
* **Investigation:** Using the SCS Input SDK, a virtual device *can* expose an analog axis, and ETS2's `controls.sii` supports mixing expressions (`mix athrottle`). Theoretically, a brief throttle-reduction signal (e.g., 40–80 ms dip during upshift) could be mixed into `athrottle`.
* **Limitation & Risk:** Modifying `controls.sii` throttle mixing is invasive, can interfere with the user's physical Rampage V900-S accelerator pedal mapping, and may cause unintended throttle lag or stutter.
* **Recommendation:** Classify torque interruption approximation as an **optional, disabled-by-default Phase 4+ experimental feature** requiring explicit user opt-in. Virtual TCU must **never** claim physical dual-clutch or engine-cut control.

---

## 5. Vehicle Compatibility Feasibility

* **Capability-Based Discovery:** ETS2 trucks vary widely (6-speed, 12-speed, 12+2 crawler, 16-speed, 18-speed, plus modded cars/vans with 5–8 speeds and 6,000–8,000 RPM redlines).
* **Telemetry-Driven Adaptation:** Because `gears.forward`, `forward.ratio[]`, `differential.ratio`, and `rpm.limit` are provided live by SCS Telemetry on every vehicle load/swap, Virtual TCU can adapt **automatically** without hardcoding any truck:
  * **High-RPM Gasoline / Modded Vehicle Detection:** `rpm.limit >= 4000` → applies higher RPM scaling factors.
  * **Heavy Diesel Truck Detection:** `rpm.limit < 3000` (typical ETS2 trucks: 2,000–2,500 RPM) → applies diesel torque-band shift ratios (e.g., D-mode upshift ~1,450–1,650 RPM, S-mode upshift ~1,850–2,150 RPM, scaled proportionally to `rpm.limit`).
  * **Crawler Gear Handling:** 12+2 / 14-speed transmissions include ultra-low crawler gears (`forward.ratio[0] > 14.0`). Starting in Gear 1 when unloaded can feel sluggish; capability-based launch gear selection (or skipping crawler gears when `cargo.mass == 0`) is feasible using `forward.ratio[]` and `cargo.mass`.
* **Limitations:** Modded vehicles that report invalid/zero `rpm.limit` or missing `forward.ratio[]` arrays must gracefully degrade to a conservative ratio-agnostic fallback profile.

---

## 6. Recommended Technology Stack

### Architectural Decision Record (ADR-001): Application Technology Stack

1. **Requirement:** Low-latency pedal processing, non-blocking telemetry polling, deterministic TCU state machine, native Windows input integration, live desktop dashboard, JSON config, structured logging, minimal CPU/memory overhead, no unnecessary Python dependencies.
2. **Technical Evidence:**
   * SCS Telemetry & Input SDKs expose a native 64-bit C ABI (`__stdcall`/`__cdecl` DLL exports), requiring a C/C++ plugin DLL loaded inside `eurotrucks2.exe`.
   * Windows XInput (`XInput1_4.dll`), `MemoryMappedFile`, `SendInput`, and `SetupAPI` are native Win32 APIs with zero-overhead P/Invoke support in .NET 8.
   * .NET 8 (C#) provides deterministic GC tuning (`GC.TryStartNoGCRegion` / zero-allocation hot loop structs), `Stopwatch` sub-millisecond timing, and native Windows UI frameworks.
3. **Proposed Solution:**
   * **In-Process Game Bridge:** Native **C++17 DLL** (`VirtualTCU.ScsPlugin.dll`) combining SCS Telemetry SDK + SCS Input SDK over two Windows Named Shared Memory segments (`Local\VirtualTCU_Telemetry` and `Local\VirtualTCU_Input`).
   * **External Core & UI Application:** **C# / .NET 8 (LTS)** split into clean class libraries (`Core`, `Input`, `Telemetry`, `Execution`, `Profiles`) plus a **WPF (.NET 8)** desktop dashboard (strict MVVM separation, throttled 20–30 Hz UI binding decoupled from the 100–200 Hz TCU control loop).
   * **Configuration:** `System.Text.Json` with versioned JSON schemas.
   * **Logging:** **Serilog** (structured JSON/text rolling logs + in-memory ring buffer for shift event diagnostics).
4. **Alternative Approaches:**
   * *Avalonia UI instead of WPF:* Viable modern alternative with cross-platform XAML; slightly larger runtime footprint and no cross-platform benefit since ETS2 XInput/Win32 target is Windows-only. (UI layer is decoupled via interfaces, so swapping WPF ↔ Avalonia later is trivial.)
   * *Pure C++ (Qt/ImGui) for the whole app:* Lower memory footprint, but significantly slower UI/config iteration and higher maintenance cost for JSON profiles and dashboard state.
   * *Rust + Tauri/egui:* High safety, but steeper ecosystem friction for Windows desktop tooling and team maintainability compared to C#/.NET 8.
5. **Limitations:** Requires .NET 8 Desktop Runtime (or self-contained publish) and placing the C++ plugin DLL into ETS2's `bin/win_x64/plugins/` directory.
6. **Testing Strategy:** Unit-test the C# TCU core (`xUnit`) with deterministic recorded telemetry replays; measure end-to-end latency (XInput poll → TCU decision → shared memory write → telemetry gear change) with high-resolution `Stopwatch` instrumentation in Phase 2.

---

## 7. Phase 0 Unresolved Risks & Phase 2 Validation Gate

Before entering Phase 3 (Transmission Core implementation), Phase 2 prototyping **must** resolve and sign off on the following gate criteria:

1. **Rampage V900-S Bench Test:** Capture actual VID/PID, `XINPUT_CAPABILITIES`, raw `bLeftTrigger`/`bRightTrigger` min/max/noise, simultaneous Gas+Brake behavior, and `LB`/`RB` paddle debounce behavior.
2. **SCS Plugin Coexistence Test:** Verify `VirtualTCU.ScsPlugin.dll` loads cleanly in the user's current ETS2 version alongside any existing telemetry plugins, without crashing or starving the game loop.
3. **Shift Latency Measurement:** Measure actual round-trip time from issuing `gearup`/`geardown` (via SCS Input SDK and via `SendInput` fallback) to `truck.engine.gear` updating in telemetry.
4. **Smart Sequential Interference Check:** Verify ETS2's *"Smart Sequential Shifting"* behavior during rapid multi-pulse kickdowns.

---

## 8. Primary Technical References

1. **SCS Software Official Modding Wiki — Telemetry SDK:** `https://modding.scssoft.com/wiki/Documentation/Engine/SDK/Telemetry` (Channel names, configuration attributes, lifecycle events, `shifter.type`, `rpm.limit`, `forward.ratio`).
2. **Microsoft Learn — XInput API Reference:** `XInputGetState`, `XINPUT_STATE`, `XINPUT_GAMEPAD` (`bLeftTrigger`, `bRightTrigger`, `XINPUT_GAMEPAD_TRIGGER_THRESHOLD`, `XINPUT_GAMEPAD_LEFT_SHOULDER`, `XINPUT_GAMEPAD_RIGHT_SHOULDER`).
3. **Microsoft Learn — Win32 `SendInput` & `KEYBDINPUT`:** Hardware scan-code injection (`KEYEVENTF_SCANCODE`, `KEYEVENTF_KEYUP`, `wVk = 0`) for DirectInput compatibility.
4. **Rampage / Segment Bilgisayar Official Support Documentation (`desteksegment.com`):** Rampage V900-S XInput/DInput mode switching (`MODE` 3s hold), default XInput paddle (`LB`/`RB`) and pedal (`LT`/`RT`) mappings, and `PR` programmable button specification.
5. **Open-Source SCS SDK Reference Implementations:** `RenCloud/scs-sdk-plugin` (shared memory telemetry layout) and `ETS2LA/scs-sdk-controller` (SCS Input SDK virtual device via shared memory).
