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
        private readonly XInputWheelReader _input;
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
            _input = new XInputWheelReader(_config, initialWheelProfile);
            _tcu = new TcuStateMachine(_config);
            _logger = new StructuredShiftLogger(logDirectory);
            _backend = new SendInputShiftBackend(_config, _logger);

            WheelProfile activeWheel = _input.GetActiveProfileCopy();
            _latestSnapshot = new DashboardSnapshot
            {
                Telemetry = new TelemetrySnapshot(),
                Input = new InputSnapshot(),
                RawInput = _input.LastRawState,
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
                IsWheelProfileValid = _input.IsActiveProfileValid,
                LastShiftSummary = "None"
            };
        }

        public WheelProfile GetActiveWheelProfile()
        {
            return _input.GetActiveProfileCopy();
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
            _input.ApplyProfile(copy);
            _commandQueue.Enqueue(() =>
            {
                if (_tcu.IsArmed)
                {
                    _tcu.Disarm("Wheel profile changed — re-arm explicitly");
                }
                _logger.WriteDiagnostic("wheel_profile_applied",
                    string.Format("name={0} slot={1} acc={2} brk={3} lb={4} rb={5} verified={6}",
                        copy.ProfileName, copy.SlotIndex, copy.Accelerator.Source, copy.Brake.Source,
                        copy.LeftPaddle, copy.RightPaddle, copy.IsVerifiedCompatible));
                PushLog("Wheel profile applied: " + copy.ProfileName + " (Slot " + copy.SlotIndex + ")");
            });
            return validation;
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
                if (tel.IsConnected && tel.LastFreshChangeTimestampMs != _lastObservedFreshMs)
                {
                    _lastObservedFreshMs = tel.LastFreshChangeTimestampMs;
                    _telemetryFreshChangeCount++;
                }

                InputSnapshot inp = _input.Poll(tickStart);
                RawControllerState rawState = _input.LastRawState;
                WheelProfile activeWheel = _input.GetActiveProfileCopy();
                if (rawState != null && rawState.IsConnected && activeWheel != null && activeWheel.OptionalModeButton != InputButtonSource.None)
                {
                    bool modeDown = XInputWheelReader.IsButtonPressed(rawState.ButtonsMask, activeWheel.OptionalModeButton);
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
                    TelemetryLoopCount = _telemetryLoopCount,
                    TelemetryFreshChangeCount = _telemetryFreshChangeCount,
                    TelemetryPollDurationMs = telPollMs,
                    ForegroundCheckDurationMs = fgCheckMs,
                    ControllerTickDurationMs = tickDurMs,
                    SnapshotPublishedAtMs = clock.ElapsedMilliseconds,
                    ActiveProfileName = _tcu.ActiveProfileName,
                    ActiveWheelProfileName = activeWheel != null ? activeWheel.ProfileName : "Unknown",
                    IsWheelProfileValid = _input.IsActiveProfileValid,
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
