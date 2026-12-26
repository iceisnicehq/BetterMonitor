// Hover-only windows never activate or handle clicks. This keeps the Windows
// taskbar usable even as the allowance strip extends across other icons.
using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Rectangle = System.Drawing.Rectangle;

namespace BetterMonitor
{
    internal sealed class UsageStrip : Grid
    {
        internal const int StripWidth = 246, StripHeight = 36, Radius = 11;
        private readonly TextBlock _allowance, _percent, _date, _countdown, _active;
        private readonly Ellipse _dot;
        private readonly System.Windows.Shapes.Path _gauge;
        private readonly Border _outline;
        private readonly RectangleGeometry _level = new RectangleGeometry();
        private int _lastPercent = Int32.MinValue;
        internal readonly FrostBackdrop Frost = new FrostBackdrop(true);
        internal bool Animate { get; set; }

        private static Brush Ink(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r,g,b)); brush.Freeze(); return brush;
        }

        private static TextBlock Line(double size, bool strong)
        {
            var text = new TextBlock { Foreground = strong ? Brushes.White : Ink(203,206,214), FontSize = size,
                FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.NoWrap,
                TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            Typography.SetNumeralAlignment(text,FontNumeralAlignment.Tabular);
            return text;
        }

        internal UsageStrip()
        {
            Width = StripWidth; Height = StripHeight;
            Children.Add(Frost);
            var row = new Grid { Margin = new Thickness(6,0,8,0) };
            foreach (int width in new[] {83,1,84,1,63})
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width) });
            for (int i=1;i<=3;i+=2) {
                var rule = new Border { Background = new SolidColorBrush(Color.FromArgb(42,255,255,255)), Margin = new Thickness(0,7,0,7) };
                Grid.SetColumn(rule,i); row.Children.Add(rule);
            }
            var group = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var dial = new Grid { Width=32, Height=32 };
            dial.Children.Add(new Ellipse { Width=30, Height=30, StrokeThickness=2, Stroke=Ink(58,61,68) });
            _gauge = new System.Windows.Shapes.Path { StrokeThickness=2, StrokeStartLineCap=PenLineCap.Round,
                StrokeEndLineCap=PenLineCap.Round, Stretch=Stretch.None };
            dial.Children.Add(_gauge);
            _percent = Line(11.5,true);
            dial.Children.Add(new Viewbox { Child=_percent, StretchDirection=StretchDirection.DownOnly, Width=24, Height=16 });
            group.Children.Add(dial);
            _allowance = Line(11.5,false);
            _allowance.TextAlignment = TextAlignment.Left;
            _allowance.LineHeight = 13;
            _allowance.Margin = new Thickness(6,0,0,0);
            group.Children.Add(_allowance);
            row.Children.Add(group);

            var reset = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            reset.Children.Add(_countdown = Line(13,true));
            reset.Children.Add(_date = Line(11.5,false));
            Grid.SetColumn(reset,2); row.Children.Add(reset);
            var active = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            _dot = new Ellipse { Width = 5, Height = 5, Margin = new Thickness(0,0,5,0), VerticalAlignment = VerticalAlignment.Center };
            active.Children.Add(_dot); active.Children.Add(_active = Line(12.5,true));
            var fit = new Viewbox { Child = active, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly,
                Margin = new Thickness(6,0,0,0), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(fit,4); row.Children.Add(fit);
            Children.Add(row);
            Children.Add(new Border { BorderBrush = new SolidColorBrush(Color.FromArgb(55,255,255,255)), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Radius), IsHitTestVisible = false });
            _outline = new Border { BorderThickness=new Thickness(1.25), CornerRadius=new CornerRadius(Radius),
                Clip=_level, IsHitTestVisible=false };
            Children.Add(_outline);
            Clip = new RectangleGeometry(new Rect(0,0,StripWidth,StripHeight),Radius,Radius);
        }

        // Do not sample the old taskbar digits into the glass above them.
        internal void CoverReadings(double width)
        {
            if (width <= 0) { Background = null; Frost.OpacityMask = null; return; }
            Background = Ink(17,18,22);
            var mask = new LinearGradientBrush { StartPoint = new Point(0,0), EndPoint = new Point(1,0) };
            mask.GradientStops.Add(new GradientStop(Colors.Transparent,Math.Min(1,width/StripWidth)));
            mask.GradientStops.Add(new GradientStop(Colors.White,Math.Min(1,(width+24)/StripWidth)));
            mask.Freeze();
            Frost.OpacityMask = mask;
        }

        // Same red, amber and green stops as quota_color in the native renderer.
        private static Brush QuotaBrush(int percent)
        {
            int p = Math.Max(0,Math.Min(100,percent));
            if (p < 50) return Ink((byte)(239+6*p/50),(byte)(68+90*p/50),(byte)(68-57*p/50.0));
            p -= 50;
            return Ink((byte)(245-211*p/50.0),(byte)(158+39*p/50),(byte)(11+83*p/50));
        }

        private void SetQuota(int left)
        {
            if (left == _lastPercent) return;
            var brush = QuotaBrush(left);
            _outline.BorderBrush = _gauge.Stroke = brush;
            double remaining = Math.Max(0,Math.Min(100,left))/100.0;
            // Keep the curved ends fixed, only move the horizontal cutoff.
            var target = new Rect(0,0,StripWidth*remaining,StripHeight);
            var from = _level.Rect;
            _level.BeginAnimation(RectangleGeometry.RectProperty,null);
            _level.Rect = target;
            if (Animate && IsVisible && _lastPercent >= 0 && left >= 0)
                _level.BeginAnimation(RectangleGeometry.RectProperty,new RectAnimation(from,target,TimeSpan.FromMilliseconds(270)) {
                    EasingFunction=new CubicEase { EasingMode=EasingMode.EaseOut }, FillBehavior=FillBehavior.Stop
                });
            _lastPercent = left;
            if (left <= 0) { _gauge.Data = null; return; }
            if (left >= 100) { _gauge.Data = new EllipseGeometry(new Point(16,16),14,14); return; }
            double a = Math.PI * remaining, dx = Math.Sin(a)*14, y = 16 + Math.Cos(a)*14;
            var shape = new StreamGeometry();
            using (var ctx = shape.Open()) {
                ctx.BeginFigure(new Point(16+dx,y),false,false);
                ctx.ArcTo(new Point(16-dx,y),new Size(14,14),0,remaining>.5,SweepDirection.Clockwise,true,false);
            }
            shape.Freeze(); _gauge.Data=shape;
        }

        internal static string Clock(long reset, long now)
        {
            long minutes = (Math.Max(0,reset-now)+59)/60;
            return String.Format(CultureInfo.InvariantCulture,"{0:00}:{1:00}:{2:00}",minutes/1440,minutes/60%24,minutes%60);
        }

        internal void Refresh(int left, long reset, int count, int minutes, bool estimated, int threshold)
        {
            _allowance.Text = (minutes == 10080 ? "Weekly" : minutes == 300 ? "5-hour" : "Usage") + "\nlimit";
            _percent.Text = left < 0 ? "–" : left + "%";
            _percent.Foreground = left >= 0 && left < threshold ? Ink(255,123,128) : Brushes.White;
            SetQuota(left);
            if (reset > 0 && reset < 253402300800L) {
                _countdown.Text = Clock(reset,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                _date.Text = AgentPopover.ResetDate(reset);
            } else {
                _countdown.Text = estimated ? "Estimated" : "Reset";
                _date.Text = estimated ? "After reset" : "Unavailable";
            }
            _dot.Fill = count > 0 ? Ink(112,222,179) : Ink(148,151,160);
            _active.Text = count < 0 ? "– agents" : count == 1 ? "1 agent" : count + " agents";
        }
    }

    internal sealed class HoverWindow : Window
    {
        internal readonly HardwareCard Hardware;
        internal readonly UsageStrip Usage;
        private readonly RectangleGeometry _reveal = new RectangleGeometry();
        private readonly TranslateTransform _slide = new TranslateTransform();
        private readonly ScaleTransform _zoom = new ScaleTransform();
        private readonly Grid _panel;
        private int _turn;
        private Rectangle _position;
        internal bool Showing { get; private set; }

        internal HoverWindow(bool hardware)
        {
            Title = hardware ? "BetterMonitor hardware" : "BetterMonitor usage";
            WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true;
            WindowStartupLocation = WindowStartupLocation.Manual; ShowInTaskbar = false; ShowActivated = false;
            Topmost = true; Focusable = false; IsHitTestVisible = false; UseLayoutRounding = true;
            Background = Brushes.Transparent; FontFamily = new FontFamily("Segoe UI");
            _panel = new Grid { Clip = _reveal };
            var motion = new TransformGroup(); motion.Children.Add(_zoom); motion.Children.Add(_slide);
            _panel.RenderTransform = motion;
            if (hardware) _panel.Children.Add(Hardware = new HardwareCard());
            else _panel.Children.Add(Usage = new UsageStrip());
            Content = _panel;
            SourceInitialized += delegate {
                var handle = new WindowInteropHelper(this).Handle;
                SetWindowLong(handle,-20,GetWindowLong(handle,-20) | 0x08000000 | 0x80 | 0x20);
            };
        }

        internal static Rectangle StripBounds(Rectangle item, int stripLeft, Rectangle screen, Rectangle work, double scale)
        {
            int w = Math.Min(screen.Width,(int)Math.Round(UsageStrip.StripWidth*scale));
            int h = Math.Min(screen.Height,(int)Math.Round(UsageStrip.StripHeight*scale));
            int gap = Math.Max(2,(int)Math.Round(5*scale));
            // The ring and the two readings normally share one item. Keep
            // the ring visible and use the space occupied by the readings.
            int x = stripLeft >= item.Left && stripLeft < item.Right ? stripLeft : item.Right + gap;
            int y = item.Top + (item.Height-h)/2;
            if (x + w > screen.Right || (item.Left >= work.Right && item.Width < w)) {
                x = Math.Max(screen.Left,screen.Right-w-gap);
                int above = item.Top-h-gap;
                y = above >= work.Top ? above : item.Bottom+gap;
            }
            return new Rectangle(x,Math.Max(screen.Top,Math.Min(y,screen.Bottom-h)),w,h);
        }

        internal void Present(Rectangle item, Rectangle dot, uint dpi, Preferences p, bool glass, bool animate, int stripLeft = Int32.MinValue)
        {
            var display = System.Windows.Forms.Screen.FromRectangle(item);
            var screen = display.Bounds; var work = display.WorkingArea;
            double scale = Math.Max(.75,dpi/96.0);
            Rectangle pos;
            if (Hardware != null) {
                Hardware.Measure(new Size(356,Double.PositiveInfinity));
                int w = (int)Math.Round(356*scale), h = (int)Math.Ceiling(Hardware.DesiredSize.Height*scale);
                var gap = (int)Math.Round(7*scale);
                pos = PluginHost.ComputePopupBounds(item.Left,item.Top,item.Right,item.Bottom,work,w,h,gap);
                if (!dot.IsEmpty && pos.IntersectsWith(dot)) pos = PluginHost.SideBounds(pos,dot,work,gap);
            } else pos = StripBounds(item,stripLeft,screen,work,scale);
            if (pos == _position && Showing) return;
            bool resume = IsVisible && pos == _position;
            if (IsVisible && !resume) Hide();
            _position = pos;
            Width = pos.Width/scale; Height = pos.Height/scale;
            Left = pos.Left/scale; Top = pos.Top/scale;
            _panel.RenderTransformOrigin = Hardware == null ? new Point(0,.5) :
                new Point(Math.Max(0,Math.Min(1,(item.Left + item.Width*.5-pos.Left)/pos.Width)), pos.Top < item.Top ? 1 : 0);
            var hwnd = new WindowInteropHelper(this).EnsureHandle();
            if (!resume) {
                var bitmap = glass ? FrostSnapshot.Capture(pos.Left,pos.Top,pos.Width,pos.Height) : null;
                if (Hardware != null) Hardware.Backdrop(p,bitmap,animate);
                else {
                    Usage.CoverReadings(pos.IntersectsWith(item) ? (item.Right-pos.Left)/scale : 0);
                    Usage.Frost.Configure(glass,p.PluginTransparencyPercent,p.PluginBlurRadius,UsageStrip.Radius);
                    Usage.Frost.SetSnapshot(bitmap); Usage.Frost.Reveal(animate);
                }
            }
            ++_turn; Showing = true;
            Motion(true,resume,animate);
            if (!IsVisible) Show();
            SetWindowPos(hwnd,new IntPtr(-1),pos.Left,pos.Top,pos.Width,pos.Height,0x0250);
        }

        private static DoubleAnimation Move(double from,double to,int milliseconds)
        {
            return new DoubleAnimation(from,to,TimeSpan.FromMilliseconds(milliseconds)) {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
        }

        private void Motion(bool opening, bool resume, bool animate)
        {
            int ticket = _turn;
            int ms = !animate ? 0 : opening ? 235 : 155;
            bool strip = Usage != null;
            var full = new Rect(0,0,Width,Height);
            var edge = strip ? new Rect(0,0,Math.Min(12,Width),Height) : full;
            var from = resume ? _reveal.Rect : opening ? edge : full;
            _reveal.BeginAnimation(RectangleGeometry.RectProperty,new RectAnimation(from,opening ? full : edge,TimeSpan.FromMilliseconds(ms)) {
                EasingFunction = new CubicEase { EasingMode = opening ? EasingMode.EaseOut : EasingMode.EaseInOut }
            });
            if (!strip) {
                double offset = _panel.RenderTransformOrigin.Y > 0 ? 9 : -9;
                _slide.BeginAnimation(TranslateTransform.YProperty,Move(resume ? _slide.Y : offset,opening ? 0 : offset,ms));
                _zoom.BeginAnimation(ScaleTransform.ScaleXProperty,Move(resume ? _zoom.ScaleX : .96,opening ? 1 : .96,ms));
                _zoom.BeginAnimation(ScaleTransform.ScaleYProperty,Move(resume ? _zoom.ScaleY : .95,opening ? 1 : .95,ms));
            }
            var fade = Move(resume ? Opacity : opening ? 0 : 1,opening ? 1 : 0,opening ? ms*2/3 : ms);
            if (!opening) fade.Completed += delegate {
                if (ticket != _turn || Showing) return;
                Hide();
                if (Hardware != null) Hardware.Clear(); else Usage.Frost.ClearSnapshot();
            };
            BeginAnimation(OpacityProperty,fade);
        }

        internal void Dismiss(bool animate)
        {
            if (!Showing) return;
            ++_turn; Showing = false;
            Motion(false,true,animate);
        }

        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd,int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd,int index,int value);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
    }
}
