// Focused checks for standalone placement input and malformed reset timestamps.
using System;
using System.Reflection;

internal static class StandaloneChecks
{
    private static readonly BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static object Call(Type type, string name, params object[] args)
    {
        return type.GetMethod(name, All).Invoke(null, args);
    }

    private static void Main(string[] args)
    {
        if (args.Length != 1) throw new ArgumentException("Pass the built BetterMonitor executable path.");
        Assembly app = Assembly.LoadFrom(args[0]);
        Type shell = app.GetType("BetterMonitor.Shell", true);
        Type view = app.GetType("BetterMonitor.MonitorView", true);

        Require(!(bool)Call(shell, "CanDragTaskbar", false, true, true), "A move without a strip-down must not arm a taskbar drag.");
        Require(!(bool)Call(shell, "CanDragTaskbar", true, false, true), "A locked strip must not move.");
        Require(!(bool)Call(shell, "CanDragTaskbar", true, true, false), "A released button must not move the strip.");
        Require((bool)Call(shell, "CanDragTaskbar", true, true, true), "An armed, unlocked drag should be accepted.");
        Require((int)Call(shell, "PhysicalPixelsToDip", 150, (uint)144) == 100, "Physical drag distance must be converted to DIPs at taskbar DPI.");
        Require((int)Call(shell, "PhysicalPixelsToDip", 12, (uint)0) == 12, "Missing DPI must use the 96 DPI fallback.");
        Require((int)Call(shell, "ClampHorizontalOffset", 600) == 500 && (int)Call(shell, "ClampHorizontalOffset", -600) == -500,
                "Taskbar offsets must stay within the existing range.");

        MethodInfo countdown = view.GetMethod("Countdown", All);
        Require((string)countdown.Invoke(null, new object[] { 9999999999999.0 }) == "countdown unknown",
                "An out-of-range Unix timestamp must not throw or produce a countdown.");
        Require((string)countdown.Invoke(null, new object[] { null }) == "countdown unknown",
                "A missing reset timestamp must remain unknown.");
        Require((string)countdown.Invoke(null, new object[] { (double)DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds() }) == "expired",
                "A valid past reset timestamp must remain expired.");
    }
}
