param(
    [ValidateSet("input-snapshot", "input-interactive", "telemetry-snapshot", "telemetry-monitor", "shift-pulse", "hub-snapshot", "hub-freshness", "hub-stream")]
    [string]$Mode = "hub-snapshot",
    [string]$ScanCodeHex = "36",
    [int]$PulseMs = 40,
    [int]$DurationSec = 8
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path

switch ($Mode) {
    "input-snapshot" {
        Add-Type -Path (Join-Path $root "InputDiag\InputDiag.cs")
        [VirtualTcu.InputDiag.Program]::Main(@())
    }
    "input-interactive" {
        Add-Type -Path (Join-Path $root "InputDiag\InputDiag.cs")
        [VirtualTcu.InputDiag.Program]::Main(@("--interactive"))
    }
    "telemetry-snapshot" {
        Add-Type -Path (Join-Path $root "TelemetryShiftDiag\TelemetryShiftDiag.cs")
        [VirtualTcu.TelemetryShiftDiag.Program]::Main(@())
    }
    "telemetry-monitor" {
        Add-Type -Path (Join-Path $root "TelemetryShiftDiag\TelemetryShiftDiag.cs")
        [VirtualTcu.TelemetryShiftDiag.Program]::Main(@("--monitor"))
    }
    "shift-pulse" {
        Add-Type -Path (Join-Path $root "TelemetryShiftDiag\TelemetryShiftDiag.cs")
        [VirtualTcu.TelemetryShiftDiag.Program]::Main(@("--shift-pulse", $ScanCodeHex, "--pulse-ms", "$PulseMs"))
    }
    "hub-snapshot" {
        Add-Type -Path (Join-Path $root "HubTelemetryDiag\HubTelemetryDiag.cs")
        [VirtualTcu.HubTelemetryDiag.Program]::Main(@())
    }
    "hub-freshness" {
        Add-Type -Path (Join-Path $root "HubTelemetryDiag\HubTelemetryDiag.cs")
        [VirtualTcu.HubTelemetryDiag.Program]::Main(@("--freshness", "--duration", "$DurationSec"))
    }
    "hub-stream" {
        Add-Type -Path (Join-Path $root "HubTelemetryDiag\HubTelemetryDiag.cs")
        [VirtualTcu.HubTelemetryDiag.Program]::Main(@("--stream", "--duration", "$DurationSec"))
    }
}
