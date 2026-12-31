using System;
using System.Windows;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;

namespace BetterMonitor
{
    internal sealed partial class DotPanel
    {
        private const long ReadingDelay = 15000;
        private long _lastInteraction;
        private bool _memoryTargets, _lowTarget;
        private bool? _controllerReadingMode;
        internal bool ReduceIdleMemory { get; set; }
        private bool ReadingEnabled { get { return ReduceIdleMemory && !_alwaysReady; } }
        private bool ChangeController {
            get { return _controllerReadingMode.HasValue && _controllerReadingMode.Value != ReadingEnabled; }
        }

        private void InstallActivityTracking()
        {
            ReduceIdleMemory = true;
            // Accept handled events too. WebView2 consumes most composer input.
            AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(delegate { RecordDotActivity(); }), true);
            AddHandler(Mouse.PreviewMouseWheelEvent, new MouseWheelEventHandler(delegate { RecordDotActivity(); }), true);
            AddHandler(Keyboard.PreviewKeyDownEvent, new KeyEventHandler(delegate { RecordDotActivity(); }), true);
            AddHandler(TextCompositionManager.PreviewTextInputEvent, new TextCompositionEventHandler(delegate { RecordDotActivity(); }), true);
            AddHandler(UIElement.PreviewTouchDownEvent, new EventHandler<TouchEventArgs>(delegate { RecordDotActivity(); }), true);
            Point? previous = null;
            PreviewMouseMove += delegate(object sender, MouseEventArgs e) {
                var point = e.GetPosition(this);
                if (previous != point) RecordDotActivity();
                previous = point;
            };
        }

        // Pick one mechanism per controller. WebView2 advises against mixing
        // manual memory targets with TrySuspendAsync/Resume on the same view.
        private void ConfigureMemory(CoreWebView2 core)
        {
            _lastInteraction = _lifetime.ElapsedMilliseconds;
            _memoryTargets = _lowTarget = false;
            _controllerReadingMode = ReadingEnabled;
            if (!ReadingEnabled) return;
            try {
                _memoryTargets = core.MemoryUsageTargetLevel == CoreWebView2MemoryUsageTargetLevel.Normal;
                core.IsDocumentPlayingAudioChanged += delegate {
                    if (!_disposed && _web != null && _web.CoreWebView2 == core && core.IsDocumentPlayingAudio) {
                        if (_sleeping) ResumeSurface();
                        else RecordDotActivity();
                    }
                };
            } catch (Exception ex) {
                _memoryTargets = false;
                System.Diagnostics.Trace.WriteLine("Dot memory targets unavailable. " + ex.GetType().Name);
            }
        }

        private bool SetLowTarget(bool low)
        {
            if (!_memoryTargets || _web == null || _web.CoreWebView2 == null) return false;
            if (_lowTarget == low) return true;
            try {
                _web.CoreWebView2.MemoryUsageTargetLevel = low
                    ? CoreWebView2MemoryUsageTargetLevel.Low : CoreWebView2MemoryUsageTargetLevel.Normal;
                _lowTarget = low;
                return true;
            } catch (Exception ex) {
                System.Diagnostics.Trace.WriteLine("Dot memory hint failed. " + ex.GetType().Name);
                return false;
            }
        }

        private void RecordDotActivity()
        {
            _lastInteraction = _lifetime.ElapsedMilliseconds;
            if (_lowTarget && !_sleeping) SetLowTarget(false);
        }

        private void UpdateReadingMemory(bool pageIdle)
        {
            if (!_memoryTargets || _sleeping) return;
            // Follow-ups need a running document, even after the first
            // preview disappears. Use Low without suspending its scripts.
            if (_following && !Open && !IsVisible && ReadingEnabled && pageIdle &&
                _ready && !_navigating && !_showSite && !_error && NoInteractiveWork && _entry.Text.Length == 0 &&
                !_web.CoreWebView2.IsDocumentPlayingAudio) {
                SetLowTarget(true);
                return;
            }
            if (!Open || !_expanded) return;
            if (!pageIdle || !_ready || _navigating || _error || _showSite ||
                !ReadingEnabled || !NoInteractiveWork || _entry.Text.Length != 0 ||
                _web.CoreWebView2.IsDocumentPlayingAudio) {
                RecordDotActivity();
                return;
            }
            if (_lifetime.ElapsedMilliseconds - _lastInteraction >= ReadingDelay) SetLowTarget(true);
        }
    }
}
