// Ephemeral in-memory capture of a popup footprint before the layered popup is shown.
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace BetterMonitor
{
    internal static class FrostSnapshot
    {
        private const uint SRCCOPY = 0x00CC0020;
        private const uint CAPTUREBLT = 0x40000000;

        public static BitmapSource Capture(int left, int top, int width, int height)
        {
            if (width <= 0 || height <= 0) return null;
            IntPtr screen = IntPtr.Zero, destination = IntPtr.Zero, hBitmap = IntPtr.Zero;
            Bitmap bitmap = null;
            try {
                bitmap = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                using (Graphics graphics = Graphics.FromImage(bitmap)) {
                    destination = graphics.GetHdc();
                    try {
                        screen = GetDC(IntPtr.Zero);
                        if (screen == IntPtr.Zero || !BitBlt(destination, 0, 0, width, height, screen, left, top, SRCCOPY | CAPTUREBLT)) return null;
                    } finally { graphics.ReleaseHdc(destination); destination = IntPtr.Zero; }
                }
                // Screen DCs do not guarantee an alpha channel. Make every captured pixel opaque
                // before WPF consumes the PArgb bitmap so no uninitialized alpha can erase it.
                Rectangle bounds = new Rectangle(0, 0, width, height);
                System.Drawing.Imaging.BitmapData pixels = bitmap.LockBits(bounds, System.Drawing.Imaging.ImageLockMode.ReadWrite,
                    System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                try {
                    int stride = pixels.Stride;
                    for (int y = 0; y < height; y++) {
                        IntPtr row = IntPtr.Add(pixels.Scan0, y * stride);
                        for (int x = 0; x < width; x++) Marshal.WriteByte(row, x * 4 + 3, 255);
                    }
                } finally { bitmap.UnlockBits(pixels); }
                hBitmap = bitmap.GetHbitmap();
                BitmapSource source = Imaging.CreateBitmapSourceFromHBitmap(hBitmap, IntPtr.Zero, System.Windows.Int32Rect.Empty,
                    BitmapSizeOptions.FromWidthAndHeight(width, height));
                source.Freeze();
                return source;
            } catch { return null; }
            finally {
                if (screen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screen);
                if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
                if (bitmap != null) bitmap.Dispose();
            }
        }

        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("gdi32.dll", SetLastError = true)] private static extern bool BitBlt(IntPtr dest, int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, uint operation);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    }
}
