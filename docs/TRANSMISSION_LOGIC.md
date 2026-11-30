# Virtual TCU — Phase 1: Transmission Logic Specification

**Project:** Virtual TCU
**Document Version:** 0.1
**Transmission Character:** Aggressive Sports DCT (Default: S Mode)
**Control Strategy:** Automatic Transmission + Paddle Shift Override

---

## 1. Deterministic Finite State Machine (FSM)

The Transmission Control Unit (`VirtualTCU.Core`) executes a **pure, deterministic, tick-driven state machine** at 100 Hz. Given identical `(InputSnapshot, TelemetrySnapshot, VehicleProfile, PreviousState, dt)`, it produces identical shift decisions—enabling 100% reproducible unit tests and telemetry replays.

```mermaid
stateDiagram-v2
    [*] --> SafeStandby
    SafeStandby --> NeutralHold : Telemetry Ready & Shifter=manual & Engine On & Gear==0
    SafeStandby --> ReverseHold : Telemetry Ready & Shifter=manual & Engine On & Gear<0
    SafeStandby --> AutoDrive : Telemetry Ready & Shifter=manual & Engine On & Gear>0 & Mode in (D,S)
    SafeStandby --> ManualMode : Telemetry Ready & Shifter=manual & Engine On & Gear>0 & Mode==M

    NeutralHold --> AutoDrive : Gear > 0 (Manual/Launch shift)
    NeutralHold --> ReverseHold : Gear < 0
    ReverseHold --> NeutralHold : Gear == 0

    AutoDrive --> ManualOverride : Paddle Pressed (Left/Right)
    AutoDrive --> KickdownActive : Kickdown Triggered
    AutoDrive --> Shifting : Upshift or Downshift Commanded
    AutoDrive --> ManualMode : User Selects M Mode

    KickdownActive --> Shifting : Target Gear != Current Gear
    KickdownActive --> AutoDrive : Throttle Demand Drops & Retention Timer Expires

    ManualOverride --> Shifting : Paddle Pressed (Valid) or RPM Protection
    ManualOverride --> AutoDrive : Override Timeout Expires (and Throttle Steady)
    ManualOverride --> ManualMode : User Selects M Mode

    ManualMode --> Shifting : Paddle Pressed (Valid) or RPM Protection
    ManualMode --> AutoDrive : User Selects D or S Mode

    Shifting --> AutoDrive : Shift Verified (Return to Prior Superstate)
    Shifting --> KickdownActive : Intermediate Step Verified (More Steps Needed)
    Shifting --> ManualOverride : Shift Verified (Prior = ManualOverride)
    Shifting --> ManualMode : Shift Verified (Prior = ManualMode)
    Shifting --> SafeStandby : Fault / Unverified Shift Limit Exceeded

    AutoDrive --> SafeStandby : Any Fail-Safe Trigger
    KickdownActive --> SafeStandby : Any Fail-Safe Trigger
    ManualOverride --> SafeStandby : Any Fail-Safe Trigger
    ManualMode --> SafeStandby : Any Fail-Safe Trigger
    Shifting --> SafeStandby : Any Fail-Safe Trigger
```

### State Definitions
* **`SafeStandby`:** All automatic shift outputs inhibited. Entered on startup, pause, telemetry loss, incompatible gearbox mode (`shifter.type != "manual"`), engine off, input disconnect, or shift verification fault.
* **`NeutralHold` / `ReverseHold`:** Virtual TCU **never** automatically shifts out of Reverse into Forward or from Neutral into Reverse. The driver explicitly engages Gear 1 (right paddle) or Reverse (left paddle) when stopped, preventing unintended vehicle movement. *(Optional configurable convenience: auto-shift `N → LaunchGear` only when `Speed < 0.5 km/h && Brake == 0 && Throttle > 0.15` in D/S mode — disabled by default until tested.)*
* **`AutoDrive`:** Active automatic gear management governed by the current mode (`D` or `S`) shift map.
* **`KickdownActive`:** High-demand downshift state; executes multi-step verified downshifts to the computed optimal gear and enforces **gear retention** while aggressive throttle persists.
* **`ManualOverride`:** Temporary manual authority triggered by pressing a paddle while in `D` or `S` mode. Reverts to `AutoDrive` after a configurable timeout (default: `8.0 s` in `D`, `12.0 s` in `S`), paused while the driver is actively accelerating hard (`Throttle > 0.75`) or braking hard (`Brake > 0.30`).
* **`ManualMode` (`M`):** Full driver authority via paddles. Automatic upshifting is suspended; **engine protection** (over-rev guard & optional anti-stall downshift) remains active.
* **`Shifting`:** Active command-in-flight state waiting for `ShiftExecutionAdapter` to confirm `EngineGear` moved in the commanded direction. Prevents overlapping or conflicting commands.

---

## 2. Driving Modes (`D`, `S`, `M`)

Shift thresholds are expressed as **fractions of the usable RPM band** $[\text{RPM}_{\text{idle}},\; \text{RPM}_{\text{max}}]$ rather than hardcoded RPM integers, so the same logic scales cleanly from a 2,200 RPM heavy diesel truck to a 7,000 RPM modded vehicle:

$$\text{RPM}_{\text{norm}} = \frac{\text{RPM} - \text{RPM}_{\text{idle}}}{\text{RPM}_{\text{max}} - \text{RPM}_{\text{idle}}} \in [0.0,\; 1.0]$$

### 2.1 Mode Shift Map Characteristics (Normalized Baseline — Overridable per Profile)

| Parameter | **D Mode** (Sporty Comfort) | **S Mode** (Aggressive Sports DCT — Default) | **M Mode** (Manual Paddle) |
| :--- | :---: | :---: | :---: |
| Upshift $\text{RPM}_{\text{norm}}$ at Light Throttle (`0.20`) | `0.48` | `0.62` | Manual only |
| Upshift $\text{RPM}_{\text{norm}}$ at Medium Throttle (`0.50`) | `0.62` | `0.76` | Manual only |
| Upshift $\text{RPM}_{\text{norm}}$ at Heavy Throttle (`0.85+`) | `0.80` | `0.90` | Manual only (Redline Guard at `0.97`) |
| Downshift $\text{RPM}_{\text{norm}}$ at Coasting (`0.00`) | `0.22` | `0.34` | Anti-stall guard only (`0.14`, optional) |
| Downshift $\text{RPM}_{\text{norm}}$ Under Braking (`Brake > 0.25`) | `0.32` | `0.48` (aggressive engine-braking downshift) | Anti-stall guard only |
| Minimum Shift Cooldown (Upshift → Upshift) | `450 ms` | `250 ms` | `150 ms` |
| Opposite-Direction Hysteresis Lockout (Up ↔ Down) | `900 ms` | `550 ms` | `150 ms` |
| Gear Retention After Throttle Lift | `0.6 s` | `1.8 s` (holds gear through corners/lifts) | Indefinite |
| Kickdown Enabled | Yes (moderate sensitivity) | Yes (high sensitivity) | No (paddles only) |

*(Example for a typical ETS2 diesel truck with `RPM_idle = 600` and `RPM_max = 2200`, usable span = `1600 RPM`: In S mode at heavy throttle, upshift occurs at $600 + 0.90 \times 1600 = 2040\text{ RPM}$; in D mode at light throttle, upshift occurs at $600 + 0.48 \times 1600 = 1368\text{ RPM}$.)*

### 2.2 Continuous Load-Adaptive Shift Curve
Instead of coarse step jumps, upshift and downshift thresholds interpolate linearly across a 5-point throttle demand curve (`0.0, 0.25, 0.50, 0.75, 1.0`), modulated by:
* **User Aggressiveness Offset:** $\Delta_{\text{agg}} \in [-0.08,\; +0.08]$ from the dashboard slider.
* **Heavy Load / Uphill Compensation:** When `CargoMassKg > 15000` or longitudinal acceleration is below expected for throttle (hill climb), shift-up thresholds increase by up to `+0.05` to avoid lugging the engine.
* **Cruise Control Awareness:** When `CruiseControlSpeedMs > 0` and driver throttle is `< 0.10`, S-mode temporarily relaxes toward D-mode thresholds so the gearbox does not hold needlessly high RPM during steady highway cruising.

---

## 3. Kickdown System

### 3.1 Trigger Conditions (Dual-Factor Evaluation)
Kickdown triggers in `D` or `S` mode when **all** of the following hold:
1. `KickdownEnabled == true` and `KickdownCooldownTimer == 0` (default cooldown: `1.5 s` in S, `2.5 s` in D).
2. `EngineGear > 1` and `SpeedMs > 2.0 m/s` (not stationary).
3. **Position OR Rate+Position Condition:**
   * **Deep Throttle:** `ThrottleNormalized >= KickdownThreshold` (initial default: `0.90` = 90%), **AND** (`ThrottleRatePerSec >= MinKickdownRate` OR sustained above threshold for `>= 80 ms`), **OR**
   * **Rapid Stab (S Mode):** `ThrottleNormalized >= 0.75` **AND** `ThrottleRatePerSec >= RapidStabRate` (default: `3.5 /s`, i.e., +35% throttle in 100 ms).

### 3.2 Ratio-Based Target Gear Selection Algorithm
When kickdown triggers from current gear $g_c$ at current $\text{RPM}_c$:

1. **If valid `ForwardGearRatios[]` are available** (`ForwardGearRatios[g_c - 1] > 0`):
   * Define maximum safe post-shift landing RPM:
     $$\text{RPM}_{\text{safe}} = \text{RPM}_{\text{idle}} + \eta_{\text{kd}} \cdot (\text{RPM}_{\text{max}} - \text{RPM}_{\text{idle}})$$
     where $\eta_{\text{kd}} = 0.84$ in S mode (leaves 16% headroom to pull hard before upshifting) and $0.76$ in D mode.
   * Iterate candidate lower gears $g \in \{g_c - 1,\; g_c - 2,\; \dots,\; \max(1,\; g_c - \Delta g_{\max})\}$ (default $\Delta g_{\max} = 4$ gears per kickdown event):
     $$\text{RPM}_{\text{pred}}(g) = \text{RPM}_c \times \frac{R(g)}{R(g_c)}$$
   * Reject any gear $g$ where $\text{RPM}_{\text{pred}}(g) > \text{RPM}_{\text{safe}}$ or $\text{RPM}_{\text{pred}}(g) \ge 0.92 \cdot \text{RPM}_{\text{max}}$.
   * Select the **lowest** candidate gear $g^*$ that satisfies the safety bound and yields a meaningful RPM gain ($\text{RPM}_{\text{pred}}(g^*) - \text{RPM}_c \ge 150\text{ RPM}$).
2. **Conservative Fallback (If `ForwardGearRatios[]` are missing or invalid):**
   * Allow at most a 1-gear downshift if $\text{RPM}_{\text{norm}} < 0.62$ (S) or $< 0.52$ (D), or 2-gear downshift only if $\text{RPM}_{\text{norm}} < 0.42$ (S). Never blindly drop multiple gears without ratio data.

### 3.3 Sequential Execution & Gear Retention
* Kickdown sets `TargetGear = g*` and issues verified sequential `ShiftDown` pulses one step at a time (`g_c → g_c - 1 → ... → g*`).
* After each verified step, the TCU re-checks live RPM against $\text{RPM}_{\text{safe}}$; if vehicle speed rose or ratio error pushed RPM near redline, remaining downshift steps are **aborted immediately**.
* Once `EngineGear == g*`, the TCU holds the gear (inhibiting upshifts below `0.90` $\text{RPM}_{\text{norm}}$) while `ThrottleNormalized >= 0.70`, plus a configurable retention tail (`1.2 s` in S mode).

---

## 4. Aggressive Sports DCT Simulation Features

1. **Fast Shift Decisions:** 100 Hz control loop with predictive RPM lead ($\text{RPM}_{\text{lead}} = \text{RPM}_c + \dot{\text{RPM}} \cdot t_{\text{lead}}$, where $t_{\text{lead}} \approx 40\text{ ms}$) compensates for ETS2's sequential shift delay so upshifts complete right at the target RPM rather than bouncing off the rev limiter.
2. **Decision-Level Gear Preselection:** Every tick, the TCU computes `PreselectedGear` ($g_c + 1$ under positive throttle/RPM trend, $g_c - 1$ under braking/deceleration or high throttle rate, or $g_c$ at steady cruise). This is **explicitly decision-level prediction** (used to pre-validate ratio safety and drive the dashboard indicator, not physical dual-clutch engagement).
3. **Configurable Shift Timing:** Minimum inter-shift interval (`ShiftTimingMs`) and pulse duration (`ShiftPulseMs`, default `40 ms`) are user-tunable.
4. **Gear Retention:** When the driver lifts off the accelerator after hard acceleration (`Throttle` drops from `> 0.70` to `< 0.15`), S mode suppresses upshifting for `1.8 s` so the truck stays in the power band through a corner exit.
5. **Engine Braking Downshifts:** When `Throttle < 0.05` and (`Brake > 0.20` OR `MotorBrakeActive` OR `RetarderLevel > 0` OR longitudinal deceleration $< -1.5\text{ m/s}^2$), S mode downshifts earlier (`0.48` $\text{RPM}_{\text{norm}}$) provided the predicted post-shift RPM stays below `0.85` $\text{RPM}_{\text{norm}}$, maximizing engine braking without over-revving.
6. **Torque Interruption Approximation (Experimental / Disabled by Default):** Because ETS2 does not expose physical clutch/torque APIs, any simulated shift-cut must be an optional, explicitly opt-in brief throttle-dip via SCS Input SDK (Phase 4+ investigation only; never enabled by default).

---

## 5. Anti-Hunting & Engine Protection Rules

* **Hysteresis Band:** For every throttle level, $\text{RPM}_{\text{up}}(T) - \text{RPM}_{\text{down}}(T) \ge 0.22 \cdot (\text{RPM}_{\text{max}} - \text{RPM}_{\text{idle}})$ (ratio-verified so upshifting never immediately lands below the downshift threshold of the next gear).
* **Post-Shift Opposite-Direction Lockout:** After an automatic upshift, automatic downshifts (except emergency anti-stall or explicit kickdown) are locked out for `550 ms` (S) / `900 ms` (D). After an automatic downshift, automatic upshifts (except redline protection) are locked out for `550 ms` (S) / `900 ms` (D).
* **Over-Rev Protection (All Modes Including `M`):**
  * **Manual Downshift Rejection:** Any paddle downshift whose predicted RPM exceeds `0.95 × RPM_max` (or `RPM_norm > 0.85` when ratios are absent) is **rejected** with a dashboard warning (`DOWNSHIFT BLOCKED: OVER-REV`).
  * **Emergency Upshift Guard (Optional in M, Always On in D/S):** If `EngineRpm >= 0.97 × RPM_max` for `> 120 ms` and `EngineGear < ForwardGearCount`, command an upshift.
* **Anti-Stall Protection:** If `EngineGear > 1` and `EngineRpm < EstimatedIdleRpm + 80` while decelerating (`Throttle < 0.15`), automatically downshift (always on in D/S, configurable toggle in M).
