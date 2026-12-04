using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using VirtualTCU.Core;

namespace VirtualTCU.Input
{
    public sealed class RawControllerState
    {
        public bool IsConnected { get; set; }
        public string Protocol { get; set; }
        public int SlotIndex { get; set; }
        public ushort ButtonsMask { get; set; }
        public byte LeftTrigger { get; set; }
        public byte RightTrigger { get; set; }
        public short LeftStickX { get; set; }
        public short LeftStickY { get; set; }
        public short RightStickX { get; set; }
        public short RightStickY { get; set; }
        // DirectInput / Windows Joystick 16-bit axes (0..65535) & 32-bit button mask
        public int DiAxisX { get; set; }
        public int DiAxisY { get; set; }
        public int DiAxisZ { get; set; }
        public int DiAxisR { get; set; }
        public int DiAxisU { get; set; }
        public int DiAxisV { get; set; }
        public uint DiButtonsMask { get; set; }
        public string ActiveInputSummary { get; set; }
    }

    /// <summary>
    /// Universal profile-driven XInput reader (defaults to verified Rampage V900-S profile).
    /// Supports configurable axis/button mapping, axis inversion, calibration, deadzones,
    /// EMA filtering, windowed throttle derivative, and debounced single-rising-edge detection.
    /// Invalid profiles or disconnected devices immediately invalidate input state (fail-closed).
    /// </summary>
    public sealed class XInputWheelReader : IWheelInputReader
    {
        public string Protocol { get { return "XInput"; } }
        private const uint ERROR_SUCCESS = 0;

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
        private struct XINPUT_STATE
        {
            public uint dwPacketNumber;
            public XINPUT_GAMEPAD Gamepad;
        }

        [DllImport("xinput1_4.dll")]
        private static extern uint XInputGetState(uint dwUserIndex, out XINPUT_STATE pState);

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

        public RawControllerState LastRawState { get; private set; }
        public bool IsActiveProfileValid { get { return _profileValid; } }

        public XInputWheelReader(TcuConfig config, WheelProfile initialProfile = null)
        {
            if (config == null) throw new ArgumentNullException("config");
            _config = config;
            WheelProfile p = initialProfile ?? WheelProfile.CreateRampageV900SDefault();
            p.SlotIndex = _config.XInputSlot;
            p.PaddleDebounceMs = _config.PaddleDebounceMs;
            if (initialProfile == null)
            {
                p.Accelerator.InnerDeadzone = _config.PedalInnerDeadzone;
                p.Accelerator.OuterDeadzone = _config.PedalOuterDeadzone;
                p.Brake.InnerDeadzone = _config.PedalInnerDeadzone;
                p.Brake.OuterDeadzone = _config.PedalOuterDeadzone;
            }
            ApplyProfile(p);
            LastRawState = new RawControllerState { ActiveInputSummary = "None" };
        }

        public ProfileValidationResult ApplyProfile(WheelProfile profile)
        {
            ProfileValidationResult res = WheelProfileValidator.Validate(profile);
            lock (_profileLock)
            {
                _profileValid = res.IsValid;
                if (res.IsValid)
                {
                    _profile = profile.Clone();
                }
            }
            return res;
        }

        public WheelProfile GetActiveProfileCopy()
        {
            lock (_profileLock)
            {
                return _profile != null ? _profile.Clone() : WheelProfile.CreateRampageV900SDefault();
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

            if (!valid || p == null)
            {
                LastRawState = new RawControllerState { IsConnected = false, ActiveInputSummary = "INVALID PROFILE" };
                return MakeDisconnectedSnapshot(0, nowMs);
            }

            XINPUT_STATE state;
            uint res = XInputGetState((uint)p.SlotIndex, out state);
            if (res != ERROR_SUCCESS)
            {
                LastRawState = new RawControllerState { IsConnected = false, SlotIndex = p.SlotIndex, ActiveInputSummary = "Disconnected" };
                return MakeDisconnectedSnapshot(p.SlotIndex, nowMs);
            }

            RawControllerState raw = new RawControllerState
            {
                IsConnected = true,
                SlotIndex = p.SlotIndex,
                ButtonsMask = state.Gamepad.wButtons,
                LeftTrigger = state.Gamepad.bLeftTrigger,
                RightTrigger = state.Gamepad.bRightTrigger,
                LeftStickX = state.Gamepad.sThumbLX,
                LeftStickY = state.Gamepad.sThumbLY,
                RightStickX = state.Gamepad.sThumbRX,
                RightStickY = state.Gamepad.sThumbRY,
                ActiveInputSummary = DetectActiveInputLabel(state.Gamepad)
            };
            LastRawState = raw;

            return ProcessGamepadState(raw, p, nowMs);
        }

        /// <summary>
        /// Backwards-compatible raw Rampage V900-S helper for existing unit tests.
        /// </summary>
        public InputSnapshot ProcessRaw(byte rawRt, byte rawLt, bool rawLb, bool rawRb, long nowMs)
        {
            if (!_profileValid)
                return MakeDisconnectedSnapshot(_profile != null ? _profile.SlotIndex : 0, nowMs);

            ushort mask = 0;
            if (rawLb) mask |= 0x0100;
            if (rawRb) mask |= 0x0200;
            RawControllerState raw = new RawControllerState
            {
                IsConnected = true,
                SlotIndex = _profile != null ? _profile.SlotIndex : 0,
                RightTrigger = rawRt,
                LeftTrigger = rawLt,
                ButtonsMask = mask
            };
            return ProcessGamepadState(raw, GetActiveProfileCopy(), nowMs);
        }

        public InputSnapshot ProcessGamepadState(RawControllerState raw, WheelProfile p, long nowMs)
        {
            if (raw == null || !raw.IsConnected || !WheelProfileValidator.Validate(p).IsValid)
                return MakeDisconnectedSnapshot(p != null ? p.SlotIndex : 0, nowMs);

            float tNorm = EvaluateAxis(raw, p.Accelerator);
            float bNorm = EvaluateAxis(raw, p.Brake);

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

            bool rawLb = IsButtonPressed(raw.ButtonsMask, p.LeftPaddle);
            bool rawRb = IsButtonPressed(raw.ButtonsMask, p.RightPaddle);

            bool lbEdge = UpdateDebounce(rawLb, nowMs, p.PaddleDebounceMs, ref _lbCandidate, ref _lbChangedAtMs, ref _lbDebounced);
            bool rbEdge = UpdateDebounce(rawRb, nowMs, p.PaddleDebounceMs, ref _rbCandidate, ref _rbChangedAtMs, ref _rbDebounced);

            return new InputSnapshot
            {
                IsConnected = true,
                SlotIndex = p.SlotIndex,
                TimestampMs = nowMs,
                RawThrottle = raw.RightTrigger,
                RawBrake = raw.LeftTrigger,
                ThrottleNormalized = _emaThrottle,
                ThrottleRatePerSec = ratePerSec,
                BrakeNormalized = _emaBrake,
                LeftPaddlePressedEdge = lbEdge,
                RightPaddlePressedEdge = rbEdge,
                LeftPaddleHeld = _lbDebounced,
                RightPaddleHeld = _rbDebounced
            };
        }

        public static float EvaluateAxis(RawControllerState raw, AxisMapping map)
        {
            float rawVal = ReadAxisRaw(raw, map.Source);
            float span = Math.Max(1f, map.RawMax - map.RawMin);
            float u = (rawVal - map.RawMin) / span;
            if (u < 0f) u = 0f;
            if (u > 1f) u = 1f;
            if (map.Inverted) u = 1f - u;

            if (u <= map.InnerDeadzone) return 0f;
            if (u >= 1f - map.OuterDeadzone) return 1f;
            return (u - map.InnerDeadzone) / (1f - map.InnerDeadzone - map.OuterDeadzone);
        }

        private static float ReadAxisRaw(RawControllerState raw, InputAxisSource src)
        {
            switch (src)
            {
                case InputAxisSource.RightTrigger: return raw.RightTrigger;
                case InputAxisSource.LeftTrigger: return raw.LeftTrigger;
                case InputAxisSource.LeftStickX: return (raw.LeftStickX + 32768f) * (255f / 65535f);
                case InputAxisSource.LeftStickY: return (raw.LeftStickY + 32768f) * (255f / 65535f);
                case InputAxisSource.RightStickX: return (raw.RightStickX + 32768f) * (255f / 65535f);
                case InputAxisSource.RightStickY: return (raw.RightStickY + 32768f) * (255f / 65535f);
                default: return 0f;
            }
        }

        public static bool IsButtonPressed(ushort mask, InputButtonSource btn)
        {
            switch (btn)
            {
                case InputButtonSource.DPadUp: return (mask & 0x0001) != 0;
                case InputButtonSource.DPadDown: return (mask & 0x0002) != 0;
                case InputButtonSource.DPadLeft: return (mask & 0x0004) != 0;
                case InputButtonSource.DPadRight: return (mask & 0x0008) != 0;
                case InputButtonSource.Start: return (mask & 0x0010) != 0;
                case InputButtonSource.Back: return (mask & 0x0020) != 0;
                case InputButtonSource.LeftThumb_L3: return (mask & 0x0040) != 0;
                case InputButtonSource.RightThumb_R3: return (mask & 0x0080) != 0;
                case InputButtonSource.LeftShoulder_LB: return (mask & 0x0100) != 0;
                case InputButtonSource.RightShoulder_RB: return (mask & 0x0200) != 0;
                case InputButtonSource.A: return (mask & 0x1000) != 0;
                case InputButtonSource.B: return (mask & 0x2000) != 0;
                case InputButtonSource.X: return (mask & 0x4000) != 0;
                case InputButtonSource.Y: return (mask & 0x8000) != 0;
                default: return false;
            }
        }

        public static InputButtonSource DetectPressedButton(ushort mask)
        {
            foreach (InputButtonSource btn in Enum.GetValues(typeof(InputButtonSource)))
            {
                if (btn != InputButtonSource.None && IsButtonPressed(mask, btn))
                    return btn;
            }
            return InputButtonSource.None;
        }

        public static InputAxisSource DetectActiveAxis(RawControllerState raw)
        {
            if (raw == null || !raw.IsConnected) return InputAxisSource.None;
            if (raw.RightTrigger > 120) return InputAxisSource.RightTrigger;
            if (raw.LeftTrigger > 120) return InputAxisSource.LeftTrigger;
            if (Math.Abs((int)raw.LeftStickY) > 20000) return InputAxisSource.LeftStickY;
            if (Math.Abs((int)raw.RightStickY) > 20000) return InputAxisSource.RightStickY;
            if (Math.Abs((int)raw.LeftStickX) > 20000) return InputAxisSource.LeftStickX;
            if (Math.Abs((int)raw.RightStickX) > 20000) return InputAxisSource.RightStickX;
            return InputAxisSource.None;
        }

        private static string DetectActiveInputLabel(XINPUT_GAMEPAD g)
        {
            List<string> active = new List<string>();
            if (g.bRightTrigger > 30) active.Add("RT=" + g.bRightTrigger);
            if (g.bLeftTrigger > 30) active.Add("LT=" + g.bLeftTrigger);
            InputButtonSource btn = DetectPressedButton(g.wButtons);
            if (btn != InputButtonSource.None) active.Add("BTN=" + btn);
            return active.Count == 0 ? "Idle" : string.Join(", ", active);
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
