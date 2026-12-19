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
        Require(fresh.IconPath == "" && fresh.WorkingIconPath == "" && fresh.GlowColor == "#7C3AED", "Unexpected default icon source or color.");
        Require(fresh.GlowIntensity == 80 && fresh.GlowRadius == 4 && fresh.IconSize == 0 && fresh.IconSpeed == 100, "Unexpected default icon appearance.");
        Require(fresh.ShowQuotaRing && !fresh.FollowWindowsAnimations && fresh.IconAutoReload, "Unexpected default icon behavior.");
        fresh.PluginGlass = false;
        Require(fresh.PluginTransparencyPercent == 35 && fresh.PluginBlurRadius == 24, "Unexpected glass defaults.");
        fresh.PluginTransparencyPercent = 51;
        fresh.PluginBlurRadius = 0;
        fresh.PluginShowIdleUsage = true;
        fresh.IconPath = "C:\\icons\\idle.webp";
        fresh.WorkingIconPath = "C:\\icons\\working.gif";
        fresh.GlowColor = "#123ABC"; fresh.GlowIntensity = 27; fresh.GlowRadius = 9;
        fresh.IconSize = 32; fresh.IconSpeed = 150; fresh.ShowActivitySweep = false; fresh.ShowQuotaRing = false;
        fresh.FollowWindowsAnimations = true; fresh.IconAutoReload = false; fresh.Animations = false;
        fresh.Providers = new string[0];
        fresh.Placement = "floating";
        fresh.LockPosition = false;
        fresh.Thresholds["ram"] = 87;
        Require(!fresh.UseSpriteSheet, "Old settings must keep the original source.");
        fresh.UseSpriteSheet = true;
        fresh.Sheet.Path = @"C:\icons\sheet.png";
        fresh.Sheet.StateRows[1] = 4;
        fresh.Sheet.FrameCounts[1] = 6;
        fresh.WorkingMode = WorkingPlayback.Once;
        fresh.WorkingPauseMinutes = 5;
        fresh.PetLayout = PetLayer.RingInFront;
        fresh.PetRingOpacity = 51;
        fresh.Save();
        var saved = Preferences.Load();
        Require(saved.Providers.Length == 0, "System-only selection must persist.");
        Require(saved.Clone().PluginTransparencyPercent == 51 && saved.Clone().PluginBlurRadius == 0, "Glass settings were lost.");
        Require(!saved.Clone().PluginGlass && saved.Clone().PluginShowIdleUsage, "Popup preferences did not survive loading and cloning.");
        Require(saved.Placement == "floating" && !saved.LockPosition, "Floating position selection did not persist.");
        Require(saved.Thresholds["ram"] == 87, "Custom RAM threshold did not persist.");
        var icon = saved.Clone();
        Require(icon.PetLayout == PetLayer.RingInFront && icon.PetRingOpacity == 51, "Layer settings lost.");
        Require(icon.WorkingMode == WorkingPlayback.Once && icon.WorkingPauseMinutes == 5, "Working playback lost.");
        Require(icon.UseSpriteSheet && icon.Sheet.Path == fresh.Sheet.Path &&
            icon.Sheet.StateRows[1] == 4 && icon.Sheet.FrameCounts[1] == 6, "Sprite settings lost.");
        icon.Sheet.StateRows[1] = 2;
        Require(saved.Sheet.StateRows[1] == 4, "Editing a draft changed the live sheet.");
        Require(icon.IconPath == fresh.IconPath && icon.WorkingIconPath == fresh.WorkingIconPath && icon.GlowColor == "#123ABC", "Icon paths or color were lost.");
        Require(icon.GlowIntensity == 27 && icon.GlowRadius == 9 && icon.IconSize == 32 && icon.IconSpeed == 150, "Icon appearance was lost.");
        Require(!icon.ShowActivitySweep && !icon.ShowQuotaRing && icon.FollowWindowsAnimations && !icon.IconAutoReload && !icon.Animations, "Icon behavior was lost.");
    }

    private static void CheckIconMigrationAndBounds()
    {
        File.WriteAllText(Path.Combine(Preferences.SettingsDirectory, "settings.json"), "{\"Placement\":\"tray\",\"Animations\":false}");
        var migrated = Preferences.Load();
        Require(migrated.PetLayout == PetLayer.Depth && migrated.PetRingOpacity == 68, "Missing default pet layer.");
        Require(migrated.WorkingMode == WorkingPlayback.Timed && migrated.WorkingPauseMinutes == 3, "Missing quiet playback defaults.");
        Require(!migrated.Animations && migrated.IconPath == "" && migrated.WorkingIconPath == "", "Legacy settings did not migrate.");
        Require(migrated.ShowActivitySweep && migrated.GlowColor == "#7C3AED" && migrated.IconSpeed == 100 && migrated.IconAutoReload, "Legacy icon defaults were lost.");
        migrated.GlowColor = "invalid"; migrated.GlowIntensity = 130; migrated.GlowRadius = 0;
        migrated.IconSize = 90; migrated.IconSpeed = 1; migrated.IconPath = "  icon.png  ";
        migrated.Validate();
        Require(migrated.ShowActivitySweep && migrated.GlowColor == "#7C3AED" && migrated.GlowIntensity == 100 && migrated.GlowRadius == 1, "Icon glow bounds were not applied.");
        Require(migrated.IconSize == 64 && migrated.IconSpeed == 25 && migrated.IconPath == "icon.png", "Icon size, speed or path bounds were not applied.");
        migrated.IconSize = 0; migrated.Validate();
        Require(migrated.IconSize == 0, "Automatic icon sizing was lost.");
    }

    public static void Main()
    {
        string profile = Path.Combine(Path.GetTempPath(), "BetterMonitorTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        Environment.SetEnvironmentVariable("BETTERMONITOR_SETTINGS_DIR", profile);
        try {
            CheckPersistence();
            CheckIconMigrationAndBounds();
            CheckAlertTiming();
            Console.WriteLine("Settings persistence and alert timing checks passed.");
        } finally {
            Directory.Delete(profile, true);
        }
    }
}
