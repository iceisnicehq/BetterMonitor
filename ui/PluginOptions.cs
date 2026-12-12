using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace BetterMonitor
{
    internal sealed class PluginOptions : Window
    {
        private readonly Preferences _draft;
        private readonly Action<Preferences> _save;
        private readonly Dictionary<string, CheckBox> _providers = new Dictionary<string, CheckBox>();
        private readonly Dictionary<string, TextBox> _roots = new Dictionary<string, TextBox>();
        private TextBox _padding, _gap, _font, _delay;
        private readonly CheckBox _animations, _glass, _idleUsage;
        private readonly Slider _transparency, _blur;
        private readonly CheckBox _refreshLimits;

        public PluginOptions(Preferences current, Action<Preferences> save)
        {
            _draft = current.Clone(); _save = save;
            Title = "BetterMonitor plugin options"; Width = 430; Height = 610; MinWidth = 390; MinHeight = 500;
            WindowStartupLocation = WindowStartupLocation.CenterScreen; ResizeMode = ResizeMode.CanResize;
            Background = BrushOf("#191917"); Foreground = BrushOf("#F4F1E9"); FontFamily = new FontFamily("Segoe UI"); FontSize = 12;
            var root = new DockPanel { Margin = new Thickness(18) };
            var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            var saveButton = Button("Save", true); saveButton.Click += Save;
            var cancel = Button("Cancel", false); cancel.Margin = new Thickness(0, 0, 8, 0); cancel.Click += delegate { Close(); };
            footer.Children.Add(cancel); footer.Children.Add(saveButton); DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
            var content = new StackPanel(); var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = content }; root.Children.Add(scroll);
            content.Children.Add(Label("Agent display", 17, true));
            _padding = AddNumber(content, "Side padding (DIP)", _draft.PluginAgentPadding, "0", "24");
            _gap = AddNumber(content, "Space between icon and text (DIP)", _draft.PluginAgentGap, "0", "24");
            _font = AddNumber(content, "Font override (pt, 0 inherits)", _draft.PluginFontSizePt, "0", "24");
            _delay = AddNumber(content, "Hover delay (ms)", _draft.HoverDelayMs, "0", "5000");
            _animations = new CheckBox { Content = "Animate agent activity and popup", IsChecked = _draft.Animations, Margin = new Thickness(0, 8, 0, 6), Foreground = Foreground };
            _glass = new CheckBox { Content = "Frosted glass", IsChecked = _draft.PluginGlass, Margin = new Thickness(0, 0, 0, 10), Foreground = Foreground };
            content.Children.Add(_animations);
            content.Children.Add(_glass);
            var glassSettings = new StackPanel { IsEnabled = _draft.PluginGlass };
            _transparency = AddSlider(glassSettings, "Transparency", _draft.PluginTransparencyPercent, 85, "%");
            _blur = AddSlider(glassSettings, "Blur strength", _draft.PluginBlurRadius, 60, " DIP");
            _glass.Click += delegate { glassSettings.IsEnabled = _glass.IsChecked == true; };
            content.Children.Add(glassSettings);
            content.Children.Add(Label("Providers", 14, true));
            _refreshLimits = new CheckBox { Content = "Refresh limits through signed-in Codex", IsChecked = _draft.RefreshCodexLimits, Margin = new Thickness(0, 0, 0, 8), Foreground = Foreground };
            content.Children.Add(_refreshLimits);
            _idleUsage = new CheckBox { Content = "Include usage from idle providers", IsChecked = _draft.PluginShowIdleUsage, Margin = new Thickness(0, 0, 0, 10), Foreground = Foreground };
            content.Children.Add(_idleUsage);
            string[] ids = { "codex", "claude", "copilot", "cursor", "opencode" };
            string[] names = { "Codex", "Claude Code", "GitHub Copilot", "Cursor", "OpenCode" };
            foreach (string id in ids) {
                var check = new CheckBox { Content = names[Array.IndexOf(ids, id)], IsChecked = Array.IndexOf(_draft.Providers, id) >= 0, Margin = new Thickness(0, 3, 0, 3), Foreground = Foreground };
                _providers[id] = check; content.Children.Add(check);
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
                var browse = Button("Browse…", false); browse.Margin = new Thickness(8, 0, 0, 0); browse.Click += delegate { Browse(id); }; DockPanel.SetDock(browse, Dock.Right); row.Children.Add(browse);
                var box = new TextBox { Text = Root(id), MinWidth = 230, Padding = new Thickness(5), Background = BrushOf("#2C2B27"), Foreground = Foreground, BorderBrush = BrushOf("#555249") };
                _roots[id] = box; row.Children.Add(box); content.Children.Add(row);
            }
            Content = root;
        }

        private string Root(string id) { string value; return _draft.Roots.TryGetValue(id, out value) ? value : ""; }
        private void Browse(string id)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog()) {
                dialog.Description = "Choose the " + id + " data directory"; dialog.SelectedPath = _roots[id].Text;
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) _roots[id].Text = dialog.SelectedPath;
            }
        }
        private void Save(object sender, RoutedEventArgs e)
        {
            try {
                _draft.PluginAgentPadding = Number(_padding); _draft.PluginAgentGap = Number(_gap); _draft.PluginFontSizePt = Number(_font); _draft.HoverDelayMs = Number(_delay);
                _draft.Animations = _animations.IsChecked == true;
                _draft.PluginGlass = _glass.IsChecked == true;
                _draft.PluginTransparencyPercent = (int)_transparency.Value;
                _draft.PluginBlurRadius = (int)_blur.Value;
                _draft.RefreshCodexLimits = _refreshLimits.IsChecked == true;
                _draft.PluginShowIdleUsage = _idleUsage.IsChecked == true;
                var selected = new List<string>(); foreach (var item in _providers) if (item.Value.IsChecked == true) selected.Add(item.Key);
                _draft.Providers = selected.ToArray();
                foreach (var item in _roots) { string value = item.Value.Text.Trim(); if (value.Length == 0) _draft.Roots.Remove(item.Key); else _draft.Roots[item.Key] = value; }
                _draft.Validate(); if (_save != null) _save(_draft); Close();
            } catch (FormatException) { MessageBox.Show(this, "Enter whole numbers in the numeric fields.", "Check the options", MessageBoxButton.OK, MessageBoxImage.Information); }
            catch (Exception ex) { MessageBox.Show(this, "Could not save plugin options: " + ex.Message, "BetterMonitor", MessageBoxButton.OK, MessageBoxImage.Error); }
        }
        private static int Number(TextBox field) { int value; if (!Int32.TryParse(field.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) || value < 0) throw new FormatException(); return value; }
        private static Slider AddSlider(Panel parent, string caption, int value, int maximum, string unit)
        {
            var header = new DockPanel();
            var reading = Label(value + unit, 12, false);
            DockPanel.SetDock(reading, Dock.Right);
            header.Children.Add(reading);
            header.Children.Add(Label(caption, 12, true));
            var slider = new Slider {
                Maximum = maximum, Value = value, TickFrequency = 1, IsSnapToTickEnabled = true,
                IsMoveToPointEnabled = true, Margin = new Thickness(0, 0, 0, 12)
            };
            System.Windows.Automation.AutomationProperties.SetName(slider, caption);
            slider.ValueChanged += delegate { reading.Text = ((int)slider.Value) + unit; };
            parent.Children.Add(header);
            parent.Children.Add(slider);
            return slider;
        }
        private static TextBox AddNumber(Panel parent, string caption, int value, string min, string max)
        {
            parent.Children.Add(Label(caption, 11, true)); var box = new TextBox { Text = value.ToString(CultureInfo.InvariantCulture), Width = 100, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(5), Margin = new Thickness(0, 3, 0, 8), Background = BrushOf("#2C2B27"), Foreground = BrushOf("#F4F1E9"), BorderBrush = BrushOf("#555249") }; parent.Children.Add(box); return box;
        }
        private static TextBlock Label(string text, double size, bool strong) { return new TextBlock { Text = text, FontSize = size, FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal, Foreground = BrushOf(strong ? "#F4F1E9" : "#B3B0A7"), Margin = new Thickness(0, 0, 0, 5), TextWrapping = TextWrapping.Wrap }; }
        private static Button Button(string text, bool primary) { return new Button { Content = text, Padding = new Thickness(13, 6, 13, 6), Margin = new Thickness(0), Background = BrushOf(primary ? "#D8B77A" : "#383730"), Foreground = BrushOf(primary ? "#24231F" : "#F4F1E9"), BorderBrush = BrushOf("#555249"), BorderThickness = new Thickness(1), Cursor = System.Windows.Input.Cursors.Hand }; }
        private static Brush BrushOf(string value) { return (Brush)new BrushConverter().ConvertFromString(value); }
    }
}
