using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using HaulDeck.Net;

namespace HaulDeck.Map
{
    /// <summary>A named place the map learned (a city you picked up or delivered in).</summary>
    public sealed class MapCity
    {
        public string Name { get; set; } = "";
        public double X { get; set; }
        public double Z { get; set; }
    }

    /// <summary>
    /// The map that learns: records the roads you drive (one per game) and the cities you do
    /// jobs in, and saves them in %APPDATA%\HaulDeck\maps. Only roads that aren't on the map
    /// yet are stored, so driving the same road again doesn't make the file grow.
    /// </summary>
    public sealed class MapStore
    {
        // ---------- one store per game ----------
        private static readonly Dictionary<string, MapStore> Stores = new Dictionary<string, MapStore>();

        public static MapStore For(string game)
        {
            game = string.IsNullOrWhiteSpace(game) ? "unknown" : game.Trim().ToLowerInvariant();
            lock (Stores)
            {
                if (!Stores.TryGetValue(game, out var store))
                {
                    store = new MapStore(game);
                    store.Load();
                    Stores[game] = store;
                }
                return store;
            }
        }

        public static void SaveAll()
        {
            lock (Stores)
                foreach (var s in Stores.Values) s.Save();
        }

        // ---------- data ----------
        private const double SampleMeters = 20;    // one point every 20 m
        private const double CellMeters = 25;      // "is this road already known?" grid
        private const double JumpMeters = 300;     // farther than this in one step = ferry, train or teleport
        private const int MinPointsBeforeJoin = 3;

        public string Game { get; }
        private readonly object _lock = new object();
        private readonly List<List<(float X, float Z)>> _segments = new List<List<(float, float)>>();
        private readonly Dictionary<long, int> _cells = new Dictionary<long, int>();   // cell -> segment index
        private readonly List<MapCity> _cities = new List<MapCity>();
        private List<(float X, float Z)> _open;    // road being drawn right now
        private int _openIndex = -1;
        private (double X, double Z)? _lastSample;
        private (double X, double Z)? _lastPos;
        private bool _hadJob;
        private int _jobsDone = -1;
        private JobInfo _lastJob;
        private bool _dirty;
        private DateTime _lastSave = DateTime.UtcNow;

        /// <summary>Goes up whenever the roads or cities change (the window redraws then).</summary>
        public int Version { get; private set; }

        private MapStore(string game) { Game = game; }

        private static string Folder
        {
            get
            {
                var dir = Path.Combine(AppInfo.DataDir, "maps");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        private string RoadsFile => Path.Combine(Folder, Game + "-roads.bin");
        private string CitiesFile => Path.Combine(Folder, Game + "-cities.json");

        /// <summary>A copy of the roads for drawing.</summary>
        public List<(float X, float Z)[]> Roads()
        {
            lock (_lock) return _segments.Where(s => s.Count > 1).Select(s => s.ToArray()).ToList();
        }

        public List<MapCity> Cities()
        {
            lock (_lock) return _cities.Select(c => new MapCity { Name = c.Name, X = c.X, Z = c.Z }).ToList();
        }

        public double KnownKm
        {
            get
            {
                lock (_lock)
                {
                    double m = 0;
                    foreach (var s in _segments)
                        for (int i = 1; i < s.Count; i++) m += Dist(s[i - 1].X, s[i - 1].Z, s[i].X, s[i].Z);
                    return m / 1000;
                }
            }
        }

        public bool IsEmpty { get { lock (_lock) return _segments.Count == 0 && _cities.Count == 0; } }

        // ---------- learning ----------

        /// <summary>Feed every state message from the game. Cheap: most calls return at once.</summary>
        public void Feed(TruckState s)
        {
            if (s == null || !s.SdkActive) return;
            if (s.X == 0 && s.Z == 0) return;   // older game plugin, or no truck yet

            lock (_lock)
            {
                LearnCities(s);
                if (s.Paused) return;

                var pos = (s.X, s.Z);
                if (_lastPos.HasValue && Dist(_lastPos.Value.X, _lastPos.Value.Z, pos.Item1, pos.Item2) > JumpMeters)
                {
                    // Ferry, train, teleport or a new profile: don't draw a line across the sea.
                    CloseRoad();
                    _lastSample = null;
                }
                _lastPos = pos;

                if (_lastSample.HasValue && Dist(_lastSample.Value.X, _lastSample.Value.Z, pos.Item1, pos.Item2) < SampleMeters)
                    return;
                var previous = _lastSample;
                _lastSample = pos;

                var onKnownRoad = IsKnown(pos.Item1, pos.Item2);
                if (_open == null)
                {
                    if (onKnownRoad) return;   // nothing new here
                    // Leaving the known roads: start a new road from the last point (so it connects).
                    _open = new List<(float, float)>();
                    _segments.Add(_open);
                    _openIndex = _segments.Count - 1;
                    if (previous.HasValue) _open.Add(((float)previous.Value.X, (float)previous.Value.Z));
                }

                _open.Add(((float)pos.Item1, (float)pos.Item2));
                Mark(pos.Item1, pos.Item2, _openIndex);
                Changed();

                // Back on a road we already know: finish this one there.
                if (onKnownRoad && _open.Count >= MinPointsBeforeJoin) CloseRoad();
            }

            if (_dirty && DateTime.UtcNow - _lastSave > TimeSpan.FromSeconds(30)) Save();
        }

        private void LearnCities(TruckState s)
        {
            var hasJob = s.Job != null && !string.IsNullOrEmpty(s.Job.To);
            var slow = Math.Abs(s.Speed) < 3;

            // A new job: you're at the pickup, so this is the "from" city.
            if (hasJob && !_hadJob && slow && !string.IsNullOrEmpty(s.Job.From))
                AddCity(s.Job.From, s.X, s.Z);

            // A delivery: you're at the drop-off, so this is the "to" city.
            if (_jobsDone >= 0 && s.JobsDone > _jobsDone && _lastJob != null && !string.IsNullOrEmpty(_lastJob.To))
                AddCity(_lastJob.To, s.X, s.Z);

            _hadJob = hasJob;
            _jobsDone = s.JobsDone;
            if (hasJob) _lastJob = s.Job;
        }

        private void AddCity(string name, double x, double z)
        {
            if (_cities.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))) return;
            _cities.Add(new MapCity { Name = name, X = x, Z = z });
            Changed();
        }

        /// <summary>Is there already a road (not the one being drawn) within about one cell?</summary>
        private bool IsKnown(double x, double z)
        {
            var cx = (long)Math.Floor(x / CellMeters);
            var cz = (long)Math.Floor(z / CellMeters);
            for (long dx = -1; dx <= 1; dx++)
                for (long dz = -1; dz <= 1; dz++)
                    if (_cells.TryGetValue(Key(cx + dx, cz + dz), out var seg) && seg != _openIndex)
                        return true;
            return false;
        }

        private void Mark(double x, double z, int segment)
        {
            var k = Key((long)Math.Floor(x / CellMeters), (long)Math.Floor(z / CellMeters));
            if (!_cells.ContainsKey(k)) _cells[k] = segment;
        }

        private static long Key(long cx, long cz) => (cx << 32) ^ (cz & 0xffffffffL);

        private void CloseRoad()
        {
            if (_open != null && _open.Count < 2) { _segments.RemoveAt(_openIndex); }
            _open = null;
            _openIndex = -1;
        }

        private void Changed()
        {
            _dirty = true;
            Version++;
        }

        private static double Dist(double x1, double z1, double x2, double z2)
        {
            var dx = x2 - x1; var dz = z2 - z1;
            return Math.Sqrt(dx * dx + dz * dz);
        }

        // ---------- saving ----------

        public void Save()
        {
            lock (_lock)
            {
                if (!_dirty) return;
                try
                {
                    var tmp = RoadsFile + ".tmp";
                    using (var w = new BinaryWriter(File.Create(tmp)))
                    {
                        w.Write(0x4D444448);   // "HDDM"
                        w.Write(1);            // file version
                        var roads = _segments.Where(s => s.Count > 1).ToList();
                        w.Write(roads.Count);
                        foreach (var r in roads)
                        {
                            w.Write(r.Count);
                            foreach (var (x, z) in r) { w.Write(x); w.Write(z); }
                        }
                    }
                    File.Move(tmp, RoadsFile, overwrite: true);
                    File.WriteAllText(CitiesFile, JsonSerializer.Serialize(_cities, new JsonSerializerOptions { WriteIndented = true }));
                    _dirty = false;
                    _lastSave = DateTime.UtcNow;
                }
                catch (Exception ex)
                {
                    Log.Write("Map save failed: " + ex.Message);
                }
            }
        }

        private void Load()
        {
            lock (_lock)
            {
                try
                {
                    if (File.Exists(RoadsFile))
                    {
                        using var r = new BinaryReader(File.OpenRead(RoadsFile));
                        if (r.ReadInt32() == 0x4D444448 && r.ReadInt32() == 1)
                        {
                            var count = r.ReadInt32();
                            for (int i = 0; i < count; i++)
                            {
                                var n = r.ReadInt32();
                                var seg = new List<(float, float)>(n);
                                for (int j = 0; j < n; j++) seg.Add((r.ReadSingle(), r.ReadSingle()));
                                _segments.Add(seg);
                                var index = _segments.Count - 1;
                                foreach (var (x, z) in seg) Mark(x, z, index);
                            }
                        }
                    }
                    if (File.Exists(CitiesFile))
                        _cities.AddRange(JsonSerializer.Deserialize<List<MapCity>>(File.ReadAllText(CitiesFile)) ?? new List<MapCity>());
                }
                catch (Exception ex)
                {
                    Log.Write("Map load failed: " + ex.Message);
                }
                Version++;
            }
        }

        /// <summary>Forget everything learned for this game.</summary>
        public void Clear()
        {
            lock (_lock)
            {
                _segments.Clear();
                _cells.Clear();
                _cities.Clear();
                _open = null;
                _openIndex = -1;
                _lastSample = null;
                _dirty = true;
                Version++;
            }
            Save();
        }
    }
}
