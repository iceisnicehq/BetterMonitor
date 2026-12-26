using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace BetterMonitor
{
    internal sealed partial class PluginOptions
    {
        private CheckBox _sweep;
        private ComboBox _workingMode, _workingPause;
        private IconSource _playlistPreview;
        private readonly byte[] _sheetPixels = new byte[64 * 64 * 4];
        private readonly byte[] _previewBuffer = new byte[128 * 96 * 4];
        private readonly Stopwatch _previewClock = new Stopwatch();
        private readonly DispatcherTimer _activityTimer = new DispatcherTimer {
            Interval = TimeSpan.FromMilliseconds(PreviewMotionPolicy.SampleIntervalMilliseconds(200)) };
        private Image _activityImage, _zoomImage;
        private TextBlock _activityHint;
        private IntPtr _module;
        private PreviewFrame _render;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadLibraryEx(string path, IntPtr reserved, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
        private static extern IntPtr GetProcAddress(IntPtr module, string symbol);
        [DllImport("kernel32.dll")]
        private static extern bool FreeLibrary(IntPtr module);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void PreviewFrame([Out] byte[] output, [In] byte[] custom, int rgb, int intensity,
            int radius, int ring, int speed, ulong ticks, int animated, int size, int zoom, int gutter);

        private void AddActivityPreview(Panel panel)
        {
            panel.Children.Add(Label("Working animation", 13, true));
            var controls = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            _workingMode = Selector("Working animation");
            _workingMode.ItemsSource = new[] { "Timed replay", "Once at start", "Off", "Continuous loop" };
            _workingMode.SelectedIndex = (int)_draft.WorkingMode;
            _workingPause = Selector("Pause between plays");
            _workingPause.Width = 127;
            _workingPause.ItemsSource = new[] { "1 minute", "2 minutes", "3 minutes", "4 minutes", "5 minutes" };
            _workingPause.SelectedIndex = _draft.WorkingPauseMinutes - 1;
            var replay = Button("Replay", false);
            replay.ToolTip = "Restart only this preview";
            replay.Click += delegate { _previewClock.Restart(); DrawActivity(); };
            DockPanel.SetDock(replay, Dock.Right); controls.Children.Add(replay);
            DockPanel.SetDock(_workingPause, Dock.Right); controls.Children.Add(_workingPause);
            controls.Children.Add(_workingMode); panel.Children.Add(controls);
            var hint = Label("", 11, false);
            panel.Children.Add(hint);
            Action describe = delegate {
                var mode = (WorkingPlayback)_workingMode.SelectedIndex;
                _workingPause.Visibility = mode == WorkingPlayback.Timed ? Visibility.Visible : Visibility.Collapsed;
                replay.IsEnabled = mode != WorkingPlayback.Off;
                hint.Text = mode == WorkingPlayback.Timed ? "Play once at start, then hold the idle pose between plays." :
                    mode == WorkingPlayback.Once ? "Play once when work starts, then hold the idle pose." :
                    mode == WorkingPlayback.Off ? "Hold the idle pose during work. Glow and sweep stay independent." :
                    "Repeat for as long as agents are working.";
                _previewClock.Restart();
            };
            _workingMode.SelectionChanged += delegate { describe(); };
            _workingPause.SelectionChanged += delegate { _previewClock.Restart(); };
            describe();
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            _zoomImage = new Image { Width = 72, Height = 72 };
            _activityImage = new Image { Margin = new Thickness(10, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(_zoomImage); row.Children.Add(_activityImage);
            var legend = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            legend.Children.Add(Label("Activity preview", 13, true));
            _activityHint = Label("Working · 85% sample", 11, false);
            legend.Children.Add(_activityHint); row.Children.Add(legend);
            panel.Children.Add(new Border { Background = BrushOf("#101014"), CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 0, 0, 10), Child = row });
            _activityTimer.Tick += delegate { DrawActivity(); };
            _iconToggle.Checked += delegate { RefreshActivityPreview(); };
            _iconToggle.Unchecked += delegate { RefreshActivityPreview(); _playlistPreview = null; };
            Closed += delegate {
                _activityTimer.Stop();
                _render = null;
                if (_module != IntPtr.Zero) { FreeLibrary(_module); _module = IntPtr.Zero; }
            };
            System.ComponentModel.PropertyChangedEventHandler windowsMotion = delegate(object sender, System.ComponentModel.PropertyChangedEventArgs args) {
                if (args.PropertyName == "ClientAreaAnimation" && _followWindows.IsChecked == true) RefreshPreviewMotion();
            };
            Loaded += delegate { SystemParameters.StaticPropertyChanged += windowsMotion; };
            Unloaded += delegate { SystemParameters.StaticPropertyChanged -= windowsMotion; };
            IsVisibleChanged += delegate { RefreshActivityPreview(); SyncSheetPreview(); };
            StateChanged += delegate { RefreshActivityPreview(); SyncSheetPreview(); };
        }

        private void RefreshActivityPreview()
        {
            bool active = PreviewMotionPolicy.ShouldRender(IsVisible && WindowState != WindowState.Minimized && _current == _motionSection, _iconToggle.IsChecked == true);
            if (!active) { _activityTimer.Stop(); return; }
            if (_module == IntPtr.Zero) {
                var folder = new FileInfo(typeof(PluginOptions).Assembly.Location).Directory;
                // Packaged helper lives under plugins/BetterMonitor. Local builds put plugins beside the EXE.
                string plugins = folder.Name.Equals("BetterMonitor", StringComparison.OrdinalIgnoreCase) && folder.Parent != null
                    ? folder.Parent.FullName : Path.Combine(folder.FullName, "plugins");
                _module = LoadLibraryEx(Path.Combine(plugins, "BetterMonitorAgents.dll"), IntPtr.Zero, 0x800);
                var address = _module == IntPtr.Zero ? IntPtr.Zero : GetProcAddress(_module, "BMPreviewV2");
                if (address != IntPtr.Zero)
                    _render = (PreviewFrame)Marshal.GetDelegateForFunctionPointer(address, typeof(PreviewFrame));
            }
            if (_render == null) { _activityHint.Text = "Update the plugin DLL"; return; }
            if (!_activityTimer.IsEnabled) _previewClock.Restart();
            DrawActivity();
            if (PreviewMotionEnabled) _activityTimer.Start(); else _activityTimer.Stop();
        }

        private void RedrawStill(object sender, RoutedEventArgs args)
        {
            if (!_activityTimer.IsEnabled) DrawActivity();
        }

        private void DrawActivity()
        {
            if (_render == null || !IsVisible || WindowState == WindowState.Minimized || _iconToggle.IsChecked != true || _current != _motionSection) return;
            string color = _glowColor.Text.Trim();
            if (!Preferences.IsValidGlowColor(color)) { _activityHint.Text = "Enter #RRGGBB"; return; }
            int size;
            if (!Int32.TryParse(_iconSize.Text, out size) || size < 12 || size > 64) size = 32;
            bool motion = PreviewMotionEnabled;
            long ticks = motion ? _previewClock.ElapsedMilliseconds : 0;
            int speed = (int)_iconSpeed.Value;
            var mode = (WorkingPlayback)_workingMode.SelectedIndex;
            int pause = _workingPause.SelectedIndex + 1;
            byte[] custom = null;
            if (_sheetMode.IsChecked == true) {
                var cell = WorkingCell(mode, pause, speed, ticks);
                if (cell != null) { cell.CopyPixels(_sheetPixels, 256, 0); custom = _sheetPixels; }
            } else if (_playlistPreview != null) {
                custom = _playlistPreview.Frame("working", ticks, speed, mode, pause);
            }
            int ring = IconPublisher.RingStyle(_quotaRing.IsChecked == true, _sweep.IsChecked == true,
                (PetLayer)(_petLayout.SelectedIndex + 1), (int)_petOpacity.Value);
            int zoom = Math.Min(4, 96 / size);
            _render(_previewBuffer, custom, Convert.ToInt32(color.Substring(1), 16), (int)_glowIntensity.Value,
                (int)_glowRadius.Value, ring, speed, (ulong)ticks, motion ? 1 : 0, size, zoom, 4);
            var bitmap = BitmapSource.Create((size + 8) * zoom, size * zoom, 96, 96, PixelFormats.Pbgra32, null, _previewBuffer, (size + 8) * zoom * 4);
            bitmap.Freeze();
            _activityImage.Width = size + 8; _activityImage.Height = size;
            _activityImage.Source = _zoomImage.Source = bitmap;
            _activityHint.Text = motion ? "Working · 85% sample" : "Motion off";
        }

        private BitmapSource WorkingCell(WorkingPlayback mode, int pause, int speed, long ticks)
        {
            if (_cells == null) return null;
            int columns = _columns.SelectedIndex + 1;
            int state = _rowChoices[1].SelectedIndex == 0 ? 0 : 1;
            int row = _rowChoices[state].SelectedIndex - state;
            int length = _counts[state].SelectedIndex;
            int index = IconPublisher.WorkingIndex(mode, pause, speed, ticks, length == 0 ? columns : length);
            return index < 0 ? _cells[_rowChoices[0].SelectedIndex * columns] : _cells[row * columns + index];
        }
    }

    internal static class PreviewMotionPolicy
    {
        internal static bool ShouldRender(bool pageVisible, bool previewEnabled) { return pageVisible && previewEnabled; }
        internal static bool ShouldAnimate(bool animations, bool followWindows, bool windowsAnimations)
        { return animations && (!followWindows || windowsAnimations); }
        internal static int SampleIntervalMilliseconds(int speedPercent)
        { return Math.Max(1, 10000 / Math.Max(1, speedPercent)); }
    }
}
