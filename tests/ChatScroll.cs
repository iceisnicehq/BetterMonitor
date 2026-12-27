using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml;
using BetterMonitor;

internal static class ChatScroll
{
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); ++i) {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T) yield return (T)child;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static void Layout(AgentPopover view, double height)
    {
        view.Measure(new Size(view.Width, height));
        view.Arrange(new Rect(view.DesiredSize));
        view.UpdateLayout();
        view.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate {}));
        view.UpdateLayout();
    }

    private static void Require(bool ok, string error)
    {
        if (!ok) throw new InvalidOperationException(error);
    }

    private static void Save(AgentPopover view, string path)
    {
        var image = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth), (int)Math.Ceiling(view.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        image.Render(view);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using (var stream = File.Create(path)) png.Save(stream);
    }

    [STAThread]
    public static void Main(string[] args)
    {
        System.Threading.Thread.CurrentThread.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("en-US");
        var svg = new XmlDocument();
        svg.Load("assets/codex.svg");
        var view = new AgentPopover(svg.GetElementsByTagName("path")[0].Attributes["d"].Value);
        var titles = new[] { "Review Windows taskbar layout", "Hegel", "Plato", "James", "Check quota resets",
            "Compare sensor readings", "McClintock", "Update the release notes", "Darwin", "Verify font scaling",
            "Check display settings", "Test the last visible row" };
        var rows = titles.Select(t => new Dictionary<string, object> {
            {"title", t}, {"model", "gpt-6.2-sol"}, {"effort", "medium"}
        }).ToList();
        var codex = new Dictionary<string, object> {
            {"plan", "Plus"}, {"agents", rows}, {"cost_today_usd", 1.42},
            {"agents_today", 37}, {"used_today_pct", 4},
            {"primary", new Dictionary<string, object> {{"used_pct", 15}, {"window_minutes", 10080},
                {"reset_at", DateTimeOffset.UtcNow.AddDays(6).ToUnixTimeSeconds()}}},
            {"history", new object[] {new {remaining=90}, new {remaining=85}}}
        };
        var frame = new Dictionary<string, object> {{"codex", codex}};
        view.Update(frame);
        Layout(view, 500);
        var scroll = Descendants<ScrollViewer>(view).Single();
        var labels = Descendants<TextBlock>(view).ToList();
        var header = labels.Single(t => t.Text == "Active chats");
        var quota = labels.Single(t => t.Text == "Allowance");
        var today = labels.Single(t => t.Text == "Agents run today");
        var used = labels.Single(t => t.Text == "4% used today");
        Require(labels.Any(t => t.Text == "37"), "Daily count is missing.");
        Require(!labels.Any(t => t.Text == "Usage history" || t.Text.Contains("$")), "History or cost is still present.");
        Require(!scroll.CanContentScroll && scroll.ScrollableHeight > 0, "Expected a pixel-scrolled chat list.");
        var thumb = Descendants<Thumb>(scroll).Single(t => t.IsVisible || t.ActualWidth > 0);
        Require(thumb.ActualWidth <= 8 && thumb.ActualWidth > 0, "The thumb must stay narrow.");
        if (args.Length != 0) Save(view, args[0] + "-top.png");
        // A public reset belongs with allowance. It must remain accessible
        // when there are two quota windows and twelve live chats.
        const BindingFlags flags=BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        var noticeType=typeof(AgentPopover).Assembly.GetType("BetterMonitor.ResetNotice",true);
        string raw=@"{""updated_at"":""2026-12-27T10:00:00Z"",""official_signal"":{
            ""signal_type"":""promise"",""url"":""https://x.com/thsottiaux/status/1234567890123456789"",
            ""at"":""2026-12-27T01:00:00Z"",""summary"":""Tomorrow by 4pm PST""}}";
        var notice=noticeType.GetMethod("Parse",flags).Invoke(null,new object[]{raw,new DateTimeOffset(2026,12,27,10,0,0,TimeSpan.Zero)});
        view.ApplyPreferences(new Preferences { ShowResetNews=true });
        typeof(AgentPopover).GetMethod("SetResetNotice",flags).Invoke(view,new object[]{notice});
        Layout(view,500);
        var announcement=Descendants<TextBlock>(view).Single(t=>t.Text.StartsWith("By "));
        Require(Descendants<TextBlock>(view).Any(t=>t.Text=="Expected reset"),"Missing separate reset heading.");
        if (args.Length != 0) Save(view,args[0]+"-news.png");
        foreach (int height in new[] {500, 380}) {
            if (height == 380) {
                codex["secondary"] = new Dictionary<string, object> {{"used_pct", 32}, {"window_minutes", 300},
                    {"reset_at", DateTimeOffset.UtcNow.AddHours(3).ToUnixTimeSeconds()}};
                view.Update(frame);
            }
            Layout(view, height);
            var fixedLabels = new[] {quota, header, today, used, announcement};
            var positions = fixedLabels.Select(t => t.TranslatePoint(new Point(), view).Y).ToArray();
            Require(fixedLabels.All(t => t.TranslatePoint(new Point(), view).Y + t.ActualHeight <= height + 1), "A fixed label is clipped.");
            for (int i = 0; i < 12; ++i) {
                var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120) {
                    RoutedEvent = Mouse.PreviewMouseWheelEvent
                };
                scroll.RaiseEvent(wheel);
                if (!wheel.Handled) {
                    wheel.RoutedEvent = Mouse.MouseWheelEvent;
                    scroll.RaiseEvent(wheel);
                }
                Layout(view, height);
                Require(Descendants<TextBlock>(scroll).Any(t => {
                    var y = t.TranslatePoint(new Point(), scroll).Y;
                    return titles.Contains(t.Text) && y >= 0 && y + t.ActualHeight <= scroll.ActualHeight + 1;
                }), "Blank chat viewport after scrolling.");
                Require(positions.SequenceEqual(fixedLabels.Select(t => t.TranslatePoint(new Point(), view).Y)), "A fixed label moved.");
            }
            var last = Descendants<TextBlock>(scroll).Single(t => t.Text == titles.Last());
            double yLast = last.TranslatePoint(new Point(), scroll).Y;
            Require(yLast >= 0 && yLast + last.ActualHeight <= scroll.ActualHeight + 1, "Last chat unreachable.");
            if (height == 500 && args.Length != 0) Save(view, args[0] + "-bottom.png");
            view.Update(frame);
            Layout(view, height);
            Require(scroll.VerticalOffset > 0, "Refresh reset the list.");
            scroll.ScrollToTop();
            Layout(view, height);
        }
        scroll.ScrollToEnd();
        Layout(view, 500);
        rows.RemoveRange(1, rows.Count - 1);
        view.Update(frame);
        Layout(view, 500);
        Require(scroll.VerticalOffset == 0 && scroll.ScrollableHeight == 0, "Stale offset after list shrank.");
        Console.WriteLine("12-chat scrolling, pinned content, final row, narrow thumb, live refresh and shrink passed.");
    }
}
