using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;

namespace BetterMonitor
{
    // One background request at a time. A hover only reads the last parsed
    // notice, so network latency can never delay the taskbar animation.
    internal sealed class ResetFeed : IDisposable
    {
        private const string FeedUrl="https://codex-reset.com/api/forecast";
        private const int TimeoutMs=15000, MaximumBytes=128*1024;
        private static readonly TimeSpan Interval=TimeSpan.FromMinutes(10);
        private readonly object _gate=new object();
        private readonly Action<string> _received;
        private readonly Func<FetchResult> _fetch;
        private readonly Timer _timer;
        private bool _enabled, _disposed, _running;
        private int _generation;
        private DateTime _next=DateTime.MinValue;
        private HttpWebRequest _request;

        internal ResetFeed(Action<string> received, Func<FetchResult> fetch=null)
        {
            if (received==null) throw new ArgumentNullException("received");
            _received=received;
            _fetch=fetch ?? Fetch;
            _timer=new Timer(Poll,null,Timeout.Infinite,Timeout.Infinite);
        }

        internal void SetEnabled(bool enabled)
        {
            HttpWebRequest abort=null;
            lock (_gate) {
                if (_disposed || _enabled==enabled) return;
                _enabled=enabled;
                ++_generation;
                if (!enabled) {
                    _timer.Change(Timeout.Infinite,Timeout.Infinite);
                    abort=_request;
                } else if (!_running) Schedule();
            }
            if (abort!=null) abort.Abort();
        }

        private void Schedule()
        {
            // Timer.Change has a finite millisecond range. Wake up and recheck
            // long Retry-After deadlines instead of overflowing that range.
            var wait=_next-DateTime.UtcNow;
            _timer.Change((int)Math.Max(0,Math.Min(86400000,Math.Ceiling(wait.TotalMilliseconds))),Timeout.Infinite);
        }

        private void Poll(object state)
        {
            int generation;
            lock (_gate) {
                if (_disposed || !_enabled || _running) return;
                if (_next>DateTime.UtcNow) { Schedule(); return; }
                _running=true;
                generation=_generation;
            }
            FetchResult result;
            try { result=_fetch(); }
            catch (Exception ex) {
                System.Diagnostics.Trace.WriteLine("Reset news unavailable. "+ex.GetType().Name);
                result=new FetchResult(null,TimeSpan.Zero);
            }
            lock (_gate) {
                _running=false;
                _request=null;
                if (_disposed) return;
                if (generation==_generation || result.RetryAfter>TimeSpan.Zero) {
                    var now=DateTime.UtcNow;
                    var delay=GetNextDelay(result.RetryAfter);
                    _next=delay>=DateTime.MaxValue-now ? DateTime.MaxValue : now+delay;
                }
                if (!_enabled) return;
                Schedule();
                if (generation!=_generation) return;
                try { _received(result.Json); }
                catch (Exception ex) { System.Diagnostics.Trace.WriteLine("Invalid reset news. "+ex.GetType().Name); }
            }
        }

        private FetchResult Fetch()
        {
            var request=(HttpWebRequest)WebRequest.Create(FeedUrl);
            request.Method="GET";
            request.Accept="application/json";
            request.UserAgent="BetterMonitor/"+typeof(ResetFeed).Assembly.GetName().Version.ToString(3)+
                " (+https://github.com/iceisnicehq/BetterMonitor)";
            request.AllowAutoRedirect=false;
            request.CookieContainer=null;
            request.UseDefaultCredentials=false;
            request.AutomaticDecompression=DecompressionMethods.GZip | DecompressionMethods.Deflate;
            request.Timeout=request.ReadWriteTimeout=TimeoutMs;
            request.KeepAlive=false;
            lock (_gate) {
                if (!_enabled || _disposed) return new FetchResult(null,TimeSpan.Zero);
                _request=request;
                // Also respect the provider's limit across rapid opt-out/in.
                _next=DateTime.UtcNow.AddMinutes(1);
            }
            try {
                using (var deadline=new Timer(delegate { request.Abort(); },null,TimeoutMs,Timeout.Infinite))
                using (var response=(HttpWebResponse)request.GetResponse()) {
                    if (response.StatusCode!=HttpStatusCode.OK || response.ContentLength>MaximumBytes)
                        return new FetchResult(null,TimeSpan.Zero);
                    using (var stream=response.GetResponseStream())
                        return new FetchResult(ReadBoundedUtf8(stream,MaximumBytes),TimeSpan.Zero);
                }
            } catch (WebException ex) {
                using (var response=ex.Response as HttpWebResponse) {
                    var retry=TimeSpan.Zero;
                    if (response!=null && ((int)response.StatusCode==429 || response.StatusCode==HttpStatusCode.ServiceUnavailable))
                        retry=ParseRetryAfter(response.Headers["Retry-After"],DateTime.UtcNow);
                    return new FetchResult(null,retry);
                }
            }
        }

        private static string ReadBoundedUtf8(Stream stream,int maximumBytes)
        {
            if (stream==null) return null;
            var bytes=new byte[maximumBytes+1];
            int total=0, read;
            while ((read=stream.Read(bytes,total,bytes.Length-total))!=0) {
                total+=read;
                if (total>maximumBytes) return null;
            }
            return new UTF8Encoding(false,true).GetString(bytes,0,total);
        }

        internal static TimeSpan GetNextDelay(TimeSpan retry)
        {
            return retry>Interval ? retry : Interval;
        }

        internal static TimeSpan ParseRetryAfter(string value,DateTime utcNow)
        {
            if (String.IsNullOrWhiteSpace(value)) return TimeSpan.Zero;
            int seconds;
            if (Int32.TryParse(value,out seconds) && seconds>0) return TimeSpan.FromSeconds(seconds);
            DateTime date;
            if (DateTime.TryParseExact(value,"r",System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal,out date) &&
                date>utcNow) return date-utcNow;
            return TimeSpan.Zero;
        }

        internal sealed class FetchResult
        {
            internal readonly string Json;
            internal readonly TimeSpan RetryAfter;
            internal FetchResult(string json,TimeSpan retryAfter) { Json=json; RetryAfter=retryAfter; }
        }

        public void Dispose()
        {
            HttpWebRequest abort;
            lock (_gate) {
                if (_disposed) return;
                _disposed=true;
                _enabled=false;
                abort=_request;
                _timer.Dispose();
            }
            if (abort!=null) abort.Abort();
        }
    }
}
