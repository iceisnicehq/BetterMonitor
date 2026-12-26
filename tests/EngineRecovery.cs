using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Reflection;
using System.Threading;

// This executable doubles as a disposable collector. No real sessions or credentials.
internal static class EngineRecovery
{
    static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--agents-stream") {
            bool second = File.Exists("restart");
            Console.WriteLine(second ? "{\"codex\":{\"agents\":[]}}" :
                "{\"codex\":{\"agents\":[{\"id\":\"fixture\",\"title\":\"Local fixture\"}]}}");
            Console.Out.Flush();
            if (second) Console.ReadLine();
            else for (int i = 0; i < 400 && !File.Exists("restart"); i++) Thread.Sleep(25);
            return 0;
        }
        try { Check(Path.GetFullPath(args[0])); return 0; }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }

    private static void WaitFor(Process helper, Func<bool> ready, string fail)
    {
        var time = Stopwatch.StartNew();
        while (!ready()) {
            if (helper.HasExited || time.ElapsedMilliseconds > 7000) throw new Exception(fail);
            Thread.Sleep(25);
        }
    }

    private static void Check(string ui)
    {
        int pid = Process.GetCurrentProcess().Id;
        string run = "BetterMonitorTest-" + Guid.NewGuid().ToString("N");
        string mapping = "Local\\BetterMonitorTM-" + pid + "-" + run;
        string root = Path.Combine(Path.GetTempPath(), run);
        Directory.CreateDirectory(root);
        try {
            string exe = Path.Combine(root, "BetterMonitor.exe");
            File.Copy(ui, exe);
            foreach (string file in Directory.GetFiles(Path.GetDirectoryName(ui), "*WebView2*.dll"))
                File.Copy(file, Path.Combine(root,Path.GetFileName(file)));
            File.WriteAllText(Path.Combine(root,"settings.json"),
                "{\"DotShortcut\":false,\"RefreshCodexLimits\":false,\"NotifyLowQuota\":false,\"LowQuotaPercent\":23}");
            var start = new ProcessStartInfo(exe, "--trafficmonitor " + mapping + " " + pid) {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root
            };
            start.EnvironmentVariables["BETTERMONITOR_SETTINGS_DIR"] = root;
            start.EnvironmentVariables["CODEX_HOME"] = root;
            using (var map = MemoryMappedFile.CreateNew(mapping,128))
            using (var view = map.CreateViewAccessor()) {
                view.Write(0,0x424d3033); view.Write(4,pid); view.Write(28,128);
                using (var helper = Process.Start(start)) {
                    try {
                        WaitFor(helper, () => view.ReadInt32(52) == 23 && view.ReadInt32(100) == -1,
                            "Companion did not start with the disposable settings.");
                        Thread.Sleep(250);
                        File.Copy(Assembly.GetExecutingAssembly().Location, Path.Combine(root,"bettermonitor-engine.exe"));
                        WaitFor(helper, () => view.ReadInt32(100) == 1,
                            "Companion did not recover when the missing collector appeared.");
                        File.WriteAllText(Path.Combine(root,"restart"),"");
                        WaitFor(helper, () => view.ReadInt32(100) == -1,
                            "Stale activity remained after the collector exited.");
                        WaitFor(helper, () => view.ReadInt32(100) == 0,
                            "Companion did not recover from collector exit in the same process.");
                    } finally {
                        view.Write(8,1);
                        if (!helper.WaitForExit(5000)) { helper.Kill(); helper.WaitForExit(); throw new Exception("Companion did not exit."); }
                    }
                }
            }
        } finally {
            if (String.Equals(Path.GetFullPath(root), Path.Combine(Path.GetFullPath(Path.GetTempPath()),run),StringComparison.OrdinalIgnoreCase))
                Directory.Delete(root,true);
        }
        Console.WriteLine("Missing collector, stream exit, stale activity clearing and in-place recovery passed.");
    }
}
