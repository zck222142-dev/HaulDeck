using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace HaulDeck.Map
{
    /// <summary>
    /// Draws the full road map into a picture on its own thread, so the map window never
    /// freezes while thousands of roads are drawn. Only the newest request is drawn.
    /// </summary>
    internal static class LayerRenderer
    {
        private sealed class Job
        {
            public Dictionary<(int, int), List<float[]>> Cells;
            public Rect World;
            public double Scale, PenWidth;
            public int Width, Height;
            public Action<BitmapSource> Done;
        }

        private static readonly BlockingCollection<Job> Queue = new BlockingCollection<Job>();
        private static Thread _thread;
        private const double CellSize = 10000;

        /// <summary>True if drawing on the background thread failed: the window then draws on its own thread.</summary>
        public static volatile bool BackgroundFailed;
        private static bool _loggedFirst;

        public static void Render(Dictionary<(int, int), List<float[]>> cells, Rect world, double scale, int width, int height, double penWidth, Action<BitmapSource> done)
        {
            if (_thread == null)
            {
                _thread = new Thread(Loop) { IsBackground = true, Name = "HaulDeck map drawing", Priority = ThreadPriority.BelowNormal };
                _thread.SetApartmentState(ApartmentState.STA);   // WPF drawing needs an STA thread
                _thread.Start();
            }
            Queue.Add(new Job { Cells = cells, World = world, Scale = scale, Width = width, Height = height, PenWidth = penWidth, Done = done });
        }

        private static void Loop()
        {
            foreach (var job in Queue.GetConsumingEnumerable())
            {
                // Skip to the newest request if several piled up.
                var current = job;
                while (Queue.TryTake(out var newer)) { current.Done(null); current = newer; }
                BitmapSource bmp = null;
                try { bmp = Draw(current); }
                catch (Exception ex) { Log.Write("Map drawing (background) failed: " + ex); BackgroundFailed = true; }
                current.Done(bmp);
            }
        }

        /// <summary>Same drawing, right here (used on the window's thread as a fallback).</summary>
        public static BitmapSource DrawNow(Dictionary<(int, int), List<float[]>> cells, Rect world, double scale, int width, int height, double penWidth)
        {
            try { return Draw(new Job { Cells = cells, World = world, Scale = scale, Width = width, Height = height, PenWidth = penWidth }); }
            catch (Exception ex) { Log.Write("Map drawing (window) failed: " + ex); return null; }
        }

        private static BitmapSource Draw(Job j)
        {
            if (j.Width < 1 || j.Height < 1) return null;
            var world = j.World;
            var scale = j.Scale;
            var minStep = 1.0 / scale;   // skip points closer than ~1 px

            int figures = 0;
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                int x0 = (int)Math.Floor(world.Left / CellSize) - 1, x1 = (int)Math.Floor(world.Right / CellSize) + 1;
                int z0 = (int)Math.Floor(world.Top / CellSize) - 1, z1 = (int)Math.Floor(world.Bottom / CellSize) + 1;
                for (int cx = x0; cx <= x1; cx++)
                    for (int cz = z0; cz <= z1; cz++)
                    {
                        if (!j.Cells.TryGetValue((cx, cz), out var lines)) continue;
                        foreach (var l in lines)
                        {
                            figures++;
                            double lx = l[0], lz = l[1];
                            ctx.BeginFigure(new Point((lx - world.Left) * scale, (lz - world.Top) * scale), false, false);
                            for (int i = 2; i < l.Length; i += 2)
                            {
                                double x = l[i], z = l[i + 1];
                                bool last = i + 2 >= l.Length;
                                if (!last && Math.Abs(x - lx) + Math.Abs(z - lz) < minStep) continue;
                                ctx.LineTo(new Point((x - world.Left) * scale, (z - world.Top) * scale), true, false);
                                lx = x; lz = z;
                            }
                        }
                    }
            }
            g.Freeze();
            if (!_loggedFirst) { _loggedFirst = true; Log.Write($"Map drawing: first picture {j.Width}x{j.Height}, {figures} lines."); }

            var brush = new SolidColorBrush(Color.FromRgb(72, 78, 88));
            brush.Freeze();
            var pen = new Pen(brush, j.PenWidth) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            pen.Freeze();
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen()) dc.DrawGeometry(null, pen, g);
            var bmp = new RenderTargetBitmap(j.Width, j.Height, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(visual);
            bmp.Freeze();   // so the window's thread can use it
            return bmp;
        }
    }
}
