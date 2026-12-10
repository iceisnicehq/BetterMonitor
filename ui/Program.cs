// WPF executable entry point and embedded OpenAI SVG loader.
using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Xml;
using System.Windows;

namespace BetterMonitor
{
    internal static class Program
    {
        [STAThread]
        public static void Main()
        {
            bool created;
            using (var mutex = new Mutex(true, "Local\\BetterMonitor.SingleInstance", out created))
            {
                if (!created) return;
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                var view = new MonitorView(LoadOpenAiGeometry());
                var shell = new Shell(view);
                app.Exit += delegate { shell.Dispose(); };
                try { app.Run(); }
                finally { shell.Dispose(); GC.KeepAlive(shell); }
            }
        }

        private static string LoadOpenAiGeometry()
        {
            try
            {
                Assembly assembly = Assembly.GetExecutingAssembly();
                string resource = null;
                foreach (string name in assembly.GetManifestResourceNames())
                    if (name.EndsWith(".OpenAi.svg", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".openai.svg", StringComparison.OrdinalIgnoreCase)) { resource = name; break; }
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
                string file = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets", "openai.svg");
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
