// An owned, non-activating surface for a hidden conversation. Only the
// footprint and a call flag go to the taskbar helper. Replies stay here.
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Rectangle = System.Drawing.Rectangle;

namespace BetterMonitor
{
    internal sealed partial class DotPanel
    {
        private enum Bubble { None, Waiting, Reply, Voice }
        private Bubble _mode;
        private Window _float;
        private Grid _floatCard;
        private FrostBackdrop _floatFrost;
        private ScaleTransform _floatScale;
        private RectangleGeometry _floatMask;
        private FrameworkElement _floatContent;
        private TextBlock _timeLabel, _previewText;
        private Button _floatMute;
        private string _reply;
        private int _floatGeneration;
        private long _replyUntil, _waitingSince;
        private bool _waiting, _following, _preview = true;
        internal bool PreviewReplies {
            set {
                if (_preview == value) return;
                _preview = value;
                if (!value && _reply != null) _reply = "New reply";
                UpdateBubble();
            }
        }
        private readonly DispatcherTimer _floatTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        internal Rectangle FloatingBounds { get; private set; }

        private void WaitingForReply()
        {
            if (!_waiting) _waitingSince = _lifetime.ElapsedMilliseconds;
            _waiting = true;
            _following = false;
            _reply = null;
            UpdateBubble();
        }

        private void Reply(string text, bool brief = false, bool follow = false)
        {
            _waiting = false;
            _following = follow;
            if (!_expanded || !Open) {
                _reply = _preview && !String.IsNullOrWhiteSpace(text) ? text : "New reply";
                _replyUntil = _lifetime.ElapsedMilliseconds + (brief ? 3500 : 18000);
            }
            bool replacing = _mode == Bubble.Reply;
            UpdateBubble();
            if (replacing && _mode == Bubble.Reply && _animate)
                Tween(_previewText,OpacityProperty,.25,1,160);
        }

        private void ShowFromBubble()
        {
            if (_disposed) return;
            _reply = null;
            if (!Open) Toggle(_anchor,(int)Math.Round(_dpi * 96),true);
            else if (!_expanded) Request("expand");
        }

        private void CreateFloat()
        {
            _floatScale = new ScaleTransform();
            _floatCard = new Grid { Background = Brushes.Transparent, RenderTransform = _floatScale,
                RenderTransformOrigin = new Point(.5,1) };
            _floatFrost = new FrostBackdrop(true) { EdgeBrightness=_frost.EdgeBrightness };
            _floatMask = new RectangleGeometry { RadiusX = 21, RadiusY = 21 };
            _floatCard.Clip = _floatMask;
            _floatFrost.Track(_floatMask);
            _float = new Window {
                Title = "BetterMonitor Dot activity", WindowStyle = WindowStyle.None, ShowInTaskbar = false,
                AllowsTransparency = true, ResizeMode = ResizeMode.NoResize, Background = Brushes.Transparent,
                ShowActivated = false, Topmost = true, Focusable = false, UseLayoutRounding = true,
                Content = _floatCard, FontFamily = FontFamily
            };
            _float.SourceInitialized += delegate {
                IntPtr handle = new WindowInteropHelper(_float).Handle;
                int flags = GetWindowLong(handle,-20);
                SetWindowLong(handle,-20,flags | 0x08000000 | 0x80);
            };
            _floatTimer.Tick += delegate { UpdateBubble(); };
        }

        private FrameworkElement VoicePill()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            var clock = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
                Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = "Return to Dot", Margin = new Thickness(5,0,6,0) };
            clock.Children.Add(Glyph(Phone,true));
            _timeLabel = Text("",14,"#FFFFFF");
            _timeLabel.MinWidth = 48; _timeLabel.FontWeight = FontWeights.SemiBold;
            _timeLabel.Margin = new Thickness(4,0,0,0);
            clock.Children.Add(_timeLabel);
            clock.MouseLeftButtonUp += delegate { ShowFromBubble(); };
            _floatMute = Control("PillMute","Mute microphone",Mic,Mute);
            var end = Control("PillEnd","End call",Hangup,delegate { VoiceControl("end"); });
            end.Background = Paint("#D8CE3D47"); end.Content = Glyph(Hangup,true);
            row.Children.Add(clock); row.Children.Add(_floatMute); row.Children.Add(end);
            return row;
        }

        private FrameworkElement WaitingPill()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            for (int i=0;i<3;i++) {
                var dot = new Ellipse { Width = 6, Height = 6, Fill = Brushes.White, Margin = new Thickness(3,0,3,0) };
                if (_animate) {
                    var pulse = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(1050),
                        RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromMilliseconds(i*135) };
                    pulse.KeyFrames.Add(new LinearDoubleKeyFrame(.34,KeyTime.FromPercent(0)));
                    pulse.KeyFrames.Add(new LinearDoubleKeyFrame(1,KeyTime.FromPercent(.24)));
                    pulse.KeyFrames.Add(new LinearDoubleKeyFrame(.34,KeyTime.FromPercent(.53)));
                    pulse.KeyFrames.Add(new LinearDoubleKeyFrame(.34,KeyTime.FromPercent(1)));
                    dot.Opacity = .34;
                    dot.BeginAnimation(OpacityProperty,pulse);
                }
                row.Children.Add(dot);
            }
            return row;
        }

        private FrameworkElement ReplyPill()
        {
            var grid = new Grid();
            var text = new StackPanel { Margin = new Thickness(17,10,43,9), IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
            var label = Text(_appearance == null ? "Dot" : _appearance.Name,12,"#D2D4DA");
            label.FontWeight = FontWeights.SemiBold; label.HorizontalAlignment = HorizontalAlignment.Left;
            label.TextWrapping = TextWrapping.NoWrap; label.TextTrimming = TextTrimming.CharacterEllipsis;
            _previewText = Text("",14,"#FFFFFF");
            _previewText.TextAlignment = TextAlignment.Left; _previewText.HorizontalAlignment = HorizontalAlignment.Stretch;
            _previewText.MaxHeight = 38; _previewText.LineHeight = 19; _previewText.TextTrimming = TextTrimming.CharacterEllipsis;
            _previewText.Margin = new Thickness(0,2,0,0);
            text.Children.Add(label); text.Children.Add(_previewText);
            grid.Children.Add(text);
            var hide = Control("DismissReply","Hide reply","M6,6 L18,18 M6,18 L18,6",delegate { _reply = null; UpdateBubble(); });
            hide.HorizontalAlignment = HorizontalAlignment.Right;
            hide.Margin = new Thickness(0,0,7,0);
            grid.Children.Add(hide);
            return grid;
        }

        internal static Rectangle BubbleBounds(Rectangle pet, Rectangle work, double dpi, int width, int height)
        {
            int w = Math.Min(work.Width,(int)Math.Round(width*dpi)), h = Math.Min(work.Height,(int)Math.Round(height*dpi));
            int x = Math.Max(work.Left,Math.Min(work.Right-w,pet.Left+pet.Width/2-w/2));
            // Always grow toward the same edge, even for an auto-hidden or
            // vertical taskbar close to the top of a monitor.
            var full = Placement(pet,work,dpi,78);
            return new Rectangle(x,full.Top >= pet.Bottom ? full.Top : full.Bottom-h,w,h);
        }

        private void UpdateBubble()
        {
            if (_disposed) return;
            if (_reply != null && _lifetime.ElapsedMilliseconds >= _replyUntil) _reply = null;
            Bubble next = Open || IsVisible ? Bubble.None : Calling || _starting ? Bubble.Voice :
                          _waiting || _intent == "send" ? Bubble.Waiting : _reply != null ? Bubble.Reply : Bubble.None;
            if (next != _mode) {
                _mode = next;
                int ticket = ++_floatGeneration;
                if (next == Bubble.None) {
                    FloatingBounds = Rectangle.Empty;
                    _floatTimer.Stop();
                    _floatFrost.Transition(false,true,_animate ? 160 : 0);
                    Tween(_floatScale,ScaleTransform.ScaleXProperty,_floatScale.ScaleX,.76,160);
                    Tween(_floatScale,ScaleTransform.ScaleYProperty,_floatScale.ScaleY,.67,160);
                    Tween(_floatCard,OpacityProperty,_floatCard.Opacity,0,160,delegate {
                        if (_disposed || ticket != _floatGeneration) return;
                        _float.Hide(); _floatCard.Children.Clear(); _floatFrost.ClearSnapshot();
                        _previewText = null; _floatContent = null;
                    });
                    return;
                }
                if (_float == null) CreateFloat();
                // The bubble grows around the actual pet without scaling text
                // or re-capturing the old three dots in its own backdrop.
                bool morph = _float.IsVisible && _floatContent != null;
                int width = next == Bubble.Voice ? 174 : next == Bubble.Waiting ? 68 : 304;
                int height = next == Bubble.Reply ? 78 : next == Bubble.Voice ? 46 : 36;
                var work = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(_anchor.Left,_anchor.Top)).WorkingArea;
                var outer = BubbleBounds(_origin,work,_dpi,304,78);
                var actual = BubbleBounds(_origin,work,_dpi,width,height);
                FloatingBounds = actual;
                double left = (actual.Left-outer.Left)/_dpi, top = (actual.Top-outer.Top)/_dpi;
                var to = new Rect(left,top,actual.Width/_dpi,actual.Height/_dpi);
                var from = morph ? _floatMask.Rect : to;
                _float.Width = outer.Width/_dpi; _float.Height = outer.Height/_dpi;
                _float.Left = outer.X/_dpi; _float.Top = outer.Y/_dpi;
                _floatCard.RenderTransformOrigin = new Point((to.Left+to.Width/2)/_float.Width, _facingDown ? 0 : 1);
                _floatCard.Children.Clear();
                if (!morph) {
                    _floatFrost.Configure(_tint>0,_tint,_blur,0);
                    if (_tint>0) _floatFrost.SetSnapshot(FrostSnapshot.Capture(outer.Left,outer.Top,outer.Width,outer.Height));
                }
                _floatCard.Children.Add(_floatFrost);
                _floatMask.BeginAnimation(RectangleGeometry.RectProperty,null);
                _floatMask.Rect = to;
                if (_animate && morph) {
                    var reveal = new RectAnimation(from,to,TimeSpan.FromMilliseconds(315)) {
                        EasingFunction = new QuarticEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
                    };
                    _floatMask.BeginAnimation(RectangleGeometry.RectProperty,reveal);
                }
                _floatCard.Children.Add(new Path { Data = _floatMask, Stroke = Paint("#50FFFFFF"),
                    StrokeThickness = 2, Stretch = Stretch.None, IsHitTestVisible = false });
                _floatCard.Cursor = next == Bubble.Voice ? Cursors.Arrow : Cursors.Hand;
                _floatCard.ToolTip = next == Bubble.Waiting ? "Open Dot" : null;
                _floatCard.MouseLeftButtonUp -= FloatingClick;
                if (next != Bubble.Voice) _floatCard.MouseLeftButtonUp += FloatingClick;
                _floatContent = next == Bubble.Voice ? VoicePill() : next == Bubble.Waiting ? WaitingPill() : ReplyPill();
                var holder = new Grid { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                    Width = to.Width, Height = to.Height, Margin = new Thickness(left,top,0,0) };
                holder.Children.Add(_floatContent);
                _floatCard.Children.Add(holder);
                AutomationProperties.SetName(_floatCard,next == Bubble.Voice ? "Dot call" : next == Bubble.Waiting ? "Waiting for Dot" : "Open reply");
                Tween(_floatScale,ScaleTransform.ScaleXProperty,morph ? 1 : .6,1,240);
                Tween(_floatScale,ScaleTransform.ScaleYProperty,morph ? 1 : .54,1,240);
                Tween(_floatCard,OpacityProperty,morph ? _floatCard.Opacity : 0,1,165);
                Tween(holder,OpacityProperty,0,1,morph ? 340 : 210);
                _floatFrost.Origin=actual.Top>=_origin.Bottom ? Dock.Top : Dock.Bottom;
                _floatFrost.Transition(true,morph,_animate ? 240 : 0);
                if (!_float.IsVisible) _float.Show();
                SetWindowPos(new WindowInteropHelper(_float).Handle,new IntPtr(-1),outer.X,outer.Y,outer.Width,outer.Height,0x0250);
                _floatTimer.Start();
            }
            if (_mode == Bubble.Voice) {
                _timeLabel.Text = Calling ? CallTime() : "…";
                _floatMute.IsEnabled = _canMute && !_inAction;
                _floatMute.Opacity = _floatMute.IsEnabled ? 1 : .35;
                if (_floatMute.Tag == null || (bool)_floatMute.Tag != _muted) {
                    _floatMute.Tag = _muted;
                    _floatMute.Content = Glyph(_muted ? Mic + " M3,3 L21,21" : Mic, false);
                    Caption(_floatMute,_muted ? "Unmute microphone" : "Mute microphone");
                }
            } else if (_mode == Bubble.Reply) _previewText.Text = _preview ? _reply : "New reply";
        }

        private void FloatingClick(object sender, MouseButtonEventArgs e)
        {
            if (!e.Handled && (_mode == Bubble.Waiting || _mode == Bubble.Reply)) ShowFromBubble();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint="GetWindowLongW")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint="SetWindowLongW")]
        private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
    }
}
