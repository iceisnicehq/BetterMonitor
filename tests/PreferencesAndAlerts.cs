using System;
using System.Collections.Generic;
using System.IO;
using BetterMonitor;

internal static class PreferencesAndAlerts
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static Dictionary<string, object> Frame(object percent)
    {
        return new Dictionary<string, object> {
            { "system", new Dictionary<string, object> { { "ram_pct", percent } } }
        };
    }

    private static void CheckAlertTiming()
    {
        var preferences = new Preferences { AlertHoldSeconds = 10, AlertCooldownMinutes = 2 };
        var counts = new List<string>();
        var now = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
        var engine = new AlertEngine(preferences, (title, body) => counts.Add(body), () => now);
        engine.Observe(Frame(95));
        now = now.AddSeconds(9);
        engine.Observe(Frame(99));
        Require(counts.Count == 0, "Alert fired before the hold time.");
        engine.Observe(Frame(null));
        now = now.AddSeconds(6);
        engine.Observe(Frame(95));
        Require(counts.Count == 0, "A missing reading did not break the hold period.");
        now = now.AddSeconds(10);
        engine.Observe(Frame(96));
        Require(counts.Count == 1, "Expected one RAM alert at sustained 95% or above.");
        preferences.ShowDisk = false;
        engine.UpdatePreferences(preferences);
        now = now.AddMinutes(3);
        engine.Observe(Frame(96));
        Require(counts.Count == 1, "An unrelated preference change rearmed a high reading.");
        engine.Observe(Frame(91));
        engine.Observe(Frame(99));
        now = now.AddSeconds(11);
        engine.Observe(Frame(99));
        Require(counts.Count == 2, "A new episode did not rearm after recovery.");
        engine.Observe(Frame(80));
        engine.Observe(Frame(99));
        now = now.AddSeconds(12);
        engine.Observe(Frame(99));
        Require(counts.Count == 2, "Repeated alert fired within cooldown.");
        preferences.Thresholds["ram"] = 0;
        engine.UpdatePreferences(preferences);
        now = now.AddHours(1);
        engine.Observe(Frame(100));
        Require(counts.Count == 2, "Disabled RAM threshold produced an alert.");
        preferences.Thresholds["ram"] = 70;
        preferences.AlertHoldSeconds = 0;
        preferences.AlertCooldownMinutes = 0;
        engine.UpdatePreferences(preferences);
        engine.Observe(Frame(70));
        Require(counts.Count == 3, "An immediate threshold should fire on the first reading.");
    }

    private static void CheckPersistence()
    {
        var fresh = Preferences.Load();
        Require(fresh.Placement == "tray" && !fresh.ShowStrip, "New settings should start in the tray.");
        Require(fresh.Thresholds["ram"] == 95, "New settings should alert at 95% memory.");
        Require(fresh.PluginGlass && !fresh.PluginShowIdleUsage, "The default popup should use glass and hide idle providers.");
        fresh.PluginGlass = false;
        Require(fresh.PluginTransparencyPercent == 35 && fresh.PluginBlurRadius == 24, "Unexpected glass defaults.");
        fresh.PluginTransparencyPercent = 51;
        fresh.PluginBlurRadius = 0;
        fresh.PluginShowIdleUsage = true;
        fresh.Providers = new string[0];
        fresh.Placement = "floating";
        fresh.LockPosition = false;
        fresh.Thresholds["ram"] = 87;
        fresh.Save();
        var saved = Preferences.Load();
        Require(saved.Providers.Length == 0, "System-only selection must persist.");
        Require(saved.Clone().PluginTransparencyPercent == 51 && saved.Clone().PluginBlurRadius == 0, "Glass settings were lost.");
        Require(!saved.Clone().PluginGlass && saved.Clone().PluginShowIdleUsage, "Popup preferences did not survive loading and cloning.");
        Require(saved.Placement == "floating" && !saved.LockPosition, "Floating position selection did not persist.");
        Require(saved.Thresholds["ram"] == 87, "Custom RAM threshold did not persist.");
    }

    public static void Main()
    {
        string profile = Path.Combine(Path.GetTempPath(), "BetterMonitorTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        Environment.SetEnvironmentVariable("BETTERMONITOR_SETTINGS_DIR", profile);
        try {
            CheckPersistence();
            CheckAlertTiming();
            Console.WriteLine("Settings persistence and alert timing checks passed.");
        } finally {
            Directory.Delete(profile, true);
        }
    }
}
