using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32.SafeHandles;

namespace BetterMonitor
{
    internal sealed partial class DotPanel
    {
        private bool _alwaysReady, _bootstrap, _preloadPending;
        private int _idleRevision;
        private long _firstReadyAt;

        private bool _taskbarHover, _unopenedHover;
        private bool CacheExpired {
            get {
                return !_alwaysReady && !_taskbarHover &&
                    _lifetime.ElapsedMilliseconds - (Open ? _lastUse : _hiddenAt) >= KeepReadySeconds*1000L;
            }
        }

        internal void SetTaskbarHover(bool hovering)
        {
            if (_taskbarHover == hovering) return;
            _taskbarHover = hovering;
            if (Open || _alwaysReady || _disposed) return;
            _hiddenAt = _lifetime.ElapsedMilliseconds;
            bool prepare = hovering && !_error && NoPendingWork && _entry.Text.Length == 0 && _reply == null;
            _preloadPending = prepare && !_loaded;
            if (prepare && _sleeping && _ready && _web != null) {
                ResumeSurface();
                Inspect();
            }
        }

        // A hover may overlap a click. A pending toggle always gets the first
        // chance to decide whether it needs the compact or the full surface.
        internal void ApplyRetention(bool alwaysReady, bool canPrepare)
        {
            if (_disposed) return;
            if (_alwaysReady != alwaysReady) {
                _alwaysReady = alwaysReady;
                _preloadPending = alwaysReady || (_taskbarHover && !Open);
                if (!alwaysReady && _bootstrap) ReleaseSurface();
            }
            // An untouched hover must also expire on a slow connection or a
            // restored site draft. No click has handed this page to the user.
            if (_unopenedHover && !Open && CacheExpired && canPrepare &&
                NoPendingWork && _entry.Text.Length == 0 && _reply == null) {
                ReleaseSurface();
                return;
            }
            if (_accessPage && (!Open || !_expanded) && CacheExpired && canPrepare && NoPendingWork) {
                // A native draft survives even when its verification page expires.
                ReleaseSurface();
                return;
            }
            if (ChangeController && !_sleeping && _lowTarget) RecordDotActivity();
            if (canPrepare && (CacheExpired || ChangeController) && CanSleep) {
                if (_memoryTargets && _sleeping && !_retirable) {
                    // Low leaves scripts running. Recheck once at expiry, since
                    // a web draft or attachment can arrive after the initial park.
                    _sleeping = false;
                    ++_idleRevision;
                    _inspectTimer.Start();
                    Inspect();
                    return;
                }
                if (ChangeController && _retirable && _entry.Text.Length == 0 && _reply == null) {
                    // Replace only an idle controller. A live call or draft must
                    // never be reloaded just because a preference has changed.
                    ReleaseSurface();
                    _preloadPending = _alwaysReady || _taskbarHover;
                }
            }
            if (_loaded || _error) _preloadPending = false;
            if (_preloadPending && !PausePreload && !PreloadBlockedByHost && canPrepare && NoPendingWork && _entry.Text.Length == 0) {
                if (!Open && !IsVisible) {
                    _preloadPending = false;
                    _unopenedHover = !_alwaysReady;
                    PreloadConversation();
                } else if (Open && !_expanded) {
                    _preloadPending = false;
                    _preloading = true;
                    EnsureSurface();
                }
            }

            if (canPrepare && CacheExpired && Open && !_expanded && _retirable && NoPendingWork &&
                _entry.Text.Length == 0)
                ReleaseSurface();
        }

        private bool NoInteractiveWork {
            get {
                return !Calling && !_starting && !_inAction && !_permissionPending && !Dictating &&
                    !_waiting && _intent == null;
            }
        }

        private bool NoPendingWork { get { return NoInteractiveWork && !_following; } }

        // A retained Always ready page is safe only when actually suspended.
        // A live page can still acquire a web draft after its last idle report.
        internal bool IdleForRestart {
            get {
                return !Open && !IsVisible && !_disposed && NoPendingWork && !_taskbarHover &&
                    _entry.Text.Length == 0 && _reply == null && (!_loaded ||
                    (_ready && !_showSite && !_navigating && !_memoryTargets && _sleeping && _retirable));
            }
        }

        // A click is likely while the pointer is over the pet. Give the
        // ready page four seconds before reducing its working set, even if
        // the cursor stays parked on the taskbar for hours.
        private bool WarmingForClick {
            get {
                return _taskbarHover && !Open && !_alwaysReady &&
                    _lifetime.ElapsedMilliseconds - Math.Max(_hiddenAt, _firstReadyAt) < 4000;
            }
        }

        private bool CanSleep {
            get {
                return !_disposed && _loaded && _ready && !_error && !_navigating && !_showSite &&
                    NoPendingWork && !WarmingForClick && ((!Open && !IsVisible) || (Open && !_expanded && _entry.Text.Length == 0));
            }
        }

        private async void PreloadConversation()
        {
            // The WPF composition control needs a loaded visual tree to initialize.
            // Keep the host invisible and non-activating until the controller exists.
            _bootstrap = _preloading = true;
            ShowActivated = false; Topmost = false; Opacity = 0;
            Left = -30000; Top = -30000; Width = PreferredWidth; Height = LargeHeight;
            Show();
            EnsureSurface();
            var view = _web;
            await Task.Delay(15000);
            if (!_disposed && _bootstrap && view == _web && !Open) ReleaseSurface();
        }

        private void FinishBootstrap()
        {
            if (!_bootstrap) return;
            _bootstrap = false;
            Hide();
            Opacity = 1; Topmost = true; ShowActivated = true;
        }

        private async Task SuspendIdle()
        {
            var view = _web;
            var core = view == null ? null : view.CoreWebView2;
            if (core == null || core.IsDocumentPlayingAudio || _sleeping || !CanSleep) return;
            int ticket = ++_idleRevision;
            // Opacity alone leaves a compact conversation visible to the browser.
            // Keep it hidden when the native composer is reopened by itself.
            view.Visibility = Visibility.Hidden;
            bool parked = false;
            try {
                if (_memoryTargets) parked = SetLowTarget(true);
                else parked = await core.TrySuspendAsync() && !_disposed && view == _web && core.IsSuspended;
            } catch (Exception ex) { System.Diagnostics.Trace.WriteLine("Dot suspend unavailable. " + ex.GetType().Name); }
            if (_disposed || view != _web) return;
            if (ticket != _idleRevision || !CanSleep) {
                ResumeSurface();
                return;
            }
            // Only a suspended document stays unchanged indefinitely. A
            // controller in Low mode needs a fresh idle observation at expiry.
            _retirable = !_memoryTargets || CacheExpired || ChangeController;
            // A native draft stays in WPF. Once the site itself is known idle,
            // keep the draft without holding an unnecessary browser process.
            if (!Open && _entry.Text.Length != 0) { ReleaseSurface(); return; }
            if (!parked) {
                _inspectTimer.Interval = TimeSpan.FromSeconds(2);
                return;
            }
            _sleeping = true;
            _inspectTimer.Stop();
            ReclaimAfterPause(ticket);
        }

        private async void ReclaimAfterPause(int ticket)
        {
            // A quick reopen should never have to fault recently used pages back in.
            await Task.Delay(1600);
            if (ticket != _idleRevision || !_sleeping || !CanSleep || _web == null) return;
            try {
                var core = _web.CoreWebView2;
                if (core == null || core.IsDocumentPlayingAudio || _web.Visibility != Visibility.Hidden) return;
                if (_memoryTargets ? _lowTarget && core.MemoryUsageTargetLevel == CoreWebView2MemoryUsageTargetLevel.Low
                                   : core.IsSuspended) DotWorkingSet.Release(core);
            } catch (Exception ex) {
                // Memory hints are optional. A runtime update or exiting process
                // must not interrupt chat.
                System.Diagnostics.Trace.WriteLine("Dot working set unavailable. " + ex.GetType().Name);
            }
        }
    }

    // One pass over this private Dot WebView2 environment after it goes
    // idle and hidden. Windows decides which pages to reclaim. This does not lower
    // commit, impose a memory limit or touch another app's WebView2 runtime.
    internal static class DotWorkingSet
    {
        private const int QueryLimitedInformation = 0x1000, SetQuota = 0x0100;
        [DllImport("kernel32.dll")]
        private static extern SafeProcessHandle OpenProcess(int access, bool inherit, int id);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(SafeProcessHandle process, int flags, StringBuilder name, ref int length);
        [DllImport("kernel32.dll")]
        private static extern bool K32EmptyWorkingSet(SafeProcessHandle process);

        internal static void Release(CoreWebView2 core)
        {
            var path = new StringBuilder(1024);
            foreach (var child in core.Environment.GetProcessInfos()) {
                using (var handle = OpenProcess(QueryLimitedInformation | SetQuota, false, child.ProcessId)) {
                    if (handle == null || handle.IsInvalid) continue;
                    path.Clear();
                    int length = path.Capacity;
                    if (QueryFullProcessImageName(handle, 0, path, ref length) &&
                        String.Equals(Path.GetFileName(path.ToString()), "msedgewebview2.exe", StringComparison.OrdinalIgnoreCase))
                        K32EmptyWorkingSet(handle);
                }
            }
        }
    }
}
