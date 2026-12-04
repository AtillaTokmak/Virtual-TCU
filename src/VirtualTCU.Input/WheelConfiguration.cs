using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace VirtualTCU.Input
{
    public enum InputAxisSource
    {
        None,
        RightTrigger,
        LeftTrigger,
        LeftStickX,
        LeftStickY,
        RightStickX,
        RightStickY,
        // DirectInput / Windows Joystick 16-bit axes (0..65535)
        DiAxisX,
        DiAxisY,
        DiAxisZ,
        DiAxisR,
        DiAxisU,
        DiAxisV
    }

    public enum InputButtonSource
    {
        None,
        LeftShoulder_LB,
        RightShoulder_RB,
        A,
        B,
        X,
        Y,
        Start,
        Back,
        LeftThumb_L3,
        RightThumb_R3,
        DPadUp,
        DPadDown,
        DPadLeft,
        DPadRight,
        // DirectInput / Windows Joystick buttons 1..32
        DiButton1, DiButton2, DiButton3, DiButton4, DiButton5, DiButton6, DiButton7, DiButton8,
        DiButton9, DiButton10, DiButton11, DiButton12, DiButton13, DiButton14, DiButton15, DiButton16,
        DiButton17, DiButton18, DiButton19, DiButton20, DiButton21, DiButton22, DiButton23, DiButton24,
        DiButton25, DiButton26, DiButton27, DiButton28, DiButton29, DiButton30, DiButton31, DiButton32
    }

    public sealed class AxisMapping
    {
        public InputAxisSource Source { get; set; }
        public bool Inverted { get; set; }
        public float RawMin { get; set; }
        public float RawMax { get; set; }
        public float InnerDeadzone { get; set; }
        public float OuterDeadzone { get; set; }

        public AxisMapping Clone()
        {
            return new AxisMapping
            {
                Source = Source,
                Inverted = Inverted,
                RawMin = RawMin,
                RawMax = RawMax,
                InnerDeadzone = InnerDeadzone,
                OuterDeadzone = OuterDeadzone
            };
        }
    }

    public sealed class WheelProfile
    {
        public int SchemaVersion { get; set; }
        public string ProfileId { get; set; }
        public string ProfileName { get; set; }
        public string DeviceName { get; set; }
        public string Protocol { get; set; }
        public int SlotIndex { get; set; }
        public string UsbVid { get; set; }
        public string UsbPid { get; set; }
        public bool IsVerifiedCompatible { get; set; }

        public AxisMapping Accelerator { get; set; }
        public AxisMapping Brake { get; set; }
        public InputButtonSource LeftPaddle { get; set; }
        public InputButtonSource RightPaddle { get; set; }
        public InputButtonSource OptionalModeButton { get; set; }

        public int PaddleDebounceMs { get; set; }

        public static WheelProfile CreateRampageV900SDefault()
        {
            return new WheelProfile
            {
                SchemaVersion = 1,
                ProfileId = "rampage_v900s_xinput_default",
                ProfileName = "Rampage V900-S (Default Verified)",
                DeviceName = "Rampage V900-S",
                Protocol = "XInput",
                SlotIndex = 0,
                UsbVid = "0x11FF",
                UsbPid = "0x0511",
                IsVerifiedCompatible = true,
                Accelerator = new AxisMapping
                {
                    Source = InputAxisSource.RightTrigger,
                    Inverted = false,
                    RawMin = 0f,
                    RawMax = 255f,
                    InnerDeadzone = 0.03f,
                    OuterDeadzone = 0.02f
                },
                Brake = new AxisMapping
                {
                    Source = InputAxisSource.LeftTrigger,
                    Inverted = false,
                    RawMin = 0f,
                    RawMax = 255f,
                    InnerDeadzone = 0.03f,
                    OuterDeadzone = 0.02f
                },
                LeftPaddle = InputButtonSource.LeftShoulder_LB,
                RightPaddle = InputButtonSource.RightShoulder_RB,
                OptionalModeButton = InputButtonSource.None,
                PaddleDebounceMs = 20
            };
        }

        public WheelProfile Clone()
        {
            return new WheelProfile
            {
                SchemaVersion = SchemaVersion,
                ProfileId = ProfileId,
                ProfileName = ProfileName,
                DeviceName = DeviceName,
                Protocol = Protocol,
                SlotIndex = SlotIndex,
                UsbVid = UsbVid,
                UsbPid = UsbPid,
                IsVerifiedCompatible = IsVerifiedCompatible,
                Accelerator = Accelerator != null ? Accelerator.Clone() : new AxisMapping(),
                Brake = Brake != null ? Brake.Clone() : new AxisMapping(),
                LeftPaddle = LeftPaddle,
                RightPaddle = RightPaddle,
                OptionalModeButton = OptionalModeButton,
                PaddleDebounceMs = PaddleDebounceMs
            };
        }
    }

    public sealed class ProfileValidationResult
    {
        public bool IsValid { get { return Errors.Count == 0; } }
        public List<string> Errors { get; private set; }

        public ProfileValidationResult()
        {
            Errors = new List<string>();
        }

        public string Summary
        {
            get { return IsValid ? "Profile valid" : string.Join("; ", Errors); }
        }
    }

    public static class WheelProfileValidator
    {
        public static ProfileValidationResult Validate(WheelProfile p)
        {
            ProfileValidationResult r = new ProfileValidationResult();
            if (p == null)
            {
                r.Errors.Add("Profile is null");
                return r;
            }
            bool isDirectInput = string.Equals(p.Protocol, "DirectInput", StringComparison.OrdinalIgnoreCase);
            int maxSlot = isDirectInput ? 15 : 3;
            if (p.SlotIndex < 0 || p.SlotIndex > maxSlot)
                r.Errors.Add((isDirectInput ? "DirectInput JoyID" : "XInput SlotIndex") + " must be between 0 and " + maxSlot);
            if (p.Accelerator == null || p.Accelerator.Source == InputAxisSource.None)
                r.Errors.Add("Accelerator axis is not assigned");
            if (p.Brake == null || p.Brake.Source == InputAxisSource.None)
                r.Errors.Add("Brake axis is not assigned");
            if (p.Accelerator != null && p.Brake != null
                && p.Accelerator.Source != InputAxisSource.None
                && p.Accelerator.Source == p.Brake.Source)
            {
                // Allow combined pedal axis in DirectInput ONLY if Accelerator and Brake travel in opposite directions
                // (e.g., Rest=32767 -> Gas=0 vs Rest=32767 -> Brake=65535).
                float accSpan = p.Accelerator.RawMax - p.Accelerator.RawMin;
                float brkSpan = p.Brake.RawMax - p.Brake.RawMin;
                bool oppositeDirections = isDirectInput && ((accSpan * brkSpan) < 0f);
                if (!oppositeDirections)
                    r.Errors.Add("Duplicate axis assignment: Accelerator and Brake cannot share " + p.Accelerator.Source + " in the same direction");
            }

            ValidateAxisRange(p.Accelerator, "Accelerator", r);
            ValidateAxisRange(p.Brake, "Brake", r);

            if (p.LeftPaddle == InputButtonSource.None)
                r.Errors.Add("Left Paddle is not assigned");
            if (p.RightPaddle == InputButtonSource.None)
                r.Errors.Add("Right Paddle is not assigned");
            if (p.LeftPaddle != InputButtonSource.None && p.LeftPaddle == p.RightPaddle)
                r.Errors.Add("Duplicate button assignment: Left and Right paddles cannot share " + p.LeftPaddle);
            if (p.OptionalModeButton != InputButtonSource.None
                && (p.OptionalModeButton == p.LeftPaddle || p.OptionalModeButton == p.RightPaddle))
                r.Errors.Add("Duplicate button assignment: Optional Mode button conflicts with a paddle");

            if (p.PaddleDebounceMs < 0 || p.PaddleDebounceMs > 200)
                r.Errors.Add("PaddleDebounceMs must be between 0 and 200");

            return r;
        }

        private static void ValidateAxisRange(AxisMapping axis, string label, ProfileValidationResult r)
        {
            if (axis == null) return;
            // Allow both normal (RawMax > RawMin, e.g. 0..65535 or 32767..65535) and reversed (RawMax < RawMin, e.g. 32767..0 or 65535..0)
            if (Math.Abs(axis.RawMax - axis.RawMin) < 10f)
                r.Errors.Add(label + " RawMin and RawMax must differ by at least 10");
            if (axis.InnerDeadzone < 0f || axis.InnerDeadzone >= 0.45f)
                r.Errors.Add(label + " InnerDeadzone must be in [0, 0.45)");
            if (axis.OuterDeadzone < 0f || axis.OuterDeadzone >= 0.45f)
                r.Errors.Add(label + " OuterDeadzone must be in [0, 0.45)");
            if (axis.InnerDeadzone + axis.OuterDeadzone >= 0.90f)
                r.Errors.Add(label + " combined deadzones must be < 0.90");
        }
    }

    public sealed class DiscoveredDeviceInfo
    {
        public int XInputSlot { get; set; }
        public string DeviceName { get; set; }
        public string Protocol { get; set; }
        public string UsbVid { get; set; }
        public string UsbPid { get; set; }
        public string SubTypeName { get; set; }
        public bool IsConnected { get; set; }
        public bool IsVerifiedCompatible { get; set; }

        public string VerificationLabel
        {
            get { return IsVerifiedCompatible ? "VERIFIED COMPATIBLE" : "DETECTED (UNVERIFIED)"; }
        }

        public string DisplayLine
        {
            get
            {
                return string.Format("{0} Slot {1} | {2} | VID={3} PID={4} | {5} | [{6}]",
                    Protocol ?? "XInput", XInputSlot, DeviceName, UsbVid, UsbPid, SubTypeName, VerificationLabel);
            }
        }
    }

    public static class DeviceDiscoveryService
    {
        private const uint RIM_TYPEHID = 2;
        private const uint RIDI_DEVICENAME = 0x20000007;
        private const uint RIDI_DEVICEINFO = 0x2000000b;

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICELIST { public IntPtr hDevice; public uint dwType; }

        [StructLayout(LayoutKind.Sequential)]
        private struct RID_DEVICE_INFO_HID
        {
            public uint dwVendorId;
            public uint dwProductId;
            public uint dwVersionNumber;
            public ushort usUsagePage;
            public ushort usUsage;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct RID_DEVICE_INFO
        {
            [FieldOffset(0)] public uint cbSize;
            [FieldOffset(4)] public uint dwType;
            [FieldOffset(8)] public RID_DEVICE_INFO_HID hid;
            [FieldOffset(32)] public uint _pad;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XINPUT_GAMEPAD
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
        private struct XINPUT_STATE { public uint dwPacketNumber; public XINPUT_GAMEPAD Gamepad; }

        [StructLayout(LayoutKind.Sequential)]
        private struct XINPUT_VIBRATION { public ushort wLeftMotorSpeed; public ushort wRightMotorSpeed; }

        [StructLayout(LayoutKind.Sequential)]
        private struct XINPUT_CAPABILITIES
        {
            public byte Type;
            public byte SubType;
            public ushort Flags;
            public XINPUT_GAMEPAD Gamepad;
            public XINPUT_VIBRATION Vibration;
        }

        [DllImport("xinput1_4.dll")]
        private static extern uint XInputGetState(uint dwUserIndex, out XINPUT_STATE pState);

        [DllImport("xinput1_4.dll")]
        private static extern uint XInputGetCapabilities(uint dwUserIndex, uint dwFlags, out XINPUT_CAPABILITIES pCapabilities);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetRawInputDeviceList([In, Out] RAWINPUTDEVICELIST[] list, ref uint count, uint size);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern uint GetRawInputDeviceInfo(IntPtr hDevice, uint cmd, IntPtr data, ref uint size);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct JOYCAPSW
        {
            public ushort wMid;
            public ushort wPid;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szPname;
            public uint wXmin, wXmax, wYmin, wYmax, wZmin, wZmax;
            public uint wNumButtons;
            public uint wPeriodMin, wPeriodMax;
            public uint wRmin, wRmax, wUmin, wUmax, wVmin, wVmax;
            public uint wCaps;
            public uint wMaxAxes, wNumAxes, wMaxButtons;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szRegKey;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szOEMVxD;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOYINFOEX_DISC
        {
            public uint dwSize;
            public uint dwFlags;
            public uint dwXpos, dwYpos, dwZpos, dwRpos, dwUpos, dwVpos;
            public uint dwButtons, dwButtonNumber, dwPOV, dwReserved1, dwReserved2;
        }

        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        private static extern uint joyGetDevCapsW(uint uJoyID, out JOYCAPSW pjc, uint cbjc);

        [DllImport("winmm.dll")]
        private static extern uint joyGetPosEx(uint uJoyID, ref JOYINFOEX_DISC pji);

        public static List<DiscoveredDeviceInfo> DiscoverConnectedDevices()
        {
            List<KeyValuePair<string, string>> hidVidPids = EnumerateGameControllerVidPids();
            List<DiscoveredDeviceInfo> found = new List<DiscoveredDeviceInfo>();

            // 1. XInput controllers (slots 0..3)
            for (uint slot = 0; slot < 4; slot++)
            {
                XINPUT_STATE st;
                if (XInputGetState(slot, out st) != 0) continue;

                XINPUT_CAPABILITIES caps;
                string sub = (XInputGetCapabilities(slot, 0, out caps) == 0) ? DecodeSubType(caps.SubType) : "UNKNOWN";

                string vid = "N/A";
                string pid = "N/A";
                if (slot < hidVidPids.Count)
                {
                    vid = hidVidPids[(int)slot].Key;
                    pid = hidVidPids[(int)slot].Value;
                }

                bool isRampageV900S = string.Equals(vid, "0x11FF", StringComparison.OrdinalIgnoreCase)
                                   && string.Equals(pid, "0x0511", StringComparison.OrdinalIgnoreCase);

                found.Add(new DiscoveredDeviceInfo
                {
                    XInputSlot = (int)slot,
                    DeviceName = isRampageV900S ? "Rampage V900-S" : ("XInput Controller (Slot " + slot + ")"),
                    Protocol = "XInput",
                    UsbVid = vid,
                    UsbPid = pid,
                    SubTypeName = sub,
                    IsConnected = true,
                    IsVerifiedCompatible = isRampageV900S
                });
            }

            // 2. DirectInput / Windows HID Game Controllers (joyId 0..15)
            for (uint joyId = 0; joyId < 16; joyId++)
            {
                try
                {
                    JOYINFOEX_DISC pos = new JOYINFOEX_DISC();
                    pos.dwSize = (uint)Marshal.SizeOf(typeof(JOYINFOEX_DISC));
                    pos.dwFlags = 0x000000FF;
                    if (joyGetPosEx(joyId, ref pos) != 0) continue;

                    JOYCAPSW caps;
                    string name = "DirectInput Controller (Joy " + joyId + ")";
                    string vid = "N/A";
                    string pid = "N/A";
                    string sub = "DirectInput/HID";
                    if (joyGetDevCapsW(joyId, out caps, (uint)Marshal.SizeOf(typeof(JOYCAPSW))) == 0)
                    {
                        if (!string.IsNullOrWhiteSpace(caps.szPname)) name = caps.szPname.Trim();
                        vid = "0x" + caps.wMid.ToString("X4");
                        pid = "0x" + caps.wPid.ToString("X4");
                        sub = string.Format("DirectInput ({0} axes, {1} btns)", caps.wNumAxes, caps.wNumButtons);
                    }

                    found.Add(new DiscoveredDeviceInfo
                    {
                        XInputSlot = (int)joyId,
                        DeviceName = name,
                        Protocol = "DirectInput",
                        UsbVid = vid,
                        UsbPid = pid,
                        SubTypeName = sub,
                        IsConnected = true,
                        IsVerifiedCompatible = false // Explicitly marked UNVERIFIED until physically bench-tested
                    });
                }
                catch { }
            }

            return found;
        }

        private static List<KeyValuePair<string, string>> EnumerateGameControllerVidPids()
        {
            List<KeyValuePair<string, string>> listOut = new List<KeyValuePair<string, string>>();
            try
            {
                uint count = 0;
                uint size = (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICELIST));
                GetRawInputDeviceList(null, ref count, size);
                if (count == 0) return listOut;

                RAWINPUTDEVICELIST[] list = new RAWINPUTDEVICELIST[count];
                if (GetRawInputDeviceList(list, ref count, size) == uint.MaxValue) return listOut;

                foreach (RAWINPUTDEVICELIST dev in list)
                {
                    if (dev.dwType != RIM_TYPEHID) continue;
                    uint infoSize = (uint)Marshal.SizeOf(typeof(RID_DEVICE_INFO));
                    IntPtr ptr = Marshal.AllocHGlobal((int)infoSize);
                    try
                    {
                        Marshal.WriteInt32(ptr, (int)infoSize);
                        if (GetRawInputDeviceInfo(dev.hDevice, RIDI_DEVICEINFO, ptr, ref infoSize) == uint.MaxValue) continue;
                        RID_DEVICE_INFO info = (RID_DEVICE_INFO)Marshal.PtrToStructure(ptr, typeof(RID_DEVICE_INFO));
                        bool isGameCtrl = (info.hid.usUsagePage == 0x01 && (info.hid.usUsage == 0x04 || info.hid.usUsage == 0x05 || info.hid.usUsage == 0x08));
                        if (isGameCtrl)
                        {
                            listOut.Add(new KeyValuePair<string, string>(
                                "0x" + info.hid.dwVendorId.ToString("X4"),
                                "0x" + info.hid.dwProductId.ToString("X4")));
                        }
                    }
                    finally { Marshal.FreeHGlobal(ptr); }
                }
            }
            catch { }
            return listOut;
        }

        private static string DecodeSubType(byte s)
        {
            switch (s)
            {
                case 0x01: return "GAMEPAD";
                case 0x02: return "WHEEL";
                case 0x03: return "ARCADE_STICK";
                default: return "TYPE_0x" + s.ToString("X2");
            }
        }
    }

    public static class WheelProfileStore
    {
        public static void Save(string filePath, WheelProfile p)
        {
            if (string.IsNullOrWhiteSpace(filePath) || p == null) return;
            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine("  \"schemaVersion\": " + p.SchemaVersion + ",");
            sb.AppendLine("  \"profileId\": \"" + Esc(p.ProfileId) + "\",");
            sb.AppendLine("  \"profileName\": \"" + Esc(p.ProfileName) + "\",");
            sb.AppendLine("  \"deviceName\": \"" + Esc(p.DeviceName) + "\",");
            sb.AppendLine("  \"protocol\": \"" + Esc(p.Protocol) + "\",");
            sb.AppendLine("  \"slotIndex\": " + p.SlotIndex + ",");
            sb.AppendLine("  \"usbVid\": \"" + Esc(p.UsbVid) + "\",");
            sb.AppendLine("  \"usbPid\": \"" + Esc(p.UsbPid) + "\",");
            sb.AppendLine("  \"isVerifiedCompatible\": " + (p.IsVerifiedCompatible ? "true" : "false") + ",");
            sb.AppendLine("  \"acceleratorSource\": \"" + p.Accelerator.Source + "\",");
            sb.AppendLine("  \"acceleratorInverted\": " + (p.Accelerator.Inverted ? "true" : "false") + ",");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  \"acceleratorRawMin\": {0:F2},", p.Accelerator.RawMin));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  \"acceleratorRawMax\": {0:F2},", p.Accelerator.RawMax));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  \"acceleratorInnerDz\": {0:F4},", p.Accelerator.InnerDeadzone));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  \"acceleratorOuterDz\": {0:F4},", p.Accelerator.OuterDeadzone));
            sb.AppendLine("  \"brakeSource\": \"" + p.Brake.Source + "\",");
            sb.AppendLine("  \"brakeInverted\": " + (p.Brake.Inverted ? "true" : "false") + ",");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  \"brakeRawMin\": {0:F2},", p.Brake.RawMin));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  \"brakeRawMax\": {0:F2},", p.Brake.RawMax));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  \"brakeInnerDz\": {0:F4},", p.Brake.InnerDeadzone));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  \"brakeOuterDz\": {0:F4},", p.Brake.OuterDeadzone));
            sb.AppendLine("  \"leftPaddle\": \"" + p.LeftPaddle + "\",");
            sb.AppendLine("  \"rightPaddle\": \"" + p.RightPaddle + "\",");
            sb.AppendLine("  \"optionalModeButton\": \"" + p.OptionalModeButton + "\",");
            sb.AppendLine("  \"paddleDebounceMs\": " + p.PaddleDebounceMs);
            sb.AppendLine("}");
            File.WriteAllText(filePath, sb.ToString(), Encoding.UTF8);
        }

        public static bool TryLoad(string filePath, out WheelProfile profile)
        {
            profile = WheelProfile.CreateRampageV900SDefault();
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return false;

            try
            {
                string json = File.ReadAllText(filePath, Encoding.UTF8);
                if (json.IndexOf("\"acceleratorSource\"", StringComparison.Ordinal) < 0)
                    return false;

                profile.SchemaVersion = GetInt(json, "schemaVersion", 1);
                profile.ProfileId = GetStr(json, "profileId", "custom");
                profile.ProfileName = GetStr(json, "profileName", "Custom Profile");
                profile.DeviceName = GetStr(json, "deviceName", "Unknown");
                profile.Protocol = GetStr(json, "protocol", "XInput");
                profile.SlotIndex = GetInt(json, "slotIndex", 0);
                profile.UsbVid = GetStr(json, "usbVid", "N/A");
                profile.UsbPid = GetStr(json, "usbPid", "N/A");
                profile.IsVerifiedCompatible = GetBool(json, "isVerifiedCompatible", false);

                profile.Accelerator.Source = ParseEnum<InputAxisSource>(GetStr(json, "acceleratorSource", "RightTrigger"), InputAxisSource.RightTrigger);
                profile.Accelerator.Inverted = GetBool(json, "acceleratorInverted", false);
                profile.Accelerator.RawMin = GetFloat(json, "acceleratorRawMin", 0f);
                profile.Accelerator.RawMax = GetFloat(json, "acceleratorRawMax", 255f);
                profile.Accelerator.InnerDeadzone = GetFloat(json, "acceleratorInnerDz", 0.03f);
                profile.Accelerator.OuterDeadzone = GetFloat(json, "acceleratorOuterDz", 0.02f);

                profile.Brake.Source = ParseEnum<InputAxisSource>(GetStr(json, "brakeSource", "LeftTrigger"), InputAxisSource.LeftTrigger);
                profile.Brake.Inverted = GetBool(json, "brakeInverted", false);
                profile.Brake.RawMin = GetFloat(json, "brakeRawMin", 0f);
                profile.Brake.RawMax = GetFloat(json, "brakeRawMax", 255f);
                profile.Brake.InnerDeadzone = GetFloat(json, "brakeInnerDz", 0.03f);
                profile.Brake.OuterDeadzone = GetFloat(json, "brakeOuterDz", 0.02f);

                profile.LeftPaddle = ParseEnum<InputButtonSource>(GetStr(json, "leftPaddle", "LeftShoulder_LB"), InputButtonSource.LeftShoulder_LB);
                profile.RightPaddle = ParseEnum<InputButtonSource>(GetStr(json, "rightPaddle", "RightShoulder_RB"), InputButtonSource.RightShoulder_RB);
                profile.OptionalModeButton = ParseEnum<InputButtonSource>(GetStr(json, "optionalModeButton", "None"), InputButtonSource.None);
                profile.PaddleDebounceMs = GetInt(json, "paddleDebounceMs", 20);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string Esc(string s) { return string.IsNullOrEmpty(s) ? "" : s.Replace("\\", "\\\\").Replace("\"", "\\\""); }
        private static string GetStr(string j, string k, string def) { Match m = Regex.Match(j, "\"" + k + "\"\\s*:\\s*\"([^\"]*)\""); return m.Success ? m.Groups[1].Value : def; }
        private static int GetInt(string j, string k, int def) { Match m = Regex.Match(j, "\"" + k + "\"\\s*:\\s*([-+]?[0-9]+)"); int v; return (m.Success && int.TryParse(m.Groups[1].Value, out v)) ? v : def; }
        private static float GetFloat(string j, string k, float def) { Match m = Regex.Match(j, "\"" + k + "\"\\s*:\\s*([-+]?[0-9]*\\.?[0-9]+)"); float v; return (m.Success && float.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) ? v : def; }
        private static bool GetBool(string j, string k, bool def) { Match m = Regex.Match(j, "\"" + k + "\"\\s*:\\s*(true|false)", RegexOptions.IgnoreCase); return m.Success ? string.Equals(m.Groups[1].Value, "true", StringComparison.OrdinalIgnoreCase) : def; }
        private static T ParseEnum<T>(string s, T def) where T : struct { T val; return Enum.TryParse<T>(s, true, out val) ? val : def; }
    }
}
