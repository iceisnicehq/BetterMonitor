// Real HWND ordering, without activating anything or moving the pointer.
// The transparent stand-in taskbar and the strip live only in this test.
using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Rectangle = System.Drawing.Rectangle;

internal static class TaskbarLayer
{
    const BindingFlags Members=BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    static readonly IntPtr Topmost=new IntPtr(-1);
    delegate bool Visit(IntPtr hwnd,IntPtr state);
    [DllImport("user32.dll")] static extern bool EnumWindows(Visit callback,IntPtr state);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint="GetWindowLongW")] static extern int Style(IntPtr hwnd,int index);
    [DllImport("user32.dll", EntryPoint="SetWindowLongW")] static extern int SetStyle(IntPtr hwnd,int index,int style);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr CreateWindowEx(int ex,string cls,string text,int style,int x,int y,int w,int h,IntPtr parent,IntPtr menu,IntPtr instance,IntPtr param);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd,int command);

    static bool Above(IntPtr first,IntPtr other)
    {
        bool above=false;
        EnumWindows(delegate(IntPtr hwnd,IntPtr ignored) {
            if(hwnd==first) above=true;
            return hwnd!=first && hwnd!=other;
        },IntPtr.Zero);
        return above;
    }

    static void Check(bool success,string detail)
    {
        if(!success) throw new Exception(detail);
    }

    static void Raise(IntPtr hwnd)
    {
        Check(SetWindowPos(hwnd,Topmost,0,0,0,0,0x0213),"Could not reorder a fixture window.");
    }

    static Window CreateBar()
    {
        var bar=new Window {
            WindowStyle=WindowStyle.None, ShowActivated=false, Topmost=true, ShowInTaskbar=false,
            AllowsTransparency=true, IsHitTestVisible=false, Background=Brushes.Transparent, Opacity=0,
            Left=20, Top=40, Width=560, Height=42
        };
        var h=new WindowInteropHelper(bar).EnsureHandle();
        SetStyle(h,-20,Style(h,-20)|0x08000020);
        bar.Show();
        return bar;
    }

    static async Task Test(Assembly app)
    {
        var prefs=Activator.CreateInstance(app.GetType("BetterMonitor.Preferences",true));
        var type=app.GetType("BetterMonitor.HoverWindow",true);
        var pill=(Window)Activator.CreateInstance(type,Members,null,new object[]{false},null);
        ((UIElement)pill.Content).Opacity=0;
        var bar=CreateBar();
        var shell=new WindowInteropHelper(bar).Handle;
        var child=CreateWindowEx(0,"STATIC","Test item",0x50000000,0,0,360,40,shell,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
        Check(child!=IntPtr.Zero,"No embedded taskbar child.");
        var pixels=new byte[64*64*4]; for(int i=3;i<pixels.Length;i+=4)pixels[i]=255;
        var usage=type.GetField("Usage",Members).GetValue(pill);
        var refresh=usage.GetType().GetMethod("Refresh",Members);
        var present=type.GetMethod("Present",Members);
        var dismiss=type.GetMethod("Dismiss",Members);
        var verify=type.GetMethod("EnsureTaskbarLayer",Members);
        Func<IntPtr,IntPtr,bool> owns=(host,tray)=>(bool)verify.Invoke(pill,new object[]{host,tray});
        var item=new Rectangle(50,44,86,32);
        var ring=new Rectangle(54,46,28,28);
        Action<bool> draw=delegate(bool animate) {
            refresh.Invoke(usage,new object[]{44,DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds(),1,false,animate});
            present.Invoke(pill,new object[]{item,Rectangle.Empty,(uint)96,prefs,false,animate,ring,pixels,false});
        };
        try {
            draw(true);
            var overlay=new WindowInteropHelper(pill).Handle;
            await Task.Delay(275);
            Check(owns(child,shell) && Above(overlay,shell),"Initial layer not above host.");
            Check((bool)usage.GetType().GetProperty("HasPet",Members).GetValue(usage,null),"Custom pet missing from the fixture.");
            var turn=type.GetField("_turn",Members);
            int opening=(int)turn.GetValue(pill);
            for(int i=0;i<3;i++){
                var host=i==0 ? shell : child;
                Raise(shell);
                Check(Above(shell,overlay) && IsWindowVisible(overlay) && pill.IsVisible,
                    "The stand-in taskbar did not cover the still-visible pill.");
                // Same item, same screen bounds and no pointer motion. The existing
                // poll must recover without replaying the opening animation.
                await Task.Delay(50);
                draw(true);
                Check(owns(host,IntPtr.Zero) && Above(overlay,shell),"The taskbar still covers the pet after a hover poll.");
                Check((int)turn.GetValue(pill)==opening,"Recovery replayed the hover animation.");
                Check(GetForegroundWindow()!=overlay,"The repair stole focus.");
            }
            Check((Style(overlay,-20)&0x08000020)==0x08000020,"The repair made the pill interactive.");
            // A different topmost window is not a reason to raise the pill.
            var unrelated=CreateBar();
            try {
                var other=new WindowInteropHelper(unrelated).Handle;
                Raise(other);
                Check(Above(other,overlay) && owns(child,shell) && Above(other,overlay),"The pill competed with an unrelated window.");
                Check(owns(shell,other) && Above(overlay,other),"An independent shell taskbar hid the pill.");
            } finally { unrelated.Close(); }

            // Refuse only z-order changes on the fixture's own HWND. The API
            // can report success while a covering taskbar remains in front.
            var source=HwndSource.FromHwnd(overlay);
            int denied=0;
            HwndSourceHook block=delegate(IntPtr hwnd,int message,IntPtr wp,IntPtr lp,ref bool handled) {
                if(message==0x0046 && lp!=IntPtr.Zero) { // WM_WINDOWPOSCHANGING
                    int flagsOffset=IntPtr.Size*2+16;
                    int flags=Marshal.ReadInt32(lp,flagsOffset);
                    if((flags&4)==0) { Marshal.WriteInt32(lp,flagsOffset,flags|4); ++denied; } // SWP_NOZORDER
                }
                return IntPtr.Zero;
            };
            source.AddHook(block);
            try {
                Raise(shell);
                Check(!owns(child,shell) && Above(shell,overlay),"An unsuccessful raise suppressed the native pet.");
                int attempts=denied;
                Check(attempts>0 && !owns(child,shell) && denied==attempts,"A blocked layer retried immediately.");
            } finally { source.RemoveHook(block); }
            await Task.Delay(300);
            Check(owns(child,shell) && Above(overlay,shell),"A temporarily blocked layer never recovered.");
            Check(!owns(IntPtr.Zero,IntPtr.Zero),"No host should mean no glyph handoff.");
            dismiss.Invoke(pill,new object[]{true});
            Raise(shell);
            Check(!owns(child,shell) && Above(shell,overlay),"A closing pill took over the host.");
            var deadline=System.Diagnostics.Stopwatch.StartNew();
            while (pill.IsVisible && deadline.ElapsedMilliseconds<2000) await Task.Delay(20);
            Check(!pill.IsVisible && !owns(child,shell),"Hidden pill retained the pet.");
            draw(false);
            Check(owns(child,shell) && Above(overlay,shell),"Reduced-motion reopen lost the pet.");
            var before=pill.PointToScreen(new Point());
            Check(SetWindowPos(overlay,IntPtr.Zero,(int)before.X+70,(int)before.Y+10,0,0,0x0015),"Could not simulate position drift.");
            draw(false);
            Check(owns(child,shell) && (before-pill.PointToScreen(new Point())).Length<=2,"A moved overlay failed to return to the ring.");
            ShowWindow(overlay,0);
            draw(false);
            Check(owns(child,shell) && IsWindowVisible(overlay),"A hidden HWND failed to recover.");
            Console.WriteLine("Taskbar order, embedded child, focus, denied raise, native fallback and reopen passed.");
        } finally {
            pill.Close();
            DestroyWindow(child); bar.Close();
        }
    }

    [STAThread] static int Main(string[] args)
    {
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        int exit=1;
        app.Startup+=async delegate {
            try { await Test(Assembly.LoadFrom(Path.GetFullPath(args[0])));exit=0; }
            catch(Exception e) { Console.Error.WriteLine(e); }
            finally { app.Shutdown(); }
        };
        app.Run();return exit;
    }
}
