using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace HaulCore.Map
{
    /// <summary>How a kind of road is laid out (from the game's road_look definitions).</summary>
    public sealed class RoadLook
    {
        public string Name { get; set; } = "";
        public int LanesLeft { get; set; }      // lanes going end -> start (left of the centre line)
        public int LanesRight { get; set; }     // lanes going start -> end (right of the centre line)
        public float LaneWidth { get; set; } = RoadNet.DefaultLaneWidth;
        public float CenterGap { get; set; }    // space between the two directions (median), metres
        public bool FromGameFiles { get; set; } // false = our default guess
    }

    public struct NetNode
    {
        public ulong Uid;
        public double X, Z;
        public float DirX, DirZ;     // node's forward direction on the ground (unit length)
        public ulong Forward, Backward;
    }

    public sealed class NetRoad
    {
        public ulong Uid;
        public ulong StartNode, EndNode;
        public int Look;              // index into RoadNet.Looks
        public float[] Points;        // centre line, x0, z0, x1, z1, ... from start to end
    }

    /// <summary>
    /// The road network at lane level, for driving (2nd|Seat). Built together with the full map
    /// from the player's own game files. Roads keep their links to nodes so a path can be
    /// followed from one road to the next; junctions ("prefabs") are only known by their nodes.
    /// </summary>
    public sealed class RoadNet
    {
        public const float DefaultLaneWidth = 4.5f;   // SCS roads are a bit wider than real ones

        public string Game { get; set; } = "";
        public string Id { get; set; } = "";
        public List<RoadLook> Looks { get; } = new List<RoadLook>();
        public List<NetRoad> Roads { get; } = new List<NetRoad>();
        public Dictionary<ulong, NetNode> Nodes { get; } = new Dictionary<ulong, NetNode>();
        public HashSet<ulong> Prefabs { get; } = new HashSet<ulong>();

        /// <summary>Notes from the build about how well the game files were understood.</summary>
        public string BuildNotes { get; set; } = "";

        private const int Magic = 0x4E52484E;   // "NHRN"
        private const int FileVersion = 1;

        public static string FileFor(string game)
        {
            var dir = Path.Combine(CoreConfig.DataDir, "maps");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "roadnet-" + game + ".bin");
        }

        public void Save(string path)
        {
            var tmp = path + ".tmp";
            using (var fs = File.Create(tmp))
            using (var gz = new GZipStream(fs, CompressionLevel.Optimal))
            using (var w = new BinaryWriter(gz, Encoding.UTF8))
            {
                w.Write(Magic); w.Write(FileVersion);
                w.Write(Game); w.Write(Id); w.Write(BuildNotes ?? "");

                w.Write(Looks.Count);
                foreach (var l in Looks)
                {
                    w.Write(l.Name); w.Write(l.LanesLeft); w.Write(l.LanesRight);
                    w.Write(l.LaneWidth); w.Write(l.CenterGap); w.Write(l.FromGameFiles);
                }

                w.Write(Nodes.Count);
                foreach (var n in Nodes.Values)
                {
                    w.Write(n.Uid); w.Write(n.X); w.Write(n.Z); w.Write(n.DirX); w.Write(n.DirZ);
                    w.Write(n.Forward); w.Write(n.Backward);
                }

                w.Write(Roads.Count);
                foreach (var r in Roads)
                {
                    w.Write(r.Uid); w.Write(r.StartNode); w.Write(r.EndNode); w.Write(r.Look);
                    w.Write(r.Points.Length);
                    foreach (var v in r.Points) w.Write(v);
                }

                w.Write(Prefabs.Count);
                foreach (var p in Prefabs) w.Write(p);
            }
            File.Move(tmp, path, overwrite: true);
        }

        public static RoadNet Load(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using var fs = File.OpenRead(path);
                using var gz = new GZipStream(fs, CompressionMode.Decompress);
                using var r = new BinaryReader(gz, Encoding.UTF8);
                if (r.ReadInt32() != Magic || r.ReadInt32() != FileVersion) return null;
                var net = new RoadNet { Game = r.ReadString(), Id = r.ReadString(), BuildNotes = r.ReadString() };

                int looks = r.ReadInt32();
                for (int i = 0; i < looks; i++)
                    net.Looks.Add(new RoadLook
                    {
                        Name = r.ReadString(), LanesLeft = r.ReadInt32(), LanesRight = r.ReadInt32(),
                        LaneWidth = r.ReadSingle(), CenterGap = r.ReadSingle(), FromGameFiles = r.ReadBoolean(),
                    });

                int nodes = r.ReadInt32();
                for (int i = 0; i < nodes; i++)
                {
                    var n = new NetNode
                    {
                        Uid = r.ReadUInt64(), X = r.ReadDouble(), Z = r.ReadDouble(), DirX = r.ReadSingle(), DirZ = r.ReadSingle(),
                        Forward = r.ReadUInt64(), Backward = r.ReadUInt64(),
                    };
                    net.Nodes[n.Uid] = n;
                }

                int roads = r.ReadInt32();
                for (int i = 0; i < roads; i++)
                {
                    var road = new NetRoad { Uid = r.ReadUInt64(), StartNode = r.ReadUInt64(), EndNode = r.ReadUInt64(), Look = r.ReadInt32() };
                    var n = r.ReadInt32();
                    road.Points = new float[n];
                    for (int j = 0; j < n; j++) road.Points[j] = r.ReadSingle();
                    net.Roads.Add(road);
                }

                int prefabs = r.ReadInt32();
                for (int i = 0; i < prefabs; i++) net.Prefabs.Add(r.ReadUInt64());
                return net;
            }
            catch (Exception ex)
            {
                CoreConfig.Log("Road network load failed: " + ex.Message);
                return null;
            }
        }

        /// <summary>Just the id, without loading everything.</summary>
        public static string ReadId(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using var fs = File.OpenRead(path);
                using var gz = new GZipStream(fs, CompressionMode.Decompress);
                using var r = new BinaryReader(gz, Encoding.UTF8);
                if (r.ReadInt32() != Magic || r.ReadInt32() != FileVersion) return null;
                r.ReadString();
                return r.ReadString();
            }
            catch { return null; }
        }
    }
}
