using System;
using System.Collections.Generic;

namespace VirtualTCU.Core
{
    public enum DrivingMode
    {
        D,
        S,
        M
    }

    public enum TcuState
    {
        DisarmedTelemetryOnly,
        SafeStandby,
        NeutralHold,
        ReverseHold,
        AutoDrive,
        KickdownActive,
        ManualOverride,
        ManualMode,
        ShiftInFlight,
        Faulted
    }

    public enum ShiftDirection
    {
        None,
        Up,
        Down
    }

    public enum ShiftOutcome
    {
        None,
        DryRunLogged,
        Verified,
        BlockedByInterlock,
        RejectedOverRev,
        RejectedInvalidGear,
        MissedTimeout,
        ExecutionError
    }

    public sealed class TelemetrySnapshot
    {
        public bool IsConnected { get; set; }
        public long ReceivedTimestampMs { get; set; }
        public long LastFreshChangeTimestampMs { get; set; }
        public double HttpLatencyMs { get; set; }

        public string Game { get; set; }
        public string TruckBrand { get; set; }
        public string TruckName { get; set; }
        public string ShifterType { get; set; }

        public float RpmLimit { get; set; }
        public int ForwardGearCount { get; set; }
        public int ReverseGearCount { get; set; }

        public float EngineRpm { get; set; }
        public float SpeedMps { get; set; }
        public int EngineGear { get; set; }
        public int DisplayedGear { get; set; }

        public bool EngineEnabled { get; set; }
        public bool ElectricEnabled { get; set; }
        public bool GamePaused { get; set; }
        public float CruiseControlMps { get; set; }
        public bool MotorBrake { get; set; }
        public int RetarderLevel { get; set; }
        public float CargoMassKg { get; set; }

        public TelemetrySnapshot()
        {
            Game = "";
            TruckBrand = "";
            TruckName = "";
            ShifterType = "";
        }

        public float SpeedKmh { get { return SpeedMps * 3.6f; } }

        public long FreshnessAgeMs(long nowMs)
        {
            if (!IsConnected || LastFreshChangeTimestampMs <= 0) return long.MaxValue;
            return Math.Max(0, nowMs - LastFreshChangeTimestampMs);
        }

        public bool IsValidVehicleData()
        {
            return !float.IsNaN(EngineRpm) && !float.IsInfinity(EngineRpm)
                && !float.IsNaN(SpeedMps) && !float.IsInfinity(SpeedMps)
                && EngineRpm >= 0f
                && RpmLimit > 500f
                && ForwardGearCount >= 2;
        }
    }

    public sealed class InputSnapshot
    {
        public bool IsConnected { get; set; }
        public int SlotIndex { get; set; }
        public long TimestampMs { get; set; }

        public byte RawThrottle { get; set; }
        public byte RawBrake { get; set; }
        public float ThrottleNormalized { get; set; }
        public float ThrottleRatePerSec { get; set; }
        public float BrakeNormalized { get; set; }

        public bool LeftPaddlePressedEdge { get; set; }
        public bool RightPaddlePressedEdge { get; set; }
        public bool LeftPaddleHeld { get; set; }
        public bool RightPaddleHeld { get; set; }
    }

    public sealed class ModeCalibration
    {
        public float UpshiftLightThrottleNorm { get; set; }
        public float UpshiftMediumThrottleNorm { get; set; }
        public float UpshiftHeavyThrottleNorm { get; set; }
        public float DownshiftCoastNorm { get; set; }
        public float DownshiftBrakingNorm { get; set; }
        public int MinShiftCooldownMs { get; set; }
        public int OppositeDirectionLockoutMs { get; set; }
        public int GearRetentionMs { get; set; }
        public float KickdownThrottleThreshold { get; set; }
        public float KickdownRapidRatePerSec { get; set; }
        public float KickdownMaxLandingNorm { get; set; }
        public int KickdownCooldownMs { get; set; }
    }

    public sealed class VehicleProfile
    {
        public string ProfileName { get; set; }
        public float DefaultIdleRpm { get; set; }
        public float RedlineGuardFraction { get; set; }
        public float OverRevRejectFraction { get; set; }
        public float AntiStallMarginRpm { get; set; }
        public ModeCalibration DriveMode { get; set; }
        public ModeCalibration SportMode { get; set; }

        public static VehicleProfile CreateForVehicle(float rpmLimit, int forwardGears, string truckName)
        {
            bool isHighRpm = rpmLimit >= 4000f;
            float idle = isHighRpm ? 800f : 550f;
            string label = string.IsNullOrEmpty(truckName)
                ? (isHighRpm ? "Generic High-RPM" : "Generic Diesel (" + forwardGears + "spd)")
                : truckName + " (" + forwardGears + "spd Auto)";

            return new VehicleProfile
            {
                ProfileName = label,
                DefaultIdleRpm = idle,
                RedlineGuardFraction = 0.97f,
                OverRevRejectFraction = 0.94f,
                AntiStallMarginRpm = 80f,
                DriveMode = new ModeCalibration
                {
                    UpshiftLightThrottleNorm = 0.46f,
                    UpshiftMediumThrottleNorm = 0.62f,
                    UpshiftHeavyThrottleNorm = 0.80f,
                    DownshiftCoastNorm = 0.22f,
                    DownshiftBrakingNorm = 0.32f,
                    MinShiftCooldownMs = 450,
                    OppositeDirectionLockoutMs = 900,
                    GearRetentionMs = 600,
                    KickdownThrottleThreshold = 0.92f,
                    KickdownRapidRatePerSec = 4.0f,
                    KickdownMaxLandingNorm = 0.76f,
                    KickdownCooldownMs = 2500
                },
                SportMode = new ModeCalibration
                {
                    UpshiftLightThrottleNorm = 0.60f,
                    UpshiftMediumThrottleNorm = 0.76f,
                    UpshiftHeavyThrottleNorm = 0.90f,
                    DownshiftCoastNorm = 0.34f,
                    DownshiftBrakingNorm = 0.48f,
                    MinShiftCooldownMs = 250,
                    OppositeDirectionLockoutMs = 550,
                    GearRetentionMs = 1800,
                    KickdownThrottleThreshold = 0.88f,
                    KickdownRapidRatePerSec = 3.0f,
                    KickdownMaxLandingNorm = 0.84f,
                    KickdownCooldownMs = 1500
                }
            };
        }
    }

    public sealed class TcuConfig
    {
        public string TelemetryEndpointUrl { get; set; }
        public int TelemetryStaleTimeoutMs { get; set; }
        public int XInputSlot { get; set; }
        public float PedalInnerDeadzone { get; set; }
        public float PedalOuterDeadzone { get; set; }
        public int PaddleDebounceMs { get; set; }
        public int ArmGestureWindowMs { get; set; }
        public int ArmGestureHoldMs { get; set; }

        public bool DryRunMode { get; set; }
        public ushort ShiftUpScanCode { get; set; }
        public bool ShiftUpExtended { get; set; }
        public ushort ShiftDownScanCode { get; set; }
        public bool ShiftDownExtended { get; set; }
        public int ShiftPulseDurationMs { get; set; }
        public int MinShiftCommandIntervalMs { get; set; }
        public int ShiftVerifyTimeoutMs { get; set; }
        public int MaxConsecutiveMissedShifts { get; set; }

        public int ManualOverrideTimeoutMs { get; set; }
        public bool KickdownEnabled { get; set; }
        public bool ManualModeAntiStallEnabled { get; set; }
        public string TargetProcessName { get; set; }
        public DrivingMode InitialMode { get; set; }

        // Compact Overlay settings
        public double OverlayLeft { get; set; }
        public double OverlayTop { get; set; }
        public double OverlayOpacity { get; set; }

        public static TcuConfig CreateSafeDefault()
        {
            return new TcuConfig
            {
                TelemetryEndpointUrl = "http://127.0.0.1:38471/snapshot",
                TelemetryStaleTimeoutMs = 400,
                XInputSlot = 0,
                PedalInnerDeadzone = 0.03f,
                PedalOuterDeadzone = 0.02f,
                PaddleDebounceMs = 20,
                ArmGestureWindowMs = 200,
                ArmGestureHoldMs = 500,

                DryRunMode = true,           // Development & automated test default
                ShiftUpScanCode = 0x2A,      // Left Shift
                ShiftUpExtended = false,
                ShiftDownScanCode = 0x1D,    // Left Ctrl
                ShiftDownExtended = false,
                ShiftPulseDurationMs = 40,
                MinShiftCommandIntervalMs = 150,
                ShiftVerifyTimeoutMs = 700,
                MaxConsecutiveMissedShifts = 3,

                ManualOverrideTimeoutMs = 8000,
                KickdownEnabled = true,
                ManualModeAntiStallEnabled = true,
                TargetProcessName = "eurotrucks2",
                InitialMode = DrivingMode.D,
                OverlayLeft = 24,
                OverlayTop = 24,
                OverlayOpacity = 0.90
            };
        }

        public static TcuConfig CreateLiveDefault()
        {
            TcuConfig cfg = CreateSafeDefault();
            cfg.DryRunMode = false;               // Live SendInput enabled AFTER explicit LB+RB ARM gesture
            cfg.InitialMode = DrivingMode.M;      // Start controlled live rollout in Manual (M) mode
            cfg.MaxConsecutiveMissedShifts = 1;   // On any shift verification timeout in live mode -> stop & disarm
            return cfg;
        }
    }

    public sealed class ShiftRequest
    {
        public ShiftDirection Direction { get; set; }
        public int FromGear { get; set; }
        public int TargetGear { get; set; }
        public string Reason { get; set; }
        public long RequestedAtMs { get; set; }
    }

    public sealed class ShiftLogEntry
    {
        public DateTime TimestampUtc { get; set; }
        public DrivingMode Mode { get; set; }
        public TcuState State { get; set; }
        public ShiftDirection Direction { get; set; }
        public int PreGear { get; set; }
        public int PostGear { get; set; }
        public float Rpm { get; set; }
        public float SpeedKmh { get; set; }
        public float ThrottlePct { get; set; }
        public float BrakePct { get; set; }
        public bool DryRun { get; set; }
        public ShiftOutcome Outcome { get; set; }
        public string Reason { get; set; }
    }

    public sealed class TcuTickResult
    {
        public TcuState State { get; set; }
        public DrivingMode Mode { get; set; }
        public bool IsArmed { get; set; }
        public string SafetyInterlockReason { get; set; }
        public ShiftRequest ShiftCommand { get; set; }
        public string PendingTransition { get; set; }
        public ShiftOutcome LastOutcome { get; set; }
        public string LastEventMessage { get; set; }
        public string LastDisarmReason { get; set; }
        public bool ArmGestureInProgress { get; set; }
        public int ArmGestureHoldElapsedMs { get; set; }
        public int ArmGestureHoldRequiredMs { get; set; }
        public bool DisarmedThisTick { get; set; }
        public float EstimatedIdleRpm { get; set; }
        public bool KickdownActive { get; set; }
        public int ManualOverrideRemainingMs { get; set; }
    }
}
