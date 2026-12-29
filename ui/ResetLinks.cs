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

        // Only the tracker and validated numeric Tibo status URLs can open.
        internal static Hyperlink Link(ResetNotice notice, bool post, Brush color)
        {
            string target=post ? notice.SourcePost : Tracker;
            var link=new Hyperlink(new Run(post ? "Tibo’s post" : "Data: codex-reset.com")) {
                NavigateUri=new Uri(target), TextDecorations=null, Cursor=Cursors.Hand, Foreground=color
            };
            AutomationProperties.SetName(link,post ? "Open Tibo’s post on X" : "Open Codex Reset, the source of reset announcements");
            link.MouseEnter+=delegate { link.TextDecorations=TextDecorations.Underline; };
            link.MouseLeave+=delegate { link.TextDecorations=null; };
            link.RequestNavigate+=delegate(object sender,System.Windows.Navigation.RequestNavigateEventArgs e) {
                e.Handled=true;
                if (post && notice.Expires<=DateTimeOffset.UtcNow) return;
                try { Process.Start(new ProcessStartInfo(target) { UseShellExecute=true }); }
                catch (Exception ex) { Trace.WriteLine("Unable to open the reset source. "+ex.GetType().Name); }
            };
            return link;
        }
    }

    internal sealed partial class PluginOptions
    {
        private ResetNotice _notice;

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
            _resetPill.IsEnabled=available && _resetNews.IsChecked==true;
            _stripDemo.SetNotice(available && _resetNews.IsChecked==true ? _notice : null);
        }
    }
}
