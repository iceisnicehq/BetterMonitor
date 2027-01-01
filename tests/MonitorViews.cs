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

    private static void CheckTaskbarItems(Assembly app)
    {
        Type t=app.GetType("BetterMonitor.TaskbarTargets",true);
        object targets=Activator.CreateInstance(t,true);
        const int start=16932;
        using (var map=MemoryMappedFile.CreateNew(null,17032))
        using (var view=map.CreateViewAccessor(0,17032))
        using (var old=map.CreateViewAccessor(0,start)) {
            for (int kind=0;kind<3;kind++) {
                int row=start+32*kind,x=kind*112;
                view.Write(row,x); view.Write(row+4,3); view.Write(row+8,x+104); view.Write(row+12,43);
                view.Write(row+16,unchecked((int)0xfffffff0));
                view.Write(row+20,kind==1 ? 0 : x+20);
                view.Write(row+24,kind==1 ? 0 : (20<<16) | 34 | (kind==0 ? 0x8000 : 0));
                view.Write(row+28,2);
            }
            Func<object,int> left = target => ((System.Drawing.Rectangle)Read(target,"Bounds")).Left;
            for (int item=0;item<3;item++) {
                view.Write(start+96,item);
                Assert((bool)Call(t,targets,"Refresh",view,32u),"Rows expired across tick rollover.");
                object hit=Call(t,targets,"Hit",item*112+40,30);
                Assert(left(hit)==item*112 && (int)Read(hit,"CenterX")== (item==1 ? 0 : item*112+20), "Wrong item ring or hit target.");
                Assert(left(Call(t,targets,"Anchor",true))==item*112,"Click used another item.");
                Assert(left(Call(t,targets,"Anchor",false))==224,"Shortcut missed the combined status item.");
            }
            view.Write(start+2*32+28,3); // Odd sequence is still being published.
            Call(t,targets,"Refresh",view,32u);
            Assert(((System.Drawing.Rectangle)Read(Call(t,targets,"Hit",240,30),"Bounds")).IsEmpty,"Torn ring snapshot accepted.");
            Assert(!(bool)Call(t,targets,"Refresh",view,3000u),"Stale item intercepted a hardware hover.");
            view.Write(32,32);view.Write(36,4);view.Write(40,132);view.Write(44,40);view.Write(48,200);view.Write(60,48);
            Assert((bool)Call(t,targets,"Refresh",old,210u) && left(Call(t,targets,"Hit",60,20))==32,"The previous DLL layout stopped working.");
        }
        Console.WriteLine("Three distinct hover and click targets, stale rows, tick rollover and legacy mapping passed.");
    }

    private static void CheckPetLayers(Assembly app,FrameworkElement strip)
    {
        var type=strip.GetType();
        var mode=app.GetType("BetterMonitor.PetLayer",true);
        var pet=new byte[64*64*4];
        for (int i=0;i<pet.Length;i+=4) pet[i+2]=pet[i+3]=255;
        Call(type,strip,"Refresh",100,0L,1,false,false);
        var glow=(System.Windows.Shapes.Path)Read(strip,"_bloom");
        Assert(glow.Clip==null && ReferenceEquals(glow.Data,Read(strip,"_shape")),
               "The pulse must encompass the full pill even with low allowance.");
        foreach (var name in new[]{"Depth","RingInFront","FitInside","PetInFront"}) {
            int room=name=="Depth" ? 3 : 0;
            int height=36+room;
            Call(type,strip,"SetLayout",170d,(double)height,new Rect(4,4+room,28,28),(double)room);
            Call(type,strip,"SetPet",pet,Enum.Parse(mode,name),100,4,false);
            Call(type,strip,"Morph",true,false,0);
            Layout(strip);
            var shot = new RenderTargetBitmap(170,height,96,96,PixelFormats.Pbgra32);
            shot.Render(strip); var rgb=new byte[170*height*4]; shot.CopyPixels(rgb,170*4,0);
            Func<int,int,bool> red=(x,y)=>rgb[(170*y+x)*4+2]>220 && rgb[(170*y+x)*4+1]<30;
            Assert(red(18,18),name+" lost the center of the pet.");
            if (name=="Depth") {
                Assert(red(18,2) && red(18,4),"Ears must cover the upper rim and be visible above it.");
                Assert(!red(1,height-2) && !red(18,height-1) && red(18,height-4),"Shoulders must be inside and behind the lower rim.");
                // In the 32 px taskbar item, the percentage starts on row 3.
                // With a 2 px margin and space for ears this is row 8 here.
                Func<int,int> alpha=y=>rgb[(170*y+54)*4+3];
                Assert(alpha(3)>120 && alpha(4)>40 && alpha(5)==0 && alpha(6)==0 && alpha(7)==0,
                       "Depth rim must leave three clear pixels above the percentage.");
                Assert(alpha(34)==0 && alpha(35)==0 && alpha(36)==0 && alpha(38)>120,
                       "Depth rim must leave room below the activity line.");
            } else if (name=="RingInFront") Assert(!red(1,1) && !red(18,0),"Ring in front must clip the whole portrait.");
            else if (name=="FitInside") Assert(!red(18,6) && !red(4,18),"Fitted portrait must stay clear of both caps.");
            else Assert(red(1,1) && red(18,35),"Pet in front must retain both extremes.");
            Assert(!red(40,18),"The pet obscured the native readings.");
        }
        var image=Read(strip,"_image");
        Call(type,strip,"SetPet",new byte[pet.Length],Enum.Parse(mode,"Depth"),68,4,true);
        Assert(ReferenceEquals(image,Read(strip,"_image")),"A GIF frame must reuse the existing bitmap.");
        Assert(((FrameworkElement)Read(strip,"_call")).Visibility==Visibility.Visible,"A call must remain visible during hover.");
        Call(type,strip,"SetPet",null,Enum.Parse(mode,"Depth"),68,4,false);
        Assert(!(bool)type.GetProperty("HasPet",All).GetValue(strip,null),"Missing portrait must return to the native renderer.");
    }

    // Exercise async boundaries without creating WebView2, sending text or
    // requesting a microphone. The compact controls use the real DotPanel.
    private static void CheckDotLifecycle(Assembly app, object face)
    {
        var type=app.GetType("BetterMonitor.DotPanel",true);
        var errors=new System.Collections.Generic.List<string>();
        using (var dot=(IDisposable)Activator.CreateInstance(type,All,null,new object[]{face},null)) {
            type.GetProperty("Open",All).SetValue(dot,true,null);
            type.GetField("_expanded",All).SetValue(dot,true);
            type.GetField("_inAction",All).SetValue(dot,true);
            type.GetField("_intent",All).SetValue(dot,"dictate");
            Call(type,dot,"Dismiss");
            if (!(bool)type.GetProperty("Open",All).GetValue(dot,null))
                errors.Add("Dictation can be hidden while the browser accepts the action.");
        }
        using (var dot=(IDisposable)Activator.CreateInstance(type,All,null,new object[]{face},null)) {
            type.GetProperty("Open",All).SetValue(dot,true,null);
            type.GetField("_recording",All).SetValue(dot,true);
            type.GetField("_lastRecordingSeen",All).SetValue(dot,100L);
            Call(type,dot,"LostRecordingControls",300L);
            Assert((bool)Read(dot,"_recording"),"A short composer remount ended dictation too early.");
            Call(type,dot,"LostRecordingControls",10200L);
            Assert(!(bool)Read(dot,"_recording") && !(bool)Read(dot,"_loaded"),"Missing controls left Dot locked in dictation.");
            Call(type,dot,"WaitingForReply");
            Call(type,dot,"ReleaseSurface");
            if ((bool)Read(dot,"_waiting")) errors.Add("Releasing a connecting call stranded a pending reply.");
            type.GetProperty("Open",All).SetValue(dot,false,null);
            Call(type,dot,"PresentPage","auth.openai.com");
            if (!(bool)Read(dot,"_expanded")) errors.Add("Hidden sign-in did not prepare the conversation on reopen.");
            Assert(Read(dot,"_web")==null,"The lifecycle fixture must never create WebView2.");
        }
        using (var dot=(IDisposable)Activator.CreateInstance(type,All,null,new object[]{face},null)) {
            Action<string,object> set=(name,value)=>type.GetField(name,All).SetValue(dot,value);
            var entry=(System.Windows.Controls.TextBox)Read(dot,"_entry");
            type.GetProperty("Open",All).SetValue(dot,true,null);
            set("_loaded",true); set("_preloading",true);
            Call(type,dot,"HoldAccessPage");
            Assert(!(bool)Read(dot,"_expanded") && (bool)Read(dot,"_loaded"),
                "A background access check interrupted the compact composer or discarded its page.");
            entry.Text="Untouched draft";
            Call(type,dot,"Request","send");
            Assert((bool)Read(dot,"_showSite") && (bool)Read(dot,"_expanded") && Read(dot,"_intent")==null &&
                entry.Text=="Untouched draft" && !entry.IsReadOnly,"Verification lost a draft or queued a blind send.");
            set("_accessPage",false); set("_ready",true);
            Call(type,dot,"ConversationAvailable");
            Assert(!(bool)Read(dot,"_expanded") && !(bool)Read(dot,"_showSite") && Read(dot,"_intent")==null &&
                entry.Text=="Untouched draft","A completed check must return to the unsent draft.");
            entry.Clear();
            Call(type,dot,"WaitingForReply");
            Call(type,dot,"Reply","Got it.",true,true);
            long brief=(long)Read(dot,"_replyUntil");
            Assert((bool)Read(dot,"_following") && !(bool)Read(dot,"_waiting") && (string)Read(dot,"_reply")=="Got it.",
                "An acknowledgement ended the watch or left the waiting indicator active.");
            set("_replyUntil",0L);
            Call(type,dot,"UpdateBubble");
            Assert(Read(dot,"_reply")==null && (bool)Read(dot,"_following"),"A popup timeout ended follow-up tracking.");
            Call(type,dot,"Reply","Report is ready",false,true);
            Assert((string)Read(dot,"_reply")=="Report is ready" && (long)Read(dot,"_replyUntil")-brief>=14000L,
                "The full result did not replace the brief preview for the normal duration.");
            Call(type,dot,"ReleaseSurface");
            Assert(!(bool)Read(dot,"_following"),"A closed document kept a follow-up watch alive.");
        }
        using (var dot=(IDisposable)Activator.CreateInstance(type,All,null,new object[]{face},null)) {
            Action<string,object> set=(name,value)=>type.GetField(name,All).SetValue(dot,value);
            Func<string,bool> flag=name=>(bool)type.GetProperty(name,All).GetValue(dot,null);
            set("_loaded",true); set("_intent","expand");
            Call(type,dot,"HoldAccessPage");
            set("_hiddenAt",-4000L);
            Call(type,dot,"ApplyRetention",false,true);
            Assert(!flag("CanRetire") && (bool)Read(dot,"_loaded"),
                "A displayed verification page expired at the short sign-in timeout.");
            set("_hiddenAt",-18000L);
            Call(type,dot,"ApplyRetention",false,true);
            Assert(!(bool)Read(dot,"_loaded") && flag("PausePreload"),
                "A closed verification page failed to expire or allowed another background attempt.");
            type.GetProperty("Open",All).SetValue(dot,true,null);
            ((System.Windows.Controls.TextBox)Read(dot,"_entry")).Text="Keep this draft";
            Assert(!flag("CanPrepareDraft"),"Typing retried an unresolved check in the background.");
        }
        Assert(errors.Count==0,String.Join(" ",errors));
    }

    // Exercise the real protocol without starting a browser or touching a
    // profile. The read/write status map stands in for the slower panel.
    private static void CheckHoverChannel(Assembly app)
    {
        Type protocol=app.GetType("BetterMonitor.DotProtocol",true);
        Type type=app.GetType("BetterMonitor.DotChannel",true);
        object prefs=Activator.CreateInstance(app.GetType("BetterMonitor.Preferences",true),true);
        Func<string,int> offset=name=>(int)protocol.GetField(name,All).GetRawConstantValue();
        using (var channel=(IDisposable)Activator.CreateInstance(type,true))
        using (var status=MemoryMappedFile.CreateNew(null,64))
        using (var reply=status.CreateViewAccessor()) {
            Action<string,object> set=(name,value)=>type.GetField(name,All).SetValue(channel,value);
            Func<bool> safe=()=>(bool)type.GetProperty("SafeToRestart",All).GetValue(channel,null);
            Assert(safe(),"An unused Dot channel blocked sensor recovery.");
            set("_taskbarHover",true); set("_canWarm",true);
            Call(type,channel,"CreateChannel");
            set("_in",reply);
            var view=(MemoryMappedViewAccessor)Read(channel,"_out");
            Call(type,channel,"Poll",prefs,null);
            Assert(view.ReadInt32(8)==0,"Preloading requested a visible panel.");
            Call(type,channel,"Toggle",new System.Drawing.Rectangle(5,5,50,24),25,96,prefs,null);
            Call(type,channel,"Poll",prefs,null);
            Assert(view.ReadInt32(8)==0,"A cold click was visible before the panel registered.");
            using (var process=System.Diagnostics.Process.GetCurrentProcess())
                reply.Write(offset("PanelProcessOffset"),process.Id);
            Call(type,channel,"Poll",prefs,null);
            Assert(view.ReadInt32(8)==1,"The panel missed its first click after registration.");
            reply.Write(4,1);
            Assert(view.ReadInt32(offset("IdleSaverOffset"))==1 && view.ReadInt32(offset("AlwaysReadyOffset"))==0,
                "The memory options did not reach the controller.");
            Assert(view.ReadInt32(offset("EdgeBrightnessOffset"))==60,"Dot did not receive the default edge brightness.");
            prefs.GetType().GetProperty("GlassEdgeBrightness").SetValue(prefs,0,null);
            prefs.GetType().GetProperty("DotIdleSaver").SetValue(prefs,false,null);
            Call(type,channel,"Poll",prefs,null);
            Assert(view.ReadInt32(offset("IdleSaverOffset"))==0,"A live change of the reading preference was lost.");
            Assert(view.ReadInt32(offset("EdgeBrightnessOffset"))==0,"Zero brightness did not reach Dot.");
            Call(type,channel,"SetTaskbarHover",false,prefs);
            Assert(view.ReadInt32(offset("TaskbarHoverOffset"))==1,"A click during startup lost its hover.");
            reply.Write(8,offset("IdleForRestart"));
            Assert(!safe(),"A pending Dot click allowed an automatic restart.");
            reply.Write(28,1);
            Assert(safe(),"An acknowledged suspended Dot session blocked recovery.");
            reply.Write(8,offset("IdleForRestart")|4);
            Assert(!safe(),"A call allowed an automatic restart.");
            reply.Write(8,offset("AccessPending"));
            Call(type,channel,"Poll",prefs,null);
            Assert(view.ReadInt32(offset("StatsOffset")+16)==offset("PauseAutomaticLoads"),"A verification page allowed more hover requests.");
            Call(type,channel,"SetTaskbarHover",false,prefs);
            reply.Write(8,offset("ConversationReady"));
            Call(type,channel,"Poll",prefs,null);
            Assert(view.ReadInt32(offset("StatsOffset")+16)==1,"Successful verification left preloading disabled.");
            Assert(view.ReadInt32(offset("TaskbarHoverOffset"))==0,"A completed click held the hover indefinitely.");
            reply.Write(8,8); reply.Write(32,1);
            Call(type,channel,"Poll",prefs,null);
            Assert(Read(channel,"_out")!=null,"A stale timeout closed a new hover.");
            reply.Write(32,0);
            Call(type,channel,"Poll",prefs,null);
            Assert(Read(channel,"_out")==null,"An acknowledged timeout failed to release the channel.");
        }
    }

    private static void CheckResetNews(Assembly app,FrameworkElement preview,ImageSource mark,string folder)
    {
        Type news=app.GetType("BetterMonitor.ResetNotice",true);
        const string signal=@"{""updated_at"":""2026-07-14T11:00:00Z"",""official_signal"":{
            ""signal_type"":""promise"",""url"":""https://x.com/thsottiaux/status/1234567890123456789"",
            ""at"":""2026-07-14T10:00:00Z"",""summary"":""Tomorrow by 2:30pm PDT""}}";
        object watch=Call(news,null,"Parse",signal,new DateTimeOffset(2026,7,14,11,0,0,TimeSpan.Zero));
        Assert(watch!=null,"Missing synthetic schedule.");
        long due=DateTimeOffset.UtcNow.AddDays(4).ToUnixTimeSeconds();
        var layer=Enum.Parse(app.GetType("BetterMonitor.PetLayer"),"Depth");
        var strip=(FrameworkElement)Read(preview,"_strip");
        var date=(System.Windows.Controls.TextBlock)Read(strip,"_date");
        Action refresh=delegate { Call(preview.GetType(),preview,"Refresh",74,due,2,false,false,15,true,mark,null,layer,68,4); Layout(preview); };
        refresh();
        string personal=date.Text;
        Call(preview.GetType(),preview,"SetNotice",watch);
        refresh();
        int tail=(int)strip.GetType().GetProperty("TailWidth",All).GetValue(strip,null);
        Assert(tail>94 && preview.ActualWidth==76+tail && strip.ActualHeight==36 && date.Text==personal,
            "The third section displaced the personal date, height or quota.");
        var headline=(System.Windows.Controls.TextBlock)Read(strip,"_newsCountdown");
        var announcement=(System.Windows.Controls.TextBlock)Read(strip,"_newsDate");
        var target=new DateTimeOffset(2026,7,15,21,30,0,TimeSpan.Zero);
        var expected=target.ToLocalTime().ToString("MMM d, HH:mm",CultureInfo.InvariantCulture);
        var ownClock=(System.Windows.Controls.TextBlock)Read(strip,"_countdown");
        string personalBefore=ownClock.Text;
        long sampleNow=target.AddDays(-1).AddHours(-3).AddMinutes(-4).ToUnixTimeSeconds();
        Call(strip.GetType(),strip,"UpdateNewsClock",sampleNow);
        Assert(headline.Text=="01:03:04" && announcement.Text==expected && tail==188,
            "The extra reset must have its own countdown above the local date.");
        Call(strip.GetType(),strip,"UpdateNewsClock",sampleNow+60);
        Assert(headline.Text=="01:03:03" && announcement.Text==expected && ownClock.Text==personalBefore,
            "The extra reset clock did not tick independently from the account clock.");
        Call(strip.GetType(),strip,"UpdateNewsClock",target.ToUnixTimeSeconds()+1);
        Assert(headline.Text=="00:00:00","A past target produced a negative timer.");
        Call(strip.GetType(),strip,"UpdateNewsClock",sampleNow);
        Assert(headline.TranslatePoint(new Point(),strip).Y<announcement.TranslatePoint(new Point(),strip).Y &&
               Math.Abs(announcement.TranslatePoint(new Point(),strip).Y-date.TranslatePoint(new Point(),strip).Y)<.5,
               "The two reset dates must share a baseline.");
        foreach (var line in new[]{ headline,announcement }) {
            double available=line.ActualWidth;
            line.Measure(new SizeD(double.PositiveInfinity,double.PositiveInfinity));
            Assert(line.DesiredSize.Width<=available+1,"The compact news column clipped its text.");
        }
        refresh();
        var newsGrid=(FrameworkElement)Read(strip,"_news");
        var shape=(RectangleGeometry)((System.Windows.Shapes.Path)Read(strip,"_outline")).Data;
        Assert(shape.Rect.Width>preview.ActualWidth-2,"The animated outline did not extend to the announcement.");
        var pos=date.TranslatePoint(new Point(),preview);
        Assert(pos.X>75 && pos.X+date.ActualWidth<175,"The user's personal date moved into another section.");
        Render(preview,folder,"usage-news");
        Call(strip.GetType(),strip,"Morph",true,false,235);
        Assert(newsGrid.Opacity==0,"The new label flashed on the first frame.");
        Call(strip.GetType(),strip,"Morph",true,true,0);
        Assert(newsGrid.Opacity==1,"Reduced motion must immediately reveal news.");
        Call(preview.GetType(),preview,"SetNotice",new object[]{null});
        refresh();
        Assert(preview.ActualWidth==170 && newsGrid.Visibility==Visibility.Collapsed && date.Text==personal,
            "Clearing a watch left an empty third section.");
        Console.WriteLine("Independent reset clocks, aligned dates, width, fade and dismissal passed.");
    }

    private static void CheckRetention(Assembly app, object face)
    {
        var gateType=app.GetType("BetterMonitor.DotHoverDwell",true);
        var gate=Activator.CreateInstance(gateType,true);
        Func<bool,long,bool> dwell=(over,time)=>(bool)Call(gateType,gate,"Update",over,time);
        Assert(!dwell(true,50) && !dwell(true,249) && !dwell(false,250),"A fly-by started Dot.");
        Assert(!dwell(true,260) && !dwell(true,459) && dwell(true,460) && dwell(true,560),"Hover gate did not wait for a continuous 200 ms.");
        Assert(!dwell(false,561) && !dwell(true,562),"Leaving the taskbar did not reset the dwell gate.");
        var type=app.GetType("BetterMonitor.DotPanel",true);
        using (var dot=(IDisposable)Activator.CreateInstance(type,All,null,new object[]{face},null)) {
            Action<string,object> set=(name,value)=>type.GetField(name,All).SetValue(dot,value);
            Func<string,bool> flag=name=>(bool)type.GetProperty(name,All).GetValue(dot,null);
            set("_hiddenAt",-6000L);
            Assert(flag("CanRetire"),"An empty native panel should exit early.");
            Assert(flag("IdleForRestart"),"An empty hidden session did not allow recovery.");
            foreach (string field in new[]{"_waiting","_following","_starting","_recording","_inAction"}) {
                set(field,true);
                Assert(!flag("IdleForRestart"),"Protected Dot activity allowed restart: "+field);
                set(field,false);
            }
            var editor=(System.Windows.Controls.TextBox)Read(dot,"_entry");
            editor.Text="Unsaved draft";
            Assert(!flag("IdleForRestart"),"A native draft allowed a restart.");
            editor.Clear();
            set("_loaded",true); set("_ready",true); set("_sleeping",true); set("_retirable",true);
            Assert(flag("IdleForRestart"),"A suspended session prevented recovery.");
            set("_memoryTargets",true);
            Assert(!flag("IdleForRestart"),"A live browser's stale draft check allowed a restart.");
            set("_memoryTargets",false); set("_loaded",false); set("_ready",false); set("_sleeping",false); set("_retirable",false);
            Call(type,dot,"ApplyRetention",false,true);
            Assert(Read(dot,"_web")==null && !(bool)Read(dot,"_preloadPending"),"Timed mode started a browser on its own.");
            Call(type,dot,"ApplyRetention",true,false);
            Assert((bool)Read(dot,"_preloadPending"),"An opt-in during a toggle must wait for the pending request.");
            Call(type,dot,"ApplyRetention",false,true);
            Assert(!(bool)Read(dot,"_preloadPending") && Read(dot,"_web")==null,"Cancelling a deferred preload opened a browser.");
            Call(type,dot,"SetTaskbarHover",true);
            Call(type,dot,"ApplyRetention",false,false);
            Assert((bool)Read(dot,"_preloadPending") && Read(dot,"_web")==null,"An incoming click lost the preload race.");
            Call(type,dot,"SetTaskbarHover",false);
            Call(type,dot,"ApplyRetention",false,true);
            Assert(!(bool)Read(dot,"_preloadPending") && Read(dot,"_web")==null,"A cancelled hover still opened a browser.");
            set("_waiting",true);
            Call(type,dot,"SetTaskbarHover",true);
            Assert(!(bool)Read(dot,"_preloadPending"),"A pending reply was interrupted by a hover.");
            Call(type,dot,"SetTaskbarHover",false);
            set("_waiting",false);
            set("_loaded",true); set("_ready",true); set("_sleeping",true); set("_retirable",true);
            Call(type,dot,"SetTaskbarHover",true);
            set("_hiddenAt",-20000L);
            Assert(!flag("CanRetire") && !(bool)Read(dot,"_preloadPending"),"A parked page expired or reloaded while hovering.");
            Call(type,dot,"SetTaskbarHover",false);
            Assert(!flag("CanRetire"),"The timed grace period must begin on exit.");
            set("_hiddenAt",-20000L);
            Assert(flag("CanRetire"),"Hover kept an idle chat indefinitely.");
            set("_unopenedHover",true); set("_lastUse",-20000L);
            Call(type,dot,"PrepareForOpen",false);
            Assert(!(bool)Read(dot,"_unopenedHover") && (long)Read(dot,"_lastUse")>=0 && (bool)Read(dot,"_sleeping"),
                "Opening the compact panel did not refresh its grace period or woke a parked page.");
            set("_unopenedHover",true); set("_retirable",false); set("_sleeping",false);
            Call(type,dot,"ApplyRetention",false,true);
            Assert(!(bool)Read(dot,"_loaded") && !(bool)Read(dot,"_unopenedHover"),"An untouched preload with no idle signal stayed alive.");
            // A change of controller policy waits for an idle page. Switching
            // back to timed mode here must not launch a replacement browser.
            set("_alwaysReady",true); set("_controllerReadingMode",false);
            set("_loaded",true); set("_ready",true); set("_sleeping",true); set("_retirable",true);
            set("_waiting",true);
            Call(type,dot,"ApplyRetention",false,true);
            Assert((bool)Read(dot,"_loaded") && flag("ChangeController"),"Changing policy interrupted a reply.");
            set("_waiting",false);
            Call(type,dot,"ApplyRetention",false,true);
            Assert(!(bool)Read(dot,"_loaded") && !flag("ChangeController"),"A suspended controller did not adopt timed mode when idle.");
            type.GetProperty("Open",All).SetValue(dot,true,null);
            set("_domReady",true); set("_navigating",true);
            foreach(string intent in new[]{"send","dictate","start","attach",null}) {
                set("_intent",intent);
                Assert(!flag("EarlyExpansion"),"An early DOM snapshot allowed an action before navigation completed.");
            }
            set("_intent","expand");
            Assert(flag("EarlyExpansion"),"An empty expand should be able to animate during document loading.");
            var entry=(System.Windows.Controls.TextBox)Read(dot,"_entry");
            entry.Text="local draft";
            Assert(!flag("EarlyExpansion"),"A native draft must wait for navigation completion.");
            set("_navigating",false);set("_intent",null);
            type.GetProperty("Open",All).SetValue(dot,false,null);
            Assert(!flag("CanRetire"),"The panel must retain the unsent draft.");
            set("_sleeping",true); set("_loaded",true); set("_retirable",true);
            type.GetProperty("Open",All).SetValue(dot,true,null);
            Call(type,dot,"Dismiss");
            Assert(!(bool)Read(dot,"_loaded") && entry.Text=="local draft","Native draft retained a sleeping browser or was lost.");
            Assert(Read(dot,"_web")==null,"Lifecycle tests must not start a browser.");
        }
    }

    private static void CheckInteraction(Assembly app,object prefs)
    {
        var artType=app.GetType("BetterMonitor.DotAppearance",true);
        string frame=Convert.ToBase64String(new byte[96*104*4]);
        var face=Call(artType,null,"FromJson","{\"name\":\"Test\",\"frames\":[\""+frame+"\"]}");
        CheckDotLifecycle(app,face);
        CheckRetention(app,face);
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
            var items=(RectI[])Read(dot,"TaskbarAreas");
            for (int i=0;i<3;i++) items[i]=new RectI(100+i*100,550,70,30);
            Call(type,dot,"ToggleUsage");
            Call(type,dot,"PointerPressed",new System.Drawing.Point(150,90));
            Assert((bool)type.GetProperty("ShowUsage",All).GetValue(dot,null),"Statistics must remain interactive.");
            Call(type,dot,"PointerPressed",new System.Drawing.Point(140,365));
            Assert(!(bool)type.GetProperty("ShowUsage",All).GetValue(dot,null),"A press in Dot must close statistics.");
            for (int i=0;i<3;i++) {
                Call(type,dot,"PointerPressed",new System.Drawing.Point(120+i*100,560));
                Assert((bool)type.GetProperty("Open",All).GetValue(dot,null),"Native trigger click was handled twice.");
            }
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
            query.Text="glass edge brightness";
            Assert(Read(win,"_firstResult")!=null,"Settings search missed the edge brightness slider.");
            query.Text="";
            var glass=(System.Windows.Controls.CheckBox)Read(win,"_glass");
            var edge=(System.Windows.Controls.Slider)Read(win,"_glassEdgeBrightness");
            var frost=Read(Read(Read(win,"_stripDemo"),"_strip"),"Frost");
            Func<int> previewLevel=()=>(int)frost.GetType().GetProperty("EdgeBrightness",All).GetValue(frost,null);
            Assert(edge.IsEnabled && edge.Value==60 && previewLevel()==60,"Unexpected glass preview default.");
            edge.Value=83;
            Assert(previewLevel()==83,"The preview lost the brightness change.");
            glass.IsChecked=false;
            Assert(!edge.IsEnabled && Read(frost,"_lens")==null,"Turning off glass must also disable edge lighting.");
            glass.IsChecked=true;
            Assert(edge.IsEnabled && edge.Value==83 && previewLevel()==83,"Re-enabling glass changed the selected level.");
            query.Text="upcoming Codex resets";
            Assert(Read(win,"_firstResult")!=null,"Settings search missed the reset news switch.");
            query.Text="";
            var toggleNews=(System.Windows.Controls.CheckBox)Read(win,"_resetNews");
            Assert(!toggleNews.IsChecked.GetValueOrDefault(),"Public reset news must be opt-in.");
            var providers=(System.Collections.IDictionary)Read(win,"_providers");
            var codex=(System.Windows.Controls.CheckBox)providers["codex"];
            codex.IsChecked=false;
            Assert(!toggleNews.IsEnabled,"News should pause while Codex is disabled.");
            codex.IsChecked=true;
            Assert(toggleNews.IsEnabled,"Reset news switch stayed disabled after enabling Codex.");
            query.Text="compact tray";
            Assert(Read(win,"_firstResult")!=null,"Settings search missed the tray toggle.");
            var tray=(System.Windows.Controls.CheckBox)Read(win,"_compactTrayTip");
            Assert(tray.IsChecked==true && tray.IsEnabled,"Compact tray default must be on.");
            var hoverToggle=(System.Windows.Controls.CheckBox)Read(win,"_hardwareHover");
            hoverToggle.IsChecked=false;
            Assert(tray.IsEnabled,"Native tray preference must be independent of hardware hover.");
            query.Text="recover sensor errors";
            Assert(Read(win,"_firstResult")!=null,"Settings search missed the sensor recovery switch.");
            var recoveryToggle=(System.Windows.Controls.CheckBox)Read(win,"_recoverSensorErrors");
            Assert(recoveryToggle.IsChecked==true && recoveryToggle.IsEnabled,"Sensor recovery should default on and stay available independently of the hardware popup.");
            recoveryToggle.IsChecked=false;
            Assert(!recoveryToggle.IsChecked.GetValueOrDefault() && !hoverToggle.IsChecked.GetValueOrDefault(),"Sensor recovery must be independently configurable from hardware hover.");
            query.Text="always ready";
            Assert(Read(win,"_firstResult")!=null,"Settings search missed the always ready toggle.");
            query.Text="";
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
            var saver=(System.Windows.Controls.CheckBox)Read(win,"_dotIdleSaver");
            Assert(saver.IsChecked==true && saver.IsEnabled,"Reading memory saver should be on in timed mode.");
            var alwaysReady=(System.Windows.Controls.CheckBox)Read(win,"_dotAlwaysReady");
            var keepReady=(System.Windows.Controls.ComboBox)Read(win,"_keepReady");
            keepReady.SelectedIndex=3;
            Assert(!alwaysReady.IsChecked.GetValueOrDefault() && keepReady.IsEnabled,"Always ready should default off with the timeout enabled.");
            alwaysReady.IsChecked=true;
            Assert(!saver.IsEnabled && !keepReady.IsEnabled && keepReady.SelectedIndex==3,"Always ready should disable the timeout without changing its selection.");
            Assert(toggle.IsEnabled && toggle.IsChecked==true,"Hover preparation should remain independent of always ready.");
            alwaysReady.IsChecked=false;
            Assert(saver.IsEnabled && saver.IsChecked==true && keepReady.IsEnabled && keepReady.SelectedIndex==3,"Turning always ready off should restore the saved timeout selection.");
        } finally { win.Close(); }
        Console.WriteLine("Dot avatar separation, click-away, statistics dismissal, settings search, page navigation and always ready timeout behavior passed.");
    }

    [STAThread] public static void Main(string[] args)
    {
        System.Threading.Thread.CurrentThread.CurrentCulture=CultureInfo.GetCultureInfo("en-US");
        var app=Assembly.LoadFrom(args[0]);
        string folder=args.Length>1 ? args[1] : null;
        CheckTaskbarItems(app);
        CheckHoverChannel(app);
        var limits=app.GetType("BetterMonitor.CodexLimits",true);
        var window=new System.Collections.Generic.Dictionary<string,object> {
            {"usedPercent",20},{"windowDurationMins",300},{"resetsAt",1900000000L}
        };
        var bucket=new System.Collections.Generic.Dictionary<string,object> {{"primary",window}};
        Assert(Call(limits,null,"NormalizeWindow",bucket,"primary")!=null,"Valid account allowance unavailable.");
        window["resetsAt"]=1900000000000L;
        Assert(Call(limits,null,"NormalizeWindow",bucket,"primary")==null,"Account refresh accepted a millisecond reset.");
        var sampleType=app.GetType("BetterMonitor.HardwareSample",true);
        object sample;
        int offset=16536;
        using(var extended=MemoryMappedFile.CreateNew(null,16932))
        using(var view=extended.CreateViewAccessor())
        using(var legacy=extended.CreateViewAccessor(0,16664)) {
            Call(sampleType,null,"SetCompactTray",view,true);
            Assert(view.ReadInt32(16664)==1,"New native tray opt-in missing.");
            Call(sampleType,null,"SetCompactTray",legacy,false);
            Assert(view.ReadInt32(16664)==1,"Legacy mapping was used for tray control.");
            Call(sampleType,null,"SetCompactTray",view,false);
            Assert(view.ReadInt32(16664)==0 && view.ReadInt32(16668)==0,"Tray option should only change its own field.");
        }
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
        // With the built-in mark the pet and both native readings remain
        // visible through the transparent part of the capsule.
        var ring=new Rect(5,5,26,26);
        Call(strip.GetType(),strip,"SetLayout",170d,36d,ring,0d);
        Call(strip.GetType(),strip,"Refresh",74,due.ToUnixTimeSeconds(),1,false,false);
        var size=Layout(strip);
        Assert(size.Width==170 && size.Height==36,"Unexpected expanded capsule size.");
        var date=(System.Windows.Controls.TextBlock)Read(strip,"_date");
        Assert(date.Text=="Jan 2, 10:32","Reset month or local time changed: "+date.Text);
        long span=6*86400L+12*3600+12*60;
        Assert((string)Call(strip.GetType(),null,"Clock",100L+span,100L)=="06:12:12","Day/hour/minute order.");
        Assert((string)Call(strip.GetType(),null,"Clock",160L,100L)=="00:00:01" &&
               (string)Call(strip.GetType(),null,"Clock",90L,100L)=="00:00:00","Minute boundary or expired countdown.");
        var outline=(System.Windows.Shapes.Path)Read(strip,"_outline");
        var bloom=(System.Windows.Shapes.Path)Read(strip,"_bloom");
        var shape=(RectangleGeometry)outline.Data;
        Assert(ReferenceEquals(shape,bloom.Data),"Pulse must follow the actual expanding border.");
        var opened=shape.Rect;
        Call(strip.GetType(),strip,"Morph",false,true,0);
        Assert(shape.Rect.Width==shape.Rect.Height && shape.Rect.Width==ring.Width-outline.StrokeThickness &&
               shape.Rect.Left+shape.Rect.Width/2==18 && shape.Rect.Top+shape.Rect.Height/2==18,
               "The closed stroke must coincide with the native quota ring.");
        var cutoff=((RectangleGeometry)outline.Clip).Rect;
        Assert(cutoff.Top>ring.Top && cutoff.Top<18 && cutoff.Right<=ring.Right+.01,
               "Partial allowance should start on the lower arc.");
        Call(strip.GetType(),strip,"Morph",true,false,235);
        Assert(shape.Rect.Width==ring.Width-outline.StrokeThickness,"The opening frame flashed at full width.");
        Call(strip.GetType(),strip,"Morph",true,false,0);
        Assert(shape.Rect==opened && opened.Width>4*opened.Height && shape.RadiusX==opened.Height/2,
               "The end caps must stay circular, with straight horizontal sides.");
        var frame=new RenderTargetBitmap(170,36,96,96,PixelFormats.Pbgra32);
        Layout(strip); frame.Render(strip);
        var pixels=new byte[170*36*4]; frame.CopyPixels(pixels,170*4,0);
        Assert(pixels[(18*170+18)*4+3]==0 && pixels[(18*170+50)*4+3]==0 && pixels[(18*170+98)*4+3]>200,
               "Hover obscures the live pet or readings, or the reset is missing its backdrop.");
        foreach (int percent in new[]{100,74,50,15,1,0,-1}) {
            Call(strip.GetType(),strip,"Refresh",percent,due.ToUnixTimeSeconds(),12,false,false);
            var level=((RectangleGeometry)outline.Clip).Rect;
            Assert(Math.Abs(level.Width-size.Width*Math.Max(0,percent)/100d)<.001 && level.Left==0,"Border should drain horizontally.");
            Assert(!bloom.HasAnimatedProperties && !outline.HasAnimatedProperties,"Reduced motion must stop pulsing.");
            if (percent>0) Assert(ReferenceEquals(bloom.Stroke,outline.Stroke),"Pulse and allowance colors diverged.");
        }
        Call(strip.GetType(),strip,"Refresh",74,0L,0,false,true);
        Assert(!(bool)Read(strip,"_running") && date.Text=="Unavailable","Idle or unknown allowance regression.");
        System.Threading.Thread.CurrentThread.CurrentCulture=before;
        CheckPetLayers(app,strip);
        var preview=Element(app,"TaskbarPreview");
        ImageSource mark;
        using(var stream=app.GetManifestResourceStream("BetterMonitor.Brand.xaml"))
            mark=(DrawingImage)System.Windows.Markup.XamlReader.Load(stream);
        Call(preview.GetType(),preview,"Refresh",74,DateTimeOffset.UtcNow.AddDays(3).AddHours(1).ToUnixTimeSeconds(),1,false,false,15,true,mark,null,
             Enum.Parse(app.GetType("BetterMonitor.PetLayer"),"Depth"),68,4);
        Layout(preview); Render(preview,folder,"usage-strip");
        CheckResetNews(app,preview,mark,folder);
        var hover=app.GetType("BetterMonitor.HoverWindow",true);
        var host=app.GetType("BetterMonitor.PluginHost",true);
        foreach(double scale in new[]{1d,1.25,1.5,2d}) {
            var screen=new RectI(-2000,-100,2000,1100);
            var work=new RectI(-2000,-100,2000,1050);
            int row=(int)Math.Round(32*scale);
            var item=new RectI(-1700,1000-row-3,(int)Math.Round(77*scale),row);
            int diameter=(int)Math.Round(28*scale);
            var native=new RectI(item.Left+(int)Math.Round(5*scale),item.Top+(row-diameter)/2,diameter,diameter);
            var rect=(RectI)Call(hover,null,"StripBounds",item,native,screen,work,scale);
            Assert(screen.Contains(rect) && rect.Contains(native) && rect.Left>=item.Left &&
                   rect.Right==item.Right+(int)Math.Round(94*scale) && rect.Top<=item.Top && rect.Bottom>=item.Bottom,
                   "The capsule must start at the pet and append only reset details.");
            int extended=94+(int)strip.GetType().GetField("NewsWidth",All).GetRawConstantValue();
            var newsBounds=(RectI)Call(hover,null,"StripPlacement",item,native,screen,work,scale,extended);
            Assert(newsBounds.Contains(native) && newsBounds.Left==rect.Left && newsBounds.Height==rect.Height &&
                   newsBounds.Right==item.Right+(int)Math.Round(extended*scale),"News shifted the pet or failed to scale.");
            var edgeNews=(RectI)Call(hover,null,"StripPlacement",new RectI(-80,955,68,35),new RectI(-77,958,28,28),screen,work,scale,extended);
            Assert(screen.Contains(edgeNews) && edgeNews.Bottom<=955 && edgeNews.Width==(int)Math.Round(extended*scale),
                "The announcement must stay readable above the tray near a screen edge.");
            var depth=(RectI)Call(hover,null,"WithPetHeadroom",rect,screen.Top,scale);
            Assert(depth.Bottom==rect.Bottom && depth.Left==rect.Left && depth.Right==rect.Right &&
                   rect.Top-depth.Top==(int)Math.Round(3*scale),"Pet headroom must extend only the top of the window.");
            var top=(RectI)Call(hover,null,"WithPetHeadroom",rect,rect.Top-1,scale);
            Assert(top.Top==rect.Top-1 && top.Bottom==rect.Bottom,"Headroom must respect the top screen edge.");
            var legacy=(RectI)Call(hover,null,"StripBounds",item,RectI.Empty,screen,work,scale);
            Assert(legacy.Left>=item.Right,"Without ring geometry the original item must remain visible.");
            var edge=(RectI)Call(hover,null,"StripBounds",new RectI(-80,955,68,35),new RectI(-77,958,28,28),screen,work,scale);
            Assert(screen.Contains(edge) && edge.Bottom<=955 && edge.Width==(int)Math.Round(94*scale),
                   "Only the reset should move above the right screen edge.");
            var dot=new RectI(-1620,387,414,540);
            var stats=(RectI)Call(host,null,"StatisticsBounds",dot,work,368,420,7);
            Assert(work.Contains(stats) && stats.Bottom+7==dot.Top && stats.Left+184==dot.Left+207,"Statistics should be centered over Dot.");
        }
        Console.WriteLine("Hardware IPC, live meters, hidden rows, live ring expansion, reset clock, border and statistics geometry passed.");
    }
}
