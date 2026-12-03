using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace HaulCore.Map
{
    /// <summary>A map node: a point (with rotation) that roads and junctions hang off.</summary>
    public struct MapNode
    {
        public ulong Uid;
        public double X, Y, Z;
        public float Q0, Q1, Q2, Q3;       // rotation quaternion, in file order
        public ulong Backward, Forward;    // items behind / in front of the node
    }

    /// <summary>What one sector file (.base) gave us.</summary>
    public sealed class SectorData
    {
        public List<MapNode> Nodes = new List<MapNode>();
        public List<ulong> Roads = new List<ulong>();
        public List<ulong> Prefabs = new List<ulong>();
        public List<(ulong Token, ulong Node, uint Flags)> Cities = new List<(ulong, ulong, uint)>();
        /// <summary>First few 8-byte values after each road's header. One of them is the road's
        /// look (lanes etc.); which one is worked out later by matching against the game's road looks.</summary>
        public Dictionary<ulong, ulong[]> RoadWords = new Dictionary<ulong, ulong[]>();
        public uint Version;
        public string Problem;   // null = fine
    }

    /// <summary>
    /// Reads the parts of an ETS2/ATS map sector (.base file) the live map needs.
    ///
    /// The file is: header, items, nodes, and a short list at the end. Every item type has its
    /// own layout (and SCS changes them between game versions), so instead of decoding every
    /// item we:
    ///  1. find the node list by working backwards from the end of the file,
    ///  2. collect the item IDs the nodes point at,
    ///  3. find those items in the item area by their type number + ID, and only read the
    ///     few fixed fields at the start that every item shares (type, ID, bounding box, flags).
    /// That keeps working even when SCS adds fields to items.
    /// </summary>
    public static class SectorReader
    {
        public const uint TypeRoad = 3, TypePrefab = 4, TypeCity = 12;
        public const int RoadWordCount = 6;
        private const int NodeSize = 56;          // u64 uid, 3×s32 pos, 4×float rot, 2×u64 items, u32 flags
        private const int ItemHeaderSize = 57;    // u32 type, u64 uid, 10×float bbox, u32 flags, u8 view distance
        private const int ItemFlagsOffset = 52;

        public static SectorData Read(byte[] d)
        {
            var result = new SectorData();
            if (d.Length < 24) { result.Problem = "file too small"; return result; }
            result.Version = U32(d, 0);

            if (!FindNodes(d, out var nodesStart, out var nodeCount, out var itemsEnd))
            {
                result.Problem = "node list not found";
                return result;
            }

            // 1. nodes
            var referenced = new HashSet<ulong>();
            for (int n = 0; n < nodeCount; n++)
            {
                int o = nodesStart + n * NodeSize;
                var node = new MapNode
                {
                    Uid = U64(d, o),
                    X = I32(d, o + 8) / 256.0,
                    Y = I32(d, o + 12) / 256.0,
                    Z = I32(d, o + 16) / 256.0,
                    Q0 = F32(d, o + 20), Q1 = F32(d, o + 24), Q2 = F32(d, o + 28), Q3 = F32(d, o + 32),
                    Backward = U64(d, o + 36),
                    Forward = U64(d, o + 44),
                };
                result.Nodes.Add(node);
                if (node.Backward != 0) referenced.Add(node.Backward);
                if (node.Forward != 0) referenced.Add(node.Forward);
            }

            // 2. items that nodes point at: roads, junctions (prefabs) and cities
            const int itemsStart = 20;   // 16-byte header + u32 item count
            var found = new HashSet<ulong>();
            for (int i = itemsStart; i + ItemHeaderSize <= itemsEnd; i++)
            {
                var type = U32(d, i);
                if (type != TypeRoad && type != TypePrefab && type != TypeCity) continue;
                var uid = U64(d, i + 4);
                // Accept it if a node here points at it, or if its bounding box looks real.
                // (A road's end points can be stored in the neighbouring sector's file.)
                if (!referenced.Contains(uid) && !BoxLooksReal(d, i + 12)) continue;
                if (!found.Add(uid)) continue;

                var flags = U32(d, i + ItemFlagsOffset);
                switch (type)
                {
                    case TypeRoad:
                        if ((flags & (1u << 25)) != 0) break;    // "hide in UI map"
                        result.Roads.Add(uid);
                        if (i + ItemHeaderSize + 8 * RoadWordCount <= itemsEnd)
                        {
                            var words = new ulong[RoadWordCount];
                            for (int k = 0; k < RoadWordCount; k++) words[k] = U64(d, i + ItemHeaderSize + 8 * k);
                            result.RoadWords[uid] = words;
                        }
                        break;
                    case TypePrefab:
                        if ((flags & (1u << 17)) != 0) break;    // "hide in UI map"
                        result.Prefabs.Add(uid);
                        break;
                    case TypeCity:
                        if (i + ItemHeaderSize + 24 > itemsEnd) break;
                        var token = U64(d, i + ItemHeaderSize);
                        var node = U64(d, i + ItemHeaderSize + 16);
                        result.Cities.Add((token, node, flags));
                        break;
                }
                i += ItemHeaderSize - 1;   // skip past this item's header
            }

            // Keep nodes that point at something; which ones matter is decided once all sectors are read.
            result.Nodes.RemoveAll(n => n.Forward == 0 && n.Backward == 0);
            result.Nodes.TrimExcess();
            return result;
        }

        /// <summary>
        /// The end of the file is: u32 node_count, nodes, u32 count, u64 × count.
        /// Try the possible counts and keep the biggest node list that looks real
        /// (rotation quaternions of length 1, sensible positions).
        /// </summary>
        private static bool FindNodes(byte[] d, out int nodesStart, out int nodeCount, out int itemsEnd)
        {
            nodesStart = nodeCount = itemsEnd = 0;
            var best = -1;
            for (int v = 0; v < 4096; v++)
            {
                int tail = d.Length - 4 - 8 * v;
                if (tail < 24) break;
                if (U32(d, tail) != (uint)v) continue;

                int maxN = (tail - 24) / NodeSize;
                for (int n = 0; n <= maxN; n++)
                {
                    int countPos = tail - NodeSize * n - 4;
                    if (U32(d, countPos) != (uint)n) continue;
                    if (n <= best) continue;
                    if (n > 0 && !LooksLikeNodes(d, countPos + 4, n)) continue;
                    best = n;
                    nodesStart = countPos + 4;
                    nodeCount = n;
                    itemsEnd = countPos;
                }
                if (best > 0) return true;   // a real node list; an empty one could be a coincidence
            }
            return best >= 0;
        }

        /// <summary>k-DOP bounding box: 5 minimums then 5 maximums, each minimum ≤ its maximum.</summary>
        private static bool BoxLooksReal(byte[] d, int o)
        {
            bool any = false;
            for (int k = 0; k < 5; k++)
            {
                float lo = F32(d, o + k * 4), hi = F32(d, o + 20 + k * 4);
                if (float.IsNaN(lo) || float.IsNaN(hi) || float.IsInfinity(lo) || float.IsInfinity(hi)) return false;
                if (Math.Abs(lo) > 1e7 || Math.Abs(hi) > 1e7 || lo > hi) return false;
                if (lo != hi) any = true;
            }
            return any;
        }

        private static bool LooksLikeNodes(byte[] d, int start, int n)
        {
            for (int k = 0; k < n; k++)
            {
                int o = start + k * NodeSize;
                double q0 = F32(d, o + 20), q1 = F32(d, o + 24), q2 = F32(d, o + 28), q3 = F32(d, o + 32);
                var len = q0 * q0 + q1 * q1 + q2 * q2 + q3 * q3;
                if (double.IsNaN(len) || len < 0.97 || len > 1.03) return false;
                var x = I32(d, o + 8) / 256.0;
                var z = I32(d, o + 16) / 256.0;
                if (Math.Abs(x) > 4_000_000 || Math.Abs(z) > 4_000_000) return false;
            }
            return true;
        }

        // ---------- tokens: up to 12 characters packed into 8 bytes (base 38) ----------
        private const string TokenChars = "\00123456789abcdefghijklmnopqrstuvwxyz_";

        public static string TokenToString(ulong token, bool firstCharLowest = true)
        {
            var chars = new List<char>();
            while (token != 0)
            {
                var c = TokenChars[(int)(token % 38)];
                if (c != '\0') chars.Add(c);
                token /= 38;
            }
            if (!firstCharLowest) chars.Reverse();
            return new string(chars.ToArray());
        }

        // ---------- little-endian readers ----------
        private static uint U32(byte[] d, int o) => BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(o, 4));
        private static int I32(byte[] d, int o) => BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(o, 4));
        private static ulong U64(byte[] d, int o) => BinaryPrimitives.ReadUInt64LittleEndian(d.AsSpan(o, 8));
        private static float F32(byte[] d, int o) => BinaryPrimitives.ReadSingleLittleEndian(d.AsSpan(o, 4));
    }
}
