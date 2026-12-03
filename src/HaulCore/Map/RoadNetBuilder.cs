using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace HaulCore.Map
{
    /// <summary>
    /// Builds the lane-level <see cref="RoadNet"/> from map sectors plus the game's road looks.
    ///
    /// Like the rest of the reader, it doesn't assume a fixed file layout where it can check
    /// instead: a road's look is one of the first few values after its header, and we find
    /// which one by seeing which position matches the names in the game's road_look files.
    /// </summary>
    internal static class RoadNetBuilder
    {
        // ---------------- road looks (def/world/road_look*.sii) ----------------

        private static readonly Regex LookUnit = new Regex(@"road_look\s*:\s*road\.([a-z0-9_]+)\s*\{", RegexOptions.Compiled);
        private static readonly Regex LaneLeft = new Regex(@"^\s*lanes_left\[\d*\]\s*:", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex LaneRight = new Regex(@"^\s*lanes_right\[\d*\]\s*:", RegexOptions.Compiled | RegexOptions.Multiline);

        public static void ReadRoadLooks(string root, string archiveName, Dictionary<string, RoadLook> looks, Action<string> log)
        {
            var dir = Path.Combine(root, "def", "world");
            if (!Directory.Exists(dir)) return;
            int count = 0, odd = 0;
            foreach (var file in Directory.EnumerateFiles(dir, "*.sii", SearchOption.AllDirectories))
            {
                string text;
                try { text = File.ReadAllText(file); } catch { continue; }
                if (!text.Contains("road_look")) continue;
                if (!text.Contains("SiiNunit")) { if (odd++ < 3) log?.Invoke($"  {Path.GetFileName(file)}: road looks not plain text"); continue; }

                var units = LookUnit.Matches(text);
                for (int u = 0; u < units.Count; u++)
                {
                    int start = units[u].Index + units[u].Length;
                    int end = text.IndexOf("\n}", start, StringComparison.Ordinal);
                    if (end < 0) end = u + 1 < units.Count ? units[u + 1].Index : text.Length;
                    var body = text.Substring(start, end - start);

                    var look = new RoadLook
                    {
                        Name = units[u].Groups[1].Value,
                        LanesLeft = LaneLeft.Matches(body).Count,
                        LanesRight = LaneRight.Matches(body).Count,
                        FromGameFiles = true,
                    };
                    var offset = Number(body, "road_offset");
                    if (offset is float off) look.CenterGap = Math.Max(0, off);
                    var lw = Number(body, "lane_width");
                    if (lw is float w && w > 2 && w < 8) look.LaneWidth = w;
                    looks[look.Name] = look;
                    count++;
                }
            }
            if (count > 0) log?.Invoke($"  {archiveName}: {count} road looks");
        }

        /// <summary>Reads "name: 1.5" or "name: &amp;3fc00000" (SCS writes some floats as hex bits).</summary>
        private static float? Number(string body, string name)
        {
            var m = Regex.Match(body, @"^\s*" + name + @"\s*:\s*(&[0-9a-fA-F]{8}|-?[0-9.]+)", RegexOptions.Multiline);
            if (!m.Success) return null;
            var v = m.Groups[1].Value;
            if (v.StartsWith("&")) return BitConverter.Int32BitsToSingle(int.Parse(v[1..], NumberStyles.HexNumber));
            return float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : null;
        }

        // ---------------- sectors -> road network ----------------

        public static RoadNet Build(Dictionary<string, SectorData> sectors, Dictionary<string, RoadLook> looks, Action<string> log)
        {
            var net = new RoadNet();
            var roads = sectors.Values.SelectMany(s => s.Roads).Distinct().ToList();
            foreach (var p in sectors.Values.SelectMany(s => s.Prefabs)) net.Prefabs.Add(p);
            var wanted = new HashSet<ulong>(roads);
            wanted.UnionWith(net.Prefabs);

            var nodes = new Dictionary<ulong, MapNode>();
            var forwardOf = new Dictionary<ulong, List<ulong>>();
            var backwardOf = new Dictionary<ulong, List<ulong>>();
            foreach (var s in sectors.Values)
                foreach (var n in s.Nodes)
                {
                    bool f = wanted.Contains(n.Forward), b = wanted.Contains(n.Backward);
                    if (!f && !b) continue;
                    nodes[n.Uid] = n;
                    if (f) FullMapBuilder.Add(forwardOf, n.Forward, n.Uid);
                    if (b) FullMapBuilder.Add(backwardOf, n.Backward, n.Uid);
                }

            var order = FullMapBuilder.PickQuaternionOrder(roads, forwardOf, backwardOf, nodes, null);

            foreach (var n in nodes.Values)
            {
                var (fx, _, fz) = order < 0 ? (0.0, 0.0, -1.0) : FullMapBuilder.Forward(n, order);
                var len = Math.Sqrt(fx * fx + fz * fz);
                if (len < 1e-6) { fx = 0; fz = -1; len = 1; }
                net.Nodes[n.Uid] = new NetNode
                {
                    Uid = n.Uid, X = n.X, Z = n.Z, DirX = (float)(fx / len), DirZ = (float)(fz / len),
                    Forward = n.Forward, Backward = n.Backward,
                };
            }

            // Which road word is the look? Try each position and both letter orders.
            var words = new Dictionary<ulong, ulong[]>();
            foreach (var s in sectors.Values)
                foreach (var kv in s.RoadWords) words[kv.Key] = kv.Value;

            int bestPos = -1; bool bestLow = true; int bestHits = 0, sampled = 0;
            if (looks.Count > 0)
            {
                var hits = new int[SectorReader.RoadWordCount, 2];
                foreach (var w in words.Values.Take(20000))
                {
                    sampled++;
                    for (int k = 0; k < SectorReader.RoadWordCount; k++)
                    {
                        if (looks.ContainsKey(SectorReader.TokenToString(w[k], true))) hits[k, 0]++;
                        if (looks.ContainsKey(SectorReader.TokenToString(w[k], false))) hits[k, 1]++;
                    }
                }
                for (int k = 0; k < SectorReader.RoadWordCount; k++)
                    for (int o = 0; o < 2; o++)
                        if (hits[k, o] > bestHits) { bestHits = hits[k, o]; bestPos = k; bestLow = o == 0; }
            }
            bool looksOk = sampled > 0 && bestHits > sampled / 2;

            // Default look when we can't tell: one lane each way.
            net.Looks.Add(new RoadLook { Name = "(default)", LanesLeft = 1, LanesRight = 1, FromGameFiles = false });
            var lookIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            int missing = 0, unknownLook = 0;
            foreach (var r in roads)
            {
                if (!FullMapBuilder.TryEnds(r, forwardOf, backwardOf, nodes, out var a, out var b)) { missing++; continue; }
                int look = 0;
                if (looksOk && words.TryGetValue(r, out var w))
                {
                    var name = SectorReader.TokenToString(w[bestPos], bestLow);
                    if (looks.TryGetValue(name, out var rl) && rl.LanesLeft + rl.LanesRight > 0)
                    {
                        if (!lookIndex.TryGetValue(name, out look))
                        {
                            look = net.Looks.Count;
                            net.Looks.Add(rl);
                            lookIndex[name] = look;
                        }
                    }
                    else unknownLook++;
                }
                else unknownLook++;

                net.Roads.Add(new NetRoad
                {
                    Uid = r, StartNode = a.Uid, EndNode = b.Uid, Look = look,
                    Points = FullMapBuilder.Curve(a, b, order),
                });
            }

            net.BuildNotes =
                $"roads {net.Roads.Count} ({missing} without both ends), junctions {net.Prefabs.Count}, " +
                $"road looks in game files {looks.Count}, look position {(looksOk ? $"{bestPos}/{(bestLow ? "low" : "high")} ({bestHits}/{sampled} matched)" : $"not found (best {bestHits}/{sampled})")}, " +
                $"roads using default lanes {unknownLook}, direction order {order}";
            log?.Invoke("Road network: " + net.BuildNotes);
            return net;
        }
    }
}
