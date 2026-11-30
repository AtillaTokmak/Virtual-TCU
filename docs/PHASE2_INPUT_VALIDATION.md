# Virtual TCU — Phase 2: Rampage V900-S Input Validation Report

**Project:** Virtual TCU
**Target Hardware:** Rampage V900-S Steering Wheel (XInput Mode)
**Secondary Reference Notice:** PXN V900 is referenced only as non-authoritative OEM background; all results below were measured on the user's physical **Rampage V900-S**.
**Diagnostic Prototype:** [InputDiag.cs](../prototypes/InputDiag/InputDiag.cs)

---

## 1. Physical Bench Validation Summary — **PASS**

Executed on the user's physical **Rampage V900-S** in XInput mode (`2026-11-30`), corroborated by ETS2 `game.log.txt` device enumeration (`<Documents>\Euro Truck Simulator 2\game.log.txt`, lines 505 & 532).

### Verified Hardware Identity
* **Device Name in ETS2 (`di8`):** `Controller (Wired Wheel)`
* **DirectInput/HID Product GUID:** `{051111FF-0000-0000-0000-504944564944}` → **USB VID = `0x11FF`, PID = `0x0511`** (verified fact from `game.log.txt` line 505)
* **XInput Slot:** **Slot 0** (`CONNECTED`), recognized in ETS2 as `xinput_gamepad_1` (`Using XInput version 1.4.0`, line 22 & 532)

---

## 2. Rampage V900-S Verification Matrix

| # | Validation Requirement | Expected Behavior | Actual Observed Result | Status |
| :---: | :--- | :--- | :--- | :---: |
| 1 | XInput Slot & Connection | Connected on Slot `0..3` | **XInput Slot 0 connected** | **PASS** |
| 2 | USB VID / PID | Actual Rampage V900-S VID/PID | **VID = `0x11FF`, PID = `0x0511`** (`Controller (Wired Wheel)`) | **PASS** |
| 3 | Resting Noise Baseline | Low/zero resting trigger jitter | **Resting noise = 0** | **PASS** |
| 4 | Accelerator via `RT` (`bRightTrigger`) | Analog `0..255` sweep | **RT, peak 255** | **PASS** |
| 5 | Brake via `LT` (`bLeftTrigger`) | Analog `0..255` sweep | **LT, peak 255** | **PASS** |
| 6 | Simultaneous Accelerator + Brake (`LT + RT`) | Independent trigger reporting, no cancellation | **Simultaneous accelerator + brake works** | **PASS** |
| 7 | Left Wing via `LB` (`0x0100`) | Single rising edge, no auto-repeat | **LB, one rising edge** | **PASS** |
| 8 | Right Wing via `RB` (`0x0200`) | Single rising edge, no auto-repeat | **RB, one rising edge** | **PASS** |

---

## 3. Conclusion

The **Rampage V900-S** in **XInput** mode satisfies 100% of Virtual TCU's physical input requirements (`RT`, `LT`, simultaneous `LT+RT`, `LB`, `RB`, zero resting noise). **No additional Windows input API (DirectInput/Raw Input) is required for reading the Rampage V900-S pedals or paddles.**
