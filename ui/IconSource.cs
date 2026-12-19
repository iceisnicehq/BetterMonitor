using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Web.Script.Serialization;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BetterMonitor
{
    // Character packs are data only. Media files are siblings of character.json.
    internal sealed class IconSource
    {
        private readonly Dictionary<string, byte[][]> _clips = new Dictionary<string, byte[][]>();
        private readonly Dictionary<string, long> _files = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        internal static readonly string[] States = { "idle", "working", "waiting", "finished", "error" };
        private const int MaxBytes = 32 * 1024 * 1024;

        public static void Validate(Preferences draft) { Load(draft); }

        public static IconSource Load(Preferences prefs)
        {
            if (!prefs.UseSpriteSheet) return Load(prefs.IconPath, prefs.WorkingIconPath);
            var sheet = prefs.Sheet;
            if (String.IsNullOrWhiteSpace(sheet.Path)) throw new InvalidDataException("Choose a sprite sheet first.");
            var result = new IconSource();
            result.Watch(sheet.Path);
            var cells = IconMedia.DecodeSheet(sheet.Path, sheet.Columns, sheet.Rows);
            for (int i = 0; i < States.Length; i++) {
                int row = sheet.StateRows[i];
                if (row == 0 && i != 0) continue;
                int count = sheet.FrameCounts[i] == 0 ? sheet.Columns : sheet.FrameCounts[i];
                if (row < 1 || row > sheet.Rows || count < 1 || count > sheet.Columns)
                    throw new InvalidDataException("Check the sprite row and frame count for " + States[i] + ".");
                var clip = new byte[count][];
                Array.Copy(cells, (row - 1) * sheet.Columns, clip, 0, count);
                result._clips[States[i]] = clip;
            }
            return result;
        }
        public static BitmapSource Preview(string path)
        {
            return Bitmap(Load(path, "").Clip("idle")[0]);
        }
        internal static BitmapSource Bitmap(byte[] pixels)
        {
            var image = BitmapSource.Create(64, 64, 96, 96, PixelFormats.Pbgra32, null, pixels, 256);
            image.Freeze();
            return image;
        }

        public byte[][] Clip(string state)
        {
            byte[][] frames;
            return _clips.TryGetValue(state, out frames) || _clips.TryGetValue("idle", out frames) ? frames : null;
        }

        private static long Stamp(string path)
        {
            var file = new FileInfo(IconMedia.LocalPath(path));
            return file.Exists ? file.LastWriteTimeUtc.Ticks ^ file.Length : -1;
        }
        public bool Changed()
        {
            foreach (var item in _files) if (Stamp(item.Key) != item.Value) return true;
            return false;
        }
        private void Watch(string path)
        {
            if (!Path.IsPathRooted(path) || path.StartsWith(@"\\") || new DriveInfo(Path.GetPathRoot(path)).DriveType == DriveType.Network)
                throw new InvalidDataException("Choose a local file.");
            var info = new FileInfo(IconMedia.LocalPath(path));
            if (!info.Exists) throw new FileNotFoundException("Missing icon file " + info.Name);
            if (info.Length > MaxBytes || (info.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Choose a regular file up to 32 MB.");
            _files[path] = Stamp(path);
        }
        public static IconSource Load(string path, string working)
        {
            var result = new IconSource();
            if (!String.IsNullOrWhiteSpace(path)) {
                result.Watch(path);
                switch (Path.GetExtension(path).ToLowerInvariant()) {
                    case ".zip": case ".bmdot": result.ReadArchive(path); break;
                    case ".json": result.ReadManifest(path, true); break;
                    default: result._clips["idle"] = IconMedia.Decode(path, 1, 1); break;
                }
            }
            if (!String.IsNullOrWhiteSpace(working)) {
                var alternative = Load(working, null);
                foreach (var item in alternative._files) result._files[item.Key] = item.Value;
                result._clips["working"] = alternative.Clip("working");
            }
            return result;
        }

        private static string Leaf(string name)
        {
            if (String.IsNullOrWhiteSpace(name) || name.Length > 120 || name != Path.GetFileName(name)
                || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith(".") || name.EndsWith(" "))
                throw new InvalidDataException("Pack files must be at the top level, without folders.");
            return name;
        }

        private void ReadArchive(string path)
        {
            string root = Path.Combine(Path.GetTempPath(), "BetterMonitor-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try {
                using (var stream = File.OpenRead(path))
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Read)) {
                    if (archive.Entries.Count > 10) throw new InvalidDataException("Too many files in character pack.");
                    var buffer = new byte[65536];
                    int remaining = MaxBytes;
                    foreach (var entry in archive.Entries) {
                        string name = Leaf(entry.FullName);
                        if (!Allowed(name)) throw new InvalidDataException("Unexpected file in pack " + name);
                        using (var source = entry.Open())
                        using (var output = new FileStream(Path.Combine(root, name), FileMode.CreateNew, FileAccess.Write)) {
                            int n;
                            while ((n = source.Read(buffer, 0, buffer.Length)) > 0) {
                                if ((remaining -= n) < 0) throw new InvalidDataException("Unpacked icons exceed 32 MB.");
                                output.Write(buffer, 0, n);
                            }
                        }
                    }
                }
                ReadManifest(Path.Combine(root, "character.json"), false);
            } finally { Directory.Delete(root, true); }
        }

        private static bool Allowed(string name)
        {
            return name.Equals("character.json", StringComparison.OrdinalIgnoreCase) ||
                Array.IndexOf(new[] { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".apng", ".svg", ".mp4", ".mov", ".webm", ".mkv", ".avi", ".m4v" }, Path.GetExtension(name).ToLowerInvariant()) >= 0;
        }

        private void ReadManifest(string path, bool watch)
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 16384) throw new InvalidDataException("Include a character.json file up to 16 KB.");
            var json = new JavaScriptSerializer { RecursionLimit = 8, MaxJsonLength = 16384 };
            var doc = json.Deserialize<Dictionary<string, object>>(File.ReadAllText(path));
            object value;
            if (doc == null || !doc.TryGetValue("version", out value) || !Object.Equals(value, 1)
                || !doc.TryGetValue("states", out value)) throw new InvalidDataException("Expected version 1 and states in character.json.");
            var states = value as Dictionary<string, object>;
            if (states == null || !states.ContainsKey("idle")) throw new InvalidDataException("The pack needs an idle icon.");
            foreach (string state in States) {
                if (!states.TryGetValue(state, out value)) continue;
                string file = value as string;
                int columns = 1, rows = 1;
                var sheet = value as Dictionary<string, object>;
                if (sheet != null) {
                    file = sheet["file"] as string;
                    columns = (int)sheet["columns"]; rows = (int)sheet["rows"];
                    if (columns < 1 || rows < 1 || (long)columns * rows > 60) throw new InvalidDataException("Use 1 to 60 sprite cells.");
                }
                if (!Allowed(Leaf(file)) || Path.GetExtension(file).Equals(".json", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Unsupported media for " + state);
                string media = Path.Combine(Path.GetDirectoryName(path), file);
                if (watch) Watch(media);
                _clips[state] = IconMedia.Decode(media, columns, rows);
            }
        }
    }
}
