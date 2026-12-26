// Window-free WPF checks for the two taskbar surfaces and hardware IPC.
using System;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RectI=System.Drawing.Rectangle;
using SizeD=System.Windows.Size;

internal static class MonitorViews
{
    private static readonly BindingFlags All=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    private static void Assert(bool value,string message) { if (!value) throw new Exception(message); }
    private static object Call(Type t,object instance,string name,params object[] args) { return t.GetMethod(name,All).Invoke(instance,args); }
    private static FrameworkElement Element(Assembly a,string name) { return (FrameworkElement)Activator.CreateInstance(a.GetType("BetterMonitor."+name,true),true); }

    private static SizeD Layout(FrameworkElement el)
    {
        el.Measure(new SizeD(double.PositiveInfinity,double.PositiveInfinity));
        var size=el.DesiredSize;
        el.Arrange(new Rect(0,0,size.Width,size.Height)); el.UpdateLayout();
        return size;
    }

    private static void Render(FrameworkElement element,string folder,string name)
    {
        if (folder==null) return;
        var target=new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth),(int)Math.Ceiling(element.ActualHeight),96,96,PixelFormats.Pbgra32);
        target.Render(element);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(target));
        using(var file=File.Create(Path.Combine(folder,name+".png"))) encoder.Save(file);
    }

    private static object Read(object target,string key)
    {
        return target.GetType().GetField(key,All).GetValue(target);
    }

    private static void CheckInteraction(Assembly app,object prefs)
    {
        var artType=app.GetType("BetterMonitor.DotAppearance",true);
        string frame=Convert.ToBase64String(new byte[96*104*4]);
        var face=Call(artType,null,"FromJson","{\"name\":\"Test\",\"frames\":[\""+frame+"\"]}");
        var type=app.GetType("BetterMonitor.DotPanel",true);
        using (var dot=(IDisposable)Activator.CreateInstance(type,All,null,new object[]{face},null)) {
            var pet=(System.Windows.Controls.Image)Read(dot,"_pet");
            var remote=pet.Source;
            var bytes=new byte[64*64*4]; bytes[3]=255;
            Call(type,dot,"SetLocalPixels",bytes);
            Assert(ReferenceEquals(pet.Source,remote) && Read(dot,"_localIcon")!=null,"Local GIF overwrote the Dot avatar.");
            Call(type,dot,"Configure",false,26,44,false);
            var active=pet.Source;
            Call(type,dot,"SetLocalPixels",bytes);
            Assert(!ReferenceEquals(active,remote) && ReferenceEquals(active,pet.Source),"Local animation should reuse its buffer.");
            type.GetProperty("Open",All).SetValue(dot,true,null);
            type.GetProperty("Bounds",All).SetValue(dot,new RectI(100,300,414,236),null);
            type.GetProperty("StatisticsArea",All).SetValue(dot,new RectI(120,50,365,243),null);
            type.GetProperty("ActiveArea",All).SetValue(dot,new RectI(100,550,70,30),null);
            Call(type,dot,"ToggleUsage");
            Call(type,dot,"PointerPressed",new System.Drawing.Point(150,90));
            Assert((bool)type.GetProperty("ShowUsage",All).GetValue(dot,null),"Statistics must remain interactive.");
            Call(type,dot,"PointerPressed",new System.Drawing.Point(140,365));
            Assert(!(bool)type.GetProperty("ShowUsage",All).GetValue(dot,null),"A press in Dot must close statistics.");
            Call(type,dot,"PointerPressed",new System.Drawing.Point(120,560));
            Assert((bool)type.GetProperty("Open",All).GetValue(dot,null),"Native trigger click was handled twice.");
            Call(type,dot,"PointerPressed",new System.Drawing.Point(20,40));
            Assert(!(bool)type.GetProperty("Open",All).GetValue(dot,null),"Click-away must dismiss the panel.");
            Assert(Read(dot,"_web")==null,"Local interactions must not create a browser.");
        }
        var options=app.GetType("BetterMonitor.PluginOptions",true);
        var win=(Window)Activator.CreateInstance(options,new object[]{prefs,null});
        try {
            Assert(win.Icon!=null,"The settings window needs the application mark.");
            var sections=(System.Collections.IList)Read(win,"_sections");
            Assert(sections.Count>=7,"Missing settings page.");
            var query=(System.Windows.Controls.TextBox)Read(win,"_search");
            query.Text="dot blur";
            Assert(Read(win,"_firstResult")!=null,"Search missed the Dot blur control.");
            query.Text="";
            Call(options,win,"Navigate",sections[2],true);
            Assert(ReferenceEquals(sections[2],Read(win,"_current")),"Dot settings navigation failed.");
            Call(options,win,"Back");
            Assert(ReferenceEquals(sections[0],Read(win,"_current")),"Back should return to taskbar settings.");
            var toggle=(System.Windows.Controls.CheckBox)Read(win,"_dotWarm");
            toggle.ApplyTemplate();
            Assert(toggle.Template.FindName("SwitchThumb",toggle)!=null,"Settings switch template failed to load.");
        } finally { win.Close(); }
        Console.WriteLine("Dot avatar separation, click-away, statistics dismissal, settings search and page navigation passed.");
    }

    [STAThread] public static void Main(string[] args)
    {
        System.Threading.Thread.CurrentThread.CurrentCulture=CultureInfo.GetCultureInfo("en-US");
        var app=Assembly.LoadFrom(args[0]);
        string folder=args.Length>1 ? args[1] : null;
        var sampleType=app.GetType("BetterMonitor.HardwareSample",true);
        object sample;
        int offset=16536;
        using(var map=MemoryMappedFile.CreateNew(null,16664))
        using(var view=map.CreateViewAccessor())
        using(var old=map.CreateViewAccessor(0,16536)) {
            Assert(!(bool)Call(sampleType,null,"Fresh",old,(uint)20),"Legacy plugin must keep native tooltips.");
            Assert(Call(sampleType,null,"Read",old,0)==null,"Legacy frame was read.");
            Assert(!(bool)Call(sampleType,null,"Fresh",view,(uint)20),"Empty mapping read as live.");
            view.Write(offset,1);
            view.Write(offset+4,unchecked((uint)-50));
            var values=new double[]{182734,3912380,26,57,71,55.8,62.2,38.3,36,8,4.73,3442353818,14152378169};
            view.WriteArray(offset+8,values,0,13);
            view.Write(offset+112,33694154752UL);view.Write(offset+120,14316392038UL);
            Assert(Call(sampleType,null,"Read",view,0)==null,"Partial write escaped.");
            view.Write(offset,2);
            Assert((bool)Call(sampleType,null,"Fresh",view,(uint)50),"Tick rollover lost fresh sensor values.");
            Assert(!(bool)Call(sampleType,null,"Fresh",view,(uint)20000),"Old readings should fall back to TrafficMonitor.");
            sample=Call(sampleType,null,"Read",view,0);
            Assert(sample!=null && Call(sampleType,null,"Read",view,2)==null,"Missing or duplicate sensor sample.");
            Assert((string)Call(sampleType,sample,"Memory")=="18.05 / 31.38 GB","Incorrect memory units.");
            Assert((string)Call(sampleType,null,"Bytes",1048576d)=="1 MB","Incorrect byte units.");
            Assert((string)Call(sampleType,null,"Degrees",55.89)=="55 °C" && (string)Call(sampleType,null,"Degrees",-1d)=="","Sensor fallback.");
            for (int i=0;i<values.Length;i++)
                Assert((double)sampleType.GetProperty("Item",All).GetValue(sample,new object[]{i})==values[i],"Host field order mismatch.");
        }
        var prefs=Activator.CreateInstance(app.GetType("BetterMonitor.Preferences",true));
        CheckInteraction(app,prefs);
        var hardware=Element(app,"HardwareCard");
        Call(hardware.GetType(),hardware,"Refresh",sample,prefs,false);
        var measure=Layout(hardware);
        Assert(measure.Width==356 && measure.Height>280 && measure.Height<365,"Hardware card size: "+measure);
        Render(hardware,folder,"hardware-popup");
        foreach(string name in new[]{"HardwareBars","HardwareTemperatures","HardwareTraffic"})
            prefs.GetType().GetProperty(name).SetValue(prefs,false,null);
        Call(hardware.GetType(),hardware,"Refresh",sample,prefs,false);
        var reduced=Layout(hardware);
        Assert(reduced.Height<measure.Height-100,"Hidden rows kept blank space. "+measure+" -> "+reduced);
        var strip=Element(app,"UsageStrip");
        // The taskbar uses English month abbreviations, with the local clock.
        var before=System.Threading.Thread.CurrentThread.CurrentCulture;
        System.Threading.Thread.CurrentThread.CurrentCulture=CultureInfo.GetCultureInfo("ru-RU");
        var due=new DateTimeOffset(new DateTime(2027,1,2,10,32,0,DateTimeKind.Local));
        Call(strip.GetType(),strip,"Refresh",74,due.ToUnixTimeSeconds(),1,10080,false,15);
        var size=Layout(strip);
        Assert(size.Width==246 && size.Height==36,"Unexpected compact strip size.");
        var date=(System.Windows.Controls.TextBlock)Read(strip,"_date");
        Assert(date.Text=="Jan 2, 10:32","Reset month or local time changed: "+date.Text);
        Assert(((System.Windows.Controls.TextBlock)Read(strip,"_active")).Text=="1 agent","Singular count.");
        Assert(((System.Windows.Controls.TextBlock)Read(strip,"_allowance")).Text=="Weekly\nlimit","Two-line window label.");
        long span=6*86400L+12*3600+12*60;
        Assert((string)Call(strip.GetType(),null,"Clock",100L+span,100L)=="06:12:12","Day/hour/minute order.");
        Assert((string)Call(strip.GetType(),null,"Clock",160L,100L)=="00:00:01" &&
               (string)Call(strip.GetType(),null,"Clock",90L,100L)=="00:00:00","Minute boundary or expired countdown.");
        foreach (int percent in new[]{100,74,50,15,1,0,-1}) {
            Call(strip.GetType(),strip,"Refresh",percent,due.ToUnixTimeSeconds(),12,10080,false,15);
            var border=(System.Windows.Controls.Border)Read(strip,"_outline");
            var gauge=(System.Windows.Shapes.Path)Read(strip,"_gauge");
            var level=((RectangleGeometry)border.Clip).Rect;
            Assert(Math.Abs(level.Width-size.Width*Math.Max(0,percent)/100d)<.001 && level.Left==0,"Border should drain horizontally.");
            Assert(Object.ReferenceEquals(border.BorderBrush,gauge.Stroke),"Gauge and outline colors diverged.");
            Assert((gauge.Data!=null)==(percent>0),"Empty allowance still renders a colored arc.");
        }
        Call(strip.GetType(),strip,"CoverReadings",42d);
        Assert(strip is System.Windows.Controls.Grid && ((System.Windows.Controls.Grid)strip).Background!=null,
            "The old readout must be covered under transparent glass.");
        System.Threading.Thread.CurrentThread.CurrentCulture=before;
        Call(strip.GetType(),strip,"Refresh",74,DateTimeOffset.UtcNow.AddDays(3).AddHours(1).ToUnixTimeSeconds(),1,10080,false,15);
        Layout(strip); Render(strip,folder,"usage-strip");
        var hover=app.GetType("BetterMonitor.HoverWindow",true);
        var host=app.GetType("BetterMonitor.PluginHost",true);
        foreach(double scale in new[]{1d,1.25,1.5,2d}) {
            var screen=new RectI(-2000,-100,2000,1100);
            var work=new RectI(-2000,-100,2000,1050);
            int row=(int)Math.Round(32*scale);
            var item=new RectI(-1700,1000-row-3,(int)Math.Round(77*scale),row);
            int stripLeft=item.Left+(int)Math.Round(38*scale);
            var rect=(RectI)Call(hover,null,"StripBounds",item,stripLeft,screen,work,scale);
            Assert(screen.Contains(rect) && rect.Left==stripLeft && rect.Right>=item.Right &&
                   rect.Top<=item.Top && rect.Bottom>=item.Bottom,"Strip should cover the numbers, leaving the pet visible.");
            var legacy=(RectI)Call(hover,null,"StripBounds",item,Int32.MinValue,screen,work,scale);
            Assert(legacy.Left>=item.Right,"Without ring geometry the pet must remain visible.");
            var edge=(RectI)Call(hover,null,"StripBounds",new RectI(-80,955,68,35),-47,screen,work,scale);
            Assert(screen.Contains(edge) && edge.Bottom<=955,"Tray fallback must stay on-screen.");
            var dot=new RectI(-1620,387,414,540);
            var stats=(RectI)Call(host,null,"StatisticsBounds",dot,work,368,420,7);
            Assert(work.Contains(stats) && stats.Bottom+7==dot.Top && stats.Left+184==dot.Left+207,"Statistics should be centered over Dot.");
        }
        Console.WriteLine("Hardware IPC, live meters, hidden rows, taskbar strip and statistics geometry passed.");
    }
}
