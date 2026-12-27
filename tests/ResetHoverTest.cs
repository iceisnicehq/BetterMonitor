// Check the click-through boundary with a real, invisible WPF handle.
// No browser navigation, input injection, profile reads or network calls.
using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
            host.Left=20; host.Top=20; host.Width=314; host.Height=36;
            var noticeType=app.GetType("BetterMonitor.ResetNotice",true);
            string raw=@"{""updated_at"":""2026-07-14T11:00:00Z"",""official_signal"":{
                  ""signal_type"":""hint"",""url"":""https://x.com/thsottiaux/status/1234567890123456789"",
                  ""at"":""2026-07-14T10:00:00Z"",""summary"":""Soon""}}";
            object notice=noticeType.GetMethod("Parse",All).Invoke(null,new object[]{raw,new DateTimeOffset(2026,7,14,11,0,0,TimeSpan.Zero)});
            Require(notice!=null,"Missing news fixture.");
            Call(strip,"SetNotice",notice);
            Call(strip,"SetLayout",314d,36d,new Rect(4,4,28,28),0d);
            Call(strip,"Refresh",68,DateTimeOffset.UtcNow.AddDays(2).ToUnixTimeSeconds(),1,false,false);
            host.Show();
            host.UpdateLayout();
            type.GetProperty("Showing",All).SetValue(host,true,null);
            var handle=new WindowInteropHelper(host).Handle;
            Require(!host.IsHitTestVisible && (Style(handle,-20)&0x20)!=0,"The taskbar must stay click-through.");
            var credit=(TextBlock)Read(strip,"_credit");
            var point=credit.PointToScreen(new Point(8,6));
            var pet=strip.PointToScreen(new Point(13,15));
            Require((bool)Call(host,"OverNewsTail",(int)point.X,(int)point.Y) &&
                !(bool)Call(host,"OverNewsTail",(int)pet.X,(int)pet.Y),"Credit and pet hover bounds overlap.");
            Call(strip,"ShowCreditLink",true);
            var popup=(Popup)Read(strip,"_creditPopup");
            var label=(TextBlock)popup.Child;
            label.Opacity=0;
            await Task.Delay(130);
            Require((Style(handle,-20)&0x20)!=0,"Enabling the source link disabled click-through.");
            Require(popup.IsOpen && label.IsVisible && label.IsHitTestVisible && label.Inlines.FirstInline is Hyperlink,
                "The source link does not receive clicks.");
            var position=label.PointToScreen(new Point(8,6));
            Require(Math.Abs(point.X-position.X)<3 && Math.Abs(point.Y-position.Y)<3 &&
                Math.Abs(credit.ActualWidth-label.ActualWidth)<3 && Math.Abs(credit.ActualHeight-label.ActualHeight)<3,
                "The source link shifted on open. Anchor="+point+" Popup="+position+" Widths="+credit.ActualWidth+" / "+label.ActualWidth);
            Require(label.InputHitTest(new Point(label.ActualWidth/2,label.ActualHeight/2))!=null,"The credit has no hit target.");
            Call(host,"Dismiss",false);
            Require(!popup.IsOpen && credit.Opacity==1,"Dismiss left an invisible link on the taskbar.");
            Console.WriteLine("Click-through taskbar, attribution bounds, pointer regions and dismissal passed.");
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
