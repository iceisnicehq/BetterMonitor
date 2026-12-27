// Check the click-through boundary with a real, invisible WPF handle.
// No browser navigation, input injection, profile reads or network calls.
using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;

internal static class ResetHoverTest
{
    private const BindingFlags All=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    [DllImport("user32.dll", EntryPoint="GetWindowLongW")] private static extern int Style(IntPtr hwnd,int index);
    private static object Read(object obj,string name) { return obj.GetType().GetField(name,All).GetValue(obj); }
    private static object Call(object obj,string name,params object[] args) { return obj.GetType().GetMethod(name,All).Invoke(obj,args); }
    private static void Require(bool ok,string detail) { if(!ok)throw new InvalidOperationException(detail); }

    private static async Task Test(Assembly app)
    {
        var type=app.GetType("BetterMonitor.HoverWindow",true);
        var host=(Window)Activator.CreateInstance(type,All,null,new object[]{false},null);
        try {
            var strip=(FrameworkElement)Read(host,"Usage");
            host.ShowActivated=false; host.Topmost=false; host.Opacity=0;
            host.Left=20; host.Top=20; host.Width=264; host.Height=36;
            var noticeType=app.GetType("BetterMonitor.ResetNotice",true);
            string raw=@"{""updated_at"":""2026-07-14T11:00:00Z"",""official_signal"":{
                  ""signal_type"":""hint"",""url"":""https://x.com/thsottiaux/status/1234567890123456789"",
                  ""at"":""2026-07-14T10:00:00Z"",""summary"":""Soon""}}";
            object notice=noticeType.GetMethod("Parse",All).Invoke(null,new object[]{raw,new DateTimeOffset(2026,7,14,11,0,0,TimeSpan.Zero)});
            Require(notice!=null,"Missing news fixture.");
            Call(strip,"SetNotice",notice);
            Call(strip,"SetLayout",264d,36d,new Rect(4,4,28,28),0d);
            Call(strip,"Refresh",68,DateTimeOffset.UtcNow.AddDays(2).ToUnixTimeSeconds(),1,false,false);
            host.Show();
            host.UpdateLayout();
            type.GetProperty("Showing",All).SetValue(host,true,null);
            var handle=new WindowInteropHelper(host).Handle;
            Require(!host.IsHitTestVisible && (Style(handle,-20)&0x20)!=0,"The taskbar must stay click-through.");
            var date=(TextBlock)Read(strip,"_newsDate");
            var point=date.PointToScreen(new Point(8,6));
            var pet=strip.PointToScreen(new Point(13,15));
            Require((bool)Call(host,"OverNewsTail",(int)point.X,(int)point.Y) &&
                !(bool)Call(host,"OverNewsTail",(int)pet.X,(int)pet.Y),"Date and pet hover bounds overlap.");
            await Task.Delay(130);
            Require(((TextBlock)Read(strip,"_newsCountdown")).Text=="Possible" && date.Text=="Time TBD" &&
                !date.IsHitTestVisible && !(date.Inlines.FirstInline is Hyperlink),
                "Undated hints must stay brief and click-through.");
            Call(host,"Dismiss",false);
            Require(!(bool)Call(host,"OverNewsTail",(int)point.X,(int)point.Y),"Dismiss left an active hover zone.");

            var stats=(FrameworkElement)Activator.CreateInstance(app.GetType("BetterMonitor.AgentPopover",true),new object[]{""});
            var prefs=Activator.CreateInstance(app.GetType("BetterMonitor.Preferences",true));
            prefs.GetType().GetProperty("ShowResetNews").SetValue(prefs,true,null);
            Call(stats,"ApplyPreferences",prefs);
            var section=(StackPanel)Read(stats,"_resetDetails");
            Require(section.Visibility==Visibility.Collapsed,"An empty forecast reserved space in statistics.");
            Require((bool)Call(stats,"SetResetNotice",notice) && !(bool)Call(stats,"SetResetNotice",notice),"Notice changes must be idempotent.");
            stats.Measure(new Size(368,380)); stats.Arrange(new Rect(stats.DesiredSize));stats.UpdateLayout();
            Require(section.Visibility==Visibility.Visible && section.ActualHeight>0 && section.ActualHeight<58,
                "The announcement must fit inside the fixed allowance card.");
            var links=(Grid)section.Children[1];
            Require(((TextBlock)links.Children[0]).Text=="Possible reset" && ((TextBlock)links.Children[1]).Text=="Time TBD" &&
                Grid.GetRow(links.Children[1])==1,"Statistics must put the timing under the heading.");
            string[] urls={"https://x.com/thsottiaux/status/1234567890123456789","https://codex-reset.com/"};
            for(int i=0;i<urls.Length;i++){
                var text=(TextBlock)links.Children[i+2];
                var link=text.Inlines.FirstInline as Hyperlink;
                Require(link!=null && link.NavigateUri.AbsoluteUri==urls[i] && text.IsHitTestVisible && text.ActualWidth>0,
                    "Statistics needs a working tracker link and an original post link.");
            }
            Call(stats,"SetResetNotice",new object[]{null});
            Require(section.Visibility==Visibility.Collapsed && section.Children.Count==0,"Stale links survived notice expiry.");
            Console.WriteLine("Click-through taskbar, undated hint, statistics links and dismissal passed.");
        } finally { host.Close(); }
    }

    [STAThread] public static int Main(string[] args)
    {
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        int exit=1;
        app.Startup+=async delegate {
            try { await Test(Assembly.LoadFrom(Path.GetFullPath(args[0])));exit=0; }
            catch(Exception e) { Console.Error.WriteLine(e); }
            finally { app.Shutdown(); }
        };
        app.Run();
        return exit;
    }
}
