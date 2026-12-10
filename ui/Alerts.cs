using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Forms;

namespace BetterMonitor
{
    internal sealed class Alerts
    {
        private readonly NotifyIcon _icon;
        private readonly AlertEngine _engine;
        public Alerts(NotifyIcon icon, Preferences preferences)
        {
            _icon = icon;
            _engine = new AlertEngine(preferences, delegate(string title, string body) {
                if (!_icon.Visible) return;
                _icon.BalloonTipTitle = title; _icon.BalloonTipText = body; _icon.ShowBalloonTip(6000);
            });
        }
        public void UpdatePreferences(Preferences preferences) { _engine.UpdatePreferences(preferences); }
        public void Observe(IDictionary<string, object> frame) { _engine.Observe(frame); }
        public void Test() { _icon.BalloonTipTitle = "BetterMonitor alert test"; _icon.BalloonTipText = "Notifications are working."; _icon.ShowBalloonTip(4000); }
    }

    public sealed class AlertEngine
    {
        private readonly Action<string, string> _notify;
        private readonly Func<DateTime> _utcNow;
        private readonly Dictionary<string, DateTime> _aboveSince = new Dictionary<string, DateTime>();
        private readonly Dictionary<string, DateTime> _lastAlert = new Dictionary<string, DateTime>();
        private readonly HashSet<string> _armed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private Preferences _preferences;

        public AlertEngine(Preferences preferences, Action<string, string> notify, Func<DateTime> utcNow = null)
        {
            _notify = notify; _utcNow = utcNow ?? delegate { return DateTime.UtcNow; }; UpdatePreferences(preferences);
        }

        public void UpdatePreferences(Preferences preferences)
        {
            Preferences next = preferences.Clone();
            foreach (string key in new[] { "ram", "cpu", "gpu", "disk" }) {
                int oldValue = _preferences == null ? -1 : GetThreshold(key);
                int newValue = next.Thresholds.ContainsKey(key) ? next.Thresholds[key] : 0;
                if (oldValue != newValue) { _aboveSince.Remove(key); if (newValue > 0) _armed.Add(key); else _armed.Remove(key); }
            }
            _preferences = next;
        }

        public void Observe(IDictionary<string, object> frame)
        {
            IDictionary<string, object> system = Object(frame, "system");
            if (system == null) { _aboveSince.Clear(); return; }
            Check("ram", Number(system, "ram_pct")); Check("cpu", Number(system, "cpu_pct"));
            Check("gpu", Number(system, "gpu_pct")); Check("disk", Number(system, "disk_pct"));
        }

        private void Check(string key, double? value)
        {
            int threshold = GetThreshold(key);
            if (threshold <= 0) { _aboveSince.Remove(key); _armed.Remove(key); return; }
            if (value.HasValue && value.Value <= Math.Max(0, threshold - 3))
            { _armed.Add(key); _aboveSince.Remove(key); return; }
            if (!value.HasValue) { _aboveSince.Remove(key); return; }
            if (value.Value < threshold) { _aboveSince.Remove(key); return; }
            DateTime now = _utcNow();
            DateTime since;
            if (!_aboveSince.TryGetValue(key, out since)) _aboveSince[key] = since = now;
            if (!_armed.Contains(key) || (now - since).TotalSeconds < _preferences.AlertHoldSeconds) return;
            DateTime last;
            if (_lastAlert.TryGetValue(key, out last) && (now - last).TotalMinutes < _preferences.AlertCooldownMinutes) return;
            _lastAlert[key] = now; _armed.Remove(key);
            Notify(key, value.Value, threshold);
        }

        private void Notify(string key, double value, int threshold)
        {
            if (_notify == null) return;
            string title = "BetterMonitor: " + key.ToUpperInvariant() + " threshold";
            string body = String.Format(CultureInfo.CurrentCulture, "{0} is {1:0}% (threshold {2}%).", key.ToUpperInvariant(), value, threshold);
            _notify(title, body);
        }

        private int GetThreshold(string key)
        { int result; return _preferences.Thresholds != null && _preferences.Thresholds.TryGetValue(key, out result) ? result : 0; }
        private static IDictionary<string, object> Object(IDictionary<string, object> value, string key)
        { return value != null && value.ContainsKey(key) ? value[key] as IDictionary<string, object> : null; }
        private static double? Number(IDictionary<string, object> value, string key)
        {
            object raw;
            if (value == null || !value.TryGetValue(key, out raw) || raw == null) return null;
            double number;
            return Double.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out number) ? (double?)number : null;
        }
    }
}
