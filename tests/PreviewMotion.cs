using System;
using System.Reflection;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using System.Windows.Media;

class PreviewMotion
{
    private static void Check(bool value, string message)
    {
        if (!value) throw new Exception(message);
    }

    [STAThread] static void Main(string[] args)
    {
        if (args.Length != 1) throw new Exception("Pass the built BetterMonitor assembly path.");
        Assembly assembly = Assembly.LoadFrom(args[0]);
        CheckPages(assembly);
        Type policy = assembly.GetType("BetterMonitor.PreviewMotionPolicy", true);
        Check((bool)Call(policy, "ShouldRender", true, true), "active preview page should render");
        Check(!(bool)Call(policy, "ShouldRender", false, true), "hidden preview page should stop rendering");
        Check(!(bool)Call(policy, "ShouldRender", true, false), "disabled preview should stop rendering");

        Check((bool)Call(policy, "ShouldAnimate", true, false, false), "animation setting should allow motion without Windows following");
        Check((bool)Call(policy, "ShouldAnimate", true, true, true), "Windows animations should allow followed motion");
        Check(!(bool)Call(policy, "ShouldAnimate", true, true, false), "Windows reduced motion should pause followed motion");
        Check(!(bool)Call(policy, "ShouldAnimate", false, false, true), "disabled animations should pause motion");

        Check((int)Call(policy, "SampleIntervalMilliseconds", 100) == 100, "100 percent sample interval");
        Check((int)Call(policy, "SampleIntervalMilliseconds", 200) == 50, "200 percent samples both 50 ms frames");
        Check((int)Call(policy, "SampleIntervalMilliseconds", 0) > 0, "sample interval must stay positive");
    }

    private static object Field(object obj, string name)
    {
        return obj.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(obj);
    }

    private static void CheckPages(Assembly app)
    {
        var path = Path.Combine(Path.GetTempPath(), "BetterMonitorPreview-" + Guid.NewGuid().ToString("N") + ".png");
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(64, 64, 96, 96, PixelFormats.Bgra32, null, new byte[16384], 256)));
        using (var stream = File.Create(path)) png.Save(stream);
        try {
            var type = app.GetType("BetterMonitor.PluginOptions", true);
            var prefs = Activator.CreateInstance(app.GetType("BetterMonitor.Preferences",true));
            prefs.GetType().GetProperty("IconPath").SetValue(prefs, path);
            var win = (Window)Activator.CreateInstance(type, new object[] { prefs, null });
            try {
                win.ShowActivated = false; win.ShowInTaskbar = false; win.Opacity = 0;
                win.WindowStartupLocation = WindowStartupLocation.Manual; win.Left = -20000; win.Top = -20000;
                win.Show();
                var sections = (System.Collections.IList)Field(win,"_sections");
                Action<int> navigate = i => type.GetMethod("Navigate", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(win, new object[] { sections[i], false });
                var timer = (DispatcherTimer)Field(win,"_activityTimer");
                var decode = (DispatcherTimer)Field(win,"_previewTimer");
                var animations = (CheckBox)Field(win,"_animations");
                ((CheckBox)Field(win,"_followWindows")).IsChecked = false;
                animations.IsChecked = true;
                navigate(4);
                Check(decode.IsEnabled, "Opening Ring and motion directly must load imported media.");
                Check(timer.IsEnabled, "Visible ring should animate.");
                navigate(3);
                Check(!timer.IsEnabled && decode.IsEnabled, "Icon page should retain its pending media load without animating the hidden ring.");
                navigate(4);
                Check(decode.IsEnabled, "Switching preview pages must not cancel decoding.");
                animations.IsChecked = false;
                Check(!timer.IsEnabled, "Reduced motion should stop the native timer.");
                var image = (Image)Field(win,"_activityImage");
                var frame = image.Source;
                ((TextBox)Field(win,"_iconSize")).Text = "48";
                Check(frame != null && image.Source != frame && image.Width == 56, "Static preview should reflect size edits.");
                animations.IsChecked = true;
                win.Hide();
                Check(!timer.IsEnabled, "A hidden window must stop animating.");
                win.Show();
                Check(timer.IsEnabled, "Showing the window must restart the visible preview.");
                navigate(0);
                Check(!timer.IsEnabled && !decode.IsEnabled, "Unrelated pages must not render or decode media.");
            } finally { win.Close(); }
        } finally { File.Delete(path); }
        Console.WriteLine("Direct ring navigation, imported media, static preview edits and hidden timer suspension passed.");
    }

    private static object Call(Type type, string name, params object[] args)
    {
        return type.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, args);
    }
}
