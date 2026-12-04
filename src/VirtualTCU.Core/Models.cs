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
        Suspended,
        NeutralHold,
        ReverseHold,
        AutoDrive,
        KickdownActive,
        ManualOverride,
        ManualMode,
        ShiftInFlight,
        Faulted
    }

    public enum SafetyPolicyAction
    {
        Warning,
        Suspended,
        Disarmed,
        Fault
    }

    public enum TelemetryHealthStatus
    {
        Connected,
        Paused,
        Stale,
        Disconnected,
        Unavailable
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
        Dispatched,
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

        public TelemetryHealthStatus EvaluateHealth(long nowMs, int staleTimeoutMs)
        {
            if (!IsConnected) return TelemetryHealthStatus.Disconnected;
            if (!IsValidVehicleData()) return TelemetryHealthStatus.Unavailable;
            if (GamePaused) return TelemetryHealthStatus.Paused;
            if (FreshnessAgeMs(nowMs) > staleTimeoutMs) return TelemetryHealthStatus.Stale;
            return TelemetryHealthStatus.Connected;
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
                    UpshiftLightThrottleNorm = 0.40f,
                    UpshiftMediumThrottleNorm = 0.58f,
                    UpshiftHeavyThrottleNorm = 0.76f,
                    DownshiftCoastNorm = 0.15f,
                    DownshiftBrakingNorm = 0.28f,
                    MinShiftCooldownMs = 500,
                    OppositeDirectionLockoutMs = 1800,
                    GearRetentionMs = 800,
                    KickdownThrottleThreshold = 0.85f,
                    KickdownRapidRatePerSec = 3.5f,
                    KickdownMaxLandingNorm = 0.85f,
                    KickdownCooldownMs = 1500
                },
                SportMode = new ModeCalibration
                {
                    UpshiftLightThrottleNorm = 0.56f,
                    UpshiftMediumThrottleNorm = 0.72f,
                    UpshiftHeavyThrottleNorm = 0.88f,
                    DownshiftCoastNorm = 0.26f,
                    DownshiftBrakingNorm = 0.42f,
                    MinShiftCooldownMs = 350,
                    OppositeDirectionLockoutMs = 1400,
                    GearRetentionMs = 1500,
                    KickdownThrottleThreshold = 0.78f,
                    KickdownRapidRatePerSec = 2.5f,
                    KickdownMaxLandingNorm = 0.88f,
                    KickdownCooldownMs = 1100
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

        // Stage C: Configurable Safety Policies (mandatory protections remain locked)
        public SafetyPolicySettings SafetyPolicy { get; set; }

        // Stage D: Configurable D & S Transmission Scheduling
        public TransmissionScheduleSettings ScheduleSettings { get; set; }

        public static TcuConfig CreateSafeDefault()
        {
            SafetyPolicySettings policy = SafetyPolicySettings.CreateDefault();
            TransmissionScheduleSettings sched = TransmissionScheduleSettings.CreateDefault();
            return new TcuConfig
            {
                TelemetryEndpointUrl = "http://127.0.0.1:38471/snapshot",
                TelemetryStaleTimeoutMs = policy.TelemetryStaleTimeoutMs,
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
                OverlayOpacity = 0.90,
                SafetyPolicy = policy,
                ScheduleSettings = sched
            };
        }

        public static TcuConfig CreateLiveDefault()
        {
            TcuConfig cfg = CreateSafeDefault();
            cfg.DryRunMode = false;               // Live SendInput enabled AFTER explicit LB+RB ARM gesture
            cfg.InitialMode = DrivingMode.M;      // Start controlled live rollout in Manual (M) mode
            cfg.ShiftVerifyTimeoutMs = 1100;      // Accommodates ETS2 Neutral/Reverse & clutch engagement latency
            cfg.MaxConsecutiveMissedShifts = 3;   // Fault after 3 consecutive genuinely dispatched missed shifts
            cfg.SafetyPolicy.ShiftConfirmTimeoutMs = 1100;
            cfg.SafetyPolicy.MissedShiftFaultThreshold = 3;
            return cfg;
        }
    }

    public sealed class SafetyPolicySettings
    {
        // Mandatory protections — ALWAYS true, cannot be disabled via UI or config
        public bool MandatoryForegroundProtection { get { return true; } }
        public bool MandatoryTelemetryIntegrity { get { return true; } }
        public bool MandatoryTelemetryStaleGuard { get { return true; } }
        public bool MandatoryInputDeviceIntegrity { get { return true; } }
        public bool MandatoryShifterCompatibility { get { return true; } }
        public bool MandatoryEmergencyDisarm { get { return true; } }

        // Configurable non-critical policies
        public SafetyPolicyAction GamePausedAction { get; set; }
        public SafetyPolicyAction EngineOffAction { get; set; }
        public SafetyPolicyAction FocusLostAction { get; set; }
        public SafetyPolicyAction NonCriticalConditionAction { get; set; }
        public SafetyPolicyAction NeutralReverseAutoAction { get; set; }

        public int MissedShiftFaultThreshold { get; set; }
        public int ShiftConfirmTimeoutMs { get; set; }
        public int TelemetryStaleTimeoutMs { get; set; }

        public bool AllowAutoUpshift { get; set; }
        public bool AllowAutoDownshift { get; set; }
        public float MinAutoShiftSpeedKmh { get; set; }
        public int AutoGearCooldownMs { get; set; }

        public static SafetyPolicySettings CreateDefault()
        {
            return new SafetyPolicySettings
            {
                GamePausedAction = SafetyPolicyAction.Disarmed,
                EngineOffAction = SafetyPolicyAction.Disarmed,
                FocusLostAction = SafetyPolicyAction.Disarmed,
                NonCriticalConditionAction = SafetyPolicyAction.Warning,
                NeutralReverseAutoAction = SafetyPolicyAction.Suspended,
                MissedShiftFaultThreshold = 3,
                ShiftConfirmTimeoutMs = 1100,
                TelemetryStaleTimeoutMs = 400,
                AllowAutoUpshift = true,
                AllowAutoDownshift = true,
                MinAutoShiftSpeedKmh = 3.6f,
                AutoGearCooldownMs = 0
            };
        }

        public SafetyPolicySettings CloneAndClamp()
        {
            SafetyPolicySettings copy = new SafetyPolicySettings
            {
                GamePausedAction = (GamePausedAction == SafetyPolicyAction.Fault) ? SafetyPolicyAction.Disarmed : GamePausedAction,
                EngineOffAction = (EngineOffAction == SafetyPolicyAction.Fault) ? SafetyPolicyAction.Disarmed : EngineOffAction,
                // FocusLost can ONLY be Suspended or Disarmed — NEVER Warning (live input must always be blocked!)
                FocusLostAction = (FocusLostAction == SafetyPolicyAction.Suspended) ? SafetyPolicyAction.Suspended : SafetyPolicyAction.Disarmed,
                NonCriticalConditionAction = (NonCriticalConditionAction == SafetyPolicyAction.Suspended) ? SafetyPolicyAction.Suspended : SafetyPolicyAction.Warning,
                NeutralReverseAutoAction = (NeutralReverseAutoAction == SafetyPolicyAction.Disarmed) ? SafetyPolicyAction.Disarmed : SafetyPolicyAction.Suspended,
                MissedShiftFaultThreshold = ClampInt(MissedShiftFaultThreshold, 1, 10),
                ShiftConfirmTimeoutMs = ClampInt(ShiftConfirmTimeoutMs, 400, 2500),
                TelemetryStaleTimeoutMs = ClampInt(TelemetryStaleTimeoutMs, 300, 1500),
                AllowAutoUpshift = AllowAutoUpshift,
                AllowAutoDownshift = AllowAutoDownshift,
                MinAutoShiftSpeedKmh = ClampFloat(MinAutoShiftSpeedKmh, 0f, 30f),
                AutoGearCooldownMs = (AutoGearCooldownMs <= 0) ? 0 : ClampInt(AutoGearCooldownMs, 150, 2000)
            };
            return copy;
        }

        private static int ClampInt(int v, int min, int max) { return v < min ? min : (v > max ? max : v); }
        private static float ClampFloat(float v, float min, float max) { return v < min ? min : (v > max ? max : v); }
    }

    public sealed class TransmissionScheduleSettings
    {
        // D (Drive) mode normalized RPM thresholds (0.0 = idle, 1.0 = redline)
        public float DriveUpshiftLightNorm { get; set; }
        public float DriveUpshiftHeavyNorm { get; set; }
        public float DriveDownshiftCoastNorm { get; set; }
        public float DriveDownshiftBrakingNorm { get; set; }
        public float DriveDownshiftHysteresisNorm { get; set; }
        public int DriveCooldownMs { get; set; }

        // S (Sport) mode normalized RPM thresholds
        public float SportUpshiftLightNorm { get; set; }
        public float SportUpshiftHeavyNorm { get; set; }
        public float SportDownshiftCoastNorm { get; set; }
        public float SportDownshiftBrakingNorm { get; set; }
        public float SportDownshiftHysteresisNorm { get; set; }
        public int SportCooldownMs { get; set; }

        public static TransmissionScheduleSettings CreateDefault()
        {
            return new TransmissionScheduleSettings
            {
                DriveUpshiftLightNorm = 0.40f,
                DriveUpshiftHeavyNorm = 0.76f,
                DriveDownshiftCoastNorm = 0.15f,
                DriveDownshiftBrakingNorm = 0.28f,
                DriveDownshiftHysteresisNorm = 0.00f,
                DriveCooldownMs = 500,

                SportUpshiftLightNorm = 0.56f,
                SportUpshiftHeavyNorm = 0.88f,
                SportDownshiftCoastNorm = 0.26f,
                SportDownshiftBrakingNorm = 0.42f,
                SportDownshiftHysteresisNorm = 0.00f,
                SportCooldownMs = 350
            };
        }

        public TransmissionScheduleSettings CloneAndClamp()
        {
            float dUpL = ClampF(DriveUpshiftLightNorm, 0.30f, 0.85f);
            float dUpH = ClampF(DriveUpshiftHeavyNorm, Math.Min(0.95f, dUpL + 0.05f), 0.95f);
            float dDnC = ClampF(DriveDownshiftCoastNorm, 0.10f, Math.Max(0.12f, dUpL - 0.10f));
            float dDnB = ClampF(DriveDownshiftBrakingNorm, dDnC, Math.Max(dDnC, dUpL - 0.05f));

            float sUpL = ClampF(SportUpshiftLightNorm, 0.35f, 0.90f);
            float sUpH = ClampF(SportUpshiftHeavyNorm, Math.Min(0.96f, sUpL + 0.05f), 0.96f);
            float sDnC = ClampF(SportDownshiftCoastNorm, 0.15f, Math.Max(0.16f, sUpL - 0.10f));
            float sDnB = ClampF(SportDownshiftBrakingNorm, sDnC, Math.Max(sDnC, sUpL - 0.05f));

            return new TransmissionScheduleSettings
            {
                DriveUpshiftLightNorm = dUpL,
                DriveUpshiftHeavyNorm = dUpH,
                DriveDownshiftCoastNorm = dDnC,
                DriveDownshiftBrakingNorm = dDnB,
                DriveDownshiftHysteresisNorm = ClampF(DriveDownshiftHysteresisNorm, 0.00f, 0.20f),
                DriveCooldownMs = ClampI(DriveCooldownMs, 150, 2000),

                SportUpshiftLightNorm = sUpL,
                SportUpshiftHeavyNorm = sUpH,
                SportDownshiftCoastNorm = sDnC,
                SportDownshiftBrakingNorm = sDnB,
                SportDownshiftHysteresisNorm = ClampF(SportDownshiftHysteresisNorm, 0.00f, 0.20f),
                SportCooldownMs = ClampI(SportCooldownMs, 150, 2000)
            };
        }

        private static int ClampI(int v, int min, int max) { return v < min ? min : (v > max ? max : v); }
        private static float ClampF(float v, float min, float max) { return v < min ? min : (v > max ? max : v); }
    }

    public sealed class ShiftRequest
    {
        public ShiftDirection Direction { get; set; }
        public int FromGear { get; set; }
        public int TargetGear { get; set; }
        public string Reason { get; set; }
        public long RequestedAtMs { get; set; }
        public long DispatchedAtMs { get; set; }
        public bool WasDispatched { get; set; }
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
        public int ConsecutiveMissedShifts { get; set; }
        public int MaxConsecutiveMissedShifts { get; set; }
        public string ActiveWarningMessage { get; set; }
        public string SuspendedReason { get; set; }
    }
}
