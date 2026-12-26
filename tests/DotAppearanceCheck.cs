using System;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BetterMonitor;

internal static class DotAppearanceCheck
{
    private const int PixelBytes = 96 * 104 * 4;

    [STAThread]
    private static int Main()
    {
        string directory = Path.Combine(Path.GetTempPath(), "BetterMonitor-DotAppearanceCheck-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "cache.json");
        try {
            byte[] pixels = new byte[PixelBytes];
            pixels[0] = 255; pixels[1] = 40; pixels[2] = 20; pixels[3] = 128;
            string frame = Convert.ToBase64String(pixels);
            string valid = "{\"name\":\"  Тест 😀  \",\"frames\":[\"" + frame + "\"],\"ignored\":{\"url\":\"secret\"}}";
            DotAppearance appearance = DotAppearance.FromJson(valid);
            Check(appearance != null, "valid JSON accepted");
            Check(appearance.Name == "Тест 😀", "name trimmed and international text retained");
            Check(appearance.Frames.Length == 1 && appearance.Frames[0].IsFrozen, "frame count and frozen bitmap");
            Check(appearance.Frames[0].Format == PixelFormats.Pbgra32, "Pbgra32 format");
            byte[] bgra = new byte[4];
            appearance.Frames[0].CopyPixels(new System.Windows.Int32Rect(0, 0, 1, 1), bgra, 4, 0);
            Check(bgra[0] == 10 && bgra[1] == 20 && bgra[2] == 128 && bgra[3] == 128, "straight RGBA correctly premultiplied and reordered");

            appearance.Save(path);
            DotAppearance loaded = DotAppearance.Load(path);
            Check(loaded != null && loaded.Name == appearance.Name && loaded.Frames.Length == 1, "cache round trip");
            string saved = File.ReadAllText(path, Encoding.UTF8);
            Check(saved.IndexOf("ignored", StringComparison.Ordinal) < 0 && saved.IndexOf("secret", StringComparison.Ordinal) < 0, "extra JSON fields discarded");

            Check(DotAppearance.FromJson(null) == null, "null rejected");
            Check(DotAppearance.FromJson("[]") == null, "non-object rejected");
            Check(DotAppearance.FromJson("{\"name\":\"x\",\"frames\":[]}") == null, "empty frame list rejected");
            Check(DotAppearance.FromJson("{\"name\":\"x\",\"frames\":[\"" + frame + "\",\"" + frame + "\",\"" + frame + "\",\"" + frame + "\",\"" + frame + "\",\"" + frame + "\",\"" + frame + "\",\"" + frame + "\",\"" + frame + "\",\"" + frame + "\",\"" + frame + "\",\"" + frame + "\",\"" + frame + "\"]}") == null, "more than twelve frames rejected");
            Check(BadName(""), "empty name rejected");
            Check(BadName("\nname"), "line break rejected");
            Check(BadName("name\u0001"), "control character rejected");
            Check(BadName(new string('x', 41)), "long name rejected");
            Check(DotAppearance.FromJson("{\"name\":\"x\",\"frames\":[\"" + frame.Substring(0, frame.Length - 4) + "!!!!\"]}") == null, "bad base64 rejected");
            Check(DotAppearance.FromJson("{\"name\":\"x\",\"frames\":[\"" + frame.Substring(0, frame.Length - 4) + "\\n\"]}") == null, "noncanonical base64 rejected");
            Check(DotAppearance.FromJson(new string(' ', 750001)) == null, "oversized JSON rejected");

            File.WriteAllText(path, new string(' ', 750001), Encoding.UTF8);
            Check(DotAppearance.Load(path) == null, "oversized cache rejected");
            File.WriteAllText(path, "{invalid", Encoding.UTF8);
            Check(DotAppearance.Load(path) == null, "malformed cache rejected");
            DotAppearance.Clear(path);
            Check(!File.Exists(path), "test cache cleared");
            Console.WriteLine("DotAppearance checks passed.");
            return 0;
        } catch (Exception ex) {
            Console.Error.WriteLine(ex.Message);
            return 1;
        } finally {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static bool BadName(string name)
    {
        string json = "{\"name\":" + new JavaScriptSerializer().Serialize(name) + ",\"frames\":[\"" + Convert.ToBase64String(new byte[PixelBytes]) + "\"]}";
        return DotAppearance.FromJson(json) == null;
    }

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException("Failed: " + description);
    }
}
