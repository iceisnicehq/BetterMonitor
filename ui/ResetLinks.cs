using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace BetterMonitor
{
    internal static class ResetLinks
    {
        private const string Tracker = "https://codex-reset.com/";
        internal static Hyperlink Credit()
        {
            var link=new Hyperlink(new Run("Data: codex-reset.com")) {
                NavigateUri=new Uri(Tracker), TextDecorations=null, Cursor=Cursors.Hand,
                Foreground=new SolidColorBrush(Color.FromRgb(193,201,211))
            };
            AutomationProperties.SetName(link,"Open Codex Reset, the source of reset announcements");
            link.MouseEnter+=delegate { link.TextDecorations=TextDecorations.Underline; };
            link.MouseLeave+=delegate { link.TextDecorations=null; };
            link.RequestNavigate+=delegate(object sender,System.Windows.Navigation.RequestNavigateEventArgs e) {
                e.Handled=true;
                Open(null);
            };
            return link;
        }

        // SourcePost is reconstructed from a validated numeric Tibo status ID.
        // Never open a URL, protocol or command supplied by the feed.
        internal static void Open(ResetNotice notice)
        {
            string target=notice==null ? Tracker : notice.SourcePost;
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute=true }); }
            catch (Exception ex) { Trace.WriteLine("Unable to open the reset source. "+ex.GetType().Name); }
        }
    }

    internal sealed partial class PluginOptions
    {
        private ResetNotice _notice;
        private Button _postButton;
        private TextBlock _noticeStatus;

        private void AddResetSource(Panel page)
        {
            var source=new Grid { Margin=new Thickness(16,3,14,8) };
            source.ColumnDefinitions.Add(new ColumnDefinition());
            source.ColumnDefinitions.Add(new ColumnDefinition { Width=GridLength.Auto });
            var link=new TextBlock { FontSize=12, Margin=new Thickness(0,0,0,2) };
            link.Inlines.Add(ResetLinks.Credit());
            var lines=new StackPanel { VerticalAlignment=VerticalAlignment.Center };
            lines.Children.Add(link);
            _noticeStatus=Label("",12,false);
            lines.Children.Add(_noticeStatus);
            _postButton=Button("View post",false);
            _postButton.Margin=new Thickness(8,0,0,0);
            _postButton.Click+=delegate { if (_notice!=null && _notice.Expires>DateTimeOffset.UtcNow) ResetLinks.Open(_notice); };
            Grid.SetColumn(_postButton,1);
            source.Children.Add(lines); source.Children.Add(_postButton);
            page.Children.Add(source);
            _resetNews.Checked+=delegate { DisplayNews(); };
            _resetNews.Unchecked+=delegate { DisplayNews(); };
            DisplayNews();
        }

        internal void ShowResetNotice(ResetNotice notice)
        {
            if (ReferenceEquals(_notice,notice)) return;
            _notice=notice;
            DisplayNews();
        }

        private void DisplayNews()
        {
            CheckBox codex;
            bool available=!_providers.TryGetValue("codex",out codex) || codex.IsChecked==true;
            _resetNews.IsEnabled=available;
            var active=available && _resetNews.IsChecked==true ? _notice : null;
            _postButton.Visibility=active!=null ? Visibility.Visible : Visibility.Collapsed;
            _noticeStatus.Text=!available ? "Enable Codex under Providers to check for resets." :
                active!=null ? active.Caption+(active.Target.HasValue ? " (local time)" : "") :
                _resetNews.IsChecked==true ? (_draft.ShowResetNews ? "No current announcement to display." : "Save to start checking.") :
                "No requests while this setting is off.";
            _stripDemo.SetNotice(active);
        }
    }
}
