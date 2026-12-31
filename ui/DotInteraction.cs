using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Rectangle = System.Drawing.Rectangle;

namespace BetterMonitor
{
    internal sealed partial class DotPanel
    {
        internal readonly Rectangle[] TaskbarAreas = new Rectangle[TaskbarTargets.Count];
        internal Rectangle StatisticsArea { get; set; }
        internal bool WarmOnHover { get; set; }
        internal int KeepReadySeconds { get; set; }
        private readonly DispatcherTimer _hoverWarm = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
        private readonly DispatcherTimer _outside = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(20) };
        private bool _buttonDown, _preloading;
        private Window _flight;
        private Image _departing, _arriving;
        private ScaleTransform _flightSize;
        private TranslateTransform _flightPosition;

        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        private static bool PointerDown()
        {
            return GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0 || GetAsyncKeyState(4) < 0;
        }

        private void InstallInteraction()
        {
            WarmOnHover = true;
            KeepReadySeconds = 15;
            _expand.MouseEnter += ConsiderWarming;
            _expand.MouseLeave += delegate { _hoverWarm.Stop(); };
            _pet.MouseEnter += ConsiderWarming;
            _pet.MouseLeave += delegate { _hoverWarm.Stop(); };
            _hoverWarm.Tick += delegate {
                _hoverWarm.Stop();
                if (Open && !_expanded && !_disposed && WarmOnHover && !_inAction && _intent == null &&
                    !_error && (!_loaded || _sleeping) && (_expand.IsMouseOver || _pet.IsMouseOver)) {
                    _preloading = true;
                    EnsureSurface();
                }
            };
            // A topmost window can remain inactive if the taskbar was in a
            // different process. Check pointer presses only while it is open.
            _outside.Tick += delegate {
                bool down = PointerDown();
                if (down && !_buttonDown && Open) PointerPressed(System.Windows.Forms.Cursor.Position);
                _buttonDown = down;
            };
            Activated += delegate { if (_wantComposerFocus) FocusComposer(); };
            PreviewKeyDown += delegate { _wantComposerFocus = false; };
            PreviewMouseDown += delegate {
                _wantComposerFocus = false;
                if (ShowUsage && !_usage.IsMouseOver) ToggleUsage();
            };
            Deactivated += delegate {
                _wantComposerFocus = false;
                if (!Open || _disposed || _permissionPending || _lifetime.ElapsedMilliseconds - _openedAt < 100) return;
                var point = System.Windows.Forms.Cursor.Position;
                if (IsTriggerOrStatistics(point)) return;
                if (!Bounds.Contains(point) || !PointerDown()) Dismiss();
            };
        }

        private bool IsTriggerOrStatistics(System.Drawing.Point point)
        {
            if (_anchor.Contains(point) || (ShowUsage && StatisticsArea.Contains(point))) return true;
            foreach (var item in TaskbarAreas) if (item.Contains(point)) return true;
            return false;
        }

        private void PointerPressed(System.Drawing.Point point)
        {
            if (IsTriggerOrStatistics(point)) return;
            if (!Bounds.Contains(point)) Dismiss();
            else if (ShowUsage && !_usage.IsMouseOver) ToggleUsage();
        }

        private void ConsiderWarming(object sender, MouseEventArgs e)
        {
            if (!Open || _expanded || !WarmOnHover) return;
            if (_loaded && !_sleeping) {
                _lastUse = _lifetime.ElapsedMilliseconds;
                return;
            }
            _hoverWarm.Stop(); _hoverWarm.Start();
        }

        private void PrepareFlight()
        {
            var images = new Grid { Width = 75, Height = 81, VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Left, RenderTransformOrigin = new Point(.5,.5) };
            _departing = new Image { Stretch = Stretch.Uniform };
            _arriving = new Image { Stretch = Stretch.Uniform };
            images.Children.Add(_departing); images.Children.Add(_arriving);
            var transforms = new TransformGroup();
            transforms.Children.Add(_flightSize = new ScaleTransform());
            transforms.Children.Add(_flightPosition = new TranslateTransform());
            images.RenderTransform = transforms;
            var stage = new Grid { IsHitTestVisible = false };
            stage.Children.Add(images);
            _flight = new Window {
                Title = "BetterMonitor transition", WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false,
                AllowsTransparency = true, Background = Brushes.Transparent, WindowStartupLocation = WindowStartupLocation.Manual,
                Focusable = false, IsHitTestVisible = false, ResizeMode = ResizeMode.NoResize, Topmost = true, Content = stage
            };
            _flight.SourceInitialized += delegate {
                IntPtr handle = new WindowInteropHelper(_flight).Handle;
                SetWindowLong(handle,-20,GetWindowLong(handle,-20) | 0x08000000 | 0x80 | 0x20);
            };
        }

        private void MovePet(bool opening)
        {
            if (_flight != null) _flight.Hide();
            _pet.Opacity = 1;
            if (!_animate || _showSite || _permissionPending || _pet.Source == null || _anchor.Height < 3) return;
            if (_flight == null) PrepareFlight();
            var small = new Point(_origin.Left + _origin.Width/2.0,_origin.Top + _origin.Height/2.0);
            var big = new Point(Bounds.Left+Bounds.Width/2.0,Bounds.Top+(_expanded ? 86 : 48.5)*_dpi);
            var start = opening ? small : big;
            var end = opening ? big : small;
            int x = (int)Math.Floor(Math.Min(start.X,end.X)-43*_dpi);
            int y = (int)Math.Floor(Math.Min(start.Y,end.Y)-53*_dpi);
            int w = (int)Math.Ceiling(Math.Abs(start.X-end.X)+86*_dpi);
            int h = (int)Math.Ceiling(Math.Abs(start.Y-end.Y)+106*_dpi);
            _flight.Left = x/_dpi; _flight.Top = y/_dpi; _flight.Width = w/_dpi; _flight.Height = h/_dpi;
            var taskbar = _localIcon ?? _pet.Source;
            _departing.Source = opening ? taskbar : _pet.Source;
            _arriving.Source = opening ? _pet.Source : taskbar;
            _pet.Opacity = 0;
            int ms = opening ? 305 : 215, generation = _generation;
            double smallSize = Math.Max(.14,Math.Min(.59,_anchor.Height/(_dpi*92)));
            double largeSize = _expanded ? .73 : 1;
            var curve = new CubicEase { EasingMode = opening ? EasingMode.EaseOut : EasingMode.EaseInOut };
            var vertical = new DoubleAnimation((start.Y-y)/_dpi-40.5,(end.Y-y)/_dpi-40.5,TimeSpan.FromMilliseconds(ms)) {
                EasingFunction = opening ? (IEasingFunction)new BackEase { Amplitude = .52, EasingMode = EasingMode.EaseOut } : curve
            };
            vertical.Completed += delegate {
                if (_disposed || generation != _generation) return;
                _pet.Opacity = 1; _flight.Hide();
                _departing.Source = _arriving.Source = null;
            };
            _flightPosition.BeginAnimation(TranslateTransform.YProperty,vertical);
            _flightPosition.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation((start.X-x)/_dpi-37.5,(end.X-x)/_dpi-37.5,TimeSpan.FromMilliseconds(ms)) { EasingFunction = curve });
            var size = new DoubleAnimation(opening ? smallSize : largeSize,opening ? largeSize : smallSize,
                TimeSpan.FromMilliseconds(ms)) { EasingFunction = curve };
            _flightSize.BeginAnimation(ScaleTransform.ScaleXProperty,size);
            _flightSize.BeginAnimation(ScaleTransform.ScaleYProperty,size);
            Tween(_departing,OpacityProperty,1,0,ms);
            Tween(_arriving,OpacityProperty,0,1,ms);
            _flight.Show();
            SetWindowPos(new WindowInteropHelper(_flight).Handle,new IntPtr(-1),x,y,w,h,0x0250);
        }
    }
}
