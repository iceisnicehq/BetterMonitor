using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Xml;
using W = System.Windows;
using Media = System.Windows.Media;
using Imaging = System.Windows.Media.Imaging;

namespace BetterMonitor
{
    internal static class IconMedia
    {
        private const int Size = 64, FrameBytes = Size * Size * 4, Limit = 60;

        internal static string LocalPath(string path)
        {
            path = Path.GetFullPath(path);
            if (path.StartsWith(@"\\") || path.IndexOf(':', 2) >= 0 ||
                new DriveInfo(Path.GetPathRoot(path)).DriveType == DriveType.Network)
                throw new InvalidDataException("Choose a local file.");
            var parts = new Stack<string>();
            for (string part = path; part != null; part = Path.GetDirectoryName(part)) parts.Push(part);
            foreach (string part in parts)
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Choose a local file outside linked folders.");
            return path;
        }

        public static byte[][] Decode(string path, int columns = 1, int rows = 1)
        {
            if (columns < 1 || rows < 1 || (long)columns * rows > Limit)
                throw new InvalidDataException("Choose a grid of 1 to 60 cells.");
            path = LocalPath(path);
            using (var stream = File.OpenRead(path)) {
                if (stream.Length == 0 || stream.Length > 32 * 1024 * 1024)
                    throw new InvalidDataException("Choose a nonempty file up to 32 MB.");
                string ext = Path.GetExtension(path).ToLowerInvariant();
                string format;
                switch (ext) {
                    case ".png":
                        if (HasAnimation(stream)) { format = "apng"; break; }
                        goto case ".jpg";
                    case ".jpg": case ".jpeg": case ".gif": case ".bmp":
                        stream.Position = 0;
                        return Raster(stream, columns, rows);
                    case ".svg": format = "svg"; break;
                    case ".apng": format = "apng"; break;
                    case ".webp":
                        format = IsAnimatedWebP(stream) ? "webp_anim" : "webp_pipe";
                        break;
                    case ".mp4": case ".mov": case ".m4v": format = "mov"; break;
                    case ".webm": case ".mkv": format = "matroska"; break;
                    case ".avi": format = "avi"; break;
                    default: throw new InvalidDataException("Unsupported icon file type.");
                }
                if (columns * rows != 1)
                    throw new InvalidDataException("Use a PNG, JPEG, BMP or GIF for a sprite sheet.");
                if (format == "svg") return new[] { Svg(stream) };
                return Ffmpeg(path, format);
            }
        }

        public static byte[][] DecodeSheet(string path, int columns, int rows)
        {
            if (columns < 1 || columns > 60 || rows < 1 || rows > 60 || (long)columns * rows > 600)
                throw new InvalidDataException("Choose 1 to 60 columns and rows, with at most 600 cells.");
            path = LocalPath(path);
            using (var stream = File.OpenRead(path)) {
                if (stream.Length == 0 || stream.Length > 32 * 1024 * 1024)
                    throw new InvalidDataException("Choose a nonempty file up to 32 MB.");
                switch (Path.GetExtension(path).ToLowerInvariant()) {
                    case ".png":
                        if (HasAnimation(stream))
                            throw new InvalidDataException("Choose a static image for a sprite sheet.");
                        stream.Position = 0;
                        return Raster(stream, columns, rows, true);
                    case ".jpg": case ".jpeg": case ".bmp": case ".gif":
                        return Raster(stream, columns, rows, true);
                    case ".webp":
                        if (IsAnimatedWebP(stream))
                            throw new InvalidDataException("Choose a static image for a sprite sheet.");
                        // Decode the original dimensions before cutting the sheet into cells.
                        using (var png = FfmpegOutput(path, "webp_pipe", "-frames:v 1 -c:v png -threads 1 -f image2pipe pipe:1", 70 * 1024 * 1024)) {
                            png.Position = 0;
                            return Raster(png, columns, rows, true);
                        }
                    default: throw new InvalidDataException("Choose a static PNG, JPEG, BMP, GIF or WebP image.");
                }
            }
        }

        private static bool IsAnimatedWebP(Stream stream)
        {
            stream.Position = 12;
            if (new BinaryReader(stream).ReadUInt32() != 0x58385056) return false; // VP8X
            stream.Position = 20;
            return (stream.ReadByte() & 2) != 0;
        }

        private static bool HasAnimation(Stream stream)
        {
            var reader = new BinaryReader(stream);
            stream.Position = 8;
            for (int i = 0; i < 4096 && stream.Position + 8 <= stream.Length; i++) {
                uint length = (uint)System.Net.IPAddress.NetworkToHostOrder(reader.ReadInt32());
                uint type = reader.ReadUInt32();
                if (type == 0x4c546361) return true; // acTL precedes IDAT
                if (type == 0x54414449) return false;
                stream.Position += length + 4L;
            }
            throw new InvalidDataException("Invalid PNG header.");
        }

        private static byte[][] Raster(Stream stream, int columns, int rows, bool sheet = false)
        {
            // Check dimensions before GDI+ expands the pixel data.
            var header = Imaging.BitmapFrame.Create(stream, Imaging.BitmapCreateOptions.DelayCreation |
                Imaging.BitmapCreateOptions.IgnoreColorProfile, Imaging.BitmapCacheOption.None);
            if (header.PixelWidth > 8192 || header.PixelHeight > 8192 ||
                (long)header.PixelWidth * header.PixelHeight > 16777216)
                throw new InvalidDataException("Image exceeds 16 megapixels or 8192 pixels per side.");
            stream.Position = 0;
            using (var source = Image.FromStream(stream, false, false)) {
                var result = new List<byte[]>();
                if (sheet && source.RawFormat.Guid == ImageFormat.Gif.Guid && source.GetFrameCount(FrameDimension.Time) > 1)
                    throw new InvalidDataException("Choose a static image for a sprite sheet.");
                if (source.Width % columns != 0 || source.Height % rows != 0)
                    throw new InvalidDataException("The grid must divide the image dimensions evenly.");
                int width = source.Width / columns, height = source.Height / rows;
                if (sheet || columns * rows > 1 || source.RawFormat.Guid != ImageFormat.Gif.Guid) {
                    for (int y = 0; y < rows; y++)
                        for (int x = 0; x < columns; x++)
                            result.Add(Render(source, new Rectangle(x * width, y * height, width, height)));
                } else {
                    int count = source.GetFrameCount(FrameDimension.Time);
                    if (count > 1000 || (long)width * height * count > 64000000)
                        throw new InvalidDataException("GIF is too large. Use a smaller animation.");
                    byte[] delays = Array.IndexOf(source.PropertyIdList, 0x5100) >= 0
                        ? source.GetPropertyItem(0x5100).Value : new byte[0];
                    long end = 0;
                    for (int i = 0; i < count && result.Count < Limit; i++) {
                        int delay = delays.Length >= 4 * (i + 1) ? BitConverter.ToInt32(delays, 4 * i) : 0;
                        end += delay > 0 ? delay : 10; // hundredths of a second
                        if (result.Count * 10 >= end) continue;
                        source.SelectActiveFrame(FrameDimension.Time, i);
                        byte[] frame = Render(source, new Rectangle(0, 0, width, height));
                        while (result.Count < Limit && result.Count * 10 < end) result.Add(frame);
                    }
                }
                return result.ToArray();
            }
        }

        private static byte[] Render(Image source, Rectangle cell)
        {
            using (var bitmap = new Bitmap(Size, Size, PixelFormat.Format32bppPArgb))
            using (var crop = ((Bitmap)source).Clone(cell, PixelFormat.Format32bppPArgb))
            using (var graphics = Graphics.FromImage(bitmap))
            using (var attributes = new ImageAttributes()) {
                double scale = (double)Size / Math.Max(cell.Width, cell.Height);
                int w = Math.Max(1, (int)Math.Round(cell.Width * scale));
                int h = Math.Max(1, (int)Math.Round(cell.Height * scale));
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = PixelOffsetMode.Half;
                attributes.SetWrapMode(WrapMode.TileFlipXY);
                graphics.DrawImage(crop, new Rectangle((Size-w)/2, (Size-h)/2, w, h),
                    0, 0, cell.Width, cell.Height, GraphicsUnit.Pixel, attributes);
                var pixels = new byte[FrameBytes];
                var data = bitmap.LockBits(new Rectangle(0, 0, Size, Size), ImageLockMode.ReadOnly, bitmap.PixelFormat);
                try { Marshal.Copy(data.Scan0, pixels, 0, pixels.Length); }
                finally { bitmap.UnlockBits(data); }
                return pixels;
            }
        }

        private static string FindFfmpeg()
        {
            string dirs = AppDomain.CurrentDomain.BaseDirectory + ";" + Environment.GetEnvironmentVariable("PATH");
            foreach (string entry in dirs.Split(';')) {
                string dir = entry.Trim('"', ' ');
                if (dir.Length < 3 || dir[1] != ':' || dir[2] != '\\') continue;
                string exe = Path.Combine(dir, "ffmpeg.exe");
                if (File.Exists(exe)) return exe;
            }
            throw new FileNotFoundException("Install FFmpeg on PATH or next to BetterMonitor.exe for this format.");
        }

        private static byte[][] Ffmpeg(string path, string format)
        {
            string options = "-frames:v 60 -vf " +
                "\"fps=10:eof_action=pass,format=bgra,scale=64:64:force_original_aspect_ratio=decrease," +
                "pad=64:64:(ow-iw)/2:(oh-ih)/2:color=black@0\" -pix_fmt bgra -f rawvideo pipe:1";
            using (var output = FfmpegOutput(path, format, options, Limit * FrameBytes)) {
                if (output.Length % FrameBytes != 0)
                    throw new InvalidDataException("Cannot decode " + format + ". Check the file and FFmpeg codec support.");
                var result = new byte[output.Length / FrameBytes][];
                output.Position = 0;
                for (int i = 0; i < result.Length; i++) {
                    var frame = result[i] = new byte[FrameBytes];
                    output.Read(frame, 0, frame.Length);
                    for (int p = 0; p < frame.Length; p += 4)
                        for (int c = 0; c < 3; c++)
                            frame[p+c] = (byte)((frame[p+c] * frame[p+3] + 127) / 255);
                }
                return result;
            }
        }

        private static MemoryStream FfmpegOutput(string path, string format, string options, int maximumBytes)
        {
            // Force a single demuxer. Never accept playlists, network protocols or MOV external references.
            string args = "-nostdin -loglevel error -max_alloc 134217728 -threads 2 -max_pixels 16777216 " +
                "-protocol_whitelist file -f " + format + (format == "mov" ? " -enable_drefs 0" : "") +
                " -i \"" + path + "\" -map 0:v:0 -an -sn -dn " + options;
            var start = new ProcessStartInfo(FindFfmpeg(), args) {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            var output = new MemoryStream();
            try {
                using (var process = Process.Start(start)) {
                    process.BeginErrorReadLine();
                    var read = process.StandardOutput.BaseStream.CopyToAsync(output);
                    if (!process.WaitForExit(12000)) {
                        try { process.Kill(); } catch (InvalidOperationException) { }
                        throw new InvalidDataException("FFmpeg timed out. Use a shorter or smaller clip.");
                    }
                    read.Wait();
                    if (process.ExitCode != 0 || output.Length == 0 || output.Length > maximumBytes)
                        throw new InvalidDataException("Cannot decode " + format + ". Check the file and FFmpeg codec support.");
                }
                return output;
            } catch {
                output.Dispose();
                throw;
            }
        }

        // Only parse local vector primitives. No browser, script, stylesheets or external references.
        private static byte[] Svg(Stream stream)
        {
            if (stream.Length > 262144) throw new InvalidDataException("SVG exceeds 256 KB.");
            var doc = new XmlDocument { XmlResolver = null };
            using (var reader = XmlReader.Create(stream, new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 262144
            })) doc.Load(reader);
            var root = doc.DocumentElement;
            if (root.LocalName != "svg") throw new InvalidDataException("Invalid SVG.");
            W.Rect box = root.HasAttribute("viewBox") ? W.Rect.Parse(root.GetAttribute("viewBox")) :
                new W.Rect(0, 0, Number(root, "width"), Number(root, "height"));
            if (!(box.Width > 0 && box.Height > 0)) throw new InvalidDataException("SVG needs a viewBox or dimensions.");
            byte[] pixels = new byte[FrameBytes];
            Exception error = null;
            var thread = new Thread(delegate() {
                try {
                    var visual = new Media.DrawingVisual();
                    using (var dc = visual.RenderOpen()) {
                        double scale = Size / Math.Max(box.Width, box.Height);
                        dc.PushTransform(new Media.MatrixTransform(scale, 0, 0, scale,
                            (Size - box.Width * scale)/2 - box.X * scale, (Size - box.Height * scale)/2 - box.Y * scale));
                        DrawSvg(dc, root, "black", "nonzero", 0);
                        dc.Pop();
                    }
                    var target = new Imaging.RenderTargetBitmap(Size, Size, 96, 96, Media.PixelFormats.Pbgra32);
                    target.Render(visual);
                    target.CopyPixels(pixels, Size * 4, 0);
                } catch (Exception ex) { error = ex; }
                finally { W.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (error != null) throw new InvalidDataException("Cannot render SVG. " + error.Message, error);
            return pixels;
        }

        private static double Number(XmlElement element, string name)
        {
            string value = element.GetAttribute(name);
            if (value.EndsWith("px")) value = value.Substring(0, value.Length-2);
            return value.Length == 0 ? 0 : Double.Parse(value, CultureInfo.InvariantCulture);
        }

        private static void DrawSvg(Media.DrawingContext dc, XmlElement node, string fill, string rule, int depth)
        {
            if (depth > 32 || node.HasAttribute("transform") || node.HasAttribute("stroke") ||
                node.HasAttribute("clip-path") || node.HasAttribute("mask"))
                throw new InvalidDataException("Use simple filled SVG paths or export as PNG.");
            if (node.HasAttribute("fill")) fill = node.GetAttribute("fill");
            if (node.HasAttribute("fill-rule")) rule = node.GetAttribute("fill-rule");
            if (node.HasAttribute("opacity")) dc.PushOpacity(Number(node, "opacity"));
            Media.Geometry shape = null;
            switch (node.LocalName) {
                case "svg": case "g":
                    foreach (XmlNode child in node.ChildNodes)
                        if (child is XmlElement) DrawSvg(dc, (XmlElement)child, fill, rule, depth+1);
                    break;
                case "title": case "desc": break;
                case "path":
                    shape = Media.Geometry.Parse((rule == "evenodd" ? "F0 " : "F1 ") + node.GetAttribute("d"));
                    break;
                case "rect":
                    shape = new Media.RectangleGeometry(new W.Rect(Number(node,"x"), Number(node,"y"),
                        Number(node,"width"), Number(node,"height")), Number(node,"rx"), Number(node,"ry"));
                    break;
                case "circle": case "ellipse":
                    double r = Number(node, "r");
                    shape = new Media.EllipseGeometry(new W.Point(Number(node,"cx"), Number(node,"cy")),
                        r > 0 ? r : Number(node,"rx"), r > 0 ? r : Number(node,"ry"));
                    break;
                default: throw new InvalidDataException("Unsupported SVG element: " + node.LocalName);
            }
            if (shape != null && fill != "none") {
                if (fill == "currentColor") fill = "black";
                if (fill.StartsWith("#") && fill.Length == 9) fill = "#" + fill.Substring(7) + fill.Substring(1,6);
                if (fill.Length > 32 || (!fill.StartsWith("#") && !System.Text.RegularExpressions.Regex.IsMatch(fill, "^[a-zA-Z]+$")))
                    throw new InvalidDataException("Use solid SVG colors.");
                var brush = new Media.SolidColorBrush((Media.Color)Media.ColorConverter.ConvertFromString(fill));
                if (node.HasAttribute("fill-opacity")) brush.Opacity = Number(node,"fill-opacity");
                dc.DrawGeometry(brush, null, shape);
            }
            if (node.HasAttribute("opacity")) dc.Pop();
        }
    }
}
