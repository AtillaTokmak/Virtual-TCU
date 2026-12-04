$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)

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
    (Join-Path $repoRoot "src\VirtualTCU.App\DashboardWindow.cs"),
    (Join-Path $repoRoot "src\VirtualTCU.App\OverlayWindow.cs"),
    (Join-Path $repoRoot "src\VirtualTCU.Tests\TestRunner.cs")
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
$exitCode = [VirtualTCU.Tests.TestRunner]::RunAll()
exit $exitCode
