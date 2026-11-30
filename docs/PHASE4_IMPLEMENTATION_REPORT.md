# Virtual TCU — Phase 4: ETS2-Native Gear Selection & DCT Mechatronic Controller Report

**Project:** Virtual TCU
**Target Hardware:** Rampage V900-S (XInput Slot 0, VID `0x11FF`, PID `0x0511`)
**Telemetry Source:** Badgers SCS Telemetry Hub `v0.1.3` (`http://127.0.0.1:38471/snapshot`)
**Mode:** Dry-Run Enabled (`DryRunMode = true`), Startup Disarmed (`IsArmed = false`), Zero Live Inputs Sent

---

## 1. Phase 4 Corrections & Implemented Behavior

1. **ETS2-Native Gearbox Separation:**
   * Actual ETS2 gear states (`R`, `N`, `1`, `2`, `3`, ...) are read directly from `engine_gear` telemetry and displayed separately from virtual controller modes (`D`, `S`, `M`). No fake PRNDS gearbox is fabricated.
2. **Corrected ARM / DISARM & Paddle Shifting:**
   * Removed the prior single-paddle-disarm behavior that conflicted with paddle shifting.
   * **`LB + RB` together:** Simultaneous rising edges within `200 ms` + continuous hold for `500 ms` → **ARMs** the controller and consumes the gesture until both paddles release (never triggers a shift).
   * **`LB` alone while armed:** Requests one downshift (`N → R`, `G → G-1`) — **does NOT disarm**.
   * **`RB` alone while armed:** Requests one upshift (`R → N`, `N → 1`, `G → G+1`) — **does NOT disarm**.
   * **`LB` / `RB` while disarmed:** Never arms and never sends any game input.
   * **Safety-Triggered Disarm Only:** Disarms exclusively on genuine safety interlocks (stale telemetry, wrong foreground window in live mode, game paused, engine off, invalid/unavailable telemetry, incompatible `shifter_type != "manual"`, wheel disconnect, consecutive missed-shift fault, emergency `ESC`/`F12`, or explicit user disarm).
3. **Neutral & Reverse Transition Handling:**
   * `N` (`0`) and `R` (`< 0`) preserve armed state, suspend forward automatic D/S scheduling, never auto-shift into forward gears, track `PendingTransition` (e.g., `N -> 1 (Up)`, `N -> R (Down)`), and prevent duplicate commands while a transition is pending.
   * Unexpected `N` or `R` during a forward shift cancels the stale forward request and enters safe `NeutralHold` / `ReverseHold` **without disarming**.
4. **Verified `SendInput` Key Codes & Flags (`controls.sii` Untouched):**
   * **Shift Up (Left Shift):** `wVk = 0`, `wScan = 0x2A`, `dwFlags = KEYEVENTF_SCANCODE` (`0x0008`) / `KEYEVENTF_SCANCODE | KEYEVENTF_KEYUP` (`0x000A`), non-extended (`ShiftUpExtended = false`).
   * **Shift Down (Left Ctrl):** `wVk = 0`, `wScan = 0x1D`, `dwFlags = KEYEVENTF_SCANCODE` (`0x0008`) / `KEYEVENTF_SCANCODE | KEYEVENTF_KEYUP` (`0x000A`), non-extended (`ShiftDownExtended = false`).
5. **Dashboard Updates ([DashboardWindow.cs](../src/VirtualTCU.App/DashboardWindow.cs)):**
   * Separate **ACTUAL ETS2 GEAR** (`R`/`N`/`1`/`2`...) and **CONTROLLER MODE** (`D`/`S`/`M`) displays, plus **Pending Gear Transition**, live `LB`/`RB` badges, `ARM GESTURE DETECTED` hold progress bar, Last Shift Request, and Last Safety Interlock / Disarm Reason.

---

## 2. Changed Files

* [Models.cs](../src/VirtualTCU.Core/Models.cs) — Added `PendingTransition` to `TcuTickResult`.
* [TcuStateMachine.cs](../src/VirtualTCU.Core/TcuStateMachine.cs) — Replaced single-paddle disarm with `ProcessArmGesture` (`LB+RB` 200 ms / 500 ms), enabled non-disarming `LB`/`RB` shifting while armed, safety-only disarming, `N`/`R` transition tracking & unexpected `N`/`R` safe hold.
* [DashboardWindow.cs](../src/VirtualTCU.App/DashboardWindow.cs) — Separated Actual ETS2 Gear vs. Controller Mode and added Pending Gear Transition display.
* [TestRunner.cs](../src/VirtualTCU.Tests/TestRunner.cs) — Expanded suite to 32 automated tests covering all Phase 4 requirements.

---

## 3. Automated Test Results (`scripts/Run-Tests.ps1`)

**32 PASSED, 0 FAILED (Total 32)** | **Live Game Inputs Sent: `0`**

All required Phase 4 tests passed, including:
* `Gear.NeutralToReverseDoesNotDisarmAndTracksPending` — **PASS**
* `Gear.NeutralToFirstDoesNotDisarmAndTracksPending` — **PASS**
* `Gear.ReverseToNeutralDoesNotDisarm` — **PASS**
* `Gear.NeutralTo1To2PreservesArmedState` — **PASS**
* `Gear.ReversePreventsForwardAutomaticScheduling` — **PASS**
* `Gear.NeutralSuspendsAutomaticScheduling` — **PASS**
* `Gear.UnexpectedNeutralOrReverseDoesNotDisarm` — **PASS**
* `Paddle.ArmedLbDownshiftDoesNotDisarm` — **PASS**
* `Paddle.ArmedRbUpshiftDoesNotDisarm` — **PASS**
* `Paddle.SimultaneousLbRbWithin200msAndHeld500msArmsAndConsumes` — **PASS**
* `Paddle.DisarmedSingleLbOrRbNeverArmsOrShifts` — **PASS**
* `Safety.StaleTelemetryDisarms`, `Safety.PausedGameDisarms`, `Safety.EngineOffDisarms`, `Safety.IncompatibleShifterDisarms`, `Safety.ForegroundLostDisarmsInLiveMode`, `Safety.EmergencyDisarmHaltsControlAndRecordsReason` — **ALL PASS**
