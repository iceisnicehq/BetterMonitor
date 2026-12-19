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
        private byte[][] _workingFrames;
        private readonly byte[] _sheetPixels = new byte[64 * 64 * 4];
        private readonly byte[] _previewBuffer = new byte[96 * 96 * 4];
        private readonly Stopwatch _previewClock = new Stopwatch();
        private readonly DispatcherTimer _activityTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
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
            int radius, int ring, int speed, ulong ticks, int animated, int size, int zoom);

        private void AddActivityPreview(Panel panel)
        {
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
            _iconToggle.Checked += delegate {
                if (_module == IntPtr.Zero) {
                    var folder = new FileInfo(typeof(PluginOptions).Assembly.Location).Directory;
                    // Packaged helper lives under plugins/BetterMonitor. Local builds put plugins beside the EXE.
                    string plugins = folder.Name.Equals("BetterMonitor", StringComparison.OrdinalIgnoreCase) && folder.Parent != null
                        ? folder.Parent.FullName : Path.Combine(folder.FullName, "plugins");
                    _module = LoadLibraryEx(Path.Combine(plugins, "BetterMonitorAgents.dll"), IntPtr.Zero, 0x800);
                    var address = _module == IntPtr.Zero ? IntPtr.Zero : GetProcAddress(_module, "BMPreviewV1");
                    if (address != IntPtr.Zero)
                        _render = (PreviewFrame)Marshal.GetDelegateForFunctionPointer(address, typeof(PreviewFrame));
                }
                if (_render == null) { _activityHint.Text = "Update the plugin DLL"; return; }
                _previewClock.Restart(); DrawActivity(); _activityTimer.Start();
            };
            _iconToggle.Unchecked += delegate { _activityTimer.Stop(); _workingFrames = null; };
            Closed += delegate {
                _activityTimer.Stop();
                _render = null;
                if (_module != IntPtr.Zero) { FreeLibrary(_module); _module = IntPtr.Zero; }
            };
        }

        private void DrawActivity()
        {
            if (_render == null || WindowState == WindowState.Minimized) return;
            string color = _glowColor.Text.Trim();
            if (!Preferences.IsValidGlowColor(color)) { _activityHint.Text = "Enter #RRGGBB"; return; }
            int size;
            if (!Int32.TryParse(_iconSize.Text, out size) || size < 12 || size > 64) size = 32;
            bool motion = _animations.IsChecked == true && (_followWindows.IsChecked != true || SystemParameters.ClientAreaAnimation);
            long ticks = motion ? _previewClock.ElapsedMilliseconds : 0;
            int speed = (int)_iconSpeed.Value;
            byte[] custom = null;
            if (_sheetMode.IsChecked == true) {
                var cell = (motion ? _samples[1].Source : FirstWorkingCell()) as BitmapSource;
                if (cell != null) { cell.CopyPixels(_sheetPixels, 256, 0); custom = _sheetPixels; }
            } else if (_workingFrames != null) {
                custom = _workingFrames[(int)(ticks * speed / 10000 % _workingFrames.Length)];
            }
            int ring = _quotaRing.IsChecked == true ? (_sweep.IsChecked == true ? 1 : 2) : 0;
            int zoom = Math.Min(4, 96 / size);
            _render(_previewBuffer, custom, Convert.ToInt32(color.Substring(1), 16), (int)_glowIntensity.Value,
                (int)_glowRadius.Value, ring, speed, (ulong)ticks, motion ? 1 : 0, size, zoom);
            var bitmap = BitmapSource.Create(size * zoom, size * zoom, 96, 96, PixelFormats.Pbgra32, null, _previewBuffer, size * zoom * 4);
            bitmap.Freeze();
            _activityImage.Width = _activityImage.Height = size;
            _activityImage.Source = _zoomImage.Source = bitmap;
            _activityHint.Text = motion ? "Working · 85% sample" : "Motion off";
        }

        private ImageSource FirstWorkingCell()
        {
            if (_cells == null) return null;
            int row = _rowChoices[1].SelectedIndex == 0 ? _rowChoices[0].SelectedIndex : _rowChoices[1].SelectedIndex - 1;
            return _cells[row * (_columns.SelectedIndex + 1)];
        }
    }
}
