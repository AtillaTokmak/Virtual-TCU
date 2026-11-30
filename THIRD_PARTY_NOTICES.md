# Third-Party Notices

Virtual TCU's core application has **zero third-party NuGet dependencies** and uses only standard .NET / WPF libraries and Windows Win32 APIs (`user32.dll`, `xinput1_4.dll`).

## External Runtime Dependency (Installed Separately by User)

### Badgers SCS Telemetry Hub (`scs_telemetry_hub.dll`)
- **Purpose:** Provides local read-only HTTP JSON telemetry (`http://127.0.0.1:38471/snapshot`) from Euro Truck Simulator 2 via the official SCS Telemetry SDK.
- **Verified Version:** `v0.1.3` (Windows x64)
- **Verified SHA-256:** `357B97ADAFA8A3F9648E155FA4B07BBA43A4D610D3E15B229D2CAC102A817371`
- **License:** MIT License
- **Distribution:** Not bundled in this source repository. Users download the official Windows x64 release directly from the upstream project and install `scs_telemetry_hub.dll` into `<ETS2_INSTALL_DIR>\bin\win_x64\plugins\`.

## Trademarks & Game Notice
- **Euro Truck Simulator 2** and the **SCS Telemetry SDK** are property of SCS Software. Virtual TCU is an independent, community-built external controller and is not affiliated with or endorsed by SCS Software.
- Virtual TCU is a **game-only** simulation tool and must never be used with real vehicle hardware.
