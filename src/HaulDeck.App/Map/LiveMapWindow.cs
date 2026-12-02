using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
        private string _fullMapGame;
        private volatile bool _fullMapDirty = true;
        private readonly Func<string> _fullMapStatus;
        private DateTime _lastInfo;

        public LiveMapWindow(Func<TruckState> state, Monitors.Monitor monitor, Func<string> fullMapStatus = null)
        {
            _state = state;
            _fullMapStatus = fullMapStatus ?? (() => "");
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
            if (s != null && !string.IsNullOrEmpty(s.Game) && (_fullMapDirty || _fullMapGame != s.Game))
            {
                _fullMapDirty = false;
                _fullMapGame = s.Game;
                var game = s.Game;
                System.Threading.Tasks.Task.Run(() => { var m = FullMap.Load(FullMap.FileFor(game)); return (m, MapView.Prepare(m)); })
                    .ContinueWith(t =>
                    {
                        if (t.IsFaulted) { Log.Write("Full map: " + t.Exception?.GetBaseException().Message); return; }
                        Dispatcher.BeginInvoke(new Action(() => { _view.SetFullMap(t.Result.m, t.Result.Item2); UpdateEmpty(); }));
                    });
            }
            if (_store != null && _store.Version != _storeVersion)
            {
                _storeVersion = _store.Version;
                _view.SetMap(_store.Roads(), _store.Cities());
            }
            _view.SetTruck(s);
            UpdateEmpty();
            if (DateTime.UtcNow - _lastInfo > TimeSpan.FromMilliseconds(250)) UpdateInfo(s);
        }

        /// <summary>Call when the full map file changed (the deck PC just received a new one).</summary>
        public void FullMapUpdated() => _fullMapDirty = true;

        private void UpdateEmpty() =>
            _empty.Visibility = (_store == null || _store.IsEmpty) && !_view.HasFullMap ? Visibility.Visible : Visibility.Collapsed;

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
                _learned.Text = $"You've driven {(metric ? $"{km:0} km" : $"{km / 1.60934:0} mi")} of road" +
                                (_view.HasFullMap ? "" : $", {_store.Cities().Count} cities found");
                var fm = _fullMapStatus();
                if (!string.IsNullOrEmpty(fm) && fm != "Full map ready") _learned.Text += "\n" + fm;
                else if (!_view.HasFullMap) _learned.Text += "\nTip: build the full map on the game PC to see every road.";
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

        // Full map from the game files, drawn into a picture that's only redrawn when needed.
        private FullMap _full;
        private const double FullCellSize = 10000;   // metres
        private BitmapSource _layer;
        private Rect _layerWorld;          // the part of the world the picture covers
        private double _layerScale;
        private DispatcherTimer _layerTimer;
        public bool HasFullMap => _full != null && _full.Roads.Count > 0;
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
        private static readonly Brush DrivenBrush = new SolidColorBrush(Color.FromRgb(110, 170, 235));   // roads you've driven (on top of the full map)
        private static readonly Brush FullRoadBrush = new SolidColorBrush(Color.FromRgb(72, 78, 88));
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

        // ---------- full map: simplified copies for zooming out, drawn on a background thread ----------

        /// <summary>Roads split into 10 km squares, at several levels of detail.</summary>
        public sealed class Prepared
        {
            public static readonly double[] Steps = { 0, 30, 120, 500, 2000 };   // metres between kept points
            public readonly List<Dictionary<(int, int), List<float[]>>> Levels = new List<Dictionary<(int, int), List<float[]>>>();
        }

        /// <summary>Heavy work, done off the window's thread.</summary>
        public static Prepared Prepare(FullMap map)
        {
            if (map == null) return null;
            var prep = new Prepared();
            // The game stores roads as short pieces (often under 100 m). Join pieces that meet
            // into long lines first, so simplifying for zoomed-out views keeps the whole road.
            var chains = Chain(map.Roads.Where(l => l != null && l.Length >= 4).ToList());
            chains.AddRange(map.Junctions.Where(l => l != null && l.Length >= 4));
            int drawn = 0;
            foreach (var step in Prepared.Steps)
            {
                var cells = new Dictionary<(int, int), List<float[]>>();
                foreach (var line in chains)
                {
                    var simple = step <= 0 ? line : Simplify(line, step);
                    if (simple == null) continue;
                    var key = ((int)Math.Floor(simple[0] / FullCellSize), (int)Math.Floor(simple[1] / FullCellSize));
                    if (!cells.TryGetValue(key, out var list)) cells[key] = list = new List<float[]>();
                    list.Add(simple);
                    if (step <= 0) drawn++;
                }
                prep.Levels.Add(cells);
            }
            Log.Write($"Full map prepared: {map.Roads.Count} road pieces -> {chains.Count} lines ({drawn} drawable).");
            return prep;
        }

        /// <summary>Joins road pieces whose ends meet (within 1 m) into longer lines.</summary>
        private static List<float[]> Chain(List<float[]> pieces)
        {
            static (long, long) Key(float x, float z) => ((long)Math.Round(x), (long)Math.Round(z));
            var byEnd = new Dictionary<(long, long), List<int>>();
            void Add((long, long) k, int i) { if (!byEnd.TryGetValue(k, out var l)) byEnd[k] = l = new List<int>(2); l.Add(i); }
            for (int i = 0; i < pieces.Count; i++)
            {
                var p = pieces[i];
                Add(Key(p[0], p[1]), i);
                Add(Key(p[p.Length - 2], p[p.Length - 1]), i);
            }

            var used = new bool[pieces.Count];
            var result = new List<float[]>();
            for (int i = 0; i < pieces.Count; i++)
            {
                if (used[i]) continue;
                used[i] = true;
                var pts = new List<float>(pieces[i]);
                Extend(pts, atEnd: true);
                Extend(pts, atEnd: false);
                result.Add(pts.ToArray());
            }
            return result;

            // Keep adding the next unused piece that touches this end.
            void Extend(List<float> pts, bool atEnd)
            {
                while (true)
                {
                    var k = atEnd ? Key(pts[pts.Count - 2], pts[pts.Count - 1]) : Key(pts[0], pts[1]);
                    if (!byEnd.TryGetValue(k, out var cands)) return;
                    int next = -1;
                    foreach (var c in cands) if (!used[c]) { next = c; break; }
                    if (next < 0) return;
                    used[next] = true;
                    var q = pieces[next];
                    bool startsHere = Key(q[0], q[1]) == k;
                    // Points of q moving away from the shared point (shared point left out).
                    var add = new List<float>(q.Length);
                    if (startsHere)
                        for (int j = 2; j < q.Length; j += 2) { add.Add(q[j]); add.Add(q[j + 1]); }
                    else
                        for (int j = q.Length - 4; j >= 0; j -= 2) { add.Add(q[j]); add.Add(q[j + 1]); }
                    if (atEnd) pts.AddRange(add);
                    else
                    {
                        // Prepending: add's points run away from the shared point, so reverse them pairwise.
                        var rev = new List<float>(add.Count);
                        for (int j = add.Count - 2; j >= 0; j -= 2) { rev.Add(add[j]); rev.Add(add[j + 1]); }
                        pts.InsertRange(0, rev);
                    }
                }
            }
        }

        /// <summary>Keep points at least <paramref name="step"/> apart (always the ends). Tiny bits vanish.</summary>
        private static float[] Simplify(float[] l, double step)
        {
            var outPts = new List<float> { l[0], l[1] };
            double lx = l[0], lz = l[1], total = 0;
            for (int i = 2; i < l.Length; i += 2)
            {
                double d = Math.Abs(l[i] - lx) + Math.Abs(l[i + 1] - lz);
                total += d;
                bool last = i + 2 >= l.Length;
                if (d < step && !last) continue;
                outPts.Add(l[i]); outPts.Add(l[i + 1]);
                lx = l[i]; lz = l[i + 1];
            }
            // Never drop a road: even a short one is still a dot or a dash on screen.
            return outPts.ToArray();
        }

        private Prepared _prepared;
        private bool _renderPending;
        private (Rect World, double Scale, int Level)? _wanted;

        public void SetFullMap(FullMap map, Prepared prepared)
        {
            _full = map;
            _prepared = prepared;
            _layer = null;
            _wanted = null;
            if (map != null && map.Roads.Count > 0 && _truck == null && !_centred && map.Cities.Count > 0)
            {
                _cx = map.Cities.Average(c => c.X); _cz = map.Cities.Average(c => c.Z); _scale = 0.004;
            }
            InvalidateVisual();
        }

        /// <summary>Ask the background thread for a new picture of the current view (latest request wins).</summary>
        private void RequestLayer()
        {
            if (_prepared == null || ActualWidth < 10 || ActualHeight < 10) return;
            int pw = (int)Math.Min(ActualWidth * 2, 4096), ph = (int)Math.Min(ActualHeight * 2, 4096);
            var world = new Rect(_cx - pw / 2.0 / _scale, _cz - ph / 2.0 / _scale, pw / _scale, ph / _scale);
            var metresPerPixel = 1 / _scale;
            int level = 0;
            for (int i = Prepared.Steps.Length - 1; i >= 0; i--)
                if (Prepared.Steps[i] <= metresPerPixel * 2) { level = i; break; }
            _wanted = (world, _scale, level);
            if (_renderPending) return;   // it picks up _wanted when the current one finishes
            StartRender();
        }

        private void StartRender()
        {
            if (_wanted == null || _prepared == null) return;
            var (world, scale, level) = _wanted.Value;
            _wanted = null;
            _renderPending = true;
            var cells = _prepared.Levels[level];
            int pw = (int)Math.Round(world.Width * scale), ph = (int)Math.Round(world.Height * scale);
            var width = Math.Clamp(1 + scale * 5, 1, 9);
            LayerRenderer.Render(cells, world, scale, pw, ph, width, bmp =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _renderPending = false;
                    if (bmp == null && LayerRenderer.BackgroundFailed)
                        bmp = LayerRenderer.DrawNow(cells, world, scale, pw, ph, width);   // fallback: draw here
                    if (bmp != null)
                    {
                        _layer = bmp;
                        _layerWorld = world;
                        _layerScale = scale;
                        InvalidateVisual();
                    }
                    if (_wanted != null) StartRender();
                }));
            });
        }

        /// <summary>Does the picture still cover the view at about the right zoom? If not, ask for a new one.</summary>
        private void CheckLayer()
        {
            if (_prepared == null) return;
            var view = new Rect(_cx - ActualWidth / 2 / _scale, _cz - ActualHeight / 2 / _scale, ActualWidth / _scale, ActualHeight / _scale);
            bool outside = _layer == null || !_layerWorld.Contains(view);
            bool zoomed = _layer != null && Math.Abs(_layerScale - _scale) / _scale > 0.01;
            if (outside) { RequestLayer(); return; }
            if (zoomed)
            {
                // Wait until zooming stops; until then the old picture is stretched.
                if (_layerTimer == null)
                {
                    _layerTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
                    _layerTimer.Tick += (_, __) => { _layerTimer.Stop(); RequestLayer(); };
                }
                _layerTimer.Stop();
                _layerTimer.Start();
            }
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

            // Full map (from the game files), underneath everything.
            CheckLayer();
            if (_layer != null)
            {
                var tl = ToScreen(_layerWorld.Left, _layerWorld.Top);
                var br = ToScreen(_layerWorld.Right, _layerWorld.Bottom);
                dc.DrawImage(_layer, new Rect(tl, br));
            }

            // Roads: drawn in world units, so the pen is scaled back to a few pixels wide.
            if (_roadGeometry != null)
            {
                var widthPx = Math.Clamp(2 + _scale * 6, 2, 12);
                var casing = new Pen(RoadCasing.Brush, (widthPx + 2) / _scale) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
                var road = new Pen(HasFullMap ? DrivenBrush : RoadBrush, widthPx / _scale) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
                dc.PushTransform(new MatrixTransform(_scale, 0, 0, _scale, ActualWidth / 2 - _cx * _scale, ActualHeight / 2 - _cz * _scale));
                dc.DrawGeometry(null, casing, _roadGeometry);
                dc.DrawGeometry(null, road, _roadGeometry);
                dc.Pop();
            }

            var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

            // Job destination, if the map already knows that city.
            MapCity dest = null;
            if (_truck?.Job != null && !string.IsNullOrEmpty(_truck.Job.To))
                dest = (_full?.Cities ?? new List<MapCity>()).Concat(_cities)
                    .FirstOrDefault(c => string.Equals(c.Name, _truck.Job.To, StringComparison.OrdinalIgnoreCase));
            if (dest != null && _truck != null)
            {
                var dash = new Pen(DestBrush, 2) { DashStyle = DashStyles.Dash };
                dc.DrawLine(dash, ToScreen(_truck.X, _truck.Z), ToScreen(dest.X, dest.Z));
            }

            // Cities: from the full map (all of them) plus the ones learned from jobs, without overlapping labels.
            var allCities = (_full?.Cities ?? new List<MapCity>()).Concat(_cities)
                .GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            var taken = new List<Rect>();
            var fontSize = _scale < 0.003 ? 11 : _scale < 0.02 ? 13 : 15;
            foreach (var c in allCities.OrderByDescending(c => c == dest || string.Equals(c.Name, dest?.Name, StringComparison.OrdinalIgnoreCase)))
            {
                var p = ToScreen(c.X, c.Z);
                if (p.X < -200 || p.Y < -50 || p.X > ActualWidth + 200 || p.Y > ActualHeight + 50) continue;
                var isDest = dest != null && string.Equals(c.Name, dest.Name, StringComparison.OrdinalIgnoreCase);
                var text = new FormattedText(c.Name, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, LabelFace, fontSize, isDest ? DestBrush : CityDot, dpi);
                var box = new Rect(p.X - 6, p.Y - text.Height / 2, text.Width + 16, text.Height);
                if (!isDest && taken.Any(t => t.IntersectsWith(box))) continue;
                taken.Add(box);
                dc.DrawEllipse(isDest ? DestBrush : CityDot, null, p, isDest ? 7 : 4, isDest ? 7 : 4);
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
