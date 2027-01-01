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
        Require(!fresh.DotExpanded && fresh.DotUseAvatar && fresh.DotShortcut && fresh.DotReplyPreview && fresh.DotBlurRadius == 44 && fresh.DotTransparencyPercent == 26, "Unexpected default Dot options.");
        Require(!fresh.ShowResetNews, "The public reset service must be opt-in.");
        Require(fresh.NotifyResetAnnouncements, "The reset announcement pill should be on by default.");
        Require(fresh.DotWarmOnHover && fresh.DotIdleSaver && !fresh.DotAlwaysReady && fresh.DotKeepReadySeconds == 15, "Unexpected Dot session defaults.");
        Require(fresh.CompactTrayTip, "Compact tray tooltip should default on.");
        Require(fresh.HardwareHover && fresh.RecoverSensorErrors && fresh.HardwareTraffic && fresh.HardwareTemperatures && fresh.HardwareBars, "Unexpected hardware defaults.");
        Require(fresh.Thresholds["ram"] == 95, "New settings should alert at 95% memory.");
        Require(fresh.PluginGlass && !fresh.PluginShowIdleUsage, "The default popup should use glass and hide idle providers.");
        Require(fresh.GlassEdgeBrightness == 60, "Glass edge brightness should default to 60%.");
        Require(fresh.IconPath == "" && fresh.WorkingIconPath == "" && fresh.GlowColor == "#7C3AED", "Unexpected default icon source or color.");
        Require(fresh.GlowIntensity == 80 && fresh.GlowRadius == 4 && fresh.IconSize == 0 && fresh.IconSpeed == 100, "Unexpected default icon appearance.");
        Require(fresh.ShowQuotaRing && !fresh.FollowWindowsAnimations && fresh.IconAutoReload, "Unexpected default icon behavior.");
        fresh.PluginGlass = false;
        Require(fresh.PluginTransparencyPercent == 35 && fresh.PluginBlurRadius == 24, "Unexpected glass defaults.");
        fresh.PluginTransparencyPercent = 51;
        fresh.PluginBlurRadius = 0;
        fresh.GlassEdgeBrightness = 0;
        fresh.PluginShowIdleUsage = true;
        fresh.IconPath = "C:\\icons\\idle.webp";
        fresh.WorkingIconPath = "C:\\icons\\working.gif";
        fresh.GlowColor = "#123ABC"; fresh.GlowIntensity = 27; fresh.GlowRadius = 9;
        fresh.IconSize = 32; fresh.IconSpeed = 150; fresh.ShowActivitySweep = false; fresh.ShowQuotaRing = false;
        fresh.FollowWindowsAnimations = true; fresh.IconAutoReload = false; fresh.Animations = false;
        fresh.Providers = new string[0];
        fresh.Placement = "floating";
        fresh.DotExpanded = true; fresh.DotUseAvatar = false; fresh.DotShortcut = false; fresh.DotReplyPreview = false;
        fresh.ShowResetNews = true;
        fresh.NotifyResetAnnouncements = false;
        fresh.CompactTrayTip = false;
        fresh.HardwareHover = fresh.HardwareBars = fresh.HardwareTemperatures = fresh.HardwareTraffic = false;
        fresh.RecoverSensorErrors = false;
        fresh.DotWarmOnHover = false; fresh.DotIdleSaver = false; fresh.DotAlwaysReady = true; fresh.DotKeepReadySeconds = 300;
        fresh.DotBlurRadius = 37; fresh.DotTransparencyPercent = 20;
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
        fresh.LowQuotaPercent = 27; fresh.NotifyLowQuota = false;
        fresh.WorkingGifs = new[] { "one.gif", "two.gif" };
        fresh.IdleGifs = new[] { "wait.gif" };
        fresh.ShuffleWorking = false;
        fresh.Save();
        var saved = Preferences.Load();
        Require(saved.Providers.Length == 0, "System-only selection must persist.");
        Require(saved.Clone().PluginTransparencyPercent == 51 && saved.Clone().PluginBlurRadius == 0, "Glass settings were lost.");
        Require(saved.GlassEdgeBrightness == 0 && saved.Clone().GlassEdgeBrightness == 0, "An explicit zero glass edge brightness should persist and clone.");
        Require(!saved.Clone().PluginGlass && saved.Clone().PluginShowIdleUsage, "Popup preferences did not survive loading and cloning.");
        Require(saved.Placement == "floating" && !saved.LockPosition, "Floating position selection did not persist.");
        Require(saved.ShowResetNews && saved.Clone().ShowResetNews, "The reset feed switch did not persist.");
        Require(!saved.NotifyResetAnnouncements && !saved.Clone().NotifyResetAnnouncements, "The reset announcement pill setting did not persist and clone.");
        Require(!saved.CompactTrayTip && !saved.Clone().CompactTrayTip, "Tray tooltip option did not persist.");
        Require(!saved.HardwareHover && !saved.HardwareBars && !saved.HardwareTemperatures && !saved.HardwareTraffic, "Hardware controls did not persist.");
        Require(!saved.RecoverSensorErrors && !saved.Clone().RecoverSensorErrors, "Sensor recovery setting did not persist and clone.");
        Require(!saved.DotWarmOnHover && !saved.DotIdleSaver && saved.DotAlwaysReady && saved.DotKeepReadySeconds==300, "Conversation loading did not persist.");
        Require(!saved.Clone().DotIdleSaver && saved.Clone().DotAlwaysReady && saved.Clone().DotKeepReadySeconds==300, "Conversation loading did not clone.");
        Require(saved.DotExpanded && !saved.DotUseAvatar && !saved.DotShortcut && !saved.DotReplyPreview && saved.DotBlurRadius == 37 && saved.DotTransparencyPercent == 20, "Dot options did not persist.");
        Require(saved.Thresholds["ram"] == 87, "Custom RAM threshold did not persist.");
        var icon = saved.Clone();
        Require(icon.WorkingGifs.Length == 2 && icon.IdleGifs[0] == "wait.gif" && !icon.ShuffleWorking && icon.ShuffleIdle, "GIF list settings lost.");
        icon.WorkingGifs[0] = "edited.gif";
        Require(saved.WorkingGifs[0] == "one.gif", "GIF list draft isolation");
        Require(icon.LowQuotaPercent == 27 && !icon.NotifyLowQuota, "Quota settings lost.");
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
        Require(migrated.GlassEdgeBrightness == 60, "Legacy settings should receive the glass edge brightness default.");
        Require(!migrated.ShowResetNews, "Legacy installations must not start contacting a third-party feed.");
        Require(migrated.NotifyResetAnnouncements, "Legacy settings should receive the reset announcement pill default.");
        Require(migrated.CompactTrayTip && migrated.HardwareHover && migrated.RecoverSensorErrors && migrated.HardwareTemperatures && migrated.DotWarmOnHover && migrated.DotIdleSaver && !migrated.DotAlwaysReady && migrated.DotKeepReadySeconds==15, "Legacy settings should pick up conversation loading defaults.");
        Require(!migrated.DotExpanded && migrated.DotUseAvatar && migrated.DotShortcut && migrated.DotReplyPreview && migrated.DotBlurRadius == 44 && migrated.DotTransparencyPercent == 26, "Missing Dot option defaults were not applied to legacy settings.");
        Require(migrated.LowQuotaPercent == 15 && migrated.NotifyLowQuota, "Missing default quota warning.");
        Require(migrated.PetLayout == PetLayer.Depth && migrated.PetRingOpacity == 68, "Missing default pet layer.");
        Require(migrated.WorkingMode == WorkingPlayback.Timed && migrated.WorkingPauseMinutes == 3, "Missing quiet playback defaults.");
        Require(!migrated.Animations && migrated.IconPath == "" && migrated.WorkingIconPath == "", "Legacy settings did not migrate.");
        Require(migrated.ShowActivitySweep && migrated.GlowColor == "#7C3AED" && migrated.IconSpeed == 100 && migrated.IconAutoReload, "Legacy icon defaults were lost.");
        migrated.GlowColor = "invalid"; migrated.GlowIntensity = 130; migrated.GlowRadius = 0;
        migrated.GlassEdgeBrightness = -1;
        migrated.IconSize = 90; migrated.IconSpeed = 1; migrated.IconPath = "  icon.png  ";
        migrated.Validate();
        Require(migrated.ShowActivitySweep && migrated.GlowColor == "#7C3AED" && migrated.GlowIntensity == 100 && migrated.GlowRadius == 1, "Icon glow bounds were not applied.");
        Require(migrated.GlassEdgeBrightness == 0, "Glass edge brightness lower bound was not applied.");
        migrated.GlassEdgeBrightness = 101; migrated.Validate();
        Require(migrated.GlassEdgeBrightness == 100, "Glass edge brightness upper bound was not applied.");
        Require(migrated.IconSize == 64 && migrated.IconSpeed == 25 && migrated.IconPath == "icon.png", "Icon size, speed or path bounds were not applied.");
        migrated.IconSize = 0; migrated.Validate();
        Require(migrated.IconSize == 0, "Automatic icon sizing was lost.");
        File.WriteAllText(Path.Combine(Preferences.SettingsDirectory, "settings.json"), "{\"NotifyResetAnnouncements\":false}");
        Require(!Preferences.Load().NotifyResetAnnouncements, "An explicit off value should survive legacy loading.");
    }

    private static void CheckQuotaAlerts()
    {
        var gate = new QuotaAlertGate();
        var prefs = new Preferences { LowQuotaPercent = 27 };
        const long now = 1800000000, reset = now + 3600;
        Require(!gate.Due(prefs, 28, reset, now), "Premature warning.");
        Require(!gate.Due(prefs, -1, reset, now) && !gate.Due(prefs, 0, 0, now) &&
            !gate.Due(prefs, 0, now, now), "Unknown or expired allowance alerted.");
        prefs.NotifyLowQuota = false;
        Require(!gate.Due(prefs, 1, reset, now), "Disabled notification fired.");
        prefs.NotifyLowQuota = true;
        Require(gate.Due(prefs, 27, reset, now) && gate.Due(prefs, 20, reset, now), "Missed threshold or skipped reading.");
        gate.Record(reset);
        Require(!gate.Due(prefs, 0, reset, now), "Repeated alert.");
        var restarted = new QuotaAlertGate();
        Require(!restarted.Due(prefs, 14, reset + 1, now + 1), "Repeated after restart.");
        Require(restarted.Due(prefs, 22, reset + 3600, reset + 1), "Next reset did not rearm.");
        prefs.LowQuotaPercent = -1; prefs.Validate();
        Require(prefs.LowQuotaPercent == 1, "Invalid minimum threshold.");
        prefs.LowQuotaPercent = 101; prefs.Validate();
        Require(prefs.LowQuotaPercent == 99, "Invalid maximum threshold.");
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
            CheckQuotaAlerts();
            Console.WriteLine("Settings persistence and alert timing checks passed.");
        } finally {
            Directory.Delete(profile, true);
        }
    }
}
