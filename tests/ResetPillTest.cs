// Real WPF windows at zero opacity. No network, input injection, or live profile.
using System;
using System.Collections;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using CursorPoint = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;

internal static class ResetPillTest
{
    const BindingFlags All=BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    [DllImport("user32.dll",EntryPoint="GetWindowLongW")] static extern int Style(IntPtr hwnd,int index);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    static object Field(object obj,string name) { return obj.GetType().GetField(name,All).GetValue(obj); }
    static object Call(object obj,string name,params object[] args) { return obj.GetType().GetMethod(name,All).Invoke(obj,args); }
    static void Check(bool ok,string detail) { if (!ok) throw new Exception(detail); }

    static Button FindPreview(DependencyObject parent)
    {
        if (AutomationProperties.GetAutomationId(parent)=="ResetAnnouncementPillPreviewButton") return parent as Button;
        foreach (object child in LogicalTreeHelper.GetChildren(parent)) {
            var item=child as DependencyObject;
            if (item==null) continue;
            var button=FindPreview(item);
            if (button!=null) return button;
        }
        return null;
    }

    static void Settings(Assembly app,object prefs)
    {
        var options=(Window)Activator.CreateInstance(app.GetType("BetterMonitor.PluginOptions",true),new object[]{prefs,null});
        try {
            var feed=(CheckBox)Field(options,"_resetNews");
            var toggle=(CheckBox)Field(options,"_resetPill");
            var codex=(CheckBox)((IDictionary)Field(options,"_providers"))["codex"];
            Check(feed.IsChecked==false && toggle.IsChecked==true && !toggle.IsEnabled,"The public service must start opt-in.");
            int previews=0;
            options.GetType().GetEvent("PreviewResetPill",All).GetAddMethod(true).Invoke(options,
                new object[]{new Action(delegate { ++previews; })});
            foreach (var section in (IEnumerable)Field(options,"_sections")) {
                var preview=FindPreview((DependencyObject)Field(section,"Body"));
                if (preview!=null) {
                    Check(preview.IsEnabled,"Offline preview is disabled.");
                    preview.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
            }
            Check(previews==1 && feed.IsChecked==false,"Preview must be available offline without enabling the feed.");
            feed.IsChecked=true; Check(toggle.IsEnabled,"No pill setting after opt-in.");
            codex.IsChecked=false; Check(!toggle.IsEnabled,"Pill enabled for a disabled provider.");
            codex.IsChecked=true; Check(toggle.IsEnabled,"Re-enabling Codex didn't restore the setting.");
            feed.IsChecked=false; Check(!toggle.IsEnabled,"Opt-out must also disable automatic notices.");
        } finally { options.Close(); }
    }

    static async Task Test(Assembly app)
    {
        object prefs=Activator.CreateInstance(app.GetType("BetterMonitor.Preferences",true));
        Settings(app,prefs);
        Type type=app.GetType("BetterMonitor.ResetPill",true);
        var pill=(Window)Activator.CreateInstance(type,true);
        pill.Opacity=0;
        try {
            int dismissed=0;
            type.GetEvent("Acknowledged",All).GetAddMethod(true).Invoke(pill,
                new object[]{new Action(delegate { ++dismissed; Call(pill,"Dismiss",false); })});
            var now=new DateTimeOffset(2026,12,30,1,5,0,TimeSpan.Zero);
            object sample=app.GetType("BetterMonitor.ResetNotice",true).GetMethod("Preview",All).Invoke(null,new object[]{now});
            var pointer=new CursorPoint(12,45);
            var pet=new Rectangle(610,581,1,34);
            var work=new Rectangle(0,0,640,576);
            Action<bool> show=delegate(bool motion) {
                Check((bool)Call(pill,"Present",sample,pet,work,1d,pointer,prefs,false,motion),"Pill failed to show.");
                pill.UpdateLayout();
            };
            show(true);
            var handle=new WindowInteropHelper(pill).Handle;
            var outline=(RectangleGeometry)Field(pill,"_mask");
            Check(outline.HasAnimatedProperties,"The opening has no animation.");
            var bounds=(Rectangle)Field(pill,"_position");
            Check(work.Contains(bounds) && bounds.Bottom<=pet.Top,"Announcement obscures the tray or runs off the right edge.");
            Check((Style(handle,-20)&0x080000a0)==0x08000080 && !pill.ShowActivated && GetForegroundWindow()!=handle,
                "The announcement must receive its own click without taking focus.");
            int ticket=(int)Field(pill,"_transition");
            prefs.GetType().GetProperty("GlassEdgeBrightness").SetValue(prefs,87,null);
            show(true);
            var glass=Field(pill,"_frost");
            Check((int)glass.GetType().GetProperty("EdgeBrightness",All).GetValue(glass,null)==87,
                "The visible announcement retained the previous edge brightness.");
            Check((int)Field(pill,"_transition")==ticket,"A repeated poll restarted the animation.");
            await Task.Delay(480);
            var when=(TextBlock)Field(pill,"_when");
            var label=(TextBlock)Field(pill,"_caption");
            Check(label.Text=="Reset at" && when.Text==now.AddHours(1).ToLocalTime().ToString("MMM d, HH:mm",System.Globalization.CultureInfo.InvariantCulture),
                "Incorrect preview text or date format.");
            Check(label.ActualHeight>0 && when.ActualHeight>0 && label.ActualHeight+when.ActualHeight<=pill.ActualHeight &&
                  label.TranslatePoint(new Point(),pill).Y<when.TranslatePoint(new Point(),pill).Y,"Both lines must fit.");
            Check(outline.Rect.Width==pill.Width && outline.Rect.Height==pill.Height,"Expansion didn't finish.");
            Call(pill,"CheckHover",pointer,true,0L);
            Call(pill,"CheckHover",pointer,true,7200000L);
            Check(dismissed==0 && pill.IsVisible,"A stationary pointer acknowledged the announcement.");
            var moved=new CursorPoint(612,585);
            Call(pill,"CheckHover",moved,true,7200010L);
            Call(pill,"CheckHover",pointer,false,7200080L);
            Call(pill,"CheckHover",moved,true,7200900L);
            Check(dismissed==0,"Just crossing the pet dismissed the notice.");
            Call(pill,"CheckHover",moved,true,7201150L);
            Check(dismissed==1 && !pill.IsVisible,"Hover did not acknowledge the notice.");
            pet=new Rectangle(-798,0,1,34);
            work=new Rectangle(-800,40,800,540);
            show(false);
            bounds=(Rectangle)Field(pill,"_position");
            Check(work.Contains(bounds) && bounds.Top>=pet.Bottom && !outline.HasAnimatedProperties,
                "Top taskbar, secondary monitor, or disabled motion failed.");
            var button=(Button)Field(pill,"_dismiss");
            var press=new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left) { RoutedEvent=Mouse.PreviewMouseDownEvent };
            button.RaiseEvent(press);
            Check(press.Handled && dismissed==2 && !pill.IsVisible,"Click must be consumed by the announcement.");
            show(true); Call(pill,"Dismiss",true); show(false);
            await Task.Delay(260);
            Check(pill.IsVisible && GetForegroundWindow()!=handle,"A stale close animation hid a newer announcement.");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(dismissed==3 && !pill.IsVisible,"Accessible dismissal failed.");
            Console.WriteLine("Reset pill preview, opt-in, focus, two lines, motion, screen edges, hover, click and reopen passed.");
        } finally { pill.Close(); }
    }

    [STAThread] public static int Main(string[] args)
    {
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        int exit=1;
        app.Startup+=async delegate {
            try { await Test(Assembly.LoadFrom(Path.GetFullPath(args[0]))); exit=0; }
            catch(Exception e) { Console.Error.WriteLine(e); }
            finally { app.Shutdown(); }
        };
        app.Run();
        return exit;
    }
}
