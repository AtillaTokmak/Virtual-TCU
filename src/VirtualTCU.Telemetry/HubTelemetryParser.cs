using System;
using System.Globalization;
using System.Text.RegularExpressions;
using VirtualTCU.Core;

namespace VirtualTCU.Telemetry
{
    /// <summary>
    /// Independently testable, pre-compiled JSON parser for Badgers SCS Telemetry Hub (/snapshot).
    /// Pre-compiled Regex instances eliminate per-frame regex compilation & reduce GC pressure.
    /// </summary>
    public static class HubTelemetryParser
    {
        private static readonly Regex RxGame = MakeStr("game");
        private static readonly Regex RxBrand = MakeStr("brand");
        private static readonly Regex RxName = MakeStr("name");
        private static readonly Regex RxShifter = MakeStr("shifter_type");

        private static readonly Regex RxRpmLimit = MakeFloat("rpm_limit");
        private static readonly Regex RxFwdGears = MakeInt("forward_gear_count");
        private static readonly Regex RxRevGears = MakeInt("reverse_gear_count");

        private static readonly Regex RxEngineRpm = MakeFloat("engine_rpm");
        private static readonly Regex RxSpeedMps = MakeFloat("speed_mps");
        private static readonly Regex RxEngineGear = MakeInt("engine_gear");
        private static readonly Regex RxDisplayedGear = MakeInt("displayed_gear");

        private static readonly Regex RxEngineEnabled = MakeBool("engine_enabled");
        private static readonly Regex RxElectricEnabled = MakeBool("electric_enabled");
        private static readonly Regex RxGamePaused = MakeBool("game_paused");
        private static readonly Regex RxCruiseControl = MakeFloat("cruise_control_mps");
        private static readonly Regex RxMotorBrake = MakeBool("motor_brake");
        private static readonly Regex RxRetarder = MakeInt("retarder_level");
        private static readonly Regex RxCargoMass = MakeFloat("cargo_mass_kg");

        private static Regex MakeStr(string key)
        {
            return new Regex("\"" + key + "\"\\s*:\\s*\"((?:\\\\.|[^\"])*)\"", RegexOptions.Compiled);
        }

        private static Regex MakeFloat(string key)
        {
            return new Regex("\"" + key + "\"\\s*:\\s*([-+]?[0-9]*\\.?[0-9]+(?:[eE][-+]?[0-9]+)?)", RegexOptions.Compiled);
        }

        private static Regex MakeInt(string key)
        {
            return new Regex("\"" + key + "\"\\s*:\\s*([-+]?[0-9]+)", RegexOptions.Compiled);
        }

        private static Regex MakeBool(string key)
        {
            return new Regex("\"" + key + "\"\\s*:\\s*(true|false)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        }

        public static bool TryParseSnapshot(string json, long receivedAtMs, out TelemetrySnapshot snapshot)
        {
            snapshot = new TelemetrySnapshot
            {
                IsConnected = false,
                ReceivedTimestampMs = receivedAtMs
            };

            if (string.IsNullOrWhiteSpace(json))
                return false;

            string trimmed = json.Trim();
            if (!trimmed.StartsWith("{", StringComparison.Ordinal) || !trimmed.EndsWith("}", StringComparison.Ordinal))
                return false;

            if (json.IndexOf("\"engine_rpm\"", StringComparison.Ordinal) < 0
                || json.IndexOf("\"engine_gear\"", StringComparison.Ordinal) < 0)
            {
                return false;
            }

            snapshot.IsConnected = true;
            snapshot.Game = ExtractString(json, RxGame);
            snapshot.TruckBrand = ExtractString(json, RxBrand);
            snapshot.TruckName = ExtractString(json, RxName);
            snapshot.ShifterType = ExtractString(json, RxShifter);

            snapshot.RpmLimit = ExtractFloat(json, RxRpmLimit, 0f);
            snapshot.ForwardGearCount = ExtractInt(json, RxFwdGears, 0);
            snapshot.ReverseGearCount = ExtractInt(json, RxRevGears, 0);

            snapshot.EngineRpm = ExtractFloat(json, RxEngineRpm, 0f);
            snapshot.SpeedMps = ExtractFloat(json, RxSpeedMps, 0f);
            snapshot.EngineGear = ExtractInt(json, RxEngineGear, 0);
            snapshot.DisplayedGear = ExtractInt(json, RxDisplayedGear, 0);

            snapshot.EngineEnabled = ExtractBool(json, RxEngineEnabled, false);
            snapshot.ElectricEnabled = ExtractBool(json, RxElectricEnabled, false);
            snapshot.GamePaused = ExtractBool(json, RxGamePaused, false);
            snapshot.CruiseControlMps = ExtractFloat(json, RxCruiseControl, 0f);
            snapshot.MotorBrake = ExtractBool(json, RxMotorBrake, false);
            snapshot.RetarderLevel = ExtractInt(json, RxRetarder, 0);
            snapshot.CargoMassKg = ExtractFloat(json, RxCargoMass, 0f);

            return true;
        }

        private static string ExtractString(string json, Regex rx)
        {
            Match m = rx.Match(json);
            return m.Success ? m.Groups[1].Value : "";
        }

        private static float ExtractFloat(string json, Regex rx, float fallback)
        {
            Match m = rx.Match(json);
            float val;
            if (m.Success && float.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out val))
                return val;
            return fallback;
        }

        private static int ExtractInt(string json, Regex rx, int fallback)
        {
            Match m = rx.Match(json);
            int val;
            if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out val))
                return val;
            return fallback;
        }

        private static bool ExtractBool(string json, Regex rx, bool fallback)
        {
            Match m = rx.Match(json);
            if (!m.Success) return fallback;
            return string.Equals(m.Groups[1].Value, "true", StringComparison.OrdinalIgnoreCase);
        }
    }
}
