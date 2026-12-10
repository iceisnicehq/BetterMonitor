// Native Windows taskbar placement, non-activating popup, and engine stream host.
// Target: C# 5 / .NET Framework 4.8 WPF.
using System;
using System.Collections.Generic;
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

namespace BetterMonitor
{
    public sealed class Shell : IDisposable
    {
        private readonly MonitorView _view;
        private readonly Window _stripWindow;
        private readonly Window _panelWindow;
        private readonly DispatcherTimer _placementTimer;
        private readonly DispatcherTimer _leaveTimer;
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
        private const int StripWidth = 294;
        private const int StripHeight = 38;
        private readonly string _settingsPath;

        public Shell(MonitorView view)
        {
            if (view == null) throw new ArgumentNullException("view");
            _view = view;
            _settingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BetterMonitor", "offset.txt");
            LoadOffset();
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
            _panelWindow.SizeChanged += OnPanelSizeChanged;
            _stripWindow.MouseEnter += delegate { _pointerStrip = true; _leaveTimer.Stop(); };
            _stripWindow.MouseLeave += delegate { _pointerStrip = false; ScheduleLeave(); };
            _panelWindow.MouseEnter += delegate { _pointerPanel = true; _leaveTimer.Stop(); };
            _panelWindow.MouseLeave += delegate { _pointerPanel = false; ScheduleLeave(); };
            _stripWindow.MouseMove += OnStripMove;
            _stripWindow.MouseLeftButtonDown += OnStripClick;
            _stripWindow.MouseRightButtonUp += ShowContextMenu;
            _stripWindow.MouseWheel += OnStripWheel;
            _panelWindow.MouseRightButtonUp += ShowContextMenu;

            _placementTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
            _placementTimer.Tick += delegate { PlaceOrHide(); };
            _leaveTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(GraceMilliseconds) };
            _leaveTimer.Tick += delegate { _leaveTimer.Stop(); if (!_pointerStrip && !_pointerPanel) HidePanel(); };
            _motionTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
            _motionTimer.Tick += AnimatePanel;

            PlaceOrHide();
            _placementTimer.Start();
            StartEngine();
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
            SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
        }

        private void PlaceOrHide()
        {
            if (_disposed) return;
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
            int sw = (int)Math.Round(StripWidth * scale), sh = (int)Math.Round(StripHeight * scale);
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
            _leaveTimer.Stop(); _panelTargetVisible = false;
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

        private void OnStripMove(object sender, MouseEventArgs e)
        {
            Point p = e.GetPosition(_view.Strip);
            _view.SetPanelSection(_view.IsCodexHit(p.X));
            ShowPanel();
        }

        private void OnStripClick(object sender, MouseButtonEventArgs e)
        {
            if (_view.IsCodexHit(e.GetPosition(_view.Strip).X)) return;
            if (e.ClickCount >= 2)
            {
                try { Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "taskmgr.exe")) { UseShellExecute = true }); }
                catch { }
                e.Handled = true;
            }
        }

        private void OnStripWheel(object sender, MouseWheelEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Shift) == 0) return;
            AdjustOffset(e.Delta > 0 ? 8 : -8); e.Handled = true;
        }

        private void ShowContextMenu(object sender, MouseButtonEventArgs e)
        {
            var menu = new ContextMenu();
            var left = new MenuItem { Header = "Move left" };
            var right = new MenuItem { Header = "Move right" };
            var reset = new MenuItem { Header = "Reset position" };
            var exit = new MenuItem { Header = "Exit" };
            left.Click += delegate { AdjustOffset(-16); };
            right.Click += delegate { AdjustOffset(16); };
            reset.Click += delegate { _horizontalOffset = 0; SaveOffset(); PlaceOrHide(); };
            exit.Click += delegate { Shutdown(); };
            menu.Items.Add(left); menu.Items.Add(right); menu.Items.Add(new Separator()); menu.Items.Add(reset); menu.Items.Add(new Separator()); menu.Items.Add(exit);
            menu.PlacementTarget = (UIElement)sender; menu.IsOpen = true; e.Handled = true;
        }

        private void AdjustOffset(int delta)
        {
            _horizontalOffset = Math.Max(-500, Math.Min(500, _horizontalOffset + delta));
            SaveOffset(); PlaceOrHide();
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

        private void HidePanel()
        {
            if (!_panelTargetVisible || !_panelWindow.IsVisible) return;
            _panelTargetVisible = false;
            BeginMotion(false);
        }

        private void PositionPanel(bool animate)
        {
            if (!_stripWindow.IsVisible) return;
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
                _engine = new Process { StartInfo = start, EnableRaisingEvents = true };
                _engine.ErrorDataReceived += delegate(object s, DataReceivedEventArgs a) { if (!String.IsNullOrEmpty(a.Data)) Trace.WriteLine(a.Data); };
                _engine.Exited += delegate { if (!_disposed) _stripWindow.Dispatcher.BeginInvoke(new Action(delegate { SetEngineError("Engine stopped"); })); };
                if (!_engine.Start()) { SetEngineError("Engine did not start"); return; }
                _engine.BeginErrorReadLine();
                Task.Factory.StartNew(ReadFrames, TaskCreationOptions.LongRunning);
            }
            catch (Exception ex) { SetEngineError("Engine error: " + ex.Message); }
        }

        private void ReadFrames()
        {
            try
            {
                string line;
                while (!_disposed && _engine != null && ! _engine.HasExited && (line = _engine.StandardOutput.ReadLine()) != null)
                {
                    try
                    {
                        var serializer = new JavaScriptSerializer();
                        var frame = serializer.Deserialize<Dictionary<string, object>>(line);
                        if (frame != null) _stripWindow.Dispatcher.BeginInvoke(new Action(delegate { if (!_disposed) _view.Update(frame); }));
                    }
                    catch (Exception ex) { Trace.WriteLine("Invalid engine frame: " + ex.Message); }
                }
            }
            catch (Exception ex) { if (!_disposed) _stripWindow.Dispatcher.BeginInvoke(new Action(delegate { SetEngineError("Engine stream error: " + ex.Message); })); }
        }

        private void SetEngineError(string message)
        {
            if (_disposed) return;
            var frame = new Dictionary<string, object>();
            frame["codex"] = new Dictionary<string, object> { { "status", message }, { "agents", new object[0] } };
            _view.Update(frame);
        }

        private void Shutdown()
        {
            if (_disposed) return;
            _disposed = true; _placementTimer.Stop(); _leaveTimer.Stop(); _motionTimer.Stop();
            try
            {
                if (_engine != null && !_engine.HasExited)
                {
                    try { _engine.StandardInput.Close(); } catch { }
                    if (!_engine.WaitForExit(1200)) _engine.Kill();
                }
            }
            catch { }
            _panelWindow.Close(); _stripWindow.Close();
            Application.Current.Shutdown();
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
