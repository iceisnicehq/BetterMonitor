// An isolated host for the shipped companion. Never reset a driver, load
// user plugins, access a chat profile or send input to the real taskbar.
using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal static class SensorRecoveryHost
{
    const string Name="TrafficMonitor_r7XZaS4p";
    const string First="Error getting hardware monitoring data!";
    const string Second="Index was outside the bounds of the array.";
    private static readonly string Root=AppDomain.CurrentDomain.BaseDirectory;
    private static readonly string Log=Path.Combine(Root,"fixture.log");
    private static readonly WindowProc Procedure=WindowMessage;
    private static bool closed;
    private static IntPtr owner;
    private static int dismissed;
    private delegate IntPtr WindowProc(IntPtr w,uint m,IntPtr wp,IntPtr lp);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct WindowClass {
        public uint style; public WindowProc proc; public int extra,windowExtra;
        public IntPtr instance,icon,cursor,background; public string menu,name;
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern ushort RegisterClass(ref WindowClass cls);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr DefWindowProc(IntPtr w,uint msg,IntPtr wp,IntPtr lp);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr CreateWindowEx(int ex,string cls,string text,int style,int x,int y,int w,int h,IntPtr parent,IntPtr menu,IntPtr module,IntPtr data);
    [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr w);
    [DllImport("user32.dll")] static extern bool EnableWindow(IntPtr w,bool enable);

    private static IntPtr WindowMessage(IntPtr w,uint msg,IntPtr wp,IntPtr lp)
    {
        if (msg==16) {closed=true;DestroyWindow(w);return IntPtr.Zero;}
        return DefWindowProc(w,msg,wp,lp);
    }

    private sealed class Dialog : NativeWindow,IDisposable
    {
        private readonly bool modal;
        public bool Dismissed;
        public Dialog(string message, string button, bool disable)
        {
            modal=disable;
            if (modal) EnableWindow(owner,false);
            var w=CreateWindowEx(0x08000080,"#32770","TrafficMonitor",unchecked((int)0x90000000),
                -20000,-20000,320,90,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
            Require(w!=IntPtr.Zero,"Fixture dialog creation failed");
            AssignHandle(w);
            var label=CreateWindowEx(0,"Static",message,0x50000000,1,1,290,24,w,(IntPtr)65535,IntPtr.Zero,IntPtr.Zero);
            var ok=CreateWindowEx(0,"Button",button,0x50000000,1,30,70,25,w,(IntPtr)2,IntPtr.Zero,IntPtr.Zero);
            Require(label!=IntPtr.Zero && ok!=IntPtr.Zero,"Child control creation failed");
        }
        protected override void WndProc(ref Message message)
        {
            if(message.Msg==16) { Dismissed=true; ++dismissed; Dispose(); return; }
            base.WndProc(ref message);
        }
        public void Dispose()
        {
            if (Handle==IntPtr.Zero) return;
            IntPtr h=Handle;ReleaseHandle();DestroyWindow(h);
            if (modal) EnableWindow(owner,true);
        }
    }

    private static void Require(bool ok,string detail) {if(!ok) throw new Exception(detail);}
    private static bool Wait(Func<bool> done,int ms)
    {
        var clock=Stopwatch.StartNew();
        do {
            Application.DoEvents();
            if(done())return true;
            Thread.Sleep(10);
        } while(clock.ElapsedMilliseconds<ms);
        return done();
    }
    private static void Exercise(string mode)
    {
        bool orphan=mode=="orphan";
        if (!orphan) {
            var wc=new WindowClass {proc=Procedure,instance=GetModuleHandle(null),name=Name};
            Require(RegisterClass(ref wc)!=0,"Fixture class failed");
            owner=CreateWindowEx(0x08000080,Name,"TrafficMonitor",0,-18000,-18000,40,40,IntPtr.Zero,IntPtr.Zero,wc.instance,IntPtr.Zero);
            Require(owner!=IntPtr.Zero,"Missing main window");
        }
        int id=Process.GetCurrentProcess().Id;
        string token=@"Local\BetterMonitorTM-"+id+"-"+Guid.NewGuid().ToString("N");
        using (var map=MemoryMappedFile.CreateNew(token,128))
        using (var view=map.CreateViewAccessor()) {
            view.Write(0,0x424D3033);view.Write(4,id);view.Write(28,128);
            view.Write(104,-777);
            var start=new ProcessStartInfo(Path.Combine(Root,@"plugins\BetterMonitor\BetterMonitor.exe"),
                "--trafficmonitor "+token+" "+id) {UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Root};
            start.EnvironmentVariables["BETTERMONITOR_SETTINGS_DIR"]=Root;
            File.WriteAllText(Path.Combine(Root,"settings.json"),
                "{\"RecoverSensorErrors\":"+(mode=="disabled"?"false":"true")+
                ",\"ShowResetNews\":false,\"DotShortcut\":false,\"DotAlwaysReady\":false,\"DotWarmOnHover\":false,\"Providers\":[]}");
            using (var helper=Process.Start(start)) {
                Require(Wait(()=>view.ReadInt32(104)!=-777,7000),"Companion did not start");
                if (mode=="guard") {
                    using (var dialog=new Dialog(Second,"OK",false))
                        Require(Wait(()=>dialog.Dismissed,3500),"Startup sensor error stayed visible under the restart guard");
                    Require(!Wait(()=>closed,5300),"A second full restart bypassed the loop guard");
                } else if (mode=="disabled") {
                    using (var dialog=new Dialog(Second,"OK",false))
                        Require(!Wait(()=>closed||dialog.Dismissed,1500),"Opt-out failed");
                } else if (orphan) {
                    using (var dialog=new Dialog(First,"OK",false))
                        Require(Wait(()=>dialog.Dismissed,3500),"An orphan dialog was left behind");
                    Require(!closed,"User exit resulted in a restart");
                } else {
                    using (var foreign=new Dialog("A different error","OK",false))
                        Require(!Wait(()=>closed||foreign.Dismissed,1000),"Dismissed unrelated text");
                    using (var wrongButton=new Dialog(First,"Retry",false))
                        Require(!Wait(()=>closed||wrongButton.Dismissed,1000),"Dismissed unrelated controls");
                    using (var dialog=new Dialog(First,"OK",true))
                        Require(Wait(()=>dialog.Dismissed,3500) && !closed,"First retry failed");
                    using (var again=new Dialog(Second,"OK",true))
                        Require(Wait(()=>closed,9500),"Repeated errors did not close the host");
                    Require(dismissed==2,"Both exact errors should be dismissed");
                }
                Require(!helper.HasExited || closed,"Companion exited unexpectedly");
                File.AppendAllText(Log,"ok "+mode+Environment.NewLine);
                view.Write(8,1);
                if (!closed) Require(helper.WaitForExit(6000),"Companion did not exit");
            }
        }
        if(owner!=IntPtr.Zero && !closed)DestroyWindow(owner);
    }
    [STAThread] static int Main(string[] args)
    {
        try {
            string mode=args.Length==0?"guard":args[0];
            if (mode=="guard") {
                Require(Environment.GetEnvironmentVariable("BETTERMONITOR_SENSOR_RESTART")=="1","Restart marker missing");
                Require(!File.Exists(Path.Combine(Root,"once")),"Duplicate automatic restart");
                File.WriteAllText(Path.Combine(Root,"once"),"one");
            }
            Exercise(mode);
            return 0;
        } catch(Exception ex) {
            File.AppendAllText(Log,"FAIL "+ex+Environment.NewLine);
            return 1;
        }
    }
}
