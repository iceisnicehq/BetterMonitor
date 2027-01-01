// TrafficMonitor 1.86 reports hardware reader failures from its sensor thread.
// A modal message can outlive the main window and keep its instance mutex held.
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace BetterMonitor
{
    internal enum SensorAction { None, Dismiss, Restart }

    internal sealed class SensorRecoveryPolicy
    {
        private long _first = -1, _last, _healthySince = -1, _lastCheck;
        private int _lastSignalFrame;
        internal bool QuietPending { get; private set; }
        internal bool CoolingDown { get; private set; }

        internal SensorRecoveryPolicy(bool restarted) { CoolingDown = restarted; }

        internal void ResetIncident()
        {
            _first = -1;
            QuietPending = false;
        }

        internal SensorAction Observe(long now, bool error, bool hasMain, bool busy, bool healthy,
            bool quiet = false, int frame = 0)
        {
            // A new helper inherits this guard from the restarted host. A
            // permanently broken reader cannot restart the app repeatedly.
            if (CoolingDown) {
                if (now - _lastCheck > 5000) _healthySince = -1;
                _lastCheck = now;
                if (error || !healthy) _healthySince = -1;
                else if (_healthySince < 0) _healthySince = now;
                else if (now - _healthySince >= 300000) CoolingDown = false;
            }
            if (now - _last > 15000) ResetIncident();
            if (!hasMain || CoolingDown) {
                ResetIncident();
                return error ? SensorAction.Dismiss : SensorAction.None;
            }
            if (error) {
                _last = now;
                if (_first < 0) {
                    _first = now;
                    return SensorAction.Dismiss;
                }
                // A native notification is a pulse, unlike a blocking dialog.
                // Keep a repeat pending until we see a newer healthy sample,
                // or for up to 15 seconds from the last real failure.
                if (quiet) { QuietPending = true; _lastSignalFrame = frame; }
            } else {
                if (healthy && frame != _lastSignalFrame && QuietPending) ResetIncident();
                if (!QuietPending) return SensorAction.None;
            }
            if (busy || now - _first < 4000) return SensorAction.None;
            ResetIncident();
            return SensorAction.Restart;
        }

        internal static bool KnownError(string message)
        {
            return message == "Error getting hardware monitoring data!" ||
                   message == "Index was outside the bounds of the array.";
        }
    }

    internal sealed class SensorRecovery
    {
        private const string Guard = "BETTERMONITOR_SENSOR_RESTART";
        private const string HostClass = "TrafficMonitor_r7XZaS4p";
        private const string Caption = "TrafficMonitor";
        private const uint CloseMessage = 0x0010;
        private readonly SensorRecoveryPolicy _policy = new SensorRecoveryPolicy(
            Environment.GetEnvironmentVariable(Guard) == "1");
        private long _nextCheck, _armUntil, _closingAt;
        private IntPtr _main, _armed;
        private Process _closing;
        private FileStream _image;
        private bool _unsupported, _verified;
        private readonly string _signalName;
        private Semaphore _sensorErrors;

        internal SensorRecovery(string mappingName) { _signalName = mappingName + ".SensorError"; }

        private void StopListening()
        {
            if (_sensorErrors != null) { _sensorErrors.Dispose(); _sensorErrors = null; }
            _policy.ResetIncident();
        }

        internal void Disable()
        {
            if (!Closing) { StopListening(); _armed = IntPtr.Zero; }
        }

        internal bool Closing { get { return _closing != null; } }
        internal bool Due(long now) { return !_unsupported && now >= _nextCheck; }

        // Called by the existing companion timer. No new resident service or
        // global input hook. Inspect only a matching dialog in our own host.
        internal bool Poll(Process parent, long now, bool enabled, bool busy, Func<int> healthyFrame)
        {
            if (_unsupported) return false;
            if (!enabled && !Closing) {
                Disable();
                _nextCheck = now + 750;
                return false;
            }
            if (now < _nextCheck) return Closing;
            _nextCheck = now + (Closing ? 200 : 750);
            try {
                int id = parent.Id;
                if (Closing) {
                    if (now - _closingAt > 12000) {
                        Release();
                        _unsupported = true;
                        return false;
                    }
                    CloseError(id, FindError(id));
                    return true;
                }
                if (!_verified) {
                    if (HostPath(parent) == null) { _unsupported = true; return false; }
                    _verified = true;
                }
                // The native worker ends known messages before Windows can
                // activate them. Retain the visible-dialog fallback for a
                // first sample, an older DLL, or a failed local filter.
                if (_sensorErrors == null) _sensorErrors = new Semaphore(0,2,_signalName);
                bool reported = _sensorErrors.WaitOne(0);
                int frame = (_policy.CoolingDown || _policy.QuietPending || reported) && healthyFrame != null
                    ? healthyFrame() : 0;
                IntPtr dialog = FindError(id);
                bool error = reported || dialog != IntPtr.Zero;
                if (error || _policy.QuietPending || _armed != IntPtr.Zero) _main = FindOwned(id,HostClass);
                if (_main == IntPtr.Zero) _armed = IntPtr.Zero;
                // Modal dialogs can disable their owner. Allow Windows to
                // finish dismissing the sensor error before requesting Exit.
                if (_armed != IntPtr.Zero) {
                    if (busy || now > _armUntil || _armed != _main) {
                        _armed = IntPtr.Zero;
                        return false;
                    }
                    if (dialog != IntPtr.Zero && !CloseError(id,dialog)) return false;
                    if (!IsWindowEnabled(_main)) {
                        _nextCheck = now + 100;
                        return false;
                    }
                    _armed = IntPtr.Zero;
                    if (HasOtherDialog(id,dialog) || parent.HasExited) return false;
                    return BeginClose(parent,now);
                }
                var action = _policy.Observe(now,error,_main != IntPtr.Zero,busy,frame != 0,reported,frame);
                if (action == SensorAction.None || (dialog != IntPtr.Zero && !CloseError(id,dialog))) return false;
                if (action == SensorAction.Restart) {
                    _armed = _main;
                    _armUntil = now + 2000;
                    _nextCheck = now + 75;
                }
            } catch (Exception ex) {
                // A failed probe must never take down the monitoring UI.
                Trace.WriteLine("Sensor recovery unavailable: " + ex.GetType().Name);
                Release();
                _unsupported = true;
            }
            return false;
        }

        private static string HostPath(Process parent)
        {
            var helper = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            if (!helper.Name.Equals("BetterMonitor",StringComparison.OrdinalIgnoreCase) ||
                helper.Parent == null || !helper.Parent.Name.Equals("plugins",StringComparison.OrdinalIgnoreCase) ||
                helper.Parent.Parent == null) return null;
            var root = helper.Parent.Parent;
            string image = Path.Combine(root.FullName,"TrafficMonitor.exe");
            if (!String.Equals(image,parent.MainModule.FileName,StringComparison.OrdinalIgnoreCase)) return null;
            foreach (string path in new[]{image,root.FullName,helper.Parent.FullName,helper.FullName})
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
            return image;
        }

        private bool BeginClose(Process parent, long now)
        {
            string path = HostPath(parent);
            if (path == null) return false;
            // Keep the exact executable open so it cannot be replaced between
            // shutdown and restart. Never pass through a command line or URL.
            _image = File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            _closing = Process.GetProcessById(parent.Id);
            if (_closing.HasExited || parent.HasExited || !Owned(_main,parent.Id) ||
                ClassName(_main) != HostClass || !IsWindowEnabled(_main) ||
                !PostMessage(_main,CloseMessage,IntPtr.Zero,IntPtr.Zero)) {
                Release();
                return false;
            }
            _closingAt = now;
            return true;
        }

        // Called after the old companion has released its engine and shortcut.
        // On normal exit, a manual close or an unrecognized dialog this is a no-op.
        internal void Finish()
        {
            if (!Closing) { StopListening(); return; }
            try {
                var timer = Stopwatch.StartNew();
                while (!_closing.WaitForExit(150)) {
                    if (timer.ElapsedMilliseconds > 10000) return;
                    CloseError(_closing.Id, FindError(_closing.Id));
                }
                string path = _image.Name;
                if (AnotherHostExists(_closing.Id)) return;
                var start = new ProcessStartInfo(path) {
                    WorkingDirectory=Path.GetDirectoryName(path), UseShellExecute=false, CreateNoWindow=true,
                    WindowStyle=ProcessWindowStyle.Hidden
                };
                start.EnvironmentVariables[Guard] = "1";
                using (Process.Start(start)) { }
            } catch (Exception ex) {
                Trace.WriteLine("TrafficMonitor restart failed: " + ex.GetType().Name);
            } finally { Release(); }
        }

        private static bool AnotherHostExists(int previousId)
        {
            using (var self=Process.GetCurrentProcess()) {
                var hosts=Process.GetProcessesByName("TrafficMonitor");
                try {
                    foreach (var host in hosts)
                        if (host.Id != previousId && host.SessionId == self.SessionId) return true;
                } finally {
                    foreach (var host in hosts) host.Dispose();
                }
            }
            return false;
        }

        private void Release()
        {
            StopListening();
            if (_image != null) _image.Dispose();
            if (_closing != null) _closing.Dispose();
            _image = null;
            _closing = null;
        }

        private static bool Owned(IntPtr w,int id)
        {
            uint owner;
            return w != IntPtr.Zero && GetWindowThreadProcessId(w,out owner) != 0 && owner == id;
        }

        private static string ClassName(IntPtr w)
        {
            var text = new StringBuilder(80);
            GetClassName(w,text,text.Capacity);
            return text.ToString();
        }

        private static IntPtr FindOwned(int id,string cls)
        {
            IntPtr w=IntPtr.Zero;
            for (int i=0; i<32; ++i) {
                w=FindWindowEx(IntPtr.Zero,w,cls,Caption);
                if (w == IntPtr.Zero || Owned(w,id)) return w;
            }
            return IntPtr.Zero;
        }

        private static bool HasOtherDialog(int id,IntPtr closingError)
        {
            bool found=false;
            EnumWindows(delegate(IntPtr w,IntPtr arg) {
                if (w != closingError && Owned(w,id) && IsWindowVisible(w) && ClassName(w) == "#32770") found=true;
                return !found;
            },IntPtr.Zero);
            return found;
        }

        internal static IntPtr FindError(int id)
        {
            IntPtr w=FindOwned(id,"#32770");
            if (w == IntPtr.Zero || !IsWindowVisible(w) || !IsWindowEnabled(w)) return IntPtr.Zero;
            bool match=false, ok=false;
            int buttons=0;
            EnumChildWindows(w,delegate(IntPtr child,IntPtr arg) {
                string cls=ClassName(child);
                if ((cls != "Static" && cls != "Button") || !IsWindowVisible(child)) {
                    buttons = -1;
                    return false;
                }
                var text=new StringBuilder(160);
                IntPtr copied;
                if (SendMessageTimeout(child,0x000D,(IntPtr)text.Capacity,text,2,100,out copied) == IntPtr.Zero) {
                    buttons = -1;
                    return false;
                }
                if (cls == "Button") {
                    ++buttons;
                    int control=GetDlgCtrlID(child);
                    ok = (control==1 || control==2) && IsWindowEnabled(child) &&
                        text.ToString().Trim().Equals("OK",StringComparison.OrdinalIgnoreCase);
                } else if (text.Length != 0) {
                    if (match || !SensorRecoveryPolicy.KnownError(text.ToString().Trim())) {
                        buttons = -1;
                        return false;
                    }
                    match = true;
                }
                return true;
            },IntPtr.Zero);
            return match && ok && buttons==1 ? w : IntPtr.Zero;
        }

        private static bool CloseError(int id,IntPtr w)
        {
            return w != IntPtr.Zero && FindError(id)==w && Owned(w,id) &&
                PostMessage(w,CloseMessage,IntPtr.Zero,IntPtr.Zero);
        }

        private delegate bool EnumProc(IntPtr w,IntPtr data);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback,IntPtr data);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr w,EnumProc callback,IntPtr data);
        [DllImport("user32.dll")] private static extern int GetDlgCtrlID(IntPtr child);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr w);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr w);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr w,out uint id);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string cls,string title);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr w,StringBuilder text,int count);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr w,uint message,IntPtr param,StringBuilder text,uint flags,uint timeout,out IntPtr count);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool PostMessage(IntPtr w,uint message,IntPtr wp,IntPtr lp);
    }
}
