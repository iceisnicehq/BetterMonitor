using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;

namespace BetterMonitor
{
    internal sealed partial class DotPanel
    {
        private bool _sessionMic;
        private Grid _permission;
        private readonly List<Action<bool>> _pendingAudio = new List<Action<bool>>();
        private bool _permissionPending { get { return _pendingAudio.Count != 0; } }

        private void RequestPermission(object sender, CoreWebView2PermissionRequestedEventArgs e)
        {
            if (e.PermissionKind != CoreWebView2PermissionKind.Microphone) {
                if (e.PermissionKind == CoreWebView2PermissionKind.Camera ||
                    e.PermissionKind == CoreWebView2PermissionKind.Geolocation ||
                    e.PermissionKind == CoreWebView2PermissionKind.Notifications ||
                    e.PermissionKind == CoreWebView2PermissionKind.ClipboardRead) {
                    e.SavesInProfile = false; e.State = CoreWebView2PermissionState.Deny;
                }
                return;
            }
            e.SavesInProfile = false;
            if (_disposed || _web == null || !Open || _showSite || !IsDotPage(_web.CoreWebView2.Source) ||
                !UriMatchesChatGpt(e.Uri)) {
                e.State = CoreWebView2PermissionState.Deny;
                return;
            }
            if (_sessionMic) { e.State = CoreWebView2PermissionState.Allow; return; }
            var deferral = e.GetDeferral();
            var view = _web;
            int nav = _navigation;
            _pendingAudio.Add(delegate(bool approved) {
                try {
                    bool allow = approved && !_disposed && Open && _web == view && _navigation == nav &&
                        IsDotPage(view.CoreWebView2.Source) && UriMatchesChatGpt(e.Uri);
                    e.State = allow ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
                    _sessionMic = allow;
                } finally { deferral.Complete(); }
            });
            if (_permission != null) return;
            _permission = new Grid { Background = Paint("#FA13151A") };
            var center = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(28,0,28,0) };
            var title = Text("Allow microphone access?",18,"#FFFFFF");
            title.FontWeight = FontWeights.SemiBold;
            center.Children.Add(title);
            var detail = Text("chatgpt.com needs your microphone for voice. Access lasts for this Dot session.",14,"#C4C8D1");
            detail.Margin = new Thickness(0,10,0,20);
            center.Children.Add(detail);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            Button deny = PermissionButton("Cancel", false), yes = PermissionButton("Allow", true);
            row.Children.Add(deny); row.Children.Add(yes); center.Children.Add(row);
            _permission.Children.Add(center); _card.Children.Add(_permission);
            _body.IsEnabled = _compact.IsEnabled = false;
            KeyboardNavigation.SetTabNavigation(_permission, KeyboardNavigationMode.Cycle);
            deny.Focus();
        }

        private Button PermissionButton(string text, bool allow)
        {
            var button = new Button { Foreground = System.Windows.Media.Brushes.White, FontSize = 14,
                Content = text, Background = allow ? Paint("#2674DC") : Paint("#20FFFFFF"), Cursor = Cursors.Hand,
                Width = 116, Height = 36, Margin = new Thickness(5,0,5,0) };
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.CornerRadiusProperty,new CornerRadius(18));
            border.SetValue(Border.BackgroundProperty,new TemplateBindingExtension(BackgroundProperty));
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(HorizontalAlignmentProperty,HorizontalAlignment.Center);
            presenter.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
            border.AppendChild(presenter);
            button.Template = new ControlTemplate(typeof(Button)) { VisualTree = border };
            button.Click += delegate { ResolveMicrophone(allow); };
            return button;
        }

        private void ResolveMicrophone(bool allow)
        {
            if (_permission == null) return;
            _card.Children.Remove(_permission); _permission = null;
            _body.IsEnabled = _compact.IsEnabled = true;
            var callbacks = _pendingAudio.ToArray(); _pendingAudio.Clear();
            _startingAt = _lifetime.ElapsedMilliseconds;
            foreach (var callback in callbacks) {
                try { callback(allow); }
                catch (InvalidOperationException) { /* The requesting page has gone away. */ }
            }
            if (!allow) { _starting = false; _dictationUntil = 0; }
            else if (_dictationUntil != 0 && !Calling && !_starting)
                _dictationUntil = _lifetime.ElapsedMilliseconds + 10000;
            if (Open && !_disposed) { if (_expanded) _web.Focus(); else _entry.Focus(); }
        }
    }
}
