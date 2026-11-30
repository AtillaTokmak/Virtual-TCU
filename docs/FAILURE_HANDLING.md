# Virtual TCU — Phase 1: Failure Handling, Shift Verification & Reliability Specification

**Project:** Virtual TCU
**Document Version:** 0.1
**Core Safety Principle:** *Never silently continue automatic shifting when telemetry, input, or shift execution authority is compromised.*

---

## 1. Fail-Safe Trigger Matrix

Any condition below **immediately** transitions the TCU to `SafeStandby` and cancels any in-flight shift pulse:

| Failure / Condition | Detection Rule | Immediate TCU Action | Recovery Condition |
| :--- | :--- | :--- | :--- |
| **Telemetry Disconnected** | Shared memory unavailable or `SdkActive == false` | Halt all outputs; release any active virtual button; show `TELEMETRY OFFLINE` | Shared memory reconnects + valid `truck` config received |
| **Stale Telemetry** | `IsPaused == false` & `SequenceNumber` unchanged `> 250 ms` | Halt all outputs; show `TELEMETRY STALE` | `SequenceNumber` advances for 3 consecutive ticks |
| **Game Paused / In Menu** | `IsPaused == true` | Freeze timers; halt all outputs; show `PAUSED` (non-fault) | `IsPaused == false` + 200 ms settle delay |
| **Incompatible ETS2 Gearbox** | `shifter.type != "manual"` | Halt all outputs; show actionable banner (`Switch ETS2 to Sequential`) | `shifter.type == "manual"` received in config event |
| **Invalid Vehicle / Data** | `EngineEnabled == false`, `NaN`/`Inf`, `EngineRpmMax <= 500`, `ForwardGearCount < 2` | Halt all outputs; show `VEHICLE NOT READY` | Valid engine-running frame received |
| **Input Device Unavailable** | `IInputProvider.IsConnected == false` (Rampage V900-S unplugged) | Halt all automatic outputs; show `WHEEL DISCONNECTED` | Device reconnects + 300 ms debounce |
| **ETS2 Window Lost Focus** *(Fallback `SendInput` Backend Only)* | `GetForegroundWindow()` != `eurotrucks2.exe` | Halt `SendInput` pulses immediately (prevents typing into other apps) | ETS2 regains foreground focus |
| **Unverified Shift Fault** | 3 consecutive shift commands fail to verify in telemetry | Enter `ExecutionFault` (`SafeStandby`); stop automatic shifting; allow manual fallback | User clicks `Reset Fault` or presses a paddle after verifying bindings |

---

## 2. Shift Execution & Closed-Loop Verification State Machine

Every shift command (`ShiftUp` or `ShiftDown`) passes through a strict **single-command-at-a-time** execution pipeline inside `ShiftExecutionAdapter`:

```mermaid
stateDiagram-v2
    [*] --> Idle
    Idle --> Pulsing : Command Accepted (Dir = Up/Down, StartGear = g)
    Pulsing --> AwaitingVerification : Pulse Duration Elapsed (40 ms) & Button Released
    AwaitingVerification --> Cooldown : Telemetry Confirmed (Gear Changed in Expected Direction)
    AwaitingVerification --> RetryWait : Timeout Elapsed (650 ms) & Retries < MaxRetries (1)
    RetryWait --> Pulsing : Retry Delay Elapsed (120 ms)
    AwaitingVerification --> Fault : Timeout Elapsed & Retries Exhausted (3 Consecutive Faults)
    Cooldown --> Idle : Cooldown Elapsed
    Fault --> Idle : Manual Reset / Re-verified State
```

### Key Safeguards
1. **Mutual Exclusion (No Conflicting Commands):** While in `Pulsing`, `AwaitingVerification`, or `RetryWait`, `ShiftExecutionAdapter` rejects any new conflicting command (e.g., cannot issue `ShiftUp` while a `ShiftDown` is unverified).
2. **Guaranteed Button Release (`finally` / Watchdog):** Both `ScsInputShiftExecutor` and `SendInputScancodeExecutor` track active pressed state. On any fail-safe trigger, pause, or application shutdown, any held virtual button/key is explicitly released so ETS2 never sees a stuck key.
3. **Partial-Skip Tolerance:** If ETS2's *"Smart Sequential Shifting"* is accidentally left on and a single `ShiftDown` skips 2 gears (`g → g - 2`), verification checks direction (`EngineGear < StartGear` for downshift, `EngineGear > StartGear` for upshift) rather than requiring exact `±1`, and immediately stops issuing further pulses if `EngineGear` already reached or passed `TargetGear`.
4. **Preventing Infinite Retry Loops:** Maximum **1 retry** per shift request. If 3 consecutive shift requests fail to produce a telemetry gear change (e.g., user broke their ETS2 keybinding or `controls.sii`), Virtual TCU halts automatic shifting and raises a clear diagnostic alert (`SHIFT VERIFICATION FAILED — CHECK ETS2 SEQUENTIAL BINDINGS`) rather than spamming commands indefinitely.

---

## 3. Game Restart & Vehicle Change Handling

* **Game Restart:** `TelemetryManager` detects `SdkActive == false` (clean shutdown) or process exit, releases the `MemoryMappedFile` handle, resets all TCU state to `SafeStandby`, and polls at 2 Hz until the restarted ETS2 instance re-creates `Local\VirtualTCU_Telemetry`. No Virtual TCU restart is required.
* **Vehicle / Service-Shop Upgrade:** When `ConfigVersion` and `VehicleConfigHash` change, any in-flight shift is aborted, `EstimatedIdleRpm` is reset, `VehicleProfileManager` re-evaluates the active profile, and the TCU waits `500 ms` of stable telemetry before resuming automatic control.

---

## 4. Structured Diagnostic Logging & Flight Recorder

Using **Serilog** (off-thread async sink):
1. **Session & Lifecycle Log (`logs/virtualtcu-YYYYMMDD.log`):** Records startup hardware detection (Rampage V900-S XInput slot, capabilities), ETS2 connection events, `shifter.type` checks, vehicle profile loads, mode switches, and fail-safe transitions.
2. **Shift Decision Audit Log (Structured JSON):** Every shift decision logs `{ Timestamp, Mode, State, CurrentGear, TargetGear, Rpm, SpeedKmh, Throttle, ThrottleRate, Brake, Reason, ExecutionBackend, VerifyLatencyMs, Outcome }`.
3. **In-Memory Telemetry Flight Recorder (Ring Buffer):** Retains the last 10 seconds (1,000 ticks at 100 Hz) of raw input + telemetry + TCU state in memory. On any `ExecutionFault` or user-triggered "Export Diagnostics" button, dumps the ring buffer to a JSON file for offline deterministic replay in `VirtualTCU.Tests`.

---

## 5. Acceptance Criteria Verification Matrix

| # | Acceptance Criterion (Spec §14) | Verification Method | Target Phase |
| :---: | :--- | :--- | :---: |
| 1 | Rampage V900-S detected in XInput mode | Physical bench test + SetupAPI/XInput log | Phase 2 |
| 2 | Pedals read and calibrated correctly | 0–100% sweep test + simultaneous Gas/Brake check | Phase 2 |
| 3 | Paddle buttons identified correctly | Edge-trigger + 3 s hold anti-repeat test | Phase 2 |
| 4 | ETS2 telemetry received reliably | 100 Hz SeqLock read + 0 torn frames + pause/resume test | Phase 2 |
| 5 | Sequential gear commands work reliably | Closed-loop shift verification (< 1% retry rate) | Phase 2–3 |
| 6 | Virtual TCU manages gear selection without fighting ETS2 | `shifter.type == "manual"` enforcement + live driving test | Phase 3 |
| 7 | Kickdown responds to throttle position & rate | Unit tests (ratio math) + live highway overtake test | Phase 3 |
| 8 | Automatic and manual control do not conflict | Paddle override + timeout + `LB`/`RB` unbound check | Phase 4 |
| 9 | RPM protection works | Unit tests + attempted over-rev downshift rejection test | Phase 3–4 |
| 10 | Multiple vehicle configurations supported | Test on 12-speed truck, 16-speed truck, and modded vehicle | Phase 5 |
| 11 | Telemetry loss triggers safe behavior | Kill ETS2 / pause / disconnect wheel during active shift | Phase 3 & 5 |
| 12 | Extended gameplay stability | 60+ minute continuous ETS2 session with memory/CPU & latency profiling | Phase 5 |
