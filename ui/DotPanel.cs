// The interactive surface lives in its own normal-user process. Only this
// window takes focus. The existing usage panel remains non-activating.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Rectangle = System.Drawing.Rectangle;

namespace BetterMonitor
{
    internal sealed partial class DotPanel : Window, IDisposable
    {
        private const double PreferredWidth = 414;
        private const double CompactHeight = 236;
        private const double LargeHeight = 638;
        private readonly Grid _card, _body;
        private readonly FrostBackdrop _frost;
        private readonly ScaleTransform _scale = new ScaleTransform();
        private readonly TranslateTransform _slide = new TranslateTransform();
        private readonly TranslateTransform _toolbarOffset = new TranslateTransform();
        private readonly RectangleGeometry _mask = new RectangleGeometry { RadiusX = 27, RadiusY = 27 };
        private readonly DrawingImage _fallback = FallbackPet();
        private readonly TextBlock _status, _notice;
        private readonly Button _expand, _usage, _call, _back, _close, _mute;
        private readonly DispatcherTimer _noticeTimer, _inspectTimer;
        private readonly Stopwatch _lifetime = Stopwatch.StartNew();
        private Rectangle _anchor, _origin, _frostBounds, _shrinking;
        internal int PetX { get; set; }
        private BitmapSource _backdrop;
        private double _dpi = 1;
        private bool _animate = true, _dotAvatar = true, _expanded, _disposed, _loaded, _facingDown;
        private int _tint, _blur, _generation;
        private long _openedAt;
        private ImageSource _localIcon;
        private WriteableBitmap _liveFrame;
        internal bool Open { get; private set; }
        internal bool ShowUsage { get; private set; }
        internal bool Calling { get; private set; }
        internal Rectangle Bounds { get; private set; }
        private const string More = "M 4,15 L 12,7 20,15";
        private const string Less = "M 4,9 L 12,17 20,9";
        private const string Bars = "M 4,18 L 4,13 M 9,18 L 9,6 M 14,18 L 14,10 M 19,18 L 19,3";
        private const string Phone = "M5,3 L8,3 Q9,3 9.3,4 L10.2,8 Q10.4,8.8 9.7,9.5 L8,11 Q10,15 14,16 L15.6,14.4 Q16,14 17,14 L21,15 Q22,15.2 22,16.3 L22,19 Q22,21 20,21 Q6,20 3,6 Q2.6,3 5,3 Z";
        private const string Hangup = "M2,15 Q1,14 2,12 C6,7 18,7 22,12 Q23,14 22,15 L19,17 Q18,18 17,17 L15,14 L9,14 L7,17 Q6,18 5,17 Z";
        private const string Mic = "M9,5 A3,3 0 0 1 15,5 L15,11 A3,3 0 0 1 9,11 Z M5,10 L5,11 A7,7 0 0 0 19,11 L19,10 M12,18 L12,22 M8,22 L16,22";

        private static Brush Paint(string hex)
        {
            var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
            brush.Freeze(); return brush;
        }

        private static FrameworkElement Glyph(string path, bool solid)
        {
            var icon = new System.Windows.Shapes.Path {
                Data = Geometry.Parse(path), StrokeThickness = solid ? 0.6 : 1.8,
                Stroke = Brushes.White, Fill = solid ? Brushes.White : null,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
            };
            var box = new Canvas { Width = 24, Height = 24, IsHitTestVisible = false };
            box.Children.Add(icon);
            return new Viewbox { Width = 18, Height = 18, Child = box };
        }

        private static void Caption(Button button, string name)
        {
            button.ToolTip = name;
            AutomationProperties.SetName(button, name);
        }

        private Button Control(string id, string name, string shape, Action action)
        {
            var button = new Button {
                Content = Glyph(shape, false), Cursor = Cursors.Hand, Width = 32, Height = 32,
                Margin = new Thickness(3, 0, 3, 0), Background = Brushes.Transparent,
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
            };
            Caption(button, name);
            AutomationProperties.SetAutomationId(button, id);
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(16));
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));

            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(presenter);
            button.Template = new ControlTemplate(typeof(Button)) { VisualTree = border };
            button.RenderTransformOrigin = new Point(.5, .5);
            var transform = new ScaleTransform();
            button.RenderTransform = transform;
            Action<double> size = delegate(double factor) {
                var change = new DoubleAnimation(factor, TimeSpan.FromMilliseconds(_animate ? 95 : 0));
                transform.BeginAnimation(ScaleTransform.ScaleXProperty, change);
                transform.BeginAnimation(ScaleTransform.ScaleYProperty, change);
            };
            button.MouseEnter += delegate { size(1.08); };
            button.MouseLeave += delegate { size(1); };
            button.PreviewMouseLeftButtonDown += delegate { size(.92); };
            button.PreviewMouseLeftButtonUp += delegate { size(1.05); };
            button.Click += delegate { action(); };
            return button;
        }

        private static TextBlock Text(string text, int size, string color)
        {
            return new TextBlock { Text = text, FontSize = size, Foreground = Paint(color),
                HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        }

        internal DotPanel() : this(DotAppearance.Load()) { }

        internal DotPanel(DotAppearance appearance)
        {
            Title = "BetterMonitor Dot";
            AllowsTransparency = true; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
            Background = null; Topmost = true; ShowInTaskbar = false; ShowActivated = true;
            WindowStartupLocation = WindowStartupLocation.Manual; FontFamily = new FontFamily("Segoe UI");
            UseLayoutRounding = true;
            var transforms = new TransformGroup();
            transforms.Children.Add(_scale); transforms.Children.Add(_slide);
            _card = new Grid { Background = Brushes.Transparent, RenderTransform = transforms, Opacity = 0 };
            _card.Clip = _mask;
            Content = _card;
            _frost = new FrostBackdrop(true);
            _frost.Track(_mask);
            _card.Children.Add(_frost);
            _body = new Grid { Margin = new Thickness(1,51,1,1), Opacity = 0, IsHitTestVisible = false };
            KeyboardNavigation.SetTabNavigation(_body,KeyboardNavigationMode.None);
            _card.Children.Add(_body);
            CreateComposer();
            _compact.Height = CompactHeight;
            _compact.VerticalAlignment = VerticalAlignment.Bottom;
            _appearance = appearance;
            RefreshPet();
            var toolbar = new Grid { VerticalAlignment = VerticalAlignment.Top, Height = 46, RenderTransform = _toolbarOffset,
                Margin = new Thickness(10,4,10,0), Background = null };
            var left = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
            var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            _usage = Control("Usage", "Show statistics", Bars, ToggleUsage);
            _expand = Control("Expand", "Show conversation", More, ToggleSize);
            _back = Control("Return", "Back to Dot", "M 10,4 L 3,11 10,18 M 3,11 L 15,11 Q 21,11 21,18", ReturnToDot);
            _call = Control("Call", "Call Dot", Phone, Call);
            _mute = Control("Mute", "Mute microphone", Mic, Mute);
            _close = Control("Close", "Hide panel · Esc", "M6,6 L18,18 M6,18 L18,6", Dismiss);
            _status = Text("", 12, "#C6C9D0"); _status.MaxWidth=160; _status.IsHitTestVisible=false;
            _status.TextTrimming = TextTrimming.CharacterEllipsis; _status.TextWrapping = TextWrapping.NoWrap;
            _back.Visibility = _mute.Visibility = Visibility.Collapsed;
            _call.Content = Glyph(Phone, true);
            left.Children.Add(_usage); left.Children.Add(_expand); left.Children.Add(_back);
            right.Children.Add(_mute); right.Children.Add(_call); right.Children.Add(_close);
            toolbar.Children.Add(_status); toolbar.Children.Add(left); toolbar.Children.Add(right);
            _card.Children.Add(toolbar);
            _card.Children.Add(new Border { CornerRadius = new CornerRadius(27), BorderThickness = new Thickness(1),
                BorderBrush = Paint("#34FFFFFF"),
                IsHitTestVisible = false });
            _notice = Text("", 12, "#FFFFFF"); _notice.Margin = new Thickness(8,8,8,8);
            var notice = new Border { Background = Paint("#F2303136"), CornerRadius = new CornerRadius(13),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(14,0,14,60), Child = _notice, Visibility = Visibility.Collapsed };
            _card.Children.Add(notice);
            _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _noticeTimer.Tick += delegate { notice.Visibility = Visibility.Collapsed; _noticeTimer.Stop(); };
            _inspectTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(320) };
            _inspectTimer.Tick += delegate { Inspect(); };
            PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.Key == Key.Escape && !e.Handled) { e.Handled = true; Dismiss(); }
            };
            Closing += delegate(object s, System.ComponentModel.CancelEventArgs e) {
                if (!_disposed) { e.Cancel = true; Dismiss(); }
            };
            InstallInteraction();
            InstallActivityTracking();
        }

        internal int EdgeBrightness {
            set {
                _frost.EdgeBrightness=value;
                if (_floatFrost!=null) _floatFrost.EdgeBrightness=value;
            }
        }

        internal void Configure(bool motion, int tint, int blur, bool avatar)
        {
            bool refresh = motion != _animate || _dotAvatar != avatar;
            _animate = motion;
            if (_tint != tint || _blur != blur) {
                _tint = tint; _blur = blur;
                _frost.Configure(tint > 0, tint, blur, 27);
                if (_floatFrost!=null) _floatFrost.Configure(tint>0,tint,blur,0);
                if (tint == 0) _backdrop = null;
            }
            _dotAvatar = avatar;
            if (refresh) RefreshPet();
        }

        internal void SetLocalPixels(byte[] pixels)
        {
            if (pixels == null) _localIcon = null;
            else {
                if (_liveFrame == null) _liveFrame = new WriteableBitmap(64,64,96,96,PixelFormats.Pbgra32,null);
                _liveFrame.WritePixels(new Int32Rect(0,0,64,64),pixels,256,0);
                _localIcon = _liveFrame;
            }
            // Keep the live local frame for the next handoff without letting
            // it replace the independently animated ChatGPT avatar.
            if (!_dotAvatar || _appearance == null) _pet.Source = _localIcon ?? _fallback;
        }

        private void Notice(string text)
        {
            _notice.Text = text; ((Border)_notice.Parent).Visibility = Visibility.Visible;
            _noticeTimer.Stop(); _noticeTimer.Start();
        }

        private void ToggleUsage()
        {
            ShowUsage = !ShowUsage;
            if (Open && _expanded) SetLayout(true);
            _usage.Background = ShowUsage ? Paint("#26FFFFFF") : Brushes.Transparent;
            Caption(_usage, ShowUsage ? "Hide statistics" : "Show statistics");
        }

        private void ToggleSize()
        {
            if (_expanded) {
                if (Dictating && !Calling) { Notice("Finish or cancel dictation first."); return; }
                CancelIntent();
                ShowConversation(false);
                _entry.Focus();
            } else Request("expand");
        }

        private void ShowConversation(bool large)
        {
            if (_expanded == large) return;
            _expanded = large;
            if (_web != null) _web.Focusable = large;
            if (large) { _wantComposerFocus = false; RecordDotActivity(); }
            _lastUse = _lifetime.ElapsedMilliseconds;
            _body.IsHitTestVisible = large;
            _compact.IsHitTestVisible = !large;
            if (Open) SetLayout(large);
            if (Open) {
                Tween(_body, OpacityProperty, _body.Opacity, large ? 1 : 0, large ? 180 : 120);
                Tween(_compact, OpacityProperty, _compact.Opacity, large ? 0 : 1, large ? 130 : 195);
            } else {
                // A compact reopen must not flash the previous transcript.
                _body.BeginAnimation(OpacityProperty,null);
                _compact.BeginAnimation(OpacityProperty,null);
                _body.Opacity = large ? 1 : 0;
                _compact.Opacity = large ? 0 : 1;
            }
            KeyboardNavigation.SetTabNavigation(_body,large ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.None);
            KeyboardNavigation.SetTabNavigation(_compact,large ? KeyboardNavigationMode.None : KeyboardNavigationMode.Continue);
            _expand.Content = Glyph(large ? Less : More, false);
            Caption(_expand, large ? "Compact view" : "Show conversation");
            RefreshPet();
            UpdateToolbar();
        }

        internal static Rectangle Placement(Rectangle anchor, Rectangle work, double dpi, int height)
        {
            int w = Math.Min((int)Math.Round(PreferredWidth * dpi), work.Width);
            int h = Math.Min((int)Math.Round(height * dpi), work.Height);
            int gap = (int)Math.Round(7 * dpi);
            int x = Math.Max(work.Left, Math.Min(anchor.Left + anchor.Width / 2 - w / 2, work.Right - w));
            int y = anchor.Top - gap - h;
            if (anchor.Bottom <= work.Top + gap || (y < work.Top && anchor.Bottom + gap + h <= work.Bottom))
                y = anchor.Bottom + gap;
            return new Rectangle(x, Math.Max(work.Top, Math.Min(y,work.Bottom - h)), w, h);
        }

        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetFocus();
        [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr window);

        private bool _wantComposerFocus;
        private void FocusComposer()
        {
            if (!_wantComposerFocus || _disposed || !Open || _expanded || _permissionPending ||
                !IsActive || !_entry.IsVisible || !_entry.IsEnabled || _entry.IsReadOnly) return;
            IntPtr handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero || GetForegroundWindow() != handle) return;
            // WPF can retain logical focus (and a caret) while Windows still
            // directs keystrokes to a previously focused composition control.
            if (GetFocus() != handle) SetFocus(handle);
            if (GetFocus() == handle && Keyboard.Focus(_entry) == _entry)
                _wantComposerFocus = false;
        }

        private void FinishOpeningFocus()
        {
            FocusComposer();
            if (!_wantComposerFocus) return;
            // On a cold open WM_ACTIVATE may follow Show(). Do not retry
            // activation or take focus back after a click, Tab or dismissal.
            int ticket = _generation;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate {
                if (ticket == _generation) FocusComposer();
            }));
        }

        private void SetLayout(bool large, bool opening = false)
        {
            var work = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(_anchor.Left, _anchor.Top)).WorkingArea;
            int requested = large ? (int)LargeHeight : (int)CompactHeight;
            if (large && ShowUsage)
                requested = Math.Max((int)CompactHeight, Math.Min(requested, (int)(work.Height/_dpi)-370));
            var next = Placement(_origin,work,_dpi,requested);
            var previous = Bounds;
            if (!opening && next == _shrinking) return;
            if (!opening && previous == next && _shrinking.IsEmpty) return;
            var current = _mask.Rect;
            _shrinking = Rectangle.Empty;
            _mask.BeginAnimation(RectangleGeometry.RectProperty, null);
            _toolbarOffset.BeginAnimation(TranslateTransform.YProperty, null);
            _toolbarOffset.Y = 0;
            if (opening && !IsVisible && _tint > 0) {
                // Capture once, before showing the window. Crop instead of
                // stretching the same blurred image when switching heights.
                _frostBounds = Rectangle.Union(next, Rectangle.Union(
                    Placement(_origin,work,_dpi,(int)CompactHeight), Placement(_origin,work,_dpi,(int)LargeHeight)));
                _backdrop = FrostSnapshot.Capture(_frostBounds.Left,_frostBounds.Top,_frostBounds.Width,_frostBounds.Height);
            }
            bool animate = !opening && _animate && IsVisible && previous.Height > 0 && Open;
            if (animate && previous.Height > next.Height && previous.Contains(next)) {
                _shrinking = next;
                int generation = _generation;
                var target = new Rect(0,(next.Y-previous.Y)/_dpi,next.Width/_dpi,next.Height/_dpi);
                AnimateMask(current,target,205,delegate {
                    if (_disposed || !Open || _generation != generation || _shrinking != next) return;
                    _shrinking = Rectangle.Empty;
                    Place(next);
                });
                return;
            }
            Place(next);
            if (animate && next.Contains(previous)) {
                var start = current;
                start.Offset((previous.X-next.X)/_dpi,(previous.Y-next.Y)/_dpi);
                AnimateMask(start, _mask.Rect, 255, null);
            }
        }

        private void AnimateMask(Rect from, Rect to, int ms, Action done)
        {
            var anim = new RectAnimation(from,to,TimeSpan.FromMilliseconds(ms)) {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            if (done != null) anim.Completed += delegate { done(); };
            _mask.BeginAnimation(RectangleGeometry.RectProperty,anim);
            Tween(_toolbarOffset, TranslateTransform.YProperty, from.Top, to.Top, ms);
        }

        private void Place(Rectangle next)
        {
            Bounds = next;
            _facingDown = next.Top >= _anchor.Bottom;
            _frost.Origin=_facingDown ? Dock.Top : Dock.Bottom;
            _card.RenderTransformOrigin = new Point(
                Math.Max(0, Math.Min(1, (_origin.Left + _origin.Width / 2.0 - next.Left) / next.Width)), _facingDown ? 0 : 1);
            Width = next.Width / _dpi; Height = next.Height / _dpi;
            Left = next.X / _dpi; Top = next.Y / _dpi;
            _mask.BeginAnimation(RectangleGeometry.RectProperty,null);
            _mask.Rect = new Rect(0,0,Width,Height);
            _toolbarOffset.BeginAnimation(TranslateTransform.YProperty,null);
            _toolbarOffset.Y = 0;
            _compact.VerticalAlignment = _facingDown ? VerticalAlignment.Top : VerticalAlignment.Bottom;
            if (_tint > 0 && _backdrop != null && _frostBounds.Contains(next)) {
                var region = new Int32Rect(next.X-_frostBounds.X,next.Y-_frostBounds.Y,next.Width,next.Height);
                var cropped = new CroppedBitmap(_backdrop,region);
                cropped.Freeze(); _frost.SetSnapshot(cropped);
            }
            var handle = new WindowInteropHelper(this).EnsureHandle();
            SetWindowPos(handle, new IntPtr(-1), next.X, next.Y, next.Width, next.Height, 0x0010 | 0x0200);
        }

        private void Tween(Animatable target, DependencyProperty prop, double from, double to, int ms)
        {
            var anim = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(_animate ? ms : 0)) {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.HoldEnd
            };
            target.BeginAnimation(prop, anim);
        }
        private void Tween(UIElement target, DependencyProperty prop, double from, double to, int ms, Action done = null)
        {
            var anim = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(_animate ? ms : 0)) {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.HoldEnd
            };
            if (done != null) anim.Completed += delegate { done(); };
            target.BeginAnimation(prop, anim);
        }

        private void PrepareForOpen(bool showThread)
        {
            _unopenedHover = _preloading = false;
            if (!_loaded) return;
            if (showThread || !_sleeping) ResumeSurface();
            // The hover may be several seconds old. Start the compact grace
            // period at the click so the page stays responsive for expansion.
            _lastUse = _lifetime.ElapsedMilliseconds;
        }

        internal void Toggle(Rectangle anchor, int dpi, bool expanded)
        {
            if (Open) { Dismiss(); return; }
            FinishBootstrap();
            if (anchor.IsEmpty) {
                var point = System.Windows.Forms.Cursor.Position;
                anchor = new Rectangle(point.X, point.Y, 1, 1);
            }
            _anchor = anchor;
            _origin = anchor;
            if (PetX > anchor.Left && PetX < anchor.Right) _origin = new Rectangle(PetX,anchor.Y,1,anchor.Height);
            _dpi = Math.Max(0.75, Math.Min(6, dpi / 96.0));
            bool showThread = expanded || _showSite || _permissionPending || Dictating || _reply != null || _waiting;
            _reply = null;
            bool reversing = IsVisible;
            PrepareForOpen(showThread);
            if (_expanded && !showThread) ShowConversation(false);
            Open = true; ++_generation; UpdateBubble();
            _wantComposerFocus = !showThread;
            _openedAt = _lifetime.ElapsedMilliseconds;
            SetLayout(_expanded, true);
            RefreshPet();
            double startScaleY=reversing ? _scale.ScaleY : .29;
            _frost.Transition(true,reversing,_animate ? 265 : 0,null,Height*(1-startScaleY));
            if (!reversing) Show();
            var handle = new WindowInteropHelper(this).Handle;
            SetWindowPos(handle, new IntPtr(-1), Bounds.X, Bounds.Y, Bounds.Width, Bounds.Height, 0x0240);
            if (GetForegroundWindow() != handle) SetForegroundWindow(handle);
            _buttonDown = PointerDown(); _outside.Start();
            MovePet(true);
            Tween(_scale, ScaleTransform.ScaleXProperty, reversing ? _scale.ScaleX : .35, 1, 260);
            Tween(_scale, ScaleTransform.ScaleYProperty, startScaleY, 1, 265);
            Tween(_slide, TranslateTransform.YProperty, reversing ? _slide.Y : (_facingDown ? -9 : 9), 0, 250);
            Tween(_card, OpacityProperty, reversing ? _card.Opacity : 0, 1, 155);
            if (showThread && !_showSite && !_permissionPending && !Dictating) Request("expand");
            else if (_expanded) { if (IsActive && _web != null) _web.Focus(); }
            else FinishOpeningFocus();
            if (_loaded && !_error) Inspect();
        }

        internal void Dismiss()
        {
            if (!Open || _disposed) return;
            if (_permissionPending) { ResolveMicrophone(false); return; }
            if (Dictating && !Calling && !_starting) {
                ShowConversation(true);
                Notice("Finish or cancel dictation before hiding Dot.");
                return;
            }
            Open = _wantComposerFocus = false;
            _warm.Stop(); _hoverWarm.Stop(); _outside.Stop(); _avatarClock.Stop();
            if (_intent != "send") CancelIntent();
            if (_sleeping && NoPendingWork && _entry.Text.Length != 0) {
                if (_memoryTargets) ResumeSurface(); // Recheck the live web draft after hiding.
                else ReleaseSurface();
            }
            if (ShowUsage) ToggleUsage();
            int ticket = ++_generation;
            MovePet(false);
            _hiddenAt = _lifetime.ElapsedMilliseconds;
            _frost.Transition(false,true,_animate ? 175 : 0);
            Tween(_scale, ScaleTransform.ScaleXProperty, _scale.ScaleX, .42, 170);
            Tween(_scale, ScaleTransform.ScaleYProperty, _scale.ScaleY, .34, 175);
            Tween(_slide, TranslateTransform.YProperty, _slide.Y, _facingDown ? -8 : 8, 180);
            Tween(_card, OpacityProperty, _card.Opacity, 0, 180, delegate {
                if (_disposed || ticket != _generation || Open) return;
                Hide(); _frost.ClearSnapshot(); _backdrop = null; UpdateBubble();
                if (_loaded && !_error && !_sleeping) { _inspectTimer.Start(); Inspect(); }
            });
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true; _generation++;
            _inspectTimer.Stop(); _noticeTimer.Stop(); _avatarClock.Stop(); _warm.Stop();
            _floatTimer.Stop(); _outside.Stop(); _hoverWarm.Stop();
            if (_flight != null) _flight.Close();
            if (_float != null) _float.Close();
            ReleaseSurface();
            Close();
        }
    }
}
