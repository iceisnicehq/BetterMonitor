using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

namespace BetterMonitor
{
    // Keep only the reset timestamp, separate from the user's preferences.
    // Repeated samples, restarts and estimated resets must not duplicate alerts.
    internal sealed class QuotaAlertGate
    {
        private readonly string _file;
        private long _notifiedUntil;

        internal QuotaAlertGate()
        {
            _file = Path.Combine(Preferences.SettingsDirectory, "quota-alert-reset.txt");
            try {
                if (File.Exists(_file))
                    Int64.TryParse(File.ReadAllText(_file), NumberStyles.Integer, CultureInfo.InvariantCulture, out _notifiedUntil);
            } catch (IOException) { }
              catch (UnauthorizedAccessException) { }
        }

        internal bool Due(Preferences settings, int remaining, long reset, long now)
        {
            if (!settings.NotifyLowQuota || remaining < 0 || remaining > settings.LowQuotaPercent ||
                reset <= now || reset > 253402300799L) return false;
            // Codex can round the same reset time slightly differently on refresh.
            return now >= _notifiedUntil && reset > _notifiedUntil + 120;
        }

        internal void Record(long reset)
        {
            _notifiedUntil = reset;
            try {
                Directory.CreateDirectory(Preferences.SettingsDirectory);
                File.WriteAllText(_file, reset.ToString(CultureInfo.InvariantCulture));
            } catch (IOException ex) { Trace.WriteLine(ex.Message); }
              catch (UnauthorizedAccessException ex) { Trace.WriteLine(ex.Message); }
        }
    }

    internal sealed class QuotaAlerts : IDisposable
    {
        private readonly QuotaAlertGate _gate = new QuotaAlertGate();
        private NotifyIcon _icon;
        private System.Drawing.Icon _brand;
        private readonly Timer _cleanup = new Timer { Interval = 20000 };

        internal QuotaAlerts() { _cleanup.Tick += delegate { Hide(); }; }

        internal void Observe(Preferences settings, int remaining, long reset)
        {
            if (!_gate.Due(settings, remaining, reset, DateTimeOffset.UtcNow.ToUnixTimeSeconds())) return;
            var when = DateTimeOffset.FromUnixTimeSeconds(reset).ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
            if (Show("Codex allowance low", remaining + "% remaining. Resets " + when + "."))
                _gate.Record(reset);
        }

        internal void Test(int threshold)
        {
            if (!Show("BetterMonitor notification test", "Sample alert for " + threshold + "% remaining. Your allowance is unchanged."))
                MessageBox.Show("Windows could not display a notification.", "BetterMonitor");
        }

        private bool Show(string title, string body)
        {
            try {
                if (_icon == null) {
                    _brand = System.Drawing.Icon.ExtractAssociatedIcon(typeof(QuotaAlerts).Assembly.Location);
                    _icon = new NotifyIcon { Text = "BetterMonitor", Icon = _brand ?? System.Drawing.SystemIcons.Information };
                    _icon.Visible = true;
                }
                _icon.ShowBalloonTip(8000, title, body, ToolTipIcon.Info);
                _cleanup.Stop(); _cleanup.Start();
                return true;
            } catch (Exception ex) {
                Trace.WriteLine("Quota notification unavailable. " + ex.Message);
                Hide();
                return false;
            }
        }

        private void Hide()
        {
            _cleanup.Stop();
            if (_icon != null) { _icon.Dispose(); _icon = null; }
            if (_brand != null) { _brand.Dispose(); _brand = null; }
        }

        public void Dispose() { Hide(); _cleanup.Dispose(); }
    }
}
