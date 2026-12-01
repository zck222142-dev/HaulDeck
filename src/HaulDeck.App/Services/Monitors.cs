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
