using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace HaulDeck
{
    public enum DeviceRole { None, Host, Client }

    /// <summary>Everything HaulDeck remembers, saved to %APPDATA%\HaulDeck\settings.json.</summary>
    public class Settings
    {
        public DeviceRole Role { get; set; } = DeviceRole.None;
        public bool SetupDone { get; set; }

        // Host
        public string Game { get; set; } = "";              // "ats" or "ets2"
        public string GameFolder { get; set; } = "";
        public string HostId { get; set; } = Guid.NewGuid().ToString("N");
        public List<PairedClient> PairedClients { get; set; } = new List<PairedClient>();

        // Client
        public string DeckBrand { get; set; } = "";
        public string DeckModel { get; set; } = "";
        public string ClientId { get; set; } = Guid.NewGuid().ToString("N");
        public string PairedHostId { get; set; } = "";
        public string PairedHostName { get; set; } = "";
        public string PairedHostAddress { get; set; } = "";
        public string PairToken { get; set; } = "";
        public string Layout { get; set; } = "";             // preset id or "custom"
        public List<string> CustomActions { get; set; } = new List<string>();

        // Home page panels (deck PC)
        public bool ShowMusicPanel { get; set; } = true;
        public bool ShowMapPanel { get; set; } = true;

        // Phone as a deck
        public bool PhoneEnabled { get; set; } = true;
        public List<string> PhoneTokens { get; set; } = new List<string>();
        public string DeckPluginVersion { get; set; } = "";   // HaulDeck version the deck plugin was built from
        public List<Preset> Presets { get; set; } = new List<Preset>();

        // Live map (deck PC): which screen it opens on.
        public string MapMonitor { get; set; } = "";
        public bool MapAutoOpen { get; set; }
        public bool MapMetric { get; set; }

        // Deck PC extras
        public string VolumeApp { get; set; } = "";          // process name, e.g. a browser
        public bool ShowPcDials { get; set; } = true;        // app/system volume dials on the layout page

        // General
        public string NetworkAdapterId { get; set; } = "";   // "" = Automatic
        public bool StartWithWindows { get; set; }
        public bool CheckForUpdates { get; set; } = true;

        // ---------------------------------------------------------------

        private static readonly JsonSerializerOptions Json = new JsonSerializerOptions { WriteIndented = true };
        private static string FilePath => Path.Combine(AppInfo.DataDir, "settings.json");

        public static Settings Current { get; private set; } = Load();

        private static Settings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Json) ?? new Settings();
            }
            catch (Exception ex)
            {
                Log.Write("Settings load failed: " + ex.Message);
            }
            return new Settings();
        }

        public void Save()
        {
            try
            {
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
                File.Move(tmp, FilePath, overwrite: true);
            }
            catch (Exception ex)
            {
                Log.Write("Settings save failed: " + ex.Message);
            }
        }

        public void ResetSetup()
        {
            Role = DeviceRole.None;
            SetupDone = false;
            Save();
        }
    }

    public class PairedClient
    {
        public string ClientId { get; set; } = "";
        public string Name { get; set; } = "";
        public string Token { get; set; } = "";
    }
}
