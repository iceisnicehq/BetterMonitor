using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using BetterMonitor;

internal static class ResetFeedTest
{
    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static void Main()
    {
        TestImmediatePollAndOptOut();
        TestRetryDelay();
        TestResponseLimit();
        Console.WriteLine("ResetFeed offline checks passed.");
    }

    private static void TestImmediatePollAndOptOut()
    {
        ManualResetEvent fetchEntered = new ManualResetEvent(false);
        ManualResetEvent releaseFetch = new ManualResetEvent(false);
        ManualResetEvent received = new ManualResetEvent(false);
        int calls = 0;
        string payload = null;
        using (ResetFeed feed = new ResetFeed(delegate(string json)
        {
            payload = json;
            received.Set();
        }, delegate
        {
            Interlocked.Increment(ref calls);
            fetchEntered.Set();
            releaseFetch.WaitOne(3000);
            return new ResetFeed.FetchResult("{\"ok\":true}", TimeSpan.Zero);
        }))
        {
            feed.SetEnabled(true);
            Require(fetchEntered.WaitOne(2000), "Enabling the feed must start a background poll immediately.");
            feed.SetEnabled(false);
            releaseFetch.Set();
            Require(!received.WaitOne(200), "Disabling the feed must suppress an in-flight result callback.");
            Require(calls == 1, "A single enable transition must start only one poll.");

            feed.SetEnabled(true);
            Require(received.WaitOne(2000), "Re-enabling after an aborted or stale poll must start a fresh poll.");
            Require(payload == "{\"ok\":true}", "The poller must deliver the raw JSON unchanged.");
            Require(calls == 2, "Re-enabling must cause exactly one fresh poll.");
        }
        fetchEntered.Dispose();
        releaseFetch.Dispose();
        received.Dispose();
    }

    private static void TestRetryDelay()
    {
        TimeSpan normal = ResetFeed.GetNextDelay(TimeSpan.Zero);
        Require(normal == TimeSpan.FromMinutes(10), "Ordinary polling must wait at least ten minutes.");
        Require(ResetFeed.GetNextDelay(TimeSpan.FromMinutes(5)) == normal,
                "A shorter Retry-After must not shorten the polling interval.");
        Require(ResetFeed.GetNextDelay(TimeSpan.FromMinutes(20)) == TimeSpan.FromMinutes(20),
                "A longer Retry-After must be honored.");
        Require(ResetFeed.ParseRetryAfter("120", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)) == TimeSpan.FromSeconds(120),
                "Delta-seconds Retry-After values must parse.");
        Require(ResetFeed.ParseRetryAfter("Thu, 01 Jan 2026 01:00:00 GMT",new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc))==TimeSpan.FromHours(1),
                "A dated server retry request must be honored.");
        Require(ResetFeed.ParseRetryAfter("bogus", DateTime.UtcNow) == TimeSpan.Zero,
                "Malformed Retry-After values must be ignored.");
    }

    private static void TestResponseLimit()
    {
        MethodInfo read = typeof(ResetFeed).GetMethod("ReadBoundedUtf8", BindingFlags.NonPublic | BindingFlags.Static);
        byte[] allowed = Encoding.UTF8.GetBytes(new String('x', 128 * 1024));
        byte[] tooLarge = Encoding.UTF8.GetBytes(new String('x', 128 * 1024 + 1));
        using (MemoryStream stream = new MemoryStream(allowed))
            Require((string)read.Invoke(null, new object[] { stream, 128 * 1024 }) != null,
                    "A response exactly at the byte limit must be accepted.");
        using (MemoryStream stream = new MemoryStream(tooLarge))
            Require((string)read.Invoke(null, new object[] { stream, 128 * 1024 }) == null,
                    "A response exceeding the byte limit must be rejected.");
    }
}
