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

        public static void Validate(Preferences draft) { Load(draft, false); }

        public static bool SameConfiguration(Preferences a, Preferences b)
        {
            if (a == null || b == null || a.UseSpriteSheet != b.UseSpriteSheet) return false;
            if (a.UseSpriteSheet) {
                var x = a.Sheet ?? new SpriteLayout(); var y = b.Sheet ?? new SpriteLayout();
                return SamePath(x.Path, y.Path) && x.Columns == y.Columns && x.Rows == y.Rows &&
                    SameArray(x.StateRows, y.StateRows) && SameArray(x.FrameCounts, y.FrameCounts);
            }
            return SamePath(a.IconPath, b.IconPath) && SamePath(a.WorkingIconPath, b.WorkingIconPath) &&
                SamePaths(a.IdleGifs, b.IdleGifs) && SamePaths(a.WorkingGifs, b.WorkingGifs) &&
                a.ShuffleIdle == b.ShuffleIdle && a.ShuffleWorking == b.ShuffleWorking;
        }

        private static bool SameArray(int[] a, int[] b)
        {
            if (a == null) a = new int[0]; if (b == null) b = new int[0];
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
        private static bool SamePaths(string[] a, string[] b)
        {
            if (a == null) a = new string[0]; if (b == null) b = new string[0];
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (!SamePath(a[i], b[i])) return false;
            return true;
        }
        private static bool SamePath(string a, string b)
        {
            if (String.IsNullOrWhiteSpace(a) || String.IsNullOrWhiteSpace(b))
                return String.IsNullOrWhiteSpace(a) && String.IsNullOrWhiteSpace(b);
            try { return String.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
            catch { return String.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        }

        public static IconSource Load(Preferences prefs) { return Load(prefs, false); }
        internal static IconSource Load(Preferences prefs, bool skipInvalidExtras)
        {
            if (!prefs.UseSpriteSheet) {
                var media = Load(prefs.IconPath, prefs.WorkingIconPath);
                media.AddGifs("idle", prefs.IconPath, prefs.IdleGifs, prefs.ShuffleIdle, skipInvalidExtras);
                media.AddGifs("working", prefs.WorkingIconPath, prefs.WorkingGifs, prefs.ShuffleWorking, skipInvalidExtras);
                return media;
            }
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

        private readonly Dictionary<string, GifPlaylist> _lists = new Dictionary<string, GifPlaylist>();
        private string _previousState;

        private void AddGifs(string state, string primary, string[] paths, bool shuffle, bool skipInvalid)
        {
            if (paths == null || paths.Length == 0) return;
            var clips = new List<byte[][]>();
            byte[][] first;
            bool hasPrimary = _clips.TryGetValue(state, out first);
            if (hasPrimary) clips.Add(first);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!String.IsNullOrWhiteSpace(primary)) seen.Add(Path.GetFullPath(primary));
            foreach (var path in paths) {
                if (String.IsNullOrWhiteSpace(path) || !seen.Add(Path.GetFullPath(path))) continue;
                if (clips.Count >= 12) throw new InvalidDataException("Choose up to 12 clips per state.");
                if (!String.Equals(Path.GetExtension(path), ".gif", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Additional files must be GIFs.");
                try {
                    Watch(path);
                    clips.Add(IconMedia.Decode(path));
                } catch {
                    if (!skipInvalid || !hasPrimary) throw;
                    if (!_files.ContainsKey(path)) _files[path] = Stamp(path);
                }
            }
            if (clips.Count == 0) return;
            _clips[state] = clips[0];
            if (clips.Count > 1) _lists[state] = new GifPlaylist(clips.ToArray(), shuffle);
        }

        public bool HasFinished { get { return _clips.ContainsKey("finished"); } }
        public bool HasError { get { return _clips.ContainsKey("error"); } }

        public byte[] Frame(string state, long elapsed, int speed, WorkingPlayback mode, int pause)
        {
            bool restart = state != _previousState;
            _previousState = state;
            var frames = Clip(state);
            if (frames == null) return null;
            bool working = state == "working";
            if (!working) mode = WorkingPlayback.Loop;
            GifPlaylist list;
            string key = _clips.ContainsKey(state) ? state : "idle";
            if (_lists.TryGetValue(key, out list))
                return list.Frame(elapsed, speed, mode, pause, restart) ?? (Clip("idle") ?? frames)[0];
            int index = IconPublisher.WorkingIndex(mode, pause, speed, elapsed, frames.Length);
            return index < 0 ? (Clip("idle") ?? frames)[0] : frames[index];
        }

        private static long Stamp(string path)
        {
            try {
                var file = new FileInfo(IconMedia.LocalPath(path));
                return file.Exists ? file.LastWriteTimeUtc.Ticks ^ file.Length : -1;
            } catch { return -1; }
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

    // One shuffled pass visits every clip. Keep the last selection across
    // sessions to avoid repeats at the boundary between two passes.
    internal sealed class GifPlaylist
    {
        private readonly byte[][][] _clips;
        private readonly int[] _order;
        private readonly Random _random;
        private int _next, _current = -1;
        private long _start, _lastElapsed;

        internal GifPlaylist(byte[][][] clips, bool shuffle)
        {
            _clips = clips;
            _order = new int[clips.Length];
            _next = clips.Length;
            if (shuffle) _random = new Random(Guid.NewGuid().GetHashCode());
        }

        private void Advance()
        {
            if (_next == _order.Length) {
                _next = 0;
                for (int i = 0; i < _order.Length; i++) _order[i] = i;
                if (_random != null) {
                    for (int i = _order.Length - 1; i > 0; i--) {
                        int j = _random.Next(i + 1);
                        int tmp = _order[i]; _order[i] = _order[j]; _order[j] = tmp;
                    }
                    if (_order.Length > 1 && _order[0] == _current) {
                        _order[0] = _order[1]; _order[1] = _current;
                    }
                }
            }
            _current = _order[_next++];
        }

        internal byte[] Frame(long elapsed, int speed, WorkingPlayback mode, int pause, bool restart)
        {
            if (mode == WorkingPlayback.Off) return null;
            if (_current < 0 || restart || elapsed < _lastElapsed) {
                Advance();
                _start = 0;
            }
            _lastElapsed = elapsed;
            var clip = _clips[_current];
            long duration = (clip.Length * 10000L + speed - 1) / speed;
            // Keep a still image legible alongside animated files.
            if (clip.Length == 1) duration = 1000;
            long age = elapsed - _start;
            if (age >= duration) {
                if (mode == WorkingPlayback.Once) return null;
                long interval = duration + (mode == WorkingPlayback.Timed ? pause * 60000L : 0);
                if (age < interval) return null;
                Advance();
                clip = _clips[_current];
                _start = elapsed;
                age = 0;
            }
            return clip[Math.Min(clip.Length - 1, (int)(age * speed / 10000))];
        }
    }
}
