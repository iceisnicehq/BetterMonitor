// User settings and atomic persistence for BetterMonitor.
using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace BetterMonitor
{
    public sealed class SpriteLayout
    {
        public string Path { get; set; }
        public int Columns { get; set; }
        public int Rows { get; set; }
        // One-based row numbers. Zero selects idle, or all columns for a frame count.
        public int[] StateRows { get; set; }
        public int[] FrameCounts { get; set; }

        public SpriteLayout()
        {
            Path = ""; Columns = 8; Rows = 9;
            StateRows = new[] { 1, 0, 0, 0, 0 };
            FrameCounts = new int[5];
        }
        public SpriteLayout Clone()
        {
            return new SpriteLayout {
                Path = Path ?? "", Columns = Columns, Rows = Rows,
                StateRows = StateRows == null ? null : (int[])StateRows.Clone(),
                FrameCounts = FrameCounts == null ? null : (int[])FrameCounts.Clone()
            };
        }
        public void Normalize()
        {
            Path = (Path ?? "").Trim();
            Columns = Math.Max(1, Math.Min(60, Columns));
            Rows = Math.Max(1, Math.Min(60, Rows));
            if (StateRows == null || StateRows.Length != 5) StateRows = new int[5];
            if (FrameCounts == null || FrameCounts.Length != 5) FrameCounts = new int[5];
            for (int i = 0; i < 5; i++) {
                if (StateRows[i] < 1 || StateRows[i] > Rows) StateRows[i] = i == 0 ? 1 : 0;
                if (FrameCounts[i] < 1 || FrameCounts[i] > Columns) FrameCounts[i] = 0;
            }
        }
    }

    public enum PetLayer { Depth = 1, RingInFront, FitInside, PetInFront }
    public enum WorkingPlayback { Timed, Once, Off, Loop }

    public sealed class Preferences
    {
        public bool ShowStrip { get; set; }
        public bool LockPosition { get; set; }
        public bool HoverDetails { get; set; }
        public bool DotWarmOnHover { get; set; }
        public bool DotIdleSaver { get; set; }
        public bool DotAlwaysReady { get; set; }
        public int DotKeepReadySeconds { get; set; }
        public bool DotExpanded { get; set; }
        public bool DotUseAvatar { get; set; }
        public int DotTransparencyPercent { get; set; }
        public int DotBlurRadius { get; set; }
        public bool DotReplyPreview { get; set; }
        public bool DotShortcut { get; set; }
        public bool Animations { get; set; }
        public bool UseSpriteSheet { get; set; }
        public SpriteLayout Sheet { get; set; }
        public string IconPath { get; set; }
        public string[] IdleGifs { get; set; }
        public string[] WorkingGifs { get; set; }
        public bool ShuffleIdle { get; set; }
        public bool ShuffleWorking { get; set; }
        public string WorkingIconPath { get; set; }
        public string GlowColor { get; set; }
        public int GlowIntensity { get; set; }
        public int IconSize { get; set; }
        public WorkingPlayback WorkingMode { get; set; }
        public int WorkingPauseMinutes { get; set; }
        public int IconSpeed { get; set; }
        public int GlowRadius { get; set; }
        public bool ShowActivitySweep { get; set; }
        public PetLayer PetLayout { get; set; }
        public int PetRingOpacity { get; set; }
        public int LowQuotaPercent { get; set; }
        public bool NotifyLowQuota { get; set; }
        public bool ShowQuotaRing { get; set; }
        public bool FollowWindowsAnimations { get; set; }
        public bool IconAutoReload { get; set; }
        public bool HardwareHover { get; set; }
        public bool RecoverSensorErrors { get; set; }
        public bool CompactTrayTip { get; set; }
        public bool HardwareTraffic { get; set; }
        public bool HardwareTemperatures { get; set; }
        public bool HardwareBars { get; set; }
        public bool PluginGlass { get; set; }
        public int GlassEdgeBrightness { get; set; }
        public bool RefreshCodexLimits { get; set; }
        // Public tracker access is independent of the signed-in Codex quota reader.
        public bool ShowResetNews { get; set; }
        public bool NotifyResetAnnouncements { get; set; }
        public int PluginTransparencyPercent { get; set; }
        public int PluginBlurRadius { get; set; }
        public bool PluginShowIdleUsage { get; set; }
        public bool ShowNetwork { get; set; }
        public bool ShowCpu { get; set; }
        public bool ShowRam { get; set; }
        public bool ShowGpu { get; set; }
        public bool ShowDisk { get; set; }
        public bool ShowAgents { get; set; }
        public bool ShowGraph { get; set; }
        public bool ShowCost { get; set; }
        public int StripScalePercent { get; set; }
        public string Placement { get; set; }
        public string[] Providers { get; set; }
        public Dictionary<string, string> Roots { get; set; }
        public int IntervalMs { get; set; }
        public int HoverDelayMs { get; set; }
        public int PluginAgentPadding { get; set; }
        public int PluginAgentGap { get; set; }
        public int PluginFontSizePt { get; set; }
        public int AlertHoldSeconds { get; set; }
        public int AlertCooldownMinutes { get; set; }
        public Dictionary<string, int> Thresholds { get; set; }

        public Preferences()
        {
            CompactTrayTip = HardwareHover = RecoverSensorErrors = HardwareTraffic = HardwareTemperatures = HardwareBars = true;
            DotWarmOnHover = true; DotIdleSaver = true; DotAlwaysReady = false; DotKeepReadySeconds = 15;
            DotUseAvatar = true; DotShortcut = true; DotReplyPreview = true;
            LockPosition = true; HoverDetails = false; Animations = true; PluginGlass = true;
            Sheet = new SpriteLayout();
            IdleGifs = new string[0]; WorkingGifs = new string[0];
            ShuffleIdle = true; ShuffleWorking = true;
            IconPath = ""; WorkingIconPath = ""; GlowColor = "#7C3AED";
            WorkingMode = WorkingPlayback.Timed; WorkingPauseMinutes = 3;
            GlowIntensity = 80; IconSize = 0; IconSpeed = 100; GlowRadius = 4;
            LowQuotaPercent = 15; NotifyLowQuota = true;
            PetLayout = PetLayer.Depth; PetRingOpacity = 68;
            ShowActivitySweep = true; ShowQuotaRing = true; FollowWindowsAnimations = false; IconAutoReload = true;
            DotTransparencyPercent = 26; DotBlurRadius = 44;
            PluginTransparencyPercent = 35;
            PluginBlurRadius = 24;
            GlassEdgeBrightness = 60;
            RefreshCodexLimits = true;
            NotifyResetAnnouncements = true;
            ShowNetwork = true; ShowCpu = true; ShowRam = true; ShowGpu = true;
            ShowDisk = true; ShowAgents = true; ShowGraph = true; ShowCost = true;
            StripScalePercent = 100;
            Placement = "tray";
            Providers = new[] { "codex" };
            Roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            IntervalMs = 5000; HoverDelayMs = 350; AlertHoldSeconds = 10; AlertCooldownMinutes = 15;
            PluginAgentPadding = 4; PluginAgentGap = 4; PluginFontSizePt = 0;
            Thresholds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            { { "ram", 95 }, { "cpu", 0 }, { "gpu", 0 }, { "disk", 0 } };
        }

        public Preferences Clone()
        {
            return new Preferences {
                DotWarmOnHover = DotWarmOnHover, DotIdleSaver = DotIdleSaver, DotAlwaysReady = DotAlwaysReady, DotKeepReadySeconds = DotKeepReadySeconds,
                DotExpanded = DotExpanded, DotUseAvatar = DotUseAvatar, DotShortcut = DotShortcut, DotReplyPreview = DotReplyPreview,
                ShowStrip = ShowStrip, LockPosition = LockPosition, HoverDetails = HoverDetails, Animations = Animations,
                UseSpriteSheet = UseSpriteSheet, Sheet = (Sheet ?? new SpriteLayout()).Clone(),
                IdleGifs = (string[])(IdleGifs ?? new string[0]).Clone(),
                WorkingGifs = (string[])(WorkingGifs ?? new string[0]).Clone(),
                ShuffleIdle = ShuffleIdle, ShuffleWorking = ShuffleWorking,
                IconPath = IconPath, WorkingIconPath = WorkingIconPath, GlowColor = GlowColor,
                WorkingMode = WorkingMode, WorkingPauseMinutes = WorkingPauseMinutes,
                GlowIntensity = GlowIntensity, IconSize = IconSize, IconSpeed = IconSpeed, GlowRadius = GlowRadius,
                LowQuotaPercent = LowQuotaPercent, NotifyLowQuota = NotifyLowQuota,
                PetLayout = PetLayout, PetRingOpacity = PetRingOpacity,
                ShowActivitySweep = ShowActivitySweep, ShowQuotaRing = ShowQuotaRing, FollowWindowsAnimations = FollowWindowsAnimations, IconAutoReload = IconAutoReload,
                CompactTrayTip = CompactTrayTip, HardwareHover = HardwareHover, RecoverSensorErrors = RecoverSensorErrors, HardwareTraffic = HardwareTraffic,
                HardwareTemperatures = HardwareTemperatures, HardwareBars = HardwareBars,
                PluginGlass = PluginGlass, GlassEdgeBrightness = GlassEdgeBrightness, PluginShowIdleUsage = PluginShowIdleUsage,
                DotTransparencyPercent = DotTransparencyPercent, DotBlurRadius = DotBlurRadius,
                PluginTransparencyPercent = PluginTransparencyPercent, PluginBlurRadius = PluginBlurRadius,
                RefreshCodexLimits = RefreshCodexLimits, ShowResetNews = ShowResetNews,
                NotifyResetAnnouncements = NotifyResetAnnouncements,
                ShowNetwork = ShowNetwork, ShowCpu = ShowCpu, ShowRam = ShowRam, ShowGpu = ShowGpu,
                ShowDisk = ShowDisk, ShowAgents = ShowAgents, ShowGraph = ShowGraph, ShowCost = ShowCost,
                StripScalePercent = StripScalePercent,
                Placement = Placement, Providers = Providers == null ? new string[0] : (string[])Providers.Clone(),
                Roots = Roots == null ? new Dictionary<string, string>() : new Dictionary<string, string>(Roots, StringComparer.OrdinalIgnoreCase),
                IntervalMs = IntervalMs, HoverDelayMs = HoverDelayMs, AlertHoldSeconds = AlertHoldSeconds,
                PluginAgentPadding = PluginAgentPadding, PluginAgentGap = PluginAgentGap, PluginFontSizePt = PluginFontSizePt,
                AlertCooldownMinutes = AlertCooldownMinutes,
                Thresholds = Thresholds == null ? new Dictionary<string, int>() : new Dictionary<string, int>(Thresholds, StringComparer.OrdinalIgnoreCase)
            };
        }

        public static string SettingsDirectory
        {
            get {
                string overridePath = Environment.GetEnvironmentVariable("BETTERMONITOR_SETTINGS_DIR");
                return String.IsNullOrWhiteSpace(overridePath)
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BetterMonitor")
                    : Path.GetFullPath(overridePath);
            }
        }

        public static Preferences Load()
        {
            Preferences value = new Preferences();
            string path = Path.Combine(SettingsDirectory, "settings.json");
            try {
                var serializer = new JavaScriptSerializer();
                Preferences disk = serializer.Deserialize<Preferences>(File.ReadAllText(path));
                if (disk != null) value = disk;
            } catch { }
            value.Validate();
            return value;
        }

        public void Save()
        {
            Validate();
            string dir = SettingsDirectory;
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "settings.json"), temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, new JavaScriptSerializer().Serialize(this));
            try {
                if (File.Exists(path)) File.Replace(temp, path, null, true);
                else File.Move(temp, path);
            } finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        public void Validate()
        {
            if (Sheet == null) Sheet = new SpriteLayout();
            Sheet.Normalize();
            if (IdleGifs == null) IdleGifs = new string[0];
            if (WorkingGifs == null) WorkingGifs = new string[0];
            IconPath = (IconPath ?? "").Trim();
            WorkingIconPath = (WorkingIconPath ?? "").Trim();
            GlowColor = (GlowColor ?? "").Trim();
            if (!IsValidGlowColor(GlowColor)) GlowColor = "#7C3AED";
            GlowIntensity = Math.Max(0, Math.Min(100, GlowIntensity));
            IconSize = IconSize == 0 ? 0 : Math.Max(12, Math.Min(64, IconSize));
            LowQuotaPercent = Math.Max(1, Math.Min(99, LowQuotaPercent));
            if (!Enum.IsDefined(typeof(PetLayer), PetLayout)) PetLayout = PetLayer.Depth;
            PetRingOpacity = Math.Max(10, Math.Min(100, PetRingOpacity));
            if (!Enum.IsDefined(typeof(WorkingPlayback), WorkingMode)) WorkingMode = WorkingPlayback.Timed;
            WorkingPauseMinutes = Math.Max(1, Math.Min(5, WorkingPauseMinutes));
            IconSpeed = Math.Max(25, Math.Min(200, IconSpeed));
            GlowRadius = Math.Max(1, Math.Min(12, GlowRadius));
            string p = (Placement ?? "").Trim().ToLowerInvariant();
            Placement = p == "taskbar" || p == "floating" ? p : "tray";
            ShowStrip = Placement != "tray";
            if (Providers == null) Providers = new string[0];
            var allowed = new HashSet<string>(new[] { "codex", "claude", "copilot", "cursor", "opencode" }, StringComparer.OrdinalIgnoreCase);
            var unique = new List<string>();
            foreach (string provider in Providers) if (!String.IsNullOrWhiteSpace(provider) && allowed.Contains(provider) && !unique.Contains(provider.ToLowerInvariant())) unique.Add(provider.ToLowerInvariant());
            Providers = unique.ToArray();
            if (Roots == null) Roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (Thresholds == null) Thresholds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            string[] keys = { "ram", "cpu", "gpu", "disk" };
            foreach (string key in keys) {
                int threshold;
                if (!Thresholds.TryGetValue(key, out threshold)) threshold = key == "ram" ? 95 : 0;
                Thresholds[key] = Math.Max(0, Math.Min(100, threshold));
            }
            IntervalMs = Math.Max(1000, Math.Min(10000, IntervalMs == 0 ? 5000 : IntervalMs));
            HoverDelayMs = Math.Max(0, Math.Min(5000, HoverDelayMs));
            PluginAgentPadding = Math.Max(0, Math.Min(24, PluginAgentPadding));
            DotKeepReadySeconds = Math.Max(5,Math.Min(300,DotKeepReadySeconds));
            DotTransparencyPercent = Math.Max(0, Math.Min(85, DotTransparencyPercent));
            DotBlurRadius = Math.Max(0, Math.Min(60, DotBlurRadius));
            PluginTransparencyPercent = Math.Max(0, Math.Min(85, PluginTransparencyPercent));
            PluginBlurRadius = Math.Max(0, Math.Min(60, PluginBlurRadius));
            GlassEdgeBrightness = Math.Max(0, Math.Min(100, GlassEdgeBrightness));
            PluginAgentGap = Math.Max(0, Math.Min(24, PluginAgentGap));
            PluginFontSizePt = Math.Max(0, Math.Min(24, PluginFontSizePt));
            StripScalePercent = Math.Max(80, Math.Min(150, StripScalePercent == 0 ? 100 : StripScalePercent));
            AlertHoldSeconds = Math.Max(0, Math.Min(3600, AlertHoldSeconds));
            AlertCooldownMinutes = Math.Max(0, Math.Min(1440, AlertCooldownMinutes));
        }

        internal static bool IsValidGlowColor(string value)
        {
            if (value == null || value.Length != 7 || value[0] != '#') return false;
            for (int i = 1; i < value.Length; i++) if (!Uri.IsHexDigit(value[i])) return false;
            return true;
        }
    }
}
