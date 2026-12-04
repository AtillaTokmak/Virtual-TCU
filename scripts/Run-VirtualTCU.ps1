param(
    [ValidateSet("M", "D", "S")]
    [string]$Mode = "M",
    [switch]$DryRun,
    [double]$OverlayLeft = 24,
    [double]$OverlayTop = 24,
    [double]$OverlayOpacity = 0.90
)

$ErrorActionPreference = "Stop"
if ([System.Threading.Thread]::CurrentThread.ApartmentState -ne [System.Threading.ApartmentState]::STA) {
    $argList = @("-STA", "-ExecutionPolicy", "Bypass", "-File", $MyInvocation.MyCommand.Path, "-Mode", $Mode, "-OverlayLeft", $OverlayLeft, "-OverlayTop", $OverlayTop, "-OverlayOpacity", $OverlayOpacity)
    if ($DryRun) { $argList += "-DryRun" }
    powershell.exe @argList
    exit $LASTEXITCODE
}

$repoRoot = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$logDir = Join-Path $repoRoot "logs"
$settingsPath = Join-Path $repoRoot "config\virtualtcu.settings.json"

$sources = @(
    (Join-Path $repoRoot "src\VirtualTCU.Core\Models.cs"),
    (Join-Path $repoRoot "src\VirtualTCU.Core\TcuStateMachine.cs"),
    (Join-Path $repoRoot "src\VirtualTCU.Telemetry\HubTelemetryParser.cs"),
    (Join-Path $repoRoot "src\VirtualTCU.Telemetry\HttpTelemetryReader.cs"),
    (Join-Path $repoRoot "src\VirtualTCU.Input\WheelConfiguration.cs"),
    (Join-Path $repoRoot "src\VirtualTCU.Input\IWheelInputReader.cs"),
    (Join-Path $repoRoot "src\VirtualTCU.Input\XInputWheelReader.cs"),
    (Join-Path $repoRoot "src\VirtualTCU.Input\DirectInputWheelReader.cs"),
    (Join-Path $repoRoot "src\VirtualTCU.Execution\ForegroundWindowGuard.cs"),
    (Join-Path $repoRoot "src\VirtualTCU.Execution\ShiftExecution.cs"),
    (Join-Path $repoRoot "src\VirtualTCU.App\VirtualTcuController.cs"),
    (Join-Path $repoRoot "src\VirtualTCU.App\AppSettingsStore.cs"),
    (Join-Path $repoRoot "src\VirtualTCU.App\OverlayDiagnostics.cs"),
    (Join-Path $repoRoot "src\VirtualTCU.App\OverlayWindow.cs"),
    (Join-Path $repoRoot "src\VirtualTCU.App\DashboardWindow.cs")
)

Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase, System.Xaml

$refs = @(
    "System",
    "System.Core",
    "System.Xaml",
    "WindowsBase",
    "PresentationCore",
    "PresentationFramework"
)

Add-Type -Path $sources -ReferencedAssemblies $refs

$cfg = if ($DryRun) { [VirtualTCU.Core.TcuConfig]::CreateSafeDefault() } else { [VirtualTCU.Core.TcuConfig]::CreateLiveDefault() }
$cfg.InitialMode = [Enum]::Parse([VirtualTCU.Core.DrivingMode], $Mode)
$cfg.OverlayLeft = $OverlayLeft
$cfg.OverlayTop = $OverlayTop
$cfg.OverlayOpacity = $OverlayOpacity

[VirtualTCU.App.DashboardWindow]::LaunchApp($cfg, $logDir, $settingsPath)
