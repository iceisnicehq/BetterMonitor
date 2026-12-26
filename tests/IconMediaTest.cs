using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.IO.MemoryMappedFiles;
using System.Threading;
using BetterMonitor;

class IconMediaTest
{
    static void Check(bool ok, string description)
    {
        if (!ok) throw new Exception(description);
    }
    static void CheckPlaylist()
    {
        var clips = new byte[3][][];
        for (byte i = 0; i < clips.Length; i++)
            clips[i] = new[] { new byte[] { i, 0 }, new byte[] { i, 1 } };
        var shuffled = new GifPlaylist(clips, true);
        int last = -1;
        for (int pass = 0; pass < 20; pass++) {
            int mask = 0;
            for (int j = 0; j < 3; j++) {
                int t = (pass * 3 + j) * 200;
                var a = shuffled.Frame(t, 100, WorkingPlayback.Loop, 1, false);
                var b = shuffled.Frame(t + 100, 100, WorkingPlayback.Loop, 1, false);
                Check(a[0] != last && a[0] == b[0] && a[1] == 0 && b[1] == 1, "full GIF, no repeat");
                mask |= 1 << a[0];
                last = a[0];
            }
            Check(mask == 7, "every GIF per pass");
        }
        var ordered = new GifPlaylist(clips, false);
        Check(ordered.Frame(0, 100, WorkingPlayback.Timed, 1, false)[0] == 0, "primary first");
        Check(ordered.Frame(60199, 100, WorkingPlayback.Timed, 1, false) == null, "list pause");
        Check(ordered.Frame(60200, 100, WorkingPlayback.Timed, 1, false)[0] == 1, "next timed GIF");
        Check(ordered.Frame(0, 100, WorkingPlayback.Once, 1, true)[0] == 2, "next session");
        Check(ordered.Frame(60000, 100, WorkingPlayback.Once, 1, false) == null, "once per session");
        Check(ordered.Frame(0, 100, WorkingPlayback.Off, 1, true) == null, "disabled");
    }

    static void WaitForPixels(IconPublisher pub, Preferences prefs, int count, Func<byte[], bool> predicate, string label)
    {
        for (int i = 0; i < 180; i++) {
            pub.Update(prefs, count, true);
            if (pub.CurrentPixels != null && predicate(pub.CurrentPixels)) return;
            Thread.Sleep(20);
        }
        throw new Exception(label);
    }

    static void Main(string[] args)
    {
        CheckPlaylist();
        Check(IconPublisher.WorkingIndex(WorkingPlayback.Timed, 3, 100, 0, 7) == 0, "start");
        Check(IconPublisher.WorkingIndex(WorkingPlayback.Timed, 3, 100, 699, 7) == 6, "last frame");
        Check(IconPublisher.WorkingIndex(WorkingPlayback.Timed, 3, 100, 700, 7) == -1, "rest");
        Check(IconPublisher.WorkingIndex(WorkingPlayback.Timed, 3, 100, 180699, 7) == -1, "full pause");
        Check(IconPublisher.WorkingIndex(WorkingPlayback.Timed, 3, 100, 180700, 7) == 0, "replay");
        Check(IconPublisher.WorkingIndex(WorkingPlayback.Timed, 1, 200, 60350, 7) == 0, "speed-independent pause");
        Check(IconPublisher.WorkingIndex(WorkingPlayback.Once, 1, 100, 600000, 7) == -1, "once");
        Check(IconPublisher.WorkingIndex(WorkingPlayback.Off, 1, 100, 0, 7) == -1, "off");
        Check(IconPublisher.WorkingIndex(WorkingPlayback.Loop, 1, 100, 800, 7) == 1, "loop");
        Check(IconPublisher.WorkingIndex(WorkingPlayback.Timed, 1, 100, 800, 1) == 0, "still icon");
        string dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        string png = Path.Combine(dir, "grid.png"), svg = Path.Combine(dir, "test.svg");
        int center = (32 * 64 + 32) * 4;
        try {
            using (var image = new Bitmap(100, 50))
            using (var g = Graphics.FromImage(image)) {
                g.Clear(Color.FromArgb(128, 255, 0, 0));
                g.FillRectangle(Brushes.Blue, 50, 0, 50, 50);
                image.Save(png, ImageFormat.Png);
            }
            var prefsSheet = new Preferences { UseSpriteSheet = true, IconPath = "missing.png", WorkingIconPath = "missing.gif" };
            var sheet = prefsSheet.Sheet;
            sheet.Path = png;
            sheet.Columns = 10; sheet.Rows = 10;
            sheet.StateRows = new[] { 10, 2, 0, 5, 1 };
            sheet.FrameCounts = new[] { 4, 7, 0, 1, 0 };
            string atlas = Path.Combine(dir, "atlas.png");
            try {
                using (var grid = new Bitmap(100, 100))
                using (var g = Graphics.FromImage(grid)) {
                    g.Clear(Color.Red);
                    g.FillRectangle(Brushes.Blue, 0, 10, 100, 10);
                    g.FillRectangle(Brushes.Lime, 60, 10, 10, 10);
                    grid.Save(atlas, ImageFormat.Png);
                }
                sheet.Path = atlas;
                var sprite = IconSource.Load(prefsSheet);
                Check(sprite.Clip("idle").Length == 4 && sprite.Clip("idle")[0][center+2] == 255, "last sheet row");
                Check(sprite.Clip("working").Length == 7 && sprite.Clip("working")[0][center] == 255 &&
                    sprite.Clip("working")[6][center+1] == 255, "sheet frame order");
                Check(sprite.Clip("waiting") == sprite.Clip("idle") && sprite.Clip("finished").Length == 1 &&
                    sprite.Clip("error").Length == 10, "fallback, trim and all frames");
                sheet.Columns = 3;
                try { IconSource.Load(prefsSheet); throw new Exception("uneven grid accepted"); } catch (InvalidDataException) {}
                sheet.Columns = 60; sheet.Rows = 60;
                try { IconSource.Load(prefsSheet); throw new Exception("oversize grid accepted"); } catch (InvalidDataException) {}
            } finally { File.Delete(atlas); }
            var frames = IconMedia.Decode(png, 2, 1);
            Check(frames.Length == 2 && frames[0].Length == 16384, "grid");
            Check(frames[0][center+2] == 128 && frames[0][center+3] == 128 && frames[1][center] == 255, "PBGRA");
            Check(IconMedia.Decode(png)[0][3] == 0, "letterbox");
            try { IconMedia.Decode(png, 3, 1); throw new Exception("grid accepted"); } catch (InvalidDataException) {}
            File.WriteAllText(svg, "<svg viewBox='0 0 10 5'><path fill='#00ff00' d='M0 0H10V5H0Z'/></svg>");
            var pixels = IconMedia.Decode(svg)[0];
            Check(pixels[3] == 0 && pixels[center+1] == 255, "svg");
            File.WriteAllText(svg, "<svg viewBox='0 0 1 1'><image href='https://invalid.invalid/'/></svg>");
            try { IconMedia.Decode(svg); throw new Exception("external SVG accepted"); } catch (InvalidDataException) {}
            var manifest = Path.Combine(dir, "character.json");
            var pack = Path.Combine(dir, "icon.bmdot");
            File.WriteAllText(manifest, @"{""version"":1,""states"":{""idle"":{""file"":""grid.png"",""columns"":2,""rows"":1},""working"":""grid.png""}}");
            using (var zip = new ZipArchive(File.Create(pack), ZipArchiveMode.Create)) {
                foreach (var file in new[] { manifest, png })
                    using (var dst = zip.CreateEntry(Path.GetFileName(file)).Open())
                    using (var src = File.OpenRead(file)) src.CopyTo(dst);
            }
            Check(IconSource.Preview(pack).IsFrozen, "portable preview");
            var source = IconSource.Load(manifest, "");
            Check(!source.Changed() && source.Clip("idle").Length == 2 && source.Clip("working").Length == 1, "states");
            using (var map = MemoryMappedFile.CreateNew(null, IconPublisher.MapSize))
            using (var view = map.CreateViewAccessor()) {
                var pub = new IconPublisher(view);
                var prefs = new Preferences { IconPath = manifest, ShowQuotaRing = false };
                for (int i = 0; i < 100 && view.ReadInt32(148) == 0; ++i) {
                    pub.Update(prefs, 0, false);
                    Thread.Sleep(20);
                }
                Check(view.ReadInt32(148) == 1 && view.ReadInt32(140) == 0 && view.ReadByte(152+center+2) == 128, "idle transmission");
                int first = view.ReadInt32(124);
                pub.Update(prefs, 1, false);
                Check(view.ReadInt32(124) != first && (view.ReadInt32(124) & 1) == 0, "working transmission");
                File.WriteAllText(manifest, @"{""version"":1,""states"":{""idle"":""grid.png""}}");
                Check(source.Changed(), "file watch");
                int working = view.ReadInt32(124);
                for (int i = 0; i < 170 && view.ReadInt32(124) == working; ++i) {
                    pub.Update(prefs, 1, false);
                    Thread.Sleep(20);
                }
                Check(view.ReadInt32(124) != working, "hot reload");
            }
            using (var map = MemoryMappedFile.CreateNew(null, IconPublisher.MapSize))
            using (var view = map.CreateViewAccessor()) {
                var pub = new IconPublisher(view);
                var loading = new Preferences { IconPath = png, IconAutoReload = false };
                pub.Update(loading, 0, false);
                var equivalent = loading.Clone(); equivalent.GlowColor = "#123456";
                WaitForPixels(pub, equivalent, 0, p => p.Length == 16384, "equivalent cloned preferences accept in-flight load");
            }
            using (var map = MemoryMappedFile.CreateNew(null, IconPublisher.MapSize))
            using (var view = map.CreateViewAccessor()) {
                var pub = new IconPublisher(view);
                var loading = new Preferences { IconPath = png, IconAutoReload = false };
                pub.Update(loading, 0, false);
                WaitForPixels(pub, loading, 0, p => p.Length == 16384, "media loaded before clear");
                var cleared = new Preferences { IconAutoReload = false };
                pub.Update(cleared, 0, false);
                Check(pub.CurrentPixels == null && view.ReadInt32(148) == 0, "clearing media immediately drops cached pixels");
            }
            using (var map = MemoryMappedFile.CreateNew(null, IconPublisher.MapSize))
            using (var view = map.CreateViewAccessor()) {
                var pub = new IconPublisher(view);
                var loading = new Preferences { IconPath = png, IconAutoReload = false };
                pub.Update(loading, 0, false);
                var cleared = new Preferences { IconAutoReload = false };
                pub.Update(cleared, 0, false);
                for (int i = 0; i < 30; i++) {
                    Thread.Sleep(20);
                    pub.Update(cleared, 0, false);
                }
                Check(pub.CurrentPixels == null && view.ReadInt32(148) == 0, "cleared preferences reject stale in-flight load");
            }
            var cosmeticA = new Preferences { IconPath = png, IconAutoReload = true };
            var cosmeticB = cosmeticA.Clone(); cosmeticB.GlowColor = "#123456";
            Check(IconSource.SameConfiguration(cosmeticA, cosmeticB), "cosmetic preferences keep media config");
            cosmeticB.IdleGifs = new[] { Path.Combine(dir, "missing.gif") };
            Check(!IconSource.SameConfiguration(cosmeticA, cosmeticB), "new playlist is a media change");
            var runtimePrefs = new Preferences { IconPath = png, IdleGifs = new[] { Path.Combine(dir, "broken.gif") } };
            bool rejected = false;
            try { IconSource.Validate(runtimePrefs); } catch (Exception) { rejected = true; }
            Check(rejected, "strict media validation rejects missing extra");
            var tolerant = IconSource.Load(runtimePrefs, true);
            Check(tolerant.Clip("idle") != null && !tolerant.Changed(), "runtime skips broken extra with valid primary");
            File.WriteAllText(runtimePrefs.IdleGifs[0], "restored");
            Check(tolerant.Changed(), "skipped extra is watched and recovers when restored");

            string playbackAtlas = Path.Combine(dir, "playback.png");
            using (var grid = new Bitmap(128, 128))
            using (var g = Graphics.FromImage(grid)) {
                g.Clear(Color.Black); g.FillRectangle(Brushes.Red, 0, 0, 64, 64);
                g.FillRectangle(Brushes.Blue, 0, 64, 64, 64); g.FillRectangle(Brushes.Green, 64, 64, 64, 64);
                grid.Save(playbackAtlas, ImageFormat.Png);
            }
            using (var map = MemoryMappedFile.CreateNew(null, IconPublisher.MapSize))
            using (var view = map.CreateViewAccessor()) {
                var pub = new IconPublisher(view);
                var prefs = new Preferences { UseSpriteSheet = true, WorkingMode = WorkingPlayback.Once, IconSpeed = 100, IconAutoReload = true };
                prefs.Sheet.Path = playbackAtlas; prefs.Sheet.Columns = 2; prefs.Sheet.Rows = 2;
                prefs.Sheet.StateRows = new[] { 1, 2, 0, 0, 0 }; prefs.Sheet.FrameCounts = new[] { 1, 2, 0, 0, 0 };
                WaitForPixels(pub, prefs, 1, p => p[center] == 255, "working sprite loaded");
                Thread.Sleep(300);
                pub.Update(prefs, 1, true);
                Check(pub.CurrentPixels[center+2] == 255, "Once playlist finishes to idle clip");
                var changed = prefs.Clone(); changed.GlowColor = "#123456";
                pub.Update(changed, 1, true);
                Thread.Sleep(100);
                pub.Update(changed, 1, true);
                Check(pub.CurrentPixels[center+2] == 255, "cosmetic save preserves completed Once playback");
            }
            using (var map = MemoryMappedFile.CreateNew(null, IconPublisher.MapSize))
            using (var view = map.CreateViewAccessor()) {
                var pub = new IconPublisher(view);
                var prefs = new Preferences { UseSpriteSheet = true, IconAutoReload = true };
                prefs.Sheet.Path = playbackAtlas; prefs.Sheet.Columns = 2; prefs.Sheet.Rows = 2;
                prefs.Sheet.StateRows = new[] { 1, 0, 0, 0, 2 }; prefs.Sheet.FrameCounts = new[] { 1, 0, 0, 0, 1 };
                WaitForPixels(pub, prefs, 0, p => p[center+2] == 255, "idle pose before failed reload");
                File.Delete(playbackAtlas);
                WaitForPixels(pub, prefs, 0, p => p[center] == 255, "a configured error pose must remain usable after reload failure");
            }
            File.Delete(pack);
            using (var zip = new ZipArchive(File.Create(pack), ZipArchiveMode.Create))
                zip.CreateEntry("../escape.png");
            try { IconSource.Load(pack, ""); throw new Exception("traversal accepted"); } catch (InvalidDataException) {}
            File.Delete(pack);
            File.Delete(manifest);
            foreach (string path in args) {
                var clip = IconMedia.Decode(path);
                Console.WriteLine("{0} {1} {2}", path, clip.Length, clip[0][center+3]);
                Check(clip.Length > 0 && clip.Length <= 60 && clip[0].Length == 16384, "clip");
            }
            Console.WriteLine("IconMedia tests passed");
        } finally {
            File.Delete(Path.Combine(dir, "character.json"));
            File.Delete(Path.Combine(dir, "icon.bmdot"));
            File.Delete(png);
            File.Delete(svg);
            File.Delete(Path.Combine(dir, "broken.gif"));
            File.Delete(Path.Combine(dir, "playback.png"));
            Directory.Delete(dir);
        }
    }
}
