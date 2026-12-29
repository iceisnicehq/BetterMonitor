using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Rectangle = System.Drawing.Rectangle;
using CursorPoint = System.Drawing.Point;

namespace BetterMonitor
{
    // A window above the pet, separate from the click-through usage strip.
    // The mask extends from a small circle without stretching either line.
    internal sealed class ResetPill : Window
    {
        private readonly FrostBackdrop _frost=new FrostBackdrop(true);
        private readonly RectangleGeometry _mask=new RectangleGeometry { RadiusX=24, RadiusY=24 };
        private readonly Grid _surface=new Grid { Background=Brushes.Transparent };
        private readonly StackPanel _lines=new StackPanel { VerticalAlignment=VerticalAlignment.Center };
        private readonly Button _dismiss;
        private readonly TextBlock _caption, _when;
        private Rectangle _position;
        private Rect _origin;
        private CursorPoint _arrival;
        private bool _moved;
        private long _hoverSince=-1;
        private int _transition;
        internal ResetNotice Notice { get; private set; }
        internal event Action Acknowledged;

        internal ResetPill()
        {
            Title="BetterMonitor reset announcement";
            WindowStyle=WindowStyle.None; ResizeMode=ResizeMode.NoResize;
            WindowStartupLocation=WindowStartupLocation.Manual;
            AllowsTransparency=true; Background=Brushes.Transparent;
            ShowInTaskbar=false; ShowActivated=false; Topmost=true; Focusable=false;
            UseLayoutRounding=true; FontFamily=new FontFamily("Segoe UI");
            SourceInitialized+=delegate {
                IntPtr handle=new WindowInteropHelper(this).Handle;
                // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW. Keep the click in this window.
                SetWindowLong(handle,-20,GetWindowLong(handle,-20) | 0x08000000 | 0x80);
            };
            _surface.Clip=_mask;
            _frost.Track(_mask);
            _surface.Children.Add(_frost);
            _surface.Children.Add(new System.Windows.Shapes.Path {
                Data=_mask, Stroke=new SolidColorBrush(Color.FromArgb(110,143,225,199)),
                StrokeThickness=2, Stretch=Stretch.None, IsHitTestVisible=false
            });
            _caption=new TextBlock { FontSize=12, FontWeight=FontWeights.SemiBold,
                Foreground=new SolidColorBrush(Color.FromRgb(142,229,199)), TextAlignment=TextAlignment.Center };
            _when=new TextBlock { FontSize=14, FontWeight=FontWeights.SemiBold,
                Foreground=Brushes.White, TextAlignment=TextAlignment.Center };
            _lines.Children.Add(_caption); _lines.Children.Add(_when);
            _surface.Children.Add(_lines);
            _dismiss=new Button { Content=_surface, Focusable=false, Cursor=Cursors.Hand,
                Template=new ControlTemplate(typeof(Button)) { VisualTree=new FrameworkElementFactory(typeof(ContentPresenter)) } };
            AutomationProperties.SetAutomationId(_dismiss,"DismissResetAnnouncement");
            _dismiss.PreviewMouseDown+=delegate(object sender,MouseButtonEventArgs e) { e.Handled=true; Acknowledge(); };
            _dismiss.Click+=delegate { Acknowledge(); };
            Content=_dismiss;
        }

        private void Acknowledge()
        {
            var handler=Acknowledged;
            if (Notice!=null && handler!=null) handler();
        }

        // A stationary pointer underneath a newly appeared pill isn't a hover.
        // Ignore brief passes on the way to other taskbar icons, too.
        internal void CheckHover(CursorPoint cursor,bool overPet,long elapsed)
        {
            if (Notice==null) return;
            if (cursor!=_arrival) _moved=true;
            if (!_moved || (!overPet && !_surface.IsMouseOver)) { _hoverSince=-1; return; }
            if (_hoverSince<0) _hoverSince=elapsed;
            if (elapsed-_hoverSince>=230) Acknowledge();
        }

        internal bool Present(ResetNotice notice,Rectangle pet,Rectangle work,double scale,CursorPoint cursor,
                              Preferences settings,bool glass,bool animate)
        {
            Rectangle pos=DotPanel.BubbleBounds(pet,work,scale,126,48);
            if (pos.Width<1 || pos.Height<1) return false;
            _frost.EdgeBrightness=settings.GlassEdgeBrightness;
            string date=notice.ShortDate;
            if (Notice!=null && IsVisible && pos==_position && _caption.Text==notice.AnnouncementTitle &&
                _when.Text==date && Notice.Target==notice.Target && (Notice.SourcePost==null)==(notice.SourcePost==null)) {
                Notice=notice;
                return true;
            }
            if (IsVisible) Hide();
            _arrival=cursor; _moved=false; _hoverSince=-1;
            _position=pos;
            Width=pos.Width/scale; Height=pos.Height/scale;
            Left=pos.Left/scale; Top=pos.Top/scale;
            _caption.Text=notice.AnnouncementTitle; _when.Text=date;
            AutomationProperties.SetName(_dismiss,_caption.Text+" "+date+". Dismiss announcement");
            double d=Math.Min(26,Math.Min(Width,Height));
            double center=(pet.Left+pet.Width*.5-pos.Left)/scale;
            _origin=new Rect(Math.Max(0,Math.Min(Width-d,center-d/2)),pos.Top<pet.Top ? Height-d : 0,d,d);
            var handle=new WindowInteropHelper(this).EnsureHandle();
            _frost.Configure(glass,settings.PluginTransparencyPercent,settings.PluginBlurRadius,0);
            _frost.Origin=pos.Top<pet.Top ? Dock.Bottom : Dock.Top;
            if (glass && settings.PluginTransparencyPercent>0)
                _frost.SetSnapshot(FrostSnapshot.Capture(pos.Left,pos.Top,pos.Width,pos.Height));
            Notice=notice;
            Motion(true,animate);
            Show();
            if (SetWindowPos(handle,new IntPtr(-1),pos.Left,pos.Top,pos.Width,pos.Height,0x0250)) return true;
            Dismiss(false);
            return false;
        }

        internal void Dismiss(bool animate)
        {
            if (Notice==null && (animate || !IsVisible)) return;
            Notice=null;
            Motion(false,animate);
        }

        private void Motion(bool opening,bool animate)
        {
            int ticket=++_transition;
            var from=opening ? _origin : _mask.Rect;
            var to=opening ? new Rect(0,0,Width,Height) : _origin;
            double opacity=opening ? 0 : _surface.Opacity;
            _mask.BeginAnimation(RectangleGeometry.RectProperty,null);
            _mask.Rect=to;
            _surface.BeginAnimation(OpacityProperty,null);
            _lines.BeginAnimation(OpacityProperty,null);
            int ms=!animate ? 0 : opening ? 330 : 165;
            var ease=new QuarticEase { EasingMode=opening ? EasingMode.EaseOut : EasingMode.EaseInOut };
            _frost.Transition(opening,!opening,ms,ease,Math.Abs(to.Width-from.Width));
            if (!animate) {
                if (!opening) { Hide(); _frost.ClearSnapshot(); }
                return;
            }
            var duration=TimeSpan.FromMilliseconds(ms);
            var reveal=new RectAnimation(from,to,duration) { FillBehavior=FillBehavior.Stop,EasingFunction=ease };
            _mask.BeginAnimation(RectangleGeometry.RectProperty,reveal);
            _lines.BeginAnimation(OpacityProperty,new DoubleAnimation(opening ? 0 : 1,opening ? 1 : 0,
                TimeSpan.FromMilliseconds(opening ? 250 : 95)));
            var fade=new DoubleAnimation(opacity,opening ? 1 : 0,opening ? TimeSpan.FromMilliseconds(125) : duration);
            if (!opening) fade.Completed+=delegate {
                if (ticket==_transition) { Hide(); _frost.ClearSnapshot(); }
            };
            _surface.BeginAnimation(OpacityProperty,fade);
        }

        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd,int index);
        [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd,int index,int value);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
    }
}
