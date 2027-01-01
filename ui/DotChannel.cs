// Narrow, one-way mappings keep browser state out of the elevated monitor.
// No browser cookies, message text, URLs, file paths or commands come back.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace BetterMonitor
{
    internal static class DotProtocol
    {
        internal const int Header = 0x444F5401;
        internal const int CenterOffset = 64 + 64 * 64 * 4;
        internal const int StatsOffset = CenterOffset + 4;
        internal const int ItemOffset = StatsOffset + 24;
        internal const int AlwaysReadyOffset = ItemOffset + TaskbarTargets.Count * 16;
        internal const int TaskbarHoverOffset = AlwaysReadyOffset + 4;
        internal const int IdleSaverOffset = TaskbarHoverOffset + 4;
        internal const int EdgeBrightnessOffset = IdleSaverOffset + 4;
        internal const int RequestBytes = EdgeBrightnessOffset + 4;
        internal static string ProfilePath {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                      "BetterMonitor", "DotWebView"); }
        }
        internal const int WarmOnHover = 1, PauseAutomaticLoads = 2;
        internal const int AccessPending = 64, ConversationReady = 128, IdleForRestart = 256;
        internal const int PanelProcessOffset = 36;
        internal const int ReplyBytes = 64;
        internal static string Name(string token) { return @"Local\BetterMonitor.Dot." + token; }
        internal static bool Elevated()
        {
            using (var user = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator);
        }

        internal static Rectangle ReadBounds(MemoryMappedViewAccessor view)
        {
            int left = view.ReadInt32(12), top = view.ReadInt32(16);
            int w = view.ReadInt32(20), h = view.ReadInt32(24);
            if (left < -200000 || left > 200000 || top < -200000 || top > 200000 ||
                w <= 0 || w > 8192 || h <= 0 || h > 8192) return Rectangle.Empty;
            return new Rectangle(left, top, w, h);
        }
        internal static void WriteBounds(MemoryMappedViewAccessor view, Rectangle bounds)
        {
            view.Write(12, bounds.Left); view.Write(16, bounds.Top);
            view.Write(20, bounds.Width); view.Write(24, bounds.Height);
        }
    }

    internal sealed class DotChannel : IDisposable
    {
        private string _token;
        private MemoryMappedFile _commands, _status;
        private MemoryMappedViewAccessor _out, _in;
        private readonly byte[] _image = new byte[16384];
        private int _imageId, _request, _publishedRequest, _lastReply, _sequence;
        private bool _needsFrame, _prepared, _taskbarHover, _canWarm, _pausePreload;
        private readonly Stopwatch _age = new Stopwatch();
        internal bool Open { get; private set; }
        internal bool Usage { get; private set; }
        internal bool Calling { get; private set; }
        internal Rectangle Bounds { get; private set; }
        internal bool GlassAllowed=true;
        internal bool SafeToRestart {
            get {
                return _out == null || (_in != null && !Open && !Calling && _age.ElapsedMilliseconds < 1200 &&
                    _publishedRequest == _request && _in.ReadInt32(28) == _request &&
                    (_in.ReadInt32(8) & (DotProtocol.IdleForRestart | 1 | 4)) == DotProtocol.IdleForRestart);
            }
        }
        internal event Action LaunchFailed;

        // Start on the qualifying tick. A failed launch waits for a new
        // physical hover. Keep an overlapping click warm until acknowledged.
        internal void SetTaskbarHover(bool hovering, Preferences prefs)
        {
            if (hovering == _taskbarHover) return;
            if (!hovering && _canWarm && _out != null && _request != 0 &&
                (_in == null || _in.ReadInt32(28) != _request)) return;
            _taskbarHover = hovering;
            // Do not create a browser profile for someone who only checks usage.
            _canWarm = hovering && !_pausePreload && prefs.DotWarmOnHover && !prefs.DotAlwaysReady &&
                Directory.Exists(DotProtocol.ProfilePath);
            if (_out != null) _out.Write(DotProtocol.TaskbarHoverOffset, _canWarm ? 1 : 0);
            else if (_canWarm) Prepare(prefs);
        }

        private void Prepare(Preferences prefs)
        {
            try {
                CreateChannel();
                Publish(prefs, null);
                StartPanel();
            } catch (Exception ex) { Fail(ex); }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadLibraryEx(string path, IntPtr reserved, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
        private static extern IntPtr GetProcAddress(IntPtr module, string symbol);
        [DllImport("kernel32.dll")]
        private static extern bool FreeLibrary(IntPtr module);
        [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Unicode)]
        private delegate int Launch(string token);

        private void StartPanel()
        {
            string exe = Assembly.GetExecutingAssembly().Location;
            if (!DotProtocol.Elevated()) {
                using (Process.Start(new ProcessStartInfo(exe, "--dot-panel " + _token) {
                    UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)
                })) { }
                return;
            }
            // Ask the normal user's Explorer to start the panel. Never host
            // web content with the administrator privileges used for sensors.
            var folder = new FileInfo(exe).Directory;
            string plugins = folder.Name.Equals("BetterMonitor", StringComparison.OrdinalIgnoreCase) && folder.Parent != null
                ? folder.Parent.FullName : Path.Combine(folder.FullName, "plugins");
            IntPtr library = LoadLibraryEx(Path.Combine(plugins, "BetterMonitorAgents.dll"), IntPtr.Zero, 0x800);
            if (library == IntPtr.Zero) throw new InvalidOperationException("Missing BetterMonitor plugin.");
            try {
                var address = GetProcAddress(library, "BMOpenDot");
                if (address == IntPtr.Zero) throw new InvalidOperationException("Update the plugin DLL.");
                var open = (Launch)Marshal.GetDelegateForFunctionPointer(address, typeof(Launch));
                Marshal.ThrowExceptionForHR(open(_token));
            } finally { FreeLibrary(library); }
        }

        private void CreateChannel()
        {
            _token = Guid.NewGuid().ToString("N");
            _commands = MemoryMappedFile.CreateNew(DotProtocol.Name(_token), DotProtocol.RequestBytes);
            _out = _commands.CreateViewAccessor();
            _out.Write(0, DotProtocol.Header);
            _out.Write(DotProtocol.TaskbarHoverOffset, _canWarm ? 1 : 0);
            _age.Restart();
        }

        internal void Toggle(Rectangle anchor, int center, int dpi, Preferences preferences, MemoryMappedViewAccessor source)
        {
            try {
                bool start = _out == null;
                if (start) CreateChannel();
                DotProtocol.WriteBounds(_out, anchor);
                _out.Write(28, dpi);
                _out.Write(DotProtocol.CenterOffset,center);
                _needsFrame = true;
                Publish(preferences, source);
                ++_request;
                if (start) StartPanel();
                PublishToggle();
            } catch (Exception ex) { Fail(ex); }
        }

        [DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(int processId);

        // Explorer launches a normal-user panel for an elevated host. Wait for
        // that specific process to register before it can observe the click.
        // Hover preloads never request activation. A denied grant must still
        // allow a panel to open without reclaiming focus on subsequent ticks.
        private void PublishToggle()
        {
            if (_publishedRequest == _request || _in == null) return;
            int pid = _in.ReadInt32(DotProtocol.PanelProcessOffset);
            if (pid == 0 && _in.ReadInt32(4) == 0) return;
            if (pid > 0 && (_in.ReadInt32(8) & 1) == 0) AllowSetForegroundWindow(pid);
            Thread.MemoryBarrier();
            _out.Write(8, _request);
            _publishedRequest = _request;
        }

        internal void SetStatisticsBounds(Rectangle bounds) { SendArea(DotProtocol.StatsOffset,bounds); }
        internal void SetTaskbarArea(int kind, Rectangle bounds) { SendArea(DotProtocol.ItemOffset + kind*16,bounds); }
        private void SendArea(int at, Rectangle bounds)
        {
            if (_out == null) return;
            _out.Write(at,bounds.Left); _out.Write(at+4,bounds.Top);
            _out.Write(at+8,bounds.Width); _out.Write(at+12,bounds.Height);
        }

        private void Publish(Preferences prefs, MemoryMappedViewAccessor source)
        {
            _out.Write(4, ++_sequence);
            _out.Write(32, prefs.Animations && (!prefs.FollowWindowsAnimations || SystemParameters.ClientAreaAnimation) ? 1 : 0);
            _out.Write(36, GlassAllowed && prefs.PluginGlass && !SystemParameters.HighContrast ? prefs.DotTransparencyPercent : 0);
            _out.Write(40, prefs.DotBlurRadius);
            _out.Write(44, prefs.DotUseAvatar ? 1 : 0);
            _out.Write(48, prefs.DotExpanded ? 1 : 0);
            _out.Write(60, prefs.DotReplyPreview ? 1 : 0);
            _out.Write(DotProtocol.StatsOffset+16,_pausePreload ? DotProtocol.PauseAutomaticLoads :
                prefs.DotWarmOnHover ? DotProtocol.WarmOnHover : 0);
            _out.Write(DotProtocol.StatsOffset+20,prefs.DotKeepReadySeconds);
            _out.Write(DotProtocol.AlwaysReadyOffset,prefs.DotAlwaysReady ? 1 : 0);
            _out.Write(DotProtocol.IdleSaverOffset,prefs.DotIdleSaver ? 1 : 0);
            _out.Write(DotProtocol.EdgeBrightnessOffset,prefs.GlassEdgeBrightness);
            if (!_needsFrame || source == null || source.Capacity < IconPublisher.MapSize) return;
            int id = source.ReadInt32(124);
            if ((id & 1) != 0 || id == _imageId) return;
            _out.Write(52, id | 1);
            Thread.MemoryBarrier();
            int custom = source.ReadInt32(148);
            if (custom != 0) {
                source.ReadArray(152, _image, 0, _image.Length);
                _out.WriteArray(64, _image, 0, _image.Length);
            }
            _out.Write(56, custom);
            Thread.MemoryBarrier();
            _out.Write(52, id); _imageId = id;
        }

        internal void Poll(Preferences prefs, MemoryMappedViewAccessor source)
        {
            if (!prefs.DotAlwaysReady) _prepared = false;
            if (prefs.DotAlwaysReady && !_prepared) {
                _prepared = true;
                if (_out == null) { Prepare(prefs); return; }
            }
            if (_out == null) return;
            try {
                if (_in == null) {
                    if (_age.ElapsedMilliseconds > 12000) { Fail(null); return; }
                    if (_publishedRequest != _request || (_sequence & 1) == 0) {
                        try {
                            _status = MemoryMappedFile.OpenExisting(DotProtocol.Name(_token) + ".status", MemoryMappedFileRights.Read);
                            _in = _status.CreateViewAccessor(0, DotProtocol.ReplyBytes, MemoryMappedFileAccess.Read);
                        } catch (FileNotFoundException) { }
                    }
                }
                if (_in != null) {
                    int heartbeat = _in.ReadInt32(4);
                    if (heartbeat == -1) { Dispose(); return; }
                    if (heartbeat != _lastReply) { _lastReply = heartbeat; _age.Restart(); }
                    else if (_age.ElapsedMilliseconds > 15000) { Fail(null); return; }
                    PublishToggle();
                int state = _in.ReadInt32(8);
                // Remember only whether another hover can preload. A verified
                // conversation clears this even across panel lifetimes.
                if ((state & DotProtocol.AccessPending) != 0) _pausePreload = true;
                else if ((state & DotProtocol.ConversationReady) != 0) _pausePreload = false;
                    // Only retire in response to the last acknowledged toggle.
                    // A click racing the idle timeout must open a new panel.
                    if ((state & 8) != 0 && _in.ReadInt32(28) == _request &&
                        (_in.ReadInt32(32) != 0) == _canWarm) { Dispose(); return; }
                    _needsFrame = (state & 16) != 0;
                    Open = (state & 1) != 0;
                    Usage = Open && (state & 2) != 0;
                    Calling = (state & 4) != 0;
                    Bounds = Open || (state & 32) != 0 ? DotProtocol.ReadBounds(_in) : Rectangle.Empty;
                }
                Publish(prefs, source);
            } catch (Exception ex) { Fail(ex); }
        }

        private void Fail(Exception ex)
        {
            Trace.WriteLine("Dot panel unavailable. " + (ex == null ? "Startup timeout." : ex.Message));
            bool requested = _request != 0;
            Dispose();
            if (requested && LaunchFailed != null) LaunchFailed();
        }

        public void Dispose()
        {
            if (_out != null) { _out.Write(0, 0); _out.Dispose(); _out = null; }
            if (_in != null) { _in.Dispose(); _in = null; }
            if (_commands != null) { _commands.Dispose(); _commands = null; }
            if (_status != null) { _status.Dispose(); _status = null; }
            _lastReply = _imageId = _request = _publishedRequest = _sequence = 0;
            Open = Usage = Calling = false; Bounds = Rectangle.Empty;
        }
    }

    internal sealed class DotClient : IDisposable
    {
        private readonly MemoryMappedFile _commands, _status;
        private readonly MemoryMappedViewAccessor _in, _out;
        private readonly DispatcherTimer _poll;
        private readonly DotPanel _panel;
        private int _last, _stale, _beat, _handled, _iconId;
        private bool _disposed;
        private readonly byte[] _pixels = new byte[16384];

        internal static void Run(string token)
        {
            Guid parsed;
            if (!Guid.TryParseExact(token, "N", out parsed) || DotProtocol.Elevated()) return;
            try {
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                using (var client = new DotClient(token)) { app.Run(); }
            } catch (Exception ex) { Trace.WriteLine("Dot panel stopped. " + ex.Message); }
        }

        private DotClient(string token)
        {
            string name = DotProtocol.Name(token);
            _commands = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read);
            _in = _commands.CreateViewAccessor(0, DotProtocol.RequestBytes, MemoryMappedFileAccess.Read);
            if (_in.ReadInt32(0) != DotProtocol.Header) throw new InvalidDataException();
            _status = MemoryMappedFile.CreateNew(name + ".status", DotProtocol.ReplyBytes);
            _out = _status.CreateViewAccessor();
            using (var process = Process.GetCurrentProcess())
                _out.Write(DotProtocol.PanelProcessOffset, process.Id);
            _panel = new DotPanel();
            _poll = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
            _poll.Tick += Tick;
            _poll.Start();
            Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate { Tick(null, EventArgs.Empty); }));
        }

        private void Tick(object sender, EventArgs e)
        {
            if (_disposed) return;
            int heartbeat = _in.ReadInt32(4);
            _stale = heartbeat == _last ? _stale + 1 : 0; _last = heartbeat;
            if (_in.ReadInt32(0) != DotProtocol.Header || _stale > 600) {
                Dispose(); Application.Current.Shutdown(); return;
            }
            _panel.Configure(_in.ReadInt32(32) != 0, _in.ReadInt32(36), _in.ReadInt32(40), _in.ReadInt32(44) != 0);
            _panel.PreviewReplies = _in.ReadInt32(60) != 0;
            int stats = DotProtocol.StatsOffset;
            _panel.StatisticsArea = new Rectangle(_in.ReadInt32(stats),_in.ReadInt32(stats+4),_in.ReadInt32(stats+8),_in.ReadInt32(stats+12));
            for (int kind = 0; kind < TaskbarTargets.Count; ++kind) {
                int at = DotProtocol.ItemOffset + kind*16;
                _panel.TaskbarAreas[kind] = new Rectangle(_in.ReadInt32(at),_in.ReadInt32(at+4),_in.ReadInt32(at+8),_in.ReadInt32(at+12));
            }
            int preload = _in.ReadInt32(stats+16);
            _panel.WarmOnHover = preload == DotProtocol.WarmOnHover;
            _panel.PreloadBlockedByHost = preload == DotProtocol.PauseAutomaticLoads;
            _panel.KeepReadySeconds = Math.Max(5,Math.Min(300,_in.ReadInt32(stats+20)));
            _panel.ReduceIdleMemory = _in.ReadInt32(DotProtocol.IdleSaverOffset) != 0;
            _panel.EdgeBrightness = _in.ReadInt32(DotProtocol.EdgeBrightnessOffset);
            bool hover = _in.ReadInt32(DotProtocol.TaskbarHoverOffset) != 0;
            _panel.SetTaskbarHover(hover && _panel.WarmOnHover);
            int request = _in.ReadInt32(8);
            _panel.ApplyRetention(_in.ReadInt32(DotProtocol.AlwaysReadyOffset) != 0, request == _handled);
            int image = _in.ReadInt32(52);
            if (image != _iconId && (image & 1) == 0 && (_panel.NeedsFrame || request != _handled)) {
                bool custom = _in.ReadInt32(56) != 0;
                if (custom) _in.ReadArray(64, _pixels, 0, _pixels.Length);
                Thread.MemoryBarrier();
                if (image == _in.ReadInt32(52)) {
                    _iconId = image;
                    _panel.SetLocalPixels(custom ? _pixels : null);
                }
            }
            if (request != _handled) {
                _handled = request;
                _panel.PetX = _in.ReadInt32(DotProtocol.CenterOffset);
                _panel.Toggle(DotProtocol.ReadBounds(_in), _in.ReadInt32(28), _in.ReadInt32(48) != 0);
            }
            DotProtocol.WriteBounds(_out, _panel.Open ? _panel.Bounds : _panel.FloatingBounds);
            _out.Write(8, (_panel.Open ? 1 : 0) | (_panel.ShowUsage ? 2 : 0) | (_panel.Calling ? 4 : 0) |
                          (_panel.CanRetire ? 8 : 0) | (_panel.NeedsFrame ? 16 : 0) | (_panel.FloatingBounds.IsEmpty ? 0 : 32) |
                (_panel.PausePreload ? DotProtocol.AccessPending : 0) |
                (_panel.ConversationReady ? DotProtocol.ConversationReady : 0) |
                (_panel.IdleForRestart ? DotProtocol.IdleForRestart : 0));
            _out.Write(28, _handled);
            _out.Write(32, hover ? 1 : 0);
            _out.Write(4, ++_beat);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true; _poll.Stop(); _out.Write(4, -1);
            _panel.Dispose();
            _out.Dispose(); _in.Dispose(); _status.Dispose(); _commands.Dispose();
        }
    }
}
