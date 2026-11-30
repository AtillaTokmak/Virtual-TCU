using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace VirtualTCU.Execution
{
    public enum ForegroundDecision
    {
        TargetGameFocused,
        OverlayUnexpectedlyFocused,
        OtherAppFocused,
        NoForegroundWindow
    }

    public sealed class ForegroundCheckResult
    {
        public ForegroundDecision Decision { get; set; }
        public IntPtr ForegroundHwnd { get; set; }
        public int ForegroundPid { get; set; }
        public string ProcessName { get; set; }
        public string WindowTitle { get; set; }

        public bool IsSafeForLiveInput
        {
            get { return Decision == ForegroundDecision.TargetGameFocused; }
        }
    }

    /// <summary>
    /// Strict foreground-window guard that distinguishes:
    /// 1) Actual ETS2 foreground window (safe for SendInput)
    /// 2) Virtual TCU's own overlay HWND (diagnostic warning — still blocks SendInput)
    /// 3) Any other foreground application (blocks SendInput and triggers safety disarm)
    /// </summary>
    public sealed class ForegroundWindowGuard
    {
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        private readonly string _targetProcessName;
        private readonly StructuredShiftLogger _logger;
        private ForegroundDecision _lastLoggedDecision = ForegroundDecision.NoForegroundWindow;
        private string _lastLoggedProc = "";

        // Fast-path cache to avoid calling Process.GetProcessById() 35x/sec while HWND is unchanged
        private IntPtr _cachedHwnd = IntPtr.Zero;
        private ForegroundCheckResult _cachedResult;

        public IntPtr OverlayHwnd { get; set; }

        public ForegroundWindowGuard(string targetProcessName, StructuredShiftLogger logger = null)
        {
            _targetProcessName = string.IsNullOrWhiteSpace(targetProcessName) ? "eurotrucks2" : targetProcessName;
            _logger = logger;
        }

        public ForegroundCheckResult CheckLiveForeground()
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero)
            {
                _cachedHwnd = IntPtr.Zero;
                _cachedResult = EvaluateAndLog(IntPtr.Zero, 0, "", "");
                return _cachedResult;
            }

            // Fast path: same foreground HWND as last tick -> skip kernel Process.GetProcessById()
            if (fg == _cachedHwnd && _cachedResult != null)
            {
                // Re-check if OverlayHwnd was registered after initial cache
                if (OverlayHwnd != IntPtr.Zero && fg == OverlayHwnd && _cachedResult.Decision != ForegroundDecision.OverlayUnexpectedlyFocused)
                {
                    _cachedResult = EvaluateAndLog(fg, _cachedResult.ForegroundPid, _cachedResult.ProcessName, _cachedResult.WindowTitle);
                }
                return _cachedResult;
            }

            uint pid;
            GetWindowThreadProcessId(fg, out pid);
            string procName = "";
            try
            {
                using (Process p = Process.GetProcessById((int)pid))
                    procName = p.ProcessName ?? "";
            }
            catch { }

            StringBuilder titleBuf = new StringBuilder(128);
            GetWindowText(fg, titleBuf, titleBuf.Capacity);
            _cachedHwnd = fg;
            _cachedResult = EvaluateAndLog(fg, (int)pid, procName, titleBuf.ToString());
            return _cachedResult;
        }

        /// <summary>
        /// Pure, deterministic evaluation separated from Win32 calls for unit testing.
        /// </summary>
        public ForegroundCheckResult EvaluateAndLog(IntPtr fgHwnd, int fgPid, string procName, string windowTitle)
        {
            ForegroundDecision decision;
            if (fgHwnd == IntPtr.Zero || fgPid <= 0)
            {
                decision = ForegroundDecision.NoForegroundWindow;
            }
            else if (OverlayHwnd != IntPtr.Zero && fgHwnd == OverlayHwnd)
            {
                decision = ForegroundDecision.OverlayUnexpectedlyFocused;
            }
            else if (string.Equals(procName, _targetProcessName, StringComparison.OrdinalIgnoreCase))
            {
                decision = ForegroundDecision.TargetGameFocused;
            }
            else
            {
                decision = ForegroundDecision.OtherAppFocused;
            }

            if (_logger != null && (decision != _lastLoggedDecision || !string.Equals(procName, _lastLoggedProc, StringComparison.OrdinalIgnoreCase)))
            {
                _lastLoggedDecision = decision;
                _lastLoggedProc = procName ?? "";
                _logger.WriteDiagnostic("foreground_change",
                    string.Format("decision={0} hwnd=0x{1:X} pid={2} proc='{3}' title='{4}'",
                        decision, fgHwnd.ToInt64(), fgPid, procName, windowTitle));
            }

            return new ForegroundCheckResult
            {
                Decision = decision,
                ForegroundHwnd = fgHwnd,
                ForegroundPid = fgPid,
                ProcessName = procName ?? "",
                WindowTitle = windowTitle ?? ""
            };
        }
    }
}
