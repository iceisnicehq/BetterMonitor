// WindowChrome can disable native hit testing without hiding DWM's buttons.
// A WPF-only RenderTargetBitmap cannot detect that second, native layer.
using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;

internal static class SettingsCaption
{
    private const int Style = -16, Caption = 0x00C00000, Resize = 0x00040000;
    private const int SystemMenu = 0x00080000, MinMaxBoxes = 0x00030000;
    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll", EntryPoint="GetWindowLongW")]
    private static extern int GetWindowStyle(IntPtr hwnd,int index);
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd,int attribute,out Bounds result,int size);

    private static void Require(bool ok, string error)
    {
        if (!ok) throw new InvalidOperationException(error);
    }

    private static Button Find(DependencyObject root,string name)
    {
        var button = root as Button;
        if (button != null && AutomationProperties.GetName(button) == name) return button;
        for (int i=0; i<VisualTreeHelper.GetChildrenCount(root); i++) {
            var match=Find(VisualTreeHelper.GetChild(root,i),name);
            if (match!=null) return match;
        }
        return null;
    }

    private static void Check(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        int style=GetWindowStyle(hwnd,Style);
        Bounds box;
        int result=DwmGetWindowAttribute(hwnd,5,out box,Marshal.SizeOf(typeof(Bounds)));
        Require(result != 0 || box.Right <= box.Left || box.Bottom <= box.Top,
            "DWM still paints a second caption group ("+(box.Right-box.Left)+" x "+(box.Bottom-box.Top)+").");
        Require((style & Caption)==0, "A native caption style remains active.");
        Require((style & (Resize|SystemMenu|MinMaxBoxes))==(Resize|SystemMenu|MinMaxBoxes),
            "Resize, system menu or minimize/maximize support was removed.");
        var chrome=WindowChrome.GetWindowChrome(window);
        Require(chrome!=null && chrome.CaptionHeight>0 && !chrome.UseAeroCaptionButtons &&
                chrome.ResizeBorderThickness.Left>0, "Custom title bar lost drag or resize support.");
        double last=-1;
        string middle=window.WindowState==WindowState.Maximized ? "Restore" : "Maximize";
        foreach (var name in new[]{"Minimize",middle,"Close"}) {
            var button=Find(window,name);
            Require(button!=null && button.IsVisible && button.IsEnabled && WindowChrome.GetIsHitTestVisibleInChrome(button),
                "Missing or inaccessible caption button: "+name);
            var position=button.TranslatePoint(new Point(),window);
            Require(position.X>=last-0.5 && position.X+button.ActualWidth<=window.ActualWidth+0.5,
                "Overlapping or clipped caption button: "+name);
            last=position.X+button.ActualWidth;
        }
        var search=Find(window,"Search");
        Require(search!=null && WindowChrome.GetIsHitTestVisibleInChrome(search),"Search is no longer clickable.");
    }

    private static async Task Test(Assembly app)
    {
        var prefs=Activator.CreateInstance(app.GetType("BetterMonitor.Preferences",true));
        var window=(Window)Activator.CreateInstance(app.GetType("BetterMonitor.PluginOptions",true),new object[]{prefs,null});
        window.WindowStartupLocation=WindowStartupLocation.Manual;
        window.ShowActivated=false;window.ShowInTaskbar=false;
        window.Left=-20000;window.Top=-20000;window.Opacity=0;
        bool closed=false;
        window.Closed+=delegate { closed=true; };
        try {
            window.Show();
            foreach(double width in new[]{1016.0,810.0,630.0}) {
                window.Width=width;window.UpdateLayout();await Task.Delay(150);
                Check(window);
            }
            Find(window,"Maximize").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(350);
            Require(window.WindowState==WindowState.Maximized,"Caption maximize failed.");
            window.UpdateLayout();
            Check(window);
            var work=System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(window).Handle).WorkingArea;
            var content=(FrameworkElement)window.Content;
            var first=content.PointToScreen(new Point());
            var last=content.PointToScreen(new Point(content.ActualWidth,content.ActualHeight));
            Require(first.X>=work.Left-1 && first.Y>=work.Top-1 && last.X<=work.Right+1 && last.Y<=work.Bottom+1,
                "Maximized settings overlap the taskbar.");
            Find(window,"Restore").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(250);
            Require(window.WindowState==WindowState.Normal,"Caption restore failed.");
            Check(window);
            Find(window,"Minimize").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(250);
            Require(window.WindowState==WindowState.Minimized,"Caption minimize failed.");
            window.WindowState=WindowState.Normal;
            await Task.Delay(250);
            Find(window,"Close").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(closed,"Custom Close did not close settings.");
        } finally { if (!closed) window.Close(); }
    }

    [STAThread] public static int Main(string[] args)
    {
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        int exit=1;
        app.Startup+=async delegate {
            try {
                await Test(Assembly.LoadFrom(Path.GetFullPath(args[0])));
                Console.WriteLine("Single caption layer, button bounds, resize, maximize to work area, restore, minimize and close passed.");
                exit=0;
            } catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
            finally { app.Shutdown(); }
        };
        app.Run();
        return exit;
    }
}
