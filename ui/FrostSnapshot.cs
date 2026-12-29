// Sample only the popup footprint, before showing the window.
using System;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BetterMonitor
{
    internal static class FrostSnapshot
    {
        private const uint SRCCOPY=0x00CC0020, CAPTUREBLT=0x40000000;
        private static readonly IntPtr InvalidObject=new IntPtr(-1);

        // A 40-byte BITMAPINFOHEADER. Uncompressed 32-bit RGB has no palette.
        [StructLayout(LayoutKind.Sequential)]
        private struct Header
        {
            internal uint Size;
            internal int Width,Height;
            internal ushort Planes,Bits;
            internal uint Compression,ImageBytes;
            internal int PixelsPerMeterX,PixelsPerMeterY;
            internal uint Colors,Important;
        }

        public static BitmapSource Capture(int left,int top,int width,int height)
        {
            IntPtr screen=GetDC(IntPtr.Zero);
            if (screen==IntPtr.Zero) return null;
            try { return CopyRegion(screen,left,top,width,height); }
            catch (Exception ex) {
                System.Diagnostics.Trace.WriteLine("Glass capture unavailable. "+ex.GetType().Name);
                return null;
            } finally { ReleaseDC(IntPtr.Zero,screen); }
        }

        internal static BitmapSource CopyRegion(IntPtr source,int left,int top,int width,int height)
        {
            if (source==IntPtr.Zero || width<=0 || height<=0 || width>Int32.MaxValue/4/height) return null;
            // GDI screen alpha is unspecified. A top-down BGRX buffer goes
            // straight into WPF without repairing each pixel or copying an HBITMAP.
            var header=new Header { Size=(uint)Marshal.SizeOf(typeof(Header)), Width=width,Height=-height,Planes=1,Bits=32 };
            IntPtr target=CreateCompatibleDC(source);
            if (target==IntPtr.Zero) return null;
            IntPtr bitmap=IntPtr.Zero,previous=IntPtr.Zero,pixels;
            try {
                bitmap=CreateDIBSection(target,ref header,0,out pixels,IntPtr.Zero,0);
                if (bitmap==IntPtr.Zero || pixels==IntPtr.Zero) return null;
                previous=SelectObject(target,bitmap);
                if (previous==IntPtr.Zero || previous==InvalidObject) return null;
                if (!BitBlt(target,0,0,width,height,source,left,top,SRCCOPY|CAPTUREBLT) || !GdiFlush()) return null;

                int stride=width*4;
                var frame=BitmapSource.Create(width,height,96,96,PixelFormats.Bgr32,null,pixels,stride*height,stride);
                frame.Freeze();
                return frame;
            } finally {
                if (previous!=IntPtr.Zero && previous!=InvalidObject) SelectObject(target,previous);
                DeleteDC(target);
                if (bitmap!=IntPtr.Zero) DeleteObject(bitmap);
            }
        }

        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd,IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr source);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc,ref Header header,uint colors,out IntPtr pixels,IntPtr section,uint offset);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc,IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dest,int x,int y,int width,int height,IntPtr source,int sourceX,int sourceY,uint operation);
        [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    }
}
