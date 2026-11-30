# Virtual TCU — Phase 2: Consolidation Results & Phase 3 Go/No-Go Decision

**Project:** Virtual TCU
**Target Hardware:** Rampage V900-S Steering Wheel (XInput Mode)
**Date (UTC):** `2026-11-30`

---

## 1. Phase 2 Progress Summary

* **Hardware Input Validation (Rampage V900-S):** **PASS (100% Verified)** — XInput Slot 0, VID `0x11FF` / PID `0x0511`, `RT` peak 255 (Gas), `LT` peak 255 (Brake), simultaneous `LT + RT` verified, `LB` / `RB` single rising edge verified, resting noise = `0`.
* **Telemetry Endpoint & Plugin Coexistence (`scs_telemetry_hub.dll` v0.1.3):** **PASS** — Loaded cleanly alongside `TruckyTelemetry.dll` on ETS2 `1.62.3.3s` single-player (`game.log.txt` lines 839–878). `/snapshot` returns valid JSON (`6,143` bytes) at **0.79 ms median / 1.27 ms P95** HTTP latency, `31.5 Hz` distinct payload updates, `7.48 Hz` SSE `/stream`, `shifter_type = "manual"`, `forward_gear_count = 6`.
* **Live Engine-Running Moving Telemetry:** **PENDING** — Initial snapshot had `engine_enabled = false`, `engine_rpm = 0`. Awaiting live in-cabin moving run to verify `engine_enabled = true`, live RPM/speed/gear changes, and moving source freshness.
* **Shift Backend Tests (`SendInput`):** **HELD** — Zero shift input sent until live engine-running telemetry is validated.

---

## 2. Phase 2 Exit Gate Checklist

| Gate Item | Status | Evidence Reference |
| :--- | :---: | :--- |
| SCS Input API vs. external injection distinction documented | **PASS** | [PHASE2_SHIFT_BACKEND_TESTS.md](../docs/PHASE2_SHIFT_BACKEND_TESTS.md) |
| SCS SDK single-thread/main-thread rule verified & codified | **PASS** | [ARCHITECTURE.md](../docs/ARCHITECTURE.md) (ADR-005) |
| Rampage V900-S VID/PID (`0x11FF`/`0x0511`) & XInput Slot 0 verified | **PASS** | [PHASE2_INPUT_VALIDATION.md](../docs/PHASE2_INPUT_VALIDATION.md) |
| `RT` (Gas), `LT` (Brake), Simultaneous `LT+RT`, `LB`/`RB`, Zero Noise verified | **PASS** | [PHASE2_INPUT_VALIDATION.md](../docs/PHASE2_INPUT_VALIDATION.md) |
| `scs_telemetry_hub.dll` v0.1.3 load & coexistence with `TruckyTelemetry.dll` | **PASS** | `game.log.txt` lines 839–878; [PHASE2_TELEMETRY_VALIDATION.md](../docs/PHASE2_TELEMETRY_VALIDATION.md) |
| `/snapshot` endpoint latency (`0.79 ms` median), `shifter_type = manual`, `/stream` rate (`7.48 Hz`) | **PASS** | [PHASE2_TELEMETRY_VALIDATION.md](../docs/PHASE2_TELEMETRY_VALIDATION.md) |
| Live in-cabin engine-running moving telemetry (`engine_enabled=true`, RPM, speed, gear) | **PENDING LIVE DRIVE** | Next step (read-only) |
| Live ETS2 Sequential mode `SendInput` shift & zero duplicate shift verified | **HELD (AWAITING LIVE TELEMETRY)** | Held until live moving telemetry passes |
| Command-to-telemetry confirmation latency measured | **HELD (AWAITING LIVE TELEMETRY)** | Held until live moving telemetry passes |
| .NET 8 SDK installed & WDAC execution path resolved | **PENDING (HOST SETUP)** | Required before Phase 3 implementation |

---

## 3. Phase 3 Go / No-Go Recommendation

### Recommendation: **NO-GO (HOLD AT TELEMETRY & SHIFT LATENCY GATE)**

**Rationale:**
Physical Rampage V900-S input validation is now **PASS**, and the telemetry blocker has been cleanly diagnosed (`TruckyTelemetry.dll` v2.0.2.0 uses WebSockets rather than `Local\SCSTelemetry`, and TruckersMP did not block plugin loading). However, **Phase 3 must remain on hold** until:

1. You approve adding `scs-telemetry.dll` (`RenCloud/scs-sdk-plugin`, 64-bit) to `<ETS2_INSTALL_DIR>\bin\win_x64\plugins\` (or choose an alternative telemetry transport).
2. Read-only telemetry (`telemetry-snapshot` and `telemetry-monitor`) is verified live in **normal ETS2 single-player**.
3. Only after telemetry is verified, `SendInput` sequential shifting and command-to-telemetry confirmation latency are measured in ETS2 Sequential mode (`LB`/`RB` unbound in ETS2).
4. .NET 8 SDK & WDAC build execution path are ready for Phase 3.
