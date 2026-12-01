using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace HaulDeck.Services
{
    /// <summary>
    /// Grabs part of the screen (the in-game GPS) as a JPEG, using plain Windows GDI.
    /// Works when the game runs windowed or borderless fullscreen. Exclusive fullscreen can
    /// come out black, so HaulDeck tells people to use borderless.
    /// </summary>
    public static class ScreenCapture
    {
        public static byte[] CaptureJpeg(int x, int y, int width, int height, int quality, int maxWidth)
        {
            if (width <= 0 || height <= 0) return null;
            IntPtr screenDc = IntPtr.Zero, memDc = IntPtr.Zero, bitmap = IntPtr.Zero, old = IntPtr.Zero;
            try
            {
                screenDc = GetDC(IntPtr.Zero);
                memDc = CreateCompatibleDC(screenDc);
                bitmap = CreateCompatibleBitmap(screenDc, width, height);
                old = SelectObject(memDc, bitmap);
                BitBlt(memDc, 0, 0, width, height, screenDc, x, y, SRCCOPY | CAPTUREBLT);
                SelectObject(memDc, old);
                old = IntPtr.Zero;

                BitmapSource source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                if (maxWidth > 0 && width > maxWidth)
                {
                    var scale = (double)maxWidth / width;
                    source = new TransformedBitmap(source, new ScaleTransform(scale, scale));
                }
                source.Freeze();

                var encoder = new JpegBitmapEncoder { QualityLevel = Math.Clamp(quality, 20, 95) };
                encoder.Frames.Add(BitmapFrame.Create(source));
                using var ms = new MemoryStream();
                encoder.Save(ms);
                return ms.ToArray();
            }
            catch (Exception ex)
            {
                Log.Write("Capture failed: " + ex.Message);
                return null;
            }
            finally
            {
                if (old != IntPtr.Zero) SelectObject(memDc, old);
                if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
                if (memDc != IntPtr.Zero) DeleteDC(memDc);
                if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        private const int SRCCOPY = 0x00CC0020;
        private const int CAPTUREBLT = 0x40000000;

        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int w, int h);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
    }

    /// <summary>The PC's monitors in real screen pixels (works with mixed scaling).</summary>
    public static class Monitors
    {
        public sealed class Monitor
        {
            public string Name { get; set; }        // e.g. \\.\DISPLAY2
            public Int32Rect Bounds { get; set; }   // pixels
            public bool Primary { get; set; }
            public string Label => $"{(Primary ? "Main screen" : "Screen")} {Name.Replace(@"\\.\DISPLAY", "")}  ({Bounds.Width}×{Bounds.Height})";
        }

        public static List<Monitor> List()
        {
            var list = new List<Monitor>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr dc, ref RECT r, IntPtr data) =>
            {
                var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                if (GetMonitorInfo(h, ref info))
                {
                    list.Add(new Monitor
                    {
                        Name = info.szDevice,
                        Bounds = new Int32Rect(info.rcMonitor.Left, info.rcMonitor.Top,
                            info.rcMonitor.Right - info.rcMonitor.Left, info.rcMonitor.Bottom - info.rcMonitor.Top),
                        Primary = (info.dwFlags & 1) != 0,
                    });
                }
                return true;
            }, IntPtr.Zero);
            return list;
        }

        private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref RECT rect, IntPtr data);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MONITORINFOEX
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public int dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
        }

        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFOEX info);
    }
}
