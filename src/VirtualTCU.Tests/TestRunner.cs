using System;
using System.Collections.Generic;
using System.IO;
using VirtualTCU.Core;
using VirtualTCU.Execution;
using VirtualTCU.Input;
using VirtualTCU.Telemetry;

namespace VirtualTCU.Tests
{
    public static class TestRunner
    {
        private static int _passed;
        private static int _failed;
        private static readonly List<string> _failures = new List<string>();

        public static int RunAll()
        {
            _passed = 0;
            _failed = 0;
            _failures.Clear();

            Console.WriteLine("=== Virtual TCU Phase 4 Automated Test Suite (ZERO LIVE GAME INPUT) ===");
            Console.WriteLine();

            Run("Config.DefaultsUseLeftShiftAndLeftCtrl_NotF8", Test_ConfigDefaultsLeftShiftLeftCtrl);
            Run("Telemetry.ValidSnapshotParsesAllRequiredFields", Test_ValidTelemetryParsing);
            Run("Telemetry.MalformedJsonReturnsFalseSafely", Test_MalformedTelemetryParsing);
            Run("Input.RampageV900S_TriggersAndSimultaneousPedals", Test_InputPedalsAndSimultaneous);
            Run("Input.PaddleDebounceProducesSingleRisingEdge", Test_PaddleDebounceSingleEdge);

            // Phase 4 ARM/DISARM & Paddle Shifting
            Run("Paddle.DisarmedSingleLbOrRbNeverArmsOrShifts", Test_DisarmedSinglePaddleNeverArmsOrShifts);
            Run("Paddle.SimultaneousLbRbWithin200msAndHeld500msArmsAndConsumes", Test_ValidArmGestureAndSafeRelease);
            Run("Paddle.LbRbOutside200msWindowDoesNotArm", Test_StaggeredLbRbOutsideWindowDoesNotArm);
            Run("Paddle.LbRbReleasedBefore500msDoesNotArm", Test_ShortHoldDoesNotArm);
            Run("Paddle.ArmedLbDownshiftDoesNotDisarm", Test_ArmedLbDownshiftDoesNotDisarm);
            Run("Paddle.ArmedRbUpshiftDoesNotDisarm", Test_ArmedRbUpshiftDoesNotDisarm);
            Run("Paddle.ArmedManualModeOverRevRejectedWithoutDisarm", Test_ManualOverRevRejectedWithoutDisarm);

            // Phase 4 ETS2-Native N / R / Forward Transitions
            Run("Gear.NeutralToReverseDoesNotDisarmAndTracksPending", Test_NeutralToReversePreservesArmed);
            Run("Gear.NeutralToFirstDoesNotDisarmAndTracksPending", Test_NeutralToFirstPreservesArmed);
            Run("Gear.ReverseToNeutralDoesNotDisarm", Test_ReverseToNeutralPreservesArmed);
            Run("Gear.NeutralTo1To2PreservesArmedState", Test_NeutralTo1To2PreservesArmed);
            Run("Gear.ReversePreventsForwardAutomaticScheduling", Test_ReversePreventsForwardAuto);
            Run("Gear.NeutralSuspendsAutomaticScheduling", Test_NeutralSuspendsAuto);
            Run("Gear.UnexpectedNeutralOrReverseDoesNotDisarm", Test_UnexpectedNeutralOrReverseStaysArmed);

            // Genuine Safety-Triggered Disarms
            Run("Safety.StartsDisarmedTelemetryOnly", Test_StartsDisarmed);
            Run("Safety.StaleTelemetryDisarms", Test_StaleTelemetryDisarms);
            Run("Safety.PausedGameDisarms", Test_PausedGameDisarms);
            Run("Safety.EngineOffDisarms", Test_EngineOffDisarms);
            Run("Safety.IncompatibleShifterDisarms", Test_IncompatibleShifterDisarms);
            Run("Safety.ForegroundLostDisarmsInLiveMode", Test_ForegroundDisarms);
            Run("Safety.EmergencyDisarmHaltsControlAndRecordsReason", Test_EmergencyDisarm);

            // DCT-Inspired Shift Scheduling & Execution
            Run("TCU.DriveModeUpshiftAndHysteresis", Test_DriveModeUpshiftAndLockout);
            Run("TCU.SportModeHoldsHigherRpmThanDrive", Test_SportModeHigherShiftRpm);
            Run("TCU.KickdownTriggersAndPreventsDoubleRequestWhileInFlight", Test_KickdownSingleInFlight);
            Run("TCU.OnlineGearRatioLearningRefinesOverRevMath", Test_OnlineGearRatioLearning);
            Run("Execution.DryRunLogsCommandAndSendsZeroLiveInputs", Test_DryRunBackendZeroLiveInputs);
            Run("Execution.MissedShiftFaultsAndDisarmsAfterLimit", Test_MissedShiftFaultDisarms);

            // Phase 5 Live Execution, Foreground Guard & Non-Activating Overlay
            Run("Phase5.OverlayExStylesEnforceNoActivateTransparentToolWindow", Test_OverlayNonActivatingExStyles);
            Run("Phase5.ForegroundGuardDistinguishesEts2OverlayAndOtherApps", Test_ForegroundGuardDecisions);
            Run("Phase5.FocusLossBlocksLiveSendInput", Test_FocusLossBlocksLiveBackend);
            Run("Phase5.LiveBackendKeyDownAndGuaranteedKeyUp_LShiftAndLCtrl", Test_LiveBackendKeyUpGuarantee);
            Run("Phase5.LiveConfigStartsDisarmedManualAndDisarmsOnSingleTimeout", Test_LiveConfigSingleTimeoutDisarm);
            Run("OverlayDiag.CoalescedGatePreventsUnboundedUiQueue", Test_CoalescedUiGate);
            Run("OverlayDiag.DistinguishesOverlayStallTelemetryStopAndWindowLoss", Test_OverlayHealthDiagnostics);
            Run("OverlayDiag.RequiredStylesCheckDetectsMissingFlags", Test_OverlayRequiredStylesCheck);
            Run("HudPolicy.DisabledNeverShowsOverlayEvenWhenEts2Foreground", Test_HudPolicyDisabled);
            Run("HudPolicy.EnabledShowsOnEts2ForegroundAndHidesOnFocusLoss", Test_HudPolicyEnabledTransitions);
            Run("HudSettings.PersistsEnableInGameHudAcrossRestarts", Test_HudSettingsPersistence);
            Run("PerfDiag.ClassifierDistinguishesAllFourFreezeRootCauses", Test_FreezeDiagnosticsClassifier);
            Run("PerfDiag.CompiledParserSustainsFastParsing", Test_CompiledParserPerformance);

            // Universal Wheel Configuration & Release Safety
            Run("WheelConfig.RampageV900SDefaultIsValidAndVerified", Test_WheelConfigDefaultRampageV900S);
            Run("WheelConfig.ValidatorRejectsDuplicateAxesPaddlesAndBadDeadzones", Test_WheelConfigValidatorRejectsDuplicatesAndBadRanges);
            Run("WheelConfig.AxisInversionAndCalibrationMapCorrectly", Test_WheelConfigAxisInversionAndCalibration);
            Run("WheelConfig.InvalidProfileInvalidatesInputAndPreventsShifts", Test_WheelConfigInvalidProfileFailsClosed);
            Run("WheelConfig.DisconnectInvalidatesAndReconnectNeverAutoArms", Test_WheelConfigDisconnectAndReconnectSafety);
            Run("WheelConfig.SaveLoadImportExportRoundTripsCleanly", Test_WheelConfigSaveLoadRoundTrip);

            Console.WriteLine();
            Console.WriteLine(string.Format("SUMMARY: {0} PASSED, {1} FAILED (Total {2})", _passed, _failed, _passed + _failed));
            foreach (string f in _failures)
                Console.WriteLine("  FAIL: " + f);

            return _failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                _passed++;
                Console.WriteLine("  [PASS] " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                _failures.Add(name + " -> " + ex.Message);
                Console.WriteLine("  [FAIL] " + name + " -> " + ex.Message);
            }
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private static TelemetrySnapshot MakeReadyTelemetry(int gear, float rpm, float speedMps, long nowMs)
        {
            return new TelemetrySnapshot
            {
                IsConnected = true,
                ReceivedTimestampMs = nowMs,
                LastFreshChangeTimestampMs = nowMs - 20,
                Game = "ets2",
                TruckBrand = "Scania",
                TruckName = "Scania STD",
                ShifterType = "manual",
                RpmLimit = 2200f,
                ForwardGearCount = 6,
                ReverseGearCount = 1,
                EngineRpm = rpm,
                SpeedMps = speedMps,
                EngineGear = gear,
                DisplayedGear = gear,
                EngineEnabled = true,
                ElectricEnabled = true,
                GamePaused = false
            };
        }

        private static InputSnapshot MakeInput(float throttle, float brake, float throttleRate, bool lbHeld, bool rbHeld, bool lbEdge = false, bool rbEdge = false)
        {
            return new InputSnapshot
            {
                IsConnected = true,
                SlotIndex = 0,
                ThrottleNormalized = throttle,
                BrakeNormalized = brake,
                ThrottleRatePerSec = throttleRate,
                LeftPaddleHeld = lbHeld,
                RightPaddleHeld = rbHeld,
                LeftPaddlePressedEdge = lbEdge,
                RightPaddlePressedEdge = rbEdge
            };
        }

        private static void Test_ConfigDefaultsLeftShiftLeftCtrl()
        {
            TcuConfig cfg = TcuConfig.CreateSafeDefault();
            Assert(cfg.DryRunMode, "DryRunMode must default to true");
            Assert(cfg.ShiftUpScanCode == 0x2A && !cfg.ShiftUpExtended, "Shift Up must be Left Shift (0x2A, non-extended)");
            Assert(cfg.ShiftDownScanCode == 0x1D && !cfg.ShiftDownExtended, "Shift Down must be Left Ctrl (0x1D, non-extended)");
            Assert(cfg.ArmGestureWindowMs == 200 && cfg.ArmGestureHoldMs == 500, "ARM gesture timing must be 200ms/500ms");
        }

        private static void Test_ValidTelemetryParsing()
        {
            string sample = "{\"type\":\"snapshot\",\"game\":\"ets2\",\"truck_spec\":{\"brand\":\"Scania\",\"name\":\"Scania STD\",\"rpm_limit\":2200.0,\"forward_gear_count\":6,\"reverse_gear_count\":1,\"shifter_type\":\"manual\"},\"job\":{\"cargo_mass_kg\":5428.5},\"data\":{\"game_paused\":false,\"speed_mps\":6.49,\"engine_rpm\":1650.5,\"engine_gear\":3,\"displayed_gear\":3,\"engine_enabled\":true,\"electric_enabled\":true,\"motor_brake\":false,\"retarder_level\":0,\"cruise_control_mps\":0.0}}";
            TelemetrySnapshot s;
            Assert(HubTelemetryParser.TryParseSnapshot(sample, 1000, out s), "Expected valid parse");
            Assert(s.IsConnected && s.ShifterType == "manual" && s.ForwardGearCount == 6, "Core fields mismatch");
        }

        private static void Test_MalformedTelemetryParsing()
        {
            TelemetrySnapshot s;
            Assert(!HubTelemetryParser.TryParseSnapshot("", 1000, out s), "Empty must fail");
            Assert(!HubTelemetryParser.TryParseSnapshot("{broken", 1000, out s), "Broken must fail");
            Assert(!HubTelemetryParser.TryParseSnapshot("{\"foo\":1}", 1000, out s), "Incomplete must fail");
        }

        private static void Test_InputPedalsAndSimultaneous()
        {
            XInputWheelReader reader = new XInputWheelReader(TcuConfig.CreateSafeDefault());
            InputSnapshot snap = null;
            for (int i = 0; i < 10; i++)
                snap = reader.ProcessRaw(255, 255, false, false, i * 25);
            Assert(snap.IsConnected && snap.ThrottleNormalized > 0.95f && snap.BrakeNormalized > 0.95f, "Simultaneous RT+LT failed");
        }

        private static void Test_PaddleDebounceSingleEdge()
        {
            TcuConfig cfg = TcuConfig.CreateSafeDefault();
            cfg.PaddleDebounceMs = 20;
            XInputWheelReader reader = new XInputWheelReader(cfg);
            int rbEdges = 0;
            for (long t = 0; t <= 200; t += 10)
                if (reader.ProcessRaw(0, 0, false, true, t).RightPaddlePressedEdge) rbEdges++;
            Assert(rbEdges == 1, "Expected 1 debounced rising edge");
        }

        private static void Test_DisarmedSinglePaddleNeverArmsOrShifts()
        {
            TcuStateMachine tcu = new TcuStateMachine(TcuConfig.CreateSafeDefault());
            for (long t = 1000; t <= 1800; t += 50)
            {
                TcuTickResult r = tcu.Tick(MakeReadyTelemetry(2, 1200f, 10f, t), MakeInput(0.2f, 0f, 0f, true, false, lbEdge: t == 1000), true, t);
                Assert(!r.IsArmed && r.ShiftCommand == null, "Single LB while disarmed must never arm or shift");
            }
            tcu.Tick(MakeReadyTelemetry(2, 1200f, 10f, 1900), MakeInput(0.2f, 0f, 0f, false, false), true, 1900);
            for (long t = 2000; t <= 2800; t += 50)
            {
                TcuTickResult r = tcu.Tick(MakeReadyTelemetry(2, 1200f, 10f, t), MakeInput(0.2f, 0f, 0f, false, true, rbEdge: t == 2000), true, t);
                Assert(!r.IsArmed && r.ShiftCommand == null, "Single RB while disarmed must never arm or shift");
            }
        }

        private static void Test_ValidArmGestureAndSafeRelease()
        {
            TcuStateMachine tcu = new TcuStateMachine(TcuConfig.CreateSafeDefault());
            tcu.Tick(MakeReadyTelemetry(0, 600f, 0f, 1000), MakeInput(0f, 0f, 0f, true, false, lbEdge: true), true, 1000);
            TcuTickResult r1 = tcu.Tick(MakeReadyTelemetry(0, 600f, 0f, 1150), MakeInput(0f, 0f, 0f, true, true, rbEdge: true), true, 1150);
            Assert(!r1.IsArmed && r1.ArmGestureInProgress && r1.ShiftCommand == null, "Hold should start at t=1150");

            TcuTickResult r2 = tcu.Tick(MakeReadyTelemetry(0, 600f, 0f, 1650), MakeInput(0f, 0f, 0f, true, true), true, 1650);
            Assert(r2.IsArmed && r2.ShiftCommand == null, "Must ARM at 500ms hold with zero shift");

            // Staggered release must remain armed and emit zero shift
            TcuTickResult r3 = tcu.Tick(MakeReadyTelemetry(0, 600f, 0f, 1700), MakeInput(0f, 0f, 0f, false, true), true, 1700);
            Assert(r3.IsArmed && r3.ShiftCommand == null, "Staggered release after ARM must remain armed");
        }

        private static void Test_StaggeredLbRbOutsideWindowDoesNotArm()
        {
            TcuStateMachine tcu = new TcuStateMachine(TcuConfig.CreateSafeDefault());
            tcu.Tick(MakeReadyTelemetry(0, 600f, 0f, 1000), MakeInput(0f, 0f, 0f, true, false), true, 1000);
            for (long t = 1250; t <= 1900; t += 50)
            {
                TcuTickResult r = tcu.Tick(MakeReadyTelemetry(0, 600f, 0f, t), MakeInput(0f, 0f, 0f, true, true), true, t);
                Assert(!r.IsArmed, "Staggered >200ms must never arm");
            }
        }

        private static void Test_ShortHoldDoesNotArm()
        {
            TcuStateMachine tcu = new TcuStateMachine(TcuConfig.CreateSafeDefault());
            tcu.Tick(MakeReadyTelemetry(0, 600f, 0f, 1000), MakeInput(0f, 0f, 0f, true, true), true, 1000);
            TcuTickResult r = tcu.Tick(MakeReadyTelemetry(0, 600f, 0f, 1450), MakeInput(0f, 0f, 0f, false, false), true, 1450);
            Assert(!r.IsArmed, "Hold <500ms must not arm");
        }

        private static void Test_ArmedLbDownshiftDoesNotDisarm()
        {
            TcuStateMachine tcu = new TcuStateMachine(TcuConfig.CreateSafeDefault());
            tcu.SetMode(DrivingMode.M);
            tcu.Arm();

            TcuTickResult r = tcu.Tick(MakeReadyTelemetry(3, 1200f, 10f, 2000), MakeInput(0.2f, 0f, 0f, true, false, lbEdge: true), true, 2000);
            Assert(r.IsArmed && !r.DisarmedThisTick, "LB downshift must NOT disarm");
            Assert(r.ShiftCommand != null && r.ShiftCommand.Direction == ShiftDirection.Down && r.ShiftCommand.TargetGear == 2, "LB must request downshift");
        }

        private static void Test_ArmedRbUpshiftDoesNotDisarm()
        {
            TcuStateMachine tcu = new TcuStateMachine(TcuConfig.CreateSafeDefault());
            tcu.SetMode(DrivingMode.M);
            tcu.Arm();

            TcuTickResult r = tcu.Tick(MakeReadyTelemetry(2, 1600f, 10f, 2000), MakeInput(0.4f, 0f, 0f, false, true, rbEdge: true), true, 2000);
            Assert(r.IsArmed && !r.DisarmedThisTick, "RB upshift must NOT disarm");
            Assert(r.ShiftCommand != null && r.ShiftCommand.Direction == ShiftDirection.Up && r.ShiftCommand.TargetGear == 3, "RB must request upshift");
        }

        private static void Test_ManualOverRevRejectedWithoutDisarm()
        {
            TcuStateMachine tcu = new TcuStateMachine(TcuConfig.CreateSafeDefault());
            tcu.SetMode(DrivingMode.M);
            tcu.Arm();

            TcuTickResult r = tcu.Tick(MakeReadyTelemetry(3, 1850f, 16f, 2000), MakeInput(0.2f, 0f, 0f, true, false, lbEdge: true), true, 2000);
            Assert(r.IsArmed && r.ShiftCommand == null && r.LastOutcome == ShiftOutcome.RejectedOverRev, "Unsafe downshift rejected while staying armed");
        }

        private static void Test_NeutralToReversePreservesArmed()
        {
            TcuStateMachine tcu = new TcuStateMachine(TcuConfig.CreateSafeDefault());
            tcu.SetMode(DrivingMode.D);
            tcu.Arm();

            // In N, press LB to request N -> R
            TcuTickResult r1 = tcu.Tick(MakeReadyTelemetry(0, 600f, 0f, 2000), MakeInput(0f, 0.2f, 0f, true, false, lbEdge: true), true, 2000);
            Assert(r1.IsArmed && r1.ShiftCommand != null && r1.ShiftCommand.Direction == ShiftDirection.Down, "Expected N -> R downshift command");
            Assert(r1.PendingTransition.Contains("N -> R"), "PendingTransition should show N -> R");

            // Next tick while transition is pending: must NOT repeat command
            TcuTickResult rPending = tcu.Tick(MakeReadyTelemetry(0, 600f, 0f, 2050), MakeInput(0f, 0.2f, 0f, true, false, lbEdge: true), true, 2050);
            Assert(rPending.IsArmed && rPending.ShiftCommand == null && rPending.State == TcuState.ShiftInFlight, "Must not repeat command while N->R pending");

            // Telemetry confirms R (-1)
            TcuTickResult rDone = tcu.Tick(MakeReadyTelemetry(-1, 600f, 0f, 2150), MakeInput(0f, 0f, 0f, false, false), true, 2150);
            Assert(rDone.IsArmed && rDone.LastOutcome == ShiftOutcome.Verified && rDone.State == TcuState.ReverseHold, "N -> R confirmed and stayed armed");
        }

        private static void Test_NeutralToFirstPreservesArmed()
        {
            TcuStateMachine tcu = new TcuStateMachine(TcuConfig.CreateSafeDefault());
            tcu.SetMode(DrivingMode.D);
            tcu.Arm();

            TcuTickResult r1 = tcu.Tick(MakeReadyTelemetry(0, 600f, 0f, 2000), MakeInput(0f, 0f, 0f, false, true, rbEdge: true), true, 2000);
            Assert(r1.IsArmed && r1.ShiftCommand != null && r1.ShiftCommand.Direction == ShiftDirection.Up && r1.PendingTransition.Contains("N -> 1"), "Expected N -> 1");

            TcuTickResult r2 = tcu.Tick(MakeReadyTelemetry(1, 650f, 0.5f, 2150), MakeInput(0.2f, 0f, 0f, false, false), true, 2150);
            Assert(r2.IsArmed && r2.LastOutcome == ShiftOutcome.Verified && r2.State == TcuState.AutoDrive, "N -> 1 confirmed and stayed armed in AutoDrive");
        }

        private static void Test_ReverseToNeutralPreservesArmed()
        {
            TcuStateMachine tcu = new TcuStateMachine(TcuConfig.CreateSafeDefault());
            tcu.SetMode(DrivingMode.D);
            tcu.Arm();

            TcuTickResult r1 = tcu.Tick(MakeReadyTelemetry(-1, 600f, 0f, 2000), MakeInput(0f, 0f, 0f, false, true, rbEdge: true), true, 2000);
            Assert(r1.IsArmed && r1.ShiftCommand != null && r1.ShiftCommand.Direction == ShiftDirection.Up, "Expected R -> N upshift");

            TcuTickResult r2 = tcu.Tick(MakeReadyTelemetry(0, 600f, 0f, 2150), MakeInput(0f, 0f, 0f, false, false), true, 2150);
            Assert(r2.IsArmed && r2.LastOutcome == ShiftOutcome.Verified && r2.State == TcuState.NeutralHold, "R -> N confirmed and stayed armed");
        }

        private static void Test_NeutralTo1To2PreservesArmed()
        {
            TcuStateMachine tcu = new TcuStateMachine(TcuConfig.CreateSafeDefault());
            tcu.SetMode(DrivingMode.D);
            tcu.Arm();

            // N -> 1 via RB
            tcu.Tick(MakeReadyTelemetry(0, 600f, 0f, 2000), MakeInput(0f, 0f, 0f, false, true, rbEdge: true), true, 2000);
            tcu.Tick(MakeReadyTelemetry(1, 700f, 1.0f, 2150), MakeInput(0.4f, 0f, 0f, false, false), true, 2150);
            Assert(tcu.IsArmed, "Must stay armed after N -> 1");

            // Accelerate in 1st gear -> D mode auto-shifts 1 -> 2 after cooldown
            TcuTickResult rUp = tcu.Tick(MakeReadyTelemetry(1, 1800f, 5.0f, 2800), MakeInput(0.5f, 0f, 0f, false, false), true, 2800);
            Assert(rUp.IsArmed && rUp.ShiftCommand != null && rUp.ShiftCommand.Direction == ShiftDirection.Up && rUp.ShiftCommand.TargetGear == 2, "Expected auto 1 -> 2");

            TcuTickResult rG2 = tcu.Tick(MakeReadyTelemetry(2, 1200f, 5.5f, 2950), MakeInput(0.5f, 0f, 0f, false, false), true, 2950);
            Assert(rG2.IsArmed && rG2.LastOutcome == ShiftOutcome.Verified, "N -> 1 -> 2 preserved armed state throughout");
        }

        private static void Test_ReversePreventsForwardAuto()
        {
            TcuStateMachine tcu = new TcuStateMachine(TcuConfig.CreateSafeDefault());
            tcu.SetMode(DrivingMode.S);
            tcu.Arm();

            // High RPM in Reverse must NEVER trigger an automatic upshift into N or forward
            TcuTickResult r = tcu.Tick(MakeReadyTelemetry(-1, 2150f, -4.0f, 2000), MakeInput(0.95f, 0f, 5.0f, false, false), true, 2000);
            Assert(r.IsArmed && r.State == TcuState.ReverseHold && r.ShiftCommand == null, "Reverse must prevent forward automatic scheduling");
        }

        private static void Test_NeutralSuspendsAuto()
        {
            TcuStateMachine tcu = new TcuStateMachine(TcuConfig.CreateSafeDefault());
            tcu.SetMode(DrivingMode.S);
            tcu.Arm();

            // Revving engine in Neutral must NEVER auto-shift into Gear 1
            TcuTickResult r = tcu.Tick(MakeReadyTelemetry(0, 2150f, 0f, 2000), MakeInput(0.95f, 0f, 5.0f, false, false), true, 2000);
            Assert(r.IsArmed && r.State == TcuState.NeutralHold && r.ShiftCommand == null, "Neutral must suspend automatic scheduling");
        }

        private static void Test_UnexpectedNeutralOrReverseStaysArmed()
        {
            TcuStateMachine tcu = new TcuStateMachine(TcuConfig.CreateSafeDefault());
            tcu.SetMode(DrivingMode.D);
            tcu.Arm();

            // Driving in G3, then ETS2 reports N unexpectedly
            tcu.Tick(MakeReadyTelemetry(3, 1400f, 12f, 2000), MakeInput(0.3f, 0f, 0f, false, false), true, 2000);
            TcuTickResult rN = tcu.Tick(MakeReadyTelemetry(0, 900f, 11f, 2050), MakeInput(0f, 0f, 0f, false, false), true, 2050);
            Assert(rN.IsArmed && !rN.DisarmedThisTick && rN.State == TcuState.NeutralHold && rN.ShiftCommand == null, "Unexpected N must enter safe waiting state without disarming");

            TcuTickResult rR = tcu.Tick(MakeReadyTelemetry(-1, 700f, 0f, 2100), MakeInput(0f, 0f, 0f, false, false), true, 2100);
            Assert(rR.IsArmed && !rR.DisarmedThisTick && rR.State == TcuState.ReverseHold && rR.ShiftCommand == null, "Unexpected R must enter safe waiting state without disarming");
        }

        private static void Test_StartsDisarmed()
        {
            TcuStateMachine tcu = new TcuStateMachine(TcuConfig.CreateSafeDefault());
            Assert(!tcu.IsArmed, "Must start disarmed");
            TcuTickResult r = tcu.Tick(MakeReadyTelemetry(2, 2000f, 10f, 2000), MakeInput(0.8f, 0f, 0f, false, false), true, 2000);
            Assert(r.State == TcuState.DisarmedTelemetryOnly && r.ShiftCommand == null, "Must never shift while disarmed");
        }

        private static void Test_StaleTelemetryDisarms()
        {
            TcuConfig cfg = TcuConfig.CreateSafeDefault();
            cfg.TelemetryStaleTimeoutMs = 300;
            TcuStateMachine tcu = new TcuStateMachine(cfg);
            tcu.Arm();
            TelemetrySnapshot stale = MakeReadyTelemetry(2, 2000f, 10f, 5000);
            stale.LastFreshChangeTimestampMs = 4000;
            TcuTickResult r = tcu.Tick(stale, MakeInput(0.8f, 0f, 0f, false, false), true, 5000);
            Assert(!r.IsArmed && r.DisarmedThisTick && r.ShiftCommand == null, "Stale telemetry must disarm");
        }

        private static void Test_PausedGameDisarms()
        {
            TcuStateMachine tcu = new TcuStateMachine(TcuConfig.CreateSafeDefault());
            tcu.Arm();
            TelemetrySnapshot paused = MakeReadyTelemetry(2, 2000f, 10f, 2000);
            paused.GamePaused = true;
            TcuTickResult r = tcu.Tick(paused, MakeInput(0.8f, 0f, 0f, false, false), true, 2000);
            Assert(!r.IsArmed && r.DisarmedThisTick && r.ShiftCommand == null, "Paused game must disarm");
        }

        private static void Test_EngineOffDisarms()
        {
            TcuStateMachine tcu = new TcuStateMachine(TcuConfig.CreateSafeDefault());
            tcu.Arm();
            TelemetrySnapshot off = MakeReadyTelemetry(2, 0f, 0f, 2000);
            off.EngineEnabled = false;
            TcuTickResult r = tcu.Tick(off, MakeInput(0.5f, 0f, 0f, false, false), true, 2000);
            Assert(!r.IsArmed && r.DisarmedThisTick && r.ShiftCommand == null, "Engine off must disarm");
        }

        private static void Test_IncompatibleShifterDisarms()
        {
            TcuStateMachine tcu = new TcuStateMachine(TcuConfig.CreateSafeDefault());
            tcu.Arm();
            TelemetrySnapshot autoBox = MakeReadyTelemetry(2, 2000f, 10f, 2000);
            autoBox.ShifterType = "automatic";
            TcuTickResult r = tcu.Tick(autoBox, MakeInput(0.8f, 0f, 0f, false, false), true, 2000);
            Assert(!r.IsArmed && r.DisarmedThisTick && r.ShiftCommand == null, "Non-manual shifter must disarm");
        }

        private static void Test_ForegroundDisarms()
        {
            TcuConfig cfg = TcuConfig.CreateSafeDefault();
            cfg.DryRunMode = false;
            TcuStateMachine tcu = new TcuStateMachine(cfg);
            tcu.Arm();
            TcuTickResult r = tcu.Tick(MakeReadyTelemetry(2, 2000f, 10f, 2000), MakeInput(0.8f, 0f, 0f, false, false), isTargetForeground: false, nowMs: 2000);
            Assert(!r.IsArmed && r.DisarmedThisTick && r.ShiftCommand == null, "Wrong foreground window in live mode must disarm");
        }

        private static void Test_EmergencyDisarm()
        {
            TcuStateMachine tcu = new TcuStateMachine(TcuConfig.CreateSafeDefault());
            tcu.Arm();
            tcu.Disarm("Global hotkey (Escape)");
            Assert(!tcu.IsArmed && tcu.State == TcuState.DisarmedTelemetryOnly && tcu.LastDisarmReason == "Global hotkey (Escape)", "Emergency disarm failed");
        }

        private static void Test_DriveModeUpshiftAndLockout()
        {
            TcuStateMachine tcu = new TcuStateMachine(TcuConfig.CreateSafeDefault());
            tcu.SetMode(DrivingMode.D);
            tcu.Arm();
            TcuTickResult r1 = tcu.Tick(MakeReadyTelemetry(2, 1750f, 12f, 2000), MakeInput(0.50f, 0f, 0f, false, false), true, 2000);
            Assert(r1.ShiftCommand != null && r1.ShiftCommand.Direction == ShiftDirection.Up, "Expected D-mode upshift");
            TcuTickResult r2 = tcu.Tick(MakeReadyTelemetry(3, 1200f, 12f, 2100), MakeInput(0.50f, 0f, 0f, false, false), true, 2100);
            Assert(r2.LastOutcome == ShiftOutcome.Verified, "Shift should verify");
            TcuTickResult r3 = tcu.Tick(MakeReadyTelemetry(3, 850f, 10f, 2200), MakeInput(0.05f, 0f, 0f, false, false), true, 2200);
            Assert(r3.ShiftCommand == null, "Hysteresis lockout should prevent hunting");
        }

        private static void Test_SportModeHigherShiftRpm()
        {
            TcuStateMachine tcuD = new TcuStateMachine(TcuConfig.CreateSafeDefault());
            tcuD.SetMode(DrivingMode.D);
            tcuD.Arm();
            TcuStateMachine tcuS = new TcuStateMachine(TcuConfig.CreateSafeDefault());
            tcuS.SetMode(DrivingMode.S);
            tcuS.Arm();

            TcuTickResult rD = tcuD.Tick(MakeReadyTelemetry(2, 1650f, 10f, 2000), MakeInput(0.50f, 0f, 0f, false, false), true, 2000);
            TcuTickResult rS = tcuS.Tick(MakeReadyTelemetry(2, 1650f, 10f, 2000), MakeInput(0.50f, 0f, 0f, false, false), true, 2000);
            Assert(rD.ShiftCommand != null && rS.ShiftCommand == null, "S mode should hold higher RPM than D");
        }

        private static void Test_KickdownSingleInFlight()
        {
            TcuStateMachine tcu = new TcuStateMachine(TcuConfig.CreateSafeDefault());
            tcu.SetMode(DrivingMode.S);
            tcu.Arm();
            TcuTickResult r1 = tcu.Tick(MakeReadyTelemetry(4, 1200f, 18f, 3000), MakeInput(0.95f, 0f, 4.5f, false, false), true, 3000);
            Assert(r1.ShiftCommand != null && r1.ShiftCommand.Direction == ShiftDirection.Down, "Kickdown should downshift");
            TcuTickResult r2 = tcu.Tick(MakeReadyTelemetry(4, 1200f, 18f, 3050), MakeInput(0.95f, 0f, 0f, false, false), true, 3050);
            Assert(r2.State == TcuState.ShiftInFlight && r2.ShiftCommand == null, "Must not double-shift while in-flight");
        }

        private static void Test_OnlineGearRatioLearning()
        {
            TcuStateMachine tcu = new TcuStateMachine(TcuConfig.CreateSafeDefault());
            for (long t = 1000; t <= 1700; t += 100)
                tcu.Tick(MakeReadyTelemetry(3, 1500f, 10f, t), MakeInput(0.3f, 0f, 0f, false, false), true, t);
            float k3;
            Assert(tcu.TryGetLearnedGearFactor(3, out k3) && Math.Abs(k3 - 150f) < 1f, "Expected learned K(3) ~= 150");
        }

        private static void Test_DryRunBackendZeroLiveInputs()
        {
            TcuConfig cfg = TcuConfig.CreateSafeDefault();
            Assert(cfg.DryRunMode, "Default must be DryRunMode=true");
            string tmpLogs = Path.Combine(Path.GetTempPath(), "VirtualTCU_TestLogs");
            SendInputShiftBackend backend = new SendInputShiftBackend(cfg, new StructuredShiftLogger(tmpLogs));
            ShiftRequest req = new ShiftRequest { Direction = ShiftDirection.Up, FromGear = 2, TargetGear = 3, Reason = "Unit test", RequestedAtMs = 2000 };
            ShiftOutcome outcome = backend.ExecuteShift(req, MakeReadyTelemetry(2, 1800f, 12f, 2000), MakeInput(0.5f, 0f, 0f, false, false), DrivingMode.D, TcuState.AutoDrive);
            Assert(outcome == ShiftOutcome.DryRunLogged && backend.DryRunCommandsLoggedCount == 1 && backend.LiveInputsDispatchedCount == 0, "Dry-run must log and send 0 live inputs");
        }

        private static void Test_MissedShiftFaultDisarms()
        {
            TcuConfig cfg = TcuConfig.CreateSafeDefault();
            cfg.DryRunMode = false;
            cfg.ShiftVerifyTimeoutMs = 500;
            cfg.MaxConsecutiveMissedShifts = 2;
            TcuStateMachine tcu = new TcuStateMachine(cfg);
            tcu.SetMode(DrivingMode.D);
            tcu.Arm();

            tcu.Tick(MakeReadyTelemetry(2, 1800f, 12f, 1000), MakeInput(0.5f, 0f, 0f, false, false), true, 1000);
            tcu.Tick(MakeReadyTelemetry(2, 1800f, 12f, 1600), MakeInput(0.5f, 0f, 0f, false, false), true, 1600);
            Assert(tcu.LastOutcome == ShiftOutcome.MissedTimeout && tcu.IsArmed, "First missed shift timeout");

            tcu.Tick(MakeReadyTelemetry(2, 1800f, 12f, 2200), MakeInput(0.5f, 0f, 0f, false, false), true, 2200);
            TcuTickResult rFault = tcu.Tick(MakeReadyTelemetry(2, 1800f, 12f, 2800), MakeInput(0.5f, 0f, 0f, false, false), true, 2800);
            Assert(rFault.State == TcuState.Faulted && !rFault.IsArmed && rFault.DisarmedThisTick, "Must fault and auto-disarm");
        }

        private sealed class MockKeyDispatcher : IKeyInputDispatcher
        {
            public readonly List<string> Events = new List<string>();
            public uint SendScanCode(ushort scanCode, bool extended, bool keyUp)
            {
                Events.Add(string.Format("0x{0:X2}:{1}:{2}", scanCode, extended ? "EXT" : "STD", keyUp ? "UP" : "DOWN"));
                return 1;
            }
        }

        private static void Test_OverlayNonActivatingExStyles()
        {
            long style = VirtualTCU.App.OverlayWindow.ComputeRequiredExStyle(0);
            Assert((style & VirtualTCU.App.OverlayWindow.WS_EX_NOACTIVATE) != 0, "WS_EX_NOACTIVATE must be set");
            Assert((style & VirtualTCU.App.OverlayWindow.WS_EX_TRANSPARENT) != 0, "WS_EX_TRANSPARENT must be set");
            Assert((style & VirtualTCU.App.OverlayWindow.WS_EX_TOOLWINDOW) != 0, "WS_EX_TOOLWINDOW must be set");
        }

        private static void Test_ForegroundGuardDecisions()
        {
            ForegroundWindowGuard guard = new ForegroundWindowGuard("eurotrucks2");
            guard.OverlayHwnd = new IntPtr(0x9999);

            ForegroundCheckResult rEts = guard.EvaluateAndLog(new IntPtr(0x1111), 100, "eurotrucks2", "Euro Truck Simulator 2");
            Assert(rEts.Decision == ForegroundDecision.TargetGameFocused && rEts.IsSafeForLiveInput, "ETS2 must be safe");

            ForegroundCheckResult rOvl = guard.EvaluateAndLog(new IntPtr(0x9999), 200, "powershell", "Virtual TCU Overlay");
            Assert(rOvl.Decision == ForegroundDecision.OverlayUnexpectedlyFocused && !rOvl.IsSafeForLiveInput, "Overlay focus must be distinguished and block live input");

            ForegroundCheckResult rOther = guard.EvaluateAndLog(new IntPtr(0x2222), 300, "notepad", "Untitled");
            Assert(rOther.Decision == ForegroundDecision.OtherAppFocused && !rOther.IsSafeForLiveInput, "Other app focus must block live input");
        }

        private static void Test_FocusLossBlocksLiveBackend()
        {
            TcuConfig cfg = TcuConfig.CreateLiveDefault();
            MockKeyDispatcher mock = new MockKeyDispatcher();
            SendInputShiftBackend backend = new SendInputShiftBackend(
                cfg, null, mock,
                () => new ForegroundCheckResult { Decision = ForegroundDecision.OtherAppFocused, ProcessName = "chrome" });

            ShiftRequest req = new ShiftRequest { Direction = ShiftDirection.Up, FromGear = 1, TargetGear = 2, Reason = "Test", RequestedAtMs = 1000 };
            ShiftOutcome outcome = backend.ExecuteShift(req, MakeReadyTelemetry(1, 1500f, 5f, 1000), MakeInput(0.3f, 0f, 0f, false, false), DrivingMode.M, TcuState.ManualMode);
            Assert(outcome == ShiftOutcome.BlockedByInterlock && mock.Events.Count == 0, "Focus loss must block live dispatch completely");
        }

        private static void Test_LiveBackendKeyUpGuarantee()
        {
            TcuConfig cfg = TcuConfig.CreateLiveDefault();
            cfg.ShiftPulseDurationMs = 15;
            MockKeyDispatcher mock = new MockKeyDispatcher();
            SendInputShiftBackend backend = new SendInputShiftBackend(
                cfg, null, mock,
                () => new ForegroundCheckResult { Decision = ForegroundDecision.TargetGameFocused, ProcessName = "eurotrucks2" });

            ShiftRequest up = new ShiftRequest { Direction = ShiftDirection.Up, FromGear = 1, TargetGear = 2, Reason = "Up test", RequestedAtMs = 1000 };
            ShiftOutcome oUp = backend.ExecuteShift(up, MakeReadyTelemetry(1, 1500f, 5f, 1000), MakeInput(0.3f, 0f, 0f, false, false), DrivingMode.M, TcuState.ManualMode);
            Assert(oUp == ShiftOutcome.Verified && mock.Events.Count == 2 && mock.Events[0] == "0x2A:STD:DOWN" && mock.Events[1] == "0x2A:STD:UP",
                "Upshift must dispatch Left Shift 0x2A DOWN then guaranteed UP");

            ShiftRequest down = new ShiftRequest { Direction = ShiftDirection.Down, FromGear = 2, TargetGear = 1, Reason = "Down test", RequestedAtMs = 1500 };
            ShiftOutcome oDown = backend.ExecuteShift(down, MakeReadyTelemetry(2, 1100f, 5f, 1500), MakeInput(0.1f, 0f, 0f, false, false), DrivingMode.M, TcuState.ManualMode);
            Assert(oDown == ShiftOutcome.Verified && mock.Events.Count == 4 && mock.Events[2] == "0x1D:STD:DOWN" && mock.Events[3] == "0x1D:STD:UP",
                "Downshift must dispatch Left Ctrl 0x1D DOWN then guaranteed UP");
        }

        private static void Test_LiveConfigSingleTimeoutDisarm()
        {
            TcuConfig cfg = TcuConfig.CreateLiveDefault();
            Assert(!cfg.DryRunMode && cfg.InitialMode == DrivingMode.M && cfg.MaxConsecutiveMissedShifts == 1, "Live config defaults mismatch");
            TcuStateMachine tcu = new TcuStateMachine(cfg);
            Assert(!tcu.IsArmed && tcu.Mode == DrivingMode.M, "Live controller must start DISARMED in M mode");

            tcu.Arm();
            // Request manual upshift, then simulate 800ms timeout without gear change -> must immediately disarm
            tcu.Tick(MakeReadyTelemetry(1, 1500f, 5f, 1000), MakeInput(0.3f, 0f, 0f, false, true, rbEdge: true), true, 1000);
            TcuTickResult rTimeout = tcu.Tick(MakeReadyTelemetry(1, 1500f, 5f, 1800), MakeInput(0.3f, 0f, 0f, false, false), true, 1800);
            Assert(!rTimeout.IsArmed && rTimeout.DisarmedThisTick && rTimeout.State == TcuState.Faulted, "Single timeout in live mode must stop and disarm");
        }

        private static void Test_CoalescedUiGate()
        {
            VirtualTCU.App.CoalescedUiGate gate = new VirtualTCU.App.CoalescedUiGate();
            Assert(gate.TryAcquireSlot(), "First acquire must succeed");
            Assert(!gate.TryAcquireSlot(), "Second acquire while pending must be coalesced/dropped");
            Assert(!gate.TryAcquireSlot(), "Third acquire while pending must be coalesced/dropped");
            Assert(gate.EnqueuedCount == 1 && gate.CoalescedDroppedCount == 2 && gate.IsPending, "Must bound queue to 1 slot");

            gate.CompleteSlot();
            Assert(!gate.IsPending && gate.CompletedCount == 1, "Complete must release slot");
            Assert(gate.TryAcquireSlot(), "Next acquire after completion must succeed");
        }

        private static void Test_OverlayHealthDiagnostics()
        {
            // 1. Healthy
            VirtualTCU.App.OverlayHealthSnapshot hOk = VirtualTCU.App.OverlayHealthEvaluator.Evaluate(
                100, 95, 30, 400, 90, 40, 1200, windowStylesIntact: true, windowVisible: true);
            Assert(hOk.Status == VirtualTCU.App.OverlayHealthStatus.Healthy, "Expected Healthy");

            // 2. Telemetry updating, overlay NOT rendering
            VirtualTCU.App.OverlayHealthSnapshot hStall = VirtualTCU.App.OverlayHealthEvaluator.Evaluate(
                500, 480, 25, 400, 10, 3500, 1200, windowStylesIntact: true, windowVisible: true);
            Assert(hStall.Status == VirtualTCU.App.OverlayHealthStatus.TelemetryUpdatingOverlayStalled, "Must detect TelemetryUpdatingOverlayStalled");

            // 3. Telemetry itself stopped updating
            VirtualTCU.App.OverlayHealthSnapshot hTelStop = VirtualTCU.App.OverlayHealthEvaluator.Evaluate(
                500, 10, 2500, 400, 490, 30, 1200, windowStylesIntact: true, windowVisible: true);
            Assert(hTelStop.Status == VirtualTCU.App.OverlayHealthStatus.TelemetryStoppedUpdating, "Must detect TelemetryStoppedUpdating");

            // 4. Overlay lost expected window state (styles or visibility)
            VirtualTCU.App.OverlayHealthSnapshot hLost = VirtualTCU.App.OverlayHealthEvaluator.Evaluate(
                500, 480, 25, 400, 480, 30, 1200, windowStylesIntact: false, windowVisible: true);
            Assert(hLost.Status == VirtualTCU.App.OverlayHealthStatus.OverlayWindowStateLost, "Must detect OverlayWindowStateLost");
        }

        private static void Test_OverlayRequiredStylesCheck()
        {
            long full = VirtualTCU.App.OverlayWindow.WS_EX_NOACTIVATE
                      | VirtualTCU.App.OverlayWindow.WS_EX_TRANSPARENT
                      | VirtualTCU.App.OverlayWindow.WS_EX_TOOLWINDOW
                      | VirtualTCU.App.OverlayWindow.WS_EX_TOPMOST;
            Assert(VirtualTCU.App.OverlayHealthEvaluator.AreRequiredOverlayStylesPresent(full, full), "Full mask should pass");

            long missingTopmost = full & ~VirtualTCU.App.OverlayWindow.WS_EX_TOPMOST;
            Assert(!VirtualTCU.App.OverlayHealthEvaluator.AreRequiredOverlayStylesPresent(missingTopmost, full), "Missing WS_EX_TOPMOST must be detected");
        }

        private static void Test_HudPolicyDisabled()
        {
            Assert(!VirtualTCU.App.HudVisibilityPolicy.ShouldOverlayBeVisible(hudEnabled: false, isEts2Foreground: false), "HUD disabled + unfocused -> hidden");
            Assert(!VirtualTCU.App.HudVisibilityPolicy.ShouldOverlayBeVisible(hudEnabled: false, isEts2Foreground: true), "HUD disabled + ETS2 foreground -> MUST NOT show");
        }

        private static void Test_HudPolicyEnabledTransitions()
        {
            Assert(VirtualTCU.App.HudVisibilityPolicy.ShouldOverlayBeVisible(hudEnabled: true, isEts2Foreground: true), "HUD enabled + ETS2 foreground -> show");
            Assert(!VirtualTCU.App.HudVisibilityPolicy.ShouldOverlayBeVisible(hudEnabled: true, isEts2Foreground: false), "HUD enabled + other app foreground -> hide");
            Assert(VirtualTCU.App.HudVisibilityPolicy.ShouldOverlayBeVisible(hudEnabled: true, isEts2Foreground: true), "Return to ETS2 -> reappear");
        }

        private static void Test_HudSettingsPersistence()
        {
            string tmpPath = Path.Combine(Path.GetTempPath(), "VirtualTCU_TestSettings_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                VirtualTCU.App.AppUserSettings def = VirtualTCU.App.AppSettingsStore.Load(tmpPath);
                Assert(!def.EnableInGameHud, "Default EnableInGameHud must be false");

                VirtualTCU.App.AppSettingsStore.Save(tmpPath, new VirtualTCU.App.AppUserSettings { EnableInGameHud = true });
                VirtualTCU.App.AppUserSettings reloadedTrue = VirtualTCU.App.AppSettingsStore.Load(tmpPath);
                Assert(reloadedTrue.EnableInGameHud, "EnableInGameHud=true must persist across reload");

                VirtualTCU.App.AppSettingsStore.Save(tmpPath, new VirtualTCU.App.AppUserSettings { EnableInGameHud = false });
                VirtualTCU.App.AppUserSettings reloadedFalse = VirtualTCU.App.AppSettingsStore.Load(tmpPath);
                Assert(!reloadedFalse.EnableInGameHud, "EnableInGameHud=false must persist across reload");
            }
            finally
            {
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
            }
        }

        private static void Test_FreezeDiagnosticsClassifier()
        {
            Assert(VirtualTCU.App.FreezeDiagnosticsClassifier.Classify(25, 400, 0.2, 2.0, 40, 1200) == VirtualTCU.App.FreezeRootCause.Healthy, "Expected Healthy");
            Assert(VirtualTCU.App.FreezeDiagnosticsClassifier.Classify(900, 400, 0.2, 2.0, 40, 1200) == VirtualTCU.App.FreezeRootCause.TelemetryStopped, "Expected TelemetryStopped");
            Assert(VirtualTCU.App.FreezeDiagnosticsClassifier.Classify(25, 400, 0.2, 250.0, 40, 1200) == VirtualTCU.App.FreezeRootCause.UiThreadBlocked, "Expected UiThreadBlocked");
            Assert(VirtualTCU.App.FreezeDiagnosticsClassifier.Classify(25, 400, 0.2, 2.0, 1800, 1200) == VirtualTCU.App.FreezeRootCause.RenderCompositionStalled, "Expected RenderCompositionStalled");
            Assert(VirtualTCU.App.FreezeDiagnosticsClassifier.Classify(25, 400, 220.0, 2.0, 40, 1200) == VirtualTCU.App.FreezeRootCause.ForegroundMonitoringStalled, "Expected ForegroundMonitoringStalled");
        }

        private static void Test_CompiledParserPerformance()
        {
            string sample = "{\"type\":\"snapshot\",\"game\":\"ets2\",\"truck_spec\":{\"brand\":\"Scania\",\"name\":\"Scania STD\",\"rpm_limit\":2200.0,\"forward_gear_count\":6,\"reverse_gear_count\":1,\"shifter_type\":\"manual\"},\"job\":{\"cargo_mass_kg\":5428.5},\"data\":{\"game_paused\":false,\"speed_mps\":6.49,\"engine_rpm\":1650.5,\"engine_gear\":3,\"displayed_gear\":3,\"engine_enabled\":true,\"electric_enabled\":true,\"motor_brake\":false,\"retarder_level\":0,\"cruise_control_mps\":0.0}}";
            System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 200; i++)
            {
                TelemetrySnapshot s;
                Assert(HubTelemetryParser.TryParseSnapshot(sample, i * 30, out s) && s.EngineGear == 3, "Parse failed");
            }
            sw.Stop();
            Assert(sw.ElapsedMilliseconds < 500, "200 compiled parses took too long: " + sw.ElapsedMilliseconds + "ms");
        }

        private static void Test_WheelConfigDefaultRampageV900S()
        {
            WheelProfile def = WheelProfile.CreateRampageV900SDefault();
            ProfileValidationResult res = WheelProfileValidator.Validate(def);
            Assert(res.IsValid, "Default Rampage V900-S profile must be valid: " + res.Summary);
            Assert(def.IsVerifiedCompatible, "Default Rampage V900-S profile must be marked verified");
            Assert(def.DeviceName == "Rampage V900-S", "DeviceName must be Rampage V900-S");
            Assert(def.UsbVid == "0x11FF" && def.UsbPid == "0x0511", "VID/PID must match verified Rampage V900-S");
            Assert(def.Accelerator.Source == InputAxisSource.RightTrigger, "Default accelerator must be RT");
            Assert(def.Brake.Source == InputAxisSource.LeftTrigger, "Default brake must be LT");
            Assert(def.LeftPaddle == InputButtonSource.LeftShoulder_LB, "Default left paddle must be LB");
            Assert(def.RightPaddle == InputButtonSource.RightShoulder_RB, "Default right paddle must be RB");
        }

        private static void Test_WheelConfigValidatorRejectsDuplicatesAndBadRanges()
        {
            WheelProfile dupAxis = WheelProfile.CreateRampageV900SDefault();
            dupAxis.Brake.Source = dupAxis.Accelerator.Source;
            Assert(!WheelProfileValidator.Validate(dupAxis).IsValid, "Duplicate accelerator/brake axis must be rejected");

            WheelProfile dupPaddle = WheelProfile.CreateRampageV900SDefault();
            dupPaddle.RightPaddle = dupPaddle.LeftPaddle;
            Assert(!WheelProfileValidator.Validate(dupPaddle).IsValid, "Duplicate left/right paddles must be rejected");

            WheelProfile modeCollision = WheelProfile.CreateRampageV900SDefault();
            modeCollision.OptionalModeButton = modeCollision.LeftPaddle;
            Assert(!WheelProfileValidator.Validate(modeCollision).IsValid, "Mode button colliding with paddle must be rejected");

            WheelProfile badDz = WheelProfile.CreateRampageV900SDefault();
            badDz.Accelerator.InnerDeadzone = 0.6f;
            badDz.Accelerator.OuterDeadzone = 0.5f;
            Assert(!WheelProfileValidator.Validate(badDz).IsValid, "Deadzone sum >= 0.90 must be rejected");

            WheelProfile badSlot = WheelProfile.CreateRampageV900SDefault();
            badSlot.SlotIndex = 9;
            Assert(!WheelProfileValidator.Validate(badSlot).IsValid, "Invalid XInput slot must be rejected");
        }

        private static void Test_WheelConfigAxisInversionAndCalibration()
        {
            AxisMapping normal = new AxisMapping
            {
                Source = InputAxisSource.RightTrigger,
                Inverted = false,
                RawMin = 0f,
                RawMax = 255f,
                InnerDeadzone = 0.05f,
                OuterDeadzone = 0.05f
            };
            Assert(XInputWheelReader.EvaluateAxis(new RawControllerState { IsConnected = true, RightTrigger = 0 }, normal) == 0f, "Raw 0 must map to 0");
            Assert(XInputWheelReader.EvaluateAxis(new RawControllerState { IsConnected = true, RightTrigger = 255 }, normal) == 1f, "Raw 255 must map to 1");
            float mid = XInputWheelReader.EvaluateAxis(new RawControllerState { IsConnected = true, RightTrigger = 128 }, normal);
            Assert(mid > 0.45f && mid < 0.55f, "Midpoint must map near 0.5, got " + mid);

            AxisMapping inverted = normal.Clone();
            inverted.Inverted = true;
            Assert(XInputWheelReader.EvaluateAxis(new RawControllerState { IsConnected = true, RightTrigger = 0 }, inverted) == 1f, "Inverted raw 0 must map to 1");
            Assert(XInputWheelReader.EvaluateAxis(new RawControllerState { IsConnected = true, RightTrigger = 255 }, inverted) == 0f, "Inverted raw 255 must map to 0");
        }

        private static void Test_WheelConfigInvalidProfileFailsClosed()
        {
            TcuConfig cfg = TcuConfig.CreateSafeDefault();
            XInputWheelReader reader = new XInputWheelReader(cfg);
            WheelProfile invalid = WheelProfile.CreateRampageV900SDefault();
            invalid.LeftPaddle = InputButtonSource.None;
            ProfileValidationResult v = reader.ApplyProfile(invalid);
            Assert(!v.IsValid, "Invalid profile must fail validation");
            Assert(!reader.IsActiveProfileValid, "Reader must mark active profile invalid");

            InputSnapshot snap = reader.ProcessRaw(255, 0, true, false, 100);
            Assert(!snap.IsConnected, "Invalid profile must invalidate input snapshot (IsConnected=false)");

            TcuStateMachine tcu = new TcuStateMachine(cfg);
            tcu.Arm();
            TelemetrySnapshot tel = MakeReadyTelemetry(3, 1800f, 14f, 100);
            TcuTickResult tick = tcu.Tick(tel, snap, true, 100);
            Assert(!tick.IsArmed, "Invalid wheel profile / invalidated input must disarm TCU");
            Assert(tick.ShiftCommand == null, "Invalid wheel profile must never emit shift commands");
        }

        private static void Test_WheelConfigDisconnectAndReconnectSafety()
        {
            TcuConfig cfg = TcuConfig.CreateSafeDefault();
            TcuStateMachine tcu = new TcuStateMachine(cfg);
            tcu.Arm();
            Assert(tcu.IsArmed, "Setup should be armed");

            TelemetrySnapshot tel = MakeReadyTelemetry(3, 1500f, 12f, 1000);
            InputSnapshot disconnected = new InputSnapshot { IsConnected = false, TimestampMs = 1000 };
            TcuTickResult r1 = tcu.Tick(tel, disconnected, true, 1000);
            Assert(!r1.IsArmed, "Wheel disconnect must immediately disarm");

            InputSnapshot reconnected = new InputSnapshot { IsConnected = true, ThrottleNormalized = 0.5f, TimestampMs = 1200 };
            TcuTickResult r2 = tcu.Tick(MakeReadyTelemetry(3, 1500f, 12f, 1200), reconnected, true, 1200);
            Assert(!r2.IsArmed, "Wheel reconnect must NEVER auto-arm");
            Assert(r2.ShiftCommand == null, "Reconnected disarmed controller must not emit shifts");
        }

        private static void Test_WheelConfigSaveLoadRoundTrip()
        {
            string tmpPath = Path.Combine(Path.GetTempPath(), "VirtualTCU_WheelProfile_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                WheelProfile custom = WheelProfile.CreateRampageV900SDefault();
                custom.ProfileName = "Custom Dual-Pedal Test";
                custom.SlotIndex = 1;
                custom.IsVerifiedCompatible = false;
                custom.Accelerator.Source = InputAxisSource.LeftStickY;
                custom.Accelerator.Inverted = true;
                custom.Accelerator.InnerDeadzone = 0.06f;
                custom.Accelerator.OuterDeadzone = 0.04f;
                custom.LeftPaddle = InputButtonSource.X;
                custom.RightPaddle = InputButtonSource.B;
                custom.OptionalModeButton = InputButtonSource.Y;

                WheelProfileStore.Save(tmpPath, custom);
                WheelProfile loaded;
                Assert(WheelProfileStore.TryLoad(tmpPath, out loaded), "WheelProfileStore.TryLoad failed");
                Assert(loaded.ProfileName == custom.ProfileName, "ProfileName mismatch");
                Assert(loaded.SlotIndex == 1, "SlotIndex mismatch");
                Assert(!loaded.IsVerifiedCompatible, "Unverified flag must be preserved");
                Assert(loaded.Accelerator.Source == InputAxisSource.LeftStickY, "Accelerator source mismatch");
                Assert(loaded.Accelerator.Inverted, "Accelerator inversion mismatch");
                Assert(loaded.LeftPaddle == InputButtonSource.X, "LeftPaddle mismatch");
                Assert(loaded.RightPaddle == InputButtonSource.B, "RightPaddle mismatch");
                Assert(loaded.OptionalModeButton == InputButtonSource.Y, "OptionalModeButton mismatch");
            }
            finally
            {
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
            }
        }
    }
}
