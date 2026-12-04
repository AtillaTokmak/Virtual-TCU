using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using VirtualTCU.Core;

namespace VirtualTCU.Input
{
    /// <summary>
    /// Generic zero-dependency Windows DirectInput / HID Game Controller reader via winmm.dll (joyGetPosEx).
    /// Supports up to 16 devices, 6 16-bit axes (X, Y, Z, R, U, V: 0..65535), 32 buttons, and POV hat.
    /// Passively reads inputs without interfering with Force Feedback or USB CDC serial ports.
    /// Fails closed (IsConnected = false) on disconnect or invalid profile.
    /// </summary>
    public sealed class DirectInputWheelReader : IWheelInputReader
    {
        private const uint JOYERR_NOERROR = 0;
        private const uint JOY_RETURNALL = 0x000000FF;

        [StructLayout(LayoutKind.Sequential)]
        private struct JOYINFOEX
        {
            public uint dwSize;
            public uint dwFlags;
            public uint dwXpos;
            public uint dwYpos;
            public uint dwZpos;
            public uint dwRpos;
            public uint dwUpos;
            public uint dwVpos;
            public uint dwButtons;
            public uint dwButtonNumber;
            public uint dwPOV;
            public uint dwReserved1;
            public uint dwReserved2;
        }

        [DllImport("winmm.dll")]
        private static extern uint joyGetPosEx(uint uJoyID, ref JOYINFOEX pji);

        private readonly TcuConfig _config;
        private readonly object _profileLock = new object();
        private WheelProfile _profile;
        private bool _profileValid;

        private float _emaThrottle;
        private float _emaBrake;
        private readonly Queue<KeyValuePair<long, float>> _throttleHistory = new Queue<KeyValuePair<long, float>>();

        private bool _lbDebounced, _lbCandidate;
        private long _lbChangedAtMs;
        private bool _rbDebounced, _rbCandidate;
        private long _rbChangedAtMs;

        public string Protocol { get { return "DirectInput"; } }
        public RawControllerState LastRawState { get; private set; }
        public bool IsActiveProfileValid { get { return _profileValid; } }

        public DirectInputWheelReader(TcuConfig config, WheelProfile initialProfile = null)
        {
            if (config == null) throw new ArgumentNullException("config");
            _config = config;
            WheelProfile p = initialProfile ?? CreateGenericDirectInputDefault(0);
            ApplyProfile(p);
            LastRawState = new RawControllerState { Protocol = "DirectInput", ActiveInputSummary = "None" };
        }

        public static WheelProfile CreateGenericDirectInputDefault(int joyId)
        {
            return new WheelProfile
            {
                SchemaVersion = 1,
                ProfileId = "directinput_generic_joy" + joyId,
                ProfileName = "Generic DirectInput Wheel (Joy " + joyId + ")",
                DeviceName = "DirectInput Game Controller",
                Protocol = "DirectInput",
                SlotIndex = joyId,
                UsbVid = "N/A",
                UsbPid = "N/A",
                IsVerifiedCompatible = false,
                Accelerator = new AxisMapping
                {
                    Source = InputAxisSource.DiAxisY,
                    Inverted = false,
                    RawMin = 0f,
                    RawMax = 65535f,
                    InnerDeadzone = 0.03f,
                    OuterDeadzone = 0.02f
                },
                Brake = new AxisMapping
                {
                    Source = InputAxisSource.DiAxisZ,
                    Inverted = false,
                    RawMin = 0f,
                    RawMax = 65535f,
                    InnerDeadzone = 0.03f,
                    OuterDeadzone = 0.02f
                },
                LeftPaddle = InputButtonSource.DiButton1,
                RightPaddle = InputButtonSource.DiButton2,
                OptionalModeButton = InputButtonSource.None,
                PaddleDebounceMs = 20
            };
        }

        public ProfileValidationResult ApplyProfile(WheelProfile profile)
        {
            ProfileValidationResult res = WheelProfileValidator.Validate(profile);
            lock (_profileLock)
            {
                _profileValid = res.IsValid;
                if (res.IsValid)
                    _profile = profile.Clone();
            }
            return res;
        }

        public WheelProfile GetActiveProfileCopy()
        {
            lock (_profileLock)
            {
                return _profile != null ? _profile.Clone() : CreateGenericDirectInputDefault(0);
            }
        }

        public InputSnapshot Poll(long nowMs)
        {
            WheelProfile p;
            bool valid;
            lock (_profileLock)
            {
                p = _profile;
                valid = _profileValid;
            }

            int slot = (p != null) ? p.SlotIndex : 0;
            if (!valid || p == null || slot < 0 || slot > 15)
            {
                LastRawState = new RawControllerState { IsConnected = false, Protocol = "DirectInput", SlotIndex = slot, ActiveInputSummary = "Invalid Profile" };
                return MakeDisconnectedSnapshot(slot, nowMs);
            }

            JOYINFOEX info = new JOYINFOEX();
            info.dwSize = (uint)Marshal.SizeOf(typeof(JOYINFOEX));
            info.dwFlags = JOY_RETURNALL;

            uint rc = joyGetPosEx((uint)slot, ref info);
            if (rc != JOYERR_NOERROR)
            {
                LastRawState = new RawControllerState { IsConnected = false, Protocol = "DirectInput", SlotIndex = slot, ActiveInputSummary = "Disconnected" };
                return MakeDisconnectedSnapshot(slot, nowMs);
            }

            RawControllerState raw = new RawControllerState
            {
                IsConnected = true,
                Protocol = "DirectInput",
                SlotIndex = slot,
                DiAxisX = (int)info.dwXpos,
                DiAxisY = (int)info.dwYpos,
                DiAxisZ = (int)info.dwZpos,
                DiAxisR = (int)info.dwRpos,
                DiAxisU = (int)info.dwUpos,
                DiAxisV = (int)info.dwVpos,
                DiButtonsMask = info.dwButtons,
                ActiveInputSummary = BuildActiveSummary(info)
            };
            LastRawState = raw;
            return ProcessDirectInputState(raw, p, nowMs);
        }

        /// <summary>
        /// Deterministic pure-data processing method for unit testing DirectInput mapping,
        /// inversion, deadzones, button debouncing, and disconnect/invalid fail-closed behavior.
        /// </summary>
        public InputSnapshot ProcessDirectInputState(RawControllerState raw, WheelProfile p, long nowMs)
        {
            if (raw == null || !raw.IsConnected || p == null || !WheelProfileValidator.Validate(p).IsValid)
                return MakeDisconnectedSnapshot(p != null ? p.SlotIndex : 0, nowMs);

            float tNorm = EvaluateDiAxis(raw, p.Accelerator);
            float bNorm = EvaluateDiAxis(raw, p.Brake);

            _emaThrottle = (0.45f * tNorm) + (0.55f * _emaThrottle);
            _emaBrake = (0.45f * bNorm) + (0.55f * _emaBrake);

            _throttleHistory.Enqueue(new KeyValuePair<long, float>(nowMs, _emaThrottle));
            while (_throttleHistory.Count > 1 && (nowMs - _throttleHistory.Peek().Key) > 60)
                _throttleHistory.Dequeue();

            float ratePerSec = 0f;
            if (_throttleHistory.Count >= 2)
            {
                KeyValuePair<long, float> oldest = _throttleHistory.Peek();
                long dtMs = nowMs - oldest.Key;
                if (dtMs >= 15)
                    ratePerSec = (_emaThrottle - oldest.Value) / (dtMs / 1000f);
            }

            bool rawLb = IsDiButtonPressed(raw.DiButtonsMask, p.LeftPaddle);
            bool rawRb = IsDiButtonPressed(raw.DiButtonsMask, p.RightPaddle);

            bool lbEdge = UpdateDebounce(rawLb, nowMs, p.PaddleDebounceMs, ref _lbCandidate, ref _lbChangedAtMs, ref _lbDebounced);
            bool rbEdge = UpdateDebounce(rawRb, nowMs, p.PaddleDebounceMs, ref _rbCandidate, ref _rbChangedAtMs, ref _rbDebounced);

            return new InputSnapshot
            {
                IsConnected = true,
                SlotIndex = p.SlotIndex,
                TimestampMs = nowMs,
                RawThrottle = (byte)Math.Min(255, Math.Max(0, (int)Math.Round(tNorm * 255f))),
                RawBrake = (byte)Math.Min(255, Math.Max(0, (int)Math.Round(bNorm * 255f))),
                ThrottleNormalized = _emaThrottle,
                ThrottleRatePerSec = ratePerSec,
                BrakeNormalized = _emaBrake,
                LeftPaddlePressedEdge = lbEdge,
                RightPaddlePressedEdge = rbEdge,
                LeftPaddleHeld = _lbDebounced,
                RightPaddleHeld = _rbDebounced
            };
        }

        public static float EvaluateDiAxis(RawControllerState raw, AxisMapping map)
        {
            if (raw == null || map == null || map.Source == InputAxisSource.None) return 0f;
            float rawVal = GetDiAxisRawValue(raw, map.Source);
            if (rawVal < 0f) return 0f;

            float min = map.RawMin;
            float max = map.RawMax;
            float span = max - min;
            if (Math.Abs(span) < 1f) return 0f;

            // Supports normal (0->65535, 32767->65535) AND reversed (65535->0, 32767->0) linear pedal ranges cleanly!
            float norm = (rawVal - min) / span;
            if (norm < 0f) norm = 0f;
            if (norm > 1f) norm = 1f;
            if (map.Inverted) norm = 1f - norm;

            float inDz = map.InnerDeadzone;
            float outDz = map.OuterDeadzone;
            if (norm <= inDz) return 0f;
            if (norm >= (1f - outDz)) return 1f;
            return (norm - inDz) / Math.Max(0.05f, 1f - inDz - outDz);
        }

        public static float GetDiAxisRawValue(RawControllerState raw, InputAxisSource src)
        {
            if (raw == null) return -1f;
            switch (src)
            {
                case InputAxisSource.DiAxisX: return raw.DiAxisX;
                case InputAxisSource.DiAxisY: return raw.DiAxisY;
                case InputAxisSource.DiAxisZ: return raw.DiAxisZ;
                case InputAxisSource.DiAxisR: return raw.DiAxisR;
                case InputAxisSource.DiAxisU: return raw.DiAxisU;
                case InputAxisSource.DiAxisV: return raw.DiAxisV;
                default: return -1f;
            }
        }

        public static bool IsDiButtonPressed(uint mask, InputButtonSource btn)
        {
            int idx = GetDiButtonBitIndex(btn);
            if (idx < 0 || idx > 31) return false;
            return (mask & (1u << idx)) != 0;
        }

        public static InputButtonSource DetectPressedDiButton(uint mask)
        {
            for (int i = 0; i < 32; i++)
            {
                if ((mask & (1u << i)) != 0)
                    return (InputButtonSource)((int)InputButtonSource.DiButton1 + i);
            }
            return InputButtonSource.None;
        }

        public static InputAxisSource DetectActiveDiAxis(RawControllerState raw, RawControllerState baseline = null)
        {
            if (raw == null || !raw.IsConnected) return InputAxisSource.None;
            if (baseline != null && baseline.IsConnected)
            {
                // Detect whichever axis moved by > 8000 counts from resting baseline in EITHER direction!
                InputAxisSource[] order = new InputAxisSource[]
                {
                    InputAxisSource.DiAxisY, InputAxisSource.DiAxisZ, InputAxisSource.DiAxisR,
                    InputAxisSource.DiAxisU, InputAxisSource.DiAxisV, InputAxisSource.DiAxisX
                };
                InputAxisSource best = InputAxisSource.None;
                float bestDelta = 8000f;
                for (int i = 0; i < order.Length; i++)
                {
                    float delta = Math.Abs(GetDiAxisRawValue(raw, order[i]) - GetDiAxisRawValue(baseline, order[i]));
                    if (delta > bestDelta)
                    {
                        bestDelta = delta;
                        best = order[i];
                    }
                }
                return best;
            }

            // Fallback without baseline: detect deviation from center (32767) or extreme
            if (Math.Abs(raw.DiAxisY - 32767) > 12000) return InputAxisSource.DiAxisY;
            if (Math.Abs(raw.DiAxisZ - 32767) > 12000) return InputAxisSource.DiAxisZ;
            if (Math.Abs(raw.DiAxisR - 32767) > 12000) return InputAxisSource.DiAxisR;
            if (Math.Abs(raw.DiAxisU - 32767) > 12000) return InputAxisSource.DiAxisU;
            if (Math.Abs(raw.DiAxisV - 32767) > 12000) return InputAxisSource.DiAxisV;
            if (Math.Abs(raw.DiAxisX - 32767) > 20000) return InputAxisSource.DiAxisX;
            return InputAxisSource.None;
        }

        private static int GetDiButtonBitIndex(InputButtonSource btn)
        {
            if (btn >= InputButtonSource.DiButton1 && btn <= InputButtonSource.DiButton32)
                return (int)btn - (int)InputButtonSource.DiButton1;
            return -1;
        }

        private static string BuildActiveSummary(JOYINFOEX info)
        {
            List<string> parts = new List<string>();
            if (info.dwYpos > 6000) parts.Add("Y=" + info.dwYpos);
            if (info.dwZpos > 6000) parts.Add("Z=" + info.dwZpos);
            if (info.dwRpos > 6000) parts.Add("R=" + info.dwRpos);
            if (info.dwUpos > 6000) parts.Add("U=" + info.dwUpos);
            if (info.dwVpos > 6000) parts.Add("V=" + info.dwVpos);
            InputButtonSource btn = DetectPressedDiButton(info.dwButtons);
            if (btn != InputButtonSource.None) parts.Add("BTN=" + btn);
            return parts.Count == 0 ? "Idle" : string.Join(", ", parts);
        }

        private InputSnapshot MakeDisconnectedSnapshot(int slot, long nowMs)
        {
            _emaThrottle = 0f;
            _emaBrake = 0f;
            _lbDebounced = _lbCandidate = false;
            _rbDebounced = _rbCandidate = false;
            return new InputSnapshot
            {
                IsConnected = false,
                SlotIndex = slot,
                TimestampMs = nowMs
            };
        }

        private bool UpdateDebounce(bool rawState, long nowMs, int debounceMs, ref bool candidate, ref long changedAtMs, ref bool debounced)
        {
            if (rawState != candidate)
            {
                candidate = rawState;
                changedAtMs = nowMs;
            }
            bool risingEdge = false;
            if (candidate != debounced && (nowMs - changedAtMs) >= debounceMs)
            {
                if (candidate && !debounced) risingEdge = true;
                debounced = candidate;
            }
            return risingEdge;
        }
    }
}
