// Native WPF preferences window. C# 5 / .NET Framework 4.8.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace BetterMonitor
{
    public sealed class SettingsWindow : Window
    {
        private static readonly Brush Ink = BrushOf("#F4F1E9");
        private static readonly Brush Muted = BrushOf("#B3B0A7");
        private static readonly Brush Accent = BrushOf("#D8B77A");
        private static readonly Brush Panel = BrushOf("#232320");
        private readonly Preferences _draft;
        private readonly Action<Preferences> _apply;
        private readonly Action _testAlert;
        private readonly Action _quit;
        private readonly StackPanel _content;
        private readonly Dictionary<string, CheckBox> _checks = new Dictionary<string, CheckBox>();
        private readonly Dictionary<string, TextBox> _roots = new Dictionary<string, TextBox>();
        private readonly Dictionary<string, TextBox> _thresholds = new Dictionary<string, TextBox>();
        private readonly Dictionary<string, CheckBox> _providerChecks = new Dictionary<string, CheckBox>();
        private StackPanel _placement;
        private RadioButton _trayPlacement, _taskbarPlacement, _floatingPlacement;
        private TextBox _interval, _hoverDelay, _hold, _cooldown;
        private TextBox _stripScale;
        private string _section = "Appearance";
        private readonly Dictionary<string, Button> _navButtons = new Dictionary<string, Button>();

        public SettingsWindow(Preferences current, Action<Preferences> apply, Action testAlert, Action quit)
        {
            if (current == null) throw new ArgumentNullException("current");
            _draft = current.Clone(); _apply = apply; _testAlert = testAlert; _quit = quit;
            Title = "BetterMonitor settings"; Width = 720; Height = 620; MinWidth = 640; MinHeight = 540;
            AutomationProperties.SetAutomationId(this, "BetterMonitorSettingsWindow");
            WindowStartupLocation = WindowStartupLocation.CenterScreen; ResizeMode = ResizeMode.CanResize;
            Background = BrushOf("#191917"); Foreground = Ink; FontFamily = new FontFamily("Segoe UI"); FontSize = 12;
            var root = new Grid { Margin = new Thickness(18) };
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(176) }); root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var nav = new Border { Background = Panel, CornerRadius = new CornerRadius(14), Padding = new Thickness(13), Margin = new Thickness(0, 0, 14, 0) };
            var navStack = new StackPanel(); navStack.Children.Add(T("BetterMonitor", 17, Ink, true)); navStack.Children.Add(T("Preferences", 10, Muted, false, new Thickness(0, 1, 0, 18)));
            AddNav(navStack, "Appearance"); AddNav(navStack, "Agents"); AddNav(navStack, "Alerts");
            var navBottom = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 20, 0, 0) };
            var quitButton = Button("Quit BetterMonitor", false); quitButton.Margin = new Thickness(0, 12, 0, 0); quitButton.Click += delegate { if (_quit != null) _quit(); }; navStack.Children.Add(quitButton);
            nav.Child = navStack; Grid.SetRow(nav, 0); Grid.SetColumn(nav, 0); root.Children.Add(nav);
            var pane = new Border { Background = Panel, CornerRadius = new CornerRadius(14), Padding = new Thickness(20) };
            _content = new StackPanel(); var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _content };
            pane.Child = scroll; Grid.SetColumn(pane, 1); root.Children.Add(pane);
            var footer = new Grid { Margin = new Thickness(0, 14, 0, 0) };
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var test = Button("Test notification", false); test.Margin = new Thickness(0, 0, 8, 0); test.Click += delegate { if (_testAlert != null) _testAlert(); };
            AutomationProperties.SetAutomationId(test, "TestNotificationButton");
            Grid.SetRow(test, 1); Grid.SetColumn(test, 1); footer.Children.Add(test);
            var save = Button("Save", true); save.MinWidth = 100; save.Click += Save;
            AutomationProperties.SetAutomationId(save, "SaveSettingsButton");
            Grid.SetColumn(save, 2); footer.Children.Add(save); Grid.SetRow(footer, 1); Grid.SetColumnSpan(footer, 2); root.Children.Add(footer);
            Content = root; ShowSection("Appearance");
        }

        private void AddNav(Panel parent, string name)
        {
            var b = Button(name, false); b.HorizontalContentAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(0, 2, 0, 2);
            AutomationProperties.SetAutomationId(b, "SettingsNav" + name); _navButtons[name] = b;
            b.Click += delegate { ShowSection(name); }; parent.Children.Add(b);
        }

        private void ShowSection(string section)
        {
            if (_content.Children.Count > 0)
            {
                try { CaptureSection(); }
                catch (FormatException ex) { MessageBox.Show(this, ex.Message, "Check the setting", MessageBoxButton.OK, MessageBoxImage.Information); return; }
            }
            _section = section;
            foreach (var item in _navButtons) { item.Value.Background = item.Key == section ? BrushOf("#565044") : BrushOf("#383730"); item.Value.Foreground = item.Key == section ? Accent : Ink; }
            _content.Children.Clear();
            if (section == "Appearance")
            {
                Heading("Appearance", "Choose what the island shows and how it behaves.");
                _placement = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 12) };
                _trayPlacement = PlacementOption("Tray", String.Equals(_draft.Placement, "tray", StringComparison.OrdinalIgnoreCase));
                _taskbarPlacement = PlacementOption("Taskbar", String.Equals(_draft.Placement, "taskbar", StringComparison.OrdinalIgnoreCase));
                _floatingPlacement = PlacementOption("Floating", String.Equals(_draft.Placement, "floating", StringComparison.OrdinalIgnoreCase));
                _placement.Children.Add(_trayPlacement); _placement.Children.Add(_taskbarPlacement); _placement.Children.Add(_floatingPlacement);
                Field("Placement", _placement);
                AddCheck("LockPosition", "Lock strip position", _draft.LockPosition);
                AddCheck("HoverDetails", "Open details on hover", _draft.HoverDetails);
                AddCheck("Animations", "Animate hover and active status", _draft.Animations);
                Subhead("Island metrics");
                AddCheck("ShowNetwork", "Network upload and download", _draft.ShowNetwork);
                AddCheck("ShowCpu", "Processor use", _draft.ShowCpu);
                AddCheck("ShowRam", "Memory use", _draft.ShowRam);
                AddCheck("ShowGpu", "Graphics use", _draft.ShowGpu);
                AddCheck("ShowDisk", "Storage use", _draft.ShowDisk);
                AddCheck("ShowGraph", "Codex allowance timeline", _draft.ShowGraph);
                AddCheck("ShowCost", "Estimated Codex cost", _draft.ShowCost);
                AddCheck("ShowAgents", "Agent activity panel", _draft.ShowAgents);
                _stripScale = Number(_draft.StripScalePercent); Field("Strip size (%)", _stripScale);
                Subhead("Timing");
                _interval = Number(_draft.IntervalMs); Field("Refresh interval (ms, 1000–10000)", _interval);
                _hoverDelay = Number(_draft.HoverDelayMs); Field("Hover delay (ms)", _hoverDelay);
            }
            else if (section == "Agents")
            {
                Heading("Agents", "Select providers and set their local project folders.");
                string[] ids = { "codex", "claude", "copilot", "cursor", "opencode" };
                string[] labels = { "Codex", "Claude", "Copilot", "Cursor", "OpenCode" };
                var selected = new HashSet<string>(_draft.Providers ?? new string[0], StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < ids.Length; i++)
                {
                    string id = ids[i]; var cb = new CheckBox { Content = labels[i], IsChecked = selected.Contains(id), Foreground = Ink, Margin = new Thickness(0, 7, 0, 4), FontWeight = FontWeights.SemiBold };
                    AutomationProperties.SetAutomationId(cb, "Provider" + labels[i]);
                    _providerChecks[id] = cb; _content.Children.Add(cb);
                    var row = new Grid { Margin = new Thickness(20, 0, 0, 7) }; row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    string path; _draft.Roots.TryGetValue(id, out path);
                    var box = new TextBox { Text = path ?? "", Height = 28, VerticalContentAlignment = VerticalAlignment.Center, Background = BrushOf("#30302B"), Foreground = Ink, BorderBrush = BrushOf("#49473F"), Padding = new Thickness(7, 3, 7, 3), ToolTip = "Folder containing this provider's project data" };
                    AutomationProperties.SetAutomationId(box, "Root" + id); _roots[id] = box; Grid.SetColumn(box, 0); row.Children.Add(box);
                    var browse = Button("Browse…", false); browse.Margin = new Thickness(7, 0, 0, 0); browse.Click += delegate { Browse(box); }; Grid.SetColumn(browse, 1); row.Children.Add(browse); _content.Children.Add(row);
                }
                _content.Children.Add(T("Metrics that are unavailable from a provider are shown as unknown.", 10, Muted, false, new Thickness(0, 12, 0, 0)));
            }
            else
            {
                Heading("Alerts", "Set usage thresholds and notification timing.");
                Subhead("Usage thresholds");
                string[] keys = { "ram", "cpu", "gpu", "disk" }; string[] labels = { "Memory", "Processor", "Graphics", "Storage" };
                foreach (string key in keys) { int value; _draft.Thresholds.TryGetValue(key, out value); var box = Number(value); _thresholds[key] = box; Field(labels[Array.IndexOf(keys, key)] + " alert (%) · 0 disables", box); }
                Subhead("Notification timing");
                _hold = Number(_draft.AlertHoldSeconds); Field("Threshold must hold (seconds)", _hold);
                _cooldown = Number(_draft.AlertCooldownMinutes); Field("Repeat alert cooldown (minutes)", _cooldown);
                _content.Children.Add(T("Use Test notification below to check Windows notification delivery.", 10, Muted, false, new Thickness(0, 12, 0, 0)));
            }
        }

        private void Save(object sender, RoutedEventArgs e)
        {
            try
            {
                CaptureSection();
                if (_apply != null) _apply(_draft.Clone());
                Close();
            }
            catch (FormatException ex) { MessageBox.Show(this, ex.Message, "Check the setting", MessageBoxButton.OK, MessageBoxImage.Information); }
            catch (IOException ex) { MessageBox.Show(this, "Could not save settings. " + ex.Message, "Settings not saved", MessageBoxButton.OK, MessageBoxImage.Error); }
            catch (UnauthorizedAccessException ex) { MessageBox.Show(this, "Could not save settings. " + ex.Message, "Settings not saved", MessageBoxButton.OK, MessageBoxImage.Error); }
        }

        private void CaptureSection()
        {
            if (_placement != null)
            {
                _draft.Placement = _floatingPlacement.IsChecked == true ? "floating" : _taskbarPlacement.IsChecked == true ? "taskbar" : "tray";
                foreach (var item in _checks) if (item.Value != null) SetBoolean(item.Key, item.Value.IsChecked == true);
                if (_interval != null) _draft.IntervalMs = Parse(_interval, 1000, 10000);
                if (_hoverDelay != null) _draft.HoverDelayMs = Parse(_hoverDelay, 0, 5000);
                if (_stripScale != null) _draft.StripScalePercent = Parse(_stripScale, 80, 150);
            }
            if (_providerChecks.Count > 0)
            {
                var selected = new List<string>(); foreach (var p in _providerChecks) if (p.Value.IsChecked == true) selected.Add(p.Key); _draft.Providers = selected.ToArray();
                foreach (var root in _roots) _draft.Roots[root.Key] = root.Value.Text.Trim();
            }
            if (_thresholds.Count > 0)
            {
                foreach (var item in _thresholds) _draft.Thresholds[item.Key] = Parse(item.Value, 0, 100);
                if (_hold != null) _draft.AlertHoldSeconds = Parse(_hold, 0, 3600);
                if (_cooldown != null) _draft.AlertCooldownMinutes = Parse(_cooldown, 0, 1440);
            }
        }

        private void SetBoolean(string key, bool value)
        {
            switch (key)
            {
                case "LockPosition": _draft.LockPosition = value; break;
                case "HoverDetails": _draft.HoverDetails = value; break; case "Animations": _draft.Animations = value; break;
                case "ShowNetwork": _draft.ShowNetwork = value; break; case "ShowCpu": _draft.ShowCpu = value; break;
                case "ShowRam": _draft.ShowRam = value; break; case "ShowGpu": _draft.ShowGpu = value; break;
                case "ShowDisk": _draft.ShowDisk = value; break; case "ShowAgents": _draft.ShowAgents = value; break;
                case "ShowGraph": _draft.ShowGraph = value; break; case "ShowCost": _draft.ShowCost = value; break;
            }
        }

        private bool Checked(string key) { return _checks.ContainsKey(key) && _checks[key].IsChecked == true; }
        private static RadioButton PlacementOption(string label, bool selected)
        {
            var option = new RadioButton { Content = label, IsChecked = selected, Foreground = Ink, Margin = new Thickness(0, 0, 15, 0), VerticalAlignment = VerticalAlignment.Center, GroupName = "Placement" };
            AutomationProperties.SetAutomationId(option, "Placement" + label); return option;
        }
        private void AddCheck(string key, string label, bool value) { var cb = new CheckBox { Content = label, IsChecked = value, Foreground = Ink, Margin = new Thickness(0, 6, 0, 6) }; AutomationProperties.SetAutomationId(cb, key); _checks[key] = cb; _content.Children.Add(cb); }
        private void Heading(string title, string subtitle) { _content.Children.Add(T(title, 21, Ink, true)); _content.Children.Add(T(subtitle, 10, Muted, false, new Thickness(0, 3, 0, 14))); }
        private void Subhead(string title) { _content.Children.Add(T(title, 11, Accent, true, new Thickness(0, 14, 0, 4))); }
        private void Field(string label, FrameworkElement control) { _content.Children.Add(T(label, 10, Muted, false, new Thickness(0, 5, 0, 2))); control.HorizontalAlignment = HorizontalAlignment.Stretch; _content.Children.Add(control); }
        private static TextBlock T(string text, double size, Brush color, bool bold, Thickness? margin = null) { return new TextBlock { Text = text, FontSize = size, Foreground = color, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap, Margin = margin ?? new Thickness(0) }; }
        private static Button Button(string label, bool primary)
        { return new Button { Content = label, Height = 32, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 3, 0, 3), Background = primary ? Accent : BrushOf("#383730"), Foreground = primary ? BrushOf("#25241F") : Ink, BorderBrush = primary ? Accent : BrushOf("#514F46"), BorderThickness = new Thickness(1), FontWeight = FontWeights.SemiBold, Cursor = System.Windows.Input.Cursors.Hand }; }
        private static TextBox Number(int value) { return new TextBox { Text = value.ToString(CultureInfo.InvariantCulture), Width = 120, Height = 29, HorizontalAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Center, Background = BrushOf("#30302B"), Foreground = Ink, BorderBrush = BrushOf("#49473F"), Padding = new Thickness(7, 3, 7, 3) }; }
        private static int Parse(TextBox box, int min, int max) { int n; if (!Int32.TryParse(box.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) || n < min || n > max) throw new FormatException("Enter a whole number from " + min + " to " + max + "."); return n; }
        private static Brush BrushOf(string value) { var b = (Brush)new BrushConverter().ConvertFromString(value); b.Freeze(); return b; }
        private static void Browse(TextBox box)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
            {
                dialog.Description = "Choose the provider data folder"; dialog.ShowNewFolderButton = false;
                if (Directory.Exists(box.Text)) dialog.SelectedPath = box.Text;
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) box.Text = dialog.SelectedPath;
            }
        }
    }
}
