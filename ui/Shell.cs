// Native Windows taskbar placement, non-activating popup, and engine stream host.
// Target: C# 5 / .NET Framework 4.8 WPF.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace BetterMonitor
{
    public sealed class Shell : IDisposable
    {
        private readonly MonitorView _view;
        private readonly Window _stripWindow;
        private readonly Window _panelWindow;
        private readonly DispatcherTimer _placementTimer;
        private readonly DispatcherTimer _leaveTimer;
        private readonly DispatcherTimer _hoverTimer;
        private readonly DispatcherTimer _motionTimer;
        private Process _engine;
        private bool _disposed;
        private bool _panelTargetVisible;
        private bool _pointerStrip;
        private bool _pointerPanel;
        private IntPtr _taskbar;
        private int _horizontalOffset;
        private int _motionX;
        private RECT _lastStripRect;
        private bool _hasStripRect;
        private double _motionFrom;
        private double _motionTo;
        private double _motionOpacityFrom;
        private double _motionOpacityTo;
        private long _motionStart;
        private const int GraceMilliseconds = 180;
        private const int MotionMilliseconds = 190;
        private int StripWidth { get { return (int)Math.Round(294 * _preferences.StripScalePercent / 100.0); } }
        private int StripHeight { get { return (int)Math.Round(38 * _preferences.StripScalePercent / 100.0); } }
        private readonly string _settingsPath;
        private Preferences _preferences;
        private readonly Forms.NotifyIcon _tray;
        private readonly Alerts _alerts;
        private SettingsWindow _settingsWindow;
        private Point _dragOrigin;
        private int _dragOffset;
        private bool _taskbarDragArmed;
        private bool _suppressNextClick;
        private bool _stripDragMoved;
        private bool _floatingDragActive;
        private string _floatingPositionPath;
        private bool _dashboardOpen;
        private readonly bool _firstRun;

        public Shell(MonitorView view)
        {
            if (view == null) throw new ArgumentNullException("view");
            _view = view;
            _settingsPath = Path.Combine(Preferences.SettingsDirectory, "offset.txt");
            _floatingPositionPath = Path.Combine(Preferences.SettingsDirectory, "floating.txt");
            _firstRun = !File.Exists(Path.Combine(Preferences.SettingsDirectory, "settings.json"));
            _preferences = Preferences.Load();
            _view.ApplyPreferences(_preferences);
            LoadOffset();
            view.Strip.LayoutTransform = new ScaleTransform(_preferences.StripScalePercent / 100.0, _preferences.StripScalePercent / 100.0);
            _stripWindow = NewWindow("BetterMonitor", view.Strip, StripWidth, StripHeight);
            _panelWindow = NewWindow("BetterMonitor details", view.Panel, 360, 450);
            AutomationProperties.SetName(_stripWindow, "BetterMonitor");
            AutomationProperties.SetAutomationId(_stripWindow, "BetterMonitorStripWindow");
            AutomationProperties.SetName(view.Strip, "BetterMonitor system and Codex status");
            AutomationProperties.SetAutomationId(view.Strip, "BetterMonitorStrip");
            AutomationProperties.SetName(_panelWindow, "BetterMonitor details");
            AutomationProperties.SetAutomationId(_panelWindow, "BetterMonitorDetailsWindow");
            AutomationProperties.SetName(view.Panel, "BetterMonitor details panel");
            AutomationProperties.SetAutomationId(view.Panel, "BetterMonitorDetails");

            _stripWindow.SourceInitialized += OnSourceInitialized;
            _panelWindow.SourceInitialized += OnSourceInitialized;
            _panelWindow.Closing += OnPanelClosing;
            _panelWindow.SizeChanged += OnPanelSizeChanged;
            _stripWindow.MouseEnter += delegate { _pointerStrip = true; _leaveTimer.Stop(); };
            _stripWindow.MouseLeave += delegate { _pointerStrip = false; ScheduleLeave(); };
            _panelWindow.MouseEnter += delegate { _pointerPanel = true; _leaveTimer.Stop(); };
            _panelWindow.MouseLeave += delegate { _pointerPanel = false; if (!_dashboardOpen) ScheduleLeave(); };
            _stripWindow.MouseMove += OnStripDrag;
            _stripWindow.PreviewMouseLeftButtonDown += OnStripPreviewClick;
            _stripWindow.MouseLeftButtonUp += OnStripClick;
            _stripWindow.LostMouseCapture += OnStripLostMouseCapture;
            _stripWindow.MouseRightButtonUp += ShowContextMenu;
            _stripWindow.MouseWheel += OnStripWheel;
            _panelWindow.MouseRightButtonUp += ShowContextMenu;
            _view.DismissRequested += delegate { DismissDashboard(true); };
            _stripWindow.LocationChanged += delegate { if (_preferences.Placement == "floating") { SaveFloatingPosition(); if (_floatingDragActive) _stripDragMoved = true; } };
            _stripWindow.MouseLeftButtonDown += OnStripDragStart;

            _placementTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
            _placementTimer.Tick += delegate { PlaceOrHide(); };
            _leaveTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(GraceMilliseconds) };
            _leaveTimer.Tick += delegate { _leaveTimer.Stop(); if (!_dashboardOpen && !_pointerStrip && !_pointerPanel) HidePanel(); };
            _hoverTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(Math.Max(1, _preferences.HoverDelayMs)) };
            _hoverTimer.Tick += delegate { _hoverTimer.Stop(); if (_pointerStrip && _preferences.HoverDetails) ShowPanel(); };
            _motionTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
            _motionTimer.Tick += AnimatePanel;

            _tray = new Forms.NotifyIcon { Text = "BetterMonitor", Icon = CreateTrayIcon(), Visible = true };
            var trayMenu = new Forms.ContextMenuStrip();
            trayMenu.Items.Add("Open dashboard", null, delegate { ShowDashboard(); });
            trayMenu.Items.Add("Settings", null, delegate { ShowSettings(); });
            trayMenu.Items.Add("Exit", null, delegate { Shutdown(); });
            _tray.ContextMenuStrip = trayMenu;
            _tray.MouseClick += delegate(object sender, Forms.MouseEventArgs e) { if (e.Button == Forms.MouseButtons.Left) ShowDashboard(); };
            _alerts = new Alerts(_tray, _preferences);

            ApplyPlacement();
            _placementTimer.Start();
            StartEngine();
            if (_firstRun) ShowSettings();
        }

        private static Window NewWindow(string title, FrameworkElement content, double width, double height)
        {
            var window = new Window
            {
                Title = title, Content = content, Width = width, Height = height,
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = true, Background = Brushes.Transparent,
                ShowInTaskbar = false, ShowActivated = false, Topmost = true,
                SizeToContent = SizeToContent.Manual, Opacity = 1,
                Focusable = false, IsHitTestVisible = true
            };
            if (title == "BetterMonitor details")
            {
                window.Height = Double.NaN;
                window.SizeToContent = SizeToContent.Height;
                window.MaxHeight = 450;
            }
            return window;
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            Window w = (Window)sender;
            IntPtr hwnd = new WindowInteropHelper(w).Handle;
            int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, (ex & ~WS_EX_NOACTIVATE) | WS_EX_TOOLWINDOW);
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
        }

        private void PlaceOrHide()
        {
            if (_disposed) return;
            if (_preferences.Placement == "tray") { if (!_dashboardOpen) HideForTaskbar(); return; }
            if (_preferences.Placement == "floating") return;
            IntPtr taskbar = FindWindow("Shell_TrayWnd", null);
            if (taskbar == IntPtr.Zero || !IsWindowVisible(taskbar)) { HideForTaskbar(); _taskbar = taskbar; _hasStripRect = false; return; }
            RECT taskRect;
            if (!GetWindowRect(taskbar, out taskRect) || taskRect.Right - taskRect.Left < 200 ||
                taskRect.Right - taskRect.Left < taskRect.Bottom - taskRect.Top)
            { HideForTaskbar(); _taskbar = taskbar; _hasStripRect = false; return; }
            RECT monitor = MonitorBounds(taskbar);
            int visibleWidth = Math.Min(taskRect.Right, monitor.Right) - Math.Max(taskRect.Left, monitor.Left);
            int visibleHeight = Math.Min(taskRect.Bottom, monitor.Bottom) - Math.Max(taskRect.Top, monitor.Top);
            if (visibleWidth < 200 || visibleHeight < 18)
            { HideForTaskbar(); _taskbar = taskbar; _hasStripRect = false; return; }
            IntPtr tray = FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
            RECT trayRect = taskRect;
            if (tray != IntPtr.Zero) GetWindowRect(tray, out trayRect);
            uint dpi = GetDpiForWindow(taskbar); if (dpi == 0) dpi = 96;
            double scale = dpi / 96.0;
            int sw = (int)Math.Round(_stripWindow.Width * scale), sh = (int)Math.Round(_stripWindow.Height * scale);
            int x = trayRect.Left - sw - (int)Math.Round(6 * scale) + (int)Math.Round(_horizontalOffset * scale);
            int y = taskRect.Top + ((taskRect.Bottom - taskRect.Top) - sh) / 2;
            x = Math.Max(monitor.Left, Math.Min(x, monitor.Right - sw));
            y = Math.Max(monitor.Top, Math.Min(y, monitor.Bottom - sh));

            IntPtr foreground = GetForegroundWindow();
            RECT foregroundRect;
            if (foreground != IntPtr.Zero && foreground != taskbar && !IsDesktopShell(foreground) &&
                foreground != new WindowInteropHelper(_stripWindow).Handle && foreground != new WindowInteropHelper(_panelWindow).Handle && GetWindowRect(foreground, out foregroundRect) &&
                foregroundRect.Left <= monitor.Left + 2 && foregroundRect.Top <= monitor.Top + 2 &&
                foregroundRect.Right >= monitor.Right - 2 && foregroundRect.Bottom >= monitor.Bottom - 2)
            { HideForTaskbar(); _taskbar = taskbar; _hasStripRect = false; return; }

            var stripInterop = new WindowInteropHelper(_stripWindow);
            IntPtr hwnd = stripInterop.EnsureHandle();
            if (!_stripWindow.IsVisible) _stripWindow.Show();
            hwnd = stripInterop.Handle;
            SetWindowPos(hwnd, HWND_TOPMOST, x, y, sw, sh, SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_SHOWWINDOW);
            bool stripMoved = !_hasStripRect || _lastStripRect.Left != x || _lastStripRect.Top != y ||
                _lastStripRect.Right != x + sw || _lastStripRect.Bottom != y + sh || _taskbar != taskbar;
            _lastStripRect = new RECT { Left = x, Top = y, Right = x + sw, Bottom = y + sh };
            _hasStripRect = true;
            _taskbar = taskbar;
            if (_panelTargetVisible && stripMoved) PositionPanel(false);
        }

        private void HideForTaskbar()
        {
            _leaveTimer.Stop(); _panelTargetVisible = false; _dashboardOpen = false;
            _view.SetPanelVisible(false);
            _panelWindow.Hide(); _stripWindow.Hide();
        }

        private RECT MonitorBounds(IntPtr hwnd)
        {
            IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            MONITORINFO info = new MONITORINFO(); info.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
            if (GetMonitorInfo(monitor, ref info)) return info.rcMonitor;
            RECT fallback; GetWindowRect(hwnd, out fallback); return fallback;
        }

        private RECT MonitorWorkArea(IntPtr hwnd)
        {
            IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
            MONITORINFO info = new MONITORINFO(); info.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
            if (GetMonitorInfo(monitor, ref info)) return info.rcWork;
            RECT fallback; GetWindowRect(hwnd, out fallback); return fallback;
        }

        private void OnPanelSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!_panelTargetVisible || !_panelWindow.IsVisible || _disposed) return;
            _stripWindow.Dispatcher.BeginInvoke(new Action(ReanchorPanel), DispatcherPriority.Background);
        }

        private void ReanchorPanel()
        {
            if (!_panelTargetVisible || !_panelWindow.IsVisible || !_stripWindow.IsVisible) return;
            IntPtr shwnd = new WindowInteropHelper(_stripWindow).Handle;
            IntPtr phwnd = new WindowInteropHelper(_panelWindow).Handle;
            RECT stripRect, panelRect;
            if (!GetWindowRect(shwnd, out stripRect) || !GetWindowRect(phwnd, out panelRect)) return;
            uint dpi = GetDpiForWindow(shwnd); if (dpi == 0) dpi = 96;
            double scale = dpi / 96.0;
            int width = panelRect.Right - panelRect.Left, height = panelRect.Bottom - panelRect.Top;
            RECT work = MonitorWorkArea(shwnd), monitor = MonitorBounds(shwnd);
            int x = Math.Max(work.Left, Math.Min(stripRect.Right - width, work.Right - width));
            bool taskbarTop = stripRect.Top < monitor.Top + 20;
            int y = taskbarTop ? stripRect.Bottom + (int)Math.Round(8 * scale) : stripRect.Top - height - (int)Math.Round(8 * scale);
            if (y < work.Top) y = stripRect.Bottom + (int)Math.Round(8 * scale);
            y = Math.Max(work.Top, Math.Min(y, work.Bottom - height));
            if (Math.Abs(y - panelRect.Top) < 2 && Math.Abs(x - panelRect.Left) < 2) return;
            if (!_preferences.Animations)
            {
                _motionTimer.Stop(); _panelWindow.Opacity = 1;
                SetWindowPos(phwnd, HWND_TOPMOST, x, y, width, height, SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_SHOWWINDOW);
                return;
            }
            _motionX = x; _motionFrom = panelRect.Top; _motionTo = y;
            _motionOpacityFrom = _panelWindow.Opacity; _motionOpacityTo = 1;
            _motionStart = Stopwatch.GetTimestamp(); _motionTimer.Stop(); _motionTimer.Start();
        }

        private static bool IsDesktopShell(IntPtr hwnd)
        {
            var name = new StringBuilder(128);
            GetClassName(hwnd, name, name.Capacity);
            string cls = name.ToString();
            return cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd";
        }

        private void OnStripDrag(object sender, MouseEventArgs e)
        {
            if (_preferences.Placement == "taskbar" && CanDragTaskbar(_taskbarDragArmed, !_preferences.LockPosition, e.LeftButton == MouseButtonState.Pressed))
            {
                Point dragPoint = _stripWindow.PointToScreen(e.GetPosition(_stripWindow));
                uint dpi = _taskbar == IntPtr.Zero ? 96 : GetDpiForWindow(_taskbar);
                if (dpi == 0) dpi = 96;
                int dx = PhysicalPixelsToDip((int)Math.Round(dragPoint.X - _dragOrigin.X), dpi);
                if (Math.Abs(dx) >= 3) _stripDragMoved = true;
                if (Math.Abs(dx) >= 1) { _horizontalOffset = ClampHorizontalOffset(_dragOffset + dx); SaveOffset(); PlaceOrHide(); }
                return;
            }
            if (!_preferences.HoverDetails) return;
            Point p = e.GetPosition(_view.Strip);
            _view.SetPanelSection(_view.IsCodexHit(p.X));
            _hoverTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, _preferences.HoverDelayMs));
            if (!_panelTargetVisible) { _hoverTimer.Stop(); _hoverTimer.Start(); }
        }

        private void OnStripDragStart(object sender, MouseButtonEventArgs e)
        {
            if (_preferences.LockPosition) return;
            _stripDragMoved = false;
            if (_preferences.Placement == "floating") {
                _floatingDragActive = true;
                try { _stripWindow.DragMove(); } catch { }
                finally { _floatingDragActive = false; }
                e.Handled = true;
            }
            else if (_preferences.Placement == "taskbar") {
                _dragOrigin = _stripWindow.PointToScreen(e.GetPosition(_stripWindow)); _dragOffset = _horizontalOffset;
                _taskbarDragArmed = Mouse.Capture(_stripWindow, CaptureMode.Element);
            }
        }

        private void OnStripLostMouseCapture(object sender, MouseEventArgs e)
        {
            _taskbarDragArmed = false;
        }

        internal static int PhysicalPixelsToDip(int pixels, uint dpi)
        {
            return (int)Math.Round(pixels * 96.0 / (dpi == 0 ? 96 : dpi));
        }

        internal static bool CanDragTaskbar(bool armed, bool unlocked, bool leftPressed)
        {
            return armed && unlocked && leftPressed;
        }

        internal static int ClampHorizontalOffset(int offset)
        {
            return Math.Max(-500, Math.Min(500, offset));
        }

        private void OnStripPreviewClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount < 2 || _view.IsCodexHit(e.GetPosition(_view.Strip).X)) return;
            try { Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "taskmgr.exe")) { UseShellExecute = true }); } catch { }
            _suppressNextClick = true;
            e.Handled = true;
        }

        private void OnStripClick(object sender, MouseButtonEventArgs e)
        {
            _taskbarDragArmed = false;
            if (Mouse.Captured == _stripWindow) Mouse.Capture(null);
            if (_suppressNextClick || _stripDragMoved) {
                _suppressNextClick = false; _stripDragMoved = false;
                return;
            }
            _view.SetPanelSection(_view.IsCodexHit(e.GetPosition(_view.Strip).X));
            ToggleDashboard();
            e.Handled = true;
        }

        private void OnStripWheel(object sender, MouseWheelEventArgs e)
        {
            if (_preferences.LockPosition || (Keyboard.Modifiers & ModifierKeys.Shift) == 0 || _preferences.Placement == "tray") return;
            MoveHorizontal(e.Delta > 0 ? 8 : -8); e.Handled = true;
        }

        private void ShowContextMenu(object sender, MouseButtonEventArgs e)
        {
            var menu = new ContextMenu();
            var settings = new MenuItem { Header = "Settings" };
            var left = new MenuItem { Header = "Move left", IsEnabled = !_preferences.LockPosition && _preferences.Placement != "tray" };
            var right = new MenuItem { Header = "Move right", IsEnabled = !_preferences.LockPosition && _preferences.Placement != "tray" };
            var reset = new MenuItem { Header = "Reset position", IsEnabled = !_preferences.LockPosition };
            var exit = new MenuItem { Header = "Exit" };
            settings.Click += delegate { ShowSettings(); };
            left.Click += delegate { MoveHorizontal(-16); };
            right.Click += delegate { MoveHorizontal(16); };
            reset.Click += delegate { ResetPosition(); };
            exit.Click += delegate { Shutdown(); };
            menu.Items.Add(settings); menu.Items.Add(new Separator()); menu.Items.Add(left); menu.Items.Add(right); menu.Items.Add(new Separator()); menu.Items.Add(reset); menu.Items.Add(new Separator()); menu.Items.Add(exit);
            menu.PlacementTarget = (UIElement)sender; menu.IsOpen = true; e.Handled = true;
        }

        private void AdjustOffset(int delta)
        {
            if (_preferences.LockPosition || _preferences.Placement != "taskbar") return;
            _horizontalOffset = ClampHorizontalOffset(_horizontalOffset + delta);
            SaveOffset(); PlaceOrHide();
        }

        private void MoveHorizontal(int delta)
        {
            if (_preferences.LockPosition) return;
            if (_preferences.Placement == "floating")
            {
                Rect workArea = SystemParameters.WorkArea;
                _stripWindow.Left = Math.Max(workArea.Left, Math.Min(_stripWindow.Left + delta, workArea.Right - StripWidth));
                SaveFloatingPosition();
            }
            else if (_preferences.Placement == "taskbar") AdjustOffset(delta);
        }

        private void ResetPosition()
        {
            _horizontalOffset = 0; SaveOffset();
            if (_preferences.Placement == "floating") { _stripWindow.Left = SystemParameters.WorkArea.Right - StripWidth - 24; _stripWindow.Top = SystemParameters.WorkArea.Bottom - StripHeight - 80; SaveFloatingPosition(); }
            else PlaceOrHide();
        }

        private void ScheduleLeave()
        {
            _leaveTimer.Stop(); _leaveTimer.Start();
        }

        private void ShowPanel()
        {
            _leaveTimer.Stop();
            if (_panelTargetVisible) return;
            _panelTargetVisible = true;
            _view.SetPanelVisible(true);
            PositionPanel(true);
        }

        private void ToggleDashboard()
        {
            if (_dashboardOpen) { DismissDashboard(true); return; }
            ShowDashboard();
        }

        private void ShowDashboard()
        {
            if (_disposed) return;
            _dashboardOpen = true;
            if (_preferences.Placement == "tray") {
                _stripWindow.Hide();
                _panelTargetVisible = true;
                _panelWindow.ShowInTaskbar = true;
                _panelWindow.Focusable = true; _panelWindow.ShowActivated = true;
                Rect work = SystemParameters.WorkArea;
                _panelWindow.Left = work.Right - 380; _panelWindow.Top = Math.Max(work.Top, work.Bottom - 470);
                _panelWindow.Width = 360; _panelWindow.Height = Math.Min(450, work.Height);
                _panelWindow.SizeToContent = SizeToContent.Manual;
                _panelWindow.KeyDown -= OnDashboardKeyDown; _panelWindow.KeyDown += OnDashboardKeyDown;
                _panelWindow.Closed -= OnDashboardClosed; _panelWindow.Closed += OnDashboardClosed;
                _panelWindow.Deactivated -= OnDashboardDeactivated; _panelWindow.Deactivated += OnDashboardDeactivated;
                _view.SetPanelVisible(true); _panelWindow.Show(); _panelWindow.Activate();
            } else {
                if (!_stripWindow.IsVisible) _stripWindow.Show();
                ShowPanel(); _panelWindow.Activate();
            }
        }

        private void OnDashboardKeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Escape) { DismissDashboard(true); e.Handled = true; } }
        private void OnDashboardClosed(object sender, EventArgs e) { _dashboardOpen = false; _view.SetPanelVisible(false); }
        private void OnDashboardDeactivated(object sender, EventArgs e) { if (_preferences.Placement == "tray") DismissDashboard(true); }

        private void DismissDashboard(bool hideTrayStrip)
        {
            _dashboardOpen = false; _panelTargetVisible = false;
            _leaveTimer.Stop(); _hoverTimer.Stop(); _motionTimer.Stop();
            _panelWindow.Opacity = 1; _panelWindow.ShowInTaskbar = false; _panelWindow.Hide();
            _view.SetPanelVisible(false);
            if (hideTrayStrip && _preferences.Placement == "tray") _stripWindow.Hide();
        }

        private void OnPanelClosing(object sender, CancelEventArgs e)
        {
            if (_disposed) return;
            e.Cancel = true;
            DismissDashboard(true);
        }

        private void PlaceDashboard()
        {
            RECT area = SystemParameters.WorkArea.Right > 0
                ? new RECT { Left = (int)SystemParameters.WorkArea.Left, Top = (int)SystemParameters.WorkArea.Top, Right = (int)SystemParameters.WorkArea.Right, Bottom = (int)SystemParameters.WorkArea.Bottom }
                : new RECT { Left = 0, Top = 0, Right = 1280, Bottom = 800 };
            _stripWindow.Left = area.Right - StripWidth - 18;
            _stripWindow.Top = area.Bottom - StripHeight - 18;
            if (!_stripWindow.IsVisible) _stripWindow.Show();
        }

        private void ApplyPlacement()
        {
            _dashboardOpen = false;
            _panelTargetVisible = false;
            _view.SetPanelVisible(false);
            _panelWindow.Hide();
            if (_preferences.Placement == "taskbar") {
                _stripWindow.ShowInTaskbar = false; _stripWindow.ShowActivated = false;
                _panelWindow.ShowInTaskbar = false; _panelWindow.SizeToContent = SizeToContent.Height;
                PlaceOrHide(); return;
            }
            if (_preferences.Placement == "floating") {
                _panelWindow.ShowInTaskbar = false; _panelWindow.SizeToContent = SizeToContent.Height;
                LoadFloatingPosition();
                _stripWindow.ShowInTaskbar = true;
                _stripWindow.ShowActivated = true;
                _stripWindow.Show();
                return;
            }
            _panelWindow.ShowInTaskbar = false;
            _stripWindow.ShowInTaskbar = false;
            _stripWindow.ShowActivated = false;
            _stripWindow.Hide();
        }

        public void ShowSettings()
        {
            if (_disposed) return;
            try {
                if (_settingsWindow == null || !_settingsWindow.IsLoaded) {
                    _settingsWindow = new SettingsWindow(_preferences.Clone(), ApplyPreferences, TestAlert, Shutdown);
                    _settingsWindow.Closed += delegate { _settingsWindow = null; };
                }
                _settingsWindow.Show(); _settingsWindow.WindowState = WindowState.Normal; _settingsWindow.Activate();
            } catch (Exception ex) { System.Windows.MessageBox.Show("Could not open settings: " + ex.Message, "BetterMonitor", MessageBoxButton.OK, MessageBoxImage.Error); }
        }

        private void ApplyPreferences(Preferences requested)
        {
            if (requested == null) return;
            Preferences next = requested.Clone(); next.Validate();
            bool restart = EngineSettingsChanged(_preferences, next);
            next.Save();
            _preferences = next;
            _alerts.UpdatePreferences(next);
            _view.ApplyPreferences(next);
            _view.Strip.LayoutTransform = new ScaleTransform(next.StripScalePercent / 100.0, next.StripScalePercent / 100.0);
            _stripWindow.Width = StripWidth; _stripWindow.Height = StripHeight;
            ApplyPlacement();
            if (restart) { StopEngine(); StartEngine(); }
        }

        private static bool EngineSettingsChanged(Preferences a, Preferences b)
        {
            if (a.IntervalMs != b.IntervalMs || a.Providers.Length != b.Providers.Length) return true;
            for (int i = 0; i < a.Providers.Length; i++) if (!String.Equals(a.Providers[i], b.Providers[i], StringComparison.OrdinalIgnoreCase)) return true;
            foreach (string key in new[] { "codex", "claude", "copilot", "cursor", "opencode" }) {
                string av, bv; a.Roots.TryGetValue(key, out av); b.Roots.TryGetValue(key, out bv);
                if (!String.Equals(av ?? "", bv ?? "", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private void TestAlert() { _alerts.Test(); }

        private void LoadFloatingPosition()
        {
            try {
                string[] p = File.ReadAllText(_floatingPositionPath).Split(',');
                double left, top;
                if (p.Length == 2 && Double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out left) && Double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out top))
                {
                    Rect workArea = SystemParameters.WorkArea;
                    _stripWindow.Left = Math.Max(workArea.Left, Math.Min(left, workArea.Right - StripWidth));
                    _stripWindow.Top = Math.Max(workArea.Top, Math.Min(top, workArea.Bottom - StripHeight));
                    return;
                }
            } catch { }
            Rect work = SystemParameters.WorkArea; _stripWindow.Left = work.Right - StripWidth - 24; _stripWindow.Top = work.Bottom - StripHeight - 80;
        }

        private void SaveFloatingPosition()
        {
            try { Directory.CreateDirectory(Path.GetDirectoryName(_floatingPositionPath)); File.WriteAllText(_floatingPositionPath,
                _stripWindow.Left.ToString(CultureInfo.InvariantCulture) + "," + _stripWindow.Top.ToString(CultureInfo.InvariantCulture)); } catch { }
        }

        private static Drawing.Icon CreateTrayIcon()
        {
            return Drawing.Icon.ExtractAssociatedIcon(typeof(Shell).Assembly.Location) ?? (Drawing.Icon)Drawing.SystemIcons.Application.Clone();
        }

        private void HidePanel()
        {
            if (!_panelTargetVisible || !_panelWindow.IsVisible) return;
            _panelTargetVisible = false;
            if (!_preferences.Animations)
            {
                _motionTimer.Stop(); _panelWindow.Opacity = 1; _panelWindow.Hide(); _view.SetPanelVisible(false); return;
            }
            BeginMotion(false);
        }

        private void PositionPanel(bool animate)
        {
            if (!_stripWindow.IsVisible) return;
            animate = animate && _preferences.Animations;
            IntPtr shwnd = new WindowInteropHelper(_stripWindow).Handle;
            RECT sr; if (!GetWindowRect(shwnd, out sr)) return;
            uint dpi = GetDpiForWindow(shwnd); if (dpi == 0) dpi = 96;
            double scale = dpi / 96.0;
            int width = (int)Math.Round(360 * scale);
            _view.Panel.Measure(new Size(360, 450));
            _view.Panel.UpdateLayout();
            int height = _view.Panel.DesiredSize.Height > 0 ? (int)Math.Round(_view.Panel.DesiredSize.Height * scale) : (int)Math.Round(450 * scale);
            int x = sr.Right - width;
            RECT work = MonitorWorkArea(shwnd);
            x = Math.Max(work.Left, Math.Min(x, work.Right - width));
            RECT monitor = MonitorBounds(shwnd);
            bool taskbarTop = sr.Top < monitor.Top + 20;
            int targetY = taskbarTop ? sr.Bottom + (int)Math.Round(8 * scale) : sr.Top - height - (int)Math.Round(8 * scale);
            if (targetY < work.Top) targetY = sr.Bottom + (int)Math.Round(8 * scale);
            targetY = Math.Max(work.Top, Math.Min(targetY, work.Bottom - height));
            var panelInterop = new WindowInteropHelper(_panelWindow);
            if (!_panelWindow.IsVisible)
            {
                _panelWindow.Opacity = animate ? 0 : 1;
                panelInterop.EnsureHandle();
                _panelWindow.Show();
            }
            IntPtr phwnd = panelInterop.Handle;
            if (phwnd == IntPtr.Zero) phwnd = panelInterop.EnsureHandle();
            RECT existing; GetWindowRect(phwnd, out existing);
            int actualHeight = existing.Bottom > existing.Top ? existing.Bottom - existing.Top :
                (_panelWindow.ActualHeight > 0 ? (int)Math.Round(_panelWindow.ActualHeight * scale) : height);
            targetY = taskbarTop ? sr.Bottom + (int)Math.Round(8 * scale) : sr.Top - actualHeight - (int)Math.Round(8 * scale);
            if (targetY < work.Top) targetY = sr.Bottom + (int)Math.Round(8 * scale);
            targetY = Math.Max(work.Top, Math.Min(targetY, work.Bottom - actualHeight));
            if (animate) BeginMotion(true, phwnd, x, targetY, scale);
            else SetWindowPos(phwnd, HWND_TOPMOST, x, targetY, width, actualHeight, SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_SHOWWINDOW);
        }

        private void BeginMotion(bool open, IntPtr hwnd = default(IntPtr), int x = 0, int targetY = 0, double scale = 1)
        {
            if (hwnd == IntPtr.Zero) hwnd = new WindowInteropHelper(_panelWindow).Handle;
            RECT r; GetWindowRect(hwnd, out r);
            if (open)
            {
                RECT sr; GetWindowRect(new WindowInteropHelper(_stripWindow).Handle, out sr);
                _motionFrom = targetY + 9 * scale; _motionTo = targetY; _motionOpacityFrom = 0; _motionOpacityTo = 1;
                _motionX = x;
                SetWindowPos(hwnd, HWND_TOPMOST, x, (int)_motionFrom, r.Right - r.Left, r.Bottom - r.Top, SWP_NOACTIVATE | SWP_NOOWNERZORDER);
                _panelWindow.Show();
            }
            else
            {
                _motionX = r.Left; _motionFrom = r.Top; _motionTo = r.Top + 9; _motionOpacityFrom = _panelWindow.Opacity; _motionOpacityTo = 0;
            }
            _motionStart = Stopwatch.GetTimestamp(); _motionTimer.Stop(); _motionTimer.Start();
        }

        private void AnimatePanel(object sender, EventArgs e)
        {
            double elapsed = (Stopwatch.GetTimestamp() - _motionStart) * 1000.0 / Stopwatch.Frequency;
            double t = Math.Min(1, elapsed / MotionMilliseconds);
            double eased = 1 - Math.Pow(1 - t, 3);
            int y = (int)Math.Round(_motionFrom + (_motionTo - _motionFrom) * eased);
            _panelWindow.Opacity = _motionOpacityFrom + (_motionOpacityTo - _motionOpacityFrom) * eased;
            IntPtr hwnd = new WindowInteropHelper(_panelWindow).Handle;
            SetWindowPos(hwnd, HWND_TOPMOST, _motionX, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
            if (t >= 1)
            {
                _motionTimer.Stop();
                if (!_panelTargetVisible) { _panelWindow.Hide(); _view.SetPanelVisible(false); }
                else _panelWindow.Opacity = 1;
            }
        }

        private void StartEngine()
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bettermonitor-engine.exe");
            if (!File.Exists(path)) { SetEngineError("Engine executable unavailable"); return; }
            try
            {
                var start = new ProcessStartInfo(path, "--stream")
                {
                    WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory,
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false)
                };
                start.EnvironmentVariables["BETTERMONITOR_PROVIDERS"] = String.Join(",", _preferences.Providers);
                start.EnvironmentVariables["BETTERMONITOR_INTERVAL_MS"] = _preferences.IntervalMs.ToString(CultureInfo.InvariantCulture);
                SetRootEnvironment(start, "claude", "CLAUDE"); SetRootEnvironment(start, "copilot", "COPILOT");
                SetRootEnvironment(start, "cursor", "CURSOR"); SetRootEnvironment(start, "opencode", "OPENCODE");
                string codexRoot; if (_preferences.Roots.TryGetValue("codex", out codexRoot) && !String.IsNullOrWhiteSpace(codexRoot)) {
                    start.EnvironmentVariables["BETTERMONITOR_CODEX_ROOT"] = codexRoot;
                    start.EnvironmentVariables["CODEX_HOME"] = codexRoot;
                }
                Process process = new Process { StartInfo = start, EnableRaisingEvents = true };
                process.ErrorDataReceived += delegate(object s, DataReceivedEventArgs a) { if (!String.IsNullOrEmpty(a.Data)) Trace.WriteLine(a.Data); };
                process.Exited += delegate { if (!_disposed) _stripWindow.Dispatcher.BeginInvoke(new Action(delegate { if (Object.ReferenceEquals(_engine, process)) SetEngineError("Engine stopped"); })); };
                _engine = process;
                if (!process.Start()) { SetEngineError("Engine did not start"); return; }
                process.BeginErrorReadLine();
                Task.Factory.StartNew(delegate { ReadFrames(process); }, TaskCreationOptions.LongRunning);
            }
            catch (Exception ex) { SetEngineError("Engine error: " + ex.Message); }
        }

        private void SetRootEnvironment(ProcessStartInfo start, string key, string suffix)
        {
            string root;
            if (_preferences.Roots.TryGetValue(key, out root) && !String.IsNullOrWhiteSpace(root))
                start.EnvironmentVariables["BETTERMONITOR_" + suffix + "_ROOT"] = root;
        }

        private void ReadFrames(Process process)
        {
            try
            {
                string line;
                while (!_disposed && !process.HasExited && (line = process.StandardOutput.ReadLine()) != null)
                {
                    try
                    {
                        var serializer = new JavaScriptSerializer();
                        var frame = serializer.Deserialize<Dictionary<string, object>>(line);
                        if (frame != null) _stripWindow.Dispatcher.BeginInvoke(new Action(delegate { if (!_disposed && Object.ReferenceEquals(_engine, process)) { _view.Update(frame); _alerts.Observe(frame); } }));
                    }
                    catch (Exception ex) { Trace.WriteLine("Invalid engine frame: " + ex.Message); }
                }
            }
            catch (Exception ex) { if (!_disposed && Object.ReferenceEquals(_engine, process)) _stripWindow.Dispatcher.BeginInvoke(new Action(delegate { if (Object.ReferenceEquals(_engine, process)) SetEngineError("Engine stream error: " + ex.Message); })); }
        }

        private void SetEngineError(string message)
        {
            if (_disposed) return;
            StopEngine();
            var frame = new Dictionary<string, object>();
            frame["codex"] = new Dictionary<string, object> { { "status", message }, { "agents", new object[0] } };
            _view.Update(frame);
        }

        private void Shutdown()
        {
            if (_disposed) return;
            _disposed = true; _placementTimer.Stop(); _leaveTimer.Stop(); _motionTimer.Stop();
            _hoverTimer.Stop();
            StopEngine();
            if (_tray != null) { var icon = _tray.Icon; _tray.Visible = false; _tray.Dispose(); if (icon != null) icon.Dispose(); }
            _panelWindow.Close(); _stripWindow.Close();
            Application.Current.Shutdown();
        }

        private void StopEngine()
        {
            Process process = _engine; _engine = null;
            _alerts.Observe(new Dictionary<string, object>());
            try {
                if (process != null && !process.HasExited) {
                    try { process.StandardInput.Close(); } catch { }
                    if (!process.WaitForExit(1200)) process.Kill();
                }
            } catch { }
            if (process != null) process.Dispose();
        }

        public void Dispose() { Shutdown(); }

        private void LoadOffset()
        {
            try { int value; if (Int32.TryParse(File.ReadAllText(_settingsPath), out value)) _horizontalOffset = Math.Max(-500, Math.Min(500, value)); }
            catch { _horizontalOffset = 0; }
        }
        private void SaveOffset()
        {
            try { Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)); File.WriteAllText(_settingsPath, _horizontalOffset.ToString(CultureInfo.InvariantCulture)); }
            catch { }
        }

        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010, SWP_SHOWWINDOW = 0x0040, SWP_NOOWNERZORDER = 0x0200;
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private const uint MONITOR_DEFAULTTONEAREST = 2;

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string cls, string name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string name);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder className, int maxCount);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    }
}
