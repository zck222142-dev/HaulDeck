using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace HaulDeck.Net
{
    /// <summary>
    /// Runs on the game PC.
    ///  * Game link: connects to the game plugin on 127.0.0.1:47801.
    ///  * LAN server: the deck PC connects on TCP 47800. New devices must enter the
    ///    4-digit pairing code shown here; after that they reconnect with a saved token.
    ///  * Discovery: answers "who's there?" broadcasts on UDP 47802.
    /// Everything the game sends is relayed to the paired client; presses go the other way.
    /// </summary>
    public sealed class HostService : IDisposable
    {
        public event Action StatusChanged;

        public bool GameConnected { get; private set; }
        public string GameId { get; private set; } = "";
        public string GamePluginVersion { get; private set; } = "";   // version of the plugin the game has loaded
        public string ClientName { get; private set; }          // null = no deck connected
        public string PairingCode { get; private set; }         // non-null while a new device is pairing
        public string PairingDeviceName { get; private set; }
        public TruckState LastState { get; private set; }
        public string ListenError { get; private set; }

        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private LineConnection _game;
        private LineConnection _client;
        private TcpListener _listener;
        private UdpClient _discovery;
        private string _lastHello;
        private string _lastStateLine;

        public void Start()
        {
            _ = Task.Run(GameLoop);
            _ = Task.Run(ListenLoop);
            _ = Task.Run(DiscoveryLoop);
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener?.Stop(); } catch { }
            try { _discovery?.Close(); } catch { }
            _game?.Dispose();
            _client?.Dispose();
        }

        private void Raise() { try { StatusChanged?.Invoke(); } catch { } }

        // ================= game plugin =================

        private async Task GameLoop()
        {
            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    var tcp = new TcpClient();
                    using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
                        await tcp.ConnectAsync(IPAddress.Loopback, AppInfo.GamePluginPort, timeout.Token).ConfigureAwait(false);

                    _game = new LineConnection(tcp);
                    GameConnected = true;
                    Raise();
                    Log.Write("Connected to game plugin");

                    while (!_cts.IsCancellationRequested)
                    {
                        var line = await _game.ReadLineAsync(TimeSpan.FromSeconds(5), _cts.Token).ConfigureAwait(false);
                        if (line == null) break;
                        OnGameLine(line);
                    }
                }
                catch { /* game not running yet */ }

                if (GameConnected)
                {
                    GameConnected = false;
                    LastState = null;
                    _lastStateLine = null;
                    Services.KeepAwake.Driving = false;
                    _client?.Send(new { type = "game", connected = false });
                    Raise();
                    Log.Write("Game plugin disconnected");
                }
                _game?.Dispose();
                try { await Task.Delay(2000, _cts.Token).ConfigureAwait(false); } catch { return; }
            }
        }

        private void OnGameLine(string line)
        {
            var type = LineConnection.TypeOf(line, out var doc);
            using (doc)
            {
                if (type == "hello")
                {
                    _lastHello = line;
                    GameId = LineConnection.Str(doc, "game") ?? "";
                    GamePluginVersion = LineConnection.Str(doc, "version") ?? "";
                    Raise();
                }
                else if (type == "state")
                {
                    _lastStateLine = line;
                    var s = TruckState.Parse(line);
                    if (s != null) LastState = s;
                    Services.KeepAwake.Driving = LastState?.SdkActive == true;
                    Raise();
                }
            }
            _client?.Send(line);   // relay to the deck PC as-is
        }

        // ================= LAN server =================

        private async Task ListenLoop()
        {
            try
            {
                // Automatic = listen on every connection; otherwise only on the chosen Wi-Fi/wired one.
                var selected = NetworkAdapters.Selected();
                _listener = new TcpListener(selected?.Address ?? IPAddress.Any, AppInfo.LanPort);
                _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _listener.Start();
            }
            catch (Exception ex)
            {
                ListenError = $"Port {AppInfo.LanPort} is busy ({ex.Message}). Is another copy of HaulDeck running?";
                Log.Write(ListenError);
                Raise();
                return;
            }

            while (!_cts.IsCancellationRequested)
            {
                TcpClient tcp;
                try { tcp = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false); }
                catch { if (_cts.IsCancellationRequested) return; continue; }
                _ = Task.Run(() => HandleClient(new LineConnection(tcp)));
            }
        }

        private async Task HandleClient(LineConnection conn)
        {
            var settings = Settings.Current;
            var first = await conn.ReadLineAsync(TimeSpan.FromSeconds(10), _cts.Token).ConfigureAwait(false);
            if (first == null) return;

            // Network scan from a deck PC ("are you a HaulDeck host?"): answer and hang up.
            if (LineConnection.TypeOf(first, out var probeDoc) == "probe")
            {
                probeDoc?.Dispose();
                conn.Send(new
                {
                    type = "hauldeck_host",
                    hostId = settings.HostId,
                    name = Environment.MachineName,
                    port = AppInfo.LanPort,
                    game = settings.Game,
                    version = AppInfo.Version.ToString(3),
                });
                await Task.Delay(200).ConfigureAwait(false);
                conn.Dispose();
                return;
            }
            probeDoc?.Dispose();

            string clientId, clientName, token;
            using (var helloDoc = LineConnection.TypeOf(first, out var d) == "hello" ? d : null)
            {
                if (helloDoc == null) { d?.Dispose(); conn.Dispose(); return; }
                clientId = LineConnection.Str(helloDoc, "clientId") ?? "";
                clientName = LineConnection.Str(helloDoc, "clientName") ?? conn.RemoteAddress;
                token = LineConnection.Str(helloDoc, "token") ?? "";
            }

            var known = settings.PairedClients.FirstOrDefault(p => p.ClientId == clientId && !string.IsNullOrEmpty(p.Token));
            bool trusted = known != null && FixedTimeEquals(known.Token, token);

            if (!trusted)
            {
                trusted = await PairAsync(conn, clientId, clientName).ConfigureAwait(false);
                if (!trusted) { conn.Dispose(); return; }
            }

            // Newest connection wins.
            _client?.Dispose();
            _client = conn;
            ClientName = clientName;
            Raise();
            Log.Write($"Deck PC connected: {clientName} ({conn.RemoteAddress})");

            conn.Send(new { type = "welcome", hostId = settings.HostId, hostName = Environment.MachineName, game = GameId, gameConnected = GameConnected });
            if (_lastHello != null) conn.Send(_lastHello);
            if (_lastStateLine != null) conn.Send(_lastStateLine);
            SendFullMapInfo(conn);

            while (!_cts.IsCancellationRequested && !conn.IsClosed)
            {
                var line = await conn.ReadLineAsync(TimeSpan.FromSeconds(9), _cts.Token).ConfigureAwait(false);
                if (line == null) break;
                var type = LineConnection.TypeOf(line, out var doc);
                using (doc)
                {
                    // press = tap, down/up = press-and-hold. Same format the plugin expects.
                    if (type == "press" || type == "down" || type == "up") _game?.Send(line);
                    // Answer pings so the deck PC hears from us even when the game is quiet or closed.
                    else if (type == "ping") conn.Send("{\"type\":\"pong\"}");
                    // The deck PC wants the full road map (it doesn't have this version yet).
                    else if (type == "fullmap_get") _ = Task.Run(() => SendFullMapFileAsync(conn));
                }
            }

            // Never leave a control stuck down (engine starter, suspension…) if the deck PC vanishes.
            _game?.Send("{\"type\":\"release_all\"}");

            if (_client == conn)
            {
                _client = null;
                ClientName = null;
                Raise();
                Log.Write("Deck PC disconnected");
            }
        }

        /// <summary>A button press from a phone on the game PC: straight to the game (or to this PC for music keys).</summary>
        public bool GameInput(string type, string action)
        {
            if (action.StartsWith("pc_"))
                return type == "up" || Services.PcExtras.HandleKey(action);
            var game = _game;
            if (game == null || game.IsClosed) return false;
            if (type == "press" || type == "down" || type == "up")
                return game.Send(new { type, action });
            return false;
        }

        // ================= full road map (built from the game files) =================

        /// <summary>Tell the deck PC which full map we have, after a build or when it connects.</summary>
        public void AnnounceFullMap()
        {
            var c = _client;
            if (c != null) SendFullMapInfo(c);
        }

        private static void SendFullMapInfo(LineConnection conn)
        {
            var game = HaulDeck.Map.FullMapBuilder.TelemetryGame(Settings.Current.Game);
            var path = HaulDeck.Map.FullMap.FileFor(game);
            var id = HaulDeck.Map.FullMap.ReadId(path);
            if (id == null) return;
            conn.Send(new { type = "fullmap", game, id, size = new System.IO.FileInfo(path).Length });
        }

        private int _sendingMap;

        private async Task SendFullMapFileAsync(LineConnection conn)
        {
            if (Interlocked.Exchange(ref _sendingMap, 1) == 1) return;   // already sending
            try
            {
                var game = HaulDeck.Map.FullMapBuilder.TelemetryGame(Settings.Current.Game);
                var path = HaulDeck.Map.FullMap.FileFor(game);
                var id = HaulDeck.Map.FullMap.ReadId(path);
                if (id == null) return;
                var bytes = await System.IO.File.ReadAllBytesAsync(path).ConfigureAwait(false);
                const int chunk = 48 * 1024;
                var count = (bytes.Length + chunk - 1) / chunk;
                Log.Write($"Sending full map ({bytes.Length / 1024} KB) to the deck PC");
                for (int i = 0; i < count && !conn.IsClosed; i++)
                {
                    var data = Convert.ToBase64String(bytes, i * chunk, Math.Min(chunk, bytes.Length - i * chunk));
                    conn.Send(new { type = "fullmap_chunk", game, id, index = i, count, data });
                    if (i % 4 == 3) await Task.Delay(15).ConfigureAwait(false);   // let truck updates through too
                }
            }
            catch (Exception ex)
            {
                Log.Write("Full map send failed: " + ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _sendingMap, 0);
            }
        }

        private async Task<bool> PairAsync(LineConnection conn, string clientId, string clientName)
        {
            var code = RandomNumberGenerator.GetInt32(0, 10000).ToString("D4");
            PairingCode = code;
            PairingDeviceName = clientName;
            Raise();
            conn.Send(new { type = "pair_required", hostName = Environment.MachineName });

            try
            {
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    var line = await conn.ReadLineAsync(TimeSpan.FromMinutes(3), _cts.Token).ConfigureAwait(false);
                    if (line == null) return false;
                    var type = LineConnection.TypeOf(line, out var doc);
                    string sent;
                    using (doc) sent = type == "pair" ? LineConnection.Str(doc, "code") : null;
                    if (sent == null) continue;

                    if (FixedTimeEquals(sent.Trim(), code))
                    {
                        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
                        var s = Settings.Current;
                        s.PairedClients.RemoveAll(p => p.ClientId == clientId);
                        s.PairedClients.Add(new PairedClient { ClientId = clientId, Name = clientName, Token = token });
                        s.SetupDone = true;
                        s.Save();
                        conn.Send(new { type = "paired", token, hostId = s.HostId, hostName = Environment.MachineName });
                        Log.Write($"Paired with {clientName}");
                        return true;
                    }
                    conn.Send(new { type = "pair_failed", attemptsLeft = 4 - attempt });
                }
                return false;
            }
            finally
            {
                PairingCode = null;
                PairingDeviceName = null;
                Raise();
            }
        }

        private static bool FixedTimeEquals(string a, string b) =>
            CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a ?? ""), Encoding.UTF8.GetBytes(b ?? ""));

        public void ForgetClients()
        {
            var s = Settings.Current;
            s.PairedClients.Clear();
            s.Save();
            _client?.Dispose();
        }

        // ================= discovery =================

        private async Task DiscoveryLoop()
        {
            try
            {
                _discovery = new UdpClient { EnableBroadcast = true, ExclusiveAddressUse = false };
                _discovery.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _discovery.Client.Bind(new IPEndPoint(IPAddress.Any, AppInfo.DiscoveryPort));
            }
            catch (Exception ex)
            {
                Log.Write("Discovery unavailable: " + ex.Message);
                return;
            }

            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    var msg = await _discovery.ReceiveAsync(_cts.Token).ConfigureAwait(false);
                    var text = Encoding.UTF8.GetString(msg.Buffer);
                    if (text != Discovery.Probe) continue;

                    var reply = JsonSerializer.Serialize(new
                    {
                        type = "hauldeck_host",
                        hostId = Settings.Current.HostId,
                        name = Environment.MachineName,
                        port = AppInfo.LanPort,
                        game = Settings.Current.Game,
                        version = AppInfo.Version.ToString(3),
                    });
                    var bytes = Encoding.UTF8.GetBytes(reply);
                    await _discovery.SendAsync(bytes, bytes.Length, msg.RemoteEndPoint).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { return; }
                catch (ObjectDisposedException) { return; }
                catch (Exception ex) { Log.Write("Discovery error: " + ex.Message); }
            }
        }
    }
}
