// The first click and the animated avatar are native WPF. A browser is only
// requested for a conversation, a voice action, or a non-empty local draft.
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace BetterMonitor
{
    internal sealed partial class DotPanel
    {
        private const string Arrow = "M 12,20 L 12,4 M 5,11 L 12,4 19,11";
        private const string Plus = "M 4,12 L 20,12 M 12,4 L 12,20";
        private readonly DispatcherTimer _avatarClock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(135) };
        private readonly DispatcherTimer _warm = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(280) };
        private DotAppearance _appearance;
        private int _frame;
        private Grid _compact;
        private TextBox _entry;
        private TextBlock _hint, _name;
        private Image _pet;
        private Button _send, _attach, _dictate;
        private ProgressBar _progress;
        private bool _clearing;

        private void CreateComposer()
        {
            _compact = new Grid();
            _card.Children.Add(_compact);
            _pet = new Image { Width = 75, Height = 81, Stretch = Stretch.Uniform,
                               HorizontalAlignment = HorizontalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(_pet, BitmapScalingMode.HighQuality);
            _name = Text("Dot", 15, "#FBFBFD");
            _name.FontWeight = FontWeights.SemiBold;
            _name.MaxWidth = 210; _name.TextTrimming = TextTrimming.CharacterEllipsis;
            _name.TextWrapping = TextWrapping.NoWrap;
            _name.Margin = new Thickness(0,0,0,2);
            var identity = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0,8,0,0),
                HorizontalAlignment = HorizontalAlignment.Center, Cursor = Cursors.Hand };
            identity.Children.Add(_pet); identity.Children.Add(_name);
            identity.MouseLeftButtonUp += delegate { Request("expand"); };
            _compact.Children.Add(identity);

            var composer = new Grid();
            var box = new Border {
                CornerRadius = new CornerRadius(22), BorderThickness = new Thickness(1),
                BorderBrush = Paint("#24FFFFFF"), Background = Paint("#10FFFFFF"), Child = composer,
                Margin = new Thickness(13,116,13,13)
            };
            _compact.Children.Add(box);
            _entry = new TextBox {
                FontSize = 15, Foreground = Brushes.White, Background = Brushes.Transparent, CaretBrush = Brushes.White,
                BorderThickness = new Thickness(0), FocusVisualStyle = null, SelectionBrush = Paint("#7397D7"),
                TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, MaxLength = 32000,
                Margin = new Thickness(14,11,12,47), Padding = new Thickness(0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            System.Windows.Automation.AutomationProperties.SetName(_entry, "Message your Dot");
            _hint = Text("Send a message",15,"#C2C5CE");
            _hint.TextAlignment = TextAlignment.Left; _hint.HorizontalAlignment = HorizontalAlignment.Left;
            _hint.VerticalAlignment = VerticalAlignment.Top; _hint.Margin = new Thickness(16,12,16,0);
            _hint.IsHitTestVisible = false;
            composer.Children.Add(_entry); composer.Children.Add(_hint);
            _attach = Control("Attach","Add files",Plus,delegate { Request("attach"); });
            _dictate = Control("Dictate","Dictate",Mic,delegate { Request("dictate"); });
            _send = Control("Send","Send message",Arrow,delegate { Request("send"); });
            _attach.HorizontalAlignment = HorizontalAlignment.Left;
            _attach.VerticalAlignment = VerticalAlignment.Bottom;
            _attach.Margin = new Thickness(8,0,0,8);
            var right = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom, Orientation = Orientation.Horizontal, Margin = new Thickness(0,0,6,8) };
            right.Children.Add(_dictate); right.Children.Add(_send);
            composer.Children.Add(_attach); composer.Children.Add(right);
            _progress = new ProgressBar { Height = 2, Visibility = Visibility.Collapsed, Background = Brushes.Transparent,
                Foreground = Paint("#CFDDEA"), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(24,0,24,1) };
            composer.Children.Add(_progress);
            _entry.TextChanged += delegate {
                UpdateDraft();
                if (_clearing) return;
                _warm.Stop();
                if (Open && (!_loaded || _sleeping) && !String.IsNullOrWhiteSpace(_entry.Text)) _warm.Start();
            };
            _entry.PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None) {
                    e.Handled = true;
                    if (!e.IsRepeat && _send.IsEnabled) Request("send");
                }
            };
            _warm.Tick += delegate {
                _warm.Stop();
                if (Open && (!_loaded || _sleeping) && !String.IsNullOrWhiteSpace(_entry.Text)) { _preloading = true; EnsureSurface(); }
            };
            _avatarClock.Tick += delegate {
                if (!Open || _expanded || !_animate || !_dotAvatar || _appearance == null) { _avatarClock.Stop(); return; }
                _frame = (_frame + 1) % _appearance.Frames.Length;
                _pet.Source = _appearance.Frames[_frame];
            };
            UpdateDraft();
        }

        private void UpdateDraft()
        {
            _hint.Visibility = _entry.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            bool busy = _intent != null || _inAction;
            _send.IsEnabled = !busy && !String.IsNullOrWhiteSpace(_entry.Text);
            _send.Background = _send.IsEnabled ? Paint("#30FFFFFF") : Brushes.Transparent;
            _send.Opacity = _send.IsEnabled ? 1 : .44;
            _entry.IsReadOnly = busy;
            _attach.IsEnabled = _dictate.IsEnabled = !busy;
            _progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            _progress.IsIndeterminate = busy && _animate;
        }

        private void RefreshPet()
        {
            _avatarClock.Stop();
            if (_dotAvatar && _appearance != null) {
                _name.Text = _appearance.Name;
                _frame %= _appearance.Frames.Length;
                _pet.Source = _appearance.Frames[_frame];
                if (Open && !_expanded && _animate && _appearance.Frames.Length > 1) _avatarClock.Start();
            } else {
                _name.Text = _appearance == null ? "Dot" : _appearance.Name;
                _pet.Source = _localIcon ?? _fallback;
            }
        }

        private static DrawingImage FallbackPet()
        {
            var drawing = new DrawingGroup();
            var orb = Paint("#90F2F6FB");
            drawing.Children.Add(new GeometryDrawing(orb,new Pen(Paint("#90FFFFFF"),1),
                new EllipseGeometry(new Point(34,34),31,31)));
            drawing.Children.Add(new GeometryDrawing(Paint("#14365C"),null,new EllipseGeometry(new Point(25,34),2.6,4.7)));
            drawing.Children.Add(new GeometryDrawing(Paint("#14365C"),null,new EllipseGeometry(new Point(43,34),2.6,4.7)));
            drawing.Freeze();
            return new DrawingImage(drawing);
        }
    }
}
