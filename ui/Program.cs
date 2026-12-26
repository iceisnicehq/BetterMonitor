// WPF executable entry point and embedded OpenAI SVG loader.
using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Windows;

namespace BetterMonitor
{
    internal static class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            if (args != null && args.Length == 2 && args[0] == "--dot-panel") {
                DotClient.Run(args[1]);
                return;
            }
            if (args != null && args.Length > 0 && String.Equals(args[0], "--trafficmonitor", StringComparison.OrdinalIgnoreCase)) {
                if (args.Length != 3 || String.IsNullOrWhiteSpace(args[1]) || String.IsNullOrWhiteSpace(args[2])) return;
                PluginHost.Run(args[1], args[2], LoadLogoGeometry("Codex"));
                return;
            }
            if (IsDefaultSettingsDirectory() && LegacyInstanceRunning()) {
                MessageBox.Show("BetterMonitor 0.1.0 is already running and cannot open these settings. Right-click the old strip between the pinned apps and notification area and choose Exit, then start this version again. If it is inaccessible, use Task Manager to end BetterMonitor.exe.",
                    "Older BetterMonitor is running", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            string identity = InstanceIdentity();
            bool created;
            using (var mutex = new Mutex(true, "Local\\BetterMonitor." + identity, out created))
            {
                if (!created) { ActivateExisting(identity); return; }
                bool eventCreated;
                using (var request = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\BetterMonitor.Settings." + identity, out eventCreated))
                {
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                var view = new MonitorView(LoadLogoGeometry("OpenAi"));
                var shell = new Shell(view);
                app.Exit += delegate { shell.Dispose(); };
                var listener = new Thread(delegate() {
                    try {
                        while (request.WaitOne()) {
                            try { app.Dispatcher.BeginInvoke(new Action(shell.ShowSettings)); }
                            catch (InvalidOperationException) { break; }
                        }
                    } catch (ObjectDisposedException) { }
                }) { IsBackground = true, Name = "BetterMonitor activation listener" };
                listener.Start();
                try { app.Run(); }
                finally { request.Dispose(); shell.Dispose(); GC.KeepAlive(shell); }
                }
            }
        }

        private static bool IsDefaultSettingsDirectory()
        {
            string expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BetterMonitor");
            return String.Equals(Path.GetFullPath(Preferences.SettingsDirectory).TrimEnd('\\', '/'), Path.GetFullPath(expected).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
        }

        private static bool LegacyInstanceRunning()
        {
            try { using (Mutex.OpenExisting("Local\\BetterMonitor.SingleInstance")) return true; }
            catch { return false; }
        }

        private static string InstanceIdentity()
        {
            string path = Preferences.SettingsDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToLowerInvariant();
            using (var sha = SHA256.Create()) {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(path));
                var value = new StringBuilder(); for (int i = 0; i < 8; i++) value.Append(hash[i].ToString("x2"));
                return value.ToString();
            }
        }

        private static void ActivateExisting(string identity)
        {
            try {
                using (EventWaitHandle signal = EventWaitHandle.OpenExisting("Local\\BetterMonitor.Settings." + identity)) { signal.Set(); return; }
            } catch {
                MessageBox.Show("An older BetterMonitor version is already running and cannot open these settings. Right-click the old strip between the pinned apps and notification area and choose Exit, then start this version again. If it is inaccessible, use Task Manager to end BetterMonitor.exe.",
                    "BetterMonitor is already running", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        internal static string LoadLogoGeometry(string asset)
        {
            try
            {
                Assembly assembly = Assembly.GetExecutingAssembly();
                string resource = null;
                foreach (string name in assembly.GetManifestResourceNames())
                    if (name.EndsWith("." + asset + ".svg", StringComparison.OrdinalIgnoreCase)) { resource = name; break; }
                if (resource != null)
                {
                    using (Stream stream = assembly.GetManifestResourceStream(resource))
                    using (var reader = XmlReader.Create(stream))
                    {
                        var doc = new XmlDocument(); doc.Load(reader);
                        XmlNamespaceManager ns = new XmlNamespaceManager(doc.NameTable);
                        ns.AddNamespace("svg", "http://www.w3.org/2000/svg");
                        XmlNode path = doc.SelectSingleNode("//svg:path", ns);
                        if (path != null && path.Attributes["d"] != null) return path.Attributes["d"].Value;
                    }
                }
                string file = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets", asset.ToLowerInvariant() + ".svg");
                if (File.Exists(file))
                {
                    var doc = new XmlDocument(); doc.Load(file);
                    XmlNamespaceManager ns = new XmlNamespaceManager(doc.NameTable);
                    ns.AddNamespace("svg", "http://www.w3.org/2000/svg");
                    XmlNode path = doc.SelectSingleNode("//svg:path", ns);
                    if (path != null && path.Attributes["d"] != null) return path.Attributes["d"].Value;
                }
            }
            catch { }
            return null;
        }
    }
}
