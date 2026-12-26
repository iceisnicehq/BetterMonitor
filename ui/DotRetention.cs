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

        // Only a deliberate opt-in can start the browser before the first click.
        // Never repeat a failed preload on every companion heartbeat.
        internal void ApplyRetention(bool alwaysReady, bool canPrepare)
        {
            if (_disposed) return;
            if (_alwaysReady != alwaysReady) {
                _alwaysReady = alwaysReady;
                _preloadPending = alwaysReady;
                if (!alwaysReady && _bootstrap) ReleaseSurface();
            }
            if (_loaded || _error) _preloadPending = false;
            if (_preloadPending && canPrepare && NoPendingWork && _entry.Text.Length == 0) {
                if (!Open && !IsVisible) {
                    _preloadPending = false;
                    PreloadConversation();
                } else if (Open && !_expanded) {
                    _preloadPending = false;
                    _preloading = true;
                    EnsureSurface();
                }
            }

            if (!_alwaysReady && Open && !_expanded && _retirable && NoPendingWork &&
                _entry.Text.Length == 0 && _lifetime.ElapsedMilliseconds - _lastUse >= KeepReadySeconds*1000L)
                ReleaseSurface();
        }

        private bool NoPendingWork {
            get {
                return !Calling && !_starting && !_inAction && !_permissionPending && !Dictating &&
                    !_waiting && _intent == null;
            }
        }

        private bool CanSleep {
            get {
                return !_disposed && _loaded && _ready && !_error && !_navigating && !_showSite &&
                    NoPendingWork && ((!Open && !IsVisible) || (Open && !_expanded && _entry.Text.Length == 0));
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
            bool suspended = false;
            try { suspended = await core.TrySuspendAsync(); }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine("Dot suspend unavailable. " + ex.GetType().Name); }
            if (_disposed || view != _web) return;
            if (ticket != _idleRevision || !CanSleep) {
                ResumeSurface();
                return;
            }
            // Even when suspension is unavailable, an idle page may time out.
            _retirable = true;
            // A native draft stays in WPF. Once the site itself is known idle,
            // keep the draft without holding an unnecessary browser process.
            if (!Open && _entry.Text.Length != 0) { ReleaseSurface(); return; }
            if (!suspended || !core.IsSuspended) {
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
                if (core != null && core.IsSuspended && !core.IsDocumentPlayingAudio)
                    DotWorkingSet.Release(core);
            } catch (Exception ex) {
                // Memory hints are optional. A runtime update or exiting process
                // must not interrupt chat.
                System.Diagnostics.Trace.WriteLine("Dot working set unavailable. " + ex.GetType().Name);
            }
        }
    }

    // One pass over this private Dot WebView2 environment after a successful
    // suspension. Windows decides which pages to reclaim. This does not lower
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
