// Compact taskbar island and scrollable detail panel. C# 5 / .NET Framework 4.8.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Markup;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace BetterMonitor
{
    public sealed class MonitorView
    {
        private readonly Border _stripRoot;
        private readonly Grid _stripGrid;
        private readonly UniformGrid _metrics;
        private readonly Border _codexHit;
        private readonly Ring _stripRing;
        private readonly TextBlock _stripRemaining;
        private readonly TextBlock _stripAgents;
        private readonly Border _halo;
        private readonly Border _panelRoot;
        private readonly StackPanel _panelBody;
        private readonly Button _systemTab, _agentsTab;
        private readonly DispatcherTimer _animator;
        private Dictionary<string, object> _frame;
        private Preferences _preferences;
        private bool _codexSection = true, _panelVisible, _active;
        private double _pulse;
        private double _agentScrollOffset;
        private bool _pluginMode;

        private static readonly Brush Background = BrushOf("#171715");
        private static readonly Brush Surface = BrushOf("#232320");
        private static readonly Brush SurfaceRaised = BrushOf("#2C2B27");
        private static readonly Brush Muted = BrushOf("#B3B0A7");
        private static readonly Brush Text = BrushOf("#F4F1E9");
        private static readonly Brush Accent = BrushOf("#D8B77A");
        private static readonly Brush Green = BrushOf("#8DD4AE");
        private static readonly Brush Orange = BrushOf("#F2A96D");

        public FrameworkElement Strip { get { return _stripRoot; } }
        public FrameworkElement Panel { get { return _panelRoot; } }
        public event EventHandler DismissRequested;

        public MonitorView() : this(null) { }
        public MonitorView(string logoGeometry)
        {
            _preferences = new Preferences();
            _stripRoot = new Border { Width = 294, Height = 38, CornerRadius = new CornerRadius(19),
                Background = BrushOf("#252521"), BorderBrush = BrushOf("#49473F"), BorderThickness = new Thickness(1),
                Padding = new Thickness(9, 4, 8, 4), SnapsToDevicePixels = true };
            _stripGrid = new Grid();
            _stripGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _stripGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _stripRoot.Child = _stripGrid;
            _halo = new Border { CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent,
                IsHitTestVisible = false, Margin = new Thickness(-3) };
            Grid.SetColumnSpan(_halo, 2); _stripGrid.Children.Add(_halo);
            _metrics = new UniformGrid { Columns = 3, Rows = 2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -1, 0, -1) };
            Grid.SetColumn(_metrics, 0); _stripGrid.Children.Add(_metrics);
            var codex = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var ringGrid = new Grid { Width = 25, Height = 25, Margin = new Thickness(4, 0, 5, 0) };
            _stripRing = new Ring { Width = 25, Height = 25, Foreground = Accent, Track = BrushOf("#49473F") }; ringGrid.Children.Add(_stripRing);
            var mark = CreateMark(logoGeometry); mark.Width = 10; mark.Height = 10; mark.HorizontalAlignment = HorizontalAlignment.Center; mark.VerticalAlignment = VerticalAlignment.Center;
            ringGrid.Children.Add(mark); codex.Children.Add(ringGrid);
            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            _stripRemaining = new TextBlock { Text = "--", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = Text };
            _stripAgents = new TextBlock { Text = "Usage", FontSize = 8, Foreground = Muted };
            labels.Children.Add(_stripRemaining); labels.Children.Add(_stripAgents); codex.Children.Add(labels);
            _codexHit = new Border { Child = codex, Padding = new Thickness(2, 0, 1, 0), Background = Brushes.Transparent, Cursor = Cursors.Hand, CornerRadius = new CornerRadius(14) };
            Grid.SetColumn(_codexHit, 1); _stripGrid.Children.Add(_codexHit); HookHover(_codexHit);

            _panelRoot = new Border { Width = 360, MaxHeight = 450, Background = Background, CornerRadius = new CornerRadius(16),
                BorderBrush = BrushOf("#45433B"), BorderThickness = new Thickness(1), Padding = new Thickness(15), SnapsToDevicePixels = true };
            _panelBody = new StackPanel();
            var scroll = new ScrollViewer { MaxHeight = 418, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(0, 0, 2, 0) };
            string barStyle = "<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{x:Type ScrollBar}'>" +
                "<Setter Property='Width' Value='7'/><Setter Property='Background' Value='#282722'/><Setter Property='Foreground' Value='#D8B77A'/>" +
                "<Setter Property='Template'><Setter.Value><ControlTemplate TargetType='{x:Type ScrollBar}'><Grid Background='{TemplateBinding Background}'>" +
                "<Track x:Name='PART_Track' Minimum='{TemplateBinding Minimum}' Maximum='{TemplateBinding Maximum}' Value='{TemplateBinding Value}' ViewportSize='{TemplateBinding ViewportSize}'>" +
                "<Track.Thumb><Thumb Background='#817B6D' BorderBrush='#555249' BorderThickness='1' Margin='1'><Thumb.Template><ControlTemplate TargetType='{x:Type Thumb}'>" +
                "<Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='3'/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb></Track></Grid></ControlTemplate></Setter.Value></Setter></Style>";
            scroll.Resources.Add(typeof(ScrollBar), XamlReader.Parse(barStyle));
            scroll.Content = _panelBody;
            var panelStack = new Grid();
            panelStack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); panelStack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var topBar = new Grid { Margin = new Thickness(0, 0, 0, 7) };
            topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var tabs = new StackPanel { Orientation = Orientation.Horizontal };
            _systemTab = new Button { Content = "System", Padding = new Thickness(9, 3, 9, 3), Margin = new Thickness(0, 0, 4, 0), BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
            _agentsTab = new Button { Content = "Agents", Padding = new Thickness(9, 3, 9, 3), Margin = new Thickness(0), BorderThickness = new Thickness(1), Cursor = Cursors.Hand };
            AutomationProperties.SetName(_systemTab, "System details"); AutomationProperties.SetAutomationId(_systemTab, "DashboardSystemTab");
            AutomationProperties.SetName(_agentsTab, "Agent details"); AutomationProperties.SetAutomationId(_agentsTab, "DashboardAgentsTab");
            _systemTab.Click += delegate { SetPanelSection(false); }; _agentsTab.Click += delegate { SetPanelSection(true); };
            tabs.Children.Add(_systemTab); tabs.Children.Add(_agentsTab); topBar.Children.Add(tabs);
            var close = new Button { Content = "Dismiss", Padding = new Thickness(9, 3, 9, 3), Background = SurfaceRaised, Foreground = Text, BorderBrush = BrushOf("#555249"), BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0), Cursor = Cursors.Hand };
            AutomationProperties.SetName(close, "Dismiss dashboard"); AutomationProperties.SetAutomationId(close, "DashboardDismissButton");
            close.Click += delegate { EventHandler handler = DismissRequested; if (handler != null) handler(this, EventArgs.Empty); };
            Grid.SetColumn(close, 1); topBar.Children.Add(close); panelStack.Children.Add(topBar); Grid.SetRow(scroll, 1); panelStack.Children.Add(scroll); _panelRoot.Child = panelStack;
            UpdatePanelTabs();
            _animator = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(55) };
            _animator.Tick += Animate;
            Update(null);
        }

        public void SetPluginMode(bool enabled)
        {
            _pluginMode = enabled;
            _systemTab.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
            SetPanelSection(true);
        }

        public void ApplyPreferences(Preferences preferences)
        {
            if (preferences == null) return;
            _preferences = preferences.Clone();
            _panelRoot.SetValue(TextElement.FontSizeProperty, _preferences.PluginFontSizePt > 0 ? _preferences.PluginFontSizePt * 96.0 / 72.0 : 12.0);
            BuildStripMetrics();
            UpdateActivity();
            if (_panelVisible) RenderPanel();
        }

        public void Update(Dictionary<string, object> frame)
        {
            _frame = frame;
            BuildStripMetrics();
            IDictionary<string, object> codex = Obj(frame, "codex"), primary = Obj(codex, "primary");
            double? remaining = Remaining(primary);
            _stripRing.Value = remaining.HasValue ? Clamp(remaining.Value, 0, 100) : 0;
            _stripRing.InvalidateVisual();
            _stripRemaining.Text = remaining.HasValue ? Math.Round(remaining.Value).ToString("0", CultureInfo.InvariantCulture) + "%" : "--";
            IList agents = Arr(codex, "agents"); IList providers = Arr(frame, "providers");
            int count = agents == null ? 0 : agents.Count;
            if (providers != null) foreach (object p in providers) { var d = p as IDictionary<string, object>; if (d != null && Bool(d, "available")) count += IntValue(d, "active_count"); }
            _stripAgents.Text = count.ToString(CultureInfo.InvariantCulture) + " active";
            _stripAgents.Visibility = _preferences.ShowAgents ? Visibility.Visible : Visibility.Collapsed;
            UpdateActivity();
            if (_panelVisible) RenderPanel();
        }

        public void SetPanelSection(bool codex) { if (_codexSection == codex) return; _codexSection = codex; UpdatePanelTabs(); if (_panelVisible) RenderPanel(); }
        public void SetPanelVisible(bool visible) { if (_panelVisible == visible) return; _panelVisible = visible; if (visible) RenderPanel(); }
        public bool IsCodexHit(double x) { double start = _stripRoot.ActualWidth - _codexHit.ActualWidth; return x >= (start > 0 ? start : 220); }

        private void UpdatePanelTabs()
        {
            if (_systemTab == null || _agentsTab == null) return;
            _systemTab.Background = _codexSection ? Surface : Accent; _systemTab.Foreground = _codexSection ? Muted : BrushOf("#24231F");
            _systemTab.BorderBrush = _codexSection ? BrushOf("#45433B") : Accent;
            _agentsTab.Background = _codexSection ? Accent : Surface; _agentsTab.Foreground = _codexSection ? BrushOf("#24231F") : Muted;
            _agentsTab.BorderBrush = _codexSection ? Accent : BrushOf("#45433B");
        }

        private void BuildStripMetrics()
        {
            _metrics.Children.Clear();
            var sys = Obj(_frame, "system");
            if (_preferences.ShowNetwork) { AddMetric("↑", Rate(Num(sys, "up_bps")), Green); AddMetric("↓", Rate(Num(sys, "down_bps")), BrushOf("#6B8C88")); }
            if (_preferences.ShowCpu) AddMetric("CPU", Percent(Num(sys, "cpu_pct")), Text);
            if (_preferences.ShowRam) AddMetric("RAM", Percent(Num(sys, "ram_pct")), Text);
            if (_preferences.ShowGpu) AddMetric("GPU", Percent(Num(sys, "gpu_pct")), Text);
            if (_preferences.ShowDisk) AddMetric("DSK", Percent(Num(sys, "disk_pct")), Text);
            if (_metrics.Children.Count == 0)
            {
                var idle = new TextBlock { Text = "METRICS OFF", FontSize = 8, FontWeight = FontWeights.SemiBold, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center };
                _metrics.Children.Add(idle);
            }
            _stripRoot.Visibility = _preferences.ShowStrip ? Visibility.Visible : Visibility.Collapsed;
        }

        private void AddMetric(string name, string value, Brush color)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            row.Children.Add(new TextBlock { Text = name, FontSize = 7, FontWeight = FontWeights.SemiBold, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 2, 0) });
            row.Children.Add(new TextBlock { Text = value, FontSize = 8, FontWeight = FontWeights.SemiBold, Foreground = color, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            _metrics.Children.Add(row);
        }

        private void RenderPanel()
        {
            ScrollViewer scroll = FindScroll(_panelRoot); if (scroll != null) _agentScrollOffset = scroll.VerticalOffset;
            _panelBody.Children.Clear();
            IDictionary<string, object> sys = Obj(_frame, "system"), codex = Obj(_frame, "codex");
            if (_codexSection)
            {
                bool codexEnabled = Array.IndexOf(_preferences.Providers ?? new string[0], "codex") >= 0;
                if (!codexEnabled)
                {
                    Header("AGENTS", "Provider activity");
                    if (_pluginMode || _preferences.ShowAgents) _panelBody.Children.Add(AgentList(null, Arr(_frame, "providers")));
                    else _panelBody.Children.Add(Label("Agent activity is hidden in Appearance settings.", Muted, 10));
                return;
                }
                Header("USAGE", "Codex allowance");
                IDictionary<string, object> primary = Obj(codex, "primary"), secondary = Obj(codex, "secondary");
                string plan = StringOr(codex, "plan", "");
                if (!String.IsNullOrWhiteSpace(plan)) _panelBody.Children.Add(Label("PLAN   " + plan, Muted, 9));
                double? rem = Remaining(primary);
                var summary = new Grid { Margin = new Thickness(0, 12, 0, 9) };
                summary.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) }); summary.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var ring = new Ring { Width = 40, Height = 40, Value = rem.HasValue ? Clamp(rem.Value, 0, 100) : 0, Foreground = Accent, Track = BrushOf("#49473F") };
                var pct = Label(rem.HasValue ? Math.Round(rem.Value).ToString("0", CultureInfo.InvariantCulture) + "%" : "--", Text, 10, true);
                pct.HorizontalAlignment = HorizontalAlignment.Center; pct.VerticalAlignment = VerticalAlignment.Center;
                var ringBox = new Grid { Width = 40, Height = 40 }; ringBox.Children.Add(ring); ringBox.Children.Add(pct); summary.Children.Add(ringBox);
                var details = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                details.Children.Add(Label(Status(codex, primary, rem), Text, 12, true)); details.Children.Add(Label("Primary window · remaining", Muted, 9));
                Grid.SetColumn(details, 1); summary.Children.Add(details); _panelBody.Children.Add(summary);
                if (_pluginMode || _preferences.ShowGraph)
                {
                    AddWindow(primary, "Primary window"); AddWindow(secondary, "Secondary window");
                    _panelBody.Children.Add(Label("USAGE TIMELINE", Muted, 9, true));
                    IList history = Arr(primary, "history") ?? Arr(codex, "history");
                    _panelBody.Children.Add(new HistoryChart(history) { Height = 82, Margin = new Thickness(0, 4, 0, 7) });
                }
                IList agents = Arr(codex, "agents"); IList providers = Arr(_frame, "providers");
                if (_pluginMode || _preferences.ShowAgents)
                {
                    int rowCount = (agents == null ? 0 : agents.Count) + (providers == null ? 0 : providers.Count);
                    _panelBody.Children.Add(SectionLine("AGENTS & PROVIDERS", rowCount.ToString(CultureInfo.InvariantCulture)));
                    _panelBody.Children.Add(AgentList(agents, providers));
                }
                if (_pluginMode || _preferences.ShowCost)
                {
                    double? cost = Num(codex, "cost_today_usd");
                    _panelBody.Children.Add(Label(cost.HasValue ? "Estimated today   $" + cost.Value.ToString("0.00", CultureInfo.InvariantCulture) + (Bool(codex, "cost_partial") ? " · partial" : "") : "Estimated cost unavailable", cost.HasValue ? Text : Muted, 9));
                }
            }
            else
            {
                Header("SYSTEM", "Live performance");
                var cards = new UniformGrid { Columns = 2, Margin = new Thickness(0, 12, 0, 0) };
                if (_preferences.ShowNetwork) { AddCard(cards, "UPLOAD", Rate(Num(sys, "up_bps")), Green); AddCard(cards, "DOWNLOAD", Rate(Num(sys, "down_bps")), Accent); }
                if (_preferences.ShowCpu) AddCard(cards, "PROCESSOR", Percent(Num(sys, "cpu_pct")), Text);
                if (_preferences.ShowRam) AddCard(cards, "MEMORY", Memory(sys), Text);
                if (_preferences.ShowGpu) AddCard(cards, "GRAPHICS", Percent(Num(sys, "gpu_pct")), Text);
                if (_preferences.ShowDisk) AddCard(cards, "STORAGE", Percent(Num(sys, "disk_pct")), Text);
                if (cards.Children.Count == 0) cards.Children.Add(Label("All system metrics are hidden in Appearance settings.", Muted, 10));
                _panelBody.Children.Add(cards);
            }
            if (scroll != null) scroll.ScrollToVerticalOffset(_agentScrollOffset);
        }

        private void AddWindow(IDictionary<string, object> data, string name)
        {
            var border = new Border { Background = Surface, CornerRadius = new CornerRadius(9), Padding = new Thickness(9, 7, 9, 7), Margin = new Thickness(0, 0, 0, 5) };
            var grid = new Grid(); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel(); left.Children.Add(Label(name, Text, 10, true));
            left.Children.Add(Label(Num(data, "reset_at").HasValue ? "Resets " + ResetText(Num(data, "reset_at")) + " (" + Countdown(Num(data, "reset_at")) + ")" : "Reset time unknown", Muted, 9));
            grid.Children.Add(left); var rem = Remaining(data); var right = Label(rem.HasValue ? Math.Round(rem.Value).ToString("0", CultureInfo.InvariantCulture) + "% left" : "--", Accent, 10, true);
            Grid.SetColumn(right, 1); grid.Children.Add(right); border.Child = grid; _panelBody.Children.Add(border);
        }

        private StackPanel AgentList(IList codexAgents, IList providers)
        {
            var stack = new StackPanel(); int rows = 0;
            if (codexAgents != null) foreach (object item in codexAgents)
            {
                IDictionary<string, object> a = item as IDictionary<string, object>; if (a == null) continue;
                stack.Children.Add(AgentRow(StringOr(a, "title", "Codex agent"), StringOr(a, "model", "Model unknown") + " · " + StringOr(a, "effort", "effort unknown"), StringOr(a, "estimated_cost", ""), true)); rows++;
            }
            if (providers != null) foreach (object item in providers)
            {
                IDictionary<string, object> p = item as IDictionary<string, object>; if (p == null) continue;
                string name = StringOr(p, "name", StringOr(p, "id", "Provider"));
                bool available = Bool(p, "available");
                string status = StringOr(p, "status", available ? "Available" : "Unavailable");
                double? tokens = Num(p, "tokens_today"); double? count = Num(p, "active_count");
                string tokenLabel = tokens.HasValue ? FormatCount(tokens.Value) + (Bool(p, "tokens_partial") ? " observed tokens" : " tokens today") : "Tokens unknown";
                string quota = StringOr(p, "quota_label", "");
                string known = tokenLabel + (String.IsNullOrWhiteSpace(quota) ? "" : " · " + quota) + " · " + (count.HasValue ? count.Value.ToString("0", CultureInfo.InvariantCulture) + " active" : "Activity unknown");
                string model = StringOr(p, "model", "Model unknown");
                stack.Children.Add(AgentRow(name, status + " · " + model + "\n" + known, "", available)); rows++;
            }
            if (rows == 0) stack.Children.Add(Label("No agent activity reported", Muted, 10));
            return stack;
        }

        private FrameworkElement AgentRow(string title, string detail, string value, bool active)
        {
            double gap = _pluginMode ? _preferences.PluginAgentGap : 0;
            double pad = _pluginMode ? _preferences.PluginAgentPadding : 0;
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) }); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var dot = new Ellipse { Width = 5, Height = 5, Fill = active ? Green : Muted, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 0, 0) }; grid.Children.Add(dot);
            var left = new StackPanel { Margin = new Thickness(5, 0, 6, 0) }; left.Children.Add(Label(title, Text, 10, true)); var detailText = Label(detail, Muted, 8); detailText.TextWrapping = TextWrapping.Wrap; left.Children.Add(detailText); Grid.SetColumn(left, 1); grid.Children.Add(left);
            var right = Label(value, Green, 9, true); Grid.SetColumn(right, 2); grid.Children.Add(right);
            return new Border { Child = grid, Padding = new Thickness(pad), Margin = new Thickness(0, gap / 2.0, 2, gap / 2.0) };
        }

        private void Header(string overline, string title)
        { var s = new StackPanel(); s.Children.Add(Label(overline, Accent, 9, true)); s.Children.Add(Label(title, Text, 16, true)); _panelBody.Children.Add(s); }
        private FrameworkElement SectionLine(string title, string count)
        {
            var g = new Grid { Margin = new Thickness(0, 8, 0, 1) }; g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(Label(title, Muted, 9, true)); var c = Label(count, Accent, 9, true); Grid.SetColumn(c, 1); g.Children.Add(c); return g;
        }
        private void AddCard(Panel parent, string title, string value, Brush color)
        { var b = new Border { Background = Surface, CornerRadius = new CornerRadius(9), Padding = new Thickness(10, 8, 8, 8), Margin = new Thickness(0, 0, 7, 7) }; var s = new StackPanel(); s.Children.Add(Label(title, Muted, 8, true)); s.Children.Add(Label(value, color, 14, true)); b.Child = s; parent.Children.Add(b); }
        private void HookHover(Border b)
        {
            b.MouseEnter += delegate { if (_preferences.Animations && _preferences.HoverDetails) AnimateBackground(b, "#3A382F"); };
            b.MouseLeave += delegate { if (_preferences.Animations) AnimateBackground(b, "#252521"); };
        }
        private static void AnimateBackground(Border b, string color)
        { var brush = b.Background as SolidColorBrush; if (brush == null || brush.IsFrozen) { brush = new SolidColorBrush(Colors.Transparent); b.Background = brush; } brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation((Color)ColorConverter.ConvertFromString(color), TimeSpan.FromMilliseconds(150))); }
        private void UpdateActivity()
        {
            if (_pluginMode) { _animator.Stop(); return; }
            IDictionary<string, object> codex = Obj(_frame, "codex"); IList agents = Arr(codex, "agents"), providers = Arr(_frame, "providers");
            _active = agents != null && agents.Count > 0;
            if (providers != null) foreach (object item in providers) { var p = item as IDictionary<string, object>; if (p != null && IntValue(p, "active_count") > 0) _active = true; }
            if (_preferences.Animations && _active) { if (!_animator.IsEnabled) _animator.Start(); }
            else { _animator.Stop(); _stripRing.Opacity = 1; _halo.BorderBrush = Brushes.Transparent; }
        }
        private void Animate(object sender, EventArgs e)
        {
            if (!_preferences.Animations || !_active) { _animator.Stop(); return; }
            _pulse += 0.06; double level = 0.45 + (Math.Sin(_pulse) + 1) * 0.22;
            _stripRing.Opacity = level; _halo.BorderBrush = new SolidColorBrush(Color.FromArgb((byte)(30 + level * 35), 181, 139, 77));
        }
        private static FrameworkElement CreateMark(string geometry)
        {
            if (!String.IsNullOrWhiteSpace(geometry)) try { return new Viewbox { Stretch = Stretch.Uniform, Child = new Path { Data = Geometry.Parse(geometry), Fill = BrushOf("#8B744A") } }; } catch { }
            return new TextBlock { Text = "●", FontSize = 9, Foreground = Accent, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        }

        private static ScrollViewer FindScroll(DependencyObject root)
        { if (root == null) return null; var s = root as ScrollViewer; if (s != null) return s; for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) { var found = FindScroll(VisualTreeHelper.GetChild(root, i)); if (found != null) return found; } return null; }
        private TextBlock Label(string value, Brush color, double size, bool bold = false)
        { double scale = _pluginMode && _preferences.PluginFontSizePt > 0 ? (_preferences.PluginFontSizePt * 96.0 / 72.0) / 12.0 : 1.0; return new TextBlock { Text = value, Foreground = color, FontSize = size * scale, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis, FontFamily = new FontFamily("Segoe UI") }; }
        private static Brush BrushOf(string value) { var b = (Brush)new BrushConverter().ConvertFromString(value); b.Freeze(); return b; }
        private static IDictionary<string, object> Obj(IDictionary<string, object> d, string key) { return d != null && d.ContainsKey(key) ? d[key] as IDictionary<string, object> : null; }
        private static IList Arr(IDictionary<string, object> d, string key) { return d != null && d.ContainsKey(key) ? d[key] as IList : null; }
        private static double? Num(IDictionary<string, object> d, string key) { if (d == null || !d.ContainsKey(key) || d[key] == null) return null; try { return Convert.ToDouble(d[key], CultureInfo.InvariantCulture); } catch { return null; } }
        private static int IntValue(IDictionary<string, object> d, string key) { double? n = Num(d, key); return n.HasValue ? (int)n.Value : 0; }
        private static bool Bool(IDictionary<string, object> d, string key) { return d != null && d.ContainsKey(key) && d[key] != null && Convert.ToBoolean(d[key], CultureInfo.InvariantCulture); }
        private static string StringOr(IDictionary<string, object> d, string key, string fallback) { return d != null && d.ContainsKey(key) && d[key] != null ? Convert.ToString(d[key], CultureInfo.InvariantCulture) : fallback; }
        private static string Percent(double? d) { return d.HasValue ? Math.Round(d.Value).ToString("0", CultureInfo.InvariantCulture) + "%" : "--"; }
        private static string Rate(double? bps) { if (!bps.HasValue || bps.Value < 0) return "--"; double n = bps.Value; string[] u = { "B/s", "KB/s", "MB/s", "GB/s" }; int i = 0; while (n >= 1000 && i < u.Length - 1) { n /= 1000; i++; } return n.ToString(n >= 100 ? "0" : "0.0", CultureInfo.InvariantCulture) + u[i]; }
        private static string Memory(IDictionary<string, object> s) { double? used = Num(s, "ram_used"), total = Num(s, "ram_total"); return used.HasValue && total.HasValue && total.Value > 0 ? (used.Value / 1073741824).ToString("0.0", CultureInfo.InvariantCulture) + " / " + (total.Value / 1073741824).ToString("0.0", CultureInfo.InvariantCulture) + " GiB" : Percent(Num(s, "ram_pct")); }
        private static string FormatCount(double n) { return n >= 1000000 ? (n / 1000000).ToString("0.#", CultureInfo.InvariantCulture) + "M" : n >= 1000 ? (n / 1000).ToString("0.#", CultureInfo.InvariantCulture) + "K" : n.ToString("0", CultureInfo.InvariantCulture); }
        private static double Clamp(double x, double lo, double hi) { return Math.Max(lo, Math.Min(hi, x)); }
        private static double? Remaining(IDictionary<string, object> d) { double? used = Num(d, "used_pct"); if (!used.HasValue) return null; double? reset = Num(d, "reset_at"); if (reset.HasValue && reset.Value <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return null; return Clamp(100 - used.Value, 0, 100); }
        private static string Status(IDictionary<string, object> codex, IDictionary<string, object> primary, double? current)
        { string s = StringOr(codex, "status", ""); if (!String.IsNullOrEmpty(s)) return s; if (!current.HasValue) return "Usage unknown"; return "Allowance available"; }
        private static string ResetText(double? unix) { if (!unix.HasValue) return "time unknown"; try { return DateTimeOffset.FromUnixTimeSeconds((long)unix.Value).ToLocalTime().ToString("ddd, MMM d · HH:mm", CultureInfo.CurrentCulture); } catch { return "time unknown"; } }
        private static string Countdown(double? unix)
        {
            if (!unix.HasValue || Double.IsNaN(unix.Value) || Double.IsInfinity(unix.Value) ||
                unix.Value < -62135596800.0 || unix.Value > 253402300799.0) return "countdown unknown";
            double minutes = (unix.Value - DateTimeOffset.UtcNow.ToUnixTimeSeconds()) / 60.0;
            if (minutes <= 0) return "expired";
            if (minutes > TimeSpan.MaxValue.TotalMinutes) return "countdown unknown";
            TimeSpan t = TimeSpan.FromMinutes(minutes);
            return t.TotalDays >= 1 ? "in " + (int)t.TotalDays + "d " + t.Hours + "h" : "in " + (int)t.TotalHours + "h " + t.Minutes + "m";
        }

        private sealed class Ring : FrameworkElement
        {
            public double Value { get; set; } public Brush Foreground { get; set; } public Brush Track { get; set; }
            protected override void OnRender(DrawingContext dc)
            {
                double size = Math.Min(ActualWidth, ActualHeight), stroke = Math.Max(2, size * .11), r = (size - stroke) / 2; Point c = new Point(ActualWidth / 2, ActualHeight / 2);
                dc.DrawEllipse(null, new Pen(Track ?? Brushes.Gray, stroke), c, r, r); if (Value <= 0) return; double angle = Clamp(Value, 0, 100) * 3.6;
                if (angle >= 359.999) { dc.DrawEllipse(null, new Pen(Foreground ?? Brushes.Goldenrod, stroke), c, r, r); return; }
                var g = new StreamGeometry(); using (var ctx = g.Open()) { int steps = Math.Max(2, (int)Math.Ceiling(angle / 4)); for (int i = 0; i <= steps; i++) { double a = (-90 + angle * i / steps) * Math.PI / 180; Point p = new Point(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a)); if (i == 0) ctx.BeginFigure(p, false, false); else ctx.LineTo(p, true, false); } }
                g.Freeze(); dc.DrawGeometry(null, new Pen(Foreground ?? Brushes.Goldenrod, stroke) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, g);
            }
        }
        private sealed class HistoryChart : FrameworkElement
        {
            private readonly IList _history; public HistoryChart(IList history) { _history = history; }
            protected override void OnRender(DrawingContext dc)
            {
                double w = ActualWidth, h = ActualHeight, plot = h - 15; for (int i = 1; i <= 3; i++) { double y = plot * i / 4; dc.DrawLine(new Pen(BrushOf("#3D3B35"), 1), new Point(0, y), new Point(w, y)); }
                var pts = new List<Point>(); double first = 0, last = 0; bool times = false;
                if (_history != null) foreach (object item in _history) { var d = item as IDictionary<string, object>; if (d == null) continue; double? r = Num(d, "remaining"); if (!r.HasValue) continue; double? at = Num(d, "at"); if (pts.Count == 0) first = at ?? 0; last = at ?? pts.Count; times = times || at.HasValue; double x = pts.Count; pts.Add(new Point(x, Clamp(100 - r.Value, 0, 100) * (plot - 4) / 100 + 2)); }
                if (pts.Count < 2) { var f = new FormattedText("Timeline fills as usage updates", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 9, Muted, VisualTreeHelper.GetDpi(this).PixelsPerDip); dc.DrawText(f, new Point(Math.Max(0, (w-f.Width)/2), (h-f.Height)/2)); return; }
                bool hasAt = times && last > first; if (hasAt) { int i = 0; foreach (object item in _history) { var d = item as IDictionary<string, object>; if (d == null || !Num(d, "remaining").HasValue) continue; double? at = Num(d, "at"); pts[i] = new Point(at.HasValue ? Clamp((at.Value-first)/(last-first),0,1)*w : (double)i*w/(pts.Count-1), pts[i].Y); i++; } }
                else for (int i = 0; i < pts.Count; i++) pts[i] = new Point((double)i * w / (pts.Count - 1), pts[i].Y);
                var geo = new StreamGeometry(); using (var ctx = geo.Open()) { ctx.BeginFigure(pts[0], false, false); for (int i=1;i<pts.Count;i++) ctx.LineTo(pts[i], true, false); } geo.Freeze(); dc.DrawGeometry(null, new Pen(Accent, 2), geo);
                foreach (Point p in pts) dc.DrawEllipse(Accent, null, p, 2, 2);
                if (hasAt) { var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip; var l = new FormattedText(DateTimeOffset.FromUnixTimeSeconds((long)first).ToLocalTime().ToString("HH:mm"), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 8, Muted, dpi); var r = new FormattedText(DateTimeOffset.FromUnixTimeSeconds((long)last).ToLocalTime().ToString("HH:mm"), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 8, Muted, dpi); dc.DrawText(l, new Point(0, plot+1)); dc.DrawText(r, new Point(Math.Max(0,w-r.Width), plot+1)); }
            }
        }
    }
}
