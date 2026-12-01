namespace Loupedeck.HaulDeckPlugin
{
    using System;
    using System.IO;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using System.Text.Json;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Connection to the HaulDeck app on this PC (127.0.0.1:47803). The app handles the
    /// network side; this just receives truck state and sends key presses.
    /// Starts by itself the first time any HaulDeck action is created and reconnects forever.
    /// </summary>
    public static class HaulDeckLink
    {
        public const Int32 Port = 47803;

        public static event Action StateChanged;
        public static event Action LayoutChanged;

        /// <summary>Action ids of the layout picked in the HaulDeck app, in order ("preset:&lt;id&gt;" for preset keys).</summary>
        public static String[] Layout { get; private set; } = new String[0];

        /// <summary>Dial presets to show on the layout page's dials.</summary>
        public static String[] LayoutDials { get; private set; } = new String[0];

        /// <summary>User presets made in the HaulDeck app.</summary>
        public static HaulDeckPreset[] Presets { get; private set; } = new HaulDeckPreset[0];

        public static event Action PresetsChanged;

        /// <summary>Volume dial info from the HaulDeck app ("pc" message).</summary>
        public static String PcAppName { get; private set; } = "";
        public static Int32 PcAppVolume { get; private set; } = -1;
        public static event Action PcChanged;

        public static HaulDeckPreset FindPreset(String id) => Array.Find(Presets, p => p.Id == id);

        public static HaulDeckPreset PresetInSlot(String kind, Int32 slot) => Array.Find(Presets, p => p.Kind == kind && p.Slot == slot);

        /// <summary>Raw touch report, shown in the app's "Recent presses" list for troubleshooting.</summary>
        public static void Touch(String key, String ev) =>
            SendRaw("{\"type\":\"touch\",\"key\":" + JsonSerializer.Serialize(key) + ",\"ev\":\"" + ev + "\"}");

        public static void RunPreset(String id) => SendRaw("{\"type\":\"preset\",\"id\":" + JsonSerializer.Serialize(id) + "}");
        public static void TurnDial(String id, Int32 diff) => SendRaw("{\"type\":\"dial\",\"id\":" + JsonSerializer.Serialize(id) + ",\"diff\":" + diff + "}");
        public static void PressDial(String id) => SendRaw("{\"type\":\"dial_press\",\"id\":" + JsonSerializer.Serialize(id) + "}");

        public static Boolean AppConnected { get; private set; }     // HaulDeck app is running
        public static Boolean HostConnected { get; private set; }    // app is linked to the game PC
        public static HaulDeckState State { get; private set; } = new HaulDeckState();

        private static readonly Object WriteLock = new Object();
        private static StreamWriter _writer;
        private static readonly JsonSerializerOptions Json = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

        static HaulDeckLink()
        {
            var t = new Thread(() => RunAsync().GetAwaiter().GetResult()) { IsBackground = true, Name = "HaulDeckLink" };
            t.Start();
        }

        /// <summary>Touch this from action constructors so the connection starts early.</summary>
        public static void EnsureStarted() { }

        public static Boolean GameRunning => AppConnected && HostConnected && State.SdkActive;

        public static void Press(String action) => Send("press", action);
        public static void Down(String action) => Send("down", action);
        public static void Up(String action) => Send("up", action);

        private static void Send(String type, String action) =>
            SendRaw("{\"type\":\"" + type + "\",\"action\":" + JsonSerializer.Serialize(action) + "}");

        private static void SendRaw(String line)
        {
            lock (WriteLock)
            {
                try { _writer?.WriteLine(line); }
                catch { /* reconnect loop will notice */ }
            }
        }

        private static async Task RunAsync()
        {
            while (true)
            {
                try
                {
                    using var tcp = new TcpClient { NoDelay = true };
                    using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
                        await tcp.ConnectAsync(IPAddress.Loopback, Port, cts.Token);

                    var stream = tcp.GetStream();
                    lock (WriteLock)
                        _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
                    AppConnected = true;
                    Raise();

                    using var reader = new StreamReader(stream, new UTF8Encoding(false));
                    while (true)
                    {
                        var line = await reader.ReadLineAsync();
                        if (line == null) break;
                        Handle(line);
                    }
                }
                catch
                {
                    // HaulDeck app not running yet: try again shortly.
                }

                lock (WriteLock) _writer = null;
                if (AppConnected || HostConnected)
                {
                    AppConnected = false;
                    HostConnected = false;
                    State = new HaulDeckState();
                    Raise();
                }
                await Task.Delay(2000);
            }
        }

        private static void Handle(String line)
        {
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;
                switch (type)
                {
                    case "layout":
                        if (root.TryGetProperty("actions", out var acts) && acts.ValueKind == JsonValueKind.Array)
                        {
                            var list = new System.Collections.Generic.List<String>();
                            foreach (var a in acts.EnumerateArray())
                                if (a.ValueKind == JsonValueKind.String) list.Add(a.GetString());
                            Layout = list.ToArray();
                            var dials = new System.Collections.Generic.List<String>();
                            if (root.TryGetProperty("dials", out var ds) && ds.ValueKind == JsonValueKind.Array)
                                foreach (var d in ds.EnumerateArray())
                                    if (d.ValueKind == JsonValueKind.String) dials.Add(d.GetString());
                            LayoutDials = dials.ToArray();
                            try { LayoutChanged?.Invoke(); } catch { }
                        }
                        break;
                    case "pc":
                        PcAppName = root.TryGetProperty("appName", out var an) ? an.GetString() ?? "" : "";
                        PcAppVolume = root.TryGetProperty("appVolume", out var av) && av.TryGetInt32(out var avi) ? avi : -1;
                        try { PcChanged?.Invoke(); } catch { }
                        break;
                    case "presets":
                        if (root.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
                        {
                            var list = new System.Collections.Generic.List<HaulDeckPreset>();
                            foreach (var it in items.EnumerateArray())
                            {
                                var p = it.Deserialize<HaulDeckPreset>(Json);
                                if (p != null && !String.IsNullOrEmpty(p.Id)) list.Add(p);
                            }
                            Presets = list.ToArray();
                            try { PresetsChanged?.Invoke(); } catch { }
                        }
                        break;
                    case "link":
                        HostConnected = root.TryGetProperty("connected", out var c) && c.GetBoolean();
                        if (!HostConnected) State = new HaulDeckState();
                        Raise();
                        break;
                    case "game":
                        if (root.TryGetProperty("connected", out var g) && !g.GetBoolean()) { State = new HaulDeckState(); Raise(); }
                        break;
                    case "state":
                        HostConnected = true;
                        State = root.Deserialize<HaulDeckState>(Json) ?? new HaulDeckState();
                        Raise();
                        break;
                }
            }
            catch
            {
                // one bad line shouldn't drop the link
            }
        }

        private static void Raise()
        {
            try { StateChanged?.Invoke(); } catch { }
        }
    }

    /// <summary>A preset as described by the HaulDeck app.</summary>
    public sealed class HaulDeckPreset
    {
        public String Id { get; set; } = "";
        public String Name { get; set; } = "";
        public String Kind { get; set; } = "button";   // "button" or "dial"
        public Int32 Slot { get; set; }
        public Boolean Repeat { get; set; }
        public Boolean Running { get; set; }
    }

    /// <summary>Truck state as sent by the HaulDeck game plugin.</summary>
    public sealed class HaulDeckState
    {
        public Boolean SdkActive { get; set; }
        public Boolean Paused { get; set; }
        public Single Speed { get; set; }      // m/s
        public Single Cruise { get; set; }     // m/s, 0 = off
        public Boolean ParkingBrake { get; set; }
        public Boolean Engine { get; set; }
        public Boolean Electric { get; set; }
        public Boolean Wipers { get; set; }
        public Boolean LightParking { get; set; }
        public Boolean LowBeam { get; set; }
        public Boolean HighBeam { get; set; }
        public Boolean Beacon { get; set; }
        public Boolean BlinkerLeft { get; set; }
        public Boolean BlinkerRight { get; set; }
        public Boolean Hazards { get; set; }
        public Boolean DiffLock { get; set; }
        public Boolean LiftAxle { get; set; }
        public Boolean TrailerLiftAxle { get; set; }
        public Boolean TrailerConnected { get; set; }
        public Single Fuel { get; set; }
        public Single FuelRange { get; set; }

        public Single SpeedMph => Math.Abs(this.Speed) * 2.23694f;
        public Single SpeedKph => Math.Abs(this.Speed) * 3.6f;
    }
}
