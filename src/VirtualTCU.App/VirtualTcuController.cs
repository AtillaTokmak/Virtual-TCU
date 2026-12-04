using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using VirtualTCU.Core;
using VirtualTCU.Execution;
using VirtualTCU.Input;
using VirtualTCU.Telemetry;

namespace VirtualTCU.App
{
    public sealed class DashboardSnapshot
    {
        public TelemetrySnapshot Telemetry { get; set; }
        public InputSnapshot Input { get; set; }
        public TcuTickResult Tcu { get; set; }
        public bool IsDryRun { get; set; }
        public bool IsEts2Foreground { get; set; }
        public ForegroundDecision ForegroundDecision { get; set; }
        public string ForegroundProcessName { get; set; }
        public long TelemetryFreshnessMs { get; set; }
        public TelemetryHealthStatus TelemetryHealth { get; set; }
        public DateTime LastSuccessfulTelemetryUtc { get; set; }
        public double TelemetryPollHz { get; set; }
        public long TelemetryLoopCount { get; set; }
        public long TelemetryFreshChangeCount { get; set; }
        public double TelemetryPollDurationMs { get; set; }
        public double ForegroundCheckDurationMs { get; set; }
        public double ControllerTickDurationMs { get; set; }
        public long SnapshotPublishedAtMs { get; set; }
        public string ActiveProfileName { get; set; }
        public string ActiveWheelProfileName { get; set; }
        public bool IsWheelProfileValid { get; set; }
        public RawControllerState RawInput { get; set; }
        public int DryRunCount { get; set; }
        public int LiveShiftCount { get; set; }
        public string LastShiftSummary { get; set; }
    }

    public sealed class VirtualTcuController : IDisposable
    {
        private const int VK_ESCAPE = 0x1B;
        private const int VK_F12 = 0x7B;

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        private readonly TcuConfig _config;
        private readonly HttpTelemetryReader _telemetry;
        private readonly XInputWheelReader _xinputReader;
        private readonly DirectInputWheelReader _directInputReader;
        private volatile IWheelInputReader _activeInput;
        private readonly TcuStateMachine _tcu;
        private readonly StructuredShiftLogger _logger;
        private readonly SendInputShiftBackend _backend;
        private readonly ConcurrentQueue<Action> _commandQueue = new ConcurrentQueue<Action>();
        private readonly ConcurrentQueue<string> _recentLogs = new ConcurrentQueue<string>();

        private Thread _workerThread;
        private volatile bool _running;
        private volatile DashboardSnapshot _latestSnapshot;
        private string _lastShiftSummary = "None";
        private long _telemetryLoopCount;
        private long _telemetryFreshChangeCount;
        private long _lastObservedFreshMs;
        private DateTime _lastSuccessfulTelemetryUtc = DateTime.MinValue;
        private long _pollWindowStartMs;
        private long _pollsInWindow;
        private double _telemetryPollHz;
        private bool _lastModeButtonDown;

        public event Action SnapshotPublished;

        public void LogDiagnostic(string eventName, string detail)
        {
            _logger.WriteDiagnostic(eventName, detail);
        }

        public IntPtr OverlayHwnd
        {
            get { return _backend.OverlayHwnd; }
            set { _backend.OverlayHwnd = value; }
        }

        public TcuConfig Config { get { return _config; } }

        public VirtualTcuController(TcuConfig config, string logDirectory, WheelProfile initialWheelProfile = null)
        {
            _config = config ?? TcuConfig.CreateSafeDefault();
            _telemetry = new HttpTelemetryReader(_config.TelemetryEndpointUrl);
            _xinputReader = new XInputWheelReader(_config, initialWheelProfile != null && !string.Equals(initialWheelProfile.Protocol, "DirectInput", StringComparison.OrdinalIgnoreCase) ? initialWheelProfile : null);
            _directInputReader = new DirectInputWheelReader(_config, initialWheelProfile != null && string.Equals(initialWheelProfile.Protocol, "DirectInput", StringComparison.OrdinalIgnoreCase) ? initialWheelProfile : null);
            _activeInput = (initialWheelProfile != null && string.Equals(initialWheelProfile.Protocol, "DirectInput", StringComparison.OrdinalIgnoreCase))
                ? (IWheelInputReader)_directInputReader
                : (IWheelInputReader)_xinputReader;
            _tcu = new TcuStateMachine(_config);
            _logger = new StructuredShiftLogger(logDirectory);
            _backend = new SendInputShiftBackend(_config, _logger);

            WheelProfile activeWheel = _activeInput.GetActiveProfileCopy();
            _latestSnapshot = new DashboardSnapshot
            {
                Telemetry = new TelemetrySnapshot(),
                Input = new InputSnapshot(),
                RawInput = _activeInput.LastRawState,
                Tcu = new TcuTickResult
                {
                    State = TcuState.DisarmedTelemetryOnly,
                    Mode = DrivingMode.D,
                    IsArmed = false,
                    SafetyInterlockReason = "Starting...",
                    LastEventMessage = "Startup: Telemetry-Only (Disarmed)"
                },
                IsDryRun = _config.DryRunMode,
                ActiveProfileName = _tcu.ActiveProfileName,
                ActiveWheelProfileName = activeWheel != null ? activeWheel.ProfileName : "Unknown",
                IsWheelProfileValid = _activeInput.IsActiveProfileValid,
                LastShiftSummary = "None"
            };
        }

        public WheelProfile GetActiveWheelProfile()
        {
            return _activeInput.GetActiveProfileCopy();
        }

        public ProfileValidationResult ApplyWheelProfile(WheelProfile profile)
        {
            ProfileValidationResult validation = WheelProfileValidator.Validate(profile);
            if (!validation.IsValid)
            {
                _logger.WriteDiagnostic("wheel_profile_rejected", validation.Summary);
                PushLog("Wheel profile rejected: " + validation.Summary);
                return validation;
            }

            WheelProfile copy = profile.Clone();
            IWheelInputReader targetReader = string.Equals(copy.Protocol, "DirectInput", StringComparison.OrdinalIgnoreCase)
                ? (IWheelInputReader)_directInputReader
                : (IWheelInputReader)_xinputReader;
            targetReader.ApplyProfile(copy);
            _activeInput = targetReader;
            _commandQueue.Enqueue(() =>
            {
                if (_tcu.IsArmed)
                {
                    _tcu.Disarm("Wheel profile changed — re-arm explicitly");
                }
                _logger.WriteDiagnostic("wheel_profile_applied",
                    string.Format("proto={0} name={1} slot={2} acc={3} brk={4} lb={5} rb={6} verified={7}",
                        copy.Protocol, copy.ProfileName, copy.SlotIndex, copy.Accelerator.Source, copy.Brake.Source,
                        copy.LeftPaddle, copy.RightPaddle, copy.IsVerifiedCompatible));
                PushLog("Wheel profile applied: " + copy.ProfileName + " (" + copy.Protocol + " Slot " + copy.SlotIndex + ")");
            });
            return validation;
        }

        public TransmissionScheduleSettings GetScheduleSettings()
        {
            return _tcu.GetScheduleSettingsCopy();
        }

        public void ApplyScheduleSettings(TransmissionScheduleSettings settings)
        {
            TransmissionScheduleSettings safe = (settings ?? TransmissionScheduleSettings.CreateDefault()).CloneAndClamp();
            _commandQueue.Enqueue(() =>
            {
                _tcu.ApplyScheduleSettings(safe);
                _logger.WriteDiagnostic("schedule_updated",
                    string.Format("D_up={0:F2}-{1:F2} D_dn={2:F2}/{3:F2} S_up={4:F2}-{5:F2}",
                        safe.DriveUpshiftLightNorm, safe.DriveUpshiftHeavyNorm,
                        safe.DriveDownshiftCoastNorm, safe.DriveDownshiftBrakingNorm,
                        safe.SportUpshiftLightNorm, safe.SportUpshiftHeavyNorm));
                PushLog("Transmission D/S schedule updated");
            });
        }

        public DashboardSnapshot LatestSnapshot { get { return _latestSnapshot; } }

        public bool TryDequeueLog(out string line)
        {
            return _recentLogs.TryDequeue(out line);
        }

        public void Start()
        {
            if (_running) return;
            _running = true;
            _workerThread = new Thread(ControlLoop)
            {
                IsBackground = true,
                Name = "VirtualTCU-ControlLoop",
                Priority = ThreadPriority.AboveNormal
            };
            _workerThread.Start();
            PushLog("Controller started in Telemetry-Only (DISARMED) + Dry-Run=" + _config.DryRunMode);
        }

        public void SetMode(DrivingMode mode)
        {
            _commandQueue.Enqueue(() =>
            {
                _tcu.SetMode(mode);
                PushLog("Mode -> " + mode);
            });
        }

        public void Arm()
        {
            _commandQueue.Enqueue(() =>
            {
                _tcu.Arm();
                PushLog("ARMED (" + (_config.DryRunMode ? "DRY-RUN" : "LIVE") + ")");
            });
        }

        public void EmergencyDisarm(string reason)
        {
            _commandQueue.Enqueue(() =>
            {
                _tcu.Disarm(reason);
                PushLog("EMERGENCY DISARM: " + reason);
            });
        }

        public void ResetFault()
        {
            _commandQueue.Enqueue(() =>
            {
                _tcu.ResetFault();
                PushLog("FAULT RESET (Disarmed)");
            });
        }

        public SafetyPolicySettings GetSafetyPolicy()
        {
            return _tcu.GetSafetyPolicyCopy();
        }

        public void ApplySafetyPolicy(SafetyPolicySettings policy)
        {
            SafetyPolicySettings safe = (policy ?? SafetyPolicySettings.CreateDefault()).CloneAndClamp();
            _commandQueue.Enqueue(() =>
            {
                _tcu.ApplySafetyPolicy(safe);
                _logger.WriteDiagnostic("safety_policy_updated",
                    string.Format("paused={0} engineOff={1} focusLost={2} missedLimit={3} confirmMs={4} staleMs={5}",
                        safe.GamePausedAction, safe.EngineOffAction, safe.FocusLostAction,
                        safe.MissedShiftFaultThreshold, safe.ShiftConfirmTimeoutMs, safe.TelemetryStaleTimeoutMs));
                PushLog("Safety policies updated");
            });
        }

        public void SetDryRun(bool dryRun)
        {
            _commandQueue.Enqueue(() =>
            {
                _backend.IsDryRun = dryRun;
                if (!dryRun && _tcu.IsArmed)
                {
                    // Force re-arm when switching from dry-run to live for safety
                    _tcu.Disarm("Switched to Live mode — re-arm explicitly");
                }
                PushLog("Dry-Run Mode -> " + (dryRun ? "ON (Safe)" : "OFF (Live SendInput Armed Required)"));
            });
        }

        private void ControlLoop()
        {
            Stopwatch clock = Stopwatch.StartNew();
            const int targetPeriodMs = 28; // ~35 Hz (matches validated ~32 Hz hub source)

            while (_running)
            {
                long tickStart = clock.ElapsedMilliseconds;

                Action cmd;
                while (_commandQueue.TryDequeue(out cmd))
                {
                    try { cmd(); } catch { }
                }

                // Global emergency disarm hotkeys (F12 / ESC) — works even while click-through overlay is unfocused
                bool f12Down = (GetAsyncKeyState(VK_F12) & 0x8000) != 0;
                bool escDown = (GetAsyncKeyState(VK_ESCAPE) & 0x8000) != 0;
                if (_tcu.IsArmed && (f12Down || escDown))
                {
                    string keyName = f12Down ? "F12" : "ESC";
                    _tcu.Disarm("Global Emergency Disarm (" + keyName + ")");
                    _logger.WriteDiagnostic("emergency_disarm", "Disarmed via global key " + keyName);
                    PushLog("EMERGENCY DISARM (" + keyName + ")");
                }

                Stopwatch stepSw = Stopwatch.StartNew();
                TelemetrySnapshot tel = _telemetry.Poll(tickStart);
                double telPollMs = stepSw.Elapsed.TotalMilliseconds;
                _telemetryLoopCount++;
                _pollsInWindow++;
                if (tickStart - _pollWindowStartMs >= 1000)
                {
                    _telemetryPollHz = (_pollsInWindow * 1000.0) / Math.Max(1, tickStart - _pollWindowStartMs);
                    _pollsInWindow = 0;
                    _pollWindowStartMs = tickStart;
                }
                if (tel.IsConnected)
                {
                    _lastSuccessfulTelemetryUtc = DateTime.UtcNow;
                    if (tel.LastFreshChangeTimestampMs != _lastObservedFreshMs)
                    {
                        _lastObservedFreshMs = tel.LastFreshChangeTimestampMs;
                        _telemetryFreshChangeCount++;
                    }
                }
                TelemetryHealthStatus telHealth = tel.EvaluateHealth(tickStart, _config.TelemetryStaleTimeoutMs);

                IWheelInputReader activeReader = _activeInput;
                InputSnapshot inp = activeReader.Poll(tickStart);
                RawControllerState rawState = activeReader.LastRawState;
                WheelProfile activeWheel = activeReader.GetActiveProfileCopy();
                if (rawState != null && rawState.IsConnected && activeWheel != null && activeWheel.OptionalModeButton != InputButtonSource.None)
                {
                    bool modeDown = string.Equals(activeReader.Protocol, "DirectInput", StringComparison.OrdinalIgnoreCase)
                        ? DirectInputWheelReader.IsDiButtonPressed(rawState.DiButtonsMask, activeWheel.OptionalModeButton)
                        : XInputWheelReader.IsButtonPressed(rawState.ButtonsMask, activeWheel.OptionalModeButton);
                    if (modeDown && !_lastModeButtonDown)
                    {
                        DrivingMode nextMode = _tcu.Mode == DrivingMode.D ? DrivingMode.S
                            : (_tcu.Mode == DrivingMode.S ? DrivingMode.M : DrivingMode.D);
                        _tcu.SetMode(nextMode);
                        PushLog("Mode Button -> " + nextMode);
                    }
                    _lastModeButtonDown = modeDown;
                }
                else
                {
                    _lastModeButtonDown = false;
                }

                stepSw.Restart();
                ForegroundCheckResult fgRes = _backend.CheckForeground();
                double fgCheckMs = stepSw.Elapsed.TotalMilliseconds;

                TcuTickResult res = _tcu.Tick(tel, inp, fgRes.IsSafeForLiveInput, tickStart);
                if (res.DisarmedThisTick)
                {
                    _logger.Write(new ShiftLogEntry
                    {
                        TimestampUtc = DateTime.UtcNow,
                        Mode = res.Mode,
                        State = res.State,
                        Direction = ShiftDirection.None,
                        PreGear = tel.EngineGear,
                        PostGear = tel.EngineGear,
                        Rpm = tel.EngineRpm,
                        SpeedKmh = tel.SpeedKmh,
                        ThrottlePct = inp.ThrottleNormalized * 100f,
                        BrakePct = inp.BrakeNormalized * 100f,
                        DryRun = _backend.IsDryRun,
                        Outcome = ShiftOutcome.BlockedByInterlock,
                        Reason = "DISARM: " + res.LastDisarmReason
                    });
                    PushLog("DISARMED: " + res.LastDisarmReason);
                }
                if (res.ShiftCommand != null)
                {
                    ShiftOutcome outcome = _backend.ExecuteShift(res.ShiftCommand, tel, inp, res.Mode, res.State);
                    _tcu.OnShiftDispatchOutcome(outcome, clock.ElapsedMilliseconds);
                    _lastShiftSummary = string.Format("{0} G{1}->G{2} [{3}] ({4})",
                        res.ShiftCommand.Direction,
                        res.ShiftCommand.FromGear,
                        res.ShiftCommand.TargetGear,
                        outcome,
                        res.ShiftCommand.Reason);
                    PushLog(_lastShiftSummary);
                }

                double tickDurMs = clock.Elapsed.TotalMilliseconds - tickStart;
                _latestSnapshot = new DashboardSnapshot
                {
                    Telemetry = tel,
                    Input = inp,
                    Tcu = res,
                    IsDryRun = _backend.IsDryRun,
                    IsEts2Foreground = fgRes.IsSafeForLiveInput,
                    ForegroundDecision = fgRes.Decision,
                    ForegroundProcessName = fgRes.ProcessName,
                    TelemetryFreshnessMs = tel.FreshnessAgeMs(tickStart),
                    TelemetryHealth = telHealth,
                    LastSuccessfulTelemetryUtc = _lastSuccessfulTelemetryUtc,
                    TelemetryPollHz = _telemetryPollHz,
                    TelemetryLoopCount = _telemetryLoopCount,
                    TelemetryFreshChangeCount = _telemetryFreshChangeCount,
                    TelemetryPollDurationMs = telPollMs,
                    ForegroundCheckDurationMs = fgCheckMs,
                    ControllerTickDurationMs = tickDurMs,
                    SnapshotPublishedAtMs = clock.ElapsedMilliseconds,
                    ActiveProfileName = _tcu.ActiveProfileName,
                    ActiveWheelProfileName = activeWheel != null ? activeWheel.ProfileName : "Unknown",
                    IsWheelProfileValid = activeReader.IsActiveProfileValid,
                    RawInput = rawState,
                    DryRunCount = _backend.DryRunCommandsLoggedCount,
                    LiveShiftCount = _backend.LiveInputsDispatchedCount,
                    LastShiftSummary = _lastShiftSummary
                };

                Action handler = SnapshotPublished;
                if (handler != null)
                {
                    try { handler(); } catch { }
                }

                int elapsed = (int)(clock.ElapsedMilliseconds - tickStart);
                int sleep = targetPeriodMs - elapsed;
                if (sleep > 1) Thread.Sleep(sleep);
            }
        }

        private void PushLog(string msg)
        {
            _recentLogs.Enqueue(DateTime.Now.ToString("HH:mm:ss.fff") + " | " + msg);
            string dummy;
            while (_recentLogs.Count > 100) _recentLogs.TryDequeue(out dummy);
        }

        public void Dispose()
        {
            _running = false;
            if (_workerThread != null && _workerThread.IsAlive)
                _workerThread.Join(1000);
        }
    }
}
