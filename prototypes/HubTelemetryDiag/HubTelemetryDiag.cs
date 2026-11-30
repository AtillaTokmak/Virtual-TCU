using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace VirtualTcu.HubTelemetryDiag
{
    public static class Program
    {
        private const string SnapshotUrl = "http://127.0.0.1:38471/snapshot";
        private const string StreamUrl = "http://127.0.0.1:38471/stream";

        public static int Main(string[] args)
        {
            string mode = "snapshot";
            int durationSec = 8;

            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "--freshness", StringComparison.OrdinalIgnoreCase))
                    mode = "freshness";
                else if (string.Equals(args[i], "--stream", StringComparison.OrdinalIgnoreCase))
                    mode = "stream";
                else if (string.Equals(args[i], "--duration", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    durationSec = int.Parse(args[i + 1]);
            }

            Console.WriteLine("=== Virtual TCU Phase 2: Read-Only SCS Telemetry Hub Diagnostic ===");
            Console.WriteLine("Timestamp (UTC): " + DateTime.UtcNow.ToString("O"));
            Console.WriteLine("Mode: " + mode + " (READ-ONLY — zero input sent to ETS2)");
            Console.WriteLine();

            try
            {
                if (mode == "snapshot")
                    return RunSnapshotTest();
                if (mode == "freshness")
                    return RunFreshnessTest(durationSec);
                if (mode == "stream")
                    return RunStreamTest(durationSec);
            }
            catch (WebException wex)
            {
                Console.WriteLine("CONNECTION ERROR: " + wex.Message);
                Console.WriteLine("Ensure normal ETS2 single-player is running and scs_telemetry_hub.dll loaded in game.log.txt.");
                return 2;
            }
            catch (Exception ex)
            {
                Console.WriteLine("ERROR: " + ex.GetType().Name + ": " + ex.Message);
                return 3;
            }
            return 0;
        }

        private static string HttpGet(string url, out double latencyMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = 2000;
            req.ReadWriteTimeout = 2000;
            req.KeepAlive = true;
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                string body = sr.ReadToEnd();
                latencyMs = sw.Elapsed.TotalMilliseconds;
                return body;
            }
        }

        private static int RunSnapshotTest()
        {
            List<double> latencies = new List<double>();
            string lastBody = "";
            for (int i = 0; i < 20; i++)
            {
                double ms;
                lastBody = HttpGet(SnapshotUrl, out ms);
                latencies.Add(ms);
                Thread.Sleep(25);
            }

            latencies.Sort();
            double min = latencies[0];
            double median = latencies[latencies.Count / 2];
            double p95 = latencies[(int)Math.Min(latencies.Count - 1, Math.Ceiling(latencies.Count * 0.95) - 1)];
            double max = latencies[latencies.Count - 1];

            Console.WriteLine(string.Format(
                "[1] HTTP GET /snapshot Latency (20 requests): Min={0:F2} ms | Median={1:F2} ms | P95={2:F2} ms | Max={3:F2} ms | PayloadBytes={4}",
                min, median, p95, max, Encoding.UTF8.GetByteCount(lastBody)));
            Console.WriteLine();
            Console.WriteLine("[2] Extracted Telemetry Fields:");
            PrintField(lastBody, "game", true);
            PrintField(lastBody, "brand", true);
            PrintField(lastBody, "name", true);
            PrintField(lastBody, "shifter_type", true);
            PrintField(lastBody, "rpm_limit", false);
            PrintField(lastBody, "forward_gear_count", false);
            PrintField(lastBody, "reverse_gear_count", false);
            PrintField(lastBody, "engine_rpm", false);
            PrintField(lastBody, "speed_mps", false);
            PrintField(lastBody, "engine_gear", false);
            PrintField(lastBody, "displayed_gear", false);
            PrintField(lastBody, "engine_enabled", false);
            PrintField(lastBody, "electric_enabled", false);
            PrintField(lastBody, "game_paused", false);
            PrintField(lastBody, "cruise_control_mps", false);
            PrintField(lastBody, "motor_brake", false);
            PrintField(lastBody, "retarder_level", false);
            PrintField(lastBody, "cargo_mass_kg", false);
            return 0;
        }

        private static int RunFreshnessTest(int durationSec)
        {
            Console.WriteLine(string.Format(
                "[Freshness] Polling /snapshot at ~50 Hz for {0}s (separating HTTP latency from actual payload changes)...",
                durationSec));
            Console.WriteLine("  TIP: Rev engine or drive slightly so engine_rpm/speed_mps actively change.");

            int totalPolls = 0;
            int payloadChanges = 0;
            int rpmChanges = 0;
            int speedChanges = 0;
            int gearChanges = 0;
            bool anyEngineEnabled = false;
            bool anyPaused = false;
            double minRpm = double.MaxValue, maxRpm = double.MinValue;
            double minSpeed = double.MaxValue, maxSpeed = double.MinValue;
            HashSet<string> gearsSeen = new HashSet<string>();
            string prevBody = null;
            string prevRpm = null;
            string prevSpeed = null;
            string prevGear = null;
            List<double> httpLatencies = new List<double>();
            List<double> changeIntervalsMs = new List<double>();

            Stopwatch total = Stopwatch.StartNew();
            Stopwatch sinceChange = Stopwatch.StartNew();

            while (total.ElapsedMilliseconds < durationSec * 1000)
            {
                double latMs;
                string body = HttpGet(SnapshotUrl, out latMs);
                httpLatencies.Add(latMs);
                totalPolls++;

                string curRpm = ExtractField(body, "engine_rpm", false);
                string curSpeed = ExtractField(body, "speed_mps", false);
                string curGear = ExtractField(body, "engine_gear", false);
                string curEng = ExtractField(body, "engine_enabled", false);
                string curPaused = ExtractField(body, "game_paused", false);

                if (string.Equals(curEng, "true", StringComparison.OrdinalIgnoreCase)) anyEngineEnabled = true;
                if (string.Equals(curPaused, "true", StringComparison.OrdinalIgnoreCase)) anyPaused = true;
                double rpmVal;
                if (double.TryParse(curRpm, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out rpmVal))
                {
                    if (rpmVal < minRpm) minRpm = rpmVal;
                    if (rpmVal > maxRpm) maxRpm = rpmVal;
                }
                double spdVal;
                if (double.TryParse(curSpeed, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out spdVal))
                {
                    if (spdVal < minSpeed) minSpeed = spdVal;
                    if (spdVal > maxSpeed) maxSpeed = spdVal;
                }
                if (curGear != "<NOT_FOUND>") gearsSeen.Add(curGear);

                if (prevBody != null && !string.Equals(body, prevBody, StringComparison.Ordinal))
                {
                    payloadChanges++;
                    changeIntervalsMs.Add(sinceChange.Elapsed.TotalMilliseconds);
                    sinceChange.Restart();
                }
                if (prevRpm != null && !string.Equals(curRpm, prevRpm, StringComparison.Ordinal)) rpmChanges++;
                if (prevSpeed != null && !string.Equals(curSpeed, prevSpeed, StringComparison.Ordinal)) speedChanges++;
                if (prevGear != null && !string.Equals(curGear, prevGear, StringComparison.Ordinal)) gearChanges++;

                prevBody = body;
                prevRpm = curRpm;
                prevSpeed = curSpeed;
                prevGear = curGear;

                int sleepMs = Math.Max(1, 20 - (int)latMs);
                Thread.Sleep(sleepMs);
            }

            httpLatencies.Sort();
            double medLat = httpLatencies[httpLatencies.Count / 2];
            double p95Lat = httpLatencies[(int)Math.Min(httpLatencies.Count - 1, Math.Ceiling(httpLatencies.Count * 0.95) - 1)];

            Console.WriteLine(string.Format(
                "  HTTP Poll Rate: {0} reqs in {1}s ({2:F1} Hz) | HTTP Latency Median={3:F2} ms, P95={4:F2} ms",
                totalPolls, durationSec, totalPolls / (double)durationSec, medLat, p95Lat));
            Console.WriteLine(string.Format(
                "  Source Freshness: PayloadChanges={0} ({1:F1} Hz) | RPMChanges={2} ({3:F1} Hz) | SpeedChanges={4} ({5:F1} Hz) | GearChanges={6}",
                payloadChanges, payloadChanges / (double)durationSec,
                rpmChanges, rpmChanges / (double)durationSec,
                speedChanges, speedChanges / (double)durationSec,
                gearChanges));
            Console.WriteLine(string.Format(
                "  Live Vehicle State: engine_enabled_seen={0} | game_paused_seen={1} | RPM=[{2:F1}..{3:F1}] | SpeedMps=[{4:F2}..{5:F2}] | GearsSeen=[{6}]",
                anyEngineEnabled, anyPaused,
                minRpm == double.MaxValue ? 0 : minRpm, maxRpm == double.MinValue ? 0 : maxRpm,
                minSpeed == double.MaxValue ? 0 : minSpeed, maxSpeed == double.MinValue ? 0 : maxSpeed,
                string.Join(",", gearsSeen)));

            if (changeIntervalsMs.Count > 0)
            {
                changeIntervalsMs.Sort();
                double medGap = changeIntervalsMs[changeIntervalsMs.Count / 2];
                double maxGap = changeIntervalsMs[changeIntervalsMs.Count - 1];
                Console.WriteLine(string.Format(
                    "  Inter-Change Gap: Min={0:F1} ms | Median={1:F1} ms | Max={2:F1} ms",
                    changeIntervalsMs[0], medGap, maxGap));
            }
            return 0;
        }

        private static int RunStreamTest(int durationSec)
        {
            Console.WriteLine(string.Format("[SSE /stream] Subscribing to {0} for {1}s...", StreamUrl, durationSec));
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(StreamUrl);
            req.Method = "GET";
            req.Timeout = 5000;
            req.ReadWriteTimeout = 6000;

            int snapshotEvents = 0;
            int otherEvents = 0;
            int keepalives = 0;
            List<double> intervalsMs = new List<double>();
            Stopwatch total = Stopwatch.StartNew();
            Stopwatch sinceEvent = Stopwatch.StartNew();
            bool gotFirst = false;

            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                while (total.ElapsedMilliseconds < durationSec * 1000)
                {
                    string line = sr.ReadLine();
                    if (line == null) break;
                    if (line.StartsWith(":", StringComparison.Ordinal))
                    {
                        keepalives++;
                    }
                    else if (line.StartsWith("data:", StringComparison.Ordinal))
                    {
                        if (gotFirst)
                        {
                            intervalsMs.Add(sinceEvent.Elapsed.TotalMilliseconds);
                        }
                        sinceEvent.Restart();
                        gotFirst = true;

                        if (line.IndexOf("\"type\":\"snapshot\"", StringComparison.Ordinal) >= 0)
                            snapshotEvents++;
                        else
                            otherEvents++;
                    }
                }
            }

            double elapsed = Math.Max(0.001, total.Elapsed.TotalSeconds);
            Console.WriteLine(string.Format(
                "  Elapsed={0:F2}s | SnapshotEvents={1} ({2:F2} Hz) | OtherEvents={3} | Keepalives={4}",
                elapsed, snapshotEvents, snapshotEvents / elapsed, otherEvents, keepalives));

            if (intervalsMs.Count > 0)
            {
                intervalsMs.Sort();
                double med = intervalsMs[intervalsMs.Count / 2];
                Console.WriteLine(string.Format(
                    "  SSE Inter-Event Interval: Min={0:F1} ms | Median={1:F1} ms | Max={2:F1} ms",
                    intervalsMs[0], med, intervalsMs[intervalsMs.Count - 1]));
            }
            return 0;
        }

        private static string ExtractField(string json, string key, bool isString)
        {
            string pattern = isString
                ? "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"([^\"]*)\""
                : "\"" + Regex.Escape(key) + "\"\\s*:\\s*([^,}\\]]+)";
            Match m = Regex.Match(json, pattern);
            return m.Success ? m.Groups[1].Value.Trim() : "<NOT_FOUND>";
        }

        private static void PrintField(string json, string key, bool isString)
        {
            Console.WriteLine(string.Format("  {0,-22} = {1}", key, ExtractField(json, key, isString)));
        }
    }
}
