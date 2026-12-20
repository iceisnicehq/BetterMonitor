using System;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace BetterMonitor
{
    // Explorer-launched apps do not inherit the Codex desktop app's PATH.
    internal static class CodexPackage
    {
        private const string Family = "OpenAI.Codex_2p2nqsd0c76g0";
        private const int InsufficientBuffer = 122;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int GetPackagesByPackageFamily(string family, ref uint count,
            [Out] IntPtr[] names, ref uint length, IntPtr buffer);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int GetPackagePathByFullName(string name, ref uint length, StringBuilder path);

        internal static bool OpenChatGpt()
        {
            try {
                if (FindFile(@"app\ChatGPT.exe") == null) return false;
                // Let the desktop shell activate the registered app at the user's
                // normal privilege level, even when TrafficMonitor runs elevated.
                string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                using (Process.Start(new ProcessStartInfo(explorer, @"shell:AppsFolder\" + Family + "!App") {
                    UseShellExecute = false
                })) { }
                return true;
            } catch (Exception ex) {
                Trace.WriteLine("ChatGPT activation failed. " + ex.Message);
                return false;
            }
        }

        internal static string Find() { return FindFile(@"app\resources\codex.exe"); }

        private static string FindFile(string relativePath)
        {
            uint count = 0, length = 0;
            if (GetPackagesByPackageFamily(Family, ref count, null, ref length, IntPtr.Zero) != InsufficientBuffer)
                return null;
            var names = new IntPtr[count];
            IntPtr buffer = Marshal.AllocHGlobal(checked((int)length * 2));
            try {
                if (GetPackagesByPackageFamily(Family, ref count, names, ref length, buffer) != 0) return null;
                foreach (IntPtr pointer in names) {
                    if (pointer == IntPtr.Zero) continue;
                    string name = Marshal.PtrToStringUni(pointer);
                    uint size = 0;
                    if (GetPackagePathByFullName(name, ref size, null) != InsufficientBuffer) continue;
                    var path = new StringBuilder(checked((int)size));
                    if (GetPackagePathByFullName(name, ref size, path) != 0) continue;
                    string exe = Path.Combine(path.ToString(), relativePath);
                    if (File.Exists(exe)) return exe;
                }
                return null;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }
}
