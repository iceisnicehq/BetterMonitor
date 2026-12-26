using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BetterMonitor
{
    internal sealed class DotAppearance
    {
        private const int Width = 96;
        private const int Height = 104;
        private const int RgbaLength = Width * Height * 4;
        private const int MaxJsonLength = 750000;
        private static readonly JavaScriptSerializer Serializer = new JavaScriptSerializer();
        private readonly byte[][] _rgbaFrames;

        internal string Name { get; private set; }
        internal BitmapSource[] Frames { get; private set; }

        private DotAppearance(string name, byte[][] rgbaFrames)
        {
            Name = name;
            _rgbaFrames = rgbaFrames;
            Frames = new BitmapSource[rgbaFrames.Length];
            for (int i = 0; i < rgbaFrames.Length; i++) Frames[i] = MakeBitmap(rgbaFrames[i]);
        }

        internal static DotAppearance FromJson(string json)
        {
            if (json == null || json.Length > MaxJsonLength) return null;
            try {
                IDictionary<string, object> root = Serializer.DeserializeObject(json) as IDictionary<string, object>;
                if (root == null) return null;
                object rawName, rawFrames;
                if (!root.TryGetValue("name", out rawName) || !(rawName is string) ||
                    !root.TryGetValue("frames", out rawFrames)) return null;
                string name = CleanName((string)rawName);
                if (name == null) return null;
                IList frames = rawFrames as IList;
                if (frames == null || frames.Count < 1 || frames.Count > 12) return null;
                byte[][] pixels = new byte[frames.Count][];
                for (int i = 0; i < frames.Count; i++) {
                    string encoded = frames[i] as string;
                    if (encoded == null || encoded.Length != ((RgbaLength + 2) / 3) * 4) return null;
                    byte[] data = Convert.FromBase64String(encoded);
                    if (data.Length != RgbaLength || !String.Equals(Convert.ToBase64String(data), encoded, StringComparison.Ordinal)) return null;
                    pixels[i] = data;
                }
                return new DotAppearance(name, pixels);
            } catch (Exception) {
                return null;
            }
        }

        internal static DotAppearance Load()
        {
            return Load(CachePath());
        }

        internal static DotAppearance Load(string path)
        {
            try {
                string json = ReadLimited(path);
                return FromJson(json);
            } catch (Exception) {
                return null;
            }
        }

        internal void Save()
        {
            Save(CachePath());
        }

        internal void Save(string path)
        {
            if (String.IsNullOrEmpty(path)) throw new ArgumentException("A cache path is required.", "path");
            string directory = Path.GetDirectoryName(Path.GetFullPath(path));
            Directory.CreateDirectory(directory);
            string[] encoded = new string[_rgbaFrames.Length];
            for (int i = 0; i < encoded.Length; i++) encoded[i] = Convert.ToBase64String(_rgbaFrames[i]);
            Dictionary<string, object> cache = new Dictionary<string, object>();
            cache.Add("name", Name);
            cache.Add("frames", encoded);
            string json = Serializer.Serialize(cache);
            if (json.Length > MaxJsonLength) throw new InvalidDataException("Appearance cache is too large.");
            byte[] bytes = new UTF8Encoding(false).GetBytes(json);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                using (FileStream stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else {
                    try { File.Move(temporary, path); }
                    catch (IOException) {
                        if (!File.Exists(path)) throw;
                        File.Replace(temporary, path, null);
                    }
                }
            } finally {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        internal static void Clear()
        {
            Clear(CachePath());
        }

        internal static void Clear(string path)
        {
            if (String.IsNullOrEmpty(path)) throw new ArgumentException("A cache path is required.", "path");
            if (File.Exists(path)) File.Delete(path);
        }

        private static string CachePath()
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(root, "BetterMonitor", "DotAppearance.json");
        }

        private static string ReadLimited(string path)
        {
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                if (stream.Length > MaxJsonLength) throw new InvalidDataException("Appearance cache is too large.");
                using (MemoryStream copy = new MemoryStream()) {
                    byte[] buffer = new byte[8192];
                    int count;
                    while ((count = stream.Read(buffer, 0, buffer.Length)) != 0) {
                        if (copy.Length + count > MaxJsonLength) throw new InvalidDataException("Appearance cache is too large.");
                        copy.Write(buffer, 0, count);
                    }
                    return new UTF8Encoding(false, true).GetString(copy.ToArray());
                }
            }
        }

        private static string CleanName(string value)
        {
            for (int i = 0; i < value.Length; i++) {
                if (Char.IsControl(value[i]) || value[i] == '\r' || value[i] == '\n') return null;
            }
            string name = value.Trim().Normalize(NormalizationForm.FormC);
            int count = 0;
            for (int i = 0; i < name.Length; i++) {
                char ch = name[i];
                if (Char.IsControl(ch) || ch == '\r' || ch == '\n') return null;
                if (Char.IsHighSurrogate(ch)) {
                    if (i + 1 >= name.Length || !Char.IsLowSurrogate(name[i + 1])) return null;
                    i++;
                } else if (Char.IsLowSurrogate(ch)) return null;
                count++;
                if (count > 40) return null;
            }
            return count == 0 ? null : name;
        }

        private static BitmapSource MakeBitmap(byte[] rgba)
        {
            byte[] bgra = new byte[RgbaLength];
            for (int i = 0; i < rgba.Length; i += 4) {
                int alpha = rgba[i + 3];
                bgra[i] = (byte)((rgba[i + 2] * alpha + 127) / 255);
                bgra[i + 1] = (byte)((rgba[i + 1] * alpha + 127) / 255);
                bgra[i + 2] = (byte)((rgba[i] * alpha + 127) / 255);
                bgra[i + 3] = (byte)alpha;
            }
            BitmapSource bitmap = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Pbgra32, null, bgra, Width * 4);
            bitmap.Freeze();
            return bitmap;
        }
    }
}
