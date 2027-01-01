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
        private readonly Preferences _original;
        private readonly Action<Preferences> _save;
        private readonly Dictionary<string, CheckBox> _providers = new Dictionary<string, CheckBox>();
        private readonly Dictionary<string, TextBox> _roots = new Dictionary<string, TextBox>();
        private TextBox _padding, _gap, _font, _delay;
        private readonly CheckBox _animations, _glass, _idleUsage;
        private readonly Slider _transparency, _blur, _dotTransparency, _dotBlur, _glassEdgeBrightness;
        private readonly CheckBox _refreshLimits, _notifyLowQuota, _resetNews, _resetPill;
        private readonly Slider _lowQuota;
        private readonly CheckBox _dotExpanded, _dotAvatar, _dotShortcut, _dotPreview;
        internal event Action<int> TestQuotaAlert;
        internal event Action PreviewResetPill;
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
        private Section _iconSection, _motionSection;
        private readonly object _previewGate = new object();
        private PreviewRequest _pendingPreview;
        private bool _previewLoading;
        private sealed class PreviewRequest { internal Preferences Snapshot; internal int Version; }
        private bool PreviewMotionEnabled { get { return PreviewMotionPolicy.ShouldAnimate(_animations.IsChecked == true, _followWindows.IsChecked == true, SystemParameters.ClientAreaAnimation); } }

        private static readonly int[] KeepTimes = { 5,15,30,60,300 };
        private CheckBox _dotWarm, _dotIdleSaver, _dotAlwaysReady, _compactTrayTip, _hardwareHover, _recoverSensorErrors, _hardwareTraffic, _hardwareTemperatures, _hardwareBars;
        private ComboBox _keepReady;
        public PluginOptions(Preferences current, Action<Preferences> save)
        {
            _draft = current.Clone(); _original = current.Clone(); _save = save;
            CreateShell();
            _iconToggle = new ToggleButton();
            _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            _previewTimer.Tick += delegate { _previewTimer.Stop(); LoadPreview(); };
            _iconToggle.Checked += delegate { QueuePreview(); };
            _iconToggle.Unchecked += delegate { _previewTimer.Stop(); _previewVersion++; };
            Closed += delegate { _previewTimer.Stop(); _previewVersion++; };

            var taskbar = NewSection("Taskbar","\uE7F4","#83C7FF");
            var page = taskbar.Body;
            _stripDemo = new TaskbarPreview { HorizontalAlignment = HorizontalAlignment.Center };
            _stripDemo.Refresh(-1,0,-1,false,false,_draft.LowQuotaPercent,_draft.ShowQuotaRing,Icon,null,
                               _draft.PetLayout,_draft.PetRingOpacity,_draft.PluginAgentGap);
            var display = new StackPanel();
            display.Children.Add(_stripDemo);
            var explanation = Label("Hover over your pet to see when your limit resets. Click to open Dot.",13,false);
            explanation.HorizontalAlignment = HorizontalAlignment.Center;
            explanation.Margin = new Thickness(0,12,0,0);
            display.Children.Add(explanation);
            Surface(page,display,true);
            Group(page,"Appearance");
            _glass = Switch(page,"\uE91B","Frosted glass","Fade from black to glass with a refractive edge on Dot, usage and hardware.",_draft.PluginGlass);
            var glassEdgeSettings = new StackPanel { IsEnabled = _draft.PluginGlass };
            page.Children.Add(glassEdgeSettings);
            _glassEdgeBrightness = SliderRow(glassEdgeSettings,"\uE706","Glass edge brightness",_draft.GlassEdgeBrightness,100,"%");
            _animations = Switch(page,"\uE768","Animations","Animate the taskbar pet, transitions and live meters.",_draft.Animations);
            _followWindows = Switch(page,"\uE7F8","Follow Windows animation settings","Pause motion when Windows animations are off.",_draft.FollowWindowsAnimations);
            _delay = NumberRow(page,"\uE823","Hover delay","How long to wait before showing a taskbar popup.",_draft.HoverDelayMs,5000,"ms");
            Group(page,"Usage and hardware");
            var glassSettings = new StackPanel { IsEnabled = _draft.PluginGlass };
            page.Children.Add(glassSettings);
            _transparency = SliderRow(glassSettings,"\uE790","Transparency",_draft.PluginTransparencyPercent,85,"%");
            _blur = SliderRow(glassSettings,"\uE7B3","Blur strength",_draft.PluginBlurRadius,60," DIP");
            Group(page,"Taskbar layout");
            _padding = NumberRow(page,"\uE8E4","Side padding","Space around the agent item.",_draft.PluginAgentPadding,24,"DIP");
            _gap = NumberRow(page,"\uE8C4","Icon spacing","Space between the pet and the percentage.",_draft.PluginAgentGap,24,"DIP");
            _font = NumberRow(page,"\uE8D2","Font size","Set to 0 to use TrafficMonitor’s font.",_draft.PluginFontSizePt,24,"pt");

            page = NewSection("Hardware","\uE770","#A9D7FD").Body;
            _compactTrayTip = Switch(page,"\uE9F9","Compact tray tooltip","Pair usage and temperatures on TrafficMonitor’s tray icon. Turn off to restore its original text.",_draft.CompactTrayTip);
            _recoverSensorErrors = Switch(page,"\uE72C","Recover sensor errors","Restart TrafficMonitor if a sensor error repeats. Wait for Dot and settings to close.",_draft.RecoverSensorErrors);
            _hardwareHover = Switch(page,"\uE9D9","Hardware popup","Show live readings over the taskbar. The original tooltip has its own switch in TrafficMonitor.",_draft.HardwareHover);
            var hardware = new StackPanel { IsEnabled=_draft.HardwareHover };
            page.Children.Add(hardware);
            _hardwareTraffic = Switch(hardware,"\uE968","Network traffic","Show current speeds and today’s upload and download totals.",_draft.HardwareTraffic);
            _hardwareTemperatures = Switch(hardware,"\uE9CA","Temperatures","Use the Celsius sensors available in TrafficMonitor.",_draft.HardwareTemperatures);
            _hardwareBars = Switch(hardware,"\uE9D2","Usage bars","Show meters under CPU, memory, GPU and disk.",_draft.HardwareBars);
            _hardwareHover.Click += delegate { hardware.IsEnabled=_hardwareHover.IsChecked==true; };
            _hardwareDemo = new HardwareCard { Visibility=Visibility.Collapsed, Margin=new Thickness(0,19,0,3),
                HorizontalAlignment=HorizontalAlignment.Center };
            hardware.Children.Add(_hardwareDemo);
            foreach (var choice in new[] {_hardwareTraffic,_hardwareTemperatures,_hardwareBars})
                choice.Click += delegate { DrawHardwarePreview(); };

            page = NewSection("ChatGPT Dot","\uE8BD","#C6A7F2").Body;
            _dotExpanded = Switch(page,"\uE8A7","Open the conversation on click","Start in the full chat instead of the compact message field.",_draft.DotExpanded);
            _dotAvatar = Switch(page,"\uE77B","Use ChatGPT’s Dot avatar","The taskbar keeps your local GIF. Dot opens from the same frame.",_draft.DotUseAvatar);
            _dotPreview = Switch(page,"\uE8F2","Show reply text","Preview new replies above the taskbar after you close Dot.",_draft.DotReplyPreview);
            _dotShortcut = Switch(page,"\uE765","Keyboard shortcut","Press Ctrl + Alt + . to show or hide Dot.",_draft.DotShortcut);
            Group(page,"Conversation loading");
            _dotWarm = Switch(page,"\uE962","Prepare chat on hover","Pause over the taskbar pet, Dot avatar or expand arrow to preload chat.",_draft.DotWarmOnHover);
            _dotIdleSaver = Switch(page,"\uE8BE","Reduce memory while reading","After 15 seconds without input, use less memory until you type, click or scroll.",_draft.DotIdleSaver);
            _dotAlwaysReady = Switch(page,"\uE72C","Always ready","Preload chat at startup and keep it in memory while hidden. Uses extra RAM.",_draft.DotAlwaysReady);
            _keepReady = Selector("Keep conversation ready");
            _keepReady.Width=150;
            _keepReady.ItemsSource = new[] { "5 seconds","15 seconds","30 seconds","1 minute","5 minutes" };
            int index=Array.IndexOf(KeepTimes,_draft.DotKeepReadySeconds);
            _keepReady.SelectedIndex = index < 0 ? 1 : index;
            SettingRow(page,"\uE823","Keep conversation ready","Shorter times release memory sooner. Calls and pending replies stay active.",_keepReady);
            _dotIdleSaver.IsEnabled = _keepReady.IsEnabled = !_draft.DotAlwaysReady;
            _dotAlwaysReady.Checked += delegate { _dotIdleSaver.IsEnabled = _keepReady.IsEnabled = false; };
            _dotAlwaysReady.Unchecked += delegate { _dotIdleSaver.IsEnabled = _keepReady.IsEnabled = true; };
            Group(page,"Dot appearance");
            var dotGlass = new StackPanel { IsEnabled=_draft.PluginGlass }; page.Children.Add(dotGlass);
            _dotTransparency = SliderRow(dotGlass,"\uE790","Dot transparency",_draft.DotTransparencyPercent,85,"%");
            _dotBlur = SliderRow(dotGlass,"\uE7B3","Dot blur strength",_draft.DotBlurRadius,60," DIP");
            Action previewGlass=delegate {
                bool on=_glass.IsChecked==true;
                glassEdgeSettings.IsEnabled=glassSettings.IsEnabled=dotGlass.IsEnabled=on;
                _stripDemo.PreviewGlass(on,(int)_transparency.Value,(int)_glassEdgeBrightness.Value);
            };
            _glass.Checked+=delegate { previewGlass(); };
            _glass.Unchecked+=delegate { previewGlass(); };
            _glassEdgeBrightness.ValueChanged+=delegate { previewGlass(); };
            _transparency.ValueChanged+=delegate { previewGlass(); };
            previewGlass();
            var note = Label("Use the chart button in Dot for full statistics. Click elsewhere to close them.",13,false);
            note.Margin = new Thickness(2,13,0,9); page.Children.Add(note);

            _iconSection = NewSection("Agent icon","\uE91B","#93D8C1",true);
            page = _iconSection.Body;
            AddIconOptions(Inset(page,"Pet and GIFs","idle working gif shuffle playlist browse image video clip pack sprite sheet rows frames"));

            _motionSection = NewSection("Ring and motion","\uE790","#E9AD94",true);
            page = _motionSection.Body;
            AddMotionPage(page);

            page = NewSection("Usage and alerts","\uE7E7","#FFCE80").Body;
            _notifyLowQuota = Switch(page,"\uE7E7","Low allowance alert","Notify once per reset period when you reach the threshold.",_draft.NotifyLowQuota);
            _lowQuota = SliderRow(page,"\uE9D2","Low allowance threshold",_draft.LowQuotaPercent,99,"% left",1);
            var test = Button("Test",false); test.MinWidth=84;
            test.Click += delegate { var handler=TestQuotaAlert; if (handler!=null) handler((int)_lowQuota.Value); };
            SettingRow(page,"\uE7ED","Test notification","Send a sample alert without changing your allowance.",test);
            Group(page,"Reset announcements");
            _resetNews = Switch(page,"\uE774","Show upcoming Codex resets","Check codex-reset.com every 10 minutes for Tibo’s posts. Your allowance stays separate.",_draft.ShowResetNews);
            _resetNews.Checked+=delegate { DisplayNews(); };
            _resetNews.Unchecked+=delegate { DisplayNews(); };
            _resetPill = Switch(page,"\uE7E7","Reset announcement pill","Show the local reset time above your pet until you hover or click.",_draft.NotifyResetAnnouncements);
            var previewResetPill = Button("Preview",false); previewResetPill.MinWidth=84;
            System.Windows.Automation.AutomationProperties.SetAutomationId(previewResetPill,"ResetAnnouncementPillPreviewButton");
            previewResetPill.Click += delegate { var handler=PreviewResetPill; if (handler!=null) handler(); };
            SettingRow(page,"\uE890","Preview announcement","Try the pill with a sample time. This leaves real announcements unread.",previewResetPill);
            Group(page,"Account usage");
            _refreshLimits = Switch(page,"\uE72C","Refresh Codex limits","Ask signed-in Codex for an update when local data is stale.",_draft.RefreshCodexLimits);
            _idleUsage = Switch(page,"\uE81C","Include usage from idle providers","Keep providers with recorded usage in the statistics view.",_draft.PluginShowIdleUsage);

            page = NewSection("Providers","\uE8F1","#91C4F0").Body;
            var help = Label("Choose which agents to monitor. Expand a provider to change its data folder. Leave it empty to use the default.",14,false);
            help.Margin = new Thickness(0,0,0,15); page.Children.Add(help);
            AddProvider(page,"codex","Codex");
            AddProvider(page,"claude","Claude Code");
            AddProvider(page,"copilot","GitHub Copilot");
            AddProvider(page,"cursor","Cursor");
            AddProvider(page,"opencode","OpenCode");
            _providers["codex"].Checked+=delegate { DisplayNews(); };
            _providers["codex"].Unchecked+=delegate { DisplayNews(); };
            DisplayNews();
            _animations.Checked += delegate { RefreshPreviewMotion(); };
            _animations.Unchecked += delegate { RefreshPreviewMotion(); };
            _followWindows.Checked += delegate { RefreshPreviewMotion(); };
            _followWindows.Unchecked += delegate { RefreshPreviewMotion(); };
            Navigate(taskbar,false);
        }

        private void AddIconOptions(Panel options)
        {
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
                Width = 52, Height = 52, Background = BrushOf("#242427"), BorderBrush = BrushOf("#41FFFFFF"),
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
        }

        private void AddMotionPage(Panel page)
        {
            AddActivityPreview(Inset(page,"Working animation","timed replay pause loop preview"));
            Group(page,"Pet and ring");
            _iconSize = NumberRow(page,"\uE740","Icon size","Set to 0 for automatic sizing, or enter 12–64.",_draft.IconSize,64,"DIP");
            _quotaRing = Switch(page,"\uEA3A","Allowance ring","Show remaining allowance around your pet.",_draft.ShowQuotaRing);
            var layers = new StackPanel { IsEnabled=_draft.ShowQuotaRing }; page.Children.Add(layers);
            _petLayout = Selector("Pet and ring layering"); _petLayout.Width = 166;
            _petLayout.ItemsSource = new[] { "Depth effect", "Ring in front", "Fit pet inside", "Pet in front" };
            _petLayout.SelectedIndex=(int)_draft.PetLayout-1;
            SettingRow(layers,"\uE81E","Pet position","Depth lets the pet peek over the upper edge.",_petLayout);
            _petOpacity = SliderRow(layers,"\uE790","Ring opacity",_draft.PetRingOpacity,100,"%",10);
            _sweep = Switch(layers,"\uE72C","White sweep","Move a highlight around the ring while agents work.",_draft.ShowActivitySweep);
            _quotaRing.Click += delegate { layers.IsEnabled = _quotaRing.IsChecked==true; };
            Group(page,"Glow and animation");
            var color = new StackPanel { Orientation=Orientation.Horizontal };
            var swatch = new Border { Width=21, Height=21, CornerRadius=new CornerRadius(5), Margin=new Thickness(0,0,9,0) };
            _glowColor = TextField(_draft.GlowColor,"Glow color"); _glowColor.Width=100;
            Action setSwatch = delegate { swatch.Background=Preferences.IsValidGlowColor(_glowColor.Text.Trim()) ? BrushOf(_glowColor.Text.Trim()) : Brushes.Transparent; };
            _glowColor.TextChanged += delegate { setSwatch(); }; setSwatch();
            var chooseColor = Button("Choose…",false); chooseColor.Click += ChooseGlowColor; chooseColor.Margin=new Thickness(7,0,0,0);
            color.Children.Add(swatch); color.Children.Add(_glowColor); color.Children.Add(chooseColor);
            SettingRow(page,"\uE2B1","Glow color","Choose a color or enter a hex value.",color);
            _glowIntensity = SliderRow(page,"\uE706","Glow intensity",_draft.GlowIntensity,100,"%");
            _glowRadius = SliderRow(page,"\uE740","Glow radius",_draft.GlowRadius,12," DIP",1);
            _iconSpeed = SliderRow(page,"\uE768","Animation speed",_draft.IconSpeed,200,"%",25);
            _autoReload = Switch(page,"\uE72C","Reload changed files","Refresh the pet when the image or animation changes.",_draft.IconAutoReload);
            // Reduced motion still needs a fresh static frame after a control changes.
            _iconSize.TextChanged += RedrawStill;
            _glowColor.TextChanged += RedrawStill;
            _petLayout.SelectionChanged += RedrawStill;
            _workingMode.SelectionChanged += RedrawStill;
            foreach (var slider in new[] { _petOpacity, _glowIntensity, _glowRadius })
                slider.ValueChanged += RedrawStill;
            foreach (var toggle in new[] { _quotaRing, _sweep }) {
                toggle.Checked += RedrawStill;
                toggle.Unchecked += RedrawStill;
            }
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
            if (_iconToggle.IsChecked != true) return;
            _previewVersion++;
            _playlistPreview = null;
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
            lock (_previewGate) {
                _pendingPreview = new PreviewRequest { Snapshot = snapshot, Version = _previewVersion };
                if (_previewLoading) return;
                _previewLoading = true;
            }
            ThreadPool.QueueUserWorkItem(DecodePreviewLoop);
        }

        private void DecodePreviewLoop(object ignored)
        {
            while (true) {
                PreviewRequest request;
                lock (_previewGate) {
                    request = _pendingPreview; _pendingPreview = null;
                    if (request == null) { _previewLoading = false; return; }
                }
                IconSource source = null;
                try { source = IconSource.Load(request.Snapshot); } catch { }
                IconSource decoded = source;
                try {
                    Dispatcher.BeginInvoke(new Action(delegate {
                        if (!IsLoaded || request.Version != _previewVersion || _iconToggle.IsChecked != true) return;
                        if (decoded == null) { _previewText.Text = "Preview unavailable"; return; }
                        _playlistPreview = decoded;
                        var idle = decoded.Clip("idle");
                        _previewClock.Restart();
                        if (idle != null) {
                            _previewImage.Source = IconSource.Bitmap(idle[0]);
                            _previewText.Text = "Idle icon preview";
                        }
                        RefreshActivityPreview();
                    }));
                } catch (InvalidOperationException) { }
            }
        }

        private void RefreshPreviewMotion()
        {
            RefreshActivityPreview();
            SyncSheetPreview();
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
                _draft.CompactTrayTip = _compactTrayTip.IsChecked == true;
                _draft.RecoverSensorErrors = _recoverSensorErrors.IsChecked == true;
                _draft.HardwareHover = _hardwareHover.IsChecked == true;
                _draft.HardwareTraffic = _hardwareTraffic.IsChecked == true;
                _draft.HardwareTemperatures = _hardwareTemperatures.IsChecked == true;
                _draft.HardwareBars = _hardwareBars.IsChecked == true;
                _draft.DotWarmOnHover = _dotWarm.IsChecked == true;
                _draft.DotIdleSaver = _dotIdleSaver.IsChecked == true;
                _draft.DotAlwaysReady = _dotAlwaysReady.IsChecked == true;
                if (!_draft.DotAlwaysReady) _draft.DotKeepReadySeconds = KeepTimes[Math.Max(0,_keepReady.SelectedIndex)];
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
                _draft.GlassEdgeBrightness = (int)_glassEdgeBrightness.Value;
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
                _draft.ShowResetNews = _resetNews.IsChecked == true;
                _draft.NotifyResetAnnouncements = _resetPill.IsChecked == true;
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
                    try { if (!IconSource.SameConfiguration(_original, snapshot)) IconSource.Validate(snapshot); }
                    catch (Exception ex) { error = ex.Message; }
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
            } catch (FormatException ex) { MessageBox.Show(this, ex.Message, "Check the options", MessageBoxButton.OK, MessageBoxImage.Information); }
            catch (Exception ex) { MessageBox.Show(this, "Could not save plugin options: " + ex.Message, "BetterMonitor", MessageBoxButton.OK, MessageBoxImage.Error); }
        }
        private static int Number(TextBox field)
        {
            int value;
            if (!Int32.TryParse(field.Text,NumberStyles.Integer,CultureInfo.InvariantCulture,out value) || value<0 ||
                (field.Tag is int && value>(int)field.Tag))
                throw new FormatException(System.Windows.Automation.AutomationProperties.GetName(field)+" must be a whole number from 0 to "+field.Tag+".");
            return value;
        }
    }
}
