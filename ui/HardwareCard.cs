using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace BetterMonitor
{
    internal sealed class HardwareCard : Grid
    {
        private const string Processor = "M5,5 H19 V19 H5 Z M9,9 H15 V15 H9 Z M8,2 V5 M12,2 V5 M16,2 V5 M8,19 V22 M12,19 V22 M16,19 V22 M2,8 H5 M2,12 H5 M2,16 H5 M19,8 H22 M19,12 H22 M19,16 H22";
        private const string Memory = "M2,6 H22 V16 H2 Z M6,10 V12 M10,10 V12 M14,10 V12 M18,10 V12 M5,16 V19 M8,16 V19 M11,16 V19 M16,16 V19 M19,16 V19";
        private const string Graphics = "M2,5 H22 V17 H2 Z M8,17 V20 M16,17 V20 M6,20 H18 M12,7.8 A3.2,3.2 0 1 1 11.99,7.8 Z";
        private const string Drive = "M2,13 L5,5 H19 L22,13 V19 H2 Z M2,13 H22 M16,16 H19 M5,16 H6";
        private const string Thermometer = "M10,4 A2,2 0 0 1 14,4 V13 A5,5 0 1 1 10,13 Z M12,9 V17 M17,5 H20 M17,9 H19";
        private const string UpArrow = "M12,20 V4 M5,11 L12,4 19,11";
        private const string DownArrow = "M12,4 V20 M5,13 L12,20 19,13";
        private static readonly Brush White = ColorBrush("#F6F7F9"), Quiet = ColorBrush("#C4C8D0");
        private static readonly Brush Green = ColorBrush("#64D7B5"), Blue = ColorBrush("#84B9FF");
        private static readonly Brush Red = ColorBrush("#FF7375"), Lime = ColorBrush("#A4D85A");
        private readonly FrostBackdrop _frost = new FrostBackdrop(true);
        private readonly StackPanel _traffic = new StackPanel(), _readings = new StackPanel();
        private readonly TextBlock _total, _up, _down, _sent, _received;
        private readonly Meter _cpu, _ram, _gpu, _disk, _board;
        internal int Sequence { get; private set; }

        private static Brush ColorBrush(string value)
        {
            var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(value);
            brush.Freeze();
            return brush;
        }

        private static TextBlock Text(string text, double size, Brush color, bool bold)
        {
            var block = new TextBlock { Text = text, FontSize = size, Foreground = color, VerticalAlignment = VerticalAlignment.Center,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis };
            Typography.SetNumeralAlignment(block,FontNumeralAlignment.Tabular);
            return block;
        }

        private static FrameworkElement Mark(string path, Brush ink, double size)
        {
            var canvas = new Canvas { Width = 24, Height = 24 };
            canvas.Children.Add(new Path { Data = Geometry.Parse(path), Stroke = ink,
                StrokeThickness = 1.8, StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
            return new Viewbox { Width = size, Height = size, Child = canvas, VerticalAlignment = VerticalAlignment.Center };
        }

        private sealed class Meter : StackPanel
        {
            private readonly TextBlock _detail, _temperature, _value;
            private readonly Border _track;
            private readonly ScaleTransform _fill = new ScaleTransform(0,1);
            internal Meter(string label, string path, Brush accent)
            {
                Margin = new Thickness(0,11,0,3);
                var line = new Grid();
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(29) });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1,GridUnitType.Star) });
                for (int i=0;i<3;i++) line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var mark = Mark(path,Quiet,19);
                mark.HorizontalAlignment = HorizontalAlignment.Left;
                _detail = Text("",12,Quiet,false);
                _temperature = Text("",13,accent,true);
                _value = Text("",14,White,true); _value.MinWidth = 52; _value.TextAlignment = TextAlignment.Right;
                int col = 0;
                foreach (UIElement el in new UIElement[] {mark,Text(label,14,White,true),_detail,_temperature,_value}) {
                    Grid.SetColumn(el,col++); line.Children.Add(el);
                }
                Children.Add(line);
                _track = new Border { Background = ColorBrush("#20FFFFFF"), Height = 3, CornerRadius = new CornerRadius(1.5),
                    Margin = new Thickness(29,7,0,2), Child = new Border { Background = accent, CornerRadius = new CornerRadius(1.5), RenderTransform = _fill } };
                Children.Add(_track);
            }

            internal void Show(double value, string detail, string temperature, bool bars, bool animate)
            {
                bool hasValue = HardwareSample.Percent(value);
                Visibility = hasValue || detail.Length > 0 || temperature.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                _value.Visibility = hasValue ? Visibility.Visible : Visibility.Collapsed;
                _value.Text = hasValue ? Math.Round(value) + "%" : "";
                _detail.Text = detail; _temperature.Text = temperature;
                _temperature.Margin = new Thickness(temperature.Length > 0 && detail.Length > 0 ? 13 : 0,0,0,0);
                _track.Visibility = bars && hasValue ? Visibility.Visible : Visibility.Collapsed;
                if (_track.Visibility == Visibility.Collapsed) return;
                double from = _fill.ScaleX, to = value / 100;
                _fill.BeginAnimation(ScaleTransform.ScaleXProperty,null); _fill.ScaleX = to;
                if (animate && Math.Abs(from-to) > .001) {
                    _fill.BeginAnimation(ScaleTransform.ScaleXProperty,new DoubleAnimation(from,to,TimeSpan.FromMilliseconds(280)) {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
                    });
                }
            }
        }

        private static Grid Transfer(string path, Brush color, out TextBlock rate, out TextBlock total)
        {
            var cell = new Grid();
            var mark = Mark(path,color,18);
            mark.HorizontalAlignment = HorizontalAlignment.Left; mark.VerticalAlignment = VerticalAlignment.Top;
            mark.Margin = new Thickness(0,2,0,0); cell.Children.Add(mark);
            var pair = new StackPanel { Margin = new Thickness(25,0,0,0) };
            rate = Text("",15,color,true);
            total = Text("",12,Quiet,false); total.Margin = new Thickness(0,1,0,0);
            pair.Children.Add(rate); pair.Children.Add(total); cell.Children.Add(pair);
            return cell;
        }

        internal HardwareCard()
        {
            Width = 356; TextElement.SetFontFamily(this,new FontFamily("Segoe UI"));
            Children.Add(_frost);
            var panel = _readings; panel.Margin = new Thickness(18,6,18,14);
            var header = new DockPanel { Margin = new Thickness(0,10,0,11) };
            _total = Text("",17,White,true);
            DockPanel.SetDock(_total,Dock.Right);
            header.Children.Add(_total);
            header.Children.Add(Text("Traffic today",15,White,true));
            _traffic.Children.Add(header);
            var speeds = new Grid();
            speeds.ColumnDefinitions.Add(new ColumnDefinition());
            speeds.ColumnDefinitions.Add(new ColumnDefinition());
            speeds.Children.Add(Transfer(UpArrow,Green,out _up,out _sent));
            var download = Transfer(DownArrow,Blue,out _down,out _received);
            Grid.SetColumn(download,1); speeds.Children.Add(download);
            _traffic.Children.Add(speeds);
            _traffic.Children.Add(new Border { Background = ColorBrush("#24FFFFFF"), Height = 1, Margin = new Thickness(0,15,0,2) });
            panel.Children.Add(_traffic);
            panel.Children.Add(_cpu = new Meter("CPU",Processor,Red));
            panel.Children.Add(_ram = new Meter("Memory",Memory,Blue));
            panel.Children.Add(_gpu = new Meter("GPU",Graphics,Lime));
            panel.Children.Add(_disk = new Meter("Disk",Drive,ColorBrush("#B2A5EC")));
            panel.Children.Add(_board = new Meter("Motherboard",Thermometer,Quiet));
            Children.Add(panel);
            Children.Add(new Border { BorderBrush = ColorBrush("#35FFFFFF"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(21), IsHitTestVisible = false });
            SizeChanged += delegate { Clip = new RectangleGeometry(new Rect(0,0,ActualWidth,ActualHeight),21,21); };
        }

        internal void Refresh(HardwareSample s, Preferences p, bool animate)
        {
            Sequence = s.Sequence;
            _traffic.Visibility = p.HardwareTraffic ? Visibility.Visible : Visibility.Collapsed;
            double up = s[HardwareSample.Sent], down = s[HardwareSample.Received];
            _total.Text = HardwareSample.Bytes(up+down);
            _up.Text = HardwareSample.Bytes(s[HardwareSample.Up]) + "/s";
            _down.Text = HardwareSample.Bytes(s[HardwareSample.Down]) + "/s";
            _sent.Text = HardwareSample.Bytes(up) + " sent";
            _received.Text = HardwareSample.Bytes(down) + " received";
            bool temps = p.HardwareTemperatures, bars = p.HardwareBars;
            double frequency = s[HardwareSample.Frequency];
            _cpu.Show(s[HardwareSample.Cpu],frequency > 0 && frequency < 50 ? frequency.ToString("0.00") + " GHz" : "",
                temps ? HardwareSample.Degrees(s[HardwareSample.CpuTemp]) : "",bars,animate);
            _ram.Show(s[HardwareSample.Ram],s.Memory(),"",bars,animate);
            _gpu.Show(s[HardwareSample.Gpu],"",temps ? HardwareSample.Degrees(s[HardwareSample.GpuTemp]) : "",bars,animate);
            _disk.Show(s[HardwareSample.Disk],"",temps ? HardwareSample.Degrees(s[HardwareSample.DiskTemp]) : "",bars,animate);
            _board.Show(-1,"",temps ? HardwareSample.Degrees(s[HardwareSample.BoardTemp]) : "",false,false);
            // The hover host measures immediately, before the next layout pass.
            _readings.InvalidateMeasure();
            InvalidateMeasure();
        }

        internal void Backdrop(Preferences p, BitmapSource bitmap, bool animate)
        {
            _frost.Configure(p.PluginGlass && bitmap != null,p.PluginTransparencyPercent,p.PluginBlurRadius,21);
            _frost.SetSnapshot(bitmap);
            _frost.Reveal(animate);
        }

        internal void Clear() { _frost.ClearSnapshot(); }
    }
}
