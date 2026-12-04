using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using VirtualTCU.Core;
using VirtualTCU.Input;

namespace VirtualTCU.App
{
    /// <summary>
    /// Minimal, high-contrast WPF Dashboard with visually distinct Telemetry-Only vs Armed modes,
    /// SoftwareOnly rendering for Borderless Fullscreen stability, pre-frozen brushes, diff-only updates,
    /// and coalesced latest-state UI dispatching.
    /// </summary>
    public sealed class DashboardWindow : Window
    {
        private static readonly SolidColorBrush BrushBannerDisarmed = Freeze(new SolidColorBrush(Color.FromRgb(30, 58, 95)));
        private static readonly SolidColorBrush BrushBannerDryRun = Freeze(new SolidColorBrush(Color.FromRgb(180, 110, 10)));
        private static readonly SolidColorBrush BrushBannerLive = Freeze(new SolidColorBrush(Color.FromRgb(175, 28, 28)));
        private static readonly SolidColorBrush BrushBannerSuspended = Freeze(new SolidColorBrush(Color.FromRgb(91, 33, 182)));
        private static readonly SolidColorBrush BrushBannerFaulted = Freeze(new SolidColorBrush(Color.FromRgb(127, 29, 29)));
        private static readonly SolidColorBrush BrushBadgeIdle = Freeze(new SolidColorBrush(Color.FromRgb(45, 55, 72)));
        private static readonly SolidColorBrush BrushBadgePressed = Freeze(new SolidColorBrush(Color.FromRgb(217, 119, 6)));
        private static readonly SolidColorBrush BrushArmIdle = Freeze(new SolidColorBrush(Color.FromRgb(36, 44, 58)));
        private static readonly SolidColorBrush BrushArmActive = Freeze(new SolidColorBrush(Color.FromRgb(21, 128, 61)));
        private static readonly SolidColorBrush BrushValidBg = Freeze(new SolidColorBrush(Color.FromRgb(20, 68, 42)));
        private static readonly SolidColorBrush BrushInvalidBg = Freeze(new SolidColorBrush(Color.FromRgb(115, 28, 28)));

        private static SolidColorBrush Freeze(SolidColorBrush b) { b.Freeze(); return b; }

        private readonly VirtualTcuController _controller;
        private readonly string _settingsPath;
        private readonly string _profilesDir;
        private readonly CoalescedUiGate _uiGate = new CoalescedUiGate();
        private readonly Stopwatch _uiClock = Stopwatch.StartNew();
        private OverlayWindow _overlay;
        private bool _hudEnabled;
        private string _activeWheelProfilePath;
        private long _lastUiRefreshMs;
        private long _uiFramesInWindow;
        private long _uiWindowStartMs;
        private double _currentUiHz;
        private long _missedUiIntervals;
        private double _lastDispLatencyMs;
        private FreezeRootCause _lastDiagnosis = FreezeRootCause.Healthy;

        // Wheel configuration UI fields
        private ListBox _deviceList;
        private List<DiscoveredDeviceInfo> _discoveredDevices = new List<DiscoveredDeviceInfo>();
        private TextBox _txtProfileName;
        private ComboBox _cmbProtocol;
        private ComboBox _cmbSlot;

        // Safety Settings UI fields
        private ComboBox _cmbPausedAction, _cmbEngineOffAction, _cmbFocusLostAction, _cmbNeutRevAction;
        private TextBox _txtMissedLimit, _txtConfirmTimeout, _txtStaleTimeout, _txtMinAutoSpeed, _txtAutoCooldown;
        private CheckBox _chkAllowAutoUp, _chkAllowAutoDown;
        private TextBlock _safetyStatusText;

        // Transmission D/S Scheduling UI fields
        private TextBox _txtDUpLight, _txtDUpHeavy, _txtDDnCoast, _txtDDnBrake, _txtDHyst, _txtDCooldown;
        private TextBox _txtSUpLight, _txtSUpHeavy, _txtSDnCoast, _txtSDnBrake, _txtSHyst, _txtSCooldown;
        private TextBlock _schedStatusText;

        // Telemetry Diagnostics & Device Info UI fields
        private TextBlock _diagTelHealthText, _diagLastUpdateText, _diagAgeHzText, _diagFgText;
        private TextBlock _diagLastShiftText, _diagMissedText, _diagInterlockText, _diagPerfText;
        private ListBox _devInfoList;
        private TextBlock _devInfoActiveText, _devInfoVehicleText;
        private ComboBox _cmbAccAxis, _cmbBrkAxis;
        private CheckBox _chkAccInvert, _chkBrkInvert;
        private TextBox _txtAccInnerDz, _txtAccOuterDz, _txtAccMin, _txtAccMax;
        private TextBox _txtBrkInnerDz, _txtBrkOuterDz, _txtBrkMin, _txtBrkMax;
        private ComboBox _cmbLeftPaddle, _cmbRightPaddle, _cmbModeButton;
        private Border _wheelValidationBorder;
        private TextBlock _wheelValidationText;
        private TextBlock _wheelCaptureStatusText;
        private TextBlock _wheelDetectedInputText;
        private ProgressBar _wheelTestAccBar, _wheelTestBrkBar;
        private TextBlock _wheelTestAccText, _wheelTestBrkText, _wheelTestPaddlesText;
        private string _captureTarget;
        private RawControllerState _captureBaseline;
        private bool _suppressProfileValidation;

        private Border _bannerBorder;
        private TextBlock _bannerText;
        private TextBlock _bannerSubText;

        private TextBlock _gearText;
        private TextBlock _modeBadgeText;
        private TextBlock _stateSubText;
        private TextBlock _rpmText;
        private ProgressBar _rpmBar;
        private TextBlock _speedText;
        private TextBlock _throttleText;
        private ProgressBar _throttleBar;
        private TextBlock _brakeText;
        private ProgressBar _brakeBar;

        private TextBlock _freshnessText;
        private TextBlock _vehicleText;
        private TextBlock _interlockText;
        private TextBlock _lastDisarmText;
        private TextBlock _pendingTransitionText;
        private TextBlock _lastShiftText;
        private Border _lbBadge;
        private TextBlock _lbBadgeText;
        private Border _rbBadge;
        private TextBlock _rbBadgeText;
        private Border _armGestureBanner;
        private TextBlock _armGestureText;
        private ProgressBar _armGestureBar;
        private ListBox _logList;

        private Button _btnD, _btnS, _btnM, _btnArm, _btnResetFault, _btnDisarm;
        private CheckBox _chkDryRun;
        private CheckBox _chkEnableHud;

        public DashboardWindow(VirtualTcuController controller, string settingsPath = null)
        {
            if (controller == null) throw new ArgumentNullException("controller");
            _controller = controller;
            _settingsPath = settingsPath;

            AppUserSettings saved = AppSettingsStore.Load(_settingsPath);
            _hudEnabled = saved.EnableInGameHud;
            _activeWheelProfilePath = saved.ActiveWheelProfilePath ?? "";
            string settingsDir = string.IsNullOrWhiteSpace(_settingsPath) ? Environment.CurrentDirectory : Path.GetDirectoryName(_settingsPath);
            _profilesDir = Path.Combine(settingsDir ?? Environment.CurrentDirectory, "wheel_profiles");

            Title = "Virtual TCU 2.1 — ETS2 External Transmission Controller";
            Width = 960;
            Height = 760;
            Background = new SolidColorBrush(Color.FromRgb(18, 22, 29));
            Foreground = Brushes.White;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;

            Content = BuildLayout();
            PopulateWheelConfigFromProfile(_controller.GetActiveWheelProfile());
            PopulateSafetySettingsUi(_controller.GetSafetyPolicy());
            PopulateScheduleSettingsUi(_controller.GetScheduleSettings());
            RefreshDiscoveredDevices();

            KeyDown += (s, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Escape && !string.IsNullOrEmpty(_captureTarget))
                {
                    _captureTarget = null;
                    if (_wheelCaptureStatusText != null)
                        _wheelCaptureStatusText.Text = "Interactive Capture: Cancelled.";
                }
                if (e.Key == System.Windows.Input.Key.Escape || e.Key == System.Windows.Input.Key.F12)
                    _controller.EmergencyDisarm("Global hotkey (" + e.Key + ")");
            };

            Closed += (s, e) =>
            {
                _controller.SnapshotPublished -= OnBackgroundSnapshotPublished;
                CloseOverlayIfOpen();
                _controller.EmergencyDisarm("Dashboard closed");
                _controller.Dispose();
            };

            _controller.SnapshotPublished += OnBackgroundSnapshotPublished;
        }

        private void OnBackgroundSnapshotPublished()
        {
            // Rate-limit to ~20 Hz (50 ms) and coalesce into a single Dispatcher slot (zero queue buildup)
            long now = _uiClock.ElapsedMilliseconds;
            if (now - _lastUiRefreshMs < 48)
                return;

            if (!_uiGate.TryAcquireSlot())
                return;

            long enqueuedAt = _uiClock.ElapsedMilliseconds;
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                try
                {
                    long runAt = _uiClock.ElapsedMilliseconds;
                    _lastDispLatencyMs = Math.Max(0, runAt - enqueuedAt);
                    if (_lastUiRefreshMs > 0 && (runAt - _lastUiRefreshMs) > 120)
                        _missedUiIntervals++;
                    _lastUiRefreshMs = runAt;

                    _uiFramesInWindow++;
                    if (runAt - _uiWindowStartMs >= 1000)
                    {
                        _currentUiHz = (_uiFramesInWindow * 1000.0) / Math.Max(1, runAt - _uiWindowStartMs);
                        _uiFramesInWindow = 0;
                        _uiWindowStartMs = runAt;
                    }

                    RefreshUi();
                }
                finally
                {
                    _uiGate.CompleteSlot();
                }
            }));
        }

        private UIElement BuildLayout()
        {
            Grid root = new Grid { Margin = new Thickness(14) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Banner
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Controls
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Tabs

            // 1. Top Status Banner
            _bannerBorder = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(14, 10, 14, 10),
                Background = new SolidColorBrush(Color.FromRgb(30, 58, 95)),
                Margin = new Thickness(0, 0, 0, 12)
            };
            StackPanel bannerStack = new StackPanel();
            _bannerText = new TextBlock { Text = "TELEMETRY-ONLY (DISARMED)", FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
            _bannerSubText = new TextBlock { Text = "Startup safe state — no shift commands will be sent until explicitly armed.", FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(215, 228, 245)) };
            bannerStack.Children.Add(_bannerText);
            bannerStack.Children.Add(_bannerSubText);
            _bannerBorder.Child = bannerStack;
            Grid.SetRow(_bannerBorder, 0);
            root.Children.Add(_bannerBorder);

            // 2. Mode & Arm/Disarm Controls
            Grid ctrlGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            ctrlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ctrlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ctrlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel modePanel = new StackPanel { Orientation = Orientation.Horizontal };
            _btnD = MakeModeButton("D (Drive)", DrivingMode.D);
            _btnS = MakeModeButton("S (Sport)", DrivingMode.S);
            _btnM = MakeModeButton("M (Manual)", DrivingMode.M);
            modePanel.Children.Add(_btnD);
            modePanel.Children.Add(_btnS);
            modePanel.Children.Add(_btnM);
            Grid.SetColumn(modePanel, 0);
            ctrlGrid.Children.Add(modePanel);

            StackPanel armPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            _chkEnableHud = new CheckBox
            {
                Content = "Enable in-game HUD",
                IsChecked = _hudEnabled,
                Foreground = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 12, 0),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold
            };
            _chkEnableHud.Checked += (s, e) => SetHudEnabled(true);
            _chkEnableHud.Unchecked += (s, e) => SetHudEnabled(false);

            _chkDryRun = new CheckBox
            {
                Content = "Dry-Run Only",
                IsChecked = _controller.Config.DryRunMode,
                Foreground = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0),
                FontSize = 13
            };
            _chkDryRun.Checked += (s, e) => _controller.SetDryRun(true);
            _chkDryRun.Unchecked += (s, e) =>
            {
                MessageBoxResult res = MessageBox.Show(
                    "Disable Dry-Run Mode and allow LIVE Win32 SendInput to ETS2 when Armed?\n\nEnsure:\n1. ETS2 is in Sequential mode.\n2. Your wheel paddles (LB/RB or mapped buttons) are unbound in ETS2.\n3. Shift Up (Left Shift) & Shift Down (Left Ctrl) are bound in ETS2.",
                    "Confirm Live Input Mode", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (res == MessageBoxResult.Yes)
                    _controller.SetDryRun(false);
                else
                    _chkDryRun.IsChecked = true;
            };
            _btnArm = new Button
            {
                Content = "ARM",
                Padding = new Thickness(12, 8, 12, 8),
                Background = new SolidColorBrush(Color.FromRgb(46, 125, 50)),
                Foreground = Brushes.White,
                FontWeight = FontWeights.Bold
            };
            _btnArm.Click += (s, e) => _controller.Arm();
            _btnResetFault = new Button
            {
                Content = "Reset Fault",
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(6, 0, 0, 0),
                Background = new SolidColorBrush(Color.FromRgb(107, 33, 168)),
                Foreground = Brushes.White,
                FontWeight = FontWeights.SemiBold
            };
            _btnResetFault.Click += (s, e) => _controller.ResetFault();
            armPanel.Children.Add(_chkEnableHud);
            armPanel.Children.Add(_chkDryRun);
            armPanel.Children.Add(_btnArm);
            armPanel.Children.Add(_btnResetFault);
            Grid.SetColumn(armPanel, 1);
            ctrlGrid.Children.Add(armPanel);

            _btnDisarm = new Button
            {
                Content = "EMERGENCY DISARM",
                Padding = new Thickness(20, 10, 20, 10),
                Background = new SolidColorBrush(Color.FromRgb(198, 40, 40)),
                Foreground = Brushes.White,
                FontWeight = FontWeights.Bold,
                FontSize = 14
            };
            _btnDisarm.Click += (s, e) => _controller.EmergencyDisarm("Emergency DISARM button");
            Grid.SetColumn(_btnDisarm, 2);
            ctrlGrid.Children.Add(_btnDisarm);

            Grid.SetRow(ctrlGrid, 1);
            root.Children.Add(ctrlGrid);

            // 3. Main 5-Tab Control (Virtual TCU 2.0)
            TabControl tabs = new TabControl
            {
                Background = new SolidColorBrush(Color.FromRgb(18, 22, 29)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(45, 55, 72))
            };

            tabs.Items.Add(new TabItem { Header = "Transmission", Content = BuildLiveTelemetryTab() });
            tabs.Items.Add(new TabItem { Header = "Wheel Configuration", Content = BuildWheelConfigurationTab() });
            tabs.Items.Add(new TabItem { Header = "Safety Settings", Content = BuildSafetySettingsTab() });
            tabs.Items.Add(new TabItem { Header = "Telemetry Diagnostics", Content = BuildTelemetryDiagnosticsTab() });
            tabs.Items.Add(new TabItem { Header = "Device Information", Content = BuildDeviceInformationTab() });
            Grid.SetRow(tabs, 2);
            root.Children.Add(tabs);

            return root;
        }

        private UIElement BuildLiveTelemetryTab()
        {
            Grid liveGrid = new Grid { Margin = new Thickness(6, 10, 6, 6) };
            liveGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Gauges
            liveGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Status
            liveGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // D/S Scheduling Expander
            liveGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Log

            // Primary Telemetry & Pedal Gauges
            Grid gaugeGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            gaugeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
            gaugeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Border gearBox = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(28, 34, 45)),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 12, 0)
            };
            StackPanel gearStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            gearStack.Children.Add(new TextBlock { Text = "ACTUAL ETS2 GEAR", FontSize = 11, Foreground = Brushes.LightGray, HorizontalAlignment = HorizontalAlignment.Center });
            _gearText = new TextBlock { Text = "N", FontSize = 52, FontWeight = FontWeights.Bold, Foreground = Brushes.Cyan, HorizontalAlignment = HorizontalAlignment.Center };
            gearStack.Children.Add(new TextBlock { Text = "CONTROLLER MODE", FontSize = 10, Foreground = Brushes.LightGray, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) });
            _modeBadgeText = new TextBlock { Text = "D (Drive)", FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Brushes.Orange, HorizontalAlignment = HorizontalAlignment.Center };
            _stateSubText = new TextBlock { Text = "Disarmed", FontSize = 11, Foreground = Brushes.Silver, HorizontalAlignment = HorizontalAlignment.Center };
            _speedText = new TextBlock { Text = "0.0 km/h", FontSize = 17, Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
            gearStack.Children.Add(_gearText);
            gearStack.Children.Add(_modeBadgeText);
            gearStack.Children.Add(_stateSubText);
            gearStack.Children.Add(_speedText);
            gearBox.Child = gearStack;
            Grid.SetColumn(gearBox, 0);
            gaugeGrid.Children.Add(gearBox);

            Border barsBox = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(28, 34, 45)),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(14)
            };
            StackPanel bars = new StackPanel();
            _rpmText = new TextBlock { Text = "RPM: 0 / 0", FontSize = 15, FontWeight = FontWeights.SemiBold };
            _rpmBar = new ProgressBar { Height = 22, Minimum = 0, Maximum = 100, Margin = new Thickness(0, 4, 0, 10), Foreground = Brushes.LimeGreen, Background = new SolidColorBrush(Color.FromRgb(45, 52, 66)) };
            _throttleText = new TextBlock { Text = "Accelerator: 0%", FontSize = 13 };
            _throttleBar = new ProgressBar { Height = 16, Minimum = 0, Maximum = 100, Margin = new Thickness(0, 3, 0, 10), Foreground = Brushes.DeepSkyBlue, Background = new SolidColorBrush(Color.FromRgb(45, 52, 66)) };
            _brakeText = new TextBlock { Text = "Brake: 0%", FontSize = 13 };
            _brakeBar = new ProgressBar { Height = 16, Minimum = 0, Maximum = 100, Margin = new Thickness(0, 3, 0, 0), Foreground = Brushes.OrangeRed, Background = new SolidColorBrush(Color.FromRgb(45, 52, 66)) };
            bars.Children.Add(_rpmText);
            bars.Children.Add(_rpmBar);
            bars.Children.Add(_throttleText);
            bars.Children.Add(_throttleBar);
            bars.Children.Add(_brakeText);
            bars.Children.Add(_brakeBar);
            barsBox.Child = bars;
            Grid.SetColumn(barsBox, 1);
            gaugeGrid.Children.Add(barsBox);

            Grid.SetRow(gaugeGrid, 0);
            liveGrid.Children.Add(gaugeGrid);

            // Health & Last Shift Status
            Border statusBox = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(28, 34, 45)),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 0, 12)
            };
            StackPanel statusStack = new StackPanel();

            StackPanel paddleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            _lbBadge = new Border { Background = new SolidColorBrush(Color.FromRgb(45, 55, 72)), CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 8, 0) };
            _lbBadgeText = new TextBlock { Text = "LB (Left Paddle): UP", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Brushes.LightGray };
            _lbBadge.Child = _lbBadgeText;

            _rbBadge = new Border { Background = new SolidColorBrush(Color.FromRgb(45, 55, 72)), CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 12, 0) };
            _rbBadgeText = new TextBlock { Text = "RB (Right Paddle): UP", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Brushes.LightGray };
            _rbBadge.Child = _rbBadgeText;

            _armGestureBanner = new Border { Background = new SolidColorBrush(Color.FromRgb(36, 44, 58)), CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 4, 10, 4) };
            StackPanel gestStack = new StackPanel { Orientation = Orientation.Horizontal };
            _armGestureText = new TextBlock { Text = "ARM Gesture (Hold LB+RB 500ms): Idle", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Center };
            _armGestureBar = new ProgressBar { Width = 110, Height = 12, Minimum = 0, Maximum = 500, Value = 0, Margin = new Thickness(8, 0, 0, 0), Foreground = Brushes.LimeGreen, Background = new SolidColorBrush(Color.FromRgb(20, 24, 32)) };
            gestStack.Children.Add(_armGestureText);
            gestStack.Children.Add(_armGestureBar);
            _armGestureBanner.Child = gestStack;

            paddleRow.Children.Add(_lbBadge);
            paddleRow.Children.Add(_rbBadge);
            paddleRow.Children.Add(_armGestureBanner);
            statusStack.Children.Add(paddleRow);

            _vehicleText = new TextBlock { Text = "Vehicle: (waiting for telemetry)", FontSize = 13 };
            _freshnessText = new TextBlock { Text = "Telemetry Freshness: --", FontSize = 13, Margin = new Thickness(0, 3, 0, 0) };
            _pendingTransitionText = new TextBlock { Text = "Pending Gear Transition: None", FontSize = 13, Foreground = Brushes.LightGreen, Margin = new Thickness(0, 3, 0, 0) };
            _interlockText = new TextBlock { Text = "Safety Interlock: Disarmed", FontSize = 13, Foreground = Brushes.LightSkyBlue, Margin = new Thickness(0, 3, 0, 0) };
            _lastDisarmText = new TextBlock { Text = "Last Disarm / Safety Reason: Startup default (Disarmed)", FontSize = 13, Foreground = Brushes.LightSalmon, Margin = new Thickness(0, 3, 0, 0) };
            _lastShiftText = new TextBlock { Text = "Last Shift Request: None", FontSize = 13, Foreground = Brushes.Khaki, Margin = new Thickness(0, 3, 0, 0) };
            statusStack.Children.Add(_vehicleText);
            statusStack.Children.Add(_freshnessText);
            statusStack.Children.Add(_pendingTransitionText);
            statusStack.Children.Add(_interlockText);
            statusStack.Children.Add(_lastDisarmText);
            statusStack.Children.Add(_lastShiftText);
            statusBox.Child = statusStack;
            Grid.SetRow(statusBox, 1);
            liveGrid.Children.Add(statusBox);

            // D/S Automatic Scheduling Expander (Manual M remains independent)
            Expander schedExp = new Expander
            {
                Header = "Automatic Scheduling (D / S Mode RPM Thresholds & Cooldowns — M Mode Independent)",
                Foreground = Brushes.LightSkyBlue,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 8),
                IsExpanded = false
            };
            Border schedBox = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(24, 30, 40)),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 4, 0, 0)
            };
            StackPanel schedStack = new StackPanel();
            _txtDUpLight = MakeSmallNumBox("0.46"); _txtDUpHeavy = MakeSmallNumBox("0.80");
            _txtDDnCoast = MakeSmallNumBox("0.22"); _txtDDnBrake = MakeSmallNumBox("0.32");
            _txtDHyst = MakeSmallNumBox("0.00"); _txtDCooldown = MakeSmallNumBox("450");
            _txtSUpLight = MakeSmallNumBox("0.60"); _txtSUpHeavy = MakeSmallNumBox("0.90");
            _txtSDnCoast = MakeSmallNumBox("0.34"); _txtSDnBrake = MakeSmallNumBox("0.48");
            _txtSHyst = MakeSmallNumBox("0.00"); _txtSCooldown = MakeSmallNumBox("300");

            StackPanel dRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            dRow.Children.Add(new TextBlock { Text = "D Mode:", Width = 62, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
            dRow.Children.Add(new TextBlock { Text = "UpL:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 2, 0), FontSize = 11 }); dRow.Children.Add(_txtDUpLight);
            dRow.Children.Add(new TextBlock { Text = "UpH:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 2, 0), FontSize = 11 }); dRow.Children.Add(_txtDUpHeavy);
            dRow.Children.Add(new TextBlock { Text = "DnC:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 2, 0), FontSize = 11 }); dRow.Children.Add(_txtDDnCoast);
            dRow.Children.Add(new TextBlock { Text = "DnB:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 2, 0), FontSize = 11 }); dRow.Children.Add(_txtDDnBrake);
            dRow.Children.Add(new TextBlock { Text = "Hyst:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 2, 0), FontSize = 11 }); dRow.Children.Add(_txtDHyst);
            dRow.Children.Add(new TextBlock { Text = "Cool(ms):", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 2, 0), FontSize = 11 }); dRow.Children.Add(_txtDCooldown);
            schedStack.Children.Add(dRow);

            StackPanel sRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            sRow.Children.Add(new TextBlock { Text = "S Mode:", Width = 62, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
            sRow.Children.Add(new TextBlock { Text = "UpL:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 2, 0), FontSize = 11 }); sRow.Children.Add(_txtSUpLight);
            sRow.Children.Add(new TextBlock { Text = "UpH:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 2, 0), FontSize = 11 }); sRow.Children.Add(_txtSUpHeavy);
            sRow.Children.Add(new TextBlock { Text = "DnC:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 2, 0), FontSize = 11 }); sRow.Children.Add(_txtSDnCoast);
            sRow.Children.Add(new TextBlock { Text = "DnB:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 2, 0), FontSize = 11 }); sRow.Children.Add(_txtSDnBrake);
            sRow.Children.Add(new TextBlock { Text = "Hyst:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 2, 0), FontSize = 11 }); sRow.Children.Add(_txtSHyst);
            sRow.Children.Add(new TextBlock { Text = "Cool(ms):", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 2, 0), FontSize = 11 }); sRow.Children.Add(_txtSCooldown);
            schedStack.Children.Add(sRow);

            StackPanel schedBtnRow = new StackPanel { Orientation = Orientation.Horizontal };
            Button btnApplySched = MakeActionButton("Apply & Save Schedule", Color.FromRgb(46, 125, 50));
            btnApplySched.Click += (s, e) => ApplyScheduleSettingsFromUi();
            Button btnResetSched = MakeActionButton("Reset Defaults", Color.FromRgb(71, 85, 105));
            btnResetSched.Click += (s, e) =>
            {
                TransmissionScheduleSettings def = TransmissionScheduleSettings.CreateDefault();
                PopulateScheduleSettingsUi(def);
                _controller.ApplyScheduleSettings(def);
                SaveUserSettings();
                _schedStatusText.Text = "Reset D/S scheduling to safe defaults (no restart required).";
            };
            _schedStatusText = new TextBlock { Text = "Normalized RPM (0.0=Idle, 1.0=Redline). No restart required.", Foreground = Brushes.Silver, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            schedBtnRow.Children.Add(btnApplySched);
            schedBtnRow.Children.Add(btnResetSched);
            schedBtnRow.Children.Add(_schedStatusText);
            schedStack.Children.Add(schedBtnRow);
            schedBox.Child = schedStack;
            schedExp.Content = schedBox;
            Grid.SetRow(schedExp, 2);
            liveGrid.Children.Add(schedExp);

            // Event Log
            _logList = new ListBox
            {
                Background = new SolidColorBrush(Color.FromRgb(12, 15, 20)),
                Foreground = new SolidColorBrush(Color.FromRgb(190, 205, 220)),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12
            };
            Grid.SetRow(_logList, 3);
            liveGrid.Children.Add(_logList);

            return liveGrid;
        }

        private UIElement BuildWheelConfigurationTab()
        {
            ScrollViewer scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            StackPanel stack = new StackPanel { Margin = new Thickness(8, 10, 8, 10) };

            // 1. Device Discovery
            Border devBox = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(28, 34, 45)),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 0, 10)
            };
            StackPanel devStack = new StackPanel();
            DockPanel devHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            TextBlock devTitle = new TextBlock { Text = "1. Connected Controllers & Device Discovery (XInput + USB HID VID/PID)", FontSize = 14, FontWeight = FontWeights.Bold, Foreground = Brushes.LightSkyBlue, VerticalAlignment = VerticalAlignment.Center };
            Button btnRefreshDev = MakeSmallButton("Refresh Devices");
            btnRefreshDev.Click += (s, e) => RefreshDiscoveredDevices();
            Button btnUseSlot = MakeSmallButton("Use Selected Slot");
            btnUseSlot.Click += (s, e) => UseSelectedDiscoveredDevice();
            DockPanel.SetDock(btnUseSlot, Dock.Right);
            DockPanel.SetDock(btnRefreshDev, Dock.Right);
            devHeader.Children.Add(btnUseSlot);
            devHeader.Children.Add(btnRefreshDev);
            devHeader.Children.Add(devTitle);
            devStack.Children.Add(devHeader);

            _deviceList = new ListBox
            {
                Height = 76,
                Background = new SolidColorBrush(Color.FromRgb(15, 19, 26)),
                Foreground = Brushes.White,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12
            };
            devStack.Children.Add(_deviceList);
            devBox.Child = devStack;
            stack.Children.Add(devBox);

            // 2. Input Mapping & Calibration
            Border mapBox = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(28, 34, 45)),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 0, 10)
            };
            StackPanel mapStack = new StackPanel();
            mapStack.Children.Add(new TextBlock { Text = "2. Input Mapping, Inversion & Calibration", FontSize = 14, FontWeight = FontWeights.Bold, Foreground = Brushes.LightSkyBlue, Margin = new Thickness(0, 0, 0, 8) });

            StackPanel nameRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            nameRow.Children.Add(new TextBlock { Text = "Profile Name:", Width = 88, VerticalAlignment = VerticalAlignment.Center });
            _txtProfileName = new TextBox { Width = 230, Margin = new Thickness(0, 0, 12, 0) };
            _txtProfileName.TextChanged += (s, e) => ValidateDraftProfileUi();
            nameRow.Children.Add(_txtProfileName);
            nameRow.Children.Add(new TextBlock { Text = "Protocol:", Width = 58, VerticalAlignment = VerticalAlignment.Center });
            _cmbProtocol = new ComboBox { Width = 105, Margin = new Thickness(0, 0, 12, 0) };
            _cmbProtocol.Items.Add("XInput");
            _cmbProtocol.Items.Add("DirectInput");
            _cmbProtocol.SelectionChanged += (s, e) => ValidateDraftProfileUi();
            nameRow.Children.Add(_cmbProtocol);
            nameRow.Children.Add(new TextBlock { Text = "Slot/JoyID:", Width = 70, VerticalAlignment = VerticalAlignment.Center });
            _cmbSlot = new ComboBox { Width = 60 };
            for (int i = 0; i < 16; i++) _cmbSlot.Items.Add(i);
            _cmbSlot.SelectionChanged += (s, e) => ValidateDraftProfileUi();
            nameRow.Children.Add(_cmbSlot);
            mapStack.Children.Add(nameRow);

            // Accelerator Row
            _cmbAccAxis = MakeAxisCombo();
            _chkAccInvert = new CheckBox { Content = "Invert", Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 8, 0) };
            _chkAccInvert.Checked += (s, e) => ValidateDraftProfileUi();
            _chkAccInvert.Unchecked += (s, e) => ValidateDraftProfileUi();
            _txtAccInnerDz = MakeSmallNumBox("0.03");
            _txtAccOuterDz = MakeSmallNumBox("0.02");
            _txtAccMin = MakeSmallNumBox("0");
            _txtAccMax = MakeSmallNumBox("255");
            mapStack.Children.Add(BuildAxisRow("Accelerator:", _cmbAccAxis, "Accelerator", _chkAccInvert, _txtAccInnerDz, _txtAccOuterDz, _txtAccMin, _txtAccMax));

            // Brake Row
            _cmbBrkAxis = MakeAxisCombo();
            _chkBrkInvert = new CheckBox { Content = "Invert", Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 8, 0) };
            _chkBrkInvert.Checked += (s, e) => ValidateDraftProfileUi();
            _chkBrkInvert.Unchecked += (s, e) => ValidateDraftProfileUi();
            _txtBrkInnerDz = MakeSmallNumBox("0.03");
            _txtBrkOuterDz = MakeSmallNumBox("0.02");
            _txtBrkMin = MakeSmallNumBox("0");
            _txtBrkMax = MakeSmallNumBox("255");
            mapStack.Children.Add(BuildAxisRow("Brake:", _cmbBrkAxis, "Brake", _chkBrkInvert, _txtBrkInnerDz, _txtBrkOuterDz, _txtBrkMin, _txtBrkMax));

            // Buttons Row
            _cmbLeftPaddle = MakeButtonCombo();
            _cmbRightPaddle = MakeButtonCombo();
            _cmbModeButton = MakeButtonCombo();
            mapStack.Children.Add(BuildButtonRow("Left Paddle:", _cmbLeftPaddle, "LeftPaddle"));
            mapStack.Children.Add(BuildButtonRow("Right Paddle:", _cmbRightPaddle, "RightPaddle"));
            mapStack.Children.Add(BuildButtonRow("Mode Button (Opt):", _cmbModeButton, "ModeButton"));

            _wheelCaptureStatusText = new TextBlock
            {
                Text = "Interactive Capture: Idle (click any 'Detect...' button, then press a pedal or paddle).",
                Foreground = Brushes.Khaki,
                FontSize = 12,
                Margin = new Thickness(0, 6, 0, 0)
            };
            mapStack.Children.Add(_wheelCaptureStatusText);
            mapBox.Child = mapStack;
            stack.Children.Add(mapBox);

            // 3. Live Input Testing Panel
            Border testBox = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(28, 34, 45)),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 0, 10)
            };
            StackPanel testStack = new StackPanel();
            testStack.Children.Add(new TextBlock { Text = "3. Live Input Testing (Safe — Does Not Send Game Input)", FontSize = 14, FontWeight = FontWeights.Bold, Foreground = Brushes.LightSkyBlue, Margin = new Thickness(0, 0, 0, 6) });
            _wheelDetectedInputText = new TextBlock { Text = "Currently Detected Input: Idle", FontSize = 13, Foreground = Brushes.LimeGreen, Margin = new Thickness(0, 0, 0, 6) };
            _wheelTestAccText = new TextBlock { Text = "Mapped Accelerator: 0%", FontSize = 12 };
            _wheelTestAccBar = new ProgressBar { Height = 12, Minimum = 0, Maximum = 100, Foreground = Brushes.DeepSkyBlue, Background = new SolidColorBrush(Color.FromRgb(45, 52, 66)), Margin = new Thickness(0, 2, 0, 6) };
            _wheelTestBrkText = new TextBlock { Text = "Mapped Brake: 0%", FontSize = 12 };
            _wheelTestBrkBar = new ProgressBar { Height = 12, Minimum = 0, Maximum = 100, Foreground = Brushes.OrangeRed, Background = new SolidColorBrush(Color.FromRgb(45, 52, 66)), Margin = new Thickness(0, 2, 0, 6) };
            _wheelTestPaddlesText = new TextBlock { Text = "Mapped Paddles: Left=UP | Right=UP | Connected=NO", FontSize = 12, Foreground = Brushes.Silver };
            testStack.Children.Add(_wheelDetectedInputText);
            testStack.Children.Add(_wheelTestAccText);
            testStack.Children.Add(_wheelTestAccBar);
            testStack.Children.Add(_wheelTestBrkText);
            testStack.Children.Add(_wheelTestBrkBar);
            testStack.Children.Add(_wheelTestPaddlesText);
            testBox.Child = testStack;
            stack.Children.Add(testBox);

            // 4. Validation & Profile Actions
            _wheelValidationBorder = new Border
            {
                Background = BrushValidBg,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 0, 0, 8)
            };
            _wheelValidationText = new TextBlock { Text = "Profile Valid", Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            _wheelValidationBorder.Child = _wheelValidationText;
            stack.Children.Add(_wheelValidationBorder);

            StackPanel btnRow = new StackPanel { Orientation = Orientation.Horizontal };
            Button btnApply = MakeActionButton("Apply Profile", Color.FromRgb(46, 125, 50));
            btnApply.Click += (s, e) => ApplyDraftWheelProfile();
            Button btnSave = MakeActionButton("Save", Color.FromRgb(37, 99, 235));
            btnSave.Click += (s, e) => SaveWheelProfileToDefaultDir();
            Button btnLoad = MakeActionButton("Load", Color.FromRgb(71, 85, 105));
            btnLoad.Click += (s, e) => LoadOrImportWheelProfile(false);
            Button btnReset = MakeActionButton("Reset (Rampage V900-S)", Color.FromRgb(180, 83, 9));
            btnReset.Click += (s, e) => ResetToRampageV900SDefault();
            Button btnImport = MakeActionButton("Import JSON", Color.FromRgb(71, 85, 105));
            btnImport.Click += (s, e) => LoadOrImportWheelProfile(true);
            Button btnExport = MakeActionButton("Export JSON", Color.FromRgb(71, 85, 105));
            btnExport.Click += (s, e) => ExportWheelProfile();

            btnRow.Children.Add(btnApply);
            btnRow.Children.Add(btnSave);
            btnRow.Children.Add(btnLoad);
            btnRow.Children.Add(btnReset);
            btnRow.Children.Add(btnImport);
            btnRow.Children.Add(btnExport);
            stack.Children.Add(btnRow);

            scroll.Content = stack;
            return scroll;
        }

        private UIElement BuildSafetySettingsTab()
        {
            ScrollViewer scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            StackPanel stack = new StackPanel { Margin = new Thickness(8, 10, 8, 10) };

            // 1. Locked Mandatory Protections (Cannot be disabled)
            Border lockBox = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(32, 24, 34)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(140, 50, 50)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 0, 10)
            };
            StackPanel lockStack = new StackPanel();
            lockStack.Children.Add(new TextBlock { Text = "1. Mandatory Protections (LOCKED — Cannot Be Disabled)", FontSize = 14, FontWeight = FontWeights.Bold, Foreground = Brushes.LightSalmon, Margin = new Thickness(0, 0, 0, 6) });
            string[] lockedItems = new string[]
            {
                "[LOCKED] ETS2 Foreground Ownership Required Before Every Live Keyboard Input (Never Sends To Other Apps)",
                "[LOCKED] Valid & Connected Telemetry Required (Disconnected / Malformed Telemetry Always Disarms)",
                "[LOCKED] Telemetry Stale Guard Active (Timeout Bounded Safely To 300-1500 ms)",
                "[LOCKED] Input Device Integrity & Wheel Disconnect Protection (Reconnect Never Auto-Arms)",
                "[LOCKED] Execution Integrity (Guaranteed Key-Up Pulse; SendInput Failure Disarms)",
                "[LOCKED] Sequential Shifter Configuration Required (shifter_type='manual') & Global ESC/F12 Emergency Disarm"
            };
            for (int i = 0; i < lockedItems.Length; i++)
            {
                lockStack.Children.Add(new CheckBox
                {
                    Content = lockedItems[i],
                    IsChecked = true,
                    IsEnabled = false,
                    Foreground = Brushes.LightGray,
                    FontSize = 12,
                    Margin = new Thickness(0, 2, 0, 2)
                });
            }
            lockBox.Child = lockStack;
            stack.Children.Add(lockBox);

            // 2. Configurable Non-Critical Safety Policies
            Border cfgBox = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(28, 34, 45)),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 0, 10)
            };
            StackPanel cfgStack = new StackPanel();
            cfgStack.Children.Add(new TextBlock { Text = "2. Configurable Safety Policies (Restart Required: No)", FontSize = 14, FontWeight = FontWeights.Bold, Foreground = Brushes.LightSkyBlue, Margin = new Thickness(0, 0, 0, 8) });

            _cmbPausedAction = MakeActionCombo(includeWarning: true);
            _cmbEngineOffAction = MakeActionCombo(includeWarning: true);
            _cmbFocusLostAction = MakeActionCombo(includeWarning: false); // Suspended or Disarmed only!
            _cmbNeutRevAction = MakeActionCombo(includeWarning: false);

            cfgStack.Children.Add(BuildPolicyRow("ETS2 Paused Behavior:", _cmbPausedAction, "Effect: Warning (auto paused), Suspended (hold armed), or Disarmed. Restart: No."));
            cfgStack.Children.Add(BuildPolicyRow("Engine Off Behavior:", _cmbEngineOffAction, "Effect: Warning, Suspended, or Disarmed when engine_enabled=false. Restart: No."));
            cfgStack.Children.Add(BuildPolicyRow("ETS2 Focus Lost:", _cmbFocusLostAction, "Effect: Suspended or Disarmed. Live input is ALWAYS blocked while unfocused. Restart: No."));
            cfgStack.Children.Add(BuildPolicyRow("Neutral / Reverse Auto:", _cmbNeutRevAction, "Effect: Suspended (hold N/R, accept paddles) or Disarmed. Restart: No."));

            _txtMissedLimit = MakeSmallNumBox("3");
            _txtConfirmTimeout = MakeSmallNumBox("1100");
            _txtStaleTimeout = MakeSmallNumBox("400");
            _txtMinAutoSpeed = MakeSmallNumBox("3.6");
            _txtAutoCooldown = MakeSmallNumBox("0");

            cfgStack.Children.Add(BuildPolicyRow("Missed-Shift Fault Limit:", _txtMissedLimit, "Consecutive genuinely dispatched missed shifts before FAULT (1-10). Restart: No."));
            cfgStack.Children.Add(BuildPolicyRow("Shift Confirm Timeout (ms):", _txtConfirmTimeout, "Max wait for ETS2 gear confirmation after dispatch (400-2500 ms). Restart: No."));
            cfgStack.Children.Add(BuildPolicyRow("Telemetry Stale Timeout (ms):", _txtStaleTimeout, "Safe bounded stale-telemetry disarm threshold (300-1500 ms). Restart: No."));
            cfgStack.Children.Add(BuildPolicyRow("Min Auto-Shift Speed (km/h):", _txtMinAutoSpeed, "Minimum speed for D/S automatic upshifts (0-30 km/h). M mode unaffected. Restart: No."));
            cfgStack.Children.Add(BuildPolicyRow("Auto Cooldown Override (ms):", _txtAutoCooldown, "0 = use D/S mode default; otherwise 150-2000 ms. M mode unaffected. Restart: No."));

            StackPanel chkRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 8) };
            _chkAllowAutoUp = new CheckBox { Content = "Allow Automatic Upshifts (D/S)", IsChecked = true, Foreground = Brushes.White, Margin = new Thickness(0, 0, 20, 0) };
            _chkAllowAutoDown = new CheckBox { Content = "Allow Automatic Downshifts (D/S)", IsChecked = true, Foreground = Brushes.White };
            chkRow.Children.Add(_chkAllowAutoUp);
            chkRow.Children.Add(_chkAllowAutoDown);
            cfgStack.Children.Add(chkRow);

            StackPanel btnRow = new StackPanel { Orientation = Orientation.Horizontal };
            Button btnApplySafety = MakeActionButton("Apply & Save Safety Policies", Color.FromRgb(46, 125, 50));
            btnApplySafety.Click += (s, e) => ApplySafetySettingsFromUi();
            Button btnResetSafety = MakeActionButton("Reset Defaults", Color.FromRgb(71, 85, 105));
            btnResetSafety.Click += (s, e) =>
            {
                SafetyPolicySettings def = SafetyPolicySettings.CreateDefault();
                PopulateSafetySettingsUi(def);
                _controller.ApplySafetyPolicy(def);
                SaveUserSettings();
                _safetyStatusText.Text = "Reset safety policies to safe defaults.";
            };
            _safetyStatusText = new TextBlock { Text = "Changes apply immediately without restart.", Foreground = Brushes.Khaki, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), FontSize = 12 };
            btnRow.Children.Add(btnApplySafety);
            btnRow.Children.Add(btnResetSafety);
            btnRow.Children.Add(_safetyStatusText);
            cfgStack.Children.Add(btnRow);

            cfgBox.Child = cfgStack;
            stack.Children.Add(cfgBox);
            scroll.Content = stack;
            return scroll;
        }

        private UIElement BuildTelemetryDiagnosticsTab()
        {
            Border box = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(28, 34, 45)),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(14),
                Margin = new Thickness(8, 10, 8, 10)
            };
            StackPanel stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = "Live Telemetry, Foreground & Shift Verification Diagnostics", FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Brushes.LightSkyBlue, Margin = new Thickness(0, 0, 0, 10) });

            _diagTelHealthText = new TextBlock { Text = "Telemetry Health: --", FontSize = 13, Margin = new Thickness(0, 3, 0, 3) };
            _diagLastUpdateText = new TextBlock { Text = "Last Successful Telemetry Update: --", FontSize = 13, Margin = new Thickness(0, 3, 0, 3) };
            _diagAgeHzText = new TextBlock { Text = "Telemetry Age & Polling Rate: --", FontSize = 13, Margin = new Thickness(0, 3, 0, 3) };
            _diagFgText = new TextBlock { Text = "Foreground Window & Process: --", FontSize = 13, Foreground = Brushes.Khaki, Margin = new Thickness(0, 3, 0, 3) };
            _diagLastShiftText = new TextBlock { Text = "Last Shift Command & Confirmation Outcome: --", FontSize = 13, Margin = new Thickness(0, 3, 0, 3) };
            _diagMissedText = new TextBlock { Text = "Consecutive Missed-Shift Counter: 0 / 3", FontSize = 13, Foreground = Brushes.LightGreen, Margin = new Thickness(0, 3, 0, 3) };
            _diagInterlockText = new TextBlock { Text = "Active Safety Interlock / Suspension / Warning: None", FontSize = 13, Foreground = Brushes.LightSalmon, Margin = new Thickness(0, 3, 0, 3) };
            _diagPerfText = new TextBlock { Text = "UI & Loop Performance: --", FontSize = 12, Foreground = Brushes.Silver, Margin = new Thickness(0, 8, 0, 3) };

            stack.Children.Add(_diagTelHealthText);
            stack.Children.Add(_diagLastUpdateText);
            stack.Children.Add(_diagAgeHzText);
            stack.Children.Add(_diagFgText);
            stack.Children.Add(_diagLastShiftText);
            stack.Children.Add(_diagMissedText);
            stack.Children.Add(_diagInterlockText);
            stack.Children.Add(_diagPerfText);
            box.Child = stack;
            return box;
        }

        private UIElement BuildDeviceInformationTab()
        {
            Border box = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(28, 34, 45)),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(14),
                Margin = new Thickness(8, 10, 8, 10)
            };
            StackPanel stack = new StackPanel();
            DockPanel header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            Button btnRefresh = MakeSmallButton("Refresh Connected Devices");
            btnRefresh.Click += (s, e) => RefreshDiscoveredDevices();
            DockPanel.SetDock(btnRefresh, Dock.Right);
            header.Children.Add(btnRefresh);
            header.Children.Add(new TextBlock { Text = "Connected Steering Wheels & Game Controllers (XInput + DirectInput/HID)", FontSize = 14, FontWeight = FontWeights.Bold, Foreground = Brushes.LightSkyBlue, VerticalAlignment = VerticalAlignment.Center });
            stack.Children.Add(header);

            _devInfoList = new ListBox
            {
                Height = 160,
                Background = new SolidColorBrush(Color.FromRgb(15, 19, 26)),
                Foreground = Brushes.White,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 10)
            };
            _devInfoActiveText = new TextBlock { Text = "Active Wheel Profile: --", FontSize = 13, Margin = new Thickness(0, 3, 0, 3) };
            _devInfoVehicleText = new TextBlock { Text = "Active ETS2 Vehicle & Gearbox: --", FontSize = 13, Foreground = Brushes.Silver, Margin = new Thickness(0, 3, 0, 3) };
            stack.Children.Add(_devInfoList);
            stack.Children.Add(_devInfoActiveText);
            stack.Children.Add(_devInfoVehicleText);
            box.Child = stack;
            return box;
        }

        private ComboBox MakeActionCombo(bool includeWarning)
        {
            ComboBox cmb = new ComboBox { Width = 115, Margin = new Thickness(0, 0, 10, 0) };
            if (includeWarning) cmb.Items.Add(SafetyPolicyAction.Warning);
            cmb.Items.Add(SafetyPolicyAction.Suspended);
            cmb.Items.Add(SafetyPolicyAction.Disarmed);
            return cmb;
        }

        private StackPanel BuildPolicyRow(string label, FrameworkElement control, string desc)
        {
            StackPanel row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            row.Children.Add(new TextBlock { Text = label, Width = 175, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, FontSize = 12 });
            row.Children.Add(control);
            row.Children.Add(new TextBlock { Text = desc, VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.Silver, FontSize = 11, Margin = new Thickness(8, 0, 0, 0) });
            return row;
        }

        private void PopulateSafetySettingsUi(SafetyPolicySettings sp)
        {
            if (sp == null || _cmbPausedAction == null) return;
            _cmbPausedAction.SelectedItem = sp.GamePausedAction;
            _cmbEngineOffAction.SelectedItem = sp.EngineOffAction;
            _cmbFocusLostAction.SelectedItem = sp.FocusLostAction;
            _cmbNeutRevAction.SelectedItem = sp.NeutralReverseAutoAction;
            _txtMissedLimit.Text = sp.MissedShiftFaultThreshold.ToString(CultureInfo.InvariantCulture);
            _txtConfirmTimeout.Text = sp.ShiftConfirmTimeoutMs.ToString(CultureInfo.InvariantCulture);
            _txtStaleTimeout.Text = sp.TelemetryStaleTimeoutMs.ToString(CultureInfo.InvariantCulture);
            _txtMinAutoSpeed.Text = sp.MinAutoShiftSpeedKmh.ToString("0.#", CultureInfo.InvariantCulture);
            _txtAutoCooldown.Text = sp.AutoGearCooldownMs.ToString(CultureInfo.InvariantCulture);
            _chkAllowAutoUp.IsChecked = sp.AllowAutoUpshift;
            _chkAllowAutoDown.IsChecked = sp.AllowAutoDownshift;
        }

        private void ApplySafetySettingsFromUi()
        {
            SafetyPolicySettings sp = new SafetyPolicySettings
            {
                GamePausedAction = _cmbPausedAction.SelectedItem is SafetyPolicyAction ? (SafetyPolicyAction)_cmbPausedAction.SelectedItem : SafetyPolicyAction.Disarmed,
                EngineOffAction = _cmbEngineOffAction.SelectedItem is SafetyPolicyAction ? (SafetyPolicyAction)_cmbEngineOffAction.SelectedItem : SafetyPolicyAction.Disarmed,
                FocusLostAction = _cmbFocusLostAction.SelectedItem is SafetyPolicyAction ? (SafetyPolicyAction)_cmbFocusLostAction.SelectedItem : SafetyPolicyAction.Disarmed,
                NeutralReverseAutoAction = _cmbNeutRevAction.SelectedItem is SafetyPolicyAction ? (SafetyPolicyAction)_cmbNeutRevAction.SelectedItem : SafetyPolicyAction.Suspended,
                MissedShiftFaultThreshold = (int)ParseFloatOr(_txtMissedLimit.Text, 3f),
                ShiftConfirmTimeoutMs = (int)ParseFloatOr(_txtConfirmTimeout.Text, 1100f),
                TelemetryStaleTimeoutMs = (int)ParseFloatOr(_txtStaleTimeout.Text, 400f),
                MinAutoShiftSpeedKmh = ParseFloatOr(_txtMinAutoSpeed.Text, 3.6f),
                AutoGearCooldownMs = (int)ParseFloatOr(_txtAutoCooldown.Text, 0f),
                AllowAutoUpshift = _chkAllowAutoUp.IsChecked == true,
                AllowAutoDownshift = _chkAllowAutoDown.IsChecked == true
            }.CloneAndClamp();

            PopulateSafetySettingsUi(sp);
            _controller.ApplySafetyPolicy(sp);
            SaveUserSettings();
            _safetyStatusText.Text = "Safety policies applied & saved (mandatory locks preserved).";
        }

        private void PopulateScheduleSettingsUi(TransmissionScheduleSettings sc)
        {
            if (sc == null || _txtDUpLight == null) return;
            _txtDUpLight.Text = sc.DriveUpshiftLightNorm.ToString("0.00", CultureInfo.InvariantCulture);
            _txtDUpHeavy.Text = sc.DriveUpshiftHeavyNorm.ToString("0.00", CultureInfo.InvariantCulture);
            _txtDDnCoast.Text = sc.DriveDownshiftCoastNorm.ToString("0.00", CultureInfo.InvariantCulture);
            _txtDDnBrake.Text = sc.DriveDownshiftBrakingNorm.ToString("0.00", CultureInfo.InvariantCulture);
            _txtDHyst.Text = sc.DriveDownshiftHysteresisNorm.ToString("0.00", CultureInfo.InvariantCulture);
            _txtDCooldown.Text = sc.DriveCooldownMs.ToString(CultureInfo.InvariantCulture);

            _txtSUpLight.Text = sc.SportUpshiftLightNorm.ToString("0.00", CultureInfo.InvariantCulture);
            _txtSUpHeavy.Text = sc.SportUpshiftHeavyNorm.ToString("0.00", CultureInfo.InvariantCulture);
            _txtSDnCoast.Text = sc.SportDownshiftCoastNorm.ToString("0.00", CultureInfo.InvariantCulture);
            _txtSDnBrake.Text = sc.SportDownshiftBrakingNorm.ToString("0.00", CultureInfo.InvariantCulture);
            _txtSHyst.Text = sc.SportDownshiftHysteresisNorm.ToString("0.00", CultureInfo.InvariantCulture);
            _txtSCooldown.Text = sc.SportCooldownMs.ToString(CultureInfo.InvariantCulture);
        }

        private void ApplyScheduleSettingsFromUi()
        {
            TransmissionScheduleSettings sc = new TransmissionScheduleSettings
            {
                DriveUpshiftLightNorm = ParseFloatOr(_txtDUpLight.Text, 0.46f),
                DriveUpshiftHeavyNorm = ParseFloatOr(_txtDUpHeavy.Text, 0.80f),
                DriveDownshiftCoastNorm = ParseFloatOr(_txtDDnCoast.Text, 0.22f),
                DriveDownshiftBrakingNorm = ParseFloatOr(_txtDDnBrake.Text, 0.32f),
                DriveDownshiftHysteresisNorm = ParseFloatOr(_txtDHyst.Text, 0.00f),
                DriveCooldownMs = (int)ParseFloatOr(_txtDCooldown.Text, 450f),
                SportUpshiftLightNorm = ParseFloatOr(_txtSUpLight.Text, 0.60f),
                SportUpshiftHeavyNorm = ParseFloatOr(_txtSUpHeavy.Text, 0.90f),
                SportDownshiftCoastNorm = ParseFloatOr(_txtSDnCoast.Text, 0.34f),
                SportDownshiftBrakingNorm = ParseFloatOr(_txtSDnBrake.Text, 0.48f),
                SportDownshiftHysteresisNorm = ParseFloatOr(_txtSHyst.Text, 0.00f),
                SportCooldownMs = (int)ParseFloatOr(_txtSCooldown.Text, 300f)
            }.CloneAndClamp();

            PopulateScheduleSettingsUi(sc);
            _controller.ApplyScheduleSettings(sc);
            SaveUserSettings();
            _schedStatusText.Text = "D/S scheduling applied & saved (M mode remains independent).";
        }

        private StackPanel BuildAxisRow(string label, ComboBox cmb, string captureKey, CheckBox chkInv, TextBox dzIn, TextBox dzOut, TextBox rawMin, TextBox rawMax)
        {
            StackPanel row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            row.Children.Add(new TextBlock { Text = label, Width = 84, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(cmb);
            Button btnDetect = MakeSmallButton("Detect...");
            btnDetect.Click += (s, e) => StartInputCapture(captureKey);
            Button btnRest = MakeSmallButton("Rest 0%");
            btnRest.Click += (s, e) => CaptureAxisEndpoint(cmb, rawMin, true);
            Button btnFull = MakeSmallButton("Full 100%");
            btnFull.Click += (s, e) => CaptureAxisEndpoint(cmb, rawMax, false);
            row.Children.Add(btnDetect);
            row.Children.Add(btnRest);
            row.Children.Add(btnFull);
            row.Children.Add(chkInv);
            row.Children.Add(new TextBlock { Text = "InDZ:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 2, 0), FontSize = 11 });
            row.Children.Add(dzIn);
            row.Children.Add(new TextBlock { Text = "OutDZ:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 2, 0), FontSize = 11 });
            row.Children.Add(dzOut);
            row.Children.Add(new TextBlock { Text = "Min:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 2, 0), FontSize = 11 });
            row.Children.Add(rawMin);
            row.Children.Add(new TextBlock { Text = "Max:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 2, 0), FontSize = 11 });
            row.Children.Add(rawMax);
            return row;
        }

        private void CaptureAxisEndpoint(ComboBox cmbAxis, TextBox targetBox, bool isRest)
        {
            DashboardSnapshot snap = _controller.LatestSnapshot;
            if (snap == null || snap.RawInput == null || !snap.RawInput.IsConnected)
            {
                _wheelCaptureStatusText.Text = "Connect controller first to calibrate " + (isRest ? "Rest (0%)" : "Full (100%)") + ".";
                return;
            }
            InputAxisSource src = cmbAxis.SelectedItem is InputAxisSource ? (InputAxisSource)cmbAxis.SelectedItem : InputAxisSource.None;
            if (src == InputAxisSource.None) return;

            float val = DirectInputWheelReader.GetDiAxisRawValue(snap.RawInput, src);
            if (val < 0f)
            {
                // XInput axis fallback
                switch (src)
                {
                    case InputAxisSource.RightTrigger: val = snap.RawInput.RightTrigger; break;
                    case InputAxisSource.LeftTrigger: val = snap.RawInput.LeftTrigger; break;
                    case InputAxisSource.LeftStickX: val = snap.RawInput.LeftStickX; break;
                    case InputAxisSource.LeftStickY: val = snap.RawInput.LeftStickY; break;
                    case InputAxisSource.RightStickX: val = snap.RawInput.RightStickX; break;
                    case InputAxisSource.RightStickY: val = snap.RawInput.RightStickY; break;
                    default: return;
                }
            }
            targetBox.Text = ((int)Math.Round(val)).ToString(CultureInfo.InvariantCulture);
            _wheelCaptureStatusText.Text = "Calibrated " + src + " " + (isRest ? "Rest (0%)" : "Full (100%)") + " = " + targetBox.Text + ". Click 'Apply Profile' to activate.";
            ValidateDraftProfileUi();
        }

        private StackPanel BuildButtonRow(string label, ComboBox cmb, string captureKey)
        {
            StackPanel row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            row.Children.Add(new TextBlock { Text = label, Width = 125, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(cmb);
            Button btnDetect = MakeSmallButton("Detect...");
            btnDetect.Click += (s, e) => StartInputCapture(captureKey);
            row.Children.Add(btnDetect);
            return row;
        }

        private ComboBox MakeAxisCombo()
        {
            ComboBox cmb = new ComboBox { Width = 130, Margin = new Thickness(0, 0, 6, 0) };
            foreach (InputAxisSource src in Enum.GetValues(typeof(InputAxisSource))) cmb.Items.Add(src);
            cmb.SelectionChanged += (s, e) => ValidateDraftProfileUi();
            return cmb;
        }

        private ComboBox MakeButtonCombo()
        {
            ComboBox cmb = new ComboBox { Width = 160, Margin = new Thickness(0, 0, 6, 0) };
            foreach (InputButtonSource btn in Enum.GetValues(typeof(InputButtonSource))) cmb.Items.Add(btn);
            cmb.SelectionChanged += (s, e) => ValidateDraftProfileUi();
            return cmb;
        }

        private TextBox MakeSmallNumBox(string text)
        {
            TextBox tb = new TextBox { Width = 46, Text = text };
            tb.TextChanged += (s, e) => ValidateDraftProfileUi();
            return tb;
        }

        private Button MakeSmallButton(string label)
        {
            return new Button
            {
                Content = label,
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(4, 0, 4, 0),
                Background = new SolidColorBrush(Color.FromRgb(55, 65, 81)),
                Foreground = Brushes.White,
                FontSize = 11
            };
        }

        private Button MakeActionButton(string label, Color bg)
        {
            return new Button
            {
                Content = label,
                Padding = new Thickness(12, 7, 12, 7),
                Margin = new Thickness(0, 0, 8, 0),
                Background = new SolidColorBrush(bg),
                Foreground = Brushes.White,
                FontWeight = FontWeights.SemiBold,
                FontSize = 12
            };
        }

        private void RefreshDiscoveredDevices()
        {
            _discoveredDevices = DeviceDiscoveryService.DiscoverConnectedDevices();
            _deviceList.Items.Clear();
            if (_devInfoList != null) _devInfoList.Items.Clear();
            if (_discoveredDevices.Count == 0)
            {
                string emptyMsg = "No connected XInput or DirectInput/HID wheel/gamepad devices detected.";
                _deviceList.Items.Add(emptyMsg);
                if (_devInfoList != null) _devInfoList.Items.Add(emptyMsg);
            }
            else
            {
                for (int i = 0; i < _discoveredDevices.Count; i++)
                {
                    _deviceList.Items.Add(_discoveredDevices[i].DisplayLine);
                    if (_devInfoList != null) _devInfoList.Items.Add(_discoveredDevices[i].DisplayLine);
                }
            }
        }

        private void UseSelectedDiscoveredDevice()
        {
            int idx = _deviceList.SelectedIndex;
            if (idx < 0 || idx >= _discoveredDevices.Count) return;
            DiscoveredDeviceInfo dev = _discoveredDevices[idx];
            string proto = string.IsNullOrEmpty(dev.Protocol) ? "XInput" : dev.Protocol;
            if (_cmbProtocol != null) _cmbProtocol.SelectedItem = proto;
            if (dev.XInputSlot >= 0 && dev.XInputSlot <= 15)
            {
                _cmbSlot.SelectedItem = dev.XInputSlot;
                _txtProfileName.Text = dev.DeviceName + (dev.IsVerifiedCompatible ? " (Verified)" : " (Custom)");
            }
            if (string.Equals(proto, "DirectInput", StringComparison.OrdinalIgnoreCase))
            {
                WheelProfile diDef = DirectInputWheelReader.CreateGenericDirectInputDefault(dev.XInputSlot);
                diDef.ProfileName = dev.DeviceName + " (DirectInput)";
                diDef.DeviceName = dev.DeviceName;
                diDef.UsbVid = dev.UsbVid;
                diDef.UsbPid = dev.UsbPid;
                PopulateWheelConfigFromProfile(diDef);
            }
        }

        private void StartInputCapture(string target)
        {
            _captureTarget = target;
            DashboardSnapshot snap = _controller.LatestSnapshot;
            _captureBaseline = (snap != null) ? snap.RawInput : null;
            _wheelCaptureStatusText.Text = "CAPTURING [" + target + "] — Release pedals first, then press/move the desired control (ESC to cancel)...";
        }

        private void ProcessInteractiveCapture(RawControllerState raw)
        {
            if (string.IsNullOrEmpty(_captureTarget) || raw == null || !raw.IsConnected) return;
            bool isDi = string.Equals(raw.Protocol, "DirectInput", StringComparison.OrdinalIgnoreCase);

            if (_captureTarget == "Accelerator" || _captureTarget == "Brake")
            {
                InputAxisSource detectedAxis = isDi
                    ? DirectInputWheelReader.DetectActiveDiAxis(raw, _captureBaseline)
                    : XInputWheelReader.DetectActiveAxis(raw);
                if (detectedAxis != InputAxisSource.None)
                {
                    if (_captureTarget == "Accelerator") _cmbAccAxis.SelectedItem = detectedAxis;
                    else _cmbBrkAxis.SelectedItem = detectedAxis;

                    // Auto-calibrate linear Rest (Min) & direction (Max) for DirectInput pedals (handles 32767->0, 32767->65535, 65535->0, 0->65535)
                    if (isDi && _captureBaseline != null && _captureBaseline.IsConnected)
                    {
                        float baseVal = DirectInputWheelReader.GetDiAxisRawValue(_captureBaseline, detectedAxis);
                        float curVal = DirectInputWheelReader.GetDiAxisRawValue(raw, detectedAxis);
                        float autoMax = (curVal < baseVal) ? 0f : 65535f;
                        if (_captureTarget == "Accelerator")
                        {
                            _txtAccMin.Text = ((int)Math.Round(baseVal)).ToString(CultureInfo.InvariantCulture);
                            _txtAccMax.Text = ((int)Math.Round(autoMax)).ToString(CultureInfo.InvariantCulture);
                        }
                        else
                        {
                            _txtBrkMin.Text = ((int)Math.Round(baseVal)).ToString(CultureInfo.InvariantCulture);
                            _txtBrkMax.Text = ((int)Math.Round(autoMax)).ToString(CultureInfo.InvariantCulture);
                        }
                        _wheelCaptureStatusText.Text = string.Format("Captured {0} -> {1} (Auto-calibrated Rest={2:F0}, Full={3:F0}). Use 'Rest 0%'/'Full 100%' to fine-tune.",
                            _captureTarget, detectedAxis, baseVal, autoMax);
                    }
                    else
                    {
                        _wheelCaptureStatusText.Text = "Captured " + _captureTarget + " -> " + detectedAxis;
                    }
                    _captureTarget = null;
                    _captureBaseline = null;
                }
            }
            else
            {
                InputButtonSource detectedBtn = isDi
                    ? DirectInputWheelReader.DetectPressedDiButton(raw.DiButtonsMask)
                    : XInputWheelReader.DetectPressedButton(raw.ButtonsMask);
                if (detectedBtn != InputButtonSource.None)
                {
                    if (_captureTarget == "LeftPaddle") _cmbLeftPaddle.SelectedItem = detectedBtn;
                    else if (_captureTarget == "RightPaddle") _cmbRightPaddle.SelectedItem = detectedBtn;
                    else if (_captureTarget == "ModeButton") _cmbModeButton.SelectedItem = detectedBtn;
                    _wheelCaptureStatusText.Text = "Captured " + _captureTarget + " -> " + detectedBtn;
                    _captureTarget = null;
                }
            }
        }

        private void PopulateWheelConfigFromProfile(WheelProfile p)
        {
            if (p == null) p = WheelProfile.CreateRampageV900SDefault();
            _suppressProfileValidation = true;
            try
            {
                _txtProfileName.Text = p.ProfileName ?? "Custom Profile";
                if (_cmbProtocol != null)
                    _cmbProtocol.SelectedItem = string.Equals(p.Protocol, "DirectInput", StringComparison.OrdinalIgnoreCase) ? "DirectInput" : "XInput";
                _cmbSlot.SelectedItem = p.SlotIndex;
                _cmbAccAxis.SelectedItem = p.Accelerator != null ? p.Accelerator.Source : InputAxisSource.RightTrigger;
                _chkAccInvert.IsChecked = p.Accelerator != null && p.Accelerator.Inverted;
                _txtAccInnerDz.Text = (p.Accelerator != null ? p.Accelerator.InnerDeadzone : 0.03f).ToString("0.###", CultureInfo.InvariantCulture);
                _txtAccOuterDz.Text = (p.Accelerator != null ? p.Accelerator.OuterDeadzone : 0.02f).ToString("0.###", CultureInfo.InvariantCulture);
                _txtAccMin.Text = (p.Accelerator != null ? p.Accelerator.RawMin : 0f).ToString("0.###", CultureInfo.InvariantCulture);
                _txtAccMax.Text = (p.Accelerator != null ? p.Accelerator.RawMax : 255f).ToString("0.###", CultureInfo.InvariantCulture);

                _cmbBrkAxis.SelectedItem = p.Brake != null ? p.Brake.Source : InputAxisSource.LeftTrigger;
                _chkBrkInvert.IsChecked = p.Brake != null && p.Brake.Inverted;
                _txtBrkInnerDz.Text = (p.Brake != null ? p.Brake.InnerDeadzone : 0.03f).ToString("0.###", CultureInfo.InvariantCulture);
                _txtBrkOuterDz.Text = (p.Brake != null ? p.Brake.OuterDeadzone : 0.02f).ToString("0.###", CultureInfo.InvariantCulture);
                _txtBrkMin.Text = (p.Brake != null ? p.Brake.RawMin : 0f).ToString("0.###", CultureInfo.InvariantCulture);
                _txtBrkMax.Text = (p.Brake != null ? p.Brake.RawMax : 255f).ToString("0.###", CultureInfo.InvariantCulture);

                _cmbLeftPaddle.SelectedItem = p.LeftPaddle;
                _cmbRightPaddle.SelectedItem = p.RightPaddle;
                _cmbModeButton.SelectedItem = p.OptionalModeButton;
            }
            finally
            {
                _suppressProfileValidation = false;
            }
            ValidateDraftProfileUi();
        }

        private WheelProfile BuildDraftProfileFromUi()
        {
            WheelProfile active = _controller.GetActiveWheelProfile() ?? WheelProfile.CreateRampageV900SDefault();
            int slot = _cmbSlot.SelectedItem is int ? (int)_cmbSlot.SelectedItem : 0;
            InputAxisSource accSrc = _cmbAccAxis.SelectedItem is InputAxisSource ? (InputAxisSource)_cmbAccAxis.SelectedItem : InputAxisSource.None;
            InputAxisSource brkSrc = _cmbBrkAxis.SelectedItem is InputAxisSource ? (InputAxisSource)_cmbBrkAxis.SelectedItem : InputAxisSource.None;
            InputButtonSource lp = _cmbLeftPaddle.SelectedItem is InputButtonSource ? (InputButtonSource)_cmbLeftPaddle.SelectedItem : InputButtonSource.None;
            InputButtonSource rp = _cmbRightPaddle.SelectedItem is InputButtonSource ? (InputButtonSource)_cmbRightPaddle.SelectedItem : InputButtonSource.None;
            InputButtonSource mb = _cmbModeButton.SelectedItem is InputButtonSource ? (InputButtonSource)_cmbModeButton.SelectedItem : InputButtonSource.None;

            string proto = (_cmbProtocol != null && _cmbProtocol.SelectedItem is string) ? (string)_cmbProtocol.SelectedItem : "XInput";
            return new WheelProfile
            {
                SchemaVersion = 1,
                ProfileId = active.ProfileId ?? "custom_wheel_profile",
                ProfileName = (_txtProfileName.Text ?? "").Trim(),
                DeviceName = active.DeviceName ?? (proto == "DirectInput" ? "DirectInput Wheel" : "Generic XInput Wheel"),
                Protocol = proto,
                SlotIndex = slot,
                UsbVid = active.UsbVid ?? "",
                UsbPid = active.UsbPid ?? "",
                IsVerifiedCompatible = proto == "XInput" && active.IsVerifiedCompatible && accSrc == InputAxisSource.RightTrigger && brkSrc == InputAxisSource.LeftTrigger && lp == InputButtonSource.LeftShoulder_LB && rp == InputButtonSource.RightShoulder_RB,
                PaddleDebounceMs = _controller.Config.PaddleDebounceMs,
                Accelerator = new AxisMapping
                {
                    Source = accSrc,
                    Inverted = _chkAccInvert.IsChecked == true,
                    InnerDeadzone = ParseFloatOr(_txtAccInnerDz.Text, -1f),
                    OuterDeadzone = ParseFloatOr(_txtAccOuterDz.Text, -1f),
                    RawMin = ParseFloatOr(_txtAccMin.Text, 0f),
                    RawMax = ParseFloatOr(_txtAccMax.Text, 255f)
                },
                Brake = new AxisMapping
                {
                    Source = brkSrc,
                    Inverted = _chkBrkInvert.IsChecked == true,
                    InnerDeadzone = ParseFloatOr(_txtBrkInnerDz.Text, -1f),
                    OuterDeadzone = ParseFloatOr(_txtBrkOuterDz.Text, -1f),
                    RawMin = ParseFloatOr(_txtBrkMin.Text, 0f),
                    RawMax = ParseFloatOr(_txtBrkMax.Text, 255f)
                },
                LeftPaddle = lp,
                RightPaddle = rp,
                OptionalModeButton = mb
            };
        }

        private static float ParseFloatOr(string s, float fallback)
        {
            float v;
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : fallback;
        }

        private ProfileValidationResult ValidateDraftProfileUi()
        {
            if (_suppressProfileValidation || _wheelValidationBorder == null)
                return new ProfileValidationResult();

            WheelProfile draft = BuildDraftProfileFromUi();
            ProfileValidationResult res = WheelProfileValidator.Validate(draft);
            UiDiffHelper.SetBg(_wheelValidationBorder, res.IsValid ? BrushValidBg : BrushInvalidBg);
            UiDiffHelper.SetText(_wheelValidationText, res.IsValid
                ? ("Profile Valid — " + (draft.IsVerifiedCompatible ? "VERIFIED COMPATIBLE (Rampage V900-S)" : "Custom / Unverified Hardware Profile"))
                : ("Invalid Profile (cannot activate): " + res.Summary));
            return res;
        }

        private void ApplyDraftWheelProfile()
        {
            WheelProfile draft = BuildDraftProfileFromUi();
            ProfileValidationResult res = _controller.ApplyWheelProfile(draft);
            if (!res.IsValid)
            {
                MessageBox.Show("Cannot apply invalid wheel profile:\n\n" + res.Summary, "Invalid Wheel Profile", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            _wheelCaptureStatusText.Text = "Applied profile: " + draft.ProfileName + " (Controller disarmed for safety if previously armed).";
        }

        private void SaveWheelProfileToDefaultDir()
        {
            WheelProfile draft = BuildDraftProfileFromUi();
            ProfileValidationResult res = WheelProfileValidator.Validate(draft);
            if (!res.IsValid)
            {
                MessageBox.Show("Fix validation errors before saving:\n\n" + res.Summary, "Invalid Wheel Profile", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!Directory.Exists(_profilesDir)) Directory.CreateDirectory(_profilesDir);
            string safeName = string.IsNullOrWhiteSpace(draft.ProfileName) ? "custom_profile" : draft.ProfileName;
            foreach (char c in Path.GetInvalidFileNameChars()) safeName = safeName.Replace(c, '_');
            string path = Path.Combine(_profilesDir, safeName + ".json");
            WheelProfileStore.Save(path, draft);
            _activeWheelProfilePath = path;
            SaveUserSettings();
            _controller.ApplyWheelProfile(draft);
            _wheelCaptureStatusText.Text = "Saved & applied profile: " + path;
        }

        private void LoadOrImportWheelProfile(bool isImport)
        {
            OpenFileDialog dlg = new OpenFileDialog
            {
                Title = isImport ? "Import Wheel Profile JSON" : "Load Saved Wheel Profile",
                Filter = "JSON Wheel Profiles (*.json)|*.json|All Files (*.*)|*.*",
                InitialDirectory = Directory.Exists(_profilesDir) ? _profilesDir : Environment.CurrentDirectory
            };
            if (dlg.ShowDialog(this) != true) return;

            WheelProfile loaded;
            if (!WheelProfileStore.TryLoad(dlg.FileName, out loaded))
            {
                MessageBox.Show("Failed to load wheel profile (invalid or corrupted JSON file).", "Wheel Profile Error", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            ProfileValidationResult val = WheelProfileValidator.Validate(loaded);
            if (!val.IsValid)
            {
                MessageBox.Show("Loaded wheel profile failed validation:\n\n" + val.Summary, "Invalid Wheel Profile", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            PopulateWheelConfigFromProfile(loaded);
            _controller.ApplyWheelProfile(loaded);
            _activeWheelProfilePath = dlg.FileName;
            SaveUserSettings();
            _wheelCaptureStatusText.Text = (isImport ? "Imported: " : "Loaded: ") + dlg.FileName;
        }

        private void ExportWheelProfile()
        {
            WheelProfile draft = BuildDraftProfileFromUi();
            ProfileValidationResult res = WheelProfileValidator.Validate(draft);
            if (!res.IsValid)
            {
                MessageBox.Show("Fix validation errors before exporting:\n\n" + res.Summary, "Invalid Wheel Profile", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            SaveFileDialog dlg = new SaveFileDialog
            {
                Title = "Export Wheel Profile JSON",
                Filter = "JSON Wheel Profiles (*.json)|*.json",
                FileName = "wheel_profile.json",
                InitialDirectory = Directory.Exists(_profilesDir) ? _profilesDir : Environment.CurrentDirectory
            };
            if (dlg.ShowDialog(this) != true) return;
            WheelProfileStore.Save(dlg.FileName, draft);
            _wheelCaptureStatusText.Text = "Exported profile to: " + dlg.FileName;
        }

        private void ResetToRampageV900SDefault()
        {
            WheelProfile def = WheelProfile.CreateRampageV900SDefault();
            PopulateWheelConfigFromProfile(def);
            _controller.ApplyWheelProfile(def);
            _activeWheelProfilePath = "";
            SaveUserSettings();
            _wheelCaptureStatusText.Text = "Reset to verified Rampage V900-S default profile.";
        }

        private void SaveUserSettings()
        {
            AppSettingsStore.Save(_settingsPath, new AppUserSettings
            {
                SchemaVersion = 2,
                EnableInGameHud = _hudEnabled,
                ActiveWheelProfilePath = _activeWheelProfilePath ?? "",
                SafetyPolicy = _controller.GetSafetyPolicy(),
                ScheduleSettings = _controller.GetScheduleSettings()
            });
        }

        private Button MakeModeButton(string label, DrivingMode mode)
        {
            Button btn = new Button
            {
                Content = label,
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 6, 0),
                Background = new SolidColorBrush(Color.FromRgb(45, 55, 72)),
                Foreground = Brushes.White,
                FontWeight = FontWeights.SemiBold
            };
            btn.Click += (s, e) => _controller.SetMode(mode);
            return btn;
        }

        private void SetHudEnabled(bool enabled)
        {
            _hudEnabled = enabled;
            SaveUserSettings();
            _controller.LogDiagnostic("hud_setting", "enableInGameHud=" + _hudEnabled);
            if (!_hudEnabled)
            {
                CloseOverlayIfOpen();
            }
        }

        private void CloseOverlayIfOpen()
        {
            if (_overlay != null)
            {
                try { _overlay.Close(); } catch { }
                _overlay = null;
            }
        }

        private void UpdateOptionalOverlayVisibility(DashboardSnapshot snap)
        {
            if (!_hudEnabled)
            {
                CloseOverlayIfOpen();
                return;
            }

            bool shouldShow = HudVisibilityPolicy.ShouldOverlayBeVisible(_hudEnabled, snap.IsEts2Foreground);
            if (shouldShow)
            {
                if (_overlay == null)
                    _overlay = new OverlayWindow(_controller);
                _overlay.ShowNoActivate();
            }
            else if (_overlay != null)
            {
                _overlay.HideNoActivate();
            }
        }

        private void RefreshUi()
        {
            DashboardSnapshot snap = _controller.LatestSnapshot;
            if (snap == null) return;

            UpdateOptionalOverlayVisibility(snap);

            TelemetrySnapshot tel = snap.Telemetry;
            InputSnapshot inp = snap.Input;
            TcuTickResult tcu = snap.Tcu;

            // Visually distinct banner for Faulted, Suspended, Disarmed, Armed Dry-Run, and Armed Live
            if (tcu.State == TcuState.Faulted)
            {
                UiDiffHelper.SetBg(_bannerBorder, BrushBannerFaulted);
                UiDiffHelper.SetText(_bannerText, "FAULTED — CONTROL HALTED (DISARMED)");
                UiDiffHelper.SetText(_bannerSubText, (tcu.LastDisarmReason ?? "Faulted") + " | Click 'Reset Fault' or re-ARM after checking ETS2.");
            }
            else if (!tcu.IsArmed)
            {
                UiDiffHelper.SetBg(_bannerBorder, BrushBannerDisarmed);
                UiDiffHelper.SetText(_bannerText, "TELEMETRY-ONLY (DISARMED)");
                UiDiffHelper.SetText(_bannerSubText, "Safe passive monitoring. Hold LB+RB 0.5s or click ARM to enable.");
            }
            else if (tcu.State == TcuState.Suspended)
            {
                UiDiffHelper.SetBg(_bannerBorder, BrushBannerSuspended);
                UiDiffHelper.SetText(_bannerText, "ARMED — SUSPENDED (LIVE INPUT BLOCKED)");
                UiDiffHelper.SetText(_bannerSubText, tcu.SuspendedReason ?? "Temporarily suspended by safety policy.");
            }
            else if (snap.IsDryRun)
            {
                UiDiffHelper.SetBg(_bannerBorder, BrushBannerDryRun);
                UiDiffHelper.SetText(_bannerText, "ARMED — DRY-RUN MODE (NO LIVE INPUT)");
                UiDiffHelper.SetText(_bannerSubText, "TCU decisions active and logged (" + snap.DryRunCount + " logged), zero OS keys sent.");
            }
            else
            {
                UiDiffHelper.SetBg(_bannerBorder, BrushBannerLive);
                UiDiffHelper.SetText(_bannerText, "ARMED — LIVE CONTROL ACTIVE");
                UiDiffHelper.SetText(_bannerSubText, "Live SendInput enabled (" + snap.LiveShiftCount + " shifts sent). Press ESC / F12 or EMERGENCY DISARM.");
            }

            // Separate Actual ETS2 Gear vs Controller Mode
            UiDiffHelper.SetText(_gearText, tel.EngineGear == 0 ? "N" : (tel.EngineGear < 0 ? (tel.EngineGear == -1 ? "R" : "R" + (-tel.EngineGear)) : tel.EngineGear.ToString()));
            UiDiffHelper.SetText(_modeBadgeText, tcu.Mode == DrivingMode.D ? "D (Drive)" : (tcu.Mode == DrivingMode.S ? "S (Sport)" : "M (Manual)"));
            UiDiffHelper.SetText(_stateSubText, tcu.State.ToString());
            UiDiffHelper.SetText(_speedText, string.Format("{0:F1} km/h", tel.SpeedKmh));

            // RPM & Pedals
            float rpmPct = (tel.RpmLimit > 100f) ? Math.Min(100f, Math.Max(0f, (tel.EngineRpm / tel.RpmLimit) * 100f)) : 0f;
            UiDiffHelper.SetText(_rpmText, string.Format("RPM: {0:F0} / {1:F0}  (Idle est: {2:F0})", tel.EngineRpm, tel.RpmLimit, tcu.EstimatedIdleRpm));
            UiDiffHelper.SetBar(_rpmBar, rpmPct, rpmPct > 88f ? Brushes.OrangeRed : (rpmPct > 72f ? Brushes.Gold : Brushes.LimeGreen));

            UiDiffHelper.SetText(_throttleText, string.Format("Accelerator: {0:F0}%   (dAcc/dt: {1:+0.0;-0.0;0.0}/s)  Wheel={2}",
                inp.ThrottleNormalized * 100f, inp.ThrottleRatePerSec,
                inp.IsConnected ? ((snap.ActiveWheelProfileName ?? "Controller") + " Slot " + inp.SlotIndex) : "DISCONNECTED"));
            UiDiffHelper.SetBar(_throttleBar, inp.ThrottleNormalized * 100f);

            UiDiffHelper.SetText(_brakeText, string.Format("Brake: {0:F0}%   Paddles: Left={1} Right={2}",
                inp.BrakeNormalized * 100f, inp.LeftPaddleHeld ? "DOWN" : "up", inp.RightPaddleHeld ? "DOWN" : "up"));
            UiDiffHelper.SetBar(_brakeBar, inp.BrakeNormalized * 100f);

            // Live input testing & interactive capture on Universal Wheel Configuration tab
            if (snap.RawInput != null)
            {
                ProcessInteractiveCapture(snap.RawInput);
                if (_wheelDetectedInputText != null)
                {
                    UiDiffHelper.SetText(_wheelDetectedInputText, "Currently Detected Input: " +
                        (snap.RawInput.IsConnected ? (snap.RawInput.ActiveInputSummary ?? "Idle") : "Controller Disconnected"));
                    UiDiffHelper.SetText(_wheelTestAccText, string.Format("Mapped Accelerator: {0:F0}%", inp.ThrottleNormalized * 100f));
                    UiDiffHelper.SetBar(_wheelTestAccBar, inp.ThrottleNormalized * 100f);
                    UiDiffHelper.SetText(_wheelTestBrkText, string.Format("Mapped Brake: {0:F0}%", inp.BrakeNormalized * 100f));
                    UiDiffHelper.SetBar(_wheelTestBrkBar, inp.BrakeNormalized * 100f);
                    UiDiffHelper.SetText(_wheelTestPaddlesText, string.Format("Mapped Paddles: Left={0} | Right={1} | Connected={2} | ProfileValid={3}",
                        inp.LeftPaddleHeld ? "DOWN" : "UP", inp.RightPaddleHeld ? "DOWN" : "UP",
                        inp.IsConnected ? "YES" : "NO", snap.IsWheelProfileValid ? "YES" : "NO"));
                }
            }

            // Status lines + lightweight performance diagnostics
            UiDiffHelper.SetText(_vehicleText, string.Format("Vehicle: {0} {1} | Profile: {2} | Gears: {3}F/{4}R | Shifter: {5} | Engine: {6} | Paused: {7}",
                tel.TruckBrand, tel.TruckName, snap.ActiveProfileName, tel.ForwardGearCount, tel.ReverseGearCount,
                string.IsNullOrEmpty(tel.ShifterType) ? "?" : tel.ShifterType,
                tel.EngineEnabled ? "ON" : "OFF", tel.GamePaused ? "YES" : "NO"));

            FreezeRootCause diag = FreezeDiagnosticsClassifier.Classify(
                snap.TelemetryFreshnessMs, _controller.Config.TelemetryStaleTimeoutMs,
                snap.ForegroundCheckDurationMs, _lastDispLatencyMs, 0, 1200);
            if (diag != _lastDiagnosis)
            {
                _lastDiagnosis = diag;
                _controller.LogDiagnostic("perf_diagnosis",
                    string.Format("cause={0} uiHz={1:F1} dispMs={2:F1} pollMs={3:F1} fgMs={4:F2} loopMs={5:F1} missed={6}",
                        diag, _currentUiHz, _lastDispLatencyMs, snap.TelemetryPollDurationMs,
                        snap.ForegroundCheckDurationMs, snap.ControllerTickDurationMs, _missedUiIntervals));
            }

            string freshStr = snap.TelemetryFreshnessMs == long.MaxValue ? "OFFLINE" : snap.TelemetryFreshnessMs + " ms";
            UiDiffHelper.SetText(_freshnessText, string.Format(
                "Tel: {0} ({1}) | Poll: {2:F1}ms | Loop: {3:F1}ms | UI: {4:F1}Hz (Disp {5:F1}ms, Miss {6}) | ETS2 FG: {7}",
                tel.IsConnected ? "OK" : "OFF", freshStr, snap.TelemetryPollDurationMs,
                snap.ControllerTickDurationMs, _currentUiHz, _lastDispLatencyMs, _missedUiIntervals,
                snap.IsEts2Foreground ? "YES" : "NO"));

            // Live LB / RB badges & ARM gesture progress
            UiDiffHelper.SetBg(_lbBadge, inp.LeftPaddleHeld ? BrushBadgePressed : BrushBadgeIdle);
            UiDiffHelper.SetText(_lbBadgeText, inp.LeftPaddleHeld ? "LB (Left Paddle): PRESSED" : "LB (Left Paddle): UP");
            UiDiffHelper.SetFg(_lbBadgeText, inp.LeftPaddleHeld ? Brushes.White : Brushes.LightGray);

            UiDiffHelper.SetBg(_rbBadge, inp.RightPaddleHeld ? BrushBadgePressed : BrushBadgeIdle);
            UiDiffHelper.SetText(_rbBadgeText, inp.RightPaddleHeld ? "RB (Right Paddle): PRESSED" : "RB (Right Paddle): UP");
            UiDiffHelper.SetFg(_rbBadgeText, inp.RightPaddleHeld ? Brushes.White : Brushes.LightGray);

            if (tcu.ArmGestureInProgress)
            {
                UiDiffHelper.SetBg(_armGestureBanner, BrushArmActive);
                UiDiffHelper.SetText(_armGestureText, string.Format("ARM GESTURE DETECTED — HOLD ({0}/{1} ms)", tcu.ArmGestureHoldElapsedMs, tcu.ArmGestureHoldRequiredMs));
                UiDiffHelper.SetFg(_armGestureText, Brushes.White);
                _armGestureBar.Maximum = Math.Max(1, tcu.ArmGestureHoldRequiredMs);
                UiDiffHelper.SetBar(_armGestureBar, Math.Min(tcu.ArmGestureHoldRequiredMs, tcu.ArmGestureHoldElapsedMs));
            }
            else
            {
                UiDiffHelper.SetBg(_armGestureBanner, BrushArmIdle);
                UiDiffHelper.SetText(_armGestureText, "ARM Gesture (Hold LB+RB 500ms): Idle");
                UiDiffHelper.SetFg(_armGestureText, Brushes.LightGray);
                UiDiffHelper.SetBar(_armGestureBar, 0);
            }

            UiDiffHelper.SetText(_pendingTransitionText, "Pending Gear Transition: " + (string.IsNullOrEmpty(tcu.PendingTransition) ? "None" : tcu.PendingTransition));
            UiDiffHelper.SetText(_interlockText, "Safety Interlock: " + (string.IsNullOrEmpty(tcu.SafetyInterlockReason) ? "CLEAR" : tcu.SafetyInterlockReason));
            UiDiffHelper.SetText(_lastDisarmText, "Last Disarm / Safety Reason: " + (string.IsNullOrEmpty(tcu.LastDisarmReason) ? "None" : tcu.LastDisarmReason));
            UiDiffHelper.SetText(_lastShiftText, "Last Shift Request: " + snap.LastShiftSummary);

            // Telemetry Diagnostics & Device Information tabs (diff-only updates)
            if (_diagTelHealthText != null)
            {
                UiDiffHelper.SetText(_diagTelHealthText, "Telemetry Health: " + snap.TelemetryHealth + " (Connected=" + (tel.IsConnected ? "YES" : "NO") + ", Paused=" + (tel.GamePaused ? "YES" : "NO") + ", Engine=" + (tel.EngineEnabled ? "ON" : "OFF") + ")");
                string lastUpd = snap.LastSuccessfulTelemetryUtc == DateTime.MinValue ? "Never" : snap.LastSuccessfulTelemetryUtc.ToLocalTime().ToString("HH:mm:ss.fff");
                UiDiffHelper.SetText(_diagLastUpdateText, "Last Successful Telemetry Update: " + lastUpd);
                UiDiffHelper.SetText(_diagAgeHzText, string.Format("Telemetry Age: {0} | Poll Rate: {1:F1} Hz | HTTP Latency: {2:F2} ms", freshStr, snap.TelemetryPollHz, snap.TelemetryPollDurationMs));
                UiDiffHelper.SetText(_diagFgText, string.Format("Foreground Process: '{0}' | Decision: {1} | Live Input Authorized: {2}", snap.ForegroundProcessName ?? "", snap.ForegroundDecision, snap.IsEts2Foreground ? "YES" : "NO"));
                UiDiffHelper.SetText(_diagLastShiftText, string.Format("Last Shift: {0} | Confirmation Outcome: {1}", snap.LastShiftSummary, tcu.LastOutcome));
                UiDiffHelper.SetText(_diagMissedText, string.Format("Consecutive Missed Shifts: {0} / {1}", tcu.ConsecutiveMissedShifts, tcu.MaxConsecutiveMissedShifts));
                string activeBlock = !string.IsNullOrEmpty(tcu.SuspendedReason) ? tcu.SuspendedReason
                    : (!string.IsNullOrEmpty(tcu.ActiveWarningMessage) ? tcu.ActiveWarningMessage
                    : (string.IsNullOrEmpty(tcu.SafetyInterlockReason) ? "None (Clear)" : tcu.SafetyInterlockReason));
                UiDiffHelper.SetText(_diagInterlockText, "Active Interlock / Suspension / Warning: " + activeBlock);
                UiDiffHelper.SetText(_diagPerfText, string.Format("UI: {0:F1} Hz | Disp Latency: {1:F1} ms | Loop: {2:F1} ms | Diagnosis: {3}", _currentUiHz, _lastDispLatencyMs, snap.ControllerTickDurationMs, _lastDiagnosis));
            }
            if (_devInfoActiveText != null)
            {
                string rawProto = (snap.RawInput != null && !string.IsNullOrEmpty(snap.RawInput.Protocol)) ? snap.RawInput.Protocol : "XInput";
                UiDiffHelper.SetText(_devInfoActiveText, string.Format("Active Wheel Profile: {0} | Protocol: {1} | Slot: {2} | Connected: {3} | Valid: {4}",
                    snap.ActiveWheelProfileName ?? "Unknown", rawProto, inp.SlotIndex, inp.IsConnected ? "YES" : "NO", snap.IsWheelProfileValid ? "YES" : "NO"));
                UiDiffHelper.SetText(_devInfoVehicleText, string.Format("ETS2 Vehicle: {0} {1} | Gears: {2}F/{3}R | Shifter: {4} | RPM Limit: {5:F0}",
                    tel.TruckBrand, tel.TruckName, tel.ForwardGearCount, tel.ReverseGearCount, tel.ShifterType, tel.RpmLimit));
            }

            string line;
            while (_controller.TryDequeueLog(out line))
            {
                _logList.Items.Insert(0, line);
                while (_logList.Items.Count > 80) _logList.Items.RemoveAt(_logList.Items.Count - 1);
            }
        }

        [STAThread]
        public static void LaunchApp(TcuConfig config, string logDir, string settingsPath)
        {
            // Critical fix for Borderless Fullscreen DX11: force process-wide SoftwareOnly WPF rendering
            // so neither DashboardWindow nor OverlayWindow stalls on D3D9Ex vs ETS2 DX11 GPU composition.
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

            // Load persisted wheel profile, safety policies & D/S scheduling; otherwise use safe verified defaults
            WheelProfile initialWheelProfile = WheelProfile.CreateRampageV900SDefault();
            AppUserSettings saved = AppSettingsStore.Load(settingsPath);
            if (saved.SafetyPolicy != null)
            {
                config.SafetyPolicy = saved.SafetyPolicy.CloneAndClamp();
                config.TelemetryStaleTimeoutMs = config.SafetyPolicy.TelemetryStaleTimeoutMs;
                config.ShiftVerifyTimeoutMs = config.SafetyPolicy.ShiftConfirmTimeoutMs;
                config.MaxConsecutiveMissedShifts = config.SafetyPolicy.MissedShiftFaultThreshold;
            }
            if (saved.ScheduleSettings != null)
            {
                config.ScheduleSettings = saved.ScheduleSettings.CloneAndClamp();
            }
            if (!string.IsNullOrWhiteSpace(saved.ActiveWheelProfilePath) && File.Exists(saved.ActiveWheelProfilePath))
            {
                WheelProfile loaded;
                if (WheelProfileStore.TryLoad(saved.ActiveWheelProfilePath, out loaded) && WheelProfileValidator.Validate(loaded).IsValid)
                    initialWheelProfile = loaded;
            }

            VirtualTcuController ctrl = new VirtualTcuController(config, logDir, initialWheelProfile);
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                try
                {
                    ctrl.EmergencyDisarm("Unhandled AppDomain exception");
                    ctrl.LogDiagnostic("unhandled_exception", e.ExceptionObject != null ? e.ExceptionObject.ToString() : "unknown");
                }
                catch { }
            };

            ctrl.Start();
            Application app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            app.DispatcherUnhandledException += (s, e) =>
            {
                try
                {
                    ctrl.EmergencyDisarm("Unhandled UI exception");
                    ctrl.LogDiagnostic("dispatcher_unhandled_exception", e.Exception != null ? e.Exception.ToString() : "unknown");
                }
                catch { }
            };
            DashboardWindow mainWin = new DashboardWindow(ctrl, settingsPath);
            app.MainWindow = mainWin;
            app.Run(mainWin);
        }
    }
}
