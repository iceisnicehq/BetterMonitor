using System;
using Microsoft.Web.WebView2.Core;

namespace BetterMonitor
{
    internal sealed partial class DotPanel
    {
        private string _openingDocument;
        private bool _accessPage;
        internal bool PausePreload { get; private set; }
        internal bool PreloadBlockedByHost { get; set; }
        private bool CanPrepareDraft {
            get {
                return Open && !PausePreload && !PreloadBlockedByHost && (!_loaded || _sleeping) &&
                    !String.IsNullOrWhiteSpace(_entry.Text);
            }
        }
        internal bool ConversationReady { get { return _ready && !_showSite && !_navigating; } }

        // Cloudflare identifies a challenge by its response header. Observe
        // just the top-level Dot navigation. Never inspect a challenge body,
        // alter the browser identity or attempt to complete the check.
        private void ObserveDocument(object sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
        {
            if (_disposed || !_navigating || _openingDocument == null ||
                _web == null || sender != _web.CoreWebView2) return;
            try {
                if (e.Request.Uri != _openingDocument || e.Request.Method != "GET") return;
                var headers = e.Response.Headers;
                if (headers.Contains("cf-mitigated") &&
                    String.Equals(headers.GetHeader("cf-mitigated"), "challenge", StringComparison.OrdinalIgnoreCase))
                    _accessPage = true;
            } catch (System.Runtime.InteropServices.COMException) {
                // A canceled response can disappear. NavigationCompleted
                // still handles HTTP 403 even when no headers are available.
            }
        }

        private void HoldAccessPage()
        {
            _accessPage = PausePreload = true;
            _ready = false;
            // ApplyRetention owns this page's normal timeout. A displayed
            // access check must not use the short generic sign-in timeout.
            _retirable = false;
            _inspectTimer.Stop();
            // A hover may have triggered the check. Keep its original page
            // available until the normal cache deadline, without surfacing it
            // over the compact editor or loading it a second time on click.
            if (!_expanded && _intent == null && !_showSite) return;
            bool hadDraft = _entry.Text.Length != 0;
            CancelIntent();
            _showSite = true;
            ShowConversation(true);
            _status.Text = "chatgpt.com";
            UpdateToolbar();
            if (Open && hadDraft) Notice("Your draft is still here. Complete the check to continue.");
        }

        private void ConversationAvailable()
        {
            bool restoreDraft = PausePreload && _showSite && _entry.Text.Length != 0;
            PausePreload = _showSite = false;
            if (restoreDraft && Open && !_permissionPending && !Calling && !Dictating) {
                ShowConversation(false);
                _wantComposerFocus = IsActive;
                FinishOpeningFocus();
                Notice("Your draft is ready to send.");
            }
        }
    }
}
