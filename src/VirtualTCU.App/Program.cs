using System;
using System.IO;
using VirtualTCU.Core;

namespace VirtualTCU.App
{
    public static class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            string configDir = Path.Combine(appData, "VirtualTCU", "config");
            string logDir = Path.Combine(localAppData, "VirtualTCU", "logs");
            Directory.CreateDirectory(configDir);
            Directory.CreateDirectory(logDir);

            string settingsPath = Path.Combine(configDir, "virtualtcu.settings.json");

            bool dryRun = false;
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (string.Equals(args[i], "--dry-run", StringComparison.OrdinalIgnoreCase))
                        dryRun = true;
                }
            }

            // Always start DISARMED; live SendInput is only enabled after explicit LB+RB ARM gesture.
            TcuConfig cfg = dryRun ? TcuConfig.CreateSafeDefault() : TcuConfig.CreateLiveDefault();
            DashboardWindow.LaunchApp(cfg, logDir, settingsPath);
        }
    }
}
