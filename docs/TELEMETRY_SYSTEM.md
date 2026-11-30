# Virtual TCU — Phase 1: Telemetry System Specification

**Project:** Virtual TCU
**Document Version:** 0.1
**Primary Source:** Official SCS Software Telemetry SDK

---

## 1. Architecture & Data Flow

The Telemetry System bridges ETS2's in-process C ABI (`scssdk_telemetry.h`) to Virtual TCU's external .NET 8 process with **zero blocking** of the game simulation thread.

```mermaid
sequenceDiagram
    participant ETS2 as eurotrucks2.exe
    participant Plugin as VirtualTCU.ScsPlugin.dll
    participant MMF as Shared Memory<br/>(Local\VirtualTCU_Telemetry)
    participant TM as Telemetry Manager (.NET 8)

    ETS2->>Plugin: SCS_TELEMETRY_EVENT_configuration (truck/job/controls)
    Plugin->>MMF: Write ConfigBlock + Increment ConfigVersion
    loop Every Simulation Frame
        ETS2->>Plugin: Channel Callbacks (rpm, speed, gear, inputs...)
        ETS2->>Plugin: SCS_TELEMETRY_EVENT_frame_end
        Plugin->>MMF: SeqLock Write (Seq++, Payload, Timestamp, Seq++)
    end
    loop Every 10 ms (100 Hz)
        TM->>MMF: SeqLock Read (Verify even Seq before == Seq after)
        TM->>TM: Validate Staleness, Pause, Vehicle Change, Idle RPM
    end
```

### Lock-Free SeqLock Shared Memory Protocol
To prevent torn reads without mutex contention on ETS2's simulation thread:
1. Writer (`VirtualTCU.ScsPlugin.dll`) increments `uint64 SequenceNumber` to an **odd** value (write-in-progress), executes a memory barrier, copies the packed `TelemetrySharedBlock` struct, executes a memory barrier, and increments `SequenceNumber` to an **even** value.
2. Reader (`TelemetryManager`) reads `seq1`, copies the struct, reads `seq2`. If `seq1 != seq2` or `(seq1 & 1) != 0`, it retries (up to 3 times; if still busy, reuses the previous valid frame for that tick).

---

## 2. Telemetry Data Contract (`ValidatedTelemetrySnapshot`)

### 2.1 Dynamic Per-Frame Fields (Directly from Official SCS SDK)

| Field | SDK Channel | Type | Unit / Range | Usage in TCU |
| :--- | :--- | :--- | :--- | :--- |
| `EngineRpm` | `truck.engine.rpm` | `float` | RPM | Primary shift & protection input |
| `SpeedMs` | `truck.speed` | `float` | m/s (signed) | Speed thresholds, stop detection, reverse guard |
| `EngineGear` | `truck.engine.gear` | `int` | `-R..0..+F` | Authoritative physical gear & shift verification |
| `DisplayedGear` | `truck.displayed.gear` | `int` | `-R..0..+F` | Dashboard display & transition awareness |
| `InputThrottle` | `truck.input.throttle` | `float` | `0.0..1.0` | Cross-validation against XInput throttle |
| `EffectiveThrottle` | `truck.effective.throttle` | `float` | `0.0..1.0` | Cruise control / game limiter awareness |
| `InputBrake` | `truck.input.brake` | `float` | `0.0..1.0` | Cross-validation against XInput brake |
| `EffectiveBrake` | `truck.effective.brake` | `float` | `0.0..1.0` | Braking deceleration detection |
| `EffectiveClutch` | `truck.effective.clutch` | `float` | `0.0..1.0` | Detect active clutch slip during shifts |
| `EngineEnabled` | `truck.engine.enabled` | `bool` | `true/false` | Engine-off fail-safe |
| `ElectricEnabled` | `truck.electric.enabled` | `bool` | `true/false` | Ignition state |
| `CruiseControlSpeedMs` | `truck.cruise_control` | `float` | m/s (`0` = off) | Prevent aggressive S-mode upshift/downshift fights when CC is active |
| `MotorBrakeActive` | `truck.motor.brake` | `bool` | `true/false` | Engine braking demand |
| `RetarderLevel` | `truck.retarder` | `uint` | `0..max` | Engine braking / downhill demand |
| `LocalLinearAccel` | `truck.local.linear.acceleration` | `Vector3` | m/s² | Longitudinal accel/decel & hill load awareness |
| `IsPaused` | `EVENT_paused` / `EVENT_started` | `bool` | `true/false` | Immediate TCU suspension when paused |

### 2.2 Static / Semi-Static Configuration Fields (`SCS_TELEMETRY_EVENT_configuration`)

| Field | Config ID & Attribute | Type | Usage in TCU |
| :--- | :--- | :--- | :--- |
| `TruckId`, `BrandId`, `BrandName`, `ModelName` | `truck`: `id`, `brand.id`, `brand`, `name` | `string` | Vehicle profile matching & UI display |
| `EngineRpmMax` | `truck`: `rpm.limit` | `float` | Redline protection & proportional shift map scaling |
| `ForwardGearCount` | `truck`: `gears.forward` | `uint` | Upper gear bound & vehicle classification |
| `ReverseGearCount` | `truck`: `gears.reverse` | `uint` | Reverse gear bound |
| `ForwardGearRatios` | `truck`: `forward.ratio[]` | `float[32]` | Exact target-gear RPM prediction for kickdown & preselection |
| `ReverseGearRatios` | `truck`: `reverse.ratio[]` | `float[8]` | Reverse ratio metadata |
| `DifferentialRatio` | `truck`: `differential.ratio` | `float` | Drivetrain fingerprinting |
| `ShifterType` | `controls`: `shifter.type` | `string` | **Critical:** Must equal `"manual"` (Sequential) |
| `CargoMassKg` | `job`: `cargo.mass` | `float` | Load-aware launch & shift aggressiveness (`0` = bobtail) |

### 2.3 Derived / Estimated Fields (Not Exported by SCS SDK)

1. **`EstimatedIdleRpm` (`float`):**
   * *Why estimated:* SCS Telemetry SDK does not export `rpm_idle`.
   * *Algorithm:* Seeded from active Vehicle Profile (default `600 RPM` for diesel `rpm.limit < 3000`, `800 RPM` for high-revving vehicles `rpm.limit >= 4000`). Continuously refined via a slow Exponential Moving Average ($\alpha = 0.05$) whenever `EngineEnabled == true && EngineGear == 0 && |SpeedMs| < 0.2 && InputThrottle < 0.02 && EngineRpm > 300 && EngineRpm < 1300`.
2. **`RpmRatePerSec` (`float`):**
   * Computed over a 50 ms sliding window ($\Delta\text{RPM}/\Delta t$) to detect rapid RPM climb (pre-upshift lead) or rapid RPM drop (deceleration).
3. **`VehicleConfigHash` (`ulong`):**
   * Hash of `(TruckId, EngineRpmMax, ForwardGearCount, DifferentialRatio, ForwardGearRatios[])` used to detect truck/engine/transmission swaps instantaneously.

---

## 3. Lifecycle & Edge-Case Handling

| Condition | Detection Mechanism | Telemetry Manager Action |
| :--- | :--- | :--- |
| **Game Startup** | Poll `MemoryMappedFile.OpenExisting("Local\\VirtualTCU_Telemetry")` at 2 Hz until available and `SdkActive == true`. | Transition `TelemetryState` from `Disconnected` → `Connected`; wait for initial `truck` configuration event before marking `Ready`. |
| **Game Shutdown** | `SdkActive == false` (written by plugin on `scs_telemetry_shutdown`) OR `SequenceNumber` stops advancing and `eurotrucks2` process exits. | Transition immediately to `Disconnected`; zero-out stale telemetry; trigger TCU fail-safe. |
| **Stale Telemetry** | `IsPaused == false` AND `SequenceNumber` unchanged for `> 250 ms` (configurable). | Transition to `Stale`; immediately inhibit all shift commands. |
| **Game Pause / Menu** | `IsPaused == true` (from `SCS_TELEMETRY_EVENT_paused`). | Transition to `Paused`; freeze TCU timers and inhibit shift commands without triggering a fault. |
| **Vehicle / Gearbox Swap** | `ConfigVersion` increments and `VehicleConfigHash` changes. | Emit `VehicleChangedEvent`; reset `EstimatedIdleRpm`; reload Vehicle Profile; reset TCU shift state to `Neutral/Idle`. |
| **Invalid / Corrupt Data** | `NaN`/`Infinity` in RPM or speed, `EngineRpm < 0`, `ForwardGearCount == 0`, or `EngineRpmMax <= 500`. | Reject frame; increment invalid-frame counter; after 3 consecutive invalid frames, enter `InvalidData` fail-safe. |

---

## 4. Phase 2 Prototyping Compatibility Note

For rapid Phase 2 validation (before compiling `VirtualTCU.ScsPlugin.dll`), `VirtualTCU.Telemetry` will support a **pluggable `ITelemetryProvider`** allowing an initial `RenCloudSharedMemoryProvider` (reading `Local\SCSTelemetry` from the existing open-source `scs-sdk-plugin`) to be tested immediately on Day 1, and then swapped cleanly to `VirtualTcuPluginProvider` once the unified Telemetry + Input C++ plugin is built.
