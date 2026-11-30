# Virtual TCU — Phase 1: Input System Specification

**Project:** Virtual TCU
**Document Version:** 0.1
**Primary Target Device:** Rampage V900-S Steering Wheel (XInput Mode)

---

## 1. Design Objectives

The Input Manager must:
1. Reliably detect and read the **Rampage V900-S** in **XInput** mode.
2. Expose a **device-independent abstraction (`IInputProvider`)** so future steering wheels (DirectInput, HID, Fanatec, Logitech, Thrustmaster) can be supported without modifying `VirtualTCU.Core`.
3. Normalize, calibrate, deadzone, and filter analog pedal signals (`Throttle`, `Brake`).
4. Compute clean, low-noise **accelerator rate of change** ($d\text{Throttle}/dt$) for kickdown detection.
5. Detect discrete paddle presses (`LeftPaddle`, `RightPaddle`) with hardware debounce and strict **single-edge triggering** (holding a paddle must never cause repeated shift commands).

---

## 2. Device-Independent Input Abstraction

```csharp
// Conceptual interface contract (Specification only — not production code)
public interface IInputProvider : IDisposable
{
    string ProviderName { get; }
    string DeviceDisplayName { get; }
    bool IsConnected { get; }
    InputCapabilities Capabilities { get; }

    bool TryPoll(out RawInputFrame frame);
}
```

### Normalized Output Contract (`NormalizedInputSnapshot`)
Published to `VirtualTCU.Core` on every control tick:

| Field | Type | Range / Semantics | Source |
| :--- | :--- | :--- | :--- |
| `IsConnected` | `bool` | `true` if device responded cleanly | Provider health |
| `TimestampUs` | `long` | Monotonic microsecond clock (`Stopwatch`) | Control loop |
| `SteeringNormalized` | `float` | `-1.0` (full left) to `+1.0` (full right) | Calibrated axis |
| `ThrottleNormalized` | `float` | `0.0` (released) to `1.0` (full throttle) | Calibrated + filtered |
| `ThrottleRatePerSec` | `float` | Signed rate of change ($\Delta\text{Throttle} / \Delta t$, units: `1/s`, e.g., `4.0` = 0→100% in 250 ms) | Filtered derivative |
| `BrakeNormalized` | `float` | `0.0` (released) to `1.0` (full brake) | Calibrated + filtered |
| `LeftPaddlePressedEdge` | `bool` | `true` for **exactly one tick** on rising edge (after debounce) | Edge detector |
| `RightPaddlePressedEdge` | `bool` | `true` for **exactly one tick** on rising edge (after debounce) | Edge detector |
| `LeftPaddleHeld` | `bool` | Current debounced state | Diagnostic / hold features |
| `RightPaddleHeld` | `bool` | Current debounced state | Diagnostic / hold features |
| `ModeCyclePressedEdge` | `bool` | Optional auxiliary wheel button edge for D/S/M cycling | Configurable mapping |

---

## 3. Rampage V900-S XInput Provider Design

### 3.1 Documented Default Mapping (Rampage V900-S in XInput Mode)
Per official Rampage / Segment Bilgisayar documentation:
* **Mode Indicator:** Solid Red LED = XInput mode (default on PC USB connection).
* **API:** `XInput1_4.dll` → `XInputGetState(uint dwUserIndex, out XINPUT_STATE pState)`.

| Physical Control | XInput Field / Bitmask | Raw Range | Virtual TCU Mapping |
| :--- | :--- | :--- | :--- |
| Steering Wheel | `Gamepad.sThumbLX` | `-32768 .. +32767` | `SteeringNormalized` |
| Accelerator Pedal (Right) | `Gamepad.bRightTrigger` | `0 .. 255` | `ThrottleRaw` |
| Brake Pedal (Left) | `Gamepad.bLeftTrigger` | `0 .. 255` | `BrakeRaw` |
| Left Paddle (L-Wing) | `Gamepad.wButtons & 0x0100` (`LEFT_SHOULDER` / LB) | `bool` | `LeftPaddle` (Downshift) |
| Right Paddle (R-Wing) | `Gamepad.wButtons & 0x0200` (`RIGHT_SHOULDER` / RB) | `bool` | `RightPaddle` (Upshift) |
| Auxiliary Buttons | `Gamepad.wButtons` (`A`, `B`, `X`, `Y`, `Start`, `Back`, `DPad`, `L3`, `R3`) | `bool` | Optional Mode Switch / TCU Toggle |

### 3.2 Device Detection & Slot Binding
Because `XInputGetState` only addresses controller indices `0..3` and does not return USB VID/PID strings:
1. **Slot Selection:** Support both *Auto-Detect Active Slot* (first connected XInput slot, configurable in settings) and *Explicit Slot Lock* (`Slot 0..3`) in case the user also has an Xbox gamepad plugged in.
2. **USB Presence Verification:** Use Win32 `SetupAPI` / `GetRawInputDeviceList` on the Device Watchdog thread to log connected HID/XInput device descriptors and detect physical USB unplug events immediately.
3. **D-Input Mode Guard:** If no XInput slot is active, check if a DirectInput/HID device matching the Rampage V900-S D-Input identifier (`LS-USBMX`) is present; if so, surface a clear UI prompt: *"Rampage V900-S detected in D-Input mode — hold MODE for 3 seconds to switch to XInput mode."*

---

## 4. Signal Conditioning Pipeline

Raw analog inputs from entry-level potentiometers (such as 8-bit XInput triggers) exhibit resting jitter, non-zero endpoints, and quantization steps. The conditioning pipeline executes in strict order on every 100 Hz tick:

```mermaid
flowchart LR
    Raw["Raw XInput Byte<br/>(0..255)"] --> Cal["1. Min/Max Calibration<br/>Clamp & Normalize (0..1)"]
    Cal --> DZ["2. Inner & Outer Deadzone<br/>Rescale Active Span"]
    DZ --> EMA["3. Exponential Moving Average<br/>(Low-Pass Filter)"]
    EMA --> Out["ThrottleNormalized (0..1)"]
    EMA --> Deriv["4. Windowed Derivative<br/>(ΔThrottle / Δt over 40–60 ms)"]
    Deriv --> Rate["ThrottleRatePerSec"]
```

### 4.1 Calibration & Deadzones
Given calibrated raw minimum $r_{\min}$ (default `0`, captured when pedal is released) and raw maximum $r_{\max}$ (default `255`, captured at full depression):
$$u = \text{clamp}\left(\frac{r - r_{\min}}{r_{\max} - r_{\min}},\; 0.0,\; 1.0\right)$$
With inner deadzone $d_{\text{in}}$ (default `0.03` = 3%) and outer saturation margin $d_{\text{out}}$ (default `0.02` = 2%):
$$u_{\text{dz}} = \begin{cases} 0.0 & u \le d_{\text{in}} \\ 1.0 & u \ge 1.0 - d_{\text{out}} \\ \dfrac{u - d_{\text{in}}}{1.0 - d_{\text{in}} - d_{\text{out}}} & \text{otherwise} \end{cases}$$

### 4.2 Low-Pass Filtering & Derivative Estimation
* **EMA Filter:** $y_k = \alpha \cdot u_{\text{dz},k} + (1 - \alpha) \cdot y_{k-1}$, with default $\alpha = 0.35$ at 100 Hz (cutoff $\approx 8.5\text{ Hz}$, introducing $< 15\text{ ms}$ group delay while suppressing 1-LSB trigger jitter).
* **Derivative ($d\text{Throttle}/dt$):** Computed over a short sliding window $W = 50\text{ ms}$ (5 samples at 100 Hz):
  $$\dot{y}_k = \frac{y_k - y_{k-5}}{t_k - t_{k-5}}$$
  A 50 ms finite difference avoids the extreme quantization noise of single-tick ($10\text{ ms}$) differentiation on 8-bit (`0..255`) triggers while remaining fast enough to detect an aggressive pedal stab within 50 ms.

### 4.3 Paddle Debouncing & Edge Detection
* **Debounce Window:** Configurable `20 ms` (default) minimum stable state before a press or release transition is accepted.
* **Rising-Edge Only:** `LeftPaddlePressedEdge` / `RightPaddlePressedEdge` is asserted for **one single tick** when transitioning from `Released` → `Pressed`. Holding the paddle down produces zero subsequent shift requests.
* **Simultaneous Press Guard:** If both `LeftPaddle` and `RightPaddle` assert on the same tick (or within 30 ms), both are suppressed as ambiguous input.

---

## 5. Additional Windows Input Interfaces (When Required)

* **Current Decision:** Do **not** add DirectInput or Raw Input for reading Rampage V900-S pedals/paddles in XInput mode, because XInput natively separates `LT`/`RT` triggers whereas Microsoft's DirectInput wrapper merges XInput triggers into a single Z-axis.
* **Future Extensibility:** A `DirectInputProvider` (via `Silk.NET` or `Vortice.DirectInput`) can be added behind `IInputProvider` later if:
  1. Phase 2 bench testing reveals any Rampage V900-S control is unavailable in XInput mode, OR
  2. Support is expanded to non-XInput wheels (Logitech G29/G923, Thrustmaster T300, Moza).

---

## 6. Phase 2 Physical Bench Test Checklist (Rampage V900-S)

Before finalizing calibration defaults, the Phase 2 prototype must record a 60-second bench log from the user's actual Rampage V900-S verifying:
1. Actual XInput slot index, `XINPUT_CAPABILITIES.SubType`, and SetupAPI VID/PID/Name.
2. Pedal resting raw value, full-depression raw value, and step resolution (confirming smooth 0..255 analog sweep).
3. Simultaneous full Gas + full Brake test (confirming `bRightTrigger == 255` and `bLeftTrigger == 255` concurrently).
4. Left/Right paddle button masks (`0x0100` / `0x0200`) and absence of hardware auto-repeat when held for 3 seconds.
5. Confirmation that the wheel's `PR` (Program) remapping is at factory default and ETS2 has `LB`/`RB` unbound from `gearup`/`geardown`.
