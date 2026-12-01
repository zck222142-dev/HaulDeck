using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using HaulDeck.Net;
using HaulDeck.Services;

namespace HaulDeck.UI
{
    /// <summary>
    /// Game PC: a see-through overlay over every screen. Drag a box around the in-game GPS,
    /// release to save it. Esc cancels.
    /// </summary>
    public sealed class MapAreaPicker : Window
    {
        private readonly Canvas _canvas = new Canvas();
        private readonly Rectangle _box = new Rectangle { Stroke = Ui.Amber, StrokeThickness = 3, Fill = new SolidColorBrush(Color.FromArgb(40, 242, 165, 65)), Visibility = Visibility.Collapsed };
        private Point _start;
        private bool _dragging;

        public bool Saved { get; private set; }

        public MapAreaPicker()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = new SolidColorBrush(Color.FromArgb(70, 0, 0, 0));
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            Cursor = Cursors.Cross;
            Left = SystemParameters.VirtualScreenLeft;
            Top = SystemParameters.VirtualScreenTop;
            Width = SystemParameters.VirtualScreenWidth;
            Height = SystemParameters.VirtualScreenHeight;

            var hint = new Border
            {
                Background = Ui.Panel, BorderBrush = Ui.Amber, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
                Padding = new Thickness(16, 10, 16, 10),
                Child = new TextBlock
                {
                    Foreground = Ui.Text, FontSize = 16,
                    Text = "Drag a box around the in-game GPS / map.  Release to save.  Esc to cancel.",
                },
            };
            Canvas.SetLeft(hint, 40);
            Canvas.SetTop(hint, 40);
            _canvas.Children.Add(hint);
            _canvas.Children.Add(_box);
            Content = _canvas;

            KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
            MouseLeftButtonDown += (_, e) =>
            {
                _start = e.GetPosition(_canvas);
                _dragging = true;
                _box.Visibility = Visibility.Visible;
                CaptureMouse();
                Update(_start);
            };
            MouseMove += (_, e) => { if (_dragging) Update(e.GetPosition(_canvas)); };
            MouseLeftButtonUp += (_, e) =>
            {
                if (!_dragging) return;
                _dragging = false;
                ReleaseMouseCapture();
                var end = e.GetPosition(_canvas);
                if (Math.Abs(end.X - _start.X) < 20 || Math.Abs(end.Y - _start.Y) < 20) { _box.Visibility = Visibility.Collapsed; return; }
                Save(_start, end);
                Saved = true;
                Close();
            };
        }

        private void Update(Point p)
        {
            Canvas.SetLeft(_box, Math.Min(p.X, _start.X));
            Canvas.SetTop(_box, Math.Min(p.Y, _start.Y));
            _box.Width = Math.Abs(p.X - _start.X);
            _box.Height = Math.Abs(p.Y - _start.Y);
        }

        /// <summary>Converts the box from WPF units to real screen pixels and saves it.</summary>
        private void Save(Point a, Point b)
        {
            var topLeft = PointToScreen(new Point(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y)));
            var bottomRight = PointToScreen(new Point(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)));
            var s = Settings.Current;
            s.MapX = (int)Math.Round(topLeft.X);
            s.MapY = (int)Math.Round(topLeft.Y);
            s.MapWidth = (int)Math.Round(bottomRight.X - topLeft.X);
            s.MapHeight = (int)Math.Round(bottomRight.Y - topLeft.Y);
            s.Save();
        }
    }

    /// <summary>
    /// Deck PC: full-screen live view of the game PC's GPS on a chosen monitor.
    /// Double-click or Esc closes it.
    /// </summary>
    public sealed class MapWindow : Window
    {
        private readonly Image _image = new Image { Stretch = Stretch.Uniform };
        private readonly TextBlock _status = new TextBlock { Foreground = Ui.Muted, FontSize = 22, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center };
        private readonly MapStreamClient _client = new MapStreamClient();
        private readonly Monitors.Monitor _monitor;

        public MapWindow(string host, Monitors.Monitor monitor)
        {
            _monitor = monitor;
            Title = "HaulDeck map";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            Background = Brushes.Black;
            ShowInTaskbar = true;
            RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
            Content = new Grid { Children = { _image, _status } };
            _status.Text = "Connecting to the game PC…";

            KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
            MouseDoubleClick += (_, __) => Close();

            _client.Frame += OnFrame;
            _client.Status += text => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!string.IsNullOrEmpty(text) || _image.Source == null) _status.Text = text;
            }));
            Closed += (_, __) => _client.Dispose();

            SourceInitialized += (_, __) => MoveToMonitor();
            _client.Start(host);
        }

        /// <summary>Places the window exactly over the chosen monitor (in real pixels).</summary>
        private void MoveToMonitor()
        {
            if (_monitor == null) { WindowState = WindowState.Maximized; return; }
            var hwnd = new WindowInteropHelper(this).Handle;
            var b = _monitor.Bounds;
            SetWindowPos(hwnd, IntPtr.Zero, b.X, b.Y, b.Width, b.Height, 0x0040 /* SWP_SHOWWINDOW */);
        }

        private void OnFrame(byte[] jpg)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (jpg.Length == 0)
                {
                    _image.Source = null;
                    _status.Text = "On the game PC, open HaulDeck and press \"Choose map area\".";
                    return;
                }
                try
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = new System.IO.MemoryStream(jpg);
                    bmp.EndInit();
                    bmp.Freeze();
                    _image.Source = bmp;
                    _status.Text = "";
                }
                catch { /* skip a bad frame */ }
            }), System.Windows.Threading.DispatcherPriority.Render);
        }

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    }
}
