using System;
using System.Collections.Generic;

namespace VirtualTCU.Core
{
    /// <summary>
    /// Deterministic Virtual TCU finite state machine.
    /// Pure domain logic with zero Win32, HTTP, or UI dependencies.
    /// </summary>
    public sealed class TcuStateMachine
    {
        private readonly TcuConfig _config;
        private VehicleProfile _profile;

        // Core state
        public DrivingMode Mode { get; private set; }
        public TcuState State { get; private set; }
        public bool IsArmed { get; private set; }
        public float EstimatedIdleRpm { get; private set; }
        public string ActiveProfileName { get { return _profile.ProfileName; } }

        // Shift tracking & anti-hunting
        private ShiftRequest _inFlightRequest;
        private int _consecutiveMissedShifts;
        private long _lastShiftCompletedMs;
        private ShiftDirection _lastShiftDirection;
        private long _lastKickdownMs;
        private long _kickdownRetentionUntilMs;
        private long _manualOverrideUntilMs;
        private long _throttleLiftRetentionUntilMs;
        private float _prevThrottle;

        // Online gear-ratio learning: K(gear) = RPM / SpeedMps
        private readonly Dictionary<int, float> _learnedGearK = new Dictionary<int, float>();
        private int _stableGear;
        private long _stableGearSinceMs;

        // Rampage V900-S LB+RB arming & fail-closed paddle priority state
        private bool _prevLbHeld;
        private bool _prevRbHeld;
        private long _lbRiseMs = -1;
        private long _rbRiseMs = -1;
        private bool _armGestureHolding;
        private long _armBothHeldSinceMs;
        private bool _armGestureConsumedUntilRelease;

        // Vehicle change detection
        private string _lastVehicleKey = "";

        public ShiftOutcome LastOutcome { get; private set; }
        public string LastEventMessage { get; private set; }
        public string LastDisarmReason { get; private set; }
        private string _activeWarningMessage;
        private string _suspendedReason;

        public TcuStateMachine(TcuConfig config)
        {
            if (config == null) throw new ArgumentNullException("config");
            _config = config;
            if (_config.SafetyPolicy == null)
                _config.SafetyPolicy = SafetyPolicySettings.CreateDefault();
            if (_config.ScheduleSettings == null)
                _config.ScheduleSettings = TransmissionScheduleSettings.CreateDefault();
            _profile = VehicleProfile.CreateForVehicle(2200f, 6, "Generic");
            ApplyScheduleToActiveProfile();
            EstimatedIdleRpm = _profile.DefaultIdleRpm;
            Mode = _config.InitialMode;
            IsArmed = false; // SAFETY INVARIANT: always starts DISARMED (telemetry-only)
            State = TcuState.DisarmedTelemetryOnly;
            LastOutcome = ShiftOutcome.None;
            LastEventMessage = "Startup: Telemetry-Only (Disarmed)";
            LastDisarmReason = "Startup default (Disarmed)";
        }

        public SafetyPolicySettings GetSafetyPolicyCopy()
        {
            return (_config.SafetyPolicy ?? SafetyPolicySettings.CreateDefault()).CloneAndClamp();
        }

        public void ApplySafetyPolicy(SafetyPolicySettings policy)
        {
            SafetyPolicySettings safe = (policy ?? SafetyPolicySettings.CreateDefault()).CloneAndClamp();
            _config.SafetyPolicy = safe;
            _config.TelemetryStaleTimeoutMs = safe.TelemetryStaleTimeoutMs;
            _config.ShiftVerifyTimeoutMs = safe.ShiftConfirmTimeoutMs;
            _config.MaxConsecutiveMissedShifts = safe.MissedShiftFaultThreshold;
            LastEventMessage = "Safety policy updated";
        }

        public TransmissionScheduleSettings GetScheduleSettingsCopy()
        {
            return (_config.ScheduleSettings ?? TransmissionScheduleSettings.CreateDefault()).CloneAndClamp();
        }

        public void ApplyScheduleSettings(TransmissionScheduleSettings settings)
        {
            TransmissionScheduleSettings safe = (settings ?? TransmissionScheduleSettings.CreateDefault()).CloneAndClamp();
            _config.ScheduleSettings = safe;
            ApplyScheduleToActiveProfile();
            LastEventMessage = "Transmission schedule updated";
        }

        private void ApplyScheduleToActiveProfile()
        {
            TransmissionScheduleSettings s = (_config.ScheduleSettings ?? TransmissionScheduleSettings.CreateDefault()).CloneAndClamp();
            _profile.DriveMode.UpshiftLightThrottleNorm = s.DriveUpshiftLightNorm;
            _profile.DriveMode.UpshiftMediumThrottleNorm = (s.DriveUpshiftLightNorm + s.DriveUpshiftHeavyNorm) * 0.5f;
            _profile.DriveMode.UpshiftHeavyThrottleNorm = s.DriveUpshiftHeavyNorm;
            _profile.DriveMode.DownshiftCoastNorm = Math.Max(0.05f, s.DriveDownshiftCoastNorm - s.DriveDownshiftHysteresisNorm);
            _profile.DriveMode.DownshiftBrakingNorm = Math.Max(0.08f, s.DriveDownshiftBrakingNorm - s.DriveDownshiftHysteresisNorm);
            _profile.DriveMode.MinShiftCooldownMs = s.DriveCooldownMs;

            _profile.SportMode.UpshiftLightThrottleNorm = s.SportUpshiftLightNorm;
            _profile.SportMode.UpshiftMediumThrottleNorm = (s.SportUpshiftLightNorm + s.SportUpshiftHeavyNorm) * 0.5f;
            _profile.SportMode.UpshiftHeavyThrottleNorm = s.SportUpshiftHeavyNorm;
            _profile.SportMode.DownshiftCoastNorm = Math.Max(0.08f, s.SportDownshiftCoastNorm - s.SportDownshiftHysteresisNorm);
            _profile.SportMode.DownshiftBrakingNorm = Math.Max(0.10f, s.SportDownshiftBrakingNorm - s.SportDownshiftHysteresisNorm);
            _profile.SportMode.MinShiftCooldownMs = s.SportCooldownMs;
        }

        public void SetMode(DrivingMode mode)
        {
            if (Mode == mode) return;
            Mode = mode;
            _manualOverrideUntilMs = 0;
            LastEventMessage = "Mode switched to " + mode;
        }

        public void Arm()
        {
            _consecutiveMissedShifts = 0;
            _inFlightRequest = null;
            IsArmed = true;
            LastEventMessage = "Controller ARMED (" + (_config.DryRunMode ? "DRY-RUN" : "LIVE") + ")";
        }

        public void Disarm(string reason)
        {
            string cleanReason = string.IsNullOrEmpty(reason) ? "DISARMED by user" : reason;
            IsArmed = false;
            _inFlightRequest = null;
            _manualOverrideUntilMs = 0;
            _kickdownRetentionUntilMs = 0;
            State = TcuState.DisarmedTelemetryOnly;
            LastDisarmReason = cleanReason;
            LastEventMessage = "DISARMED: " + cleanReason;
        }

        public void ResetFault()
        {
            _consecutiveMissedShifts = 0;
            _inFlightRequest = null;
            if (State == TcuState.Faulted)
                State = IsArmed ? TcuState.SafeStandby : TcuState.DisarmedTelemetryOnly;
            LastDisarmReason = "Fault cleared (Disarmed)";
            LastEventMessage = "Fault reset";
        }

        /// <summary>
        /// Reports the execution backend outcome for the most recently issued shift command.
        /// Guarantees that shifts blocked before execution or failing OS dispatch are NEVER counted as missed shifts.
        /// </summary>
        public void OnShiftDispatchOutcome(ShiftOutcome outcome, long nowMs)
        {
            if (_inFlightRequest == null) return;

            if (outcome == ShiftOutcome.Dispatched || outcome == ShiftOutcome.DryRunLogged)
            {
                _inFlightRequest.WasDispatched = true;
                _inFlightRequest.DispatchedAtMs = nowMs;
                LastOutcome = outcome;
                return;
            }

            if (outcome == ShiftOutcome.BlockedByInterlock || outcome == ShiftOutcome.None)
            {
                _inFlightRequest = null;
                LastOutcome = ShiftOutcome.BlockedByInterlock;
                LastEventMessage = "Shift blocked before execution — not counted as missed";
                if (IsArmed && State == TcuState.ShiftInFlight)
                    State = TcuState.SafeStandby;
                return;
            }

            if (outcome == ShiftOutcome.ExecutionError)
            {
                _inFlightRequest = null;
                LastOutcome = ShiftOutcome.ExecutionError;
                Disarm("Input execution integrity failure (SendInput failed)");
            }
        }

        public bool TryGetLearnedGearFactor(int gear, out float k)
        {
            return _learnedGearK.TryGetValue(gear, out k);
        }

        public TcuTickResult Tick(TelemetrySnapshot tel, InputSnapshot input, bool isTargetForeground, long nowMs)
        {
            if (tel == null) throw new ArgumentNullException("tel");
            if (input == null) throw new ArgumentNullException("input");

            // 1. Auto-adapt vehicle profile on vehicle change
            UpdateVehicleProfileIfChanged(tel);

            // 2. Update idle RPM estimator & online gear-ratio learner (read-only safe even when disarmed)
            UpdateIdleRpmEstimate(tel, input);
            UpdateOnlineGearRatioLearning(tel, nowMs);

            // 2.5. Priority LB+RB ARM Gesture Processing (Never disarms on single LB/RB!)
            bool armGestureConsumed = ProcessArmGesture(input, nowMs);
            if (armGestureConsumed)
            {
                // Gesture active or consumed — never emit a shift command on this tick
                if (!IsArmed && State != TcuState.Faulted) State = TcuState.DisarmedTelemetryOnly;
                return BuildResult(null, IsArmed ? null : (State == TcuState.Faulted ? LastDisarmReason : "Disarmed (Telemetry-Only)"), nowMs, disarmedThisTick: false);
            }

            // 3. Disarmed / Faulted check — single paddles while disarmed never arm or shift
            _activeWarningMessage = null;
            _suspendedReason = null;
            if (!IsArmed)
            {
                if (State != TcuState.Faulted)
                    State = TcuState.DisarmedTelemetryOnly;
                return BuildResult(null, State == TcuState.Faulted ? LastDisarmReason : "Disarmed (Telemetry-Only)", nowMs, disarmedThisTick: false);
            }

            // 4. Mandatory Safety Interlocks — ALWAYS fail-closed DISARM (cannot be disabled)
            string mandatoryInterlock = EvaluateMandatoryInterlocks(tel, input, nowMs);
            if (mandatoryInterlock != null)
            {
                Disarm(mandatoryInterlock);
                return BuildResult(null, mandatoryInterlock, nowMs, disarmedThisTick: true);
            }

            // 4.1. Mandatory Foreground Ownership Guard — live input ALWAYS blocked when ETS2 is unfocused
            SafetyPolicySettings policy = _config.SafetyPolicy ?? SafetyPolicySettings.CreateDefault();
            if (!_config.DryRunMode && !isTargetForeground)
            {
                _inFlightRequest = null; // Never send queued/stale shifts after focus returns
                if (policy.FocusLostAction == SafetyPolicyAction.Suspended)
                {
                    State = TcuState.Suspended;
                    _suspendedReason = "ETS2 is not foreground window (live input suspended)";
                    return BuildResult(null, _suspendedReason, nowMs, disarmedThisTick: false);
                }
                Disarm("ETS2 is not foreground window");
                return BuildResult(null, "ETS2 is not foreground window", nowMs, disarmedThisTick: true);
            }

            // 4.2. Configurable Non-Critical Policies (Game Paused & Engine Off)
            bool suspendAutoOnly = false;
            if (tel.GamePaused)
            {
                if (policy.GamePausedAction == SafetyPolicyAction.Disarmed)
                {
                    Disarm("Game paused");
                    return BuildResult(null, "Game paused", nowMs, disarmedThisTick: true);
                }
                if (policy.GamePausedAction == SafetyPolicyAction.Suspended)
                {
                    _inFlightRequest = null;
                    State = TcuState.Suspended;
                    _suspendedReason = "Game paused (controller suspended)";
                    return BuildResult(null, _suspendedReason, nowMs, disarmedThisTick: false);
                }
                _activeWarningMessage = "Warning: Game paused (auto shifting paused)";
                suspendAutoOnly = true;
            }

            if (!tel.EngineEnabled)
            {
                if (policy.EngineOffAction == SafetyPolicyAction.Disarmed)
                {
                    Disarm("Engine off");
                    return BuildResult(null, "Engine off", nowMs, disarmedThisTick: true);
                }
                if (policy.EngineOffAction == SafetyPolicyAction.Suspended)
                {
                    _inFlightRequest = null;
                    State = TcuState.Suspended;
                    _suspendedReason = "Engine off (controller suspended)";
                    return BuildResult(null, _suspendedReason, nowMs, disarmedThisTick: false);
                }
                _activeWarningMessage = "Warning: Engine off (auto shifting paused)";
                suspendAutoOnly = true;
            }

            // 5. Check in-flight shift verification against live ETS2 telemetry
            if (_inFlightRequest != null)
            {
                bool verified = (_inFlightRequest.Direction == ShiftDirection.Up && (tel.EngineGear > _inFlightRequest.FromGear || tel.DisplayedGear > _inFlightRequest.FromGear))
                             || (_inFlightRequest.Direction == ShiftDirection.Down && (tel.EngineGear < _inFlightRequest.FromGear || tel.DisplayedGear < _inFlightRequest.FromGear));

                // If ETS2 unexpectedly reports true Neutral/Reverse (both engine and displayed gear <= 0) during a forward-to-forward shift,
                // cancel stale forward request and enter NeutralHold/ReverseHold safely WITHOUT disarming or counting a missed shift.
                if (!verified && _inFlightRequest.FromGear > 0 && _inFlightRequest.TargetGear > 0 && tel.EngineGear <= 0 && tel.DisplayedGear <= 0)
                {
                    _inFlightRequest = null;
                    LastEventMessage = "Unexpected " + FormatGear(tel.EngineGear) + " during forward shift — entered safe hold (armed)";
                }
                else if (verified)
                {
                    int confirmedGear = (tel.EngineGear != _inFlightRequest.FromGear) ? tel.EngineGear : tel.DisplayedGear;
                    _lastShiftCompletedMs = nowMs;
                    _lastShiftDirection = _inFlightRequest.Direction;
                    _consecutiveMissedShifts = 0;
                    LastOutcome = ShiftOutcome.Verified;
                    LastEventMessage = string.Format("Verified {0}: {1} -> {2}",
                        _inFlightRequest.Direction, FormatGear(_inFlightRequest.FromGear), FormatGear(confirmedGear));
                    _inFlightRequest = null;
                }
                else
                {
                    long clockStartMs = (_inFlightRequest.DispatchedAtMs > 0) ? _inFlightRequest.DispatchedAtMs : _inFlightRequest.RequestedAtMs;
                    if (nowMs - clockStartMs >= _config.ShiftVerifyTimeoutMs)
                    {
                        if (_config.DryRunMode)
                        {
                            _lastShiftCompletedMs = nowMs;
                            _lastShiftDirection = _inFlightRequest.Direction;
                            LastOutcome = ShiftOutcome.DryRunLogged;
                            LastEventMessage = string.Format("Dry-Run {0} {1} -> {2} (no live input sent)",
                                _inFlightRequest.Direction, FormatGear(_inFlightRequest.FromGear), FormatGear(_inFlightRequest.TargetGear));
                            _inFlightRequest = null;
                        }
                        else
                        {
                            _consecutiveMissedShifts++;
                            _lastShiftCompletedMs = nowMs;
                            LastOutcome = ShiftOutcome.MissedTimeout;
                            LastEventMessage = string.Format("MISSED SHIFT ({0}/{1}): {2} from {3} timed out ({4} ms)",
                                _consecutiveMissedShifts, _config.MaxConsecutiveMissedShifts,
                                _inFlightRequest.Direction, FormatGear(_inFlightRequest.FromGear), nowMs - clockStartMs);
                            _inFlightRequest = null;

                            if (_consecutiveMissedShifts >= _config.MaxConsecutiveMissedShifts)
                            {
                                State = TcuState.Faulted;
                                IsArmed = false;
                                LastDisarmReason = "Faulted: consecutive missed shifts exceeded limit (" + _consecutiveMissedShifts + "/" + _config.MaxConsecutiveMissedShifts + ")";
                                return BuildResult(null, LastDisarmReason, nowMs, disarmedThisTick: true);
                            }
                            return BuildResult(null, null, nowMs, disarmedThisTick: false);
                        }
                    }
                    else
                    {
                        State = TcuState.ShiftInFlight;
                        return BuildResult(null, null, nowMs, disarmedThisTick: false);
                    }
                }
            }

            // 6. ETS2 Native Reverse (R) — suspends forward auto scheduling (or disarms if configured), accepts paddle
            if (tel.EngineGear < 0)
            {
                if (policy.NeutralReverseAutoAction == SafetyPolicyAction.Disarmed)
                {
                    Disarm("Reverse gear (configured to disarm)");
                    return BuildResult(null, "Reverse gear (configured to disarm)", nowMs, disarmedThisTick: true);
                }
                State = TcuState.ReverseHold;
                ShiftRequest revCmd = EvaluatePaddleRequest(tel, input, nowMs);
                return BuildResult(revCmd, null, nowMs, disarmedThisTick: false);
            }

            // 7. ETS2 Native Neutral (N) — suspends auto scheduling (or disarms if configured), accepts paddle
            if (tel.EngineGear == 0)
            {
                if (policy.NeutralReverseAutoAction == SafetyPolicyAction.Disarmed)
                {
                    Disarm("Neutral gear (configured to disarm)");
                    return BuildResult(null, "Neutral gear (configured to disarm)", nowMs, disarmedThisTick: true);
                }
                State = TcuState.NeutralHold;
                ShiftRequest neutCmd = EvaluatePaddleRequest(tel, input, nowMs);
                return BuildResult(neutCmd, null, nowMs, disarmedThisTick: false);
            }

            // 7. Track throttle-lift retention in S/D mode
            ModeCalibration activeCal = (Mode == DrivingMode.S) ? _profile.SportMode : _profile.DriveMode;
            if (_prevThrottle > 0.70f && input.ThrottleNormalized < 0.15f)
            {
                _throttleLiftRetentionUntilMs = nowMs + activeCal.GearRetentionMs;
            }
            _prevThrottle = input.ThrottleNormalized;

            // 8. Manual Mode (M) — independent of automatic scheduling policies
            if (Mode == DrivingMode.M)
            {
                State = TcuState.ManualMode;
                ShiftRequest manualCmd = EvaluatePaddleRequest(tel, input, nowMs);
                if (manualCmd != null) return BuildResult(manualCmd, null, nowMs);

                // Safety-critical protections in M mode
                ShiftRequest protCmd = EvaluateEngineProtection(tel, input, nowMs, allowAutoUpshift: false);
                return BuildResult(protCmd, null, nowMs);
            }

            // 9. Paddle Override while in D or S mode
            ShiftRequest paddleInAuto = EvaluatePaddleRequest(tel, input, nowMs);
            if (paddleInAuto != null)
            {
                _manualOverrideUntilMs = nowMs + _config.ManualOverrideTimeoutMs;
                State = TcuState.ManualOverride;
                return BuildResult(paddleInAuto, null, nowMs);
            }

            if (suspendAutoOnly)
            {
                State = TcuState.SafeStandby;
                return BuildResult(null, _activeWarningMessage, nowMs, disarmedThisTick: false);
            }

            if (nowMs < _manualOverrideUntilMs)
            {
                // Pause override countdown while driver is accelerating or braking strongly
                if (input.ThrottleNormalized > 0.75f || input.BrakeNormalized > 0.30f)
                    _manualOverrideUntilMs = Math.Max(_manualOverrideUntilMs, nowMs + 1500);

                State = TcuState.ManualOverride;
                ShiftRequest protCmd = EvaluateEngineProtection(tel, input, nowMs, allowAutoUpshift: true);
                return BuildResult(protCmd, null, nowMs);
            }

            // 10. Automatic Drive (D / S) + Kickdown
            ShiftRequest autoProt = EvaluateEngineProtection(tel, input, nowMs, allowAutoUpshift: true);
            if (autoProt != null)
                return BuildResult(autoProt, null, nowMs);

            ShiftRequest kdCmd = EvaluateKickdown(tel, input, activeCal, nowMs);
            if (kdCmd != null)
            {
                State = TcuState.KickdownActive;
                return BuildResult(kdCmd, null, nowMs);
            }

            State = (nowMs < _kickdownRetentionUntilMs) ? TcuState.KickdownActive : TcuState.AutoDrive;
            ShiftRequest autoCmd = EvaluateAutomaticShift(tel, input, activeCal, nowMs);
            return BuildResult(autoCmd, null, nowMs);
        }

        private string EvaluateMandatoryInterlocks(TelemetrySnapshot tel, InputSnapshot input, long nowMs)
        {
            if (!tel.IsConnected) return "Telemetry disconnected";
            if (!tel.GamePaused && tel.FreshnessAgeMs(nowMs) > _config.TelemetryStaleTimeoutMs)
                return "Telemetry stale (" + tel.FreshnessAgeMs(nowMs) + " ms)";
            if (!string.Equals(tel.ShifterType, "manual", StringComparison.OrdinalIgnoreCase))
                return "Incompatible shifter_type='" + tel.ShifterType + "' (Sequential 'manual' required)";
            if (!tel.IsValidVehicleData()) return "Invalid vehicle telemetry";
            if (!input.IsConnected) return "Wheel controller disconnected";
            return null;
        }

        private ShiftRequest EvaluatePaddleRequest(TelemetrySnapshot tel, InputSnapshot input, long nowMs)
        {
            if (input.LeftPaddlePressedEdge && input.RightPaddlePressedEdge)
                return null; // Ambiguous simultaneous press

            if (nowMs - _lastShiftCompletedMs < _config.MinShiftCommandIntervalMs)
                return null;

            if (input.RightPaddlePressedEdge)
            {
                if (tel.EngineGear >= tel.ForwardGearCount)
                {
                    LastOutcome = ShiftOutcome.RejectedInvalidGear;
                    LastEventMessage = "Upshift rejected: already in top gear G" + tel.EngineGear;
                    return null;
                }
                return IssueRequest(ShiftDirection.Up, tel.EngineGear, tel.EngineGear + 1, "Paddle RB upshift", nowMs);
            }

            if (input.LeftPaddlePressedEdge)
            {
                if (tel.EngineGear <= -tel.ReverseGearCount)
                {
                    LastOutcome = ShiftOutcome.RejectedInvalidGear;
                    LastEventMessage = "Downshift rejected: already in lowest gear G" + tel.EngineGear;
                    return null;
                }
                // Protect against shifting into Neutral/Reverse while moving forward fast
                if (tel.EngineGear <= 1 && tel.SpeedMps > 2.5f)
                {
                    LastOutcome = ShiftOutcome.RejectedInvalidGear;
                    LastEventMessage = "Downshift to N/R blocked while moving (" + tel.SpeedKmh.ToString("F0") + " km/h)";
                    return null;
                }
                // Over-rev protection for forward downshifts
                if (tel.EngineGear > 1 && WouldOverRev(tel, tel.EngineGear - 1, _profile.OverRevRejectFraction))
                {
                    LastOutcome = ShiftOutcome.RejectedOverRev;
                    LastEventMessage = "Paddle downshift G" + tel.EngineGear + "->G" + (tel.EngineGear - 1) + " blocked (Over-Rev)";
                    return null;
                }
                return IssueRequest(ShiftDirection.Down, tel.EngineGear, tel.EngineGear - 1, "Paddle LB downshift", nowMs);
            }

            return null;
        }

        private ShiftRequest EvaluateEngineProtection(TelemetrySnapshot tel, InputSnapshot input, long nowMs, bool allowAutoUpshift)
        {
            if (nowMs - _lastShiftCompletedMs < _config.MinShiftCommandIntervalMs)
                return null;

            // Redline guard
            if (allowAutoUpshift && tel.EngineGear < tel.ForwardGearCount
                && tel.EngineRpm >= tel.RpmLimit * _profile.RedlineGuardFraction)
            {
                return IssueRequest(ShiftDirection.Up, tel.EngineGear, tel.EngineGear + 1, "Redline protection upshift", nowMs);
            }

            // Anti-stall guard
            bool antiStallAllowed = (Mode != DrivingMode.M) || _config.ManualModeAntiStallEnabled;
            if (antiStallAllowed && tel.EngineGear > 1
                && tel.EngineRpm > 100f
                && tel.EngineRpm < (EstimatedIdleRpm + _profile.AntiStallMarginRpm)
                && input.ThrottleNormalized < 0.25f)
            {
                return IssueRequest(ShiftDirection.Down, tel.EngineGear, tel.EngineGear - 1, "Anti-stall protection downshift", nowMs);
            }

            return null;
        }

        private ShiftRequest EvaluateKickdown(TelemetrySnapshot tel, InputSnapshot input, ModeCalibration cal, long nowMs)
        {
            if (!_config.KickdownEnabled) return null;
            if (tel.EngineGear <= 1 || tel.SpeedMps < 2.0f) return null;
            if (nowMs - _lastKickdownMs < cal.KickdownCooldownMs) return null;
            if (nowMs - _lastShiftCompletedMs < cal.MinShiftCooldownMs) return null;

            bool deepThrottle = input.ThrottleNormalized >= cal.KickdownThrottleThreshold;
            float rapidMinThrottle = (Mode == DrivingMode.S) ? 0.65f : 0.75f;
            bool rapidStab = input.ThrottleNormalized >= rapidMinThrottle
                          && input.ThrottleRatePerSec >= cal.KickdownRapidRatePerSec;

            if (!deepThrottle && !rapidStab) return null;

            int candidateGear = tel.EngineGear - 1;
            if (WouldOverRev(tel, candidateGear, cal.KickdownMaxLandingNorm))
                return null;

            // Also ensure we are not already near the top of the current gear's RPM band
            float rpmNorm = ComputeNormalizedRpm(tel);
            if (rpmNorm > 0.78f) return null;

            _lastKickdownMs = nowMs;
            _kickdownRetentionUntilMs = nowMs + cal.GearRetentionMs;
            return IssueRequest(ShiftDirection.Down, tel.EngineGear, candidateGear,
                string.Format("Kickdown ({0}, RT={1:F0}%, dRT={2:F1}/s)",
                    Mode, input.ThrottleNormalized * 100f, input.ThrottleRatePerSec),
                nowMs);
        }

        private ShiftRequest EvaluateAutomaticShift(TelemetrySnapshot tel, InputSnapshot input, ModeCalibration cal, long nowMs)
        {
            SafetyPolicySettings policy = _config.SafetyPolicy ?? SafetyPolicySettings.CreateDefault();
            int effectiveCooldownMs = (policy.AutoGearCooldownMs > 0) ? policy.AutoGearCooldownMs : cal.MinShiftCooldownMs;
            long elapsed = nowMs - _lastShiftCompletedMs;
            if (elapsed < effectiveCooldownMs) return null;

            float rpmNorm = ComputeNormalizedRpm(tel);
            float throttle = input.ThrottleNormalized;
            float brake = input.BrakeNormalized;
            float minSpeedMps = Math.Max(0f, policy.MinAutoShiftSpeedKmh / 3.6f);

            // Interpolate upshift threshold from throttle demand
            float upThreshold = InterpolateUpshiftNorm(cal, throttle);

            // Slight load compensation when carrying heavy cargo
            if (tel.CargoMassKg > 15000f)
                upThreshold = Math.Min(0.92f, upThreshold + 0.04f);

            // Upshift evaluation
            bool upshiftLocked = (_lastShiftDirection == ShiftDirection.Down && elapsed < cal.OppositeDirectionLockoutMs);
            bool retained = (nowMs < _throttleLiftRetentionUntilMs) || (nowMs < _kickdownRetentionUntilMs && throttle >= 0.65f);
            bool hasPositiveDemandOrHighRpm = (throttle >= 0.05f) || (rpmNorm >= 0.82f);

            if (policy.AllowAutoUpshift
                && !upshiftLocked && !retained
                && hasPositiveDemandOrHighRpm
                && tel.EngineGear < tel.ForwardGearCount
                && tel.SpeedMps >= minSpeedMps
                && rpmNorm >= upThreshold
                && (rpmNorm >= (upThreshold + 0.12f) || WouldUpshiftLandSafelyAboveDownshift(tel, tel.EngineGear + 1, cal)))
            {
                return IssueRequest(ShiftDirection.Up, tel.EngineGear, tel.EngineGear + 1,
                    string.Format("{0} upshift (RPM={1:F0}, norm={2:F2}>={3:F2})", Mode, tel.EngineRpm, rpmNorm, upThreshold),
                    nowMs);
            }

            // Downshift evaluation
            bool downshiftLocked = (_lastShiftDirection == ShiftDirection.Up && elapsed < cal.OppositeDirectionLockoutMs);
            bool brakingDemand = (brake > 0.20f) || tel.MotorBrake || (tel.RetarderLevel > 0);
            float downThreshold = brakingDemand ? cal.DownshiftBrakingNorm : cal.DownshiftCoastNorm;

            if (policy.AllowAutoDownshift
                && !downshiftLocked
                && tel.EngineGear > 1
                && rpmNorm <= downThreshold
                && !WouldOverRev(tel, tel.EngineGear - 1, 0.88f))
            {
                return IssueRequest(ShiftDirection.Down, tel.EngineGear, tel.EngineGear - 1,
                    string.Format("{0} downshift (RPM={1:F0}, norm={2:F2}<={3:F2}{4})",
                        Mode, tel.EngineRpm, rpmNorm, downThreshold, brakingDemand ? ", braking" : ""),
                    nowMs);
            }

            return null;
        }

        /// <summary>
        /// Anti-hunting guard: predicts the landing RPM in targetGear (G+1) using learned gear ratios
        /// (or conservative fallback) and prevents upshifting if the next gear would immediately drop
        /// into or near the coast-downshift zone (causing 1-2, 2-3, 3-4, 4-5 hunting at low throttle).
        /// </summary>
        private bool WouldUpshiftLandSafelyAboveDownshift(TelemetrySnapshot tel, int targetGear, ModeCalibration cal)
        {
            float span = Math.Max(400f, tel.RpmLimit - EstimatedIdleRpm);
            float predictedNextRpm;
            float kCurr, kNext;
            if (_learnedGearK.TryGetValue(tel.EngineGear, out kCurr)
                && _learnedGearK.TryGetValue(targetGear, out kNext)
                && kCurr > 1f && kNext > 1f && kNext < kCurr)
            {
                predictedNextRpm = tel.EngineRpm * (kNext / kCurr);
            }
            else
            {
                // Conservative ratio step when gear ratios are not yet learned (~1.48x step per gear)
                predictedNextRpm = tel.EngineRpm / 1.48f;
            }

            float predictedNextNorm = (predictedNextRpm - EstimatedIdleRpm) / span;
            float minSafeLandingNorm = cal.DownshiftCoastNorm + 0.04f;
            float minSafeLandingRpm = EstimatedIdleRpm + 140f;
            return predictedNextNorm >= minSafeLandingNorm && predictedNextRpm >= minSafeLandingRpm;
        }

        private float ComputeNormalizedRpm(TelemetrySnapshot tel)
        {
            float span = Math.Max(400f, tel.RpmLimit - EstimatedIdleRpm);
            float val = (tel.EngineRpm - EstimatedIdleRpm) / span;
            if (val < 0f) return 0f;
            if (val > 1.2f) return 1.2f;
            return val;
        }

        private static float InterpolateUpshiftNorm(ModeCalibration cal, float throttle)
        {
            if (throttle <= 0.20f) return cal.UpshiftLightThrottleNorm;
            if (throttle <= 0.55f)
            {
                float t = (throttle - 0.20f) / 0.35f;
                return cal.UpshiftLightThrottleNorm + t * (cal.UpshiftMediumThrottleNorm - cal.UpshiftLightThrottleNorm);
            }
            if (throttle <= 0.85f)
            {
                float t = (throttle - 0.55f) / 0.30f;
                return cal.UpshiftMediumThrottleNorm + t * (cal.UpshiftHeavyThrottleNorm - cal.UpshiftMediumThrottleNorm);
            }
            return cal.UpshiftHeavyThrottleNorm;
        }

        private bool WouldOverRev(TelemetrySnapshot tel, int targetGear, float maxRpmFraction)
        {
            float maxSafeRpm = tel.RpmLimit * maxRpmFraction;
            float kCurr, kTarget;
            if (_learnedGearK.TryGetValue(tel.EngineGear, out kCurr)
                && _learnedGearK.TryGetValue(targetGear, out kTarget)
                && kCurr > 1f && kTarget > kCurr)
            {
                float predictedRpm = tel.EngineRpm * (kTarget / kCurr);
                return predictedRpm >= maxSafeRpm;
            }
            // Conservative fallback when gear ratios are not yet learned: assume ~1.38x step per gear
            float fallbackPredicted = tel.EngineRpm * 1.38f;
            return fallbackPredicted >= maxSafeRpm;
        }

        private ShiftRequest IssueRequest(ShiftDirection dir, int fromGear, int targetGear, string reason, long nowMs)
        {
            ShiftRequest req = new ShiftRequest
            {
                Direction = dir,
                FromGear = fromGear,
                TargetGear = targetGear,
                Reason = reason,
                RequestedAtMs = nowMs
            };
            _inFlightRequest = req;
            State = TcuState.ShiftInFlight;
            LastEventMessage = string.Format("Command {0}: G{1}->G{2} ({3})", dir, fromGear, targetGear, reason);
            return req;
        }

        private void UpdateVehicleProfileIfChanged(TelemetrySnapshot tel)
        {
            if (!tel.IsConnected || tel.RpmLimit <= 500f || tel.ForwardGearCount < 2) return;
            string key = string.Format("{0}|{1}|{2:F0}|{3}",
                tel.TruckBrand, tel.TruckName, tel.RpmLimit, tel.ForwardGearCount);
            if (!string.Equals(key, _lastVehicleKey, StringComparison.Ordinal))
            {
                _lastVehicleKey = key;
                _profile = VehicleProfile.CreateForVehicle(tel.RpmLimit, tel.ForwardGearCount, tel.TruckName);
                ApplyScheduleToActiveProfile();
                EstimatedIdleRpm = _profile.DefaultIdleRpm;
                _learnedGearK.Clear();
                _inFlightRequest = null;
                _consecutiveMissedShifts = 0;
            }
        }

        private void UpdateIdleRpmEstimate(TelemetrySnapshot tel, InputSnapshot input)
        {
            if (tel.IsConnected && !tel.GamePaused && tel.EngineEnabled
                && tel.EngineGear == 0 && Math.Abs(tel.SpeedMps) < 0.2f
                && input.ThrottleNormalized < 0.02f
                && tel.EngineRpm > 300f && tel.EngineRpm < 1300f)
            {
                EstimatedIdleRpm = (0.95f * EstimatedIdleRpm) + (0.05f * tel.EngineRpm);
            }
        }

        private void UpdateOnlineGearRatioLearning(TelemetrySnapshot tel, long nowMs)
        {
            if (!tel.IsConnected || tel.GamePaused || !tel.EngineEnabled || tel.EngineGear <= 0 || tel.SpeedMps < 2.0f)
            {
                _stableGear = 0;
                return;
            }
            if (tel.EngineGear != _stableGear)
            {
                _stableGear = tel.EngineGear;
                _stableGearSinceMs = nowMs;
                return;
            }
            if (nowMs - _stableGearSinceMs >= 500)
            {
                float kSample = tel.EngineRpm / tel.SpeedMps;
                if (kSample > 5f && kSample < 2000f)
                {
                    float existing;
                    if (_learnedGearK.TryGetValue(tel.EngineGear, out existing))
                        _learnedGearK[tel.EngineGear] = (0.90f * existing) + (0.10f * kSample);
                    else
                        _learnedGearK[tel.EngineGear] = kSample;
                }
            }
        }

        /// <summary>
        /// Phase 4 LB+RB ARM gesture detector:
        /// - Both LB and RB rising within 200 ms + held continuously for 500 ms -> ARM and consume gesture.
        /// - Single LB or RB while armed is NOT intercepted here (handled as upshift/downshift without disarming).
        /// - Single LB or RB while disarmed never arms and never sends input.
        /// </summary>
        private bool ProcessArmGesture(InputSnapshot input, long nowMs)
        {
            bool lb = input.IsConnected && input.LeftPaddleHeld;
            bool rb = input.IsConnected && input.RightPaddleHeld;

            // Keep consuming until both paddles are fully released after a completed ARM gesture
            if (_armGestureConsumedUntilRelease)
            {
                _prevLbHeld = lb;
                _prevRbHeld = rb;
                if (!lb && !rb)
                {
                    _armGestureConsumedUntilRelease = false;
                    _lbRiseMs = -1;
                    _rbRiseMs = -1;
                    _armGestureHolding = false;
                }
                return true;
            }

            if (lb && !_prevLbHeld) _lbRiseMs = nowMs;
            if (!lb) _lbRiseMs = -1;
            if (rb && !_prevRbHeld) _rbRiseMs = nowMs;
            if (!rb) _rbRiseMs = -1;

            _prevLbHeld = lb;
            _prevRbHeld = rb;

            // Simultaneous LB + RB held
            if (lb && rb)
            {
                long deltaMs = Math.Abs(_lbRiseMs - _rbRiseMs);
                if (deltaMs <= _config.ArmGestureWindowMs)
                {
                    if (!_armGestureHolding)
                    {
                        _armGestureHolding = true;
                        _armBothHeldSinceMs = Math.Max(_lbRiseMs, _rbRiseMs);
                    }

                    if ((nowMs - _armBothHeldSinceMs) >= _config.ArmGestureHoldMs)
                    {
                        _armGestureHolding = false;
                        _armGestureConsumedUntilRelease = true;
                        if (!IsArmed)
                        {
                            Arm();
                            LastEventMessage = "ARMED via simultaneous LB+RB gesture (" + _config.ArmGestureHoldMs + "ms hold)";
                        }
                        else
                        {
                            LastEventMessage = "Simultaneous LB+RB gesture consumed (already armed)";
                        }
                    }
                    return true; // Consume gesture so it never generates a shift
                }

                // Staggered LB+RB outside 200ms window: do not arm, suppress ambiguous simultaneous shift
                _armGestureHolding = false;
                return true;
            }

            // One or neither paddle held: cancel any incomplete hold without disarming
            if (_armGestureHolding)
            {
                _armGestureHolding = false;
                _armGestureConsumedUntilRelease = true;
                return true;
            }

            return false;
        }

        private static string FormatGear(int gear)
        {
            if (gear == 0) return "N";
            if (gear < 0) return (gear == -1) ? "R" : ("R" + (-gear));
            return gear.ToString();
        }

        private TcuTickResult BuildResult(ShiftRequest cmd, string interlock, long nowMs, bool disarmedThisTick = false)
        {
            int holdElapsed = _armGestureHolding ? (int)Math.Max(0, nowMs - _armBothHeldSinceMs) : 0;
            string pending = (_inFlightRequest != null)
                ? string.Format("{0} -> {1} ({2})", FormatGear(_inFlightRequest.FromGear), FormatGear(_inFlightRequest.TargetGear), _inFlightRequest.Direction)
                : "None";

            return new TcuTickResult
            {
                State = State,
                Mode = Mode,
                IsArmed = IsArmed,
                SafetyInterlockReason = interlock,
                ShiftCommand = cmd,
                PendingTransition = pending,
                LastOutcome = LastOutcome,
                LastEventMessage = LastEventMessage,
                LastDisarmReason = LastDisarmReason,
                ArmGestureInProgress = _armGestureHolding,
                ArmGestureHoldElapsedMs = holdElapsed,
                ArmGestureHoldRequiredMs = _config.ArmGestureHoldMs,
                DisarmedThisTick = disarmedThisTick,
                EstimatedIdleRpm = EstimatedIdleRpm,
                KickdownActive = (State == TcuState.KickdownActive),
                ManualOverrideRemainingMs = (int)Math.Max(0, _manualOverrideUntilMs - nowMs),
                ConsecutiveMissedShifts = _consecutiveMissedShifts,
                MaxConsecutiveMissedShifts = _config.MaxConsecutiveMissedShifts,
                ActiveWarningMessage = _activeWarningMessage,
                SuspendedReason = _suspendedReason
            };
        }
    }
}
