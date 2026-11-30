using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace VirtualTCU.App
{
    public sealed class AppUserSettings
    {
        public int SchemaVersion { get; set; }
        public bool EnableInGameHud { get; set; }
        public string ActiveWheelProfilePath { get; set; }
    }

    /// <summary>
    /// Minimal JSON persistence for user UI preferences (e.g., Enable in-game HUD, active wheel profile)
    /// with zero external dependencies for dual .NET 8 / PowerShell compatibility.
    /// </summary>
    public static class AppSettingsStore
    {
        public static AppUserSettings Load(string filePath)
        {
            AppUserSettings settings = new AppUserSettings
            {
                SchemaVersion = 1,
                EnableInGameHud = false,
                ActiveWheelProfilePath = ""
            };
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return settings;

            try
            {
                string json = File.ReadAllText(filePath, Encoding.UTF8);
                Match m = Regex.Match(json, "\"enableInGameHud\"\\s*:\\s*(true|false)", RegexOptions.IgnoreCase);
                if (m.Success)
                    settings.EnableInGameHud = string.Equals(m.Groups[1].Value, "true", StringComparison.OrdinalIgnoreCase);

                Match wp = Regex.Match(json, "\"activeWheelProfilePath\"\\s*:\\s*\"((?:\\\\.|[^\"])*)\"", RegexOptions.IgnoreCase);
                if (wp.Success)
                    settings.ActiveWheelProfilePath = wp.Groups[1].Value.Replace("\\\\", "\\").Replace("\\\"", "\"");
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

                string safePath = (settings.ActiveWheelProfilePath ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
                string json = "{\n" +
                    "  \"schemaVersion\": 1,\n" +
                    "  \"enableInGameHud\": " + (settings.EnableInGameHud ? "true" : "false") + ",\n" +
                    "  \"activeWheelProfilePath\": \"" + safePath + "\"\n" +
                    "}\n";
                File.WriteAllText(filePath, json, Encoding.UTF8);
            }
            catch { }
        }
    }
}
