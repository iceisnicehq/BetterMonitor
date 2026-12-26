using System;
using System.Drawing;
using System.IO.MemoryMappedFiles;
using System.Reflection;

internal static class DotBoundsAndNavigation
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static object Call(Type type, string name, params object[] args)
    {
        MethodInfo method = type.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic);
        if (method == null) throw new InvalidOperationException("Missing method " + type.FullName + "." + name);
        return method.Invoke(null, args);
    }

    private static void CheckNavigation(Type panel)
    {
        string[] allowed = {
            "https://chatgpt.com/dots", "https://chatgpt.com/dots/", "https://chatgpt.com/dots/session",
            "https://auth.openai.com/authorize", "https://accounts.google.com/o/oauth2"
        };
        foreach (string url in allowed) Require((bool)Call(panel, "AllowPage", url), "Expected allowed page: " + url);
        string[] denied = {
            "http://chatgpt.com/dots", "https://chatgpt.com.evil.example/dots", "https://chatgpt.com:444/dots",
            "https://user@chatgpt.com/dots", "https://evil.example/", "https://accounts.google.com.evil.example/"
        };
        foreach (string url in denied) Require(!(bool)Call(panel, "AllowPage", url), "Unexpectedly allowed page: " + url);
        string[] dotPages = { "https://chatgpt.com/dots", "https://chatgpt.com/dots/", "https://chatgpt.com/dots/a?b=c" };
        foreach (string url in dotPages) Require((bool)Call(panel, "IsDotPage", url), "Expected Dot page: " + url);
        string[] otherPages = { "https://chatgpt.com/", "https://chatgpt.com/dots-evil", "https://www.chatgpt.com/dots", "https://chatgpt.com:444/dots" };
        foreach (string url in otherPages) Require(!(bool)Call(panel, "IsDotPage", url), "Unexpected Dot page: " + url);
    }

    private static void CheckPlacement(Type panel)
    {
        var work = new Rectangle(0, 0, 1000, 800);
        Rectangle top = (Rectangle)Call(panel, "Placement", new Rectangle(900, 0, 40, 40), work, 1.0, 256);
        Require(top == new Rectangle(586, 47, 414, 256), "Top-edge Dot placement is incorrect: " + top);
        Rectangle bottom = (Rectangle)Call(panel, "Placement", new Rectangle(500, 760, 40, 40), work, 1.0, 256);
        Require(bottom == new Rectangle(313, 497, 414, 256), "Bottom-edge Dot placement is incorrect: " + bottom);
        foreach (double scale in new[] { 1.0, 1.25, 1.5, 2.0 }) {
            var pet = new Rectangle(350,800,1,30);
            Rectangle small = (Rectangle)Call(panel,"BubbleBounds",pet,work,scale,68,36);
            Rectangle reply = (Rectangle)Call(panel,"BubbleBounds",pet,work,scale,304,78);
            Rectangle call = (Rectangle)Call(panel,"BubbleBounds",pet,work,scale,174,46);
            Require(reply.Contains(small) && reply.Contains(call) && small.Bottom == reply.Bottom &&
                    call.Bottom == reply.Bottom && reply.Left + reply.Width/2 == pet.Left, "Bubble lost its pet anchor.");
            var leftDisplay = new Rectangle(-1920,0,1920,1080);
            Rectangle corner = (Rectangle)Call(panel,"BubbleBounds",new Rectangle(-1916,0,1,30),leftDisplay,scale,304,78);
            Require(leftDisplay.Contains(corner) && corner.Top > 30, "Bubble escaped the top taskbar or negative display.");
        }
        Rectangle scaled = (Rectangle)Call(panel, "Placement", new Rectangle(-100, 20, 20, 20), new Rectangle(-200, 0, 500, 400), 1.5, 638);
        Require(scaled == new Rectangle(-200, 0, 500, 400), "Scaled and constrained Dot placement is incorrect: " + scaled);
    }

    private static void CheckSideBounds(Type host)
    {
        var work = new Rectangle(0, 0, 1200, 800);
        Rectangle side = (Rectangle)Call(host, "SideBounds", new Rectangle(0, 0, 300, 240), new Rectangle(700, 500, 80, 60), work, 8);
        Require(side == new Rectangle(392, 320, 300, 240), "Side placement is incorrect: " + side);
        Rectangle above = (Rectangle)Call(host, "SideBounds", new Rectangle(0, 0, 1100, 300), new Rectangle(500, 350, 80, 60), work, 8);
        Require(above == new Rectangle(0, 42, 1100, 300), "Above-Dot fallback placement is incorrect: " + above);
        Rectangle unchanged = (Rectangle)Call(host, "SideBounds", new Rectangle(9, 12, 1100, 300), new Rectangle(500, 250, 80, 60), new Rectangle(0, 0, 1200, 400), 8);
        Require(unchanged == new Rectangle(9, 12, 1100, 300), "Side placement should retain the popup when no fallback fits: " + unchanged);
    }

    private static void CheckProtocol(Type protocol)
    {
        using (MemoryMappedFile map = MemoryMappedFile.CreateNew(null, 64))
        using (MemoryMappedViewAccessor view = map.CreateViewAccessor(0, 64, MemoryMappedFileAccess.ReadWrite)) {
            view.Write(12, -200000); view.Write(16, 200000); view.Write(20, 8192); view.Write(24, 8192);
            Rectangle valid = (Rectangle)Call(protocol, "ReadBounds", view);
            Require(valid == new Rectangle(-200000, 200000, 8192, 8192), "Valid protocol bounds were rejected.");
            int[,] invalid = { { -200001, 0, 1, 1 }, { 0, 200001, 1, 1 }, { 0, 0, 0, 1 }, { 0, 0, 1, 0 }, { 0, 0, 8193, 1 }, { 0, 0, 1, 8193 } };
            for (int i = 0; i < invalid.GetLength(0); i++) {
                view.Write(12, invalid[i, 0]); view.Write(16, invalid[i, 1]);
                view.Write(20, invalid[i, 2]); view.Write(24, invalid[i, 3]);
                Require((Rectangle)Call(protocol, "ReadBounds", view) == Rectangle.Empty, "Invalid protocol bounds were accepted at case " + i);
            }
        }
    }

    public static void Main()
    {
        Assembly app = Assembly.LoadFrom(Environment.GetCommandLineArgs()[1]);
        Type panel = app.GetType("BetterMonitor.DotPanel", true);
        Type host = app.GetType("BetterMonitor.PluginHost", true);
        Type protocol = app.GetType("BetterMonitor.DotProtocol", true);
        CheckNavigation(panel);
        CheckPlacement(panel);
        CheckSideBounds(host);
        CheckProtocol(protocol);
        Console.WriteLine("Dot navigation, placement, side bounds, and protocol checks passed.");
    }
}
