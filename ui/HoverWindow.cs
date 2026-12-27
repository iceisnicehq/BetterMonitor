// Hover-only windows never activate or handle clicks. This keeps the Windows
// taskbar usable even as the allowance strip extends across other icons.
using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Rectangle = System.Drawing.Rectangle;

namespace BetterMonitor
{
    // The host keeps drawing the numbers and spinner. During hover the
    // moving stroke and both layers of the current pet share one geometry.
    internal sealed class UsageStrip : Grid
    {
        internal const int Tail = 94, NewsWidth = 144, MinimumHeight = 36, DepthHeadroom = 3;
        private const double Stroke = 1.5;
        private readonly TextBlock _date, _countdown;
        private readonly Grid _news;
        private readonly TextBlock _headline, _credit;
        private Popup _creditPopup;
        private readonly StackPanel _personal;
        internal ResetNotice Notice { get; private set; }
        internal int TailWidth { get { return Tail + (Notice==null ? 0 : NewsWidth); } }
        private readonly Border _divider;
        private readonly Grid _tail, _ink = new Grid();
        private readonly Border _backPet = new Border(), _frontPet = new Border();
        private readonly Ellipse _call = new Ellipse { Width=5, Height=5, HorizontalAlignment=HorizontalAlignment.Left,
            VerticalAlignment=VerticalAlignment.Top, Fill=Ink(48,224,112), Stroke=Ink(16,16,20), StrokeThickness=1, Visibility=Visibility.Collapsed };
        private readonly ImageBrush _portrait = new ImageBrush { ViewportUnits=BrushMappingMode.Absolute, Stretch=Stretch.Fill };
        private WriteableBitmap _image;
        private byte[] _pixels;
        private Rect _petStart, _petEnd;
        private bool _layoutChanged;
        private PetLayer _petLayout;
        private int _petGap;
        internal bool HasPet { get; private set; }
        private readonly System.Windows.Shapes.Path _outline, _bloom;
        private readonly RectangleGeometry _shape = new RectangleGeometry { RadiusY=128 };
        private readonly RectangleGeometry _level = new RectangleGeometry();
        private int _lastPercent = Int32.MinValue;
        private bool _pulse, _running;
        private Rect _closed, _expanded;
        internal readonly FrostBackdrop Frost = new FrostBackdrop(true);
        internal bool Animate { get; set; }
        internal bool Attached { get; private set; }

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
            // A shared animated geometry keeps the glass, rail and color in
            // registration without laying out the native readings every frame.
            var body = new Grid { Clip = _shape };
            body.Children.Add(Frost);
            _frontPet.Background=_backPet.Background=_portrait;
            _frontPet.Visibility=_backPet.Visibility=Visibility.Collapsed;
            body.Children.Add(_backPet);
            _tail = new Grid { HorizontalAlignment = HorizontalAlignment.Right, Width = Tail };
            _divider = new Border { Width=1, HorizontalAlignment=HorizontalAlignment.Left,
                Background=new SolidColorBrush(Color.FromArgb(52,255,255,255)), Margin=new Thickness(1,7,0,7) };
            _tail.Children.Add(_divider);
            // Align the visible Segoe UI digits with the two native rows.
            _personal = new StackPanel { VerticalAlignment=VerticalAlignment.Center, HorizontalAlignment=HorizontalAlignment.Left,
                Width=Tail-8, Margin=new Thickness(2,0,0,4) };
            _personal.Children.Add(_countdown = Line(13,true));
            _personal.Children.Add(_date = Line(11.5,false));
            _tail.Children.Add(_personal);
            _news = new Grid { HorizontalAlignment=HorizontalAlignment.Right, Width=NewsWidth, Visibility=Visibility.Collapsed };
            _news.Children.Add(new Border { Width=1, HorizontalAlignment=HorizontalAlignment.Left,
                Background=_divider.Background, Margin=new Thickness(0,7,0,7) });
            var details=new StackPanel { VerticalAlignment=VerticalAlignment.Center, Margin=new Thickness(3,0,8,3) };
            _headline=Line(12,true);
            _credit=CreditLabel();
            details.Children.Add(_headline); details.Children.Add(_credit);
            _news.Children.Add(details);
            _tail.Children.Add(_news);
            body.Children.Add(_tail);
            Children.Add(body);
            _ink.Children.Add(new System.Windows.Shapes.Path { Data=_shape, StrokeThickness=Stroke,
                Stroke=new SolidColorBrush(Color.FromArgb(72,196,203,218)) });
            _bloom = new System.Windows.Shapes.Path { Data=_shape, StrokeThickness=4,
                Effect=new System.Windows.Media.Effects.BlurEffect { Radius=4, RenderingBias=System.Windows.Media.Effects.RenderingBias.Performance },
                Opacity=0 };
            _outline = new System.Windows.Shapes.Path { Data=_shape, StrokeThickness=Stroke, Clip=_level };
            _ink.Children.Add(_outline);
            Children.Add(_bloom); Children.Add(_ink); Children.Add(_frontPet); Children.Add(_call);
            IsVisibleChanged += delegate { Pulse(); };
            SetLayout(Tail,MinimumHeight,Rect.Empty);
        }

        internal void SetNotice(ResetNotice notice)
        {
            if (ReferenceEquals(Notice,notice)) return;
            if (notice==null) ShowCreditLink(false);
            Notice=notice;
            _tail.Width=TailWidth;
            _news.Visibility=notice==null ? Visibility.Collapsed : Visibility.Visible;
            _headline.Text=notice==null ? "" : notice.Caption;
            _headline.Foreground=notice!=null && notice.Tentative ? Ink(247,205,134) : Ink(142,229,199);
        }

        private static TextBlock CreditLabel()
        {
            var label=Line(11,false);
            label.HorizontalAlignment=HorizontalAlignment.Center;
            label.Inlines.Add(ResetLinks.Credit());
            return label;
        }

        // Keep the entire layered strip click-through at all times. Only
        // the attribution gets a link-sized, non-activating input surface
        // once the animation has finished. The original label animates out.
        internal void ShowCreditLink(bool show)
        {
            if (!show || Notice==null || !_credit.IsVisible) {
                _credit.Opacity=1;
                if (_creditPopup!=null) _creditPopup.IsOpen=false;
                return;
            }
            if (_creditPopup==null) {
                var label=CreditLabel();
                label.Background=new SolidColorBrush(Color.FromArgb(1,0,0,0));
                _creditPopup=new Popup { PlacementTarget=_credit, Placement=PlacementMode.Relative,
                    Child=label, StaysOpen=true, AllowsTransparency=true, Focusable=false };
                _creditPopup.Opened+=delegate { if (_creditPopup.IsOpen) _credit.Opacity=0; };
                _creditPopup.Closed+=delegate { _credit.Opacity=1; };
            }
            _creditPopup.IsOpen=true;
        }

        internal void SetLayout(double width, double height, Rect ring, double headroom = 0)
        {
            Width=width; Height=height; _layoutChanged=true;
            // The extra pixels are above the capsule. Its visible body stays
            // centered on the two native readings, even in Depth mode.
            _expanded = new Rect(Stroke/2,Stroke/2+headroom,width-Stroke,height-Stroke-headroom);
            _tail.Margin = new Thickness(0,headroom,0,0);
            Attached = !ring.IsEmpty;
            _closed = Attached ? ring : new Rect(Stroke/2,Stroke/2,height-Stroke,height-Stroke);
            if (Attached) _closed.Inflate(-Stroke/2,-Stroke/2);
            _shape.BeginAnimation(RectangleGeometry.RectProperty,null);
            _shape.BeginAnimation(RectangleGeometry.RadiusXProperty,null);
            _shape.Rect=_expanded; _shape.RadiusX=_expanded.Height/2;
            _divider.Visibility=Attached ? Visibility.Visible : Visibility.Collapsed;
            // Keep the native readings live, even at zero transparency.
            // Only the new area behind the reset date needs a glass backdrop.
            if (Attached) {
                double seam = Math.Max(0,width-TailWidth);
                var mask = new LinearGradientBrush { StartPoint=new Point(0,0), EndPoint=new Point(1,0) };
                mask.GradientStops.Add(new GradientStop(Colors.Transparent,seam/width));
                mask.GradientStops.Add(new GradientStop(Colors.White,(seam+5)/width));
                mask.Freeze(); Frost.OpacityMask=mask;
            } else Frost.OpacityMask=null;
            SetLevel(false);
        }

        // The GIF clock keeps running in IconPublisher. Reuse its current
        // premultiplied frame, and split the image at the same depth as the
        // native renderer so the upper silhouette can pass over the stroke.
        internal void SetPet(byte[] pixels, PetLayer layout, int opacity, int gap, bool calling)
        {
            bool available = Attached && pixels != null && pixels.Length==64*64*4;
            if (available != HasPet || _petLayout != layout || _petGap != gap || _layoutChanged) {
                HasPet=available; _petLayout=layout; _petGap=gap; _layoutChanged=false;
                double cx=_closed.Left+_closed.Width/2, cy=_closed.Top+_closed.Height/2;
                double native=(_closed.Width+Stroke)/.91;
                bool fit = layout==PetLayer.FitInside;
                if (fit) native *= .536;
                // Let the portrait fill the extra space for ears without
                // stretching it or growing into the native percentage.
                double extra=Height-(_expanded.Height+Stroke);
                double size=fit ? native : Math.Min(Math.Min(Height,2*cx+extra),Math.Min(native*1.22+extra,native+2*gap));
                _petStart=new Rect(cx-native/2,cy-native/2,native,native);
                _petEnd=new Rect(cx-size/2,(Height-size)/2,size,size);
                _portrait.BeginAnimation(TileBrush.ViewportProperty,null);
                _portrait.Viewport=_petEnd;
                bool depth=available && layout==PetLayer.Depth;
                double split = depth ? Math.Round(cy-native*.13) : layout==PetLayer.PetInFront ? Height : 0;
                _frontPet.Clip = new RectangleGeometry(new Rect(0,0,Width,split));
                _backPet.Clip = new RectangleGeometry(new Rect(0,split,Width,Height-split));
                _frontPet.Visibility=_backPet.Visibility=available ? Visibility.Visible : Visibility.Collapsed;
                _call.Margin=new Thickness(cx+size*.34-2.5,Height/2-size*.34-2.5,0,0);
            }
            _call.Visibility=available && calling ? Visibility.Visible : Visibility.Collapsed;
            _ink.Opacity=available ? Math.Max(.1,Math.Min(1,opacity/100d)) : 1;
            if (available && pixels!=_pixels) {
                if (_image==null) {
                    _image=new WriteableBitmap(64,64,96,96,PixelFormats.Pbgra32,null);
                    _portrait.ImageSource=_image;
                }
                _image.WritePixels(new Int32Rect(0,0,64,64),pixels,256,0);
            }
            _pixels=available ? pixels : null;
        }

        internal void Morph(bool opening, bool resume, int milliseconds)
        {
            var from = resume ? _shape.Rect : opening ? _closed : _expanded;
            var target = opening ? _expanded : _closed;
            var imageFrom=resume ? _portrait.Viewport : opening ? _petStart : _petEnd;
            var imageTo=opening ? _petEnd : _petStart;
            var levelFrom=resume ? _level.Rect : AllowanceClip(opening);
            var levelTo=AllowanceClip(!opening);
            _level.BeginAnimation(RectangleGeometry.RectProperty,null);
            _level.Rect=milliseconds>0 ? levelFrom : levelTo;
            _shape.BeginAnimation(RectangleGeometry.RectProperty,null);
            _shape.BeginAnimation(RectangleGeometry.RadiusXProperty,null);
            _portrait.BeginAnimation(TileBrush.ViewportProperty,null);
            // The first presented frame precedes the first animation tick.
            // Make its base value the starting position to avoid a full-width flash.
            _shape.Rect=milliseconds>0 ? from : target;
            _shape.RadiusX=_shape.Rect.Height/2;
            if (HasPet) _portrait.Viewport=milliseconds>0 ? imageFrom : imageTo;
            if (Notice!=null) {
                double opacity=opening && !resume ? 0 : _news.Opacity;
                _news.BeginAnimation(OpacityProperty,null);
                _news.Opacity=milliseconds>0 ? opacity : opening ? 1 : 0;
                if (milliseconds>0)
                    _news.BeginAnimation(OpacityProperty,new DoubleAnimation(opacity,opening ? 1 : 0,
                        TimeSpan.FromMilliseconds(milliseconds*(opening ? .55 : .4))) {
                        BeginTime=TimeSpan.FromMilliseconds(opening && !resume ? milliseconds*.35 : 0) });
            }
            if (milliseconds <= 0) return;
            var ease = new CubicEase { EasingMode=opening ? EasingMode.EaseOut : EasingMode.EaseInOut };
            var duration = TimeSpan.FromMilliseconds(milliseconds);
            _shape.BeginAnimation(RectangleGeometry.RectProperty,
                new RectAnimation(from,target,duration) { EasingFunction=ease });
            // Keep the caps circular, even while the height is changing.
            _shape.BeginAnimation(RectangleGeometry.RadiusXProperty,
                new DoubleAnimation(from.Height/2,target.Height/2,duration) { EasingFunction=ease });
            _level.BeginAnimation(RectangleGeometry.RectProperty,
                new RectAnimation(levelFrom,levelTo,duration) { EasingFunction=ease });
            if (HasPet) _portrait.BeginAnimation(TileBrush.ViewportProperty,
                new RectAnimation(imageFrom,imageTo,duration) { EasingFunction=ease });
        }

        private void Pulse()
        {
            bool on = IsVisible && _running && Animate;
            if (_pulse == on) return;
            _pulse=on;
            // Animate the rim, never the text or the pet. WPF stops both
            // clocks on close, on idle, and when reduced motion is enabled.
            _bloom.BeginAnimation(OpacityProperty,on ? Breath(.025,.61) : null);
            _outline.BeginAnimation(OpacityProperty,on ? Breath(.74,1) : null);
        }

        private static DoubleAnimation Breath(double dim,double bright)
        {
            return new DoubleAnimation(dim,bright,TimeSpan.FromMilliseconds(900)) {
                AutoReverse=true, RepeatBehavior=RepeatBehavior.Forever,
                EasingFunction=new SineEase { EasingMode=EasingMode.EaseInOut }
            };
        }

        // Same red, amber and green stops as quota_color in the native renderer.
        private static Brush QuotaBrush(int percent)
        {
            int p = Math.Max(0,Math.Min(100,percent));
            if (p < 50) return Ink((byte)(239+6*p/50),(byte)(68+90*p/50),(byte)(68-57*p/50.0));
            p -= 50;
            return Ink((byte)(245-211*p/50.0),(byte)(158+39*p/50),(byte)(11+83*p/50));
        }

        // At rest TrafficMonitor drains the arc toward six o'clock. Match
        // its chord on the first frame and rotate the cutoff into a left-to-
        // right fill as the pill extends, without a flash of full allowance.
        private Rect AllowanceClip(bool closed)
        {
            double remaining = Math.Max(0,Math.Min(100,_lastPercent))/100.0;
            if (!closed || !Attached || remaining==0 || remaining==1)
                return new Rect(0,0,Width*remaining,Height);
            double center=_closed.Top+_closed.Height/2;
            double top=center+(_closed.Height/2)*Math.Cos(Math.PI*remaining);
            return new Rect(0,top,_closed.Right+Stroke/2,Height-top);
        }

        private void SetLevel(bool smooth)
        {
            var target = AllowanceClip(false);
            var from = _level.Rect;
            _level.BeginAnimation(RectangleGeometry.RectProperty,null);
            _level.Rect = smooth ? from : target;
            if (smooth) _level.BeginAnimation(RectangleGeometry.RectProperty,
                new RectAnimation(from,target,TimeSpan.FromMilliseconds(270)) {
                    EasingFunction=new CubicEase { EasingMode=EasingMode.EaseOut }
                });
        }

        internal static string Clock(long reset, long now)
        {
            long minutes = (Math.Max(0,reset-now)+59)/60;
            return String.Format(CultureInfo.InvariantCulture,"{0:00}:{1:00}:{2:00}",minutes/1440,minutes/60%24,minutes%60);
        }

        internal void Refresh(int left, long reset, int count, bool estimated, bool animate)
        {
            Animate = animate;
            if (left != _lastPercent) {
                bool smooth=Animate && IsVisible && _lastPercent>=0 && left>=0;
                _lastPercent=left;
                _outline.Stroke=QuotaBrush(left);
                _bloom.Stroke=left>0 ? _outline.Stroke : Ink(186,194,212);
                // The whole pill breathes. Only the sharp quota stroke drains.
                SetLevel(smooth);
            }
            if (reset > 0 && reset < 253402300800L) {
                _countdown.Text = Clock(reset,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                _date.Text = AgentPopover.ResetDate(reset);
            } else {
                _countdown.Text = estimated ? "Estimated" : "Reset";
                _date.Text = estimated ? "After reset" : "Unavailable";
            }
            _running = count > 0;
            Pulse();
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
        private Rectangle _position, _ring;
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
            if (Usage!=null) IsVisibleChanged+=delegate { if (!IsVisible) Usage.ShowCreditLink(false); };
            SourceInitialized += delegate {
                var handle = new WindowInteropHelper(this).Handle;
                SetWindowLong(handle,-20,GetWindowLong(handle,-20) | 0x08000000 | 0x80 | 0x20);
            };
        }

        internal static Rectangle StripBounds(Rectangle item, Rectangle ring, Rectangle screen, Rectangle work, double scale)
        {
            return StripPlacement(item,ring,screen,work,scale,UsageStrip.Tail);
        }

        internal static Rectangle StripPlacement(Rectangle item, Rectangle ring, Rectangle screen, Rectangle work, double scale, int tailWidth)
        {
            int tail = Math.Min(screen.Width,(int)Math.Round(tailWidth*scale));
            int gap = Math.Max(2,(int)Math.Round(5*scale));
            int min = (int)Math.Round(UsageStrip.MinimumHeight*scale);
            int h = Math.Max(min,Math.Min(item.Height+(int)Math.Round(4*scale),(int)Math.Round(48*scale)));
            h = Math.Min(screen.Height,Math.Max(h,ring.Height+(int)Math.Round(4*scale)));
            bool dock = !ring.IsEmpty && item.Contains(ring);
            int x = dock ? Math.Max(item.Left,ring.Left + (ring.Width-h)/2) : item.Right+gap;
            int w = dock ? item.Right+tail-x : tail;
            int y = item.Top + (item.Height-h)/2;
            if (x + w > screen.Right || x < screen.Left || (item.Left >= work.Right && item.Width < w)) {
                // In the last few pixels of a tray, leave the original ring
                // intact and show just the reset above or below the item.
                w = tail; h = Math.Min(screen.Height,min);
                x = Math.Max(screen.Left,Math.Min(screen.Right-w-gap,item.Right-w));
                int above = item.Top-h-gap;
                y = above >= work.Top ? above : item.Bottom+gap;
            }
            return new Rectangle(x,Math.Max(screen.Top,Math.Min(y,screen.Bottom-h)),w,h);
        }

        internal static Rectangle WithPetHeadroom(Rectangle body, int screenTop, double scale)
        {
            int room = Math.Min(body.Top-screenTop,(int)Math.Round(UsageStrip.DepthHeadroom*scale));
            return Rectangle.FromLTRB(body.Left,body.Top-Math.Max(0,room),body.Right,body.Bottom);
        }

        internal void Present(Rectangle item, Rectangle dot, uint dpi, Preferences p, bool glass, bool animate, Rectangle ring = default(Rectangle), byte[] pixels = null, bool calling = false)
        {
            var display = System.Windows.Forms.Screen.FromRectangle(item);
            var screen = display.Bounds; var work = display.WorkingArea;
            double scale = Math.Max(.75,dpi/96.0);
            Rectangle pos;
            double headroom = 0;
            if (Hardware != null) {
                Hardware.Measure(new Size(356,Double.PositiveInfinity));
                int w = (int)Math.Round(356*scale), h = (int)Math.Ceiling(Hardware.DesiredSize.Height*scale);
                var gap = (int)Math.Round(7*scale);
                pos = PluginHost.ComputePopupBounds(item.Left,item.Top,item.Right,item.Bottom,work,w,h,gap);
                if (!dot.IsEmpty && pos.IntersectsWith(dot)) pos = PluginHost.SideBounds(pos,dot,work,gap);
            } else {
                if (Usage.Notice!=null && screen.Width<Math.Round(Usage.TailWidth*scale)) Usage.SetNotice(null);
                pos = StripPlacement(item,ring,screen,work,scale,Usage.TailWidth);
                if (p.PetLayout == PetLayer.Depth && pixels != null && !ring.IsEmpty && pos.Contains(ring)) {
                    var body = pos;
                    pos = WithPetHeadroom(body,screen.Top,scale);
                    headroom = (body.Top-pos.Top)/scale;
                }
            }
            bool same = pos == _position && ring == _ring;
            if (same && Showing) {
                if (Usage != null) Usage.SetPet(pixels,p.PetLayout,p.PetRingOpacity,p.PluginAgentGap,calling);
                return;
            }
            if (Usage!=null) Usage.ShowCreditLink(false);
            bool resume = IsVisible && same;
            if (IsVisible && !resume) Hide();
            _position = pos; _ring = ring;
            Width = pos.Width/scale; Height = pos.Height/scale;
            Left = pos.Left/scale; Top = pos.Top/scale;
            _panel.RenderTransformOrigin = Hardware == null ? new Point(0,.5) :
                new Point(Math.Max(0,Math.Min(1,(item.Left + item.Width*.5-pos.Left)/pos.Width)), pos.Top < item.Top ? 1 : 0);
            var hwnd = new WindowInteropHelper(this).EnsureHandle();
            if (!resume) {
                var bitmap = glass ? FrostSnapshot.Capture(pos.Left,pos.Top,pos.Width,pos.Height) : null;
                if (Hardware != null) Hardware.Backdrop(p,bitmap,animate);
                else {
                    Rect local = !ring.IsEmpty && pos.Contains(ring) && pos.IntersectsWith(item)
                        ? new Rect((ring.Left-pos.Left)/scale,(ring.Top-pos.Top)/scale,ring.Width/scale,ring.Height/scale)
                        : Rect.Empty;
                    Usage.SetLayout(Width,Height,local,headroom);
                    Usage.SetPet(pixels,p.PetLayout,p.PetRingOpacity,p.PluginAgentGap,calling);
                    Usage.Frost.Configure(glass,p.PluginTransparencyPercent,p.PluginBlurRadius,(Height-headroom)/2);
                    Usage.Frost.SetSnapshot(bitmap); Usage.Frost.Reveal(animate);
                }
            }
            if (resume && Usage != null) Usage.SetPet(pixels,p.PetLayout,p.PetRingOpacity,p.PluginAgentGap,calling);
            ++_turn; Showing = true;
            Motion(true,resume,animate);
            if (!IsVisible) Show();
            SetWindowPos(hwnd,new IntPtr(-1),pos.Left,pos.Top,pos.Width,pos.Height,0x0250);
        }

        internal bool OverNewsTail(int x,int y)
        {
            if (!Showing || !IsVisible || Usage==null || Usage.Notice==null) return false;
            var local=Usage.PointFromScreen(new Point(x,y));
            // Span the small gap when the capsule has to sit above the tray.
            return local.X>=Usage.ActualWidth-Usage.TailWidth-6 && local.X<Usage.ActualWidth &&
                local.Y>=-6 && local.Y<Usage.ActualHeight+6;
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
            _reveal.Rect = new Rect(0,0,Width,Height);
            if (strip) Usage.Morph(opening,resume,ms);
            else {
                double offset = _panel.RenderTransformOrigin.Y > 0 ? 9 : -9;
                _slide.BeginAnimation(TranslateTransform.YProperty,Move(resume ? _slide.Y : offset,opening ? 0 : offset,ms));
                _zoom.BeginAnimation(ScaleTransform.ScaleXProperty,Move(resume ? _zoom.ScaleX : .96,opening ? 1 : .96,ms));
                _zoom.BeginAnimation(ScaleTransform.ScaleYProperty,Move(resume ? _zoom.ScaleY : .95,opening ? 1 : .95,ms));
            }
            // The ring is already visible on the taskbar. Keep the outline
            // solid while it changes shape and hand it back at the last frame.
            bool attached = strip && Usage.Attached;
            var fade = Move(attached ? 1 : resume ? Opacity : opening ? 0 : 1,opening || attached ? 1 : 0,
                            opening && !attached && (!strip || Usage.Notice==null) ? ms*2/3 : ms);
            if (opening && strip && Usage.Notice!=null) fade.Completed+=delegate {
                if (ticket==_turn && Showing && IsVisible) Usage.ShowCreditLink(true);
            };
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
            if (Usage!=null) Usage.ShowCreditLink(false);
            Motion(false,true,animate);
        }

        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd,int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd,int index,int value);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
    }
}
