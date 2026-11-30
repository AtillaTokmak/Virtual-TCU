# Virtual TCU — Phase 2: Telemetry Plugin Investigation & Validation Report

**Project:** Virtual TCU
**Date (UTC):** `2026-11-30`
**Diagnostic Prototype:** [TelemetryShiftDiag.cs](../prototypes/TelemetryShiftDiag/TelemetryShiftDiag.cs)

---

## 1. Root-Cause Finding: Why `Local\SCSTelemetry` Was `NOT_FOUND`

Forensic inspection of the ETS2 plugin directory, `TruckyTelemetry.dll` binary metadata/strings, and `<Documents>\Euro Truck Simulator 2\game.log.txt` **definitively resolved** why `Local\SCSTelemetry` returned `NOT_FOUND`:

1. **Plugin Directory Contents (Verified Fact):**
   Only **one** DLL exists in `<ETS2_INSTALL_DIR>\bin\win_x64\plugins\`:
   * **`TruckyTelemetry.dll`** — Size: `2,001,920` bytes | LastWrite: `2026-11-17 19:18:20` | FileVersion: `2.0.2.0` | Description: `Trucky Telemetry Plugin for SCS Games` | Company: `Trucky`.
2. **Is `TruckyTelemetry.dll` an SCS SDK Plugin? (Verified Fact — YES):**
   * Binary string/export scan confirms `scs_telemetry_init` and `scs_telemetry_shutdown`.
   * `game.log.txt` (lines 877–890) confirms ETS2 loaded it cleanly and registered SCS telemetry channels (`[TRUCKY] Channels registered`; live job & truck change events logged at lines 1811–1830, including `Forward Gear count: 6`, `Reverse Gear count: 1`).
3. **Does `TruckyTelemetry.dll` v2.0.2.0 Create `Local\SCSTelemetry`? (Verified Fact — NO):**
   * Binary inspection of `TruckyTelemetry.dll` (both ASCII and UTF-16LE) shows **zero references** to `Local\SCSTelemetry`, `SCSTelemetry`, or `CreateFileMapping`.
   * `game.log.txt` lines 891–892 prove its actual IPC transport is an **embedded WebSocket server**:
     ```text
     891: 00:00:29.528 : [TRUCKY] [Websocket Server] - Intializing Wss Server
     892: 00:00:29.529 : [TRUCKY] [Websocket Server] - Wss Server ready to accept connections
     ```
   * **Correction of Prior Assumption:** Phase 2 initially assumed `TruckyTelemetry.dll` created `Local\SCSTelemetry` (as older `scs-sdk-plugin`-derived Trucky builds did). Version `2.0.2.0` does **not**—this is the exact, sole reason `Local\SCSTelemetry` was `NOT_FOUND`.
4. **Installed ETS2 Version & Plugin Compatibility (Verified Fact):**
   * Installed ETS2 version (`game.log.txt` line 462 & 878): **`Euro Truck Simulator 2 init ver.1.62.3.3s`** (rev. `7173c707daa0`).
   * `TruckyTelemetry.dll` v2.0.2.0 explicitly supports ETS2 1.62 (`line 883: [TRUCKY] Game minor version: 62 -> layout V161`). Only one non-fatal channel lookup error occurred (`line 886: channel 'truck.adblue.consumption.average' not found`).
5. **Does TruckersMP Block Plugin Loading? (Verified Fact — NO, Not for `TruckyTelemetry.dll`):**
   * `game.log.txt` lines 49–101 and line 881 (`[TRUCKY] Is TruckersMP: 1`) prove this session ran under **TruckersMP**, and ETS2 **loaded and initialized `TruckyTelemetry.dll` normally without blocking it**.
   * *Note (Distinguishing Fact vs. Assumption):* While TruckersMP did **not** block `TruckyTelemetry.dll`, whether TruckersMP allows an additional third-party plugin (`scs-telemetry.dll` from `RenCloud/scs-sdk-plugin`) is **not yet experimentally verified** on this host and must be tested in normal ETS2 single-player first.

---

## 2. Verified Facts vs. Assumptions Summary

| Statement | Classification | Source / Evidence |
| :--- | :---: | :--- |
| Only `TruckyTelemetry.dll` (v2.0.2.0) is present in `bin\win_x64\plugins\` | **Verified Fact** | Directory listing & PE VersionInfo |
| ETS2 `1.62.3.3s` under TruckersMP loaded `TruckyTelemetry.dll` cleanly | **Verified Fact** | `game.log.txt` lines 462, 877–892 |
| `TruckyTelemetry.dll` v2.0.2.0 uses a WebSocket server and does **not** create `Local\SCSTelemetry` | **Verified Fact** | Binary ASCII/UTF-16LE scan + `game.log.txt` lines 891–892 |
| ETS2 `g_trans` was set to `"1"` (not Sequential) in the logged profile | **Verified Fact** | `game.log.txt` line 722 (`uset g_trans "1"`) |
| `RenCloud/scs-sdk-plugin` (`scs-telemetry.dll`) will create `Local\SCSTelemetry` on ETS2 `1.62.3.3s` | **Assumption (To Be Tested)** | Needs single-player ETS2 test after user approves installation |
| TruckersMP will permit `scs-telemetry.dll` alongside `TruckyTelemetry.dll` | **Assumption (To Be Tested)** | Test in normal single-player ETS2 first, then optionally TruckersMP |

---

## 3. SCS SDK Threading Restrictions (Verified)

All native SCS Telemetry SDK plugins must strictly follow official SCS SDK threading rules:
* **Not thread-safe:** All SCS SDK calls and callbacks execute exclusively on ETS2's **main thread**.
* **No worker-thread SDK calls:** Never invoke SDK functions from arbitrary worker threads; marshal data across threads/processes via lock-free shared memory only.

---

## 4. Proposed Clean Single-Player Telemetry Test (Awaiting User Approval — No Files Modified)

> **No game files have been modified and no plugins have been installed.**

To establish verified, low-latency `Local\SCSTelemetry` shared memory reading before attempting any shift input:

1. **Proposed Plugin Addition (Explicit Change for User Approval):**
   * Download the official 64-bit release of `scs-telemetry.dll` (`RenCloud/scs-sdk-plugin` latest release) and place **one file** at:
     `<ETS2_INSTALL_DIR>\bin\win_x64\plugins\scs-telemetry.dll`
   * *(No existing files modified; `TruckyTelemetry.dll` remains untouched; easily reversible by deleting `scs-telemetry.dll`.)*
2. **Clean Single-Player Verification Procedure (No Shift Input Yet):**
   * Launch **normal ETS2 single-player** (not TruckersMP) to isolate any multiplayer client variables.
   * Load into the truck cabin and accept the SCS SDK telemetry prompt.
   * Check `game.log.txt` to confirm `loading 'scs-telemetry'` succeeds without SDK errors.
   * Run read-only telemetry verification:
     ```powershell
     powershell -ExecutionPolicy Bypass -File .\prototypes\Run-Phase2Diagnostics.ps1 -Mode telemetry-snapshot
     powershell -ExecutionPolicy Bypass -File .\prototypes\Run-Phase2Diagnostics.ps1 -Mode telemetry-monitor
     ```
   * Confirm `STATUS: CONNECTED`, `sdkActive=1`, `gameId=1`, live RPM/gear/speed/pause updates, and monotonic frame rate (~30–60+ Hz).
---

## 5. Evaluation of Reusing `TruckyTelemetry.dll` v2.0.2.0 WebSocket Stream

### 5.1 Protocol Investigation (Verified Facts vs. Unverified Details)
* **Transport Library & Scheme (Verified Fact):** C++ RTTI symbols inside `TruckyTelemetry.dll` confirm `websocketpp::server<websocketpp::config::asio>` (plain unencrypted **`ws://`**, not `asio_tls` / `wss://`, despite the log string `"Wss Server"`).
* **Log File (Verified Fact):** `%APPDATA%\TruckyTelemetry\last_log.log` exists on disk but is currently `0 bytes`.
* **Listening Address, Port, Path & Handshake (Unverified — Not Guessed):** No plaintext port or public endpoint URI is exposed in DLL strings or public documentation, and `eurotrucks2.exe` was not running during the `netstat -ano` check. Per engineering rules, no undocumented endpoint was guessed and no speculative WebSocket client was built.

### 5.2 Virtual TCU Required Field Coverage in `TruckyTelemetry.dll` v2.0.2.0 (Binary Verified)

| Virtual TCU Requirement | SCS SDK Channel / Attribute | Present in `TruckyTelemetry.dll`? |
| :--- | :--- | :---: |
| Engine RPM & RPM Limit | `truck.engine.rpm`, `rpm.limit` | **YES** (`rpm`, `rpm_limit`) |
| Vehicle Speed | `truck.speed` | **YES** (`speed`, `real_speed`) |
| Current Engine & Displayed Gear | `truck.engine.gear`, `truck.displayed.gear` | **YES** (`gear`, `displayed_gear`) |
| Forward / Reverse Gear Count | `gears.forward`, `gears.reverse` | **YES** (`forward_gear_count`, `reverse_gear_count`) |
| Shifter Type | `shifter.type` | **YES** (`shifter_type`) |
| Engine Enabled & Pause State | `truck.engine.enabled`, `paused` | **YES** (`engine_enabled`, `game_paused`) |
| **Forward / Reverse Gear Ratios** | `forward.ratio`, `reverse.ratio` | **NO (ABSENT)** |
| **Differential Ratio** | `differential.ratio` | **NO (ABSENT)** |
| **Throttle (Input / Effective)** | `truck.input.throttle`, `truck.effective.throttle` | **NO (ABSENT)** |
| **Brake (Input / Effective)** | `truck.input.brake`, `truck.effective.brake` | **NO (ABSENT)** |
| **Clutch (Input / Effective)** | `truck.input.clutch`, `truck.effective.clutch` | **NO (ABSENT)** |
| **Local Linear Acceleration** | `truck.local.linear.acceleration` | **NO (ABSENT)** |

### 5.3 Reuse Verdict: **NOT RECOMMENDED**
Reusing `TruckyTelemetry.dll` v2.0.2.0's internal WebSocket stream is **not viable as Virtual TCU's primary telemetry source** because:
1. It **omits critical transmission channels** (`forward.ratio`, `differential.ratio`, `throttle`, `brake`, `clutch`, `local.linear.acceleration`), disabling exact ratio-based kickdown RPM prediction, over-rev math, and crawler-gear detection.
2. Its WebSocket protocol/port is an **undocumented internal IPC** subject to breaking changes on any Trucky auto-update.
---

## 6. Controlled Installation of `Badgers-SCS-Telemetry-Hub` (`v0.1.3`)

**Installation Timestamp (UTC):** `2026-11-30T19:52Z`
**Scope:** Installed **only** `scs_telemetry_hub.dll` (`v0.1.3`). No `RenCloud` or other plugins installed. No game settings or Windows security policies modified.

### 6.1 Pre-Install Backup & Post-Install Verification
* **Pre-existing Plugin (Verified Unchanged Byte-for-Byte):**
  * `<ETS2_INSTALL_DIR>\bin\win_x64\plugins\TruckyTelemetry.dll`
  * Size: `2,001,920` bytes | LastWrite: `2026-11-17T19:18:20+03:00`
  * SHA-256 (Before & After): `30609DF0C2A921FE77947A626198D08EAC8092A0A9C0DA84A5FFAB46488A3A9D`
* **Installed Plugin Asset (`v0.1.3` Official Release):**
  * Path: `<ETS2_INSTALL_DIR>\bin\win_x64\plugins\scs_telemetry_hub.dll`
  * Size: `692,736` bytes
  * SHA-256: `357B97ADAFA8A3F9648E155FA4B07BBA43A4D610D3E15B229D2CAC102A817371`
  * PE Architecture: `PE32+` (`0x020B`), Machine `0x8664` (`AMD64 / x64`)
  * Verified PE Exports (2): `scs_telemetry_init`, `scs_telemetry_shutdown`
* **Actual Underlying SDK Version (Verified from `Cargo.lock`):**
  * Crates: `scs-sdk-plugin 0.1.1`, `scs-sdk 0.1.1`, `scs-sdk-sys 0.1.1` → compiled against **official SCS Telemetry SDK 1.14**. *(Note: SDK 1.15 is only referenced in author source comments as a manual header diff for `car_job.market`, not as the compiled SDK target.)*

### 6.2 Exact Rollback Procedure
To completely revert the ETS2 plugin directory to its exact pre-installation state:
```powershell
Remove-Item "<ETS2_INSTALL_DIR>\bin\win_x64\plugins\scs_telemetry_hub.dll"
```
Verify `TruckyTelemetry.dll` remains untouched (`SHA-256 = 30609DF0C2A921FE77947A626198D08EAC8092A0A9C0DA84A5FFAB46488A3A9D`).

### 6.3 Live Single-Player Verification Results (`2026-11-30`)

#### A. Plugin Load & Coexistence (`game.log.txt` lines 839–878) — **PASS**
```text
839: loading 'scs_telemetry_hub' '<ETS2_INSTALL_DIR>/bin/win_x64/plugins/scs_telemetry_hub.dll'
840: loading 'TruckyTelemetry' '<ETS2_INSTALL_DIR>/bin/win_x64/plugins/TruckyTelemetry.dll'
841: [scs-sdk-plugin] starting plugin name="SCS Telemetry Hub" version="0.1.3" framework_version="0.1.1"
842: [scs-sdk-plugin] detected game_display_name="Euro Truck Simulator 2 1.62.3.3s" game_id="eut2" telemetry_api=1.1 telemetry_schema=1.22
843: [scs-telemetry-hub] initialized, serving http://127.0.0.1:38471/snapshot and /stream
845: [scs-sdk-plugin] initialized plugin name="SCS Telemetry Hub" version="0.1.3" events=6 channels=335
846: [TRUCKY] Game: Euro Truck Simulator 2 1.62.3.3s
849: [TRUCKY] Is TruckersMP: 0
878: [TRUCKY] [Websocket Server] - Wss Server ready to accept connections
```
* **Verified:** Both `scs_telemetry_hub.dll` (v0.1.3, 6 events, 335 channels) and `TruckyTelemetry.dll` (v2.0.2.0) loaded cleanly side-by-side in normal ETS2 `1.62.3.3s` single-player with zero conflicts.

#### B. Endpoint Latency & Freshness Validation — **PASS (Endpoint)** / **PENDING (Moving Engine-Running Test)**

| Metric | Measured Result | Notes |
| :--- | :--- | :--- |
| Endpoint Availability | `http://127.0.0.1:38471/snapshot` **OK** | Valid JSON (`6,143` bytes) |
| HTTP `/snapshot` Latency | **Median `0.79 ms`**, **P95 `1.27 ms`** | Loopback HTTP request latency |
| `/snapshot` Poll Rate | **`31.9 Hz`** | Diagnostic polling loop |
| Distinct JSON Payload Changes | **`31.5 Hz`** | Source payload freshness |
| Distinct `engine_rpm` Changes | **`14.8 Hz`** | Recorded before full moving test |
| `/stream` (SSE) Event Rate | **`7.48 Hz`** | Confirms `/stream` is ~10 Hz throttled; `/snapshot` is superior for TCU |
| `shifter_type` | **`"manual"`** | ETS2 Sequential gearbox authority verified |
| `forward_gear_count` | **`6`** | Matches active vehicle |
| `engine_enabled` / `engine_rpm` | `false` / `0` during initial snapshot | **Requires live in-cabin moving test with engine running** |

#### C. Remaining Live Telemetry Gate (Before Any Shift Input or Phase 3)
* Start engine in-cabin (`engine_enabled == true`), drive and shift manually through gears while running read-only `hub-freshness` to verify realistic live RPM, speed, gear transitions, and moving source freshness. **Zero shift input sent yet.**
