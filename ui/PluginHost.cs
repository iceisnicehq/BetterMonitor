// Host for the native TrafficMonitor taskbar items. It never creates the standalone strip or tray icon.
using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace BetterMonitor
{
    internal sealed class PluginHost : IDisposable
    {
        private const int Magic = 0x424D3033;
        private const int MapSize = 128;
        private readonly string _mappingName;
        private readonly int _parentPid;
        private readonly Process _parent;
        private readonly MemoryMappedFile _mapping;
        private readonly MemoryMappedViewAccessor _access;
        private readonly Application _app;
        private readonly MonitorView _view;
        private readonly Window _popup;
        private readonly DispatcherTimer _poll;
        private readonly DispatcherTimer _hover;
        private readonly DispatcherTimer _leave;
        private Process _engine;
        private Preferences _preferences;
        private PluginOptions _options;
        private bool _disposed, _pinned, _pointerPopup, _pointerItem, _shown;
        private bool _dismissedUntilLeave;
        private IntPtr _taskbarWindow;
        private uint _settingsCounter, _clickCounter;
        private uint _anchorDpi = 96;
        private PopupRect _anchor;

        private PluginHost(string name, int pid, string logoGeometry)
        {
            _mappingName = name; _parentPid = pid;
            _parent = Process.GetProcessById(pid);
            _mapping = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.ReadWrite);
            _access = _mapping.CreateViewAccessor(0, MapSize, MemoryMappedFileAccess.ReadWrite);
            if (_access.ReadInt32(0) != Magic || _access.ReadInt32(4) != pid) throw new InvalidDataException("Invalid TrafficMonitor companion mapping.");
            // A first click can start this helper. Resume after the last request
            // actually handled, including when a helper has been restarted.
            _settingsCounter = ReadUInt32(20); _clickCounter = ReadUInt32(24);
            _preferences = Preferences.Load();
            _view = new MonitorView(logoGeometry); _view.SetPluginMode(true); _view.ApplyPreferences(_preferences);
            _view.DismissRequested += delegate { _pinned = false; _dismissedUntilLeave = true; HidePopup(); };
            _popup = new Window { Title = "BetterMonitor agents", Content = _view.Panel, Width = 360, Height = Double.NaN, MaxHeight = 450,
                SizeToContent = SizeToContent.Height, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false, ShowActivated = false,
                Topmost = true, Focusable = false, IsHitTestVisible = true };
            _popup.SourceInitialized += OnPopupInitialized;
            _popup.MouseEnter += delegate { _pointerPopup = true; _leave.Stop(); };
            _popup.MouseLeave += delegate { _pointerPopup = false; ScheduleLeave(); };
            _popup.PreviewKeyDown += delegate(object s, System.Windows.Input.KeyEventArgs e) { if (e.Key == System.Windows.Input.Key.Escape) { _pinned = false; HidePopup(); e.Handled = true; } };
            _popup.Closed += delegate { if (!_disposed) Dispose(); };
            _poll = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
            _poll.Tick += Poll;
            _hover = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(Math.Max(1, _preferences.HoverDelayMs)) };
            _hover.Tick += delegate { _hover.Stop(); if (_pointerItem && !_disposed) ShowPopup(false); };
            _leave = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(220) };
            _leave.Tick += delegate { _leave.Stop(); if (!_pointerPopup && !_pointerItem && !_pinned) HidePopup(); };
            _app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
            ApplyConfig(); StartEngine(); _poll.Start();
        }

        public static void Run(string mappingName, string pidText, string logoGeometry)
        {
                int pid;
            if (String.IsNullOrWhiteSpace(mappingName) || !Int32.TryParse(pidText, NumberStyles.None, CultureInfo.InvariantCulture, out pid) || pid <= 0 ||
                !mappingName.StartsWith("Local\\BetterMonitorTM-" + pid.ToString(CultureInfo.InvariantCulture) + "-", StringComparison.OrdinalIgnoreCase)) return;
            PluginHost host = null;
            try {
                host = new PluginHost(mappingName, pid, logoGeometry);
                host._app.Run();
            } catch (Exception ex) { Trace.WriteLine("TrafficMonitor companion could not start: " + ex.Message); }
            finally { if (host != null) host.Dispose(); }
        }

        private void Poll(object sender, EventArgs e)
        {
            if (_disposed) return;
            try {
                if (_parent.HasExited || _access.ReadInt32(8) != 0) { Dispose(); _app.Shutdown(); return; }
                uint settings = ReadUInt32(12), clicks = ReadUInt32(16);
                if (settings != _settingsCounter) { ShowOptionsDialog(); _settingsCounter = settings; _access.Write(20, settings); }
                WriteConfig();
                PopupRect first, second;
                bool hasFirst = ReadRect(32, 48, out first), hasSecond = ReadRect(64, 80, out second);
                bool shellTaskbarHit = false; IntPtr shellRoot = IntPtr.Zero;
                IntPtr cursorHost = (hasFirst || hasSecond) ? FindTaskbarHost(out shellTaskbarHit, out shellRoot) : IntPtr.Zero;
                if (!hasFirst && !hasSecond) { shellTaskbarHit = false; shellRoot = IntPtr.Zero; }
                if (cursorHost == IntPtr.Zero && shellTaskbarHit) cursorHost = FindTaskbarHostChild(shellRoot);
                IntPtr hostWindow = cursorHost;
                if (hostWindow != IntPtr.Zero) _taskbarWindow = hostWindow;
                // The window remains the anchor while the pointer crosses the gap
                // or reads the popup. Hit-testing below still requires a host hit.
                else if (_taskbarWindow != IntPtr.Zero && IsValidTaskbar(_taskbarWindow)) hostWindow = _taskbarWindow;
                else if (_taskbarWindow != IntPtr.Zero) { _taskbarWindow = IntPtr.Zero; _pinned = false; HidePopup(); }
                PopupRect screenFirst = ToScreen(first, hasFirst ? hostWindow : IntPtr.Zero), screenSecond = ToScreen(second, hasSecond ? hostWindow : IntPtr.Zero);
                POINT cursor; GetCursorPos(out cursor); POINT clientCursor = cursor;
                bool overHost = (cursorHost != IntPtr.Zero || shellTaskbarHit) && hostWindow != IntPtr.Zero && IsValidTaskbar(hostWindow) && ScreenToClient(hostWindow, ref clientCursor);
                _pointerItem = overHost && ((hasFirst && first.Contains(clientCursor.X, clientCursor.Y) && screenFirst.Contains(cursor.X, cursor.Y)) ||
                    (hasSecond && second.Contains(clientCursor.X, clientCursor.Y) && screenSecond.Contains(cursor.X, cursor.Y)));
                if (_pointerItem) {
                    _anchor = screenFirst.Contains(cursor.X, cursor.Y) ? screenFirst : screenSecond;
                    _anchorDpi = GetDpiForWindow(hostWindow); if (_anchorDpi == 0) _anchorDpi = 96;
                    _leave.Stop(); if (!_dismissedUntilLeave && !_shown && !_pinned && !_hover.IsEnabled) _hover.Start();
                } else {
                    _dismissedUntilLeave = false;
                    _hover.Stop();
                    if (!_pointerPopup && !_pinned && _shown) ScheduleLeave();
                }
                if (clicks != _clickCounter) { _clickCounter = clicks; _pinned = !_pinned; if (_pinned) ShowPopup(true); else HidePopup(); _access.Write(24, clicks); }
            } catch (Exception ex) { Trace.WriteLine("TrafficMonitor companion stopped: " + ex.Message); Dispose(); _app.Shutdown(); }
        }

        private bool ReadRect(int offset, int stampOffset, out PopupRect rect)
        {
            rect = new PopupRect();
            uint before = ReadUInt32(stampOffset);
            if (before == 0) return false;
            int x = _access.ReadInt32(offset), y = _access.ReadInt32(offset + 4), w = _access.ReadInt32(offset + 8), h = _access.ReadInt32(offset + 12);
            uint after = ReadUInt32(stampOffset);
            uint age = unchecked(GetTickCount() - before);
            int width = w - x, height = h - y;
            if (before != after || age > 1200 || width <= 0 || height <= 0 || width > 2000 || height > 300) return false;
            rect = new PopupRect { Left = x, Top = y, Right = w, Bottom = h };
            return true;
        }

        private IntPtr FindTaskbarHost(out bool shellTaskbarHit, out IntPtr shellRoot)
        {
            shellTaskbarHit = false; shellRoot = IntPtr.Zero;
            POINT p; GetCursorPos(out p); IntPtr hwnd = WindowFromPoint(p);
            for (int i = 0; hwnd != IntPtr.Zero && i < 12; i++, hwnd = GetParent(hwnd)) {
                uint pid; GetWindowThreadProcessId(hwnd, out pid);
                if ((int)pid == _parentPid && IsTaskbarTitle(hwnd)) return hwnd;
                string cls = WindowClass(hwnd);
                if (cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") { shellTaskbarHit = true; shellRoot = hwnd; }
            }
            return IntPtr.Zero;
        }

        private IntPtr FindTaskbarHostChild(IntPtr shellRoot)
        {
            if (shellRoot == IntPtr.Zero) return IntPtr.Zero;
            IntPtr result = IntPtr.Zero;
            EnumChildWindows(shellRoot, delegate(IntPtr child, IntPtr state) {
                uint pid; GetWindowThreadProcessId(child, out pid);
                if ((int)pid == _parentPid && IsTaskbarTitle(child) && IsWindowVisible(child)) { result = child; return false; }
                return true;
            }, IntPtr.Zero);
            return result;
        }

        private bool IsValidTaskbar(IntPtr hwnd)
        {
            if (!IsWindow(hwnd) || !IsWindowVisible(hwnd) || !IsTaskbarTitle(hwnd)) return false;
            uint pid; GetWindowThreadProcessId(hwnd, out pid); return (int)pid == _parentPid;
        }
        private bool IsTaskbarTitle(IntPtr hwnd)
        {
            var title = new StringBuilder(128); return GetWindowText(hwnd, title, title.Capacity) > 0 && title.ToString() == "TrafficMonitorTaskbarWindow";
        }
        private static string WindowClass(IntPtr hwnd) { var value = new StringBuilder(128); return GetClassName(hwnd, value, value.Capacity) == 0 ? "" : value.ToString(); }

        private PopupRect ToScreen(PopupRect rect, IntPtr host)
        {
            if (host == IntPtr.Zero || rect.Right <= rect.Left) return new PopupRect();
            POINT a = new POINT { X = rect.Left, Y = rect.Top }, b = new POINT { X = rect.Right, Y = rect.Bottom };
            if (!ClientToScreen(host, ref a) || !ClientToScreen(host, ref b)) return new PopupRect();
            return new PopupRect { Left = a.X, Top = a.Y, Right = b.X, Bottom = b.Y };
        }

        private void ShowPopup(bool immediate)
        {
            if (_disposed || (_shown && !immediate)) return;
            _hover.Stop(); _leave.Stop(); _view.SetPanelVisible(true);
            _popup.Measure(new Size(360, 450)); _popup.UpdateLayout();
            IntPtr hwnd = new WindowInteropHelper(_popup).EnsureHandle();
            double scale = _anchorDpi / 96.0; int width = (int)Math.Round(360 * scale);
            int height = (int)Math.Round(Math.Min(450, Math.Max(150, _popup.DesiredSize.Height)) * scale);
            System.Drawing.Rectangle work = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((_anchor.Left + _anchor.Right) / 2, (_anchor.Top + _anchor.Bottom) / 2)).WorkingArea;
            System.Drawing.Rectangle placed = ComputePopupBounds(_anchor.Left, _anchor.Top, _anchor.Right, _anchor.Bottom, work, width, height, (int)Math.Round(6 * scale));
            if (!_popup.IsVisible) { _popup.Show(); _shown = true; }
            SetWindowPos(hwnd, HWND_TOPMOST, placed.Left, placed.Top, placed.Width, placed.Height, SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_SHOWWINDOW);
        }

        internal static System.Drawing.Rectangle ComputePopupBounds(int left, int top, int right, int bottom, System.Drawing.Rectangle work, int width, int height, int gap)
        {
            width = Math.Min(width, work.Width); height = Math.Min(height, work.Height);
            int x = Math.Max(work.Left, Math.Min(right - width, work.Right - width));
            int y = bottom + gap;
            if (y + height > work.Bottom) y = top - height - gap;
            y = Math.Max(work.Top, Math.Min(y, work.Bottom - height));
            return new System.Drawing.Rectangle(x, y, width, height);
        }

        private void HidePopup()
        {
            _hover.Stop(); _leave.Stop(); _view.SetPanelVisible(false);
            if (_popup.IsVisible) _popup.Hide(); _shown = false;
        }
        private void ScheduleLeave() { if (!_leave.IsEnabled && !_pinned) _leave.Start(); }

        private void ShowOptionsDialog()
        {
            if (_disposed) return;
            if (_options == null || !_options.IsLoaded) {
                _options = new PluginOptions(_preferences, ApplyPreferences);
                _options.Closed += delegate { _options = null; };
            }
            _options.Show(); _options.WindowState = WindowState.Normal; _options.Activate();
        }

        private void ApplyPreferences(Preferences next)
        {
            if (next == null || _disposed) return;
            Preferences value = next.Clone(); value.Validate(); value.Save();
            bool restart = EngineSettingsChanged(_preferences, value);
            _preferences = value; _view.ApplyPreferences(value); _hover.Interval = TimeSpan.FromMilliseconds(Math.Max(1, value.HoverDelayMs));
            ApplyConfig(); if (restart) { StopEngine(); StartEngine(); }
        }

        private static bool EngineSettingsChanged(Preferences a, Preferences b)
        {
            if (a.IntervalMs != b.IntervalMs || a.Providers.Length != b.Providers.Length) return true;
            for (int i = 0; i < a.Providers.Length; i++) if (!String.Equals(a.Providers[i], b.Providers[i], StringComparison.OrdinalIgnoreCase)) return true;
            foreach (string key in new[] { "codex", "claude", "copilot", "cursor", "opencode" }) { string x, y; a.Roots.TryGetValue(key, out x); b.Roots.TryGetValue(key, out y); if (!String.Equals(x ?? "", y ?? "", StringComparison.OrdinalIgnoreCase)) return true; }
            return false;
        }

        private void ApplyConfig()
        {
            WriteConfig();
            if (_shown) ShowPopup(true);
        }
        private void WriteConfig()
        {
            _access.Write(96, Remaining()); _access.Write(100, ActiveCount());
            _access.Write(104, _preferences.PluginAgentPadding); _access.Write(108, _preferences.PluginAgentGap);
            _access.Write(112, _preferences.PluginFontSizePt); _access.Write(116, _preferences.Animations ? 1 : 0);
        }
        private int Remaining()
        {
            if (_lastFrame == null) return -1;
            IDictionary<string, object> codex; object obj; if (!_lastFrame.TryGetValue("codex", out obj) || (codex = obj as IDictionary<string, object>) == null) return -1;
            object primaryObj; IDictionary<string, object> primary;
            if (!codex.TryGetValue("primary", out primaryObj) || (primary = primaryObj as IDictionary<string, object>) == null) return -1;
            object value; double used; if (!primary.TryGetValue("used_pct", out value) || !Double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out used)) return -1;
            object reset; double resetAt; if (primary.TryGetValue("reset_at", out reset) && Double.TryParse(Convert.ToString(reset, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out resetAt) && resetAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return -1;
            return Math.Max(0, Math.Min(100, (int)Math.Round(100.0 - used)));
        }
        private int ActiveCount()
        {
            if (_lastFrame == null) return -1; int count = 0; bool known = false; object codexObj; IDictionary<string, object> codex;
            if (_lastFrame.TryGetValue("codex", out codexObj) && (codex = codexObj as IDictionary<string, object>) != null) { object arr; var agents = codex.TryGetValue("agents", out arr) ? arr as System.Collections.IList : null; if (agents != null) { count += agents.Count; known = true; } }
            object providersObj; var providers = _lastFrame.TryGetValue("providers", out providersObj) ? providersObj as System.Collections.IList : null;
            if (providers != null) foreach (object item in providers) { var p = item as System.Collections.Generic.IDictionary<string, object>; object n; int active; if (p != null && p.TryGetValue("active_count", out n) && n != null && Int32.TryParse(Convert.ToString(n, CultureInfo.InvariantCulture), out active)) { count += Math.Max(0, active); known = true; } }
            return known ? count : -1;
        }

        private System.Collections.Generic.Dictionary<string, object> _lastFrame;
        private void StartEngine()
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bettermonitor-engine.exe"); if (!File.Exists(path)) return;
            try {
                var start = new ProcessStartInfo(path, "--agents-stream") { WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false) };
                start.EnvironmentVariables["BETTERMONITOR_PROVIDERS"] = String.Join(",", _preferences.Providers);
                start.EnvironmentVariables["BETTERMONITOR_INTERVAL_MS"] = _preferences.IntervalMs.ToString(CultureInfo.InvariantCulture);
                SetRoot(start, "claude", "CLAUDE"); SetRoot(start, "copilot", "COPILOT"); SetRoot(start, "cursor", "CURSOR"); SetRoot(start, "opencode", "OPENCODE");
                string codexRoot; if (_preferences.Roots.TryGetValue("codex", out codexRoot) && !String.IsNullOrWhiteSpace(codexRoot)) { start.EnvironmentVariables["BETTERMONITOR_CODEX_ROOT"] = codexRoot; start.EnvironmentVariables["CODEX_HOME"] = codexRoot; }
                Process process = new Process { StartInfo = start, EnableRaisingEvents = true }; _engine = process; if (!process.Start()) return; process.BeginErrorReadLine();
                Task.Factory.StartNew(delegate { ReadFrames(process); }, TaskCreationOptions.LongRunning);
            } catch (Exception ex) { Trace.WriteLine("Agent engine could not start: " + ex.Message); }
        }
        private void SetRoot(ProcessStartInfo start, string key, string suffix) { string root; if (_preferences.Roots.TryGetValue(key, out root) && !String.IsNullOrWhiteSpace(root)) start.EnvironmentVariables["BETTERMONITOR_" + suffix + "_ROOT"] = root; }
        private void ReadFrames(Process process)
        {
            try { string line; while (!_disposed && !process.HasExited && (line = process.StandardOutput.ReadLine()) != null) try { var frame = new JavaScriptSerializer().Deserialize<System.Collections.Generic.Dictionary<string, object>>(line); if (frame != null) _app.Dispatcher.BeginInvoke(new Action(delegate { if (!_disposed && Object.ReferenceEquals(_engine, process)) { _lastFrame = frame; _view.Update(frame); WriteConfig(); } })); } catch (Exception ex) { Trace.WriteLine("Invalid agent frame: " + ex.Message); } }
            catch (Exception ex) { if (!_disposed) Trace.WriteLine("Agent stream ended: " + ex.Message); }
            if (!_disposed) try { _app.Dispatcher.BeginInvoke(new Action(delegate { if (!_disposed && Object.ReferenceEquals(_engine, process)) { _lastFrame = null; _view.Update(null); WriteConfig(); } })); } catch { }
        }

        private uint ReadUInt32(int offset) { return unchecked((uint)_access.ReadInt32(offset)); }
        private void OnPopupInitialized(object sender, EventArgs e) { IntPtr hwnd = new WindowInteropHelper(_popup).Handle; int ex = GetWindowLong(hwnd, GWL_EXSTYLE); SetWindowLong(hwnd, GWL_EXSTYLE, (ex | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)); }
        private void OnProcessExit(object sender, EventArgs e) { Dispose(); }
        private void StopEngine()
        {
            Process p = _engine; _engine = null; _lastFrame = null;
            if (_app != null && !_disposed) try { _view.Update(null); WriteConfig(); } catch { }
            try { if (p != null && !p.HasExited) { try { p.StandardInput.Close(); } catch { } if (!p.WaitForExit(800)) p.Kill(); } } catch { }
            if (p != null) p.Dispose();
        }
        public void Dispose()
        {
            if (_disposed) return; _disposed = true; AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
            if (_poll != null) _poll.Stop(); if (_hover != null) _hover.Stop(); if (_leave != null) _leave.Stop(); StopEngine();
            try { if (_options != null) _options.Close(); if (_popup != null) _popup.Close(); } catch { }
            if (_access != null) _access.Dispose(); if (_mapping != null) _mapping.Dispose(); if (_parent != null) _parent.Dispose();
        }

        private struct PopupRect { public int Left, Top, Right, Bottom; public bool Contains(int x, int y) { return x >= Left && x < Right && y >= Top && y < Bottom; } }
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
        private const uint SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40, SWP_NOOWNERZORDER = 0x200;
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT point);
        [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder name, int maxCount);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int maxCount);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref POINT point);
        [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hwnd, ref POINT point);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
        [DllImport("kernel32.dll")] private static extern uint GetTickCount();
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    }
}
