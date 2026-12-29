using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace BetterMonitor
{
    // Public announcements never change the signed-in account's allowance or alerts.
    internal sealed class ResetNotice
    {
        // Expires limits freshness for new displays. ValidUntil ends the actual watch.
        internal readonly DateTimeOffset Expires, ValidUntil;
        internal readonly DateTimeOffset? Target;
        internal readonly string SourcePost;
        internal readonly bool Tentative;
        private readonly string _timing;

        private ResetNotice(DateTimeOffset expires, DateTimeOffset validUntil, DateTimeOffset? target, string timing, bool tentative, string post)
        {
            Expires=expires; ValidUntil=validUntil; Target=target; _timing=timing; Tentative=tentative; SourcePost=post;
        }

        internal static ResetNotice Preview(DateTimeOffset now)
        {
            var sample=now.AddHours(1);
            return new ResetNotice(sample,sample,sample,"",false,null);
        }

        internal string AnnouncementTitle {
            get { return _timing=="by " ? "Reset by" : _timing=="~" ? "Reset around" : "Reset at"; }
        }

        internal string ShortDate {
            get {
                return Target.HasValue ? Target.Value.ToLocalTime().ToString("MMM d, HH:mm",CultureInfo.InvariantCulture)
                    : "Time TBD";
            }
        }

        internal string Timing {
            get {
                if (!Target.HasValue) return ShortDate;
                return (_timing=="by " ? "By " : _timing=="~" ? "Around " : "") + ShortDate;
            }
        }

        private static object Field(object obj, string key)
        {
            var dict=obj as IDictionary<string,object>;
            object value;
            return dict!=null && dict.TryGetValue(key,out value) ? value : null;
        }
        private static string Text(object obj, string key) { return Field(obj,key) as string ?? ""; }

        private static bool Timestamp(string value, out DateTimeOffset stamp)
        {
            stamp=default(DateTimeOffset);
            return value.Length>=20 && value.Length<=36 &&
                Regex.IsMatch(value,@"(?:Z|[+-]\d{2}:\d{2})\z",RegexOptions.CultureInvariant) &&
                DateTimeOffset.TryParseExact(value,new[] { "yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK" },
                    CultureInfo.InvariantCulture,DateTimeStyles.AdjustToUniversal,out stamp);
        }

        private static string TiboPost(object item)
        {
            string url=Text(item,"url");
            var match=Regex.Match(url,@"\Ahttps://(?:www\.)?(?:x|twitter)\.com/thsottiaux/status/([0-9]{10,22})(?:[?#][^\s]*)?\z",
                                  RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
            return match.Success ? "https://x.com/thsottiaux/status/"+match.Groups[1].Value : null;
        }

        internal static ResetNotice Parse(string json, DateTimeOffset now)
        {
            return Refresh(json,now,null);
        }

        // A proxy error or stale cached response cannot withdraw a watch.
        // An explicitly empty, fresh official_signal can.
        internal static ResetNotice Refresh(string json,DateTimeOffset now,ResetNotice previous)
        {
            if (String.IsNullOrEmpty(json) || json.Length>131072) return previous;
            try {
                var doc=new JavaScriptSerializer { MaxJsonLength=131072, RecursionLimit=24 }.DeserializeObject(json)
                    as IDictionary<string,object>;
                DateTimeOffset updated;
                if (doc==null || !doc.ContainsKey("official_signal") ||
                    !Timestamp(Text(doc,"updated_at"),out updated) || updated>now.AddMinutes(5) ||
                    updated<=now.AddMinutes(-30)) return previous;
                return Read(doc,now,updated);
            } catch (ArgumentException) { return previous; }
              catch (InvalidOperationException) { return previous; }
              catch (FormatException) { return previous; }
              catch (OverflowException) { return previous; }
              catch (RegexMatchTimeoutException) { return previous; }
        }

        private static ResetNotice Read(object doc,DateTimeOffset now,DateTimeOffset updated)
        {
            DateTimeOffset posted,last;
            object alert=Field(doc,"latest_alert");
            object signal=Field(doc,"official_signal");
            // latest_alert persists after the watch has ended. The historical
            // probabilities and typical hours are never an announced time.
            if (signal==null) return null;
            bool watch=Text(alert,"kind")=="watch" && Text(alert,"state")=="active";
            string post=TiboPost(signal);
            string alertPost=TiboPost(alert);
            if (post==null && String.IsNullOrEmpty(Text(signal,"url")) && alertPost!=null &&
                Text(signal,"tweet_id")==alertPost.Substring(alertPost.LastIndexOf('/')+1)) post=alertPost;
            if (post==null) return null;
            bool same=post==alertPost || (String.IsNullOrEmpty(Text(alert,"url")) &&
                Text(alert,"id")==post.Substring(post.LastIndexOf('/')+1));
            if (same && (!watch || Text(alert,"pending")=="done")) return null;
            if (!Timestamp(Text(same ? alert : signal,same ? "source_at" : "at"),out posted) ||
                posted>now.AddMinutes(5) || posted<now.AddDays(-7)) return null;
            if (Timestamp(Text(doc,"last_reset_at"),out last) && last>=posted) return null;
            DateTimeOffset superseded;
            if (!same && Timestamp(Text(alert,"source_at"),out superseded) && superseded>=posted) return null;
            string type=Text(signal,"signal_type");
            bool commitment=type=="promise" || type=="dated_commitment";
            bool tentative=type=="hint" || type=="tease";
            if (!same && !commitment && !tentative) return null;
            object window=Field(same ? alert : signal,"window");
            if (window==null && same) window=Field(signal,"window");
            DateTimeOffset? target=null;
            string timing="";
            DateTimeOffset end=posted.AddHours(48), value;
            if (window!=null) {
                if (!Timestamp(Text(window,"end_at"),out end) || end<=now || end<=posted) return null;
                if (Field(window,"target_at")!=null) {
                    if (!Timestamp(Text(window,"target_at"),out value)) return null;
                    string kind=Text(window,"target_kind");
                    timing=kind=="by" || kind=="before" || kind=="deadline" ? "by " :
                        kind=="at" || kind=="exact" ? "" : "~";
                    target=value;
                }
            }
            if (!target.HasValue) {
                string summary=Text(same ? alert : signal,"summary");
                if (TryPostTime(summary,posted,out value,out timing)) target=value;
            }
            if (target.HasValue) {
                if (target.Value<=now || target.Value<=posted || target.Value>posted.AddDays(7)) return null;
                if (window==null || target.Value<end) end=target.Value;
            }
            if (end<=now) return null;
            var expires=Earlier(end, Earlier(now.AddMinutes(20), updated.AddMinutes(30)));
            return new ResetNotice(expires,end,target,timing,tentative,post);
        }

        private static DateTimeOffset Earlier(DateTimeOffset a,DateTimeOffset b) { return a<b ? a : b; }

        // Occasionally a promise arrives before the tracker has filled in
        // target_at. Resolve only explicit relative days with a stated zone.
        // Never reinterpret "tomorrow" on the reader's clock or at poll time.
        private static bool TryPostTime(string text, DateTimeOffset posted, out DateTimeOffset target, out string timing)
        {
            target=default(DateTimeOffset); timing="";
            if (text.Length==0 || text.Length>1800) return false;
            const RegexOptions options=RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
            var timeout=TimeSpan.FromMilliseconds(50);
            var days=Regex.Matches(text,@"\b(today|tomorrow|tonight)\b",options,timeout);
            var clocks=Regex.Matches(text,
                @"\b(by|before|at|around)\s+(1[0-2]|[1-9])(?::([0-5]\d))?\s*([ap])\.?m\.?\s+(PST|PDT|PT|Pacific time|UTC|GMT)\b",
                options,timeout);
            if (days.Count!=1 || clocks.Count!=1 || Math.Abs(days[0].Index-clocks[0].Index)>160 ||
                Regex.IsMatch(text,@"\b(?:not|no|cancelled|canceled|instead|delayed|postponed|won't)\b",options,timeout)) return false;
            var match=clocks[0];
            string zone=match.Groups[5].Value.ToUpperInvariant();
            int hour=Int32.Parse(match.Groups[2].Value,CultureInfo.InvariantCulture)%12;
            if (match.Groups[4].Value.ToLowerInvariant()=="p") hour+=12;
            int minutes=match.Groups[3].Success ? Int32.Parse(match.Groups[3].Value,CultureInfo.InvariantCulture) : 0;
            TimeZoneInfo pacific=null;
            TimeSpan offset=TimeSpan.FromHours(zone=="PST" ? -8 : zone=="PDT" ? -7 : 0);
            if (zone=="PT" || zone=="PACIFIC TIME") {
                try { pacific=TimeZoneInfo.FindSystemTimeZoneById("Pacific Standard Time"); }
                catch (TimeZoneNotFoundException) { return false; }
                catch (InvalidTimeZoneException) { return false; }
                offset=pacific.GetUtcOffset(posted);
            }
            var day=posted.ToOffset(offset).Date;
            if (String.Equals(days[0].Value,"tomorrow",StringComparison.OrdinalIgnoreCase)) day=day.AddDays(1);
            var local=day.AddHours(hour).AddMinutes(minutes);
            if (pacific!=null) {
                if (pacific.IsInvalidTime(local) || pacific.IsAmbiguousTime(local)) return false;
                offset=pacific.GetUtcOffset(local);
            }
            target=new DateTimeOffset(local,offset).ToUniversalTime();
            string qualifier=match.Groups[1].Value.ToLowerInvariant();
            timing=qualifier=="at" ? "" : qualifier=="around" ? "~" : "by ";
            return true;
        }
    }
}
