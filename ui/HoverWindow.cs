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
        private readonly TextBlock _allowance, _percent, _date, _countdown, _active;
        private readonly Border _bar;
        private readonly Ellipse _dot;
        private readonly ScaleTransform _fill = new ScaleTransform(0,1);
        internal readonly FrostBackdrop Frost = new FrostBackdrop(true);

        private static Brush Ink(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r,g,b)); brush.Freeze(); return brush;
        }

        private static TextBlock Line(double size, bool strong)
        {
            var text = new TextBlock { Foreground = strong ? Brushes.White : Ink(203,206,214), FontSize = size,
                FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            Typography.SetNumeralAlignment(text,FontNumeralAlignment.Tabular);
            return text;
        }

        internal UsageStrip()
        {
            Width = 382; Height = 40;
            Children.Add(Frost);
            var row = new Grid { Margin = new Thickness(13,0,12,0) };
            foreach (int width in new[] {133,1,132,1,90})
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width,GridUnitType.Star) });
            for (int i=1;i<=3;i+=2) {
                var rule = new Border { Background = new SolidColorBrush(Color.FromArgb(42,255,255,255)), Margin = new Thickness(0,8,0,8) };
                Grid.SetColumn(rule,i); row.Children.Add(rule);
            }
            var group = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0,0,12,0) };
            var title = new DockPanel();
            _percent = Line(13,true); DockPanel.SetDock(_percent,Dock.Right);
            _allowance = Line(11.5,false); _allowance.Margin = new Thickness(0,0,5,0);
            title.Children.Add(_percent); title.Children.Add(_allowance); group.Children.Add(title);
            _bar = new Border { Background = Ink(112,222,179), CornerRadius = new CornerRadius(2), RenderTransform = _fill };
            group.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(52,255,255,255)),
                CornerRadius = new CornerRadius(2), Height = 4, Margin = new Thickness(0,4,0,2), Child = _bar });
            row.Children.Add(group);
            var reset = new StackPanel { Margin = new Thickness(13,0,5,0), VerticalAlignment = VerticalAlignment.Center };
            reset.Children.Add(_countdown = Line(11,false));
            reset.Children.Add(_date = Line(12.5,true));
            Grid.SetColumn(reset,2); row.Children.Add(reset);
            var active = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            _dot = new Ellipse { Width = 6, Height = 6, Margin = new Thickness(5,0,7,0), VerticalAlignment = VerticalAlignment.Center };
            active.Children.Add(_dot); active.Children.Add(_active = Line(13,true));
            Grid.SetColumn(active,4); row.Children.Add(active);
            Children.Add(row);
            Children.Add(new Border { BorderBrush = new SolidColorBrush(Color.FromArgb(42,255,255,255)), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12), IsHitTestVisible = false });
            SizeChanged += delegate { Clip = new RectangleGeometry(new Rect(0,0,ActualWidth,ActualHeight),12,12); };
        }

        internal void Refresh(int left, long reset, int count, int minutes, bool estimated, int threshold)
        {
            _allowance.Text = minutes == 10080 ? "Weekly limit" : minutes == 300 ? "5-hour limit" : "Allowance";
            _percent.Text = left < 0 ? "–" : (estimated ? "≈" : "") + left + "%";
            _percent.Foreground = left >= 0 && left < threshold ? Ink(255,123,128) : Brushes.White;
            _fill.ScaleX = Math.Max(0,Math.Min(100,left))/100.0;
            _bar.Background = left < threshold ? Ink(255,106,108) : left < 36 ? Ink(245,193,111) : Ink(112,222,179);
            if (reset > 0 && reset < 253402300800L) {
                var local = DateTimeOffset.FromUnixTimeSeconds(reset).ToLocalTime();
                _countdown.Text = "Resets " + AgentPopover.Countdown(reset);
                _date.Text = local.ToString("MMM d, HH:mm",CultureInfo.CurrentCulture);
            } else {
                _countdown.Text = estimated ? "After reset" : "Reset date";
                _date.Text = estimated ? "Estimated" : "Unavailable";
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

        internal static Rectangle StripBounds(Rectangle item, Rectangle screen, Rectangle work, double scale)
        {
            int w = Math.Min(screen.Width,(int)Math.Round(382*scale));
            int h = Math.Min(screen.Height,(int)Math.Round(40*scale));
            int gap = Math.Max(2,(int)Math.Round(5*scale));
            int x = item.Right + gap, y = item.Top + (item.Height-h)/2;
            if (x + w > screen.Right || (item.Left >= work.Right && item.Width < w)) {
                x = Math.Max(screen.Left,screen.Right-w-gap);
                int above = item.Top-h-gap;
                y = above >= work.Top ? above : item.Bottom+gap;
            }
            return new Rectangle(x,Math.Max(screen.Top,Math.Min(y,screen.Bottom-h)),w,h);
        }

        internal void Present(Rectangle item, Rectangle dot, uint dpi, Preferences p, bool glass, bool animate)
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
            } else pos = StripBounds(item,screen,work,scale);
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
                    Usage.Frost.Configure(glass,p.PluginTransparencyPercent,p.PluginBlurRadius,12);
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
