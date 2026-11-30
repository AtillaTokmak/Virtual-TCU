# Virtual TCU — Phase 5: Live Controller & Compact ETS2 Overlay Report

**Project:** Virtual TCU
**Target Hardware:** Rampage V900-S (XInput Slot 0, VID `0x11FF`, PID `0x0511`)
**Telemetry Source:** Badgers SCS Telemetry Hub `v0.1.3` (`http://127.0.0.1:38471/snapshot`)
**Active Live Config:** `virtualtcu.live.json` (local reference only — not included in the public repository; runtime defaults are provided by `TcuConfig.CreateLiveDefault()` with `DryRunMode = false`, `StartupArmed = false`, `InitialMode = M`)

---

## 1. Phase 5 Deliverables Implemented

1. **Compact Non-Activating WPF Overlay ([OverlayWindow.cs](../src/VirtualTCU.App/OverlayWindow.cs)):**
   * Transparent, always-on-top, click-through Trucky-inspired compact status card (`278 px` wide).
   * Displays: `VIRTUAL TCU`, `ARMED / DISARMED`, `LIVE / DRY-RUN / TELEMETRY ONLY`, Controller Mode (`D`/`S`/`M`), Actual ETS2 Gear (`R`/`N`/`1`/`2`...), live `RPM` + bar, Telemetry status (`TEL: OK/PAUSED/STALE/OFFLINE`), and active ARM gesture / pending shift / disarm reason.
   * Enforces Win32 extended styles `WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW` plus `WM_MOUSEACTIVATE → MA_NOACTIVATE` hook — zero DLL injection, zero graphics hooking, zero focus stealing.
   * Position (`-OverlayLeft`, `-OverlayTop`) and opacity (`-OverlayOpacity`) are configurable.
   * *Display Mode Limitation (Transparent Note):* Standard non-hooking WPF topmost overlays render over ETS2 in **Borderless Windowed / Windowed** mode. If ETS2 is in exclusive DX11 fullscreen, Windows may place the exclusive swapchain above topmost HWNDs (switching ETS2 Graphics → Fullscreen OFF / Borderless resolves this without any hooking).
2. **Strict Foreground Detection ([ForegroundWindowGuard.cs](../src/VirtualTCU.Execution/ForegroundWindowGuard.cs)):**
   * Inspects `GetForegroundWindow()`, owning PID, process name, and window title.
   * Explicitly distinguishes `TargetGameFocused` (`eurotrucks2.exe` — safe), `OverlayUnexpectedlyFocused` (overlay HWND — diagnostic warning, **still blocks live input**), and `OtherAppFocused` (any other app — **blocks live input & disarms**).
   * Logs every foreground-window transition to `logs/virtualtcu-YYYYMMDD.jsonl`.
3. **Live `SendInput` Backend ([ShiftExecution.cs](../src/VirtualTCU.Execution/ShiftExecution.cs)):**
   * Shift Up: **Left Shift (`0x2A`)**, Shift Down: **Left Ctrl (`0x1D`)**, `wVk = 0`, `KEYEVENTF_SCANCODE`, non-extended.
   * Guaranteed key-up release in `finally` block (verified via unit test with `MockKeyDispatcher`).
   * `CreateLiveDefault()` sets `MaxConsecutiveMissedShifts = 1` so any unverified shift timeout immediately stops issuing commands and disarms.
4. **Global Emergency Disarm ([VirtualTcuController.cs](../src/VirtualTCU.App/VirtualTcuController.cs)):**
   * Polls `GetAsyncKeyState(VK_F12)` and `GetAsyncKeyState(VK_ESCAPE)` directly inside the control loop (zero invasive keyboard hooks) so **`F12` or `ESC` immediately disarms** even while the overlay is click-through and ETS2 has focus.

---

## 2. Automated Test Suite Results (`scripts/Run-Tests.ps1`)

**Result:** **37 PASSED, 0 FAILED (Total 37)** | **Live OS `SendInput` Calls During Tests: `0`**

New Phase 5 tests verified:
* `Phase5.OverlayExStylesEnforceNoActivateTransparentToolWindow` — **PASS**
* `Phase5.ForegroundGuardDistinguishesEts2OverlayAndOtherApps` — **PASS**
* `Phase5.FocusLossBlocksLiveSendInput` — **PASS**
* `Phase5.LiveBackendKeyDownAndGuaranteedKeyUp_LShiftAndLCtrl` — **PASS**
* `Phase5.LiveConfigStartsDisarmedManualAndDisarmsOnSingleTimeout` — **PASS**

---

## 3. Launch, Emergency Disarm & Controlled Single-Player Live Test Procedure

### Prerequisites (Single-Player ETS2 Only — Do NOT Test TruckersMP Yet)
1. Launch **normal ETS2 single-player** in **Sequential** transmission mode.
2. In ETS2 **Options → Keys & Buttons**:
   * Bind **Shift Up** → **Left Shift**
   * Bind **Shift Down** → **Left Ctrl**
   * **Unbind `LB` (`joy2.b5`) and `RB` (`joy2.b6`)** from ETS2 shifting.
3. *(Recommended for overlay visibility)* Ensure ETS2 is in **Windowed / Borderless** display mode.

### Launch Compact Live Overlay (Starts DISARMED in Manual `M` Mode)
```powershell
powershell -STA -ExecutionPolicy Bypass -File .\scripts\Run-VirtualTCU.ps1 -Ui Overlay -Mode M
```
*(Optional flags: `-DryRun` for safe dry-run mode, `-Ui Dashboard` for full dashboard, `-OverlayLeft 24 -OverlayTop 24 -OverlayOpacity 0.90`.)*

### Safe Disarm Controls (Work At Any Time)
* Press **`F12`** (global emergency disarm — works without Alt-Tabbing).
* Press **`ESC`** (opens ETS2 pause menu + triggers immediate disarm).
* Alt-Tab away from ETS2 (foreground guard immediately disarms).
* Close the PowerShell terminal window (disarms and exits cleanly).

### Controlled Single-Player Live Manual Test Steps
1. Confirm overlay shows **`DISARMED` | `TELEMETRY ONLY` | `MODE M` | `TEL: OK`** with live RPM and actual ETS2 gear (`N`).
2. Click into ETS2 (engine running, stopped in Neutral `N`).
3. Hold **both `LB + RB` together for 500 ms** → confirm overlay shows `ARMING...` then transitions to **`ARMED` | `LIVE`**, with zero shift sent.
4. Tap **`RB` once** → verify ETS2 shifts **`N → 1`** (single upshift, confirmed via telemetry).
5. Tap **`LB` once** → verify ETS2 shifts **`1 → N`** (single downshift, confirmed via telemetry).
6. Press **`F12`** to **DISARM** immediately and inspect `logs\virtualtcu-YYYYMMDD.jsonl` before proceeding to automatic `D` / `S` mode.
