using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using VirtualTCU.Core;

namespace VirtualTCU.Telemetry
{
    /// <summary>
    /// Dedicated loopback HTTP telemetry reader for SCS Telemetry Hub (/snapshot).
    /// Tracks true payload freshness separately from HTTP polling cadence.
    /// </summary>
    public sealed class HttpTelemetryReader
    {
        private readonly string _endpointUrl;
        private readonly int _timeoutMs;
        private string _lastRawJson;
        private long _lastFreshChangeMs;

        public HttpTelemetryReader(string endpointUrl, int timeoutMs = 500)
        {
            _endpointUrl = string.IsNullOrWhiteSpace(endpointUrl)
                ? "http://127.0.0.1:38471/snapshot"
                : endpointUrl;
            _timeoutMs = timeoutMs;
        }

        public TelemetrySnapshot Poll(long nowMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(_endpointUrl);
                req.Method = "GET";
                req.Proxy = null; // Critical: bypass Windows WPAD auto-proxy lookup stalls on loopback
                req.Timeout = _timeoutMs;
                req.ReadWriteTimeout = _timeoutMs;
                req.KeepAlive = true;
                req.ServicePoint.UseNagleAlgorithm = false;

                string body;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    body = sr.ReadToEnd();
                }

                double latencyMs = sw.Elapsed.TotalMilliseconds;
                TelemetrySnapshot snap;
                if (!HubTelemetryParser.TryParseSnapshot(body, nowMs, out snap))
                {
                    return new TelemetrySnapshot
                    {
                        IsConnected = false,
                        ReceivedTimestampMs = nowMs,
                        LastFreshChangeTimestampMs = _lastFreshChangeMs,
                        HttpLatencyMs = latencyMs
                    };
                }

                if (!string.Equals(body, _lastRawJson, StringComparison.Ordinal))
                {
                    _lastRawJson = body;
                    _lastFreshChangeMs = nowMs;
                }
                else if (_lastFreshChangeMs == 0 || snap.GamePaused)
                {
                    // When ETS2 is explicitly paused (e.g. in menu/background), keep freshness anchored
                    // so HTTP-connected paused telemetry is reported as Paused rather than falsely Stale.
                    _lastFreshChangeMs = nowMs;
                }

                snap.HttpLatencyMs = latencyMs;
                snap.LastFreshChangeTimestampMs = _lastFreshChangeMs;
                return snap;
            }
            catch
            {
                return new TelemetrySnapshot
                {
                    IsConnected = false,
                    ReceivedTimestampMs = nowMs,
                    LastFreshChangeTimestampMs = _lastFreshChangeMs,
                    HttpLatencyMs = sw.Elapsed.TotalMilliseconds
                };
            }
        }
    }
}
