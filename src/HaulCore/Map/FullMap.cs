using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace HaulCore.Map
{
    /// <summary>
    /// The full road map, built once from the game's own files on the game PC and copied to the
    /// deck PC. Roads are stored as lines (x, z in metres), not pictures, so they stay sharp at
    /// any zoom and can be coloured one by one.
    /// </summary>
    public sealed class FullMap
    {
        public string Game { get; set; } = "";
        public string Id { get; set; } = "";              // changes when the game's files change
        public List<float[]> Roads { get; } = new List<float[]>();       // x0, z0, x1, z1, …
        public List<float[]> Junctions { get; } = new List<float[]>();
        public List<MapCity> Cities { get; } = new List<MapCity>();

        private const int Magic = 0x504D4648;   // "HFMP"
        private const int FileVersion = 1;

        public static string FolderPath
        {
            get
            {
                var dir = Path.Combine(CoreConfig.DataDir, "maps");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string FileFor(string game) => Path.Combine(FolderPath, "full-" + game + ".bin");

        public void Save(string path)
        {
            var tmp = path + ".tmp";
            using (var fs = File.Create(tmp))
            using (var gz = new GZipStream(fs, CompressionLevel.Optimal))
            using (var w = new BinaryWriter(gz, Encoding.UTF8))
            {
                w.Write(Magic);
                w.Write(FileVersion);
                w.Write(Game);
                w.Write(Id);
                WriteLines(w, Roads);
                WriteLines(w, Junctions);
                w.Write(Cities.Count);
                foreach (var c in Cities) { w.Write(c.Name); w.Write((float)c.X); w.Write((float)c.Z); }
            }
            File.Move(tmp, path, overwrite: true);
        }

        public static FullMap Load(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using var fs = File.OpenRead(path);
                using var gz = new GZipStream(fs, CompressionMode.Decompress);
                using var r = new BinaryReader(gz, Encoding.UTF8);
                if (r.ReadInt32() != Magic || r.ReadInt32() != FileVersion) return null;
                var map = new FullMap { Game = r.ReadString(), Id = r.ReadString() };
                ReadLines(r, map.Roads);
                ReadLines(r, map.Junctions);
                var cities = r.ReadInt32();
                for (int i = 0; i < cities; i++)
                    map.Cities.Add(new MapCity { Name = r.ReadString(), X = r.ReadSingle(), Z = r.ReadSingle() });
                return map;
            }
            catch (Exception ex)
            {
                CoreConfig.Log("Full map load failed: " + ex.Message);
                return null;
            }
        }

        /// <summary>Just the id, without loading the whole map.</summary>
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

        private static void WriteLines(BinaryWriter w, List<float[]> lines)
        {
            w.Write(lines.Count);
            foreach (var l in lines)
            {
                w.Write(l.Length);
                foreach (var v in l) w.Write(v);
            }
        }

        private static void ReadLines(BinaryReader r, List<float[]> lines)
        {
            var count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                var n = r.ReadInt32();
                var l = new float[n];
                for (int j = 0; j < n; j++) l[j] = r.ReadSingle();
                lines.Add(l);
            }
        }
    }
}
