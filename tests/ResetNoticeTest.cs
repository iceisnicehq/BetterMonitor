// Public feed snapshots. These checks do not contact the tracker or use
// account data. All deadlines use an explicit clock for reproducibility.
using System;
using System.Globalization;
using System.IO;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using BetterMonitor;

internal static class ResetNoticeTest
{
    private static readonly DateTimeOffset Now=new DateTimeOffset(2026,12,27,10,0,0,TimeSpan.Zero);
    private const string Post="https://x.com/thsottiaux/status/1234567890123456789";
    private static readonly JavaScriptSerializer Json=new JavaScriptSerializer();

    private static void Require(bool ok,string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static string Sample(string summary, object window=null, string state="active", string type="promise")
    {
        string when="2026-12-27T01:21:52.000Z";
        return Json.Serialize(new {
            updated_at="2026-12-27T09:59:48.616Z", last_reset_at="2026-12-26T22:33:59Z",
            official_signal=new { url=Post,at=when,signal_type=type,summary,window },
            latest_alert=new { id="1234567890123456789",kind="watch",url=Post,source_at=when,
                corrected=false,state,summary,window }
        });
    }

    private static void CheckAnnouncements()
    {
        const string deadline="2026-12-27T18:59:59.999Z";
        var response=Sample("Tomorrow",new { end_at=deadline, target_at=deadline, target_kind="deadline" },
                            "active","dated_commitment");
        var first=ResetNotice.Parse(response,Now);
        Require(first!=null && first.AnnouncementTitle=="Reset by","A deadline was announced as an exact reset.");
        string directory=Path.Combine(Path.GetTempPath(),"BetterMonitor-news-"+Guid.NewGuid().ToString("N"));
        var gate=new ResetAnnouncements(directory);
        Require(gate.Pending(first,Now) && !gate.Pending(first,first.Expires),"Never start a stale announcement.");
        Require(!gate.Pending(null,Now) && !gate.Pending(ResetNotice.Parse(Sample("Soon"),Now),Now) &&
            !gate.Pending(ResetNotice.Parse(response.Replace("dated_commitment","hint"),Now),Now) &&
            !gate.Pending(ResetNotice.Parse(response.Replace("dated_commitment","tease"),Now),Now),
            "Empty, untimed, or tentative signals must not interrupt the user.");
        var preview=ResetNotice.Preview(Now);
        gate.Acknowledge(preview);
        Require(!Directory.Exists(directory) && !gate.Pending(preview,Now),"A sample reached the real alert state.");
        gate.Presented(first);
        string withdrawn=Json.Serialize(new {updated_at=Now.ToString("o"),official_signal=(object)null});
        foreach (string failure in new[]{null,"<html>Gateway error</html>","{","[]","{}",
            withdrawn.Replace("10:00:00","09:10:00")})
            Require(Object.ReferenceEquals(ResetNotice.Refresh(failure,Now,first),first),
                "A failed refresh withdrew a valid announcement.");
        Require(ResetNotice.Refresh(withdrawn,Now,first)==null &&
            ResetNotice.Refresh(response.Replace("active","expired"),Now,first)==null,
            "An ended or withdrawn watch stayed on screen.");
        Require(gate.Pending(first,first.Expires.AddMinutes(1)) && !gate.Pending(first,first.Target.Value),
            "A failed refresh dismissed a visible alert or the deadline didn't end it.");
        Require(new ResetAnnouncements(directory).Pending(first,Now),"Showing an alert is not acknowledgment.");
        try {
            gate.Acknowledge(first);
            var nextPoll=ResetNotice.Parse(response.Replace("1234567890123456789","1234567890123456790")
                .Replace("09:59:48.616Z","10:09:48.616Z"),Now.AddMinutes(10));
            Require(nextPoll!=null && !gate.Pending(nextPoll,Now.AddMinutes(10)) &&
                !new ResetAnnouncements(directory).Pending(nextPoll,Now.AddMinutes(10)),
                "Repeat fetches, reposts and restarts must stay quiet after dismissal.");
            var corrected=ResetNotice.Parse(response.Replace("18:59","17:59").Replace("deadline","at"),Now);
            Require(gate.Pending(corrected,Now) && corrected.AnnouncementTitle=="Reset at","A revised time should be announced.");
            Require(ResetNotice.Parse(response.Replace("deadline","estimate"),Now).AnnouncementTitle=="Reset around",
                "An approximate target was announced as an exact time.");
            var doc=(IDictionary<string,object>)Json.DeserializeObject(response);
            doc["latest_alert"]=null;
            Require(gate.Pending(ResetNotice.Parse(Json.Serialize(doc).Replace("18:59","17:59"),Now),Now),
                "A dated commitment was dropped while waiting for the matching tracker alert.");
        } finally {
            if (Directory.Exists(directory)) {
                File.Delete(Path.Combine(directory,"reset-announcement.txt")); Directory.Delete(directory);
            }
        }
        Console.WriteLine("Announcement timing, refresh, retraction, correction, preview and restart checks passed.");
    }

    private static void Main()
    {
        System.Threading.Thread.CurrentThread.CurrentCulture=CultureInfo.GetCultureInfo("ru-RU");
        CheckAnnouncements();
        const string future="The last one is done. Tomorrow another reset is coming. It lands by 4pm PST.";
        var watch=Sample(future);
        var notice=ResetNotice.Parse(watch,Now);
        var expected=new DateTimeOffset(2026,12,28,0,0,0,TimeSpan.Zero);
        Require(notice!=null && notice.Target==expected && !notice.Tentative,"Use the Pacific day of the source post, not the UTC or poll date.");
        Require(notice.SourcePost==Post && notice.Expires>Now && notice.Expires<=Now.AddMinutes(20),"Bad link or expiration.");
        Require(notice.Timing=="By "+expected.ToLocalTime().ToString("MMM d, HH:mm",CultureInfo.InvariantCulture),
            "The deadline must use the local clock with an English month.");
        var doc=(IDictionary<string,object>)Json.DeserializeObject(watch);
        var alert=(IDictionary<string,object>)doc["latest_alert"];
        alert["url"]=null;
        Require(ResetNotice.Parse(Json.Serialize(doc),Now).Target==expected,"Match a verified signal to a URL-less alert by its numeric ID.");
        alert["pending"]="done";
        Require(ResetNotice.Parse(Json.Serialize(doc),Now)==null,"A completion statement is not a new promise.");
        alert.Remove("pending");
        alert["url"]=Post;
        doc["official_signal"]=null;
        Require(ResetNotice.Parse(Json.Serialize(doc),Now)==null,"An archived alert cannot resurrect a cleared watch.");
        var window=new {start_at="2026-12-27T13:00:00Z",end_at="2026-12-27T20:00:00Z",target_kind="at",
            target_at="2026-12-27T15:00:00+02:00",time_zone="UTC",label="display this nowhere"};
        var dated=ResetNotice.Parse(Sample(future,window),Now);
        Require(dated!=null && dated.Target==Now.AddHours(3) && dated.Timing==dated.ShortDate && !dated.Timing.Contains("nowhere"),
            "The structured target takes priority over post wording.");
        var hint=ResetNotice.Parse(Sample("Stay tuned",null,"active","hint"),Now);
        Require(hint!=null && hint.Tentative && hint.Target==null && hint.Timing=="Time TBD","A hint was presented as a scheduled time.");
        var noTarget=ResetNotice.Parse(Sample("Soon",new {start_at="2026-12-27T12:00:00Z",end_at="2026-12-27T19:00:00Z"}),Now);
        Require(noTarget!=null && noTarget.Target==null,"The end of the observation window is not the promised time.");
        foreach (var phrase in new[]{"Tomorrow at 5pm", "Tomorrow or tonight by 5pm PST",
            "Tomorrow by 4pm PST or at 6pm PST", "Not tomorrow by 4pm PST", "Soon"})
            Require(ResetNotice.Parse(Sample(phrase),Now).Target==null,"Inferred an ambiguous target.");
        var summer=Sample("Tomorrow at 4:30 PM PT").Replace("2026-12-","2026-06-");
        Require(ResetNotice.Parse(summer,Now.AddMonths(-6)).Target==new DateTimeOffset(2026,6,27,23,30,0,TimeSpan.Zero),
            "Pacific daylight saving conversion failed.");
        foreach(var raw in new[]{
            "",null,"{","[]",new string('x',131073),
            watch.Replace("watch","reset"), Sample(future,null,"expired"),
            watch.Replace("active","confirmed"), watch.Replace("thsottiaux","another_author"),
            watch.Replace("x.com/","x.com.fake/"),watch.Replace("https://x.com","file://x.com"),
            watch.Replace("09:59:48.616Z","09:29:00Z"),watch.Replace("09:59:48.616Z","10:19:00Z"),
            watch.Replace("01:21:52.000Z","01:21:52"), watch.Replace("2026-12-26T22:33:59Z","2026-12-27T09:00:00Z"),
            Sample(future,new {end_at="2026-12-27T08:59:00Z"}),
            Sample(future,new {end_at="2026-12-27T13:00:00Z",target_at="2026-12-27T09:59:00Z"}),
            Sample("Tomorrow by 1am PST"),
            Json.Serialize(new {updated_at=Now.ToString("o"),last_reset_at="2026-12-25T02:10:08Z",
                probabilities=new {rounded_24h=99}, official_signal=(object)null, latest_alert=(object)null})
        }) Require(ResetNotice.Parse(raw,Now)==null,"Stale, cancelled, unsupported or malformed data appeared in the strip.");
        Console.WriteLine("Reset news checks passed: local time, Pacific posting day, DST, structured schedule, hints, expiry, link and malformed feed guards.");
    }
}
