using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.Web.Script.Serialization;

namespace BetterMonitor
{
/// <summary>
/// Reads the signed-in Codex account's rate limits through the local app-server.
/// This type never reads auth.json; its presence is used only as an auth gate.
/// </summary>
public sealed class CodexLimits : IDisposable
{
    private const int TimeoutMilliseconds = 10000;
    private readonly string _home;
    private readonly bool _validHome;
    private readonly object _stateLock = new object();
    private readonly object _readLock = new object();
    private Process _process;
    private bool _disposed;

    public CodexLimits(string home)
    {
        string selectedHome = home;
        if (String.IsNullOrWhiteSpace(selectedHome))
        {
            selectedHome = Environment.GetEnvironmentVariable("CODEX_HOME");
            if (String.IsNullOrWhiteSpace(selectedHome))
                selectedHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        }

        string resolvedHome = null;
        try
        {
            if (Path.IsPathRooted(selectedHome))
                resolvedHome = Path.GetFullPath(selectedHome);
        }
        catch { }
        _home = resolvedHome;
        _validHome = resolvedHome != null;
    }

    public Dictionary<string, object> Read()
    {
        lock (_readLock)
        {
            lock (_stateLock)
            {
                if (_disposed)
                    return null;
            }
            if (!_validHome)
                return null;

            try
            {
                // Existence only: never open, parse, copy, or log credentials.
                if (!File.Exists(Path.Combine(_home, "auth.json")))
                    return null;

                string executable = FindExecutable();
                if (executable == null)
                    return null;

                return ReadFromServer(executable);
            }
            catch
            {
                return null;
            }
        }
    }

    private string FindExecutable()
    {
        string packagedExecutable = CodexPackage.Find();
        if (packagedExecutable != null)
            return packagedExecutable;
        if (IsElevated())
            return null;

        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string expectedRoaming = Path.Combine(profile, "AppData", "Roaming");
        if (!PathEquals(roaming, expectedRoaming))
            return null;

        string candidate = Path.GetFullPath(Path.Combine(roaming,
            "npm", "node_modules", "@openai", "codex", "node_modules", "@openai",
            "codex-win32-x64", "vendor", "x86_64-pc-windows-msvc", "bin", "codex.exe"));
        string expectedPrefix = Path.GetFullPath(Path.Combine(roaming, "npm", "node_modules", "@openai", "codex"))
            .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (candidate.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase) && File.Exists(candidate))
            return candidate;

        return null;
    }

    private static bool IsElevated()
    {
        using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
        {
            WindowsPrincipal principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    private Dictionary<string, object> ReadFromServer(string executable)
    {
        Process process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = executable,
            Arguments = "app-server --listen stdio://",
            WorkingDirectory = Environment.SystemDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        process.StartInfo.EnvironmentVariables["CODEX_HOME"] = _home;

        object responseLock = new object();
        Dictionary<string, object> response = null;
        bool responseReceived = false;
        bool failed = false;
        process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs args)
        {
            if (args.Data == null)
                return;
            try
            {
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                Dictionary<string, object> message = serializer.DeserializeObject(args.Data) as Dictionary<string, object>;
                if (message == null)
                    return;
                int id;
                if (!message.ContainsKey("id") || !TryInt(message["id"], out id))
                    return;

                if (id == 1)
                {
                    process.StandardInput.WriteLine("{\"method\":\"initialized\",\"params\":{}}");
                    process.StandardInput.WriteLine("{\"method\":\"account/rateLimits/read\",\"id\":2}");
                    process.StandardInput.Flush();
                    return;
                }

                if (id == 2)
                {
                    lock (responseLock)
                    {
                        if (message.ContainsKey("error"))
                        {
                            failed = true;
                        }
                        else if (message.ContainsKey("result"))
                        {
                            response = Normalize(message["result"] as Dictionary<string, object>);
                            responseReceived = response != null;
                        }
                    }
                    try { process.StandardInput.Close(); } catch { }
                }
            }
            catch
            {
                lock (responseLock) { failed = true; }
                try { process.StandardInput.Close(); } catch { }
            }
        };
        process.ErrorDataReceived += delegate { };

        try
        {
            lock (_stateLock)
            {
                if (_disposed)
                    return null;
                if (!process.Start())
                    return null;
                _process = process;
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            string version = typeof(CodexLimits).Assembly.GetName().Version.ToString(3);
            process.StandardInput.WriteLine("{\"method\":\"initialize\",\"id\":1,\"params\":{\"clientInfo\":{\"name\":\"bettermonitor\",\"title\":\"BetterMonitor\",\"version\":\"" + version + "\"}}}");
            process.StandardInput.Flush();

            if (!process.WaitForExit(TimeoutMilliseconds))
                Terminate(process);
            else
                process.WaitForExit(); // Drain asynchronous stdout/stderr callbacks.

            lock (responseLock)
                return !failed && responseReceived ? response : null;
        }
        finally
        {
            Terminate(process);
            lock (_stateLock)
            {
                if (Object.ReferenceEquals(_process, process))
                    _process = null;
            }
            process.Dispose();
        }
    }

    private static Dictionary<string, object> Normalize(Dictionary<string, object> result)
    {
        if (result == null)
            return null;

        Dictionary<string, object> bucket = null;
        object byLimitIdValue;
        if (result.TryGetValue("rateLimitsByLimitId", out byLimitIdValue))
        {
            Dictionary<string, object> byLimitId = byLimitIdValue as Dictionary<string, object>;
            object codexValue;
            if (byLimitId != null && byLimitId.TryGetValue("codex", out codexValue))
                bucket = codexValue as Dictionary<string, object>;
        }
        if (bucket == null)
        {
            object rateLimitsValue;
            if (result.TryGetValue("rateLimits", out rateLimitsValue))
                bucket = rateLimitsValue as Dictionary<string, object>;
        }
        if (bucket == null)
            return null;

        object limitIdValue;
        if (bucket.TryGetValue("limitId", out limitIdValue) &&
            !(limitIdValue is string && String.Equals((string)limitIdValue, "codex", StringComparison.Ordinal)))
            return null;

        Dictionary<string, object> normalized = new Dictionary<string, object>();
        Dictionary<string, object> primary = NormalizeWindow(bucket, "primary");
        if (primary == null)
            return null;
        normalized["primary"] = primary;
        normalized["secondary"] = NormalizeWindow(bucket, "secondary");
        normalized["observed_at"] = DateTimeToUnixSeconds(DateTime.UtcNow);

        object plan;
        if (bucket.TryGetValue("planType", out plan) && plan != null && !String.IsNullOrWhiteSpace(Convert.ToString(plan, CultureInfo.InvariantCulture)))
            normalized["plan"] = Convert.ToString(plan, CultureInfo.InvariantCulture);
        return normalized;
    }

    private static Dictionary<string, object> NormalizeWindow(Dictionary<string, object> bucket, string name)
    {
        object value;
        if (!bucket.TryGetValue(name, out value) || value == null)
            return null;
        Dictionary<string, object> window = value as Dictionary<string, object>;
        if (window == null)
            return null;

        object usedValue, durationValue, resetValue;
        double used = 0;
        long duration = 0, reset = 0;
        bool valid = window.TryGetValue("usedPercent", out usedValue) && TryDouble(usedValue, out used) &&
            window.TryGetValue("windowDurationMins", out durationValue) && TryLong(durationValue, out duration) &&
            window.TryGetValue("resetsAt", out resetValue) && TryLong(resetValue, out reset);
        if (!valid || used < 0 || used > 100 || duration <= 0 || duration > 253402300799L / 60 || reset <= 0 || reset > 253402300799L)
            return null;

        Dictionary<string, object> normalized = new Dictionary<string, object>();
        normalized["used_pct"] = used;
        normalized["window_minutes"] = duration;
        normalized["reset_at"] = reset;
        return normalized;
    }

    private static bool TryInt(object value, out int result)
    {
        long parsed;
        if (TryLong(value, out parsed) && parsed >= Int32.MinValue && parsed <= Int32.MaxValue)
        {
            result = (int)parsed;
            return true;
        }
        result = 0;
        return false;
    }

    private static bool TryLong(object value, out long result)
    {
        try
        {
            if (!IsJsonNumber(value))
            {
                result = 0;
                return false;
            }
            if (value is double && (Double.IsNaN((double)value) || Double.IsInfinity((double)value) || Math.Truncate((double)value) != (double)value))
            {
                result = 0;
                return false;
            }
            if (value is decimal && Decimal.Truncate((decimal)value) != (decimal)value)
            {
                result = 0;
                return false;
            }
            result = Convert.ToInt64(value, CultureInfo.InvariantCulture);
            return true;
        }
        catch
        {
            result = 0;
            return false;
        }
    }

    private static bool TryDouble(object value, out double result)
    {
        try
        {
            if (!IsJsonNumber(value))
            {
                result = 0;
                return false;
            }
            result = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            return !Double.IsNaN(result) && !Double.IsInfinity(result);
        }
        catch
        {
            result = 0;
            return false;
        }
    }

    private static bool IsJsonNumber(object value)
    {
        if (value == null || value is bool || value is string || value is char)
            return false;
        Type type = value.GetType();
        return type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort) ||
            type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong) ||
            type == typeof(float) || type == typeof(double) || type == typeof(decimal);
    }

    private static long DateTimeToUnixSeconds(DateTime value)
    {
        return (long)(value.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
    }

    private static bool PathEquals(string left, string right)
    {
        return String.Equals(Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
    }

    private static void Terminate(Process process)
    {
        if (process == null)
            return;
        try { process.StandardInput.Close(); } catch { }
        try
        {
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit(2000);
            }
        }
        catch { }
    }

    public void Dispose()
    {
        Process process;
        lock (_stateLock)
        {
            if (_disposed)
                return;
            _disposed = true;
            process = _process;
        }
        Terminate(process);
    }
}
}
