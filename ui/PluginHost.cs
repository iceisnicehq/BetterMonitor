// Host for the native TrafficMonitor taskbar items. It never creates the standalone strip or a permanent tray icon.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Diagnostics;
using Microsoft.Win32;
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
        private readonly SensorRecovery _recovery;
        private readonly MemoryMappedFile _mapping;
        private readonly MemoryMappedViewAccessor _access;
        private readonly IconPublisher _icons;
        private readonly Application _app;
        private readonly AgentPopover _popover;
        private readonly Window _popup;
        private readonly DispatcherTimer _poll;
        private HoverWindow _strip, _hardware;
        private int _hoverKind;
        private long _hoverSince, _nextStripRefresh;
        private bool _ignorePet, _quotaOnly;
        private readonly Stopwatch _transitionClock = new Stopwatch();
        private Process _engine;
        private long _nextEngineStart;
        private int _engineRetryMs = 1000;
        private Preferences _preferences;
        private PluginOptions _options;
        private readonly DotChannel _dot = new DotChannel();
        private readonly ResetFeed _resetFeed;
        private volatile ResetNotice _resetNews;
        private ResetAnnouncements _announcements;
        private ResetPill _resetPill;
        private ResetNotice _previewReset;
        private long _nextPillLayout;
        private ResetNotice CurrentNews {
            get {
                var notice=_resetNews;
                return notice!=null && notice.Expires>DateTimeOffset.UtcNow ? notice : null;
            }
        }
        private HwndSource _shortcut;
        private bool _shortcutSet, _wasPinned;
        private System.Drawing.Rectangle _lastDotBounds;
        private readonly QuotaAlerts _quotaAlerts = new QuotaAlerts();
        private bool _disposed, _pointerItem, _shown;
        private bool _transitioning;
        private bool _renderSubscribed;
        private double _motion;
        private double _motionFrom, _motionTo;
        private long _motionStart;
        private IntPtr _nativeTip;
        private bool _nativeTipSuppressed;
        private bool _glassEnabled;
        private System.Drawing.Rectangle _popupBounds;
        private IntPtr _taskbarWindow;
        private uint _settingsCounter, _clickCounter;
        private uint _anchorDpi = 96;
        private PopupRect _anchor;
        private readonly TaskbarTargets _targets = new TaskbarTargets();
        private TaskbarTarget _hoverTarget;
        private readonly DotHoverDwell _dotHoverDwell = new DotHoverDwell();

        private PluginHost(string name, int pid, string logoGeometry)
        {
            _mappingName = name; _parentPid = pid;
            _recovery = new SensorRecovery(name);
            _transitionClock.Start();
            _parent = Process.GetProcessById(pid);
            _mapping = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.ReadWrite);
            _access = _mapping.CreateViewAccessor(0, MapSize, MemoryMappedFileAccess.ReadWrite);
            if (_access.ReadInt32(0) != Magic || _access.ReadInt32(4) != pid) throw new InvalidDataException("Invalid TrafficMonitor companion mapping.");
            int mapBytes = _access.ReadInt32(28);
            if (mapBytes == IconPublisher.MapSize || mapBytes == HardwareSample.MapBytes || mapBytes == HardwareSample.TrayMapBytes || mapBytes == TaskbarTargets.MapBytes) {
                _access.Dispose();
                _access = _mapping.CreateViewAccessor(0, mapBytes, MemoryMappedFileAccess.ReadWrite);
                _icons = new IconPublisher(_access);
            }
            // A first click can start this helper. Resume after the last request
            // actually handled, including when a helper has been restarted.
            _settingsCounter = ReadUInt32(20); _clickCounter = ReadUInt32(24);
            _preferences = Preferences.Load();
            _popover = new AgentPopover(logoGeometry); _popover.ApplyPreferences(_preferences);
            _popup = new Window { Title = "BetterMonitor agents", Content = _popover, Width = Double.NaN, Height = Double.NaN, MaxHeight = 500,
                SizeToContent = SizeToContent.Manual, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = true, Background = Brushes.Transparent, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false,
                Topmost = true, Focusable = false, IsHitTestVisible = true };
            _popup.SourceInitialized += OnPopupInitialized;
            _popup.Closed += delegate { if (!_disposed) Dispose(); };
            _poll = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
            _poll.Tick += Poll;
            _app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
            _dot.LaunchFailed += delegate {
                _app.Dispatcher.BeginInvoke(new Action(delegate {
                    if (!_disposed) MessageBox.Show("The Dot panel could not start. Check that Explorer is running and that the full plugin package is installed.", "BetterMonitor");
                }));
            };
            _resetFeed = new ResetFeed(delegate(string json) {
                _resetNews=ResetNotice.Refresh(json,DateTimeOffset.UtcNow,_resetNews);
            });
            SetShortcut(); ConfigureNativeGlass();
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
            finally {
                if (host != null) {
                    try { host.Dispose(); }
                    finally { host._recovery.Finish(); }
                }
            }
        }

        private int HealthySensorFrame()
        {
            if (!HardwareSample.Fresh(_access,GetTickCount())) return 0;
            var frame = HardwareSample.Read(_access,0);
            return frame != null && HardwareSample.Percent(frame[HardwareSample.Gpu]) &&
                HardwareSample.Temperature(frame[HardwareSample.GpuTemp]) ? frame.Sequence : 0;
        }

        private void Poll(object sender, EventArgs e)
        {
            if (_disposed) return;
            try {
                if (_parent.HasExited || _access.ReadInt32(8) != 0) { Dispose(); _app.Shutdown(); return; }
                if (_recovery.Closing && _recovery.Poll(_parent,_transitionClock.ElapsedMilliseconds,true,false,null)) return;
                if (_engine == null && _transitionClock.ElapsedMilliseconds >= _nextEngineStart) StartEngine();
                uint settings = ReadUInt32(12), clicks = ReadUInt32(16);
                if (settings != _settingsCounter) { ShowOptionsDialog(); _settingsCounter = settings; _access.Write(20, settings); }
                WriteConfig();
                UpdateOptionsPreview();
                _dot.Poll(_preferences, _access);
                long now = _transitionClock.ElapsedMilliseconds;
                if (_recovery.Due(now) && _recovery.Poll(_parent,now,_preferences.RecoverSensorErrors,
                    clicks != _clickCounter || (_options != null && _options.IsVisible) || !_dot.SafeToRestart,
                    HealthySensorFrame)) return;
                if (_dot.Usage && _popover.SetResetNotice(CurrentNews) && _shown && _popup.IsVisible)
                    PositionPopup();
                if (_lastDotBounds != _dot.Bounds) {
                    _lastDotBounds = _dot.Bounds;
                    if (_dot.Usage && _shown && _popup.IsVisible && _motionTo == 1) {
                        var oldBounds = _popupBounds;
                        PositionPopup();
                        if (_popupBounds != oldBounds) {
                            // Exclude the previous window from its own glass
                            // capture, then reveal it from the new near edge.
                            _popup.Hide();
                            ShowPopup(false);
                        }
                    }
                }
                if (_dot.Usage != _wasPinned) {
                    _wasPinned = _dot.Usage;
                    if (_wasPinned) ShowPopup(false);
                    else HidePopup();
                }
                bool hasTarget = _targets.Refresh(_access,GetTickCount());
                bool shellTaskbarHit = false; IntPtr shellRoot = IntPtr.Zero;
                bool probe = hasTarget || (_preferences.HardwareHover && _access.Capacity >= HardwareSample.MapBytes);
                IntPtr cursorHost = probe ? FindTaskbarHost(out shellTaskbarHit, out shellRoot) : IntPtr.Zero;
                if (cursorHost == IntPtr.Zero && shellTaskbarHit) cursorHost = FindTaskbarHostChild(shellRoot);
                IntPtr hostWindow = cursorHost;
                if (hostWindow != IntPtr.Zero) _taskbarWindow = hostWindow;
                // The window remains the anchor while the pointer crosses the gap
                // or reads the popup. Hit-testing below still requires a host hit.
                else if (_taskbarWindow != IntPtr.Zero && IsValidTaskbar(_taskbarWindow)) hostWindow = _taskbarWindow;
                else if (_taskbarWindow != IntPtr.Zero) { _taskbarWindow = IntPtr.Zero; HideHover(); }
                POINT cursor; GetCursorPos(out cursor); POINT clientCursor = cursor;
                bool overHost = (cursorHost != IntPtr.Zero || shellTaskbarHit) && hostWindow != IntPtr.Zero &&
                    IsValidTaskbar(hostWindow) && ScreenToClient(hostWindow, ref clientCursor);
                var target = overHost ? _targets.Hit(clientCursor.X,clientCursor.Y) : new TaskbarTarget();
                var screen = ToScreen(target.Bounds,hostWindow);
                _pointerItem = target.Valid && screen.Contains(cursor.X, cursor.Y);
                if (_pointerItem) {
                    _hoverTarget = target;
                    _anchor = screen;
                    _anchorDpi = GetDpiForWindow(hostWindow); if (_anchorDpi == 0) _anchorDpi = 96;
                }
                bool warmHover = _preferences.DotWarmOnHover && !_preferences.DotAlwaysReady &&
                    _pointerItem && !_ignorePet && !_dot.Open && !_dot.Calling && clicks == _clickCounter;
                bool warm = _dotHoverDwell.Update(warmHover,_transitionClock.ElapsedMilliseconds);
                if (clicks == _clickCounter) _dot.SetTaskbarHover(warm,_preferences);
                if (_dot.Open) PublishTaskbarAreas(hostWindow);
                RouteHover(hostWindow,overHost,clientCursor,_anchor,cursor);
                UpdateResetPill(cursor,clicks!=_clickCounter);
                PublishPanelState(shellRoot);
                if (clicks != _clickCounter) {
                    // The host already hit-tested the click. The pointer can have
                    // left the taskbar by the time this polling tick runs.
                    _clickCounter = clicks;
                    _access.Write(24, clicks);
                    ToggleDot(true);
                }
            } catch (Exception ex) { Trace.WriteLine("TrafficMonitor companion stopped: " + ex.Message); Dispose(); _app.Shutdown(); }
        }

        private void PublishPanelState(IntPtr shellRoot=default(IntPtr))
        {
            // Publish the handoff only once the visible layer has its frame.
            // Keep it through the last frame of the closing animation.
            int flags = _disposed ? 0 : (_dot.Open ? 1 : 0) | (_dot.Calling ? 2 : 0);
            if (!_disposed && _strip != null && _strip.EnsureTaskbarLayer(_taskbarWindow,shellRoot))
                flags |= (_strip.Usage.HasPet ? 12 : 4) | (_quotaOnly ? 16 : 0);
            int previous = _access.ReadInt32(56);
            if (previous == flags) return;
            _access.Write(56,flags);
            if (((previous ^ flags) & 28) != 0 && _taskbarWindow != IntPtr.Zero && IsValidTaskbar(_taskbarWindow))
                InvalidateRect(_taskbarWindow,IntPtr.Zero,false);
        }

        private System.Drawing.Rectangle PaintedRing(IntPtr host, System.Drawing.Rectangle item)
        {
            if (!_preferences.ShowQuotaRing) return System.Drawing.Rectangle.Empty;
            int metrics = _hoverTarget.RingMetrics;
            int size = metrics & 0x7fff, centerY = metrics >> 16;
            // An active-count-only item has no ring to hand over.
            if (size < 6 || size > item.Height || centerY <= 0 || centerY >= item.Height)
                return System.Drawing.Rectangle.Empty;
            var center = new POINT { X = _hoverTarget.CenterX, Y = _hoverTarget.Bounds.Top + centerY };
            if (!ClientToScreen(host,ref center)) return System.Drawing.Rectangle.Empty;
            var ring = new System.Drawing.Rectangle(center.X - size/2,center.Y - size/2,size,size);
            if (!item.Contains(ring)) return System.Drawing.Rectangle.Empty;
            _quotaOnly = (metrics & 0x8000) != 0;
            return ring;
        }

        private void RouteHover(IntPtr host, bool onHost, POINT client, PopupRect item, POINT screenPoint)
        {
            bool readingNews=false;
            if (_hoverKind==1 && _strip!=null && _strip.Showing) {
                var previous=_strip.Usage.Notice;
                if (previous!=null) {
                    var current=CurrentNews;
                    if (current==null) { HideHover(); return; }
                    if (!ReferenceEquals(current,previous)) _strip.Usage.SetNotice(current);
                }
                readingNews=host!=IntPtr.Zero && !_dot.Open && !_pointerItem &&
                    _strip.OverNewsTail(screenPoint.X,screenPoint.Y);
            }
            RECT full = new RECT();
            bool hardware = !readingNews && !_pointerItem && onHost && _preferences.HardwareHover &&
                HardwareSample.Fresh(_access,GetTickCount()) && GetClientRect(host,out full) &&
                client.X >= full.Left && client.X < full.Right && client.Y >= full.Top && client.Y < full.Bottom;
            if (!_pointerItem) _ignorePet = false;
            int next = readingNews || (_pointerItem && !_ignorePet) ? 1 : hardware ? 2 : 0;
            SuppressNativeTooltip(host,_pointerItem || readingNews || hardware,onHost);
            if (_hoverKind != next) {
                HideHover();
                _hoverKind = next; _hoverSince = _transitionClock.ElapsedMilliseconds;
            }
            if (next == 0 || _transitionClock.ElapsedMilliseconds - _hoverSince < _preferences.HoverDelayMs) return;
            uint dpi = GetDpiForWindow(host);
            if (dpi == 0) dpi = 96;
            if (next == 1) {
                if (_strip == null) {
                    _strip = new HoverWindow(false);
                    // Show raises this event before the final native placement.
                    // Acquire only after Present completes, release immediately on hide.
                    _strip.IsVisibleChanged += delegate { if (!_disposed && !_strip.IsVisible) PublishPanelState(); };
                }
                if (!_strip.Showing) {
                    // With a short hover delay the strip may open before the
                    // pill's dwell completes. Keep it out of the glass capture.
                    if (_pointerItem && _resetPill!=null && _resetPill.IsVisible) {
                        AcknowledgeReset();
                        _resetPill.Dismiss(false);
                    }
                    RefreshLimitsIfDue();
                    // Snapshot the notice for this expansion. A poll completing
                    // mid-animation must not move the target under the cursor.
                    _strip.Usage.SetNotice(CurrentNews);
                }
                if (!_strip.Showing || _transitionClock.ElapsedMilliseconds >= _nextStripRefresh) {
                    _nextStripRefresh = _transitionClock.ElapsedMilliseconds + 500;
                    long reset; int remaining = Remaining(out reset);
                    _strip.Usage.Refresh(_preferences.ShowQuotaRing ? remaining : -1,reset,ActiveCount(),EstimatedReset(),AnimationsEnabled);
                }
                var space = System.Drawing.Rectangle.FromLTRB(item.Left,item.Top,item.Right,item.Bottom);
                byte[] pixels = _icons != null && _preferences.ShowQuotaRing ? _icons.CurrentPixels : null;
                _strip.Present(space,System.Drawing.Rectangle.Empty,dpi,_preferences,_glassEnabled,AnimationsEnabled,
                               PaintedRing(host,space),pixels,_dot.Calling);
            } else {
                if (_hardware == null) _hardware = new HoverWindow(true);
                var sample = HardwareSample.Read(_access,_hardware.Showing ? _hardware.Hardware.Sequence : 0);
                if (sample == null && !_hardware.Showing) return;
                if (sample != null) _hardware.Hardware.Refresh(sample,_preferences,AnimationsEnabled);
                if (!GetWindowRect(host,out full)) return;
                var space = System.Drawing.Rectangle.FromLTRB(full.Left,full.Top,full.Right,full.Bottom);
                if (_resetPill!=null && _resetPill.IsVisible) _resetPill.Dismiss(false);
                _hardware.Present(space,_dot.Bounds,dpi,_preferences,_glassEnabled,AnimationsEnabled);
            }
        }

        private void HideHover()
        {
            if (_strip != null) _strip.Dismiss(AnimationsEnabled);
            if (_hardware != null) _hardware.Dismiss(AnimationsEnabled);
            _hoverKind = 0;
        }

        // Dot checks click-away faster than our host poll. Send every trigger
        // in advance so a quick click on another item toggles exactly once.
        private void PublishTaskbarAreas(IntPtr host)
        {
            for (int kind = 0; kind < TaskbarTargets.Count; ++kind) {
                var item = _targets[kind];
                var area = item.Fresh ? ToScreen(item.Bounds,host) : new PopupRect();
                _dot.SetTaskbarArea(kind,System.Drawing.Rectangle.FromLTRB(area.Left,area.Top,area.Right,area.Bottom));
            }
        }

        private void ResolveTaskbar()
        {
            if (!IsValidTaskbar(_taskbarWindow)) {
                // A shortcut or announcement can precede the very first hover.
                EnumWindows(delegate(IntPtr window, IntPtr unused) {
                    if (IsValidTaskbar(window)) _taskbarWindow = window;
                    else {
                        string kind = WindowClass(window);
                        if (kind == "Shell_TrayWnd" || kind == "Shell_SecondaryTrayWnd") {
                            var child = FindTaskbarHostChild(window);
                            if (child != IntPtr.Zero) _taskbarWindow = child;
                        }
                    }
                    return !IsValidTaskbar(_taskbarWindow);
                }, IntPtr.Zero);
            }
        }

        private void AcknowledgeReset()
        {
            if (_resetPill==null || _resetPill.Notice==null) return;
            var shown=_resetPill.Notice;
            if (shown==_previewReset) _previewReset=null;
            else if (_announcements!=null) _announcements.Acknowledge(shown);
            _resetPill.Dismiss(AnimationsEnabled);
        }

        private void UpdateResetPill(POINT cursor,bool clicked)
        {
            var notice=_previewReset ?? (_preferences.NotifyResetAnnouncements ? _resetNews : null);
            bool showing=_resetPill!=null && _resetPill.Notice!=null;
            bool preview=_previewReset!=null;
            if (notice==null && !showing) return;
            if (notice!=null && !preview) {
                if (_announcements==null) _announcements=new ResetAnnouncements(Preferences.SettingsDirectory);
                if (!_announcements.Pending(notice,DateTimeOffset.UtcNow)) notice=null;
            }
            if (clicked && showing) AcknowledgeReset();
            if (notice==null || clicked || _dot.Open || _dot.Calling || !_dot.Bounds.IsEmpty ||
                (!preview && _options!=null && _options.IsVisible) || (_hardware!=null && _hardware.IsVisible) ||
                (!showing && _strip!=null && _strip.IsVisible)) {
                if (showing) _resetPill.Dismiss(AnimationsEnabled);
                return;
            }

            var point=new System.Drawing.Point(cursor.X,cursor.Y);
            long now=_transitionClock.ElapsedMilliseconds;
            if (showing) _resetPill.CheckHover(point,_pointerItem,now);
            if ((showing && _resetPill.Notice==null) || now<_nextPillLayout || (!showing && _pointerItem)) return;
            _nextPillLayout=now+500;

            // Wait for a real, visible taskbar item. The shortcut's cursor
            // fallback would put a notification over the user's current work.
            var target=_targets.Anchor(false);
            int state;
            const int acceptsNotifications=5;
            if ((!preview && SHQueryUserNotificationState(out state)==0 && state!=acceptsNotifications) ||
                !target.Valid || (!target.Fresh && (!showing || target.Age>5000))) {
                if (showing) _resetPill.Dismiss(false);
                return;
            }
            ResolveTaskbar();
            var bounds=ToScreen(target.Bounds,_taskbarWindow);
            int center=target.CenterX>target.Bounds.Left && target.CenterX<target.Bounds.Right
                ? bounds.Left+target.CenterX-target.Bounds.Left : (bounds.Left+bounds.Right)/2;
            var pet=new System.Drawing.Rectangle(center,bounds.Top,1,bounds.Bottom-bounds.Top);
            var screen=System.Windows.Forms.Screen.FromRectangle(pet);
            if (pet.Height<=0 || !screen.Bounds.Contains(center,pet.Top+pet.Height/2)) {
                if (showing) _resetPill.Dismiss(false);
                return;
            }
            uint dpi=GetDpiForWindow(_taskbarWindow);
            if (_resetPill==null) {
                _resetPill=new ResetPill();
                _resetPill.Acknowledged+=AcknowledgeReset;
            }
            if (_resetPill.Present(notice,pet,screen.WorkingArea,dpi==0 ? 1 : dpi/96.0,point,
                                   _preferences,_glassEnabled,AnimationsEnabled) && !preview)
                _announcements.Presented(notice);
        }

        private void ToggleDot(bool click)
        {
            if (_disposed || _recovery.Closing) return;
            _ignorePet = _pointerItem; HideHover();
            if (_resetPill!=null && _resetPill.IsVisible) _resetPill.Dismiss(false);
            IntPtr reported = click ? new IntPtr(_access.ReadInt64(88)) : IntPtr.Zero;
            if (IsValidTaskbar(reported)) _taskbarWindow = reported;
            ResolveTaskbar();
            int center = Int32.MinValue;
            _targets.Refresh(_access,GetTickCount());
            var target = _targets.Anchor(click);
            var item = target.Bounds;
            if (IsValidTaskbar(_taskbarWindow) && target.Valid) {
                _anchor = ToScreen(item,_taskbarWindow);
                _anchorDpi = GetDpiForWindow(_taskbarWindow);
                var pet = new POINT { X = target.CenterX, Y = item.Top };
                if (pet.X > item.Left && pet.X < item.Right && ClientToScreen(_taskbarWindow,ref pet))
                    center = pet.X;
            } else if (_anchor.Right <= _anchor.Left || !IsValidTaskbar(_taskbarWindow)) {
                POINT point; GetCursorPos(out point);
                _anchor = new PopupRect { Left = point.X, Top = point.Y, Right = point.X + 1, Bottom = point.Y + 1 };
                _anchorDpi = 96;
            }
            if (_anchorDpi == 0) _anchorDpi = 96;
            var bounds = System.Drawing.Rectangle.FromLTRB(_anchor.Left, _anchor.Top, _anchor.Right, _anchor.Bottom);
            _dot.Toggle(bounds, center, (int)_anchorDpi, _preferences, _access);
            PublishTaskbarAreas(_taskbarWindow);
        }

        private void SetShortcut()
        {
            if (_preferences.DotShortcut == _shortcutSet) return;
            if (!_preferences.DotShortcut) {
                UnregisterHotKey(_shortcut.Handle, 1);
                _shortcutSet = false;
                return;
            }
            if (_shortcut == null) {
                _shortcut = new HwndSource(new HwndSourceParameters("BetterMonitor shortcut") {
                    ParentWindow = new IntPtr(-3), WindowStyle = 0, Width = 0, Height = 0
                });
                _shortcut.AddHook(delegate(IntPtr window, int msg, IntPtr wp, IntPtr lp, ref bool handled) {
                    if (msg == 0x0312 && wp == new IntPtr(1)) {
                        handled = true;
                        _app.Dispatcher.BeginInvoke(new Action(delegate { ToggleDot(false); }));
                    }
                    return IntPtr.Zero;
                });
            }
            _shortcutSet = RegisterHotKey(_shortcut.Handle, 1, 0x4003, 0xBE); // Ctrl+Alt+period, no repeat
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

        private PopupRect ToScreen(System.Drawing.Rectangle rect, IntPtr host)
        {
            if (host == IntPtr.Zero || rect.Right <= rect.Left) return new PopupRect();
            POINT a = new POINT { X = rect.Left, Y = rect.Top }, b = new POINT { X = rect.Right, Y = rect.Bottom };
            if (!ClientToScreen(host, ref a) || !ClientToScreen(host, ref b)) return new PopupRect();
            return new PopupRect { Left = a.X, Top = a.Y, Right = b.X, Bottom = b.Y };
        }

        private void ShowPopup(bool immediate)
        {
            if (_disposed || !_dot.Usage) return;
            if (!_popup.IsVisible) {
                _motion = immediate || !AnimationsEnabled ? 1 : 0;
                _motionTo = _motion;
                ApplyPopupMotion();
            }
            PositionPopup();
            if (!_popup.IsVisible) {
                CapturePopupBackdrop();
                ApplyPopupMotion(); _popup.Show(); _shown = true;
                RefreshLimitsIfDue();
            }
            IntPtr hwnd = new WindowInteropHelper(_popup).Handle;
            SetWindowPos(hwnd, HWND_TOPMOST, _popupBounds.Left, _popupBounds.Top, _popupBounds.Width, _popupBounds.Height, SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_SHOWWINDOW);
            if (immediate || !AnimationsEnabled) { StopTransition(); _motion = 1; _motionTo = 1; ApplyPopupMotion(); }
            else BeginTransition(1);
        }

        private void PositionPopup()
        {
            double scale = _anchorDpi / 96.0;
            var dot = _dot.Bounds;
            if (!_dot.Usage || dot.IsEmpty) return;
            var work = System.Windows.Forms.Screen.FromRectangle(dot).WorkingArea;
            int gap = (int)Math.Round(7*scale);
            int room = Math.Max(dot.Top-work.Top-gap,work.Bottom-dot.Bottom-gap);
            double availableHeightDip = Math.Max(150,Math.Min(500,room / scale));
            _popover.MaxHeight = availableHeightDip;
            _popover.Measure(new Size(_popover.Width, availableHeightDip));
            double widthDip = Math.Min(_popover.DesiredSize.Width, work.Width / scale);
            double heightDip = Math.Min(availableHeightDip, Math.Max(150, _popover.DesiredSize.Height));
            _popup.Width = widthDip; _popup.Height = heightDip; _popup.UpdateLayout();
            int width = (int)Math.Round(widthDip * scale), height = (int)Math.Round(heightDip * scale);
            _popupBounds = StatisticsBounds(dot,work,width,height,gap);
            _popover.SetFrostOrigin(_popupBounds.Top>=dot.Bottom ? Dock.Top : Dock.Bottom);
            _dot.SetStatisticsBounds(_popupBounds);
            _popup.Left = _popupBounds.Left / scale; _popup.Top = _popupBounds.Top / scale;
            IntPtr hwnd = new WindowInteropHelper(_popup).EnsureHandle();
            SetWindowPos(hwnd, HWND_TOPMOST, _popupBounds.Left, _popupBounds.Top, _popupBounds.Width, _popupBounds.Height, SWP_NOACTIVATE | SWP_NOOWNERZORDER);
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

        internal static System.Drawing.Rectangle StatisticsBounds(System.Drawing.Rectangle dot, System.Drawing.Rectangle work,
            int width, int height, int gap)
        {
            int x = Math.Max(work.Left,Math.Min(dot.Left+(dot.Width-width)/2,work.Right-width));
            int y = dot.Top - gap - height;
            if (y < work.Top && dot.Bottom + gap + height <= work.Bottom) y = dot.Bottom + gap;
            return new System.Drawing.Rectangle(x,Math.Max(work.Top,Math.Min(y,work.Bottom-height)),width,height);
        }

        internal static System.Drawing.Rectangle SideBounds(System.Drawing.Rectangle popup, System.Drawing.Rectangle dot,
            System.Drawing.Rectangle work, int gap)
        {
            int right = dot.Right + gap, left = dot.Left - gap - popup.Width;
            if (left >= work.Left || right + popup.Width <= work.Right) {
                popup.X = left >= work.Left ? left : right;
                popup.Y = Math.Max(work.Top, Math.Min(dot.Bottom - popup.Height, work.Bottom - popup.Height));
            } else if (dot.Top - gap - popup.Height >= work.Top) {
                popup.Y = dot.Top - gap - popup.Height;
            } else if (dot.Bottom + gap + popup.Height <= work.Bottom) {
                popup.Y = dot.Bottom + gap;
            }
            return popup;
        }

        private void HidePopup()
        {
            _dot.SetStatisticsBounds(System.Drawing.Rectangle.Empty);
            if (!_popup.IsVisible) { _shown = false; ReleasePopupBackdrop(); return; }
            if (!AnimationsEnabled) { StopTransition(); _motion = 0; _motionTo = 0; ApplyPopupMotion(); _popup.Hide(); _shown = false; ReleasePopupBackdrop(); return; }
            BeginTransition(0);
        }

        private void BeginTransition(double target)
        {
            if (_motion == target) {
                StopTransition(); _motionTo = target; ApplyPopupMotion();
                if (target == 0 && !_dot.Usage && _popup.IsVisible) { _popup.Hide(); _shown = false; ReleasePopupBackdrop(); }
                return;
            }
            _motionFrom = _motion; _motionTo = target; _motionStart = _transitionClock.ElapsedMilliseconds;
            _transitioning = true;
            if (!_renderSubscribed) { CompositionTarget.Rendering += AnimatePopup; _renderSubscribed = true; }
        }

        private void StopTransition()
        {
            _transitioning = false;
            if (_renderSubscribed) { CompositionTarget.Rendering -= AnimatePopup; _renderSubscribed = false; }
        }

        private void AnimatePopup(object sender, EventArgs e)
        {
            if (!_transitioning) { StopTransition(); return; }
            double elapsed = _transitionClock.ElapsedMilliseconds - _motionStart;
            double duration = Math.Max(1, 210 * Math.Abs(_motionTo - _motionFrom));
            double t = Math.Min(1, elapsed / duration); t = t * t * (3 - 2 * t);
            _motion = _motionFrom + (_motionTo - _motionFrom) * t; ApplyPopupMotion();
            if (elapsed < duration) return;
            _motion = _motionTo; StopTransition(); ApplyPopupMotion();
            if (_motionTo == 0 && !_dot.Usage && _popup.IsVisible) { _popup.Hide(); _shown = false; ReleasePopupBackdrop(); }
        }

        private void ApplyPopupMotion()
        {
            _popup.Opacity = _motion;
            _popover.SetFrostMotion(_motion);
            _popover.ContentMotion.Y = 10 * (1 - _motion);
            _popover.ContentMotion.X = 0;
        }

        private void SuppressNativeTooltip(IntPtr host, bool suppress, bool relayHostMouseMove = false)
        {
            if (host == IntPtr.Zero || !IsValidTaskbar(host)) suppress = false;
            if (suppress) {
                if (_nativeTip == IntPtr.Zero || !IsWindow(_nativeTip)) {
                    _nativeTip = IntPtr.Zero; _nativeTipSuppressed = false;
                    uint ignoredPid; uint thread = GetWindowThreadProcessId(host, out ignoredPid);
                    EnumThreadWindows(thread, delegate(IntPtr candidate, IntPtr state) {
                        uint pid; GetWindowThreadProcessId(candidate, out pid);
                        IntPtr owner = GetWindow(candidate, GW_OWNER), parent = GetParent(candidate);
                        if ((int)pid == _parentPid && WindowClass(candidate) == "tooltips_class32" && (owner == host || parent == host)) { _nativeTip = candidate; return false; }
                        return true;
                    }, IntPtr.Zero);
                }
                if (_nativeTip != IntPtr.Zero) {
                    // TrafficMonitor also relays button-down/up to its tooltip.
                    // A click can reshow it after the initial hover suppression.
                    bool visible = IsWindowVisible(_nativeTip);
                    if (visible) SendTooltipMessage(_nativeTip, TTM_POP, IntPtr.Zero, IntPtr.Zero);
                    if (visible || !_nativeTipSuppressed)
                        _nativeTipSuppressed = SendTooltipMessage(_nativeTip, TTM_ACTIVATE, IntPtr.Zero, IntPtr.Zero);
                }
            } else if (_nativeTip != IntPtr.Zero) {
                if (_nativeTipSuppressed && IsWindow(_nativeTip)) SendTooltipMessage(_nativeTip, TTM_ACTIVATE, new IntPtr(1), IntPtr.Zero);
                if (_nativeTipSuppressed && relayHostMouseMove && host != IntPtr.Zero && IsValidTaskbar(host)) {
                    POINT cursor; GetCursorPos(out cursor);
                    if (ScreenToClient(host, ref cursor)) {
                        IntPtr packed = new IntPtr(unchecked((cursor.X & 0xffff) | (cursor.Y << 16)));
                        PostMessage(host, WM_MOUSEMOVE, IntPtr.Zero, packed);
                    }
                }
                _nativeTip = IntPtr.Zero;
                _nativeTipSuppressed = false;
            }
        }

        private static bool SendTooltipMessage(IntPtr tooltip, int message, IntPtr wParam, IntPtr lParam)
        {
            SetLastError(0);
            IntPtr ignored;
            SendMessageTimeout(tooltip, message, wParam, lParam, SMTO_ABORTIFHUNG, 100, out ignored);
            return Marshal.GetLastWin32Error() == 0;
        }

        private long _nextOptionsPreview;
        private void UpdateOptionsPreview()
        {
            if (_options == null || !_options.IsVisible || _transitionClock.ElapsedMilliseconds < _nextOptionsPreview) return;
            _nextOptionsPreview = _transitionClock.ElapsedMilliseconds + 1000;
            var hardware = HardwareSample.Fresh(_access,GetTickCount()) ? HardwareSample.Read(_access,0) : null;
            long reset; int remaining = Remaining(out reset);
            _options.ShowResetNotice(CurrentNews);
            _options.LiveReadings(hardware,remaining,reset,ActiveCount(),EstimatedReset(),_icons == null ? null : _icons.CurrentPixels);
        }

        private bool EstimatedReset()
        {
            object codexObj, primaryObj, estimate;
            IDictionary<string,object> codex, primary = null;
            if (_lastFrame != null && _lastFrame.TryGetValue("codex",out codexObj) &&
                (codex = codexObj as IDictionary<string,object>) != null && codex.TryGetValue("primary",out primaryObj))
                primary = primaryObj as IDictionary<string,object>;
            return primary != null && primary.TryGetValue("estimated_reset",out estimate) && Object.Equals(estimate,true);
        }

        private void ShowOptionsDialog()
        {
            if (_disposed) return;
            if (_options == null || !_options.IsLoaded) {
                _options = new PluginOptions(_preferences, ApplyPreferences);
                _options.TestQuotaAlert += _quotaAlerts.Test;
                _options.PreviewResetPill += delegate {
                    _previewReset=ResetNotice.Preview(DateTimeOffset.Now);
                    _nextPillLayout=0;
                };
                _options.Closed += delegate {
                    if (_previewReset!=null && _resetPill!=null) _resetPill.Dismiss(false);
                    _previewReset=null; _options=null;
                };
            }
            // The request comes from another process. Windows may deny foreground
            // activation, leaving this window behind the plugin manager.
            _options.WindowState = WindowState.Normal;
            _options.Topmost = true;
            try { _options.Show(); _options.Activate(); _nextOptionsPreview = 0; UpdateOptionsPreview(); }
            finally { _options.Topmost = false; }
        }

        private void ApplyPreferences(Preferences next)
        {
            if (next == null || _disposed) return;
            Preferences value = next.Clone(); value.Validate(); value.Save();
            bool restart = EngineSettingsChanged(_preferences, value);
            _preferences = value; SetShortcut(); _popover.ApplyPreferences(value); HideHover();
            ConfigureNativeGlass();
            if (!AnimationsEnabled && _transitioning) {
                double target = _motionTo; StopTransition(); _motion = target; ApplyPopupMotion();
                if (target == 0 && !_dot.Usage && _popup.IsVisible) { _popup.Hide(); _shown = false; ReleasePopupBackdrop(); }
            }
            ApplyConfig(); if (restart) { StopEngine(); _engineRetryMs = 1000; StartEngine(); }
        }

        private static bool EngineSettingsChanged(Preferences a, Preferences b)
        {
            if (a.RefreshCodexLimits != b.RefreshCodexLimits) return true;
            if (a.IntervalMs != b.IntervalMs || a.Providers.Length != b.Providers.Length) return true;
            for (int i = 0; i < a.Providers.Length; i++) if (!String.Equals(a.Providers[i], b.Providers[i], StringComparison.OrdinalIgnoreCase)) return true;
            foreach (string key in new[] { "codex", "claude", "copilot", "cursor", "opencode" }) { string x, y; a.Roots.TryGetValue(key, out x); b.Roots.TryGetValue(key, out y); if (!String.Equals(x ?? "", y ?? "", StringComparison.OrdinalIgnoreCase)) return true; }
            return false;
        }

        private void ApplyConfig()
        {
            bool news=_preferences.ShowResetNews && Array.IndexOf(_preferences.Providers,"codex")>=0;
            _resetFeed.SetEnabled(news);
            if (!news) _resetNews=null;
            if (!_preferences.RecoverSensorErrors) _recovery.Disable();
            HardwareSample.SetCompactTray(_access,_preferences.CompactTrayTip);
            WriteConfig();
            if (_shown) ShowPopup(true);
        }
        private void WriteConfig()
        {
            int count = ActiveCount();
            _access.Write(52, _preferences.LowQuotaPercent);
            _access.Write(96, Remaining()); _access.Write(100, count);
            _access.Write(104, _preferences.PluginAgentPadding); _access.Write(108, _preferences.PluginAgentGap);
            _access.Write(112, _preferences.PluginFontSizePt); _access.Write(116, AnimationsEnabled ? 1 : 0);
            if (_icons != null) _icons.Update(_preferences, count, AnimationsEnabled);
        }
        private bool AnimationsEnabled { get { return _preferences != null && _preferences.Animations && (!_preferences.FollowWindowsAnimations || SystemParameters.ClientAreaAnimation); } }
        private int Remaining()
        {
            long ignored;
            return Remaining(out ignored);
        }
        private int Remaining(out long resetAt)
        {
            resetAt = 0;
            if (_lastFrame == null) return -1;
            IDictionary<string, object> codex; object obj; if (!_lastFrame.TryGetValue("codex", out obj) || (codex = obj as IDictionary<string, object>) == null) return -1;
            object primaryObj; IDictionary<string, object> primary;
            if (!codex.TryGetValue("primary", out primaryObj) || (primary = primaryObj as IDictionary<string, object>) == null) return -1;
            object value; double used; if (!primary.TryGetValue("used_pct", out value) || !Double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out used)) return -1;
            if (Double.IsNaN(used) || used < 0 || used > 100) return -1;
            resetAt = Timestamp(primary, "reset_at");
            if (resetAt > 0 && resetAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return -1;
            object estimate;
            if (primary.TryGetValue("estimated_reset", out estimate) && Object.Equals(estimate, true)) resetAt = 0;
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
        private CodexLimits _limitsReader;
        private Dictionary<string, object> _localFrame;
        private Dictionary<string, object> _accountLimits;
        private bool _refreshPending;
        private long _lastCheck;

        private static long Timestamp(IDictionary<string, object> data, string key)
        {
            object value;
            long seconds;
            return data != null && data.TryGetValue(key, out value) && Int64.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out seconds) ? seconds : 0;
        }

        private void PresentFrame(Dictionary<string, object> frame)
        {
            object snapshot;
            var local = frame.TryGetValue("codex", out snapshot) ? snapshot as IDictionary<string, object> : null;
            if (local != null && _accountLimits != null) {
                if (Timestamp(local, "observed_at") >= Timestamp(_accountLimits, "observed_at")) {
                    _accountLimits = null;
                } else {
                    var merged = new Dictionary<string, object>(local);
                    foreach (var pair in _accountLimits) merged[pair.Key] = pair.Value;
                    RollOverAccountWindow(merged, "primary");
                    RollOverAccountWindow(merged, "secondary");
                    frame = new Dictionary<string, object>(frame);
                    frame["codex"] = merged;
                }
            }
            _lastFrame = frame;
            long resetAt;
            int remaining = Remaining(out resetAt);
            _quotaAlerts.Observe(_preferences, remaining, resetAt);
            _popover.Update(frame);
            WriteConfig();
            if (_shown && _popup.IsVisible) PositionPopup();
        }

        private static void RollOverAccountWindow(Dictionary<string, object> snapshot, string key)
        {
            object value;
            if (!snapshot.TryGetValue(key, out value)) return;
            var window = value as IDictionary<string, object>;
            long reset = Timestamp(window, "reset_at");
            if (reset <= 0 || reset > DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return;
            var estimate = new Dictionary<string, object>(window);
            estimate["used_pct"] = 0;
            estimate["reset_at"] = null;
            estimate["estimated_reset"] = true;
            snapshot[key] = estimate;
        }

        private void RefreshLimitsIfDue()
        {
            if (_limitsReader == null || _refreshPending || _localFrame == null) return;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            long elapsed = now - _lastCheck;
            if (elapsed >= 0 && elapsed < 60) return;
            var codex = _lastFrame == null ? null : _lastFrame["codex"] as IDictionary<string, object>;
            long observed = Timestamp(codex, "observed_at");
            if (observed > 0 && now - observed < 60 && Remaining() >= 0) return;
            if (elapsed >= 0 && elapsed < 300 && !_shown && Remaining() >= 0) return;
            _lastCheck = now;
            _refreshPending = true;
            var reader = _limitsReader;
            Task.Run(delegate {
                Dictionary<string, object> result = null;
                try { result = reader.Read(); }
                catch (Exception ex) { Trace.WriteLine("Codex limits unavailable: " + ex.GetType().Name); }
                _app.Dispatcher.BeginInvoke(new Action(delegate {
                    if (_disposed || reader != _limitsReader) return;
                    _refreshPending = false;
                    if (result == null || _localFrame == null) return;
                    // A log event written while the request was in flight takes precedence.
                    result["observed_at"] = now;
                    _accountLimits = result;
                    PresentFrame(_localFrame);
                }));
            });
        }

        private void StartEngine()
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bettermonitor-engine.exe");
            if (!File.Exists(path)) { RetryEngine(); return; }
            try {
                var start = new ProcessStartInfo(path, "--agents-stream") { WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false) };
                start.EnvironmentVariables["BETTERMONITOR_PROVIDERS"] = String.Join(",", _preferences.Providers);
                start.EnvironmentVariables["BETTERMONITOR_INTERVAL_MS"] = _preferences.IntervalMs.ToString(CultureInfo.InvariantCulture);
                SetRoot(start, "claude", "CLAUDE"); SetRoot(start, "copilot", "COPILOT"); SetRoot(start, "cursor", "CURSOR"); SetRoot(start, "opencode", "OPENCODE");
                string codexRoot; if (_preferences.Roots.TryGetValue("codex", out codexRoot) && !String.IsNullOrWhiteSpace(codexRoot)) { start.EnvironmentVariables["BETTERMONITOR_CODEX_ROOT"] = codexRoot; start.EnvironmentVariables["CODEX_HOME"] = codexRoot; }
                if (_preferences.RefreshCodexLimits && Array.IndexOf(_preferences.Providers, "codex") >= 0)
                    _limitsReader = new CodexLimits(codexRoot);
                var process = new Process { StartInfo = start };
                _engine = process;
                if (!process.Start()) { RetryEngine(); return; }
                process.BeginErrorReadLine();
                Task.Factory.StartNew(delegate { ReadFrames(process); }, TaskCreationOptions.LongRunning);
            } catch (Exception ex) {
                Trace.WriteLine("Agent engine could not start: " + ex.Message);
                RetryEngine();
            }
        }

        // Reconnect only the collector. Keep settings, hardware hover and Dot alive.
        private void RetryEngine()
        {
            if (_engine != null || _limitsReader != null) StopEngine();
            _nextEngineStart = _transitionClock.ElapsedMilliseconds + _engineRetryMs;
            _engineRetryMs = Math.Min(30000, _engineRetryMs * 2);
        }
        private void SetRoot(ProcessStartInfo start, string key, string suffix) { string root; if (_preferences.Roots.TryGetValue(key, out root) && !String.IsNullOrWhiteSpace(root)) start.EnvironmentVariables["BETTERMONITOR_" + suffix + "_ROOT"] = root; }
        private void ReadFrames(Process process)
        {
            try {
                var serializer = new JavaScriptSerializer();
                string line;
                while (!_disposed && (line = process.StandardOutput.ReadLine()) != null) {
                    Dictionary<string, object> frame;
                    try { frame = serializer.Deserialize<Dictionary<string, object>>(line); }
                    catch (ArgumentException) { continue; }
                    catch (InvalidOperationException) { continue; }
                    if (frame == null || !frame.ContainsKey("codex")) continue;
                    _app.Dispatcher.BeginInvoke(new Action(delegate {
                        if (_disposed || process != _engine) return;
                        _engineRetryMs = 1000;
                        _localFrame = frame;
                        PresentFrame(frame);
                        RefreshLimitsIfDue();
                    }));
                }
            }
            catch (Exception ex) { if (!_disposed) Trace.WriteLine("Agent stream ended: " + ex.Message); }
            if (!_disposed) _app.Dispatcher.BeginInvoke(new Action(delegate {
                if (_disposed || process != _engine) return;
                RetryEngine();
            }));
        }

        private uint ReadUInt32(int offset) { return unchecked((uint)_access.ReadInt32(offset)); }
        private void OnPopupInitialized(object sender, EventArgs e) { IntPtr hwnd = new WindowInteropHelper(_popup).Handle; int ex = GetWindowLong(hwnd, GWL_EXSTYLE); SetWindowLong(hwnd, GWL_EXSTYLE, (ex | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)); ConfigureNativeGlass(); }
        private void ConfigureNativeGlass()
        {
            IntPtr hwnd = new WindowInteropHelper(_popup).Handle;
            HwndSource source = hwnd == IntPtr.Zero ? null : HwndSource.FromHwnd(hwnd);
            if (source != null && source.CompositionTarget != null) source.CompositionTarget.BackgroundColor = Colors.Transparent;
            _glassEnabled = _preferences != null && _preferences.PluginGlass &&
                !SystemParameters.HighContrast && IsTransparencyEnabled();
            int transparency = _preferences == null ? 35 : _preferences.PluginTransparencyPercent;
            int blur = _preferences == null ? 24 : _preferences.PluginBlurRadius;
            _dot.GlassAllowed=_glassEnabled;
            _popover.SetFrost(_glassEnabled, transparency, blur);
            if (!_glassEnabled) ReleasePopupBackdrop();
        }

        private void CapturePopupBackdrop()
        {
            _popover.ClearFrostSnapshot();
            if (!_glassEnabled || _preferences == null || _preferences.PluginTransparencyPercent <= 0) return;
            System.Windows.Media.Imaging.BitmapSource snapshot = FrostSnapshot.Capture(
                _popupBounds.Left, _popupBounds.Top, _popupBounds.Width, _popupBounds.Height);
            _popover.SetFrostSnapshot(snapshot);
        }

        private void ReleasePopupBackdrop()
        { if (_popover != null) _popover.ClearFrostSnapshot(); }
        private static bool IsTransparencyEnabled()
        {
            try {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false)) {
                    object value = key == null ? null : key.GetValue("EnableTransparency");
                    return value == null || Convert.ToInt32(value, CultureInfo.InvariantCulture) != 0;
                }
            } catch { return false; }
        }
        private void OnProcessExit(object sender, EventArgs e) { Dispose(); }
        private void StopEngine()
        {
            if (_limitsReader != null) _limitsReader.Dispose();
            _limitsReader = null;
            _localFrame = null;
            _accountLimits = null;
            _refreshPending = false;
            _lastCheck = 0;
            Process p = _engine; _engine = null; _lastFrame = null;
            if (_app != null && !_disposed) try { _popover.Update(null); WriteConfig(); } catch { }
            try { if (p != null && !p.HasExited) { try { p.StandardInput.Close(); } catch { } if (!p.WaitForExit(800)) p.Kill(); } } catch { }
            if (p != null) p.Dispose();
        }
        public void Dispose()
        {
            if (_disposed) return; _disposed = true; AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
            if (_poll != null) _poll.Stop();
            if (_resetFeed != null) _resetFeed.Dispose();
            if (_resetPill != null) _resetPill.Close();
            PublishPanelState();
            StopTransition();
            if (_strip != null) _strip.Close(); if (_hardware != null) _hardware.Close();
            _dot.Dispose();
            if (_shortcutSet) UnregisterHotKey(_shortcut.Handle, 1);
            if (_shortcut != null) _shortcut.Dispose();
            _quotaAlerts.Dispose();
            SuppressNativeTooltip(IntPtr.Zero, false); StopEngine();
            try { ReleasePopupBackdrop(); if (_options != null) _options.Close(); if (_popup != null) _popup.Close(); } catch { }
            if (_access != null) _access.Dispose(); if (_mapping != null) _mapping.Dispose(); if (_parent != null) _parent.Dispose();
        }

        [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);
        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
        private struct PopupRect { public int Left, Top, Right, Bottom; public bool Contains(int x, int y) { return x >= Left && x < Right && y >= Top && y < Bottom; } }
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        private const int GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
        private const int GW_OWNER = 4, TTM_ACTIVATE = 0x401, TTM_POP = 0x41C, WM_MOUSEMOVE = 0x200;
        private const uint SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40, SWP_NOOWNERZORDER = 0x200, SMTO_ABORTIFHUNG = 0x2;
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT point);
        [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder name, int maxCount);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int maxCount);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, int command);
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SendMessageTimeout(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);
        [DllImport("user32.dll")] private static extern bool InvalidateRect(IntPtr window,IntPtr rect,bool erase);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern void SetLastError(int error);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref POINT point);
        [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hwnd, ref POINT point);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
        [DllImport("kernel32.dll")] private static extern uint GetTickCount();
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    }

    // Deterministic host-side gate: Update(true, t) becomes true only after
    // 200 ms; Update(false, t) immediately rearms it for the next pointer entry.
    internal sealed class DotHoverDwell
    {
        private const long DwellMilliseconds = 200;
        private bool _hovering, _qualified;
        private long _enteredAt;

        internal bool Update(bool hovering, long nowMilliseconds)
        {
            if (!hovering) {
                _hovering = false;
                _qualified = false;
                return false;
            }
            if (!_hovering) {
                _hovering = true;
                _enteredAt = nowMilliseconds;
            }
            if (!_qualified && nowMilliseconds - _enteredAt >= DwellMilliseconds)
                _qualified = true;
            return _qualified;
        }
    }
}
