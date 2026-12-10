// Code-only WPF dashboard for the BetterMonitor taskbar strip and popover.
// Target: C# 5 / .NET Framework 4.8. No XAML or external UI dependencies.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace BetterMonitor
{
    public class MonitorView
    {
        private readonly Border _stripRoot;
        private readonly Grid _stripStats;
        private readonly TextBlock _upText;
        private readonly TextBlock _downText;
        private readonly TextBlock _cpuText;
        private readonly TextBlock _ramText;
        private readonly TextBlock _gpuText;
        private readonly TextBlock _diskText;
        private readonly Ring _stripRing;
        private readonly FrameworkElement _stripLogo;
        private readonly TextBlock _stripRemaining;
        private readonly TextBlock _stripAgents;
        private readonly Border _statsHit;
        private readonly Border _codexHit;
        private readonly Border _panelRoot;
        private readonly StackPanel _panelBody;
        private readonly DispatcherTimer _animator;
        private Dictionary<string, object> _frame;
        private bool _codexSection;
        private bool _panelVisible;
        private bool _hasAgents;
        private bool _remainingAvailable;
        private double _pulse;
        private double _agentScrollOffset;

        private static readonly Brush Background = BrushOf("#10141D");
        private static readonly Brush Surface = BrushOf("#171D29");
        private static readonly Brush Muted = BrushOf("#8490A4");
        private static readonly Brush Text = BrushOf("#E8EDF6");
        private static readonly Brush Accent = BrushOf("#79A9FF");
        private static readonly Brush Green = BrushOf("#60D6A4");
        private static readonly Brush Orange = BrushOf("#FFBE70");

        public FrameworkElement Strip { get { return _stripRoot; } }
        public FrameworkElement Panel { get { return _panelRoot; } }

        public MonitorView() : this(null) { }

        // logoGeometry may be a normalized WPF Geometry path for the ChatGPT mark.
        public MonitorView(string logoGeometry)
        {
            _stripRoot = new Border { Width = 294, Height = 38, CornerRadius = new CornerRadius(8),
                Background = Surface, BorderBrush = BrushOf("#293243"), BorderThickness = new Thickness(1),
                Padding = new Thickness(7, 3, 7, 3), SnapsToDevicePixels = true };
            var stripGrid = new Grid();
            stripGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            stripGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _stripStats = new Grid { VerticalAlignment = VerticalAlignment.Center };
            for (int i = 0; i < 3; i++) _stripStats.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _stripStats.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _stripStats.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _upText = Metric("↑ --", Green); _downText = Metric("↓ --", Accent);
            _cpuText = Metric("CPU --", Text); _ramText = Metric("RAM --", Text);
            _gpuText = Metric("GPU --", Text); _diskText = Metric("HDD --", Text);
            Grid.SetRow(_upText, 0); Grid.SetColumn(_upText, 0); _stripStats.Children.Add(_upText);
            Grid.SetRow(_cpuText, 0); Grid.SetColumn(_cpuText, 1); _stripStats.Children.Add(_cpuText);
            Grid.SetRow(_gpuText, 0); Grid.SetColumn(_gpuText, 2); _stripStats.Children.Add(_gpuText);
            Grid.SetRow(_downText, 1); Grid.SetColumn(_downText, 0); _stripStats.Children.Add(_downText);
            Grid.SetRow(_ramText, 1); Grid.SetColumn(_ramText, 1); _stripStats.Children.Add(_ramText);
            Grid.SetRow(_diskText, 1); Grid.SetColumn(_diskText, 2); _stripStats.Children.Add(_diskText);
            _statsHit = new Border { Child = _stripStats, Padding = new Thickness(0, 0, 5, 0), Background = Brushes.Transparent,
                Cursor = Cursors.Hand, CornerRadius = new CornerRadius(5) };
            Grid.SetColumn(_statsHit, 0); stripGrid.Children.Add(_statsHit);
            var codexStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _stripLogo = CreateLogo(logoGeometry);
            _stripRing = new Ring { Width = 24, Height = 24, Foreground = Accent, Track = BrushOf("#354052") };
            var ringGrid = new Grid { Width = 24, Height = 24, Margin = new Thickness(0, 0, 5, 0) };
            ringGrid.Children.Add(_stripRing);
            var logoGrid = new Grid { Width = 11, Height = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            _stripLogo.Width = 11; _stripLogo.Height = 11; logoGrid.Children.Add(_stripLogo); ringGrid.Children.Add(logoGrid);
            var codexLabels = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
            _stripRemaining = new TextBlock { Text = "-- remaining", FontSize = 9, FontWeight = FontWeights.SemiBold, Foreground = Text };
            _stripAgents = new TextBlock { Text = "0 agents", FontSize = 8, Foreground = Muted };
            codexLabels.Children.Add(_stripRemaining); codexLabels.Children.Add(_stripAgents);
            codexStack.Children.Add(ringGrid); codexStack.Children.Add(codexLabels);
            _codexHit = new Border { Child = codexStack, Padding = new Thickness(5, 1, 2, 1), Background = Brushes.Transparent,
                Cursor = Cursors.Hand, CornerRadius = new CornerRadius(5) };
            Grid.SetColumn(_codexHit, 1); stripGrid.Children.Add(_codexHit);
            _stripRoot.Child = stripGrid;
            HookHover(_statsHit); HookHover(_codexHit);

            _panelRoot = new Border { Width = 360, MaxHeight = 450, Background = Background, CornerRadius = new CornerRadius(13),
                BorderBrush = BrushOf("#2B3547"), BorderThickness = new Thickness(1), Padding = new Thickness(16), SnapsToDevicePixels = true };
            _panelBody = new StackPanel(); _panelRoot.Child = _panelBody;
            _animator = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(45) };
            _animator.Tick += Animate;
            Update(null);
        }

        public void Update(Dictionary<string, object> frame)
        {
            _frame = frame;
            IDictionary<string, object> sys = Obj(frame, "system");
            _upText.Text = "↑ " + Rate(Num(sys, "up_bps"));
            _downText.Text = "↓ " + Rate(Num(sys, "down_bps"));
            _cpuText.Text = "CPU " + Percent(Num(sys, "cpu_pct"));
            _ramText.Text = "RAM " + Percent(Num(sys, "ram_pct"));
            _gpuText.Text = "GPU " + Percent(Num(sys, "gpu_pct"));
            _diskText.Text = "HDD " + Percent(Num(sys, "disk_pct"));
            IDictionary<string, object> codex = Obj(frame, "codex");
            IDictionary<string, object> primary = Obj(codex, "primary");
            IDictionary<string, object> secondary = Obj(codex, "secondary");
            double? chosen = Remaining(primary);
            _remainingAvailable = chosen.HasValue;
            _stripRing.Value = chosen.HasValue ? Clamp(chosen.Value, 0, 100) : 0;
            _stripRing.InvalidateVisual();
            _stripRemaining.Text = chosen.HasValue ? Math.Round(chosen.Value).ToString("0", CultureInfo.InvariantCulture) + "%" : "--";
            IList agents = Arr(codex, "agents");
            _stripAgents.Text = (agents == null ? "0" : agents.Count.ToString(CultureInfo.InvariantCulture)) + " agents";
            _hasAgents = agents != null && agents.Count > 0;
            if (_hasAgents && !_animator.IsEnabled) _animator.Start();
            else if (!_hasAgents && _animator.IsEnabled) { _animator.Stop(); _stripRing.Opacity = 1; }
            if (_panelVisible) RenderPanel();
        }

        public void SetPanelSection(bool codex) { if (_codexSection == codex) return; _codexSection = codex; if (_panelVisible) RenderPanel(); }
        public void SetPanelVisible(bool visible) { if (_panelVisible == visible) return; _panelVisible = visible; if (visible) RenderPanel(); }

        // x is measured from the left edge of Strip in WPF DIPs.
        public bool IsCodexHit(double x) { double start = Strip.ActualWidth - _codexHit.ActualWidth; return x >= (start > 0 ? start : 220); }

        private void RenderPanel()
        {
            ScrollViewer existingScroll = FindScrollViewer(_panelBody);
            if (existingScroll != null) _agentScrollOffset = existingScroll.VerticalOffset;
            _panelBody.Children.Clear();
            IDictionary<string, object> sys = Obj(_frame, "system");
            IDictionary<string, object> codex = Obj(_frame, "codex");
            if (!_codexSection)
            {
                Header("SYSTEM", "Live performance");
                var cards = new UniformGrid { Columns = 3, Margin = new Thickness(0, 14, 0, 0) };
                AddCard(cards, "UPLOAD", Rate(Num(sys, "up_bps")), Green);
                AddCard(cards, "CPU", Percent(Num(sys, "cpu_pct")), Text);
                AddCard(cards, "GPU", Percent(Num(sys, "gpu_pct")), Text);
                AddCard(cards, "DOWNLOAD", Rate(Num(sys, "down_bps")), Accent);
                AddCard(cards, "MEMORY", Memory(sys), Text);
                AddCard(cards, "STORAGE", Percent(Num(sys, "disk_pct")), Text);
                _panelBody.Children.Add(cards);
                return;
            }
            Header("CODEX", "Usage & activity");
            IDictionary<string, object> primary = Obj(codex, "primary"), secondary = Obj(codex, "secondary");
            string plan = StringOr(codex, "plan", "");
            if (!String.IsNullOrWhiteSpace(plan)) _panelBody.Children.Add(Label("PLAN  " + plan, Muted, 9));
            double? current = Remaining(primary);
            var summary = new Grid { Margin = new Thickness(0, 13, 0, 10) };
            summary.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(50) });
            summary.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var ring = new Ring { Width = 42, Height = 42, Value = current.HasValue ? Clamp(current.Value, 0, 100) : 0,
                Foreground = Accent, Track = BrushOf("#303B4E") };
            var pct = new TextBlock { Text = current.HasValue ? Math.Round(current.Value).ToString("0", CultureInfo.InvariantCulture) + "%" : "--",
                Foreground = Text, FontSize = 11, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center };
            var rg = new Grid { Width = 42, Height = 42 }; rg.Children.Add(ring); rg.Children.Add(pct); summary.Children.Add(rg);
            var desc = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            desc.Children.Add(Label(Status(codex, primary, secondary, current), Text, 12, true));
            desc.Children.Add(Label("Primary window · remaining", Muted, 10));
            Grid.SetColumn(desc, 1); summary.Children.Add(desc); _panelBody.Children.Add(summary);
            AddWindow(primary, "Primary window"); AddWindow(secondary, "Secondary window");
            TextBlock title = Label("RECENT USAGE", Muted, 9, true); title.Margin = new Thickness(0, 12, 0, 3); _panelBody.Children.Add(title);
            IList history = Arr(primary, "history");
            if (history == null) history = Arr(codex, "history");
            _panelBody.Children.Add(new HistoryChart(history) { Height = 64, Margin = new Thickness(0, 0, 0, 7) });
            var row = new Grid { Margin = new Thickness(0, 0, 0, 5) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var agents = Arr(codex, "agents");
            var agentCountLabel = Label("AGENTS  " + (agents == null ? "0" : agents.Count.ToString(CultureInfo.InvariantCulture)), Muted, 9, true);
            Grid.SetColumn(agentCountLabel, 0); row.Children.Add(agentCountLabel);
            var cost = Num(codex, "cost_today_usd");
            var costText = cost.HasValue ? "Est. today $" + cost.Value.ToString("0.00", CultureInfo.InvariantCulture) + (Bool(codex, "cost_partial") ? " · partial" : "") : "Est. today unavailable";
            var costLabel = Label(costText, cost.HasValue ? Text : Muted, 9); costLabel.TextAlignment = TextAlignment.Right;
            Grid.SetColumn(costLabel, 1); row.Children.Add(costLabel);
            _panelBody.Children.Add(row);
            var agentScroll = AgentList(agents);
            _panelBody.Children.Add(agentScroll);
            agentScroll.ScrollToVerticalOffset(_agentScrollOffset);
        }

        private void AddWindow(IDictionary<string, object> data, string name)
        {
            var border = new Border { Background = Surface, CornerRadius = new CornerRadius(7), Padding = new Thickness(9, 7, 9, 7), Margin = new Thickness(0, 0, 0, 5) };
            var grid = new Grid(); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var stack = new StackPanel(); stack.Children.Add(Label(name, Text, 10, true));
            double? remaining = Remaining(data);
            stack.Children.Add(Label(remaining.HasValue ? "Resets " + ResetText(Num(data, "reset_at")) + " (" + Countdown(Num(data, "reset_at")) + ")" : "Usage data unavailable", Muted, 9));
            grid.Children.Add(stack);
            var value = Label(remaining.HasValue ? Math.Round(remaining.Value).ToString("0", CultureInfo.InvariantCulture) + "% remaining" : "--", Accent, 10, true);
            Grid.SetColumn(value, 1); grid.Children.Add(value); border.Child = grid; _panelBody.Children.Add(border);
        }

        private ScrollViewer AgentList(IList agents)
        {
            var scroll = new ScrollViewer { MaxHeight = 116, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            scroll.ScrollChanged += delegate(object sender, ScrollChangedEventArgs e) { _agentScrollOffset = e.VerticalOffset; };
            var stack = new StackPanel();
            if (agents == null || agents.Count == 0) stack.Children.Add(Label("No running agents", Muted, 10));
            else foreach (object item in agents)
            {
                IDictionary<string, object> a = item as IDictionary<string, object>;
                if (a == null) continue;
                var g = new Grid { Margin = new Thickness(0, 4, 0, 4) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var left = new StackPanel();
                left.Children.Add(Label(StringOr(a, "title", "Agent"), Text, 10, true));
                left.Children.Add(Label(StringOr(a, "model", "Model unknown") + " · " + StringOr(a, "effort", "effort unknown"), Muted, 9));
                g.Children.Add(left);
                var right = Label(StringOr(a, "estimated_cost", ""), Green, 9); Grid.SetColumn(right, 1); g.Children.Add(right);
                stack.Children.Add(g);
            }
            scroll.Content = stack; return scroll;
        }

        private static ScrollViewer FindScrollViewer(DependencyObject root)
        {
            if (root == null) return null;
            ScrollViewer scroll = root as ScrollViewer; if (scroll != null) return scroll;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            { ScrollViewer found = FindScrollViewer(VisualTreeHelper.GetChild(root, i)); if (found != null) return found; }
            return null;
        }

        private void Header(string eyebrow, string heading)
        {
            var row = new StackPanel(); row.Children.Add(Label(eyebrow, Accent, 9, true));
            row.Children.Add(Label(heading, Text, 16, true)); _panelBody.Children.Add(row);
        }

        private static void AddCard(Panel parent, string title, string value, Brush color)
        {
            var b = new Border { Background = Surface, CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 9, 8, 9), Margin = new Thickness(0, 0, 7, 7) };
            var s = new StackPanel(); s.Children.Add(Label(title, Muted, 9, true)); s.Children.Add(Label(value, color, 15, true)); b.Child = s; parent.Children.Add(b);
        }

        private void HookHover(Border b)
        {
            b.MouseEnter += delegate { AnimateBackground(b, "#29364A"); };
            b.MouseLeave += delegate { AnimateBackground(b, "#171D29"); };
        }

        private static void AnimateBackground(Border b, string color)
        {
            var brush = b.Background as SolidColorBrush;
            if (brush == null || brush.IsFrozen) { brush = new SolidColorBrush(Colors.Transparent); b.Background = brush; }
            Color target = (Color)ColorConverter.ConvertFromString(color);
            brush.BeginAnimation(SolidColorBrush.ColorProperty, new System.Windows.Media.Animation.ColorAnimation(target, TimeSpan.FromMilliseconds(140)));
        }

        private void Animate(object sender, EventArgs e)
        {
            _pulse += 0.045;
            double pulse = 0.62 + (Math.Sin(_pulse) + 1) * 0.19;
            if (_remainingAvailable && _stripRing.Value > 0) { _stripRing.Opacity = pulse; _stripLogo.Opacity = 1; }
            else { _stripRing.Opacity = 1; _stripLogo.Opacity = pulse; }
        }

        private static FrameworkElement CreateLogo(string path)
        {
            if (!String.IsNullOrWhiteSpace(path))
            {
                try
                {
                    var geometry = Geometry.Parse(path);
                    var viewbox = new Viewbox { Stretch = Stretch.Uniform, Child = new Path { Data = geometry, Fill = Text } };
                    return viewbox;
                }
                catch { }
            }
            return new TextBlock { Text = "⌘", FontSize = 13, FontWeight = FontWeights.Bold, Foreground = Accent,
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        }

        private static TextBlock Metric(string value, Brush color)
        { return new TextBlock { Text = value, FontSize = 9, FontWeight = FontWeights.SemiBold, Foreground = color, VerticalAlignment = VerticalAlignment.Center }; }
        private static FrameworkElement Spacer(double width) { return new Border { Width = width }; }
        private static TextBlock Label(string value, Brush color, double size, bool bold = false)
        { return new TextBlock { Text = value, Foreground = color, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis }; }
        private static Brush BrushOf(string value) { return (Brush)new BrushConverter().ConvertFromString(value); }
        private static IDictionary<string, object> Obj(IDictionary<string, object> d, string key)
        { if (d == null || !d.ContainsKey(key)) return null; return d[key] as IDictionary<string, object>; }
        private static IList Arr(IDictionary<string, object> d, string key)
        { if (d == null || !d.ContainsKey(key)) return null; return d[key] as IList; }
        private static double? Num(IDictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return null;
            try { return Convert.ToDouble(d[key], CultureInfo.InvariantCulture); } catch { return null; }
        }
        private static bool Bool(IDictionary<string, object> d, string key)
        { return d != null && d.ContainsKey(key) && d[key] != null && Convert.ToBoolean(d[key], CultureInfo.InvariantCulture); }
        private static string StringOr(IDictionary<string, object> d, string key, string fallback)
        { return d != null && d.ContainsKey(key) && d[key] != null ? Convert.ToString(d[key], CultureInfo.InvariantCulture) : fallback; }
        private static string Percent(double? d) { return d.HasValue ? Math.Round(d.Value).ToString("0", CultureInfo.InvariantCulture) + "%" : "--"; }
        private static string Rate(double? bps)
        {
            if (!bps.HasValue || bps.Value < 0) return "--";
            double n = bps.Value; string[] units = { "B/s", "KB/s", "MB/s", "GB/s" }; int i = 0;
            while (n >= 1000 && i < units.Length - 1) { n /= 1000; i++; }
            return n.ToString(n >= 100 ? "0" : "0.0", CultureInfo.InvariantCulture) + " " + units[i];
        }
        private static string Memory(IDictionary<string, object> sys)
        {
            double? used = Num(sys, "ram_used"), total = Num(sys, "ram_total");
            if (!used.HasValue || !total.HasValue || total.Value <= 0) return Percent(Num(sys, "ram_pct"));
            double ug = used.Value / (1024 * 1024 * 1024), tg = total.Value / (1024 * 1024 * 1024);
            return Math.Round(ug).ToString("0", CultureInfo.InvariantCulture) + " / " + Math.Round(tg).ToString("0", CultureInfo.InvariantCulture) + " GiB";
        }
        private static string Bytes(double bytes)
        { string[] units = { "B", "KB", "MB", "GB", "TB" }; int i = 0; while (bytes >= 1024 && i < units.Length - 1) { bytes /= 1024; i++; } return bytes.ToString(bytes >= 100 ? "0" : "0.0", CultureInfo.InvariantCulture) + " " + units[i]; }
        private static double Clamp(double x, double lo, double hi) { return Math.Max(lo, Math.Min(hi, x)); }
        private static string Status(IDictionary<string, object> codex, IDictionary<string, object> p, IDictionary<string, object> s, double? current)
        {
            string status = StringOr(codex, "status", "");
            if (!String.IsNullOrEmpty(status)) return status;
            if (!current.HasValue)
            {
                double? reset = Num(p, "reset_at");
                return reset.HasValue && reset.Value <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() ? "Window expired" : "Usage unknown";
            }
            return "Usage available";
        }
        private static double? Remaining(IDictionary<string, object> data)
        {
            double? used = Num(data, "used_pct");
            if (!used.HasValue) return null;
            double? reset = Num(data, "reset_at");
            if (reset.HasValue && reset.Value <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return null;
            return Clamp(100 - used.Value, 0, 100);
        }
        private static string ResetText(double? unix)
        {
            if (!unix.HasValue) return "time unavailable";
            try { DateTime local = DateTimeOffset.FromUnixTimeSeconds((long)unix.Value).ToLocalTime().DateTime; return local.ToString("ddd, MMM d · HH:mm", CultureInfo.CurrentCulture); }
            catch { return "time unavailable"; }
        }
        private static string Duration(double min)
        { if (min < 0) min = 0; TimeSpan t = TimeSpan.FromMinutes(min); return t.TotalDays >= 1 ? ((int)t.TotalDays) + "d " + t.Hours + "h" : ((int)t.TotalHours) + "h " + t.Minutes + "m"; }
        private static string Countdown(double? unix)
        { if (!unix.HasValue) return "reset unknown"; double minutes = (unix.Value - DateTimeOffset.UtcNow.ToUnixTimeSeconds()) / 60.0; return minutes <= 0 ? "expired" : "in " + Duration(minutes); }

        private sealed class Ring : FrameworkElement
        {
            public double Value { get; set; }
            public Brush Foreground { get; set; }
            public Brush Track { get; set; }
            protected override void OnRender(DrawingContext dc)
            {
                base.OnRender(dc);
                double size = Math.Min(ActualWidth, ActualHeight), stroke = Math.Max(2, size * 0.11), r = (size - stroke) / 2;
                Point c = new Point(ActualWidth / 2, ActualHeight / 2);
                dc.DrawEllipse(null, new Pen(Track ?? Brushes.Gray, stroke), c, r, r);
                if (Value <= 0) return;
                double angle = Clamp(Value, 0, 100) * 3.6;
                Brush ringBrush = Foreground ?? Brushes.DodgerBlue;
                if (angle >= 359.999)
                {
                    dc.DrawEllipse(null, new Pen(ringBrush, stroke), c, r, r);
                    return;
                }
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    int steps = Math.Max(2, (int)Math.Ceiling(angle / 4));
                    for (int i = 0; i <= steps; i++)
                    {
                        double a = (-90 + angle * i / steps) * Math.PI / 180.0;
                        Point p = new Point(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a));
                        if (i == 0) ctx.BeginFigure(p, false, false); else ctx.LineTo(p, true, false);
                    }
                }
                geo.Freeze();
                dc.DrawGeometry(null, new Pen(ringBrush, stroke) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, geo);
            }
        }

        private sealed class HistoryChart : FrameworkElement
        {
            private readonly IList _history;
            public HistoryChart(IList history) { _history = history; }
            protected override void OnRender(DrawingContext dc)
            {
                base.OnRender(dc);
                double w = ActualWidth, h = ActualHeight, plotHeight = h - 15;
                for (int i = 1; i <= 3; i++)
                { double y = plotHeight * i / 4; dc.DrawLine(new Pen(BrushOf("#263041"), 1), new Point(0, y), new Point(w, y)); }
                var samples = new List<HistoryPoint>();
                if (_history != null) foreach (object row in _history)
                {
                    IDictionary<string, object> d = row as IDictionary<string, object>; if (d == null) continue;
                    double? rem = Num(d, "remaining"); if (!rem.HasValue) continue;
                    samples.Add(new HistoryPoint { At = Num(d, "at"), Remaining = rem.Value });
                }
                if (samples.Count < 2)
                {
                    var text = new FormattedText("No history yet", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                        new Typeface("Segoe UI"), 10, Muted, VisualTreeHelper.GetDpi(this).PixelsPerDip);
                    dc.DrawText(text, new Point((w - text.Width) / 2, (h - text.Height) / 2)); return;
                }
                double minAt = samples[0].At.HasValue ? samples[0].At.Value : 0;
                double maxAt = samples[samples.Count - 1].At.HasValue ? samples[samples.Count - 1].At.Value : samples.Count - 1;
                bool hasTimes = samples[0].At.HasValue && samples[samples.Count - 1].At.HasValue && maxAt > minAt;
                var points = new List<Point>();
                for (int i = 0; i < samples.Count; i++)
                {
                    double fraction = hasTimes ? (samples[i].At.Value - minAt) / (maxAt - minAt) : (double)i / Math.Max(1, samples.Count - 1);
                    double y = plotHeight - Clamp(samples[i].Remaining, 0, 100) * (plotHeight - 4) / 100 - 2;
                    points.Add(new Point(Clamp(fraction, 0, 1) * w, y));
                }
                var g = new StreamGeometry();
                using (var ctx = g.Open()) { ctx.BeginFigure(points[0], false, false); for (int i = 1; i < points.Count; i++) ctx.LineTo(points[i], true, false); }
                g.Freeze(); dc.DrawGeometry(null, new Pen(Accent, 2), g);
                foreach (Point p in points) dc.DrawEllipse(Accent, null, p, 2, 2);
                if (hasTimes)
                {
                    var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
                    string first = DateTimeOffset.FromUnixTimeSeconds((long)minAt).ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture);
                    string last = DateTimeOffset.FromUnixTimeSeconds((long)maxAt).ToLocalTime().ToString("HH:mm", CultureInfo.CurrentCulture);
                    var left = new FormattedText(first, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 8, Muted, dpi);
                    var right = new FormattedText(last, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 8, Muted, dpi);
                    dc.DrawText(left, new Point(0, plotHeight + 1)); dc.DrawText(right, new Point(Math.Max(0, w - right.Width), plotHeight + 1));
                }
            }
            private sealed class HistoryPoint { public double? At; public double Remaining; }
        }
    }
}
