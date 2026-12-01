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

        /// <summary>Action ids of the layout picked in the HaulDeck app, in order.</summary>
        public static String[] Layout { get; private set; } = new String[0];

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

        private static void Send(String type, String action)
        {
            var line = "{\"type\":\"" + type + "\",\"action\":" + JsonSerializer.Serialize(action) + "}";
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
                            try { LayoutChanged?.Invoke(); } catch { }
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
