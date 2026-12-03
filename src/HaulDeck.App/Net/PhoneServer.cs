using System;
using System.Collections.Generic;
using System.IO;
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
    /// Turns a phone into a deck. HaulDeck serves a small web page on the local network
    /// (port 47805); the phone opens it in its browser (or adds it to the home screen) and
    /// talks back over a WebSocket. Works on the game PC and on the deck PC.
    ///
    /// No outside code: a minimal HTTP + WebSocket server on a plain TCP listener (which,
    /// unlike HttpListener, doesn't need admin rights to listen on the network).
    /// </summary>
    public sealed class PhoneServer : IDisposable
    {
        public const int Port = 47805;

        /// <summary>Called for each button event from a phone: (type: press/down/up, action id).</summary>
        public Func<string, string, bool> OnInput;
        /// <summary>Returns what the phone should show: speed, which controls are on, link state.</summary>
        public Func<object> GetStatus;
        /// <summary>Returns the buttons to show (action ids).</summary>
        public Func<IReadOnlyList<string>> GetLayout;
        /// <summary>Presets the phone can run: (id, name, repeats).</summary>
        public Func<IEnumerable<(string Id, string Name, bool Repeat)>> GetPresets;
        /// <summary>Runs (or stops) a preset.</summary>
        public Action<string> OnPreset;

        public string PairingCode { get; private set; } = NewCode();
        public int Connected => _sockets.Count;
        public event Action StatusChanged;

        private TcpListener _listener;
        private CancellationTokenSource _cts;
        private readonly List<PhoneSocket> _sockets = new List<PhoneSocket>();

        private static string NewCode() => RandomNumberGenerator.GetInt32(0, 10000).ToString("D4");

        public void Start()
        {
            if (_listener != null) return;
            _cts = new CancellationTokenSource();
            try
            {
                _listener = new TcpListener(IPAddress.Any, Port);
                _listener.Start();
            }
            catch (Exception ex)
            {
                Log.Write("Phone server couldn't start: " + ex.Message);
                _listener = null;
                return;
            }
            _ = AcceptLoop(_cts.Token);
            _ = PushLoop(_cts.Token);
            Log.Write("Phone server on port " + Port);
        }

        public bool Running => _listener != null;

        public void NewPairingCode() { PairingCode = NewCode(); StatusChanged?.Invoke(); }

        /// <summary>Addresses a phone on the same network can open.</summary>
        public static List<string> Urls()
        {
            var list = new List<string>();
            foreach (var a in NetworkAdapters.List())
                if (a.Address != null) list.Add($"http://{a.Address}:{Port}");
            return list;
        }

        private async Task AcceptLoop(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient tcp;
                try { tcp = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
                catch { break; }
                _ = Task.Run(() => Handle(tcp, ct));
            }
        }

        // ---------------- HTTP ----------------

        private async Task Handle(TcpClient tcp, CancellationToken ct)
        {
            using (tcp)
            {
                tcp.NoDelay = true;
                var stream = tcp.GetStream();
                var request = await ReadHeaders(stream, ct).ConfigureAwait(false);
                if (request == null) return;
                var (path, headers) = request.Value;

                if (headers.TryGetValue("upgrade", out var up) && up.Equals("websocket", StringComparison.OrdinalIgnoreCase) && path.StartsWith("/ws"))
                {
                    await WebSocketSession(stream, headers, ct).ConfigureAwait(false);
                    return;
                }

                switch (path.Split('?')[0])
                {
                    case "/":
                    case "/index.html":
                        await Respond(stream, "200 OK", "text/html; charset=utf-8", PhonePage.Html).ConfigureAwait(false); break;
                    case "/manifest.json":
                        await Respond(stream, "200 OK", "application/manifest+json", PhonePage.Manifest).ConfigureAwait(false); break;
                    case "/keepawake.mp4":
                        await Respond(stream, "200 OK", "video/mp4", KeepAwakeVideo).ConfigureAwait(false); break;
                    case "/icon.svg":
                        await Respond(stream, "200 OK", "image/svg+xml", PhonePage.Icon).ConfigureAwait(false); break;
                    default:
                        await Respond(stream, "404 Not Found", "text/plain", "Not found").ConfigureAwait(false); break;
                }
            }
        }

        private static async Task<(string Path, Dictionary<string, string> Headers)?> ReadHeaders(NetworkStream s, CancellationToken ct)
        {
            var buf = new byte[8192];
            int len = 0;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(10000);
            try
            {
                while (len < buf.Length)
                {
                    var n = await s.ReadAsync(buf.AsMemory(len), timeout.Token).ConfigureAwait(false);
                    if (n == 0) return null;
                    len += n;
                    var text = Encoding.ASCII.GetString(buf, 0, len);
                    var end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    if (end < 0) continue;
                    var lines = text.Substring(0, end).Split("\r\n");
                    var parts = lines[0].Split(' ');
                    if (parts.Length < 2 || parts[0] != "GET") return null;
                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var l in lines.Skip(1))
                    {
                        var c = l.IndexOf(':');
                        if (c > 0) headers[l.Substring(0, c).Trim()] = l.Substring(c + 1).Trim();
                    }
                    return (parts[1], headers);
                }
            }
            catch { }
            return null;
        }

        private static Task Respond(NetworkStream s, string status, string type, string body) =>
            Respond(s, status, type, Encoding.UTF8.GetBytes(body));

        // 3 seconds of a tiny black silent video. Playing it on a loop keeps a phone screen from
        // going dark on pages that can't ask for that directly (plain http on the home network).
        private static readonly byte[] KeepAwakeVideo = Convert.FromBase64String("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");

        private static async Task Respond(NetworkStream s, string status, string type, byte[] bytes)
        {
            var head = $"HTTP/1.1 {status}\r\nContent-Type: {type}\r\nContent-Length: {bytes.Length}\r\nCache-Control: no-cache\r\nConnection: close\r\n\r\n";
            await s.WriteAsync(Encoding.ASCII.GetBytes(head)).ConfigureAwait(false);
            await s.WriteAsync(bytes).ConfigureAwait(false);
        }

        // ---------------- WebSocket ----------------

        private async Task WebSocketSession(NetworkStream stream, Dictionary<string, string> headers, CancellationToken ct)
        {
            if (!headers.TryGetValue("sec-websocket-key", out var key)) return;
            var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n")).ConfigureAwait(false);

            var sock = new PhoneSocket(stream);
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var text = await sock.ReceiveAsync(ct).ConfigureAwait(false);
                    if (text == null) break;
                    OnMessage(sock, text);
                }
            }
            catch { }
            finally
            {
                lock (_sockets) _sockets.Remove(sock);
                if (sock.Holding.Count > 0)
                    foreach (var a in sock.Holding.ToList()) OnInput?.Invoke("up", a);   // never leave anything held
                StatusChanged?.Invoke();
            }
        }

        private void OnMessage(PhoneSocket sock, string text)
        {
            JsonDocument doc;
            try { doc = JsonDocument.Parse(text); } catch { return; }
            using (doc)
            {
                var root = doc.RootElement;
                var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;

                if (type == "hello")
                {
                    var token = root.TryGetProperty("token", out var tk) ? tk.GetString() : null;
                    var code = root.TryGetProperty("code", out var cd) ? cd.GetString() : null;
                    var s = Settings.Current;
                    if (!string.IsNullOrEmpty(token) && s.PhoneTokens.Contains(token))
                        Accept(sock, token);
                    else if (!string.IsNullOrEmpty(code) && code == PairingCode)
                    {
                        var newToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
                        s.PhoneTokens.Add(newToken);
                        s.Save();
                        NewPairingCode();
                        Accept(sock, newToken);
                    }
                    else _ = sock.SendAsync(JsonSerializer.Serialize(new { type = "pair_required", wrong = !string.IsNullOrEmpty(code) }));
                    return;
                }

                if (!sock.Trusted) return;
                if (type == "preset")
                {
                    var id = root.TryGetProperty("id", out var pid) ? pid.GetString() : null;
                    if (!string.IsNullOrEmpty(id)) OnPreset?.Invoke(id);
                    return;
                }
                if (type == "press" || type == "down" || type == "up")
                {
                    var action = root.TryGetProperty("action", out var a) ? a.GetString() : null;
                    if (string.IsNullOrEmpty(action)) return;
                    if (type == "down") sock.Holding.Add(action);
                    if (type == "up") sock.Holding.Remove(action);
                    var ok = OnInput?.Invoke(type, action) ?? false;
                    if (!ok && type != "up") _ = sock.SendAsync("{\"type\":\"not_sent\"}");
                }
            }
        }

        private void Accept(PhoneSocket sock, string token)
        {
            sock.Trusted = true;
            lock (_sockets) _sockets.Add(sock);
            var layout = (GetLayout?.Invoke() ?? Array.Empty<string>())
                .Select(id => Catalog.Find(id)).Where(a => a != null)
                .Select(a => new { id = a.Id, label = a.Label, group = a.Group }).ToList();
            _ = sock.SendAsync(JsonSerializer.Serialize(new { type = "welcome", token, pcName = Environment.MachineName, layout, presets = PresetList() }));
            StatusChanged?.Invoke();
        }

        /// <summary>Push the truck status to every phone a few times a second.</summary>
        private async Task PushLoop(CancellationToken ct)
        {
            string last = null;
            while (!ct.IsCancellationRequested)
            {
                try { await Task.Delay(250, ct).ConfigureAwait(false); } catch { break; }
                List<PhoneSocket> socks;
                lock (_sockets) socks = _sockets.ToList();
                if (socks.Count == 0) { last = null; continue; }
                string json;
                try { json = JsonSerializer.Serialize(GetStatus?.Invoke() ?? new { }); } catch { continue; }
                if (json == last) continue;
                last = json;
                var msg = "{\"type\":\"status\",\"status\":" + json + "}";
                foreach (var s in socks) _ = s.SendAsync(msg);
            }
        }

        /// <summary>Re-send the button layout (after the layout changes).</summary>
        public void PushLayout()
        {
            List<PhoneSocket> socks;
            lock (_sockets) socks = _sockets.ToList();
            var layout = (GetLayout?.Invoke() ?? Array.Empty<string>())
                .Select(id => Catalog.Find(id)).Where(a => a != null)
                .Select(a => new { id = a.Id, label = a.Label, group = a.Group }).ToList();
            var msg = JsonSerializer.Serialize(new { type = "layout", layout, presets = PresetList() });
            foreach (var s in socks) _ = s.SendAsync(msg);
        }

        private object PresetList() =>
            (GetPresets?.Invoke() ?? Enumerable.Empty<(string, string, bool)>())
                .Select(p => new { id = p.Id, name = p.Name, repeat = p.Repeat }).ToList();

        /// <summary>The address to put in the QR code: opening it pairs the phone straight away.</summary>
        public string PairingUrl()
        {
            var s = Settings.Current;
            var adapters = NetworkAdapters.List();
            var a = adapters.FirstOrDefault(x => x.Id == s.NetworkAdapterId) ?? adapters.FirstOrDefault();
            return a == null ? null : $"http://{a.Address}:{Port}/?code={PairingCode}";
        }

        public void ForgetPhones()
        {
            Settings.Current.PhoneTokens.Clear();
            Settings.Current.Save();
            List<PhoneSocket> socks;
            lock (_sockets) socks = _sockets.ToList();
            foreach (var s in socks) s.Close();
        }

        public void Dispose()
        {
            _cts?.Cancel();
            try { _listener?.Stop(); } catch { }
            _listener = null;
            List<PhoneSocket> socks;
            lock (_sockets) socks = _sockets.ToList();
            foreach (var s in socks) s.Close();
        }

        /// <summary>One phone connection: WebSocket text frames over the TCP stream.</summary>
        private sealed class PhoneSocket
        {
            private readonly NetworkStream _s;
            private readonly SemaphoreSlim _send = new SemaphoreSlim(1, 1);
            public bool Trusted;
            public readonly HashSet<string> Holding = new HashSet<string>();

            public PhoneSocket(NetworkStream s) { _s = s; }

            public async Task<string> ReceiveAsync(CancellationToken ct)
            {
                var message = new MemoryStream();
                while (true)
                {
                    var head = await ReadExactly(2, ct).ConfigureAwait(false);
                    if (head == null) return null;
                    bool fin = (head[0] & 0x80) != 0;
                    int op = head[0] & 0x0F;
                    bool masked = (head[1] & 0x80) != 0;
                    long len = head[1] & 0x7F;
                    if (len == 126) { var b = await ReadExactly(2, ct).ConfigureAwait(false); if (b == null) return null; len = (b[0] << 8) | b[1]; }
                    else if (len == 127) { var b = await ReadExactly(8, ct).ConfigureAwait(false); if (b == null) return null; len = 0; for (int i = 0; i < 8; i++) len = (len << 8) | b[i]; }
                    if (len > 1 << 20) return null;   // phones only send tiny messages
                    byte[] mask = masked ? await ReadExactly(4, ct).ConfigureAwait(false) : null;
                    var data = len > 0 ? await ReadExactly((int)len, ct).ConfigureAwait(false) : Array.Empty<byte>();
                    if (data == null) return null;
                    if (mask != null) for (int i = 0; i < data.Length; i++) data[i] ^= mask[i & 3];

                    switch (op)
                    {
                        case 0x8: return null;                                                     // close
                        case 0x9: await SendFrame(0xA, data).ConfigureAwait(false); continue;     // ping -> pong
                        case 0xA: continue;                                                        // pong
                        case 0x0: case 0x1:
                            message.Write(data, 0, data.Length);
                            if (fin) return Encoding.UTF8.GetString(message.ToArray());
                            continue;
                        default: continue;
                    }
                }
            }

            private async Task<byte[]> ReadExactly(int n, CancellationToken ct)
            {
                var buf = new byte[n];
                int got = 0;
                while (got < n)
                {
                    var r = await _s.ReadAsync(buf.AsMemory(got, n - got), ct).ConfigureAwait(false);
                    if (r == 0) return null;
                    got += r;
                }
                return buf;
            }

            public Task SendAsync(string text) => SendFrame(0x1, Encoding.UTF8.GetBytes(text));

            private async Task SendFrame(int op, byte[] data)
            {
                await _send.WaitAsync().ConfigureAwait(false);
                try
                {
                    byte[] head;
                    if (data.Length < 126) head = new byte[] { (byte)(0x80 | op), (byte)data.Length };
                    else if (data.Length < 65536) head = new byte[] { (byte)(0x80 | op), 126, (byte)(data.Length >> 8), (byte)data.Length };
                    else
                    {
                        head = new byte[10];
                        head[0] = (byte)(0x80 | op); head[1] = 127;
                        long l = data.Length;
                        for (int i = 9; i >= 2; i--) { head[i] = (byte)l; l >>= 8; }
                    }
                    await _s.WriteAsync(head).ConfigureAwait(false);
                    await _s.WriteAsync(data).ConfigureAwait(false);
                }
                catch { }
                finally { _send.Release(); }
            }

            public void Close() { try { _s.Close(); } catch { } }
        }
    }
}
