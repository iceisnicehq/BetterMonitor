// Render the shipped shader on deterministic pixels. No screen reads or windows.
using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

internal static class GlassLensTest
{
    const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    const int Width=240, Height=120;
    static FrameworkElement frost;
    static Grid root;
    static int scale=1;
    static byte[] pixels;

    static void Check(bool ok,string detail) { if (!ok) throw new Exception(detail); }
    static void Call(string method,params object[] args) { frost.GetType().GetMethod(method,Members).Invoke(frost,args); }
    static void Origin(Dock edge) { frost.GetType().GetProperty("Origin",Members).SetValue(frost,edge,null); }
    static void Configure(int transmission,int blur,bool enabled=true) { Call("Configure",enabled,transmission,blur,22d); }

    static BitmapSource Sample(Func<int,int,Color> color)
    {
        var bytes=new byte[Width*Height*4]; int i=0;
        for (int y=0;y<Height;++y)
            for (int x=0;x<Width;++x) {
                var shade=color(x,y);
                bytes[i++]=shade.B; bytes[i++]=shade.G; bytes[i++]=shade.R; bytes[i++]=255;
            }
        var image=BitmapSource.Create(Width,Height,96,96,PixelFormats.Pbgra32,null,bytes,Width*4);
        image.Freeze(); return image;
    }

    static void Draw()
    {
        root.Measure(new Size(Width,Height));
        root.Arrange(new Rect(0,0,Width,Height));
        root.UpdateLayout();
        var bitmap=new RenderTargetBitmap(Width*scale,Height*scale,96*scale,96*scale,PixelFormats.Pbgra32);
        bitmap.Render(root);
        pixels=new byte[Width*Height*4*scale*scale];
        bitmap.CopyPixels(pixels,Width*scale*4,0);
    }

    static int Red(int x,int y) { return pixels[4*(y*scale*Width*scale+x*scale)+2]; }
    static int Green(int x,int y) { return pixels[4*(y*scale*Width*scale+x*scale)+1]; }

    static void Shade()
    {
        Configure(45,0);
        Call("SetSnapshot",Sample((x,y)=>Colors.White));
        foreach (var direction in new[]{Dock.Bottom,Dock.Top,Dock.Left,Dock.Right}) {
            Origin(direction); Draw();
            int previous=-1;
            for (int step=1;step<=5;step++) {
                int x=Width/2,y=Height/2;
                if (direction==Dock.Left || direction==Dock.Right) x=(direction==Dock.Left ? step : 6-step)*Width/6;
                else y=(direction==Dock.Top ? step : 6-step)*Height/6;
                int value=Red(x,y);
                double expected=255*.45*Math.Pow(step/6d,2.5);
                Check(value>previous && Math.Abs(expected-value)<5,"Incorrect "+direction+" shade at "+step+": "+value);
                previous=value;
            }
        }
        Origin(Dock.Left);
        var inset=frost.GetType().GetProperty("LeftInset",Members);
        inset.SetValue(frost,146d,null);
        Configure(45,0); Draw();
        Check(Red(148,60)<3 && Red(222,60)>50,"The taskbar fade must start after the live readings.");
        inset.SetValue(frost,0d,null);
        Origin(Dock.Bottom); Call("SetOpenness",0d); Draw();
        Check(Red(120,12)<3,"The opening must start in black.");
        Call("SetOpenness",.5); Draw(); int half=Red(120,22);
        Call("SetOpenness",1d); Draw();
        Check(half>15 && Math.Abs(2*half-Red(120,22))<5,"Transmission must follow the opening.");
        Configure(15,0); Draw();
        Check(Red(120,22)<half,"The transparency control has no effect.");
    }

    static void Refraction()
    {
        // A red line 6–9 DIPs in from the top must stretch all the way to
        // the rim. A lime square inside the corner must move on both axes.
        Configure(55,0);
        Call("SetSnapshot",Sample((x,y)=> x<23 ?
            (x>=10 && y>=10 && x<16 && y<16 ? Colors.Lime : Colors.Black) :
            (y>=6 && y<10 ? Colors.Red : Colors.Black)));
        foreach(int dpi in new[]{1,2}) {
            scale=dpi; Draw();
            int redRows=0;
            for (int y=0;y<16;++y)
                if (Red(120,y)-Green(120,y)>45) ++redRows;
            Check(Red(120,2)>90 && redRows>=6 && Red(120,17)<4,
                "The background line was not stretched at "+scale+"x. Rows: "+redRows);
            Check(Green(8,8)-Red(8,8)>50 && Green(0,0)==0,"The lens must follow the rounded corner.");
        }
        scale=1;
        Call("SetSnapshot",Sample((x,y)=>x%8<4 ? Colors.White : Colors.Black));
        Draw(); int clear=Red(121,23)-Red(125,23);
        Configure(55,18); Draw();
        Check(clear>50 && Math.Abs(Red(121,23)-Red(125,23))<clear/4,"The interior lost the blur setting.");
    }

    static void MovingEdge()
    {
        // Dot's waiting and reply pills share a larger HWND. Their true glass
        // edge must track the animation clock, independent of the window size.
        var start=new Rect(80,60,80,48); var end=new Rect(10,12,220,96);
        var contour=new RectangleGeometry(start,22,22);
        root.Clip=contour; Call("Track",contour);
        Configure(55,0);
        Call("SetSnapshot",Sample((x,y)=>y>=42 && y<=45 ? Colors.Red : Colors.Black));
        var clock=new RectAnimation(start,end,TimeSpan.FromSeconds(1)).CreateClock();
        contour.ApplyAnimationClock(RectangleGeometry.RectProperty,clock);
        clock.Controller.Begin(); clock.Controller.Pause();
        clock.Controller.SeekAlignedToLastTick(TimeSpan.FromMilliseconds(500),TimeSeekOrigin.BeginTime);
        Draw();
        Check(Math.Abs(contour.Rect.Top-36)<.1 && Red(120,38)-Green(120,38)>75,
            "The moving lip is offset from the visible shape.");
        Call("ClearSnapshot"); Draw();
        var grid=(Grid)frost;
        foreach (UIElement layer in grid.Children) {
            var border=layer as Border;
            Check(layer.Effect==null && (border==null || border.Background==null),"Dismissal retained the desktop image or effect.");
        }
        Configure(55,24,false); Call("SetSnapshot",Sample((x,y)=>Colors.Red)); Draw();
        Check(Red(120,40)<20 && Green(120,40)<20,"Disabling glass left desktop detail visible.");
        Configure(0,15); Call("SetSnapshot",Sample((x,y)=>Colors.Lime)); Draw();
        Check(Green(120,40)<20,"Zero transparency must remain opaque.");
    }

    static void QuickReopen(Assembly app)
    {
        var pill=(Window)Activator.CreateInstance(app.GetType("BetterMonitor.ResetPill",true),true);
        try {
            pill.Width=126; pill.Height=48;
            frost=(FrameworkElement)pill.GetType().GetField("_frost",Members).GetValue(pill);
            Configure(35,12); Call("SetSnapshot",Sample((x,y)=>Colors.White));
            var motion=pill.GetType().GetMethod("Motion",Members);
            pill.GetType().GetField("_origin",Members).SetValue(pill,new Rect(50,22,26,26));
            motion.Invoke(pill,new object[]{true,false});
            motion.Invoke(pill,new object[]{false,true});
            motion.Invoke(pill,new object[]{true,false});
            var lens=(Animatable)frost.GetType().GetField("_lens",Members).GetValue(frost);
            Check(!lens.HasAnimatedProperties && (double)lens.GetType().GetProperty("Openness",Members).GetValue(lens,null)==1,
                "Reopening without motion left the closing shader animation active.");
        } finally { pill.Close(); }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static WeakReference DiscardedEffect(Assembly app)
    {
        return new WeakReference(Activator.CreateInstance(app.GetType("BetterMonitor.GlassLens",true)));
    }

    [STAThread] static int Main(string[] args)
    {
        try {
            var app=Assembly.LoadFrom(Path.GetFullPath(args[0]));
            frost=(FrameworkElement)Activator.CreateInstance(app.GetType("BetterMonitor.FrostBackdrop",true));
            root=new Grid(); root.Children.Add(frost);
            Shade(); Refraction(); MovingEdge(); QuickReopen(app);
            var unused=DiscardedEffect(app);
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            Check(!unused.IsAlive,"A shared shader retained a dismissed effect.");
            Console.WriteLine("Glass fade, refraction at 1x and 2x, animated contour, blur, opt-out, cleanup and quick reopen passed.");
            return 0;
        } catch(Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
