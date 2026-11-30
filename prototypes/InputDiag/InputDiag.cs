using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace VirtualTcu.InputDiag
{
    internal static class Native
    {
        public const uint ERROR_SUCCESS = 0;
        public const uint RIM_TYPEHID = 2;
        public const uint RIDI_DEVICENAME = 0x20000007;
        public const uint RIDI_DEVICEINFO = 0x2000000b;

        public const ushort XINPUT_GAMEPAD_LEFT_SHOULDER = 0x0100;
        public const ushort XINPUT_GAMEPAD_RIGHT_SHOULDER = 0x0200;

        [StructLayout(LayoutKind.Sequential)]
        public struct XINPUT_GAMEPAD
        {
            public ushort wButtons;
            public byte bLeftTrigger;
            public byte bRightTrigger;
            public short sThumbLX;
            public short sThumbLY;
            public short sThumbRX;
            public short sThumbRY;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct XINPUT_STATE
        {
            public uint dwPacketNumber;
            public XINPUT_GAMEPAD Gamepad;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct XINPUT_VIBRATION
        {
            public ushort wLeftMotorSpeed;
            public ushort wRightMotorSpeed;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct XINPUT_CAPABILITIES
        {
            public byte Type;
            public byte SubType;
            public ushort Flags;
            public XINPUT_GAMEPAD Gamepad;
            public XINPUT_VIBRATION Vibration;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RAWINPUTDEVICELIST
        {
            public IntPtr hDevice;
            public uint dwType;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RID_DEVICE_INFO_HID
        {
            public uint dwVendorId;
            public uint dwProductId;
            public uint dwVersionNumber;
            public ushort usUsagePage;
            public ushort usUsage;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct RID_DEVICE_INFO
        {
            [FieldOffset(0)] public uint cbSize;
            [FieldOffset(4)] public uint dwType;
            [FieldOffset(8)] public RID_DEVICE_INFO_HID hid;
            [FieldOffset(32)] public uint _pad;
        }

        [DllImport("xinput1_4.dll")]
        public static extern uint XInputGetState(uint dwUserIndex, out XINPUT_STATE pState);

        [DllImport("xinput1_4.dll")]
        public static extern uint XInputGetCapabilities(uint dwUserIndex, uint dwFlags, out XINPUT_CAPABILITIES pCapabilities);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint GetRawInputDeviceList(
            [In, Out] RAWINPUTDEVICELIST[] pRawInputDeviceList,
            ref uint puiNumDevices,
            uint cbSize);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern uint GetRawInputDeviceInfo(
            IntPtr hDevice,
            uint uiCommand,
            IntPtr pData,
            ref uint pcbSize);
    }

    public static class Program
    {
        public static int Main(string[] args)
        {
            bool interactive = false;
            foreach (string a in args)
            {
                if (string.Equals(a, "--interactive", StringComparison.OrdinalIgnoreCase))
                    interactive = true;
            }

            Console.WriteLine("=== Virtual TCU Phase 2: Rampage V900-S Input Diagnostic ===");
            Console.WriteLine("Timestamp (UTC): " + DateTime.UtcNow.ToString("O"));
            Console.WriteLine();

            List<string> hidLines = EnumerateHidDevices();
            Console.WriteLine("[1] Raw Input HID Devices (VID/PID & Usage):");
            if (hidLines.Count == 0)
            {
                Console.WriteLine("  (No HID devices returned)");
            }
            else
            {
                foreach (string line in hidLines)
                    Console.WriteLine("  " + line);
            }

            Console.WriteLine();
            Console.WriteLine("[2] XInput Slot Scan (XInput1_4.dll):");
            int activeSlot = -1;
            for (uint slot = 0; slot < 4; slot++)
            {
                Native.XINPUT_STATE state;
                uint res = Native.XInputGetState(slot, out state);
                if (res == Native.ERROR_SUCCESS)
                {
                    if (activeSlot < 0) activeSlot = (int)slot;
                    Native.XINPUT_CAPABILITIES caps;
                    uint capRes = Native.XInputGetCapabilities(slot, 0, out caps);
                    Console.WriteLine(string.Format(
                        "  Slot {0}: CONNECTED | Packet={1} | LT={2} RT={3} LX={4} Buttons=0x{5:X4}",
                        slot, state.dwPacketNumber, state.Gamepad.bLeftTrigger, state.Gamepad.bRightTrigger,
                        state.Gamepad.sThumbLX, state.Gamepad.wButtons));
                    if (capRes == Native.ERROR_SUCCESS)
                    {
                        Console.WriteLine(string.Format(
                            "          Capabilities: Type=0x{0:X2} SubType=0x{1:X2} ({2}) Flags=0x{3:X4} CapButtons=0x{4:X4} CapLT={5} CapRT={6}",
                            caps.Type, caps.SubType, DecodeSubType(caps.SubType), caps.Flags,
                            caps.Gamepad.wButtons, caps.Gamepad.bLeftTrigger, caps.Gamepad.bRightTrigger));
                    }
                    else
                    {
                        Console.WriteLine("          XInputGetCapabilities error=" + capRes);
                    }
                }
                else
                {
                    Console.WriteLine(string.Format("  Slot {0}: NOT_CONNECTED (err={1})", slot, res));
                }
            }

            if (!interactive)
            {
                Console.WriteLine();
                Console.WriteLine("Snapshot complete. Run with --interactive to perform guided pedal/paddle actuation tests.");
                return 0;
            }

            if (activeSlot < 0)
            {
                Console.WriteLine();
                Console.WriteLine("ERROR: No XInput controller connected. Ensure Rampage V900-S is plugged in with solid RED LED (XInput mode).");
                return 2;
            }

            RunInteractiveBench((uint)activeSlot);
            return 0;
        }

        private static void RunInteractiveBench(uint slot)
        {
            Console.WriteLine();
            Console.WriteLine("=== Guided Rampage V900-S Bench Test (Slot " + slot + ") ===");

            // Step 1: Resting baseline (3 seconds)
            Console.WriteLine("\n[Step 1/5] HANDS OFF pedals & paddles for 3 seconds (measuring resting noise)...");
            byte minLt = 255, maxLt = 0, minRt = 255, maxRt = 0;
            short minLx = short.MaxValue, maxLx = short.MinValue;
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 3000)
            {
                Native.XINPUT_STATE st;
                if (Native.XInputGetState(slot, out st) == 0)
                {
                    if (st.Gamepad.bLeftTrigger < minLt) minLt = st.Gamepad.bLeftTrigger;
                    if (st.Gamepad.bLeftTrigger > maxLt) maxLt = st.Gamepad.bLeftTrigger;
                    if (st.Gamepad.bRightTrigger < minRt) minRt = st.Gamepad.bRightTrigger;
                    if (st.Gamepad.bRightTrigger > maxRt) maxRt = st.Gamepad.bRightTrigger;
                    if (st.Gamepad.sThumbLX < minLx) minLx = st.Gamepad.sThumbLX;
                    if (st.Gamepad.sThumbLX > maxLx) maxLx = st.Gamepad.sThumbLX;
                }
                Thread.Sleep(5);
            }
            Console.WriteLine(string.Format("  Resting LT=[{0}..{1}], RT=[{2}..{3}], LX=[{4}..{5}]",
                minLt, maxLt, minRt, maxRt, minLx, maxLx));

            // Step 2: Accelerator (RT) sweep
            Console.WriteLine("\n[Step 2/5] Slowly press ACCELERATOR pedal fully and release within 5 seconds...");
            HashSet<byte> rtValues = new HashSet<byte>();
            byte rtPeak = 0, ltDuringRt = 0;
            sw.Restart();
            while (sw.ElapsedMilliseconds < 5000)
            {
                Native.XINPUT_STATE st;
                if (Native.XInputGetState(slot, out st) == 0)
                {
                    rtValues.Add(st.Gamepad.bRightTrigger);
                    if (st.Gamepad.bRightTrigger > rtPeak) rtPeak = st.Gamepad.bRightTrigger;
                    if (st.Gamepad.bLeftTrigger > ltDuringRt) ltDuringRt = st.Gamepad.bLeftTrigger;
                }
                Thread.Sleep(5);
            }
            Console.WriteLine(string.Format("  RT Peak={0}, UniqueSteps={1}, LT CrosstalkMax={2}",
                rtPeak, rtValues.Count, ltDuringRt));

            // Step 3: Brake (LT) sweep
            Console.WriteLine("\n[Step 3/5] Slowly press BRAKE pedal fully and release within 5 seconds...");
            HashSet<byte> ltValues = new HashSet<byte>();
            byte ltPeak = 0, rtDuringLt = 0;
            sw.Restart();
            while (sw.ElapsedMilliseconds < 5000)
            {
                Native.XINPUT_STATE st;
                if (Native.XInputGetState(slot, out st) == 0)
                {
                    ltValues.Add(st.Gamepad.bLeftTrigger);
                    if (st.Gamepad.bLeftTrigger > ltPeak) ltPeak = st.Gamepad.bLeftTrigger;
                    if (st.Gamepad.bRightTrigger > rtDuringLt) rtDuringLt = st.Gamepad.bRightTrigger;
                }
                Thread.Sleep(5);
            }
            Console.WriteLine(string.Format("  LT Peak={0}, UniqueSteps={1}, RT CrosstalkMax={2}",
                ltPeak, ltValues.Count, rtDuringLt));

            // Step 4: Simultaneous LT + RT
            Console.WriteLine("\n[Step 4/5] Press BOTH Accelerator AND Brake simultaneously within 5 seconds...");
            byte simMaxLt = 0, simMaxRt = 0;
            bool simBothHigh = false;
            sw.Restart();
            while (sw.ElapsedMilliseconds < 5000)
            {
                Native.XINPUT_STATE st;
                if (Native.XInputGetState(slot, out st) == 0)
                {
                    if (st.Gamepad.bLeftTrigger > 200 && st.Gamepad.bRightTrigger > 200)
                    {
                        simBothHigh = true;
                        if (st.Gamepad.bLeftTrigger > simMaxLt) simMaxLt = st.Gamepad.bLeftTrigger;
                        if (st.Gamepad.bRightTrigger > simMaxRt) simMaxRt = st.Gamepad.bRightTrigger;
                    }
                }
                Thread.Sleep(5);
            }
            Console.WriteLine(string.Format("  Simultaneous Both>200={0} (MaxSimLT={1}, MaxSimRT={2})",
                simBothHigh, simMaxLt, simMaxRt));

            // Step 5: Left & Right Paddles (LB / RB) + hold test
            Console.WriteLine("\n[Step 5/5] Press and HOLD Left Wing (1s), release, then Press and HOLD Right Wing (1s) within 6 seconds...");
            int lbEdges = 0, rbEdges = 0;
            bool prevLb = false, prevRb = false;
            ushort allButtonsSeen = 0;
            sw.Restart();
            while (sw.ElapsedMilliseconds < 6000)
            {
                Native.XINPUT_STATE st;
                if (Native.XInputGetState(slot, out st) == 0)
                {
                    allButtonsSeen |= st.Gamepad.wButtons;
                    bool lb = (st.Gamepad.wButtons & Native.XINPUT_GAMEPAD_LEFT_SHOULDER) != 0;
                    bool rb = (st.Gamepad.wButtons & Native.XINPUT_GAMEPAD_RIGHT_SHOULDER) != 0;
                    if (lb && !prevLb) lbEdges++;
                    if (rb && !prevRb) rbEdges++;
                    prevLb = lb;
                    prevRb = rb;
                }
                Thread.Sleep(5);
            }
            Console.WriteLine(string.Format("  LB RisingEdges={0}, RB RisingEdges={1}, AllButtonsMask=0x{2:X4}",
                lbEdges, rbEdges, allButtonsSeen));

            string outPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "last_run.json");
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine("  \"timestampUtc\": \"" + DateTime.UtcNow.ToString("O") + "\",");
            sb.AppendLine("  \"xinputSlot\": " + slot + ",");
            sb.AppendLine("  \"restingLtMin\": " + minLt + ", \"restingLtMax\": " + maxLt + ",");
            sb.AppendLine("  \"restingRtMin\": " + minRt + ", \"restingRtMax\": " + maxRt + ",");
            sb.AppendLine("  \"rtPeak\": " + rtPeak + ", \"rtUniqueSteps\": " + rtValues.Count + ",");
            sb.AppendLine("  \"ltPeak\": " + ltPeak + ", \"ltUniqueSteps\": " + ltValues.Count + ",");
            sb.AppendLine("  \"simultaneousLtRtPass\": " + (simBothHigh ? "true" : "false") + ",");
            sb.AppendLine("  \"simultaneousMaxLt\": " + simMaxLt + ", \"simultaneousMaxRt\": " + simMaxRt + ",");
            sb.AppendLine("  \"lbRisingEdges\": " + lbEdges + ", \"rbRisingEdges\": " + rbEdges + ",");
            sb.AppendLine("  \"allButtonsMaskHex\": \"0x" + allButtonsSeen.ToString("X4") + "\"");
            sb.AppendLine("}");
            File.WriteAllText(outPath, sb.ToString());
            Console.WriteLine("\nSaved results to: " + outPath);
        }

        private static List<string> EnumerateHidDevices()
        {
            List<string> results = new List<string>();
            uint count = 0;
            uint size = (uint)Marshal.SizeOf(typeof(Native.RAWINPUTDEVICELIST));
            Native.GetRawInputDeviceList(null, ref count, size);
            if (count == 0) return results;

            Native.RAWINPUTDEVICELIST[] list = new Native.RAWINPUTDEVICELIST[count];
            if (Native.GetRawInputDeviceList(list, ref count, size) == uint.MaxValue)
                return results;

            foreach (Native.RAWINPUTDEVICELIST dev in list)
            {
                if (dev.dwType != Native.RIM_TYPEHID) continue;

                uint infoSize = (uint)Marshal.SizeOf(typeof(Native.RID_DEVICE_INFO));
                IntPtr infoPtr = Marshal.AllocHGlobal((int)infoSize);
                try
                {
                    Marshal.WriteInt32(infoPtr, (int)infoSize);
                    if (Native.GetRawInputDeviceInfo(dev.hDevice, Native.RIDI_DEVICEINFO, infoPtr, ref infoSize) == uint.MaxValue)
                        continue;

                    Native.RID_DEVICE_INFO info = (Native.RID_DEVICE_INFO)Marshal.PtrToStructure(infoPtr, typeof(Native.RID_DEVICE_INFO));

                    // Filter to Game Controllers / Joysticks / Wheels (UsagePage 0x01, Usage 0x04/0x05/0x08) or any non-keyboard/mouse HID
                    bool isGameCtrl = (info.hid.usUsagePage == 0x01 && (info.hid.usUsage == 0x04 || info.hid.usUsage == 0x05 || info.hid.usUsage == 0x08));

                    uint nameChars = 0;
                    Native.GetRawInputDeviceInfo(dev.hDevice, Native.RIDI_DEVICENAME, IntPtr.Zero, ref nameChars);
                    string devName = "";
                    if (nameChars > 0)
                    {
                        IntPtr namePtr = Marshal.AllocHGlobal((int)(nameChars * 2));
                        try
                        {
                            if (Native.GetRawInputDeviceInfo(dev.hDevice, Native.RIDI_DEVICENAME, namePtr, ref nameChars) != uint.MaxValue)
                                devName = Marshal.PtrToStringUni(namePtr) ?? "";
                        }
                        finally { Marshal.FreeHGlobal(namePtr); }
                    }

                    bool hasIg = devName.IndexOf("IG_", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (isGameCtrl || hasIg)
                    {
                        results.Add(string.Format(
                            "VID=0x{0:X4} PID=0x{1:X4} Ver=0x{2:X4} UsagePage=0x{3:X2} Usage=0x{4:X2} XInputHID={5} Path={6}",
                            info.hid.dwVendorId, info.hid.dwProductId, info.hid.dwVersionNumber,
                            info.hid.usUsagePage, info.hid.usUsage, hasIg, devName));
                    }
                }
                finally { Marshal.FreeHGlobal(infoPtr); }
            }
            return results;
        }

        private static string DecodeSubType(byte subType)
        {
            switch (subType)
            {
                case 0x01: return "GAMEPAD";
                case 0x02: return "WHEEL";
                case 0x03: return "ARCADE_STICK";
                case 0x04: return "FLIGHT_STICK";
                case 0x05: return "DANCE_PAD";
                case 0x06: return "GUITAR";
                case 0x08: return "DRUM_KIT";
                case 0x13: return "ARCADE_PAD";
                default: return "UNKNOWN";
            }
        }
    }
}
