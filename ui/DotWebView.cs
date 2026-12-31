using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace BetterMonitor
{
    internal sealed partial class DotPanel
    {
        private const string DotUrl = "https://chatgpt.com/dots";
        private WebView2CompositionControl _web;
        private string _bridge;
        private bool _ready, _error, _busy, _installed, _navigating, _showSite, _sleeping, _retirable, _sampled;
        private bool _muted, _starting, _inAction, _canMute, _recording;
        // A successful click can precede both the permission prompt and
        // the first recording indicator. Keep the controls reachable.
        private long _dictationUntil, _lastRecordingSeen;
        private bool Dictating {
            get { return _recording || (_inAction && _intent=="dictate") || _lifetime.ElapsedMilliseconds < _dictationUntil; }
        }
        private long _navigationAt, _callSince, _startingAt, _hiddenAt, _lastUse;
        private int _navigation, _misses;
        private ulong _documentId;
        private bool _domReady;
        // Early DOM readiness is read-only. The navigation completion gate
        // remains closed for drafts, sends, attachments and voice.
        private bool EarlyExpansion {
            get {
                return _domReady && !_accessPage && Open && !_expanded && !_showSite && _intent == "expand" &&
                    !_permissionPending && !_inAction && _entry.Text.Length == 0;
            }
        }
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer { MaxJsonLength = 256000, RecursionLimit = 5 };
        private sealed class Surface
        {
            public bool ready { get; set; }
            public bool start { get; set; }
            public bool end { get; set; }
            public bool mute { get; set; }
            public bool muted { get; set; }
            public bool recording { get; set; }
            public bool avatar { get; set; }
            public bool modal { get; set; }
            public bool idle { get; set; }
            public bool inputSinceLastCheck { get; set; }
            public bool login { get; set; }
            public bool waiting { get; set; }
            public bool interrupted { get; set; }
            public bool answered { get; set; }
            public bool following { get; set; }
            public bool finished { get; set; }
            public bool brief { get; set; }
            public string watchId { get; set; }
            public string snippet { get; set; }
        }

        // Native-only clicks need no browser. A retained chat gets its full
        // configured grace period, while a closed empty panel can exit early.
        internal bool CanRetire {
            get {
                if (Open || IsVisible || !NoPendingWork || _reply != null || _entry.Text.Length != 0) return false;
                if (_loaded && !_error && !_retirable) return false;
                if ((_alwaysReady || _taskbarHover) && _ready && !_error && !_showSite && _sleeping) return false;
                long keep = _loaded && !_error && !_showSite ? KeepReadySeconds*1000L : 2500L;
                return _lifetime.ElapsedMilliseconds - _hiddenAt >= keep;
            }
        }
        internal bool NeedsFrame { get { return Open && (_animate || !_dotAvatar || _appearance == null); } }

        internal static bool IsDotPage(string url)
        {
            Uri u;
            return Uri.TryCreate(url, UriKind.Absolute, out u) && u.Scheme == "https" && u.IsDefaultPort &&
                u.UserInfo.Length == 0 && u.IdnHost == "chatgpt.com" &&
                (u.AbsolutePath == "/dots" || u.AbsolutePath.StartsWith("/dots/", StringComparison.Ordinal));
        }

        internal static bool AllowPage(string url)
        {
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u) || u.Scheme != "https" || !u.IsDefaultPort ||
                u.UserInfo.Length != 0) return false;
            string host = u.IdnHost;
            return host == "chatgpt.com" || host == "www.chatgpt.com" || host == "auth.openai.com" ||
                host == "auth0.openai.com" || host == "auth.chatgpt.com" || host == "platform.openai.com" ||
                host == "accounts.google.com" || host == "login.microsoftonline.com" || host == "login.live.com" ||
                host == "appleid.apple.com" || host == "account.apple.com";
        }

        private void EnsureSurface()
        {
            if (_disposed) return;
            _lastUse = _lifetime.ElapsedMilliseconds;
            if (_error) ReleaseSurface();
            if (_accessPage && !_navigating) { HoldAccessPage(); return; }
            if (_loaded) { ResumeSurface(); Inspect(); return; }
            _loaded = true;
            _navigationAt = _lastUse;
            InitializeSurface();
        }

        private async void InitializeSurface()
        {
            WebView2CompositionControl view = null;
            try {
                using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("BetterMonitor.DotSurface.js"))
                using (var reader = new StreamReader(stream)) _bridge = reader.ReadToEnd();
                _web = new WebView2CompositionControl { DefaultBackgroundColor = System.Drawing.Color.Transparent, Focusable = _expanded };
                _body.Children.Add(_web);
                string folder = DotProtocol.ProfilePath;
                view = _web;
                // The profile is dedicated to this normal-user Dot process.
                var options = new CoreWebView2EnvironmentOptions { ExclusiveUserDataFolderAccess = true };
                var environment = await CoreWebView2Environment.CreateAsync(null, folder, options);
                if (_disposed || _web != view) return;
                await view.EnsureCoreWebView2Async(environment);
                if (_disposed || _web != view) return;
                FinishBootstrap();
                var core = view.CoreWebView2;
                ConfigureMemory(core);
                core.Settings.IsWebMessageEnabled = false;
                core.Settings.AreHostObjectsAllowed = false;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.AreBrowserAcceleratorKeysEnabled = false;
                core.Settings.IsPasswordAutosaveEnabled = false;
                core.Settings.IsGeneralAutofillEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.IsZoomControlEnabled = false;
                core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Dark;
                core.NavigationStarting += NavigationStarting;
                core.NavigationCompleted += NavigationCompleted;
                core.DOMContentLoaded += delegate(object sender, CoreWebView2DOMContentLoadedEventArgs e) {
                    if (_disposed || _web != view || !_navigating || e.NavigationId != _documentId ||
                        !IsDotPage(core.Source) || _showSite || _error) return;
                    _domReady = true;
                    if (EarlyExpansion) Inspect();
                };
                core.SourceChanged += delegate {
                    if (_disposed || _web != view) return;
                    _installed = false;
                    if (!IsDotPage(core.Source)) {
                        _ready = false;
                        ResetVoice();
                        CancelIntent();
                    }
                };
                core.NewWindowRequested += delegate(object sender, CoreWebView2NewWindowRequestedEventArgs e) {
                    e.Handled = true;
                    if (e.IsUserInitiated && AllowPage(e.Uri) && !Calling && !_starting) core.Navigate(e.Uri);
                    else Notice("This link stays outside the Dot panel.");
                };
                core.DownloadStarting += delegate(object sender, CoreWebView2DownloadStartingEventArgs e) {
                    e.Cancel = true; Notice("Downloads are disabled in this panel.");
                };
                core.LaunchingExternalUriScheme += delegate(object sender, CoreWebView2LaunchingExternalUriSchemeEventArgs e) {
                    e.Cancel = true;
                };
                core.PermissionRequested += RequestPermission;
                core.ProcessFailed += delegate(object sender, CoreWebView2ProcessFailedEventArgs e) {
                    if (!_disposed && _web == view && (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited ||
                        e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited))
                        FailSurface("The browser stopped. Retry to reconnect.");
                };
                _inspectTimer.Interval = TimeSpan.FromMilliseconds(120);
                _inspectTimer.Start();
                _navigationAt = _lifetime.ElapsedMilliseconds;
                core.Navigate(DotUrl);
            } catch (Exception ex) {
                if (!_disposed && _web == view) FailSurface(ex is WebView2RuntimeNotFoundException ?
                    "Install Microsoft Edge WebView2 Runtime, then retry." : "Couldn’t open the embedded browser. Retry to reconnect.");
            }
        }

        private static bool UriMatchesChatGpt(string text)
        {
            Uri uri;
            return Uri.TryCreate(text, UriKind.Absolute, out uri) && uri.Scheme == "https" &&
                uri.IsDefaultPort && uri.IdnHost == "chatgpt.com" && uri.UserInfo.Length == 0;
        }

        private void ResetVoice()
        {
            if (_permissionPending) ResolveMicrophone(false);
            _starting = Calling = _canMute = _muted = _recording = _sessionMic = false;
            _dictationUntil = _lastRecordingSeen = 0;
            _misses = 0;
        }

        private void NavigationStarting(object sender, CoreWebView2NavigationStartingEventArgs e)
        {
            if (_disposed) return;
            if (!AllowPage(e.Uri)) { e.Cancel = true; Notice("Only ChatGPT and sign-in pages open here."); return; }
            if (Calling || _starting || Dictating) {
                e.Cancel = true;
                Notice("Finish voice before leaving this conversation.");
                return;
            }
            if (_sleeping) ResumeSurface();
            RecordDotActivity();
            if (_ready) CancelIntent();
            _following = false;
            if (_waiting) Reply("Open Dot to check the conversation.");
            ResetVoice();
            ++_navigation;
            _documentId = e.NavigationId;
            _accessPage = false;
            _openingDocument = IsDotPage(e.Uri) ? e.Uri : null;
            var browser = (CoreWebView2)sender;
            browser.WebResourceResponseReceived -= ObserveDocument;
            if (_openingDocument != null) browser.WebResourceResponseReceived += ObserveDocument;
            _inspectTimer.Start();
            _domReady = false;
            _firstReadyAt = 0;
            _navigating = true;
            _navigationAt = _lifetime.ElapsedMilliseconds;
            _installed = _ready = _error = _sampled = _retirable = false;
            _misses = 0;
            if (!IsDotPage(e.Uri)) PresentPage(new Uri(e.Uri).IdnHost);
        }

        private void NavigationCompleted(object sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (_disposed || _web == null || sender != _web.CoreWebView2 || e.NavigationId != _documentId ||
                e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
            _navigating = false;
            _openingDocument = null;
            _web.CoreWebView2.WebResourceResponseReceived -= ObserveDocument;
            if (_accessPage || (e.HttpStatusCode == 403 && IsDotPage(_web.CoreWebView2.Source))) {
                HoldAccessPage();
                return;
            }
            if (!e.IsSuccess && e.HttpStatusCode == 0) { FailSurface("Check your connection, then try again."); return; }
            if (e.HttpStatusCode >= 500) { FailSurface("ChatGPT is temporarily unavailable."); return; }
            if (e.HttpStatusCode == 403) {
                PresentPage(new Uri(_web.CoreWebView2.Source).IdnHost);
                Notice("Check the page, then use Back to Dot to retry.");
            }
            Inspect();
        }

        private void FailSurface(string detail)
        {
            if (_disposed) return;
            FinishBootstrap();
            _inspectTimer.Stop();
            ResetVoice();
            _following = false;
            if (_waiting) Reply("Dot disconnected. Open to check the conversation.");
            _accessPage = false;
            _openingDocument = null;
            _error = true; _ready = _starting = Calling = _navigating = _showSite = false;
            CancelIntent();
            ShowConversation(false); UpdateToolbar();
            if (Open && !_preloading) Notice(detail);
        }

        private void ReturnToDot()
        {
            if (Calling || _starting) { Notice("End the call before reloading."); return; }
            if (_web != null && _web.CoreWebView2 != null) {
                CancelIntent();
                _web.CoreWebView2.Navigate(DotUrl);
            }
        }

        private void PresentPage(string host)
        {
            if (_preloading && _intent == null) {
                if (!Open || _lifetime.ElapsedMilliseconds - _lastUse > KeepReadySeconds*1000) ReleaseSurface();
                return;
            }
            CancelIntent();
            _following = false;
            if (_waiting) Reply("Open Dot to check the conversation.");
            _showSite = true;
            // Prepare the expanded body even when sign-in arrives after dismissal.
            ShowConversation(true);
            _status.Text = host;
            UpdateToolbar();
        }

        // Pass a user draft only to the intended origin, and only on a
        // deliberate action in this panel. Neither direction logs message data.
        private async Task<string> Query(string action, string argument = null)
        {
            var core = _web == null ? null : _web.CoreWebView2;
            if (core == null || _accessPage || !IsDotPage(core.Source) || _error || _disposed || _sleeping) return null;
            if (_navigating && (action != "inspect" || !EarlyExpansion)) return null;
            int nav = _navigation;
            if (!_installed) {
                if (action != "inspect") return null;
                string result = await core.ExecuteScriptAsync(_bridge);
                if (_disposed || nav != _navigation || result != "true") return null;
                _installed = true;
            }
            string arg = action == "inspect"
                ? "{avatar:" + (_dotAvatar && !_sampled ? "true" : "false") +
                  ",preview:" + (_preview && (!Open || !_expanded) ? "true" : "false") + "}"
                : _json.Serialize(argument);
            string js = "location.origin === 'https://chatgpt.com' && /^\\/dots(?:\\/|$)/.test(location.pathname)" +
                " ? window.__betterMonitorDot?.('" + action + "'," + arg + ") : null";
            var response = await core.ExecuteScriptAsync(js);
            if (_disposed || nav != _navigation || !IsDotPage(core.Source)) return null;
            if (response == "null" && action == "inspect") _installed = false;
            return response;
        }

        private void ParkSignIn()
        {
            if (Open || IsVisible || _permissionPending || Calling || _starting || _inAction) return;
            _retirable = true;
            _inspectTimer.Stop();
            if (_entry.Text.Length != 0) {
                ShowConversation(false);
                ReleaseSurface();
            }
        }

        // A disappearing composer can hide the only stop button. Keep the
        // controls visible during brief remounts. If they never return, close
        // the browser surface so no capture can be left running out of sight.
        private bool LostRecordingControls(long now)
        {
            if (!_recording || _permissionPending || Calling || _starting) return false;
            if (now - _lastRecordingSeen >= 10000) {
                CancelIntent();
                ReleaseSurface();
                ShowConversation(false);
                UpdateToolbar();
                if (Open) Notice("Dictation stopped because its controls disappeared. Reopen the conversation to retry.");
            }
            return true;
        }

        private async void Inspect()
        {
            if (_busy || _disposed || _error || _sleeping || _web == null || _web.CoreWebView2 == null) return;
            if (_accessPage && !_navigating) { _inspectTimer.Stop(); return; }
            _busy = true;
            try {
                long now = _lifetime.ElapsedMilliseconds;
                long age = now - _navigationAt;
                if (_navigating) {
                    if (age > 30000) { _web.CoreWebView2.Stop(); FailSurface("ChatGPT took too long to respond. Try again."); }
                    else if (EarlyExpansion) {
                        int document = _navigation;
                        string early = await Query("inspect");
                        if (!_disposed && document == _navigation && !_error && EarlyExpansion && early != null) {
                            var preview = _json.Deserialize<Surface>(early);
                            if (preview != null && preview.ready && !preview.modal) ShowConversation(true);
                        }
                    }
                    return;
                }
                if (!IsDotPage(_web.CoreWebView2.Source)) {
                    Uri uri;
                    if (Uri.TryCreate(_web.CoreWebView2.Source, UriKind.Absolute, out uri) && AllowPage(uri.AbsoluteUri))
                        PresentPage(uri.IdnHost);
                    ParkSignIn();
                    return;
                }
                int nav = _navigation, generation = _generation;
                string raw = await Query("inspect");
                if (_disposed || nav != _navigation || _error || _navigating) return;
                var surface = raw == null ? null : _json.Deserialize<Surface>(raw);
                // A failed suspension can leave the live page interactive.
                // Never expire it using an outdated "idle" observation.
                if (surface == null || !surface.idle || surface.inputSinceLastCheck) {
                    _retirable = false;
                    RecordDotActivity();
                }
                if (surface == null || (!surface.ready && !surface.recording && !surface.end && !_starting && !Calling)) {
                    if (LostRecordingControls(now)) return;
                    if (age > 10000 || (surface != null && surface.login)) PresentPage("chatgpt.com");
                    if (_showSite) ParkSignIn();
                    return;
                }
                _ready = surface.ready;
                if (_ready && _firstReadyAt == 0) { _firstReadyAt = now; RecordDotActivity(); }
                if (_ready) ConversationAvailable();
                ObserveVoice(surface);
                if (surface.modal && Open && !_expanded && _intent != null) {
                    CancelIntent(); ShowConversation(true);
                }
                if (surface.waiting) WaitingForReply();
                else if (surface.answered) {
                    // A second send may supersede this delivery during the
                    // asynchronous round trip. Only show an accepted preview.
                    string accepted = await Query("ack",surface.watchId);
                    if (_disposed || nav != _navigation || accepted != "true") return;
                    Reply(surface.snippet, surface.brief, true);
                } else {
                    _following = surface.following;
                    if (surface.finished && _waiting) { _waiting = false; UpdateBubble(); }
                    if (surface.interrupted || (_waiting && now - _waitingSince > 180000))
                        Reply("Open Dot to check the conversation.");
                }
                UpdateReadingMemory(surface.idle);
                if (_intent != null && (Open || _intent == "send") && !_inAction && !_permissionPending) {
                    await FulfillIntent();
                    return; // A user action invalidates this snapshot, especially its idle flag.
                }
                if (_disposed || nav != _navigation || _error || _sleeping) return;
                if (surface.avatar && _dotAvatar && !_sampled) {
                    _sampled = true;
                    string payload = await Query("appearance");
                    if (_disposed || nav != _navigation) return;
                    var art = DotAppearance.FromJson(payload);
                    if (art != null) {
                        _appearance = art;
                        RefreshPet();
                        try { art.Save(); }
                        catch (IOException) { /* Keep the in-memory copy if the cache is locked. */ }
                        catch (UnauthorizedAccessException) { }
                    }
                }
                if (generation != _generation || nav != _navigation || _disposed || _intent != null) return;
                if (_waiting) {
                    _inspectTimer.Interval = TimeSpan.FromMilliseconds(440);
                    return;
                }
                if (surface.idle && CanSleep &&
                    (!Open || now - _lastUse >= 1400) &&
                    (!_preloading || now - _firstReadyAt >= 1200)) {
                    await SuspendIdle();
                } else {
                    int interval = !_ready || _intent != null || _starting || Dictating ? 275 :
                        (Calling || (_dotAvatar && !_sampled && age < 6000)) ? 525 : 1050;
                    _inspectTimer.Interval = TimeSpan.FromMilliseconds(interval);
                }
            } catch (Exception ex) {
                System.Diagnostics.Trace.WriteLine("Dot control unavailable. " + ex.GetType().Name);
                if (!_disposed && Open && !_error && !_navigating && !LostRecordingControls(_lifetime.ElapsedMilliseconds)) PresentPage("chatgpt.com");
            } finally { _busy = false; }
        }

        private void ResumeSurface()
        {
            ++_idleRevision;
            _retirable = _sleeping = false;
            try {
                if (_web != null) {
                    RecordDotActivity();
                    if (!_memoryTargets && _web.CoreWebView2 != null && _web.CoreWebView2.IsSuspended)
                        _web.CoreWebView2.Resume();
                    _web.Visibility = Visibility.Visible;
                }
            } catch { FailSurface("Couldn’t resume ChatGPT. Retry to reconnect."); }
            if (!_error) _inspectTimer.Start();
        }

        private void ReleaseSurface()
        {
            ++_navigation; ++_idleRevision;
            _firstReadyAt = 0;
            _accessPage = false;
            _openingDocument = null;
            _domReady = _memoryTargets = _lowTarget = _unopenedHover = false;
            _controllerReadingMode = null;
            FinishBootstrap();
            _inspectTimer.Stop();
            _following = false;
            // No future inspection can complete a reply on this surface.
            if (_waiting && !_disposed) Reply("Open Dot to check the conversation.");
            if (_permissionPending) ResolveMicrophone(false);
            ResetVoice();
            var old = _web; _web = null;
            if (old != null) {
                _body.Children.Remove(old);
                old.Dispose();
            }
            _loaded = _ready = _installed = _navigating = _error = _showSite = _sampled = _sleeping = _retirable = false;
        }
    }
}
