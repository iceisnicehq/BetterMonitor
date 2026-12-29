using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace BetterMonitor
{
    // Match the displayed minute, in UTC. Reposted messages and a new fetch
    // timestamp don't re-arm the pill, but a corrected deadline does.
    internal sealed class ResetAnnouncements
    {
        private readonly string _file;
        private long _acknowledged, _presented;

        internal ResetAnnouncements(string directory)
        {
            _file=Path.Combine(directory,"reset-announcement.txt");
            try {
                if (File.Exists(_file))
                    Int64.TryParse(File.ReadAllText(_file),NumberStyles.Integer,CultureInfo.InvariantCulture,out _acknowledged);
            } catch (IOException) { }
              catch (UnauthorizedAccessException) { }
        }

        private static long Minute(ResetNotice notice)
        {
            return notice.Target.Value.UtcDateTime.Ticks / TimeSpan.TicksPerMinute;
        }

        internal bool Pending(ResetNotice notice,DateTimeOffset now)
        {
            if (notice==null || notice.SourcePost==null || notice.Tentative || !notice.Target.HasValue ||
                now>=notice.ValidUntil) return false;
            long minute=Minute(notice);
            // A failed refresh must not dismiss a pill the user hasn't seen yet.
            // Never interrupt the user for the first time with a stale snapshot.
            return minute!=_acknowledged && (now<notice.Expires || minute==_presented);
        }

        internal void Presented(ResetNotice notice)
        {
            if (notice.SourcePost!=null) _presented=Minute(notice);
        }

        internal void Acknowledge(ResetNotice notice)
        {
            if (notice.SourcePost==null) return; // Local settings preview.
            _acknowledged=Minute(notice);
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(_file));
                File.WriteAllText(_file,_acknowledged.ToString(CultureInfo.InvariantCulture));
            } catch (IOException ex) { Trace.WriteLine(ex.Message); }
              catch (UnauthorizedAccessException ex) { Trace.WriteLine(ex.Message); }
        }
    }
}
