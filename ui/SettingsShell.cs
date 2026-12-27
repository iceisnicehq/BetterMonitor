// Windows Settings-style shell. Pages share a draft so switching pages, search
// and preview never write partial preferences or restart a running collector.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;

namespace BetterMonitor
{
    internal sealed partial class PluginOptions
    {
        private sealed class Section
        {
            internal string Title, Symbol;
            internal bool Preview;
            internal Button Link;
            internal Border Marker;
            internal TextBlock Caption;
            internal StackPanel Body = new StackPanel();
            internal double Offset;
        }
        private sealed class Setting
        {
            internal string Name, Terms;
            internal Section Section;
            internal FrameworkElement Target;
        }

        private readonly List<Section> _sections = new List<Section>();
        private readonly List<Setting> _index = new List<Setting>();
        private readonly Stack<Section> _history = new Stack<Section>();
        private readonly Brush _accent = BrushOf("#D3B7EB");
        private Grid _root;
        private StackPanel _nav;
        private Border _identity;
        private ColumnDefinition _rail;
        private TextBlock _pageTitle;
        private Button _backButton, _maxButton;
        private TextBox _search;
        private ContentControl _body;
        private ScrollViewer _scroll;
        private Section _current, _building;
        private bool _clearingSearch;
        private Setting _firstResult;
        private TaskbarPreview _stripDemo;
        private HardwareCard _hardwareDemo;
        private HardwareSample _hardwareLast;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int length);

        // A captionless window otherwise maximizes across the taskbar. These
        // four fields use physical pixels relative to the window's monitor.
        // Leave the tracking sizes to WPF so MinWidth and MinHeight still work.
        private static IntPtr BoundToWorkArea(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
        {
            const int WM_GETMINMAXINFO = 0x0024;
            if (message == WM_GETMINMAXINFO && lParam != IntPtr.Zero) {
                var screen = System.Windows.Forms.Screen.FromHandle(hwnd);
                var work = screen.WorkingArea;
                var bounds = screen.Bounds;
                if (work.Width > 0 && work.Height > 0) {
                    // MINMAXINFO starts with ptReserved, ptMaxSize, ptMaxPosition.
                    Marshal.WriteInt32(lParam,8,work.Width);
                    Marshal.WriteInt32(lParam,12,work.Height);
                    Marshal.WriteInt32(lParam,16,work.Left - bounds.Left);
                    Marshal.WriteInt32(lParam,20,work.Top - bounds.Top);
                }
            }
            return IntPtr.Zero;
        }

        private void ConfigureBackdrop()
        {
            if (SystemParameters.HighContrast) return;
            try {
                var handle = new WindowInteropHelper(this).Handle;
                int dark = 1, mica = 2, rounded = 2;
                DwmSetWindowAttribute(handle,20,ref dark,4);
                DwmSetWindowAttribute(handle,33,ref rounded,4);
                if (DwmSetWindowAttribute(handle,38,ref mica,4) == 0) {
                    var src = HwndSource.FromHwnd(handle);
                    if (src != null && src.CompositionTarget != null) {
                        src.CompositionTarget.BackgroundColor = Colors.Transparent;
                        Background = Brushes.Transparent;
                        _root.Background = BrushOf("#A01D1E20");
                    }
                }
            } catch (DllNotFoundException) { }
              catch (EntryPointNotFoundException) { }
        }

        private static TextBlock Symbol(string value, double size, Brush color)
        {
            return new TextBlock { Text = value, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = size, Foreground = color, VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center };
        }

        private static Button Flat(object body, string name, bool close = false)
        {
            var button = new Button { Content = body, Background = Brushes.Transparent, Foreground = Brushes.White,
                BorderThickness = new Thickness(0), Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Center, Style = null };
            AutomationProperties.SetName(button,name);
            var border = new FrameworkElementFactory(typeof(Border),"Surface");
            border.SetValue(Border.CornerRadiusProperty,new CornerRadius(close ? 0 : 5));
            border.SetValue(Border.BackgroundProperty,new TemplateBindingExtension(BackgroundProperty));
            border.SetValue(Border.BorderBrushProperty,Brushes.Transparent);
            border.SetValue(Border.BorderThicknessProperty,new Thickness(1));
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
            presenter.SetValue(HorizontalAlignmentProperty,HorizontalAlignment.Stretch);
            border.AppendChild(presenter);
            var tpl = new ControlTemplate(typeof(Button)) { VisualTree = border };
            var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty,BrushOf(close ? "#C42B1C" : "#1CFFFFFF"),"Surface"));
            var press = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
            press.Setters.Add(new Setter(Border.BackgroundProperty,BrushOf(close ? "#9B1C14" : "#0EFFFFFF"),"Surface"));
            var focus = new Trigger { Property = IsKeyboardFocusedProperty, Value = true };
            focus.Setters.Add(new Setter(Border.BorderBrushProperty,BrushOf("#ABFFFFFF"),"Surface"));
            tpl.Triggers.Add(hover); tpl.Triggers.Add(press); tpl.Triggers.Add(focus);
            button.Template = tpl;
            return button;
        }

        private Button CaptionControl(string glyph,string text,Action action,bool close)
        {
            var result = Flat(Symbol(glyph,10.5,Brushes.White),text,close);
            result.Width = 46; result.Height = 33; result.ToolTip = text;
            result.VerticalAlignment = VerticalAlignment.Top;
            result.Click += delegate { action(); };
            return result;
        }

        private void CreateShell()
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("BetterMonitor.SettingsControls.xaml"))
                Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Load(stream));
            Title = "BetterMonitor plugin options";
            Width = Math.Min(1016,SystemParameters.WorkArea.Width);
            Height = Math.Min(738,SystemParameters.WorkArea.Height);
            MinWidth = Math.Min(630,Width); MinHeight = Math.Min(495,Height);
            // The glass frame also shows the native caption under translucent WPF
            // controls. UseAeroCaptionButtons only affects hit testing.
            WindowStyle = WindowStyle.None;
            WindowStartupLocation = WindowStartupLocation.CenterScreen; ResizeMode = ResizeMode.CanResize;
            Background = BrushOf("#202124"); Foreground = BrushOf("#F6F6F7");
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"); FontSize = 14;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
            WindowChrome.SetWindowChrome(this,new WindowChrome { CaptionHeight=46, ResizeBorderThickness=new Thickness(6),
                GlassFrameThickness=new Thickness(-1), CornerRadius=new CornerRadius(0), UseAeroCaptionButtons=false });
            _root = new Grid { Background = Background, ClipToBounds = true };
            _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(49) });
            _root.RowDefinitions.Add(new RowDefinition());
            _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _root.ColumnDefinitions.Add(_rail = new ColumnDefinition { Width = new GridLength(255) });
            _root.ColumnDefinitions.Add(new ColumnDefinition());
            Content = _root;
            CreateTitleBar();
            var sidebar = new DockPanel { Margin = new Thickness(10,6,6,12) };
            Grid.SetRow(sidebar,1); Grid.SetRowSpan(sidebar,2);
            _root.Children.Add(sidebar);
            var identity = new DockPanel();
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("BetterMonitor.Brand.xaml"))
                Icon = (DrawingImage)XamlReader.Load(stream);
            var brandMark = new Image { Width = 52, Height = 52, Source=Icon, Stretch = Stretch.Uniform };
            DockPanel.SetDock(brandMark,Dock.Left); identity.Children.Add(brandMark);
            var brand = new StackPanel { VerticalAlignment=VerticalAlignment.Center, Margin=new Thickness(12,0,0,0) };
            brand.Children.Add(Label("BetterMonitor",15,true));
            var build = typeof(PluginOptions).Assembly.GetName().Version;
            brand.Children.Add(Label("TrafficMonitor   ·   "+build.ToString(3),12,false));
            identity.Children.Add(brand);
            _identity = new Border { Child=identity, Margin=new Thickness(7,3,6,19) };
            DockPanel.SetDock(_identity,Dock.Top); sidebar.Children.Add(_identity);
            _nav = new StackPanel();
            sidebar.Children.Add(new ScrollViewer { VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled, Content=_nav });
            _pageTitle = Label("",28,true);
            _pageTitle.FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI");
            _pageTitle.Margin = new Thickness(0,0,0,21);
            _body = new ContentControl { HorizontalContentAlignment=HorizontalAlignment.Stretch };
            _content = new StackPanel { Margin=new Thickness(20,8,24,16), MaxWidth=920 };
            _content.Children.Add(_pageTitle); _content.Children.Add(_body);
            _scroll = new ScrollViewer { VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled, Content=_content, CanContentScroll=false };
            Grid.SetRow(_scroll,1); Grid.SetColumn(_scroll,1); _root.Children.Add(_scroll);

            var footer = new DockPanel { Margin=new Thickness(20,12,24,15), LastChildFill=false };
            _saveButton = Button("Save",true); _saveButton.MinWidth = 100; _saveButton.Click += Save;
            var cancel = Button("Cancel",false);
            cancel.MinWidth = 95; cancel.Margin = new Thickness(0,0,9,0);
            cancel.Click += delegate { Close(); };
            foreach (var b in new[] {_saveButton,cancel}) { DockPanel.SetDock(b,Dock.Right); footer.Children.Add(b); }
            var bottom = new Border { Child=footer,BorderBrush=BrushOf("#10FFFFFF"),BorderThickness=new Thickness(0,1,0,0) };
            Grid.SetRow(bottom,2); Grid.SetColumn(bottom,1); _root.Children.Add(bottom);
            SourceInitialized += delegate {
                var source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
                if (source != null) source.AddHook(BoundToWorkArea);
                ConfigureBackdrop();
            };
            SizeChanged += delegate { FitRail(); };
            StateChanged += delegate {
                bool full = WindowState == WindowState.Maximized;
                _root.Margin = full ? new Thickness(4) : new Thickness(0);
                _maxButton.Content = Symbol(full ? "\uE923" : "\uE922",10.5,Brushes.White);
                _maxButton.ToolTip = full ? "Restore" : "Maximize";
                AutomationProperties.SetName(_maxButton,(string)_maxButton.ToolTip);
            };
            PreviewKeyDown += delegate(object sender,KeyEventArgs e) {
                if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { _search.Focus(); _search.SelectAll(); e.Handled = true; }
                else if (e.Key == Key.System && e.SystemKey == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt) { Back(); e.Handled = true; }
                else if (e.Key == Key.Escape && _search.Text.Length != 0) { _search.Clear(); e.Handled = true; }
            };
        }

        private void CreateTitleBar()
        {
            var title = new Grid();
            Grid.SetColumnSpan(title,2); _root.Children.Add(title);
            title.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(223) });
            title.ColumnDefinitions.Add(new ColumnDefinition());
            title.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(154) });
            var left = new StackPanel { Orientation=Orientation.Horizontal, Margin=new Thickness(6,0,0,0) };
            _backButton = Flat(Symbol("\uE72B",15,Brushes.White),"Back");
            _backButton.Width=36; _backButton.Height=34; _backButton.ToolTip="Back";
            _backButton.Click += delegate { Back(); };
            WindowChrome.SetIsHitTestVisibleInChrome(_backButton,true);
            left.Children.Add(_backButton);
            var titleText=Label("BetterMonitor Settings",13,true);
            titleText.Margin=new Thickness(8,0,0,0); titleText.VerticalAlignment=VerticalAlignment.Center;
            left.Children.Add(titleText); title.Children.Add(left);
            var actions=new StackPanel { Orientation=Orientation.Horizontal, HorizontalAlignment=HorizontalAlignment.Right,
                VerticalAlignment=VerticalAlignment.Top };
            WindowChrome.SetIsHitTestVisibleInChrome(actions,true);
            actions.Children.Add(CaptionControl("\uE921","Minimize", delegate { SystemCommands.MinimizeWindow(this); },false));
            _maxButton = CaptionControl("\uE922","Maximize",delegate {
                if (WindowState==WindowState.Maximized) SystemCommands.RestoreWindow(this); else SystemCommands.MaximizeWindow(this);
            },false);
            actions.Children.Add(_maxButton);
            actions.Children.Add(CaptionControl("\uE8BB","Close",Close,true));
            Grid.SetColumn(actions,2); title.Children.Add(actions);
            var finder = new Grid { MaxWidth=510, Height=34, VerticalAlignment=VerticalAlignment.Center };
            _search = TextField("","Find a setting"); _search.Padding = new Thickness(12,4,36,4);
            var placeholder = Label("Find a setting",14,false);
            placeholder.Margin = new Thickness(14,0,32,0); placeholder.IsHitTestVisible=false;
            placeholder.VerticalAlignment=VerticalAlignment.Center;
            var action = Flat(Symbol("\uE721",14,BrushOf("#DCDCE0")),"Search");
            action.HorizontalAlignment=HorizontalAlignment.Right; action.Width=33; action.Margin=new Thickness(0,1,2,2);
            action.Click += delegate { if (_search.Text.Length != 0) _search.Clear(); _search.Focus(); };
            _search.TextChanged += delegate {
                bool exists=_search.Text.Length>0;
                placeholder.Visibility=exists ? Visibility.Collapsed : Visibility.Visible;
                action.Content=Symbol(exists ? "\uE711" : "\uE721",14,BrushOf("#DCDCE0"));
                AutomationProperties.SetName(action,exists ? "Clear search" : "Search");
                if (!_clearingSearch) Search();
            };
            _search.KeyDown += delegate(object sender,KeyEventArgs e) {
                if (e.Key==Key.Enter && _firstResult!=null) { SelectSetting(_firstResult); e.Handled=true; }
            };
            finder.Children.Add(_search); finder.Children.Add(placeholder); finder.Children.Add(action);
            WindowChrome.SetIsHitTestVisibleInChrome(finder,true);
            Grid.SetColumn(finder,1); title.Children.Add(finder);
        }

        private void FitRail()
        {
            bool small = ActualWidth < 830;
            _rail.Width = new GridLength(small ? 70 : 255);
            _identity.Visibility = small ? Visibility.Collapsed : Visibility.Visible;
            foreach (var section in _sections) {
                section.Caption.Visibility = small ? Visibility.Collapsed : Visibility.Visible;
                section.Link.ToolTip = small ? section.Title : null;
            }
        }

        private Section NewSection(string title,string icon,string color,bool preview = false)
        {
            var part = new Section { Title=title, Symbol=icon, Preview=preview };
            var line = new DockPanel { LastChildFill=true };
            part.Marker = new Border { Background=_accent, CornerRadius=new CornerRadius(2), Width=3, Height=17,
                VerticalAlignment=VerticalAlignment.Center, Opacity=0 };
            line.Children.Add(part.Marker);
            var glyph = Symbol(icon,18,BrushOf(color)); glyph.Width=44;
            line.Children.Add(glyph);
            part.Caption = Label(title,14,false); part.Caption.Foreground=Foreground;
            part.Caption.Margin=new Thickness(0); part.Caption.VerticalAlignment=VerticalAlignment.Center;
            line.Children.Add(part.Caption);
            part.Link=Flat(line,title);
            part.Link.Height=40; part.Link.Margin=new Thickness(0,0,0,3);
            part.Link.Click += delegate { Navigate(part,true); };
            _nav.Children.Add(part.Link);
            _sections.Add(part); _building=part;
            return part;
        }

        private void Navigate(Section section, bool remember)
        {
            if (section == null) return;
            if (_current != null && _body.Content == _current.Body) _current.Offset = _scroll.VerticalOffset;
            if (remember && _current != null && _current != section) _history.Push(_current);
            _clearingSearch=true; _search.Clear(); _clearingSearch=false; _firstResult=null;
            _current=section;
            _pageTitle.Text=section.Title;
            _body.Content=section.Body;
            _iconToggle.IsChecked=section.Preview;
            RefreshPreviewMotion();
            foreach (var part in _sections) {
                bool selected = part == section;
                part.Marker.Opacity=selected ? 1 : 0;
                part.Link.Background=selected ? BrushOf("#18FFFFFF") : Brushes.Transparent;
            }
            _backButton.IsEnabled=_history.Count>0;
            _backButton.Opacity=_backButton.IsEnabled ? 1 : .35;
            _scroll.ScrollToVerticalOffset(section.Offset);
            if (_animations.IsChecked==true && (_followWindows.IsChecked != true || SystemParameters.ClientAreaAnimation)) {
                var slide = new TranslateTransform(); _body.RenderTransform=slide;
                slide.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(7,0,TimeSpan.FromMilliseconds(165)) {
                    EasingFunction=new CubicEase { EasingMode=EasingMode.EaseOut } });
                _body.BeginAnimation(OpacityProperty,new DoubleAnimation(.4,1,TimeSpan.FromMilliseconds(150)));
            }
        }

        private void Back()
        {
            if (_search.Text.Length>0) { _search.Clear(); return; }
            if (_history.Count>0) Navigate(_history.Pop(),false);
        }

        private void SelectSetting(Setting setting)
        {
            Navigate(setting.Section,true);
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate {
                setting.Target.BringIntoView();
                setting.Target.BeginAnimation(OpacityProperty,new DoubleAnimation(.42,1,TimeSpan.FromMilliseconds(360)) { FillBehavior=FillBehavior.Stop });
            }));
        }

        private void Search()
        {
            string query=_search.Text.Trim();
            _firstResult=null;
            if (query.Length==0) { Navigate(_current,false); return; }
            if (_current!=null && _body.Content==_current.Body) _current.Offset=_scroll.VerticalOffset;
            _iconToggle.IsChecked=false;
            _backButton.IsEnabled=true; _backButton.Opacity=1;
            var results = new StackPanel();
            var words=query.Split(new[]{' ','\t'},StringSplitOptions.RemoveEmptyEntries);
            foreach (var match in _index.Where(entry=>words.All(word=>entry.Terms.IndexOf(word,StringComparison.CurrentCultureIgnoreCase)>=0))) {
                if (_firstResult==null) _firstResult=match;
                var result = Flat(RowBody(match.Section.Symbol,match.Name,match.Section.Title,Symbol("\uE76C",13,Foreground)),match.Name);
                result.Background=BrushOf("#0FFFFFFF"); result.Margin=new Thickness(0,0,0,4);
                result.Click+=delegate { SelectSetting(match); };
                results.Children.Add(result);
            }
            if (_firstResult==null) results.Children.Add(Label("No settings match your search.",14,false));
            _pageTitle.Text="Search results"; _body.Content=results; _scroll.ScrollToTop();
        }
    }
}
