using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace HaulDeck.Services
{
    public sealed class DeckBrand
    {
        public DeckBrand(string id, string name, string software, bool supported, params string[] models)
        {
            Id = id; Name = name; Software = software; Supported = supported; Models = models;
        }
        public string Id { get; }
        public string Name { get; }
        public string Software { get; }
        public bool Supported { get; }
        public string[] Models { get; }
    }

    public sealed class DetectedSoftware
    {
        public string BrandId { get; set; }
        public string Name { get; set; }
        public bool Running { get; set; }
    }

    /// <summary>Knows which decks HaulDeck supports and looks for their software on this PC.</summary>
    public static class DeckDetector
    {
        public static readonly DeckBrand[] Brands =
        {
            new DeckBrand("razer", "Razer", "Loupedeck software", true, "Stream Controller", "Stream Controller X"),
            new DeckBrand("loupedeck", "Loupedeck", "Loupedeck software", true, "Live", "Live S", "CT"),
            new DeckBrand("logitech", "Logitech", "Logi Options+", true, "MX Creative Console"),
            new DeckBrand("elgato", "Elgato", "Stream Deck software", false, "Stream Deck", "Stream Deck MK.2", "Stream Deck XL", "Stream Deck +", "Stream Deck Mini"),
        };

        public static DeckBrand Get(string id) => Brands.FirstOrDefault(b => b.Id == id);

        public static List<DetectedSoftware> Detect()
        {
            var result = new List<DetectedSoftware>();
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

            bool loupedeck =
                Directory.Exists(Path.Combine(local, "Loupedeck")) ||
                Directory.Exists(Path.Combine(pf, "Loupedeck")) ||
                Directory.Exists(Path.Combine(pf86, "Loupedeck")) ||
                Running("LoupedeckConfig") || Running("Loupedeck2");
            if (loupedeck)
                result.Add(new DetectedSoftware { BrandId = "loupedeck", Name = "Loupedeck software", Running = Running("LoupedeckConfig") || Running("Loupedeck2") });

            bool logi =
                Directory.Exists(Path.Combine(local, "Logi", "LogiPluginService")) ||
                Directory.Exists(Path.Combine(pf, "LogiOptionsPlus")) ||
                Running("LogiPluginService") || Running("logioptionsplus_agent");
            if (logi)
                result.Add(new DetectedSoftware { BrandId = "logitech", Name = "Logi Options+ / Logi Plugin Service", Running = Running("LogiPluginService") });

            bool elgato =
                Directory.Exists(Path.Combine(roaming, "Elgato", "StreamDeck")) ||
                Directory.Exists(Path.Combine(pf, "Elgato", "StreamDeck")) ||
                Running("StreamDeck");
            if (elgato)
                result.Add(new DetectedSoftware { BrandId = "elgato", Name = "Elgato Stream Deck", Running = Running("StreamDeck") });

            return result;
        }

        private static bool Running(string processName)
        {
            try { return Process.GetProcessesByName(processName).Length > 0; }
            catch { return false; }
        }
    }
}
