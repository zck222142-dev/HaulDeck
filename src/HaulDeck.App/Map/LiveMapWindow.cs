using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using HaulDeck.Net;
using HaulDeck.Services;

namespace HaulDeck.Map
{
    /// <summary>
    /// The live map on the deck PC: the roads HaulDeck has learned, your truck, cities and
    /// your job. Drag to move, scroll to zoom, "Follow" to snap back to the truck.
    /// F11 = full screen.
    /// </summary>
    public sealed class LiveMapWindow : Window
    {
        private readonly Func<TruckState> _state;
        private readonly MapView _view = new MapView();
        private readonly TextBlock _speed = new TextBlock { FontSize = 40, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
        private readonly TextBlock _unit = new TextBlock { FontSize = 14, Foreground = Gray(170), Margin = new Thickness(6, 0, 0, 8), VerticalAlignment = VerticalAlignment.Bottom };
        private readonly Border _limit = new Border
        {
            Width = 46, Height = 46, CornerRadius = new CornerRadius(23), Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(200, 30, 30)), BorderThickness = new Thickness(5),
            Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        private readonly TextBlock _limitText = new TextBlock { FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Brushes.Black, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _job = new TextBlock { FontSize = 15, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        private readonly TextBlock _route = new TextBlock { FontSize = 15, Foreground = Gray(200), Margin = new Thickness(0, 4, 0, 0) };
        private readonly TextBlock _learned = new TextBlock { FontSize = 12, Foreground = Gray(140), Margin = new Thickness(0, 8, 0, 0) };
        private readonly TextBlock _empty = new TextBlock
        {
            FontSize = 18, Foreground = Gray(170), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 520,
            Text = "Start driving and the map draws itself.\nEvery road you drive is saved, and cities appear as you pick up and deliver jobs.",
        };
        private readonly ToggleButton _follow;
        private MapStore _store;
        private int _storeVersion = -1;
        private DateTime _lastInfo;

        public LiveMapWindow(Func<TruckState> state, Monitors.Monitor monitor)
        {
            _state = state;
            Title = "HaulDeck map";
            Background = new SolidColorBrush(Color.FromRgb(24, 26, 30));
            Width = 1100; Height = 750;
            WindowStartupLocation = WindowStartupLocation.Manual;
            if (monitor != null)
            {
                // Put the window on the chosen screen (real pixels, so mixed scaling works), then maximize.
                SourceInitialized += (_, __) =>
                {
                    var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                    SetWindowPos(hwnd, IntPtr.Zero, monitor.Bounds.X + 40, monitor.Bounds.Y + 40, 1100, 750, 0x0004 /* SWP_NOZORDER */);
                };
            }

            var grid = new Grid();
            grid.Children.Add(_view);
            grid.Children.Add(_empty);

            // ---- info card (top left) ----
            var speedRow = new StackPanel { Orientation = Orientation.Horizontal };
            speedRow.Children.Add(_speed);
            speedRow.Children.Add(_unit);
            _limit.Child = _limitText;
            speedRow.Children.Add(_limit);
            var info = new StackPanel();
            info.Children.Add(speedRow);
            info.Children.Add(_job);
            info.Children.Add(_route);
            info.Children.Add(_learned);
            grid.Children.Add(new Border
            {
                Child = info, Background = new SolidColorBrush(Color.FromArgb(225, 34, 37, 43)), CornerRadius = new CornerRadius(12),
                Padding = new Thickness(18, 12, 18, 14), Margin = new Thickness(16), MaxWidth = 360,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            });

            // ---- buttons (bottom right) ----
            _follow = new ToggleButton { Content = "Follow truck", IsChecked = true };
            _follow.Click += (_, __) => { _view.Follow = _follow.IsChecked == true; _view.InvalidateVisual(); };
            _view.FollowChanged += f => _follow.IsChecked = f;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(16) };
            foreach (var b in new ButtonBase[]
            {
                _follow,
                MakeButton("+", () => _view.ZoomBy(1.6)),
                MakeButton("−", () => _view.ZoomBy(1 / 1.6)),
                MakeButton("mph / km/h", () => { Settings.Current.MapMetric = !Settings.Current.MapMetric; Settings.Current.Save(); UpdateInfo(_state()); }),
                MakeButton("Full screen", ToggleFullScreen),
            })
            {
                StyleButton(b);
                buttons.Children.Add(b);
            }
            grid.Children.Add(buttons);

            Content = grid;
            KeyDown += (_, e) =>
            {
                if (e.Key == Key.F11) ToggleFullScreen();
                else if (e.Key == Key.Escape && WindowStyle == WindowStyle.None) ToggleFullScreen();
            };
            Loaded += (_, __) => { if (monitor != null) WindowState = WindowState.Maximized; };

            var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += (_, __) => Tick();
            timer.Start();
            Closed += (_, __) => { timer.Stop(); MapStore.SaveAll(); };
            Tick();
        }

        private void Tick()
        {
            var s = _state();
            if (s != null && !string.IsNullOrEmpty(s.Game))
            {
                var store = MapStore.For(s.Game);
                if (store != _store) { _store = store; _storeVersion = -1; }
            }
            if (_store != null && _store.Version != _storeVersion)
            {
                _storeVersion = _store.Version;
                _view.SetMap(_store.Roads(), _store.Cities());
            }
            _view.SetTruck(s);
            _empty.Visibility = (_store == null || _store.IsEmpty) ? Visibility.Visible : Visibility.Collapsed;
            if (DateTime.UtcNow - _lastInfo > TimeSpan.FromMilliseconds(250)) UpdateInfo(s);
        }

        private void UpdateInfo(TruckState s)
        {
            _lastInfo = DateTime.UtcNow;
            var metric = Settings.Current.MapMetric;
            if (s == null || !s.SdkActive)
            {
                _speed.Text = "—";
                _unit.Text = "";
                _limit.Visibility = Visibility.Collapsed;
                _job.Text = "Waiting for the game…";
                _route.Text = "";
            }
            else
            {
                double conv = metric ? 3.6 : 2.23694;
                _speed.Text = Math.Round(Math.Abs(s.Speed) * conv).ToString(CultureInfo.InvariantCulture);
                _unit.Text = metric ? "km/h" : "mph";
                if (s.SpeedLimit > 0.5)
                {
                    _limit.Visibility = Visibility.Visible;
                    _limitText.Text = Math.Round(s.SpeedLimit * conv).ToString(CultureInfo.InvariantCulture);
                }
                else _limit.Visibility = Visibility.Collapsed;

                if (s.X == 0 && s.Z == 0)
                {
                    _job.Text = "The game isn't sending your position yet. Update HaulDeck on the game PC, then restart the game so the new game plugin loads.";
                    _route.Text = "";
                    return;
                }
                _job.Text = s.Job != null && !string.IsNullOrEmpty(s.Job.To)
                    ? $"{s.Job.From} → {s.Job.To}" + (string.IsNullOrEmpty(s.Job.Cargo) ? "" : $"\n{s.Job.Cargo}") +
                      (string.IsNullOrEmpty(s.Job.ToCompany) ? "" : $" for {s.Job.ToCompany}")
                    : "No job";
                if (s.NavDistance > 1)
                {
                    var dist = metric ? $"{s.NavDistance / 1000:0.0} km" : $"{s.NavDistance / 1609.34:0.0} mi";
                    var t = TimeSpan.FromSeconds(s.NavTime);
                    var time = t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min" : $"{Math.Max(1, t.Minutes)} min";
                    _route.Text = $"GPS: {dist} left · about {time}";
                }
                else _route.Text = "";
            }
            if (_store != null)
            {
                var km = _store.KnownKm;
                _learned.Text = $"Map learned: {(metric ? $"{km:0} km" : $"{km / 1.60934:0} mi")} of road, {_store.Cities().Count} cities";
            }
        }

        private bool _fullScreen;
        private void ToggleFullScreen()
        {
            _fullScreen = !_fullScreen;
            WindowState = WindowState.Normal;
            WindowStyle = _fullScreen ? WindowStyle.None : WindowStyle.SingleBorderWindow;
            ResizeMode = _fullScreen ? ResizeMode.NoResize : ResizeMode.CanResize;
            WindowState = WindowState.Maximized;
        }

        private static Button MakeButton(string text, Action click)
        {
            var b = new Button { Content = text };
            b.Click += (_, __) => click();
            return b;
        }

        private static void StyleButton(ButtonBase b)
        {
            b.FontSize = 14;
            b.Padding = new Thickness(14, 8, 14, 8);
            b.Margin = new Thickness(6, 0, 0, 0);
            b.Foreground = Brushes.White;
            b.Background = new SolidColorBrush(Color.FromRgb(45, 49, 56));
            b.BorderBrush = new SolidColorBrush(Color.FromRgb(70, 75, 84));
            b.Cursor = Cursors.Hand;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);

        private static SolidColorBrush Gray(byte v) => new SolidColorBrush(Color.FromRgb(v, v, v));
    }

    /// <summary>Draws the learned roads, cities and the truck. North is up.</summary>
    internal sealed class MapView : FrameworkElement
    {
        private List<(float X, float Z)[]> _roads = new List<(float, float)[]>();
        private List<MapCity> _cities = new List<MapCity>();
        private StreamGeometry _roadGeometry;
        private TruckState _truck;

        private double _cx, _cz;          // world point at the centre of the view
        private double _scale = 0.5;      // pixels per metre (0.5 = a city fits the screen)
        private bool _follow = true;
        private bool _centred;
        private Point? _dragFrom;

        public event Action<bool> FollowChanged;

        public bool Follow
        {
            get => _follow;
            set { _follow = value; FollowChanged?.Invoke(value); }
        }

        private static readonly Brush Background = new SolidColorBrush(Color.FromRgb(24, 26, 30));
        private static readonly Pen RoadCasing = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(20, 22, 25)), 1));
        private static readonly Brush RoadBrush = new SolidColorBrush(Color.FromRgb(98, 108, 122));
        private static readonly Brush CityDot = new SolidColorBrush(Color.FromRgb(240, 240, 240));
        private static readonly Brush TruckBrush = new SolidColorBrush(Color.FromRgb(232, 152, 40));
        private static readonly Brush DestBrush = new SolidColorBrush(Color.FromRgb(80, 200, 120));
        private static readonly Typeface LabelFace = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

        public MapView()
        {
            ClipToBounds = true;
            Focusable = true;
            MouseLeftButtonDown += (_, e) => { _dragFrom = e.GetPosition(this); CaptureMouse(); };
            MouseLeftButtonUp += (_, __) => { _dragFrom = null; ReleaseMouseCapture(); };
            MouseMove += (_, e) =>
            {
                if (_dragFrom == null) return;
                var p = e.GetPosition(this);
                var d = p - _dragFrom.Value;
                if (Math.Abs(d.X) + Math.Abs(d.Y) < 2) return;
                if (Follow) Follow = false;
                _cx -= d.X / _scale;
                _cz -= d.Y / _scale;
                _dragFrom = p;
                InvalidateVisual();
            };
            MouseWheel += (_, e) => ZoomAt(e.GetPosition(this), e.Delta > 0 ? 1.25 : 0.8);

            // Touch screens: pinch to zoom, drag to move.
            IsManipulationEnabled = true;
            ManipulationDelta += (_, e) =>
            {
                var t = e.DeltaManipulation.Translation;
                if (Math.Abs(t.X) + Math.Abs(t.Y) > 0.5)
                {
                    if (Follow) Follow = false;
                    _cx -= t.X / _scale;
                    _cz -= t.Y / _scale;
                }
                var s = e.DeltaManipulation.Scale.X;
                if (Math.Abs(s - 1) > 0.001) ZoomAt(e.ManipulationOrigin, s);
                InvalidateVisual();
                e.Handled = true;
            };
        }

        public void SetMap(List<(float X, float Z)[]> roads, List<MapCity> cities)
        {
            _roads = roads;
            _cities = cities;
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                foreach (var r in roads)
                {
                    ctx.BeginFigure(new Point(r[0].X, r[0].Z), false, false);
                    ctx.PolyLineTo(r.Skip(1).Select(p => new Point(p.X, p.Z)).ToList(), true, true);
                }
            }
            g.Freeze();
            _roadGeometry = g;
            if (!_centred && roads.Count > 0 && _truck == null)
            {
                _cx = roads[^1][^1].X; _cz = roads[^1][^1].Z;
            }
            InvalidateVisual();
        }

        public void SetTruck(TruckState s)
        {
            var had = _truck != null && _truck.SdkActive && (_truck.X != 0 || _truck.Z != 0);
            _truck = s != null && s.SdkActive && (s.X != 0 || s.Z != 0) ? s : null;
            if (_truck != null && (Follow || !_centred))
            {
                _cx = _truck.X; _cz = _truck.Z;
                _centred = true;
            }
            if (_truck != null || had) InvalidateVisual();
        }

        public void ZoomBy(double factor) => ZoomAt(new Point(ActualWidth / 2, ActualHeight / 2), factor);

        private void ZoomAt(Point screen, double factor)
        {
            var before = ToWorld(screen);
            _scale = Math.Clamp(_scale * factor, 0.002, 8);
            if (!Follow)
            {
                // keep the point under the cursor still
                var after = ToWorld(screen);
                _cx += before.X - after.X;
                _cz += before.Y - after.Y;
            }
            InvalidateVisual();
        }

        private Point ToWorld(Point screen) =>
            new Point(_cx + (screen.X - ActualWidth / 2) / _scale, _cz + (screen.Y - ActualHeight / 2) / _scale);

        private Point ToScreen(double x, double z) =>
            new Point((x - _cx) * _scale + ActualWidth / 2, (z - _cz) * _scale + ActualHeight / 2);

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Background, null, new Rect(0, 0, ActualWidth, ActualHeight));

            // Roads: drawn in world units, so the pen is scaled back to a few pixels wide.
            if (_roadGeometry != null)
            {
                var widthPx = Math.Clamp(2 + _scale * 6, 2, 12);
                var casing = new Pen(RoadCasing.Brush, (widthPx + 2) / _scale) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
                var road = new Pen(RoadBrush, widthPx / _scale) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
                dc.PushTransform(new MatrixTransform(_scale, 0, 0, _scale, ActualWidth / 2 - _cx * _scale, ActualHeight / 2 - _cz * _scale));
                dc.DrawGeometry(null, casing, _roadGeometry);
                dc.DrawGeometry(null, road, _roadGeometry);
                dc.Pop();
            }

            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

            // Job destination, if the map already knows that city.
            MapCity dest = null;
            if (_truck?.Job != null && !string.IsNullOrEmpty(_truck.Job.To))
                dest = _cities.FirstOrDefault(c => string.Equals(c.Name, _truck.Job.To, StringComparison.OrdinalIgnoreCase));
            if (dest != null && _truck != null)
            {
                var dash = new Pen(DestBrush, 2) { DashStyle = DashStyles.Dash };
                dc.DrawLine(dash, ToScreen(_truck.X, _truck.Z), ToScreen(dest.X, dest.Z));
            }

            // Cities
            foreach (var c in _cities)
            {
                var p = ToScreen(c.X, c.Z);
                if (p.X < -200 || p.Y < -50 || p.X > ActualWidth + 200 || p.Y > ActualHeight + 50) continue;
                var isDest = c == dest;
                dc.DrawEllipse(isDest ? DestBrush : CityDot, null, p, isDest ? 7 : 5, isDest ? 7 : 5);
                var text = new FormattedText(c.Name, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, LabelFace, _scale < 0.02 ? 12 : 15, isDest ? DestBrush : CityDot, dpi);
                dc.DrawText(text, new Point(p.X + 9, p.Y - text.Height / 2));
            }

            // Truck: an arrow pointing where it's heading (heading 0 = north, counter-clockwise).
            if (_truck != null)
            {
                var p = ToScreen(_truck.X, _truck.Z);
                var arrow = new StreamGeometry();
                using (var ctx = arrow.Open())
                {
                    ctx.BeginFigure(new Point(0, -16), true, true);
                    ctx.LineTo(new Point(11, 12), true, false);
                    ctx.LineTo(new Point(0, 6), true, false);
                    ctx.LineTo(new Point(-11, 12), true, false);
                }
                arrow.Freeze();
                dc.PushTransform(new TranslateTransform(p.X, p.Y));
                dc.PushTransform(new RotateTransform(-_truck.Heading * 360));
                dc.DrawGeometry(TruckBrush, new Pen(Brushes.White, 2), arrow);
                dc.Pop();
                dc.Pop();
            }

            // Scale bar
            var metres = NiceLength(120 / _scale);
            var barPx = metres * _scale;
            var y = ActualHeight - 24;
            var pen = new Pen(Brushes.White, 2);
            dc.DrawLine(pen, new Point(20, y), new Point(20 + barPx, y));
            dc.DrawLine(pen, new Point(20, y - 5), new Point(20, y + 1));
            dc.DrawLine(pen, new Point(20 + barPx, y - 5), new Point(20 + barPx, y + 1));
            var label = metres >= 1000 ? $"{metres / 1000:0.#} km" : $"{metres:0} m";
            dc.DrawText(new FormattedText(label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, LabelFace, 12, Brushes.White, dpi), new Point(20, y - 20));
        }

        private static double NiceLength(double m)
        {
            var p = Math.Pow(10, Math.Floor(Math.Log10(m)));
            foreach (var f in new[] { 1, 2, 5, 10 }) if (f * p >= m) return f * p;
            return 10 * p;
        }

        private static Pen Frozen(Pen p) { p.Freeze(); return p; }
    }
}
