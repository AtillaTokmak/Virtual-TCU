# Virtual TCU — Phase 1: Vehicle Compatibility & Profile System Specification

**Project:** Virtual TCU
**Document Version:** 0.1
**Design Principle:** Capability-Based Adaptation (Zero Hardcoded Trucks)

---

## 1. Compatibility Philosophy

Euro Truck Simulator 2 supports a vast ecosystem of official trucks (6-, 12-, 12+2-, 16-, and 18-speed transmissions) as well as community vehicle mods (cars, vans, buses, high-RPM engines). Virtual TCU **never** hardcodes a single vehicle model. Instead, compatibility is determined strictly by **telemetry capability**:

1. **Tier 1 — Full Capability (Optimal):** Vehicle reports valid `rpm.limit > 500`, `gears.forward >= 2`, and valid `forward.ratio[]` array (`ratio[i] > 0`, monotonically decreasing). Enables exact ratio-based kickdown, over-rev prediction, crawler detection, and gear preselection.
2. **Tier 2 — Reduced Capability (Ratio-Agnostic Fallback):** Vehicle reports valid `rpm.limit` and `gears.forward`, but `forward.ratio[]` is missing, zeroed, or malformed (rare modded vehicles). TCU operates using conservative normalized-RPM shift curves and single-step kickdown fallback.
3. **Tier 3 — Incompatible:** Vehicle reports `gears.forward < 2` (e.g., single-speed EV) or `shifter.type != "manual"`. TCU enters `SafeStandby` and informs the user why automatic shifting is suspended.

---

## 2. Automatic Vehicle Classification (Generic Profile Synthesis)

When no user-saved profile matches the current vehicle, `VehicleProfileManager` synthesizes an appropriate profile automatically from telemetry configuration attributes:

| Detected Class | Detection Criteria (Telemetry) | Synthesized Defaults |
| :--- | :--- | :--- |
| **Heavy Diesel Truck (Standard)** | `rpm.limit < 3000` & `gears.forward >= 10` | `IdleRpm = 600`, diesel torque-band curves, crawler-gear detection enabled, load-sensitive upshift offset enabled. |
| **Light/Medium Diesel (6–9 Speed)** | `rpm.limit < 3500` & `gears.forward < 10` | `IdleRpm = 650`, slightly wider gear spacing hysteresis (`+0.04`), standard launch in Gear 1. |
| **High-RPM Modded Vehicle (Car / Sport)** | `rpm.limit >= 4000` | `IdleRpm = 850`, sportier S-mode curve (upshift up to `0.92` $\text{RPM}_{\text{norm}}$), faster shift cooldown (`200 ms`), crawler detection disabled. |

### Crawler Gear Detection (12+2 / 14-Speed / 16-Speed Trucks)
* Many ETS2 heavy-duty gearboxes include 1–2 ultra-short crawler gears (e.g., `forward.ratio[0] > 14.0`, `forward.ratio[1] > 11.0`).
* When `forward.ratio[]` is available, any starting gear with `ratio > 13.5` is tagged as a **crawler gear**.
* In `S` mode when unloaded (`CargoMassKg < 5000`), upshift thresholds in crawler gears are lowered (`0.42` $\text{RPM}_{\text{norm}}$) so the truck briskly exits crawler ratios instead of screaming at redline at 5 km/h.

---

## 3. Profile Resolution Hierarchy

On every `VehicleChangedEvent` (triggered by a change in `VehicleConfigHash`):

```mermaid
flowchart TD
    Detect["Telemetry Config Event<br/>(TruckId, RpmLimit, GearCount, Ratios)"] --> Exact{"1. Exact Match?<br/>(VehicleConfigHash)"}
    Exact -->|Yes| LoadExact["Load User-Tuned Profile"]
    Exact -->|No| TruckMatch{"2. Truck + Gearbox Match?<br/>(TruckId + ForwardGearCount)"}
    TruckMatch -->|Yes| LoadTruck["Load Truck Profile<br/>(Rebind Live Ratios)"]
    TruckMatch -->|No| BrandMatch{"3. Class Template Match?<br/>(RPM Limit + Gear Count)"}
    BrandMatch -->|Yes| Synth["Synthesize Capability Profile<br/>from Class Template"]
    BrandMatch -->|No| Generic["Load Conservative Generic Profile"]
    LoadExact --> Apply["Apply Live Telemetry Overrides<br/>(Always Trust Live rpm.limit & ratios)"]
    LoadTruck --> Apply
    Synth --> Apply
    Generic --> Apply
```

**Safety Invariant:** Even when a saved JSON profile is loaded, **live telemetry `rpm.limit` and `gears.forward` always supersede stale profile bounds** if the player upgrades their engine or transmission at a service shop.

---

## 4. JSON Vehicle Profile Schema (`profiles/*.json`)

```json
{
  "schemaVersion": 1,
  "profileId": "scania_s_12speed_sport",
  "displayName": "Scania S — 12-Speed Sports DCT",
  "matchCriteria": {
    "truckId": "scania.s_2016",
    "minForwardGears": 12,
    "maxForwardGears": 12,
    "minRpmLimit": 2000,
    "maxRpmLimit": 2600
  },
  "engine": {
    "defaultIdleRpm": 580,
    "rpmLimitOverride": null,
    "redlineGuardFraction": 0.97
  },
  "modes": {
    "D": {
      "upshiftCurve": [0.45, 0.52, 0.62, 0.72, 0.80],
      "downshiftCoast": 0.22,
      "downshiftBraking": 0.32,
      "shiftCooldownMs": 450,
      "oppositeLockoutMs": 900,
      "gearRetentionMs": 600,
      "kickdownThreshold": 0.92,
      "kickdownMaxRpmFraction": 0.76
    },
    "S": {
      "upshiftCurve": [0.58, 0.66, 0.76, 0.84, 0.90],
      "downshiftCoast": 0.34,
      "downshiftBraking": 0.48,
      "shiftCooldownMs": 250,
      "oppositeLockoutMs": 550,
      "gearRetentionMs": 1800,
      "kickdownThreshold": 0.90,
      "kickdownRapidRatePerSec": 3.5,
      "kickdownMaxRpmFraction": 0.84
    }
  },
  "timing": {
    "shiftPulseMs": 40,
    "shiftVerifyTimeoutMs": 650,
    "manualOverrideTimeoutSec": 10.0
  },
  "crawlerGearRatioThreshold": 13.5
}
```

Users can edit any tuning parameter live in the dashboard and save it as a new profile bound to the current vehicle configuration without restarting ETS2 or Virtual TCU.
