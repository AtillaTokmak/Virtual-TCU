using System;
using System.Threading;

namespace VirtualTCU.App
{
    public enum OverlayHealthStatus
    {
        Healthy,
        TelemetryUpdatingOverlayStalled,
        TelemetryStoppedUpdating,
        OverlayWindowStateLost
    }

    public sealed class OverlayHealthSnapshot
    {
        public OverlayHealthStatus Status { get; set; }
        public long TelemetryLoopCount { get; set; }
        public long TelemetryFreshChangeCount { get; set; }
        public long UiRenderCount { get; set; }
        public long TelemetryFreshnessAgeMs { get; set; }
        public long TimeSinceLastUiRenderMs { get; set; }
        public bool WindowStylesIntact { get; set; }
        public bool WindowVisible { get; set; }
        public string Detail { get; set; }
    }

    /// <summary>
    /// Single-slot coalescing gate for cross-thread UI dispatching.
    /// Guarantees at most ONE pending UI update is queued at any time, preventing unbounded Dispatcher queues.
    /// </summary>
    public sealed class CoalescedUiGate
    {
        private int _pending;
        public long EnqueuedCount { get; private set; }
        public long CoalescedDroppedCount { get; private set; }
        public long CompletedCount { get; private set; }

        public bool TryAcquireSlot()
        {
            if (Interlocked.CompareExchange(ref _pending, 1, 0) == 0)
            {
                EnqueuedCount++;
                return true;
            }
            CoalescedDroppedCount++;
            return false;
        }

        public void CompleteSlot()
        {
            CompletedCount++;
            Interlocked.Exchange(ref _pending, 0);
        }

        public bool IsPending { get { return Volatile.Read(ref _pending) == 1; } }
    }

    /// <summary>
    /// Pure visibility policy for the optional in-game HUD overlay.
    /// Overlay visibility NEVER affects controller arming state.
    /// </summary>
    public static class HudVisibilityPolicy
    {
        public static bool ShouldOverlayBeVisible(bool hudEnabled, bool isEts2Foreground)
        {
            return hudEnabled && isEts2Foreground;
        }
    }

    public enum FreezeRootCause
    {
        Healthy,
        TelemetryStopped,
        UiThreadBlocked,
        RenderCompositionStalled,
        ForegroundMonitoringStalled
    }

    public sealed class RuntimePerfMetrics
    {
        public double TelemetryPollDurationMs { get; set; }
        public double ForegroundCheckDurationMs { get; set; }
        public double ControllerTickDurationMs { get; set; }
        public double UiDispatcherLatencyMs { get; set; }
        public double UiRefreshHz { get; set; }
        public long MissedUiIntervals { get; set; }
        public FreezeRootCause Diagnosis { get; set; }
    }

    /// <summary>
    /// Classifies intermittent freeze symptoms into 4 mutually distinct root causes.
    /// </summary>
    public static class FreezeDiagnosticsClassifier
    {
        public static FreezeRootCause Classify(
            long telemetryFreshnessAgeMs,
            int staleThresholdMs,
            double foregroundCheckDurationMs,
            double uiDispatcherLatencyMs,
            long timeSinceLastRenderMs,
            int renderStallThresholdMs)
        {
            if (foregroundCheckDurationMs > 150.0)
                return FreezeRootCause.ForegroundMonitoringStalled;
            if (uiDispatcherLatencyMs > 150.0)
                return FreezeRootCause.UiThreadBlocked;
            if (telemetryFreshnessAgeMs > staleThresholdMs)
                return FreezeRootCause.TelemetryStopped;
            if (timeSinceLastRenderMs > renderStallThresholdMs)
                return FreezeRootCause.RenderCompositionStalled;
            return FreezeRootCause.Healthy;
        }
    }

    /// <summary>
    /// Diff-only WPF property helpers to avoid redundant layout/render invalidations.
    /// </summary>
    public static class UiDiffHelper
    {
        public static void SetText(System.Windows.Controls.TextBlock tb, string text)
        {
            if (tb != null && !string.Equals(tb.Text, text, StringComparison.Ordinal))
                tb.Text = text;
        }

        public static void SetBg(System.Windows.Controls.Border border, System.Windows.Media.Brush brush)
        {
            if (border != null && !ReferenceEquals(border.Background, brush))
                border.Background = brush;
        }

        public static void SetFg(System.Windows.Controls.TextBlock tb, System.Windows.Media.Brush brush)
        {
            if (tb != null && !ReferenceEquals(tb.Foreground, brush))
                tb.Foreground = brush;
        }

        public static void SetBar(System.Windows.Controls.ProgressBar bar, double value, System.Windows.Media.Brush fg = null)
        {
            if (bar == null) return;
            if (Math.Abs(bar.Value - value) >= 0.4)
                bar.Value = value;
            if (fg != null && !ReferenceEquals(bar.Foreground, fg))
                bar.Foreground = fg;
        }
    }

    /// <summary>
    /// Independently testable diagnostic evaluator that distinguishes:
    /// 1) Telemetry updating while overlay stopped rendering
    /// 2) Telemetry itself stopped updating
    /// 3) Overlay lost expected Win32 window state (Topmost / NoActivate / Transparent / Visible)
    /// </summary>
    public static class OverlayHealthEvaluator
    {
        public const long WS_EX_TOPMOST = 0x00000008;

        public static bool AreRequiredOverlayStylesPresent(long exStyle, long requiredMask)
        {
            return (exStyle & requiredMask) == requiredMask;
        }

        public static OverlayHealthSnapshot Evaluate(
            long telemetryLoopCount,
            long telemetryFreshChangeCount,
            long telemetryFreshnessAgeMs,
            int staleThresholdMs,
            long uiRenderCount,
            long timeSinceLastUiRenderMs,
            int renderStallThresholdMs,
            bool windowStylesIntact,
            bool windowVisible)
        {
            OverlayHealthSnapshot snap = new OverlayHealthSnapshot
            {
                TelemetryLoopCount = telemetryLoopCount,
                TelemetryFreshChangeCount = telemetryFreshChangeCount,
                UiRenderCount = uiRenderCount,
                TelemetryFreshnessAgeMs = telemetryFreshnessAgeMs,
                TimeSinceLastUiRenderMs = timeSinceLastUiRenderMs,
                WindowStylesIntact = windowStylesIntact,
                WindowVisible = windowVisible
            };

            if (!windowVisible || !windowStylesIntact)
            {
                snap.Status = OverlayHealthStatus.OverlayWindowStateLost;
                snap.Detail = string.Format("visible={0} stylesIntact={1}", windowVisible, windowStylesIntact);
                return snap;
            }

            bool telemetryFresh = telemetryFreshnessAgeMs <= staleThresholdMs;
            bool uiStalled = timeSinceLastUiRenderMs > renderStallThresholdMs;

            if (telemetryFresh && uiStalled)
            {
                snap.Status = OverlayHealthStatus.TelemetryUpdatingOverlayStalled;
                snap.Detail = string.Format("telemetryFreshAge={0}ms but uiRenderAge={1}ms (telLoops={2}, uiRenders={3})",
                    telemetryFreshnessAgeMs, timeSinceLastUiRenderMs, telemetryLoopCount, uiRenderCount);
                return snap;
            }

            if (!telemetryFresh)
            {
                snap.Status = OverlayHealthStatus.TelemetryStoppedUpdating;
                snap.Detail = string.Format("telemetryFreshAge={0}ms > {1}ms (uiRenders={2})",
                    telemetryFreshnessAgeMs, staleThresholdMs, uiRenderCount);
                return snap;
            }

            snap.Status = OverlayHealthStatus.Healthy;
            snap.Detail = string.Format("telAge={0}ms uiRenderAge={1}ms telLoops={2} uiRenders={3}",
                telemetryFreshnessAgeMs, timeSinceLastUiRenderMs, telemetryLoopCount, uiRenderCount);
            return snap;
        }
    }
}
