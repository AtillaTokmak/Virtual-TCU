using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace VirtualTcu.TelemetryShiftDiag
{
    internal static class Native
    {
        public const uint INPUT_KEYBOARD = 1;
        public const uint KEYEVENTF_KEYUP = 0x0002;
        public const uint KEYEVENTF_SCANCODE = 0x0008;

        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT
        {
            public uint type;
            public InputUnion U;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    }

    public static class Program
    {
        private const string SharedMemName = "Local\\SCSTelemetry";

        public static int Main(string[] args)
        {
            string mode = "snapshot";
            ushort scanCode = 0x36; // Default Right Shift scan code
            int pulseMs = 40;

            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--monitor", StringComparison.OrdinalIgnoreCase))
                    mode = "monitor";
                else if (string.Equals(args[i], "--shift-pulse", StringComparison.OrdinalIgnoreCase))
                {
                    mode = "shift-pulse";
                    if (i + 1 < args.Length)
                        scanCode = Convert.ToUInt16(args[i + 1], 16);
                }
                else if (string.Equals(args[i], "--pulse-ms", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    pulseMs = int.Parse(args[i + 1]);
                }
            }

            Console.WriteLine("=== Virtual TCU Phase 2: Telemetry & Shift Backend Diagnostic ===");
            Console.WriteLine("Timestamp (UTC): " + DateTime.UtcNow.ToString("O"));
            Console.WriteLine();

            Process[] etsProcs = Process.GetProcessesByName("eurotrucks2");
            Console.WriteLine("[1] ETS2 Process Check: " + (etsProcs.Length > 0
                ? string.Format("RUNNING (PID={0}, Title='{1}')", etsProcs[0].Id, etsProcs[0].MainWindowTitle)
                : "NOT_RUNNING"));

            bool fgIsEts2 = IsEts2Foreground(etsProcs);
            Console.WriteLine("    ETS2 Foreground Window: " + fgIsEts2);

            Console.WriteLine();
            Console.WriteLine("[2] Shared Memory Probe (" + SharedMemName + "):");
            MemoryMappedFile mmf = null;
            try
            {
                mmf = MemoryMappedFile.OpenExisting(SharedMemName, MemoryMappedFileRights.Read);
            }
            catch (FileNotFoundException)
            {
                Console.WriteLine("    STATUS: NOT_FOUND (ETS2 not running or scs-sdk-plugin/TruckyTelemetry not active)");
            }
            catch (Exception ex)
            {
                Console.WriteLine("    STATUS: ERROR (" + ex.GetType().Name + ": " + ex.Message + ")");
            }

            if (mmf != null)
            {
                using (mmf)
                using (MemoryMappedViewAccessor acc = mmf.CreateViewAccessor(0, 32768, MemoryMappedFileAccess.Read))
                {
                    byte sdkActive = acc.ReadByte(0);
                    byte paused = acc.ReadByte(4);
                    ulong simTime = acc.ReadUInt64(16);
                    ulong renderTime = acc.ReadUInt64(24);
                    uint revMajor = acc.ReadUInt32(40);
                    uint revMinor = acc.ReadUInt32(44);
                    uint gameId = acc.ReadUInt32(48);

                    Console.WriteLine(string.Format(
                        "    STATUS: CONNECTED | sdkActive={0} paused={1} simTime={2} renderTime={3} sdkVer={4}.{5} gameId={6}",
                        sdkActive, paused, simTime, renderTime, revMajor, revMinor, gameId));

                    if (mode == "monitor")
                    {
                        RunTelemetryMonitor(acc);
                    }
                    else if (mode == "shift-pulse")
                    {
                        RunShiftPulseTest(acc, etsProcs, scanCode, pulseMs);
                    }
                }
            }
            else if (mode == "shift-pulse")
            {
                Console.WriteLine("    Cannot run --shift-pulse latency test without active " + SharedMemName + ".");
                return 2;
            }

            return 0;
        }

        private static void RunTelemetryMonitor(MemoryMappedViewAccessor acc)
        {
            Console.WriteLine("\n[Monitor] Sampling telemetry for 10 seconds (measuring frame update rate & staleness)...");
            ulong lastRender = acc.ReadUInt64(24);
            int updates = 0;
            double maxGapMs = 0;
            Stopwatch total = Stopwatch.StartNew();
            Stopwatch sinceUpdate = Stopwatch.StartNew();

            while (total.ElapsedMilliseconds < 10000)
            {
                ulong curRender = acc.ReadUInt64(24);
                byte paused = acc.ReadByte(4);
                if (curRender != lastRender)
                {
                    double gap = sinceUpdate.Elapsed.TotalMilliseconds;
                    if (gap > maxGapMs) maxGapMs = gap;
                    sinceUpdate.Restart();
                    lastRender = curRender;
                    updates++;
                }
                Thread.Sleep(5);
            }

            Console.WriteLine(string.Format(
                "  Observed {0} telemetry frame updates in 10.0s ({1:F1} Hz), MaxInterFrameGap={2:F1} ms",
                updates, updates / 10.0, maxGapMs));
        }

        private static void RunShiftPulseTest(MemoryMappedViewAccessor acc, Process[] etsProcs, ushort scanCode, int pulseMs)
        {
            Console.WriteLine(string.Format(
                "\n[Shift Test] Preparing SendInput (KEYEVENTF_SCANCODE, wScan=0x{0:X2}, hold={1}ms).",
                scanCode, pulseMs));
            Console.WriteLine("  Switch focus to Euro Truck Simulator 2 within 5 seconds...");

            Stopwatch waitFg = Stopwatch.StartNew();
            while (waitFg.ElapsedMilliseconds < 5000 && !IsEts2Foreground(etsProcs))
                Thread.Sleep(50);

            if (!IsEts2Foreground(etsProcs))
            {
                Console.WriteLine("  ABORTED (FAIL-SAFE): ETS2 is not the foreground window. No SendInput sent.");
                return;
            }

            byte paused = acc.ReadByte(4);
            if (paused != 0)
            {
                Console.WriteLine("  ABORTED (FAIL-SAFE): ETS2 is currently paused. No SendInput sent.");
                return;
            }

            Stopwatch sw = Stopwatch.StartNew();
            uint downSent = SendScanCodeEvent(scanCode, false);
            Thread.Sleep(pulseMs);
            uint upSent = SendScanCodeEvent(scanCode, true);
            double dispatchMs = sw.Elapsed.TotalMilliseconds;

            Console.WriteLine(string.Format(
                "  SendInput dispatched: downSent={0}, upSent={1}, totalPulseWindow={2:F2} ms.",
                downSent, upSent, dispatchMs));
            Console.WriteLine("  Observe ETS2 dashboard gear change and verify single-step transition (no duplicate shift).");
        }

        private static uint SendScanCodeEvent(ushort scanCode, bool keyUp)
        {
            Native.INPUT[] inputs = new Native.INPUT[1];
            inputs[0].type = Native.INPUT_KEYBOARD;
            inputs[0].U.ki.wVk = 0;
            inputs[0].U.ki.wScan = scanCode;
            inputs[0].U.ki.dwFlags = keyUp
                ? (Native.KEYEVENTF_SCANCODE | Native.KEYEVENTF_KEYUP)
                : Native.KEYEVENTF_SCANCODE;
            inputs[0].U.ki.time = 0;
            inputs[0].U.ki.dwExtraInfo = IntPtr.Zero;
            return Native.SendInput(1, inputs, Marshal.SizeOf(typeof(Native.INPUT)));
        }

        private static bool IsEts2Foreground(Process[] etsProcs)
        {
            if (etsProcs == null || etsProcs.Length == 0) return false;
            IntPtr fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            uint pid;
            Native.GetWindowThreadProcessId(fg, out pid);
            foreach (Process p in etsProcs)
            {
                if (p.Id == (int)pid) return true;
            }
            return false;
        }
    }
}
