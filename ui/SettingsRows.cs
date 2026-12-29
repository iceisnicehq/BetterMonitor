using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace BetterMonitor
{
    // Outside TrafficMonitor there is no native item beneath the glass.
    // Reproduce just that layer for the settings preview using the current
    // decoded frame. No second decoder or GIF clock is needed.
    internal sealed class TaskbarPreview : Grid
    {
        private readonly Image _pet = new Image { Width=29, Height=29, Margin=new Thickness(4,0,0,0),
            HorizontalAlignment=HorizontalAlignment.Left, VerticalAlignment=VerticalAlignment.Center };
        private readonly TextBlock _readings = new TextBlock { FontSize=12, FontFamily=new FontFamily("Consolas"),
            LineHeight=14, Margin=new Thickness(39,0,0,0), VerticalAlignment=VerticalAlignment.Center };
        private readonly System.Windows.Documents.Run _percent = new System.Windows.Documents.Run();
        private readonly System.Windows.Documents.Run _agents = new System.Windows.Documents.Run();
        private readonly UsageStrip _strip = new UsageStrip();
        private byte[] _lastPet;
        private bool _resize;
        private int _previewTransparency=-1;
        private readonly Border _background = new Border { Background=new SolidColorBrush(Color.FromRgb(8,9,12)),
            CornerRadius=new CornerRadius(UsageStrip.MinimumHeight/2) };
        public TaskbarPreview()
        {
            Width=76+UsageStrip.Tail; Height=UsageStrip.MinimumHeight;
            Children.Add(_background);
            Children.Add(_pet);
            _readings.Foreground=Brushes.White;
            _readings.Inlines.Add(_percent); _readings.Inlines.Add(new System.Windows.Documents.LineBreak());
            _readings.Inlines.Add(_agents);
            Children.Add(_readings);
            _strip.SetLayout(Width,Height,new Rect(4,4,28,28));
            _strip.Frost.Configure(false,0,0,Height/2);
            Children.Add(_strip);
        }

        internal void PreviewGlass(bool enabled,int transparency,int brightness)
        {
            // Use the settings card's neutral color in the preview. Moving
            // the brightness slider only changes a shader constant.
            _strip.Frost.EdgeBrightness=brightness;
            int value=enabled && !SystemParameters.HighContrast ? transparency : 0;
            if (value==_previewTransparency) return;
            _previewTransparency=value;
            _strip.Frost.Origin=Dock.Left;
            _strip.Frost.Configure(value>0,value,0,Height/2);
            if (value>0) {
                var sample=BitmapSource.Create(1,1,96,96,PixelFormats.Bgr32,null,new byte[]{48,46,46,0},4);
                sample.Freeze();
                _strip.Frost.SetSnapshot(sample);
            }
        }

        internal void SetNotice(ResetNotice notice)
        {
            if (ReferenceEquals(_strip.Notice,notice)) return;
            _strip.SetNotice(notice);
            Width=76+_strip.TailWidth;
            _resize=true;
        }

        internal void Refresh(int left,long reset,int agents,bool estimated,bool motion,int threshold,bool ring,ImageSource fallback,byte[] pixels,
                              PetLayer layout,int opacity,int gap)
        {
            int extra=ring && pixels!=null && layout==PetLayer.Depth ? UsageStrip.DepthHeadroom : 0;
            if (_resize || _strip.Attached!=ring || Height!=UsageStrip.MinimumHeight+extra) {
                _resize=false;
                Height=UsageStrip.MinimumHeight+extra;
                _background.Margin=new Thickness(0,extra,0,0);
                _readings.Margin=new Thickness(39,extra,0,0);
                _strip.HorizontalAlignment=HorizontalAlignment.Right;
                _strip.SetLayout(ring ? Width : _strip.TailWidth,Height,ring ? new Rect(4,4+extra,28,28) : Rect.Empty,extra);
            }
            _strip.SetPet(ring ? pixels : null,layout,opacity,gap,false);
            if (_strip.HasPet) _pet.Source=null;
            else if (pixels==null) _pet.Source=fallback;
            else if (_lastPet!=pixels || _pet.Source==null) _pet.Source=IconSource.Bitmap(pixels);
            _lastPet=pixels;
            _percent.Text=left<0 ? "--%" : left+"%";
            _percent.Foreground=left>=0 && left<threshold ? Brushes.Salmon : Brushes.White;
            _agents.Text=agents<0 ? "?" : agents==0 ? "\u2013" : agents.ToString(CultureInfo.InvariantCulture);
            _strip.Refresh(ring ? left : -1,reset,agents,estimated,motion);
        }
    }

    internal sealed partial class PluginOptions
    {
        private static TextBlock Label(string caption,double size,bool strong)
        {
            return new TextBlock { Text=caption, FontSize=Math.Max(12,size),
                FontWeight=strong ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground=BrushOf(strong ? "#F7F7F8" : "#C7C7CA"),
                TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,0,0,4) };
        }

        private static Brush BrushOf(string value)
        {
            var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(value);
            brush.Freeze(); return brush;
        }

        private static Button Button(string caption,bool primary)
        {
            return new Button { Content=caption, Padding=new Thickness(14,6,14,6), Margin=new Thickness(0),
                Background=BrushOf(primary ? "#D3B7EB" : "#39393B"), Foreground=BrushOf(primary ? "#21172B" : "#F6F6F8"),
                BorderBrush=BrushOf(primary ? "#80FFFFFF" : "#20FFFFFF"), BorderThickness=new Thickness(1), Cursor=Cursors.Hand,
                FontSize=13 };
        }

        private static TextBox TextField(string value,string name)
        {
            var field = new TextBox { Text=value ?? "", VerticalContentAlignment=VerticalAlignment.Center, FontSize=14 };
            AutomationProperties.SetName(field,name);
            return field;
        }

        private static void Group(Panel parent,string title)
        {
            var header = Label(title,14,true);
            header.Margin = new Thickness(1,parent.Children.Count == 0 ? 0 : 20,0,9);
            parent.Children.Add(header);
        }

        private void Register(string name,string terms,FrameworkElement target)
        {
            _index.Add(new Setting { Name=name, Section=_building, Terms=_building.Title+" "+name+" "+terms, Target=target });
        }

        private FrameworkElement RowBody(string glyph,string caption,string detail,FrameworkElement control)
        {
            var row = new Grid { Margin = new Thickness(18,9,16,9), MinHeight=46 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(37) });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width=GridLength.Auto });
            var symbol = Symbol(glyph,18,Foreground); symbol.HorizontalAlignment=HorizontalAlignment.Left;
            row.Children.Add(symbol);
            var pair = new StackPanel { VerticalAlignment=VerticalAlignment.Center, Margin=new Thickness(0,0,14,0) };
            var title = Label(caption,14,false); title.Foreground = Foreground; title.Margin=new Thickness(0);
            pair.Children.Add(title);
            if (!String.IsNullOrEmpty(detail)) {
                var help = Label(detail,12,false); help.Margin = new Thickness(0,3,0,0); pair.Children.Add(help);
            }
            Grid.SetColumn(pair,1); row.Children.Add(pair);
            control.VerticalAlignment=VerticalAlignment.Center;
            Grid.SetColumn(control,2); row.Children.Add(control);
            return row;
        }

        private Border Surface(Panel parent,UIElement child,bool inset)
        {
            var card = new Border { Background=BrushOf("#0FFFFFFF"), BorderThickness=new Thickness(1), BorderBrush=BrushOf("#12000000"),
                CornerRadius=new CornerRadius(5), Margin=new Thickness(0,0,0,3), Padding=inset ? new Thickness(18,15,18,12) : new Thickness(0),
                Child=child };
            card.IsEnabledChanged += delegate { card.Opacity = card.IsEnabled ? 1 : .55; };
            parent.Children.Add(card);
            return card;
        }

        private Border SettingRow(Panel parent,string icon,string label,string detail,FrameworkElement control)
        {
            var border=Surface(parent,RowBody(icon,label,detail,control),false);
            Register(label,detail,border);
            return border;
        }

        private void AnimateSwitch(CheckBox check)
        {
            check.Click += delegate {
                if (!_animations.IsChecked.GetValueOrDefault() || (_followWindows.IsChecked==true && !SystemParameters.ClientAreaAnimation)) return;
                var thumb = check.Template.FindName("SwitchThumb",check) as FrameworkElement;
                if (thumb == null) return;
                bool on = check.IsChecked == true;
                var offPosition = new Thickness(3,0,0,0);
                var onPosition = new Thickness(23,0,0,0);
                thumb.BeginAnimation(MarginProperty,new ThicknessAnimation(on?offPosition:onPosition,on?onPosition:offPosition,
                    TimeSpan.FromMilliseconds(130)) { FillBehavior=FillBehavior.Stop, EasingFunction=new QuadraticEase { EasingMode=EasingMode.EaseOut } });
            };
        }

        private CheckBox Switch(Panel parent,string icon,string caption,string detail,bool value)
        {
            var check = new CheckBox { Style=(Style)FindResource("SettingSwitch"), IsChecked=value, Cursor=Cursors.Hand };
            AnimateSwitch(check);
            AutomationProperties.SetName(check,caption);
            if (!String.IsNullOrEmpty(detail)) AutomationProperties.SetHelpText(check,detail);
            SettingRow(parent,icon,caption,detail,check);
            return check;
        }

        private Slider SliderRow(Panel parent,string icon,string caption,int current,int max,string unit,int min=0)
        {
            var line = new StackPanel { Orientation=Orientation.Horizontal };
            var read = Label(current+unit,13,false);
            read.Foreground=Foreground; read.Margin=new Thickness(0,0,15,0); read.VerticalAlignment=VerticalAlignment.Center;
            var slider = new Slider { Minimum=min, Maximum=max, Value=current, TickFrequency=1, IsSnapToTickEnabled=true,
                IsMoveToPointEnabled=true, Width=166, VerticalAlignment=VerticalAlignment.Center };
            AutomationProperties.SetName(slider,caption);
            slider.ValueChanged += delegate { read.Text=((int)slider.Value).ToString(CultureInfo.CurrentCulture)+unit; };
            line.Children.Add(read); line.Children.Add(slider);
            SettingRow(parent,icon,caption,"",line);
            return slider;
        }

        private TextBox NumberRow(Panel parent,string icon,string caption,string hint,int value,int max,string unit)
        {
            var line=new StackPanel { Orientation=Orientation.Horizontal };
            var box = TextField(value.ToString(CultureInfo.InvariantCulture),caption);
            box.Width=74; box.TextAlignment=TextAlignment.Right; box.MaxLength=max.ToString().Length;
            box.Tag=max;
            box.PreviewTextInput += delegate(object sender,TextCompositionEventArgs e) {
                int ignored;
                e.Handled = !Int32.TryParse(e.Text,NumberStyles.None,CultureInfo.InvariantCulture,out ignored);
            };
            var suffix=Label(unit,13,false); suffix.VerticalAlignment=VerticalAlignment.Center;
            suffix.Margin=new Thickness(9,0,0,0); suffix.MinWidth=25;
            line.Children.Add(box); line.Children.Add(suffix);
            SettingRow(parent,icon,caption,hint,line);
            return box;
        }

        private StackPanel Inset(Panel parent,string label,string keywords)
        {
            var inset=new StackPanel();
            var card=Surface(parent,inset,true);
            Register(label,keywords,card);
            return inset;
        }

        private void AddProvider(Panel panel,string id,string name)
        {
            var box = new StackPanel();
            var card = Surface(panel,box,false);
            Register(name,"source folder directory sessions log data",card);
            var row = new StackPanel { Orientation=Orientation.Horizontal };
            var check = new CheckBox { Style=(Style)FindResource("SettingSwitch"), IsChecked=Array.IndexOf(_draft.Providers,id)>=0 };
            AnimateSwitch(check);
            _providers[id]=check; AutomationProperties.SetName(check,name);
            var more=Flat(Symbol("\uE70D",13,Foreground),"Choose "+name+" folder");
            more.Margin=new Thickness(10,0,-6,0); more.Width=34; more.Height=34;
            row.Children.Add(check); row.Children.Add(more);
            box.Children.Add(RowBody("\uE8B7",name,"",row));
            var details = new DockPanel { Margin=new Thickness(54,0,15,14), Visibility=Visibility.Collapsed };
            var browse = Button("Browse…",false); browse.Margin=new Thickness(8,0,0,0);
            browse.Click+=delegate { Browse(id); }; DockPanel.SetDock(browse,Dock.Right); details.Children.Add(browse);
            _roots[id]=TextField(Root(id),name+" data folder"); _roots[id].ToolTip="Leave blank to use the default data folder.";
            details.Children.Add(_roots[id]); box.Children.Add(details);
            more.Click+=delegate {
                bool open=details.Visibility!=Visibility.Visible;
                details.Visibility=open ? Visibility.Visible : Visibility.Collapsed;
                more.Content=Symbol(open ? "\uE70E" : "\uE70D",13,Foreground);
            };
        }

        internal void LiveReadings(HardwareSample sample, int remaining, long reset, int agents, bool estimate, byte[] pixels)
        {
            if (_stripDemo == null) return;
            bool motion = _animations.IsChecked==true && (_followWindows.IsChecked!=true || SystemParameters.ClientAreaAnimation);
            _stripDemo.Refresh(remaining,reset,agents,estimate,motion,(int)_lowQuota.Value,_quotaRing.IsChecked==true,Icon,pixels,
                               (PetLayer)(_petLayout.SelectedIndex+1),(int)_petOpacity.Value,_draft.PluginAgentGap);
            _hardwareLast=sample;
            if (sample!=null) DrawHardwarePreview();
            else _hardwareDemo.Visibility = Visibility.Collapsed;
        }

        private void DrawHardwarePreview()
        {
            if (_hardwareLast==null || _hardwareDemo==null) return;
            var copy=_draft.Clone();
            copy.HardwareTraffic=_hardwareTraffic.IsChecked==true;
            copy.HardwareTemperatures=_hardwareTemperatures.IsChecked==true;
            copy.HardwareBars=_hardwareBars.IsChecked==true;
            _hardwareDemo.Refresh(_hardwareLast,copy,_hardwareDemo.IsVisible && _animations.IsChecked==true);
            _hardwareDemo.Visibility=Visibility.Visible;
        }
    }
}
