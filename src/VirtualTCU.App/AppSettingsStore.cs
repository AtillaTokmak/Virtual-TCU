using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using VirtualTCU.Core;

namespace VirtualTCU.App
{
    public sealed class AppUserSettings
    {
        public int SchemaVersion { get; set; }
        public bool EnableInGameHud { get; set; }
        public string ActiveWheelProfilePath { get; set; }
        public SafetyPolicySettings SafetyPolicy { get; set; }
        public TransmissionScheduleSettings ScheduleSettings { get; set; }
    }

    /// <summary>
    /// Minimal JSON persistence for user UI preferences, active wheel profile, and safety policies
    /// with zero external dependencies for dual .NET 8 / PowerShell compatibility.
    /// </summary>
    public static class AppSettingsStore
    {
        public static AppUserSettings Load(string filePath)
        {
            AppUserSettings settings = new AppUserSettings
            {
                SchemaVersion = 2,
                EnableInGameHud = false,
                ActiveWheelProfilePath = "",
                SafetyPolicy = SafetyPolicySettings.CreateDefault(),
                ScheduleSettings = TransmissionScheduleSettings.CreateDefault()
            };
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return settings;

            try
            {
                string json = File.ReadAllText(filePath, Encoding.UTF8);
                settings.EnableInGameHud = GetBool(json, "enableInGameHud", false);
                settings.ActiveWheelProfilePath = GetStr(json, "activeWheelProfilePath", "");

                SafetyPolicySettings sp = SafetyPolicySettings.CreateDefault();
                sp.GamePausedAction = ParseAction(GetStr(json, "gamePausedAction", ""), sp.GamePausedAction);
                sp.EngineOffAction = ParseAction(GetStr(json, "engineOffAction", ""), sp.EngineOffAction);
                sp.FocusLostAction = ParseAction(GetStr(json, "focusLostAction", ""), sp.FocusLostAction);
                sp.NonCriticalConditionAction = ParseAction(GetStr(json, "nonCriticalConditionAction", ""), sp.NonCriticalConditionAction);
                sp.NeutralReverseAutoAction = ParseAction(GetStr(json, "neutralReverseAutoAction", ""), sp.NeutralReverseAutoAction);
                sp.MissedShiftFaultThreshold = GetInt(json, "missedShiftFaultThreshold", sp.MissedShiftFaultThreshold);
                sp.ShiftConfirmTimeoutMs = GetInt(json, "shiftConfirmTimeoutMs", sp.ShiftConfirmTimeoutMs);
                sp.TelemetryStaleTimeoutMs = GetInt(json, "telemetryStaleTimeoutMs", sp.TelemetryStaleTimeoutMs);
                sp.AllowAutoUpshift = GetBool(json, "allowAutoUpshift", sp.AllowAutoUpshift);
                sp.AllowAutoDownshift = GetBool(json, "allowAutoDownshift", sp.AllowAutoDownshift);
                sp.MinAutoShiftSpeedKmh = GetFloat(json, "minAutoShiftSpeedKmh", sp.MinAutoShiftSpeedKmh);
                sp.AutoGearCooldownMs = GetInt(json, "autoGearCooldownMs", sp.AutoGearCooldownMs);
                settings.SafetyPolicy = sp.CloneAndClamp();

                TransmissionScheduleSettings sc = TransmissionScheduleSettings.CreateDefault();
                sc.DriveUpshiftLightNorm = GetFloat(json, "driveUpshiftLightNorm", sc.DriveUpshiftLightNorm);
                sc.DriveUpshiftHeavyNorm = GetFloat(json, "driveUpshiftHeavyNorm", sc.DriveUpshiftHeavyNorm);
                sc.DriveDownshiftCoastNorm = GetFloat(json, "driveDownshiftCoastNorm", sc.DriveDownshiftCoastNorm);
                sc.DriveDownshiftBrakingNorm = GetFloat(json, "driveDownshiftBrakingNorm", sc.DriveDownshiftBrakingNorm);
                sc.DriveDownshiftHysteresisNorm = GetFloat(json, "driveDownshiftHysteresisNorm", sc.DriveDownshiftHysteresisNorm);
                sc.DriveCooldownMs = GetInt(json, "driveCooldownMs", sc.DriveCooldownMs);
                sc.SportUpshiftLightNorm = GetFloat(json, "sportUpshiftLightNorm", sc.SportUpshiftLightNorm);
                sc.SportUpshiftHeavyNorm = GetFloat(json, "sportUpshiftHeavyNorm", sc.SportUpshiftHeavyNorm);
                sc.SportDownshiftCoastNorm = GetFloat(json, "sportDownshiftCoastNorm", sc.SportDownshiftCoastNorm);
                sc.SportDownshiftBrakingNorm = GetFloat(json, "sportDownshiftBrakingNorm", sc.SportDownshiftBrakingNorm);
                sc.SportDownshiftHysteresisNorm = GetFloat(json, "sportDownshiftHysteresisNorm", sc.SportDownshiftHysteresisNorm);
                sc.SportCooldownMs = GetInt(json, "sportCooldownMs", sc.SportCooldownMs);
                settings.ScheduleSettings = sc.CloneAndClamp();
            }
            catch { }
            return settings;
        }

        public static void Save(string filePath, AppUserSettings settings)
        {
            if (string.IsNullOrWhiteSpace(filePath) || settings == null) return;
            try
            {
                string dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                SafetyPolicySettings sp = (settings.SafetyPolicy ?? SafetyPolicySettings.CreateDefault()).CloneAndClamp();
                string safePath = (settings.ActiveWheelProfilePath ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("{");
                sb.AppendLine("  \"schemaVersion\": 2,");
                sb.AppendLine("  \"enableInGameHud\": " + (settings.EnableInGameHud ? "true" : "false") + ",");
                sb.AppendLine("  \"activeWheelProfilePath\": \"" + safePath + "\",");
                sb.AppendLine("  \"gamePausedAction\": \"" + sp.GamePausedAction + "\",");
                sb.AppendLine("  \"engineOffAction\": \"" + sp.EngineOffAction + "\",");
                sb.AppendLine("  \"focusLostAction\": \"" + sp.FocusLostAction + "\",");
                sb.AppendLine("  \"nonCriticalConditionAction\": \"" + sp.NonCriticalConditionAction + "\",");
                sb.AppendLine("  \"neutralReverseAutoAction\": \"" + sp.NeutralReverseAutoAction + "\",");
                sb.AppendLine("  \"missedShiftFaultThreshold\": " + sp.MissedShiftFaultThreshold + ",");
                sb.AppendLine("  \"shiftConfirmTimeoutMs\": " + sp.ShiftConfirmTimeoutMs + ",");
                sb.AppendLine("  \"telemetryStaleTimeoutMs\": " + sp.TelemetryStaleTimeoutMs + ",");
                sb.AppendLine("  \"allowAutoUpshift\": " + (sp.AllowAutoUpshift ? "true" : "false") + ",");
                sb.AppendLine("  \"allowAutoDownshift\": " + (sp.AllowAutoDownshift ? "true" : "false") + ",");
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  \"minAutoShiftSpeedKmh\": {0:F2},", sp.MinAutoShiftSpeedKmh));
                sb.AppendLine("  \"autoGearCooldownMs\": " + sp.AutoGearCooldownMs + ",");
                TransmissionScheduleSettings sc = (settings.ScheduleSettings ?? TransmissionScheduleSettings.CreateDefault()).CloneAndClamp();
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  \"driveUpshiftLightNorm\": {0:F3},", sc.DriveUpshiftLightNorm));
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  \"driveUpshiftHeavyNorm\": {0:F3},", sc.DriveUpshiftHeavyNorm));
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  \"driveDownshiftCoastNorm\": {0:F3},", sc.DriveDownshiftCoastNorm));
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  \"driveDownshiftBrakingNorm\": {0:F3},", sc.DriveDownshiftBrakingNorm));
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  \"driveDownshiftHysteresisNorm\": {0:F3},", sc.DriveDownshiftHysteresisNorm));
                sb.AppendLine("  \"driveCooldownMs\": " + sc.DriveCooldownMs + ",");
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  \"sportUpshiftLightNorm\": {0:F3},", sc.SportUpshiftLightNorm));
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  \"sportUpshiftHeavyNorm\": {0:F3},", sc.SportUpshiftHeavyNorm));
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  \"sportDownshiftCoastNorm\": {0:F3},", sc.SportDownshiftCoastNorm));
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  \"sportDownshiftBrakingNorm\": {0:F3},", sc.SportDownshiftBrakingNorm));
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "  \"sportDownshiftHysteresisNorm\": {0:F3},", sc.SportDownshiftHysteresisNorm));
                sb.AppendLine("  \"sportCooldownMs\": " + sc.SportCooldownMs);
                sb.AppendLine("}");
                File.WriteAllText(filePath, sb.ToString(), Encoding.UTF8);
            }
            catch { }
        }

        private static string GetStr(string j, string k, string def)
        {
            Match m = Regex.Match(j, "\"" + k + "\"\\s*:\\s*\"((?:\\\\.|[^\"])*)\"", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.Replace("\\\\", "\\").Replace("\\\"", "\"") : def;
        }

        private static bool GetBool(string j, string k, bool def)
        {
            Match m = Regex.Match(j, "\"" + k + "\"\\s*:\\s*(true|false)", RegexOptions.IgnoreCase);
            return m.Success ? string.Equals(m.Groups[1].Value, "true", StringComparison.OrdinalIgnoreCase) : def;
        }

        private static int GetInt(string j, string k, int def)
        {
            Match m = Regex.Match(j, "\"" + k + "\"\\s*:\\s*([-+]?[0-9]+)", RegexOptions.IgnoreCase);
            int v;
            return (m.Success && int.TryParse(m.Groups[1].Value, out v)) ? v : def;
        }

        private static float GetFloat(string j, string k, float def)
        {
            Match m = Regex.Match(j, "\"" + k + "\"\\s*:\\s*([-+]?[0-9]*\\.?[0-9]+)", RegexOptions.IgnoreCase);
            float v;
            return (m.Success && float.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) ? v : def;
        }

        private static SafetyPolicyAction ParseAction(string s, SafetyPolicyAction def)
        {
            SafetyPolicyAction val;
            return (!string.IsNullOrEmpty(s) && Enum.TryParse<SafetyPolicyAction>(s, true, out val)) ? val : def;
        }
    }
}
