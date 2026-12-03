using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace HaulCore.Map
{
    /// <summary>
    /// Builds the full road map from the game's own files, on the game PC.
    ///
    /// The game keeps its data in .scs archives. SCS's official tool (scs_packer, downloaded
    /// from SCS) unpacks them. It can only unpack a whole archive, so we do one archive at a
    /// time: unpack, read its map sectors and city names, delete the unpacked copy, next.
    /// Archives that come later (DLCs) replace sectors from earlier ones, like in the game.
    /// </summary>
    public static class FullMapBuilder
    {
        public const string BuilderVersion = "2";   // bump to rebuild everyone's map after reader fixes
        private const string PackerUrl = "https://download.eurotrucksimulator2.com/scs_packer_1_55.zip";

        public sealed class Progress
        {
            public string Text = "";
            public double Fraction;    // 0..1
        }

        private static string ToolsDir => Dir(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), CoreConfig.AppFolderName, "tools"));
        private static string WorkDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), CoreConfig.AppFolderName, "mapbuild");
        private static string Dir(string p) { Directory.CreateDirectory(p); return p; }

        /// <summary>Telemetry game id ("eut2" / "ats") for HaulDeck's game setting ("ets2" / "ats").</summary>
        public static string TelemetryGame(string settingGame) => settingGame == "ets2" ? "eut2" : "ats";

        /// <summary>Archives that can hold map data, in the order the game stacks them.</summary>
        public static List<string> Archives(string gameFolder)
        {
            var all = Directory.GetFiles(gameFolder, "*.scs").Select(Path.GetFileName).ToList();
            var list = new List<string>();
            if (all.Contains("base_map.scs")) list.Add("base_map.scs");
            else if (all.Contains("base.scs")) list.Add("base.scs");
            if (all.Contains("def.scs")) list.Add("def.scs");   // city names
            list.AddRange(all.Where(a => a.StartsWith("dlc_", StringComparison.OrdinalIgnoreCase)).OrderBy(a => a, StringComparer.OrdinalIgnoreCase));
            return list.Select(a => Path.Combine(gameFolder, a)).ToList();
        }

        /// <summary>Changes whenever the game's archives change (update, new DLC) or the reader improves.</summary>
        public static string Fingerprint(string gameFolder)
        {
            var sb = new StringBuilder(BuilderVersion);
            foreach (var f in Directory.GetFiles(gameFolder, "*.scs").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var i = new FileInfo(f);
                sb.Append('|').Append(i.Name).Append(':').Append(i.Length).Append(':').Append(i.LastWriteTimeUtc.Ticks);
            }
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..16];
        }

        /// <param name="withRoadNet">Also build the lane-level road network (2nd|Seat) and save it next to the map.</param>
        public static async Task<FullMap> BuildAsync(string gameFolder, string settingGame, Action<Progress> report, Action<string> log, CancellationToken ct,
                                                     bool withRoadNet = false)
        {
            var progress = new Progress();
            void Say(string text, double f) { progress.Text = text; progress.Fraction = f; report?.Invoke(progress); log?.Invoke(text); }

            // 1. SCS's unpacking tool
            Say("Getting SCS's unpacking tool…", 0);
            var packer = await GetPackerAsync(log, ct).ConfigureAwait(false);

            // 2. Unpack and read each archive
            var archives = Archives(gameFolder);
            log?.Invoke("Archives: " + string.Join(", ", archives.Select(Path.GetFileName)));
            var sectors = new Dictionary<string, SectorData>(StringComparer.OrdinalIgnoreCase);   // last one wins
            var cityNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var roadLooks = new Dictionary<string, RoadLook>(StringComparer.OrdinalIgnoreCase);   // later archives win
            if (Directory.Exists(WorkDir)) TryDelete(WorkDir);

            for (int a = 0; a < archives.Count; a++)
            {
                ct.ThrowIfCancellationRequested();
                var archive = archives[a];
                var name = Path.GetFileName(archive);
                Say($"Reading {name} ({a + 1} of {archives.Count})…", 0.05 + 0.85 * a / archives.Count);

                var size = new FileInfo(archive).Length;
                var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(WorkDir))).AvailableFreeSpace;
                if (free < size * 3 + 500L * 1024 * 1024)
                {
                    log?.Invoke($"  Skipped {name}: not enough free disk space ({free / 1048576} MB free, needs about {size * 3 / 1048576} MB).");
                    continue;
                }

                var outDir = Path.Combine(WorkDir, Path.GetFileNameWithoutExtension(name));
                Directory.CreateDirectory(outDir);
                try
                {
                    var ok = await RunPackerAsync(packer, archive, outDir, log, ct).ConfigureAwait(false);
                    if (!ok) { log?.Invoke($"  {name}: unpacking failed, skipped."); continue; }
                    ReadArchiveFolder(outDir, name, sectors, cityNames, log);
                    if (withRoadNet) RoadNetBuilder.ReadRoadLooks(outDir, name, roadLooks, log);
                }
                finally
                {
                    TryDelete(outDir);
                }
            }

            // 3. Turn sectors into lines
            Say("Drawing the roads…", 0.92);
            RoadNet net = null;
            if (withRoadNet)
            {
                Say("Working out the lanes…", 0.9);
                net = RoadNetBuilder.Build(sectors, roadLooks, log);   // before Assemble, which frees node lists
            }
            var map = Assemble(sectors, cityNames, log);
            map.Game = TelemetryGame(settingGame);
            map.Id = Fingerprint(gameFolder);
            map.Save(FullMap.FileFor(map.Game));
            if (net != null)
            {
                net.Game = map.Game;
                net.Id = map.Id;
                net.Save(RoadNet.FileFor(net.Game));
            }
            TryDelete(WorkDir);
            Say($"Done: {map.Roads.Count:N0} roads, {map.Cities.Count} cities.", 1);
            return map;
        }

        // ---------------- unpacking ----------------

        private static async Task<string> GetPackerAsync(Action<string> log, CancellationToken ct)
        {
            var exe = Directory.GetFiles(ToolsDir, "scs_packer.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (exe != null) return exe;

            log?.Invoke("Downloading scs_packer from SCS…");
            var zip = Path.Combine(ToolsDir, "scs_packer.zip");
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd(CoreConfig.UserAgent);
                var bytes = await http.GetByteArrayAsync(PackerUrl, ct).ConfigureAwait(false);
                await File.WriteAllBytesAsync(zip, bytes, ct).ConfigureAwait(false);
            }
            ZipFile.ExtractToDirectory(zip, Path.Combine(ToolsDir, "scs_packer"), overwriteFiles: true);
            File.Delete(zip);
            exe = Directory.GetFiles(ToolsDir, "scs_packer.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (exe == null) throw new Exception("scs_packer.exe wasn't in SCS's download.");
            return exe;
        }

        private static async Task<bool> RunPackerAsync(string packer, string archive, string outDir, Action<string> log, CancellationToken ct)
        {
            var psi = new ProcessStartInfo(packer)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = outDir,
            };
            psi.ArgumentList.Add("extract");
            psi.ArgumentList.Add(archive);
            psi.ArgumentList.Add("-root");
            psi.ArgumentList.Add(outDir);

            using var p = Process.Start(psi);
            if (p == null) return false;
            try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }   // don't stutter the game
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            using (ct.Register(() => { try { p.Kill(true); } catch { } }))
                await p.WaitForExitAsync(ct).ConfigureAwait(false);
            var text = (await stdout.ConfigureAwait(false) + await stderr.ConfigureAwait(false)).Trim();
            if (p.ExitCode != 0 || text.Contains("*** ERROR"))
            {
                log?.Invoke("  scs_packer: " + (text.Length > 400 ? text[..400] : text));
                return p.ExitCode == 0;   // errors on single files are fine as long as it finished
            }
            return true;
        }

        // ---------------- reading an unpacked archive ----------------

        private static readonly Regex CityUnit = new Regex(@"city_data\s*:\s*city\.([a-z0-9_]+)\s*\{(?<body>[^}]*)\}", RegexOptions.Compiled);
        private static readonly Regex CityName = new Regex(@"\bcity_name\s*:\s*""([^""]*)""", RegexOptions.Compiled);

        private static void ReadArchiveFolder(string root, string archiveName, Dictionary<string, SectorData> sectors,
                                              Dictionary<string, string> cityNames, Action<string> log)
        {
            // Map sectors: map/<mapname>/sec+XXXX+YYYY.base
            var mapDir = Path.Combine(root, "map");
            int read = 0, problems = 0;
            if (Directory.Exists(mapDir))
            {
                foreach (var file in Directory.EnumerateFiles(mapDir, "*.base", SearchOption.AllDirectories))
                {
                    var key = Path.GetRelativePath(root, file).Replace('\\', '/');
                    SectorData data;
                    try { data = SectorReader.Read(File.ReadAllBytes(file)); }
                    catch (Exception ex) { data = new SectorData { Problem = ex.Message }; }
                    if (data.Problem != null)
                    {
                        if (problems++ < 5) log?.Invoke($"  {key}: {data.Problem}");
                        continue;
                    }
                    sectors[key] = data;
                    read++;
                }
            }

            // City names: def/city/*.sii and def/city.sii
            int names = 0, oddFiles = 0;
            var defDir = Path.Combine(root, "def");
            if (Directory.Exists(defDir))
            {
                foreach (var file in Directory.EnumerateFiles(defDir, "*.sii", SearchOption.AllDirectories)
                             .Where(f => f.Replace('\\', '/').Contains("/def/city")))
                {
                    string text;
                    try { text = File.ReadAllText(file); } catch { continue; }
                    if (!text.Contains("SiiNunit"))
                    {
                        // Not plain text (packed or scrambled): note what it starts with, for fixing later.
                        if (oddFiles++ < 3) log?.Invoke($"  {Path.GetFileName(file)}: not plain text (starts with \"{new string(text.Take(4).Select(c => char.IsControl(c) ? '.' : c).ToArray())}\")");
                        continue;
                    }
                    foreach (Match m in CityUnit.Matches(text))
                    {
                        var n = CityName.Match(m.Groups["body"].Value);
                        if (n.Success) { cityNames[m.Groups[1].Value] = n.Groups[1].Value; names++; }
                    }
                }
            }
            log?.Invoke($"  {archiveName}: {read} map sectors{(problems > 0 ? $" ({problems} unreadable)" : "")}, {names} city names");
        }

        // ---------------- sectors -> lines ----------------

        private static FullMap Assemble(Dictionary<string, SectorData> sectors, Dictionary<string, string> cityNames, Action<string> log)
        {
            var roads = sectors.Values.SelectMany(s => s.Roads).Distinct().ToList();
            var prefabs = sectors.Values.SelectMany(s => s.Prefabs).Distinct().ToList();
            var wanted = new HashSet<ulong>(roads);
            wanted.UnionWith(prefabs);
            var cityNodes = new HashSet<ulong>(sectors.Values.SelectMany(s => s.Cities).Select(c => c.Node));

            // Nodes from every sector (a road's two ends can sit in different sectors).
            var nodes = new Dictionary<ulong, MapNode>();
            var forwardOf = new Dictionary<ulong, List<ulong>>();    // item -> nodes that have it in front
            var backwardOf = new Dictionary<ulong, List<ulong>>();   // item -> nodes that have it behind
            foreach (var s in sectors.Values)
            {
                foreach (var n in s.Nodes)
                {
                    bool f = wanted.Contains(n.Forward), b = wanted.Contains(n.Backward);
                    if (!f && !b && !cityNodes.Contains(n.Uid)) continue;
                    nodes[n.Uid] = n;
                    if (f) Add(forwardOf, n.Forward, n.Uid);
                    if (b) Add(backwardOf, n.Backward, n.Uid);
                }
                s.Nodes = null;   // free memory as we go
            }
            log?.Invoke($"Sectors: {sectors.Count}, nodes: {nodes.Count:N0}, roads: {roads.Count:N0}, junctions: {prefabs.Count:N0}");

            // Which way round are the rotation numbers stored? Try both on some roads and keep
            // the one whose road directions point along the roads.
            var order = PickQuaternionOrder(roads, forwardOf, backwardOf, nodes, log);

            var map = new FullMap();
            int missing = 0;
            foreach (var r in roads)
            {
                if (!TryEnds(r, forwardOf, backwardOf, nodes, out var a, out var b)) { missing++; continue; }
                map.Roads.Add(Curve(a, b, order));
            }
            foreach (var p in prefabs)
            {
                var pts = new List<MapNode>();
                if (forwardOf.TryGetValue(p, out var f)) pts.AddRange(f.Where(nodes.ContainsKey).Select(u => nodes[u]));
                if (backwardOf.TryGetValue(p, out var bw)) pts.AddRange(bw.Where(nodes.ContainsKey).Select(u => nodes[u]));
                pts = pts.GroupBy(n => n.Uid).Select(g => g.First()).ToList();
                if (pts.Count < 2) continue;
                var cx = pts.Average(n => n.X); var cz = pts.Average(n => n.Z);
                // Star from the middle of the junction to each connection: a simple stand-in for its real shape.
                var line = new List<float>();
                foreach (var n in pts) { line.Add((float)cx); line.Add((float)cz); line.Add((float)n.X); line.Add((float)n.Z); }
                map.Junctions.Add(line.ToArray());
            }

            // Cities: token -> unit name -> readable name. Try both letter orders and keep the one that matches.
            var cities = sectors.Values.SelectMany(s => s.Cities).ToList();
            bool lowFirst = cities.Count(c => cityNames.ContainsKey(SectorReader.TokenToString(c.Token, true)))
                         >= cities.Count(c => cityNames.ContainsKey(SectorReader.TokenToString(c.Token, false)));
            var seen = new HashSet<string>();
            foreach (var c in cities)
            {
                if ((c.Flags & 1) != 0) continue;                     // "don't show in UI map"
                if (!nodes.TryGetValue(c.Node, out var n)) continue;
                var unit = SectorReader.TokenToString(c.Token, lowFirst);
                var name = cityNames.TryGetValue(unit, out var nice) ? nice : Pretty(unit);
                if (!seen.Add(name)) continue;
                map.Cities.Add(new MapCity { Name = name, X = n.X, Z = n.Z });
            }
            log?.Invoke($"Built: {map.Roads.Count:N0} roads ({missing:N0} without both ends), {map.Junctions.Count:N0} junctions, {map.Cities.Count} cities (names matched: {cities.Count(c => cityNames.ContainsKey(SectorReader.TokenToString(c.Token, lowFirst)))}/{cities.Count})");
            return map;
        }

        internal static bool TryEnds(ulong road, Dictionary<ulong, List<ulong>> forwardOf, Dictionary<ulong, List<ulong>> backwardOf,
                                    Dictionary<ulong, MapNode> nodes, out MapNode a, out MapNode b)
        {
            a = b = default;
            if (!forwardOf.TryGetValue(road, out var fs) || !backwardOf.TryGetValue(road, out var bs)) return false;
            var af = fs.FirstOrDefault(nodes.ContainsKey);
            var bf = bs.FirstOrDefault(nodes.ContainsKey);
            if (af == 0 || bf == 0) return false;
            a = nodes[af]; b = nodes[bf];
            return true;
        }

        /// <summary>0 = (x, y, z, w), 1 = (w, x, y, z), -1 = draw straight lines.</summary>
        internal static int PickQuaternionOrder(List<ulong> roads, Dictionary<ulong, List<ulong>> forwardOf, Dictionary<ulong, List<ulong>> backwardOf,
                                               Dictionary<ulong, MapNode> nodes, Action<string> log)
        {
            double[] score = new double[2];
            int samples = 0;
            foreach (var r in roads)
            {
                if (samples >= 2000) break;
                if (!TryEnds(r, forwardOf, backwardOf, nodes, out var a, out var b)) continue;
                double cx = b.X - a.X, cz = b.Z - a.Z, len = Math.Sqrt(cx * cx + cz * cz);
                if (len < 10) continue;
                for (int o = 0; o < 2; o++)
                {
                    var (tx, _, tz) = Forward(a, o);
                    score[o] += (tx * cx + tz * cz) / len;   // 1 = points exactly along the road
                }
                samples++;
            }
            if (samples == 0) return -1;
            var best = score[0] >= score[1] ? 0 : 1;
            var avg = score[best] / samples;
            log?.Invoke($"Road directions: order {best}, agreement {avg:0.00} ({samples} samples)");
            return avg > 0.6 ? best : -1;
        }

        /// <summary>The node's forward direction: (0, 0, -1) rotated by its quaternion.</summary>
        internal static (double X, double Y, double Z) Forward(MapNode n, int order)
        {
            double w, x, y, z;
            if (order == 0) { x = n.Q0; y = n.Q1; z = n.Q2; w = n.Q3; }
            else { w = n.Q0; x = n.Q1; y = n.Q2; z = n.Q3; }
            // v' = v + w·t + q×t, with t = 2·(q×v), v = (0, 0, -1)
            double vx = 0, vy = 0, vz = -1;
            double tx = 2 * (y * vz - z * vy), ty = 2 * (z * vx - x * vz), tz = 2 * (x * vy - y * vx);
            return (vx + w * tx + (y * tz - z * ty),
                    vy + w * ty + (z * tx - x * tz),
                    vz + w * tz + (x * ty - y * tx));
        }

        /// <summary>The road between two nodes: a Hermite curve (tangents = node direction × distance).</summary>
        internal static float[] Curve(MapNode a, MapNode b, int order)
        {
            double dx = b.X - a.X, dz = b.Z - a.Z, d = Math.Sqrt(dx * dx + dz * dz);
            if (order < 0 || d < 1) return new[] { (float)a.X, (float)a.Z, (float)b.X, (float)b.Z };

            var (t0x, _, t0z) = Forward(a, order);
            var (t1x, _, t1z) = Forward(b, order);
            t0x *= d; t0z *= d; t1x *= d; t1z *= d;

            int steps = Math.Clamp((int)(d / 15), 1, 40);
            var pts = new float[(steps + 1) * 2];
            for (int i = 0; i <= steps; i++)
            {
                double t = (double)i / steps, t2 = t * t, t3 = t2 * t;
                double h00 = 2 * t3 - 3 * t2 + 1, h10 = t3 - 2 * t2 + t, h01 = -2 * t3 + 3 * t2, h11 = t3 - t2;
                pts[i * 2] = (float)(h00 * a.X + h10 * t0x + h01 * b.X + h11 * t1x);
                pts[i * 2 + 1] = (float)(h00 * a.Z + h10 * t0z + h01 * b.Z + h11 * t1z);
            }
            return pts;
        }

        private static string Pretty(string unit) =>
            string.Join(" ", unit.Split('_', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpperInvariant(w[0]) + w[1..]));

        internal static void Add(Dictionary<ulong, List<ulong>> d, ulong key, ulong value)
        {
            if (!d.TryGetValue(key, out var l)) d[key] = l = new List<ulong>(2);
            l.Add(value);
        }

        private static void TryDelete(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
            catch (Exception ex) { CoreConfig.Log("Couldn't delete " + dir + ": " + ex.Message); }
        }
    }
}
