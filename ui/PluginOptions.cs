using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace BetterMonitor
{
    internal sealed partial class PluginOptions : Window
    {
        private readonly Preferences _draft;
        private readonly Action<Preferences> _save;
        private readonly Dictionary<string, CheckBox> _providers = new Dictionary<string, CheckBox>();
        private readonly Dictionary<string, TextBox> _roots = new Dictionary<string, TextBox>();
        private TextBox _padding, _gap, _font, _delay;
        private readonly CheckBox _animations, _glass, _idleUsage;
        private readonly Slider _transparency, _blur, _dotTransparency, _dotBlur;
        private readonly CheckBox _refreshLimits, _notifyLowQuota;
        private readonly Slider _lowQuota;
        private readonly CheckBox _dotExpanded, _dotAvatar, _dotShortcut, _dotPreview;
        internal event Action<int> TestQuotaAlert;
        private TextBox _iconPath, _workingIconPath, _glowColor, _iconSize;
        private Slider _glowIntensity, _glowRadius, _iconSpeed;
        private ComboBox _petLayout;
        private Slider _petOpacity;
        private CheckBox _quotaRing, _followWindows, _autoReload;
        private ToggleButton _iconToggle;
        private StackPanel _content;
        private Button _saveButton;
        private Image _previewImage;
        private TextBlock _previewText;
        private DispatcherTimer _previewTimer;
        private GifListEditor _idleGifs, _workingGifs;
        private int _previewVersion;
        private bool _validating;

        public PluginOptions(Preferences current, Action<Preferences> save)
        {
            _draft = current.Clone(); _save = save;
            Title = "BetterMonitor plugin options"; Width = 430; Height = 610; MinWidth = 390; MinHeight = 500;
            WindowStartupLocation = WindowStartupLocation.CenterScreen; ResizeMode = ResizeMode.CanResize;
            Background = BrushOf("#191917"); Foreground = BrushOf("#F4F1E9"); FontFamily = new FontFamily("Segoe UI"); FontSize = 12;
            var root = new DockPanel { Margin = new Thickness(18) };
            var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            var saveButton = Button("Save", true); _saveButton = saveButton; saveButton.Click += Save;
            var cancel = Button("Cancel", false); cancel.Margin = new Thickness(0, 0, 8, 0); cancel.Click += delegate { Close(); };
            footer.Children.Add(cancel); footer.Children.Add(saveButton); DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
            var content = new StackPanel(); _content = content; var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = content }; root.Children.Add(scroll);
            content.Children.Add(Label("Codex allowance", 17, true));
            _lowQuota = AddSlider(content, "Low allowance threshold", _draft.LowQuotaPercent, 99, "% left", 1);
            var alertRow = new DockPanel();
            var test = Button("Test", false);
            test.ToolTip = "Send a sample notification without changing your allowance";
            test.Click += delegate {
                var handler = TestQuotaAlert;
                if (handler != null) handler((int)_lowQuota.Value);
            };
            DockPanel.SetDock(test, Dock.Right); alertRow.Children.Add(test);
            _notifyLowQuota = new CheckBox { Content = "Notify me at or below this level", IsChecked = _draft.NotifyLowQuota,
                VerticalAlignment = VerticalAlignment.Center, Foreground = Foreground };
            alertRow.Children.Add(_notifyLowQuota);
            content.Children.Add(alertRow);
            var help = Label("One notification per reset period. The percentage turns red below the threshold.", 12, false);
            help.Margin = new Thickness(0, 5, 0, 16); content.Children.Add(help);
            content.Children.Add(Label("Dot panel", 16, true));
            _dotExpanded = IconCheck(content, "Open with a larger conversation", _draft.DotExpanded);
            _dotAvatar = IconCheck(content, "Use ChatGPT’s Dot avatar when available", _draft.DotUseAvatar);
            _dotPreview = IconCheck(content, "Show reply text above the taskbar", _draft.DotReplyPreview);
            _dotShortcut = IconCheck(content, "Toggle Dot with Ctrl + Alt + .", _draft.DotShortcut);
            _dotTransparency = AddSlider(content, "Dot transparency", _draft.DotTransparencyPercent, 85, "%");
            _dotBlur = AddSlider(content, "Dot blur strength", _draft.DotBlurRadius, 60, " DIP");
            var note = Label("Click your taskbar pet for Dot. Hover for allowance and activity. The panel uses a separate ChatGPT sign-in.", 12, false);
            note.Margin = new Thickness(0, 3, 0, 12); content.Children.Add(note);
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
            _transparency = AddSlider(glassSettings, "Usage transparency", _draft.PluginTransparencyPercent, 85, "%");
            _blur = AddSlider(glassSettings, "Usage blur strength", _draft.PluginBlurRadius, 60, " DIP");
            _dotTransparency.IsEnabled = _dotBlur.IsEnabled = _draft.PluginGlass;
            _glass.Click += delegate {
                _dotTransparency.IsEnabled = _dotBlur.IsEnabled = glassSettings.IsEnabled = _glass.IsChecked == true;
            };
            content.Children.Add(glassSettings);
            AddIconOptions(content);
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

        private void AddIconOptions(Panel parent)
        {
            parent.Children.Add(Label("Agent icon", 14, true));
            _iconToggle = new ToggleButton {
                Content = "Configure icon…", HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(13, 6, 13, 6), Margin = new Thickness(0, 0, 0, 8),
                Background = BrushOf("#383730"), Foreground = Foreground, BorderBrush = BrushOf("#555249")
            };
            System.Windows.Automation.AutomationProperties.SetName(_iconToggle, "Configure agent icon");
            parent.Children.Add(_iconToggle);
            var options = new StackPanel();
            var border = new Border {
                Child = options, BorderBrush = BrushOf("#555249"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6), Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 12), Visibility = Visibility.Collapsed
            };
            parent.Children.Add(border);
            _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            _previewTimer.Tick += delegate { _previewTimer.Stop(); LoadPreview(); };
            _iconToggle.Checked += delegate {
                _iconToggle.Foreground = BrushOf("#24231F"); border.Visibility = Visibility.Visible; _iconToggle.Content = "Hide icon settings"; QueuePreview();
            };
            _iconToggle.Unchecked += delegate {
                _iconToggle.Foreground = Foreground; border.Visibility = Visibility.Collapsed; _iconToggle.Content = "Configure icon…";
                _previewTimer.Stop(); _previewVersion++;
            };
            var single = new StackPanel();
            AddSheetEditor(options, single);
            single.Children.Add(Label("Idle icon", 12, true));
            _iconPath = AddIconPath(single, "Idle icon", _draft.IconPath, "Built-in", false,
                delegate { _idleGifs.Normalize(); });
            _idleGifs = new GifListEditor(this, single, _iconPath, "Idle", _draft.IdleGifs, _draft.ShuffleIdle);
            _iconPath.TextChanged += delegate { QueuePreview(); };
            var preview = new DockPanel { Margin = new Thickness(0, 4, 0, 12), LastChildFill = true };
            _previewImage = new Image { Width = 44, Height = 44, Stretch = Stretch.Uniform };
            var previewFrame = new Border {
                Width = 52, Height = 52, Background = BrushOf("#2C2B27"), BorderBrush = BrushOf("#555249"),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),
                Padding = new Thickness(3), Child = _previewImage
            };
            DockPanel.SetDock(previewFrame, Dock.Left); preview.Children.Add(previewFrame);
            _previewText = Label("Built-in icon", 12, false);
            _previewText.VerticalAlignment = VerticalAlignment.Center; _previewText.Margin = new Thickness(10, 0, 0, 0);
            preview.Children.Add(_previewText); single.Children.Add(preview);
            single.Children.Add(Label("Working icon (empty uses idle)", 12, true));
            _workingIconPath = AddIconPath(single, "Working icon", _draft.WorkingIconPath, "Use idle icon", false,
                delegate { _workingGifs.Normalize(); });
            _workingGifs = new GifListEditor(this, single, _workingIconPath, "Working", _draft.WorkingGifs, _draft.ShuffleWorking);
            _workingIconPath.TextChanged += delegate { QueuePreview(); };
            single.Children.Add(Label("PNG, JPEG, GIF, WebP, APNG, BMP, SVG, MP4, WebM, MOV, character.json, .bmdot or .zip. Video, WebP and APNG require FFmpeg on PATH or next to BetterMonitor.exe.", 11, false));
            _iconSize = AddNumber(options, "Icon size (DIP, 0 = automatic)", _draft.IconSize, "0", "64");
            AddActivityPreview(options);
            _quotaRing = IconCheck(options, "Show quota ring", _draft.ShowQuotaRing);
            var layers = new StackPanel { IsEnabled = _draft.ShowQuotaRing, Margin = new Thickness(0, 4, 0, 0) };
            options.Children.Add(layers);
            layers.Children.Add(Label("Pet and ring", 12, true));
            _petLayout = Selector("Pet and ring layering");
            _petLayout.ItemsSource = new[] { "Depth effect", "Ring in front", "Fit pet inside", "Pet in front" };
            _petLayout.SelectedIndex = (int)_draft.PetLayout - 1;
            layers.Children.Add(_petLayout);
            var description = Label("", 11, false);
            description.Margin = new Thickness(0, 5, 0, 9);
            layers.Children.Add(description);
            string[] hints = {
                "The pet peeks over the top of the ring. The lower arc sits in front.",
                "The full ring sits over the pet.",
                "The pet fits completely inside the ring.",
                "The pet covers the ring wherever they overlap."
            };
            description.Text = hints[_petLayout.SelectedIndex];
            _petLayout.SelectionChanged += delegate { description.Text = hints[_petLayout.SelectedIndex]; };
            _petOpacity = AddSlider(layers, "Pet ring opacity", _draft.PetRingOpacity, 100, "%", 10);
            _iconSpeed = AddSlider(options, "Animation speed", _draft.IconSpeed, 200, "%", 25);
            _glowIntensity = AddSlider(options, "Glow intensity", _draft.GlowIntensity, 100, "%");
            _glowRadius = AddSlider(options, "Glow radius", _draft.GlowRadius, 12, " DIP", 1);
            options.Children.Add(Label("Glow color (#RRGGBB)", 12, true));
            var colorRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var chooseColor = Button("Choose…", false); chooseColor.Margin = new Thickness(8, 0, 0, 0);
            chooseColor.Click += ChooseGlowColor; DockPanel.SetDock(chooseColor, Dock.Right); colorRow.Children.Add(chooseColor);
            _glowColor = TextField(_draft.GlowColor, "Glow color"); colorRow.Children.Add(_glowColor); options.Children.Add(colorRow);
            _sweep = IconCheck(options, "White sweep while agents run", _draft.ShowActivitySweep);
            _sweep.IsEnabled = _draft.ShowQuotaRing;
            _quotaRing.Click += delegate { layers.IsEnabled = _sweep.IsEnabled = _quotaRing.IsChecked == true; };
            _followWindows = IconCheck(options, "Respect Windows animation settings", _draft.FollowWindowsAnimations);
            _autoReload = IconCheck(options, "Reload icon when source files change", _draft.IconAutoReload);
            Closed += delegate { _previewTimer.Stop(); _previewVersion++; };
        }

        private TextBox AddIconPath(Panel parent, string name, string path, string clearText, bool sheet = false, Action afterClear = null)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var clear = Button("Clear", false); clear.Margin = new Thickness(6, 0, 0, 0);
            System.Windows.Automation.AutomationProperties.SetName(clear, "Clear " + name.ToLowerInvariant());
            System.Windows.Automation.AutomationProperties.SetHelpText(clear, clearText);
            DockPanel.SetDock(clear, Dock.Right); row.Children.Add(clear);
            var browse = Button("Browse…", false); browse.Margin = new Thickness(6, 0, 0, 0);
            System.Windows.Automation.AutomationProperties.SetName(browse, "Browse for " + name.ToLowerInvariant());
            DockPanel.SetDock(browse, Dock.Right); row.Children.Add(browse);
            var field = TextField(path, name + " path"); row.Children.Add(field);
            clear.Click += delegate { field.Text = ""; if (afterClear != null) afterClear(); };
            browse.Click += delegate {
                var dialog = new OpenFileDialog {
                    Title = "Choose " + name.ToLowerInvariant(), CheckFileExists = true,
                    Filter = sheet ? "Sprite sheet|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp" : "Supported icons|*.png;*.jpg;*.jpeg;*.gif;*.webp;*.apng;*.bmp;*.svg;*.mp4;*.webm;*.mov;*.avi;*.m4v;*.mkv;*.json;*.bmdot;*.zip|Images|*.png;*.jpg;*.jpeg;*.gif;*.webp;*.apng;*.bmp;*.svg|Videos|*.mp4;*.webm;*.mov;*.avi;*.m4v;*.mkv|Character files and archives|*.json;*.bmdot;*.zip|All files|*.*"
                };
                if (dialog.ShowDialog(this) == true) field.Text = dialog.FileName;
            };
            parent.Children.Add(row); return field;
        }

        private static TextBox TextField(string value, string name)
        {
            var field = new TextBox {
                Text = value ?? "", Padding = new Thickness(5), Background = BrushOf("#2C2B27"),
                Foreground = BrushOf("#F4F1E9"), BorderBrush = BrushOf("#555249"), VerticalContentAlignment = VerticalAlignment.Center
            };
            System.Windows.Automation.AutomationProperties.SetName(field, name); return field;
        }

        private CheckBox IconCheck(Panel parent, string caption, bool value)
        {
            var check = new CheckBox { Content = caption, IsChecked = value, Foreground = Foreground, Margin = new Thickness(0, 2, 0, 5) };
            parent.Children.Add(check); return check;
        }

        private void ChooseGlowColor(object sender, RoutedEventArgs e)
        {
            using (var dialog = new System.Windows.Forms.ColorDialog()) {
                dialog.FullOpen = true;
                string color = _glowColor.Text.Trim();
                if (Preferences.IsValidGlowColor(color)) {
                    dialog.Color = System.Drawing.Color.FromArgb(Convert.ToInt32(color.Substring(1, 2), 16),
                        Convert.ToInt32(color.Substring(3, 2), 16), Convert.ToInt32(color.Substring(5, 2), 16));
                }
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    _glowColor.Text = String.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", dialog.Color.R, dialog.Color.G, dialog.Color.B);
            }
        }

        private void QueuePreview()
        {
            _previewVersion++;
            _playlistPreview = null;
            if (_iconToggle.IsChecked != true) return;
            if (_sheetMode.IsChecked == true) { QueueSheet(); return; }
            _previewTimer.Stop();
            _previewImage.Source = null;
            string idlePath; string[] idleExtras;
            _idleGifs.GetPaths(out idlePath, out idleExtras);
            if (String.IsNullOrWhiteSpace(idlePath)) {
                _previewText.Text = "Built-in Codex icon";
                var geometry = Program.LoadLogoGeometry("Codex");
                if (!String.IsNullOrEmpty(geometry))
                    _previewImage.Source = new DrawingImage(new GeometryDrawing(Foreground, null, Geometry.Parse(geometry)));
                string working; string[] extras;
                _workingGifs.GetPaths(out working, out extras);
                if (!String.IsNullOrWhiteSpace(working)) _previewTimer.Start();
                return;
            }
            _previewText.Text = "Loading preview…"; _previewTimer.Start();
        }

        private void LoadPreview()
        {
            Preferences snapshot = _draft.Clone();
            snapshot.UseSpriteSheet = false;
            ReadGifOptions(snapshot);
            int version = _previewVersion;
            ThreadPool.QueueUserWorkItem(delegate {
                IconSource source = null;
                try { source = IconSource.Load(snapshot); } catch { }
                Dispatcher.BeginInvoke(new Action(delegate {
                    if (!IsLoaded || version != _previewVersion) return;
                    if (source == null) { _previewText.Text = "Preview unavailable"; return; }
                    _playlistPreview = source;
                    var idle = source.Clip("idle");
                    _previewClock.Restart();
                    if (idle != null) {
                        _previewImage.Source = IconSource.Bitmap(idle[0]);
                        _previewText.Text = "Idle icon preview";
                    }
                }));
            });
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
            if (_validating) return;
            try {
                _draft.PluginAgentPadding = Number(_padding); _draft.PluginAgentGap = Number(_gap); _draft.PluginFontSizePt = Number(_font); _draft.HoverDelayMs = Number(_delay);
                _draft.DotExpanded = _dotExpanded.IsChecked == true;
                _draft.DotUseAvatar = _dotAvatar.IsChecked == true;
                _draft.DotReplyPreview = _dotPreview.IsChecked == true;
                _draft.DotTransparencyPercent = (int)_dotTransparency.Value;
                _draft.DotBlurRadius = (int)_dotBlur.Value;
                _draft.DotShortcut = _dotShortcut.IsChecked == true;
                _draft.LowQuotaPercent = (int)_lowQuota.Value;
                _draft.NotifyLowQuota = _notifyLowQuota.IsChecked == true;
                _draft.Animations = _animations.IsChecked == true;
                _draft.PluginGlass = _glass.IsChecked == true;
                _draft.PluginTransparencyPercent = (int)_transparency.Value;
                _draft.PluginBlurRadius = (int)_blur.Value;
                ReadSheetOptions();
                ReadGifOptions(_draft);
                _draft.GlowColor = _glowColor.Text.Trim();
                if (!Preferences.IsValidGlowColor(_draft.GlowColor)) {
                    MessageBox.Show(this, "Enter a glow color in #RRGGBB format.", "Check the options", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                _draft.IconSize = Number(_iconSize);
                if (_draft.IconSize != 0 && (_draft.IconSize < 12 || _draft.IconSize > 64)) {
                    MessageBox.Show(this, "Icon size must be 0 for automatic sizing or between 12 and 64 DIP.", "Check the options", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                _draft.WorkingMode = (WorkingPlayback)_workingMode.SelectedIndex;
                _draft.WorkingPauseMinutes = _workingPause.SelectedIndex + 1;
                _draft.IconSpeed = (int)_iconSpeed.Value; _draft.GlowIntensity = (int)_glowIntensity.Value;
                _draft.PetLayout = (PetLayer)(_petLayout.SelectedIndex + 1);
                _draft.PetRingOpacity = (int)_petOpacity.Value;
                _draft.ShowActivitySweep = _sweep.IsChecked == true;
                _draft.GlowRadius = (int)_glowRadius.Value; _draft.ShowQuotaRing = _quotaRing.IsChecked == true;
                _draft.FollowWindowsAnimations = _followWindows.IsChecked == true; _draft.IconAutoReload = _autoReload.IsChecked == true;
                _draft.RefreshCodexLimits = _refreshLimits.IsChecked == true;
                _draft.PluginShowIdleUsage = _idleUsage.IsChecked == true;
                var selected = new List<string>(); foreach (var item in _providers) if (item.Value.IsChecked == true) selected.Add(item.Key);
                _draft.Providers = selected.ToArray();
                foreach (var item in _roots) { string value = item.Value.Text.Trim(); if (value.Length == 0) _draft.Roots.Remove(item.Key); else _draft.Roots[item.Key] = value; }
                _draft.Validate();
                Preferences snapshot = _draft.Clone();
                _validating = true; _content.IsEnabled = false; _saveButton.IsEnabled = false; _saveButton.Content = "Validating…";
                Dispatcher dispatcher = Dispatcher;
                ThreadPool.QueueUserWorkItem(delegate {
                    string error = null;
                    try { IconSource.Validate(snapshot); } catch (Exception ex) { error = ex.Message; }
                    dispatcher.BeginInvoke(new Action(delegate {
                        if (!IsLoaded) return;
                        _validating = false; _content.IsEnabled = true; _saveButton.IsEnabled = true; _saveButton.Content = "Save";
                        if (error != null) {
                            MessageBox.Show(this, "Could not use the selected icon: " + error, "Check the options", MessageBoxButton.OK, MessageBoxImage.Error);
                            return;
                        }
                        try { if (_save != null) _save(snapshot); Close(); }
                        catch (Exception ex) { MessageBox.Show(this, "Could not save plugin options: " + ex.Message, "BetterMonitor", MessageBoxButton.OK, MessageBoxImage.Error); }
                    }));
                });
            } catch (FormatException) { MessageBox.Show(this, "Enter whole numbers in the numeric fields.", "Check the options", MessageBoxButton.OK, MessageBoxImage.Information); }
            catch (Exception ex) { MessageBox.Show(this, "Could not save plugin options: " + ex.Message, "BetterMonitor", MessageBoxButton.OK, MessageBoxImage.Error); }
        }
        private static int Number(TextBox field) { int value; if (!Int32.TryParse(field.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) || value < 0) throw new FormatException(); return value; }
        private static Slider AddSlider(Panel parent, string caption, int value, int maximum, string unit, int minimum = 0)
        {
            var header = new DockPanel();
            var reading = Label(value + unit, 12, false);
            DockPanel.SetDock(reading, Dock.Right);
            header.Children.Add(reading);
            header.Children.Add(Label(caption, 12, true));
            var slider = new Slider {
                Minimum = minimum, Maximum = maximum, Value = value, TickFrequency = 1, IsSnapToTickEnabled = true,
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
            parent.Children.Add(Label(caption, 11, true)); var box = new TextBox { Text = value.ToString(CultureInfo.InvariantCulture), Width = 100, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(5), Margin = new Thickness(0, 3, 0, 8), Background = BrushOf("#2C2B27"), Foreground = BrushOf("#F4F1E9"), BorderBrush = BrushOf("#555249") }; System.Windows.Automation.AutomationProperties.SetName(box, caption); parent.Children.Add(box); return box;
        }
        private static TextBlock Label(string text, double size, bool strong) { return new TextBlock { Text = text, FontSize = size, FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal, Foreground = BrushOf(strong ? "#F4F1E9" : "#B3B0A7"), Margin = new Thickness(0, 0, 0, 5), TextWrapping = TextWrapping.Wrap }; }
        private static Button Button(string text, bool primary) { return new Button { Content = text, Padding = new Thickness(13, 6, 13, 6), Margin = new Thickness(0), Background = BrushOf(primary ? "#D8B77A" : "#383730"), Foreground = BrushOf(primary ? "#24231F" : "#F4F1E9"), BorderBrush = BrushOf("#555249"), BorderThickness = new Thickness(1), Cursor = System.Windows.Input.Cursors.Hand }; }
        private static Brush BrushOf(string value) { return (Brush)new BrushConverter().ConvertFromString(value); }
    }
}
