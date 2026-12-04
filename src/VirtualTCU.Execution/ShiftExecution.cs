using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using VirtualTCU.Core;

namespace VirtualTCU.Execution
{
    public interface IKeyInputDispatcher
    {
        uint SendScanCode(ushort scanCode, bool extended, bool keyUp);
    }

    public sealed class Win32SendInputDispatcher : IKeyInputDispatcher
    {
        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint KEYEVENTF_SCANCODE = 0x0008;

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public InputUnion U;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        public uint SendScanCode(ushort scanCode, bool extended, bool keyUp)
        {
            uint flags = KEYEVENTF_SCANCODE;
            if (extended) flags |= KEYEVENTF_EXTENDEDKEY;
            if (keyUp) flags |= KEYEVENTF_KEYUP;

            INPUT[] inputs = new INPUT[1];
            inputs[0].type = INPUT_KEYBOARD;
            inputs[0].U.ki.wVk = 0; // Required 0 when using KEYEVENTF_SCANCODE
            inputs[0].U.ki.wScan = scanCode;
            inputs[0].U.ki.dwFlags = flags;
            inputs[0].U.ki.time = 0;
            inputs[0].U.ki.dwExtraInfo = IntPtr.Zero;
            return SendInput(1, inputs, Marshal.SizeOf(typeof(INPUT)));
        }
    }

    public interface IShiftBackend
    {
        bool IsDryRun { get; set; }
        ForegroundCheckResult CheckForeground();
        bool IsTargetWindowForeground();
        ShiftOutcome ExecuteShift(ShiftRequest request, TelemetrySnapshot tel, InputSnapshot input, DrivingMode mode, TcuState state);
    }

    public sealed class StructuredShiftLogger
    {
        private readonly string _logDirectory;
        private readonly object _sync = new object();

        public StructuredShiftLogger(string logDirectory)
        {
            _logDirectory = logDirectory;
            if (!Directory.Exists(_logDirectory))
                Directory.CreateDirectory(_logDirectory);
        }

        public void Write(ShiftLogEntry entry)
        {
            if (entry == null) return;
            string line = string.Format(CultureInfo.InvariantCulture,
                "{{\"ts\":\"{0}\",\"event\":\"shift\",\"mode\":\"{1}\",\"state\":\"{2}\",\"dir\":\"{3}\",\"preGear\":{4},\"postGear\":{5},\"rpm\":{6:F1},\"speedKmh\":{7:F1},\"throttlePct\":{8:F1},\"brakePct\":{9:F1},\"dryRun\":{10},\"outcome\":\"{11}\",\"reason\":\"{12}\"}}",
                entry.TimestampUtc.ToString("O"),
                entry.Mode,
                entry.State,
                entry.Direction,
                entry.PreGear,
                entry.PostGear,
                entry.Rpm,
                entry.SpeedKmh,
                entry.ThrottlePct,
                entry.BrakePct,
                entry.DryRun ? "true" : "false",
                entry.Outcome,
                EscapeJson(entry.Reason));
            AppendLine(line);
        }

        public void WriteDiagnostic(string eventName, string detail)
        {
            string line = string.Format(CultureInfo.InvariantCulture,
                "{{\"ts\":\"{0}\",\"event\":\"{1}\",\"detail\":\"{2}\"}}",
                DateTime.UtcNow.ToString("O"),
                EscapeJson(eventName),
                EscapeJson(detail));
            AppendLine(line);
        }

        private void AppendLine(string line)
        {
            string filePath = Path.Combine(_logDirectory, "virtualtcu-" + DateTime.UtcNow.ToString("yyyyMMdd") + ".jsonl");
            lock (_sync)
            {
                File.AppendAllText(filePath, line + Environment.NewLine, Encoding.UTF8);
            }
        }

        private static string EscapeJson(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ");
        }
    }

    /// <summary>
    /// Controlled Win32 SendInput shift backend with injectable key dispatcher,
    /// strict ForegroundWindowGuard, guaranteed key-up release, and structured audit logging.
    /// </summary>
    public sealed class SendInputShiftBackend : IShiftBackend
    {
        private readonly TcuConfig _config;
        private readonly StructuredShiftLogger _logger;
        private readonly ForegroundWindowGuard _fgGuard;
        private readonly IKeyInputDispatcher _dispatcher;
        private readonly Func<ForegroundCheckResult> _foregroundProvider;
        private long _lastCommandTickMs;

        public bool IsDryRun
        {
            get { return _config.DryRunMode; }
            set { _config.DryRunMode = value; }
        }

        public IntPtr OverlayHwnd
        {
            get { return _fgGuard.OverlayHwnd; }
            set { _fgGuard.OverlayHwnd = value; }
        }

        public int LiveInputsDispatchedCount { get; private set; }
        public int DryRunCommandsLoggedCount { get; private set; }

        public SendInputShiftBackend(
            TcuConfig config,
            StructuredShiftLogger logger,
            IKeyInputDispatcher dispatcher = null,
            Func<ForegroundCheckResult> foregroundProvider = null)
        {
            if (config == null) throw new ArgumentNullException("config");
            _config = config;
            _logger = logger;
            _fgGuard = new ForegroundWindowGuard(_config.TargetProcessName, logger);
            _dispatcher = dispatcher ?? new Win32SendInputDispatcher();
            _foregroundProvider = foregroundProvider ?? new Func<ForegroundCheckResult>(_fgGuard.CheckLiveForeground);
        }

        public ForegroundCheckResult CheckForeground()
        {
            return _foregroundProvider();
        }

        public bool IsTargetWindowForeground()
        {
            return CheckForeground().IsSafeForLiveInput;
        }

        public ShiftOutcome ExecuteShift(ShiftRequest request, TelemetrySnapshot tel, InputSnapshot input, DrivingMode mode, TcuState state)
        {
            if (request == null || request.Direction == ShiftDirection.None)
                return ShiftOutcome.None;

            long nowMs = request.RequestedAtMs;
            if (_lastCommandTickMs > 0 && (nowMs - _lastCommandTickMs) < _config.MinShiftCommandIntervalMs)
            {
                Log(request, tel, input, mode, state, ShiftOutcome.BlockedByInterlock, "MinShiftCommandIntervalMs guard");
                return ShiftOutcome.BlockedByInterlock;
            }

            if (_config.DryRunMode)
            {
                _lastCommandTickMs = nowMs;
                DryRunCommandsLoggedCount++;
                Log(request, tel, input, mode, state, ShiftOutcome.DryRunLogged, "DRY-RUN: " + request.Reason);
                return ShiftOutcome.DryRunLogged;
            }

            // Live-mode defense-in-depth safety checks
            ForegroundCheckResult fg = CheckForeground();
            if (!fg.IsSafeForLiveInput)
            {
                Log(request, tel, input, mode, state, ShiftOutcome.BlockedByInterlock,
                    "Foreground blocked: " + fg.Decision + " (proc='" + fg.ProcessName + "')");
                return ShiftOutcome.BlockedByInterlock;
            }
            if (tel == null || !tel.IsConnected || tel.GamePaused || !tel.EngineEnabled)
            {
                Log(request, tel, input, mode, state, ShiftOutcome.BlockedByInterlock, "Telemetry unsafe at dispatch");
                return ShiftOutcome.BlockedByInterlock;
            }

            ushort scan = (request.Direction == ShiftDirection.Up) ? _config.ShiftUpScanCode : _config.ShiftDownScanCode;
            bool ext = (request.Direction == ShiftDirection.Up) ? _config.ShiftUpExtended : _config.ShiftDownExtended;

            bool keyDownSent = false;
            try
            {
                uint d = _dispatcher.SendScanCode(scan, ext, keyUp: false);
                keyDownSent = (d == 1);
                if (!keyDownSent)
                {
                    Log(request, tel, input, mode, state, ShiftOutcome.ExecutionError, "SendInput key-down returned 0");
                    return ShiftOutcome.ExecutionError;
                }
                Thread.Sleep(Math.Max(15, _config.ShiftPulseDurationMs));
            }
            finally
            {
                // GUARANTEED KEY-UP: always release key if key-down succeeded
                if (keyDownSent)
                {
                    _dispatcher.SendScanCode(scan, ext, keyUp: true);
                }
            }

            _lastCommandTickMs = nowMs;
            LiveInputsDispatchedCount++;
            Log(request, tel, input, mode, state, ShiftOutcome.Dispatched,
                string.Format("LIVE PULSE (scan=0x{0:X2}): {1}", scan, request.Reason));
            return ShiftOutcome.Dispatched;
        }

        private void Log(ShiftRequest req, TelemetrySnapshot tel, InputSnapshot input, DrivingMode mode, TcuState state, ShiftOutcome outcome, string reason)
        {
            if (_logger == null) return;
            _logger.Write(new ShiftLogEntry
            {
                TimestampUtc = DateTime.UtcNow,
                Mode = mode,
                State = state,
                Direction = req.Direction,
                PreGear = req.FromGear,
                PostGear = (tel != null) ? tel.EngineGear : req.FromGear,
                Rpm = (tel != null) ? tel.EngineRpm : 0f,
                SpeedKmh = (tel != null) ? tel.SpeedKmh : 0f,
                ThrottlePct = (input != null) ? input.ThrottleNormalized * 100f : 0f,
                BrakePct = (input != null) ? input.BrakeNormalized * 100f : 0f,
                DryRun = _config.DryRunMode,
                Outcome = outcome,
                Reason = reason
            });
        }
    }
}
