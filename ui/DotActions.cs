using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace BetterMonitor
{
    internal sealed partial class DotPanel
    {
        private string _intent;
        private int _gesture;
        private long _requestedAt;

        private void Request(string action)
        {
            if (_disposed || !Open || _inAction || _intent != null || _permissionPending) return;
            if (action == "send" && String.IsNullOrWhiteSpace(_entry.Text)) return;
            _preloading = false; _hoverWarm.Stop();
            _intent = action; ++_gesture;
            _requestedAt = _lifetime.ElapsedMilliseconds;
            _warm.Stop();
            UpdateDraft(); UpdateToolbar();
            // The previous view is already trusted and ready. Begin the native
            // expansion immediately while the browser resumes and receives focus.
            if (action == "expand" && _ready && !_navigating && !_error && !_showSite &&
                _entry.Text.Length == 0 && _web != null && _web.CoreWebView2 != null &&
                IsDotPage(_web.CoreWebView2.Source)) ShowConversation(true);
            EnsureSurface();
        }

        private void CancelIntent()
        {
            if (_intent == null) return;
            if (_intent == "send" && !Open) Reply("Open Dot to check your draft.");
            _intent = null; ++_gesture;
            UpdateDraft(); UpdateToolbar();
        }

        private bool Current(int ticket)
        {
            return !_disposed && (Open || _intent == "send") && ticket == _gesture && _intent != null &&
                _lifetime.ElapsedMilliseconds - _requestedAt < 20000;
        }

        private void ClearTransferredDraft(string draft)
        {
            if (_entry.Text != draft) return;
            _clearing = true;
            try { _entry.Clear(); } finally { _clearing = false; }
        }

        private async Task FulfillIntent()
        {
            int ticket = _gesture;
            string action = _intent;
            string draft = _entry.Text;
            _inAction = true;
            try {
                if (!Current(ticket)) { Notice("Try that action again when Dot is ready."); return; }
                if (action == "start") {
                    if (Calling || _starting) return;
                    if (await Query("start") != "true") {
                        if (Current(ticket)) { ShowConversation(true); Notice("Use the phone in the conversation."); }
                    } else {
                        _starting = true; _startingAt = _lifetime.ElapsedMilliseconds;
                    }
                    return;
                }
                if (Open) ShowConversation(true);
                if (action == "expand" && String.IsNullOrWhiteSpace(draft)) {
                    if (Open && IsActive && _expanded) { _web.Focus(); await Query("focus"); }
                    return;
                }
                // A failed transfer leaves the native draft intact. Do not retry
                // a send after sign-in, a navigation or a timeout.
                if (!String.IsNullOrWhiteSpace(draft)) {
                    string staged = await Query("stage",draft);
                    if (staged != "true" || !Current(ticket)) {
                        if (Current(ticket)) Notice("Your text is still in compact view. Check the conversation draft.");
                        return;
                    }
                    // ChatGPT may redirect to a check while its Send button
                    // enables. Keep the native copy until the click succeeds.
                    if (action != "send") ClearTransferredDraft(draft);
                    await Task.Delay(140);
                }
                if (!Current(ticket)) return;
                if (Open && IsActive && _expanded) _web.Focus();
                if (action == "expand") {
                    if (Open && IsActive && _expanded) await Query("focus");
                    return;
                }
                bool clicked = await Query(action, action == "send" ? draft : null) == "true";
                if (clicked && action == "dictate" && Current(ticket))
                    _dictationUntil = _lifetime.ElapsedMilliseconds + 10000;
                else if (clicked && action == "send" && Current(ticket)) {
                    ClearTransferredDraft(draft);
                    WaitingForReply();
                } else if (!clicked && Current(ticket))
                    Notice(action == "send" ? "Send wasn’t confirmed. Check the conversation before retrying." : "Use the control in the conversation.");
            } finally {
                _inAction = false;
                if (_gesture == ticket) _intent = null;
                if (!_disposed) {
                    if (action == "send" && !Open && !_waiting) Reply("Open Dot to check your draft.");
                    UpdateDraft(); UpdateToolbar();
                }
            }
        }

        private void ObserveVoice(Surface surface)
        {
            if (surface.end || (surface.mute && !surface.start)) {
                if (!Calling) _callSince = _lifetime.ElapsedMilliseconds;
                Calling = true; _starting = false; _misses = 0;
            } else if (Calling && surface.start && ++_misses >= 2) {
                Calling = false; _starting = false; _sessionMic = false;
            }
            if (_starting && !_permissionPending && _lifetime.ElapsedMilliseconds - _startingAt > 12000) {
                _starting = false;
                if (Open) { ShowConversation(true); Notice("Check the call in ChatGPT."); }
            }
            if (Open && surface.modal && (_starting || Calling)) ShowConversation(true);
            _recording = surface.recording && !Calling;
            if (Calling || _recording) _dictationUntil = 0;
            if (_recording && !_disposed) {
                _lastRecordingSeen = _lifetime.ElapsedMilliseconds;
                // In-page dictation can start between two observations.
                // Restore an unexpectedly hidden recording with its controls.
                if (!Open) Toggle(_anchor,(int)Math.Round(_dpi*96),true);
                if (!_expanded) ShowConversation(true);
            }
            _muted = surface.muted;
            _canMute = surface.mute && Calling;
            UpdateToolbar();
        }

        private string CallTime()
        {
            var duration = TimeSpan.FromMilliseconds(_lifetime.ElapsedMilliseconds - _callSince);
            return ((int)duration.TotalMinutes).ToString() + ":" + duration.Seconds.ToString("00");
        }

        private void UpdateToolbar()
        {
            _back.Visibility = _showSite ? Visibility.Visible : Visibility.Collapsed;
            _expand.Visibility = _showSite ? Visibility.Collapsed : Visibility.Visible;
            _call.Visibility = !_showSite && (!_expanded || Calling || _starting) ? Visibility.Visible : Visibility.Collapsed;
            _mute.Visibility = _canMute && Calling ? Visibility.Visible : Visibility.Collapsed;
            _call.IsEnabled = !_inAction && _intent == null;
            _call.Opacity = _call.IsEnabled ? 1 : .55;
            bool canEnd = Calling || _starting;
            if (_call.Tag == null || (bool)_call.Tag != canEnd) {
                _call.Tag = canEnd;
                _call.Background = canEnd ? Paint("#D9CA353D") : System.Windows.Media.Brushes.Transparent;
                _call.Content = Glyph(canEnd ? Hangup : Phone, true);
                Caption(_call,canEnd ? "End call" : "Call Dot");
            }
            if (_mute.Tag == null || (bool)_mute.Tag != _muted) {
                _mute.Tag = _muted;
                _mute.Content = Glyph(_muted ? Mic + " M3,3 L21,21" : Mic, false);
                _mute.Background = _muted ? Paint("#40FFFFFF") : System.Windows.Media.Brushes.Transparent;
                Caption(_mute, _muted ? "Unmute microphone" : "Mute microphone");
            }
            if (_showSite) return;
            UpdateBubble();
            string time = CallTime();
            string name = _appearance == null ? "Dot" : _appearance.Name;
            _status.Text = _expanded ? (Calling ? "Call   " + time : name) : "";
            _name.Text = name + (Calling ? "   ·   " + time : _starting || _intent == "start" ? "   ·   Calling…" : "");
        }

        private void Call()
        {
            if (!Calling && !_starting) Request("start");
            else VoiceControl("end");
        }

        private void Mute()
        {
            VoiceControl(_muted ? "unmute" : "mute");
        }

        private async void VoiceControl(string action)
        {
            if (_inAction || _disposed || (!Calling && !(action == "end" && _starting))) return;
            _inAction = true; UpdateToolbar();
            try {
                if (await Query(action) != "true" && !_disposed) {
                    if (action == "end" && _starting && !Calling) {
                        // No hang-up button exists yet. Tear down only this
                        // connecting surface so an aborted call cannot start later.
                        ShowConversation(false);
                        ReleaseSurface();
                        return;
                    }
                    if (!Open) ShowFromBubble();
                    ShowConversation(true);
                    Notice("Use the call controls in ChatGPT.");
                }
            } catch {
                if (!_disposed && Open) { ShowConversation(true); Notice("Check the call in ChatGPT."); }
            } finally {
                _inAction = false;
                if (!_disposed) { UpdateToolbar(); Inspect(); }
            }
        }
    }
}
