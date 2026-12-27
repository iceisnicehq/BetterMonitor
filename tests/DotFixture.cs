// Optional WebView2 integration check. Run with tools/test-dot.ps1 on Windows.
// Uses a fresh browser profile, a .test origin, and an in-memory HTML fixture.
using System;
using System.IO;
using System.Text;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

internal static class DotFixture
{
    private static WebView2CompositionControl _view;
    private static CoreWebView2 _core;
    private const string Page = @"<!DOCTYPE html><body>
      <header><button aria-label='Start call'>Call</button></header>
      <div><button data-orbit-profile-trigger>Profile</button></div>
      <div class='messages-scroll'>
        <div data-message-id='1' class='message-row self'>Old outgoing</div>
        <div data-message-id='2' class='message-row' data-dot-message><span class='message-text'>Old reply</span></div>
      </div>
      <div data-dot-composer>
        <div role='textbox' style='min-height:28px' contenteditable='true'></div>
        <button aria-label='Dictate'>Mic</button>
        <button aria-label='Send' disabled>Send</button>
      </div><script>
      const ed = document.querySelector('[contenteditable]'), send = document.querySelector('[aria-label=Send]');
      const conversation = document.querySelector('.messages-scroll'), composer = document.querySelector('[data-dot-composer]');
      const header = document.querySelector('header');
      let sends = 0, calls = 0;
      ed.oninput = () => send.disabled = !ed.textContent.trim();
      send.onclick = () => {
        ++sends;
        ed.textContent=''; send.disabled = true;
        conversation.insertAdjacentHTML('beforeend', '<div data-message-id=""send-' + sends + '"" class=""message-row self"">New outgoing</div>');
      };
      header.onclick = e => {
        const action = e.target.getAttribute('aria-label');
        if (action === 'Start call') { ++calls; header.innerHTML = '<button aria-label=""Mute microphone"">Mic</button><button aria-label=""Hang up"">End</button>'; }
        else if (action === 'Hang up') header.innerHTML = '<button aria-label=""Start call"">Call</button>';
        else if (action === 'Mute microphone') e.target.setAttribute('aria-label','Unmute microphone');
        else if (action === 'Unmute microphone') e.target.setAttribute('aria-label','Mute microphone');
      };
      </script>";

    private static async Task Check(string js)
    {
        if (await _core.ExecuteScriptAsync(js) != "true")
            throw new InvalidOperationException("Failed fixture assertion: " + js);
    }

    private static async Task TestRetention()
    {
        // Exercise the real suspension path on the .test document only.
        // Keep the fixture's WebView under its original owner throughout.
        const BindingFlags all = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        var app = Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BetterMonitor.exe"));
        var type = app.GetType("BetterMonitor.DotPanel",true);
        var panel = (IDisposable)Activator.CreateInstance(type,all,null,new object[]{null},null);
        Action<string,object> set = (key,value) => type.GetField(key,all).SetValue(panel,value);
        Action<string,object> property = (key,value) => type.GetProperty(key,all).SetValue(panel,value,null);
        Func<string,bool> flag = key => (bool)type.GetProperty(key,all).GetValue(panel,null);
        Action<bool> retention = value => type.GetMethod("ApplyRetention",all).Invoke(panel,new object[]{value,true});
        Func<Task> sleep = () => (Task)type.GetMethod("SuspendIdle",all).Invoke(panel,null);
        Action resume = () => type.GetMethod("ResumeSurface",all).Invoke(panel,null);
        Action<bool,string> require = (condition,description) => {
            if (!condition) throw new InvalidOperationException(description);
        };
        try {
            var pid = _core.BrowserProcessId;
            await Check("window.bmMemoryMarker=719; true");
            set("_web",_view); set("_loaded",true); set("_ready",true);
            property("Open",true); set("_expanded",true);
            require(!flag("CanSleep"),"Do not suspend visible conversation.");
            set("_expanded",false);
            foreach(string field in new[]{"_waiting","_starting","_recording","_inAction","_navigating"}) {
                set(field,true); require(!flag("CanSleep"),"Unfinished work allowed suspension: "+field); set(field,false);
            }
            property("Calling",true); await sleep();
            require(!_core.IsSuspended && _view.IsVisible,"A call must stay awake.");
            property("Calling",false); set("_intent","send");
            require(!flag("CanSleep"),"Pending send allowed suspension."); set("_intent",null);
            require(flag("CanSleep"),"An idle compact view should be able to suspend.");
            await sleep();
            require(_core.IsSuspended && !_view.IsVisible,"The compact view failed to suspend the embedded page.");
            // Simulate a quick reopen while the delayed memory hint is pending.
            resume();
            require(!_core.IsSuspended && _view.IsVisible,"Warm resume failed.");
            await Check("window.bmMemoryMarker===719");
            property("Open",false); set("_hiddenAt",-30000L);
            await sleep();
            require(_core.IsSuspended && flag("CanRetire"),"The timed cache did not expire.");
            retention(true);
            require(!flag("CanRetire"),"Opt-in retention retired a suspended session.");
            await Task.Delay(1800);
            require(_core.IsSuspended,"Memory reclamation woke the document.");
            retention(false);
            require(flag("CanRetire"),"Turning off retention failed to restore the timed policy.");
            set("_hiddenAt",((System.Diagnostics.Stopwatch)type.GetField("_lifetime",all).GetValue(panel)).ElapsedMilliseconds);
            require(!flag("CanRetire"),"A fresh hidden chat must retain its grace period.");
            property("Open",true); resume();
            require(_core.BrowserProcessId == pid && !_core.IsSuspended,"Resume recreated the browser.");
            await Check("window.bmMemoryMarker===719");
            Console.WriteLine("WebView suspension, protected work, quick reopen, retained page and timeout passed.");
        } finally {
            set("_web",null);
            panel.Dispose();
        }
    }

    private static async Task TestReadingMemory(CoreWebView2Environment env)
    {
        // Use a second control. WebView2 recommends a single memory policy
        // per controller, and the first one tested actual suspension.
        const BindingFlags all = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        var app = Assembly.LoadFrom(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "BetterMonitor.exe"));
        var type = app.GetType("BetterMonitor.DotPanel",true);
        var panel = (Window)Activator.CreateInstance(type,all,null,new object[]{null},null);
        Action<string,object> set = (key,value) => type.GetField(key,all).SetValue(panel,value);
        Action<string,object> property = (key,value) => type.GetProperty(key,all).SetValue(panel,value,null);
        Action<bool> update = idle => type.GetMethod("UpdateReadingMemory",all).Invoke(panel,new object[]{idle});
        Action<bool,string> require = (condition,description) => {
            if (!condition) throw new InvalidOperationException(description);
        };
        var view = new WebView2CompositionControl();
        try {
            var host = (System.Windows.Controls.Grid)type.GetField("_body",all).GetValue(panel);
            host.Children.Add(view);
            set("_web",view);
            panel.Topmost=false; panel.ShowActivated=false; panel.ShowInTaskbar=false;
            panel.WindowStartupLocation=WindowStartupLocation.Manual; panel.Left=-18000; panel.Top=-18000;
            panel.Width=420; panel.Height=500; panel.Show();
            await view.EnsureCoreWebView2Async(env);
            var core=view.CoreWebView2;
            var arrived = new TaskCompletionSource<bool>();
            core.NavigationCompleted += delegate(object sender, CoreWebView2NavigationCompletedEventArgs e) { arrived.TrySetResult(e.IsSuccess); };
            core.NavigateToString("<!DOCTYPE html><body>Offline reading test</body>");
            require(await arrived.Task,"Reading fixture did not load.");
            type.GetMethod("ConfigureMemory",all).Invoke(panel,new object[]{core});
            set("_loaded",true); set("_ready",true); property("Open",true); set("_expanded",true);
            Func<bool> normal = () => core.MemoryUsageTargetLevel==CoreWebView2MemoryUsageTargetLevel.Normal;
            Func<bool> low = () => core.MemoryUsageTargetLevel==CoreWebView2MemoryUsageTargetLevel.Low;
            Action age = () => set("_lastInteraction",-16000L);
            update(true); require(normal(),"A fresh conversation started throttled.");
            foreach(string field in new[]{"_waiting","_starting","_recording","_navigating","_showSite","_inAction"}) {
                set(field,true); age(); update(true);
                require(normal(),"Memory saver interrupted "+field); set(field,false);
            }
            var audio = (System.Collections.Generic.List<Action<bool>>)type.GetField("_pendingAudio",all).GetValue(panel);
            audio.Add(delegate { }); age(); update(true); require(normal(),"Pending microphone permission was throttled.");
            audio.Clear();
            property("Calling",true); age(); update(true); require(normal(),"Voice call was throttled.");
            property("Calling",false); age(); update(false); require(normal(),"A non-idle browser was throttled.");
            property("ReduceIdleMemory",false); age(); update(true); require(normal(),"Ignored saver setting.");
            property("ReduceIdleMemory",true); age(); update(true);
            require(low() && !core.IsSuspended && view.IsVisible,"A reader needs a live, low-memory document.");
            panel.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice,Environment.TickCount,120) { RoutedEvent=Mouse.PreviewMouseWheelEvent });
            require(normal(),"Scroll did not restore normal memory immediately.");
            age(); update(true); require(low(),"Reading mode did not rearm.");
            panel.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(panel),Environment.TickCount,Key.Down) {
                RoutedEvent=Keyboard.PreviewKeyDownEvent
            });
            require(normal(),"Keyboard input did not restore normal memory immediately.");
            age(); update(true);
            panel.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left) {
                RoutedEvent=Mouse.PreviewMouseDownEvent
            });
            require(normal(),"Click did not restore normal memory immediately.");
            age(); update(true); update(false); require(normal(),"New page activity did not release the memory hint.");
            property("Open",false); panel.Hide();
            await (Task)type.GetMethod("SuspendIdle",all).Invoke(panel,null);
            require(low() && !core.IsSuspended && !view.IsVisible,"Hidden timed cache mixed memory APIs.");
            set("_hiddenAt",-20000L);
            require(!(bool)type.GetProperty("CanRetire",all).GetValue(panel,null),
                "A live Low document cannot expire from a stale draft check.");
            type.GetMethod("SetTaskbarHover",all).Invoke(panel,new object[]{true});
            require(normal() && !panel.IsVisible,"A returning hover must quietly warm the retained page.");
            Console.WriteLine("WebView2 reading mode, voice and draft guards, keyboard, click, scroll and hidden hover reactivation passed.");
        } finally { ((IDisposable)panel).Dispose(); }
    }

    private static async Task Test(string source, string profile)
    {
        var env = await CoreWebView2Environment.CreateAsync(null,profile,
            new CoreWebView2EnvironmentOptions { ExclusiveUserDataFolderAccess=true });
        await _view.EnsureCoreWebView2Async(env);
        _core = _view.CoreWebView2;
        _core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
        _core.WebResourceRequested += delegate(object sender, CoreWebView2WebResourceRequestedEventArgs e) {
            var bytes = Encoding.UTF8.GetBytes(e.Request.Uri=="https://dot.fixture.test/dots" ? Page : "");
            e.Response = env.CreateWebResourceResponse(new MemoryStream(bytes),200,"OK","Content-Type: text/html; charset=utf-8");
        };
        var arrived = new TaskCompletionSource<bool>();
        _core.NavigationCompleted += delegate(object sender, CoreWebView2NavigationCompletedEventArgs e) { arrived.TrySetResult(e.IsSuccess); };
        _core.Navigate("https://dot.fixture.test/dots");
        if (!await arrived.Task) throw new Exception("Fixture navigation failed.");
        await Check(source.Replace("https://chatgpt.com","https://dot.fixture.test"));
        await Check("window.bm=window.__betterMonitorDot; bm('inspect').idle && !bm('inspect').answered");
        await Check("ed.textContent='late draft'; !bm('inspect').idle");
        await Check("ed.textContent=''; ed.dispatchEvent(new KeyboardEvent('keydown',{bubbles:true})); !bm('inspect').inputSinceLastCheck && bm('inspect').idle");
        await Check("window.nowMs=Date.now(); Date.now=()=>window.nowMs; typeof Date.now()==='number'");
        await Check("window.mic=composer.querySelector('[aria-label=Dictate]'); mic.setAttribute('aria-label','Stop dictation'); ed.hidden=true; bm('inspect').recording");
        await Check("mic.setAttribute('aria-label','Dictate'); ed.hidden=false; !bm('inspect').recording");
        await Check("ed.textContent='unsent'; !bm('stage','example') && ed.textContent==='unsent'");
        await Check("ed.textContent=''; composer.insertAdjacentHTML('beforeend','<i data-file-id=x></i>'); !bm('stage','example')");
        await Check("composer.lastChild.remove(); bm('stage','one')");
        await Check("!bm('send','two') && sends===0");
        await Check("composer.insertAdjacentHTML('beforeend','<i data-file-id=x></i>'); !bm('send','one')");
        await Check("composer.lastChild.remove(); history.pushState({},'', '/dots/other'); !bm('send','one') && sends===0");
        await Check("ed.textContent=''; send.disabled=true; bm('stage','Ready') && bm('send','Ready') && sends===1 && !bm('send','Ready')");
        await Check("bm('inspect').waiting && !bm('inspect').snippet");
        await Check(@"conversation.insertAdjacentHTML('beforeend','<div data-message-id=4 class=""message-row"" data-dot-message><span class=""message-text"">Rea</span></div>'); bm('inspect').waiting");
        await Check("conversation.lastChild.firstChild.textContent='Ready'; bm('inspect',{preview:true}).waiting");
        await Check("(window.nowMs+=840)>0");
        await Check("bm('inspect').answered && !bm('inspect').snippet && bm('inspect',{preview:true}).snippet==='Ready' && typeof bm('inspect').watchId==='string'");
        await Check("window.watchA=bm('inspect').watchId; ed.textContent=''; bm('stage','Next') && bm('send','Next') && sends===2 && bm('inspect').waiting");
        await Check("bm('ack',watchA)===false && bm('inspect').waiting");
        await Check(@"conversation.insertAdjacentHTML('beforeend','<div data-message-id=5 class=""message-row"" data-dot-message><span class=""message-text"">abc</span></div>'); bm('inspect').waiting");
        await Check("window.nowMs+=700; conversation.lastChild.firstChild.textContent='xyz'; bm('inspect').waiting");
        await Check("window.nowMs+=400; bm('inspect').waiting");
        await Check("conversation.lastChild.insertAdjacentHTML('beforeend','<span data-activity-inline></span>'); bm('inspect').waiting");
        await Check("(window.nowMs+=250)>0");
        await Check("conversation.lastChild.querySelector('[data-activity-inline]').remove(); bm('inspect').waiting");
        await Check("window.nowMs+=400; bm('inspect').waiting");
        await Check("(window.nowMs+=300)>0");
        await Check("window.watchB=bm('inspect',{preview:true}).watchId; bm('inspect').answered && watchB!==watchA && bm('inspect',{preview:true}).snippet==='xyz'");
        await Check("bm('ack',watchA)===false && bm('inspect').answered && bm('ack',watchB) && !bm('inspect').answered && !bm('inspect').waiting");
        await Check("ed.textContent=''; bm('stage','Third') && bm('send','Third') && sends===3 && bm('inspect').waiting");
        await Check(@"conversation.insertAdjacentHTML('beforeend','<div data-message-id=6 class=""message-row"" data-dot-message><span data-activity-inline></span></div><div data-message-id=7 class=""message-row"" data-dot-message><span class=""message-text"">Final</span></div>'); bm('inspect').waiting");
        await Check("window.nowMs+=800; conversation.lastChild.firstChild.textContent=''; bm('inspect').waiting");
        await Check("conversation.lastChild.firstChild.textContent='Final'; bm('inspect').waiting");
        await Check("window.nowMs+=800; bm('inspect',{preview:true}).snippet==='Final' && bm('ack',bm('inspect').watchId)");
        await Check("bm('start') && !bm('start') && bm('inspect').end && calls===1");
        await Check("bm('mute') && bm('inspect').muted && bm('unmute') && !bm('inspect').muted");
        await Check("bm('end') && bm('inspect').start && !bm('inspect').end");
        await TestRetention();
        await TestReadingMemory(env);
        await Check("history.pushState({},'', '/other'); !bm('start') && !bm('inspect') && calls===1");
        Console.WriteLine("Offline Dot fixture passed: drafts, attachments, no duplicate send, route changes, reply watch identity, same-length revisions, busy and empty stability reset, separate activity rows, privacy, call, mute, unmute and end.");
    }

    [STAThread] public static int Main(string[] args)
    {
        string source = File.ReadAllText(args[0]);
        string profile = args[1];
        if (Directory.Exists(profile)) throw new InvalidOperationException("Use an unused fixture path.");
        var app = new Application();
        int code = 1;
        _view = new WebView2CompositionControl();
        var window = new Window { Content = _view, Width=420, Height=500, Left=-18000, Top=-18000,
            WindowStartupLocation=WindowStartupLocation.Manual, ShowInTaskbar=false, ShowActivated=false };
        window.Loaded += async delegate {
            try { await Test(source,profile); code = 0; }
            catch(Exception e) { Console.Error.WriteLine(e); }
            finally { _view.Dispose(); window.Close(); }
        };
        app.Run(window);
        return code;
    }
}
