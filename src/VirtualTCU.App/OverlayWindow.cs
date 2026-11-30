using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using VirtualTCU.Core;

namespace VirtualTCU.App
{
    /// <summary>
    /// Compact, Trucky-inspired non-activating, click-through WPF overlay for ETS2.
    /// Uses SoftwareOnly WPF rendering + coalesced single-slot UI dispatching so updates
    /// never stall behind ETS2's DX11 GPU presentation queue or accumulate an unbounded queue.
    /// </summary>
    public sealed class OverlayWindow : Window
    {
        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TOPMOST = 0x00000008;
        public const int WS_EX_TRANSPARENT = 0x00000020;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WM_MOUSEACTIVATE = 0x0021;
        private const int MA_NOACTIVATE = 3;

        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private const uint SWP_NOOWNERZORDER = 0x0200;
        private const int SW_HIDE = 0;
        private const int SW_SHOWNOACTIVATE = 4;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
        private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        // Pre-frozen brushes to prevent per-frame WPF MIL resource churn
        private static readonly SolidColorBrush BrushCardBg = Freeze(new SolidColorBrush(Color.FromArgb(215, 16, 20, 28)));
        private static readonly SolidColorBrush BrushCardBorder = Freeze(new SolidColorBrush(Color.FromArgb(180, 70, 88, 115)));
        private static readonly SolidColorBrush BrushTitle = Freeze(new SolidColorBrush(Color.FromRgb(175, 200, 230)));
        private static readonly SolidColorBrush BrushBoxBg = Freeze(new SolidColorBrush(Color.FromRgb(26, 33, 46)));
        private static readonly SolidColorBrush BrushBarBg = Freeze(new SolidColorBrush(Color.FromRgb(36, 44, 58)));
        private static readonly SolidColorBrush BrushArmed = Freeze(new SolidColorBrush(Color.FromRgb(22, 163, 74)));
        private static readonly SolidColorBrush BrushDisarmed = Freeze(new SolidColorBrush(Color.FromRgb(71, 85, 105)));
        private static readonly SolidColorBrush BrushTelemetryOnly = Freeze(new SolidColorBrush(Color.FromRgb(30, 58, 95)));
        private static readonly SolidColorBrush BrushDryRun = Freeze(new SolidColorBrush(Color.FromRgb(180, 110, 10)));
        private static readonly SolidColorBrush BrushLive = Freeze(new SolidColorBrush(Color.FromRgb(185, 28, 28)));

        private static SolidColorBrush Freeze(SolidColorBrush b)
        {
            b.Freeze();
            return b;
        }

        private readonly VirtualTcuController _controller;
        private readonly CoalescedUiGate _uiGate = new CoalescedUiGate();
        private readonly DispatcherTimer _watchdogTimer;
        private readonly Stopwatch _renderClock = Stopwatch.StartNew();

        private IntPtr _hwnd;
        private long _uiRenderCount;
        private long _lastUiRenderMs;
        private OverlayHealthStatus _lastLoggedHealth = OverlayHealthStatus.Healthy;

        private Border _armPill;
        private TextBlock _armPillText;
        private Border _livePill;
        private TextBlock _livePillText;
        private TextBlock _gearText;
        private TextBlock _modeText;
        private TextBlock _rpmText;
        private ProgressBar _rpmBar;
        private TextBlock _telemetryText;
        private TextBlock _subStatusText;

        public OverlayWindow(VirtualTcuController controller)
        {
            if (controller == null) throw new ArgumentNullException("controller");
            _controller = controller;

            Title = "Virtual TCU Overlay";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            IsHitTestVisible = false;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;

            Left = _controller.Config.OverlayLeft;
            Top = _controller.Config.OverlayTop;
            Opacity = Math.Max(0.25, Math.Min(1.0, _controller.Config.OverlayOpacity));

            Content = BuildCompactCard();

            SourceInitialized += OnSourceInitialized;
            Closed += (s, e) =>
            {
                _controller.SnapshotPublished -= OnBackgroundSnapshotPublished;
                _watchdogTimer.Stop();
                if (_controller.OverlayHwnd == _hwnd)
                    _controller.OverlayHwnd = IntPtr.Zero;
            };

            // Event-driven coalesced UI dispatch from background telemetry thread
            _controller.SnapshotPublished += OnBackgroundSnapshotPublished;

            // Lightweight 1 Hz health + non-activating topmost watchdog (DispatcherPriority.Normal, never Background)
            _watchdogTimer = new DispatcherTimer(DispatcherPriority.Normal)
            {
                Interval = TimeSpan.FromMilliseconds(1000)
            };
            _watchdogTimer.Tick += (s, e) => RunHealthWatchdog();
            _watchdogTimer.Start();
        }

        public static long ComputeRequiredExStyle(long currentExStyle)
        {
            return currentExStyle | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        }

        private void OnBackgroundSnapshotPublished()
        {
            // Skip dispatching when hidden, and cap to ~20 Hz (48 ms) with single-slot coalescing
            if (!_isShownNoActivate)
                return;
            if (_renderClock.ElapsedMilliseconds - _lastUiRenderMs < 48)
                return;
            if (!_uiGate.TryAcquireSlot())
                return;

            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                try
                {
                    if (_isShownNoActivate)
                        RefreshOverlay();
                }
                finally
                {
                    _uiGate.CompleteSlot();
                }
            }));
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            _controller.OverlayHwnd = _hwnd;

            long exStyle = GetWindowLongPtr64(_hwnd, GWL_EXSTYLE).ToInt64();
            long newStyle = ComputeRequiredExStyle(exStyle);
            SetWindowLongPtr64(_hwnd, GWL_EXSTYLE, new IntPtr(newStyle));

            // Re-assert HWND_TOPMOST without activating
            SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0,
                SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_SHOWWINDOW);

            HwndSource src = HwndSource.FromHwnd(_hwnd);
            if (src != null)
            {
                // Critical fix: force SoftwareOnly rendering so WPF does not stall on D3D9ex vs ETS2 DX11 swapchain
                if (src.CompositionTarget != null)
                    src.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
                src.AddHook(WndProcHook);
            }

            _controller.LogDiagnostic("overlay_init",
                string.Format("hwnd=0x{0:X} renderMode=SoftwareOnly exStyle=0x{1:X}", _hwnd.ToInt64(), newStyle));
        }

        private void RunHealthWatchdog()
        {
            DashboardSnapshot snap = _controller.LatestSnapshot;
            if (snap == null || _hwnd == IntPtr.Zero) return;

            long currentEx = GetWindowLongPtr64(_hwnd, GWL_EXSTYLE).ToInt64();
            long requiredMask = WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_TOPMOST;
            bool stylesIntact = OverlayHealthEvaluator.AreRequiredOverlayStylesPresent(currentEx, requiredMask);

            // Re-assert non-activating topmost if DX11 game focus change demoted Z-order
            if ((currentEx & WS_EX_TOPMOST) == 0)
            {
                SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0,
                    SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
            }

            long renderAgeMs = (_uiRenderCount > 0) ? (_renderClock.ElapsedMilliseconds - _lastUiRenderMs) : _renderClock.ElapsedMilliseconds;
            OverlayHealthSnapshot health = OverlayHealthEvaluator.Evaluate(
                snap.TelemetryLoopCount,
                snap.TelemetryFreshChangeCount,
                snap.TelemetryFreshnessMs,
                _controller.Config.TelemetryStaleTimeoutMs,
                _uiRenderCount,
                renderAgeMs,
                renderStallThresholdMs: 1200,
                windowStylesIntact: stylesIntact,
                windowVisible: IsVisible);

            if (health.Status != _lastLoggedHealth)
            {
                _lastLoggedHealth = health.Status;
                _controller.LogDiagnostic("overlay_health",
                    string.Format("status={0} {1} coalescedDropped={2}", health.Status, health.Detail, _uiGate.CoalescedDroppedCount));
            }
        }

        private static IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_MOUSEACTIVATE)
            {
                handled = true;
                return new IntPtr(MA_NOACTIVATE);
            }
            return IntPtr.Zero;
        }

        private UIElement BuildCompactCard()
        {
            Border card = new Border
            {
                Background = BrushCardBg,
                BorderBrush = BrushCardBorder,
                BorderThickness = new Thickness(1.2),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 7, 10, 7),
                Width = 278
            };

            StackPanel root = new StackPanel();

            // Row 1: VIRTUAL TCU | ARMED/DISARMED | LIVE/TELEMETRY ONLY
            Grid header = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock title = new TextBlock
            {
                Text = "VIRTUAL TCU",
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Foreground = BrushTitle,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(title, 0);
            header.Children.Add(title);

            _armPill = new Border { CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(4, 0, 4, 0), Background = BrushDisarmed };
            _armPillText = new TextBlock { Text = "DISARMED", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
            _armPill.Child = _armPillText;
            Grid.SetColumn(_armPill, 1);
            header.Children.Add(_armPill);

            _livePill = new Border { CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 2, 6, 2), Background = BrushTelemetryOnly };
            _livePillText = new TextBlock { Text = "TELEMETRY ONLY", FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
            _livePill.Child = _livePillText;
            Grid.SetColumn(_livePill, 2);
            header.Children.Add(_livePill);

            root.Children.Add(header);

            // Row 2: Actual Gear | Mode | RPM
            Grid body = new Grid { Margin = new Thickness(0, 0, 0, 5) };
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Border gearBg = new Border { Background = BrushBoxBg, CornerRadius = new CornerRadius(5), Padding = new Thickness(4, 1, 4, 2), Margin = new Thickness(0, 0, 6, 0) };
            StackPanel gearStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            gearStack.Children.Add(new TextBlock { Text = "GEAR", FontSize = 8, Foreground = Brushes.Gray, HorizontalAlignment = HorizontalAlignment.Center });
            _gearText = new TextBlock { Text = "N", FontSize = 24, FontWeight = FontWeights.Bold, Foreground = Brushes.Cyan, HorizontalAlignment = HorizontalAlignment.Center };
            gearStack.Children.Add(_gearText);
            gearBg.Child = gearStack;
            Grid.SetColumn(gearBg, 0);
            body.Children.Add(gearBg);

            Border modeBg = new Border { Background = BrushBoxBg, CornerRadius = new CornerRadius(5), Padding = new Thickness(4, 1, 4, 2), Margin = new Thickness(0, 0, 8, 0) };
            StackPanel modeStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            modeStack.Children.Add(new TextBlock { Text = "MODE", FontSize = 8, Foreground = Brushes.Gray, HorizontalAlignment = HorizontalAlignment.Center });
            _modeText = new TextBlock { Text = "M", FontSize = 22, FontWeight = FontWeights.Bold, Foreground = Brushes.Orange, HorizontalAlignment = HorizontalAlignment.Center };
            modeStack.Children.Add(_modeText);
            modeBg.Child = modeStack;
            Grid.SetColumn(modeBg, 1);
            body.Children.Add(modeBg);

            StackPanel rpmStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            _rpmText = new TextBlock { Text = "0 RPM", FontSize = 14, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
            _rpmBar = new ProgressBar { Height = 8, Minimum = 0, Maximum = 100, Value = 0, Margin = new Thickness(0, 4, 0, 0), Foreground = Brushes.LimeGreen, Background = BrushBarBg };
            rpmStack.Children.Add(_rpmText);
            rpmStack.Children.Add(_rpmBar);
            Grid.SetColumn(rpmStack, 2);
            body.Children.Add(rpmStack);

            root.Children.Add(body);

            // Row 3: Telemetry Status & Sub-Status
            Grid footer = new Grid();
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _telemetryText = new TextBlock { Text = "TEL: OFFLINE", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = Brushes.OrangeRed };
            Grid.SetColumn(_telemetryText, 0);
            footer.Children.Add(_telemetryText);

            _subStatusText = new TextBlock { Text = "Hold LB+RB 0.5s to ARM | F12 DISARM", FontSize = 10, Foreground = Brushes.LightGray, HorizontalAlignment = HorizontalAlignment.Right, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(_subStatusText, 1);
            footer.Children.Add(_subStatusText);

            root.Children.Add(footer);
            card.Child = root;
            return card;
        }

        private void RefreshOverlay()
        {
            DashboardSnapshot snap = _controller.LatestSnapshot;
            if (snap == null) return;

            TelemetrySnapshot tel = snap.Telemetry;
            TcuTickResult tcu = snap.Tcu;

            UiDiffHelper.SetBg(_armPill, tcu.IsArmed ? BrushArmed : BrushDisarmed);
            UiDiffHelper.SetText(_armPillText, tcu.IsArmed ? "ARMED" : "DISARMED");

            if (!tcu.IsArmed)
            {
                UiDiffHelper.SetBg(_livePill, BrushTelemetryOnly);
                UiDiffHelper.SetText(_livePillText, "TELEMETRY ONLY");
            }
            else if (snap.IsDryRun)
            {
                UiDiffHelper.SetBg(_livePill, BrushDryRun);
                UiDiffHelper.SetText(_livePillText, "DRY-RUN");
            }
            else
            {
                UiDiffHelper.SetBg(_livePill, BrushLive);
                UiDiffHelper.SetText(_livePillText, "LIVE");
            }

            UiDiffHelper.SetText(_gearText, tel.EngineGear == 0 ? "N" : (tel.EngineGear < 0 ? (tel.EngineGear == -1 ? "R" : "R" + (-tel.EngineGear)) : tel.EngineGear.ToString()));
            UiDiffHelper.SetText(_modeText, tcu.Mode.ToString());

            UiDiffHelper.SetText(_rpmText, string.Format("{0:F0} RPM", tel.EngineRpm));
            float rpmPct = (tel.RpmLimit > 100f) ? Math.Min(100f, Math.Max(0f, (tel.EngineRpm / tel.RpmLimit) * 100f)) : 0f;
            UiDiffHelper.SetBar(_rpmBar, rpmPct, rpmPct > 88f ? Brushes.OrangeRed : (rpmPct > 72f ? Brushes.Gold : Brushes.LimeGreen));

            if (!tel.IsConnected)
            {
                UiDiffHelper.SetText(_telemetryText, "TEL: OFFLINE");
                UiDiffHelper.SetFg(_telemetryText, Brushes.OrangeRed);
            }
            else if (tel.GamePaused)
            {
                UiDiffHelper.SetText(_telemetryText, "TEL: PAUSED");
                UiDiffHelper.SetFg(_telemetryText, Brushes.Gold);
            }
            else if (snap.TelemetryFreshnessMs > _controller.Config.TelemetryStaleTimeoutMs)
            {
                UiDiffHelper.SetText(_telemetryText, "TEL: STALE");
                UiDiffHelper.SetFg(_telemetryText, Brushes.Orange);
            }
            else
            {
                UiDiffHelper.SetText(_telemetryText, "TEL: OK");
                UiDiffHelper.SetFg(_telemetryText, Brushes.LimeGreen);
            }

            if (tcu.ArmGestureInProgress)
            {
                UiDiffHelper.SetText(_subStatusText, string.Format("ARMING... {0}/{1} ms", tcu.ArmGestureHoldElapsedMs, tcu.ArmGestureHoldRequiredMs));
                UiDiffHelper.SetFg(_subStatusText, Brushes.LimeGreen);
            }
            else if (!string.IsNullOrEmpty(tcu.PendingTransition) && tcu.PendingTransition != "None")
            {
                UiDiffHelper.SetText(_subStatusText, "SHIFT: " + tcu.PendingTransition);
                UiDiffHelper.SetFg(_subStatusText, Brushes.Cyan);
            }
            else if (!tcu.IsArmed && !string.IsNullOrEmpty(tcu.LastDisarmReason))
            {
                UiDiffHelper.SetText(_subStatusText, tcu.LastDisarmReason);
                UiDiffHelper.SetFg(_subStatusText, Brushes.LightSalmon);
            }
            else
            {
                UiDiffHelper.SetText(_subStatusText, "F12: DISARM");
                UiDiffHelper.SetFg(_subStatusText, Brushes.LightGray);
            }

            _uiRenderCount++;
            _lastUiRenderMs = _renderClock.ElapsedMilliseconds;
        }

        private bool _isShownNoActivate;

        /// <summary>
        /// Shows the overlay without activating or stealing keyboard focus from ETS2.
        /// </summary>
        public void ShowNoActivate()
        {
            if (!_isShownNoActivate)
            {
                if (_hwnd == IntPtr.Zero)
                {
                    Show(); // ShowActivated=false + WS_EX_NOACTIVATE applied on SourceInitialized
                }
                else
                {
                    ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
                    SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0,
                        SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_SHOWWINDOW);
                }
                _isShownNoActivate = true;
                RefreshOverlay();
            }
        }

        /// <summary>
        /// Hides the overlay without touching focus or controller arming state.
        /// </summary>
        public void HideNoActivate()
        {
            if (_isShownNoActivate && _hwnd != IntPtr.Zero)
            {
                ShowWindow(_hwnd, SW_HIDE);
                _isShownNoActivate = false;
            }
        }
    }
}
